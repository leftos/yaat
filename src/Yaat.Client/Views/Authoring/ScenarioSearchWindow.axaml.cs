using Avalonia.Controls;
using Yaat.Client.Services;
using Yaat.Client.ViewModels.Authoring;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// The Search and replace window over one ARTCC: the filter and replace rows, the preview list with its include ticks and
/// route checks, Apply checked, Revert last apply and the last apply's outcome. Closing it disposes the view model.
/// </summary>
public partial class ScenarioSearchWindow : Window
{
    /// <summary>The key the window's position and size are kept under.</summary>
    public const string GeometryKey = "ScenarioSearch";

    private readonly ScenarioSearchViewModel? _viewModel;
    private readonly WindowGeometryHelper _geometry;

    // Parameterless ctor for the Avalonia designer / XamlLoader: no search, over default preferences that never read or
    // write the preferences file.
    public ScenarioSearchWindow()
        : this(null, UserPreferences.CreateDefaults()) { }

    private ScenarioSearchWindow(ScenarioSearchViewModel? viewModel, UserPreferences preferences)
    {
        InitializeComponent();
        AutomationGate.ApplyShowActivated(this);
        _viewModel = viewModel;
        _geometry = new WindowGeometryHelper(this, preferences, GeometryKey, 980, 640);
        _geometry.Restore();
        Title = viewModel?.Title ?? "Search and replace";
        DataContext = viewModel;
        Closed += OnClosed;
    }

    /// <summary>Creates the window over a search; closing the window disposes it.</summary>
    /// <param name="viewModel">The search over the ARTCC's working copies and mirror.</param>
    /// <param name="preferences">Keeps the window's position and size.</param>
    /// <returns>The window, not yet shown.</returns>
    public static ScenarioSearchWindow Create(ScenarioSearchViewModel viewModel, UserPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(preferences);
        return new ScenarioSearchWindow(viewModel, preferences);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        Closed -= OnClosed;
        _viewModel?.Dispose();
    }
}
