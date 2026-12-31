namespace Yaat.Phraseology;

/// <summary>What a pilot asks ground for on a first call-up.</summary>
public enum RequestKind
{
    Pushback,
    ReadyToTaxi,
    TaxiToParking,
}

/// <summary>Where a departure is filed to, and under which flight rules.</summary>
/// <param name="Vfr">True for visual flight rules, false for instrument flight rules.</param>
/// <param name="Airport">The destination airport's name.</param>
public sealed record FlightTo(bool Vfr, Name Airport);

/// <summary>A pilot's own call.</summary>
public abstract record PilotCallItem : Item
{
    private protected PilotCallItem() { }
}

/// <summary>A request from a place: a push, ready to taxi, or taxi to parking.</summary>
/// <param name="Kind">Which request.</param>
/// <param name="At">Where the pilot calls from.</param>
/// <param name="Atis">The ATIS information letter; null when none is stated.</param>
/// <param name="To">The destination; null when none is stated. Only a ready-to-taxi call says it.</param>
public sealed record RequestItem(RequestKind Kind, CallPlace At, char? Atis, FlightTo? To) : PilotCallItem;

/// <summary>The re-ask of a request to push that was not answered.</summary>
/// <param name="At">Where the pilot calls from.</param>
public sealed record StillWaitingOnPushbackItem(CallPlace At) : PilotCallItem;

/// <summary>Holding short of the departure runway, ready for departure.</summary>
/// <param name="Runway">The runway designator, "28R".</param>
public sealed record HoldingShortReadyItem(string Runway) : PilotCallItem;

/// <summary>Lined up on the runway, ready.</summary>
/// <param name="Runway">The runway designator, "28R".</param>
public sealed record LinedUpReadyItem(string Runway) : PilotCallItem;

/// <summary>What a departure asks a delivery student for, under its flight rules. The kinds are closed, so a test can walk them.</summary>
public abstract record DepartureAsked
{
    private DepartureAsked() { }

    /// <summary>An instrument departure, naming its destination when one is filed.</summary>
    /// <param name="Airport">The destination airport's name; null when none is filed.</param>
    public sealed record IfrTo(Name? Airport) : DepartureAsked;

    /// <summary>A visual departure, which never names a destination.</summary>
    /// <param name="Toward">The direction of flight; null when none is stated.</param>
    /// <param name="AltitudeFt">The filed cruise altitude in feet MSL; null when none is filed.</param>
    public sealed record Vfr(CompassPoint? Toward, int? AltitudeFt) : DepartureAsked;
}

/// <summary>Where an aircraft is after leaving the runway. The kinds are closed, so a test can walk them.</summary>
public abstract record ExitSpot
{
    private ExitSpot() { }

    /// <summary>On a taxiway.</summary>
    /// <param name="Taxiway">The taxiway's name.</param>
    public sealed record OnTaxiway(string Taxiway) : ExitSpot;

    /// <summary>On another runway.</summary>
    /// <param name="Runway">The runway designator, "1L".</param>
    public sealed record OnRunway(string Runway) : ExitSpot;
}

/// <summary>A departure's request to clearance delivery.</summary>
/// <param name="At">Where the pilot calls from.</param>
/// <param name="Atis">The ATIS information letter; null when none is stated.</param>
/// <param name="Departure">What the departure asks for.</param>
public sealed record ClearanceRequestItem(CallPlace At, char? Atis, DepartureAsked Departure) : PilotCallItem;

/// <summary>A departure from an untowered field asking for its release.</summary>
/// <param name="Runway">The runway designator, "28R".</param>
/// <param name="Airport">The field's name.</param>
public sealed record ReleaseRequestItem(string Runway, Name Airport) : PilotCallItem;

/// <summary>An arrival clear of the landing runway asking for taxi.</summary>
/// <param name="Runway">The runway it cleared; null or empty when none is known.</param>
/// <param name="At">Where it is; null when no place is named.</param>
/// <param name="To">The parking it wants; null when none is named.</param>
public sealed record TaxiInRequestItem(string? Runway, ExitSpot? At, StandName? To) : PilotCallItem;

