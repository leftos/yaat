using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3172: the aircraft remembers the fixes it has sequenced on its current route, and a CFIX naming one that is no
/// longer on the route is refused as "unable, we're already past {fix}" rather than appended behind the route (which turned
/// the aircraft back to it). A vector or a new route keeps the list (only WARP and the live-traffic assume
/// start it again), and the fixes a direct drops unflown are refused as no longer on the route. A CFIX at a fix never on
/// the route still appends it and, for a controller's transmission, warns the instructor that this is a
/// simplification. Real SUNOL, OAKES3 and COAST9 navdata.
/// </summary>
public class CfixRestatedAfterFixSequencedTests
{
    private const string Fix = "SUNOL";
    private const string Callsign = "N3172";
    private const string Simplification = "(a simplification: a real pilot would not leave the route without a route clearance)";
    private readonly ITestOutputHelper _output;

    public CfixRestatedAfterFixSequencedTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    // ---------- a CFIX at a fix already sequenced ----------

    [Fact]
    public void F1_CfixRestatedAfterStarFixSequenced_DoesNotAppendTheFixOrTurnBack()
    {
        DescendViaSupersedesEarlierAltitudeTests.Harness? harness = DescendViaSupersedesEarlierAltitudeTests.BuildOakesHarness(_output, 16000);
        Assert.NotNull(harness);
        AircraftState ac = harness.Aircraft;
        SimulationEngine engine = harness.Engine;
        Assert.True(engine.SendCommand(ac.Callsign, "CFIX BANND 120").Success);
        TickUntil(engine, () => !ac.Targets.NavigationRoute.Exists(f => f.Name == "BANND"), 2400);
        string[] before = RouteNames(ac);

        CommandResult restated = engine.SendCommand(ac.Callsign, "CFIX BANND 110");
        _output.WriteLine($"CFIX BANND 110 -> {restated.Success} '{restated.Message}': [{Names(ac)}]");

        AssertRefusedAsPassed(restated, "BANND");
        Assert.Equal(before, RouteNames(ac));
        AssertNeverTurnsBackTo(engine, ac, "BANND", 600);
    }

    /// <summary>A vector keeps the sequenced list: the aircraft still expects to rejoin downstream, so the fix stays behind.</summary>
    [Fact]
    public void F2_CfixRestatedAfterPassingTheFix_Vectored_DoesNotTurnBack()
    {
        (SimulationEngine engine, AircraftState ac) = VectoredEngine(090, 6, 270);
        Assert.True(engine.SendCommand(ac.Callsign, "CFIX SUNOL 080").Success);
        TickUntil(
            engine,
            () => (!ac.Targets.NavigationRoute.Exists(f => f.Name == Fix)) && (GeoMath.DistanceNm(ac.Position, FixPos(Fix)) > 3.0),
            600
        );

        CommandResult restated = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 -> {restated.Success} '{restated.Message}': [{Names(ac)}]");

        AssertRefusedAsPassed(restated, Fix);
        Assert.Empty(ac.Targets.NavigationRoute);
        AssertNeverTurnsBackTo(engine, ac, Fix, 300);
    }

    [Fact]
    public void F3_CfixRestatedAfterFlyBySequencing_OnRoute_DoesNotAppendAfterTheNextFix()
    {
        (SimulationEngine engine, AircraftState ac) = VectoredEngine(180, 15, 000);
        Assert.True(engine.SendCommand(ac.Callsign, "DCT SUNOL OAK").Success);
        Assert.True(engine.SendCommand(ac.Callsign, "CFIX SUNOL 080").Success);
        TickUntil(engine, () => !ac.Targets.NavigationRoute.Exists(f => f.Name == Fix), 900);

        CommandResult restated = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 -> {restated.Success} '{restated.Message}': [{Names(ac)}]");

        AssertRefusedAsPassed(restated, Fix);
        Assert.Equal(["OAK"], RouteNames(ac));
        AssertNeverTurnsBackTo(engine, ac, Fix, 600);
    }

    [Fact]
    public void G1_CfixRestatedWhileTheFixIsAhead_StampsTheOneCopyInPlace()
    {
        (SimulationEngine engine, AircraftState ac) = VectoredEngine(090, 15, 270);
        Assert.True(engine.SendCommand(ac.Callsign, "CFIX SUNOL 080").Success);
        engine.TickOneSecond();
        Assert.True(engine.SendCommand(ac.Callsign, "CFIX SUNOL 060").Success);

        NavigationTarget sunol = Assert.Single(ac.Targets.NavigationRoute);
        Assert.Equal(Fix, sunol.Name);
        Assert.Equal(6000, sunol.AltitudeRestriction!.Altitude1Ft);
        TickUntil(engine, () => ac.Targets.NavigationRoute.Count == 0, 600);
        AssertNeverTurnsBackTo(engine, ac, Fix, 300);
    }

    /// <summary>A DCT downstream keeps the sequenced list: the fix flown before is still behind the aircraft.</summary>
    [Fact]
    public void DctDownstream_AfterPassingAFix_CfixThereIsRefused()
    {
        (SimulationEngine engine, AircraftState ac) = PastSunolOnARoute();
        Assert.True(engine.SendCommand(ac.Callsign, "DCT OAK").Success);

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        AssertRefusedAsPassed(cfix, Fix);
        Assert.Equal(["OAK"], RouteNames(ac));
    }

    /// <summary>A DCT that puts a flown fix back on the route makes it a fix ahead again: the CFIX stamps it in place.</summary>
    [Fact]
    public void DctBackOntoAFlownFix_StampsItInPlace()
    {
        (SimulationEngine engine, AircraftState ac) = PastSunolOnARoute();
        Assert.True(engine.SendCommand(ac.Callsign, "DCT SUNOL OAK").Success);

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        Assert.True(cfix.Success, cfix.Message);
        NavigationTarget sunol = Assert.Single(ac.Targets.NavigationRoute, f => f.Name == Fix);
        Assert.Same(ac.Targets.NavigationRoute[0], sunol);
        Assert.Equal(6000, sunol.AltitudeRestriction!.Altitude1Ft);
        Assert.DoesNotContain(ac.PendingWarnings, w => w.Contains("was not on the route", StringComparison.Ordinal));
    }

    /// <summary>A heading keeps the sequenced list: the aircraft still expects to rejoin downstream.</summary>
    [Fact]
    public void Heading_AfterPassingAFix_KeepsItBehind()
    {
        (SimulationEngine engine, AircraftState ac) = PastSunolOnARoute();
        Assert.True(engine.SendCommand(ac.Callsign, "FH 270").Success);

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        AssertRefusedAsPassed(cfix, Fix);
    }

