using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>A line-up or takeoff clearance an aircraft holds and has not begun to use.</summary>
/// <param name="Type">Which of the two it is.</param>
/// <param name="Bar">The bar it enters the runway by; null when the route shows none.</param>
/// <param name="Runway">The runway it is for.</param>
/// <param name="IsStored">Whether it is stored for the taxi, rather than turned into the departure phases already.</param>
/// <param name="StandsAtBar">Whether the aircraft holds short at that bar.</param>
internal sealed record ClearanceInHand(ClearanceType Type, HoldShortPoint? Bar, RunwayInfo? Runway, bool IsStored, bool StandsAtBar)
{
    /// <summary>The bars of the route the clearance opened, closed again once it is taken back.</summary>
    public IReadOnlyList<int> OpenedBars { get; init; } = [];
}

/// <summary>Cancelling a line-up or takeoff clearance the aircraft holds, from the taxi to the takeoff roll.</summary>
internal static partial class DepartureClearanceHandler
{
    private const string NoClearanceToCancel = "No takeoff clearance to cancel";

    /// <summary>
    /// <c>CTOC</c> for the clearance the aircraft holds. One that still waits for a condition is the dispatcher's
    /// (<see cref="CommandDispatcher.TakeBackForCancel"/>).
    /// </summary>
    internal static CommandResult TryCancelTakeoff(AircraftState aircraft, Phase currentPhase, DispatchContext ctx) =>
        currentPhase switch
        {
            LinedUpAndWaitingPhase waiting => CancelLinedUp(aircraft, waiting),
            LineUpPhase lineup => CancelTakeoffDuringLineUp(aircraft, lineup),
            TakeoffPhase rolling when aircraft.IsOnGround => CancelDuringTheRoll(aircraft, rolling, ctx),
            TakeoffPhase => new CommandResult(false, "Aircraft is airborne — the takeoff clearance is complete"),
            HelicopterTakeoffPhase lifting => CancelHelicopterTakeoff(aircraft, lifting),
            _ => CancelNotBegun(aircraft, ctx),
        };

    private static CommandResult CancelLinedUp(AircraftState aircraft, LinedUpAndWaitingPhase waiting)
    {
        waiting.WithdrawTakeoffClearance();
        aircraft.Targets.AssignedAltitude = null;
        return CommandDispatcher.Ok($"Cancel takeoff clearance (hold in position{CommandDispatcher.RunwayLabel(aircraft)})");
    }

    /// <summary>
    /// CTOC before the line-up has begun: the aircraft taxies on to its bar, or stands there, and holds short until a fresh clearance.
    /// </summary>
    private static CommandResult CancelNotBegun(AircraftState aircraft, DispatchContext ctx)
    {
        if (TakeBackInHand(aircraft, static _ => true, ctx) is not { } cancelled)
        {
            return new CommandResult(false, NoClearanceToCancel);
        }

        return CannotStopForItsBar(aircraft, cancelled, ctx.GroundLayout)
            ? UnableToHoldShort(aircraft, cancelled)
            : CommandDispatcher.Ok($"Cancel {NameOf(cancelled.Type)} (hold short{CommandDispatcher.RunwayLabel(cancelled.Runway)})");
    }

    /// <summary>What a controller calls the clearance when it is cancelled.</summary>
    internal static string NameOf(ClearanceType type) => type == ClearanceType.LineUpAndWait ? "line up and wait" : "takeoff clearance";

    /// <summary>
    /// Takes back the clearance the aircraft holds and has not begun to use, when <paramref name="takes"/> picks it, and returns it; null when there
    /// is none to take. The aircraft then stands or taxies as it did before the clearance, with its departure bar armed.
    /// </summary>
    internal static ClearanceInHand? TakeBackInHand(AircraftState aircraft, Predicate<ClearanceInHand> takes, DispatchContext ctx)
    {
        if ((InHand(aircraft) is not { } clearance) || !takes(clearance))
        {
            return null;
        }

        if ((aircraft.Ground.TakeoffClearedInTransmission ?? aircraft.Ground.LineUpClearedInTransmission) is { } givenIn)
        {
            aircraft.WithdrawnTakeoffReadbacks.Add(givenIn);
        }

        List<ClearanceRequirement> released = ReleasedOnItsOwn(aircraft, clearance);
        if (clearance.IsStored)
        {
            RevertDepartureClearance(aircraft);
        }
        else
        {
            TakeDownDeparturePhases(aircraft, clearance, ctx);
        }

        released.ForEach(static requirement => requirement.IsSatisfied = true);
        return clearance;
    }

