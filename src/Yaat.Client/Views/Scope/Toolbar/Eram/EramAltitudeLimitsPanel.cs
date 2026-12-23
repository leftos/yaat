using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Views.Scope.Toolbar.Eram;

/// <summary>Which ERAM altitude limit block an ALT LIM row sets: both, the targets' or the LDBs'.</summary>
internal enum EramLimitRowKind
{
    Combined,
    Targets,
    Ldbs,
}

/// <summary>
/// CRC's ALT LIM panel (<c>AltitudeLimitsMenu</c>), which the ERAM bar hangs beside the ALT LIM button: one
/// <c>ALTITUDE LIMITS</c> row setting the target and LDB limits both, or split into a <c>TARGETS</c> and an <c>LDBS</c> row
/// each setting its own. A press on a row's label splits the rows or combines them again, which is refused while the two
/// blocks differ; the panel opens split when they differ. A row's input takes a block as the menu reads it
/// (<see cref="EramAltitudeLimits.ParseMenu"/>) on Enter, and shows <see cref="InvalidText"/> beside an entry it refuses,
/// keeping the edit.
/// </summary>
internal sealed class EramAltitudeLimitsPanel : UserControl
{
    /// <summary>CRC's mark beside an entry the input refuses.</summary>
    internal const string InvalidText = "INVALID";

    private readonly ScopeViewModel _viewModel;
    private readonly StackPanel _stack = new() { Spacing = 2, Margin = new Thickness(2) };
    private readonly List<EramLimitRow> _rows = [];

    /// <summary>The panel over <paramref name="viewModel"/>'s altitude limits, combined unless they differ.</summary>
    internal EramAltitudeLimitsPanel(ScopeViewModel viewModel)
    {
        _viewModel = viewModel;
        IsSplit = Differ;
        Background = Brushes.Transparent;
        Content = _stack;
        AddHandler(PointerPressedEvent, OnPanelPressed);
        Build();
    }

    /// <summary>Whether the panel shows the TARGETS and LDBS rows rather than the combined one.</summary>
    internal bool IsSplit { get; private set; }

    /// <summary>The rows shown, top first.</summary>
    internal IReadOnlyList<EramLimitRow> Rows => _rows;

    private bool Differ => _viewModel.EramTargetAltitudeLimits != _viewModel.EramLdbAltitudeLimits;

    /// <summary>Readies the panel as it opens: any edit dropped, and split when the blocks differ.</summary>
    internal void Open()
    {
        CancelEdit();
        IsSplit = IsSplit || Differ;
        Build();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        ShowValues();
    }

    /// <summary>A panel leaving the bar, as it closes, drops its edit.</summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        CancelEdit();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ScopeViewModel.EramTargetAltitudeLimits) or nameof(ScopeViewModel.EramLdbAltitudeLimits))
        {
            ShowValues();
        }
    }

    private void Build()
    {
        _rows.Clear();
        _stack.Children.Clear();
        EramLimitRowKind[] kinds = IsSplit ? [EramLimitRowKind.Targets, EramLimitRowKind.Ldbs] : [EramLimitRowKind.Combined];
        foreach (EramLimitRowKind kind in kinds)
        {
            var row = new EramLimitRow(kind);
            row.Label.AddHandler(PointerPressedEvent, OnLabelPressed);
            row.Input.EditStarted += (_, _) => OnEditStarted(row);
            row.Input.Entered += (_, text) => Apply(row, text);
            row.Input.Cancelled += (_, _) => CancelEdit();
            _rows.Add(row);
            _stack.Children.Add(row);
        }

        ShowValues();
    }

    // A label press splits the rows, or combines them unless the blocks differ (CRC refuses that).
    private void OnLabelPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
        if (IsSplit && Differ)
        {
            return;
        }

        CancelEdit();
        IsSplit = !IsSplit;
        Build();
    }

    // A press anywhere else in the panel, off every input, cancels the edit.
    private void OnPanelPressed(object? sender, PointerPressedEventArgs e) => CancelEdit();

    // One edit at a time; while it runs Esc belongs to it, not to the Scope or the bar.
    private void OnEditStarted(EramLimitRow editing)
    {
        foreach (EramLimitRow row in _rows.Where(row => row != editing))
        {
            row.EndEdit();
        }

        _viewModel.IsBarSpinnerLatched = editing.Input.IsEditing;
    }

    // Enter: a block the menu reads sets the row's limits and ends the edit; anything else shows INVALID and keeps it.
    private void Apply(EramLimitRow row, string text)
    {
        if (EramAltitudeLimits.ParseMenu(text) is not { } limits)
        {
            row.IsInvalidShown = true;
            return;
        }

        row.EndEdit();
        _viewModel.IsBarSpinnerLatched = false;
        if (row.Kind != EramLimitRowKind.Ldbs)
        {
            _viewModel.EramTargetAltitudeLimits = limits;
        }

        if (row.Kind != EramLimitRowKind.Targets)
        {
            _viewModel.EramLdbAltitudeLimits = limits;
        }

        ShowValues();
    }

    private void CancelEdit()
    {
        if (!_rows.Any(row => row.Input.IsEditing))
        {
            return;
        }

        foreach (EramLimitRow row in _rows)
        {
            row.EndEdit();
        }

        _viewModel.IsBarSpinnerLatched = false;
        ShowValues();
    }

    // Each row not being edited shows its block: the LDBS row the LDB limits, the others the target limits.
    private void ShowValues()
    {
        foreach (EramLimitRow row in _rows.Where(row => !row.Input.IsEditing))
        {
            EramAltitudeLimits limits = (row.Kind == EramLimitRowKind.Ldbs) ? _viewModel.EramLdbAltitudeLimits : _viewModel.EramTargetAltitudeLimits;
            row.Input.Show(limits.ToString());
        }
    }
}

