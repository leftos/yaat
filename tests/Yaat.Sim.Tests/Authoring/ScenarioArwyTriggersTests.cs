using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// <see cref="ScenarioArwyTriggers.Read"/>: the runways a scenario's start-time ARWY triggers set, on real navdata, for the
/// sidecar window's prefill.
/// </summary>
public sealed class ScenarioArwyTriggersTests
{
    public ScenarioArwyTriggersTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void NamedAirport_ReadsItsRunways()
    {
        ScenarioArwyRead read = ReadAtStart("ARWY OAK 28L 28R");

        Assert.Equal(["28L", "28R"], read.ActiveRunways["OAK"]!);
        Assert.Empty(read.Warnings);
    }

    [Fact]
    public void NoAirport_UsesThePrimary() => Assert.Equal(["30"], ReadAtStart("ARWY 30").ActiveRunways["OAK"]!);

    [Fact]
    public void None_IsAnEmptyList() => Assert.Empty(ReadAtStart("ARWY OAK NONE").ActiveRunways["OAK"]!);

    [Fact]
    public void TwoAirports_BothRead()
    {
        ScenarioArwyRead read = ReadAtStart("ARWY OAK 28L 28R", "ARWY SFO 28L 28R");

        Assert.Equal(["28L", "28R"], read.ActiveRunways["OAK"]!);
        Assert.Equal(["28L", "28R"], read.ActiveRunways["SFO"]!);
        Assert.Equal(2, read.ActiveRunways.Count);
    }

    [Fact]
    public void LaterTrigger_ReplacesTheEarlier() => Assert.Equal(["30"], ReadAtStart("ARWY OAK 28L 28R", "ARWY OAK 30").ActiveRunways["OAK"]!);

    [Fact]
    public void LaterTimeOffset_IsIgnored()
    {
        ScenarioArwyRead read = Read(("ARWY OAK 28L 28R", 0), ("ARWY OAK 30", 300));

        Assert.Equal(["28L", "28R"], read.ActiveRunways["OAK"]!);
    }

    [Fact]
    public void NonArwyAndShowForm_IgnoredWithoutWarning()
    {
        ScenarioArwyRead read = ReadAtStart("SQALL", "ARWY OAK");

        Assert.Empty(read.ActiveRunways);
        Assert.Empty(read.Warnings);
    }

    [Fact]
    public void UnknownRunway_SkippedWithAWarning()
    {
        ScenarioArwyRead read = ReadAtStart("ARWY OAK 99X");

        Assert.False(read.ActiveRunways.ContainsKey("OAK"));
        Assert.StartsWith("ARWY trigger 'ARWY OAK 99X':", Assert.Single(read.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void NoTriggers_EmptyMapNoWarnings()
    {
        ScenarioArwyRead read = ReadAtStart();

        Assert.Empty(read.ActiveRunways);
        Assert.Empty(read.Warnings);
    }

    [Fact]
    public void Read_NullTriggersOrNullCommand_ReturnsEmptyWithoutWarnings()
    {
        var noTriggers = new Scenario { PrimaryAirportId = "OAK", InitializationTriggers = null! };
        var nullCommand = new Scenario
        {
            PrimaryAirportId = "OAK",
            InitializationTriggers = [new InitializationTrigger { Command = null! }, new InitializationTrigger { Command = "  " }],
        };

        foreach (Scenario scenario in new[] { noTriggers, nullCommand })
        {
            ScenarioArwyRead read = ScenarioArwyTriggers.Read(scenario, NavigationDatabase.Instance);

            Assert.Empty(read.ActiveRunways);
            Assert.Empty(read.Warnings);
        }
    }

    [Fact]
    public void ArwyNone_RoundTripsThroughWriterAndLoader()
    {
        ScenarioArwyRead read = ReadAtStart("ARWY OAK NONE", "ARWY SFO 28L 28R");
        string root = Path.Combine(Path.GetTempPath(), "yaat-arwy-sidecar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "src", "Yaat.Sim", "Data", "ARTCCs", "ZOA"));
        File.WriteAllText(Path.Combine(root, "yaat.slnx"), "<Solution />");
        try
        {
            var target = new ScenarioSidecarTarget(root, "ZOA", "arwy-none");
            var content = new ScenarioSidecar
            {
                ActiveRunwayTokens = read.ActiveRunways.ToDictionary(e => e.Key, e => (IReadOnlyList<string>)[.. e.Value!], StringComparer.Ordinal),
            };

            Assert.True(ScenarioSidecarWriter.Write(target, content, [], ScenarioFileStamp.Absent).Written);

            ScenarioSidecarFileRead back = ScenarioSidecarLoader.ReadOne(target);
            Assert.Empty(back.Warnings);
            Assert.Empty(back.Sidecar!.ActiveRunwayTokens!["OAK"]);
            Assert.Equal(["28L", "28R"], back.Sidecar.ActiveRunwayTokens["SFO"]);
            Assert.Empty(back.Sidecar.ActiveRunways!.For("OAK"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static ScenarioArwyRead ReadAtStart(params string[] commands) => Read([.. commands.Select(command => (command, 0))]);

    private static ScenarioArwyRead Read(params (string Command, int TimeOffset)[] triggers)
    {
        var scenario = new Scenario
        {
            PrimaryAirportId = "OAK",
            InitializationTriggers = [.. triggers.Select(t => new InitializationTrigger { Command = t.Command, TimeOffset = t.TimeOffset })],
        };
        return ScenarioArwyTriggers.Read(scenario, NavigationDatabase.Instance);
    }
}
