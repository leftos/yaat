using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yaat.Client.Theming;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ContextMenus;

/// <summary>
/// Lets the map show through a menu that covers the taxi route one of its rows previews: while the row under the mouse
/// previews a route running under any open popup of its menu (the menu, a submenu, a strip flyout), all of them fade to
/// <see cref="FadedOpacity"/> and that row stays solid. They are solid again when the route pointed at runs clear of them, when
/// the mouse leaves the rows, and when the rows go. Only the mouse fades: a row that takes keyboard focus, as a flyout's
/// first one does when it opens, previews its route over a solid menu.
/// </summary>
/// <param name="isRouteUnder">Whether a route is drawn under one of the given screen rectangles.</param>
public sealed class RoutePreviewFade(Func<TaxiRoute, IReadOnlyList<PixelRect>, bool> isRouteUnder)
{
    /// <summary>The opacity of everything but the pointed row while the menu covers its route.</summary>
    public const double FadedOpacity = 0.15;

    /// <summary>The fade of each menu, shared by all its flyouts and rows, so that one never restores what another faded.</summary>
    private static readonly ConditionalWeakTable<ContextMenu, MenuFade> Menus = [];

    private MenuFade? _menu;

    /// <summary>Fades the menu <paramref name="row"/> is shown in while the mouse is on it and its route runs under the menu.</summary>
    /// <param name="row">A row that previews a route while pointed at.</param>
    /// <param name="route">The route it previews now; null for none.</param>
    public void Follow(Control row, Func<TaxiRoute?> route)
    {
        row.PointerEntered += (_, _) =>
        {
            if (row.FindLogicalAncestorOfType<ContextMenu>() is { } menu)
            {
                _menu = Menus.GetValue(menu, static shown => new MenuFade(shown));
                _menu.Point(new PointedRow(this, row, route));
            }
        };
        row.PointerExited += (_, _) => _menu?.Leave(row);
        // The focus never starts or ends a fade, but its ring moves with it. A menu row marks its focus events handled.
        row.AddHandler(InputElement.GotFocusEvent, (_, _) => Recheck(), handledEventsToo: true);
    }

    /// <summary>Asks again for the pointed row, whose route or whose neighbours a refill may have changed.</summary>
    public void Recheck() => _menu?.Recheck(this);

    /// <summary>Turns the menu solid at once when one of these rows had faded it: the rows are closing or being replaced.</summary>
    public void Reset() => _menu?.Reset(this);

    /// <summary>The row under the mouse, the fade that follows it and the route it previews.</summary>
    private sealed record PointedRow(RoutePreviewFade Owner, Control Row, Func<TaxiRoute?> Route);

    /// <summary>
    /// One menu's fade. While a row is pointed at it asks again whenever a submenu or strip flyout of the menu opens or
    /// closes, since that moves what covers the route with the mouse still. Each faded value is laid over the element's own
    /// at animation priority and taken off again, so what the element had, or is given meanwhile (a row dimmed by a
    /// refill), is there afterwards.
    /// </summary>
    private sealed class MenuFade
    {
        private readonly ContextMenu _menu;
        private readonly Dictionary<(AvaloniaObject Element, AvaloniaProperty Property), (object Value, IDisposable Undo)> _faded = [];
        private PointedRow? _pointed;

        /// <summary>Takes the handlers off the popups watched for the pointed row.</summary>
        private readonly List<Action> _unwatch = [];

        /// <summary>Counts the pointer's moves, so that a posted step whose row the pointer has since left or replaced does nothing.</summary>
        private int _move;

        public MenuFade(ContextMenu menu)
        {
            _menu = menu;
            menu.Closed += (_, _) => Clear();
        }

        public void Point(PointedRow row)
        {
            _move++;
            _pointed = row;
            Update();
        }

        /// <summary>Restores once the pointer has entered no other row, so that the menu does not flash between two rows.</summary>
        public void Leave(Control row)
        {
            if (ReferenceEquals(_pointed?.Row, row))
            {
                int move = ++_move;
                PostUnlessMoved(move, Clear, DispatcherPriority.Default);
            }
        }

        public void Recheck(RoutePreviewFade owner)
        {
            if (ReferenceEquals(_pointed?.Owner, owner))
            {
                AskAgain();
            }
        }

        private void AskAgain()
        {
            Update();
            // A row a refill added, or a popup just opened, has no place until the next layout.
            PostUnlessMoved(_move, Update, DispatcherPriority.Loaded);
        }

