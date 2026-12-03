using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests;

/// <summary>
/// Any fix of the cleared procedure is on the approach (AIM 5-4-6.a: feeder routes are part of the approach clearance), so a
/// direct to it keeps the approach clearance: a fix on another transition switches the approach to that transition, with
/// its hold-in-lieu; a fix the join trimmed off is flown to and the approach continues along the procedure from it. In a
/// procedure turn, a direct to the turn's own fix lets the turn continue.
/// </summary>
public class Yaat3212DctOtherCasesTests
{
    [Fact]
    public void Dct_ToAFixOnAnotherTransition_SwitchesToThatTransition()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KSFO", "I28R", ["EDDYY", "SIDBY", "CEPIN"], 0, "JAPP I28R");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Assert.Equal("EDDYY", cleared.TransitionName);

        Send(engine, aircraft, "DCT DUMBA");

        AssertKept(aircraft, cleared);
        Assert.Equal("DUMBA", cleared.TransitionName);
        AssertFlyingTo(aircraft, "DUMBA");
        AssertNextFixes(aircraft, "DUMBA", "CEPIN");
    }

    [Fact]
    public void Dct_ToTheIafOfAnotherTransition_FliesThatTransitionsHoldInLieu()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KMRY", "L28L", ["WIGGL", "CHRLE"], 0, "JAPP L28L");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Assert.Equal("WIGGL", cleared.TransitionName);

        Send(engine, aircraft, "DCT SNS");

        AssertKept(aircraft, cleared);
        Assert.Equal("SNS", cleared.TransitionName);
        AssertFlyingTo(aircraft, "SNS");
        AssertNextFixes(aircraft, "SNS", "CHRLE");
        AssertOneCircuitAhead(aircraft, "CHRLE");
    }

    [Fact]
    public void Dct_ToAFixOnAnotherTransition_AfterASnapshotRestore_LooksTheProcedureUpAgain()
    {
        (_, AircraftState original) = Inbound("KSFO", "I28R", ["EDDYY", "SIDBY", "CEPIN"], 0, "JAPP I28R");
        AircraftState aircraft = RoundTrip(original);
        ApproachClearance cleared = Assert.IsType<ApproachClearance>(aircraft.Phases?.ActiveApproach);
        Assert.Null(cleared.Procedure);
        SimulationEngine engine = NewEngine("SFO");
        engine.World.AddAircraft(aircraft);

        Send(engine, aircraft, "DCT DUMBA");

        AssertKept(aircraft, cleared);
        Assert.Equal("DUMBA", cleared.TransitionName);
        AssertNextFixes(aircraft, "DUMBA", "CEPIN");
        AircraftState restored = RoundTrip(aircraft);
        Assert.Equal("DUMBA", restored.Phases?.ActiveApproach?.TransitionName);
        AssertFlyingTo(restored, "DUMBA");
        AssertNextFixes(restored, "DUMBA", "CEPIN");
    }

    [Fact]
    public void Dct_ToAFixTheJoinTrimmedOff_FliesToItAndKeepsTheHoldAhead()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KMRY", "I10R", ["SNS", "ZEBED", "MINCK"], 1, "JAPP I10R");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        string? transition = cleared.TransitionName;
        AssertFlyingTo(aircraft, "ZEBED");

        Send(engine, aircraft, "DCT SNS");

        AssertKept(aircraft, cleared);
        Assert.Equal(transition, cleared.TransitionName);
        AssertFlyingTo(aircraft, "SNS");
        AssertNextFixes(aircraft, "SNS", "ZEBED");
        AssertOneCircuitAhead(aircraft, "ZEBED");
    }

    [Fact]
    public void Dct_ToAFixTheJoinTrimmedOff_FliesOnAlongTheTransition()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KSJC", "L30L", ["BORED", "SWIGS", "KLIDE", "ZULUP"], 2, "JAPP L30L");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        AssertFlyingTo(aircraft, "KLIDE");

        Send(engine, aircraft, "DCT SWIGS");

        AssertKept(aircraft, cleared);
        Assert.Equal("BORED", cleared.TransitionName);
        AssertFlyingTo(aircraft, "SWIGS");
        AssertNextFixes(aircraft, "SWIGS", "KLIDE", "ZULUP");
    }

    [Theory]
    [InlineData("KFCM", "I10R", "GEP FCM STUBR", "STUBR")]
    [InlineData("KSAN", "I09-Z", "MZB GATTO", "GATTO")]
    [InlineData("KSNS", "S13", "SNS SAMES", "SAMES")]
    public void Dct_ToTheProcedureTurnFix_InTheTurn_KeepsTheTurn(string airport, string approachId, string route, string turnFix)
    {
        (SimulationEngine engine, AircraftState aircraft) = InTheTurn(airport, approachId, route, turnFix);
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        ProcedureTurnPhase turn = Assert.IsType<ProcedureTurnPhase>(aircraft.Phases.CurrentPhase);

        Send(engine, aircraft, $"DCT {turnFix}");

        AssertKept(aircraft, cleared);
        Assert.Same(turn, aircraft.Phases.CurrentPhase);
        Assert.Equal(turnFix, aircraft.Targets.NavigationRoute[0].Name);
    }

    /// <summary>
    /// Pins the outcome as it stands: IXUVY is the MAP on KSNS S13, and the approach's fix lists stop at the MAP
    /// (<c>BuildFixesFromLegs</c>), so it is not a fix of the approach chain and a direct to it in the turn cancels the
    /// approach, with the warning.
    /// </summary>
    [Fact]
    public void Dct_PastTheProcedureTurnFix_InTheTurn_CancelsTheApproachAsBefore()
    {
        (SimulationEngine engine, AircraftState aircraft) = InTheTurn("KSNS", "S13", "SNS SAMES", "SAMES");

        Send(engine, aircraft, "DCTF IXUVY");

        AssertCancelled(aircraft);
    }

    /// <summary>
    /// Pins the outcome as it stands: a direct to the common fix outbound of the procedure turn's fix (KSNS S13's IF SEWOF)
    /// skips the turn and flies to it, so a later change of that behaviour shows here.
    /// </summary>
    [Fact]
    public void Dct_ToTheCommonFixBeforeTheProcedureTurnFix_InTheTurn_SkipsTheTurnAsBefore()
    {
        (SimulationEngine engine, AircraftState aircraft) = InTheTurn("KSNS", "S13", "SNS SAMES", "SAMES");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT SEWOF");

        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, "SEWOF");
        AssertNoTurnAhead(aircraft);
    }

    [Fact]
    public void Dct_BackToTheFirstTransitionAfterASwitch_SwitchesBack()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KSFO", "I28R", ["EDDYY", "SIDBY", "CEPIN"], 0, "JAPP I28R");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Send(engine, aircraft, "DCT DUMBA");
        Assert.Equal("DUMBA", cleared.TransitionName);

        Send(engine, aircraft, "DCT EDDYY");

        AssertKept(aircraft, cleared);
        Assert.Equal("EDDYY", cleared.TransitionName);
        AssertFlyingTo(aircraft, "EDDYY");
        AssertNextFixes(aircraft, "EDDYY", "SIDBY", "CEPIN");
    }

    [Fact]
    public void Dct_ToAFixOfTheTransitionSwitchedAwayFrom_RebuildsThatTransition()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KSFO", "I28R", ["EDDYY", "SIDBY", "CEPIN"], 0, "JAPP I28R");
        Send(engine, aircraft, "DCT DUMBA");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT SIDBY");

        AssertKept(aircraft, cleared);
        Assert.Equal("SIDBY", cleared.TransitionName);
        AssertFlyingTo(aircraft, "SIDBY");
        AssertNextFixes(aircraft, "SIDBY", "CEPIN");
    }

    [Fact]
    public void Dct_BackAfterTwoSwitches_SwitchesBackToTheFirstTransition()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KSFO", "I28R", ["EDDYY", "SIDBY", "CEPIN"], 0, "JAPP I28R");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Send(engine, aircraft, "DCT DUMBA");
        Send(engine, aircraft, "DCT ARCHI");
        Assert.Equal("ARCHI", cleared.TransitionName);

        Send(engine, aircraft, "DCT EDDYY");

        AssertKept(aircraft, cleared);
        Assert.Equal("EDDYY", cleared.TransitionName);
        AssertFlyingTo(aircraft, "EDDYY");
    }

    [Fact]
    public void Dct_ToAFixAlreadySequencedInTheRunningPhase_CancelsTheApproach()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KMRY", "L28L", ["SNS", "CHRLE"], 0, "JAPP L28L");

        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { CurrentFixIndex: >= 1 }, 900);

        Send(engine, aircraft, "DCT SNS");

        AssertCancelled(aircraft);
    }

    [Fact]
    public void Dct_ToAFixOfACompletedNavigationPhase_CancelsTheApproach()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KMRY", "L28L", ["SNS", "CHRLE"], 0, "JAPP L28L");

        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 1800);

        Send(engine, aircraft, "DCT SNS");

        AssertCancelled(aircraft);
    }

    [Fact]
    public void Dct_ToTheTransitionFixInTheTurn_FliesTheTransitionAndTurnsAgain()
    {
        (SimulationEngine engine, AircraftState aircraft) = InTheTurn("KSNS", "S13", "SNS SAMES", "SAMES");
        aircraft.Targets.AssignedAltitude = null;
        aircraft.Targets.TargetAltitude = null;
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT SNS");

        AssertKept(aircraft, cleared);
        Assert.Equal("SNS", cleared.TransitionName);
        ApproachNavigationPhase lead = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(["SNS"], lead.Fixes.Select(f => f.Name));
        List<Phase> phases = aircraft.Phases!.Phases;
        int turnIndex = phases.FindIndex(aircraft.Phases.CurrentIndex, p => p is ProcedureTurnPhase { FixName: "SAMES" });
        Assert.True(turnIndex > aircraft.Phases.CurrentIndex, "the rebuilt procedure turn is not ahead of the lead");
        ApproachNavigationPhase postTurn = Assert.IsType<ApproachNavigationPhase>(phases[turnIndex + 1]);
        Assert.NotNull(postTurn.PostTurnJoin);
        Assert.Equal(["SEWOF", "SAMES"], postTurn.Fixes.Select(f => f.Name));

        // The direct from the turn holds the present altitude until SNS (AIM 5-4-7.f); sequencing SNS releases it.
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the direct did not hold the present altitude to SNS");
        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ProcedureTurnPhase, 900);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft));
        Assert.Null(aircraft.Targets.AssignedAltitude);

        // The leg to SAMES flies at the published turn-fix altitude (the SAMES TF +04500 floor), not at the turn minimum.
        ProcedureTurnPhase turn = Assert.IsType<ProcedureTurnPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(4500, turn.EntryAltitudeFt);
        Assert.Equal(3300, turn.MinAltitudeFt);
        TickUntil(engine, aircraft, () => aircraft.Targets.TargetAltitude == 4500, 900);

        // Outbound of the fix the maneuver flies at the turn's minimum in both directions.
        TickUntil(engine, aircraft, () => StateOf(turn) != ProcedureTurnPhase.PtState.NavigateToFix, 900);
        Assert.Equal(3300, aircraft.Targets.TargetAltitude);
    }

    /// <summary>
    /// A direct back to the turn's transition from low and with no altitude assigned: the direct holds 3,000 to SNS, and from
    /// there the rebuilt turn's published leg into the fix climbs to SAMES's 4,500, then the turn's minimum outbound.
    /// </summary>
    [Fact]
    public void Dct_ToTheTurnTransition_LowAndNotHeld_ClimbsToTheTurnFixAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KSNS", "S13", ["SNS", "SAMES"], 0, "CAPP", 3000);
        aircraft.Targets.AssignedAltitude = null;
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT SNS");

        AssertKept(aircraft, cleared);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the direct did not hold the present altitude to SNS");
        Assert.Equal(3000, aircraft.Targets.AssignedAltitude);
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ProcedureTurnPhase, 900);

        ProcedureTurnPhase turn = Assert.IsType<ProcedureTurnPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(4500, turn.EntryAltitudeFt);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft));

        // From SNS the published leg into SAMES climbs to its restriction, then the turn's minimum outbound.
        engine.TickOneSecond();
        Assert.Equal(4500, aircraft.Targets.TargetAltitude);
        for (int t = 0; StateOf(turn) == ProcedureTurnPhase.PtState.NavigateToFix; t++)
        {
            Assert.True(t < 1200, "the turn never reached SAMES");
            AssertHolding(aircraft, 4500, t);
            engine.TickOneSecond();
        }

        Assert.Equal(3300, aircraft.Targets.TargetAltitude);
    }

    [Fact]
    public void Dct_ToTheProcedureTurnFixOfAnotherTransition_BuildsTheTurnAtItsPublishedAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KLWS", "I26", ["WHELE", "WIXOP", "CFLSK"], 0, "JAPP I26");
        Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        aircraft.Targets.AssignedAltitude = null;
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT CUPEV");

        AssertKept(aircraft, cleared);
        Assert.Equal("MQG", cleared.TransitionName);
        ProcedureTurnPhase turn = Assert.IsType<ProcedureTurnPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal("CUPEV", turn.FixName);
        Assert.True(turn.EntryAltitudeFt == 0, $"no published lead leg into the turn, so the altitude is held to the fix: {turn.EntryAltitudeFt}");
        Assert.Equal(5500, turn.MinAltitudeFt);

        // The direct holds the present altitude (5,000) until CUPEV; the turn's own altitude resumes there.
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the direct did not hold the present altitude to CUPEV");
        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);
        Assert.Equal(5000, aircraft.Targets.TargetAltitude);

        TickUntil(engine, aircraft, () => !ApproachAltitudeHold.IsHeld(aircraft), 1800);
        Assert.Null(aircraft.Targets.AssignedAltitude);
        Assert.Equal(5500, aircraft.Targets.TargetAltitude);
    }

    /// <summary>
    /// A direct to the turn fix of another transition with an altitude assigned: the turn comes first, so the assigned 5,000
    /// is held to CUPEV and released there, and the turn flies its 5,500 minimum.
    /// </summary>
    [Fact]
    public void Dct_ToTheProcedureTurnFixOfAnotherTransition_WithAnAltitudeAssigned_HoldsItToTheFix_ThenReleasesIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KLWS", "I26", ["WHELE", "WIXOP", "CFLSK"], 0, "JAPP I26");
        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);

        Send(engine, aircraft, "DCT CUPEV");

        ProcedureTurnPhase turn = Assert.IsType<ProcedureTurnPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal("CUPEV", turn.FixName);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the direct did not hold the assigned 5,000 to CUPEV");
        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);
        AssertHeldToTheTurnFix(engine, aircraft, turn, 5000);
        AssertReleasedAtTheTurnFix(aircraft, 5500);
    }

    /// <summary>
    /// A CAPP with a direct to the turn fix and a crossing altitude there (KSNS S13, SAMES): the turn phase is first, so no
    /// published leg leads into the fix and the crossing altitude stands as the target on every tick to SAMES; the turn's
    /// minimum from outbound.
    /// </summary>
    [Fact]
    public void Capp_DctToTheTurnFix_WithACrossingAltitude_KeepsItToTheFix_ThenTheTurnMinimum()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KSNS", "S13", ["SNS", "SAMES"], 0, "CAPP DCT SAMES CFIX 050 S13", 6000);
        ProcedureTurnPhase turn = Assert.IsType<ProcedureTurnPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal("SAMES", turn.FixName);
        Assert.Equal(0, turn.EntryAltitudeFt);

        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
        for (int t = 0; StateOf(turn) == ProcedureTurnPhase.PtState.NavigateToFix; t++)
        {
            Assert.True(t < 1200, "the turn never reached SAMES");
            AssertHolding(aircraft, 5000, t);
            engine.TickOneSecond();
        }

        // SAMES releases the crossing altitude, and once outbound the maneuver flies at the turn's minimum.
        AssertReleasedAtTheTurnFix(aircraft, 3300);
    }

    /// <summary>
    /// A JAPP via the turn's transition is the turn phase first: no published leg leads into the fix, so the present altitude
    /// stands as the target on every tick to SAMES, and the turn's minimum from outbound.
    /// </summary>
    [Fact]
    public void Japp_ViaTheTurnTransition_HoldsPresentAltitudeToTheTurnFix()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KSNS", "S13", ["SNS", "SAMES"], 0, "JAPP S13", 6000);
        ProcedureTurnPhase turn = Assert.IsType<ProcedureTurnPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal("SAMES", turn.FixName);
        Assert.Equal(0, turn.EntryAltitudeFt);

        for (int t = 0; StateOf(turn) == ProcedureTurnPhase.PtState.NavigateToFix; t++)
        {
            Assert.True(t < 1200, "the turn never reached SAMES");
            AssertHolding(aircraft, 6000, t);
            Assert.Equal(6000, aircraft.Altitude, 0);
            engine.TickOneSecond();
        }

        // Once outbound the maneuver flies at the turn's minimum.
        Assert.Equal(3300, aircraft.Targets.TargetAltitude);
    }

    /// <summary>
    /// A JAPP whose turn comes first, with no altitude assigned and a stale target below the present altitude: the present
    /// 6,000 is assigned, held and made the target on every tick to SAMES, where it is released for the turn's minimum.
    /// </summary>
    [Fact]
    public void Japp_TurnFirst_NoAltitudeAssigned_HoldsPresentAltitudeAsTheTargetToTheTurnFix()
    {
        AircraftState aircraft = InboundAircraft("KSNS", "S13", ["SNS", "SAMES"], 1, 6000);
        aircraft.Targets.AssignedAltitude = null;
        aircraft.Targets.TargetAltitude = 4000;
        SimulationEngine engine = NewEngine("SNS");
        engine.World.AddAircraft(aircraft);

        Send(engine, aircraft, "JAPP S13");

        ProcedureTurnPhase turn = Assert.IsType<ProcedureTurnPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal("SAMES", turn.FixName);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the JAPP did not hold the present altitude to SAMES");
        Assert.Equal(6000, aircraft.Targets.AssignedAltitude);
        AssertHeldToTheTurnFix(engine, aircraft, turn, 6000);
        AssertReleasedAtTheTurnFix(aircraft, 3300);
    }

    /// <summary>
    /// A JAPP whose turn comes first after the controller's altitude (CM 6000): that altitude is held to SAMES and released
    /// there (AIM 5-4-7.f), and the turn flies its minimum.
    /// </summary>
    [Fact]
    public void Japp_TurnFirst_AfterAControllersAltitude_HoldsItToTheTurnFix_ThenReleasesIt()
    {
        AircraftState aircraft = InboundAircraft("KSNS", "S13", ["SNS", "SAMES"], 1, 6000);
        aircraft.Targets.AssignedAltitude = null;
        SimulationEngine engine = NewEngine("SNS");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CM 6000");
        Assert.Equal(6000, aircraft.Targets.AssignedAltitude);

        Send(engine, aircraft, "JAPP S13");

        ProcedureTurnPhase turn = Assert.IsType<ProcedureTurnPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal("SAMES", turn.FixName);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the controller's 6,000 was not held to SAMES");
        Assert.Equal(6000, aircraft.Targets.AssignedAltitude);
        AssertHeldToTheTurnFix(engine, aircraft, turn, 6000);
        AssertReleasedAtTheTurnFix(aircraft, 3300);
    }

    [Fact]
    public void ClimbMaintain_BeforeTheTurnFix_IsHeldUntilTheFix_ThenTheTurnMinimum()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KSNS", "S13", ["SNS", "SAMES"], 0, "JAPP S13", 6000);
        ProcedureTurnPhase turn = Assert.IsType<ProcedureTurnPhase>(aircraft.Phases?.CurrentPhase);

        Send(engine, aircraft, "CM 5000");

        Assert.True(ApproachAltitudeHold.IsHeld(aircraft));
        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);

        // Held at 5,000 on every tick of the leg to SAMES, even below the turn's minimum; the turn fix releases it.
        for (int t = 0; StateOf(turn) == ProcedureTurnPhase.PtState.NavigateToFix; t++)
        {
            Assert.True(t < 1200, "the turn never reached SAMES");
            Assert.True(ApproachAltitudeHold.IsHeld(aircraft), $"t={t}: the held CM was released before the fix");
            AssertHolding(aircraft, 5000, t);
            engine.TickOneSecond();
        }

        Assert.False(ApproachAltitudeHold.IsHeld(aircraft));
        Assert.Null(aircraft.Targets.AssignedAltitude);
        Assert.Equal(3300, aircraft.Targets.TargetAltitude);
    }

    /// <summary>
    /// A DM below the turn's minimum given in the outbound leg is held, and a held altitude counts as met (AIM 5-4-7.f: unless a different altitude is assigned by ATC):
    /// the timer turns the aircraft inbound at 2,500 rather than hunting the 3,300 minimum, so the turn inbound comes after
    /// the 60 s outbound timer and well inside the distance cap.
    /// </summary>
    [Fact]
    public void DescendMaintain_BelowTheMinimumInTheOutboundLeg_IsHeldAndTheTimerStillTurnsInbound()
    {
        // From 3,000 the aircraft is still below the minimum on the procedure-turn heading: only the hold counts it as met.
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KSNS", "S13", ["SNS", "SAMES"], 0, "JAPP S13", 3000);
        ProcedureTurnPhase turn = Assert.IsType<ProcedureTurnPhase>(aircraft.Phases?.CurrentPhase);
        TickUntil(engine, aircraft, () => StateOf(turn) == ProcedureTurnPhase.PtState.Outbound, 1200);

        Send(engine, aircraft, "DM 2500");
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft));

        int ptOutboundSeconds = 0;
        for (int t = 0; StateOf(turn) != ProcedureTurnPhase.PtState.TurnToInbound; t++)
        {
            Assert.True(t < 1200, "the timer never turned the aircraft inbound");
            Assert.True(ApproachAltitudeHold.IsHeld(aircraft), $"t={t}: the DM was released in the outbound leg");
            AssertHolding(aircraft, 2500, t);
            engine.TickOneSecond();
            if (StateOf(turn) == ProcedureTurnPhase.PtState.PtOutbound)
            {
                ptOutboundSeconds++;
            }
        }

        AssertHolding(aircraft, 2500, 0);

        // The timer's turn, not the distance cap's: 60 s on the procedure-turn heading, well inside the cap.
        double fromFix = GeoMath.DistanceNm(aircraft.Position, FixPosition(turn.FixName));
        double cap = turn.MaxOutboundDistanceNm - ProcedureTurnPhase.TurnRadiusReserveNm;
        Assert.True(aircraft.Altitude < (turn.MinAltitudeFt - 100), $"turned inbound at {aircraft.Altitude:F0}, not below the minimum");
        Assert.True(fromFix < (cap - 0.5), $"turned inbound {fromFix:F2} nm from {turn.FixName}, at the {cap:F1} nm cap");
        Assert.InRange(ptOutboundSeconds, 55, 65);
    }

    [Fact]
    public void DescendMaintain_InTheOutboundLeg_StaysHeld()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KSNS", "S13", ["SNS", "SAMES"], 0, "JAPP S13", 6000);
        ProcedureTurnPhase turn = Assert.IsType<ProcedureTurnPhase>(aircraft.Phases?.CurrentPhase);
        TickUntil(engine, aircraft, () => StateOf(turn) == ProcedureTurnPhase.PtState.Outbound, 1200);

        Send(engine, aircraft, "DM 4000");

        // An altitude given during the turn is held through it, never raised back to the minimum.
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft));
        for (int t = 0; (t < 30) && (StateOf(turn) != ProcedureTurnPhase.PtState.TurnToInbound); t++)
        {
            engine.TickOneSecond();
            Assert.True(ApproachAltitudeHold.IsHeld(aircraft));
            Assert.Equal(4000, aircraft.Targets.TargetAltitude);
        }
    }

    [Fact]
    public void Rewind_CapturedInTheTurn_ReplaysToTheSameAltitudeTargets()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KSNS", "S13", ["SNS", "SAMES"], 0, "JAPP S13", 6000);
        Assert.IsType<ProcedureTurnPhase>(aircraft.Phases?.CurrentPhase);
        AircraftSnapshotDto captured = aircraft.ToSnapshot();

        var original = new List<double?>();
        var altitudes = new List<double>();
        for (int t = 0; t < 60; t++)
        {
            engine.TickOneSecond();
            original.Add(aircraft.Targets.TargetAltitude);
            altitudes.Add(aircraft.Altitude);
        }

        // The turn phase comes first, so no published leg leads into SAMES: the present 6,000 is held, not the turn-fix altitude.
        Assert.All(altitudes, altitude => Assert.Equal(6000, altitude, 0));

        var restored = AircraftState.FromSnapshot(captured, null);
        SimulationEngine rewind = NewEngine("SNS");
        rewind.World.AddAircraft(restored);
        for (int t = 0; t < 60; t++)
        {
            rewind.TickOneSecond();
            Assert.Equal(original[t], restored.Targets.TargetAltitude);
        }
    }

    [Fact]
    public void Dct_ToATrimmedFixThatStartsAnotherTransition_FliesThatTransitionsHold()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KABE", "I24", ["STW", "MUDRE", "MUSYK"], 2, "JAPP I24");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Assert.Null(cleared.TransitionName);

        Send(engine, aircraft, "DCT MUDRE");

        AssertKept(aircraft, cleared);
        Assert.Equal("MUDRE", cleared.TransitionName);
        AssertFlyingTo(aircraft, "MUDRE");
        AssertOneCircuitAhead(aircraft, "MUDRE");
    }

    [Fact]
    public void Dct_AfterASwitch_KeepsTheControllersCrossingAtAFixOfTheNewTransition()
    {
        AircraftState aircraft = InboundAircraft("KSFO", "I28R", ["EDDYY", "SIDBY", "CEPIN"], 0);
        SimulationEngine engine = NewEngine("SFO");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CFIX CEPIN 4000");
        Send(engine, aircraft, "JAPP I28R");
        ApproachClearance cleared = Assert.IsType<ApproachClearance>(aircraft.Phases?.ActiveApproach);

        Send(engine, aircraft, "DCT DUMBA");

        AssertKept(aircraft, cleared);
        Assert.Equal("DUMBA", cleared.TransitionName);
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        ApproachFix cepin = Assert.Single(nav.Fixes, f => f.Name == "CEPIN");
        Assert.Equal(4000, cepin.Altitude?.Altitude1Ft);
        Assert.Equal(CifpAltitudeRestrictionSource.Atc, cepin.Altitude?.Source);
    }

    [Fact]
    public void StraightIn_SwitchingToATransitionWithAHold_SkipsTheHold()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KMRY", "L28L", ["WIGGL", "CHRLE"], 0, "JAPPSI L28L");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Assert.True(cleared.StraightIn);

        Send(engine, aircraft, "DCT SNS");

        AssertKept(aircraft, cleared);
        Assert.Equal("SNS", cleared.TransitionName);
        AssertFlyingTo(aircraft, "SNS");
        Assert.Empty(aircraft.Phases!.Phases.OfType<HoldingPatternPhase>());
    }

    [Fact]
    public void SwitchingToANoPtTransition_BuildsNoProcedureTurn()
    {
        (SimulationEngine engine, AircraftState aircraft) = InTheTurn("KSNS", "S13", "SNS SAMES", "SAMES");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT SANTY");

        AssertKept(aircraft, cleared);
        Assert.Equal("SANTY", cleared.TransitionName);
        AssertFlyingTo(aircraft, "SANTY");
        AssertNoTurnAhead(aircraft);
    }

    /// <summary>
    /// A fix the common legs hold, and a transition's own legs too, rebuilds along the common legs, not along the first
    /// transition that happens to carry it: the common legs carry no course reversal of their own.
    /// </summary>
    [Fact]
    public void Dct_ToAFixOnlyOnTheCommonLegs_RebuildsAlongTheCommonLegs()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KMRY", "L28L", ["CHRLE", "YITUD"], 1, "JAPP L28L");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Assert.Null(cleared.TransitionName);

        Send(engine, aircraft, "DCT CHRLE");

        AssertKept(aircraft, cleared);
        Assert.Null(cleared.TransitionName);
        AssertFlyingTo(aircraft, "CHRLE");
        Assert.Empty(aircraft.Phases!.Phases.OfType<HoldingPatternPhase>());
    }

    /// <summary>
    /// Pins today's "flown" rule, booked for a ruling: a second direct back to the transition's own fix after a direct past
    /// it rebuilds along that transition and flies its hold.
    /// </summary>
    [Fact]
    public void Dct_ToYitudThenChrle_ViaSns_PinnedPendingRuling()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KMRY", "L28L", ["SNS", "CHRLE"], 0, "JAPP L28L");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Assert.Equal("SNS", cleared.TransitionName);

        Send(engine, aircraft, "DCT YITUD");
        Send(engine, aircraft, "DCT CHRLE");

        AssertKept(aircraft, cleared);
        Assert.Equal("SNS", cleared.TransitionName);
        AssertFlyingTo(aircraft, "CHRLE");
        AssertOneCircuitAhead(aircraft, "CHRLE");
    }

    /// <summary>
    /// Pins today's "flown" rule, booked for a ruling: the same two directs on the WIGGL transition.
    /// </summary>
    [Fact]
    public void Dct_ToYitudThenChrle_ViaWiggl_PinnedPendingRuling()
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound("KMRY", "L28L", ["WIGGL", "CHRLE"], 0, "JAPP L28L");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Assert.Equal("WIGGL", cleared.TransitionName);

        Send(engine, aircraft, "DCT YITUD");
        Send(engine, aircraft, "DCT CHRLE");

        AssertKept(aircraft, cleared);
        Assert.Equal("WIGGL", cleared.TransitionName);
        AssertFlyingTo(aircraft, "CHRLE");
        Assert.Empty(aircraft.Phases!.Phases.OfType<HoldingPatternPhase>());
    }

    private static (SimulationEngine Engine, AircraftState Aircraft) InTheTurn(string airport, string approachId, string route, string turnFix)
    {
        (SimulationEngine engine, AircraftState aircraft) = Inbound(airport, approachId, [.. route.Split(' ')], 0, "CAPP");
        ProcedureTurnPhase turn = Assert.IsType<ProcedureTurnPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(turnFix, turn.FixName);
        return (engine, aircraft);
    }

    private static void AssertKept(AircraftState aircraft, ApproachClearance cleared)
    {
        Assert.Same(cleared, aircraft.Phases?.ActiveApproach);
        Assert.DoesNotContain(aircraft.PendingWarnings, w => w.Contains("cancelled by", StringComparison.Ordinal));
    }

    private static void AssertCancelled(AircraftState aircraft)
    {
        Assert.Null(aircraft.Phases?.ActiveApproach);
        Assert.Contains(
            aircraft.PendingWarnings,
            w => w.StartsWith(aircraft.Callsign, StringComparison.Ordinal) && w.Contains("cancelled by", StringComparison.Ordinal)
        );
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

    private static void AssertOneCircuitAhead(AircraftState aircraft, string holdFix)
    {
        List<Phase> phases = aircraft.Phases!.Phases;
        HoldingPatternPhase hold = Assert.Single(phases.OfType<HoldingPatternPhase>());
        Assert.Equal(holdFix, hold.FixName);
        Assert.Equal(1, hold.MaxCircuits);
        Assert.True(hold.IsHoldInLieu);
        Assert.True(phases.IndexOf(hold) > aircraft.Phases.CurrentIndex, "the hold is not ahead of the running phase");
    }

    private static void AssertNoTurnAhead(AircraftState aircraft) =>
        Assert.Empty(aircraft.Phases!.Phases.Skip(aircraft.Phases.CurrentIndex).OfType<ProcedureTurnPhase>());

    private static AircraftState RoundTrip(AircraftState aircraft)
    {
        string json = JsonSerializer.Serialize(aircraft.ToSnapshot(), RecordingJsonOptions.Default);
        AircraftSnapshotDto dto = Assert.IsType<AircraftSnapshotDto>(
            JsonSerializer.Deserialize<AircraftSnapshotDto>(json, RecordingJsonOptions.Default)
        );
        return AircraftState.FromSnapshot(dto, null);
    }

    private static LatLon FixPosition(string fixName)
    {
        (double Lat, double Lon) position = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition(fixName));
        return new LatLon(position.Lat, position.Lon);
    }

    /// <summary>
    /// A C172 five miles short of <paramref name="route"/>'s fix at <paramref name="toIndex"/> on the course into it,
    /// heading for it with the fixes from it on as its route and <paramref name="approachId"/> expected at
    /// <paramref name="airport"/>, cleared with <paramref name="clearance"/>.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) Inbound(
        string airport,
        string approachId,
        List<string> route,
        int toIndex,
        string clearance,
        double altitude = 5000
    )
    {
        AircraftState aircraft = InboundAircraft(airport, approachId, route, toIndex, altitude);
        SimulationEngine engine = NewEngine(airport[1..]);
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, clearance);
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        return (engine, aircraft);
    }

    /// <summary>
    /// The C172 of <see cref="Inbound"/>, before its clearance: five miles short of <paramref name="route"/>'s fix at
    /// <paramref name="toIndex"/> on the course into it, heading for it with the fixes from it on as its route and
    /// <paramref name="approachId"/> expected at <paramref name="airport"/>.
    /// </summary>
    private static AircraftState InboundAircraft(string airport, string approachId, List<string> route, int toIndex, double altitude = 5000)
    {
        TestVnasData.EnsureInitialized();
        LatLon to = FixPosition(route[toIndex]);
        LatLon from =
            (toIndex > 0)
                ? FixPosition(route[toIndex - 1])
                : GeoMath.ProjectPoint(to, new TrueHeading(GeoMath.BearingTo(FixPosition(route[1]), to)), 1.0);
        LatLon position = GeoMath.ProjectPoint(to, new TrueHeading(GeoMath.BearingTo(to, from)), 5.0);
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, to)),
            Altitude = altitude,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = airport,
                Route = string.Join(' ', route),
            },
        };
        aircraft.Targets.AssignedAltitude = altitude;
        aircraft.Targets.TargetAltitude = altitude;
        foreach (string fix in route.Skip(toIndex))
        {
            aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = fix, Position = FixPosition(fix) });
        }

        aircraft.Approach.Expected = approachId;
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        return aircraft;
    }

    private static SimulationEngine NewEngine(string airportId) =>
        new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "yaat-3212",
                ScenarioName = "dct keeps approach, other cases",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = airportId,
                CommandRunDelayMinSeconds = 0,
                CommandRunDelayMaxSeconds = 0,
            },
        };

    private static void Send(SimulationEngine engine, AircraftState aircraft, string text)
    {
        CommandResult result = engine.SendCommand(aircraft.Callsign, text);
        Assert.True(result.Success, $"'{text}' was refused: {result.Message}");
    }

    private static ProcedureTurnPhase.PtState StateOf(ProcedureTurnPhase turn) =>
        (ProcedureTurnPhase.PtState)((ProcedureTurnPhaseDto)turn.ToSnapshot()).State;

    /// <summary>While held the target is the held altitude, or none once physics has levelled the aircraft there.</summary>
    private static void AssertHolding(AircraftState aircraft, int held, int t) =>
        Assert.True(
            (aircraft.Targets.TargetAltitude is null) || (aircraft.Targets.TargetAltitude == held),
            $"t={t} at {aircraft.Altitude:F0}: target {aircraft.Targets.TargetAltitude}, not the held {held}"
        );

    /// <summary>
    /// On every tick of the leg to the turn's fix the altitude is held: the target is the held altitude (or none once level
    /// there) and the aircraft stays within 50 ft of it.
    /// </summary>
    private static void AssertHeldToTheTurnFix(SimulationEngine engine, AircraftState aircraft, ProcedureTurnPhase turn, int held)
    {
        for (int t = 0; StateOf(turn) == ProcedureTurnPhase.PtState.NavigateToFix; t++)
        {
            Assert.True(t < 1200, $"the turn never reached {turn.FixName}");
            Assert.True(ApproachAltitudeHold.IsHeld(aircraft), $"t={t}: the held {held} was released before {turn.FixName}");
            AssertHolding(aircraft, held, t);
            Assert.True(Math.Abs(aircraft.Altitude - held) <= 50, $"t={t}: at {aircraft.Altitude:F0}, not the held {held}");
            engine.TickOneSecond();
        }
    }

    /// <summary>The turn's fix releases the held altitude; from outbound the target is the turn's minimum.</summary>
    private static void AssertReleasedAtTheTurnFix(AircraftState aircraft, int minimum)
    {
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the held altitude was not released at the turn fix");
        Assert.Null(aircraft.Targets.AssignedAltitude);
        Assert.Equal(minimum, aircraft.Targets.TargetAltitude);
    }

    private static void TickUntil(SimulationEngine engine, AircraftState aircraft, Func<bool> done, int maxSeconds)
    {
        for (int t = 0; (t < maxSeconds) && (!done()); t++)
        {
            engine.TickOneSecond();
        }

        string phases = (aircraft.Phases is { } list) ? string.Join(" ", list.Phases.Select(p => $"{p.Name}:{p.Status}")) : "none";
        Assert.True(
            done(),
            $"the condition did not hold within {maxSeconds} s; phases {phases}; warnings {string.Join(" / ", aircraft.PendingWarnings)}"
        );
    }
}
