using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Views;

public partial class CommandInputView : UserControl
{
    private static readonly ILogger Log = AppLog.CreateLogger<CommandInputView>();

    private Key _aircraftSelectKey = Key.Add;
    private KeyModifiers _aircraftSelectModifiers = KeyModifiers.None;
    private Popup? _commandPopup;
    private readonly FlyoutShowMode _sessionFlyoutShowMode = FlyoutShowMode.Standard;

    public CommandInputView()
    {
        InitializeComponent();

        // The mode the session button's flyout opens in, captured once at construction: a re-entrant OpenSessionFlyout
        // must restore this rather than whatever mode the flyout happens to be showing.
        if (SessionSettingsButton.Flyout is PopupFlyoutBase sessionFlyout)
        {
            _sessionFlyoutShowMode = sessionFlyout.ShowMode;

            // Every close path — the button again, Escape, a pointer move away — sends what the boxes still hold. The
            // flyout can dismiss on a pointer move, which may come before the box's own focus loss.
            sessionFlyout.Closed += OnSessionFlyoutClosedFlushPending;
        }

        WireSessionSettingBox(SessionDepartureAutoDeleteDistanceBox, SessionSettingKey.DepartureDistance);
        WireSessionSettingBox(SessionAutoAcceptDelayBox, SessionSettingKey.AutoAccept);
        WireSessionSettingBox(SessionCommandRunDelayMinBox, SessionSettingKey.RunDelay);
        WireSessionSettingBox(SessionCommandRunDelayMaxBox, SessionSettingKey.RunDelay);
        WireSessionSettingBox(SessionLiveTrafficCeilingBox, SessionSettingKey.LiveTrafficCeiling);
    }

    private MainViewModel? SessionSettingsViewModel => DataContext as MainViewModel;

    /// <summary>
    /// Enter and focus loss send a box's value at once; a spinner step (button, arrow key or wheel) sends it after the
    /// short step delay, so holding the arrow key sends one value.
    /// </summary>
    private void WireSessionSettingBox(NumericUpDown box, SessionSettingKey key)
    {
        // NumericUpDown marks Enter handled once the text parses, so listen on the tunnel and to handled events.
        box.AddHandler(KeyDownEvent, (_, e) => OnSessionSettingBoxKeyDown(key, e), RoutingStrategies.Tunnel, handledEventsToo: true);
        box.LostFocus += (_, _) => OnSessionSettingBoxLostFocus(box, key);
        box.Spinned += (_, _) => SessionSettingsViewModel?.StepSessionSetting(key);
    }

