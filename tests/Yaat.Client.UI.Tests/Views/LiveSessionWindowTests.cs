using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The live-session picker's ARTCC: a person permitted several picks one, whose facility tree is read and which the choice
/// carries. The person's own ARTCC is ZHN here.
/// </summary>
public class LiveSessionWindowTests
{
    private static FacilityTreeDto Tree(string artccId, string towerId, string airportId) =>
        new(
            artccId,
            "Artcc",
            artccId,
            null,
            null,
            [],
            [],
            [
                new FacilityTreeDto(
                    towerId,
                    "AtctTracon",
                    towerId,
                    airportId,
                    null,
                    [],
                    [new PositionSummaryDto($"{towerId}-position", "Local Control", $"{towerId}_TWR", 118_100_000, false)],
                    []
                ),
            ]
        );

    private static FacilityTreeDto? TreeOf(string artccId) =>
        artccId switch
        {
            "ZHN" => Tree("ZHN", "HNL", "PHNL"),
            "ZUA" => Tree("ZUA", "GUM", "PGUM"),
            _ => null,
        };

    private static LiveSessionChoice Choice(string artccId, string towerId, string airportId) =>
        new()
        {
            ArtccId = artccId,
            PositionId = $"{towerId}-position",
            PositionLabel = $"{towerId}_TWR",
            AirportId = airportId,
        };

    private static string? ShownRoot(Window window) =>
        (window.FindControl<TreeView>("FacilityTree")!.Items.OfType<TreeViewItem>().Single().Tag as FacilityTreeDto)?.Id;

    private static Task Ready(LiveSessionWindow window) => HangGuard.AwaitOrHangAsync(window.TreeReady, "the facility tree read");

