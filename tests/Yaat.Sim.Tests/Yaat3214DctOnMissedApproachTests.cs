using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using static Yaat.Sim.Tests.DctKeepsApproachTestKit;

namespace Yaat.Sim.Tests;

/// <summary>
/// YAAT-3214: a direct to a fix of the published missed approach while flying it keeps the rest of the missed approach and
/// its published hold (7110.65 4-8-9.a), and the aircraft climbs to the published missed-approach altitude or the
/// controller's, never holding its present altitude (AIM 5-5-5.a.4, 5-4-21.g, 4-4-10.g). The procedure is KCCR RNAV (GPS) RWY 19R
/// (R19R): its missed approach flies HASPS, then REJOY at or above 3,000, and holds at REJOY.
/// </summary>
public class Yaat3214DctOnMissedApproachTests
{
    private const int PublishedMissedAltitude = 3000;

    [Fact]
    public void Fixture_KccrR19R_MissedApproachHasTwoFixesAndEndsInAHold()
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("KCCR", "R19R"));
        List<ApproachFix> fixes = ApproachCommandHandler.BuildMissedApproachFixes(
            procedure,
            Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KCCR", "19R"))
        );

        Assert.Equal(["HASPS", "REJOY"], fixes.Select(f => f.Name).Distinct());
        Assert.Equal("REJOY", ApproachCommandHandler.ExtractMissedApproachHold(procedure)?.FixName);
        Assert.Equal(PublishedMissedAltitude, ApproachCommandHandler.GetMissedApproachAltitude(fixes));
    }

    /// <summary>Row 2: in the go-around climb with the missed approach queued, a direct to REJOY keeps it and its hold.</summary>
    [Fact]
    public void Dct_InTheGoAroundClimb_ToALaterMissedFix_KeepsTheMissedApproachAndItsHold()
    {
        (SimulationEngine engine, AircraftState aircraft) = GoingAround();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(aircraft.Phases.CurrentPhase);

        Send(engine, aircraft, "DCT REJOY");

        AssertKept(aircraft, cleared);
        Assert.Equal(PhaseStatus.Skipped, goAround.Status);
        ApproachNavigationPhase missed = MissedNav(aircraft);
        Assert.Equal(1, missed.CurrentFixIndex);
        AssertFlyingTo(aircraft, "REJOY");
        AssertHoldAhead(aircraft);
    }

    /// <summary>
    /// Rows 3 and 4: flying the missed approach to HASPS, a direct to REJOY re-points it there; HASPS is skipped, so nothing at it
    /// still applies (AIM 5-4-21.b), and the hold stays ahead.
    /// </summary>
    [Fact]
    public void Dct_OnTheMissed_ToAMissedFixAhead_KeepsTheRestAndTheHold()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        ApproachNavigationPhase missed = MissedNav(aircraft);
        Assert.Equal(0, missed.CurrentFixIndex);

        Send(engine, aircraft, "DCT REJOY");

        AssertKept(aircraft, cleared);
        Assert.Same(missed, aircraft.Phases?.CurrentPhase);
        Assert.Equal(1, missed.CurrentFixIndex);
        AssertFlyingTo(aircraft, "REJOY");
        Assert.DoesNotContain(missed.Fixes.Skip(missed.CurrentFixIndex), f => f.Name == "HASPS");
        AssertHoldAhead(aircraft);
    }

    /// <summary>Row 5: a direct to the missed fix flown to changes nothing.</summary>
    [Fact]
    public void Dct_OnTheMissed_ToTheCurrentMissedFix_ChangesNothing()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        ApproachNavigationPhase missed = MissedNav(aircraft);
        List<Phase> before = [.. aircraft.Phases.Phases];

        Send(engine, aircraft, "DCT HASPS");

        AssertKept(aircraft, cleared);
        Assert.Equal(before, aircraft.Phases?.Phases ?? []);
        Assert.Same(missed, aircraft.Phases?.CurrentPhase);
        Assert.Equal(0, missed.CurrentFixIndex);
        AssertFlyingTo(aircraft, "HASPS");
        AssertHoldAhead(aircraft);
    }

    /// <summary>Row 7: a direct to the missed approach's holding fix is flown to, then the published hold there.</summary>
    [Fact]
    public void Dct_OnTheMissed_ToTheMissedHoldFix_FliesThePublishedHold()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT REJOY");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 1800);

        AssertKept(aircraft, cleared);
        HoldingPatternPhase hold = Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(hold.IsMissedApproachHold);
        Assert.Equal("REJOY", hold.FixName);
    }

    /// <summary>Row 8: in the missed approach's hold, a direct to its fix changes nothing.</summary>
    [Fact]
    public void InTheMissedHold_DctToTheHoldFix_ChangesNothing()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 1800);
        HoldingPatternPhase hold = Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);

        Send(engine, aircraft, "DCT REJOY");

        AssertKept(aircraft, cleared);
        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
        Assert.Equal(PhaseStatus.Active, hold.Status);
    }

    /// <summary>
    /// Row 8, outbound: in the missed hold on the outbound leg, a direct to the holding fix turns direct to it in the hold's
    /// direction and re-enters the published hold, its circuits counted on (AIM 5-3-8.j.3). A snapshot taken right after the
    /// direct restores the same state and entry.
    /// </summary>
    [Fact]
    public void InTheMissedHold_DctToTheHoldFix_Outbound_TurnsDirectAndReentersTheHold()
    {
        (SimulationEngine engine, AircraftState aircraft, HoldingPatternPhase hold) = InTheMissedHoldOutbound();
        int circuits = SnapshotOf(hold).CircuitsCompleted;
        Assert.True(circuits >= 1, "fixture: no circuit flown yet");

        Send(engine, aircraft, "DCT REJOY");

        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
        Assert.Equal(HoldingPatternPhase.HoldState.NavigatingToFix, hold.State);
        Assert.False(hold.IsOutboundForReentry(aircraft));
        Assert.Equal(hold.Direction, aircraft.Targets.PreferredTurnDirection);
        Assert.Equal("REJOY", Assert.Single(aircraft.Targets.NavigationRoute).Name);
        HoldingPatternPhaseDto taken = SnapshotOf(hold);
        HoldingPatternPhaseDto restored = SnapshotOf(Assert.IsType<HoldingPatternPhase>(RoundTrip(aircraft).Phases?.CurrentPhase));
        Assert.Equal(taken.State, restored.State);
        Assert.Equal(taken.ResolvedEntry, restored.ResolvedEntry);

        TickUntil(engine, aircraft, () => hold.State != HoldingPatternPhase.HoldState.NavigatingToFix, 300);
        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
        Assert.Equal(PhaseStatus.Active, hold.Status);
        Assert.Equal(circuits, SnapshotOf(hold).CircuitsCompleted);
    }

    /// <summary>Row 8, outbound: a turn given with the direct wins over the hold's direction (AIM 4-4-10.a).</summary>
    [Fact]
    public void InTheMissedHold_TurnDctToTheHoldFix_Outbound_TurnsTheWayGiven()
    {
        (SimulationEngine engine, AircraftState aircraft, HoldingPatternPhase hold) = InTheMissedHoldOutbound();
        TurnDirection opposite = (hold.Direction == TurnDirection.Left) ? TurnDirection.Right : TurnDirection.Left;

        Send(engine, aircraft, (opposite == TurnDirection.Left) ? "TLDCT REJOY" : "TRDCT REJOY");

        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
        Assert.Equal(HoldingPatternPhase.HoldState.NavigatingToFix, hold.State);
        Assert.Equal(opposite, aircraft.Targets.PreferredTurnDirection);
    }

    /// <summary>Row 8, inbound: established inbound in the missed hold, a direct to its fix changes nothing.</summary>
    [Fact]
    public void InTheMissedHold_DctToTheHoldFix_Inbound_ChangesNothing()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 1800);
        HoldingPatternPhase hold = Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        TickUntil(engine, aircraft, () => hold.State == HoldingPatternPhase.HoldState.Inbound, 900);

        Send(engine, aircraft, "DCT REJOY");

        AssertKept(aircraft, cleared);
        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
        Assert.Equal(HoldingPatternPhase.HoldState.Inbound, hold.State);
    }

    /// <summary>
    /// Row 8, at the fix: turning outbound just past the fix, nearer than two turn radii, a direct to it changes nothing; the
    /// pilot flies on round the hold.
    /// </summary>
    [Fact]
    public void InTheMissedHold_DctToTheHoldFix_TurningOutboundAtTheFix_ChangesNothing()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        HoldingPatternPhase hold = IntoTheMissedHold(engine, aircraft);
        var fix = new LatLon(hold.FixLat, hold.FixLon);
        TickUntil(
            engine,
            aircraft,
            () => (hold.State == HoldingPatternPhase.HoldState.TurnToOutbound) && (GeoMath.DistanceNm(aircraft.Position, fix) < 1.0),
            900
        );

        Send(engine, aircraft, "DCT REJOY");

        AssertKept(aircraft, cleared);
        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
        Assert.Equal(HoldingPatternPhase.HoldState.TurnToOutbound, hold.State);
    }

    /// <summary>
    /// Row 8b, below the published altitude: climbing in the hold at 2,400, a crossing at or above 2,000 at its fix leaves the
    /// climb to the published 3,000, the altitude in force.
    /// </summary>
    [Fact]
    public void InTheMissedHold_CfixAtTheHoldFix_BelowThePublishedAltitude_ClimbsToIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        HoldingPatternPhase hold = IntoTheMissedHold(engine, aircraft);
        aircraft.Altitude = 2400;
        aircraft.VerticalSpeed = 0;

        Send(engine, aircraft, "DCT REJOY, CFIX REJOY A020");

        Assert.Equal(PublishedMissedAltitude, aircraft.Targets.TargetAltitude);
        AssertLevelsAt(engine, aircraft, PublishedMissedAltitude);
        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
    }

    /// <summary>Row 8b under a maintain: a crossing at or above 4,000 at the hold fix keeps the maintain at 5,000.</summary>
    [Fact]
    public void InTheMissedHold_CfixAtTheHoldFix_WithinAMaintain_KeepsTheMaintain()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        HoldingPatternPhase hold = IntoTheMissedHold(engine, aircraft);
        Send(engine, aircraft, "CM 050");

        Send(engine, aircraft, "DCT REJOY, CFIX REJOY A040");

        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);
        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
    }

    /// <summary>
    /// Row 8b under a maintain: a crossing at or below 4,000 at the hold fix replaces the maintain at 5,000 (AIM 4-4-10.e), and
    /// the aircraft descends to 4,000 in the hold.
    /// </summary>
    [Fact]
    public void InTheMissedHold_CfixAtOrBelowAMaintain_ReplacesItAndDescends()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        HoldingPatternPhase hold = IntoTheMissedHold(engine, aircraft);
        Send(engine, aircraft, "CM 050");
        AssertLevelsAt(engine, aircraft, 5000);

        Send(engine, aircraft, "DCT REJOY, CFIX REJOY B040");

        Assert.Null(aircraft.Targets.AssignedAltitude);
        Assert.Equal(4000, aircraft.Targets.TargetAltitude);
        AssertLevelsAt(engine, aircraft, 4000);
        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
    }

    /// <summary>Row 8b with a speed: the crossing's speed at the hold fix is flown as an assigned speed and read back.</summary>
    [Fact]
    public void InTheMissedHold_CfixWithASpeedAtTheHoldFix_FliesTheSpeed()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        HoldingPatternPhase hold = IntoTheMissedHold(engine, aircraft);
        Assert.True(Math.Abs(aircraft.IndicatedAirspeed - 90) > 10, $"fixture: already at {aircraft.IndicatedAirspeed:F0} kt");

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCT REJOY, CFIX REJOY A050 90");

        Assert.Contains("speed 90", result.Message, StringComparison.Ordinal);
        TickUntil(engine, aircraft, () => Math.Abs(aircraft.IndicatedAirspeed - 90) <= 5, 120);
        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
    }

    /// <summary>
    /// Row 8b below the published minimum: in the missed hold, a crossing at or below 2,000 at its fix is under REJOY's
    /// published 3,000 and is unable, as on the missed navigation; nothing changes.
    /// </summary>
    [Fact]
    public void InTheMissedHold_CfixBelowThePublishedMinimumAtTheHoldFix_IsUnable()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        HoldingPatternPhase hold = IntoTheMissedHold(engine, aircraft);
        double? target = aircraft.Targets.TargetAltitude;
        double? assigned = aircraft.Targets.AssignedAltitude;

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCT REJOY, CFIX REJOY B020");

        Assert.Contains("unable, the minimum altitude at REJOY is 3,000", result.Message, StringComparison.Ordinal);
        Assert.Equal(target, aircraft.Targets.TargetAltitude);
        Assert.Equal(assigned, aircraft.Targets.AssignedAltitude);
        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
    }

    /// <summary>
    /// Row 8b with a speed the type cannot fly: the crossing at the hold fix is unable and its altitude is not applied. (Judge
    /// refuses it before the speed is applied; a speed ApplySpeed alone refuses cannot be staged on a C172.)
    /// </summary>
    [Fact]
    public void InTheMissedHold_CfixWithAnUnflyableSpeedAtTheHoldFix_IsUnable_AltitudeUnchanged()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        HoldingPatternPhase hold = IntoTheMissedHold(engine, aircraft);
        double? target = aircraft.Targets.TargetAltitude;

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCT REJOY, CFIX REJOY A050 250");

        Assert.Contains("unable", result.Message, StringComparison.Ordinal);
        Assert.Equal(target, aircraft.Targets.TargetAltitude);
        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
    }

    /// <summary>Pin: in the missed hold, a crossing at a missed fix already flown is unable, the hold kept.</summary>
    [Fact]
    public void InTheMissedHold_CfixAtAFlownMissedFix_IsUnable()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        HoldingPatternPhase hold = IntoTheMissedHold(engine, aircraft);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCT REJOY, CFIX HASPS A040");

        AssertKept(aircraft, cleared);
        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
        Assert.Contains("unable, we're already past", result.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Row 8b: in the missed hold, a direct to its fix with a crossing there keeps the hold and honours the crossing (AIM
    /// 4-4-10.a): the aircraft climbs to 5,000 and holds it in the hold.
    /// </summary>
    [Fact]
    public void InTheMissedHold_CfixAtTheHoldFix_KeepsTheHoldAndTheCrossing()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 1800);
        HoldingPatternPhase hold = Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);

        Send(engine, aircraft, "DCT REJOY, CFIX REJOY A050");

        AssertKept(aircraft, cleared);
        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
        AssertLevelsAt(engine, aircraft, 5000);
        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
        Assert.Equal(PhaseStatus.Active, hold.Status);
    }

    /// <summary>
    /// Row 8b from above: at 6,000 in the missed hold, an at-or-above crossing at its fix keeps the present altitude, and an
    /// at-or-below one descends to 5,000 and holds it, the hold kept either way.
    /// </summary>
    [Theory]
    [InlineData("A050", 6000)]
    [InlineData("B050", 5000)]
    public void InTheMissedHold_CfixAtTheHoldFix_FromAbove_HoldsWithinTheCrossing(string crossing, int expected)
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 1800);
        HoldingPatternPhase hold = Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        aircraft.Altitude = 6000;
        aircraft.VerticalSpeed = 0;

        Send(engine, aircraft, $"DCT REJOY, CFIX REJOY {crossing}");

        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
        Assert.Equal(expected, aircraft.Targets.TargetAltitude);
        AssertLevelsAt(engine, aircraft, expected);
        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
        Assert.Equal(PhaseStatus.Active, hold.Status);
    }

    /// <summary>
    /// Decision 6: on the approach before the missed approach point, a direct to the missed-approach holding fix cancels the
    /// approach, and the aircraft flies to the fix and holds as charted there (AIM 5-3-8.b): an indefinite hold, not the
    /// missed approach's.
    /// </summary>
    [Fact]
    public void PreMapDct_ToTheMissedHoldFix_CancelsAndHoldsAsCharted()
    {
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFaf();
        MissedApproachHold charted = Assert.IsType<MissedApproachHold>(aircraft.Phases?.ActiveApproach?.MapHold);

        Send(engine, aircraft, "DCT REJOY");

        Assert.Contains(aircraft.PendingWarnings, w => w.Contains("cancelled by DCT REJOY", StringComparison.Ordinal));
        Assert.Null(aircraft.Phases?.ActiveApproach);
        AssertHoldsAsCharted(aircraft, charted);
        Assert.Equal("REJOY", Assert.Single(aircraft.Targets.NavigationRoute).Name);
    }

    /// <summary>Decision 6, below the published missed altitude with none held: the aircraft climbs to the published 3,000.</summary>
    [Fact]
    public void PreMapDct_ToTheMissedHoldFix_BelowThePublishedAltitude_ClimbsToIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFaf();
        TickUntil(engine, aircraft, () => aircraft.Altitude < PublishedMissedAltitude - 500, 900);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft));

        Send(engine, aircraft, "DCT REJOY");

        Assert.Equal(PublishedMissedAltitude, aircraft.Targets.TargetAltitude);
        AssertLevelsAt(engine, aircraft, PublishedMissedAltitude);
        Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
    }

    /// <summary>Decision 6, above the published missed altitude with none held: the aircraft holds its present 4,000.</summary>
    [Fact]
    public void PreMapDct_ToTheMissedHoldFix_AboveThePublishedAltitude_HoldsPresentAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFaf();
        aircraft.Altitude = 4000;
        aircraft.VerticalSpeed = 0;
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft));

        Send(engine, aircraft, "DCT REJOY");

        Assert.Equal(4000, aircraft.Targets.TargetAltitude);
        AssertLevelsAt(engine, aircraft, 4000);
        Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
    }

    /// <summary>Decision 6, with an altitude held until established: that altitude is kept (AIM 4-4-10.a).</summary>
    [Fact]
    public void PreMapDct_ToTheMissedHoldFix_WithAnAltitudeHeld_KeepsIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFaf();
        TickUntil(engine, aircraft, () => aircraft.Altitude < PublishedMissedAltitude - 500, 900);
        aircraft.Phases!.ActiveApproach!.AltitudeHeldUntilEstablished = true;
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft));
        double held = Assert.IsType<double>(aircraft.Targets.AssignedAltitude);

        Send(engine, aircraft, "DCT REJOY");

        Assert.Equal(held, aircraft.Targets.TargetAltitude);
        Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
    }

    /// <summary>Decision 6, queued: a direct to the missed holding fix fired before the MAP installs the charted hold too.</summary>
    [Fact]
    public void QueuedPreMapDct_ToTheMissedHoldFix_CancelsAndHoldsAsCharted()
    {
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFaf();
        MissedApproachHold charted = Assert.IsType<MissedApproachHold>(aircraft.Phases?.ActiveApproach?.MapHold);

        Send(engine, aircraft, "WAIT 3 DCT REJOY");
        TickUntil(engine, aircraft, () => aircraft.Phases?.ActiveApproach is null, 30);

        AssertHoldsAsCharted(aircraft, charted);
    }

    /// <summary>Decision 6: a climb in the direct's block cancels the approach as before, with no hold; the climb is flown.</summary>
    [Fact]
    public void PreMapDct_WithAClimbInTheSameBlock_CancelsWithNoHoldAndFliesTheClimb()
    {
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFaf();

        Send(engine, aircraft, "DCT REJOY, CM 040");

        Assert.Null(aircraft.Phases?.ActiveApproach);
        Assert.IsNotType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        AssertLevelsAt(engine, aircraft, 4000);
        Assert.IsNotType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
    }

    /// <summary>Decision 6: a crossing in the direct's block cancels the approach as before, with no hold; it is a plain CFIX.</summary>
    [Fact]
    public void PreMapDct_WithACrossingInTheSameBlock_CancelsWithNoHoldAndCrossesAsAPlainCfix()
    {
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFaf();

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCT REJOY, CFIX REJOY A040");

        Assert.True(result.Success, result.Message);
        Assert.Null(aircraft.Phases?.ActiveApproach);
        Assert.IsNotType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Contains("at or above 4,000", result.Message, StringComparison.Ordinal);
    }

    /// <summary>Decision 6 pin: before the MAP, a direct to a missed fix that is not the holding fix installs no hold.</summary>
    [Fact]
    public void PreMapDct_ToAMissedFixNotTheHold_CancelsWithNoHold()
    {
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFaf();

        Send(engine, aircraft, "DCT HASPS");

        Assert.IsNotType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Null(aircraft.Phases?.ActiveApproach);
    }

    /// <summary>Row 12: a queued direct to a missed fix ahead is kept as a live one is.</summary>
    [Fact]
    public void QueuedDct_OnTheMissed_ToAMissedFixAhead_IsKeptAsALiveOneIs()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "WAIT 3 DCT REJOY");
        TickUntil(engine, aircraft, () => FlyingTo(aircraft, "REJOY"), 30);

        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, "REJOY");
        AssertHoldAhead(aircraft);
    }

    /// <summary>Row 12: a queued direct to a fix off the missed approach cancels it, as a live one does.</summary>
    [Fact]
    public void QueuedDct_OnTheMissed_OffTheMissed_CancelsAsALiveOneDoes()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();

        Send(engine, aircraft, "WAIT 3 DCT FEVTA");
        TickUntil(engine, aircraft, () => aircraft.Phases?.ActiveApproach is null, 30);

        AssertGone(aircraft);
        Assert.Equal("FEVTA", aircraft.Targets.NavigationRoute[0].Name);
    }

    /// <summary>Row 13: a direct with a crossing at a missed fix honours the crossing and keeps the missed approach.</summary>
    [Fact]
    public void DctWithACrossing_ToAMissedFix_HonoursTheCrossingAndKeepsTheMissed()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT REJOY, CFIX REJOY A040");
        engine.TickOneSecond();

        AssertKept(aircraft, cleared);
        ApproachNavigationPhase missed = MissedNav(aircraft);
        AssertFlyingTo(aircraft, "REJOY");
        CifpAltitudeRestriction crossing = Assert.IsType<CifpAltitudeRestriction>(missed.Fixes[missed.CurrentFixIndex].Altitude);
        Assert.Equal(CifpAltitudeRestrictionSource.Atc, crossing.Source);
        Assert.Equal(CifpAltitudeRestrictionType.AtOrAbove, crossing.Type);
        Assert.Equal(4000, crossing.Altitude1Ft);
        Assert.Equal(4000, aircraft.Targets.TargetAltitude);
        AssertHoldAhead(aircraft);
    }

    /// <summary>Row 13: a maintain in the direct's block is the altitude, above the crossing's floor.</summary>
    [Fact]
    public void DctWithACrossingAndAMaintain_ToAMissedFix_TheMaintainIsTheTarget()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT REJOY, CFIX REJOY A040, CM 050");
        engine.TickOneSecond();

        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, "REJOY");
        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
        AssertHoldAhead(aircraft);
    }

    /// <summary>Row 14: a snapshot taken on the missed approach after a kept direct restores to the same state.</summary>
    [Fact]
    public void KeptDctOnTheMissed_SnapshotRoundTrip_RestoresTheSameState()
    {
        (SimulationEngine engine, AircraftState aircraft) = GoingAround();
        Send(engine, aircraft, "DCT REJOY");
        for (int t = 0; t < 5; t++)
        {
            engine.TickOneSecond();
        }

        string captured = Serialize(aircraft);
        AircraftState restored = RoundTrip(aircraft);

        Assert.Equal(captured, Serialize(restored));
        AssertFlyingTo(restored, "REJOY");
        AssertHoldAhead(restored);
    }

    /// <summary>
    /// An altitude assigned before the approach clearance is not the missed approach's altitude: after the go-around, a kept
    /// direct climbs to the published 3,000, not the 4,000 assigned before CAPP (AIM 5-5-5.a.4).
    /// </summary>
    [Fact]
    public void AssignedBeforeTheApproach_AfterTheGoAround_AKeptDctClimbsToThePublishedMissedAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = GoingAround();
        Assert.Null(aircraft.Targets.AssignedAltitude);

        Send(engine, aircraft, "DCT REJOY");
        engine.TickOneSecond();

        Assert.True(aircraft.Altitude < PublishedMissedAltitude - 500, $"fixture: already at {aircraft.Altitude:F0}");
        Assert.Equal(PublishedMissedAltitude, aircraft.Targets.TargetAltitude);
    }

    /// <summary>A maintain given after the go-around wins over the published missed altitude after a kept direct (AIM 4-4-10.g).</summary>
    [Fact]
    public void MaintainAfterTheGoAround_WinsAfterAKeptDct()
    {
        (SimulationEngine engine, AircraftState aircraft) = GoingAround();
        Send(engine, aircraft, "CM 050");

        Send(engine, aircraft, "DCT REJOY");
        engine.TickOneSecond();

        AssertFlyingTo(aircraft, "REJOY");
        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
    }

    /// <summary>
    /// Row 10: a direct to a fix off the missed approach cancels it, and the aircraft keeps climbing to the published missed
    /// altitude (AIM 4-4-10.g, 5-4-21.g).
    /// </summary>
    [Fact]
    public void DctOffTheMissed_CancelsAndKeepsClimbingToThePublishedMissedAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = GoingAround();

        Send(engine, aircraft, "DCT FEVTA");
        engine.TickOneSecond();

        AssertGone(aircraft);
        Assert.Equal(PublishedMissedAltitude, aircraft.Targets.TargetAltitude);
        AssertLevelsAt(engine, aircraft, PublishedMissedAltitude);
    }

    /// <summary>
    /// A direct off the missed approach in the go-around climb names what it cancelled as the missed approach, not the phase's
    /// internal name (7110.65 4-8-9.a).
    /// </summary>
    [Fact]
    public void DctOffTheMissedWhileGoingAround_WarnsMissedApproachCancelled()
    {
        (SimulationEngine engine, AircraftState aircraft) = GoingAround();

        Send(engine, aircraft, "DCT FEVTA");

        Assert.Contains($"{aircraft.Callsign} missed approach cancelled by DCT FEVTA", aircraft.PendingWarnings);
    }

    /// <summary>
    /// Going around from 4,000 ft inside the final approach fix (a go-around is refused outside it), above the published 3,000
    /// with nothing assigned after the go-around, the aircraft never descends: the go-around climb-out, then the missed
    /// approach, hold its altitude.
    /// </summary>
    [Fact]
    public void GoAroundAboveThePublishedMissedAltitude_NeverDescends()
    {
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFaf();
        aircraft.Altitude = PublishedMissedAltitude + 1000;
        aircraft.VerticalSpeed = 0;

        Send(engine, aircraft, "GA");
        Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);
        Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.Phases[aircraft.Phases.CurrentIndex + 1]);
        Assert.Null(aircraft.Targets.AssignedAltitude);
        double start = aircraft.Altitude;
        Assert.True(start >= PublishedMissedAltitude + 900, $"fixture: at {start:F0}, not above the published altitude");
        double lowest = start;

        for (int t = 0; t < 120; t++)
        {
            engine.TickOneSecond();
            lowest = Math.Min(lowest, aircraft.Altitude);
        }

        Assert.True(lowest >= start - 50, $"descended to {lowest:F0} from {start:F0}");
    }

    /// <summary>A go-around climbing through the published 3,000 levels there, not at the next 100 ft above it.</summary>
    [Fact]
    public void GoAroundClimbingThroughThePublishedAltitude_LevelsAtIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = GoingAround();

        AssertLevelsAt(engine, aircraft, PublishedMissedAltitude);
    }

    /// <summary>
    /// The hold above the published missed altitude is the present altitude to the nearest 100 ft, never below the published
    /// 3,000; below it, none.
    /// </summary>
    [Theory]
    [InlineData(4030, 4000)]
    [InlineData(4060, 4100)]
    [InlineData(3005, 3000)]
    [InlineData(2950, null)]
    public void HoldAbovePublishedFt_RoundsToTheNearest100_NeverBelowThePublished(double altitude, int? expected)
    {
        AircraftState aircraft = InboundAircraft("KCCR", "R19R", ["FEVTA", "MUPNE"], 0, 4000);
        aircraft.FlightPlan.FlightRules = "IFR";
        SimulationEngine engine = NewEngine("CCR");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP R19R");
        IReadOnlyList<ApproachFix> missed = Assert.IsType<ApproachClearance>(aircraft.Phases?.ActiveApproach).MissedApproachFixes;
        Assert.Equal(PublishedMissedAltitude, ApproachNavigationPhase.PublishedMissedApproachAltitudeFt(missed));
        aircraft.Altitude = altitude;

        Assert.Equal(expected, ApproachNavigationPhase.HoldAbovePublishedFt(aircraft, missed));
    }

    /// <summary>
    /// On the missed approach 1,000 ft above the published missed altitude with nothing assigned, the aircraft never descends,
    /// on the missed approach's fixes or in its hold.
    /// </summary>
    [Fact]
    public void MissedHoldAboveThePublishedAltitude_NeverDescends()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        aircraft.Altitude = PublishedMissedAltitude + 1000;
        aircraft.VerticalSpeed = 0;
        Assert.Null(aircraft.Targets.AssignedAltitude);
        double start = aircraft.Altitude;
        double lowest = start;

        TickUntil(
            engine,
            aircraft,
            () =>
            {
                lowest = Math.Min(lowest, aircraft.Altitude);
                return aircraft.Phases?.CurrentPhase is HoldingPatternPhase { IsMissedApproachHold: true };
            },
            1800
        );
        for (int s = 0; s < 120; s++)
        {
            engine.TickOneSecond();
            lowest = Math.Min(lowest, aircraft.Altitude);
        }

        Assert.True(lowest >= start - 50, $"descended to {lowest:F0} from {start:F0}");
    }

    /// <summary>Row 10: with a maintain given after the go-around, that altitude wins after the cancel.</summary>
    [Fact]
    public void DctOffTheMissed_AfterAMaintain_KeepsClimbingToTheMaintain()
    {
        (SimulationEngine engine, AircraftState aircraft) = GoingAround();
        Send(engine, aircraft, "CM 050");

        Send(engine, aircraft, "DCT FEVTA");
        engine.TickOneSecond();

        AssertGone(aircraft);
        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
        AssertLevelsAt(engine, aircraft, 5000);
    }

    /// <summary>
    /// The published missed-approach altitude is the procedure's highest published floor, not its first: KSEA ILS RWY 34R
    /// climbs over COYLA at 3,000 to MGNUM at 5,000, and a kept direct to MGNUM from the go-around climb climbs to 5,000.
    /// </summary>
    [Fact]
    public void KseaI34R_KeptDct_ClimbsToTheHighestPublishedMissedFloor()
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("KSEA", "I34R"));
        List<ApproachFix> missedFixes = ApproachCommandHandler.BuildMissedApproachFixes(
            procedure,
            Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KSEA", "34R"))
        );
        Assert.Equal(3000, missedFixes.First(f => f.Name == "COYLA").Altitude?.Altitude1Ft);
        Assert.Equal(5000, missedFixes.First(f => f.Name == "MGNUM").Altitude?.Altitude1Ft);
        List<string> route = [.. procedure.CommonLegs.Select(l => l.FixIdentifier).Where(n => n.Length > 0).Take(3)];
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFaf("KSEA", "I34R", route);
        TickUntil(engine, aircraft, () => aircraft.Altitude < 1300, 900);
        GoingAround(engine, aircraft, 1500);

        Send(engine, aircraft, "DCTF MGNUM");
        engine.TickOneSecond();

        AssertFlyingTo(aircraft, "MGNUM");
        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
    }

    /// <summary>
    /// In the go-around climb, a crossing at or below 2,500 at HASPS (no published floor) climbs to 2,500, not holding the
    /// present altitude, then on past HASPS to the published 3,000.
    /// </summary>
    [Fact]
    public void DctWithACrossingAtOrBelow_InTheGoAroundClimb_ClimbsWithinItThenToThePublishedAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = GoingAround();

        Send(engine, aircraft, "DCT HASPS, CFIX HASPS B025");
        engine.TickOneSecond();

        AssertFlyingTo(aircraft, "HASPS");
        Assert.Equal(2500, aircraft.Targets.TargetAltitude);
        TickUntil(engine, aircraft, () => FlyingTo(aircraft, "REJOY"), 900);
        engine.TickOneSecond();
        Assert.Equal(PublishedMissedAltitude, aircraft.Targets.TargetAltitude);
    }

    /// <summary>In the go-around climb, a crossing at or above 2,000 at HASPS climbs on to the published 3,000.</summary>
    [Fact]
    public void DctWithACrossingAtOrAbove_InTheGoAroundClimb_ClimbsToThePublishedAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = GoingAround();

        Send(engine, aircraft, "DCT HASPS, CFIX HASPS A020");
        engine.TickOneSecond();

        AssertFlyingTo(aircraft, "HASPS");
        Assert.Equal(PublishedMissedAltitude, aircraft.Targets.TargetAltitude);
    }

    /// <summary>
    /// A crossing whose floor is above an altitude assigned after the go-around replaces it (AIM 4-4-10.e): the aircraft holds
    /// the crossing's 4,000 in the hold, not the 2,500 assigned before it.
    /// </summary>
    [Fact]
    public void CrossingAboveAMaintainGivenOnTheMissed_ReplacesIt_AndIsHeldInTheHold()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        Send(engine, aircraft, "CM 025");

        Send(engine, aircraft, "DCT REJOY, CFIX REJOY A040");

        Assert.Null(aircraft.Targets.AssignedAltitude);
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 1800);
        for (int t = 0; t < 120; t++)
        {
            engine.TickOneSecond();
        }

        Assert.True(Math.Abs(aircraft.Altitude - 4000) <= 50, $"in the hold at {aircraft.Altitude:F0}, not the crossed 4,000");
    }

    /// <summary>
    /// An altitude given with the go-around is the controller's for the missed approach and survives the go-around's clear.
    /// Typed after the GA in its block, it stands on the missed approach. (Typed before it, inside the final approach fix the
    /// maintain cancels the approach, so there is no go-around to fly: unchanged by this item.)
    /// </summary>
    [Fact]
    public void MaintainGivenWithTheGoAround_SurvivesTheGoAround()
    {
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFaf();

        Send(engine, aircraft, "GA, CM 050");

        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);
        engine.TickOneSecond();
        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);
        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
    }

    /// <summary>A queued direct off the missed approach that fires in the go-around climb cancels it, as a live one does.</summary>
    [Fact]
    public void QueuedDct_InTheGoAroundClimb_OffTheMissed_CancelsAsALiveOneDoes()
    {
        (SimulationEngine engine, AircraftState aircraft) = GoingAround();

        Send(engine, aircraft, "WAIT 2 DCT FEVTA");
        TickUntil(engine, aircraft, () => aircraft.Phases?.ActiveApproach is null, 30);

        AssertGone(aircraft);
        Assert.Equal("FEVTA", aircraft.Targets.NavigationRoute[0].Name);
    }

    /// <summary>R1: a maintain given on the missed approach survives a later crossing at the fix flown to whose floor is below it.</summary>
    [Fact]
    public void MaintainOnTheMissed_ThenACrossingAtTheFixFlownTo_KeepsTheMaintain()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        Send(engine, aircraft, "CM 050");

        Send(engine, aircraft, "DCT REJOY, CFIX REJOY A040");
        engine.TickOneSecond();

        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);
        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
    }

    /// <summary>R1: the same with the maintain first in the direct's own block.</summary>
    [Fact]
    public void MaintainFirstInTheBlock_ThenACrossingAtTheFixFlownTo_KeepsTheMaintain()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();

        Send(engine, aircraft, "CM 050, DCT REJOY, CFIX REJOY A040");
        engine.TickOneSecond();

        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);
        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
    }

    /// <summary>R1: an at-or-below crossing at HASPS caps the climb there, then the maintain given after the go-around governs.</summary>
    [Fact]
    public void MaintainAfterTheGoAround_ThenACrossingAtOrBelow_ClimbsToTheMaintainPastTheFix()
    {
        (SimulationEngine engine, AircraftState aircraft) = GoingAround();
        Send(engine, aircraft, "CM 050");

        Send(engine, aircraft, "DCT HASPS, CFIX HASPS B025");
        engine.TickOneSecond();

        Assert.Equal(2500, aircraft.Targets.TargetAltitude);
        TickUntil(engine, aircraft, () => FlyingTo(aircraft, "REJOY"), 900);
        engine.TickOneSecond();
        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
    }

    /// <summary>K2: with an altitude assigned, an at-or-above crossing below it is flown from the assigned altitude.</summary>
    [Fact]
    public void DctWithACrossingAtOrAbove_UnderAMaintain_ClimbsToTheMaintain()
    {
        (SimulationEngine engine, AircraftState aircraft) = GoingAround();
        Send(engine, aircraft, "CM 050");

        Send(engine, aircraft, "DCT HASPS, CFIX HASPS A020");
        engine.TickOneSecond();

        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
    }

    /// <summary>
    /// K2: above the published missed altitude with nothing assigned, a crossing window is flown from the present altitude:
    /// level at 4,500 under an at-or-below 5,000, not down to the published 3,000.
    /// </summary>
    [Fact]
    public void DctWithACrossingAtOrBelow_AboveThePublishedAltitude_HoldsThePresentAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        Send(engine, aircraft, "DCT REJOY, CFIX REJOY A045");
        Assert.Null(aircraft.Targets.AssignedAltitude);
        TickUntil(engine, aircraft, () => aircraft.Altitude >= 4480, 900);
        Assert.True(FlyingTo(aircraft, "REJOY"), "fixture: past REJOY before reaching 4,500");

        Send(engine, aircraft, "DCT REJOY, CFIX REJOY B050");
        engine.TickOneSecond();

        Assert.Null(aircraft.Targets.AssignedAltitude);
        for (int t = 0; t < 60; t++)
        {
            engine.TickOneSecond();
        }

        Assert.True(aircraft.Altitude >= 4450, $"at {aircraft.Altitude:F0}: descended below the present altitude");
    }

    /// <summary>K3: a crossing at a later missed fix whose floor is above an assigned altitude clears it (AIM 4-4-10.e).</summary>
    [Fact]
    public void CrossingAtALaterMissedFix_AboveAMaintain_ClearsIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        Send(engine, aircraft, "CM 025");

        Send(engine, aircraft, "DCT HASPS, CFIX REJOY A040");

        Assert.Null(aircraft.Targets.AssignedAltitude);
    }

    /// <summary>R3: a controller's floor at a later missed fix is climbed to from the direct, not only from that fix.</summary>
    [Fact]
    public void CrossingFloorAtALaterMissedFix_IsClimbedToFromTheDirect()
    {
        (SimulationEngine engine, AircraftState aircraft) = GoingAround();

        Send(engine, aircraft, "DCT HASPS, CFIX REJOY A040");
        engine.TickOneSecond();

        AssertFlyingTo(aircraft, "HASPS");
        Assert.Equal(4000, aircraft.Targets.TargetAltitude);
    }

    /// <summary>R5: a crossing at the missed fix the direct skipped is unable as dropped from the route.</summary>
    [Fact]
    public void CrossingAtTheSkippedMissedFix_IsUnableAsDropped()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCT REJOY, CFIX HASPS A030");

        Assert.Contains("HASPS is no longer on our route", result.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// R4: a go-around clears an altitude held until established along with the assigned altitude, so a maintain given on the
    /// missed approach is not held and a crossing above it still clears it. Staged with the hold left set at the go-around.
    /// </summary>
    [Fact]
    public void GoAround_ReleasesAHoldUntilEstablished()
    {
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFaf();
        aircraft.Phases!.ActiveApproach!.AltitudeHeldUntilEstablished = true;
        Send(engine, aircraft, "GA");
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft));
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 900);
        Send(engine, aircraft, "CM 025");

        Send(engine, aircraft, "DCT HASPS, CFIX REJOY A040");

        Assert.Null(aircraft.Targets.AssignedAltitude);
    }

    /// <summary>
    /// R2: a direct off the missed approach in the go-around climb cancels it, and the aircraft climbs on to the procedure's
    /// published missed-approach altitude (KSEA I34R: 5,000 at MGNUM), not the go-around's first floor.
    /// </summary>
    [Fact]
    public void KseaI34R_DctOffTheMissed_InTheGoAroundClimb_ClimbsToTheHighestPublishedMissedFloor()
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("KSEA", "I34R"));
        List<string> route = [.. procedure.CommonLegs.Select(l => l.FixIdentifier).Where(n => n.Length > 0).Take(3)];
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFaf("KSEA", "I34R", route);
        TickUntil(engine, aircraft, () => aircraft.Altitude < 1300, 900);
        GoingAround(engine, aircraft, 1500);

        Send(engine, aircraft, $"DCTF {route[0]}");

        AssertGone(aircraft);
        AssertLevelsAt(engine, aircraft, 5000);
    }

    /// <summary>
    /// F1: a maintain in a later transmission cancels an earlier crossing floor on a later missed fix (AIM 4-4-10.g): REJOY gets
    /// its published restriction back, and the climb is to the maintain, not through it to the crossing.
    /// </summary>
    [Fact]
    public void MaintainInALaterTransmission_CancelsAnEarlierCrossingAtALaterMissedFix()
    {
        (SimulationEngine engine, AircraftState aircraft) = GoingAround();
        Send(engine, aircraft, "DCT HASPS, CFIX REJOY A050");

        Send(engine, aircraft, "CM 040");
        engine.TickOneSecond();

        AssertPublishedAtRejoy(aircraft);
        Assert.Equal(4000, aircraft.Targets.TargetAltitude);
    }

    /// <summary>F1: the same for a crossing at the fix flown to.</summary>
    [Fact]
    public void MaintainInALaterTransmission_CancelsAnEarlierCrossingAtTheFixFlownTo()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        Send(engine, aircraft, "DCT REJOY, CFIX REJOY A050");

        Send(engine, aircraft, "CM 040");
        engine.TickOneSecond();

        AssertPublishedAtRejoy(aircraft);
        Assert.Equal(4000, aircraft.Targets.TargetAltitude);
    }

    /// <summary>
    /// F2: under a maintain below a crossing floor at a later missed fix given in the same transmission (AIM 4-4-10.e), the
    /// aircraft levels at the floor while flying to HASPS, steady, then descends to the maintain once past REJOY.
    /// </summary>
    [Fact]
    public void MaintainBelowACrossingFloorAhead_LevelsSteadyAtTheFloor_ThenDescendsPastIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        // The missed approach turns at the CA leg's 500 ft once past the MAP (YAAT-3081), so it starts well short of HASPS
        // and below the published 3,000: the aircraft is put at 3,000, where the old straight climb began it, as the
        // never-descends pins stage theirs.
        aircraft.Altitude = PublishedMissedAltitude;
        aircraft.VerticalSpeed = 0;

        Send(engine, aircraft, "DCT HASPS, CFIX REJOY A040, CM 030");
        TickUntil(engine, aircraft, () => aircraft.Altitude >= 3995, 900);
        Assert.True(FlyingTo(aircraft, "HASPS"), "fixture: past HASPS before reaching 4,000");
        for (int t = 0; t < 10; t++)
        {
            engine.TickOneSecond();
            Assert.True(FlyingTo(aircraft, "HASPS"), "fixture: past HASPS during the level-off");
            Assert.True(
                (aircraft.Targets.TargetAltitude is null) || (aircraft.Targets.TargetAltitude == 4000),
                $"t={t}: target {aircraft.Targets.TargetAltitude}, not the floor 4,000"
            );
            Assert.True(Math.Abs(aircraft.VerticalSpeed) < 1, $"t={t}: vertical speed {aircraft.VerticalSpeed:F0} at the level-off");
        }

        TickUntil(engine, aircraft, () => Math.Abs(aircraft.Altitude - 3000) <= 20, 2400);
        Assert.False(FlyingTo(aircraft, "HASPS"), "descended to 3,000 before HASPS");
    }

    /// <summary>REJOY's restriction on the missed navigation is its published at-or-above 3,000 again.</summary>
    /// <summary>
    /// A missed approach naming one fix twice with different published altitudes: a cancelled crossing on the second
    /// occurrence gets back the second's published altitude, the missed fixes flown lining up with the clearance's.
    /// </summary>
    [Fact]
    public void PublishedMissedAltitude_SameFixTwice_CrossingOnTheSecond_RestoresTheSecondsAltitude()
    {
        List<ApproachFix> published = SameFixTwice();

        CifpAltitudeRestriction? restored = NavigationCommandHandler.PublishedMissedAltitude([.. published], published, 1);

        Assert.Equal(new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 5000), restored);
    }

    /// <summary>
    /// YAAT-3498 review: missed fixes flown that are the tail of the clearance's (a re-fly, the rest after a lead-in) are
    /// matched by published index: the second REJOY's 5,000, not the first's.
    /// </summary>
    [Fact]
    public void PublishedMissedAltitude_OnATail_RestoresByPublishedIndex()
    {
        List<ApproachFix> published = SameFixTwice();

        CifpAltitudeRestriction? restored = NavigationCommandHandler.PublishedMissedAltitude([published[1]], published, 0);

        Assert.Equal(new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 5000), restored);
    }

    /// <summary>YAAT-3498 review: on a missed lead-in, not a tail of the clearance's fixes, the published altitude is found by name.</summary>
    [Fact]
    public void PublishedMissedAltitude_OnALeadIn_FindsTheFirstFixOfThatName()
    {
        List<ApproachFix> published = SameFixTwice();

        CifpAltitudeRestriction? restored = NavigationCommandHandler.PublishedMissedAltitude(
            [new ApproachFix("MUPNE", 38.1, -122.1), published[1]],
            published,
            1
        );

        Assert.Equal(new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 3000), restored);
    }

    /// <summary>
    /// YAAT-3498 row 6: flying the missed approach on to REJOY, a direct to HASPS, already flown, keeps the approach clearance
    /// and re-flies the missed approach from HASPS: a new missed navigation from HASPS, then REJOY and the published hold.
    /// </summary>
    [Fact]
    public void Dct_OnTheMissed_ToAFlownMissedFix_RefliesTheMissedFromIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        TickUntil(engine, aircraft, () => FlyingTo(aircraft, "REJOY"), 600);
        ApproachNavigationPhase flown = MissedNav(aircraft);

        Send(engine, aircraft, "DCT HASPS");

        AssertKept(aircraft, cleared);
        ApproachNavigationPhase refly = MissedNav(aircraft);
        Assert.NotSame(flown, refly);
        Assert.NotEqual(PhaseStatus.Active, flown.Status);
        Assert.Equal("HASPS", refly.Fixes[0].Name);
        Assert.Equal("REJOY", refly.Fixes[^1].Name);
        Assert.Equal(0, refly.CurrentFixIndex);
        AssertFlyingTo(aircraft, "HASPS");
        AssertHoldAhead(aircraft);

        TickUntil(engine, aircraft, () => FlyingTo(aircraft, "REJOY"), 900);
        Assert.Same(refly, aircraft.Phases?.CurrentPhase);
    }

    /// <summary>YAAT-3498 row 6: a turn given with the re-flying direct is the turn flown (AIM 4-4-10.a).</summary>
    [Theory]
    [InlineData("TLDCT HASPS", TurnDirection.Left)]
    [InlineData("TRDCT HASPS", TurnDirection.Right)]
    public void TurnDct_OnTheMissed_ToAFlownMissedFix_RefliesTurningTheWayGiven(string command, TurnDirection expected)
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        TickUntil(engine, aircraft, () => FlyingTo(aircraft, "REJOY"), 600);

        Send(engine, aircraft, command);

        AssertKept(aircraft, cleared);
        Assert.Equal("HASPS", MissedNav(aircraft).Fixes[0].Name);
        AssertFlyingTo(aircraft, "HASPS");
        Assert.Equal(expected, aircraft.Targets.PreferredTurnDirection);
        Assert.Null(aircraft.Targets.AssignedMagneticHeading);
    }

    /// <summary>
    /// YAAT-3498 row 6 on a stepped missed approach (KSEA I34R: COYLA at or above 3,000, MGNUM at or above 5,000): re-flown
    /// from COYLA while above 3,000, the aircraft never descends (YAAT-3487: at or above the published altitude it holds,
    /// below it climbs).
    /// </summary>
    [Fact]
    public void KseaI34R_RefliedFromCoylaAboveItsAltitude_NeverDescends()
    {
        (SimulationEngine engine, AircraftState aircraft) = KseaOnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        TickUntil(engine, aircraft, () => FlyingTo(aircraft, "MGNUM") && (aircraft.Altitude > 3200), 900);
        double atTheDirect = aircraft.Altitude;

        Send(engine, aircraft, "DCTF COYLA");

        AssertKept(aircraft, cleared);
        Assert.Equal("COYLA", MissedNav(aircraft).Fixes[0].Name);
        AssertFlyingTo(aircraft, "COYLA");
        double lowest = aircraft.Altitude;
        for (int t = 0; t < 300; t++)
        {
            engine.TickOneSecond();
            lowest = Math.Min(lowest, aircraft.Altitude);
        }

        Assert.True(lowest >= atTheDirect - 50, $"descended to {lowest:F0} from {atTheDirect:F0}");
    }

    /// <summary>
    /// YAAT-3498 row 6: a crossing given earlier at MGNUM, not yet passed, is still in force after the missed approach is
    /// re-flown from COYLA; COYLA, passed, is re-flown with its published restriction only.
    /// </summary>
    [Fact]
    public void KseaI34R_RefliedFromCoyla_KeepsAnEarlierCrossingAtMgnumNotYetPassed()
    {
        (SimulationEngine engine, AircraftState aircraft) = KseaGoingAround();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Send(engine, aircraft, "DCTF COYLA, CFIX MGNUM A060");
        TickUntil(engine, aircraft, () => FlyingTo(aircraft, "MGNUM"), 900);

        Send(engine, aircraft, "DCTF COYLA");

        AssertKept(aircraft, cleared);
        ApproachNavigationPhase refly = MissedNav(aircraft);
        Assert.Equal("COYLA", refly.Fixes[0].Name);
        CifpAltitudeRestriction coyla = Assert.IsType<CifpAltitudeRestriction>(refly.Fixes[0].Altitude);
        Assert.NotEqual(CifpAltitudeRestrictionSource.Atc, coyla.Source);
        Assert.Equal(3000, coyla.Altitude1Ft);
        Assert.Contains(refly.Fixes, f => (f.Name == "MGNUM") && (f.Altitude is { Source: CifpAltitudeRestrictionSource.Atc, Altitude1Ft: 6000 }));
    }

    /// <summary>YAAT-3498 row 6: a snapshot taken right after a re-flying direct restores the same phase list.</summary>
    [Fact]
    public void RefliedMissed_SnapshotRoundTrip_RestoresTheSamePhaseList()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        TickUntil(engine, aircraft, () => FlyingTo(aircraft, "REJOY"), 600);
        Send(engine, aircraft, "DCT HASPS");
        Assert.Equal("HASPS", MissedNav(aircraft).Fixes[0].Name);

        AircraftState restored = RoundTrip(aircraft);

        Assert.Equal(PhaseListOf(aircraft), PhaseListOf(restored));
        Assert.Equal(aircraft.Phases!.CurrentIndex, restored.Phases?.CurrentIndex);
        Assert.Equal(Serialize(aircraft), Serialize(restored));
        AssertFlyingTo(restored, "HASPS");
        AssertHoldAhead(restored);
    }

    /// <summary>
    /// YAAT-3498 row 9: in the published hold at REJOY, a direct to HASPS, flown before it, re-flies the missed approach from
    /// HASPS: the hold ends, and a new hold at REJOY follows the re-flown navigation.
    /// </summary>
    [Fact]
    public void InTheMissedHold_DctToAnEarlierMissedFix_RefliesTheMissed()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        HoldingPatternPhase hold = IntoTheMissedHold(engine, aircraft);

        Send(engine, aircraft, "DCT HASPS");

        AssertKept(aircraft, cleared);
        Assert.NotEqual(PhaseStatus.Active, hold.Status);
        ApproachNavigationPhase refly = MissedNav(aircraft);
        Assert.Equal("HASPS", refly.Fixes[0].Name);
        Assert.Equal("REJOY", refly.Fixes[^1].Name);
        AssertFlyingTo(aircraft, "HASPS");
        AssertHoldAhead(aircraft);
        Assert.NotSame(hold, aircraft.Phases?.Phases[aircraft.Phases.CurrentIndex + 1]);
    }

    /// <summary>YAAT-3498 row 9: an altitude the controller assigned stands through the re-fly from the hold.</summary>
    [Fact]
    public void InTheMissedHold_DctToAnEarlierMissedFix_KeepsTheAssignedAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        IntoTheMissedHold(engine, aircraft);
        Send(engine, aircraft, "CM 050");
        engine.TickOneSecond();
        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);

        Send(engine, aircraft, "DCT HASPS");
        engine.TickOneSecond();

        Assert.Equal("HASPS", MissedNav(aircraft).Fixes[0].Name);
        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);
        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
    }

    /// <summary>
    /// YAAT-3498 row 11: on the missed approach, a direct to an enroute fix then MGNUM, a missed fix ahead, keeps the missed
    /// approach: the enroute fix is flown first as a lead-in of the missed approach, then MGNUM and the rest, then the hold.
    /// </summary>
    [Fact]
    public void MultiFixDct_OnTheMissed_LastFixAhead_FliesTheLeadInThenTheRest()
    {
        (SimulationEngine engine, AircraftState aircraft) = KseaOnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCTF KLEWS MGNUM");

        AssertKept(aircraft, cleared);
        PhaseList phases = aircraft.Phases!;
        ApproachNavigationPhase leadIn = MissedNav(aircraft);
        Assert.Equal(["KLEWS"], leadIn.Fixes.Select(f => f.Name));
        Assert.False(leadIn.KeepsAltitudeHold);
        AssertFlyingTo(aircraft, "KLEWS");
        ApproachNavigationPhase rest = Assert.IsType<ApproachNavigationPhase>(phases.Phases[phases.CurrentIndex + 1]);
        Assert.True(rest.IsMissedApproach);
        Assert.Equal("MGNUM", rest.Fixes[0].Name);
        HoldingPatternPhase hold = Assert.IsType<HoldingPatternPhase>(phases.Phases[phases.CurrentIndex + 2]);
        Assert.True(hold.IsMissedApproachHold);
        Assert.Equal("MGNUM", hold.FixName);
        Assert.Equal(PhaseStatus.Pending, hold.Status);
    }

    /// <summary>
    /// YAAT-3498 row 11: in the published hold at REJOY, a direct to an enroute fix then REJOY, the hold's fix, flies the
    /// enroute fix as a lead-in of the missed approach, then the published hold at REJOY again.
    /// </summary>
    [Fact]
    public void MultiFixDct_InTheMissedHold_LastFixTheHoldFix_FliesTheLeadInThenTheHold()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        HoldingPatternPhase hold = IntoTheMissedHold(engine, aircraft);

        Send(engine, aircraft, "DCTF MUPNE REJOY");

        AssertKept(aircraft, cleared);
        Assert.NotEqual(PhaseStatus.Active, hold.Status);
        Assert.Equal(["MUPNE"], MissedNav(aircraft).Fixes.Select(f => f.Name));
        AssertFlyingTo(aircraft, "MUPNE");
        PhaseList phases = aircraft.Phases!;
        ApproachNavigationPhase rejoy = Assert.IsType<ApproachNavigationPhase>(phases.Phases[phases.CurrentIndex + 1]);
        Assert.True(rejoy.IsMissedApproach);
        Assert.Equal(["REJOY"], rejoy.Fixes.Select(f => f.Name));
        HoldingPatternPhase again = Assert.IsType<HoldingPatternPhase>(phases.Phases[phases.CurrentIndex + 2]);
        Assert.True(again.IsMissedApproachHold);
        Assert.Equal("REJOY", again.FixName);
        Assert.Equal(PhaseStatus.Pending, again.Status);
    }

    /// <summary>YAAT-3498 row 11: the missed fixes typed out of their order cancel the approach, as on the approach.</summary>
    [Fact]
    public void MultiFixDct_OnTheMissed_MissedFixesOutOfOrder_Cancels()
    {
        (SimulationEngine engine, AircraftState aircraft) = KseaOnTheMissed();

        Send(engine, aircraft, "DCTF MGNUM COYLA");

        AssertCancelled(aircraft);
    }

    /// <summary>YAAT-3498 row 11: a last fix off the missed approach cancels it, as a direct to it alone does.</summary>
    [Fact]
    public void MultiFixDct_OnTheMissed_LastFixOffTheMissed_Cancels()
    {
        (SimulationEngine engine, AircraftState aircraft) = KseaOnTheMissed();

        Send(engine, aircraft, "DCTF COYLA KLEWS");

        AssertCancelled(aircraft);
    }

    /// <summary>
    /// YAAT-3498 review, flown by published index: in the hold reached through a lead-in to REJOY, every missed fix but the
    /// hold's is behind, so a direct to HASPS re-flies the missed approach from it.
    /// </summary>
    [Fact]
    public void InTheMissedHold_AfterALeadInToTheHoldFix_DctToAnEarlierMissedFix_RefliesTheMissed()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        HoldingPatternPhase first = IntoTheMissedHold(engine, aircraft);
        Send(engine, aircraft, "DCTF MUPNE REJOY");
        HoldingPatternPhase hold = IntoTheMissedHold(engine, aircraft);
        Assert.NotSame(first, hold);

        Send(engine, aircraft, "DCT HASPS");

        AssertKept(aircraft, cleared);
        Assert.Equal("HASPS", MissedNav(aircraft).Fixes[0].Name);
        AssertFlyingTo(aircraft, "HASPS");
        AssertHoldAhead(aircraft);
    }

    /// <summary>YAAT-3498 review: on a missed lead-in, the missed fixes before the rest it leads to are behind; HASPS re-flies.</summary>
    [Fact]
    public void OnAMissedLeadIn_DctToAFlownMissedFix_RefliesTheMissed()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        TickUntil(engine, aircraft, () => FlyingTo(aircraft, "REJOY"), 600);
        Send(engine, aircraft, "DCTF MUPNE REJOY");
        AssertFlyingTo(aircraft, "MUPNE");

        Send(engine, aircraft, "DCT HASPS");

        AssertKept(aircraft, cleared);
        ApproachNavigationPhase refly = MissedNav(aircraft);
        Assert.Equal("HASPS", refly.Fixes[0].Name);
        Assert.Equal("REJOY", refly.Fixes[^1].Name);
        AssertHoldAhead(aircraft);
    }

    /// <summary>YAAT-3498 review: on the KLEWS lead-in to MGNUM, COYLA is behind; a direct to it re-flies from it.</summary>
    [Fact]
    public void KseaI34R_OnALeadIn_DctfToCoyla_RefliesFromIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = KseaOnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Send(engine, aircraft, "DCTF KLEWS MGNUM");
        AssertFlyingTo(aircraft, "KLEWS");

        Send(engine, aircraft, "DCTF COYLA");

        AssertKept(aircraft, cleared);
        Assert.Equal("COYLA", MissedNav(aircraft).Fixes[0].Name);
        AssertFlyingTo(aircraft, "COYLA");
    }

    /// <summary>
    /// YAAT-3498 review: a maintain on the missed navigation flown after a lead-in (the tail from MGNUM, named twice) gives
    /// the crossing's fix back the published altitude of that occurrence.
    /// </summary>
    [Fact]
    public void KseaI34R_MaintainOnTheRestAfterALeadIn_RestoresThatOccurrencesPublishedAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = KseaOnTheMissed();
        Send(engine, aircraft, "DCTF KLEWS MGNUM, CFIX MGNUM A060");
        TickUntil(engine, aircraft, () => FlyingTo(aircraft, "MGNUM"), 1800);
        Assert.Equal(CifpAltitudeRestrictionSource.Atc, MissedNav(aircraft).Fixes[0].Altitude?.Source);

        Send(engine, aircraft, "CM 070");

        CifpAltitudeRestriction mgnum = Assert.IsType<CifpAltitudeRestriction>(MissedNav(aircraft).Fixes[0].Altitude);
        Assert.NotEqual(CifpAltitudeRestrictionSource.Atc, mgnum.Source);
        Assert.Equal(5000, mgnum.Altitude1Ft);
    }

    /// <summary>
    /// YAAT-3498 review: in the missed hold, a direct through an enroute fix to REJOY re-flies from REJOY's own fix, so a
    /// crossing at REJOY in the same transmission has a fix to sit on.
    /// </summary>
    [Fact]
    public void MultiFixDct_InTheMissedHold_ToTheHoldFixWithACrossing_HonoursIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        IntoTheMissedHold(engine, aircraft);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCTF MUPNE REJOY, CFIX REJOY A050");

        AssertKept(aircraft, cleared);
        Assert.DoesNotContain("not on our route", result.Message ?? "", StringComparison.Ordinal);
        PhaseList phases = aircraft.Phases!;
        ApproachNavigationPhase rejoy = Assert.IsType<ApproachNavigationPhase>(phases.Phases[phases.CurrentIndex + 1]);
        Assert.True(rejoy.IsMissedApproach);
        Assert.Equal("REJOY", rejoy.Fixes[0].Name);
        Assert.Equal(Atc(CifpAltitudeRestrictionType.AtOrAbove, 5000), rejoy.Fixes[0].Altitude);
    }

    /// <summary>
    /// YAAT-3498 review: a missed lead-in climbs to a controller's crossing floor on the missed navigation after it (MGNUM at or
    /// above 6,000), not only to the published missed altitude.
    /// </summary>
    [Fact]
    public void KseaI34R_LeadInOnTheMissed_ClimbsToACrossingFloorOnTheRest()
    {
        (SimulationEngine engine, AircraftState aircraft) = KseaGoingAround();
        Send(engine, aircraft, "DCTF COYLA, CFIX MGNUM A060");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 600);

        Send(engine, aircraft, "DCTF KLEWS MGNUM");
        engine.TickOneSecond();

        AssertFlyingTo(aircraft, "KLEWS");
        Assert.True(aircraft.Altitude < 5800, $"fixture: already at {aircraft.Altitude:F0}");
        Assert.Equal(6000, aircraft.Targets.TargetAltitude);
    }

    /// <summary>
    /// YAAT-3498 review: re-flown from MGNUM through a lead-in in the hold, COYLA, passed and not re-flown, stays behind: a
    /// crossing there is unable as passed.
    /// </summary>
    [Fact]
    public void KseaI34R_ReflownFromMgnumThroughALeadIn_CfixAtCoyla_IsUnableAsPassed()
    {
        (SimulationEngine engine, AircraftState aircraft) = KseaOnTheMissed();
        IntoTheMissedHold(engine, aircraft);
        Send(engine, aircraft, "DCTF KLEWS MGNUM");
        AssertFlyingTo(aircraft, "KLEWS");

        CommandResult result = engine.SendCommand(aircraft.Callsign, "CFIX COYLA A060");

        Assert.Contains("already past", result.Message ?? "", StringComparison.Ordinal);
    }

    /// <summary>
    /// YAAT-3498 review: in the MGNUM hold, a direct to COYLA then MGNUM, consecutive missed fixes in published order with
    /// COYLA flown, re-flies the missed approach from COYLA.
    /// </summary>
    [Fact]
    public void KseaI34R_InTheMissedHold_DctfToConsecutiveFlownMissedFixes_RefliesFromTheFirst()
    {
        (SimulationEngine engine, AircraftState aircraft) = KseaOnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        HoldingPatternPhase hold = IntoTheMissedHold(engine, aircraft);

        Send(engine, aircraft, "DCTF COYLA MGNUM");

        AssertKept(aircraft, cleared);
        Assert.NotEqual(PhaseStatus.Active, hold.Status);
        Assert.Equal("COYLA", MissedNav(aircraft).Fixes[0].Name);
        AssertFlyingTo(aircraft, "COYLA");
    }

    /// <summary>Pin: a flown missed lead-in fix not next to the missed fixes after it still cancels the approach.</summary>
    [Fact]
    public void KseaI34R_InTheMissedHold_AFlownMissedLeadInNotNextToTheRest_Cancels()
    {
        (SimulationEngine engine, AircraftState aircraft) = KseaOnTheMissed();
        IntoTheMissedHold(engine, aircraft);

        Send(engine, aircraft, "DCTF COYLA KLEWS MGNUM");

        AssertCancelled(aircraft);
    }

    /// <summary>Pin: in the MGNUM hold, MGNUM is both the hold's fix and flown before it; the hold's fix wins, the hold kept.</summary>
    [Fact]
    public void KseaI34R_InTheMissedHold_DctfToTheHoldFixFlownBeforeToo_KeepsTheHold()
    {
        (SimulationEngine engine, AircraftState aircraft) = KseaOnTheMissed();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        HoldingPatternPhase hold = IntoTheMissedHold(engine, aircraft);

        Send(engine, aircraft, "DCTF MGNUM");

        AssertKept(aircraft, cleared);
        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
    }

    /// <summary>
    /// Pin: re-flown while below the published missed altitude, the aircraft climbs to it. The fixture's climb reaches
    /// 3,000 before HASPS is passed, so the aircraft is put 1,000 ft below it, as the never-descends pins stage theirs.
    /// </summary>
    [Fact]
    public void Dct_OnTheMissed_ReflownBelowThePublishedAltitude_ClimbsToIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        TickUntil(engine, aircraft, () => FlyingTo(aircraft, "REJOY"), 600);
        aircraft.Altitude = PublishedMissedAltitude - 1000;

        Send(engine, aircraft, "DCT HASPS");
        engine.TickOneSecond();

        Assert.Equal("HASPS", MissedNav(aircraft).Fixes[0].Name);
        Assert.Equal(PublishedMissedAltitude, aircraft.Targets.TargetAltitude);
        AssertLevelsAt(engine, aircraft, PublishedMissedAltitude);
    }

    /// <summary>REJOY at or above 3,000, then REJOY again at or above 5,000.</summary>
    private static List<ApproachFix> SameFixTwice() =>
        [
            new ApproachFix("REJOY", 38.0, -122.0, new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 3000)),
            new ApproachFix("REJOY", 38.0, -122.0, new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 5000)),
        ];

    private static void AssertPublishedAtRejoy(AircraftState aircraft)
    {
        ApproachNavigationPhase nav = MissedNav(aircraft);
        CifpAltitudeRestriction rejoy = Assert.IsType<CifpAltitudeRestriction>(nav.Fixes.First(f => f.Name == "REJOY").Altitude);
        Assert.NotEqual(CifpAltitudeRestrictionSource.Atc, rejoy.Source);
        Assert.Equal(3000, rejoy.Altitude1Ft);
    }

    /// <summary>The aircraft climbs to <paramref name="altitude"/> and levels there.</summary>
    private static void AssertLevelsAt(SimulationEngine engine, AircraftState aircraft, int altitude)
    {
        TickUntil(engine, aircraft, () => Math.Abs(aircraft.Altitude - altitude) <= 20, 900);
        for (int t = 0; t < 30; t++)
        {
            engine.TickOneSecond();
        }

        Assert.True(Math.Abs(aircraft.Altitude - altitude) <= 50, $"at {aircraft.Altitude:F0}, not level at {altitude}");
    }

    /// <summary>The aircraft flown on into the published missed-approach hold and its entry under way, which is returned.</summary>
    private static HoldingPatternPhase IntoTheMissedHold(SimulationEngine engine, AircraftState aircraft)
    {
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 1800);
        HoldingPatternPhase hold = Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(hold.IsMissedApproachHold);
        TickUntil(engine, aircraft, () => hold.State != HoldingPatternPhase.HoldState.NavigatingToFix, 60);
        return hold;
    }

    private static HoldingPatternPhaseDto SnapshotOf(HoldingPatternPhase hold) => Assert.IsType<HoldingPatternPhaseDto>(hold.ToSnapshot());

    /// <summary>
    /// <see cref="OnTheMissed"/>, flown into the published hold at REJOY and round it once, on the outbound leg of the next lap.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft, HoldingPatternPhase Hold) InTheMissedHoldOutbound()
    {
        (SimulationEngine engine, AircraftState aircraft) = OnTheMissed();
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 1800);
        HoldingPatternPhase hold = Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(hold.IsMissedApproachHold);
        TickUntil(
            engine,
            aircraft,
            () =>
                (SnapshotOf(hold).CircuitsCompleted >= 1)
                && (hold.State == HoldingPatternPhase.HoldState.Outbound)
                && hold.IsOutboundForReentry(aircraft),
            1200
        );
        return (engine, aircraft, hold);
    }

    /// <summary>The running phase is the charted hold at REJOY, indefinite and no longer the missed approach's.</summary>
    private static void AssertHoldsAsCharted(AircraftState aircraft, MissedApproachHold charted)
    {
        HoldingPatternPhase hold = Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal("REJOY", hold.FixName);
        Assert.Equal(charted.InboundCourse, hold.InboundCourse);
        Assert.Equal(charted.Direction, hold.Direction);
        Assert.Equal(charted.LegLength, hold.LegLength);
        Assert.Equal(charted.IsMinuteBased, hold.IsMinuteBased);
        Assert.False(hold.IsMissedApproachHold);
        Assert.Null(hold.MaxCircuits);
        Assert.Equal(PhaseStatus.Active, hold.Status);
    }

    /// <summary>Each phase of the list: its kind, its fixes, whether it is the missed approach's, and its status.</summary>
    private static List<string> PhaseListOf(AircraftState aircraft) =>
        [
            .. (aircraft.Phases?.Phases ?? []).Select(p =>
                p switch
                {
                    ApproachNavigationPhase nav =>
                        $"Nav missed={nav.IsMissedApproach} [{string.Join(" ", nav.Fixes.Select(f => f.Name))}] {nav.Status}",
                    HoldingPatternPhase hold => $"Hold {hold.FixName} missed={hold.IsMissedApproachHold} {hold.Status}",
                    _ => $"{p.GetType().Name} {p.Status}",
                }
            ),
        ];

    /// <summary>KSEA I34R flown inside the final approach fix, told to go around and climbing through 1,500 ft.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) KseaGoingAround()
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("KSEA", "I34R"));
        List<string> route = [.. procedure.CommonLegs.Select(l => l.FixIdentifier).Where(n => n.Length > 0).Take(3)];
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFaf("KSEA", "I34R", route);
        TickUntil(engine, aircraft, () => aircraft.Altitude < 1300, 900);
        return GoingAround(engine, aircraft, 1500);
    }

    /// <summary><see cref="KseaGoingAround"/>, flown until the published missed approach is the running phase, to COYLA.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) KseaOnTheMissed()
    {
        (SimulationEngine engine, AircraftState aircraft) = KseaGoingAround();
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 600);
        AssertFlyingTo(aircraft, "COYLA");
        return (engine, aircraft);
    }

    private static string Serialize(AircraftState aircraft) => JsonSerializer.Serialize(aircraft.ToSnapshot(), RecordingJsonOptions.Default);

    private static ApproachNavigationPhase MissedNav(AircraftState aircraft)
    {
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(nav.IsMissedApproach);
        return nav;
    }

    /// <summary>The published missed-approach hold at REJOY is the phase after the running one, not yet started.</summary>
    private static void AssertHoldAhead(AircraftState aircraft)
    {
        PhaseList phases = Assert.IsType<PhaseList>(aircraft.Phases);
        HoldingPatternPhase hold = Assert.IsType<HoldingPatternPhase>(phases.Phases[phases.CurrentIndex + 1]);
        Assert.True(hold.IsMissedApproachHold);
        Assert.Equal("REJOY", hold.FixName);
        Assert.Equal(PhaseStatus.Pending, hold.Status);
    }

    /// <summary>
    /// A C172 assigned 4,000 inbound to FEVTA, cleared for KCCR R19R and flown inside the final approach fix on the final.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) InsideTheFaf() => InsideTheFaf("KCCR", "R19R", ["FEVTA", "MUPNE"]);

    /// <summary>A C172 assigned 4,000 inbound to <paramref name="route"/>'s first fix, cleared and flown inside the FAF.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) InsideTheFaf(string airport, string approachId, List<string> route)
    {
        AircraftState aircraft = InboundAircraft(airport, approachId, route, 0, 4000);
        aircraft.FlightPlan.FlightRules = "IFR";
        SimulationEngine engine = NewEngine(airport[1..]);
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, $"CAPP {approachId}");
        TickUntil(
            engine,
            aircraft,
            () =>
                (aircraft.Phases?.CurrentPhase is FinalApproachPhase)
                && (ApproachFinalCrossings.IsInsideFaf(aircraft, null))
                && (aircraft.Phases.ActiveApproach is { } clearance)
                && (aircraft.Phases.AssignedRunway is { } runway)
                && FinalApproachFix.IsWithinFafDistanceOnCourse(aircraft, runway, null, clearance),
            2400
        );
        return (engine, aircraft);
    }

    /// <summary><see cref="InsideTheFaf"/>, told to go around and climbing through 1,000 ft with the missed approach queued.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) GoingAround()
    {
        (SimulationEngine engine, AircraftState aircraft) = InsideTheFaf();
        return GoingAround(engine, aircraft, 1000);
    }

    /// <summary>The aircraft told to go around and climbing through <paramref name="throughFt"/> with the missed approach queued.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) GoingAround(SimulationEngine engine, AircraftState aircraft, double throughFt)
    {
        Send(engine, aircraft, "GA");
        TickUntil(engine, aircraft, () => aircraft.Altitude >= throughFt, 300);
        Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);
        Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.Phases[aircraft.Phases.CurrentIndex + 1]);
        return (engine, aircraft);
    }

    /// <summary><see cref="GoingAround"/>, flown until the published missed approach is the running phase, to HASPS.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) OnTheMissed()
    {
        (SimulationEngine engine, AircraftState aircraft) = GoingAround();
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: true }, 600);
        AssertFlyingTo(aircraft, "HASPS");
        AssertHoldAhead(aircraft);
        return (engine, aircraft);
    }
}
