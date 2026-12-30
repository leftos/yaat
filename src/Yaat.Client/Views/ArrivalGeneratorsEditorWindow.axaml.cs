using Avalonia.Controls;
using Avalonia.Data.Converters;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Views;

public partial class ArrivalGeneratorsEditorWindow : Window
{
    private static readonly ILogger Log = AppLog.CreateLogger<ArrivalGeneratorsEditorWindow>();

    /// <summary>A weight category as the lists show it; the stored value stays the scenario file's.</summary>
    public static FuncValueConverter<string?, string> WeightNameConverter { get; } =
        new(weight => (weight == "SmallPlus") ? "Small+" : (weight ?? ""));

    private readonly Func<string, Task<CommandResultDto>>? _applyCallback;
    private readonly ArrivalGeneratorsSaveAsContext? _saveAs;
    private readonly IFilePickerService _filePicker;

    public ArrivalGeneratorsEditorWindow()
        : this(new ArrivalGeneratorsEditorViewModel([], [], [], [], []), new UserPreferences(), null, null) { }

    public ArrivalGeneratorsEditorWindow(
        ArrivalGeneratorsEditorViewModel viewModel,
        UserPreferences preferences,
        Func<string, Task<CommandResultDto>>? applyCallback,
        ArrivalGeneratorsSaveAsContext? saveAs
    )
    {
        _applyCallback = applyCallback;
        _saveAs = saveAs;
        DataContext = viewModel;
        InitializeComponent();
        _filePicker = FilePickerFactory.Create(this);
        new WindowGeometryHelper(this, preferences, "ArrivalGeneratorsEditor", 760, 560).Restore();

        this.FindControl<Button>("ApplyButton")!.Click += OnApplyClick;
        Button saveAsButton = this.FindControl<Button>("SaveAsButton")!;
        saveAsButton.IsEnabled = saveAs?.CanSaveAs ?? false;
        saveAsButton.Click += OnSaveAsClick;
        this.FindControl<Button>("CloseButton")!.Click += (_, _) => Close();
    }

    private async void OnApplyClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not ArrivalGeneratorsEditorViewModel vm || _applyCallback is null)
        {
            return;
        }

        try
        {
            string json = vm.BuildJson();
            CommandResultDto result = await _applyCallback(json);
            int total = vm.Generators.Count + vm.VfrArrivalGenerators.Count + vm.OverflightGenerators.Count;
            vm.StatusMessage = result.Success
                ? $"Applied {CountText.Of(total, "generator", "generators")}" + (result.Message is not null ? $" — {result.Message}" : "")
                : $"Could not apply the generators: {result.Message?.TrimEnd('.')}.";
        }
        catch (Exception ex)
        {
            Log.ApplyArrivalGeneratorsError(ex);
            vm.StatusMessage = $"Could not apply the generators: {ex.Message.TrimEnd('.')}.";
        }
    }

    private async void OnSaveAsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (
            (DataContext is not ArrivalGeneratorsEditorViewModel vm)
            || (_saveAs is null)
            || !ArrivalGeneratorsSaveAs.IsScenarioUnchanged(vm, _saveAs)
        )
        {
            return;
        }

        string? path = await _filePicker.SaveFileAsync(
            new SaveFileOptions(
                Title: "Save Scenario As…",
                SuggestedFileName: "scenario",
                Filters: [new FilePickerFilter("JSON", ["*.json"])],
                DefaultExtension: "json"
            )
        );

        if (path is null)
        {
            return;
        }

        try
        {
            string? merged = await ArrivalGeneratorsSaveAs.BuildSaveJsonAsync(vm, _saveAs);
            if (merged is null)
            {
                return;
            }

            await File.WriteAllTextAsync(path, merged);
            vm.StatusMessage = $"Saved to {path}";
            Log.ScenarioWithEditedGeneratorsSavedTo(path);
        }
        catch (Exception ex)
        {
            Log.SaveAsFailed(ex);
            vm.StatusMessage = $"Could not save the scenario: {ex.Message.TrimEnd('.')}.";
        }
    }
}

internal static partial class ArrivalGeneratorsEditorWindowLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Apply arrival generators error")]
    internal static partial void ApplyArrivalGeneratorsError(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scenario with edited generators saved to {Path}")]
    internal static partial void ScenarioWithEditedGeneratorsSavedTo(this ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "Save As failed")]
    internal static partial void SaveAsFailed(this ILogger logger, Exception ex);
}
