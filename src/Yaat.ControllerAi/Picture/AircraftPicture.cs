namespace Yaat.ControllerAi.Picture;

/// <summary>One aircraft of the picture.</summary>
public sealed record AircraftPicture
{
    /// <summary>Its stable id; ordinal order breaks ties.</summary>
    public required string Id { get; init; }

    public required AircraftKind Kind { get; init; }

    /// <summary>
    /// Its departure, while the tower's plan for it is to leave and it is airborne and the AI's to work; null for any other
    /// aircraft.
    /// </summary>
    public required DepartureOut? Departing { get; init; }

    /// <summary>The field whose surface it is on, as normalised by the host; null in the air, or when unknown.</summary>
    public required string? FieldId { get; init; }

    /// <summary>The AI position responsible for it; null when none is.</summary>
    public required string? ResponsiblePositionId { get; init; }

    public required Place Place { get; init; }

    /// <summary>
    /// The taxi route it drives: the one it is assigned, or behind another aircraft its way after that one. Null in the air, or when it
    /// drives none.
    /// </summary>
    public required FieldRoute? Route { get; init; }

    /// <summary>
    /// The number of the taxi route it is assigned, which may be another than <see cref="Route"/>; 0 when it has none. Another route has
    /// another number, and a route that is extended keeps its own. A name, not an order.
    /// </summary>
    public int RouteNumber { get; init; }

    /// <summary>The aircraft it waits for, sorted by <see cref="HeldUp.By"/>, ordinal, then <see cref="HeldUp.Cause"/>, each pair once.</summary>
    public IReadOnlyList<HeldUp> HeldUpBy { get; init; } = [];

    /// <summary>
    /// What it was told and has not begun, in the order it was told; an order that waits for several aircraft is given once for each.
    /// </summary>
    public IReadOnlyList<PendingOrder> Told { get; init; } = [];

    /// <summary>Where it is in its field's frame; null in the air, or when the host has no map of the field.</summary>
    public FieldPoint? Position { get; init; }

    /// <summary>Which way its nose points; null when <see cref="Position"/> is.</summary>
    public FieldDirection? Facing { get; init; }

    /// <summary>
    /// It is on the movement area, or its wing reaches over it, and not on the ramp or at a stand. Read only of an aircraft that may be in
    /// the way where it is, one that drives no route now or has an order that waits for another aircraft, and of a rolling one. Null for any
    /// other, and for one using a runway or without a map of its field.
    /// </summary>
    public bool? OnMovementArea
    {
        get => OnMovementAreaAnswer.Value;
        init => OnMovementAreaAnswer = new Lazy<bool?>(value);
    }

    /// <summary><see cref="OnMovementArea"/> as a host that works it out only when a rule reads it gives it.</summary>
    public Lazy<bool?> OnMovementAreaAnswer { get; init; } = NoAnswer;

    /// <summary>It is on the ground and moves faster than a walking creep: over one knot.</summary>
    public bool Rolling { get; init; }

    /// <summary>The aircraft's open taxi request; null when it has none, whatever else it asks for.</summary>
    public PilotAsk? Ask { get; init; }

    /// <summary>
    /// It is on or over a runway to land, roll out, line up or take off. False for one that has left the centreline for its exit, and for
    /// one that crosses the runway.
    /// </summary>
    public bool UsingRunway { get; init; }

    /// <summary>
    /// The map node nearest to it, found when first read and so only for the aircraft a rule asks about; it holds null in the air, or
    /// when the host has no map of the field.
    /// </summary>
    public Lazy<MapNode?> NearestNode { get; init; } = NoNode;

    /// <summary>Its tail is still inside a runway's hold lines.</summary>
    public bool TailInsideRunway { get; init; }

    /// <summary>It is an arrival stopped on its runway exit, or held just after clearing the runway.</summary>
    public bool StoppedOnRunwayExit { get; init; }

    private static readonly Lazy<MapNode?> NoNode = new((MapNode?)null);

    private static readonly Lazy<bool?> NoAnswer = new((bool?)null);
}

