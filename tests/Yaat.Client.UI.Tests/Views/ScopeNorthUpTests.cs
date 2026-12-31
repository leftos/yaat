using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;
using static Yaat.Client.UI.Tests.Helpers.ScopeTestFixture;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// Which north the Radar has at the top: true north under the ERAM profile, as CRC's ERAM display is never rotated, and
/// magnetic north under STARS and Mixed. The numbers it reads and sends stay magnetic either way.
/// </summary>
public class ScopeNorthUpTests
{
    private const string Callsign = "UAL238";

    // Oakland, where the declination is about 13 degrees east.
    private static readonly LatLon Oakland = new(37.7213, -122.2208);

    private sealed record Shown(MainViewModel Main, ScopeViewModel Scope, ScopeView View, Window Window)
    {
        public ScopeCanvas Canvas => View.Canvas;
    }

    [AvaloniaFact]
    public async Task Eram_DrawsTrueNorthStraightUp()
    {
        Shown s = await ShowScopeAsync();
        try
        {
            Show(s, ScopeProfileKind.Eram);

            AssertStraightUp(s);
        }
        finally
        {
            CloseWindow(s);
        }
    }

    [AvaloniaTheory]
    [InlineData("stars")]
    [InlineData("mixed")]
    public async Task StarsAndMixed_DrawTrueNorthLeftOfUpByTheDeclination(string profile)
    {
        Shown s = await ShowScopeAsync();
        try
        {
            Assert.True(ScopeProfilePicker.TryParseKind(profile, out ScopeProfileKind kind));
            Show(s, kind);

            AssertLeftByTheDeclination(s);
        }
        finally
        {
            CloseWindow(s);
        }
    }

    [AvaloniaFact]
    public async Task SwitchingProfile_TurnsThePictureAtOnce_AboutTheSameCentreAtTheSameRange()
    {
        Shown s = await ShowScopeAsync();
        try
        {
            Show(s, ScopeProfileKind.Stars);
            (double lat, double lon, double zoom, double range) before = ViewOf(s);

            Show(s, ScopeProfileKind.Eram);
            AssertStraightUp(s);
            Assert.Equal(before, ViewOf(s));

            Show(s, ScopeProfileKind.Stars);
            AssertLeftByTheDeclination(s);
            Assert.Equal(before, ViewOf(s));
        }
        finally
        {
            CloseWindow(s);
        }
    }

    [AvaloniaTheory]
    [InlineData("eram", 345)]
    [InlineData("stars", 360)]
    public async Task HeadingVectorStraightUp_SendsTheMagneticHeadingOfTheScreensNorth(string profile, int expected)
    {
        Shown s = await ShowScopeAsync();
        try
        {
            Assert.True(ScopeProfilePicker.TryParseKind(profile, out ScopeProfileKind kind));
            Show(s, kind);
            AircraftModel ac = AddAircraft(s.Main, Callsign, 5000);
            ac.Position = Oakland;
            Dispatcher.UIThread.RunJobs();
            List<int> sent = [];
            s.Canvas.HeadingVectorConfirmed += (_, heading) => sent.Add(heading);
            (float x, float y) = s.Canvas.Viewport.LatLonToScreen(Oakland.Lat, Oakland.Lon);
            Point? above = s.Canvas.TranslatePoint(new Point(x, y - 150), s.Window);
            Assert.NotNull(above);

            s.Canvas.ArmHeadingVector(ac);
            s.Window.MouseDown(above.Value, MouseButton.Left, RawInputModifiers.None);
            s.Window.MouseUp(above.Value, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(expected, Assert.Single(sent));
        }
        finally
        {
            CloseWindow(s);
        }
    }

    [AvaloniaFact]
    public async Task RangeBearingLine_ReadsTheSameOnBothProfiles()
    {
        Shown s = await ShowScopeAsync();
        try
        {
            Show(s, ScopeProfileKind.Stars);
            var north = new LatLon(Oakland.Lat + 0.1, Oakland.Lon);
            s.Main.Measure.Arm();
            s.Main.Measure.Pick(RblEndpoint.AtPoint(Oakland, ""), s.Main.MeasureSurface(RblView.Scope, s.Scope));
            s.Main.Measure.Pick(RblEndpoint.AtPoint(north, ""), s.Main.MeasureSurface(RblView.Scope, s.Scope));
            Dispatcher.UIThread.RunJobs();
            string stars = Assert.Single(s.Canvas.RenderSnapshotForTesting().RangeBearingLines).Label;

            Show(s, ScopeProfileKind.Eram);
            string eram = Assert.Single(s.Canvas.RenderSnapshotForTesting().RangeBearingLines).Label;

            Assert.Equal(stars, eram);
        }
        finally
        {
            CloseWindow(s);
        }
    }

    private static (double Lat, double Lon, double Zoom, double Range) ViewOf(Shown s) =>
        (s.Canvas.Viewport.CenterLat, s.Canvas.Viewport.CenterLon, s.Canvas.Viewport.Zoom, s.Scope.RangeNm);

    // How far left of straight up, in degrees, a point due true north of the centre is drawn.
    private static (double OffsetX, double AngleDeg) TrueNorthOnScreen(Shown s)
    {
        MapViewport viewport = s.Canvas.Viewport;
        (float cx, float cy) = viewport.LatLonToScreen(Oakland.Lat, Oakland.Lon);
        (float x, float y) = viewport.LatLonToScreen(Oakland.Lat + 0.1, Oakland.Lon);
        Assert.True(y < cy);
        return (x - cx, Math.Atan2(cx - x, cy - y) * 180.0 / Math.PI);
    }

    private static void AssertStraightUp(Shown s) => Assert.InRange(TrueNorthOnScreen(s).OffsetX, -1, 1);

    private static void AssertLeftByTheDeclination(Shown s)
    {
        double declination = MagneticDeclination.GetDeclination(Oakland);
        Assert.InRange(declination, 12, 15);
        Assert.InRange(TrueNorthOnScreen(s).AngleDeg, declination - 0.1, declination + 0.1);
    }

    private static void Show(Shown s, ScopeProfileKind kind)
    {
        s.Scope.ProfileKind = kind;
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task<Shown> ShowScopeAsync()
    {
        MainViewModel main = await MainAsync();
        var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot);
        main.OpenScope = scope;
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

        scope.CenterLat = Oakland.Lat;
        scope.CenterLon = Oakland.Lon;
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        return new Shown(main, scope, view, window);
    }

    private static void CloseWindow(Shown s)
    {
        s.Window.Close();
        Dispatcher.UIThread.RunJobs();
    }
}
