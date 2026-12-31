using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Situation;

namespace Yaat.Sim.Commands;

/// <summary>Applies tower commands: crossings, takeoff clearances and the landing and option clearances.</summary>
public static partial class CommandDispatcher
{
    private static CommandResult? TryApplyTowerCommand(
        ParsedCommand command,
        AircraftState aircraft,
        Phase currentPhase,
        DispatchContext ctx,
        bool firedFromQueue
    )
    {
        CommandResult? result = TryApplyTowerCommandCore(command, aircraft, currentPhase, ctx, firedFromQueue);
        EmitProcedureAdvisory(result, aircraft, ctx);

        // The sentinel only asks for the phase chain to be cleared; the command then applies through ApplyCommand, which writes.
        if ((result is { Success: true }) && !ReferenceEquals(result, PhaseShouldBeCleared))
        {
            TowerPlanWriter.Apply(aircraft, command);
            EndTakeoffRefusal(aircraft, command, ctx);
        }

        // Any tower or ground instruction ends a CLANDF rollout's licence to backtrack on its own: from here the
        // controller directs the aircraft (AIM 4-3-21.a).
        if ((result is { Success: true }) && aircraft.IsOnGround && (aircraft.Phases is { ForcedRollout: true } phases))
        {
            phases.ForcedRollout = false;
        }

        return result;
    }

    /// <summary>
    /// <c>CROSS</c>. At a taxiway hold short with a takeoff or line-up clearance later in the transmission
    /// (<see cref="DispatchContext.CrossFeedsFollowingClearance"/>), the crossing belongs to that clearance's implicit taxi, which
    /// carries it (<see cref="DispatchContext.CrossingsClearedInTransmission"/>): the CROSS itself installs nothing. A single
    /// runway the held taxiway's route never reaches taxis on along that taxiway across it
    /// (<see cref="GroundCommandHandler.TryCrossFromTaxiwayHold"/>); anything else is the ordinary crossing clearance.
    /// </summary>
    private static CommandResult ApplyCross(
        CrossRunwayCommand cross,
        AircraftState aircraft,
        AirportGroundLayout? groundLayout,
        DispatchContext ctx,
        GroundCommandHandler.TaxiDispatch taxiDispatch
    )
    {
        if (ctx.CrossFeedsFollowingClearance && CarriesIntoClearance(cross) && (GroundCommandHandler.HeldShortTaxiway(aircraft) is not null))
        {
            return Ok(CommandDescriber.DescribeNatural(cross));
        }

        return (groundLayout is not null) && GroundCommandHandler.CrossesFromTaxiwayHold(aircraft, cross)
            ? GroundCommandHandler.TryCrossFromTaxiwayHold(aircraft, cross, groundLayout, taxiDispatch)
            : GroundCommandHandler.TryCrossRunway(aircraft, cross, groundLayout, ctx.FindAircraft, ctx.ActiveRunways);
    }

    /// <summary>
    /// At a taxiway hold short, the refusal of a transmission whose first takeoff or line-up clearance carries crossings from a
    /// CROSS before it that it cannot make (<see cref="DepartureClearanceHandler.RefuseCarriedCrossings"/>), so nothing applies.
    /// Null anywhere else, or when nothing is refused.
    /// </summary>
    private static CommandResult? RefuseCarriedCrossings(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        if (GroundCommandHandler.HeldShortTaxiway(aircraft) is not { } taxiway)
        {
            return null;
        }

        var taxiDispatch = new GroundCommandHandler.TaxiDispatch(
            ctx.AutoCrossRunwayMode,
            ctx.ActiveRunways,
            ctx.IsScenarioScripted,
            ResultReachesController: true,
            ListAircraft: null,
            GroundCommandHandler.DepartureRunwayClearance.Taxi
        )
        {
            ClearsHeldCrossing = false,
        };
        IReadOnlyList<string>? carried = ctx.CrossingsClearedInTransmission;
        foreach (ParsedCommand cmd in compound.Blocks.SelectMany(static b => b.Commands))
        {
            (string? runway, ClearanceType type)? clearance = cmd switch
            {
                ClearedForTakeoffCommand cto => (cto.Runway, ClearanceType.ClearedForTakeoff),
                LineUpAndWaitCommand luaw => (luaw.Runway, ClearanceType.LineUpAndWait),
                _ => null,
            };
            if (clearance is { } found)
            {
                return carried is null
                    ? null
                    : DepartureClearanceHandler.RefuseCarriedCrossings(aircraft, taxiway, found.runway, found.type, carried, taxiDispatch);
            }

            carried = WithCrossings(carried, [cmd]);
        }

        return null;
    }

    /// <summary>A CROSS whose runways a later takeoff or line-up clearance in its transmission carries: runways named, no hold short.</summary>
    private static bool CarriesIntoClearance(CrossRunwayCommand cross) =>
        (cross.RunwayIds.Count > 0) && (cross.HoldShorts.Count == 0) && cross.RunwayIds.All(static r => (r.Length > 0) && char.IsAsciiDigit(r[0]));

    /// <summary>Whether <paramref name="cmd"/> is a takeoff or line-up clearance, which carries the transmission's earlier crossings.</summary>
    private static bool IsTakeoffOrLineUp(ParsedCommand cmd) => cmd is ClearedForTakeoffCommand or LineUpAndWaitCommand;

