using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.VStrips;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// The Flight Strip Editor window over the open copy's selected aircraft: the full strip or the half-strip at a view time
/// (one tab each; an aircraft has one or the other), its spawn bay, its timeline and Add move row, and its strip checks.
/// It hosts both strip controls, so a box or a half-strip line typed in commits through the view model as one undo step;
/// Enter, Tab and focus loss commit a T+ box and Escape cancels it. Closing it disposes the view model.
/// </summary>
public partial class FlightStripEditorWindow : Window, IFlightStripHost
{
    /// <summary>The key the window's position and size are kept under.</summary>
    public const string GeometryKey = "FlightStripEditor";

    private readonly FlightStripEditorViewModel _viewModel;
    private readonly WindowGeometryHelper _geometry;

    // Parameterless ctor for the Avalonia designer / XamlLoader: an editor over an empty scenario with nothing selected.
    public FlightStripEditorWindow()
        : this(DesignerViewModel(), UserPreferences.CreateDefaults()) { }

    private FlightStripEditorWindow(FlightStripEditorViewModel viewModel, UserPreferences preferences)
    {
        InitializeComponent();
        AutomationGate.ApplyShowActivated(this);
        _viewModel = viewModel;
        _geometry = new WindowGeometryHelper(this, preferences, GeometryKey, 980, 760);
        _geometry.Restore();
        DataContext = viewModel;
        StripControl.AnnotationLockText = viewModel.BoxLockText;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        AddHandler(KeyDownEvent, OnTimeKeyDown, RoutingStrategies.Bubble);
        AddHandler(KeyDownEvent, OnBoxKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(LostFocusEvent, OnTimeLostFocus, RoutingStrategies.Bubble);
        Closed += OnClosed;
    }

    /// <summary>Creates the window over a view model; closing the window disposes it.</summary>
    /// <param name="viewModel">The editor.</param>
    /// <param name="preferences">Keeps the window's position and size.</param>
    /// <returns>The window, not yet shown.</returns>
    public static FlightStripEditorWindow Create(FlightStripEditorViewModel viewModel, UserPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(preferences);
        return new FlightStripEditorWindow(viewModel, preferences);
    }

    /// <inheritdoc/>
    void IFlightStripHost.CommitAnnotation(StripItemViewModel strip, string box, string? text) => _viewModel.CommitBox(box, text);

    // The half-strip control in editor mode commits only its line cells; the callsign cell is YAAT's.
    /// <inheritdoc/>
    void IFlightStripHost.CommitHalfStripCells(StripItemViewModel strip, IReadOnlyList<string> cells) => _viewModel.CommitHalfLines(cells);

    // The editor's strip controls are in editor mode, which never commits separator labels.
    /// <inheritdoc/>
    void IFlightStripHost.CommitSeparatorLabel(StripItemViewModel strip, string label) { }

    private static FlightStripEditorViewModel DesignerViewModel()
    {
        var scenario = new Scenario { Id = "designer", Name = "Designer" };
        var session = ScenarioEditSession.OverText("", "designer", ScenarioDocument.FromScenario(scenario).Write());
        return new FlightStripEditorViewModel(
            new FlightStripEditorContext
            {
                Session = session,
                Apply = (_, _) => false,
                Selected = () => null,
                Config = () => null,
                NewId = () => "designer",
                EditPreset = _ => { },
            }
        );
    }

    // Enter and Escape in a strip box or a half-strip cell end its edit: the strip control has no focusable root to move the
    // focus to, so the window moves the focus to the strip's frame, and the box's focus loss commits (Enter) or is skipped
    // (Escape) as the control decides.
    private void OnBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if ((e.Key is not (Key.Enter or Key.Escape)) || (e.Source is not TextBox box))
        {
            return;
        }

        if (box.Classes.Contains("annotation") && StripControl.IsVisualAncestorOf(box))
        {
            StripHost.Focus();
        }
        else if (box.Classes.Contains("halfcell") && HalfStripControl.IsVisualAncestorOf(box))
        {
            HalfPanel.Focus();
        }
    }

    // Enter commits the view time or a timeline row's T+; Escape puts the box back.
    private void OnTimeKeyDown(object? sender, KeyEventArgs e)
    {
        if ((e.Source is not TextBox box) || (e.Key is not (Key.Enter or Key.Escape)))
        {
            return;
        }

        if (ReferenceEquals(box, ViewTimeBox))
        {
            e.Handled = true;
            OnViewTimeKey(box, e.Key);
        }
        else if (box.Classes.Contains("time") && (box.DataContext is FlightStripStepRowViewModel row))
        {
            e.Handled = true;
            OnRowTimeKey(box, row, e.Key);
        }
    }

    private void OnViewTimeKey(TextBox box, Key key)
    {
        if (key == Key.Enter)
        {
            _viewModel.CommitViewTime(box.Text);
            return;
        }

        _viewModel.ViewTimeError = null;
        box.Text = _viewModel.ViewTimeText;
    }

    private static void OnRowTimeKey(TextBox box, FlightStripStepRowViewModel row, Key key)
    {
        if (key == Key.Enter)
        {
            row.CommitTime(box.Text);
            return;
        }

        row.CancelTime();
        box.Text = row.TimeText;
    }

    // Tab and a click elsewhere commit as Enter does; a box Escape put back commits nothing new.
    private void OnTimeLostFocus(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not TextBox box)
        {
            return;
        }

        if (ReferenceEquals(box, ViewTimeBox))
        {
            _viewModel.CommitViewTime(box.Text);
        }
        else if (box.Classes.Contains("time") && (box.DataContext is FlightStripStepRowViewModel row))
        {
            row.CommitTime(box.Text);
        }
    }

    // The boxes are read-only, with the editor's reason as their tooltip, while the strip is not in a bay.
    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FlightStripEditorViewModel.BoxLockText))
        {
            StripControl.AnnotationLockText = _viewModel.BoxLockText;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.Dispose();
    }
}
