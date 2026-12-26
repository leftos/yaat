using Microsoft.Extensions.Logging;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Simulation;

/// <summary>
/// Seeds the pilot's filed altitude (<see cref="Snapshots.AircraftSnapshotDto.FiledCruiseAltitudeFt"/>) on the live-traffic
/// shadow spawn states (<see cref="RecordedLiveTrafficSample.SpawnState"/>), the <c>ADD</c> spawns
/// (<see cref="RecordedCommand.SpawnedAircraft"/>) and the generated-aircraft spawns
/// (<see cref="RecordedAircraftSpawn.Aircraft"/>, real or synthetic) of a tape written before snapshot schema
/// <see cref="FiledCruiseAltitudeSchemaVersion"/>, which carried none: each takes its plan's altitude (null without one), as
/// <see cref="Snapshots.SnapshotSchemaMigrator"/> seeds the snapshots, so a replayed shadow spawns with the altitude it was
/// filed at and the assume keeps it, a recorded <c>ADD</c> agrees with the generator's derivation, which seeds its own, and a
/// replayed generated aircraft climbs to the altitude a seek to its snapshot gives it.
/// No <c>ADD</c> path files a plan altitude, so the <c>ADD</c> seed is defensive.
///
/// <para>Not safe on a tape written from that schema on, where a null is what was recorded (the feed filed no altitude when
/// the shadow spawned): callers gate it on <see cref="PredatesFiledCruiseAltitude"/> of the schema the tape's snapshot was
/// written at. A second pass is a no-op.</para>
///
/// <para>A tape written before schema <see cref="ClimbViaCapSchemaVersion"/> recorded no climb-via cap on its spawns:
/// <see cref="SeedRecordedClimbViaCaps"/> gives each its filed altitude as the cap when its plan's form caps, as a seek to a
/// migrated snapshot does, so a replay and a seek agree. Callers gate it on <see cref="PredatesClimbViaCap"/> of the same
/// schema and run it right after <see cref="SeedRecordedSpawnStates"/>; a pre-55 tape runs both, the seed first.</para>
/// </summary>
public static class FiledAltitudeSpawnStateRewriter
{
    /// <summary>
    /// The snapshot schema from which a recorded spawn (a shadow spawn state, an <c>ADD</c>'s spawned aircraft, a generated
    /// aircraft's spawn) carries the pilot's filed altitude.
    /// </summary>
    private const int FiledCruiseAltitudeSchemaVersion = 55;

    /// <summary>The snapshot schema from which a recorded spawn carries its climb-via cap.</summary>
    public const int ClimbViaCapSchemaVersion = 63;

    private static readonly ILogger Log = SimLog.CreateLogger("FiledAltitudeSpawnStateRewriter");

    /// <summary>Whether a tape recorded beside a snapshot written at <paramref name="schemaVersion"/> predates the climb-via cap.</summary>
    public static bool PredatesClimbViaCap(int schemaVersion) => schemaVersion < ClimbViaCapSchemaVersion;

    /// <summary>
    /// Gives every recorded shadow spawn state, every <c>ADD</c>'s spawned aircraft and every generated-aircraft spawn its
    /// climb-via cap: its filed altitude when its plan's form caps (a single altitude or a block's ceiling) or it has no plan,
    /// else none, as <see cref="Snapshots.SnapshotSchemaMigrator"/> seeds the snapshots. A recorded spawn's plan is usually the
    /// plan at filing; a synthetic spawn built from a mid-tape snapshot may carry an amended form, read the same way as the
    /// migrator reads it, so a seek and a replay agree. Returns whether any changed; a second pass is a no-op.
    /// </summary>
    public static bool SeedRecordedClimbViaCaps(List<RecordedAction> actions)
    {
        int seeded = actions.Count(static action => SeedClimbViaCap(SpawnOf(action)));
        if ((seeded > 0) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.SeededTheClimbViaCapOf(seeded);
        }

        return seeded > 0;
    }

    /// <summary>
    /// Whether a tape recorded beside a snapshot written at <paramref name="schemaVersion"/> predates the pilot's filed
    /// altitude, so it must go through <see cref="SeedRecordedSpawnStates"/> before it replays.
    /// </summary>
    public static bool PredatesFiledCruiseAltitude(int schemaVersion) => schemaVersion < FiledCruiseAltitudeSchemaVersion;

    /// <summary>
    /// Seeds every recorded shadow spawn state, every <c>ADD</c>'s spawned aircraft (<see cref="RecordedCommand.SpawnedAircraft"/>)
    /// and every generated-aircraft spawn (<see cref="RecordedAircraftSpawn.Aircraft"/>) with no filed altitude from its
    /// plan's altitude; returns whether any changed.
    /// </summary>
    public static bool SeedRecordedSpawnStates(List<RecordedAction> actions)
    {
        int seeded = actions.Count(static action => SeedFromPlan(SpawnOf(action)));

        if ((seeded > 0) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.SeededTheFiledAltitudeOfPre(seeded);
        }

        return seeded > 0;
    }

    /// <summary>The recorded spawn an action carries: a shadow's spawn state, an <c>ADD</c>'s spawned aircraft, a generated aircraft.</summary>
    private static AircraftSnapshotDto? SpawnOf(RecordedAction action) =>
        action switch
        {
            RecordedLiveTrafficSample sample => sample.SpawnState,
            RecordedCommand command => command.SpawnedAircraft,
            RecordedAircraftSpawn generated => generated.Aircraft,
            _ => null,
        };

    /// <summary>Sets a recorded spawn's climb-via cap from its filed altitude and its plan's form; returns whether it changed.</summary>
    private static bool SeedClimbViaCap(AircraftSnapshotDto? spawn)
    {
        if (spawn is null)
        {
            return false;
        }

        int? cap =
            (
                (spawn.FiledCruiseAltitudeFt is { } filed)
                && ((spawn.FlightPlan is not { } plan) || (plan.ToPlannedAltitude().ClimbViaCapFeet is not null))
            )
                ? filed
                : null;
        if (cap == spawn.ClimbViaCruiseCapFt)
        {
            return false;
        }

        spawn.ClimbViaCruiseCapFt = cap;
        return true;
    }

    /// <summary>
    /// Gives a recorded spawn with no filed altitude its plan's altitude and climb-via cap; returns whether it set them.
    /// </summary>
    private static bool SeedFromPlan(AircraftSnapshotDto? spawn)
    {
        if ((spawn is not { FiledCruiseAltitudeFt: null }) || (spawn.FlightPlan?.AltitudeCruiseFeet is not { } filed))
        {
            return false;
        }

        spawn.FiledCruiseAltitudeFt = filed;
        spawn.ClimbViaCruiseCapFt = spawn.FlightPlan.ToPlannedAltitude().ClimbViaCapFeet;
        return true;
    }
}

internal static partial class FiledAltitudeSpawnStateRewriterLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Seeded the climb-via cap of {Count} pre-63 recorded spawn(s) from their filed altitudes")]
    internal static partial void SeededTheClimbViaCapOf(this ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Seeded the filed altitude of {Count} pre-55 recorded spawn(s) from their plans")]
    internal static partial void SeededTheFiledAltitudeOfPre(this ILogger logger, int count);
}
