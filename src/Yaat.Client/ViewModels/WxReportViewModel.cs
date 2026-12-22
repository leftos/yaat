using Yaat.Client.Views.Scope.Dock;
using Yaat.Client.Views.Scope.Toolbar;

namespace Yaat.Client.ViewModels;

/// <summary>
/// ERAM's Weather Station Report view (VIEWS &gt; WX REPORT): one line per station WR requested, newest first, with its room
/// METAR, or <c>-M-</c> for a station the room has none for (<see cref="EramListRows.WeatherRows"/>).
/// </summary>
public sealed class WxReportViewModel(ScopeViewModel scope) : ScopeTextListViewModel(scope, ScopeToolbarButtons.ViewWxReportName, ViewTitle)
{
    /// <summary>The view's title, as CRC's.</summary>
    public const string ViewTitle = "WX";

    /// <inheritdoc/>
    protected override string ListProperty => nameof(ScopeViewModel.EramWeatherReports);

    /// <inheritdoc/>
    protected override IReadOnlyList<string> BuildRows() => EramListRows.WeatherRows(Scope.EramWeatherReports, Scope.Main.Metars);
}
