using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// The typed CTO modifier decides the departure clause and the instructor-facing description: <c>MSO</c>
/// says "straight-out departure", <c>MRH</c> and <c>RH</c> "fly runway heading", whatever the flight rules.
/// </summary>
public class StraightOutReadbackTests
{
    public StraightOutReadbackTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static AircraftState MakeAircraft(bool isVfr)
    {
        var ac = new AircraftState
        {
            Callsign = isVfr ? "N172SP" : "N436MS",
            AircraftType = isVfr ? "C172" : "B738",
            Ground = new AircraftGroundOps(),
        };
        ac.FlightPlan.FlightRules = isVfr ? "VFR" : "IFR";
        ac.Procedure.DepartureRunway = "28R";
        return ac;
    }

    private static ClearedForTakeoffCommand ClearedForTakeoff(string modifier) =>
        Assert.IsType<ClearedForTakeoffCommand>(CommandParser.Parse($"CTO {modifier}").Value);

    private static PilotSpeechText ReadbackOf(string modifier, bool isVfr)
    {
        CompoundCommand compound = new([new ParsedBlock(null, [ClearedForTakeoff(modifier)])]);
        return PilotResponder.BuildReadback(compound, MakeAircraft(isVfr), ActiveRunways.Empty)!;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CtoMso_ReadsBackStraightOutDeparture(bool isVfr)
    {
        PilotSpeechText readback = ReadbackOf("MSO", isVfr);

        Assert.Contains("straight-out departure", readback.Terminal);
        Assert.DoesNotContain("runway heading", readback.Terminal);
        // The spoken form de-hyphenates word-joined hyphens (PilotResponder.NormalizeForTts).
        Assert.Contains("straight out departure", readback.Tts);
        Assert.DoesNotContain("runway heading", readback.Tts);
    }

    [Theory]
    [InlineData("MRH", true)]
    [InlineData("MRH", false)]
    [InlineData("RH", true)]
    [InlineData("RH", false)]
    public void CtoModifierOtherThanMso_ReadsBackFlyRunwayHeading(string modifier, bool isVfr)
    {
        PilotSpeechText readback = ReadbackOf(modifier, isVfr);

        Assert.Contains("fly runway heading", readback.Terminal);
        Assert.Contains("fly runway heading", readback.Tts);
        Assert.DoesNotContain("straight-out", readback.Terminal);
    }

    [Fact]
    public void CommandDescription_Mso_SaysStraightOutDeparture()
    {
        string described = CommandDescriber.DescribeNatural(ClearedForTakeoff("MSO"));

        Assert.Contains("straight-out departure", described);
        Assert.DoesNotContain("fly runway heading", described);
    }

    [Fact]
    public void CommandDescription_Mrh_KeepsFlyRunwayHeading()
    {
        string described = CommandDescriber.DescribeNatural(ClearedForTakeoff("MRH"));

        Assert.Contains("fly runway heading", described);
        Assert.DoesNotContain("straight-out", described);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StraightOut_SurvivesTheSnapshotRoundTrip(bool straightOut)
    {
        DepartureInstructionDto dto = new RunwayHeadingDeparture { StraightOut = straightOut }.ToSnapshot();
        string json = JsonSerializer.Serialize(dto, RecordingJsonOptions.Default);
        DepartureInstructionDto restoredDto = JsonSerializer.Deserialize<DepartureInstructionDto>(json, RecordingJsonOptions.Default)!;

        RunwayHeadingDeparture restored = Assert.IsType<RunwayHeadingDeparture>(DepartureInstruction.FromSnapshot(restoredDto));

        Assert.Equal(straightOut, restored.StraightOut);
    }
}
