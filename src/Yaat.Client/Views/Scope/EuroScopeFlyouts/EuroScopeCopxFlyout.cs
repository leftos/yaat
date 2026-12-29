using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Threading;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Theming;
using Yaat.Sim;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.Views.Scope.EuroScopeFlyouts;

/// <summary>
/// The EuroScope tag's "COPX point" list, in EuroScope's own look: a row for each fix ahead and the procedure giving it
/// (<see cref="EuroScopeCopxList"/>), next fix first, then the destination, then <see cref="EnterName"/> for any other fix.
/// A row sends the aircraft direct to its fix and closes the list: with <c>DCTF</c>, since every fix listed is the aircraft's
/// own and the programmed-fix check of <c>DCT</c> could only refuse it wrongly. A typed name goes with <c>DCT</c>.
/// </summary>
internal static class EuroScopeCopxFlyout
{
    /// <summary>The list's title.</summary>
    public const string Title = "COPX point";

    /// <summary>The last row, which opens a box for a fix typed by name.</summary>
    public const string EnterName = "Enter name";

    /// <summary>The list for <paramref name="aircraft"/>, unopened.</summary>
    /// <param name="anchor">The control whose pointer position the list opens at.</param>
    /// <param name="aircraft">The aircraft the rows command.</param>
    /// <param name="host">What the rows send through, and the clock the open list follows the aircraft on.</param>
    /// <param name="openEntry">Opens the typed-name popup in the list's place.</param>
    public static Popup Build(Control anchor, AircraftModel aircraft, IMenuHost host, Action<Popup> openEntry) =>
        new CopxListPopup(anchor, aircraft, host, openEntry).Popup;

    /// <summary>The typed-name popup: Enter or OK sends the aircraft direct to what is typed; a blank box sends nothing.</summary>
    public static Popup BuildEntry(Control anchor, AircraftModel aircraft, IMenuHost host)
    {
        Popup popup = TextEntryPopup.Build(
            anchor,
            title: $"{Title} — {aircraft.Callsign}",
            subtitle: null,
            initialText: "",
            watermark: EnterName,
            presets: [],
            extraActions: [],
            showClear: true,
            onSubmit: value =>
                string.IsNullOrWhiteSpace(value)
                    ? Task.CompletedTask
                    : host.SendAsync(aircraft.Callsign, $"DCT {value.Trim()}", host.Session.Initials)
        );
        ThemePin.RadarMenu(popup);
        return popup;
    }
}

/// <summary>One row of the COPX list: a fix the aircraft can be sent direct to, and what gives it.</summary>
/// <param name="Fix">The fix, or the destination airport.</param>
/// <param name="Source">The STAR, SID, airway or approach the fix is on, else <see cref="EuroScopeCopxList.Direct"/>.</param>
internal sealed record CopxRow(string Fix, string Source)
{
    /// <summary>The row's text, its fix padded to five characters so the dashes line up.</summary>
    public string Text => $"{Fix, -5} - {Source}";
}

/// <summary>
/// What the COPX list holds: the fixes ahead (<see cref="FixList.RemainingRoute"/>), each with the procedure the filed route or
/// the expected approach gives it by, then the destination.
/// </summary>
internal static class EuroScopeCopxList
{
    /// <summary>The source of a fix no procedure gives, and of the destination.</summary>
    public const string Direct = "direct";

    /// <summary>The list for <paramref name="aircraft"/> now; without the navigation data, the flown fixes and the destination.</summary>
    public static List<CopxRow> Rows(IMenuAircraft aircraft, NavigationDatabase? navDb)
    {
        Dictionary<string, string> sources = (navDb is null) ? [] : Sources(aircraft, navDb);
        List<CopxRow> rows = [.. FixList.RemainingRoute(aircraft, navDb).Select(fix => new CopxRow(fix, sources.GetValueOrDefault(fix, Direct)))];
        if (!string.IsNullOrWhiteSpace(aircraft.Destination))
        {
            string destination = DestinationFix(aircraft.Destination, navDb);
            rows.RemoveAll(row => string.Equals(row.Fix, destination, StringComparison.OrdinalIgnoreCase));
            rows.Add(new CopxRow(destination, Direct));
        }

        return rows;
    }

