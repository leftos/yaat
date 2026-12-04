using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.DctKeepsApproachTestKit;

namespace Yaat.Sim.Tests;

/// <summary>
/// A direct to several fixes records how many the controller typed, so a multi-fix direct on a cleared approach is judged
/// on exactly what was typed, never on the filed route's remainder the parser appends. It keeps the clearance when its last
/// typed fix is a fix of the cleared procedure that a direct to that fix alone would keep and the typed fixes of the procedure
/// come in procedure order: the aircraft flies the typed fixes before it as a lead-in, then the procedure from the last one,
/// with the hold-in-lieu only when that last fix is its fix. A lead-in fix off the procedure does not release a held
/// altitude (AIM 5-4-6.h.1); one of the procedure releases it only when the next typed fix follows it on the procedure route
/// with every fix between on the published path (each leg within 5 degrees of the direct track, each fix within 1 nm). A
/// plain DCT goes only to programmed fixes, so a lead-in off the procedure and the route is sent with DCTF. Fixes out of
/// order, a last fix off the procedure and a constrained DCTF cancel the clearance with the warning.
/// </summary>
public class Yaat3212MultiFixDctTests
{
    private const string FiledRoute = "SNS ZEBED MINCK";

    [Theory]
    [InlineData("DCT")]
    [InlineData("TLDCT")]
    [InlineData("TRDCT")]
    [InlineData("DCTF")]
    public void Parse_TwoTypedFixes_OnTheFiledRoute_CountsTwo(string verb)
    {
        TestVnasData.EnsureInitialized();

        ParsedCommand command = Parsed($"{verb} SNS ZEBED", FiledRoute);

        (List<ResolvedFix> fixes, int typed) = DirectOf(command);
        Assert.Equal(2, typed);
        Assert.Equal(["SNS", "ZEBED"], fixes.Take(2).Select(f => f.Name));
    }

    [Theory]
    [InlineData("DCT")]
    [InlineData("TLDCT")]
    [InlineData("TRDCT")]
    [InlineData("DCTF")]
    public void Parse_OneTypedFix_CountsOneWithTheRemainderAppended(string verb)
    {
        TestVnasData.EnsureInitialized();

        ParsedCommand command = Parsed($"{verb} ZEBED", FiledRoute);

        (List<ResolvedFix> fixes, int typed) = DirectOf(command);
        Assert.Equal(1, typed);
        Assert.Equal(["ZEBED", "MINCK"], fixes.Select(f => f.Name));
    }

