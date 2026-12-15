using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

/// <summary>
/// YAAT-3109: a second <c>EF</c> on final must not turn an arrival into a touch-and-go.
/// Every pattern entry stamps the transient <see cref="PhaseList.TrafficDirection"/> for
/// go-around geometry, so a rebuilt circuit may only read that field as pattern-work intent
/// when the aircraft is actually staying in the pattern — a persistent
/// <see cref="AircraftPattern.TrafficDirection"/> (MLT/MRT/CTO MLT) that survives the FH vector
/// clearing the transient one. The reported case: <c>EF 29R</c> then <c>EF 29R</c> again at
/// S3-FAT-3 rebuilt the circuit ending in <see cref="TouchAndGoPhase"/> instead of
/// <see cref="LandingPhase"/>.
/// </summary>
public class SecondEnterFinalTests
{
    private const string RunwayDesignator = "29R";
    private const string Callsign = "N3109EF";

    private readonly ITestOutputHelper _output;

    public SecondEnterFinalTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    private static RunwayInfo Fat29R()
    {
        RunwayInfo? runway = NavigationDatabase.Instance.GetRunway("KFAT", RunwayDesignator);
        Assert.NotNull(runway);
        return runway;
    }

    /// <summary>
    /// A BE36 2 nm outbound from the threshold and 3 nm off the right side of the extended
    /// centerline, at pattern altitude — the base position the controller issues EF from.
    /// </summary>
    private static AircraftState MakeOnRightBase(RunwayInfo runway)
    {
        var reciprocal = new TrueHeading((runway.TrueHeading.Degrees + 180) % 360);
        (double Lat, double Lon) centerline = GeoMath.ProjectPoint(runway.ThresholdLatitude, runway.ThresholdLongitude, reciprocal, 2.0);
        var rightHeading = new TrueHeading((runway.TrueHeading.Degrees + 90) % 360);
        (double Lat, double Lon) position = GeoMath.ProjectPoint(centerline.Lat, centerline.Lon, rightHeading, 3.0);

        return new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "BE36",
            Position = new LatLon(position.Lat, position.Lon),
            Altitude = 1500,
            TrueHeading = new TrueHeading((runway.TrueHeading.Degrees + 270) % 360),
            IndicatedAirspeed = 110,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan { Destination = runway.AirportId, FlightRules = "VFR" },
            Phases = new PhaseList { AssignedRunway = runway },
        };
    }

    /// <summary>
    /// A BE36 lined up and waiting on the runway with its takeoff roll queued behind, the chain a runway
    /// spawn gets, so a <c>CTO MLT</c> rolls it and appends the closed-traffic circuit.
    /// </summary>
    private static AircraftState MakeLinedUp(RunwayInfo runway)
    {
        var ac = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "BE36",
            Position = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            TrueHeading = runway.TrueHeading,
            Altitude = runway.ElevationFt,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = runway.AirportId,
                Destination = runway.AirportId,
                FlightRules = "VFR",
            },
            Phases = new PhaseList { AssignedRunway = runway },
        };
        ac.Phases.Add(new LinedUpAndWaitingPhase());
        ac.Phases.Add(new TakeoffPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return ac;
    }

    private static CommandResult EnterFinal(AircraftState ac) =>
        PatternCommandHandler.TryEnterPattern(
            ac,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = null,
                EntryLeg = PatternEntryLeg.Final,
                RunwayId = RunwayDesignator,
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

    private static Phase? Terminator(AircraftState ac) =>
        ac.Phases!.Phases.LastOrDefault(p => p is LandingPhase or HelicopterLandingPhase or TouchAndGoPhase or StopAndGoPhase or LowApproachPhase);

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int t = 0; t < seconds; t++)
        {
            engine.TickOneSecond();
        }
    }

    private static bool TickUntil(SimulationEngine engine, int maxSeconds, Func<bool> reached)
    {
        for (int t = 0; t < maxSeconds; t++)
        {
            if (reached())
            {
                return true;
            }
            engine.TickOneSecond();
        }
        return reached();
    }

    [Fact]
    public void Arrival_SecondEf_KeepsLandingTerminal()
    {
        RunwayInfo runway = Fat29R();
        AircraftState ac = MakeOnRightBase(runway);

        CommandResult first = EnterFinal(ac);
        Assert.True(first.Success, first.Message);
        Assert.IsType<LandingPhase>(Terminator(ac));
        Assert.NotNull(ac.Phases!.TrafficDirection);
        Assert.Null(ac.Pattern.TrafficDirection);

        // The second entry sees the direction the first one stamped. An arrival is not staying
        // in the pattern, so that stamp must not authorize a touch-and-go.
        CommandResult second = EnterFinal(ac);
        Assert.True(second.Success, second.Message);
        Assert.IsType<LandingPhase>(Terminator(ac));
    }

    [Fact]
    public void ClosedTrafficViaMrt_EnterFinal_KeepsTouchAndGo()
    {
        RunwayInfo runway = Fat29R();
        AircraftState ac = MakeOnRightBase(runway);

        CommandResult mrt = PatternCommandHandler.TryChangePatternDirection(
            ac,
            PatternDirection.Right,
            runwayId: null,
            altitudeOverride: null,
            ActiveRunways.Empty,
            groundLayout: null
        );
        Assert.True(mrt.Success, mrt.Message);
        Assert.Equal(PatternDirection.Right, ac.Pattern.TrafficDirection);

        CommandResult ef = EnterFinal(ac);
        Assert.True(ef.Success, ef.Message);
        Assert.IsType<TouchAndGoPhase>(Terminator(ac));

        // Not vectored, so the persistent direction is still closed-traffic intent: re-entering
        // again still cycles.
        CommandResult efAgain = EnterFinal(ac);
        Assert.True(efAgain.Success, efAgain.Message);
        Assert.IsType<TouchAndGoPhase>(Terminator(ac));
        Assert.Equal(PatternDirection.Right, ac.Pattern.TrafficDirection);
    }

    [Fact]
    public void ClosedTrafficVectoredOff_EfAfterVector_FullStop()
    {
        RunwayInfo runway = Fat29R();
        var groundData = new TestAirportGroundData();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-3109-second-ef",
                ScenarioName = "closed traffic vectored off, then EF",
                RngSeed = 1,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = runway.AirportId,
            },
        };
        engine.World.GroundLayout = groundData.GetLayout(runway.AirportId);

        AircraftState ac = MakeLinedUp(runway);
        engine.World.AddAircraft(ac);

        CommandResult cto = engine.SendCommand(Callsign, "CTO MLT");
        Assert.True(cto.Success, cto.Message);
        Assert.Equal(PatternDirection.Left, ac.Pattern.TrafficDirection);

        // Fly the departure and onto the first circuit leg before vectoring off it.
        bool inPattern = TickUntil(engine, 240, () => ac.Phases?.CurrentPhase is CrosswindPhase or DownwindPhase);
        Assert.True(inPattern, $"the aircraft never reached a circuit leg; current phase is {ac.Phases?.CurrentPhase?.Name ?? "(none)"}");

        CommandResult fh = engine.SendCommand(Callsign, "FH 360");
        Assert.True(fh.Success, fh.Message);
        Tick(engine, 10);

        PatternDirection? phasesDirection = ac.Phases?.TrafficDirection;
        PatternDirection? patternDirection = ac.Pattern.TrafficDirection;
        _output.WriteLine(
            $"After FH 360: Phases.TrafficDirection={phasesDirection?.ToString() ?? "null"}, "
                + $"Pattern.TrafficDirection={patternDirection?.ToString() ?? "null"}, "
                + $"current={ac.Phases?.CurrentPhase?.Name ?? "(none)"}"
        );

        // The vector clears the circuit's transient direction; the CTO MLT's persistent intent survives.
        Assert.Null(phasesDirection);
        Assert.Equal(PatternDirection.Left, patternDirection);

        CommandResult ef = engine.SendCommand(Callsign, $"EF {RunwayDesignator}");
        Assert.True(ef.Success, ef.Message);
        Tick(engine, 5);
        Assert.IsType<LandingPhase>(Terminator(ac));

        // The full-stop entry ends closed traffic: with the vector before it the aircraft is landing,
        // so a second EF must not read its own stamp as touch-and-go intent.
        Assert.Null(ac.Pattern.TrafficDirection);
        CommandResult efAgain = engine.SendCommand(Callsign, $"EF {RunwayDesignator}");
        Assert.True(efAgain.Success, efAgain.Message);
        Tick(engine, 5);
        Assert.IsType<LandingPhase>(Terminator(ac));
        Assert.Null(ac.Pattern.TrafficDirection);
    }

    [Fact]
    public void Arrival_EfThenExtendRollback_KeepsLandingTerminal()
    {
        RunwayInfo runway = Fat29R();
        AircraftState ac = MakeOnRightBase(runway);

        CommandResult ef = EnterFinal(ac);
        Assert.True(ef.Success, ef.Message);
        Assert.IsType<LandingPhase>(Terminator(ac));
        PatternDirection direction = ac.Phases!.TrafficDirection ?? throw new InvalidOperationException("the pattern entry stamped no direction");
        Assert.Null(ac.Pattern.TrafficDirection);

        // The arrival is back on the circuit's crosswind leg when the controller extends upwind,
        // so EXT rolls the circuit back through RebuildPatternFromLeg.
        PatternWaypoints waypoints = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, AircraftCategory.Piston, "BE36", 0, direction)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        ac.Phases = new PhaseList { AssignedRunway = runway, TrafficDirection = direction };
        ac.Phases.Add(new CrosswindPhase { Waypoints = waypoints });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult ext = PatternCommandHandler.TryExtendPattern(ac, PatternEntryLeg.Upwind, ActiveRunways.Empty, null);
        Assert.True(ext.Success, ext.Message);
        Assert.IsType<LandingPhase>(Terminator(ac));
    }
}
