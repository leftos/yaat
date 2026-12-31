using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Yaat.Client.Services;
using Yaat.Sim.Authoring;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// The Scenario Metrics window over one <see cref="ScenarioEditSession"/>: the summary, the nine count cards and the two
/// rate cards over <see cref="ScenarioMetrics.Compute"/>, rebuilt after each edit and when undo or redo replaces the
/// document, with an interval that recomputes them and cards the user can hide. The interval and the hidden cards are
/// kept in <see cref="UserPreferences"/>, so they survive the session, and a card toggled after the Settings window reset
/// the stored list writes that reset's list back with only the toggle applied.
/// </summary>
public sealed partial class ScenarioMetricsViewModel : ObservableObject, IDisposable
{
    // The keys of the two rate cards among the hidden cards. They are stored in the user's preferences, so they stay as they
    // are when a title is reworded.
    private const string RatePerIntervalKey = "Rate Per Interval";
    private const string HourlyRateKey = "Hourly Rate";

    /// <summary>The rate-per-interval card's title.</summary>
    public const string RatePerIntervalTitle = "Rate per interval";

    /// <summary>The hourly-rate card's title.</summary>
    public const string HourlyRateTitle = "Hourly rate";

    /// <summary>The text a rate card shows when the scenario has no aircraft.</summary>
    public const string NoAircraftText = "(no aircraft)";

    /// <summary>The text an hourly-rate row shows when its aircraft share one effective time.</summary>
    public const string NoSpanText = "(all at one time)";

