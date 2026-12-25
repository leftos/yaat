using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Sim;

namespace Yaat.Client.Services.Registry;

/// <summary>What an N-number store says about its own build: when it was built, its schema and the build counts.</summary>
/// <param name="BuiltUtc">When the store was built.</param>
/// <param name="SchemaVersion">The store's schema version, <see cref="NNumberStore.SchemaVersion"/> when current.</param>
/// <param name="Kept">Registrations the store holds.</param>
/// <param name="NotRegistered">Registrations dropped for a status not registered.</param>
/// <param name="Foreign">Registered aircraft dropped for an owner outside the US.</param>
/// <param name="Unmatched">Registrations dropped because their make and model match no type.</param>
/// <param name="NoCentroid">Registrations dropped because their ZIP code has no centroid.</param>
public sealed record NNumberStoreInfo(
    DateTimeOffset BuiltUtc,
    int SchemaVersion,
    int Kept,
    int NotRegistered,
    int Foreign,
    int Unmatched,
    int NoCentroid
);

/// <summary>
/// The N-number index kept on disk in SQLite, queried by distance from an airport with the same answer as
/// <see cref="NNumberIndex.Near"/>: a latitude and longitude box in SQL picks the candidates, then the exact great-circle
/// distance and ordering of the index decide. A store is opened read-only; <see cref="Write"/> builds a new one.
/// </summary>
public sealed class NNumberStore : IDisposable
{
    /// <summary>The schema version a store written now carries.</summary>
    public const int SchemaVersion = 1;

    private const int MaxMoveAttempts = 5;
    private const int MoveRetryStepMs = 10;

    private const string SelectNear = """
        SELECT nnumber, icao_type, type_source, is_helicopter, manufacturer, model, city, state, zip, lat, lon
        FROM entry
        WHERE (lat BETWEEN $minLat AND $maxLat) AND (lon BETWEEN $minLon AND $maxLon)
          AND (($type IS NULL) OR (icao_type = $type COLLATE NOCASE))
          AND (($excludeHelicopters = 0) OR (is_helicopter = 0))
        """;

    private static readonly ILogger Log = AppLog.CreateLogger<NNumberStore>();

    private readonly SqliteConnection _connection;
    private readonly Lock _gate = new();

    private NNumberStore(SqliteConnection connection, NNumberStoreInfo info)
    {
        _connection = connection;
        Info = info;
    }

    /// <summary>Gets where the finder keeps its store: registry/nnumber.sqlite under the per-user data folder.</summary>
    public static string DefaultPath => YaatPaths.Combine("registry", "nnumber.sqlite");

    /// <summary>Gets the store's build time, schema version and build counts.</summary>
    public NNumberStoreInfo Info { get; }

    /// <summary>Open the store at <paramref name="path"/> read-only.</summary>
    /// <exception cref="FileNotFoundException">No store is at the path.</exception>
    /// <exception cref="InvalidDataException">The store's meta table lacks a value it must hold.</exception>
    public static NNumberStore Open(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("No N-number store at this path.", path);
        }

        var connection = new SqliteConnection(ConnectionString(path, SqliteOpenMode.ReadOnly));
        try
        {
            connection.Open();
            return new NNumberStore(connection, ReadInfo(connection));
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Build a store at <paramref name="path"/> from <paramref name="entries"/>: written to <c>path.tmp</c> in one transaction,
    /// then moved over <paramref name="path"/>, so a reader sees the old store or the new one. A write that fails or is
    /// cancelled (the entries throw) deletes the temp file and leaves an existing store untouched. Every
    /// <see cref="NNumberStore"/> open on the path must be disposed first: on Windows SQLite holds the file without delete
    /// sharing, so the move is refused and Write throws once its retries run out.
    /// </summary>
    /// <exception cref="IOException">The store at the path could not be replaced, e.g. because it is still open.</exception>
    /// <param name="path">The store file to create or replace; its folder is created when missing.</param>
    /// <param name="entries">The entries, e.g. <see cref="NNumberIndex.Enumerate"/>; enumerated once.</param>
    /// <param name="tally">
    /// The build's drop counts, read once <paramref name="entries"/> has run to its end; the kept count is the rows written.
    /// </param>
    /// <param name="builtUtc">When the registry was built, kept as built_utc.</param>
    public static void Write(string path, IEnumerable<NNumberEntry> entries, NNumberBuildTally tally, DateTimeOffset builtUtc)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(tally);
        string fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        string tmpPath = fullPath + ".tmp";
        try
        {
            DeleteTemp(tmpPath);
            int kept = WriteDatabase(tmpPath, entries, tally, builtUtc);
            ReplaceWithRetry(tmpPath, fullPath);
            Log.NNumberStoreWrittenRegistrationsAt(kept, fullPath);
        }
        finally
        {
            DeleteTemp(tmpPath);
        }
    }

