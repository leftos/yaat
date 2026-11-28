using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// A Scenario Editor command box (a preset's or an initialization trigger's) with the console's command autocomplete: a
/// popup under <see cref="Box"/> shows the typed command's signature line above a suggestion list, both from its own
/// <see cref="CommandInputController"/>, which never reads a callsign prefix. Tab, or a click on an item, accepts the
/// selected suggestion and keeps the focus; Up and Down move the selection; Escape closes the popup; Enter only closes
/// the list. The box carries <see cref="CommitCommand"/> in its Tag, so the views' commit on Enter and on focus loss
/// runs it as for any of their text fields.
/// </summary>
public partial class CommandSuggestBox : UserControl
{
    /// <summary>Defines the <see cref="Text"/> property.</summary>
    public static readonly StyledProperty<string> TextProperty = AvaloniaProperty.Register<CommandSuggestBox, string>(
        nameof(Text),
        "",
        defaultBindingMode: BindingMode.TwoWay
    );

    /// <summary>Defines the <see cref="CommitCommand"/> property.</summary>
    public static readonly StyledProperty<ICommand?> CommitCommandProperty = AvaloniaProperty.Register<CommandSuggestBox, ICommand?>(
        nameof(CommitCommand)
    );

    /// <summary>Defines the <see cref="PlaceholderText"/> property.</summary>
    public static readonly StyledProperty<string?> PlaceholderTextProperty = AvaloniaProperty.Register<CommandSuggestBox, string?>(
        nameof(PlaceholderText)
    );

    /// <summary>Defines the <see cref="SuggestionAircraft"/> property.</summary>
    public static readonly StyledProperty<AircraftModel?> SuggestionAircraftProperty = AvaloniaProperty.Register<CommandSuggestBox, AircraftModel?>(
        nameof(SuggestionAircraft)
    );

    /// <summary>Defines the <see cref="PrimaryAirportId"/> property.</summary>
    public static readonly StyledProperty<string?> PrimaryAirportIdProperty = AvaloniaProperty.Register<CommandSuggestBox, string?>(
        nameof(PrimaryAirportId)
    );

    private static readonly CommandScheme Scheme = CommandScheme.Default();

    // Presets and triggers name no other aircraft, so the suggestions never offer one.
    private static readonly AircraftModel[] NoAircraft = [];

    private readonly CommandInputController _controller = new() { AllowsCallsignPrefix = false };

    // While the box's text is being set from Text (a binding's write, not the user's edit): no suggestions follow.
    private bool _syncing;

    // While an accepted suggestion's text and caret are being set: the events they raise reach no update.
    private bool _accepting;

