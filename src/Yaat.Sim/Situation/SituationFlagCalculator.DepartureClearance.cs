using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Situation;

/// <summary>Which departure clearances the aircraft would take, as <see cref="DepartureClearanceHandler.JudgeBareClearance"/> answers them.</summary>
public static partial class SituationFlagCalculator
{
    /// <summary>
    /// The runway a bare <c>CTO</c> or <c>LUAW</c> would clear the aircraft for, by the display designator of the end departed; null
    /// when <paramref name="flags"/>, this second's, say neither is offered.
    /// </summary>
    public static string? DepartureClearanceRunway(AircraftState ac, SituationFlags flags)
    {
        ClearanceType type = Had(flags, SituationFlags.TakesTakeoffClearance) ? ClearanceType.ClearedForTakeoff : ClearanceType.LineUpAndWait;
        bool offered = (flags & (SituationFlags.TakesTakeoffClearance | SituationFlags.TakesLineUp)) != SituationFlags.None;
        return (offered && (DepartureClearanceHandler.JudgeBareClearance(ac, type).Runway is { } runway))
            ? RunwayIdentifier.ToDisplayDesignator(runway.Designator)
            : null;
    }

    /// <summary>The clearances offered: taken if given bare now and not already held.</summary>
    private static SituationFlags OfferedDepartureClearances(AircraftState ac) =>
        When(SituationFlags.TakesTakeoffClearance, IsOffered(ac, ClearanceType.ClearedForTakeoff))
        | When(SituationFlags.TakesLineUp, IsOffered(ac, ClearanceType.LineUpAndWait));

    private static bool IsOffered(AircraftState ac, ClearanceType type) =>
        ac.IsOnGround
        && (NavigationDatabase.InstanceOrNull is not null)
        && (ac.Phases is { } phases)
        && (!DepartureClearanceHandler.HoldsDepartureClearance(phases, type))
        && DepartureClearanceHandler.JudgeBareClearance(ac, type).IsTaken;
}