    /// <summary>
    /// The runways the CROSS commands in <paramref name="commands"/> name that a later takeoff or line-up clearance carries
    /// (<see cref="CarriesIntoClearance"/>), appended to <paramref name="carried"/>; null when there are none.
    /// </summary>
    private static List<string>? WithCrossings(IReadOnlyList<string>? carried, IEnumerable<ParsedCommand> commands)
    {
        List<string> runways = [.. carried ?? [], .. commands.OfType<CrossRunwayCommand>().Where(CarriesIntoClearance).SelectMany(c => c.RunwayIds)];
        return runways.Count > 0 ? runways : null;
    }

    /// <summary>
    /// <paramref name="ctx"/> for block <paramref name="blockIndex"/> of a transmission's <paramref name="blocks"/>: the
    /// crossings cleared in its earlier blocks carried in (<see cref="DispatchContext.CrossingsClearedInTransmission"/>), and
    /// whether a takeoff or line-up clearance follows in a later block (<see cref="DispatchContext.CrossFeedsFollowingClearance"/>).
    /// </summary>
    /// <remarks>
    /// The reaction delay's REPORT answers (<see cref="DispatchContext.ReportPledges"/>) belong to the first block alone.
    /// </remarks>
    private static DispatchContext ForTransmissionBlock(DispatchContext ctx, List<ParsedBlock> blocks, int blockIndex) =>
        ctx with
        {
            CrossingsClearedInTransmission = WithCrossings(ctx.CrossingsClearedInTransmission, blocks.Take(blockIndex).SelectMany(b => b.Commands)),
            CrossFeedsFollowingClearance = blocks.Skip(blockIndex + 1).Any(b => b.Commands.Exists(IsTakeoffOrLineUp)),
            ReportPledges = (blockIndex == 0) ? ctx.ReportPledges : [],
        };

    /// <summary>
    /// The commands of <paramref name="compound"/>'s first block when the readback answers a REPORT REACHING / LEAVING among
    /// them (<see cref="PilotProactive.BlockAnsweredAtIssue"/>) and they apply now as the readback said: as the transmission is
    /// issued, or from a reaction delay carrying the readback's answers. Null otherwise
    /// (<see cref="DispatchContext.ReportsAnsweredByReadback"/>).
    /// </summary>
    private static List<ParsedCommand>? ReportsAnsweredByReadback(CompoundCommand compound, DispatchContext ctx) =>
        ((PilotProactive.BlockAnsweredAtIssue(compound) is { } first) && (!ctx.PreserveConditionals || (ctx.ReportPledges.Count > 0)))
            ? first.Commands
            : null;

    /// <summary>
    /// <paramref name="blockCtx"/> for command <paramref name="index"/> of a block's <paramref name="commands"/>: a CROSS earlier
    /// in the block adds its crossings, a takeoff or line-up clearance later in the block counts as following, and an altitude
    /// assignment later in the block is the altitude a speed is judged at (<see cref="DispatchContext.AltitudeAssignedLaterInBlock"/>);
    /// the last one is the altitude a REPORT REACHING / LEAVING is judged at (<see cref="DispatchContext.LastAltitudeAssignedLaterInBlock"/>),
    /// and the last CM, DM, forced altitude or expedite to an altitude is the one a HOLDP's standard leg is judged at
    /// (<see cref="DispatchContext.HoldAltitudeLaterInBlock"/>).
    /// A PA there assigns <paramref name="presentAltitudeFt"/>, the present altitude rounded toward travel at the block's start.
    /// </summary>
    private static DispatchContext ForBlockCommand(DispatchContext blockCtx, List<ParsedCommand> commands, int index, int presentAltitudeFt) =>
        blockCtx with
        {
            CrossingsClearedInTransmission = WithCrossings(blockCtx.CrossingsClearedInTransmission, commands.Take(index)),
            CrossFeedsFollowingClearance = blockCtx.CrossFeedsFollowingClearance || commands.Skip(index + 1).Any(IsTakeoffOrLineUp),
            AltitudeAssignedLaterInBlock = commands
                .Skip(index + 1)
                .Select(c => AssignedAltitudeInBlock(c, presentAltitudeFt))
                .FirstOrDefault(altitude => altitude is not null),
            LastAltitudeAssignedLaterInBlock = commands
                .Skip(index + 1)
                .Select(c => AssignedAltitudeInBlock(c, presentAltitudeFt))
                .LastOrDefault(altitude => altitude is not null),
            HoldAltitudeLaterInBlock = HoldLegAltitude.LastAssignedFt(commands.Skip(index + 1)),
            FollowsATaxiInItsBlock = commands.Take(index).Any(c => c is TaxiCommand or TaxiAutoCommand or ReRouteTaxiCommand),
        };

    /// <summary>
    /// <see cref="AssignedAltitudeOf(ParsedCommand)"/>, with a PA assigning <paramref name="presentAltitudeFt"/>, the present
    /// altitude rounded toward travel (<see cref="ApproachCommandHandler.PresentAltitudeRoundedToTravel"/>) at the block's start.
    /// </summary>
    internal static int? AssignedAltitudeInBlock(ParsedCommand cmd, int presentAltitudeFt) =>
        cmd is MaintainPresentAltitudeCommand ? presentAltitudeFt : AssignedAltitudeOf(cmd);

