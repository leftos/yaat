using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Entries;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Toolbar;
using Yaat.Client.Views.Scope.Toolbar.Dcb;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The STARS DCB keys through the Radar's canvas (CRC's Ctrl+F1 to Ctrl+F11 and Ins): with the Radar focused on a STARS
/// profile each opens its DCB page, latches its spinner, hides or shows the bar, recentres, seeds its entry word or answers
/// that YAAT has no such function, and leaves the entry otherwise as it was. Ctrl+F2 then a map number and Enter toggles that
/// video map. On ERAM, or with the focus outside the Radar, the keys do nothing.
/// </summary>
public class ScopeDcbKeyUiTests
{
    private const double HomeLat = 37.62;
    private const double HomeLon = -122.38;

    private static readonly int[] MapIds = [3, 5];

    private sealed record Radar(ScopeViewModel Vm, ScopeHost Host, ScopeView View, Window Window, TextBox Other);

    private static async Task<Radar> ShowStarsRadarAsync()
    {
        MainViewModel main = await ScopeTestFixture.MainAsync();
        main.ScopeMaps.ApplyVideoMapsDtoForTesting(
            new FacilityVideoMapsDto(
                "ZOA",
                "NCT",
                [new StarsAreaDto("A", "Area A", HomeLat, HomeLon, 60, [])],
                [.. MapIds.Select(id => new VideoMapInfoDto($"m{id}", $"Map {id}", $"MAP{id}", [], "A", id, false, false))],
                [new MapGroupDto([3, 5], [])]
            ),
            null,
            null
        );
        var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
        var host = new ScopeHost { DataContext = scope };
        var other = new TextBox();
        var panel = new DockPanel();
        DockPanel.SetDock(other, Dock.Top);
        panel.Children.Add(other);
        panel.Children.Add(host);
        var window = new Window
        {
            Width = 1200,
            Height = 800,
            Content = panel,
        };
        window.Closed += (_, _) => scope.Dispose();
        window.Show();
        main.RunScopeCommand(".scope profile stars");
        Settle(window);
        ScopeView view = Assert.Single(host.GetVisualDescendants().OfType<ScopeView>());
        var radar = new Radar(scope, host, view, window, other);
        FocusCanvas(radar);
        return radar;
    }

    private static void Settle(Window window)
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static void FocusCanvas(Radar r)
    {
        Point? inWindow = r.View.Canvas.TranslatePoint(new Point(5, r.View.Canvas.Bounds.Height - 5), r.Window);
        Assert.NotNull(inWindow);
        r.Window.MouseDown(inWindow.Value, MouseButton.Left);
        r.Window.MouseUp(inWindow.Value, MouseButton.Left);
        Settle(r.Window);
        Assert.True(r.View.Canvas.IsFocused);
    }

    private static StarsDcbBar Bar(Radar r) => Assert.Single(r.Host.GetVisualDescendants().OfType<StarsDcbBar>());

    private static List<bool> WatchHandled(Radar r)
    {
        var handled = new List<bool>();
        r.View.AddHandler(InputElement.KeyDownEvent, (_, e) => handled.Add(e.Handled), RoutingStrategies.Bubble, handledEventsToo: true);
        return handled;
    }

    // The Radar's action modifier: Cmd on macOS, where the table reads Cmd as the rows' Ctrl, else Ctrl.
    private static readonly RawInputModifiers ActionModifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    // Presses key; a Ctrl in modifiers is pressed as the platform's action modifier (ActionModifier).
    private static void Press(Radar r, Key key, RawInputModifiers modifiers = RawInputModifiers.Control)
    {
        RawInputModifiers held = modifiers.HasFlag(RawInputModifiers.Control)
            ? ((modifiers & ~RawInputModifiers.Control) | ActionModifier)
            : modifiers;
        r.Window.DispatchKey(key, held);
        Settle(r.Window);
    }

    private static void Type(Radar r, string text)
    {
        r.Window.KeyTextInput(text);
        Settle(r.Window);
    }

