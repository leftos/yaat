using Avalonia.Controls;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Views;

public partial class WeatherTimelineEditorWindow : Window
{
    private static readonly ILogger Log = AppLog.CreateLogger<WeatherTimelineEditorWindow>();

    private readonly Func<string, string, Task>? _applyCallback;
    private readonly IFilePickerService _filePicker;

    public WeatherTimelineEditorWindow()
        : this(WeatherTimelineEditorViewModel.CreateEmpty(""), new UserPreferences(), null) { }

    public WeatherTimelineEditorWindow(
        WeatherTimelineEditorViewModel viewModel,
        UserPreferences preferences,
        Func<string, string, Task>? applyCallback
    )
    {
        _applyCallback = applyCallback;
        DataContext = viewModel;
        InitializeComponent();
        _filePicker = FilePickerFactory.Create(this);
        new WindowGeometryHelper(this, preferences, "WeatherTimelineEditor", 800, 600).Restore();

        this.FindControl<Button>("ApplyButton")!.Click += OnApplyClick;
        this.FindControl<Button>("SaveAsButton")!.Click += OnSaveAsClick;
        this.FindControl<Button>("CloseButton")!.Click += (_, _) => Close();
    }

    private async void OnApplyClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not WeatherTimelineEditorViewModel vm || _applyCallback is null)
        {
            return;
        }

        try
        {
            string json = vm.BuildJson();
            string name = string.IsNullOrWhiteSpace(vm.Name) ? "Custom Weather" : vm.Name;
            await _applyCallback(json, name);
        }
        catch (Exception ex)
        {
            Log.ApplyWeatherError(ex);
        }
    }

    private async void OnSaveAsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not WeatherTimelineEditorViewModel vm)
        {
            return;
        }

        string? path = await _filePicker.SaveFileAsync(
            new SaveFileOptions(
                Title: "Save Weather As…",
                SuggestedFileName: string.IsNullOrWhiteSpace(vm.Name) ? "weather" : vm.Name,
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
            string json = vm.BuildJson();
            await File.WriteAllTextAsync(path, json);
            Log.WeatherSavedTo(path);
        }
        catch (Exception ex)
        {
            Log.SaveWeatherError(ex);
        }
    }
}

internal static partial class WeatherTimelineEditorWindowLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Apply weather error")]
    internal static partial void ApplyWeatherError(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Weather saved to {Path}")]
    internal static partial void WeatherSavedTo(this ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "Save weather error")]
    internal static partial void SaveWeatherError(this ILogger logger, Exception ex);
}
