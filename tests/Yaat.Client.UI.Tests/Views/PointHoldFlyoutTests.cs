using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Testing;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The point menu's hold flyout (<see cref="PointHoldFlyout"/>): the command it sends for a fix and for a fix-radial-distance, the
/// course it opens on, what follows the aircraft, and the side its drawing lies on. The aircraft sits on the OAK VOR unless a test
/// moves it.
/// </summary>
public class PointHoldFlyoutTests
{
    private const string Frd = "OAK106035";

    public PointHoldFlyoutTests() => TestVnasData.EnsureInitialized();

    [AvaloniaTheory]
    [InlineData("SUNOL")]
    [InlineData(Frd)]
    public void SendRow_SendsTheHoldAtThePoint_OnTheCourseFromTheAircraft(string point)
    {
        var host = new RecordingMenuHost("") { PointDescription = point };
        FakeMenuAircraft aircraft = FixValueFlyoutHarness.Routed();
        PointHoldFlyoutPanel panel = Open(aircraft, host);

        string course = HoldFlyout.Three(HoldFlyout.DefaultCourse(aircraft, point)!.Value);
        Assert.Equal(course, panel.CourseBox.Text);
        FixValueFlyoutHarness.Click(panel.SendRow);

        string expected = $"HOLDP {point} {course} 1M R";
        Assert.Equal([(FixValueFlyoutHarness.Callsign, expected, FixValueFlyoutHarness.Initials)], host.Sent);
        Assert.Equal(point, Parsed(expected).FixName);
    }

    [AvaloniaFact]
    public void PickedCourseLegAndTurns_AreSent_AndTheDrawingFollows()
    {
        var host = new RecordingMenuHost("") { PointDescription = Frd };
        PointHoldFlyoutPanel panel = Open(FixValueFlyoutHarness.Routed(), host);
        panel.CourseBox.Text = "90";
        HoldRacetrack before = Assert.NotNull(panel.Sketch.Racetrack);

        FixValueFlyoutHarness.Click(panel.LegChip(HoldLeg.TenMiles));
        HoldRacetrack longer = Assert.NotNull(panel.Sketch.Racetrack);
        FixValueFlyoutHarness.Click(panel.TurnsToggle(HoldTurns.Left));
        HoldRacetrack left = Assert.NotNull(panel.Sketch.Racetrack);
        panel.CourseBox.Text = "180";

        Assert.True(Length(longer) > (1.5 * Length(before)));
        Assert.Equal(-Cross(longer), Cross(left), 6);
        Assert.NotEqual(left.Inbound, Assert.NotNull(panel.Sketch.Racetrack).Inbound);
        Assert.Equal("HOLDP OAK106035 180 10 L", panel.Command);
        PressEnter(panel);
        Assert.Equal("HOLDP OAK106035 180 10 L", Assert.Single(host.Sent).Command);
    }

    /// <summary>Right turns put the pattern on the right of the inbound leg and left turns on its left, whatever the course.</summary>
    [Fact]
    public void Racetrack_LiesOnTheSideOfItsTurns_AtEveryCourse()
    {
        var size = new Size(HoldSketch.SketchWidth, HoldSketch.SketchHeight);
        foreach (HoldLeg leg in Enum.GetValues<HoldLeg>())
        {
            for (int course = 1; course <= 360; course++)
            {
                var right = HoldRacetrack.Create(course, leg, HoldTurns.Right, size);
                var left = HoldRacetrack.Create(course, leg, HoldTurns.Left, size);

                // With y down, the cross product is positive for what lies to the right of the way flown.
                Assert.Equal(1, Cross(right), 6);
                Assert.Equal(-1, Cross(left), 6);
                Assert.Equal(course % 360, Bearing(right.Fix - right.InboundStart), 6);
                Assert.Equal(course % 360, Bearing(left.OutboundStart - left.OutboundEnd), 6);
                AssertInside(right, size);
                AssertInside(left, size);
            }
        }
    }

