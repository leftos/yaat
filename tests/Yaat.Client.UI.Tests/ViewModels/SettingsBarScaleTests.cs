using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Client.Views.Settings;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// The Settings window's three Scope bar scales (Settings › Radar › Toolbar scale): loaded from the preferences, committed
/// by Apply, previewed live on the preferences while the window is open and rolled back when it closes unapplied, reset with
/// the Radar section, and found by the search. Each test runs on its own empty preferences file.
/// </summary>
public class SettingsBarScaleTests
{
    [AvaloniaFact(Timeout = 300_000)]
    public void TheScales_LoadFromThePreferences()
    {
        new UserPreferences().SetScopeBarScales(new ScopeBarScales(200, 130, 250));

        var vm = new SettingsViewModel();

        Assert.Equal((200, 130, 250), (vm.StarsDcbScalePercent, vm.EramToolbarScalePercent, vm.ScopeBarScalePercent));
        Assert.Equal(new ScopeBarScales(200, 130, 250), vm.BarScales);
    }

    [AvaloniaFact(Timeout = 300_000)]
    public void Apply_PersistsTheScales()
    {
        var vm = new SettingsViewModel
        {
            StarsDcbScalePercent = 150,
            EramToolbarScalePercent = 200,
            ScopeBarScalePercent = 300,
        };

        vm.ApplyCommand.Execute(null);

        Assert.Equal(new ScopeBarScales(150, 200, 300), new UserPreferences().BarScales);
    }

    [AvaloniaFact(Timeout = 300_000)]
    public void EachScaleChange_AsksForALivePreview()
    {
        var vm = new SettingsViewModel();
        int previews = 0;
        vm.VisualSettingsChanged += () => previews++;

        vm.StarsDcbScalePercent = 150;
        vm.EramToolbarScalePercent = 160;
        vm.ScopeBarScalePercent = 170;

        Assert.Equal(3, previews);
    }

    [AvaloniaFact(Timeout = 300_000)]
    public void ATypedScale_OffItsStep_SnapsToTheNearestStep_InTheFieldsAndTheExport()
    {
        var vm = new SettingsViewModel
        {
            StarsDcbScalePercent = 155,
            EramToolbarScalePercent = 155,
            ScopeBarScalePercent = 155,
        };

        Assert.Equal(new ScopeBarScales(160, 160, 160), vm.BarScales);

        JsonObject staged = JsonNode.Parse(vm.ExportStagedPreferences().Content)!.AsObject();
        Assert.Equal(160, staged["starsDcbScalePercent"]!.GetValue<int>());
        Assert.Equal(160, staged["eramToolbarScalePercent"]!.GetValue<int>());
        Assert.Equal(160, staged["scopeBarScalePercent"]!.GetValue<int>());
    }

    [AvaloniaFact(Timeout = 300_000)]
    public void ResetSection_OnRadar_RestoresEachScaleTo100()
    {
        var vm = new SettingsViewModel
        {
            StarsDcbScalePercent = 150,
            EramToolbarScalePercent = 200,
            ScopeBarScalePercent = 300,
        };
        vm.ApplyCommand.Execute(null);

        vm.SelectedSection = SettingsSectionId.Radar;
        vm.ResetSectionCommand.Execute(null);
        vm.ApplyCommand.Execute(null);

        Assert.Equal(new ScopeBarScales(100, 100, 100), vm.BarScales);
        Assert.Equal(new ScopeBarScales(100, 100, 100), new UserPreferences().BarScales);
    }

    [Theory]
    [InlineData("STARS DCB scale", "StarsDcbScalePercent")]
    [InlineData("ERAM toolbar scale", "EramToolbarScalePercent")]
    [InlineData("YAAT Scope bar scale", "ScopeBarScalePercent")]
    [InlineData("dcb", "StarsDcbScalePercent")]
    [InlineData("toolbar scale", "EramToolbarScalePercent")]
    [InlineData("bar zoom", "ScopeBarScalePercent")]
    public void TheSearch_FindsEachScaleInTheRadarSection(string query, string bindingPath)
    {
        SettingsSearchResult result = SettingsSearch.Run(query, SettingsSearchCatalog.Entries);

        Assert.Contains(result.Matches, e => (e.Section == SettingsSectionId.Radar) && (e.Key == bindingPath) && !e.IsLink);
    }

    [AvaloniaFact(Timeout = 300_000)]
    public void AnUnappliedScale_PreviewsLive_AndClosingTheWindowRestoresIt()
    {
        (MainWindow main, MainViewModel vm) = MainWindowHost.Boot();
        try
        {
            SettingsWindow dialog = OpenRadarSettings(main, vm);

            dialog.ViewModel.StarsDcbScalePercent = 200;
            dialog.ViewModel.EramToolbarScalePercent = 150;
            dialog.ViewModel.ScopeBarScalePercent = 250;
            MainWindowHost.Pump();
            Assert.Equal(new ScopeBarScales(200, 150, 250), vm.Preferences.BarScales);

            dialog.Close();
            MainWindowHost.Pump();

            Assert.Equal(new ScopeBarScales(100, 100, 100), vm.Preferences.BarScales);
            Assert.Equal(new ScopeBarScales(100, 100, 100), new UserPreferences().BarScales);
        }
        finally
        {
            MainWindowHost.CloseAll(main);
        }
    }

    [AvaloniaFact(Timeout = 300_000)]
    public void AnAppliedScale_StaysWhenTheWindowCloses()
    {
        (MainWindow main, MainViewModel vm) = MainWindowHost.Boot();
        try
        {
            SettingsWindow dialog = OpenRadarSettings(main, vm);

            dialog.ViewModel.StarsDcbScalePercent = 200;
            MainWindowHost.Pump();
            dialog.ViewModel.ApplyCommand.Execute(null);
            dialog.Close();
            MainWindowHost.Pump();

            Assert.Equal(200, vm.Preferences.StarsDcbScalePercent);
            Assert.Equal(200, new UserPreferences().StarsDcbScalePercent);
        }
        finally
        {
            MainWindowHost.CloseAll(main);
        }
    }

    [AvaloniaFact(Timeout = 300_000)]
    public void ATypedOffStepValue_InTheRadarField_ShowsTheSnappedScale()
    {
        (MainWindow main, MainViewModel vm) = MainWindowHost.Boot();
        try
        {
            SettingsWindow dialog = OpenRadarSettings(main, vm);
            MainWindowHost.Pump();
            // The Toolbar scale card opens the Radar section, its STARS DCB field first of the three.
            NumericUpDown stars = dialog
                .GetVisualDescendants()
                .OfType<RadarSection>()
                .Single()
                .GetVisualDescendants()
                .OfType<NumericUpDown>()
                .First();
            Assert.Equal(dialog.ViewModel.StarsDcbScalePercent, (int)stars.Value!.Value);

            stars.Value = 155;
            MainWindowHost.Pump();

            Assert.Equal(160m, stars.Value);
            if (stars.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() is { } text)
            {
                Assert.Equal("160", text.Text);
            }
        }
        finally
        {
            MainWindowHost.CloseAll(main);
        }
    }

    private static SettingsWindow OpenRadarSettings(MainWindow main, MainViewModel vm)
    {
        vm.RequestSettings(SettingsSectionId.Radar);
        Dispatcher.UIThread.RunJobs();
        return Assert.Single(main.OwnedWindows.OfType<SettingsWindow>());
    }
}