    // A destination filed by an FAA id a navaid shares (SFO) is named by its ICAO id, or the direct would go to the navaid.
    private static string DestinationFix(string destination, NavigationDatabase? navDb) =>
        (navDb?.GetNavaidCapability(destination) is null) ? destination : MetarParser.ToIcao(destination);

    // The procedure of each fix one gives: the first of STAR, SID, airway and approach, and the first filed of two alike.
    private static Dictionary<string, string> Sources(IMenuAircraft aircraft, NavigationDatabase navDb)
    {
        var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        CifpApproachProcedure? approach = FixList.ExpectedApproach(aircraft, navDb);
        string route = FixList.WithoutDirects(aircraft.Route);
        string[] tokens = [.. route.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(token => !double.TryParse(Name(token), out _))];

        AddEach(sources, tokens, i => Star(tokens, i, navDb));
        if ((approach is not null) && (FixList.FiledStar(route, navDb) is { } filedStar))
        {
            Add(sources, filedStar.Id, FixList.StarBranch(aircraft.Destination, filedStar.Id, approach.Runway, navDb));
        }

        AddEach(sources, tokens, i => Sid(tokens, i, navDb));
        AddEach(sources, tokens, i => Airway(tokens, i, navDb));
        if (approach is not null)
        {
            Add(sources, approach.ApproachId, FixList.FixNames(approach.Transitions.Values.SelectMany(t => t.Legs).Concat(approach.CommonLegs)));
        }

        return sources;
    }

    private static void AddEach(Dictionary<string, string> sources, string[] tokens, Func<int, (string Id, IEnumerable<string> Fixes)?> procedureAt)
    {
        for (int i = 0; i < tokens.Length; i++)
        {
            if (procedureAt(i) is { } procedure)
            {
                Add(sources, procedure.Id, procedure.Fixes);
            }
        }
    }

    private static void Add(Dictionary<string, string> sources, string id, IEnumerable<string> fixes)
    {
        foreach (string fix in fixes)
        {
            sources.TryAdd(fix, id);
        }
    }

    // The STAR the token names and its fixes as filed, from the one the route meets it at.
    private static (string Id, IEnumerable<string> Fixes)? Star(string[] tokens, int index, NavigationDatabase navDb)
    {
        string name = Name(tokens[index]);
        if ((navDb.ResolveSidId(name) is not null) || (navDb.ResolveStarId(name) is not { } id))
        {
            return null;
        }

        HashSet<string> published = Published(navDb.GetStarBody(id), navDb.GetStarTransitions(id));
        int before = Expand(tokens[..index], navDb).Count;
        return (id, Expand(tokens[..(index + 1)], navDb).Skip(before - 1).Where(published.Contains));
    }

    // The SID the token names and its fixes as filed; the token after it picks the transition.
    private static (string Id, IEnumerable<string> Fixes)? Sid(string[] tokens, int index, NavigationDatabase navDb)
    {
        if (navDb.ResolveSidId(Name(tokens[index])) is not { } id)
        {
            return null;
        }

        HashSet<string> published = Published(navDb.GetSidBody(id), navDb.GetSidTransitions(id));
        int before = Expand(tokens[..index], navDb).Count;
        return (id, Expand(tokens[..Math.Min(index + 2, tokens.Length)], navDb).Skip(before).Where(published.Contains));
    }

    // The airway or military route the token names, alone or after its entry fix and a dot, and its fixes as filed, both ends
    // included. A military route is filed between two points off it, so all of it counts.
    private static (string Id, IEnumerable<string> Fixes)? Airway(string[] tokens, int index, NavigationDatabase navDb)
    {
        string token = tokens[index];
        (string id, bool afterADot) = AirwayId(token, navDb);
        if (!navDb.IsAirway(id))
        {
            return null;
        }

        if (navDb.IsMilitaryRoute(id))
        {
            return (id, navDb.GetAirwayFragments(id).SelectMany(fragment => fragment));
        }

        string entry = afterADot ? Name(token) : LastFix(tokens[..index], navDb);
        return (id, navDb.ExpandAirwaySegment(id, entry, Name(tokens.ElementAtOrDefault(index + 1) ?? "")));
    }

