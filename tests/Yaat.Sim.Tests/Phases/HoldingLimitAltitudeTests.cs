using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Phases;

/// <summary>
/// YAAT-3590, AIM 5-3-8.j.8(a)(3): the maximum holding airspeed is the one for the lower of the present altitude and the
/// altitude the aircraft will hold at, "especially critical when climbing or descending to a holding pattern altitude
/// where time and speed restrictions are different than at the present aircraft altitude". The limit is the AIM 5-3-8.j
/// table (200 KIAS to 6,000 ft, 230 KIAS 6,001-14,000 ft, 265 KIAS above) at
/// <see cref="AircraftPerformance.HoldingLimitAltitudeFt"/>, which the hold, the clearance-limit slowdown and the drawn
/// racetrack all read.
/// </summary>
public sealed class HoldingLimitAltitudeTests
{
    private const string Fix = "SUNOL";
    private const string Type = HoldingInboundCourseTests.Type;

    private readonly ITestOutputHelper _output;

    public HoldingLimitAltitudeTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData(15_000, 12_000, 230)]
    [InlineData(14_000, 12_000, 230)]
    [InlineData(14_500, 10_000, 230)]
    [InlineData(7_000, 5_000, 200)]
    [InlineData(16_000, 16_000, 265)]
    [InlineData(14_000, 14_000, 230)]
    [InlineData(14_001, 14_001, 265)]
    [InlineData(6_000, 6_000, 200)]
    [InlineData(6_001, 6_001, 230)]
    [InlineData(5_000, 8_000, 200)]
    [InlineData(16_000, null, 265)]
    public void HoldingSpeed_IsTheLimitForTheLowerOfPresentAndHoldAltitude(int presentFt, int? assignedFt, int expectedKts)
    {
        AircraftState ac = Airborne(presentFt, assignedFt);
        double limitAltitudeFt = AircraftPerformance.HoldingLimitAltitudeFt(ac, null);

        Assert.Equal(expectedKts, CategoryPerformance.MaxHoldingSpeed(limitAltitudeFt));
        Assert.Equal(Math.Min(expectedKts, ProfileHoldingKts()), LimitKts(ac, holdAltitudeFt: null));
    }

    /// <summary>A hold-in-lieu's own altitude is the altitude it holds at, ahead of the assigned altitude.</summary>
    [Fact]
    public void HoldInLieuAltitudeBelowTheAssigned_LimitsAtTheHoldInLieuAltitude() =>
        Assert.Equal(Math.Min(200, ProfileHoldingKts()), LimitKts(Airborne(8_000, 8_000), holdAltitudeFt: 5_000));

    /// <summary>
    /// A controller's altitude held until established outranks the hold-in-lieu altitude (AIM 4-4-10.a), so the aircraft
    /// holds at the controller's altitude and the limit is that altitude's: 230 KIAS at 8,000 ft, not the 200 KIAS of the
    /// 5,000 ft hold-in-lieu altitude it is not flying.
    /// </summary>
    [Fact]
    public void HoldInLieuUnderAHeldControllerAltitude_LimitsAtTheControllerAltitude()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        LatLon fix = HoldingInboundCourseTests.FixPosition(Fix);
        AircraftState ac = HoldingInboundCourseTests.AddAirborne(
            engine,
            new HoldingInboundCourseTests.AirborneStart(fix, HeadingTrueDeg: 184, AltitudeFt: 8_000, Ias: 250, DistanceNm: 5)
        );
        ac.Targets.AssignedAltitude = 8_000;
        ac.Phases = new PhaseList
        {
            ActiveApproach = new ApproachClearance
            {
                TransitionName = null,
                ApproachId = "R12L",
                AirportCode = "SJC",
                RunwayId = "12L",
                FinalApproachCourse = new TrueHeading(125),
                AltitudeHeldUntilEstablished = true,
            },
        };
        ac.Phases.Add(
            new HoldingPatternPhase
            {
                FixName = Fix,
                FixLat = fix.Lat,
                FixLon = fix.Lon,
                InboundCourse = 184,
                LegLength = 1.0,
                IsMinuteBased = true,
                Direction = TurnDirection.Right,
                IsHoldInLieu = true,
                HoldAltitudeFt = 5_000,
            }
        );
        Assert.NotEqual(AircraftPerformance.HoldingSpeed(Type, 8_000), AircraftPerformance.HoldingSpeed(Type, 5_000));

        engine.TickOneSecond();
        engine.TickOneSecond();

        Assert.Equal(AircraftPerformance.HoldingSpeed(Type, 8_000), ac.Targets.TargetSpeed);
    }

    /// <summary>
    /// The clearance-limit slowdown (AIM 5-3-8.a.4) reads the same limit: descending from 8,000 ft to 5,000 ft toward the
    /// clearance limit, the target speed is the holding speed of the 200 KIAS band it will hold in, not the one of 8,000 ft.
    /// </summary>
    [Fact]
    public void ClearanceLimitSlowdownDescendingTo5000_TargetsThe200BandSpeed()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        LatLon fix = HoldingInboundCourseTests.FixPosition(Fix);
        AircraftState ac = HoldingInboundCourseTests.AddAirborne(
            engine,
            new HoldingInboundCourseTests.AirborneStart(fix, HeadingTrueDeg: 184, AltitudeFt: 8_000, Ias: 250, DistanceNm: 8)
        );
        ac.Targets.AssignedAltitude = 5_000;
        ac.Targets.TargetAltitude = 5_000;
        ac.Targets.NavigationRoute.Add(
            new NavigationTarget
            {
                Name = Fix,
                Position = fix,
                IsClearanceLimitDirect = true,
            }
        );

        for (int second = 0; (second < 30) && (ac.Targets.TargetSpeed is null); second++)
        {
            engine.TickOneSecond();
        }

        _output.WriteLine($"target speed {ac.Targets.TargetSpeed} at {ac.Altitude:F0} ft");
        Assert.True(ac.Altitude > 6_000, $"premise: the slowdown started at {ac.Altitude:F0} ft, above the 200 KIAS band");
        Assert.NotEqual(AircraftPerformance.HoldingSpeed(Type, ac.Altitude), AircraftPerformance.HoldingSpeed(Type, 5_000));
        Assert.Equal(AircraftPerformance.HoldingSpeed(Type, 5_000), ac.Targets.TargetSpeed);
    }

    /// <summary>
    /// A Mach descent from FL310 to a hold at 10,000 ft: the reduction starts 3 minutes from the fix (AIM 5-3-8.d) with the
    /// 230 KIAS limit of the hold altitude, not the 265 KIAS one of the altitude the aircraft is passing, and the aircraft
    /// crosses the fix at or below 230 KIAS.
    /// </summary>
    [Fact]
    public void MachFromFl310ToAHoldAt10000_CrossesTheFixAtOrBelow230()
    {
        SimulationEngine engine = HoldingInboundCourseTests.BuildEngine();
        LatLon fix = HoldingInboundCourseTests.FixPosition(Fix);
        AircraftState ac = HoldingInboundCourseTests.AddAirborne(
            engine,
            new HoldingInboundCourseTests.AirborneStart(
                fix,
                HeadingTrueDeg: 184,
                AltitudeFt: 31_000,
                Ias: WindInterpolator.MachToIas(0.78, 31_000),
                DistanceNm: 60
            )
        );
        Assert.True(engine.SendCommand(ac.Callsign, "MACH .78").Success);
        Assert.True(engine.SendCommand(ac.Callsign, "DM 100").Success);
        Assert.True(engine.SendCommand(ac.Callsign, $"HOLDP {Fix} 184 R").Success);
        HoldingPatternPhase phase = Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);

        double limitAltitudeFt = -1;
        double altitudeAtTrigger = -1;
        for (int second = 0; (second < 1_800) && (limitAltitudeFt < 0); second++)
        {
            engine.TickOneSecond();
            if (ac.Targets.TargetMach is null)
            {
                altitudeAtTrigger = ac.Altitude;
                limitAltitudeFt = AircraftPerformance.HoldingLimitAltitudeFt(ac, null);
            }
        }

        double limitAtTrigger = AircraftPerformance.HoldingSpeed(Type, limitAltitudeFt);

        double ias = -1;
        for (int second = 0; second < 1_800; second++)
        {
            engine.TickOneSecond();
            if (phase.State != HoldingPatternPhase.HoldState.NavigatingToFix)
            {
                ias = ac.IndicatedAirspeed;
                break;
            }
        }

        _output.WriteLine($"reduction at {altitudeAtTrigger:F0} ft with a {limitAtTrigger:F0} KIAS limit; {ias:F0} KIAS at the fix");
        Assert.True(altitudeAtTrigger > 14_000, $"premise: the reduction started at {altitudeAtTrigger:F0} ft, inside the 230 KIAS band");
        Assert.Equal(230, CategoryPerformance.MaxHoldingSpeed(limitAltitudeFt));
        Assert.Equal(Math.Min(230, ProfileHoldingKts()), limitAtTrigger);
        Assert.True(ias > 0, $"the aircraft never reached {Fix}");
        Assert.True(ias <= limitAtTrigger + 2, $"crossed the fix at {ias:F0} KIAS, above {limitAtTrigger:F0}");
    }

    private static AircraftState Airborne(double presentFt, double? assignedFt)
    {
        var ac = new AircraftState
        {
            Callsign = "HLA00",
            AircraftType = Type,
            Altitude = presentFt,
            IsOnGround = false,
        };
        ac.Targets.AssignedAltitude = assignedFt;
        ac.Targets.TargetAltitude = assignedFt;
        return ac;
    }

    /// <summary>
    /// The type's own holding speed, which the AIM 5-3-8.j maximum caps (<see cref="AircraftPerformance.HoldingSpeed"/>):
    /// every real profile holds at or below 220 KIAS, so the 230 and 265 KIAS bands show through the AIM table and the
    /// production speed is the lower of the two.
    /// </summary>
    private static double ProfileHoldingKts() => Assert.IsType<AircraftProfile>(AircraftProfileDatabase.Get(Type)).HoldingSpeed;

    /// <summary>The holding speed the production call gives (<see cref="AircraftPerformance.HoldingSpeed"/>) at the limit altitude.</summary>
    private static double LimitKts(AircraftState ac, double? holdAltitudeFt) =>
        AircraftPerformance.HoldingSpeed(Type, AircraftPerformance.HoldingLimitAltitudeFt(ac, holdAltitudeFt));
}
