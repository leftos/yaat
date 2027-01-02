using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Microsoft.Extensions.Logging;
using Yaat.Client.ContextMenus;
using Yaat.Client.Logging;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Mva;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;
using Yaat.Sim.Situation;

namespace Yaat.Client.Views;

/// <summary>
/// The one <see cref="IMenuHost"/> every view builds per right-click, with the control the menu opened on as
/// <paramref name="anchor"/>. Commands go through <see cref="MainViewModel.SendCommandForViewAsync"/>, so a failed send
/// is shown in the status line on every view; the popups and flyouts open through <see cref="MenuPopups"/> at the
/// pointer on the anchor; the session, favorites, RPO items, ground traffic and multi-selection assume come from the main
/// view model; fix names and field elevations from its Scope map source (<see cref="MainViewModel.ScopeMaps"/>); the ground
/// choices from its primary ground view model, which owns the layout the other ground windows mirror; and a route preview
/// shows on every ground view. Route drawing and tug moves start on the primary ground view, a drawn heading on the menu's own
/// Scope or the open one. The MVA a menu shows
/// (<see cref="GetMva"/>) prefers the Scope map source's chart (<see cref="ScopeMapSource.MvaFacilityId"/>).
/// </summary>
internal sealed class ClientMenuHost(MainViewModel main, AircraftModel? aircraft, Control anchor) : IMenuHost
{
    private static readonly ILogger Log = AppLog.CreateLogger("ClientMenuHost");

    /// <summary>The most fixes a menu fix box suggests, as many as the command bar's suggestion list shows.</summary>
    private const int MaxFixSuggestions = 10;

    /// <summary>The custom quick-command texts already warned about, so each is logged once per session however many menus open.</summary>
    private static readonly ConcurrentDictionary<string, bool> WarnedQuickCommandTexts = new(StringComparer.Ordinal);

    /// <summary>The route-nearest hold short per aircraft and runway, found once for the menu this host builds.</summary>
    private readonly Dictionary<(string Callsign, RunwayIdentifier Runway), int?> _nearestHoldShortByRunway = [];

    /// <summary>The room's active runways, read once for the menu this host builds; null until a pattern entry asks.</summary>
    private ActiveRunways? _roomActiveRunways;

    /// <summary>The pattern entries' runway choices per airport and physical type, found once for the menu this host builds.</summary>
    private readonly Dictionary<(string Airport, string AircraftType), IReadOnlyList<PatternRunwayChoice>> _patternRunwayChoices = [];

    public MenuSession Session => SessionOf(main);

    public TimeProvider Clock => TimeProvider.System;

    public MenuPositions GetPositions() => new([.. main.OnlineControllers], main.ActiveTcp, main.ActivePosition);

    /// <summary>
    /// The limit the server last sent (<see cref="MainViewModel.ScratchpadMaxLength"/>); none (0 or less: no scenario, no STARS
    /// config, an older checkpoint) reads as the server's default, the limit with no STARS config
    /// (<see cref="ScratchpadRuleEngine.MaxScratchpadLength"/>).
    /// </summary>
    public int ScratchpadMaxLength => (main.ScratchpadMaxLength > 0) ? main.ScratchpadMaxLength : ScratchpadRuleEngine.MaxScratchpadLength(null);

    /// <summary>
    /// Asked with the callsign and the command before each send (<see cref="SendAsync"/>, <see cref="SendGatedAsync"/>,
    /// <see cref="SendForResultAsync"/>); true when it staged the command instead, which then is not sent. Null, as on every
    /// host but a Scope field menu's, sends every command.
    /// </summary>
    public Func<string, string, bool>? Stage { get; init; }

    /// <summary>
    /// Sends a menu command, its route-fix aliases replaced with the aircraft's fixes as of this click, but for those of a part that
    /// waits; one that names nothing is refused in the status line, and nothing is sent or staged.
    /// </summary>
    public Task SendAsync(string callsign, string command, string initials)
    {
        if (!main.TryApplyMenuRouteFixAliases(FindAircraft(callsign), command, CommandScheme.Default(), out string substituted))
        {
            return Task.CompletedTask;
        }

        return Staged(callsign, substituted) ? Task.CompletedTask : main.SendCommandForViewAsync(callsign, substituted, initials);
    }

    /// <summary>
    /// Sends a custom quick command in canonical verbs, its route-fix aliases replaced with the aircraft's fixes as of this click, but
    /// for those of a part that waits; one that names nothing is refused in the status line, and nothing is sent or staged.
    /// </summary>
    public Task SendGatedAsync(string callsign, string command, string initials)
    {
        AircraftModel? target = FindAircraft(callsign);
        if (RouteFixAliases.ContainsAlias(command))
        {
            if (!main.TryApplyMenuRouteFixAliases(target, command, main.Preferences.CommandScheme, out string substituted))
            {
                return Task.CompletedTask;
            }

            command = CanonicalText(substituted, main.Preferences);
        }

        return Staged(callsign, command) ? Task.CompletedTask : main.SendGatedCommandForViewAsync(target, callsign, command, initials);
    }

    private bool Staged(string callsign, string command) => Stage?.Invoke(callsign, command) == true;

    public void ShowInputPopup(string placeholder, string initialText, int caretIndex, Func<string, Task> onSubmit) =>
        MenuPopups.ShowInput(anchor, placeholder, initialText, caretIndex, onSubmit);

    /// <summary>
    /// The point as the map source's fixes name it (<see cref="ScopeMapSource.DescribePoint"/>); null before the fixes and the
    /// nav database load.
    /// </summary>
    public string? DescribePoint(LatLon position) => main.ScopeMaps.DescribePoint(position.Lat, position.Lon);

