using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.Snapshots;

/// <summary>
/// Snapshot schema 63: <see cref="AircraftSnapshotDto.ClimbViaCruiseCapFt"/> carries the altitude a climb via is capped at,
/// from the filed altitude's form. A schema 62 snapshot migrates with it set from the plan's form (a single altitude or a
/// block's ceiling) or null for any other form; a snapshot with no plan to tell the form takes its filed cruise altitude.
/// </summary>
public class SnapshotSchemaMigratorV63Tests
{
    [Fact]
    public void V62Snapshot_SingleAltitudePlan_MigratesWithItsCruiseAsTheCap()
    {
        StateSnapshotDto snapshot = V62Snapshot(Aircraft(PlannedAltitude.Ifr(10000), filedCruiseFt: 10000));

        SnapshotSchemaMigrator.Migrate(snapshot);

        Assert.True(SnapshotSchemaMigrator.CurrentSchemaVersion >= 63, "the schema has not reached 63");
        Assert.Equal(SnapshotSchemaMigrator.CurrentSchemaVersion, snapshot.SchemaVersion);
        Assert.Equal(10000, snapshot.Aircraft[0].ClimbViaCruiseCapFt);
        Assert.Equal(10000, AircraftState.FromSnapshot(snapshot.Aircraft[0], groundLayout: null).ClimbViaCruiseCapFt);
    }

    [Fact]
    public void V62Snapshot_BlockPlan_MigratesWithTheBlockCeilingAsTheCap()
    {
        StateSnapshotDto snapshot = V62Snapshot(Aircraft(PlannedAltitude.Block(10000, 14000), filedCruiseFt: 14000));

        SnapshotSchemaMigrator.Migrate(snapshot);

        Assert.Equal(14000, snapshot.Aircraft[0].ClimbViaCruiseCapFt);
    }

    [Theory]
    [InlineData("above")]
    [InlineData("fix-qualified")]
    [InlineData("vfr")]
    [InlineData("otp")]
    [InlineData("none")]
    public void V62Snapshot_NoCruiseForm_MigratesWithNoCap(string form)
    {
        PlannedAltitude altitude = form switch
        {
            "above" => PlannedAltitude.Above(17000),
            "fix-qualified" => PlannedAltitude.UntilFix(10000, "REBAS", 35000),
            "vfr" => PlannedAltitude.Vfr(6500),
            "otp" => PlannedAltitude.Otp(6500),
            _ => PlannedAltitude.None,
        };
        StateSnapshotDto snapshot = V62Snapshot(Aircraft(altitude, filedCruiseFt: altitude.CruiseFeet));

        SnapshotSchemaMigrator.Migrate(snapshot);

        Assert.Null(snapshot.Aircraft[0].ClimbViaCruiseCapFt);
    }

    /// <summary>
    /// A single 10,000 filed, then the plan amended to 23,000 (an ERAM AM ALT or a STARS amendment) before the snapshot: the
    /// plan's form still caps, but at the filed 10,000, never the amended altitude.
    /// </summary>
    [Fact]
    public void V62Snapshot_SingleAltitudeAmendedAfterFiling_MigratesWithTheFiledCruiseAsTheCap()
    {
        StateSnapshotDto snapshot = V62Snapshot(Aircraft(PlannedAltitude.Ifr(23000), filedCruiseFt: 10000));

        SnapshotSchemaMigrator.Migrate(snapshot);

        Assert.Equal(10000, snapshot.Aircraft[0].ClimbViaCruiseCapFt);
    }

    /// <summary>An aircraft with no filed altitude has no cap, whatever altitude its plan holds now.</summary>
    [Fact]
    public void V62Snapshot_NoFiledCruise_MigratesWithNoCap()
    {
        StateSnapshotDto snapshot = V62Snapshot(Aircraft(PlannedAltitude.Ifr(15000), filedCruiseFt: null));

        SnapshotSchemaMigrator.Migrate(snapshot);

        Assert.Null(snapshot.Aircraft[0].ClimbViaCruiseCapFt);
    }

    /// <summary>A snapshot whose aircraft carries no flight plan has no form to tell: the filed cruise altitude is today's cap.</summary>
    [Fact]
    public void V62Snapshot_WithoutAPlan_MigratesWithTheFiledCruiseAsTheCap()
    {
        AircraftSnapshotDto aircraft = Aircraft(PlannedAltitude.Ifr(10000), filedCruiseFt: 10000);
        JsonObject root = JsonNode.Parse(JsonSerializer.Serialize(aircraft, RecordingJsonOptions.Default))!.AsObject();
        root["FlightPlan"] = null;
        StateSnapshotDto snapshot = V62Snapshot(JsonSerializer.Deserialize<AircraftSnapshotDto>(root.ToJsonString(), RecordingJsonOptions.Default)!);

        SnapshotSchemaMigrator.Migrate(snapshot);

        Assert.Equal(10000, snapshot.Aircraft[0].ClimbViaCruiseCapFt);
    }

    private static AircraftSnapshotDto Aircraft(PlannedAltitude altitude, int? filedCruiseFt) =>
        new AircraftState
        {
            Callsign = "SWA22",
            AircraftType = "B738",
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                FlightRules = "IFR",
                Departure = "KOAK",
                Destination = "KLAX",
                Altitude = altitude,
            },
            FiledCruiseAltitudeFt = filedCruiseFt,
        }.ToSnapshot();

    private static StateSnapshotDto V62Snapshot(AircraftSnapshotDto aircraft) =>
        new()
        {
            SchemaVersion = 62,
            ElapsedSeconds = 0,
            Rng = new RngState(1, 2, 3, 4),
            Aircraft = [aircraft],
            Scenario = new ScenarioSnapshotDto
            {
                ScenarioId = "climb-via-cap",
                ScenarioName = "climb-via cap migration",
                RngSeed = 42,
                ElapsedSeconds = 0,
                AutoClearedToLand = false,
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
                ValidateDctFixes = false,
                IsPaused = false,
                SimRate = 1.0,
                AutoAcceptDelaySeconds = 0,
                IsStudentTowerPosition = false,
            },
        };
}
