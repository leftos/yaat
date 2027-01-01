using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;

namespace Yaat.Client.ContextMenus;

/// <summary>
/// The Push back past… submenu over the host's points (<see cref="IMenuHost.GetPushPastAsync"/>), one builder for the All
/// Commands submenu and the quick commands' row. The host is asked when the submenu first opens, never while the menu
/// is built; until it answers the submenu shows <see cref="FindingText"/>, and after an answer with no point
/// <see cref="NoPointText"/>. Otherwise a disabled header says which way the aircraft stays facing, and each row names a point
/// with its tow's length and command, and under the name what the simulation says of the stop. A row pointed at or focused
/// draws its tow (<see cref="PushPastTow"/>). Clicking a row sends its command.
/// </summary>
public static class PushPastSubmenu
{
    /// <summary>The left of the header over the rows.</summary>
    public const string Heading = "Push back past";

    /// <summary>The disabled row shown until the host answers.</summary>
    public const string FindingText = "Finding points…";

    /// <summary>The disabled row shown when the host answers with no point.</summary>
    public const string NoPointText = "No point behind to push back past";

    /// <summary>The disabled row shown when the search failed; the log has the cause.</summary>
    public const string FailedText = "Could not find the points to push back past";

    /// <summary>Why the entry is grayed while the aircraft rolls.</summary>
    public const string RollingReason = "hold the aircraft first";

    /// <summary>A tow longer than this is marked as long, feet.</summary>
    private const int LongTowFt = 1000;

    private static readonly ILogger Log = AppLog.CreateLogger("PushPastSubmenu");

    /// <summary>The submenu labelled <paramref name="label"/>, which asks <paramref name="host"/> for its rows once it opens.</summary>
    /// <param name="label">The submenu's text.</param>
    /// <param name="context">The menu's aircraft and initials.</param>
    /// <param name="host">The host asked for the points, and the one the rows send through.</param>
    /// <returns>The submenu.</returns>
    public static MenuItem Build(string label, MenuContext context, IMenuHost host)
    {
        var menu = new MenuItem { Header = label };
        new LivePoints(menu, context, host).Attach();
        return menu;
    }

    /// <summary>The grayed entry of an aircraft still rolling, saying what it needs (<see cref="RollingReason"/>).</summary>
    /// <param name="label">The entry's text.</param>
    /// <returns>The disabled entry, with no submenu.</returns>
    public static MenuItem BuildRolling(string label)
    {
        var item = new MenuItem();
        MenuDisabledReasonRow.Apply(item, label, RollingReason);
        return item;
    }

    /// <summary>A tow's length as a row shows it: <c>870 ft tow</c>, and <c>1,890 ft tow, long</c> over 1,000 ft.</summary>
    public static string TowText(int distanceFt) =>
        $"{distanceFt.ToString("N0", CultureInfo.InvariantCulture)} ft tow{((distanceFt > LongTowFt) ? ", long" : "")}";

    /// <summary>What the simulation says of the stop, one line each: another facing, then each taxiway whose clearance it is in.</summary>
    public static IReadOnlyList<string> Notes(PushPastRow point) =>
        [
            .. (point.EndFacingWord is { } facing) ? [$"ends facing {facing}"] : Array.Empty<string>(),
            .. point.InClearanceOf.Select(taxiway => $"stops in taxiway {taxiway}'s clearance"),
        ];

    private static MenuItem Placeholder(string text) => new() { Header = text, IsEnabled = false };

    /// <summary>
    /// The submenu's rows, followed through <see cref="MenuItem.IsSubMenuOpen"/>. The host is asked once; a submenu closed
    /// before the answer drops it, and shows it when opened again.
    /// </summary>
    private sealed class LivePoints(MenuItem entry, MenuContext context, IMenuHost host)
    {
        private readonly PushPastTow _tow = new(context.Callsign, host);
        private Task<PushPastMenu>? _asked;
        private bool _shown;
        private bool _following;
        private int _opening;