    /// <summary>
    /// The primary ground view model's routes from the aircraft's nearest node to <paramref name="node"/>, with the
    /// aircraft's own category and wake class. A named Spot is the taxi's spot destination, a named Parking or Helipad
    /// its stand; the destination runway is <paramref name="runwayEnd"/>, else a hold-short node's runway End1. A node
    /// with no named terminus pins the stop with a trailing <c>#id</c>, so the aircraft stops at the clicked node rather
    /// than at the junction of the last two taxiways.
    /// </summary>
    public IReadOnlyList<MenuCommandChoice> GetTaxiChoices(string callsign, GroundNodeDto node, string? runwayEnd)
    {
        if (FindAircraft(callsign) is not { } ac)
        {
            return [];
        }

        GroundViewModel ground = main.Ground;
        if (ground.GetAircraftNearestNodeId(ac) is not { } fromNodeId)
        {
            return [];
        }

        TaxiSpotDestination? spot = SpotDestinationFor(node);
        string? destRunway = DestinationRunwayFor(node, runwayEnd);
        List<TaxiRoute> routes = ground.FindRoutesToNode(fromNodeId, node.Id, GroundViewModel.CategoryFor(ac), GroundViewModel.WakeClassFor(ac));
        if (routes.Count == 0)
        {
            return [new MenuCommandChoice("No route found", null, null, [])];
        }

        List<MenuCommandChoice> perRoute = [.. routes.Select(route => RouteChoice(route, spot, destRunway)).OfType<MenuCommandChoice>()];
        return (routes.Count == 1) ? perRoute : [new MenuCommandChoice("Taxi here", null, null, perRoute)];
    }

    /// <summary>
    /// The primary ground view model's picks for <paramref name="runwayEnd"/>: the route-nearest hold short
    /// (<see cref="GroundViewModel.FindNearestHoldShortNodeForRunwayEnd"/>), the one nearest the click
    /// (<see cref="GroundViewModel.FindHoldShortNodeNearestPoint"/>) and the full-length one
    /// (<see cref="GroundViewModel.FindFullLengthHoldShortNode"/>). A node two picks agree on is one target naming both
    /// reasons, labelled by the taxiway it sits on (<c>At W (nearest, full length)</c>), or by the reasons alone, capitalised,
    /// when it sits on no named taxiway. The targets run from the click along the runway: by how far each target and the
    /// click lie apart along the end's centerline, both projected onto it, ties nearer the end's threshold first
    /// (<see cref="ByAlongRunwayFromClick"/>).
    /// </summary>
    public IReadOnlyList<RunwayHoldShortTarget> GetRunwayHoldShortTargets(string callsign, string runwayName, string runwayEnd, LatLon click)
    {
        if (FindAircraft(callsign) is not { } ac)
        {
            return [];
        }

        GroundViewModel ground = main.Ground;
        (int? NodeId, string Reason)[] picks =
        [
            (NearestHoldShortForRunway(ground, ac, runwayName, runwayEnd), "nearest"),
            (ground.FindHoldShortNodeNearestPoint(runwayName, click), "near click"),
            (ground.FindFullLengthHoldShortNode(ac, runwayName, runwayEnd), "full length"),
        ];
        var reasonsByNode = new List<(int NodeId, List<string> Reasons)>();
        foreach ((int? nodeId, string reason) in picks)
        {
            if (nodeId is not { } id)
            {
                continue;
            }

            int index = reasonsByNode.FindIndex(r => r.NodeId == id);
            if (index >= 0)
            {
                reasonsByNode[index].Reasons.Add(reason);
            }
            else
            {
                reasonsByNode.Add((id, [reason]));
            }
        }

        List<RunwayHoldShortTarget> targets = [];
        foreach ((int nodeId, List<string> reasons) in reasonsByNode)
        {
            if (ground.GetNode(nodeId) is { } node)
            {
                targets.Add(HoldShortTarget(node, ground.GetHoldShortTaxiwayName(nodeId), reasons));
            }
        }

        return ByAlongRunwayFromClick(ground, runwayName, runwayEnd, click, targets);
    }

    /// <summary>
    /// <paramref name="targets"/> by the along-runway distance between each and <paramref name="click"/>, both projected
    /// onto <paramref name="runwayEnd"/>'s centerline, ties nearer its threshold first; as given when the layout has no
    /// such end.
    /// </summary>
    private static List<RunwayHoldShortTarget> ByAlongRunwayFromClick(
        GroundViewModel ground,
        string runwayName,
        string runwayEnd,
        LatLon click,
        List<RunwayHoldShortTarget> targets
    )
    {
        if (ground.RunwayEndThreshold(runwayName, runwayEnd) is not { } end)
        {
            return targets;
        }

        double AlongNm(double lat, double lon) => GeoMath.AlongTrackDistanceNm(lat, lon, end.Threshold.Lat, end.Threshold.Lon, end.Heading);

        double clickAlong = AlongNm(click.Lat, click.Lon);
        double TargetAlong(RunwayHoldShortTarget target) => AlongNm(target.Node.Latitude, target.Node.Longitude);
        return [.. targets.OrderBy(target => Math.Abs(TargetAlong(target) - clickAlong)).ThenBy(target => Math.Abs(TargetAlong(target)))];
    }

