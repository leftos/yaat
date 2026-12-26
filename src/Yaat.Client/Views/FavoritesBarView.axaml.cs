using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Microsoft.Extensions.Logging;
using Yaat.Client.Input;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Client.Theming;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Views;

public partial class FavoritesBarView : UserControl
{
    public static readonly StyledProperty<bool> IsPaletteModeProperty = AvaloniaProperty.Register<FavoritesBarView, bool>(nameof(IsPaletteMode));

    private static readonly FavoriteCommandCategory[] PaletteCategories =
    [
        FavoriteCommandCategory.Air,
        FavoriteCommandCategory.Ground,
        FavoriteCommandCategory.Vehicle,
        FavoriteCommandCategory.Airport,
    ];

    /// <summary>The categories a favorite can be given: every palette tab, then All, which shows in each of them.</summary>
    private static readonly FavoriteCommandCategory[] AssignableCategories = [.. PaletteCategories, FavoriteCommandCategory.All];

    private const string CommandPlaceholder = "Command text (e.g. FH 270, CM 014)";

    private static readonly ILogger Log = AppLog.CreateLogger<FavoritesBarView>();

    private MainViewModel? _boundVm;
    private WrapPanel? _panel;
    private TabControl? _tabControl;
    private Button? _addButton;
    private NumericUpDown? _columnsBox;
    private FavoriteCommandCategory _selectedPaletteCategory = FavoriteCommandCategory.Air;
    private FavoriteDisplayEntry? _pendingDragFavorite;
    private FavoriteDisplayEntry? _activeDragFavorite;
    private FavoriteDisplayEntry? _lastDragTarget;
    private IPointer? _capturedPointer;
    private Point _dragStartPoint;
    private DateTime _dragPressUtc;
    private DateTime _lastDragReorderUtc = DateTime.MinValue;
    private HeldButtonLatch _favoriteDragLatch;
    private bool _suppressNextFavoriteClick;
    private bool _suppressPaletteTabFeedback;
    private readonly List<Flyout> _openEditorFlyouts = [];
    private bool _rebuildPending;

    private static readonly TimeSpan DragHoldDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan DragReorderDebounce = TimeSpan.FromMilliseconds(175);
    private const double DragStartDistance = 6;

    public bool IsPaletteMode
    {
        get => GetValue(IsPaletteModeProperty);
        set => SetValue(IsPaletteModeProperty, value);
    }

    public FavoritesBarView()
    {
        InitializeComponent();
        AddHandler(PointerMovedEvent, OnFavoritePointerMoved, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnFavoritePointerReleased, RoutingStrategies.Tunnel);
        AddHandler(PointerCaptureLostEvent, OnFavoritePointerCaptureLost, RoutingStrategies.Tunnel);
        RebuildRoot();
    }

    static FavoritesBarView()
    {
        IsPaletteModeProperty.Changed.AddClassHandler<FavoritesBarView>((view, _) => view.RebuildRoot());
    }

    /// <summary>
    /// The clock the drag-to-reorder hold delay reads; tests advance it by hand past the hold without waiting on wall time.
    /// </summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    internal bool IsEditorFlyoutOpen => _openEditorFlyouts.Count > 0;

    internal IReadOnlyList<Flyout> OpenEditorFlyouts => _openEditorFlyouts;

    public void OpenAddFlyoutForCommand(string commandText)
    {
        if (_addButton is null)
        {
            return;
        }

        ShowAddFlyout(_addButton, commandText, GetActiveAddCategory());
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_boundVm is not null)
        {
            _boundVm.DisplayFavorites.CollectionChanged -= OnFavoritesChanged;
            _boundVm.PropertyChanged -= OnViewModelPropertyChanged;
            _boundVm = null;
        }

        if (DataContext is MainViewModel vm)
        {
            _boundVm = vm;
            vm.DisplayFavorites.CollectionChanged += OnFavoritesChanged;
            vm.PropertyChanged += OnViewModelPropertyChanged;
            _columnsBox?.Value = vm.Preferences.FavoritePanelColumns;
            RebuildButtons();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        if (_boundVm is not null)
        {
            _boundVm.DisplayFavorites.CollectionChanged -= OnFavoritesChanged;
            _boundVm.PropertyChanged -= OnViewModelPropertyChanged;
            _boundVm = null;
        }
    }