    /// <summary>A point further down the live route takes the leg into it, even with the aircraft over the point.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void StartCourse_PointDownTheRoute_IsTheRouteLeg(bool overThePoint)
    {
        FakeMenuAircraft aircraft = FixValueFlyoutHarness.Routed() with { NavigationRoute = ["SUNOL", Frd], TrueTrack = 10 };
        aircraft = overThePoint ? aircraft with { Position = Position(Frd) } : aircraft;

        Assert.Equal(HoldFlyout.MagneticCourse(Position("SUNOL"), Frd), PointHoldFlyout.StartCourse(aircraft, Frd));
    }

    /// <summary>Over the point there is no course from the aircraft to it, so the hold opens on the track flown.</summary>
    [AvaloniaTheory]
    [InlineData("SUNOL")]
    [InlineData(Frd)]
    public void StartCourse_OverThePoint_IsTheAircraftsTrack(string point)
    {
        LatLon position = Position(point);
        FakeMenuAircraft aircraft = FixValueFlyoutHarness.Routed() with { Position = position, TrueTrack = 100, HeadingDegrees = 60 };

        int expected = HeadingFlyout.WholeHeading(100 - MagneticDeclination.GetDeclination(position));
        Assert.Equal(expected, PointHoldFlyout.StartCourse(aircraft, point));
    }

    /// <summary>The course and the legs follow the aircraft on each beat until the user sets them.</summary>
    [AvaloniaFact]
    public void LiveTick_MovesTheCourseAndTheLegs_UntilTheUserSetsThem()
    {
        AircraftModel aircraft = FixValueFlyoutHarness.RoutedModel();
        aircraft.Altitude = 14000;
        PointHoldFlyoutPanel panel = Open(aircraft, new RecordingMenuHost("") { PointDescription = Frd });
        string? opened = panel.CourseBox.Text;
        Assert.Equal(HoldLeg.OneMinute, panel.Leg);

        aircraft.Position = Position("SFO");
        aircraft.Altitude = 14100;
        panel.Refresh();
        Assert.NotEqual(opened, panel.CourseBox.Text);
        Assert.Equal($"HOLDP {Frd} {panel.CourseBox.Text} 1.5M R", panel.Command);

        panel.CourseBox.Text = "184";
        FixValueFlyoutHarness.Click(panel.LegChip(HoldLeg.FiveMiles));
        aircraft.Position = FixValueFlyoutHarness.OakVor();
        panel.Refresh();
        Assert.Equal($"HOLDP {Frd} 184 5 R", panel.Command);
    }

    [AvaloniaTheory]
    [InlineData("0")]
    [InlineData("361")]
    [InlineData("abc")]
    public void CourseBox_NoCourse_SendsNothingAndSaysSo(string text)
    {
        var host = new RecordingMenuHost("") { PointDescription = Frd };
        PointHoldFlyoutPanel panel = Open(FixValueFlyoutHarness.Routed(), host);

        panel.CourseBox.Text = text;
        PressEnter(panel);

        Assert.Null(panel.Command);
        Assert.False(panel.SendRow.IsEnabled);
        Assert.Equal(HoldFlyout.InvalidCourse, panel.SideText);
        Assert.Empty(host.Sent);
    }

    /// <summary>An emptied box sends the start course, as Hold at fix… does, and stays empty while the user is about to type.</summary>
    [AvaloniaFact]
    public void CourseBox_Emptied_SendsTheStartCourse()
    {
        FakeMenuAircraft aircraft = FixValueFlyoutHarness.Routed();
        PointHoldFlyoutPanel panel = Open(aircraft, new RecordingMenuHost("") { PointDescription = Frd });

        panel.CourseBox.Text = "";
        panel.Refresh();

        Assert.Equal("", panel.CourseBox.Text);
        Assert.Equal($"HOLDP {Frd} {HoldFlyout.Three(HoldFlyout.DefaultCourse(aircraft, Frd)!.Value)} 1M R", panel.Command);
    }

