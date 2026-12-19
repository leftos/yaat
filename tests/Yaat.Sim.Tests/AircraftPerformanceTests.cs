using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Faa;

namespace Yaat.Sim.Tests;

public sealed class AircraftPerformanceTests
{
    public AircraftPerformanceTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void ProfileDatabase_LoadsProfiles()
    {
        Assert.True(Yaat.Sim.Data.AircraftProfileDatabase.IsInitialized);
        Assert.True(Yaat.Sim.Data.AircraftProfileDatabase.Count > 100);
    }

    [Fact]
    public void ProfileDatabase_Get_KnownType()
    {
        AircraftProfile? b738 = Yaat.Sim.Data.AircraftProfileDatabase.Get("B738");
        Assert.NotNull(b738);
        Assert.Equal("B738", b738.TypeCode);
        Assert.Equal(3000, b738.ClimbRateInitial);
    }

    [Fact]
    public void ProfileDatabase_Get_CaseInsensitive()
    {
        Assert.NotNull(Yaat.Sim.Data.AircraftProfileDatabase.Get("b738"));
        Assert.NotNull(Yaat.Sim.Data.AircraftProfileDatabase.Get("B738"));
    }

    [Fact]
    public void ProfileDatabase_Get_StripPrefix()
    {
        AircraftProfile? profile = Yaat.Sim.Data.AircraftProfileDatabase.Get("H/B738");
        Assert.NotNull(profile);
        Assert.Equal("B738", profile.TypeCode);
    }

    [Fact]
    public void ProfileDatabase_Get_SiblingFallback_IsSafeUnderParallelAccess()
    {
        Yaat.Sim.Data.AircraftProfileDatabase.ClearSiblingFallbackWarnings();

        Parallel.For(
            0,
            200,
            _ =>
            {
                AircraftProfile? profile = Yaat.Sim.Data.AircraftProfileDatabase.Get("A10");
                Assert.NotNull(profile);
                Assert.Equal("E145", profile.TypeCode);
            }
        );
    }

    [Fact]
    public void ProfileDatabase_Get_UnknownType_ReturnsNull() => Assert.Null(Yaat.Sim.Data.AircraftProfileDatabase.Get("ZZZZ"));

    [Fact]
    public void ProfileDatabase_Get_NullOrEmpty_ReturnsNull()
    {
        Assert.Null(Yaat.Sim.Data.AircraftProfileDatabase.Get(null));
        Assert.Null(Yaat.Sim.Data.AircraftProfileDatabase.Get(""));
    }

    [Fact]
    public void ClimbRate_ProfiledType_UsesAltitudeBands()
    {
        // B738: initial=3000, FL150=2000, FL240=2000, final=1500
        double low = AircraftPerformance.ClimbRate("B738", AircraftCategory.Jet, 5000);
        double mid = AircraftPerformance.ClimbRate("B738", AircraftCategory.Jet, 20000);
        double high = AircraftPerformance.ClimbRate("B738", AircraftCategory.Jet, 35000);

        Assert.True(low > mid, $"Low alt rate ({low}) should exceed mid alt rate ({mid})");
        Assert.True(mid > high, $"Mid alt rate ({mid}) should exceed high alt rate ({high})");
    }

    [Fact]
    public void ClimbRate_UnknownType_FallsBackToCategory()
    {
        double rate = AircraftPerformance.ClimbRate("ZZZZ", AircraftCategory.Jet, 5000);
        Assert.Equal(CategoryPerformance.ClimbRate(AircraftCategory.Jet, 5000), rate);
    }

    [Fact]
    public void DescentRate_ProfiledType_AltitudeAware()
    {
        // B738 per the Eurocontrol source data: approach segment (below FL100) 1500,
        // descent-to-FL100 segment 3500, initial descent at cruise 800. The rate rises
        // from the approach band to its FL100 peak, then falls toward the gentle
        // top-of-descent pushover at the ceiling.
        double high = AircraftPerformance.DescentRate("B738", AircraftCategory.Jet, 30000);
        double mid = AircraftPerformance.DescentRate("B738", AircraftCategory.Jet, 10000);
        double low = AircraftPerformance.DescentRate("B738", AircraftCategory.Jet, 2000);

        Assert.Equal(3500, mid);
        Assert.True(low < mid, $"Low alt rate ({low}) should be less than mid ({mid})");
        Assert.True(high < mid, $"High alt rate ({high}) should be less than the FL100 peak ({mid})");
        Assert.True(high > 800, $"High alt rate ({high}) should exceed the top-of-descent rate (800)");
    }

