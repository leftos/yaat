using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Weather;

/// <summary>
/// The process-wide store of GFS wind grids, content-addressed by the SHA-256 of their raw GRIB2 bytes (lowercase hex). A
/// weather profile names its grid by that hash (<see cref="WeatherProfile.WindGridHash"/>), so the text every replay,
/// restore and record path carries resolves to the same grid wherever the bytes were registered. A pinned entry is never
/// evicted; at most <see cref="MaxUnpinned"/> unpinned entries are kept, the least recently used evicted first.
/// Thread-safe.
/// </summary>
public static class WindGridRegistry
{
    private static readonly ILogger Log = SimLog.CreateLogger("WindGridRegistry");

    /// <summary>The most unpinned entries kept; registering past it evicts the least recently used.</summary>
    public const int MaxUnpinned = 8;

    /// <summary>
    /// The largest GFS grid, in raw GRIB2 bytes, any path takes in: a member's upload, a recording's or a checkpoint's grid
    /// entry once decompressed, and the client's fetch.
    /// </summary>
    public const int MaxGridBytes = 512 * 1024;

    /// <summary>
    /// The most GFS grids one room may pin besides its pending upload, and the most a recording may carry.
    /// GFS runs every 6 hours, so 16 covers four days of a session's weather.
    /// </summary>
    public const int MaxRoomGrids = 16;

    private static readonly Store Process = new();
    private static readonly AsyncLocal<Store?> Isolated = new();

    /// <summary>The store every member works on: the test's isolated one inside <see cref="IsolateForTests"/>, else the process's.</summary>
    private static Store Current => Isolated.Value ?? Process;

    /// <summary>The number of grids held, pinned or not.</summary>
    public static int Count => Current.Count;

    /// <summary>
    /// Test-only: true while an <see cref="IsolateForTests"/> scope is open in the current async execution context, so the
    /// registry works on that scope's store and not the process's.
    /// </summary>
    public static bool IsIsolated => Isolated.Value is not null;

