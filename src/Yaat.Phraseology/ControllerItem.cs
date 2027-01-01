namespace Yaat.Phraseology;

/// <summary>One instruction of a controller.</summary>
public abstract record ControllerItem : Item
{
    private protected ControllerItem() { }
}

/// <summary>
/// A taxi clearance: "runway 30, taxi via T, U, W" or "taxi to gate 29 via W, V", then the runways on the way and where it stops first.
/// </summary>
/// <param name="To">Where the taxi ends.</param>
/// <param name="Path">What it follows, in order; empty when nothing is named.</param>
/// <param name="OnTheWay">The runways on it, up to the first hold short.</param>
public sealed record TaxiItem(TaxiTo To, IReadOnlyList<PathPiece> Path, RunwaysOnTheWay OnTheWay) : ControllerItem;

/// <summary>The release from a hold short of a taxiway: "continue taxiing", then the runways after it.</summary>
/// <param name="OnTheWay">The runways after it, up to the next hold short.</param>
public sealed record ContinueTaxiingItem(RunwaysOnTheWay OnTheWay) : ControllerItem;

/// <summary>A crossing clearance: "cross runway 28R at B", then the runways after it.</summary>
/// <param name="Runway">The runway to cross.</param>
/// <param name="AtTaxiway">The taxiway it is crossed on; null when it is not said.</param>
/// <param name="OnTheWay">The runways after it.</param>
public sealed record CrossRunwayItem(string Runway, string? AtTaxiway, RunwaysOnTheWay OnTheWay) : ControllerItem;

/// <summary>"hold position".</summary>
public sealed record HoldPositionItem : ControllerItem;

/// <summary>A frequency change: "contact Tower, 127.2".</summary>
/// <param name="Position">The position as it is named to this crew.</param>
/// <param name="FrequencyMhz">Its frequency.</param>
public sealed record ContactItem(Name Position, double FrequencyMhz) : ControllerItem;

/// <summary>
/// A pushback: "pushback onto T approved, face south", or "pushback onto T at your discretion, face south, call for taxi".
/// </summary>
/// <param name="Onto">Where the push ends.</param>
/// <param name="Facing">How the aircraft stands after it; null when it is not said.</param>
/// <param name="AtYourDiscretion">Whether the crew pushes when it likes and calls again for taxi.</param>
public sealed record PushbackItem(PushPlace Onto, PushFacing? Facing, bool AtYourDiscretion) : ControllerItem;

/// <summary>"stand by", then why.</summary>
/// <param name="Reason">Why the crew waits; null when it is not said.</param>
public sealed record StandByItem(StandbyReason? Reason) : ControllerItem;

/// <summary>Where a taxi ends.</summary>
public abstract record TaxiTo
{
    private protected TaxiTo() { }
}

/// <summary>A departure runway, which is said before the taxi.</summary>
/// <param name="Runway">The runway ("28R").</param>
public sealed record ToRunway(string Runway) : TaxiTo;

/// <summary>A stand.</summary>
/// <param name="Stand">The stand.</param>
public sealed record ToStand(StandName Stand) : TaxiTo;

/// <summary>A stand's name with the noun it takes: "gate 29", "parking RON9".</summary>
/// <param name="Noun">The noun before it.</param>
/// <param name="Name">The name as it is written.</param>
public sealed record StandName(StandNoun Noun, string Name);

/// <summary>What a piece of a taxi path is. Its letters do not tell, once players choose the names.</summary>
public enum PathPieceKind
{
    Taxiway,
    Runway,
}

/// <summary>One piece of a taxi path, or what it holds short of.</summary>
/// <param name="Kind">Whether it is a taxiway or a runway taxied along.</param>
/// <param name="Name">Its name.</param>
public sealed record PathPiece(PathPieceKind Kind, string Name);

/// <summary>The runways ahead that a clearance speaks of, in route order, up to the first place the aircraft must stop at.</summary>
/// <param name="Cross">The runways cleared to cross before it, in order.</param>
/// <param name="HoldShortOf">The runway or the taxiway to hold short of after them; null when there is none.</param>
public sealed record RunwaysOnTheWay(IReadOnlyList<string> Cross, PathPiece? HoldShortOf);

/// <summary>Where a push ends.</summary>
public abstract record PushPlace
{
    private protected PushPlace() { }
}

/// <summary>A taxiway.</summary>
/// <param name="Taxiway">Its name.</param>
public sealed record OntoTaxiway(string Taxiway) : PushPlace;

/// <summary>A ramp spot.</summary>
/// <param name="Spot">Its name without the noun ("7A").</param>
public sealed record OntoSpot(string Spot) : PushPlace;

/// <summary>How a pushed aircraft stands: "face south" or "tail south".</summary>
/// <param name="ByTail">Whether the tail points that way instead of the nose.</param>
/// <param name="Toward">The direction.</param>
public sealed record PushFacing(bool ByTail, CompassPoint Toward);
