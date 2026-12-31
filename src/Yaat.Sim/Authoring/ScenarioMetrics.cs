using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring.Gates;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Authoring;

/// <summary>
/// The metrics of one scenario, as the Scenario Metrics window shows them. Pure: every figure is read from the typed
/// scenario and nothing ticks.
///
/// <para>A departure (a <see cref="StartingConditionKinds.Parking"/> or <see cref="StartingConditionKinds.OnRunway"/>
/// start) is timed by its taxi seconds, <c>yaatTaxiSeconds</c>, when it has them, else by its spawn delay, through
/// <see cref="DepartureTime"/>; every other aircraft is timed by its spawn delay alone. The rate per interval buckets
/// those effective times; the hourly rate is the group's aircraft divided by its span in hours, so a group whose aircraft
/// all share one effective time has no rate.</para>
///
/// <para>The difficulty tiers roll in: Easy is the Easy aircraft, Medium the Easy and Medium ones, Hard all three, each
/// as its own hourly rate, and each airport row carries them only when its aircraft span more than one distinct
/// difficulty. A custom level is reported alone, and a blank one is in no tier.</para>
/// </summary>
public static class ScenarioMetrics
{
    /// <summary>The shortest rate-per-interval bucket the window offers, minutes.</summary>
    public const int MinimumIntervalMinutes = 1;

    /// <summary>The longest rate-per-interval bucket the window offers, minutes.</summary>
    public const int MaximumIntervalMinutes = 120;

    /// <summary>The bucket width the window opens with, minutes.</summary>
    public const int DefaultIntervalMinutes = 5;

    /// <summary>The placeholder label of a blank count-card key.</summary>
    private const string NoneLabel = "(none)";

    private const double SecondsPerHour = 3600.0;

    private static readonly string[] KnownDifficultyTiers = ["Easy", "Medium", "Hard"];

    private static readonly ILogger Log = SimLog.CreateLogger("ScenarioMetrics");

