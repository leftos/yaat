using System.Text.Json;
using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// <see cref="ScenarioMetrics"/> measures a scenario the way the Scenario Metrics window shows it: the summary counts, the
/// count cards, the rate per interval by effective time, and the hourly rates with cumulative difficulty tiers. A
/// departure is timed by its taxi seconds when set, else by its spawn delay; everything else by its spawn delay alone.
/// </summary>
public class ScenarioMetricsTests
{
    [Fact]
    public void OneAircraft_HasOneBucket_AndNoSpan()
    {
        Scenario scenario = ScenarioOf(Arrival(120, null));

        ScenarioMetricsResult result = ScenarioMetrics.Compute(scenario, 5);

        IntervalRateBucket bucket = Assert.Single(result.IntervalRates);
        Assert.Equal(new IntervalRateBucket(0, 300, 1), bucket);
        HourlyRateRow overall = result.HourlyRates[0];
        Assert.Equal("Overall", overall.Label);
        Assert.Equal(1, overall.AircraftCount);
        Assert.Null(overall.Rate);
    }

    [Fact]
    public void TightCluster_FallsInOneBucket_WithAHighRate()
    {
        Scenario scenario = ScenarioOf(Arrival(0, null), Arrival(10, null), Arrival(20, null));

        ScenarioMetricsResult result = ScenarioMetrics.Compute(scenario, 5);

        IntervalRateBucket bucket = Assert.Single(result.IntervalRates);
        Assert.Equal(3, bucket.Count);
        Assert.Equal(540.0, result.HourlyRates[0].Rate);
        Assert.Equal(3, result.Summary.InAir);
        Assert.Equal(0, result.Summary.OnGround);
    }

    [Fact]
    public void Departure_IsTimedByTaxiSecondsWhenSet()
    {
        ScenarioAircraft parking = Departure(60, null, 300);
        ScenarioAircraft runway = Departure(180, null, null);
        runway.StartingConditions.Type = StartingConditionKinds.OnRunway;
        ScenarioAircraft negativeTaxi = Departure(240, null, -90);
        negativeTaxi.StartingConditions.Type = StartingConditionKinds.OnRunway;
        ScenarioAircraft zeroTaxi = Departure(360, null, 0);
        ScenarioAircraft fractionalTaxi = WithTaxiElement(Departure(420, null, null), JsonSerializer.SerializeToElement(300.5));
        ScenarioAircraft arrivalWithTaxi = WithTaxi(Arrival(30, null), 600);
        Scenario scenario = ScenarioOf(parking, runway, negativeTaxi, zeroTaxi, fractionalTaxi, arrivalWithTaxi);

        ScenarioMetricsResult result = ScenarioMetrics.Compute(scenario, 1);

        // parking counts at its taxi time 300, not spawn 60 plus taxi; runway has none and counts at 180; a negative or a
        // fractional taxi counts as none; a zero taxi counts at spawn 360; the arrival counts at its spawn 30, not its 600 s
        // taxi time, which lands it in the first bucket with the 30.
        Assert.Equal([0, 180, 240, 300, 360, 420], [.. result.IntervalRates.Select(bucket => bucket.StartSeconds)]);
        Assert.Equal([1, 1, 1, 1, 1, 1], [.. result.IntervalRates.Select(bucket => bucket.Count)]);
    }

    [Fact]
    public void NegativeSpawnDelay_FloorsIntoItsBucket()
    {
        Scenario scenario = ScenarioOf(Arrival(-400, null));

        ScenarioMetricsResult result = ScenarioMetrics.Compute(scenario, 5);

        IntervalRateBucket bucket = Assert.Single(result.IntervalRates);
        Assert.Equal(new IntervalRateBucket(-600, -300, 1), bucket);
    }

