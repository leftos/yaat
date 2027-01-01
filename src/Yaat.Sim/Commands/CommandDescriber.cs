using System.Globalization;
using System.Text;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Data.MilitaryRoutes;
using Yaat.Sim.Phases;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Commands;

public static class CommandDescriber
{
    /// <summary>The ", without delay" a ground expedite adds to its natural description (7110.65 §3-7-2.j).</summary>
    internal const string WithoutDelaySuffix = ", without delay";

    public static CanonicalCommandType ToCanonicalType(ParsedCommand command)
    {
        return command switch
        {
            FlyHeadingCommand => CanonicalCommandType.FlyHeading,
            TurnLeftCommand => CanonicalCommandType.TurnLeft,
            TurnRightCommand => CanonicalCommandType.TurnRight,
            LeftTurnCommand => CanonicalCommandType.RelativeLeft,
            RightTurnCommand => CanonicalCommandType.RelativeRight,
            FlyPresentHeadingCommand => CanonicalCommandType.FlyPresentHeading,
            ClimbMaintainCommand => CanonicalCommandType.ClimbMaintain,
            DescendMaintainCommand => CanonicalCommandType.DescendMaintain,
            MaintainPresentAltitudeCommand => CanonicalCommandType.PresentAltitude,
            SpeedCommand cmd => cmd.Force ? CanonicalCommandType.ForceSpeedFinal : CanonicalCommandType.Speed,
            ResumeNormalSpeedCommand => CanonicalCommandType.ResumeNormalSpeed,
            ResumePublishedSpeedCommand => CanonicalCommandType.ResumePublishedSpeed,
            ReduceToFinalApproachSpeedCommand => CanonicalCommandType.ReduceToFinalApproachSpeed,
            DeleteSpeedRestrictionsCommand => CanonicalCommandType.DeleteSpeedRestrictions,
            ExpediteCommand => CanonicalCommandType.Expedite,
            NormalRateCommand => CanonicalCommandType.NormalRate,
            MachCommand => CanonicalCommandType.Mach,
            SpeedMaxCommand => CanonicalCommandType.SpeedMax,
            ForceHeadingCommand => CanonicalCommandType.ForceHeading,
            ForceAltitudeCommand => CanonicalCommandType.ForceAltitude,
            ForceSpeedCommand => CanonicalCommandType.ForceSpeed,
            ForceFinalApproachSpeedCommand => CanonicalCommandType.ForceSpeed,
            WarpCommand => CanonicalCommandType.Warp,
            WarpGroundCommand => CanonicalCommandType.WarpGround,
            DirectToCommand => CanonicalCommandType.DirectTo,
            ForceDirectToCommand => CanonicalCommandType.ForceDirectTo,
            ConstrainedForceDirectToCommand => CanonicalCommandType.ForceDirectTo,
            AppendDirectToCommand => CanonicalCommandType.AppendDirectTo,
            AppendForceDirectToCommand => CanonicalCommandType.AppendForceDirectTo,
            TurnLeftDirectToCommand => CanonicalCommandType.TurnLeftDirectTo,
            TurnRightDirectToCommand => CanonicalCommandType.TurnRightDirectTo,
            ProceedOnCourseCommand => CanonicalCommandType.OnCourse,
            ExpectApproachCommand => CanonicalCommandType.ExpectApproach,
            SquawkCommand => CanonicalCommandType.Squawk,
            SquawkResetCommand => CanonicalCommandType.Squawk,
            SquawkVfrCommand => CanonicalCommandType.SquawkVfr,
            SquawkNormalCommand => CanonicalCommandType.SquawkNormal,
            SquawkStandbyCommand => CanonicalCommandType.SquawkStandby,
            IdentCommand => CanonicalCommandType.Ident,
            RandomSquawkCommand => CanonicalCommandType.RandomSquawk,
            SquawkAllCommand => CanonicalCommandType.SquawkAll,
            SquawkNormalAllCommand => CanonicalCommandType.SquawkNormalAll,
            SquawkStandbyAllCommand => CanonicalCommandType.SquawkStandbyAll,
            LineUpAndWaitCommand => CanonicalCommandType.LineUpAndWait,
            ClearedForTakeoffCommand => CanonicalCommandType.ClearedForTakeoff,
            CancelTakeoffClearanceCommand => CanonicalCommandType.CancelTakeoffClearance,
            ClearedToLandCommand => CanonicalCommandType.ClearedToLand,
            ForceLandingCommand => CanonicalCommandType.ForceLanding,
            LandAndHoldShortCommand => CanonicalCommandType.LandAndHoldShort,
            GoAroundCommand => CanonicalCommandType.GoAround,
            EnterLeftDownwindCommand => CanonicalCommandType.EnterLeftDownwind,
            EnterRightDownwindCommand => CanonicalCommandType.EnterRightDownwind,
            EnterLeftCrosswindCommand => CanonicalCommandType.EnterLeftCrosswind,
            EnterRightCrosswindCommand => CanonicalCommandType.EnterRightCrosswind,
            EnterLeftBaseCommand => CanonicalCommandType.EnterLeftBase,
            EnterRightBaseCommand => CanonicalCommandType.EnterRightBase,
            EnterFinalCommand => CanonicalCommandType.EnterFinal,
            MakeLeftTrafficCommand => CanonicalCommandType.MakeLeftTraffic,
            MakeRightTrafficCommand => CanonicalCommandType.MakeRightTraffic,
            TurnCrosswindCommand => CanonicalCommandType.TurnCrosswind,
            TurnDownwindCommand => CanonicalCommandType.TurnDownwind,
            TurnBaseCommand => CanonicalCommandType.TurnBase,
            ExtendPatternCommand => CanonicalCommandType.ExtendPattern,
            MakeShortApproachCommand => CanonicalCommandType.MakeShortApproach,
            MakeLeft360Command => CanonicalCommandType.MakeLeft360,
            MakeRight360Command => CanonicalCommandType.MakeRight360,
            MakeLeft270Command => CanonicalCommandType.MakeLeft270,
            MakeRight270Command => CanonicalCommandType.MakeRight270,
            PatternSizeCommand => CanonicalCommandType.PatternSize,
            MakeNormalApproachCommand => CanonicalCommandType.MakeNormalApproach,
            Cancel270Command => CanonicalCommandType.Cancel270,
            CancelAltitudeRestrictionCommand => CanonicalCommandType.CancelAltitudeRestriction,
            MakeLeftSTurnsCommand => CanonicalCommandType.MakeLeftSTurns,
            MakeRightSTurnsCommand => CanonicalCommandType.MakeRightSTurns,
            OffsetLeftPatternCommand => CanonicalCommandType.OffsetLeftPattern,
            OffsetRightPatternCommand => CanonicalCommandType.OffsetRightPattern,
            Plan270Command => CanonicalCommandType.Plan270,
            CircleAirportCommand => CanonicalCommandType.CircleAirport,
            TouchAndGoCommand => CanonicalCommandType.TouchAndGo,
            StopAndGoCommand => CanonicalCommandType.StopAndGo,
            LowApproachCommand => CanonicalCommandType.LowApproach,
            ClearedForOptionCommand => CanonicalCommandType.ClearedForOption,
            HoldPresentPosition360Command cmd => cmd.Direction == TurnDirection.Left
                ? CanonicalCommandType.HoldPresentPosition360Left
                : CanonicalCommandType.HoldPresentPosition360Right,
            HoldPresentPositionHoverCommand => CanonicalCommandType.HoldPresentPositionHover,
            HoldAtFixOrbitCommand cmd => cmd.Direction == TurnDirection.Left
                ? CanonicalCommandType.HoldAtFixLeft
                : CanonicalCommandType.HoldAtFixRight,
            HoldAtFixHoverCommand => CanonicalCommandType.HoldAtFixHover,
            AirTaxiCommand => CanonicalCommandType.AirTaxi,
            LandCommand => CanonicalCommandType.Land,
            ClearedTakeoffPresentCommand => CanonicalCommandType.ClearedTakeoffPresent,
            PushbackCommand { Forced: true } => CanonicalCommandType.ForcedPushback,
            PushbackCommand => CanonicalCommandType.Pushback,
            PushbackMultiCommand { Forced: true } => CanonicalCommandType.ForcedPushbackMulti,
            PushbackMultiCommand => CanonicalCommandType.PushbackMulti,
            PushbackPastCommand => CanonicalCommandType.PushbackPast,
            TaxiCommand => CanonicalCommandType.Taxi,
            TaxiAutoCommand => CanonicalCommandType.TaxiAuto,
            ReRouteTaxiCommand => CanonicalCommandType.ReRouteTaxi,
            HoldPositionCommand => CanonicalCommandType.HoldPosition,
            ResumeCommand => CanonicalCommandType.Resume,
            CrossRunwayCommand => CanonicalCommandType.CrossRunway,
            HoldShortCommand => CanonicalCommandType.HoldShort,
            FollowCommand cmd => cmd.Force ? CanonicalCommandType.FollowForce : CanonicalCommandType.Follow,
            FollowGroundCommand => CanonicalCommandType.FollowGround,
            GiveWayCommand => CanonicalCommandType.GiveWay,
            ExitLeftCommand => CanonicalCommandType.ExitLeft,
            ExitRightCommand => CanonicalCommandType.ExitRight,
            ExitTaxiwayCommand => CanonicalCommandType.ExitTaxiway,
            TaxiAllCommand => CanonicalCommandType.TaxiAll,
            BreakConflictCommand => CanonicalCommandType.BreakConflict,
            ClearRunwayCommand => CanonicalCommandType.ClearRunway,
            GoCommand => CanonicalCommandType.Go,
            SayCommand => CanonicalCommandType.Say,
            SaySpeedCommand => CanonicalCommandType.SaySpeed,
            SayMachCommand => CanonicalCommandType.SayMach,
            SayExpectedApproachCommand => CanonicalCommandType.SayExpectedApproach,
            SayAltitudeCommand => CanonicalCommandType.SayAltitude,
            SayHeadingCommand => CanonicalCommandType.SayHeading,
            SayPositionCommand => CanonicalCommandType.SayPosition,
            ClearedApproachCommand cmd => cmd.Force ? CanonicalCommandType.ClearedApproachForce : CanonicalCommandType.ClearedApproach,
            JoinApproachCommand cmd => cmd.Force ? CanonicalCommandType.JoinApproachForce : CanonicalCommandType.JoinApproach,
            ClearedApproachStraightInCommand => CanonicalCommandType.ClearedApproachStraightIn,
            JoinApproachStraightInCommand => CanonicalCommandType.JoinApproachStraightIn,
            JoinFinalApproachCourseCommand => CanonicalCommandType.JoinFinalApproachCourse,
            JoinStarCommand => CanonicalCommandType.JoinStar,
            JoinAirwayCommand => CanonicalCommandType.JoinAirway,
            ClearedIntoMilitaryRouteCommand => CanonicalCommandType.ClearedIntoMilitaryRoute,
            MaintainMilitaryRouteAltitudesCommand => CanonicalCommandType.MaintainMilitaryRouteAltitudes,
            ClearedOutOfMilitaryRouteCommand => CanonicalCommandType.ClearedOutOfMilitaryRoute,
            SayExitFixEstimateCommand => CanonicalCommandType.SayExitFixEstimate,
            ClearedToConductRefuelingCommand => CanonicalCommandType.ClearedToConductRefueling,
            JoinRadialOutboundCommand => CanonicalCommandType.JoinRadialOutbound,
            JoinRadialInboundCommand => CanonicalCommandType.JoinRadialInbound,
            HoldingPatternCommand => CanonicalCommandType.HoldingPattern,
            PositionTurnAltitudeClearanceCommand cmd => cmd.Forced
                ? CanonicalCommandType.PositionTurnAltitudeClearanceForce
                : CanonicalCommandType.PositionTurnAltitudeClearance,
            ClimbViaCommand => CanonicalCommandType.ClimbVia,
            DescendViaCommand => CanonicalCommandType.DescendVia,
            DescendViaExceptSpeedCommand => CanonicalCommandType.DescendViaExceptSpeed,
            CrossFixCommand => CanonicalCommandType.CrossFix,
            DepartFixCommand => CanonicalCommandType.DepartFix,
            ListApproachesCommand => CanonicalCommandType.ListApproaches,
            ClearedVisualApproachCommand cmd => cmd.Force
                ? CanonicalCommandType.ClearedVisualApproachForce
                : CanonicalCommandType.ClearedVisualApproach,
            ReportFieldInSightCommand => CanonicalCommandType.ReportFieldInSight,
            ReportFieldAdvisoryCommand => CanonicalCommandType.ReportFieldInSight,
            ReportFieldInSightForcedCommand => CanonicalCommandType.ReportFieldInSightForced,
            ReportTrafficInSightCommand => CanonicalCommandType.ReportTrafficInSight,
            ReportTrafficAdvisoryCommand => CanonicalCommandType.ReportTrafficInSight,
            ReportTrafficRelativeCommand => CanonicalCommandType.ReportTrafficInSight,
            ReportTrafficPatternCommand => CanonicalCommandType.ReportTrafficInSight,
            ReportTrafficLandmarkCommand => CanonicalCommandType.ReportTrafficInSight,
            ReportTrafficInSightForcedCommand => CanonicalCommandType.ReportTrafficInSightForced,
            ReportCommand => CanonicalCommandType.Report,
            SafetyAlertCommand => CanonicalCommandType.SafetyAlert,
            WakeAdvisoryCommand => CanonicalCommandType.WakeAdvisory,
            WaitCommand => CanonicalCommandType.Wait,
            WaitDistanceCommand => CanonicalCommandType.WaitDistance,
            TimerCommand => CanonicalCommandType.Timer,
            BookmarkCommand => CanonicalCommandType.Bookmark,
            FlagCommand => CanonicalCommandType.Flag,
            DeleteQueuedCommand => CanonicalCommandType.DeleteQueuedCommands,
            ShowQueuedCommand => CanonicalCommandType.ShowQueuedCommands,
            ChangeDestinationCommand => CanonicalCommandType.ChangeDestination,
            CreateFlightPlanCommand cmd => cmd.FlightRules == "VFR"
                ? CanonicalCommandType.CreateVfrFlightPlan
                : CanonicalCommandType.CreateFlightPlan,
            CreateAbbreviatedFlightPlanCommand => CanonicalCommandType.CreateAbbreviatedFlightPlan,
            SetRemarksCommand => CanonicalCommandType.SetRemarks,
            NoteCommand => CanonicalCommandType.Note,
            CancelIfrCommand => CanonicalCommandType.CancelIfr,
            CancelLandingClearanceCommand => CanonicalCommandType.CancelLandingClearance,
            DeleteCommand => CanonicalCommandType.Delete,
            AssumeCommand => CanonicalCommandType.Assume,
            UnassumeCommand => CanonicalCommandType.Unassume,
            CancelAutoDeleteCommand => CanonicalCommandType.CancelAutoDelete,
            PauseCommand => CanonicalCommandType.Pause,
            UnpauseCommand => CanonicalCommandType.Unpause,
            SimRateCommand => CanonicalCommandType.SimRate,
            SetTurnRateCommand => CanonicalCommandType.SetTurnRate,
            ClearTurnRateCommand => CanonicalCommandType.SetTurnRate,
            SpawnNowCommand => CanonicalCommandType.SpawnNow,
            SpawnDelayCommand => CanonicalCommandType.SpawnDelay,
            HoldForReleaseCommand => CanonicalCommandType.HoldForRelease,
            DisarmHoldForReleaseCommand => CanonicalCommandType.DisarmHoldForRelease,
            ReleaseDepartureCommand => CanonicalCommandType.ReleaseDeparture,
            ActiveRunwaysCommand => CanonicalCommandType.ActiveRunways,
            CfrDepartureCommand => CanonicalCommandType.Cfr,
            AddAircraftCommand => CanonicalCommandType.Add,
            AssignRunwayCommand => CanonicalCommandType.AssignRunway,
            ConsolidateCommand cmd => cmd.Full ? CanonicalCommandType.ConsolidateFull : CanonicalCommandType.Consolidate,
            DeconsolidateCommand => CanonicalCommandType.Deconsolidate,
            StripAnnotateCommand => CanonicalCommandType.Annotate,
            StripMoveCommand => CanonicalCommandType.StripMove,
            StripScanCommand => CanonicalCommandType.StripScan,
            StripDeleteCommand => CanonicalCommandType.StripDelete,
            StripOffsetCommand => CanonicalCommandType.StripOffset,
            HalfStripCreateCommand => CanonicalCommandType.HalfStripCreate,
            HalfStripAmendCommand => CanonicalCommandType.HalfStripAmend,
            HalfStripDeleteCommand => CanonicalCommandType.HalfStripDelete,
            HalfStripMoveCommand => CanonicalCommandType.HalfStripMove,
            HalfStripOffsetCommand => CanonicalCommandType.HalfStripOffset,
            HalfStripSlideCommand => CanonicalCommandType.HalfStripSlide,
            SeparatorCreateCommand => CanonicalCommandType.SeparatorCreate,
            SeparatorDeleteCommand => CanonicalCommandType.SeparatorDelete,
            SeparatorEditCommand => CanonicalCommandType.SeparatorEdit,
            SeparatorMoveCommand => CanonicalCommandType.SeparatorMove,
            RackSortCommand => CanonicalCommandType.RackSort,
            BlankCreateCommand => CanonicalCommandType.BlankCreate,
            BlankDeleteCommand => CanonicalCommandType.BlankDelete,
            BlankMoveCommand => CanonicalCommandType.BlankMove,
            TdlsQueueCommand => CanonicalCommandType.TdlsQueue,
            TdlsSendCommand => CanonicalCommandType.TdlsSend,
            TdlsOpsConfigCommand => CanonicalCommandType.TdlsOpsConfig,
            TdlsWilcoCommand => CanonicalCommandType.TdlsWilco,
            TdlsDumpCommand => CanonicalCommandType.TdlsDump,
            Scratchpad1Command => CanonicalCommandType.Scratchpad1,
            Scratchpad2Command => CanonicalCommandType.Scratchpad2,
            AsdexEditCommand asdexEdit => asdexEdit.Field switch
            {
                AsdexEditField.Scratchpad1 => CanonicalCommandType.AsdexScratchpad1,
                AsdexEditField.Scratchpad2 => CanonicalCommandType.AsdexScratchpad2,
                AsdexEditField.Callsign => CanonicalCommandType.AsdexCallsign,
                AsdexEditField.BeaconCode => CanonicalCommandType.AsdexBeaconCode,
                AsdexEditField.Category => CanonicalCommandType.AsdexCategory,
                AsdexEditField.AircraftType => CanonicalCommandType.AsdexAircraftType,
                AsdexEditField.Fix => CanonicalCommandType.AsdexFix,
                _ => throw new InvalidOperationException($"Unhandled AsdexEditField: {asdexEdit.Field}"),
            },
            AsdexVerbCommand asdexVerb => asdexVerb.Verb switch
            {
                AsdexVerb.Tag => CanonicalCommandType.AsdexTagTarget,
                AsdexVerb.Terminate => CanonicalCommandType.AsdexTerminate,
                AsdexVerb.Suspend => CanonicalCommandType.AsdexSuspend,
                AsdexVerb.Unsuspend => CanonicalCommandType.AsdexUnsuspend,
                AsdexVerb.InhibitAlerts => CanonicalCommandType.AsdexInhibitAlerts,
                _ => throw new InvalidOperationException($"Unhandled AsdexVerb: {asdexVerb.Verb}"),
            },
            AsdexEnableAllAlertsCommand => CanonicalCommandType.AsdexEnableAllAlerts,
            TemporaryAltitudeCommand => CanonicalCommandType.TemporaryAltitude,
            CruiseCommand => CanonicalCommandType.Cruise,
            OnHandoffCommand => CanonicalCommandType.OnHandoff,
            // Track commands — routed by RoomEngine before reaching dispatcher, but map correctly
            SetActivePositionCommand => CanonicalCommandType.SetActivePosition,
            TrackAircraftCommand => CanonicalCommandType.TrackAircraft,
            DropTrackCommand => CanonicalCommandType.DropTrack,
            InitiateHandoffCommand => CanonicalCommandType.InitiateHandoff,
            ForceHandoffCommand => CanonicalCommandType.ForceHandoff,
            AcceptHandoffCommand => CanonicalCommandType.AcceptHandoff,
            CancelHandoffCommand => CanonicalCommandType.CancelHandoff,
            ContactCommand => CanonicalCommandType.Contact,
            MonitorCommand => CanonicalCommandType.Monitor,
            FrequencyChangeApprovedCommand => CanonicalCommandType.FrequencyChangeApproved,
            ClearedBravoAirspaceCommand => CanonicalCommandType.ClearedBravoAirspace,
            RemainOutsideBravoCommand => CanonicalCommandType.RemainOutsideBravo,
            AcknowledgePilotContactCommand => CanonicalCommandType.AcknowledgePilotContact,
            SayAgainCommand => CanonicalCommandType.SayAgain,
            SayAgainUnaddressedCommand => CanonicalCommandType.SayAgainUnaddressed,
            SayStandByUnaddressedCommand => CanonicalCommandType.SayStandByUnaddressed,
            AcceptAllHandoffsCommand => CanonicalCommandType.AcceptAllHandoffs,
            InitiateHandoffAllCommand => CanonicalCommandType.InitiateHandoffAll,
            PointOutCommand => CanonicalCommandType.PointOut,
            AcknowledgeCommand => CanonicalCommandType.Acknowledge,
            RejectPointoutCommand => CanonicalCommandType.RejectPointout,
            RetractPointoutCommand => CanonicalCommandType.RetractPointout,
            ConvertPointoutCommand => CanonicalCommandType.ConvertPointout,
            ForceQuicklookCommand => CanonicalCommandType.ForceQuicklook,
            ForceQuicklookClearCommand => CanonicalCommandType.ForceQuicklookClear,
            AcknowledgeConflictAlertCommand => CanonicalCommandType.AcknowledgeConflictAlert,
            InhibitConflictAlertCommand => CanonicalCommandType.InhibitConflictAlert,
            SuppressConflictAlertCommand => CanonicalCommandType.SuppressConflictAlert,
            InhibitDuplicateBeaconCommand => CanonicalCommandType.InhibitDuplicateBeacon,
            PilotReportedAltitudeCommand => CanonicalCommandType.PilotReportedAltitude,
            LeaderDirectionCommand => CanonicalCommandType.LeaderDirection,
            JRingCommand => CanonicalCommandType.JRing,
            ConeCommand => CanonicalCommandType.Cone,
            GhostTrackCommand => CanonicalCommandType.GhostTrack,
            RepositionToLocationCommand => CanonicalCommandType.RepositionToLocation,
            RepositionMoveCommand => CanonicalCommandType.RepositionMove,
            // Coordination commands — routed by RoomEngine before reaching dispatcher
            CoordinationReleaseCommand => CanonicalCommandType.CoordinationRelease,
            CoordinationHoldCommand => CanonicalCommandType.CoordinationHold,
            CoordinationRecallCommand => CanonicalCommandType.CoordinationRecall,
            CoordinationAcknowledgeCommand => CanonicalCommandType.CoordinationAcknowledge,
            CoordinationAutoAckCommand => CanonicalCommandType.CoordinationAutoAck,
            CoordinationDeleteCommand => CanonicalCommandType.CoordinationDelete,
            CoordinationReorderCommand => CanonicalCommandType.CoordinationReorder,
            CoordinationModifyCommand => CanonicalCommandType.CoordinationModify,
            UnsupportedCommand => throw new InvalidOperationException("UnsupportedCommand must be handled before calling ToCanonicalType"),
            _ => throw new InvalidOperationException($"Unhandled ParsedCommand type: {command.GetType().Name}"),
        };
    }

