using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Phases;

/// <summary>
/// YAAT-920, AIM 5-3-8.g, j.3(a)-(b), j.4(a), j.4(b), j.7(a)(2), j.8(c): the inbound leg tracks the inbound course to the holding
/// fix, correcting for wind, rather than flying a bearing to the fix from wherever the turn inbound rolled out, and the
/// turn outbound at the fix end starts at fix passage, not half a mile short of it.
/// </summary>
public sealed class HoldingInboundCourseTests
{
    internal const string Fix = "OAK";
    internal const string Type = "A320";
    private const double AltitudeFt = 8_000;
    private const double NoWindTrackToleranceDeg = 3.0;
    private const double CrosswindTrackToleranceDeg = 5.0;
    private const double CrosswindCrossTrackAtPassageToleranceNm = 0.15;
    private const double CrossTrackAtPassageToleranceNm = 0.1;
    private const int SettledSeconds = 10;

    /// <summary>OAK's variation of record is 17 E, so 343 magnetic is an inbound course of 000 true.</summary>
    private const int NorthMagneticInbound = 343;

    private readonly ITestOutputHelper _output;

    public HoldingInboundCourseTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void NoWind_SettledInboundTrack_IsTheInboundCourse()
    {
        HoldRun run = FlyHold(weather: null, magneticInbound: 184, approachTrueDeg: 197);

        _output.WriteLine(
            $"inbound course {run.InboundCourse:F0}, cross-track at fix passage {run.CrossTrackAtPassageNm:F3} nm, "
                + $"settled track error {run.SettledTrackErrorDeg:F1} deg"
        );
        Assert.True(
            Math.Abs(run.CrossTrackAtPassageNm) <= CrossTrackAtPassageToleranceNm,
            $"{run.CrossTrackAtPassageNm:F3} nm off the inbound course at fix passage"
        );
        Assert.True(
            run.SettledTrackErrorDeg <= NoWindTrackToleranceDeg,
            $"settled inbound track {run.SettledTrackErrorDeg:F1} deg off the inbound course"
        );
    }

