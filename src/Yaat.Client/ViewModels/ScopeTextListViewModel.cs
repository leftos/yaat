using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Yaat.Client.ViewModels;

/// <summary>
/// An ERAM list view of plain lines (WX REPORT, ALTIM SET, CODE): its lines are rebuilt from the Scope's list it shows
/// (<see cref="ListProperty"/>) whenever that list changes, and from the room's METARs whenever the room weather changes, while
/// the view is open: a change of the METARs (a reset and the adds after it included) rebuilds once, on the next dispatcher turn.
/// Read-only: its rows take no clicks. The rows are replaced only when their text changes.
/// </summary>
public abstract partial class ScopeTextListViewModel(ScopeViewModel scope, string name, string title) : ScopeDockViewModel(scope, name, title)
{
    [ObservableProperty]
    private IReadOnlyList<string> _rows = [];

    private bool _reading;
    private bool _rebuildPosted;

    /// <summary>The name of the Scope property holding the list the view shows.</summary>
    protected abstract string ListProperty { get; }

    /// <summary>The view's lines from the Scope's list and the room's METARs.</summary>
    protected abstract IReadOnlyList<string> BuildRows();

    internal override void StartReading()
    {
        _reading = true;
        Scope.Main.Metars.CollectionChanged += OnMetarsChanged;
        Scope.PropertyChanged += OnScopePropertyChanged;
        Rebuild();
    }

    internal override void StopReading()
    {
        _reading = false;
        Scope.Main.Metars.CollectionChanged -= OnMetarsChanged;
        Scope.PropertyChanged -= OnScopePropertyChanged;
        Rows = [];
    }

    private void OnMetarsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_rebuildPosted)
        {
            return;
        }

        _rebuildPosted = true;
        Dispatcher.UIThread.Post(RebuildPosted);
    }

    private void RebuildPosted()
    {
        _rebuildPosted = false;
        if (_reading)
        {
            Rebuild();
        }
    }

    private void OnScopePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == ListProperty)
        {
            Rebuild();
        }
    }

    private void Rebuild()
    {
        IReadOnlyList<string> rows = BuildRows();
        if (!rows.SequenceEqual(Rows))
        {
            Rows = rows;
        }
    }
}
