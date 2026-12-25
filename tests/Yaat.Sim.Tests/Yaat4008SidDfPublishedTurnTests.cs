using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

/// <summary>
/// YAAT-4008: a charted SID's direct-to-fix leg that follows its opening heading legs is flown with its published turn, even the
/// long way. KWMC FESKO2 runway 03 climbs on a 027.6 heading (VA) and then turns left direct FESKO (DF, turn L) though FESKO lies
/// to the right of that heading; the same SID flown as the KWMC obstacle departure ("Use FESKO DEPARTURE") turns the same way.
/// The departure procedure owns only the turn: once it is complete it hands over with the DF's fix the route's first target, so
/// the route flies the fix with its published restrictions (KJFK SKORR6 runway 31L: SKORR at or below 210 knots).
/// </summary>
public class Yaat4008SidDfPublishedTurnTests
{
    private const string Fix = "FESKO";

    private readonly ITestOutputHelper _output;

    public Yaat4008SidDfPublishedTurnTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Fesko2Rwy03_ShortWayIsRight_FliesThePublishedLeftTurnToFesko()
    {
        AircraftState ac = Spawn("KWMC", "I S P 3 FESKO2.FESKO");
        AssertTheShortWayFromTheCifpIsRight(ac);

        Assert.True(Cto(ac, "CTO").Success);

        AssertTurnsLeftAndReachesFesko(ac);
    }

    [Fact]
    public void Wmc3_ReferralOdp_FliesTheFesko2PublishedLeftTurnToFesko()
    {
        AircraftState ac = Spawn("KWMC", "I S P 3 FESKO");

        CommandResult result = Cto(ac, "CTO ODP3");

        Assert.True(result.Success, result.Message);
        Assert.Equal("FESKO2", Assert.Single(ac.Phases!.Phases.OfType<InitialClimbPhase>()).DepartureSidId);
        AssertTurnsLeftAndReachesFesko(ac);
    }

    [Fact]
    public void Skorr6Rwy31L_HoldsSkorrs210KnotLimitUntilPassingSkorr()
    {
        AircraftState ac = Spawn("KJFK", "I L J 31L SKORR6.SKORR B738");
        Assert.True(Cto(ac, "CTO").Success);
        PhaseContext ctx = FlightContext(ac);
        double fastest = 0;
        bool sawProcedure = false;
        NavigationTarget? firstAtHandOver = null;
        bool sawJoinedLeg = false;

        for (int t = 0; (t < 1800) && !ac.Targets.HasSequenced("SKORR"); t++)
        {
            PhaseRunner.Tick(ac, ctx);
            bool inProcedure = ac.Phases!.CurrentPhase is DepartureProcedurePhase;
            if (sawProcedure && !inProcedure)
            {
                firstAtHandOver ??= ac.Targets.NavigationRoute.FirstOrDefault();
            }

            sawProcedure |= inProcedure;
            sawJoinedLeg |= OnJoinedLeg(ac);
            FlightPhysics.Update(ac, 1.0);
            fastest = Math.Max(fastest, ac.IndicatedAirspeed);
        }

        _output.WriteLine($"fastest before SKORR {fastest:F1} KIAS; first route target at hand-over {firstAtHandOver?.Name}");
        Assert.True(ac.Targets.HasSequenced("SKORR"), "never passed SKORR");
        Assert.True(sawJoinedLeg, "the procedure never flew a joined direct-to-fix leg (EndsAfterTurn) toward SKORR");
        Assert.NotNull(firstAtHandOver);
        Assert.Equal("SKORR", firstAtHandOver.Name);
        Assert.Equal(210, firstAtHandOver.SpeedRestriction?.SpeedKts);
        Assert.True(fastest <= 210.5, $"flew {fastest:F1} KIAS before SKORR, whose published limit is 210");
    }

