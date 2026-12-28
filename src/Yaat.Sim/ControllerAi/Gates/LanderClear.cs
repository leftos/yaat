using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>
/// A lander still on the departure's runway, and when it will be clear of it (7110.65 3-9-6.b, 3-9-5): its tail past the holding
/// position marking (AIM 4-3-21.b).
/// </summary>
internal static class LanderClear
{
    private const string Rule = "3-9-6.b";

    /// <summary>Whether the aircraft has landed on the runway in use and has not vacated it: rolling out, or in its runway exit.</summary>
    public static bool IsLander(AircraftState aircraft, GateInputs inputs) =>
        aircraft.IsOnGround
        && (aircraft.Phases is { CurrentPhase: LandingPhase or RunwayExitPhase { Vacated: false } } phases)
        && phases.RunsOn(inputs.Runway);

    /// <summary>
    /// The block <paramref name="lander"/> makes, or null when a departure at the hold short can be cleared behind it: turning off, with
    /// nothing in its way, and clear <see cref="GateTiming.PrecedingTrafficSpareSeconds"/> before the earliest roll start. A departure in
    /// position waits until it is clear. The opening time is null when no clear time can be predicted or something stops the lander.
    /// </summary>
    /// <param name="lander">An aircraft <see cref="IsLander"/> holds for.</param>
    /// <param name="kind">Its use of the runway (<see cref="RunwaySurface.KindOf"/>).</param>
    /// <param name="start">The judged departure's roll start.</param>
    /// <param name="inputs">The gate's inputs.</param>
    public static GateBlock? BlockBehind(AircraftState lander, RunwayUseKind? kind, RollStart start, GateInputs inputs)
    {
        double? clearSeconds = SecondsToClear(lander, inputs);
        bool inPosition = start.EarliestSeconds <= GateTiming.EarliestRollInPositionSeconds;
        double? waitSeconds = inPosition ? clearSeconds : Later(0, clearSeconds + GateTiming.PrecedingTrafficSpareSeconds - start.EarliestSeconds);
        if (!inPosition && IsTurningOff(lander) && (waitSeconds <= 0))
        {
            return null;
        }

        GateBlockKind blocked = (kind is null or RunwayUseKind.Fouling) ? GateBlockKind.RunwayFouled : GateBlockKind.RunwayOccupied;
        return new GateBlock(blocked, lander.Callsign, Rule, inputs.NowSeconds + waitSeconds);
    }

    private static double? Later(double floor, double? seconds) => (seconds is { } value) ? Math.Max(floor, value) : null;

    /// <summary>Off the centreline and the leg along it: until then the lander may still roll on to a later exit.</summary>
    private static bool IsTurningOff(AircraftState lander) =>
        lander.Phases?.CurrentPhase is RunwayExitPhase { IsOnCenterline: false, IsOnApproachLeg: false, IsBacktracking: false };

    /// <summary>Seconds until the lander's tail is past the holding position marking; null when unknown, never, or when something stops it.</summary>
    private static double? SecondsToClear(AircraftState lander, GateInputs inputs)
    {
        // The rollout of an exit counts from its turn-off: the runway left on the leg down the centreline is not in it.
        bool onApproachLeg = lander.Phases?.CurrentPhase is RunwayExitPhase { IsOnApproachLeg: true };
        if (onApproachLeg || IsStopped(lander) || IsExitBlocked(lander, inputs))
        {
            return null;
        }

        if (SameRunwayArrivalProtection.TryBuildRollout(lander, 0) is not { } rollout)
        {
            return null;
        }

        double seconds = SameRunwayArrivalProtection.SecondsToRunwayClear(rollout);
        return double.IsFinite(seconds) ? seconds : null;
    }

    /// <summary>
    /// Whether a hold or give-way, in force or in the pilot's reaction delay, or other ground traffic keeps the lander from moving on.
    /// </summary>
    private static bool IsStopped(AircraftState lander) =>
        (lander.Ground.Hold is not null)
        || (lander.Ground.AutoYieldTarget is not null)
        || (lander.Ground.WaitBlockersLastPass is { Count: > 0 })
        || ReactionDelayed.Commands<HoldPositionCommand>(lander).Any()
        || ReactionDelayed.Commands<GiveWayCommand>(lander).Any();

    /// <summary>
    /// Whether a stationary aircraft stands on what is left of the lander's exit route, or within the lander's length of it: measured
    /// from the other's centre, so with half its own length added.
    /// </summary>
    private static bool IsExitBlocked(AircraftState lander, GateInputs inputs)
    {
        List<LatLon> route = RemainingExitRoute(lander);
        double lengthFt = AircraftLength.ResolveFt(lander.AircraftType);
        return inputs.Aircraft.Any(other =>
            (other.Callsign != lander.Callsign)
            && other.IsOnGround
            && (other.GroundSpeed <= RunwayOccupancy.StoppedGroundSpeedKts)
            && route
                .Zip(route.Skip(1))
                .Any(leg =>
                    GeoMath.DistanceToSegmentFt(other.Position, leg.First, leg.Second)
                    <= lengthFt + (AircraftLength.ResolveFt(other.AircraftType) / 2)
                )
        );
    }

    /// <summary>
    /// The exit path to its bar: whole while the lander is still rolling toward it, else from where the lander is on it. Empty when no
    /// exit is known.
    /// </summary>
    private static List<LatLon> RemainingExitRoute(AircraftState lander)
    {
        if (lander.Phases?.CurrentPhase is LandingPhase { CandidateExit: { } planned })
        {
            return [planned.BranchPointNode.Position, .. planned.Path.Select(node => node.Position), planned.HoldShortNode.Position];
        }

        if (lander.Phases?.CurrentPhase is not RunwayExitPhase { ExitPathForHoldShort: { } committed })
        {
            return [];
        }

        List<LatLon> path = [.. committed.Path.Select(node => node.Position)];
        int nearest = Enumerable.Range(0, path.Count - 1).MinBy(index => GeoMath.DistanceToSegmentFt(lander.Position, path[index], path[index + 1]));
        return [lander.Position, .. path.Skip(nearest + 1)];
    }
}
