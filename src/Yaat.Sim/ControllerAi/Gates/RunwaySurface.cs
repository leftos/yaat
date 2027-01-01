using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>What the takeoff gate reads of a runway's surface beside <see cref="RunwayOccupancy.Classify"/>, and of crossings left to make.</summary>
internal static class RunwaySurface
{
    /// <summary>
    /// How <paramref name="other"/> uses the runway in use: <see cref="RunwayOccupancy.Classify"/>, but crossing for as long as its
    /// crossing lasts (until its tail is past the far holding position marking), and on the surface with any part over the
    /// pavement, moving or not. One whose phase keeps another runway (<see cref="GateTraffic.KeptRunway"/>) does not use the one it has
    /// since been cleared to.
    /// </summary>
    public static RunwayUseKind? KindOf(AircraftState other, GateInputs inputs)
    {
        if (IsCrossing(other, inputs))
        {
            return RunwayUseKind.Crossing;
        }

        RunwayUseKind? kind = WasRetargetedOnto(other, inputs) ? null : RunwayOccupancy.Classify(other, inputs.Runway, inputs.Layout)?.Kind;
        return (kind is null) && IsPartlyOver(other, inputs.Runway) ? RunwayUseKind.OnSurface : kind;
    }

    /// <summary>Whether the aircraft has been cleared to the runway in use while its phase keeps it on another pavement.</summary>
    private static bool WasRetargetedOnto(AircraftState other, GateInputs inputs) =>
        (GateTraffic.KeptRunway(other, inputs) is { } kept)
        && !GateTraffic.IsSamePavement(kept, inputs.Runway)
        && (other.Phases?.RunsOn(inputs.Runway) == true);

    /// <summary>
    /// Whether <paramref name="departure"/> has a runway crossing left to make before it can depart the runway in use (7110.65
    /// 3-9-10.d): a crossing it is still in, or a bar to cross at, the one it holds short at or one ahead on its route, cleared or not
    /// and whatever hold comes first. One lining up or lined up on the runway in use has none, nor has one held at that runway's own bar, unless
    /// its route goes on to a later bar for it on the far side.
    /// </summary>
    public static bool HasCrossingLeft(AircraftState departure, GateInputs inputs)
    {
        Phase? phase = departure.Phases?.CurrentPhase;
        if (phase is CrossingRunwayPhase)
        {
            return true;
        }

        if (IsLiningUpOn(departure, inputs.Runway))
        {
            return false;
        }

        HoldShortPoint? held = (phase as HoldingShortPhase)?.HoldShort;
        List<HoldShortPoint> ahead = BarsAhead(departure, held, inputs);
        if ((held is null) || !IsCrossingBar(held))
        {
            return ahead.Exists(IsCrossingBar);
        }

        return !IsOwnBar(held, inputs) || ahead.Exists(bar => IsOwnBar(bar, inputs));
    }

    private static bool IsLiningUpOn(AircraftState departure, RunwayInfo runway) =>
        ((departure.Phases?.CurrentPhase is LineUpPhase or LinedUpAndWaitingPhase) || RejectedTakeoff.AwaitsAnotherClearance(departure))
        && (RunwaySpawnCall.RunwayOf(departure) is { } own)
        && GateTraffic.IsSamePavement(own, runway);

    /// <summary>
    /// The hold short points still ahead on the taxi route, without <paramref name="held"/>. A bar of the runway in use the route was
    /// only told to hold short of, and ends at, is the departure's own and is left out.
    /// </summary>
    private static List<HoldShortPoint> BarsAhead(AircraftState departure, HoldShortPoint? held, GateInputs inputs)
    {
        if (departure.Ground.AssignedTaxiRoute is not { Segments.Count: > 0 } route)
        {
            return [];
        }

        int endNodeId = route.Segments[^1].ToNodeId;
        return
        [
            .. Enumerable
                .Range(0, route.Segments.Count)
                .Skip(route.CurrentSegmentIndex)
                .Select(route.HoldAtSegmentEnd)
                .OfType<HoldShortPoint>()
                .Where(bar => bar.NodeId != held?.NodeId)
                .Where(bar => (bar.Reason != HoldShortReason.ExplicitHoldShort) || (bar.NodeId != endNodeId) || !IsOwnBar(bar, inputs)),
        ];
    }

    /// <summary>Whether the route crosses a runway at <paramref name="bar"/>: a crossing, or a runway the controller said to hold short of.</summary>
    private static bool IsCrossingBar(HoldShortPoint bar) =>
        (bar.Reason == HoldShortReason.RunwayCrossing)
        || ((bar.Reason == HoldShortReason.ExplicitHoldShort) && HoldingShortPhase.ProtectsRunway(bar));

    private static bool IsOwnBar(HoldShortPoint bar, GateInputs inputs) =>
        (inputs.Layout is { } layout) && RunwayOccupancy.IsBarOf(layout, bar.NodeId, inputs.Runway);

    private static bool IsCrossing(AircraftState other, GateInputs inputs)
    {
        // Runway designators and node ids repeat across airports.
        if (
            (other.Phases?.CurrentPhase is not CrossingRunwayPhase crossing)
            || !NavigationDatabase.AirportIdsMatch(other.Ground.LayoutAirportId ?? other.AirportId, inputs.Runway.AirportId)
        )
        {
            return false;
        }

        return (crossing.RunwayId is { Length: > 0 } crossed)
            ? RunwayIdentifier.Parse(crossed).Overlaps(inputs.Runway.Id)
            : (inputs.Layout is { } layout) && RunwayOccupancy.IsBarOf(layout, crossing.TargetNodeId, inputs.Runway);
    }

    private static bool IsPartlyOver(AircraftState other, RunwayInfo runway) =>
        other.IsOnGround
        && RunwayOccupancy.AnyPartOverStrictPavement(
            AircraftBody.Of(other.AircraftType),
            AircraftBody.AllParts,
            (other.Position, other.TrueHeading.Degrees),
            runway
        );
}
