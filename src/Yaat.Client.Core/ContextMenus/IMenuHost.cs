using Avalonia;
using Avalonia.Controls;
using Yaat.Client.Services;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;

namespace Yaat.Client.ContextMenus;

/// <summary>
/// What a catalog entry's builder needs from the surface that owns the menu: the send path, the popups and flyouts, the
/// ground choices and route drawing. A surface's own canvas items — every view's view section — are not here: the view
/// builds them with <see cref="CanvasMenuItems"/> from its own canvas state.
/// </summary>
public interface IMenuHost
{
    /// <summary>The controller's session settings — initials, solo-training flag, "VFR commands for IFR aircraft" — the menu is built with.</summary>
    MenuSession Session { get; }

    /// <summary>For <paramref name="callsign"/>, sends <paramref name="command"/> on behalf of <paramref name="initials"/>.</summary>
    Task SendAsync(string callsign, string command, string initials);

    /// <summary>
    /// For <paramref name="callsign"/>, sends <paramref name="command"/>, text the controller authored, on behalf of
    /// <paramref name="initials"/> through the "VFR commands for IFR aircraft" gate, as typed input and favorites go.
    /// </summary>
    Task SendGatedAsync(string callsign, string command, string initials);

    /// <summary>
    /// For <paramref name="callsign"/>, sends <paramref name="command"/> on behalf of <paramref name="initials"/> and hands back
    /// the sim's answer, which a flyout that stays open on a refusal reads; null when the command never reached the sim.
    /// </summary>
    Task<CommandResultDto?> SendForResultAsync(string callsign, string command, string initials);

    /// <summary>
    /// Every aircraft the client holds, as the traffic-advisory matcher's candidates (<see cref="AdvisoryCandidates.From"/>),
    /// the commanded aircraft included; the solo advisory flyout's live check matches against them.
    /// </summary>
    IReadOnlyList<TrafficAdvisoryCandidate> GetAdvisoryCandidates();

    /// <summary>
    /// Calls <paramref name="onUpdate"/> on the UI thread once after each burst of aircraft updates the client receives, until
    /// the returned handle is disposed; the solo advisory flyout re-runs its live check on it while open.
    /// </summary>
    IDisposable ObserveAircraftUpdates(Action onUpdate);

    /// <summary>Where the navigation data puts the fix <paramref name="name"/>; null when it has none by that name.</summary>
    LatLon? GetFixPosition(string name);

    /// <summary>
    /// The reporting points the over form offers for an aircraft at <paramref name="position"/>: the fixes within the matcher's
    /// landmark radius, nearest first, at most <see cref="SoloAdvisoryModel.MaxReportingPoints"/>.
    /// </summary>
    IReadOnlyList<string> GetReportingPointsNear(LatLon position);

    /// <summary>
    /// The reporting points the Report when flyout offers an aircraft at <paramref name="position"/>: the fixes within
    /// <see cref="NearbyReportingPoint.ReportWhenNearbyRadiusNm"/> that are visual reporting points (a bundled custom point or a
    /// <c>VP</c> VFR waypoint; never an airport, terminal or lat/lon waypoint) whose names <c>REPORT</c> takes, nearest first, at most
    /// <see cref="NearbyReportingPoint.ReportWhenMaxNearbyPoints"/>, each with its distance and true bearing from
    /// <paramref name="position"/>.
    /// </summary>
    IReadOnlyList<NearbyReportingPoint> GetReportingPointsNearby(LatLon position);

    /// <summary>
    /// Opens the surface's free-text input showing <paramref name="placeholder"/>, holding <paramref name="initialText"/>
    /// with the caret at <paramref name="caretIndex"/>, and hands the submitted text, trimmed, to <paramref name="onSubmit"/>,
    /// closing once it has run. A blank submit closes the popup without calling it.
    /// </summary>
    void ShowInputPopup(string placeholder, string initialText, int caretIndex, Func<string, Task> onSubmit);

    /// <summary>
    /// The point at <paramref name="position"/> as a fix-radial-distance the point menu's Direct to, Hold and Warp here
    /// items name; null while the surface's fixes are not loaded or none is near enough.
    /// </summary>
    string? DescribePoint(LatLon position);

    /// <summary>
    /// The Taxi here choices for <paramref name="callsign"/> to <paramref name="node"/>, routed to
    /// <paramref name="runwayEnd"/> when a threshold click names one: one disabled "No route found" choice when no route
    /// reaches it, one route's choice when one does, else one "Taxi here" choice grouping every route's choice, with no
    /// route of its own; each route carries the route it previews. Empty when the aircraft has no node to start from.
    /// </summary>
    IReadOnlyList<MenuCommandChoice> GetTaxiChoices(string callsign, GroundNodeDto node, string? runwayEnd);