    [AvaloniaFact]
    public void CourseBox_CaretPlaced_TheCourseStaysAsShown()
    {
        AircraftModel aircraft = AircraftOnCourse(286);
        PointHoldFlyoutPanel panel = Open(aircraft, new RecordingMenuHost("") { PointDescription = Frd });
        Assert.Equal("286", panel.CourseBox.Text);

        panel.CourseBox.SelectionStart = 3;
        panel.CourseBox.SelectionEnd = 3;
        panel.CourseBox.CaretIndex = 3;
        aircraft.Position = OnCourse(287, 10);
        panel.Refresh();

        Assert.Equal("286", panel.CourseBox.Text);
        Assert.Equal((3, 3, 3), (panel.CourseBox.CaretIndex, panel.CourseBox.SelectionStart, panel.CourseBox.SelectionEnd));
    }

    /// <summary>After the first touch the course shown, drawn and sent stay one value, past the point included.</summary>
    [AvaloniaTheory]
    [InlineData("turns")]
    [InlineData("legs")]
    [InlineData("key")]
    [InlineData("click")]
    public void Touched_TheCourseShownDrawnAndSentStays(string touch)
    {
        AircraftModel aircraft = AircraftOnCourse(90);
        PointHoldFlyoutPanel panel = Open(aircraft, new RecordingMenuHost("") { PointDescription = Frd });
        Vector drawn = Assert.NotNull(panel.Sketch.Racetrack).Inbound;

        Touch(panel, touch);
        aircraft.Position = OnCourse(270, 1);
        panel.Refresh();

        string turns = (touch == "turns") ? "L" : "R";
        string leg = (touch == "legs") ? "10" : "1M";
        Assert.Equal("090", panel.CourseBox.Text);
        Assert.Equal($"HOLDP {Frd} 090 {leg} {turns}", panel.Command);
        Vector after = Assert.NotNull(panel.Sketch.Racetrack).Inbound;
        Assert.Equal(drawn.X, after.X, 6);
        Assert.Equal(drawn.Y, after.Y, 6);

        panel.CourseBox.Text = "";
        panel.Refresh();
        Assert.Equal($"HOLDP {Frd} 090 {leg} {turns}", panel.Command);
    }

    [AvaloniaFact]
    public void Reset_AfterATouch_TheCourseFollowsAgain()
    {
        AircraftModel aircraft = AircraftOnCourse(90);
        PointHoldFlyoutPanel panel = Open(aircraft, new RecordingMenuHost("") { PointDescription = Frd });
        FixValueFlyoutHarness.Click(panel.TurnsToggle(HoldTurns.Left));

        panel.Reset();
        aircraft.Position = OnCourse(270, 1);
        panel.Refresh();

        Assert.Equal("270", panel.CourseBox.Text);
    }

    /// <summary>The focus and selection the flyout makes itself on opening are no touch of the user's.</summary>
    [AvaloniaFact]
    public void OpenedInAWindow_AndUntouched_TheCourseFollows()
    {
        AircraftModel aircraft = AircraftOnCourse(90);
        MenuItem entry = Entry(aircraft, new RecordingMenuHost("") { PointDescription = Frd });
        var window = new Window { Width = 900, Height = 700 };
        window.Show();
        var menu = new ContextMenu { Items = { entry } };
        try
        {
            menu.Open(window);
            Dispatcher.UIThread.RunJobs();
            PointHoldFlyoutPanel panel = Panel(entry);
            Dispatcher.UIThread.RunJobs();
            Assert.True(panel.CourseBox.IsFocused, "premise: the opening focuses the course box");

            aircraft.Position = OnCourse(270, 1);
            panel.Refresh();

            Assert.Equal("270", panel.CourseBox.Text);
        }
        finally
        {
            menu.Close();
            window.Close();
        }
    }