    /// <summary>A constrained direct that replaces the route keeps the sequenced list, as a plain DCT does.</summary>
    [Fact]
    public void ConstrainedDirect_AfterPassingAFix_KeepsItBehind()
    {
        (SimulationEngine engine, AircraftState ac) = PastSunolOnARoute();
        CommandResult direct = engine.SendCommand(ac.Callsign, "DCTF OAK/080");
        Assert.True(direct.Success, direct.Message);

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        AssertRefusedAsPassed(cfix, Fix);
        Assert.Equal(["OAK"], RouteNames(ac));
    }

    /// <summary>
    /// A direct to a later STAR fix drops the fixes before it unflown; a CFIX at one is refused as no longer on the route
    /// rather than appended after the STAR's last fix (which turned the aircraft back to it).
    /// </summary>
    [Fact]
    public void FixSkippedByADirect_CfixThereIsRefusedAsNoLongerOnTheRoute()
    {
        DescendViaSupersedesEarlierAltitudeTests.Harness? harness = DescendViaSupersedesEarlierAltitudeTests.BuildOakesHarness(_output, 16000);
        Assert.NotNull(harness);
        AircraftState ac = harness.Aircraft;
        SimulationEngine engine = harness.Engine;
        string[] star = RouteNames(ac);
        _output.WriteLine($"route at spawn: [{Names(ac)}]");
        Assert.True(star.Length >= 3, "setup: the OAKES3 route has fewer than three fixes");
        string skipped = star[1];
        CommandResult direct = engine.SendCommand(ac.Callsign, $"DCT {star[2]}");
        Assert.True(direct.Success, direct.Message);
        Assert.DoesNotContain(skipped, RouteNames(ac));
        string[] before = RouteNames(ac);

        CommandResult cfix = engine.SendCommand(ac.Callsign, $"CFIX {skipped} 110");
        _output.WriteLine($"CFIX {skipped} 110 -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        Assert.False(cfix.Success, $"the CFIX at a skipped fix was accepted: {cfix.Message}");
        Assert.Equal($"unable, {PhraseologyVerbalizer.FixDisplayTextUpper(skipped)} is no longer on our route", cfix.Message);
        Assert.Equal(before, RouteNames(ac));
    }

    // ---------- a direct drops only the fixes before its anchor ----------

    /// <summary>
    /// A direct records as dropped only the old-route fixes behind its anchor, the first of its own fixes on the old route.
    /// DCTF REBAS on HUSSH2 (NIITE REBAS TAMMM TIPRE) takes TIPRE off the route too, but TIPRE past the anchor is not
    /// dropped: a CFIX behind the anchor is refused, one past it is appended as before.
    /// </summary>
    [Fact]
    public void DctfOntoTheRoute_DropsOnlyTheFixesBeforeTheAnchor()
    {
        (SimulationEngine engine, AircraftState ac) = Hussh2();
        Assert.True(engine.SendCommand(ac.Callsign, "DCTF REBAS").Success);
        IReadOnlyList<string> dropped = ac.Targets.DroppedFixes ?? [];
        _output.WriteLine($"DCTF REBAS -> route [{Names(ac)}] dropped [{string.Join(" ", dropped)}]");

        CommandResult behind = engine.SendCommand(ac.Callsign, "CFIX NIITE 050");
        _output.WriteLine($"CFIX NIITE 050 -> {behind.Success} '{behind.Message}': [{Names(ac)}]");
        Assert.False(behind.Success, $"the CFIX at a fix the direct skipped was accepted: {behind.Message}");
        Assert.Equal("unable, NIITE is no longer on our route", behind.Message);

        CommandResult past = engine.SendCommand(ac.Callsign, "CFIX TIPRE 220");
        _output.WriteLine($"CFIX TIPRE 220 -> {past.Success} '{past.Message}': [{Names(ac)}]");
        Assert.True(past.Success, past.Message);
        NavigationTarget tipre = Assert.Single(ac.Targets.NavigationRoute, f => f.Name == "TIPRE");
        var crossing = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 22000) { Source = CifpAltitudeRestrictionSource.Atc };
        Assert.Equal(crossing, tipre.AltitudeRestriction);
    }

    /// <summary>
    /// A force direct downstream takes NIITE and REBAS off the HUSSH2 route as dropped, and TIPRE past the anchor TAMMM is
    /// still flyable by a CFIX.
    /// </summary>
    [Fact]
    public void DctDownstream_DropsTheFixesBehindTheAnchorOnly()
    {
        (SimulationEngine engine, AircraftState ac) = Hussh2();
        CommandResult direct = engine.SendCommand(ac.Callsign, "DCTF TAMMM");
        Assert.True(direct.Success, $"DCTF TAMMM: {direct.Message}");
        IReadOnlyList<string> dropped = ac.Targets.DroppedFixes ?? [];
        _output.WriteLine($"DCTF TAMMM -> route [{Names(ac)}] dropped [{string.Join(" ", dropped)}]");

        Assert.Equal(["NIITE", "REBAS"], dropped);

        CommandResult rebas = engine.SendCommand(ac.Callsign, "CFIX REBAS 080");
        Assert.False(rebas.Success, $"the CFIX at a fix the direct skipped was accepted: {rebas.Message}");
        Assert.Equal("unable, REBAS is no longer on our route", rebas.Message);

        CommandResult tipre = engine.SendCommand(ac.Callsign, "CFIX TIPRE 220");
        Assert.True(tipre.Success, tipre.Message);
    }

    /// <summary>
    /// The constrained direct that replaces the route drops the old-route fixes behind its anchor only: NIITE goes, TAMMM
    /// past REBAS is not recorded as dropped even though the replaced route lacks it.
    /// </summary>
    [Fact]
    public void ConstrainedDirect_DropsTheFixesBehindTheAnchorOnly()
    {
        (SimulationEngine engine, AircraftState ac) = Hussh2();

        CommandResult direct = engine.SendCommand(ac.Callsign, "DCTF REBAS/A080 TIPRE");
        Assert.True(direct.Success, direct.Message);
        IReadOnlyList<string> dropped = ac.Targets.DroppedFixes ?? [];
        _output.WriteLine($"DCTF REBAS/A080 TIPRE -> route [{Names(ac)}] dropped [{string.Join(" ", dropped)}]");

        Assert.Equal(["NIITE"], dropped);
        Assert.DoesNotContain("TAMMM", dropped);
    }

