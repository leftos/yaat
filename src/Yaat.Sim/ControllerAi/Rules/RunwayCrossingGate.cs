using Yaat.ControllerAi.Runways;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Where a crossing is: the airport's ground layout and the crossing route's near and far bars on the runway, when known.
/// The release measures past whichever of the two projects further downrange along the aircraft's operating heading.
/// </summary>
/// <param name="Layout">The airport's ground layout, or null when not known.</param>
/// <param name="Near">The crossing route's near bar, or null when not known.</param>
/// <param name="Far">The crossing route's far bar, or null when the route gives none.</param>
public readonly record struct CrossingSite(AirportGroundLayout? Layout, LatLon? Near, LatLon? Far);

/// <summary>
/// Whether a combined tower may let an aircraft cross a runway right now (7110.65 §3-1-3, §3-7-2.a.7). It reads the traffic into
/// the picture's runway users (<see cref="RunwayUserRows"/>), asks the controller core (<see cref="CrossingGate"/>), which holds the
/// rules, and words the answer. A crosser under its own hold directive is never sent across. Only a §3-10-10 altitude-restricted low
/// approach authorizes a crossing under an aircraft, and the AI never asks for one.
/// </summary>
public static class RunwayCrossingGate
{
    /// <inheritdoc cref="CrossingGate.FinalGateNm"/>
    public const double FinalGateNm = CrossingGate.FinalGateNm;

    /// <inheritdoc cref="CrossingGate.FinalGateSeconds"/>
    public const double FinalGateSeconds = CrossingGate.FinalGateSeconds;

    /// <summary>How far out the time gate looks for a fast arrival (a jet at 180 kt covers three miles in a minute).</summary>
    public const double TimeGateMaxNm = 10;

    /// <summary>Above this height over the field an aircraft over the final approach course is an overflight, not an arrival.</summary>
    public const double FinalGateMaxAglFt = 2500;

    /// <summary>
    /// An aircraft over the pavement below this height is using the runway (a missed approach, a low approach), whatever its
    /// vertical speed.
    /// </summary>
    public const double OverRunwayMaxAglFt = 1500;

    /// <summary>
    /// Whether <paramref name="crosser"/> may cross <paramref name="pavement"/> now, by the gate alone and with the reason in words. The AI's
    /// crossing rules ask the gate over the same rows (<see cref="CrossingRows.GateOf"/>), as a part of
    /// <see cref="Yaat.ControllerAi.Coordination.CrossingSafety"/>.
    /// </summary>
    /// <param name="crosser">The aircraft that wants to cross.</param>
    /// <param name="pavement">The runway.</param>
    /// <param name="traffic">All traffic, the crosser included or not.</param>
    /// <param name="site">Where the crossing is.</param>
    /// <param name="reason">Why not, naming the first aircraft by callsign that closes the crossing; empty when it is clear.</param>
    /// <returns>True when the crossing is clear.</returns>
    public static bool IsClear(AircraftState crosser, RunwayInfo pavement, IReadOnlyList<AircraftState> traffic, CrossingSite site, out string reason)
    {
        CrossingGateRows rows = CrossingRows.GateOf(crosser, pavement, traffic, site);
        if (rows.CrosserHeld)
        {
            reason = $"{crosser.Callsign} is under a hold";
            return false;
        }

        CrossingAnswer answer = CrossingGate.Judge(rows.Question, rows.Runway);
        if ((answer.BlockedBy is not { } blocker) || (answer.Cause is not { } cause))
        {
            reason = "";
            return true;
        }

        AircraftState blocking = traffic.First(other => string.Equals(other.Callsign, blocker, StringComparison.Ordinal));
        reason = $"{blocker} {WhatItDoes(blocking, pavement, site.Layout, cause)}";
        return false;
    }

    /// <summary>
    /// What the blocking aircraft does, in the decision log's words: a lander in its exit by the runway it landed on, any other aircraft
    /// by the end its track points to, with the runway use the sim itself names (<see cref="RunwayOccupancy.Classify"/>) when it names one.
    /// </summary>
    private static string WhatItDoes(AircraftState blocking, RunwayInfo pavement, AirportGroundLayout? layout, CrossingBlock cause)
    {
        if (RunwayUserRows.ExitingLander(blocking, pavement) is not null)
        {
            string doing = (cause == CrossingBlock.TurningOff) ? "turning off" : "rolling out on";
            return $"{doing} runway {blocking.Phases?.AssignedRunway?.Designator}";
        }

        RunwayInfo end = RunwayOccupancy.AlignedEnd(blocking.TrueTrack.Degrees, pavement);
        return RunwayOccupancy.Classify(blocking, end, layout)?.Kind switch
        {
            RunwayUseKind.Crossing => $"taxiing along runway {end.Designator}",
            { } use => $"{use} runway {end.Designator}",
            null when cause == CrossingBlock.InsideTheFinalGate => $"inside the final gate for runway {end.Designator}",
            null => $"over runway {end.Designator}",
        };
    }

    /// <summary>
    /// Airborne over the runway: a go-around or low approach flown on it (the phase says so, whatever the geometry), or any
    /// aircraft inside the pavement footprint below <see cref="OverRunwayMaxAglFt"/> — climbing traffic that the on-final test
    /// deliberately ignores.
    /// </summary>
    public static bool IsOverTheRunway(AircraftState other, RunwayInfo pavement)
    {
        bool flyingItsMissedApproach =
            (other.Phases?.CurrentPhase is GoAroundPhase or LowApproachPhase) && (other.Phases.AssignedRunway?.Id.Overlaps(pavement.Id) ?? false);
        return flyingItsMissedApproach
            || (RunwayOccupancy.IsWithinPavement(other.Position, pavement) && (other.Altitude - pavement.AirportElevationFt <= OverRunwayMaxAglFt));
    }

    /// <summary>The pavement a crossing bar's combined target ("28R/10L") names, among an airport's runways.</summary>
    public static RunwayInfo? PavementFor(string combinedTarget, IReadOnlyList<RunwayInfo> runways)
    {
        var wanted = RunwayIdentifier.Parse(combinedTarget);
        return runways.FirstOrDefault(r => r.Id.Overlaps(wanted));
    }
}
