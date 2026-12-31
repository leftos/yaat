using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Tests.Views;

// Widget-level coverage for CommandInputView.axaml.cs — specifically the KeyDown
// handler wired in OnLoaded (lines 85-199) that unit-level CommandInputController
// tests can't reach because the handler lives in code-behind.
public class CommandInputViewTests
{
    [AvaloniaFact]
    public void Escape_WithNoPopup_ClearsCommandTextAndSelection()
    {
        (Window? window, CommandInputView? view, MainViewModel? vm) = SetupInputView();
        vm.CommandText = "abc";

        TextBox textBox = FindCommandInput(view);
        textBox.Focus();
        Helpers.HeadlessWindowExtensions.PumpDispatcher();

        window.DispatchKey(Key.Escape);

        Assert.Equal("", vm.CommandText);
        Assert.Null(vm.SelectedAircraft);
    }

    [AvaloniaFact]
    public void Up_WithNoPopup_WalksHistoryBackwards()
    {
        (Window? window, CommandInputView? view, MainViewModel? vm) = SetupInputView();
        // Populate history (CommandHistory is ObservableCollection<CommandHistoryEntry>, newest at
        // index 0). No aircraft is selected, so untargeted (empty-callsign) entries recall for all.
        vm.CommandHistory.Insert(0, new CommandHistoryEntry("", "OLDER"));
        vm.CommandHistory.Insert(0, new CommandHistoryEntry("", "NEWER"));

        TextBox textBox = FindCommandInput(view);
        textBox.Focus();
        Helpers.HeadlessWindowExtensions.PumpDispatcher();

        window.DispatchKey(Key.Up);
        Assert.Equal("NEWER", vm.CommandText);

        window.DispatchKey(Key.Up);
        Assert.Equal("OLDER", vm.CommandText);
    }

    [AvaloniaFact]
    public void AircraftSelectKey_ResolvesCallsignAndClearsInput()
    {
        (Window? window, CommandInputView? view, MainViewModel? vm) = SetupInputView();
        vm.Aircraft.Add(new AircraftModel { Callsign = "UAL123" });
        // Default aircraft-select keybind is Key.Add (NumPad +) with no modifiers.
        vm.CommandText = "UAL";

        TextBox textBox = FindCommandInput(view);
        textBox.Focus();
        Helpers.HeadlessWindowExtensions.PumpDispatcher();

        window.DispatchKey(Key.Add);

        Assert.NotNull(vm.SelectedAircraft);
        Assert.Equal("UAL123", vm.SelectedAircraft!.Callsign);
        Assert.Equal("", vm.CommandText);
    }

    [AvaloniaFact]
    public void Escape_WithSignatureHelpVisible_OnlyDismissesSignatureHelp()
    {
        (Window? window, CommandInputView? view, MainViewModel? vm) = SetupInputView();
        vm.CommandText = "typed";
        // SignatureHelpState exposes IsVisible as an ObservableProperty, so we can
        // flip it directly without building a full CommandSignatureSet just to test
        // that the Escape branch in CommandInputView preserves CommandText while
        // SignatureHelp is open.
        vm.CommandInput.SignatureHelp.IsVisible = true;

        TextBox textBox = FindCommandInput(view);
        textBox.Focus();
        Helpers.HeadlessWindowExtensions.PumpDispatcher();

        window.DispatchKey(Key.Escape);

        Assert.False(vm.CommandInput.SignatureHelp.IsVisible);
        Assert.Equal("typed", vm.CommandText);
    }

    [AvaloniaFact]
    public void SessionFlyoutClosed_FlushesPendingValue()
    {
        // The fake clock keeps the debounce from firing on its own while the flyout is opening and closing.
        var vm = new MainViewModel(new FakeFilePickerService(), new ManualTimeProvider()) { ActiveScenarioName = "Test" };
        var view = new CommandInputView { DataContext = vm };
        var window = new Window
        {
            Width = 600,
            Height = 400,
            Content = view,
        };
        window.ShowAndRunLayout();
        var commits = new List<SessionSettingKey>();
        vm.SessionCommitter.Committed += commits.Add;

        vm.SessionCommandRunDelayMinSeconds = 15;
        Assert.True(vm.SessionCommitter.IsPending(SessionSettingKey.RunDelay));
        Assert.Empty(commits);

        Button button = view.FindControl<Button>("SessionSettingsButton")!;
        Flyout flyout = Assert.IsType<Flyout>(button.Flyout);
        flyout.ShowAt(button);
        HeadlessWindowExtensions.PumpDispatcher();
        flyout.Hide();
        HeadlessWindowExtensions.PumpDispatcher();

        Assert.Equal<SessionSettingKey>([SessionSettingKey.RunDelay], commits);
        Assert.False(vm.SessionCommitter.IsPending(SessionSettingKey.RunDelay));
    }