    /// <summary>The clearance the aircraft holds on its way to its bar or at it; null once its line-up has begun.</summary>
    internal static ClearanceInHand? InHand(AircraftState aircraft)
    {
        if (!aircraft.IsOnGround || (aircraft.Phases is not { CurrentPhase: { } current } phases) || IsDeparturePhase(current))
        {
            return null;
        }

        HoldShortPoint? bar = aircraft.Ground.AssignedTaxiRoute is { } route ? DepartureHoldShort(route) : null;
        return StoredInHand(aircraft, phases, bar) ?? TurnedIntoPhases(aircraft, phases, bar);
    }

    /// <summary>The clearance stored for the taxi to <paramref name="bar"/>; null when there is none.</summary>
    private static ClearanceInHand? StoredInHand(AircraftState aircraft, PhaseList phases, HoldShortPoint? bar)
    {
        if (phases.DepartureClearance is not { Type: ClearanceType.ClearedForTakeoff or ClearanceType.LineUpAndWait } stored)
        {
            return null;
        }

        bool standsThere = (phases.CurrentPhase is HoldingShortPhase hold) && (hold.HoldShort.NodeId == bar?.NodeId);
        return new ClearanceInHand(stored.Type, bar, RunwaySpawnCall.RunwayOf(aircraft), IsStored: true, standsThere)
        {
            OpenedBars = stored.PreClearedHoldShortNodeIds ?? [],
        };
    }

    /// <summary>
    /// The clearance whose departure phases are queued behind the taxi, the crossing or the hold the aircraft is in; null when there are none.
    /// </summary>
    private static ClearanceInHand? TurnedIntoPhases(AircraftState aircraft, PhaseList phases, HoldShortPoint? bar)
    {
        if (!IsOnItsWay(phases) || !phases.Phases.Skip(phases.CurrentIndex + 1).Any(IsDeparturePhase))
        {
            return null;
        }

        ClearanceType type = RunwayClearance.IsTakeoffAhead(phases) ? ClearanceType.ClearedForTakeoff : ClearanceType.LineUpAndWait;
        bool atTheBar = RunwayClearance.IsGoingOnFromTheBar(aircraft);
        HoldShortPoint? entersBy = atTheBar ? (phases.CurrentPhase as HoldingShortPhase)?.HoldShort : bar;
        return new ClearanceInHand(type, entersBy, RunwaySpawnCall.RunwayOf(aircraft), IsStored: false, atTheBar);
    }

    private static bool IsOnItsWay(PhaseList phases) => phases.CurrentPhase is TaxiingPhase or CrossingRunwayPhase or HoldingShortPhase;

    private static bool IsDeparturePhase(Phase phase) => phase is LineUpPhase or LinedUpAndWaitingPhase or TakeoffPhase or HelicopterTakeoffPhase;

    /// <summary>
    /// What a CROSS of its own has released of the hold the aircraft stands in, on the way to its departure bar: the clearance taken back does not
    /// take that crossing with it.
    /// </summary>
    private static List<ClearanceRequirement> ReleasedOnItsOwn(AircraftState aircraft, ClearanceInHand clearance)
    {
        bool isOnItsOwn =
            !clearance.StandsAtBar
            && (aircraft.Phases?.CurrentPhase is HoldingShortPhase { ProtectsARunway: true } at)
            && (aircraft.Phases.DepartureClearance?.PreClearedHoldShortNodeIds?.Contains(at.HoldShort.NodeId) != true);
        return isOnItsOwn ? [.. aircraft.Phases!.CurrentPhase!.Requirements.Where(static requirement => requirement.IsSatisfied)] : [];
    }

