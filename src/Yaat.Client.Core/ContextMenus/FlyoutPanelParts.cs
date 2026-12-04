using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Yaat.Client.Theming;

namespace Yaat.Client.ContextMenus;

/// <summary>
/// The parts the panel flyouts (Taxi to runway, Air taxi, Cleared / Expect approach, heading, altitude, speed, Direct to) share:
/// the style that keeps the one menu row holding a panel at its resting background, the panel's separator line, the title line,
/// the monospace font, the box's opening focus, the verb toggle, the box row, the chip, the command column, and the brushes of
/// a refusal and of the present value's mark.
/// </summary>
internal static class FlyoutPanelParts
{
    /// <summary>The palette key of the line of a verb toggle, a segmented control, a stepper, a choice button and a chip.</summary>
    public const string ToggleLineKey = ThemeKeys.Border;

    /// <summary>The palette key of the resting fill of a verb toggle, a segmented control, a stepper, a choice button and a chip.</summary>
    public const string ToggleFillKey = ThemeKeys.ChipFill;

    /// <summary>The palette key of the lit fill of a verb toggle, a segmented control and a choice button.</summary>
    public const string ToggleOnFillKey = ThemeKeys.ToggleOnFill;

    /// <summary>The palette key of a panel flyout's title line, its other quiet labels and a verb's code.</summary>
    public const string TitleKey = ThemeKeys.TextSubtle;

    /// <summary>The palette key of a box's refusal (<c>Not a valid altitude</c>).</summary>
    public const string RefusalKey = ThemeKeys.Danger;

    /// <summary>The palette key of a present value a box row keeps in the command for its blank box.</summary>
    public const string KeptKey = ThemeKeys.Warning;

    /// <summary>The palette key of a box row's reading of what was typed, on the line under its box.</summary>
    public const string ReadingKey = ThemeKeys.Success;

    /// <summary>The palette key of the fill of the present value's row or chip.</summary>
    public const string NowFillKey = ThemeKeys.NowFill;

    /// <summary>The palette key of the edge of the present value's row or chip, and the assigned altitude's glyph.</summary>
    public const string NowEdgeKey = ThemeKeys.NowEdge;

    /// <summary>The palette key of a choice button's edge while lit or under the pointer.</summary>
    private const string ChoiceEdgeKey = ThemeKeys.Accent;

    /// <summary>The palette key of the text of an unlit segment or choice button.</summary>
    private const string ChoiceTextKey = ThemeKeys.Text;

    /// <summary>The palette key of the text of a lit verb toggle, segment or choice button, and of one pressed or hovered lit.</summary>
    private const string LitTextKey = ThemeKeys.LitText;

    /// <summary>The palette key of a chip's line and an unlit segment's fill under the pointer.</summary>
    private const string ChipLineKey = ThemeKeys.ChipLine;

    /// <summary>The palette key of a verb toggle's code beside its label.</summary>
    private const string VerbCodeKey = ThemeKeys.VerbCode;

    /// <summary>
    /// Keeps a menu row of class <paramref name="panelClass"/> at its resting background while it is selected or under the
    /// pointer.
    /// </summary>
    public static Style PlainPanelRowStyle(string panelClass)
    {
        Selector LayoutRoot(Selector? x, string state) =>
            x.OfType<MenuItem>().Class(panelClass).Class(state).Template().OfType<Border>().Name("PART_LayoutRoot");

        return new Style(x => Selectors.Or(LayoutRoot(x, ":selected"), LayoutRoot(x, ":pointerover")))
        {
            Setters = { new Setter(Border.BackgroundProperty, Brushes.Transparent) },
        };
    }

