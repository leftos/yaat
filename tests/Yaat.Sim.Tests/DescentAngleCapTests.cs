using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Tests;

/// <summary>
/// The descent-angle caps, measured on true airspeed at all altitudes: the unconstrained profile descent flies
/// no steeper than the normal angle (jet 4 deg, turboprop 5, piston 4), and the planners' catch-up rates no steeper than
/// the max angle (jet 6 deg, turboprop 7, piston 6) nor twice the standard rate. Helicopters, expedite and phase-commanded
/// rates are exempt, and so are the final approach and landing phases' profile-rate segments; the normal-angle cap never
/// goes below 500 fpm. Each cap is tan(angle) x TAS x (GeoMath.FeetPerNm / 60) fpm, TAS from <see cref="WindInterpolator.IasToTas"/> at the
/// tick's starting IAS and altitude (the vertical rate is judged before the tick moves either).
/// </summary>
public sealed class DescentAngleCapTests
{
    private const string FixName = "SANGO";
    private const double FpmPerKt = GeoMath.FeetPerNm / 60.0;

    public DescentAngleCapTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>
    /// An airborne aircraft <paramref name="distanceNm"/> from SANGO flying toward it at <paramref name="altitudeFt"/> and
    /// <paramref name="ias"/>, cleared to <paramref name="clearedFt"/>. With a <paramref name="restriction"/> SANGO carries it
    /// as a controller's crossing; without one the route is empty and the descent is unconstrained.
    /// </summary>
    private static AircraftState MakeAircraft(
        string type,
        double altitudeFt,
        double ias,
        double clearedFt,
        (double DistanceNm, CifpAltitudeRestriction? Restriction) fix
    )
    {
        (double Lat, double Lon)? sango = NavigationDatabase.Instance.GetFixPosition(FixName);
        Assert.NotNull(sango);
        var fixPosition = new LatLon(sango.Value.Lat, sango.Value.Lon);
        LatLon start = GeoMath.ProjectPoint(fixPosition, new TrueHeading(20), fix.DistanceNm);
        var inbound = new TrueHeading(GeoMath.BearingTo(start, fixPosition));

        var aircraft = new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = type,
            Position = start,
            TrueHeading = inbound,
            TrueTrack = inbound,
            Altitude = altitudeFt,
            IndicatedAirspeed = ias,
            IsOnGround = false,
        };

        aircraft.Targets.TargetTrueHeading = inbound;
        aircraft.Targets.TargetAltitude = clearedFt;
        aircraft.Targets.AssignedAltitude = clearedFt;
        if (fix.Restriction is { } restriction)
        {
            CifpAltitudeRestriction atc = restriction with { Source = CifpAltitudeRestrictionSource.Atc };
            aircraft.Targets.NavigationRoute.Add(
                new NavigationTarget
                {
                    Name = FixName,
                    Position = fixPosition,
                    AltitudeRestriction = atc,
                }
            );
        }

