using System.Text.RegularExpressions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.MilitaryRoutes;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// The RSP text (<see cref="CommandResult.Message"/>) of a transmission agrees with the pilot's Terminal readback
/// (<see cref="PilotResponder.BuildReadback(CompoundCommand, AircraftState, ActiveRunways)"/>): the readback's phraseology is
/// the reference, and the RSP may only add RPO-only parentheticals. Both texts are normalized (parenthesized spans removed,
/// lower case, commas and thousands separators removed, whitespace collapsed) and the RSP must be contained, whole words, in the
/// Terminal. A row with an exemption reason is listed, not compared. Each subject adds rows to <see cref="Rows"/>, with fixtures
/// of their own where a row needs more than an airborne aircraft.
/// </summary>
public partial class ReadbackAgreementTests
{
    public ReadbackAgreementTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>What a row dispatches on: the aircraft, the room's active runways and the dispatch context.</summary>
    public sealed record AgreementFixture(AircraftState Aircraft, ActiveRunways ActiveRunways, DispatchContext Context);

    /// <summary>One table row: the transmission dispatched on the fixture <see cref="Setup"/> builds, or an exemption.</summary>
    public sealed record AgreementRow(string Name, Func<AgreementFixture>? Setup, Func<CompoundCommand>? Command, string? ExemptionReason)
    {
        /// <summary>A row whose RSP is compared to its Terminal readback.</summary>
        public static AgreementRow Compared(string name, Func<AgreementFixture> setup, Func<CompoundCommand> command) =>
            new(name, setup, command, null);

        /// <summary>A row listed with the reason it is not compared.</summary>
        public static AgreementRow Exempt(string name, string reason) => new(name, null, null, reason);
    }

    private static CompoundCommand One(ParsedCommand command) => new([new ParsedBlock(null, [command])]);

    private static AgreementFixture Fixture(AircraftState aircraft) => new(aircraft, ActiveRunways.Empty, TestDispatch.Context(Random.Shared));

    private static AircraftState NewAircraft(double altitude, string flightRules, string route) =>
        new()
        {
            Callsign = "N98W",
            AircraftType = "B738",
            TrueHeading = new TrueHeading(180),
            TrueTrack = new TrueHeading(180),
            Altitude = altitude,
            IndicatedAirspeed = 250,
            Position = new LatLon(37.72, -122.22),
            FlightPlan = new AircraftFlightPlan { Route = route, FlightRules = flightRules },
        };

    private static AgreementFixture Airborne(double altitude) => Fixture(NewAircraft(altitude, "IFR", ""));

    private static AgreementFixture AirborneVfr(double altitude) => Fixture(NewAircraft(altitude, "VFR", ""));

    private static AgreementFixture AirborneFiled(string route) => Fixture(NewAircraft(5000, "IFR", route));