    [AvaloniaFact]
    public void EnterInSessionBox_FlushesItsKey()
    {
        var clock = new ManualTimeProvider();
        (Window window, CommandInputView view, MainViewModel vm, Flyout flyout) = OpenSessionFlyout(clock);
        var commits = new List<SessionSettingKey>();
        vm.SessionCommitter.Committed += commits.Add;
        vm.SessionCommandRunDelayMinSeconds = 15;

        FocusSessionBox(view, "SessionCommandRunDelayMinBox");
        window.DispatchKey(Key.Enter);

        // The flyout must still be open: an Enter that closed the flyout, and so flushed on close, would not prove the box's own handler.
        Assert.True(flyout.IsOpen);
        Assert.Equal<SessionSettingKey>([SessionSettingKey.RunDelay], commits);
    }

    [AvaloniaFact]
    public void LeavingSessionBox_FlushesItsKey()
    {
        var clock = new ManualTimeProvider();
        (_, CommandInputView view, MainViewModel vm, Flyout flyout) = OpenSessionFlyout(clock);
        var commits = new List<SessionSettingKey>();
        vm.SessionCommitter.Committed += commits.Add;
        vm.SessionCommandRunDelayMinSeconds = 15;

        FocusSessionBox(view, "SessionCommandRunDelayMinBox");
        TextBox commandInput = FindCommandInput(view);
        commandInput.Focus();
        HeadlessWindowExtensions.PumpDispatcher();

        // The flyout must still be open: a close-time flush would not prove the box's own focus-loss handler.
        Assert.True(flyout.IsOpen);
        Assert.Equal<SessionSettingKey>([SessionSettingKey.RunDelay], commits);
    }

    [AvaloniaFact]
    public void SpinnerStepInSessionBox_CommitsAfterTheStepDelay()
    {
        var clock = new ManualTimeProvider();
        (Window window, CommandInputView view, MainViewModel vm, _) = OpenSessionFlyout(clock);
        var commits = new List<SessionSettingKey>();
        vm.SessionCommitter.Committed += commits.Add;
        vm.SessionCommandRunDelayMaxSeconds = 3;

        FocusSessionBox(view, "SessionCommandRunDelayMaxBox");
        window.DispatchKey(Key.Up);

        Assert.Equal(4, vm.SessionCommandRunDelayMaxSeconds);
        Assert.Empty(commits);

        clock.Advance(TimeSpan.FromMilliseconds(199));
        HeadlessWindowExtensions.PumpDispatcher();
        Assert.Empty(commits);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        HeadlessWindowExtensions.PumpDispatcher();
        Assert.Equal<SessionSettingKey>([SessionSettingKey.RunDelay], commits);
    }

    private static (Window Window, CommandInputView View, MainViewModel Vm, Flyout Flyout) OpenSessionFlyout(ManualTimeProvider clock)
    {
        var vm = new MainViewModel(new FakeFilePickerService(), clock) { ActiveScenarioName = "Test" };
        var view = new CommandInputView { DataContext = vm };
        var window = new Window
        {
            Width = 600,
            Height = 400,
            Content = view,
        };
        window.ShowAndRunLayout();

        Button button = view.FindControl<Button>("SessionSettingsButton")!;
        Flyout flyout = Assert.IsType<Flyout>(button.Flyout);
        flyout.ShowAt(button);
        HeadlessWindowExtensions.PumpDispatcher();
        window.UpdateLayout();
        return (window, view, vm, flyout);
    }

    private static void FocusSessionBox(CommandInputView view, string name)
    {
        NumericUpDown box = Assert.IsType<NumericUpDown>(view.FindControl<NumericUpDown>(name));
        box.Focus();
        HeadlessWindowExtensions.PumpDispatcher();
        if (box.IsKeyboardFocusWithin)
        {
            return;
        }

        // The box itself is not focusable: its inner text field is where the keystrokes land.
        TextBox textBox = Assert.IsType<TextBox>(box.GetVisualDescendants().OfType<TextBox>().FirstOrDefault());
        textBox.Focus();
        HeadlessWindowExtensions.PumpDispatcher();
    }