    [Fact]
    public void CumulativeTiers_RollIn()
    {
        Scenario scenario = ScenarioOf(Departure(0, "Easy", null), Departure(600, "Medium", null), Departure(1200, "Hard", null));

        ScenarioMetricsResult result = ScenarioMetrics.Compute(scenario, 5);

        Assert.Equal(0, result.Summary.InAir);
        Assert.Equal(3, result.Summary.OnGround);
        HourlyRateRow airport = result.HourlyRates.Single(row => row.Tiers.Count > 0);
        Assert.Equal("OAK", airport.Label);
        Assert.Equal(["Easy", "Medium", "Hard"], [.. airport.Tiers.Select(tier => tier.Label)]);
        Assert.Equal([1, 2, 3], [.. airport.Tiers.Select(tier => tier.AircraftCount)]);
        Assert.Null(airport.Tiers[0].Rate);
        Assert.Equal(12.0, airport.Tiers[1].Rate);
        Assert.Equal(9.0, airport.Tiers[2].Rate);
    }

    [Fact]
    public void CumulativeTiers_WithMediumAbsent_HardIncludesEasy()
    {
        Scenario scenario = ScenarioOf(Departure(0, "Easy", null), Departure(600, "Hard", null));

        ScenarioMetricsResult result = ScenarioMetrics.Compute(scenario, 5);

        HourlyRateRow airport = result.HourlyRates.Single(row => row.Tiers.Count > 0);
        Assert.Equal(["Easy", "Hard"], [.. airport.Tiers.Select(tier => tier.Label)]);
        Assert.Equal([1, 2], [.. airport.Tiers.Select(tier => tier.AircraftCount)]);
    }

    [Fact]
    public void LowercaseEasy_IsTheEasyTier()
    {
        Scenario scenario = ScenarioOf(Departure(0, "easy", null), Departure(600, "Medium", null));

        ScenarioMetricsResult result = ScenarioMetrics.Compute(scenario, 5);

        HourlyRateRow airport = result.HourlyRates.Single(row => row.Tiers.Count > 0);
        Assert.Equal(["Easy", "Medium"], [.. airport.Tiers.Select(tier => tier.Label)]);
        Assert.Equal([1, 2], [.. airport.Tiers.Select(tier => tier.AircraftCount)]);
    }

    [Fact]
    public void CustomLevel_IsReportedAlone()
    {
        Scenario scenario = ScenarioOf(Departure(0, "Easy", null), Departure(600, "Expert", null));

        ScenarioMetricsResult result = ScenarioMetrics.Compute(scenario, 5);

        HourlyRateRow airport = result.HourlyRates.Single(row => row.Tiers.Count > 0);
        Assert.Equal(["Easy", "Expert"], [.. airport.Tiers.Select(tier => tier.Label)]);
        Assert.Equal([1, 1], [.. airport.Tiers.Select(tier => tier.AircraftCount)]);
    }

    [Fact]
    public void SingleLevelGroup_HasNoTierRows()
    {
        Scenario scenario = ScenarioOf(Departure(0, "Easy", null), Departure(600, "Easy", null));

        ScenarioMetricsResult result = ScenarioMetrics.Compute(scenario, 5);

        Assert.All(result.HourlyRates, row => Assert.Empty(row.Tiers));
    }

    [Fact]
    public void BlankDifficulty_CountsAsNone_AndIsInNoTier()
    {
        ScenarioAircraft blank = Departure(600, null, null);
        blank.Difficulty = " ";
        Scenario scenario = ScenarioOf(Departure(0, "Easy", null), blank);

        ScenarioMetricsResult result = ScenarioMetrics.Compute(scenario, 5);

        MetricCountCard difficulty = result.CountCards[1];
        Assert.Equal("Difficulty", difficulty.Title);
        Assert.Equal(["(none)", "Easy"], [.. difficulty.Entries.Select(entry => entry.Label)]);
        HourlyRateRow airport = result.HourlyRates.Single(row => row.Tiers.Count > 0);
        HourlyRateTierRow tier = Assert.Single(airport.Tiers);
        Assert.Equal("Easy", tier.Label);
        Assert.Equal(1, tier.AircraftCount);
    }