    /// <summary>An IFR B738 at 5000 whose route holds SUNOL.</summary>
    private static AgreementFixture OnRouteToSunol()
    {
        AircraftState aircraft = NewAircraft(5000, "IFR", "");
        ResolvedFix sunol = RealFix("SUNOL");
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "SUNOL", Position = new LatLon(sunol.Lat, sunol.Lon) });
        return Fixture(aircraft);
    }

    private static AgreementFixture WithPriorHeading()
    {
        AircraftState aircraft = NewAircraft(5000, "IFR", "");
        aircraft.Targets.AssignedMagneticHeading = new MagneticHeading(250);
        return Fixture(aircraft);
    }

    private static AgreementFixture Climbing()
    {
        AircraftState aircraft = NewAircraft(5000, "IFR", "");
        aircraft.Targets.TargetAltitude = 8000;
        aircraft.Targets.AssignedAltitude = 8000;
        return Fixture(aircraft);
    }

    private static ResolvedFix RealFix(string name)
    {
        (double Lat, double Lon)? pos = NavigationDatabase.Instance.GetFixPosition(name);
        Assert.NotNull(pos);
        return new ResolvedFix(name, pos.Value.Lat, pos.Value.Lon);
    }

    private static RunwayInfo Koak28L() =>
        TestVnasData.NavigationDb?.GetRunway("KOAK", "28L") ?? throw new InvalidOperationException("KOAK 28L not found");

    private static RunwayInfo Koak28R() =>
        TestVnasData.NavigationDb?.GetRunway("KOAK", "28R") ?? throw new InvalidOperationException("KOAK 28R not found");

    /// <summary>An IFR B738 on the ground at the KOAK 28R threshold hold short, 28R assigned.</summary>
    private static AgreementFixture OnKoak28RHoldShort()
    {
        RunwayInfo runway = Koak28R();
        AircraftState aircraft = OnGroundAt(runway);
        aircraft.Phases = new PhaseList { AssignedRunway = runway };
        aircraft.Phases.Add(
            new HoldingShortPhase(
                new HoldShortPoint
                {
                    NodeId = 1,
                    Reason = HoldShortReason.DestinationRunway,
                    TargetName = runway.Designator,
                },
                HoldShortArrival.HeldShort
            )
        );
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));
        return Fixture(aircraft);
    }

    /// <summary>The same aircraft lined up on KOAK 28R, holding in position (LUAW passed, no takeoff clearance).</summary>
    private static AgreementFixture LinedUpOnKoak28R()
    {
        RunwayInfo runway = Koak28R();
        AircraftState aircraft = OnGroundAt(runway);
        aircraft.Phases = new PhaseList { AssignedRunway = runway };
        aircraft.Phases.Add(new LinedUpAndWaitingPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));
        return Fixture(aircraft);
    }

    /// <summary>The same aircraft taxiing with a takeoff clearance for KOAK 28R stored on its phase list.</summary>
    private static AgreementFixture TaxiingWithStoredTakeoffClearance()
    {
        RunwayInfo runway = Koak28R();
        AircraftState aircraft = OnGroundAt(runway);
        aircraft.Phases = new PhaseList
        {
            AssignedRunway = runway,
            DepartureClearance = new DepartureClearanceInfo { Type = ClearanceType.ClearedForTakeoff, Departure = new DefaultDeparture() },
        };
        aircraft.Phases.Add(new TaxiingPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));
        return Fixture(aircraft);
    }

    /// <summary>A stationary IFR aircraft on the ground at <paramref name="runway"/>'s threshold, filed out of KOAK.</summary>
    private static AircraftState OnGroundAt(RunwayInfo runway)
    {
        AircraftState aircraft = NewAircraft(runway.ElevationFt, "IFR", "");
        aircraft.IsOnGround = true;
        aircraft.IndicatedAirspeed = 0;
        aircraft.Position = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        aircraft.TrueHeading = runway.TrueHeading;
        aircraft.TrueTrack = runway.TrueHeading;
        aircraft.FlightPlan.Departure = "KOAK";
        return aircraft;
    }

    /// <summary>A VFR C172 6 nm out on the KOAK 28L final, 28L assigned, no pattern entry flown yet.</summary>
    private static AgreementFixture OnKoakFinal() => OnKoakFinal(6.0, 1500);

    /// <summary>A VFR C172 <paramref name="distanceNm"/> out on the KOAK 28L final at <paramref name="heightFt"/> above the field.</summary>
    private static AgreementFixture OnKoakFinal(double distanceNm, double heightFt)
    {
        RunwayInfo runway = Koak28L();
        (double lat, double lon) = GeoMath.ProjectPoint(
            runway.ThresholdLatitude,
            runway.ThresholdLongitude,
            runway.TrueHeading.ToReciprocal(),
            distanceNm
        );
        AircraftState aircraft = NewAircraft(runway.ElevationFt + heightFt, "VFR", "");
        aircraft.AircraftType = "C172";
        aircraft.IndicatedAirspeed = 90;
        aircraft.Position = new LatLon(lat, lon);
        aircraft.TrueHeading = runway.TrueHeading;
        aircraft.TrueTrack = runway.TrueHeading;
        aircraft.FlightPlan.Destination = "KOAK";
        aircraft.Phases = new PhaseList { AssignedRunway = runway };
        return Fixture(aircraft);
    }

    /// <summary><see cref="OnKoakFinal"/> after <paramref name="commands"/> dispatched in order, each accepted.</summary>
    private static AgreementFixture KoakAfter(params ParsedCommand[] commands)
    {
        AgreementFixture fixture = OnKoakFinal();
        foreach (ParsedCommand command in commands)
        {
            CommandResult setup = CommandDispatcher.DispatchCompound(One(command), fixture.Aircraft, fixture.Context);
            Assert.True(setup.Success, setup.Message);
        }

        return fixture;
    }

    /// <summary>A left-traffic downwind on KOAK 28L with a 270 planned for the next turn (P270).</summary>
    private static AgreementFixture With270Planned()
    {
        AgreementFixture fixture = OnKoakFinal();
        RunwayInfo runway = Koak28L();
        PatternWaypoints waypoints = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, AircraftCategorization.Categorize("C172"), "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        AircraftState aircraft = fixture.Aircraft;
        aircraft.Phases = new PhaseList { AssignedRunway = runway, TrafficDirection = PatternDirection.Left };
        aircraft.Phases.Add(new DownwindPhase { Waypoints = waypoints });
        aircraft.Phases.Add(new BasePhase { Waypoints = waypoints });
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));
        Assert.True(PatternCommandHandler.TryPlan270(aircraft).Success);
        return fixture;
    }

    private static AgreementFixture OnKoakFinalAfterEnterFinal() => KoakAfter(new EnterFinalCommand());

    /// <summary>HFIX at SUNOL: orbiting in <paramref name="direction"/> turns, or hovering when it is null.</summary>
    private static CompoundCommand HoldAtSunol(TurnDirection? direction)
    {
        ResolvedFix sunol = RealFix("SUNOL");
        return direction is { } turns
            ? One(new HoldAtFixOrbitCommand("SUNOL", sunol.Lat, sunol.Lon, turns))
            : One(new HoldAtFixHoverCommand("SUNOL", sunol.Lat, sunol.Lon));
    }

    /// <summary>An airborne EC35 helicopter, for the hover holds.</summary>
    private static AgreementFixture AirborneHelicopter()
    {
        AircraftState aircraft = NewAircraft(1500, "VFR", "");
        aircraft.AircraftType = "EC35";
        aircraft.IndicatedAirspeed = 60;
        return Fixture(aircraft);
    }

    /// <summary>A VFR C172 established on the KOAK 28L final 2 nm out (EF flown from there), on the 3° path.</summary>
    private static AgreementFixture EstablishedOnKoak28LFinal()
    {
        AgreementFixture fixture = OnKoakFinal(2.0, 640);
        CommandResult setup = CommandDispatcher.DispatchCompound(One(new EnterFinalCommand("28L")), fixture.Aircraft, fixture.Context);
        Assert.True(setup.Success, setup.Message);
        Assert.IsType<FinalApproachPhase>(fixture.Aircraft.Phases?.CurrentPhase);
        return fixture;
    }

    /// <summary>A VFR C172 on a low approach to KOAK 28R, 800 ft over the 28R final (the #292 retarget geometry).</summary>
    private static AgreementFixture OnKoak28RLowApproach()
    {
        RunwayInfo runway = TestVnasData.NavigationDb?.GetRunway("KOAK", "28R") ?? throw new InvalidOperationException("KOAK 28R not found");
        AircraftState aircraft = NewAircraft(800, "VFR", "");
        aircraft.AircraftType = "C172";
        aircraft.IndicatedAirspeed = 90;
        aircraft.Position = new LatLon(37.70, -122.15);
        aircraft.TrueHeading = new TrueHeading(292);
        aircraft.TrueTrack = new TrueHeading(292);
        aircraft.FlightPlan.Destination = "KOAK";
        aircraft.Phases = new PhaseList { AssignedRunway = runway, LandingClearance = ClearanceType.ClearedLowApproach };
        aircraft.Phases.Add(new LowApproachPhase());
        return Fixture(aircraft);
    }

    private static CompoundCommand DirectToSunol() => One(new DirectToCommand([RealFix("SUNOL")], [], 1));

    /// <summary>A VFR B738 at 5000 west of the SFO Class B, heading east toward it.</summary>
    private static AgreementFixture VfrWestOfSfoBravo() => VfrAt(new LatLon(37.62, -122.916), 5000);

    /// <summary>A VFR B738 at <paramref name="position"/> and <paramref name="altitude"/>, heading east.</summary>
    private static AgreementFixture VfrAt(LatLon position, double altitude)
    {
        AircraftState aircraft = NewAircraft(altitude, "VFR", "");
        aircraft.Position = position;
        aircraft.TrueHeading = new TrueHeading(90);
        aircraft.TrueTrack = new TrueHeading(90);
        return Fixture(aircraft);
    }

    /// <summary>An F16 at 8000 short of the IR149 entry point, pointed along the route's first leg.</summary>
    private static AgreementFixture ShortOfIr149() => ShortOfRoute("IR149");

    /// <summary>An F16 at 8000 short of the SR900 entry point, pointed along the route's first leg.</summary>
    private static AgreementFixture ShortOfSr900() => ShortOfRoute("SR900");

    /// <summary>An F16 at 8000 short of the VR1257 entry point, pointed along the route's first leg.</summary>
    private static AgreementFixture ShortOfVr1257() => ShortOfRoute("VR1257");

    /// <summary>An F16 at 8000 short of the training route's entry point, pointed along its first leg.</summary>
    private static AgreementFixture ShortOfRoute(string designator)
    {
        MilitaryRoute? route = NavigationDatabase.Instance.GetMilitaryRoute(designator);
        Assert.NotNull(route);
        LatLon entry = route.Points[0].Position;
        AircraftState aircraft = NewAircraft(8000, "IFR", "");
        aircraft.AircraftType = "F16";
        aircraft.Position = new LatLon(entry.Lat - 0.2, entry.Lon);
        aircraft.TrueHeading = new TrueHeading(GeoMath.BearingTo(entry, route.Points[1].Position));
        aircraft.TrueTrack = aircraft.TrueHeading;
        return Fixture(aircraft);
    }

    /// <summary><see cref="ShortOfIr149"/> after CMTR IR149: cleared into the route.</summary>
    private static AgreementFixture ClearedIntoIr149()
    {
        AgreementFixture fixture = ShortOfIr149();
        CommandResult cleared = CommandDispatcher.DispatchCompound(Parsed("CMTR IR149"), fixture.Aircraft, fixture.Context);
        Assert.True(cleared.Success, cleared.Message);
        return fixture;
    }

    /// <summary>A K35R at 25000 ten miles short of the first AR1 direction's entry point, pointed along it.</summary>
    private static AgreementFixture ShortOfAr1()
    {
        MilitaryRoute? route = NavigationDatabase.Instance.GetMilitaryRoute("AR1");
        Assert.NotNull(route);
        MilitaryRouteVariant variant = route.Variants[0];
        LatLon entry = variant.Points[0].Position;
        double bearing = GeoMath.BearingTo(entry, variant.Points[1].Position);
        AircraftState aircraft = NewAircraft(25000, "IFR", "");
        aircraft.AircraftType = "K35R";
        aircraft.Position = GeoMath.ProjectPoint(entry, new TrueHeading((bearing + 180) % 360), 10);
        aircraft.TrueHeading = new TrueHeading(bearing);
        aircraft.TrueTrack = aircraft.TrueHeading;
        return Fixture(aircraft);
    }

    /// <summary>A K35R at 20000 fifteen miles north of the AR601 anchor's entry point, heading south.</summary>
    private static AgreementFixture ShortOfAr601()
    {
        MilitaryRoute? route = NavigationDatabase.Instance.GetMilitaryRoute("AR601");
        Assert.NotNull(route);
        LatLon entry = route.Variants[0].Points[0].Position;
        AircraftState aircraft = NewAircraft(20000, "IFR", "");
        aircraft.AircraftType = "K35R";
        aircraft.Position = GeoMath.ProjectPoint(entry, new TrueHeading(0), 15);
        aircraft.TrueHeading = new TrueHeading(180);
        aircraft.TrueTrack = aircraft.TrueHeading;
        return Fixture(aircraft);
    }

    /// <summary>An IFR B738 at 2400 heading north, a southbound C172 (N123) two miles off its nose on the room's traffic list.</summary>
    private static AgreementFixture TrafficAhead()
    {
        AircraftState aircraft = NewAircraft(2400, "IFR", "");
        aircraft.TrueHeading = new TrueHeading(0);
        aircraft.TrueTrack = new TrueHeading(0);
        AircraftState traffic = NewAircraft(2400, "VFR", "");
        traffic.Callsign = "N123";
        traffic.AircraftType = "C172";
        traffic.Position = GeoMath.ProjectPoint(aircraft.Position, new TrueHeading(0), 2.0);
        DispatchContext context = TestDispatch.Context(
            Random.Shared,
            findAircraft: cs => cs == traffic.Callsign ? traffic : null,
            listAircraft: () => [aircraft, traffic]
        );
        return new AgreementFixture(aircraft, ActiveRunways.Empty, context);
    }

    public static IReadOnlyList<AgreementRow> Rows { get; } =
    [
        // Altitude, speed, heading, direct and transponder (FlightCommandHandler)
        AgreementRow.Compared("SPD 250", () => Airborne(5000), () => One(new SpeedCommand(250))),
        AgreementRow.Compared("SPD 250+", () => Airborne(5000), () => One(new SpeedCommand(250, SpeedModifier.Floor))),
        AgreementRow.Compared("SPD 250-", () => Airborne(5000), () => One(new SpeedCommand(250, SpeedModifier.Ceiling))),
        AgreementRow.Compared("CM 8000 at 5000", () => Airborne(5000), () => One(new ClimbMaintainCommand(8000))),
        AgreementRow.Compared("CM 3000 at 5000", () => Airborne(5000), () => One(new ClimbMaintainCommand(3000))),
        AgreementRow.Compared("DM 3000 at 5000", () => Airborne(5000), () => One(new DescendMaintainCommand(3000))),
        AgreementRow.Compared("DM 8000 at 5000", () => Airborne(5000), () => One(new DescendMaintainCommand(8000))),
        AgreementRow.Compared("CM 24000 at 10000", () => Airborne(10000), () => One(new ClimbMaintainCommand(24000))),
        AgreementRow.Compared("DM 19000 at 30000", () => Airborne(30000), () => One(new DescendMaintainCommand(19000))),
        AgreementRow.Compared("CM 5000 at 5000", () => Airborne(5000), () => One(new ClimbMaintainCommand(5000))),
        AgreementRow.Compared("DM 5000 at 5000", () => Airborne(5000), () => One(new DescendMaintainCommand(5000))),
        AgreementRow.Compared(
            "CM 24000+ (at or above)",
            () => Airborne(10000),
            () => One(new ClimbMaintainCommand(24000, AltitudeAssignmentModifier.AtOrAbove))
        ),
        AgreementRow.Compared(
            "CM 5000+ VFR",
            () => AirborneVfr(3000),
            () => One(new ClimbMaintainCommand(5000, AltitudeAssignmentModifier.AtOrAbove))
        ),
        AgreementRow.Compared("CM 5000+ IFR", () => Airborne(3000), () => One(new ClimbMaintainCommand(5000, AltitudeAssignmentModifier.AtOrAbove))),
        AgreementRow.Compared(
            "CM 5000- VFR",
            () => AirborneVfr(5000),
            () => One(new ClimbMaintainCommand(5000, AltitudeAssignmentModifier.AtOrBelow))
        ),
        AgreementRow.Compared("CM 5000- IFR", () => Airborne(5000), () => One(new ClimbMaintainCommand(5000, AltitudeAssignmentModifier.AtOrBelow))),
        AgreementRow.Compared("FH E", WithPriorHeading, () => One(new FlyHeadingCommand(new MagneticHeading(90)) { Cardinal = "E" })),
        AgreementRow.Compared("FH NW", WithPriorHeading, () => One(new FlyHeadingCommand(new MagneticHeading(315)) { Cardinal = "NW" })),
        AgreementRow.Compared("FPH", WithPriorHeading, () => One(new FlyPresentHeadingCommand())),
        AgreementRow.Compared("T20L", WithPriorHeading, () => One(new LeftTurnCommand(20))),
        AgreementRow.Compared("T20R", WithPriorHeading, () => One(new RightTurnCommand(20))),
        AgreementRow.Compared("EXP 8000 at 5000", () => Airborne(5000), () => One(new ExpediteCommand(8000))),
        AgreementRow.Compared("EXP 3000 at 5000", () => Airborne(5000), () => One(new ExpediteCommand(3000))),
        AgreementRow.Compared("EXP 24000 at 10000", () => Airborne(10000), () => One(new ExpediteCommand(24000))),
        AgreementRow.Compared("EXP climbing", Climbing, () => One(new ExpediteCommand())),
        AgreementRow.Compared("NORM", Climbing, () => One(new NormalRateCommand())),
        AgreementRow.Compared("DSR", () => Airborne(5000), () => One(new DeleteSpeedRestrictionsCommand())),
        AgreementRow.Compared("RFAS", () => Airborne(5000), () => One(new ReduceToFinalApproachSpeedCommand())),
        AgreementRow.Compared("DCT SUNOL", () => Airborne(5000), DirectToSunol),
        AgreementRow.Compared("DCT SUNOL then filed route", () => AirborneFiled("SUNOL MOD"), DirectToSunol),
        AgreementRow.Compared("IDENT", () => Airborne(5000), () => One(new IdentCommand())),
        AgreementRow.Compared("SPDMAX", () => Airborne(5000), () => One(new SpeedMaxCommand())),
        // Already agreeing at base
        AgreementRow.Compared("TL 270", WithPriorHeading, () => One(new TurnLeftCommand(new MagneticHeading(270)))),
        AgreementRow.Compared("TR 090", WithPriorHeading, () => One(new TurnRightCommand(new MagneticHeading(90)))),
        AgreementRow.Compared("SQ 4321", () => Airborne(5000), () => One(new SquawkCommand(4321))),
        AgreementRow.Compared("SQVFR", () => AirborneVfr(5000), () => One(new SquawkVfrCommand())),
        AgreementRow.Compared("SQNORM", () => Airborne(5000), () => One(new SquawkNormalCommand())),
        AgreementRow.Compared("SQSBY", () => Airborne(5000), () => One(new SquawkStandbyCommand())),
        AgreementRow.Compared("RNS", () => Airborne(5000), () => One(new ResumeNormalSpeedCommand())),
        AgreementRow.Compared("RPS", () => Airborne(5000), () => One(new ResumePublishedSpeedCommand())),
        AgreementRow.Compared("MACH .78", () => Airborne(35000), () => One(new MachCommand(0.78))),
        // Go-arounds, pattern entries, landing options and orbits (PatternCommandHandler)
        AgreementRow.Compared(
            "GA MLT 270 3000",
            OnKoakFinalAfterEnterFinal,
            () => One(new GoAroundCommand(new MagneticHeading(270), 3000, PatternDirection.Left, false))
        ),
        AgreementRow.Compared("GA RH", OnKoakFinalAfterEnterFinal, () => One(new GoAroundCommand(null, null, null, true))),
        AgreementRow.Compared("GA MRT", OnKoakFinalAfterEnterFinal, () => One(new GoAroundCommand(null, null, PatternDirection.Right, false))),
        // The command records no typed order, so altitude-before-heading reads back, and is reported, heading first.
        AgreementRow.Compared(
            "GA altitude before heading",
            OnKoakFinalAfterEnterFinal,
            () => One(new GoAroundCommand(new MagneticHeading(90), 3000, null, false))
        ),
        AgreementRow.Compared("ELD", OnKoakFinal, () => One(new EnterLeftDownwindCommand())),
        AgreementRow.Compared("ELD 28L", OnKoakFinal, () => One(new EnterLeftDownwindCommand("28L"))),
        AgreementRow.Compared("ERD", OnKoakFinal, () => One(new EnterRightDownwindCommand())),
        AgreementRow.Compared("ELB", OnKoakFinal, () => One(new EnterLeftBaseCommand())),
        AgreementRow.Compared("ERB 28L", OnKoakFinal, () => One(new EnterRightBaseCommand("28L"))),
        AgreementRow.Compared("ELB 2nm final", OnKoakFinal, () => One(new EnterLeftBaseCommand(null, 2.0))),
        AgreementRow.Compared("ELC", OnKoakFinal, () => One(new EnterLeftCrosswindCommand())),
        AgreementRow.Compared("ELC 28L", OnKoakFinal, () => One(new EnterLeftCrosswindCommand("28L"))),
        AgreementRow.Compared("EF", OnKoakFinal, () => One(new EnterFinalCommand())),
        AgreementRow.Compared("EF 28L", OnKoakFinal, () => One(new EnterFinalCommand("28L"))),
        AgreementRow.Compared("MLT", () => KoakAfter(new EnterRightDownwindCommand()), () => One(new MakeLeftTrafficCommand(null, null))),
        AgreementRow.Compared("MRT 28L", () => KoakAfter(new EnterLeftDownwindCommand()), () => One(new MakeRightTrafficCommand("28L", null))),
        AgreementRow.Compared("TG MLT", OnKoakFinalAfterEnterFinal, () => One(new TouchAndGoCommand(null, PatternDirection.Left, null, null))),
        AgreementRow.Compared("TG MLT 28R", OnKoakFinalAfterEnterFinal, () => One(new TouchAndGoCommand(null, PatternDirection.Left, "28R", null))),
        AgreementRow.Compared("SG", OnKoakFinalAfterEnterFinal, () => One(new StopAndGoCommand(null, null, null))),
        AgreementRow.Compared("LA", OnKoakFinalAfterEnterFinal, () => One(new LowApproachCommand(null, null, null))),
        AgreementRow.Compared("COPT MRT", OnKoakFinalAfterEnterFinal, () => One(new ClearedForOptionCommand(PatternDirection.Right, null, null))),
        AgreementRow.Compared("CLAND", OnKoakFinalAfterEnterFinal, () => One(new ClearedToLandCommand())),
        AgreementRow.Compared("CLAND 28L", OnKoakFinalAfterEnterFinal, () => One(new ClearedToLandCommand { RunwayId = "28L" })),
        AgreementRow.Compared(
            "CLC",
            () => KoakAfter(new EnterFinalCommand(), new ClearedToLandCommand()),
            () => One(new CancelLandingClearanceCommand())
        ),
        AgreementRow.Compared("HPPL", () => Airborne(5000), () => One(new HoldPresentPosition360Command(TurnDirection.Left))),
        AgreementRow.Compared("HFIXR SUNOL", () => Airborne(5000), () => HoldAtSunol(TurnDirection.Right)),
        AgreementRow.Compared("HPP hover", AirborneHelicopter, () => One(new HoldPresentPositionHoverCommand())),
        AgreementRow.Compared("HFIX SUNOL hover", AirborneHelicopter, () => HoldAtSunol(null)),
        AgreementRow.Compared("EF established on final", EstablishedOnKoak28LFinal, () => One(new EnterFinalCommand())),
        AgreementRow.Compared("EF 28R sidestep", EstablishedOnKoak28LFinal, () => One(new EnterFinalCommand("28R"))),
        AgreementRow.Compared("CLAND 33 after LA on 28R", OnKoak28RLowApproach, () => One(new ClearedToLandCommand { RunwayId = "33" })),
        AgreementRow.Compared("L360", () => Airborne(5000), () => One(new MakeLeft360Command())),
        AgreementRow.Compared("R360", () => Airborne(5000), () => One(new MakeRight360Command())),
        AgreementRow.Compared("L270", () => Airborne(5000), () => One(new MakeLeft270Command())),
        AgreementRow.Compared("R270", () => Airborne(5000), () => One(new MakeRight270Command())),
        AgreementRow.Compared("NO270", With270Planned, () => One(new Cancel270Command())),
        // Takeoff and line-up clearances (DepartureClearanceHandler)
        AgreementRow.Compared(
            "CTO IMM holding short",
            OnKoak28RHoldShort,
            () => One(new ClearedForTakeoffCommand(new DefaultDeparture()) { Immediate = true })
        ),
        AgreementRow.Compared(
            "CTO IMM lined up",
            LinedUpOnKoak28R,
            () => One(new ClearedForTakeoffCommand(new DefaultDeparture()) { Immediate = true })
        ),
        AgreementRow.Compared("LUAW WD holding short", OnKoak28RHoldShort, () => One(new LineUpAndWaitCommand { WithoutDelay = true })),
        AgreementRow.Compared("CTOC hold in position", LinedUpOnKoak28R, () => One(new CancelTakeoffClearanceCommand())),
        AgreementRow.Compared("CTOC hold short", TaxiingWithStoredTakeoffClearance, () => One(new CancelTakeoffClearanceCommand())),
        // Approach clearances (ApproachCommandHandler)
        AgreementRow.Compared("CAPP", KoakArrivalOnVectors, () => One(Capp(false))),
        AgreementRow.Compared("CAPP DCT SUNOL crossing", KoakArrivalOnVectors, CappDctCrossing),
        AgreementRow.Compared("CAPPF", KoakArrivalOnVectors, () => One(Capp(forced: true))),
        AgreementRow.Compared("CAPPSI", Koak28RStraightIn, () => One(new ClearedApproachStraightInCommand("ILS28R", null))),
        AgreementRow.Compared("JAPP", KoakArrivalOnVectors, () => One(new JoinApproachCommand("ILS28R", null, false))),
        AgreementRow.Compared("JAPPF", KoakArrivalOnVectors, () => One(new JoinApproachCommand("ILS28R", null, true))),
        AgreementRow.Compared("JAPPSI", Koak28RStraightIn, () => One(new JoinApproachStraightInCommand("ILS28R", null))),
        AgreementRow.Compared(
            "CVA 28R left traffic",
            KoakFieldInSight,
            () => One(new ClearedVisualApproachCommand("28R", null, PatternDirection.Left, null, false, null))
        ),
        AgreementRow.Compared("CVAF 28R", KoakFieldInSight, () => One(new ClearedVisualApproachCommand("28R", null, null, null, true, null))),
        AgreementRow.Compared(
            "CVA O69 right traffic",
            PetalumaArrivalInWind,
            () => One(new ClearedVisualApproachCommand(null, "O69", PatternDirection.Right, null, false, null))
        ),
        AgreementRow.Compared("EAPP VIS28R", KoakArrivalOnVectors, () => One(new ExpectApproachCommand("VIS28R", null))),
        AgreementRow.Compared(
            "PTAC L240 3000",
            KoakArrivalOnVectors,
            () => One(new PositionTurnAltitudeClearanceCommand(new MagneticHeading(240), TurnDirection.Left, 3000, "ILS28R", false))
        ),
        AgreementRow.Compared(
            "PTACF PH",
            KoakArrivalOnVectors,
            () => One(new PositionTurnAltitudeClearanceCommand(null, null, 3000, "ILS28R", true))
        ),
        // Taxi releases, crossings, holds and exits (GroundCommandHandler)
        AgreementRow.Compared("RES pre-clears taxiway bar", RollingWithTaxiwayBar, () => One(new ResumeCommand([], []))),
        AgreementRow.Compared("RES pre-clears spot bar", RollingWithSpotBar, () => One(new ResumeCommand([], []))),
        AgreementRow.Compared("RES releases hold", HeldOnTaxiwayB, () => One(new ResumeCommand([], []))),
        AgreementRow.Compared("RES breaks ground conflict", DetectorStalledOnTaxiwayB, () => One(new ResumeCommand([], []))),
        AgreementRow.Compared("CROSS 28R", RollingInto28RBar, () => One(new CrossRunwayCommand(["28R"], [], Expedite: false))),
        AgreementRow.Compared("CROSS 28R EXP", RollingInto28RBar, () => One(new CrossRunwayCommand(["28R"], [], Expedite: true))),
        AgreementRow.Compared("CROSS 1L", RollingIntoSingleDigitBar, () => One(new CrossRunwayCommand(["1L"], [], Expedite: false))),
        AgreementRow.Exempt("CROSS 28R/10L", "readback wrong: a combined runway designator is read back as 'continue taxi', reported"),
        AgreementRow.Compared("HOLD on taxiway B", TaxiingOnTaxiwayB, () => One(new HoldPositionCommand())),
        AgreementRow.Compared("HS 28R", RollingIntoHoldShort28R, () => One(new HoldShortCommand(HoldShortTarget.Parse("28R")))),
        AgreementRow.Compared("HS 28R unable", RacingIntoHoldShort28R, () => One(new HoldShortCommand(HoldShortTarget.Parse("28R")))),
        AgreementRow.Compared("EL T", OnSfoRollout, () => One(new ExitLeftCommand(false, "T", false))),
        AgreementRow.Exempt("EXIT W3 EXP", "readback wrong: the expedited exit drops 'without delay' (YAAT-3584)"),
        AgreementRow.Compared("EXIT while held after LAHSO", HeldAfterLahsoOnSfo, () => One(new ExitLeftCommand(false, "C", false))),
        AgreementRow.Compared("GIVEWAY N123", TaxiingOnTaxiwayB, () => One(new GiveWayCommand("N123"))),
        AgreementRow.Compared("ATXI 28L", HelicopterAtOak, () => One(new AirTaxiCommand("28L"))),
        // Via clearances, radials, airways, final approach courses, runway assignments and holds (NavigationCommandHandler)
        AgreementRow.Compared("DVIA", () => OnSerfr4(20000), () => One(new DescendViaCommand(null))),
        AgreementRow.Compared("DVIA 11000", () => OnSerfr4(20000), () => One(new DescendViaCommand(11000))),
        AgreementRow.Compared("DVIA FL190", () => OnSerfr4(30000), () => One(new DescendViaCommand(19000))),
        AgreementRow.Compared("DVIA SPD 250 EPICK", () => OnSerfr4(20000), DescendViaSpeedAtEpick),
        AgreementRow.Compared("DVXM 280 EPICK", () => OnSerfr4(20000), () => DescendViaExceptSpeed(280, null, "EPICK")),
        AgreementRow.Compared("DVXM 280", () => OnSerfr4(20000), () => DescendViaExceptSpeed(280, null, null)),
        AgreementRow.Compared("DVXM M.78", () => OnSerfr4(35000), () => DescendViaExceptSpeed(null, 0.78, null)),
        AgreementRow.Compared("CVIA FL260", OnPorte3, () => One(new ClimbViaCommand(26000))),
        AgreementRow.Compared("JRADO SJC 270", () => Airborne(5000), () => JoinSjcRadial(270, outbound: true)),
        AgreementRow.Compared("JRADI SJC 090", () => Airborne(5000), () => JoinSjcRadial(90, outbound: false)),
        AgreementRow.Compared("JAWY V334", OnV334, () => One(new JoinAirwayCommand("V334"))),
        AgreementRow.Compared("JFAC ILS28R", OnKoakFinal, () => One(new JoinFinalApproachCourseCommand("ILS28R"))),
        AgreementRow.Compared("JFAC RNAV28RZ", OnKoakFinal, () => One(new JoinFinalApproachCourseCommand("RNAV28RZ"))),
        AgreementRow.Compared("RWY 28R ground", OnGroundAtKoak28R, () => One(new AssignRunwayCommand("28R"))),
        AgreementRow.Compared("RWY 28R airborne", OnKoakFinal, () => One(new AssignRunwayCommand("28R"))),
        AgreementRow.Compared("HOLDP SUNOL 270 L", () => Airborne(5000), () => Parsed("HOLDP SUNOL 270 L")),
        AgreementRow.Compared("DEPART SUNOL 270", () => Airborne(5000), () => Parsed("DEPART SUNOL 270")),
        AgreementRow.Compared("DEPART SUNOL 270 on route", OnRouteToSunol, () => Parsed("DEPART SUNOL 270")),
        AgreementRow.Compared("HOLDP SUNOL 270 R", () => Airborne(5000), () => Parsed("HOLDP SUNOL 270 R")),
        AgreementRow.Compared("HOLDP SUNOL 270 10", () => Airborne(5000), () => Parsed("HOLDP SUNOL 270 10")),
        AgreementRow.Compared("HOLDP SUNOL 270 1M R", () => Airborne(5000), () => Parsed("HOLDP SUNOL 270 1M R")),
        AgreementRow.Compared("HOLDP SUNOL 270 1.5M L", () => Airborne(5000), () => Parsed("HOLDP SUNOL 270 1.5M L")),
        AgreementRow.Compared("HOLDP SJC 090 10 L", () => Airborne(5000), () => Parsed("HOLDP SJC 090 10 L")),
        AgreementRow.Compared("HOLDP SJC 090 10 L T EFC 1530", () => Airborne(5000), () => Parsed("HOLDP SJC 090 10 L T EFC 1530")),
        // Expected approaches, Bravo airspace, military routes and traffic reports (CommandDispatcher, NavigationCommandHandler,
        // MilitaryRouteCommandHandler, ImplicitBravoClearance)
        AgreementRow.Compared("EAPP I28R", KoakArrivalOnVectors, () => One(new ExpectApproachCommand("I28R", null))),
        AgreementRow.Compared("EAPP RNAV28RZ", KoakArrivalOnVectors, () => One(new ExpectApproachCommand("RNAV28RZ", null))),
        AgreementRow.Compared("EAPP RNAV28R", KoakArrivalOnVectors, () => One(new ExpectApproachCommand("RNAV28R", null))),
        AgreementRow.Compared("EAPP 28R", KoakArrivalOnVectors, () => One(new ExpectApproachCommand("28R", null))),
        AgreementRow.Compared("CLBRV", VfrWestOfSfoBravo, () => One(new ClearedBravoAirspaceCommand())),
        AgreementRow.Compared("RMOB", VfrWestOfSfoBravo, () => One(new RemainOutsideBravoCommand(null))),
        AgreementRow.Compared("RMOB 5", VfrWestOfSfoBravo, () => One(new RemainOutsideBravoCommand(5))),
        AgreementRow.Compared("RMOB 1", VfrWestOfSfoBravo, () => One(new RemainOutsideBravoCommand(1))),
        AgreementRow.Exempt("RMOB inside the Bravo", "no instruction readback: the pilot answers 'we're inside the bravo, say intentions'"),
        AgreementRow.Exempt("RMOB no Bravo nearby", "no instruction readback: the pilot answers 'say again, we're not near the bravo'"),
        AgreementRow.Compared("CMTR IR149", ShortOfIr149, () => Parsed("CMTR IR149")),
        AgreementRow.Compared("CMTR IR-149", ShortOfIr149, () => Parsed("CMTR IR-149")),
        AgreementRow.Compared("CMTR IR149 50", ShortOfIr149, () => Parsed("CMTR IR149 50")),
        AgreementRow.Compared("CMTR IR149 B50", ShortOfIr149, () => Parsed("CMTR IR149 B50")),
        AgreementRow.Compared("MTRA", ClearedIntoIr149, () => Parsed("MTRA")),
        AgreementRow.Compared("XMTR KOAK", ClearedIntoIr149, () => Parsed("XMTR KOAK")),
        AgreementRow.Compared("XMTR KOAK 90", ClearedIntoIr149, () => Parsed("XMTR KOAK 90")),
        AgreementRow.Compared("CAR AR1", ShortOfAr1, () => Parsed("CAR AR1")),
        AgreementRow.Compared("CAR AR601", ShortOfAr601, () => Parsed("CAR AR601")),
        AgreementRow.Compared("CMTR VR1257", ShortOfVr1257, () => Parsed("CMTR VR1257")),
        AgreementRow.Compared("CMTR SR900", ShortOfSr900, () => Parsed("CMTR SR900")),
        // Compared because "traffic in sight" is contained in the controller's echo; the "Looking for traffic" outcome is not compared.
        AgreementRow.Compared("RTIS N123", TrafficAhead, () => Parsed("RTIS N123")),
        // Exemptions
        AgreementRow.Exempt("TAXI", "two independent outputs (owner ruling, docs/pilot-phraseology.md TAXI bullet)"),
        AgreementRow.Exempt("solo traffic callsign", "the solo RSP names the traffic by callsign where the readback says 'the traffic'"),
        AgreementRow.Exempt("ADCT", "ADCT readback wording under review (booked)"),
        AgreementRow.Exempt("RFIS", "no instruction readback: the pilot reports 'field in sight' or 'negative contact, looking'"),
        AgreementRow.Exempt("RFIS 12 5", "no instruction readback: the pilot reports 'field in sight' or 'negative contact, looking'"),
        AgreementRow.Exempt("RFISF", "no instruction readback: the pilot reports 'field in sight'"),
        AgreementRow.Exempt("RTIS 12 2 S C172 024", "no instruction readback: the pilot reports 'traffic in sight' or 'negative contact, looking'"),
        AgreementRow.Exempt("RTIS NOSE 2 C172", "no instruction readback: the pilot reports 'traffic in sight' or 'negative contact, looking'"),
        AgreementRow.Exempt("RTIS VPCOL C172", "no instruction readback: the pilot reports 'traffic in sight' or 'negative contact, looking'"),
        AgreementRow.Exempt("RTIS BASE R 2 28R C172", "no instruction readback: the pilot reports 'traffic in sight' or 'negative contact, looking'"),
        AgreementRow.Exempt("RTISF N123", "no instruction readback: the pilot reports 'traffic in sight'"),
        AgreementRow.Exempt("SAFAL 12 2", "no instruction readback: the readback builder returns no Terminal for a safety alert"),
        AgreementRow.Exempt("CWT", "pilots acknowledge a wake advisory with roger and callsign (AIM 4-4-1), not an echo"),
        AgreementRow.Exempt(
            "FOLLOW (airborne)",
            "the solo RSP names the traffic by callsign where the readback says 'the traffic' (orchestrator decision, YAAT-192)"
        ),
    ];

    public static TheoryData<string> ComparedRows() => [.. Rows.Where(r => r.ExemptionReason is null).Select(r => r.Name)];

    public static TheoryData<string> ExemptRows() => [.. Rows.Where(r => r.ExemptionReason is not null).Select(r => r.Name)];

    /// <summary>
    /// Compared rows the describer is not compared on, each with its reason: the describer states a queued command before it
    /// applies, with no aircraft state, where the readback's words depend on that state.
    /// </summary>
    private static readonly Dictionary<string, string> DescriberExemptions = new(StringComparer.Ordinal)
    {
        ["CM 3000 at 5000"] = "the readback picks climb, descend or maintain by the present altitude, which the describer lacks",
        ["DM 8000 at 5000"] = "the readback picks climb, descend or maintain by the present altitude, which the describer lacks",
        ["CM 5000 at 5000"] = "the readback picks climb, descend or maintain by the present altitude, which the describer lacks",
        ["DM 5000 at 5000"] = "the readback picks climb, descend or maintain by the present altitude, which the describer lacks",
        ["CM 5000+ VFR"] = "the readback adds 'VFR' by the aircraft's flight rules, which the describer lacks",
        ["CM 5000- VFR"] = "the readback adds 'VFR' by the aircraft's flight rules, which the describer lacks",
        ["EXP 3000 at 5000"] = "the readback picks climb or descent by the present altitude, which the describer lacks",
        ["EXP 8000 at 5000"] = "the readback picks climb or descent by the present altitude, which the describer lacks",
        ["EXP 24000 at 10000"] = "the readback picks climb or descent by the present altitude, which the describer lacks",
        ["EXP climbing"] = "the readback picks climb or descent by the assigned altitude, which the describer lacks",
        ["RES pre-clears taxiway bar"] = "the readback says 'continue taxi' for a bar ahead and 'resume taxi' when held, by the aircraft's hold",
        ["RES pre-clears spot bar"] = "the readback says 'continue taxi' for a bar ahead and 'resume taxi' when held, by the aircraft's hold",
        ["LUAW WD holding short"] = "the readback names the aircraft's assigned runway, which the describer lacks",
        ["CVA O69 right traffic"] = "the readback names the landing runway the aircraft picks by the wind, which the describer lacks",
        ["PTAC L240 3000"] = "the readback picks the altitude verb by the present altitude, which the describer lacks",
        ["PTACF PH"] = "the readback picks the altitude verb by the present altitude, which the describer lacks",
        ["DVIA"] = "the readback names the STAR on the aircraft's route, which the describer lacks",
        ["DVIA 11000"] = "the readback names the STAR on the aircraft's route, which the describer lacks",
        ["DVIA FL190"] = "the readback names the STAR on the aircraft's route, which the describer lacks",
        ["DVIA SPD 250 EPICK"] = "the readback names the STAR on the aircraft's route, which the describer lacks",
        ["DVXM 280 EPICK"] = "the readback names the STAR on the aircraft's route, which the describer lacks",
        ["DVXM 280"] = "the readback names the STAR on the aircraft's route, which the describer lacks",
        ["DVXM M.78"] = "the readback names the STAR on the aircraft's route, which the describer lacks",
        ["JFAC ILS28R"] = "the readback names the course of the approach the id resolves to at the aircraft's airport, which the describer lacks",
        ["JFAC RNAV28RZ"] = "the readback names the course of the approach the id resolves to at the aircraft's airport, which the describer lacks",
        ["MTRA"] = "the readback names the military route the aircraft is on, which the describer lacks",
        ["XMTR KOAK"] = "the readback names the military route the aircraft is leaving, which the describer lacks",
        ["XMTR KOAK 90"] = "the readback names the military route the aircraft is leaving, which the describer lacks",
        ["DEPART SUNOL 270"] = "the describer says 'fly heading' where the readback says 'heading'",
        ["DEPART SUNOL 270 on route"] = "the describer says 'fly heading' where the readback says 'heading'",
        ["CAR AR601"] = "the readback names a track or an anchor by the route's kind, which the describer lacks",
        ["CMTR VR1257"] = "the readback says 'proceeding on' for a VR or SR route by the route's type, which the describer lacks",
        ["CMTR SR900"] = "the readback says 'proceeding on' for a VR or SR route by the route's type, which the describer lacks",
    };

    /// <summary>The compared rows whose compound holds exactly one command, less the describer exemptions.</summary>
    public static TheoryData<string> DescribedRows()
    {
        TestVnasData.EnsureInitialized();
        return
        [
            .. Rows.Where(r =>
                    r.ExemptionReason is null && !DescriberExemptions.ContainsKey(r.Name) && r.Command!().Blocks.Sum(b => b.Commands.Count) == 1
                )
                .Select(r => r.Name),
        ];
    }

    [Theory]
    [MemberData(nameof(ComparedRows))]
    public void Rsp_AgreesWithTerminalReadback(string name)
    {
        AgreementRow row = Rows.Single(r => r.Name == name);
        AgreementFixture fixture = row.Setup!();
        CompoundCommand compound = row.Command!();

        (CommandResult result, string terminal) = DispatchAndReadBack(fixture, compound);

        Assert.True(Agrees(result.Message!, terminal), $"RSP '{result.Message}' is not in Terminal '{terminal}'");
    }

    /// <summary>
    /// The queue and history text of a row's single command (<see cref="CommandDescriber.DescribeNatural"/>) agrees with the
    /// Terminal readback by the same rule as the RSP.
    /// </summary>
    [Theory]
    [MemberData(nameof(DescribedRows))]
    public void Describer_AgreesWithTerminalReadback(string name)
    {
        AgreementRow row = Rows.Single(r => r.Name == name);
        AgreementFixture fixture = row.Setup!();
        CompoundCommand compound = row.Command!();
        string described = CommandDescriber.DescribeNatural(compound.Blocks.SelectMany(b => b.Commands).Single());

        (_, string terminal) = DispatchAndReadBack(fixture, compound);

        Assert.True(Agrees(described, terminal), $"Describer '{described}' is not in Terminal '{terminal}'");
    }

    /// <summary>
    /// Every describer exemption names a compared row whose compound holds exactly one command, since the comparison the
    /// exemption stands in for is only defined on one (<see cref="DescribedRows"/>).
    /// </summary>
    [Fact]
    public void DescriberExemptions_EachKeyNamesASingleCommandComparedRow()
    {
        foreach ((string name, string reason) in DescriberExemptions)
        {
            AgreementRow row = Assert.Single(Rows, r => r.Name == name);

            Assert.Null(row.ExemptionReason);
            Assert.False(string.IsNullOrWhiteSpace(reason));
            Assert.NotNull(row.Command);
            Assert.Equal(1, row.Command().Blocks.Sum(b => b.Commands.Count));
        }
    }

    /// <summary>
    /// A circling approach reads back by its type and letter ("VOR A"); the sim refuses a CAPP for one, so the describer is
    /// compared against the readback's Terminal form.
    /// </summary>
    [Fact]
    public void Describer_CirclingApproach_AgreesWithTheReadback()
    {
        var capp = new ClearedApproachCommand("VOR-A", null, false, null, null, null, null, null, null, null, null);
        string described = CommandDescriber.DescribeNatural(capp);

        Assert.True(Agrees(described, "cleared VOR A approach"), $"Describer '{described}' is not in the readback");
    }

    /// <summary>
    /// A CAPP whose id names a runway but no approach type reads "cleared approach" with the id as an RPO-only parenthetical;
    /// an id of whitespace names nothing and adds none.
    /// </summary>
    [Fact]
    public void Describer_CappNamingRunwayButNoType_KeepsTheIdAsAParenthetical()
    {
        var runwayOnly = new ClearedApproachCommand("28R", null, false, null, null, null, null, null, null, null, null);
        var blank = new ClearedApproachCommand("  ", null, false, null, null, null, null, null, null, null, null);

        Assert.Equal("Cleared approach (28R)", CommandDescriber.DescribeNatural(runwayOnly));
        Assert.Equal("Cleared approach", CommandDescriber.DescribeNatural(blank));
    }

    /// <summary>A forced traffic report names the traffic in parentheses, then its force marker.</summary>
    [Fact]
    public void Describer_ForcedTrafficReport_NamesTheTrafficInParentheses() =>
        Assert.Equal("Report traffic in sight (N123) (forced)", CommandDescriber.DescribeNatural(new ReportTrafficInSightForcedCommand("N123")));

    /// <summary>
    /// A forced PTAC with no heading flies the present one, names the approach as the readback does and ends with its force
    /// marker.
    /// </summary>
    [Fact]
    public void Describer_ForcedPtacPresentHeading_UsesTheReadbackWords()
    {
        string described = CommandDescriber.DescribeNatural(new PositionTurnAltitudeClearanceCommand(null, null, 3000, "ILS28R", true));

        Assert.StartsWith("Fly present heading", described, StringComparison.Ordinal);
        Assert.Contains("ILS runway 28R approach", described, StringComparison.Ordinal);
        Assert.EndsWith(" (forced)", described, StringComparison.Ordinal);
    }

    /// <summary>A DVIA speed with no fix is not flown, so the describer drops it as the readback does.</summary>
    [Fact]
    public void Describer_DescendViaSpeedWithNoFix_DropsTheSpeed() =>
        Assert.Equal("Descend via STAR", CommandDescriber.DescribeNatural(new DescendViaCommand(null, 250)));

    /// <summary>
    /// Dispatches <paramref name="compound"/> on the fixture, asserts it is accepted and returns its Terminal readback as applied.
    /// </summary>
    private static (CommandResult Result, string Terminal) DispatchAndReadBack(AgreementFixture fixture, CompoundCommand compound)
    {
        CommandResult result = CommandDispatcher.DispatchCompound(compound, fixture.Aircraft, fixture.Context);
        Assert.True(result.Success, result.Message);
        string? terminal = PilotResponder
            .BuildReadbackAsApplied(compound, result, fixture.Aircraft, PilotSpeechContext.Canonical, fixture.ActiveRunways)
            ?.Terminal;
        Assert.NotNull(terminal);
        return (result, terminal);
    }

    [Theory]
    [MemberData(nameof(ExemptRows))]
    public void ExemptRow_NamesItsReasonAndIsNotCompared(string name)
    {
        AgreementRow row = Rows.Single(r => r.Name == name);

        Assert.False(string.IsNullOrWhiteSpace(row.ExemptionReason));
        Assert.Null(row.Command);
    }

    /// <summary>
    /// A CM or DM to the altitude the aircraft is already at (within the altitude snap) reads "Maintain" in the RSP and the
    /// readback (7110.65 4-5-7.a); one outside the snap keeps its climb-or-descend verb.
    /// </summary>
    [Theory]
    [InlineData(true, 5000.0, "Maintain 5000", "maintain 5000")]
    [InlineData(false, 5000.0, "Maintain 5000", "maintain 5000")]
    [InlineData(true, 5005.0, "Maintain 5000", "maintain 5000")]
    [InlineData(true, 5100.0, "Descend and maintain 5000", "descend and maintain 5000")]
    public void AssignmentAtPresentAltitude_ReadsMaintain(bool climb, double altitude, string rsp, string terminal)
    {
        AgreementFixture fixture = Airborne(altitude);
        CompoundCommand compound = One(climb ? new ClimbMaintainCommand(5000) : new DescendMaintainCommand(5000));

        CommandResult result = CommandDispatcher.DispatchCompound(compound, fixture.Aircraft, fixture.Context);

        Assert.True(result.Success, result.Message);
        Assert.Equal(rsp, result.Message);
        Assert.Equal(terminal, PilotResponder.BuildReadback(compound, fixture.Aircraft, fixture.ActiveRunways)?.Terminal);
    }

    /// <summary>
    /// A handler-built readback reads digits and idents on the Terminal and words when spoken: a DEPART names the fix twice
    /// when it goes direct (7110.65 5-6-2.a.1 "DEPART (fix) HEADING (degrees)"), an anchor reads "in the ... anchor" and a VR
    /// route "proceeding on".
    /// </summary>
    [Theory]
    [InlineData("DEPART SUNOL 270", "proceed direct SUNOL, depart SUNOL heading 270", "proceed direct sunol, depart sunol heading two seven zero")]
    [InlineData("DEPART SUNOL 270 on route", "depart SUNOL heading 270", "depart sunol heading two seven zero")]
    [InlineData("CAR AR601", "cleared to conduct refueling in the AR601 anchor", "cleared to conduct refueling in the six zero one anchor")]
    [InlineData("CMTR VR1257", "proceeding on VR-1257", "proceeding on v r twelve fifty seven")]
    public void HandlerReadback_ReadsDigitsOnTerminalAndWordsWhenSpoken(string name, string terminal, string tts)
    {
        AgreementRow row = Rows.Single(r => r.Name == name);
        AgreementFixture fixture = row.Setup!();
        CompoundCommand compound = row.Command!();
        CommandResult result = CommandDispatcher.DispatchCompound(compound, fixture.Aircraft, fixture.Context);
        Assert.True(result.Success, result.Message);

        PilotSpeechText? readback = PilotResponder.BuildReadbackAsApplied(
            compound,
            result,
            fixture.Aircraft,
            PilotSpeechContext.Canonical,
            fixture.ActiveRunways
        );

        Assert.NotNull(readback);
        Assert.Equal(terminal, readback.Terminal);
        Assert.StartsWith(tts, readback.Tts, StringComparison.Ordinal);
    }

    /// <summary>
    /// Two handler-built readbacks in one block both read back: a DEPART or a HOLDP beside a PA keeps its own clause and PA's
    /// altitude, which only PA's handler readback states.
    /// </summary>
    [Theory]
    [InlineData("DEPART SUNOL 270, PA", "proceed direct SUNOL, depart SUNOL heading 270, maintain 5000")]
    [InlineData("HOLDP SUNOL 270 L, PA", "hold east of SUNOL on the 270 inbound course, left turns, maintain 5000")]
    public void TwoHandlerReadbacksInOneBlock_BothReadBack(string command, string terminal)
    {
        AgreementFixture fixture = Airborne(5000);

        (_, string readback) = DispatchAndReadBack(fixture, Parsed(command));

        Assert.Equal(terminal, readback);
    }

    /// <summary>
    /// A 360 or 270 reads back in digits on the Terminal ("make left 360"), as the RSP states it, and in words when spoken
    /// ("make left three sixty"), per the YAAT-3525 owner ruling.
    /// </summary>
    [Theory]
    [InlineData("L360", "make left 360", "make left three sixty")]
    [InlineData("R360", "make right 360", "make right three sixty")]
    [InlineData("L270", "make left 270", "make left two seventy")]
    [InlineData("R270", "make right 270", "make right two seventy")]
    [InlineData("NO270", "cancel the 270", "cancel the two seventy")]
    public void PatternTurn_ReadsDigitsOnTerminalAndWordsWhenSpoken(string name, string terminal, string tts)
    {
        AgreementFixture fixture = Airborne(5000);
        CompoundCommand compound = Rows.Single(r => r.Name == name).Command!();

        PilotSpeechText? readback = PilotResponder.BuildReadback(compound, fixture.Aircraft, fixture.ActiveRunways);

        Assert.NotNull(readback);
        Assert.Equal(terminal, readback.Terminal);
        Assert.StartsWith(tts, readback.Tts, StringComparison.Ordinal);
    }

    /// <summary>
    /// The exact RSP of rows whose RPO-only parentheticals the comparison strips: the runway the controller did not type, the
    /// entry distance, the midfield crossing, the hover, the continued final and the sidestep.
    /// </summary>
    [Theory]
    [InlineData("ELD", "Enter left downwind (Runway 28L) (crossing midfield)")]
    [InlineData("ELB 2nm final", "Enter left base (Runway 28L) (2nm final) (crossing midfield)")]
    [InlineData("ELC 28L", "Enter left crosswind, Runway 28L")]
    [InlineData("EF", "Make straight in (Runway 28L)")]
    [InlineData("EF established on final", "Make straight in (Runway 28L) (continuing final)")]
    [InlineData("EF 28R sidestep", "Make straight in, Runway 28R (sidestep)")]
    [InlineData("CLC", "Cancel landing clearance (Runway 28L)")]
    [InlineData("CLAND 33 after LA on 28R", "Change to runway 33, cleared to land")]
    [InlineData("GA MLT 270 3000", "Go around, make left traffic, fly heading 270, climb and maintain 3,000")]
    [InlineData("HPP hover", "Hold present position (hover)")]
    [InlineData("HFIX SUNOL hover", "Hold at SUNOL (hover)")]
    [InlineData("CTO IMM holding short", "Cleared for immediate takeoff runway 28R")]
    [InlineData("CTO IMM lined up", "Cleared for immediate takeoff runway 28R")]
    [InlineData("LUAW WD holding short", "Line up and wait runway 28R, without delay")]
    [InlineData("CTOC hold in position", "Cancel takeoff clearance (hold in position, Runway 28R)")]
    [InlineData("CTOC hold short", "Cancel takeoff clearance (hold short, Runway 28R)")]
    [InlineData("CAPPF", "Cleared ILS runway 28R approach (forced)")]
    [InlineData("JAPPF", "Join the ILS runway 28R approach (forced)")]
    [InlineData("CVA O69 right traffic", "Cleared visual approach to O69, landing runway 29, right traffic")]
    [InlineData("CVAF 28R", "Cleared visual approach runway 28R (forced)")]
    [InlineData("PTACF PH", "Fly present heading (180), descend and maintain 3000, cleared ILS runway 28R approach (forced)")]
    [InlineData("RES pre-clears taxiway bar", "Continue taxi (past B)")]
    [InlineData("RES pre-clears spot bar", "Continue taxi (past spot 17)")]
    [InlineData("HOLD on taxiway B", "Hold position (on taxiway B)")]
    [InlineData("GIVEWAY N123", "Give way to the traffic (N123)")]
    [InlineData("ATXI 28L", "Air taxi to runway 28L (holding short)")]
    [InlineData("EXIT while held after LAHSO", "Exit left C, holding short of runway 1L (stored until cleared to cross)")]
    [InlineData("DVIA", "Descend via the SERFR4 arrival")]
    [InlineData("DVIA 11000", "Descend via the SERFR4 arrival, except maintain 11000")]
    [InlineData("DVIA FL190", "Descend via the SERFR4 arrival, except maintain FL190")]
    [InlineData("DVIA SPD 250 EPICK", "Descend via the SERFR4 arrival, except cross EPICK at 250 knots")]
    [InlineData("DVXM 280 EPICK", "Descend via the SERFR4 arrival, except maintain 280 knots until EPICK")]
    [InlineData("DVXM 280", "Descend via the SERFR4 arrival, except maintain 280 knots")]
    [InlineData("DVXM M.78", "Descend via the SERFR4 arrival, except maintain Mach 0.78")]
    [InlineData("CVIA FL260", "Climb via SID, except maintain FL260")]
    [InlineData("JRADO SJC 270", "Fly present heading, intercept the SJC 270 radial outbound")]
    [InlineData("JRADI SJC 090", "Fly present heading, intercept the SJC 090 radial inbound")]
    [InlineData("JFAC ILS28R", "Join the localizer runway 28R (I28R)")]
    [InlineData("JAWY V334", "Fly present heading, join V334 (V334: SUNOL ALTAM OAKEY VISTO SAC)")]
    [InlineData("JFAC RNAV28RZ", "Join the final approach course runway 28R (H28RZ)")]
    [InlineData("RWY 28R ground", "Runway 28R")]
    [InlineData("RWY 28R airborne", "Runway 28R")]
    [InlineData("HOLDP SUNOL 270 L", "Hold east of SUNOL on the 270 inbound course, left turns (1 min leg)")]
    [InlineData("HOLDP SUNOL 270 R", "Hold east of SUNOL on the 270 inbound course (right turns, 1 min leg)")]
    [InlineData("HOLDP SUNOL 270 10", "Hold east of SUNOL on the 270 inbound course, 10 mile leg (right turns)")]
    [InlineData("HOLDP SUNOL 270 1M R", "Hold east of SUNOL on the 270 inbound course, 1 minute leg (right turns)")]
    [InlineData("HOLDP SUNOL 270 1.5M L", "Hold east of SUNOL on the 270 inbound course, 1.5 minute leg, left turns")]
    [InlineData("HOLDP SJC 090 10 L", "Hold west of SJC on the 270 radial, 10 mile leg, left turns")]
    [InlineData(
        "HOLDP SJC 090 10 L T EFC 1530",
        "Hold west of SJC on the 270 radial, 10 mile leg, left turns, expect further clearance 1530 (teardrop entry)"
    )]
    public void Rsp_IsExactlyTheReadbackPlusItsParentheticals(string name, string expected)
    {
        AgreementRow row = Rows.Single(r => r.Name == name);
        AgreementFixture fixture = row.Setup!();

        CommandResult result = CommandDispatcher.DispatchCompound(row.Command!(), fixture.Aircraft, fixture.Context);

        Assert.True(result.Success, result.Message);
        Assert.Equal(expected, result.Message);
    }

    [Fact]
    public void RowNames_AreUnique() => Assert.Equal(Rows.Count, Rows.Select(r => r.Name).Distinct().Count());

    [Theory]
    [InlineData("Turn 20 degrees left (heading 250)", "turn 20 degrees left")]
    [InlineData("Fly present heading (270) (was 250)", "fly present heading")]
    [InlineData("Maintain VFR at or above 5,000", "maintain vfr at or above 5000")]
    [InlineData("Reduce to final approach speed (180 kts)", "reduce to final approach speed")]
    [InlineData("Proceed direct SUNOL (then filed route)", "proceed direct sunol")]
    [InlineData("Climb  and maintain 15,000,  expedite climb ", "climb and maintain 15000 expedite climb")]
    public void Normalize_StripsParentheticalsCaseCommasAndWhitespace(string text, string expected) => Assert.Equal(expected, Normalize(text));

    [Theory]
    [InlineData("Maintain 250 knots", "maintain 250 knots", true)]
    [InlineData("Climb and maintain 3000", "climb and maintain 3000, N98W", true)]
    [InlineData("Maintain 25 knots", "maintain 250 knots", false)]
    [InlineData("Climb and maintain 300", "climb and maintain 3000", false)]
    [InlineData("Ident", "squawk identification", false)]
    public void Agrees_MatchesWholeWordsOnly(string rsp, string terminal, bool expected) => Assert.Equal(expected, Agrees(rsp, terminal));

    /// <summary>Whether the normalized RSP appears in the normalized Terminal as whole words.</summary>
    private static bool Agrees(string rsp, string terminal) => $" {Normalize(terminal)} ".Contains($" {Normalize(rsp)} ", StringComparison.Ordinal);

    /// <summary>Removes every parenthesized span, lower-cases, drops commas (thousands separators included) and collapses whitespace.</summary>
    internal static string Normalize(string text)
    {
        string stripped = Parenthetical().Replace(text, " ");
        string lowered = stripped.ToLowerInvariant().Replace(",", "", StringComparison.Ordinal);
        return Whitespace().Replace(lowered, " ").Trim();
    }

    [GeneratedRegex(@"\([^()]*\)")]
    private static partial Regex Parenthetical();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    /// <summary>
    /// The full RSP of a runway visual that follows traffic: the readback's words, with the callsign the student's readback
    /// calls "the traffic" kept (the solo-traffic-callsign exemption), which the comparison strips as no parenthetical.
    /// </summary>
    [Fact]
    public void CvaFollow_Rsp_NamesTheTrafficCallsign()
    {
        AgreementFixture fixture = KoakFollowing("N456");
        CompoundCommand command = One(new ClearedVisualApproachCommand("28R", null, PatternDirection.Right, "N456", false, null));

        CommandResult result = CommandDispatcher.DispatchCompound(command, fixture.Aircraft, fixture.Context);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Cleared visual approach runway 28R, right traffic, follow N456", result.Message);
    }
}
