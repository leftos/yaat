using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Yaat.Sim;

namespace Yaat.Client.ContextMenus;

/// <summary>
/// The point menu's Hold at {point}… (<c>HOLDP</c>): a flyout for the one point clicked, so with no fix box and no fix list, that
/// shows the holding pattern before it is sent. The course, legs and turns start and read as those of Hold at fix…
/// (<see cref="HoldFlyout"/>).
/// </summary>
public static class PointHoldFlyout
{
    /// <summary>The flyout's title.</summary>
    public const string Title = "Hold at point";

    /// <summary>The Inbound course box's name, by which a test or UI Automation finds it.</summary>
    public const string CourseBoxName = "PointHoldCourseBox";

    /// <summary>
    /// How near the point, in nm, the aircraft counts as over it. A fix-radial-distance names whole miles, so nearer than half a
    /// mile the course from the aircraft to the named point says nothing about how it is flying.
    /// </summary>
    public const double OverPointNm = 0.5;

    /// <summary>The item naming the point as the host does and holding the flyout; null where the host has no name for the point.</summary>
    internal static MenuItem? Build(IMenuAircraft aircraft, MenuPoint point, MenuContext context, IMenuHost host)
    {
        if (host.DescribePoint(point.Position) is not { } name)
        {
            return null;
        }

        var entry = new MenuItem { Header = $"Hold at {name}…" };
        PanelFlyoutContent.Attach(entry, new PointHoldFlyoutHost(), context, host, (choose, _) => new PointHoldFlyoutPanel(name, aircraft, choose));
        return entry;
    }

    /// <summary>
    /// The course the flyout opens on, magnetic, 001 to 360: Hold at fix…'s (<see cref="HoldFlyout.DefaultCourse"/>), but the
    /// aircraft's own track while it is over the point with no route leg into it. Null when the point has no position.
    /// </summary>
    public static int? StartCourse(IMenuAircraft aircraft, string point)
    {
        if (HoldFlyout.PointAndDeclination(point) is not { } at)
        {
            return null;
        }

        bool isOver = GeoMath.DistanceNm(aircraft.Position, at.Position) < OverPointNm;
        return (isOver && (HoldFlyout.RouteLegStart(aircraft, point) is null))
            ? HeadingFlyout.WholeHeading(new TrueHeading(aircraft.TrueTrack).ToMagnetic(at.Declination).Degrees)
            : HoldFlyout.DefaultCourse(aircraft, point);
    }
}

/// <summary>The point hold flyout's menu row header, which holds the <see cref="PointHoldFlyoutPanel"/> once the flyout first opens.</summary>
public sealed class PointHoldFlyoutHost() : FlyoutPanelHost("hold at point flyout", "point-hold-flyout-panel");

/// <summary>
/// The point hold flyout's panel: the title with the altitude that picks the legs, the point, the Inbound course box with the
/// direction of holding beside it, the Legs and Turns toggles, the drawing (<see cref="HoldSketch"/>), the caption and the row that
/// sends. The course follows the aircraft until the user first touches the panel, the legs its altitude until a leg is picked.
/// </summary>
public sealed class PointHoldFlyoutPanel : StackPanel, IFlyoutPanel
{
    private const double LabelWidth = 62;