    [Fact]
    public void DescentRate_AtGroundLevel_ReturnsApproachRate()
    {
        // The approach-segment rate (1500 for the B738) governs near the ground; the
        // 800 fpm initial-descent rate belongs at the top of descent, not the surface.
        double rate = AircraftPerformance.DescentRate("B738", AircraftCategory.Jet, 0);
        Assert.Equal(1500, rate);
    }

    [Fact]
    public void DescentRate_AtCeiling_ReturnsInitialDescentRate()
    {
        AircraftProfile? profile = Yaat.Sim.Data.AircraftProfileDatabase.Get("B738");
        Assert.NotNull(profile);

        double rate = AircraftPerformance.DescentRate("B738", AircraftCategory.Jet, profile.Ceiling);
        Assert.Equal(800, rate);
    }

    [Fact]
    public void DescentRate_ZeroInitialDescentRate_HoldsFl100RateAloft()
    {
        // Piston/turboprop profiles publish 0 for the initial-descent band ("can't reach").
        // The interpolator skips zero anchors, so the FL100 rate holds at altitude and the
        // anchor swap must not change these types.
        AircraftProfile? profile = Yaat.Sim.Data.AircraftProfileDatabase.Get("C172");
        Assert.NotNull(profile);
        Assert.Equal(0, profile.DescentRateInitial);

        Assert.Equal(500, AircraftPerformance.DescentRate("C172", AircraftCategory.Piston, 2000));
        Assert.Equal(500, AircraftPerformance.DescentRate("C172", AircraftCategory.Piston, 12000));
    }

    [Fact]
    public void DescentRate_UnknownType_FallsBackToCategory()
    {
        double rate = AircraftPerformance.DescentRate("ZZZZ", AircraftCategory.Jet, 20000);
        Assert.Equal(CategoryPerformance.DescentRate(AircraftCategory.Jet), rate);
    }

    [Fact]
    public void MachConversion_HighAltitude_ReturnsReasonableIas()
    {
        // B738 climbSpeedFinal = 0.78 (Mach)
        double ias = AircraftPerformance.ResolveSpeed(0.78, 35000);
        // Mach 0.78 at FL350 should be roughly 250-270 KIAS
        Assert.InRange(ias, 230, 290);
    }

    [Fact]
    public void MachConversion_KiasValue_ReturnedAsIs()
    {
        double speed = AircraftPerformance.ResolveSpeed(290, 20000);
        Assert.Equal(290, speed);
    }

    [Fact]
    public void DefaultSpeed_Climbing_UsesClimbSchedule()
    {
        double speed = AircraftPerformance.DefaultSpeed("B738", AircraftCategory.Jet, 20000, 35000);
        double climbSpeed = AircraftPerformance.ClimbSpeed("B738", AircraftCategory.Jet, 20000);
        Assert.Equal(climbSpeed, speed);
    }

    [Fact]
    public void DefaultSpeed_Descending_UsesDescentSchedule()
    {
        double speed = AircraftPerformance.DefaultSpeed("B738", AircraftCategory.Jet, 20000, 5000);
        double descentSpeed = AircraftPerformance.DescentSpeed("B738", AircraftCategory.Jet, 20000);
        Assert.Equal(descentSpeed, speed);
    }

    [Fact]
    public void DefaultSpeed_Level_UsesCruise()
    {
        // B738 profile cruise = 460 KTAS at cruiseAltitude=34800 ft → ~272 KIAS.
        // DefaultSpeed must return KIAS — every caller assigns the result to IndicatedAirspeed.
        double speed = AircraftPerformance.DefaultSpeed("B738", AircraftCategory.Jet, 35000, null);
        Assert.True(speed is > 240 and < 300, $"B738 at FL350 in level cruise should resolve to ~272 KIAS, got {speed:F1}");
    }