    internal static CommandDimension GetDimension(TrackedCommandType type)
    {
        return type switch
        {
            TrackedCommandType.Heading => CommandDimension.Lateral,
            TrackedCommandType.Navigation => CommandDimension.Lateral,
            TrackedCommandType.Established => CommandDimension.Lateral,
            TrackedCommandType.Altitude => CommandDimension.Vertical,
            TrackedCommandType.Speed => CommandDimension.Speed,
            TrackedCommandType.Immediate => CommandDimension.None,
            TrackedCommandType.Wait => CommandDimension.None,
            _ => CommandDimension.None,
        };
    }

    /// <summary>
    /// The dimensions a command occupies while it is still *queued* — which incoming commands displace it before it
    /// has fired. Deliberately not the same question as <see cref="GetCommandDimension"/>, which reports what a
    /// command seizes once it *does* fire: a pattern entry or an approach clearance takes all three axes at that point
    /// (so issuing one clears the whole queue), but while it waits its turn it is only a lateral plan. A fresh vector
    /// or DCT replaces that plan and must cancel it; an altitude or speed assignment issued on the way to the fix must
    /// leave it alone.
    /// </summary>
    internal static CommandDimension GetQueuedCommandDimension(ParsedCommand command)
    {
        // Two verbs carry a dimension that depends on which optional argument was given, so no per-verb
        // table value can describe them. EXP <alt> assigns an altitude; bare EXP is only a rate modifier.
        // CrossFix annotates the route rather than replacing it — DispatchCrossFix stamps the restriction on
        // a fix already on the route and appends it otherwise, leaving every other fix in place — so it is
        // vertical (plus speed when one was given), never lateral. A chain of crossing restrictions must not
        // cancel the lateral work the aircraft is flying toward.
        switch (command)
        {
            case ExpediteCommand expedite:
                return expedite.Altitude is not null ? CommandDimension.Vertical : CommandDimension.None;
            case CrossFixCommand crossFix:
                return CommandDimension.Vertical | (crossFix.Speed is not null ? CommandDimension.Speed : CommandDimension.None);
            case UnsupportedCommand:
                return CommandDimension.None;
        }

        // Everything else declares its queued dimension in the registry, which the compiler forces every
        // command to fill in. A verb missing from the registry is a completeness bug (CommandRegistry.All
        // covers every CanonicalCommandType and a test enforces it), so fail loudly rather than defaulting
        // to None — silently occupying no axis is the defect this table exists to remove.
        CommandDefinition? definition = CommandRegistry.Get(ToCanonicalType(command));
        return definition?.QueuedDimension
            ?? throw new InvalidOperationException(
                $"No CommandRegistry definition for {command.GetType().Name} — every command must declare a QueuedDimension"
            );
    }

    /// <summary>
    /// The pattern entries that hand the aircraft a whole circuit (lead-in, then the legs through to landing) via
    /// <c>PatternCommandHandler.TryEnterPattern</c>. MLT/MRT are excluded: they only set the traffic direction for a
    /// runway and build no circuit of their own.
    /// </summary>
    internal static bool IsPatternEntryCommand(ParsedCommand command)
    {
        return command
            is EnterLeftDownwindCommand
                or EnterRightDownwindCommand
                or EnterLeftCrosswindCommand
                or EnterRightCrosswindCommand
                or EnterLeftBaseCommand
                or EnterRightBaseCommand
                or EnterFinalCommand;
    }

    /// <summary>
    /// The axes a command seizes when it fires. Every verb declares its own in the registry
    /// (<see cref="CommandDefinition.FiredDimension"/>); the four instance-sensitive shapes — a takeoff clearance
    /// (CTO/CTOPP) naming a departure or altitude, CrossFix carrying a speed, and EXP carrying an altitude — are
    /// decided here, because what they seize depends on the clearance text they carry rather than on the verb.
    /// </summary>
    internal static CommandDimension GetCommandDimension(ParsedCommand command)
    {
        return command switch
        {
            // A takeoff clearance is a runway authorization — "RUNWAY (number), CLEARED FOR TAKEOFF"
            // (7110.65 §3-9-10.a) — not the route or altitude amendment of §4-2-5, so it takes the surface plan
            // plus only the axes its own text assigns and everything else survives it (the helper carries the rule:
            // §5-8-2.a requires the initial heading be assigned BEFORE departure, so a bare CTO that claimed Lateral
            // would delete the very departure turn it was issued behind; §5-7-1.d leaves the assigned speed standing).
            // LUAW positions an aircraft on the runway (§3-9-4.a), CTOC cancels the takeoff clearance (§3-9-11) and
            // GO releases a stopped departure into its takeoff roll — the surface plan alone, which their registry
            // rows declare.
            ClearedForTakeoffCommand cto => TakeoffClearanceDimension(cto.Departure, cto.AssignedAltitude),
            ClearedTakeoffPresentCommand ctopp => TakeoffClearanceDimension(ctopp.Departure, ctopp.AssignedAltitude),
            // CrossFix annotates the route rather than replacing it: DispatchCrossFix stamps the restriction on the fix
            // if it is already on the route and appends it if it is not, leaving every other fix and restriction in
            // place. So it is not lateral — a chain of crossing restrictions must not cancel the lateral work the
            // aircraft is flying toward (a queued DCT, or an approach clearance waiting at one of the crossing
            // fixes). It assigns an altitude always and a speed only when one was given.
            CrossFixCommand crossFix => CommandDimension.Vertical | (crossFix.Speed is not null ? CommandDimension.Speed : CommandDimension.None),
            // Expedite carries its axis in the text too: EXP <alt> assigns an altitude, while bare EXP is only a rate
            // modifier and claims none (the queued side carries the same rule).
            ExpediteCommand expedite => expedite.Altitude is not null ? CommandDimension.Vertical : CommandDimension.None,
            // An unsupported command is never dispatched, so it claims no axis — the answer the queued side gives too.
            UnsupportedCommand => CommandDimension.None,
            _ => DeclaredFiredDimension(command),
        };
    }

    /// <summary>
    /// The fired dimension the command's registry row declares. A verb missing from the registry is a completeness bug
    /// (<c>CommandRegistry.All</c> covers every <c>CanonicalCommandType</c> and a test enforces it), so fail loudly
    /// rather than defaulting to <see cref="CommandDimension.None"/> — claiming no axis when it fires is the defect
    /// this table exists to remove.
    /// </summary>
    private static CommandDimension DeclaredFiredDimension(ParsedCommand command)
    {
        CommandDefinition? definition = CommandRegistry.Get(ToCanonicalType(command));
        return definition?.FiredDimension
            ?? throw new InvalidOperationException(
                $"No CommandRegistry definition for {command.GetType().Name} — every command must declare a FiredDimension"
            );
    }

    /// <summary>
    /// The axes a CTO/CTOPP seizes: the surface plan, plus <see cref="CommandDimension.Lateral"/> when the
    /// clearance names a departure other than <see cref="DefaultDeparture"/> — runway heading
    /// (<see cref="RunwayHeadingDeparture"/>, the "FLY RUNWAY HEADING" of 7110.65 §5-8-2.a), a heading, a
    /// relative turn, on course, direct to a fix, closed traffic, or a pattern exit — plus
    /// <see cref="CommandDimension.Vertical"/> when it carries an altitude. So a pre-armed
    /// <c>AT 2000 TL 270</c> is superseded by <c>CTO RH; …</c>, whose initial heading is the last clearance
    /// on the lateral axis (the queue-clear warning names the lost block), and survives a bare <c>CTO</c>.
    /// The two circuit departures — <see cref="ClosedTrafficDeparture"/> and
    /// <see cref="PatternExitDeparture"/>, which <c>DepartureClearanceHandler.IsCircuitDeparture</c> pairs —
    /// are vertical as well: each drops the pending <c>InitialClimbPhase</c> and appends a circuit flown at
    /// the pattern altitude (AIM 4-3-3). A <see cref="PresentPositionHoverDeparture"/>, which a bare CTOPP
    /// parses to, is vertical WITHOUT lateral: the hover height is an assigned altitude and the helicopter
    /// is given no track at all.
    /// </summary>
    private static CommandDimension TakeoffClearanceDimension(DepartureInstruction departure, int? assignedAltitude)
    {
        CommandDimension lateral = departure is DefaultDeparture or PresentPositionHoverDeparture ? CommandDimension.None : CommandDimension.Lateral;
        CommandDimension vertical =
            (assignedAltitude is not null) || departure is ClosedTrafficDeparture or PatternExitDeparture or PresentPositionHoverDeparture
                ? CommandDimension.Vertical
                : CommandDimension.None;

        return CommandDimension.Ground | lateral | vertical;
    }

    /// <summary>
    /// The axes an unconditional transmission claims when it is issued: those of every unconditional block. A conditional
    /// block later in the same transmission is additive, as a conditional transmission is (#181), and takes no axis until it
    /// fires; an unconditional block after it still claims its axes at issue, although it runs only once that trigger has.
    /// </summary>
    internal static CommandDimension GetUnconditionalDimensions(CompoundCommand compound)
    {
        CommandDimension dims = CommandDimension.None;
        foreach (ParsedBlock block in compound.Blocks.Where(b => b.Condition is null))
        {
            foreach (ParsedCommand cmd in block.Commands)
            {
                dims |= GetCommandDimension(cmd);
            }
        }

        return dims;
    }

    /// <summary>True when an unconditional block of <paramref name="compound"/> carries a reset (WARP, WARPG, DEL).</summary>
    internal static bool IsResetCompound(CompoundCommand compound) =>
        compound
            .Blocks.Where(b => b.Condition is null)
            .SelectMany(b => b.Commands)
            .Any(c => c is not UnsupportedCommand && (CommandRegistry.Get(ToCanonicalType(c))?.IsReset == true));

    /// <summary>
    /// The axes a pending WAIT / BEHIND payload holds while it waits: those its commands would occupy queued
    /// (<see cref="GetQueuedCommandDimension"/>), not those they seize when they fire. So "WAIT 120 CAPP I28R" survives a
    /// "SPD 180" exactly as "AT 2000 CAPP I28R" does. The one judgement of a deferral's axes, on every path that cancels one.
    /// </summary>
    internal static CommandDimension GetQueuedCompoundDimensions(CompoundCommand compound)
    {
        CommandDimension dims = CommandDimension.None;
        foreach (ParsedCommand cmd in compound.Blocks.SelectMany(b => b.Commands))
        {
            dims |= GetQueuedCommandDimension(cmd);
        }

        return dims;
    }

    internal static CommandDimension GetCompoundDimensions(CompoundCommand compound)
    {
        CommandDimension dims = CommandDimension.None;
        foreach (ParsedBlock block in compound.Blocks)
        {
            foreach (ParsedCommand cmd in block.Commands)
            {
                dims |= GetCommandDimension(cmd);
            }
        }

        return dims;
    }

    /// <summary>
    /// True for a command whose handler installs a phase that does not complete on its own under
    /// controller-issued use — HoldingPatternCommand → HoldingPatternPhase (HOLDP always sets
    /// MaxCircuits = null; the self-completing MaxCircuits=1 HILPT is installed by CAPP/JAPP, not
    /// this command), the HPP*/HFIX* family → VfrHoldPhase, FollowCommand → VfrFollowPhase (exits
    /// only on lead-landed/lead-lost — warning conservatively is fine). Untriggered blocks chained
    /// behind one of these stall until the hold/follow ends, so dispatch warns
    /// (<c>CommandDispatcher.WarnIndefiniteHoldChain</c>). Deliberately NOT listed:
    /// FollowGroundCommand — FollowingPhase self-completes on both exits (runway hold-short, lead
    /// departed) into an IsIdleAwaitingCommands phase where chained blocks fire, so
    /// "FOLLOWG X; CROSS 28R" is a working idiom, not a stall; and ClearedToConductRefuelingCommand —
    /// only its anchor case never completes, and anchor-vs-track needs a military-route lookup
    /// unavailable here (a false positive would mis-warn; a false negative only skips a courtesy).
    /// </summary>
    internal static bool InstallsIndefiniteHoldPhase(ParsedCommand command) =>
        command
            is HoldingPatternCommand
                or HoldPresentPosition360Command
                or HoldPresentPositionHoverCommand
                or HoldAtFixOrbitCommand
                or HoldAtFixHoverCommand
                or FollowCommand;

    internal static TrackedCommandType ClassifyCommand(ParsedCommand command)
    {
        return command switch
        {
            FlyHeadingCommand => TrackedCommandType.Heading,
            TurnLeftCommand => TrackedCommandType.Heading,
            TurnRightCommand => TrackedCommandType.Heading,
            LeftTurnCommand => TrackedCommandType.Heading,
            RightTurnCommand => TrackedCommandType.Heading,
            FlyPresentHeadingCommand => TrackedCommandType.Heading,
            ClimbMaintainCommand => TrackedCommandType.Altitude,
            DescendMaintainCommand => TrackedCommandType.Altitude,
            MaintainPresentAltitudeCommand => TrackedCommandType.Altitude,
            SpeedCommand => TrackedCommandType.Speed,
            ResumeNormalSpeedCommand => TrackedCommandType.Speed,
            ResumePublishedSpeedCommand => TrackedCommandType.Speed,
            ReduceToFinalApproachSpeedCommand => TrackedCommandType.Speed,
            DeleteSpeedRestrictionsCommand => TrackedCommandType.Speed,
            // EXP <alt> assigns an altitude, so it occupies the vertical axis exactly like
            // CM/DM. Bare EXP is only a rate modifier and stays dimensionless.
            ExpediteCommand { Altitude: not null } => TrackedCommandType.Altitude,
            ExpediteCommand => TrackedCommandType.Immediate,
            NormalRateCommand => TrackedCommandType.Immediate,
            MachCommand => TrackedCommandType.Speed,
            SpeedMaxCommand => TrackedCommandType.Speed,
            ForceHeadingCommand => TrackedCommandType.Immediate,
            ForceAltitudeCommand => TrackedCommandType.Immediate,
            ForceSpeedCommand => TrackedCommandType.Immediate,
            ForceFinalApproachSpeedCommand => TrackedCommandType.Immediate,
            WarpCommand => TrackedCommandType.Immediate,
            WarpGroundCommand => TrackedCommandType.Immediate,
            SetTurnRateCommand => TrackedCommandType.Immediate,
            ClearTurnRateCommand => TrackedCommandType.Immediate,
            DirectToCommand => TrackedCommandType.Navigation,
            ForceDirectToCommand => TrackedCommandType.Navigation,
            ConstrainedForceDirectToCommand => TrackedCommandType.Navigation,
            AppendDirectToCommand => TrackedCommandType.Navigation,
            AppendForceDirectToCommand => TrackedCommandType.Navigation,
            TurnLeftDirectToCommand => TrackedCommandType.Navigation,
            TurnRightDirectToCommand => TrackedCommandType.Navigation,
            ProceedOnCourseCommand => TrackedCommandType.Navigation,
            ExpectApproachCommand => TrackedCommandType.Immediate,
            WaitCommand => TrackedCommandType.Wait,
            WaitDistanceCommand => TrackedCommandType.Wait,
            ClearedApproachCommand => TrackedCommandType.Immediate,
            JoinApproachCommand => TrackedCommandType.Immediate,
            ClearedApproachStraightInCommand => TrackedCommandType.Immediate,
            JoinApproachStraightInCommand => TrackedCommandType.Immediate,
            JoinFinalApproachCourseCommand => TrackedCommandType.Immediate,
            JoinStarCommand => TrackedCommandType.Navigation,
            JoinAirwayCommand => TrackedCommandType.Navigation,
            ClearedIntoMilitaryRouteCommand => TrackedCommandType.Navigation,
            MaintainMilitaryRouteAltitudesCommand => TrackedCommandType.Altitude,
            ClearedOutOfMilitaryRouteCommand => TrackedCommandType.Navigation,
            SayExitFixEstimateCommand => TrackedCommandType.Immediate,
            ClearedToConductRefuelingCommand => TrackedCommandType.Navigation,
            JoinRadialOutboundCommand => TrackedCommandType.Navigation,
            JoinRadialInboundCommand => TrackedCommandType.Navigation,
            HoldingPatternCommand => TrackedCommandType.Navigation,
            PositionTurnAltitudeClearanceCommand => TrackedCommandType.Immediate,
            ClimbViaCommand => TrackedCommandType.Altitude,
            DescendViaCommand => TrackedCommandType.Altitude,
            DescendViaExceptSpeedCommand => TrackedCommandType.Altitude,
            CrossFixCommand => TrackedCommandType.Navigation,
            DepartFixCommand => TrackedCommandType.Navigation,
            ListApproachesCommand => TrackedCommandType.Immediate,
            ClearedVisualApproachCommand => TrackedCommandType.Immediate,
            ReportFieldInSightCommand => TrackedCommandType.Immediate,
            ReportFieldAdvisoryCommand => TrackedCommandType.Immediate,
            ReportFieldInSightForcedCommand => TrackedCommandType.Immediate,
            ReportTrafficInSightCommand => TrackedCommandType.Immediate,
            ReportTrafficAdvisoryCommand => TrackedCommandType.Immediate,
            ReportTrafficRelativeCommand => TrackedCommandType.Immediate,
            ReportTrafficPatternCommand => TrackedCommandType.Immediate,
            ReportTrafficLandmarkCommand => TrackedCommandType.Immediate,
            ReportTrafficInSightForcedCommand => TrackedCommandType.Immediate,
            ReportCommand => TrackedCommandType.Immediate,
            SafetyAlertCommand => TrackedCommandType.Immediate,
            WakeAdvisoryCommand => TrackedCommandType.Immediate,
            DeleteQueuedCommand => TrackedCommandType.Immediate,
            ShowQueuedCommand => TrackedCommandType.Immediate,
            _ => TrackedCommandType.Immediate,
        };
    }

    /// <summary>
    /// The fix at which <paramref name="command"/> is finished: the last fix the controller typed for a direct, or a CFIX's fix. Null
    /// for every other command, which is finished by the rule of its <see cref="ClassifyCommand"/> type alone.
    /// </summary>
    internal static string? CompletionFixOf(ParsedCommand command) =>
        command switch
        {
            CrossFixCommand cross => cross.FixName,
            ConstrainedForceDirectToCommand { Fixes: [.., var last] } => last.Name,
            _ => LastTypedFixOf(command),
        };

    /// <summary>The last typed fix of a direct the filed route's remainder may follow; null for any other command.</summary>
    private static string? LastTypedFixOf(ParsedCommand command)
    {
        (List<ResolvedFix> fixes, int typed) = command switch
        {
            DirectToCommand d => (d.Fixes, d.TypedFixCount),
            ForceDirectToCommand d => (d.Fixes, d.TypedFixCount),
            TurnLeftDirectToCommand d => (d.Fixes, d.TypedFixCount),
            TurnRightDirectToCommand d => (d.Fixes, d.TypedFixCount),
            AppendDirectToCommand d => (d.Fixes, d.TypedFixCount),
            AppendForceDirectToCommand d => (d.Fixes, d.TypedFixCount),
            _ => ([], 0),
        };
        return fixes.ElementAtOrDefault(typed - 1)?.Name;
    }

