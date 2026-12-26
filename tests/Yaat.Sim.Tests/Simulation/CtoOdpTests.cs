using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Mva;
using Yaat.Sim.Data.Odps;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3884: <c>CTO ODPnn</c> flies the airport's textual obstacle departure from the committed ZOA <c>Odps</c> files, and
/// <c>CTO ODPnn</c> / <c>CTO VCOAnn</c> are refused, with nothing about the aircraft changed, where the procedure cannot be flown.
/// Aircraft are spawned lined up on the runway on real navdata, as <see cref="NimiRadarVectorsSidTests"/> spawns them.
/// </summary>
public class CtoOdpTests
{
    private readonly ITestOutputHelper _output;

    public CtoOdpTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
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

    private CommandResult Cto(AircraftState ac, string text, int? altitude)
    {
        ClearedForTakeoffCommand cto = Assert.IsType<ClearedForTakeoffCommand>(CommandParser.Parse(text).Value);
        if (altitude is not null)
        {
            cto = cto with { AssignedAltitude = altitude };
        }

        CommandResult result = CommandDispatcher.Dispatch(cto, ac, TestDispatch.Context(Random.Shared));
        _output.WriteLine($"{text}: Success={result.Success} Message={result.Message}");
        return result;
    }

    private static InitialClimbPhase Climb(AircraftState ac) => Assert.Single(ac.Phases!.Phases.OfType<InitialClimbPhase>());

    private static string AirportOf(AircraftState ac) => ac.Phases!.AssignedRunway?.AirportId ?? ac.FlightPlan.Departure!;

    private static void AssertLeg(ProcedureLeg leg, ProcedureLegType type, double course, double? altitude, TurnDirection? turn)
    {
        Assert.Equal(type, leg.Type);
        Assert.Equal(course, leg.CourseMagnetic);
        Assert.Equal(altitude, leg.TargetAltitudeFt);
        Assert.Equal(turn, leg.Turn);
    }

    /// <summary>
    /// Flies the aircraft from its takeoff clearance until its DepartureProcedurePhase hands over, and returns at the hand-over
    /// tick, before that second's physics.
    /// </summary>
    private void FlyUntilTheProcedureHandsOver(AircraftState ac) => FlyUntilTheProcedureHandsOver(ac, _ => { });

    /// <summary>
    /// As <see cref="FlyUntilTheProcedureHandsOver(AircraftState)"/>, running <paramref name="onProcedureStart"/> once, on the
    /// first tick the DepartureProcedurePhase is current.
    /// </summary>
    private void FlyUntilTheProcedureHandsOver(AircraftState ac, Action<AircraftState> onProcedureStart) =>
        FlyUntilTheProcedureHandsOver(ac, onProcedureStart, _ => { }, 1200);

    /// <summary>
    /// As <see cref="FlyUntilTheProcedureHandsOver(AircraftState, Action{AircraftState})"/>, running <paramref name="eachTick"/>
    /// after every tick's phases (the hand-over tick included), for at most <paramref name="seconds"/>.
    /// </summary>
    private void FlyUntilTheProcedureHandsOver(AircraftState ac, Action<AircraftState> onProcedureStart, Action<AircraftState> eachTick, int seconds)
    {
        PhaseContext minimal = CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty);
        var ctx = new PhaseContext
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
        bool sawProcedure = false;
        for (int t = 0; t < seconds; t++)
        {
            PhaseRunner.Tick(ac, ctx);
            eachTick(ac);
            bool inProcedure = ac.Phases!.CurrentPhase is DepartureProcedurePhase;
            if (sawProcedure && !inProcedure)
            {
                _output.WriteLine($"handed over at t={t}: alt={ac.Altitude:F0}");
                return;
            }

            if (inProcedure && !sawProcedure)
            {
                onProcedureStart(ac);
            }

            sawProcedure |= inProcedure;
            FlightPhysics.Update(ac, 1.0);
        }

