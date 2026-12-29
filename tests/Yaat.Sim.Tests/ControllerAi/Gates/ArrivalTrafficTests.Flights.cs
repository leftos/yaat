using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>The pattern estimate against the same aircraft flown through the engine to the landing threshold in still air.</summary>
public partial class ArrivalTrafficTests
{
    [Theory]
    [InlineData("C172", "28L", 0.5, 70.0, false, TurnModel.Instant)]
    [InlineData("C172", "28L", 0.5, 70.0, false, TurnModel.Ramp)]
    [InlineData("C172", "28L", 0.5, 70.0, true, TurnModel.Instant)]
    [InlineData("C172", "28L", 0.5, 70.0, true, TurnModel.Ramp)]
    [InlineData("B738", "28R", null, null, false, TurnModel.Instant)]
    [InlineData("B738", "28R", null, null, false, TurnModel.Ramp)]
    public void PatternEstimate_AgreesWithTheFlownTime(string type, string runway, double? sizeNm, double? kts, bool shortApproach, TurnModel model)
    {
        (SimulationEngine engine, AircraftState arrival) = Downwind(new Flight(type, runway, sizeNm, kts, shortApproach ? -0.5 : 0.0, model));
        if (shortApproach)
        {
            Told(arrival, PatternCommandHandler.TryMakeShortApproach);
        }

        Tick(engine, 1);
        Assert.IsType<DownwindPhase>(arrival.Phases!.CurrentPhase);
        double estimated = Assert.Single(To(Named("OAK", runway), null, arrival)).SecondsAtPresentSpeed!.Value;
        double flown = SecondsToTheThreshold(engine, arrival, Named("OAK", runway));
        double late = estimated - flown;
        Assert.True((late <= 2) && (late >= -15), $"estimated {estimated:F1} s, flown {flown:F1} s: {late:F1} s late");
    }

    [Theory]
    [InlineData("C172", 1.0, 70.0, TurnModel.Instant)]
    [InlineData("C172", 1.0, 70.0, TurnModel.Ramp)]
    [InlineData("BE20", 2.0, 120.0, TurnModel.Instant)]
    [InlineData("BE20", 2.0, 120.0, TurnModel.Ramp)]
    [InlineData("B738", 3.0, 150.0, TurnModel.Instant)]
    [InlineData("B738", 3.0, 150.0, TurnModel.Ramp)]
    public void EstablishedOnBase_AgreesWithTheFlownTime(string type, double sizeNm, double kts, TurnModel model)
    {
        (SimulationEngine engine, AircraftState arrival) = Downwind(new Flight(type, "28R", sizeNm, kts, 0.0, model));
        TickUntil(engine, () => (arrival.Phases!.CurrentPhase is BasePhase { Waypoints: { } on }) && IsHeading(arrival, on.BaseHeading));
        double estimated = PresentSeconds(arrival);
        double flown = SecondsToTheThreshold(engine, arrival, Runway);
        double late = estimated - flown;
        string figures = $"estimated {estimated:F1} s, flown {flown:F1} s: {late:F1} s late";
        TestContext.Current.TestOutputHelper?.WriteLine(figures);
        Assert.True((late <= 2) && (late >= -15), figures);
    }

    [Theory]
    [InlineData("C172", 70.0)]
    [InlineData("BE20", 120.0)]
    [InlineData("B738", 150.0)]
    [InlineData("B738", null)]
    public void TurningBase_TheEstimateDoesNotJumpLater(string type, double? kts)
    {
        (SimulationEngine engine, AircraftState arrival) = Downwind(new Flight(type, "28R", null, kts, 0.0, TurnModel.Ramp));
        double onDownwind = double.NaN;
        TickUntil(
            engine,
            () =>
            {
                if (arrival.Phases!.CurrentPhase is BasePhase)
                {
                    return true;
                }

                onDownwind = PresentSeconds(arrival);
                return false;
            }
        );
        double onBase = PresentSeconds(arrival);
        string figures = $"{onDownwind:F1} s on the downwind, {onBase:F1} s on the base";
        TestContext.Current.TestOutputHelper?.WriteLine(figures);
        Assert.True(onBase - onDownwind <= 1, figures);
    }

    /// <summary>
    /// ERB 3 from the pattern's width, 90 degrees off the base: outbound from 1 NM out, or inbound from 6 NM out on the far side of the
    /// entry point. The entry ends 0.5 NM short of its point and the turn onto the base starts there. The aircraft slows on the final,
    /// which hides a path read too long, so the path flown is compared too.
    /// </summary>
    [Theory]
    [InlineData(1.0, true, TurnModel.Instant)]
    [InlineData(1.0, true, TurnModel.Ramp)]
    [InlineData(6.0, false, TurnModel.Instant)]
    [InlineData(6.0, false, TurnModel.Ramp)]
    public void EnteringTheBaseAcross_AgreesWithTheFlownTime(double outNm, bool outbound, TurnModel model)
    {
        (SimulationEngine engine, AircraftState arrival) = Downwind(new Flight("C172", "28R", null, 80.0, outNm, model));
        if (!outbound)
        {
            arrival.TrueHeading = arrival.TrueTrack = Runway.TrueHeading;
        }

        Told(arrival, EnterRightBase3);
        Tick(engine, 1);
        Assert.IsType<PatternEntryPhase>(arrival.Phases!.CurrentPhase);
        ArrivalEstimate estimate = Assert.Single(To(Runway, null, arrival));
        double startKts = arrival.GroundSpeed;
        LatLon last = arrival.Position;
        double flownNm = 0;
        int quarters = 0;
        TickUntil(
            engine,
            () =>
            {
                quarters++;
                flownNm += GeoMath.DistanceNm(last, arrival.Position);
                last = arrival.Position;
                bool turnedIn = arrival.Phases?.CurrentPhase is not (PatternEntryPhase or BasePhase);
                return turnedIn && (RunwayOccupancy.DistanceToAssignedThresholdNm(arrival, Runway, Layout("OAK")) <= 0);
            }
        );
        double late = estimate.SecondsAtPresentSpeed!.Value - (quarters / 4.0);
        double pathLate = (estimate.DistanceNm!.Value - flownNm) / startKts * 3600;
        string figures = $"{late:F1} s late; path {estimate.DistanceNm:F2} NM, flown {flownNm:F2} NM: {pathLate:F1} s late";
        TestContext.Current.TestOutputHelper?.WriteLine(figures);
        Assert.True((late <= 2) && (pathLate <= 2) && (pathLate >= -15), figures);
    }

