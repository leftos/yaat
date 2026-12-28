using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using ActiveTimer = Yaat.Sim.Simulation.ActiveTimer;

namespace Yaat.Client.Views;

public partial class TerminalPanelView : UserControl
{
    private readonly List<TerminalEntryKind> _lineKinds = [];

    // Parallel to _lineKinds: the TerminalEntry that produced each rendered line, for
    // right-click → "Rewind to this moment" and "Flag…" hit-testing. One entry per line (messages never
    // contain newlines), so rendered-line index maps 1:1 to this list.
    private readonly List<TerminalEntry> _lineEntries = [];
    private MenuItem? _rewindMenuItem;
    private MenuItem? _flagMenuItem;
    private TerminalEntry? _contextEntry;
    private TerminalColorizer? _colorizer;
    private ScrollViewer? _scrollViewer;
    private bool _autoScroll = true;
    private bool _isScrollingProgrammatically;
    private string _lastSearchText = string.Empty;

    public TerminalPanelView()
    {
        InitializeComponent();
    }

    protected override void OnLoaded(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLoaded(e);

        UserPreferences? prefs = (DataContext as MainViewModel)?.Preferences;
        _colorizer = new TerminalColorizer(_lineKinds, () => ThemedScheme(prefs));
        TerminalEditor.TextArea.TextView.LineTransformers.Add(_colorizer);
        TerminalEditor.TextArea.Caret.CaretBrush = Brushes.Transparent;
        ApplyToggleColors(ThemedScheme(prefs));

        prefs?.TerminalColorsChanged += OnTerminalColorsChanged;
        ActualThemeVariantChanged += OnActualThemeVariantChanged;

        _scrollViewer = TerminalEditor.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        _scrollViewer?.ScrollChanged += OnScrollChanged;

        foreach ((ToggleButton? toggle, TerminalEntryKind _) in EnumerateCategoryToggles())
        {
            // Tunnel routing fires before ToggleButton's built-in click handling so we
            // can suppress the IsChecked toggle when the user is Shift+Clicking to solo.
            toggle.AddHandler(PointerPressedEvent, OnTogglePointerPressed, RoutingStrategies.Tunnel);
        }

        if (DataContext is MainViewModel vm)
        {
            vm.TerminalEntries.CollectionChanged += OnEntriesChanged;
            vm.TerminalFilterChanged += OnFilterChanged;
            vm.TerminalEntriesRevealed += OnEntriesRevealed;
            RebuildDocument(vm);

            _rewindMenuItem = new MenuItem { Header = "Rewind to this moment" };
            _rewindMenuItem.Click += OnRewindToMomentClick;
            _flagMenuItem = new MenuItem { Header = "Flag…" };
            _flagMenuItem.Click += OnFlagClick;
            var clearItem = new MenuItem { Header = "Clear" };
            clearItem.Click += (_, _) => vm.ClearTerminal();
            var menu = new ContextMenu { Items = { _rewindMenuItem, _flagMenuItem, new Separator(), clearItem } };
            ViewSettingsMenu.Append(menu, vm, SettingsSectionId.Terminal);
            TerminalEditor.ContextMenu = menu;

            // Tunnel runs before the ContextMenu's own bubbling open handler, so the entry under
            // the pointer is resolved (and the Rewind and Flag items' state refreshed) before the menu shows.
            TerminalEditor.AddHandler(ContextRequestedEvent, OnTerminalContextRequested, RoutingStrategies.Tunnel);
        }
    }

    private void OnTerminalColorsChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(RecolorTerminal);

    private void OnActualThemeVariantChanged(object? sender, EventArgs e) => RecolorTerminal();

    /// <summary>
    /// Redraws the log and the filter toggles in the scheme for the current theme: customized colors as set, the rest
    /// at the dark or light defaults.
    /// </summary>
    private void RecolorTerminal()
    {
        _colorizer?.ReloadColors();
        ApplyToggleColors(ThemedScheme((DataContext as MainViewModel)?.Preferences));
        TerminalEditor.TextArea.TextView.Redraw();
    }

