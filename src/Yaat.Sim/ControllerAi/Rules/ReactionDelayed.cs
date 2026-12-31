using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>What the pilot has been told and has not acted on yet, for the length of the reaction delay.</summary>
internal static class ReactionDelayed
{
    /// <summary>The commands of one kind the aircraft has accepted that still wait out the pilot's reaction delay.</summary>
    internal static IEnumerable<T> Commands<T>(AircraftState aircraft)
        where T : ParsedCommand => Issued(aircraft).OfType<T>();

    /// <summary>
    /// The runways the aircraft has been cleared to cross and has not acted on yet: those a <c>CROSS</c>, a <c>TAXI</c>, an
    /// <c>RTAXI</c> or a <c>RES</c> names; for a bare <c>CROSS</c>, the runway of the crossing bar it holds at.
    /// </summary>
    internal static IEnumerable<string> RunwaysToCross(AircraftState aircraft) =>
        Issued(aircraft)
            .SelectMany(command =>
                command switch
                {
                    CrossRunwayCommand { RunwayIds.Count: > 0 } cross => cross.RunwayIds,
                    CrossRunwayCommand => HeldRunway(aircraft),
                    TaxiCommand taxi => taxi.CrossRunways ?? [],
                    ReRouteTaxiCommand reRoute => reRoute.Route.CrossRunways ?? [],
                    ResumeCommand resume => resume.CrossRunways,
                    _ => [],
                }
            );

    private static IReadOnlyList<string> HeldRunway(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { TargetName: { } runway } bar }) && CrossingRows.IsCrossingBar(bar)
            ? [runway]
            : [];

    /// <summary>What takes effect as the delay ends: nothing from the first block on that waits for a condition, a time or a distance.</summary>
    private static IEnumerable<ParsedCommand> Issued(AircraftState aircraft) =>
        aircraft
            .DeferredDispatches.Where(deferral => deferral.IsReactionDelay)
            .SelectMany(deferral => deferral.Payload.Blocks.TakeWhile(IsImmediate))
            .SelectMany(block => block.Commands);

    internal static bool IsImmediate(ParsedBlock block) =>
        (block.Condition is null) && !block.Commands.Exists(command => command is WaitCommand or WaitDistanceCommand);
}
