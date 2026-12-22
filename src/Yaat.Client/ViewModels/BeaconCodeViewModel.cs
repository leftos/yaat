using Yaat.Client.Views.Scope.Dock;
using Yaat.Client.Views.Scope.Toolbar;

namespace Yaat.Client.ViewModels;

/// <summary>
/// ERAM's Beacon Code view (VIEWS &gt; CODE): the beacon codes QB selected, in the order they were added, each with CRC's
/// period for a manually added code (<see cref="EramListRows.CodeRows"/>).
/// </summary>
public sealed class BeaconCodeViewModel(ScopeViewModel scope) : ScopeTextListViewModel(scope, ScopeToolbarButtons.ViewCodeName, ViewTitle)
{
    /// <summary>The view's title, as CRC's.</summary>
    public const string ViewTitle = "CODE";

    /// <inheritdoc/>
    protected override string ListProperty => nameof(ScopeViewModel.EramBeaconCodes);

    /// <inheritdoc/>
    protected override IReadOnlyList<string> BuildRows() => EramListRows.CodeRows(Scope.EramBeaconCodes);
}