    /// <summary>Focus leaving the box, as when the pointer crosses a row of the parent menu, is no touch of the user's.</summary>
    [AvaloniaFact]
    public void FocusTakenFromTheBox_Untouched_TheCourseStillFollows()
    {
        AircraftModel aircraft = AircraftOnCourse(90);
        MenuItem entry = Entry(aircraft, new RecordingMenuHost("") { PointDescription = Frd });
        var window = new Window { Width = 900, Height = 700 };
        window.Show();
        var menu = new ContextMenu { Items = { entry } };
        try
        {
            menu.Open(window);
            Dispatcher.UIThread.RunJobs();
            PointHoldFlyoutPanel panel = Panel(entry);
            Dispatcher.UIThread.RunJobs();
            Assert.True(panel.CourseBox.IsFocused, "premise: the opening focuses the course box");

            Assert.True(panel.SendRow.Focus(), "premise: the send row takes the focus");
            Dispatcher.UIThread.RunJobs();
            Assert.False(panel.CourseBox.IsFocused);
            aircraft.Position = OnCourse(270, 1);
            panel.Refresh();

            Assert.Equal("270", panel.CourseBox.Text);
            Assert.Equal($"HOLDP {Frd} 270 1M R", panel.Command);

            Assert.True(panel.CourseBox.Focus(), "premise: the box takes the focus back");
            Dispatcher.UIThread.RunJobs();
            aircraft.Position = OnCourse(180, 5);
            panel.Refresh();

            Assert.Equal("180", panel.CourseBox.Text);
        }
        finally
        {
            menu.Close();
            window.Close();
        }
    }

