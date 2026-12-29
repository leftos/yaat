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