/// <summary>A node of the field's map.</summary>
/// <param name="Number">The number of the place, as <see cref="RouteLeg.To"/> gives it.</param>
/// <param name="Point">Where it is in the field's frame.</param>
public sealed record MapNode(int Number, FieldPoint Point);

/// <summary>Why an aircraft waits for another.</summary>
public enum HoldCause
{
    /// <summary>It gives way by itself, or has stopped in line behind it.</summary>
    Yields,

    /// <summary>It was told to give way and holds for it.</summary>
    ToldToGiveWay,

    /// <summary>It rolls on in line behind it and only keeps its distance.</summary>
    InTrail,
}

/// <summary>An aircraft another one waits for.</summary>
/// <param name="By">The id of the aircraft waited for.</param>
/// <param name="Cause">Why.</param>
public sealed record HeldUp(string By, HoldCause Cause);

/// <summary>What an aircraft was told to do.</summary>
public enum OrderKind
{
    /// <summary>To taxi along a route.</summary>
    Taxi,

    /// <summary>Anything else.</summary>
    Other,
}

/// <summary>An order given to an aircraft that it has not begun to carry out.</summary>
/// <param name="Kind">What it was told to do.</param>
/// <param name="WaitsForAircraft">The id of the aircraft that has to pass first; null when the order waits for none.</param>
/// <param name="FromAi">A controller of the AI's gave it.</param>
public sealed record PendingOrder(OrderKind Kind, string? WaitsForAircraft, bool FromAi);

/// <summary>What a pilot asks for.</summary>
public enum AskKind
{
    /// <summary>To taxi out to depart.</summary>
    TaxiOut,

    /// <summary>To taxi in to park.</summary>
    TaxiIn,

    /// <summary>What to do, told to give way to an aircraft that has stopped.</summary>
    PastStoppedTraffic,
}

/// <summary>A pilot's request that is still open, whether or not the controller has heard it.</summary>
/// <param name="Kind">What is asked for.</param>
public sealed record PilotAsk(AskKind Kind)
{
    /// <summary>The controller has answered this asking, with a standby; a pilot who asks again has no answer yet.</summary>
    public bool Answered { get; init; }

    /// <summary>When the controller heard the request, in the picture's time; the first ask when no later hearing is recorded.</summary>
    public double HeardAtSeconds { get; init; }

    /// <summary>When the request was first made, in the picture's time: another time is another asking.</summary>
    public double FirstAskedAtSeconds { get; init; }
}

/// <summary>What kind of aircraft and flight it is.</summary>
/// <param name="IsIfr">Filed under instrument flight rules.</param>
/// <param name="IsHelicopter">A helicopter.</param>
/// <param name="IsMilitaryTurbine">A military turboprop or turbojet other than a transport or cargo type (7110.65 §3-9-3.b.2).</param>
public sealed record AircraftKind(bool IsIfr, bool IsHelicopter, bool IsMilitaryTurbine)
{
    /// <summary>Its length, in feet.</summary>
    public double LengthFt { get; init; }

    /// <summary>Its wingspan, in feet; a helicopter's rotor counts as one.</summary>
    public double WingspanFt { get; init; }

    /// <summary>The speed it taxis at on a straight, in knots.</summary>
    public double TaxiSpeedKts { get; init; }
}

/// <summary>An airborne departure and where it goes next.</summary>
/// <param name="FieldId">The field it left, as normalised by the host.</param>
/// <param name="RunwayEnd">The runway end it left from.</param>
/// <param name="ClearOfRunwayNm">Its distance from the runway's threshold-to-end segment.</param>
/// <param name="AtTransferPoint">It has reached the point where the tower transfers it.</param>
/// <param name="HeightAboveRunwayFt">Its height above the runway.</param>
/// <param name="NextPosition">The position that works it next, by the name the pilot is told; null when none is known.</param>
/// <param name="NextPositionWhy">Which source named that position, for the developer.</param>
/// <param name="AlreadyWithNext">The pilot already talks to a radar position.</param>
public sealed record DepartureOut(
    string FieldId,
    string RunwayEnd,
    double ClearOfRunwayNm,
    bool AtTransferPoint,
    double HeightAboveRunwayFt,
    string? NextPosition,
    string? NextPositionWhy,
    bool AlreadyWithNext
);
