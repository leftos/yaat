using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.DctKeepsApproachTestKit;

namespace Yaat.Sim.Tests;

/// <summary>
/// An aircraft cleared for an approach while on a vector (CAPP on an assigned heading with no route: the implied PTAC, an
/// intercept of the final approach course) keeps the clearance when it is sent direct to a fix of the cleared procedure
/// outside the final approach fix (AIM 5-4-6.a; 7110.65 4-8-1.a): the approach is flown from that fix on, with the
/// procedure's hold-in-lieu or procedure turn when the fix is that fix and the clearance is not straight-in. A fix inside
/// the final approach fix, off the procedure or only on the missed approach cancels it with the warning, as does any direct
/// from a lateral intercept (JFAC, JLOC) or a visual join.
/// </summary>
public class Yaat3212DctFromInterceptTests
{
    [Theory]
    [InlineData("KMRY", "L28L", "CHRLE", "RODNE")]
    [InlineData("KMRY", "I10R", "ZEBED", "MINCK")]
    public void Dct_ToTheHoldInLieuFix_FromTheIntercept_FliesOneCircuitThenOnToTheFaf(string airport, string approachId, string fix, string faf)
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored(airport, approachId);
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, $"DCT {fix}");

        AssertKept(aircraft, cleared);
        Assert.Null(cleared.TransitionName);
        AssertFlyingTo(aircraft, fix);
        AssertInterceptLeftBehind(aircraft);
        HoldingPatternPhase hold = AssertOneCircuitAhead(aircraft, fix);
        List<Phase> phases = aircraft.Phases!.Phases;
        ApproachNavigationPhase after = Assert.IsType<ApproachNavigationPhase>(phases[phases.IndexOf(hold) + 1]);
        Assert.Contains(after.Fixes, f => f.Name == faf);
    }

    [Fact]
    public void Dct_ToTheHoldInLieuFix_FromTheIntercept_StraightIn_FliesNoHold()
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KMRY", "I10R");
        ApproachClearance vectored = aircraft.Phases!.ActiveApproach!;
        var cleared = new ApproachClearance
        {
            ApproachId = vectored.ApproachId,
            AirportCode = vectored.AirportCode,
            RunwayId = vectored.RunwayId,
            FinalApproachCourse = vectored.FinalApproachCourse,
            TransitionName = vectored.TransitionName,
            StraightIn = true,
            Procedure = vectored.Procedure,
        };
        aircraft.Phases.ActiveApproach = cleared;

        Send(engine, aircraft, "DCT ZEBED");

        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, "ZEBED");
        Assert.Empty(aircraft.Phases.Phases.OfType<HoldingPatternPhase>());
    }

    [Theory]
    [InlineData("KMRY", "L28L", "YITUD")]
    [InlineData("KSJC", "L30L", "JENES")]
    [InlineData("KSNS", "S13", "SEWOF")]
    public void Dct_ToAnIntermediateFix_FromTheIntercept_FliesOnFromItHoldingThePresentAltitude(string airport, string approachId, string fix)
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored(airport, approachId);
        aircraft.Targets.AssignedAltitude = null;
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, $"DCT {fix}");

        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, fix);
        AssertInterceptLeftBehind(aircraft);
        List<Phase> ahead = [.. aircraft.Phases!.Phases.Skip(aircraft.Phases.CurrentIndex)];
        Assert.Empty(ahead.OfType<HoldingPatternPhase>());
        Assert.Empty(ahead.OfType<ProcedureTurnPhase>());
        Assert.Contains(ahead, p => p is FinalApproachPhase);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the direct did not hold the present altitude to the fix");
        Assert.Equal(Math.Floor(aircraft.Altitude / 100) * 100, aircraft.Targets.AssignedAltitude);

        // The intercept never captured, so no capture is recorded for the final approach to grade.
        Assert.Null(cleared.InterceptCaptureDistanceNm);
        Assert.Null(cleared.InterceptCaptureAngleDeg);
        Assert.False(cleared.InterceptCapturedOnJoin);
    }

    [Theory]
    [InlineData("KMRY", "I10R", "MINCK")]
    [InlineData("KSJC", "L30L", "HIVAK")]
    public void Dct_ToTheFaf_FromTheIntercept_KeepsTheClearance(string airport, string approachId, string faf)
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored(airport, approachId);
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, $"DCT {faf}");

        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, faf);
        AssertInterceptLeftBehind(aircraft);
    }

    /// <summary>
    /// KSNS S13: SAMES is the FAF and the procedure turn's fix. The direct holds the present altitude to SAMES, which
    /// releases it, and the turn flies its 3,300 minimum from outbound.
    /// </summary>
    [Fact]
    public void Dct_ToTheProcedureTurnFix_FromTheIntercept_FliesTheTurn()
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KSNS", "S13");
        aircraft.Targets.AssignedAltitude = null;
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT SAMES");

        AssertKept(aircraft, cleared);
        ProcedureTurnPhase turn = Assert.IsType<ProcedureTurnPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal("SAMES", turn.FixName);
        Assert.Equal(3300, turn.MinAltitudeFt);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the direct did not hold the present altitude to SAMES");
        Assert.Equal(4000, aircraft.Targets.AssignedAltitude);
        AssertHeldToTheTurnFix(engine, aircraft, turn, 4000);
        AssertReleasedAtTheTurnFix(aircraft, 3300);
    }

    [Theory]
    [InlineData("KSFO", "I28R", "DUMBA", "CEPIN")]
    [InlineData("KSJC", "L30L", "BORED", "SWIGS")]
    public void Dct_ToATransitionsFix_FromTheIntercept_SwitchesToThatTransition(string airport, string approachId, string fix, string next)
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored(airport, approachId);
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, $"DCT {fix}");

        AssertKept(aircraft, cleared);
        Assert.Equal(fix, cleared.TransitionName);
        AssertFlyingTo(aircraft, fix);
        AssertNextFixes(aircraft, fix, next);
        AssertInterceptLeftBehind(aircraft);
    }

    [Theory]
    [InlineData("KSJC", "L30L", "FORUL")]
    [InlineData("KSNS", "S13", "IXUVY")]
    public void Dct_ToAFixInsideTheFaf_FromTheIntercept_CancelsTheApproach(string airport, string approachId, string fix)
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored(airport, approachId);

        Send(engine, aircraft, $"DCTF {fix}");

        AssertCancelled(aircraft);
    }

    [Fact]
    public void Dct_ToAFixNotOnTheProcedure_FromTheIntercept_CancelsTheApproach()
    {
        CifpApproachProcedure procedure = Procedure("KMRY", "I10R");
        Assert.DoesNotContain(AllProcedureFixes(procedure), f => f.Equals("OSI", StringComparison.OrdinalIgnoreCase));
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KMRY", "I10R");

        Send(engine, aircraft, "DCTF OSI");

        AssertCancelled(aircraft);
    }

    /// <summary>
    /// KMRY I10R's missed approach ends at SNS, which is also its SNS transition's first fix, so the missed-approach-only
    /// fix is taken from KSJC L30L, whose missed approach holds at a fix of its own.
    /// </summary>
    [Fact]
    public void Dct_ToAMissedApproachOnlyFix_FromTheIntercept_CancelsTheApproach()
    {
        CifpApproachProcedure procedure = Procedure("KSJC", "L30L");
        HashSet<string> approachFixes =
        [
            .. procedure.CommonLegs.Concat(procedure.Transitions.Values.SelectMany(t => t.Legs)).Select(l => l.FixIdentifier),
        ];
        string missed = procedure.MissedApproachLegs.Select(l => l.FixIdentifier).First(f => (f.Length > 0) && !approachFixes.Contains(f));
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KSJC", "L30L");

        Send(engine, aircraft, $"DCTF {missed}");

        AssertCancelled(aircraft);
    }

    [Theory]
    [InlineData("JFAC")]
    [InlineData("JLOC")]
    public void Dct_FromALateralIntercept_CancelsIt(string join)
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KMRY", "I10R", 4000, join, VectorStart("KMRY", "I10R", 30));
        Assert.True(aircraft.Phases?.ActiveApproach?.LateralInterceptOnly, $"fixture: {join} is a lateral intercept only");

        Send(engine, aircraft, "DCT MINCK");

        AssertGone(aircraft);
    }

    [Fact]
    public void Dct_FromAVisualJoin_CancelsIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KMRY", "I10R", 4000, "CVAF 10R", VectorStart("KMRY", "I10R", 45));
        Assert.Contains(aircraft.Phases!.Phases, p => p is InterceptCoursePhase { VisualJoin: true });

        Send(engine, aircraft, "DCT MINCK");

        AssertGone(aircraft);
    }

    /// <summary>A queued direct fires from the intercept as it would be issued: DODIE lies on the vector.</summary>
    [Fact]
    public void Dct_QueuedAtAFixOnTheVector_KeepsTheApproachWhenItFires()
    {
        LatLon dodie = FixPosition("DODIE");
        var heading = new TrueHeading(150);
        LatLon start = GeoMath.ProjectPoint(dodie, new TrueHeading(330), 3.0);
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KMRY", "I10R", 4000, "CAPP", (start, heading));
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "AT DODIE DCT ZEBED");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is not InterceptCoursePhase, 600);

        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, "ZEBED");
        AssertOneCircuitAhead(aircraft, "ZEBED");
    }

    /// <summary>
    /// Cleared at 5,000 and then given 4,000, so the altitude held to ZEBED is the controller's 4,000, not the one the
    /// clearance found.
    /// </summary>
    [Fact]
    public void Dct_FromTheIntercept_WithAnAltitudeAssigned_HoldsItToTheFix_ThenReleasesIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KMRY", "I10R", 5000);
        Send(engine, aircraft, "CM 040");
        Assert.Equal(4000, aircraft.Targets.AssignedAltitude);

        Send(engine, aircraft, "DCT ZEBED");

        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the assigned 4,000 is not held to ZEBED");
        Assert.Equal(4000, aircraft.Targets.AssignedAltitude);
        AssertReleasedAtTheHold(engine, aircraft);
    }

    [Fact]
    public void Dct_FromTheIntercept_WithNoAltitudeAssigned_HoldsThePresentAltitudeToTheFix()
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KMRY", "I10R");
        aircraft.Targets.AssignedAltitude = null;

        Send(engine, aircraft, "DCT ZEBED");

        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the present altitude is not held to ZEBED");
        Assert.Equal(Math.Floor(aircraft.Altitude / 100) * 100, aircraft.Targets.AssignedAltitude);
        AssertReleasedAtTheHold(engine, aircraft);
    }

    [Fact]
    public void Dct_FromTheIntercept_AfterASnapshotRestore_LooksTheProcedureUpAgain()
    {
        (_, AircraftState original) = Vectored("KMRY", "I10R");
        AircraftState aircraft = RoundTrip(original);
        ApproachClearance cleared = Assert.IsType<ApproachClearance>(aircraft.Phases?.ActiveApproach);
        Assert.Equal("I10R", Assert.IsType<CifpApproachProcedure>(cleared.Procedure).ApproachId);
        Assert.IsType<InterceptCoursePhase>(aircraft.Phases?.CurrentPhase);
        SimulationEngine engine = NewEngine("MRY");
        engine.World.AddAircraft(aircraft);

        Send(engine, aircraft, "DCT ZEBED");

        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, "ZEBED");
        AssertOneCircuitAhead(aircraft, "ZEBED");
    }

    /// <summary>
    /// Every approach of the committed CIFP codes exactly one final approach fix, so a fix list with none is pinned on the
    /// rule itself: KMRY I10R's fixes with their roles cleared cannot tell inside from outside, which counts as inside, and
    /// a direct from an intercept cancels.
    /// </summary>
    [Fact]
    public void IsInsideFaf_WithNoFafCodedFix_CountsAsInside()
    {
        List<ApproachFix> fixes = ApproachCommandHandler.BuildApproachFixes(Procedure("KMRY", "I10R"));
        int faf = fixes.FindIndex(f => f.Role == CifpFixRole.FAF);
        Assert.True(faf > 0, "fixture: I10R has a fix before its FAF");
        Assert.False(ApproachDirectTo.IsInsideFaf(fixes, faf - 1));
        Assert.False(ApproachDirectTo.IsInsideFaf(fixes, faf));
        List<ApproachFix> uncoded = [.. fixes.Select(f => f with { Role = CifpFixRole.None })];
        Assert.True(ApproachDirectTo.IsInsideFaf(uncoded, 0));
    }

    private static void AssertReleasedAtTheHold(SimulationEngine engine, AircraftState aircraft)
    {
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 1500);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the held altitude was not released at ZEBED");
        Assert.Null(aircraft.Targets.AssignedAltitude);
    }

    private static void AssertFlyingTo(AircraftState aircraft, string fixName)
    {
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(fixName, nav.Fixes[nav.CurrentFixIndex].Name);
        Assert.Equal(fixName, aircraft.Targets.NavigationRoute[0].Name);
    }

    private static void AssertNextFixes(AircraftState aircraft, params string[] fixNames)
    {
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(fixNames, nav.Fixes.Skip(nav.CurrentFixIndex).Take(fixNames.Length).Select(f => f.Name));
    }

    /// <summary>The intercept ended Skipped behind the rebuilt chain, and no intercept is left ahead.</summary>
    private static void AssertInterceptLeftBehind(AircraftState aircraft)
    {
        PhaseList phases = aircraft.Phases!;
        InterceptCoursePhase intercept = Assert.Single(phases.Phases.OfType<InterceptCoursePhase>());
        Assert.Equal(PhaseStatus.Skipped, intercept.Status);
        Assert.True(phases.Phases.IndexOf(intercept) < phases.CurrentIndex, "the intercept is not behind the running phase");
    }

    private static HoldingPatternPhase AssertOneCircuitAhead(AircraftState aircraft, string holdFix)
    {
        List<Phase> phases = aircraft.Phases!.Phases;
        HoldingPatternPhase hold = Assert.Single(phases.OfType<HoldingPatternPhase>());
        Assert.Equal(holdFix, hold.FixName);
        Assert.Equal(1, hold.MaxCircuits);
        Assert.True(hold.IsHoldInLieu);
        Assert.True(phases.IndexOf(hold) > aircraft.Phases.CurrentIndex, "the hold is not ahead of the running phase");
        return hold;
    }

    private static CifpApproachProcedure Procedure(string airport, string approachId)
    {
        TestVnasData.EnsureInitialized();
        return Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach(airport, approachId));
    }

    private static IEnumerable<string> AllProcedureFixes(CifpApproachProcedure procedure) =>
        procedure
            .CommonLegs.Concat(procedure.Transitions.Values.SelectMany(t => t.Legs))
            .Concat(procedure.MissedApproachLegs)
            .Select(l => l.FixIdentifier);

    /// <summary>
    /// A C172 on a vector to intercept <paramref name="approachId"/>'s final approach course: fourteen miles outside the
    /// final approach fix and six to the left of the course, on a heading 30 degrees right of the course, with no route, at
    /// <paramref name="altitude"/>, given the heading and then a CAPP.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) Vectored(string airport, string approachId, double altitude = 4000) =>
        Vectored(airport, approachId, altitude, "CAPP", VectorStart(airport, approachId, 30));

    /// <summary>
    /// As the C172 of <see cref="Vectored(string, string, double)"/>, at <paramref name="start"/> and given
    /// <paramref name="clearance"/>.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) Vectored(
        string airport,
        string approachId,
        double altitude,
        string clearance,
        (LatLon Position, TrueHeading Heading) start
    )
    {
        (LatLon position, TrueHeading heading) = start;
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = heading,
            Altitude = altitude,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan { Departure = "KPAO", Destination = airport },
        };
        aircraft.Targets.AssignedAltitude = altitude;
        aircraft.Targets.TargetAltitude = altitude;
        aircraft.Approach.Expected = approachId;
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        SimulationEngine engine = NewEngine(airport[1..]);
        engine.World.AddAircraft(aircraft);
        engine.TickOneSecond();
        Send(engine, aircraft, $"FH {Math.Round(aircraft.MagneticHeading.Degrees):000}");
        Send(engine, aircraft, clearance);
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        Assert.IsType<InterceptCoursePhase>(aircraft.Phases.CurrentPhase);
        Assert.Empty(aircraft.Targets.NavigationRoute);
        return (engine, aircraft);
    }

    /// <summary>
    /// Fourteen miles outside <paramref name="approachId"/>'s final approach fix and six to the left of the course, on a
    /// heading <paramref name="angle"/> degrees right of the course.
    /// </summary>
    private static (LatLon Position, TrueHeading Heading) VectorStart(string airport, string approachId, double angle)
    {
        CifpApproachProcedure procedure = Procedure(airport, approachId);
        List<CifpLeg> common = [.. procedure.CommonLegs];
        LatLon faf = FixPosition(common.First(l => l.FixRole == CifpFixRole.FAF).FixIdentifier);
        LatLon first = FixPosition(common[0].FixIdentifier);
        double course = GeoMath.BearingTo(first, faf);
        LatLon outside = GeoMath.ProjectPoint(faf, new TrueHeading(course + 180), 14.0);
        return (GeoMath.ProjectPoint(outside, new TrueHeading(course - 90), 6.0), new TrueHeading(course + angle));
    }
}