    /// <summary>
    /// KCOE COE2 runway 20 (CA, CA, then a right turn direct COE, then KARPS): COE is on the field, so the route drops it as near
    /// the departure, and the joined direct-to-fix leg toward it is dropped too. The departure flies as before YAAT-4008: the two
    /// course legs, then the route from its first fix.
    /// </summary>
    [Fact]
    public void Coe2Rwy20_JoinedLegToTheOnFieldCoe_IsDropped_FliesTheCourseLegsThenTheRoute()
    {
        AircraftState ac = Spawn("KCOE", "I L J 20 COE2.KARPS B738");
        Assert.True(Cto(ac, "CTO").Success);
        InitialClimbPhase climb = Assert.Single(ac.Phases!.Phases.OfType<InitialClimbPhase>());

        Assert.DoesNotContain(climb.DepartureRoute, target => target.Name == "COE");
        Assert.NotNull(climb.DepartureProcedureLegs);
        Assert.Equal([ProcedureLegType.CourseToAltitude, ProcedureLegType.CourseToAltitude], climb.DepartureProcedureLegs.Select(leg => leg.Type));
        string first = climb.DepartureRoute[0].Name;
        List<string> route = FlyToHandOver(ac);
        _output.WriteLine($"route at hand-over [{string.Join(", ", route)}]");
        Assert.Equal(first, route.FirstOrDefault());
    }

    /// <summary>
    /// A joined direct-to-fix leg whose published turn is never armed, the heading already within 10 degrees of the bearing to the
    /// fix, ends at once: the phase hands over with the fix the route's first target and no turn preferred.
    /// </summary>
    [Fact]
    public void JoinedLeg_HeadingAlreadyOnTheFix_HandsOverAtOnceWithTheFixFirstAndNoPreferredTurn()
    {
        LatLon fesko = FeskoPosition();
        LatLon start = GeoMath.ProjectPoint(fesko, new TrueHeading(180), 10);
        var leg = new ProcedureLeg
        {
            Type = ProcedureLegType.DirectToFix,
            FixName = Fix,
            FixPosition = fesko,
            Turn = TurnDirection.Left,
            EndsAfterTurn = true,
        };
        var ac = new AircraftState
        {
            Callsign = "N4008",
            AircraftType = "B738",
            Position = start,
            TrueHeading = new TrueHeading(GeoMath.BearingTo(start, fesko) + 5),
            Altitude = 9000,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KWMC",
                Destination = "KSLC",
                Route = "FESKO1 FESKO",
                Altitude = PlannedAltitude.Ifr(17000),
                FlightRules = "IFR",
            },
            Phases = new PhaseList(),
        };
        ac.Phases.Add(new DepartureProcedurePhase { Legs = [leg], PostRoute = [new NavigationTarget { Name = Fix, Position = fesko }] });
        PhaseContext ctx = FlightContext(ac);

        for (int t = 0; (t < 2) && (ac.Phases.CurrentPhase is not { } current || current is DepartureProcedurePhase); t++)
        {
            PhaseRunner.Tick(ac, ctx);
        }

