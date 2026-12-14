using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-3812: a CVA that enters the pattern builds its downwind at 2,000 ft above the field (the IFR visual pattern altitude),
/// and a rebuild of that circuit (MLT/MRT on either side, PS, an EXT rollback) keeps it, without writing the aircraft's commanded
/// pattern altitude. A runway change and the next circuit after a touch-and-go return to the VFR pattern altitude, and a
/// go-around clears it. KFAT 29R, C172, real navdata.
/// </summary>
public sealed class Yaat3812CvaRebuildKeepsPatternAltitudeTests
{
    private const string Callsign = "N3812";
    private const double IasKts = 100.0;
    private const double IfrPatternAglFt = 2000.0;
    private const double AltitudeToleranceFt = 1.0;
    private const int GuardSeconds = 3600;

    private static readonly Placement CaseA = new(-0.5, 3.0, 180.0, 2500.0);
    private static readonly Placement CaseD = new(4.0, 4.0, -120.0, 2500.0);
    private static readonly Placement CaseB = new(-5.0, 3.0, 180.0, 1500.0);

    public Yaat3812CvaRebuildKeepsPatternAltitudeTests() => TestVnasData.EnsureInitialized();

    private static RunwayInfo Fat29R => Runway("29R");

    private static double IfrPatternFt => Fat29R.AirportElevationFt + IfrPatternAglFt;

    private static double VfrPatternFt(RunwayInfo rwy) =>
        rwy.AirportElevationFt + CategoryPerformance.PatternAltitudeAgl(AircraftCategorization.Categorize("C172"));

    /// <summary>Case A (on the downwind): a direction change on either side, a pattern size, and both in turn keep the 2,000 ft.</summary>
    [Theory]
    [InlineData("MRT")]
    [InlineData("MLT")]
    [InlineData("PS 1.5")]
    [InlineData("MLT|MRT")]
    [InlineData("MRT 29R")]
    [InlineData("MLT 29R")]
    public void CaseA_DownwindRebuild_KeepsTheIfrPatternAltitude(string commands)
    {
        (SimulationEngine engine, AircraftState ac) = Build(CaseA);
        SendCva(engine, ac);
        Assert.IsType<DownwindPhase>(ac.Phases!.CurrentPhase);

        foreach (string command in commands.Split('|'))
        {
            Send(engine, command);
        }

        AssertLegsAt(Aircraft(engine), IfrPatternFt, commands);
    }

    /// <summary>Case D (on the entry leg): an MRT rebuild keeps the 2,000 ft.</summary>
    [Fact]
    public void CaseD_EntryLegMrt_KeepsTheIfrPatternAltitude()
    {
        (SimulationEngine engine, AircraftState ac) = Build(CaseD);
        SendCva(engine, ac);
        Assert.IsType<PatternEntryPhase>(ac.Phases!.CurrentPhase);

        Send(engine, "MRT");

        AssertLegsAt(Aircraft(engine), IfrPatternFt, "MRT");
    }

    /// <summary>Case B (turning base now): an EXT rollback to the downwind keeps the 2,000 ft.</summary>
    [Fact]
    public void CaseB_BaseExtDownwind_KeepsTheIfrPatternAltitude()
    {
        (SimulationEngine engine, AircraftState ac) = Build(CaseB);
        SendCva(engine, ac);
        Assert.IsType<BasePhase>(ac.Phases!.CurrentPhase);

        Send(engine, "EXT DOWNWIND");

        AircraftState after = Aircraft(engine);
        Assert.IsType<DownwindPhase>(after.Phases!.CurrentPhase);
        AssertLegsAt(after, IfrPatternFt, "EXT DOWNWIND");
    }

