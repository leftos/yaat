using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Views;

/// <summary>
/// The command box's keys and clicks while the suggestion list asks which of several matching aircraft a line means. The arrows
/// and Escape are the ordinary list's own.
/// </summary>
public partial class CommandInputView
{
    // The key whose press opened the list or made a pick, until it is let go. Held down, it repeats, and a repeat would pick from
    // a list the user has not read, or type itself into the line.
    private Key? _heldPickKey;

    private void AttachCommandKeys(TextBox cmdInput)
    {
        cmdInput.KeyDown += OnCommandKeyPress;
        cmdInput.AddHandler(KeyUpEvent, OnCommandKeyRelease, handledEventsToo: true);
        cmdInput.LostFocus += (_, _) => _heldPickKey = null;
    }

    private void OnCommandKeyPress(object? sender, KeyEventArgs e)
    {
        if (e.Key == _heldPickKey)
        {
            e.Handled = true;
            return;
        }

        CommandInputController? input = (DataContext as MainViewModel)?.CommandInput;
        bool wasPicking = input?.IsPickingCallsign ?? false;
        OnCommandKeyDown(sender, e);
        if (!wasPicking && (input?.IsPickingCallsign ?? false))
        {
            _heldPickKey = e.Key;
        }
    }

    private void OnCommandKeyRelease(object? sender, KeyEventArgs e)
    {
        if (e.Key == _heldPickKey)
        {
            _heldPickKey = null;
        }
    }

    /// <summary>Handles a key that picks an aircraft; false for every other key, which then does what it always does.</summary>
    private bool TryHandlePickKey(TextBox? cmdInput, MainViewModel vm, KeyEventArgs e)
    {
        CommandInputController input = vm.CommandInput;
        if (!input.IsPickingCallsign)
        {
            return false;
        }

        if (e.Key is Key.Enter or Key.Tab)
        {
            PickWithKey(cmdInput, vm, input.HighlightedPick, e.Key);
            return true;
        }

        if ((DigitOf(e) is not { } digit) || IsPushToTalk(vm, e))
        {
            return false;
        }

        PickWithKey(cmdInput, vm, input.PickNumbered(digit), e.Key);
        return true;
    }

    // Tab fills the callsign in; Enter and a digit send too.
    private void PickWithKey(TextBox? cmdInput, MainViewModel vm, CallsignPickItem? picked, Key key)
    {
        if (picked is null)
        {
            return;
        }

        _heldPickKey = key;
        PickCallsign(cmdInput, vm, picked, sends: key != Key.Tab);
    }

    // Puts the aircraft's callsign in the line, and sends it when asked to. With no aircraft the list stays as it is.
    private static void PickCallsign(TextBox? cmdInput, MainViewModel vm, CallsignPickItem? picked, bool sends)
    {
        if (picked is null)
        {
            return;
        }

        // Its aircraft may have left since the list opened, and its callsign could then be a part of another's. The line stays as
        // typed, so sending it again asks again.
        if (!vm.TryKeepPick(picked.Text))
        {
            vm.CommandInput.DismissSuggestions();
            return;
        }

        vm.CommandText = picked.InsertText;
        MoveCaret(cmdInput, picked.CaretAfterInsert);

        // The new text and caret brought up the ordinary suggestions for the word just filled in.
        vm.CommandInput.DismissSuggestions();
        if (sends)
        {
            vm.CommandInput.SignatureHelp.Dismiss();
            vm.SendFromCommandBox();
        }
    }

    // A tap can also land on the list's scroll bar or its padding, which name no aircraft and must send nothing.
    private void OnPickTapped(MainViewModel vm, TappedEventArgs e)
    {
        ListBoxItem? row = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        TextBox? cmdInput = this.FindControl<TextBox>("CommandInput");
        PickCallsign(cmdInput, vm, row?.DataContext as CallsignPickItem, sends: true);
        cmdInput?.Focus();
    }

    private static int? DigitOf(KeyEventArgs e) =>
        (e.KeyModifiers, e.Key) switch
        {
            (KeyModifiers.None, >= Key.D0 and <= Key.D9) => e.Key - Key.D0,
            (KeyModifiers.None, >= Key.NumPad0 and <= Key.NumPad9) => e.Key - Key.NumPad0,
            _ => null,
        };

    // The main window starts push-to-talk from a key this box leaves unhandled, and a digit can be bound to it.
    private static bool IsPushToTalk(MainViewModel vm, KeyEventArgs e) =>
        vm.Preferences.SpeechEnabled
        && KeybindHelper.ParseKeybind(vm.Preferences.PttKey, out Key key, out KeyModifiers modifiers)
        && KeybindHelper.MatchesKeybind(e.Key, e.KeyModifiers, key, modifiers);
}
