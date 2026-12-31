using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.Helpers.FollowTestHelpers;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A B738 that starts final approach already inside the FAS trigger flies the same Vapp, wind additive included, as one that
/// crosses into the trigger: the speed comes from the per-tick FAS stage in both cases, so the tick's context (which carries
/// the weather) is the one that sets it. Nothing at the start touches an assigned speed — the 5 nm final gate releases a plain
/// one and a forced one keeps flying. Every case is driven through the engine: a straight-in visual cleared by command and an
/// intercept handing off to final.
/// </summary>
public sealed class FinalApproachStartInsideFasTests
{
    private const string Callsign = "TEST2306";
    private const string B738 = "B738";
    private const double StartAlongNm = 1.5;
    private const double StartIas = 160;
    private const int TickLimit = 1200;
    private const double HandOffStartAlongNm = 1.8;
    private const double HandOffStartCrossNm = 0.25;

    public FinalApproachStartInsideFasTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>
    /// With no wind Vapp is the bare approach speed. A control: it also passes on the old code, which set the bare speed at
    /// the start.
    /// </summary>
    [Fact]
    public void StartInsideFas_CalmWind_FliesTheBareApproachSpeed()
    {
        RunwayInfo rwy = Oak("28R");
        Assert.Equal(AircraftPerformance.ApproachSpeed(B738, AircraftCategorization.Categorize(B738)), ExpectedVapp(rwy, null), 3);

        ClearStraightInVisualInsideFasAndAssertVapp(rwy, null);
    }

    [Fact]
    public void StartInsideFas_SteadyHeadwind_FliesVapp()
    {
        RunwayInfo rwy = Oak("28R");
        WeatherProfile weather = Headwind(rwy, 15, gusts: null);
        Assert.True(
            ExpectedVapp(rwy, weather) > AircraftPerformance.ApproachSpeed(B738, AircraftCategorization.Categorize(B738)),
            "the row exercises the wind additive"
        );

        ClearStraightInVisualInsideFasAndAssertVapp(rwy, weather);
    }

    [Fact]
    public void StartInsideFas_GustyHeadwind_FliesVapp()
    {
        RunwayInfo rwy = Oak("28R");
        WeatherProfile weather = Headwind(rwy, 20, gusts: 35);
        Assert.True(
            ExpectedVapp(rwy, weather) > AircraftPerformance.ApproachSpeed(B738, AircraftCategorization.Categorize(B738)),
            "the row exercises the gust additive"
        );

        ClearStraightInVisualInsideFasAndAssertVapp(rwy, weather);
    }

    /// <summary>
    /// The intercept hands off to final approach inside the trigger: the aircraft starts 1.8 nm out, right of the final and
    /// converging on it at 30 degrees, so it captures closer in than the FAS reach gate, the floor of the kinematic FAS trigger.
    /// The final phase's FAS stage then sets Vapp, wind included, on the next ticks.
    /// </summary>
    [Fact]
    public void InterceptHandOffInsideFas_FliesVapp()
    {
        RunwayInfo rwy = Oak("28R");
        WeatherProfile weather = Headwind(rwy, 15, gusts: null);
        SimulationEngine engine = BuildEngine(weather);
        TrueHeading converging = rwy.TrueHeading - InterceptAngleDeg;
        AircraftState aircraft = MakeB738(OffFinal(rwy, HandOffStartAlongNm, HandOffStartCrossNm), converging, altitude: 600);
        engine.World.AddAircraft(aircraft);
        aircraft.Phases = new PhaseList { AssignedRunway = rwy };
        aircraft.Phases.Add(
            new InterceptCoursePhase
            {
                FinalApproachCourse = rwy.TrueHeading,
                ThresholdLat = rwy.ThresholdLatitude,
                ThresholdLon = rwy.ThresholdLongitude,
                AssignedInterceptHeading = null,
            }
        );
        aircraft.Phases.Add(new FinalApproachPhase { SkipInterceptCheck = true });
        aircraft.Phases.Add(new LandingPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));

        double? handOffDistNm = TickUntilHandOff(engine, aircraft);

