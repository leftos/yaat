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
        ThemeBind.Bind(window, TemplatedControl.BackgroundProperty, ThemeKeys.WindowBackground);
        try
        {
            window.Show();
            App.ApplyTheme(AppThemeMode.Light);
            Assert.Equal(Color.Parse("#F4F5F7"), Assert.IsType<ISolidColorBrush>(window.Background, exactMatch: false).Color);
            App.ApplyTheme(AppThemeMode.Dark);
            Assert.Equal(Color.Parse("#1C1D20"), Assert.IsType<ISolidColorBrush>(window.Background, exactMatch: false).Color);
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
            window.Close();
        }
    }

    [AvaloniaFact(Timeout = 300_000)]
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

    [AvaloniaFact(Timeout = 300_000)]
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

    [AvaloniaFact(Timeout = 300_000)]
    public void TdlsTheme_InSettings_PreviewsAndCancelReverts()
    {
        (MainWindow main, MainViewModel vm) = MainWindowHost.Boot();
        try
        {
            Assert.Equal(TdlsThemeMode.FollowApp, vm.Preferences.TdlsTheme);
            Assert.True(vm.VTdls.IsDarkMode);

            SettingsWindow dialog = OpenSettings(main);
            dialog.ViewModel.SelectedTdlsThemeIndex = (int)TdlsThemeMode.Light;
            Dispatcher.UIThread.RunJobs();

            // Previewed live, not committed.
            Assert.False(vm.VTdls.IsDarkMode);
            Assert.Equal(TdlsThemeMode.FollowApp, vm.Preferences.TdlsTheme);

            Click(dialog, "CancelButton");

            Assert.True(vm.VTdls.IsDarkMode);
            Assert.Equal(TdlsThemeMode.FollowApp, vm.Preferences.TdlsTheme);
        }
        finally
        {
            MainWindowHost.CloseAll(main);
            vm.Preferences.SetTdlsTheme(TdlsThemeMode.FollowApp);
            App.ApplyTheme(AppThemeMode.Dark);
        }
    }

    [AvaloniaFact(Timeout = 300_000)]
    public void TdlsTheme_ToggledWhileSettingsOpen_SurvivesCancel()
    {
        (MainWindow main, MainViewModel vm) = MainWindowHost.Boot();
        try
        {
            Assert.True(vm.VTdls.IsDarkMode);
            Assert.Equal(TdlsThemeMode.FollowApp, vm.Preferences.TdlsTheme);

            SettingsWindow dialog = OpenSettings(main);

            // The Facility Menu's Dark Mode toggle saves at once, behind the dialog's back.
            vm.VTdls.IsDarkMode = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(TdlsThemeMode.Light, vm.Preferences.TdlsTheme);

            Click(dialog, "CancelButton");

            // Cancel restores the saved vTDLS theme, not the one Settings opened with.
            Assert.False(vm.VTdls.IsDarkMode);
            Assert.Equal(TdlsThemeMode.Light, vm.Preferences.TdlsTheme);
        }
        finally
        {
            MainWindowHost.CloseAll(main);
            vm.Preferences.SetTdlsTheme(TdlsThemeMode.FollowApp);
            App.ApplyTheme(AppThemeMode.Dark);
        }
    }

    [AvaloniaFact(Timeout = 300_000)]
    public void TdlsTheme_ToggledWhileSettingsOpen_SurvivesApply()
    {
        (MainWindow main, MainViewModel vm) = MainWindowHost.Boot();
        try
        {
            SettingsWindow dialog = OpenSettings(main);

            // The Facility Menu's Dark Mode toggle saves at once, behind the dialog's back.
            vm.VTdls.IsDarkMode = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(TdlsThemeMode.Light, vm.Preferences.TdlsTheme);

            Click(dialog, "ApplyButton");
            Dispatcher.UIThread.RunJobs();

            // Apply commits the rows the user touched, not the stale TDLS row the dialog opened with.
            Assert.Equal(TdlsThemeMode.Light, vm.Preferences.TdlsTheme);
            Assert.False(vm.VTdls.IsDarkMode);

            Click(dialog, "CancelButton");
            Assert.Equal(TdlsThemeMode.Light, vm.Preferences.TdlsTheme);
            Assert.False(vm.VTdls.IsDarkMode);
        }
        finally
        {
            MainWindowHost.CloseAll(main);
            vm.Preferences.SetTdlsTheme(TdlsThemeMode.FollowApp);
            App.ApplyTheme(AppThemeMode.Dark);
        }
    }

    [AvaloniaFact(Timeout = 300_000)]
    public void TdlsTheme_RestoreDefaultsToTheSameValue_CommitsOnApply()
    {
        (MainWindow main, MainViewModel vm) = MainWindowHost.Boot();
        try
        {
            SettingsWindow dialog = OpenSettings(main);
            vm.VTdls.IsDarkMode = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(TdlsThemeMode.Light, vm.Preferences.TdlsTheme);

            SettingsViewModel settings = dialog.ViewModel;
            settings.SelectedSection = SettingsSectionId.Appearance;
            settings.ResetSectionCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            Click(dialog, "ApplyButton");
            Dispatcher.UIThread.RunJobs();

            // Restore defaults set the row even though it held this value, so Apply committed it.
            Assert.Equal(TdlsThemeMode.FollowApp, vm.Preferences.TdlsTheme);
        }
        finally
        {
            MainWindowHost.CloseAll(main);
            vm.Preferences.SetTdlsTheme(TdlsThemeMode.FollowApp);
            App.ApplyTheme(AppThemeMode.Dark);
        }
    }

    [AvaloniaFact(Timeout = 300_000)]
    public void TdlsTheme_ToggledAfterApply_SurvivesASecondApply()
    {
        (MainWindow main, MainViewModel vm) = MainWindowHost.Boot();
        try
        {
            SettingsWindow dialog = OpenSettings(main);
            dialog.ViewModel.SelectedTdlsThemeIndex = (int)TdlsThemeMode.Dark;
            Click(dialog, "ApplyButton");
            Assert.Equal(TdlsThemeMode.Dark, vm.Preferences.TdlsTheme);

            // The Facility Menu's Dark Mode toggle saves at once, after the row was committed.
            vm.VTdls.IsDarkMode = false;
            Dispatcher.UIThread.RunJobs();

            dialog.ViewModel.TerminalFontSize += 1;
            Dispatcher.UIThread.RunJobs();
            Click(dialog, "ApplyButton");
            Dispatcher.UIThread.RunJobs();

            // The row was committed, so neither the preview nor the second Apply writes its old value back.
            Assert.Equal(TdlsThemeMode.Light, vm.Preferences.TdlsTheme);
            Assert.False(vm.VTdls.IsDarkMode);
        }
        finally
        {
            MainWindowHost.CloseAll(main);
            vm.Preferences.SetTdlsTheme(TdlsThemeMode.FollowApp);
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