    private static (string Id, bool AfterADot) AirwayId(string token, NavigationDatabase navDb)
    {
        if ((token.Split('.').ElementAtOrDefault(1) is { } suffix) && navDb.IsAirway(suffix))
        {
            return (suffix, true);
        }

        return (Name(token), false);
    }

    // The last fix the route has reached by the end of the tokens; empty before its first.
    private static string LastFix(string[] tokens, NavigationDatabase navDb) => Expand(tokens, navDb).LastOrDefault() ?? "";

    private static HashSet<string> Published(IReadOnlyList<string>? body, IReadOnlyList<(string Name, IReadOnlyList<string> Fixes)>? transitions) =>
        new([.. body ?? [], .. (transitions ?? []).SelectMany(transition => transition.Fixes)], StringComparer.OrdinalIgnoreCase);

    private static List<string> Expand(string[] tokens, NavigationDatabase navDb) =>
        RouteExpander.Expand(string.Join(' ', tokens), navDb, includeAllTransitionsOnMismatch: false);

    private static string Name(string token) => token.Split('.')[0];
}

/// <summary>
/// The COPX list's popup. While open it follows the aircraft once a second (<see cref="FlyoutLiveTick"/>): a passed fix's row
/// goes and the row under the pointer stays there, the list scrolling back or, unscrolled, shrinking from its top. A row held
/// down keeps the list as it is until the release, so a press sends the row it started on.
/// </summary>
internal sealed class CopxListPopup
{
    private const double MaxScrollHeight = 280;
    private const string RowClass = "copx-row";
    private const string NextClass = "copx-next";
    private const string FrameClass = "copx-frame";

    private static readonly FontFamily RowFont = new("Consolas, Menlo, DejaVu Sans Mono, monospace");
    private static readonly FontFamily TitleFont = new("Arial, Segoe UI, sans-serif");
    private static readonly IImmutableSolidColorBrush Fill = new ImmutableSolidColorBrush(Color.Parse("#0B4136"));
    private static readonly IImmutableSolidColorBrush Edge = new ImmutableSolidColorBrush(Color.Parse("#083028"));
    private static readonly IImmutableSolidColorBrush LightEdge = new ImmutableSolidColorBrush(Color.Parse("#7D9A94"));
    private static readonly IImmutableSolidColorBrush TitleShade = new ImmutableSolidColorBrush(Color.Parse("#05221C"));
    private static readonly IImmutableSolidColorBrush LitFill = new ImmutableSolidColorBrush(Color.Parse("#105F4F"));

    private readonly Control _anchor;
    private readonly AircraftModel _aircraft;
    private readonly IMenuHost _host;
    private readonly Action<Popup> _openEntry;
    private readonly double _rowHeight = FlyoutAppearance.FontSize + 1;
    private readonly StackPanel _stack = new();
    private readonly ScrollViewer _scroll;
    private readonly Border _box;
    private readonly Button _enterName;
    private readonly Dictionary<CopxRow, Button> _buttons = [];
    private bool _filled;

    public CopxListPopup(Control anchor, AircraftModel aircraft, IMenuHost host, Action<Popup> openEntry)
    {
        _anchor = anchor;
        _aircraft = aircraft;
        _host = host;
        _openEntry = openEntry;
        _enterName = RowButton(EuroScopeCopxFlyout.EnterName, OpenEntry);
        _stack.Children.Add(_enterName);
        _scroll = new ScrollViewer { MaxHeight = MaxScrollHeight, Content = _stack };
        _box = Box(_scroll);
        Popup = new Popup
        {
            Placement = PlacementMode.Pointer,
            PlacementTarget = anchor,
            IsLightDismissEnabled = true,
            OverlayDismissEventPassThrough = false,
            Child = Surface(_box),
        };
        ThemePin.RadarMenu(Popup);
        Refresh();

        var tick = new FlyoutLiveTick(host.Clock, Refresh);
        Popup.Opened += (_, _) =>
        {
            tick.Start();
            Dispatcher.UIThread.Post(() => _box.Focus(), DispatcherPriority.Loaded);
        };
        Popup.Closed += (_, _) => tick.Stop();
    }

