using Avalonia;
using Avalonia.Controls;
using Yaat.Client.Services;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;

namespace Yaat.Client.ContextMenus;

/// <summary>
/// The host one point menu is built over: it answers each Taxi here, Taxi to runway, Custom taxi… and push back question once per
/// argument set and replays the answer, so the menu's icon strip and its text items, which build those items each in
/// turn, ask the real host (and its route search) once. Every other member goes straight to the host it wraps. It lives
/// as long as one menu build. Built for a menu armed behind <paramref name="behind"/> (<see cref="MenuClick.Behind"/>), it sends every
/// command as <see cref="MenuCatalog.BehindCommand"/> makes it and then ends the arming (<see cref="IMenuHost.DisarmBehind"/>).
/// </summary>
internal sealed class PointMenuHostCache(IMenuHost inner, string? behind) : IMenuHost
{
    private readonly Dictionary<(string Callsign, int NodeId, string? RunwayEnd), IReadOnlyList<MenuCommandChoice>> _taxiChoices = [];
    private readonly Dictionary<
        (string Callsign, string RunwayName, string RunwayEnd, LatLon Click),
        IReadOnlyList<RunwayHoldShortTarget>
    > _holdShortTargets = [];
    private readonly Dictionary<(int NodeId, string? RunwayEnd), MenuTextSeed> _customTaxiSeeds = [];
    private readonly Dictionary<(string Callsign, int NodeId), bool> _tugReach = [];
    private readonly Dictionary<string, Task<PushPastMenu>> _pushPast = [];
    private readonly Dictionary<(string Callsign, int NodeId), PushPastMenu> _pushPastAt = [];

    public MenuSession Session => inner.Session;

    public IReadOnlyList<string> SuggestFixes(string partial) => inner.SuggestFixes(partial);

    public IReadOnlyList<MenuCommandChoice> GetTaxiChoices(string callsign, GroundNodeDto node, string? runwayEnd)
    {
        (string, int, string?) key = (callsign, node.Id, runwayEnd);
        if (!_taxiChoices.TryGetValue(key, out IReadOnlyList<MenuCommandChoice>? choices))
        {
            choices = inner.GetTaxiChoices(callsign, node, runwayEnd);
            _taxiChoices[key] = choices;
        }

        return choices;
    }

    public IReadOnlyList<RunwayHoldShortTarget> GetRunwayHoldShortTargets(string callsign, string runwayName, string runwayEnd, LatLon click)
    {
        (string, string, string, LatLon) key = (callsign, runwayName, runwayEnd, click);
        if (!_holdShortTargets.TryGetValue(key, out IReadOnlyList<RunwayHoldShortTarget>? targets))
        {
            targets = inner.GetRunwayHoldShortTargets(callsign, runwayName, runwayEnd, click);
            _holdShortTargets[key] = targets;
        }

        return targets;
    }

    public MenuTextSeed GetCustomTaxiSeed(GroundNodeDto node, string? runwayEnd)
    {
        (int, string?) key = (node.Id, runwayEnd);
        if (!_customTaxiSeeds.TryGetValue(key, out MenuTextSeed? seed))
        {
            seed = inner.GetCustomTaxiSeed(node, runwayEnd);
            _customTaxiSeeds[key] = seed;
        }

        return seed;
    }

    public IReadOnlyList<string> GetNodeTaxiwayNames(GroundNodeDto node) => inner.GetNodeTaxiwayNames(node);

    public string? GetHoldShortTaxiwayName(GroundNodeDto node) => inner.GetHoldShortTaxiwayName(node);

    public bool CanTugReach(string callsign, GroundNodeDto node)
    {
        (string, int) key = (callsign, node.Id);
        if (!_tugReach.TryGetValue(key, out bool reaches))
        {
            reaches = inner.CanTugReach(callsign, node);
            _tugReach[key] = reaches;
        }

        return reaches;
    }

    public bool StandsOnPushTaxiway(string callsign) => inner.StandsOnPushTaxiway(callsign);

    public Task<PushPastMenu> GetPushPastAsync(string callsign)
    {
        if (!_pushPast.TryGetValue(callsign, out Task<PushPastMenu>? menu))
        {
            menu = inner.GetPushPastAsync(callsign);
            _pushPast[callsign] = menu;
        }

        return menu;
    }

    public PushPastMenu GetPushPastAt(string callsign, GroundNodeDto node)
    {
        (string, int) key = (callsign, node.Id);
        if (!_pushPastAt.TryGetValue(key, out PushPastMenu? menu))
        {
            menu = inner.GetPushPastAt(callsign, node);
            _pushPastAt[key] = menu;
        }

        return menu;
    }

    public Task SendAsync(string callsign, string command, string initials) => Disarmed(inner.SendAsync(callsign, Behind(command), initials));

    public Task SendGatedAsync(string callsign, string command, string initials) =>
        Disarmed(inner.SendGatedAsync(callsign, Behind(command), initials));

    public void ShowInputPopup(string placeholder, string initialText, int caretIndex, Func<string, Task> onSubmit) =>
        inner.ShowInputPopup(placeholder, initialText, caretIndex, onSubmit);

    public string? DescribePoint(LatLon position) => inner.DescribePoint(position);

    public Task<CommandResultDto?> SendForResultAsync(string callsign, string command, string initials) =>
        Disarmed(inner.SendForResultAsync(callsign, Behind(command), initials));