    /// <summary>The legs stand a turn's diameter apart; a distance leg ends that far from the fix, a timed one is flown out in full.</summary>
    [Theory]
    [InlineData(HoldLeg.OneMinute, 4.5)]
    [InlineData(HoldLeg.OneAndHalfMinutes, 6.75)]
    [InlineData(HoldLeg.FiveMiles, 3.63)]
    [InlineData(HoldLeg.TenMiles, 9.39)]
    public void Racetrack_IsThePatternFlown(HoldLeg leg, double straightNm)
    {
        var track = HoldRacetrack.Create(90, leg, HoldTurns.Right, new Size(HoldSketch.SketchWidth, HoldSketch.SketchHeight));

        Assert.Equal(3.44, ((Vector)(track.OutboundStart - track.Fix)).Length / HoldRacetrack.PixelsPerNm, 2);
        Assert.Equal(straightNm, Length(track) / HoldRacetrack.PixelsPerNm, 2);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Racetrack_ADistanceLegShorterThanTheWidth_HasNoStraight(double legNm) => Assert.Equal(0, HoldRacetrack.DistanceStraightNm(legNm));

    [AvaloniaFact]
    public void Racetrack_FiveMiles_IsShorterThanOneMinute()
    {
        var size = new Size(HoldSketch.SketchWidth, HoldSketch.SketchHeight);

        Assert.True(
            Length(HoldRacetrack.Create(90, HoldLeg.FiveMiles, HoldTurns.Right, size))
                < Length(HoldRacetrack.Create(90, HoldLeg.OneMinute, HoldTurns.Right, size))
        );
    }

    /// <summary>With no declination for the point there is no true course to draw or to hold on.</summary>
    [AvaloniaFact]
    public void PointNotResolved_DrawsNoPatternAndSendsNothing()
    {
        var host = new RecordingMenuHost("") { PointDescription = "ZZQQX" };
        PointHoldFlyoutPanel panel = Open(FixValueFlyoutHarness.Routed(), host);

        panel.CourseBox.Text = "286";
        PressEnter(panel);

        object? drawn = panel.Sketch.Racetrack;
        Assert.Null(drawn);
        Assert.False(panel.SendRow.IsEnabled);
        Assert.Null(panel.Command);
        Assert.Empty(host.Sent);
    }

    private static void Touch(PointHoldFlyoutPanel panel, string touch)
    {
        switch (touch)
        {
            case "turns":
                FixValueFlyoutHarness.Click(panel.TurnsToggle(HoldTurns.Left));
                break;
            case "legs":
                FixValueFlyoutHarness.Click(panel.LegChip(HoldLeg.TenMiles));
                break;
            case "key":
                panel.CourseBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left });
                break;
            default:
                var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
                var pressed = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
                panel.CourseBox.RaiseEvent(new PointerPressedEventArgs(panel.CourseBox, pointer, panel, default, 0, pressed, KeyModifiers.None));
                break;
        }
    }

    /// <summary>Where an aircraft is whose course to the fix-radial-distance is <paramref name="course"/> magnetic.</summary>
    private static LatLon OnCourse(int course, double distanceNm)
    {
        LatLon point = Position(Frd);
        double declination = NavigationDatabase.Instance.GetPublishedCourseDeclination(Frd, null, string.Empty, point);
        return GeoMath.ProjectPoint(point, new TrueHeading(course + declination + 180), distanceNm);
    }

    private static AircraftModel AircraftOnCourse(int course)
    {
        AircraftModel aircraft = FixValueFlyoutHarness.RoutedModel();
        aircraft.Position = OnCourse(course, 10);
        return aircraft;
    }

    private static PointHoldFlyoutPanel Open(IMenuAircraft aircraft, RecordingMenuHost host)
    {
        MenuItem entry = Entry(aircraft, host);
        return Panel(entry);
    }

    private static MenuItem Entry(IMenuAircraft aircraft, RecordingMenuHost host)
    {
        var point = new MenuPoint(new LatLon(37.6, -121.9), null, null, [], null);
        MenuContext context = FixValueFlyoutHarness.Context() with { Click = new MenuClick(FixValueFlyoutHarness.Callsign, null, point, []) };
        return Assert.IsType<MenuItem>(MenuCatalog.Get(MenuIds.PointHoldPattern).Build(aircraft, context, host));
    }

    private static PointHoldFlyoutPanel Panel(MenuItem entry)
    {
        entry.IsSubMenuOpen = true;
        PointHoldFlyoutHost holder = Assert.IsType<PointHoldFlyoutHost>(Assert.Single(entry.Items.OfType<MenuItem>()).Header);
        return Assert.IsType<PointHoldFlyoutPanel>(holder.Child);
    }

    private static HoldingPatternCommand Parsed(string text)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(text);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        return Assert.IsType<HoldingPatternCommand>(parsed.Value);
    }

    private static LatLon Position(string point) => Assert.IsType<LatLon>(FixList.Position(point));

    private static void PressEnter(PointHoldFlyoutPanel panel) =>
        panel.CourseBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });

    private static double Length(HoldRacetrack track) => ((Vector)(track.Fix - track.InboundStart)).Length;

    private static double Cross(HoldRacetrack track) => (track.Inbound.X * track.HoldingSide.Y) - (track.Inbound.Y * track.HoldingSide.X);

    private static double Bearing(Vector way) => ((Math.Atan2(way.X, -way.Y) * 180 / Math.PI) + 360 + 1e-9) % 360;

    /// <summary>The whole pattern, its two turns included, lies inside the drawing.</summary>
    private static void AssertInside(HoldRacetrack track, Size size)
    {
        double radius = HoldRacetrack.TurnWidthNm * HoldRacetrack.PixelsPerNm / 2;
        Rect area = new Rect(size).Deflate(radius);
        Vector half = track.HoldingSide * radius;
        Assert.True(area.Contains(track.Fix + half), $"{track} leaves the drawing");
        Assert.True(area.Contains(track.InboundStart + half), $"{track} leaves the drawing");
    }
}