    /// <summary>The popup itself.</summary>
    public Popup Popup { get; }

    private void Refresh()
    {
        List<Button> shown = [.. _stack.Children.OfType<Button>()];
        if (shown.Any(button => button.IsPressed))
        {
            return;
        }

        List<CopxRow> rows = [.. EuroScopeCopxList.Rows(_aircraft, NavigationDatabase.InstanceOrNull)];
        List<Button> wanted = [.. rows.Select(ButtonFor), _enterName];
        Light(rows, wanted);
        if (wanted.SequenceEqual(shown))
        {
            return;
        }

        // The row to hold still: the one under the pointer, or the first below it that stays. "Enter name" always stays.
        int pointed = Math.Max(0, shown.FindIndex(button => button.IsPointerOver));
        Button held = shown.Skip(pointed).First(wanted.Contains);
        int rowsGoneAbove = shown.IndexOf(held) - wanted.IndexOf(held);
        Show(wanted);
        if (_filled)
        {
            KeepPlace(rowsGoneAbove * _rowHeight);
        }

        _filled = true;
    }

    // Lights the row of the fix the aircraft flies to, else the destination airport's row; on a heading none, and never "Enter name".
    private void Light(List<CopxRow> rows, List<Button> wanted)
    {
        int lit = LitRow(rows);
        for (int i = 0; i < wanted.Count; i++)
        {
            wanted[i].Classes.Set(NextClass, (lit >= 0) && (i == lit) && (wanted[i] != _enterName));
        }
    }

    private int LitRow(List<CopxRow> rows)
    {
        string next = FixList.NextFix(_aircraft);
        if (next.Length == 0)
        {
            return -1;
        }

        int exact = rows.FindIndex(row => string.Equals(row.Fix, next, StringComparison.OrdinalIgnoreCase));
        if (exact >= 0)
        {
            return exact;
        }

        NavigationDatabase? navDb = NavigationDatabase.InstanceOrNull;
        return IsAirport(next, _aircraft.Destination, navDb) ? rows.FindIndex(row => IsAirport(row.Fix, _aircraft.Destination, navDb)) : -1;
    }

    private static bool IsAirport(string fix, string airport, NavigationDatabase? navDb) =>
        (navDb?.GetNavaidCapability(fix) is null) && NavigationDatabase.AirportIdsMatch(fix, airport);

    private Button ButtonFor(CopxRow row)
    {
        if (!_buttons.TryGetValue(row, out Button? button))
        {
            button = RowButton(row.Text, () => Send(row.Fix));
            _buttons.Add(row, button);
        }

        return button;
    }

    // Changes only the rows that differ, so a row that stays keeps the pointer and the focus.
    private void Show(List<Button> wanted)
    {
        foreach (Button gone in _stack.Children.OfType<Button>().Except(wanted).ToList())
        {
            if (gone.IsFocused)
            {
                _box.Focus();
            }

            _stack.Children.Remove(gone);
        }

        for (int i = 0; i < wanted.Count; i++)
        {
            if ((i >= _stack.Children.Count) || (_stack.Children[i] != wanted[i]))
            {
                _stack.Children.Remove(wanted[i]);
                _stack.Children.Insert(i, wanted[i]);
            }
        }
    }

    // Puts back the height that went above the held row: first by scrolling back, then as a clear margin over the box. Rows
    // added above it use up the margin first, then scroll.
    private void KeepPlace(double goneAbove)
    {
        double top = _box.Margin.Top - _scroll.Offset.Y + goneAbove;
        _box.Margin = new Thickness(0, Math.Max(0, top), 0, 0);
        _scroll.UpdateLayout();
        _scroll.Offset = new Vector(0, Math.Max(0, -top));
    }