    private static CommandResult EnterRightBase3(AircraftState aircraft) =>
        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                AtOrAboveFt = null,
                FinalDistanceNm = 3,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = false,
                GroundLayout = Layout("OAK"),
            }
        );

    private static double PresentSeconds(AircraftState arrival) => Assert.Single(To(Runway, null, arrival)).SecondsAtPresentSpeed!.Value;

    private static bool IsHeading(AircraftState aircraft, TrueHeading heading) =>
        Math.Abs(Math.IEEERemainder(aircraft.TrueHeading.Degrees - heading.Degrees, 360)) < 1;

    private static void TickUntil(SimulationEngine engine, Func<bool> reached)
    {
        for (int quarters = 0; quarters < 4 * 600; quarters++)
        {
            Tick(engine, 1);
            if (reached())
            {
                return;
            }
        }

        throw new InvalidOperationException("the leg was never reached");
    }

    /// <summary>
    /// One aircraft to put on the downwind of its pattern, <paramref name="PastAbeamNm"/> past abeam the threshold: assigned
    /// <paramref name="Kts"/>, or at the pattern's own speed.
    /// </summary>
    private sealed record Flight(string Type, string Runway, double? SizeNm, double? Kts, double PastAbeamNm, TurnModel Model);

    private static (SimulationEngine Engine, AircraftState Arrival) Downwind(Flight flight)
    {
        RunwayInfo runway = Named("OAK", flight.Runway);
        AircraftCategory category = AircraftCategorization.Categorize(flight.Type);
        AircraftState arrival = Airborne(OffThreshold(0, 0), 100);
        arrival.AircraftType = flight.Type;
        List<Phase> circuit = PatternBuilder.BuildCircuit(
            new PatternCircuitRequest
            {
                Runway = runway,
                Category = category,
                AircraftType = flight.Type,
                WindSpeedKt = 0,
                Direction = (flight.Runway == "28L") ? PatternDirection.Left : PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                TouchAndGo = false,
                FinalDistanceNm = null,
                PatternSizeNm = flight.SizeNm,
                AltitudeOverrideFt = null,
                AirportRunways = NavigationDatabase.Instance.GetRunways("OAK"),
                AuthoredRunway = Layout("OAK").FindRunway(flight.Runway),
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        PatternWaypoints waypoints = ((DownwindPhase)circuit[0]).Waypoints!;
        arrival.Position = GeoMath.ProjectPoint(
            new LatLon(waypoints.DownwindAbeamLat, waypoints.DownwindAbeamLon),
            (flight.PastAbeamNm < 0) ? waypoints.DownwindHeading.ToReciprocal() : waypoints.DownwindHeading,
            Math.Abs(flight.PastAbeamNm)
        );
        arrival.TrueHeading = arrival.TrueTrack = waypoints.DownwindHeading;
        arrival.Altitude = waypoints.PatternAltitude;
        arrival.VerticalSpeed = 0;
        arrival.IndicatedAirspeed = flight.Kts ?? PatternCompression.DownwindSpeed(waypoints, flight.Type, category);
        arrival.Phases = new PhaseList
        {
            AssignedRunway = runway,
            LandingClearance = ClearanceType.ClearedToLand,
            ClearedRunwayId = flight.Runway,
        };
        circuit.ForEach(arrival.Phases.Add);
        if (flight.Kts is { } assignedKts)
        {
            arrival.Targets.HasExplicitSpeedCommand = true;
            arrival.Targets.AssignedSpeed = assignedKts;
            arrival.Targets.TargetSpeed = assignedKts;
        }

        arrival.Phases.Start(CommandDispatcher.BuildMinimalContext(arrival, ActiveRunways.Empty));

        var scenario = new SimScenarioState
        {
            ScenarioId = "test",
            ScenarioName = "Test",
            RngSeed = 1,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = "OAK",
            TurnModel = flight.Model,
        };
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped()) { Scenario = scenario };
        engine.World.AddAircraft(arrival);
        return (engine, arrival);
    }

    private static void Tick(SimulationEngine engine, int quarterSeconds)
    {
        for (int i = 0; i < quarterSeconds; i++)
        {
            engine.TickPhysics(0.25);
        }
    }

    /// <summary>Flies the circuit on until the aircraft, on its final or landing, passes the landing threshold.</summary>
    private static double SecondsToTheThreshold(SimulationEngine engine, AircraftState arrival, RunwayInfo runway)
    {
        for (int quarters = 1; quarters <= 4 * 600; quarters++)
        {
            Tick(engine, 1);
            bool turnedIn = arrival.Phases?.CurrentPhase is not (DownwindPhase or BasePhase);
            if (turnedIn && (RunwayOccupancy.DistanceToAssignedThresholdNm(arrival, runway, Layout("OAK")) <= 0))
            {
                return quarters / 4.0;
            }
        }

        throw new InvalidOperationException($"{arrival.Callsign} never reached the threshold; phase {arrival.Phases?.CurrentPhase?.Name}");
    }
}