    [Fact]
    public void SteadyCrosswind_SettledInboundTrack_IsTheInboundCourse()
    {
        var weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 290, Speed = 25 }] };
        HoldRun run = FlyHold(weather, magneticInbound: 184, approachTrueDeg: 197);

        _output.WriteLine(
            $"inbound course {run.InboundCourse:F0}, cross-track at fix passage {run.CrossTrackAtPassageNm:F3} nm, "
                + $"settled track error {run.SettledTrackErrorDeg:F1} deg, crab {run.SettledCrabDeg:F1} deg"
        );
        Assert.True(run.SettledCrabDeg >= 3, $"premise: the crosswind crabs the aircraft only {run.SettledCrabDeg:F1} deg");
        Assert.True(
            Math.Abs(run.CrossTrackAtPassageNm) <= CrosswindCrossTrackAtPassageToleranceNm,
            $"{run.CrossTrackAtPassageNm:F3} nm off the inbound course at fix passage"
        );
        Assert.True(
            run.SettledTrackErrorDeg <= CrosswindTrackToleranceDeg,
            $"settled inbound track {run.SettledTrackErrorDeg:F1} deg off the inbound course"
        );
    }

    [Fact]
    public void FixEndTurn_StartsAtFixPassage()
    {
        HoldRun run = FlyHold(weather: null, magneticInbound: 184, approachTrueDeg: 197);

        _output.WriteLine($"first turn outbound from the inbound leg {run.FirstTurnAlongCourseNm:F2} nm along course from the fix");
        Assert.InRange(run.FirstTurnAlongCourseNm, 0, 0.1);
    }

    /// <summary>An inbound course of 000 true: the course and track arithmetic wraps through north.</summary>
    [Fact]
    public void InboundCourseThroughNorth_SettledInboundTrack_IsTheInboundCourse()
    {
        HoldRun run = FlyHold(weather: null, NorthMagneticInbound, approachTrueDeg: 0);

        _output.WriteLine(
            $"inbound course {run.InboundCourse:F0}, cross-track at fix passage {run.CrossTrackAtPassageNm:F3} nm, "
                + $"settled track error {run.SettledTrackErrorDeg:F1} deg"
        );
        Assert.True((run.InboundCourse <= 2) || (run.InboundCourse >= 358), $"premise: inbound course {run.InboundCourse:F0} is not near north");
        Assert.True(
            Math.Abs(run.CrossTrackAtPassageNm) <= CrossTrackAtPassageToleranceNm,
            $"{run.CrossTrackAtPassageNm:F3} nm off the inbound course at fix passage"
        );
        Assert.True(
            run.SettledTrackErrorDeg <= NoWindTrackToleranceDeg,
            $"settled inbound track {run.SettledTrackErrorDeg:F1} deg off the inbound course"
        );
    }

    /// <summary>
    /// A 2 nm leg at FL250 (the A320 holds at 220 KIAS, a turn radius of about 2 nm) is shorter than the turn diameter, so
    /// the turn inbound can roll out abeam or past the fix, well off the inbound course. Fix passage needs the aircraft near
    /// the course too: it closes on the course line first and hands over within a turn radius of it, rather than counting
    /// the abeam roll-out as passage and orbiting beside the fix.
    /// </summary>
    [Fact]
    public void ShortDistanceLegAtFl250_HandsOverOnlyNearTheInboundCourse()
    {
        SimulationEngine engine = BuildEngine();
        LatLon fix = FixPosition(Fix);
        AircraftState ac = AddAirborne(engine, new AirborneStart(fix, AltitudeFt: 25_000, Ias: 265));
        ac.Targets.AssignedAltitude = 25_000;
        Assert.True(engine.SendCommand(ac.Callsign, $"HOLDP {Fix} 184 2 R").Success);
        HoldingPatternPhase phase = Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);
        var course = new TrueHeading(phase.InboundCourse);

        var handovers = new List<(double CrossTrackNm, double AlongNm, double RadiusNm)>();
        HoldingPatternPhase.HoldState previous = phase.State;
        for (int second = 0; (second < 2_400) && (handovers.Count < 3); second++)
        {
            engine.TickOneSecond();
            if ((previous == HoldingPatternPhase.HoldState.Inbound) && (phase.State != HoldingPatternPhase.HoldState.Inbound))
            {
                double radiusNm = FlightPhysics.FixPassageCrossTrackLimitNm(ac);
                handovers.Add(
                    (GeoMath.SignedCrossTrackDistanceNm(ac.Position, fix, course), GeoMath.AlongTrackDistanceNm(ac.Position, fix, course), radiusNm)
                );
            }

            previous = phase.State;
        }

        foreach ((double crossTrackNm, double alongNm, double radiusNm) in handovers)
        {
            _output.WriteLine($"handover {crossTrackNm:F2} nm off the course, {alongNm:F2} nm along it, turn radius {radiusNm:F2} nm");
        }

        Assert.Equal(3, handovers.Count);
        Assert.All(handovers, h => Assert.True(Math.Abs(h.CrossTrackNm) <= h.RadiusNm, $"handed over {h.CrossTrackNm:F2} nm off the course"));
    }

    /// <summary>
    /// Fix passage needs the aircraft past the fix along the course and within a turn radius of the course line
    /// (<see cref="FlightPhysics.PassedFixAlongCourse"/>). An aircraft already past the fix when the inbound leg starts, but
    /// a turn diameter off the course, has not passed it: the course-to-fix steering closes on the course line beyond the
    /// fix, and it passes once within the radius.
    /// </summary>
    [Theory]
    [InlineData(1.0, 0.0, true)]
    [InlineData(-1.0, 0.0, false)]
    [InlineData(0.5, 0.4, true)]
    [InlineData(0.5, 2.0, false)]
    [InlineData(3.0, -2.0, false)]
    public void PassedFixAlongCourse_NeedsTheCourseLineWithinATurnRadius(double alongNm, double radiiOffCourse, bool passed)
    {
        LatLon fix = FixPosition(Fix);
        var course = new TrueHeading(201);
        var ac = new AircraftState
        {
            Callsign = "HIC02",
            AircraftType = Type,
            Altitude = 25_000,
            IndicatedAirspeed = 220,
            IsOnGround = false,
        };
        double radiusNm = FlightPhysics.FixPassageCrossTrackLimitNm(ac);
        LatLon along = GeoMath.ProjectPoint(fix, alongNm >= 0 ? course : new TrueHeading(course.Degrees + 180), Math.Abs(alongNm));
        ac.Position = GeoMath.ProjectPoint(along, new TrueHeading(course.Degrees + 90), radiiOffCourse * radiusNm);

        Assert.True(radiusNm > 1.0, $"premise: a {radiusNm:F2} nm turn radius at 220 KIAS at FL250");
        Assert.Equal(passed, FlightPhysics.PassedFixAlongCourse(ac, fix, course));
    }

    private sealed record HoldRun(
        double InboundCourse,
        double SettledTrackErrorDeg,
        double SettledCrabDeg,
        double FirstTurnAlongCourseNm,
        double CrossTrackAtPassageNm
    );

    /// <summary>
    /// Flies a HOLDP at OAK (<paramref name="magneticInbound"/> inbound, 1-minute legs, right turns) entered direct, until the
    /// second inbound leg ends. Returns the largest track error and crab over the last <see cref="SettledSeconds"/> of that
    /// second leg, the cross-track where that second leg handed over (the values the tests assert), and where along the
    /// inbound course the first inbound leg handed over to the turn outbound (negative: short of the fix).
    /// </summary>
    private static HoldRun FlyHold(WeatherProfile? weather, int magneticInbound, double approachTrueDeg)
    {
        SimulationEngine engine = BuildEngine();
        engine.World.Weather = weather;
        LatLon fix = FixPosition(Fix);
        AircraftState ac = AddAirborne(engine, new AirborneStart(fix, approachTrueDeg));
        Assert.True(engine.SendCommand(ac.Callsign, $"HOLDP {Fix} {magneticInbound:D3} 1M R").Success);
        HoldingPatternPhase phase = Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);
        var course = new TrueHeading(phase.InboundCourse);

        var lastTrackErrors = new Queue<double>();
        var lastCrabs = new Queue<double>();
        double? firstTurnAlongNm = null;
        double crossTrackAtPassageNm = double.NaN;
        int inboundLegsEnded = 0;
        HoldingPatternPhase.HoldState previous = phase.State;
        for (int second = 0; (second < 1_200) && (inboundLegsEnded < 2); second++)
        {
            engine.TickOneSecond();
            HoldingPatternPhase.HoldState state = phase.State;
            if (state == HoldingPatternPhase.HoldState.Inbound)
            {
                Remember(lastTrackErrors, Math.Abs(SignedDiff(ac.TrueTrack.Degrees, course.Degrees)));
                Remember(lastCrabs, Math.Abs(SignedDiff(ac.TrueHeading.Degrees, ac.TrueTrack.Degrees)));
            }
            else if (previous == HoldingPatternPhase.HoldState.Inbound)
            {
                inboundLegsEnded++;
                firstTurnAlongNm ??= GeoMath.AlongTrackDistanceNm(ac.Position, fix, course);
                crossTrackAtPassageNm = GeoMath.SignedCrossTrackDistanceNm(ac.Position, fix, course);
                if (inboundLegsEnded < 2)
                {
                    lastTrackErrors.Clear();
                    lastCrabs.Clear();
                }
            }

            previous = state;
        }

        Assert.True(inboundLegsEnded >= 2, $"only {inboundLegsEnded} inbound legs flown");
        return new HoldRun(phase.InboundCourse, lastTrackErrors.Max(), lastCrabs.Min(), firstTurnAlongNm ?? double.NaN, crossTrackAtPassageNm);
    }

    private static void Remember(Queue<double> window, double value)
    {
        window.Enqueue(value);
        if (window.Count > SettledSeconds)
        {
            window.Dequeue();
        }
    }

    private static double SignedDiff(double a, double b) => ((((a - b) % 360) + 540) % 360) - 180;

    internal static LatLon FixPosition(string fixName)
    {
        (double Lat, double Lon) position = Assert.IsType<(double Lat, double Lon)>(NavigationDatabase.Instance.GetFixPosition(fixName));
        return new LatLon(position.Lat, position.Lon);
    }

    /// <summary>
    /// Where an airborne A320 starts: <see cref="DistanceNm"/> out from <see cref="Fix"/> on the reciprocal of
    /// <see cref="HeadingTrueDeg"/>, flying that heading toward the fix.
    /// </summary>
    internal sealed record AirborneStart(
        LatLon Fix,
        double HeadingTrueDeg = 197,
        double AltitudeFt = AltitudeFt,
        double Ias = 210,
        double DistanceNm = 10
    );

    /// <summary>An A320 out on the outbound side, heading about the inbound course, so the hold is entered direct.</summary>
    internal static AircraftState AddAirborne(SimulationEngine engine, AirborneStart start)
    {
        var heading = new TrueHeading(start.HeadingTrueDeg);
        var ac = new AircraftState
        {
            Callsign = "HIC01",
            AircraftType = Type,
            Position = GeoMath.ProjectPoint(start.Fix, new TrueHeading(start.HeadingTrueDeg + 180), start.DistanceNm),
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = start.AltitudeFt,
            IndicatedAirspeed = start.Ias,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                HasFlightPlan = true,
                Departure = "OAK",
                Destination = "MEM",
            },
        };
        ac.Targets.TargetAltitude = start.AltitudeFt;
        engine.World.AddAircraft(ac);
        return ac;
    }

    internal static SimulationEngine BuildEngine()
    {
        var groundData = new TestAirportGroundData();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "t",
                ScenarioName = "t",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
            },
        };
        engine.World.GroundLayout = groundData.GetLayout("OAK");
        engine.World.ReactionDelayRng = new SerializableRandom(42);
        return engine;
    }
}