        return aircraft;
    }

    private static AircraftState MakeUnconstrained(string type, double altitudeFt, double ias, double clearedFt) =>
        MakeAircraft(type, altitudeFt, ias, clearedFt, (40, null));

    private static AircraftState MakeCrossing(string type, double altitudeFt, double ias, double distanceNm, CifpAltitudeRestriction restriction) =>
        MakeAircraft(type, altitudeFt, ias, restriction.Altitude1Ft, (distanceNm, restriction));

    private static double CapFpm(double angleDeg, double ias, double altitudeFt) =>
        Math.Tan(angleDeg * Math.PI / 180.0) * WindInterpolator.IasToTas(ias, altitudeFt) * FpmPerKt;

    private static double ProfileRate(string type, double altitudeFt) =>
        AircraftPerformance.DescentRate(type, AircraftCategorization.Categorize(type), altitudeFt);

    private static double FlownRate(AircraftState aircraft)
    {
        FlightPhysics.Update(aircraft, 1.0);
        return Math.Abs(aircraft.VerticalSpeed);
    }

    private static double PlannedRate(AircraftState aircraft)
    {
        FlightPhysics.Update(aircraft, 1.0);
        Assert.NotNull(aircraft.Targets.PlannedVerticalRate);
        return Math.Abs(aircraft.Targets.PlannedVerticalRate.Value);
    }

    /// <summary>Row 1: A319 at 9,000 ft, 250 KIAS (about 285 KTAS): 4 deg is about 2,020 fpm, not the profile's 3,300.</summary>
    [Fact]
    public void UnconstrainedJetDescent_FliesNoSteeperThanFourDegrees()
    {
        AircraftState aircraft = MakeUnconstrained("A319", 9000, 250, 3000);
        double cap = CapFpm(4, 250, 9000);
        Assert.True(cap < ProfileRate("A319", 9000), $"premise: the 4 deg rate {cap:F0} is below the profile rate");

        Assert.Equal(cap, FlownRate(aircraft), 6);
    }

    /// <summary>
    /// Row 2: A319 at FL350 at its cruise IAS (270 KIAS, about 460 KTAS): 4 deg is about 3,260 fpm, above the profile's
    /// 1,345 fpm, so the profile rate is flown.
    /// </summary>
    [Fact]
    public void CruiseAltitudeJetDescent_KeepsTheGentlerProfileRate()
    {
        AircraftState aircraft = MakeUnconstrained("A319", 35000, 270, 25000);
        double profile = ProfileRate("A319", 35000);
        Assert.True(profile < CapFpm(4, 270, 35000), $"premise: the profile rate {profile:F0} is below the 4 deg rate");

        Assert.Equal(profile, FlownRate(aircraft), 6);
    }

    /// <summary>
    /// Row 3: A319 at 9,000 ft, 210 KIAS, cleared to cross SANGO 3 NM ahead at 5,000: it needs about 4,700 fpm; the plan
    /// stays within 6 deg (about 2,550 fpm) and twice the standard rate.
    /// </summary>
    [Fact]
    public void TightCrossingBelowTenThousand_PlansNoSteeperThanSixDegrees()
    {
        AircraftState aircraft = MakeCrossing("A319", 9000, 210, 3, new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 5000));
        double cap = CapFpm(6, 210, 9000);

        double planned = PlannedRate(aircraft);

        Assert.True(planned > 0, "the crossing must plan a descent");
        Assert.Equal(cap, planned, 6);
        Assert.True(planned <= (2 * ProfileRate("A319", 9000)) + 1e-6, $"planned {planned:F0} fpm is over twice the standard rate");
    }

    /// <summary>Row 4: AT72 (turboprop) at 5,000 ft, 130 KIAS: 5 deg (about 1,240 fpm) caps its 1,500 fpm profile.</summary>
    [Fact]
    public void UnconstrainedTurbopropDescent_FliesNoSteeperThanFiveDegrees()
    {
        Assert.Equal(AircraftCategory.Turboprop, AircraftCategorization.Categorize("AT72"));
        AircraftState aircraft = MakeUnconstrained("AT72", 5000, 130, 2000);
        double cap = CapFpm(5, 130, 5000);
        Assert.True(cap < ProfileRate("AT72", 5000), $"premise: the 5 deg rate {cap:F0} is below the profile rate");

        Assert.Equal(cap, FlownRate(aircraft), 6);
    }

    /// <summary>Row 4: AT72 at 5,000 ft, 150 KIAS, crossing SANGO 2 NM ahead at 2,000: 7 deg (about 2,000 fpm) caps the plan.</summary>
    [Fact]
    public void TightTurbopropCrossing_PlansNoSteeperThanSevenDegrees()
    {
        AircraftState aircraft = MakeCrossing("AT72", 5000, 150, 2, new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 2000));
        double cap = CapFpm(7, 150, 5000);
        Assert.True(cap < 2 * ProfileRate("AT72", 5000), $"premise: the 7 deg rate {cap:F0} is below twice the standard rate");

        Assert.Equal(cap, PlannedRate(aircraft), 6);
    }

    /// <summary>
    /// Row 4: C172 (piston) at 5,000 ft, 60 KIAS: 4 deg is about 458 fpm, below the 500 fpm floor of the normal-angle cap
    /// (AIM 4-4-10.d), so it descends at 500 fpm.
    /// </summary>
    [Fact]
    public void SlowPistonDescent_IsFlooredAtFiveHundredFpm()
    {
        Assert.Equal(AircraftCategory.Piston, AircraftCategorization.Categorize("C172"));
        AircraftState aircraft = MakeUnconstrained("C172", 5000, 60, 2000);
        Assert.True(CapFpm(4, 60, 5000) < 500, "premise: the 4 deg rate is below 500 fpm");

        Assert.Equal(500, FlownRate(aircraft), 6);
    }

    /// <summary>A B738 holding at 9,000 ft, 250 KIAS, descending to 5,000 flies the 4 deg rate (about 2,015 fpm).</summary>
    [Fact]
    public void HoldingPatternDescent_FliesNoSteeperThanFourDegrees()
    {
        AircraftState aircraft = MakeUnconstrained("B738", 9000, 250, 5000);
        LatLon fix = aircraft.Position;
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(
            new HoldingPatternPhase
            {
                FixName = FixName,
                FixLat = fix.Lat,
                FixLon = fix.Lon,
                InboundCourse = 200,
                LegLength = 1.0,
                IsMinuteBased = true,
                Direction = TurnDirection.Right,
            }
        );
        Assert.IsType<HoldingPatternPhase>(aircraft.Phases.CurrentPhase);
        Assert.True(CapFpm(4, 250, 9000) < ProfileRate("B738", 9000), "premise: the 4 deg rate is below the profile rate");

        Assert.Equal(CapFpm(4, 250, 9000), FlownRate(aircraft), 6);
    }

    /// <summary>A B738 intercepting a course at 9,000 ft, 250 KIAS, descending to 5,000 flies the 4 deg rate.</summary>
    [Fact]
    public void InterceptCourseDescent_FliesNoSteeperThanFourDegrees()
    {
        AircraftState aircraft = MakeUnconstrained("B738", 9000, 250, 5000);
        LatLon threshold = GeoMath.ProjectPoint(aircraft.Position, new TrueHeading(200), 20);
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(
            new InterceptCoursePhase
            {
                FinalApproachCourse = new TrueHeading(280),
                ThresholdLat = threshold.Lat,
                ThresholdLon = threshold.Lon,
                AssignedInterceptHeading = null,
            }
        );
        Assert.IsType<InterceptCoursePhase>(aircraft.Phases.CurrentPhase);

        Assert.Equal(CapFpm(4, 250, 9000), FlownRate(aircraft), 6);
    }

    /// <summary>
    /// A B738 in the final approach phase at 9,000 ft, 250 KIAS with no commanded rate flies its uncapped profile rate
    /// (3,300 fpm): the final approach and landing phases' profile-rate segments are their own.
    /// </summary>
    [Fact]
    public void FinalApproachProfileDescent_IsNotCapped()
    {
        AircraftState aircraft = MakeUnconstrained("B738", 9000, 250, 5000);
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(new FinalApproachPhase { SkipInterceptCheck = true });
        Assert.IsType<FinalApproachPhase>(aircraft.Phases.CurrentPhase);
        double profile = ProfileRate("B738", 9000);
        Assert.True(CapFpm(4, 250, 9000) < profile, "premise: a 4 deg cap would bind");

        Assert.Equal(profile, FlownRate(aircraft), 6);
    }

    /// <summary>
    /// A B738 in the landing phase at 9,000 ft, 250 KIAS with no commanded rate flies its uncapped profile rate (3,300 fpm):
    /// the landing phase's profile-rate segments (the flare) are its own.
    /// </summary>
    [Fact]
    public void LandingProfileDescent_IsNotCapped()
    {
        AircraftState aircraft = MakeUnconstrained("B738", 9000, 250, 5000);
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(new LandingPhase());
        Assert.IsType<LandingPhase>(aircraft.Phases.CurrentPhase);
        double profile = ProfileRate("B738", 9000);
        Assert.True(CapFpm(4, 250, 9000) < profile, "premise: a 4 deg cap would bind");

        Assert.Equal(profile, FlownRate(aircraft), 6);
    }

    /// <summary>Row 4: C172 at 5,000 ft, 60 KIAS, crossing SANGO 1 NM ahead at 2,000: 6 deg (about 690 fpm) caps the plan.</summary>
    [Fact]
    public void TightPistonCrossing_PlansNoSteeperThanSixDegrees()
    {
        AircraftState aircraft = MakeCrossing("C172", 5000, 60, 1, new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 2000));
        double cap = CapFpm(6, 60, 5000);
        Assert.True(cap < 2 * ProfileRate("C172", 5000), $"premise: the 6 deg rate {cap:F0} is below twice the standard rate");

        Assert.Equal(cap, PlannedRate(aircraft), 6);
    }

    /// <summary>Row 5: H60 at 3,000 ft, 60 KIAS flies its 1,000 fpm profile, though 4 deg would be about 450 fpm.</summary>
    [Fact]
    public void HelicopterDescent_IsNotCapped()
    {
        Assert.Equal(AircraftCategory.Helicopter, AircraftCategorization.Categorize("H60"));
        AircraftState aircraft = MakeUnconstrained("H60", 3000, 60, 1000);
        double profile = ProfileRate("H60", 3000);
        Assert.True(CapFpm(4, 60, 3000) < profile, "premise: a 4 deg cap would bind");

        Assert.Equal(profile, FlownRate(aircraft), 6);
    }

    /// <summary>Row 6: an expedited A319 at 9,000 ft, 250 KIAS flies the expedite scaling of its uncapped profile rate.</summary>
    [Fact]
    public void ExpeditedDescent_IsNotCapped()
    {
        AircraftState aircraft = MakeUnconstrained("A319", 9000, 250, 3000);
        aircraft.Procedure.IsExpediting = true;

        double expected = CategoryPerformance.ExpediteVerticalRate(AircraftCategory.Jet, ProfileRate("A319", 9000), climbing: false);
        Assert.Equal(expected, FlownRate(aircraft), 6);
    }

    /// <summary>
    /// Row 7: a phase-commanded rate (what a glidepath or final-approach phase sets as the desired vertical rate) is flown
    /// verbatim: 3,500 fpm at 250 KIAS, steeper than 6 deg (about 3,020 fpm).
    /// </summary>
    [Fact]
    public void PhaseCommandedDescent_IsNotCapped()
    {
        AircraftState aircraft = MakeUnconstrained("A319", 9000, 250, 3000);
        aircraft.Targets.DesiredVerticalRate = -3500;
        Assert.True(CapFpm(6, 250, 9000) < 3500, "premise: the commanded rate is steeper than either cap");

        Assert.Equal(3500, FlownRate(aircraft), 6);
    }

    /// <summary>
    /// Row 8: A319 at 9,500 ft, 210 KIAS, cleared to 5,000 with "at or below 8,000" at SANGO 30 NM ahead: the unhurried
    /// crossing is floored at the lower of the standard rate (3,400 fpm) and the 4 deg rate (about 1,710 fpm), not the
    /// 6 deg catch-up ceiling (about 2,570 fpm).
    /// </summary>
    [Fact]
    public void BoundCrossingFloor_IsTheNormalAngleRateWhenBelowTheStandardRate()
    {
        var bound = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrBelow, 8000);
        AircraftState aircraft = MakeAircraft("A319", 9500, 210, 5000, (30, bound));
        double normal = CapFpm(4, 210, 9500);
        double max = CapFpm(6, 210, 9500);
        double standard = ProfileRate("A319", 9500);
        Assert.True(normal < max && max < standard, $"premise: 4 deg {normal:F0} < 6 deg {max:F0} < standard {standard:F0}");

        Assert.Equal(normal, PlannedRate(aircraft), 6);
    }
}
