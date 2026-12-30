using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Knowledge;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi.Knowledge;

/// <summary>
/// San Francisco's SOP runway knowledge: the order of preference under the crosswind and tailwind limits and the waiver
/// (1-5, 1-8), and Oakland following San Francisco's east flow.
/// </summary>
public class SfoRunwayKnowledgeTests
{
    /// <summary>Fixed, so that a wind halfway between two runways does not depend on the day the tests run.</summary>
    private static readonly DateTime ModelDate = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public SfoRunwayKnowledgeTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static FacilityOps Sfo => FacilityOpsDatabase.For("SFO") ?? throw new InvalidOperationException("KSFO.json not loaded");

    /// <summary>A null direction is no weather at all.</summary>
    [Theory]
    [InlineData(null, 0, null, false, false, "SFOW")]
    [InlineData(0, 6, null, true, false, "SFOW")]
    [InlineData(0, 14, null, true, false, "SFOW")]
    [InlineData(280, 15, null, false, false, "SFOW")]
    [InlineData(0, 0, null, false, false, "SFOW")]
    [InlineData(100, 9, null, false, false, "SFOW")]
    [InlineData(100, 14, null, false, false, "SFOE")]
    [InlineData(100, 8, 14, false, false, "SFOE")]
    [InlineData(60, 14, null, false, false, "SFOW")]
    [InlineData(80, 20, null, false, false, "10/10")]
    [InlineData(190, 12, null, false, false, "28/28")]
    [InlineData(190, 30, null, false, false, "19/19")]
    [InlineData(10, 30, null, false, false, "01/01")]
    [InlineData(100, 8, null, false, true, "SFOW")]
    [InlineData(190, 7, null, false, true, "SFOW")]
    [InlineData(180, 25, null, false, true, "19/19")]
    [InlineData(280, 20, null, false, true, "28/28")]
    public void TheFirstConfigurationOfTheOrderWithinLimitsIsUsed(int? direction, int knots, int? gust, bool variable, bool wet, string expected)
    {
        (RunwayUseDecision? decision, string? conflict) = Select(Weather(direction, knots, gust, variable, wet));

        Assert.Null(conflict);
        AssertUses(expected, decision);
    }

    /// <summary>
    /// On 150 the 10s are a few hundredths of a degree nearer the wind than the 19s; on 155 the 19s lead, and the two
    /// configurations landing them tie, so the earlier one of the order is taken.
    /// </summary>
    [Theory]
    [InlineData(150, "10/10")]
    [InlineData(155, "SFOE")]
    public void NothingWithinLimits_TakesTheBestLandingHeadwind_AndSaysSo(int direction, string expected)
    {
        (RunwayUseDecision? decision, string? conflict) = Select(Weather(direction, 25, null, false, true));

        AssertUses(expected, decision);
        Assert.NotNull(conflict);
        Assert.Contains(expected, conflict);
        Assert.Contains("15 kt", conflict);
        Assert.Contains("3 kt", conflict);
    }

    /// <summary>Every five degrees: the choice is the first configuration within limits, and a conflict means there is none.</summary>
    [Theory]
    [InlineData(5)]
    [InlineData(12)]
    [InlineData(20)]
    [InlineData(30)]
    public void Walk_NoConfigurationWithinLimitsIsPassedOver(int knots)
    {
        RunwayPreference preference = Sfo.RunwaySelection!.Preference!;
        foreach (bool wet in new[] { false, true })
        {
            for (int direction = 0; direction < 360; direction += 5)
            {
                (RunwayUseDecision? decision, string? conflict) = Select(Weather(direction, knots, null, false, wet));
                SurfaceWind wind = new(direction, knots, null, false);
                string? within = preference.Order.FirstOrDefault(name => Within(preference, name, wind, wet));
                string at = $"{direction:000} at {knots}, wet {wet}";

                Assert.True(decision is not null, at);
                Assert.True(Sfo.Configuration(decision.ConfigurationName!) is not null, at);
                Assert.True((within is null) == (conflict is not null), at);
                Assert.True((within is null) || (within == decision.ConfigurationName), at);
            }
        }
    }

    [Fact]
    public void TheRationaleNamesWhyTheConfigurationBeforeWasPassedOver()
    {
        (RunwayUseDecision? decision, _) = Select(Weather(100, 14, null, false, false));

        Assert.NotNull(decision);
        Assert.Contains("SFOE", decision.Rationale);
        Assert.Contains("28/28", decision.Rationale);
        Assert.Contains("28L", decision.Rationale);
        Assert.Contains("14 kt tailwind", decision.Rationale);
        Assert.Contains("10 kt waived dry", decision.Rationale);
        Assert.Contains("1-8", decision.Rationale);
    }

