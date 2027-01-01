using System.Globalization;

namespace Yaat.Sim.Data.Vnas;

public sealed class BeaconCodePool
{
    private readonly HashSet<uint> _assigned = [];

    // Fallback state used when no banks are configured.
    private uint _nextCandidate = 0001;

    // Per-bank cursor, keyed by bank index.
    private readonly Dictionary<int, uint> _bankCursors = [];

    // Configured banks, grouped by type. Empty means fall back to sequential 0001-7777.
    private List<BeaconCodeBankConfig> _ifrBanks = [];
    private List<BeaconCodeBankConfig> _vfrBanks = [];
    private List<BeaconCodeBankConfig> _anyBanks = [];
    private bool _hasBanks;

    // Null while codes are handed out in order from the configured banks.
    private RandomDraw? _draw;

    public BeaconCodePool() { }

    public BeaconCodePool(List<BeaconCodeBankConfig> banks)
    {
        ConfigureBanks(banks);
    }

    /// <summary>
    /// Whether a beacon code may be auto-assigned to an individual aircraft. This is the single source of
    /// truth for reserved-code exclusion across every code-assigning path (bank draw and sequential
    /// fallback). Codes are stored as decimal digits representing octal, so <c>1200u</c> means squawk 1200.
    ///
    /// "Ends in 00" alone is not the definition of reserved: it captures the non-discrete codes, but the
    /// reserved *discrete* special-purpose codes slip through it. Assigning one of those to ordinary
    /// traffic raises a false indicator on a controller's scope, so each family is excluded explicitly:
    ///
    /// <list type="bullet">
    /// <item>Non-discrete codes (last two octal digits zero): VFR conspicuity 1200, the SPCs 7500/7600/7700,
    /// UAS lost-link 7400, military 4000, 0000, and every block code. FAA 7110.65 §5-2-3 … §5-2-7.</item>
    /// <item>The whole 7500-7777 octal block. Every discrete code in the 7600 (radio failure) and 7700
    /// (emergency) series triggers the RF / EMRG indicator in STARS and ERAM — not just the two members
    /// ending in 00 — and 7777 is the military interceptor code. AIM §4-1-20 "Code Changes"; PCG.</item>
    /// <item>The VFR conspicuity codes ATC monitors besides 1200: 1202 (gliders), 1203 (formation lead),
    /// 1255 (firefighting), 1276 and 1277 (SAR). FAA 7110.65 §5-2-11.</item>
    /// <item>The DoD-allocated 5000-5062 block. NBCAP (FAA Order JO 7110.66).</item>
    /// </list>
    /// </summary>
    public static bool IsAssignableCode(uint code)
    {
        if (code.ToString("D4", CultureInfo.InvariantCulture).EndsWith("00", StringComparison.Ordinal))
        {
            return false;
        }

        if (code is >= 7500 and <= 7777)
        {
            return false;
        }

        if (code is >= 5000 and <= 5062)
        {
            return false;
        }

        return code is not (1202 or 1203 or 1255 or 1276 or 1277);
    }

    /// <summary>
    /// Replaces the bank configuration. Clears per-bank cursors and ends a random draw; does not release already-assigned codes.
    /// </summary>
    public void ConfigureBanks(List<BeaconCodeBankConfig> banks)
    {
        _ifrBanks = [.. banks.Where(b => b.Type.Equals("Ifr", StringComparison.OrdinalIgnoreCase))];
        _vfrBanks = [.. banks.Where(b => b.Type.Equals("Vfr", StringComparison.OrdinalIgnoreCase))];
        _anyBanks = [.. banks.Where(b => b.Type.Equals("Any", StringComparison.OrdinalIgnoreCase))];
        _hasBanks = banks.Count > 0;
        _bankCursors.Clear();
        _draw = null;
    }

    /// <summary>
    /// Makes <see cref="AssignCode"/> pick at random from <paramref name="banks"/>, with a stream of the pool's own started at
    /// <paramref name="seed"/>.
    /// </summary>
    public void DrawFromBanks(BeaconBankSet banks, int seed) => _draw = new RandomDraw(banks, seed, new SerializableRandom(seed));