    [Fact]
    public void HourlyRows_ListEveryGroupInOrder()
    {
        ScenarioAircraft oakDeparture = Departure(0, null, null);
        ScenarioAircraft sfoDeparture = Departure(600, null, null);
        sfoDeparture.FlightPlan!.Departure = "sfo";
        ScenarioAircraft sfoArrival = Arrival(1200, null);
        ScenarioAircraft oakArrival = Arrival(1800, null);
        oakArrival.FlightPlan!.Destination = "OAK";
        Scenario scenario = ScenarioOf(oakDeparture, sfoDeparture, sfoArrival, oakArrival);

        ScenarioMetricsResult result = ScenarioMetrics.Compute(scenario, 5);

        Assert.Equal(["Overall", "Departures", "OAK", "sfo", "Arr / Overflights", "OAK", "SFO"], [.. result.HourlyRates.Select(row => row.Label)]);
        Assert.Equal([4, 2, 1, 1, 2, 1, 1], [.. result.HourlyRates.Select(row => row.AircraftCount)]);
        Assert.Equal(
            [
                HourlyRateRowKind.Overall,
                HourlyRateRowKind.Group,
                HourlyRateRowKind.Airport,
                HourlyRateRowKind.Airport,
                HourlyRateRowKind.Group,
                HourlyRateRowKind.Airport,
                HourlyRateRowKind.Airport,
            ],
            [.. result.HourlyRates.Select(row => row.Kind)]
        );
    }

    [Fact]
    public void BlankDestination_FallsBackToTheAirportKey()
    {
        ScenarioAircraft arrival = Arrival(0, null);
        arrival.AirportId = "SFO";
        arrival.FlightPlan!.Destination = " ";
        Scenario scenario = ScenarioOf(arrival);

        ScenarioMetricsResult result = ScenarioMetrics.Compute(scenario, 5);

        Assert.Equal(["Overall", "Arr / Overflights", "SFO"], [.. result.HourlyRates.Select(row => row.Label)]);
    }

    [Fact]
    public void BlankPrimaryAirport_FallsBackToTheDeparture()
    {
        ScenarioAircraft departure = Departure(0, null, null);
        departure.AirportId = " ";
        Scenario scenario = ScenarioOf(departure);
        scenario.PrimaryAirportId = " ";

        ScenarioMetricsResult result = ScenarioMetrics.Compute(scenario, 5);

        Assert.Equal(["Overall", "Departures", "OAK"], [.. result.HourlyRates.Select(row => row.Label)]);
    }

    [Fact]
    public void EmptyScenario_HasNoBucketsAndZeroTotals()
    {
        Scenario scenario = ScenarioOf();

        ScenarioMetricsResult result = ScenarioMetrics.Compute(scenario, 5);

        Assert.Equal(new ScenarioMetricsSummary(0, 0, 0), result.Summary);
        Assert.Empty(result.IntervalRates);
        Assert.Empty(result.HourlyRates);
        Assert.Equal(9, result.CountCards.Count);
        Assert.All(result.CountCards, card => Assert.Empty(card.Entries));
    }