/// <summary>One ALT LIM row: its label, its input and the INVALID mark beside it.</summary>
internal sealed class EramLimitRow : StackPanel
{
    private const double LabelWidth = 124;

    private readonly TextBlock _invalid = new()
    {
        Text = EramAltitudeLimitsPanel.InvalidText,
        Foreground = EramColors.Solid(Colors.Yellow),
        VerticalAlignment = VerticalAlignment.Center,
        IsVisible = false,
    };

    /// <summary>A row of <paramref name="kind"/>, labelled as CRC labels it.</summary>
    internal EramLimitRow(EramLimitRowKind kind)
    {
        Kind = kind;
        Orientation = Orientation.Horizontal;
        Spacing = 4;
        LabelText = kind switch
        {
            EramLimitRowKind.Targets => "TARGETS",
            EramLimitRowKind.Ldbs => "LDBS",
            _ => "ALTITUDE LIMITS",
        };
        Label = new Border
        {
            Width = LabelWidth,
            Background = EramColors.Solid(EramColors.ToggleBlack),
            Padding = new Thickness(2, 1),
            Child = new TextBlock { Text = LabelText, Foreground = EramColors.Solid(EramColors.Text) },
        };
        Children.Add(Label);
        Children.Add(Input);
        Children.Add(_invalid);
    }

    /// <summary>Which block the row sets.</summary>
    internal EramLimitRowKind Kind { get; }

    /// <summary>The row's label text.</summary>
    internal string LabelText { get; }

    /// <summary>The row's label, a press on which splits or combines the rows.</summary>
    internal Border Label { get; }

    /// <summary>The row's input.</summary>
    internal EramLimitInput Input { get; } = new();

    /// <summary>Whether the INVALID mark shows beside the input.</summary>
    internal bool IsInvalidShown
    {
        get => _invalid.IsVisible;
        set => _invalid.IsVisible = value;
    }

    /// <summary>Ends the row's edit, if any, and takes the INVALID mark away.</summary>
    internal void EndEdit()
    {
        Input.EndEdit();
        IsInvalidShown = false;
    }
}

/// <summary>
/// CRC's ERAM text input (<c>TextInput</c>): a press with the left or middle button clears it and starts an edit, typed
/// characters are upper-cased up to <see cref="MaxChars"/>, Backspace takes the last one off, Enter offers the text
/// (<see cref="Entered"/>) and Esc or a lost focus cancels (<see cref="Cancelled"/>).
/// </summary>
internal sealed class EramLimitInput : Border
{
    /// <summary>The most characters the input takes.</summary>
    internal const int MaxChars = 7;

    private readonly TextBlock _shown = new() { Foreground = EramColors.Solid(EramColors.Text) };

    internal EramLimitInput()
    {
        Focusable = true;
        MinWidth = 64;
        Background = EramColors.Solid(EramColors.ToggleBlack);
        BorderBrush = EramColors.Solid(EramColors.Border);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(2, 1);
        Child = _shown;
        AddHandler(TextInputEvent, OnTextInput);
        AddHandler(KeyDownEvent, OnKeyDown);
        AddHandler(LostFocusEvent, OnLostFocus);
    }

    /// <summary>Raised as a press starts an edit.</summary>
    internal event EventHandler? EditStarted;

    /// <summary>Raised on Enter during an edit, with the text typed.</summary>
    internal event EventHandler<string>? Entered;

    /// <summary>Raised on Esc during an edit, or when the input loses the focus mid-edit.</summary>
    internal event EventHandler? Cancelled;

    /// <summary>Whether an edit is running.</summary>
    internal bool IsEditing { get; private set; }

    /// <summary>The text shown: the value, or the text typed so far during an edit.</summary>
    internal string Text { get; private set; } = "";

    /// <summary>Shows <paramref name="value"/> outside an edit.</summary>
    internal void Show(string value)
    {
        Text = value;
        Render();
    }

    /// <summary>Ends the edit, leaving the text for the owner to replace.</summary>
    internal void EndEdit()
    {
        IsEditing = false;
        Render();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        PointerUpdateKind press = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (press is not (PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.MiddleButtonPressed))
        {
            return;
        }

        e.Handled = true;

        // Focus first: the focus leaving another row's input mid-edit cancels that edit before this one starts.
        Focus();
        IsEditing = true;
        Text = "";
        Render();
        EditStarted?.Invoke(this, EventArgs.Empty);
    }

    private void OnTextInput(object? sender, TextInputEventArgs e)
    {
        if ((!IsEditing) || (e.Text is not { } typed))
        {
            return;
        }

        e.Handled = true;
        string text = Text + typed.ToUpperInvariant();
        Text = (text.Length > MaxChars) ? text[..MaxChars] : text;
        Render();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (IsEditing)
        {
            e.Handled = EditKey(e.Key);
        }
    }

    // Enter offers the text, Esc cancels, Backspace takes the last character off; any other key passes on.
    private bool EditKey(Key key)
    {
        switch (key)
        {
            case Key.Enter:
                Entered?.Invoke(this, Text);
                return true;
            case Key.Escape:
                Cancelled?.Invoke(this, EventArgs.Empty);
                return true;
            case Key.Back:
                Text = (Text.Length > 0) ? Text[..^1] : Text;
                Render();
                return true;
            default:
                return false;
        }
    }

    private void OnLostFocus(object? sender, RoutedEventArgs e)
    {
        if (IsEditing)
        {
            Cancelled?.Invoke(this, EventArgs.Empty);
        }
    }

    // An edit shows its cursor after the text typed.
    private void Render() => _shown.Text = IsEditing ? Text + "_" : Text;
}