    /// <summary>
    /// The altitude <paramref name="cmd"/> assigns when it is an altitude assignment: CM (not the VFR at-or-above / at-or-below
    /// form), DM, a forced altitude, or an expedite that carries its own altitude. Null otherwise.
    /// </summary>
    internal static int? AssignedAltitudeOf(ParsedCommand cmd) =>
        cmd switch
        {
            ClimbMaintainCommand { Modifier: AltitudeAssignmentModifier.None } climb => climb.Altitude,
            DescendMaintainCommand descend => descend.Altitude,
            ForceAltitudeCommand forced => forced.Altitude,
            ExpediteCommand { Altitude: { } expedite } => expedite,
            _ => null,
        };

    /// <summary>
    /// Once a takeoff or line-up clearance has been given effect (<paramref name="result"/> succeeded, the departure runway
    /// set), resolves what the SID transition's TDLS defaults give an IFR departure with no commanded altitude: a climb via
    /// in force from takeoff, or a maintain <c>InitialClimbPhase</c> holds
    /// (<see cref="DepartureClearanceHandler.StoreSidInitialAltitude"/>). A clearance not given effect, refused or answered
    /// with a query, resolves nothing. Returns <paramref name="result"/>.
    /// </summary>
    private static CommandResult WithDepartureAltitudeStored(
        CommandResult result,
        AircraftState aircraft,
        DispatchContext ctx,
        int? clearanceAltitude,
        bool isTakeoffClearance
    )
    {
        if (result.Success)
        {
            DepartureClearanceHandler.StoreSidInitialAltitude(aircraft, ctx, clearanceAltitude, isTakeoffClearance);
        }

        return result;
    }

    private static CommandResult ApplyClearedForTakeoff(
        ClearedForTakeoffCommand cto,
        AircraftState aircraft,
        Phase currentPhase,
        DispatchContext ctx,
        GroundCommandHandler.TaxiDispatch taxiDispatch
    )
    {
        // A textual obstacle departure (or VCOA) that cannot be flown is refused before anything about the aircraft changes.
        OdpResolution? odpResolution = OdpRouteResolver.ResolveTakeoffClearance(cto, aircraft, ctx.Weather);
        if (odpResolution?.Refusal is { } odpRefusal)
        {
            return new CommandResult(false, odpRefusal);
        }

        CommandResult ctoResult = DepartureClearanceHandler.ClearNamingRunway(
            cto.Runway,
            aircraft,
            currentPhase,
            ctx.ActiveRunways,
            () =>
                currentPhase is LinedUpAndWaitingPhase luaw
                    ? DepartureClearanceHandler.TryClearedForTakeoff(cto, aircraft, luaw, ctx)
                    : DepartureClearanceHandler.TryDepartureClearance(
                        aircraft,
                        new DepartureClearanceHandler.DepartureRequest(
                            ClearanceType.ClearedForTakeoff,
                            cto.Departure,
                            cto.AssignedAltitude,
                            cto.Runway,
                            ctx.CrossingsClearedInTransmission ?? [],
                            Immediate: cto.Immediate,
                            WithoutDelay: false
                        ),
                        ctx,
                        taxiDispatch,
                        Log
                    )
        );
        // "Cleared for immediate takeoff" — brisk lineup taxi (+ rolling takeoff via the
        // existing rolling/upgrade machinery). Latest clearance's modifier wins.
        if (ctoResult.Success)
        {
            aircraft.Ground.IsExpeditingLineup = cto.Immediate;
        }

        ctoResult = WithReferralSuffix(ctoResult, odpResolution?.ReferralSidId);
        ctoResult = WithVcoaLimit(ctoResult, odpResolution?.VcoaLimit);

        if (ctoResult.TaxiwayHoldTakeoff is { } taxiwayHold)
        {
            PilotSpeechText readback = PilotResponder.BuildTakeoffClearanceAtTaxiwayHold(
                aircraft,
                cto.Immediate ? "cleared for immediate takeoff" : "cleared for takeoff",
                cto.Departure,
                cto.AssignedAltitude,
                taxiwayHold
            );
            return ctoResult with { PilotReadback = new HandlerReadback(CanonicalCommandType.ClearedForTakeoff, readback) };
        }

        return ctoResult;
    }

    /// <summary>
    /// The takeoff clearance's message with the departure a referral obstacle departure flies named right after the obstacle
    /// departure (", obstacle departure procedure, flying the YUBBA1 departure, climb and maintain 5,000"); the result unchanged
    /// when it failed or flies no referral.
    /// </summary>
    private static CommandResult WithReferralSuffix(CommandResult result, string? referralSidId) =>
        (result.Success && (referralSidId is not null) && (result.Message is not null))
            ? result with
            {
                Message = InsertReferralSuffix(result.Message, referralSidId),
            }
            : result;