    /// <summary>
    /// The route-nearest hold short of the whole runway (<see cref="GroundViewModel.FindNearestHoldShortNodeForRunwayEnd"/>),
    /// which is the same node for either end, so it is searched once per aircraft and runway for the menu this host builds.
    /// </summary>
    private int? NearestHoldShortForRunway(GroundViewModel ground, AircraftModel ac, string runwayName, string runwayEnd)
    {
        (string, RunwayIdentifier) key = (ac.Callsign, RunwayIdentifier.Parse(runwayName));
        if (!_nearestHoldShortByRunway.TryGetValue(key, out int? nodeId))
        {
            nodeId = ground.FindNearestHoldShortNodeForRunwayEnd(ac, runwayEnd);
            _nearestHoldShortByRunway[key] = nodeId;
        }

        return nodeId;
    }

    /// <summary>
    /// The target at <paramref name="node"/>: named <c>At {taxiway}</c> with its reasons, or, when the taxiway is unnamed,
    /// named by the reasons alone with the first capitalised and no reasons of its own.
    /// </summary>
    private static RunwayHoldShortTarget HoldShortTarget(GroundNodeDto node, string? taxiway, List<string> reasons)
    {
        if (!string.IsNullOrEmpty(taxiway))
        {
            return new RunwayHoldShortTarget(node, $"At {taxiway}", reasons);
        }

        string joined = string.Join(", ", reasons);
        return new RunwayHoldShortTarget(node, char.ToUpperInvariant(joined[0]) + joined[1..], []);
    }

    /// <summary>
    /// The taxi's named destination at <paramref name="node"/>: a named Spot (<c>$</c>), a named Parking or Helipad stand
    /// (<c>@</c>); else null.
    /// </summary>
    private static TaxiSpotDestination? SpotDestinationFor(GroundNodeDto node) =>
        node.Type switch
        {
            "Spot" when node.Name is not null => new TaxiSpotDestination(node.Name, IsTaxiSpot: true),
            "Parking" or "Helipad" when node.Name is not null => new TaxiSpotDestination(node.Name, IsTaxiSpot: false),
            _ => null,
        };

    /// <summary>
    /// The runway a taxi to <paramref name="node"/> ends at: <paramref name="runwayEnd"/> when a threshold click names one,
    /// else a hold-short node's runway End1, else none.
    /// </summary>
    private static string? DestinationRunwayFor(GroundNodeDto node, string? runwayEnd)
    {
        if (runwayEnd is not null)
        {
            return runwayEnd;
        }

        return ((node.Type == "RunwayHoldShort") && (node.RunwayId is not null)) ? RunwayIdentifier.Parse(node.RunwayId).End1 : null;
    }

    /// <summary>
    /// One route's Taxi choice. To a runway: a submenu previewing the route over the departure and hold-short variants
    /// (null when there are none). Otherwise the route is pinned at the clicked node with a trailing <c>#id</c> when no
    /// named terminus ends it — a route whose segments carry no named taxiway is that pin alone — and one crossing
    /// variant is a leaf sending it, several a submenu previewing the route over them, and a route with no path at all
    /// is left out.
    /// </summary>
    private static MenuCommandChoice? RouteChoice(TaxiRoute route, TaxiSpotDestination? spot, string? destRunway)
    {
        string label =
            $"Taxi {(spot is not null ? $"to {spot.Name} {GroundViewModel.GetTaxiwayDisplayName(route)}" : GroundViewModel.GetTaxiwayDisplayName(route))}";
        if (destRunway is not null)
        {
            List<(string Label, string Command, TaxiRoute Preview)?> destVariants = GroundViewModel.BuildTaxiDestVariants(route, destRunway, spot);
            if (destVariants.Count == 0)
            {
                return null;
            }

            return new MenuCommandChoice(
                label,
                null,
                route,
                [
                    .. destVariants.Select(v =>
                        v is { } variant ? new MenuCommandChoice(variant.Label, variant.Command, variant.Preview, []) : MenuCommandChoice.Separator
                    ),
                ]
            );
        }

        List<(string Label, string Command, TaxiRoute Preview)> variants = GroundViewModel.BuildTaxiCrossingVariants(
            route,
            spot,
            pathOverride: TaxiRouteFormatter.BuildReadableTaxiPath(route, hasNamedTerminus: spot is not null)
        );
        return variants.Count switch
        {
            0 => null,
            1 => new MenuCommandChoice(label, variants[0].Command, variants[0].Preview, []),
            _ => new MenuCommandChoice(label, null, route, [.. variants.Select(v => new MenuCommandChoice(v.Label, v.Command, v.Preview, []))]),
        };
    }

    /// <summary>
    /// The Custom taxi… seed for <paramref name="node"/>: a named stand or spot after the caret (<c>TAXI  @STAND</c>,
    /// <c>TAXI  $SPOT</c>), the destination runway before it (<c>RWY 30 TAXI </c>, caret at the end) — the clicked
    /// <paramref name="runwayEnd"/> when set, else a hold-short node's runway End1 (<see cref="DestinationRunwayFor"/>) —
    /// else the node's first taxiway after it (<c>TAXI  E</c>) or a bare <c>TAXI </c>.
    /// </summary>
    public MenuTextSeed GetCustomTaxiSeed(GroundNodeDto node, string? runwayEnd)
    {
        const string taxiPrefix = "TAXI ";
        if (SpotDestinationFor(node) is { } spot)
        {
            return new MenuTextSeed($"{taxiPrefix} {spot.Token}", taxiPrefix.Length);
        }

        if (DestinationRunwayFor(node, runwayEnd) is { } runway)
        {
            string runwayText = $"RWY {RunwayIdentifier.ToDisplayDesignator(runway)} {taxiPrefix}";
            return new MenuTextSeed(runwayText, runwayText.Length);
        }

        List<string> names = main.Ground.GetNodeTaxiwayNames(node.Id);
        return (names.Count > 0) ? new MenuTextSeed($"{taxiPrefix} {names[0]}", taxiPrefix.Length) : new MenuTextSeed(taxiPrefix, taxiPrefix.Length);
    }