    /// <summary>
    /// Computes the metrics of <paramref name="scenario"/> with a rate-per-interval bucket of
    /// <paramref name="intervalMinutes"/>.
    /// </summary>
    /// <param name="scenario">The scenario to measure.</param>
    /// <param name="intervalMinutes">The bucket width, from 1 to 120 minutes.</param>
    /// <returns>The summary, the nine count cards, the non-empty interval buckets and the hourly-rate rows.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="scenario"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="intervalMinutes"/> is outside 1 to 120.</exception>
    public static ScenarioMetricsResult Compute(Scenario scenario, int intervalMinutes)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        if (intervalMinutes is < MinimumIntervalMinutes or > MaximumIntervalMinutes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(intervalMinutes),
                intervalMinutes,
                $"The interval must be from {MinimumIntervalMinutes} to {MaximumIntervalMinutes} minutes."
            );
        }

        List<ScenarioAircraft> aircraft = scenario.Aircraft ?? [];
        int inAir = aircraft.Count(a => !IsDeparture(a));
        int[] times = [.. aircraft.Select(EffectiveTime)];
        return new ScenarioMetricsResult(
            new ScenarioMetricsSummary(aircraft.Count, inAir, aircraft.Count - inAir),
            CountCards(aircraft, scenario),
            IntervalBuckets(times, intervalMinutes * 60),
            RateRows(aircraft, scenario)
        );
    }

    /// <summary>The hourly-rate row of the aircraft that are not departures.</summary>
    public const string OthersRowLabel = "Arrivals and overflights";

    /// <summary>
    /// The nine count cards, always in the same order: start type, difficulty, aircraft type, transponder, flight rules,
    /// departure airport, arrival airport, primary airport and expected approach.
    /// </summary>
    private static IReadOnlyList<MetricCountCard> CountCards(List<ScenarioAircraft> aircraft, Scenario scenario) =>
        [
            Card(("Start Type", "Start kind"), aircraft, a => StartKindLabel(a.StartingConditions?.Type)),
            Card(("Difficulty", "Difficulty"), aircraft, a => a.Difficulty),
            Card(("Aircraft Type", "Aircraft type"), aircraft, a => a.AircraftType),
            Card(("Transponder", "Transponder"), aircraft, a => a.TransponderMode),
            Card(("Flight Rules", "Flight rules"), aircraft, a => a.FlightPlan?.Rules),
            Card(("Departure Airport", "Departure"), aircraft, a => a.FlightPlan?.Departure),
            Card(("Arrival Airport", "Destination"), aircraft, a => a.FlightPlan?.Destination),
            Card(("Primary Airport", "Airport"), aircraft, a => AirportKey(a, scenario)),
            Card(("Expected Approach", "Approach"), aircraft, a => a.ExpectedApproach),
        ];

    /// <summary>One count card: every distinct label of <paramref name="value"/>, by count descending then label.</summary>
    private static MetricCountCard Card((string Key, string Title) name, List<ScenarioAircraft> aircraft, Func<ScenarioAircraft, string?> value) =>
        new(
            name.Key,
            name.Title,
            [
                .. aircraft
                    .GroupBy(a => LabelOf(value(a)))
                    .OrderByDescending(group => group.Count())
                    .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(group => new MetricCountEntry(group.Key, group.Count())),
            ]
        );

    /// <summary>The stored start kind as the Start kind card shows it, logging a kind the model does not know.</summary>
    private static string StartKindLabel(string? kind) =>
        kind switch
        {
            StartingConditionKinds.Parking => "Parking",
            StartingConditionKinds.OnRunway => "On runway",
            StartingConditionKinds.OnFinal => "On final",
            StartingConditionKinds.Coordinates => "Coordinates",
            StartingConditionKinds.FixOrFrd => "Fix or FRD",
            _ => UnknownKind(kind),
        };

    private static string UnknownKind(string? kind)
    {
        Log.UnrecognisedStartingConditionKind(kind);

        return kind ?? "";
    }

    /// <summary>Whether the aircraft starts on the ground as a departure: a parking spot or the runway.</summary>
    internal static bool IsDeparture(ScenarioAircraft aircraft) =>
        (string.Equals(aircraft.StartingConditions?.Type, StartingConditionKinds.Parking, StringComparison.Ordinal))
        || (string.Equals(aircraft.StartingConditions?.Type, StartingConditionKinds.OnRunway, StringComparison.Ordinal));

    /// <summary>
    /// The effective time a metrics figure counts: a departure's <see cref="DepartureTime"/>, every other aircraft's spawn
    /// delay alone.
    /// </summary>
    private static int EffectiveTime(ScenarioAircraft aircraft) => IsDeparture(aircraft) ? DepartureTime(aircraft) : aircraft.SpawnDelay;

    /// <summary>
    /// The time a departure counts at: its taxi seconds, <c>yaatTaxiSeconds</c>, when it has a whole, positive one, else its
    /// spawn delay. The one rule for the metrics window and the RPO sheet; the taxi read is
    /// <see cref="GateRanking.TaxiSecondsOf"/>, the gate ranking's own, so the stand window and the metrics cannot drift
    /// apart.
    /// </summary>
    internal static int DepartureTime(ScenarioAircraft aircraft) =>
        (GateRanking.TaxiSecondsOf(aircraft) is > 0 and int taxiSeconds) ? taxiSeconds : aircraft.SpawnDelay;

    /// <summary>The non-empty rate-per-interval buckets, ascending, each a start and end second and a count.</summary>
    private static IReadOnlyList<IntervalRateBucket> IntervalBuckets(IReadOnlyList<int> times, int intervalSeconds) =>
        [
            .. times
                .GroupBy(time => FloorDivide(time, intervalSeconds))
                .OrderBy(bucket => bucket.Key)
                .Select(bucket => new IntervalRateBucket(bucket.Key * intervalSeconds, (bucket.Key + 1) * intervalSeconds, bucket.Count())),
        ];

    // Integer division that floors, so a negative time lands in the bucket below zero it belongs to.
    private static int FloorDivide(int value, int divisor) => (int)Math.Floor((double)value / divisor);

    /// <summary>The hourly-rate rows: overall, departures with their airports, and the rest with their airports.</summary>
    private static List<HourlyRateRow> RateRows(List<ScenarioAircraft> aircraft, Scenario scenario)
    {
        if (aircraft.Count == 0)
        {
            return [];
        }

        List<HourlyRateRow> rows = [Row("Overall", HourlyRateRowKind.Overall, aircraft, EffectiveTime, [])];
        List<ScenarioAircraft> departures = [.. aircraft.Where(IsDeparture)];
        if (departures.Count > 0)
        {
            rows.Add(Row("Departures", HourlyRateRowKind.Group, departures, EffectiveTime, []));
            rows.AddRange(AirportRows(departures, a => DepartureAirportLabel(a, scenario), EffectiveTime));
        }

        List<ScenarioAircraft> others = [.. aircraft.Where(a => !IsDeparture(a))];
        if (others.Count > 0)
        {
            rows.Add(Row(OthersRowLabel, HourlyRateRowKind.Group, others, SpawnDelayOf, []));
            rows.AddRange(AirportRows(others, a => ArrivalAirportLabel(a, scenario), SpawnDelayOf));
        }

        return rows;
    }

    /// <summary>One row per airport of <paramref name="group"/>, sorted ignoring case, each with its tiers.</summary>
    private static IReadOnlyList<HourlyRateRow> AirportRows(
        List<ScenarioAircraft> group,
        Func<ScenarioAircraft, string> airportOf,
        Func<ScenarioAircraft, int> timeOf
    ) =>
        [
            .. group
                .GroupBy(airportOf)
                .OrderBy(airport => airport.Key, StringComparer.OrdinalIgnoreCase)
                .Select(airport =>
                {
                    List<ScenarioAircraft> atAirport = [.. airport];
                    return Row(airport.Key, HourlyRateRowKind.Airport, atAirport, timeOf, TierRows(atAirport, timeOf));
                }),
        ];

    private static HourlyRateRow Row(
        string label,
        HourlyRateRowKind kind,
        List<ScenarioAircraft> group,
        Func<ScenarioAircraft, int> timeOf,
        IReadOnlyList<HourlyRateTierRow> tiers
    ) => new(label, kind, group.Count, RateOf(group, timeOf), tiers);

    /// <summary>The group's aircraft per hour of its span, or null when every aircraft shares one effective time.</summary>
    private static double? RateOf(List<ScenarioAircraft> group, Func<ScenarioAircraft, int> timeOf)
    {
        int span = SpanOf(group, timeOf);
        return (span > 0) ? group.Count / (span / SecondsPerHour) : null;
    }

    private static int SpanOf(List<ScenarioAircraft> group, Func<ScenarioAircraft, int> timeOf)
    {
        if (group.Count == 0)
        {
            return 0;
        }

        int min = int.MaxValue;
        int max = int.MinValue;
        foreach (ScenarioAircraft aircraft in group)
        {
            int time = timeOf(aircraft);
            min = Math.Min(min, time);
            max = Math.Max(max, time);
        }

        return max - min;
    }

    /// <summary>One row per airport the aircraft touches: the departure airport, or the arrival one.</summary>
    private static string DepartureAirportLabel(ScenarioAircraft aircraft, Scenario scenario) =>
        LabelOf(AirportKey(aircraft, scenario) ?? NonBlank(aircraft.FlightPlan?.Departure));

    private static string ArrivalAirportLabel(ScenarioAircraft aircraft, Scenario scenario) =>
        LabelOf(NonBlank(aircraft.FlightPlan?.Destination) ?? AirportKey(aircraft, scenario));

    /// <summary>The aircraft's own airport, else the scenario's primary one; blank reads as none.</summary>
    private static string? AirportKey(ScenarioAircraft aircraft, Scenario scenario) =>
        NonBlank(aircraft.AirportId) ?? NonBlank(scenario.PrimaryAirportId);

    /// <summary>The value when it is not blank, else null.</summary>
    private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string LabelOf(string? value) => string.IsNullOrWhiteSpace(value) ? NoneLabel : value;

    private static int SpawnDelayOf(ScenarioAircraft aircraft) => aircraft.SpawnDelay;

    /// <summary>
    /// The cumulative difficulty tiers of one airport group, or none when its aircraft span one distinct difficulty.
    /// Each known tier rolls in the easier ones present; a custom level is its own row, and a blank one is in none.
    /// </summary>
    private static IReadOnlyList<HourlyRateTierRow> TierRows(List<ScenarioAircraft> group, Func<ScenarioAircraft, int> timeOf)
    {
        List<string?> levels = [.. group.Select(a => a.Difficulty).Distinct()];
        if (levels.Count <= 1)
        {
            return [];
        }

        List<string> known = [.. KnownDifficultyTiers.Where(tier => levels.Any(level => MatchesTier(level, tier)))];
        List<string> custom =
        [
            .. levels
                .OfType<string>()
                .Where(level => !string.IsNullOrWhiteSpace(level) && !IsKnownTier(level))
                .OrderBy(level => level, StringComparer.OrdinalIgnoreCase),
        ];
        return [.. KnownTierRows(group, known, timeOf), .. CustomTierRows(group, custom, timeOf)];
    }

    private static bool IsKnownTier(string level) => KnownDifficultyTiers.Any(tier => MatchesTier(level, tier));

    private static bool MatchesTier(string? level, string tier) => string.Equals(level, tier, StringComparison.OrdinalIgnoreCase);

    private static List<HourlyRateTierRow> KnownTierRows(List<ScenarioAircraft> group, List<string> known, Func<ScenarioAircraft, int> timeOf)
    {
        List<HourlyRateTierRow> rows = [];
        for (int i = 0; i < known.Count; i++)
        {
            var tiers = known.Take(i + 1).ToHashSet(StringComparer.OrdinalIgnoreCase);
            List<ScenarioAircraft> subset = [.. group.Where(a => (a.Difficulty is { } difficulty) && tiers.Contains(difficulty))];
            rows.Add(new HourlyRateTierRow(known[i], subset.Count, RateOf(subset, timeOf)));
        }

        return rows;
    }

    private static IReadOnlyList<HourlyRateTierRow> CustomTierRows(
        List<ScenarioAircraft> group,
        List<string> custom,
        Func<ScenarioAircraft, int> timeOf
    ) => [.. custom.Select(level => CustomTierRow(group, level, timeOf))];

    private static HourlyRateTierRow CustomTierRow(List<ScenarioAircraft> group, string level, Func<ScenarioAircraft, int> timeOf)
    {
        List<ScenarioAircraft> subset = [.. group.Where(a => string.Equals(a.Difficulty, level, StringComparison.Ordinal))];
        return new HourlyRateTierRow(level, subset.Count, RateOf(subset, timeOf));
    }
}