    public static string DescribeCommand(ParsedCommand command)
    {
        return command switch
        {
            FlyHeadingCommand cmd => cmd.Cardinal is { } cardinal ? $"FH {cardinal}" : $"FH {cmd.MagneticHeading.Degrees:000}",
            TurnLeftCommand cmd => $"TL {cmd.MagneticHeading.Degrees:000}",
            TurnRightCommand cmd => $"TR {cmd.MagneticHeading.Degrees:000}",
            LeftTurnCommand cmd => $"LT {cmd.Degrees}",
            RightTurnCommand cmd => $"RT {cmd.Degrees}",
            FlyPresentHeadingCommand => "FPH",
            ClimbMaintainCommand cmd => FormatClimbMaintainCanonical(cmd),
            DescendMaintainCommand cmd => $"DM {AltitudeResolver.FormatFeetToken(cmd.Altitude)}",
            MaintainPresentAltitudeCommand => "PA",
            SpeedCommand cmd => FormatSpeedCanonical(cmd),
            ResumeNormalSpeedCommand => "RNS",
            ResumePublishedSpeedCommand => "RPS",
            ReduceToFinalApproachSpeedCommand => "RFAS",
            DeleteSpeedRestrictionsCommand => "DSR",
            ExpediteCommand exp => exp.Altitude is { } expAltitude ? $"EXP {AltitudeResolver.FormatHundredsToken(expAltitude)}" : "EXP",
            NormalRateCommand => "NORM",
            MachCommand mach => $"MACH {mach.MachNumber:F2}",
            SpeedMaxCommand => "SMAX",
            ForceHeadingCommand cmd => $"FHN {cmd.MagneticHeading.Degrees:000}",
            ForceAltitudeCommand cmd => $"CMN {AltitudeResolver.FormatFeetToken(cmd.Altitude)}",
            ForceSpeedCommand cmd => $"SPDN {cmd.Speed}",
            ForceFinalApproachSpeedCommand => "SPDN RFAS",
            SetTurnRateCommand cmd => $"TRATE {cmd.DegreesPerSecond}",
            ClearTurnRateCommand => "TRATE",
            WarpCommand cmd => FormatWarpCanonical(cmd),
            WarpGroundCommand cmd => cmd.NodeId is int nid ? $"WARPG #{nid}"
            : cmd.ParkingName is string p ? $"WARPG @{p}"
            : $"WARPG {cmd.Taxiway1} {cmd.Taxiway2}",
            DirectToCommand cmd => $"DCT {string.Join(" ", cmd.Fixes.Select(f => f.Name))}",
            ForceDirectToCommand cmd => $"DCTF {string.Join(" ", cmd.Fixes.Select(f => f.Name))}",
            ConstrainedForceDirectToCommand cmd => FormatConstrainedDctfCanonical(cmd),
            AppendDirectToCommand cmd => $"ADCT {string.Join(" ", cmd.Fixes.Select(f => f.Name))}",
            AppendForceDirectToCommand cmd => $"ADCTF {string.Join(" ", cmd.Fixes.Select(f => f.Name))}",
            TurnLeftDirectToCommand cmd => $"TLDCT {string.Join(" ", cmd.Fixes.Select(f => f.Name))}",
            TurnRightDirectToCommand cmd => $"TRDCT {string.Join(" ", cmd.Fixes.Select(f => f.Name))}",
            ProceedOnCourseCommand => "OC",
            ExpectApproachCommand cmd => $"EAPP {cmd.ApproachId}{(cmd.AirportCode is not null ? $" {cmd.AirportCode}" : "")}",
            SquawkCommand cmd => $"SQ {cmd.Code:D4}",
            SquawkResetCommand => "SQ",
            SquawkVfrCommand => "SQVFR",
            SquawkNormalCommand => "SQNORM",
            SquawkStandbyCommand => "SQSBY",
            IdentCommand => "IDENT",
            RandomSquawkCommand => "RANDSQ",
            SquawkAllCommand => "SQALL",
            SquawkNormalAllCommand => "SNALL",
            SquawkStandbyAllCommand => "SSALL",
            LineUpAndWaitCommand luaw => $"LUAW{(luaw.Runway is { } named ? $" {named}" : "")}{(luaw.WithoutDelay ? " WD" : "")}",
            ClearedForTakeoffCommand cto => FormatCtoCanonical(cto),
            CancelTakeoffClearanceCommand => "CTOC",
            ClearedToLandCommand cmd => FormatClearedToLandCanonical(cmd),
            ForceLandingCommand => "CLANDF",
            LandAndHoldShortCommand cmd => $"LAHSO {cmd.CrossingRunwayId}",
            CancelLandingClearanceCommand => "CLC",
            GoAroundCommand ga => FormatGaCanonical(ga),
            EnterLeftDownwindCommand eld => DescribePatternBase("ELD", eld.RunwayId, eld.DownwindWidthNm) + FloorToken(eld.AtOrAboveFt),
            EnterRightDownwindCommand erd => DescribePatternBase("ERD", erd.RunwayId, erd.DownwindWidthNm) + FloorToken(erd.AtOrAboveFt),
            EnterLeftCrosswindCommand elc => (elc.RunwayId is not null ? $"ELC {elc.RunwayId}" : "ELC") + FloorToken(elc.AtOrAboveFt),
            EnterRightCrosswindCommand erc => (erc.RunwayId is not null ? $"ERC {erc.RunwayId}" : "ERC") + FloorToken(erc.AtOrAboveFt),
            EnterLeftBaseCommand elb => DescribePatternBase("ELB", elb.RunwayId, elb.FinalDistanceNm) + FloorToken(elb.AtOrAboveFt),
            EnterRightBaseCommand erb => DescribePatternBase("ERB", erb.RunwayId, erb.FinalDistanceNm) + FloorToken(erb.AtOrAboveFt),
            EnterFinalCommand ef => (ef.RunwayId is not null ? $"EF {ef.RunwayId}" : "EF") + FloorToken(ef.AtOrAboveFt),
            MakeLeftTrafficCommand mlt => FormatPatternModifierCanonical("MLT", mlt.RunwayId, mlt.Altitude, mlt.AltitudeText),
            MakeRightTrafficCommand mrt => FormatPatternModifierCanonical("MRT", mrt.RunwayId, mrt.Altitude, mrt.AltitudeText),
            TurnCrosswindCommand => "TC",
            TurnDownwindCommand => "TD",
            TurnBaseCommand => "TB",
            ExtendPatternCommand ext => DescribeExtendPattern(ext),
            MakeShortApproachCommand => "SA",
            MakeLeft360Command => "L360",
            MakeRight360Command => "R360",
            MakeLeft270Command => "L270",
            MakeRight270Command => "R270",
            PatternSizeCommand ps => $"PS {ps.SizeNm:G}",
            MakeNormalApproachCommand => "MNA",
            Cancel270Command => "NO270",
            CancelAltitudeRestrictionCommand => "CNCLALT",
            MakeLeftSTurnsCommand mls => mls.Count != 2 ? $"MLS {mls.Count}" : "MLS",
            MakeRightSTurnsCommand mrs => mrs.Count != 2 ? $"MRS {mrs.Count}" : "MRS",
            OffsetLeftPatternCommand ofl => ofl.OffsetNm is { } nm ? $"OFL {nm:G}" : "OFL",
            OffsetRightPatternCommand ofr => ofr.OffsetNm is { } nm ? $"OFR {nm:G}" : "OFR",
            Plan270Command => "P270",
            CircleAirportCommand => "CA",
            TouchAndGoCommand tg => FormatOptionClearanceCanonical(
                "TG",
                tg.RunwayId,
                tg.TrafficPattern,
                tg.PatternRunwayId,
                tg.PatternAltitude,
                tg.PatternAltitudeText
            ),
            StopAndGoCommand sg => FormatOptionClearanceCanonical(
                "SG",
                null,
                sg.TrafficPattern,
                sg.PatternRunwayId,
                sg.PatternAltitude,
                sg.PatternAltitudeText
            ),
            LowApproachCommand la => FormatOptionClearanceCanonical(
                (la.AtOrAboveAltitudeText ?? ((la.AtOrAboveAltitude is { } feet) ? AltitudeResolver.FormatFeetToken(feet) : null)) is { } atOrAbove
                    ? $"LA {atOrAbove}"
                    : "LA",
                null,
                la.TrafficPattern,
                la.PatternRunwayId,
                la.PatternAltitude,
                la.PatternAltitudeText
            ),
            ClearedForOptionCommand opt => FormatOptionClearanceCanonical(
                "COPT",
                null,
                opt.TrafficPattern,
                opt.PatternRunwayId,
                opt.PatternAltitude,
                opt.PatternAltitudeText
            ),
            HoldPresentPosition360Command cmd => cmd.Direction == TurnDirection.Left ? "HPPL" : "HPPR",
            HoldPresentPositionHoverCommand => "HPP",
            HoldAtFixOrbitCommand cmd => $"HFIX{(cmd.Direction == TurnDirection.Left ? "L" : "R")} {cmd.FixName}",
            HoldAtFixHoverCommand cmd => $"HFIX {cmd.FixName}",
            WaitCommand cmd => $"WAIT {cmd.Seconds}",
            WaitDistanceCommand cmd => $"WAITD {cmd.DistanceNm}",
            AirTaxiCommand atxi => atxi.DestinationToken is { } destination ? $"ATXI {destination}" : "ATXI",
            LandCommand land => land.IsTaxiway ? $"LAND {land.SpotName}"
            : land.IsTaxiSpot ? $"LAND ${land.SpotName}"
            : $"LAND @{land.SpotName}",
            ClearedTakeoffPresentCommand ctopp => FormatCtoppCanonical(ctopp),
            PushbackCommand push => FormatPushCanonical(push),
            PushbackMultiCommand push => FormatPushMultiCanonical(push),
            PushbackPastCommand push => $"PUSHP {push.Taxiway} {push.PastToken} {FormatPushOrientation(push.Facing, push.IsTail)}",
            TaxiCommand taxi => FormatTaxiCanonical(taxi, "TAXI"),
            HoldPositionCommand => "HOLD",
            ResumeCommand resume => FormatResumeCanonical(resume),
            CrossRunwayCommand cross => FormatCrossCanonical(cross),
            HoldShortCommand hs => $"HS {hs.Target}",
            FollowCommand follow => $"{(follow.Force ? "FOLLOWF" : "FOLLOW")} {follow.TargetCallsign}",
            FollowGroundCommand follow => $"FOLLOWG {follow.TargetCallsign}",
            GiveWayCommand gw => $"GIVEWAY {gw.TargetCallsign}",
            ExitLeftCommand el => (el.Taxiway is not null ? $"EL {el.Taxiway}" : "EL") + (el.Expedite ? " EXP" : ""),
            ExitRightCommand er => (er.Taxiway is not null ? $"ER {er.Taxiway}" : "ER") + (er.Expedite ? " EXP" : ""),
            ExitTaxiwayCommand et => $"EXIT {et.Taxiway}" + (et.Expedite ? " EXP" : ""),
            TaxiAllCommand taxiAll => FormatTaxiAllCanonical(taxiAll),
            BreakConflictCommand => "BREAK",
            ClearRunwayCommand => "CLRWY",
            GoCommand => "GO",
            SayCommand say => $"SAY {say.Text}",
            SaySpeedCommand => "SSPD",
            SayMachCommand => "SMACH",
            SayExpectedApproachCommand => "SEAPP",
            SayAltitudeCommand => "SALT",
            SayHeadingCommand => "SHDG",
            SayPositionCommand => "SPOS",
            ContactCommand cmd => cmd.Target is not null ? $"CT {cmd.Target}" : "CT",
            MonitorCommand cmd => cmd.Target is not null ? $"MON {cmd.Target}" : "MON",
            FrequencyChangeApprovedCommand => "FCA",
            ClearedBravoAirspaceCommand => "CLBRV",
            RemainOutsideBravoCommand cmd => cmd.Minutes is { } minutes ? $"RMOB {minutes}" : "RMOB",
            AcknowledgePilotContactCommand cmd => cmd.Reason is null ? "STBY" : $"STBY {cmd.Reason}",
            SayAgainCommand cmd => cmd.CallsignOnly ? "AGAIN CS" : "AGAIN",
            SayAgainUnaddressedCommand cmd => cmd.CallsignOnly ? "AGAINU CS" : "AGAINU",
            SayStandByUnaddressedCommand => "STBYU",
            ClearedApproachCommand cmd => FormatCappCanonical(cmd),
            JoinApproachCommand cmd => $"JAPP {cmd.ApproachId}{(cmd.AirportCode is not null ? $" {cmd.AirportCode}" : "")}",
            ClearedApproachStraightInCommand cmd => $"CAPPSI {cmd.ApproachId}{(cmd.AirportCode is not null ? $" {cmd.AirportCode}" : "")}",
            JoinApproachStraightInCommand cmd => $"JAPPSI {cmd.ApproachId}{(cmd.AirportCode is not null ? $" {cmd.AirportCode}" : "")}",
            JoinFinalApproachCourseCommand cmd => cmd.ApproachId is not null ? $"JFAC {cmd.ApproachId}" : "JFAC",
            JoinStarCommand cmd => "JARR "
                + string.Join(" ", new[] { cmd.StarId, cmd.Transition, cmd.RunwayTransition }.Where(s => !string.IsNullOrEmpty(s))),
            JoinAirwayCommand cmd => $"JAWY {cmd.AirwayId}",
            ClearedIntoMilitaryRouteCommand cmd => DescribeClearedIntoMilitaryRoute(cmd),
            MaintainMilitaryRouteAltitudesCommand => "MTRA",
            ClearedOutOfMilitaryRouteCommand cmd => DescribeClearedOutOfMilitaryRoute(cmd),
            SayExitFixEstimateCommand => "SAYEXIT",
            ClearedToConductRefuelingCommand cmd => cmd.BlockFloorFt is { } floor && cmd.BlockCeilingFt is { } ceiling
                ? $"CAR {cmd.Designator} {AltitudeResolver.FormatFeetToken(floor)} {AltitudeResolver.FormatFeetToken(ceiling)}"
                : $"CAR {cmd.Designator}",
            JoinRadialOutboundCommand cmd => $"JRADO {cmd.FixName}{cmd.Radial:000}",
            JoinRadialInboundCommand cmd => $"JRADI {cmd.FixName}{cmd.Radial:000}",
            HoldingPatternCommand cmd => FormatHoldCanonical(cmd),
            PositionTurnAltitudeClearanceCommand cmd => FormatPtacCanonical(cmd),
            ClimbViaCommand cmd => cmd.Altitude is not null ? $"CVIA {AltitudeResolver.FormatFeetToken(cmd.Altitude.Value)}" : "CVIA",
            DescendViaCommand cmd => cmd.Speed is not null ? $"DVIA SPD {cmd.Speed} {cmd.SpeedFixName}"
            : cmd.Altitude is not null ? $"DVIA {AltitudeResolver.FormatFeetToken(cmd.Altitude.Value)}"
            : "DVIA",
            DescendViaExceptSpeedCommand cmd => FormatDvxmCanonical(cmd),
            CrossFixCommand cmd => FormatCfixCanonical(cmd),
            DepartFixCommand cmd => $"DEPART {cmd.FixName} {cmd.MagneticHeading.ToDisplayInt():000}",
            ListApproachesCommand cmd => cmd.AirportCode is not null ? $"APPS {cmd.AirportCode}" : "APPS",
            ClearedVisualApproachCommand cmd => FormatCvaCanonical(cmd),
            ReportFieldInSightCommand => "RFIS",
            ReportFieldAdvisoryCommand { Details: not null } cmd => $"RFIS {cmd.Details.Clock} {cmd.Details.Miles}",
            ReportFieldAdvisoryCommand => "RFIS",
            ReportFieldInSightForcedCommand => "RFISF",
            ReportTrafficInSightCommand cmd => cmd.TargetCallsign is not null ? $"RTIS {cmd.TargetCallsign}" : "RTIS",
            ReportTrafficAdvisoryCommand { Details: not null } cmd => FormatTrafficAdvisoryCanonical(cmd.Details),
            ReportTrafficAdvisoryCommand => "RTIS",
            ReportTrafficRelativeCommand { Details: not null } cmd => FormatTrafficRelativeCanonical(cmd.Details),
            ReportTrafficRelativeCommand => "RTIS",
            ReportTrafficPatternCommand { Details: not null } cmd => FormatTrafficPatternCanonical(cmd.Details),
            ReportTrafficPatternCommand => "RTIS",
            ReportTrafficLandmarkCommand { Details: not null } cmd => $"RTIS OVER {cmd.Details.FixName} {cmd.Details.AircraftType}",
            ReportTrafficLandmarkCommand => "RTIS",
            ReportTrafficInSightForcedCommand cmd => cmd.TargetCallsign is not null ? $"RTISF {cmd.TargetCallsign}" : "RTISF",
            ReportCommand cmd => FormatReportCanonical(cmd),
            SafetyAlertCommand { Details: not null } cmd => FormatSafetyAlertCanonical(cmd),
            SafetyAlertCommand => "SAFAL",
            WakeAdvisoryCommand => "CWT",
            DeleteQueuedCommand del => del.BlockNumber is not null ? $"DELAT {del.BlockNumber}" : "DELAT",
            DeleteCommand => "DEL",
            AssumeCommand => "ASSUME",
            UnassumeCommand => "UNASSUME",
            CancelAutoDeleteCommand => "NODEL",
            ShowQueuedCommand => "SHOWAT",
            ChangeDestinationCommand cmd => $"APT {cmd.Airport}",
            CreateFlightPlanCommand cmd => FormatCreateFlightPlanCanonical(cmd),
            CreateAbbreviatedFlightPlanCommand cmd => FormatDaCanonical(cmd),
            SetRemarksCommand cmd => $"REMARKS {cmd.Text}",
            NoteCommand cmd => cmd.Text.Length > 0 ? $"NOTE {cmd.Text}" : "NOTE",
            JRingCommand cmd => cmd.Enable ? $"JRING {FormatTpaSize(cmd.Size)}" : "JRING",
            ConeCommand cmd => cmd.Enable ? $"CONE {FormatTpaSize(cmd.Size)}" : "CONE",
            StripMoveCommand cmd => FormatTokenizedCanonical("STRIP", cmd.Tokens),
            StripScanCommand cmd => FormatTokenizedCanonical("SCAN", cmd.Tokens),
            StripDeleteCommand => "STRIPD",
            StripOffsetCommand => "STRIPO",
            HalfStripCreateCommand cmd => FormatHalfStripCreateCanonical(cmd),
            HalfStripAmendCommand cmd => FormatHalfStripMutateCanonical("HSA", cmd.FacilityId, cmd.BayName, cmd.Rack, cmd.Tokens),
            HalfStripDeleteCommand cmd => FormatHalfStripMutateCanonical("HSD", cmd.FacilityId, cmd.BayName, cmd.Rack, cmd.Tokens),
            HalfStripMoveCommand cmd => FormatTokenizedCanonical("HSM", cmd.Tokens),
            HalfStripOffsetCommand cmd => FormatHalfStripOffsetOrSlideCanonical("HSO", cmd.FacilityId, cmd.BayName, cmd.Rack, cmd.LookupKey),
            HalfStripSlideCommand cmd => FormatHalfStripOffsetOrSlideCanonical("HSS", cmd.FacilityId, cmd.BayName, cmd.Rack, cmd.LookupKey),
            SeparatorCreateCommand cmd => FormatSeparatorCreateCanonical(cmd),
            SeparatorDeleteCommand cmd => FormatTokenizedCanonical("SEPD", cmd.Tokens),
            SeparatorEditCommand cmd => FormatTokenizedCanonical("SEPE", cmd.Tokens),
            SeparatorMoveCommand cmd => FormatTokenizedCanonical($"SEPM {cmd.StripId}", cmd.DestTokens),
            RackSortCommand cmd => $"RACKSORT {cmd.FacilityId}/{cmd.BayName}/{cmd.Rack + 1} {(cmd.On ? "ON" : "OFF")}",
            BlankCreateCommand cmd => FormatTokenizedCanonical("BLANK", cmd.Tokens),
            BlankDeleteCommand cmd => FormatTokenizedCanonical("BLANKD", cmd.Tokens),
            BlankMoveCommand cmd => FormatTokenizedCanonical($"BLANKM {cmd.StripId}", cmd.DestTokens),
            TdlsQueueCommand => "TDLSQ",
            TdlsSendCommand cmd => $"TDLSS {string.Join('|', cmd.Fields)}",
            TdlsOpsConfigCommand cmd => $"TDLSOPS {cmd.FacilityId} {cmd.Config}",
            TdlsWilcoCommand => "TDLSW",
            TdlsDumpCommand => "TDLSDUMP",
            // Track operations
            SetActivePositionCommand cmd => $"AS {cmd.TcpCode}",
            TrackAircraftCommand cmd => cmd.TcpCode is not null ? $"TRACK {cmd.TcpCode}" : "TRACK",
            DropTrackCommand => "DROP",
            InitiateHandoffCommand cmd => cmd.TcpCode is not null ? $"HO {cmd.TcpCode}" : "HO",
            ForceHandoffCommand cmd => $"HOF {cmd.TcpCode}",
            AcceptHandoffCommand cmd => cmd.Callsign is not null ? $"ACCEPT {cmd.Callsign}" : "ACCEPT",
            CancelHandoffCommand => "CANCEL",
            AcceptAllHandoffsCommand => "ACCEPTALL",
            InitiateHandoffAllCommand cmd => $"HOALL {cmd.TcpCode}",
            PointOutCommand cmd => cmd.TcpCode is not null ? $"PO {cmd.TcpCode}" : "PO",
            AcknowledgeCommand => "OK",
            RejectPointoutCommand => "PORJ",
            RetractPointoutCommand => "PORT",
            ConvertPointoutCommand => "POHO",
            ForceQuicklookCommand cmd => $"FQL {string.Join(' ', cmd.TcpCodes)}",
            ForceQuicklookClearCommand cmd => $"FQLCLR {cmd.TcpCode}",
            AcknowledgeConflictAlertCommand => "CAACK",
            InhibitConflictAlertCommand => "CAINH",
            SuppressConflictAlertCommand sup => $"CASUP {sup.OtherCallsign}",
            InhibitDuplicateBeaconCommand => "DBINH",
            PilotReportedAltitudeCommand cmd => $"PRA {cmd.AltitudeHundreds}",
            LeaderDirectionCommand cmd => $"LDR {cmd.Direction}",
            GhostTrackCommand cmd => FormatGhostCanonical(cmd),
            RepositionToLocationCommand cmd => $"RPOSLOC {cmd.Callsign} {cmd.Latitude} {cmd.Longitude}",
            RepositionMoveCommand cmd => $"RPOSMOVE {cmd.FromCallsign} {cmd.ToCallsign}",
            OnHandoffCommand => "ONHO",
            // Coordination
            CoordinationReleaseCommand cmd => cmd.ListId is not null ? $"RD {cmd.ListId}" : "RD",
            CoordinationHoldCommand cmd => FormatHoldCanonical(cmd),
            CoordinationRecallCommand cmd => cmd.ListId is not null ? $"RDR {cmd.ListId}" : "RDR",
            CoordinationAcknowledgeCommand cmd => cmd.ListId is not null ? $"RDACK {cmd.ListId}" : "RDACK",
            CoordinationAutoAckCommand cmd => cmd.Enable is null
                ? $"RDAUTO {cmd.ListId}"
                : $"RDAUTO {cmd.ListId} {(cmd.Enable.Value ? "ON" : "OFF")}",
            CoordinationDeleteCommand cmd => cmd.ListId is not null ? $"RDDEL {cmd.ListId}" : "RDDEL",
            CoordinationReorderCommand cmd => cmd.ListId is not null ? $"RDPOS {cmd.ListId} {cmd.Position}" : $"RDPOS {cmd.Position}",
            CoordinationModifyCommand cmd => cmd.ListId is not null ? $"RDTXT /{cmd.ListId} {cmd.Text}" : $"RDTXT {cmd.Text}",
            // Data / ASDE-X
            AssignRunwayCommand cmd => $"RWY {cmd.RunwayId}",
            Scratchpad1Command cmd => cmd.Text.Length > 0 ? $"SP1 {cmd.Text}" : "SP1",
            Scratchpad2Command cmd => cmd.Text.Length > 0 ? $"SP2 {cmd.Text}" : "SP2",
            TemporaryAltitudeCommand cmd => $"TEMPALT {cmd.AltitudeHundreds}",
            CruiseCommand cmd => $"CRUISE {cmd.AltitudeHundreds}",
            StripAnnotateCommand cmd => cmd.Text is not null ? $"ANNOTATE {cmd.Box} {cmd.Text}" : $"ANNOTATE {cmd.Box}",
            AsdexEditCommand cmd => FormatAsdexEditCanonical(cmd),
            AsdexVerbCommand cmd => FormatAsdexVerbCanonical(cmd),
            AsdexEnableAllAlertsCommand => "ASDXALERTS",
            CancelIfrCommand => "CIFR",
            TaxiAutoCommand cmd => FormatTaxiAutoCanonical(cmd),
            ReRouteTaxiCommand cmd => FormatReRouteTaxiCanonical(cmd),
            TimerCommand cmd => FormatTimerCanonical(cmd),
            BookmarkCommand cmd => FormatBookmarkCanonical(cmd),
            FlagCommand cmd => $"FLAG {cmd.Note}",
            // Sim control
            PauseCommand => "PAUSE",
            UnpauseCommand => "UNPAUSE",
            SimRateCommand cmd => $"SIMRATE {cmd.Rate}",
            SpawnNowCommand => "SPAWN",
            SpawnDelayCommand cmd => $"SPAWNDELAY {cmd.Seconds}",
            HoldForReleaseCommand cmd => $"HFR {cmd.Airport}",
            DisarmHoldForReleaseCommand cmd => cmd.IntervalSeconds is int every ? $"HFROFF {cmd.Airport} {every / 60}" : $"HFROFF {cmd.Airport}",
            ReleaseDepartureCommand cmd => cmd.IntervalSeconds is int iv ? $"REL {cmd.Target} {iv / 60}" : $"REL {cmd.Target}",
            ActiveRunwaysCommand cmd => FormatActiveRunwaysCanonical(cmd),
            CfrDepartureCommand cfr => cfr.Action switch
            {
                CfrAction.Clear => "CFR OFF",
                CfrAction.Check => "CFR CHECK",
                _ => cfr.Hhmm is int hhmm ? $"CFR {hhmm:D4}" : "CFR",
            },
            AddAircraftCommand cmd => $"ADD {cmd.Args}",
            ConsolidateCommand cmd => cmd.Full
                ? $"CONS+ {cmd.ReceivingTcpCode} {cmd.SendingTcpCode}"
                : $"CONS {cmd.ReceivingTcpCode} {cmd.SendingTcpCode}",
            DeconsolidateCommand cmd => $"DECON {cmd.TcpCode}",
            UnsupportedCommand cmd => cmd.RawText,
            _ => command.ToString() ?? "?",
        };
    }

    /// <summary>
    /// <c>RDH [listId] [text]</c> is positional, so the held text can only be carried behind an explicit list id; a
    /// hold with text and no list is unreachable from the parser and is rendered by its list-less form. Callers that
    /// hold with text resolve the list first (the CRC entry fills the sender's single channel).
    /// </summary>
    private static string FormatHoldCanonical(CoordinationHoldCommand cmd)
    {
        if (cmd.ListId is null)
        {
            return "RDH";
        }

        return cmd.Text is not null ? $"RDH {cmd.ListId} {cmd.Text}" : $"RDH {cmd.ListId}";
    }

