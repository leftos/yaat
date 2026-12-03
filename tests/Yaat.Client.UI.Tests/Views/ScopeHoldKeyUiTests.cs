using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Entries;
using Yaat.Client.Views.Scope.Profiles;
using static Yaat.Client.UI.Tests.Helpers.ScopeTestFixture;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Radar hold keys through the canvas: F1 held on STARS shows each track's beacon code in place of its callsign, F10 held on
/// ERAM shows the type on line 4. Each readout goes with its own key's release (whatever modifiers are down then); the canvas
/// losing the keyboard, the window deactivating, the view leaving the window, its DataContext changing or a profile change ends
/// both. A modified press holds nothing, ERAM's F1 still seeds QF, and on Mixed the selected track's dialect decides, the two
/// readouts held independently; with no track selected F1 seeds QF and F10 holds the type readout.
/// </summary>
public class ScopeHoldKeyUiTests
{
    private const string Callsign = "UAL238";
    private const string StarsCallsign = "AAL1";
    private const string EramCallsign = "UAL2";

    private sealed record Scope(MainViewModel Main, ScopeViewModel Vm, ScopeView View, Window Window, TextBox Other, DockPanel Panel);

    private static async Task<Scope> ShowScopeAsync(ScopeProfileKind profile)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        scope.ProfileKind = profile;
        scope.CenterLat = 37.7;
        scope.CenterLon = -122.2;
        var view = new ScopeView { DataContext = scope };
        var other = new TextBox();
        var panel = new DockPanel();
        DockPanel.SetDock(other, Dock.Top);
        panel.Children.Add(other);
        panel.Children.Add(view);
        var window = new Window
        {
            Width = 800,
            Height = 600,
            Content = panel,
        };
        window.Closed += (_, _) => scope.Dispose();
        window.Show();
        Settle(window);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        return new Scope(main, scope, view, window, other, panel);
    }

    private static void Settle(Window window)
    {
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static void FocusCanvas(Scope s)
    {
        Point? inWindow = s.View.Canvas.TranslatePoint(new Point(4, s.View.Canvas.Bounds.Height - 4), s.Window);
        Assert.NotNull(inWindow);
        s.Window.MouseDown(inWindow.Value, MouseButton.Left);
        s.Window.MouseUp(inWindow.Value, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.True(s.View.Canvas.IsFocused);
    }

    private static void Type(Scope s, string text)
    {
        s.Window.KeyTextInput(text);
        Settle(s.Window);
    }

    private static List<bool> WatchHandled(ScopeView view)
    {
        var handled = new List<bool>();
        view.AddHandler(InputElement.KeyDownEvent, (_, e) => handled.Add(e.Handled), RoutingStrategies.Bubble, handledEventsToo: true);
        return handled;
    }

    private static void Release(Scope s, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        s.Window.KeyReleaseQwerty(key, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private static void AssertNoReadout(Scope s)
    {
        Assert.False(s.View.Canvas.IsReadoutHeld(ScopeHoldKind.BeaconReadout));
        Assert.False(s.View.Canvas.IsReadoutHeld(ScopeHoldKind.TypeReadout));
    }

    // A field of one track's block, empty when not laid out: an empty field takes no cell.
    private static string FieldOf(Scope s, string callsign, ScopeFieldSlot slot) =>
        Assert
            .Single(s.View.Canvas.CurrentFrame.Tracks, t => t.Aircraft.Callsign == callsign)
            .Block.Fields.Where(f => f.Slot == slot)
            .Select(f => f.Text)
            .FirstOrDefault()
        ?? "";

    private static string FieldText(Scope s, ScopeFieldSlot slot) =>
        Assert.Single(Assert.Single(s.View.Canvas.CurrentFrame.Tracks).Block.Fields, f => f.Slot == slot).Text;

    // Line 4's notes cell (the type fallback), empty when not laid out: an empty field takes no cell.
    private static string Line4Notes(Scope s) =>
        Assert
            .Single(s.View.Canvas.CurrentFrame.Tracks)
            .Block.Fields.Where(f => f.Slot == ScopeFieldSlot.Line4Notes)
            .Select(f => f.Text)
            .FirstOrDefault()
        ?? "";

    private static AircraftModel AddBeaconTrack(Scope s, uint beacon)
    {
        AircraftModel ac = AddAircraft(s.Main, Callsign, 5000);
        ac.BeaconCode = beacon;
        Dispatcher.UIThread.RunJobs();
        return ac;
    }

    private static async Task<Scope> StarsWithF1HeldAsync()
    {
        Scope s = await ShowScopeAsync(ScopeProfileKind.Stars);
        AddBeaconTrack(s, 4521);
        FocusCanvas(s);
        s.Window.DispatchKey(Key.F1);
        Assert.True(s.View.Canvas.IsReadoutHeld(ScopeHoldKind.BeaconReadout));
        return s;
    }

    // A Mixed scope with 4TH LINE off, a STARS-owned AAL1 squawking 4521 and an ERAM-owned UAL2, the canvas focused.
    private static async Task<Scope> MixedWithTypeOffAsync()
    {
        Scope s = await ShowScopeAsync(ScopeProfileKind.Mixed);
        PickLook(s.Main, ScopeTemplates.MixedId);
        Assert.Equal(ScopeTemplates.MixedId, s.Vm.TemplateId);
        s.Vm.DbSettings = s.Vm.DbSettings with { Line4 = false };
        AircraftModel stars = AddAircraft(s.Main, StarsCallsign, 5000);
        stars.OwnerSectorCode = "1A";
        stars.BeaconCode = 4521;
        AircraftModel eram = AddAircraft(s.Main, EramCallsign, 25000);
        eram.Owner = "OAK_36_CTR";
        eram.OwnerSectorCode = "C36";
        Dispatcher.UIThread.RunJobs();
        FocusCanvas(s);
        s.Main.SelectedAircraft = null;
        Dispatcher.UIThread.RunJobs();
        AssertNothingReadOut(s);
        return s;
    }

    // F1 with the STARS-owned track selected, then F10 with the ERAM-owned one: both readouts held.
    private static async Task<Scope> MixedWithBothHeldAsync()
    {
        Scope s = await MixedWithTypeOffAsync();
        s.Main.SelectedAircraft = Assert.Single(s.Main.Aircraft, a => a.Callsign == StarsCallsign);
        s.Window.DispatchKey(Key.F1);
        s.Main.SelectedAircraft = Assert.Single(s.Main.Aircraft, a => a.Callsign == EramCallsign);
        s.Window.DispatchKey(Key.F10);
        Assert.True(s.View.Canvas.IsReadoutHeld(ScopeHoldKind.BeaconReadout));
        Assert.True(s.View.Canvas.IsReadoutHeld(ScopeHoldKind.TypeReadout));
        Assert.Equal("4521", FieldOf(s, StarsCallsign, ScopeFieldSlot.Callsign));
        Assert.Contains("B738", FieldOf(s, EramCallsign, ScopeFieldSlot.Line4Notes), StringComparison.Ordinal);
        return s;
    }

    private static void AssertNothingReadOut(Scope s)
    {
        AssertNoReadout(s);
        Assert.Equal(StarsCallsign, FieldOf(s, StarsCallsign, ScopeFieldSlot.Callsign));
        Assert.Equal("", FieldOf(s, EramCallsign, ScopeFieldSlot.Line4Notes));
    }

    private static async Task<Scope> EramWithTypeOffAsync()
    {
        Scope s = await ShowScopeAsync(ScopeProfileKind.Eram);
        PickLook(s.Main, ScopeTemplates.EramId);
        Assert.Equal(ScopeTemplates.EramId, s.Vm.TemplateId);
        s.Vm.DbSettings = s.Vm.DbSettings with { Line4 = false };
        AddAircraft(s.Main, Callsign, 5000);
        Dispatcher.UIThread.RunJobs();
        FocusCanvas(s);
        Assert.Equal("", Line4Notes(s));
        return s;
    }

    [AvaloniaFact]
    public async Task OnStars_F1Down_ShowsTheBeaconCode_AndLeavesTheEntry()
    {
        Scope s = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            AddBeaconTrack(s, 4521);
            FocusCanvas(s);
            Type(s, "FH");
            List<bool> handled = WatchHandled(s.View);

            s.Window.DispatchKey(Key.F1);

            Assert.Equal([true], handled);
            Assert.Equal("FH", s.Vm.EntryText);
            Assert.True(s.View.Canvas.IsReadoutHeld(ScopeHoldKind.BeaconReadout));
            Assert.Equal("4521", FieldText(s, ScopeFieldSlot.Callsign));
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnStars_F1Down_ATrackWithNoBeaconCode_KeepsItsCallsign()
    {
        Scope s = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            AddBeaconTrack(s, 0);
            FocusCanvas(s);

            s.Window.DispatchKey(Key.F1);

            Assert.True(s.View.Canvas.IsReadoutHeld(ScopeHoldKind.BeaconReadout));
            Assert.Equal(Callsign, FieldText(s, ScopeFieldSlot.Callsign));
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnStars_F1Released_ShowsTheCallsignAgain()
    {
        Scope s = await StarsWithF1HeldAsync();
        try
        {
            Release(s, PhysicalKey.F1);

            AssertNoReadout(s);
            Assert.Equal(Callsign, FieldText(s, ScopeFieldSlot.Callsign));
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnStars_F1Held_TheCanvasLosingFocus_LetsGo()
    {
        Scope s = await StarsWithF1HeldAsync();
        try
        {
            Assert.True(s.Other.Focus());
            Dispatcher.UIThread.RunJobs();

            AssertNoReadout(s);
            Assert.Equal(Callsign, FieldText(s, ScopeFieldSlot.Callsign));
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnStars_F1Held_TheWindowDeactivating_LetsGo()
    {
        Scope s = await StarsWithF1HeldAsync();
        try
        {
            // Headless raises Deactivated only on Hide.
            s.Window.Hide();
            Dispatcher.UIThread.RunJobs();

            AssertNoReadout(s);
            Assert.Equal(Callsign, FieldText(s, ScopeFieldSlot.Callsign));
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnStars_F1Held_AProfileSwitchToEram_LetsGo()
    {
        Scope s = await StarsWithF1HeldAsync();
        try
        {
            s.Vm.ProfileKind = ScopeProfileKind.Eram;
            Dispatcher.UIThread.RunJobs();

            AssertNoReadout(s);
            Assert.Equal(Callsign, FieldText(s, ScopeFieldSlot.Callsign));
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnStars_F1Held_ReleasedWithShiftNowDown_LetsGo()
    {
        Scope s = await StarsWithF1HeldAsync();
        try
        {
            Release(s, PhysicalKey.F1, RawInputModifiers.Shift);

            AssertNoReadout(s);
            Assert.Equal(Callsign, FieldText(s, ScopeFieldSlot.Callsign));
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(RawInputModifiers.Shift)]
    [InlineData(RawInputModifiers.Control)]
    public async Task OnStars_AModifiedF1_HoldsNoReadout(RawInputModifiers modifiers)
    {
        Scope s = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            AddBeaconTrack(s, 4521);
            FocusCanvas(s);

            s.Window.DispatchKey(Key.F1, modifiers);

            AssertNoReadout(s);
            Assert.Equal(Callsign, FieldText(s, ScopeFieldSlot.Callsign));
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnEram_F10Down_ShowsTheTypeOnLine4()
    {
        Scope s = await EramWithTypeOffAsync();
        try
        {
            List<bool> handled = WatchHandled(s.View);

            s.Window.DispatchKey(Key.F10);

            Assert.Equal([true], handled);
            Assert.True(s.View.Canvas.IsReadoutHeld(ScopeHoldKind.TypeReadout));
            Assert.Contains("B738", Line4Notes(s), StringComparison.Ordinal);
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnEram_F10Released_Line4FollowsTheTypeButtonAgain()
    {
        Scope s = await EramWithTypeOffAsync();
        try
        {
            s.Window.DispatchKey(Key.F10);
            Assert.Contains("B738", Line4Notes(s), StringComparison.Ordinal);

            Release(s, PhysicalKey.F10);

            AssertNoReadout(s);
            Assert.Equal("", Line4Notes(s));
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnEram_F1Down_StillSeedsQf_WithNoReadout()
    {
        Scope s = await ShowScopeAsync(ScopeProfileKind.Eram);
        try
        {
            FocusCanvas(s);

            s.Window.DispatchKey(Key.F1);

            Assert.Equal("QF ", s.Vm.EntryText);
            AssertNoReadout(s);
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnMixed_WithAStarsOwnedTrackSelected_F1Down_HoldsTheReadout_AndLeavesTheEntry()
    {
        Scope s = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(s);
            AircraftModel stars = AddAircraft(s.Main, "AAL1", 5000);
            stars.OwnerSectorCode = "1A";
            stars.BeaconCode = 4521;
            s.Main.SelectedAircraft = stars;
            Type(s, "FH");
            List<bool> handled = WatchHandled(s.View);

            s.Window.DispatchKey(Key.F1);

            Assert.Equal([true], handled);
            Assert.Equal("FH", s.Vm.EntryText);
            Assert.True(s.View.Canvas.IsReadoutHeld(ScopeHoldKind.BeaconReadout));
            Assert.Equal("4521", FieldText(s, ScopeFieldSlot.Callsign));
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnMixed_WithAnEramOwnedTrackSelected_F1Down_SeedsQf_WithNoReadout()
    {
        Scope s = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(s);
            AircraftModel eram = AddAircraft(s.Main, "UAL2", 25000);
            eram.Owner = "OAK_36_CTR";
            eram.OwnerSectorCode = "C36";
            s.Main.SelectedAircraft = eram;

            s.Window.DispatchKey(Key.F1);

            Assert.Equal("QF ", s.Vm.EntryText);
            AssertNoReadout(s);
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnMixed_WithNoTrackSelected_F1Down_SeedsQf_WithNoReadout()
    {
        Scope s = await ShowScopeAsync(ScopeProfileKind.Mixed);
        try
        {
            FocusCanvas(s);
            s.Main.SelectedAircraft = null;

            s.Window.DispatchKey(Key.F1);

            Assert.Equal("QF ", s.Vm.EntryText);
            AssertNoReadout(s);
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnMixed_WithNoTrackSelected_F10Down_HoldsTheTypeReadout()
    {
        Scope s = await MixedWithTypeOffAsync();
        try
        {
            List<bool> handled = WatchHandled(s.View);

            s.Window.DispatchKey(Key.F10);

            Assert.Equal([true], handled);
            Assert.True(s.View.Canvas.IsReadoutHeld(ScopeHoldKind.TypeReadout));
            Assert.Contains("B738", FieldOf(s, EramCallsign, ScopeFieldSlot.Line4Notes), StringComparison.Ordinal);
            Assert.Equal(StarsCallsign, FieldOf(s, StarsCallsign, ScopeFieldSlot.Callsign));
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnMixed_BothReadoutsHeld_ReleasingF1_EndsOnlyTheBeaconReadout()
    {
        Scope s = await MixedWithBothHeldAsync();
        try
        {
            Release(s, PhysicalKey.F1);

            Assert.False(s.View.Canvas.IsReadoutHeld(ScopeHoldKind.BeaconReadout));
            Assert.True(s.View.Canvas.IsReadoutHeld(ScopeHoldKind.TypeReadout));
            Assert.Equal(StarsCallsign, FieldOf(s, StarsCallsign, ScopeFieldSlot.Callsign));
            Assert.Contains("B738", FieldOf(s, EramCallsign, ScopeFieldSlot.Line4Notes), StringComparison.Ordinal);

            Release(s, PhysicalKey.F10);

            AssertNothingReadOut(s);
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnMixed_BothReadoutsHeld_TheCanvasLosingFocus_EndsBoth()
    {
        Scope s = await MixedWithBothHeldAsync();
        try
        {
            Assert.True(s.Other.Focus());
            Dispatcher.UIThread.RunJobs();

            AssertNothingReadOut(s);
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnMixed_BothReadoutsHeld_TheWindowDeactivating_EndsBoth()
    {
        Scope s = await MixedWithBothHeldAsync();
        try
        {
            // Headless raises Deactivated only on Hide.
            s.Window.Hide();
            Dispatcher.UIThread.RunJobs();

            AssertNothingReadOut(s);
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnMixed_BothReadoutsHeld_TheViewLeavingTheTree_EndsBoth()
    {
        Scope s = await MixedWithBothHeldAsync();
        try
        {
            s.Panel.Children.Remove(s.View);
            Dispatcher.UIThread.RunJobs();
            AssertNoReadout(s);

            s.Panel.Children.Add(s.View);
            Settle(s.Window);

            AssertNothingReadOut(s);
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnMixed_BothReadoutsHeld_ADataContextChange_EndsBoth()
    {
        Scope s = await MixedWithBothHeldAsync();
        try
        {
            s.View.DataContext = null;
            Dispatcher.UIThread.RunJobs();
            AssertNoReadout(s);

            s.View.DataContext = s.Vm;
            Settle(s.Window);

            AssertNothingReadOut(s);
        }
        finally
        {
            s.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OnMixed_BothReadoutsHeld_AProfileChange_EndsBoth()
    {
        Scope s = await MixedWithBothHeldAsync();
        try
        {
            s.Vm.ProfileKind = ScopeProfileKind.Stars;
            Dispatcher.UIThread.RunJobs();

            AssertNoReadout(s);
            Assert.Equal(StarsCallsign, FieldOf(s, StarsCallsign, ScopeFieldSlot.Callsign));
            Assert.Equal("", FieldOf(s, EramCallsign, ScopeFieldSlot.Line4Notes));
        }
        finally
        {
            s.Window.Close();
        }
    }
}