/// <summary>A departure that gave up its takeoff, clear of the runway again, asking for taxi back to it.</summary>
/// <param name="Runway">The runway it cleared and asks for, "28R".</param>
/// <param name="At">Where it is; null when no place is named.</param>
public sealed record TaxiBackRequestItem(string Runway, ExitSpot? At) : PilotCallItem;

/// <summary>A VFR arrival asking the tower for closed traffic.</summary>
/// <param name="Miles">The distance from the field in whole nautical miles.</param>
/// <param name="Direction">The direction from the field.</param>
/// <param name="AltitudeFt">The altitude in feet MSL; no altitude is said at 0 or less.</param>
/// <param name="Atis">The ATIS information letter; null when none is stated.</param>
public sealed record ClosedTrafficRequestItem(int Miles, CompassPoint Direction, int AltitudeFt, char? Atis) : PilotCallItem;

/// <summary>The re-call after an initial call that was not answered: "how do you hear me?".</summary>
public sealed record InitialContactRecallItem : PilotCallItem;

/// <summary>On final for an instrument approach, naming it.</summary>
/// <param name="Approach">The approach's name with its runway: "ILS 28R", "ILS two eight right".</param>
public sealed record OnFinalApproachItem(Name Approach) : PilotCallItem;

/// <summary>On final with no approach to name, stating the distance from the runway.</summary>
/// <param name="Miles">The distance in whole nautical miles, 0 or above.</param>
/// <param name="Runway">The runway designator, "28R".</param>
/// <param name="Atis">The ATIS information letter; null when none is stated.</param>
public sealed record OnFinalMilesItem(int Miles, string Runway, char? Atis) : PilotCallItem;

/// <summary>An arrival asking which approach to expect. It names neither a runway nor an approach, since the controller assigns both.</summary>
public sealed record ApproachAssignmentRequestItem : PilotCallItem;

/// <summary>The answer to a say-again from a pilot that has not transmitted.</summary>
public sealed record NothingToRepeatItem : PilotCallItem;

/// <summary>The callsign alone, the answer to a say-again of the callsign.</summary>
public sealed record CallsignOnlyItem : PilotCallItem;

/// <summary>An instrument arrival's first call to the tower.</summary>
/// <param name="Runway">The runway it expects; null or empty when none is known.</param>
/// <param name="Assigned">The heading and speed it was assigned.</param>
/// <param name="Atis">The ATIS information letter; null when none is stated.</param>
public sealed record TowerCheckInItem(string? Runway, AssignedVector Assigned, char? Atis) : PilotCallItem;

/// <summary>An instrument flight's first call to approach or center.</summary>
/// <param name="Vertical">What it reports of its altitude; null when it reports none.</param>
/// <param name="Assigned">The heading and speed it was assigned.</param>
/// <param name="Atis">The ATIS information letter; null when none is stated.</param>
public sealed record RadarCheckInItem(VerticalState? Vertical, AssignedVector Assigned, char? Atis) : PilotCallItem;

/// <summary>A visual flight's first call in the air: its type, position, altitude and request.</summary>
public sealed record VfrCheckInItem : PilotCallItem
{
    /// <summary>True when the call is to a center, which hears the altitude before the position.</summary>
    public required bool ToCenter { get; init; }

    /// <summary>The aircraft type, its designator written and its name spoken; null when it is not known.</summary>
    public required Name? Type { get; init; }

    /// <summary>The distance from the field in whole nautical miles.</summary>
    public required int Miles { get; init; }

    /// <summary>The direction from the field.</summary>
    public required CompassPoint Direction { get; init; }

    /// <summary>The field the position is given from; null when it is not named.</summary>
    public required Name? Anchor { get; init; }

