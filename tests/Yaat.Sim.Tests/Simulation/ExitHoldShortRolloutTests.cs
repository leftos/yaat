using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// <c>HS {runway}</c> during the rollout and exit. An HS with no exit instructed keeps the planned exit;
/// a later EXIT keeps the hold-short; an HS drops a CROSS of the same runway; a runway only the stored rollout taxi route crosses
/// goes to the route's hold-short handling; a taxiway HS keeps its refusal; a restored candidate with a one-node path crosses
/// nothing; a CROSS of a runway on the exit's path up to the held one is accepted, during the exit and on the rollout; and a
/// hold-short alone leaves a rollout CROSS its exit-side bias.
/// </summary>
public class ExitHoldShortRolloutTests(ITestOutputHelper output)
{
    private const string GateF14 = "/V/ GATE F14, 28R";

    /// <summary>
    /// SFO 28R, no exit instructed: an HS of the runway the planned exit crosses (28L) is no exit instruction, so the candidate is
    /// not re-resolved and the exit taken is the planned one, which holds at that runway's bar.
    /// </summary>
    [Fact]
    public void HoldShort_WithNoExitInstructed_KeepsPlannedExitAndHoldsAtItsBar()
    {
        if (Spawn("SFO", "28R", GateF14) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        LandingPhase landing = Assert.IsType<LandingPhase>(spawned.Aircraft.Phases?.CurrentPhase);
        for (int t = 0; (t < 60) && (landing.CandidateExit is null); t++)
        {
            spawned.Engine.TickOneSecond();
        }

        ResolvedExitInfo candidate = Assert.IsType<ResolvedExitInfo>(landing.CandidateExit);
        spawned.Engine.TickOneSecond();
        Assert.Same(candidate, landing.CandidateExit);

        string holdTaxiway = RunwayExitPhase.HoldTaxiwayForPath(candidate.Path, candidate.TaxiwayName);
        string? firstCrossed = AirportGroundLayout.FindRunwayCrossings(candidate.HoldShortNode, candidate.Path[^2], holdTaxiway, "28R")
            is [var first, ..]
            ? first.RunwayId
            : null;
        output.WriteLine($"candidate {candidate.TaxiwayName} side={candidate.Side}; first crossing {firstCrossed}");
        Assert.NotNull(firstCrossed);
        string runwayId = firstCrossed;
        string target = RunwayIdentifier.Parse(runwayId).End1;

        CommandResult result = spawned.Engine.SendCommand("UAL1", $"HS {target}");
        output.WriteLine($"HS {target}: {result.Success} '{result.Message}'");
        Assert.True(result.Success, result.Message);
        Assert.Null(spawned.Aircraft.Phases?.RequestedExit?.Taxiway);
        Assert.Null(spawned.Aircraft.Phases?.RequestedExit?.Side);

        spawned.Engine.TickOneSecond();
        Assert.Same(candidate, landing.CandidateExit);

        RunwayExitPhase exit = TickUntilExitCommitted(spawned);
        Assert.Equal(candidate.TaxiwayName, exit.ExitPathForHoldShort?.Taxiway);
        Assert.Equal(candidate.HoldShortNode.Id, exit.ExitPathForHoldShort?.Bar.Id);
        AssertHeldAtBarOf(spawned, runwayId);
    }

    /// <summary>SFO 28R: "EXIT D", then "HS 28L", then "EXIT 1L": the later exit keeps the hold-short and holds at 28L's bar.</summary>
    [Fact]
    public void LaterExit_KeepsTheHoldShortAnEarlierHsSet()
    {
        if (Spawn("SFO", "28R", GateF14) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        AssertSent(spawned, "EXIT D");
        AssertSent(spawned, "HS 28L");
        AssertSent(spawned, "EXIT 1L");
        Assert.Equal("1L", spawned.Aircraft.Phases?.RequestedExit?.Taxiway);
        Assert.Equal("28L", spawned.Aircraft.Phases?.RequestedExit?.HoldShortRunway);
        AssertHeldAtBarOf(spawned, "10R/28L");
    }

    /// <summary>SFO 28R: "EXIT D", "CROSS 28L", then "HS 28L": the HS drops the pre-cleared crossing and the exit holds at 28L.</summary>
    [Fact]
    public void HoldShort_AfterCrossOfTheSameRunway_HoldsAtItsBar()
    {
        if (Spawn("SFO", "28R", GateF14) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        AssertSent(spawned, "EXIT D");
        AssertSent(spawned, "CROSS 28L");
        Assert.Equal("28L", spawned.Aircraft.Phases?.PreClearedCrossing);
        AssertSent(spawned, "HS 28L");
        Assert.Null(spawned.Aircraft.Phases?.PreClearedCrossing);
        AssertHeldAtBarOf(spawned, "10R/28L");
    }

    /// <summary>
    /// SFO 28R with "TAXI E C 1R" stored on the rollout: the exit (E, north) crosses no runway, the stored route crosses 1L, so
    /// "HS 1L" is taken by the route's own hold-short handling rather than refused.
    /// </summary>
    [Fact]
    public void HoldShort_OfARunwayOnlyTheStoredRouteCrosses_GoesToTheRoute()
    {
        if (Spawn("SFO", "28R", GateF14) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        AssertSent(spawned, "TAXI E C 1R");
        Assert.NotNull(spawned.Aircraft.ActiveOrStoredTaxiRoute);

        CommandResult result = spawned.Engine.SendCommand("UAL1", "HS 1L");
        output.WriteLine($"HS 1L: {result.Success} '{result.Message}'");
        Assert.True(result.Success, result.Message);
        Assert.Contains("1L", result.Message ?? "", StringComparison.Ordinal);
        Assert.Null(spawned.Aircraft.Phases?.RequestedExit?.HoldShortRunway);
    }

    /// <summary>
    /// A taxiway HS on the rollout with no stored taxi route is answered as before HS was taken on the rollout: "No taxi route
    /// assigned", nothing stored.
    /// </summary>
    [Fact]
    public void TaxiwayHoldShort_OnTheRollout_KeepsItsRefusal()
    {
        if (Spawn("SFO", "28R", GateF14) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        CommandResult result = spawned.Engine.SendCommand("UAL1", "HS D");
        output.WriteLine($"HS D: {result.Success} '{result.Message}'");
        Assert.False(result.Success, "HS D was accepted on the rollout");
        Assert.Equal("No taxi route assigned", result.Message);
        Assert.Null(spawned.Aircraft.Phases?.RequestedExit);
        Assert.IsType<LandingPhase>(spawned.Aircraft.Phases?.CurrentPhase);
    }

    /// <summary>A candidate with a one-node path (only a snapshot restore carries one) crosses nothing: HS is refused, no throw.</summary>
    [Fact]
    public void HoldShort_AgainstACandidateWithOnePathNode_IsRefusedWithoutThrowing()
    {
        if (Spawn("SFO", "28R", GateF14) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        LandingPhase landing = Assert.IsType<LandingPhase>(spawned.Aircraft.Phases?.CurrentPhase);
        for (int t = 0; (t < 60) && (landing.CandidateExit is null); t++)
        {
            spawned.Engine.TickOneSecond();
        }

        ResolvedExitInfo candidate = Assert.IsType<ResolvedExitInfo>(landing.CandidateExit);
        var oneNode = new ResolvedExitInfo
        {
            HoldShortNode = candidate.HoldShortNode,
            BranchPointNode = candidate.BranchPointNode,
            TaxiwayName = candidate.TaxiwayName,
            TurnOffSpeed = candidate.TurnOffSpeed,
            Path = [candidate.HoldShortNode],
            SelectionDecelRate = candidate.SelectionDecelRate,
            Side = candidate.Side,
            StopsTailInsideRunwayLine = candidate.StopsTailInsideRunwayLine,
        };
        landing.CandidateExit = oneNode;

        CommandResult result = spawned.Engine.SendCommand("UAL1", "HS 28L");
        output.WriteLine($"HS 28L: {result.Success} '{result.Message}'");
        Assert.False(result.Success, "HS 28L was accepted against a one-node candidate path");
        Assert.Contains("No match for HS 28L in taxi route", result.Message ?? "", StringComparison.Ordinal);
    }

    /// <summary>
    /// SFO 28R: "EXIT D, HS 28L" on the rollout, then a go-around. The go-around ends that exit's hold-short: the stored exit keeps
    /// D but no longer holds short of 28L. An HS given with no exit leaves no preference at all.
    /// </summary>
    [Theory]
    [InlineData("EXIT D, HS 28L", "D")]
    [InlineData("HS 28L", null)]
    public void GoAround_DropsTheRolloutHoldShort(string command, string? keptTaxiway)
    {
        if (Spawn("SFO", "28R", GateF14) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        AssertSent(spawned, command);
        Assert.Equal("28L", spawned.Aircraft.Phases?.RequestedExit?.HoldShortRunway);
        AssertSent(spawned, "GA");

        ExitPreference? kept = spawned.Aircraft.Phases?.RequestedExit;
        output.WriteLine($"after GA: phase={spawned.Aircraft.Phases?.CurrentPhase?.Name} exit={kept?.Taxiway} hs={kept?.HoldShortRunway}");
        Assert.Null(kept?.HoldShortRunway);
        Assert.Equal(keptTaxiway, kept?.Taxiway);
        if (keptTaxiway is null)
        {
            Assert.Null(kept);
        }
    }

    /// <summary>
    /// SFO 28R: a landing that starts with a preference carrying only a hold-short runway (one a go-around used to leave behind)
    /// plans its exit as a landing with none does, keeping the side it infers: that preference is no exit instruction, so the
    /// rollout does not replace the inferred side with no preference at all.
    /// </summary>
    [Fact]
    public void Landing_WithAHoldShortOnlyPreference_KeepsItsInferredSide()
    {
        if (Spawn("SFO", "28R", GateF14) is not { } control || Spawn("SFO", "28R", GateF14) is not { } staged)
        {
            return;
        }

        Assert.NotNull(staged.Aircraft.Phases);
        staged.Aircraft.Phases.RequestedExit = new ExitPreference { HoldShortRunway = "28L" };
        ResolvedExitInfo controlExit = TickUntilCandidate(control);
        ResolvedExitInfo stagedExit = TickUntilCandidate(staged);
        output.WriteLine($"control {controlExit.TaxiwayName} side={controlExit.Side}; staged {stagedExit.TaxiwayName} side={stagedExit.Side}");
        Assert.Equal(controlExit.Side, stagedExit.Side);
        Assert.Equal(controlExit.TaxiwayName, stagedExit.TaxiwayName);
        Assert.Equal(ActivePreferenceSide(control), ActivePreferenceSide(staged));
        Assert.NotNull(ActivePreferenceSide(staged));
    }

    /// <summary>
    /// HNL 08L, "ER E, HS 04R": E leads across 04L and then 04R, so a CROSS of the held runway, the second on the exit's path, is
    /// accepted during the runway exit.
    /// </summary>
    [Fact]
    public void Cross_OfTheHeldSecondRunwayOnTheExitPath_IsAcceptedDuringTheExit()
    {
        if (Spawn("HNL", "08L", null) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        AssertSent(spawned, "ER E, HS 04R");
        TickUntilExitCommitted(spawned);
        AssertSent(spawned, "CROSS 04R");
        Assert.Equal("04R", spawned.Aircraft.Phases?.PreClearedCrossing);
    }

    /// <summary>HNL 08L, "ER E, HS 04L": a CROSS of 04R, past the held runway on E's path, keeps the exit's refusal.</summary>
    [Fact]
    public void Cross_OfARunwayPastTheHeldOne_StaysRefusedDuringTheExit()
    {
        if (Spawn("HNL", "08L", null) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        AssertSent(spawned, "ER E, HS 04L");
        RunwayExitPhase exit = TickUntilExitCommitted(spawned);
        CommandResult result = spawned.Engine.SendCommand("UAL1", "CROSS 04R");
        output.WriteLine($"CROSS 04R: {result.Success} '{result.Message}'");
        Assert.False(result.Success, "CROSS 04R past the held 04L was accepted");
        string display = RunwayIdentifier.ToDisplayDesignator("04R");
        Assert.Equal($"CROSS {display}: exit {exit.HoldTaxiway} does not lead to runway {display}", result.Message);
        Assert.Null(spawned.Aircraft.Phases?.PreClearedCrossing);
    }

    /// <summary>
    /// HNL 08L, "ER E, HS 04L" on the rollout: 04L is no parallel of 08L, but it is the held runway on E's path, so a CROSS of it
    /// is accepted and stored for the exit.
    /// </summary>
    [Fact]
    public void Cross_OfTheHeldNonParallelRunway_IsAcceptedOnTheRollout()
    {
        if (Spawn("HNL", "08L", null) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        AssertSent(spawned, "ER E, HS 04L");
        Assert.IsType<LandingPhase>(spawned.Aircraft.Phases?.CurrentPhase);
        AssertSent(spawned, "CROSS 04L");
        Assert.Equal("04L", spawned.Aircraft.Phases?.PreClearedCrossing);
        Assert.Equal("E", spawned.Aircraft.Phases?.RequestedExit?.Taxiway);
    }

    /// <summary>
    /// SFO 28R, "HS 28L" with no exit, then "CROSS 28L" on the rollout: the hold-short alone names no exit, so the CROSS biases the
    /// exit toward 28L's side (left) as it does with no preference standing.
    /// </summary>
    [Fact]
    public void Cross_WithAHoldShortOnlyPreference_SetsTheExitSideBias()
    {
        if (Spawn("SFO", "28R", GateF14) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        AssertSent(spawned, "HS 28L");
        AssertSent(spawned, "CROSS 28L");
        ExitPreference? preference = spawned.Aircraft.Phases?.RequestedExit;
        Assert.Equal(ExitSide.Left, preference?.Side);
        Assert.Equal("28L", preference?.HoldShortRunway);
        Assert.Same(preference, spawned.Aircraft.Phases?.CrossExitPreference);
        Assert.Equal("28L", spawned.Aircraft.Phases?.PreClearedCrossing);
    }

    /// <summary>The side the landing's active exit preference carries (its inferred side when none was instructed).</summary>
    private static int? ActivePreferenceSide(ShortFinalArrival.Spawned spawned) =>
        Assert.IsType<LandingPhaseDto>(Assert.IsType<LandingPhase>(spawned.Aircraft.Phases?.CurrentPhase).ToSnapshot()).ActivePreferenceSide;

    private static ResolvedExitInfo TickUntilCandidate(ShortFinalArrival.Spawned spawned)
    {
        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        LandingPhase landing = Assert.IsType<LandingPhase>(spawned.Aircraft.Phases?.CurrentPhase);
        for (int t = 0; (t < 60) && (landing.CandidateExit is null); t++)
        {
            spawned.Engine.TickOneSecond();
        }

        return Assert.IsType<ResolvedExitInfo>(landing.CandidateExit);
    }

    private void AssertSent(ShortFinalArrival.Spawned spawned, string command)
    {
        CommandResult result = spawned.Engine.SendCommand("UAL1", command);
        output.WriteLine($"{command}: {result.Success} '{result.Message}'");
        Assert.True(result.Success, $"{command}: {result.Message}");
    }

    private ShortFinalArrival.Spawned? Spawn(string airport, string runway, string? remarks)
    {
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        if (ShortFinalArrival.SpawnClearedToLand(airport, runway, "B738", "UAL1", 2.0) is not { } spawned)
        {
            return null;
        }

        if (remarks is not null)
        {
            spawned.Aircraft.FlightPlan.ReplaceRemarks(remarks);
        }

        Assert.NotNull(spawned.Engine.Scenario);
        spawned.Engine.Scenario.AutoPullUpToParallel = false;
        return spawned;
    }

    private RunwayExitPhase TickUntilExitCommitted(ShortFinalArrival.Spawned spawned)
    {
        for (int t = 1; t <= 300; t++)
        {
            spawned.Engine.TickOneSecond();
            if (spawned.Aircraft.Phases?.CurrentPhase is RunwayExitPhase { ExitPathForHoldShort: not null, HoldTaxiway: not null } exit)
            {
                output.WriteLine($"exit committed t+{t}: {exit.HoldTaxiway}");
                return exit;
            }
        }

        Assert.Fail($"no exit committed; phase {spawned.Aircraft.Phases?.CurrentPhase?.Name}");
        throw new InvalidOperationException();
    }

    /// <summary>Ticks until the arrival holds short of <paramref name="runwayId"/>, stopped, and asserts the bar is that runway's.</summary>
    private void AssertHeldAtBarOf(ShortFinalArrival.Spawned spawned, string runwayId)
    {
        AircraftState aircraft = spawned.Aircraft;
        HoldingShortPhase? hold = null;
        for (int t = 1; (t <= 600) && (aircraft.GroundSpeed >= 0.5 || hold is null); t++)
        {
            spawned.Engine.TickOneSecond();
            hold = aircraft.Phases?.CurrentPhase as HoldingShortPhase;
            if (aircraft.Phases?.CurrentPhase is HoldingAfterExitPhase)
            {
                break;
            }
        }

        output.WriteLine($"hold: phase={aircraft.Phases?.CurrentPhase?.Name} gs={aircraft.GroundSpeed:F1} target={hold?.HoldShort.TargetName}");
        Assert.NotNull(hold);
        Assert.True(aircraft.GroundSpeed < 0.5, $"still moving at {aircraft.GroundSpeed:F1} kt");
        var runway = RunwayIdentifier.Parse(runwayId);
        Assert.True(
            RunwayIdentifier.Parse(hold.HoldShort.TargetName ?? "").Overlaps(runway),
            $"held short of {hold.HoldShort.TargetName}, not {runwayId}"
        );
    }
}