/// <summary>The metrics of one scenario.</summary>
/// <param name="Summary">The total, in-air and on-ground counts.</param>
/// <param name="CountCards">The nine count cards, always in the same order.</param>
/// <param name="IntervalRates">The non-empty rate-per-interval buckets, ascending.</param>
/// <param name="HourlyRates">The hourly-rate rows; each airport row carries its cumulative difficulty tiers.</param>
public sealed record ScenarioMetricsResult(
    ScenarioMetricsSummary Summary,
    IReadOnlyList<MetricCountCard> CountCards,
    IReadOnlyList<IntervalRateBucket> IntervalRates,
    IReadOnlyList<HourlyRateRow> HourlyRates
);

/// <summary>The summary line's counts: in air is every aircraft that does not start as a departure.</summary>
/// <param name="Total">The scenario's aircraft.</param>
/// <param name="InAir">The aircraft that are neither on a parking spot nor on a runway.</param>
/// <param name="OnGround">The departures: total less in air.</param>
public sealed record ScenarioMetricsSummary(int Total, int InAir, int OnGround);

/// <summary>One count card: the aircraft grouped by one field, by count descending then label.</summary>
/// <param name="Key">The card's key among the saved hidden cards; it stays when the title is reworded.</param>
/// <param name="Title">The card's name, such as <c>Aircraft type</c>.</param>
/// <param name="Entries">The distinct labels and their counts.</param>
public sealed record MetricCountCard(string Key, string Title, IReadOnlyList<MetricCountEntry> Entries);