    /// <summary>Takes down the departure phases the clearance has become, and puts the hold at the bar back in their place.</summary>
    private static void TakeDownDeparturePhases(AircraftState aircraft, ClearanceInHand clearance, DispatchContext ctx)
    {
        PhaseList phases = aircraft.Phases!;
        AirportGroundLayout? layout = aircraft.Ground.Layout ?? ctx.GroundLayout;
        PhaseContext phaseCtx = CommandDispatcher.BuildMinimalContext(aircraft, ctx.ActiveRunways, layout);
        DepartureInstruction departure = DepartureBarRefusal.WhatItSaid(phaseCtx).Departure;
        List<Phase> onTheWay = [.. phases.Phases.Skip(phases.CurrentIndex + 1).TakeWhile(static phase => !IsDeparturePhase(phase))];
        phases.ReplaceUpcoming([]);
        if (clearance.Runway is { } runway)
        {
            DepartureBarRefusal.TakeDown(aircraft, departure, runway);
        }
        else
        {
            RevertDepartureClearance(aircraft);
        }

        if (clearance.StandsAtBar && (phases.CurrentPhase is HoldingShortPhase hold))
        {
            hold.WithdrawCrossing();
            if (CrossingRows.IsCrossingBar(hold.HoldShort))
            {
                GroundCommandHandler.TaxiOnFromTheCrossingBar(aircraft, hold, layout, ctx.ActiveRunways);
            }
            else
            {
                phases.ReplaceUpcoming(TaxiingPhase.PhasesBehindTheHold(phaseCtx, hold.HoldShort));
            }
        }
        else if (clearance.Bar is { } bar)
        {
            bar.IsCleared = false;
            phases.ReplaceUpcoming([.. onTheWay, new HoldingShortPhase(bar, HoldShortArrival.HeldShort), new HoldingInPositionPhase()]);
        }
    }

    /// <summary>
    /// Whether an aircraft taxiing with <paramref name="taken"/> just taken back can no longer stop short of its re-armed bar: the first uncleared
    /// one ahead that the clearance had opened, judged as the dispatcher judges any bar armed under a moving aircraft
    /// (<see cref="TaxiingPhase.IsHoldShortUnmakeable"/>). The bar is then flagged <see cref="HoldShortPoint.Unable"/>, so the taxi brakes at the
    /// firm rate onto the stop it can make and no held-beyond report follows, and the taxi is told to warn the instructor when it comes to rest past
    /// it (<see cref="TaxiingPhase.MarkCancelledTakeoffUnable"/>). Otherwise the taxi plans its stop there.
    /// </summary>
    internal static bool CannotStopForItsBar(AircraftState aircraft, ClearanceInHand taken, AirportGroundLayout? layout)
    {
        if (aircraft.Phases?.CurrentPhase is not TaxiingPhase taxiing)
        {
            return false;
        }

        if ((aircraft.Ground.AssignedTaxiRoute is { } route) && (layout is not null))
        {
            HoldShortPoint? bar = route
                .Segments.Select((_, i) => (i >= route.CurrentSegmentIndex) ? route.HoldAtSegmentEnd(i) : null)
                .FirstOrDefault(hs => (hs is { IsCleared: false, Latitude: not null, Longitude: not null }) && taken.OpenedBars.Contains(hs.NodeId));
            double subTickSeconds = 1.0 / SimulationEngine.PhysicsSubTickRate;
            if ((bar is not null) && TaxiingPhase.IsHoldShortUnmakeable(layout, route, aircraft, bar, subTickSeconds))
            {
                bar.Unable = true;
                taxiing.MarkCancelledTakeoffUnable(layout, route, aircraft, bar, subTickSeconds);
                Log.CTOCHoldShortOfReArmed(aircraft.Callsign, bar.TargetName, aircraft.GroundSpeed);
                return true;
            }
        }

        // The taxi planned to roll on over the bar, and would stop beside it without taking its hold.
        taxiing.NotifyHoldShortsChanged();
        return false;
    }

    /// <summary>
    /// The answer to a <c>CTOC</c> of <paramref name="cancelled"/> too close to its bar: "takeoff clearance cancelled, unable to hold short of runway
    /// two eight right, stopping".
    /// </summary>
    private static CommandResult UnableToHoldShort(AircraftState aircraft, ClearanceInHand cancelled)
    {
        string runway = aircraft.Phases?.AssignedRunway?.Designator ?? RunwayIdentifier.ToDisplayDesignator(cancelled.Bar?.TargetName ?? "");
        string name = NameOf(cancelled.Type);
        string opening = char.ToUpperInvariant(name[0]) + name[1..];
        var speech = new PilotSpeechText(
            $"{opening} cancelled, unable to hold short of runway {PhraseologyVerbalizer.CompactRunway(runway)}, stopping",
            $"{name} cancelled, unable to hold short of runway {PhraseologyVerbalizer.SpellRunway(runway)}, stopping"
        );
        return new CommandResult(true, speech.Terminal) { PilotReadback = new HandlerReadback(CanonicalCommandType.CancelTakeoffClearance, speech) };
    }

    /// <summary>The pilot's read-back of a line-up clearance taken back while he is short of <paramref name="runway"/>.</summary>
    internal static HandlerReadback LineUpCancelledReadback(string runway) =>
        new(
            CanonicalCommandType.CancelTakeoffClearance,
            new PilotSpeechText(
                $"hold short of runway {PhraseologyVerbalizer.CompactRunway(runway)}, line up and wait cancelled",
                $"hold short of runway {PhraseologyVerbalizer.SpellRunway(runway)}, line up and wait cancelled"
            )
        );