    [Fact]
    public void DefaultSpeed_Level_ConstantAcrossAltitudes()
    {
        // Cruise IAS comes from TasToIas(cruiseSpeed, cruiseAltitude) — the reference altitude
        // is intrinsic to the profile, so the result is altitude-independent (modulo the 250
        // KIAS clamp below 10k). This proves we're not implicitly using `altitudeFt`.
        double atFL150 = AircraftPerformance.DefaultSpeed("M20P", AircraftCategory.Piston, 15000, null);
        double atFL200 = AircraftPerformance.DefaultSpeed("M20P", AircraftCategory.Piston, 20000, null);
        Assert.Equal(atFL150, atFL200, precision: 1);
    }

    [Fact]
    public void DefaultSpeed_M20P_LevelAtLowAlt_BelowVmo()
    {
        // M20P profile cruise = 237 KTAS at cruiseAltitude=20000 → ~175 KIAS.
        // Vmo for the M20 series is ~196 KIAS — assert below that and well below the
        // pre-fix value of 232 KIAS that prompted the bug report.
        double speed = AircraftPerformance.DefaultSpeed("M20P", AircraftCategory.Piston, 1400, null);
        Assert.True(speed is > 150 and < 195, $"M20P at 1400ft in level cruise should be ~175 KIAS (well below Vmo 196), got {speed:F1}");
    }

    [Fact]
    public void DefaultSpeed_R22_LevelAtSeaLevel_HoldsHelicopterCruise()
    {
        // Helicopters use cruiseAltitude=0, so cruiseSpeed is treated as IAS at SL.
        // R22 profile cruise = 96 → ~96 KIAS at sea level.
        double speed = AircraftPerformance.DefaultSpeed("R22", AircraftCategory.Helicopter, 1000, null);
        Assert.True(speed is > 90 and < 100, $"R22 at 1000ft in level cruise should be ~96 KIAS, got {speed:F1}");
    }

    [Fact]
    public void ApproachSpeed_ProfiledType_UsesCorrectedValue()
    {
        // B738 profile: finalApproachSpeed = 175, ACD = 144.
        // EurocontrolProfileCorrectionAdapter replaces with ACD value.
        double speed = AircraftPerformance.ApproachSpeed("B738", AircraftCategory.Jet);
        Assert.Equal(144, speed);
    }

    [Fact]
    public void ApproachSpeed_FallbackToFaaAcd()
    {
        // Type in FAA ACD but not in profiles — should use FAA ACD value
        // If there's no such type, this tests the category fallback
        FaaAircraftRecord? faaRecord = Yaat.Sim.Data.Faa.FaaAircraftDatabase.Get("B738");
        if (faaRecord?.ApproachSpeedKnot is not null)
        {
            // B738 is in profiles, so test with a type that's in FAA ACD but not profiles
            // If we can't find one, just verify the fallback chain works
            double speed = AircraftPerformance.ApproachSpeed("ZZZZ", AircraftCategory.Jet);
            Assert.Equal(CategoryPerformance.ApproachSpeed(AircraftCategory.Jet), speed);
        }
    }

    [Fact]
    public void TouchdownSpeed_ProfiledType()
    {
        // B738: landingSpeed = 140
        double speed = AircraftPerformance.TouchdownSpeed("B738", AircraftCategory.Jet);
        Assert.Equal(140, speed);
    }

    [Fact]
    public void DownwindSpeed_ProfiledType()
    {
        // B738: patternSpeed = 161
        double speed = AircraftPerformance.DownwindSpeed("B738", AircraftCategory.Jet);
        Assert.Equal(161, speed);
    }

    [Fact]
    public void BaseSpeed_ProfiledType_DerivedFromCorrectedValues()
    {
        // B738: corrected pattern = max(161, 144*1.10=158.4) = 161, corrected FAS = 144
        // Base = (161 + 144) / 2 = 152.5
        double speed = AircraftPerformance.BaseSpeed("B738", AircraftCategory.Jet);
        Assert.Equal(152.5, speed);
    }

    [Fact]
    public void HoldingSpeed_ProfiledType_ClampedByAim()
    {
        // B738: holdingSpeed = 220, at 6000ft AIM max is 200
        double low = AircraftPerformance.HoldingSpeed("B738", 6000);
        Assert.Equal(200, low);

        // At 14000ft AIM max is 230, profile is 220
        double mid = AircraftPerformance.HoldingSpeed("B738", 14000);
        Assert.Equal(220, mid);
    }

