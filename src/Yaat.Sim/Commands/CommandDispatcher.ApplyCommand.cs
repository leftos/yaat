using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>Applies a single command to an aircraft through the per-verb command switch, once any phase gate has let it through.</summary>
public static partial class CommandDispatcher
{
    private static CommandResult ApplyCommandCore(ParsedCommand command, AircraftState aircraft, DispatchContext ctx)
    {
        Random rng = ctx.Rng;
        bool validateDctFixes = ctx.ValidateDctFixes;

        switch (command)
        {
            // --- Heading ---
            case FlyHeadingCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyHeading(cmd, aircraft), aircraft);
            case TurnLeftCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyTurnLeft(cmd, aircraft), aircraft);
            case TurnRightCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyTurnRight(cmd, aircraft), aircraft);
            case LeftTurnCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyLeftTurn(cmd, aircraft), aircraft);
            case RightTurnCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyRightTurn(cmd, aircraft), aircraft);
            case FlyPresentHeadingCommand:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyFlyPresentHeading(aircraft), aircraft);
            case ForceHeadingCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyForceHeading(cmd, aircraft), aircraft);

            // --- Altitude ---
            case ClimbMaintainCommand cmd:
                return NavigationCommandHandler.CancelEarlierCrossingAltitudes(
                    FlightCommandHandler.ApplyClimbMaintain(cmd, aircraft, ctx.GroundLayout),
                    aircraft,
                    ctx.TransmissionId
                );
            case DescendMaintainCommand cmd:
                return NavigationCommandHandler.CancelEarlierCrossingAltitudes(
                    FlightCommandHandler.ApplyDescendMaintain(cmd, aircraft, ctx.GroundLayout),
                    aircraft,
                    ctx.TransmissionId
                );
            case MaintainPresentAltitudeCommand:
                return NavigationCommandHandler.CancelEarlierCrossingAltitudes(
                    FlightCommandHandler.ApplyMaintainPresentAltitude(aircraft, ctx.GroundLayout),
                    aircraft,
                    ctx.TransmissionId
                );
            case ForceAltitudeCommand cmd:
                return FlightCommandHandler.ApplyForceAltitude(cmd, aircraft);

            // --- Speed ---
            case SpeedCommand cmd:
                return FlightCommandHandler.ApplySpeed(cmd, aircraft, ctx);
            case ResumeNormalSpeedCommand:
                return FlightCommandHandler.ApplyResumeNormalSpeed(aircraft, ctx);
            case ResumePublishedSpeedCommand:
                return FlightCommandHandler.ApplyResumePublishedSpeed(aircraft, ctx);
            case ReduceToFinalApproachSpeedCommand:
                return FlightCommandHandler.ApplyReduceToFinalApproachSpeed(aircraft, ctx);
            case DeleteSpeedRestrictionsCommand:
                return FlightCommandHandler.ApplyDeleteSpeedRestrictions(aircraft, ctx);
            case ExpediteCommand cmd:
                return FlightCommandHandler.ApplyExpedite(cmd, aircraft, ctx.GroundLayout);
            case NormalRateCommand:
                return FlightCommandHandler.ApplyNormalRate(aircraft);
            case MachCommand cmd:
                return FlightCommandHandler.ApplyMach(cmd, aircraft, ctx);
            case SpeedMaxCommand:
                return FlightCommandHandler.ApplySpeedMax(aircraft, ctx);
            case ForceSpeedCommand cmd:
                return FlightCommandHandler.ApplyForceSpeed(cmd, aircraft, ctx);
            case ForceFinalApproachSpeedCommand:
                return FlightCommandHandler.ApplyForceFinalApproachSpeed(aircraft, ctx);

            // --- Squawk ---
            case SquawkCommand cmd:
                return FlightCommandHandler.ApplySquawk(cmd, aircraft);
            case SquawkResetCommand:
                return FlightCommandHandler.ApplySquawkReset(aircraft);
            case SquawkVfrCommand:
                return FlightCommandHandler.ApplySquawkVfr(aircraft);
            case SquawkNormalCommand:
                return FlightCommandHandler.ApplySquawkNormal(aircraft);
            case SquawkStandbyCommand:
                return FlightCommandHandler.ApplySquawkStandby(aircraft);
            case IdentCommand:
                return FlightCommandHandler.ApplyIdent(aircraft);
            case RandomSquawkCommand:
                return FlightCommandHandler.ApplyRandomSquawk(aircraft, rng);

            // --- Direct-to ---
            // Every direct-to shape is checked in one place: each of the seven has its own handler,
            // and a guard added to only some of them is the kind of half-wiring that reads as
            // working. AP/1B routes are one-way and reversals are prohibited.
            case ParsedCommand
                when DirectToFixes(command) is { } directFixes
                    && FlightCommandHandler.RejectBackwardsMilitaryRouteDirect(directFixes, aircraft) is { } rejection:
                return rejection;

            case DirectToCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyDirectTo(cmd, aircraft, validateDctFixes), aircraft);
            case ForceDirectToCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyForceDirectTo(cmd, aircraft), aircraft);
            case ProceedOnCourseCommand:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyOnCourse(aircraft), aircraft);
            case ConstrainedForceDirectToCommand cmd:
                return EndingPublishedSpeedFloor(FlightCommandHandler.ApplyConstrainedForceDirectTo(cmd, aircraft, ctx), aircraft);
            case AppendDirectToCommand cmd:
                return FlightCommandHandler.ApplyAppendDirectTo(cmd, aircraft, validateDctFixes);
            case AppendForceDirectToCommand cmd:
                return FlightCommandHandler.ApplyAppendForceDirectTo(cmd, aircraft);
            case TurnLeftDirectToCommand cmd:
                return EndingPublishedSpeedFloor(
                    FlightCommandHandler.ApplyTurnDirectTo(cmd.Fixes, aircraft, validateDctFixes, TurnDirection.Left, cmd.TypedFixCount),
                    aircraft
                );
            case TurnRightDirectToCommand cmd:
                return EndingPublishedSpeedFloor(
                    FlightCommandHandler.ApplyTurnDirectTo(cmd.Fixes, aircraft, validateDctFixes, TurnDirection.Right, cmd.TypedFixCount),
                    aircraft
                );

            // --- Warp ---
            case WarpCommand cmd:
                return FlightCommandHandler.ApplyWarp(cmd, aircraft);
            case WarpGroundCommand cmd:
                return FlightCommandHandler.ApplyWarpGround(cmd, aircraft, ctx.GroundLayout);

            // --- Turn rate ---
            case SetTurnRateCommand cmd:
                return FlightCommandHandler.ApplySetTurnRate(cmd, aircraft);
            case ClearTurnRateCommand:
                return FlightCommandHandler.ApplyClearTurnRate(aircraft);

            // --- Misc ---
            case DeleteCommand:
                aircraft.Ground.PendingAutoDelete = true;
                return Ok($"{aircraft.Callsign} marked for delete");
            case CancelAutoDeleteCommand:
            {
                int removed = RemoveQueuedDeleteBlocks(aircraft);
                aircraft.Ground.AutoDeleteExempt = true;
                aircraft.Ground.NoDeleteRequested = true;
                aircraft.Ground.PendingAutoDelete = false;
                string msg =
                    removed > 0
                        ? $"Auto-delete cancelled ({removed} pending {(removed == 1 ? "block" : "blocks")} cleared); aircraft will remain on the scope"
                        : "Auto-delete cancelled; aircraft will remain on the scope";
                return Ok(msg);
            }
            case WaitCommand cmd:
                return Ok($"Wait {cmd.Seconds} seconds");
            case WaitDistanceCommand cmd:
                return Ok($"Wait {cmd.DistanceNm} nm");
            case SayCommand sayCmd:
                return SayAnswer(aircraft, ctx, "Say", sayCmd.Text);
            case ReportCommand reportCmd:
                return NavigationCommandHandler.DispatchReport(reportCmd, aircraft, ctx);
            case SaySpeedCommand:
                return SayAnswer(aircraft, ctx, "SaySpeed", PilotSayBuilder.BuildSpeed(aircraft));
            case SayMachCommand:
                return SayAnswer(aircraft, ctx, "SayMach", PilotSayBuilder.BuildMach(aircraft));
            case SayAltitudeCommand:
            {
                string altitudeAnswer = PilotSayBuilder.BuildAltitude(aircraft);
                if (ctx.SoloTrainingMode)
                {
                    // Solo queues the answer on the frequency, so it follows the readback of the commands before it.
                    PilotResponder.QueueSoloPilotReadback(aircraft, altitudeAnswer, PilotResponder.SourceSayReadback);
                    return Ok("");
                }

                return SayAnswer(aircraft, ctx, "SayAltitude", altitudeAnswer);
            }
            case SayHeadingCommand:
                return SayAnswer(aircraft, ctx, "SayHeading", PilotSayBuilder.BuildHeading(aircraft));
            case SayPositionCommand:
                return SayAnswer(aircraft, ctx, "SayPosition", PilotSayBuilder.BuildPosition(aircraft));
            case SayExitFixEstimateCommand:
                return SayAnswer(aircraft, ctx, "SayExitFixEstimate", PilotSayBuilder.BuildExitFixEstimate(aircraft, ctx.SessionNowUtc));
            case SayExpectedApproachCommand:
                return SayAnswer(aircraft, ctx, "SayExpectedApproach", PilotSayBuilder.BuildExpectedApproach(aircraft));

            // --- Contact / Frequency change (M10.1.4) ---
            case ContactCommand contactCmd:
                return ContactCommandHandler.HandleContact(contactCmd, aircraft, ctx);
            case MonitorCommand monitorCmd:
                return ContactCommandHandler.HandleMonitor(monitorCmd, aircraft, ctx);
            case FrequencyChangeApprovedCommand:
                return ContactCommandHandler.HandleFrequencyChangeApproved(aircraft, ctx);
            case ClearedBravoAirspaceCommand:
                ImplicitBravoClearance.GrantExplicit(aircraft, Data.Airspace.AirspaceDatabase.Default);
                return Ok("Cleared through Bravo airspace");
            case RemainOutsideBravoCommand rmob:
                return Ok(
                    ImplicitBravoClearance.ApplyRemainOutside(
                        aircraft,
                        rmob.Minutes,
                        Data.Airspace.AirspaceDatabase.Default,
                        ctx.ScenarioElapsedSeconds
                    )
                );
            case AcknowledgePilotContactCommand:
                aircraft.HasControllerAcknowledgedInitialContact = true;
                return Ok("Radio contact acknowledged");
            case SayAgainCommand sayAgain:
                return PilotRepeat.HandleSayAgain(sayAgain, aircraft, ctx);

            // --- Navigation commands ---
            case JoinRadialOutboundCommand cmd:
                return EndingPublishedSpeedFloor(NavigationCommandHandler.DispatchJrado(cmd, aircraft), aircraft);
            case JoinRadialInboundCommand cmd:
                return EndingPublishedSpeedFloor(NavigationCommandHandler.DispatchJradi(cmd, aircraft), aircraft);
            case DepartFixCommand cmd:
                return EndingPublishedSpeedFloor(NavigationCommandHandler.DispatchDepartFix(cmd, aircraft), aircraft);
            case CrossFixCommand cmd:
                return NavigationCommandHandler.DispatchCrossFix(cmd, aircraft, ctx);
            case ClimbViaCommand cmd:
                return CancellingWaitingSpeeds(NavigationCommandHandler.DispatchClimbVia(cmd, aircraft, ctx), cmd, aircraft, ctx);
            case DescendViaCommand cmd:
                return CancellingWaitingSpeeds(NavigationCommandHandler.DispatchDescendVia(cmd, aircraft, ctx.TransmissionId), cmd, aircraft, ctx);
            case DescendViaExceptSpeedCommand cmd:
                return NavigationCommandHandler.DispatchDescendViaExceptSpeed(cmd, aircraft, ctx);

            // RWY assigns the arrival/departure runway, which is a route decision rather than a surface one, so it
            // must apply with no phase active too — the tower switch has the same arm for the phase path.
            // TryAssignRunway creates the PhaseList itself when there is none.
            case AssignRunwayCommand assignRwy:
                return GroundCommandHandler.TryAssignRunway(aircraft, assignRwy.RunwayId);

            case ExpectApproachCommand eapp when ApproachIds.TryParseVisual(eapp.ApproachId, out string? visualRunwayId):
                return ApproachCommandHandler.TryExpectVisualApproach(visualRunwayId, eapp.AirportCode, aircraft);

            case ExpectApproachCommand eapp:
            {
                ApproachCommandHandler.ResolvedApproach eappResolved = ApproachCommandHandler.ResolveApproach(
                    eapp.ApproachId,
                    eapp.AirportCode,
                    aircraft
                );
                if (!eappResolved.Success)
                {
                    return new CommandResult(false, eappResolved.Error);
                }
                (CifpApproachProcedure? eappProc, RunwayInfo? eappRunway, string _) = eappResolved;
                aircraft.Approach.Expected = eappProc.ApproachId;
                // Telling a pilot to expect "ILS 30" implies the arrival runway is 30. Set
                // DestinationRunway so the active STAR can load its runway transition (and
                // anything else that keys off the assigned runway) without a separate RWY.
                aircraft.Procedure.SetDestinationRunway(eappRunway.Designator, fromStar: false);
                // If a STAR is already active, extend the live NavigationRoute with the
                // runway transition for the new runway — otherwise the published vector
                // segment off the STAR's final fix never enters the route until CAPP.
                NavigationCommandHandler.ExtendActiveStarWithRunwayTransition(aircraft, eappRunway.Designator, eapp);
                return Ok(ApproachCommandHandler.ExpectApproachRsp(eapp.ApproachId, eappProc));
            }

            case ListApproachesCommand cmd:
                return NavigationCommandHandler.DispatchListApproaches(cmd, aircraft);
            case JoinStarCommand cmd:
                return NavigationCommandHandler.DispatchJarr(cmd, aircraft);
            case JoinAirwayCommand cmd:
                return EndingPublishedSpeedFloor(NavigationCommandHandler.DispatchJawy(cmd, aircraft), aircraft);
            case ClearedIntoMilitaryRouteCommand cmd:
                return MilitaryRouteCommandHandler.DispatchClearedInto(cmd, aircraft, ctx);
            case MaintainMilitaryRouteAltitudesCommand:
                return MilitaryRouteCommandHandler.DispatchMaintainRouteAltitudes(aircraft);
            case ClearedOutOfMilitaryRouteCommand cmd:
                return MilitaryRouteCommandHandler.DispatchClearedOutOf(cmd, aircraft);
            case ClearedToConductRefuelingCommand cmd:
                return MilitaryRouteCommandHandler.DispatchClearedToConductRefueling(cmd, aircraft);
            case HoldingPatternCommand cmd:
                return NavigationCommandHandler.DispatchHoldingPattern(cmd, aircraft, ctx);
            case JoinFinalApproachCourseCommand cmd:
                return NavigationCommandHandler.DispatchJfac(cmd, aircraft);

            // --- Approach commands ---
            // A bare CAPP after EAPP VIS{rwy} clears that visual, as CVA {rwy} would; its visual readback replaces the
            // CAPP clause the controller issued, since a visual is no instrument approach to read back as "cleared approach".
            case ClearedApproachCommand bareCapp when BareCappAsVisual(bareCapp, aircraft) is { } bareVisual:
                return AsCappReadback(
                    ApplyApproachClearance(aircraft, ctx, () => ApproachCommandHandler.TryClearedVisualApproach(bareVisual, aircraft, ctx))
                );
            case ClearedApproachCommand cmd:
                return ApplyApproachClearance(aircraft, ctx, () => ApproachCommandHandler.TryClearedApproach(cmd, aircraft, ctx.TransmissionId));
            case JoinApproachCommand or ClearedApproachStraightInCommand or JoinApproachStraightInCommand:
                return ApplyApproachClearance(aircraft, ctx, () => ApproachCommandHandler.TryJoinApproach(command, aircraft, ctx.TransmissionId));
            case PositionTurnAltitudeClearanceCommand cmd:
                return ApplyApproachClearance(aircraft, ctx, () => ApproachCommandHandler.TryPtac(cmd, aircraft));
            case ClearedVisualApproachCommand cmd:
                return ApplyApproachClearance(aircraft, ctx, () => ApproachCommandHandler.TryClearedVisualApproach(cmd, aircraft, ctx));
            case ReportFieldInSightCommand:
                return NavigationCommandHandler.DispatchReportFieldInSight(aircraft, ctx);
            case ReportFieldAdvisoryCommand cmd:
                return NavigationCommandHandler.DispatchReportFieldAdvisory(cmd, aircraft, ctx);
            case ReportFieldInSightForcedCommand:
                return NavigationCommandHandler.DispatchReportFieldInSightForced(aircraft, ctx);
            case ReportTrafficInSightCommand cmd:
                return NavigationCommandHandler.DispatchReportTrafficInSight(aircraft, cmd.TargetCallsign, ctx);
            case ReportTrafficAdvisoryCommand cmd:
                return NavigationCommandHandler.DispatchReportTrafficAdvisory(cmd, aircraft, ctx);
            case ReportTrafficRelativeCommand cmd:
                return NavigationCommandHandler.DispatchReportTrafficRelative(cmd, aircraft, ctx);
            case ReportTrafficPatternCommand cmd:
                return NavigationCommandHandler.DispatchReportTrafficPattern(cmd, aircraft, ctx);
            case ReportTrafficLandmarkCommand cmd:
                return NavigationCommandHandler.DispatchReportTrafficLandmark(cmd, aircraft, ctx);
            case ReportTrafficInSightForcedCommand cmd:
                return NavigationCommandHandler.DispatchReportTrafficInSightForced(aircraft, cmd.TargetCallsign, ctx);
            case SafetyAlertCommand cmd:
                return NavigationCommandHandler.DispatchSafetyAlert(cmd, aircraft, ctx);
            case WakeAdvisoryCommand:
                return Ok("Caution wake turbulence");

            // --- Pattern entry commands ---
            case EnterLeftDownwindCommand cmd:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Left,
                        EntryLeg = PatternEntryLeg.Downwind,
                        RunwayId = cmd.RunwayId,
                        RunwayAirport = NamedAirport(aircraft, ctx),
                        AtOrAboveFt = cmd.AtOrAboveFt,
                        FinalDistanceNm = null,
                        DownwindWidthNm = cmd.DownwindWidthNm,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterRightDownwindCommand cmd:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Right,
                        EntryLeg = PatternEntryLeg.Downwind,
                        RunwayId = cmd.RunwayId,
                        RunwayAirport = NamedAirport(aircraft, ctx),
                        AtOrAboveFt = cmd.AtOrAboveFt,
                        FinalDistanceNm = null,
                        DownwindWidthNm = cmd.DownwindWidthNm,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterLeftCrosswindCommand cmd:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Left,
                        EntryLeg = PatternEntryLeg.Crosswind,
                        RunwayId = cmd.RunwayId,
                        RunwayAirport = NamedAirport(aircraft, ctx),
                        AtOrAboveFt = cmd.AtOrAboveFt,
                        FinalDistanceNm = null,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterRightCrosswindCommand cmd:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Right,
                        EntryLeg = PatternEntryLeg.Crosswind,
                        RunwayId = cmd.RunwayId,
                        RunwayAirport = NamedAirport(aircraft, ctx),
                        AtOrAboveFt = cmd.AtOrAboveFt,
                        FinalDistanceNm = null,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterLeftBaseCommand cmd:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Left,
                        EntryLeg = PatternEntryLeg.Base,
                        RunwayId = cmd.RunwayId,
                        RunwayAirport = NamedAirport(aircraft, ctx),
                        AtOrAboveFt = cmd.AtOrAboveFt,
                        FinalDistanceNm = cmd.FinalDistanceNm,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterRightBaseCommand cmd:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        RequestedDirection = PatternDirection.Right,
                        EntryLeg = PatternEntryLeg.Base,
                        RunwayId = cmd.RunwayId,
                        RunwayAirport = NamedAirport(aircraft, ctx),
                        AtOrAboveFt = cmd.AtOrAboveFt,
                        FinalDistanceNm = cmd.FinalDistanceNm,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case EnterFinalCommand cmd:
                return PatternCommandHandler.TryEnterPattern(
                    aircraft,
                    new EnterPatternRequest
                    {
                        // EF has no L/R in its verb — let TryEnterPattern infer from runway (28R parallel to 28L → Right, single runway → Left).
                        RequestedDirection = null,
                        EntryLeg = PatternEntryLeg.Final,
                        RunwayId = cmd.RunwayId,
                        RunwayAirport = NamedAirport(aircraft, ctx),
                        AtOrAboveFt = cmd.AtOrAboveFt,
                        FinalDistanceNm = null,
                        ActiveRunways = ctx.ActiveRunways,
                        WarnRunwayCrossing = true,
                        GroundLayout = ctx.GroundLayout,
                    }
                );
            case PatternSizeCommand cmd:
                return PatternCommandHandler.TrySetPatternSize(
                    aircraft,
                    cmd.SizeNm,
                    ctx.ActiveRunways,
                    ctx.SoloTrainingMode,
                    ctx.RpoShowPilotSpeech,
                    ctx.GroundLayout
                );
            case Plan270Command:
                return PatternCommandHandler.TryPlan270(aircraft);

            // Helicopter commands. The dispatch context carries the resolved layout (the aircraft's cached
            // one, else the engine's resolution from its flight plan / airport) — an airborne spawn has no
            // cached layout, and the phase-active arm already uses the resolved one.
            case ClearedTakeoffPresentCommand ctopp:
                return DepartureClearanceHandler.TryClearedTakeoffPresent(ctopp, aircraft, ctx.GroundLayout, validateDctFixes);
            case AirTaxiCommand atxi:
                return GroundCommandHandler.TryAirTaxi(aircraft, atxi.DestinationToken, ctx.GroundLayout);
            case LandCommand land:
                return GroundCommandHandler.TryLand(aircraft, land, ctx.GroundLayout);

            // Hold commands (orbit/hover)
            case HoldPresentPosition360Command hpp:
                return PatternCommandHandler.TryHoldPresentPosition(aircraft, hpp.Direction);
            case HoldPresentPositionHoverCommand:
                return PatternCommandHandler.TryHoldPresentPosition(aircraft, null);
            case HoldAtFixOrbitCommand hfix:
                return PatternCommandHandler.TryHoldAtFix(aircraft, hfix.FixName, hfix.Lat, hfix.Lon, hfix.Direction);
            case HoldAtFixHoverCommand hfixH:
                return PatternCommandHandler.TryHoldAtFix(aircraft, hfixH.FixName, hfixH.Lat, hfixH.Lon, null);

            // --- Tower commands (also dispatched via TryApplyTowerCommand in the phase path) ---
            case ClearedToLandCommand ctl:
                return PatternCommandHandler.TryClearedToLand(ctl, aircraft, ctx);
            case ForceLandingCommand:
                return PatternCommandHandler.TryForceLanding(aircraft, ctx);
            case LandAndHoldShortCommand lahso:
                return PatternCommandHandler.TryLandAndHoldShort(lahso, aircraft, ctx.GroundLayout, ctx);
            case CancelLandingClearanceCommand:
                return PatternCommandHandler.TryCancelLandingClearance(aircraft);
            case GoAroundCommand ga:
                return PatternCommandHandler.TryGoAround(ga, aircraft, ctx.GroundLayout);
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
            case MakeLeft360Command:
                return PatternCommandHandler.TryMakeTurn(aircraft, TurnDirection.Left, 360);
            case MakeRight360Command:
                return PatternCommandHandler.TryMakeTurn(aircraft, TurnDirection.Right, 360);
            case MakeLeft270Command:
                return PatternCommandHandler.TryMakeTurn(aircraft, TurnDirection.Left, 270);
            case MakeRight270Command:
                return PatternCommandHandler.TryMakeTurn(aircraft, TurnDirection.Right, 270);

            // Pattern modifiers (also dispatched via TryApplyTowerCommand in the phase path).
            // Present here so they can arm a pending pattern entry when no phase is active yet —
            // e.g. EXT DOWNWIND / SA / MNA issued while ERD sits queued behind DCT VPCOL.
            case ExtendPatternCommand ext:
                return PatternCommandHandler.TryExtendPattern(aircraft, ext.Leg, activeRunways: ctx.ActiveRunways, ctx.GroundLayout);
            case MakeShortApproachCommand:
                return PatternCommandHandler.TryMakeShortApproach(aircraft);
            case MakeNormalApproachCommand:
                return PatternCommandHandler.TryMakeNormalApproach(aircraft);

            // Option clearances (also dispatched via TryApplyTowerCommand in the phase path). Present
            // here for the same reason as the modifiers above: with no phase they must reach their
            // handler so it can pre-issue the clearance against a queued pattern entry. Without these
            // arms they fall to the default NoDispatcherArm rejection instead.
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

            case FollowCommand follow:
                return TryAirborneFollow(aircraft, follow, ctx);
            case KeepTrafficOffWingCommand keep:
                return TryKeepTrafficOffWing(aircraft, keep, ctx);

            // --- Flight plan ---
            // Scenario presets and conditional forms (`AT 5000 APT KOAK`) reach this switch via the
            // queued-block apply path — yaat-server's interactive intercept only covers the bare,
            // unconditioned command. The server's flight-plan change tracker picks the mutation up
            // for CRC/training broadcasts on the next tick.
            case ChangeDestinationCommand dest:
                return ChangeDestination(aircraft, dest, ctx);

            case CancelIfrCommand:
                if (aircraft.FlightPlan.IsVfr)
                {
                    return new CommandResult(false, "Aircraft is already VFR");
                }
                aircraft.FlightPlan.FlightRules = "VFR";
                aircraft.FlightPlan.Altitude = PlannedAltitude.Vfr(null);
                return Ok("IFR cancelled, aircraft is now VFR");

            case UnsupportedCommand cmd:
                return new CommandResult(false, $"Command not yet supported: {cmd.RawText}");

            case SquawkAllCommand
            or SquawkNormalAllCommand
            or SquawkStandbyAllCommand:
                return ApplyChainedGlobal(command, aircraft, ctx);

            case var strip when TrackEngine.IsStripCommand(strip):
                // A strip verb has no effect on the aircraft, so it is queued rather than applied here: the
                // engine's own TickStripDispatches step drains the queue into StripCommandHandler at the end of the
                // second, which is what lets a preset/deferred/triggered strip verb land after the aviation dispatch
                // instead of falling to the no-dispatcher-arm default below.
                aircraft.PendingStripDispatches.Add(new PendingStripDispatch(strip, ctx.IsScenarioScripted));
                return Ok(CommandDescriber.DescribeNatural(strip));

            default:
                // No handler arm for this command in the current context. Keep the command type in the
                // log for bug triage, but give the user a plain, actionable message. The most common
                // trigger is a ground command (TAXI/PUSH/…) sent to an airborne aircraft.
                Log.NoDispatcherArmForOn(command.GetType().Name, CommandDescriber.DescribeNatural(command), aircraft.Callsign);
                string fallbackMessage =
                    CommandDescriber.IsGroundCommand(command) && !aircraft.IsOnGround
                        ? GroundCommandRequiresGroundMessage(command)
                        : $"Unable to {CommandDescriber.DescribeInstruction(command)}";
                return new CommandResult(false, fallbackMessage, NoDispatcherArm: true);
        }
    }

    /// <summary>
    /// Strips every queued block that carries a <see cref="DeleteCommand"/> and returns how many were
    /// removed. Backs <c>NODEL</c>: a pending delete must die whatever armed it — <c>ONHS DEL</c>,
    /// <c>CROSS 28R; DEL</c>, <c>AT FIXIE DEL</c>. Leaving one behind is not a cosmetic miss: when it
    /// eventually fires it raises <see cref="AircraftGroundOps.PendingAutoDelete"/>, which deliberately
    /// bypasses the <see cref="AircraftGroundOps.AutoDeleteExempt"/> flag NODEL just set, so the
    /// aircraft would disappear despite the cancel.
    /// </summary>
    private static int RemoveQueuedDeleteBlocks(AircraftState aircraft)
    {
        CommandQueue queue = aircraft.Queue;
        var removed = new List<CommandBlock>();

        for (int i = queue.Blocks.Count - 1; i >= 0; i--)
        {
            if (!queue.Blocks[i].HasDeleteCommand)
            {
                continue;
            }

            removed.Add(queue.Blocks[i]);
            queue.Blocks.RemoveAt(i);
        }

        return removed.Count;
    }

    /// <summary>
    /// The fixes a direct-to style command routes to, or null when the command is not one.
    /// Every shape that sends an aircraft direct to a fix belongs here, so a single guard covers
    /// all of them.
    /// </summary>
    private static List<ResolvedFix>? DirectToFixes(ParsedCommand command) =>
        command switch
        {
            DirectToCommand c => c.Fixes,
            ForceDirectToCommand c => c.Fixes,
            ConstrainedForceDirectToCommand c => c.Fixes,
            AppendDirectToCommand c => c.Fixes,
            AppendForceDirectToCommand c => c.Fixes,
            TurnLeftDirectToCommand c => c.Fixes,
            TurnRightDirectToCommand c => c.Fixes,
            _ => null,
        };

    /// <summary>
    /// Whether <paramref name="cmd"/> replaces the whole ATC speed assignment, so once it applies it stamps its transmission
    /// on the speed (<see cref="ControlTargets.AssignedSpeedTransmissionId"/>) and a via or approach clearance of that
    /// transmission or an earlier one finds the speed restated with it (7110.65 5-7-1.c) and leaves it standing: a speed or Mach, "maintain
    /// maximum forward speed", or "reduce to final approach speed". A crossing speed (a CFIX or constrained direct-to carrying
    /// one, or "DVIA SPD n FIX") restates only its own fix's restriction, which the fix's speed stamp keeps, so the
    /// clearance still cancels the speed assigned before it (7110.65 5-7-1.c, d).
    /// </summary>
    private static bool AssignsSpeed(ParsedCommand cmd) =>
        cmd
            is SpeedCommand
                or ForceSpeedCommand
                or ForceFinalApproachSpeedCommand
                or MachCommand
                or SpeedMaxCommand
                or ReduceToFinalApproachSpeedCommand;

    private static CommandResult WithRejectedCommand(CommandResult result, ParsedCommand command)
    {
        if (result.Success || result.RejectedCommandType is not null || command is UnsupportedCommand)
        {
            return result;
        }

        if (result.NoDispatcherArm)
        {
            return result;
        }

        return result with
        {
            RejectedCommandType = CommandDescriber.ToCanonicalType(command),
        };
    }

    /// <summary>
    /// Warns and levels off when an aircraft is vectored off a procedure (SID/STAR)
    /// without an altitude assignment in the same block. Handles two cases:
    /// 1. Procedure fully cleared (heading/DCT off-procedure without altitude)
    /// 2. Procedure preserved but its published altitudes no longer in force (DCT on-procedure without altitude/DVIA/CVIA)
    /// </summary>
    private static void CheckVectoringWarning(AircraftState aircraft, List<ParsedCommand> commands, bool hadProcedure, bool hadProcedureAltitudes)
    {
        if (!hadProcedure)
        {
            return;
        }

        // PTAC always assigns an altitude (explicit or PA), so it counts as an altitude assignment here
        // An OC keeps the assigned altitude (an OC that ends a climb via with no vector assigns the via's top), so with one
        // in force it vectors nothing off a procedure altitude
        bool hasAltCmd =
            commands.Any(c =>
                c is ClimbMaintainCommand or DescendMaintainCommand or MaintainPresentAltitudeCommand or PositionTurnAltitudeClearanceCommand
            ) || (commands.Any(c => c is ProceedOnCourseCommand) && (aircraft.Targets.AssignedAltitude is not null));
        bool procedureCleared = aircraft.Procedure.ActiveSidId is null && aircraft.Procedure.ActiveStarId is null;

        // Only a lateral command (a heading or a direct) vectors the aircraft: a CFIX that writes an altitude does not
        bool hasHeadingCmd = commands.Any(c =>
            c
                is FlyHeadingCommand
                    or TurnLeftCommand
                    or TurnRightCommand
                    or LeftTurnCommand
                    or RightTurnCommand
                    or FlyPresentHeadingCommand
                    or DirectToCommand
                    or ForceDirectToCommand
                    or ConstrainedForceDirectToCommand
                    or TurnLeftDirectToCommand
                    or TurnRightDirectToCommand
                    or ProceedOnCourseCommand
        );

        if (procedureCleared)
        {
            if (hasHeadingCmd && !hasAltCmd)
            {
                aircraft.PendingWarnings.Add("Vectored off procedure without an altitude assignment");
                FlightCommandHandler.LevelOff(aircraft);
            }

            return;
        }

        // Procedure preserved (DCT to on-procedure fix) but the published altitudes that were in force no longer are
        // A JARR re-routes onto the procedure and ends a via clearance, so it counts as a lateral command here
        bool hasLateralCmd = hasHeadingCmd || commands.Any(c => c is JoinStarCommand);
        if (hasLateralCmd && hadProcedureAltitudes && !AltitudeRestrictionInForce.ProcedureAltitudesInForce(aircraft))
        {
            bool hasViaCmd = commands.Any(c => c is ClimbViaCommand or DescendViaCommand or DescendViaExceptSpeedCommand);
            if (!hasAltCmd && !hasViaCmd)
            {
                aircraft.PendingWarnings.Add("Vectored off procedure without an altitude assignment");
                FlightCommandHandler.LevelOff(aircraft);
            }
        }
    }

    /// <summary>
    /// Emits a SAY-verb answer tagged with the frequency the pilot is tuned to as it answers
    /// (<see cref="TerminalEntry.FrequencyKey"/>), so a later retune in the same block does not move it.
    /// </summary>
    private static CommandResult SayAnswer(AircraftState aircraft, DispatchContext ctx, string kind, string message)
    {
        ctx.TerminalEmitter?.Invoke(
            new TerminalEntry(kind, aircraft.Callsign, message) { FrequencyKey = SimulationWorld.FrequencyKeyFor(aircraft.TunedPosition) }
        );
        return Ok("");
    }
}

internal static partial class CommandDispatcherApplyCommandLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "No dispatcher arm for {CommandType} ({Description}) on {Callsign}")]
    internal static partial void NoDispatcherArmForOn(this ILogger logger, string commandType, string description, string callsign);
}
