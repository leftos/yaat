using Avalonia.Controls;
using Yaat.Client.Services;
using Yaat.Client.ViewModels.Authoring;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// The Export RPO sheet window over one ARTCC's working copies: the tick-box list with Select all and Select none, the
/// count, Export and its status line. It asks where to write the workbook through its own file picker, offering .xlsx.
/// </summary>
public partial class RpoSheetWindow : Window
{
    /// <summary>The key the window's position and size are kept under.</summary>
    public const string GeometryKey = "RpoSheet";

    private static readonly IReadOnlyList<FilePickerFilter> XlsxFilter = [new FilePickerFilter("Excel workbook", ["*.xlsx"])];

    private readonly WindowGeometryHelper _geometry;
    private readonly IFilePickerService _picker;

    // Parameterless ctor for the Avalonia designer / XamlLoader: no list, over default preferences that never read or
    // write the preferences file.
    public RpoSheetWindow()
        : this(null, UserPreferences.CreateDefaults(), FilePickerFactory.Create) { }

    private RpoSheetWindow(RpoSheetViewModel? viewModel, UserPreferences preferences, Func<TopLevel, IFilePickerService> filePickerFactory)
    {
        InitializeComponent();
        AutomationGate.ApplyShowActivated(this);
        _picker = filePickerFactory(this);
        _geometry = new WindowGeometryHelper(this, preferences, GeometryKey, 560, 560);
        _geometry.Restore();
        Title = (viewModel is null) ? "Export RPO sheet" : $"Export RPO sheet - {viewModel.ArtccId}";
        DataContext = viewModel;
    }

    /// <summary>Creates the window over a chooser.</summary>
    /// <param name="viewModel">The chooser over the ARTCC's working copies.</param>
    /// <param name="preferences">Keeps the window's position and size.</param>
    /// <returns>The window, not yet shown.</returns>
    public static RpoSheetWindow Create(RpoSheetViewModel viewModel, UserPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(preferences);
        return new RpoSheetWindow(viewModel, preferences, FilePickerFactory.Create);
    }

    /// <summary>Asks where to write the workbook, over this window, offering the .xlsx filter.</summary>
    /// <param name="suggestedFileName">The file name to offer.</param>
    /// <returns>The picked path; null when cancelled.</returns>
    public Task<string?> PickSavePathAsync(string suggestedFileName) =>
        _picker.SaveFileAsync(new SaveFileOptions("Export RPO sheet", suggestedFileName, XlsxFilter, DefaultExtension: "xlsx"));
}