    /// <summary>
    /// The runway a waiting line-up clearance is for, naming <paramref name="named"/> or none, when the aircraft is on its way to it or holds short
    /// of it; null for one already on the line-up, and for one that is elsewhere.
    /// </summary>
    internal static string? RunwayShortOf(AircraftState aircraft, string? named)
    {
        if (!aircraft.IsOnGround || (aircraft.Phases is not { } phases) || !IsOnItsWay(phases))
        {
            return null;
        }

        RunwayInfo? assigned = RunwaySpawnCall.RunwayOf(aircraft);
        if (named is null)
        {
            return assigned?.Designator;
        }

        string? held = (phases.CurrentPhase as HoldingShortPhase)?.HoldShort.TargetName;
        bool isItsRunway = (assigned?.Id.Contains(named) == true) || HoldShortAnnotator.TargetMatches(held, named);
        return isItsRunway ? named : null;
    }

    /// <summary>CTOC on the takeoff roll: the takeoff is rejected, unless the aircraft is committed to it.</summary>
    private static CommandResult CancelDuringTheRoll(AircraftState aircraft, TakeoffPhase rollingTakeoff, DispatchContext ctx)
    {
        // Abort takeoff during ground roll (7110.65 §3-9-11 — mid-roll only for safety).
        // Past V1 (≈ Vr − 5 kts, compared in INDICATED — the on-ground IAS field carries
        // groundspeed, so a headwind moves the gate) the aircraft is committed and the
        // pilot answers "unable" — unless a blocking occupant ahead cannot be overflown, in
        // which case continuing means a certain collision and the pilot rejects anyway
        // (AIM 4-4-1.a; 14 CFR 91.3(a) — the pilot in command is the final authority).
        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        AircraftState? blocked = null;
        double blockedDistanceFt = double.MaxValue;
        if (
            RejectedTakeoff.IsAtOrPastV1(aircraft)
            && !RejectedTakeoff.TryFindBlockedBeyondOverfly(aircraft, cat, ctx, out blocked, out blockedDistanceFt)
        )
        {
            double v1 = AircraftPerformance.DecisionSpeed(aircraft.AircraftType, cat);
            return new CommandResult(false, $"Unable — past V1 ({v1:F0} kts), continuing the takeoff");
        }

        RejectedTakeoffPhase? reject = RejectedTakeoff.Install(
            CommandDispatcher.BuildMinimalContext(aircraft, ctx.ActiveRunways, ctx.GroundLayout),
            rollingTakeoff.RollElapsedSeconds
        );
        if ((reject is not null) && (blocked is not null))
        {
            RejectedTakeoff.WarnIfCannotStopShort(aircraft, cat, blocked, blockedDistanceFt, reject);
        }

        return CommandDispatcher.Ok($"Abort takeoff, hold position{CommandDispatcher.RunwayLabel(aircraft)}");
    }

    /// <summary>
    /// CTOC during a helicopter's vertical liftoff. No V1 gate — §3-9-11's mid-roll restriction
    /// is written on "started takeoff roll", which a rotorcraft never does (Vr = 0), so it can
    /// stop its departure anywhere: barely off the ground it sets back down and holds in
    /// position; established in the climb it stops where it is and hovers (the <c>CTOPP</c>
    /// present-position-hover shape) awaiting instructions. Either way the takeoff clearance is
    /// spent. Stated simplification: a stationary OGE hover between ~50 and 400 ft sits in the
    /// height-velocity avoid region a real single would not park in — a real crew would return
    /// to the pad or hold with forward airspeed; the hover reuses the existing CTOPP machinery.
    /// </summary>
    private static CommandResult CancelHelicopterTakeoff(AircraftState aircraft, HelicopterTakeoffPhase heloTakeoff)
    {
        if (aircraft.Phases is null)
        {
            return new CommandResult(false, NoClearanceToCancel);
        }

        heloTakeoff.SetAssignedDeparture(null);
        aircraft.Targets.AssignedAltitude = null;
        // No route to the room's active runways: this handler is not given the dispatch context.
        PhaseContext heloCtx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);

