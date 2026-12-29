namespace Yaat.Phraseology;

/// <summary>What an aircraft reports of its altitude on an airborne check-in. The kinds are closed, so a test can walk them.</summary>
public abstract record VerticalState
{
    private VerticalState() { }

    /// <summary>Level at an altitude. A flight level is said alone, with no "level" before it.</summary>
    /// <param name="AltitudeFt">The altitude in feet MSL, above 0.</param>
    public sealed record Level(int AltitudeFt) : VerticalState;

    /// <summary>Leaving an altitude in a plain climb or descent.</summary>
    /// <param name="FromFt">The present altitude in feet MSL, above 0.</param>
    /// <param name="Climbing">True for a climb, false for a descent.</param>
    /// <param name="TowardFt">The cleared altitude in feet MSL, above 0; null when none is named.</param>
    public sealed record Leaving(int FromFt, bool Climbing, int? TowardFt) : VerticalState;

    /// <summary>Leaving an altitude on a procedure's own altitudes.</summary>
    /// <param name="FromFt">The present altitude in feet MSL, above 0.</param>
    /// <param name="ForFt">The altitude named after "for", in feet MSL, above 0; null when none is named.</param>
    /// <param name="Climbing">True for climbing via a departure, false for descending via an arrival.</param>
    /// <param name="Procedure">The procedure's name.</param>
    public sealed record Via(int FromFt, int? ForFt, bool Climbing, Name Procedure) : VerticalState;
}

/// <summary>Whether an assigned speed is exact, a floor or a ceiling.</summary>
public enum SpeedBound
{
    None,
    OrGreater,
    OrLess,
}

/// <summary>A speed the controller assigned. The kinds are closed, so a test can walk them.</summary>
public abstract record AssignedSpeed
{
    private AssignedSpeed() { }

    /// <summary>Maximum forward speed.</summary>
    public sealed record MaximumForward : AssignedSpeed;

    /// <summary>An indicated airspeed.</summary>
    /// <param name="Speed">The speed in whole knots.</param>
    /// <param name="Bound">Whether it is exact, a floor or a ceiling.</param>
    public sealed record Knots(int Speed, SpeedBound Bound) : AssignedSpeed;

    /// <summary>A Mach number, said to two decimals.</summary>
    /// <param name="Number">The Mach number, 0.78.</param>
    public sealed record Mach(double Number) : AssignedSpeed;
}

/// <summary>The heading and speed an aircraft reports as assigned; either or both may be null, and is then not said.</summary>
/// <param name="Heading">The assigned magnetic heading in whole degrees.</param>
/// <param name="Speed">The assigned speed.</param>
public sealed record AssignedVector(int? Heading, AssignedSpeed? Speed);

/// <summary>What a VFR aircraft asks for on an airborne check-in. The kinds are closed, so a test can walk them.</summary>
public abstract record VfrIntent
{
    private VfrIntent() { }

    /// <summary>Told to a tower: inbound for landing.</summary>
    public sealed record InboundForLanding : VfrIntent;

    /// <summary>Asked of approach: a landing.</summary>
    public sealed record RequestLanding : VfrIntent;

    /// <summary>A transition of the tower's airspace.</summary>
    /// <param name="Bound">The direction of flight.</param>
    /// <param name="To">The destination airport's name; null when there is none.</param>
    public sealed record Transition(CompassPoint Bound, Name? To) : VfrIntent;

    /// <summary>A transition of the Class B ahead.</summary>
    /// <param name="Bound">The direction of flight.</param>
    /// <param name="To">The destination airport's name; null when there is none.</param>
    public sealed record BravoTransition(CompassPoint Bound, Name? To) : VfrIntent;

    /// <summary>Flight following to a destination.</summary>
    /// <param name="Airport">The destination airport's name.</param>
    public sealed record FollowingTo(Name Airport) : VfrIntent;

    /// <summary>Flight following with no destination, naming the direction of flight.</summary>
    /// <param name="Bound">The direction of flight.</param>
    public sealed record FollowingVfr(CompassPoint Bound) : VfrIntent;
}
