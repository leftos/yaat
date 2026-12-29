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
