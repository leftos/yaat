using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests;

/// <summary>
/// A direct to a fix on the cleared approach keeps the approach clearance; only cancelling the approach clearance cancels it
/// (7110.65 4-8-1.a; AIM 5-4-6.f and h). On KMRY ILS 10R via SNS, with the hold-in-lieu at ZEBED: a direct to a fix before
/// or at the hold still flies the one circuit (AIM 5-4-6.h.4), one past it skips the hold (7110.65 4-8-1.h.3; AIM 5-4-7.f),
/// and established on the final a fix ahead keeps the approach while one behind cancels it (7110.65 4-8-1.a.6). A fix off
/// the approach, and a direct with a crossing restriction, still cancel it with the warning.
/// </summary>
public class Yaat3198DctKeepsApproachTests
{
    [Fact]
    public void Dct_ToAFixBeforeTheHold_RePointsAndKeepsTheHoldAhead()
    {
        // KMRY I10R's SNS transition has no fix between the one flown to and the hold, so this row flies KMOD ILS 28R from
        // WRAPS, whose transition has one before its hold-in-lieu.
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("KMOD", "I28R"));
        string holdFix = HoldFix(procedure);
        List<string> transition = [.. procedure.Transitions["WRAPS"].Legs.Select(l => l.FixIdentifier).Distinct()];
        List<string> beforeHold = [.. transition.TakeWhile(f => f != holdFix)];
        Assert.True(beforeHold.Count >= 2, "fixture: the WRAPS transition has two fixes before its hold");
        (SimulationEngine engine, AircraftState aircraft) = ClearedBefore("KMOD", "I28R", transition);
        AssertFlyingTo(aircraft, beforeHold[0]);
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, $"DCT {beforeHold[1]}");

        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, beforeHold[1]);
        AssertOneCircuitAhead(aircraft, holdFix);
    }

    [Fact]
    public void Tldct_ToTheHoldFix_KeepsTheClearanceAndTurnsLeft()
    {
        string holdFix = HoldFix(KmryI10r());
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, $"TLDCT {holdFix}");

        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, holdFix);
        Assert.Equal(TurnDirection.Left, aircraft.Targets.PreferredTurnDirection);
        AssertOneCircuitAhead(aircraft, holdFix);
    }

    [Fact]
    public void Dct_OnAJappChain_PastTheHold_KeepsTheClearance()
    {
        CifpApproachProcedure procedure = KmryI10r();
        string holdFix = HoldFix(procedure);
        string pastHold = FirstFixPastHold(procedure);
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns("JAPP I10R");
        AssertOneCircuitAhead(aircraft, holdFix);
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, $"DCT {pastHold}");

        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, pastHold);
        AssertHoldGone(aircraft, holdFix);
    }

    [Fact]
    public void Dct_WithACfixInTheSameBlock_CancelsTheApproachAsBefore()
    {
        string holdFix = HoldFix(KmryI10r());
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();

        Send(engine, aircraft, $"DCT {holdFix}, CFIX {holdFix} A040");

        AssertCancelled(aircraft);
    }

    [Fact]
    public void Dct_SkippingAFixWithNoAssignedAltitude_HoldsThePresentAltitudeUntilTheFix()
    {
        string holdFix = HoldFix(KmryI10r());
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        aircraft.Targets.AssignedAltitude = null;
        double held = Math.Floor(aircraft.Altitude / 100) * 100;

        // Past SNS to ZEBED, whose published 3,600 floor the aircraft would otherwise descend to on the way.
        Send(engine, aircraft, $"DCT {holdFix}");

        double lowest = aircraft.Altitude;
        for (int t = 0; (t < 1800) && (aircraft.Phases?.CurrentPhase is ApproachNavigationPhase); t++)
        {
            engine.TickOneSecond();
            lowest = Math.Min(lowest, aircraft.Altitude);
        }

        HoldingPatternPhase hold = Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(lowest >= held - 20, $"descended to {lowest:F0} ft before {holdFix}, below the held {held:F0}");
        Assert.False(aircraft.Phases!.ActiveApproach!.AltitudeHeldUntilEstablished, "the hold outlived the direct's fix");
        Assert.Null(aircraft.Targets.AssignedAltitude);
        for (int t = 0; (t < 300) && ReferenceEquals(aircraft.Phases?.CurrentPhase, hold); t++)
        {
            engine.TickOneSecond();
        }

        Assert.True(aircraft.Altitude < held - 300, $"still at {aircraft.Altitude:F0} ft past {holdFix}: the published altitudes did not resume");
    }

    [Fact]
    public void Dct_PastTheHoldDuringItsTurn_TurnsTowardTheFix()
    {
        string pastHold = FirstFixPastHold(KmryI10r());
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine();
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 1800);
        for (int t = 0; t < 5; t++)
        {
            engine.TickOneSecond();
        }

        Send(engine, aircraft, $"DCT {pastHold}");
        for (int t = 0; t < 3; t++)
        {
            engine.TickOneSecond();
        }

        var toFix = new TrueHeading(GeoMath.BearingTo(aircraft.Position, FixPosition(pastHold)));
        TrueHeading target = Assert.NotNull(aircraft.Targets.TargetTrueHeading);
        Assert.True(target.AbsAngleTo(toFix) <= 10, $"steering {target.Degrees:F0}, not toward {pastHold} on {toFix.Degrees:F0}");
    }

    [Fact]
    public void Dct_ToTheHoldFix_KeepsTheClearanceAndOneCircuitAhead()
    {
        CifpApproachProcedure procedure = KmryI10r();
        string holdFix = HoldFix(procedure);
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, $"DCT {holdFix}");

        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, holdFix);
        AssertOneCircuitAhead(aircraft, holdFix);
        Assert.False(cleared.AltitudeHeldUntilEstablished, "an assigned altitude was turned into a held present altitude");
        Assert.Equal(4000, aircraft.Targets.AssignedAltitude);
    }

    [Fact]
    public void Dct_ToTheFixAlreadyFlownTo_HoldsNoAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        aircraft.Targets.AssignedAltitude = null;
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases.CurrentPhase);
        string flyingTo = nav.Fixes[nav.CurrentFixIndex].Name;

        Send(engine, aircraft, $"DCT {flyingTo}");

        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, flyingTo);
        Assert.False(cleared.AltitudeHeldUntilEstablished, "a direct that skips no fix held the present altitude");
        Assert.Null(aircraft.Targets.AssignedAltitude);
    }

    [Fact]
    public void Dct_SkippingAFix_SnapshotRoundTripKeepsTheHeldAltitude()
    {
        string holdFix = HoldFix(KmryI10r());
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        aircraft.Targets.AssignedAltitude = null;
        double held = Math.Floor(aircraft.Altitude / 100) * 100;
        Send(engine, aircraft, $"DCT {holdFix}");

        string json = JsonSerializer.Serialize(aircraft.ToSnapshot(), RecordingJsonOptions.Default);
        AircraftSnapshotDto dto = Assert.IsType<AircraftSnapshotDto>(
            JsonSerializer.Deserialize<AircraftSnapshotDto>(json, RecordingJsonOptions.Default)
        );
        var restored = AircraftState.FromSnapshot(dto, null);

        Assert.Equal(held, restored.Targets.AssignedAltitude);
        Assert.True(restored.Phases?.ActiveApproach?.AltitudeHeldUntilEstablished, "the held altitude's flag did not survive the snapshot");
        AssertFlyingTo(restored, holdFix);
    }

    [Fact]
    public void Dct_QueuedWithACfixInItsBlock_DoesNotRePointWhenItFires()
    {
        CifpApproachProcedure procedure = KmryI10r();
        string holdFix = HoldFix(procedure);
        string pastHold = FirstFixPastHold(procedure);
        string first = procedure.Transitions["SNS"].Legs[0].FixIdentifier;
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();

        // Past the hold, so a re-point would show: the hold leaves the chain.
        Send(engine, aircraft, $"AT {first} DCT {pastHold}, CFIX {pastHold} A040");
        TickUntil(engine, aircraft, () => (aircraft.Phases?.ActiveApproach is null) || !IsFlyingTo(aircraft, first), 900);

        Assert.Contains(aircraft.Phases?.Phases ?? [], p => p is HoldingPatternPhase { FixName: var fix } && (fix == holdFix));
        Assert.False(IsFlyingTo(aircraft, pastHold), "the block's direct re-pointed the approach past the hold");
    }

    [Fact]
    public void Dct_ToTheFirstFixPastTheHold_SkipsTheHoldAndTheNavigationBeforeIt()
    {
        CifpApproachProcedure procedure = KmryI10r();
        string holdFix = HoldFix(procedure);
        string pastHold = FirstFixPastHold(procedure);
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, $"DCT {pastHold}");

        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, pastHold);
        AssertHoldGone(aircraft, holdFix);
    }

    [Fact]
    public void Dct_ToTheFafNotEstablished_KeepsTheClearance()
    {
        string faf = FafFix(KmryI10r());
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine();
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP");
        ApproachClearance cleared = Assert.IsType<ApproachClearance>(aircraft.Phases?.ActiveApproach);

        Send(engine, aircraft, $"DCT {faf}");

        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, faf);
    }

    [Fact]
    public void Dct_ToAFixNotOnTheApproach_CancelsItWithTheWarning()
    {
        CifpApproachProcedure procedure = KmryI10r();
        const string offApproach = "OSI";
        Assert.DoesNotContain(AllProcedureFixes(procedure), f => f.Equals(offApproach, StringComparison.OrdinalIgnoreCase));
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();

        Send(engine, aircraft, $"DCTF {offApproach}");

        AssertCancelled(aircraft);
    }

    [Fact]
    public void Trdct_ToTheHoldFix_KeepsTheClearanceAndTurnsRight()
    {
        string holdFix = HoldFix(KmryI10r());
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, $"TRDCT {holdFix}");

        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, holdFix);
        Assert.Equal(TurnDirection.Right, aircraft.Targets.PreferredTurnDirection);
        AssertOneCircuitAhead(aircraft, holdFix);
    }

    [Fact]
    public void Dct_ToTheHoldFixWhileInTheHold_FinishesTheCircuit()
    {
        CifpApproachProcedure procedure = KmryI10r();
        string holdFix = HoldFix(procedure);
        string pastHold = FirstFixPastHold(procedure);
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine();
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP");
        ApproachClearance cleared = Assert.IsType<ApproachClearance>(aircraft.Phases?.ActiveApproach);
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 1800);
        for (int t = 0; t < 30; t++)
        {
            engine.TickOneSecond();
        }

        HoldingPatternPhase hold = Assert.IsType<HoldingPatternPhase>(aircraft.Phases?.CurrentPhase);
        // The fix is behind the aircraft once it is in the hold; forgetting it here shows whether the direct records it.
        aircraft.Targets.ClearSequencedFixes();

        Send(engine, aircraft, $"DCT {holdFix}");

        AssertKept(aircraft, cleared);
        Assert.Same(hold, aircraft.Phases?.CurrentPhase);
        Assert.Equal(1, hold.MaxCircuits);
        Assert.False(aircraft.Targets.HasSequenced(holdFix), "the direct to the fix being held recorded it as passed");
        TickUntil(engine, aircraft, () => !ReferenceEquals(aircraft.Phases?.CurrentPhase, hold), 1800);
        AssertFlyingTo(aircraft, pastHold);
    }

    [Fact]
    public void Dct_QueuedBehindAnAtFix_KeepsTheClearanceWhenItFires()
    {
        CifpApproachProcedure procedure = KmryI10r();
        string holdFix = HoldFix(procedure);
        string pastHold = FirstFixPastHold(procedure);
        string first = procedure.Transitions["SNS"].Legs[0].FixIdentifier;
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, $"AT {first} DCT {pastHold}");
        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, first);

        TickUntil(engine, aircraft, () => (aircraft.Phases?.ActiveApproach is null) || !IsFlyingTo(aircraft, first), 900);

        AssertKept(aircraft, cleared);
        AssertFlyingTo(aircraft, pastHold);
        AssertHoldGone(aircraft, holdFix);
    }

    [Fact]
    public void Dct_EstablishedOnFinal_ToAStepdownFixAhead_KeepsTheApproach()
    {
        (SimulationEngine engine, AircraftState aircraft, string stepdown) = OnSjcLocalizerWithAStepdownAhead();
        FinalApproachPhase final = Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, $"DCT {stepdown}");

        AssertKept(aircraft, cleared);
        Assert.Same(final, aircraft.Phases?.CurrentPhase);
    }

    [Fact]
    public void Dct_EstablishedOnFinal_AfterASnapshotRestore_KeepsTheApproach()
    {
        (SimulationEngine engine, AircraftState aircraft, string stepdown) = OnSjcLocalizerWithAStepdownAhead();
        string json = JsonSerializer.Serialize(aircraft.Phases!.ToSnapshot(), RecordingJsonOptions.Default);
        aircraft.Phases = PhaseList.FromSnapshot(
            Assert.IsType<PhaseListDto>(JsonSerializer.Deserialize<PhaseListDto>(json, RecordingJsonOptions.Default)),
            null
        );
        ApproachClearance cleared = Assert.IsType<ApproachClearance>(aircraft.Phases.ActiveApproach);
        Assert.Null(cleared.Procedure);

        // DCTF: the restored clearance has no procedure for the DCT's programmed-fix check to read either.
        Send(engine, aircraft, $"DCTF {stepdown}");

        AssertKept(aircraft, cleared);
        Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);
    }

    [Fact]
    public void Dct_EstablishedOnFinal_ToAFixBehind_CancelsTheApproach()
    {
        CifpApproachProcedure procedure = KmryI10r();
        string intermediate = procedure.CommonLegs[0].FixIdentifier;
        Assert.NotEqual(FafFix(procedure), intermediate);
        (SimulationEngine engine, AircraftState aircraft) = EstablishedOnFinal();

        Send(engine, aircraft, $"DCT {intermediate}");

        AssertCancelled(aircraft);
    }

    [Fact]
    public void Dct_KeptPastTheHold_SnapshotRoundTripRestoresTheChain()
    {
        string pastHold = FirstFixPastHold(KmryI10r());
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        Send(engine, aircraft, $"DCT {pastHold}");
        PhaseList phases = Assert.IsType<PhaseList>(aircraft.Phases);

        string json = JsonSerializer.Serialize(phases.ToSnapshot(), RecordingJsonOptions.Default);
        PhaseListDto dto = Assert.IsType<PhaseListDto>(JsonSerializer.Deserialize<PhaseListDto>(json, RecordingJsonOptions.Default));
        var restored = PhaseList.FromSnapshot(dto, null);

        Assert.Equal(phases.Phases.Select(p => p.GetType()), restored.Phases.Select(p => p.GetType()));
        Assert.Equal(phases.CurrentIndex, restored.CurrentIndex);
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(restored.CurrentPhase);
        Assert.Equal(((ApproachNavigationPhase)phases.CurrentPhase!).CurrentFixIndex, nav.CurrentFixIndex);
        Assert.Equal(pastHold, nav.Fixes[nav.CurrentFixIndex].Name);
    }

    [Fact]
    public void ConstrainedDctf_ToTheHoldFix_StillCancelsTheApproach()
    {
        string holdFix = HoldFix(KmryI10r());
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();

        Send(engine, aircraft, $"DCTF {holdFix}/A030");

        AssertCancelled(aircraft);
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

    private static bool IsFlyingTo(AircraftState aircraft, string fixName) =>
        (aircraft.Phases?.CurrentPhase is ApproachNavigationPhase nav)
        && (nav.CurrentFixIndex < nav.Fixes.Count)
        && (nav.Fixes[nav.CurrentFixIndex].Name == fixName);

    private static void AssertFlyingTo(AircraftState aircraft, string fixName)
    {
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(fixName, nav.Fixes[nav.CurrentFixIndex].Name);
        Assert.Equal(fixName, aircraft.Targets.NavigationRoute[0].Name);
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

    private static void AssertHoldGone(AircraftState aircraft, string holdFix)
    {
        List<Phase> phases = [.. aircraft.Phases!.Phases.Skip(aircraft.Phases.CurrentIndex)];
        Assert.Empty(phases.OfType<HoldingPatternPhase>());
        Assert.DoesNotContain(phases.OfType<ApproachNavigationPhase>(), n => (!n.IsMissedApproach) && n.Fixes.Any(f => f.Name == holdFix));
    }

    private static CifpApproachProcedure KmryI10r()
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure? procedure = NavigationDatabase.Instance.GetApproach("KMRY", "I10R");
        Assert.NotNull(procedure);
        Assert.True(procedure.Transitions.ContainsKey("SNS"), "fixture: I10R has the SNS transition");
        Assert.True(procedure.HasHoldInLieu, "fixture: I10R has a hold-in-lieu");
        return procedure;
    }

    private static string HoldFix(CifpApproachProcedure procedure) => Assert.IsType<CifpLeg>(procedure.HoldInLieuLeg).FixIdentifier;

    private static string FafFix(CifpApproachProcedure procedure) => procedure.CommonLegs.First(l => l.FixRole == CifpFixRole.FAF).FixIdentifier;

    private static string FirstFixPastHold(CifpApproachProcedure procedure)
    {
        string holdFix = HoldFix(procedure);
        List<string> common = [.. procedure.CommonLegs.Select(l => l.FixIdentifier)];
        int holdIndex = common.IndexOf(holdFix);
        Assert.True(holdIndex >= 0, "fixture: the hold fix is not on the common legs");
        return common[holdIndex + 1];
    }

    private static IEnumerable<string> AllProcedureFixes(CifpApproachProcedure procedure) =>
        procedure
            .CommonLegs.Concat(procedure.Transitions.Values.SelectMany(t => t.Legs))
            .Concat(procedure.MissedApproachLegs)
            .Select(l => l.FixIdentifier);

    private static LatLon FixPosition(string fixName)
    {
        (double Lat, double Lon) position = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition(fixName));
        return new LatLon(position.Lat, position.Lon);
    }

    /// <summary>The C172 of <see cref="N739tw"/>, five miles short of SNS on its route SNS ZEBED MINCK, cleared CAPP.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) ClearedBeforeSns() => ClearedBeforeSns("CAPP");

    /// <summary>As <see cref="ClearedBeforeSns()"/>, cleared with <paramref name="clearance"/>.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) ClearedBeforeSns(string clearance)
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        NavigationDatabase navDb = NavigationDatabase.Instance;
        LatLon zebed = FixPosition("ZEBED");
        (double Lat, double Lon) snsPos = Assert.NotNull(navDb.GetFixPosition("SNS"));
        var sns = new LatLon(snsPos.Lat, snsPos.Lon);
        aircraft.Position = GeoMath.ProjectPoint(sns, new TrueHeading(GeoMath.BearingTo(zebed, sns)), 5.0);
        aircraft.TrueHeading = new TrueHeading(GeoMath.BearingTo(aircraft.Position, sns));
        aircraft.Targets.NavigationRoute.Insert(0, new NavigationTarget { Name = "SNS", Position = sns });
        SimulationEngine engine = NewEngine();
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, clearance);
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        AssertFlyingTo(aircraft, "SNS");
        return (engine, aircraft);
    }

    /// <summary>
    /// The C172 of <see cref="N739tw"/> south-east of ZEBED, cleared CAPP and flown through the hold-in-lieu until it is
    /// established on the final at the FAF.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) EstablishedOnFinal()
    {
        AircraftState aircraft = N739tw(fromSouthEastOfZebed: true);
        SimulationEngine engine = NewEngine();
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is FinalApproachPhase, 2400);
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        return (engine, aircraft);
    }

    /// <summary>
    /// <see cref="EstablishedOnSjcLocalizer"/> on KSJC LOC 30L, which has a named stepdown fix past its FAF (KMRY I10R has none
    /// between its FAF and its runway MAP); returns that fix.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft, string Stepdown) OnSjcLocalizerWithAStepdownAhead()
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach("KSJC", "L30L"));
        List<CifpLeg> common = [.. procedure.CommonLegs];
        int fafIndex = common.FindIndex(l => l.FixRole == CifpFixRole.FAF);
        Assert.True(fafIndex >= 0, "fixture: L30L has a FAF");
        CifpLeg stepdown = common[fafIndex + 1];
        Assert.NotEqual(CifpFixRole.MAP, stepdown.FixRole);
        (SimulationEngine engine, AircraftState aircraft) = EstablishedOnSjcLocalizer(common[0].FixIdentifier, common[1].FixIdentifier);
        return (engine, aircraft, stepdown.FixIdentifier);
    }

    /// <summary>
    /// A C172 five miles short of the first of <paramref name="route"/> on its inbound course, heading for it with the fixes
    /// as its route and <paramref name="approachId"/> expected at <paramref name="airport"/>, cleared CAPP.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) ClearedBefore(string airport, string approachId, List<string> route)
    {
        LatLon first = FixPosition(route[0]);
        LatLon position = GeoMath.ProjectPoint(first, new TrueHeading(GeoMath.BearingTo(FixPosition(route[1]), first)), 5.0);
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, first)),
            Altitude = 5000,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = airport,
                Route = string.Join(' ', route),
            },
        };
        aircraft.Targets.AssignedAltitude = 5000;
        aircraft.Targets.TargetAltitude = 5000;
        foreach (string fix in route)
        {
            aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = fix, Position = FixPosition(fix) });
        }

        aircraft.Approach.Expected = approachId;
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        SimulationEngine engine = NewEngine(airport[1..]);
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP");
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        return (engine, aircraft);
    }

    /// <summary>
    /// A C172 eight miles outside the first fix of KSJC LOC 30L's common legs on their inbound course, heading for it with it
    /// as its route, cleared CAPP and flown until established on the final at the FAF.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) EstablishedOnSjcLocalizer(string firstFix, string secondFix)
    {
        LatLon first = FixPosition(firstFix);
        LatLon position = GeoMath.ProjectPoint(first, new TrueHeading(GeoMath.BearingTo(FixPosition(secondFix), first)), 8.0);
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, first)),
            Altitude = 4000,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = "KSJC",
                Route = firstFix,
            },
        };
        aircraft.Targets.AssignedAltitude = 4000;
        aircraft.Targets.TargetAltitude = 4000;
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = firstFix, Position = first });
        aircraft.Approach.Expected = "L30L";
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        SimulationEngine engine = NewEngine("SJC");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP L30L");
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is FinalApproachPhase, 2400);
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        return (engine, aircraft);
    }

    /// <summary>
    /// A C172 inbound to KMRY on SNS ZEBED MINCK: eight miles south-east of ZEBED on the SNS-ZEBED leg with SNS behind it,
    /// or ten miles north of ZEBED on the course from KPAO, heading for ZEBED either way.
    /// </summary>
    private static AircraftState N739tw(bool fromSouthEastOfZebed)
    {
        KmryI10r();
        NavigationDatabase navDb = NavigationDatabase.Instance;
        LatLon zebed = FixPosition("ZEBED");
        (double Lat, double Lon) snsPos = Assert.NotNull(navDb.GetFixPosition("SNS"));
        LatLon from = fromSouthEastOfZebed ? new LatLon(snsPos.Lat, snsPos.Lon) : new LatLon(37.4611, -122.1150);
        LatLon position = GeoMath.ProjectPoint(zebed, new TrueHeading(GeoMath.BearingTo(zebed, from)), fromSouthEastOfZebed ? 8.0 : 10.0);
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, zebed)),
            Altitude = 4000,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = "KMRY",
                Route = "SNS ZEBED MINCK",
            },
        };
        aircraft.Targets.AssignedAltitude = 4000;
        aircraft.Targets.TargetAltitude = 4000;
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "ZEBED", Position = zebed });
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "MINCK", Position = FixPosition("MINCK") });
        aircraft.Approach.Expected = "I10R";
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        return aircraft;
    }

    private static SimulationEngine NewEngine() => NewEngine("MRY");

    private static SimulationEngine NewEngine(string airportId) =>
        new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "yaat-3198",
                ScenarioName = "dct keeps approach",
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

    private static void TickUntil(SimulationEngine engine, AircraftState aircraft, Func<bool> done, int maxSeconds)
    {
        for (int t = 0; t < maxSeconds && !done(); t++)
        {
            engine.TickOneSecond();
        }

        string phases = (aircraft.Phases is { } list) ? string.Join(" ", list.Phases.Select(p => $"{p.Name}:{p.Status}")) : "none";
        string warnings = string.Join(" / ", aircraft.PendingWarnings);
        Assert.True(done(), $"the condition did not hold within {maxSeconds} s; phases {phases}; warnings {warnings}");
    }
}
