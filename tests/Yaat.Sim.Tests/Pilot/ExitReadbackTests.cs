using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// Pilot readbacks for runway-exit instructions, end to end through <see cref="PilotResponder"/>.
/// 7110.65 §3-7-2.a gives the controller's "EXIT (taxiway)" and §3-10-9 the "TURN LEFT/RIGHT
/// (taxiway)" forms; neither prescribes a pilot readback, so the pilot mirrors the instruction it
/// was given — "exit W3", "exit left W3" — and never speaks the recognition-only filler words
/// ("when", "if able", "at", "on", "to") the speech-input rules carry.
/// </summary>
public sealed class ExitReadbackTests
{
    public ExitReadbackTests() => TestVnasData.EnsureInitialized();

    private static AircraftState Aircraft()
    {
        return new AircraftState
        {
            Callsign = "N2BP",
            AircraftType = "SR22",
            Position = new LatLon(37.8, -122.2),
            TrueHeading = new TrueHeading(193),
            TrueTrack = new TrueHeading(193),
            Altitude = 13,
            IndicatedAirspeed = 0,
            IsOnGround = true,
        };
    }

    private static PilotSpeechText Readback(string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess);
        PilotSpeechText? result = PilotResponder.BuildReadback(parsed.Value!, Aircraft(), ActiveRunways.Empty);
        Assert.NotNull(result);
        return result!;
    }

    [Fact]
    public void ExitTaxiway_ReadsBackTheMirroredInstruction()
    {
        PilotSpeechText result = Readback("EXIT W3");

        Assert.Contains("exit W3", result.Terminal);
        Assert.DoesNotContain("when", result.Terminal);
        Assert.Contains("exit whiskey three", result.Tts);
    }

    [Fact]
    public void ExitLeft_ReadsBackTheMirroredInstruction()
    {
        PilotSpeechText result = Readback("EL W3");

        Assert.Contains("exit left W3", result.Terminal);
        Assert.DoesNotContain("when", result.Terminal);
        Assert.Contains("exit left whiskey three", result.Tts);
    }

    /// <summary>
    /// A bare EXIT onto a runway crossing the landing runway downfield (YAAT-3043) is read back with the side it takes, which the
    /// controller did not say: an SFO 28R arrival bound for gate F14, on the passenger-terminal side south of 28R, turns left
    /// onto 1L, so "left on runway one left" (terminal "Left on runway 1L").
    /// </summary>
    [Fact]
    public void ExitRunway_ReadsBackTheSideItTakes()
    {
        if (ShortFinalArrival.SpawnClearedToLand("SFO", "28R", "B738", "UAL1", 2.0) is not { } spawned)
        {
            return;
        }

        spawned.Aircraft.FlightPlan.ReplaceRemarks("/V/ GATE F14, 28R");
        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        CommandResult result = spawned.Engine.SendCommand("UAL1", "EXIT 1L");

        Assert.True(result.Success, result.Message);
        HandlerReadback readback = Assert.IsType<HandlerReadback>(result.PilotReadback);
        Assert.Equal("Left on runway 1L", readback.Speech.Terminal);
        Assert.Equal("left on runway one left", readback.Speech.Tts);
    }

    /// <summary>The same exit under EXP reads back "without delay" (7110.65 3-7-2.j).</summary>
    [Fact]
    public void ExitRunwayExpedite_ReadsBackWithoutDelay()
    {
        if (ShortFinalArrival.SpawnClearedToLand("SFO", "28R", "B738", "UAL1", 2.0) is not { } spawned)
        {
            return;
        }

        spawned.Aircraft.FlightPlan.ReplaceRemarks("/V/ GATE F14, 28R");
        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        CommandResult result = spawned.Engine.SendCommand("UAL1", "EXIT 1L EXP");

        Assert.True(result.Success, result.Message);
        HandlerReadback readback = Assert.IsType<HandlerReadback>(result.PilotReadback);
        Assert.Equal("Left on runway 1L, without delay", readback.Speech.Terminal);
        Assert.Equal("left on runway one left, without delay", readback.Speech.Tts);
    }
}