    /// <summary>
    /// A queued direct is restored from a snapshot by parsing its text again with the filed route, so the count it restores
    /// with is the typed one, though MINCK is also the filed route's next fix after ZEBED.
    /// </summary>
    [Fact]
    public void QueuedDct_RestoredFromASnapshot_KeepsItsTypedCount()
    {
        LatLon sns = FixPosition("SNS");
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(0),
            Altitude = 5000,
            IndicatedAirspeed = 100,
            Position = GeoMath.ProjectPoint(sns, new TrueHeading(0), 30.0),
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = "KMRY",
                Route = FiledRoute,
            },
        };
        aircraft.Targets.AssignedAltitude = 5000;
        aircraft.Targets.TargetAltitude = 5000;
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        SimulationEngine engine = NewEngine("MRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "FH 360");
        Send(engine, aircraft, "AT SNS DCT ZEBED MINCK");

        AircraftState restored = RoundTrip(aircraft);
        SimulationEngine after = NewEngine("MRY");
        after.World.AddAircraft(restored);
        after.TickOneSecond();

        DirectToCommand direct = Assert.Single(restored.Queue.Blocks.SelectMany(b => b.ParsedCommands ?? []).OfType<DirectToCommand>());
        Assert.Equal(2, direct.TypedFixCount);
        Assert.Equal(["ZEBED", "MINCK"], direct.Fixes.Select(f => f.Name));
    }

    /// <summary>KMRY I10R from a vector: SNS (the SNS transition's first fix) is flown first, then ZEBED and its hold.</summary>
    [Fact]
    public void Dct_ThroughAProcedureFix_ToTheHoldFix_FliesItThenTheHold()
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KMRY", "I10R");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT SNS ZEBED");

        AssertKept(aircraft, cleared);
        AssertAhead(aircraft, "SNS", "ZEBED", "HOLD ZEBED", "MINCK");
        AssertLeadIn(aircraft, keepsHold: false, "SNS");
    }

    /// <summary>KMRY L28L from a vector: GONNA, an enroute fix off the procedure, then CHRLE and its hold.</summary>
    [Fact]
    public void Dct_ThroughAnEnrouteFix_ToTheHoldFix_FliesItThenTheHold()
    {
        AssertOffProcedure("KMRY", "L28L", "GONNA");
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KMRY", "L28L");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCTF GONNA CHRLE");

        AssertKept(aircraft, cleared);
        AssertAhead(aircraft, "GONNA", "CHRLE", "HOLD CHRLE", "YITUD");
        AssertLeadIn(aircraft, keepsHold: true, "GONNA");
    }

    /// <summary>
    /// KSJC L30L from a vector: the direct to ZULUP holds the present altitude, since ZULUP is not the current fix; ZULUP then
    /// HIVAK skips JENES, a step-down on the same course, so the leg from ZULUP stays on the published path and ZULUP
    /// releases the hold (AIM 5-4-6.h.1).
    /// </summary>
    [Fact]
    public void Dct_TwoProcedureFixesOnOneCourse_SkippingAStepDown_ReleasesTheHoldAtTheFirst()
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KSJC", "L30L");
        aircraft.Targets.AssignedAltitude = null;
        double held = Math.Floor(aircraft.Altitude / 100) * 100;
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT ZULUP HIVAK");

        AssertKept(aircraft, cleared);
        AssertAhead(aircraft, "ZULUP", "HIVAK");
        AssertLeadIn(aircraft, keepsHold: false, "ZULUP");
        Assert.Empty(aircraft.Phases.Phases.Skip(aircraft.Phases.CurrentIndex).OfType<HoldingPatternPhase>());
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the direct from the vector did not hold the present altitude");
        Assert.Equal(held, aircraft.Targets.AssignedAltitude);
        TickUntil(engine, aircraft, () => IsFlyingTo(aircraft, "HIVAK"), 1500);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the held altitude was not released at ZULUP, though JENES is on the course");
        Assert.Null(aircraft.Targets.AssignedAltitude);
    }

    /// <summary>
    /// KMRY I10R from a vector: ZEBED then MINCK is the published segment, so ZEBED, though a lead-in with no hold, releases
    /// the held altitude.
    /// </summary>
    [Fact]
    public void Dct_TwoConsecutiveProcedureFixes_FliesTheFirstWithNoHold_AndReleasesThere()
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KMRY", "I10R");
        aircraft.Targets.AssignedAltitude = null;
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT ZEBED MINCK");

        AssertKept(aircraft, cleared);
        AssertAhead(aircraft, "ZEBED", "MINCK");
        AssertLeadIn(aircraft, keepsHold: false, "ZEBED");
        Assert.Empty(aircraft.Phases.Phases.Skip(aircraft.Phases.CurrentIndex).OfType<HoldingPatternPhase>());
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the direct did not hold the present altitude");
        TickUntil(engine, aircraft, () => IsFlyingTo(aircraft, "MINCK"), 1500);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the held altitude was not released at ZEBED");
    }

    /// <summary>
    /// A last typed fix off the procedure cancels even when it is a lead-in fix still ahead: GONNA, flown to after
    /// DCTF GONNA ZEBED, is not a fix of KMRY I10R.
    /// </summary>
    [Fact]
    public void Dct_LastFixOffTheProcedure_OnALeadInAhead_CancelsTheApproach()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        Send(engine, aircraft, "DCTF GONNA ZEBED");
        Assert.True(IsFlyingTo(aircraft, "GONNA"), "fixture: not flying to GONNA");

        Send(engine, aircraft, "DCTF OSI GONNA");

        AssertCancelled(aircraft);
    }

    /// <summary>ZEBED was flown before the hold-in-lieu: a direct through it again cancels, as a direct to it alone does.</summary>
    [Fact]
    public void Dct_ThroughAFlownProcedureFix_CancelsTheApproach()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 2400);

        Send(engine, aircraft, "DCT ZEBED MINCK");

        AssertCancelled(aircraft);
    }

    /// <summary>
    /// KSNS S13 from a vector: SAMES is the FAF and the procedure turn's fix, and the turn is flown first. Every lead-in, off
    /// the procedure (GONNA) or on it (SNS, the SNS transition's fix before SAMES), keeps the present altitude to SAMES, which
    /// releases it; the turn then flies its 3,300 minimum.
    /// </summary>
    [Theory]
    [InlineData("DCTF", "GONNA")]
    [InlineData("DCT", "SNS")]
    public void Dct_ThroughALeadIn_ToTheProcedureTurnFix_HoldsTheAltitudeToTheTurnFix(string verb, string leadIn)
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KSNS", "S13");
        aircraft.Targets.AssignedAltitude = null;
        int held = (int)(Math.Floor(aircraft.Altitude / 100) * 100);
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, $"{verb} {leadIn} SAMES");

        AssertKept(aircraft, cleared);
        AssertAhead(aircraft, leadIn, "PT SAMES");
        AssertLeadIn(aircraft, keepsHold: true, leadIn);
        for (int t = 0; aircraft.Phases.CurrentPhase is not ProcedureTurnPhase; t++)
        {
            Assert.True(t < 1500, $"the lead-in never reached {leadIn}");
            Assert.True(ApproachAltitudeHold.IsHeld(aircraft), $"t={t}: the held {held} was released on the lead-in");
            AssertHolding(aircraft, held, t);
            Assert.True(Math.Abs(aircraft.Altitude - held) <= 50, $"t={t}: at {aircraft.Altitude:F0}, not the held {held}");
            engine.TickOneSecond();
        }

        ProcedureTurnPhase turn = Assert.IsType<ProcedureTurnPhase>(aircraft.Phases.CurrentPhase);
        Assert.Equal("SAMES", turn.FixName);
        AssertHeldToTheTurnFix(engine, aircraft, turn, held);
        AssertReleasedAtTheTurnFix(aircraft, 3300);
    }

    [Theory]
    [InlineData("KMRY", "I10R", "MINCK", "ZEBED")]
    [InlineData("KSJC", "L30L", "HIVAK", "ZULUP")]
    public void Dct_ProcedureFixesOutOfOrder_CancelsTheApproach(string airport, string approachId, string first, string last)
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored(airport, approachId);

        Send(engine, aircraft, $"DCTF {first} {last}");

        AssertCancelled(aircraft);
    }

    [Fact]
    public void Dct_LastFixOffTheProcedure_CancelsTheApproach()
    {
        AssertOffProcedure("KMRY", "I10R", "OSI");
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KMRY", "I10R");

        Send(engine, aircraft, "DCTF ZEBED OSI");

        AssertCancelled(aircraft);
    }

    /// <summary>KSFO I28R from a vector: CHERA, an enroute fix near DUMBA, then DUMBA (a transition's fix), then CEPIN.</summary>
    [Fact]
    public void Dct_EnrouteThenProcedureFixes_FliesThemInOrder()
    {
        AssertOffProcedure("KSFO", "I28R", "CHERA");
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KSFO", "I28R");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCTF CHERA DUMBA CEPIN");

        AssertKept(aircraft, cleared);
        AssertAhead(aircraft, "CHERA", "DUMBA", "CEPIN", "AXMUL");
        AssertLeadIn(aircraft, keepsHold: true, "CHERA");
        PhaseList phases = aircraft.Phases!;
        ApproachNavigationPhase dumba = Assert.IsType<ApproachNavigationPhase>(phases.Phases[phases.CurrentIndex + 1]);
        Assert.False(dumba.KeepsAltitudeHold);
        Assert.Equal(["DUMBA"], dumba.Fixes.Select(f => f.Name));
        Assert.Empty(phases.Phases.Skip(phases.CurrentIndex).OfType<HoldingPatternPhase>());
    }

    [Fact]
    public void Dct_FromTheIntercept_ToTheHoldFixLast_FliesTheHold()
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KMRY", "L28L");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT SNS CHRLE");

        AssertKept(aircraft, cleared);
        AssertAhead(aircraft, "SNS", "CHRLE", "HOLD CHRLE", "YITUD");
        AssertLeadIn(aircraft, keepsHold: false, "SNS");
    }

    [Fact]
    public void Dct_FromTheIntercept_ThroughTheHoldFix_FliesNoHold()
    {
        (SimulationEngine engine, AircraftState aircraft) = Vectored("KMRY", "L28L");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT CHRLE YITUD");

        AssertKept(aircraft, cleared);
        AssertAhead(aircraft, "CHRLE", "YITUD", "RODNE");
        Assert.Empty(aircraft.Phases.Phases.OfType<HoldingPatternPhase>());
    }

    /// <summary>
    /// With no altitude assigned, the present altitude is held through GONNA, off the procedure, and released at ZEBED.
    /// </summary>
    [Fact]
    public void Dct_ThroughAnOffProcedureFix_WithNoAltitudeAssigned_HoldsThePresentAltitudeToTheLastFix()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        aircraft.Targets.AssignedAltitude = null;
        double held = Math.Floor(aircraft.Altitude / 100) * 100;

        Send(engine, aircraft, "DCTF GONNA ZEBED");

        AssertHeldThroughTheLeadIn(engine, aircraft, held);
    }

    [Fact]
    public void Dct_ThroughAnOffProcedureFix_WithAnAltitudeAssigned_HoldsItToTheLastFix()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        Send(engine, aircraft, "CM 040");
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "fixture: the assigned 4,000 is held until established");

        Send(engine, aircraft, "DCTF GONNA ZEBED");

        AssertHeldThroughTheLeadIn(engine, aircraft, 4000);
    }

    /// <summary>
    /// SNS is the current fix of the chain: a direct from it skips nothing before it, so no altitude is held, there or after.
    /// </summary>
    [Fact]
    public void Dct_FromTheCurrentProcedureFix_HoldsNothing()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        aircraft.Targets.AssignedAltitude = null;

        Send(engine, aircraft, "DCT SNS ZEBED");

        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the direct from the current fix held the present altitude");
        Assert.Null(aircraft.Targets.AssignedAltitude);
        TickUntil(engine, aircraft, () => IsFlyingTo(aircraft, "ZEBED"), 1200);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "an altitude was held on the way to ZEBED");
    }

    /// <summary>A direct to ZEBED alone, with SNS ZEBED MINCK filed, is one typed fix: flown to ZEBED with no lead-in.</summary>
    [Fact]
    public void Dct_OneTypedFix_WithTheRemainderFiled_KeepsAsBefore()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT ZEBED");

        AssertKept(aircraft, cleared);
        AssertAhead(aircraft, "ZEBED", "HOLD ZEBED", "MINCK");
    }

    /// <summary>
    /// With SNS ZEBED MINCK filed, DCT SNS ZEBED is two typed fixes, not SNS and the filed remainder: SNS is flown as the
    /// lead-in, then ZEBED.
    /// </summary>
    [Fact]
    public void Dct_TwoTypedFixes_OnTheFiledRoute_FliesTheFirstAsALeadIn()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT SNS ZEBED");

        AssertKept(aircraft, cleared);
        AssertAhead(aircraft, "SNS", "ZEBED", "HOLD ZEBED", "MINCK");
        AssertLeadIn(aircraft, keepsHold: false, "SNS");
    }

    /// <summary>
    /// A plain DCT, TLDCT or TRDCT goes only to programmed fixes: SNS, on the filed route, is one. DCTF overrides that for
    /// GONNA, off the procedure and the route. The turn direction applies to the first fix.
    /// </summary>
    [Theory]
    [InlineData("TLDCT", "SNS", false, TurnDirection.Left)]
    [InlineData("TRDCT", "SNS", false, TurnDirection.Right)]
    [InlineData("DCTF", "GONNA", true, null)]
    public void Variants_ThroughALeadIn_KeepWithTheTurnToTheFirstFix(string verb, string leadIn, bool keepsHold, TurnDirection? turn)
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, $"{verb} {leadIn} ZEBED");

        AssertKept(aircraft, cleared);
        AssertAhead(aircraft, leadIn, "ZEBED", "HOLD ZEBED", "MINCK");
        AssertLeadIn(aircraft, keepsHold, leadIn);
        Assert.Equal(turn, aircraft.Targets.PreferredTurnDirection);
    }

    /// <summary>A plain DCT through GONNA, not programmed, is refused as before, and the approach stands.</summary>
    [Fact]
    public void Dct_ThroughAnUnprogrammedFix_IsRefused()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCT GONNA ZEBED");

        Assert.False(result.Success);
        Assert.Equal("Fix GONNA not programmed — use DCTF to override", result.Message);
        Assert.Same(cleared, aircraft.Phases.ActiveApproach);
        Assert.True(IsFlyingTo(aircraft, "SNS"), "the refused direct changed the approach");
    }

    [Fact]
    public void ConstrainedDctf_ThroughAnEnrouteFix_KeepsTheApproach()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCTF GONNA/A050 ZEBED");

        AssertKept(aircraft, cleared);
        AssertLeadIn(aircraft, keepsHold: true, "GONNA");
        ApproachNavigationPhase leadIn = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases.CurrentPhase);
        Assert.Equal(Atc(CifpAltitudeRestrictionType.AtOrAbove, 5000), leadIn.Fixes[0].Altitude);
        engine.TickOneSecond();
        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
        TickUntil(engine, aircraft, () => IsFlyingTo(aircraft, "ZEBED"), 1500);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the crossed 5,000 was not held from GONNA");
        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 1800);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the held 5,000 was not released at ZEBED");
        Assert.Null(aircraft.Targets.AssignedAltitude);
    }

    [Fact]
    public void OffProcedureLeadIn_RestoredFromASnapshotMidLeadIn_KeepsItsFlagAndTheHold()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        aircraft.Targets.AssignedAltitude = null;
        double held = Math.Floor(aircraft.Altitude / 100) * 100;
        Send(engine, aircraft, "DCTF GONNA ZEBED");
        for (int t = 0; t < 5; t++)
        {
            engine.TickOneSecond();
        }

        AircraftState restored = RoundTrip(aircraft);

        ApproachNavigationPhase leadIn = Assert.IsType<ApproachNavigationPhase>(restored.Phases?.CurrentPhase);
        Assert.True(leadIn.KeepsAltitudeHold);
        Assert.Equal(["GONNA"], leadIn.Fixes.Select(f => f.Name));
        SimulationEngine after = NewEngine("MRY");
        after.World.AddAircraft(restored);
        TickUntil(after, restored, () => IsFlyingTo(restored, "ZEBED"), 1500);
        Assert.True(ApproachAltitudeHold.IsHeld(restored), "the restored lead-in released the held altitude at GONNA");
        Assert.Equal(held, restored.Targets.AssignedAltitude);
    }

    private static void AssertHeldThroughTheLeadIn(SimulationEngine engine, AircraftState aircraft, double held)
    {
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the direct did not hold the altitude");
        AssertLeadIn(aircraft, keepsHold: true, "GONNA");
        TickUntil(engine, aircraft, () => IsFlyingTo(aircraft, "ZEBED"), 1500);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the held altitude was released at GONNA, off the procedure");
        Assert.Equal(held, aircraft.Targets.AssignedAltitude);
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 1800);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the held altitude was not released at ZEBED");
        Assert.Null(aircraft.Targets.AssignedAltitude);
    }

    /// <summary>The fixes and the hold or turn ahead, from the running fix to the final, in the order they are flown.</summary>
    private static List<string> Ahead(AircraftState aircraft)
    {
        var names = new List<string>();
        PhaseList phases = aircraft.Phases!;
        for (int i = phases.CurrentIndex; i < phases.Phases.Count; i++)
        {
            switch (phases.Phases[i])
            {
                case ApproachNavigationPhase nav:
                    names.AddRange(nav.Fixes.Skip((i == phases.CurrentIndex) ? nav.CurrentFixIndex : 0).Select(f => f.Name));
                    break;
                case HoldingPatternPhase hold:
                    names.Add($"HOLD {hold.FixName}");
                    break;
                case ProcedureTurnPhase turn:
                    names.Add($"PT {turn.FixName}");
                    break;
                default:
                    return names;
            }
        }

        return names;
    }

    internal static void AssertAhead(AircraftState aircraft, params string[] expected) =>
        Assert.Equal(expected, Ahead(aircraft).Take(expected.Length));

    /// <summary>The running phase is the lead-in: exactly <paramref name="fixes"/>, keeping a held altitude or not.</summary>
    internal static void AssertLeadIn(AircraftState aircraft, bool keepsHold, params string[] fixes)
    {
        ApproachNavigationPhase nav = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(fixes, nav.Fixes.Select(f => f.Name));
        Assert.Equal(keepsHold, nav.KeepsAltitudeHold);
        Assert.Equal(fixes[0], aircraft.Targets.NavigationRoute[0].Name);
    }

    internal static bool IsFlyingTo(AircraftState aircraft, string fixName) =>
        (aircraft.Phases?.CurrentPhase is ApproachNavigationPhase nav)
        && (nav.CurrentFixIndex < nav.Fixes.Count)
        && (nav.Fixes[nav.CurrentFixIndex].Name == fixName);

    private static void AssertOffProcedure(string airport, string approachId, string fix)
    {
        CifpApproachProcedure procedure = Procedure(airport, approachId);
        IEnumerable<string> fixes = procedure
            .CommonLegs.Concat(procedure.Transitions.Values.SelectMany(t => t.Legs))
            .Concat(procedure.MissedApproachLegs)
            .Select(l => l.FixIdentifier);
        Assert.DoesNotContain(fixes, f => f.Equals(fix, StringComparison.OrdinalIgnoreCase));
    }

    private static CifpApproachProcedure Procedure(string airport, string approachId)
    {
        TestVnasData.EnsureInitialized();
        return Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach(airport, approachId));
    }

    /// <summary>
    /// A C172 inbound to KMRY on SNS ZEBED MINCK with KMRY I10R expected, five miles short of SNS on the ZEBED-SNS course
    /// at 4,000, heading for SNS, cleared CAPP: the SNS transition with the hold-in-lieu at ZEBED.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) ClearedBeforeSns()
    {
        Procedure("KMRY", "I10R");
        LatLon zebed = FixPosition("ZEBED");
        LatLon sns = FixPosition("SNS");
        LatLon position = GeoMath.ProjectPoint(sns, new TrueHeading(GeoMath.BearingTo(zebed, sns)), 5.0);
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, sns)),
            Altitude = 4000,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = "KMRY",
                Route = FiledRoute,
            },
        };
        aircraft.Targets.AssignedAltitude = 4000;
        aircraft.Targets.TargetAltitude = 4000;
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "SNS", Position = sns });
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "ZEBED", Position = zebed });
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "MINCK", Position = FixPosition("MINCK") });
        aircraft.Approach.Expected = "I10R";
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        SimulationEngine engine = NewEngine("MRY");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, "CAPP");
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        Assert.True(IsFlyingTo(aircraft, "SNS"), "fixture: not flying to SNS");
        return (engine, aircraft);
    }

    /// <summary>
    /// A C172 on a vector to intercept <paramref name="approachId"/>'s final approach course, with no route, at 4,000:
    /// fourteen miles outside the final approach fix and six to the left of the course, on a heading 30 degrees right of the
    /// course, given the heading and then a CAPP.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) Vectored(string airport, string approachId)
    {
        CifpApproachProcedure procedure = Procedure(airport, approachId);
        List<CifpLeg> common = [.. procedure.CommonLegs];
        LatLon faf = FixPosition(common.First(l => l.FixRole == CifpFixRole.FAF).FixIdentifier);
        double course = GeoMath.BearingTo(FixPosition(common[0].FixIdentifier), faf);
        LatLon outside = GeoMath.ProjectPoint(faf, new TrueHeading(course + 180), 14.0);
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(course + 30),
            Altitude = 4000,
            IndicatedAirspeed = 100,
            Position = GeoMath.ProjectPoint(outside, new TrueHeading(course - 90), 6.0),
            FlightPlan = new AircraftFlightPlan { Departure = "KPAO", Destination = airport },
        };
        aircraft.Targets.AssignedAltitude = 4000;
        aircraft.Targets.TargetAltitude = 4000;
        aircraft.Approach.Expected = approachId;
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        SimulationEngine engine = NewEngine(airport[1..]);
        engine.World.AddAircraft(aircraft);
        engine.TickOneSecond();
        Send(engine, aircraft, $"FH {Math.Round(aircraft.MagneticHeading.Degrees):000}");
        Send(engine, aircraft, "CAPP");
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        Assert.IsType<InterceptCoursePhase>(aircraft.Phases.CurrentPhase);
        return (engine, aircraft);
    }

    private static ParsedCommand Parsed(string text, string route)
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse(text, route);
        Assert.True(result.IsSuccess, $"'{text}' did not parse");
        return result.Value!;
    }

    private static (List<ResolvedFix> Fixes, int Typed) DirectOf(ParsedCommand command) =>
        command switch
        {
            DirectToCommand d => (d.Fixes, d.TypedFixCount),
            ForceDirectToCommand f => (f.Fixes, f.TypedFixCount),
            TurnLeftDirectToCommand l => (l.Fixes, l.TypedFixCount),
            TurnRightDirectToCommand r => (r.Fixes, r.TypedFixCount),
            _ => throw new Xunit.Sdk.XunitException($"not a direct: {command.GetType().Name}"),
        };
}