    private static async Task EnterAsync(Radar r)
    {
        Press(r, Key.Enter, RawInputModifiers.None);
        await r.Vm.LastEntryRun;
        Settle(r.Window);
    }

    private static bool IsMapOn(Radar r, int starsId) => r.Vm.MapToggles.Single(t => t.StarsId == starsId).IsOn;

    private static async Task RunAsync(Func<Radar, Task> test)
    {
        Radar r = await ShowStarsRadarAsync();
        try
        {
            await test(r);
        }
        finally
        {
            r.Window.Close();
        }
    }

    // A key that opens a DCB page: the page shows, the key is taken, and the typed entry stays.
    private static Task AssertOpensPage(Key key, RawInputModifiers modifiers, StarsDcbPage page) =>
        RunAsync(r =>
        {
            Type(r, "AB");
            List<bool> handled = WatchHandled(r);

            Press(r, key, modifiers);

            Assert.Equal([true], handled);
            Assert.Equal(page, Bar(r).Page);
            Assert.Equal("AB", r.Vm.EntryText);
            return Task.CompletedTask;
        });

    [AvaloniaFact]
    public Task CtrlF1_Recentres_AndShowsNothing() =>
        RunAsync(r =>
        {
            r.Vm.CenterLat = HomeLat + 1;
            Type(r, "AB");

            Press(r, Key.F1);

            Assert.Equal(HomeLat, r.Vm.CenterLat, 6);
            Assert.Null(r.Vm.EntryResponse);
            Assert.Equal("AB", r.Vm.EntryText);
            return Task.CompletedTask;
        });

    [AvaloniaFact]
    public Task CtrlF2_OpensTheMapsPage_AndSeedsTheMapsEntry() =>
        RunAsync(r =>
        {
            Type(r, "AB");
            List<bool> handled = WatchHandled(r);

            Press(r, Key.F2);

            Assert.Equal([true], handled);
            Assert.Equal(StarsDcbPage.Maps, Bar(r).Page);
            Assert.True(r.Vm.IsBarSubmenuOpen);
            Assert.Equal("MAPS", r.Vm.EntryKey?.Command);
            return Task.CompletedTask;
        });

    [AvaloniaFact]
    public Task CtrlF2_AMapNumber_AndEnter_TogglesThatMap_AndClosesTheMapsPage() =>
        RunAsync(async r =>
        {
            bool before = IsMapOn(r, 3);

            Press(r, Key.F2);
            Type(r, "3");
            await EnterAsync(r);

            Assert.Equal(!before, IsMapOn(r, 3));
            Assert.Equal(StarsDcbPage.Main, Bar(r).Page);
            Assert.False(r.Vm.IsBarSubmenuOpen);

            Press(r, Key.F2);
            Type(r, "3");
            await EnterAsync(r);

            Assert.Equal(before, IsMapOn(r, 3));
            Assert.Equal(StarsDcbPage.Main, Bar(r).Page);
        });

    /// <summary>A MAPS entry that toggles its map is accepted, and a STARS acceptance shows nothing, as CRC's does.</summary>
    [AvaloniaFact]
    public Task StarsMaps_Accepted_ShowsNothing() =>
        RunAsync(async r =>
        {
            bool before = IsMapOn(r, 3);

            Press(r, Key.F2);
            Type(r, "3");
            await EnterAsync(r);

            Assert.Equal(!before, IsMapOn(r, 3));
            Assert.Null(r.Vm.EntryResponse);
        });

    [AvaloniaFact]
    public Task CtrlF2_ANumberNoMapHas_AnswersIllMap() =>
        RunAsync(async r =>
        {
            Press(r, Key.F2);
            Type(r, "99");
            await EnterAsync(r);

            Assert.Equal(ScopeResponseKind.Error, r.Vm.EntryResponse?.Kind);
            Assert.Equal(StarsErrorText.IllegalMap, r.Vm.EntryResponse?.Message);
            Assert.Equal(StarsDcbPage.Maps, Bar(r).Page);
            Assert.True(r.Vm.IsBarSubmenuOpen);
        });

