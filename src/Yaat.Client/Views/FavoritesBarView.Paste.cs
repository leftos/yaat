using Avalonia.Controls;

namespace Yaat.Client.Views;

public partial class FavoritesBarView
{
    private static void SetPasteState(Button pasteBtn, bool canPaste)
    {
        const string Replace = "Replace this button with a copy of the copied button, or with the cut button";
        pasteBtn.IsEnabled = canPaste;
        ToolTip.SetTip(pasteBtn, canPaste ? Replace : "Copy or cut a button first.");
        ToolTip.SetShowOnDisabled(pasteBtn, true);
    }
}