    /// <summary>
    /// While the aircraft holds at a fix it crosses it every lap, so a CFIX there is not refused. The CFIX cancels the hold,
    /// so the warning that the aircraft now flies direct to the fix is accurate.
    /// </summary>
    [Fact]
    public void Holding_CfixAtTheHoldingFix_IsNotRefused()
    {
        (SimulationEngine engine, AircraftState ac) = VectoredEngine(000, 3, 180);
        CommandResult hold = engine.SendCommand(ac.Callsign, $"HOLDP {Fix} 184 1M R");
        Assert.True(hold.Success, hold.Message);
        Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);
        TickUntil(engine, () => !ac.Targets.NavigationRoute.Exists(f => f.Name == Fix), 600);
        for (int t = 0; t < 30; t++)
        {
            engine.TickOneSecond();
        }

        Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);
        _output.WriteLine($"holding: route [{Names(ac)}] sequenced [{string.Join(" ", ac.Targets.SequencedFixes ?? [])}]");

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        Assert.True(cfix.Success, cfix.Message);
        string fix = PhraseologyVerbalizer.FixDisplayTextUpper(Fix);
        Assert.Contains(
            $"{Callsign}: {fix} was not on the route; CFIX added it, so the aircraft now flies direct to {fix} {Simplification}",
            ac.PendingWarnings
        );
    }

    /// <summary>
    /// "CFIX SUNOL 080; CFIX SUNOL 060", which the parser rewrites to an AT SUNOL block, fires while SUNOL is still on the
    /// route and stamps it in place: no refusal, no second copy, no warning.
    /// </summary>
    [Fact]
    public void CfixRestatedInOneTransmission_SemicolonForm_StampsInPlace()
    {
        (SimulationEngine engine, AircraftState ac) = VectoredEngine(180, 15, 000);
        var warnings = new List<string>();
        engine.WarningEmitted += (_, w) => warnings.Add(w);
        Assert.True(engine.SendCommand(ac.Callsign, "DCT SUNOL OAK").Success);
        Assert.True(engine.SendCommand(ac.Callsign, "CFIX SUNOL 080; CFIX SUNOL 060").Success);

        int? lastStampFt = null;
        for (int t = 0; (t < 900) && ac.Targets.NavigationRoute.Exists(f => f.Name == Fix); t++)
        {
            lastStampFt = ac.Targets.NavigationRoute.Find(f => f.Name == Fix)?.AltitudeRestriction?.Altitude1Ft;
            engine.TickOneSecond();
        }

        for (int t = 0; t < 30; t++)
        {
            engine.TickOneSecond();
        }

        _output.WriteLine($"last SUNOL stamp {lastStampFt}; route [{Names(ac)}]; warnings: {string.Join(" | ", warnings)}");
        Assert.Equal(6000, lastStampFt);
        Assert.Equal(["OAK"], RouteNames(ac));
        Assert.Empty(warnings);
    }

    /// <summary>After the SID handover, a CFIX at a coded-leg fix the departure phase flew is refused as RefusePassedCodedFix refuses it.</summary>
    [Fact]
    public void SidHandover_CfixAtAFlownCodedFix_Refused()
    {
        Departure dep = StartCoast9();
        AircraftState ac = dep.Aircraft;
        FlyUntil(dep, () => ac.Phases?.CurrentPhase is DepartureProcedurePhase { ActiveLegIndex: > 0 }, 600);
        RewindToLeg(ac, "SEGUL");
        FlyUntil(dep, () => ac.Phases?.CurrentPhase is not DepartureProcedurePhase, 900);
        string sequenced = string.Join(" ", ac.Targets.SequencedFixes ?? []);
        _output.WriteLine($"after the coded legs: phase={ac.Phases?.CurrentPhase?.Name ?? "-"} route=[{Names(ac)}] sequenced=[{sequenced}]");
        Assert.IsNotType<DepartureProcedurePhase>(ac.Phases?.CurrentPhase);
        Assert.NotEmpty(ac.Targets.NavigationRoute);
        Assert.DoesNotContain(ac.Targets.NavigationRoute, f => f.Name == "SEGUL");
        string[] before = RouteNames(ac);

        CommandResult result = DispatchText(ac, "CFIX SEGUL 060");

        AssertRefusedAsPassed(result, "SEGUL");
        Assert.Equal(before, RouteNames(ac));
    }

    /// <summary>
    /// A vector off the SID after a coded fix keeps that fix behind: it was recorded as its leg sequenced. MOLEN9 off KSFO 28L
    /// codes CF WESLA, CF MOLEN, so the aircraft is vectored with WESLA behind it and the SID not yet flown out.
    /// </summary>
    [Fact]
    public void SidVectoredOff_AfterACodedFix_CfixThereIsRefused()
    {
        Departure dep = StartSid("KSFO", "28L", "MOLEN9 MOLEN", "KSEA");
        AircraftState ac = dep.Aircraft;
        FlyUntil(dep, () => ac.Phases?.CurrentPhase is DepartureProcedurePhase, 600);
        DepartureProcedurePhase procedure = Assert.IsType<DepartureProcedurePhase>(ac.Phases?.CurrentPhase);
        int wesla = procedure.Legs.FindIndex(l => l.FixName == "WESLA");
        Assert.True((wesla >= 0) && (wesla < procedure.Legs.Count - 1), "setup: WESLA is not a coded leg before MOLEN9's last");
        FlyUntil(dep, () => procedure.ActiveLegIndex > wesla, 900);
        Assert.IsType<DepartureProcedurePhase>(ac.Phases?.CurrentPhase);
        Assert.True(DispatchText(ac, "FH 270").Success);
        FlyUntil(dep, () => ac.Phases?.CurrentPhase is not DepartureProcedurePhase, 30);
        string sequenced = string.Join(" ", ac.Targets.SequencedFixes ?? []);
        _output.WriteLine($"vectored off: phase={ac.Phases?.CurrentPhase?.Name ?? "-"} route=[{Names(ac)}] sequenced=[{sequenced}]");
        string[] before = RouteNames(ac);

        CommandResult result = DispatchText(ac, "CFIX WESLA 060");

        AssertRefusedAsPassed(result, "WESLA");
        Assert.Equal(before, RouteNames(ac));
    }

    // ---------- a CFIX at a fix not on the route ----------

    [Fact]
    public void CfixOffRoute_VectoredAircraft_WarnsItTurnsDirect()
    {
        (SimulationEngine engine, AircraftState ac) = VectoredEngine(090, 15, 270);

        Assert.True(engine.SendCommand(ac.Callsign, "CFIX SUNOL 080").Success);

        string fix = PhraseologyVerbalizer.FixDisplayTextUpper(Fix);
        Assert.Contains(
            $"{Callsign}: {fix} was not on the route; CFIX added it, so the aircraft now flies direct to {fix} {Simplification}",
            ac.PendingWarnings
        );
        Assert.Equal([Fix], RouteNames(ac));
    }

    [Fact]
    public void CfixOffRoute_OnARoute_WarnsItIsAddedAfterTheLastFix()
    {
        (SimulationEngine engine, AircraftState ac) = VectoredEngine(090, 15, 270);
        Assert.True(engine.SendCommand(ac.Callsign, "DCT OAK").Success);

        Assert.True(engine.SendCommand(ac.Callsign, "CFIX SUNOL 080").Success);

        string fix = PhraseologyVerbalizer.FixDisplayTextUpper(Fix);
        string last = PhraseologyVerbalizer.FixDisplayTextUpper("OAK");
        Assert.Contains($"{Callsign}: {fix} was not on the route; CFIX added it after {last} {Simplification}", ac.PendingWarnings);
        Assert.Equal(["OAK", Fix], RouteNames(ac));
    }

    [Fact]
    public void CfixOffRoute_ScriptedDispatch_DoesNotWarn()
    {
        (_, AircraftState ac) = VectoredEngine(090, 15, 270);

        CommandResult result = DispatchText(ac, "CFIX SUNOL 080", TestDispatch.Context(Random.Shared, isScenarioScripted: true));

        Assert.True(result.Success, result.Message);
        Assert.Equal([Fix], RouteNames(ac));
        Assert.DoesNotContain(ac.PendingWarnings, w => w.Contains("was not on the route", StringComparison.Ordinal));
    }

    // ---------- snapshot ----------

    [Fact]
    public void SequencedFixes_RoundTripThroughASnapshot()
    {
        var targets = new ControlTargets();
        targets.RecordSequencedFix("SUNOL");
        targets.RecordSequencedFix("OAK");

        string json = JsonSerializer.Serialize(targets.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = new ControlTargets();
        ControlTargets.RestoreFrom(JsonSerializer.Deserialize<ControlTargetsDto>(json, RecordingJsonOptions.Default)!, restored);

        Assert.Equal(["SUNOL", "OAK"], restored.SequencedFixes);
        Assert.True(restored.HasSequenced("sunol"));

        string emptyJson = JsonSerializer.Serialize(new ControlTargets().ToSnapshot(), RecordingJsonOptions.Default);
        Assert.DoesNotContain("SequencedFixes", emptyJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DroppedFixes_RoundTripThroughASnapshot()
    {
        var targets = new ControlTargets();
        targets.RecordDroppedFixes([new NavigationTarget { Name = "BANND", Position = FixPos("BANND") }], []);

        string json = JsonSerializer.Serialize(targets.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = new ControlTargets();
        ControlTargets.RestoreFrom(JsonSerializer.Deserialize<ControlTargetsDto>(json, RecordingJsonOptions.Default)!, restored);

        Assert.Equal(["BANND"], restored.DroppedFixes);
        Assert.True(restored.HasDropped("bannd"));

        string emptyJson = JsonSerializer.Serialize(new ControlTargets().ToSnapshot(), RecordingJsonOptions.Default);
        Assert.DoesNotContain("DroppedFixes", emptyJson, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A snapshot written before the list existed restores it as unknown (null), which refuses nothing.</summary>
    [Fact]
    public void SequencedFixes_OldSnapshotWithoutTheList_RefusesNothing()
    {
        (SimulationEngine engine, AircraftState ac) = VectoredEngine(090, 6, 270);
        Assert.True(engine.SendCommand(ac.Callsign, "CFIX SUNOL 080").Success);
        TickUntil(
            engine,
            () => (!ac.Targets.NavigationRoute.Exists(f => f.Name == Fix)) && (GeoMath.DistanceNm(ac.Position, FixPos(Fix)) > 3.0),
            600
        );

        JsonObject node = Assert.IsType<JsonObject>(JsonSerializer.SerializeToNode(ac.Targets.ToSnapshot(), RecordingJsonOptions.Default));
        string key = Assert.Single(node.Select(p => p.Key), k => k.Equals("SequencedFixes", StringComparison.OrdinalIgnoreCase));
        node.Remove(key);
        ControlTargets.RestoreFrom(node.Deserialize<ControlTargetsDto>(RecordingJsonOptions.Default)!, ac.Targets);
        Assert.Null(ac.Targets.SequencedFixes);

        CommandResult restated = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");

        Assert.True(restated.Success, restated.Message);
        Assert.Equal([Fix], RouteNames(ac));
    }

    // ---------- a hold at a fix the route has already sequenced ----------

    /// <summary>
    /// The aircraft sequences SUNOL, then an AT block starts a hold there. On the outbound leg the hold's route is empty,
    /// and a CFIX at the holding fix is still accepted: the hold forgot its own fix when it started, so it is never "behind"
    /// the aircraft that crosses it every lap.
    /// </summary>
    [Fact]
    public void HoldAtAFixTheRouteSequenced_CfixMidOutbound_IsAccepted()
    {
        (SimulationEngine engine, AircraftState ac) = HoldAtSunolAfterSequencingIt();
        TickUntil(engine, () => (ac.Phases?.CurrentPhase is HoldingPatternPhase) && (ac.Targets.NavigationRoute.Count == 0), 1800);
        Assert.DoesNotContain(Fix, ac.Targets.SequencedFixes ?? []);

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 outbound -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        Assert.True(cfix.Success, cfix.Message);
    }

    /// <summary>The same hold on the inbound leg, where its route carries the holding fix again: the CFIX is accepted.</summary>
    [Fact]
    public void HoldAtAFixTheRouteSequenced_CfixMidInbound_IsAccepted()
    {
        (SimulationEngine engine, AircraftState ac) = HoldAtSunolAfterSequencingIt();
        TickUntil(engine, () => (ac.Phases?.CurrentPhase is HoldingPatternPhase) && (ac.Targets.NavigationRoute.Count == 0), 1800);
        TickUntil(engine, () => ac.Targets.NavigationRoute.Exists(f => f.Name == Fix), 1800);
        Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 inbound -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        Assert.True(cfix.Success, cfix.Message);
    }

    /// <summary>
    /// A DCT on the outbound leg ends the hold, and the holding fix, flown every lap, is behind the aircraft again: a CFIX
    /// there is refused as already past rather than appended after OAK, which would turn the aircraft back to it.
    /// </summary>
    [Fact]
    public void HoldLeftByADct_CfixAtTheHoldingFix_IsRefusedAsPassed()
    {
        (SimulationEngine engine, AircraftState ac) = HoldAtSunolAfterSequencingIt();
        TickUntil(engine, () => (ac.Phases?.CurrentPhase is HoldingPatternPhase) && (ac.Targets.NavigationRoute.Count == 0), 1800);
        CommandResult dct = engine.SendCommand(ac.Callsign, "DCT OAK");
        Assert.True(dct.Success, dct.Message);
        Assert.False(ac.Phases?.CurrentPhase is HoldingPatternPhase, "the DCT did not end the hold");

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 after DCT OAK out of the hold -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        AssertRefusedAsPassed(cfix, Fix);
        Assert.Equal(["OAK"], RouteNames(ac));
    }

    /// <summary>
    /// A CFIX at another fix on the outbound leg ends the hold as a DCT does and leaves the holding fix behind the aircraft:
    /// a later CFIX at the holding fix is refused as already past.
    /// </summary>
    [Fact]
    public void HoldLeftByACfixAtAnotherFix_CfixAtTheHoldingFix_IsRefusedAsPassed()
    {
        (SimulationEngine engine, AircraftState ac) = HoldAtSunolAfterSequencingIt();
        TickUntil(engine, () => (ac.Phases?.CurrentPhase is HoldingPatternPhase) && (ac.Targets.NavigationRoute.Count == 0), 1800);
        CommandResult other = engine.SendCommand(ac.Callsign, "CFIX OAK 060");
        _output.WriteLine($"CFIX OAK 060 out of the hold -> {other.Success} '{other.Message}': [{Names(ac)}]");
        Assert.True(other.Success, other.Message);
        Assert.False(ac.Phases?.CurrentPhase is HoldingPatternPhase, "the CFIX did not end the hold");

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 after it -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        AssertRefusedAsPassed(cfix, Fix);
    }

    /// <summary>
    /// Every block that ends a reached hold, other than one with a CFIX at the holding fix, leaves the fix behind the
    /// aircraft: after OC out of the hold at SUNOL, a CFIX there is refused as already past.
    /// </summary>
    [Fact]
    public void HoldLeftByOc_CfixAtTheHoldingFix_IsRefusedAsPassed() => AssertHoldLeftByThenCfixRefused("OC");

    /// <summary>A PTAC out of the hold at SUNOL leaves the fix behind: a CFIX there is refused as already past.</summary>
    [Fact]
    public void HoldLeftByPtac_CfixAtTheHoldingFix_IsRefusedAsPassed() => AssertHoldLeftByThenCfixRefused("PTAC 240 030 ILS28R");

    /// <summary>A JFAC out of the hold at SUNOL leaves the fix behind: a CFIX there is refused as already past.</summary>
    [Fact]
    public void HoldLeftByJfac_CfixAtTheHoldingFix_IsRefusedAsPassed() => AssertHoldLeftByThenCfixRefused("JFAC I28R");

    /// <summary>A JRADO out of the hold at SUNOL leaves the fix behind: a CFIX there is refused as already past.</summary>
    [Fact]
    public void HoldLeftByJrado_CfixAtTheHoldingFix_IsRefusedAsPassed() => AssertHoldLeftByThenCfixRefused("JRADO OAK090");

    /// <summary>A JAWY out of the hold at SUNOL leaves the fix behind: a CFIX there is refused as already past.</summary>
    [Fact]
    public void HoldLeftByJawy_CfixAtTheHoldingFix_IsRefusedAsPassed() => AssertHoldLeftByThenCfixRefused("JAWY V27");

    /// <summary>
    /// A CAPP out of the hold at SUNOL onto an approach that does not hold SUNOL leaves the fix behind: a CFIX there is
    /// refused as already past.
    /// </summary>
    [Fact]
    public void HoldLeftByACappWithoutTheFix_CfixAtTheHoldingFix_IsRefusedAsPassed()
    {
        (SimulationEngine engine, AircraftState ac) = HoldAtSunolOutbound();
        CommandResult capp = engine.SendCommand(ac.Callsign, "CAPP I30");
        _output.WriteLine($"CAPP I30 out of the hold -> {capp.Success} '{capp.Message}': [{Names(ac)}]");
        Assert.True(capp.Success, capp.Message);
        Assert.False(ac.Phases?.CurrentPhase is HoldingPatternPhase, "the CAPP did not end the hold");
        ApproachNavigationPhase nav = Assert.Single(ac.Phases!.Phases.OfType<ApproachNavigationPhase>());
        Assert.DoesNotContain(nav.Fixes, f => f.Name == Fix);
        Assert.DoesNotContain(Fix, RouteNames(ac));

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 after it -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        AssertRefusedAsPassed(cfix, Fix);
    }

    /// <summary>An altitude change during the hold keeps it: SUNOL is not recorded, and a CFIX there is accepted.</summary>
    [Fact]
    public void HoldKeptByAnAltitudeChange_CfixAtTheHoldingFix_IsAccepted() => AssertHoldKeptThenCfixAccepted("CM 120");

    /// <summary>A speed change during the hold keeps it: SUNOL is not recorded, and a CFIX there is accepted.</summary>
    [Fact]
    public void HoldKeptByASpeedChange_CfixAtTheHoldingFix_IsAccepted() => AssertHoldKeptThenCfixAccepted("SPD 210");

    /// <summary>
    /// A hold that ends on its own leaves its fix behind the aircraft: KACV RNAV (GPS) RWY 1's hold-in-lieu at SEGVE flies
    /// its one circuit and ends Completed, and SEGVE is recorded as passed.
    /// </summary>
    [Fact]
    public void HoldEndedOnItsOwn_RecordsItsFixAsPassed()
    {
        SimulationEngine engine = NewEngine();
        LatLon segve = FixPos("SEGVE");
        var ac = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "C172",
            TrueHeading = new TrueHeading(30.0),
            Position = new LatLon(segve.Lat - 0.15, segve.Lon - 0.1),
            Altitude = 4000,
            IndicatedAirspeed = 110,
            Declination = 15.0,
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                HasFlightPlan = true,
                Destination = "KACV",
                Route = "",
            },
            Procedure = new AircraftProcedure(),
            HasMadeInitialContact = true,
            HasControllerAcknowledgedInitialContact = true,
        };
        ac.Targets.NavigationRoute.Add(new NavigationTarget { Name = "SEGVE", Position = segve });
        var capp = new ClearedApproachCommand(
            "R01",
            "KACV",
            Force: false,
            AtFix: null,
            AtFixLat: null,
            AtFixLon: null,
            DctFix: "SEGVE",
            DctFixLat: segve.Lat,
            DctFixLon: segve.Lon,
            CrossFixAltitude: null,
            CrossFixAltType: null
        );
        CommandResult cleared = ApproachCommandHandler.TryClearedApproach(capp, ac, 0);
        Assert.True(cleared.Success, cleared.Message);
        HoldingPatternPhase hold = Assert.Single(ac.Phases!.Phases.OfType<HoldingPatternPhase>());
        Assert.Equal(1, hold.MaxCircuits);
        engine.World.AddAircraft(ac);

        TickUntil(engine, () => hold.Status == PhaseStatus.Completed, 1800);
        string sequenced = string.Join(" ", ac.Targets.SequencedFixes ?? []);
        _output.WriteLine($"hold-in-lieu completed: now {ac.Phases?.CurrentPhase?.Name}, route [{Names(ac)}], sequenced [{sequenced}]");

        Assert.True(ac.Targets.HasSequenced("SEGVE"), $"the hold ended on its own without recording SEGVE as passed: [{sequenced}]");
    }

    // ---------- a missed approach ----------

    /// <summary>
    /// A fix the first arrival sequenced is not behind the aircraft on the missed approach's route: a go-around (and the
    /// missed-approach leg) starts both lists again, so a CFIX at that fix is accepted.
    /// </summary>
    [Fact]
    public void MissedApproach_CfixAtAFixTheFirstArrivalSequenced_IsAccepted()
    {
        (SimulationEngine engine, AircraftState ac) = PastSunolOnARoute();
        ac.Targets.RecordDroppedFixes([new NavigationTarget { Name = "BANND", Position = FixPos("BANND") }], []);
        Assert.True(ac.Targets.HasSequenced(Fix));
        Assert.True(ac.Targets.HasDropped("BANND"));

        var goAround = new GoAroundPhase();
        goAround.OnStart(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        Assert.Empty(ac.Targets.SequencedFixes ?? []);
        Assert.Empty(ac.Targets.DroppedFixes ?? []);

        LatLon oak = FixPos("OAK");
        var missed = new ApproachNavigationPhase { IsMissedApproach = true, Fixes = [new ApproachFix("OAK", oak.Lat, oak.Lon, null)] };
        missed.OnStart(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        Assert.Empty(ac.Targets.SequencedFixes ?? []);

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 after the go-around -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        Assert.True(cfix.Success, cfix.Message);
    }

    /// <summary>
    /// The missed-approach leg starts the lists again on its own, with no go-around before it: once it is the aircraft's
    /// phase, a CFIX at the fix the first arrival sequenced is accepted rather than refused as already past.
    /// </summary>
    [Fact]
    public void MissedApproachLeg_WithNoGoAroundBefore_StartsThePassedFixesAgain()
    {
        (SimulationEngine engine, AircraftState ac) = PastSunolOnARoute();
        Assert.True(ac.Targets.HasSequenced(Fix));

        LatLon oak = FixPos("OAK");
        var missed = new ApproachNavigationPhase { IsMissedApproach = true, Fixes = [new ApproachFix("OAK", oak.Lat, oak.Lon, null)] };
        ac.Phases = new PhaseList();
        ac.Phases.Add(missed);
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        Assert.Same(missed, ac.Phases.CurrentPhase);

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 on the missed approach -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        Assert.True(cfix.Success, cfix.Message);
    }

    // ---------- the other paths that drop or keep the fixes ----------

    /// <summary>A plain DCT that replaces the route drops the fix ahead of its anchor unflown: a CFIX there is refused.</summary>
    [Fact]
    public void PlainDctReplace_DropsTheFixItSkips()
    {
        (SimulationEngine engine, AircraftState ac) = VectoredEngine(180, 15, 000);
        Assert.True(engine.SendCommand(ac.Callsign, "DCT SUNOL OAK").Success);
        Assert.True(engine.SendCommand(ac.Callsign, "DCT OAK").Success);

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        Assert.False(cfix.Success, $"the CFIX at a fix the DCT skipped was accepted: {cfix.Message}");
        Assert.Equal("unable, SUNOL is no longer on our route", cfix.Message);
    }

    /// <summary>A TLDCT that replaces the route records its dropped fixes through the same helper.</summary>
    [Fact]
    public void TurnDirectReplace_DropsTheFixItSkips()
    {
        (SimulationEngine engine, AircraftState ac) = VectoredEngine(180, 15, 000);
        Assert.True(engine.SendCommand(ac.Callsign, "DCT SUNOL OAK").Success);
        Assert.True(engine.SendCommand(ac.Callsign, "TLDCT OAK").Success);

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        Assert.False(cfix.Success, $"the CFIX at a fix the TLDCT skipped was accepted: {cfix.Message}");
        Assert.Equal("unable, SUNOL is no longer on our route", cfix.Message);
    }

    /// <summary>WARP starts the sequenced list again: a fix the aircraft passed before it is accepted on a CFIX.</summary>
    [Fact]
    public void Warp_StartsTheSequencedFixesAgain()
    {
        (SimulationEngine engine, AircraftState ac) = PastSunolOnARoute();
        Assert.True(engine.SendCommand(ac.Callsign, "WARP OAK 270 10000 230").Success);
        Assert.Empty(ac.Targets.SequencedFixes ?? []);

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 after WARP -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        Assert.True(cfix.Success, cfix.Message);
    }

    /// <summary>WARP starts the dropped list again: a fix a direct dropped before it is accepted on a CFIX.</summary>
    [Fact]
    public void Warp_StartsTheDroppedFixesAgain()
    {
        (SimulationEngine engine, AircraftState ac) = Hussh2();
        Assert.True(engine.SendCommand(ac.Callsign, "DCTF REBAS").Success);
        Assert.True(ac.Targets.HasDropped("NIITE"));
        Assert.True(engine.SendCommand(ac.Callsign, "WARP OAK 270 3000 230").Success);
        Assert.Empty(ac.Targets.DroppedFixes ?? []);

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX NIITE 050");
        _output.WriteLine($"CFIX NIITE 050 after WARP -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        Assert.True(cfix.Success, cfix.Message);
    }

    /// <summary>OC's rejoin keeps the lists: a fix passed before it stays behind the aircraft.</summary>
    [Fact]
    public void OcRejoin_KeepsThePassedFixes()
    {
        (SimulationEngine engine, AircraftState ac) = PastSunolOnARoute();
        CommandResult oc = engine.SendCommand(ac.Callsign, "OC");
        Assert.True(oc.Success, oc.Message);

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 after OC -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        AssertRefusedAsPassed(cfix, Fix);
    }

    /// <summary>OC records a route fix its rejoin passes by as dropped: a CFIX there is refused as no longer on the route.</summary>
    [Fact]
    public void OcRejoin_DropsTheRouteFixItPassesBy()
    {
        (SimulationEngine engine, AircraftState ac) = VectoredEngine(180, 15, 000);
        ac.FlightPlan.Route = "SUNOL SAC";
        Assert.True(engine.SendCommand(ac.Callsign, "DCT SUNOL SAC").Success);
        ac.Position = GeoMath.ProjectPoint(FixPos(Fix), new TrueHeading(0), 0.6);
        ac.TrueHeading = new TrueHeading(90);
        ac.TrueTrack = new TrueHeading(90);

        CommandResult oc = engine.SendCommand(ac.Callsign, "OC");
        _output.WriteLine($"OC -> {oc.Success} '{oc.Message}': [{Names(ac)}] dropped [{string.Join(" ", ac.Targets.DroppedFixes ?? [])}]");
        Assert.True(oc.Success, oc.Message);

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        Assert.False(cfix.Success, $"the CFIX at a fix OC passed by was accepted: {cfix.Message}");
        Assert.Equal("unable, SUNOL is no longer on our route", cfix.Message);
    }

    /// <summary>
    /// A constrained direct that replaces the route reads the dropped set against its new route: a fix the direct puts back
    /// is no longer dropped, so a later CFIX at it takes the off-route path instead of being refused.
    /// </summary>
    [Fact]
    public void ConstrainedDirect_FixPutBackOnTheRoute_IsNoLongerDropped()
    {
        (SimulationEngine engine, AircraftState ac) = Hussh2();
        Assert.True(engine.SendCommand(ac.Callsign, "DCTF REBAS").Success);
        Assert.True(ac.Targets.HasDropped("NIITE"));
        Assert.True(engine.SendCommand(ac.Callsign, "DCTF NIITE/A050 REBAS").Success);
        _output.WriteLine($"DCTF NIITE/A050 REBAS -> route [{Names(ac)}] dropped [{string.Join(" ", ac.Targets.DroppedFixes ?? [])}]");
        Assert.Empty(ac.Targets.DroppedFixes ?? []);

        Assert.True(engine.SendCommand(ac.Callsign, "FH 270").Success);
        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX NIITE 050");
        _output.WriteLine($"CFIX NIITE 050 -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        Assert.True(cfix.Success, cfix.Message);
    }

    // ---------- helpers ----------

    /// <summary>
    /// The HUSSH2 TIPRE departure at HUSSH at 3,000, its route NIITE REBAS TAMMM TIPRE
    /// (<see cref="ClimbViaTopAltitudeTests"/>'s rig).
    /// </summary>
    private (SimulationEngine Engine, AircraftState Aircraft) Hussh2()
    {
        ClimbViaTopAltitudeTests.Harness harness = ClimbViaTopAltitudeTests.BuildHussh2Harness(_output);
        return (harness.Engine, harness.Aircraft);
    }

    private static void AssertRefusedAsPassed(CommandResult result, string fix)
    {
        Assert.False(result.Success, $"the CFIX at a passed fix was accepted: {result.Message}");
        Assert.Equal($"unable, we're already past {PhraseologyVerbalizer.FixDisplayTextUpper(fix)}", result.Message);
    }

    /// <summary>The vectored B738 sent DCT SUNOL OAK from 15 nm south of SUNOL and flown until it has sequenced SUNOL.</summary>
    private static (SimulationEngine, AircraftState) PastSunolOnARoute()
    {
        (SimulationEngine engine, AircraftState ac) = VectoredEngine(180, 15, 000);
        Assert.True(engine.SendCommand(ac.Callsign, "DCT SUNOL OAK").Success);
        TickUntil(engine, () => !ac.Targets.NavigationRoute.Exists(f => f.Name == Fix), 900);
        Assert.Equal(["OAK"], RouteNames(ac));
        return (engine, ac);
    }

    private static LatLon FixPos(string name)
    {
        (double Lat, double Lon) p = NavigationDatabase.Instance.GetFixPosition(name) ?? throw new InvalidOperationException(name);
        return new LatLon(p.Lat, p.Lon);
    }

    private static string Names(AircraftState ac) => string.Join(" ", ac.Targets.NavigationRoute.Select(f => f.Name));

    private static string[] RouteNames(AircraftState ac) => [.. ac.Targets.NavigationRoute.Select(f => f.Name)];

    private static SimulationEngine NewEngine() =>
        new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "cfix-3172",
                ScenarioName = "cfix 3172",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
                CommandRunDelayMinSeconds = 0,
                CommandRunDelayMaxSeconds = 0,
            },
        };

    /// <summary>An IFR B738 vectored at 10,000 ft with no route, placed distNm from SUNOL on the given true bearing from it.</summary>
    private static (SimulationEngine, AircraftState) VectoredEngine(double bearingFromFix, double distNm, double heading)
    {
        SimulationEngine engine = NewEngine();
        LatLon pos = GeoMath.ProjectPoint(FixPos(Fix), new TrueHeading(bearingFromFix), distNm);
        var ac = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "B738",
            Position = pos,
            TrueHeading = new TrueHeading(heading),
            TrueTrack = new TrueHeading(heading),
            Altitude = 10000,
            IndicatedAirspeed = 250,
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                HasFlightPlan = true,
                Departure = "KLAX",
                Destination = "KOAK",
            },
        };
        ac.Targets.TargetTrueHeading = new TrueHeading(heading);
        ac.Targets.AssignedAltitude = 10000;
        ac.Targets.TargetAltitude = 10000;
        ac.HasMadeInitialContact = true;
        ac.HasControllerAcknowledgedInitialContact = true;
        engine.World.AddAircraft(ac);
        return (engine, ac);
    }

    private static void TickUntil(SimulationEngine engine, Func<bool> done, int maxSeconds)
    {
        for (int t = 0; t < maxSeconds; t++)
        {
            if (done())
            {
                return;
            }

            engine.TickOneSecond();
        }

        Assert.True(done(), $"the condition did not hold within {maxSeconds} s");
    }

    /// <summary>Flies seconds and fails once the aircraft closes on fix by more than 1 nm after opening from it.</summary>
    private static void AssertNeverTurnsBackTo(SimulationEngine engine, AircraftState ac, string fix, int seconds)
    {
        LatLon fixPos = FixPos(fix);
        double farthest = GeoMath.DistanceNm(ac.Position, fixPos);
        for (int t = 1; t <= seconds; t++)
        {
            engine.TickOneSecond();
            double d = GeoMath.DistanceNm(ac.Position, fixPos);
            farthest = Math.Max(farthest, d);
            Assert.True(
                farthest - d < 1.0,
                $"+{t} s: turned back toward {fix}, {d:F1} nm from it after opening to {farthest:F1} nm; route [{Names(ac)}]"
            );
        }
    }

    /// <summary>
    /// The vectored B738 flown past SUNOL, then given a hold at SUNOL, where it turns back to hold: the route sequenced the
    /// fix before the hold started.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) HoldAtSunolAfterSequencingIt()
    {
        (SimulationEngine engine, AircraftState ac) = PastSunolOnARoute();
        Assert.True(ac.Targets.HasSequenced(Fix));
        CommandResult hold = engine.SendCommand(ac.Callsign, "HOLDP SUNOL 184 1M R");
        Assert.True(hold.Success, hold.Message);
        Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);
        return (engine, ac);
    }

    /// <summary>The hold at SUNOL after the route sequenced it, flown to its outbound leg, where the route is empty.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) HoldAtSunolOutbound()
    {
        (SimulationEngine engine, AircraftState ac) = HoldAtSunolAfterSequencingIt();
        TickUntil(engine, () => (ac.Phases?.CurrentPhase is HoldingPatternPhase) && (ac.Targets.NavigationRoute.Count == 0), 1800);
        return (engine, ac);
    }

    private void AssertHoldLeftByThenCfixRefused(string command)
    {
        (SimulationEngine engine, AircraftState ac) = HoldAtSunolOutbound();
        CommandResult exit = engine.SendCommand(ac.Callsign, command);
        _output.WriteLine($"{command} out of the hold -> {exit.Success} '{exit.Message}': [{Names(ac)}]");
        Assert.True(exit.Success, exit.Message);
        Assert.False(ac.Phases?.CurrentPhase is HoldingPatternPhase, $"{command} did not end the hold");

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 after {command} -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        AssertRefusedAsPassed(cfix, Fix);
    }

    private void AssertHoldKeptThenCfixAccepted(string command)
    {
        (SimulationEngine engine, AircraftState ac) = HoldAtSunolOutbound();
        CommandResult kept = engine.SendCommand(ac.Callsign, command);
        _output.WriteLine($"{command} in the hold -> {kept.Success} '{kept.Message}': [{Names(ac)}]");
        Assert.True(kept.Success, kept.Message);
        Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);
        Assert.DoesNotContain(Fix, ac.Targets.SequencedFixes ?? []);

        CommandResult cfix = engine.SendCommand(ac.Callsign, "CFIX SUNOL 060");
        _output.WriteLine($"CFIX SUNOL 060 after {command} -> {cfix.Success} '{cfix.Message}': [{Names(ac)}]");

        Assert.True(cfix.Success, cfix.Message);
    }

    private CommandResult DispatchText(AircraftState ac, string text) =>
        DispatchText(ac, text, TestDispatch.Context(Random.Shared, artccConfig: TestArtccConfig.LoadZoa()));

    private CommandResult DispatchText(AircraftState ac, string text, DispatchContext ctx)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        CommandResult r = CommandDispatcher.DispatchCompound(parsed.Value!, ac, ctx);
        _output.WriteLine($"> {text} -> ok={r.Success} msg='{r.Message}' route=[{Names(ac)}]");
        return r;
    }

    private sealed record Departure(AircraftState Aircraft, PhaseContext Context);

    private static void FlyUntil(Departure departure, Func<bool> done, int maxSeconds)
    {
        for (int t = 0; t < maxSeconds; t++)
        {
            if (done())
            {
                return;
            }

            PhaseRunner.Tick(departure.Aircraft, departure.Context);
            FlightPhysics.Update(departure.Aircraft, 1.0);
        }

        Assert.True(done(), $"the condition did not hold within {maxSeconds} s");
    }

    /// <summary>
    /// COAST9's VM leg holds until a controller vector, so its CF SEGUL leg never starts unaided: replaces the phase with its
    /// own snapshot rewound to the leg ending at <paramref name="fix"/>, entered at the aircraft's position, as
    /// CfixCodedLegWindowTests does.
    /// </summary>
    private static void RewindToLeg(AircraftState ac, string fix)
    {
        PhaseList phases = Assert.IsType<PhaseList>(ac.Phases);
        DepartureProcedurePhase procedure = Assert.IsType<DepartureProcedurePhase>(ac.Phases.CurrentPhase);
        int leg = procedure.Legs.FindIndex(l => l.FixName == fix);
        Assert.True(leg >= 0, $"setup: no coded leg ends at {fix}");
        DepartureProcedurePhaseDto snapshot = Assert.IsType<DepartureProcedurePhaseDto>(procedure.ToSnapshot());
        var rewound = DepartureProcedurePhase.FromSnapshot(
            new DepartureProcedurePhaseDto
            {
                Status = snapshot.Status,
                ElapsedSeconds = snapshot.ElapsedSeconds,
                Requirements = snapshot.Requirements,
                Legs = snapshot.Legs,
                PostRoute = snapshot.PostRoute,
                AssignedAltitude = snapshot.AssignedAltitude,
                CruiseAltitude = snapshot.CruiseAltitude,
                LegIndex = leg,
                Overridden = false,
                LegEntryPosition = ac.Position,
                PreviousSignedCrossTrack = null,
                LegElapsedSeconds = 0,
                ControllerAltitude = snapshot.ControllerAltitude,
            }
        );
        phases.Phases[phases.Phases.IndexOf(procedure)] = rewound;
    }

    private static RunwayInfo Runway(string airport, string end)
    {
        RunwayInfo phys = Assert.IsType<RunwayInfo>(
            NavigationDatabase.Instance.GetRunways(airport).FirstOrDefault(r => (r.Id.End1 == end) || (r.Id.End2 == end))
        );
        bool isEnd2 = phys.Id.End2 == end;
        return new RunwayInfo
        {
            AirportId = airport,
            Id = phys.Id,
            Designator = end,
            Lat1 = isEnd2 ? phys.Lat2 : phys.Lat1,
            Lon1 = isEnd2 ? phys.Lon2 : phys.Lon1,
            Elevation1Ft = isEnd2 ? phys.Elevation2Ft : phys.Elevation1Ft,
            TrueHeading1 = isEnd2 ? phys.TrueHeading2 : phys.TrueHeading1,
            Lat2 = isEnd2 ? phys.Lat1 : phys.Lat2,
            Lon2 = isEnd2 ? phys.Lon1 : phys.Lon2,
            Elevation2Ft = isEnd2 ? phys.Elevation1Ft : phys.Elevation2Ft,
            TrueHeading2 = isEnd2 ? phys.TrueHeading1 : phys.TrueHeading2,
            WidthFt = phys.WidthFt,
        };
    }

    /// <summary>A KOAK 30 COAST9 departure under the ZOA config, airborne just past the DER in its initial climb.</summary>
    private static Departure StartCoast9() => StartSid("KOAK", "30", "COAST9 MCKEY LAX COMIX2", "KSAN");

    /// <summary>
    /// A departure off <paramref name="airport"/> <paramref name="runway"/> filed <paramref name="route"/> under the ZOA
    /// config, airborne just past the DER in its initial climb.
    /// </summary>
    private static Departure StartSid(string airport, string runway, string route, string destination)
    {
        RunwayInfo rwy = Runway(airport, runway);
        var ac = new AircraftState
        {
            Callsign = "SWA1822",
            AircraftType = "B738",
            Position = new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude),
            TrueHeading = rwy.TrueHeading,
            Altitude = rwy.ElevationFt,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = airport,
                Destination = destination,
                Route = route,
                Altitude = PlannedAltitude.Ifr(39000),
                FlightRules = "IFR",
            },
            Phases = new PhaseList { AssignedRunway = rwy },
        };
        ArtccConfigRoot zoa = Assert.IsType<ArtccConfigRoot>(TestArtccConfig.LoadZoa());
        DepartureClearanceHandler.StoreSidInitialAltitude(ac, TestDispatch.Context(Random.Shared, artccConfig: zoa), null, isTakeoffClearance: true);
        var holding = new HoldingInPositionPhase();
        ac.Phases.Add(holding);
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        CommandResult cto = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new DefaultDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            NullLogger.Instance
        );
        Assert.True(cto.Success, cto.Message);
        ac.IsOnGround = false;
        ac.Position = GeoMath.ProjectPoint(new LatLon(rwy.EndLatitude, rwy.EndLongitude), rwy.TrueHeading, 0.2);
        ac.TrueHeading = rwy.TrueHeading;
        ac.Altitude = rwy.ElevationFt + 450;
        ac.IndicatedAirspeed = 170;
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategorization.Categorize(ac.AircraftType),
            DeltaSeconds = 1.0,
            Runway = rwy,
            FieldElevation = rwy.ElevationFt,
            Logger = NullLogger.Instance,
        };
        ac.Phases.SkipTo<InitialClimbPhase>(ctx);
        return new Departure(ac, ctx);
    }
}
