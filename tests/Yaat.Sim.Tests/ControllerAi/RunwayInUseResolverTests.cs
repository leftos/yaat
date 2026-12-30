using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Knowledge;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The generic runway-in-use rule over OAK's real runways: 28R/28L (279.5°/279.4° magnetic, 28L the longer), 12/30
/// (117°/297°, the longest pavement), 15/33 (152°/332°, the shortest).
/// </summary>
public class RunwayInUseResolverTests
{
    private static readonly DateTime ModelDate = MagneticDeclination.EvaluationDateUtc;

    private const string SfoWest = "KSFO 161456Z 28018KT 10SM FEW010 18/11 A2992";
    private const string OakSoutheast = "KOAK 161453Z 12015KT 10SM FEW010 18/11 A2990";

    private readonly ITestOutputHelper _output;

    public RunwayInUseResolverTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    /// <summary>Live weather whose averaged layer is 132 true at 16 gusting 28, with the station mark set or not.</summary>
    private static WeatherProfile Live(bool marked, params string[] metars) => SurfaceWindFieldTests.LiveWeather([.. metars], null, marked);

    private string EndInUse(string airport, WeatherProfile weather)
    {
        IReadOnlyList<RunwayInfo> runways = RunwayOccupancy.AirportRunways(airport);
        foreach (RunwayInfo pavement in runways)
        {
            foreach (string end in new[] { pavement.Id.End1, pavement.Id.End2 })
            {
                double heading = RunwayInUseResolver.MagneticHeadingOf(pavement, end, ModelDate);
                _output.WriteLine($"{airport} {end} magnetic {heading:F3}, {pavement.PavementLengthFt:F0} ft");
            }
        }

        RunwayUseDecision? decision = RunwayInUseResolver.Resolve(airport, null, weather, runways, ModelDate);
        Assert.NotNull(decision);
        _output.WriteLine(decision.Rationale);
        return decision.PrimaryDepartureRunway;
    }

    private static IReadOnlyList<RunwayInfo> Oak => RunwayOccupancy.AirportRunways("OAK");

    private static WeatherProfile Wind(double directionMagnetic, double speedKt) =>
        new() { WindLayers = [new WindLayer { Direction = directionMagnetic, Speed = speedKt }] };

    [Theory]
    [InlineData(300, 12, "30")]
    [InlineData(280, 12, "28R")]
    [InlineData(100, 8, "10L")]
    [InlineData(320, 12, "33")]
    public void WindOfFiveKnotsOrMore_PicksTheEndMostNearlyAlignedWithTheMagneticWind(double direction, double speed, string expected)
    {
        RunwayUseDecision? decision = RunwayInUseResolver.Resolve("OAK", null, Wind(direction, speed), Oak, ModelDate);

        Assert.NotNull(decision);
        Assert.Equal(expected, decision.PrimaryDepartureRunway);
        Assert.Equal([expected], decision.ArrivalRunways);
        Assert.Equal(RunwayUseSource.Generic, decision.Source);
        Assert.Contains("most nearly aligned", decision.Rationale);
    }

    [Fact]
    public void CalmWithNoWeather_PicksTheLongestRunway_EndByDesignator()
    {
        RunwayUseDecision? decision = RunwayInUseResolver.Resolve("OAK", null, null, Oak, ModelDate);

        Assert.NotNull(decision);
        Assert.Equal("12", decision.PrimaryDepartureRunway);
        Assert.Contains("calm", decision.Rationale);
    }

    [Fact]
    public void LightWind_PicksTheLongestRunway_EndTowardTheWind()
    {
        RunwayUseDecision? decision = RunwayInUseResolver.Resolve("OAK", null, Wind(300, 3), Oak, ModelDate);

        Assert.NotNull(decision);
        Assert.Equal("30", decision.PrimaryDepartureRunway);
        Assert.Contains("calm", decision.Rationale);
    }

    [Fact]
    public void VariableWind_IsCalm()
    {
        var weather = new WeatherProfile
        {
            WindLayers =
            [
                new WindLayer
                {
                    Direction = 300,
                    Speed = 3,
                    Variable = true,
                },
            ],
        };

        RunwayUseDecision? decision = RunwayInUseResolver.Resolve("OAK", null, weather, Oak, ModelDate);

        Assert.NotNull(decision);
        Assert.Equal("12", decision.PrimaryDepartureRunway);
    }

    [Fact]
    public void SessionOverride_WinsOverTheWind_WhenItNamesARunwayEnd()
    {
        RunwayUseDecision? decision = RunwayInUseResolver.Resolve("OAK", "30", Wind(100, 8), Oak, ModelDate);

        Assert.NotNull(decision);
        Assert.Equal("30", decision.PrimaryDepartureRunway);
        Assert.Equal(RunwayUseSource.Override, decision.Source);
    }

    [Fact]
    public void SessionOverride_NamingNoRunway_IsIgnored()
    {
        RunwayUseDecision? decision = RunwayInUseResolver.Resolve("OAK", "99", Wind(100, 8), Oak, ModelDate);

        Assert.NotNull(decision);
        Assert.Equal("10L", decision.PrimaryDepartureRunway);
        Assert.Equal(RunwayUseSource.Generic, decision.Source);
    }

    [Fact]
    public void NoRunways_ResolvesToNothing() => Assert.Null(RunwayInUseResolver.Resolve("ZZZZ", "30", Wind(100, 8), [], ModelDate));

