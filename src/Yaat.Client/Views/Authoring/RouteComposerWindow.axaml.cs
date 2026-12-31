using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Models;
using Yaat.Client.Services;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring.Routes;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// The route composer window: the route library filtered to the composer's ARTCC on the left (Show all ARTCCs lists every
/// route), the name and colour of the route being edited with New, Save and Delete; the map in the centre with a Maps
/// drop-down of the ARTCC's video maps; under it the route's nav-path text and the warning or failure line; the navdata
/// state in the status bar. The map list loads off the UI thread when the window opens, and a map loads when its box is
/// ticked. New or picking another route with unsaved edits asks Save, Discard changes or Cancel first. Code-behind only wires the
/// view model to the canvas and answers the view model's question.
/// </summary>
public sealed partial class RouteComposerWindow : Window, IRouteComposerPrompts, IDisposable
{
    /// <summary>The key the window's position and size are kept under.</summary>
    public const string GeometryKey = "RouteComposer";

    private const string SaveChoiceButton = "Save";
    private const string DiscardChoiceButton = ScenarioBrowserPrompts.DiscardButton;
    private const string CancelChoiceButton = "Cancel";

    private readonly CancellationTokenSource _closing = new();
    private bool _disposed;
    private readonly WindowGeometryHelper _geometry;

    // Parameterless ctor for the Avalonia designer / XamlLoader: it loads no map and lists the per-user library.
    public RouteComposerWindow()
        : this(
            prompts => new RouteComposerViewModel(
                new RouteComposerContext(
                    "ZOA",
                    FixResolutionContext.None,
                    _ => Task.FromResult<IReadOnlyList<RouteComposerMap>>([]),
                    (_, _) => Task.FromResult<VideoMapData?>(null)
                ),
                new RouteLibrary(),
                () => null,
                prompts
            ),
            new UserPreferences()
        ) { }

    /// <summary>Creates the window over a composer and starts loading its video maps.</summary>
    /// <param name="createViewModel">Builds the composer over the window's own prompts.</param>
    /// <param name="preferences">Keeps the window's position and size.</param>
    public RouteComposerWindow(Func<IRouteComposerPrompts, RouteComposerViewModel> createViewModel, UserPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(createViewModel);
        ArgumentNullException.ThrowIfNull(preferences);
        InitializeComponent();
        AutomationGate.ApplyShowActivated(this);
        _geometry = new WindowGeometryHelper(this, preferences, GeometryKey, 1100, 750);
        _geometry.Restore();
        ViewModel = createViewModel(this);
        DataContext = ViewModel;
        Title = ViewModel.Title;
        MapCanvas.ViewModel = ViewModel;
        ViewModel.RouteLoaded += OnRouteLoaded;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        Closed += OnClosed;
        LoadTask = LoadAsync();
    }

    /// <summary>Gets the composer the window shows.</summary>
    public RouteComposerViewModel ViewModel { get; }

    /// <summary>Gets the load of the video maps, done once the canvas shows them or the message line says why not. Test seam.</summary>
    internal Task LoadTask { get; }

    /// <summary>Creates the composer window for an ARTCC over the loaded navigation database, if any.</summary>
    /// <param name="context">The ARTCC, fix resolution and maps the composer opens over.</param>
    /// <param name="library">The per-user route library.</param>
    /// <param name="preferences">Keeps the window's position and size.</param>
    /// <returns>The window, not yet shown.</returns>
    public static RouteComposerWindow Create(RouteComposerContext context, RouteLibrary library, UserPreferences preferences) =>
        new(prompts => new RouteComposerViewModel(context, library, () => NavigationDatabase.InstanceOrNull, prompts), preferences);

    /// <inheritdoc />
    public async Task<UnsavedChangesChoice> AskUnsavedRouteChangesAsync(string routeName) =>
        UnsavedChoiceOf(await MessageBoxPresenter.ShowCustomAsync(this, UnsavedRouteParams(routeName)));

    // The unsaved-route box: Save, the default, then Discard changes, then Cancel, the Esc answer.
    internal static MessageBoxCustomParams UnsavedRouteParams(string routeName) =>
        new()
        {
            ContentTitle = "Unsaved route",
            ContentMessage = RouteComposerPromptText.UnsavedChanges(routeName),
            ButtonDefinitions =
            [
                new ButtonDefinition { Name = SaveChoiceButton, IsDefault = true },
                new ButtonDefinition { Name = DiscardChoiceButton },
                new ButtonDefinition { Name = CancelChoiceButton, IsCancel = true },
            ],
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };

    // The choice a button of the unsaved-route box stands for; anything else, a closed box included, keeps the route.
    internal static UnsavedChangesChoice UnsavedChoiceOf(string answer) =>
        answer switch
        {
            SaveChoiceButton => UnsavedChangesChoice.Save,
            DiscardChoiceButton => UnsavedChangesChoice.Discard,
            _ => UnsavedChangesChoice.Cancel,
        };

    private async Task LoadAsync()
    {
        CancellationToken ct = _closing.Token;
        await ViewModel.LoadMapsAsync(ct);
        if (!ct.IsCancellationRequested)
        {
            MapCanvas.FitToContent();
        }
    }

    private void OnRouteLoaded(object? sender, EventArgs e) => MapCanvas.FitToContent();

    // A pick the composer answered Cancel on puts the list back on the loaded route once the composer settles; the list may
    // have taken the clicked row's selection meanwhile, so it is asserted again after this pass.
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RouteComposerViewModel.SelectedRoute))
        {
            Dispatcher.UIThread.Post(() => RouteList.SelectedItem = ViewModel.SelectedRoute, DispatcherPriority.Background);
        }
    }

    private void OnClosed(object? sender, EventArgs e) => Dispose();

    /// <summary>Cancels the load and disposes the view model and the map; called when the window closes. Harmless when called again.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _closing.Cancel();
        _closing.Dispose();
        ViewModel.RouteLoaded -= OnRouteLoaded;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.Dispose();
        MapCanvas.Dispose();
    }
}