    private static string FormatGhostCanonical(GhostTrackCommand cmd)
    {
        if ((cmd.Latitude is double lat) && (cmd.Longitude is double lon))
        {
            return $"GHOST {cmd.Callsign} {lat} {lon}";
        }

        if (cmd.AirportCode is not null)
        {
            return $"GHOST {cmd.Callsign} {cmd.AirportCode} {cmd.RunwayId}";
        }

        return $"GHOST {cmd.Callsign} {cmd.RunwayId}";
    }

    private static string FormatBookmarkCanonical(BookmarkCommand bookmark) =>
        bookmark.Action switch
        {
            BookmarkAction.Add => string.IsNullOrWhiteSpace(bookmark.Name) ? "BM" : $"BM ADD {bookmark.Name}",
            BookmarkAction.List => "BM LIST",
            BookmarkAction.Rename => string.IsNullOrWhiteSpace(bookmark.Name) ? $"BM REN {bookmark.Id}" : $"BM REN {bookmark.Id} {bookmark.Name}",
            BookmarkAction.Delete => $"BM DEL {bookmark.Id}",
            BookmarkAction.DeleteAll => "BM DEL ALL",
            BookmarkAction.Goto => $"BM GO {bookmark.Id}",
            BookmarkAction.Next => "BM NEXT",
            BookmarkAction.Prev => "BM PREV",
            _ => throw new InvalidOperationException($"Unhandled BookmarkAction: {bookmark.Action}"),
        };

    private static string FormatActiveRunwaysCanonical(ActiveRunwaysCommand cmd) =>
        string.Join(' ', new[] { "ARWY", cmd.AirportId, cmd.RunwayText }.Where(part => !string.IsNullOrEmpty(part)));

    private static string DescribeActiveRunways(ActiveRunwaysCommand cmd)
    {
        string airport = cmd.AirportId ?? "the primary airport";
        return cmd.RunwayText switch
        {
            "" => $"Show active runways at {airport}",
            "NONE" => $"Clear active runways at {airport}",
            _ => $"Active runways at {airport}: {cmd.RunwayText}",
        };
    }

    private static string FormatTimerCanonical(TimerCommand timer)
    {
        if (timer.IsCancel)
        {
            return timer.CancelAll ? "TIMER CANCEL ALL" : $"TIMER CANCEL {timer.CancelId}";
        }

        int seconds = (int)(timer.Seconds ?? 0);
        string duration = $"{seconds / 60}:{seconds % 60:D2}";
        return string.IsNullOrWhiteSpace(timer.Message) ? $"TIMER {duration}" : $"TIMER {duration} {timer.Message}";
    }

    /// <summary>The TAXI canonical of the re-route's typed taxi, under the RTAXI verb, so <c>ParseReRouteTaxi</c> round-trips it.</summary>
    private static string FormatReRouteTaxiCanonical(ReRouteTaxiCommand cmd) => FormatTaxiCanonical(cmd.Route, "RTAXI");

    private static string FormatTaxiAutoCanonical(TaxiAutoCommand cmd)
    {
        string expedite = cmd.Expedite ? " EXP" : "";
        if (cmd.DestinationRunway is not null)
        {
            return $"TAXIAUTO {cmd.DestinationRunway}{expedite}";
        }

        if (cmd.DestinationSpot is not null)
        {
            return $"TAXIAUTO ${cmd.DestinationSpot}{expedite}";
        }

        return cmd.DestinationParking is not null ? $"TAXIAUTO @{cmd.DestinationParking}{expedite}" : $"TAXIAUTO{expedite}";
    }

    private static string FormatAsdexEditCanonical(AsdexEditCommand cmd)
    {
        string verb = cmd.Field switch
        {
            AsdexEditField.Scratchpad1 => "ASDXSP1",
            AsdexEditField.Scratchpad2 => "ASDXSP2",
            AsdexEditField.Callsign => "ASDXCS",
            AsdexEditField.BeaconCode => "ASDXBCN",
            AsdexEditField.Category => "ASDXCAT",
            AsdexEditField.AircraftType => "ASDXTYPE",
            AsdexEditField.Fix => "ASDXFIX",
            _ => throw new InvalidOperationException($"Unhandled AsdexEditField: {cmd.Field}"),
        };
        return string.IsNullOrEmpty(cmd.Text) ? verb : $"{verb} {cmd.Text}";
    }

    private static string FormatAsdexVerbCanonical(AsdexVerbCommand cmd) =>
        cmd.Verb switch
        {
            AsdexVerb.Tag => "ASDXTAG",
            AsdexVerb.Terminate => "ASDXTERM",
            AsdexVerb.Suspend => "ASDXSUSP",
            AsdexVerb.Unsuspend => "ASDXUSUS",
            AsdexVerb.InhibitAlerts => "ASDXINHIB",
            _ => throw new InvalidOperationException($"Unhandled AsdexVerb: {cmd.Verb}"),
        };

    private static string FormatTokenizedCanonical(string verb, IReadOnlyList<string>? tokens)
    {
        IReadOnlyList<string> list = tokens ?? [];
        return list.Count == 0 ? verb : $"{verb} {string.Join(' ', list)}";
    }