    public void ArmBehind(string callsign, string traffic) => inner.ArmBehind(callsign, traffic);

    public void DisarmBehind() => inner.DisarmBehind();

    /// <summary><paramref name="command"/> as the menu sends it: waiting for the traffic it is armed behind, else as it is.</summary>
    private string Behind(string command) => (behind is null) ? command : MenuCatalog.BehindCommand(behind, command);

    /// <summary>The send in flight, after ending the arming the menu was built for, if any.</summary>
    private T Disarmed<T>(T sending)
    {
        if (behind is not null)
        {
            inner.DisarmBehind();
        }

        return sending;
    }

    public IReadOnlyList<TrafficAdvisoryCandidate> GetAdvisoryCandidates() => inner.GetAdvisoryCandidates();

    public IDisposable ObserveAircraftUpdates(Action onUpdate) => inner.ObserveAircraftUpdates(onUpdate);

    public LatLon? GetFixPosition(string name) => inner.GetFixPosition(name);

    public IReadOnlyList<string> GetReportingPointsNear(LatLon position) => inner.GetReportingPointsNear(position);

    public IReadOnlyList<NearbyReportingPoint> GetReportingPointsNearby(LatLon position) => inner.GetReportingPointsNearby(position);

    public (string Sector, int FloorFtMsl)? GetMva(LatLon position) => inner.GetMva(position);

    public IReadOnlyList<PatternRunwayChoice> GetPatternRunwayChoices(string airportId, string aircraftType) =>
        inner.GetPatternRunwayChoices(airportId, aircraftType);

    public IReadOnlyList<string> GetActiveArrivalEnds(string airportId) => inner.GetActiveArrivalEnds(airportId);

    public bool IsToweredAirport(string airportId) => inner.IsToweredAirport(airportId);

    public double GetFieldElevation(string? destination) => inner.GetFieldElevation(destination);

    public void EnterDrawRoute(string callsign) => inner.EnterDrawRoute(callsign);

    public void EnterDrawHeading(string callsign) => inner.EnterDrawHeading(callsign);

    public void EnterRadarDrawRoute(string callsign) => inner.EnterRadarDrawRoute(callsign);

    public void ShowCommandFlyout(string callsign, string initials) => inner.ShowCommandFlyout(callsign, initials);

    public void ShowNoteFlyout(string callsign, string currentNote, Func<string, Task> sendCommand) =>
        inner.ShowNoteFlyout(callsign, currentNote, sendCommand);

    public void OpenFlightPlanEditor(string callsign) => inner.OpenFlightPlanEditor(callsign);

    public IReadOnlyList<MenuGroundTrafficRow> GetGroundTrafficRows(string callsign) => inner.GetGroundTrafficRows(callsign);

    public TimeProvider Clock => inner.Clock;

    public MenuPositions GetPositions() => inner.GetPositions();

    public int ScratchpadMaxLength => inner.ScratchpadMaxLength;

    public bool IsOnTaxiRoute(string callsign, string otherCallsign) => inner.IsOnTaxiRoute(callsign, otherCallsign);

    public void HighlightAircraft(string? callsign) => inner.HighlightAircraft(callsign);

    public IReadOnlyList<MenuAirborneTrafficRow> GetAirborneTraffic(string callsign) => inner.GetAirborneTraffic(callsign);

    public HoldShortMenu GetHoldShortChoices(string callsign) => inner.GetHoldShortChoices(callsign);

    public void SetRoutePreview(RoutePreview? preview) => inner.SetRoutePreview(preview);

    public void SetTowPreview(string callsign, PushPastRow? row) => inner.SetTowPreview(callsign, row);

    public bool IsRouteUnder(TaxiRoute route, IReadOnlyList<PixelRect> screenAreas) => inner.IsRouteUnder(route, screenAreas);

    public TaxiRoute? GetRemainingTaxiRoute(string callsign) => inner.GetRemainingTaxiRoute(callsign);

    public void SetScopePreview(ScopePreview? preview) => inner.SetScopePreview(preview);

    public void SetMapCue(MapCue? cue) => inner.SetMapCue(cue);

    public IReadOnlyList<MenuCommandChoice> GetPushbackFaceChoices(string callsign) => inner.GetPushbackFaceChoices(callsign);

    public PushTargetList GetPushbackTargets(string callsign) => inner.GetPushbackTargets(callsign);

    public IReadOnlyList<TaxiRouteRow> GetPresetTaxiChoices(string callsign) => inner.GetPresetTaxiChoices(callsign);

    public TaxiToRunwayMenu GetTaxiToRunwayChoices(string callsign) => inner.GetTaxiToRunwayChoices(callsign);

    public IReadOnlyList<ExitAheadDto> GetRunwayExits(string callsign, ExitSide side) => inner.GetRunwayExits(callsign, side);

    public AirTaxiMenu GetAirTaxiChoices(string callsign) => inner.GetAirTaxiChoices(callsign);

    public void EnterPushRoute(string callsign) => inner.EnterPushRoute(callsign);

    public MenuItem BuildFavorites(IMenuAircraft? aircraft, MenuContext context) => inner.BuildFavorites(aircraft, context);

    public IReadOnlyList<Control> BuildRpoItems(IReadOnlyList<string> callsigns) => inner.BuildRpoItems(callsigns);

    public Task AssumeSelectedLiveTrafficAsync(IReadOnlyList<string> callsigns) => inner.AssumeSelectedLiveTrafficAsync(callsigns);
}
