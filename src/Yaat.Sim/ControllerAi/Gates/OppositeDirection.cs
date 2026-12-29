using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>
/// Who uses the runway in use, or a parallel under <see cref="DepartureWake.CloseParallelFt"/> away, from the other end. What a departure
/// waits for behind them is the controller core's to say (<see cref="Yaat.ControllerAi.Runways.OppositeDirection"/>).
/// </summary>
internal static class OppositeDirection
{
    /// <summary>How far out on final an arrival to the other end counts, cleared to land or not.</summary>
    private const double FinalNm = 10;

    /// <summary>Height above the runway under which an aircraft with no assigned runway, on the other end's final, is taken for an arrival.</summary>
    private const double UnassignedFinalMaxAglFt = 4000;

    /// <summary>The runway in use and its close parallels, each oriented to the end the runway in use is used from.</summary>
    public static IReadOnlyList<RunwayInfo> PavementsOf(GateInputs inputs)
    {
        List<RunwayInfo> pavements = [inputs.Runway];
        foreach (RunwayInfo candidate in inputs.AirportRunways)
        {
            RunwayInfo oriented = RunwayOccupancy.AlignedEnd(inputs.Runway.TrueHeading.Degrees, candidate);
            bool close =
                RunwayGeometry.AreParallelRunways(oriented, inputs.Runway) && (SeparationFt(inputs.Runway, oriented) < DepartureWake.CloseParallelFt);
            if (close && !pavements.Exists(listed => GateTraffic.IsSamePavement(listed, oriented)))
            {
                pavements.Add(oriented);
            }
        }

        return pavements;
    }

    /// <summary>Which of <paramref name="pavements"/> <paramref name="other"/> uses from the other end, the runway in use first.</summary>
    /// <param name="other">The other aircraft.</param>
    /// <param name="pavements">The runway in use and its close parallels (<see cref="PavementsOf"/>).</param>
    /// <param name="inputs">The gate's inputs.</param>
    public static OtherEndUse UseBy(AircraftState other, IReadOnlyList<RunwayInfo> pavements, GateInputs inputs)
    {
        if (pavements.FirstOrDefault(pavement => IsUsing(other, pavement, inputs)) is not { } used)
        {
            return OtherEndUse.None;
        }

        return GateTraffic.IsSamePavement(used, inputs.Runway) ? OtherEndUse.SameRunway : OtherEndUse.CloseParallel;
    }

    /// <summary>
    /// The runway among <paramref name="pavements"/>, oriented to its other end, that <paramref name="other"/> is cleared to take off from
    /// there and has not begun to; null when there is none.
    /// </summary>
    public static RunwayInfo? AwaitedBy(AircraftState other, IReadOnlyList<RunwayInfo> pavements) =>
        pavements.Select(RunwayClearance.OtherEndOf).FirstOrDefault(otherEnd => RunwayClearance.IsClearedForTakeoff(other, otherEnd));

    /// <summary>Whether <paramref name="own"/> is the other end of the runway in use or of a parallel at any spacing.</summary>
    public static bool IsOtherEnd(RunwayInfo own, GateInputs inputs)
    {
        RunwayInfo oriented = RunwayOccupancy.AlignedEnd(inputs.Runway.TrueHeading.Degrees, own);
        bool parallel = GateTraffic.IsSamePavement(own, inputs.Runway) || RunwayGeometry.AreParallelRunways(oriented, inputs.Runway);
        return parallel && !own.IsActiveEnd(oriented.Designator);
    }

    /// <summary>Feet from the centreline of <paramref name="a"/> to the threshold of <paramref name="b"/>.</summary>
    public static double SeparationFt(RunwayInfo a, RunwayInfo b) => RunwayGeometry.CenterlineSeparationNm(a, b) * GeoMath.FeetPerNm;

    private static bool IsUsing(AircraftState other, RunwayInfo pavement, GateInputs inputs)
    {
        if (IsClearedToLandFromTheOtherEnd(other, pavement) || IsComingFromTheOtherEnd(other, pavement, inputs))
        {
            return true;
        }

        if ((GateTraffic.EndInUse(other, pavement, inputs) is not { } end) || end.IsActiveEnd(pavement.Designator))
        {
            return false;
        }

        return IsUsingSurface(other, end, inputs)
            || RunwayClearance.IsLiningUpOrGoingOn(other, end)
            || GateTraffic.IsDepartingOver(other, end, inputs)
            || IsArriving(other, end, inputs);
    }

