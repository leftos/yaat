using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// YAAT-3814: Scope clicks as CRC takes them. A STARS middle click on a track with text or a pending key in the preview acts as
/// a left click (F3 then a middle click initiates control), and with an empty preview toggles the highlight; an ERAM left click
/// on a target with an empty preview puts its callsign in the preview; a dot entry ignores a map click; a right drag that starts
/// on a track pans and opens no menu, while a right click without a drag opens the aircraft menu.
/// </summary>
public class Yaat3814ScopeClickParityTests
{
    // UAL238's target is drawn here; its block sits beside it.
    private static readonly Point Target = new(300, 300);

    // Empty map: far from UAL238's target and from its block.
    private static readonly Point EmptyMap = new(100, 500);

    private static async Task<(ScopeViewModel Scope, ScopeView View, Window Window)> ShowAsync(string templateId, ScopeProfileKind profile)
    {
        MainViewModel main = await ScopeTestFixture.MainAsync();
        var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        ScopeTestFixture.PickLook(main, templateId);
        main.OpenScope = scope;
        scope.ProfileKind = profile;
        scope.YaatEntrySender = (_, _, _) => Task.CompletedTask;
        var view = new ScopeView { DataContext = scope };
        var window = new Window
        {
            Width = 800,
            Height = 600,
            Content = view,
        };
        window.Closed += (_, _) => scope.Dispose();
        window.Show();
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();

        (double lat, double lon) = view.Canvas.Viewport.ScreenToLatLon((float)Target.X, (float)Target.Y);
        main.Aircraft.Add(
            new AircraftModel
            {
                Callsign = "UAL238",
                AircraftType = "B738",
                FiledAircraftType = "B738",
                FlightRules = "IFR",
                TransponderMode = "C",
                Altitude = 5000,
                GroundSpeed = 250,
                Position = new LatLon(lat, lon),
            }
        );
        main.SelectedAircraft = null;
        Dispatcher.UIThread.RunJobs();
        return (scope, view, window);
    }

    private static Point InWindow(Window window, ScopeCanvas canvas, Point canvasPoint)
    {
        Point? at = canvas.TranslatePoint(canvasPoint, window);
        Assert.NotNull(at);
        return at.Value;
    }

    private static void Click(Window window, ScopeCanvas canvas, Point canvasPoint, MouseButton button)
    {
        Point at = InWindow(window, canvas, canvasPoint);
        window.MouseDown(at, button);
        window.MouseUp(at, button);
        Dispatcher.UIThread.RunJobs();
    }

    private static void ClickCallsign(Window window, ScopeCanvas canvas, MouseButton button)
    {
        FieldRect field = Assert
            .Single(canvas.CurrentFrame.Tracks, t => t.Aircraft.Callsign == "UAL238")
            .Block.Fields.First(f => f.Slot == ScopeFieldSlot.Callsign);
        Click(window, canvas, new Point(field.Rect.MidX, field.Rect.MidY), button);
    }

