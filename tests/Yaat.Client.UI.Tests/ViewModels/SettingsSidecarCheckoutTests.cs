using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Settings;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// Settings › Ground › Sidecar checkout folder: the folder the Airport Editor's Write sidecar writes into is saved by
/// Apply, its hint says whether it is a YAAT source checkout as soon as it is chosen, and the Settings search finds it.
/// </summary>
public sealed class SettingsSidecarCheckoutTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "yaat-settings-checkout-" + Guid.NewGuid().ToString("N"));

    public SettingsSidecarCheckoutTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [AvaloniaFact(Timeout = 300_000)]
    public void Apply_SavesTheFolder_AndAClearedFieldClearsIt()
    {
        var vm = new SettingsViewModel { SidecarCheckoutFolder = _root };
        vm.ApplyCommand.Execute(null);

        Assert.Equal(_root, new UserPreferences().SidecarCheckoutFolder);
        Assert.Equal(_root, new SettingsViewModel().SidecarCheckoutFolder);

        vm.SidecarCheckoutFolder = "";
        vm.ApplyCommand.Execute(null);

        Assert.Null(new UserPreferences().SidecarCheckoutFolder);
    }

    [AvaloniaFact(Timeout = 300_000)]
    public void Hint_TellsACheckoutFromAnotherFolder_AsSoonAsItIsChosen()
    {
        var vm = new SettingsViewModel();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.Equal(SettingsViewModel.SidecarCheckoutNoneHint, vm.SidecarCheckoutFolderHint);

        vm.SidecarCheckoutFolder = _root;

        Assert.Contains(nameof(SettingsViewModel.SidecarCheckoutFolderHint), changed);
        Assert.Contains("yaat.slnx", vm.SidecarCheckoutFolderHint, StringComparison.Ordinal);

        File.WriteAllText(Path.Combine(_root, "yaat.slnx"), "<Solution />");
        Directory.CreateDirectory(Path.Combine(_root, "src", "Yaat.Sim", "Data", "ARTCCs", "ZOA"));
        vm.SidecarCheckoutFolder = _root + Path.DirectorySeparatorChar;

        Assert.Equal(SettingsViewModel.SidecarCheckoutValidHint, vm.SidecarCheckoutFolderHint);
    }

    [Theory]
    [InlineData("sidecar")]
    [InlineData("checkout folder")]
    [InlineData("airport editor sidecar")]
    public void Search_FindsTheFieldInGround(string query)
    {
        SettingsSearchResult result = SettingsSearch.Run(query, SettingsSearchCatalog.Entries);

        Assert.Contains(result.Matches, e => (e.Section == SettingsSectionId.Ground) && (e.Key == "SidecarCheckoutFolder"));
    }
}