        Assert.True(handOffDistNm is not null, $"the intercept never handed off to final approach within {TickLimit} ticks");
        Assert.IsType<FinalApproachPhase>(aircraft.Phases!.CurrentPhase);
        // With speed variety off the reach gate is the phase's floor, and the kinematic FAS trigger never sits inside its reach gate.
        double fasTriggerFloorNm = aircraft.Approach.FinalApproachFasReachGateNm ?? FinalApproachPhase.FasReachGateNm;
        Assert.True(
            handOffDistNm < fasTriggerFloorNm,
            $"hand-off at {handOffDistNm:F2} nm is not inside the FAS trigger (at least {fasTriggerFloorNm:F2} nm)"
        );

        for (int i = 0; i < 2; i++)
        {
            engine.TickPhysics(0.25);
        }

        Assert.IsType<FinalApproachPhase>(aircraft.Phases!.CurrentPhase);
        AssertTargetSpeed(aircraft, ExpectedVapp(rwy, weather));
    }

    /// <summary>
    /// A wind from the runway axis: the whole speed is headwind, and the gust increment counts in full.
    /// </summary>
    private static WeatherProfile Headwind(RunwayInfo rwy, double speedKt, double? gusts) =>
        new()
        {
            WindLayers =
            [
                new WindLayer
                {
                    Direction = rwy.TrueHeading.Degrees,
                    Speed = speedKt,
                    Gusts = gusts,
                },
            ],
        };

    /// <summary>Vapp on <paramref name="rwy"/>, the value both a start inside the trigger and a crossing into it must reach.</summary>
    private static double ExpectedVapp(RunwayInfo rwy, WeatherProfile? weather) =>
        AircraftPerformance.FinalApproachSpeedKts(
            B738,
            AircraftCategorization.Categorize(B738),
            LandingWind.At(weather, rwy),
            rwy.TrueHeading.Degrees
        );

    private static SimulationEngine BuildEngine(WeatherProfile? weather)
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.World.Weather = weather;
        return engine;
    }

    /// <summary>
    /// Clears a B738 1.5 nm out on the final for a visual approach (CVA), inside the FAS trigger, ticks the engine 0.5 s, and
    /// asserts the target speed is Vapp for <paramref name="weather"/>.
    /// </summary>
    private static void ClearStraightInVisualInsideFasAndAssertVapp(RunwayInfo rwy, WeatherProfile? weather)
    {
        SimulationEngine engine = BuildEngine(weather);
        AircraftState aircraft = MakeB738(OffFinal(rwy, StartAlongNm, 0.0), rwy.TrueHeading, altitude: 500);
        engine.World.AddAircraft(aircraft);

        Assert.True(engine.SendCommand(Callsign, "RFISF").Success, "RFISF did not report the field in sight");
        CommandResult cva = engine.SendCommand(Callsign, "CVA 28R");
        Assert.True(cva.Success, cva.Message);
        Assert.IsType<FinalApproachPhase>(aircraft.Phases!.CurrentPhase);

        for (int i = 0; i < 2; i++)
        {
            engine.TickPhysics(0.25);
        }

        AssertTargetSpeed(aircraft, ExpectedVapp(rwy, weather));
    }

    /// <summary>
    /// Ticks the engine until the current phase is final approach, and returns the aircraft's distance to the threshold on that
    /// tick; null when the tick budget runs out first.
    /// </summary>
    private static double? TickUntilHandOff(SimulationEngine engine, AircraftState aircraft)
    {
        for (int i = 0; i < TickLimit; i++)
        {
            engine.TickPhysics(0.25);
            if (aircraft.Phases?.CurrentPhase is FinalApproachPhase)
            {
                RunwayInfo rwy = aircraft.Phases.AssignedRunway!;
                return GeoMath.DistanceNm(aircraft.Position, Threshold(rwy));
            }
        }

        return null;
    }

    private static void AssertTargetSpeed(AircraftState aircraft, double expectedKts)
    {
        Assert.NotNull(aircraft.Targets.TargetSpeed);
        Assert.Equal(expectedKts, aircraft.Targets.TargetSpeed!.Value, 3);
    }

    /// <summary>An IFR B738 on a jet profile, <paramref name="altitude"/> ft at <see cref="StartIas"/> kt indicated.</summary>
    private static AircraftState MakeB738(LatLon position, TrueHeading heading, double altitude) =>
        new()
        {
            Callsign = Callsign,
            AircraftType = B738,
            Position = position,
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = altitude,
            IndicatedAirspeed = StartIas,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                Departure = "KSFO",
                Destination = "KOAK",
                FlightRules = "IFR",
                Altitude = PlannedAltitude.Ifr(3000),
                CruiseSpeed = 430,
            },
        };
}