    /// <summary>
    /// The hold-short nodes Taxi to runway offers <paramref name="callsign"/> for <paramref name="runwayEnd"/> of
    /// <paramref name="runwayName"/> after a click on its surface at <paramref name="click"/>: the route-nearest hold
    /// short, the one nearest the click, and the route-nearest of those at that end's threshold (full length), each node
    /// once with every reason it was picked. They run from the click along the runway: by the along-runway distance
    /// between each and the click, both projected onto that end's centerline, ties nearer the end's threshold first.
    /// Empty when the aircraft or the runway is not found.
    /// </summary>
    IReadOnlyList<RunwayHoldShortTarget> GetRunwayHoldShortTargets(string callsign, string runwayName, string runwayEnd, LatLon click);

    /// <summary>
    /// The text and caret the point menu's Custom taxi… input opens with at <paramref name="node"/>, naming
    /// <paramref name="runwayEnd"/> when a threshold click names one.
    /// </summary>
    MenuTextSeed GetCustomTaxiSeed(GroundNodeDto node, string? runwayEnd);

    /// <summary>
    /// The taxiways meeting at <paramref name="node"/>, each once, leaving out runway centerlines and the ramp, which the
    /// point menu's title names a taxi node by; empty when the node is not in the surface's ground layout.
    /// </summary>
    IReadOnlyList<string> GetNodeTaxiwayNames(GroundNodeDto node);

    /// <summary>
    /// The taxiway the hold-short <paramref name="node"/> sits on, which the point menu's title names a hold short by;
    /// null when the node is not in the surface's ground layout or no named taxiway leads to it.
    /// </summary>
    string? GetHoldShortTaxiwayName(GroundNodeDto node);

    /// <summary>
    /// Whether the tug planner finds a move for <paramref name="callsign"/> from where it stands to
    /// <paramref name="node"/>, which the point menu's Push to needs; false when the aircraft or the node is not found.
    /// </summary>
    bool CanTugReach(string callsign, GroundNodeDto node);

    /// <summary>
    /// Whether <paramref name="callsign"/> stands on a taxiway a push back could start from, cheap enough to ask while a menu is
    /// built; <see cref="GetPushPastAsync"/> may still find no point behind it. False wherever that is
    /// <see cref="PushPastMenu.Empty"/> by the aircraft, its phase or where it stands.
    /// </summary>
    bool StandsOnPushTaxiway(string callsign);

    /// <summary>
    /// The points behind <paramref name="callsign"/>, stopped on a taxiway, that a tug can push it back past: the crossing
    /// taxiways and the taxiway's own spots, nearest first, each with its finished <c>PUSHP</c> command. A point whose tow the
    /// sim would refuse for what is in the way is still a row. <see cref="PushPastMenu.Empty"/> when the aircraft is unknown,
    /// no layout is loaded, it stands on no taxiway or holds over a runway, or its phase is one <c>PUSHP</c> is refused in:
    /// holding short of a runway, crossing or leaving one, following, lining up or lined up, or under tow. An aircraft still
    /// rolling in a taxi has its rows, which the sim refuses until it stops. Asked on the UI thread; the search, too slow for it,
    /// runs off it.
    /// </summary>
    Task<PushPastMenu> GetPushPastAsync(string callsign);

    /// <summary>
    /// The one row for pushing <paramref name="callsign"/> back past <paramref name="node"/>, with the command
    /// <see cref="GetPushPastAsync"/>'s row has where a taxiway crosses or a spot sits there; <see cref="PushPastMenu.Empty"/> also
    /// when the node is not behind the aircraft on the taxiway it stands on.
    /// </summary>
    PushPastMenu GetPushPastAt(string callsign, GroundNodeDto node);

    /// <summary>
    /// The minimum vectoring altitude sector covering <paramref name="position"/>: its name and floor in feet MSL; null
    /// when none covers it.
    /// </summary>
    (string Sector, int FloorFtMsl)? GetMva(LatLon position);

    /// <summary>
    /// The runway ends the pattern entries' flyout offers at <paramref name="airportId"/> for the physical type
    /// <paramref name="aircraftType"/>, in its order (<see cref="PatternRunwayChoices.For"/>): the room's active ends that
    /// it lands on — used for arrivals or both ways (<c>A28R</c>, <c>30</c>), never a departure-only end (<c>D28L</c>,
    /// <see cref="PatternRunwayChoices.ActiveArrivalEnds"/>) — grouped first, the rest after, each group in runway order
    /// with the short ends last. Empty when the navigation data has no runways there.
    /// </summary>
    IReadOnlyList<PatternRunwayChoice> GetPatternRunwayChoices(string airportId, string aircraftType);