    [Fact]
    public void State_NothingWithinLimits_KeepsTheKnowledgeChoice_AndFilesTheConflictOnce()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground]);
        engine.World.Weather = Weather(150, 25, null, false, true);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        AiTickContext context = AiTestFixture.Context(engine, [aircraft], [ground], 10, [], new RecordingAiCommandSink());
        var state = new RunwayInUseState(FacilityOpsDatabase.For);

        RunwayUseDecision? decision = state.For("SFO", context, ground.PositionId);
        state.For("SFO", context, ground.PositionId);

        Assert.Equal(RunwayUseSource.Knowledge, decision!.Source);
        AiAnomalyEvent anomaly = Assert.Single(engine.Scenario!.AiAnomalies.Drain());
        Assert.Equal(AiAnomalyKind.KnowledgeConflict, anomaly.Kind);
    }

    [Theory]
    [InlineData(100, 14, "SFOE")]
    [InlineData(280, 15, "SFOW")]
    [InlineData(190, 30, "SFOE")]
    public void State_OaklandFollowsSanFranciscosEastFlow(int direction, int knots, string expected)
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground]);
        engine.World.Weather = Weather(direction, knots, null, false, false);

        Assert.Equal(expected, For("OAK", engine, ground)!.ConfigurationName);
    }

    private static void AssertUses(string expected, RunwayUseDecision? decision)
    {
        Assert.NotNull(decision);
        Assert.Equal(expected, decision.ConfigurationName);
        Assert.Equal(RunwayUseSource.Knowledge, decision.Source);
        Assert.Equal(Sfo.RunwaysAt(expected, "SFO")!.Departure, decision.DepartureRunways);
        Assert.Equal(Sfo.RunwaysAt(expected, "SFO")!.Arrival, decision.ArrivalRunways);
    }

    /// <summary>The limits read from the file, judged apart from the code under test.</summary>
    private static bool Within(RunwayPreference preference, string name, SurfaceWind wind, bool wet)
    {
        ConfigurationRunways sets = Sfo.RunwaysAt(name, "SFO")!;
        RunwayWaiver waiver = preference.Waiver!;
        return sets.Arrival.All(end => EndWithin(preference, waiver.Landing, end, wind, wet))
            && sets.Departure.All(end => EndWithin(preference, waiver.Departing, end, wind, wet));
    }

    private static bool EndWithin(RunwayPreference preference, List<string> waived, string end, SurfaceWind wind, bool wet)
    {
        RunwayWindLimits general = preference.Limits;
        RunwayWaiver waiver = preference.Waiver!;
        bool covered = waived.Contains(end);
        double crosswind = wet ? general.CrosswindWetKt : (covered ? waiver.CrosswindDryKt : general.CrosswindDryKt);
        double tailwind = covered ? (wet ? waiver.TailwindWetKt : waiver.TailwindDryKt) : (wet ? general.TailwindWetKt : general.TailwindDryKt);
        RunwayInfo pavement = RunwayInUseResolver.PavementOf(RunwayOccupancy.AirportRunways("SFO"), end)!;
        double heading = RunwayInUseResolver.MagneticHeadingOf(pavement, end, ModelDate);
        return (wind.WorstTailwindOn(heading) <= tailwind) && (wind.WorstCrosswindOn(heading) <= crosswind);
    }

    private static RunwayUseDecision? For(string airport, SimulationEngine engine, AiPositionConfig ground)
    {
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        AiTickContext context = AiTestFixture.Context(engine, [aircraft], [ground], 10, [], new RecordingAiCommandSink());
        return new RunwayInUseState(FacilityOpsDatabase.For).For(airport, context, ground.PositionId);
    }

    private static (RunwayUseDecision? Decision, string? Conflict) Select(WeatherProfile? weather) =>
        FacilityRunwayKnowledge.Select(Sfo, new FacilityRunwayQuery("SFO", weather, _ => null, RunwayOccupancy.AirportRunways("SFO"), ModelDate));

    private static WeatherProfile? Weather(int? direction, int knots, int? gust, bool variable, bool wet) =>
        direction is not { } from
            ? null
            : new WeatherProfile
            {
                Precipitation = wet ? "RA" : null,
                WindLayers =
                [
                    new WindLayer
                    {
                        Direction = from,
                        Speed = knots,
                        Gusts = gust,
                        Variable = variable,
                    },
                ],
            };
}