    /// <summary>Initializes a new instance of the <see cref="CommandSuggestBox"/> class.</summary>
    public CommandSuggestBox()
    {
        InitializeComponent();
        SuggestionPopup.DataContext = _controller;
        Box.Text = Text;
        Box.PropertyChanged += OnBoxPropertyChanged;
        Box.AddHandler(KeyDownEvent, OnBoxKeyDown, RoutingStrategies.Tunnel);
        Box.LostFocus += OnBoxLostFocus;
        SuggestionList.Tapped += OnSuggestionTapped;
        _controller.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CommandInputController.IsPopupVisible))
            {
                UpdatePopup();
            }
        };
        DetachedFromVisualTree += (_, _) => SuggestionPopup.IsOpen = false;
    }

    /// <summary>Gets or sets the command text, the box's text.</summary>
    public string Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>Gets or sets the command the views' commit handlers run, carried in the box's Tag.</summary>
    public ICommand? CommitCommand
    {
        get => GetValue(CommitCommandProperty);
        set => SetValue(CommitCommandProperty, value);
    }

    /// <summary>Gets or sets the box's placeholder text.</summary>
    public string? PlaceholderText
    {
        get => GetValue(PlaceholderTextProperty);
        set => SetValue(PlaceholderTextProperty, value);
    }

    /// <summary>Gets or sets the aircraft the suggestions read (its flight plan feeds fix and procedure suggestions); null for none.</summary>
    public AircraftModel? SuggestionAircraft
    {
        get => GetValue(SuggestionAircraftProperty);
        set => SetValue(SuggestionAircraftProperty, value);
    }

    /// <summary>Gets or sets the airport whose runways the suggestions offer; null for none.</summary>
    public string? PrimaryAirportId
    {
        get => GetValue(PrimaryAirportIdProperty);
        set => SetValue(PrimaryAirportIdProperty, value);
    }

    /// <summary>Gets the box's suggestion engine.</summary>
    internal CommandInputController Controller => _controller;

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
        {
            SyncBoxText(change.GetNewValue<string>() ?? "");
        }
        else if (change.Property == CommitCommandProperty)
        {
            Box.Tag = change.GetNewValue<ICommand?>();
        }
        else if (change.Property == PlaceholderTextProperty)
        {
            Box.PlaceholderText = change.GetNewValue<string?>();
        }
    }

    private void SyncBoxText(string text)
    {
        if (string.Equals(Box.Text, text, StringComparison.Ordinal))
        {
            return;
        }

        _syncing = true;
        try
        {
            Box.Text = text;
        }
        finally
        {
            _syncing = false;
        }
    }

    // The box's text or caret moved: the user's edit (not a binding's write, not an accept) updates the suggestions.
    private void OnBoxPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        bool isText = e.Property == TextBox.TextProperty;
        if (isText && !_syncing)
        {
            SetCurrentValue(TextProperty, Box.Text ?? "");
        }

        if ((isText || (e.Property == TextBox.CaretIndexProperty)) && !_syncing && !_accepting)
        {
            UpdateSuggestions();
        }
    }

    private void UpdateSuggestions()
    {
        if (!Box.IsFocused)
        {
            return;
        }

        // The suggesters read the navigation database, which throws while it is not loaded: no suggestions until it is.
        if (NavigationDatabase.InstanceOrNull is null)
        {
            Dismiss();
            return;
        }

        string text = Box.Text ?? "";
        int caret = Math.Clamp(Box.CaretIndex, 0, text.Length);
        _controller.PrimaryAirportId = PrimaryAirportId;
        _controller.UpdateSuggestions(text, caret, NoAircraft, Scheme, SuggestionAircraft);
        _controller.UpdateSignatureHelp(text, caret, Scheme);
    }

    private void UpdatePopup() => SuggestionPopup.IsOpen = Box.IsFocused && _controller.IsPopupVisible;

    // Runs before the views' bubble handlers: Tab accepts, Up and Down move the selection, Escape closes the popup, and
    // Enter only closes the list, so the views' Enter commit runs on the typed text.
    private void OnBoxKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Tab when e.KeyModifiers == KeyModifiers.None:
                if (TryAccept())
                {
                    e.Handled = true;
                }

                break;
            case Key.Up or Key.Down when _controller.IsSuggestionsVisible:
                _controller.MoveSelection(e.Key == Key.Up ? -1 : 1);
                e.Handled = true;
                break;
            case Key.Escape when SuggestionPopup.IsOpen:
                Dismiss();
                e.Handled = true;
                break;
            case Key.Enter:
                Dismiss();
                break;
        }
    }

    private bool TryAccept()
    {
        if (!_controller.IsSuggestionsVisible || (_controller.SelectedSuggestionIndex < 0))
        {
            return false;
        }

        if (_controller.AcceptSuggestion() is not { } accepted)
        {
            return false;
        }

        Apply(accepted);
        return true;
    }

    // A click on an item accepts it as Tab does; neither the list nor its items take the focus, so the box keeps it.
    private void OnSuggestionTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { } item)
        {
            return;
        }

        int index = SuggestionList.IndexFromContainer(item);
        if (index < 0)
        {
            return;
        }

        _controller.SelectedSuggestionIndex = index;
        if (_controller.AcceptSuggestion() is { } accepted)
        {
            Box.Focus();
            Apply(accepted);
        }

        e.Handled = true;
    }

    // Sets the accepted text and caret. AcceptSuggestion expects one update for the text change and one for the caret
    // change; Avalonia may raise more or fewer events for the two sets (a text set can move the caret), so the events are
    // ignored while they run and exactly two updates follow, the second leaving the signature help on the new text.
    private void Apply((string Text, int Caret) accepted)
    {
        _accepting = true;
        try
        {
            Box.Text = accepted.Text;
            Box.CaretIndex = accepted.Caret;
        }
        finally
        {
            _accepting = false;
        }

        UpdateSuggestions();
        UpdateSuggestions();
    }

    private void OnBoxLostFocus(object? sender, RoutedEventArgs e)
    {
        Dismiss();
        SuggestionPopup.IsOpen = false;
    }

    private void Dismiss()
    {
        _controller.DismissSuggestions();
        _controller.SignatureHelp.Dismiss();
    }
}
