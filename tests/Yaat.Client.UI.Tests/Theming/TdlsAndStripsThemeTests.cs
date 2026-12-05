using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.UI.Tests.Views;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.VStrips;

namespace Yaat.Client.UI.Tests.Theming;

/// <summary>
/// vTDLS follows the app theme unless its theme is set by hand (Settings or the Facility Menu toggle, saved), and vStrips
/// themes only its chrome: the strip paper keeps its own palette in both themes.
/// </summary>
public class TdlsAndStripsThemeTests
{
    [AvaloniaFact]
    public async Task TdlsTheme_FollowApp_FollowsTheAppTheme()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        Assert.Equal(TdlsThemeMode.FollowApp, vm.Preferences.TdlsTheme);
        await vm.OpenTdlsEntryForFacilityAsync("FAC2");
        Assert.Equal(2, vm.TdlsEntries.Count);

        vm.ApplyAppTheme(isDark: false);
        Assert.All(vm.TdlsEntries, e => Assert.False(e.Vm.IsDarkMode));

        vm.ApplyAppTheme(isDark: true);
        Assert.All(vm.TdlsEntries, e => Assert.True(e.Vm.IsDarkMode));
    }

    [AvaloniaFact]
    public async Task TdlsTheme_SetByHand_PersistsAcrossRestartAndAppThemeChange()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        try
        {
            await vm.OpenTdlsEntryForFacilityAsync("FAC2");
            vm.ApplyAppTheme(isDark: false);

            // The Facility Menu's Dark Mode toggle.
            vm.VTdls.IsDarkMode = true;
            Assert.All(vm.TdlsEntries, e => Assert.True(e.Vm.IsDarkMode));
            Assert.Equal(TdlsThemeMode.Dark, new UserPreferences().TdlsTheme);

            vm.ApplyAppTheme(isDark: true);
            vm.ApplyAppTheme(isDark: false);
            Assert.All(vm.TdlsEntries, e => Assert.True(e.Vm.IsDarkMode));

            var restarted = new MainViewModel(new FakeFilePickerService());
            restarted.ApplyAppTheme(isDark: false);
            Assert.All(restarted.TdlsEntries, e => Assert.True(e.Vm.IsDarkMode));
        }
        finally
        {
            vm.Preferences.SetTdlsTheme(TdlsThemeMode.FollowApp);
        }
    }

    [AvaloniaFact]
    public async Task Tdls_NewEntry_TakesAppTheme()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.ApplyAppTheme(isDark: false);

        await vm.OpenTdlsEntryForFacilityAsync("FAC2");

        VTdlsDockEntryViewModel added = vm.TdlsEntries[^1];
        Assert.False(added.Vm.IsDarkMode);
    }

    [AvaloniaFact]
    public void Strips_PaperUnchanged_ChromeFollows()
    {
        (VStripsViewModel stripsVm, _) = VStripsViewInteractionTests.MakeVm();
        var view = new VStripsView { DataContext = stripsVm };
        var window = new Window
        {
            Width = 1200,
            Height = 700,
            Content = view,
        };
        window.ShowAndRunLayout();
        try
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            HeadlessWindowExtensions.PumpDispatcher();

            Color[] panelFills =
            [
                .. view.GetVisualDescendants().OfType<Panel>().Select(p => p.Background).OfType<ISolidColorBrush>().Select(b => b.Color),
            ];
            Assert.Contains(Color.Parse("#FFFFFF"), panelFills);
            Assert.DoesNotContain(Color.Parse("#252529"), panelFills);

            Assert.True(view.TryFindResource("StripCellBrush", view.ActualThemeVariant, out object? paper));
            Assert.Equal(Color.Parse("#EEEBE0"), ((ISolidColorBrush)paper!).Color);
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            window.Close();
        }
    }
}