    /// <summary>A runway change (MRT 29L) is a different runway's circuit: the VFR pattern altitude.</summary>
    [Fact]
    public void RunwayChange_ReturnsToTheVfrPatternAltitude()
    {
        (SimulationEngine engine, AircraftState ac) = Build(CaseA);
        SendCva(engine, ac);

        Send(engine, "MRT 29L");

        AircraftState after = Aircraft(engine);
        Assert.Null(after.Phases!.CircuitPatternAltitudeFt);
        AssertLegsAt(after, VfrPatternFt(Runway("29L")), "MRT 29L");
    }

    /// <summary>After a touch-and-go the next circuit is a VFR one: the VFR pattern altitude.</summary>
    [Fact]
    public void NextCircuitAfterTouchAndGo_ReturnsToTheVfrPatternAltitude()
    {
        (SimulationEngine engine, AircraftState ac) = Build(CaseA);
        SendCva(engine, ac);
        Send(engine, "MRT");
        DownwindPhase flown = Assert.IsType<DownwindPhase>(Aircraft(engine).Phases!.CurrentPhase);

        DownwindPhase next = TickUntilNextDownwind(engine, flown);

        Assert.Null(Aircraft(engine).Phases!.CircuitPatternAltitudeFt);
        Assert.Equal(VfrPatternFt(Fat29R), next.Waypoints!.PatternAltitude, AltitudeToleranceFt);
    }

    /// <summary>A go-around abandons the CVA circuit: its pattern altitude is cleared.</summary>
    [Fact]
    public void GoAround_ClearsTheCircuitPatternAltitude()
    {
        (SimulationEngine engine, AircraftState ac) = Build(CaseA);
        SendCva(engine, ac);
        for (int t = 0; (t < GuardSeconds) && (Aircraft(engine).Phases?.CurrentPhase is not FinalApproachPhase); t++)
        {
            engine.TickOneSecond();
        }

        Assert.IsType<FinalApproachPhase>(Aircraft(engine).Phases!.CurrentPhase);
        Assert.Equal<double?>(IfrPatternFt, Aircraft(engine).Phases!.CircuitPatternAltitudeFt);

        CommandResult ga = engine.SendCommand(Callsign, "GA");

        Assert.True(ga.Success, ga.Message);
        Assert.Null(Aircraft(engine).Phases!.CircuitPatternAltitudeFt);
    }

    /// <summary>The circuit's pattern altitude survives a snapshot round trip, and a snapshot with none does not write it.</summary>
    [Fact]
    public void Snapshot_RoundTripsTheCircuitPatternAltitude()
    {
        (SimulationEngine engine, AircraftState ac) = Build(CaseA);
        SendCva(engine, ac);

        string json = System.Text.Json.JsonSerializer.Serialize(ac.Phases!.ToSnapshot());
        PhaseListDto dto = System.Text.Json.JsonSerializer.Deserialize<PhaseListDto>(json) ?? throw new InvalidOperationException("no dto");

        Assert.Equal<double?>(IfrPatternFt, PhaseList.FromSnapshot(dto, null).CircuitPatternAltitudeFt);
        Assert.DoesNotContain("CircuitPatternAltitudeFt", System.Text.Json.JsonSerializer.Serialize(new PhaseList().ToSnapshot()));
    }

    /// <summary>Sends the CVA and checks it entered the pattern with every leg at 2,000 ft above the field.</summary>
    private static void SendCva(SimulationEngine engine, AircraftState ac)
    {
        CommandResult cva = engine.SendCommand(Callsign, "CVA 29R");
        Assert.True(cva.Success, cva.Message);
        AssertLegsAt(ac, IfrPatternFt, "CVA 29R");
        Assert.Equal<double?>(IfrPatternFt, ac.Phases!.CircuitPatternAltitudeFt);
    }

    private static void Send(SimulationEngine engine, string command)
    {
        engine.TickOneSecond();
        CommandResult result = engine.SendCommand(Callsign, command);
        Assert.True(result.Success, $"{command}: {result.Message}");
    }

