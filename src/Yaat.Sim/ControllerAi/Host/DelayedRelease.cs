using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// A bare RES of an AI position that waits out the pilot's reaction. It is given to an aircraft held short of a borrowed stretch
/// (<see cref="StretchRows"/>), or to one that gives way to traffic it has reported stopped, and may do nothing but clear that hold, also
/// when it takes effect some seconds later.
/// </summary>
internal static class DelayedRelease
{
    /// <summary>
    /// What is left of a deferral's payload when it comes due: nothing of such a release when something has begun meanwhile that it would
    /// end (<see cref="StretchRows.IsFreeToGo"/>), or when the hold is not the next stop any more. To a pilot still holding under the GIVEWAY
    /// whose traffic he reported stopped it is the answer, and a HOLD or another GIVEWAY given meanwhile is not that one. A person's RES,
    /// and any other payload, is left as it is.
    /// </summary>
    /// <param name="due">The deferral.</param>
    /// <param name="payload">What it has still to dispatch.</param>
    /// <param name="aircraft">The aircraft, as it stands now.</param>
    /// <param name="layout">The ground it is on.</param>
    /// <returns>The payload, or an empty one.</returns>
    public static CompoundCommand WhatTakesEffect(
        DeferredDispatch due,
        CompoundCommand payload,
        AircraftState aircraft,
        AirportGroundLayout? layout
    ) => (due is { IsReactionDelay: true, IsControllerAi: true }) && IsBareResume(payload) && !MayGo(aircraft, layout) ? new([]) : payload;

    /// <summary>
    /// The answer to a command that now waits for the pilot, with the readback of such a release: the route beyond the hold up to the next
    /// stop, as the release read back when it is given without a delay. None for an aircraft under a hold: the RES clears that hold alone.
    /// </summary>
    /// <param name="accepted">The answer without it.</param>
    /// <param name="compound">The command.</param>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="ctx">The context the command was judged under.</param>
    /// <returns>The answer; the same one for any other command.</returns>
    public static CommandResult WithReadback(CommandResult accepted, CompoundCommand compound, AircraftState aircraft, DispatchContext ctx) =>
        (ctx.IsControllerAi && IsBareResume(compound) && (aircraft.Ground.Hold is null))
            ? accepted with
            {
                PilotReadback = GroundCommandHandler.BareResumeReadback(aircraft, ctx.GroundLayout, ctx.ActiveRunways),
            }
            : accepted;

    private static bool MayGo(AircraftState aircraft, AirportGroundLayout? layout) =>
        aircraft.Ground.GiveWayStoppedTrafficReported
        || ((layout is not null) && StretchRows.IsFreeToGo(aircraft) && (StretchRows.NextHold(aircraft, layout) is not null));

    private static bool IsBareResume(CompoundCommand compound) =>
        compound.Blocks is [{ Condition: null, Commands: [ResumeCommand { CrossRunways.Count: 0, HoldShorts.Count: 0 }] }];
}
