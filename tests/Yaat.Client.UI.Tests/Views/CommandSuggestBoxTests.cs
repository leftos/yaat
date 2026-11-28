using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.Views.Authoring;

namespace Yaat.Client.UI.Tests.Views;

// The Scenario Editor's command box: its popup, keys and mouse over a real CommandInputController, hosted under a parent
// whose Enter and focus-loss handlers commit the text box's Tag command as the editor's views do. The navigation database is
// the real one the test module's loader installs.
public class CommandSuggestBoxTests
{
    [AvaloniaFact]
    public void Typing_AVerbPrefix_OpensTheListWithVerbs()
    {
        Host host = Show(null);

        Type(host, "CM");

        Assert.True(host.Control.Controller.IsSuggestionsVisible);
        Assert.True(PopupOf(host).IsOpen);
        Assert.Contains(
            host.Control.Controller.Suggestions,
            s => (s.Kind == SuggestionKind.Command) && s.Text.StartsWith("CM", StringComparison.Ordinal)
        );
    }

    [AvaloniaFact]
    public void Tab_AcceptsTheSelectedSuggestion_AndKeepsFocus()
    {
        Host host = Show(null);
        Type(host, "CM");
        CommandInputController controller = host.Control.Controller;
        SuggestionItem selected = controller.Suggestions[controller.SelectedSuggestionIndex];

        host.Window.DispatchKey(Key.Tab);

        Assert.Equal(selected.InsertText, host.Control.Box.Text);
        Assert.Equal(selected.InsertText, host.Control.Text);
        Assert.Equal(selected.CaretAfterInsert, host.Control.Box.CaretIndex);
        Assert.False(controller.IsSuggestionsVisible);
        Assert.True(host.Control.Box.IsFocused);
        Assert.Empty(host.Commits);
    }

    [AvaloniaFact]
    public void Tab_WithNoSelection_IsNotHandled()
    {
        Host host = Show(null);
        Type(host, "CM");
        host.Control.Controller.SelectedSuggestionIndex = -1;

        host.Window.DispatchKey(Key.Tab);

        Assert.Equal("CM", host.Control.Box.Text);
        Assert.True(host.Other.IsFocused);
        Assert.False(PopupOf(host).IsOpen);
        Assert.Equal(["CM"], host.Commits);
    }

    [AvaloniaFact]
    public void TabAcceptOfAVerb_ShowsItsSignature()
    {
        Host host = Show(null);
        Type(host, "CM");

        host.Window.DispatchKey(Key.Tab);

        Assert.True(host.Control.Controller.SignatureHelp.IsVisible);
        Assert.True(PopupOf(host).IsOpen);
    }

    [AvaloniaFact]
    public void TabAccept_DoesNotSwallowTheNextKeystroke()
    {
        Host host = Show(null);
        Type(host, "DCT");
        host.Window.DispatchKey(Key.Tab);
        Assert.Equal("DCT ", host.Control.Box.Text);

        Type(host, "S");

        Assert.True(host.Control.Controller.IsSuggestionsVisible);
        Assert.True(PopupOf(host).IsOpen);
    }

    [AvaloniaFact]
    public void SettingText_WhileFocused_LeavesThePopupClosed()
    {
        Host host = Show(null);
        Assert.True(host.Control.Box.IsFocused);

        host.Control.Text = "CM ";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("CM ", host.Control.Box.Text);
        Assert.False(host.Control.Controller.IsPopupVisible);
        Assert.False(PopupOf(host).IsOpen);
    }

    [AvaloniaFact]
    public void Enter_DismissesTheList_AndDoesNotAccept()
    {
        Host host = Show(null);
        Type(host, "CM");
        Assert.True(host.Control.Controller.IsSuggestionsVisible);

        host.Window.DispatchKey(Key.Enter);

        Assert.Equal("CM", host.Control.Box.Text);
        Assert.False(host.Control.Controller.IsSuggestionsVisible);
        Assert.Equal(["CM"], host.Commits);
    }

    [AvaloniaFact]
    public void UpDown_MoveTheSelection()
    {
        Host host = Show(null);
        Type(host, "CM");
        CommandInputController controller = host.Control.Controller;
        Assert.True(controller.Suggestions.Count > 1);
        Assert.Equal(0, controller.SelectedSuggestionIndex);

        host.Window.DispatchKey(Key.Down);
        Assert.Equal(1, controller.SelectedSuggestionIndex);

        host.Window.DispatchKey(Key.Up);
        Assert.Equal(0, controller.SelectedSuggestionIndex);
        Assert.Equal("CM", host.Control.Box.Text);
        Assert.True(host.Control.Box.IsFocused);
    }