    /// <summary>Whether codes are picked at random from banks, rather than given in order.</summary>
    public bool DrawsAtRandom => _draw is not null;

    /// <summary>
    /// Whether the session using the pool draws at random where it has banks. Without banks it gives codes in order, but no recording
    /// of it holds a code a refused spawn used up. Set by whoever configures the pool; a bare pool is in no such session.
    /// </summary>
    public bool InBankedSession { get; set; }

    /// <summary>The state of the random stream, for snapshot serialization; null while codes are handed out in order.</summary>
    public RngState? DrawState => _draw?.Rng.GetState();

    /// <summary>
    /// Continues the random stream where a snapshot left it. With no state, or while codes are handed out in order, the stream
    /// stays as it is.
    /// </summary>
    public void RestoreDraw(RngState? state)
    {
        if ((state is not null) && (_draw is not null))
        {
            _draw = _draw with { Rng = new SerializableRandom(state.S0, state.S1, state.S2, state.S3) };
        }
    }

    /// <summary>
    /// Assigns a beacon code to <paramref name="flight"/>. After <see cref="DrawFromBanks"/> it is a random free code of the first
    /// of the flight's ranges that has one, else the next sequential code; otherwise it is the next code in order.
    /// Returns 0 only when no code is left to give.
    /// </summary>
    public uint AssignCode(BeaconFlight flight)
    {
        if (_draw is null)
        {
            return AssignNextCode(flight.IsVfr);
        }

        foreach (BeaconCodeRange range in _draw.Banks.For(flight))
        {
            List<uint> free = FreeCodes(range);
            if (free.Count > 0)
            {
                uint code = free[_draw.Rng.Next(free.Count)];
                _assigned.Add(code);
                return code;
            }
        }

        return AssignSequential();
    }

    /// <summary>
    /// Assigns the next available beacon code.
    /// When banks are configured, IFR traffic draws from "Ifr" banks then "Any" banks;
    /// VFR traffic draws from "Vfr" banks then "Any" banks.
    ///
    /// Every miss falls through to sequential 0001–7777 octal iteration: a facility config may define banks
    /// for one flight-rules type and not the other, and a bank can be exhausted. Without the fallback those
    /// cases yield 0, which callers would write straight onto a transponder as the illegal all-zeros squawk.
    /// Returns 0 only when all 4096 codes are in use.
    /// </summary>
    private uint AssignNextCode(bool isVfr)
    {
        if (!_hasBanks)
        {
            return AssignSequential();
        }

        List<BeaconCodeBankConfig> primary = isVfr ? _vfrBanks : _ifrBanks;
        return AssignFromBanks(primary) ?? AssignFromBanks(_anyBanks) ?? AssignSequential();
    }

    /// <summary>
    /// Resets all assignment state (assigned codes, cursors, the random stream) without clearing bank configuration.
    /// Used during snapshot restore to rebuild assignments from the snapshot.
    /// </summary>
    public void Clear()
    {
        _assigned.Clear();
        _nextCandidate = 0001;
        _bankCursors.Clear();
        _draw = _draw is null ? null : _draw with { Rng = new SerializableRandom(_draw.Seed) };
    }

    public void MarkUsed(uint code) => _assigned.Add(code);

    public void Release(uint code) => _assigned.Remove(code);

    /// <summary>Whether <paramref name="code"/> is currently assigned to an aircraft.</summary>
    public bool IsAssigned(uint code) => _assigned.Contains(code);

    /// <summary>The codes in use, ascending.</summary>
    public List<uint> UsedCodes => [.. _assigned.Order()];

    /// <summary>Sequential-fallback cursor, for snapshot serialization.</summary>
    public uint NextCandidate => _nextCandidate;

    /// <summary>Per-bank draw cursors keyed by the deterministic bank key, for snapshot serialization.</summary>
    public IReadOnlyDictionary<int, uint> BankCursors => _bankCursors;

