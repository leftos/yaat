namespace Yaat.ControllerAi.Coordination;

/// <summary>What a departure in the way of a borrowed stretch is doing.</summary>
public enum StretchBlockCause
{
    /// <summary>It is cleared for takeoff and does not roll yet.</summary>
    ClearedForTakeoff,

    /// <summary>It is on its takeoff roll.</summary>
    Rolling,

    /// <summary>It is airborne and not yet past the stretch.</summary>
    AirborneShort,
}

/// <summary>The departure that makes a stretch unsafe.</summary>
/// <param name="Cause">What it is doing.</param>
/// <param name="AircraftId">The departure.</param>
internal sealed record StretchBlock(StretchBlockCause Cause, string AircraftId);

/// <summary>Whether an aircraft may be let into a stretch now, and what is in the way when it may not.</summary>
internal sealed record StretchCheck
{
    /// <summary>Nothing is in the way.</summary>
    public static readonly StretchCheck Safe = new();

    private StretchCheck() { }

    /// <summary>The departure in the way; null when the stretch is safe.</summary>
    public StretchBlock? Block { get; private init; }

    /// <summary>Nothing is in the way.</summary>
    public bool IsSafe => Block is null;

    /// <summary>The stretch is not safe.</summary>
    /// <param name="block">The departure in the way.</param>
    /// <returns>The check.</returns>
    public static StretchCheck BlockedBy(StretchBlock block) => new() { Block = block };
}

/// <summary>The host's traffic as the rules for borrowed stretches ask about it.</summary>
internal interface IStretchChecks
{
    /// <summary>Whether the aircraft is in the traffic.</summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <returns>True when it is.</returns>
    bool IsThere(string aircraftId);

    /// <summary>
    /// Whether a release would take the aircraft past its hold and do nothing else. It would not for one told to hold or to give way, nor for
    /// one stopped behind traffic short of the hold: the release would end that too.
    /// </summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <returns>True when it may be released; false also for one not in the traffic.</returns>
    bool IsFreeToGo(string aircraftId);

    /// <summary>Whether a departure from one of the stretch's runways is in the way of an aircraft on the stretch.</summary>
    /// <param name="fieldId">The field, as normalised by the host.</param>
    /// <param name="stretch">The stretch's name; the field has it.</param>
    /// <returns>Safe, or the departure in the way.</returns>
    StretchCheck CheckOf(string fieldId, string stretch);
}
