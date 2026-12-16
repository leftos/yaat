using Avalonia.Controls;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Sim.Commands;

namespace Yaat.Client.Views;

public static class FavoritesContextMenu
{
    public static MenuItem Build(MainViewModel? vm, AircraftModel? aircraft, string callsign, string initials)
    {
        var menu = new MenuItem { Header = "Favorite Commands" };

        if (vm is null)
        {
            menu.Items.Add(new MenuItem { Header = "(no items)", IsEnabled = false });
            return menu;
        }

        IReadOnlyList<FavoritesMenuEntry> entries = FavoritesContextMenuModel.Build(vm.DisplayFavorites.Select(e => e.Favorite), aircraft);
        if (entries.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "(no items)", IsEnabled = false });
            return menu;
        }

        foreach (FavoritesMenuEntry entry in entries)
        {
            if (entry.IsSpacer)
            {
                menu.Items.Add(new Separator());
                continue;
            }

            string text = entry.CommandText;
            var item = new MenuItem { Header = entry.Label };
            // A favorite carries arbitrary canonical text, so it goes through the VFR gate the same
            // way typed input does — the other menu items are gated when they are built.
            item.Click += async (_, _) =>
            {
                if (CommandFields.NamesIn(text).Count > 0)
                {
                    vm.LoadFavoriteFromMenu(aircraft, callsign, text);
                    return;
                }

                if (vm.TryApplyMenuRouteFixAliases(aircraft, text, CommandScheme.Default(), out string command))
                {
                    await vm.SendGatedCommandForViewAsync(aircraft, callsign, command, initials);
                }
            };
            menu.Items.Add(item);
        }

        return menu;
    }
}