    private readonly string _point;
    private readonly IMenuAircraft _aircraft;
    private readonly Func<string, Task> _choose;
    private readonly List<ToggleButton> _legToggles = [];
    private readonly List<ToggleButton> _turnToggles = [];
    private readonly TextBlock _now = new TextBlock().Paint(TextBlock.ForegroundProperty, FlyoutPanelParts.TitleKey).UseSmall();
    private readonly TextBlock _side = new() { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _command = FlyoutPanelParts.CommandText("");
    private bool _followingCourse;
    private bool _writingBox;
    private int? _startCourse;

    internal PointHoldFlyoutPanel(string point, IMenuAircraft aircraft, Func<string, Task> choose)
    {
        _point = point;
        _aircraft = aircraft;
        _choose = choose;
        MaxWidth = MenuCommandRow.RowMaxWidth;
        AddToggles();
        CourseBox = BuildCourseBox();
        SendRow = BuildSendRow();
        Children.Add(FlyoutPanelParts.TitleLine(new TextBlock { Text = PointHoldFlyout.Title, FontWeight = FontWeight.SemiBold }, _now));
        Children.Add(Form());
        Children.Add(Sketch);
        Children.Add(Caption);
        Children.Add(FlyoutPanelParts.SeparatorLine());
        Children.Add(SendRow);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, _) => Touch(), RoutingStrategies.Tunnel, handledEventsToo: true);
        Reset();
        Refresh();
    }

    /// <summary>The Inbound course box, opening on the start course; empty reads as the start course last shown.</summary>
    public TextBox CourseBox { get; }

    /// <summary>The drawing of the pattern as the course, legs and turns make it.</summary>
    public HoldSketch Sketch { get; } = new() { Margin = new Thickness(11, 5) };

    /// <summary>What the row sends, as a controller says it; at least two lines high, so the send row stays put as the words change.</summary>
    public TextBlock Caption { get; } =
        new TextBlock
        {
            Margin = new Thickness(11, 2),
            MaxWidth = HoldSketch.SketchWidth,
            MinHeight = 34,
            HorizontalAlignment = HorizontalAlignment.Left,
            TextWrapping = TextWrapping.Wrap,
        }.UseSmall();

    /// <summary>The row that sends the hold; disabled while there is no course, or no declination to fly it by.</summary>
    public Button SendRow { get; }

    /// <summary>The direction of holding (and at a VOR the radial), or why the course is refused.</summary>
    public string SideText => _side.Text ?? "";

    /// <summary>The leg the command carries now.</summary>
    public HoldLeg Leg { get; private set; }

    /// <summary>Whether a leg was picked since the flyout opened; until then it follows the altitude standard.</summary>
    public bool LegPicked { get; private set; }

    /// <summary>The turns the command carries now.</summary>
    public HoldTurns Turns { get; private set; }

    /// <summary>The command the row sends now; null while there is no course or no declination for the point.</summary>
    public string? Command => ((Course is { } course) && (Declination is not null)) ? HoldFlyout.PatternCommand(_point, course, Leg, Turns) : null;

    private int? Course => string.IsNullOrWhiteSpace(CourseBox.Text) ? _startCourse : FixValueFlyout.ParseHeading(CourseBox.Text);

    private double? Declination => HoldFlyout.PointAndDeclination(_point)?.Declination;

    Control IFlyoutPanel.View => this;

    void IFlyoutPanel.Reset() => Reset();

    void IFlyoutPanel.Refresh() => Refresh();

    void IFlyoutPanel.FocusOpeningLater(Func<bool> isOpen) => FlyoutPanelParts.FocusLater(CourseBox, isOpen, () => WriteBox(CourseBox.SelectAll));

    /// <summary>The toggle of <paramref name="leg"/>.</summary>
    public ToggleButton LegChip(HoldLeg leg) => _legToggles[(int)leg];

    /// <summary>The toggle of <paramref name="turns"/>.</summary>
    public ToggleButton TurnsToggle(HoldTurns turns) => _turnToggles[(int)turns];

    /// <summary>Puts the flyout back as it opens: the start course, the standard leg, right turns.</summary>
    public void Reset()
    {
        LegPicked = false;
        ApplyLeg(HoldFlyout.StandardLeg(_aircraft));
        ApplyTurns(HoldTurns.Right);
        _followingCourse = true;
        FollowCourse();
        Show();
    }

    /// <summary>Follows the aircraft: the title, the start course while untouched and the standard leg while none was picked.</summary>
    public void Refresh()
    {
        _now.Text = NowText();
        if (!LegPicked)
        {
            ApplyLeg(HoldFlyout.StandardLeg(_aircraft));
        }

        if (_followingCourse)
        {
            FollowCourse();
        }

        Show();
    }

    /// <summary>The altitude the standard leg is read from, the assigned one first, and the flight rules: <c>11,000 ft · IFR</c>.</summary>
    private string NowText()
    {
        string altitude = AltitudeFlyout.PresentText(_aircraft.AssignedAltitude ?? _aircraft.AltitudeFeet);
        string unit = altitude.StartsWith("FL", StringComparison.Ordinal) ? "" : " ft";
        return string.IsNullOrEmpty(_aircraft.FlightRules) ? $"{altitude}{unit}" : $"{altitude}{unit} · {_aircraft.FlightRules}";
    }

    private void AddToggles()
    {
        foreach (HoldLeg leg in Enum.GetValues<HoldLeg>())
        {
            _legToggles.Add(FlyoutPanelParts.VerbToggle(HoldFlyout.LegLabel(leg), "", leg == HoldLeg.OneMinute, () => PickLeg(leg)));
        }

        foreach (HoldTurns turns in Enum.GetValues<HoldTurns>())
        {
            _turnToggles.Add(FlyoutPanelParts.VerbToggle(HoldFlyout.TurnsLabel(turns), "", turns == HoldTurns.Right, () => PickTurns(turns)));
        }
    }

    private TextBox BuildCourseBox()
    {
        var box = new TextBox
        {
            Name = PointHoldFlyout.CourseBoxName,
            Width = 64,
            MaxLength = 3,
            // Losing the focus, as to a row of the parent menu under the pointer, would otherwise read as the user's touch.
            ClearSelectionOnLostFocus = false,
        };
        AutomationProperties.SetName(box, "Inbound course");
        TakeoffFlyout.KeepClicksInside(box);
        box.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                Touch();
                Show();
            }
            else if (
                (e.Property == TextBox.CaretIndexProperty)
                || (e.Property == TextBox.SelectionStartProperty)
                || (e.Property == TextBox.SelectionEndProperty)
            )
            {
                Touch();
            }
        };
        return box;
    }

    private Button BuildSendRow()
    {
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        line.Children.Add(new TextBlock { Text = $"Hold at {_point}", VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(_command, 1);
        line.Children.Add(_command);
        var row = new Button
        {
            Content = line,
            Margin = new Thickness(4, 0, 4, 2),
            Padding = new Thickness(7, 5),
            CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        FlyoutPanelParts.PaintChoice(row, on: true);
        row.Click += async (_, e) =>
        {
            e.Handled = true;
            await SendAsync();
        };
        return row;
    }

    /// <summary>The labelled lines above the drawing, the labels in one column.</summary>
    private Grid Form()
    {
        var form = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"),
            Margin = new Thickness(11, 2),
        };
        var course = new StackPanel { Orientation = Orientation.Horizontal, Children = { CourseBox, _side } };
        AddLine(form, 0, "Point", new TextBlock { Text = _point, FontWeight = FontWeight.SemiBold });
        AddLine(form, 1, "Inbound course", course);
        AddLine(form, 2, "Legs", FlyoutPanelParts.ToggleStrip(_legToggles));
        AddLine(form, 3, "Turns", FlyoutPanelParts.ToggleStrip(_turnToggles));
        return form;
    }

    private static void AddLine(Grid form, int row, string label, Control value)
    {
        TextBlock name = new TextBlock
        {
            Text = label,
            Width = LabelWidth,
            Margin = new Thickness(0, 0, 6, 0),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        }
            .UseSmall()
            .Paint(TextBlock.ForegroundProperty, FlyoutPanelParts.TitleKey);
        value.Margin = new Thickness(0, 3);
        value.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetRow(name, row);
        Grid.SetRow(value, row);
        Grid.SetColumn(value, 1);
        form.Children.Add(name);
        form.Children.Add(value);
    }

    /// <summary>Writes the start course in the box, which stays selected, so the first key still replaces it.</summary>
    private void FollowCourse()
    {
        _startCourse = PointHoldFlyout.StartCourse(_aircraft, _point);
        string text = (_startCourse is { } course) ? HoldFlyout.Three(course) : "";
        if (CourseBox.Text != text)
        {
            WriteBox(() =>
            {
                CourseBox.Text = text;
                CourseBox.SelectAll();
            });
        }
    }

    /// <summary>Changes the box as the flyout's own doing, which is no touch of the user's.</summary>
    private void WriteBox(Action write)
    {
        _writingBox = true;
        try
        {
            write();
        }
        finally
        {
            _writingBox = false;
        }
    }

    /// <summary>From the user's first touch the course stays as shown, so what is read is what is sent.</summary>
    private void Touch()
    {
        if (!_writingBox)
        {
            _followingCourse = false;
        }
    }

    private void PickLeg(HoldLeg leg)
    {
        Touch();
        LegPicked = true;
        ApplyLeg(leg);
        Show();
    }

    private void PickTurns(HoldTurns turns)
    {
        Touch();
        ApplyTurns(turns);
        Show();
    }

    private void ApplyLeg(HoldLeg leg)
    {
        Leg = leg;
        foreach (HoldLeg each in Enum.GetValues<HoldLeg>())
        {
            LegChip(each).IsChecked = (each == leg);
        }
    }

    private void ApplyTurns(HoldTurns turns)
    {
        Turns = turns;
        foreach (HoldTurns each in Enum.GetValues<HoldTurns>())
        {
            TurnsToggle(each).IsChecked = (each == turns);
        }
    }

    /// <summary>Shows the hold the form makes now; with no course the drawing keeps the last one and the line beside the box says why.</summary>
    private void Show()
    {
        CourseBox.PlaceholderText = (_startCourse is { } shown) ? HoldFlyout.Three(shown) : "";
        if (Course is { } course)
        {
            ShowPattern(course);
        }
        else
        {
            _side.Text = string.IsNullOrWhiteSpace(CourseBox.Text) ? HoldFlyout.CourseRequired : HoldFlyout.InvalidCourse;
            Caption.Text = "";
        }

        PaintSide(isRefusal: Course is null);
        ShowSendRow();
    }

    private void ShowPattern(int course)
    {
        bool sayLeg = LegPicked || (Leg != HoldFlyout.StandardLeg(_aircraft));
        _side.Text = HoldFlyout.SideText(_point, course);
        Caption.Text = HoldFlyout.PatternCaption(_point, course, sayLeg ? HoldFlyout.LegWords(Leg) : null, Turns);
        if (Declination is { } declination)
        {
            Sketch.Show(_point, course, declination, Leg, Turns);
        }
        else
        {
            Sketch.Clear();
        }
    }

    private void ShowSendRow()
    {
        string? command = Command;
        _command.Text = command ?? $"HOLDP {TakeoffFlyout.Unfilled}";
        SendRow.IsEnabled = command is not null;
        MenuCommandText.SetCommand(SendRow, command);
        AutomationProperties.SetName(SendRow, $"Hold at {_point} — {_command.Text}");
    }

    /// <summary>The line beside the course box in the refusal red, or in the panel's own text color.</summary>
    private void PaintSide(bool isRefusal)
    {
        if (isRefusal)
        {
            _side.Paint(TextBlock.ForegroundProperty, FlyoutPanelParts.RefusalKey);
        }
        else
        {
            _side.Unpaint(TextBlock.ForegroundProperty);
        }
    }

    private async void OnKey(object? sender, KeyEventArgs e)
    {
        if (!ReferenceEquals(e.Source, CourseBox) && !CourseBox.IsKeyboardFocusWithin)
        {
            return;
        }

        Touch();
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await SendAsync();
        }
    }

    private Task SendAsync() => (Command is { } command) ? _choose(command) : Task.CompletedTask;
}