        /// <summary>Shows <see cref="FindingText"/> and starts watching the submenu open and close.</summary>
        public void Attach()
        {
            entry.Items.Add(Placeholder(FindingText));
            entry.PropertyChanged += (_, e) =>
            {
                if (e.Property != MenuItem.IsSubMenuOpenProperty)
                {
                    return;
                }

                if (entry.IsSubMenuOpen)
                {
                    Follow();
                }
                else
                {
                    _following = false;
                    _tow.Clear();
                }
            };
        }

        private void Follow()
        {
            _following = true;
            if (!_shown)
            {
                _ = ShowAnswerAsync(++_opening);
            }
        }

        /// <summary>Shows the host's answer, unless the submenu's <paramref name="opening"/> it was awaited for is over.</summary>
        private async Task ShowAnswerAsync(int opening)
        {
            List<Control> items;
            try
            {
                _asked ??= host.GetPushPastAsync(context.Callsign);
                items = ItemsOf(await _asked);
            }
            catch (Exception ex)
            {
                Log.FindingThePointsFailed(ex, context.Callsign);
                items = [Placeholder(FailedText)];
            }

            if (!_following || (opening != _opening))
            {
                return;
            }

            FlyoutItemSync.Sync(entry.Items, items, FlyoutItemSync.FocusedIn(items));
            _shown = true;
        }

        private List<Control> ItemsOf(PushPastMenu answer) =>
            (answer.Rows.Count == 0) ? [Placeholder(NoPointText)] : [Header(answer.FacingWord), .. answer.Rows.Select(Row)];

        private static MenuItem Header(string facingWord)
        {
            var header = new PushPastHeaderRow(facingWord);
            var item = new MenuItem
            {
                Header = header,
                HeaderTemplate = PushPastHeaderTemplate.Instance,
                IsEnabled = false,
            };
            AutomationProperties.SetName(item, header.ToString());
            return item;
        }

        private MenuItem Row(PushPastRow point)
        {
            var row = new PushPastPointRow(point);
            var item = new MenuItem { Header = row, HeaderTemplate = PushPastPointTemplate.Instance };
            MenuCommandText.SetCommand(item, point.Command);
            AutomationProperties.SetName(item, row.ToString());
            item.Click += async (_, _) => await ChooseAsync(point.Command);
            _tow.Follow(item, point);
            return item;
        }

        /// <summary>Sends <paramref name="command"/> and closes the submenu's menu.</summary>
        private async Task ChooseAsync(string command)
        {
            Task sending = host.SendAsync(context.Callsign, command, context.Initials);
            entry.FindLogicalAncestorOfType<ContextMenu>()?.Close();
            await sending;
        }
    }

    /// <summary>The disabled header over the rows, reading <c>Push back past · stays facing south</c> as text.</summary>
    /// <param name="FacingWord">The facing the aircraft keeps, as a compass word.</param>
    internal sealed record PushPastHeaderRow(string FacingWord)
    {
        /// <summary>The right of the header.</summary>
        public string Facing => $"stays facing {FacingWord}";

        /// <inheritdoc />
        public override string ToString() => $"{Heading} · {Facing}";
    }

    /// <summary>One point's row, reading <c>BC · ends facing southwest · 870 ft tow — PUSHP A BC S</c> as text.</summary>
    /// <param name="Point">The point.</param>
    internal sealed record PushPastPointRow(PushPastRow Point)
    {
        /// <inheritdoc />
        public override string ToString() => $"{string.Join(" · ", [Point.Name, .. Notes(Point), TowText(Point.DistanceFt)])} — {Point.Command}";
    }

    /// <summary>The view of a <see cref="PushPastHeaderRow"/>: the heading at the left, the facing at the right.</summary>
    private sealed class PushPastHeaderTemplate : FuncDataTemplate<PushPastHeaderRow>
    {
        public static PushPastHeaderTemplate Instance { get; } = new();

        private PushPastHeaderTemplate()
            : base((row, _) => Build(row)) { }