        Assert.IsNotType<DepartureProcedurePhase>(ac.Phases.CurrentPhase);
        Assert.Equal(Fix, ac.Targets.NavigationRoute.FirstOrDefault()?.Name);
        Assert.Single(ac.Targets.NavigationRoute, target => target.Name == Fix);
        Assert.Null(ac.Targets.PreferredTurnDirection);
    }

    private static bool OnJoinedLeg(AircraftState ac) =>
        (ac.Phases!.CurrentPhase is DepartureProcedurePhase procedure)
        && (procedure.ActiveLegIndex < procedure.Legs.Count)
        && procedure.Legs[procedure.ActiveLegIndex].EndsAfterTurn;

    /// <summary>Flies until the departure procedure hands over and returns the route's fixes then; fails as hung after 1800 s.</summary>
    private static List<string> FlyToHandOver(AircraftState ac)
    {
        PhaseContext ctx = FlightContext(ac);
        bool sawProcedure = false;
        for (int t = 0; t < 1800; t++)
        {
            PhaseRunner.Tick(ac, ctx);
            bool inProcedure = ac.Phases!.CurrentPhase is DepartureProcedurePhase;
            if (sawProcedure && !inProcedure)
            {
                return [.. ac.Targets.NavigationRoute.Select(target => target.Name)];
            }

            sawProcedure |= inProcedure;
            FlightPhysics.Update(ac, 1.0);
        }

        Assert.Fail($"hung: the departure procedure never handed over (saw it: {sawProcedure})");
        return [];
    }

    private static AircraftState Spawn(string airport, string spawn)
    {
        (SpawnRequest? request, string? parseError) = SpawnParser.Parse(spawn);
        Assert.Null(parseError);
        Assert.NotNull(request);
        (AircraftState? ac, string? error) = AircraftGenerator.Generate(
            request,
            primaryAirportId: airport,
            existingAircraft: [],
            groundLayout: null,
            rng: new Random(42),
            new BeaconCodePool()
        );
        Assert.True(ac is not null, error);
        ac.Phases!.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return ac;
    }

    private CommandResult Cto(AircraftState ac, string text)
    {
        CommandResult result = CommandDispatcher.Dispatch(CommandParser.Parse(text).Value!, ac, TestDispatch.Context(new Random(42)));
        _output.WriteLine($"{text}: Success={result.Success} Message={result.Message}");
        return result;
    }

    private static PhaseContext FlightContext(AircraftState ac)
    {
        PhaseContext minimal = CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty);
        return new PhaseContext
        {
            ActiveRunways = minimal.ActiveRunways,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = minimal.Category,
            DeltaSeconds = 1.0,
            Runway = minimal.Runway,
            FieldElevation = minimal.FieldElevation,
            Logger = minimal.Logger,
        };
    }

    private static LatLon FeskoPosition()
    {
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition(Fix) ?? throw new InvalidOperationException($"{Fix} missing");
        return new LatLon(lat, lon);
    }

    private static double RightWay(double headingTrueDeg, double bearingTrueDeg) => (((bearingTrueDeg - headingTrueDeg) % 360.0) + 360.0) % 360.0;

    /// <summary>
    /// The runway 03 transition as the CIFP codes it (VA then DF FESKO turn left), and the turn from the VA heading at the departure
    /// end to the bearing to FESKO: shorter to the right, so a left turn is the published long way.
    /// </summary>
    private void AssertTheShortWayFromTheCifpIsRight(AircraftState ac)
    {
        CifpSidProcedure? sid = NavigationDatabase.Instance.GetSid("KWMC", "FESKO2");
        Assert.NotNull(sid);
        Assert.True(sid.RunwayTransitions.TryGetValue("RW03", out CifpTransition? runway), "FESKO2 must carry the RW03 transition");
        CifpLeg va = runway.Legs[0];
        CifpLeg df = runway.Legs[1];
        Assert.Equal(CifpPathTerminator.VA, va.PathTerminator);
        Assert.Equal(CifpPathTerminator.DF, df.PathTerminator);
        Assert.Equal(Fix, df.FixIdentifier);
        Assert.Equal('L', df.TurnDirection);

        RunwayInfo rwy = ac.Phases!.AssignedRunway!;
        var der = new LatLon(rwy.EndLatitude, rwy.EndLongitude);
        double vaTrue = new MagneticHeading(va.OutboundCourse!.Value).ToTrue(MagneticDeclination.GetDeclination(der)).Degrees;
        double bearing = GeoMath.BearingTo(der, FeskoPosition());
        double rightWay = RightWay(vaTrue, bearing);
        _output.WriteLine(
            $"VA {va.OutboundCourse} mag = {vaTrue:F1} true; bearing DER to {Fix} {bearing:F1}; right {rightWay:F1}, left {360 - rightWay:F1}"
        );
        Assert.True(rightWay < 180, $"the short way to {Fix} from the VA heading is not right: right {rightWay:F1}, left {360 - rightWay:F1}");
    }

    /// <summary>
    /// Flies from the takeoff clearance (<see cref="TurnObserver"/>): the turn toward FESKO from where the VA ends must be a left
    /// turn with no tick turning right, from a point where the short way is right; the hand-over must leave FESKO the route's first
    /// target, flown once by the route; and the aircraft must then reach FESKO.
    /// </summary>
    private void AssertTurnsLeftAndReachesFesko(AircraftState ac)
    {
        PhaseContext ctx = FlightContext(ac);
        var observer = new TurnObserver(FeskoPosition());
        for (int t = 0; (t < 1800) && !observer.Finished; t++)
        {
            PhaseRunner.Tick(ac, ctx);
            observer.AfterPhases(ac);
            double before = ac.TrueHeading.Degrees;
            FlightPhysics.Update(ac, 1.0);
            observer.AfterPhysics(ac, before);
        }

        _output.WriteLine($"right way at the VA's end {observer.RightWayAtVaEnd:F1}; turned {observer.Turned:F1} deg");
        _output.WriteLine($"largest right step {observer.LargestRightStep:F2}, closest to {Fix} {observer.Closest:F2} nm");
        _output.WriteLine($"route at hand-over [{string.Join(", ", observer.RouteAtHandOver ?? [])}]");
        Assert.NotNull(observer.RightWayAtVaEnd);
        Assert.True(observer.RightWayAtVaEnd < 180, $"at the VA's end the short way to {Fix} is not right: right {observer.RightWayAtVaEnd:F1}");
        Assert.True(observer.TurnDone, $"the turn toward {Fix} never ended");
        Assert.True(observer.Turned < -90, $"the turn toward {Fix} was {observer.Turned:F1} deg (negative is left): not the published left turn");
        Assert.True(observer.LargestRightStep < 1.0, $"the heading turned right by {observer.LargestRightStep:F2} deg in one second");
        Assert.True(observer.Closest < 1.0, $"never reached {Fix}: closest {observer.Closest:F2} nm");
        Assert.NotNull(observer.RouteAtHandOver);
        Assert.Equal(Fix, observer.RouteAtHandOver.FirstOrDefault());
        Assert.Single(observer.RouteAtHandOver, name => Fix.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// What one flight shows tick by tick: the right way to the fix where the VA ends (the procedure leaves its first leg), the turn
    /// summed from there until the heading is within 10 degrees of the bearing, the closest approach to the fix, and the route at the
    /// procedure's hand-over.
    /// </summary>
    private sealed class TurnObserver(LatLon fix)
    {
        private bool _sawFirstLeg;
        private bool _sawProcedure;

        public double? RightWayAtVaEnd { get; private set; }

        public bool TurnDone { get; private set; }

        public double Turned { get; private set; }

        public double LargestRightStep { get; private set; }

        public double Closest { get; private set; } = double.MaxValue;

        public List<string>? RouteAtHandOver { get; private set; }

        public bool Finished => (Closest < 1.0) && (RouteAtHandOver is not null);

        /// <summary>Observes the tick's phases: the end of the VA and the hand-over.</summary>
        public void AfterPhases(AircraftState ac)
        {
            bool inProcedure = ac.Phases!.CurrentPhase is DepartureProcedurePhase;
            if (_sawProcedure && !inProcedure && (RouteAtHandOver is null))
            {
                RouteAtHandOver = [.. ac.Targets.NavigationRoute.Select(target => target.Name)];
            }

            _sawProcedure |= inProcedure;
            bool onFirstLeg = ac.Phases.CurrentPhase is DepartureProcedurePhase { ActiveLegIndex: 0 };
            _sawFirstLeg |= onFirstLeg;
            if (_sawFirstLeg && !onFirstLeg && (RightWayAtVaEnd is null))
            {
                RightWayAtVaEnd = RightWay(ac.TrueHeading.Degrees, GeoMath.BearingTo(ac.Position, fix));
            }
        }

        /// <summary>Observes the tick's physics from where the VA ended: the closest approach, and the turn until it is done.</summary>
        public void AfterPhysics(AircraftState ac, double headingBefore)
        {
            if (RightWayAtVaEnd is null)
            {
                return;
            }

            Closest = Math.Min(Closest, GeoMath.DistanceNm(ac.Position, fix));
            if (TurnDone)
            {
                return;
            }

            double step = ((ac.TrueHeading.Degrees - headingBefore + 540.0) % 360.0) - 180.0;
            Turned += step;
            LargestRightStep = Math.Max(LargestRightStep, step);
            TurnDone = ac.TrueHeading.AbsAngleTo(new TrueHeading(GeoMath.BearingTo(ac.Position, fix))) < 10;
        }
    }
}