    private void Send(string fix)
    {
        Popup.Close();
        _ = MenuPopups.RunSubmitAsync(
            command => _host.SendAsync(_aircraft.Callsign, command, _host.Session.Initials),
            $"DCTF {fix}",
            EuroScopeCopxFlyout.Title
        );
    }

    private void OpenEntry()
    {
        Popup.Close();
        _openEntry(EuroScopeCopxFlyout.BuildEntry(_anchor, _aircraft, _host));
    }

    private Button RowButton(string text, Action onClick)
    {
        var frame = new Border { BorderThickness = new Thickness(1) };
        frame.Classes.Add(FrameClass);
        var label = new TextBlock
        {
            Text = text,
            FontFamily = RowFont,
            FontSize = _rowHeight,
            LineHeight = _rowHeight,
            Foreground = Brushes.White,
            Margin = new Thickness(3, 0),
        };
        var button = new Button
        {
            Content = new Panel { Children = { frame, label } },
            Height = _rowHeight,
            MinHeight = 0,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        button.Classes.Add(RowClass);
        button.Click += (_, _) => onClick();
        return button;
    }

    // The title over the rows in EuroScope's frame: a light line on top, a dark one on the other sides.
    private Border Box(Control rows)
    {
        var title = new TextBlock
        {
            Text = EuroScopeCopxFlyout.Title,
            FontFamily = TitleFont,
            FontSize = _rowHeight - 2,
            LineHeight = _rowHeight - 1,
            Foreground = Brushes.White,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(3, 0, 3, 1),
        };
        var shade = new Border
        {
            BorderBrush = TitleShade,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = title,
        };
        var rule = new Border
        {
            BorderBrush = LightEdge,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Margin = new Thickness(0, 0, 0, 1),
            Child = shade,
        };
        var sides = new Border
        {
            BorderBrush = Edge,
            BorderThickness = new Thickness(1, 0, 1, 1),
            Padding = new Thickness(0, 0, 0, 2),
            Child = new StackPanel { Children = { rule, rows } },
        };
        return new Border
        {
            Background = Fill,
            BorderBrush = LightEdge,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Focusable = true,
            FocusAdorner = null,
            Child = sides,
        };
    }

    // What the popup holds: the box under its clear margin, where a press closes the list as one outside it does.
    private Panel Surface(Border box)
    {
        var surface = new Panel { Background = Brushes.Transparent, Children = { box } };
        surface.Styles.Add(PresenterStyle(":pointerover"));
        surface.Styles.Add(PresenterStyle(":pressed"));
        surface.Styles.Add(PresenterStyle(null));
        surface.Styles.Add(FrameStyle(NextClass));
        surface.Styles.Add(FrameStyle(":pointerover"));
        surface.Styles.Add(FrameStyle(":focus-visible"));
        surface.PointerPressed += (_, e) =>
        {
            if (e.Source == surface)
            {
                Popup.Close();
            }
        };
        surface.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        return surface;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Popup.Close();
        }
    }

    // The app theme's own button fill, at rest and in each state, gives way to the row's frame.
    private static Style PresenterStyle(string? state) =>
        new(x =>
        {
            Selector row = x.OfType<Button>().Class(RowClass);
            return ((state is null) ? row : row.Class(state)).Template().OfType<ContentPresenter>().Name("PART_ContentPresenter");
        })
        {
            Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent) },
        };

    // The lit row: the next fix, the row under the pointer and the row the keyboard is on.
    private static Style FrameStyle(string state) =>
        new(x => x.OfType<Button>().Class(RowClass).Class(state).Descendant().OfType<Border>().Class(FrameClass))
        {
            Setters = { new Setter(Border.BackgroundProperty, LitFill), new Setter(Border.BorderBrushProperty, Edge) },
        };
}