    [Fact]
    public void IntervalOutOfRange_Throws()
    {
        Scenario scenario = ScenarioOf(Arrival(0, null));

        Assert.Throws<ArgumentOutOfRangeException>(() => ScenarioMetrics.Compute(scenario, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ScenarioMetrics.Compute(scenario, 121));
        Assert.NotNull(ScenarioMetrics.Compute(scenario, 1));
        Assert.NotNull(ScenarioMetrics.Compute(scenario, 120));
    }

    [Fact]
    public void CountCards_SortByCountThenLabel()
    {
        Scenario scenario = ScenarioOf(
            OfKind(StartingConditionKinds.Parking, 0),
            OfKind(StartingConditionKinds.Parking, 60),
            OfKind(StartingConditionKinds.OnRunway, 120),
            OfKind(StartingConditionKinds.OnFinal, 180),
            OfKind(StartingConditionKinds.Coordinates, 240),
            OfKind(StartingConditionKinds.FixOrFrd, 300),
            OfKind("Mystery", 360)
        );

        ScenarioMetricsResult result = ScenarioMetrics.Compute(scenario, 5);

        Assert.Equal(
            [
                "Start Type",
                "Difficulty",
                "Aircraft Type",
                "Transponder",
                "Flight Rules",
                "Departure Airport",
                "Arrival Airport",
                "Primary Airport",
                "Expected Approach",
            ],
            [.. result.CountCards.Select(card => card.Title)]
        );
        MetricCountCard startType = result.CountCards[0];
        Assert.Equal(
            ["Parking", "Coordinates", "Fix or FRD", "Mystery", "On Final", "On Runway"],
            [.. startType.Entries.Select(entry => entry.Label)]
        );
        Assert.Equal([2, 1, 1, 1, 1, 1], [.. startType.Entries.Select(entry => entry.Count)]);
    }

    [Fact]
    public void AirportKey_FallsBackToThePrimaryAirport()
    {
        ScenarioAircraft local = Arrival(0, null);
        ScenarioAircraft sfo = Arrival(60, null);
        sfo.AirportId = "SFO";
        ScenarioAircraft blankAirport = Arrival(120, null);
        blankAirport.AirportId = " ";
        Scenario scenario = ScenarioOf(local, sfo, blankAirport);
        scenario.PrimaryAirportId = "OAK";

        ScenarioMetricsResult result = ScenarioMetrics.Compute(scenario, 5);

        MetricCountCard primaryAirport = result.CountCards[7];
        Assert.Equal("Primary Airport", primaryAirport.Title);
        Assert.Equal(["OAK", "SFO"], [.. primaryAirport.Entries.Select(entry => entry.Label)]);
        Assert.Equal([2, 1], [.. primaryAirport.Entries.Select(entry => entry.Count)]);
    }

    [Fact]
    public void RealScenario_CountsSumToTheAircraftCount()
    {
        Scenario scenario = ScenarioDocument.Read(TrainingFixtures.Read(TrainingFixtures.IdA)).Scenario;

        ScenarioMetricsResult result = ScenarioMetrics.Compute(scenario, 5);

        Assert.Equal(scenario.Aircraft.Count, result.Summary.Total);
        Assert.Equal(scenario.Aircraft.Count, result.Summary.InAir + result.Summary.OnGround);
        Assert.All(result.CountCards, card => Assert.Equal(scenario.Aircraft.Count, card.Entries.Sum(entry => entry.Count)));
        Assert.NotEmpty(result.IntervalRates);
    }

    private static ScenarioAircraft Departure(int spawnDelay, string? difficulty, int? taxiSeconds)
    {
        ScenarioAircraft aircraft = new()
        {
            AircraftId = "TEST",
            AircraftType = "B738",
            StartingConditions = new StartingConditions { Type = StartingConditionKinds.Parking },
            SpawnDelay = spawnDelay,
            Difficulty = difficulty,
            FlightPlan = new ScenarioFlightPlan { Departure = "OAK", Destination = "SFO" },
        };
        return (taxiSeconds is int seconds) ? WithTaxi(aircraft, seconds) : aircraft;
    }

    private static ScenarioAircraft Arrival(int spawnDelay, string? difficulty)
    {
        return new ScenarioAircraft
        {
            AircraftId = "TEST",
            AircraftType = "B738",
            StartingConditions = new StartingConditions { Type = StartingConditionKinds.OnFinal },
            SpawnDelay = spawnDelay,
            Difficulty = difficulty,
            FlightPlan = new ScenarioFlightPlan { Departure = "OAK", Destination = "SFO" },
        };
    }

    private static ScenarioAircraft OfKind(string kind, int spawnDelay)
    {
        return new ScenarioAircraft
        {
            AircraftId = "TEST",
            AircraftType = "B738",
            StartingConditions = new StartingConditions { Type = kind },
            SpawnDelay = spawnDelay,
        };
    }

    private static ScenarioAircraft WithTaxi(ScenarioAircraft aircraft, int seconds) =>
        WithTaxiElement(aircraft, JsonSerializer.SerializeToElement(seconds));

    private static ScenarioAircraft WithTaxiElement(ScenarioAircraft aircraft, JsonElement seconds)
    {
        aircraft.ExtensionData = new Dictionary<string, JsonElement> { [WorkingCopyExporter.AircraftTaxiSecondsKey] = seconds };
        return aircraft;
    }

    private static Scenario ScenarioOf(params ScenarioAircraft[] aircraft) => new() { Aircraft = [.. aircraft] };
}
