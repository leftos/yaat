using Xunit;
using Yaat.Client.Services;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The Scenario Metrics view model over a text session and the preferences: it recomputes the metrics when refreshed and
/// when undo or redo replaces the document, keeps the interval and the shown cards between sessions, and never writes a
/// stale hidden list over one the Settings window reset behind it.
/// </summary>
public class ScenarioMetricsViewModelTests
{
    [Fact]
    public void Edit_ChangesTheCounts_AfterRefresh()
    {
        ScenarioEditSession session = Session(0, 60);
        var preferences = new UserPreferences();
        var viewModel = new ScenarioMetricsViewModel(session, preferences);
        try
        {
            Assert.Equal(2, CountOf(viewModel, "Aircraft type", "B738"));

            Assert.True(session.Edit("Retype an aircraft", scenario => scenario.Aircraft[0].AircraftType = "C172"));
            viewModel.Refresh();

            Assert.Equal(1, CountOf(viewModel, "Aircraft type", "B738"));
            Assert.Equal(1, CountOf(viewModel, "Aircraft type", "C172"));
            Assert.Equal(2, viewModel.Result.Summary.Total);
        }
        finally
        {
            viewModel.Dispose();
        }
    }

    [Fact]
    public void Undo_ChangesThemBack()
    {
        ScenarioEditSession session = Session(0, 60);
        var preferences = new UserPreferences();
        var viewModel = new ScenarioMetricsViewModel(session, preferences);
        try
        {
            Assert.True(session.Edit("Retype an aircraft", scenario => scenario.Aircraft[0].AircraftType = "C172"));
            viewModel.Refresh();
            Assert.Equal(1, CountOf(viewModel, "Aircraft type", "B738"));

            Assert.True(session.Undo());

            Assert.Equal(2, CountOf(viewModel, "Aircraft type", "B738"));
            Assert.Equal(0, CountOf(viewModel, "Aircraft type", "C172"));
        }
        finally
        {
            viewModel.Dispose();
        }
    }

    [Fact]
    public void IntervalChange_Recomputes_AndPersists()
    {
        ScenarioEditSession session = Session(0, 3600);
        var preferences = new UserPreferences();
        int keptInterval = preferences.ScenarioMetricsIntervalMinutes;
        var viewModel = new ScenarioMetricsViewModel(session, preferences);
        try
        {
            Assert.Equal(2, viewModel.Result.IntervalRates.Count);

            viewModel.IntervalMinutes = 60;

            Assert.Equal([0, 3600], [.. viewModel.Result.IntervalRates.Select(bucket => bucket.StartSeconds)]);
            Assert.Equal(60, preferences.ScenarioMetricsIntervalMinutes);

            var reloaded = new ScenarioMetricsViewModel(session, preferences);
            try
            {
                Assert.Equal(60, reloaded.IntervalMinutes);
            }
            finally
            {
                reloaded.Dispose();
            }
        }
        finally
        {
            viewModel.Dispose();
            preferences.SetScenarioMetricsIntervalMinutes(keptInterval);
        }
    }

    [Fact]
    public void HiddenCards_Persist()
    {
        ScenarioEditSession session = Session(0, 60);
        var preferences = new UserPreferences();
        preferences.SetScenarioMetricsHiddenCards([]);
        var viewModel = new ScenarioMetricsViewModel(session, preferences);
        try
        {
            MetricCardViewModel card = viewModel.Cards.Single(c => c.Title == "Aircraft type");
            card.IsShown = false;

            Assert.Contains("Aircraft Type", preferences.ScenarioMetricsHiddenCards);
            Assert.DoesNotContain(viewModel.VisibleCards, visible => visible.Title == "Aircraft type");

            var reloaded = new ScenarioMetricsViewModel(session, preferences);
            try
            {
                Assert.False(reloaded.Cards.Single(c => c.Title == "Aircraft type").IsShown);
                Assert.DoesNotContain(reloaded.VisibleCards, visible => visible.Title == "Aircraft type");
            }
            finally
            {
                reloaded.Dispose();
            }

            viewModel.ShowAllCards();

            Assert.Empty(preferences.ScenarioMetricsHiddenCards);
            Assert.Equal(viewModel.Cards.Count, viewModel.VisibleCards.Count);
        }
        finally
        {
            viewModel.Dispose();
        }
    }

    [Fact]
    public void RateCards_KeepTheirStoredKeys()
    {
        // The keys earlier versions wrote; preferences.json holds them, so they never follow a title.
        string[] stored = ["Hourly Rate", "Rate Per Interval"];
        string[] titles = [ScenarioMetricsViewModel.HourlyRateTitle, ScenarioMetricsViewModel.RatePerIntervalTitle];
        var preferences = new UserPreferences();
        preferences.SetScenarioMetricsHiddenCards(stored);
        var viewModel = new ScenarioMetricsViewModel(Session(0, 60), preferences);
        try
        {
            Assert.Equal(titles, viewModel.Cards.Where(c => !c.IsShown).Select(c => c.Title).Order(StringComparer.Ordinal));

            viewModel.ShowAllCards();
            Assert.Empty(preferences.ScenarioMetricsHiddenCards);
            foreach (MetricCardViewModel card in viewModel.Cards.Where(c => titles.Contains(c.Title)))
            {
                card.IsShown = false;
            }

            Assert.Equal(stored, preferences.ScenarioMetricsHiddenCards);
        }
        finally
        {
            viewModel.Dispose();
            preferences.SetScenarioMetricsHiddenCards([]);
        }
    }

    [Fact]
    public void AToggleAfterAReset_DoesNotRestoreTheResetCards()
    {
        ScenarioEditSession session = Session(0, 60);
        var preferences = new UserPreferences();
        preferences.SetScenarioMetricsHiddenCards(["Aircraft Type"]);
        var viewModel = new ScenarioMetricsViewModel(session, preferences);
        try
        {
            Assert.False(viewModel.Cards.Single(c => c.Title == "Aircraft type").IsShown);

            // The Settings window's Reset clears the stored list while this window is open.
            preferences.SetScenarioMetricsHiddenCards([]);
            viewModel.Cards.Single(c => c.Title == "Difficulty").IsShown = false;

            Assert.Equal(["Difficulty"], preferences.ScenarioMetricsHiddenCards);
        }
        finally
        {
            viewModel.Dispose();
        }
    }

    private static ScenarioEditSession Session(params int[] spawnDelays)
    {
        var scenario = new Scenario
        {
            Id = "metrics-test",
            Name = "Metrics test",
            ArtccId = "ZOA",
        };
        for (int i = 0; i < spawnDelays.Length; i++)
        {
            scenario.Aircraft.Add(
                new ScenarioAircraft
                {
                    Id = $"A{i}",
                    AircraftId = $"A{i}",
                    AircraftType = "B738",
                    SpawnDelay = spawnDelays[i],
                    StartingConditions = new StartingConditions { Type = StartingConditionKinds.OnFinal },
                    FlightPlan = new ScenarioFlightPlan { Departure = "OAK", Destination = "SFO" },
                }
            );
        }

        return ScenarioEditSession.OverText("ZOA", "metrics-test", ScenarioDocument.FromScenario(scenario).Write());
    }

    private static int CountOf(ScenarioMetricsViewModel viewModel, string title, string label) =>
        viewModel.Result.CountCards.Single(card => card.Title == title).Entries.SingleOrDefault(entry => entry.Label == label)?.Count ?? 0;
}
