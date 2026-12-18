namespace Yaat.Sim;

/// <summary>What ends a procedure leg's speed limit (<see cref="ProcedureSpeedLimit"/>).</summary>
public enum ProcedureSpeedLimitEnd
{
    /// <summary>In force until the leg sequences; the next leg says whether the limit goes on.</summary>
    LegEnd,

    /// <summary>Ends when the aircraft is established on the leg.</summary>
    Established,

    /// <summary>Ends at or above <see cref="ProcedureSpeedLimit.AltitudeFt"/>, on whichever leg.</summary>
    Altitude,

    /// <summary>On a climb-in-hold leg only, while below its exit altitude.</summary>
    InHold,
}

/// <summary>
/// An obstacle departure leg's speed limit: the highest indicated airspeed in knots the leg is flown at, and what ends it. The
/// limit is part of the procedure, which ATC cannot cancel (AIM 5-2-9.h.11).
/// </summary>
/// <param name="MaxKias">The highest indicated airspeed, knots.</param>
/// <param name="End">What ends the limit.</param>
/// <param name="AltitudeFt">The altitude in feet MSL an <see cref="ProcedureSpeedLimitEnd.Altitude"/> end reads; null otherwise.</param>
public sealed record ProcedureSpeedLimit(int MaxKias, ProcedureSpeedLimitEnd End, int? AltitudeFt);