    [Fact]
    public void TurnRate_WithOverride_UsesOverride()
    {
        // Most aircraft have standardTurnRateOverride = 0 (use category default)
        double rate = AircraftPerformance.TurnRate("B738", AircraftCategory.Jet);
        Assert.Equal(CategoryPerformance.TurnRate(AircraftCategory.Jet), rate);
    }

    [Fact]
    public void AccelDecelRate_ProfiledType()
    {
        // B738: airborneAccelRate = 2, airborneDecelRate = 2
        Assert.Equal(2, AircraftPerformance.AccelRate("B738", AircraftCategory.Jet));
        Assert.Equal(2, AircraftPerformance.DecelRate("B738", AircraftCategory.Jet));
    }

    [Fact]
    public void RotationSpeed_ProfiledType() =>
        // B738: rotateSpeed = 145
        Assert.Equal(145, AircraftPerformance.RotationSpeed("B738", AircraftCategory.Jet));

    [Fact]
    public void IsSpeedLimitWaived_NormalAircraft_False() => Assert.False(AircraftPerformance.IsSpeedLimitWaived("B738"));

    [Fact]
    public void IsSpeedLimitWaived_UnknownType_False() => Assert.False(AircraftPerformance.IsSpeedLimitWaived("ZZZZ"));

    [Fact]
    public void ClimbSpeed_Below10k_CappedAt250()
    {
        double speed = AircraftPerformance.ClimbSpeed("B738", AircraftCategory.Jet, 5000);
        Assert.True(speed <= 250, $"Climb speed below 10k should be <= 250, got {speed}");
    }

    [Fact]
    public void DescentSpeed_Below10k_CappedAt250()
    {
        double speed = AircraftPerformance.DescentSpeed("B738", AircraftCategory.Jet, 5000);
        Assert.True(speed <= 250, $"Descent speed below 10k should be <= 250, got {speed}");
    }

    [Fact]
    public void Piston_ZeroHighAltBands_DecaysToCeiling()
    {
        // C172: climbRateFl150=0, climbRateFl240=0, climbRateFinal=0, ceiling 13,000
        // Corrected initial = max(400, 13000/18=722) = 722, decaying linearly to 100 fpm at the ceiling
        double rate = AircraftPerformance.ClimbRate("C172", AircraftCategory.Piston, 5000);
        Assert.Equal(483, rate, 1.0);

        // 722 - 622 * 12000 / 13000 = 148
        double high = AircraftPerformance.ClimbRate("C172", AircraftCategory.Piston, 12000);
        Assert.Equal(148, high, 1.0);
    }

    [Theory]
    // A type whose climbRateFinal is 0 decays linearly from its corrected initial rate through each upper band below its
    // ceiling to a floor at the ceiling (100 fpm piston/helicopter, max(300, half the last anchor) turboprop), and 0 above
    [InlineData("C172", AircraftCategory.Piston, 0, 722)]
    [InlineData("C172", AircraftCategory.Piston, 5000, 483)]
    [InlineData("C172", AircraftCategory.Piston, 10000, 244)]
    [InlineData("C172", AircraftCategory.Piston, 13000, 100)]
    [InlineData("C172", AircraftCategory.Piston, 14000, 0)]
    [InlineData("SR22", AircraftCategory.Piston, 0, 1000)]
    [InlineData("SR22", AircraftCategory.Piston, 5000, 750)]
    [InlineData("SR22", AircraftCategory.Piston, 10000, 500)]
    [InlineData("SR22", AircraftCategory.Piston, 18000, 100)]
    [InlineData("SR22", AircraftCategory.Piston, 19000, 0)]
    [InlineData("PC12", AircraftCategory.Turboprop, 0, 1765)]
    [InlineData("PC12", AircraftCategory.Turboprop, 5000, 1510)]
    [InlineData("PC12", AircraftCategory.Turboprop, 10000, 1255)]
    [InlineData("PC12", AircraftCategory.Turboprop, 30000, 350)]
    [InlineData("DH8C", AircraftCategory.Turboprop, 0, 1800)]
    [InlineData("DH8C", AircraftCategory.Turboprop, 5000, 1600)]
    [InlineData("DH8C", AircraftCategory.Turboprop, 10000, 1400)]
    [InlineData("DH8C", AircraftCategory.Turboprop, 25000, 500)]
    public void ClimbRate_DecayingType_DecaysToCeilingFloor(string type, AircraftCategory cat, double altitudeFt, double expectedFpm) =>
        Assert.Equal(expectedFpm, AircraftPerformance.ClimbRate(type, cat, altitudeFt), 1.0);