    private TerminalColorScheme ThemedScheme(UserPreferences? prefs) =>
        (prefs?.TerminalColors ?? TerminalColorScheme.Default).ForTheme(ActualThemeVariant != ThemeVariant.Light);

    private void ApplyToggleColors(TerminalColorScheme scheme)
    {
        foreach ((ToggleButton toggle, TerminalEntryKind kind) in EnumerateCategoryToggles())
        {
            if (Color.TryParse(scheme.For(kind), out Color color))
            {
                toggle.Foreground = new SolidColorBrush(color);
            }
        }
    }

    protected override void OnUnloaded(Avalonia.Interactivity.RoutedEventArgs e)
    {
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        TerminalEditor.RemoveHandler(ContextRequestedEvent, OnTerminalContextRequested);

        foreach ((ToggleButton? toggle, TerminalEntryKind _) in EnumerateCategoryToggles())
        {
            toggle.RemoveHandler(PointerPressedEvent, OnTogglePointerPressed);
        }

        if (DataContext is MainViewModel vm)
        {
            vm.TerminalEntries.CollectionChanged -= OnEntriesChanged;
            vm.TerminalFilterChanged -= OnFilterChanged;
            vm.TerminalEntriesRevealed -= OnEntriesRevealed;
            if (vm.Preferences is { } prefs)
            {
                prefs.TerminalColorsChanged -= OnTerminalColorsChanged;
            }
        }

        _scrollViewer?.ScrollChanged -= OnScrollChanged;
        _scrollViewer = null;

        if (_colorizer is not null)
        {
            TerminalEditor.TextArea.TextView.LineTransformers.Remove(_colorizer);
            _colorizer = null;
        }

        base.OnUnloaded(e);
    }

    private IEnumerable<(ToggleButton Button, TerminalEntryKind Kind)> EnumerateCategoryToggles()
    {
        yield return (CmdToggle, TerminalEntryKind.Command);
        yield return (RspToggle, TerminalEntryKind.Response);
        yield return (SysToggle, TerminalEntryKind.System);
        yield return (SayToggle, TerminalEntryKind.Say);
        yield return (WrnToggle, TerminalEntryKind.Warning);
        yield return (ErrToggle, TerminalEntryKind.Error);
        yield return (ChatToggle, TerminalEntryKind.Chat);
        yield return (TdlsToggle, TerminalEntryKind.Tdls);
        yield return (StripToggle, TerminalEntryKind.Strip);
    }