        double fieldElevation =
            aircraft.Phases.AssignedRunway?.ElevationFt ?? CommandDispatcher.ResolveFieldElevation(aircraft, aircraft.Ground.Layout);
        double agl = aircraft.Altitude - fieldElevation;
        const double SetDownAglFt = 50.0;
        if (agl < SetDownAglFt)
        {
            // Barely lifted: set back down on the spot and hold.
            aircraft.IsOnGround = true;
            aircraft.Altitude = fieldElevation;
            aircraft.IndicatedAirspeed = 0;
            aircraft.Phases.ReplaceUpcoming([new HoldingInPositionPhase()]);
            aircraft.Phases.AdvanceToNext(heloCtx);
            FlightPhysics.NotifyPhaseAdvanced(aircraft);
            return CommandDispatcher.Ok("Cancel takeoff clearance (setting down and holding position)");
        }

        // Established in the vertical climb: stop here and hover until the next instruction.
        heloTakeoff.CompletionAgl = agl;
        aircraft.Phases.ReplaceUpcoming([new VfrHoldPhase { OrbitDirection = null }]);
        return CommandDispatcher.Ok("Cancel takeoff clearance (holding hover)");
    }

    /// <summary>
    /// Cancel a takeoff clearance while the aircraft is in <see cref="LineUpPhase"/>.
    /// Two phase-list shapes possible:
    /// <list type="bullet">
    ///   <item><b>Non-rolling</b> (heavy/super or non-rolling-eligible): the upcoming
    ///         pending <see cref="LinedUpAndWaitingPhase"/> has its CTO requirement
    ///         pre-satisfied. Cancel by un-satisfying it; the aircraft completes
    ///         line-up and then holds.</item>
    ///   <item><b>Rolling</b>: no LUAW phase exists between line-up and takeoff.
    ///         Flip <see cref="LineUpPhase.RollingMode"/> to false (so the rollout
    ///         brakes to a stop instead of cruising into TakeoffPhase) and insert
    ///         a fresh unsatisfied <see cref="LinedUpAndWaitingPhase"/> ahead of
    ///         the takeoff phase.</item>
    /// </list>
    /// </summary>
    private static CommandResult CancelTakeoffDuringLineUp(AircraftState aircraft, LineUpPhase lineup)
    {
        List<Phase>? phases = aircraft.Phases?.Phases;
        if (phases is null)
        {
            return new CommandResult(false, NoClearanceToCancel);
        }

        int selfIdx = phases.IndexOf(lineup);
        if (selfIdx < 0)
        {
            return new CommandResult(false, NoClearanceToCancel);
        }

        // Look for an upcoming pending LUAW (non-rolling shape) before any takeoff phase.
        for (int i = selfIdx + 1; i < phases.Count; i++)
        {
            Phase p = phases[i];
            if (p is LinedUpAndWaitingPhase upcomingLuaw && p.Status == PhaseStatus.Pending)
            {
                upcomingLuaw.WithdrawTakeoffClearance();
                aircraft.Targets.AssignedAltitude = null;
                // 7110.65 §3-9-11 lets the controller cancel a takeoff clearance at
                // any time. The aircraft stops where it is — it does not continue
                // rolling onto the runway — and the upcoming LUAW (now unsatisfied)
                // makes the aircraft hold if a fresh CTO later resumes the line-up.
                // When a mid-line-up CTO upgraded the line-up to rolling, revert
                // that upgrade: left in rolling mode with the navigator's floor up,
                // a line-up later released by LUAW instead of a fresh CTO flows the
                // graph route at the floor to the end of its rollout and hard-snaps
                // to zero there instead of braking onto the centerline.
                lineup.RollingMode = false;
                lineup.ClearRollingSpeedFloor();
                lineup.HoldPosition = true;
                return CommandDispatcher.Ok($"Cancel takeoff clearance (hold in position{CommandDispatcher.RunwayLabel(aircraft)})");
            }
            if (p is TakeoffPhase or HelicopterTakeoffPhase)
            {
                // Rolling shape: no LUAW between line-up and takeoff. Demote
                // line-up out of rolling mode and insert a fresh unsatisfied
                // LUAW so the aircraft holds when the line-up brake completes.
                lineup.RollingMode = false;
                lineup.ClearRollingSpeedFloor();
                phases.Insert(i, new LinedUpAndWaitingPhase());
                aircraft.Targets.AssignedAltitude = null;
                // Hold position immediately — stop where we are rather than
                // completing the line-up onto the centerline (7110.65 §3-9-11).
                lineup.HoldPosition = true;
                return CommandDispatcher.Ok($"Cancel takeoff clearance (hold in position{CommandDispatcher.RunwayLabel(aircraft)})");
            }
        }

        return new CommandResult(false, NoClearanceToCancel);
    }
}