    /// <summary>The taxiways at <paramref name="node"/> in the primary ground view model's layout.</summary>
    public IReadOnlyList<string> GetNodeTaxiwayNames(GroundNodeDto node) => main.Ground.GetNodeTaxiwayNames(node.Id);

    /// <summary>The taxiway the hold-short <paramref name="node"/> sits on in the primary ground view model's layout.</summary>
    public string? GetHoldShortTaxiwayName(GroundNodeDto node) => main.Ground.GetHoldShortTaxiwayName(node.Id);

    /// <summary>The primary ground view model's tug planner check (<see cref="GroundViewModel.CanPushRouteTo"/>).</summary>
    public bool CanTugReach(string callsign, GroundNodeDto node) => (FindAircraft(callsign) is { } ac) && main.Ground.CanPushRouteTo(ac, node.Id);

    /// <summary>The primary ground view model's answer (<see cref="GroundViewModel.StandsOnPushTaxiway"/>).</summary>
    public bool StandsOnPushTaxiway(string callsign) => (FindAircraft(callsign) is { } ac) && main.Ground.StandsOnPushTaxiway(ac);

    /// <summary>The primary ground view model's points to push the aircraft back past (<see cref="GroundViewModel.GetPushPastAsync"/>).</summary>
    public Task<PushPastMenu> GetPushPastAsync(string callsign) =>
        FindAircraft(callsign) is { } ac ? main.Ground.GetPushPastAsync(ac) : Task.FromResult(PushPastMenu.Empty);

    /// <summary>The primary ground view model's answer for the one node (<see cref="GroundViewModel.GetPushPastAt"/>).</summary>
    public PushPastMenu GetPushPastAt(string callsign, GroundNodeDto node) =>
        FindAircraft(callsign) is { } ac ? main.Ground.GetPushPastAt(ac, node.Id) : PushPastMenu.Empty;

    /// <summary>The server's result, or, for a staged command (<see cref="Stage"/>), a success with no message.</summary>
    public Task<CommandResultDto?> SendForResultAsync(string callsign, string command, string initials) =>
        Staged(callsign, command)
            ? Task.FromResult<CommandResultDto?>(new CommandResultDto(true, null))
            : main.SendCommandForViewCoreAsync(callsign, command, initials);

    /// <summary>
    /// Every aircraft in the main view model's list but the delayed spawns, as matcher candidates: the sim matches against its
    /// world (<c>SimulationWorld.GetSnapshot</c>), which a delayed spawn joins only once it spawns, while live-traffic shadows
    /// are in it.
    /// </summary>
    public IReadOnlyList<TrafficAdvisoryCandidate> GetAdvisoryCandidates() =>
        [.. main.Aircraft.Where(ac => !ac.IsDelayed).Select(AdvisoryCandidates.From)];

    /// <summary>Follows <see cref="MainViewModel.AircraftModelUpdated"/>, raised on the UI thread once per burst of aircraft updates.</summary>
    public IDisposable ObserveAircraftUpdates(Action onUpdate)
    {
        main.AircraftModelUpdated += onUpdate;
        return new AircraftUpdateSubscription(main, onUpdate);
    }

    public LatLon? GetFixPosition(string name) => (NavigationDatabase.Instance.GetFixPosition(name) is { } fix) ? new LatLon(fix.Lat, fix.Lon) : null;

    public IReadOnlyList<string> GetReportingPointsNear(LatLon position) =>
        SoloAdvisoryModel.ReportingPoints(
            NavigationDatabase
                .Instance.FixesWithin(position, TrafficAdvisoryMatcher.LandmarkRadiusNm)
                .Where(fix => SoloAdvisoryModel.IsReportingPoint(fix.Name, NavigationDatabase.Instance))
                .Select(fix => (fix.Name, fix.DistanceNm))
        );

    public IReadOnlyList<NearbyReportingPoint> GetReportingPointsNearby(LatLon position) =>
        [
            .. NavigationDatabase
                .Instance.FixesWithin(position, NearbyReportingPoint.ReportWhenNearbyRadiusNm)
                .Where(fix => IsVisualReportingPoint(fix.Name))
                .Take(NearbyReportingPoint.ReportWhenMaxNearbyPoints)
                .Select(fix => new NearbyReportingPoint(fix.Name, fix.DistanceNm, GeoMath.BearingTo(position, fix.Position))),
        ];