    [AvaloniaFact]
    public Task CtrlF2_ThenEsc_ClosesTheMapsPage_AndClearsTheEntry() =>
        RunAsync(r =>
        {
            Press(r, Key.F2);

            Press(r, Key.Escape, RawInputModifiers.None);

            Assert.Equal(StarsDcbPage.Main, Bar(r).Page);
            Assert.False(r.Vm.IsBarSubmenuOpen);
            Assert.Equal("", r.Vm.EntryText);
            return Task.CompletedTask;
        });

    [AvaloniaFact]
    public Task CtrlF3_OpensTheBritePage() => AssertOpensPage(Key.F3, RawInputModifiers.Control, StarsDcbPage.Brite);

    [AvaloniaFact]
    public Task CtrlF5_OpensTheCharSizePage() => AssertOpensPage(Key.F5, RawInputModifiers.Control, StarsDcbPage.CharSize);

    [AvaloniaFact]
    public Task CtrlF7_ShowsTheAuxPage() => AssertOpensPage(Key.F7, RawInputModifiers.Control, StarsDcbPage.Aux);

    [AvaloniaFact]
    public Task Insert_OpensThePrefPage() => AssertOpensPage(Key.Insert, RawInputModifiers.None, StarsDcbPage.Pref);

    [AvaloniaFact]
    public Task CtrlF7_Twice_ReturnsToTheMainPage() =>
        RunAsync(r =>
        {
            Press(r, Key.F7);
            Press(r, Key.F7);

            Assert.Equal(StarsDcbPage.Main, Bar(r).Page);
            return Task.CompletedTask;
        });

    [AvaloniaFact]
    public Task CtrlF8_HidesTheBar_AndASecondShowsItAgain() =>
        RunAsync(r =>
        {
            Type(r, "AB");

            Press(r, Key.F8);

            Assert.True(r.Vm.IsBarHidden);
            Assert.Equal("AB", r.Vm.EntryText);

            Press(r, Key.F8);

            Assert.False(r.Vm.IsBarHidden);
            return Task.CompletedTask;
        });

    [AvaloniaFact]
    public Task CtrlF9_LatchesTheRrSpinner_TheWheelStepsIt_AndEscUnlatches() =>
        RunAsync(r =>
        {
            Type(r, "AB");
            int before = r.Vm.RangeRingSizeNm;

            Press(r, Key.F9);

            StarsDcbBar bar = Bar(r);
            DcbTile rr = bar.Tiles[bar.Entries.ToList().FindIndex(e => e.Button == ScopeButtonId.RrSize)];
            Assert.True(rr.IsLatched);
            Assert.True(r.Vm.IsBarSpinnerLatched);
            Assert.Equal("AB", r.Vm.EntryText);

            r.Window.MouseWheel(new Point(600, 400), new Vector(0, 1));
            Settle(r.Window);
            Assert.NotEqual(before, r.Vm.RangeRingSizeNm);

            Press(r, Key.Escape, RawInputModifiers.None);

            Assert.False(rr.IsLatched);
            Assert.False(r.Vm.IsBarSpinnerLatched);
            Assert.Equal(before, r.Vm.RangeRingSizeNm);
            return Task.CompletedTask;
        });

    [AvaloniaFact]
    public Task CtrlF10_SeedsTheRangeEntry() =>
        RunAsync(r =>
        {
            Type(r, "AB");

            Press(r, Key.F10);

            Assert.Equal("RANGE", r.Vm.EntryKey?.Command);
            return Task.CompletedTask;
        });

    [AvaloniaTheory]
    [InlineData(Key.F4, "LDR")]
    [InlineData(Key.F11, "WX")]
    public Task AKeyWithNoYaatFunction_AnswersNotSupported_AndLeavesTheEntry(Key key, string label) =>
        RunAsync(r =>
        {
            Type(r, "AB");
            List<bool> handled = WatchHandled(r);

            Press(r, key);

            Assert.Equal([true], handled);
            Assert.Equal(ScopeResponseKind.Error, r.Vm.EntryResponse?.Kind);
            Assert.Equal(StarsErrorText.NotSupported, r.Vm.EntryResponse?.Message);
            Assert.Equal(label, r.Vm.EntryResponse?.Echo);
            Assert.Equal("AB", r.Vm.EntryText);
            Assert.Equal(StarsDcbPage.Main, Bar(r).Page);
            return Task.CompletedTask;
        });