        /// <summary>Watches every popup <paramref name="items"/> can lead to, open or not.</summary>
        private void Watch(ItemCollection items)
        {
            foreach (MenuItem item in items.OfType<MenuItem>())
            {
                if (QuickCommandStrip.IsStrip(item))
                {
                    foreach (MenuFlyout flyout in StripFlyoutsOf(item))
                    {
                        Watch(flyout);
                    }
                }
                else
                {
                    item.PropertyChanged += OnItemChanged;
                    _unwatch.Add(() => item.PropertyChanged -= OnItemChanged);
                    Watch(item.Items);
                }
            }
        }

        private void Watch(MenuFlyout flyout)
        {
            flyout.Opened += OnFlyoutToggled;
            flyout.Closed += OnFlyoutToggled;
            _unwatch.Add(() =>
            {
                flyout.Opened -= OnFlyoutToggled;
                flyout.Closed -= OnFlyoutToggled;
            });
            Watch(flyout.Items);
        }

        private void Unwatch()
        {
            _unwatch.ForEach(unwatch => unwatch());
            _unwatch.Clear();
        }

        private void OnItemChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == MenuItem.IsSubMenuOpenProperty)
            {
                AskAgain();
            }
        }

        private void OnFlyoutToggled(object? sender, EventArgs e) => AskAgain();

        public void Reset(RoutePreviewFade owner)
        {
            if (ReferenceEquals(_pointed?.Owner, owner))
            {
                Clear();
            }
        }

        private void PostUnlessMoved(int move, Action step, DispatcherPriority priority) =>
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (move == _move)
                    {
                        step();
                    }
                },
                priority
            );

        private void Clear()
        {
            _move++;
            _pointed = null;
            Unwatch();
            Show([]);
        }

        private void Update()
        {
            if (_pointed is not { } pointed)
            {
                return;
            }

            // Again each time: a refill or an opening may have brought items that were not there to watch.
            Unwatch();
            Watch(_menu.Items);

            List<Control> popups = [_menu, .. PopupsUnder(_menu.Items)];
            popups.RemoveAll(popup => TopLevel.GetTopLevel(popup) is null);
            bool covers =
                (pointed.Route() is { } route)
                && popups.Exists(popup => popup.IsVisualAncestorOf(pointed.Row))
                && pointed.Owner.Covers(route, [.. popups.Select(ScreenArea)]);
            Show(covers ? FadeAround(pointed.Row, popups) : []);
        }

        /// <summary>
        /// Leaves exactly <paramref name="wanted"/> faded: new values go on before old ones come off, so what stays faded from one
        /// row to the next never changes.
        /// </summary>
        private void Show(Dictionary<(AvaloniaObject Element, AvaloniaProperty Property), object> wanted)
        {
            List<IDisposable> undone = [];
            foreach ((AvaloniaObject, AvaloniaProperty) key in _faded.Keys.ToList())
            {
                if (!wanted.TryGetValue(key, out object? value) || !value.Equals(_faded[key].Value))
                {
                    undone.Add(_faded[key].Undo);
                    _faded.Remove(key);
                }
            }

            foreach (((AvaloniaObject Element, AvaloniaProperty Property) key, object value) in wanted)
            {
                if (!_faded.ContainsKey(key) && (key.Element.SetValue(key.Property, value, BindingPriority.Animation) is { } undo))
                {
                    _faded[key] = (value, undo);
                }
            }

            undone.ForEach(undo => undo.Dispose());
        }
    }

    private bool Covers(TaxiRoute route, IReadOnlyList<PixelRect> screenAreas) => isRouteUnder(route, screenAreas);

    private static PixelRect ScreenArea(Control popup) =>
        new(popup.PointToScreen(default), popup.PointToScreen(new Point(popup.Bounds.Width, popup.Bounds.Height)));

    /// <summary>The content of every open popup <paramref name="items"/> lead to: submenus at any depth and strip flyouts.</summary>
    private static IEnumerable<Control> PopupsUnder(ItemCollection items)
    {
        foreach (MenuItem item in items.OfType<MenuItem>())
        {
            if (QuickCommandStrip.IsStrip(item))
            {
                IEnumerable<MenuFlyout> open = StripFlyoutsOf(item).Where(flyout => flyout.IsOpen);
                foreach (Control popup in open.SelectMany(flyout => PopupAndUnder(flyout.Popup, flyout.Items)))
                {
                    yield return popup;
                }
            }
            else if (item.IsSubMenuOpen && (item.GetVisualDescendants().OfType<Popup>().FirstOrDefault(popup => popup.IsOpen) is { } submenu))
            {
                foreach (Control popup in PopupAndUnder(submenu, item.Items))
                {
                    yield return popup;
                }
            }
        }
    }

    private static IEnumerable<MenuFlyout> StripFlyoutsOf(MenuItem strip) =>
        QuickCommandStrip.Buttons(strip).Select(FlyoutBase.GetAttachedFlyout).OfType<MenuFlyout>();

    private static IEnumerable<Control> PopupAndUnder(Popup popup, ItemCollection items) =>
        (popup.Child is { } child) ? PopupsUnder(items).Prepend(child) : [];

    /// <summary>
    /// What fades while <paramref name="row"/> stays solid: a popup without the row as a whole; in the one with it, since a faded
    /// ancestor would fade the row too, everything beside the row on each level up, and what each level itself draws.
    /// </summary>
    private static Dictionary<(AvaloniaObject Element, AvaloniaProperty Property), object> FadeAround(Control row, List<Control> popups)
    {
        Dictionary<(AvaloniaObject, AvaloniaProperty), object> faded = [];
        foreach (Control popup in popups)
        {
            FadeRings(faded, popup, row);
            if (!popup.IsVisualAncestorOf(row))
            {
                faded[(popup, Visual.OpacityProperty)] = FadedOpacity;
                continue;
            }

            Visual inner = row;
            foreach (Visual level in row.GetVisualAncestors().TakeWhile(level => level != popup.GetVisualParent()))
            {
                foreach (Visual beside in level.GetVisualChildren().Where(child => child != inner))
                {
                    faded[(beside, Visual.OpacityProperty)] = FadedOpacity;
                }

                FadeDrawing(faded, level);
                inner = level;
            }

            FillRow(faded, row);
        }

        return faded;
    }

    /// <summary>Fades the focus ring of any part of <paramref name="popup"/> but the row: a layer over the popup draws it.</summary>
    private static void FadeRings(Dictionary<(AvaloniaObject, AvaloniaProperty), object> faded, Control popup, Control row)
    {
        foreach (Control ring in AdornerLayer.GetAdornerLayer(popup)?.Children ?? [])
        {
            if (
                (AdornerLayer.GetAdornedElement(ring) is { } ringed)
                && popup.IsVisualAncestorOf(ringed)
                && (ringed != row)
                && !row.IsVisualAncestorOf(ringed)
            )
            {
                faded[(ring, Visual.OpacityProperty)] = FadedOpacity;
            }
        }
    }

    /// <summary>
    /// Fades the background and border <paramref name="level"/> draws and takes its shadow off. A templated control draws
    /// nothing itself: its template's border does.
    /// </summary>
    private static void FadeDrawing(Dictionary<(AvaloniaObject, AvaloniaProperty), object> faded, Visual level)
    {
        if (level is not (Border or ContentPresenter or Panel))
        {
            return;
        }

        FadeBrush(faded, level, Border.BackgroundProperty);
        if (level is Panel)
        {
            return;
        }

        FadeBrush(faded, level, Border.BorderBrushProperty);
        if (Own(level, Border.BoxShadowProperty).Count > 0)
        {
            faded[(level, Border.BoxShadowProperty)] = default(BoxShadows);
        }
    }

    private static void FadeBrush(Dictionary<(AvaloniaObject, AvaloniaProperty), object> faded, Visual level, StyledProperty<IBrush?> property)
    {
        if (Own(level, property) is { } brush)
        {
            // Menus draw solid colors alone; anything else goes, which shows the map as fading it would.
            faded[(level, property)] =
                (brush is ISolidColorBrush solid) ? new ImmutableSolidColorBrush(solid.Color, solid.Opacity * FadedOpacity) : Brushes.Transparent;
        }
    }

    /// <summary>
    /// Backs <paramref name="row"/> with an opaque color, the hover one unless that is translucent, as a radar menu's is: the
    /// row's own background lets the popup through, and the popup now lets the map through.
    /// </summary>
    private static void FillRow(Dictionary<(AvaloniaObject, AvaloniaProperty), object> faded, Control row)
    {
        if (row.GetVisualDescendants().FirstOrDefault(part => part is Border or ContentPresenter) is { } backing)
        {
            ISolidColorBrush hover = Palette(row, ThemeKeys.Hover);
            faded[(backing, Border.BackgroundProperty)] = (hover is { Color.A: 255, Opacity: 1 }) ? hover : Palette(row, ThemeKeys.SurfaceRaised);
        }
    }

    private static ISolidColorBrush Palette(Control row, string key) =>
        (row.TryFindResource(key, row.ActualThemeVariant, out object? found) && (found is ISolidColorBrush brush))
            ? brush
            : throw ThemeResources.Missing(key);

    /// <summary>The element's own value, without a fade laid over it.</summary>
    private static T Own<T>(Visual element, StyledProperty<T> property)
    {
        Optional<T> own = element.GetBaseValue(property);
        return own.HasValue ? own.Value : property.GetDefaultValue(element);
    }
}