    private void OnTogglePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            return;
        }

        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (sender is not ToggleButton btn)
        {
            return;
        }

        (ToggleButton Button, TerminalEntryKind Kind) match = EnumerateCategoryToggles().FirstOrDefault(t => ReferenceEquals(t.Button, btn));
        if (match.Button is null)
        {
            return;
        }

        vm.OnTerminalCategoryShiftClicked(match.Kind);
        e.Handled = true;
    }

    private void OnFilterChanged()
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        // Capture the auto-scroll intent before RebuildDocument replaces the document text,
        // which resets the ScrollViewer to the top and (via OnScrollChanged) would clobber
        // _autoScroll to false. Restoring it keeps a bottom-pinned view pinned across a filter
        // rebuild — e.g. undoing a Shift+Click solo — instead of jumping to the top.
        bool stickToBottom = _autoScroll;
        string newSearch = vm.TerminalSearchText ?? string.Empty;
        bool searchJustCleared = _lastSearchText.Length > 0 && newSearch.Length == 0;
        _lastSearchText = newSearch;

        RebuildDocument(vm);

        if (stickToBottom || searchJustCleared)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(ScrollToBottom, Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var vm = DataContext as MainViewModel;

        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add when e.NewItems is { Count: > 0 }:
            {
                var entry = (TerminalEntry)e.NewItems[0]!;
                if (vm is not null && !vm.IsEntryVisible(entry))
                {
                    break;
                }

                AppendLine(entry, vm?.TerminalTimestampMode ?? TerminalTimestampMode.WallClock);
                break;
            }

            case NotifyCollectionChangedAction.Remove when e.OldStartingIndex == 0:
            {
                if (vm is not null)
                {
                    RebuildDocument(vm);
                }

                break;
            }

            default:
            {
                if (vm is not null)
                {
                    RebuildDocument(vm);
                }

                break;
            }
        }

        if (_autoScroll)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(ScrollToBottom, Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    /// <summary>
    /// Inserts the recorded lines playback has just reached where a rebuild would put them (terminal order), without
    /// rebuilding the document, so nothing jumps and a reader scrolled up keeps their place.
    /// </summary>
    private void OnEntriesRevealed(IReadOnlyList<MainViewModel.RevealedTerminalEntry> revealed)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        foreach (MainViewModel.RevealedTerminalEntry line in revealed.Where(r => vm.IsEntryVisible(r.Entry)))
        {
            InsertLine(LineIndexFor(vm.TerminalEntries, line.Index), line.Entry, vm.TerminalTimestampMode);
        }

        if (_autoScroll)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(ScrollToBottom, Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    /// <summary>
    /// The document line for the entry at <paramref name="index"/> in <paramref name="entries"/>: after every shown line
    /// that comes before it there. The shown lines are a subsequence of the entries, in the same order.
    /// </summary>
    private int LineIndexFor(ObservableCollection<TerminalEntry> entries, int index)
    {
        int line = 0;
        for (int i = 0; (i < index) && (line < _lineEntries.Count); i++)
        {
            if (ReferenceEquals(entries[i], _lineEntries[line]))
            {
                line++;
            }
        }

        return line;
    }

    private void InsertLine(int line, TerminalEntry entry, TerminalTimestampMode mode)
    {
        if (line >= _lineEntries.Count)
        {
            AppendLine(entry, mode);
            return;
        }

        TextDocument doc = TerminalEditor.Document;
        doc.Insert(doc.GetLineByNumber(line + 1).Offset, FormatEntry(entry, mode) + "\n");
        _lineKinds.Insert(line, entry.Kind);
        _lineEntries.Insert(line, entry);
    }

    private void AppendLine(TerminalEntry entry, TerminalTimestampMode mode)
    {
        TextDocument doc = TerminalEditor.Document;
        string text = FormatEntry(entry, mode);
        if (doc.TextLength > 0)
        {
            doc.Insert(doc.TextLength, "\n" + text);
        }
        else
        {
            doc.Insert(0, text);
        }

        _lineKinds.Add(entry.Kind);
        _lineEntries.Add(entry);
    }

    private void RebuildDocument(MainViewModel vm)
    {
        _lineKinds.Clear();
        _lineEntries.Clear();
        var sb = new StringBuilder();
        bool first = true;
        foreach (TerminalEntry entry in vm.GetFilteredTerminalEntries())
        {
            if (!first)
            {
                sb.Append('\n');
            }

            sb.Append(FormatEntry(entry, vm.TerminalTimestampMode));
            _lineKinds.Add(entry.Kind);
            _lineEntries.Add(entry);
            first = false;
        }

        TerminalEditor.Document.Text = sb.ToString();
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_scrollViewer is null || _isScrollingProgrammatically)
        {
            return;
        }

        bool atBottom = _scrollViewer.Offset.Y >= _scrollViewer.Extent.Height - _scrollViewer.Viewport.Height - 20;
        _autoScroll = atBottom;
    }

    private void ScrollToBottom()
    {
        if (_scrollViewer is null)
        {
            return;
        }

        _isScrollingProgrammatically = true;
        _scrollViewer.Offset = new Vector(_scrollViewer.Offset.X, _scrollViewer.Extent.Height);
        _isScrollingProgrammatically = false;
        _autoScroll = true;
    }

    private void OnTerminalContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        _contextEntry = null;
        if (e.TryGetPosition(TerminalEditor, out Point point))
        {
            TextViewPosition? pos = TerminalEditor.GetPositionFromPoint(point);
            if (pos is { } p)
            {
                int lineIndex = p.Line - 1; // TextViewPosition.Line is 1-based.
                if (lineIndex >= 0 && lineIndex < _lineEntries.Count)
                {
                    _contextEntry = _lineEntries[lineIndex];
                }
            }
        }

        UpdateEntryMenuItems();
    }

    private void UpdateEntryMenuItems()
    {
        if ((_rewindMenuItem is null) || (_flagMenuItem is null))
        {
            return;
        }

        var vm = DataContext as MainViewModel;
        double? elapsed = _contextEntry?.ElapsedSeconds;
        bool canRewind = elapsed is not null && vm is { IsTimelineAvailable: true };
        _rewindMenuItem.IsEnabled = canRewind;
        _rewindMenuItem.Header = canRewind ? $"Rewind to {FormatElapsed(elapsed!.Value)}" : "Rewind to this moment";
        _flagMenuItem.IsEnabled = (_contextEntry is { } entry) && (vm?.CanFlagLine(entry) == true);
    }

    private async void OnRewindToMomentClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && _contextEntry?.ElapsedSeconds is { } seconds)
        {
            await vm.RewindToSeconds(seconds);
        }
    }

    /// <summary>
    /// Opens the flag popup for the right-clicked line. The line's second and callsign are read here, at the click: the next
    /// right-click replaces the context entry while the note is still being typed.
    /// </summary>
    private void OnFlagClick(object? sender, RoutedEventArgs e)
    {
        if ((DataContext is not MainViewModel vm) || (_contextEntry is not { ElapsedSeconds: { } seconds } entry) || !vm.CanFlagLine(entry))
        {
            return;
        }

        string? callsign = entry.Callsign is "" or ActiveTimer.GlobalCallsign ? null : entry.Callsign;
        long run = vm.RunNumber;
        MenuPopups.ShowFlag(TerminalEditor, callsign, seconds, note => vm.SendFlagAsync(seconds, note, callsign, run));
    }

    /// <summary>Formats scenario-elapsed seconds as m:ss (or h:mm:ss past an hour) for terminal display.</summary>
    internal static string FormatElapsed(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : ts.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    private static string KindTag(TerminalEntryKind kind) =>
        kind switch
        {
            TerminalEntryKind.Command => "CMD",
            TerminalEntryKind.Response => "RSP",
            TerminalEntryKind.System => "SYS",
            TerminalEntryKind.Say => "SAY",
            TerminalEntryKind.Warning => "WRN",
            TerminalEntryKind.Error => "ERR",
            TerminalEntryKind.Chat => "CHAT",
            TerminalEntryKind.Tdls => "TDLS",
            TerminalEntryKind.Strip => "STRP",
            _ => "???",
        };

    private static void AppendTimestamp(StringBuilder sb, TerminalEntry entry, TerminalTimestampMode mode)
    {
        string wall = entry.Timestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        string sim = entry.ElapsedSeconds is { } seconds ? FormatElapsed(seconds) : "--:--";
        switch (mode)
        {
            case TerminalTimestampMode.SimElapsed:
                sb.Append(sim);
                break;
            case TerminalTimestampMode.Both:
                sb.Append(wall);
                sb.Append("  [");
                sb.Append(sim);
                sb.Append(']');
                break;
            default:
                sb.Append(wall);
                break;
        }
    }

    /// <summary>Formats one terminal line. Public for unit testing the timestamp-mode rendering.</summary>
    public static string FormatEntry(TerminalEntry entry, TerminalTimestampMode timestampMode)
    {
        var sb = new StringBuilder();
        AppendTimestamp(sb, entry, timestampMode);
        sb.Append("  ");
        sb.Append(KindTag(entry.Kind).PadRight(4));
        if (!string.IsNullOrEmpty(entry.Initials))
        {
            sb.Append("  ");
            sb.Append(entry.Initials);
        }

        if (!string.IsNullOrEmpty(entry.Callsign))
        {
            sb.Append("  ");
            sb.Append(entry.Callsign);
        }

        sb.Append("  ");
        sb.Append(entry.Message);
        return sb.ToString();
    }
}