    /// <summary>
    /// The entries within <paramref name="radiusNm"/> of <paramref name="airport"/>, nearest first and by N-number on a tie,
    /// at most <paramref name="maxRows"/>, with the type and helicopter filters of <see cref="NNumberIndex.Near"/>; the same
    /// rows in the same order as the index gives for the same registry.
    /// </summary>
    /// <param name="excludeHelicopters">Drop rotorcraft (the registry's TYPE-ACFT 6).</param>
    public IReadOnlyList<NNumberEntry> Near(LatLon airport, double radiusNm, int maxRows, string? icaoTypeFilter, bool excludeHelicopters)
    {
        if (maxRows <= 0)
        {
            return [];
        }

        var box = GeoBox.Around(airport, radiusNm);
        List<NNumberEntry> candidates;
        lock (_gate)
        {
            candidates = ReadCandidates(box, NNumberIndex.TypeFilter(icaoTypeFilter), excludeHelicopters);
        }

        return NNumberIndex.Nearest(candidates, airport, radiusNm, maxRows);
    }

    /// <summary>Close the store's connection; no file handle outlives this (the connection is not pooled).</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _connection.Dispose();
        }
    }

    private List<NNumberEntry> ReadCandidates(GeoBox box, string? type, bool excludeHelicopters)
    {
        using SqliteCommand command = _connection.CreateCommand();
        command.CommandText = SelectNear;
        command.Parameters.AddWithValue("$minLat", box.MinLat);
        command.Parameters.AddWithValue("$maxLat", box.MaxLat);
        command.Parameters.AddWithValue("$minLon", box.MinLon);
        command.Parameters.AddWithValue("$maxLon", box.MaxLon);
        command.Parameters.AddWithValue("$type", (object?)type ?? DBNull.Value);
        command.Parameters.AddWithValue("$excludeHelicopters", excludeHelicopters ? 1 : 0);
        var candidates = new List<NNumberEntry>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            candidates.Add(ReadEntry(reader));
        }

        return candidates;
    }

    private static NNumberEntry ReadEntry(SqliteDataReader reader) =>
        new()
        {
            NNumber = reader.GetString(0),
            IcaoType = reader.GetString(1),
            TypeSource = (RegistryTypeSource)reader.GetInt32(2),
            IsHelicopter = reader.GetInt32(3) != 0,
            Manufacturer = TextOrEmpty(reader, 4),
            Model = TextOrEmpty(reader, 5),
            City = TextOrEmpty(reader, 6),
            State = TextOrEmpty(reader, 7),
            Zip = TextOrEmpty(reader, 8),
            Centroid = new LatLon(reader.GetDouble(9), reader.GetDouble(10)),
        };

    private static string TextOrEmpty(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? "" : reader.GetString(ordinal);

    private static string ConnectionString(string path, SqliteOpenMode mode) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false,
        }.ToString();

    private static NNumberStoreInfo ReadInfo(SqliteConnection connection)
    {
        var meta = new Dictionary<string, string>(StringComparer.Ordinal);
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT key, value FROM meta";
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                meta[reader.GetString(0)] = reader.IsDBNull(1) ? "" : reader.GetString(1);
            }
        }

        string Value(string key) =>
            meta.TryGetValue(key, out string? value) ? value : throw new InvalidDataException($"The N-number store's meta table has no '{key}'.");
        int Count(string key) =>
            int.TryParse(Value(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) ? count : throw Corrupt(key);
        DateTimeOffset Time(string key) =>
            DateTimeOffset.TryParse(Value(key), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset time)
                ? time
                : throw Corrupt(key);

        return new NNumberStoreInfo(
            Time("built_utc"),
            Count("schema_version"),
            Count("kept"),
            Count("not_registered"),
            Count("foreign"),
            Count("unmatched"),
            Count("no_centroid")
        );
    }

    private static InvalidDataException Corrupt(string key) => new($"The N-number store's meta value '{key}' is not readable.");

    private static int WriteDatabase(string tmpPath, IEnumerable<NNumberEntry> entries, NNumberBuildTally tally, DateTimeOffset builtUtc)
    {
        using var connection = new SqliteConnection(ConnectionString(tmpPath, SqliteOpenMode.ReadWriteCreate));
        connection.Open();
        // The store is a cache rebuilt from the registry download: a file a crash corrupts fails Open and is rebuilt, so the
        // bulk load skips the journal file and fsyncs.
        Execute(connection, null, "PRAGMA journal_mode = MEMORY; PRAGMA synchronous = OFF;");
        using SqliteTransaction transaction = connection.BeginTransaction();
        Execute(
            connection,
            transaction,
            """
            CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT);
            CREATE TABLE entry(nnumber TEXT PRIMARY KEY, icao_type TEXT NOT NULL, type_source INTEGER NOT NULL,
                is_helicopter INTEGER NOT NULL, manufacturer TEXT, model TEXT, city TEXT, state TEXT, zip TEXT,
                lat REAL NOT NULL, lon REAL NOT NULL);
            """
        );
        int kept = InsertEntries(connection, transaction, entries);
        Execute(
            connection,
            transaction,
            "CREATE INDEX ix_entry_lat_lon ON entry(lat, lon); CREATE INDEX ix_entry_icao_type ON entry(icao_type COLLATE NOCASE);"
        );
        InsertMeta(connection, transaction, MetaRows(tally, kept, builtUtc));
        transaction.Commit();
        return kept;
    }

    private static int InsertEntries(SqliteConnection connection, SqliteTransaction transaction, IEnumerable<NNumberEntry> entries)
    {
        using SqliteCommand insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO entry(nnumber, icao_type, type_source, is_helicopter, manufacturer, model, city, state, zip, lat, lon)
            VALUES ($nnumber, $icaoType, $typeSource, $isHelicopter, $manufacturer, $model, $city, $state, $zip, $lat, $lon)
            """;
        (string Name, SqliteType Type)[] columns =
        [
            ("$nnumber", SqliteType.Text),
            ("$icaoType", SqliteType.Text),
            ("$typeSource", SqliteType.Integer),
            ("$isHelicopter", SqliteType.Integer),
            ("$manufacturer", SqliteType.Text),
            ("$model", SqliteType.Text),
            ("$city", SqliteType.Text),
            ("$state", SqliteType.Text),
            ("$zip", SqliteType.Text),
            ("$lat", SqliteType.Real),
            ("$lon", SqliteType.Real),
        ];
        SqliteParameter[] p = [.. columns.Select(c => insert.Parameters.Add(c.Name, c.Type))];
        insert.Prepare();
        int kept = 0;
        foreach (NNumberEntry e in entries)
        {
            object[] values =
            [
                e.NNumber,
                e.IcaoType,
                (int)e.TypeSource,
                e.IsHelicopter ? 1 : 0,
                e.Manufacturer,
                e.Model,
                e.City,
                e.State,
                e.Zip,
                e.Centroid.Lat,
                e.Centroid.Lon,
            ];
            for (int i = 0; i < p.Length; i++)
            {
                p[i].Value = values[i];
            }

            insert.ExecuteNonQuery();
            kept++;
        }

        return kept;
    }

    private static (string Key, string Value)[] MetaRows(NNumberBuildTally tally, int kept, DateTimeOffset builtUtc) =>
        [
            ("built_utc", builtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
            ("schema_version", Invariant(SchemaVersion)),
            ("kept", Invariant(kept)),
            ("not_registered", Invariant(tally.NotRegistered)),
            ("foreign", Invariant(tally.Foreign)),
            ("unmatched", Invariant(tally.Unmatched)),
            ("no_centroid", Invariant(tally.NoCentroid)),
        ];

    private static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static void InsertMeta(SqliteConnection connection, SqliteTransaction transaction, (string Key, string Value)[] rows)
    {
        using SqliteCommand insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO meta(key, value) VALUES ($key, $value)";
        SqliteParameter key = insert.Parameters.Add("$key", SqliteType.Text);
        SqliteParameter value = insert.Parameters.Add("$value", SqliteType.Text);
        foreach ((string k, string v) in rows)
        {
            key.Value = k;
            value.Value = v;
            insert.ExecuteNonQuery();
        }
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    // The replacing move is retried briefly because an antivirus scan can hold a just-written target.
    private static void ReplaceWithRetry(string tmpPath, string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(tmpPath, path, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is UnauthorizedAccessException or IOException) && (attempt < MaxMoveAttempts))
            {
                Log.ReplacingFailedOnAttemptRetrying(ex, path, attempt);

                Thread.Sleep(MoveRetryStepMs * attempt);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                throw new IOException($"The N-number store {path} could not be replaced; is it still open?", ex);
            }
        }
    }

    // A temp file left behind is logged, never thrown: it must not replace the error that left it.
    private static void DeleteTemp(string tmpPath)
    {
        try
        {
            File.Delete(tmpPath);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            Log.CouldNotDeleteTheTempStore(ex, tmpPath);
        }
    }

    /// <summary>
    /// The latitude and longitude box that holds every point within a radius of a centre: the latitude span is
    /// radius / 60 degrees (a degree of latitude is a little over 60 NM), the longitude span that widened by 1 / cos of the
    /// box's latitude farthest from the equator, and the whole longitude range when the box reaches a pole or the antimeridian.
    /// </summary>
    internal readonly record struct GeoBox(double MinLat, double MaxLat, double MinLon, double MaxLon)
    {
        private const double PoleLatitude = 89.0;

        public static GeoBox Around(LatLon centre, double radiusNm)
        {
            double dLat = Math.Max(0, radiusNm) / 60.0;
            double minLat = Math.Max(-90, centre.Lat - dLat);
            double maxLat = Math.Min(90, centre.Lat + dLat);
            double farthest = Math.Max(Math.Abs(minLat), Math.Abs(maxLat));
            if (farthest >= PoleLatitude)
            {
                return new GeoBox(minLat, maxLat, -180, 180);
            }

            double dLon = dLat / Math.Cos(farthest * Math.PI / 180.0);
            double minLon = centre.Lon - dLon;
            double maxLon = centre.Lon + dLon;
            return ((minLon < -180) || (maxLon > 180)) ? new GeoBox(minLat, maxLat, -180, 180) : new GeoBox(minLat, maxLat, minLon, maxLon);
        }

        public bool Contains(LatLon point) => (point.Lat >= MinLat) && (point.Lat <= MaxLat) && (point.Lon >= MinLon) && (point.Lon <= MaxLon);
    }
}

internal static partial class NNumberStoreLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "N-number store written: {Kept} registrations at {Path}")]
    internal static partial void NNumberStoreWrittenRegistrationsAt(this ILogger logger, int kept, string path);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Replacing {Path} failed on attempt {Attempt}; retrying")]
    internal static partial void ReplacingFailedOnAttemptRetrying(this ILogger logger, Exception ex, string path, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not delete the temp store {Path}")]
    internal static partial void CouldNotDeleteTheTempStore(this ILogger logger, Exception ex, string path);
}
