using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Phase-wiring tests for the LDA RWY 19R approach at KCCR (X19R), which has a published procedure turn at KTLIN, the
/// FAF (PI leg in the KTLIN transition).
///
/// Bug context: SWA5131 was south of the FAF and given DCT to it, then CAPP. The expected behavior is to cross the fix,
/// fly outbound on the reciprocal of the inbound course, climb to the PT minimum, execute the published 45°/180°
/// procedure turn, and intercept inbound. ApproachCommandHandler.BuildFixesFromLegs once silently dropped PI legs and
/// SelectBestTransition refused to engage the PT transition when its fix was also in CommonLegs (it is: the PT fix is
/// the FAF), so the aircraft flew straight to the common-leg IF and bypassed the course reversal. The bug was found on
/// the SOFIA TWO VOR/DME RWY 19R (S19R, PT at the CCR VOR), removed from the CIFP; X19R has the same shape.
///
/// Recording: tests/Yaat.Sim.Tests/TestData/b143fc615682.zip
///
/// CIFP shape (AIRAC 2613):
///   Common: JOANS (IF, ≥2000) → ZUKOP (CF 185.0°, ≥1500) → KTLIN (FAF, CF 185.0°, ≥1400) → RW19R (MAP)
///   Transition KTLIN: KTLIN (IF, ≥2800) → KTLIN (PI, IAF, ≥2600, course 049.8°, 10 nm, .L)
///   Transition REJOY: REJOY → JOANS (CF, ≥2000)
///   Courses reference the ICCR localizer (E013).
///
/// PI leg semantics (per ARINC 424 + cifparse reference):
///   - course 049.8° = 45°-offset PT outbound heading (magnetic) — implies right turn from outbound radial
///   - LegDistanceNm 10.0 = max PT outbound distance from fix
///   - TurnDirection 'L' = direction of the 180° turn back to inbound
///   - Altitude ≥2600 = minimum altitude during the PT
/// </summary>
public class IssueSwa5131PtKccrS19RTests(ITestOutputHelper output)
{
    private static NavigationDatabase? GetNavDb()
    {
        TestVnasData.EnsureInitialized();
        return TestVnasData.NavigationDb;
    }

    /// <summary>
    /// KTLIN (the FAF) — anchor for the procedure turn on the X19R approach.
    /// Position from real navdata; do not hardcode if it ever changes.
    /// </summary>
    private static (double Lat, double Lon) KtlinPosition(NavigationDatabase navDb)
    {
        (double Lat, double Lon)? pos = navDb.GetFixPosition("KTLIN");
        Assert.NotNull(pos);
        return pos.Value;
    }

    private static AircraftState MakeB738(double lat, double lon, double trueHeading, double altitude = 6000)
    {
        return new AircraftState
        {
            Callsign = "SWA5131",
            AircraftType = "B738",
            TrueHeading = new TrueHeading(trueHeading),
            Position = new LatLon(lat, lon),
            Altitude = altitude,
            IndicatedAirspeed = 200,
            Declination = 13.0, // Approx for KCCR area; matches snapshot at t=1605.
            FlightPlan = new AircraftFlightPlan { Destination = "KCCR", Route = "" },
            Procedure = new AircraftProcedure(),
        };
    }

