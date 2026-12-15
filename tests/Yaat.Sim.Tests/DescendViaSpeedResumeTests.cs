using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Simulation;
using OakesHarness = Yaat.Sim.Tests.Simulation.DescendViaSupersedesEarlierAltitudeTests.Harness;

namespace Yaat.Sim.Tests;

/// <summary>
/// Speeds around a via clearance and "resume normal speed" (7110.65 5-7-1; AIM 4-4-12.f, 5-4-1 NOTE 2): a climb via or
/// descend via cancels any speed assigned before it unless restated with it, and "resume normal speed" hands the speed
/// back to the procedure's published restrictions. Real KOAK navdata and a generated jet on the real OAKES3 STAR
/// (OAKES 280, GRUDG 260, then SULRR 250 / LOHGN 200 or FFIST 200), and an airborne jet on the real KSFO WESLA5 SID
/// (WESLA 230).
/// </summary>
public class DescendViaSpeedResumeTests
{
    /// <summary>Speed snap the physics settles within (<c>FlightPhysics.SpeedSnapKts</c>).</summary>
    private const double SnapKts = 2.0;

    /// <summary>How far under an at-or-below published speed still counts as flying that speed rather than an assigned one.</summary>
    private const double ResumedMarginKts = 10.0;

    /// <summary>How far over a crossing speed a crossing may still be, 7110.65 5-7-1.g NOTE 1's ±10 knots.</summary>
    private const double CrossingToleranceKts = 10.0;

    /// <summary>KIAH DOOBI3's fix with a published "230 knots or above" minimum, and the 210-knot fix after it.</summary>
    private const string Hhart = "HHART";

    private const string Boppr = "BOPPR";
    private const int GrudgPublishedKts = 260;
    private const int HhartFloorKts = 230;

    private readonly ITestOutputHelper _output;

    public DescendViaSpeedResumeTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    // --- RNS (verification) ---

