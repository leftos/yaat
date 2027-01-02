using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Phases;

/// <summary>
/// The Class B hold, the clearance request, the check-in and the RPO warning follow the turn being flown, in free flight and
/// in a phase with no path source of its own. A VFR C172 level at 7,500 ft and 130 kt, 1 nm west of the SFO Class B's outer
/// ring. Real airspace.
/// </summary>
public sealed class BravoFreeFlightPathTests : IDisposable
{
    private const string Callsign = "N123AB";
    private const string Sfo = "SFO";

    private static readonly LatLon NearWestRing = new(37.62, -122.885);

    private readonly IDisposable _navScope;
    private readonly ITestOutputHelper _output;

    public BravoFreeFlightPathTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
        _navScope = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
    }

    public void Dispose() => _navScope.Dispose();

    /// <summary>The path curves in from the right of the nose, or from the left: the orbit turns to the other side.</summary>
    [Theory]
    [InlineData(0, TurnDirection.Left)]
    [InlineData(180, TurnDirection.Right)]
    public void HeadingTurningIntoTheBravo_HoldsBeforeEntering(double track, TurnDirection orbit)
    {
        AircraftState ac = WestOfTheRing(track);
        Turn(ac, toTrueHeading: 90);
        Assert.Null(AirspaceDatabase.Default.FindFirstProjectedEntry(ac, 60));

        SoloTick(ac);

        AirspaceBoundaryHoldPhase hold = Assert.IsType<AirspaceBoundaryHoldPhase>(ac.Phases?.CurrentPhase);
        Assert.Equal(AirspaceHoldMode.Orbit, hold.Mode);
        Assert.Equal(AirspaceClass.Bravo, hold.AirspaceClass);
        Assert.Equal(orbit, hold.OrbitDirection);
    }

    [Fact]
    public void HeadingTurningAwayFromTheBravo_NoHold()
    {
        AircraftState ac = WestOfTheRing(track: 90);
        Turn(ac, toTrueHeading: 270);
        Assert.InRange(AirspaceDatabase.Default.FindFirstProjectedEntry(ac, 60)!.TimeToEntrySeconds, 15, 35);

        SoloTick(ac);

        Assert.Null(ac.Phases?.CurrentPhase);
    }

    /// <summary>
    /// A KOAK 28R departure climbing under the SFO 2,100 ft shelf to 3,500, direct MOD behind it: the turn east brings it out
    /// from under that shelf before it reaches the floor, so nothing caps or turns it, and it never enters the Class B.
    /// </summary>
    [Fact]
    public void ADepartureWhoseRouteTurnsItOutFromUnderTheShelf_IsNeverHeld_AndStaysOutside()
    {
        AircraftState ac = Airborne(new LatLon(37.7387, -122.2474), trueHeading: 292.3);
        ac.AircraftType = "C182";
        ac.Altitude = 1485;
        ac.VerticalSpeed = 926;
        ac.IndicatedAirspeed = 80;
        ac.Targets.TargetAltitude = 3500;
        ac.Targets.NavigationRoute.Add(new NavigationTarget { Name = "MOD", Position = new LatLon(37.6258, -120.9544) });
        ac.HasMadeInitialContact = true;
        ac.HasControllerAcknowledgedInitialContact = true;

        for (int t = 0; t < 120; t++)
        {
            SoloTick(ac);
            Assert.Null(ac.Phases?.CurrentPhase);
            FlightPhysics.Update(ac, 1.0);
            Assert.DoesNotContain(AirspaceDatabase.Default.BravoVolumes, v => v.Contains(ac.Position, ac.Altitude));
        }
    }

    [Theory]
    [InlineData(0, 90, true)]
    [InlineData(90, 270, false)]
    public void TheClearanceRequestAndTheCheckIn_FollowTheTurn(double track, double toTrueHeading, bool enters)
    {
        AircraftState ac = WestOfTheRing(track);
        Turn(ac, toTrueHeading);
        Assert.Equal(enters, PilotResponder.CheckInBravoEntry(ac, Scenario(solo: true), AirspaceDatabase.Default) is not null);
        ac.HasMadeInitialContact = true;
        ac.HasControllerAcknowledgedInitialContact = true;

        SoloTick(ac);

        Assert.Equal(enters ? Sfo : null, ac.PendingPilotRequest?.AirspaceIdent);
    }

    [Theory]
    [InlineData(0, 90, true)]
    [InlineData(90, 270, false)]
    public void AMidfieldCrossing_IsHeldOnTheTurnItFlies(double track, double toTrueHeading, bool holds)
    {
        AircraftState ac = WestOfTheRing(track);
        Turn(ac, toTrueHeading);
        var crossing = new MidfieldCrossingPhase { Status = PhaseStatus.Active };
        ac.Phases = new PhaseList();
        ac.Phases.Add(crossing);

        SoloTick(ac);

        Assert.Equal(holds ? crossing : null, ac.Phases.HeldPhase);
    }

    [Theory]
    [InlineData(0, 90, true)]
    [InlineData(90, 270, false)]
    public void AVfrFollow_WarnsTheRpoOnTheTurnItFlies(double track, double toTrueHeading, bool warns)
    {
        AircraftState ac = WestOfTheRing(track);
        Turn(ac, toTrueHeading);
        ac.Phases = new PhaseList();
        ac.Phases.Add(new VfrFollowPhase("N456CD", patternReturn: null) { Status = PhaseStatus.Active });

        PilotProactive.TickRpoPathWarning(ac, Scenario(solo: false), AirspaceDatabase.Default, Context);

        Assert.Equal(warns ? 1 : 0, ac.PendingWarnings.Count);
    }

    /// <summary>
    /// A steady track that grazes the ring, so the entry lies dead ahead while the Class B lies to one side: the orbit goes to
    /// the other side and stays outside for a whole circle and more.
    /// </summary>
    [Theory]
    [InlineData(0, 2, TurnDirection.Left)]
    [InlineData(180, -2, TurnDirection.Right)]
    public void AGrazingTrack_OrbitsToTheSideAwayFromTheRing_AndNeverEnters(double parallel, double towardTheRing, TurnDirection orbit)
    {
        AircraftState ac = Enumerable
            .Range(0, 20)
            .Select(i => WestOfTheRing(parallel + (i * towardTheRing), nm: 0.31))
            .First(a => AirspaceDatabase.Default.FindFirstProjectedEntry(a, 60) is not null);
        ac.HasMadeInitialContact = true;
        ac.HasControllerAcknowledgedInitialContact = true;
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped()) { Scenario = Scenario(solo: true) };
        engine.World.AddAircraft(ac);
        TickUntil(engine, () => ac.Phases?.CurrentPhase is AirspaceBoundaryHoldPhase);
        TurnDirection direction = Assert.IsType<AirspaceBoundaryHoldPhase>(ac.Phases?.CurrentPhase).OrbitDirection;
        _output.WriteLine($"track {ac.TrueTrack.Degrees:F0}, orbit {direction}");

        for (int t = 1; t <= 150; t++)
        {
            engine.TickOneSecond();
            bool inside = AirspaceDatabase.Default.BravoVolumes.Any(v => v.Contains(ac.Position, ac.Altitude));
            Assert.False(inside, $"inside the Class B {t} s into the {direction} orbit, heading {ac.TrueHeading.Degrees:F0}");
        }

        Assert.IsType<AirspaceBoundaryHoldPhase>(ac.Phases?.CurrentPhase);
        Assert.Equal(orbit, direction);
    }

    /// <summary>
    /// A heading that ends the orbit, away from the Class B, but turned to through it: the pilot may hold once more, never
    /// over and over, and stays outside.
    /// </summary>
    [Theory]
    [InlineData("TL 330")]
    [InlineData("TL 300")]
    public void AHeadingThatEndsAnOrbit_AndWhoseTurnClipsTheBravo_HoldsAgainAtMostOnce(string vector)
    {
        AircraftState ac = WestOfTheRing(track: 90);
        ac.HasMadeInitialContact = true;
        ac.HasControllerAcknowledgedInitialContact = true;
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped()) { Scenario = Scenario(solo: true) };
        engine.World.AddAircraft(ac);
        TickUntil(engine, () => (ac.Phases?.CurrentPhase is AirspaceBoundaryHoldPhase) && (ac.TrueHeading.AbsAngleTo(new TrueHeading(150)) <= 3));

        CommandResult result = engine.SendCommand(Callsign, vector);
        Assert.True(result.Success, result.Message);
        Assert.Null(ac.ClearedBravoIdent);
        PredictedPath turn = BravoPathPredictor.PredictFlown(ac, running: null, horizonSeconds: 60);
        Assert.NotNull(BravoPathPredictor.FirstEntry(turn, AirspaceDatabase.Default.BravoVolumes));

        var holds = new HashSet<Phase>(ReferenceEqualityComparer.Instance);
        Phase? first = ac.Phases?.CurrentPhase;
        for (int t = 0; t < 300; t++)
        {
            engine.TickOneSecond();
            if ((ac.Phases?.CurrentPhase is AirspaceBoundaryHoldPhase hold) && (hold != first) && holds.Add(hold))
            {
                _output.WriteLine($"{t} s: held again, heading {ac.TrueHeading.Degrees:F0}, orbit {hold.OrbitDirection}");
            }

            Assert.DoesNotContain(AirspaceDatabase.Default.BravoVolumes, v => v.Contains(ac.Position, ac.Altitude));
        }

        _output.WriteLine($"after 300 s: heading {ac.TrueHeading.Degrees:F0}, assigned {ac.Targets.AssignedMagneticHeading?.Degrees:F0}");
        Assert.True(holds.Count <= 1, $"held again {holds.Count} times");
    }

    private static void TickUntil(SimulationEngine engine, Func<bool> reached)
    {
        for (int t = 0; t < 180; t++)
        {
            engine.TickOneSecond();
            if (reached())
            {
                return;
            }
        }

        Assert.Fail("never reached");
    }

    private static void Turn(AircraftState ac, double toTrueHeading)
    {
        ac.Targets.TargetTrueHeading = new TrueHeading(toTrueHeading);
        ac.Targets.AssignedMagneticHeading = new TrueHeading(toTrueHeading).ToMagnetic(ac.Declination);
    }

    private static void SoloTick(AircraftState ac) =>
        PilotProactive.TickAirspaceBoundaryRespect(ac, Scenario(solo: true), AirspaceDatabase.Default, LookupAirport, Context);

    private static AircraftState WestOfTheRing(double track) => WestOfTheRing(track, nm: 1.0);

    /// <summary><paramref name="nm"/> west of where the eastbound ray from <see cref="NearWestRing"/> meets the ring, outside every volume.</summary>
    private static AircraftState WestOfTheRing(double track, double nm)
    {
        AircraftState probe = Airborne(NearWestRing, trueHeading: 90);
        LatLon ring = AirspaceDatabase.Default.FindFirstProjectedEntry(probe, 60, AirspaceClass.Bravo)!.Intersection;
        AircraftState ac = Airborne(GeoMath.ProjectPoint(ring, new TrueHeading(270), nm), track);
        Assert.Empty(AirspaceDatabase.Default.FindContaining(ac.Position, ac.Altitude));
        return ac;
    }

    private static AircraftState Airborne(LatLon position, double trueHeading)
    {
        var ac = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "C172",
            AirportId = "OAK",
            Position = position,
            TrueHeading = new TrueHeading(trueHeading),
            TrueTrack = new TrueHeading(trueHeading),
            Altitude = 7500,
            IndicatedAirspeed = 130,
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "VFR",
                HasFlightPlan = true,
                Departure = "KHAF",
                Destination = "KOAK",
            },
        };
        ac.Targets.TargetTrueHeading = new TrueHeading(trueHeading);
        return ac;
    }

    private static PhaseContext Context(AircraftState ac)
    {
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "28R")!;
        return new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategorization.Categorize(ac.AircraftType),
            DeltaSeconds = 1.0,
            Runway = runway,
            FieldElevation = runway.ElevationFt,
            Logger = NullLogger.Instance,
            SoloTrainingMode = true,
            StudentPositionType = "APP",
        };
    }

    private static SimScenarioState Scenario(bool solo) =>
        new()
        {
            ScenarioId = "test-bravo-free-flight-path",
            ScenarioName = "Bravo Free Flight Path",
            RngSeed = 1,
            OriginalScenarioJson = "{}",
            SoloTrainingMode = solo,
            PrimaryAirportId = "SFO",
            StudentPositionType = "APP",
        };

    private static LatLon? LookupAirport(string ident) =>
        ident switch
        {
            "OAK" or "KOAK" => new LatLon(37.7213, -122.2208),
            "SFO" or "KSFO" => new LatLon(37.6213, -122.3790),
            _ => null,
        };
}
