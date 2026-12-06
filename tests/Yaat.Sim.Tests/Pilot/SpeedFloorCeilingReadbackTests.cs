using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// SPD n+ and SPD n- are a speed floor and a speed ceiling, and the pilot reads back the clearance it got: "maintain 250 knots
/// or greater" and "do not exceed 250 knots" (7110.65 5-7-2), never a plain "maintain 250 knots".
/// </summary>
public class SpeedFloorCeilingReadbackTests
{
    private static AircraftState Aircraft() =>
        new()
        {
            Callsign = "N98W",
            AircraftType = "B738",
            Altitude = 5000,
            IndicatedAirspeed = 250,
        };

    private static PilotSpeechText Readback(ParsedCommand command) =>
        PilotResponder.BuildReadback(new CompoundCommand([new ParsedBlock(null, [command])]), Aircraft(), ActiveRunways.Empty)!;

    [Fact]
    public void Floor_ReadsBackOrGreater()
    {
        PilotSpeechText readback = Readback(new SpeedCommand(250, SpeedModifier.Floor));

        Assert.StartsWith("maintain 250 knots or greater", readback.Terminal);
        Assert.StartsWith("maintain two five zero knots or greater", readback.Tts);
    }

    [Fact]
    public void Ceiling_ReadsBackDoNotExceed()
    {
        PilotSpeechText readback = Readback(new SpeedCommand(250, SpeedModifier.Ceiling));

        Assert.StartsWith("do not exceed 250 knots", readback.Terminal);
        Assert.StartsWith("do not exceed two five zero knots", readback.Tts);
    }

    [Fact]
    public void PlainSpeed_StillReadsBackMaintain()
    {
        PilotSpeechText readback = Readback(new SpeedCommand(250));

        Assert.StartsWith("maintain 250 knots", readback.Terminal);
        Assert.DoesNotContain("or greater", readback.Terminal);
    }
}
