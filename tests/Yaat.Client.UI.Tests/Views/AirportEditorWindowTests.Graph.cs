using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Authoring;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Graph toggle shows the issues panel and hides it again, the status bar counts the live issues (amber while there
/// are any), and a click on an issue row centres the map on the issue.
/// </summary>
public partial class AirportEditorWindowTests
{
    [AvaloniaFact]
    public async Task TheGraphToggle_ShowsTheIssuesPanel_TheStatusBarCountsTheIssues_AndARowClickZoomsToTheIssue()
    {
        using var downloader = new AirportLayoutDownloader();
        AirportEditorWindow window = NewWindow(downloader);
        try
        {
            await ShowAndOpenOakAsync(window);
            ToggleButton toggle = window.FindControl<ToggleButton>("GraphToggle")!;
            Border panel = window.FindControl<Border>("IssuesPanel")!;
            TextBlock count = window.FindControl<TextBlock>("IssueCountText")!;
            Assert.Equal("Graph", toggle.Content);
            Assert.False(toggle.IsChecked);
            Assert.False(panel.IsVisible);
            Assert.Equal("No issues", count.Text);
            Assert.False(window.FindControl<Border>("ValidatingChip")!.IsVisible);
            Assert.False(window.FindControl<Border>("ParseFailedChip")!.IsVisible);
            Assert.DoesNotContain("amber", count.Classes);

            toggle.IsChecked = true;
            MainWindowHost.Pump();

            Assert.True(window.ViewModel.ShowGraph);
            Assert.True(panel.IsVisible);

            AirportEditorViewModel viewModel = window.ViewModel;
            int stand = viewModel.Document!.Features.Select((f, i) => (f, i)).First(x => x.f.FeatureType == "parking").i;
            viewModel.MoveFeature(stand, new MapPosition(-122.0, 37.9));
            await viewModel.ValidationLoad;
            MainWindowHost.Pump();

            Assert.Equal("1 issue", count.Text);
            Assert.Contains("amber", count.Classes);
            Assert.Equal("Issues (1)", window.FindControl<TextBlock>("IssuesHeaderText")!.Text);
            Button row = Assert.Single(panel.GetVisualDescendants().OfType<Button>(), b => b.Name == "IssueRowButton");
            AirportEditorIssueRow issue = Assert.IsType<AirportEditorIssueRow>(row.DataContext);

            row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            MainWindowHost.Pump();

            AirportEditorCanvas canvas = window.FindControl<AirportEditorCanvas>("MapCanvas")!;
            Assert.Equal(issue.Position!.Value.Lat, canvas.Viewport.CenterLat, 9);
            Assert.Equal(issue.Position.Value.Lon, canvas.Viewport.CenterLon, 9);

            toggle.IsChecked = false;
            MainWindowHost.Pump();

            Assert.False(panel.IsVisible);
            Assert.Equal("1 issue", count.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AParseFailure_ShowsTheParseFailedChip_AndNotValidating()
    {
        var failure = new AirportMapValidationResult(null, [new AirportMapIssue("parse-failure", "the airport map could not be parsed: boom", null)]);
        using var downloader = new AirportLayoutDownloader();
        AirportEditorWindow window = WindowWith(downloader, (_, _) => Task.FromResult(new AirportEditorValidationOutcome(failure, null)));
        try
        {
            await ShowAndOpenOakAsync(window);

            Assert.True(window.FindControl<Border>("ParseFailedChip")!.IsVisible);
            Assert.False(window.FindControl<Border>("ValidatingChip")!.IsVisible);
            Assert.Equal("1 issue", window.FindControl<TextBlock>("IssueCountText")!.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheValidatingChip_ShowsWhileARunIsHeld_AndGoesWhenItPublishes()
    {
        var held = new TaskCompletionSource<AirportEditorValidationOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clean = new AirportEditorValidationOutcome(new AirportMapValidationResult(null, []), null);
        int runs = 0;
        using var downloader = new AirportLayoutDownloader();
        AirportEditorWindow window = WindowWith(downloader, (_, _) => (Interlocked.Increment(ref runs) == 1) ? Task.FromResult(clean) : held.Task);
        try
        {
            await ShowAndOpenOakAsync(window);
            Border chip = window.FindControl<Border>("ValidatingChip")!;
            Assert.False(chip.IsVisible);

            window.ViewModel.AddFeature("taxiway", [new MapPosition(-122.2, 37.7), new MapPosition(-122.21, 37.71)]);
            MainWindowHost.Pump();

            Assert.True(chip.IsVisible);

            held.SetResult(clean);
            await window.ViewModel.ValidationLoad;
            MainWindowHost.Pump();

            Assert.False(chip.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    private static AirportEditorWindow WindowWith(
        AirportLayoutDownloader downloader,
        Func<AirportEditorValidationTarget, CancellationToken, Task<AirportEditorValidationOutcome>> work
    ) =>
        new(
            new UserPreferences(),
            _ => new AirportEditorViewModel(new AirportMapSourceLoader(downloader), new OakPrompts(), NoAirportImagery.Instance, null)
            {
                ValidationWork = work,
            },
            new TileStub(serveFirst: 0).CreateCache
        );
}