    private void OnSessionSettingBoxKeyDown(SessionSettingKey key, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SessionSettingsViewModel?.FlushSessionSetting(key);
        }
    }

    private void OnSessionSettingBoxLostFocus(NumericUpDown box, SessionSettingKey key)
    {
        // Focus moving inside the box — its text field to a spinner button — is not focus leaving it.
        if (!box.IsKeyboardFocusWithin)
        {
            SessionSettingsViewModel?.FlushSessionSetting(key);
        }
    }

    private void OnSessionFlyoutClosedFlushPending(object? sender, EventArgs e) => SessionSettingsViewModel?.FlushPendingSessionSettings();

    public void SetAircraftSelectKeybind(Key key, KeyModifiers modifiers)
    {
        _aircraftSelectKey = key;
        _aircraftSelectModifiers = modifiers;
    }

    /// <summary>
    /// Opens the session settings flyout from elsewhere (the live-traffic status menu) and brings its live-traffic settings
    /// into view. Does nothing while the session button is hidden (no scenario loaded).
    /// </summary>
    public void OpenSessionFlyout()
    {
        if (!SessionSettingsButton.IsEffectivelyVisible || (SessionSettingsButton.Flyout is not PopupFlyoutBase flyout))
        {
            Log.SessionFlyoutNotOpenedTheSession();
            return;
        }

        // Already open: leave it as it is and only scroll the live-traffic row into view. Showing it again would re-arm the
        // close handler and capture the temporary Standard mode as the one to restore.
        if (flyout.IsOpen)
        {
            Dispatcher.UIThread.Post(() => SessionLiveTrafficCheckBox.BringIntoView(), DispatcherPriority.Loaded);
            return;
        }

        // The button opens the flyout under the pointer and dismisses it when the pointer moves away. Opened from the status
        // bar the pointer starts away from it, so it shows in Standard mode for this opening and gets the mode it was loaded
        // with back when it closes.
        flyout.ShowMode = FlyoutShowMode.Standard;
        flyout.Closed += OnSessionFlyoutClosed;
        flyout.ShowAt(SessionSettingsButton);
        Dispatcher.UIThread.Post(() => SessionLiveTrafficCheckBox.BringIntoView(), DispatcherPriority.Loaded);
    }

    private void OnSessionFlyoutClosed(object? sender, EventArgs e)
    {
        if (SessionSettingsButton.Flyout is PopupFlyoutBase flyout)
        {
            flyout.Closed -= OnSessionFlyoutClosed;
            flyout.ShowMode = _sessionFlyoutShowMode;
        }
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);

        TextBox? cmdInput = this.FindControl<TextBox>("CommandInput");
        if (cmdInput is not null)
        {
            AttachCommandKeys(cmdInput);
        }

        ListBox? suggestionList = this.FindControl<ListBox>("SuggestionList");
        suggestionList?.Tapped += OnSuggestionTapped;

        Button? sigHelpPrev = this.FindControl<Button>("SigHelpPrev");
        sigHelpPrev?.Click += OnSigHelpPrevClick;

        Button? sigHelpNext = this.FindControl<Button>("SigHelpNext");
        sigHelpNext?.Click += OnSigHelpNextClick;

        MenuItem? saveFavItem = this.FindControl<MenuItem>("SaveAsFavoriteMenuItem");
        saveFavItem?.Click += OnSaveAsFavoriteClick;

        Button? liveFiltersButton = this.FindControl<Button>("LiveTrafficFiltersButton");
        liveFiltersButton?.Click += OnLiveTrafficFiltersClick;

        Button? assumeLiveButton = this.FindControl<Button>("AssumeLiveTrafficButton");
        assumeLiveButton?.Click += OnAssumeLiveTrafficClick;

        // Drive popup IsOpen from code-behind so it respects this view's visibility.
        // Two CommandInputView instances share the same VM — the hidden embedded one
        // must not open its popup (would appear at 0,0).
        _commandPopup = this.FindControl<Popup>("CommandPopup");
        if (DataContext is MainViewModel vm)
        {
            vm.CommandInput.PropertyChanged += OnCommandInputPropertyChanged;
        }

        // Dismiss popups when the parent window loses focus (prevents topmost overlay over other apps)
        if (TopLevel.GetTopLevel(this) is Window window)
        {
            window.Deactivated += OnWindowDeactivated;
        }
    }

    private void OnCommandInputPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == "IsPopupVisible" && _commandPopup is not null && DataContext is MainViewModel vm)
        {
            _commandPopup.IsOpen = vm.CommandInput.IsPopupVisible && IsVisible;
        }
    }

    public void FocusCommandInput()
    {
        TextBox? cmdInput = this.FindControl<TextBox>("CommandInput");
        cmdInput?.Focus();
    }

    /// <summary>
    /// Focuses the command box and selects <paramref name="length"/> characters from <paramref name="start"/>.
    /// The hidden view does nothing.
    /// </summary>
    public void SelectCommandInput(int start, int length)
    {
        if (!IsVisible)
        {
            return;
        }

        TextBox? cmdInput = this.FindControl<TextBox>("CommandInput");
        if (cmdInput is null)
        {
            return;
        }

        cmdInput.Focus();
        SelectRange(cmdInput, start, length);
    }

    private static void SelectRange(TextBox cmdInput, int start, int length)
    {
        int textLength = cmdInput.Text?.Length ?? 0;
        int selectionStart = Math.Clamp(start, 0, textLength);
        int selectionEnd = Math.Clamp(start + length, selectionStart, textLength);
        cmdInput.SelectionStart = selectionStart;
        cmdInput.SelectionEnd = selectionEnd;
    }

    private static int CaretOf(TextBox? cmdInput, MainViewModel vm) => cmdInput?.CaretIndex ?? vm.CommandCaretIndex;

    private void OnCommandKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        var cmdInput = sender as TextBox;
        CommandInputController input = vm.CommandInput;

        if (e.Key == _aircraftSelectKey && e.KeyModifiers == _aircraftSelectModifiers)
        {
            input.DismissSuggestions();
            vm.SelectAircraftFromInput();
            e.Handled = true;
            return;
        }

        if (TryCycleOverload(input, e) || TryHandlePickKey(cmdInput, vm, e))
        {
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.Escape:
                if (input.IsSuggestionsVisible || input.SignatureHelp.IsVisible)
                {
                    input.DismissSuggestions();
                    input.SignatureHelp.Dismiss();
                }
                else
                {
                    vm.SelectedAircraft = null;
                    vm.CommandText = "";
                }
                e.Handled = true;
                return;

            case Key.Up:
                if (input.IsSuggestionsVisible)
                {
                    input.MoveSelection(-1);
                }
                else
                {
                    string? older = input.NavigateHistory(-1, vm.CommandText, vm.GetRecallHistory());
                    if (older is not null)
                    {
                        vm.CommandText = older;
                        MoveCaret(cmdInput, older.Length);
                    }
                }
                e.Handled = true;
                return;

            case Key.Down:
                if (input.IsSuggestionsVisible)
                {
                    input.MoveSelection(1);
                }
                else
                {
                    string? newer = input.NavigateHistory(1, vm.CommandText, vm.GetRecallHistory());
                    if (newer is not null)
                    {
                        vm.CommandText = newer;
                        MoveCaret(cmdInput, newer.Length);
                    }
                }
                e.Handled = true;
                return;

            case Key.Tab:
                OnTabKey(cmdInput, input, vm, e);
                return;

            case Key.Enter:
                OnEnterKey(cmdInput, input, vm, e);
                return;
        }
    }

    // Alt+Up/Down: cycle signature help overloads
    private static bool TryCycleOverload(CommandInputController input, KeyEventArgs e)
    {
        bool isCycleKey = e.Key is Key.Up or Key.Down && e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (!isCycleKey || !input.SignatureHelp.IsVisible || (input.SignatureHelp.OverloadCount <= 1))
        {
            return false;
        }

        if (e.Key == Key.Up)
        {
            input.SignatureHelp.PreviousOverload();
        }
        else
        {
            input.SignatureHelp.NextOverload();
        }

        return true;
    }

    private void OnTabKey(TextBox? cmdInput, CommandInputController input, MainViewModel vm, KeyEventArgs e)
    {
        if (vm.HasUnfilledFavoriteField)
        {
            if (vm.TryLeaveFavoriteField(CaretOf(cmdInput, vm), out int start, out int length))
            {
                SelectCommandInput(start, length);
            }
            else
            {
                MoveCaret(cmdInput, vm.CommandCaretIndex);
                input.DismissSuggestions();
            }

            e.Handled = true;
            return;
        }

        if (input.IsSuggestionsVisible)
        {
            if (input.SelectedSuggestionIndex < 0 && input.Suggestions.Count > 0)
            {
                input.SelectedSuggestionIndex = 0;
            }

            (string Text, int Caret)? accepted = input.AcceptSuggestion();
            if (accepted is not null)
            {
                vm.CommandText = accepted.Value.Text;
                MoveCaret(cmdInput, accepted.Value.Caret);
            }
        }

        e.Handled = true;
    }

    private void OnEnterKey(TextBox? cmdInput, CommandInputController input, MainViewModel vm, KeyEventArgs e)
    {
        if (vm.HasUnfilledFavoriteField)
        {
            if (vm.TryLeaveFavoriteField(CaretOf(cmdInput, vm), out int start, out int length))
            {
                SelectCommandInput(start, length);
            }
            else
            {
                SendFromCommandBox(input, vm);
            }

            e.Handled = true;
            return;
        }

        if (input.IsSuggestionsVisible && input.SelectedSuggestionIndex >= 0 && vm.Preferences.AutoExpandSuggestionOnEnter)
        {
            (string Text, int Caret)? expanded = input.AcceptSuggestion();
            if (expanded is not null)
            {
                vm.CommandText = expanded.Value.Text;
                MoveCaret(cmdInput, expanded.Value.Caret);
            }
        }

        SendFromCommandBox(input, vm);
        e.Handled = true;
    }

    private static void SendFromCommandBox(CommandInputController input, MainViewModel vm)
    {
        input.DismissSuggestions();
        input.SignatureHelp.Dismiss();
        vm.SendFromCommandBox();
    }

    private void OnSuggestionTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (vm.CommandInput.IsPickingCallsign)
        {
            OnPickTapped(vm, e);
            return;
        }

        (string Text, int Caret)? accepted = vm.CommandInput.AcceptSuggestion();
        if (accepted is not null)
        {
            vm.CommandText = accepted.Value.Text;
            TextBox? cmdInput = this.FindControl<TextBox>("CommandInput");
            MoveCaret(cmdInput, accepted.Value.Caret);
            cmdInput?.Focus();
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        // A key let go while another window has the input is never reported here.
        _heldPickKey = null;
        if (DataContext is MainViewModel vm)
        {
            vm.CommandInput.DismissSuggestions();
            vm.CommandInput.SignatureHelp.Dismiss();
        }
    }

    private void OnSigHelpPrevClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.CommandInput.SignatureHelp.PreviousOverload();
        }
    }

    private void OnSigHelpNextClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.CommandInput.SignatureHelp.NextOverload();
        }
    }

    private async void OnLiveTrafficFiltersClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || TopLevel.GetTopLevel(this) is not Window window)
        {
            return;
        }

        var dialog = new LiveTrafficFilterWindow(vm.Preferences, vm.SessionLiveTrafficFilter);
        string? result = await DialogPresenter.ShowModalAsync<string?>(dialog, window);
        if (result is not null)
        {
            vm.SessionLiveTrafficFilter = result;
        }
    }

    private async void OnAssumeLiveTrafficClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || TopLevel.GetTopLevel(this) is not Window window)
        {
            return;
        }

        var dialog = new AssumeLiveTrafficWindow(vm.Preferences, vm.ActiveScenarioPrimaryAirportId ?? "");
        AssumeLiveTrafficRequestDto? request = await DialogPresenter.ShowModalAsync<AssumeLiveTrafficRequestDto?>(dialog, window);
        if (request is not null)
        {
            await vm.AssumeLiveTrafficAsync(request);
        }
    }

    private void OnSaveAsFavoriteClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || string.IsNullOrWhiteSpace(vm.CommandText))
        {
            return;
        }

        if (TopLevel.GetTopLevel(this) is Window window)
        {
            FavoritesBarView? favBar = window.FindControl<FavoritesBarView>("FavoritesBar");
            favBar?.OpenAddFlyoutForCommand(vm.CommandText);
        }
    }

    private static void MoveCaret(TextBox? textBox, int position) => textBox?.CaretIndex = position;
}

internal static partial class CommandInputViewLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Session flyout not opened: the session settings button is hidden")]
    internal static partial void SessionFlyoutNotOpenedTheSession(this ILogger logger);
}