    [Fact]
    public void ResumeNormalSpeed_AfterSlowSpeed_CrossesTheNextPublishedSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "DVIA");
        SendOk(harness, "SPD 210");
        Tick(harness, 30);
        SendOk(harness, "RNS");

        NavigationTarget fix = NextSpeedRestrictedFix(aircraft);
        CifpSpeedRestriction published = fix.SpeedRestriction!;
        (double crossingIas, _) = TickUntilPassed(harness, fix.Name);

        Assert.Null(aircraft.Targets.AssignedSpeed);
        Assert.False(aircraft.Targets.HasExplicitSpeedCommand);
        AssertFliesPublished(fix.Name, published, crossingIas);
    }

    /// <summary>
    /// AIM 5-4-1 NOTE 2: past a fix with a published "at" or "at or below" speed the pilot keeps that speed until ATC intervenes
    /// or the next restriction. "SPD lower, RNS" on the leg after it must not take the aircraft above the speed it crossed.
    /// </summary>
    [Fact]
    public void ResumeNormalSpeed_AfterCrossedPublishedSpeed_DoesNotExceedItBeforeTheNextRestriction()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "DVIA");
        NavigationTarget crossed = NextSpeedRestrictedFix(aircraft);
        CifpSpeedRestriction crossedSpeed = crossed.SpeedRestriction!;
        Assert.NotEqual(CifpSpeedRestrictionType.AtOrAbove, crossedSpeed.Type);
        TickUntilPassed(harness, crossed.Name);
        _output.WriteLine(
            $"Crossed {crossed.Name} ({crossedSpeed.SpeedKts}) at {aircraft.IndicatedAirspeed:F0}, ceiling {aircraft.Targets.SpeedCeiling}"
        );

        SendOk(harness, $"SPD {crossedSpeed.SpeedKts - 30}");
        Tick(harness, 20);
        SendOk(harness, "RNS");

        NavigationTarget next = NextSpeedRestrictedFix(aircraft);
        (_, double maxIas) = TickUntilPassed(harness, next.Name);

        Assert.True(
            maxIas <= crossedSpeed.SpeedKts + SnapKts,
            $"After RNS the aircraft reached {maxIas:F0} kt before {next.Name}, above the {crossedSpeed.SpeedKts} kt it crossed {crossed.Name} at"
        );
    }

    /// <summary>
    /// The pinned rule: RNS ("resume normal speed") clears the ATC speed fields but leaves a DSR in place
    /// (<see cref="AircraftProcedure.SpeedRestrictionsDeleted"/>), so after "DSR", "RNS" the published speeds stay deleted
    /// and the aircraft flies the default schedule past the next restriction. RPS is the command that undoes a DSR.
    /// </summary>
    [Fact]
    public void DeleteSpeedRestrictions_ThenResumeNormalSpeed_StaysDeleted()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "DVIA");
        SendOk(harness, "DSR");
        Tick(harness, 5);
        SendOk(harness, "RNS");

        NavigationTarget fix = NextSpeedRestrictedFix(aircraft);
        CifpSpeedRestriction published = fix.SpeedRestriction!;
        (double crossingIas, _) = TickUntilPassed(harness, fix.Name);

        Assert.True(aircraft.Procedure.SpeedRestrictionsDeleted);
        Assert.True(
            crossingIas > published.SpeedKts + SnapKts,
            $"Crossed {fix.Name} at {crossingIas:F0} kt, within its published {published.SpeedKts}: DSR, RNS resumed the published speeds"
        );
    }

    // --- RPS: resume published speed ---

    [Fact]
    public void ResumePublishedSpeed_AfterDeleteSpeedRestrictions_FliesThePublishedSpeedsAgain()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "DVIA");
        SendOk(harness, "DSR");
        SendOk(harness, "RPS");

        Assert.False(aircraft.Procedure.SpeedRestrictionsDeleted);
        NavigationTarget fix = NextSpeedRestrictedFix(aircraft);
        CifpSpeedRestriction published = fix.SpeedRestriction!;
        (double crossingIas, _) = TickUntilPassed(harness, fix.Name);
        AssertFliesPublished(fix.Name, published, crossingIas);
    }

    /// <summary>
    /// The planner ends its slowdown where the fix sequences, inside the sequencing threshold before the fix itself, so
    /// the aircraft is at GRUDG's published 260 when GRUDG sequences, not still slowing toward it (YAAT-1367).
    /// </summary>
    [Fact]
    public void ResumePublishedSpeed_AfterDeleteSpeedRestrictions_IsAtThePublishedSpeedWhenTheFixSequences()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        SendOk(harness, "DVIA");
        SendOk(harness, "DSR");
        SendOk(harness, "RPS");

        NavigationTarget fix = NextSpeedRestrictedFix(harness.Aircraft);
        Assert.Equal("GRUDG", fix.Name);
        Assert.Equal(GrudgPublishedKts, fix.SpeedRestriction!.SpeedKts);
        AssertCrossesGrudgAtThePublishedSpeed(harness);
    }

    /// <summary>
    /// On a descend via the aircraft keeps its present speed and the planner slows it to cross GRUDG at its published 260
    /// (7110.65 5-7-1.g NOTE 3; AIM 5-4-1.a.2(a) NOTE 2): the clearance itself does not target 260 tens of miles early
    /// (YAAT-1367).
    /// </summary>
    [Fact]
    public void DescendVia_FarFromAnAtOrBelowSpeedFix_LeavesTheSlowdownToThePlanner()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        Assert.True(aircraft.IndicatedAirspeed > GrudgPublishedKts + SnapKts, $"The harness starts at {aircraft.IndicatedAirspeed:F0} kt");
        _output.WriteLine($"TargetSpeed before DVIA: {aircraft.Targets.TargetSpeed}");

        SendOk(harness, "DVIA");

        // A level STAR spawn carries GRUDG's published 260 with the slowdown left to the planner (null this far out, the
        // line logged above), and the clearance itself targets nothing either, so the planner owns the slowdown.
        Assert.Equal(GrudgPublishedKts, RouteFix(aircraft, "GRUDG").SpeedRestriction?.SpeedKts);
        Assert.Null(aircraft.Targets.TargetSpeed);
        AssertCrossesGrudgAtThePublishedSpeed(harness);
    }

    /// <summary>Ticks until GRUDG sequences and asserts the speed then is at most its published 260.</summary>
    private void AssertCrossesGrudgAtThePublishedSpeed(OakesHarness harness)
    {
        (double crossingIas, _) = TickUntilPassed(harness, "GRUDG");
        Assert.True(crossingIas <= GrudgPublishedKts + SnapKts, $"GRUDG sequenced at {crossingIas:F1} kt, above its published {GrudgPublishedKts}");
    }

    /// <summary>As <see cref="ResumeNormalSpeed_AfterCrossedPublishedSpeed_DoesNotExceedItBeforeTheNextRestriction"/>, with RPS.</summary>
    [Fact]
    public void ResumePublishedSpeed_AfterCrossedPublishedSpeed_DoesNotExceedItBeforeTheNextRestriction()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "DVIA");
        NavigationTarget crossed = NextSpeedRestrictedFix(aircraft);
        CifpSpeedRestriction crossedSpeed = crossed.SpeedRestriction!;
        Assert.NotEqual(CifpSpeedRestrictionType.AtOrAbove, crossedSpeed.Type);
        TickUntilPassed(harness, crossed.Name);

        SendOk(harness, $"SPD {crossedSpeed.SpeedKts - 30}");
        Tick(harness, 20);
        SendOk(harness, "RPS");

        NavigationTarget next = NextSpeedRestrictedFix(aircraft);
        (_, double maxIas) = TickUntilPassed(harness, next.Name);

        Assert.True(
            maxIas <= crossedSpeed.SpeedKts + SnapKts,
            $"After RPS the aircraft reached {maxIas:F0} kt before {next.Name}, above the {crossedSpeed.SpeedKts} kt it crossed {crossed.Name} at"
        );
    }

    // --- A STAR clearance carries its published speeds with no "descend via" (YAAT-1366; 7110.65 5-7-1.d NOTE) ---

    /// <summary>
    /// A STAR clearance authorizes its published speeds with or without "descend via" (7110.65 5-7-1.d NOTE; AIM
    /// 5-4-1.a.2(a) NOTE 1): the route carries GRUDG's 260 and the aircraft crosses it there, while the STAR's published
    /// altitudes stay unauthorized and it holds its level 16,000.
    /// </summary>
    [Fact]
    public void NoDescendVia_OakesStar_CrossesGrudgAtThePublishedSpeed()
    {
        OakesHarness harness = BuildOakesRw12Harness();
        AircraftState aircraft = harness.Aircraft;

        NavigationTarget grudg = RouteFix(aircraft, "GRUDG");
        Assert.NotNull(grudg.SpeedRestriction);
        Assert.Equal(GrudgPublishedKts, grudg.SpeedRestriction.SpeedKts);
        Assert.Null(grudg.AltitudeRestriction);
        Assert.False(aircraft.Procedure.StarViaMode);

        (double crossingIas, _) = TickUntilPassed(harness, "GRUDG");
        Assert.True(
            crossingIas <= GrudgPublishedKts + CrossingToleranceKts,
            $"GRUDG sequenced at {crossingIas:F1} kt, above its published {GrudgPublishedKts}"
        );
        Assert.InRange(aircraft.Altitude, 16000 - 100, 16000 + 100);
    }

    /// <summary>
    /// A level STAR spawn keeps its present speed toward GRUDG and the planner slows it just in time to cross at the
    /// published 260, as on a descend via (7110.65 5-7-1.g NOTE 3; AIM 5-4-1.a.2(a) NOTE 2): sequencing OAKES with GRUDG
    /// 24 nm ahead does not target 260.
    /// </summary>
    [Fact]
    public void NoDescendVia_OakesStar_KeepsItsSpeedUntilThePlannerSlowsForGrudg()
    {
        const double PlannerWindowNm = 5.0;
        OakesHarness harness = BuildOakesRw12Harness();
        AircraftState aircraft = harness.Aircraft;

        for (int t = 0; t <= 1800; t++)
        {
            if (!aircraft.Targets.NavigationRoute.Exists(f => f.Name.Equals("GRUDG", StringComparison.OrdinalIgnoreCase)))
            {
                Assert.True(
                    aircraft.IndicatedAirspeed <= GrudgPublishedKts + SnapKts,
                    $"GRUDG sequenced at {aircraft.IndicatedAirspeed:F1} kt, above its published {GrudgPublishedKts}"
                );
                return;
            }

            double grudgNm = RouteDistanceNm(aircraft, "GRUDG");
            if (grudgNm > PlannerWindowNm)
            {
                Assert.True(
                    ((aircraft.Targets.TargetSpeed ?? double.MaxValue) > GrudgPublishedKts + SnapKts)
                        && (aircraft.IndicatedAirspeed > GrudgPublishedKts + SnapKts),
                    $"{grudgNm:F1} nm before GRUDG ({t} s past OAKES): target {aircraft.Targets.TargetSpeed}, IAS {aircraft.IndicatedAirspeed:F1} kt;"
                        + $" the slowdown for its {GrudgPublishedKts} belongs to the planner's last few miles"
                );
            }

            harness.Engine.TickOneSecond();
        }

        Assert.Fail("The aircraft did not pass GRUDG within 1800 s");
    }

    /// <summary>
    /// The same for the TOOOL-to-FFIST pair: sequencing TOOOL with FFIST 18 nm ahead does not target FFIST's published
    /// speed, and the planner slows the aircraft to cross it there (7110.65 5-7-1.g NOTE 3; AIM 5-4-1.a.2(a) NOTE 2).
    /// </summary>
    [Fact]
    public void NoDescendVia_OakesStar_KeepsItsSpeedUntilThePlannerSlowsForFfist()
    {
        const double PlannerWindowNm = 5.0;
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        CifpSpeedRestriction? ffist = RouteFix(aircraft, "FFIST").SpeedRestriction;
        Assert.NotNull(ffist);
        int ffistKts = ffist.SpeedKts;
        bool toolSequenced = false;

        for (int t = 0; t <= 1800; t++)
        {
            if (!aircraft.Targets.NavigationRoute.Exists(f => f.Name.Equals("FFIST", StringComparison.OrdinalIgnoreCase)))
            {
                Assert.True(
                    aircraft.IndicatedAirspeed <= ffistKts + SnapKts,
                    $"FFIST sequenced at {aircraft.IndicatedAirspeed:F1} kt, above its published {ffistKts}"
                );
                return;
            }

            double ffistNm = RouteDistanceNm(aircraft, "FFIST");
            if (toolSequenced && (ffistNm > PlannerWindowNm))
            {
                Assert.True(
                    ((aircraft.Targets.TargetSpeed ?? double.MaxValue) > ffistKts + SnapKts) && (aircraft.IndicatedAirspeed > ffistKts + SnapKts),
                    $"{ffistNm:F1} nm before FFIST ({t} s): target {aircraft.Targets.TargetSpeed}, IAS {aircraft.IndicatedAirspeed:F1} kt; "
                        + $"the slowdown for its {ffistKts} belongs to the planner's last few miles"
                );
            }

            if (!aircraft.Targets.NavigationRoute.Exists(f => f.Name.Equals("TOOOL", StringComparison.OrdinalIgnoreCase)))
            {
                toolSequenced = true;
            }

            harness.Engine.TickOneSecond();
        }

        Assert.Fail("The aircraft did not pass FFIST within 1800 s");
    }

    /// <summary>
    /// A deleted speed restriction stays honoured through a published fix (7110.65 5-7-1.e NOTE): after DSR the aircraft
    /// crosses GRUDG above its published 260.
    /// </summary>
    [Fact]
    public void NoDescendVia_OakesStar_Dsr_KeepsItsSpeedThroughGrudg()
    {
        OakesHarness harness = BuildOakesRw12Harness();
        AircraftState aircraft = harness.Aircraft;

        Assert.Equal(GrudgPublishedKts, RouteFix(aircraft, "GRUDG").SpeedRestriction!.SpeedKts);
        SendOk(harness, "DSR");

        (double crossingIas, _) = TickUntilPassed(harness, "GRUDG");
        Assert.True(
            crossingIas >= GrudgPublishedKts + CrossingToleranceKts,
            $"After DSR GRUDG sequenced at {crossingIas:F1} kt, below {GrudgPublishedKts + CrossingToleranceKts:F0}"
        );
    }

    /// <summary>
    /// Joining a STAR by "JARR" with no descend via keeps its published speeds on the route (7110.65 5-7-1.d NOTE), so the
    /// clearance loads GRUDG's 260 without enabling descend-via mode.
    /// </summary>
    [Fact]
    public void Jarr_NoDescendVia_RouteCarriesThePublishedSpeeds()
    {
        OakesHarness harness = BuildOakesRw12Harness();
        AircraftState aircraft = harness.Aircraft;

        SendOk(harness, "JARR OAKES3");

        NavigationTarget grudg = RouteFix(aircraft, "GRUDG");
        Assert.NotNull(grudg.SpeedRestriction);
        Assert.Equal(GrudgPublishedKts, grudg.SpeedRestriction.SpeedKts);
        Assert.False(aircraft.Procedure.StarViaMode);
    }

    /// <summary>
    /// A level STAR spawn has the STAR active, so a direct still truncates the STAR's own route and keeps its published
    /// speeds (7110.65 5-7-1.d NOTE): GRUDG carries its 260 through a direct. A plain DCT refuses a fix that is not on
    /// the filed route, so the test forces it with DCTF, which reaches the same route-preserving branch.
    /// </summary>
    [Fact]
    public void NoDescendVia_DirectToAPublishedFix_KeepsItsSpeed()
    {
        OakesHarness harness = BuildOakesRw12Harness();
        AircraftState aircraft = harness.Aircraft;

        SendOk(harness, "DCTF GRUDG");

        NavigationTarget grudg = RouteFix(aircraft, "GRUDG");
        Assert.NotNull(grudg.SpeedRestriction);
        Assert.Equal(GrudgPublishedKts, grudg.SpeedRestriction.SpeedKts);
    }

    // --- DVIA / CVIA cancel an earlier speed (7110.65 5-7-1) ---

    [Fact]
    public void DescendVia_AfterEarlierSpeed_CancelsItAndFliesThePublishedSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 210");
        Tick(harness, 5);
        SendOk(harness, "DVIA");

        Assert.Null(aircraft.Targets.AssignedSpeed);
        Assert.False(aircraft.Targets.HasExplicitSpeedCommand);

        NavigationTarget fix = NextSpeedRestrictedFix(aircraft);
        CifpSpeedRestriction published = fix.SpeedRestriction!;
        (double crossingIas, _) = TickUntilPassed(harness, fix.Name);
        AssertFliesPublished(fix.Name, published, crossingIas);
    }

    [Fact]
    public void ClimbVia_AfterEarlierSpeed_CancelsItAndFliesThePublishedSpeed()
    {
        SimulationEngine engine = NewEngine("SFO");
        AircraftState aircraft = BuildWeslaDeparture();
        engine.World.AddAircraft(aircraft);
        var harness = new OakesHarness(engine, aircraft);

        SendOk(harness, "SPD 210");
        Tick(harness, 5);
        SendOk(harness, "CVIA");

        Assert.Null(aircraft.Targets.AssignedSpeed);
        Assert.False(aircraft.Targets.HasExplicitSpeedCommand);

        NavigationTarget fix = NextSpeedRestrictedFix(aircraft);
        CifpSpeedRestriction published = fix.SpeedRestriction!;
        (double crossingIas, _) = TickUntilPassed(harness, fix.Name);
        AssertUnderPublishedMaximum(fix.Name, published, crossingIas);
    }

    /// <summary>A climb via after "delete speed restrictions" puts the SID's published speeds back in force, as a descend via does.</summary>
    [Fact]
    public void DeleteSpeedRestrictions_ThenClimbVia_ResumesPublishedSpeeds()
    {
        SimulationEngine engine = NewEngine("SFO");
        AircraftState aircraft = BuildWeslaDeparture();
        engine.World.AddAircraft(aircraft);
        var harness = new OakesHarness(engine, aircraft);

        SendOk(harness, "DSR");
        SendOk(harness, "CVIA");

        Assert.False(aircraft.Procedure.SpeedRestrictionsDeleted);
        NavigationTarget fix = NextSpeedRestrictedFix(aircraft);
        CifpSpeedRestriction published = fix.SpeedRestriction!;
        (double crossingIas, _) = TickUntilPassed(harness, fix.Name);
        AssertUnderPublishedMaximum(fix.Name, published, crossingIas);
    }

    /// <summary>A speed restated with the via clearance stands (7110.65 5-7-1.c).</summary>
    [Fact]
    public void DescendVia_SameTransmissionSpeed_KeepsIt()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 210, DVIA");

        Assert.Equal(210, aircraft.Targets.AssignedSpeed);
        Assert.True(aircraft.Targets.HasExplicitSpeedCommand);

        NavigationTarget fix = NextSpeedRestrictedFix(aircraft);
        (double crossingIas, _) = TickUntilPassed(harness, fix.Name);
        Assert.InRange(crossingIas, 210 - SnapKts, 210 + SnapKts);
    }

    [Fact]
    public void DescendViaWithFixSpeed_SetsTheFixSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        // Past OAKES the route is GRUDG (260 once the STAR's speeds apply), then BANND, which publishes none.
        NavigationTarget fix = aircraft.Targets.NavigationRoute[1];
        SendOk(harness, $"DVIA SPD 230 {fix.Name}");

        Assert.Equal(new CifpSpeedRestriction(230, CifpSpeedRestrictionType.AtOrBelow), fix.SpeedRestriction);
        (double crossingIas, _) = TickUntilPassed(harness, fix.Name);
        Assert.True(crossingIas <= 230 + SnapKts, $"Crossed {fix.Name} at {crossingIas:F0} kt, above the 230 assigned there");
    }

    /// <summary>A "DVIA SPD n FIX" naming a fix off the route is refused before it cancels anything.</summary>
    [Fact]
    public void DescendViaWithFixSpeed_UnknownFix_FailsBeforeCancellingTheSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 210");
        // OAKES is the STAR's entry fix, already behind the aircraft.
        CommandResult result = Send(harness, "DVIA SPD 230 OAKES");
        _output.WriteLine($"DVIA SPD 230 OAKES -> {result.Message}");

        Assert.False(result.Success);
        Assert.Contains("not found in current route", result.Message);
        Assert.Equal(210, aircraft.Targets.AssignedSpeed);
        Assert.True(aircraft.Targets.HasExplicitSpeedCommand);
        Assert.False(aircraft.Procedure.StarViaMode);
    }

    /// <summary>
    /// As <see cref="DescendViaWithFixSpeed_UnknownFix_FailsBeforeCancellingTheSpeed"/>, from a conditional block, which the
    /// dispatch dry run does not check: the "DVIA SPD n FIX" fires at its trigger and is refused there before it cancels
    /// the speed.
    /// </summary>
    [Fact]
    public void DeferredDescendViaWithFixSpeed_UnknownFix_FailsBeforeCancellingTheSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 210");
        string trigger = aircraft.Targets.NavigationRoute[0].Name;
        // OAKES is the STAR's entry fix, already behind the aircraft.
        SendOk(harness, $"AT {trigger} DVIA SPD 230 OAKES");
        TickUntilPassed(harness, trigger);
        Tick(harness, 5);

        Assert.Equal(210, aircraft.Targets.AssignedSpeed);
        Assert.True(aircraft.Targets.HasExplicitSpeedCommand);
        Assert.False(aircraft.Procedure.StarViaMode);
    }

    /// <summary>
    /// Decision 9: a "DVIA SPD n FIX" speed is the controller's, not a published one, so crossing it leaves the
    /// last-crossed published speed alone and a later RNS does not hold it as the ceiling.
    /// </summary>
    [Fact]
    public void DescendViaWithFixSpeed_ThenResumeNormalSpeed_DoesNotHoldTheControllerSpeedAsPublished()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        NavigationTarget fix = aircraft.Targets.NavigationRoute[1];
        SendOk(harness, $"DVIA SPD 230 {fix.Name}");
        TickUntilPassed(harness, fix.Name);
        SendOk(harness, "RNS");

        Assert.NotEqual(230, aircraft.Procedure.LastCrossedPublishedSpeedKts);
        Assert.NotEqual(230, aircraft.Targets.SpeedCeiling);
    }

    // --- A re-issued DVIA keeps the crossed published ceiling (decision 5) ---

    [Fact]
    public void DescendVia_ReissuedPastACrossedPublishedSpeed_NeverExceedsItBeforeTheNextRestriction()
    {
        if (PastFirstPublishedSpeed() is not var (harness, crossed))
        {
            return;
        }

        SendOk(harness, "DVIA");
        Assert.Equal(crossed.SpeedKts, harness.Aircraft.Targets.SpeedCeiling);
        NavigationTarget next = NextSpeedRestrictedFix(harness.Aircraft);
        (_, double maxIas) = TickUntilPassed(harness, next.Name);

        Assert.True(
            maxIas <= crossed.SpeedKts + CrossingToleranceKts,
            $"After the second DVIA the aircraft reached {maxIas:F0} kt before {next.Name}, above the {crossed.SpeedKts} kt it crossed"
        );
    }

    // --- Controller-set crossing speeds apply under an assigned speed (decision 6) ---

    [Fact]
    public void AssignedSpeed_ThenCfixWithSpeedTwoFixesAhead_CrossesAtTheCfixSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 250");
        Tick(harness, 5);
        NavigationTarget fix = aircraft.Targets.NavigationRoute[1];
        SendOk(harness, $"CFIX {fix.Name} 160 210");

        (double crossingIas, _) = TickUntilPassed(harness, fix.Name);
        Assert.InRange(crossingIas, 210 - CrossingToleranceKts, 210 + CrossingToleranceKts);
    }

    [Fact]
    public void AssignedSpeed_ThenConstrainedDctfWithSpeedTwoFixesAhead_CrossesAtTheDctfSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 250");
        Tick(harness, 5);
        NavigationTarget first = aircraft.Targets.NavigationRoute[0];
        NavigationTarget second = aircraft.Targets.NavigationRoute[1];
        CommandResult result = CommandDispatcher.Dispatch(
            ConstrainedDirect(first, second, 16000, 210),
            aircraft,
            TestDispatch.Context(Random.Shared)
        );
        Assert.True(result.Success, result.Message);

        (double crossingIas, _) = TickUntilPassed(harness, second.Name);
        Assert.InRange(crossingIas, 210 - CrossingToleranceKts, 210 + CrossingToleranceKts);
    }

    // --- Controller crossing speeds planned under an assigned speed (YAAT-1828) ---

    [Fact]
    public void AssignedSpeed_ThenCfixSpeedOnTheFirstFix_CrossesAtTheCfixSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 300");
        Tick(harness, 5);
        NavigationTarget fix = aircraft.Targets.NavigationRoute[0];
        SendOk(harness, $"CFIX {fix.Name} 160 250");

        (double crossingIas, _) = TickUntilPassed(harness, fix.Name);
        Assert.InRange(crossingIas, 250 - CrossingToleranceKts, 250 + CrossingToleranceKts);
    }

    [Fact]
    public void AssignedSpeed_ThenConstrainedDctfFirstFixSpeed_CrossesTheFirstFixAtTheDctfSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 300");
        Tick(harness, 5);
        NavigationTarget first = aircraft.Targets.NavigationRoute[0];
        NavigationTarget second = aircraft.Targets.NavigationRoute[1];
        var direct = new ConstrainedForceDirectToCommand(
            [
                new ResolvedFix(first.Name, first.Position.Lat, first.Position.Lon),
                new ResolvedFix(second.Name, second.Position.Lat, second.Position.Lon),
            ],
            new Dictionary<int, ConstrainedFixAltitude> { [1] = new(16000, CrossFixAltitudeType.At) },
            new Dictionary<int, int> { [0] = 210 },
            null
        );
        CommandResult result = CommandDispatcher.Dispatch(direct, aircraft, TestDispatch.Context(Random.Shared));
        Assert.True(result.Success, result.Message);

        (double crossingIas, _) = TickUntilPassed(harness, first.Name);
        Assert.InRange(crossingIas, 210 - CrossingToleranceKts, 210 + CrossingToleranceKts);
    }

    [Fact]
    public void AssignedSpeed_ThenCfixSpeedOnTheSecondFix_HoldsTheAssignedSpeedUntilTheSlowdown()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 300");
        Tick(harness, 5);
        NavigationTarget first = aircraft.Targets.NavigationRoute[0];
        NavigationTarget second = aircraft.Targets.NavigationRoute[1];
        SendOk(harness, $"CFIX {second.Name} 160 250");
        double decelRate = AircraftPerformance.DecelRate(aircraft.AircraftType, AircraftCategorization.Categorize(aircraft.AircraftType));

        (double iasAtFirst, _) = TickUntilPassed(harness, first.Name);
        AssertHoldsTheAssignedSpeed(aircraft, second.Name, iasAtFirst, decelRate, $"at {first.Name}");

        Tick(harness, 30);
        AssertHoldsTheAssignedSpeed(aircraft, second.Name, aircraft.IndicatedAirspeed, decelRate, $"30 s past {first.Name}");

        (double crossingIas, _) = TickUntilPassed(harness, second.Name);
        Assert.InRange(crossingIas, 250 - CrossingToleranceKts, 250 + CrossingToleranceKts);
    }

    [Fact]
    public void AssignedSpeed_ThenStarPublishedSpeed_IsNotPlanned()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        SendOk(harness, "SPD 280");

        (double crossingIas, _) = TickUntilPassed(harness, "GRUDG");
        Assert.True(crossingIas >= 270, $"The aircraft crossed GRUDG at {crossingIas:F0} kt under SPD 280, below 270");
    }

    [Fact]
    public void AssignedSpeed_PublishedSpeedBeforeAControllerCrossing_PlansOnlyTheCrossing()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 300");
        List<NavigationTarget> route = aircraft.Targets.NavigationRoute;
        int grudg = route.FindIndex(f => f.Name.Equals("GRUDG", StringComparison.OrdinalIgnoreCase));
        Assert.True(grudg >= 0, "GRUDG is not on the route");
        NavigationTarget later = route[grudg + 1];
        SendOk(harness, $"CFIX {later.Name} 160 230");

        (double iasAtGrudg, _) = TickUntilPassed(harness, "GRUDG");
        Assert.True(iasAtGrudg >= 290, $"The aircraft crossed GRUDG at {iasAtGrudg:F0} kt under SPD 300, below 290");
        double decelRate = AircraftPerformance.DecelRate(aircraft.AircraftType, AircraftCategorization.Categorize(aircraft.AircraftType));
        double remainingNm = RouteDistanceNm(aircraft, later.Name);
        double slowdownBoundNm = 2 * aircraft.GroundSpeed * ((300 - 230) / decelRate) * 1.1 / 3600;
        _output.WriteLine($"At GRUDG: {remainingNm:F1} nm to {later.Name}, bound {slowdownBoundNm:F1} nm");
        Assert.True(
            remainingNm > slowdownBoundNm,
            $"At GRUDG only {remainingNm:F1} nm remain to {later.Name}, inside the {slowdownBoundNm:F1} nm bound: the leg is too short"
        );

        (double crossingIas, _) = TickUntilPassed(harness, later.Name);
        Assert.InRange(crossingIas, 230 - CrossingToleranceKts, 230 + CrossingToleranceKts);
    }

    [Fact]
    public void AssignedSpeed_ThenCfixSpeedAboveTheAssignedSpeed_AcceleratesAndCrossesAtIt()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 210");
        Tick(harness, 5);
        NavigationTarget fix = aircraft.Targets.NavigationRoute[1];
        SendOk(harness, $"CFIX {fix.Name} 160 250");

        (double crossingIas, _) = TickUntilPassed(harness, fix.Name);
        Assert.InRange(crossingIas, 250 - CrossingToleranceKts, 250 + CrossingToleranceKts);
    }

    [Fact]
    public void CfixSpeedThenSpdInOneTransmission_HoldsTheAssignedSpeedUntilTheSlowdown()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        NavigationTarget first = aircraft.Targets.NavigationRoute[0];
        NavigationTarget second = aircraft.Targets.NavigationRoute[1];
        SendOk(harness, $"CFIX {second.Name} 160 250, SPD 300");
        double decelRate = AircraftPerformance.DecelRate(aircraft.AircraftType, AircraftCategorization.Categorize(aircraft.AircraftType));

        (double iasAtFirst, _) = TickUntilPassed(harness, first.Name);
        AssertHoldsTheAssignedSpeed(aircraft, second.Name, iasAtFirst, decelRate, $"at {first.Name}");

        Tick(harness, 30);
        AssertHoldsTheAssignedSpeed(aircraft, second.Name, aircraft.IndicatedAirspeed, decelRate, $"30 s past {first.Name}");

        (double crossingIas, _) = TickUntilPassed(harness, second.Name);
        Assert.InRange(crossingIas, 250 - CrossingToleranceKts, 250 + CrossingToleranceKts);
    }

    [Fact]
    public void AssignedSpeedFloor_ThenCfixSpeedBelowIt_KeepsTheFloor()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 280+");
        NavigationTarget fix = aircraft.Targets.NavigationRoute[1];
        SendOk(harness, $"CFIX {fix.Name} 160 250");
        double decelRate = AircraftPerformance.DecelRate(aircraft.AircraftType, AircraftCategorization.Categorize(aircraft.AircraftType));

        // Before the fix sequences (its revert puts 280 back past it), inside the 280 -> 250 slowdown window: the planner
        // has reached the crossing and must have kept the floor rather than given way to the lower speed.
        bool inWindow = false;
        for (int t = 1; (t <= 1800) && !inWindow; t++)
        {
            harness.Engine.TickOneSecond();
            List<NavigationTarget> route = aircraft.Targets.NavigationRoute;
            Assert.True(route.Exists(f => f.Name == fix.Name), $"{fix.Name} sequenced before its slowdown window was reached");
            double windowNm = aircraft.GroundSpeed * ((280 - 250) / decelRate) * 1.1 / 3600;
            inWindow = (route[0].Name == fix.Name) && (RouteDistanceNm(aircraft, fix.Name) <= windowNm);
        }

        Assert.True(inWindow, $"{fix.Name}'s slowdown window was not reached within 1800 s");
        _output.WriteLine(
            $"In the window, {RouteDistanceNm(aircraft, fix.Name):F1} nm before {fix.Name}: floor {aircraft.Targets.SpeedFloor}, target {aircraft.Targets.TargetSpeed}"
        );
        Assert.Equal(280, aircraft.Targets.SpeedFloor);
        Assert.True(
            (aircraft.Targets.TargetSpeed is null) || (aircraft.Targets.TargetSpeed >= 280),
            $"The target fell to {aircraft.Targets.TargetSpeed} kt, below the assigned 280 floor"
        );
        Assert.True(
            aircraft.IndicatedAirspeed >= 278,
            $"The aircraft flew {aircraft.IndicatedAirspeed:F0} kt in the window, below the assigned 280 floor"
        );

        (double crossingIas, _) = TickUntilPassed(harness, fix.Name);
        Assert.True(crossingIas >= 270, $"The aircraft crossed {fix.Name} at {crossingIas:F0} kt, below the assigned 280 floor");
    }

    /// <summary>
    /// Asserts the aircraft still holds the assigned 300 kt while <paramref name="fixName"/> lies beyond twice the
    /// distance the slowdown to 250 kt takes at the present ground speed, with the planner's 1.1 margin.
    /// </summary>
    private void AssertHoldsTheAssignedSpeed(AircraftState aircraft, string fixName, double ias, double decelRate, string where)
    {
        double remainingNm = RouteDistanceNm(aircraft, fixName);
        double slowdownBoundNm = 2 * aircraft.GroundSpeed * ((300 - 250) / decelRate) * 1.1 / 3600;
        _output.WriteLine($"{where}: {remainingNm:F1} nm to {fixName}, bound {slowdownBoundNm:F1} nm, IAS {ias:F0} kt");
        Assert.True(
            remainingNm > slowdownBoundNm,
            $"{where} only {remainingNm:F1} nm remain to {fixName}, inside the {slowdownBoundNm:F1} nm bound: the leg is too short"
        );
        Assert.True(ias >= 295, $"{where} the aircraft flew {ias:F0} kt, {remainingNm:F1} nm before {fixName}, below the assigned 300");
    }

    // --- A speed restated in the same block (decision 7) ---

    [Fact]
    public void Mach_ThenDvia_SameBlock_KeepsTheMach()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        SendOk(harness, "MACH 62, DVIA");

        Assert.Equal(0.62, harness.Aircraft.Targets.TargetMach);
    }

    [Fact]
    public void CfixWithSpeed_AndDvia_EitherOrder_EndTheSame()
    {
        if ((BuildHarness() is not { } cfixFirst) || (BuildHarness() is not { } dviaFirst))
        {
            return;
        }

        string fixName = cfixFirst.Aircraft.Targets.NavigationRoute[0].Name;
        SendOk(cfixFirst, $"CFIX {fixName} 110 230, DVIA");
        SendOk(dviaFirst, $"DVIA, CFIX {fixName} 110 230");

        ControlTargets a = cfixFirst.Aircraft.Targets;
        ControlTargets b = dviaFirst.Aircraft.Targets;
        Assert.Equal(230, a.AssignedSpeed);
        Assert.Equal(a.AssignedSpeed, b.AssignedSpeed);
        Assert.Equal(a.TargetSpeed, b.TargetSpeed);
        Assert.Equal(a.SpeedCeiling, b.SpeedCeiling);
        Assert.Equal(a.SpeedFloor, b.SpeedFloor);
        Assert.Equal(a.TargetMach, b.TargetMach);
        Assert.Equal(a.HasExplicitSpeedCommand, b.HasExplicitSpeedCommand);
        Assert.Equal(a.SpeedCommandIsControllerIssued, b.SpeedCommandIsControllerIssued);
        Assert.Equal(cfixFirst.Aircraft.Procedure.SpeedRestrictionsDeleted, dviaFirst.Aircraft.Procedure.SpeedRestrictionsDeleted);

        TickUntilPassed(cfixFirst, fixName);
        TickUntilPassed(dviaFirst, fixName);
        Assert.Equal(GrudgPublishedKts, cfixFirst.Aircraft.Procedure.LastProcedureSpeedKts);
        Assert.Equal(GrudgPublishedKts, dviaFirst.Aircraft.Procedure.LastProcedureSpeedKts);
    }

    /// <summary>
    /// A crossing speed in the via clearance's own block restates only that crossing, not a speed assigned before the
    /// block (7110.65 5-7-1.c, d): after "SPD 250", either order of "CFIX X 110 230, DVIA" cancels the 250, keeps the 230
    /// at X and flies the published speed at the next speed fix after X.
    /// </summary>
    [Fact]
    public void EarlierSpeed_ThenCfixWithSpeedAndDvia_EitherOrder_CancelsTheEarlierSpeed()
    {
        if ((BuildHarness() is not { } cfixFirst) || (BuildHarness() is not { } dviaFirst))
        {
            return;
        }

        string fixName = cfixFirst.Aircraft.Targets.NavigationRoute[0].Name;
        OakesHarness[] harnesses = [cfixFirst, dviaFirst];
        foreach (OakesHarness harness in harnesses)
        {
            SendOk(harness, "SPD 250");
            Tick(harness, 5);
        }

        SendOk(cfixFirst, $"CFIX {fixName} 110 230, DVIA");
        SendOk(dviaFirst, $"DVIA, CFIX {fixName} 110 230");
        AssertSameAssignedSpeedState(cfixFirst.Aircraft, dviaFirst.Aircraft);

        foreach (OakesHarness harness in harnesses)
        {
            ControlTargets targets = harness.Aircraft.Targets;
            NavigationTarget fix = targets.NavigationRoute[0];
            Assert.False(targets.HasExplicitSpeedCommand);
            Assert.False(targets.SpeedCommandIsControllerIssued);
            Assert.Equal(230, targets.AssignedSpeed);
            Assert.Equal(new CifpSpeedRestriction(230, CifpSpeedRestrictionType.AtOrBelow), fix.SpeedRestriction);
            Assert.Null(fix.RevertSpeed);

            TickUntilPassed(harness, fixName);
            Assert.Equal(GrudgPublishedKts, harness.Aircraft.Procedure.LastProcedureSpeedKts);
            NavigationTarget next = NextSpeedRestrictedFix(harness.Aircraft);
            CifpSpeedRestriction published = next.SpeedRestriction!;
            (double crossingIas, _) = TickUntilPassed(harness, next.Name);
            AssertFliesPublished(next.Name, published, crossingIas);
        }
    }

    /// <summary>
    /// After "SPD 210", "CFIX X 110 230, CAPP I30" restates only the crossing at X: the approach clearance still cancels the
    /// 210 (7110.65 5-7-1.c, d) and the 230 at X stands, with no revert to the 210 once X is passed.
    /// </summary>
    [Fact]
    public void EarlierSpeed_ThenCfixWithSpeedAndApproachClearance_CancelsTheEarlierSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 210");
        Tick(harness, 5);
        NavigationTarget fix = aircraft.Targets.NavigationRoute[0];
        SendOk(harness, $"CFIX {fix.Name} 110 230, CAPP I30");

        Assert.False(aircraft.Targets.HasExplicitSpeedCommand);
        Assert.False(aircraft.Targets.SpeedCommandIsControllerIssued);
        Assert.Equal(230, aircraft.Targets.AssignedSpeed);
        Assert.Equal(new CifpSpeedRestriction(230, CifpSpeedRestrictionType.AtOrBelow), fix.SpeedRestriction);
        Assert.NotNull(fix.CrossingTransmissionId);
        Assert.Null(fix.RevertSpeed);

        (double crossingIas, _) = TickUntilPassed(harness, fix.Name);
        Assert.True(crossingIas <= 230 + CrossingToleranceKts, $"Crossed {fix.Name} at {crossingIas:F0} kt, above the 230 assigned there");
        Assert.NotEqual(210, aircraft.Targets.AssignedSpeed);
        Assert.False(aircraft.Targets.HasExplicitSpeedCommand);
    }

    // --- RNS leaves slowdowns to the planner (decision 8) ---

    /// <summary>
    /// RNS just past GRUDG (260) holds 250-260, not FFIST's 200, until FFIST becomes the active fix or the aircraft is
    /// inside the planner's deceleration window, whichever comes first. The slowdown via-mode sequencing starts once FFIST
    /// is the active fix is pre-existing and booked as YAAT-1367 (leave published-speed slowdowns to the planner).
    /// </summary>
    [Fact]
    public void ResumeNormalSpeed_PastGrudg_HoldsTheCrossedSpeedUntilNearTheNextRestriction()
    {
        if (PastFirstPublishedSpeed() is not var (harness, crossed))
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "RNS");
        NavigationTarget next = NextSpeedRestrictedFix(aircraft);
        int nextKts = next.SpeedRestriction!.SpeedKts;
        Assert.True(
            nextKts < crossed.SpeedKts - 30,
            $"{next.Name} publishes {nextKts} kt, too close to {crossed.SpeedKts} to tell holding from slowing"
        );

        double decelRate = AircraftPerformance.DecelRate(aircraft.AircraftType, AircraftCategorization.Categorize(aircraft.AircraftType));
        for (int t = 1; t <= 1800; t++)
        {
            harness.Engine.TickOneSecond();
            double windowNm = (aircraft.IndicatedAirspeed - nextKts) / decelRate * 1.1 * (aircraft.GroundSpeed / 3600.0);
            double distanceNm = RouteDistanceNm(aircraft, next.Name);
            // Via-mode sequencing applies a fix's restriction once it becomes the active fix (FlightPhysics.ApplyFixConstraints),
            // so the hold is measured on the legs before it.
            bool nextIsActive = aircraft.Targets.NavigationRoute[0].Name.Equals(next.Name, StringComparison.OrdinalIgnoreCase);
            if (nextIsActive || (distanceNm <= windowNm + 1.0))
            {
                _output.WriteLine($"Within {distanceNm:F1} nm of {next.Name} after {t} s at {aircraft.IndicatedAirspeed:F0} kt");
                return;
            }

            // Below 10,000 ft 14 CFR 91.117 caps the held speed at 250 knots.
            double ias = aircraft.IndicatedAirspeed;
            Assert.True(
                (ias >= Math.Min(crossed.SpeedKts, 250) - ResumedMarginKts) && (ias <= crossed.SpeedKts + CrossingToleranceKts),
                $"{ias:F0} kt after {t} s, {distanceNm:F1} nm from {next.Name} (decel window {windowNm:F1} nm), at {aircraft.Altitude:F0} ft, "
                    + $"target {aircraft.Targets.TargetSpeed}, ceiling {aircraft.Targets.SpeedCeiling}, "
                    + $"route {aircraft.Targets.NavigationRoute[0].Name}"
            );
        }

        Assert.Fail($"The aircraft did not near {next.Name} within 1800 s");
    }

    // --- The last-crossed memory ends with the procedure (decision 10) ---

    [Fact]
    public void LastCrossedPublishedSpeed_ClearedByVector()
    {
        if (PastFirstPublishedSpeed() is not var (harness, _))
        {
            return;
        }

        SendOk(harness, "FH 270");
        Assert.Null(harness.Aircraft.Procedure.LastCrossedPublishedSpeedKts);
    }

    [Fact]
    public void LastCrossedPublishedSpeed_ClearedByJarr()
    {
        if (PastFirstPublishedSpeed() is not var (harness, _))
        {
            return;
        }

        SendOk(harness, "JARR OAKES3");
        Assert.Null(harness.Aircraft.Procedure.LastCrossedPublishedSpeedKts);
    }

    [Fact]
    public void LastCrossedPublishedSpeed_ClearedByApproachClearance()
    {
        if (PastFirstPublishedSpeed() is not var (harness, _))
        {
            return;
        }

        SendOk(harness, "CAPP I30");
        Assert.Null(harness.Aircraft.Procedure.LastCrossedPublishedSpeedKts);
    }

    [Fact]
    public void LastCrossedPublishedSpeed_KeptByDctToTheSameProcedure()
    {
        if (PastFirstPublishedSpeed() is not var (harness, crossed))
        {
            return;
        }

        SendOk(harness, $"DCT {NextSpeedRestrictedFix(harness.Aircraft).Name}");
        Assert.Equal(crossed.SpeedKts, harness.Aircraft.Procedure.LastCrossedPublishedSpeedKts);
    }

    // --- An approach clearance cancels an earlier speed (decision 11; 7110.65 5-7-1.d) ---

    [Fact]
    public void ApproachClearance_AfterSpeed_CancelsIt()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 210");
        Tick(harness, 5);
        SendOk(harness, "CAPP I30");

        Assert.Null(aircraft.Targets.AssignedSpeed);
        Assert.False(aircraft.Targets.HasExplicitSpeedCommand);
        NavigationTarget? fix = aircraft.Targets.NavigationRoute.FirstOrDefault(t => t.SpeedRestriction is not null);
        Assert.True(fix is not null, "No fix with a speed restriction left on the route after the approach clearance");
        (double crossingIas, _) = TickUntilPassed(harness, fix.Name);
        AssertFliesPublished(fix.Name, fix.SpeedRestriction!, crossingIas);
    }

    /// <summary>"Maintain 210 until …, cleared ILS": a speed restated with the approach clearance stands (7110.65 5-7-1.c).</summary>
    [Fact]
    public void SpeedAndApproachClearance_SameBlock_KeepsTheSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 210, CAPP I30");

        Assert.Equal(210, aircraft.Targets.AssignedSpeed);
        Assert.True(aircraft.Targets.HasExplicitSpeedCommand);
        Tick(harness, 60);
        Assert.InRange(aircraft.IndicatedAirspeed, 210 - SnapKts, 210 + SnapKts);
    }

    // --- A speed restated anywhere in the clearance's transmission stands (7110.65 5-7-1.c) ---

    /// <summary>"SPD 180; AT X CAPP I30": the speed given before the conditional approach clearance stands when it fires.</summary>
    [Fact]
    public void SpeedThenConditionalApproachClearance_SameTransmission_KeepsTheSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        string fix = harness.Aircraft.Targets.NavigationRoute[0].Name;
        SendOk(harness, $"SPD 180; AT {fix} CAPP I30");
        TickUntilPassed(harness, fix);
        Tick(harness, 5);

        AssertClearedKeeping180(harness.Aircraft);
    }

    /// <summary>"AT X CAPP I30; SPD 180": the speed given after the conditional approach clearance stands.</summary>
    [Fact]
    public void ConditionalApproachClearanceThenSpeed_SameTransmission_KeepsTheSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        string fix = harness.Aircraft.Targets.NavigationRoute[0].Name;
        SendOk(harness, $"AT {fix} CAPP I30; SPD 180");
        TickUntilPassed(harness, fix);
        Tick(harness, 5);

        AssertClearedKeeping180(harness.Aircraft);
    }

    /// <summary>"SPD 180; CAPP I30": the approach clearance in the next sequential block leaves the speed standing.</summary>
    [Fact]
    public void SpeedThenApproachClearance_SequentialBlocks_SameTransmission_KeepsTheSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        SendOk(harness, "SPD 180; CAPP I30");
        Tick(harness, 120);

        AssertClearedKeeping180(harness.Aircraft);
    }

    /// <summary>"SPD 180; DVIA": the descend via in the next sequential block leaves the speed standing.</summary>
    [Fact]
    public void SpeedThenDescendVia_SameTransmission_KeepsTheSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 180; DVIA");
        Tick(harness, 120);

        Assert.True(aircraft.Procedure.StarViaMode, "The descend via never applied");
        Assert.Equal(180, aircraft.Targets.AssignedSpeed);
        Assert.True(aircraft.Targets.HasExplicitSpeedCommand);
    }

    /// <summary>
    /// "CAPP I30; SPD 100", 100 knots below the jet's minimum: the refused speed restates nothing, so the approach
    /// clearance's cancel of the 210 an earlier transmission assigned stands.
    /// </summary>
    [Fact]
    public void ApproachClearanceThenRefusedSpeed_SameTransmission_CancelsTheEarlierSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 210");
        Tick(harness, 5);
        SendOk(harness, "CAPP I30; SPD 100");
        Tick(harness, 120);
        _output.WriteLine($"Warnings: {string.Join(" | ", aircraft.PendingWarnings)}");

        Assert.Null(aircraft.Targets.AssignedSpeed);
        Assert.False(aircraft.Targets.HasExplicitSpeedCommand);
    }

    /// <summary>
    /// "AT B SPD 200; AT A CAPP I30" with A reached first: the 200 is not given yet when the clearance fires, so the
    /// clearance cancels the 250 an earlier transmission assigned (7110.65 5-7-1.d); at B the 200 applies and stands.
    /// </summary>
    [Fact]
    public void ClearanceFiresBeforeItsTransmissionsSpeed_CancelsTheEarlierSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        string first = aircraft.Targets.NavigationRoute[0].Name;
        string second = aircraft.Targets.NavigationRoute[1].Name;
        SendOk(harness, "SPD 250");
        Tick(harness, 5);
        SendOk(harness, $"AT {second} SPD 200; AT {first} CAPP I30");
        TickUntilPassed(harness, first);
        Tick(harness, 1);

        Assert.True(
            (aircraft.Approach.PendingClearance is not null) || (aircraft.Phases?.ActiveApproach is not null),
            "The approach clearance never applied"
        );
        Assert.Null(aircraft.Targets.AssignedSpeed);
        Assert.False(aircraft.Targets.HasExplicitSpeedCommand);

        TickUntilPassed(harness, second);
        Tick(harness, 5);

        Assert.Equal(200, aircraft.Targets.AssignedSpeed);
        Assert.True(aircraft.Targets.HasExplicitSpeedCommand);
    }

    /// <summary>
    /// "AT WESLA SPD 200; AT A CAPP I30" on an OAKES3 arrival that never passes WESLA (a KSFO departure fix): the speed
    /// never takes effect, so it restates nothing and the clearance cancels the 250 an earlier transmission assigned.
    /// </summary>
    [Fact]
    public void SpeedBlockThatNeverFires_RestatesNothing()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        string first = aircraft.Targets.NavigationRoute[0].Name;
        Assert.DoesNotContain(aircraft.Targets.NavigationRoute, t => t.Name == "WESLA");
        SendOk(harness, "SPD 250");
        Tick(harness, 5);
        SendOk(harness, $"AT WESLA SPD 200; AT {first} CAPP I30");
        TickUntilPassed(harness, first);
        Tick(harness, 5);

        Assert.True(
            (aircraft.Approach.PendingClearance is not null) || (aircraft.Phases?.ActiveApproach is not null),
            "The approach clearance never applied"
        );
        Assert.Null(aircraft.Targets.AssignedSpeed);
        Assert.False(aircraft.Targets.HasExplicitSpeedCommand);
    }

    /// <summary>
    /// "AT B CAPP I30; AT A SPD 60" with A reached first: the 60 is below the jet's minimum and refused when it fires, and
    /// the chain abort spares the clearance's earlier block, which fires at B after the refusal. The refused speed restates
    /// nothing, so the clearance cancels the 250 an earlier transmission assigned and restores nothing. It guards "a refused
    /// speed stamps nothing": it was green on the base, where the clearance's block found no speed before it in the text.
    /// </summary>
    [Fact]
    public void ApproachClearanceAfterRefusedSpeed_CancelsWithoutRestoring()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        string first = aircraft.Targets.NavigationRoute[0].Name;
        string second = aircraft.Targets.NavigationRoute[1].Name;
        SendOk(harness, "SPD 250");
        Tick(harness, 5);
        SendOk(harness, $"AT {second} CAPP I30; AT {first} SPD 60");
        TickUntilPassed(harness, first);
        Tick(harness, 1);
        _output.WriteLine($"Warnings: {string.Join(" | ", aircraft.PendingWarnings)}");
        Assert.Equal(250, aircraft.Targets.AssignedSpeed);

        TickUntilPassed(harness, second);
        Tick(harness, 5);

        Assert.True(
            (aircraft.Approach.PendingClearance is not null) || (aircraft.Phases?.ActiveApproach is not null),
            "The approach clearance never applied"
        );
        Assert.Null(aircraft.Targets.AssignedSpeed);
        Assert.False(aircraft.Targets.HasExplicitSpeedCommand);
    }

    /// <summary>
    /// As <see cref="SpeedThenConditionalApproachClearance_SameTransmission_KeepsTheSpeed"/>, across a snapshot taken
    /// while the conditional clearance is still queued: the restored speed carries the stamp of the clearance's transmission.
    /// </summary>
    [Fact]
    public void SpeedThenConditionalApproachClearance_RestoredFromSnapshot_KeepsTheSpeed()
    {
        if (BuildHarness() is not { } live)
        {
            return;
        }

        string fix = live.Aircraft.Targets.NavigationRoute[0].Name;
        SendOk(live, $"SPD 180; AT {fix} CAPP I30");
        Tick(live, 5);
        StateSnapshotDto snapshot = live.Engine.CaptureSnapshot();

        SimulationEngine engine = NewEngine("OAK");
        engine.RestoreFromSnapshot(snapshot);
        var restored = new OakesHarness(engine, Assert.IsType<AircraftState>(engine.FindAircraft(live.Aircraft.Callsign)));
        TickUntilPassed(restored, fix);
        Tick(restored, 5);

        AssertClearedKeeping180(restored.Aircraft);
    }

    /// <summary>
    /// As <see cref="SpeedThenConditionalApproachClearance_SameTransmission_KeepsTheSpeed"/>, with an altitude in the
    /// conditional block that a later "DM 100" supersedes: the block is rebuilt around the approach clearance, which
    /// keeps its transmission and so still finds the speed stamped with it.
    /// </summary>
    [Fact]
    public void SpeedThenConditionalApproachClearance_RebuiltByALaterAltitude_KeepsTheSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        string fix = aircraft.Targets.NavigationRoute[0].Name;
        SendOk(harness, $"SPD 180; AT {fix} CAPP I30, DM 120");
        SendOk(harness, "DM 100");
        string queue = string.Join(" | ", aircraft.Queue.Blocks.Select(b => b.Description));
        _output.WriteLine($"Queue after DM 100: {queue}");
        Assert.Contains(aircraft.Queue.Blocks, b => (b.Trigger is not null) && (b.Commands.Count == 1) && !b.IsApplied);

        TickUntilPassed(harness, fix);
        Tick(harness, 5);

        AssertClearedKeeping180(aircraft);
    }

    /// <summary>
    /// As <see cref="SpeedThenConditionalApproachClearance_RebuiltByALaterAltitude_KeepsTheSpeed"/>, with the speed in an
    /// earlier transmission: the speed carries no stamp of the rebuilt clearance's transmission, so the clearance's cancel
    /// stands.
    /// </summary>
    [Fact]
    public void QueuedBlockRebuild_NoEarlierSpeed_HasNoStamp()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        string fix = aircraft.Targets.NavigationRoute[0].Name;
        SendOk(harness, "SPD 180");
        SendOk(harness, $"AT {fix} CAPP I30, DM 120");
        SendOk(harness, "DM 100");
        Assert.Contains(aircraft.Queue.Blocks, b => (b.Trigger is not null) && (b.Commands.Count == 1) && !b.IsApplied);

        TickUntilPassed(harness, fix);
        Tick(harness, 5);

        Assert.True(
            (aircraft.Approach.PendingClearance is not null) || (aircraft.Phases?.ActiveApproach is not null),
            "The approach clearance never applied"
        );
        Assert.Null(aircraft.Targets.AssignedSpeed);
        Assert.False(aircraft.Targets.HasExplicitSpeedCommand);
    }

    /// <summary>
    /// "CTO, CM A050; CVIA" on an aircraft in a phase: the tower path takes the first block (the at-or-above climb is not
    /// folded into the clearance, as a plain CM is, but reaches the lined-up phase's gate, which allows it) and queues the
    /// rest, and the queued climb via keeps its transmission's id at enqueue just as it does rebuilt
    /// from a snapshot. The dispatch puts no speed in force, so the 230 asserted below is the one
    /// <see cref="AssignedSpeedAfterClimbVia"/> seeds with that transmission's stamp: the departure the climb via fires on
    /// stands in for a 230 the controller restated with the clearance.
    /// </summary>
    [Fact]
    public void PhaseActiveCompound_ClimbBeforeCvia_EnqueueMatchesRebuild()
    {
        AircraftState takeoff = LinedUpAircraft.AtOak28R("TEST1");
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("CTO, CM A050; CVIA", takeoff.FlightPlan.Route);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        DispatchContext ctx = TestDispatch.Context(Random.Shared, validateDctFixes: false);
        CommandResult result = CommandDispatcher.DispatchCompound(parsed.Value!, takeoff, ctx);
        Assert.True(result.Success, result.Message);
        CommandBlock enqueued = Assert.Single(takeoff.Queue.Blocks);
        Assert.NotEqual(0, enqueued.TransmissionId);

        var rebuilt = CommandBlock.FromSnapshot(enqueued.ToSnapshot());
        Assert.True(CommandDispatcher.RehydrateRestoredBlock(rebuilt, takeoff, ctx), "The queued climb via did not rehydrate");
        Assert.Equal(enqueued.TransmissionId, rebuilt.TransmissionId);

        Assert.Equal(230, AssignedSpeedAfterClimbVia(rebuilt, enqueued.TransmissionId));
        Assert.Equal(230, AssignedSpeedAfterClimbVia(enqueued, enqueued.TransmissionId));
    }

    /// <summary>
    /// "CVIA 020; SPD 230; AT WESLA CVIA": the queued climb via repeats the first block's text, so the source text cannot
    /// place it after the 230. Its transmission crosses a snapshot on the block, and the 230 it fires under carries that
    /// transmission's stamp. The first climb via names its top so the speed block runs before WESLA: a bare CVIA on WESLA5
    /// tops at FL190 and holds a sequential block until then.
    /// </summary>
    [Fact]
    public void RepeatedConditionalCvia_RestoredFromSnapshot_KeepsTheStampAndTheSpeed()
    {
        OakesHarness restored = RestoredWeslaAfter("CVIA 020; SPD 230; AT WESLA CVIA", 5);
        int transmission = restored.Aircraft.Queue.Blocks[^1].TransmissionId;
        Assert.NotEqual(0, transmission);

        TickUntilPassed(restored, "WESLA");
        Tick(restored, 5);

        Assert.True(restored.Aircraft.Queue.Blocks[^1].IsApplied, "The conditional climb via never fired");
        Assert.Equal(230, restored.Aircraft.Targets.AssignedSpeed);
        Assert.Equal(transmission, restored.Aircraft.Targets.AssignedSpeedTransmissionId);
    }

    /// <summary>As <see cref="RepeatedConditionalCvia_RestoredFromSnapshot_KeepsTheStampAndTheSpeed"/>, with the last block matching the tail of the first.</summary>
    [Fact]
    public void RepeatedSequentialCvia_RestoredFromSnapshot_KeepsTheStampAndTheSpeed()
    {
        OakesHarness restored = RestoredWeslaAfter("DM 100, CVIA; SPD 230; CVIA", 1);
        AircraftState aircraft = restored.Aircraft;
        // Held across the ticks: a last block that fires and passes is trimmed, leaving the queue empty.
        CommandBlock last = aircraft.Queue.Blocks[^1];
        int transmission = last.TransmissionId;
        Assert.NotEqual(0, transmission);

        for (int t = 1; (t <= 1800) && !last.IsApplied; t++)
        {
            restored.Engine.TickOneSecond();
        }

        Assert.True(last.IsApplied, "The last climb via never fired");
        Assert.Equal(230, aircraft.Targets.AssignedSpeed);
        Assert.Equal(transmission, aircraft.Targets.AssignedSpeedTransmissionId);
    }

    /// <summary>
    /// "SPD 180; AT X DM 120, SPD 200, CAPP I30" split twice, by "DM 100" and "SPD 190": the clearance's block keeps its
    /// transmission through both, and the 190 carries the stamp of a later one, so across a snapshot the clearance leaves
    /// the speed issued after it in force (7110.65 5-7-1.d cancels only a speed assigned before it).
    /// </summary>
    [Fact]
    public void SplitTwice_RestoredFromSnapshot_KeepsTheStampAndTheSpeed()
    {
        if (BuildHarness() is not { } live)
        {
            return;
        }

        string fix = live.Aircraft.Targets.NavigationRoute[0].Name;
        SendOk(live, $"SPD 180; AT {fix} DM 120, SPD 200, CAPP I30");
        SendOk(live, "DM 100");
        SendOk(live, "SPD 190");
        string queue = string.Join(" | ", live.Aircraft.Queue.Blocks.Select(b => b.Description));
        _output.WriteLine($"Queue after both splits: {queue}");
        Assert.Contains(live.Aircraft.Queue.Blocks, b => (b.Trigger is not null) && (b.Commands.Count == 1) && !b.IsApplied);

        OakesHarness restored = RestoreSnapshot(live, "OAK");
        CommandBlock clearance = Assert.Single(restored.Aircraft.Queue.Blocks, b => (b.Trigger is not null) && !b.IsApplied);
        Assert.Equal(restored.Aircraft.Queue.LastTransmissionId, restored.Aircraft.Targets.AssignedSpeedTransmissionId);
        Assert.True(restored.Aircraft.Targets.AssignedSpeedTransmissionId > clearance.TransmissionId);

        TickUntilPassed(restored, fix);
        Tick(restored, 5);

        Assert.True(
            (restored.Aircraft.Approach.PendingClearance is not null) || (restored.Aircraft.Phases?.ActiveApproach is not null),
            "The approach clearance never applied"
        );
        Assert.Equal(190, restored.Aircraft.Targets.AssignedSpeed);
    }

    /// <summary>A WESLA5 departure sent <paramref name="command"/>, flown <paramref name="seconds"/> and restored from a snapshot.</summary>
    private OakesHarness RestoredWeslaAfter(string command, int seconds)
    {
        SimulationEngine engine = NewEngine("SFO");
        AircraftState aircraft = BuildWeslaDeparture();
        engine.World.AddAircraft(aircraft);
        var live = new OakesHarness(engine, aircraft);
        SendOk(live, command);
        Tick(live, seconds);
        return RestoreSnapshot(live, "SFO");
    }

    private static OakesHarness RestoreSnapshot(OakesHarness live, string airport)
    {
        StateSnapshotDto snapshot = live.Engine.CaptureSnapshot();
        SimulationEngine engine = NewEngine(airport);
        engine.RestoreFromSnapshot(snapshot);
        return new OakesHarness(engine, Assert.IsType<AircraftState>(engine.FindAircraft(live.Aircraft.Callsign)));
    }

    /// <summary>
    /// Fires <paramref name="climbVia"/> on an airborne WESLA5 departure assigned 230 in transmission
    /// <paramref name="speedTransmissionId"/>; returns the assigned speed left.
    /// </summary>
    private static double? AssignedSpeedAfterClimbVia(CommandBlock climbVia, int speedTransmissionId)
    {
        AircraftState departure = BuildWeslaDeparture();
        departure.Targets.TargetSpeed = 230;
        departure.Targets.AssignedSpeed = 230;
        departure.Targets.HasExplicitSpeedCommand = true;
        departure.Targets.AssignedSpeedTransmissionId = speedTransmissionId;

        CommandResult result = climbVia.ApplyAction!(departure, true);

        Assert.True(result.Success, result.Message);
        return departure.Targets.AssignedSpeed;
    }

    /// <summary>The approach clearance applied, and the 180 restated in its transmission is still the assigned speed.</summary>
    private static void AssertClearedKeeping180(AircraftState aircraft)
    {
        Assert.True(
            (aircraft.Approach.PendingClearance is not null) || (aircraft.Phases?.ActiveApproach is not null),
            "The approach clearance never applied"
        );
        Assert.Equal(180, aircraft.Targets.AssignedSpeed);
        Assert.True(aircraft.Targets.HasExplicitSpeedCommand);
    }

    // --- A controller crossing speed under a via clearance ends at its fix (7110.65 5-7-2.e) ---

    /// <summary>
    /// On OAKES3 RW12, "CFIX GRUDG 160 230, DVIA": past GRUDG the 230 is not held as a ceiling, and the aircraft flies the
    /// published profile, crossing SULRR at its 250.
    /// </summary>
    [Fact]
    public void CfixAt230_UnderDvia_PastTheFix_FliesThePublishedSpeed()
    {
        OakesHarness harness = BuildOakesRw12Harness();
        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "CFIX GRUDG 160 230, DVIA");
        CifpSpeedRestriction sulrr = Assert.IsType<CifpSpeedRestriction>(RouteFix(aircraft, "SULRR").SpeedRestriction);
        Assert.Equal(250, sulrr.SpeedKts);

        TickUntilPassed(harness, "GRUDG");
        Assert.NotEqual(230, aircraft.Targets.SpeedCeiling);
        Assert.Null(aircraft.Targets.AssignedSpeed);

        (double crossingIas, double maxIas) = TickUntilPassed(harness, "SULRR");
        Assert.True(maxIas > 235, $"The aircraft never rose above {maxIas:F0} kt between GRUDG and SULRR: still held at the 230");
        Assert.InRange(crossingIas, sulrr.SpeedKts - ResumedMarginKts, sulrr.SpeedKts + SnapKts);
    }

    /// <summary>
    /// With no via clearance, "CFIX GRUDG 160 230" keeps the 230 past GRUDG until ATC ends it (7110.65 5-7-1.g NOTE 3;
    /// AIM 5-4-1 NOTE 2).
    /// </summary>
    [Fact]
    public void CfixAt230_NoViaClearance_PastTheFix_Holds230()
    {
        OakesHarness harness = BuildOakesRw12Harness();
        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "CFIX GRUDG 160 230");

        TickUntilPassed(harness, "GRUDG");
        for (int t = 1; t <= 120; t++)
        {
            harness.Engine.TickOneSecond();
            Assert.True(
                aircraft.IndicatedAirspeed <= 230 + SnapKts,
                $"{aircraft.IndicatedAirspeed:F0} kt {t} s past GRUDG, above the 230 crossing speed; ceiling {aircraft.Targets.SpeedCeiling}"
            );
        }
    }

    /// <summary>
    /// On OAKES3 RW12, "CFIX LOHGN 60 180, DVIA": the 180 replaces LOHGN's published 200 and ends at LOHGN, so past the
    /// STAR's terminating fix the ceiling is the published speed under it, the 200 (7110.65 5-7-1.e NOTE, 5-7-1.g NOTE 3).
    /// </summary>
    [Fact]
    public void ControllerCrossingSpeedUnderDvia_IsNotTheTerminatingCeiling()
    {
        OakesHarness harness = BuildOakesRw12Harness();
        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "CFIX LOHGN 60 180, DVIA");
        Assert.Equal(180, RouteFix(aircraft, "LOHGN").SpeedRestriction?.SpeedKts);

        TickUntilPassed(harness, "HIRMO");

        Assert.Equal(200, aircraft.Targets.SpeedCeiling);
    }

    /// <summary>
    /// Two controller crossings under a via clearance: past the first, the assigned speed moves to the second's, and it
    /// clears past that one.
    /// </summary>
    [Fact]
    public void TwoControllerCrossingSpeedsUnderDvia_AssignedSpeedMovesToTheNext()
    {
        OakesHarness harness = BuildOakesRw12Harness();
        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "CFIX GRUDG 160 230, CFIX LOHGN 60 180, DVIA");

        TickUntilPassed(harness, "GRUDG");
        Assert.Equal(180, aircraft.Targets.AssignedSpeed);

        TickUntilPassed(harness, "LOHGN");
        Assert.Null(aircraft.Targets.AssignedSpeed);
    }

    /// <summary>
    /// KIAH DOOBI3's AEX transition publishes BEATL at 280, its last fix before the common route. "CFIX BEATL 200 250, DVIA"
    /// replaces that speed, and past BEATL the published 280 is still the speed crossed (7110.65 5-7-1.e NOTE), though the
    /// transition leaves the route with the fix.
    /// </summary>
    [Fact]
    public void ControllerCrossingUnderDvia_OnAnEnrouteTransitionsLastFix_KeepsThePublishedSpeed()
    {
        OakesHarness harness = BuildDoobiHarness();
        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "CFIX BEATL 200 250, DVIA");
        Assert.Equal(250, RouteFix(aircraft, "BEATL").SpeedRestriction?.SpeedKts);

        TickUntilPassed(harness, "BEATL");

        Assert.Equal(280, aircraft.Procedure.LastCrossedPublishedSpeedKts);
        Assert.Equal(280, aircraft.Targets.SpeedCeiling);
    }

    /// <summary>
    /// "CFIX GRUDG 160 230, DVIA", then "CFIX GRUDG 160 220" in a later transmission while the aircraft changes speed: the
    /// speed the second crossing would revert to is the first's, which ends at GRUDG with it (7110.65 5-7-2.e), so no speed
    /// is assigned past the fix.
    /// </summary>
    [Fact]
    public void RestatedControllerCrossingUnderDvia_InALaterTransmission_ClearsAssignedSpeed()
    {
        OakesHarness harness = BuildOakesRw12Harness();
        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "CFIX GRUDG 160 230, DVIA");
        Assert.Null(aircraft.Targets.TargetSpeed);
        TickUntilThePlannerSlowsFor(harness, "GRUDG");
        SendOk(harness, "CFIX GRUDG 160 220");

        TickUntilPassed(harness, "GRUDG");

        Assert.False(aircraft.Targets.HasExplicitSpeedCommand);
        Assert.Null(aircraft.Targets.AssignedSpeed);
    }

    /// <summary>
    /// As <see cref="TwoControllerCrossingSpeedsUnderDvia_AssignedSpeedMovesToTheNext"/>, with the crossings in separate
    /// transmissions while the aircraft changes speed, so each leaves a speed revert on its fix.
    /// </summary>
    [Fact]
    public void TwoControllerCrossingsInSeparateTransmissions_AssignedSpeedMovesToTheNext()
    {
        OakesHarness harness = BuildOakesRw12Harness();
        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "DVIA");
        Assert.Null(aircraft.Targets.TargetSpeed);
        TickUntilThePlannerSlowsFor(harness, "GRUDG");
        SendOk(harness, "CFIX GRUDG 160 230");
        SendOk(harness, "CFIX LOHGN 60 180");

        TickUntilPassed(harness, "GRUDG");
        Assert.Equal(180, aircraft.Targets.AssignedSpeed);

        TickUntilPassed(harness, "LOHGN");
        Assert.Null(aircraft.Targets.AssignedSpeed);
    }

    // --- Crossed at-or-above floor ---

    /// <summary>
    /// KIAH DOOBI3 publishes HHART at 230 knots or above, then BOPPR at 210. Past HHART the crossed minimum is a floor the
    /// pilot keeps until slowing for BOPPR (7110.65 5-7-1.d NOTE, 5-7-1.g NOTE 3): a descend via issued again does not
    /// delete it, and the aircraft still crosses BOPPR at its 210.
    /// </summary>
    [Fact]
    public void DescendVia_PastHhart_ReissuedDvia_KeepsTheFloorUntilSlowingForBoppr() => AssertFloorKeptPastHhart("DVIA");

    /// <summary>
    /// With nothing sent past HHART, its crossed minimum gives way to the deceleration for BOPPR's lower published speed:
    /// the aircraft crosses BOPPR at 210, not held at HHART's 230.
    /// </summary>
    [Fact]
    public void DescendVia_PastHhart_NothingSent_CrossesBopprAtItsSpeed() => AssertFloorKeptPastHhart(null);

    /// <summary>
    /// As <see cref="DescendVia_PastHhart_ReissuedDvia_KeepsTheFloorUntilSlowingForBoppr"/>, with RNS: resuming normal
    /// speed does not delete a published restriction (P/CG RESUME NORMAL SPEED).
    /// </summary>
    [Fact]
    public void DescendVia_PastHhart_ThenRns_KeepsTheFloor() => AssertFloorKeptPastHhart("RNS");

    /// <summary>As <see cref="DescendVia_PastHhart_ThenRns_KeepsTheFloor"/>, with RPS.</summary>
    [Fact]
    public void DescendVia_PastHhart_ThenRps_KeepsTheFloor() => AssertFloorKeptPastHhart("RPS");

    /// <summary>"Delete speed restrictions" deletes the crossed published minimum with the rest.</summary>
    [Fact]
    public void DescendVia_PastHhart_ThenDsr_DropsTheFloor()
    {
        OakesHarness harness = PastHhart();
        SendOk(harness, "DSR");

        Assert.Null(harness.Aircraft.Targets.SpeedFloor);
    }

    /// <summary>
    /// A vector ends the published minimum and the published-speed memory with the procedure (7110.65 5-7-1.e NOTE).
    /// </summary>
    [Fact]
    public void CrossedFloor_FlyHeading_EndsTheFloor()
    {
        OakesHarness harness = PastHhart();
        Assert.NotNull(harness.Aircraft.Procedure.LastProcedureSpeedKts);

        SendOk(harness, "FH 270");

        Assert.Null(harness.Aircraft.Targets.SpeedFloor);
        Assert.Null(harness.Aircraft.Procedure.LastProcedureSpeedKts);
    }

    /// <summary>A direct ends them too, even to a fix still on the procedure (7110.65 5-7-1.e NOTE, "assigns a direct route").</summary>
    [Fact]
    public void CrossedFloor_DirectTo_EndsTheFloor()
    {
        OakesHarness harness = PastHhart();
        Assert.NotNull(harness.Aircraft.Procedure.LastProcedureSpeedKts);
        // The spawned flight plan does not program the STAR's fixes; the direct is the point here, not that check.
        harness.Engine.Scenario!.ValidateDctFixes = false;

        SendOk(harness, $"DCT {Boppr}");

        Assert.Null(harness.Aircraft.Targets.SpeedFloor);
        Assert.Null(harness.Aircraft.Procedure.LastProcedureSpeedKts);
    }

    /// <summary>Every other vector, direct and radial or airway join ends them as well.</summary>
    [Theory]
    [InlineData("TL 270")]
    [InlineData("TR 270")]
    [InlineData("LT 20")]
    [InlineData("RT 20")]
    [InlineData("FPH")]
    [InlineData("TRDCT BOPPR")]
    [InlineData("JRADO AEX090")]
    [InlineData("JRADI AEX090")]
    [InlineData("DEPART BOPPR 090")]
    [InlineData("JAWY J2")]
    public void CrossedFloor_OtherLateralCommands_EndTheFloor(string command) => AssertEndsTheFloor(command);

    /// <summary>
    /// A direct refused at its arm, as one fired from a queued block is with no dry run ahead of it, leaves the floor and the
    /// published-speed memory: the aircraft is still on the procedure. The refusal comes from SUNOL, a fix that is not on the
    /// filed route.
    /// </summary>
    [Fact]
    public void CrossedFloor_RefusedDirect_KeepsTheFloor()
    {
        OakesHarness harness = PastHhart();
        AircraftState aircraft = harness.Aircraft;
        double? lastProcedureSpeed = aircraft.Procedure.LastProcedureSpeedKts;
        SendOk(harness, "AT ODISS DCT SUNOL");

        CommandResult result = aircraft.Queue.Blocks[^1].ApplyAction!(aircraft, true);

        Assert.False(result.Success, result.Message);
        Assert.Equal(HhartFloorKts, aircraft.Targets.SpeedFloor);
        Assert.Equal(lastProcedureSpeed, aircraft.Procedure.LastProcedureSpeedKts);
    }

    /// <summary>A forced heading ends them as a vector does.</summary>
    [Fact]
    public void CrossedFloor_ForceHeading_EndsTheFloor() => AssertEndsTheFloor("FHN 270");

    /// <summary>A forced direct ends them as a direct does.</summary>
    [Fact]
    public void CrossedFloor_ForceDirectTo_EndsTheFloor() => AssertEndsTheFloor($"DCTF {Boppr}");

    /// <summary>A direct with a turn direction ends them as a direct does.</summary>
    [Fact]
    public void CrossedFloor_TurnDirectTo_EndsTheFloor() => AssertEndsTheFloor($"TLDCT {Boppr}");

    /// <summary>Past HHART, <paramref name="command"/> ends the crossed floor and the published-speed memory.</summary>
    private void AssertEndsTheFloor(string command)
    {
        OakesHarness harness = PastHhart();
        Assert.NotNull(harness.Aircraft.Procedure.LastProcedureSpeedKts);
        // The spawned flight plan does not program the STAR's fixes; the direct is the point here, not that check.
        harness.Engine.Scenario!.ValidateDctFixes = false;

        SendOk(harness, command);

        Assert.Null(harness.Aircraft.Targets.SpeedFloor);
        Assert.Null(harness.Aircraft.Procedure.LastProcedureSpeedKts);
    }

    /// <summary>A floor ATC assigned is not the procedure's: a vector leaves it standing.</summary>
    [Fact]
    public void CrossedFloor_FlyHeadingWithExplicitSpeed_KeepsTheAssignedFloor()
    {
        OakesHarness harness = PastHhart();
        SendOk(harness, "SPD 240+");

        SendOk(harness, "FH 270");

        Assert.Equal(240, harness.Aircraft.Targets.SpeedFloor);
        Assert.True(harness.Aircraft.Targets.HasExplicitSpeedCommand);
    }

    /// <summary>
    /// A climb via, like a descend via, cancels the speeds ATC assigned, not a minimum crossed at a published speed. No
    /// SID the navdata carries publishes one on this fixture, so the crossed floor is set as the physics leaves it.
    /// </summary>
    [Fact]
    public void Cvia_KeepsTheCrossedFloor()
    {
        SimulationEngine engine = NewEngine("SFO");
        AircraftState aircraft = BuildWeslaDeparture();
        engine.World.AddAircraft(aircraft);
        aircraft.Targets.SpeedFloor = HhartFloorKts;

        SendOk(new OakesHarness(engine, aircraft), "CVIA");

        Assert.Equal(HhartFloorKts, aircraft.Targets.SpeedFloor);
    }

    /// <summary>
    /// Past HHART, sends <paramref name="command"/> (none when null) and flies to BOPPR: the speed stays at or above
    /// HHART's minimum (less the crossing tolerance) until the aircraft is inside the deceleration window for BOPPR's
    /// speed, and crosses BOPPR at that speed.
    /// </summary>
    private void AssertFloorKeptPastHhart(string? command)
    {
        OakesHarness harness = PastHhart();
        AircraftState aircraft = harness.Aircraft;
        if (command is not null)
        {
            SendOk(harness, command);
        }

        int bopprKts = RouteFix(aircraft, Boppr).SpeedRestriction!.SpeedKts;
        double decelRate = AircraftPerformance.DecelRate(aircraft.AircraftType, AircraftCategorization.Categorize(aircraft.AircraftType));
        bool slowing = false;
        for (int t = 1; t <= 1800; t++)
        {
            harness.Engine.TickOneSecond();
            double ias = aircraft.IndicatedAirspeed;
            if (!aircraft.Targets.NavigationRoute.Exists(f => f.Name.Equals(Boppr, StringComparison.OrdinalIgnoreCase)))
            {
                _output.WriteLine($"Passed {Boppr} after {t} s at {ias:F0} kt, {aircraft.Altitude:F0} ft");
                Assert.InRange(ias, bopprKts - CrossingToleranceKts, bopprKts + CrossingToleranceKts);
                return;
            }

            double windowNm = Math.Max(ias - bopprKts, 0) / decelRate * 1.1 * (aircraft.GroundSpeed / 3600.0);
            double distanceNm = RouteDistanceNm(aircraft, Boppr);
            if (!slowing && (distanceNm <= windowNm + 1.0))
            {
                _output.WriteLine($"Within {distanceNm:F1} nm of {Boppr} after {t} s at {ias:F0} kt");
                slowing = true;
            }

            Assert.True(
                slowing || (ias >= HhartFloorKts - CrossingToleranceKts),
                $"{ias:F0} kt after {t} s, {distanceNm:F1} nm from {Boppr} (decel window {windowNm:F1} nm), at {aircraft.Altitude:F0} ft, "
                    + $"target {aircraft.Targets.TargetSpeed}, floor {aircraft.Targets.SpeedFloor}, ceiling {aircraft.Targets.SpeedCeiling}"
            );
        }

        Assert.Fail($"The aircraft did not pass {Boppr} within 1800 s");
    }

    /// <summary>A jet on KIAH DOOBI3 from AEX, descending via, just past HHART with its 230-or-above minimum as the floor.</summary>
    private OakesHarness PastHhart()
    {
        OakesHarness harness = BuildDoobiHarness();
        SendOk(harness, "DVIA");
        Assert.Equal(new CifpSpeedRestriction(HhartFloorKts, CifpSpeedRestrictionType.AtOrAbove), RouteFix(harness.Aircraft, Hhart).SpeedRestriction);

        TickUntilPassed(harness, Hhart);
        Assert.Equal(HhartFloorKts, harness.Aircraft.Targets.SpeedFloor);
        return harness;
    }

    /// <summary>A generated heavy jet level at FL240 at AEX on KIAH's DOOBI3 (AEX transition, common route to BOZZZ), DOOBI3 filed.</summary>
    private OakesHarness BuildDoobiHarness() => SpawnOnStar("KIAH", "AEX", "DOOBI3", runway: null, altitudeFt: 24000);

    /// <summary>
    /// A generated heavy jet level at 16,000 on KOAK's OAKES3 RW12 transition (OAKES 280, GRUDG 260, SULRR 250, LOHGN
    /// 200), just past OAKES.
    /// </summary>
    private OakesHarness BuildOakesRw12Harness()
    {
        OakesHarness harness = SpawnOnStar("KOAK", "OAKES", "OAKES3", runway: "12", altitudeFt: 16000);
        TickUntilPassed(harness, "OAKES");
        return harness;
    }

    /// <summary>A generated heavy jet level at <paramref name="altitudeFt"/> at <paramref name="entryFix"/> on a STAR, with the STAR filed.</summary>
    private OakesHarness SpawnOnStar(string airport, string entryFix, string starId, string? runway, int altitudeFt)
    {
        var request = new SpawnRequest
        {
            Rules = FlightRulesKind.Ifr,
            Weight = WeightClass.Heavy,
            Engine = EngineKind.Jet,
            PositionType = SpawnPositionType.OnStar,
            StarEntryFix = entryFix,
            StarId = starId,
            StarRunway = runway,
            DescendVia = false,
            StarAltitude = altitudeFt,
            DestinationAirportId = airport,
        };
        (AircraftState? aircraft, string? error) = AircraftGenerator.Generate(
            request,
            airport,
            [],
            groundLayout: null,
            new Random(1),
            new BeaconCodePool()
        );
        Assert.Null(error);
        Assert.NotNull(aircraft);

        SimulationEngine engine = NewEngine(airport[1..]);
        engine.World.AddAircraft(aircraft);
        string route = string.Join(" ", aircraft.Targets.NavigationRoute.Select(t => t.Name));
        _output.WriteLine(
            $"Spawned {aircraft.Callsign} {aircraft.AircraftType} at {aircraft.Altitude:F0}, IAS {aircraft.IndicatedAirspeed:F0}, route {route}"
        );
        return new OakesHarness(engine, aircraft);
    }

    /// <summary>
    /// A published "at or below" above the present speed is a maximum only (7110.65 5-7-2): the climb flies its schedule and
    /// crosses the fix at or under it.
    /// </summary>
    private void AssertUnderPublishedMaximum(string fixName, CifpSpeedRestriction published, double crossingIas)
    {
        _output.WriteLine($"Crossed {fixName} at {crossingIas:F0} kt; published {published.Type} {published.SpeedKts}");
        Assert.Equal(CifpSpeedRestrictionType.AtOrBelow, published.Type);
        Assert.True(crossingIas <= published.SpeedKts + SnapKts, $"Crossed {fixName} at {crossingIas:F1}, over its {published.SpeedKts} maximum");
    }

    private void AssertFliesPublished(string fixName, CifpSpeedRestriction published, double crossingIas)
    {
        _output.WriteLine($"Crossed {fixName} at {crossingIas:F0} kt; published {published.Type} {published.SpeedKts}");
        Assert.NotEqual(CifpSpeedRestrictionType.AtOrAbove, published.Type);
        Assert.InRange(crossingIas, published.SpeedKts - ResumedMarginKts, published.SpeedKts + CrossingToleranceKts);
    }

    /// <summary>
    /// An approach clearance cancels every speed assigned before it (7110.65 5-7-1.d), the speed an earlier CFIX would
    /// revert to past its fix included: after "SPD 250", "CFIX X 110 230" and then "CAPP I30", each its own transmission,
    /// passing X does not put the 250 back. The clearance cancels the earlier transmission's 230 at X too, and X takes its
    /// published speed back — the STAR's 260 at GRUDG — since the level spawn leaves the STAR active and the approach
    /// publishes none at X.
    /// </summary>
    [Fact]
    public void EarlierSpeed_ThenCfixWithSpeed_ThenApproachClearance_DoesNotRevertToTheEarlierSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "SPD 250");
        Tick(harness, 5);
        NavigationTarget fix = aircraft.Targets.NavigationRoute[0];
        SendOk(harness, $"CFIX {fix.Name} 110 230");
        Assert.Equal(250, fix.RevertAssignedSpeed);
        SendOk(harness, "CAPP I30");

        Assert.False(aircraft.Targets.HasExplicitSpeedCommand);
        Assert.Equal(new CifpSpeedRestriction(GrudgPublishedKts, CifpSpeedRestrictionType.Mandatory), fix.SpeedRestriction);
        Assert.Null(fix.RevertSpeed);
        Assert.Null(fix.RevertAssignedSpeed);

        TickUntilPassed(harness, fix.Name);
        Assert.NotEqual(250, aircraft.Targets.AssignedSpeed);
        Assert.NotEqual(250, aircraft.Targets.TargetSpeed);
        Assert.False(aircraft.Targets.HasExplicitSpeedCommand);
    }

    // --- An altitude-only crossing leaves the fix's published speed the procedure's ---

    /// <summary>
    /// A CFIX carrying only an altitude restates only the crossing altitude: in "CFIX X 110, DVIA" the fix's published
    /// speed stays the procedure's, so the descend via neither assigns it nor holds it as the controller's.
    /// </summary>
    [Fact]
    public void AltitudeOnlyCfix_OnPublishedSpeedFix_ThenDvia_LeavesNoAssignedSpeed()
    {
        if (JoinedThen(fix => $"CFIX {fix} 110, DVIA") is not var (harness, fixName, published))
        {
            return;
        }

        AssertPublishedSpeedNotAssigned(harness.Aircraft, fixName, published);
    }

    /// <summary>"DVIA, CFIX X 110" ends where "CFIX X 110, DVIA" does, with no speed assigned.</summary>
    [Fact]
    public void Dvia_ThenAltitudeOnlyCfix_OnPublishedSpeedFix_LeavesNoAssignedSpeed()
    {
        if (
            (JoinedThen(fix => $"DVIA, CFIX {fix} 110") is not var (harness, fixName, published))
            || (JoinedThen(fix => $"CFIX {fix} 110, DVIA") is not var (cfixFirst, _, _))
        )
        {
            return;
        }

        AssertPublishedSpeedNotAssigned(harness.Aircraft, fixName, published);
        AssertSameEndState(cfixFirst.Aircraft, harness.Aircraft, fixName);
    }

    /// <summary>As <see cref="AltitudeOnlyCfix_OnPublishedSpeedFix_ThenDvia_LeavesNoAssignedSpeed"/>: "CFIX X 110, CAPP I30".</summary>
    [Fact]
    public void AltitudeOnlyCfix_OnPublishedSpeedFix_ThenApproachClearance_LeavesNoAssignedSpeed()
    {
        if (JoinedThen(fix => $"CFIX {fix} 110, CAPP I30") is not var (harness, fixName, published))
        {
            return;
        }

        AssertPublishedSpeedNotAssigned(harness.Aircraft, fixName, published);
    }

    /// <summary>"CAPP I30, CFIX X 110" ends where "CFIX X 110, CAPP I30" does, with no speed assigned.</summary>
    [Fact]
    public void ApproachClearance_ThenAltitudeOnlyCfix_OnPublishedSpeedFix_LeavesNoAssignedSpeed()
    {
        if (
            (JoinedThen(fix => $"CAPP I30, CFIX {fix} 110") is not var (harness, fixName, published))
            || (JoinedThen(fix => $"CFIX {fix} 110, CAPP I30") is not var (cfixFirst, _, _))
        )
        {
            return;
        }

        AssertPublishedSpeedNotAssigned(harness.Aircraft, fixName, published);
        AssertSameEndState(cfixFirst.Aircraft, harness.Aircraft, fixName);
    }

    /// <summary>
    /// An altitude-only CFIX in a transmission after the descend via leaves the fix's speed the procedure's: crossing the
    /// fix records its published speed as the last one crossed (AIM 5-4-1 NOTE 2).
    /// </summary>
    [Fact]
    public void Dvia_ThenAltitudeOnlyCfixLater_CrossesTheFixAtItsPublishedSpeed()
    {
        if (JoinedThen(_ => "DVIA") is not var (harness, fixName, published))
        {
            return;
        }

        SendOk(harness, $"CFIX {fixName} 110");

        AssertPublishedSpeedNotAssigned(harness.Aircraft, fixName, published);
        TickUntilPassed(harness, fixName);
        Assert.Equal(published.SpeedKts, harness.Aircraft.Procedure.LastCrossedPublishedSpeedKts);
    }

    /// <summary>As <see cref="Dvia_ThenAltitudeOnlyCfixLater_CrossesTheFixAtItsPublishedSpeed"/>, after an approach clearance.</summary>
    [Fact]
    public void ApproachClearance_ThenAltitudeOnlyCfixLater_CrossesTheFixAtItsPublishedSpeed()
    {
        if (JoinedThen(_ => "CAPP I30") is not var (harness, fixName, published))
        {
            return;
        }

        SendOk(harness, $"CFIX {fixName} 110");

        AssertPublishedSpeedNotAssigned(harness.Aircraft, fixName, published);
        TickUntilPassed(harness, fixName);
        Assert.Equal(published.SpeedKts, harness.Aircraft.Procedure.LastCrossedPublishedSpeedKts);
    }

    /// <summary>
    /// A level spawn leaves the STAR active without descend via, so "CFIX X 110, DVIA" overlays the STAR's published
    /// restrictions on the route the clearance hands to via mode: X keeps the crossing altitude restated with the descend
    /// via and takes the STAR's published speed, which the CFIX did not restate.
    /// </summary>
    [Fact]
    public void AltitudeOnlyCfixAndDvia_WithTheStarActive_TakesThePublishedSpeedAndKeepsTheCrossingAltitude()
    {
        if ((BuildHarness() is not { } harness) || (BuildHarness() is not { } reference))
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        Assert.Equal("OAKES3", aircraft.Procedure.ActiveStarId);
        string fixName = aircraft.Targets.NavigationRoute[0].Name;
        SendOk(reference, "DVIA");
        CifpSpeedRestriction published = Assert.IsType<CifpSpeedRestriction>(RouteFix(reference.Aircraft, fixName).SpeedRestriction);

        SendOk(harness, $"CFIX {fixName} 110, DVIA");

        NavigationTarget fix = RouteFix(aircraft, fixName);
        Assert.Equal(published, fix.SpeedRestriction);
        Assert.Equal(11000, fix.AltitudeRestriction?.Altitude1Ft);
        Assert.Null(aircraft.Targets.AssignedSpeed);
    }

    // --- An approach clearance cancels a crossing speed of an earlier transmission (7110.65 5-7-1.d) ---

    /// <summary>
    /// "CFIX X 110 230" and then "CAPP I30", each its own transmission: the approach clearance cancels the crossing speed
    /// at X, which carries its published speed again with no speed stamp, and leaves the crossing altitude and its altitude
    /// reverts alone. The crossing's speed reverts go.
    /// </summary>
    [Fact]
    public void EarlierCfixSpeed_ThenApproachClearance_RestoresThePublishedSpeedAtTheFix()
    {
        // A descent to 8,000 continues the one the crossing at 11,000 starts, and a slowdown to 250 is still under way when
        // the CFIX is issued, so the crossing keeps both an altitude and a speed to revert to past the fix.
        if (JoinedThen(_ => "DM 80, SPD 250") is not var (harness, fixName, published))
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, $"CFIX {fixName} 110 {published.SpeedKts - 30}");
        NavigationTarget crossing = RouteFix(aircraft, fixName);
        CifpAltitudeRestriction? crossingAltitude = crossing.AltitudeRestriction;
        double? revertAltitude = crossing.RevertAltitude;
        double? revertAssignedAltitude = crossing.RevertAssignedAltitude;
        Assert.NotNull(revertAltitude);
        Assert.NotNull(crossing.RevertSpeed);
        Assert.Equal(250, crossing.RevertAssignedSpeed);

        SendOk(harness, "CAPP I30");
        NavigationTarget fix = RouteFix(aircraft, fixName);
        _output.WriteLine($"After CAPP: {fixName} speed {fix.SpeedRestriction?.SpeedKts}, target speed {aircraft.Targets.TargetSpeed}");

        Assert.Equal(published, fix.SpeedRestriction);
        Assert.Null(fix.SpeedTransmissionId);
        Assert.Equal(crossingAltitude, fix.AltitudeRestriction);
        Assert.Equal(revertAltitude, fix.RevertAltitude);
        Assert.Equal(revertAssignedAltitude, fix.RevertAssignedAltitude);
        Assert.Null(fix.RevertSpeed);
        Assert.Null(fix.RevertAssignedSpeed);
    }

    /// <summary>
    /// After "SPD 250" and "CFIX X 110 230" on the fix after the active one, a speed restated with the approach clearance
    /// ("SPD 240, CAPP I30") governs over that older crossing (7110.65 5-7-1.c, d): when fix sequencing makes X the next fix
    /// it does not apply the 230, so the aircraft crosses X at the 240 and holds it past X, with neither the 250 nor the 230
    /// back.
    /// </summary>
    [Fact]
    public void EarlierSpeed_ThenCfixWithSpeed_ThenRestatedSpeedWithApproach_PassingTheFixKeepsTheRestatedSpeed()
    {
        if (JoinedThen(_ => "SPD 250") is not var (harness, _, _))
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        Tick(harness, 5);
        NavigationTarget fix = aircraft.Targets.NavigationRoute[1];
        SendOk(harness, $"CFIX {fix.Name} 110 230");
        SendOk(harness, "SPD 240, CAPP I30");

        (double crossingIas, _) = TickUntilPassed(harness, fix.Name);
        double? targetSpeed = aircraft.Targets.TargetSpeed;
        _output.WriteLine($"Past {fix.Name}: target speed {targetSpeed}, assigned {aircraft.Targets.AssignedSpeed}");
        Assert.InRange(crossingIas, 240 - SnapKts, 240 + SnapKts);
        Assert.Equal(240, aircraft.Targets.AssignedSpeed);
        // A reached speed leaves no target behind, so a null target is the 240 held.
        Assert.True(
            (targetSpeed is null) || (Math.Abs(targetSpeed.Value - 240) <= SnapKts),
            $"Past {fix.Name} the speed target is {targetSpeed}, not the restated 240"
        );
    }

    /// <summary>
    /// A deferred approach clearance ("CAPP I30" on OAKES3) appends the approach's fixes after the STAR's connecting fix,
    /// each with its published speed. A descend via in a later transmission cancels only the speeds ATC assigned
    /// (7110.65 5-7-1.d), and a pilot keeps a published speed (AIM 5-4-1 NOTE), so every appended fix keeps the speed it
    /// carried. The pending clearance records the transition selected when it was issued, before its fixes joined the route.
    /// </summary>
    [Fact]
    public void DeferredApproachClearance_ThenDvia_KeepsTheApproachFixSpeeds()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "JARR OAKES3");
        var starFixes = new HashSet<string>(aircraft.Targets.NavigationRoute.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        string? selected = ApproachCommandHandler.SelectBestTransition(I30(), aircraft)?.Name;
        Assert.NotNull(selected);
        SendOk(harness, "CAPP I30");
        Assert.Equal(selected, aircraft.Approach.PendingClearance!.Clearance.TransitionName);
        var appendedSpeeds = aircraft
            .Targets.NavigationRoute.Where(f => !starFixes.Contains(f.Name) && (f.SpeedRestriction is not null))
            .ToDictionary(f => f.Name, f => f.SpeedRestriction!, StringComparer.OrdinalIgnoreCase);
        _output.WriteLine($"Appended approach fix speeds: {string.Join(" ", appendedSpeeds.Select(p => $"{p.Key}({p.Value.SpeedKts})"))}");
        Assert.NotEmpty(appendedSpeeds);

        SendOk(harness, "DVIA");

        foreach ((string name, CifpSpeedRestriction speed) in appendedSpeeds)
        {
            Assert.Equal(speed, RouteFix(aircraft, name).SpeedRestriction);
        }
    }

    /// <summary>
    /// A join approach ("JAPP I30" on OAKES3) records on its active clearance the transition it selected when it was issued.
    /// </summary>
    [Fact]
    public void JoinApproach_RecordsTheSelectedTransition()
    {
        if (BuildHarness() is not { } harness)
        {
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        SendOk(harness, "JARR OAKES3");
        string? selected = ApproachCommandHandler.SelectBestTransition(I30(), aircraft)?.Name;
        Assert.NotNull(selected);
        SendOk(harness, "JAPP I30");
        Assert.Equal(selected, aircraft.Phases!.ActiveApproach!.TransitionName);
    }

    private static CifpApproachProcedure I30() => Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("KOAK", "I30"));

    /// <summary>
    /// An approach clearance's published speeds come from the transition it cleared and the common legs only. On KOAK's
    /// H12-Z, FREEM carries 210 on the HIRMO transition, which neither the NRTHM transition nor the common legs name: a
    /// clearance on HIRMO has the 210 at FREEM, and one on NRTHM has no speed there.
    /// </summary>
    [Fact]
    public void ClearedApproach_ReadsOnlyTheClearedTransitionsSpeeds()
    {
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("KOAK", "H12-Z"));
        Assert.Equal(210, procedure.Transitions["HIRMO"].Legs.First(l => l.FixIdentifier == "FREEM").Speed?.SpeedKts);

        Assert.Equal(new CifpSpeedRestriction(210, CifpSpeedRestrictionType.AtOrBelow), ClearedSpeeds(procedure, "HIRMO").GetValueOrDefault("FREEM"));
        Assert.Null(ClearedSpeeds(procedure, "NRTHM").GetValueOrDefault("FREEM"));
    }

    /// <summary>
    /// The published speeds <see cref="NavigationCommandHandler.ClearedApproachSpeeds"/> reads for an aircraft cleared on
    /// <paramref name="procedure"/>'s <paramref name="transitionName"/>.
    /// </summary>
    private static Dictionary<string, CifpSpeedRestriction> ClearedSpeeds(CifpApproachProcedure procedure, string transitionName)
    {
        var aircraft = new AircraftState
        {
            Callsign = "UAL1",
            AircraftType = "B738",
            Position = new LatLon(37.7, -122.2),
            Phases = new PhaseList
            {
                ActiveApproach = new ApproachClearance
                {
                    TransitionName = transitionName,
                    ApproachId = procedure.ApproachId,
                    AirportCode = "KOAK",
                    RunwayId = procedure.Runway!,
                    FinalApproachCourse = new TrueHeading(0),
                    Procedure = procedure,
                },
            },
        };
        return NavigationCommandHandler.ClearedApproachSpeeds(aircraft);
    }

    /// <summary>
    /// A fresh harness that has joined OAKES3 (<c>JARR OAKES3</c>), so its fixes carry the STAR's published speeds, then sent
    /// the transmission <paramref name="block"/> builds from the name of the first fix with a published speed; returns the
    /// harness, that fix's name and its published speed.
    /// </summary>
    private (OakesHarness Harness, string FixName, CifpSpeedRestriction Published)? JoinedThen(Func<string, string> block)
    {
        if (BuildHarness() is not { } harness)
        {
            return null;
        }

        SendOk(harness, "JARR OAKES3");
        NavigationTarget fix = NextSpeedRestrictedFix(harness.Aircraft);
        CifpSpeedRestriction published = fix.SpeedRestriction!;
        SendOk(harness, block(fix.Name));
        return (harness, fix.Name, published);
    }

    /// <summary>No speed is assigned, and <paramref name="fixName"/>, still on the route, carries its published speed.</summary>
    private static void AssertPublishedSpeedNotAssigned(AircraftState aircraft, string fixName, CifpSpeedRestriction published)
    {
        Assert.Null(aircraft.Targets.AssignedSpeed);
        Assert.Equal(published, RouteFix(aircraft, fixName).SpeedRestriction);
    }

    /// <summary>The two aircraft end with the same speed state and the same restrictions on <paramref name="fixName"/>.</summary>
    private static void AssertSameEndState(AircraftState a, AircraftState b, string fixName)
    {
        AssertSameSpeedState(a, b);
        NavigationTarget fixA = RouteFix(a, fixName);
        NavigationTarget fixB = RouteFix(b, fixName);
        Assert.Equal(fixA.AltitudeRestriction, fixB.AltitudeRestriction);
        Assert.Equal(fixA.SpeedRestriction, fixB.SpeedRestriction);
    }

    private static NavigationTarget RouteFix(AircraftState aircraft, string fixName) =>
        Assert.Single(aircraft.Targets.NavigationRoute, f => f.Name.Equals(fixName, StringComparison.OrdinalIgnoreCase));

    private static void AssertSameSpeedState(AircraftState a, AircraftState b)
    {
        AssertSameAssignedSpeedState(a, b);
        Assert.Equal(a.Procedure.LastProcedureSpeedKts, b.Procedure.LastProcedureSpeedKts);
    }

    private static void AssertSameAssignedSpeedState(AircraftState a, AircraftState b)
    {
        Assert.Equal(a.Targets.AssignedSpeed, b.Targets.AssignedSpeed);
        Assert.Equal(a.Targets.TargetSpeed, b.Targets.TargetSpeed);
        Assert.Equal(a.Targets.SpeedCeiling, b.Targets.SpeedCeiling);
        Assert.Equal(a.Targets.SpeedFloor, b.Targets.SpeedFloor);
        Assert.Equal(a.Targets.TargetMach, b.Targets.TargetMach);
        Assert.Equal(a.Targets.HasExplicitSpeedCommand, b.Targets.HasExplicitSpeedCommand);
        Assert.Equal(a.Targets.SpeedCommandIsControllerIssued, b.Targets.SpeedCommandIsControllerIssued);
        Assert.Equal(a.Procedure.SpeedRestrictionsDeleted, b.Procedure.SpeedRestrictionsDeleted);
    }

    /// <summary>Spawns on OAKES3, descends via and crosses the first fix with a published speed; returns that speed.</summary>
    private (OakesHarness Harness, CifpSpeedRestriction Crossed)? PastFirstPublishedSpeed()
    {
        if (BuildHarness() is not { } harness)
        {
            return null;
        }

        SendOk(harness, "DVIA");
        NavigationTarget crossed = NextSpeedRestrictedFix(harness.Aircraft);
        CifpSpeedRestriction crossedSpeed = crossed.SpeedRestriction!;
        Assert.NotEqual(CifpSpeedRestrictionType.AtOrAbove, crossedSpeed.Type);
        TickUntilPassed(harness, crossed.Name);
        Assert.Equal(crossedSpeed.SpeedKts, harness.Aircraft.Procedure.LastCrossedPublishedSpeedKts);
        return (harness, crossedSpeed);
    }

    private static CommandResult Send(OakesHarness harness, string command) => harness.Engine.SendCommand(harness.Aircraft.Callsign, command);

    private static ConstrainedForceDirectToCommand ConstrainedDirect(NavigationTarget first, NavigationTarget second, int altitudeFt, int speedKts) =>
        new(
            [
                new ResolvedFix(first.Name, first.Position.Lat, first.Position.Lon),
                new ResolvedFix(second.Name, second.Position.Lat, second.Position.Lon),
            ],
            new Dictionary<int, ConstrainedFixAltitude> { [1] = new(altitudeFt, CrossFixAltitudeType.At) },
            new Dictionary<int, int> { [1] = speedKts },
            null
        );

    /// <summary>Along-route distance (nm) to <paramref name="fixName"/>, measured as the speed planner measures it.</summary>
    private static double RouteDistanceNm(AircraftState aircraft, string fixName)
    {
        List<NavigationTarget> route = aircraft.Targets.NavigationRoute;
        double distanceNm = GeoMath.DistanceNm(aircraft.Position, route[0].Position);
        for (int i = 0; !route[i].Name.Equals(fixName, StringComparison.OrdinalIgnoreCase); i++)
        {
            distanceNm += GeoMath.DistanceNm(route[i].Position, route[i + 1].Position);
        }

        return distanceNm;
    }

    private static NavigationTarget NextSpeedRestrictedFix(AircraftState aircraft) =>
        aircraft.Targets.NavigationRoute.First(t => t.SpeedRestriction is not null);

    private static void Tick(OakesHarness harness, int seconds)
    {
        for (int t = 0; t < seconds; t++)
        {
            harness.Engine.TickOneSecond();
        }
    }

    /// <summary>
    /// Ticks until the planner targets a speed while <paramref name="fixName"/> is still ahead: a via clearance leaves the
    /// slowdown for a lower speed there to the planner, so the aircraft changes speed only from then on.
    /// </summary>
    private void TickUntilThePlannerSlowsFor(OakesHarness harness, string fixName)
    {
        AircraftState aircraft = harness.Aircraft;
        for (int t = 1; t <= 1800; t++)
        {
            harness.Engine.TickOneSecond();
            Assert.True(
                aircraft.Targets.NavigationRoute.Exists(f => f.Name.Equals(fixName, StringComparison.OrdinalIgnoreCase)),
                $"The aircraft passed {fixName} with no speed targeted"
            );
            if (aircraft.Targets.TargetSpeed is { } target)
            {
                _output.WriteLine($"The planner targets {target:F0} kt {t} s on, at {aircraft.IndicatedAirspeed:F0} kt");
                return;
            }
        }

        Assert.Fail($"No speed targeted before {fixName} within 1800 s");
    }

    /// <summary>Ticks until <paramref name="fixName"/> leaves the route; returns the speed on that tick and the highest on the way.</summary>
    private (double CrossingIas, double MaxIas) TickUntilPassed(OakesHarness harness, string fixName)
    {
        AircraftState aircraft = harness.Aircraft;
        double maxIas = aircraft.IndicatedAirspeed;
        for (int t = 1; t <= 1800; t++)
        {
            harness.Engine.TickOneSecond();
            maxIas = Math.Max(maxIas, aircraft.IndicatedAirspeed);
            if (!aircraft.Targets.NavigationRoute.Exists(f => f.Name.Equals(fixName, StringComparison.OrdinalIgnoreCase)))
            {
                _output.WriteLine(
                    $"Passed {fixName} after {t} s at {aircraft.IndicatedAirspeed:F0} kt, {aircraft.Altitude:F0} ft, max {maxIas:F0} kt"
                );
                return (aircraft.IndicatedAirspeed, maxIas);
            }
        }

        Assert.Fail($"The aircraft did not pass {fixName} within 1800 s");
        return (0, 0);
    }

    private void SendOk(OakesHarness harness, string command)
    {
        CommandResult result = harness.Engine.SendCommand(harness.Aircraft.Callsign, command);
        _output.WriteLine($"{command} -> {result.Message} (IAS {harness.Aircraft.IndicatedAirspeed:F0})");
        Assert.True(result.Success, $"{command}: {result.Message}");
    }

    private OakesHarness? BuildHarness()
    {
        OakesHarness? harness = DescendViaSupersedesEarlierAltitudeTests.BuildOakesHarness(_output, 16000);
        if (harness is null)
        {
            _output.WriteLine("KOAK ground layout is unavailable, skipping");
            return null;
        }

        // The harness spawns at OAKES, the STAR's entry fix; start on the STAR past it so the next fix is ahead.
        TickUntilPassed(harness, harness.Aircraft.Targets.NavigationRoute[0].Name);
        string route = string.Join(" ", harness.Aircraft.Targets.NavigationRoute.Select(t => $"{t.Name}({t.SpeedRestriction?.SpeedKts})"));
        _output.WriteLine($"IAS {harness.Aircraft.IndicatedAirspeed:F0}, speeds {route}");
        return harness;
    }

    /// <summary>
    /// A B738 airborne off KSFO 28R at 1,500 ft and 200 kt, filed on WESLA5 with no SID active yet, flying direct WESLA:
    /// the CVIA activates the filed SID and overlays its published WESLA restriction (at or above 2,000, 230 kt).
    /// </summary>
    private static AircraftState BuildWeslaDeparture()
    {
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition("WESLA") ?? throw new InvalidOperationException("WESLA not in navdata");
        var aircraft = new AircraftState
        {
            Callsign = "UAL123",
            AircraftType = "B738",
            Position = new LatLon(37.625, -122.40),
            TrueHeading = new TrueHeading(284),
            TrueTrack = new TrueHeading(284),
            Altitude = 1500,
            IndicatedAirspeed = 200,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KSFO",
                Destination = "KLAX",
                Route = "WESLA5",
                Altitude = PlannedAltitude.Ifr(35000),
                FlightRules = "IFR",
            },
        };
        aircraft.Procedure.DepartureRunway = "28R";
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "WESLA", Position = new LatLon(lat, lon) });
        return aircraft;
    }

    private static SimulationEngine NewEngine(string airport) =>
        new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "dvia-speed-resume",
                ScenarioName = "Via clearances and RNS resume published speeds",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = airport,
            },
        };
}
