using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Prefs;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Ctrl-hover label's slice rows follow the room's active runways: SFO arrivals 19L give Area B its SFOE shape over this
/// point, and a room with no active runways gives the default flow's shape.
/// </summary>
public class ScopeMvaSlicesTests
{
    private static readonly Point Pointer = new(400, 300);

    [AvaloniaFact]
    public void SfoArrivals_ShowTheFlowTheirRunwaysSelect()
    {
        (ScopeView view, Window window) = ShowScope(37.9996, -122.41707);
        try
        {
            view.Canvas.RoomActiveRunways = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["SFO"] = ["A19L"] };
            window.MouseMove(Pointer, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();

            ScopeMvaHover? hover = view.Canvas.RenderSnapshotForTesting().Overlays?.MvaHover;
            Assert.NotNull(hover);
            Assert.Contains(hover.Value.Lines, line => line.Text.StartsWith("Boulder (NCT)", StringComparison.Ordinal));
            Assert.DoesNotContain(hover.Value.Lines, line => line.Text.StartsWith("Richmond (NCT)", StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void NoActiveRunways_ShowTheDefaultFlowsShape()
    {
        (ScopeView view, Window window) = ShowScope(37.9996, -122.41707);
        try
        {
            window.MouseMove(Pointer, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();

            ScopeMvaHover? hover = view.Canvas.RenderSnapshotForTesting().Overlays?.MvaHover;
            Assert.NotNull(hover);
            Assert.Contains(hover.Value.Lines, line => line.Text.StartsWith("Richmond (NCT)", StringComparison.Ordinal));
            Assert.DoesNotContain(hover.Value.Lines, line => line.Text.StartsWith("Boulder (NCT)", StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static (ScopeView View, Window Window) ShowScope(double lat, double lon)
    {
        var main = new MainViewModel(new FakeFilePickerService());
        var scope = new ScopeViewModel(main, prefStore: null, profileStore: null, ScopePrefSetStore.PrimarySlot) { CenterLat = lat, CenterLon = lon };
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
        return (view, window);
    }
}