        Assert.Fail($"the DepartureProcedurePhase never handed over (saw it: {sawProcedure})");
    }

    private void AssertRefused(AircraftState ac, string text, string expected, int? altitude)
    {
        List<Phase> before = [.. ac.Phases!.Phases];

        CommandResult result = Cto(ac, text, altitude);

        Assert.False(result.Success);
        Assert.Equal(expected, result.Message);
        Assert.Equal(before, ac.Phases.Phases, ReferenceEqualityComparer.Instance);
        Assert.Null(Climb(ac).Departure);
        Assert.Null(ac.Phases.DepartureClearance);
    }

    [Fact]
    public void Merced31_FliesTheHeadingToAltitudeThenTheRoute()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");

        CommandResult result = Cto(ac, "CTO ODP31", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Cleared for takeoff runway 31, obstacle departure procedure", result.Message);
        InitialClimbPhase climb = Climb(ac);
        AssertLeg(Assert.Single(climb.DepartureProcedureLegs!), ProcedureLegType.HeadingToAltitude, 306, 1100, null);
        Assert.Equal(["FRA"], climb.DepartureRoute.Select(t => t.Name));
        Assert.Null(climb.DepartureSidId);
        Assert.IsType<OdpDeparture>(climb.Departure);
    }

    [Fact]
    public void Lander22_InterceptsTheRiwRadialInbound()
    {
        AircraftState ac = Spawn("KLND", "I S P 22 RIW");

        CommandResult result = Cto(ac, "CTO ODP22", null);

        Assert.True(result.Success, result.Message);
        AssertLeg(Assert.Single(Climb(ac).DepartureProcedureLegs!), ProcedureLegType.CourseToAltitude, 40, 8500, TurnDirection.Right);
    }

    [Fact]
    public void Lander22_FlownTheOdp_ClosesOnRiwBeforeHandOver()
    {
        AircraftState ac = Spawn("KLND", "I S P 22 RIW");
        Assert.True(Cto(ac, "CTO ODP22", null).Success);
        (double lat, double lon) riw =
            NavigationDatabase.Instance.GetFixPosition("RIW") ?? throw new InvalidOperationException("RIW missing from navdata");
        var target = new LatLon(riw.lat, riw.lon);
        var distances = new List<double>();

        FlyUntilTheProcedureHandsOver(ac, _ => { }, aircraft => distances.Add(GeoMath.DistanceNm(aircraft.Position, target)), 1200);

        Assert.True(
            distances[^1] < distances[^31],
            $"distance at hand-over {distances[^1]:F1} NM is not less than 30 ticks earlier {distances[^31]:F1} NM"
        );
    }

    /// <summary>
    /// The KLND runway 22 leg's course line: through RIW along 040, converted with RIW's declination (the radial's variation of
    /// record), so the line is R-220 flown inbound.
    /// </summary>
    private static (LatLon Riw, TrueHeading Course) Lander22RadialLine()
    {
        (double lat, double lon) riw =
            NavigationDatabase.Instance.GetFixPosition("RIW") ?? throw new InvalidOperationException("RIW missing from navdata");
        var position = new LatLon(riw.lat, riw.lon);
        double declination = RadialConversion.Declination(NavigationDatabase.Instance, "RIW", null, position);
        return (position, new MagneticHeading(40).ToTrue(declination));
    }

    private static bool OnTheRiwLine(AircraftState ac, LatLon riw, TrueHeading course) =>
        (ac.TrueHeading.AbsAngleTo(course) < 10.0) && (Math.Abs(GeoMath.SignedCrossTrackDistanceNm(ac.Position, riw, course)) <= 0.5);

    [Fact]
    public void Lander22_Jet_CapturesTheRiwR220Line()
    {
        AircraftState ac = Spawn("KLND", "I L J 22 RIW B738");
        Assert.True(Cto(ac, "CTO ODP22", null).Success);
        (LatLon riw, TrueHeading course) = Lander22RadialLine();
        double closestOnCourse = double.MaxValue;
        double worstAfterCapture = 0;
        bool captured = false;
        bool rolledOut = false;
        double widestAfterRollout = 0;

        FlyUntilTheProcedureHandsOver(
            ac,
            _ => { },
            aircraft =>
            {
                double crossTrack = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, riw, course));
                if (aircraft.TrueHeading.AbsAngleTo(course) < 10.0)
                {
                    closestOnCourse = Math.Min(closestOnCourse, crossTrack);
                }

                captured |= OnTheRiwLine(aircraft, riw, course);
                worstAfterCapture = captured ? Math.Max(worstAfterCapture, crossTrack) : worstAfterCapture;
                double offCourse = aircraft.TrueHeading.AbsAngleTo(course);
                rolledOut |= offCourse <= 45.5;
                widestAfterRollout = rolledOut ? Math.Max(widestAfterRollout, offCourse) : widestAfterRollout;
            },
            1200
        );

        _output.WriteLine($"closest on course {closestOnCourse:F2} NM, worst after capture {worstAfterCapture:F2} NM");
        Assert.True(captured, $"never established on RIW R-220: closest with the heading on course {closestOnCourse:F2} NM");
        Assert.True(worstAfterCapture <= 0.5, $"left the RIW R-220 line after capture by {worstAfterCapture:F2} NM");
        Assert.True(widestAfterRollout <= 45.5, $"turned {widestAfterRollout:F1} degrees off the course after the initial turn");
    }

    [Fact]
    public void Lander22_Jet_HoldsTheLegAndThe240KnotLimitUntilEstablished()
    {
        AircraftState ac = Spawn("KLND", "I L J 22 RIW B738");
        Assert.True(Cto(ac, "CTO ODP22", null).Success);
        (LatLon riw, TrueHeading course) = Lander22RadialLine();
        int tick = 0;
        int? takeoffTick = null;
        int? establishedTick = null;
        double establishedAltitude = double.NaN;
        double fastestBefore = 0;
        bool passedTheAltitude = false;
        string? legAtTheAltitude = null;
        int? sequencedTick = null;

        FlyUntilTheProcedureHandsOver(
            ac,
            _ => { },
            aircraft =>
            {
                tick++;
                takeoffTick ??= aircraft.IsOnGround ? null : tick;
                if ((establishedTick is null) && OnTheRiwLine(aircraft, riw, course))
                {
                    establishedTick = tick;
                    establishedAltitude = aircraft.Altitude;
                }

                bool onLeg = aircraft.Phases!.CurrentPhase is DepartureProcedurePhase { ActiveLegIndex: 0 };
                sequencedTick ??= ((takeoffTick is not null) && (!onLeg)) ? tick : null;
                fastestBefore = (establishedTick is null) ? Math.Max(fastestBefore, aircraft.IndicatedAirspeed) : fastestBefore;
                if ((!passedTheAltitude) && (aircraft.Altitude >= 8500))
                {
                    passedTheAltitude = true;
                    legAtTheAltitude =
                        (establishedTick is not null) ? null
                        : (aircraft.Phases!.CurrentPhase is DepartureProcedurePhase phase) ? $"leg {phase.ActiveLegIndex}"
                        : $"phase {aircraft.Phases.CurrentPhase?.Name}";
                }
            },
            1200
        );

        string sinceTakeoff = (establishedTick - takeoffTick)?.ToString(CultureInfo.InvariantCulture) ?? "never";
        _output.WriteLine($"established {sinceTakeoff} s after takeoff at {establishedAltitude:F0} ft; " + $"fastest before {fastestBefore:F1} KIAS");
        Assert.NotNull(establishedTick);
        Assert.True(fastestBefore <= 240.5, $"flew {fastestBefore:F1} KIAS before established on RIW R-220");
        Assert.Equal("leg 0", legAtTheAltitude);
        Assert.True(sequencedTick - establishedTick <= 30, $"the leg sequenced {sequencedTick - establishedTick} s after established");
    }

    /// <summary>The line a navaid-anchored ODP leg flies: through the navaid along the magnetic course, converted with its declination.</summary>
    private static (LatLon Navaid, TrueHeading Course) RadialLine(string navaid, double courseMagnetic)
    {
        (double lat, double lon) pos =
            NavigationDatabase.Instance.GetFixPosition(navaid) ?? throw new InvalidOperationException($"{navaid} missing from navdata");
        var position = new LatLon(pos.lat, pos.lon);
        double declination = RadialConversion.Declination(NavigationDatabase.Instance, navaid, null, position);
        return (position, new MagneticHeading(courseMagnetic).ToTrue(declination));
    }

    [Fact]
    public void PaineField16L_Jet_CapturesTheRadialWithoutOrbiting()
    {
        AircraftState ac = Spawn("KPAE", "I L J 16L PAE.V287.CVV B738");
        Assert.True(Cto(ac, "CTO ODP16L", null).Success);
        // The published leg ends at 3000 ft, before a B738 finishes its turn; flown to 10000 ft instead, the leg lasts through the
        // convergence on the line, where the published right turn must not carry the aircraft round past its intercept heading.
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        legs[0] = new ProcedureLeg(legs[0]) { TargetAltitudeFt = 10000 };
        (LatLon pae, TrueHeading course) = RadialLine("PAE", 236);
        TrueHeading? previous = null;
        double turned = 0;
        bool captured = false;
        bool sequenced = false;
        bool sawLeg = false;

        FlyUntilTheProcedureHandsOver(
            ac,
            _ => { },
            aircraft =>
            {
                bool onLeg = aircraft.Phases!.CurrentPhase is DepartureProcedurePhase { ActiveLegIndex: 0 };
                sequenced |= (sawLeg) && (!onLeg);
                sawLeg |= onLeg;
                if ((aircraft.IsOnGround) || (sequenced))
                {
                    return;
                }

                turned += (previous is { } before) ? before.AbsAngleTo(aircraft.TrueHeading) : 0;
                previous = aircraft.TrueHeading;
                captured |=
                    (aircraft.TrueHeading.AbsAngleTo(course) < 10.0)
                    && (Math.Abs(GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, pae, course)) <= 0.5);
            },
            1200
        );

        _output.WriteLine($"turned {turned:F0} degrees on the PAE R-236 leg, captured {captured}");
        Assert.True(turned < 360, $"turned {turned:F0} degrees on the PAE R-236 leg (an orbit)");
        Assert.True(captured, "never established on PAE R-236");
    }

    [Fact]
    public void AnchoredCaLeg_NeverCapturing_SequencesAtTheGuard()
    {
        AircraftState ac = Spawn("KLND", "I L J 22 RIW B738");
        Assert.True(Cto(ac, "CTO ODP22", null).Success);
        // RIW moved 60 NM square to the line's right: at a 45-degree cut the aircraft closes on the line at about 3 NM a minute,
        // so it cannot reach it inside the 600 s guard.
        (LatLon riw, TrueHeading course) = Lander22RadialLine();
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        legs[0] = new ProcedureLeg(legs[0]) { FixPosition = GeoMath.ProjectPoint(riw, new TrueHeading(course.Degrees + 90), 60) };
        int tick = 0;
        int? startTick = null;
        int? sequencedTick = null;

        FlyUntilTheProcedureHandsOver(
            ac,
            _ => startTick = tick,
            aircraft =>
            {
                tick++;
                bool onLeg = aircraft.Phases!.CurrentPhase is DepartureProcedurePhase { ActiveLegIndex: 0 };
                sequencedTick ??= ((startTick is not null) && (!onLeg)) ? tick : null;
            },
            1200
        );

        int? onTheLeg = sequencedTick - startTick;
        _output.WriteLine($"leg sequenced {onTheLeg} s after the procedure started");
        Assert.NotNull(onTheLeg);
        Assert.InRange(onTheLeg.Value, 599, 601);
    }

    [Fact]
    public void Mer31_FlownPastTheVaAltitude_TurnsRightOnCourseToFra()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");
        Assert.True(Cto(ac, "CTO ODP31", null).Success);

        FlyUntilTheProcedureHandsOver(ac);

        Assert.Equal(TurnDirection.Right, ac.Targets.PreferredTurnDirection);
        Assert.Equal("FRA", ac.Targets.NavigationRoute[0].Name);
    }

    [Fact]
    public void O41Rwy18_AfterEmber_RouteAheadDropsIlaBehind()
    {
        AircraftState ac = Spawn("O41", "I S P 18 ILA.MYV");
        Assert.True(Cto(ac, "CTO ODP18", null).Success);

        FlyUntilTheProcedureHandsOver(ac);

        Assert.Equal(["MYV"], ac.Targets.NavigationRoute.Select(t => t.Name));
    }

    [Fact]
    public void O41Rwy18_CrossingSpeedOnIlaDuringTheOdp_IsRestoredWhenIlaIsDroppedAtHandover()
    {
        AircraftState ac = Spawn("O41", "I S P 18 ILA.MYV");
        Assert.True(Cto(ac, "CTO ODP18", null).Success);
        NavigationTarget? ila = null;

        FlyUntilTheProcedureHandsOver(
            ac,
            aircraft =>
            {
                CrossIlaAt140(aircraft);
                ila = Assert.Single(Assert.IsType<DepartureProcedurePhase>(aircraft.Phases!.CurrentPhase).PostRoute, t => t.Name == "ILA");
                Assert.True(NavigationCommandHandler.HasSpeedRevert(ila), "setup: the CFIX left no speed revert on ILA");
                Assert.Equal(140, aircraft.Targets.AssignedSpeed);
            }
        );

        Assert.Equal(["MYV"], ac.Targets.NavigationRoute.Select(t => t.Name));
        Assert.NotNull(ila);
        Assert.Equal(150, ac.Targets.AssignedSpeed);
        Assert.Equal(150, ac.Targets.TargetSpeed);
    }

    private void CrossIlaAt140(AircraftState ac)
    {
        DispatchCompound(ac, "SPD 150");
        DispatchCompound(ac, "CFIX ILA A080 140");
    }

    private void DispatchCompound(AircraftState ac, string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, $"parse failed for '{text}': {parsed.Reason}");
        CommandResult result = CommandDispatcher.DispatchCompound(
            Assert.IsType<CompoundCommand>(parsed.Value),
            ac,
            TestDispatch.Context(Random.Shared)
        );
        _output.WriteLine($"{text}: Success={result.Success} Message={result.Message}");
        Assert.True(result.Success, result.Message);
    }

    /// <summary>
    /// NOW 8 crosses JIGEB at or above the MEA/MCA for the route of flight: T487 toward ROSLN gives 5,400, which an SR22 is
    /// predicted to reach at JIGEB, so the clearance flies with the crossing on the CF leg to JIGEB.
    /// </summary>
    [Fact]
    public void Now8_SymbolicCrossing_ResolvesToTheMea_AndIsCleared()
    {
        AircraftState ac = Spawn("KNOW", "I S P 8 JIGEB.T487.ROSLN SR22");

        CommandResult result = Cto(ac, "CTO ODP8", null);

        Assert.True(result.Success, result.Message);
        AssertCrossingFloor(ac, "JIGEB", 5400);
    }

    /// <summary>NOW 8's MEA/MCA crossing at JIGEB resolves to 5,400 for T487 toward ROSLN, whatever the type.</summary>
    [Fact]
    public void Now8_SymbolicCrossingAtJigeb_ResolvesTo5400ViaT487TowardRosln()
    {
        AircraftState ac = Spawn("KNOW", "I S P 8 JIGEB.T487.ROSLN C172");
        var request = OdpRequest.From(ac);
        OdpProcedure? clause = OdpRouteResolver.Judge(request, new OdpDeparture("8", null)).Clause;
        Assert.NotNull(clause);
        OdpPath? path = OdpGroupSelector.Select(request, clause, request.Airport, out _, out _);
        Assert.NotNull(path);
        var query = new OdpAltitudeQuery(["JIGEB", "T487", "ROSLN"], null, request.Airport);

        OdpPath? resolved = OdpMinimumAltitudes.Resolve(clause, path, query, out (string Symbol, string? Fix)? unknown);

        Assert.Null(unknown);
        Assert.NotNull(resolved);
        Assert.Equal([new OdpResolvedCrossing("JIGEB", 5400)], resolved.Crossings);
    }

    /// <summary>
    /// LMO 29 crosses GLL at or above the MEA/MCA for the route of flight: V220 toward NIWOT gives MCA 14,500, which the crossing
    /// takes, and the C172's still-air climb does not reach 14,500 by GLL; no climb hold is published there.
    /// </summary>
    [Fact]
    public void Lmo29_C172ViaV220_IsRefusedUnableToCrossGll()
    {
        AircraftState ac = Spawn("KLMO", "I S P 29 GLL.V220.NIWOT C172");

        AssertRefused(ac, "CTO ODP29", $"Unable to cross GLL at or above 14,500 on the runway 29 obstacle departure at {AirportOf(ac)}", null);
    }

    [Fact]
    public void Lmo29_B738ViaV220_IsCleared()
    {
        AircraftState ac = Spawn("KLMO", "I L J 29 GLL.V220.NIWOT B738");

        CommandResult result = Cto(ac, "CTO ODP29", null);

        Assert.True(result.Success, result.Message);
        AssertCrossingFloor(ac, "GLL", 14500);
    }

    /// <summary>V4 toward HOYTT gives 7,000 at GLL, which the C172 reaches.</summary>
    [Fact]
    public void Lmo29_C172ViaV4_IsCleared()
    {
        AircraftState ac = Spawn("KLMO", "I S P 29 GLL.V4.HOYTT C172");

        CommandResult result = Cto(ac, "CTO ODP29", null);

        Assert.True(result.Success, result.Message);
        AssertCrossingFloor(ac, "GLL", 7000);
    }

    /// <summary>
    /// SIY 17 departs MOG at or above the MEA, which no airway gives there: the altitude the clearance gives (CTO ODP17 110 is
    /// 11,000) stands in for it. The C172 cannot reach it in the 2.7 NM to MOG, but the published hold at MOG climbs to it, so the
    /// clearance flies with the hold raised to 11,000 and no crossing floor.
    /// </summary>
    [Fact]
    public void Siy17_C172_HoldPublishedAtMog_IsClearedThoughShort()
    {
        AircraftState ac = Spawn("KSIY", "I S P 17 MOG C172");

        CommandResult result = Cto(ac, "CTO ODP17 110", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        ProcedureLeg hold = Assert.Single(legs, l => l.Type == ProcedureLegType.HoldToAltitude);
        Assert.Equal("MOG", hold.FixName);
        Assert.Equal(11000, hold.TargetAltitudeFt);
        Assert.DoesNotContain(legs, l => l.CrossingAtOrAboveFt is not null);
    }

    /// <summary>
    /// SIY 17 with CTO ODP17 140: the crossing at MOG, 14,000, raises the published hold at MOG to 14,000, above the C172's
    /// 13,000 ft ceiling, so the hold cannot make the crossing (AIM 5-2-9.e.6) and the clearance is refused.
    /// </summary>
    [Fact]
    public void Siy17_C172_HoldAboveItsCeiling_IsRefused()
    {
        AircraftState ac = Spawn("KSIY", "I S P 17 MOG C172");

        AssertRefused(ac, "CTO ODP17 140", $"Unable to cross MOG at or above 14,000 on the runway 17 obstacle departure at {AirportOf(ac)}", null);
    }

    private static void AssertCrossingFloor(AircraftState ac, string fix, int feet)
    {
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!, l => l.CrossingAtOrAboveFt is not null);
        Assert.Equal(fix, leg.FixName);
        Assert.Equal(feet, leg.CrossingAtOrAboveFt);
    }

    private const string Lmo29ViaV4 = "I S P 29 GLL.V4.HOYTT C172";
    private const string UnableAtGll = "unable to cross GLL at or above 7,000, entering the hold at GLL to climb, leaving ";
    private const string LeavingGll = "leaving GLL at ";

    // The C172 climbs about 400 fpm near 6,800 ft (its rate decays to the 13,000 ft ceiling): put at 6,800 within 1.0 NM of
    // GLL it sequences the leg half a mile out below 7,000 and reaches 7,000 by GLL
    private const double LastHalfMileFt = 6800;

    /// <summary>
    /// LMO 29 via V4 crosses GLL at or above 7,000 and publishes no hold there. Put down to 6,200 a mile out, the C172 reaches GLL
    /// low, says so, and climbs in a hold at GLL; it leaves the hold at GLL at or above 7,000, says so, and the procedure hands over.
    /// </summary>
    [Fact]
    public void Lmo29_C172ArrivingLowAtGll_ClimbsInAnUnplannedHold_WithBothCalls()
    {
        AircraftState ac = Spawn("KLMO", Lmo29ViaV4);
        Assert.True(Cto(ac, "CTO ODP29", null).Success);
        var low = new LowAtGll(6200, 1.0);

        FlyUntilTheProcedureHandsOver(ac, _ => { }, low.Observe, 3600);

        string said = string.Join(" | ", ac.PendingWarnings);
        _output.WriteLine($"arrived {low.ArrivedFt:F0} ft, left {low.LeftFt:F0} ft {low.LeftNm:F2} NM from GLL: {said}");
        Assert.True(low.ArrivedFt < 7000, $"arrived at GLL at {low.ArrivedFt:F0} ft");
        ProcedureLeg hold = Assert.IsType<ProcedureLeg>(low.Hold);
        Assert.True(hold.UnplannedCrossingHold);
        Assert.Equal(ProcedureLegType.HoldToAltitude, hold.Type);
        Assert.Equal("GLL", hold.FixName);
        Assert.Equal(TurnDirection.Right, hold.Turn);
        Assert.Equal(7000, hold.TargetAltitudeFt);
        Assert.Null(hold.HoldLegMinutes);
        Assert.True(hold.JoinsRouteAhead);
        int unable = ac.PendingWarnings.FindIndex(w => w.StartsWith(UnableAtGll, StringComparison.Ordinal));
        int leaving = ac.PendingWarnings.FindIndex(w => w.StartsWith(LeavingGll, StringComparison.Ordinal));
        Assert.True(unable >= 0, said);
        Assert.Equal(7000, low.HoldTargetFt);
        Assert.EndsWith(" for 7,000.", ac.PendingWarnings[unable], StringComparison.Ordinal);
        Assert.True(leaving > unable, said);
        Assert.EndsWith(", proceeding on course.", ac.PendingWarnings[leaving], StringComparison.Ordinal);
        Assert.True(low.LeftFt >= 7000, $"left the hold at {low.LeftFt:F0} ft");
        Assert.True(low.LeftNm < 1.0, $"left the hold {low.LeftNm:F2} NM from GLL");
        Assert.IsNotType<DepartureProcedurePhase>(ac.Phases!.CurrentPhase);
    }

    [Fact]
    public void Lmo29_SnapshotInTheUnplannedHold_RestoresAsATwin()
    {
        AircraftState ac = Spawn("KLMO", Lmo29ViaV4);
        AircraftState twin = Spawn("KLMO", Lmo29ViaV4);
        Assert.True(SeededCto(ac, "CTO ODP29").Success);
        Assert.True(SeededCto(twin, "CTO ODP29").Success);
        PhaseContext ctx = FlightContext(ac);
        PhaseContext twinCtx = FlightContext(twin);
        var low = new LowAtGll(6200, 1.0);
        var twinLow = new LowAtGll(6200, 1.0);
        int restoredAt = -1;
        var diverged = new List<string>();

        for (int t = 0; (t < 3600) && ((restoredAt < 0) || (t - restoredAt < 180)); t++)
        {
            PhaseRunner.Tick(ac, ctx);
            PhaseRunner.Tick(twin, twinCtx);
            low.Observe(ac);
            twinLow.Observe(twin);
            if ((restoredAt < 0) && (low.InHoldSeconds >= 10) && (ac.Phases!.CurrentPhase is DepartureProcedurePhase phase))
            {
                string json = JsonSerializer.Serialize(phase.ToSnapshot(), RecordingJsonOptions.Default);
                Assert.Contains("UnplannedCrossingHold", json, StringComparison.Ordinal);
                var restored = DepartureProcedurePhase.FromSnapshot(
                    Assert.IsType<DepartureProcedurePhaseDto>(
                        JsonSerializer.Deserialize<DepartureProcedurePhaseDto>(json, RecordingJsonOptions.Default)
                    )
                );
                ac.Phases.Phases[ac.Phases.Phases.IndexOf(phase)] = restored;
                restoredAt = t;
            }

            if ((restoredAt >= 0) && ((ac.Position != twin.Position) || (ac.Altitude != twin.Altitude)))
            {
                diverged.Add($"t={t}: alt {ac.Altitude:F3}/{twin.Altitude:F3} apart {GeoMath.DistanceNm(ac.Position, twin.Position):F6} NM");
            }

            FlightPhysics.Update(ac, 1.0);
            FlightPhysics.Update(twin, 1.0);
        }

        Assert.True(restoredAt >= 0, "setup: the unplanned hold at GLL never flew 10 s");
        Assert.Empty(diverged);
    }

    [Fact]
    public void Lmo29_VectorOutOfTheUnplannedHold_MakesNoLeavingCall()
    {
        AircraftState ac = Spawn("KLMO", Lmo29ViaV4);
        Assert.True(Cto(ac, "CTO ODP29", null).Success);
        var low = new LowAtGll(6200, 1.0);
        bool vectored = false;

        FlyUntilTheProcedureHandsOver(
            ac,
            _ => { },
            aircraft =>
            {
                low.Observe(aircraft);
                if ((!vectored) && (low.InHoldSeconds >= 10))
                {
                    vectored = true;
                    Assert.True(SeededSend(aircraft, "FH 270").Success);
                }
            },
            3600
        );

        Assert.True(vectored, "setup: the unplanned hold at GLL never flew 10 s");
        Assert.Contains(ac.PendingWarnings, w => w.StartsWith(UnableAtGll, StringComparison.Ordinal));
        Assert.DoesNotContain(ac.PendingWarnings, w => w.StartsWith(LeavingGll, StringComparison.Ordinal));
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

    private static CommandResult SeededCto(AircraftState ac, string text) =>
        CommandDispatcher.Dispatch(Assert.IsType<ClearedForTakeoffCommand>(CommandParser.Parse(text).Value), ac, TestDispatch.Context(new Random(1)));

    private static CommandResult SeededSend(AircraftState ac, string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, $"parse failed for '{text}': {parsed.Reason}");
        return CommandDispatcher.DispatchCompound(Assert.IsType<CompoundCommand>(parsed.Value), ac, TestDispatch.Context(new Random(1)));
    }

    /// <summary>
    /// Watches an LMO 29 flight toward GLL: puts it at <paramref name="lowFt"/> (when set) once within <paramref name="withinNm"/> of
    /// GLL on the leg ending there, and records where that leg sequenced, the altitude, climb target and seconds of the unplanned
    /// hold, and where the leaving call was made.
    /// </summary>
    private sealed class LowAtGll(double? lowFt, double withinNm)
    {
        private bool _forced;
        private bool _onGllLeg;
        private LatLon? _gll;

        public double? SequencedFt { get; private set; }
        public double? SequencedFpm { get; private set; }
        public double? SequencedKts { get; private set; }
        public double? SequencedNm { get; private set; }
        public double? ArrivedFt { get; private set; }
        public double? HoldTargetFt { get; private set; }
        public ProcedureLeg? Hold { get; private set; }
        public int InHoldSeconds { get; private set; }
        public double? LeftFt { get; private set; }
        public double? LeftNm { get; private set; }

        public string Sequenced => $"sequenced at {SequencedFt:F0} ft, {SequencedFpm:F0} fpm, {SequencedKts:F0} kt, {SequencedNm:F3} NM from GLL";

        public void Observe(AircraftState ac)
        {
            bool onGllLeg = (ac.Phases!.CurrentPhase is DepartureProcedurePhase phase) && ObservePhase(ac, phase);
            if (_onGllLeg && (!onGllLeg) && (SequencedFt is null) && (_gll is { } fix))
            {
                SequencedFt = ac.Altitude;
                SequencedFpm = ac.VerticalSpeed;
                SequencedKts = ac.GroundSpeed;
                SequencedNm = GeoMath.DistanceNm(ac.Position, fix);
            }

            _onGllLeg = onGllLeg;
            if ((LeftFt is null) && (_gll is { } gll) && ac.PendingWarnings.Any(w => w.StartsWith(LeavingGll, StringComparison.Ordinal)))
            {
                LeftFt = ac.Altitude;
                LeftNm = GeoMath.DistanceNm(ac.Position, gll);
            }
        }

        /// <summary>Observes the procedure; true while its active leg is the course to GLL.</summary>
        private bool ObservePhase(AircraftState ac, DepartureProcedurePhase phase)
        {
            if ((Hold is null) && (phase.Legs.FirstOrDefault(l => l.UnplannedCrossingHold) is { } hold))
            {
                Hold = hold;
                ArrivedFt = ac.Altitude;
                HoldTargetFt = ac.Targets.TargetAltitude;
            }

            if (phase.ActiveLegIndex >= phase.Legs.Count)
            {
                return false;
            }

            ProcedureLeg leg = phase.Legs[phase.ActiveLegIndex];
            InHoldSeconds += leg.UnplannedCrossingHold ? 1 : 0;
            if ((leg.Type != ProcedureLegType.CourseToFix) || (leg.FixName != "GLL") || (leg.FixPosition is not { } fix))
            {
                return false;
            }

            _gll = fix;
            if ((lowFt is { } low) && (!_forced) && (GeoMath.DistanceNm(ac.Position, fix) < withinNm))
            {
                ac.Altitude = low;
                _forced = true;
            }

            return true;
        }
    }

    /// <summary>
    /// LMO 29 via V4 under CM 050: the controller's altitude is below the GLL crossing, so the C172 flies through GLL at its
    /// assigned altitude with no hold and neither call.
    /// </summary>
    [Fact]
    public void Lmo29_MaintainBelowTheCrossing_FliesThroughGllWithNoHold()
    {
        AircraftState ac = Spawn("KLMO", Lmo29ViaV4);
        Assert.True(Cto(ac, "CTO ODP29", null).Success);
        var watch = new LowAtGll(null, 0);

        FlyUntilTheProcedureHandsOver(ac, aircraft => Assert.True(SeededSend(aircraft, "CM 050").Success), watch.Observe, 3600);

        Assert.True(watch.SequencedFt < 7000, watch.Sequenced);
        Assert.Null(watch.Hold);
        Assert.DoesNotContain(ac.PendingWarnings, w => w.StartsWith("unable to cross GLL", StringComparison.Ordinal));
        Assert.DoesNotContain(ac.PendingWarnings, w => w.StartsWith(LeavingGll, StringComparison.Ordinal));
    }

    /// <summary>
    /// LMO 29 via V4, the C172 put at LastHalfMileFt within 1.0 NM of GLL: it sequences the leg half a mile out below 7,000, but its
    /// climb reaches 7,000 by GLL, so it flies no hold and makes neither call.
    /// </summary>
    [Fact]
    public void Lmo29_ReachingTheCrossingInTheLastHalfMile_FliesNoHold()
    {
        AircraftState ac = Spawn("KLMO", Lmo29ViaV4);
        Assert.True(Cto(ac, "CTO ODP29", null).Success);
        var watch = new LowAtGll(LastHalfMileFt, 1.0);

        FlyUntilTheProcedureHandsOver(ac, _ => { }, watch.Observe, 3600);

        Assert.True(watch.SequencedFt < 7000, watch.Sequenced);
        double atFixFt =
            watch.SequencedFt!.Value + (Math.Max(0, watch.SequencedFpm!.Value) * watch.SequencedNm!.Value / watch.SequencedKts!.Value * 60);
        Assert.True(atFixFt >= 7000, $"{watch.Sequenced}: projected {atFixFt:F0} ft at GLL");
        Assert.Null(watch.Hold);
        Assert.DoesNotContain(ac.PendingWarnings, w => w.StartsWith("unable to cross GLL", StringComparison.Ordinal));
        Assert.DoesNotContain(ac.PendingWarnings, w => w.StartsWith(LeavingGll, StringComparison.Ordinal));
    }

    [Fact]
    public void ProcedureLegDto_RoundTripsOnCourseTurnAndJoinsRouteAhead()
    {
        var last = new ProcedureLeg
        {
            Type = ProcedureLegType.HeadingToAltitude,
            CourseMagnetic = 306,
            TargetAltitudeFt = 1100,
            OnCourseTurn = TurnDirection.Left,
            JoinsRouteAhead = true,
        };
        var plain = new ProcedureLeg
        {
            Type = ProcedureLegType.HeadingToAltitude,
            CourseMagnetic = 306,
            TargetAltitudeFt = 1100,
        };

        var restored = ProcedureLeg.FromSnapshot(
            JsonSerializer.Deserialize<ProcedureLegDto>(
                JsonSerializer.Serialize(last.ToSnapshot(), RecordingJsonOptions.Default),
                RecordingJsonOptions.Default
            )!
        );
        string plainJson = JsonSerializer.Serialize(plain.ToSnapshot(), RecordingJsonOptions.Default);

        Assert.Equal(TurnDirection.Left, restored.OnCourseTurn);
        Assert.True(restored.JoinsRouteAhead);
        Assert.DoesNotContain("OnCourseTurn", plainJson, StringComparison.Ordinal);
        Assert.DoesNotContain("JoinsRouteAhead", plainJson, StringComparison.Ordinal);
        var plainRestored = ProcedureLeg.FromSnapshot(JsonSerializer.Deserialize<ProcedureLegDto>(plainJson, RecordingJsonOptions.Default)!);
        Assert.Null(plainRestored.OnCourseTurn);
        Assert.False(plainRestored.JoinsRouteAhead);
    }

    [Fact]
    public void MoffettField32L_FliesBothHeadingLegs()
    {
        AircraftState ac = Spawn("KNUQ", "I S P 32L OSI");

        CommandResult result = Cto(ac, "CTO ODP32L", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        AssertLeg(legs[0], ProcedureLegType.HeadingToAltitude, 322, 700, null);
        AssertLeg(legs[1], ProcedureLegType.HeadingToAltitude, 140, 4700, TurnDirection.Right);
    }

    [Fact]
    public void Montague36_FliesTheHeadingToInterceptThenTheCourseToIla()
    {
        AircraftState ac = Spawn("O41", "I S P 36 ILA.MYV");

        CommandResult result = Cto(ac, "CTO ODP36", null);

        Assert.True(result.Success, result.Message);
        InitialClimbPhase climb = Climb(ac);
        List<ProcedureLeg> legs = climb.DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        AssertLeg(legs[0], ProcedureLegType.HeadingToIntercept, 320, null, TurnDirection.Left);
        AssertLeg(legs[1], ProcedureLegType.CourseToFix, 325, null, null);
        Assert.Equal("ILA", legs[1].FixName);
        Assert.Equal(["ILA", "MYV"], climb.DepartureRoute.Select(t => t.Name));
    }

    /// <summary>
    /// KTVY runway 17: the heading 337 meets the OGD R-197 line at or past STACO, so the aircraft proceeds direct to STACO, crosses
    /// it and hands over without overshooting it to turn back onto the course.
    /// </summary>
    [Theory]
    [InlineData("C172")]
    [InlineData("B738")]
    public void Tvy17_InterceptAtOrInsideStaco_ProceedsDirectToStaco_AndHandsOver(string type)
    {
        string spawnClass = (type == "C172") ? "S P" : "L J";
        AircraftState ac = Spawn("KTVY", $"I {spawnClass} 17 OGD {type}");
        Assert.True(Cto(ac, "CTO ODP17", null).Success);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.Equal([ProcedureLegType.HeadingToIntercept, ProcedureLegType.CourseToFix], legs.Select(l => l.Type));
        Assert.Equal("STACO", legs[1].FixName);
        (double lat, double lon) staco =
            NavigationDatabase.Instance.GetFixPosition("STACO") ?? throw new InvalidOperationException("STACO missing from navdata");
        var fix = new LatLon(staco.lat, staco.lon);
        double declination = RadialConversion.Declination(NavigationDatabase.Instance, "OGD", null, fix);
        TrueHeading course = new MagneticHeading(17).ToTrue(declination);
        double minDistance = double.MaxValue;
        double maxPast = double.MinValue;

        FlyUntilTheProcedureHandsOver(
            ac,
            _ => { },
            aircraft =>
            {
                minDistance = Math.Min(minDistance, GeoMath.DistanceNm(aircraft.Position, fix));
                if (ProcedureOf(aircraft) is not null)
                {
                    maxPast = Math.Max(maxPast, GeoMath.AlongTrackDistanceNm(aircraft.Position, fix, course));
                }
            },
            2400
        );

        _output.WriteLine($"{type}: min distance to STACO {minDistance:F2} NM, max along-track past it {maxPast:F2} NM");
        Assert.True(minDistance < 0.5, $"closest to STACO {minDistance:F2} NM");
        Assert.True(maxPast <= 0.5, $"flew {maxPast:F2} NM past STACO on course 017 before the CF leg sequenced");
    }

    /// <summary>
    /// Pins each reversed non-ZOA ODP leg as a course-to-fix flown inbound to its fix.
    /// </summary>
    [Theory]
    [InlineData("20N", "15", "TRESA", "TRESA", 136)]
    [InlineData("20N", "33", "TRESA", "TRESA", 136)]
    [InlineData("KNOW", "8", "JIGEB", "JIGEB", 67)]
    [InlineData("KNOW", "26", "JIGEB", "JIGEB", 67)]
    [InlineData("KPWT", "2", "CARRO", "CARRO", 166)]
    [InlineData("KPWT", "20", "CARRO", "CARRO", 166)]
    [InlineData("KRXE", "17", "RIGBY.V21.DBS", "RIGBY", 195)]
    [InlineData("KRXE", "35", "RIGBY.V21.DBS", "RIGBY", 195)]
    [InlineData("KSHN", "5", "CARRO", "CARRO", 50)]
    [InlineData("KSHN", "23", "CARRO", "CARRO", 50)]
    [InlineData("KGNT", "13", "CARTY", "CARTY", 75)]
    [InlineData("KTVY", "17", "STACO", "STACO", 17)]
    [InlineData("KTVY", "35", "STACO", "STACO", 17)]
    public void ReversedNonZoaLeg_FliesInboundToItsFix(string airport, string runway, string route, string fix, double courseMagnetic)
    {
        AircraftState ac = Spawn(airport, $"I S P {runway} {route} C172");
        Assert.True(Cto(ac, $"CTO ODP{runway}", null).Success);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!, l => (l.Type == ProcedureLegType.CourseToFix) && (l.FixName == fix));
        Assert.Equal(courseMagnetic, leg.CourseMagnetic);
    }

    [Fact]
    public void SanJose30L_FliesTheHeadingThenTheCourseToOakland()
    {
        AircraftState ac = Spawn("KSJC", "I S P 30L OAK");

        CommandResult result = Cto(ac, "CTO ODP30L", null);

        Assert.True(result.Success, result.Message);
        InitialClimbPhase climb = Climb(ac);
        List<ProcedureLeg> legs = climb.DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        AssertLeg(legs[0], ProcedureLegType.HeadingToAltitude, 315, 2000, null);
        AssertLeg(legs[1], ProcedureLegType.CourseToFix, 312, null, null);
        Assert.Equal("OAK", legs[1].FixName);
        Assert.Equal(["OAK"], climb.DepartureRoute.Select(t => t.Name));
    }

    /// <summary>
    /// The route leaves SNS by no airway, so the hold's MEA/MCA is the SNS MVA (3,700) rounded up to 4,000, and the RPO is told.
    /// </summary>
    [Fact]
    public void Monterey10L_RouteSnsAlone_ClimbsInTheSnsHoldToTheRoundedMva()
    {
        (AircraftState ac, _) = AssertClearedWithTheClimbHold("KMRY", "I S P 10L SNS", "10L", "SNS", 4000);

        Assert.Equal(
            [$"{ac.Callsign}: no MEA/MCA known for the route from SNS; climbing to 4,000, the MVA 3,700 rounded up; CM to change the climb"],
            ac.PendingWarnings
        );
    }

    [Fact]
    public void Monterey10L_SnsV25Casra_ReachesTheMeaBeforeSns_CrossesSnsAtTheMea() =>
        AssertFliesTheClimbHold(new ClimbHoldCase("KMRY", "I S P 10L SNS.V25.CASRA", "10L", "SNS", 5500, "CASRA"), holds: false);

    [Fact]
    public void Fresno29L_FraV230Nivee_CrossingAt6000MeetsTheMea_FliesNoHold()
    {
        AircraftState ac = Spawn("KFAT", "I S P 29L FRA.V230.NIVEE");

        CommandResult result = Cto(ac, "CTO ODP29L", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Cleared for takeoff runway 29L, obstacle departure procedure", result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.DoesNotContain(legs, l => l.Type == ProcedureLegType.HoldToAltitude);
        AssertAtOrAbove(legs[^1], ProcedureLegType.CourseToFix, "FRA", 6000);
        FlyCrossingTheFix(ac, legs[^1].FixPosition!.Value, 6000, "NIVEE", expectHold: false);
    }

    /// <summary>
    /// A direct route leaves FRA by no airway, so the hold's MEA/MCA is the FRA MVA rounded up to the next 1,000 ft; the 6000
    /// crossing at FRA already meets it, so the hold is dropped and the RPO gets no notice.
    /// </summary>
    [Fact]
    public void Fresno29L_DirectRoute_RoundedMvaMetByTheCrossing_FliesNoHoldAndWarnsNothing()
    {
        AircraftState ac = Spawn("KFAT", "I S P 29L FRA.SNS");

        CommandResult result = Cto(ac, "CTO ODP29L", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.DoesNotContain(legs, l => l.Type == ProcedureLegType.HoldToAltitude);
        AssertAtOrAbove(legs[^1], ProcedureLegType.CourseToFix, "FRA", 6000);
        Assert.Empty(ac.PendingWarnings);
    }

    /// <summary>The CTO altitude stands in for the MEA/MCA no airway gives: the hold at FRA climbs to it, with no notice.</summary>
    [Theory]
    [InlineData("CTO ODP29L 080")]
    [InlineData("CTO ODP29L 8000")]
    public void Fresno29L_DirectRoute_AltitudeGiven_TheHoldClimbsToIt(string command)
    {
        AircraftState ac = Spawn("KFAT", "I S P 29L FRA.SNS");

        CommandResult result = Cto(ac, command, null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg hold = Assert.Single(Climb(ac).DepartureProcedureLegs!, l => l.Type == ProcedureLegType.HoldToAltitude);
        AssertAtOrAbove(hold, ProcedureLegType.HoldToAltitude, "FRA", 8000);
        Assert.Equal(8000, Climb(ac).AssignedAltitude);
        Assert.Empty(ac.PendingWarnings);
    }

    [Fact]
    public void Fresno29L_DirectRoute_AltitudeBelowTheCrossing_IsRefused()
    {
        AircraftState ac = Spawn("KFAT", "I S P 29L FRA.SNS");

        AssertRefused(
            ac,
            "CTO ODP29L 050",
            $"The runway 29L obstacle departure at {AirportOf(ac)} climbs to 6,000; climb and maintain 5,000 is below it",
            null
        );
    }

    [Fact]
    public void Fresno29L_AltitudeThenASecondAltitude_IsRefused()
    {
        AircraftState ac = Spawn("KFAT", "I S P 29L FRA.SNS");

        AssertRefused(
            ac,
            "CTO ODP29L 080 120",
            $"The runway 29L obstacle departure at {AirportOf(ac)} assigns no heading, so 080 is the altitude: 12,000 is one too many",
            null
        );
    }

    [Fact]
    public void SantaRosa14_HeadingThenAltitude_FliesTheHeadingAndAssignsTheAltitude()
    {
        AircraftState ac = Spawn("KSTS", "I S P 14 ENI");

        CommandResult result = Cto(ac, "CTO ODP14 120 050", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        AssertLeg(leg, ProcedureLegType.HeadingToAltitude, 120, 2500, null);
        Assert.Equal(5000, Climb(ac).AssignedAltitude);
    }

    [Fact]
    public void SantaRosa14_OneThreeDigitArgument_IsReadAsTheHeading()
    {
        AircraftState ac = Spawn("KSTS", "I S P 14 ENI");

        AssertRefused(
            ac,
            "CTO ODP14 050",
            $"Heading 050 is outside the runway 14 obstacle departure at {AirportOf(ac)}: it climbs on a heading between 110 and 315 clockwise",
            null
        );
    }

    /// <summary>
    /// PVF 23's HA at HNW is MEA/MCA; V338 toward SWR publishes MEA 11,200 and MCA 7,200, so the hold's exit altitude is the MCA
    /// 7,200. The spawn type reaches 7,200 before HNW, so it flies no lap.
    /// </summary>
    [Fact]
    public void Placerville23_HnwV338Swr_ReachesTheHnwMca7200_FliesNoLap() =>
        AssertFliesTheClimbHold(new ClimbHoldCase("KPVF", "I S P 23 HNW.V338.SWR", "23", "HNW", 7200, "SWR"), holds: false);

    /// <summary>
    /// Firebaugh 12 intercepts PXN R-061 to MENDO inbound (course 241) and hands over at MENDO; the spawn type reaches 3000
    /// before MENDO, so it flies no lap of the climb hold.
    /// </summary>
    [Fact]
    public void Firebaugh12_Prb_FliesInboundToMendoAndCrossesItAt3000() =>
        AssertFliesTheClimbHold(new ClimbHoldCase("F34", "I S P 12 PRB", "12", "MENDO", 3000, "PRB"), holds: false);

    /// <summary>
    /// Oakdale 10 intercepts LIN R-124 to WRAPS inbound (course 304) and hands over at WRAPS; the spawn type reaches 4000
    /// before WRAPS, so it flies no lap of the climb hold.
    /// </summary>
    [Fact]
    public void Oakdale10_WrapsV23Honez_FliesInboundToWrapsAndCrossesItAt4000() =>
        AssertFliesTheClimbHold(new ClimbHoldCase("O27", "I S P 10 WRAPS.V23.HONEZ", "10", "WRAPS", 4000, "HONEZ"), holds: false);

    [Fact]
    public void Oakdale10_WrapsV23Honez_EndsInTheWrapsHoldToTheMea() =>
        AssertClearedWithTheClimbHold("O27", "I S P 10 WRAPS.V23.HONEZ", "10", "WRAPS", 4000);

    [Fact]
    public void HalfMoonBay12_Osi_Reaches5100BeforeOsi_CrossesOsiAt5100() =>
        AssertFliesTheClimbHold(new ClimbHoldCase("KHAF", "I S P 12 OSI", "12", "OSI", 5100, null), holds: false);

    [Fact]
    public void SilverSprings6_JetOnHznV32Hotic_ReachesHznAboveTheMea_FliesNoHold()
    {
        AircraftState ac = Spawn("KSPZ", "I L J 6 HZN.V32.HOTIC");

        CommandResult result = Cto(ac, "CTO ODP6", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Cleared for takeoff runway 6, obstacle departure procedure", result.Message);
        ProcedureLeg hold = Assert.Single(Climb(ac).DepartureProcedureLegs!, l => l.Type == ProcedureLegType.HoldToAltitude);
        AssertAtOrAbove(hold, ProcedureLegType.HoldToAltitude, "HZN", 8000);
        Assert.Equal(8000, hold.TargetAltitudeFt);
        FlyCrossingTheFix(ac, hold.FixPosition!.Value, 8000, "HOTIC", expectHold: false);
    }

    [Fact]
    public void Chico13L_ViaV23_FliesHeading230ToInterceptV23TowardGongs()
    {
        AircraftState ac = Spawn("KCIC", "I S P 13L GRIDD.V23.RBL");

        CommandResult result = Cto(ac, "CTO ODP13L", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Cleared for takeoff runway 13L, obstacle departure procedure", result.Message);
        List<ProcedureLeg> legs = [.. Climb(ac).DepartureProcedureLegs!];
        Assert.Equal(2, legs.Count);
        AssertLeg(legs[0], ProcedureLegType.HeadingToIntercept, 230, null, TurnDirection.Right);
        ProcedureLeg airway = legs[1];
        Assert.Equal(ProcedureLegType.CourseToAltitude, airway.Type);
        (double Lat, double Lon) gongs = NavigationDatabase.Instance.GetFixPosition("GONGS")!.Value;
        (double Lat, double Lon) jingo = NavigationDatabase.Instance.GetFixPosition("JINGO")!.Value;
        Assert.Equal(new LatLon(gongs.Lat, gongs.Lon), airway.FixPosition);
        Assert.Null(airway.TargetAltitudeFt);
        Assert.Null(airway.Turn);
        Assert.True(airway.JoinsRouteAhead);
        TrueHeading course = new MagneticHeading(airway.CourseMagnetic!.Value).ToTrue(airway.RadialDeclinationDeg!.Value);
        Assert.True(GeoMath.AbsBearingDifference(course.Degrees, 338.2) <= 0.5, $"course {course.Degrees:F1} true, expected 338.2");
        double xt = GeoMath.SignedCrossTrackDistanceNm(new LatLon(jingo.Lat, jingo.Lon), airway.FixPosition!.Value, course);
        Assert.True(Math.Abs(xt) <= 0.05, $"JINGO is {xt:F3} NM off the line");
    }

    [Fact]
    public void Stockton_NoOdpFile_IsRefused()
    {
        AircraftState ac = Spawn("KSCK", "I S P 29R ECA");

        AssertRefused(ac, "CTO ODP29R", $"No obstacle departure procedure is coded for {AirportOf(ac)}", null);
    }

    [Fact]
    public void Merced_Vcoa31_NonePublished_IsRefused()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");

        AssertRefused(ac, "CTO VCOA31", $"No VCOA is published for runway 31 at {AirportOf(ac)}", null);
    }

    [Fact]
    public void Merced_Vcoa13_Published_Flies()
    {
        AircraftState ac = Spawn("KMER", "I S P 13 FRA");

        CommandResult result = Cto(ac, "CTO VCOA13", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal(ProcedureLegType.ClimbOverAirport, Climb(ac).DepartureProcedureLegs![0].Type);
    }

    [Fact]
    public void MoffettField32L_FiledBelowTheOdpClimb_IsRefused_AndTheOfferAgrees()
    {
        AircraftState ac = Spawn("KNUQ", "I S P 32L OSI");
        ac.FlightPlan.Altitude = PlannedAltitude.Ifr(4_000);
        string expected = $"The runway 32L obstacle departure at {AirportOf(ac)} climbs to 4,700; the filed altitude 4,000 is below it";

        Assert.Equal(expected, OdpAvailability.Odp(OdpRequest.From(ac), "32L").Refusal);
        AssertRefused(ac, "CTO ODP32L", expected, null);
    }

    [Theory]
    [InlineData(4_700, null)]
    [InlineData(null, null)]
    [InlineData(4_000, 5_000)]
    public void MoffettField32L_FiledAtOrAboveTheOdpClimb_NoneFiled_OrAnAltitudeAssigned_Flies(int? filed, int? assigned)
    {
        AircraftState ac = Spawn("KNUQ", "I S P 32L OSI");
        ac.FlightPlan.Altitude = (filed is { } feet) ? PlannedAltitude.Ifr(feet) : PlannedAltitude.None;

        CommandResult result = Cto(ac, "CTO ODP32L", assigned);

        Assert.True(result.Success, result.Message);
        Assert.NotEmpty(Climb(ac).DepartureProcedureLegs ?? []);
    }

    [Fact]
    public void MoffettField32L_AssignedAltitudeBelowTheOdpClimb_IsRefused()
    {
        AircraftState ac = Spawn("KNUQ", "I S P 32L OSI");

        AssertRefused(
            ac,
            "CTO ODP32L",
            $"The runway 32L obstacle departure at {AirportOf(ac)} climbs to 4,700; climb and maintain 3,000 is below it",
            altitude: 3000
        );
    }

    /// <summary>The runway 31 clause assigns no heading, so the three digits after it are the altitude, as CTO's trailing altitude.</summary>
    [Fact]
    public void Merced31_ThreeDigitArgument_IsTheAltitude()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");

        CommandResult result = Cto(ac, "CTO ODP31 080", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Cleared for takeoff runway 31, obstacle departure procedure, climb and maintain 8,000", result.Message);
        Assert.Equal(8000, Climb(ac).AssignedAltitude);
    }

    /// <summary>
    /// No committed ZOA path has two MEA/MCA legs, so the choice is proven on KFAT 29L's legs with KMRY 10L's SNS hold after
    /// them: the FRA hold the 6,000 crossing meets is left out, and the notice names the SNS hold, the first fallback flown.
    /// </summary>
    [Fact]
    public void FlownMvaClimb_SkipsAHoldMetEarlier_AndNamesTheNextFallbackFlown()
    {
        OdpProcedure fresno = NavigationDatabase.Instance.Odps.For("FAT")!.ClausesFor("29L")[0];
        OdpLegEntry snsHold = NavigationDatabase.Instance.Odps.For("MRY")!.ClausesFor("10L")[0].Legs.Single(l => l.Type == "HA");
        var path = new OdpPath([.. fresno.Legs, snsHold], true, null, [2500, null, 6000, 5000, 4000])
        {
            MvaClimbs = [new OdpMvaClimb(3, "FRA", 4800, 5000), new OdpMvaClimb(4, "SNS", 3700, 4000)],
        };

        Assert.Equal(new OdpMvaClimb(4, "SNS", 3700, 4000), OdpRouteResolver.FlownMvaClimb(path));
    }

    /// <summary>The pilot reads back the clearance as bound: the three digits are the altitude, never a heading.</summary>
    [Fact]
    public void Merced31_ThreeDigitArgument_ReadsBackTheAltitude() => AssertReadsBackTheAltitude(CommandDispatcher.Dispatch);

    /// <summary>
    /// As <see cref="Merced31_ThreeDigitArgument_ReadsBackTheAltitude"/>, the compound dispatched whole: its first block applies
    /// from the queue, and the transmission's result carries the bound clearance to the readback.
    /// </summary>
    [Fact]
    public void Merced31_ThreeDigitArgument_DispatchedAsACompound_ReadsBackTheAltitude() =>
        AssertReadsBackTheAltitude((command, ac, ctx) => CommandDispatcher.DispatchCompound(new([new ParsedBlock(null, [command])]), ac, ctx));

    /// <summary><c>CTO ODP31 080</c> at KMER, dispatched by <paramref name="dispatch"/>, reads back climb and maintain 8000 and no heading.</summary>
    private void AssertReadsBackTheAltitude(Func<ParsedCommand, AircraftState, DispatchContext, CommandResult> dispatch)
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");
        CompoundCommand compound = CommandParser.ParseCompound("CTO ODP31 080").Value!;

        CommandResult result = dispatch(compound.Blocks[0].Commands[0], ac, TestDispatch.Context(Random.Shared));
        PilotSpeechText? readback = PilotResponder.BuildReadbackAsApplied(compound, result, ac, PilotSpeechContext.Canonical, ActiveRunways.Empty);

        Assert.True(result.Success, result.Message);
        Assert.NotNull(readback);
        _output.WriteLine(readback.Terminal);
        Assert.Contains("climb and maintain 8000", readback.Terminal, StringComparison.Ordinal);
        Assert.DoesNotContain("heading", readback.Terminal, StringComparison.Ordinal);
    }

    [Fact]
    public void Merced_Vcoa13_VfrAircraft_IsRefused()
    {
        AircraftState ac = Spawn("KMER", "I S P 13 FRA");
        ac.FlightPlan.FlightRules = "VFR";

        AssertRefused(ac, "CTO VCOA13", "CTO VCOA is an IFR departure procedure; the aircraft is VFR", null);
    }

    [Fact]
    public void Merced31_SvfrAircraft_IsRefusedAsVfr()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");
        ac.FlightPlan.FlightRules = "SVFR";

        AssertRefused(ac, "CTO ODP31", "CTO ODP is an IFR departure procedure; the aircraft is VFR", null);
    }

    /// <summary>The route ends at OSI, so the MEA at OSI is the OSI MVA (3,700) rounded up to 4,000, and the RPO is told.</summary>
    [Fact]
    public void MoffettField14L_ClimbToTheMeaAtOsi_ClimbsToTheRoundedMva() => AssertClimbsToTheRoundedMvaAtOsi("I S P 14L OSI");

    /// <summary>
    /// <c>CTO ODP14L</c> on a route that leaves OSI by no airway is cleared, and its one leg climbs direct to OSI at the OSI MVA
    /// (3,700) rounded up to 4,000, with the RPO's notice once.
    /// </summary>
    private void AssertClimbsToTheRoundedMvaAtOsi(string spawn)
    {
        AircraftState ac = Spawn("KNUQ", spawn);

        CommandResult result = Cto(ac, "CTO ODP14L", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        AssertAtOrAbove(leg, ProcedureLegType.DirectToFix, "OSI", 4000);
        Assert.Equal(
            [$"{ac.Callsign}: no MEA/MCA known for the route from OSI; climbing to 4,000, the MVA 3,700 rounded up; CM to change the climb"],
            ac.PendingWarnings
        );
    }

    [Fact]
    public void Merced31_VfrAircraft_IsRefused()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");
        ac.FlightPlan.FlightRules = "VFR";

        AssertRefused(ac, "CTO ODP31", "CTO ODP is an IFR departure procedure; the aircraft is VFR", null);
    }

    [Fact]
    public void Merced31_RouteAmendedAfterCtoOdp_KeepsTheOdpLegs()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");
        Assert.True(Cto(ac, "CTO ODP31", null).Success);

        ac.FlightPlan.Route = "LIN";
        DepartureClearanceHandler.RefreshStoredDepartureClearance(ac);
        DepartureClearanceHandler.RefreshPendingInitialClimbPhases(ac);

        InitialClimbPhase climb = Climb(ac);
        Assert.IsType<OdpDeparture>(climb.Departure);
        AssertLeg(Assert.Single(climb.DepartureProcedureLegs!), ProcedureLegType.HeadingToAltitude, 306, 1100, null);
        Assert.Equal(["LIN"], climb.DepartureRoute.Select(t => t.Name));
    }

    [Fact]
    public void Merced31_FiledBelowAssignedAbove_RouteAmendedWhileTheClimbIsPending_TakesTheNewRoute()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");
        ac.FlightPlan.Altitude = PlannedAltitude.Ifr(1_000);
        Assert.True(Cto(ac, "CTO ODP31", 3_000).Success);

        ac.FlightPlan.Route = "LIN";
        DepartureClearanceHandler.RefreshStoredDepartureClearance(ac);
        DepartureClearanceHandler.RefreshPendingInitialClimbPhases(ac);

        InitialClimbPhase climb = Climb(ac);
        AssertLeg(Assert.Single(climb.DepartureProcedureLegs!), ProcedureLegType.HeadingToAltitude, 306, 1100, null);
        Assert.Equal(["LIN"], climb.DepartureRoute.Select(t => t.Name));
    }

    [Fact]
    public void SanJose30L_NoFiledRoute_HeadsForTheDestinationAfterOakland()
    {
        AircraftState ac = Spawn("KSJC", "I S P 30L OAK");
        ac.FlightPlan.Route = "";
        ac.FlightPlan.Destination = "KSAC";
        ac.ClearedDestination = "KSAC";

        CommandResult result = Cto(ac, "CTO ODP30L", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal(["OAK", "KSAC"], Climb(ac).DepartureRoute.Select(t => t.Name));
    }

    [Fact]
    public void Merced31_AmendmentLeavesTheOdpUnresolved_KeepsTheEarlierRouteAndWarnsOnce()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");
        Assert.True(Cto(ac, "CTO ODP31", null).Success);
        var capture = WarningLogCapture.Install();

        ac.FlightPlan.FlightRules = "VFR";
        ac.FlightPlan.Route = "LIN";
        DepartureClearanceHandler.RefreshStoredDepartureClearance(ac);
        DepartureClearanceHandler.RefreshPendingInitialClimbPhases(ac);

        InitialClimbPhase climb = Climb(ac);
        AssertLeg(Assert.Single(climb.DepartureProcedureLegs!), ProcedureLegType.HeadingToAltitude, 306, 1100, null);
        Assert.Equal(["FRA"], climb.DepartureRoute.Select(t => t.Name));
        string warning = Assert.Single(capture.Warnings, w => w.Contains("obstacle departure", StringComparison.Ordinal));
        Assert.Equal(
            $"{ac.Callsign}: the amended route leaves the runway 31 obstacle departure unresolved "
                + "(CTO ODP is an IFR departure procedure; the aircraft is VFR); the departure keeps its earlier route",
            warning
        );
    }

    [Fact]
    public void Oakland28R_HeadingCtoThenRvSidAmendment_KeepsNoRouteAndNoSidHeading()
    {
        AircraftState ac = Spawn("KOAK", "I S P 28R SAC");
        var cto = new ClearedForTakeoffCommand(new FlyHeadingDeparture(new MagneticHeading(270), null));
        CommandResult result = CommandDispatcher.Dispatch(cto, ac, TestDispatch.Context(Random.Shared));
        Assert.True(result.Success, result.Message);

        ac.FlightPlan.Route = "NIMI6 OAK SAU";
        DepartureClearanceHandler.RefreshPendingInitialClimbPhases(ac);

        InitialClimbPhase climb = Climb(ac);
        Assert.IsType<FlyHeadingDeparture>(climb.Departure);
        Assert.Empty(climb.DepartureRoute);
        Assert.Null(climb.SidDepartureHeadingMagnetic);
    }

    [Fact]
    public void SantaRosa14_HeadingInsideTheRange_FliesItToTheRangeAltitudeThenOnCourse()
    {
        AircraftState ac = Spawn("KSTS", "I S P 14 ENI");

        CommandResult result = Cto(ac, "CTO ODP14 200", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        AssertLeg(leg, ProcedureLegType.HeadingToAltitude, 200, 2500, null);
        Assert.True(leg.JoinsRouteAhead);
    }

    [Fact]
    public void SantaRosa14_HeadingOutsideTheRange_IsRefused()
    {
        AircraftState ac = Spawn("KSTS", "I S P 14 ENI");

        AssertRefused(
            ac,
            "CTO ODP14 090",
            $"Heading 090 is outside the runway 14 obstacle departure at {AirportOf(ac)}: it climbs on a heading between 110 and 315 clockwise",
            null
        );
    }

    [Fact]
    public void SantaRosa14_NoHeading_IsRefusedAskingForOne()
    {
        AircraftState ac = Spawn("KSTS", "I S P 14 ENI");

        AssertRefused(
            ac,
            "CTO ODP14",
            $"CTO ODP14 needs an initial heading: the runway 14 obstacle departure at {AirportOf(ac)} climbs on a heading between 110 and 315 "
                + "clockwise. Give it as CTO ODP14 HHH",
            null
        );
    }

    [Fact]
    public void SantaRosa2_HeadingInsideTheRange_FliesALeftTurnToTheRangeAltitude()
    {
        AircraftState ac = Spawn("KSTS", "I S P 2 ENI");

        CommandResult result = Cto(ac, "CTO ODP2 200", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        AssertLeg(leg, ProcedureLegType.HeadingToAltitude, 200, 2100, TurnDirection.Left);
        Assert.True(leg.JoinsRouteAhead);
    }

    [Fact]
    public void Beale15_HeadingInsideARangeWithNoAltitude_HoldsTheHeading()
    {
        AircraftState ac = Spawn("KBAB", "I S P 15 MYV");

        CommandResult result = Cto(ac, "CTO ODP15 120", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        AssertLeg(leg, ProcedureLegType.HeadingToManual, 120, null, null);
        Assert.False(leg.JoinsRouteAhead);
    }

    [Fact]
    public void Modesto28L_NoHeading_IsRefusedNamingTheRangeAcrossNorth()
    {
        AircraftState ac = Spawn("KMOD", "I S P 28L ECA");

        CommandResult result = Cto(ac, "CTO ODP28L", null);

        Assert.False(result.Success);
        Assert.StartsWith("CTO ODP28L needs an initial heading: ", result.Message, StringComparison.Ordinal);
        Assert.Contains("between 256 and 109 clockwise", result.Message, StringComparison.Ordinal);
    }

    private static void AssertYubba1Legs(List<ProcedureLeg>? legs)
    {
        Assert.NotNull(legs);
        Assert.Collection(
            legs,
            va =>
            {
                Assert.Equal(ProcedureLegType.HeadingToAltitude, va.Type);
                Assert.Equal(68, va.CourseMagnetic!.Value, 0);
                Assert.Equal(2400, va.TargetAltitudeFt);
            },
            vi =>
            {
                Assert.Equal(ProcedureLegType.HeadingToIntercept, vi.Type);
                Assert.Equal(310, vi.CourseMagnetic!.Value, 1);
                Assert.Equal(TurnDirection.Left, vi.Turn);
            },
            cfMyv =>
            {
                Assert.Equal(ProcedureLegType.CourseToFix, cfMyv.Type);
                Assert.Equal("MYV", cfMyv.FixName);
                Assert.Equal(263, cfMyv.CourseMagnetic!.Value, 1);
            },
            cfYubba =>
            {
                Assert.Equal(ProcedureLegType.CourseToFix, cfYubba.Type);
                Assert.Equal("YUBBA", cfYubba.FixName);
                Assert.Equal(263.4, cfYubba.CourseMagnetic!.Value, 1);
            }
        );
    }

    [Fact]
    public void Auburn7_ReferralOdp_FliesTheYubba1Departure()
    {
        AircraftState ac = Spawn("KAUN", "I S P 7 MYV");

        CommandResult result = Cto(ac, "CTO ODP7", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Cleared for takeoff runway 7, obstacle departure procedure, flying the YUBBA1 departure", result.Message);
        InitialClimbPhase climb = Climb(ac);
        AssertYubba1Legs(climb.DepartureProcedureLegs);
        Assert.Equal("YUBBA1", climb.DepartureSidId);
    }

    [Fact]
    public void Truckee29_ReferralOdp_FliesTheTruck5Departure()
    {
        AircraftState ac = Spawn("KTRK", "I S P 29 FMG");

        CommandResult result = Cto(ac, "CTO ODP29", null);

        Assert.True(result.Success, result.Message);
        InitialClimbPhase climb = Climb(ac);
        Assert.NotEmpty(climb.DepartureProcedureLegs!);
        Assert.Equal("TRUCK5", climb.DepartureSidId);
    }

    [Fact]
    public void Auburn7_PlainCto_FiledYubba1_FliesItAsAFiledSid()
    {
        AircraftState ac = Spawn("KAUN", "I S P 7 YUBBA1.MYV");

        CommandResult result = Cto(ac, "CTO", null);

        Assert.True(result.Success, result.Message);
        InitialClimbPhase climb = Climb(ac);
        Assert.Equal("YUBBA1", climb.DepartureSidId);
        AssertYubba1Legs(climb.DepartureProcedureLegs);
        Assert.DoesNotContain("YUBBA1", climb.DepartureRoute.Select(t => t.Name));
    }

    [Fact]
    public void Truckee29_PlainCto_FiledTruck5_FliesItAsAFiledSid()
    {
        AircraftState ac = Spawn("KTRK", "I S P 29 TRUCK5.FMG");

        CommandResult result = Cto(ac, "CTO", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("TRUCK5", Climb(ac).DepartureSidId);
    }

    [Fact]
    public void Auburn7_ReferralOdp_FiledYubba1_FliesTheFiledDeparture()
    {
        AircraftState ac = Spawn("KAUN", "I S P 7 YUBBA1.MYV");

        CommandResult result = Cto(ac, "CTO ODP7", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Cleared for takeoff runway 7, obstacle departure procedure, flying the YUBBA1 departure", result.Message);
        InitialClimbPhase climb = Climb(ac);
        AssertYubba1Legs(climb.DepartureProcedureLegs);
        Assert.Equal("YUBBA1", climb.DepartureSidId);
        Assert.DoesNotContain("YUBBA1", climb.DepartureRoute.Select(t => t.Name));
    }

    [Fact]
    public void ReidHillview31L_FiledTheOtherRunwaysChartedOdp_IsRefusedNamingIt()
    {
        AircraftState ac = Spawn("KRHV", "I S P 31L HENCE1.SJC");

        AssertRefused(ac, "CTO ODP31L", $"HENCE1 is filed; the runway 31L obstacle departure at {AirportOf(ac)} is the DECOT1 departure", null);
    }

    [Fact]
    public void HalfMoonBay12_FiledAChartedOdpOnATextualRunway_IsRefusedNamingIt()
    {
        AircraftState ac = Spawn("KHAF", "I S P 12 SEEMS1.OSI");

        AssertRefused(ac, "CTO ODP12", $"SEEMS1 is filed; the runway 12 obstacle departure at {AirportOf(ac)} is not the SEEMS1 departure", null);
    }

    [Fact]
    public void Petaluma29_ReferralTheNavigationDataDoesNotCarry_IsRefused()
    {
        AircraftState ac = Spawn("O69", "I S P 29 STS");

        AssertRefused(
            ac,
            "CTO ODP29",
            $"The runway 29 obstacle departure at {AirportOf(ac)} is the SCAGGS ISLAND departure, which the navigation data does not carry",
            null
        );
    }

    [Fact]
    public void Reno8_ReferralWithNoTransitionForTheRunway_IsRefused()
    {
        AircraftState ac = Spawn("KRNO", "I S P 8 FMG");

        AssertRefused(ac, "CTO ODP8", "The SPRKS1 departure has no transition for runway 8", null);
    }

    [Fact]
    public void Auburn7_ReferralOdpWithAnAltitude_NamesTheDepartureBeforeTheClimb()
    {
        AircraftState ac = Spawn("KAUN", "I S P 7 MYV");

        CommandResult result = Cto(ac, "CTO ODP7", 5000);

        Assert.True(result.Success, result.Message);
        Assert.Equal(
            "Cleared for takeoff runway 7, obstacle departure procedure, flying the YUBBA1 departure, climb and maintain 5,000",
            result.Message
        );
    }

    [Fact]
    public void SantaRosa14_HeadingInsideTheRange_AssignedAltitudeBelowTheRangeAltitude_IsRefused()
    {
        AircraftState ac = Spawn("KSTS", "I S P 14 ENI");

        AssertRefused(
            ac,
            "CTO ODP14 200",
            $"The runway 14 obstacle departure at {AirportOf(ac)} climbs to 2,500; climb and maintain 2,000 is below it",
            altitude: 2000
        );
    }

    [Fact]
    public void Modesto28L_HeadingAcrossNorth_FliesIt()
    {
        AircraftState ac = Spawn("KMOD", "I S P 28L ECA");

        CommandResult result = Cto(ac, "CTO ODP28L 010", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        AssertLeg(leg, ProcedureLegType.HeadingToManual, 10, null, null);
        Assert.False(leg.JoinsRouteAhead);

        AircraftState north = Spawn("KMOD", "I S P 28L ECA");
        CommandResult northResult = Cto(north, "CTO ODP28L 360", null);
        Assert.True(northResult.Success, northResult.Message);
        Assert.Equal(ProcedureLegType.HeadingToManual, Assert.Single(Climb(north).DepartureProcedureLegs!).Type);
    }

    /// <summary>
    /// Heading 200 is outside MOD 28L's range (256 clockwise to 109), where the clause publishes 230 ft/NM to 5,000 for all other
    /// courses; the spawned type's still-air climb meets that line, so it flies the heading.
    /// </summary>
    [Fact]
    public void Modesto28L_HeadingOutsideTheRangeAcrossNorth_MeetsTheGradientAndFliesIt()
    {
        AircraftState ac = Spawn("KMOD", "I S P 28L ECA");

        CommandResult result = Cto(ac, "CTO ODP28L 200", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        AssertLeg(leg, ProcedureLegType.HeadingToManual, 200, null, null);
    }

    [Theory]
    [InlineData("")]
    public void Auburn7_ReferralOdp_NoDepartureAirportInTheFlightPlan_IsRefused(string departure)
    {
        AircraftState ac = Spawn("KAUN", "I S P 7 MYV");
        ac.FlightPlan.Departure = departure;

        AssertRefused(ac, "CTO ODP7", "The YUBBA1 departure needs a departure airport in the flight plan", null);
    }

    [Fact]
    public void Truckee29_ReferralOdp_FiledOrdinarySid_DropsItAndFliesTheReferral()
    {
        AircraftState ac = Spawn("KTRK", "I S P 29 MOWGL2.FMG");
        AircraftState plain = Spawn("KTRK", "I S P 29 FMG");

        CommandResult result = Cto(ac, "CTO ODP29", null);
        Assert.True(Cto(plain, "CTO ODP29", null).Success);

        Assert.True(result.Success, result.Message);
        InitialClimbPhase climb = Climb(ac);
        Assert.Equal("TRUCK5", climb.DepartureSidId);
        Assert.DoesNotContain("MOWGL2", climb.DepartureRoute.Select(t => t.Name));
        Assert.Equal(Climb(plain).DepartureRoute.Select(t => t.Name), climb.DepartureRoute.Select(t => t.Name));
    }

    [Fact]
    public void IsSameProcedure_MatchesAnyVersionOfTheReferredSid()
    {
        var hence = new Yaat.Sim.Data.Odps.OdpReferralEntry { Name = "HENCE", SidId = "HENCE1" };
        var unresolved = new Yaat.Sim.Data.Odps.OdpReferralEntry { Name = "SCAGGS ISLAND", SidId = null };

        Assert.True(OdpRouteResolver.IsSameProcedure("HENCE1", hence));
        Assert.True(OdpRouteResolver.IsSameProcedure("HENCE2", hence));
        Assert.False(OdpRouteResolver.IsSameProcedure("DECOT1", hence));
        Assert.True(OdpRouteResolver.IsSameProcedure("SCAGGSISLAND1", unresolved));
        Assert.False(OdpRouteResolver.IsSameProcedure("HENCE1", null));
    }

    private static void AssertAtOrAbove(ProcedureLeg leg, ProcedureLegType type, string fix, int feet)
    {
        Assert.Equal(type, leg.Type);
        Assert.Equal(fix, leg.FixName);
        Assert.Equal(new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, feet), leg.AltitudeRestriction);
    }

    /// <summary>
    /// <c>CTO ODP{runway}</c> is cleared with the plain readback and its legs end in a climb hold at <paramref name="fix"/> left at
    /// <paramref name="exit"/>; flown, the aircraft crosses the fix at or above the exit before the procedure hands over to the
    /// route (<see cref="FlyCrossingTheFix"/>), flying a lap of the climb hold exactly when <paramref name="holds"/>.
    /// </summary>
    private void AssertFliesTheClimbHold(ClimbHoldCase c, bool holds)
    {
        (AircraftState ac, ProcedureLeg hold) = AssertClearedWithTheClimbHold(c.Airport, c.Spawn, c.Runway, c.Fix, c.Exit);
        FlyCrossingTheFix(ac, hold.FixPosition!.Value, c.Exit, c.RouteFix, holds);
    }

    /// <summary>
    /// One flown climb-hold case: the airport, the spawn, the runway, the hold fix, its exit altitude, a fix of the route after it.
    /// </summary>
    private sealed record ClimbHoldCase(string Airport, string Spawn, string Runway, string Fix, int Exit, string? RouteFix);

    /// <summary>
    /// <c>CTO ODP{runway}</c> is cleared with the plain readback, and its one climb hold is at <paramref name="fix"/>, left at
    /// <paramref name="exit"/>.
    /// </summary>
    private (AircraftState Aircraft, ProcedureLeg Hold) AssertClearedWithTheClimbHold(
        string airport,
        string spawn,
        string runway,
        string fix,
        int exit
    )
    {
        AircraftState ac = Spawn(airport, spawn);

        CommandResult result = Cto(ac, $"CTO ODP{runway}", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal($"Cleared for takeoff runway {runway}, obstacle departure procedure", result.Message);
        ProcedureLeg hold = Assert.Single(Climb(ac).DepartureProcedureLegs!, l => l.Type == ProcedureLegType.HoldToAltitude);
        AssertAtOrAbove(hold, ProcedureLegType.HoldToAltitude, fix, exit);
        Assert.Equal(exit, hold.TargetAltitudeFt);
        return (ac, hold);
    }

    /// <summary>
    /// Flies the aircraft until its procedure hands over (an hour at most, else "never handed over"): its last altitude within
    /// 1 NM of <paramref name="fix"/> up to the hand-over is at or above <paramref name="exit"/>; it flew the climb hold
    /// (<see cref="DepartureProcedurePhase.InClimbHold"/>) exactly when <paramref name="expectHold"/> (an aircraft that reaches
    /// the exit before the fix flies none); and the route it flies on names <paramref name="routeFix"/> when one is given.
    /// </summary>
    private void FlyCrossingTheFix(AircraftState ac, LatLon fix, int exit, string? routeFix, bool expectHold)
    {
        double? atFix = null;
        bool sawHold = false;
        FlyUntilTheProcedureHandsOver(
            ac,
            _ => { },
            a =>
            {
                atFix = (GeoMath.DistanceNm(a.Position, fix) < 1.0) ? a.Altitude : atFix;
                sawHold |= a.Phases!.CurrentPhase is DepartureProcedurePhase { InClimbHold: true };
            },
            3600
        );

        _output.WriteLine($"last altitude within 1 NM of the fix: {atFix:F0}; climb hold flown: {sawHold}");
        Assert.True(atFix is not null, "the aircraft never came within 1 NM of the fix");
        Assert.True(atFix >= exit, $"crossed the fix at {atFix:F0}, below {exit}");
        Assert.Equal(expectHold, sawHold);
        if (routeFix is not null)
        {
            Assert.Contains(routeFix, ac.Targets.NavigationRoute.Select(t => t.Name));
        }
    }

    [Theory]
    [InlineData("I S P 14L OSI.V25.SAPID", 5100)]
    [InlineData("I S P 14L OSI.V25.SFO", 4700)]
    public void MoffettField14L_OsiOnV25_ClimbsToTheMeaTowardTheNextFix(string spawn, int mea)
    {
        AircraftState ac = Spawn("KNUQ", spawn);

        CommandResult result = Cto(ac, "CTO ODP14L", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        AssertAtOrAbove(leg, ProcedureLegType.DirectToFix, "OSI", mea);
        Assert.Equal(TurnDirection.Right, leg.Turn);
        Assert.True(leg.JoinsRouteAhead);
    }

    [Fact]
    public void MoffettField14L_OsiThenNoAirway_ClimbsToTheRoundedMva() => AssertClimbsToTheRoundedMvaAtOsi("I S P 14L OSI.SNS");

    [Theory]
    [InlineData("I S P 26 NIKOL.V244.LIN", 13100)]
    [InlineData("I S P 26 NIKOL.V381.BIH", 13000)]
    [InlineData("I S P 26 NIKOL.T298.ORANG", 12200)]
    [InlineData("I S P 26 NIKOL.T259.BNAKI", 12200)]
    [InlineData("I S P 26 NIKOL.V244.OAL", 11000)]
    public void Bishop26_CrossesNikolAtTheAltitudeOfTheRouteAfterIt(string spawn, int feet)
    {
        AircraftState ac = Spawn("KBIH", spawn);

        CommandResult result = Cto(ac, "CTO ODP26", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        AssertAtOrAbove(legs[1], ProcedureLegType.CourseToFix, "NIKOL", feet);
    }

    [Fact]
    public void CrescentCity_RouteOutsideTheOnCourseSector_ReachesCecAtOrAbove4300() =>
        AssertFliesTheClimbHold(new ClimbHoldCase("KCEC", "I S P 12 CEC.ELENN", "12", "CEC", 4300, "ELENN"), holds: true);

    [Fact]
    public void Placerville23_RouteInsideTheOnCourseSector_FliesToHnwThenOnCourse()
    {
        AircraftState ac = Spawn("KPVF", "I S P 23 SAC");

        CommandResult result = Cto(ac, "CTO ODP23", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        AssertLeg(legs[0], ProcedureLegType.CourseToAltitude, 226, 5000, null);
        Assert.Equal(ProcedureLegType.CourseToFix, legs[1].Type);
        Assert.Equal("HNW", legs[1].FixName);
        Assert.True(legs[1].JoinsRouteAhead);
    }

    /// <summary>The route does not name HNW, so the hold's MEA/MCA is the HNW MVA (5,000), and the RPO is told.</summary>
    [Fact]
    public void Placerville23_RouteOutsideTheOnCourseSector_ClimbsInTheHnwHoldToTheRoundedMva()
    {
        (AircraftState ac, _) = AssertClearedWithTheClimbHold("KPVF", "I S P 23 SWR", "23", "HNW", 5000);

        Assert.Equal(
            [$"{ac.Callsign}: no MEA/MCA known for the route from HNW; climbing to 5,000, the MVA 5,000 rounded up; CM to change the climb"],
            ac.PendingWarnings
        );
    }

    [Fact]
    public void Firebaugh12_RouteInsideTheOnCourseSector_FliesToMendoThenOnCourse()
    {
        AircraftState ac = Spawn("F34", "I S P 12 SNS");

        CommandResult result = Cto(ac, "CTO ODP12", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        Assert.Equal(ProcedureLegType.CourseToFix, legs[1].Type);
        Assert.Equal("MENDO", legs[1].FixName);
        Assert.True(legs[1].JoinsRouteAhead);
    }

    [Fact]
    public void Firebaugh12_RouteOutsideTheOnCourseSector_EndsInTheMendoHoldTo3000() =>
        AssertClearedWithTheClimbHold("F34", "I S P 12 PRB", "12", "MENDO", 3000);

    [Fact]
    public void Placerville23_RouteFixOnTheSectorsFirstRadial_FliesTheOnCourseBranch()
    {
        AircraftState ac = Spawn("KPVF", "I S P 23 HNW.MUREQ");

        CommandResult result = Cto(ac, "CTO ODP23", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        AssertLeg(legs[0], ProcedureLegType.CourseToAltitude, 226, 5000, null);
        Assert.Equal(ProcedureLegType.CourseToFix, legs[1].Type);
        Assert.Equal("HNW", legs[1].FixName);
        Assert.True(legs[1].JoinsRouteAhead);
    }

    [Fact]
    public void Firebaugh12_NoRouteFixAhead_FliesThePublishedRightTurnOntoHeading134_CrossesMendoAtOrAbove3000_NoClimbHold()
    {
        AircraftState first = Spawn("F34", "I S P 12 PRB");
        first.FlightPlan.Route = "";
        Assert.True(Cto(first, "CTO ODP12", null).Success);
        Assert.Equal(TurnDirection.Right, Climb(first).DepartureProcedureLegs![0].Turn);
        List<TrueHeading> headings = [];
        TrueHeading goal = default;
        FlyWhile(
            first,
            a =>
            {
                if (ProcedureOf(a) is not { ActiveLegIndex: 0 })
                {
                    return headings.Count == 0;
                }

                goal = new MagneticHeading(134).ToTrue(a.Declination);
                headings.Add(a.TrueHeading);
                return a.TrueHeading.AbsAngleTo(goal) >= 0.5;
            },
            600
        );
        Assert.True(headings.Count >= 2, $"only {headings.Count} heading(s) seen on leg 0");
        Assert.True(headings[0].SignedAngleTo(goal) > 0, $"leg 0 starts {headings[0].SignedAngleTo(goal):F2} deg off 134 M; a right turn needs > 0");
        for (int i = 1; i < headings.Count; i++)
        {
            double turned = headings[i - 1].SignedAngleTo(headings[i]);
            Assert.True(turned >= 0, $"turned left {turned:F2} deg at tick {i} on leg 0");
        }

        Assert.True(headings[^1].AbsAngleTo(goal) < 0.5, $"leg 0 ended {headings[^1].AbsAngleTo(goal):F2} deg off 134 M");

        AircraftState ac = Spawn("F34", "I S P 12 PRB");
        ac.FlightPlan.Route = "";

        CommandResult result = Cto(ac, "CTO ODP12", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Cleared for takeoff runway 12, obstacle departure procedure", result.Message);
        ProcedureLeg hold = Assert.Single(Climb(ac).DepartureProcedureLegs!, l => l.Type == ProcedureLegType.HoldToAltitude);
        AssertAtOrAbove(hold, ProcedureLegType.HoldToAltitude, "MENDO", 3000);
        FlyCrossingTheFix(ac, hold.FixPosition!.Value, 3000, null, expectHold: false);
    }

    [Theory]
    [InlineData("1,-,2", 3, 0, 1, 1, 2)]
    [InlineData("1,-,2", 3, 1, 1, 1, 1)]
    [InlineData("1,-,2", 3, 2, 1, 2, 3)]
    [InlineData("-,-", 2, 0, 2, 2, 2)]
    [InlineData("-,-", 2, 1, 2, 2, 2)]
    [InlineData("-,1", 2, 1, 1, 1, 2)]
    [InlineData("1,1", 2, 0, 1, 1, 1)]
    [InlineData("1,1", 2, 1, 1, 1, 2)]
    public void OdpGroupSelector_LegRanges_SharedLegsAndTheChosenGroupsLegs(string legs, int legCount, int chosen, int shared, int start, int end)
    {
        int?[] groupLegs =
        [
            .. legs.Split(',').Select(l => (l == "-") ? (int?)null : int.Parse(l, System.Globalization.CultureInfo.InvariantCulture)),
        ];

        Assert.Equal((shared, start, end), OdpGroupSelector.LegRanges(groupLegs, legCount, chosen));
    }

    [Fact]
    public void Iza8_B738_IsRefusedBelowItsMinimumDepartureSpeed()
    {
        AircraftState ac = Spawn("KIZA", "I L J 8 GVO B738");

        AssertRefused(
            ac,
            "CTO ODP8",
            $"The runway 8 obstacle departure at {AirportOf(ac)} limits the speed to 150 KIAS, "
                + $"below the B738's minimum departure speed of 159 KIAS",
            null
        );
    }

    [Fact]
    public void Iza8_A320_IsRefused()
    {
        AircraftState ac = Spawn("KIZA", "I L J 8 GVO A320");

        AssertRefused(
            ac,
            "CTO ODP8",
            $"The runway 8 obstacle departure at {AirportOf(ac)} limits the speed to 150 KIAS, "
                + $"below the A320's minimum departure speed of 151 KIAS",
            null
        );
    }

    [Fact]
    public void Iza8_E75L_IsCleared_TheLegsCarryTheLimit()
    {
        AircraftState ac = Spawn("KIZA", "I L J 8 GVO E75L");

        CommandResult result = Cto(ac, "CTO ODP8", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        AssertLeg(legs[0], ProcedureLegType.HeadingToAltitude, 260, 6000, TurnDirection.Left);
        Assert.Equal(new ProcedureSpeedLimit(150, ProcedureSpeedLimitEnd.LegEnd, null), legs[0].SpeedLimit);
        ProcedureLeg orcut = Assert.Single(legs, l => l.FixName == "ORCUT");
        Assert.Equal(ProcedureLegType.CourseToFix, orcut.Type);
        Assert.Equal(new ProcedureSpeedLimit(150, ProcedureSpeedLimitEnd.Established, null), orcut.SpeedLimit);
    }

    [Fact]
    public void Djt10R_B738_WithAHeading_IsRefused()
    {
        AircraftState ac = Spawn("KDJT", "I L J 10R ORL B738");

        AssertRefused(
            ac,
            "CTO ODP10R 200",
            $"The runway 10R obstacle departure at {AirportOf(ac)} limits the speed to 150 KIAS, "
                + $"below the B738's minimum departure speed of 159 KIAS",
            null
        );
    }

    [Fact]
    public void Djt10R_E75L_RangeLegCarriesTheLimitUntilEstablished()
    {
        AircraftState ac = Spawn("KDJT", "I L J 10R ORL E75L");

        CommandResult result = Cto(ac, "CTO ODP10R 200", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        Assert.Equal(new ProcedureSpeedLimit(150, ProcedureSpeedLimitEnd.Established, null), leg.SpeedLimit);
    }

    [Fact]
    public void TwelveN21_E75L_RangeLegCarriesTheLimitTo1700()
    {
        AircraftState ac = Spawn("12N", "I L J 21 SAX E75L");

        CommandResult result = Cto(ac, "CTO ODP21 300", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        Assert.Equal(new ProcedureSpeedLimit(150, ProcedureSpeedLimitEnd.Altitude, 1700), leg.SpeedLimit);
    }

    [Fact]
    public void Plu17_OnlyTheHoldLegCarriesTheInHoldLimit()
    {
        AircraftState ac = Spawn("KPLU", "I L J 17 SEA E75L");

        CommandResult result = Cto(ac, "CTO ODP17", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        ProcedureLeg hold = Assert.Single(legs, l => l.Type == ProcedureLegType.HoldToAltitude);
        Assert.Equal(new ProcedureSpeedLimit(175, ProcedureSpeedLimitEnd.InHold, null), hold.SpeedLimit);
        Assert.All(legs.Where(l => l != hold), l => Assert.Null(l.SpeedLimit));
    }

    /// <summary>
    /// Flies the aircraft from its takeoff clearance, one second a tick, while <paramref name="keepGoing"/>, run after each tick's
    /// phases, says so; fails when it still does after <paramref name="seconds"/>.
    /// </summary>
    private static void FlyWhile(AircraftState ac, Func<AircraftState, bool> keepGoing, int seconds)
    {
        PhaseContext minimal = CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty);
        var ctx = new PhaseContext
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
        for (int t = 0; t < seconds; t++)
        {
            PhaseRunner.Tick(ac, ctx);
            if (!keepGoing(ac))
            {
                return;
            }

            FlightPhysics.Update(ac, 1.0);
        }

        Assert.Fail($"the flight did not reach what the test waits for within {seconds} s");
    }

    private static DepartureProcedurePhase? ProcedureOf(AircraftState ac) => ac.Phases!.CurrentPhase as DepartureProcedurePhase;

    /// <summary>How far, in degrees, the aircraft's heading is off the true bearing to <paramref name="fix"/>.</summary>
    private static double DegreesOffTheBearingTo(AircraftState ac, string fix)
    {
        (double lat, double lon) =
            NavigationDatabase.Instance.GetFixPosition(fix) ?? throw new InvalidOperationException($"{fix} missing from navdata");
        return ac.TrueHeading.AbsAngleTo(new TrueHeading(GeoMath.BearingTo(ac.Position, new LatLon(lat, lon))));
    }

    [Fact]
    public void Ntd27_RightTurnsNotAuthorised_FliesHeading290TheLongWayLeft()
    {
        AircraftState ac = Spawn("KNTD", "I S P 27 VTU");

        CommandResult result = Cto(ac, "CTO ODP27 290", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal(TurnDirection.Left, Climb(ac).DepartureProcedureLegs![0].Turn);
        bool passedSouth = false;
        FlyWhile(
            ac,
            a =>
            {
                if (ProcedureOf(a) is null)
                {
                    return true;
                }

                double heading = a.MagneticHeading.Degrees;
                passedSouth |= (heading >= 90) && (heading <= 240);
                return Math.Abs(((heading - 290 + 540) % 360) - 180) >= 10;
            },
            900
        );
        Assert.True(passedSouth, "the turn onto 290 did not pass between 090 and 240");
    }

    [Fact]
    public void Ntd27_TurnRight_IsRefused()
    {
        AircraftState ac = Spawn("KNTD", "I S P 27 VTU");

        AssertRefused(ac, "CTO ODP27 TR 290", $"Unable right turn, right turns not authorized on the runway 27 departure at {AirportOf(ac)}", null);
    }

    [Fact]
    public void Ntd27_TurnLeft_IsCleared()
    {
        AircraftState ac = Spawn("KNTD", "I S P 27 VTU");

        CommandResult result = Cto(ac, "CTO ODP27 TL 290", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal(TurnDirection.Left, Climb(ac).DepartureProcedureLegs![0].Turn);
    }

    [Fact]
    public void Ntd3_HeadingInsideTheRange_FliesALeftTurnToIt()
    {
        AircraftState ac = Spawn("KNTD", "I S P 3 VTU");

        CommandResult result = Cto(ac, "CTO ODP3 240", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        AssertLeg(leg, ProcedureLegType.HeadingToManual, 240, null, TurnDirection.Left);
    }

    [Fact]
    public void Nzy11_HeadingInsideTheRange_FliesARightTurnToIt()
    {
        AircraftState ac = Spawn("KNZY", "I S P 11 MZB");

        CommandResult result = Cto(ac, "CTO ODP11 150", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        AssertLeg(leg, ProcedureLegType.HeadingToManual, 150, null, TurnDirection.Right);
    }

    [Fact]
    public void Ntd3_HeadingOutsideTheRange_IsRefused()
    {
        AircraftState ac = Spawn("KNTD", "I S P 3 VTU");

        AssertRefused(
            ac,
            "CTO ODP3 200",
            $"Heading 200 is outside the runway 3 obstacle departure at {AirportOf(ac)}: it climbs on a heading between 220 and 270 clockwise",
            null
        );
    }

    [Theory]
    [InlineData("TL", TurnDirection.Left)]
    [InlineData("TR", TurnDirection.Right)]
    public void Laa18_TurnEither_TheTurnSetsTheFirstLeg(string token, TurnDirection expected)
    {
        AircraftState ac = Spawn("KLAA", "I S P 18 PUB");

        CommandResult result = Cto(ac, $"CTO ODP18 {token}", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg first = Climb(ac).DepartureProcedureLegs![0];
        Assert.Equal(ProcedureLegType.DirectToFix, first.Type);
        Assert.Equal(expected, first.Turn);
    }

    [Fact]
    public void Laa8_TurnRight_ContradictsThePublishedLeftTurn_IsRefused()
    {
        AircraftState ac = Spawn("KLAA", "I S P 8 PUB");

        AssertRefused(ac, "CTO ODP8 TR", $"Unable right turn, the runway 8 obstacle departure at {AirportOf(ac)} turns left", null);
    }

    [Fact]
    public void Mer13_TurnRight_ContradictsThePublishedLeftTurn_IsRefused()
    {
        AircraftState ac = Spawn("KMER", "I S P 13 FRA");

        AssertRefused(ac, "CTO ODP13 TR", $"Unable right turn, the runway 13 obstacle departure at {AirportOf(ac)} turns left", null);
    }

    [Fact]
    public void Firebaugh12_TurnLeft_IsRefused()
    {
        AircraftState ac = Spawn("F34", "I S P 12 SNS");

        AssertRefused(ac, "CTO ODP12 TL", $"Unable left turn, the runway 12 obstacle departure at {AirportOf(ac)} turns right", null);
    }

    [Fact]
    public void Kaun7_TurnLeft_IsRefused_FliesTheYubbaDeparture()
    {
        AircraftState ac = Spawn("KAUN", "I S P 7 MYV");

        AssertRefused(ac, "CTO ODP7 TL", $"Unable left turn, the runway 7 obstacle departure at {AirportOf(ac)} flies the YUBBA1 departure", null);
    }

    [Fact]
    public void Toa29R_NothingPublishedAndNotOnCourse_TurnLeft_HasNoTurnToChoose()
    {
        AircraftState ac = Spawn("KTOA", "I S P 29R SLI");

        AssertRefused(ac, "CTO ODP29R TL", $"Unable left turn, the runway 29R obstacle departure at {AirportOf(ac)} has no turn to choose", null);
    }

    [Fact]
    public void Laa8_PublishedLeftTurnDirectLaa_IsFlownLeft()
    {
        AircraftState ac = Spawn("KLAA", "I S P 8 PUB");
        Assert.True(Cto(ac, "CTO ODP8", null).Success);
        double off = 0;
        TurnDirection? preferred = null;

        FlyWhile(
            ac,
            a =>
            {
                if (ProcedureOf(a) is null)
                {
                    return true;
                }

                off = DegreesOffTheBearingTo(a, "LAA");
                preferred = a.Targets.PreferredTurnDirection;
                return false;
            },
            600
        );

        _output.WriteLine($"first procedure tick: {off:F1} deg off the bearing to LAA, preferred {preferred}");
        Assert.True(off >= 10, $"the heading is only {off:F1} deg off the bearing to LAA: no turn to fly");
        Assert.Equal(TurnDirection.Left, preferred);
    }

    [Fact]
    public void Haf12_DirectOsiAfterTheClimb_TurnsLeftAsPublished()
    {
        AircraftState ac = Spawn("KHAF", "I S P 12 OSI");
        Assert.True(Cto(ac, "CTO ODP12", null).Success);
        double off = 0;
        TurnDirection? preferred = null;

        FlyWhile(
            ac,
            a =>
            {
                if (ProcedureOf(a) is not { ActiveLegIndex: 1 } phase)
                {
                    return true;
                }

                Assert.Equal(ProcedureLegType.DirectToFix, phase.Legs[1].Type);
                off = DegreesOffTheBearingTo(a, "OSI");
                preferred = a.Targets.PreferredTurnDirection;
                return false;
            },
            900
        );

        _output.WriteLine($"first DF tick: {off:F1} deg off the bearing to OSI, preferred {preferred}");
        Assert.True(off >= 10, $"the heading is only {off:F1} deg off the bearing to OSI: no turn to fly");
        Assert.Equal(TurnDirection.Left, preferred);
    }

    [Fact]
    public void Laa8_OnceTheTurnIsDone_NoTurnIsPreferredForTheRestOfTheLeg()
    {
        AircraftState ac = Spawn("KLAA", "I S P 8 PUB");
        Assert.True(Cto(ac, "CTO ODP8", null).Success);
        bool turned = false;
        var afterTheTurn = new List<TurnDirection?>();

        FlyWhile(
            ac,
            a =>
            {
                if (ProcedureOf(a) is not { ActiveLegIndex: 0 })
                {
                    return !turned;
                }

                turned |= DegreesOffTheBearingTo(a, "LAA") < 10;
                if (turned)
                {
                    afterTheTurn.Add(a.Targets.PreferredTurnDirection);
                }

                return true;
            },
            1200
        );

        Assert.True(turned);
        Assert.NotEmpty(afterTheTurn);
        Assert.All(afterTheTurn, Assert.Null);
    }

    [Fact]
    public void Laa8_DirectTurnPending_SurvivesTheSnapshotRoundTrip()
    {
        AircraftState ac = Spawn("KLAA", "I S P 8 PUB");
        Assert.True(Cto(ac, "CTO ODP8", null).Success);
        DepartureProcedurePhase? phase = null;
        FlyWhile(
            ac,
            a =>
            {
                phase = ProcedureOf(a);
                return phase is null;
            },
            600
        );

        string json = JsonSerializer.Serialize(phase!.ToSnapshot(), RecordingJsonOptions.Default);
        DepartureProcedurePhaseDto dto = Assert.IsType<DepartureProcedurePhaseDto>(
            JsonSerializer.Deserialize<DepartureProcedurePhaseDto>(json, RecordingJsonOptions.Default)
        );
        Assert.True(dto.DirectTurnPending);
        Assert.True(Assert.IsType<DepartureProcedurePhaseDto>(DepartureProcedurePhase.FromSnapshot(dto).ToSnapshot()).DirectTurnPending);

        JsonObject node = JsonNode.Parse(json)!.AsObject();
        node.Remove(node.Select(p => p.Key).Single(k => k.Equals("DirectTurnPending", StringComparison.OrdinalIgnoreCase)));
        DepartureProcedurePhaseDto absent = Assert.IsType<DepartureProcedurePhaseDto>(
            JsonSerializer.Deserialize<DepartureProcedurePhaseDto>(node.ToJsonString(), RecordingJsonOptions.Default)
        );
        Assert.False(Assert.IsType<DepartureProcedurePhaseDto>(DepartureProcedurePhase.FromSnapshot(absent).ToSnapshot()).DirectTurnPending);
    }

    [Theory]
    [InlineData(5.0, false)]
    [InlineData(10.0, true)]
    [InlineData(193.0, true)]
    [InlineData(270.0, true)]
    [InlineData(271.0, false)]
    [InlineData(341.0, false)]
    [InlineData(355.0, false)]
    public void PublishedDirectTurn_IsArmedOnlyFrom10To270DegreesThatWay(double codedWay, bool armed)
    {
        Assert.Equal(armed, DepartureProcedurePhase.ArmsPublishedTurn(TurnDirection.Right, 100.0, (100.0 + codedWay) % 360.0));
        Assert.Equal(armed, DepartureProcedurePhase.ArmsPublishedTurn(TurnDirection.Left, 100.0, (100.0 - codedWay + 360.0) % 360.0));
    }

    [Fact]
    public void Fbr22_FixAheadOnTheLeft_TurnsTheShortWay()
    {
        AircraftState ac = Spawn("KFBR", "I S P 22 OCS");
        CommandResult result = Cto(ac, "CTO ODP22", 15_000);
        Assert.True(result.Success, result.Message);
        Assert.Equal(TurnDirection.Right, Climb(ac).DepartureProcedureLegs![0].Turn);
        (double lat, double lon) =
            NavigationDatabase.Instance.GetFixPosition("FBR") ?? throw new InvalidOperationException("FBR missing from navdata");
        var fbr = new LatLon(lat, lon);
        double? codedWay = null;
        double? lastHeading = null;
        double totalTurn = 0;
        bool preferredRight = false;

        FlyWhile(
            ac,
            a =>
            {
                if (ProcedureOf(a) is not { ActiveLegIndex: 0 })
                {
                    return codedWay is null;
                }

                double heading = a.TrueHeading.Degrees;
                if (codedWay is null)
                {
                    codedWay = ((GeoMath.BearingTo(a.Position, fbr) - heading) % 360.0 + 360.0) % 360.0;
                    _output.WriteLine($"first DF tick: codedWay (right) to FBR {codedWay:F1} deg, {GeoMath.DistanceNm(a.Position, fbr):F2} NM");
                    Assert.True(codedWay > 180.0, $"FBR is not on the left at the first DF tick (codedWay {codedWay:F1})");
                }

                preferredRight |= a.Targets.PreferredTurnDirection == TurnDirection.Right;
                totalTurn += (lastHeading is { } last) ? new TrueHeading(last).AbsAngleTo(new TrueHeading(heading)) : 0;
                lastHeading = heading;
                return true;
            },
            900
        );

        _output.WriteLine($"heading change before FBR: {totalTurn:F1} deg");
        Assert.False(preferredRight);
        Assert.True(totalTurn < 90.0, $"the heading turned {totalTurn:F1} deg before FBR");
    }
}

/// <summary>Tests that pin <see cref="MvaDatabase"/> to a known state and put it back run alone, so no other test reads it mid-change.</summary>
[CollectionDefinition("MvaDatabaseMutator", DisableParallelization = true)]
public class MvaDatabaseMutatorCollection { }

/// <summary>With no MVA coverage at the hold's fix, a direct route's MEA/MCA stays unknown and <c>CTO ODPnn</c> is refused as before.</summary>
[Collection("MvaDatabaseMutator")]
public class CtoOdpNoMvaCoverageTests
{
    public CtoOdpNoMvaCoverageTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void Fresno29L_DirectRoute_NoMvaAtFra_IsRefused()
    {
        (SpawnRequest? request, string? parseError) = SpawnParser.Parse("I S P 29L FRA.SNS");
        Assert.Null(parseError);
        (AircraftState? ac, string? error) = AircraftGenerator.Generate(
            request!,
            primaryAirportId: "KFAT",
            existingAircraft: [],
            groundLayout: null,
            rng: new Random(42),
            new BeaconCodePool()
        );
        Assert.True(ac is not null, error);
        ac.Phases!.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        string airport = ac.Phases.AssignedRunway?.AirportId ?? ac.FlightPlan.Departure!;

        MvaDatabase.SetInstance(new MvaDatabase([]));
        try
        {
            ClearedForTakeoffCommand cto = Assert.IsType<ClearedForTakeoffCommand>(CommandParser.Parse("CTO ODP29L").Value);
            CommandResult result = CommandDispatcher.Dispatch(cto, ac, TestDispatch.Context(Random.Shared));

            Assert.False(result.Success);
            Assert.Equal(
                $"The runway 29L obstacle departure at {airport} climbs to the MEA/MCA at FRA for the route of flight, "
                    + "and no MEA/MCA is known for the filed route from FRA",
                result.Message
            );
        }
        finally
        {
            MvaDatabase.SetInstance(null);
        }
    }
}