    private static void CloseWindow(Window window, ScopeView view)
    {
        view.ActiveContextMenu?.Close();
        view.ActiveFieldPopup?.Close();
        Dispatcher.UIThread.RunJobs();
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task StarsMiddleClick_AfterF3_InitiatesControl_AndTogglesNoHighlight()
    {
        (ScopeViewModel scope, ScopeView view, Window window) = await ShowAsync(ScopeTemplates.StarsId, ScopeProfileKind.Stars);
        try
        {
            Assert.True(scope.StartKeyEntry(Key.F3, KeyModifiers.None));

            ClickCallsign(window, view.Canvas, MouseButton.Middle);
            await scope.LastEntryRun;

            Assert.Equal("UAL238 TRACK", scope.LastSentEntryText);
            Assert.DoesNotContain("UAL238", scope.DataBlockState.HighlightedCallsigns);
        }
        finally
        {
            CloseWindow(window, view);
        }
    }

    [AvaloniaFact]
    public async Task StarsMiddleClick_WithTypedText_ActsAsALeftClick()
    {
        (ScopeViewModel scope, ScopeView view, Window window) = await ShowAsync(ScopeTemplates.StarsId, ScopeProfileKind.Stars);
        try
        {
            Assert.True(ScopeKeyedEntry.Type(scope, "4"));

            ClickCallsign(window, view.Canvas, MouseButton.Middle);
            await scope.LastEntryRun;

            Assert.Equal("UAL238 LDR 4", scope.LastSentEntryText);
            Assert.Equal("", scope.EntryText);
            Assert.DoesNotContain("UAL238", scope.DataBlockState.HighlightedCallsigns);
        }
        finally
        {
            CloseWindow(window, view);
        }
    }

    [AvaloniaFact]
    public async Task StarsMiddleClick_WithAnEmptyPreview_TogglesTheHighlight()
    {
        (ScopeViewModel scope, ScopeView view, Window window) = await ShowAsync(ScopeTemplates.StarsId, ScopeProfileKind.Stars);
        try
        {
            ClickCallsign(window, view.Canvas, MouseButton.Middle);

            Assert.Contains("UAL238", scope.DataBlockState.HighlightedCallsigns);
            Assert.Equal("", scope.EntryText);
            Assert.Null(scope.LastSentEntryText);
        }
        finally
        {
            CloseWindow(window, view);
        }
    }

    [AvaloniaFact]
    public async Task EramLeftClick_OnATarget_WithAnEmptyPreview_PutsItsCallsignInThePreview()
    {
        (ScopeViewModel scope, ScopeView view, Window window) = await ShowAsync(ScopeTemplates.EramId, ScopeProfileKind.Eram);
        try
        {
            Click(window, view.Canvas, Target, MouseButton.Left);

            Assert.Equal("UAL238", scope.EntryText);
            Assert.Null(view.ActiveFieldPopup);
            Assert.Null(scope.LastSentEntryText);
        }
        finally
        {
            CloseWindow(window, view);
        }
    }

    // A point on UAL238's block that is on no field with an action and off its Field A: a press there is the block's own.
    private static Point PlainBlockPoint(ScopeCanvas canvas)
    {
        ScopeFrame frame = canvas.CurrentFrame;
        Rect bounds = Assert.IsType<Rect>(canvas.BlockBoundsOf("UAL238"));
        for (double y = bounds.Top + 1; y < bounds.Bottom; y += 1)
        {
            for (double x = bounds.Left + 1; x < bounds.Right; x += 1)
            {
                bool onBlock = frame.BlockAt((float)x, (float)y)?.Callsign == "UAL238";
                bool plain =
                    frame.FieldAt((float)x, (float)y) is not { } field
                    || ((field.Field.Action == ScopeFieldAction.None) && (field.Field.Slot != ScopeFieldSlot.Callsign));
                if (onBlock && plain)
                {
                    return new Point(x, y);
                }
            }
        }

        throw new InvalidOperationException("UAL238's block has no plain point");
    }

    [AvaloniaFact]
    public async Task EramLeftDrag_OfABlock_WithAnEmptyPreview_MovesTheBlock_AndInsertsNoPick()
    {
        (ScopeViewModel scope, ScopeView view, Window window) = await ShowAsync(ScopeTemplates.EramId, ScopeProfileKind.Eram);
        try
        {
            SkiaSharp.SKPoint before = Assert.Single(view.Canvas.CurrentFrame.Tracks).BlockOffset;
            Point start = InWindow(window, view.Canvas, PlainBlockPoint(view.Canvas));

            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(start + new Vector(30, 30), RawInputModifiers.LeftMouseButton);
            window.MouseUp(start + new Vector(30, 30), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("", scope.EntryText);
            Assert.NotEqual(before, Assert.Single(view.Canvas.CurrentFrame.Tracks).BlockOffset);
        }
        finally
        {
            CloseWindow(window, view);
        }
    }

    [AvaloniaTheory]
    [InlineData(ScopeProfileKind.Eram, MouseButton.Left)]
    [InlineData(ScopeProfileKind.Eram, MouseButton.Middle)]
    [InlineData(ScopeProfileKind.Stars, MouseButton.Left)]
    public async Task ADotEntry_ThenAMapClick_LeavesTheEntry_AndRunsNothing(ScopeProfileKind profile, MouseButton button)
    {
        string template = (profile == ScopeProfileKind.Eram) ? ScopeTemplates.EramId : ScopeTemplates.StarsId;
        (ScopeViewModel scope, ScopeView view, Window window) = await ShowAsync(template, profile);
        try
        {
            Assert.True(scope.TypeEntryText(".FP "));
            string before = scope.EntryText;

            Click(window, view.Canvas, EmptyMap, button);
            await scope.LastEntryRun;

            Assert.Equal(before, scope.EntryText);
            Assert.Null(scope.LastSentEntryText);
            Assert.Null(scope.EntryResponse);
        }
        finally
        {
            CloseWindow(window, view);
        }
    }

    [AvaloniaFact]
    public async Task RightDrag_FromATrack_PansTheView_AndOpensNoMenu()
    {
        (_, ScopeView view, Window window) = await ShowAsync(ScopeTemplates.StarsId, ScopeProfileKind.Stars);
        try
        {
            double centerLon = view.Canvas.Viewport.CenterLon;
            Point start = InWindow(window, view.Canvas, Target);
            Point end = start + new Vector(40, 25);

            window.MouseDown(start, MouseButton.Right);
            window.MouseMove(end, RawInputModifiers.RightMouseButton);
            window.MouseUp(end, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();

            Assert.NotEqual(centerLon, view.Canvas.Viewport.CenterLon);
            Assert.Null(view.ActiveContextMenu);
        }
        finally
        {
            CloseWindow(window, view);
        }
    }

    [AvaloniaFact]
    public async Task RightClick_OnATrack_WithoutADrag_OpensTheAircraftMenu()
    {
        (ScopeViewModel scope, ScopeView view, Window window) = await ShowAsync(ScopeTemplates.StarsId, ScopeProfileKind.Stars);
        try
        {
            Click(window, view.Canvas, Target, MouseButton.Right);

            Assert.NotNull(view.ActiveContextMenu);
            Assert.Equal("UAL238", scope.Main.SelectedAircraft?.Callsign);
        }
        finally
        {
            CloseWindow(window, view);
        }
    }
}