    /// <summary>Formats a TPA J-Ring radius / Cone length in nm without a trailing ".0" (e.g. 3, 3.5).</summary>
    private static string FormatTpaSize(double? size) => (size ?? 0.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

    private static string FormatHalfStripOffsetOrSlideCanonical(string verb, string? facilityId, string? bayName, int? rack, string? lookupKey)
    {
        string? baySpec = FormatBaySpec(facilityId, bayName, rack);
        return (baySpec, lookupKey) switch
        {
            (null, null) => verb,
            (not null, null) => $"{verb} {baySpec}",
            (null, not null) => $"{verb} {lookupKey}",
            (not null, not null) => $"{verb} {baySpec} {lookupKey}",
        };
    }

    private static string FormatSeparatorCreateCanonical(SeparatorCreateCommand cmd)
    {
        string style = cmd.Style switch
        {
            SeparatorStyle.Handwritten => "H",
            SeparatorStyle.White => "W",
            SeparatorStyle.Red => "R",
            SeparatorStyle.Green => "G",
            _ => "H",
        };

        IReadOnlyList<string> tokens = cmd.Tokens ?? [];
        return tokens.Count == 0 ? $"SEP {style}" : $"SEP {style} {string.Join(' ', tokens)}";
    }

    private static string FormatHalfStripCreateCanonical(HalfStripCreateCommand cmd)
    {
        string baySpec = FormatBaySpec(cmd.FacilityId, cmd.BayName, cmd.Rack)!;
        IReadOnlyList<string> lines = cmd.Lines ?? [];
        if (lines.Count == 0)
        {
            return $"HSC {baySpec}";
        }

        return $"HSC {baySpec} {string.Join('\\', lines)}";
    }

    /// <summary>
    /// Renders a bay reference back onto the wire as <c>FACILITY/BAY[/rack]</c>.
    /// Rack is stored 0-based and emitted 1-based, matching the parser.
    /// Returns null when the command carried no bay scope.
    /// </summary>
    private static string? FormatBaySpec(string? facilityId, string? bayName, int? rack)
    {
        if (facilityId is null || bayName is null)
        {
            return null;
        }
        return rack is int r ? $"{facilityId}/{bayName}/{r + 1}" : $"{facilityId}/{bayName}";
    }

    private static string FormatHalfStripMutateCanonical(string verb, string? facilityId, string? bayName, int? rack, IReadOnlyList<string>? tokens)
    {
        string? baySpec = FormatBaySpec(facilityId, bayName, rack);
        string? body = (tokens is not null && tokens.Count > 0) ? string.Join('\\', tokens) : null;
        return (baySpec, body) switch
        {
            (null, null) => verb,
            (not null, null) => $"{verb} {baySpec}",
            (null, not null) => $"{verb} {body}",
            (not null, not null) => $"{verb} {baySpec} {body}",
        };
    }

    /// <summary>DVXM's canonical text: "DVXM 250 SUNOL", "DVXM 250", "DVXM M.78 SUNOL".</summary>
    private static string FormatDvxmCanonical(DescendViaExceptSpeedCommand cmd)
    {
        string speed = cmd.Mach is { } mach ? "M" + mach.ToString("F2", CultureInfo.InvariantCulture).TrimStart('0') : $"{cmd.Speed}";
        return cmd.FixName is null ? $"DVXM {speed}" : $"DVXM {speed} {cmd.FixName}";
    }

    /// <summary>
    /// DVXM's natural text, with the fix written as <paramref name="fixText"/>: "Descend via STAR, except maintain 250 knots until
    /// SUNOL", "Descend via STAR, except maintain 250 knots", "Descend via STAR, except maintain Mach 0.78 until SUNOL". With
    /// <paramref name="starId"/>, the RSP, it names the STAR as the readback does: "Descend via the SERFR4 arrival, except
    /// maintain 280 knots until EPICK". The Mach number is in the MACH readback's terminal format ("0.78", "0.8").
    /// </summary>
    internal static string DescribeDvxmNatural(DescendViaExceptSpeedCommand cmd, string? fixText, string? starId)
    {
        string speed = cmd.Mach is { } mach ? $"Mach {mach.ToString("0.##", CultureInfo.InvariantCulture)}" : $"{cmd.Speed} knots";
        string via = starId is null ? "Descend via STAR" : $"Descend via the {starId.ToUpperInvariant()} arrival";
        return fixText is null ? $"{via}, except maintain {speed}" : $"{via}, except maintain {speed} until {fixText}";
    }

    /// <summary>
    /// The command in the imperative form refusal and error text states, where <see cref="DescribeNatural"/>'s readback words
    /// read as a statement ("Proceeding eastbound (heading 090)") or as their opposite ("No speed restrictions"). A command
    /// with no instruction form of its own keeps its natural text.
    /// </summary>
    internal static string DescribeInstruction(ParsedCommand command) =>
        command switch
        {
            FlyHeadingCommand { Cardinal: { } cardinal } cmd =>
                $"Proceed {DirectionWord(cardinal)} (heading {cmd.MagneticHeading.ToDisplayString()})",
            DeleteSpeedRestrictionsCommand => "Delete speed restrictions",
            NormalRateCommand => "Resume normal rate",
            SpeedMaxCommand => "Maintain maximum forward speed",
            GiveWayCommand cmd => $"Give way to {cmd.TargetCallsign}",
            AssignRunwayCommand cmd => $"Assign runway {cmd.RunwayId}",
            _ => DescribeNatural(command),
        };

    internal static string DescribeNatural(ParsedCommand command)
    {
        return command switch
        {
            FlyHeadingCommand cmd => cmd.Cardinal is { } cardinal
                ? $"Proceeding {DirectionWord(cardinal)} (heading {cmd.MagneticHeading.ToDisplayString()})"
                : $"Fly heading {cmd.MagneticHeading.Degrees:000}",
            TurnLeftCommand cmd => $"Turn left heading {cmd.MagneticHeading.Degrees:000}",
            TurnRightCommand cmd => $"Turn right heading {cmd.MagneticHeading.Degrees:000}",
            LeftTurnCommand cmd => $"Turn {cmd.Degrees} degrees left",
            RightTurnCommand cmd => $"Turn {cmd.Degrees} degrees right",
            FlyPresentHeadingCommand => "Fly present heading",
            ClimbMaintainCommand cmd => FormatClimbMaintainNatural(cmd),
            DescendMaintainCommand cmd => $"Descend and maintain {AircraftStatusDescriber.FormatAltitudeCompact(cmd.Altitude)}",
            MaintainPresentAltitudeCommand => "Maintain present altitude",
            SpeedCommand cmd => FormatSpeedNatural(cmd),
            ResumeNormalSpeedCommand => "Resume normal speed",
            ResumePublishedSpeedCommand => "Resume published speed",
            ReduceToFinalApproachSpeedCommand => "Reduce to final approach speed",
            DeleteSpeedRestrictionsCommand => "No speed restrictions",
            // No AircraftState here, so the direction cannot be resolved — keep the slash form
            // rather than guessing, but say "climb/descent to" so it reads as the assignment it is.
            ExpediteCommand exp => exp.Altitude is not null ? $"Expedite climb/descent to {exp.Altitude:N0}" : "Expedite climb/descent",
            NormalRateCommand => "Normal rate",
            MachCommand mach => $"Maintain Mach {mach.MachNumber:F2}",
            SpeedMaxCommand => "Maximum forward speed",
            ForceHeadingCommand cmd => $"Force heading {cmd.MagneticHeading.Degrees:000}",
            ForceAltitudeCommand cmd => $"Force altitude {cmd.Altitude:N0}",
            ForceSpeedCommand cmd => $"Force speed {cmd.Speed}",
            ForceFinalApproachSpeedCommand => "Force final approach speed",
            SetTurnRateCommand cmd => $"Turn rate {cmd.DegreesPerSecond} deg/sec",
            ClearTurnRateCommand => "Turn rate default",
            WarpCommand cmd => FormatWarpNatural(cmd),
            WarpGroundCommand cmd => cmd.NodeId is int nid2 ? $"Warp to node #{nid2}"
            : cmd.ParkingName is string p2 ? $"Warp to parking {p2}"
            : $"Warp to {cmd.Taxiway1}/{cmd.Taxiway2} intersection",
            DirectToCommand cmd => $"Proceed direct to {string.Join(" ", cmd.Fixes.Select(f => f.Name))}",
            ForceDirectToCommand cmd => $"Force direct {string.Join(" ", cmd.Fixes.Select(f => f.Name))}",
            ConstrainedForceDirectToCommand cmd => $"Force direct {string.Join(" ", cmd.Fixes.Select(f => f.Name))} (constrained)",
            AppendDirectToCommand cmd => $"Then direct {string.Join(" ", cmd.Fixes.Select(f => f.Name))}",
            AppendForceDirectToCommand cmd => $"Then direct {string.Join(" ", cmd.Fixes.Select(f => f.Name))}",
            TurnLeftDirectToCommand cmd => $"Turn left, direct {string.Join(" ", cmd.Fixes.Select(f => f.Name))}",
            TurnRightDirectToCommand cmd => $"Turn right, direct {string.Join(" ", cmd.Fixes.Select(f => f.Name))}",
            ProceedOnCourseCommand => "Proceed on course",
            ExpectApproachCommand cmd => DescribeExpectApproachNatural(cmd),
            SquawkCommand cmd => $"Squawk {cmd.Code:D4}",
            SquawkResetCommand => "Squawk assigned",
            SquawkVfrCommand => "Squawk VFR",
            SquawkNormalCommand => "Squawk normal",
            SquawkStandbyCommand => "Squawk standby",
            IdentCommand => "Ident",
            RandomSquawkCommand => "Random squawk",
            SquawkAllCommand => "Squawk all assigned",
            SquawkNormalAllCommand => "Squawk normal all",
            SquawkStandbyAllCommand => "Squawk standby all",
            LineUpAndWaitCommand luaw => DescribeLuawNatural(luaw),
            ClearedForTakeoffCommand cto => DescribeCtoNatural(cto),
            CancelTakeoffClearanceCommand => "Cancel takeoff clearance",
            ClearedToLandCommand cmd => DescribeClearedToLandNatural(cmd),
            ForceLandingCommand => "Force landing (override go-around)",
            LandAndHoldShortCommand cmd => $"Cleared to land, hold short runway {RunwayIdentifier.ToDisplayDesignator(cmd.CrossingRunwayId)}",
            CancelLandingClearanceCommand => "Cancel landing clearance",
            GoAroundCommand ga => DescribeGaNatural(ga),
            EnterLeftDownwindCommand eld => DescribePatternEntryNatural("left downwind", eld.RunwayId, null)
                + DownwindWidthNatural(eld.DownwindWidthNm)
                + FloorNatural(eld.AtOrAboveFt),
            EnterRightDownwindCommand erd => DescribePatternEntryNatural("right downwind", erd.RunwayId, null)
                + DownwindWidthNatural(erd.DownwindWidthNm)
                + FloorNatural(erd.AtOrAboveFt),
            EnterLeftCrosswindCommand elc => DescribePatternEntryNatural("left crosswind", elc.RunwayId, null) + FloorNatural(elc.AtOrAboveFt),
            EnterRightCrosswindCommand erc => DescribePatternEntryNatural("right crosswind", erc.RunwayId, null) + FloorNatural(erc.AtOrAboveFt),
            EnterLeftBaseCommand elb => DescribePatternEntryNatural("left base", elb.RunwayId, elb.FinalDistanceNm) + FloorNatural(elb.AtOrAboveFt),
            EnterRightBaseCommand erb => DescribePatternEntryNatural("right base", erb.RunwayId, erb.FinalDistanceNm) + FloorNatural(erb.AtOrAboveFt),
            EnterFinalCommand ef => (
                ef.RunwayId is not null ? $"Make straight in, Runway {RunwayIdentifier.ToDisplayDesignator(ef.RunwayId)}" : "Make straight in"
            ) + FloorNatural(ef.AtOrAboveFt),
            MakeLeftTrafficCommand => "Make left traffic",
            MakeRightTrafficCommand => "Make right traffic",
            TurnCrosswindCommand => "Turn crosswind",
            TurnDownwindCommand => "Turn downwind",
            TurnBaseCommand => "Turn base",
            ExtendPatternCommand ext => ext.Leg switch
            {
                PatternEntryLeg.Upwind => "Extend upwind",
                PatternEntryLeg.Crosswind => "Extend crosswind",
                PatternEntryLeg.Downwind => "Extend downwind",
                _ => "Extend pattern leg",
            },
            MakeShortApproachCommand => "Make short approach",
            MakeLeft360Command => "Make left 360",
            MakeRight360Command => "Make right 360",
            MakeLeft270Command => "Make left 270",
            MakeRight270Command => "Make right 270",
            PatternSizeCommand ps => $"Pattern size {ps.SizeNm:G} NM",
            MakeNormalApproachCommand => "Make normal approach",
            Cancel270Command => "Cancel the 270",
            CancelAltitudeRestrictionCommand => "Cancel altitude restriction",
            MakeLeftSTurnsCommand mls => $"S-turns, initial left, {mls.Count}",
            MakeRightSTurnsCommand mrs => $"S-turns, initial right, {mrs.Count}",
            OffsetLeftPatternCommand ofl => $"Offset pattern left {ofl.OffsetNm ?? 0.5:G} NM",
            OffsetRightPatternCommand ofr => $"Offset pattern right {ofr.OffsetNm ?? 0.5:G} NM",
            Plan270Command => "Plan 270 at next turn",
            CircleAirportCommand => "Circle airport",
            TouchAndGoCommand => "Cleared touch and go",
            StopAndGoCommand => "Cleared stop and go",
            LowApproachCommand { AtOrAboveAltitude: { } atOrAbove } => $"Cleared low approach at or above {atOrAbove:N0}",
            LowApproachCommand => "Cleared low approach",
            ClearedForOptionCommand => "Cleared for the option",
            HoldPresentPosition360Command cmd => cmd.Direction == TurnDirection.Left
                ? "Hold present position, left turns"
                : "Hold present position, right turns",
            HoldPresentPositionHoverCommand => "Hold present position",
            HoldAtFixOrbitCommand cmd => $"Hold at {cmd.FixName}, {(cmd.Direction == TurnDirection.Left ? "left" : "right")} turns",
            HoldAtFixHoverCommand cmd => $"Hold at {cmd.FixName}",
            WaitCommand cmd => $"Wait {cmd.Seconds} seconds",
            WaitDistanceCommand cmd => $"Wait {cmd.DistanceNm} nm",
            TimerCommand timer => DescribeTimerNatural(timer),
            BookmarkCommand bookmark => DescribeBookmarkNatural(bookmark),
            FlagCommand flag => $"Flag \"{flag.Note}\"",
            AirTaxiCommand atxi => DescribeAirTaxiNatural(atxi),
            LandCommand land => land.IsTaxiway ? $"Land on taxiway {land.SpotName}"
            : land.IsTaxiSpot ? $"Land at spot {land.SpotName}"
            : $"Land at {land.SpotName}",
            ClearedTakeoffPresentCommand ctopp => DescribeCtoppNatural(ctopp),
            PushbackCommand push => ForcedNatural(FormatPushNatural(push), push.Forced),
            PushbackMultiCommand push => ForcedNatural(FormatPushMultiNatural(push), push.Forced),
            PushbackPastCommand push => PushReadbackPhrases.FromCommand(push).Terminal,
            TaxiCommand taxi => FormatTaxiNatural(taxi),
            HoldPositionCommand => "Hold position",
            ResumeCommand resume => FormatResumeNatural(resume),
            CrossRunwayCommand cross => FormatCrossNatural(cross),
            HoldShortCommand hs => $"Hold short of {HoldShortTargetNatural(hs.Target)}",
            FollowCommand follow => $"Follow {follow.TargetCallsign}",
            FollowGroundCommand follow => $"Follow {follow.TargetCallsign} (ground)",
            GiveWayCommand gw => $"Give way to the traffic ({gw.TargetCallsign})",
            ExitLeftCommand el => (el.Taxiway is not null ? $"Exit left {el.Taxiway}" : "Exit left") + (el.Expedite ? WithoutDelaySuffix : ""),
            ExitRightCommand er => (er.Taxiway is not null ? $"Exit right {er.Taxiway}" : "Exit right") + (er.Expedite ? WithoutDelaySuffix : ""),
            ExitTaxiwayCommand et => $"Exit {et.Taxiway}" + (et.Expedite ? WithoutDelaySuffix : ""),
            TaxiAllCommand taxiAll => FormatTaxiAllNatural(taxiAll),
            BreakConflictCommand => $"Ignore ground conflicts ({GroundCommandHandler.BreakDurationSeconds:F0} s)",
            ClearRunwayCommand => "Continue forward, clear of the runway, then hold",
            GoCommand => "Begin takeoff roll",
            SayCommand say => say.Text,
            SaySpeedCommand => "Say speed",
            SayMachCommand => "Say mach",
            SayExpectedApproachCommand => "Say expected approach",
            SayAltitudeCommand => "Say altitude",
            SayHeadingCommand => "Say heading",
            SayPositionCommand => "Say position",
            ContactCommand cmd => cmd.Target is not null ? $"Contact {cmd.Target}" : "Contact next controller",
            MonitorCommand cmd => cmd.Target is not null ? $"Monitor {cmd.Target}" : "Monitor next controller",
            FrequencyChangeApprovedCommand => "Frequency change approved",
            ClearedBravoAirspaceCommand => "Cleared through Bravo airspace",
            RemainOutsideBravoCommand cmd => cmd.Minutes is { } minutes
                ? $"Remain outside the Bravo, expect clearance in {minutes} {(minutes == 1 ? "minute" : "minutes")}"
                : "Remain outside the Bravo",
            AcknowledgePilotContactCommand cmd => cmd.Reason is null ? "Standby" : $"Standby, {cmd.Reason}",
            SayAgainCommand cmd => cmd.CallsignOnly ? "Say again callsign" : "Say again",
            SayAgainUnaddressedCommand cmd => cmd.CallsignOnly ? "Aircraft calling, say again your call sign" : "Aircraft calling, say again",
            SayStandByUnaddressedCommand => "Aircraft calling, stand by",
            UnsupportedCommand cmd => cmd.RawText,
            ClearedApproachCommand cmd => FormatCappNatural(cmd),
            JoinApproachCommand cmd => DescribeJoinApproachNatural(CanonicalCommandType.JoinApproach, cmd.ApproachId, cmd.AirportCode, cmd.Force),
            ClearedApproachStraightInCommand cmd => DescribeJoinApproachNatural(
                CanonicalCommandType.ClearedApproachStraightIn,
                cmd.ApproachId,
                cmd.AirportCode,
                false
            ),
            JoinApproachStraightInCommand cmd => DescribeJoinApproachNatural(
                CanonicalCommandType.JoinApproachStraightIn,
                cmd.ApproachId,
                cmd.AirportCode,
                false
            ),
            JoinFinalApproachCourseCommand cmd => cmd.ApproachId is not null
                ? $"Join final approach course, {cmd.ApproachId}"
                : "Join final approach course",
            JoinStarCommand cmd => FormatJarrNatural(cmd),
            JoinAirwayCommand cmd => $"Fly present heading, join {cmd.AirwayId}",
            ClearedIntoMilitaryRouteCommand cmd => DescribeClearedIntoMilitaryRouteNatural(cmd),
            MaintainMilitaryRouteAltitudesCommand => "Maintain military route altitudes",
            ClearedOutOfMilitaryRouteCommand cmd => DescribeClearedOutOfMilitaryRouteNatural(cmd),
            SayExitFixEstimateCommand => "Verify exit fix estimate and requested altitude after exit",
            ClearedToConductRefuelingCommand cmd => cmd.BlockFloorFt is { } floor && cmd.BlockCeilingFt is { } ceiling
                ? $"Cleared to conduct refueling along {cmd.Designator} track, maintain block {floor:N0} through {ceiling:N0}"
                : $"Cleared to conduct refueling along {cmd.Designator} track",
            JoinRadialOutboundCommand cmd => $"Fly present heading, intercept the {cmd.FixName} {cmd.Radial:000} radial outbound",
            JoinRadialInboundCommand cmd => $"Fly present heading, intercept the {cmd.FixName} {cmd.Radial:000} radial inbound",
            HoldingPatternCommand cmd => FormatHoldNatural(cmd),
            PositionTurnAltitudeClearanceCommand cmd => FormatPtacNatural(cmd),
            ClimbViaCommand cmd => cmd.Altitude is { } cvAlt
                ? $"Climb via SID, except maintain {AircraftStatusDescriber.FormatAltitudeCompact(cvAlt)}"
                : "Climb via SID",
            DescendViaCommand cmd => (cmd.Speed is not null) && (cmd.SpeedFixName is { } speedFix)
                ? $"Descend via STAR, except cross {speedFix} at {cmd.Speed} knots"
            : cmd.Altitude is { } dvAlt ? $"Descend via STAR, except maintain {AircraftStatusDescriber.FormatAltitudeCompact(dvAlt)}"
            : "Descend via STAR",
            DescendViaExceptSpeedCommand cmd => DescribeDvxmNatural(cmd, cmd.FixName, starId: null),
            CrossFixCommand cmd => FormatCfixNatural(cmd),
            DepartFixCommand cmd => $"Depart {cmd.FixName}, fly heading {cmd.MagneticHeading.Degrees:000}",
            ListApproachesCommand cmd => cmd.AirportCode is not null ? $"List approaches for {cmd.AirportCode}" : "List approaches",
            ClearedVisualApproachCommand cmd => FormatCvaNatural(cmd),
            ReportFieldInSightCommand => "Report field in sight",
            ReportFieldAdvisoryCommand { Details: not null } cmd => FormatFieldAdvisoryPhrase(cmd.Details),
            ReportFieldAdvisoryCommand => "Report field in sight",
            ReportFieldInSightForcedCommand => "Report field in sight (forced)",
            ReportTrafficInSightCommand cmd => cmd.TargetCallsign is not null
                ? $"Report traffic in sight ({cmd.TargetCallsign})"
                : "Report traffic in sight",
            ReportTrafficAdvisoryCommand { Details: not null } cmd => FormatTrafficAdvisoryPhrase(cmd.Details),
            ReportTrafficAdvisoryCommand => "Report traffic in sight",
            ReportTrafficRelativeCommand { Details: not null } cmd => FormatTrafficRelativePhrase(cmd.Details),
            ReportTrafficRelativeCommand => "Report traffic in sight",
            ReportTrafficPatternCommand { Details: not null } cmd => FormatTrafficPatternPhrase(cmd.Details),
            ReportTrafficPatternCommand => "Report traffic in sight",
            ReportTrafficLandmarkCommand { Details: not null } cmd => FormatTrafficLandmarkPhrase(cmd.Details),
            ReportTrafficLandmarkCommand => "Report traffic in sight",
            ReportTrafficInSightForcedCommand cmd => cmd.TargetCallsign is not null
                ? $"Report traffic in sight ({cmd.TargetCallsign}) (forced)"
                : "Report traffic in sight (forced)",
            ReportCommand cmd => FormatReportNatural(cmd),
            SafetyAlertCommand { Details: not null } cmd => FormatSafetyAlertPhrase(cmd.Details),
            SafetyAlertCommand => "Safety alert",
            WakeAdvisoryCommand => "Caution wake turbulence",
            DeleteQueuedCommand del => del.BlockNumber is not null ? $"Delete queued block {del.BlockNumber}" : "Delete all queued commands",
            DeleteCommand => "Delete aircraft",
            AssumeCommand => "Assume live traffic",
            UnassumeCommand => "Return to live traffic",
            CancelAutoDeleteCommand => "Cancel auto-delete",
            ShowQueuedCommand => "Show queued commands",
            ChangeDestinationCommand cmd => $"Change destination to {cmd.Airport}",
            CreateFlightPlanCommand cmd =>
                $"Create {cmd.FlightRules} flight plan: {cmd.AircraftType}, {DescribeCreateFlightPlanAltitude(cmd.Altitude)}, {cmd.Route}",
            CreateAbbreviatedFlightPlanCommand cmd => DescribeDaNatural(cmd),
            SetRemarksCommand cmd => $"Set remarks: {cmd.Text}",
            NoteCommand cmd => cmd.Text.Length > 0 ? $"Set note: {cmd.Text}" : "Clear note",
            JRingCommand cmd => cmd.Enable ? $"J-Ring {FormatTpaSize(cmd.Size)} NM" : "Clear J-Ring",
            ConeCommand cmd => cmd.Enable ? $"Cone {FormatTpaSize(cmd.Size)} NM" : "Clear cone",
            HalfStripCreateCommand cmd => DescribeHalfStripCreateNatural(cmd),
            HalfStripAmendCommand cmd => DescribeHalfStripAmendNatural(cmd),
            HalfStripDeleteCommand cmd => DescribeHalfStripDeleteNatural(cmd),
            // Track operations
            SetActivePositionCommand cmd => $"Act as position {cmd.TcpCode}",
            TrackAircraftCommand cmd => cmd.TcpCode is not null ? $"Track ({cmd.TcpCode})" : "Track",
            DropTrackCommand => "Drop track",
            InitiateHandoffCommand cmd => cmd.TcpCode is not null ? $"Initiate handoff to {cmd.TcpCode}" : "Initiate handoff",
            ForceHandoffCommand cmd => $"Force handoff to {cmd.TcpCode}",
            AcceptHandoffCommand cmd => cmd.Callsign is not null ? $"Accept handoff, {cmd.Callsign}" : "Accept handoff",
            CancelHandoffCommand => "Cancel handoff",
            AcceptAllHandoffsCommand => "Accept all handoffs",
            InitiateHandoffAllCommand cmd => $"Handoff all tracked aircraft to {cmd.TcpCode}",
            PointOutCommand cmd => cmd.TcpCode is not null ? $"Point out to {cmd.TcpCode}" : "Point out",
            AcknowledgeCommand => "Acknowledge",
            RejectPointoutCommand => "Reject pointout",
            RetractPointoutCommand => "Retract pointout",
            ConvertPointoutCommand => "Convert pointout to handoff",
            ForceQuicklookCommand cmd => $"Force quicklook at {string.Join(", ", cmd.TcpCodes)}",
            ForceQuicklookClearCommand cmd => $"Clear forced quicklook at {cmd.TcpCode}",
            AcknowledgeConflictAlertCommand => "Acknowledge conflict alert",
            InhibitConflictAlertCommand => "Inhibit conflict alert",
            SuppressConflictAlertCommand sup => $"Suppress conflict alert with {sup.OtherCallsign}",
            InhibitDuplicateBeaconCommand => "Inhibit duplicate-beacon indication",
            PilotReportedAltitudeCommand cmd => DescribePilotReportedAltitudeNatural(cmd),
            LeaderDirectionCommand cmd => $"Set leader line direction {cmd.Direction}",
            GhostTrackCommand cmd => $"Create ghost track {cmd.Callsign}",
            RepositionToLocationCommand cmd => $"Reposition {cmd.Callsign} datablock to location",
            RepositionMoveCommand cmd => $"Move datablock from {cmd.FromCallsign} to {cmd.ToCallsign}",
            OnHandoffCommand => "On handoff",
            // Coordination
            CoordinationReleaseCommand cmd => cmd.ListId is not null ? $"Release rundown on {cmd.ListId}" : "Release rundown",
            CoordinationHoldCommand cmd => cmd.ListId is not null ? $"Hold release on {cmd.ListId}" : "Hold release",
            CoordinationRecallCommand cmd => cmd.ListId is not null ? $"Recall release on {cmd.ListId}" : "Recall release",
            CoordinationAcknowledgeCommand cmd => cmd.ListId is not null ? $"Acknowledge release on {cmd.ListId}" : "Acknowledge release",
            CoordinationAutoAckCommand cmd => cmd.Enable is null
                ? $"Toggle auto-ack on {cmd.ListId}"
                : $"Auto-ack {(cmd.Enable.Value ? "on" : "off")} for {cmd.ListId}",
            CoordinationDeleteCommand cmd => cmd.ListId is not null ? $"Delete coordination message on {cmd.ListId}" : "Delete coordination message",
            CoordinationReorderCommand cmd => $"Move coordination message to line {cmd.Position}",
            CoordinationModifyCommand cmd => $"Set coordination message text: {cmd.Text}",
            // Data / ASDE-X
            AssignRunwayCommand cmd => $"Runway {cmd.RunwayId}",
            Scratchpad1Command cmd => cmd.Text.Length > 0 ? $"Set scratchpad 1: {cmd.Text}" : "Clear scratchpad 1",
            Scratchpad2Command cmd => cmd.Text.Length > 0 ? $"Set scratchpad 2: {cmd.Text}" : "Clear scratchpad 2",
            TemporaryAltitudeCommand cmd => $"Temporary altitude {cmd.AltitudeHundreds * 100:N0}",
            CruiseCommand cmd => $"Cruise altitude {cmd.AltitudeHundreds * 100:N0}",
            StripAnnotateCommand cmd => cmd.Text is not null ? $"Annotate strip box {cmd.Box}: {cmd.Text}" : $"Annotate strip box {cmd.Box}",
            AsdexEditCommand cmd => DescribeAsdexEditNatural(cmd),
            AsdexVerbCommand cmd => DescribeAsdexVerbNatural(cmd),
            AsdexEnableAllAlertsCommand => "Enable all ASDE-X alerts",
            CancelIfrCommand => "Cancel IFR",
            TaxiAutoCommand cmd => DescribeTaxiAutoNatural(cmd),
            ReRouteTaxiCommand cmd => $"Re-route: {FormatTaxiNatural(cmd.Route)}",
            // Strip / separator / blank / TDLS
            StripMoveCommand => "Move flight strip",
            StripScanCommand => "Scan flight strip",
            StripDeleteCommand => "Delete flight strip",
            StripOffsetCommand => "Toggle strip offset",
            HalfStripMoveCommand => "Move half-strip",
            HalfStripOffsetCommand => "Toggle half-strip offset",
            HalfStripSlideCommand => "Slide half-strip",
            SeparatorCreateCommand => "Create separator",
            SeparatorDeleteCommand => "Delete separator",
            SeparatorEditCommand => "Edit separator",
            SeparatorMoveCommand => "Move separator",
            RackSortCommand cmd => cmd.On ? "Auto-sort rack on" : "Auto-sort rack off",
            BlankCreateCommand => "Create blank strip",
            BlankDeleteCommand => "Delete blank strip",
            BlankMoveCommand => "Move blank strip",
            TdlsQueueCommand => "Queue TDLS clearance",
            TdlsSendCommand => "Send TDLS clearance",
            TdlsOpsConfigCommand cmd => $"Set {cmd.FacilityId} ops config to {cmd.Config}",
            TdlsWilcoCommand => "TDLS wilco",
            TdlsDumpCommand => "Dump TDLS state",
            // Sim control
            PauseCommand => "Pause",
            UnpauseCommand => "Unpause",
            SimRateCommand cmd => $"Set sim rate to {cmd.Rate}",
            SpawnNowCommand => "Spawn now",
            SpawnDelayCommand cmd => $"Set spawn delay to {cmd.Seconds} s",
            HoldForReleaseCommand cmd => $"Hold for release: {cmd.Airport}",
            DisarmHoldForReleaseCommand cmd => cmd.IntervalSeconds is int every
                ? $"Disarm hold for release: {cmd.Airport}, one every {every / 60} min"
                : $"Disarm hold for release: {cmd.Airport}",
            ActiveRunwaysCommand cmd => DescribeActiveRunways(cmd),
            ReleaseDepartureCommand cmd => cmd.IntervalSeconds is not null
                ? $"Release {cmd.Target} departures, spaced"
                : $"Release departure {cmd.Target}",
            CfrDepartureCommand cfr => cfr.Action switch
            {
                CfrAction.Clear => "Clear release window",
                CfrAction.Check => "Check release window",
                _ => cfr.Hhmm is int hhmm ? $"Call for release at {hhmm:D4}Z" : "Release departure now",
            },
            AddAircraftCommand => "Add aircraft",
            ConsolidateCommand cmd => cmd.Full ? "Consolidate (full)" : "Consolidate",
            DeconsolidateCommand => "Deconsolidate",
            _ => command.ToString() ?? "?",
        };
    }

    private static string DescribePilotReportedAltitudeNatural(PilotReportedAltitudeCommand cmd) =>
        cmd.AltitudeHundreds == 0 ? "Clear pilot-reported altitude" : $"Pilot reported altitude {cmd.AltitudeHundreds * 100:N0}";

    private static string DescribeTaxiAutoNatural(TaxiAutoCommand cmd)
    {
        string withoutDelay = cmd.Expedite ? WithoutDelaySuffix : "";
        if (cmd.DestinationRunway is not null)
        {
            return $"Taxi (auto) to runway {cmd.DestinationRunway}{withoutDelay}";
        }

        if (cmd.DestinationSpot is not null)
        {
            return $"Taxi (auto) to spot {cmd.DestinationSpot}{withoutDelay}";
        }

        return cmd.DestinationParking is not null ? $"Taxi (auto) to {cmd.DestinationParking}{withoutDelay}" : $"Taxi (auto){withoutDelay}";
    }

    private static string DescribeAsdexEditNatural(AsdexEditCommand cmd)
    {
        string field = cmd.Field switch
        {
            AsdexEditField.Scratchpad1 => "ASDE-X scratchpad 1",
            AsdexEditField.Scratchpad2 => "ASDE-X scratchpad 2",
            AsdexEditField.Callsign => "ASDE-X callsign",
            AsdexEditField.BeaconCode => "ASDE-X beacon code",
            AsdexEditField.Category => "ASDE-X category",
            AsdexEditField.AircraftType => "ASDE-X aircraft type",
            AsdexEditField.Fix => "ASDE-X fix",
            _ => throw new InvalidOperationException($"Unhandled AsdexEditField: {cmd.Field}"),
        };
        return string.IsNullOrEmpty(cmd.Text) ? $"Clear {field}" : $"Set {field}: {cmd.Text}";
    }

    private static string DescribeAsdexVerbNatural(AsdexVerbCommand cmd) =>
        cmd.Verb switch
        {
            AsdexVerb.Tag => "ASDE-X tag target",
            AsdexVerb.Terminate => "ASDE-X terminate track",
            AsdexVerb.Suspend => "ASDE-X suspend track",
            AsdexVerb.Unsuspend => "ASDE-X unsuspend track",
            AsdexVerb.InhibitAlerts => "ASDE-X inhibit alerts",
            _ => throw new InvalidOperationException($"Unhandled AsdexVerb: {cmd.Verb}"),
        };

    /// <summary>
    /// An air taxi named by its destination's kind: <c>Air taxi to runway 27</c>, <c>Air taxi to spot 27</c>,
    /// <c>Air taxi to FDX1</c>.
    /// </summary>
    private static string DescribeAirTaxiNatural(AirTaxiCommand atxi) =>
        atxi.Destination is not { } name
            ? "Air taxi"
            : atxi.TargetKind switch
            {
                AirTaxiTargetKind.Runway => $"Air taxi to runway {name}",
                AirTaxiTargetKind.Spot => $"Air taxi to spot {name}",
                _ => $"Air taxi to {name}",
            };

    private static string DescribeTimerNatural(TimerCommand timer)
    {
        if (timer.IsCancel)
        {
            return timer.CancelAll ? "Cancel all timers" : $"Cancel timer {timer.CancelId}";
        }

        int seconds = (int)(timer.Seconds ?? 0);
        string duration = $"{seconds / 60}:{seconds % 60:D2}";
        return string.IsNullOrWhiteSpace(timer.Message) ? $"Timer {duration}" : $"Timer {duration}: {timer.Message}";
    }

    private static string DescribeBookmarkNatural(BookmarkCommand bookmark) =>
        bookmark.Action switch
        {
            BookmarkAction.Add => string.IsNullOrWhiteSpace(bookmark.Name) ? "Add bookmark" : $"Add bookmark \"{bookmark.Name}\"",
            BookmarkAction.List => "List bookmarks",
            BookmarkAction.Rename => string.IsNullOrWhiteSpace(bookmark.Name)
                ? $"Clear the name of bookmark {bookmark.Id}"
                : $"Rename bookmark {bookmark.Id} to \"{bookmark.Name}\"",
            BookmarkAction.Delete => $"Delete bookmark {bookmark.Id}",
            BookmarkAction.DeleteAll => "Delete all bookmarks",
            BookmarkAction.Goto => $"Go to bookmark {bookmark.Id}",
            BookmarkAction.Next => "Go to next bookmark",
            BookmarkAction.Prev => "Go to previous bookmark",
            _ => throw new InvalidOperationException($"Unhandled BookmarkAction: {bookmark.Action}"),
        };

    /// <summary>
    /// Human-readable bay location, e.g. "OAK Ground 1 rack 2". Rack is stored
    /// 0-based and displayed 1-based, matching what the controller typed.
    /// </summary>
    private static string DescribeBayLocation(string facilityId, string bayName, int? rack) =>
        rack is int r ? $"{facilityId} {bayName} rack {r + 1}" : $"{facilityId} {bayName}";

    private static string DescribeHalfStripCreateNatural(HalfStripCreateCommand cmd)
    {
        string location = DescribeBayLocation(cmd.FacilityId, cmd.BayName, cmd.Rack);
        IReadOnlyList<string> lines = cmd.Lines ?? [];
        if (lines.Count == 0)
        {
            return $"Create half-strip in {location}";
        }

        return $"Create half-strip in {location}: {lines[0]}";
    }

    private static string DescribeHalfStripBayScope(string? facilityId, string? bayName, int? rack) =>
        (facilityId is null || bayName is null) ? "" : $" in {DescribeBayLocation(facilityId, bayName, rack)}";

    private static string DescribeHalfStripAmendNatural(HalfStripAmendCommand cmd)
    {
        string scope = DescribeHalfStripBayScope(cmd.FacilityId, cmd.BayName, cmd.Rack);
        IReadOnlyList<string> tokens = cmd.Tokens ?? [];
        return tokens.Count > 0 ? $"Amend half-strip{scope}: {tokens[0]}" : $"Amend half-strip{scope}";
    }

    private static string DescribeHalfStripDeleteNatural(HalfStripDeleteCommand cmd)
    {
        string scope = DescribeHalfStripBayScope(cmd.FacilityId, cmd.BayName, cmd.Rack);
        IReadOnlyList<string> tokens = cmd.Tokens ?? [];
        return tokens.Count > 0 ? $"Delete half-strip{scope}: {tokens[0]}" : $"Delete half-strip{scope}";
    }

    internal static bool IsTowerCommand(ParsedCommand command)
    {
        return command
            is ClearedForTakeoffCommand
                or CancelTakeoffClearanceCommand
                or LineUpAndWaitCommand
                or ClearedToLandCommand
                or ForceLandingCommand
                or LandAndHoldShortCommand
                or CancelLandingClearanceCommand
                or GoAroundCommand
                or EnterLeftDownwindCommand
                or EnterRightDownwindCommand
                or EnterLeftCrosswindCommand
                or EnterRightCrosswindCommand
                or EnterLeftBaseCommand
                or EnterRightBaseCommand
                or EnterFinalCommand
                or MakeLeftTrafficCommand
                or MakeRightTrafficCommand
                or TurnCrosswindCommand
                or TurnDownwindCommand
                or TurnBaseCommand
                or ExtendPatternCommand
                or MakeShortApproachCommand
                or MakeNormalApproachCommand
                or Cancel270Command
                or CancelAltitudeRestrictionCommand
                or MakeLeftSTurnsCommand
                or MakeRightSTurnsCommand
                or OffsetLeftPatternCommand
                or OffsetRightPatternCommand
                or Plan270Command
                or PatternSizeCommand
                or MakeLeft360Command
                or MakeRight360Command
                or MakeLeft270Command
                or MakeRight270Command
                or CircleAirportCommand
                or TouchAndGoCommand
                or StopAndGoCommand
                or LowApproachCommand
                or ClearedForOptionCommand
                or ExitLeftCommand
                or ExitRightCommand
                or ExitTaxiwayCommand
                or ClearedApproachCommand
                or JoinApproachCommand
                or ClearedApproachStraightInCommand
                or JoinApproachStraightInCommand
                or JoinFinalApproachCourseCommand
                or PositionTurnAltitudeClearanceCommand
                or ClearedVisualApproachCommand;
    }

    internal static bool IsApproachCommand(ParsedCommand command)
    {
        return command
            is ClearedApproachCommand
                or JoinApproachCommand
                or ClearedApproachStraightInCommand
                or JoinApproachStraightInCommand
                or JoinFinalApproachCourseCommand
                or PositionTurnAltitudeClearanceCommand
                or ClearedVisualApproachCommand;
    }

    internal static bool IsGroundCommand(ParsedCommand command)
    {
        return command
            is PushbackCommand
                or PushbackMultiCommand
                or PushbackPastCommand
                or TaxiCommand
                or TaxiAutoCommand
                or ReRouteTaxiCommand
                or TaxiAllCommand
                or HoldPositionCommand
                or ResumeCommand
                or CrossRunwayCommand
                or HoldShortCommand
                or FollowGroundCommand
                or GiveWayCommand
                or BreakConflictCommand
                or ClearRunwayCommand;
    }

    internal static bool IsPhaseTransparent(CanonicalCommandType type)
    {
        return type
            is CanonicalCommandType.Squawk
                or CanonicalCommandType.SquawkVfr
                or CanonicalCommandType.SquawkNormal
                or CanonicalCommandType.SquawkStandby
                or CanonicalCommandType.Ident
                or CanonicalCommandType.RandomSquawk
                or CanonicalCommandType.SquawkAll
                or CanonicalCommandType.SquawkNormalAll
                or CanonicalCommandType.SquawkStandbyAll
                or CanonicalCommandType.Say
                or CanonicalCommandType.SaySpeed
                or CanonicalCommandType.SayMach
                or CanonicalCommandType.SayExpectedApproach
                or CanonicalCommandType.SayAltitude
                or CanonicalCommandType.SayHeading
                or CanonicalCommandType.SayPosition
                or CanonicalCommandType.SayExitFixEstimate
                // Strip operations are host-owned bookkeeping (yaat-server's strip state) with no
                // effect on the aircraft; every phase must let them through to the strip queue. Keep this
                // in step with TrackEngine.IsStripCommand — a missing member sends a preset "WAIT 30 STRIP
                // Local" into the phase gate, where AtParkingPhase / TaxiingPhase reject it (issue #396).
                or CanonicalCommandType.Annotate
                or CanonicalCommandType.StripMove
                or CanonicalCommandType.StripScan
                or CanonicalCommandType.StripDelete
                or CanonicalCommandType.StripOffset
                or CanonicalCommandType.HalfStripCreate
                or CanonicalCommandType.HalfStripAmend
                or CanonicalCommandType.HalfStripDelete
                or CanonicalCommandType.HalfStripMove
                or CanonicalCommandType.HalfStripOffset
                or CanonicalCommandType.HalfStripSlide
                or CanonicalCommandType.SeparatorCreate
                or CanonicalCommandType.SeparatorDelete
                or CanonicalCommandType.SeparatorEdit
                or CanonicalCommandType.SeparatorMove
                or CanonicalCommandType.RackSort
                or CanonicalCommandType.BlankCreate
                or CanonicalCommandType.BlankDelete
                or CanonicalCommandType.BlankMove
                or CanonicalCommandType.Scratchpad1
                or CanonicalCommandType.Scratchpad2
                or CanonicalCommandType.TemporaryAltitude
                or CanonicalCommandType.RejectPointout
                or CanonicalCommandType.RetractPointout
                or CanonicalCommandType.AcknowledgeConflictAlert
                or CanonicalCommandType.InhibitConflictAlert
                or CanonicalCommandType.SuppressConflictAlert
                or CanonicalCommandType.PilotReportedAltitude
                or CanonicalCommandType.LeaderDirection
                or CanonicalCommandType.JRing
                or CanonicalCommandType.Cone
                or CanonicalCommandType.GhostTrack
                or CanonicalCommandType.RepositionToLocation
                or CanonicalCommandType.RepositionMove
                or CanonicalCommandType.Consolidate
                or CanonicalCommandType.ConsolidateFull
                or CanonicalCommandType.Deconsolidate
                or CanonicalCommandType.ShowQueuedCommands
                // A destination change is a flight-plan edit: it must not be gated by the phase (a parked aircraft's
                // plan is fixed before taxi; a holding VFR keeps holding) — the handler itself clears an arrival
                // procedure the old destination had.
                or CanonicalCommandType.ChangeDestination
                or CanonicalCommandType.SetTurnRate
                or CanonicalCommandType.ReportFieldInSight
                or CanonicalCommandType.ReportFieldInSightForced
                or CanonicalCommandType.ReportTrafficInSight
                or CanonicalCommandType.ReportTrafficInSightForced
                or CanonicalCommandType.Report
                or CanonicalCommandType.SafetyAlert
                or CanonicalCommandType.WakeAdvisory
                or CanonicalCommandType.ListApproaches
                or CanonicalCommandType.ExpectApproach
                or CanonicalCommandType.Expedite
                or CanonicalCommandType.NormalRate
                or CanonicalCommandType.DeleteQueuedCommands
                or CanonicalCommandType.CancelAutoDelete
                or CanonicalCommandType.Contact
                or CanonicalCommandType.Monitor
                or CanonicalCommandType.FrequencyChangeApproved
                or CanonicalCommandType.ClearedBravoAirspace
                or CanonicalCommandType.RemainOutsideBravo
                or CanonicalCommandType.AcknowledgePilotContact
                or CanonicalCommandType.SayAgain
                // CIFR only flips the flight rules; it does not change the path flown, so it may not cancel the phase
                // it arrives in.
                or CanonicalCommandType.CancelIfr;
    }

    private static string FormatSpeedCanonical(SpeedCommand cmd)
    {
        string verb = cmd.Force ? "SPEEDF" : "SPD";
        return cmd.Modifier switch
        {
            SpeedModifier.Floor => $"{verb} {cmd.Speed}+",
            SpeedModifier.Ceiling => $"{verb} {cmd.Speed}-",
            _ => $"{verb} {cmd.Speed}",
        };
    }

    private static string FormatClimbMaintainCanonical(ClimbMaintainCommand cmd)
    {
        return cmd.Modifier switch
        {
            AltitudeAssignmentModifier.AtOrAbove => $"CM A{AltitudeResolver.FormatFeetToken(cmd.Altitude)}",
            AltitudeAssignmentModifier.AtOrBelow => $"CM B{AltitudeResolver.FormatFeetToken(cmd.Altitude)}",
            _ => $"CM {AltitudeResolver.FormatFeetToken(cmd.Altitude)}",
        };
    }

    private static string FormatWarpCanonical(WarpCommand cmd)
    {
        StringBuilder sb = new StringBuilder("WARP ").Append(cmd.PositionLabel);
        if (cmd.MagneticHeading is { } h)
        {
            sb.Append(' ').Append(CultureInfo.InvariantCulture, $"{h.Degrees:000}");
        }
        if (cmd.Altitude is { } a)
        {
            sb.Append(' ').Append(a);
        }
        if (cmd.Speed is { } s)
        {
            sb.Append(' ').Append(s);
        }
        return sb.ToString();
    }

    private static string FormatWarpNatural(WarpCommand cmd)
    {
        string headingPart = cmd.MagneticHeading is { } h ? $"heading {h.Degrees:000}" : "heading unchanged";
        string altitudePart = cmd.Altitude is { } a ? $"{a:N0} ft" : "altitude unchanged";
        string speedPart = cmd.Speed is { } s ? $"{s} kts" : "speed unchanged";
        return $"Warp to {cmd.PositionLabel}, {headingPart}, {altitudePart}, {speedPart}";
    }

    private static string FormatSpeedNatural(SpeedCommand cmd)
    {
        string suffix = cmd.Force ? " (override)" : "";
        return cmd.Modifier switch
        {
            SpeedModifier.Floor => $"Maintain {cmd.Speed} knots or greater{suffix}",
            SpeedModifier.Ceiling => $"Do not exceed {cmd.Speed} knots{suffix}",
            _ => $"Maintain {cmd.Speed} knots{suffix}",
        };
    }

    private static string FormatClimbMaintainNatural(ClimbMaintainCommand cmd)
    {
        return cmd.Modifier switch
        {
            AltitudeAssignmentModifier.AtOrAbove => $"Maintain at or above {AircraftStatusDescriber.FormatAltitudeCompact(cmd.Altitude)}",
            AltitudeAssignmentModifier.AtOrBelow => $"Maintain at or below {AircraftStatusDescriber.FormatAltitudeCompact(cmd.Altitude)}",
            _ => $"Climb and maintain {AircraftStatusDescriber.FormatAltitudeCompact(cmd.Altitude)}",
        };
    }

    /// <summary>
    /// The canonical <c>PUSH</c> text: the destination in the form it was given — <c>$spot</c>, <c>@parking</c>,
    /// <c>#node</c> or a taxiway — then the facing. Every accepted form re-parses from this, which is what the replay
    /// action router needs to re-derive the command's state from its text.
    /// </summary>
    private static string FormatPushCanonical(PushbackCommand push)
    {
        string facing = FormatPushFacing(push);
        string verb = push.Forced ? "PUSHF" : "PUSH";
        return push switch
        {
            { Destination: { } destination } => $"{verb} {destination.CanonicalToken}{facing}",
            { Taxiway: { } taxiway } => $"{verb} {taxiway}{facing}",
            _ => $"{verb}{facing}",
        };
    }

    /// <summary>
    /// The facing half of a canonical <c>PUSH</c>, with its leading space, or empty when the push has none. A
    /// heading renders as <c>FACE &lt;cardinal&gt;</c>: <c>PUSH</c> has refused a numeric heading since the
    /// cardinal rewrite, so degrees would not parse back. A facing taxiway is emitted as it stands — dropping it
    /// silently turned <c>PUSH TE T</c> into <c>PUSH TE</c>, losing the facing the controller asked for.
    /// </summary>
    private static string FormatPushFacing(PushbackCommand push)
    {
        if (push.FacingTaxiway is not null)
        {
            return $" {push.FacingTaxiway}";
        }

        return push.MagneticHeading is { } heading ? " " + FormatPushOrientation(heading, push.IsTail) : string.Empty;
    }

    /// <summary>
    /// A push facing as the controller typed it: <c>FACE &lt;cardinal&gt;</c>, or <c>TAIL &lt;cardinal&gt;</c> naming the
    /// cardinal the tail points to (the reciprocal of the stored facing) when the facing was named by the tail.
    /// </summary>
    private static string FormatPushOrientation(MagneticHeading facing, bool isTail) =>
        isTail ? $"TAIL {GroundCommandParser.CardinalToken(facing.ToReciprocal())}" : $"FACE {GroundCommandParser.CardinalToken(facing)}";

    /// <summary>
    /// The canonical <c>PUSHM</c> text: every target in order with its sigil intact, then the facing as the
    /// cardinal token the grammar accepts. Degrees would not parse back — <c>PUSHM</c> takes no numeric
    /// facing — and the action router re-derives a replayed command from this text, so the cardinal form is
    /// what keeps <c>Describe → parse → Describe</c> stable.
    /// </summary>
    private static string FormatPushMultiCanonical(PushbackMultiCommand push)
    {
        string body = string.Join(' ', push.Targets);
        string facing = push.FinalFacing is { } heading ? " " + FormatPushOrientation(heading, push.IsTail) : "";
        string verb = push.Forced ? "PUSHMF" : "PUSHM";
        return push.Targets.Count == 0 ? $"{verb}{facing}" : $"{verb} {body}{facing}";
    }

    /// <summary>
    /// What the pilot reads back for a tug move: the points in the order the tug will reach them, and the
    /// facing it is left in. Nothing here is a mandatory-readback item — the set for a surface movement is
    /// closed (AIM 4-3-18.a.9) and a tug move contains none of it, because a leg onto a runway is refused.
    /// </summary>
    private static string FormatPushMultiNatural(PushbackMultiCommand push)
    {
        string legs = string.Join(", then ", push.Legs.Select(NaturalTargetName));
        string facing = push.FinalFacing is { } heading
            ? (push.IsTail ? NaturalTail(heading) : $", facing {GroundCommandParser.CardinalToken(heading)}")
            : "";
        return push.Targets.Count == 0 ? $"Tug move{facing}" : $"Tug move to {legs}{facing}";
    }

    /// <summary>A facing named by the tail, as typed: <c>, tail W</c> for a nose facing east — never the nose's heading.</summary>
    private static string NaturalTail(MagneticHeading facing) => $", tail {GroundCommandParser.CardinalToken(facing.ToReciprocal())}";

    /// <summary>
    /// A tug-move target in words: <c>$6A</c> → spot 6A, <c>@D15</c> → parking D15, <c>#1926</c> → node 1926,
    /// <c>~37.615230/-122.386040</c> → marked point ~37.615230/-122.386040; a forced leg kind follows as <c>(pull)</c>.
    /// </summary>
    private static string NaturalTargetName(PushDestination target)
    {
        string name = target switch
        {
            { Spot: { } spot } => $"spot {spot}",
            { Parking: { } parking } => $"parking {parking}",
            { NodeId: { } nodeId } => $"node {nodeId}",
            _ => $"marked point {target.Token}",
        };
        return target.ForcedKind switch
        {
            PushbackLegKind.Push => $"{name} (push)",
            PushbackLegKind.Pull => $"{name} (pull)",
            _ => name,
        };
    }

    /// <summary>A push's natural text, marked <c>(forced)</c> for <c>PUSHF</c> / <c>PUSHMF</c>.</summary>
    private static string ForcedNatural(string natural, bool forced) => forced ? $"{natural} (forced)" : natural;

    private static string FormatPushNatural(PushbackCommand push)
    {
        if (push.Destination is { } destination)
        {
            string name =
                destination.Spot
                ?? destination.Parking
                ?? (destination.NodeId is { } nodeId ? $"node {nodeId}" : $"marked point {destination.Token}");
            string msg = destination.ForcedKind switch
            {
                PushbackLegKind.Push => $"Push back to {name}",
                PushbackLegKind.Pull => $"Pull forward to {name}",
                _ => $"Push to {name}",
            };
            if (push.FacingTaxiway is not null)
            {
                msg += $" facing {push.FacingTaxiway}";
            }
            else if (push.MagneticHeading is { } destinationFacing)
            {
                msg += push.IsTail ? NaturalTail(destinationFacing) : $", heading {destinationFacing.Degrees:000}";
            }

            return msg;
        }

        string result = "Pushback";
        if (push.Taxiway is not null)
        {
            result += $" onto {push.Taxiway}";
        }

        if (push.MagneticHeading is { } facing)
        {
            result += push.IsTail ? NaturalTail(facing) : $", face heading {facing.Degrees:000}";
        }

        return result;
    }

    /// <summary>
    /// An obstacle departure or VCOA as the controller types it after CTO: " ODP32 TL 270", " ODP32", " VCOA32 TR"; "" for any other
    /// departure.
    /// </summary>
    private static string ObstacleDepartureCanonical(DepartureInstruction departure) =>
        departure switch
        {
            OdpDeparture odp => $" ODP{odp.Runway}{OdpTurnRules.TokenSuffix(odp.Turn)}"
                + ((odp.InitialHeading is { } heading) ? $" {heading.ToDisplayInt():000}" : ""),
            VcoaDeparture vcoa => $" VCOA{vcoa.Runway}{OdpTurnRules.TokenSuffix(vcoa.Turn)}",
            _ => "",
        };

    private static string FormatCtoCanonical(ClearedForTakeoffCommand cto)
    {
        string suffix = cto.Departure switch
        {
            DefaultDeparture => "",
            RunwayHeadingDeparture { StraightOut: true } => " MSO",
            RunwayHeadingDeparture => " MRH",
            RelativeTurnDeparture { Direction: TurnDirection.Right } rel => $" MR{rel.Degrees}",
            RelativeTurnDeparture rel => $" ML{rel.Degrees}",
            PatternExitDeparture { ExitLeg: PatternEntryLeg.Crosswind, Direction: PatternDirection.Right } => " MRC",
            PatternExitDeparture { ExitLeg: PatternEntryLeg.Downwind, Direction: PatternDirection.Right } => " MRD",
            PatternExitDeparture { ExitLeg: PatternEntryLeg.Crosswind, Direction: PatternDirection.Left } => " MLC",
            PatternExitDeparture { ExitLeg: PatternEntryLeg.Downwind, Direction: PatternDirection.Left } => " MLD",
            FlyHeadingDeparture { Direction: TurnDirection.Right } fh => $" RH{fh.MagneticHeading.Degrees:000}",
            FlyHeadingDeparture { Direction: TurnDirection.Left } fh => $" LH{fh.MagneticHeading.Degrees:000}",
            FlyHeadingDeparture fh => $" H{fh.MagneticHeading.Degrees:000}",
            OnCourseDeparture => " OC",
            DirectFixDeparture { Direction: TurnDirection.Left } dfd => $" TLDCT {dfd.FixName}",
            DirectFixDeparture { Direction: TurnDirection.Right } dfd => $" TRDCT {dfd.FixName}",
            DirectFixDeparture dfd => $" DCT {dfd.FixName}",
            ClosedTrafficDeparture ct => $" {DescribeClosedTrafficModifier(ct)}",
            OdpDeparture or VcoaDeparture => ObstacleDepartureCanonical(cto.Departure),
            _ => "",
        };

        string alt = cto.AssignedAltitude is not null ? $" {AltitudeResolver.FormatFeetToken(cto.AssignedAltitude.Value)}" : "";
        string cwt = cto.CautionWakeTurbulence ? " CWT" : "";
        string imm = cto.Immediate ? " IMM" : "";
        string runway = ((cto.Runway is { } named) && (named != cto.Departure.ObstacleDepartureRunway)) ? $" {named}" : "";

        return $"CTO{runway}{suffix}{alt}{cwt}{imm}";
    }

    /// <summary>
    /// Canonical text for an option clearance (<c>TG</c>/<c>SG</c>/<c>LA</c>/<c>COPT</c>): the verb, the
    /// landing runway where the verb carries one, and the pattern modifier with its optional pattern
    /// runway and altitude. Every field the parser accepts is rendered — the action router re-parses this
    /// text on every run kind, so a dropped pattern runway would replay as a different clearance.
    /// </summary>
    private static string FormatOptionClearanceCanonical(
        string verb,
        string? runwayId,
        PatternDirection? trafficPattern,
        string? patternRunwayId,
        int? patternAltitude,
        string? patternAltitudeText
    )
    {
        var parts = new List<string> { verb };
        if (runwayId is not null)
        {
            parts.Add(runwayId);
        }

        if (trafficPattern is { } direction)
        {
            parts.Add(
                FormatPatternModifierCanonical(
                    direction == PatternDirection.Left ? "MLT" : "MRT",
                    patternRunwayId,
                    patternAltitude,
                    patternAltitudeText
                )
            );
        }

        return string.Join(' ', parts);
    }

    /// <summary>The <c>CTO</c> closed-traffic modifier, runway and altitude included.</summary>
    private static string DescribeClosedTrafficModifier(ClosedTrafficDeparture ct) =>
        FormatPatternModifierCanonical(
            ct.Direction == PatternDirection.Right ? "MRT" : "MLT",
            ct.RunwayId,
            ct.PatternAltitude,
            ct.PatternAltitudeText
        );

    /// <summary>
    /// Canonical text for a pattern modifier — the standalone <c>MLT</c>/<c>MRT</c>, the <c>CTO</c>
    /// closed-traffic modifier and the option clearances' modifier all take the same
    /// <c>[runway] [altitude]</c> tail (<see cref="DepartureCommandParser.ParsePatternModifierArgs"/>),
    /// so they all render through here. Every field the parser accepts is rendered: the action router
    /// re-parses this text on every run kind, and a dropped pattern runway or altitude replays as a
    /// different instruction.
    /// </summary>
    private static string FormatPatternModifierCanonical(string verb, string? runwayId, int? altitude, string? altitudeText)
    {
        var parts = new List<string> { verb };
        if (runwayId is not null)
        {
            parts.Add(runwayId);
        }

        if (altitudeText is not null)
        {
            parts.Add(altitudeText);
        }
        else if (altitude is { } feet)
        {
            parts.Add(FormatPatternAltitudeCanonical(feet));
        }

        return string.Join(' ', parts);
    }

    /// <summary>
    /// A pattern altitude for a command built in code rather than parsed, so no token was typed: the
    /// hundreds shorthand written with three digits (<c>1500</c> → <c>015</c>), because one or two
    /// digits in the first modifier slot is a runway (<see cref="Arguments.RunwayArgument"/>). Anything
    /// that is not a whole number of hundreds is written out in feet (550 as 0550). A parsed command renders its own
    /// token instead — the only faithful rendering of the AGL form, whose resolved feet (509 ft) have
    /// no numeric spelling that reads back as the same altitude.
    /// </summary>
    private static string FormatPatternAltitudeCanonical(int altitude) => AltitudeResolver.FormatHundredsToken(altitude);

    private static string FormatClearedToLandCanonical(ClearedToLandCommand cmd)
    {
        var parts = new List<string> { "CLAND" };
        if (cmd.NoDelete)
        {
            parts.Add("NODEL");
        }

        if (cmd.CautionWakeTurbulence)
        {
            parts.Add("CWT");
        }

        return string.Join(' ', parts);
    }

    private static string DescribeLuawNatural(LineUpAndWaitCommand luaw)
    {
        string msg = luaw.Runway is { } runway ? $"Runway {RunwayIdentifier.ToDisplayDesignator(runway)}, line up and wait" : "Line up and wait";
        return luaw.WithoutDelay ? $"{msg}, without delay" : msg;
    }

    private static string DescribeCtoNatural(ClearedForTakeoffCommand cto)
    {
        string msg = cto.Runway is { } runway
            ? $"Runway {RunwayIdentifier.ToDisplayDesignator(runway)}, {(cto.Immediate ? "cleared for immediate takeoff" : "cleared for takeoff")}"
            : (cto.Immediate ? "Cleared for immediate takeoff" : "Cleared for takeoff");
        msg += cto.Departure switch
        {
            DefaultDeparture => "",
            RunwayHeadingDeparture { StraightOut: true } => ", straight-out departure",
            RunwayHeadingDeparture => ", fly runway heading",
            PatternExitDeparture { ExitLeg: PatternEntryLeg.Crosswind, Direction: PatternDirection.Right } => ", right crosswind departure",
            PatternExitDeparture { ExitLeg: PatternEntryLeg.Crosswind, Direction: PatternDirection.Left } => ", left crosswind departure",
            PatternExitDeparture { ExitLeg: PatternEntryLeg.Downwind, Direction: PatternDirection.Right } => ", right downwind departure",
            PatternExitDeparture { ExitLeg: PatternEntryLeg.Downwind, Direction: PatternDirection.Left } => ", left downwind departure",
            RelativeTurnDeparture rel => $", turn {(rel.Direction == TurnDirection.Right ? "right" : "left")} {rel.Degrees} degrees",
            FlyHeadingDeparture fh when fh.Direction is TurnDirection.Right => $", turn right heading {fh.MagneticHeading.Degrees:000}",
            FlyHeadingDeparture fh when fh.Direction is TurnDirection.Left => $", turn left heading {fh.MagneticHeading.Degrees:000}",
            FlyHeadingDeparture fh => $", fly heading {fh.MagneticHeading.Degrees:000}",
            OnCourseDeparture => ", on course",
            DirectFixDeparture { Direction: TurnDirection.Left } dfd => $", turn left direct {dfd.FixName}",
            DirectFixDeparture { Direction: TurnDirection.Right } dfd => $", turn right direct {dfd.FixName}",
            DirectFixDeparture dfd => $", direct {dfd.FixName}",
            ClosedTrafficDeparture ct when ct.RunwayId is not null =>
                $", make {(ct.Direction == PatternDirection.Left ? "left" : "right")} traffic runway "
                    + RunwayIdentifier.ToDisplayDesignator(ct.RunwayId),
            ClosedTrafficDeparture ct => $", make {(ct.Direction == PatternDirection.Left ? "left" : "right")} traffic",
            OdpDeparture or VcoaDeparture => DepartureClearanceHandler.ObstacleDepartureSuffix(cto.Departure),
            _ => "",
        };
        if (cto.AssignedAltitude is not null)
        {
            msg += $", climb and maintain {cto.AssignedAltitude:N0}";
        }
        if (cto.CautionWakeTurbulence)
        {
            msg += ", caution wake turbulence";
        }
        return msg;
    }

    private static string DescribeClearedToLandNatural(ClearedToLandCommand cmd)
    {
        string msg = "Cleared to land";
        if (cmd.CautionWakeTurbulence)
        {
            msg += ", caution wake turbulence";
        }

        return msg;
    }

    private static string FormatCtoppCanonical(ClearedTakeoffPresentCommand ctopp)
    {
        if (ctopp.Departure is PresentPositionHoverDeparture hover)
        {
            return $"CTOPP{FormatCtoppHoverAltToken(hover.HoverAltitudeAglFt)}";
        }

        string suffix = ctopp.Departure switch
        {
            DefaultDeparture => "",
            FlyHeadingDeparture { Direction: TurnDirection.Right } fh => $" RH{fh.MagneticHeading.Degrees:000}",
            FlyHeadingDeparture { Direction: TurnDirection.Left } fh => $" LH{fh.MagneticHeading.Degrees:000}",
            FlyHeadingDeparture fh => $" H{fh.MagneticHeading.Degrees:000}",
            OnCourseDeparture => " OC",
            DirectFixDeparture { Direction: TurnDirection.Left } dfd => $" TLDCT {dfd.FixName}",
            DirectFixDeparture { Direction: TurnDirection.Right } dfd => $" TRDCT {dfd.FixName}",
            DirectFixDeparture dfd => $" DCT {dfd.FixName}",
            _ => "",
        };

        string alt = ctopp.AssignedAltitude is not null ? $" {AltitudeResolver.FormatFeetToken(ctopp.AssignedAltitude.Value)}" : "";

        return $"CTOPP{suffix}{ctopp.OnwardFixesText}{alt}";
    }

    /// <summary>
    /// Canonical hover-altitude token for CTOPP: "" at the default, otherwise "+0XX" AGL that
    /// round-trips through <see cref="DepartureCommandParser.ParseCtoppArg"/>.
    /// </summary>
    private static string FormatCtoppHoverAltToken(int aglFt)
    {
        if (aglFt == PresentPositionHoverDeparture.DefaultAltitudeAglFt)
        {
            return "";
        }

        return " +" + AltitudeResolver.FormatHundredsToken(aglFt);
    }

    private static string DescribeCtoppNatural(ClearedTakeoffPresentCommand ctopp)
    {
        if (ctopp.Departure is PresentPositionHoverDeparture hover)
        {
            return $"Cleared for takeoff, present position, hover and hold at {hover.HoverAltitudeAglFt:N0} feet";
        }

        string msg = "Cleared for takeoff, present position";
        msg += ctopp.Departure switch
        {
            DefaultDeparture => "",
            FlyHeadingDeparture fh when fh.Direction is TurnDirection.Right => $", turn right heading {fh.MagneticHeading.Degrees:000}",
            FlyHeadingDeparture fh when fh.Direction is TurnDirection.Left => $", turn left heading {fh.MagneticHeading.Degrees:000}",
            FlyHeadingDeparture fh => $", fly heading {fh.MagneticHeading.Degrees:000}",
            OnCourseDeparture => ", on course",
            DirectFixDeparture { Direction: TurnDirection.Left } dfd => $", turn left direct {dfd.FixName}",
            DirectFixDeparture { Direction: TurnDirection.Right } dfd => $", turn right direct {dfd.FixName}",
            DirectFixDeparture dfd => $", direct {dfd.FixName}",
            _ => "",
        };
        msg += ctopp.OnwardFixesText;
        if (ctopp.AssignedAltitude is not null)
        {
            msg += $", climb and maintain {ctopp.AssignedAltitude:N0}";
        }
        return msg;
    }

    private static string FormatGaCanonical(GoAroundCommand ga)
    {
        if (ga.TrafficPattern is PatternDirection.Left)
        {
            return "GA MLT";
        }
        if (ga.TrafficPattern is PatternDirection.Right)
        {
            return "GA MRT";
        }
        if ((ga.AssignedMagneticHeading is not null) || ga.RunwayHeading || (ga.TargetAltitude is not null))
        {
            string heading = ga.AssignedMagneticHeading?.ToDisplayString() ?? "RH";
            return ga.TargetAltitude is { } altitude ? $"GA {heading} {AltitudeResolver.FormatFeetToken(altitude)}" : $"GA {heading}";
        }
        return "GA";
    }

    private static string DescribeGaNatural(GoAroundCommand ga)
    {
        string msg = "Go around";
        if (ga.TrafficPattern is PatternDirection.Left)
        {
            msg += ", make left traffic";
        }
        else if (ga.TrafficPattern is PatternDirection.Right)
        {
            msg += ", make right traffic";
        }
        if (ga.AssignedMagneticHeading is not null)
        {
            msg += $", fly heading {ga.AssignedMagneticHeading.Value.ToDisplayString()}";
        }
        else if (ga.RunwayHeading)
        {
            msg += ", fly runway heading";
        }
        if (ga.TargetAltitude is not null)
        {
            msg += $", climb and maintain {AircraftStatusDescriber.FormatAltitudeCompact(ga.TargetAltitude.Value)}";
        }
        return msg;
    }

    private static string DescribeExtendPattern(ExtendPatternCommand cmd)
    {
        return cmd.Leg switch
        {
            PatternEntryLeg.Upwind => "EXT UPWIND",
            PatternEntryLeg.Crosswind => "EXT CROSSWIND",
            PatternEntryLeg.Downwind => "EXT DOWNWIND",
            _ => "EXT",
        };
    }

    /// <summary>
    /// ELB/ERB/ELD/ERD in canonical form: the verb, the runway, then the final distance or downwind width. A distance or width is
    /// written only after a runway, since a lone argument always parses as the runway.
    /// </summary>
    private static string DescribePatternBase(string verb, string? runwayId, double? distNm) =>
        (runwayId, distNm) switch
        {
            (null, _) => verb,
            (_, null) => $"{verb} {runwayId}",
            _ => $"{verb} {runwayId} {distNm.Value.ToString("G", CultureInfo.InvariantCulture)}",
        };

    /// <summary>
    /// The " A025" suffix of a pattern entry or CVA that carries an "at or above" altitude, as typed (the hundreds form, feet when not
    /// a whole hundred, 550 as A0550), so a described command parses back to the same floor; empty without one.
    /// </summary>
    private static string FloorToken(double? floorFt) => floorFt is { } ft ? " A" + AltitudeResolver.FormatHundredsToken((int)ft) : "";

    /// <summary>The ", at or above 2,500" clause of a pattern entry or CVA that carries an "at or above" altitude; empty without one.</summary>
    private static string FloorNatural(double? floorFt) =>
        floorFt is { } ft ? $", at or above {ft.ToString("N0", CultureInfo.InvariantCulture)}" : "";

    /// <summary>The " (3nm downwind)" suffix of an ELD/ERD that carries a downwind width; empty without one.</summary>
    private static string DownwindWidthNatural(double? widthNm) =>
        widthNm is { } w ? $" ({w.ToString("G", CultureInfo.InvariantCulture)}nm downwind)" : "";

    private static string DescribePatternEntryNatural(string legName, string? runwayId, double? distNm)
    {
        string msg = $"Enter {legName}";
        if (runwayId is not null)
        {
            msg += $", Runway {RunwayIdentifier.ToDisplayDesignator(runwayId)}";
        }

        if (distNm is not null)
        {
            msg += $" ({distNm:G}nm final)";
        }

        return msg;
    }

    private static string FormatCappCanonical(ClearedApproachCommand cmd)
    {
        var parts = new List<string> { cmd.Force ? "CAPPF" : "CAPP" };
        if (cmd.AtFix is not null)
        {
            parts.Add($"AT {cmd.AtFix}");
        }
        if (cmd.DctFix is not null)
        {
            parts.Add($"DCT {cmd.DctFix}");
        }
        if (cmd.CrossFixAltitude is not null && cmd.CrossFixAltType is not null)
        {
            string prefix = cmd.CrossFixAltType switch
            {
                CrossFixAltitudeType.AtOrAbove => "A",
                CrossFixAltitudeType.AtOrBelow => "B",
                _ => "",
            };
            parts.Add($"CFIX {prefix}{AltitudeResolver.FormatHundredsToken(cmd.CrossFixAltitude.Value)}");
        }
        if (cmd.ApproachId is not null)
        {
            parts.Add(cmd.ApproachId);
        }
        return string.Join(' ', parts);
    }

    /// <summary>
    /// A CAPP in its readback's words ("Cleared direct SUNOL, cross SUNOL at or above 3400, cleared ILS runway 28R approach"),
    /// the id that names a runway but no type as a trailing parenthetical, the force marker as another.
    /// </summary>
    private static string FormatCappNatural(ClearedApproachCommand cmd)
    {
        PilotSpeechText? approach = ApproachNameNatural(cmd.ApproachId);
        string unnamed = ((approach is null) && ApproachReadbackName.NamesRunwayButNoType(cmd.ApproachId)) ? $" ({cmd.ApproachId})" : "";
        return AircraftStatusDescriber.CapitalizeFirst(ApproachCommandHandler.ClearedApproachReadback(cmd, approach).Terminal)
            + unnamed
            + (cmd.Force ? " (forced)" : "");
    }

    /// <summary>
    /// The readback name of a typed approach id ("ILS runway 28R") or of a circling one's type and letter ("VOR A"), the id
    /// itself when no readback names it; null for no id, and for one naming a runway but no type, which reads "cleared approach".
    /// </summary>
    private static PilotSpeechText? ApproachNameNatural(string? approachId)
    {
        if (string.IsNullOrWhiteSpace(approachId))
        {
            return null;
        }

        if (ApproachReadbackName.ForShorthand(approachId) is { } typed)
        {
            return typed;
        }

        if (ApproachReadbackName.ForCirclingId(approachId) is { } circling)
        {
            return circling;
        }

        return ApproachReadbackName.NamesRunwayButNoType(approachId) ? null : new PilotSpeechText(approachId, approachId);
    }

    /// <summary>
    /// A straight-in clearance or an approach join in its readback's words ("Join the ILS runway 28R approach"), a typed airport and
    /// the force marker as trailing parentheticals.
    /// </summary>
    private static string DescribeJoinApproachNatural(CanonicalCommandType readbackType, string approachId, string? airportCode, bool forced)
    {
        PilotSpeechText name = ApproachNameNatural(approachId) ?? new PilotSpeechText(approachId, approachId);
        string text = ApproachCommandHandler.JoinApproachReadback(readbackType, name)?.Terminal ?? approachId;
        string airport = airportCode is not null ? $" (at {airportCode})" : "";
        return AircraftStatusDescriber.CapitalizeFirst(text) + airport + (forced ? " (forced)" : "");
    }

    /// <summary>
    /// An EAPP in its readback's words: "Expect visual approach runway 28R", "Expect approach runway 28R" for an id naming no type,
    /// else "Expect ILS runway 28R approach"; the id itself when no readback names it. A typed airport trails as a parenthetical.
    /// </summary>
    private static string DescribeExpectApproachNatural(ExpectApproachCommand cmd)
    {
        string airport = cmd.AirportCode is not null ? $" (at {cmd.AirportCode})" : "";
        string id = cmd.ApproachId.Trim().ToUpperInvariant();
        if (ApproachIds.TryParseVisual(id, out string? visualRunway))
        {
            return $"Expect visual approach runway {RunwayIdentifier.ToDisplayDesignator(visualRunway)}{airport}";
        }

        if (ApproachReadbackName.NamesRunwayButNoType(id) && (NavigationDatabase.ParseShorthand(id)?.Runway is { } runway))
        {
            return $"Expect approach runway {PhraseologyVerbalizer.CompactRunway(runway)}{airport}";
        }

        return (ApproachReadbackName.ForShorthand(id) ?? ApproachReadbackName.ForCirclingId(id)) is { } name
            ? $"Expect {name.Terminal} approach{airport}"
            : $"Expect {id} approach{airport}";
    }

    private static string FormatHoldCanonical(HoldingPatternCommand cmd)
    {
        string dir = cmd.Direction == TurnDirection.Left ? "L" : "R";
        if (cmd.LegLength is not { } leg)
        {
            // An omitted leg prints no leg token, so the canonical text re-parses to the command the controller typed. The entry
            // is dropped with the leg: the parser produces a null leg only for the 3-token direction form, which never carries one.
            return $"HOLDP {cmd.FixName} {cmd.InboundCourse:000} {dir}{EfcCanonical(cmd.Efc)}";
        }

        string unit = cmd.IsMinuteBased ? "M" : "";
        string entry = cmd.Entry switch
        {
            HoldingEntry.Direct => " D",
            HoldingEntry.Teardrop => " T",
            HoldingEntry.Parallel => " P",
            _ => "",
        };
        return $"HOLDP {cmd.FixName} {cmd.InboundCourse:000} {leg.ToString(CultureInfo.InvariantCulture)}{unit} {dir}{entry}{EfcCanonical(cmd.Efc)}";
    }

    /// <summary>A HOLDP's EFC in the form the controller typed (" EFC 1530" or " EFC +15"), so a replay re-converts a relative one.</summary>
    private static string EfcCanonical(HoldEfc? efc) =>
        efc switch
        {
            { MinutesFromNow: { } minutes } => $" EFC +{minutes.ToString(CultureInfo.InvariantCulture)}",
            { ZuluHhmm: { } hhmm } => $" EFC {hhmm.ToString("D4", CultureInfo.InvariantCulture)}",
            _ => "",
        };

    /// <summary>
    /// A HOLDP in its readback's words ("Hold east of SUNOL on the 270 inbound course, 10 mile leg, left turns, expect further
    /// clearance 1530"), then the RPO-only extras in one trailing parenthetical: right turns, a typed entry, and a relative EFC,
    /// which the readback states as the Zulu time it converts to at dispatch.
    /// </summary>
    private static string FormatHoldNatural(HoldingPatternCommand cmd)
    {
        string readback = PilotResponder.BuildHoldingPatternClause(cmd, cmd.Efc?.ZuluHhmm).Terminal;
        var extras = new List<string>();
        if (cmd.Direction != TurnDirection.Left)
        {
            extras.Add("right turns");
        }

        if (cmd.Entry is { } entry)
        {
            extras.Add($"{entry.ToString().ToLowerInvariant()} entry");
        }

        if (cmd.Efc is { MinutesFromNow: { } minutes })
        {
            extras.Add($"expect further clearance in {minutes.ToString(CultureInfo.InvariantCulture)} {(minutes == 1 ? "minute" : "minutes")}");
        }

        string sentence = AircraftStatusDescriber.CapitalizeFirst(readback);
        return extras.Count == 0 ? sentence : $"{sentence} ({string.Join(", ", extras)})";
    }

    private static string FormatCfixCanonical(CrossFixCommand cmd)
    {
        string prefix = cmd.AltType switch
        {
            CrossFixAltitudeType.AtOrAbove => "A",
            CrossFixAltitudeType.AtOrBelow => "B",
            _ => "",
        };
        string alt = $"{prefix}{AltitudeResolver.FormatHundredsToken(cmd.Altitude)}";
        return cmd.Speed is not null ? $"CFIX {cmd.FixName} {alt} {cmd.Speed}" : $"CFIX {cmd.FixName} {alt}";
    }

    private static string FormatCfixNatural(CrossFixCommand cmd)
    {
        string altWord = cmd.AltType switch
        {
            CrossFixAltitudeType.AtOrAbove => "at or above",
            CrossFixAltitudeType.AtOrBelow => "at or below",
            _ => "at",
        };
        string msg = $"Cross {cmd.FixName} {altWord} {cmd.Altitude:N0}";
        if (cmd.Speed is not null)
        {
            msg += $", {cmd.Speed} knots";
        }
        return msg;
    }

    private static string FormatConstrainedDctfCanonical(ConstrainedForceDirectToCommand cmd)
    {
        var parts = new List<string>(cmd.Fixes.Count);
        for (int i = 0; i < cmd.Fixes.Count; i++)
        {
            string fixStr = cmd.Fixes[i].Name;
            if (cmd.AltitudeConstraints.TryGetValue(i, out ConstrainedFixAltitude? alt))
            {
                string prefix = alt.AltType switch
                {
                    CrossFixAltitudeType.AtOrAbove => "A",
                    CrossFixAltitudeType.AtOrBelow => "B",
                    _ => "",
                };
                fixStr += $"/{prefix}{AltitudeResolver.FormatHundredsToken(alt.AltitudeFt)}";
            }
            parts.Add(fixStr);
        }
        return $"DCTF {string.Join(" ", parts)}";
    }

    private static string FormatResumeCanonical(ResumeCommand resume)
    {
        if (resume.CrossRunways.Count == 0 && resume.HoldShorts.Count == 0)
        {
            return "RES";
        }
        var parts = new List<string> { "RES" };
        if (resume.CrossRunways.Count > 0)
        {
            parts.Add("CROSS");
            parts.AddRange(resume.CrossRunways);
        }
        if (resume.HoldShorts.Count > 0)
        {
            parts.Add("HS");
            parts.AddRange(resume.HoldShorts.Select(h => h.ToCanonical()));
        }
        return string.Join(" ", parts);
    }

    /// <summary>A hold-short target as the readback names it: "runway 28R" for a runway, else "C", "C at J" or "spot 17".</summary>
    private static string HoldShortTargetNatural(HoldShortTarget target) =>
        (!target.IsSpot && !string.IsNullOrEmpty(target.Target) && CommandParser.IsRunwayArg(target.Target))
            ? $"runway {target.ToNatural()}"
            : target.ToNatural();

    private static string FormatResumeNatural(ResumeCommand resume)
    {
        if (resume.CrossRunways.Count == 0 && resume.HoldShorts.Count == 0)
        {
            return "Resume taxi";
        }
        var qualifiers = new List<string>();
        if (resume.CrossRunways.Count > 0)
        {
            qualifiers.Add($"cross {string.Join(", ", resume.CrossRunways)}");
        }
        if (resume.HoldShorts.Count > 0)
        {
            qualifiers.Add($"hold short of {string.Join(", ", resume.HoldShorts.Select(h => h.ToNatural()))}");
        }
        return $"Resume taxi ({string.Join("; ", qualifiers)})";
    }

    private static string FormatCrossCanonical(CrossRunwayCommand cross)
    {
        var parts = new List<string> { "CROSS" };
        parts.AddRange(cross.RunwayIds);
        if (cross.HoldShorts.Count > 0)
        {
            parts.Add("HS");
            parts.AddRange(cross.HoldShorts.Select(h => h.ToCanonical()));
        }

        if (cross.Expedite)
        {
            parts.Add("EXP");
        }

        return string.Join(" ", parts);
    }

    private static string FormatCrossNatural(CrossRunwayCommand cross)
    {
        string withoutDelay = cross.Expedite ? WithoutDelaySuffix : "";
        if (cross.RunwayIds.Count == 0 && cross.HoldShorts.Count == 0)
        {
            return $"Cross next hold-short{withoutDelay}";
        }
        if (cross.RunwayIds.Count == 0)
        {
            return $"Hold short of {string.Join(" and ", cross.HoldShorts.Select(h => h.ToNatural()))}";
        }

        string noun = cross.RunwayIds.Count == 1 ? "runway" : "runways";
        string runways = string.Join(" and ", cross.RunwayIds.Select(RunwayIdentifier.ToDisplayDesignator));
        string clause = $"Cross {noun} {runways}{withoutDelay}";
        if (cross.HoldShorts.Count > 0)
        {
            clause += $", hold short of {string.Join(" and ", cross.HoldShorts.Select(h => h.ToNatural()))}";
        }
        return clause;
    }

    /// <summary>
    /// Full-clearance canonical: path (with turn glyphs), parking/spot sigil, then <c>RWY</c>,
    /// <c>CROSS</c>, <c>HS</c>, and <c>NODEL</c> — in an order <c>ParseTaxiTokens</c> round-trips
    /// (the parking sigil must precede <c>CROSS</c>, whose mode would otherwise consume it;
    /// <c>NODEL</c> is position-independent).
    /// </summary>
    private static string FormatTaxiCanonical(TaxiCommand taxi, string verb)
    {
        var parts = new List<string> { verb };
        parts.AddRange(TaxiPathTokensWithHints(taxi));
        if (taxi.DestinationSpot is not null)
        {
            parts.Add($"${taxi.DestinationSpot}");
        }
        else if (taxi.DestinationParking is not null)
        {
            parts.Add($"@{taxi.DestinationParking}");
        }

        if (taxi.DestinationRunway is not null)
        {
            parts.Add("RWY");
            parts.Add(taxi.DestinationRunway);
        }

        if (taxi.CrossRunways is { Count: > 0 } crossRunways)
        {
            parts.Add("CROSS");
            parts.AddRange(crossRunways);
        }

        if (taxi.HoldShorts.Count > 0)
        {
            parts.Add("HS");
            parts.AddRange(taxi.HoldShorts.Select(h => h.ToCanonical()));
        }

        if (taxi.NoDelete)
        {
            parts.Add("NODEL");
        }

        if (taxi.Expedite)
        {
            parts.Add("EXP");
        }

        return string.Join(" ", parts);
    }

    private static string FormatTaxiNatural(TaxiCommand taxi)
    {
        string displayPath = FormatTaxiNaturalPath(taxi);
        bool hasPath = displayPath.Length > 0;

        string body;
        if (taxi.DestinationSpot is not null)
        {
            body = hasPath ? $"Taxi via {displayPath} to spot {taxi.DestinationSpot}" : $"Taxi to spot {taxi.DestinationSpot}";
        }
        else if (taxi.DestinationParking is not null)
        {
            body = hasPath ? $"Taxi via {displayPath} to parking {taxi.DestinationParking}" : $"Taxi to parking {taxi.DestinationParking}";
        }
        else if (taxi.DestinationRunway is not null)
        {
            string runway = RunwayIdentifier.ToDisplayDesignator(taxi.DestinationRunway);
            body = hasPath ? $"Taxi via {displayPath} to runway {runway}" : $"Taxi to runway {runway}";
        }
        else
        {
            body = hasPath ? $"Taxi via {displayPath}" : "Taxi";
        }

        if (taxi.CrossRunways is { Count: > 0 } crossRunways)
        {
            body += $", cross {string.Join(" and ", crossRunways.Select(RunwayIdentifier.ToDisplayDesignator))}";
        }

        if (taxi.Expedite)
        {
            body += WithoutDelaySuffix;
        }

        if (taxi.HoldShorts.Count > 0)
        {
            body += $", hold short of {string.Join(" and ", taxi.HoldShorts.Select(h => h.ToNatural()))}";
        }

        return body;
    }

    /// <summary>
    /// Re-emits the taxi path tokens with their turn-direction glyphs (<c>&gt;A</c>, <c>&lt;C</c>) so the
    /// terminal canonical round-trips the hints through the server's <c>ParseTaxiTokens</c>. Returns the
    /// bare path unchanged when no taxiway carries a hint.
    /// </summary>
    private static List<string> TaxiPathTokensWithHints(TaxiCommand taxi)
    {
        List<TurnDirection?>? hints = taxi.PathTurnHints;
        if (hints is null)
        {
            return taxi.Path;
        }

        var tokens = new List<string>(taxi.Path.Count);
        for (int i = 0; i < taxi.Path.Count; i++)
        {
            string glyph = (i < hints.Count ? hints[i] : null) switch
            {
                TurnDirection.Right => ">",
                TurnDirection.Left => "<",
                _ => "",
            };
            tokens.Add(glyph + taxi.Path[i]);
        }

        return tokens;
    }

    /// <summary>
    /// The route half of a natural-language TAXI: the cleared taxiways, each with its turn hint, and any
    /// <c>$spot</c> via said as "spot 7B" rather than shown as the raw sigil — the same word the pilot
    /// readback and the spot destination use. A spot via is set off with a comma on both sides ("via A,
    /// spot 7B, C") because it names a point on the route, not another taxiway to join: without the second
    /// comma the taxiway after it reads as part of the spot's name.
    /// </summary>
    private static string FormatTaxiNaturalPath(TaxiCommand taxi)
    {
        List<TurnDirection?>? hints = taxi.PathTurnHints;
        var body = new StringBuilder();
        bool previousWasSpot = false;
        for (int i = 0; i < taxi.Path.Count; i++)
        {
            string token = taxi.Path[i];
            if (NodeRefToken.IsNodeReference(token))
            {
                continue;
            }

            bool isSpot = HoldShortTarget.IsSpotTargetName(token);
            string display = isSpot ? $"spot {token[1..]}" : token;
            TurnDirection? hint = (hints is not null && i < hints.Count) ? hints[i] : null;

            if (body.Length > 0)
            {
                body.Append((isSpot || previousWasSpot) ? ", " : " ");
            }

            body.Append(
                hint switch
                {
                    TurnDirection.Right => $"right on {display}",
                    TurnDirection.Left => $"left on {display}",
                    _ => display,
                }
            );
            previousWasSpot = isSpot;
        }

        return body.ToString();
    }

    private static string FormatTaxiAllCanonical(TaxiAllCommand taxiAll)
    {
        if (taxiAll.DestinationSpot is not null)
        {
            return $"TAXIALL ${taxiAll.DestinationSpot}";
        }

        if (taxiAll.DestinationParking is not null)
        {
            return $"TAXIALL @{taxiAll.DestinationParking}";
        }

        return taxiAll.DestinationRunway is not null ? $"TAXIALL {taxiAll.DestinationRunway}" : "TAXIALL";
    }

    private static string FormatTaxiAllNatural(TaxiAllCommand taxiAll)
    {
        if (taxiAll.DestinationSpot is not null)
        {
            return $"Taxi all to spot {taxiAll.DestinationSpot}";
        }

        if (taxiAll.DestinationParking is not null)
        {
            return $"Taxi all to parking {taxiAll.DestinationParking}";
        }

        return taxiAll.DestinationRunway is not null
            ? $"Taxi all to runway {RunwayIdentifier.ToDisplayDesignator(taxiAll.DestinationRunway)}"
            : "Taxi all";
    }

    private static string FormatPtacCanonical(PositionTurnAltitudeClearanceCommand cmd)
    {
        string verb = cmd.Forced ? "PTACF" : "PTAC";
        string turnPrefix = cmd.Direction switch
        {
            TurnDirection.Left => "L",
            TurnDirection.Right => "R",
            _ => "",
        };
        string headingStr = cmd.MagneticHeading is { } h ? $"{turnPrefix}{h.ToDisplayInt():000}" : "PH";
        string altStr = cmd.Altitude is { } a ? AltitudeResolver.FormatFeetToken(a) : "PA";
        return cmd.ApproachId is not null ? $"{verb} {headingStr} {altStr} {cmd.ApproachId}" : $"{verb} {headingStr} {altStr}";
    }

    private static string FormatPtacNatural(PositionTurnAltitudeClearanceCommand cmd)
    {
        string headingVerb = cmd.Direction switch
        {
            TurnDirection.Left => "Turn left",
            TurnDirection.Right => "Turn right",
            _ => "Fly",
        };
        string headingPart = cmd.MagneticHeading is { } h ? $"{headingVerb} heading {h.ToDisplayInt():000}" : "Fly present heading";
        string altPart = cmd.Altitude is { } a ? $"maintain {AircraftStatusDescriber.FormatAltitudeCompact(a)}" : "maintain present altitude";
        PilotSpeechText? approach = ApproachNameNatural(cmd.ApproachId);
        string approachPart = approach is { } named ? $"cleared {named.Terminal} approach" : "cleared approach";
        string unnamed = ((approach is null) && ApproachReadbackName.NamesRunwayButNoType(cmd.ApproachId)) ? $" ({cmd.ApproachId})" : "";
        return $"{headingPart}, {altPart}, {approachPart}{unnamed}{(cmd.Forced ? " (forced)" : "")}";
    }

    private static string FormatJarrNatural(JoinStarCommand cmd)
    {
        string via = cmd.Transition is not null ? $" via {cmd.Transition}" : "";
        string runway = cmd.RunwayTransition is not null ? $", runway {RunwayIdentifier.ToDisplayDesignator(cmd.RunwayTransition)}" : "";
        return $"Join {cmd.StarId} arrival{via}{runway}";
    }

    private static string FormatCvaCanonical(ClearedVisualApproachCommand cmd)
    {
        var parts = new List<string> { cmd.Force ? "CVAF" : "CVA" };
        if (cmd.RunwayId is not null)
        {
            parts.Add(cmd.RunwayId);
        }
        if (cmd.AirportCode is not null)
        {
            parts.Add(cmd.AirportCode);
        }
        if (cmd.TrafficDirection is PatternDirection.Left)
        {
            parts.Add("LEFT");
        }
        else if (cmd.TrafficDirection is PatternDirection.Right)
        {
            parts.Add("RIGHT");
        }
        if (cmd.FollowCallsign is not null)
        {
            parts.Add($"FOLLOW {cmd.FollowCallsign}");
        }
        return string.Join(' ', parts) + FloorToken(cmd.AtOrAboveFt);
    }

    private static string FormatCvaNatural(ClearedVisualApproachCommand cmd)
    {
        string msg = (cmd.RunwayId, cmd.AirportCode) switch
        {
            ({ } runway, _) => $"Cleared visual approach runway {RunwayIdentifier.ToDisplayDesignator(runway)}",
            (null, { } airport) => $"Cleared visual approach to {airport}",
            (null, null) => "Cleared visual approach",
        };
        if (cmd.TrafficDirection is PatternDirection.Left)
        {
            msg += ", left traffic";
        }
        else if (cmd.TrafficDirection is PatternDirection.Right)
        {
            msg += ", right traffic";
        }
        if (cmd.FollowCallsign is not null)
        {
            msg += $", follow {cmd.FollowCallsign}";
        }
        return msg + FloorNatural(cmd.AtOrAboveFt);
    }

    private static string FormatTrafficAdvisoryCanonical(TrafficAdvisoryDetails details)
    {
        string basePart = $"RTIS {details.Clock} {details.Miles} {details.Direction} {details.AircraftType}";
        return details.Altitude is { } altitude ? $"{basePart} {AltitudeResolver.FormatHundredsToken(altitude)}" : basePart;
    }

    public static string FormatTrafficAdvisoryPhrase(TrafficAdvisoryDetails details)
    {
        string basePart =
            $"Traffic, {details.Clock} o'clock, {FormatMiles(details.Miles)}, {DirectionWord(details.Direction)}, "
            + FormatAircraftType(details.AircraftType);
        return details.Altitude is { } altitude ? $"{basePart}, {altitude:N0}, report it in sight." : $"{basePart}, report it in sight.";
    }

    private static string FormatTrafficRelativeCanonical(TrafficRelativeDetails details) =>
        $"RTIS {details.Position} {details.Miles} {details.AircraftType}";

    public static string FormatTrafficRelativePhrase(TrafficRelativeDetails details) =>
        $"Traffic, off your {RelativePositionWord(details.Position)}, {FormatMiles(details.Miles)}, "
        + $"{FormatVfrType(details.AircraftType)}, report it in sight.";

    private static string FormatTrafficPatternCanonical(TrafficPatternDetails details)
    {
        string side = details.Side switch
        {
            PatternDirection.Left => "L ",
            PatternDirection.Right => "R ",
            _ => "",
        };
        return $"RTIS {PatternLegToken(details.Leg)} {side}{details.Miles} {details.RunwayId} {details.AircraftType}";
    }

    public static string FormatTrafficPatternPhrase(TrafficPatternDetails details)
    {
        string side = details.Side switch
        {
            PatternDirection.Left => "left ",
            PatternDirection.Right => "right ",
            _ => "",
        };
        string runway = RunwayIdentifier.ToDisplayDesignator(details.RunwayId);
        return $"Traffic, {details.Miles}-mile {side}{PatternLegWord(details.Leg)} for runway {runway}, "
            + $"{FormatVfrType(details.AircraftType)}, report it in sight.";
    }

    public static string FormatTrafficLandmarkPhrase(TrafficLandmarkDetails details)
    {
        string name = NavigationDatabase.Instance.GetFixFriendlyName(details.FixName);
        return $"Traffic, over {name}, {FormatVfrType(details.AircraftType)}, report it in sight.";
    }

    internal static string RelativePositionWord(string position) =>
        position.ToUpperInvariant() switch
        {
            "NOSE" => "nose",
            "NR" => "nose and to the right",
            "NL" => "nose and to the left",
            "R" => "right",
            "L" => "left",
            "RR" => "right, slightly behind",
            "LR" => "left, slightly behind",
            "TAIL" => "tail",
            _ => position.ToLowerInvariant(),
        };

    private static string PatternLegToken(PatternEntryLeg leg) =>
        leg switch
        {
            PatternEntryLeg.Upwind => "UW",
            PatternEntryLeg.Crosswind => "XW",
            PatternEntryLeg.Downwind => "DW",
            PatternEntryLeg.Base => "BASE",
            PatternEntryLeg.Final => "FINAL",
            _ => "",
        };

    private static string PatternLegWord(PatternEntryLeg leg) =>
        leg switch
        {
            PatternEntryLeg.Upwind => "upwind",
            PatternEntryLeg.Crosswind => "crosswind",
            PatternEntryLeg.Downwind => "downwind",
            PatternEntryLeg.Base => "base",
            PatternEntryLeg.Final => "final",
            _ => "",
        };

    /// <summary>
    /// Renders an aircraft type for a VFR traffic call with an indefinite article. Controllers name the
    /// manufacturer concisely ("a Cessna", "a Mooney", "an Airbus") rather than the full FAA model string
    /// ("Cessna Skyhawk 172/Cutlass"), so the manufacturer wins when an FAA record exists; otherwise a bare
    /// free-text word (e.g. "CESSNA") is title-cased.
    /// </summary>
    private static string FormatVfrType(string type)
    {
        string formatted;
        FaaAircraftRecord? record = FaaAircraftDatabase.Get(type);
        if (record is not null && !string.IsNullOrWhiteSpace(record.Manufacturer))
        {
            // FAA manufacturer casing is inconsistent ("Cessna" but "MOONEY"); normalize to Title Case.
            formatted = string.Join(
                ' ',
                record
                    .Manufacturer.Trim()
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(word => char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant())
            );
        }
        else
        {
            formatted = FormatAircraftType(type);
            if (!formatted.Contains(' ') && formatted.All(char.IsLetter))
            {
                formatted = char.ToUpperInvariant(formatted[0]) + formatted[1..].ToLowerInvariant();
            }
        }

        string article = "AEIOU".Contains(char.ToUpperInvariant(formatted[0])) ? "an" : "a";
        return $"{article} {formatted}";
    }

    public static string FormatFieldAdvisoryPhrase(FieldAdvisoryDetails details) =>
        $"Field's at your {details.Clock} o'clock, {FormatMiles(details.Miles)}, report it in sight.";

    internal static string FormatSafetyAlertPhrase(SafetyAlertDetails details)
    {
        var parts = new List<string> { $"Traffic alert, {details.Clock} o'clock, {FormatMiles(details.Miles)}" };
        if (details.Turn is { } turn)
        {
            parts.Add($"advise you turn {TurnWord(turn)} immediately");
        }
        if (details.Vertical is { } vertical)
        {
            parts.Add($"advise you {VerticalWord(vertical)} immediately");
        }
        return string.Join(", ", parts) + ".";
    }

    private static string FormatReportCanonical(ReportCommand cmd) =>
        cmd.Trigger switch
        {
            ReportTrigger.Crosswind => "REPORT CROSSWIND",
            ReportTrigger.Downwind => "REPORT DOWNWIND",
            ReportTrigger.Base => "REPORT BASE",
            ReportTrigger.Final => "REPORT FINAL",
            ReportTrigger.Midfield => "REPORT MIDFIELD",
            ReportTrigger.MileFinal => $"REPORT {cmd.DistanceNm} FINAL",
            ReportTrigger.AtFix => $"REPORT {cmd.FixName}",
            ReportTrigger.ReachingAltitude => FormatReportAltitude("REPORT REACHING", cmd.AltitudeFt),
            ReportTrigger.LeavingAltitude => FormatReportAltitude("REPORT LEAVING", cmd.AltitudeFt),
            ReportTrigger.Cancel => cmd.CancelTarget switch
            {
                ReportTrigger.MileFinal => $"REPORT OFF {cmd.DistanceNm} FINAL",
                ReportTrigger.AtFix => $"REPORT OFF {cmd.FixName}",
                { } leg => $"REPORT OFF {ReportLegToken(leg)}",
                null => "REPORT OFF",
            },
            _ => "REPORT",
        };

    private static string FormatReportAltitude(string verb, int? altitudeFt) =>
        altitudeFt is { } feet ? $"{verb} {AltitudeResolver.FormatFeetToken(feet)}" : verb;

    private static string FormatReportNatural(ReportCommand cmd) =>
        cmd.Trigger switch
        {
            ReportTrigger.Crosswind => "Report turning crosswind",
            ReportTrigger.Downwind => "Report turning downwind",
            ReportTrigger.Base => "Report turning base",
            ReportTrigger.Final => "Report turning final",
            ReportTrigger.Midfield => "Report midfield downwind",
            ReportTrigger.MileFinal => $"Report {cmd.DistanceNm}-mile final",
            ReportTrigger.AtFix => $"Report at {cmd.FixName}",
            ReportTrigger.ReachingAltitude => $"Report reaching {cmd.AltitudeFt:N0}",
            ReportTrigger.LeavingAltitude => $"Report leaving {cmd.AltitudeFt:N0}",
            ReportTrigger.Cancel => cmd.CancelTarget switch
            {
                ReportTrigger.MileFinal => $"Cancel {cmd.DistanceNm}-mile final report",
                ReportTrigger.AtFix => $"Cancel report at {cmd.FixName}",
                { } leg => $"Cancel {ReportLegWord(leg)} report",
                null => "Cancel all reports",
            },
            _ => "Report",
        };

    private static string ReportLegToken(ReportTrigger leg) =>
        leg switch
        {
            ReportTrigger.Crosswind => "CROSSWIND",
            ReportTrigger.Downwind => "DOWNWIND",
            ReportTrigger.Base => "BASE",
            ReportTrigger.Final => "FINAL",
            ReportTrigger.Midfield => "MIDFIELD",
            _ => leg.ToString().ToUpperInvariant(),
        };

    private static string ReportLegWord(ReportTrigger leg) =>
        leg switch
        {
            ReportTrigger.Crosswind => "crosswind",
            ReportTrigger.Downwind => "downwind",
            ReportTrigger.Base => "base",
            ReportTrigger.Final => "final",
            ReportTrigger.Midfield => "midfield downwind",
            _ => leg.ToString().ToLowerInvariant(),
        };

    private static string FormatSafetyAlertCanonical(SafetyAlertCommand cmd)
    {
        var parts = new List<string>
        {
            "SAFAL",
            cmd.Details.Clock.ToString(CultureInfo.InvariantCulture),
            cmd.Details.Miles.ToString(CultureInfo.InvariantCulture),
        };
        if (cmd.Details.Turn is { } turn)
        {
            parts.Add(turn == SafetyAlertTurn.Left ? "L" : "R");
        }
        if (cmd.Details.Vertical is { } vertical)
        {
            parts.Add(vertical == SafetyAlertVertical.Climb ? "C" : "D");
        }
        return string.Join(' ', parts);
    }

    private static string FormatMiles(int miles) => miles == 1 ? "1 mile" : $"{miles} miles";

    internal static string DirectionWord(string direction) =>
        direction.ToUpperInvariant() switch
        {
            "N" => "northbound",
            "NE" => "northeastbound",
            "E" => "eastbound",
            "SE" => "southeastbound",
            "S" => "southbound",
            "SW" => "southwestbound",
            "W" => "westbound",
            "NW" => "northwestbound",
            _ => $"{direction.ToLowerInvariant()}bound",
        };

    private static string FormatAircraftType(string type) =>
        FaaAircraftDatabase.Get(type) is { } record
            ? FormatFaaAircraftType(record)
            : type.ToUpperInvariant() switch
            {
                "B737" or "B738" or "B739" or "B736" or "B73G" => "Boeing 737",
                "A320" or "A319" or "A321" => "Airbus A320",
                _ => type.ToUpperInvariant(),
            };

    private static string FormatFaaAircraftType(FaaAircraftRecord record)
    {
        string? manufacturer = record.Manufacturer?.Trim();
        string? model = NormalizeAircraftModel(record.ModelFaa?.Trim() ?? record.ModelBada?.Trim());
        if (string.IsNullOrWhiteSpace(model))
        {
            return record.IcaoCode.ToUpperInvariant();
        }

        if (string.IsNullOrWhiteSpace(manufacturer) || model.Contains(manufacturer, StringComparison.OrdinalIgnoreCase))
        {
            return model;
        }

        return $"{manufacturer} {model}";
    }

    private static string? NormalizeAircraftModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return model;
        }

