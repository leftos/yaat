using Avalonia.Controls;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// A menu row's text as a test reads it: a string header, or the text of a <see cref="TextBlock"/> header (the aircraft
/// menu's header title and its upper-case section titles); null for any other header.
/// </summary>
internal static class MenuItemText
{
    public static string? Of(MenuItem item) =>
        item.Header switch
        {
            string text => text,
            TextBlock block => block.Text,
            _ => null,
        };
}
