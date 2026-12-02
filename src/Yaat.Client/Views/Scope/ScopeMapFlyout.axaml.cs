using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Views.Scope;

/// <summary>
/// The video-map search popup's content over the <see cref="ScopeViewModel"/> in its DataContext: the search box filters
/// <see cref="ScopeViewModel.MapSearchRows"/>, Enter anywhere in it runs <see cref="ScopeViewModel.SubmitMapSearch"/>, Esc
/// anywhere in it closes the popup, and a row's checkbox turns its map on or off through <see cref="ScopeViewModel.ToggleMapRow"/>.
/// </summary>
public partial class ScopeMapFlyout : UserControl
{
    public ScopeMapFlyout()
    {
        InitializeComponent();
        // Tunnelling, so Enter and Esc are the popup's wherever its focus is: in the box, on a checkbox or on the list.
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>Puts the focus in the search box, as the popup opens.</summary>
    internal void FocusSearch() => SearchBox.Focus();

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not ScopeViewModel vm)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            vm.SubmitMapSearch();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.IsMapSearchOpen = false;
            e.Handled = true;
        }
    }

    private void OnRowClick(object? sender, RoutedEventArgs e)
    {
        if ((sender is CheckBox { DataContext: ScopeMapSearchRow row }) && (DataContext is ScopeViewModel vm))
        {
            vm.ToggleMapRow(row.Toggle);
        }
    }
}