    private readonly ScenarioEditSession _session;
    private readonly UserPreferences _preferences;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleCards))]
    private IReadOnlyList<MetricCardViewModel> _cards = [];

    [ObservableProperty]
    private int _intervalMinutes;

    /// <summary>Creates the metrics over the copy and its preferences, and computes them once.</summary>
    /// <param name="session">The open copy.</param>
    /// <param name="preferences">Keeps the interval and the hidden cards.</param>
    public ScenarioMetricsViewModel(ScenarioEditSession session, UserPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(preferences);
        _session = session;
        _preferences = preferences;
        _intervalMinutes = Math.Clamp(
            preferences.ScenarioMetricsIntervalMinutes,
            ScenarioMetrics.MinimumIntervalMinutes,
            ScenarioMetrics.MaximumIntervalMinutes
        );
        Result = ScenarioMetrics.Compute(session.Document.Scenario, _intervalMinutes);
        Rebuild();
        _session.DocumentReplaced += OnDocumentReplaced;
    }

    /// <summary>Gets the metrics last computed.</summary>
    public ScenarioMetricsResult Result { get; private set; }

    /// <summary>Gets the summary line: the total, in air and on ground counts.</summary>
    public string SummaryText => $"Total: {Result.Summary.Total} · In the air: {Result.Summary.InAir} · On the ground: {Result.Summary.OnGround}";

    /// <summary>Gets the cards the window shows, in order: every card that is shown.</summary>
    public IReadOnlyList<MetricCardViewModel> VisibleCards => [.. Cards.Where(card => card.IsShown)];

    /// <summary>Shows every card again, persisting the cleared hidden list.</summary>
    public void ShowAllCards()
    {
        using (_preferences.DeferSave())
        {
            foreach (MetricCardViewModel card in Cards)
            {
                card.IsShown = true;
            }
        }
    }

    /// <summary>Recomputes the metrics and the cards from the copy as it is now.</summary>
    public void Refresh()
    {
        Result = ScenarioMetrics.Compute(_session.Document.Scenario, IntervalMinutes);
        OnPropertyChanged(nameof(Result));
        OnPropertyChanged(nameof(SummaryText));
        Rebuild();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _session.DocumentReplaced -= OnDocumentReplaced;
        foreach (MetricCardViewModel card in Cards)
        {
            card.PropertyChanged -= OnCardPropertyChanged;
        }
    }

    /// <summary>Gets an hourly-rate row's rate text: its aircraft per hour, or its count when they share one effective time.</summary>
    /// <param name="rate">The row's hourly rate, or null when there is none.</param>
    /// <param name="count">The row's aircraft.</param>
    /// <returns>The rate text.</returns>
    public static string RateLabel(double? rate, int count) => rate is { } value ? $"{value:F1} / hr" : $"{count} {NoSpanText}";

    partial void OnIntervalMinutesChanged(int value)
    {
        int clamped = Math.Clamp(value, ScenarioMetrics.MinimumIntervalMinutes, ScenarioMetrics.MaximumIntervalMinutes);
        if (clamped != value)
        {
            IntervalMinutes = clamped;
            return;
        }

        _preferences.SetScenarioMetricsIntervalMinutes(clamped);
        Refresh();
    }

    private void OnDocumentReplaced(object? sender, EventArgs e) => Refresh();

    // The cards are kept by key and their lines updated in place, so a Categories dialog opened before an edit still
    // toggles the live card.
    private void Rebuild()
    {
        var existing = Cards.ToDictionary(card => card.Key, StringComparer.Ordinal);
        List<MetricCardViewModel> cards = [];
        foreach (MetricCountCard card in Result.CountCards)
        {
            AddCard(cards, existing, (card.Key, card.Title), [.. card.Entries.Select(entry => $"{entry.Label}: {entry.Count}")]);
        }

        AddCard(cards, existing, (RatePerIntervalKey, RatePerIntervalTitle), IntervalLines());
        AddCard(cards, existing, (HourlyRateKey, HourlyRateTitle), HourlyLines());
        Cards = cards;
    }

    private void AddCard(
        List<MetricCardViewModel> cards,
        Dictionary<string, MetricCardViewModel> existing,
        (string Key, string Title) name,
        List<string> lines
    )
    {
        if (existing.TryGetValue(name.Key, out MetricCardViewModel? card))
        {
            card.Lines = lines;
            cards.Add(card);
            return;
        }

        var created = new MetricCardViewModel(name, lines, IsStoredHidden(name.Key) is false);
        created.PropertyChanged += OnCardPropertyChanged;
        cards.Add(created);
    }

    private bool IsStoredHidden(string key) => _preferences.ScenarioMetricsHiddenCards.Contains(key, StringComparer.Ordinal);

    private void OnCardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if ((sender is not MetricCardViewModel card) || (e.PropertyName != nameof(MetricCardViewModel.IsShown)))
        {
            return;
        }

        // Re-read the stored list: the Settings window's Reset may have cleared it since this window opened.
        HashSet<string> hidden = [.. _preferences.ScenarioMetricsHiddenCards];
        if (card.IsShown)
        {
            hidden.Remove(card.Key);
        }
        else
        {
            hidden.Add(card.Key);
        }

        _preferences.SetScenarioMetricsHiddenCards([.. hidden.OrderBy(key => key, StringComparer.Ordinal)]);
        OnPropertyChanged(nameof(VisibleCards));
    }

    private List<string> IntervalLines() =>
        (Result.IntervalRates.Count == 0)
            ? [NoAircraftText]
            : [.. Result.IntervalRates.Select(bucket => $"{BucketTime(bucket.StartSeconds)} – {BucketTime(bucket.EndSeconds)}: {bucket.Count}")];

    private List<string> HourlyLines() => (Result.HourlyRates.Count == 0) ? [NoAircraftText] : [.. Result.HourlyRates.SelectMany(HourlyLinesOf)];

    private static IEnumerable<string> HourlyLinesOf(HourlyRateRow row)
    {
        string indent = (row.Kind == HourlyRateRowKind.Airport) ? "    " : "";
        yield return $"{indent}{row.Label}: {RateLabel(row.Rate, row.AircraftCount)}";
        foreach (HourlyRateTierRow tier in row.Tiers)
        {
            yield return $"        {tier.Label}: {RateLabel(tier.Rate, tier.AircraftCount)}";
        }
    }

    // H:MM for an hour or more, Mm below it; a bucket's times are whole minutes.
    private static string BucketTime(int totalSeconds)
    {
        int hours = totalSeconds / 3600;
        int minutes = totalSeconds % 3600 / 60;
        return (hours > 0) ? $"{hours}:{minutes:D2}" : $"{minutes}m";
    }
}

/// <summary>One card of the Scenario Metrics window: its title, the lines it shows and whether the window shows it.</summary>
/// <param name="name">The card's key among the hidden cards, and the title it shows.</param>
/// <param name="lines">The lines the card shows.</param>
/// <param name="isShown">Whether the window shows it.</param>
public sealed partial class MetricCardViewModel((string Key, string Title) name, IReadOnlyList<string> lines, bool isShown) : ObservableObject
{
    /// <summary>Gets the card's key among the saved hidden cards.</summary>
    public string Key { get; } = name.Key;

    /// <summary>Gets the card's title.</summary>
    public string Title { get; } = name.Title;

    /// <summary>Gets or sets the lines the card shows.</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _lines = lines;

    /// <summary>Gets or sets whether the window shows the card; a change is kept in the preferences.</summary>
    [ObservableProperty]
    private bool _isShown = isShown;
}
