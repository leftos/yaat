using System.Collections;
using Avalonia.Controls;
using Avalonia.Threading;
using Yaat.Client.Services;

namespace Yaat.Client.Views;

public partial class SessionReportWindow : Window
{
    private readonly Func<Task<SessionReportDto?>> _reportLoader;
    private readonly Func<string, double, Task>? _showOnTimeline;
    private readonly DispatcherTimer _refreshTimer;
    private bool _refreshing;

    public SessionReportWindow()
        : this(() => Task.FromResult<SessionReportDto?>(null), showOnTimeline: null) { }

    public SessionReportWindow(Func<Task<SessionReportDto?>> reportLoader, Func<string, double, Task>? showOnTimeline)
    {
        _reportLoader = reportLoader;
        _showOnTimeline = showOnTimeline;
        InitializeComponent();

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _refreshTimer.Tick += async (_, _) => await RefreshAsync();

        Button? closeBtn = this.FindControl<Button>("CloseButton");
        closeBtn?.Click += (_, _) => Close();

        Button? refreshBtn = this.FindControl<Button>("RefreshButton");
        refreshBtn?.Click += async (_, _) => await RefreshAsync();

        DataGrid? aircraftGrid = this.FindControl<DataGrid>("AircraftDebriefsGrid");
        Button? showOnTimelineBtn = this.FindControl<Button>("ShowOnTimelineButton");
        if (aircraftGrid is not null && showOnTimelineBtn is not null)
        {
            aircraftGrid.SelectionChanged += (_, _) =>
            {
                showOnTimelineBtn.IsEnabled = _showOnTimeline is not null && aircraftGrid.SelectedItem is AircraftDebriefRow;
            };
            showOnTimelineBtn.Click += async (_, _) =>
            {
                if (_showOnTimeline is not null && aircraftGrid.SelectedItem is AircraftDebriefRow row)
                {
                    await _showOnTimeline(row.Callsign, row.SpawnedAtSeconds);
                }
            };
        }

        Closed += (_, _) => _refreshTimer.Stop();
    }

    public async Task StartAsync()
    {
        await RefreshAsync();
        _refreshTimer.Start();
    }

    private async Task RefreshAsync()
    {
        if (_refreshing)
        {
            return;
        }

        _refreshing = true;
        try
        {
            SessionReportDto? report = await _reportLoader();
            if (report is not null)
            {
                LoadReport(report);
            }
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void LoadReport(SessionReportDto report)
    {
        SetText("GradeText", report.Grade);
        SetText("ScoreText", $"{report.Score}/100");
        ShowGraded(!report.NotGraded);

        var elapsed = TimeSpan.FromSeconds(report.ScenarioElapsedSeconds);
        SetText("ElapsedText", $"Elapsed {elapsed:h\\:mm\\:ss}");
        SetText("UpdatedText", $"Updated {DateTime.Now:T}");
        SetText("ModeText", report.SoloTrainingMode ? "Solo training scoring active" : "Solo training scoring is not active for this session");

        int activeSafety = report.ActiveEvents.Count(e => e.Severity.Equals("Safety", StringComparison.OrdinalIgnoreCase));
        int activeWarning = report.ActiveEvents.Count(e => e.Severity.Equals("Warning", StringComparison.OrdinalIgnoreCase));
        int approaches = report.ApproachReport.Approaches.Count;
        int landed = report.ApproachReport.Approaches.Count(a => a.LandedAtSeconds.HasValue);
        string safety = CountText.Of(activeSafety, "safety issue", "safety issues");
        string warnings = CountText.Of(activeWarning, "warning", "warnings");
        string flown = CountText.Of(approaches, "approach", "approaches");
        SetText("SummaryText", $"{safety}, {warnings}, {flown}, {CountText.Of(landed, "landing", "landings")}.");

        SetItems("ScoreBucketsItems", report.ScoreBuckets.Select(ScoreBucketRow.FromDto).ToList());
        SetItems("CoachingNotesList", report.CoachingNotes);
        SetItems("ActiveEventsGrid", report.ActiveEvents.Select(EventRow.FromDto).ToList());
        SetItems("TimelineGrid", report.Timeline.Select(EventRow.FromDto).ToList());
        SetItems("AircraftDebriefsGrid", report.AircraftDebriefs.Select(AircraftDebriefRow.FromDto).ToList());
        SetItems("ApproachScoresGrid", report.ApproachReport.Approaches);
        SetItems("RunwayStatsGrid", report.ApproachReport.RunwayStats);

        TextBlock? hint = this.FindControl<TextBlock>("AircraftSelectionHint");
        hint?.Text =
            report.AircraftDebriefs.Count == 0
                ? "No aircraft yet. Each one gets a row when it spawns."
                : $"{report.AircraftDebriefs.Count} aircraft tracked. Select one to show it on the timeline.";
    }

    // The window is live: the grade and the bars come back once the student's first command counts.
    private void ShowGraded(bool graded)
    {
        SetVisible("GradeText", graded);
        SetVisible("ScoreText", graded);
        SetVisible("ScoreBucketsItems", graded);
        SetVisible("NotGradedText", !graded);
        SetVisible("NotScoredText", !graded);
    }

    private void SetVisible(string controlName, bool visible)
    {
        Control? control = this.FindControl<Control>(controlName);
        control?.IsVisible = visible;
    }

    private void SetText(string controlName, string value)
    {
        TextBlock? text = this.FindControl<TextBlock>(controlName);
        text?.Text = value;
    }

    // The window fills lists of two kinds: a DataGrid for each tabular list (active events, timeline,
    // aircraft debriefs, approach scores, runway stats) and an ItemsControl for each templated one
    // (the score buckets, and the coaching notes as a ListBox). FindControl<T> throws when the named
    // control is not a T, so the lookup is by Control and the type decides how to fill it.
    private void SetItems(string controlName, IEnumerable items)
    {
        if (this.FindControl<Control>(controlName) is not { } control)
        {
            return;
        }

        if (control is DataGrid grid)
        {
            grid.ItemsSource = items;
        }
        else if (control is ItemsControl listControl)
        {
            listControl.ItemsSource = items;
        }
        else
        {
            throw new InvalidOperationException(
                $"Session report control '{controlName}' is a {control.GetType().Name}, not a DataGrid or ItemsControl"
            );
        }
    }
}
