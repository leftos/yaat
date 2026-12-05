using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.DctKeepsApproachTestKit;

namespace Yaat.Sim.Tests;

/// <summary>
/// A direct kept on a cleared approach carries the controller's crossings issued with it, on KMRY ILS 10R via SNS with the
/// hold-in-lieu at ZEBED. A crossing at the direct's fix or a later approach fix stays on that fix (AIM 4-4-10.g); one at
/// an enroute lead-in is flown, then the crossed altitude is held to the first approach fix (7110.65 4-8-1.b.2; AIM
/// 5-4-7.f); a CFIX in the same block is judged on the route after the direct, whatever its order, and one at a fix the
/// direct skips or the aircraft flew is unable (7110.65 4-8-1.h.3; AIM 4-4-10.a).
/// </summary>
public class Yaat3414DctCarriesCrossingsTests
{
    [Fact]
    public void ConstrainedDctf_ToTheHoldFix_KeepsTheApproachAndStampsTheCrossing()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCTF ZEBED/040");

        AssertKept(aircraft, cleared);
        Assert.True(IsFlyingTo(aircraft, "ZEBED"), "not flying to ZEBED");
        Assert.Equal(Atc(CifpAltitudeRestrictionType.At, 4000), FixAhead(aircraft, "ZEBED").Altitude);
    }

    [Fact]
    public void ConstrainedDctf_ThroughTheSnsLeadIn_StampsTheCrossingAtItsOwnDctFix()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCTF SNS ZEBED/040");

        AssertKept(aircraft, cleared);
        Assert.Equal(Atc(CifpAltitudeRestrictionType.At, 4000), FixAhead(aircraft, "ZEBED").Altitude);
        Assert.NotEqual(CifpAltitudeRestrictionSource.Atc, FixAhead(aircraft, "SNS").Altitude?.Source);
    }

    [Fact]
    public void ConstrainedDctf_KeptApproach_RunsNoRevertMachinery()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();

        Send(engine, aircraft, "DCTF ZEBED/040");

        Assert.All(aircraft.Targets.NavigationRoute, t => Assert.Null(t.RevertAltitude));
        Assert.All(aircraft.Targets.NavigationRoute, t => Assert.Null(t.RevertAssignedAltitude));
        Assert.DoesNotContain("SNS", aircraft.Targets.DroppedFixes ?? []);
    }

    [Fact]
    public void ConstrainedDctf_SnapshotRoundTrip_KeepsTheStampedCrossing()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        Send(engine, aircraft, "DCTF ZEBED/040");

        AircraftState restored = RoundTrip(aircraft);

        Assert.True(IsFlyingTo(restored, "ZEBED"), "the restored chain does not fly to ZEBED");
        Assert.Equal(Atc(CifpAltitudeRestrictionType.At, 4000), FixAhead(restored, "ZEBED").Altitude);
    }

    /// <summary>
    /// Rows 1-3: the crossing at the direct's fix is stored on it and met by the fix. ZEBED publishes at or above 3,600 on the
    /// SNS transition, which an "at or below" keeps as the window's floor (AIM 5-4-5.b.1).
    /// </summary>
    [Theory]
    [InlineData("040", CifpAltitudeRestrictionType.At, 4000, null)]
    [InlineData("A040", CifpAltitudeRestrictionType.AtOrAbove, 4000, null)]
    [InlineData("B040", CifpAltitudeRestrictionType.Between, 4000, 3600)]
    public void ConstrainedDctf_AtTheDctFix_IsStampedAndMetByTheFix(string token, CifpAltitudeRestrictionType kind, int feet, int? lower)
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, $"DCTF ZEBED/{token}");

        AssertKept(aircraft, cleared);
        CifpAltitudeRestriction expected = Atc(kind, feet) with { Altitude2Ft = lower };
        Assert.Equal(expected, FixAhead(aircraft, "ZEBED").Altitude);
        double atFix = AltitudeOnLeaving(engine, aircraft, "ZEBED");
        Assert.True(Meets(expected, atFix), $"crossed ZEBED at {atFix:F0}, not {kind} {feet}");
    }

    /// <summary>Rows 9-11: an enroute lead-in's crossing is flown, then the crossed altitude is held to ZEBED.</summary>
    [Theory]
    [InlineData("050", CifpAltitudeRestrictionType.At, 5000, 5000)]
    [InlineData("A050", CifpAltitudeRestrictionType.AtOrAbove, 5000, 5000)]
    [InlineData("A030", CifpAltitudeRestrictionType.AtOrAbove, 3000, 4000)]
    [InlineData("B030", CifpAltitudeRestrictionType.AtOrBelow, 3000, 3000)]
    [InlineData("B050", CifpAltitudeRestrictionType.AtOrBelow, 5000, 4000)]
    public void ConstrainedDctf_ThroughAnEnrouteFix_FliesTheCrossingThenHoldsItToTheFirstApproachFix(
        string token,
        CifpAltitudeRestrictionType kind,
        int feet,
        int flown
    )
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, $"DCTF GONNA/{token} ZEBED");

        AssertKept(aircraft, cleared);
        Assert.Equal(Atc(kind, feet), FixAhead(aircraft, "GONNA").Altitude);
        AssertFliesThenHolds(engine, aircraft, flown);
    }

    /// <summary>Row 12 (D3): the block's crossing at a lead-in on the chain replaces the fix's published altitude.</summary>
    [Theory]
    [InlineData("DCTF SNS/050 ZEBED")]
    [InlineData("DCT SNS ZEBED, CFIX SNS 050")]
    public void Dct_LeadInOnTheChain_WithACfix_KeepsTheCrossingNotTheOldRestriction(string text)
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Assert.NotEqual(CifpAltitudeRestrictionSource.Atc, FixAhead(aircraft, "SNS").Altitude?.Source);

        Send(engine, aircraft, text);

        AssertKept(aircraft, cleared);
        ApproachNavigationPhase leadIn = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases.CurrentPhase);
        Assert.Equal(["SNS"], leadIn.Fixes.Select(f => f.Name));
        Assert.False(leadIn.KeepsAltitudeHold);
        Assert.Equal(Atc(CifpAltitudeRestrictionType.At, 5000), leadIn.Fixes[0].Altitude);
        double atSns = AltitudeOnLeaving(engine, aircraft, "SNS");
        Assert.True(Math.Abs(atSns - 5000) <= 100, $"crossed SNS at {atSns:F0}, not 5,000");
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "an altitude is held past SNS, a fix of the approach");
    }

    /// <summary>
    /// Row 13 (D1): on KSFO ILS 28R cleared via EDDYY, a lead-in at DUMBA, a fix of another transition, with a crossing: it is
    /// flown, then held to CEPIN, the first approach fix.
    /// </summary>
    [Fact]
    public void Dct_LeadInOnAnotherTransition_WithACrossing_HoldsItToTheFirstApproachFix()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBefore("KSFO", "I28R", ["EDDYY", "SIDBY", "CEPIN"], "JAPP I28R");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        Assert.Null(FixAheadOrNull(aircraft, "DUMBA"));

        Send(engine, aircraft, "DCTF DUMBA/060 CEPIN");

        AssertKept(aircraft, cleared);
        ApproachNavigationPhase leadIn = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases.CurrentPhase);
        Assert.Equal(["DUMBA"], leadIn.Fixes.Select(f => f.Name));
        Assert.True(leadIn.KeepsAltitudeHold, "the lead-in DUMBA does not hold the crossed altitude");
        Assert.Equal(Atc(CifpAltitudeRestrictionType.At, 6000), leadIn.Fixes[0].Altitude);
        TickUntil(engine, aircraft, () => IsFlyingTo(aircraft, "CEPIN"), 3600);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the crossed altitude was not held from DUMBA");
        Assert.Equal(6000, aircraft.Targets.AssignedAltitude);
    }

    /// <summary>Row 20: with the present altitude held, the lead-in's crossing is flown, not the held altitude.</summary>
    [Fact]
    public void EnrouteLeadInCrossing_HeldAltitude_IsFlownNotTheHeldPresentAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        aircraft.Targets.AssignedAltitude = null;

        Send(engine, aircraft, "DCTF GONNA/050 ZEBED");
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "fixture: the direct off the procedure holds no altitude");
        engine.TickOneSecond();

        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
    }

    [Fact]
    public void LeadInCrossing_RestoredFromASnapshotMidLeadIn_StillFliesIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        Send(engine, aircraft, "DCTF GONNA/050 ZEBED");
        for (int t = 0; t < 5; t++)
        {
            engine.TickOneSecond();
        }

        AircraftState restored = RoundTrip(aircraft);
        SimulationEngine after = NewEngine("MRY");
        after.World.AddAircraft(restored);
        engine.TickOneSecond();
        after.TickOneSecond();

        PhaseList phases = aircraft.Phases!;
        PhaseList restoredPhases = Assert.IsType<PhaseList>(restored.Phases);
        Assert.Equal(phases.Phases.Select(p => p.GetType()), restoredPhases.Phases.Select(p => p.GetType()));
        Assert.Equal(phases.CurrentIndex, restoredPhases.CurrentIndex);
        ApproachNavigationPhase leadIn = Assert.IsType<ApproachNavigationPhase>(restoredPhases.CurrentPhase);
        Assert.True(leadIn.KeepsAltitudeHold);
        Assert.Equal(Atc(CifpAltitudeRestrictionType.At, 5000), leadIn.Fixes[0].Altitude);
        Assert.Equal(aircraft.Targets.TargetAltitude, restored.Targets.TargetAltitude);
        Assert.Equal(aircraft.Targets.AssignedAltitude, restored.Targets.AssignedAltitude);
        AssertFliesThenHolds(after, restored, 5000);
    }

    /// <summary>
    /// A later maintain that omits an earlier crossing cancels it (AIM 4-4-10.g; 7110.65 4-2-5.b NOTE 1): after a CFIX issued
    /// before the approach clearance and "CM 070", a plain direct through a lead-in that keeps the held altitude holds 7,000
    /// to its last fix, neither flying the earlier crossing at the lead-in nor releasing the hold to it after the lead-in.
    /// </summary>
    [Theory]
    [InlineData("CFIX SNS 050", "DCT SNS MINCK", "MINCK")]
    [InlineData("CFIX ZEBED 050", "DCTF GONNA ZEBED", "ZEBED")]
    public void EarlierCfix_ThenCmThenPlainDct_HoldsTheMaintainedAltitudeAtTheLeadIn(string crossing, string direct, string lastFix)
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns(crossing);
        Send(engine, aircraft, "CM 070");

        Send(engine, aircraft, direct);

        ApproachNavigationPhase leadIn = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(leadIn.KeepsAltitudeHold, $"fixture: the lead-in {leadIn.Fixes[0].Name} does not keep the hold");
        AssertHeldUntilFlyingTo(engine, aircraft, lastFix, 7000);
    }

    /// <summary>
    /// Rewind fidelity: a snapshot taken mid-leg after "DCTF GONNA ZEBED, CFIX GONNA 050" restores each fix's crossing
    /// transmission, and the restored aircraft flies the same altitude as the one never restored.
    /// </summary>
    [Fact]
    public void BlockCrossingAtALeadIn_RestoredMidLeg_KeepsItsTransmissionAndFliesTheSame()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        Send(engine, aircraft, "DCTF GONNA ZEBED, CFIX GONNA 050");
        for (int t = 0; t < 5; t++)
        {
            engine.TickOneSecond();
        }

        AircraftState restored = RoundTrip(aircraft);
        SimulationEngine after = NewEngine("MRY");
        after.World.AddAircraft(restored);

        ApproachNavigationPhase leadIn = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.NotNull(leadIn.Fixes[0].CrossingTransmissionId);
        Assert.Equal(CrossingTransmissionIds(aircraft), CrossingTransmissionIds(restored));
        for (int t = 0; t < 60; t++)
        {
            engine.TickOneSecond();
            after.TickOneSecond();
            Assert.Equal(aircraft.Targets.TargetAltitude, restored.Targets.TargetAltitude);
            Assert.True(
                Math.Abs(aircraft.Altitude - restored.Altitude) <= 1,
                $"t={t}: the restored aircraft is at {restored.Altitude:F0}, not {aircraft.Altitude:F0}"
            );
        }
    }

    /// <summary>A CFIX issued before the approach clearance stays on SNS when a later direct flies SNS as a lead-in.</summary>
    [Fact]
    public void Cfix050ThenDctSns_Zebed_KeepsTheSnsCrossing()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns("CFIX SNS 050");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT SNS ZEBED");

        AssertKept(aircraft, cleared);
        ApproachNavigationPhase leadIn = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases.CurrentPhase);
        Assert.Equal(["SNS"], leadIn.Fixes.Select(f => f.Name));
        Assert.Equal(Atc(CifpAltitudeRestrictionType.At, 5000), leadIn.Fixes[0].Altitude);
    }

    [Fact]
    public void Dct_ThenCfixAtTheDctFix_KeepsAndStamps()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT ZEBED, CFIX ZEBED 040");

        AssertKept(aircraft, cleared);
        Assert.True(IsFlyingTo(aircraft, "ZEBED"), "not flying to ZEBED");
        Assert.Equal(Atc(CifpAltitudeRestrictionType.At, 4000), FixAhead(aircraft, "ZEBED").Altitude);
    }

    [Fact]
    public void Cfix_ThenDctAtTheDctFix_KeepsAndStamps()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "CFIX ZEBED 040, DCT ZEBED");

        AssertKept(aircraft, cleared);
        Assert.True(IsFlyingTo(aircraft, "ZEBED"), "not flying to ZEBED");
        Assert.Equal(Atc(CifpAltitudeRestrictionType.At, 4000), FixAhead(aircraft, "ZEBED").Altitude);
    }

    /// <summary>
    /// Row 5: a CFIX at a chain fix past the direct's fix and past the hold is stored on that fix, the window over MINCK's
    /// published at or above 1,700.
    /// </summary>
    [Fact]
    public void Dct_WithACfixAtALaterChainFix_StampsThatFix()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT ZEBED, CFIX MINCK B030");

        AssertKept(aircraft, cleared);
        Assert.Equal(Atc(CifpAltitudeRestrictionType.Between, 3000) with { Altitude2Ft = 1700 }, FixAhead(aircraft, "MINCK").Altitude);
        Assert.NotEqual(CifpAltitudeRestrictionSource.Atc, FixAhead(aircraft, "ZEBED").Altitude?.Source);
    }

    /// <summary>Row 7: a CFIX at the fix the direct skips is unable; the direct keeps the approach.</summary>
    [Fact]
    public void Dct_WithACfixAtASkippedFix_KeepsTheDctAndRefusesTheCrossing()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCT ZEBED, CFIX SNS 050");

        Assert.True(result.Success, result.Message);
        AssertKept(aircraft, cleared);
        Assert.True(IsFlyingTo(aircraft, "ZEBED"), "not flying to ZEBED");
        Assert.Contains($"unable, {PhraseologyVerbalizer.FixDisplayTextUpper("SNS")} is no longer on our route", result.Message);
        Assert.Null(FixAheadOrNull(aircraft, "SNS"));
        Assert.DoesNotContain(aircraft.Targets.NavigationRoute, t => t.Name == "SNS");
    }

    /// <summary>Row 8: a CFIX at a fix already flown is unable; the direct keeps the approach.</summary>
    [Fact]
    public void Dct_WithACfixAtAFlownFix_RefusesAlreadyPast()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;
        TickUntil(engine, aircraft, () => IsFlyingTo(aircraft, "ZEBED"), 900);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCT MINCK, CFIX SNS 050");

        Assert.True(result.Success, result.Message);
        AssertKept(aircraft, cleared);
        Assert.True(IsFlyingTo(aircraft, "MINCK"), "not flying to MINCK");
        Assert.Contains($"unable, we're already past {PhraseologyVerbalizer.FixDisplayTextUpper("SNS")}", result.Message);
    }

    [Fact]
    public void Dct_QueuedWithACfix_StampsWhenItFires()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "AT SNS DCT ZEBED, CFIX ZEBED B040");
        TickUntil(engine, aircraft, () => (aircraft.Phases?.ActiveApproach is null) || !IsFlyingTo(aircraft, "SNS"), 900);

        AssertKept(aircraft, cleared);
        Assert.True(IsFlyingTo(aircraft, "ZEBED"), "not flying to ZEBED");
        Assert.Equal(Atc(CifpAltitudeRestrictionType.Between, 4000) with { Altitude2Ft = 3600 }, FixAhead(aircraft, "ZEBED").Altitude);
    }

    /// <summary>
    /// A queued block is judged when it fires: a direct whose fix is off the procedure (GONNA, not ahead on the approach then)
    /// cancels it as any direct does, and its CFIX is the route's crossing, not the chain's.
    /// </summary>
    [Fact]
    public void QueuedDctOffTheProcedure_CancelsWhenItFires()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        var host = new SpineCapturingHost(engine);

        Send(engine, aircraft, "AT SNS DCTF GONNA, CFIX GONNA 050");
        TickUntil(engine, host, aircraft, () => !IsFlyingTo(aircraft, "SNS"), 900);
        TickUntil(engine, host, aircraft, () => aircraft.Phases?.ActiveApproach is null, 5);

        AssertGone(aircraft);
        Assert.Contains(host.Warnings, w => (w.Callsign == aircraft.Callsign) && w.Warning.Contains("cancelled by", StringComparison.Ordinal));
        NavigationTarget gonna = Assert.Single(aircraft.Targets.NavigationRoute, t => t.Name == "GONNA");
        Assert.Equal(5000, gonna.AltitudeRestriction?.Altitude1Ft);
    }

    /// <summary>
    /// A queued direct to a fix already passed — ZEBED, behind the aircraft once the approach reaches MINCK — cancels when it
    /// fires, as the same direct typed live would.
    /// </summary>
    [Fact]
    public void QueuedDctToAFixAlreadyPassed_CancelsWhenItFires()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        var host = new SpineCapturingHost(engine);

        Send(engine, aircraft, "AT MINCK DCT ZEBED");
        TickUntil(engine, host, aircraft, () => aircraft.Queue.Blocks.All(b => b.IsApplied), 1800);
        TickUntil(engine, host, aircraft, () => aircraft.Phases?.ActiveApproach is null, 5);

        AssertGone(aircraft);
        Assert.Contains(host.Warnings, w => (w.Callsign == aircraft.Callsign) && w.Warning.Contains("cancelled by", StringComparison.Ordinal));
        Assert.Single(aircraft.Targets.NavigationRoute, t => t.Name == "ZEBED");
        Assert.Equal("ZEBED", aircraft.Targets.NavigationRoute[0].Name);
    }

    /// <summary>Row 9 by DCT and CFIX: the CFIX at the enroute lead-in is flown, then held to ZEBED.</summary>
    [Fact]
    public void Dct_WithACfixAtAnEnrouteLeadIn_FliesItThenHolds()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCTF GONNA ZEBED, CFIX GONNA 050");

        AssertKept(aircraft, cleared);
        Assert.Equal(Atc(CifpAltitudeRestrictionType.At, 5000), FixAhead(aircraft, "GONNA").Altitude);
        AssertFliesThenHolds(engine, aircraft, 5000);
    }

    /// <summary>Row 7, the readback: the CFIX at the skipped fix is read back as its unable, in its place after the direct.</summary>
    [Fact]
    public void Dct_WithACfixAtASkippedFix_ReadsBackTheUnableInPlaceOfTheCrossing()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();

        PilotTransmission readback = ReadbackOf(engine, aircraft, "DCT ZEBED, CFIX SNS 050");

        string unable = $"unable, {PhraseologyVerbalizer.FixDisplayTextUpper("SNS")} is no longer on our route";
        Assert.Contains(unable, readback.Text);
        Assert.Contains(unable, readback.SpeechText);
        Assert.True(
            readback.Text.IndexOf("ZEBED", StringComparison.Ordinal) < readback.Text.IndexOf(unable, StringComparison.Ordinal),
            readback.Text
        );
        Assert.DoesNotContain("cross", readback.Text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Row 8, the readback: the CFIX at the flown fix is read back as "already past".</summary>
    [Fact]
    public void Dct_WithACfixAtAFlownFix_ReadsBackAlreadyPast()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        TickUntil(engine, aircraft, () => IsFlyingTo(aircraft, "ZEBED"), 900);

        PilotTransmission readback = ReadbackOf(engine, aircraft, "DCT MINCK, CFIX SNS 050");

        Assert.Contains($"unable, we're already past {PhraseologyVerbalizer.FixDisplayTextUpper("SNS")}", readback.Text);
        Assert.DoesNotContain("cross", readback.Text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The instructor's message echoes the kept crossing after the direct.</summary>
    [Fact]
    public void Dct_ThenCfixAtTheDctFix_EchoesTheCrossingToTheInstructor()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCT ZEBED, CFIX ZEBED 040");

        Assert.True(result.Success, result.Message);
        Assert.Contains($"Cross {PhraseologyVerbalizer.FixDisplayTextUpper("ZEBED")} at {4000:N0}", result.Message);
    }

    /// <summary>
    /// D7: on the final outside the FAF, a direct to the FAF ahead carrying an "at" crossing keeps the approach and the crossing
    /// is held until the FAF (AIM 4-4-10.a; AIM 5-4-7.f).
    /// </summary>
    [Theory]
    [InlineData("DCT MINCK, CFIX MINCK 030")]
    [InlineData("DCTF MINCK/030")]
    public void Dct_OnFinal_WithACfixAtTheFaf_KeepsTheApproachAndHoldsTheCrossingToTheFaf(string text)
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is FinalApproachPhase, 2400);
        LatLon minck = FixPosition("MINCK");
        Assert.True(
            new TrueHeading(GeoMath.BearingTo(aircraft.Position, minck)).AbsAngleTo(aircraft.Phases!.ActiveApproach!.FinalApproachCourse) <= 30,
            "fixture: MINCK is not ahead on the final"
        );
        Assert.False(
            FinalApproachFix.IsInsidePublishedFaf(aircraft, aircraft.Phases.AssignedRunway!, aircraft.Ground.Layout),
            "fixture: already inside the published FAF"
        );
        ApproachClearance cleared = aircraft.Phases.ActiveApproach!;

        Send(engine, aircraft, text);

        AssertKept(aircraft, cleared);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the crossing is not held until the FAF");
        Assert.Equal(3000, aircraft.Targets.AssignedAltitude);
    }

    /// <summary>A crossing speed the type cannot fly is unable for that crossing alone; nothing is written on the fix.</summary>
    [Fact]
    public void Dct_WithACfixSpeedTheTypeCannotFly_RefusesThatCrossing()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        double? assignedBefore = aircraft.Targets.AssignedAltitude;
        bool heldBefore = ApproachAltitudeHold.IsHeld(aircraft);
        Assert.Equal(4000, assignedBefore);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCT ZEBED, CFIX ZEBED 040 250");

        Assert.True(result.Success, result.Message);
        AssertKept(aircraft, cleared);
        Assert.Contains("unable", result.Message, StringComparison.OrdinalIgnoreCase);
        ApproachFix zebed = FixAhead(aircraft, "ZEBED");
        Assert.NotEqual(CifpAltitudeRestrictionSource.Atc, zebed.Altitude?.Source);
        Assert.NotEqual(250, zebed.SpeedKts);
        Assert.Equal(assignedBefore, aircraft.Targets.AssignedAltitude);
        Assert.Equal(heldBefore, ApproachAltitudeHold.IsHeld(aircraft));
    }

    /// <summary>
    /// A crossing speed the type cannot fly is read back in the pilot's words a plain CFIX's refusal gives
    /// (<see cref="PilotResponder.BuildUnableSpeedLimit"/>): the fastest the C172 can fly at 4,000, never the operator's message.
    /// </summary>
    [Fact]
    public void Dct_WithACfixSpeedTheTypeCannotFly_ReadsBackThePilotsUnable()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        int fastest = (int)FlightCommandHandler.FastestNamedKts(Assert.NotNull(AircraftPerformance.MaxOperatingIasKts("C172", aircraft.Altitude)));

        engine.Scenario!.SoloTrainingMode = true;
        aircraft.PendingPilotTransmissions.Clear();

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCT ZEBED, CFIX ZEBED 040 250");

        Assert.True(result.Success, result.Message);
        PilotTransmission readback = Assert.Single(aircraft.PendingPilotTransmissions, p => p.Kind == PilotTransmissionKind.Readback);
        string zebed = PhraseologyVerbalizer.FixDisplayTextUpper("ZEBED");
        string said = $"unable crossing {zebed}, {fastest} knots is the fastest we can do";
        Assert.Contains(said, readback.Text);
        Assert.Contains($"unable crossing {zebed}, {PhraseologyVerbalizer.SpeedWords(fastest)} knots is the fastest we can do", readback.SpeechText);
        Assert.Contains(said, result.Message);
        Assert.DoesNotContain("Unable", readback.Text);
    }

    /// <summary>
    /// Inside the 5 nm final gate (7110.65 §5-7-1.b.4) a crossing speed is unable naming the crossing, in the pilot's reason:
    /// "unable crossing MINCK, we're inside five miles on final", read back and echoed alike.
    /// </summary>
    [Fact]
    public void InsideTheFinalGate_ACrossingSpeed_IsUnableCrossingInsideFiveMiles()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        TickUntil(engine, aircraft, () => FlightCommandHandler.FinalGateRunway(aircraft) is not null, 3600);
        CrossFixCommand cfix = Assert.IsType<CrossFixCommand>(CommandParser.Parse("CFIX MINCK 030 120").Value);
        var crossing = new ApproachDirectCrossings.Crossing("MINCK", Atc(CifpAltitudeRestrictionType.At, 3000), 120, cfix);

        ApproachDirectCrossings.Judged judged = ApproachDirectCrossings.Judge(
            aircraft,
            crossing,
            null,
            TestDispatch.Context(new SerializableRandom(1))
        );

        string said = $"unable crossing {PhraseologyVerbalizer.FixDisplayTextUpper("MINCK")}, we're inside five miles on final";
        ApproachDirectCrossings.Refusal refusal = Assert.IsType<ApproachDirectCrossings.Refusal>(judged.Unable);
        Assert.Equal(said, refusal.Echo);
        Assert.Equal(new PilotSpeechText(said, said), refusal.Speech);
    }

    /// <summary>
    /// A maintain after a direct's block cancels the block's crossing at its lead-in (AIM 4-4-10.g): after "DCTF GONNA ZEBED,
    /// CFIX GONNA 050", a "CM 070" before GONNA holds 7,000 through GONNA to ZEBED.
    /// </summary>
    [Fact]
    public void CmAfterABlockCrossingAtALeadIn_HoldsTheMaintainedAltitudeThroughIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        Send(engine, aircraft, "DCTF GONNA ZEBED, CFIX GONNA 050");

        Send(engine, aircraft, "CM 070");

        Assert.True(IsFlyingTo(aircraft, "GONNA"), "fixture: not flying to GONNA");
        AssertHeldUntilFlyingTo(engine, aircraft, "ZEBED", 7000);
    }

    /// <summary>
    /// A maintain cancels an earlier block's crossing at MINCK: after "DCT ZEBED, CFIX MINCK 050" and "CM 070", a plain
    /// "DCTF GONNA MINCK" holds 7,000 through the lead-in GONNA to MINCK.
    /// </summary>
    [Fact]
    public void CmAfterABlockCrossing_ThenAPlainDctThroughAHeldLeadIn_HoldsTheMaintainedAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        Send(engine, aircraft, "DCT ZEBED, CFIX MINCK 050");
        Send(engine, aircraft, "CM 070");

        Send(engine, aircraft, "DCTF GONNA MINCK");

        ApproachNavigationPhase leadIn = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(leadIn.KeepsAltitudeHold, "fixture: the lead-in GONNA does not keep the hold");
        AssertHeldUntilFlyingTo(engine, aircraft, "MINCK", 7000);
    }

    /// <summary>
    /// A later kept direct clears the mark of an earlier block's crossing: after "DCT ZEBED, CFIX MINCK 050", a plain "DCTF
    /// GONNA MINCK" keeps its held altitude through the lead-in GONNA to MINCK rather than releasing it to the crossing.
    /// </summary>
    [Fact]
    public void ALaterPlainDctThroughAHeldLeadIn_ClearsAnEarlierBlocksCrossingMark()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        Send(engine, aircraft, "DCT ZEBED, CFIX MINCK 050");

        Send(engine, aircraft, "DCTF GONNA MINCK");

        ApproachNavigationPhase leadIn = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(leadIn.KeepsAltitudeHold, "fixture: the lead-in GONNA does not keep the hold");
        int held = (int)Assert.NotNull(aircraft.Targets.AssignedAltitude);
        AssertHeldUntilFlyingTo(engine, aircraft, "MINCK", held);
        Assert.Null(FixAhead(aircraft, "MINCK").CrossingTransmissionId);
        Assert.Equal(Atc(CifpAltitudeRestrictionType.At, 5000), FixAhead(aircraft, "MINCK").Altitude);
    }

    /// <summary>
    /// Row 4: a crossing given in the same transmission as a maintain stands (AIM 4-4-10.g, Example 2): "DCTF GONNA ZEBED, CFIX
    /// GONNA 050, CM 070" keeps the crossing's mark. The crossing is an "at", which is flown at its own altitude whatever the
    /// altitude it is flown from: 5,000 from the assigned 7,000. From GONNA the maintain, 7,000, is held to ZEBED.
    /// </summary>
    [Fact]
    public void ACrossingWithACmInTheSameTransmission_KeepsItsMarkAndIsFlown()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();

        Send(engine, aircraft, "DCTF GONNA ZEBED, CFIX GONNA 050, CM 070");

        Assert.NotNull(FixAhead(aircraft, "GONNA").CrossingTransmissionId);
        Assert.Equal(Atc(CifpAltitudeRestrictionType.At, 5000), FixAhead(aircraft, "GONNA").Altitude);
        Assert.Equal(7000, aircraft.Targets.AssignedAltitude);
        engine.TickOneSecond();
        Assert.Equal(5000, aircraft.Targets.TargetAltitude);
        AssertCrossesThenHolds(engine, aircraft, 5000, 7000);
    }

    /// <summary>
    /// Row 2: a maintain given after a crossing in the crossing's own transmission is held once the crossing is flown (AIM
    /// 4-4-10.g, Example 2): "DCTF GONNA ZEBED, CFIX GONNA 050, DM 040" crosses GONNA at 5,000, then descends to and holds
    /// 4,000 to ZEBED.
    /// </summary>
    [Fact]
    public void ACrossingWithADmAfterItInTheSameTransmission_IsFlownThenTheDmIsHeld()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();

        Send(engine, aircraft, "DCTF GONNA ZEBED, CFIX GONNA 050, DM 040");

        Assert.Equal(Atc(CifpAltitudeRestrictionType.At, 5000), FixAhead(aircraft, "GONNA").Altitude);
        AssertCrossesThenHolds(engine, aircraft, 5000, 4000);
    }

    /// <summary>
    /// Row 3: a maintain given before a crossing in the same transmission is held once the crossing is flown, whatever its
    /// order in the text (AIM 4-4-10.g, Example 2): "DM 040, DCTF GONNA ZEBED, CFIX GONNA 050" crosses GONNA at 5,000, then
    /// holds 4,000 to ZEBED.
    /// </summary>
    [Fact]
    public void ADmBeforeACrossingInTheSameTransmission_IsHeldOnceTheCrossingIsFlown()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();

        Send(engine, aircraft, "DM 040, DCTF GONNA ZEBED, CFIX GONNA 050");

        Assert.NotNull(FixAhead(aircraft, "GONNA").CrossingTransmissionId);
        AssertCrossesThenHolds(engine, aircraft, 5000, 4000);
    }

    /// <summary>
    /// Row 6: a crossing given after a maintain of an earlier transmission is the later instruction: after "CM 070", "DCTF
    /// GONNA ZEBED, CFIX GONNA 050" crosses GONNA at 5,000, then holds 5,000 to ZEBED.
    /// </summary>
    [Fact]
    public void ACmBeforeABlockCrossing_TheCrossingIsFlownThenHeld()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        Send(engine, aircraft, "CM 070");

        Send(engine, aircraft, "DCTF GONNA ZEBED, CFIX GONNA 050");

        AssertCrossesThenHolds(engine, aircraft, 5000, 5000);
    }

    /// <summary>
    /// Row 7: a later plain direct through the same lead-in clears the earlier block's mark there: after "DCTF GONNA ZEBED,
    /// CFIX GONNA 050", "DCTF GONNA MINCK" from the lead-in's own fix GONNA, off the published route, holds the present
    /// altitude (AIM 5-4-7.f), 4,000, where the fixture put the aircraft, through GONNA to MINCK; the 5,000 crossing is not
    /// flown.
    /// </summary>
    [Fact]
    public void ABlockCrossingAtALeadIn_ThenAPlainDctThroughIt_HoldsThePresentAltitude()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        Send(engine, aircraft, "DCTF GONNA ZEBED, CFIX GONNA 050");
        Assert.True(IsFlyingTo(aircraft, "GONNA"), "fixture: not flying to GONNA");

        Send(engine, aircraft, "DCTF GONNA MINCK");

        ApproachNavigationPhase leadIn = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(leadIn.KeepsAltitudeHold, "fixture: the lead-in GONNA does not keep the hold");
        Assert.Null(FixAhead(aircraft, "GONNA").CrossingTransmissionId);
        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the present altitude is not held from GONNA");
        Assert.Equal(4000, aircraft.Targets.AssignedAltitude);
        AssertHeldUntilFlyingTo(engine, aircraft, "MINCK", 4000);
    }

    /// <summary>
    /// Guard for row 7: a plain direct whose first fix is the current fix on the published route, SNS, holds nothing, as
    /// before: with nothing assigned, "DCT SNS ZEBED" leaves the altitude to the published altitudes.
    /// </summary>
    [Fact]
    public void APlainDctFromAPublishedCurrentFix_HoldsNothing()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        aircraft.Targets.AssignedAltitude = null;
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "fixture: an altitude is held before the direct");

        Send(engine, aircraft, "DCT SNS ZEBED");

        ApproachNavigationPhase leadIn = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(["SNS"], leadIn.Fixes.Select(f => f.Name));
        Assert.False(leadIn.KeepsAltitudeHold, "fixture: the lead-in SNS keeps a held altitude");
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the direct from the published current fix holds an altitude");
        Assert.Null(aircraft.Targets.AssignedAltitude);
    }

    /// <summary>
    /// Row 8 (D3): a later block's crossing at the same lead-in replaces the earlier one: after "DCTF GONNA ZEBED, CFIX GONNA
    /// 050", "DCTF GONNA ZEBED, CFIX GONNA 060" crosses GONNA at 6,000, then holds 6,000 to ZEBED.
    /// </summary>
    [Fact]
    public void ALaterBlockCrossingAtTheSameLeadIn_ReplacesTheEarlierOne()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        Send(engine, aircraft, "DCTF GONNA ZEBED, CFIX GONNA 050");

        Send(engine, aircraft, "DCTF GONNA ZEBED, CFIX GONNA 060");

        Assert.Equal(Atc(CifpAltitudeRestrictionType.At, 6000), FixAhead(aircraft, "GONNA").Altitude);
        AssertCrossesThenHolds(engine, aircraft, 6000, 6000);
    }

    /// <summary>
    /// Row 9, rewind fidelity: a snapshot taken mid-leg to GONNA after "DCTF GONNA ZEBED, CFIX GONNA 050, DM 040" restores
    /// the maintain held after the crossing: the restored aircraft crosses GONNA at 5,000, then holds 4,000 to ZEBED.
    /// </summary>
    [Fact]
    public void ACrossingWithADm_RestoredMidLeg_IsFlownThenTheDmIsHeld()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        Send(engine, aircraft, "DCTF GONNA ZEBED, CFIX GONNA 050, DM 040");
        for (int t = 0; t < 5; t++)
        {
            engine.TickOneSecond();
        }

        AircraftState restored = RoundTrip(aircraft);
        SimulationEngine after = NewEngine("MRY");
        after.World.AddAircraft(restored);

        Assert.True(IsFlyingTo(restored, "GONNA"), "fixture: the snapshot was not taken on the leg to GONNA");
        Assert.Equal(CrossingTransmissionIds(aircraft), CrossingTransmissionIds(restored));
        Assert.Equal(4000, FixAhead(aircraft, "GONNA").HoldAfterAltitudeFt);
        Assert.Equal(HoldAfterAltitudes(aircraft), HoldAfterAltitudes(restored));
        AssertCrossesThenHolds(after, restored, 5000, 4000);
    }

    /// <summary>
    /// Row 10: a crossing at the direct's own fix, on a leg that keeps no hold, governs the leg to it over a maintain given
    /// after it in the same transmission (AIM 4-4-10.e): "DCT ZEBED, CFIX ZEBED A040, DM 030" crosses ZEBED at or above 4,000,
    /// never below the published 3,600, and past ZEBED the published approach governs with nothing held.
    /// </summary>
    [Fact]
    public void ADmAfterACrossingAtTheDctFix_IsNotHeldBeforeOrPastIt()
    {
        double atZebed = AssertTheCrossingGovernsTheDctFix("DCT ZEBED, CFIX ZEBED A040, DM 030", "A040", AtOrAbove4000);

        Assert.True(atZebed >= 3900, $"crossed ZEBED at {atZebed:F0}, not at or above 4,000 within the 100 ft Meets allows");
    }

    /// <summary>Row 11: row 10 typed the other way round, "DM 030, DCT ZEBED, CFIX ZEBED A040", flies the same.</summary>
    [Fact]
    public void ADmBeforeACrossingAtTheDctFix_IsNotHeldBeforeOrPastIt()
    {
        double atZebed = AssertTheCrossingGovernsTheDctFix("DM 030, DCT ZEBED, CFIX ZEBED A040", "A040", AtOrAbove4000);

        Assert.True(atZebed >= 3900, $"crossed ZEBED at {atZebed:F0}, not at or above 4,000 within the 100 ft Meets allows");
    }

    /// <summary>
    /// Row 12: "DCT ZEBED, CFIX ZEBED 050, CM 070" climbs to cross ZEBED at 5,000, not to the 7,000 maintain, and past ZEBED
    /// the published approach governs with nothing held.
    /// </summary>
    [Fact]
    public void ACmAfterACrossingAtTheDctFix_IsNotHeldBeforeOrPastIt()
    {
        double atZebed = AssertTheCrossingGovernsTheDctFix("DCT ZEBED, CFIX ZEBED 050, CM 070", "050", At5000);

        Assert.True(Math.Abs(atZebed - 5000) <= 100, $"crossed ZEBED at {atZebed:F0}, not 5,000");
    }

    /// <summary>Row 13: row 12 typed the other way round, "CM 070, DCT ZEBED, CFIX ZEBED 050", flies the same.</summary>
    [Fact]
    public void ACmBeforeACrossingAtTheDctFix_IsNotHeldBeforeOrPastIt()
    {
        double atZebed = AssertTheCrossingGovernsTheDctFix("CM 070, DCT ZEBED, CFIX ZEBED 050", "050", At5000);

        Assert.True(Math.Abs(atZebed - 5000) <= 100, $"crossed ZEBED at {atZebed:F0}, not 5,000");
    }

    /// <summary>
    /// A refused crossing leaves no trace (AIM 4-4-7.c): on KSFO ILS 28R cleared via EDDYY, the lead-in DUMBA of another
    /// transition flies its published segment, and a CFIX there whose speed the type cannot fly does not make it hold.
    /// </summary>
    [Fact]
    public void Dct_WithARefusedCrossingAtALeadIn_DoesNotHoldTheLeadIn()
    {
        (SimulationEngine plain, AircraftState without) = ClearedBefore("KSFO", "I28R", ["EDDYY", "SIDBY", "CEPIN"], "JAPP I28R");
        ApproachClearance plainCleared = without.Phases!.ActiveApproach!;
        Send(plain, without, "DCT DUMBA CEPIN");
        AssertKept(without, plainCleared);
        ApproachNavigationPhase plainLeadIn = Assert.IsType<ApproachNavigationPhase>(without.Phases.CurrentPhase);
        Assert.Equal(["DUMBA"], plainLeadIn.Fixes.Select(f => f.Name));
        Assert.False(plainLeadIn.KeepsAltitudeHold, "fixture: the lead-in DUMBA does not fly its published segment");
        (SimulationEngine engine, AircraftState aircraft) = ClearedBefore("KSFO", "I28R", ["EDDYY", "SIDBY", "CEPIN"], "JAPP I28R");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCT DUMBA CEPIN, CFIX DUMBA 050 400");

        Assert.True(result.Success, result.Message);
        AssertKept(aircraft, cleared);
        Assert.Contains("unable", result.Message, StringComparison.OrdinalIgnoreCase);
        ApproachNavigationPhase leadIn = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases.CurrentPhase);
        Assert.Equal(["DUMBA"], leadIn.Fixes.Select(f => f.Name));
        Assert.False(leadIn.KeepsAltitudeHold, "the refused crossing made the lead-in DUMBA hold");
        Assert.NotEqual(CifpAltitudeRestrictionSource.Atc, leadIn.Fixes[0].Altitude?.Source);
        for (int t = 0; t < 120; t++)
        {
            plain.TickOneSecond();
            engine.TickOneSecond();
            Assert.True(
                Math.Abs(aircraft.Altitude - without.Altitude) <= 1,
                $"t={t}: at {aircraft.Altitude:F0}, not the {without.Altitude:F0} flown without the CFIX"
            );
        }
    }

    /// <summary>
    /// D4: through the GONNA lead-in, which keeps the held altitude, the crossing at the direct's fix ZEBED is flown from the
    /// held altitude, assigned or held present.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConstrainedDctf_ThroughALeadIn_CrossingAtTheDctFix_IsMetFromTheHeldAltitude(bool assigned)
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        if (!assigned)
        {
            aircraft.Targets.AssignedAltitude = null;
        }

        Send(engine, aircraft, "DCTF GONNA ZEBED/038");
        TickUntil(engine, aircraft, () => IsFlyingTo(aircraft, "ZEBED"), 1500);

        double atZebed = AltitudeOnLeaving(engine, aircraft, "ZEBED");
        Assert.True(Math.Abs(atZebed - 3800) <= 100, $"crossed ZEBED at {atZebed:F0}, not 3,800");
    }

    /// <summary>
    /// Row 5 cap: on KSFO ILS 28R via EDDYY (no hold-in-lieu on the way), a crossing at CEPIN, a chain fix past the direct's
    /// SIDBY, above the assigned 5,000 clears it and is met by the fix.
    /// </summary>
    [Fact]
    public void Dct_WithACfixAtALaterChainFix_AboveTheAssignedAltitude_IsMetByThatFix()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBefore("KSFO", "I28R", ["EDDYY", "SIDBY", "CEPIN"], "JAPP I28R");
        ApproachClearance cleared = aircraft.Phases!.ActiveApproach!;

        Send(engine, aircraft, "DCT SIDBY, CFIX CEPIN A060");

        AssertKept(aircraft, cleared);
        Assert.Equal(Atc(CifpAltitudeRestrictionType.AtOrAbove, 6000), FixAhead(aircraft, "CEPIN").Altitude);
        Assert.Null(aircraft.Targets.AssignedAltitude);
        TickUntil(engine, aircraft, () => IsFlyingTo(aircraft, "CEPIN"), 1800);
        double atCepin = AltitudeOnLeaving(engine, aircraft, "CEPIN");
        Assert.True(atCepin >= 5900, $"crossed CEPIN at {atCepin:F0}, below the 6,000 crossing");
    }

    /// <summary>The release-and-clear ruling at the direct's fix: a crossing above the assigned altitude is climbed to.</summary>
    [Fact]
    public void ConstrainedDctf_AtTheDctFix_AboveTheAssignedAltitude_Climbs()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();

        Send(engine, aircraft, "DCTF ZEBED/050");

        Assert.Null(aircraft.Targets.AssignedAltitude);
        double atZebed = AltitudeOnLeaving(engine, aircraft, "ZEBED");
        Assert.True(Math.Abs(atZebed - 5000) <= 100, $"crossed ZEBED at {atZebed:F0}, not 5,000");
    }

    /// <summary>A crossing speed at the direct's fix is flown at once.</summary>
    [Fact]
    public void Dct_WithACfixSpeedAtTheDctFix_FliesIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();

        Send(engine, aircraft, "DCT ZEBED, CFIX ZEBED 040 90");

        Assert.Equal(90, aircraft.Targets.TargetSpeed);
        engine.TickOneSecond();
        Assert.Equal(90, aircraft.Targets.TargetSpeed);
    }

    [Fact]
    public void StampedSpeed_SnapshotRoundTrip_KeepsTheSpeedAndItsType()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        Send(engine, aircraft, "DCT ZEBED, CFIX ZEBED 040 90");

        ApproachFix zebed = FixAhead(RoundTrip(aircraft), "ZEBED");

        Assert.Equal(90, zebed.SpeedKts);
        Assert.Equal(CifpSpeedRestrictionType.AtOrBelow, zebed.SpeedType);
    }

    /// <summary>A CFIX at a fix that was never on the route is "not on our route" (a skipped one is "no longer").</summary>
    [Fact]
    public void Dct_WithACfixAtAFixNeverOnTheRoute_IsNotOnOurRoute()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCT ZEBED, CFIX GONNA 050");

        Assert.True(result.Success, result.Message);
        Assert.Contains($"unable, {PhraseologyVerbalizer.FixDisplayTextUpper("GONNA")} is not on our route", result.Message);
    }

    /// <summary>A crossing whose ceiling is below ZEBED's published 3,600 floor is unable; the published floor stays.</summary>
    [Fact]
    public void Dct_WithACfixBelowThePublishedFloor_IsUnable()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        CifpAltitudeRestriction? published = FixAhead(aircraft, "ZEBED").Altitude;
        Assert.Equal(new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 3600), published);
        double? assignedBefore = aircraft.Targets.AssignedAltitude;
        bool heldBefore = ApproachAltitudeHold.IsHeld(aircraft);
        Assert.Equal(4000, assignedBefore);

        CultureInfo culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        CommandResult result;
        try
        {
            result = engine.SendCommand(aircraft.Callsign, "DCT ZEBED, CFIX ZEBED B030");
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        Assert.True(result.Success, result.Message);
        Assert.Contains($"unable, the minimum altitude at {PhraseologyVerbalizer.FixDisplayTextUpper("ZEBED")} is 3,600", result.Message);
        Assert.Equal(published, FixAhead(aircraft, "ZEBED").Altitude);
        Assert.Equal(assignedBefore, aircraft.Targets.AssignedAltitude);
        Assert.Equal(heldBefore, ApproachAltitudeHold.IsHeld(aircraft));
    }

    /// <summary>An "at or above" under ZEBED's published 3,600 floor keeps the floor.</summary>
    [Fact]
    public void Dct_WithACfixUnderThePublishedFloor_KeepsTheFloor()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();

        Send(engine, aircraft, "DCT ZEBED, CFIX ZEBED A030");

        Assert.Equal(Atc(CifpAltitudeRestrictionType.AtOrAbove, 3600), FixAhead(aircraft, "ZEBED").Altitude);
    }

    /// <summary>
    /// A fix that already carries a controller's crossing no longer shows its published floor (no field keeps it), so a new
    /// crossing there is taken as given.
    /// </summary>
    [Fact]
    public void Dct_WithACfixAtAFixCarryingAControllersCrossing_TakesItAsGiven()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns("CFIX ZEBED A050");
        Assert.Equal(CifpAltitudeRestrictionSource.Atc, FixAhead(aircraft, "ZEBED").Altitude?.Source);

        Send(engine, aircraft, "DCT ZEBED, CFIX ZEBED B030");

        Assert.Equal(Atc(CifpAltitudeRestrictionType.AtOrBelow, 3000), FixAhead(aircraft, "ZEBED").Altitude);
    }

    /// <summary>
    /// On KSFO ILS 28R cleared via EDDYY, the lead-in DUMBA of another transition is a bare fix with no published altitude, so
    /// an "at or below 6,000" there is written as given and flown from the present 5,000.
    /// </summary>
    [Fact]
    public void LeadInOnAnotherTransition_WithNoPublishedFloor_TakesTheCrossingAsGiven()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBefore("KSFO", "I28R", ["EDDYY", "SIDBY", "CEPIN"], "JAPP I28R");

        Send(engine, aircraft, "DCTF DUMBA/B060 CEPIN");

        ApproachNavigationPhase leadIn = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(leadIn.KeepsAltitudeHold);
        Assert.Equal(Atc(CifpAltitudeRestrictionType.AtOrBelow, 6000), leadIn.Fixes[0].Altitude);
        engine.TickOneSecond();
        AssertHolding(aircraft, 5000, 0);
    }

    /// <summary>Sends <paramref name="text"/> in solo training and returns the pilot's queued readback.</summary>
    private static PilotTransmission ReadbackOf(SimulationEngine engine, AircraftState aircraft, string text)
    {
        engine.Scenario!.SoloTrainingMode = true;
        aircraft.PendingPilotTransmissions.Clear();
        CommandResult result = engine.SendCommand(aircraft.Callsign, text);
        Assert.True(result.Success, result.Message);
        return Assert.Single(aircraft.PendingPilotTransmissions, p => p.Kind == PilotTransmissionKind.Readback);
    }

    /// <summary>
    /// The lead-in to GONNA flies <paramref name="flown"/>; from GONNA that altitude is held to ZEBED, which releases it to the
    /// published altitudes.
    /// </summary>
    private static void AssertFliesThenHolds(SimulationEngine engine, AircraftState aircraft, int flown)
    {
        ApproachNavigationPhase leadIn = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(leadIn.KeepsAltitudeHold, "the enroute lead-in does not keep the hold");
        for (int t = 0; IsFlyingTo(aircraft, "GONNA"); t++)
        {
            Assert.True(t < 1500, "GONNA was never reached");
            engine.TickOneSecond();
            if (IsFlyingTo(aircraft, "GONNA"))
            {
                AssertHolding(aircraft, flown, t);
            }
        }

        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), "the crossed altitude was not held from GONNA");
        Assert.Equal(flown, aircraft.Targets.AssignedAltitude);
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 1800);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the held altitude was not released at ZEBED");
        Assert.Null(aircraft.Targets.AssignedAltitude);
    }

    /// <summary>
    /// The lead-in to GONNA flies the crossing at <paramref name="crossed"/>; from GONNA <paramref name="held"/> is assigned
    /// and held on every tick to ZEBED, which releases it to the published altitudes.
    /// </summary>
    private static void AssertCrossesThenHolds(SimulationEngine engine, AircraftState aircraft, int crossed, int held)
    {
        ApproachNavigationPhase leadIn = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(leadIn.KeepsAltitudeHold, "the enroute lead-in does not keep the hold");
        for (int t = 0; IsFlyingTo(aircraft, "GONNA"); t++)
        {
            Assert.True(t < 1500, "GONNA was never reached");
            engine.TickOneSecond();
            if (IsFlyingTo(aircraft, "GONNA"))
            {
                AssertHolding(aircraft, crossed, t);
            }
        }

        AssertHeldUntilFlyingTo(engine, aircraft, "ZEBED", held);
        for (int t = 0; IsFlyingTo(aircraft, "ZEBED"); t++)
        {
            Assert.True(t < 1800, "ZEBED was never reached");
            Assert.True(ApproachAltitudeHold.IsHeld(aircraft), $"t={t}: {held} was not held from GONNA");
            Assert.Equal(held, aircraft.Targets.AssignedAltitude);
            AssertHolding(aircraft, held, t);
            engine.TickOneSecond();
        }

        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is HoldingPatternPhase, 60);
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), "the held altitude was not released at ZEBED");
        Assert.Null(aircraft.Targets.AssignedAltitude);
    }

    private static readonly CifpAltitudeRestriction AtOrAbove4000 = Atc(CifpAltitudeRestrictionType.AtOrAbove, 4000);

    private static readonly CifpAltitudeRestriction At5000 = Atc(CifpAltitudeRestrictionType.At, 5000);

    /// <summary>
    /// <paramref name="text"/>, a direct to ZEBED with a crossing there and a maintain, flies as its twin given the direct and
    /// the crossing alone ("DCT ZEBED, CFIX ZEBED <paramref name="token"/>"): the crossing, written on ZEBED as
    /// <paramref name="crossing"/>, governs the leg to ZEBED with nothing assigned or held and never below the published 3,600,
    /// and for two minutes past ZEBED the published approach governs with nothing assigned or held; on every tick the target
    /// is the twin's and the altitude within a foot of it. Returns the altitude ZEBED is crossed at.
    /// </summary>
    private static double AssertTheCrossingGovernsTheDctFix(string text, string token, CifpAltitudeRestriction crossing)
    {
        (SimulationEngine engine, AircraftState aircraft) = ClearedBeforeSns();
        (SimulationEngine alone, AircraftState twin) = ClearedBeforeSns();

        Send(engine, aircraft, text);
        Send(alone, twin, $"DCT ZEBED, CFIX ZEBED {token}");

        Assert.True(IsFlyingTo(aircraft, "ZEBED"), "not flying to ZEBED");
        Assert.Equal(crossing, FixAhead(aircraft, "ZEBED").Altitude);
        for (int t = 0; IsFlyingTo(aircraft, "ZEBED"); t++)
        {
            Assert.True(t < 1800, "ZEBED was never reached");
            AssertNothingHeld(aircraft, "before ZEBED", t);
            TickBoth(engine, alone);
            AssertFliesAsTheTwin(aircraft, twin, t);
            Assert.True(aircraft.Altitude >= 3600, $"t={t}: at {aircraft.Altitude:F0}, below the published 3,600 at ZEBED");
        }

        double atZebed = aircraft.Altitude;
        Assert.True(Meets(crossing, atZebed), $"crossed ZEBED at {atZebed:F0}, not meeting {crossing.Type} {crossing.Altitude1Ft}");
        for (int t = 0; t < 120; t++)
        {
            AssertNothingHeld(aircraft, "past ZEBED", t);
            TickBoth(engine, alone);
            AssertFliesAsTheTwin(aircraft, twin, t);
        }

        return atZebed;
    }

    private static void AssertNothingHeld(AircraftState aircraft, string where, int t)
    {
        Assert.False(ApproachAltitudeHold.IsHeld(aircraft), $"t={t}: an altitude is held {where}");
        Assert.True(aircraft.Targets.AssignedAltitude is null, $"t={t}: {aircraft.Targets.AssignedAltitude} is assigned {where}");
    }

    private static void TickBoth(SimulationEngine engine, SimulationEngine twin)
    {
        engine.TickOneSecond();
        twin.TickOneSecond();
    }

    private static void AssertFliesAsTheTwin(AircraftState aircraft, AircraftState twin, int t)
    {
        Assert.Equal(twin.Targets.TargetAltitude, aircraft.Targets.TargetAltitude);
        Assert.True(
            Math.Abs(aircraft.Altitude - twin.Altitude) <= 1,
            $"t={t}: at {aircraft.Altitude:F0}, not the {twin.Altitude:F0} flown with the crossing alone"
        );
    }

    /// <summary>Each approach navigation fix's name and the maintain held after its crossing, in chain order.</summary>
    private static List<(string Name, int? HoldAfter)> HoldAfterAltitudes(AircraftState aircraft) =>
        [.. aircraft.Phases!.Phases.OfType<ApproachNavigationPhase>().SelectMany(p => p.Fixes).Select(f => (f.Name, f.HoldAfterAltitudeFt))];

    /// <summary>On every tick until the aircraft flies to <paramref name="fixName"/>, <paramref name="held"/> is assigned and held.</summary>
    private static void AssertHeldUntilFlyingTo(SimulationEngine engine, AircraftState aircraft, string fixName, int held)
    {
        for (int t = 0; !IsFlyingTo(aircraft, fixName); t++)
        {
            Assert.True(t < 1800, $"{fixName} was never flown to");
            Assert.Equal(held, aircraft.Targets.AssignedAltitude);
            AssertHolding(aircraft, held, t);
            engine.TickOneSecond();
        }

        Assert.True(ApproachAltitudeHold.IsHeld(aircraft), $"{held} was not held to {fixName}");
        Assert.Equal(held, aircraft.Targets.AssignedAltitude);
    }

    /// <summary>Flies until the fix is sequenced and returns the altitude there.</summary>
    private static double AltitudeOnLeaving(SimulationEngine engine, AircraftState aircraft, string fixName)
    {
        for (int t = 0; IsFlyingTo(aircraft, fixName); t++)
        {
            Assert.True(t < 1800, $"{fixName} was never reached");
            engine.TickOneSecond();
        }

        return aircraft.Altitude;
    }

    private static bool Meets(CifpAltitudeRestriction crossing, double altitude) =>
        crossing switch
        {
            { Type: CifpAltitudeRestrictionType.AtOrAbove } => altitude >= crossing.Altitude1Ft - 100,
            { Type: CifpAltitudeRestrictionType.AtOrBelow } => altitude <= crossing.Altitude1Ft + 100,
            { Type: CifpAltitudeRestrictionType.Between, Altitude2Ft: { } lower } => (altitude <= crossing.Altitude1Ft + 100)
                && (altitude >= lower - 100),
            _ => Math.Abs(altitude - crossing.Altitude1Ft) <= 100,
        };

    private static ApproachFix FixAhead(AircraftState aircraft, string fixName) => Assert.IsType<ApproachFix>(FixAheadOrNull(aircraft, fixName));

    /// <summary>The first approach fix named <paramref name="fixName"/> on the chain still ahead, or null.</summary>
    private static ApproachFix? FixAheadOrNull(AircraftState aircraft, string fixName)
    {
        PhaseList phases = aircraft.Phases!;
        for (int i = phases.CurrentIndex; i < phases.Phases.Count; i++)
        {
            if (phases.Phases[i] is not ApproachNavigationPhase { IsMissedApproach: false } nav)
            {
                continue;
            }

            int start = (i == phases.CurrentIndex) ? nav.CurrentFixIndex : 0;
            if (nav.Fixes.Skip(start).FirstOrDefault(f => f.Name == fixName) is { } fix)
            {
                return fix;
            }
        }

        return null;
    }

    /// <summary>Each approach navigation fix's name and crossing transmission, in chain order.</summary>
    private static List<(string Name, int? Transmission)> CrossingTransmissionIds(AircraftState aircraft) =>
        [.. aircraft.Phases!.Phases.OfType<ApproachNavigationPhase>().SelectMany(p => p.Fixes).Select(f => (f.Name, f.CrossingTransmissionId))];

    private static bool IsFlyingTo(AircraftState aircraft, string fixName) =>
        (aircraft.Phases?.CurrentPhase is ApproachNavigationPhase nav)
        && (nav.CurrentFixIndex < nav.Fixes.Count)
        && (nav.Fixes[nav.CurrentFixIndex].Name == fixName);

    /// <summary>
    /// A C172 at 5,000 five miles short of the first of <paramref name="route"/> on its inbound course, heading for it with the
    /// fixes as its route and <paramref name="approachId"/> expected at <paramref name="airport"/>, given
    /// <paramref name="clearance"/>.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) ClearedBefore(
        string airport,
        string approachId,
        List<string> route,
        string clearance
    )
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
        Send(engine, aircraft, clearance);
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        return (engine, aircraft);
    }

    /// <summary>
    /// A C172 inbound to KMRY on SNS ZEBED MINCK with KMRY I10R expected, five miles short of SNS on the ZEBED-SNS course
    /// at 4,000, heading for SNS, given <paramref name="before"/> (when any), then cleared CAPP.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) ClearedBeforeSns(string? before = null)
    {
        TestVnasData.EnsureInitialized();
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
                Route = "SNS ZEBED MINCK",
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
        if (before is not null)
        {
            Send(engine, aircraft, before);
        }

        Send(engine, aircraft, "CAPP");
        Assert.NotNull(aircraft.Phases?.ActiveApproach);
        Assert.True(IsFlyingTo(aircraft, "SNS"), "fixture: not flying to SNS");
        return (engine, aircraft);
    }
}