    /// <summary>The altitude in feet MSL; no altitude is said at 0 or less.</summary>
    public required int AltitudeFt { get; init; }

    /// <summary>The heading and speed it was assigned.</summary>
    public required AssignedVector Assigned { get; init; }

    /// <summary>What it asks for.</summary>
    public required VfrIntent Intent { get; init; }

    /// <summary>The ATIS information letter; null when none is stated.</summary>
    public required char? Atis { get; init; }
}

/// <summary>The legs of a traffic pattern a pilot reports turning onto.</summary>
public enum PatternLeg
{
    Crosswind,
    Downwind,
    Base,
    Final,
}

/// <summary>The side of a traffic pattern.</summary>
public enum PatternSide
{
    Left,
    Right,
}

/// <summary>Where on the downwind an aircraft is when it makes its midfield-downwind report.</summary>
public enum DownwindSpot
{
    Midfield,
    PastMidfield,
    AbeamNumbers,
}

/// <summary>The reminder at midfield downwind that the pilot has no landing clearance.</summary>
/// <param name="Runway">The runway designator, "28R".</param>
public sealed record MidfieldDownwindReminderItem(string Runway) : PilotCallItem;

/// <summary>The reminder on short final that the pilot has no landing clearance.</summary>
/// <param name="Runway">The runway designator, "28R".</param>
public sealed record ShortFinalReminderItem(string Runway) : PilotCallItem;

/// <summary>The report of turning onto a leg of the pattern.</summary>
/// <param name="Leg">The leg.</param>
/// <param name="Runway">The runway designator, "28R".</param>
public sealed record TurningLegItem(PatternLeg Leg, string Runway) : PilotCallItem;

/// <summary>The midfield-downwind report, worded by where the aircraft is when it is made.</summary>
/// <param name="Side">The side of the pattern.</param>
/// <param name="Spot">Where on the downwind the aircraft is.</param>
/// <param name="Runway">The runway designator, "28R".</param>
public sealed record MidfieldDownwindItem(PatternSide Side, DownwindSpot Spot, string Runway) : PilotCallItem;

/// <summary>The report of a distance on final. Unlike <see cref="OnFinalMilesItem"/> it names no station and no ATIS.</summary>
/// <param name="Miles">The distance in whole nautical miles, 0 or above.</param>
/// <param name="Runway">The runway designator, "28R".</param>
public sealed record MileFinalItem(int Miles, string Runway) : PilotCallItem;

/// <summary>The report of passing a fix.</summary>
/// <param name="Fix">The fix's name.</param>
public sealed record PassingFixItem(Name Fix) : PilotCallItem;

/// <summary>The report of being level at an altitude.</summary>
/// <param name="AltitudeFt">The altitude in feet MSL.</param>
public sealed record LevelItem(int AltitudeFt) : PilotCallItem;

/// <summary>The report of passing an altitude.</summary>
/// <param name="AltitudeFt">The altitude in feet MSL.</param>
/// <param name="ForFt">The altitude it is going to; null when none is assigned.</param>
public sealed record PassingAltitudeItem(int AltitudeFt, int? ForFt) : PilotCallItem;

/// <summary>The report of having left an altitude.</summary>
/// <param name="AltitudeFt">The altitude in feet MSL.</param>
/// <param name="ForFt">The altitude it is going to; null when none is assigned.</param>
public sealed record LeavingAltitudeItem(int AltitudeFt, int? ForFt) : PilotCallItem;

/// <summary>The leg a follower is extending. Not <see cref="PatternLeg"/>: it has upwind and no base or final.</summary>
public enum ExtensionLeg
{
    Upwind,
    Crosswind,
    Downwind,
}

/// <summary>What a follower says about its follow.</summary>
public abstract record FollowCall
{
    private FollowCall() { }

    /// <summary>Separation cannot be kept, so the follow is broken off.</summary>
    public sealed record SeparationLost : FollowCall;

    /// <summary>The traffic is lost from sight, so the follower holds and asks for taxi instructions.</summary>
    public sealed record TrafficLost : FollowCall;

