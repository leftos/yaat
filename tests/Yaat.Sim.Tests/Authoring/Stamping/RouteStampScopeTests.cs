using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Stamping;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Authoring.Stamping;

/// <summary>
/// The scope argument of <see cref="RouteStamp.Apply(ScenarioAircraft, StampRoute, StampProfile, StampContext, StampScope)"/>:
/// callsigns (the type and callsign re-roll from the pools) and routes (everything else) apply independently, and a callsign
/// re-roll that must find a free callsign skips the aircraft, with a structured reason, when the pools have none.
/// </summary>
public class RouteStampScopeTests
{
    private const int IdSeed = 99;

    private static readonly DateTimeOffset FixedNow = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTime ModelDate = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly HashSet<string> NoCallsigns = [];

    public RouteStampScopeTests()
    {
        Yaat.Sim.Testing.TestVnasData.EnsureInitialized();
        Yaat.Sim.Testing.TestVnasData.EnsureAircraftDataInitialized();
    }

    [Fact]
    public void CallsignsOnly_ReRollsTypeAndCallsign_KeepsTheRoute()
    {
        StampResult result = RouteStamp.Apply(Golden(), Route("SFO MOD"), Everything(), Context(1, NoCallsigns), StampScope.Callsigns);

        Assert.Null(result.SkipReason);
        Assert.Equal(StampSkip.None, result.Skip);
        Assert.StartsWith("DAL", result.Aircraft.AircraftId, StringComparison.Ordinal);
        Assert.Equal("A320", result.Aircraft.AircraftType);
        Assert.Equal("OLD", result.Aircraft.FlightPlan!.Route);
        Assert.Equal(33000, result.Aircraft.FlightPlan.CruiseAltitude);
        Assert.Equal(5000, result.Aircraft.StartingConditions.Altitude);
        Assert.Empty(result.Aircraft.PresetCommands ?? []);
        Assert.Null(result.Aircraft.AutoTrackConditions);
        Assert.Equal(["/aircraftId", "/aircraftType", "/flightplan/aircraftType"], result.Changes.Select(c => c.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void CallsignsOnly_MirrorsTheTypeIntoTheExistingPlansFiledType()
    {
        StampResult result = RouteStamp.Apply(Golden(), Route("SFO MOD"), Everything(), Context(1, NoCallsigns), StampScope.Callsigns);

        Assert.Equal("A320", result.Aircraft.FlightPlan!.AircraftType);
    }

    [Fact]
    public void RoutesOnly_KeepsTheCallsignAndType_WritesTheRoute()
    {
        StampResult result = RouteStamp.Apply(Golden(), Route("SFO MOD"), Everything(), Context(1, NoCallsigns), StampScope.Routes);

        Assert.Null(result.SkipReason);
        Assert.Equal("UAL1", result.Aircraft.AircraftId);
        Assert.Equal("B738", result.Aircraft.AircraftType);
        Assert.Equal("SFO MOD", result.Aircraft.FlightPlan!.Route);
        Assert.Equal(36000, result.Aircraft.FlightPlan.CruiseAltitude);
        Assert.DoesNotContain(result.Changes, c => c.Path is "/aircraftId" or "/aircraftType" or "/flightplan/aircraftType");
    }

    [Fact]
    public void Whole_IsTheDefaultStamp()
    {
        StampResult byDefault = RouteStamp.Apply(Golden(), Route("SFO MOD"), Everything(), Context(3, NoCallsigns));
        StampResult whole = RouteStamp.Apply(Golden(), Route("SFO MOD"), Everything(), Context(3, NoCallsigns), StampScope.Whole);

        Assert.Equal(Json(byDefault), Json(whole));
        Assert.Equal(byDefault.Warnings, whole.Warnings);
    }

    [Fact]
    public void ExhaustedPool_WithCallsignsAndRequireFree_SkipsTheAircraftUnchanged()
    {
        StampScope scope = StampScope.Whole | StampScope.RequireFreeCallsign;

        StampResult result = RouteStamp.Apply(Golden(), Route("SFO MOD"), Everything(), Context(1, AllDal()), scope);

        Assert.Equal(StampSkip.NoFreeCallsign, result.Skip);
        Assert.Equal("no free callsign from the profile's pools (100 tries)", result.SkipReason);
        Assert.Empty(result.Changes);
        Assert.Equal("UAL1", result.Aircraft.AircraftId);
        Assert.Equal("B738", result.Aircraft.AircraftType);
        Assert.Equal("OLD", result.Aircraft.FlightPlan!.Route);
    }

    [Fact]
    public void ExhaustedPool_WithRoutesOnly_RefreshesTheRoute_KeepsTheCallsign()
    {
        StampScope scope = StampScope.Routes | StampScope.RequireFreeCallsign;

        StampResult result = RouteStamp.Apply(Golden(), Route("SFO MOD"), Everything(), Context(1, AllDal()), scope);

        Assert.Null(result.SkipReason);
        Assert.Equal(StampSkip.None, result.Skip);
        Assert.Equal("UAL1", result.Aircraft.AircraftId);
        Assert.Equal("SFO MOD", result.Aircraft.FlightPlan!.Route);
    }

    [Fact]
    public void ExhaustedPool_WithoutRequireFree_KeepsTheCallsignWithTheWarning()
    {
        StampResult result = RouteStamp.Apply(Golden(), Route("SFO MOD"), Everything(), Context(1, AllDal()), StampScope.Callsigns);

        Assert.Null(result.SkipReason);
        Assert.Equal("UAL1", result.Aircraft.AircraftId);
        Assert.Contains(result.Warnings, w => w.StartsWith("No free callsign", StringComparison.Ordinal));
    }

    [Fact]
    public void HeavyOnlySkip_IsStructured()
    {
        StampResult result = RouteStamp.Apply(
            Golden(),
            Route("SFO MOD"),
            Everything() with
            {
                HeavyOnly = true,
            },
            Context(1, NoCallsigns),
            StampScope.Callsigns
        );

        Assert.Equal(StampSkip.NotHeavy, result.Skip);
        Assert.NotNull(result.SkipReason);
    }

    [Fact]
    public void TakenSetGrowingThroughABatch_GivesNoTwoAircraftTheSameCallsign_IgnoringCase()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var picked = new List<string>();
        StampScope scope = StampScope.Callsigns | StampScope.RequireFreeCallsign;
        for (int i = 0; i < 20; i++)
        {
            // The same seed every time: each stamp's first draw is the first aircraft's callsign, already taken.
            StampResult result = RouteStamp.Apply(Golden(), Route("SFO MOD"), Everything(), Context(1, taken), scope);
            Assert.Null(result.SkipReason);
            picked.Add(result.Aircraft.AircraftId);
            taken.Add(result.Aircraft.AircraftId.ToLowerInvariant());
        }

        Assert.Equal(picked.Count, picked.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    private static HashSet<string> AllDal() => [.. Enumerable.Range(1, 9999).Select(n => $"DAL{n}")];

    private static string Json(StampResult result) => System.Text.Json.JsonSerializer.Serialize(result.Aircraft, ScenarioLoader.JsonOptions);

    private static StampContext Context(int poolSeed, IReadOnlySet<string> taken) =>
        new(FixedNow, new Random(poolSeed), new Random(IdSeed), taken, ModelDate);

    private static StampRoute Route(string text) => new("test", text, []);

    private static ScenarioAircraft Golden() =>
        new()
        {
            Id = "a1",
            AircraftId = "UAL1",
            AircraftType = "B738",
            StartingConditions = new StartingConditions
            {
                Type = StartingConditionKinds.FixOrFrd,
                Fix = "SFO",
                Altitude = 5000,
                Speed = 250,
            },
            FlightPlan = new ScenarioFlightPlan
            {
                Rules = "IFR",
                Departure = "KSFO",
                Destination = "KLAX",
                CruiseAltitude = 33000,
                CruiseSpeed = 450,
                Route = "OLD",
                AircraftType = "B738",
            },
        };

    private static StampProfile Everything() =>
        new()
        {
            FlightPlan = new StampFlightPlan
            {
                Apply = true,
                Rules = "IFR",
                CruiseAltitude = 36000,
                ApplyRoute = true,
            },
            StartingConditions = new StampStartingConditions
            {
                Apply = true,
                Altitude = 9000,
                Speed = 280,
                ApplyNavigationPath = true,
            },
            Presets = new StampPresets { Apply = true, Commands = [new StampPresetCommand("CM {ALT}", 30)] },
            AutoTrack = new StampAutoTrack { Apply = true, PositionId = "2B" },
            Pools = new StampPools { AircraftTypes = ["A320"], CallsignPrefixes = ["DAL"] },
        };
}