    // Shows the window over the sources with ZHN as the own ARTCC, and hands the body the answer it closes with.
    private static async Task WithWindowAsync(
        LiveSessionSources sources,
        LiveSessionChoice? last,
        Func<LiveSessionWindow, Task<LiveSessionChoice?>, Task> body
    )
    {
        var prefs = new UserPreferences();
        prefs.SetArtccId("ZHN");
        if (last is not null)
        {
            prefs.SetLastLiveSession(last);
        }

        var owner = new Window();
        owner.Show();
        try
        {
            var window = new LiveSessionWindow(prefs, sources);
            Task<LiveSessionChoice?> answer = DialogPresenter.ShowModalAsync<LiveSessionChoice?>(window, owner);
            Dispatcher.UIThread.RunJobs();
            await Ready(window);
            await body(window, answer);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(false, "ZHN")]
    [InlineData(true, "ZHN", "ZUA")]
    public async Task TheSelector_StandsOnlyWithSeveralPermitted(bool shown, params string[] permitted) =>
        await WithWindowAsync(
            new LiveSessionSources(permitted, artcc => Task.FromResult(TreeOf(artcc))),
            last: null,
            (window, _) =>
            {
                Assert.Equal(shown, window.FindControl<Control>("ArtccSelectorPanel")!.IsVisible);
                Assert.Equal("ZHN", ShownRoot(window));
                return Task.CompletedTask;
            }
        );

    [AvaloniaFact]
    public async Task PickingAnother_ReadsItsTree_AndTheChoiceCarriesIt()
    {
        List<string> asked = [];
        var sources = new LiveSessionSources(
            ["ZHN", "ZUA"],
            artcc =>
            {
                asked.Add(artcc);
                return Task.FromResult(TreeOf(artcc));
            }
        );

        await WithWindowAsync(
            sources,
            Choice("ZHN", "HNL", "PHNL"),
            async (window, answer) =>
            {
                Button start = window.FindControl<Button>("StartButton")!;
                Assert.True(start.IsEnabled);

                window.FindControl<ComboBox>("ArtccSelector")!.SelectedItem = "ZUA";
                await Ready(window);
                Assert.Equal(["ZHN", "ZUA"], asked);
                Assert.Equal("ZUA", ShownRoot(window));
                Assert.False(start.IsEnabled);

                TreeViewItem root = window.FindControl<TreeView>("FacilityTree")!.Items.OfType<TreeViewItem>().Single();
                window.FindControl<TreeView>("FacilityTree")!.SelectedItem = root.Items.OfType<TreeViewItem>().Single();
                window.FindControl<ListBox>("PositionList")!.SelectedIndex = 0;
                Dispatcher.UIThread.RunJobs();
                start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                LiveSessionChoice? choice = await answer;
                Assert.Equal("ZUA", choice!.ArtccId);
                Assert.Equal("GUM-position", choice.PositionId);
                Assert.Equal("ZUA", LiveSessionRequestDto.For(choice).ArtccId);
            }
        );
    }

    // The first ARTCC answers after the second was picked: its late tree must not replace the second's.
    [AvaloniaFact]
    public async Task TheAnswerForAnArtccSinceLeft_IsDropped()
    {
        var late = new TaskCompletionSource<FacilityTreeDto?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sources = new LiveSessionSources(["ZHN", "ZUA"], artcc => artcc == "ZUA" ? late.Task : Task.FromResult(TreeOf(artcc)));

        await WithWindowAsync(
            sources,
            last: null,
            async (window, _) =>
            {
                ComboBox selector = window.FindControl<ComboBox>("ArtccSelector")!;
                selector.SelectedItem = "ZUA";
                Task left = window.TreeReady;
                Assert.Null(ShownRoot(window));
                selector.SelectedItem = "ZHN";
                await Ready(window);
                late.SetResult(TreeOf("ZUA"));
                await HangGuard.AwaitOrHangAsync(left, "the late facility tree read");

                Assert.Equal("ZHN", ShownRoot(window));
            }
        );
    }

    [AvaloniaTheory]
    [InlineData("ZUA", "ZUA")]
    [InlineData("ZOA", "ZHN")]
    public async Task TheWindow_OpensOnTheLastChoicesArtcc_WhenStillPermitted(string lastArtcc, string expected) =>
        await WithWindowAsync(
            new LiveSessionSources(["ZHN", "ZUA"], artcc => Task.FromResult(TreeOf(artcc))),
            Choice(lastArtcc, "GUM", "PGUM"),
            (window, _) =>
            {
                Assert.Equal(expected, ShownRoot(window));
                Assert.Equal(expected == lastArtcc, window.FindControl<ListBox>("PositionList")!.SelectedItem is not null);
                return Task.CompletedTask;
            }
        );

    // Version before the choice kept its ARTCC: the person's own is meant.
    [AvaloniaFact]
    public async Task AnOldSavedChoiceWithoutAnArtcc_StillLoads_AsTheOwnOnes()
    {
        new UserPreferences().SetLastLiveSession(Choice("ZUA", "HNL", "PHNL"));
        JsonNode saved = JsonNode.Parse(await File.ReadAllTextAsync(UserPreferences.FilePath, TestContext.Current.CancellationToken))!;
        Assert.True(saved["lastLiveSession"]!.AsObject().Remove("artccId"));
        await File.WriteAllTextAsync(UserPreferences.FilePath, saved.ToJsonString(), TestContext.Current.CancellationToken);

        await WithWindowAsync(
            new LiveSessionSources(["ZUA", "ZHN"], artcc => Task.FromResult(TreeOf(artcc))),
            last: null,
            (window, _) =>
            {
                Assert.Equal("ZHN", ShownRoot(window));
                Assert.NotNull(window.FindControl<ListBox>("PositionList")!.SelectedItem);
                return Task.CompletedTask;
            }
        );
    }

    [AvaloniaFact]
    public async Task WithNoPermittedList_TheOwnArtccIsRead()
    {
        await WithWindowAsync(
            new LiveSessionSources([], artcc => Task.FromResult(TreeOf(artcc))),
            last: null,
            (window, _) =>
            {
                Assert.Equal("ZHN", ShownRoot(window));
                Assert.False(window.FindControl<Control>("ArtccSelectorPanel")!.IsVisible);
                return Task.CompletedTask;
            }
        );
    }
}