    /// <summary>
    /// The room's active runway ends at <paramref name="airportId"/> that it lands on, in the room's order
    /// (<see cref="PatternRunwayChoices.ActiveArrivalEnds"/>): <c>30, A28R</c> gives <c>30</c>, then <c>28R</c>.
    /// </summary>
    IReadOnlyList<string> GetActiveArrivalEnds(string airportId);

    /// <summary>
    /// Whether the room gives <paramref name="airportId"/> (in either form, <c>KOAK</c> or <c>OAK</c>) an operating control
    /// tower; an airport the room does not name is untowered.
    /// </summary>
    bool IsToweredAirport(string airportId);

    /// <summary>
    /// The fixes a menu fix box offers for <paramref name="partial"/>, as the command bar offers them after <c>DCT</c>: the
    /// menu aircraft's route fixes that start with it first, then the navigation data's; empty for an empty partial.
    /// </summary>
    IReadOnlyList<string> SuggestFixes(string partial);

    /// <summary>The field elevation in feet of <paramref name="destination"/>, or of the surface's primary airport when it has none.</summary>
    double GetFieldElevation(string? destination);

    /// <summary>
    /// Arms <paramref name="callsign"/> behind <paramref name="traffic"/> on the surface's ground view: its next point menu for
    /// the aircraft is titled <c>Behind {traffic}</c> and what it sends waits for that traffic (<see cref="MenuClick.Behind"/>).
    /// </summary>
    void ArmBehind(string callsign, string traffic);

    /// <summary>Ends the armed behind once the point menu built for it has sent its command.</summary>
    void DisarmBehind();

    /// <summary>Puts the surface into drawing a route for <paramref name="callsign"/>.</summary>
    void EnterDrawRoute(string callsign);

    /// <summary>
    /// Starts drawing a heading for <paramref name="callsign"/> on a Radar, which sends <c>FH</c> at the next left click: on the
    /// menu's own Radar, else on the active one, else the main one, shown first.
    /// </summary>
    void EnterDrawHeading(string callsign);

    /// <summary>
    /// Starts drawing a route for <paramref name="callsign"/> on a Radar, whose left clicks place the waypoints: on the menu's
    /// own Radar, else on the active one, else the main one, shown first. Not the surface's taxi route (<see cref="EnterDrawRoute"/>).
    /// </summary>
    void EnterRadarDrawRoute(string callsign);

    /// <summary>
    /// Opens the surface's free-text command popup for <paramref name="callsign"/>, and sends what the controller types
    /// on behalf of <paramref name="initials"/> through the VFR gate, as typed input goes.
    /// </summary>
    void ShowCommandFlyout(string callsign, string initials);

    /// <summary>
    /// Opens the surface's note popup for <paramref name="callsign"/>, prefilled with <paramref name="currentNote"/>, and
    /// hands the finished <c>NOTE</c> command it builds to <paramref name="sendCommand"/>.
    /// </summary>
    void ShowNoteFlyout(string callsign, string currentNote, Func<string, Task> sendCommand);

    /// <summary>Opens the flight-plan editor for <paramref name="callsign"/>.</summary>
    void OpenFlightPlanEditor(string callsign);

    /// <summary>
    /// Every other aircraft on the ground in the sim, nearest to <paramref name="callsign"/> first, each as seen from it
    /// (<see cref="RelativeGeometry.GroundTrafficRow"/>), which the Follow… and Give way to… submenus list; never a delayed
    /// spawn. Empty when there are none or <paramref name="callsign"/> is not found.
    /// </summary>
    IReadOnlyList<MenuGroundTrafficRow> GetGroundTrafficRows(string callsign);

    /// <summary>The clock a live flyout refills on while it is open (<see cref="FlyoutLiveTick"/>).</summary>
    TimeProvider Clock { get; }

    /// <summary>
    /// Whether <paramref name="otherCallsign"/> stands on the taxi route <paramref name="callsign"/> still has ahead of it,
    /// which the ground For line names (<c>on SWA602's route</c>); false when either is not found or there is no route.
    /// </summary>
    bool IsOnTaxiRoute(string callsign, string otherCallsign);

    /// <summary>
    /// Highlights <paramref name="callsign"/>'s datablock on the ground, radar and scope views while a traffic row under the
    /// pointer names it, replacing the aircraft highlighted before; null clears it. A highlight the controller set by hand stays.
    /// </summary>
    void HighlightAircraft(string? callsign);

