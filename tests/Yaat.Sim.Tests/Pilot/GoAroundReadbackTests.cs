using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// The controller's go-around (GA) reads back what it said: a bare GA is "go around" with no pattern or heading, GA MLT/MRT
/// names its traffic side and GA 270 its heading.
/// </summary>
public class GoAroundReadbackTests
{
    private static string Terminal(GoAroundCommand command)
    {
        var aircraft = new AircraftState
        {
            Callsign = "N98W",
            AircraftType = "C172",
            Altitude = 600,
        };
        return PilotResponder.BuildReadback(new CompoundCommand([new ParsedBlock(null, [command])]), aircraft, ActiveRunways.Empty)!.Terminal;
    }

    [Fact]
    public void BareGoAround_ReadsBackGoAroundOnly()
    {
        string terminal = Terminal(new GoAroundCommand(null, null, null, false));

        Assert.Contains("go around", terminal);
        Assert.DoesNotContain("traffic", terminal);
        Assert.DoesNotContain("heading", terminal);
    }

    [Fact]
    public void GoAroundMakeLeftTraffic_ReadsBackLeftTraffic() =>
        Assert.Equal("go around, make left traffic", Terminal(new GoAroundCommand(null, null, PatternDirection.Left, false)));

    [Fact]
    public void GoAroundMakeRightTraffic_ReadsBackRightTraffic() =>
        Assert.Equal("go around, make right traffic", Terminal(new GoAroundCommand(null, null, PatternDirection.Right, false)));

    [Fact]
    public void GoAroundRunwayHeading_ReadsBackRunwayHeading() =>
        Assert.Equal("go around, fly runway heading", Terminal(new GoAroundCommand(null, null, null, true)));

    [Fact]
    public void GoAroundAltitude_ReadsBackClimbAndMaintain() =>
        Assert.Equal("go around, climb and maintain 3000", Terminal(new GoAroundCommand(null, 3000, null, false)));

    [Fact]
    public void GoAroundLeftTrafficHeadingAltitude_ReadsBackEachAfterAComma() =>
        Assert.Equal(
            "go around, make left traffic, fly heading 270, climb and maintain 3000",
            Terminal(new GoAroundCommand(new MagneticHeading(270), 3000, PatternDirection.Left, false))
        );

    [Fact]
    public void GoAroundHeading_ReadsBackHeading()
    {
        string terminal = Terminal(new GoAroundCommand(new MagneticHeading(270), null, null, false));

        Assert.Equal("go around, fly heading 270", terminal);
        Assert.DoesNotContain("traffic", terminal);
    }

    /// <summary>A go-around altitude below 500 ft above the airport: the pilot says the altitude as a readback does and asks for higher.</summary>
    [Fact]
    public void GoAroundAltitudeTooLow_PilotAsksForHigher()
    {
        var aircraft = new AircraftState
        {
            Callsign = "N98W",
            AircraftType = "C172",
            Altitude = 600,
        };

        PilotSpeechText unable = PilotResponder.BuildUnableGoAroundTooLow(aircraft, 300);

        Assert.Equal($"unable, {PhraseologyVerbalizer.CompactAltitude(300)} is too low for the go-around, request higher.", unable.Terminal);
        Assert.EndsWith($", unable, {PhraseologyVerbalizer.AltitudeWords(300)} is too low for the go-around, request higher.", unable.Tts);
    }
}
