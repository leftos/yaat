using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Sim;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// ERAM's FONT sizes on the real Scope: under the default (compact) text the FDB size changes the ERAM block the canvas draws,
/// and the sizes ride the pref set, left out of it at CRC's defaults.
/// </summary>
public class ScopeEramFontTests
{
    [AvaloniaFact]
    public void FontFdb_UnderCompactText_ChangesTheDrawnBlock()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        Assert.Equal(ScopeTextStyle.Compact, main.Preferences.EramScopeTextStyle);
        (ScopeViewModel scope, ScopeView view, Window window) = ShowScope(main);
        try
        {
            main.RunScopeCommand(".scope profile eram");
            AddAt(main, view.Canvas, "UAL238", new Point(300, 300));
            ScopeTrack before = Assert.Single(view.Canvas.CurrentFrame.Tracks);
            Assert.Equal(ScopeBlockLevel.Full, before.Level);

            scope.StepEramFontSize(EramFontKind.Fdb, 2);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(new EramFontSizes(3, 1, 1), view.Canvas.EramFontSizes);
            ScopeTrack after = Assert.Single(view.Canvas.CurrentFrame.Tracks);
            Assert.True(after.Block.TextBounds.Width > before.Block.TextBounds.Width, "the block grows wider");
            Assert.True(after.Block.TextBounds.Height > before.Block.TextBounds.Height, "the block grows taller");
            Assert.True(after.EramRowPitch > before.EramRowPitch, "the rows spread");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void FontSizes_RideThePrefSet()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        Assert.Equal(EramFontSizes.Default, scope.EramFontSizes);
        Assert.Null(scope.CapturePrefSet("FONT").EramFontSizes);

        scope.EramFontSizes = new EramFontSizes(2, 3, 2);
        ScopePrefSet saved = scope.CapturePrefSet("FONT");
        scope.EramFontSizes = EramFontSizes.Default;
        scope.ApplyPrefSet(saved);

        Assert.Equal(new EramFontSizes(2, 3, 2), saved.EramFontSizes);
        Assert.Equal(new EramFontSizes(2, 3, 2), scope.EramFontSizes);
    }

    [AvaloniaFact]
    public void APrefSetsOutOfRangeSizes_KeepTheCurrentOnes()
    {
        var main = new MainViewModel(new FakeFilePickerService());
        using var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        scope.EramFontSizes = new EramFontSizes(2, 2, 2);

        scope.ApplyPrefSet(scope.CapturePrefSet("FONT") with { EramFontSizes = new EramFontSizes(1, 1, 4) });

        Assert.Equal(new EramFontSizes(2, 2, 2), scope.EramFontSizes);
    }

    private static (ScopeViewModel Scope, ScopeView View, Window Window) ShowScope(MainViewModel main)
    {
        var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
        var view = new ScopeView { DataContext = scope };
        var window = new Window
        {
            Width = 900,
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
        return (scope, view, window);
    }

    // An airborne aircraft whose symbol sits at the given canvas point, added to the traffic the scope draws.
    private static void AddAt(MainViewModel main, ScopeCanvas canvas, string callsign, Point at)
    {
        (double lat, double lon) = canvas.Viewport.ScreenToLatLon((float)at.X, (float)at.Y);
        main.Aircraft.Add(
            new AircraftModel
            {
                Callsign = callsign,
                AircraftType = "B738",
                FiledAircraftType = "B738",
                FlightRules = "IFR",
                TransponderMode = "C",
                Altitude = 5000,
                GroundSpeed = 250,
                Position = new LatLon(lat, lon),
            }
        );
        Dispatcher.UIThread.RunJobs();
    }
}
