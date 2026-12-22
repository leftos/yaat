using Yaat.Client.Views.Scope.Dock;
using Yaat.Client.Views.Scope.Toolbar;

namespace Yaat.Client.ViewModels;

/// <summary>
/// ERAM's Altimeter Settings view (VIEWS &gt; ALTIM SET): one line per station AR requested, newest first, with its room
/// METAR's altimeter setting, or <c>-M-</c> for a station the room has none for (<see cref="EramListRows.AltimeterRows"/>).
/// </summary>
public sealed class AltimSetViewModel(ScopeViewModel scope) : ScopeTextListViewModel(scope, ScopeToolbarButtons.ViewAltimSetName, ViewTitle)
{
    /// <summary>The view's title, as CRC's.</summary>
    public const string ViewTitle = "ALTIM SET";

    /// <inheritdoc/>
    protected override string ListProperty => nameof(ScopeViewModel.EramAltimeters);

    /// <inheritdoc/>
    protected override IReadOnlyList<string> BuildRows() => EramListRows.AltimeterRows(Scope.EramAltimeters, Scope.Main.Metars);
}