        int dashIndex = model.IndexOf('-');
        if (dashIndex > 0 && dashIndex < model.Length - 1 && char.IsDigit(model[dashIndex - 1]) && char.IsDigit(model[dashIndex + 1]))
        {
            return model[..dashIndex];
        }

        return model;
    }

    private static string TurnWord(SafetyAlertTurn turn) => turn == SafetyAlertTurn.Left ? "left" : "right";

    private static string VerticalWord(SafetyAlertVertical vertical) => vertical == SafetyAlertVertical.Climb ? "climb" : "descend";

    /// <summary>
    /// The create-FP text carries its rules and its whole altitude so it round-trips through the parser: <c>VP</c> with
    /// an absolute altitude for a VFR plan, <c>FP</c> with the altitude as <see cref="FlightPlanAltitude.Format"/> writes it
    /// otherwise (<c>170</c>, <c>OTP/170</c>, <c>A170</c>, <c>170/SJC/110</c>), and <c>000</c> for no altitude. A single or
    /// VFR-on-top altitude off the hundred is written in feet (<c>35050</c>, <c>OTP/35050</c>), which the parser reads as
    /// feet since it is above 999.
    /// </summary>
    private static string FormatCreateFlightPlanCanonical(CreateFlightPlanCommand cmd)
    {
        if (cmd.FlightRules.Equals("VFR", StringComparison.OrdinalIgnoreCase))
        {
            return $"VP {cmd.AircraftType} {FormatVfrPlanAltitude(cmd.Altitude.CruiseFeet)} {cmd.Route}";
        }
        return $"FP {cmd.AircraftType} {FormatCreateFlightPlanAltitude(cmd.Altitude)} {cmd.Route}";
    }

    /// <summary>
    /// A VP altitude as the parser reads it back (<see cref="AltitudeResolver.Resolve"/>): feet from 1,000 up, three-digit
    /// hundreds below for a whole hundred (005 = 500 ft), exact four-digit feet for an altitude off the hundred (550 as 0550),
    /// and 0 for none.
    /// </summary>
    private static string FormatVfrPlanAltitude(int? feet) => (feet is > 0) ? AltitudeResolver.FormatFeetToken(feet.Value) : "0";

    private static string FormatCreateFlightPlanAltitude(PlannedAltitude altitude)
    {
        bool singleOrOnTop = altitude.IsSingle || altitude.IsVfrOnTop;
        if (singleOrOnTop && !altitude.IsFixQualified && (altitude.CruiseFeet is { } feet and > 999) && ((feet % 100) != 0))
        {
            return altitude.IsVfrOnTop ? $"OTP/{feet}" : $"{feet}";
        }
        string text = FlightPlanAltitude.Format(altitude);
        return text.Length == 0 ? "000" : text;
    }

    private static string DescribeCreateFlightPlanAltitude(PlannedAltitude altitude) =>
        altitude switch
        {
            { AltitudeFix: { } fix, AfterFixFeet: { } afterFixFeet } => $"{altitude.CruiseFeet ?? 0:N0} ft until {fix}, then {afterFixFeet:N0} ft",
            { IsAbove: true } => $"above {altitude.CruiseFeet ?? 0:N0} ft",
            _ => $"{altitude.CruiseFeet ?? 0:N0} ft",
        };

    private static string FormatDaCanonical(CreateAbbreviatedFlightPlanCommand cmd)
    {
        var parts = new List<string> { "DA" };
        if (cmd.BeaconCode is { } bc)
        {
            parts.Add($"{bc:D4}");
        }

        if (cmd.Scratchpad1 is not null)
        {
            parts.Add($"`{cmd.Scratchpad1}");
        }

        if (cmd.Scratchpad2 is not null)
        {
            parts.Add($"+{cmd.Scratchpad2}");
        }

        if (cmd.AircraftType is not null)
        {
            parts.Add(cmd.AircraftType);
        }

        if (cmd.CruiseAltitude is { } alt)
        {
            parts.Add($"{alt / 100:D3}");
        }

        if (cmd.FlightRules != "VFR")
        {
            parts.Add(
                cmd.FlightRules switch
                {
                    "IFR" => ".E",
                    "OTP" => ".P",
                    _ => ".V",
                }
            );
        }

        return string.Join(" ", parts);
    }

    private static string DescribeDaNatural(CreateAbbreviatedFlightPlanCommand cmd)
    {
        var parts = new List<string> { "Create abbreviated flight plan" };
        if (cmd.AircraftType is not null)
        {
            parts.Add($"type {cmd.AircraftType}");
        }

        if (cmd.CruiseAltitude is { } alt)
        {
            parts.Add($"at {alt:N0} ft");
        }

        if (cmd.FlightRules != "VFR")
        {
            parts.Add($"({cmd.FlightRules})");
        }

        return string.Join(", ", parts);
    }

    private static string DescribeClearedIntoMilitaryRoute(ClearedIntoMilitaryRouteCommand cmd)
    {
        if (cmd.AltitudeFt is not { } altitude)
        {
            return $"CMTR {cmd.Designator}";
        }

        string prefix = cmd.AtOrBelow ? "B" : "";
        return $"CMTR {cmd.Designator} {prefix}{AltitudeResolver.FormatFeetToken(altitude)}";
    }

    private static string DescribeClearedOutOfMilitaryRoute(ClearedOutOfMilitaryRouteCommand cmd)
    {
        string altitude = cmd.AltitudeFt is { } feet ? $" {AltitudeResolver.FormatFeetToken(feet)}" : "";
        string via = cmd.Route is null ? "" : $" VIA {cmd.Route}";
        return $"XMTR {cmd.Destination}{altitude}{via}";
    }

    private static string DescribeClearedOutOfMilitaryRouteNatural(ClearedOutOfMilitaryRouteCommand cmd)
    {
        string via = cmd.Route is null ? "" : $" via {cmd.Route}";
        string maintain = cmd.AltitudeFt is { } feet ? $", maintain {feet:N0}" : "";
        return $"Cleared out of the military route to {cmd.Destination}{via}{maintain}";
    }

    private static string DescribeClearedIntoMilitaryRouteNatural(ClearedIntoMilitaryRouteCommand cmd)
    {
        string route = MilitaryRouteDatabase.Normalize(cmd.Designator);
        if (cmd.AltitudeFt is not { } altitude)
        {
            return $"Cleared into {route}, maintain {route} altitudes";
        }

        return cmd.AtOrBelow ? $"Cleared into {route}, maintain at or below {altitude:N0}" : $"Cleared into {route}, maintain {altitude:N0}";
    }
}