    private void OnFavoritesChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildButtons();

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.SelectedAircraft))
        {
            return;
        }

        // The palette tab follows the selection: a ground aircraft brings up Ground, an airborne
        // one Air. Vehicle and Airport are only ever picked by hand, and a hand-picked tab is left
        // alone by every other rebuild (#364) — only the next selection change moves it. The
        // category is set before the rebuild below, which restores it onto the fresh TabItems.
        if (IsPaletteMode && _boundVm?.SelectedAircraft is { } selected)
        {
            _selectedPaletteCategory = selected.IsOnGround ? FavoriteCommandCategory.Ground : FavoriteCommandCategory.Air;
        }

        RebuildButtons();
    }

    private void RebuildRoot()
    {
        _panel = null;
        _tabControl = null;
        _addButton = null;
        _columnsBox = null;

        if (IsPaletteMode)
        {
            Content = CreatePaletteRoot();
        }
        else
        {
            _panel = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            Content = _panel;
        }

        RebuildButtons();
    }

    private DockPanel CreatePaletteRoot()
    {
        var root = new DockPanel { Margin = new Thickness(8) };

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = false };
        DockPanel.SetDock(header, Dock.Top);

        var title = new TextBlock
        {
            Text = "Favorites",
            FontSize = 14,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ThemeBrush.SetForegroundKey(title, ThemeKeys.Text);
        DockPanel.SetDock(title, Dock.Left);
        header.Children.Add(title);

        var columnsLabel = new TextBlock
        {
            Text = "Cols",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 4, 0),
        };
        ThemeBrush.SetForegroundKey(columnsLabel, ThemeKeys.TextSubtle);
        DockPanel.SetDock(columnsLabel, Dock.Right);
        header.Children.Add(columnsLabel);

        _columnsBox = new NumericUpDown
        {
            Value = DataContext is MainViewModel vm ? vm.Preferences.FavoritePanelColumns : 6,
            Minimum = 1,
            Maximum = 20,
            Increment = 1,
            FormatString = "0",
            // The Fluent spinner's two RepeatButtons alone need 68px; anything narrower hides the
            // value text and clips the decrease button outside the border (issue #359).
            Width = 100,
            Margin = new Thickness(8, 0, 0, 0),
        };
        _columnsBox.ValueChanged += OnPanelColumnsChanged;
        DockPanel.SetDock(_columnsBox, Dock.Right);
        header.Children.Add(_columnsBox);

        Button blankButton = CreateAddBlankButton();
        blankButton.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(blankButton, Dock.Right);
        header.Children.Add(blankButton);

        Button batchButton = CreateBatchButton();
        batchButton.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(batchButton, Dock.Right);
        header.Children.Add(batchButton);

        Button addButton = CreateAddButton();
        addButton.Content = "Add";
        addButton.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(addButton, Dock.Right);
        header.Children.Add(addButton);

        Button exportButton = CreateExportButton();
        DockPanel.SetDock(exportButton, Dock.Right);
        header.Children.Add(exportButton);

        Button importButton = CreateImportButton();
        DockPanel.SetDock(importButton, Dock.Right);
        header.Children.Add(importButton);

        Button setsButton = CreateSetsButton();
        DockPanel.SetDock(setsButton, Dock.Right);
        header.Children.Add(setsButton);

        root.Children.Add(header);

        _tabControl = new TabControl();
        _tabControl.SelectionChanged += OnPaletteTabChanged;
        root.Children.Add(_tabControl);

        return root;
    }

    /// <summary>Whether the inline bar draws a button for the favorite: real favorites ticked for the bar only.</summary>
    private static bool IsShownOnBar(FavoriteCommand favorite) => (!favorite.IsSpacer) && favorite.ShowOnBar;

    private void RebuildButtons()
    {
        // A rebuild re-creates the buttons an open editor flyout is anchored to, which closes it and
        // discards what the user typed (#1354); it runs once the last editor flyout closes. A flyout
        // whose Closed never arrived is dropped first, so it cannot hold the rebuild back for good.
        int staleFlyouts = _openEditorFlyouts.RemoveAll(f => !f.IsOpen);
        if (staleFlyouts > 0)
        {
            Log.DroppedFavoritesEditorFlyoutSThat(staleFlyouts);
            _rebuildPending = false;
        }

        if (IsEditorFlyoutOpen)
        {
            _rebuildPending = true;
            return;
        }

        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (IsPaletteMode)
        {
            RebuildPaletteButtons(vm);
            return;
        }

        if (_panel is null)
        {
            return;
        }

        _panel.Children.Clear();

        foreach (FavoriteDisplayEntry? entry in vm.DisplayFavorites.Where(f => IsShownOnBar(f.Favorite)))
        {
            Button btn = CreateFavoriteButton(entry);
            _panel.Children.Add(btn);
        }

        Button setsButton = CreateSetsButton();
        setsButton.Margin = new Thickness(0, 0, 4, 4);
        _panel.Children.Add(setsButton);

        _panel.Children.Add(CreateOpenPanelButton());
        _panel.Children.Add(CreateAddButton());
    }

    private void RebuildPaletteButtons(MainViewModel vm)
    {
        if (_tabControl is null)
        {
            return;
        }

        // The TabControl auto-selects the first item added after Items.Clear(), which would fire
        // SelectionChanged and overwrite _selectedPaletteCategory with Air mid-rebuild (#364), so
        // feedback is suppressed and the remembered tab is pushed explicitly once all four exist.
        _suppressPaletteTabFeedback = true;
        try
        {
            _tabControl.Items.Clear();

            TabItem? selectedTab = null;
            foreach (FavoriteCommandCategory category in PaletteCategories)
            {
                var panel = new UniformGrid { Columns = GetPanelColumns(vm), Margin = new Thickness(8) };

                foreach (FavoriteDisplayEntry? entry in vm.DisplayFavorites.Where(f => IsShownInTab(f.Favorite, category)))
                {
                    panel.Children.Add(entry.Favorite.IsSpacer ? CreateBlankSlot(entry) : CreateFavoriteButton(entry));
                }

                var scroll = new ScrollViewer
                {
                    Content = panel,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                };
                var tab = new TabItem { Header = category.ToString(), Content = scroll };
                if (category == _selectedPaletteCategory)
                {
                    selectedTab = tab;
                }
                _tabControl.Items.Add(tab);
            }

            _tabControl.SelectedItem = selectedTab ?? _tabControl.Items.OfType<TabItem>().First();
        }
        finally
        {
            _suppressPaletteTabFeedback = false;
        }
    }

    private Button CreateFavoriteButton(FavoriteDisplayEntry entry)
    {
        FavoriteCommand fav = entry.Favorite;
        double height = GetButtonHeight(fav);
        var btn = new Button
        {
            Content = new TextBlock
            {
                Text = fav.Label,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 2,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Tag = entry,
            // In the palette the button fills its UniformGrid cell edge to edge, so the row reads
            // as a strip separated only by the 1px borders; the inline bar keeps its 4px gaps. The
            // per-favorite height survives as a floor on the (uniform) row height.
            Margin = IsPaletteMode ? new Thickness(0) : new Thickness(0, 0, 4, 4),
            Padding = IsPaletteMode ? new Thickness(6, 2) : new Thickness(8, 2),
            FontSize = IsPaletteMode ? 13 : 12,
            FontWeight = FontWeight.SemiBold,
            Width = double.NaN,
            Height = double.NaN,
            MinWidth = 0,
            MinHeight = IsPaletteMode ? height : 0,
            Background = ParseBrush(fav.BackgroundColor, FavoriteCommandDefaults.BackgroundColor),
            Foreground = ParseBrush(fav.TextColor, FavoriteCommandDefaults.TextColor),
            BorderBrush = Brushes.Black, // a favorite is the user's own color pair; its black rim stays
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };

        if (IsPaletteMode)
        {
            btn.HorizontalAlignment = HorizontalAlignment.Stretch;
            btn.VerticalAlignment = VerticalAlignment.Stretch;
        }

        ToolTip.SetTip(btn, BuildFavoriteToolTip(fav));

        btn.AddHandler(PointerPressedEvent, OnFavoritePointerPressed, RoutingStrategies.Tunnel);
        btn.Click += OnFavoriteClick;

        return btn;
    }

    /// <summary>
    /// Builds the placeholder button for a spacer favorite. Spacers are shown in the palette only
    /// (the inline bar filters them out), so the slot always fills its UniformGrid cell.
    /// </summary>
    private Button CreateBlankSlot(FavoriteDisplayEntry entry)
    {
        FavoriteCommand fav = entry.Favorite;
        double height = GetButtonHeight(fav);
        var btn = new Button
        {
            Tag = entry,
            Margin = new Thickness(0),
            Padding = new Thickness(0),
            Width = double.NaN,
            Height = double.NaN,
            MinWidth = 0,
            MinHeight = height,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        ThemeBrush.SetBorderBrushKey(btn, ThemeKeys.Border);

        ToolTip.SetTip(btn, "Blank slot\nRight-click: edit or delete");
        btn.AddHandler(PointerPressedEvent, OnFavoritePointerPressed, RoutingStrategies.Tunnel);
        btn.Click += OnFavoriteClick;
        return btn;
    }

    private Button CreateOpenPanelButton()
    {
        var btn = new Button
        {
            Content = "Panel",
            Margin = new Thickness(0, 0, 4, 4),
            Padding = new Thickness(8, 2),
            FontSize = 12,
        };

        ToolTip.SetTip(btn, "Open the favorites panel");
        btn.Click += OnOpenPanelClick;
        return btn;
    }

    private Button CreateAddButton()
    {
        var btn = new Button
        {
            Content = "+",
            Margin = new Thickness(0, 0, 0, 4),
            Padding = new Thickness(8, 2),
            FontSize = 12,
            FontWeight = FontWeight.Bold,
        };

        ToolTip.SetTip(btn, "Add a favorite command");
        btn.Click += OnAddClick;

        _addButton = btn;
        return btn;
    }

    private Button CreateAddBlankButton()
    {
        var btn = new Button
        {
            Content = "Blank",
            Padding = new Thickness(8, 2),
            FontSize = 12,
        };

        ToolTip.SetTip(btn, "Add a blank slot to the active category");
        btn.Click += OnAddBlankClick;
        return btn;
    }

    private Button CreateBatchButton()
    {
        var btn = new Button
        {
            Content = "Batch",
            Padding = new Thickness(8, 2),
            FontSize = 12,
        };

        ToolTip.SetTip(btn, "Add multiple blank slots to the active category");
        btn.Click += OnBatchClick;
        return btn;
    }

    private Button CreateSetsButton()
    {
        var btn = new Button
        {
            Content = "Sets",
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(8, 2),
            FontSize = 12,
        };

        ToolTip.SetTip(btn, "Load, unload or order favorite sets, or open the sets editor");
        btn.Click += OnSetsClick;
        return btn;
    }

    private void OnSetsClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || DataContext is not MainViewModel vm)
        {
            return;
        }

        // Built fresh on every open and refilled in place after every toggle or move, so the rows always
        // reflect the current order and loaded state; no persistent subscription needed.
        var flyout = new MenuFlyout();
        FillSetsFlyout(flyout, vm, () => OpenFavoritesEditor(vm));
        flyout.ShowAt(btn);
    }

    /// <summary>
    /// Fills the Sets flyout: one row per <see cref="MainViewModel.FavoriteSetRows"/> entry in bar order, each
    /// ending in ▲/▼ buttons that move it, then a separator and "Manage sets…".
    /// </summary>
    /// <param name="flyout">The flyout to fill; its items are replaced.</param>
    /// <param name="vm">The view model whose rows are listed and changed.</param>
    /// <param name="openEditor">Opens the Favorites Editor ("Manage sets…").</param>
    public static void FillSetsFlyout(MenuFlyout flyout, MainViewModel vm, Action openEditor)
    {
        flyout.Items.Clear();
        foreach (FavoriteSetRow row in vm.FavoriteSetRows)
        {
            flyout.Items.Add(CreateSetRow(flyout, vm, row, openEditor));
        }

        flyout.Items.Add(new Separator());
        var manage = new MenuItem { Header = "Manage sets…" };
        manage.Click += (_, _) => openEditor();
        flyout.Items.Add(manage);
    }

    /// <summary>
    /// One set row: check mark, label and ▲/▼. The row text loads or unloads a named set and turns Global on or off; an
    /// airport or scenario row has a dimmed check and its text does nothing. The flyout stays open throughout.
    /// </summary>
    private static MenuItem CreateSetRow(MenuFlyout flyout, MainViewModel vm, FavoriteSetRow row, Action openEditor)
    {
        var check = new TextBlock
        {
            Text = row.IsLoaded ? "✓" : "",
            Width = 16,
            Opacity = row.CanToggle ? 1 : 0.4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var label = new TextBlock
        {
            Text = row.Label,
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Button up = CreateMoveSetButton("▲", row.CanMoveUp, "Move this set earlier on the bar");
        Button down = CreateMoveSetButton("▼", row.CanMoveDown, "Move this set later on the bar");

        // A transparent panel under the buttons takes the press even on a disabled button. A row click that
        // began with a press there never toggles the row's loading; a keyboard click on the row still does.
        var arrows = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            Background = Brushes.Transparent,
        };
        arrows.Children.Add(up);
        arrows.Children.Add(down);
        bool pressedOnArrows = false;
        arrows.AddHandler(InputElement.PointerPressedEvent, (_, _) => pressedOnArrows = true, handledEventsToo: true);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), MinWidth = 200 };
        Grid.SetColumn(label, 1);
        Grid.SetColumn(arrows, 2);
        header.Children.Add(check);
        header.Children.Add(label);
        header.Children.Add(arrows);

        var item = new MenuItem { Header = header, StaysOpenOnClick = true };
        // A press released off the arrows raises no row Click, so the flag would outlive it; a keyboard
        // click always follows a KeyDown, which clears it first.
        item.AddHandler(InputElement.KeyDownEvent, (_, _) => pressedOnArrows = false, RoutingStrategies.Tunnel, handledEventsToo: true);
        item.Click += (_, e) =>
        {
            e.Handled = true;
            bool fromArrows = pressedOnArrows;
            pressedOnArrows = false;
            if (!row.CanToggle || fromArrows)
            {
                return;
            }

            vm.ToggleFavoriteSetRow(row.Entry);
            FillSetsFlyout(flyout, vm, openEditor);
        };
        up.Click += (_, e) => MoveSet(e, -1);
        down.Click += (_, e) => MoveSet(e, 1);
        return item;

        void MoveSet(RoutedEventArgs e, int step)
        {
            e.Handled = true;
            vm.MoveFavoriteSet(row.Entry, step);
            FillSetsFlyout(flyout, vm, openEditor);
        }
    }

    private static Button CreateMoveSetButton(string glyph, bool isEnabled, string tip)
    {
        var btn = new Button
        {
            Content = glyph,
            IsEnabled = isEnabled,
            FontSize = 9,
            Padding = new Thickness(4, 0),
            MinWidth = 0,
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(btn, tip);
        return btn;
    }

    private void OpenFavoritesEditor(MainViewModel vm)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        var editor = new FavoritesEditorWindow(vm.Preferences, vm.FavoriteStore);
        _ = DialogPresenter.ShowModalAsync(editor, owner);
    }

    private Button CreateImportButton()
    {
        var btn = new Button
        {
            Name = "FavoritesImportButton",
            Content = "Import",
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(8, 2),
            FontSize = 12,
        };

        ToolTip.SetTip(btn, "Import favorites from a shared file");
        btn.Click += (_, _) => OpenImportExport(ImportExportTab.Import);
        return btn;
    }

    private Button CreateExportButton()
    {
        var btn = new Button
        {
            Name = "FavoritesExportButton",
            Content = "Export",
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(8, 2),
            FontSize = 12,
        };

        ToolTip.SetTip(btn, "Export favorites to a file to share");
        btn.Click += (_, _) => OpenImportExport(ImportExportTab.Export);
        return btn;
    }

    // Opens the Import / Export hub with favorites ticked; an import applies at once and the live views follow it.
    private async void OpenImportExport(ImportExportTab initialTab)
    {
        if ((DataContext is not MainViewModel vm) || (TopLevel.GetTopLevel(this) is not Window owner))
        {
            return;
        }

        try
        {
            await ImportExportWindow.ShowLiveAsync(owner, vm, new HashSet<SettingsItemType> { SettingsItemType.Favorites }, initialTab);
        }
        catch (Exception ex)
        {
            Log.TheFavoritesBarSImportExport(ex);
        }
    }

    private void OnFavoritePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not FavoriteDisplayEntry entry)
        {
            return;
        }

        PointerPointProperties props = e.GetCurrentPoint(btn).Properties;

        // Right-click → edit flyout
        if (props.IsRightButtonPressed)
        {
            ClearFavoriteDragState();
            e.Handled = true;
            if (entry.Favorite.IsSpacer)
            {
                ShowEditBlankFlyout(btn, entry);
            }
            else
            {
                ShowEditFlyout(btn, entry);
            }
            return;
        }

        // Ctrl+Left-click → append to input
        if (!entry.Favorite.IsSpacer && props.IsLeftButtonPressed && PlatformHelper.HasActionModifier(e.KeyModifiers))
        {
            ClearFavoriteDragState();
            e.Handled = true;
            if (DataContext is MainViewModel vm)
            {
                vm.AppendFavoriteToInput(entry.Favorite);
            }
            return;
        }

        if (props.IsLeftButtonPressed)
        {
            // Record a *pending* drag but do NOT capture the pointer yet. Capturing on every press
            // stole the click from the underlying Button (the CaptureLost cascade released the
            // button's own capture), so plain clicks did nothing (#287). Capture is deferred to the
            // moment a drag actually activates in OnFavoritePointerMoved.
            _pendingDragFavorite = entry;
            _favoriteDragLatch.Reset();
            _activeDragFavorite = null;
            _lastDragTarget = null;
            _dragStartPoint = e.GetPosition(this);
            _dragPressUtc = UtcNow();
            _lastDragReorderUtc = DateTime.MinValue;
        }
    }

    private void OnFavoriteClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not FavoriteDisplayEntry entry)
        {
            return;
        }

        if (_suppressNextFavoriteClick)
        {
            _suppressNextFavoriteClick = false;
            return;
        }

        if (!entry.Favorite.IsSpacer && DataContext is MainViewModel vm)
        {
            _ = vm.ExecuteFavoriteAsync(entry.Favorite);
        }
    }

    private void OnAddClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn)
        {
            return;
        }

        ShowAddFlyout(btn, string.Empty, GetActiveAddCategory());
    }

    /// <summary>
    /// Adds a blank to the set the bar shows. With several sets visible it asks which set(s) instead; with none it goes
    /// to Global, which is then shown.
    /// </summary>
    private void OnAddBlankClick(object? sender, RoutedEventArgs e)
    {
        if ((sender is not Button btn) || (DataContext is not MainViewModel vm))
        {
            return;
        }

        FavoriteCommand blank = CreateBlankFavorite(GetActiveAddCategory(), FavoriteCommandDefaults.ButtonHeight);
        List<string> visible = vm.VisibleFavoriteSetIds();
        if (visible.Count > 1)
        {
            ShowBlankSetPickerFlyout(btn, vm, blank);
            return;
        }

        vm.AddFavorite(blank, DefaultAddSetIds(vm, visible));
    }

    /// <summary>
    /// The sets an add flyout's In list starts ticked: the sole visible set, Global when no set is visible, and none
    /// when several are visible, so the user picks.
    /// </summary>
    private static List<string> DefaultAddSetIds(MainViewModel vm) => DefaultAddSetIds(vm, vm.VisibleFavoriteSetIds());

    /// <summary><see cref="DefaultAddSetIds(MainViewModel)"/> for an already-read <paramref name="visible"/> list.</summary>
    private static List<string> DefaultAddSetIds(MainViewModel vm, List<string> visible)
    {
        return visible.Count switch
        {
            0 => [vm.FavoriteStore.GlobalSet.Id],
            1 => visible,
            _ => [],
        };
    }

    /// <summary>Asks which set(s) a new blank goes to: Add (enabled once a set is ticked) adds it there, Cancel adds nothing.</summary>
    private void ShowBlankSetPickerFlyout(Button target, MainViewModel vm, FavoriteCommand blank)
    {
        var containerPicker = new FavoriteContainerPicker(vm, checkedSetIds: []);
        var addBtn = new Button { Content = "Add" };
        BindSaveToContainers(addBtn, containerPicker);
        var cancelBtn = new Button { Content = "Cancel" };

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(0, 4, 0, 0),
        };
        buttonRow.Children.Add(addBtn);
        buttonRow.Children.Add(cancelBtn);

        var panel = new StackPanel { Width = 220 };
        panel.Children.Add(
            new TextBlock
            {
                Text = "Add Blank",
                FontWeight = FontWeight.Bold,
                Margin = new Thickness(0, 0, 0, 8),
            }
        );
        panel.Children.Add(CreateLabeledControl("In", containerPicker.Control));
        panel.Children.Add(buttonRow);

        var flyout = new Flyout { Content = panel, Placement = PlacementMode.Top };
        addBtn.Click += (_, _) =>
        {
            vm.AddFavorite(blank, containerPicker.ResolveSelectedSetIds(vm));
            flyout.Hide();
        };
        cancelBtn.Click += (_, _) => flyout.Hide();

        ShowEditorFlyout(flyout, target);
    }

    private void OnBatchClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn)
        {
            return;
        }

        ShowBatchFlyout(btn, GetActiveAddCategory());
    }

    private void OnOpenPanelClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        FavoritesPanelWindow.ShowOrActivate(vm);
    }

    private void OnPaletteTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressPaletteTabFeedback)
        {
            return;
        }

        if (
            _tabControl?.SelectedItem is TabItem { Header: string header }
            && Enum.TryParse<FavoriteCommandCategory>(header, out FavoriteCommandCategory category)
        )
        {
            _selectedPaletteCategory = category;
        }
    }

    private void OnPanelColumnsChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (!IsPaletteMode || DataContext is not MainViewModel vm || sender is not NumericUpDown box)
        {
            return;
        }

        int columns = Math.Clamp((int)Math.Round((double)(box.Value ?? 6)), 1, 20);
        if (columns == vm.Preferences.FavoritePanelColumns)
        {
            return;
        }

        vm.Preferences.SetFavoritePanelColumns(columns);
        RebuildButtons();
    }

    private void OnFavoritePointerMoved(object? sender, PointerEventArgs e)
    {
        FavoriteDisplayEntry? dragged = _activeDragFavorite ?? _pendingDragFavorite;
        if (dragged is null || DataContext is not MainViewModel vm)
        {
            return;
        }

        PointerPoint pointer = e.GetCurrentPoint(this);
        if (_favoriteDragLatch.ReleasedElsewhere(pointer.Properties))
        {
            EndFavoriteDrag();
            return;
        }

        DateTime now = UtcNow();
        Point currentPoint = e.GetPosition(this);
        if (_activeDragFavorite is null)
        {
            Point distance = currentPoint - _dragStartPoint;
            if (now - _dragPressUtc < DragHoldDelay || Math.Abs(distance.X) < DragStartDistance && Math.Abs(distance.Y) < DragStartDistance)
            {
                return;
            }

            _activeDragFavorite = dragged;
            _suppressNextFavoriteClick = true;

            // Now that this is a real drag (past the hold delay + move threshold), capture the
            // pointer so reorder moves keep flowing even if it leaves a button. The click is already
            // suppressed above, so stealing the button's capture here no longer loses a click.
            _capturedPointer = e.Pointer;
            e.Pointer.Capture(this);
        }

        if (now - _lastDragReorderUtc < DragReorderDebounce)
        {
            e.Handled = true;
            return;
        }

        FavoriteDisplayEntry? target = FindFavoriteAt(currentPoint);
        if (target is null || target == dragged || target == _lastDragTarget)
        {
            e.Handled = true;
            return;
        }

        var reorderContext = GetReorderContext(vm, GetShowingTab(dragged.Favorite)).ToList();
        int draggedIndex = reorderContext.IndexOf(dragged);
        int targetIndex = reorderContext.IndexOf(target);
        if (draggedIndex < 0 || targetIndex < 0)
        {
            e.Handled = true;
            return;
        }

        if (targetIndex < draggedIndex)
        {
            vm.MoveFavoriteBefore(dragged, target);
        }
        else
        {
            vm.MoveFavoriteAfter(dragged, target);
        }

        _lastDragTarget = target;
        _lastDragReorderUtc = now;
        e.Handled = true;
    }

    private void OnFavoritePointerReleased(object? sender, PointerReleasedEventArgs e) => EndFavoriteDrag();

    private void OnFavoritePointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) => EndFavoriteDrag();

    // The hit test returns the topmost visual under the pointer (a button's content presenter), so the button is found
    // among its visual ancestors.
    private FavoriteDisplayEntry? FindFavoriteAt(Point point) =>
        this.GetVisualAt(point)
            ?.GetSelfAndVisualAncestors()
            .OfType<Button>()
            .Select(button => button.Tag)
            .OfType<FavoriteDisplayEntry>()
            .FirstOrDefault();

    private void EndFavoriteDrag()
    {
        if (_activeDragFavorite is not null)
        {
            _suppressNextFavoriteClick = true;
        }

        ClearFavoriteDragState();
    }

    private void ClearFavoriteDragState()
    {
        _pendingDragFavorite = null;
        _activeDragFavorite = null;
        _lastDragTarget = null;
        _capturedPointer?.Capture(null);
        _capturedPointer = null;
        _favoriteDragLatch.Reset();
    }

    private void ShowAddFlyout(Button target, string prefillCommand, FavoriteCommandCategory category)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        var labelBox = new TextBox
        {
            PlaceholderText = "Label (e.g. FH 270)",
            Width = 200,
            Margin = new Thickness(0, 0, 0, 4),
        };
        var commandBox = new TextBox
        {
            Text = prefillCommand,
            PlaceholderText = CommandPlaceholder,
            Width = 200,
            Margin = new Thickness(0, 0, 0, 4),
        };
        var groundCommandBox = new TextBox
        {
            PlaceholderText = "Ground command override (optional)",
            Width = 200,
            Margin = new Thickness(0, 0, 0, 4),
        };
        ComboBox categoryBox = CreateCategoryBox(category);
        ColorPicker backgroundPicker = CreateColorPicker(FavoriteCommandDefaults.BackgroundColor);
        ColorPicker textPicker = CreateColorPicker(FavoriteCommandDefaults.TextColor);
        NumericUpDown heightBox = CreateDimensionBox(FavoriteCommandDefaults.ButtonHeight, 24, 72);
        var containerPicker = new FavoriteContainerPicker(vm, checkedSetIds: DefaultAddSetIds(vm));

        var saveBtn = new Button { Content = "Add", Margin = new Thickness(0, 4, 0, 0) };
        BindSaveToContainers(saveBtn, containerPicker);

        StackPanel panel = CreateEditorPanel(
            "Add Favorite",
            labelBox,
            commandBox,
            groundCommandBox,
            categoryBox,
            backgroundPicker,
            textPicker,
            heightBox,
            containerPicker,
            saveBtn
        );

        var flyout = new Flyout { Content = panel, Placement = PlacementMode.Top };

        saveBtn.Click += (_, _) =>
        {
            string label = labelBox.Text?.Trim() ?? "";
            string cmdText = commandBox.Text?.Trim() ?? "";
            if (string.IsNullOrEmpty(label) || string.IsNullOrEmpty(cmdText))
            {
                return;
            }

            var fav = new FavoriteCommand
            {
                Id = vm.FavoriteStore.NewFavoriteId(),
                Label = label,
                CommandText = cmdText,
                GroundCommandText = groundCommandBox.Text?.Trim() ?? "",
                Category = categoryBox.SelectedItem is FavoriteCommandCategory selected ? selected : category,
                BackgroundColor = ToHex(backgroundPicker.Color),
                TextColor = ToHex(textPicker.Color),
                ButtonHeight = GetDimensionValue(heightBox, FavoriteCommandDefaults.ButtonHeight),
                ShowOnBar = true,
            };

            vm.AddFavorite(fav, containerPicker.ResolveSelectedSetIds(vm));
            flyout.Hide();
        };

        ShowEditorFlyout(flyout, target);
    }

    private void ShowEditFlyout(Button target, FavoriteDisplayEntry entry)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        FavoriteCommand fav = entry.Favorite;
        // Read once, when the flyout opens: a selection change while it is open moves the active tab
        // at once, but the rebuild that shows the new tab waits until the flyout closes.
        FavoriteCommandCategory showingTab = GetShowingTab(fav);
        var labelBox = new TextBox
        {
            Text = fav.Label,
            Width = 200,
            Margin = new Thickness(0, 0, 0, 4),
        };
        var commandBox = new TextBox
        {
            Text = fav.CommandText,
            PlaceholderText = CommandPlaceholder,
            Width = 200,
            Margin = new Thickness(0, 0, 0, 4),
        };
        var groundCommandBox = new TextBox
        {
            Text = fav.GroundCommandText,
            Width = 200,
            Margin = new Thickness(0, 0, 0, 4),
        };
        ComboBox categoryBox = CreateCategoryBox(NormalizeCategory(fav));
        ColorPicker backgroundPicker = CreateColorPicker(GetFavoriteBackgroundColor(fav));
        ColorPicker textPicker = CreateColorPicker(GetFavoriteTextColor(fav));
        NumericUpDown heightBox = CreateDimensionBox(GetButtonHeight(fav), 24, 72);
        var containerPicker = new FavoriteContainerPicker(vm, vm.GetFavoriteMembership(fav.Id));

        Button deleteBtn = CreateDeleteButton();
        var saveBtn = new Button { Content = "Save", HorizontalAlignment = HorizontalAlignment.Right };
        BindSaveToContainers(saveBtn, containerPicker);
        Button moveLeftBtn = CreateSmallActionButton("Move Left");
        Button moveRightBtn = CreateSmallActionButton("Move Right");
        Button insertBeforeBtn = CreateInsertBlankButton("Blank Before");
        Button insertAfterBtn = CreateInsertBlankButton("Blank After");
        StackPanel footer = CreateEditFooter(deleteBtn, saveBtn, moveLeftBtn, moveRightBtn, insertBeforeBtn, insertAfterBtn);

        StackPanel panel = CreateEditorPanel(
            "Edit Favorite",
            labelBox,
            commandBox,
            groundCommandBox,
            categoryBox,
            backgroundPicker,
            textPicker,
            heightBox,
            containerPicker,
            footer
        );
        CheckBox showOnBarBox = AddShowOnBarCheckBox(panel, fav);

        var flyout = new Flyout { Content = panel, Placement = PlacementMode.Top };
        AddCopyPasteRow(footer, vm, entry, flyout);
        AddDeleteSettingsButton(footer, vm, entry, flyout);

        saveBtn.Click += (_, _) =>
        {
            string label = labelBox.Text?.Trim() ?? "";
            string cmdText = commandBox.Text?.Trim() ?? "";
            if (string.IsNullOrEmpty(label) || string.IsNullOrEmpty(cmdText))
            {
                return;
            }

            var updated = new FavoriteCommand
            {
                Id = fav.Id,
                Label = label,
                CommandText = cmdText,
                GroundCommandText = groundCommandBox.Text?.Trim() ?? "",
                Category = categoryBox.SelectedItem is FavoriteCommandCategory selected ? selected : NormalizeCategory(fav),
                BackgroundColor = ToHex(backgroundPicker.Color),
                TextColor = ToHex(textPicker.Color),
                ButtonHeight = GetDimensionValue(heightBox, GetButtonHeight(fav)),
                ShowOnBar = showOnBarBox.IsChecked ?? true,
            };

            vm.UpdateFavorite(updated, containerPicker.ResolveSelectedSetIds(vm));
            flyout.Hide();
        };

        deleteBtn.Click += (_, _) =>
        {
            vm.DeleteFavorite(fav.Id);
            flyout.Hide();
        };

        insertBeforeBtn.Click += (_, _) =>
        {
            vm.InsertBlankBefore(entry, CreateBlankFavorite(showingTab, GetButtonHeight(fav)));
            flyout.Hide();
        };

        insertAfterBtn.Click += (_, _) =>
        {
            vm.InsertBlankAfter(entry, CreateBlankFavorite(showingTab, GetButtonHeight(fav)));
            flyout.Hide();
        };

        moveLeftBtn.Click += (_, _) => MoveFavorite(entry, showingTab, direction: -1, flyout);
        moveRightBtn.Click += (_, _) => MoveFavorite(entry, showingTab, direction: 1, flyout);

        ShowEditorFlyout(flyout, target);
    }

    private void ShowEditBlankFlyout(Button target, FavoriteDisplayEntry entry)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        FavoriteCommand fav = entry.Favorite;
        FavoriteCommandCategory showingTab = GetShowingTab(fav);
        var labelBox = new TextBox
        {
            PlaceholderText = "Label (leave blank for spacer)",
            Width = 200,
            Margin = new Thickness(0, 0, 0, 4),
        };
        var commandBox = new TextBox
        {
            PlaceholderText = "Command text",
            Width = 200,
            Margin = new Thickness(0, 0, 0, 4),
        };
        var groundCommandBox = new TextBox
        {
            PlaceholderText = "Ground command override (optional)",
            Width = 200,
            Margin = new Thickness(0, 0, 0, 4),
        };
        ComboBox categoryBox = CreateCategoryBox(NormalizeCategory(fav));
        ColorPicker backgroundPicker = CreateColorPicker(FavoriteCommandDefaults.BackgroundColor);
        ColorPicker textPicker = CreateColorPicker(FavoriteCommandDefaults.TextColor);
        NumericUpDown heightBox = CreateDimensionBox(GetButtonHeight(fav), 24, 72);
        var containerPicker = new FavoriteContainerPicker(vm, vm.GetFavoriteMembership(fav.Id));
        Button deleteBtn = CreateDeleteButton();
        var saveBtn = new Button { Content = "Save", HorizontalAlignment = HorizontalAlignment.Right };
        BindSaveToContainers(saveBtn, containerPicker);
        Button moveLeftBtn = CreateSmallActionButton("Move Left");
        Button moveRightBtn = CreateSmallActionButton("Move Right");
        Button insertBeforeBtn = CreateInsertBlankButton("Blank Before");
        Button insertAfterBtn = CreateInsertBlankButton("Blank After");
        StackPanel footer = CreateEditFooter(deleteBtn, saveBtn, moveLeftBtn, moveRightBtn, insertBeforeBtn, insertAfterBtn);

        StackPanel panel = CreateEditorPanel(
            "Edit Slot",
            labelBox,
            commandBox,
            groundCommandBox,
            categoryBox,
            backgroundPicker,
            textPicker,
            heightBox,
            containerPicker,
            footer
        );

        var flyout = new Flyout { Content = panel, Placement = PlacementMode.Top };
        AddCopyPasteRow(footer, vm, entry, flyout);

        saveBtn.Click += (_, _) =>
        {
            string label = labelBox.Text?.Trim() ?? "";
            string cmdText = commandBox.Text?.Trim() ?? "";
            bool isFavorite = !string.IsNullOrEmpty(label) && !string.IsNullOrEmpty(cmdText);
            var updated = new FavoriteCommand
            {
                Id = fav.Id,
                IsSpacer = !isFavorite,
                Label = isFavorite ? label : "",
                CommandText = isFavorite ? cmdText : "",
                GroundCommandText = isFavorite ? groundCommandBox.Text?.Trim() ?? "" : "",
                Category = categoryBox.SelectedItem is FavoriteCommandCategory selected ? selected : NormalizeCategory(fav),
                BackgroundColor = isFavorite ? ToHex(backgroundPicker.Color) : FavoriteCommandDefaults.BackgroundColor,
                TextColor = isFavorite ? ToHex(textPicker.Color) : FavoriteCommandDefaults.TextColor,
                ButtonHeight = GetDimensionValue(heightBox, GetButtonHeight(fav)),
                ShowOnBar = fav.ShowOnBar,
            };

            vm.UpdateFavorite(updated, containerPicker.ResolveSelectedSetIds(vm));
            flyout.Hide();
        };

        deleteBtn.Click += (_, _) =>
        {
            vm.DeleteFavorite(fav.Id);
            flyout.Hide();
        };

        insertBeforeBtn.Click += (_, _) =>
        {
            vm.InsertBlankBefore(entry, CreateBlankFavorite(showingTab, GetButtonHeight(fav)));
            flyout.Hide();
        };

        insertAfterBtn.Click += (_, _) =>
        {
            vm.InsertBlankAfter(entry, CreateBlankFavorite(showingTab, GetButtonHeight(fav)));
            flyout.Hide();
        };

        moveLeftBtn.Click += (_, _) => MoveFavorite(entry, showingTab, direction: -1, flyout);
        moveRightBtn.Click += (_, _) => MoveFavorite(entry, showingTab, direction: 1, flyout);

        ShowEditorFlyout(flyout, target);
    }

    private void ShowBatchFlyout(Button target, FavoriteCommandCategory category)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        NumericUpDown countBox = CreateDimensionBox(12, 1, 100);
        countBox.FormatString = "0";
        countBox.Increment = 1;
        NumericUpDown heightBox = CreateDimensionBox(FavoriteCommandDefaults.ButtonHeight, 24, 72);
        var containerPicker = new FavoriteContainerPicker(vm, checkedSetIds: DefaultAddSetIds(vm));
        var saveBtn = new Button { Content = "Add Blanks", Margin = new Thickness(0, 4, 0, 0) };
        BindSaveToContainers(saveBtn, containerPicker);

        var panel = new StackPanel { Width = 220 };
        panel.Children.Add(
            new TextBlock
            {
                Text = "Batch Add Blank Slots",
                FontWeight = FontWeight.Bold,
                Margin = new Thickness(0, 0, 0, 8),
            }
        );
        panel.Children.Add(CreateLabeledControl("Slots", countBox));
        panel.Children.Add(CreateDimensionRow(heightBox));
        panel.Children.Add(CreateLabeledControl("In", containerPicker.Control));
        panel.Children.Add(saveBtn);

        var flyout = new Flyout { Content = panel, Placement = PlacementMode.Top };
        saveBtn.Click += (_, _) =>
        {
            int count = Math.Clamp((int)Math.Round(GetDimensionValue(countBox, 12)), 1, 100);
            double height = GetDimensionValue(heightBox, FavoriteCommandDefaults.ButtonHeight);
            var blanks = Enumerable.Range(0, count).Select(_ => CreateBlankFavorite(category, height)).ToList();

            vm.AddFavorites(blanks, containerPicker.ResolveSelectedSetIds(vm));
            flyout.Hide();
        };

        ShowEditorFlyout(flyout, target);
    }

    /// <summary>
    /// Opens one of the favorite editor flyouts and tracks it while it is open, so a rebuild of the
    /// buttons it is anchored to waits until it closes instead of closing it under the user.
    /// </summary>
    private void ShowEditorFlyout(Flyout flyout, Button target)
    {
        flyout.Opened += (_, _) => _openEditorFlyouts.Add(flyout);
        flyout.Closed += (_, _) => OnEditorFlyoutClosed(flyout);
        flyout.ShowAt(target);
    }

    private void OnEditorFlyoutClosed(Flyout flyout)
    {
        _openEditorFlyouts.Remove(flyout);
        if ((_openEditorFlyouts.Count == 0) && _rebuildPending)
        {
            _rebuildPending = false;
            RebuildButtons();
        }
    }

    private FavoriteCommandCategory GetActiveAddCategory() => IsPaletteMode ? _selectedPaletteCategory : FavoriteCommandCategory.Air;

    private static int GetPanelColumns(MainViewModel vm) => Math.Clamp(vm.Preferences.FavoritePanelColumns, 1, 20);

    private static StackPanel CreateEditorPanel(
        string title,
        TextBox labelBox,
        TextBox commandBox,
        TextBox groundCommandBox,
        ComboBox categoryBox,
        ColorPicker backgroundPicker,
        ColorPicker textPicker,
        NumericUpDown heightBox,
        FavoriteContainerPicker containerPicker,
        Control footer
    )
    {
        var panel = new StackPanel { Width = 220 };
        panel.Children.Add(
            new TextBlock
            {
                Text = title,
                FontWeight = FontWeight.Bold,
                Margin = new Thickness(0, 0, 0, 8),
            }
        );
        panel.Children.Add(labelBox);
        panel.Children.Add(commandBox);
        panel.Children.Add(groundCommandBox);
        panel.Children.Add(CreateLabeledControl("Category", categoryBox));
        panel.Children.Add(CreateLabeledControl("Button color", backgroundPicker));
        panel.Children.Add(CreateLabeledControl("Text color", textPicker));
        panel.Children.Add(CreateDimensionRow(heightBox));
        panel.Children.Add(CreateLabeledControl("In", containerPicker.Control));
        panel.Children.Add(footer);
        return panel;
    }

    /// <summary>
    /// Adds the "Show on bar" checkbox to an Edit flyout's panel, directly above its "In" row, and returns it.
    /// </summary>
    private static CheckBox AddShowOnBarCheckBox(StackPanel panel, FavoriteCommand favorite)
    {
        var box = new CheckBox
        {
            Content = "Show on bar",
            IsChecked = favorite.ShowOnBar,
            Margin = new Thickness(0, 0, 0, 4),
        };
        ToolTip.SetTip(box, "Show this favorite on the favorites bar (the panel always shows every favorite)");
        panel.Children.Insert(panel.Children.Count - 2, box);
        return box;
    }

    /// <summary>Disables the save button whenever no container is checked.</summary>
    private static void BindSaveToContainers(Button saveBtn, FavoriteContainerPicker containerPicker)
    {
        saveBtn.IsEnabled = containerPicker.SelectedCount > 0;
        containerPicker.SelectionChanged += () => saveBtn.IsEnabled = containerPicker.SelectedCount > 0;
    }

    private void MoveFavorite(FavoriteDisplayEntry entry, FavoriteCommandCategory showingTab, int direction, Flyout flyout)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        var orderedFavorites = GetReorderContext(vm, showingTab).ToList();
        int index = orderedFavorites.IndexOf(entry);
        int targetIndex = index + direction;
        if (index < 0 || targetIndex < 0 || targetIndex >= orderedFavorites.Count)
        {
            return;
        }

        FavoriteDisplayEntry target = orderedFavorites[targetIndex];
        if (direction < 0)
        {
            vm.MoveFavoriteBefore(entry, target);
        }
        else
        {
            vm.MoveFavoriteAfter(entry, target);
        }

        flyout.Hide();
    }

    /// <summary>The favorites a reorder moves among: in palette mode those the given tab shows, in the bar the favorites it shows.</summary>
    private IEnumerable<FavoriteDisplayEntry> GetReorderContext(MainViewModel vm, FavoriteCommandCategory showingTab)
    {
        return IsPaletteMode
            ? vm.DisplayFavorites.Where(f => IsShownInTab(f.Favorite, showingTab))
            : vm.DisplayFavorites.Where(f => IsShownOnBar(f.Favorite));
    }

    private static Button CreateDeleteButton()
    {
        var btn = new Button { Content = "Delete", HorizontalAlignment = HorizontalAlignment.Left };
        ThemeBrush.SetForegroundKey(btn, ThemeKeys.Danger);
        ToolTip.SetTip(btn, "Delete this favorite from every set");
        return btn;
    }

    private static Button CreateInsertBlankButton(string content) => CreateSmallActionButton(content);

    private static Button CreateSmallActionButton(string content)
    {
        return new Button
        {
            Content = content,
            FontSize = 11,
            Padding = new Thickness(6, 2),
        };
    }

    private static StackPanel CreateEditFooter(
        Button deleteBtn,
        Button saveBtn,
        Button moveLeftBtn,
        Button moveRightBtn,
        Button insertBeforeBtn,
        Button insertAfterBtn
    )
    {
        var panel = new StackPanel();

        var moveRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(0, 4, 0, 0),
        };
        moveRow.Children.Add(moveLeftBtn);
        moveRow.Children.Add(moveRightBtn);
        panel.Children.Add(moveRow);

        var insertRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(0, 4, 0, 0),
        };
        insertRow.Children.Add(insertBeforeBtn);
        insertRow.Children.Add(insertAfterBtn);
        panel.Children.Add(insertRow);

        panel.Children.Add(CreateEditButtonRow(deleteBtn, saveBtn));
        return panel;
    }

    /// <summary>
    /// Adds the Cut / Copy / Paste row above an Edit flyout's Delete / Save row. Copy holds this button for Paste; Cut
    /// (real buttons only) marks it to move; Paste replaces this button, in this button's set, with an independent copy
    /// of the held button or with the cut button itself, and is disabled while nothing is held. All close the flyout.
    /// </summary>
    private static void AddCopyPasteRow(StackPanel footer, MainViewModel vm, FavoriteDisplayEntry entry, Flyout flyout)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(0, 4, 0, 0),
        };
        if (!entry.Favorite.IsSpacer)
        {
            Button cutBtn = CreateSmallActionButton("Cut");
            ToolTip.SetTip(cutBtn, "Cut this button, to move it onto another button or blank with Paste");
            cutBtn.Click += (_, _) =>
            {
                vm.CutFavorite(entry);
                flyout.Hide();
            };
            row.Children.Add(cutBtn);
        }

        Button copyBtn = CreateSmallActionButton("Copy");
        Button pasteBtn = CreateSmallActionButton("Paste");
        pasteBtn.IsEnabled = vm.HasFavoriteToPaste;
        ToolTip.SetTip(copyBtn, "Copy this button, to paste it over another button or blank");
        ToolTip.SetTip(pasteBtn, "Replace this button with a copy of the copied button, or with the cut button");
        copyBtn.Click += (_, _) =>
        {
            vm.CopyFavorite(entry.Favorite);
            flyout.Hide();
        };
        pasteBtn.Click += (_, _) =>
        {
            vm.PasteFavoriteOnto(entry);
            flyout.Hide();
        };

        row.Children.Add(copyBtn);
        row.Children.Add(pasteBtn);
        // CreateEditFooter ends with the Delete / Save row, so the last index puts this row just above it.
        footer.Children.Insert(footer.Children.Count - 1, row);
    }

    /// <summary>
    /// Adds "Delete settings", on its own full-width row directly above a real button's Delete / Save row: it empties
    /// this button's slot in this set (a blank of the same size takes its place) and leaves the button in its other sets.
    /// </summary>
    private static void AddDeleteSettingsButton(StackPanel footer, MainViewModel vm, FavoriteDisplayEntry entry, Flyout flyout)
    {
        var btn = new Button
        {
            Content = "Delete settings",
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        ToolTip.SetTip(btn, "Empty this button in this set, keeping its place and size");
        btn.Click += (_, _) =>
        {
            vm.DeleteFavoriteSettings(entry);
            flyout.Hide();
        };

        // CreateEditFooter ends with the Delete / Save row, so the last index puts this row just above it.
        footer.Children.Insert(footer.Children.Count - 1, btn);
    }

    private static DockPanel CreateEditButtonRow(Button deleteBtn, Button saveBtn)
    {
        var buttonRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(deleteBtn, Dock.Left);
        buttonRow.Children.Add(deleteBtn);
        buttonRow.Children.Add(saveBtn);
        return buttonRow;
    }

    private static FavoriteCommand CreateBlankFavorite(FavoriteCommandCategory category, double height)
    {
        return new FavoriteCommand
        {
            IsSpacer = true,
            Category = category,
            ButtonHeight = height,
        };
    }

    private static FavoriteCommandCategory NormalizeCategory(FavoriteCommand favorite) => MainViewModel.NormalizeFavoriteCategory(favorite.Category);

    private static bool IsShownInTab(FavoriteCommand favorite, FavoriteCommandCategory tab)
    {
        FavoriteCommandCategory category = NormalizeCategory(favorite);
        return (category == tab) || (category == FavoriteCommandCategory.All);
    }

    /// <summary>
    /// The palette tab a favorite's button was reached from: its own category, or the active tab for an
    /// All favorite, which shows in every tab.
    /// </summary>
    private FavoriteCommandCategory GetShowingTab(FavoriteCommand favorite)
    {
        FavoriteCommandCategory category = NormalizeCategory(favorite);
        return category == FavoriteCommandCategory.All ? _selectedPaletteCategory : category;
    }

    private static double GetButtonHeight(FavoriteCommand favorite) =>
        ClampDimension(favorite.ButtonHeight, FavoriteCommandDefaults.ButtonHeight, 24, 72);

    private static double ClampDimension(double value, double fallback, double min, double max) =>
        double.IsFinite(value) && value > 0 ? Math.Clamp(value, min, max) : fallback;

    private static string GetFavoriteBackgroundColor(FavoriteCommand favorite) =>
        Color.TryParse(favorite.BackgroundColor, out _) ? favorite.BackgroundColor : FavoriteCommandDefaults.BackgroundColor;

    private static string GetFavoriteTextColor(FavoriteCommand favorite) =>
        Color.TryParse(favorite.TextColor, out _) ? favorite.TextColor : FavoriteCommandDefaults.TextColor;

    private static SolidColorBrush ParseBrush(string? color, string fallback) =>
        Color.TryParse(color, out Color parsed) ? new SolidColorBrush(parsed) : new SolidColorBrush(Color.Parse(fallback));

    private string BuildFavoriteToolTip(FavoriteCommand favorite)
    {
        string defaultCommand = favorite.CommandText;
        string? groundCommand = string.IsNullOrWhiteSpace(favorite.GroundCommandText) ? null : favorite.GroundCommandText;
        string activeCommand = DataContext is MainViewModel vm ? vm.ResolveFavoriteCommandText(favorite) : defaultCommand;

        return groundCommand is null
            ? $"{activeCommand}\nLeft-click: execute\n{PlatformHelper.ActionModifierName}+click: append to input\nRight-click: edit"
            : string.Join(
                "\n",
                $"Active: {activeCommand}",
                $"Air/default: {defaultCommand}",
                $"Ground: {groundCommand}",
                "Left-click: execute",
                $"{PlatformHelper.ActionModifierName}+click: append to input",
                "Right-click: edit"
            );
    }

    private static ComboBox CreateCategoryBox(FavoriteCommandCategory selected)
    {
        return new ComboBox
        {
            ItemsSource = AssignableCategories,
            SelectedItem = selected,
            Width = 200,
            Margin = new Thickness(0, 0, 0, 4),
        };
    }

    private static ColorPicker CreateColorPicker(string color)
    {
        return new ColorPicker
        {
            Color = Color.TryParse(color, out Color parsed) ? parsed : Colors.White,
            IsAlphaEnabled = false,
            Width = 200,
            Margin = new Thickness(0, 0, 0, 4),
        };
    }

    private static NumericUpDown CreateDimensionBox(double value, double minimum, double maximum)
    {
        return new NumericUpDown
        {
            Value = (decimal)value,
            Minimum = (decimal)minimum,
            Maximum = (decimal)maximum,
            Increment = 2,
            // Wide enough for a 3-digit value next to the 68px Fluent spinner pair (issue #359).
            Width = 110,
            Margin = new Thickness(0, 0, 4, 4),
        };
    }

    private static StackPanel CreateLabeledControl(string label, Control control)
    {
        var panel = new StackPanel();
        var caption = new TextBlock
        {
            Text = label,
            FontSize = 11,
            Margin = new Thickness(0, 4, 0, 2),
        };
        ThemeBrush.SetForegroundKey(caption, ThemeKeys.TextSubtle);
        panel.Children.Add(caption);
        panel.Children.Add(control);
        return panel;
    }

    private static StackPanel CreateDimensionRow(NumericUpDown heightBox)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };

        row.Children.Add(CreateInlineDimension("H", heightBox));
        return row;
    }

    private static StackPanel CreateInlineDimension(string label, NumericUpDown box)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 8, 0) };
        var caption = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11,
            Margin = new Thickness(0, 0, 4, 4),
        };
        ThemeBrush.SetForegroundKey(caption, ThemeKeys.TextSubtle);
        panel.Children.Add(caption);
        panel.Children.Add(box);
        return panel;
    }

    private static double GetDimensionValue(NumericUpDown box, double fallback) => box.Value is { } value ? (double)value : fallback;

    private static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    /// <summary>
    /// The "In" checkbox group of a favorite flyout: one checkbox per container — Global, the active
    /// airport/scenario (created on demand when first checked), every airport/scenario that already
    /// has favorites, and every named set. A favorite lives in exactly the checked containers; the
    /// same entity shows in each, so an edit anywhere updates it everywhere.
    /// </summary>
    private sealed class FavoriteContainerPicker
    {
        private readonly List<(CheckBox Box, FavoriteContainerOption Option)> _entries = [];

        public FavoriteContainerPicker(MainViewModel vm, IReadOnlyList<string> checkedSetIds)
        {
            var panel = new StackPanel();
            foreach (FavoriteContainerOption option in vm.BuildFavoriteContainerOptions())
            {
                bool isChecked = option.SetId is not null && checkedSetIds.Contains(option.SetId, StringComparer.OrdinalIgnoreCase);
                var box = new CheckBox
                {
                    Content = option.Label,
                    IsChecked = isChecked,
                    FontSize = 12,
                    MinHeight = 0,
                    Padding = new Thickness(4, 0, 0, 0),
                };
                box.IsCheckedChanged += (_, _) => SelectionChanged?.Invoke();
                _entries.Add((box, option));
                panel.Children.Add(box);
            }

            Control = new ScrollViewer
            {
                Content = panel,
                MaxHeight = 132,
                Width = 200,
                Margin = new Thickness(0, 0, 0, 4),
            };
        }

        public Control Control { get; }

        public event Action? SelectionChanged;

        public int SelectedCount => _entries.Count(e => e.Box.IsChecked == true);

        /// <summary>Set ids of the checked containers, creating on-demand airport/scenario sets as needed.</summary>
        public List<string> ResolveSelectedSetIds(MainViewModel vm) =>
            [.. _entries.Where(e => e.Box.IsChecked == true).Select(e => vm.EnsureFavoriteContainer(e.Option))];
    }
}

internal static partial class FavoritesBarViewLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped {Count} favorites editor flyout(s) that closed without raising Closed")]
    internal static partial void DroppedFavoritesEditorFlyoutSThat(this ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "The favorites bar's Import / Export failed")]
    internal static partial void TheFavoritesBarSImportExport(this ILogger logger, Exception ex);
}