    /// <summary>
    /// An airborne aircraft cleared to land on <paramref name="pavement"/>'s other end counts from the clearance on, also while a low
    /// approach or go-around keeps it over another runway.
    /// </summary>
    private static bool IsClearedToLandFromTheOtherEnd(AircraftState other, RunwayInfo pavement) =>
        !other.IsOnGround
        && (other.Phases is { LandingClearance: not null, CurrentPhaseRunway: { } cleared })
        && GateTraffic.IsSamePavement(cleared, pavement)
        && !cleared.IsActiveEnd(pavement.Designator);

    /// <summary>
    /// An airborne aircraft still on its way to the landing threshold of <paramref name="pavement"/>'s other end
    /// (<see cref="ComingTo"/>) that has not left it (<see cref="HasLeft"/>): a head-on conflict (7110.65 3-9-6.a, 3-10-3.a.2). From the
    /// threshold on, its recorded use says (<see cref="GateTraffic.IsDepartingOver"/>).
    /// </summary>
    private static bool IsComingFromTheOtherEnd(AircraftState other, RunwayInfo pavement, GateInputs inputs) =>
        !other.IsOnGround
        && (ComingTo(other, inputs) is { } end)
        && GateTraffic.IsSamePavement(end, pavement)
        && !end.IsActiveEnd(pavement.Designator)
        && (GeoMath.AlongTrackDistanceNm(other.Position, LandingThreshold.Resolve(end, inputs.Layout), end.TrueHeading) <= 0)
        && !HasLeft(other, end, inputs.Runway);

    /// <summary>
    /// The runway a go-around or low approach flies to, else the one of a recorded use still to come
    /// (<see cref="LastRunwayUse.IsToCome"/>): that of a go-around or low approach that ended short of the threshold. Null for neither.
    /// </summary>
    private static RunwayInfo? ComingTo(AircraftState other, GateInputs inputs)
    {
        if (other.Phases?.CurrentPhase is GoAroundPhase or LowApproachPhase)
        {
            return GateTraffic.NamedRunway(other, inputs);
        }

        return (other.LastRunwayUse is { IsToCome: true } use) ? GateTraffic.RecordedRunway(use, inputs) : null;
    }

    /// <summary>
    /// Whether the aircraft has turned away from <paramref name="end"/> (<see cref="GateTraffic.HasTurnedAway"/>). Off a close parallel
    /// of <paramref name="inUse"/>, a turn toward that runway's centreline is none until the aircraft has crossed it.
    /// One that holds its place (<see cref="GroundFrame.IsHoldingItsPlace"/>) has no track to judge and has not left.
    /// </summary>
    private static bool HasLeft(AircraftState other, RunwayInfo end, RunwayInfo inUse)
    {
        if (GroundFrame.IsHoldingItsPlace(other) || !GateTraffic.HasTurnedAway(other, end))
        {
            return false;
        }

        return GateTraffic.IsSamePavement(end, inUse) || !GroundFrame.IsTrackingToward(other, inUse);
    }

    private static bool IsUsingSurface(AircraftState other, RunwayInfo end, GateInputs inputs)
    {
        RunwayUseKind? kind = RunwayOccupancy.Classify(other, end, inputs.Layout)?.Kind;
        return RunwayOccupancy.OccupiesSurface(kind) || (kind == RunwayUseKind.ShortFinal);
    }

    private static bool IsArriving(AircraftState other, RunwayInfo end, GateInputs inputs)
    {
        if (other.IsOnGround)
        {
            return false;
        }

        if (GateTraffic.NamedRunway(other, inputs) is not null)
        {
            return (other.Phases?.LandingClearance is not null) || RunwayOccupancy.IsOnFinal(other, end, inputs.Layout, FinalNm);
        }

        return (other.Altitude - end.ElevationFt <= UnassignedFinalMaxAglFt)
            && (RunwayOccupancy.ClosestFinal(other, inputs.AirportRunways, inputs.Layout, FinalNm) is { } final)
            && GateTraffic.IsSameEnd(final, end);
    }
}