    [AvaloniaFact]
    public async Task FavoriteFields_TabThenEnter_MovesFields_AndSendsOnceNoneIsLeft()
    {
        (Window window, CommandInputView view, MainViewModel vm) = await SetupInputViewAsync(connected: true);
        var favorite = new FavoriteCommand { Label = "Fields", CommandText = "CM &alt; DCT &fix" };
        try
        {
            TextBox box = FindCommandInput(view);
            vm.StatusText = "Disconnected";

            await vm.ExecuteFavoriteAsync(favorite);
            HeadlessWindowExtensions.PumpDispatcher();
            Assert.Equal("CM &alt; DCT &fix", box.Text);
            Assert.Equal("&alt", box.SelectedText);

            Avalonia.Headless.HeadlessWindowExtensions.KeyTextInput(window, "050");
            HeadlessWindowExtensions.PumpDispatcher();
            window.DispatchKey(Key.Tab);
            Assert.Equal("CM 050; DCT &fix", box.Text);
            Assert.Equal("&fix", box.SelectedText);

            vm.StatusText = "Disconnected";
            window.DispatchKey(Key.Enter);
            Assert.Equal("Disconnected", vm.StatusText);
            Assert.Equal("&fix", box.SelectedText);

            Avalonia.Headless.HeadlessWindowExtensions.KeyTextInput(window, "EHF");
            HeadlessWindowExtensions.PumpDispatcher();
            Assert.Equal("CM 050; DCT EHF", box.Text);

            window.DispatchKey(Key.Enter);
            HeadlessWindowExtensions.PumpDispatcher();
            Assert.Contains("No aircraft matched", vm.StatusText);
            Assert.Equal("CM 050; DCT EHF", vm.CommandText.Trim());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Tab_WithUnfilledField_MovesToTheField_InsteadOfAcceptingAnOpenSuggestion()
    {
        (Window window, CommandInputView view, MainViewModel vm) = await SetupInputViewAsync(connected: true);
        var favorite = new FavoriteCommand { Label = "DCT Field", CommandText = "DCT SU &fix" };
        try
        {
            TextBox box = FindCommandInput(view);
            await vm.ExecuteFavoriteAsync(favorite);
            HeadlessWindowExtensions.PumpDispatcher();

            vm.CommandCaretIndex = 6;
            HeadlessWindowExtensions.PumpDispatcher();
            Assert.True(vm.CommandInput.IsSuggestionsVisible, "precondition: a suggestion list is open");
            Assert.NotEmpty(vm.CommandInput.Suggestions);

            window.DispatchKey(Key.Tab);

            Assert.Equal("DCT SU &fix", box.Text);
            Assert.Equal("DCT SU &fix", vm.CommandText);
            Assert.Equal("&fix", box.SelectedText);

            Avalonia.Headless.HeadlessWindowExtensions.KeyTextInput(window, "EHF");
            HeadlessWindowExtensions.PumpDispatcher();
            Assert.Equal("DCT SU EHF", box.Text);

            vm.CommandCaretIndex = vm.CommandText.Length;
            HeadlessWindowExtensions.PumpDispatcher();
            Assert.True(vm.CommandInput.IsSuggestionsVisible, "precondition: a suggestion list is open with no field left");
            int selected = Math.Max(vm.CommandInput.SelectedSuggestionIndex, 0);
            string accepted = vm.CommandInput.Suggestions[selected].InsertText;

            window.DispatchKey(Key.Tab);

            Assert.Equal(accepted, vm.CommandText);
            Assert.False(vm.CommandInput.IsSuggestionsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TypedAmpersandText_Enter_ReachesTheSendPath()
    {
        (Window window, CommandInputView view, MainViewModel vm) = await SetupInputViewAsync(connected: true);
        try
        {
            TextBox box = FindCommandInput(view);
            box.Focus();
            HeadlessWindowExtensions.PumpDispatcher();
            vm.StatusText = "Disconnected";

            Avalonia.Headless.HeadlessWindowExtensions.KeyTextInput(window, "SAY R&R");
            HeadlessWindowExtensions.PumpDispatcher();
            Assert.Equal("SAY R&R", vm.CommandText);

            window.DispatchKey(Key.Enter);
            HeadlessWindowExtensions.PumpDispatcher();

            Assert.NotEqual("Disconnected", vm.StatusText);
            Assert.Equal("SAY R&R", vm.CommandText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RepeatedField_Enter_WithOpenSuggestion_SendsAsTyped_AndNeverAcceptsTheSuggestion()
    {
        (Window window, CommandInputView view, MainViewModel vm) = await SetupInputViewAsync(connected: true);
        var favorite = new FavoriteCommand { Label = "Repeated", CommandText = "DCT &fix; CFIX &fix 080" };
        try
        {
            TextBox box = FindCommandInput(view);
            vm.StatusText = "Disconnected";
            await vm.ExecuteFavoriteAsync(favorite);
            HeadlessWindowExtensions.PumpDispatcher();

            Avalonia.Headless.HeadlessWindowExtensions.KeyTextInput(window, "SUN");
            HeadlessWindowExtensions.PumpDispatcher();
            Assert.Equal("DCT SUN; CFIX &fix 080", box.Text);
            Assert.True(vm.CommandInput.IsSuggestionsVisible, "precondition: a fix suggestion is open");
            Assert.NotEmpty(vm.CommandInput.Suggestions);

            window.DispatchKey(Key.Enter);
            HeadlessWindowExtensions.PumpDispatcher();

            Assert.Contains("No aircraft matched", vm.StatusText);
            Assert.Equal("DCT SUN; CFIX SUN 080", vm.CommandText);
            Assert.Equal("DCT SUN; CFIX SUN 080", box.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RepeatedField_Tab_WithOpenSuggestion_ReplacesTheOtherField_AndNeverAcceptsTheSuggestion()
    {
        (Window window, CommandInputView view, MainViewModel vm) = await SetupInputViewAsync(connected: true);
        var favorite = new FavoriteCommand { Label = "Repeated", CommandText = "DCT &fix; CFIX &fix 080" };
        try
        {
            TextBox box = FindCommandInput(view);
            await vm.ExecuteFavoriteAsync(favorite);
            HeadlessWindowExtensions.PumpDispatcher();

            Avalonia.Headless.HeadlessWindowExtensions.KeyTextInput(window, "SUN");
            HeadlessWindowExtensions.PumpDispatcher();
            Assert.True(vm.CommandInput.IsSuggestionsVisible, "precondition: a fix suggestion is open");
            Assert.NotEmpty(vm.CommandInput.Suggestions);

            window.DispatchKey(Key.Tab);

            Assert.Equal("DCT SUN; CFIX SUN 080", vm.CommandText);
            Assert.Equal("DCT SUN; CFIX SUN 080", box.Text);
            Assert.Equal(7, box.CaretIndex);
            Assert.Equal("", box.SelectedText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RepeatedField_TabThenEnter_DismissesTheRecomputedSuggestion_AndSendsAsTyped()
    {
        (Window window, CommandInputView view, MainViewModel vm) = await SetupInputViewAsync(connected: true);
        var favorite = new FavoriteCommand { Label = "Repeated", CommandText = "DCT &fix; CFIX &fix 080" };
        try
        {
            TextBox box = FindCommandInput(view);
            vm.Preferences.SetAutoExpandSuggestionOnEnter(true);
            vm.StatusText = "Disconnected";
            await vm.ExecuteFavoriteAsync(favorite);
            HeadlessWindowExtensions.PumpDispatcher();

            Avalonia.Headless.HeadlessWindowExtensions.KeyTextInput(window, "SUN");
            HeadlessWindowExtensions.PumpDispatcher();
            Assert.True(vm.CommandInput.IsSuggestionsVisible, "precondition: a fix suggestion is open");
            Assert.NotEmpty(vm.CommandInput.Suggestions);

            window.DispatchKey(Key.Tab);
            Assert.Equal("DCT SUN; CFIX SUN 080", box.Text);
            Assert.True(vm.Preferences.AutoExpandSuggestionOnEnter);

            window.DispatchKey(Key.Enter);
            HeadlessWindowExtensions.PumpDispatcher();

            Assert.Contains("No aircraft matched", vm.StatusText);
            Assert.Equal("DCT SUN; CFIX SUN 080", vm.CommandText);
            Assert.Equal("DCT SUN; CFIX SUN 080", box.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CallsignTypedInFront_Enter_SendsToTheAircraftTheWholeWordNames()
    {
        (Window window, CommandInputView view, MainViewModel vm) = await SetupInputViewAsync(connected: true);
        try
        {
            TextBox box = TypeAirlineInFrontOfTheFlightNumber(window, view, vm);

            window.DispatchKey(Key.Enter);
            HeadlessWindowExtensions.PumpDispatcher();

            Assert.Equal("ASA1225", vm.SelectedAircraft?.Callsign);
            Assert.Equal("ASA1225 cross 19r", box.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CallsignTypedInFront_Tab_ReplacesTheWordAndSendsNothing()
    {
        (Window window, CommandInputView view, MainViewModel vm) = await SetupInputViewAsync(connected: true);
        try
        {
            TextBox box = TypeAirlineInFrontOfTheFlightNumber(window, view, vm);
            vm.StatusText = "Disconnected";

            window.DispatchKey(Key.Tab);
            HeadlessWindowExtensions.PumpDispatcher();

            Assert.Equal("ASA1225 cross 19r", box.Text);
            Assert.Equal("Disconnected", vm.StatusText);
            Assert.Null(vm.SelectedAircraft);
        }
        finally
        {
            window.Close();
        }
    }

    private static TextBox TypeAirlineInFrontOfTheFlightNumber(Window window, CommandInputView view, MainViewModel vm)
    {
        foreach (string callsign in new[] { "ASA999", "ASA1225", "UAL1225" })
        {
            vm.Aircraft.Add(new AircraftModel { Callsign = callsign });
        }

        TextBox box = FindCommandInput(view);
        box.Focus();
        HeadlessWindowExtensions.PumpDispatcher();
        Avalonia.Headless.HeadlessWindowExtensions.KeyTextInput(window, "1225 cross 19r");
        box.CaretIndex = 0;
        HeadlessWindowExtensions.PumpDispatcher();
        Avalonia.Headless.HeadlessWindowExtensions.KeyTextInput(window, "asa");
        HeadlessWindowExtensions.PumpDispatcher();
        Assert.Equal("asa1225 cross 19r", box.Text);
        Assert.True(vm.CommandInput.IsSuggestionsVisible, "precondition: a callsign list is open");
        return box;
    }

    [AvaloniaFact]
    public async Task Tab_StartsSearchAtTheCaret_FindsTheNextFieldAfterIt()
    {
        (Window window, CommandInputView view, MainViewModel vm) = await SetupInputViewAsync(connected: false);
        var favorite = new FavoriteCommand { Label = "Three", CommandText = "A &a; B &b; C &c" };
        try
        {
            TextBox box = FindCommandInput(view);
            await vm.ExecuteFavoriteAsync(favorite);
            HeadlessWindowExtensions.PumpDispatcher();
            Assert.Equal("&a", box.SelectedText);

            window.DispatchKey(Key.End);
            for (int i = 0; i < 6; i++)
            {
                window.DispatchKey(Key.Left);
            }

            Assert.Equal(10, vm.CommandCaretIndex);
            window.DispatchKey(Key.Tab);

            Assert.Equal("&c", box.SelectedText);
            Assert.Equal("A &a; B &b; C &c", vm.CommandText);
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task<(Window window, CommandInputView view, MainViewModel vm)> SetupInputViewAsync(bool connected)
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        await vm.NavDataInitialization.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        if (connected)
        {
            vm.IsConnected = true;
            vm.ActiveRoomId = "room-1";
        }

        var view = new CommandInputView { DataContext = vm };
        vm.RequestCommandInputSelection += view.SelectCommandInput;
        var window = new Window
        {
            Width = 600,
            Height = 200,
            Content = view,
        };
        window.ShowAndRunLayout();
        return (window, view, vm);
    }

    private static (Window window, CommandInputView view, MainViewModel vm) SetupInputView()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        var view = new CommandInputView { DataContext = vm };
        var window = new Window
        {
            Width = 600,
            Height = 200,
            Content = view,
        };
        window.ShowAndRunLayout();
        return (window, view, vm);
    }

    private static TextBox FindCommandInput(CommandInputView view)
    {
        TextBox? textBox = view.FindControl<TextBox>("CommandInput");
        Assert.NotNull(textBox);
        return textBox!;
    }
}
