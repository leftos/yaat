using System.Globalization;
using System.Text.RegularExpressions;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Tdls;

namespace Yaat.Sim.Data.Vnas;

/// <summary>
/// Pure-function resolvers over an <see cref="ArtccConfigRoot"/>. Moved out of
/// yaat-server's <c>ArtccConfigService</c> so Sim owns the ARTCC navigation
/// primitives — the server keeps the loader (HTTP fetch + disk cache) and
/// delegates resolution here.
///
/// All methods are pure: they walk the immutable facility tree and never touch
/// I/O, network, or per-room state. Server-shaped DTO builders
/// (<c>BuildOpenPositionDto</c>, <c>BuildFlightStripsConfigDto</c>, etc.) stay
/// in yaat-server because they emit CRC wire-format types.
/// </summary>
public static partial class ArtccConfigResolver
{
    // EDSM SRS §C.1 field 16: an ERAM sector number does not exceed 128.
    private const int MaxEramSectorNumber = 128;

    /// <summary>The TDLS transition name of a SID's no-transition entry.</summary>
    private const string TdlsNoTransitionName = "- - - -";

    // --- Position lookup ---

    /// <summary>
    /// Looks up a position by its vNAS ULID and returns the owning facility
    /// metadata along with the position config. Walks the entire facility tree.
    /// </summary>
    public static (string? FacilityId, string? FacilityName, string? FacilityType, PositionConfig? Position) FindPosition(
        this ArtccConfigRoot config,
        string positionId
    ) => FindPositionInFacility(config.Facility, positionId);

    private static (string?, string?, string?, PositionConfig?) FindPositionInFacility(FacilityConfig facility, string positionId)
    {
        foreach (PositionConfig pos in facility.Positions)
        {
            if (pos.Id == positionId)
            {
                return (facility.Id, facility.Name, facility.Type, pos);
            }
        }

        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            (string?, string?, string?, PositionConfig?) result = FindPositionInFacility(child, positionId);
            if (result.Item4 is not null)
            {
                return result;
            }
        }