    /// <summary>Every pattern leg from the current phase on is built at <paramref name="expectedFt"/>, and no altitude was commanded.</summary>
    private static void AssertLegsAt(AircraftState ac, double expectedFt, string label)
    {
        PhaseList phases = ac.Phases ?? throw new InvalidOperationException("no phases");
        int checkedLegs = 0;
        for (int i = phases.CurrentIndex; i < phases.Phases.Count; i++)
        {
            Phase phase = phases.Phases[i];
            double? builtFt = phase is PatternEntryPhase entry
                ? entry.PatternAltitude
                : AirborneFollowHelper.PatternWaypointsOf(phase)?.PatternAltitude;
            if (builtFt is not { } ft)
            {
                continue;
            }

            checkedLegs++;
            Assert.True(Math.Abs(ft - expectedFt) <= AltitudeToleranceFt, $"{label}: {phase.Name} built at {ft:F0} ft, expected {expectedFt:F0}");
        }

        Assert.True(checkedLegs > 0, $"{label}: no pattern leg ahead");
        Assert.Null(ac.Pattern.AltitudeOverrideFt);
    }

    /// <summary>Flies the circuit, cleared for the touch-and-go, until a downwind other than <paramref name="flown"/> is built.</summary>
    private static DownwindPhase TickUntilNextDownwind(SimulationEngine engine, DownwindPhase flown)
    {
        for (int t = 0; t < GuardSeconds; t++)
        {
            AircraftState ac = Aircraft(engine);
            ac.Phases!.LandingClearance = ClearanceType.ClearedTouchAndGo;
            engine.TickOneSecond();
            Assert.False(ac.Phases?.CurrentPhase is GoAroundPhase, $"went around at t+{t}s");
            if (ac.Phases?.Phases.OfType<DownwindPhase>().FirstOrDefault(d => !ReferenceEquals(d, flown)) is { } next)
            {
                return next;
            }
        }

        throw new InvalidOperationException($"no next downwind within {GuardSeconds} s");
    }

    private static RunwayInfo Runway(string designator) =>
        NavigationDatabase.Instance.GetRunway("FAT", designator) ?? throw new InvalidOperationException($"KFAT {designator} missing");

    private static AircraftState Aircraft(SimulationEngine engine) =>
        engine.FindAircraft(Callsign) ?? throw new InvalidOperationException($"{Callsign} is not in the world");

    /// <summary>A point from <paramref name="rwy"/>'s threshold, along its heading and across it (positive right).</summary>
    private static LatLon Offset(RunwayInfo rwy, double alongNm, double crossNm)
    {
        LatLon onCenterline = GeoMath.ProjectPoint(new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude), rwy.TrueHeading, alongNm);
        return GeoMath.ProjectPoint(onCenterline, rwy.TrueHeading + 90.0, crossNm);
    }

    private static (SimulationEngine Engine, AircraftState Aircraft) Build(Placement placement)
    {
        SimulationEngine engine = new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "3812",
                ScenarioName = "3812",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "FAT",
            },
        };

        RunwayInfo rwy = Fat29R;
        TrueHeading heading = rwy.TrueHeading + placement.HeadingOffsetDeg;
        AircraftState ac = new()
        {
            Callsign = Callsign,
            AircraftType = "C172",
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = rwy.ElevationFt + placement.AglFt,
            IndicatedAirspeed = IasKts,
            Position = Offset(rwy, placement.AlongTrackNm, placement.CrossTrackNm),
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "FAT",
                Destination = "FAT",
                FlightRules = "IFR",
            },
        };
        ac.Declination = MagneticDeclination.GetDeclination(ac.Position, engine.Scenario.MagneticModelDateUtc);
        ac.Approach.HasReportedFieldInSight = true;
        engine.World.AddAircraft(ac);
        return (engine, ac);
    }

    /// <summary>
    /// A position from the 29R threshold: along the runway heading (negative short of the threshold), across it (positive right),
    /// the heading flown as an offset off the final, and the height above the threshold.
    /// </summary>
    private readonly record struct Placement(double AlongTrackNm, double CrossTrackNm, double HeadingOffsetDeg, double AglFt);
}