    [Fact]
    public void Capp_X19R_FromSouth_InsertsProcedureTurnPhaseAtKtlin()
    {
        NavigationDatabase navDb = Assert.IsType<NavigationDatabase>(GetNavDb());
        Assert.NotNull(navDb.GetApproach("KCCR", "X19R"));

        // Aircraft south-west of KTLIN, heading NE — needs course reversal at KTLIN to fly inbound on 185° magnetic.
        (double ktlinLat, double ktlinLon) = KtlinPosition(navDb);
        AircraftState aircraft = MakeB738(lat: 37.88, lon: -122.28, trueHeading: 41.0);

        // DCT KTLIN was issued before CAPP — put KTLIN in the nav route.
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "KTLIN", Position = new LatLon(ktlinLat, ktlinLon) });

        var cmd = new ClearedApproachCommand(
            "X19R",
            "KCCR",
            Force: false,
            AtFix: null,
            AtFixLat: null,
            AtFixLon: null,
            DctFix: "KTLIN",
            DctFixLat: ktlinLat,
            DctFixLon: ktlinLon,
            CrossFixAltitude: null,
            CrossFixAltType: null
        );
        CommandResult result = ApproachCommandHandler.TryClearedApproach(cmd, aircraft, 0);

        output.WriteLine($"CAPP result: {result.Success} — {result.Message}");
        Assert.True(result.Success, result.Message);
        Assert.NotNull(aircraft.Phases);

        foreach (Phase phase in aircraft.Phases.Phases)
        {
            output.WriteLine($"Phase: {phase.GetType().Name}");
        }

        ProcedureTurnPhase? pt = aircraft.Phases.Phases.OfType<ProcedureTurnPhase>().FirstOrDefault();
        Assert.NotNull(pt);
        Assert.Equal("KTLIN", pt.FixName);
        Assert.Equal(2600, pt.MinAltitudeFt);
        Assert.Equal(TurnDirection.Left, pt.OneEightyTurnDirection);

        // Inbound course is the CF KTLIN 185.0° magnetic leg into the PT fix, converted with the ICCR localizer's
        // declination (E013): 198.0° true. Not the final approach course, not the live declination.
        Assert.InRange(pt.InboundCourseDeg, 197.0, 199.0);
    }

    /// <summary>
    /// JAPP from south-west of KTLIN with KTLIN in the route engages the PT (KTLIN transition). After the turn, approach
    /// navigation flies the common route with its own step-downs and roles (JOANS ≥2000, ZUKOP ≥1500, KTLIN the FAF
    /// ≥1400), joined on the PT's inbound course, not the KTLIN transition's IF crossing at ≥2800.
    /// </summary>
    [Fact]
    public void Japp_X19R_FromSouth_AfterProcedureTurnFliesCommonRouteStepDowns()
    {
        NavigationDatabase navDb = Assert.IsType<NavigationDatabase>(GetNavDb());
        Assert.NotNull(navDb.GetApproach("KCCR", "X19R"));
        (double ktlinLat, double ktlinLon) = KtlinPosition(navDb);
        AircraftState aircraft = MakeB738(lat: 37.88, lon: -122.28, trueHeading: 41.0);
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "KTLIN", Position = new LatLon(ktlinLat, ktlinLon) });

        CommandResult result = ApproachCommandHandler.TryJoinApproach(new JoinApproachCommand("X19R", "KCCR", false), aircraft, 0);

        Assert.True(result.Success, result.Message);
        Assert.NotNull(aircraft.Phases);
        ProcedureTurnPhase pt = Assert.Single(aircraft.Phases.Phases.OfType<ProcedureTurnPhase>());
        ApproachNavigationPhase nav = Assert.Single(aircraft.Phases.Phases.OfType<ApproachNavigationPhase>());
        output.WriteLine($"Post-PT fixes: [{string.Join(", ", nav.Fixes.Select(f => $"{f.Name}/{f.Role}/{f.Altitude?.Altitude1Ft}"))}]");

        Assert.Equal(["JOANS", "ZUKOP", "KTLIN"], nav.Fixes.Select(f => f.Name));
        Assert.Equal(1500, nav.Fixes[1].Altitude?.Altitude1Ft);
        Assert.Equal(CifpFixRole.FAF, nav.Fixes[2].Role);
        Assert.Equal(1400, nav.Fixes[2].Altitude?.Altitude1Ft);
        Assert.Equal(pt.InboundJoin, nav.PostTurnJoin);
    }

    /// <summary>
    /// KCCR X19R missed approach: HM REJOY 195.0°M is the published inbound holding course. The hold leg names no
    /// navaid, so it takes the CF leg into REJOY's (SGD, station declination E017): 212.0°T.
    /// </summary>
    [Fact]
    public void MissedApproachHold_X19R_InboundCourseIsPublishedHoldCourseWithSgdStationDeclination()
    {
        NavigationDatabase navDb = Assert.IsType<NavigationDatabase>(GetNavDb());
        NavigationDatabase.SetInstance(navDb);
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(navDb.GetApproach("KCCR", "X19R"));

        MissedApproachHold hold = Assert.IsType<MissedApproachHold>(ApproachCommandHandler.ExtractMissedApproachHold(procedure));

        Assert.Equal("REJOY", hold.FixName);
        Assert.InRange(hold.InboundCourse, 211.5, 212.5);
    }

    [Fact]
    public void Cappsi_X19R_FromSouth_RejectsBecauseInterceptAngleExceeds90()
    {
        NavigationDatabase navDb = Assert.IsType<NavigationDatabase>(GetNavDb());
        Assert.NotNull(navDb.GetApproach("KCCR", "X19R"));

        // Heading 041° vs FAC 198° true → 157° intercept, well above 90°.
        AircraftState aircraft = MakeB738(lat: 37.88, lon: -122.28, trueHeading: 41.0);

        CommandResult result = ApproachCommandHandler.TryJoinApproach(new ClearedApproachStraightInCommand("X19R", "KCCR"), aircraft, 0);

        output.WriteLine($"CAPPSI result: {result.Success} — {result.Message}");
        Assert.False(result.Success);
        Assert.Contains("intercept angle", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Unable straight-in", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Capp_X19R_FromNorthAlignedWithFac_DoesNotInsertProcedureTurn()
    {
        NavigationDatabase navDb = Assert.IsType<NavigationDatabase>(GetNavDb());
        Assert.NotNull(navDb.GetApproach("KCCR", "X19R"));

        // North of KTLIN, heading roughly south along the FAC (198° true inbound).
        AircraftState aircraft = MakeB738(lat: 38.20, lon: -122.05, trueHeading: 178.0);

        var cmd = new ClearedApproachCommand(
            "X19R",
            "KCCR",
            Force: false,
            AtFix: null,
            AtFixLat: null,
            AtFixLon: null,
            DctFix: null,
            DctFixLat: null,
            DctFixLon: null,
            CrossFixAltitude: null,
            CrossFixAltType: null
        );
        CommandResult result = ApproachCommandHandler.TryClearedApproach(cmd, aircraft, 0);

        Assert.True(result.Success, result.Message);
        Assert.NotNull(aircraft.Phases);

        ProcedureTurnPhase? pt = aircraft.Phases.Phases.OfType<ProcedureTurnPhase>().FirstOrDefault();
        Assert.Null(pt);
    }

    [Fact]
    public void Capp_X19R_NaturalArrivalAtKtlin_InsertsProcedureTurn_EvenWhenAligned()
    {
        // Trigger #3 from AIM 5-4-9.1: aircraft has KTLIN in its NavigationRoute (e.g. arrived
        // via a STAR or earlier DCT) and is now roughly aligned with the FAC. SelectBestTransition
        // picks the KTLIN transition (KTLIN is its PI fix). Even though the geometry would technically
        // permit straight-in, the published transition requires the course reversal — the chart
        // is the source of truth, not the aircraft's instantaneous heading.
        NavigationDatabase navDb = Assert.IsType<NavigationDatabase>(GetNavDb());
        Assert.NotNull(navDb.GetApproach("KCCR", "X19R"));

        (double ktlinLat, double ktlinLon) = KtlinPosition(navDb);

        // North of KTLIN, heading roughly inbound (178° true against the 198° FAC). Without DCT in the CAPP itself —
        // a separate prior DCT KTLIN put KTLIN in the route.
        AircraftState aircraft = MakeB738(lat: 38.20, lon: -122.05, trueHeading: 178.0);
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "KTLIN", Position = new LatLon(ktlinLat, ktlinLon) });

        var cmd = new ClearedApproachCommand(
            "X19R",
            "KCCR",
            Force: false,
            AtFix: null,
            AtFixLat: null,
            AtFixLon: null,
            DctFix: null,
            DctFixLat: null,
            DctFixLon: null,
            CrossFixAltitude: null,
            CrossFixAltType: null
        );
        CommandResult result = ApproachCommandHandler.TryClearedApproach(cmd, aircraft, 0);

        Assert.True(result.Success, result.Message);
        Assert.NotNull(aircraft.Phases);

        ProcedureTurnPhase? pt = aircraft.Phases.Phases.OfType<ProcedureTurnPhase>().FirstOrDefault();
        Assert.NotNull(pt);
        Assert.Equal("KTLIN", pt.FixName);
    }

    [Fact]
    public void Capp_X19R_OnNoPtFeederViaRejoy_DoesNotInsertProcedureTurn()
    {
        // AIM 5-4-9.1 NoPT exclusion: aircraft entering via REJOY (a NoPT transition that
        // delivers the aircraft to JOANS on the inbound side without requiring a course
        // reversal) must NOT trigger the PT, even if the aircraft's instantaneous heading
        // would otherwise look like a steep intercept.
        NavigationDatabase navDb = Assert.IsType<NavigationDatabase>(GetNavDb());
        Assert.NotNull(navDb.GetApproach("KCCR", "X19R"));

        (double Lat, double Lon)? rejoyPos = navDb.GetFixPosition("REJOY");
        Assert.NotNull(rejoyPos);

        // Aircraft east of REJOY, heading west toward REJOY — REJOY is in the route.
        AircraftState aircraft = MakeB738(lat: 38.17, lon: -121.50, trueHeading: 270.0);
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "REJOY", Position = new LatLon(rejoyPos.Value.Lat, rejoyPos.Value.Lon) });

        var cmd = new ClearedApproachCommand(
            "X19R",
            "KCCR",
            Force: false,
            AtFix: null,
            AtFixLat: null,
            AtFixLon: null,
            DctFix: null,
            DctFixLat: null,
            DctFixLon: null,
            CrossFixAltitude: null,
            CrossFixAltType: null
        );
        CommandResult result = ApproachCommandHandler.TryClearedApproach(cmd, aircraft, 0);

        // Result might be deferred or immediate depending on transition rules; either way,
        // no ProcedureTurnPhase should be inserted because REJOY is a NoPT transition.
        Assert.True(result.Success, result.Message);
        if (aircraft.Phases is not null)
        {
            ProcedureTurnPhase? pt = aircraft.Phases.Phases.OfType<ProcedureTurnPhase>().FirstOrDefault();
            Assert.Null(pt);
        }
    }

    [Fact]
    public void Capp_X19R_DctKtlinFromAlignedHeading_StillInsertsPtBecauseDctOverridesGeometry()
    {
        NavigationDatabase navDb = Assert.IsType<NavigationDatabase>(GetNavDb());
        Assert.NotNull(navDb.GetApproach("KCCR", "X19R"));

        (double ktlinLat, double ktlinLon) = KtlinPosition(navDb);

        // North of KTLIN, roughly aligned with the FAC (178° true against 198°). Without DCT KTLIN, no PT.
        // With DCT KTLIN (controller intent: enter at KTLIN, fly the published procedure),
        // the PT should still be engaged.
        AircraftState aircraft = MakeB738(lat: 38.20, lon: -122.05, trueHeading: 178.0);
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "KTLIN", Position = new LatLon(ktlinLat, ktlinLon) });

        var cmd = new ClearedApproachCommand(
            "X19R",
            "KCCR",
            Force: false,
            AtFix: null,
            AtFixLat: null,
            AtFixLon: null,
            DctFix: "KTLIN",
            DctFixLat: ktlinLat,
            DctFixLon: ktlinLon,
            CrossFixAltitude: null,
            CrossFixAltType: null
        );
        CommandResult result = ApproachCommandHandler.TryClearedApproach(cmd, aircraft, 0);

        Assert.True(result.Success, result.Message);
        Assert.NotNull(aircraft.Phases);

        ProcedureTurnPhase? pt = aircraft.Phases.Phases.OfType<ProcedureTurnPhase>().FirstOrDefault();
        Assert.NotNull(pt);
        Assert.Equal("KTLIN", pt.FixName);
    }
}