    /// <summary>The title line: <paramref name="title"/> left, <paramref name="now"/> right in the monospace font.</summary>
    public static Grid TitleLine(TextBlock title, TextBlock now)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(11, 6, 11, 2) };
        grid.Children.Add(title);
        now.Margin = new Thickness(12, 0, 0, 0);
        Mono(now);
        Grid.SetColumn(now, 1);
        grid.Children.Add(now);
        return grid;
    }

    /// <summary>Draws <paramref name="text"/> in the monospace font.</summary>
    public static void Mono(TextBlock text) => text.Bind(TextBlock.FontFamilyProperty, text.GetResourceObservable(QuickCommandStrip.MonoFontKey));

    /// <summary>
    /// Focuses <paramref name="box"/> once laid out and while <paramref name="isOpen"/> still holds, then runs
    /// <paramref name="after"/>.
    /// </summary>
    public static void FocusLater(TextBox box, Func<bool> isOpen, Action after) =>
        Dispatcher.UIThread.Post(
            () =>
            {
                if (!isOpen())
                {
                    return;
                }

                box.Focus(NavigationMethod.Directional);
                after();
            },
            DispatcherPriority.Loaded
        );

    /// <summary>A one-pixel separator line across the panel.</summary>
    public static Border SeparatorLine() =>
        new Border { Height = 1, Margin = new Thickness(2, 4) }.Paint(Border.BackgroundProperty, ThemeKeys.Divider);

    /// <summary>
    /// One button of a verb toggle strip (<see cref="ToggleStrip"/>): <paramref name="label"/> with the verb's
    /// <paramref name="code"/> beside it (none when it is empty), not focusable, running <paramref name="onClick"/> when
    /// clicked. Every button but the <paramref name="first"/> has a line on its left.
    /// </summary>
    public static ToggleButton VerbToggle(string label, string code, bool first, Action onClick)
    {
        TextBlock codeText = new TextBlock
        {
            Text = code,
            Margin = new Thickness(5, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        }
            .UseSmall()
            .Paint(TextBlock.ForegroundProperty, VerbCodeKey);
        Mono(codeText);
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        if (code.Length > 0)
        {
            content.Children.Add(codeText);
        }

        ToggleButton toggle = new ToggleButton
        {
            Content = content,
            Padding = new Thickness(10, 4),
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(first ? 0 : 1, 0, 0, 0),
            Focusable = false,
        }
            .UseBody()
            .Paint(ToggleButton.BorderBrushProperty, ToggleLineKey)
            .Paint(ToggleButton.BackgroundProperty, ToggleFillKey);
        toggle.SetThemedResource("ToggleButtonBackgroundChecked", ToggleOnFillKey);
        toggle.SetThemedResource("ToggleButtonBackgroundCheckedPointerOver", ToggleOnFillKey);
        toggle.SetThemedResource("ToggleButtonBackgroundCheckedPressed", ToggleOnFillKey);
        toggle.SetThemedResource("ToggleButtonForegroundChecked", LitTextKey);
        toggle.SetThemedResource("ToggleButtonForegroundCheckedPointerOver", LitTextKey);
        AutomationProperties.SetName(toggle, label);
        toggle.Click += (_, e) =>
        {
            e.Handled = true;
            onClick();
        };
        return toggle;
    }

    /// <summary>
    /// One button of a segmented control in a <see cref="ToggleStrip"/>: <paramref name="label"/> on the toggle's fill, lit with
    /// its on fill when <paramref name="on"/>; every button but the <paramref name="first"/> has a line on its left. A disabled
    /// button keeps its fill and text; the caller fades it.
    /// </summary>
    public static Button SegmentButton(string label, bool first, bool on)
    {
        string fill = on ? ToggleOnFillKey : ToggleFillKey;
        string text = on ? LitTextKey : ChoiceTextKey;
        Button button = new Button
        {
            Content = label,
            Padding = new Thickness(9, 4),
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(first ? 0 : 1, 0, 0, 0),
        }
            .UseBody()
            .Paint(Button.BorderBrushProperty, ToggleLineKey)
            .Paint(Button.BackgroundProperty, fill)
            .Paint(Button.ForegroundProperty, text);
        button.SetThemedResource("ButtonBackgroundPointerOver", on ? ToggleOnFillKey : ChipLineKey);
        button.SetThemedResource("ButtonBorderBrushPointerOver", ToggleLineKey);
        button.SetThemedResource("ButtonForegroundPointerOver", LitTextKey);
        button.SetThemedResource("ButtonBackgroundPressed", ToggleOnFillKey);
        button.SetThemedResource("ButtonBorderBrushPressed", ToggleLineKey);
        button.SetThemedResource("ButtonForegroundPressed", LitTextKey);
        button.SetThemedResource("ButtonBackgroundDisabled", fill);
        button.SetThemedResource("ButtonBorderBrushDisabled", ToggleLineKey);
        button.SetThemedResource("ButtonForegroundDisabled", text);
        return button;
    }

    /// <summary>
    /// Paints a choice button (an hour of a dial, a direction of a pad) on the toggle's fill and line, lit with the toggle's on
    /// fill and a light blue edge when <paramref name="on"/>; under the pointer its edge turns light blue.
    /// </summary>
    public static void PaintChoice(Button button, bool on)
    {
        string fill = on ? ToggleOnFillKey : ToggleFillKey;
        string text = on ? LitTextKey : ChoiceTextKey;
        button.Paint(Button.BackgroundProperty, fill);
        button.Paint(Button.BorderBrushProperty, on ? ChoiceEdgeKey : ToggleLineKey);
        button.BorderThickness = new Thickness(1);
        button.Paint(Button.ForegroundProperty, text);
        button.SetThemedResource("ButtonBackgroundPointerOver", fill);
        button.SetThemedResource("ButtonBorderBrushPointerOver", ChoiceEdgeKey);
        button.SetThemedResource("ButtonForegroundPointerOver", text);
        button.SetThemedResource("ButtonBackgroundPressed", ToggleOnFillKey);
        button.SetThemedResource("ButtonBorderBrushPressed", ChoiceEdgeKey);
        button.SetThemedResource("ButtonForegroundPressed", LitTextKey);
    }

    /// <summary>Draws <paramref name="control"/>'s text in the monospace font.</summary>
    public static void Mono(TemplatedControl control) =>
        control.Bind(TemplatedControl.FontFamilyProperty, control.GetResourceObservable(QuickCommandStrip.MonoFontKey));

    /// <summary>A verb toggle or segmented control: <paramref name="toggles"/> side by side in one rounded outline.</summary>
    public static Border ToggleStrip(IEnumerable<Button> toggles)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.AddRange(toggles);
        return new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            Margin = new Thickness(11, 4, 11, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = buttons,
        }.Paint(Border.BorderBrushProperty, ToggleLineKey);
    }

    /// <summary>
    /// A box's row: <paramref name="glyph"/>, then <paramref name="label"/> with <paramref name="box"/> under it, then
    /// <paramref name="commandText"/>, the command the box sends, right-aligned in the monospace font.
    /// </summary>
    public static Grid BoxRow(QuickCommandGlyph glyph, string label, Control box, TextBlock commandText)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(11, 4) };
        Viewbox icon = QuickCommandStrip.GlyphIcon(glyph);
        icon.Margin = new Thickness(0, 0, 8, 0);
        grid.Children.Add(icon);
        var name = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = label },
                box,
            },
        };
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        commandText.UseBody();
        commandText.Margin = new Thickness(16, 0, 0, 0);
        commandText.HorizontalAlignment = HorizontalAlignment.Right;
        commandText.VerticalAlignment = VerticalAlignment.Center;
        Mono(commandText);
        Grid.SetColumn(commandText, 2);
        grid.Children.Add(commandText);
        return grid;
    }

    /// <summary>Redraws the glyph of a box row <see cref="BoxRow"/> made, as <paramref name="glyph"/>.</summary>
    public static void SetBoxRowGlyph(Grid boxRow, QuickCommandGlyph glyph)
    {
        Viewbox icon = QuickCommandStrip.GlyphIcon(glyph);
        icon.Margin = new Thickness(0, 0, 8, 0);
        boxRow.Children[0] = icon;
    }

    /// <summary>
    /// A chip showing <paramref name="content"/> in the monospace font, named <paramref name="automationName"/>, sending
    /// <paramref name="command"/> through <paramref name="choose"/> when clicked.
    /// </summary>
    public static Button Chip(string content, string command, string automationName, Func<string, Task> choose)
    {
        Button chip = new Button
        {
            Content = content,
            Height = 24,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
        }
            .UseBody()
            .Paint(Button.BackgroundProperty, ToggleFillKey)
            .Paint(Button.BorderBrushProperty, ChipLineKey);
        chip.Bind(TemplatedControl.FontFamilyProperty, chip.GetResourceObservable(QuickCommandStrip.MonoFontKey));
        MenuCommandText.SetCommand(chip, command);
        AutomationProperties.SetName(chip, automationName);
        chip.Click += async (_, e) =>
        {
            e.Handled = true;
            await choose(command);
        };
        return chip;
    }

    /// <summary>A row's command column: <paramref name="text"/>, faded, right-aligned in the monospace font.</summary>
    public static TextBlock CommandText(string text)
    {
        TextBlock command = new TextBlock
        {
            Text = text,
            Opacity = 0.7,
            Margin = new Thickness(16, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        }.UseBody();
        Mono(command);
        return command;
    }

    /// <summary>A red refusal line under a box reading <paramref name="text"/>, hidden.</summary>
    public static TextBlock Refusal(string text) =>
        new TextBlock()
        {
            Text = text,
            Margin = new Thickness(33, 0, 11, 2),
            IsVisible = false,
        }
            .UseSmall()
            .Paint(TextBlock.ForegroundProperty, RefusalKey);
}