    /// <summary>
    /// Every other airborne aircraft in the sim, at any distance, nearest <paramref name="callsign"/> first, each as seen from
    /// it with its direction of flight and pattern leg (<see cref="AirborneTrafficRows.Row"/>), which the Report traffic in
    /// sight… and Follow traffic… flyouts list and filter; never a delayed spawn or a live-traffic shadow. Empty when there are
    /// none or <paramref name="callsign"/> is not found.
    /// </summary>
    IReadOnlyList<MenuAirborneTrafficRow> GetAirborneTraffic(string callsign);

    /// <summary>
    /// The Hold short of… ladder for <paramref name="callsign"/>'s taxi route: the line naming the route, the line saying
    /// where the aircraft is now, one stop per bar along the remaining route, nearest first, with its finished <c>HS</c>
    /// command and the route to its bar and the bar's position the ground views preview while the stop is pointed at or
    /// focused, and where the route ends; <see cref="HoldShortMenu.Empty"/> when the aircraft is unknown, and its route
    /// line (null without a taxi route) with no stops when its route does not resolve.
    /// </summary>
    HoldShortMenu GetHoldShortChoices(string callsign);

    /// <summary>Previews <paramref name="route"/> on the surface; null clears the preview.</summary>
    void SetRoutePreview(TaxiRoute? route);

    /// <summary>
    /// Draws the tow <paramref name="row"/> sends <paramref name="callsign"/> on, and the aircraft where it ends, on the ground
    /// views, replacing the one drawn before; null clears it. A tow the planner refuses draws nothing.
    /// </summary>
    void SetTowPreview(string callsign, PushPastRow? row);

    /// <summary>
    /// Whether <paramref name="route"/>, as a ground view draws its preview, runs under one of
    /// <paramref name="screenAreas"/>, rectangles in screen pixels: true when any ground view on show draws a part of it there.
    /// A menu fades on it while it covers the route it previews (<see cref="RoutePreviewFade"/>).
    /// </summary>
    bool IsRouteUnder(TaxiRoute route, IReadOnlyList<PixelRect> screenAreas);

    /// <summary>
    /// The taxi route <paramref name="callsign"/> still has ahead of it, as the surface reconstructs it; null when the
    /// aircraft is not found or has no route.
    /// </summary>
    TaxiRoute? GetRemainingTaxiRoute(string callsign);

    /// <summary>
    /// Shows <paramref name="preview"/> on the ground views, replacing the one shown before; null clears it. The radar
    /// views draw no scope preview; a row's map cue goes through <see cref="SetMapCue"/>.
    /// </summary>
    void SetScopePreview(ScopePreview? preview);

    /// <summary>
    /// Shows <paramref name="cue"/> on the map views, replacing the one shown before; null clears it. Each view places
    /// its ends against the aircraft it draws, so an aircraft it does not draw gets nothing.
    /// </summary>
    void SetMapCue(MapCue? cue);

    /// <summary>
    /// The pushback facings at <paramref name="callsign"/>'s stand, one per taxiway leaving it: each item's text and
    /// its finished <c>PUSH FACE</c> command, no preview; empty when the stand offers none.
    /// </summary>
    IReadOnlyList<MenuCommandChoice> GetPushbackFaceChoices(string callsign);

    /// <summary>
    /// The taxilanes, taxiways and taxi spots <paramref name="callsign"/> can be pushed back to from its stand when at
    /// parking, or from where it is held after a pushback, each with its finished <c>PUSH</c> command, its facings and the
    /// neighbour blocking it, in no particular order. The list may still be filling: it shows the shipped seed, or is
    /// computing, until the host's background live plan replaces it in place. A list already settled with no targets
    /// means there is nothing to plan (no layout, or the aircraft neither at a named stand nor held after a pushback).
    /// </summary>
    PushTargetList GetPushbackTargets(string callsign);

    /// <summary>
    /// The airport's preset taxi routes that resolve from where <paramref name="callsign"/> starts its taxi, for its own
    /// category and wake class: each route's name, taxiways, distance from the aircraft, finished <c>TAXI</c> command and
    /// resolved path to preview; empty when none applies.
    /// </summary>
    IReadOnlyList<TaxiRouteRow> GetPresetTaxiChoices(string callsign);