    [Theory]
    // A jet and a non-jet whose climbRateFinal is set keep the interpolation they had before the decay (values recorded on
    // the base): B738 3000/2000/2000/1500 at 0/15000/24000/41000; B06 1200 in every band
    [InlineData("B738", AircraftCategory.Jet, 0, 3000)]
    [InlineData("B738", AircraftCategory.Jet, 15000, 2000)]
    [InlineData("B738", AircraftCategory.Jet, 30000, 1823.5294117647059)]
    [InlineData("B738", AircraftCategory.Jet, 41000, 1500)]
    [InlineData("B06", AircraftCategory.Helicopter, 0, 1200)]
    [InlineData("B06", AircraftCategory.Helicopter, 13500, 1200)]
    [InlineData("B06", AircraftCategory.Helicopter, 30000, 1200)]
    public void ClimbRate_NonDecayingType_Unchanged(string type, AircraftCategory cat, double altitudeFt, double expectedFpm) =>
        Assert.Equal(expectedFpm, AircraftPerformance.ClimbRate(type, cat, altitudeFt), 6);

    [Theory]
    // The ceiling floor keys on the category: a turboprop makes max(300, half its last band below the ceiling) there, whatever
    // the FAA ACD says of its engine (PAY2 is listed Piston; D228, F50 and JS20 are not listed); a helicopter makes 100 first
    // PAY2 ceiling 29,000: last band FL240 1,000 -> max(300, 500) = 500
    [InlineData("PAY2", AircraftCategory.Turboprop, 500)]
    // D228 ceiling 28,000: last band FL240 700 -> max(300, 350) = 350
    [InlineData("D228", AircraftCategory.Turboprop, 350)]
    // F50 ceiling 25,000: last band FL240 1,000 -> max(300, 500) = 500
    [InlineData("F50", AircraftCategory.Turboprop, 500)]
    // JS20 ceiling 25,000: last band FL240 1,000 -> max(300, 500) = 500
    [InlineData("JS20", AircraftCategory.Turboprop, 500)]
    // H60 (turboshaft, isHelo): 100 at its 19,000 ceiling, helicopter first
    [InlineData("H60", AircraftCategory.Helicopter, 100)]
    public void ClimbRate_AtCeiling_FloorKeyedOnCategory(string type, AircraftCategory expectedCat, double expectedFpm)
    {
        AircraftCategory cat = AircraftCategorization.Categorize(type);
        Assert.Equal(expectedCat, cat);
        double ceiling = Assert.IsType<double>(AircraftPerformance.Ceiling(type));
        Assert.Equal(expectedFpm, AircraftPerformance.ClimbRate(type, cat, ceiling), 1.0);
    }

    [Theory]
    [InlineData("C172", true)]
    [InlineData("SR22", true)]
    [InlineData("PC12", true)]
    [InlineData("H60", true)]
    [InlineData("B738", false)]
    public void DecaysToCeiling_KeysOnZeroClimbRateFinal(string type, bool expected) =>
        Assert.Equal(expected, AircraftPerformance.DecaysToCeiling(type));

    [Fact]
    public void InterpolateByAltitude_ExactBreakpoint_ReturnsExactValue()
    {
        ReadOnlySpan<(double, double)> bp = [(0, 100), (10000, 200), (20000, 300)];
        Assert.Equal(200, AircraftPerformance.InterpolateByAltitude(10000, bp));
    }

    [Fact]
    public void InterpolateByAltitude_Midpoint_Interpolates()
    {
        ReadOnlySpan<(double, double)> bp = [(0, 100), (10000, 200)];
        Assert.Equal(150, AircraftPerformance.InterpolateByAltitude(5000, bp));
    }

