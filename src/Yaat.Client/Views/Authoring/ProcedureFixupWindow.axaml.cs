using Avalonia.Controls;
using Yaat.Client.Services;
using Yaat.Client.ViewModels.Authoring;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// The Procedure fixup window over one ARTCC: the scope box and Refresh, the list of out-of-date SIDs and STARs grouped by
/// scenario then aircraft with their ticks, Fix selected and its result per copy. It analyses when it opens; closing it
/// disposes the view model.
/// </summary>
public partial class ProcedureFixupWindow : Window
{
    /// <summary>The key the window's position and size are kept under.</summary>
    public const string GeometryKey = "ProcedureFixup";

    private readonly ProcedureFixupViewModel? _viewModel;
    private readonly WindowGeometryHelper _geometry;

    // Parameterless ctor for the Avalonia designer / XamlLoader: no analysis, over default preferences that never read or
    // write the preferences file.
    public ProcedureFixupWindow()
        : this(null, UserPreferences.CreateDefaults(), "Procedure fixup") { }

    private ProcedureFixupWindow(ProcedureFixupViewModel? viewModel, UserPreferences preferences, string title)
    {
        InitializeComponent();
        AutomationGate.ApplyShowActivated(this);
        _viewModel = viewModel;
        _geometry = new WindowGeometryHelper(this, preferences, GeometryKey, 900, 620);
        _geometry.Restore();
        Title = title;
        DataContext = viewModel;
        Opened += OnOpened;
        Closed += OnClosed;
    }

    /// <summary>Creates the window over a fixup; it analyses when it opens, and closing it disposes the view model.</summary>
    /// <param name="viewModel">The fixup over the ARTCC's working copies.</param>
    /// <param name="preferences">Keeps the window's position and size.</param>
    /// <param name="title">The window title.</param>
    /// <returns>The window, not yet shown.</returns>
    public static ProcedureFixupWindow Create(ProcedureFixupViewModel viewModel, UserPreferences preferences, string title)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(title);
        return new ProcedureFixupWindow(viewModel, preferences, title);
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        Opened -= OnOpened;
        _viewModel?.StartAnalysis();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        Closed -= OnClosed;
        _viewModel?.Dispose();
    }
}