    /// <summary>
    /// Restores the draw cursors captured in a snapshot so post-restore assignments continue from the
    /// same point as the live run. Assigned codes are restored separately via <see cref="MarkUsed"/>.
    /// </summary>
    public void RestoreCursors(uint nextCandidate, IReadOnlyDictionary<int, uint>? bankCursors)
    {
        _nextCandidate = nextCandidate == 0 ? 0001 : nextCandidate;
        _bankCursors.Clear();
        if (bankCursors is not null)
        {
            foreach ((int key, uint cursor) in bankCursors)
            {
                _bankCursors[key] = cursor;
            }
        }
    }

    // --- Private ---

    private sealed record RandomDraw(BeaconBankSet Banks, int Seed, SerializableRandom Rng);

    /// <summary>The codes of <paramref name="range"/> that may be given and are not, in ascending order.</summary>
    private List<uint> FreeCodes(BeaconCodeRange range)
    {
        List<uint> free = [];
        for (int code = Math.Max(range.Start, 0); code <= Math.Min(range.End, 7777); code++)
        {
            if (IsOctal(code) && IsAssignableCode((uint)code) && !_assigned.Contains((uint)code))
            {
                free.Add((uint)code);
            }
        }

        return free;
    }

    private static bool IsOctal(int code) => ((code % 10) < 8) && ((code / 10 % 10) < 8) && ((code / 100 % 10) < 8) && ((code / 1000 % 10) < 8);

    private uint AssignSequential()
    {
        for (uint attempt = 0; attempt < 4096; attempt++)
        {
            uint code = _nextCandidate;
            _nextCandidate = NextOctalCode(_nextCandidate);

            if (!IsAssignableCode(code) || _assigned.Contains(code))
            {
                continue;
            }

            _assigned.Add(code);
            return code;
        }

        return 0;
    }

    private uint? AssignFromBanks(List<BeaconCodeBankConfig> banks)
    {
        for (int i = 0; i < banks.Count; i++)
        {
            BeaconCodeBankConfig bank = banks[i];
            uint start = (uint)bank.Start;
            uint end = (uint)bank.End;

            if (!_bankCursors.TryGetValue(GetBankKey(bank), out uint cursor))
            {
                cursor = start;
            }

            // Try every code in the bank before giving up.
            int bankSize = CountOctalRange(start, end);
            for (int attempt = 0; attempt < bankSize; attempt++)
            {
                uint code = cursor;
                cursor = NextOctalCodeInRange(cursor, start, end);

                if (!IsAssignableCode(code) || _assigned.Contains(code))
                {
                    continue;
                }

                _bankCursors[GetBankKey(bank)] = cursor;
                _assigned.Add(code);
                return code;
            }

            _bankCursors[GetBankKey(bank)] = start;
        }

        return null;
    }

    private static int GetBankKey(BeaconCodeBankConfig bank) =>
        // Deterministic, collision-free key for distinct ranges (octal codes ≤ 7777). Stable across
        // processes — unlike HashCode.Combine — so per-bank cursors round-trip through snapshots.
        (bank.Start * 10000) + bank.End;

    private static int CountOctalRange(uint start, uint end)
    {
        // Count how many valid octal codes exist from start to end inclusive.
        int count = 0;
        uint code = start;
        while (true)
        {
            count++;
            if (code == end)
            {
                break;
            }

            code = NextOctalCode(code);
            if (code == start)
            {
                break;
            }
        }

        return count;
    }

    private static uint NextOctalCodeInRange(uint code, uint start, uint end)
    {
        uint next = NextOctalCode(code);
        if (next > end || next < start)
        {
            return start;
        }

        return next;
    }

    private static uint NextOctalCode(uint code)
    {
        // Increment as if octal: each digit 0-7, 4 digits (0001-7777)
        uint d0 = code % 10;
        uint d1 = (code / 10) % 10;
        uint d2 = (code / 100) % 10;
        uint d3 = (code / 1000) % 10;

        d0++;
        if (d0 > 7)
        {
            d0 = 0;
            d1++;
        }

        if (d1 > 7)
        {
            d1 = 0;
            d2++;
        }

        if (d2 > 7)
        {
            d2 = 0;
            d3++;
        }

        if (d3 > 7)
        {
            // Wrap around
            return 0001;
        }

        return d3 * 1000 + d2 * 100 + d1 * 10 + d0;
    }
}