/// <summary>
/// A box that refuses its text inline: while refused, a 2 px red bar laid over the box's bottom edge, the box's own frame
/// kept, and a red reason line to set under it; the box carries <see cref="RefusedClass"/> meanwhile. The box's
/// <see cref="Layoutable.HorizontalAlignment"/> and <see cref="Layoutable.Margin"/> must be final before it is wrapped: the
/// host and the bar copy them once, as the box is wrapped.
/// </summary>
internal sealed class RefusableBox
{
    /// <summary>The style class a box holding text it refuses carries.</summary>
    public const string RefusedClass = "refused";

    private readonly Control _box;

    /// <summary>Wraps <paramref name="box"/>, a text box or a fix box, unrefused.</summary>
    public RefusableBox(Control box)
    {
        _box = box;
        Underline = new Border
        {
            Height = 2,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(box.Margin.Left, 0, box.Margin.Right, box.Margin.Bottom),
            IsHitTestVisible = false,
            IsVisible = false,
        }.Paint(Border.BackgroundProperty, FlyoutPanelParts.RefusalKey);
        Host = new Panel { HorizontalAlignment = box.HorizontalAlignment, Children = { box, Underline } };
        ReasonLine = FlyoutPanelParts.Refusal("");
        ReasonLine.Margin = new Thickness(0, 2, 0, 0);
    }

    /// <summary>The box with its bar over it: what a caller adds to its layout in the box's place.</summary>
    public Control Host { get; }

    /// <summary>The red bar over the box's bottom edge, shown while refused.</summary>
    public Border Underline { get; }

    /// <summary>The red line naming why the box's text is refused, for the caller to set under the box; hidden while not refused.</summary>
    public TextBlock ReasonLine { get; }

    /// <summary>Whether the box's text is refused now.</summary>
    public bool IsRefused => _box.Classes.Contains(RefusedClass);

    /// <summary>Shows <paramref name="refusal"/> as the reason the box's text is refused, or, when null, clears the refusal.</summary>
    public void ShowRefusal(string? refusal)
    {
        bool refused = refusal is not null;
        _box.Classes.Set(RefusedClass, refused);
        Underline.IsVisible = refused;
        ReasonLine.Text = refusal ?? "";
        ReasonLine.IsVisible = refused;
    }
}