        private static Grid Build(PushPastHeaderRow row)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
            grid.Children.Add(new TextBlock { Text = Heading, FontWeight = FontWeight.SemiBold }.UseSmall());
            TextBlock facing = new TextBlock { Text = row.Facing }.UseSmall();
            Grid.SetColumn(facing, 1);
            grid.Children.Add(facing);
            return grid;
        }
    }

    /// <summary>
    /// The view of a <see cref="PushPastPointRow"/>: the name in a semibold face with its notes dimmed under it, the tow's
    /// length, then the command in the dim monospace font.
    /// </summary>
    private sealed class PushPastPointTemplate : FuncDataTemplate<PushPastPointRow>
    {
        private const string SubtleTextBrushKey = "SubtleTextBrush";

        /// <summary>The narrowest the command's column is, so the tow lengths of a list line up.</summary>
        private const double CommandMinWidth = 96;

        public static PushPastPointTemplate Instance { get; } = new();

        private PushPastPointTemplate()
            : base((row, _) => Build(row.Point)) { }

        private static Grid Build(PushPastRow point)
        {
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
                ColumnSpacing = 16,
                Margin = new Thickness(0, 3),
            };
            var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            name.Children.Add(new TextBlock { Text = point.Name, FontWeight = FontWeight.SemiBold });
            name.Children.AddRange(Notes(point).Select(Note));
            grid.Children.Add(name);

            var tow = new TextBlock
            {
                Text = TowText(point.DistanceFt),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(tow, 1);
            grid.Children.Add(tow);

            var command = new TextBlock
            {
                Text = point.Command,
                MinWidth = CommandMinWidth,
                TextAlignment = TextAlignment.Right,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            command.Classes.Add(MenuCommandRow.CodeClass);
            Grid.SetColumn(command, 2);
            grid.Children.Add(command);
            return grid;
        }

        private static TextBlock Note(string text)
        {
            TextBlock note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }.UseBody();
            note.Bind(TextBlock.ForegroundProperty, note.GetResourceObservable(SubtleTextBrushKey));
            return note;
        }
    }
}

/// <summary>
/// The tow drawn for the one Push back past row of a menu that is pointed at or focused
/// (<see cref="IMenuHost.SetTowPreview"/>): leaving that row takes it away, unless another row has taken over.
/// </summary>
/// <param name="callsign">The aircraft towed.</param>
/// <param name="host">The host that draws the tow.</param>
internal sealed class PushPastTow(string callsign, IMenuHost host)
{
    private PushPastRow? _drawn;

    /// <summary>Draws <paramref name="point"/>'s tow while <paramref name="item"/> is pointed at or focused.</summary>
    public void Follow(MenuItem item, PushPastRow point)
    {
        item.PointerEntered += (_, _) => Draw(point);
        item.PointerExited += (_, _) => Leave(point);
        // The menu's own focus handling may mark focus events handled before handlers added the plain way see them.
        item.AddHandler(InputElement.GotFocusEvent, (_, _) => Draw(point), handledEventsToo: true);
        item.AddHandler(
            InputElement.LostFocusEvent,
            (_, _) =>
            {
                if (!item.IsPointerOver)
                {
                    Leave(point);
                }
            },
            handledEventsToo: true
        );
    }

    /// <summary>Takes the drawn tow away, if there is one.</summary>
    public void Clear()
    {
        if (_drawn is not null)
        {
            _drawn = null;
            host.SetTowPreview(callsign, null);
        }
    }

    private void Draw(PushPastRow point)
    {
        // Pointing at a row also focuses it: one tow, asked for once.
        if (!ReferenceEquals(_drawn, point))
        {
            _drawn = point;
            host.SetTowPreview(callsign, point);
        }
    }

    private void Leave(PushPastRow point)
    {
        if (ReferenceEquals(_drawn, point))
        {
            Clear();
        }
    }
}

internal static partial class PushPastSubmenuLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Push back past: finding the points behind {Callsign} failed")]
    internal static partial void FindingThePointsFailed(this ILogger logger, Exception ex, string callsign);
}
