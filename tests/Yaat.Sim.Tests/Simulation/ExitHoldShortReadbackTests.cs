using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-4162 (YAAT-4142 P3): <c>HS {runway}</c> with an exit during the rollout and exit is accepted for a runway the exit
/// path crosses; the aircraft pulls up to that runway's near bar and holds there, and the readback appends the hold-short
/// clause. A runway the exit path does not cross is refused with the route refusal.
/// </summary>
public class ExitHoldShortReadbackTests(ITestOutputHelper output)
{
    private const string GateF14 = "/V/ GATE F14, 28R";

    [Theory]
    [InlineData("EXIT 1L, HS 28L")]
    [InlineData("EXIT 1L HS 28L")]
    public void ExitRunway_WithHoldShort_ReadsBackExactAndHoldsAt28LBar(string command)
    {
        if (SpawnSfo28R() is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        (CommandResult result, PilotSpeechText? readback) = Send(spawned, command);
        output.WriteLine($"{command}: success={result.Success} '{result.Message}' readback='{readback?.Terminal}' / '{readback?.Tts}'");
        Assert.True(result.Success, result.Message);
        Assert.NotNull(readback);
        Assert.Equal("Left on runway 1L, hold short of runway 28L", readback.Terminal);
        Assert.StartsWith("left on runway one left, hold short of runway two eight left", readback.Tts, StringComparison.Ordinal);
        AssertHeldAt28LBar(spawned);
    }

    /// <summary>Taxiway exit whose path crosses 28L: "EL D, HS 28L" keeps the exit's wording and appends the clause.</summary>
    [Fact]
    public void ExitLeftTaxiway_WithHoldShort_ReadsBackAndHoldsAt28LBar()
    {
        if (SpawnSfo28R() is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        (CommandResult result, PilotSpeechText? readback) = Send(spawned, "EL D, HS 28L");
        output.WriteLine($"EL D, HS 28L: success={result.Success} '{result.Message}' readback='{readback?.Terminal}' / '{readback?.Tts}'");
        Assert.True(result.Success, result.Message);
        Assert.NotNull(readback);
        Assert.Equal("exit left D, hold short of runway 28L", readback.Terminal);
        Assert.StartsWith("exit left delta, hold short of runway two eight left", readback.Tts, StringComparison.Ordinal);
        AssertHeldAt28LBar(spawned);
    }

    /// <summary>Bare EXIT taxiway form: "EXIT D, HS 28L" keeps "exit D" and appends the hold-short clause.</summary>
    [Fact]
    public void ExitTaxiwayCommand_WithHoldShort_ReadsBackAndHoldsAt28LBar()
    {
        if (SpawnSfo28R() is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        (CommandResult result, PilotSpeechText? readback) = Send(spawned, "EXIT D, HS 28L");
        output.WriteLine($"EXIT D, HS 28L: success={result.Success} '{result.Message}' readback='{readback?.Terminal}' / '{readback?.Tts}'");
        Assert.True(result.Success, result.Message);
        Assert.NotNull(readback);
        Assert.Equal("exit D, hold short of runway 28L", readback.Terminal);
        Assert.StartsWith("exit delta, hold short of runway two eight left", readback.Tts, StringComparison.Ordinal);
        AssertHeldAt28LBar(spawned);
    }

    /// <summary>An HS given alone during the rollout, after the exit is already instructed, is accepted and holds at its bar.</summary>
    [Fact]
    public void HoldShort_AfterExitDuringRollout_IsAcceptedAndHoldsAtBar()
    {
        if (SpawnSfo28R() is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        Assert.True(Send(spawned, "EXIT 1L").Result.Success);
        (CommandResult result, PilotSpeechText? readback) = Send(spawned, "HS 28L");
        output.WriteLine($"HS 28L after EXIT 1L: success={result.Success} '{result.Message}' readback='{readback?.Terminal}' / '{readback?.Tts}'");
        Assert.True(result.Success, result.Message);
        AssertHeldAt28LBar(spawned);
    }

    /// <summary>
    /// HS of a runway the exit path does not cross is refused with the route refusal, and neither the exit nor the hold-short
    /// is stored.
    /// </summary>
    [Theory]
    [InlineData("EXIT 1L, HS 1R", "1R")]
    [InlineData("EXIT D, HS 1L", "1L")]
    [InlineData("EXIT 1L, HS 28R", "28R")]
    public void HoldShortOfRunwayTheExitDoesNotCross_IsRefusedWithRouteWording(string command, string target)
    {
        if (SpawnSfo28R() is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        (CommandResult result, _) = Send(spawned, command);
        output.WriteLine($"{command}: success={result.Success} '{result.Message}'");
        Assert.False(result.Success, $"{command} was accepted");
        Assert.Contains($"No match for HS {target} in taxi route", result.Message ?? "", StringComparison.Ordinal);
        Assert.Null(spawned.Aircraft.Phases?.RequestedExit);
        Assert.IsType<LandingPhase>(spawned.Aircraft.Phases?.CurrentPhase);
    }

    private static (CommandResult Result, PilotSpeechText? Readback) Send(ShortFinalArrival.Spawned spawned, string command)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(command);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        CommandResult result = spawned.Engine.SendCommand(spawned.Aircraft.Callsign, command);
        PilotSpeechText? readback = result.Success
            ? PilotResponder.BuildReadbackAsApplied(parsed.Value!, result, spawned.Aircraft, PilotSpeechContext.Canonical, ActiveRunways.Empty)
            : null;
        return (result, readback);
    }

    private ShortFinalArrival.Spawned? SpawnSfo28R()
    {
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        if (ShortFinalArrival.SpawnClearedToLand("SFO", "28R", "B738", "UAL1", 2.0) is not { } spawned)
        {
            return null;
        }

        spawned.Aircraft.FlightPlan.ReplaceRemarks(GateF14);
        Assert.NotNull(spawned.Engine.Scenario);
        spawned.Engine.Scenario.AutoPullUpToParallel = false;
        return spawned;
    }

    /// <summary>Ticks until the arrival holds at 28L's near bar, clear of 28R, and asserts it stopped there short of the marking.</summary>
    private void AssertHeldAt28LBar(ShortFinalArrival.Spawned spawned)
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
        Assert.Contains("28L", hold.HoldShort.TargetName ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.True(aircraft.GroundSpeed < 0.5, $"still moving at {aircraft.GroundSpeed:F1} kt");

        AirportGroundLayout layout = Layout("SFO");
        GroundNode bar = layout.Nodes[hold.HoldShort.NodeId];
        double halfFt = AircraftLength.ResolveFt(aircraft.AircraftType) / 2.0;
        LatLon nose = GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueHeading, halfFt / GeoMath.FeetPerNm);
        double toBarFt = GeoMath.DistanceNm(nose, bar.Position) * GeoMath.FeetPerNm;
        double from28LFt = SignedCrossTrackFt(aircraft.Position, "28L");
        output.WriteLine($"bar #{bar.Id} rwy={bar.RunwayId} nose {toBarFt:F1} ft from bar; {from28LFt:F0} ft north of 28L centreline");
        Assert.True(bar.RunwayId?.Contains("28L") ?? false, $"held at bar #{bar.Id} of {bar.RunwayId}, not 28L");
        Assert.True(toBarFt <= 30.0, $"nose stopped {toBarFt:F1} ft from 28L's bar");
        Assert.True(from28LFt > 0.0, $"holding {from28LFt:F0} ft from 28L's centreline, not north of it (never crossed 28L)");
    }

    private static double SignedCrossTrackFt(LatLon position, string end)
    {
        RunwayInfo runway = Nav("SFO", end);
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        return GeoMath.SignedCrossTrackDistanceNm(position, threshold, runway.TrueHeading) * GeoMath.FeetPerNm;
    }

    private static AirportGroundLayout Layout(string airport) => Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout(airport));

    private static RunwayInfo Nav(string airport, string runway) => Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway(airport, runway));
}