    [AvaloniaFact]
    public void Escape_ClosesThePopup()
    {
        Host host = Show(null);
        Type(host, "CM");
        Assert.True(PopupOf(host).IsOpen);

        host.Window.DispatchKey(Key.Escape);

        Assert.False(PopupOf(host).IsOpen);
        Assert.False(host.Control.Controller.IsPopupVisible);
        Assert.Equal("CM", host.Control.Box.Text);
    }

    [AvaloniaFact]
    public void ClickingASuggestion_AcceptsIt_WithoutLosingFocus()
    {
        Host host = Show(null);
        int lostFocus = 0;
        host.Control.Box.LostFocus += (_, _) => lostFocus++;
        Type(host, "CM");
        CommandInputController controller = host.Control.Controller;
        Assert.True(controller.Suggestions.Count > 1);
        // The second item, so the click's own index is taken and not the highlighted first one.
        SuggestionItem clicked = controller.Suggestions[1];
        ListBox list = host.Control.FindControl<ListBox>("SuggestionList")!;
        Control item = list.ContainerFromIndex(1)!;

        ClickOn(item);

        Assert.Equal(clicked.InsertText, host.Control.Box.Text);
        Assert.Equal(clicked.CaretAfterInsert, host.Control.Box.CaretIndex);
        Assert.False(controller.IsSuggestionsVisible);
        Assert.Equal(0, lostFocus);
        Assert.True(host.Control.Box.IsFocused);
        Assert.Empty(host.Commits);
    }

    [AvaloniaFact]
    public void SignatureLine_ShowsAboveTheList_ForATypedVerb()
    {
        Host host = Show(null);

        Type(host, "CM ");

        Assert.True(host.Control.Controller.SignatureHelp.IsVisible);
        Assert.True(PopupOf(host).IsOpen);
        Border signature = host.Control.FindControl<Border>("SignatureBlock")!;
        Assert.True(signature.IsVisible);
        StackPanel content = Assert.IsType<StackPanel>(PopupOf(host).Child);
        Assert.Same(signature, content.Children[0]);
    }

    [AvaloniaFact]
    public void PresetAircraft_FeedsFixSuggestions()
    {
        var aircraft = new AircraftModel
        {
            Callsign = "N123AB",
            Departure = "OAK",
            Destination = "SMF",
            Route = "SUNOL",
        };
        Host host = Show(aircraft);

        Type(host, "DCT SU");

        Assert.Contains(host.Control.Controller.Suggestions, s => (s.Kind == SuggestionKind.RouteFix) && (s.Text == "SUNOL"));
    }

    private sealed record Host(Window Window, CommandSuggestBox Control, TextBox Other, List<string> Commits);

    private static Host Show(AircraftModel? aircraft)
    {
        var commits = new List<string>();
        var control = new CommandSuggestBox { SuggestionAircraft = aircraft, PrimaryAirportId = "OAK" };
        control.CommitCommand = new RelayCommand(() => commits.Add(control.Text));
        var other = new TextBox();
        var panel = new StackPanel { Children = { control, other } };
        panel.AddHandler(InputElement.KeyDownEvent, CommitOnEnter, RoutingStrategies.Bubble, handledEventsToo: true);
        panel.AddHandler(InputElement.LostFocusEvent, CommitOnLostFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        var window = new Window
        {
            Width = 600,
            Height = 400,
            Content = panel,
        };
        window.ShowAndRunLayout();
        control.Box.Focus();
        Dispatcher.UIThread.RunJobs();
        return new Host(window, control, other, commits);
    }

    // As the editor's views do: a text box that loses the focus runs the command its Tag names.
    private static void CommitOnLostFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is TextBox { Tag: ICommand command })
        {
            command.Execute(null);
        }
    }

    // As the editor's views do: Enter on a text box runs the command its Tag names.
    private static void CommitOnEnter(object? sender, KeyEventArgs e)
    {
        if ((e.Key == Key.Enter) && (e.Source is TextBox { Tag: ICommand command }))
        {
            command.Execute(null);
        }
    }

    private static void Type(Host host, string text)
    {
        host.Window.KeyTextInput(text);
        Dispatcher.UIThread.RunJobs();
        host.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static Popup PopupOf(Host host) => host.Control.FindControl<Popup>("SuggestionPopup")!;

    private static void ClickOn(Control target)
    {
        target.UpdateLayout();
        TopLevel top = TopLevel.GetTopLevel(target) ?? throw new InvalidOperationException($"{target.GetType().Name} is in no top level");
        Point centre =
            target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), top)
            ?? throw new InvalidOperationException("no position");
        top.MouseDown(centre, MouseButton.Left);
        top.MouseUp(centre, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }
}
