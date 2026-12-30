using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using HeadlessWindowExtensions = Yaat.Client.UI.Tests.Helpers.HeadlessWindowExtensions;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// Enter on a command whose callsign matches several aircraft: the matches open in the suggestion list, and a digit, the arrows
/// and Enter, Tab or a click puts one of them in the line.
/// </summary>
public class CommandInputCallsignPickTests
{
    private const string Line = "1225 fh 270";

    [AvaloniaFact]
    public async Task Enter_OpensTheMatches_AndSendsNothing()
    {
        Host host = await ShowAsync(["ASA1225", "UAL88", "SWA1225"]);

        TypeAndEnter(host, Line);

        AssertPicking(host, Line, ["ASA1225", "SWA1225"]);
        Assert.Equal(0, host.Vm.CommandInput.SelectedSuggestionIndex);
        Assert.True(host.View.FindControl<Popup>("CommandPopup")!.IsOpen);
        Assert.StartsWith("\"1225\" matches multiple aircraft: ", host.Vm.StatusText, StringComparison.Ordinal);
        Assert.Empty(host.Vm.CommandHistory);
    }

    [AvaloniaTheory]
    [InlineData(PhysicalKey.Digit2)]
    [InlineData(PhysicalKey.NumPad2)]
    public async Task Digit_SendsToThatAircraftOnce_AndClearsTheLine(PhysicalKey digit)
    {
        Host host = await ShowAsync(["ASA1225", "SWA1225"]);
        TypeAndEnter(host, Line);

        PressDigit(host, digit, "2");

        AssertSentAndCleared(host, "SWA1225 FH 270");
        CommandHistoryEntry entry = Assert.Single(host.Vm.CommandHistory);
        Assert.Equal(("SWA1225", "FH 270"), (entry.Callsign, entry.Command));
    }

    [AvaloniaTheory]
    [InlineData(5, PhysicalKey.Digit4, "4", "DAL1225")]
    [InlineData(10, PhysicalKey.Digit9, "9", "IAL1225")]
    public async Task Digit_PicksAmongManyMatches(int count, PhysicalKey digit, string text, string picked)
    {
        string[] callsigns = [.. Enumerable.Range(0, count).Select(i => $"{(char)('A' + i)}AL1225")];
        Host host = await ShowAsync(callsigns);
        TypeAndEnter(host, Line);
        AssertPicking(host, Line, callsigns);

        PressDigit(host, digit, text);

        AssertSentAndCleared(host, $"{picked} FH 270");
    }