    [AvaloniaFact]
    public Task OnEram_TheCtrlFunctionKeys_DoNothing() =>
        RunAsync(r =>
        {
            r.Vm.Main.RunScopeCommand(".scope profile eram");
            Settle(r.Window);
            FocusCanvas(r);
            double lat = HomeLat + 1;
            r.Vm.CenterLat = lat;
            List<bool> handled = WatchHandled(r);

            Key[] keys = [.. Enumerable.Range(0, 11).Select(i => Key.F1 + i)];
            foreach (Key key in keys)
            {
                Press(r, key);
            }

            Assert.Equal(keys.Length, handled.Count);
            Assert.All(handled, Assert.False);
            Assert.Equal("", r.Vm.EntryText);
            Assert.Null(r.Vm.EntryResponse);
            Assert.False(r.Vm.IsBarHidden);
            Assert.Equal(lat, r.Vm.CenterLat, 6);
            return Task.CompletedTask;
        });

    /// <summary>
    /// On Mixed with no track selected the keys act as STARS keys, but the Scope shows the classic bar, not the STARS DCB: a key
    /// that opens a DCB page or latches its spinner answers NOT SUPPORTED, and Ctrl+F2 still seeds the MAPS entry. Ins is ERAM's
    /// insert toggle there (ScopeEntryTests); with a STARS-owned track selected it answers NOT SUPPORTED as PREF SET.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(Key.F2, RawInputModifiers.Control, "MAPS", "MAPS", "")]
    [InlineData(Key.F3, RawInputModifiers.Control, "BRITE", null, "AB")]
    [InlineData(Key.F5, RawInputModifiers.Control, "CHAR SIZE", null, "AB")]
    [InlineData(Key.F7, RawInputModifiers.Control, "SHIFT", null, "AB")]
    [InlineData(Key.F9, RawInputModifiers.Control, "RNG RING", null, "AB")]
    public Task OnMixed_ADcbPageOrSpinnerKey_AnswersNotSupported(Key key, RawInputModifiers modifiers, string label, string? command, string entry) =>
        RunAsync(r =>
        {
            r.Vm.Main.RunScopeCommand(".scope profile mixed");
            Settle(r.Window);
            FocusCanvas(r);
            Type(r, "AB");
            List<bool> handled = WatchHandled(r);

            Press(r, key, modifiers);

            Assert.Equal([true], handled);
            Assert.Empty(r.Host.GetVisualDescendants().OfType<StarsDcbBar>());
            Assert.Equal(ScopeResponseKind.Error, r.Vm.EntryResponse?.Kind);
            Assert.Equal(StarsErrorText.NotSupported, r.Vm.EntryResponse?.Message);
            Assert.Equal(label, r.Vm.EntryResponse?.Echo);
            Assert.Equal((command, entry), (r.Vm.EntryKey?.Command, r.Vm.EntryText));
            Assert.False(r.Vm.IsBarSubmenuOpen);
            Assert.False(r.Vm.IsBarSpinnerLatched);
            return Task.CompletedTask;
        });

    [AvaloniaFact]
    public Task WithTheFocusOutsideTheRadar_CtrlF2_DoesNothing() =>
        RunAsync(r =>
        {
            Assert.True(r.Other.Focus());
            Dispatcher.UIThread.RunJobs();

            Press(r, Key.F2);

            Assert.Equal("", r.Vm.EntryText);
            Assert.Equal(StarsDcbPage.Main, Bar(r).Page);
            Assert.False(r.Vm.IsBarSubmenuOpen);
            return Task.CompletedTask;
        });
}
