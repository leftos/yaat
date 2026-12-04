using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Theming;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Tests.Theming;

public class AppThemeTests
{
    [AvaloniaFact]
    public void ApplyTheme_SetsRequestedVariant()
    {
        try
        {
            App.ApplyTheme(AppThemeMode.Light);
            Assert.Equal(ThemeVariant.Light, Application.Current!.RequestedThemeVariant);
            App.ApplyTheme(AppThemeMode.System);
            Assert.Equal(ThemeVariant.Default, Application.Current!.RequestedThemeVariant);
            App.ApplyTheme(AppThemeMode.Dark);
            Assert.Equal(ThemeVariant.Dark, Application.Current!.RequestedThemeVariant);
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
        }
    }

    [AvaloniaFact]
    public void OpenWindow_RecolorsOnSwitch()
    {
        var window = new Window();
        ThemeBind.Brush(window, TemplatedControl.BackgroundProperty, ThemeKeys.WindowBackground);
        try
        {
            window.Show();
            App.ApplyTheme(AppThemeMode.Light);
            Assert.Equal(Color.Parse("#F4F5F7"), Assert.IsAssignableFrom<ISolidColorBrush>(window.Background).Color);
            App.ApplyTheme(AppThemeMode.Dark);
            Assert.Equal(Color.Parse("#1C1D20"), Assert.IsAssignableFrom<ISolidColorBrush>(window.Background).Color);
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
            window.Close();
        }
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void SettingsThemeChange_PreviewsAndReverts()
    {
        (MainWindow main, MainViewModel vm) = MainWindowHost.Boot();
        try
        {
            Assert.Equal(AppThemeMode.Dark, vm.Preferences.AppTheme);
            Assert.Equal(ThemeVariant.Dark, Application.Current!.RequestedThemeVariant);

            SettingsWindow dialog = OpenSettings(main);
            dialog.ViewModel.SelectedAppThemeIndex = (int)AppThemeMode.Light;
            Dispatcher.UIThread.RunJobs();

            // MainWindow's own OnPreview applied the staged theme without committing it.
            Assert.Equal(ThemeVariant.Light, Application.Current!.RequestedThemeVariant);
            Assert.Equal(AppThemeMode.Dark, vm.Preferences.AppTheme);

            Click(dialog, "CancelButton");

            // MainWindow's RestoreSettingsPreview put the snapshot theme back.
            Assert.Equal(ThemeVariant.Dark, Application.Current!.RequestedThemeVariant);
            Assert.Equal(AppThemeMode.Dark, vm.Preferences.AppTheme);
        }
        finally
        {
            MainWindowHost.CloseAll(main);
            App.ApplyTheme(AppThemeMode.Dark);
        }
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void SettingsThemeApply_CommitsAndSurvivesCancel()
    {
        (MainWindow main, MainViewModel vm) = MainWindowHost.Boot();
        try
        {
            SettingsWindow dialog = OpenSettings(main);
            dialog.ViewModel.SelectedAppThemeIndex = (int)AppThemeMode.Light;
            Click(dialog, "ApplyButton");
            Assert.Equal(AppThemeMode.Light, vm.Preferences.AppTheme);
            Assert.Equal(ThemeVariant.Light, Application.Current!.RequestedThemeVariant);

            dialog.ViewModel.SelectedAppThemeIndex = (int)AppThemeMode.System;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(ThemeVariant.Default, Application.Current!.RequestedThemeVariant);

            Click(dialog, "CancelButton");

            // Cancel rolls back to the last Apply, not to the state at opening.
            Assert.Equal(ThemeVariant.Light, Application.Current!.RequestedThemeVariant);
        }
        finally
        {
            MainWindowHost.CloseAll(main);
            App.ApplyTheme(AppThemeMode.Dark);
        }
    }

    private static SettingsWindow OpenSettings(MainWindow main)
    {
        main.FindControl<MenuItem>("SettingsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        return Assert.Single(main.OwnedWindows.OfType<SettingsWindow>());
    }

    private static void Click(SettingsWindow dialog, string buttonName)
    {
        dialog.FindControl<Button>(buttonName)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }
}