    [AvaloniaFact]
    public async Task DigitWithNoRow_DoesNothing()
    {
        Host host = await ShowAsync(["ASA1225", "SWA1225"]);
        TypeAndEnter(host, Line);

        PressDigit(host, PhysicalKey.Digit7, "7");

        AssertPicking(host, Line, ["ASA1225", "SWA1225"]);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DownAndEnter_SendsToTheHighlightedAircraft(bool enterAcceptsASuggestion)
    {
        Host host = await ShowAsync(["ASA1225", "SWA1225"]);
        host.Vm.Preferences.SetAutoExpandSuggestionOnEnter(enterAcceptsASuggestion);
        TypeAndEnter(host, Line);

        host.Window.DispatchKey(Key.Down);
        host.Window.DispatchKey(Key.Enter);

        AssertSentAndCleared(host, "SWA1225 FH 270");
    }

    [AvaloniaFact]
    public async Task EnterAgain_WithThePreferenceOff_SendsToTheFirstAircraft()
    {
        Host host = await ShowAsync(["ASA1225", "SWA1225"]);
        host.Vm.Preferences.SetAutoExpandSuggestionOnEnter(false);
        TypeAndEnter(host, Line);

        host.Window.DispatchKey(Key.Enter);

        AssertSentAndCleared(host, "ASA1225 FH 270");
    }

    [AvaloniaFact]
    public async Task Tab_FillsTheCallsignIn_AndSendsNothing()
    {
        Host host = await ShowAsync(["ASA1225", "SWA1225"]);
        TypeAndEnter(host, Line);

        host.Window.DispatchKey(Key.Down);
        host.Window.DispatchKey(Key.Tab);

        Assert.Equal("SWA1225 fh 270", host.Box.Text);
        Assert.False(host.Vm.CommandInput.IsSuggestionsVisible);
        Assert.Empty(host.Sent);
    }

    [AvaloniaFact]
    public async Task Escape_ClosesTheList_AndKeepsTheText()
    {
        Host host = await ShowAsync(["ASA1225", "SWA1225"]);
        TypeAndEnter(host, Line);
        AssertPicking(host, Line, ["ASA1225", "SWA1225"]);

        host.Window.DispatchKey(Key.Escape);

        Assert.False(host.Vm.CommandInput.IsSuggestionsVisible);
        Assert.Equal(Line, host.Box.Text);
        Assert.Empty(host.Sent);
    }

    [AvaloniaFact]
    public async Task OtherText_ClosesTheList_AndIsTyped()
    {
        Host host = await ShowAsync(["ASA1225", "SWA1225"]);
        TypeAndEnter(host, Line);
        AssertPicking(host, Line, ["ASA1225", "SWA1225"]);

        host.Window.KeyTextInput("x");
        HeadlessWindowExtensions.PumpDispatcher();

        Assert.False(host.Vm.CommandInput.IsSuggestionsVisible);
        Assert.Equal(Line + "x", host.Box.Text);
        Assert.Empty(host.Sent);
    }

    [AvaloniaFact]
    public async Task Digit_WithTheOrdinarySuggestionsOpen_IsTyped()
    {
        Host host = await ShowAsync(["ASA1225", "ASA1300"]);
        Type(host, "ASA");
        Assert.True(host.Vm.CommandInput.IsSuggestionsVisible, "precondition: the ordinary callsign list is open");

        PressDigit(host, PhysicalKey.Digit1, "1");

        Assert.Equal("ASA1", host.Box.Text);
        Assert.Empty(host.Sent);
    }

    [AvaloniaFact]
    public async Task Click_SendsToTheClickedAircraft()
    {
        Host host = await ShowAsync(["ASA1225", "SWA1225"]);
        TypeAndEnter(host, Line);
        AssertPicking(host, Line, ["ASA1225", "SWA1225"]);

        ClickOn(host.View.FindControl<ListBox>("SuggestionList")!.ContainerFromIndex(1)!);

        AssertSentAndCleared(host, "SWA1225 FH 270");
        Assert.True(host.Box.IsFocused);
    }

    [AvaloniaFact]
    public async Task ArgumentToken_IsReplaced_AndTheRestOfTheLineIsKept()
    {
        Host host = await ShowAsync(["SWA5", "ASA1225", "SWA1225"]);
        TypeAndEnter(host, "SWA5 fh 270; rtis 1225; cm 050");
        AssertPicking(host, "SWA5 fh 270; rtis 1225; cm 050", ["ASA1225", "SWA1225"]);

        PressDigit(host, PhysicalKey.Digit2, "2");

        AssertSentAndCleared(host, "SWA5 FH 270; RTIS SWA1225; CM 050");
    }

    [AvaloniaFact]
    public async Task HeldEnter_OpensTheListAndPicksNothing_UntilItIsPressedAgain()
    {
        Host host = await ShowAsync(["ASA1225", "SWA1225"]);
        Type(host, Line);

        Press(host, PhysicalKey.Enter);
        Press(host, PhysicalKey.Enter);

        AssertPicking(host, Line, ["ASA1225", "SWA1225"]);
        Release(host, PhysicalKey.Enter);
        Tap(host, PhysicalKey.Enter);
        AssertSentAndCleared(host, "ASA1225 FH 270");
    }

    [AvaloniaFact]
    public async Task HeldDigit_PicksNothingInTheSecondList_AndTypesNothing()
    {
        Host host = await ShowAsync(["ASA1225", "SWA1225", "UAL77", "DAL77"]);
        TypeAndEnter(host, "1225 rtis 77");

        HoldDigit(host, PhysicalKey.Digit2, "2");
        AssertPicking(host, "SWA1225 rtis 77", ["UAL77", "DAL77"]);
        HoldDigit(host, PhysicalKey.Digit2, "2");

        AssertPicking(host, "SWA1225 rtis 77", ["UAL77", "DAL77"]);
        Release(host, PhysicalKey.Digit2);
        PressDigit(host, PhysicalKey.Digit1, "1");
        AssertSentAndCleared(host, "SWA1225 RTIS UAL77");
    }

    [AvaloniaTheory]
    [InlineData(Line, false)]
    [InlineData(Line, true)]
    [InlineData("SWA5 fh 270; rtis 1225", false)]
    [InlineData("SWA5 fh 270; rtis 1225", true)]
    public async Task PickedAircraftGone_SendsNothing_AndKeepsTheLine(string line, bool hasNamesake)
    {
        Host host = await ShowAsync(["SWA5", "ASA1225", "SWA1225", "UAL88"]);
        host.Vm.SessionSoloTrainingMode = true;
        host.Vm.SelectedAircraft = host.Vm.Aircraft.Single(a => a.Callsign == "UAL88");
        TypeAndEnter(host, line);
        AssertPicking(host, line, ["ASA1225", "SWA1225"]);
        host.Vm.Aircraft.Remove(host.Vm.Aircraft.Single(a => a.Callsign == "SWA1225"));
        if (hasNamesake)
        {
            host.Vm.Aircraft.Add(new AircraftModel { Callsign = "SWA12250" });
        }

        PressDigit(host, PhysicalKey.Digit2, "2");

        Assert.Empty(host.Sent);
        Assert.Equal(line, host.Box.Text);
        Assert.False(host.Vm.CommandInput.IsSuggestionsVisible);
        Assert.Equal("No aircraft matched \"SWA1225\"", host.Vm.StatusText);
    }

    [AvaloniaTheory]
    [InlineData("DAL9")]
    [InlineData(null)]
    public async Task SelectionChanged_ForALineWithoutACallsign_ClosesTheList_AndSendsNothing(string? selected)
    {
        Host host = await ShowFollowPickAsync("follow 1225");

        host.Vm.SelectedAircraft = host.Vm.Aircraft.SingleOrDefault(a => a.Callsign == selected);
        HeadlessWindowExtensions.PumpDispatcher();

        Assert.False(host.Vm.CommandInput.IsSuggestionsVisible);
        Assert.Equal("follow 1225", host.Box.Text);
        Assert.Empty(host.Sent);
    }

    [AvaloniaFact]
    public async Task SelectionChanged_ForALineWithItsOwnCallsign_KeepsTheList()
    {
        Host host = await ShowFollowPickAsync("SWA5 follow 1225");

        host.Vm.SelectedAircraft = host.Vm.Aircraft.Single(a => a.Callsign == "DAL9");
        HeadlessWindowExtensions.PumpDispatcher();

        AssertPicking(host, "SWA5 follow 1225", ["ASA1225", "SWA1225"]);
    }

    [AvaloniaFact]
    public async Task TwoAmbiguousWords_PickedInTurn_SendOneLineWithBothCallsigns()
    {
        Host host = await ShowAsync(["ASA1225", "SWA1225", "UAL77", "DAL77"]);
        TypeAndEnter(host, "1225 rtis 77");

        PressDigit(host, PhysicalKey.Digit1, "1");
        PressDigit(host, PhysicalKey.Digit2, "2");

        AssertSentAndCleared(host, "ASA1225 RTIS DAL77");
    }

    [AvaloniaTheory]
    [InlineData("** 1225 fh 270", "ASA1225 ** FH 270")]
    [InlineData("1225 !WD", "ASA1225 FH 270")]
    public async Task OverrideAndMacroLines_SendTheRightText(string line, string sent)
    {
        Host host = await ShowAsync(["ASA1225", "SWA1225"]);
        host.Vm.Preferences.SetMacros([new MacroDefinition { Name = "WD", Expansion = "FH 270" }]);
        TypeAndEnter(host, line);

        PressDigit(host, PhysicalKey.Digit1, "1");

        AssertSentAndCleared(host, sent);
    }

    [AvaloniaFact]
    public async Task FavoriteButton_OpensNoList()
    {
        Host host = await ShowAsync(["ASA1225", "SWA1225"]);

        await host.Vm.ExecuteFavoriteAsync(new FavoriteCommand { Label = "W", CommandText = Line });
        HeadlessWindowExtensions.PumpDispatcher();

        Assert.False(host.Vm.CommandInput.IsSuggestionsVisible);
        Assert.Empty(host.Sent);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AircraftListRefresh_KeepsTheList_AndSendsToTheSelectedAircraft(bool isSpawn)
    {
        Host host = await ShowWithAircraftListAsync(["SWA5", "ASA1225", "SWA1225", "DAL9"]);
        AircraftModel selected = host.Vm.Aircraft.Single(a => a.Callsign == "SWA5");
        host.Vm.SelectedAircraft = selected;
        TypeAndEnter(host, "rtis 1225");

        if (isSpawn)
        {
            host.Vm.OnAircraftUpdated(Dto("UAL88"));
        }
        else
        {
            host.Vm.OnAircraftDeleted("DAL9");
        }

        HeadlessWindowExtensions.PumpDispatcher();

        Assert.Same(selected, host.Vm.SelectedAircraft);
        AssertPicking(host, "rtis 1225", ["ASA1225", "SWA1225"]);
        PressDigit(host, PhysicalKey.Digit2, "2");
        AssertSentAndCleared(host, "SWA5 RTIS SWA1225");
    }

    [AvaloniaFact]
    public async Task SelectedAircraftDeleted_ClosesTheList_AndSendsNothing()
    {
        Host host = await ShowWithAircraftListAsync(["SWA5", "ASA1225", "SWA1225"]);
        host.Vm.SelectedAircraft = host.Vm.Aircraft.Single(a => a.Callsign == "SWA5");
        TypeAndEnter(host, "follow 1225");

        host.Vm.OnAircraftDeleted("SWA5");
        HeadlessWindowExtensions.PumpDispatcher();

        Assert.False(host.Vm.CommandInput.IsSuggestionsVisible);
        Assert.Empty(host.Sent);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LineAircraftGone_SendsNothing_AndKeepsTheLine(bool hasNamesake)
    {
        Host host = await ShowFollowPickAsync("SWA5 follow 1225");
        host.Vm.Aircraft.Remove(host.Vm.Aircraft.Single(a => a.Callsign == "SWA5"));
        if (hasNamesake)
        {
            host.Vm.Aircraft.Add(new AircraftModel { Callsign = "SWA512" });
        }

        PressDigit(host, PhysicalKey.Digit2, "2");

        Assert.Empty(host.Sent);
        Assert.Equal("SWA5 follow 1225", host.Box.Text);
        Assert.False(host.Vm.CommandInput.IsSuggestionsVisible);
        Assert.Equal("No aircraft matched \"SWA5\"", host.Vm.StatusText);
    }

    private static AircraftDto Dto(string callsign) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "B738",
            Latitude = 37.62,
            Longitude = -122.22,
            Heading = 90,
            Altitude = 3000,
            GroundSpeed = 200,
            BeaconCode = 1200,
            TransponderMode = "C",
            IsIdenting = false,
            VerticalSpeed = 0,
            AssignedHeading = null,
            AssignedAltitude = null,
            AssignedSpeed = null,
            Departure = "OAK",
            Destination = "LAX",
            Route = "",
            FlightRules = "IFR",
            Status = "Active",
        };

    private static async Task<Host> ShowFollowPickAsync(string line)
    {
        Host host = await ShowAsync(["SWA5", "ASA1225", "SWA1225", "DAL9"]);
        host.Vm.SelectedAircraft = host.Vm.Aircraft.Single(a => a.Callsign == "SWA5");
        TypeAndEnter(host, line);
        AssertPicking(host, line, ["ASA1225", "SWA1225"]);
        return host;
    }

    private static void Press(Host host, PhysicalKey key)
    {
        host.Window.KeyPressQwerty(key, RawInputModifiers.None);
        HeadlessWindowExtensions.PumpDispatcher();
    }

    private static void Release(Host host, PhysicalKey key)
    {
        host.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        HeadlessWindowExtensions.PumpDispatcher();
    }

    private static void Tap(Host host, PhysicalKey key)
    {
        Press(host, key);
        Release(host, key);
    }

    private sealed record Host(Window Window, CommandInputView View, MainViewModel Vm, List<string> Sent)
    {
        public TextBox Box { get; } = View.FindControl<TextBox>("CommandInput")!;
    }

    private static Task<Host> ShowAsync(string[] callsigns) => ShowAsync(callsigns, _ => null);

    private static Task<Host> ShowWithAircraftListAsync(string[] callsigns) => ShowAsync(callsigns, vm => new DataGridView { DataContext = vm });

    private static async Task<Host> ShowAsync(string[] callsigns, Func<MainViewModel, Control?> beside)
    {
        var sent = new List<string>();
        var vm = new MainViewModel(new FakeFilePickerService())
        {
            CommandSubmitter = (callsign, canonical) =>
            {
                sent.Add($"{callsign} {canonical}");
                return Task.FromResult(new CommandResultDto(true, null));
            },
        };
        await vm.NavDataInitialization.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        vm.IsConnected = true;
        vm.ActiveRoomId = "room-1";
        foreach (string callsign in callsigns)
        {
            vm.Aircraft.Add(new AircraftModel { Callsign = callsign });
        }

        var view = new CommandInputView { DataContext = vm };
        var bottom = new Border { Padding = new Thickness(0, 30, 0, 0), Child = view };
        DockPanel.SetDock(bottom, Dock.Bottom);
        var content = new DockPanel { Children = { bottom } };
        if (beside(vm) is { } other)
        {
            content.Children.Add(other);
        }

        var window = new Window
        {
            Width = 700,
            Height = 500,
            Content = content,
        };
        window.ShowAndRunLayout();
        return new Host(window, view, vm, sent);
    }

    private static void Type(Host host, string text)
    {
        host.Box.Focus();
        HeadlessWindowExtensions.PumpDispatcher();
        host.Window.KeyTextInput(text);
        HeadlessWindowExtensions.PumpDispatcher();
        Assert.Equal(text, host.Box.Text);
    }

    private static void TypeAndEnter(Host host, string text)
    {
        Type(host, text);
        if (host.Vm.CommandInput.IsSuggestionsVisible)
        {
            // A line that ends in a callsign has the ordinary list open, and Enter would take its row.
            Tap(host, PhysicalKey.Escape);
        }

        Assert.False(host.Vm.CommandInput.IsSuggestionsVisible, "precondition: no ordinary suggestion is open");
        Tap(host, PhysicalKey.Enter);
    }

    private static void PressDigit(Host host, PhysicalKey digit, string text)
    {
        HoldDigit(host, digit, text);
        Release(host, digit);
    }

    // A platform sends a key's text only when nothing handled the key press; the headless one never sends it by itself.
    private static void HoldDigit(Host host, PhysicalKey digit, string text)
    {
        bool handled = false;
        void Note(object? sender, KeyEventArgs e) => handled = e.Handled;
        host.Window.AddHandler(InputElement.KeyDownEvent, Note, RoutingStrategies.Bubble, handledEventsToo: true);
        host.Window.KeyPressQwerty(digit, RawInputModifiers.None);
        host.Window.RemoveHandler(InputElement.KeyDownEvent, Note);
        if (!handled)
        {
            host.Window.KeyTextInput(text);
        }

        HeadlessWindowExtensions.PumpDispatcher();
    }

    private static void ClickOn(Control target)
    {
        target.UpdateLayout();
        TopLevel top = TopLevel.GetTopLevel(target) ?? throw new InvalidOperationException("The row is in no top level");
        Point centre =
            target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), top)
            ?? throw new InvalidOperationException("The row has no position");
        top.MouseDown(centre, MouseButton.Left);
        top.MouseUp(centre, MouseButton.Left);
        HeadlessWindowExtensions.PumpDispatcher();
    }

    private static void AssertPicking(Host host, string line, string[] callsigns)
    {
        Assert.True(host.Vm.CommandInput.IsSuggestionsVisible, "the matches are listed");
        Assert.Equal(callsigns, host.Vm.CommandInput.Suggestions.Select(s => s.Text));
        Assert.Equal(line, host.Box.Text);
        Assert.Empty(host.Sent);
    }

    private static void AssertSentAndCleared(Host host, string sent)
    {
        Assert.Equal([sent], host.Sent);
        Assert.Equal("", host.Box.Text);
        Assert.False(host.Vm.CommandInput.IsSuggestionsVisible);
    }
}