    /// <summary>
    /// The takeoff clearance's message with a VCOA's limit right after the VCOA (", climb in visual conditions over the airport,
    /// remain within 3 miles of MER during the climb"); the result unchanged when it failed or flies no VCOA.
    /// </summary>
    private static CommandResult WithVcoaLimit(CommandResult result, string? vcoaLimit)
    {
        if (!result.Success || (vcoaLimit is null) || (result.Message is not { } message))
        {
            return result;
        }

        const string vcoaSuffix = DepartureClearanceHandler.VcoaSuffix;
        string limit = $", {vcoaLimit}";
        int at = message.IndexOf(vcoaSuffix, StringComparison.Ordinal);
        if (at < 0)
        {
            Log.TheTakeoffClearanceDoesNotName(message);
            return result with { Message = message + limit };
        }

        return result with
        {
            Message = message.Insert(at + vcoaSuffix.Length, limit),
        };
    }

    private static string InsertReferralSuffix(string message, string referralSidId)
    {
        const string odpSuffix = ", obstacle departure procedure";
        string referral = $", flying the {referralSidId} departure";
        int at = message.IndexOf(odpSuffix, StringComparison.Ordinal);
        return (at < 0) ? message + referral : message.Insert(at + odpSuffix.Length, referral);
    }

    private static CommandResult CancelTakeoffClearance(AircraftState aircraft, Phase currentPhase, DispatchContext ctx)
    {
        CommandResult result = DepartureClearanceHandler.TryCancelTakeoff(aircraft, currentPhase, ctx);
        // A rejected takeoff has used its clearance, so its time stays; a cancel before the roll rejects nothing.
        if (result.Success && (aircraft.Phases?.CurrentPhase is not RejectedTakeoffPhase))
        {
            aircraft.Ground.TakeoffClearedAtSeconds = null;
        }

        return result;
    }