    /// <summary>
    /// Decompresses a Brotli-compressed grid entry, reading at most <see cref="MaxGridBytes"/> + 1 bytes of its output, so an
    /// entry that would inflate past the limit costs no more than the limit to refuse. Whatever length the archive declares
    /// for the entry is not consulted.
    /// </summary>
    /// <param name="compressed">The entry's stream; left open.</param>
    /// <returns>The GRIB2 bytes, or null when they pass <see cref="MaxGridBytes"/>.</returns>
    /// <exception cref="InvalidOperationException">The bytes are not a Brotli stream.</exception>
    /// <exception cref="IOException">The entry cannot be read.</exception>
    public static byte[]? ReadBrotliWithinLimit(Stream compressed)
    {
        using var brotli = new BrotliStream(compressed, CompressionMode.Decompress, leaveOpen: true);
        byte[] buffer = new byte[MaxGridBytes + 1];
        int total = 0;
        while (total < buffer.Length)
        {
            int read = brotli.Read(buffer.AsSpan(total));
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total > MaxGridBytes ? null : buffer[..total];
    }

    /// <summary>The SHA-256 of <paramref name="grib2"/> as lowercase hex: the name a grid is registered and recorded under.</summary>
    public static string HashOf(ReadOnlySpan<byte> grib2) => Convert.ToHexStringLower(SHA256.HashData(grib2));

    /// <summary>
    /// Decodes <paramref name="grib2"/> into a wind field and stores the bytes and the field under their hash. Registering
    /// bytes already held returns the same hash and stores nothing new. The entry is unpinned and may be evicted at once by a
    /// later registration elsewhere; a caller that needs it kept uses <see cref="RegisterAndPin"/>.
    /// </summary>
    /// <param name="grib2">A GRIB2 file holding UGRD, VGRD and TMP on isobaric levels.</param>
    /// <returns>The hash the grid is stored under.</returns>
    /// <exception cref="Grib2FormatException">The bytes are not a GRIB2 file the reader can decode.</exception>
    /// <exception cref="InvalidOperationException">The messages do not make a wind field (<see cref="GriddedWindField.FromMessages"/>).</exception>
    public static string Register(byte[] grib2)
    {
        string hash = HashOf(grib2);
        Current.Insert(hash, grib2, pin: false);
        return hash;
    }

    /// <summary>
    /// <see cref="Register"/>, with the entry pinned in the same step, so no registration elsewhere can evict it between the
    /// insert and the pin.
    /// </summary>
    /// <param name="grib2">A GRIB2 file holding UGRD, VGRD and TMP on isobaric levels.</param>
    /// <param name="hash">The hash the grid is stored under.</param>
    /// <returns>The pin; disposing it makes the entry evictable again once no other pin holds it.</returns>
    /// <exception cref="Grib2FormatException">The bytes are not a GRIB2 file the reader can decode.</exception>
    /// <exception cref="InvalidOperationException">The messages do not make a wind field (<see cref="GriddedWindField.FromMessages"/>).</exception>
    public static IDisposable RegisterAndPin(byte[] grib2, out string hash)
    {
        hash = HashOf(grib2);
        return Current.Insert(hash, grib2, pin: true)!;
    }

    /// <summary>The decoded field registered under <paramref name="hash"/>; marks the entry used.</summary>
    public static bool TryGetField(string hash, [NotNullWhen(true)] out GriddedWindField? field) => Current.TryGetField(hash, out field);

    /// <summary>The raw GRIB2 bytes registered under <paramref name="hash"/>; marks the entry used.</summary>
    public static bool TryGetBytes(string hash, out ReadOnlyMemory<byte> bytes) => Current.TryGetBytes(hash, out bytes);

    /// <summary>
    /// Keeps the grid under <paramref name="hash"/> from eviction until the returned handle is disposed. Pins count: the
    /// entry is evictable again once every handle is disposed.
    /// </summary>
    /// <exception cref="KeyNotFoundException">No grid is registered under <paramref name="hash"/>.</exception>
    public static IDisposable Pin(string hash) =>
        TryPin(hash, out IDisposable? pin) ? pin : throw new KeyNotFoundException($"Cannot pin GFS wind grid {hash}: it is not registered");

    /// <summary><see cref="Pin"/>, returning false instead of throwing when no grid is registered under <paramref name="hash"/>.</summary>
    public static bool TryPin(string hash, [NotNullWhen(true)] out IDisposable? pin) => Current.TryPin(hash, out pin);

    /// <summary>
    /// Sets <paramref name="profile"/>'s <see cref="WeatherProfile.WindGrid"/> from its <see cref="WeatherProfile.WindGridHash"/>.
    /// Only live weather carries a grid (<see cref="IsLiveWeather"/>): a hash on any other profile is ignored with a warning.
    /// A hash with no registered grid logs a warning and leaves the profile on its FD wind layers.
    /// </summary>
    public static void Attach(WeatherProfile profile)
    {
        if (profile.WindGridHash is not { } hash)
        {
            return;
        }

        if (!IsLiveWeather(profile))
        {
            Log.GFSWindGridOnWeatherIgnored(hash, profile.Name);
            return;
        }

        if (!TryGetField(hash, out GriddedWindField? field))
        {
            Log.GFSWindGridNotAvailableFlying(hash);
            return;
        }

        profile.WindGrid = field;
    }

    /// <summary>
    /// True for a profile shaped like live weather: it has METARs, and its lowest wind layer is the METAR surface layer at
    /// 0 ft MSL that the grid column sits above.
    /// </summary>
    public static bool IsLiveWeather(WeatherProfile profile) =>
        (profile.Metars.Count > 0) && (profile.WindLayers.Count > 0) && (profile.WindLayers[0].Altitude == 0);

    /// <summary>
    /// Test-only: gives the current async execution context (and every task and thread it flows into) an empty registry of
    /// its own until the returned scope is disposed, so the test's registrations, pins and <see cref="ResetForTests"/> never
    /// reach the process-wide store, which is never reset. Disposing restores the store the scope replaced, so scopes nest;
    /// a second dispose does nothing.
    /// </summary>
    public static IDisposable IsolateForTests()
    {
        var scope = new IsolationScope(Isolated.Value);
        Isolated.Value = new Store();
        return scope;
    }

    /// <summary>
    /// Forgets every grid and pin in the current isolated store (<see cref="IsolateForTests"/>), so a test starts again from an
    /// empty registry. A pin handle taken before the reset releases nothing afterwards, even when the same bytes have been
    /// registered again. The process-wide store is never reset.
    /// </summary>
    /// <exception cref="InvalidOperationException">No <see cref="IsolateForTests"/> scope is open.</exception>
    public static void ResetForTests()
    {
        Store store =
            Isolated.Value
            ?? throw new InvalidOperationException(
                "WindGridRegistry.ResetForTests needs an isolated scope: open WindGridRegistry.IsolateForTests() in the test class's constructor."
            );
        store.Reset();
    }

    /// <summary>One registry's grids: the process's, or a test's isolated one.</summary>
    private sealed class Store
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
        private long _clock;

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _entries.Count;
                }
            }
        }

        public bool TryGetField(string hash, [NotNullWhen(true)] out GriddedWindField? field)
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(hash, out Entry? entry))
                {
                    entry.LastUse = ++_clock;
                    field = entry.Field;
                    return true;
                }
            }

            field = null;
            return false;
        }

        public bool TryGetBytes(string hash, out ReadOnlyMemory<byte> bytes)
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(hash, out Entry? entry))
                {
                    entry.LastUse = ++_clock;
                    bytes = entry.Bytes;
                    return true;
                }
            }

            bytes = ReadOnlyMemory<byte>.Empty;
            return false;
        }

        public bool TryPin(string hash, [NotNullWhen(true)] out IDisposable? pin)
        {
            lock (_gate)
            {
                if (!_entries.TryGetValue(hash, out Entry? entry))
                {
                    pin = null;
                    return false;
                }

                entry.LastUse = ++_clock;
                entry.PinCount++;
                pin = new PinHandle(this, hash, entry);
                return true;
            }
        }

        public void Reset()
        {
            lock (_gate)
            {
                _entries.Clear();
                _clock = 0;
            }
        }

        /// <summary>Inserts the grid unless held, marks it used, pins it when asked, then evicts past the unpinned bound.</summary>
        public PinHandle? Insert(string hash, byte[] grib2, bool pin)
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(hash, out Entry? held))
                {
                    return UseAndPin(hash, held, pin);
                }
            }

            byte[] copy = [.. grib2];
            var field = GriddedWindField.FromMessages(Grib2Reader.Read(copy));
            lock (_gate)
            {
                if (_entries.TryGetValue(hash, out Entry? raced))
                {
                    return UseAndPin(hash, raced, pin);
                }

                var entry = new Entry(copy, field);
                _entries[hash] = entry;
                Log.RegisteredGFSWindGridBytesRun(hash, copy.Length, field.ReferenceTimeUtc, field.ForecastHours, field.LevelsHpa.Count);
                PinHandle? handle = UseAndPin(hash, entry, pin);
                EvictUnpinned();
                return handle;
            }
        }

        public void Unpin(string hash, Entry pinned)
        {
            lock (_gate)
            {
                // The entry a handle pinned may have been dropped by ResetForTests and the bytes registered again as a new entry;
                // the handle then has nothing to release.
                if (_entries.TryGetValue(hash, out Entry? entry) && ReferenceEquals(entry, pinned) && (entry.PinCount > 0))
                {
                    entry.PinCount--;
                    EvictUnpinned();
                }
            }
        }

        private PinHandle? UseAndPin(string hash, Entry entry, bool pin)
        {
            entry.LastUse = ++_clock;
            if (!pin)
            {
                return null;
            }

            entry.PinCount++;
            return new PinHandle(this, hash, entry);
        }

        private void EvictUnpinned()
        {
            List<KeyValuePair<string, Entry>> unpinned = [.. _entries.Where(e => e.Value.PinCount == 0).OrderBy(e => e.Value.LastUse)];
            for (int i = 0; i < unpinned.Count - MaxUnpinned; i++)
            {
                _entries.Remove(unpinned[i].Key);
                if (Log.IsEnabled(LogLevel.Information))
                {
                    Log.EvictedGFSWindGridTheLeast(unpinned[i].Key, unpinned.Count);
                }
            }
        }
    }

    private sealed class Entry(byte[] bytes, GriddedWindField field)
    {
        public byte[] Bytes { get; } = bytes;
        public GriddedWindField Field { get; } = field;
        public long LastUse { get; set; }
        public int PinCount { get; set; }
    }

    /// <summary>A pin on one entry of one store; it releases in that store whichever store is current when it is disposed.</summary>
    private sealed class PinHandle(Store store, string hash, Entry entry) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                store.Unpin(hash, entry);
            }
        }
    }

    private sealed class IsolationScope(Store? previous) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Isolated.Value = previous;
            }
        }
    }
}

internal static partial class WindGridRegistryLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "GFS wind grid {Hash} on weather '{Name}' ignored: only live weather (METARs and a surface wind layer at 0 ft) carries a grid"
    )]
    internal static partial void GFSWindGridOnWeatherIgnored(this ILogger logger, string hash, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GFS wind grid {Hash} not available; flying the FD wind layers")]
    internal static partial void GFSWindGridNotAvailableFlying(this ILogger logger, string hash);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Registered GFS wind grid {Hash}: {Bytes} bytes, run {ReferenceTimeUtc:u} f{ForecastHours:D3}, {Levels} levels"
    )]
    internal static partial void RegisteredGFSWindGridBytesRun(
        this ILogger logger,
        string hash,
        int bytes,
        DateTime referenceTimeUtc,
        int forecastHours,
        int levels
    );

    [LoggerMessage(Level = LogLevel.Information, Message = "Evicted GFS wind grid {Hash}, the least recently used of {Count} unpinned grids")]
    internal static partial void EvictedGFSWindGridTheLeast(this ILogger logger, string hash, int count);
}
