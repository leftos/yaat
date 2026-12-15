using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The aircraft right-click Favorite Commands route: a favorite whose text holds fields selects the clicked aircraft and
/// loads into the command box with the first field selected instead of sending.
/// </summary>
public class FavoritesContextMenuTests
{
    [AvaloniaFact]
    public async Task MenuEntryWithFields_SelectsClickedAircraft_LoadsTextWithFirstFieldSelected_AndSendsNothing()
    {
        (MainWindow main, MainViewModel vm) = await MainWindowHost.BootDockedScopeAsync();
        FavoriteCommand? favorite = null;
        try
        {
            favorite = new FavoriteCommand
            {
                Label = "FieldMenuFav",
                CommandText = "CM &alt; DCT &fix",
                Category = FavoriteCommandCategory.Air,
            };
            vm.AddFavorite(favorite, [vm.FavoriteStore.GlobalSet.Id]);
            Dispatcher.UIThread.RunJobs();
            var aircraft = new AircraftModel { Callsign = "UAL3831", IsOnGround = false };
            vm.Aircraft.Add(aircraft);
            vm.SelectedAircraft = null;
            vm.StatusText = "Disconnected";

            MenuItem menu = FavoritesContextMenu.Build(vm, aircraft, aircraft.Callsign, "AB");
            MenuItem item = menu.Items.OfType<MenuItem>().Single(i => (i.Header as string) == "FieldMenuFav");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            MainWindowHost.Pump();

            CommandInputView commandView = Assert.IsType<CommandInputView>(main.FindControl<CommandInputView>("CommandInputView"));
            TextBox box = Assert.IsType<TextBox>(commandView.FindControl<TextBox>("CommandInput"));
            Assert.Same(aircraft, vm.SelectedAircraft);
            Assert.Equal("CM &alt; DCT &fix", vm.CommandText);
            Assert.Equal("CM &alt; DCT &fix", box.Text);
            Assert.Equal("&alt", box.SelectedText);
            Assert.Equal("Disconnected", vm.StatusText);
            Assert.Null(vm.LastSubmission);
        }
        finally
        {
            if (favorite is not null)
            {
                vm.DeleteFavorite(favorite.Id);
                Dispatcher.UIThread.RunJobs();
            }

            MainWindowHost.CloseAll(main);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task MenuEntryWithFields_NoAircraftModel_LoadsCallsignPrefixedText_WithFirstFieldSelected()
    {
        (MainWindow main, MainViewModel vm) = await MainWindowHost.BootDockedScopeAsync();
        FavoriteCommand? favorite = null;
        try
        {
            favorite = new FavoriteCommand
            {
                Label = "FieldMenuFavNoAircraft",
                CommandText = "CM &alt; DCT &fix",
                Category = FavoriteCommandCategory.Air,
            };
            vm.AddFavorite(favorite, [vm.FavoriteStore.GlobalSet.Id]);
            Dispatcher.UIThread.RunJobs();
            vm.SelectedAircraft = null;
            vm.StatusText = "Disconnected";

            MenuItem menu = FavoritesContextMenu.Build(vm, aircraft: null, "UAL3831", "AB");
            MenuItem item = menu.Items.OfType<MenuItem>().Single(i => (i.Header as string) == "FieldMenuFavNoAircraft");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            MainWindowHost.Pump();

            CommandInputView commandView = Assert.IsType<CommandInputView>(main.FindControl<CommandInputView>("CommandInputView"));
            TextBox box = Assert.IsType<TextBox>(commandView.FindControl<TextBox>("CommandInput"));
            Assert.Null(vm.SelectedAircraft);
            Assert.Equal("UAL3831 CM &alt; DCT &fix", vm.CommandText);
            Assert.Equal("UAL3831 CM &alt; DCT &fix", box.Text);
            Assert.Equal("&alt", box.SelectedText);
            Assert.Equal("Disconnected", vm.StatusText);
            Assert.Null(vm.LastSubmission);
        }
        finally
        {
            if (favorite is not null)
            {
                vm.DeleteFavorite(favorite.Id);
                Dispatcher.UIThread.RunJobs();
            }

            MainWindowHost.CloseAll(main);
            Dispatcher.UIThread.RunJobs();
        }
    }
}