    /// <summary>
    /// The Taxi to runway flyout for <paramref name="callsign"/>: per runway end, the full-length entry and the
    /// intersections long enough for the aircraft, each with its via, distance, route to preview and the For departure and
    /// Hold short of runway commands, then the presets that end at that end. <see cref="TaxiToRunwayMenu.RunwayEnds"/>
    /// names every runway end of the airport up front, the assigned end first, then the departure ends, then the rest by
    /// runway number: the assigned and departure runways are searched when the menu opens, a runway with no hold short is
    /// empty, and any other runway is searched in the background the first time one of its ends is asked for
    /// (<see cref="TaxiToRunwayEndList.SearchRunwayOf"/>). The hold short the aircraft stands at, and a preset ending
    /// there, is never a row. <see cref="TaxiToRunwayMenu.Empty"/> when the aircraft is unknown or no layout is loaded.
    /// </summary>
    TaxiToRunwayMenu GetTaxiToRunwayChoices(string callsign);

    /// <summary>
    /// The named exits of <paramref name="callsign"/>'s assigned runway on <paramref name="side"/>, from the surface's ground
    /// layout, for the Exit left / Exit right flyout's "Exit at" box: each taxiway once, at its first connection on that side
    /// from the landing threshold when that connection's bar is at the runway's holding distance, with its distance from the
    /// threshold along the runway rounded to 100 ft and its turn-off angle, nearest the threshold first
    /// (<see cref="ExitAheadDto.Planned"/> always false). A taxiway whose first connection on that side rounds to 0 ft from the
    /// threshold or lies behind it is left out whole. Empty when the aircraft is unknown, is not landing at the layout's
    /// airport, has no assigned runway, or no layout or navigation data resolves it.
    /// </summary>
    IReadOnlyList<ExitAheadDto> GetRunwayExits(string callsign, ExitSide side);

    /// <summary>
    /// The Air taxi / Land flyout's destinations for <paramref name="callsign"/>, from the surface's ground layout: its
    /// helipads, parking positions and taxiway spots, each name once as <c>ATXI</c> and <c>LAND</c> resolve it, and per runway
    /// end the holding position a bare <c>ATXI 28R</c> resolves to with the end's other bars as located chips (<c>28R@E</c>),
    /// every chip one the sim resolves, a bar within 300 ft of the far threshold left out. Each group is nearest first by
    /// straight-line distance from the aircraft, rounded to 50 ft. A destination the aircraft stands at on the ground is left
    /// out. <see cref="AirTaxiMenu.Empty"/> when the aircraft is unknown or no layout is loaded.
    /// </summary>
    AirTaxiMenu GetAirTaxiChoices(string callsign);

    /// <summary>Puts the surface into drawing a tug move for <paramref name="callsign"/>.</summary>
    void EnterPushRoute(string callsign);

    /// <summary>
    /// Builds the Favorite Commands submenu. <paramref name="aircraft"/> is null when the menu has no aircraft model;
    /// the submenu itself is never null.
    /// </summary>
    MenuItem BuildFavorites(IMenuAircraft? aircraft, MenuContext context);

    /// <summary>
    /// The room's control items for <paramref name="callsigns"/> (take, give up, give and unassign control), opening with
    /// a separator; empty when the room has no one to hand control to.
    /// </summary>
    IReadOnlyList<Control> BuildRpoItems(IReadOnlyList<string> callsigns);

    /// <summary>
    /// Assumes control of the live-traffic shadows <paramref name="callsigns"/> names, in the order given. One host serves
    /// every view; only the list's click carries a multi-row selection, so only its call is ever non-empty.
    /// </summary>
    Task AssumeSelectedLiveTrafficAsync(IReadOnlyList<string> callsigns);

    /// <summary>
    /// The room's controller list as last refreshed, staffed and standby positions alike, and the TCP the controller operates
    /// as, which the Initiate handoff… and Point out… flyouts read as they open (<see cref="MenuPositions"/>).
    /// </summary>
    MenuPositions GetPositions();

    /// <summary>
    /// The most characters the room's STARS scratchpads hold, which the Scratchpad box refuses typed text past: 3, or 4 where
    /// the student's facility allows four-character scratchpads.
    /// </summary>
    int ScratchpadMaxLength { get; }
}

/// <summary>
/// What the coordination flyouts (<see cref="CoordinationFlyout"/>) list: the room's <paramref name="Controllers"/>, staffed
/// (<see cref="OnlineControllerDto.IsActive"/>) and standby alike, and the student's <paramref name="ActiveTcp"/>, the TCP the
/// controller operates as, and that <paramref name="ActivePosition"/> as the server describes it; each null before a scenario loads,
/// and the position also when the server did not find it.
/// </summary>
public sealed record MenuPositions(IReadOnlyList<OnlineControllerDto> Controllers, string? ActiveTcp, ActivePositionDto? ActivePosition);