        return (null, null, null, null);
    }

    /// <summary>
    /// Looks up a position by its CRC-style callsign (e.g. "FAT_F_APP", "OAK_TWR") across the facility tree. A config can
    /// list one callsign under two facilities (ZOA lists OAK_TWR under both NCT and O90), and those are different
    /// positions: the first whose owner (<see cref="ResolvePosition"/>) carries <paramref name="facilityHint"/> wins,
    /// else — and always for a null hint — the first match in load order. Null when no position has that callsign.
    /// </summary>
    public static PositionConfig? FindPositionByCallsign(this ArtccConfigRoot config, string callsign, string? facilityHint)
    {
        if (string.IsNullOrEmpty(callsign))
        {
            return null;
        }

        if (facilityHint is null)
        {
            return FindPositionByCallsignRec(config.Facility, callsign);
        }

        List<PositionConfig> candidates = config.FindPositionsByCallsign(callsign);
        foreach (PositionConfig candidate in candidates)
        {
            if (string.Equals(config.ResolvePosition(candidate.Id)?.FacilityId, facilityHint, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        return candidates.FirstOrDefault();
    }

    /// <summary>
    /// Every position with the callsign, in load order — a config can carry several positions named alike (one per
    /// split, each on its own TCP), so a caller that also knows the TCP picks among them.
    /// </summary>
    public static List<PositionConfig> FindPositionsByCallsign(this ArtccConfigRoot config, string callsign)
    {
        var found = new List<PositionConfig>();
        if (!string.IsNullOrEmpty(callsign))
        {
            CollectPositionsByCallsign(config.Facility, callsign, found);
        }

        return found;
    }

    private static void CollectPositionsByCallsign(FacilityConfig facility, string callsign, List<PositionConfig> found)
    {
        found.AddRange(facility.Positions.Where(pos => pos.Callsign.Equals(callsign, StringComparison.OrdinalIgnoreCase)));
        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            CollectPositionsByCallsign(child, callsign, found);
        }
    }

    private static PositionConfig? FindPositionByCallsignRec(FacilityConfig facility, string callsign)
    {
        foreach (PositionConfig pos in facility.Positions)
        {
            if (pos.Callsign.Equals(callsign, StringComparison.OrdinalIgnoreCase))
            {
                return pos;
            }
        }
        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            PositionConfig? found = FindPositionByCallsignRec(child, callsign);
            if (found is not null)
            {
                return found;
            }
        }
        return null;
    }

    /// <summary>
    /// Looks up a position by its assigned radio frequency, in MHz. Match tolerance is 5 kHz so
    /// callers using 25 kHz spacing ("121.9") or 8.33 kHz spacing ("128.525") both resolve cleanly.
    /// Returns the first match in load order — multiple positions with the same frequency
    /// (e.g. towers that share a channel with adjacent fields) yield whichever position the
    /// facility tree lists first.
    /// </summary>
    public static PositionConfig? FindPositionByFrequency(this ArtccConfigRoot config, double frequencyMhz)
    {
        long frequencyHz = (long)Math.Round(frequencyMhz * 1_000_000.0);
        return FindPositionByFrequencyRec(config.Facility, frequencyHz);
    }

    private static PositionConfig? FindPositionByFrequencyRec(FacilityConfig facility, long frequencyHz)
    {
        const long ToleranceHz = 5_000; // ±5 kHz covers 8.33 kHz spacing rounded to 25 kHz typing.
        foreach (PositionConfig pos in facility.Positions)
        {
            if (Math.Abs(pos.Frequency - frequencyHz) <= ToleranceHz)
            {
                return pos;
            }
        }
        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            PositionConfig? found = FindPositionByFrequencyRec(child, frequencyHz);
            if (found is not null)
            {
                return found;
            }
        }
        return null;
    }

    /// <summary>
    /// Searches every facility for all positions whose linked TCP matches the given
    /// subset+sectorId code (e.g. "3O" → subset=3, sectorId="O"). Returns every match in tree
    /// order. Multiple positions can link to the same TCP (e.g. OAK_TWR + OAK_GND on STARS
    /// scope "3O"); callers should disambiguate via <see cref="FindPositionByCallsign"/> or
    /// <see cref="FindPositionByFrequency"/> when the list contains more than one entry.
    /// </summary>
    public static IReadOnlyList<PositionConfig> FindPositionsByTcpCodeAnyFacility(this ArtccConfigRoot config, string tcpCode)
    {
        if (tcpCode.Length < 2 || !int.TryParse(tcpCode[..^1], out int subset))
        {
            return [];
        }
        string sectorId = tcpCode[^1..];
        var matches = new List<PositionConfig>();
        CollectPositionsByTcpCode(config.Facility, subset, sectorId, matches);
        return matches;
    }

    private static void CollectPositionsByTcpCode(FacilityConfig facility, int subset, string sectorId, List<PositionConfig> result)
    {
        if (facility.StarsConfiguration is { } stars)
        {
            foreach (TcpConfig tcp in stars.Tcps)
            {
                if (tcp.Subset == subset && tcp.SectorId.Equals(sectorId, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (PositionConfig pos in facility.Positions)
                    {
                        if (pos.StarsConfiguration?.TcpId == tcp.Id)
                        {
                            result.Add(pos);
                        }
                    }
                }
            }
        }
        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            CollectPositionsByTcpCode(child, subset, sectorId, result);
        }
    }

    /// <summary>
    /// Walks the facility tree to locate the position with a matching
    /// <c>EramConfiguration.SectorId</c>. Returns the owning facility id along
    /// with the position. Used by ERAM-code resolution (e.g. "C44").
    /// </summary>
    public static (string? FacilityId, PositionConfig? Position) FindEramPositionBySectorId(this ArtccConfigRoot config, string sectorId) =>
        config.Facility.FindEramPositionBySectorId(sectorId);

    /// <summary>
    /// The ERAM facility that owns sector &lt;paramref name="sectorId"/&gt;: the facility of the position
    /// &lt;see cref="FindEramPositionBySectorId(ArtccConfigRoot, string)"/&gt; finds, when it has an ERAM configuration; null otherwise.
    /// </summary>
    public static FacilityConfig? FindEramFacilityForSector(this ArtccConfigRoot config, string sectorId)
    {
        (string? facilityId, PositionConfig? _) = config.FindEramPositionBySectorId(sectorId);
        FacilityConfig? facility = (facilityId is null) ? null : config.FindFacility(facilityId);
        return (facility?.EramConfiguration is null) ? null : facility;
    }

    /// <summary>
    /// The same search as the <see cref="ArtccConfigRoot"/> overload, confined to <paramref name="facility"/> and
    /// its child facilities.
    /// </summary>
    public static (string? FacilityId, PositionConfig? Position) FindEramPositionBySectorId(this FacilityConfig facility, string sectorId)
    {
        foreach (PositionConfig pos in facility.Positions)
        {
            if ((pos.EramConfiguration is { } eram) && SectorIdsMatch(eram.SectorId, sectorId))
            {
                return (facility.Id, pos);
            }
        }

        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            (string? FacilityId, PositionConfig? Position) result = child.FindEramPositionBySectorId(sectorId);
            if (result.Position is not null)
            {
                return result;
            }
        }

        return (null, null);
    }

    /// <summary>
    /// ERAM sector ids compare by number when both are unsigned digit strings, so a typed <c>044</c> finds the adapted
    /// <c>44</c> (as yaat-server's field 16 adaptation check compares them); any other id compares as text.
    /// </summary>
    internal static bool SectorIdsMatch(string configured, string requested) =>
        int.TryParse(configured, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int configuredNumber)
        && int.TryParse(requested, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int requestedNumber)
            ? configuredNumber == requestedNumber
            : configured.Equals(requested, StringComparison.OrdinalIgnoreCase);

    // --- TrackOwner resolution ---

    /// <summary>
    /// Resolves a vNAS position ULID to a <see cref="TrackOwner"/> with callsign,
    /// facility, subset, and sector taken from the STARS configuration. ERAM
    /// positions return <see cref="TrackOwner.CreateEram"/> instead.
    /// </summary>
    public static TrackOwner? ResolvePosition(this ArtccConfigRoot config, string positionId)
    {
        (string? facilityId, string? _, string? _, PositionConfig? pos) = config.FindPosition(positionId);
        if (pos is null || facilityId is null)
        {
            return null;
        }

        if (pos.EramConfiguration is { } eram)
        {
            return TrackOwner.CreateEram(pos.Callsign, facilityId, eram.SectorId);
        }

        (Tcp? tcp, string? starsFacilityId) = config.GetTcpWithFacilityForPosition(positionId);
        if (tcp is null)
        {
            return TrackOwner.CreateStars(pos.Callsign, facilityId, 0, "");
        }

        return TrackOwner.CreateStars(pos.Callsign, starsFacilityId ?? facilityId, tcp.Subset, tcp.SectorId);
    }

    /// <summary>
    /// Resolves an ERAM code like "C44" to a TrackOwner by finding the position
    /// with a matching <c>EramConfiguration.SectorId</c>.
    /// </summary>
    public static TrackOwner? ResolveEramCode(this ArtccConfigRoot config, string eramCode)
    {
        if (eramCode.Length < 2 || eramCode[0] != 'C')
        {
            return null;
        }

        if (!int.TryParse(eramCode[1..], out _))
        {
            return null;
        }

        string sectorId = eramCode[1..];
        (string? facilityId, PositionConfig? pos) = config.FindEramPositionBySectorId(sectorId);
        if (pos is null || facilityId is null)
        {
            return null;
        }

        // The adapted id, not the typed one, so "C044" names the same owner as "C44".
        return TrackOwner.CreateEram(pos.Callsign, facilityId, pos.EramConfiguration!.SectorId);
    }

    /// <summary>
    /// Resolves a TCP code like "2B" (subset=2, sectorId="B") to a TrackOwner by
    /// finding the matching TCP and its owning position within the given facility.
    /// Returns the target's own identity (facility, TCP).
    /// </summary>
    public static TrackOwner? ResolveTcpCode(this ArtccConfigRoot config, string facilityId, string tcpCode)
    {
        if (tcpCode.Length < 2 || !int.TryParse(tcpCode[..^1], out int subset))
        {
            return null;
        }

        string sectorId = tcpCode[^1..];
        Tcp? tcp = config.FindTcpByCode(facilityId, subset, sectorId);
        if (tcp is null)
        {
            return null;
        }

        // Use the matched TCP's canonical subset/sector, not the caller's input, so the owner doesn't
        // echo lower-case or otherwise non-canonical input (FindTcpByCode matches case-insensitively).
        PositionConfig? pos = config.FindPositionByTcpId(tcp.Id);
        if (pos is null)
        {
            return TrackOwner.CreateStars("", facilityId, tcp.Subset, tcp.SectorId);
        }

        return config.ResolvePosition(pos.Id) ?? TrackOwner.CreateStars(pos.Callsign, facilityId, tcp.Subset, tcp.SectorId);
    }

    /// <summary>
    /// Resolves a STARS interfacility handoff entry to the receiving <see cref="TrackOwner"/>.
    /// CRC sends the triangle/delta symbol (entered with the <c>`</c>/tilde key) as a leading
    /// backtick — normalized from the wire's U+0080 at the message boundary. The leading digit
    /// run is the handoff number, matched against the <paramref name="senderFacilityId"/>
    /// facility's <c>starsHandoffIds</c> to find the receiving facility; any remainder is the
    /// receiving TCP code (subset+sector) within that facility, or the facility's default sector
    /// when absent. In ZOA/NCT: <c>`3</c> → FAT default, <c>`31H</c> → FAT sector 1H (Chandler),
    /// <c>`11N</c> → SUU sector 1N (North). Mirrors <see cref="ResolveEramCode"/>, which keys off
    /// the <c>C</c> prefix for Center handoffs. A receiving facility that <paramref name="config"/> does not hold (FAT's
    /// <c>`21N</c> names ZLA's BFL from ZOA) resolves from <paramref name="roster"/>, the scenario's ATC positions, by facility
    /// and TCP; it has no default sector there, so a bare handoff number to it stays unresolved. Returns null when the entry
    /// is not a configured interfacility handoff code.
    /// </summary>
    public static TrackOwner? ResolveStarsHandoffCode(
        this ArtccConfigRoot config,
        string senderFacilityId,
        string code,
        IReadOnlyList<ResolvedAtcPosition> roster
    )
    {
        if (string.IsNullOrEmpty(code) || code[0] != '`')
        {
            return null;
        }

        string body = code[1..];
        if (body.Length == 0)
        {
            return null;
        }

        List<StarsHandoffIdConfig>? handoffIds = config.FindFacility(senderFacilityId)?.StarsConfiguration?.StarsHandoffIds;
        if (handoffIds is null)
        {
            return null;
        }

        foreach (StarsHandoffIdConfig handoff in handoffIds)
        {
            string number = handoff.HandoffNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!body.StartsWith(number, StringComparison.Ordinal))
            {
                continue;
            }

            TrackOwner? owner = ResolveReceivingStarsOwner(config, handoff.FacilityId, body[number.Length..], roster);
            if (owner is not null)
            {
                return owner;
            }
        }

        return null;
    }

    /// <summary>
    /// The receiving owner of an interfacility handoff: from <paramref name="config"/> when it holds
    /// <paramref name="facilityId"/> (its default sector for an empty <paramref name="receivingTcpCode"/>), else the
    /// <paramref name="roster"/> position of that facility whose TCP is <paramref name="receivingTcpCode"/>.
    /// </summary>
    private static TrackOwner? ResolveReceivingStarsOwner(
        ArtccConfigRoot config,
        string facilityId,
        string receivingTcpCode,
        IReadOnlyList<ResolvedAtcPosition> roster
    )
    {
        if (config.FindFacility(facilityId) is null)
        {
            return RosterStarsPosition(roster, facilityId, receivingTcpCode);
        }

        return receivingTcpCode.Length == 0
            ? config.ResolveFacilityDefaultStarsOwner(facilityId)
            : config.ResolveTcpCode(facilityId, receivingTcpCode);
    }

    private static TrackOwner? RosterStarsPosition(IReadOnlyList<ResolvedAtcPosition> roster, string facilityId, string tcpCode)
    {
        if (tcpCode.Length == 0)
        {
            return null;
        }

        foreach (ResolvedAtcPosition atc in roster)
        {
            if (
                (atc.Tcp is not null)
                && string.Equals(atc.Owner.FacilityId, facilityId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(atc.Tcp.ToString(), tcpCode, StringComparison.OrdinalIgnoreCase)
            )
            {
                return atc.Owner;
            }
        }

        return null;
    }

    /// <summary>
    /// Encodes the STARS interfacility handoff ID a controller in <paramref name="viewerFacilityId"/> uses for the TCP
    /// <paramref name="subset"/><paramref name="sectorId"/> of <paramref name="targetFacilityId"/>: the handoff number the
    /// viewer facility's <c>starsHandoffIds</c> gives the target facility, followed by the TCP, without the leading delta
    /// (seen from FAT, NCT's 1M is <c>11M</c>). The inverse of <see cref="ResolveStarsHandoffCode"/>, which takes the same
    /// string after the delta's backtick. Returns null when the target is the viewer's own facility or the viewer facility
    /// lists no handoff number for it.
    /// </summary>
    public static string? FormatStarsHandoffId(
        this ArtccConfigRoot config,
        string viewerFacilityId,
        string targetFacilityId,
        int subset,
        string sectorId
    )
    {
        if (string.Equals(viewerFacilityId, targetFacilityId, StringComparison.Ordinal))
        {
            return null;
        }

        StarsHandoffIdConfig? handoff = config
            .FindFacility(viewerFacilityId)
            ?.StarsConfiguration?.StarsHandoffIds?.Find(h => string.Equals(h.FacilityId, targetFacilityId, StringComparison.Ordinal));
        return handoff is null
            ? null
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{handoff.HandoffNumber}{subset}{sectorId}");
    }

    /// <summary>
    /// Resolves an ERAM→STARS handoff code like <c>Q2B</c> to the receiving <see cref="TrackOwner"/>. The
    /// leading character is the neighboring STARS facility's single-character handoff id (from the ERAM
    /// facility's <c>eramConfiguration.neighboringStarsConfigurations</c> — e.g. NCT → "Q"); the remainder
    /// is the TCP code (subset+sector) within that facility (e.g. <c>2B</c> = Boulder). Mirrors
    /// <see cref="ResolveEramCode"/> (Center <c>C44</c>) and <see cref="ResolveStarsHandoffCode"/>
    /// (TRACON backtick). Returns null when the leading character is not a configured neighbor prefix or
    /// the remainder is not a valid TCP within that facility.
    /// </summary>
    public static TrackOwner? ResolveEramToStarsHandoffCode(this ArtccConfigRoot config, string code)
    {
        if (code.Length < 2)
        {
            return null;
        }

        string prefix = code[..1];
        string tcpCode = code[1..];

        string? facilityId = FindNeighboringStarsFacility(config.Facility, prefix);
        return facilityId is null ? null : config.ResolveTcpCode(facilityId, tcpCode);
    }

    /// <summary>
    /// Resolves the center-and-sector form of ERAM field 16, <c>L((d)dd)</c> (EDSM SRS §C.1 field 16), to a sector of a
    /// neighbouring center: the letter is that center's <c>nasId</c> from <see cref="ArtccConfigRoot.NeighborCenterNasIds"/>
    /// (ZLA → "L", so <c>L25</c> is ZLA sector 25) and the number, two or three digits, is at most 128. The sector is
    /// not checked (another center's sectors are not adapted here) and is named by its number in at least two digits, so
    /// <c>L025</c> is <c>L25</c> as <c>C044</c> is <c>C44</c>; <c>00</c>/<c>000</c> is the undirected handoff to that
    /// center, sector <c>00</c>. A letter that already means something else here resolves to nothing: the
    /// own-centre <c>C</c>, this center's own <c>nasId</c>, and a neighbouring STARS facility's prefix
    /// (<see cref="ResolveEramToStarsHandoffCode"/>). The owner's callsign, <c>ZLA_25_CTR</c>, is made up from the
    /// center and sector, since the neighbour's positions are not in this config.
    /// </summary>
    public static TrackOwner? ResolveEramToNeighborCenterHandoffCode(this ArtccConfigRoot config, string code)
    {
        if ((code.Length is < 3 or > 4) || !char.IsAsciiLetter(code[0]))
        {
            return null;
        }

        string digits = code[1..];
        if (!digits.All(char.IsAsciiDigit))
        {
            return null;
        }

        int number = int.Parse(digits, CultureInfo.InvariantCulture);
        if (number > MaxEramSectorNumber)
        {
            return null;
        }

        string sector = number.ToString("00", CultureInfo.InvariantCulture);

        string letter = code[..1];
        if (IsReservedEramLetter(config, letter))
        {
            return null;
        }

        foreach ((string artccId, string nasId) in config.NeighborCenterNasIds)
        {
            if (letter.Equals(nasId, StringComparison.OrdinalIgnoreCase))
            {
                return TrackOwner.CreateEram($"{artccId}_{sector}_CTR", artccId, sector);
            }
        }

        return null;
    }

    // A letter the own center already gives a meaning: the own-centre "C", its own nasId, or a neighbouring STARS prefix.
    private static bool IsReservedEramLetter(ArtccConfigRoot config, string letter) =>
        letter.Equals("C", StringComparison.OrdinalIgnoreCase)
        || letter.Equals(config.Facility.EramConfiguration?.NasId, StringComparison.OrdinalIgnoreCase)
        || (FindNeighboringStarsFacility(config.Facility, letter) is not null);

    /// <summary>
    /// Finds the neighboring STARS facility whose ERAM handoff prefix (<c>singleCharacterStarsId</c>, or
    /// the optional <c>fieldELetter</c> override) equals <paramref name="prefix"/>. Walks the facility
    /// tree because the neighbor table lives on the ERAM (Center) facility's configuration.
    /// </summary>
    private static string? FindNeighboringStarsFacility(FacilityConfig facility, string prefix)
    {
        List<NeighboringStarsConfig>? neighbors = facility.EramConfiguration?.NeighboringStarsConfigurations;
        if (neighbors is not null)
        {
            foreach (NeighboringStarsConfig neighbor in neighbors)
            {
                if (
                    prefix.Equals(neighbor.SingleCharacterStarsId, StringComparison.OrdinalIgnoreCase)
                    || (neighbor.FieldELetter is { } letter && prefix.Equals(letter, StringComparison.OrdinalIgnoreCase))
                )
                {
                    return neighbor.FacilityId;
                }
            }
        }

        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            string? found = FindNeighboringStarsFacility(child, prefix);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves the receiving owner for an interfacility handoff that names a facility but no
    /// sector (e.g. <c>`3</c> → FAT default). Picks the facility's primary STARS sector: the
    /// consolidation-root TCP (no parent), else the first configured TCP.
    /// </summary>
    private static TrackOwner? ResolveFacilityDefaultStarsOwner(this ArtccConfigRoot config, string facilityId)
    {
        List<TcpConfig>? tcps = config.FindFacility(facilityId)?.StarsConfiguration?.Tcps;
        if (tcps is null || tcps.Count == 0)
        {
            return null;
        }

        TcpConfig primary = tcps.FirstOrDefault(t => string.IsNullOrEmpty(t.ParentTcpId)) ?? tcps[0];
        return config.ResolveTcpCode(facilityId, $"{primary.Subset}{primary.SectorId}");
    }

    // --- TCP lookup ---

    /// <summary>
    /// Returns the TCP linked to a position via its <c>StarsConfiguration.TcpId</c>.
    /// </summary>
    public static Tcp? GetTcpForPosition(this ArtccConfigRoot config, string positionId)
    {
        (Tcp? tcp, string? _) = config.GetTcpWithFacilityForPosition(positionId);
        return tcp;
    }

    /// <summary>
    /// Returns the TCP and the STARS facility ID that owns it. For tower
    /// positions, this is the parent TRACON facility.
    /// </summary>
    public static (Tcp?, string?) GetTcpWithFacilityForPosition(this ArtccConfigRoot config, string positionId)
    {
        (string? facilityId, string? _, string? _, PositionConfig? pos) = config.FindPosition(positionId);
        if (pos?.StarsConfiguration is null || facilityId is null)
        {
            return (null, null);
        }

        string tcpId = pos.StarsConfiguration.TcpId;
        if (string.IsNullOrEmpty(tcpId))
        {
            return (null, null);
        }

        return config.FindTcpWithFacility(facilityId, tcpId);
    }

    /// <summary>
    /// Returns the <see cref="Tcp"/> for a given TCP code within a facility.
    /// </summary>
    public static Tcp? FindTcpByCode(this ArtccConfigRoot config, string facilityId, int subset, string sectorId)
    {
        FacilityConfig? facility = config.FindFacility(facilityId);
        if (facility?.StarsConfiguration is null)
        {
            return null;
        }

        foreach (TcpConfig tcp in facility.StarsConfiguration.Tcps)
        {
            if (tcp.Subset == subset && tcp.SectorId.Equals(sectorId, StringComparison.OrdinalIgnoreCase))
            {
                return new Tcp(tcp.Subset, tcp.SectorId, tcp.Id, tcp.ParentTcpId);
            }
        }

        return null;
    }

    /// <summary>
    /// Parses a string TCP code (e.g. "1F") into subset+sectorId and resolves.
    /// </summary>
    public static Tcp? FindTcpByCode(this ArtccConfigRoot config, string facilityId, string tcpCode)
    {
        if (tcpCode.Length < 2 || !int.TryParse(tcpCode[..^1], out int subset))
        {
            return null;
        }

        string sectorId = tcpCode[^1..];
        return config.FindTcpByCode(facilityId, subset, sectorId);
    }

    /// <summary>
    /// Finds a TCP by ULID and returns both the TCP and the facility ID that
    /// owns the StarsConfiguration containing it. Searches the position's own
    /// facility first, then the entire ARTCC tree (tower positions may use TCPs
    /// from the parent TRACON's StarsConfiguration).
    /// </summary>
    public static (Tcp?, string?) FindTcpWithFacility(this ArtccConfigRoot config, string facilityId, string tcpId)
    {
        FacilityConfig? facility = config.FindFacility(facilityId);
        (Tcp? tcp, string? foundFacility) = SearchTcpInFacility(facility, tcpId);
        if (tcp is not null)
        {
            return (tcp, foundFacility);
        }

        return SearchTcpInFacility(config.Facility, tcpId);
    }

    private static (Tcp?, string?) SearchTcpInFacility(FacilityConfig? facility, string tcpId)
    {
        if (facility is null)
        {
            return (null, null);
        }

        if (facility.StarsConfiguration is not null)
        {
            foreach (TcpConfig tcp in facility.StarsConfiguration.Tcps)
            {
                if (tcp.Id == tcpId)
                {
                    return (new Tcp(tcp.Subset, tcp.SectorId, tcp.Id, tcp.ParentTcpId), facility.Id);
                }
            }
        }

        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            (Tcp?, string?) result = SearchTcpInFacility(child, tcpId);
            if (result.Item1 is not null)
            {
                return result;
            }
        }

        return (null, null);
    }

    /// <summary>
    /// Finds a position by its STARS-configured TCP id anywhere in the ARTCC.
    /// </summary>
    public static PositionConfig? FindPositionByTcpId(this ArtccConfigRoot config, string tcpId) =>
        FindPositionByTcpIdInFacility(config.Facility, tcpId);

    private static PositionConfig? FindPositionByTcpIdInFacility(FacilityConfig facility, string tcpId)
    {
        foreach (PositionConfig pos in facility.Positions)
        {
            if (pos.StarsConfiguration?.TcpId == tcpId)
            {
                return pos;
            }
        }

        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            PositionConfig? result = FindPositionByTcpIdInFacility(child, tcpId);
            if (result is not null)
            {
                return result;
            }
        }

        return null;
    }

    // --- TCP shorthand expansion ---

    /// <summary>
    /// Expands STARS TCP shorthand relative to a sender position:
    ///   "2B" → "2B"  (full code, returned as-is: exactly one subset digit + one sector letter)
    ///   "G"  → "3G"  (letter only → sender's subset + letter)
    ///   "2"  → "2B"  (digit only → unique sector in that subset)
    /// Returns null if the input doesn't match any shorthand pattern or if the
    /// digit-only form is ambiguous (multiple sectors). Text longer than a TCP code
    /// ("29L", "12A") is not TCP-shaped and returns null, matching CRC's own reading of a
    /// TCP entry, so an implied entry such as a runway falls through to the scratchpad.
    /// </summary>
    public static string? ExpandTcpShorthand(this ArtccConfigRoot config, string facilityId, string input, int senderSubset)
    {
        if (string.IsNullOrEmpty(input))
        {
            return null;
        }

        if (input.Length == 2 && char.IsAsciiDigit(input[0]) && char.IsLetter(input[1]))
        {
            return input;
        }

        if (input.Length == 1 && char.IsLetter(input[0]))
        {
            return $"{senderSubset}{input}";
        }

        if (int.TryParse(input, out int subset))
        {
            List<Tcp> tcps = config.GetFacilityTcps(facilityId);
            Tcp? match = null;
            int count = 0;
            foreach (Tcp tcp in tcps)
            {
                if (tcp.Subset == subset)
                {
                    match = tcp;
                    count++;
                    if (count > 1)
                    {
                        return null;
                    }
                }
            }

            return match is not null ? $"{match.Subset}{match.SectorId}" : null;
        }

        return null;
    }

    // --- Facility lookup ---

    /// <summary>
    /// Walks the facility tree to find the facility with a given id. Returns
    /// null when not found.
    /// </summary>
    public static FacilityConfig? FindFacility(this ArtccConfigRoot config, string facilityId) => FindFacilityRec(config.Facility, facilityId);

    private static FacilityConfig? FindFacilityRec(FacilityConfig root, string facilityId)
    {
        if (root.Id == facilityId)
        {
            return root;
        }

        foreach (FacilityConfig child in root.ChildFacilities)
        {
            FacilityConfig? found = FindFacilityRec(child, facilityId);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// The facilities shown a STARS conflict alert that <paramref name="facilityId"/> owns: the facility itself, then each of
    /// its child STARS facilities in tree order — every descendant (recursively through
    /// <see cref="FacilityConfig.ChildFacilities"/>) with a facility-level <see cref="FacilityConfig.StarsConfiguration"/> or a
    /// position with a <see cref="PositionConfig.StarsConfiguration"/>. A null config, or a facility the config does not
    /// hold, gives the facility alone.
    /// </summary>
    public static IReadOnlyList<string> StarsViewingFacilities(ArtccConfigRoot? config, string facilityId)
    {
        List<string> ids = [facilityId];
        if (config?.FindFacility(facilityId) is { } facility)
        {
            CollectStarsDescendants(facility, ids);
        }

        return ids;
    }

    private static void CollectStarsDescendants(FacilityConfig facility, List<string> ids)
    {
        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            if ((child.StarsConfiguration is not null) || child.Positions.Any(p => p.StarsConfiguration is not null))
            {
                ids.Add(child.Id);
            }

            CollectStarsDescendants(child, ids);
        }
    }

    /// <summary>
    /// True when the airport's facility publishes an ATIS — i.e. the facility found for
    /// <paramref name="airportId"/> (matched on its FAA id, with a leading ICAO "K" stripped if
    /// needed) has a position named or radio-named "ATIS". Returns <see langword="true"/> when the
    /// facility cannot be resolved, so an unknown field is treated as having an ATIS — virtually
    /// every towered field broadcasts one, and suppressing the clause requires positive evidence of
    /// no ATIS.
    /// </summary>
    public static bool AirportHasAtis(this ArtccConfigRoot config, string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return true;
        }

        FacilityConfig? facility = config.FindFacility(airportId);
        if (facility is null && airportId.Length == 4 && char.ToUpperInvariant(airportId[0]) == 'K')
        {
            facility = config.FindFacility(airportId[1..]);
        }
        if (facility is null)
        {
            return true;
        }

        foreach (PositionConfig pos in facility.Positions)
        {
            if (pos.Name.Equals("ATIS", StringComparison.OrdinalIgnoreCase) || pos.RadioName.Contains("ATIS", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Returns the ASDEX config for a facility (airport).
    /// </summary>
    public static AsdexConfig? GetAsdexConfigForFacility(this ArtccConfigRoot config, string facilityId) =>
        config.FindFacility(facilityId)?.AsdexConfiguration;

    /// <summary>
    /// The facility of an airport, matched on its FAA id with a leading ICAO "K" stripped if needed; null for a blank id or
    /// an airport the config has no facility for.
    /// </summary>
    public static FacilityConfig? FindAirportFacility(this ArtccConfigRoot config, string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return null;
        }

        FacilityConfig? facility = config.FindFacility(airportId);
        if (facility is null && airportId.Length == 4 && char.ToUpperInvariant(airportId[0]) == 'K')
        {
            facility = config.FindFacility(airportId[1..]);
        }

        return facility;
    }

    /// <summary>
    /// Returns the SAAB SAID config for a facility (airport).
    /// </summary>
    public static SaidConfig? GetSaidConfigForFacility(this ArtccConfigRoot config, string facilityId) =>
        config.FindFacility(facilityId)?.SaidConfiguration;

    /// <summary>
    /// Returns the STARS config for a facility.
    /// </summary>
    public static StarsConfig? GetStarsConfigForFacility(this ArtccConfigRoot config, string facilityId) =>
        config.FindFacility(facilityId)?.StarsConfiguration;

    /// <summary>
    /// Returns the facility containing the position with the given callsign,
    /// or null when no such position exists.
    /// </summary>
    public static FacilityConfig? FindFacilityForPositionCallsign(this ArtccConfigRoot config, string callsign) =>
        FindFacilityForPositionCallsignRec(config.Facility, callsign);

    private static FacilityConfig? FindFacilityForPositionCallsignRec(FacilityConfig facility, string callsign)
    {
        foreach (PositionConfig pos in facility.Positions)
        {
            if (pos.Callsign.Equals(callsign, StringComparison.OrdinalIgnoreCase))
            {
                return facility;
            }
        }

        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            FacilityConfig? found = FindFacilityForPositionCallsignRec(child, callsign);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    // --- Coordination channels ---

    /// <summary>
    /// Builds <see cref="CoordinationChannel"/> objects for every coordination
    /// list in the facility tree rooted at <paramref name="facilityId"/>.
    /// </summary>
    public static List<CoordinationChannel> GetCoordinationChannels(this ArtccConfigRoot config, string facilityId)
    {
        FacilityConfig? facility = config.FindFacility(facilityId);
        if (facility is null)
        {
            return [];
        }

        var result = new List<CoordinationChannel>();
        CollectCoordinationChannels(config.Facility, facility, result);
        return result;
    }

    private static void CollectCoordinationChannels(FacilityConfig root, FacilityConfig facility, List<CoordinationChannel> result)
    {
        if (facility.StarsConfiguration is not null)
        {
            foreach (StarsListConfig list in facility.StarsConfiguration.Lists)
            {
                if (list.CoordinationChannel is null)
                {
                    continue;
                }

                CoordinationChannelConfig cc = list.CoordinationChannel;
                var sendingTcps = new List<Tcp>();
                foreach (string tcpId in cc.SendingTcpIds)
                {
                    (Tcp? tcp, string? _) = SearchTcpInFacility(root, tcpId);
                    if (tcp is not null)
                    {
                        sendingTcps.Add(tcp);
                    }
                }

                var receivers = new List<CoordinationReceiver>();
                foreach (CoordinationReceiverConfig r in cc.Receivers)
                {
                    (Tcp? tcp, string? _) = SearchTcpInFacility(root, r.ReceivingTcpId);
                    if (tcp is not null)
                    {
                        receivers.Add(new CoordinationReceiver(tcp, r.AutoAcknowledge));
                    }
                }

                result.Add(
                    new CoordinationChannel
                    {
                        Id = cc.Id,
                        ListId = list.Id,
                        Title = list.Title,
                        SendingTcps = sendingTcps,
                        Receivers = receivers,
                    }
                );
            }
        }

        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            CollectCoordinationChannels(root, child, result);
        }
    }

    // --- Asdex / TowerCab airport collection ---

    /// <summary>
    /// Collects all ASDEX airports declared anywhere in the facility tree.
    /// Uses <paramref name="fixes"/> to look up airport coordinates when a tower-cab override
    /// isn't present; a <see langword="null"/> database skips that lookup.
    /// </summary>
    public static List<AsdexAirportInfo> GetAllAsdexAirports(this ArtccConfigRoot config, NavigationDatabase? fixes)
    {
        var result = new List<AsdexAirportInfo>();
        CollectAsdexAirports(config.Facility, fixes, result);
        return result;
    }

    // SAID config carries no visibility range (unlike ASDE-X), so surface gating falls back to the
    // ASDE-X default range. The vertical limit is not config-driven — CrcVisibilityTracker applies a
    // fixed 2,500 ft AGL surface-display ceiling.
    private const double SaidDefaultRange = 15;

    /// <summary>
    /// Collects all SAAB SAID airports declared anywhere in the facility tree. Coordinates come
    /// from <c>SaabConfiguration.TowerLocation</c>, falling back to the facility's indexed
    /// position looked up in <paramref name="fixes"/>. Only the <see cref="SaidVendor.Saab"/> vendor
    /// is emitted (the only one CRC 2.17 renders); other vendors parse but produce no SAID airport.
    /// </summary>
    public static List<SaidAirportInfo> GetAllSaidAirports(this ArtccConfigRoot config, NavigationDatabase? fixes)
    {
        var result = new List<SaidAirportInfo>();
        CollectSaidAirports(config.Facility, fixes, result);
        return result;
    }

    /// <summary>
    /// Collects all TowerCab airports declared anywhere in the facility tree, looking up a
    /// facility's position in <paramref name="fixes"/>.
    /// </summary>
    public static List<TowerCabAirportInfo> GetAllTowerCabAirports(this ArtccConfigRoot config, NavigationDatabase? fixes)
    {
        var result = new List<TowerCabAirportInfo>();
        CollectTowerCabAirports(config.Facility, fixes, result);
        return result;
    }

    private static void CollectAsdexAirports(FacilityConfig facility, NavigationDatabase? fixes, List<AsdexAirportInfo> result)
    {
        if (facility.AsdexConfiguration is { } asdex)
        {
            (double lat, double lon) = GetFacilityLocation(facility, fixes);
            if (lat != 0 || lon != 0)
            {
                result.Add(new AsdexAirportInfo(facility.Id, lat, lon, asdex.TargetVisibilityRange, asdex.TargetVisibilityCeiling));
            }
        }

        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            CollectAsdexAirports(child, fixes, result);
        }
    }

    private static void CollectSaidAirports(FacilityConfig facility, NavigationDatabase? fixes, List<SaidAirportInfo> result)
    {
        if (facility.SaidConfiguration is { Vendor: SaidVendor.Saab, SaabConfiguration: { } saab })
        {
            TowerLocationConfig? tower = saab.TowerLocation;
            (double lat, double lon) =
                (tower is not null) && ((tower.Lat != 0) || (tower.Lon != 0)) ? (tower.Lat, tower.Lon) : GetFacilityLocation(facility, fixes);

            if (lat != 0 || lon != 0)
            {
                result.Add(new SaidAirportInfo(facility.Id, lat, lon, SaidDefaultRange));
            }
        }

        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            CollectSaidAirports(child, fixes, result);
        }
    }

    private static void CollectTowerCabAirports(FacilityConfig facility, NavigationDatabase? fixes, List<TowerCabAirportInfo> result)
    {
        if (facility.TowerCabConfiguration is { } tcab)
        {
            (double lat, double lon) = GetFacilityLocation(facility, fixes);
            if (lat != 0 || lon != 0)
            {
                result.Add(new TowerCabAirportInfo(facility.Id, lat, lon, tcab.AircraftVisibilityCeiling));
            }
        }

        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            CollectTowerCabAirports(child, fixes, result);
        }
    }

    private static (double Lat, double Lon) GetFacilityLocation(FacilityConfig facility, NavigationDatabase? fixes)
    {
        if (facility.TowerCabConfiguration?.TowerLocation is { } loc)
        {
            return (loc.Lat, loc.Lon);
        }

        if (fixes is null)
        {
            return (0, 0);
        }

        (double Lat, double Lon)? pos = fixes.GetAirportPosition(facility.Id);
        return pos is not null ? (pos.Value.Lat, pos.Value.Lon) : (0, 0);
    }

    // --- Strip bays ---

    /// <summary>
    /// Returns the strip bay matching the given user-typed name within a facility,
    /// using a case- and whitespace-insensitive match.
    /// </summary>
    public static StripBayConfig? GetStripBay(this ArtccConfigRoot config, string facilityId, string bayName) =>
        MatchBayInFacility(config.FindFacility(facilityId), bayName);

    private static StripBayConfig? MatchBayInFacility(FacilityConfig? facility, string bayName)
    {
        FlightStripsConfig? stripsConfig = facility?.FlightStripsConfiguration;
        if (stripsConfig is null)
        {
            return null;
        }

        StripBayConfig? direct = stripsConfig.StripBays.FirstOrDefault(b => b.Name.Equals(bayName, StringComparison.OrdinalIgnoreCase));
        if (direct is not null)
        {
            return direct;
        }

        string normalized = StripWhitespace(bayName);
        return stripsConfig.StripBays.FirstOrDefault(b => StripWhitespace(b.Name).Equals(normalized, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// All strip bays a controller at the given position would see in vStrips:
    /// the position's own facility's bays plus any external bays linked from
    /// other facilities.
    /// </summary>
    public static IReadOnlyList<AccessibleBay> GetAllAccessibleStripBays(this ArtccConfigRoot config, string positionCallsign)
    {
        FacilityConfig? ownerFacility = config.FindFacilityForPositionCallsign(positionCallsign);
        if (ownerFacility is null)
        {
            return [];
        }

        var result = new List<AccessibleBay>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (StripBayConfig bay in ownerFacility.FlightStripsConfiguration?.StripBays ?? [])
        {
            if (seen.Add(bay.Id))
            {
                result.Add(new AccessibleBay(ownerFacility, bay, IsExternal: false));
            }
        }

        foreach (ExternalStripBayConfig ext in ownerFacility.FlightStripsConfiguration?.ExternalBays ?? [])
        {
            FacilityConfig? extFacility = config.FindFacility(ext.FacilityId);
            StripBayConfig? extBay = extFacility?.FlightStripsConfiguration?.StripBays.FirstOrDefault(b => b.Id == ext.BayId);
            if (extFacility is not null && extBay is not null && seen.Add(extBay.Id))
            {
                result.Add(new AccessibleBay(extFacility, extBay, IsExternal: true));
            }
        }

        return result;
    }

    /// <summary>
    /// Every strip bay a command issued from the given position may target: the
    /// union of all bays owned by every facility in
    /// <see cref="GetAccessibleStripFacilities"/>, in that same order (own
    /// facility first, then linked, then descendants). Broader than
    /// <see cref="GetAllAccessibleStripBays"/>, which is the *display* set for
    /// the position's own strips window — this is the *authorization* set, so a
    /// strips tab opened for another accessible facility can act on all of that
    /// facility's bays, not just the ones the own facility happens to link.
    /// <see cref="AccessibleBay.IsExternal"/> means "not the position's own
    /// facility", matching the display set's meaning.
    /// </summary>
    public static IReadOnlyList<AccessibleBay> GetAllCommandTargetableStripBays(this ArtccConfigRoot config, string positionCallsign)
    {
        FacilityConfig? ownFacility = config.FindFacilityForPositionCallsign(positionCallsign);
        if (ownFacility is null)
        {
            return [];
        }

        var result = new List<AccessibleBay>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (AccessibleFacility accessible in config.GetAccessibleStripFacilities(positionCallsign))
        {
            FacilityConfig? facility = config.FindFacility(accessible.FacilityId);
            if (facility is null)
            {
                continue;
            }
            foreach (StripBayConfig bay in facility.FlightStripsConfiguration?.StripBays ?? [])
            {
                if (seen.Add(bay.Id))
                {
                    result.Add(new AccessibleBay(facility, bay, IsExternal: facility.Id != ownFacility.Id));
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Looks up an accessible strip bay by user-typed name (case- and
    /// whitespace-insensitive).
    /// </summary>
    public static AccessibleBay? GetAccessibleStripBay(this ArtccConfigRoot config, string positionCallsign, string facilityId, string bayName)
    {
        IReadOnlyList<AccessibleBay> bays = config.GetAllCommandTargetableStripBays(positionCallsign);
        if (bays.Count == 0)
        {
            return null;
        }

        foreach (AccessibleBay entry in bays)
        {
            if (
                entry.Owner.Id.Equals(facilityId, StringComparison.OrdinalIgnoreCase)
                && entry.Bay.Name.Equals(bayName, StringComparison.OrdinalIgnoreCase)
            )
            {
                return entry;
            }
        }

        string normalized = StripWhitespace(bayName);
        foreach (AccessibleBay entry in bays)
        {
            if (
                entry.Owner.Id.Equals(facilityId, StringComparison.OrdinalIgnoreCase)
                && StripWhitespace(entry.Bay.Name).Equals(normalized, StringComparison.OrdinalIgnoreCase)
            )
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>
    /// Finds the first own (non-external) accessible bay whose name starts with
    /// <paramref name="namePrefix"/> (case- and whitespace-insensitive).
    /// </summary>
    public static AccessibleBay? FindFirstOwnBayWithNamePrefix(this ArtccConfigRoot config, string positionCallsign, string namePrefix)
    {
        if (string.IsNullOrEmpty(namePrefix))
        {
            return null;
        }

        IReadOnlyList<AccessibleBay> bays = config.GetAllAccessibleStripBays(positionCallsign);
        if (bays.Count == 0)
        {
            return null;
        }

        string normalizedPrefix = StripWhitespace(namePrefix);
        foreach (AccessibleBay entry in bays)
        {
            if (entry.IsExternal)
            {
                continue;
            }

            if (StripWhitespace(entry.Bay.Name).StartsWith(normalizedPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }
        return null;
    }

    /// <summary>
    /// Reverse lookup: finds a strip bay a command from this position may target,
    /// by its opaque id (ULID). Searches the command-targetable set so a bay in
    /// another accessible facility resolves — callers need the owning facility to
    /// build the facility-qualified bay token.
    /// </summary>
    public static AccessibleBay? GetAccessibleStripBayById(this ArtccConfigRoot config, string positionCallsign, string bayId)
    {
        IReadOnlyList<AccessibleBay> bays = config.GetAllCommandTargetableStripBays(positionCallsign);
        foreach (AccessibleBay entry in bays)
        {
            if (entry.Bay.Id == bayId)
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>
    /// Lists every facility the controller at <paramref name="positionCallsign"/>
    /// can open a strips view for: the position's own facility, any descendant
    /// facility with flight-strips configuration, and any facility the own
    /// facility links a bay from (<see cref="FlightStripsConfig.ExternalBays"/>).
    /// The linked hop is what lets an OAK tower open NorCal's bays — OAK's
    /// config links NCT bays for scanning, so NCT's strips are viewable rather
    /// than write-only. One hop only: the linked facility's own external links
    /// are not followed.
    /// </summary>
    public static IReadOnlyList<AccessibleFacility> GetAccessibleStripFacilities(this ArtccConfigRoot config, string positionCallsign)
    {
        FacilityConfig? ownFacility = config.FindFacilityForPositionCallsign(positionCallsign);
        if (ownFacility is null)
        {
            return [];
        }

        var result = new List<AccessibleFacility>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        CollectStripFacilities(ownFacility, studentFacilityId: ownFacility.Id, result, seen);

        foreach (ExternalStripBayConfig ext in ownFacility.FlightStripsConfiguration?.ExternalBays ?? [])
        {
            if (seen.Contains(ext.FacilityId))
            {
                continue;
            }
            FacilityConfig? linked = config.FindFacility(ext.FacilityId);
            if (linked?.FlightStripsConfiguration is null || linked.FlightStripsConfiguration.StripBays.Count == 0)
            {
                continue;
            }
            seen.Add(linked.Id);
            result.Add(new AccessibleFacility(linked.Id, linked.Name, IsStudentFacility: false));
        }

        return result;
    }

    private static void CollectStripFacilities(
        FacilityConfig facility,
        string studentFacilityId,
        List<AccessibleFacility> result,
        HashSet<string> seen
    )
    {
        if (facility.FlightStripsConfiguration is not null && facility.FlightStripsConfiguration.StripBays.Count > 0 && seen.Add(facility.Id))
        {
            result.Add(new AccessibleFacility(facility.Id, facility.Name, IsStudentFacility: facility.Id == studentFacilityId));
        }

        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            CollectStripFacilities(child, studentFacilityId, result, seen);
        }
    }

    /// <summary>
    /// Lists every facility the controller at <paramref name="positionCallsign"/>
    /// can open a vTDLS view for: the position's own facility and its descendants,
    /// keeping any that has a TDLS configuration of its own *or* a descendant that
    /// does. The latter is upstream's consolidated parent page — working NCT
    /// top-down, NCT itself is selectable and shows the DCL/PDC lists of
    /// SFO/OAK/SJC/SMF/RNO together. Keyed on TDLS configuration, not strip bays,
    /// so a TDLS facility without a strip bay is still listed.
    /// </summary>
    public static IReadOnlyList<AccessibleTdlsFacility> GetAccessibleTdlsFacilities(this ArtccConfigRoot config, string positionCallsign)
    {
        FacilityConfig? ownFacility = config.FindFacilityForPositionCallsign(positionCallsign);
        if (ownFacility is null)
        {
            return [];
        }

        var result = new List<AccessibleTdlsFacility>();
        CollectTdlsFacilities(ownFacility, studentFacilityId: ownFacility.Id, result);
        return result;
    }

    private static void CollectTdlsFacilities(FacilityConfig facility, string studentFacilityId, List<AccessibleTdlsFacility> result)
    {
        var members = new List<string>();
        CollectTdlsMemberIds(facility, members);
        if (members.Count > 0)
        {
            result.Add(new AccessibleTdlsFacility(facility.Id, facility.Name, IsStudentFacility: facility.Id == studentFacilityId, members));
        }

        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            CollectTdlsFacilities(child, studentFacilityId, result);
        }
    }

    private static void CollectTdlsMemberIds(FacilityConfig facility, List<string> members)
    {
        if (facility.TdlsConfiguration is not null)
        {
            members.Add(facility.Id);
        }

        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            CollectTdlsMemberIds(child, members);
        }
    }

    private static string StripWhitespace(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (char ch in s)
        {
            if (!char.IsWhiteSpace(ch))
            {
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }

    // --- Video map / area helpers ---

    /// <summary>
    /// Walks the facility tree and returns the first facility (self or descendant)
    /// with a STARS configuration. Used as a fallback when no airport-specific
    /// STARS facility is found.
    /// </summary>
    public static FacilityConfig? FindFirstStarsFacility(this ArtccConfigRoot config) => FindFirstStarsFacilityRec(config.Facility);

    private static FacilityConfig? FindFirstStarsFacilityRec(FacilityConfig facility)
    {
        if (facility.StarsConfiguration is not null)
        {
            return facility;
        }

        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            FacilityConfig? found = FindFirstStarsFacilityRec(child);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// Finds the nearest ancestor (or self) with a StarsConfiguration for a given
    /// airport facility ID. E.g. OAK → NCT (parent TRACON).
    /// </summary>
    public static FacilityConfig? FindStarsFacilityForAirport(this ArtccConfigRoot config, string airportId)
    {
        var path = new List<FacilityConfig>();
        if (!FindFacilityPath(config.Facility, airportId, path))
        {
            return null;
        }

        for (int i = path.Count - 1; i >= 0; i--)
        {
            if (path[i].StarsConfiguration is not null)
            {
                return path[i];
            }
        }

        return null;
    }

    /// <summary>
    /// Builds the path from <paramref name="current"/> to a target facility
    /// id. Returns true when the target is found; <paramref name="path"/> then
    /// contains the chain of facilities root → target.
    /// </summary>
    public static bool FindFacilityPath(FacilityConfig current, string targetId, List<FacilityConfig> path)
    {
        path.Add(current);

        if (current.Id.Equals(targetId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (FacilityConfig child in current.ChildFacilities)
        {
            if (FindFacilityPath(child, targetId, path))
            {
                return true;
            }
        }

        path.RemoveAt(path.Count - 1);
        return false;
    }

    /// <summary>
    /// Resolves an airport's position TCP codes by finding its positions' TCP
    /// IDs and looking them up in the STARS facility's TCP table.
    /// </summary>
    public static HashSet<string> ResolveAirportTcpCodes(this ArtccConfigRoot config, FacilityConfig starsFacility, string airportId)
    {
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        FacilityConfig? airport = config.FindFacility(airportId);
        if (airport is null || starsFacility.StarsConfiguration is null)
        {
            return codes;
        }

        var tcpIds = new HashSet<string>();
        foreach (PositionConfig pos in airport.Positions)
        {
            if (pos.StarsConfiguration is { TcpId: { Length: > 0 } tcpId })
            {
                tcpIds.Add(tcpId);
            }
        }

        foreach (TcpConfig tcp in starsFacility.StarsConfiguration.Tcps)
        {
            if (tcpIds.Contains(tcp.Id))
            {
                codes.Add($"{tcp.Subset}{tcp.SectorId}");
            }
        }

        return codes;
    }

    /// <summary>
    /// Searches the entire facility tree for a position whose
    /// <c>StarsConfiguration.TcpId</c> matches the given TCP ID.
    /// </summary>
    public static PositionConfig? FindPositionByTcpIdInTree(this ArtccConfigRoot config, string tcpId) =>
        FindPositionByTcpIdInTreeRec(config.Facility, tcpId);

    private static PositionConfig? FindPositionByTcpIdInTreeRec(FacilityConfig facility, string tcpId)
    {
        foreach (PositionConfig pos in facility.Positions)
        {
            if (pos.StarsConfiguration is not null && pos.StarsConfiguration.TcpId == tcpId)
            {
                return pos;
            }
        }

        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            PositionConfig? found = FindPositionByTcpIdInTreeRec(child, tcpId);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// Finds the position that owns a TCP code, then returns its STARS area's
    /// <c>UnderlyingAirports</c> list.
    /// </summary>
    public static List<string> ResolveAirportsForTcpCode(this ArtccConfigRoot config, FacilityConfig starsFacility, string tcpCode) =>
        config.ResolveStarsAreaForTcpCode(starsFacility, tcpCode)?.UnderlyingAirports ?? [];

    /// <summary>
    /// Finds the position that owns a TCP code and returns the STARS area that position is
    /// assigned to. A position maps to exactly one area, so callers needing more than the
    /// underlying-airport list — the display gates, the tower list — resolve through here.
    /// Returns null when the TCP code is malformed or resolves to no configured area.
    /// </summary>
    public static StarsAreaConfig? ResolveStarsAreaForTcpCode(this ArtccConfigRoot config, FacilityConfig starsFacility, string tcpCode)
    {
        if (tcpCode.Length < 2 || starsFacility.StarsConfiguration is null)
        {
            return null;
        }

        if (!int.TryParse(tcpCode[..^1], out int subset))
        {
            return null;
        }

        string sectorId = tcpCode[^1..];

        string? tcpId = null;
        foreach (TcpConfig tcp in starsFacility.StarsConfiguration.Tcps)
        {
            if (tcp.Subset == subset && tcp.SectorId.Equals(sectorId, StringComparison.OrdinalIgnoreCase))
            {
                tcpId = tcp.Id;
                break;
            }
        }

        if (tcpId is null)
        {
            return null;
        }

        PositionConfig? position = config.FindPositionByTcpIdInTree(tcpId);
        if (position?.StarsConfiguration is null || string.IsNullOrEmpty(position.StarsConfiguration.AreaId))
        {
            return null;
        }

        foreach (StarsAreaConfig area in starsFacility.StarsConfiguration.Areas)
        {
            if (area.Id == position.StarsConfiguration.AreaId)
            {
                return area;
            }
        }

        return null;
    }

    // --- Consolidation ---

    /// <summary>
    /// Returns all TCPs for a facility (used by StarsConsolidation).
    /// </summary>
    public static List<Tcp> GetFacilityTcps(this ArtccConfigRoot config, string facilityId)
    {
        FacilityConfig? facility = config.FindFacility(facilityId);
        if (facility?.StarsConfiguration is null)
        {
            return [];
        }

        return [.. facility.StarsConfiguration.Tcps.Select(tc => new Tcp(tc.Subset, tc.SectorId, tc.Id, tc.ParentTcpId))];
    }

    /// <summary>
    /// Builds consolidation items for all TCPs in a facility.
    /// </summary>
    public static List<ConsolidationItem> GetConsolidationItems(
        this ArtccConfigRoot config,
        string facilityId,
        Func<Tcp, bool> isAttended,
        ConsolidationState? manualOverrides = null
    )
    {
        List<Tcp> allTcps = config.GetFacilityTcps(facilityId);
        if (allTcps.Count == 0)
        {
            return [];
        }

        bool autoConsolidate = config.IsAutoConsolidation(facilityId);
        return ConsolidationEngine.GetConsolidationItems(allTcps, autoConsolidate, isAttended, manualOverrides);
    }

    /// <summary>
    /// Returns <paramref name="tcp"/> plus the descendants whose airspace currently folds
    /// into it (skipping independently attended TCPs and ones with their own override).
    /// </summary>
    public static List<Tcp> GetConsolidatedDescendants(
        this ArtccConfigRoot config,
        string facilityId,
        Tcp tcp,
        Func<Tcp, bool> isAttended,
        ConsolidationState? manualOverrides
    )
    {
        List<Tcp> allTcps = config.GetFacilityTcps(facilityId);
        if (allTcps.Count == 0)
        {
            return [];
        }

        return ConsolidationEngine.GetConsolidatedDescendants(allTcps, tcp, isAttended, manualOverrides);
    }

    /// <summary>
    /// Returns the TCPs that would consolidate under <paramref name="tcp"/> if
    /// it were the only attended position in the facility.
    /// </summary>
    public static List<Tcp> GetDefaultConsolidation(this ArtccConfigRoot config, string facilityId, Tcp tcp)
    {
        List<Tcp> allTcps = config.GetFacilityTcps(facilityId);
        if (allTcps.Count == 0)
        {
            return [];
        }

        return ConsolidationEngine.GetDefaultConsolidation(allTcps, tcp);
    }

    /// <summary>
    /// Returns the attended TCP that currently owns <paramref name="tcp"/> via
    /// consolidation, or null when no attended owner can be resolved.
    /// </summary>
    public static Tcp? GetConsolidationOwner(
        this ArtccConfigRoot config,
        string facilityId,
        Tcp tcp,
        Func<Tcp, bool> isAttended,
        ConsolidationState? manualOverrides = null
    )
    {
        List<Tcp> allTcps = config.GetFacilityTcps(facilityId);
        if (allTcps.Count == 0)
        {
            return null;
        }

        bool autoConsolidate = config.IsAutoConsolidation(facilityId);
        return ConsolidationEngine.GetConsolidationOwner(allTcps, autoConsolidate, tcp, isAttended, manualOverrides);
    }

    /// <summary>
    /// Returns whether the facility has automatic consolidation enabled.
    /// </summary>
    public static bool IsAutoConsolidation(this ArtccConfigRoot config, string facilityId) =>
        config.FindFacility(facilityId)?.StarsConfiguration?.AutomaticConsolidation ?? false;

    /// <summary>
    /// The altitude a bare takeoff clearance gives an IFR departure filed on <paramref name="filedRoute"/>, as vTDLS fills
    /// the clearance from the departure airport's TDLS config. The route splits at spaces, dots and plus signs; its first
    /// token is the SID, its second the transition hint. The SID entry is the first of that name in the airport's SID list,
    /// then in each ops config's in list order; only when none has that name, and the token ends in a version digit, the
    /// first entry of the same base name (a renumbered SID still filed, or still configured, under the old version). The
    /// transition is the one whose first route point is the hint, else the one so named, else the SID's first. Its defaults
    /// decide: a climb-via text puts a climb via in force, its "EXC(EPT) MAINT(AIN) X" altitude the "except maintain" (no
    /// altitude: to the SID's published top); otherwise a parsable initial altitude is a maintain; otherwise none. A
    /// placeholder ("- - - -") is no value. The facility's initial-altitude menu never takes part. None when the airport has
    /// no TDLS config or the SID is not configured. This is the facility default: the altitude of a PDC sent to the aircraft
    /// (<see cref="GetSentPdcDepartureAltitude"/>, <see cref="AircraftProcedure.SentPdcAltitudeKind"/>) comes first.
    /// </summary>
    public static TdlsDepartureAltitude GetSidDepartureAltitude(this ArtccConfigRoot? config, string departureAirportId, string? filedRoute)
    {
        if ((config?.Facility is null) || string.IsNullOrWhiteSpace(departureAirportId))
        {
            return TdlsDepartureAltitude.None;
        }

        string[] tokens = (filedRoute ?? "").Split([' ', '.', '+'], StringSplitOptions.RemoveEmptyEntries);
        TdlsConfig? tdls = FindTdlsConfigForAirport(config.Facility, NormalizeFaaAirport(departureAirportId));
        if ((tdls is null) || (tokens.Length == 0))
        {
            return TdlsDepartureAltitude.None;
        }

        string sidId = tokens[0];
        List<TdlsSidConfig> sids = [.. tdls.Sids, .. tdls.OpConfigs.SelectMany(c => c.Sids)];
        TdlsSidConfig? sid = sids.FirstOrDefault(s => s.Name.Equals(sidId, StringComparison.OrdinalIgnoreCase));
        if ((sid is null) && char.IsDigit(sidId[^1]))
        {
            string baseName = NavigationDatabase.StripTrailingDigits(sidId);
            sid = sids.FirstOrDefault(s => NavigationDatabase.StripTrailingDigits(s.Name).Equals(baseName, StringComparison.OrdinalIgnoreCase));
        }

        string? hint = tokens.Length > 1 ? tokens[1] : null;
        TdlsSidTransitionConfig? transition = sid is null ? null : SelectedTransition(sid, hint);
        return transition is null ? TdlsDepartureAltitude.None : TransitionDepartureAltitude(transition);
    }

    /// <summary>
    /// The transition vTDLS selects for <paramref name="sid"/> from the filed route's transition hint: the one whose first
    /// route point is the hint, else the one so named, else the SID's first. A placeholder name or first route point names
    /// no fix and never matches.
    /// </summary>
    private static TdlsSidTransitionConfig? SelectedTransition(TdlsSidConfig sid, string? hint) =>
        ((hint is null) ? null : sid.Transitions.FirstOrDefault(t => TransitionCandidateMatches(t.FirstRoutePoint, hint)))
        ?? ((hint is null) ? null : sid.Transitions.FirstOrDefault(t => TransitionCandidateMatches(t.Name, hint)))
        ?? sid.Transitions.FirstOrDefault();

    private static bool TransitionCandidateMatches(string? candidate, string hint) =>
        !TdlsPlaceholder.IsPlaceholder(candidate) && candidate.Trim().Equals(hint, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What <paramref name="transition"/>'s defaults give a bare takeoff clearance: its climb-via text a climb via (a
    /// climb via suppresses the maintain, as in vTDLS), else its initial altitude a maintain, else none.
    /// </summary>
    private static TdlsDepartureAltitude TransitionDepartureAltitude(TdlsSidTransitionConfig transition)
    {
        if (!TdlsPlaceholder.IsPlaceholder(transition.DefaultClimbvia))
        {
            Match exceptMaintain = ExceptMaintainRegex().Match(transition.DefaultClimbvia);
            return TdlsDepartureAltitude.ClimbVia(exceptMaintain.Success ? ParseTdlsAltitudeFt(exceptMaintain.Groups[1].Value) : null);
        }

        return (!TdlsPlaceholder.IsPlaceholder(transition.DefaultInitialAlt) && (ParseTdlsAltitudeFt(transition.DefaultInitialAlt) is { } initial))
            ? TdlsDepartureAltitude.Maintain(initial)
            : TdlsDepartureAltitude.None;
    }

    /// <summary>
    /// The top altitude a bare climb via on <paramref name="sidId"/> climbs to, from the departure airport's TDLS config.
    /// The SID's entry is looked up in the airport's TDLS SID list, then in each op config's SID list in order (OAK and SFO
    /// keep their SIDs only there); within an entry the transition is <paramref name="transitionId"/>, else the SID's
    /// "- - - -" (no-transition) entry, else the first transition carrying a value. That transition's climb-via text
    /// "EXC(EPT) MAINT(AIN) (altitude)" gives the top, an ATC-assigned one; otherwise its initial altitude does. The first
    /// entry that yields one wins. The exact name is tried first and its result stands, null included. Only when no entry of
    /// that name exists at all is the same SID tried under a different version (its name without the trailing version
    /// digits), the first such entry in list order winning: a renumbered SID still filed, or still configured, under the old
    /// version. The facility's initial-altitude menu never takes part. Null when no entry yields one (a plain "CLIMB VIA
    /// SID" with no initial altitude, an unknown SID, or no TDLS config).
    /// </summary>
    public static TdlsSidTopAltitude? GetSidTdlsTopAltitude(
        this ArtccConfigRoot? config,
        string departureAirportId,
        string? sidId,
        string? transitionId
    )
    {
        if ((config?.Facility is null) || string.IsNullOrWhiteSpace(departureAirportId) || string.IsNullOrWhiteSpace(sidId))
        {
            return null;
        }

        TdlsConfig? tdls = FindTdlsConfigForAirport(config.Facility, NormalizeFaaAirport(departureAirportId));
        if (tdls is null)
        {
            return null;
        }

        List<List<TdlsSidConfig>> sidLists = [tdls.Sids, .. tdls.OpConfigs.Select(c => c.Sids)];
        if (sidLists.SelectMany(l => l).Any(s => s.Name.Equals(sidId, StringComparison.OrdinalIgnoreCase)))
        {
            return FindSidTopAltitude(sidLists, sid => sid.Name.Equals(sidId, StringComparison.OrdinalIgnoreCase), transitionId);
        }

        string baseName = NavigationDatabase.StripTrailingDigits(sidId);
        return FindSidTopAltitude(
            sidLists,
            sid => NavigationDatabase.StripTrailingDigits(sid.Name).Equals(baseName, StringComparison.OrdinalIgnoreCase),
            transitionId
        );
    }

    /// <summary>
    /// The first top altitude among the SID entries matching <paramref name="matches"/>, in list order: each entry's
    /// <paramref name="transitionId"/> transition, else its "- - - -" (no-transition) entry, else the first transition
    /// carrying one.
    /// </summary>
    private static TdlsSidTopAltitude? FindSidTopAltitude(List<List<TdlsSidConfig>> sidLists, Func<TdlsSidConfig, bool> matches, string? transitionId)
    {
        foreach (TdlsSidConfig sid in sidLists.SelectMany(l => l).Where(matches))
        {
            if ((SidTopTransition(sid, transitionId) is { } transition) && (TransitionTopAltitude(transition) is { } top))
            {
                return top;
            }
        }

        return null;
    }

    /// <summary>
    /// The transition of <paramref name="sid"/> a climb via reads its top from: <paramref name="transitionId"/>, else the
    /// "- - - -" (no-transition) entry, else the first transition carrying a top altitude.
    /// </summary>
    private static TdlsSidTransitionConfig? SidTopTransition(TdlsSidConfig sid, string? transitionId) =>
        sid.Transitions.FirstOrDefault(t => (transitionId is not null) && t.Name.Trim().Equals(transitionId, StringComparison.OrdinalIgnoreCase))
        ?? sid.Transitions.FirstOrDefault(t => t.Name.Trim() == TdlsNoTransitionName)
        ?? sid.Transitions.FirstOrDefault(t => TransitionTopAltitude(t) is not null);

    /// <summary>
    /// The climb-via text's "EXC MAINT" altitude on <paramref name="transition"/>, else its initial altitude; null when
    /// neither parses.
    /// </summary>
    private static TdlsSidTopAltitude? TransitionTopAltitude(TdlsSidTransitionConfig transition)
    {
        Match exceptMaintain = ExceptMaintainRegex().Match(transition.DefaultClimbvia ?? "");
        if (exceptMaintain.Success && (ParseTdlsAltitudeFt(exceptMaintain.Groups[1].Value) is { } assigned))
        {
            return new TdlsSidTopAltitude(assigned, IsExceptMaintain: true);
        }

        return ParseTdlsAltitudeFt(transition.DefaultInitialAlt) is { } initial ? new TdlsSidTopAltitude(initial, IsExceptMaintain: false) : null;
    }

    /// <summary>
    /// What a sent PDC's <paramref name="climbvia"/> and Maintain (<paramref name="initialAlt"/>) texts clear the aircraft to
    /// fly after takeoff. The climb-via text governs (7110.65 14-1-3.a.4): any climb-via text is a climb via, its "EXC(EPT)
    /// MAINT(AIN) X" the "except maintain" even beside a different Maintain; a Maintain beside a bare climb via is the
    /// "except maintain" ("climb via SID except maintain"); with neither, to the SID's published top. With no climb-via
    /// text a parsable Maintain is a maintain; otherwise none. A placeholder ("- - - -") is no value.
    /// </summary>
    public static TdlsDepartureAltitude GetSentPdcDepartureAltitude(string? climbvia, string? initialAlt)
    {
        int? maintain = TdlsPlaceholder.IsPlaceholder(initialAlt) ? null : ParseTdlsAltitudeFt(initialAlt);
        if (TdlsPlaceholder.IsPlaceholder(climbvia))
        {
            return maintain is { } altitude ? TdlsDepartureAltitude.Maintain(altitude) : TdlsDepartureAltitude.None;
        }

        Match exceptMaintain = ExceptMaintainRegex().Match(climbvia);
        return TdlsDepartureAltitude.ClimbVia((exceptMaintain.Success ? ParseTdlsAltitudeFt(exceptMaintain.Groups[1].Value) : null) ?? maintain);
    }

    /// <summary>
    /// A TDLS climb-via text's "except maintain" clause, e.g. "CLB VIA SID EXC MAINT 10000FT"; group 1 is the altitude.
    /// "Except" is any of EXC, EXCPT, EXCEPT, EXPT and EXP, "maintain" any of MAINT, MAINTAIN and MTN, as facility texts
    /// write them ("CLIMB VIA SID EXCPT MTN 7000", "CLIMB VIA SID EXP MTN 4000"). Inside the Climbvia field EXP can only
    /// mean except: Expect has its own field.
    /// </summary>
    [GeneratedRegex(@"\bEX(?:C(?:EPT|PT)?|PT?)\s+(?:MAINT(?:AIN)?|MTN)\s+(\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex ExceptMaintainRegex();

    /// <summary>
    /// A TDLS maintain altitude: feet ("5000", "10,000", "5000FT", "5000 FT") or a flight level ("FL190"), optionally with
    /// a leading MAINTAIN and a trailing period; group <c>level</c> is a flight level, group <c>feet</c> feet.
    /// </summary>
    [GeneratedRegex(@"^(?:MAINTAIN\s+)?(?:FL(?<level>\d{1,3})|(?<feet>\d{1,3}(?:,\d{3})+|\d+)\s*(?:FT)?)\.?$", RegexOptions.IgnoreCase)]
    private static partial Regex TdlsAltitudeRegex();

    private static TdlsConfig? FindTdlsConfigForAirport(FacilityConfig facility, string normalizedAirport)
    {
        if (facility.TdlsConfiguration is not null && NormalizeFaaAirport(facility.Id).Equals(normalizedAirport, StringComparison.OrdinalIgnoreCase))
        {
            return facility.TdlsConfiguration;
        }

        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            TdlsConfig? found = FindTdlsConfigForAirport(child, normalizedAirport);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static string NormalizeFaaAirport(string airportId) => airportId.Length == 4 && (airportId[0] is 'K' or 'k') ? airportId[1..] : airportId;

    /// <summary>
    /// The feet of a TDLS altitude in any spelling the live configs use: full feet ("5000", "10,000", "5000FT", "5000 FT"),
    /// a flight level ("FL190"), or either with a leading MAINTAIN or a trailing period; null for blank, zero, malformed or
    /// out-of-range text.
    /// </summary>
    private static int? ParseTdlsAltitudeFt(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        Match match = TdlsAltitudeRegex().Match(raw.Trim());
        if (!match.Success)
        {
            return null;
        }

        if (match.Groups["level"].Success)
        {
            return int.TryParse(match.Groups["level"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int level) && (level > 0)
                ? level * 100
                : null;
        }

        string feet = match.Groups["feet"].Value.Replace(",", "", StringComparison.Ordinal);
        if (!int.TryParse(feet, NumberStyles.None, CultureInfo.InvariantCulture, out int altitude))
        {
            return null;
        }

        return altitude > 0 ? altitude : null;
    }
}

/// <summary>
/// Which clearance a SID transition's TDLS defaults, or a sent PDC, give a bare takeoff clearance. Persisted by ordinal in
/// snapshots (<see cref="Simulation.Snapshots.AircraftProcedureDto"/>); append new members last.
/// </summary>
public enum TdlsDepartureAltitudeKind
{
    /// <summary>No value: neither a climb-via text nor a parsable initial altitude, or no configured SID.</summary>
    None,

    /// <summary>An initial altitude to climb to and maintain.</summary>
    Maintain,

    /// <summary>A climb via in force from takeoff.</summary>
    ClimbVia,
}

/// <summary>
/// What a bare takeoff clearance gives an IFR departure from its SID transition's TDLS defaults
/// (<see cref="ArtccConfigResolver.GetSidDepartureAltitude"/>): a maintain at <see cref="AltitudeFt"/>; a climb via whose
/// "except maintain" is <see cref="AltitudeFt"/>, or which climbs to the SID's published top when that is null; or none.
/// </summary>
public readonly record struct TdlsDepartureAltitude(TdlsDepartureAltitudeKind Kind, int? AltitudeFt)
{
    public static TdlsDepartureAltitude None => new(TdlsDepartureAltitudeKind.None, null);

    public static TdlsDepartureAltitude Maintain(int altitudeFt) => new(TdlsDepartureAltitudeKind.Maintain, altitudeFt);

    public static TdlsDepartureAltitude ClimbVia(int? exceptMaintainFt) => new(TdlsDepartureAltitudeKind.ClimbVia, exceptMaintainFt);
}