    /// <summary>
    /// A name <c>REPORT</c> takes that is a visual reporting point: a bundled custom point (a landmark such as <c>OAK30NUM</c>) or a
    /// VFR waypoint (<c>VP</c> prefix). Airports, terminal and lat/lon waypoints are not.
    /// </summary>
    private static bool IsVisualReportingPoint(string name) =>
        CommandParser.IsReportFixName(name)
        && ((NavigationDatabase.Instance.GetCustomFixName(name) is not null) || name.StartsWith("VP", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The controlling sector of the MVA database (<see cref="MvaDatabase.FindSector"/>) at <paramref name="position"/>, the
    /// Scope map source's chart (<see cref="ScopeMapSource.MvaFacilityId"/>) winning where charts overlap.
    /// </summary>
    public (string Sector, int FloorFtMsl)? GetMva(LatLon position) =>
        (MvaDatabase.Default.FindSector(position, main.ScopeMaps.MvaFacilityId) is { } sector) ? (sector.Sector, sector.FloorFtMsl) : null;

    /// <summary>
    /// The pattern entries' runway choices at <paramref name="airportId"/> for <paramref name="aircraftType"/>
    /// (<see cref="PatternRunwayChoices.For"/>), found once per airport and type for the menu this host builds
    /// (<see cref="_patternRunwayChoices"/>), so an end the navigation data cannot resolve is logged once per build. The
    /// room's active ends come from <see cref="MainViewModel.RoomActiveRunways"/>, read once per build
    /// (<see cref="_roomActiveRunways"/>); a token that does not read is logged once and names no runway.
    /// </summary>
    public IReadOnlyList<PatternRunwayChoice> GetPatternRunwayChoices(string airportId, string aircraftType)
    {
        if (_patternRunwayChoices.TryGetValue((airportId, aircraftType), out IReadOnlyList<PatternRunwayChoice>? cached))
        {
            return cached;
        }

        IReadOnlyList<PatternRunwayChoice> choices = PatternRunwayChoices.For(airportId, aircraftType, GetActiveArrivalEnds(airportId));
        _patternRunwayChoices[(airportId, aircraftType)] = choices;
        return choices;
    }

    /// <summary>
    /// The room's arrival ends at <paramref name="airportId"/> in the room's order (<see cref="PatternRunwayChoices.ActiveArrivalEnds"/>),
    /// from <see cref="MainViewModel.RoomActiveRunways"/> read once per build (<see cref="_roomActiveRunways"/>).
    /// </summary>
    public IReadOnlyList<string> GetActiveArrivalEnds(string airportId)
    {
        _roomActiveRunways ??= PatternRunwayChoices.ReadRoomActiveRunways(
            main.RoomActiveRunways,
            "Pattern entry active runways",
            warning => Log.PatternEntryActiveRunwaysWarning(warning)
        );
        return PatternRunwayChoices.ActiveArrivalEnds(_roomActiveRunways, airportId);
    }

    /// <summary>
    /// Whether <see cref="MainViewModel.RoomToweredAirports"/> names <paramref name="airportId"/>, both sides compared in
    /// <see cref="NavigationDatabase.NormalizeAirport"/> form, so <c>KOAK</c> and <c>OAK</c> are the same airport.
    /// </summary>
    public bool IsToweredAirport(string airportId)
    {
        string airport = NavigationDatabase.NormalizeAirport(airportId);
        return main.RoomToweredAirports.Any(towered => NavigationDatabase.NormalizeAirport(towered) == airport);
    }

    /// <summary>
    /// The command bar's fix suggestions for <paramref name="partial"/> (<see cref="FixSuggester.AddFixSuggestionsForActiveToken"/>):
    /// the menu aircraft's route fixes first, then the navigation data's, at most <see cref="MaxFixSuggestions"/>; none for
    /// a blank partial.
    /// </summary>
    public IReadOnlyList<string> SuggestFixes(string partial) => SuggestFixes(partial, aircraft, NavigationDatabase.InstanceOrNull);

    /// <summary>
    /// The fixes <see cref="SuggestFixes(string)"/> offers <paramref name="aircraft"/> for <paramref name="partial"/>; none
    /// for a blank partial or while <paramref name="navigation"/> is not loaded, when the command bar's suggester would
    /// throw reading the navigation data.
    /// </summary>
    internal static IReadOnlyList<string> SuggestFixes(string partial, AircraftModel? aircraft, NavigationDatabase? navigation)
    {
        string token = partial.Trim();
        if ((token.Length == 0) || (navigation is null))
        {
            return [];
        }

        var suggestions = new ObservableCollection<SuggestionItem>();
        FixSuggester.AddFixSuggestionsForActiveToken(token, 0, token.Length, token, aircraft, suggestions, MaxFixSuggestions);
        return [.. suggestions.Select(suggestion => suggestion.Text)];
    }

    /// <summary>
    /// The navdata elevation of <paramref name="destination"/>, else of the scenario's primary airport, from the map source.
    /// </summary>
    public double GetFieldElevation(string? destination) => main.ScopeMaps.GetFieldElevation(destination);

    /// <summary>
    /// Opens the command popup; the text it submits has its route-fix aliases replaced with the aircraft's fixes, and one that
    /// names nothing is refused in the status line and not sent.
    /// </summary>
    public void ShowCommandFlyout(string callsign, string initials) =>
        MenuPopups.ShowCommand(
            anchor,
            callsign,
            command =>
            {
                AircraftModel? target = FindAircraft(callsign);
                return main.TryApplyMenuRouteFixAliases(target, command, CommandScheme.Default(), out string substituted)
                    ? main.SendGatedCommandForViewAsync(target, callsign, substituted, initials)
                    : Task.CompletedTask;
            }
        );

    public void ShowNoteFlyout(string callsign, string currentNote, Func<string, Task> sendCommand) =>
        MenuPopups.ShowNote(anchor, callsign, currentNote, sendCommand);

    public void OpenFlightPlanEditor(string callsign) => OpenFlightPlanEditor(main, aircraft, callsign);

    /// <summary>
    /// Opens the flight-plan editor on <paramref name="callsign"/>'s aircraft — <paramref name="aircraft"/> when it is that
    /// one, else that aircraft in <paramref name="main"/>'s list — and logs instead when it is no longer in the list.
    /// </summary>
    internal static void OpenFlightPlanEditor(MainViewModel main, AircraftModel? aircraft, string callsign)
    {
        if (FindAircraft(main, aircraft, callsign) is not { } ac)
        {
            Log.EditFlightPlanIsNoLonger(callsign);
            return;
        }

        FlightPlanEditorManager.Open(ac, main);
    }

    /// <summary>
    /// Shows the primary ground view (<see cref="MainViewModel.ShowPrimaryGroundView"/>), then starts drawing a taxi route
    /// for <paramref name="callsign"/> on it.
    /// </summary>
    public void EnterDrawRoute(string callsign)
    {
        if (FindAircraft(callsign) is not { } ac)
        {
            Log.DrawTaxiRouteIsNoLonger(callsign);
            return;
        }

        main.ShowPrimaryGroundView();
        main.Ground.StartDrawRoute(ac);
    }

    /// <summary>
    /// Starts drawing a heading for <paramref name="callsign"/> on the Scope the menu opened on, else on the active Scope, else
    /// the primary (<see cref="MainViewModel.OpenScope"/>), shown first (<see cref="MainViewModel.ShowScope"/>).
    /// </summary>
    public void EnterDrawHeading(string callsign)
    {
        if (FindAircraft(callsign) is not { } ac)
        {
            Log.DrawHeadingIsNoLongerIn(callsign);
            return;
        }

        ScopeViewModel scope = (anchor.DataContext as ScopeViewModel) ?? main.OpenScope;
        main.ShowScope(scope);
        scope.EnterDrawHeading(ac.Callsign);
    }

    /// <summary>
    /// Starts drawing a route for <paramref name="callsign"/> on the Scope the menu opened on, else on the active Scope, else
    /// the primary (<see cref="MainViewModel.OpenScope"/>), shown first (<see cref="MainViewModel.ShowScope"/>).
    /// </summary>
    public void EnterRadarDrawRoute(string callsign)
    {
        if (FindAircraft(callsign) is not { } ac)
        {
            Log.DrawRouteIsNoLongerIn(callsign);
            return;
        }

        ScopeViewModel scope = (anchor.DataContext as ScopeViewModel) ?? main.OpenScope;
        main.ShowScope(scope);
        scope.EnterDrawRoute(ac.Callsign);
    }

    /// <summary>
    /// Shows the primary ground view (<see cref="MainViewModel.ShowPrimaryGroundView"/>), then starts drawing a tug move
    /// for <paramref name="callsign"/> on it.
    /// </summary>
    public void EnterPushRoute(string callsign)
    {
        if (FindAircraft(callsign) is not { } ac)
        {
            Log.PushRouteIsNoLongerIn(callsign);
            return;
        }

        main.ShowPrimaryGroundView();
        main.Ground.StartPushRoute(ac);
    }

    /// <summary>
    /// The other on-ground aircraft in the main view model's list, nearest <paramref name="callsign"/> first, leaving out
    /// delayed spawns; empty when <paramref name="callsign"/> is not in the list.
    /// </summary>
    public IReadOnlyList<MenuGroundTrafficRow> GetGroundTrafficRows(string callsign)
    {
        if (FindAircraft(callsign) is not { } ac)
        {
            return [];
        }

        return
        [
            .. main
                .Aircraft.Where(other => (other.Callsign != callsign) && other.IsOnGround && !other.IsDelayed)
                .Select(other => RelativeGeometry.GroundTrafficRow(ac, other))
                .OrderBy(row => row.DistanceFeet),
        ];
    }

    /// <summary>
    /// Whether the layout node nearest <paramref name="otherCallsign"/> is a node of the route the primary ground view
    /// model reconstructs for what <paramref name="callsign"/> has left to taxi (<see cref="GroundViewModel.ResolveRemainingRoute"/>).
    /// </summary>
    public bool IsOnTaxiRoute(string callsign, string otherCallsign)
    {
        if ((FindAircraft(callsign) is not { } ac) || (FindAircraft(otherCallsign) is not { } other))
        {
            return false;
        }

        GroundViewModel ground = main.Ground;
        if ((ground.ResolveRemainingRoute(ac) is not { } route) || (ground.GetAircraftNearestNodeId(other) is not { } nodeId))
        {
            return false;
        }

        return route.Segments.Any(segment => (segment.FromNodeId == nodeId) || (segment.ToNodeId == nodeId));
    }

    /// <summary>
    /// Highlights <paramref name="callsign"/> on every ground and scope view
    /// (<see cref="DataBlockViewState.SetMenuHighlight"/>), or clears it with null.
    /// </summary>
    public void HighlightAircraft(string? callsign)
    {
        foreach (GroundViewModel ground in main.AllGroundViews)
        {
            ground.DataBlockState.SetMenuHighlight(callsign);
        }

        foreach (ScopeViewModel scope in main.AllScopeViews)
        {
            scope.DataBlockState.SetMenuHighlight(callsign);
        }
    }

    /// <summary>
    /// Every other airborne aircraft in the main view model's list, nearest <paramref name="callsign"/> first, each with its
    /// direction of flight from its <see cref="AircraftModel.TrueTrack"/> and its leg from its <see cref="AircraftModel.PatternPosition"/>,
    /// leaving out delayed spawns and live-traffic shadows; empty when <paramref name="callsign"/> is not in the list.
    /// </summary>
    public IReadOnlyList<MenuAirborneTrafficRow> GetAirborneTraffic(string callsign)
    {
        if (FindAircraft(callsign) is not { } ac)
        {
            return [];
        }

        return
        [
            .. main
                .Aircraft.Where(other => (other.Callsign != callsign) && !other.IsOnGround && !other.IsDelayed && !other.IsLiveTraffic)
                .Select(other => AirborneTrafficRows.Row(ac, other, other.TrueTrack, other.PatternPosition))
                .OrderBy(row => row.Traffic.DistanceNm),
        ];
    }

    /// <summary>
    /// The primary ground view model's Hold short of… ladder along the aircraft's route (<see cref="GroundViewModel.GetHoldShortMenu"/>).
    /// </summary>
    public HoldShortMenu GetHoldShortChoices(string callsign) =>
        (FindAircraft(callsign) is { } ac) ? main.Ground.GetHoldShortMenu(ac) : HoldShortMenu.Empty;

    /// <summary>
    /// Arms the Ground view the menu opened on (the anchor's view model), else the primary one, so a For section on the radar
    /// or the list arms the docked Ground view.
    /// </summary>
    public void ArmBehind(string callsign, string traffic) => MenuGround().ArmBehind(callsign, traffic);

    /// <summary>Ends the armed behind of the Ground view the menu opened on, else the primary one's.</summary>
    public void DisarmBehind() => _ = MenuGround().CancelBehind();

    private GroundViewModel MenuGround() => (anchor.DataContext as GroundViewModel) ?? main.Ground;

    /// <summary>Shows <paramref name="preview"/> on every ground view, so it shows on whichever ground window is open.</summary>
    public void SetRoutePreview(RoutePreview? preview)
    {
        foreach (GroundViewModel ground in main.AllGroundViews)
        {
            ground.RoutePreview = preview;
        }
    }

    /// <summary>
    /// Has every ground view plan and draw the tow of <paramref name="row"/> (<see cref="GroundViewModel.ShowTowPreview"/>), as
    /// <see cref="SetRoutePreview"/> previews on every one; clears it with null, or when <paramref name="callsign"/> is not in the list.
    /// </summary>
    public void SetTowPreview(string callsign, PushPastRow? row)
    {
        AircraftModel? towed = FindAircraft(callsign);
        foreach (GroundViewModel ground in main.AllGroundViews)
        {
            if ((row is not null) && (towed is not null))
            {
                ground.ShowTowPreview(towed, row);
            }
            else
            {
                ground.ClearTowPreview();
            }
        }
    }

    /// <summary>Asks every ground view, as <see cref="SetRoutePreview"/> previews on every one.</summary>
    public bool IsRouteUnder(TaxiRoute route, IReadOnlyList<PixelRect> screenAreas) =>
        main.AllGroundViews.Any(ground => ground.IsRouteUnder(route, screenAreas));

    /// <summary>
    /// The route the primary ground view model reconstructs for what <paramref name="callsign"/> has left to taxi
    /// (<see cref="GroundViewModel.ResolveRemainingRoute"/>); null when it is not in the list or has none.
    /// </summary>
    public TaxiRoute? GetRemainingTaxiRoute(string callsign) => (FindAircraft(callsign) is { } ac) ? main.Ground.ResolveRemainingRoute(ac) : null;

    /// <summary>
    /// Shows <paramref name="preview"/> on every ground view, so it shows on whichever ground window is open; the scopes'
    /// cue is <see cref="SetMapCue"/>.
    /// </summary>
    public void SetScopePreview(ScopePreview? preview)
    {
        foreach (GroundViewModel ground in main.AllGroundViews)
        {
            ground.ScopePreview = preview;
        }
    }

    /// <summary>Shows <paramref name="cue"/> on every scope view, so it shows on whichever scope window is open.</summary>
    public void SetMapCue(MapCue? cue)
    {
        foreach (ScopeViewModel scope in main.AllScopeViews)
        {
            scope.MenuCue = cue;
        }
    }

    /// <summary>The primary ground view model's pushback facings at the aircraft's node, each sending <c>PUSH FACE</c>.</summary>
    public IReadOnlyList<MenuCommandChoice> GetPushbackFaceChoices(string callsign) =>
        FindAircraft(callsign) is { } ac ? main.Ground.GetPushbackFaceChoices(ac) : [];

    /// <summary>
    /// The primary ground view model's Push back to… targets from the aircraft's stand, or from where it is held after a
    /// pushback, filled in place by its background live plan; a settled empty list for an aircraft not in the list.
    /// </summary>
    public PushTargetList GetPushbackTargets(string callsign) =>
        FindAircraft(callsign) is { } ac ? main.Ground.GetPushbackTargets(ac) : PushTargetList.Ready([]);

    /// <summary>The primary ground view model's preset taxi routes that resolve from the aircraft's taxi start, each sending <c>TAXI</c>.</summary>
    public IReadOnlyList<TaxiRouteRow> GetPresetTaxiChoices(string callsign) =>
        FindAircraft(callsign) is { } ac ? main.Ground.GetPresetTaxiChoices(ac) : [];

    /// <summary>The primary ground view model's runway entries and presets for the aircraft, grouped by runway end.</summary>
    public TaxiToRunwayMenu GetTaxiToRunwayChoices(string callsign) =>
        FindAircraft(callsign) is { } ac ? main.Ground.GetTaxiToRunwayChoices(ac) : TaxiToRunwayMenu.Empty;

    /// <summary>The primary ground view model's exits of the aircraft's assigned runway on <paramref name="side"/>.</summary>
    public IReadOnlyList<ExitAheadDto> GetRunwayExits(string callsign, ExitSide side) =>
        FindAircraft(callsign) is { } ac ? main.Ground.GetRunwayExits(ac, side) : [];

    public AirTaxiMenu GetAirTaxiChoices(string callsign) => FindAircraft(callsign) is { } ac ? main.Ground.GetAirTaxiChoices(ac) : AirTaxiMenu.Empty;

    /// <summary>Assumes the selected shadows through the main view model, which owns the bulk-assume call.</summary>
    public Task AssumeSelectedLiveTrafficAsync(IReadOnlyList<string> callsigns) => main.AssumeSelectedLiveTrafficAsync([.. callsigns]);

    public MenuItem BuildFavorites(IMenuAircraft? menuAircraft, MenuContext context) =>
        FavoritesContextMenu.Build(main, aircraft, context.Callsign, context.Initials);

    public IReadOnlyList<Control> BuildRpoItems(IReadOnlyList<string> callsigns) => RpoItems(main, callsigns);

    /// <summary>The controller's session settings as <paramref name="main"/> holds them.</summary>
    internal static MenuSession SessionOf(MainViewModel main) =>
        new(
            main.Preferences.UserInitials,
            main.SessionSoloTrainingMode,
            main.VfrCommandsForIfr,
            situation => QuickCommandListFor(main.Preferences, situation),
            main.SessionSoloAdvisoryPrefill,
            main.SessionSoloAdvisoryLiveCheck,
            main.Preferences.CommandScheme,
            main.Preferences.ShowQuickCommandIcons,
            main.ActiveTcp,
            main.ActingCallsign,
            main.ActingTrackFacilityId,
            main.ActiveScenarioPrimaryAirportId,
            main.MenuStudentPosition()
        );

    /// <summary>
    /// <paramref name="situation"/>'s quick-command list with every custom entry's texts as typed input sends them
    /// (<see cref="RouteFixAliases.TryPrepare"/>: macros expanded, verbs canonical), read from the preferences at each
    /// menu; catalog entries are unchanged. A text holding a route-fix alias is only expanded here, and made canonical once
    /// the click has replaced the alias (<see cref="SendGatedAsync"/>).
    /// </summary>
    private static IReadOnlyList<QuickCommandEntry> QuickCommandListFor(UserPreferences preferences, AircraftSituation situation) =>
        [
            .. preferences
                .GetQuickCommandList(situation)
                .Select(entry => (entry is CustomQuickCommandEntry custom) ? Prepared(custom, preferences) : entry),
        ];

    private static CustomQuickCommandEntry Prepared(CustomQuickCommandEntry entry, UserPreferences preferences) =>
        entry with
        {
            CommandText = PreparedText(entry.CommandText, preferences),
            GroundCommandText = string.IsNullOrWhiteSpace(entry.GroundCommandText)
                ? entry.GroundCommandText
                : PreparedText(entry.GroundCommandText, preferences),
        };

    // A text that no longer expands or parses (a macro or verb renamed since the editor saved it) goes out as far as it
    // got, so the server's rejection names it in the status line; the warning says why.
    private static string PreparedText(string text, UserPreferences preferences)
    {
        RouteFixAliases.TryPrepare(text, preferences.Macros, preferences.CommandScheme, out string prepared, out string? problem);
        WarnOnceOf(problem, text, prepared);
        return prepared;
    }

    // A text whose aliases were picked by the click, put in canonical verbs; an alias still standing waits for its part to run.
    private static string CanonicalText(string picked, UserPreferences preferences)
    {
        TypedCommandText.TryPrepare(picked, preferences.Macros, preferences.CommandScheme, out string prepared, out string? problem);
        WarnOnceOf(problem, picked, prepared);
        return prepared;
    }

    private static void WarnOnceOf(string? problem, string text, string sent)
    {
        if ((problem is not null) && WarnedQuickCommandTexts.TryAdd(text, true))
        {
            Log.CustomQuickCommandWillBeSent(text, sent, problem);
        }
    }

    /// <summary>
    /// The room's control items for <paramref name="callsigns"/> as <see cref="MainViewModel.BuildRpoMenuItems"/> builds
    /// them, detached from the scratch menu they were built into so the caller can place them.
    /// </summary>
    internal static IReadOnlyList<Control> RpoItems(MainViewModel main, IReadOnlyList<string> callsigns)
    {
        var scratch = new ContextMenu();
        main.BuildRpoMenuItems(scratch, [.. callsigns]);
        List<Control> items = [.. scratch.Items.OfType<Control>()];
        scratch.Items.Clear();
        return items;
    }

    /// <summary>The menu's own aircraft when it is <paramref name="callsign"/>'s, else that aircraft in the main view model's list.</summary>
    private AircraftModel? FindAircraft(string callsign) => FindAircraft(main, aircraft, callsign);

    private static AircraftModel? FindAircraft(MainViewModel main, AircraftModel? aircraft, string callsign) =>
        ((aircraft is not null) && string.Equals(aircraft.Callsign, callsign, StringComparison.Ordinal))
            ? aircraft
            : main.Aircraft.FirstOrDefault(a => string.Equals(a.Callsign, callsign, StringComparison.Ordinal));

    /// <summary>One <see cref="ObserveAircraftUpdates"/> handle: disposing it stops the calls.</summary>
    private sealed class AircraftUpdateSubscription(MainViewModel main, Action onUpdate) : IDisposable
    {
        public void Dispose() => main.AircraftModelUpdated -= onUpdate;
    }
}

internal static partial class ClientMenuHostLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "{Warning}")]
    internal static partial void PatternEntryActiveRunwaysWarning(this ILogger logger, string warning);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Edit flight plan: {Callsign} is no longer in the aircraft list; no editor opened")]
    internal static partial void EditFlightPlanIsNoLonger(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Draw taxi route: {Callsign} is no longer in the aircraft list; no route drawing started")]
    internal static partial void DrawTaxiRouteIsNoLonger(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Draw heading: {Callsign} is no longer in the aircraft list; no heading started")]
    internal static partial void DrawHeadingIsNoLongerIn(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Draw route: {Callsign} is no longer in the aircraft list; no route drawing started")]
    internal static partial void DrawRouteIsNoLongerIn(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Push route: {Callsign} is no longer in the aircraft list; no tug move started")]
    internal static partial void PushRouteIsNoLongerIn(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Custom quick command '{Text}' will be sent as '{Sent}': {Problem}")]
    internal static partial void CustomQuickCommandWillBeSent(this ILogger logger, string text, string sent, string problem);
}
