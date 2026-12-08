using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Yaat.Client.Services;
using Yaat.Client.Theming;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope.Toolbar;
using Yaat.Client.Views.Scope.Toolbar.Dcb;
using Yaat.Client.Views.Scope.Toolbar.Eram;

namespace Yaat.Client.Views.Scope;

/// <summary>
/// The YAAT Scope as one control: its bar, its view and its views dock, over the <see cref="ViewModels.ScopeViewModel"/>
/// in its DataContext. The main window's Scope tab and the Scope window each build their own host over the same view model,
/// never both at once, since a control has one parent. The bar slot shows the bar <see cref="ScopeViewModel.BarKind"/>
/// names, so the bar follows the room's profile kind: the STARS DCB Main page under the STARS profile, the ERAM Master
/// Toolbar under the ERAM profile and the classic <see cref="Toolbar.ScopeToolbar"/> under Mixed; the bar's row is as tall
/// as the bar shown. While <see cref="ScopeViewModel.IsBarHidden"/> the bar row collapses, the bar stays in its slot unseen,
/// and the show slot holds the bar kind's SHOW tile at the scope's top-left, which runs
/// <see cref="ScopeToolbarButtons.BarShowCommand"/>. While <see cref="ScopeViewModel.IsBarDecluttered"/> (ERAM's declutter
/// level 1 and up) the bar row collapses the same way with no SHOW tile. The bar, its menus and its SHOW tile are drawn at the bar kind's
/// scale preference (<see cref="UserPreferences.BarScales"/>), the row as tall as the scaled bar, and a scale change
/// applies to the shown bar at once.
/// </summary>
public partial class ScopeHost : UserControl
{
    private const string NoBarMessage = "The Scope host shows no classic bar: its DataContext is no ScopeViewModel, or its profile shows another bar";

    /// <summary>
    /// The height of the classic bar's row. ScopeHost.axaml's 45 is the same height for the designer and the first layout;
    /// the constructor and every bar change set the row from here.
    /// </summary>
    private const double ClassicBarHeight = 45;

    /// <summary>The STARS SHOW tile's label, a DCB half tile's two lines.</summary>
    private const string ShowDcbLabel = "SHOW\nDCB";

    private ScopeViewModel? _viewModel;
    private (ScopeBarKind Kind, bool Hidden, bool Tile)? _builtFor;
    private UserPreferences? _watchedPrefs;

    public ScopeHost()
    {
        InitializeComponent();
        ThemePin.Dark(this);
        HostGrid.RowDefinitions[0].Height = new GridLength(ClassicBarHeight);
        MapSearchPopup.Opened += (_, _) => MapFlyout.FocusSearch();
        MapSearchPopup.Closed += (_, _) => _viewModel?.IsMapSearchOpen = false;
    }

    /// <summary>The Scope's view: its canvas and its key handling.</summary>
    internal ScopeView ScopeView => View;

    /// <summary>The Scope's classic bar, while its bar slot shows it.</summary>
    /// <exception cref="InvalidOperationException">The slot shows another bar (the STARS or the ERAM bar) or none yet.</exception>
    internal ScopeToolbar ScopeToolbar => (BarSlot.Content as ScopeToolbar) ?? throw new InvalidOperationException(NoBarMessage);

    /// <summary>The Scope's views dock.</summary>
    internal Dock.ScopeDock ScopeDock => Dock;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _viewModel?.PropertyChanged -= OnViewModelPropertyChanged;
        // The map search popup belongs to the view model shown: the one left closes it, so it cannot reopen by itself later.
        _viewModel?.IsMapSearchOpen = false;
        _viewModel = DataContext as ScopeViewModel;
        _viewModel?.PropertyChanged += OnViewModelPropertyChanged;
        // A DataContext set before the host is in a window subscribes on attach instead; one changed while it is in a window
        // resubscribes there at once.
        WatchPreferences((VisualRoot is not null) ? _viewModel?.Preferences : null);
        if (_viewModel is { } viewModel)
        {
            ShowBar(viewModel);
        }

