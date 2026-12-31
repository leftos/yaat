using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Tests.Views;

public partial class FavoritesPanelInteractionTests
{
    [AvaloniaFact]
    public void EditFlyout_PasteWithNothingCopied_SaysWhyItIsGrayed()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        FavoriteSet set = LoadedSet(vm, "FPI-PasteWhy");
        FavoriteCommand button = RealButton("FPI-PasteWhyButton");
        vm.AddFavorite(button, [set.Id]);
        (Window window, FavoritesBarView view) = ShowPalette(vm);
        try
        {
            OpenEditFlyout(window, view, button.Id, set.Id);
            Button paste = EditFlyoutButton(view, "Paste");

            Assert.False(paste.IsEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(paste));
        }
        finally
        {
            window.Close();
            vm.FavoriteStore.DeleteFavorite(button.Id);
            vm.FavoriteStore.DeleteSet(set.Id);
        }
    }
}