    [Fact]
    public void InterpolateByAltitude_BelowFirst_ClampsToFirst()
    {
        ReadOnlySpan<(double, double)> bp = [(5000, 100), (10000, 200)];
        Assert.Equal(100, AircraftPerformance.InterpolateByAltitude(0, bp));
    }

    [Fact]
    public void InterpolateByAltitude_AboveLast_ClampsToLast()
    {
        ReadOnlySpan<(double, double)> bp = [(0, 100), (10000, 200)];
        Assert.Equal(200, AircraftPerformance.InterpolateByAltitude(15000, bp));
    }

    [Fact]
    public void InterpolateByAltitude_SkipsZeroValues()
    {
        ReadOnlySpan<(double, double)> bp = [(0, 400), (15000, 0), (24000, 0), (41000, 0)];
        // Only the first breakpoint is valid; should return 400 everywhere
        Assert.Equal(400, AircraftPerformance.InterpolateByAltitude(10000, bp));
    }

    [Theory]
    // v = omega * r: the fastest ground speed at which the gear-limited turn rate can still track an
    // arc of the given radius. At each category's main-gear turn radius this is a slow, deliberate
    // tight-pivot speed (~3 kt) at the realistic (ponderous) GroundTurnRate ceilings — routine turns use
    // a wider radius and run faster. Jet 12 deg/s * 25 ft -> 3.10 kt; TP 16 deg/s * 18 ft -> 2.98 kt
    // (floored to SlowTurnSpeedKts 3.0); Piston 20 deg/s * 15 ft -> 3.10 kt.
    [InlineData(AircraftCategory.Jet, 25.0, 3.10)]
    [InlineData(AircraftCategory.Turboprop, 18.0, 3.00)]
    [InlineData(AircraftCategory.Piston, 15.0, 3.10)]
    public void TurnRateLimitedSpeed_AtMainGearTurnRadius_IsRealisticCornerSpeed(AircraftCategory category, double radiusFt, double expectedKts)
    {
        double v = CategoryPerformance.TurnRateLimitedSpeedKts(category, radiusFt);
        Assert.Equal(expectedKts, v, 2);
    }

    [Fact]
    public void TurnRateLimitedSpeed_TinyRadius_FlooredAtSlowTurnCreep()
    {
        // A degenerate sub-foot radius would compute a sub-knot speed; it must floor at the
        // walking-pace creep so the arc never commands an unrealistic crawl-to-stall.
        double v = CategoryPerformance.TurnRateLimitedSpeedKts(AircraftCategory.Jet, 0.5);
        Assert.Equal(CategoryPerformance.SlowTurnSpeedKts, v, 3);
    }

    [Fact]
    public void ArcSpeedForRadius_IsTheLowerOfYawAndLateralLimits_WithNoFloor()
    {
        // Jet 12 deg/s * 25 ft -> 3.10 kt (yaw binds, above the creep); 17.75 ft -> 2.20 kt (below the 3 kt creep, which
        // would yaw past the ceiling); piston 20 deg/s * 8 ft -> 1.65 kt; jet 200 ft -> sqrt(0.13 g * r) = 17.14 kt
        // (lateral acceleration binds before omega*r's 24.8 kt).
        Assert.Equal(3.10, CategoryPerformance.ArcSpeedForRadiusKts(AircraftCategory.Jet, 25.0), 0.02);
        Assert.Equal(2.20, CategoryPerformance.ArcSpeedForRadiusKts(AircraftCategory.Jet, 17.75), 0.02);
        Assert.Equal(1.65, CategoryPerformance.ArcSpeedForRadiusKts(AircraftCategory.Piston, 8.0), 0.02);
        Assert.Equal(17.14, CategoryPerformance.ArcSpeedForRadiusKts(AircraftCategory.Jet, 200.0), 0.02);
        Assert.True(CategoryPerformance.ArcSpeedForRadiusKts(AircraftCategory.Jet, 17.75) < CategoryPerformance.SlowTurnSpeedKts);
    }

    // -------------------------------------------------------------------------
    // Wind approach additive (Vapp = Vref + half headwind + full gust increment, cap 20)
    // -------------------------------------------------------------------------