    private static CommandResult? TryApplyTowerCommandCore(
        ParsedCommand command,
        AircraftState aircraft,
        Phase currentPhase,
        DispatchContext ctx,
        bool firedFromQueue
    )
    {
        AirportGroundLayout? groundLayout = ctx.GroundLayout;

        // Hold-for-release runway-entry gate: a held departure may not enter the runway (LUAW) or
        // take off (CTO/CTOPP) until released. It stays holding short. Cleared by REL/CTOA.
        if (aircraft.Ground.HeldForRelease && HeldReleaseService.IsRunwayEntryCommand(command))
        {
            return new CommandResult(
                false,
                $"{aircraft.Callsign} is held for release at {aircraft.FlightPlan.Departure} — REL {aircraft.Callsign} first"
            );
        }

        var taxiDispatch = new GroundCommandHandler.TaxiDispatch(
            ctx.AutoCrossRunwayMode,
            ctx.ActiveRunways,
            ctx.IsScenarioScripted,
            ResultReachesController(ctx, firedFromQueue),
            ctx.ListAircraft,
            GroundCommandHandler.DepartureRunwayClearance.Taxi
        )
        {
            ClearsHeldCrossing = !ctx.SoloTrainingMode && !ctx.IsControllerAi,
        };
        switch (command)
        {
            case ClearedForTakeoffCommand given:
            {
                // CTO ODPnn's arguments read for its clause: a three-digit one is the altitude where no heading is needed.
                (ClearedForTakeoffCommand cto, string? argumentRefusal) = OdpRouteResolver.Bind(given, aircraft);
                if (argumentRefusal is not null)
                {
                    return new CommandResult(false, argumentRefusal);
                }

                CommandResult applied = WithDepartureAltitudeStored(
                    ApplyClearedForTakeoff(cto, aircraft, currentPhase, ctx, taxiDispatch),
                    aircraft,
                    ctx,
                    cto.AssignedAltitude,
                    isTakeoffClearance: true
                );

                if (applied.Success)
                {
                    // The landing gate times a departure from the takeoff clearance in force, so a new one starts it again.
                    // One fired from the queue holds the clock of the transmission that queued it, so it reads the present second instead.
                    double? firedAt = firedFromQueue ? aircraft.Queue.PresentSecond : null;
                    aircraft.Ground.TakeoffClearedAtSeconds = firedAt ?? ctx.ScenarioElapsedSeconds;
                }

                // The pilot reads back the clearance as bound (CTO ODP31 080: climb and maintain 8,000), not as typed.
                return ((!applied.Success) || ReferenceEquals(cto, given)) ? applied : applied with { EffectiveCommand = cto };
            }

            case CancelTakeoffClearanceCommand:
                // Cancelling the takeoff clearance moots any pending expedite intent.
                aircraft.Ground.IsExpeditingLineup = false;
                return CancelTakeoffClearance(aircraft, currentPhase, ctx);

            case LineUpAndWaitCommand luawCmd:
            {
                CommandResult luawResult = DepartureClearanceHandler.ClearNamingRunway(
                    luawCmd.Runway,
                    aircraft,
                    currentPhase,
                    ctx.ActiveRunways,
                    () =>
                        DepartureClearanceHandler.TryDepartureClearance(
                            aircraft,
                            new DepartureClearanceHandler.DepartureRequest(
                                ClearanceType.LineUpAndWait,
                                new DefaultDeparture(),
                                null,
                                luawCmd.Runway,
                                ctx.CrossingsClearedInTransmission ?? [],
                                Immediate: false,
                                WithoutDelay: luawCmd.WithoutDelay
                            ),
                            ctx,
                            taxiDispatch,
                            Log
                        )
                );
                // "Line up and wait, without delay" — brisk lineup taxi; still stops at the centerline.
                if (luawResult.Success)
                {
                    aircraft.Ground.IsExpeditingLineup = luawCmd.WithoutDelay;
                }

                if (luawResult.Success)
                {
                    DepartureClearanceHandler.StoreSidInitialAltitude(aircraft, ctx, clearanceAltitude: null, isTakeoffClearance: false);
                }

                if (luawResult.TaxiwayHoldTakeoff is { } taxiwayHold)
                {
                    PilotSpeechText readback = PilotResponder.BuildLineUpAndWaitAtTaxiwayHold(aircraft, luawCmd.WithoutDelay, taxiwayHold);
                    return luawResult with { PilotReadback = new HandlerReadback(CanonicalCommandType.LineUpAndWait, readback) };
                }

                return luawResult;
            }

            case ClearedToLandCommand ctl:
                return EndingOnTheGo(PatternCommandHandler.TryClearedToLand(ctl, aircraft, ctx), ctl, aircraft, ctx);

            case ForceLandingCommand force:
                return EndingOnTheGo(PatternCommandHandler.TryForceLanding(aircraft, ctx), force, aircraft, ctx);

            case LandAndHoldShortCommand lahso:
                return EndingOnTheGo(PatternCommandHandler.TryLandAndHoldShort(lahso, aircraft, groundLayout, ctx), lahso, aircraft, ctx);

            case CancelLandingClearanceCommand:
                return PatternCommandHandler.TryCancelLandingClearance(aircraft);

            case GoAroundCommand ga:
                // Tower commands deliberately run before the phase acceptance gate so a clearance still applies
                // during phases that would otherwise be cleared by it. That bypass also swallowed the phases which
                // explicitly REJECT a go-around — the post-touchdown energy gate, a helicopter departure, an
                // already-rejected landing — leaving those safety gates unreachable in production. Honour an explicit
                // GA rejection here; every other tower command keeps its bypass.
                if (currentPhase.CanAcceptCommand(CanonicalCommandType.GoAround) is { IsRejected: true } gaGate)
                {
                    return new CommandResult(false, gaGate.Reason ?? "unable to go around from the current phase");
                }

                return GoAround(ga, aircraft, ctx);

            // Pattern entry commands
            case EnterLeftDownwindCommand eld:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Left,
                        EntryLeg = PatternEntryLeg.Downwind,
                        RunwayId = eld.RunwayId,
                        AtOrAboveFt = eld.AtOrAboveFt,
                        FinalDistanceNm = null,
                        DownwindWidthNm = eld.DownwindWidthNm,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterRightDownwindCommand erd:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Right,
                        EntryLeg = PatternEntryLeg.Downwind,
                        RunwayId = erd.RunwayId,
                        AtOrAboveFt = erd.AtOrAboveFt,
                        FinalDistanceNm = null,
                        DownwindWidthNm = erd.DownwindWidthNm,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterLeftCrosswindCommand elc:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Left,
                        EntryLeg = PatternEntryLeg.Crosswind,
                        RunwayId = elc.RunwayId,
                        AtOrAboveFt = elc.AtOrAboveFt,
                        FinalDistanceNm = null,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterRightCrosswindCommand erc:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Right,
                        EntryLeg = PatternEntryLeg.Crosswind,
                        RunwayId = erc.RunwayId,
                        AtOrAboveFt = erc.AtOrAboveFt,
                        FinalDistanceNm = null,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterLeftBaseCommand elb:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Left,
                        EntryLeg = PatternEntryLeg.Base,
                        RunwayId = elb.RunwayId,
                        AtOrAboveFt = elb.AtOrAboveFt,
                        FinalDistanceNm = elb.FinalDistanceNm,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterRightBaseCommand erb:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Right,
                        EntryLeg = PatternEntryLeg.Base,
                        RunwayId = erb.RunwayId,
                        AtOrAboveFt = erb.AtOrAboveFt,
                        FinalDistanceNm = erb.FinalDistanceNm,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterFinalCommand ef:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        // EF has no L/R in its verb — let TryEnterPattern infer from runway (28R parallel to 28L → Right, single runway → Left).
                        RequestedDirection = null,
                        EntryLeg = PatternEntryLeg.Final,
                        RunwayId = ef.RunwayId,
                        AtOrAboveFt = ef.AtOrAboveFt,
                        FinalDistanceNm = null,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );

            // Pattern modification commands
            case MakeLeftTrafficCommand mlt:
                return PatternCommandHandler.TryChangePatternDirection(
                    aircraft,
                    PatternDirection.Left,
                    mlt.RunwayId,
                    mlt.Altitude,
                    activeRunways: ctx.ActiveRunways,
                    ctx.GroundLayout
                );
            case MakeRightTrafficCommand mrt:
                return PatternCommandHandler.TryChangePatternDirection(
                    aircraft,
                    PatternDirection.Right,
                    mrt.RunwayId,
                    mrt.Altitude,
                    activeRunways: ctx.ActiveRunways,
                    ctx.GroundLayout
                );
            case TurnCrosswindCommand:
                return PatternCommandHandler.TryPatternTurnTo<UpwindPhase>(aircraft, "crosswind");
            case TurnDownwindCommand:
                return PatternCommandHandler.TryPatternTurnTo<CrosswindPhase>(aircraft, "downwind");
            case TurnBaseCommand:
                return PatternCommandHandler.TryPatternTurnBase(aircraft);
            case ExtendPatternCommand ext:
                return PatternCommandHandler.TryExtendPattern(aircraft, ext.Leg, activeRunways: ctx.ActiveRunways, ctx.GroundLayout);
            case MakeShortApproachCommand:
                return PatternCommandHandler.TryMakeShortApproach(aircraft);
            case MakeLeft360Command:
                return PatternCommandHandler.TryMakeTurn(aircraft, TurnDirection.Left, 360);
            case MakeRight360Command:
                return PatternCommandHandler.TryMakeTurn(aircraft, TurnDirection.Right, 360);
            case MakeLeft270Command:
                return PatternCommandHandler.TryMakeTurn(aircraft, TurnDirection.Left, 270);
            case MakeRight270Command:
                return PatternCommandHandler.TryMakeTurn(aircraft, TurnDirection.Right, 270);
            case CircleAirportCommand:
                return PatternCommandHandler.TryChangePatternDirection(
                    aircraft,
                    PatternDirection.Left,
                    null,
                    null,
                    activeRunways: ctx.ActiveRunways,
                    ctx.GroundLayout
                );
            case PatternSizeCommand ps:
                return PatternCommandHandler.TrySetPatternSize(
                    aircraft,
                    ps.SizeNm,
                    ctx.ActiveRunways,
                    ctx.SoloTrainingMode,
                    ctx.RpoShowPilotSpeech,
                    ctx.GroundLayout
                );
            case MakeNormalApproachCommand:
                return PatternCommandHandler.TryMakeNormalApproach(aircraft);
            case Cancel270Command:
                return PatternCommandHandler.TryCancel270(aircraft);
            case CancelAltitudeRestrictionCommand:
                return PatternCommandHandler.TryCancelAltitudeRestriction(aircraft);
            case MakeLeftSTurnsCommand mls:
                return PatternCommandHandler.TryMakeSTurns(aircraft, TurnDirection.Left, mls.Count);
            case MakeRightSTurnsCommand mrs:
                return PatternCommandHandler.TryMakeSTurns(aircraft, TurnDirection.Right, mrs.Count);
            case OffsetLeftPatternCommand ofl:
                return PatternCommandHandler.TryOffsetPattern(aircraft, TurnDirection.Left, ofl.OffsetNm);
            case OffsetRightPatternCommand ofr:
                return PatternCommandHandler.TryOffsetPattern(aircraft, TurnDirection.Right, ofr.OffsetNm);
            case Plan270Command:
                return PatternCommandHandler.TryPlan270(aircraft);

            // Option approach / special ops commands
            case TouchAndGoCommand tg:
                return PatternCommandHandler.TrySetupTouchAndGo(
                    aircraft,
                    tg.RunwayId,
                    new OptionPatternModifier(tg.TrafficPattern, tg.PatternRunwayId, tg.PatternAltitude),
                    ctx
                );
            case StopAndGoCommand sg:
                return PatternCommandHandler.TrySetupStopAndGo(
                    aircraft,
                    new OptionPatternModifier(sg.TrafficPattern, sg.PatternRunwayId, sg.PatternAltitude),
                    ctx
                );
            case LowApproachCommand la:
                return PatternCommandHandler.TrySetupLowApproach(
                    aircraft,
                    new OptionPatternModifier(la.TrafficPattern, la.PatternRunwayId, la.PatternAltitude),
                    ctx,
                    la.AtOrAboveAltitude,
                    la.AtOrAboveAltitudeText
                );
            case ClearedForOptionCommand opt:
                return PatternCommandHandler.TrySetupClearedForOption(
                    aircraft,
                    new OptionPatternModifier(opt.TrafficPattern, opt.PatternRunwayId, opt.PatternAltitude),
                    ctx
                );

            // Hold commands
            case HoldPresentPosition360Command hpp:
                return PatternCommandHandler.TryHoldPresentPosition(aircraft, hpp.Direction);
            case HoldPresentPositionHoverCommand:
                return PatternCommandHandler.TryHoldPresentPosition(aircraft, null);
            case HoldAtFixOrbitCommand hfix:
                return PatternCommandHandler.TryHoldAtFix(aircraft, hfix.FixName, hfix.Lat, hfix.Lon, hfix.Direction);
            case HoldAtFixHoverCommand hfixH:
                return PatternCommandHandler.TryHoldAtFix(aircraft, hfixH.FixName, hfixH.Lat, hfixH.Lon, null);

            // RES where a HOLD broke off a follow and nothing comes after the hold it ends in, held short ahead of it included: no
            // route or follow is left to resume, so it is refused before the hold-short release below could run.
            case ResumeCommand when GroundCommandHandler.RefusesResumeTaxi(aircraft):
                return GroundCommandHandler.RefuseResumeAfterBreakOff(aircraft);

            // RES while the aircraft waits on its stand with no hold: refused while an aircraft blocks the turn (only BREAK makes it go);
            // once none does it is the ordinary RES, and the next pass ends the wait.
            case ResumeCommand when GroundCommandHandler.ResumeRefusedWhileWaitingOnStand(aircraft, ctx.ListAircraft) is { } standWaitRefusal:
                return standWaitRefusal;

            // RES with a follow armed behind a runway hold would start the follow at the bar, which stops at that
            // same bar again: only a RES that is a crossing clearance for the held runway releases it, putting the
            // crossing in front of the follow. The departure bar keeps HoldingShortPhase's own refusal (LUAW/CTO).
            case ResumeCommand armedResume
                when GroundCommandHandler.RunwayHoldWithArmedFollow(aircraft)
                    is { HoldShort: { Reason: not HoldShortReason.DestinationRunway, EndsNoDestinationRoute: false } }:
                return GroundCommandHandler.TryResumeAcrossArmedHold(aircraft, groundLayout, armedResume, ctx.FindAircraft, ctx.ActiveRunways);

            // A helicopter air-taxiing or relocating is held with HPP (hover present position),
            // which routes through the hold-command cases above into a VfrHold hover; to continue
            // the relocation the controller re-issues ATXI/LAND @spot. The ground HOLD/RES verbs
            // don't apply to an airborne heli — they fall through to TryHoldPosition/TryResumeTaxi,
            // which reject with an on-the-ground message.
            case ResumeCommand hsResume
                when currentPhase
                    is HoldingShortPhase
                    {
                        HoldShort: { Reason: HoldShortReason.ExplicitHoldShort or HoldShortReason.RunwayCrossing, EndsNoDestinationRoute: false },
                    } holdShort:
            {
                // A release onto a follow queued at a controller taxiway point reads back only what was said, as CROSS there does:
                // the follow drives, so the assigned route is not the route ahead.
                bool releasesIntoQueuedFollow = GroundCommandHandler.TaxiwayPointFollow(aircraft) is not null;
                CommandResult applied = GroundCommandHandler.TryApplyResumeAtHoldShort(
                    aircraft,
                    groundLayout,
                    hsResume,
                    ctx.FindAircraft,
                    ctx.ActiveRunways
                );
                if (!applied.Success)
                {
                    return applied;
                }
                holdShort.SatisfyClearance(ClearanceType.RunwayCrossing);
                GroundCommandHandler.ApplyFollowerHoldShorts(aircraft, groundLayout, hsResume.HoldShorts, ctx.ActiveRunways);
                // A HOLD given while holding short outlives the release unless it is cleared here: the crossing would otherwise
                // start at rest and never move. A GIVEWAY carries across the release, as it does across CROSS.
                GroundCommandHandler.ReleaseHoldPosition(aircraft);
                // A RES never carries EXP, so the release ends a route expedite.
                GroundCommandHandler.EndRouteExpedite(aircraft);
                return Ok(CommandDescriber.DescribeNatural(hsResume)) with
                {
                    PilotReadback = releasesIntoQueuedFollow
                        ? null
                        : GroundCommandHandler.RouteContinuationReadback(
                            aircraft,
                            aircraft.Ground.AssignedTaxiRoute,
                            holdShort.HoldShort,
                            new GroundCommandHandler.ContinuationClearance(
                                CanonicalCommandType.Resume,
                                GroundCommandHandler.RunwaysNamed(hsResume.CrossRunways, hsResume.HoldShorts),
                                false,
                                ctx.ActiveRunways
                            ),
                            groundLayout
                        ),
                };
            }

            // Helicopter commands
            case AirTaxiCommand atxi:
                return GroundCommandHandler.TryAirTaxi(aircraft, atxi.DestinationToken, groundLayout);
            case LandCommand land:
                return GroundCommandHandler.TryLand(aircraft, land, groundLayout);

            case ClearedTakeoffPresentCommand ctopp:
            {
                CommandResult ctoppResult = DepartureClearanceHandler.TryClearedTakeoffPresent(ctopp, aircraft, groundLayout, ctx.ValidateDctFixes);
                // A hover clearance authorises no climb: the vertical liftoff's hover altitude stays the target, so nothing
                // is resolved from the SID's TDLS defaults.
                if (ctopp.Departure is PresentPositionHoverDeparture)
                {
                    return ctoppResult;
                }

                return WithDepartureAltitudeStored(ctoppResult, aircraft, ctx, ctopp.AssignedAltitude, isTakeoffClearance: true);
            }

            // Ground commands
            case PushbackCommand push:
                return GroundCommandHandler.TryPushback(aircraft, push, groundLayout, ctx.ListAircraft, ctx.ActiveRunways);
            case PushbackPastCommand pushPast:
                return GroundCommandHandler.TryPushbackPast(aircraft, pushPast, groundLayout, ctx.ListAircraft, ctx.ActiveRunways);
            case PushbackMultiCommand pushMulti:
                return GroundCommandHandler.TryPushbackMulti(aircraft, pushMulti, groundLayout, ctx.ListAircraft, ctx.ActiveRunways);
            case TaxiCommand taxi:
                return GroundCommandHandler.TryTaxi(aircraft, taxi, groundLayout, WithCrossingsGivenAhead(taxiDispatch, aircraft, ctx));
            case TaxiAutoCommand autoTaxi:
                return GroundCommandHandler.TryTaxiAuto(aircraft, autoTaxi, groundLayout, WithCrossingsGivenAhead(taxiDispatch, aircraft, ctx));
            case ReRouteTaxiCommand reRoute:
                return GroundCommandHandler.TryReRouteTaxi(aircraft, reRoute, groundLayout, WithCrossingsGivenAhead(taxiDispatch, aircraft, ctx));
            case HoldPositionCommand:
                return GroundCommandHandler.TryHoldPosition(aircraft, ctx.ActiveRunways);
            // Bare RES to an aircraft rolling free on a taxi route — not held, not stalled by the ground conflict detector —
            // pre-clears the next hold short ahead when it is a taxiway or spot bar. A held or stalled aircraft keeps the
            // release below, and so does one with no active route ("Aircraft is not held"). The route is the one the aircraft
            // drives: a FOLLOWG follower's follow or clearing route, never the assigned route FOLLOWG leaves stale.
            case ResumeCommand { CrossRunways.Count: 0, HoldShorts.Count: 0 }
                when (currentPhase is not HoldingShortPhase)
                    && aircraft.IsOnGround
                    && !aircraft.Ground.IsImmobile
                    && !GroundCommandHandler.IsDetectorStalled(aircraft)
                    && (FollowingPhase.DrivenRouteOf(aircraft) is { IsComplete: false } preClearRoute):
                // A pre-clearance while rolling releases nothing from a stop, so a route expedite keeps running (YAAT-658 ruling).
                return GroundCommandHandler.TryPreClearNextTaxiwayHoldShort(aircraft, preClearRoute, groundLayout, ctx.ActiveRunways);
            case ResumeCommand groundResume when currentPhase is not HoldingShortPhase:
            {
                // A rolling follower's RES of hold shorts alone, runways or taxiways, is those hold shorts: it has nothing held to resume.
                if (GroundCommandHandler.TryRollingFollowerHoldShorts(aircraft, groundResume, groundLayout, ctx.ActiveRunways) is { } asHoldShort)
                {
                    return asHoldShort;
                }

                CommandResult applied = GroundCommandHandler.TryApplyRouteCrossingsAndHoldShorts(
                    aircraft,
                    groundLayout,
                    groundResume.CrossRunways,
                    groundResume.HoldShorts,
                    ctx.ActiveRunways
                );
                if (!applied.Success)
                {
                    return applied;
                }
                CommandResult resumeResult = GroundCommandHandler.TryResumeTaxi(aircraft);
                if (!resumeResult.Success)
                {
                    return resumeResult;
                }
                GroundCommandHandler.ApplyFollowerHoldShorts(aircraft, groundLayout, groundResume.HoldShorts, ctx.ActiveRunways);
                return Ok(CommandDescriber.DescribeNatural(groundResume));
            }
            case CrossRunwayCommand cross:
                return ApplyCrossNamingRunways(cross, aircraft, ctx, taxiDispatch);
            case HoldShortCommand hs:
                return HoldShortNowAndLater(aircraft, hs, groundLayout, ctx);
            case AssignRunwayCommand assignRwy:
                return GroundCommandHandler.TryAssignRunway(aircraft, assignRwy.RunwayId);
            case FollowGroundCommand followG:
                return GroundCommandHandler.TryFollow(aircraft, followG, groundLayout, ctx.FindAircraft, ctx.ListAircraft, ctx.ActiveRunways);
            case GiveWayCommand gw:
                return GroundCommandHandler.TryGiveWay(aircraft, gw.TargetCallsign);
            case ExitLeftCommand el:
                return GroundCommandHandler.TryExitCommand(
                    aircraft,
                    new ExitPreference { Side = ExitSide.Left, Taxiway = el.Taxiway },
                    el.NoDelete,
                    el.Expedite,
                    groundLayout
                );
            case ExitRightCommand er:
                return GroundCommandHandler.TryExitCommand(
                    aircraft,
                    new ExitPreference { Side = ExitSide.Right, Taxiway = er.Taxiway },
                    er.NoDelete,
                    er.Expedite,
                    groundLayout
                );
            case ExitTaxiwayCommand et:
                return GroundCommandHandler.TryExitCommand(
                    aircraft,
                    new ExitPreference { Taxiway = et.Taxiway },
                    et.NoDelete,
                    et.Expedite,
                    groundLayout
                );

            // BREAK while a HOLD or GIVEWAY keeps the aircraft waiting on its stand: spent on the hold, it arms no conflict break.
            case BreakConflictCommand when GroundCommandHandler.BreakRefusedWhileHeldOnStand(aircraft, ctx.ListAircraft) is { } breakRefusal:
                return breakRefusal;
            case BreakConflictCommand:
                return GroundCommandHandler.TryBreakConflict(aircraft);
            case ClearRunwayCommand:
                return GroundCommandHandler.TryClearRunway(aircraft, groundLayout, ctx.ActiveRunways);
            case GoCommand:
                return GroundCommandHandler.TryGo(aircraft);

            // TAXIALL is dispatched at the engine level, not per-aircraft
            case TaxiAllCommand:
                return new CommandResult(false, "TAXIALL must be dispatched at the engine level");

            default:
                return null;
        }
    }
}

internal static partial class CommandDispatcherTowerCommandsLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The takeoff clearance \"{Message}\" does not name the VCOA; its limit is appended at the end"
    )]
    internal static partial void TheTakeoffClearanceDoesNotName(this ILogger logger, string message);
}
