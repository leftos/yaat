using Avalonia.Controls;
using Avalonia.Threading;
using Yaat.Client.Services;
using Yaat.Client.Services.Registry;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// The N-number finder window over one open copy: the radius, row limit, type and helicopter filters, the registry store's
/// download, stale, build and failure states, the rows near the primary airport, and the pick for the selected aircraft.
/// Closing it disposes the finder.
/// </summary>
public partial class NNumberFinderWindow : Window
{
    /// <summary>The key the window's position and size are kept under.</summary>
    public const string GeometryKey = "NNumberFinder";

    private readonly NNumberFinderViewModel _viewModel;
    private readonly WindowGeometryHelper _geometry;

    // The designer's own cache, disposed with the window; null for a window over the app's cache.
    private readonly NNumberStoreCache? _designerCache;

    // Parameterless ctor for the Avalonia designer / XamlLoader: a finder over an empty scenario and a cache whose store is
    // never there and whose downloader never reaches the network, over default preferences that never touch the file.
    public NNumberFinderWindow()
        : this(DesignerFinder()) { }

    private NNumberFinderWindow((NNumberFinderViewModel Finder, NNumberStoreCache Cache) designer)
        : this(designer.Finder, UserPreferences.CreateDefaults(), "") => _designerCache = designer.Cache;

    private NNumberFinderWindow(NNumberFinderViewModel viewModel, UserPreferences preferences, string scenarioName)
    {
        InitializeComponent();
        AutomationGate.ApplyShowActivated(this);
        _viewModel = viewModel;
        _geometry = new WindowGeometryHelper(this, preferences, GeometryKey, 900, 600);
        _geometry.Restore();
        Title = $"N-number finder - {scenarioName}";
        DataContext = viewModel;
        Closed += OnClosed;
    }

    /// <summary>Creates the finder window over a view model; closing the window disposes it.</summary>
    /// <param name="viewModel">The finder.</param>
    /// <param name="preferences">Keeps the window's position and size.</param>
    /// <param name="scenarioName">The scenario's name, shown in the title.</param>
    /// <returns>The window, not yet shown.</returns>
    public static NNumberFinderWindow Create(NNumberFinderViewModel viewModel, UserPreferences preferences, string scenarioName)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(scenarioName);
        return new NNumberFinderWindow(viewModel, preferences, scenarioName);
    }

    private static (NNumberFinderViewModel Finder, NNumberStoreCache Cache) DesignerFinder()
    {
        var scenario = new Scenario { Id = "designer", Name = "Designer" };
        var session = ScenarioEditSession.OverText("", "designer", ScenarioDocument.FromScenario(scenario).Write());
        var target = new NNumberFinderTarget(session, (_, _) => { }, () => null, _ => new HashSet<string>(), null);
        string path = Path.Combine(Path.GetTempPath(), "yaat-designer", Guid.NewGuid().ToString("N"), "nnumber.sqlite");
        var cache = new NNumberStoreCache(path, TimeProvider.System, new NNumberRegistryDownloader(new OfflineHandler()));
        return (new NNumberFinderViewModel(target, cache, UserPreferences.CreateDefaults(), action => Dispatcher.UIThread.Post(action)), cache);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _viewModel.Dispose();
        _designerCache?.Dispose();
    }

    /// <summary>The designer's HTTP stack: every request fails at once, so design time sends nothing.</summary>
    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("No network at design time."));
    }
}