    [Fact]
    public void WindApproachAdditive_NoWeatherOrSteadyCalmWind_Zero()
    {
        Assert.Equal(0, AircraftPerformance.WindApproachAdditive(null, 270));
        var steadyCrosswind = new WeatherProfile { WindLayers = [new WindLayer { Direction = 180, Speed = 15 }] };
        Assert.Equal(0, AircraftPerformance.WindApproachAdditive(steadyCrosswind, 270), 3);
    }

    [Fact]
    public void WindApproachAdditive_HalfHeadwindPlusFullGust()
    {
        // 27010G20 landing runway 270: half the 10 kt headwind + the full 10 kt gust increment.
        var gusty = new WeatherProfile
        {
            WindLayers =
            [
                new WindLayer
                {
                    Direction = 270,
                    Speed = 10,
                    Gusts = 20,
                },
            ],
        };
        Assert.Equal(15.0, AircraftPerformance.WindApproachAdditive(gusty, 270), 1);
    }

    [Fact]
    public void WindApproachAdditive_TailwindNeverSubtracts()
    {
        // Same wind, opposite runway: the tailwind contributes nothing, the gust still counts in full.
        var gusty = new WeatherProfile
        {
            WindLayers =
            [
                new WindLayer
                {
                    Direction = 270,
                    Speed = 10,
                    Gusts = 20,
                },
            ],
        };
        Assert.Equal(10.0, AircraftPerformance.WindApproachAdditive(gusty, 90), 1);
    }

    [Fact]
    public void WindApproachAdditive_TotalCappedAtTwenty()
    {
        var severe = new WeatherProfile
        {
            WindLayers =
            [
                new WindLayer
                {
                    Direction = 270,
                    Speed = 20,
                    Gusts = 45,
                },
            ],
        };
        Assert.Equal(20.0, AircraftPerformance.WindApproachAdditive(severe, 270), 1);
    }

    [Fact]
    public void GustApproachAdditive_FullGustIncrement_KeptToTouchdown()
    {
        // 18G28: the gust part alone is the full 10 kt increment; steady/VRB wind adds none;
        // a spread-only wind (no authored G group) adds none either.
        var gusty = new WeatherProfile
        {
            WindLayers =
            [
                new WindLayer
                {
                    Direction = 210,
                    Speed = 18,
                    Gusts = 28,
                },
            ],
        };
        Assert.Equal(10.0, AircraftPerformance.GustApproachAdditive(gusty), 1);

        var steady = new WeatherProfile { WindLayers = [new WindLayer { Direction = 210, Speed = 15 }] };
        Assert.Equal(0, AircraftPerformance.GustApproachAdditive(steady));

        var spreadOnly = new WeatherProfile
        {
            WindLayers =
            [
                new WindLayer
                {
                    Direction = 210,
                    Speed = 15,
                    DirectionVariabilityDeg = 30,
                },
            ],
        };
        Assert.Equal(0, AircraftPerformance.GustApproachAdditive(spreadOnly));

        var vrb = new WeatherProfile
        {
            WindLayers =
            [
                new WindLayer
                {
                    Direction = 270,
                    Speed = 4,
                    Variable = true,
                },
            ],
        };
        Assert.Equal(0, AircraftPerformance.GustApproachAdditive(vrb));
    }

    /// <summary>
    /// A profile schedule that holds CAS to the crossover and then its own Mach flies no Mach past the class Mmo, so
    /// the floor leaves these types' Mmo at the class figure.
    /// </summary>
    [Theory]
    [InlineData("LJ55", 0.755)]
    [InlineData("BE40", 0.755)]
    [InlineData("B2", 0.82)]
    public void ScheduleAboveTheCrossover_DoesNotRaiseTheClassMmo(string type, double classMmo)
    {
        double? classFigure = AircraftSpeedEnvelope.ClassFor(type)?.Mmo;
        double? effective = AircraftPerformance.MaxOperatingMach(type);
        Assert.True(classFigure is not null, $"{type} has no class Mmo");
        Assert.True(effective is not null, $"{type} has no effective Mmo");
        Assert.Equal(classMmo, classFigure.Value, 3);
        Assert.Equal(classMmo, effective.Value, 3);
    }
}