    /// <summary>The leg is extended as far as it goes and the follower cannot turn.</summary>
    /// <param name="Leg">The leg being extended.</param>
    public sealed record UnableToTurn(ExtensionLeg Leg) : FollowCall;

    /// <summary>The follow is given up: the downwind goes on and a base turn is asked for.</summary>
    public sealed record UnableToFollow : FollowCall;

    /// <summary>S-turns to open the spacing.</summary>
    public sealed record STurning : FollowCall;

    /// <summary>A turn out to fall in behind traffic the follower is ahead of.</summary>
    public sealed record FallingInBehind : FollowCall;

    /// <summary>The downwind is extended to open the spacing.</summary>
    public sealed record ExtendingDownwind : FollowCall;

    /// <summary>A turn to the downwind to let the traffic pass, asking for a base turn.</summary>
    public sealed record TurningDownwind : FollowCall;
}

/// <summary>A follower's call about its follow or its spacing.</summary>
/// <param name="Call">What is said.</param>
/// <param name="Lead">The traffic followed, by callsign: said in the instructor's text only.</param>
public sealed record FollowItem(FollowCall Call, string Lead) : PilotCallItem;

/// <summary>The side of the landing runway an exit instruction names.</summary>
public enum ExitTurn
{
    Left,
    Right,
}

/// <summary>What a pilot says when it cannot leave the runway as instructed. The kinds are closed, so a test can walk them.</summary>
public abstract record ExitCall
{
    private ExitCall() { }

    /// <summary>The named taxiway exit cannot be made.</summary>
    /// <param name="Taxiway">The taxiway's name.</param>
    public sealed record ByTaxiway(string Taxiway) : ExitCall;

    /// <summary>The named taxiway is not ahead on the runway.</summary>
    /// <param name="Taxiway">The taxiway's name.</param>
    public sealed record NoneAhead(string Taxiway) : ExitCall;

    /// <summary>The exit onto a runway cannot be made.</summary>
    /// <param name="Runway">The designator as the host writes it, "8R": written verbatim and spelled when spoken.</param>
    public sealed record OntoRunway(string Runway) : ExitCall;

    /// <summary>The runway to exit onto is behind the aircraft.</summary>
    /// <param name="Runway">The designator as the host writes it, "1R": written verbatim and spelled when spoken.</param>
    public sealed record RunwayBehind(string Runway) : ExitCall;

    /// <summary>The runway to exit onto does not cross the landing runway.</summary>
    /// <param name="Runway">The designator as the host writes it, "10R": written verbatim and spelled when spoken.</param>
    /// <param name="LandingRunway">The landing runway's designator, as the host writes it.</param>
    public sealed record RunwayDoesNotCross(string Runway, string LandingRunway) : ExitCall;

    /// <summary>There is no room on the runway to exit onto, short of the next runway.</summary>
    /// <param name="Runway">The designator as the host writes it, "1L": written verbatim and spelled when spoken.</param>
    /// <param name="ShortOf">The next runway's designator, as the host writes it.</param>
    public sealed record NoRoomShortOf(string Runway, string ShortOf) : ExitCall;

    /// <summary>The runway to exit onto does not go to the named side.</summary>
    /// <param name="Side">The side named.</param>
    /// <param name="Runway">The designator as the host writes it, "4": written verbatim and spelled when spoken.</param>
    public sealed record OnSide(ExitTurn Side, string Runway) : ExitCall;

    /// <summary>Stopped on the runway with no exit ahead.</summary>
    /// <param name="BackTaxiTo">The taxiway to back-taxi to, said as written; null when there is none.</param>
    public sealed record Stopped(string? BackTaxiTo) : ExitCall;
}

/// <summary>A pilot's report that it cannot leave the runway as instructed.</summary>
/// <param name="Call">What is said.</param>
public sealed record ExitUnableItem(ExitCall Call) : PilotCallItem;