    [Theory]
    [InlineData(true, "SFO", "28R")]
    [InlineData(false, "SFO", "10R")]
    [InlineData(true, "OAK", "10L")]
    [InlineData(false, "OAK", "12")]
    public void StationWinds_EachAirportsRunwayInUseFollowsItsOwnReport(bool marked, string airport, string expected) =>
        Assert.Equal(expected, EndInUse(airport, Live(marked, SfoWest, OakSoutheast)));

    [Theory]
    [InlineData(true, "28L")]
    [InlineData(false, "10L")]
    public void StationWinds_AnAirportWithoutAMetarTakesTheNearestStations(bool marked, string expected) =>
        Assert.Equal(expected, EndInUse("HWD", Live(marked, SfoWest, "KOAK 161453Z 28012KT 10SM FEW010 18/11 A2990")));

    [Theory]
    [InlineData("VRB15KT")]
    [InlineData("00000KT")]
    public void StationWinds_AVariableOrCalmReportIsTheCalmRule(string windGroup)
    {
        WeatherProfile weather = Live(true, SfoWest, $"KOAK 161453Z {windGroup} 10SM FEW010 18/11 A2990");

        RunwayUseDecision? decision = RunwayInUseResolver.Resolve("OAK", null, weather, Oak, ModelDate);

        Assert.NotNull(decision);
        Assert.Equal("12", decision.PrimaryDepartureRunway);
        Assert.StartsWith("calm", decision.Rationale);
    }

    [Fact]
    public void State_RechoosesWhenTheAirportsOwnStationVeers_NotWhenAnotherStationDoes()
    {
        ArtccConfigRoot? zoa = TestArtccConfig.LoadZoa();
        if (zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, zoa, 7, [ground]);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        var state = new RunwayInUseState(FacilityOpsDatabase.For);

        RunwayUseDecision? Under(WeatherProfile weather, int second)
        {
            engine.World.Weather = weather;
            AiTickContext context = AiTestFixture.Context(engine, [aircraft], [ground], second, [], new RecordingAiCommandSink());
            return state.For("OAK", context, ground.PositionId);
        }

        const string oakWest = "KOAK 161553Z 28015KT 10SM FEW010 18/11 A2990";
        RunwayUseDecision? before = Under(Live(true, SfoWest, OakSoutheast), 10);
        RunwayUseDecision? veered = Under(Live(true, SfoWest, oakWest), 11);
        RunwayUseDecision? othersVeered = Under(Live(true, "KSFO 161556Z 10018KT 10SM FEW010 18/11 A2992", oakWest), 12);

        Assert.NotNull(before);
        Assert.NotNull(veered);
        Assert.NotEqual(before.DepartureRunways, veered.DepartureRunways);
        Assert.Same(veered, othersVeered);
    }

    [Fact]
    public void State_MemoizesPerAirport_AppliesTheOverrideOnlyToThePrimaryAirport_AndRefreshesOnAWeatherChange()
    {
        ArtccConfigRoot? zoa = TestArtccConfig.LoadZoa();
        if (zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, zoa, 7, [ground]);
        SimScenarioState scenario = engine.Scenario!;
        scenario.ControllerAi = new ControllerAiConfig
        {
            Seed = 7,
            EnabledPositionIds = [ground.PositionId],
            RoleOverrides = AiTestFixture.NoOverrides,
            RunwayInUse = "30",
            RunwayConfigurations = AiTestFixture.NoRunwayConfigurations,
        };
        engine.World.Weather = Wind(100, 8);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        var state = new RunwayInUseState(FacilityOpsDatabase.For);
        AiTickContext context = AiTestFixture.Context(engine, [aircraft], [ground], 10, [], new RecordingAiCommandSink());

        RunwayUseDecision? oak = state.For("OAK", context, ground.PositionId);
        Assert.NotNull(oak);
        Assert.Equal("30", oak.PrimaryDepartureRunway);
        Assert.Equal(RunwayUseSource.Override, oak.Source);
        Assert.Same(oak, state.For("KOAK", context, ground.PositionId));

        // The override is the primary airport's; another airport resolves from the wind.
        RunwayUseDecision? sfo = state.For("SFO", context, ground.PositionId);
        Assert.NotNull(sfo);
        Assert.Equal(RunwayUseSource.Generic, sfo.Source);
        Assert.StartsWith("10", sfo.PrimaryDepartureRunway);

        // A new weather profile re-resolves; the same profile keeps the decision even when the config changed.
        scenario.ControllerAi = new ControllerAiConfig
        {
            Seed = 7,
            EnabledPositionIds = [ground.PositionId],
            RoleOverrides = AiTestFixture.NoOverrides,
            RunwayInUse = null,
            RunwayConfigurations = AiTestFixture.NoRunwayConfigurations,
        };
        Assert.Same(
            oak,
            state.For("OAK", AiTestFixture.Context(engine, [aircraft], [ground], 11, [], new RecordingAiCommandSink()), ground.PositionId)
        );
        engine.World.Weather = Wind(300, 12);
        RunwayUseDecision? windy = state.For(
            "OAK",
            AiTestFixture.Context(engine, [aircraft], [ground], 12, [], new RecordingAiCommandSink()),
            ground.PositionId
        );
        Assert.NotNull(windy);
        // OAK has a knowledge file: 12 kt from 300 is the SOP's west configuration, not the generic single runway.
        Assert.Equal(RunwayUseSource.Knowledge, windy.Source);
        Assert.Equal("SFOW", windy.ConfigurationName);
        Assert.Equal(["28L", "28R", "30"], windy.DepartureRunways);

        state.Clear();
        Assert.NotSame(
            windy,
            state.For("OAK", AiTestFixture.Context(engine, [aircraft], [ground], 13, [], new RecordingAiCommandSink()), ground.PositionId)
        );
    }
}