/// <summary>One label of a count card and how many aircraft carry it.</summary>
/// <param name="Label">The field's value, or <c>(none)</c> for a blank one.</param>
/// <param name="Count">The aircraft carrying it.</param>
public sealed record MetricCountEntry(string Label, int Count);

/// <summary>One non-empty bucket of the rate per interval: its span in seconds and its aircraft.</summary>
/// <param name="StartSeconds">The bucket's first second, inclusive.</param>
/// <param name="EndSeconds">The bucket's last second, exclusive.</param>
/// <param name="Count">The aircraft whose effective time falls in the bucket.</param>
public sealed record IntervalRateBucket(int StartSeconds, int EndSeconds, int Count);

/// <summary>One row of the hourly rates: a group's aircraft per hour of its span.</summary>
/// <param name="Label">The row's name: <c>Overall</c>, <c>Departures</c>, <c>Arrivals and overflights</c> or an airport.</param>
/// <param name="Kind">What the row covers, which the window indents by.</param>
/// <param name="AircraftCount">The group's aircraft.</param>
/// <param name="Rate">The group's aircraft per hour, or null when every aircraft shares one effective time.</param>
/// <param name="Tiers">The cumulative difficulty tiers, under an airport row only.</param>
public sealed record HourlyRateRow(string Label, HourlyRateRowKind Kind, int AircraftCount, double? Rate, IReadOnlyList<HourlyRateTierRow> Tiers);

/// <summary>What an hourly rate row covers.</summary>
public enum HourlyRateRowKind
{
    /// <summary>The whole scenario's rate.</summary>
    Overall,

    /// <summary>A group's rate: every departure, or every other aircraft.</summary>
    Group,

    /// <summary>One airport's rate, under its group.</summary>
    Airport,
}

/// <summary>One cumulative difficulty tier of an airport row: the aircraft of that tier and every easier one present.</summary>
/// <param name="Label">The tier's name, a known level or a custom one.</param>
/// <param name="AircraftCount">The tier's aircraft.</param>
/// <param name="Rate">The tier's aircraft per hour, or null when every aircraft shares one effective time.</param>
public sealed record HourlyRateTierRow(string Label, int AircraftCount, double? Rate);

internal static partial class ScenarioMetricsLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Unrecognised starting-condition kind '{Kind}'")]
    internal static partial void UnrecognisedStartingConditionKind(this ILogger logger, string? kind);
}
