using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// YAAT-712: Scenario › Session Report failed with "Expected control 'ScoreBucketsItems' to be 'Avalonia.Controls.DataGrid'
/// but it was 'Avalonia.Controls.ItemsControl'." The window must open and fill every list, the non-grid ones included.
/// </summary>
public class Issue712SessionReportWindowTests
{
    private static SessionReportDto MinimalReport() =>
        new(
            SoloTrainingMode: false,
            ScenarioElapsedSeconds: 3317,
            Score: 100,
            Grade: "A",
            ScoreBuckets: [new SoloTrainingScoreBucketDto("Separation", 40, 0)],
            ActiveEvents: [],
            Timeline: [],
            CoachingNotes: ["No findings yet."],
            ApproachReport: new ApproachReportDto([], [], 3317, "N/A"),
            AircraftDebriefs: []
        );

    [AvaloniaFact]
    public async Task Summary_CountsOneFindingInTheSingular()
    {
        List<string> callsigns = [];
        var finding = new SoloTrainingEventDto(
            "1",
            "Separation",
            "Safety",
            "t",
            "d",
            "r",
            1,
            2,
            1,
            true,
            callsigns,
            null,
            null,
            null,
            null,
            null,
            null,
            null
        );
        SessionReportDto report = MinimalReport() with { ActiveEvents = [finding] };
        var window = new SessionReportWindow(() => Task.FromResult<SessionReportDto?>(report), showOnTimeline: null);
        try
        {
            await window.StartAsync();

            Assert.Matches(@"\b1 safety issue\b", window.SummaryText.Text);
            Assert.DoesNotContain("(s)", window.SummaryText.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task StartAsync_FillsScoreBucketsAndCoachingNotes()
    {
        var window = new SessionReportWindow(() => Task.FromResult<SessionReportDto?>(MinimalReport()), showOnTimeline: null);
        try
        {
            await window.StartAsync();

            Assert.Single(window.ScoreBucketsItems.Items);
            Assert.Equal(["No findings yet."], window.CoachingNotesList.Items.Cast<string>());
            Assert.Equal("A", window.GradeText.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartAsync_ShowsTheGradeAndBars_OrThatTheSessionIsNotGraded(bool notGraded)
    {
        SessionReportDto report = MinimalReport() with { SoloTrainingMode = true, NotGraded = notGraded };
        var window = new SessionReportWindow(() => Task.FromResult<SessionReportDto?>(report), showOnTimeline: null);
        try
        {
            await window.StartAsync();

            Assert.Equal(!notGraded, window.GradeText.IsVisible);
            Assert.Equal(!notGraded, window.ScoreText.IsVisible);
            Assert.Equal(!notGraded, window.ScoreBucketsItems.IsVisible);
            Assert.Equal(notGraded, window.NotGradedText.IsVisible);
            Assert.Equal(notGraded, window.NotScoredText.IsVisible);
            Assert.True(window.CoachingNotesList.IsVisible);
            Assert.True(window.ActiveEventsGrid.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Refresh_AfterTheFirstCommand_BringsTheGradeAndBarsBack()
    {
        SessionReportDto report = MinimalReport() with { NotGraded = true };
        var window = new SessionReportWindow(() => Task.FromResult<SessionReportDto?>(report), showOnTimeline: null);
        try
        {
            await window.StartAsync();
            report = report with { NotGraded = false };
            await window.StartAsync();

            Assert.True(window.GradeText.IsVisible);
            Assert.True(window.ScoreBucketsItems.IsVisible);
            Assert.False(window.NotGradedText.IsVisible);
            Assert.False(window.NotScoredText.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }
}
