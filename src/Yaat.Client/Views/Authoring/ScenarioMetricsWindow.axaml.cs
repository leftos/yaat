using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Yaat.Client.Services;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// The Scenario Metrics window over one scenario's metrics: the summary line, the interval and the sheet of cards, each
/// its own scroll, with a Categories dialog of one checkbox per card and Show All. Closing it disposes the metrics.
/// </summary>
public partial class ScenarioMetricsWindow : Window
{
    /// <summary>The key the window's position and size are kept under.</summary>
    public const string GeometryKey = "ScenarioMetrics";

    private readonly ScenarioMetricsViewModel _viewModel;
    private readonly WindowGeometryHelper _geometry;

    // Parameterless ctor for the Avalonia designer / XamlLoader: metrics over an empty scenario, over default preferences
    // that never read or write the preferences file.
    public ScenarioMetricsWindow()
        : this(DesignerMetrics(), UserPreferences.CreateDefaults(), "") { }

    private ScenarioMetricsWindow(ScenarioMetricsViewModel viewModel, UserPreferences preferences, string scenarioName)
    {
        InitializeComponent();
        AutomationGate.ApplyShowActivated(this);
        _viewModel = viewModel;
        _geometry = new WindowGeometryHelper(this, preferences, GeometryKey, 920, 660);
        _geometry.Restore();
        Title = $"Scenario metrics - {scenarioName}";
        DataContext = viewModel;
        CategoriesButton.Click += OnCategoriesClick;
        Closed += OnClosed;
    }

    /// <summary>Creates the metrics window over a view model; closing the window disposes it.</summary>
    /// <param name="viewModel">The metrics.</param>
    /// <param name="preferences">Keeps the window's position and size.</param>
    /// <param name="scenarioName">The scenario's name, shown in the title.</param>
    /// <returns>The window, not yet shown.</returns>
    public static ScenarioMetricsWindow Create(ScenarioMetricsViewModel viewModel, UserPreferences preferences, string scenarioName)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(scenarioName);
        return new ScenarioMetricsWindow(viewModel, preferences, scenarioName);
    }

    private static ScenarioMetricsViewModel DesignerMetrics()
    {
        var scenario = new Scenario { Id = "designer", Name = "Designer" };
        var session = ScenarioEditSession.OverText("", "designer", ScenarioDocument.FromScenario(scenario).Write());
        return new ScenarioMetricsViewModel(session, UserPreferences.CreateDefaults());
    }

    private async void OnCategoriesClick(object? sender, RoutedEventArgs e) => await ShowCategoriesAsync();

    // One checkbox per card, two-way on its hidden flag, and Show All; the dialog is modal over its window.
    private async Task ShowCategoriesAsync()
    {
        var dialog = new Window
        {
            Title = "Metric categories",
            Width = 340,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
        };
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6 };
        foreach (MetricCardViewModel card in _viewModel.Cards)
        {
            var checkBox = new CheckBox { Content = card.Title, DataContext = card };
            checkBox.Bind(
                ToggleButton.IsCheckedProperty,
                CompiledBinding.Create<MetricCardViewModel, bool>(card => card.IsShown, source: card, mode: BindingMode.TwoWay)
            );
            panel.Children.Add(checkBox);
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 6, 0, 0),
        };
        var showAll = new Button { Content = "Show All", Padding = new Thickness(8, 3) };
        showAll.Click += (_, _) => _viewModel.ShowAllCards();
        var close = new Button { Content = "Close", Padding = new Thickness(8, 3) };
        close.Click += (_, _) => dialog.Close();
        buttons.Children.Add(showAll);
        buttons.Children.Add(close);
        panel.Children.Add(buttons);
        dialog.Content = new ScrollViewer { Content = panel, MaxHeight = 520 };
        await DialogPresenter.ShowModalAsync(dialog, this);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        CategoriesButton.Click -= OnCategoriesClick;
        _viewModel.Dispose();
    }
}