        SyncMapSearch();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        WatchPreferences(_viewModel?.Preferences);
        ApplyBarScale();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        WatchPreferences(null);
    }

    // Follows the bar scale preferences of the Scope shown, only while the host is in a window: attach subscribes, detach
    // unsubscribes, and a DataContext change while attached moves the subscription to the new Scope.
    private void WatchPreferences(UserPreferences? prefs)
    {
        if (ReferenceEquals(prefs, _watchedPrefs))
        {
            return;
        }

        _watchedPrefs?.BarScalesChanged -= ApplyBarScale;
        _watchedPrefs = prefs;
        prefs?.BarScalesChanged += ApplyBarScale;
    }

    /// <summary>
    /// Shows the bar, or its SHOW tile, for the view model's bar kind when the kind, the hidden flag or the declutter level
    /// changed.
    /// </summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (
            (e.PropertyName is nameof(ScopeViewModel.BarKind) or nameof(ScopeViewModel.IsBarHidden) or nameof(ScopeViewModel.IsBarDecluttered))
            && (_viewModel is { } viewModel)
        )
        {
            ShowBar(viewModel);
        }
        else if (e.PropertyName == nameof(ScopeViewModel.IsMapSearchOpen))
        {
            SyncMapSearch();
        }
    }

    /// <summary>
    /// Opens or closes the map search popup as the view model has it, opening it under the STARS DCB's MAP LIST tile, the
    /// classic bar's MAPS button, or else the bar's left edge.
    /// </summary>
    private void SyncMapSearch()
    {
        bool open = _viewModel?.IsMapSearchOpen ?? false;
        if (open && !MapSearchPopup.IsOpen)
        {
            MapSearchPopup.PlacementTarget = MapSearchAnchor();
        }

        MapSearchPopup.IsOpen = open;
    }

    /// <summary>The control the map search popup opens under: MAP LIST on the STARS DCB, MAPS on the classic bar, else the bar.</summary>
    private Control MapSearchAnchor() =>
        BarSlot.Content switch
        {
            StarsDcbBar { MapListTile: { } tile } => tile,
            ScopeToolbar toolbar => toolbar.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Tag is ScopeButtonId.Maps)
                ?? (Control)BarScale,
            _ => BarScale,
        };

    /// <summary>
    /// Shows <paramref name="viewModel"/>'s bar: hidden while the user hid it or the declutter level hides it, and its SHOW
    /// tile only while the user hid it and the declutter level does not hide the bar.
    /// </summary>
    private void ShowBar(ScopeViewModel viewModel) =>
        ShowBar(viewModel.BarKind, viewModel.IsBarHidden || viewModel.IsBarDecluttered, viewModel.IsBarHidden && (!viewModel.IsBarDecluttered));

    /// <summary>
    /// Shows the bar for <paramref name="kind"/> in the slot, its row as tall as the bar so the bar never covers the scope's
    /// top; a kind whose bar type is already shown keeps that instance. While <paramref name="hidden"/> the bar stays in its
    /// slot unseen and its row is 0 so the scope grows up into it; while <paramref name="tile"/> the show slot holds the kind's
    /// SHOW tile.
    /// </summary>
    private void ShowBar(ScopeBarKind kind, bool hidden, bool tile)
    {
        if ((_builtFor == (kind, hidden, tile)) && (BarSlot.Content is not null))
        {
            return;
        }

        if (BarSlot.Content?.GetType() != BarTypeFor(kind))
        {
            BarSlot.Content = BuildBar(kind);
        }

        BarSlot.IsVisible = !hidden;
        ShowSlot.Content = tile ? BuildShowTile(kind) : null;
        ShowSlot.IsVisible = tile;
        _builtFor = (kind, hidden, tile);
        ApplyBarScale();
    }

    /// <summary>
    /// Draws the shown bar and its SHOW tile at the bar kind's scale and sizes the bar's row to the scaled bar (0 while the
    /// bar is hidden).
    /// </summary>
    private void ApplyBarScale()
    {
        if (_builtFor is not { } built)
        {
            return;
        }

        double scale = ScaleOf(built.Kind);
        BarScale.LayoutTransform = new ScaleTransform(scale, scale);
        ShowScale.LayoutTransform = new ScaleTransform(scale, scale);
        HostGrid.RowDefinitions[0].Height = new GridLength(built.Hidden ? 0 : BarHeightOf(built.Kind) * scale);
    }

    /// <summary>The scale preference of the bar of <paramref name="kind"/>, as a factor; 1 without a Scope.</summary>
    private double ScaleOf(ScopeBarKind kind)
    {
        if (_viewModel is not { } viewModel)
        {
            return 1;
        }

        UserPreferences prefs = viewModel.Preferences;
        int percent = kind switch
        {
            ScopeBarKind.Stars => prefs.StarsDcbScalePercent,
            ScopeBarKind.Eram => prefs.EramToolbarScalePercent,
            _ => prefs.ScopeBarScalePercent,
        };
        return percent / 100.0;
    }

    /// <summary>The height of the row the bar of <paramref name="kind"/> takes.</summary>
    private static double BarHeightOf(ScopeBarKind kind) => (kind == ScopeBarKind.Eram) ? EramMasterLayout.BarHeight : ClassicBarHeight;

    /// <summary>
    /// The SHOW tile a hidden bar of <paramref name="kind"/> leaves, in the bar's own style: a DCB half tile SHOW DCB on
    /// STARS, an ERAM command button SHOW TOOLBAR on ERAM and a navy half tile SHOW BAR on Mixed.
    /// </summary>
    private Control BuildShowTile(ScopeBarKind kind) =>
        kind switch
        {
            ScopeBarKind.Classic => ClassicShowTile(),
            ScopeBarKind.Stars => new DcbTile(DcbTileShape.Half, DcbTileKind.Normal, ShowDcbLabel) { OnClick = RunShow },
            ScopeBarKind.Eram => EramShowTile(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown Scope bar kind"),
        };

    /// <summary>The classic bar's SHOW BAR, a navy half tile drawn by the bar's styles.</summary>
    private ScopeButtonControl ClassicShowTile()
    {
        var tile = new ScopeButtonControl(ScopeToolbarButtons.BarShow) { IsHalf = true };
        tile.Button.Click += (_, _) => RunShow();
        tile.Refresh();
        return tile;
    }

    /// <summary>The ERAM bar's SHOW TOOLBAR, a command button as wide as the Master Toolbar's; its gold strip is drawn, inert.</summary>
    private EramToolbarButton EramShowTile()
    {
        var button = new EramToolbarButton(
            EramButtonType.ShowToolbar,
            EramMasterToolbar.PickAreaWidth(ShowSlot.FontFamily, ShowSlot.FontSize),
            null,
            null
        );
        button.Invoked += (_, _) => RunShow();
        return button;
    }

    /// <summary>Shows the bar again through the typed command's path.</summary>
    private void RunShow() => _viewModel?.RunCommand(ScopeToolbarButtons.BarShowCommand);

    /// <summary>The type of the bar a Scope of <paramref name="kind"/> shows.</summary>
    private static Type BarTypeFor(ScopeBarKind kind) =>
        kind switch
        {
            ScopeBarKind.Classic => typeof(ScopeToolbar),
            ScopeBarKind.Stars => typeof(StarsDcbBar),
            ScopeBarKind.Eram => typeof(EramBar),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown Scope bar kind"),
        };

    /// <summary>The bar a Scope of <paramref name="kind"/> shows.</summary>
    private static Control BuildBar(ScopeBarKind kind) =>
        kind switch
        {
            ScopeBarKind.Classic => new ScopeToolbar(),
            ScopeBarKind.Stars => new StarsDcbBar(),
            ScopeBarKind.Eram => new EramBar(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown Scope bar kind"),
        };
}
