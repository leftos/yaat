using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Situation;

/// <summary>
/// Writes the controller's plan for after the runway (<see cref="AircraftState.TowerPlan"/>): from every command that applied,
/// through one exhaustive classification of <see cref="CanonicalCommandType"/>, and from the sim events that state that intent
/// without a command (a go-around, a full-stop touchdown, a pattern exit's completion). With no runway known it writes nothing.
/// It touches only the aircraft it is given, so a dry run on a clone writes only to the clone.
/// </summary>
public static class TowerPlanWriter
{
    private static readonly ILogger Log = SimLog.CreateLogger("TowerPlanWriter");

    /// <summary>What a command does to the plan.</summary>
    private enum PlanWrite
    {
        Nothing,
        Takeoff,
        CancelTakeoff,
        FullStop,
        Option,
        ClosedTraffic,
        PatternEntry,
        ApproachClearance,
        Vector,
        Sequence,
        Clear,
        CancelIfr,
        GoAround,
    }

    /// <summary>Writes the plan a command that applied states, after its handler ran (so the phase list holds its runway).</summary>
    /// <param name="aircraft">The aircraft the command applied to.</param>
    /// <param name="command">The command, with its modifiers (a takeoff's departure instruction, an option's traffic pattern).</param>
    public static void Apply(AircraftState aircraft, ParsedCommand command)
    {
        // An unsupported command states no intent, and has no canonical type.
        if (command is UnsupportedCommand)
        {
            return;
        }

        CanonicalCommandType type = CommandDescriber.ToCanonicalType(command);
        Write(aircraft, PlanAfter(aircraft, command, WriteOf(type)), type.ToString());
    }

    /// <summary>
    /// Writes an approach clearance's plan: a full stop, except that a landing-type or climb-out plan not yet in effect stands
    /// while its clearance does (7110.65 4-8-12: climb-out instructions apply upon completion of the approach), and closed traffic
    /// ends with an approach built anew.
    /// </summary>
    /// <param name="aircraft">The aircraft cleared for the approach.</param>
    public static void ApplyApproachClearance(AircraftState aircraft) => Write(aircraft, ApproachPlan(aircraft), "approach clearance");

    /// <summary>
    /// Writes a go-around's plan, in effect at once: VFR traffic, IFR traffic off a visual approach and traffic re-entering the
    /// pattern stay with the tower; IFR traffic flying a missed approach off an instrument approach is transferred once past the
    /// landing threshold and 1/2 mile clear (<see cref="TransferAt.PastThreshold"/>, 7110.65 4-8-12), a simplification: the
    /// transfer point of a missed approach is the facility's. A go-around that re-enters the pattern leaves closed traffic in
    /// force, also when the clearance that gave it is cancelled with the approach.
    /// </summary>
    /// <param name="aircraft">The aircraft going around.</param>
    /// <param name="reentersPattern">Whether the go-around re-enters the traffic pattern.</param>
    public static void ApplyGoAround(AircraftState aircraft, bool reentersPattern)
    {
        AfterRunway afterRunway = (reentersPattern || !IsOnAnInstrumentApproach(aircraft)) ? AfterRunway.Keep : AfterRunway.Transfer;
        TransferAt transferAt = (afterRunway == AfterRunway.Transfer) ? TransferAt.PastThreshold : TransferAt.RunwayEndHalfMile;
        bool staysInClosedTraffic = reentersPattern && (aircraft.TowerPlan is { ClosedTraffic: not ClosedTraffic.None });
        ClosedTraffic closedTraffic = staysInClosedTraffic ? ClosedTraffic.Assigned : ClosedTraffic.None;
        Write(aircraft, New(aircraft, afterRunway, transferAt, immediate: true, closedTraffic), "go-around");
    }

    /// <summary>
    /// A clearance pre-issued with a traffic pattern takes effect on the circuit its queued entry has just built: a pending keep,
    /// with that pattern's closed traffic unless closed traffic is already in force.
    /// </summary>
    /// <param name="aircraft">The aircraft whose queued pattern entry built the circuit.</param>
    public static void ApplyPreIssuedTrafficPattern(AircraftState aircraft)
    {
        ClosedTraffic closedTraffic = IsInClosedTraffic(aircraft) ? ClosedTraffic.Assigned : ClosedTraffic.WithClearance;
        Write(aircraft, PendingKeep(aircraft, closedTraffic), "pre-issued traffic pattern");
    }

    /// <summary>
    /// Clears any plan at a full-stop touchdown: the landing ends the operation (7110.65 3-8-1 NOTE 1, 4-8-11.c), so the plan
    /// never reads as a departure or an arrival on the taxiway.
    /// </summary>
    /// <param name="aircraft">The aircraft that touched down to a full stop.</param>
    public static void ApplyFullStopTouchdown(AircraftState aircraft) => Write(aircraft, null, "full-stop touchdown");

    /// <summary>
    /// A pattern exit established on its exit heading has flown past the 1/2 mile point: a transfer on the exit heading is due as
    /// a transfer about 1/2 mile beyond the runway end (<see cref="TransferAt.RunwayEndHalfMile"/>).
    /// </summary>
    /// <param name="aircraft">The aircraft whose pattern exit completed.</param>
    public static void ApplyPatternExitCompleted(AircraftState aircraft) =>
        Write(aircraft, TransferredPastTheRunwayEnd(aircraft.TowerPlan), "pattern exit completed");

    private static TowerPlan? PlanAfter(AircraftState aircraft, ParsedCommand command, PlanWrite write) =>
        write switch
        {
            PlanWrite.Nothing => aircraft.TowerPlan,
            PlanWrite.Takeoff => TakeoffPlan(aircraft, command),
            PlanWrite.CancelTakeoff or PlanWrite.Clear => null,
            PlanWrite.FullStop => FullStopPlan(aircraft),
            PlanWrite.Option => OptionPlan(aircraft, command),
            PlanWrite.ClosedTraffic => ClosedTrafficPlan(aircraft),
            PlanWrite.PatternEntry => EntryPlan(aircraft),
            PlanWrite.ApproachClearance => ApproachPlan(aircraft),
            PlanWrite.Vector => VectoredPlan(aircraft),
            PlanWrite.Sequence => aircraft.TowerPlan ?? FullStopPlan(aircraft),
            PlanWrite.CancelIfr => CancelIfrPlan(aircraft),
            PlanWrite.GoAround => GoAroundPatternPlan(aircraft, command),
            _ => throw new ArgumentOutOfRangeException(nameof(write), write, "Not a defined PlanWrite value"),
        };

    // Every member is listed and there is no discard arm, so a member added to CanonicalCommandType fails the build here (CS8509)
    // until it is classified. CS8524 only reports values outside the named members (a cast integer), which no command carries.
#pragma warning disable CS8524
    private static PlanWrite WriteOf(CanonicalCommandType type) =>
        type switch
        {
            CanonicalCommandType.ClimbMaintain => PlanWrite.Nothing,
            CanonicalCommandType.DescendMaintain => PlanWrite.Nothing,
            CanonicalCommandType.Speed => PlanWrite.Nothing,
            CanonicalCommandType.ForceSpeedFinal => PlanWrite.Nothing,
            CanonicalCommandType.Squawk => PlanWrite.Nothing,
            CanonicalCommandType.SquawkVfr => PlanWrite.Nothing,
            CanonicalCommandType.SquawkNormal => PlanWrite.Nothing,
            CanonicalCommandType.SquawkStandby => PlanWrite.Nothing,
            CanonicalCommandType.Ident => PlanWrite.Nothing,
            CanonicalCommandType.RandomSquawk => PlanWrite.Nothing,
            CanonicalCommandType.SquawkAll => PlanWrite.Nothing,
            CanonicalCommandType.SquawkNormalAll => PlanWrite.Nothing,
            CanonicalCommandType.SquawkStandbyAll => PlanWrite.Nothing,
            CanonicalCommandType.AppendDirectTo => PlanWrite.Vector,
            CanonicalCommandType.Delete => PlanWrite.Nothing,
            CanonicalCommandType.Assume => PlanWrite.Nothing,
            CanonicalCommandType.Unassume => PlanWrite.Nothing,
            CanonicalCommandType.Pause => PlanWrite.Nothing,
            CanonicalCommandType.Unpause => PlanWrite.Nothing,
            CanonicalCommandType.SimRate => PlanWrite.Nothing,
            CanonicalCommandType.Wait => PlanWrite.Nothing,
            CanonicalCommandType.WaitDistance => PlanWrite.Nothing,
            CanonicalCommandType.Timer => PlanWrite.Nothing,
            CanonicalCommandType.Bookmark => PlanWrite.Nothing,
            CanonicalCommandType.Flag => PlanWrite.Nothing,
            CanonicalCommandType.LineUpAndWait => PlanWrite.Nothing,
            CanonicalCommandType.GoAround => PlanWrite.GoAround,
            CanonicalCommandType.CancelLandingClearance => PlanWrite.Nothing,
            CanonicalCommandType.TurnCrosswind => PlanWrite.Nothing,
            CanonicalCommandType.TurnDownwind => PlanWrite.Nothing,
            CanonicalCommandType.TurnBase => PlanWrite.Nothing,
            CanonicalCommandType.ExtendPattern => PlanWrite.Nothing,
            CanonicalCommandType.MakeShortApproach => PlanWrite.Nothing,
            CanonicalCommandType.MakeLeft360 => PlanWrite.Nothing,
            CanonicalCommandType.MakeRight360 => PlanWrite.Nothing,
            CanonicalCommandType.MakeLeft270 => PlanWrite.Nothing,
            CanonicalCommandType.MakeRight270 => PlanWrite.Nothing,
            CanonicalCommandType.PatternSize => PlanWrite.Nothing,
            CanonicalCommandType.MakeNormalApproach => PlanWrite.Nothing,
            CanonicalCommandType.Cancel270 => PlanWrite.Nothing,
            CanonicalCommandType.MakeLeftSTurns => PlanWrite.Nothing,
            CanonicalCommandType.MakeRightSTurns => PlanWrite.Nothing,
            CanonicalCommandType.OffsetLeftPattern => PlanWrite.Nothing,
            CanonicalCommandType.OffsetRightPattern => PlanWrite.Nothing,
            CanonicalCommandType.Plan270 => PlanWrite.Nothing,
            CanonicalCommandType.HoldPresentPosition360Left => PlanWrite.Vector,
            CanonicalCommandType.HoldPresentPosition360Right => PlanWrite.Vector,
            CanonicalCommandType.HoldPresentPositionHover => PlanWrite.Vector,
            CanonicalCommandType.HoldAtFixLeft => PlanWrite.Vector,
            CanonicalCommandType.HoldAtFixRight => PlanWrite.Vector,
            CanonicalCommandType.HoldAtFixHover => PlanWrite.Vector,
            CanonicalCommandType.Pushback => PlanWrite.Nothing,
            CanonicalCommandType.PushbackMulti => PlanWrite.Nothing,
            CanonicalCommandType.ForcedPushback => PlanWrite.Nothing,
            CanonicalCommandType.ForcedPushbackMulti => PlanWrite.Nothing,
            CanonicalCommandType.PushbackPast => PlanWrite.Nothing,
            CanonicalCommandType.Taxi => PlanWrite.Nothing,
            CanonicalCommandType.TaxiAuto => PlanWrite.Nothing,
            CanonicalCommandType.HoldPosition => PlanWrite.Nothing,
            CanonicalCommandType.Resume => PlanWrite.Nothing,
            CanonicalCommandType.CrossRunway => PlanWrite.Nothing,
            CanonicalCommandType.HoldShort => PlanWrite.Nothing,
            CanonicalCommandType.AssignRunway => PlanWrite.Nothing,
            CanonicalCommandType.FollowGround => PlanWrite.Nothing,
            CanonicalCommandType.GiveWay => PlanWrite.Nothing,
            CanonicalCommandType.ExitLeft => PlanWrite.Nothing,
            CanonicalCommandType.ExitRight => PlanWrite.Nothing,
            CanonicalCommandType.ExitTaxiway => PlanWrite.Nothing,
            CanonicalCommandType.TaxiAll => PlanWrite.Nothing,
            CanonicalCommandType.BreakConflict => PlanWrite.Nothing,
            CanonicalCommandType.ClearRunway => PlanWrite.Nothing,
            CanonicalCommandType.Go => PlanWrite.Nothing,
            CanonicalCommandType.AirTaxi => PlanWrite.Nothing,
            CanonicalCommandType.Land => PlanWrite.Nothing,
            CanonicalCommandType.Add => PlanWrite.Nothing,
            CanonicalCommandType.SpawnNow => PlanWrite.Nothing,
            CanonicalCommandType.SpawnDelay => PlanWrite.Nothing,
            CanonicalCommandType.HoldForRelease => PlanWrite.Nothing,
            CanonicalCommandType.DisarmHoldForRelease => PlanWrite.Nothing,
            CanonicalCommandType.ReleaseDeparture => PlanWrite.Nothing,
            CanonicalCommandType.ActiveRunways => PlanWrite.Nothing,
            CanonicalCommandType.Cfr => PlanWrite.Nothing,
            CanonicalCommandType.SetActivePosition => PlanWrite.Nothing,
            CanonicalCommandType.TrackAircraft => PlanWrite.Nothing,
            CanonicalCommandType.DropTrack => PlanWrite.Nothing,
            CanonicalCommandType.InitiateHandoff => PlanWrite.Nothing,
            CanonicalCommandType.ForceHandoff => PlanWrite.Nothing,
            CanonicalCommandType.AcceptHandoff => PlanWrite.Nothing,
            CanonicalCommandType.CancelHandoff => PlanWrite.Nothing,
            CanonicalCommandType.AcceptAllHandoffs => PlanWrite.Nothing,
            CanonicalCommandType.InitiateHandoffAll => PlanWrite.Nothing,
            CanonicalCommandType.PointOut => PlanWrite.Nothing,
            CanonicalCommandType.Acknowledge => PlanWrite.Nothing,
            CanonicalCommandType.RejectPointout => PlanWrite.Nothing,
            CanonicalCommandType.RetractPointout => PlanWrite.Nothing,
            CanonicalCommandType.ConvertPointout => PlanWrite.Nothing,
            CanonicalCommandType.ForceQuicklook => PlanWrite.Nothing,
            CanonicalCommandType.ForceQuicklookClear => PlanWrite.Nothing,
            CanonicalCommandType.AcknowledgeConflictAlert => PlanWrite.Nothing,
            CanonicalCommandType.InhibitConflictAlert => PlanWrite.Nothing,
            CanonicalCommandType.SuppressConflictAlert => PlanWrite.Nothing,
            CanonicalCommandType.InhibitDuplicateBeacon => PlanWrite.Nothing,
            CanonicalCommandType.PilotReportedAltitude => PlanWrite.Nothing,
            CanonicalCommandType.LeaderDirection => PlanWrite.Nothing,
            CanonicalCommandType.JRing => PlanWrite.Nothing,
            CanonicalCommandType.Cone => PlanWrite.Nothing,
            CanonicalCommandType.GhostTrack => PlanWrite.Nothing,
            CanonicalCommandType.RepositionToLocation => PlanWrite.Nothing,
            CanonicalCommandType.RepositionMove => PlanWrite.Nothing,
            CanonicalCommandType.Annotate => PlanWrite.Nothing,
            CanonicalCommandType.Scratchpad1 => PlanWrite.Nothing,
            CanonicalCommandType.Scratchpad2 => PlanWrite.Nothing,
            CanonicalCommandType.TemporaryAltitude => PlanWrite.Nothing,
            CanonicalCommandType.Cruise => PlanWrite.Nothing,
            CanonicalCommandType.OnHandoff => PlanWrite.Nothing,
            CanonicalCommandType.OnHoldShort => PlanWrite.Nothing,
            CanonicalCommandType.OnTheGo => PlanWrite.Nothing,
            CanonicalCommandType.CancelAutoDelete => PlanWrite.Nothing,
            CanonicalCommandType.Contact => PlanWrite.Nothing,
            CanonicalCommandType.Monitor => PlanWrite.Nothing,
            CanonicalCommandType.SayStandByUnaddressed => PlanWrite.Nothing,
            CanonicalCommandType.FrequencyChangeApproved => PlanWrite.Nothing,
            CanonicalCommandType.ClearedBravoAirspace => PlanWrite.Nothing,
            CanonicalCommandType.AcknowledgePilotContact => PlanWrite.Nothing,
            CanonicalCommandType.SayAgain => PlanWrite.Nothing,
            CanonicalCommandType.SayAgainUnaddressed => PlanWrite.Nothing,
            CanonicalCommandType.CoordinationRelease => PlanWrite.Nothing,
            CanonicalCommandType.CoordinationHold => PlanWrite.Nothing,
            CanonicalCommandType.CoordinationRecall => PlanWrite.Nothing,
            CanonicalCommandType.CoordinationAcknowledge => PlanWrite.Nothing,
            CanonicalCommandType.CoordinationAutoAck => PlanWrite.Nothing,
            CanonicalCommandType.CoordinationDelete => PlanWrite.Nothing,
            CanonicalCommandType.CoordinationReorder => PlanWrite.Nothing,
            CanonicalCommandType.CoordinationModify => PlanWrite.Nothing,
            CanonicalCommandType.Say => PlanWrite.Nothing,
            CanonicalCommandType.SaySpeed => PlanWrite.Nothing,
            CanonicalCommandType.SayMach => PlanWrite.Nothing,
            CanonicalCommandType.SayExpectedApproach => PlanWrite.Nothing,
            CanonicalCommandType.SayAltitude => PlanWrite.Nothing,
            CanonicalCommandType.SayHeading => PlanWrite.Nothing,
            CanonicalCommandType.SayPosition => PlanWrite.Nothing,
            CanonicalCommandType.AppendForceDirectTo => PlanWrite.Vector,
            CanonicalCommandType.ExpectApproach => PlanWrite.Nothing,
            CanonicalCommandType.JoinStar => PlanWrite.Vector,
            CanonicalCommandType.ClearedIntoMilitaryRoute => PlanWrite.Vector,
            CanonicalCommandType.MaintainMilitaryRouteAltitudes => PlanWrite.Nothing,
            CanonicalCommandType.ClearedOutOfMilitaryRoute => PlanWrite.Nothing,
            CanonicalCommandType.SayExitFixEstimate => PlanWrite.Nothing,
            CanonicalCommandType.ClearedToConductRefueling => PlanWrite.Vector,
            CanonicalCommandType.JoinRadialInbound => PlanWrite.Vector,
            CanonicalCommandType.HoldingPattern => PlanWrite.Vector,
            CanonicalCommandType.ClimbVia => PlanWrite.Vector,
            CanonicalCommandType.DescendVia => PlanWrite.Vector,
            CanonicalCommandType.CrossFix => PlanWrite.Vector,
            CanonicalCommandType.DepartFix => PlanWrite.Vector,
            CanonicalCommandType.ListApproaches => PlanWrite.Nothing,
            CanonicalCommandType.ReportFieldInSight => PlanWrite.Nothing,
            CanonicalCommandType.ReportFieldInSightForced => PlanWrite.Nothing,
            CanonicalCommandType.ReportTrafficInSight => PlanWrite.Nothing,
            CanonicalCommandType.ReportTrafficInSightForced => PlanWrite.Nothing,
            CanonicalCommandType.Report => PlanWrite.Nothing,
            CanonicalCommandType.SafetyAlert => PlanWrite.Nothing,
            CanonicalCommandType.WakeAdvisory => PlanWrite.Nothing,
            CanonicalCommandType.ResumeNormalSpeed => PlanWrite.Nothing,
            CanonicalCommandType.ResumePublishedSpeed => PlanWrite.Nothing,
            CanonicalCommandType.ReduceToFinalApproachSpeed => PlanWrite.Nothing,
            CanonicalCommandType.DeleteSpeedRestrictions => PlanWrite.Nothing,
            CanonicalCommandType.Expedite => PlanWrite.Nothing,
            CanonicalCommandType.NormalRate => PlanWrite.Nothing,
            CanonicalCommandType.Mach => PlanWrite.Nothing,
            CanonicalCommandType.SpeedMax => PlanWrite.Nothing,
            CanonicalCommandType.ForceAltitude => PlanWrite.Vector,
            CanonicalCommandType.ForceSpeed => PlanWrite.Nothing,
            CanonicalCommandType.DeleteQueuedCommands => PlanWrite.Nothing,
            CanonicalCommandType.ShowQueuedCommands => PlanWrite.Nothing,
            CanonicalCommandType.Consolidate => PlanWrite.Nothing,
            CanonicalCommandType.ConsolidateFull => PlanWrite.Nothing,
            CanonicalCommandType.Deconsolidate => PlanWrite.Nothing,
            CanonicalCommandType.ChangeDestination => PlanWrite.Nothing,
            CanonicalCommandType.CreateFlightPlan => PlanWrite.Nothing,
            CanonicalCommandType.CreateVfrFlightPlan => PlanWrite.Nothing,
            CanonicalCommandType.CreateAbbreviatedFlightPlan => PlanWrite.Nothing,
            CanonicalCommandType.SetRemarks => PlanWrite.Nothing,
            CanonicalCommandType.Note => PlanWrite.Nothing,
            CanonicalCommandType.CancelIfr => PlanWrite.CancelIfr,
            CanonicalCommandType.StripMove => PlanWrite.Nothing,
            CanonicalCommandType.StripScan => PlanWrite.Nothing,
            CanonicalCommandType.StripDelete => PlanWrite.Nothing,
            CanonicalCommandType.StripOffset => PlanWrite.Nothing,
            CanonicalCommandType.HalfStripCreate => PlanWrite.Nothing,
            CanonicalCommandType.HalfStripAmend => PlanWrite.Nothing,
            CanonicalCommandType.HalfStripDelete => PlanWrite.Nothing,
            CanonicalCommandType.HalfStripMove => PlanWrite.Nothing,
            CanonicalCommandType.HalfStripOffset => PlanWrite.Nothing,
            CanonicalCommandType.HalfStripSlide => PlanWrite.Nothing,
            CanonicalCommandType.SeparatorCreate => PlanWrite.Nothing,
            CanonicalCommandType.SeparatorDelete => PlanWrite.Nothing,
            CanonicalCommandType.SeparatorEdit => PlanWrite.Nothing,
            CanonicalCommandType.SeparatorMove => PlanWrite.Nothing,
            CanonicalCommandType.RackSort => PlanWrite.Nothing,
            CanonicalCommandType.BlankCreate => PlanWrite.Nothing,
            CanonicalCommandType.BlankDelete => PlanWrite.Nothing,
            CanonicalCommandType.TdlsQueue => PlanWrite.Nothing,
            CanonicalCommandType.TdlsSend => PlanWrite.Nothing,
            CanonicalCommandType.TdlsWilco => PlanWrite.Nothing,
            CanonicalCommandType.TdlsDump => PlanWrite.Nothing,
            CanonicalCommandType.TdlsOpsConfig => PlanWrite.Nothing,
            CanonicalCommandType.SetTurnRate => PlanWrite.Nothing,
            CanonicalCommandType.AsdexScratchpad1 => PlanWrite.Nothing,
            CanonicalCommandType.AsdexScratchpad2 => PlanWrite.Nothing,
            CanonicalCommandType.AsdexCallsign => PlanWrite.Nothing,
            CanonicalCommandType.AsdexBeaconCode => PlanWrite.Nothing,
            CanonicalCommandType.AsdexCategory => PlanWrite.Nothing,
            CanonicalCommandType.AsdexAircraftType => PlanWrite.Nothing,
            CanonicalCommandType.AsdexFix => PlanWrite.Nothing,
            CanonicalCommandType.AsdexTagTarget => PlanWrite.Nothing,
            CanonicalCommandType.AsdexTerminate => PlanWrite.Nothing,
            CanonicalCommandType.AsdexSuspend => PlanWrite.Nothing,
            CanonicalCommandType.AsdexUnsuspend => PlanWrite.Nothing,
            CanonicalCommandType.AsdexInhibitAlerts => PlanWrite.Nothing,
            CanonicalCommandType.AsdexEnableAllAlerts => PlanWrite.Nothing,
            CanonicalCommandType.ReRouteTaxi => PlanWrite.Nothing,
            CanonicalCommandType.TaxiToParking => PlanWrite.Nothing,
            CanonicalCommandType.RemainOutsideBravo => PlanWrite.Nothing,
            CanonicalCommandType.DescendViaExceptSpeed => PlanWrite.Vector,
            CanonicalCommandType.PresentAltitude => PlanWrite.Nothing,
            CanonicalCommandType.CancelAltitudeRestriction => PlanWrite.Vector,
            CanonicalCommandType.BlankMove => PlanWrite.Nothing,
            CanonicalCommandType.ClearedForTakeoff => PlanWrite.Takeoff,
            CanonicalCommandType.ClearedTakeoffPresent => PlanWrite.Takeoff,
            CanonicalCommandType.CancelTakeoffClearance => PlanWrite.CancelTakeoff,
            CanonicalCommandType.ClearedToLand => PlanWrite.FullStop,
            CanonicalCommandType.LandAndHoldShort => PlanWrite.FullStop,
            CanonicalCommandType.ForceLanding => PlanWrite.FullStop,
            CanonicalCommandType.TouchAndGo => PlanWrite.Option,
            CanonicalCommandType.StopAndGo => PlanWrite.Option,
            CanonicalCommandType.LowApproach => PlanWrite.Option,
            CanonicalCommandType.ClearedForOption => PlanWrite.Option,
            CanonicalCommandType.MakeLeftTraffic => PlanWrite.ClosedTraffic,
            CanonicalCommandType.MakeRightTraffic => PlanWrite.ClosedTraffic,
            CanonicalCommandType.EnterLeftDownwind => PlanWrite.PatternEntry,
            CanonicalCommandType.EnterRightDownwind => PlanWrite.PatternEntry,
            CanonicalCommandType.EnterLeftCrosswind => PlanWrite.PatternEntry,
            CanonicalCommandType.EnterRightCrosswind => PlanWrite.PatternEntry,
            CanonicalCommandType.EnterLeftBase => PlanWrite.PatternEntry,
            CanonicalCommandType.EnterRightBase => PlanWrite.PatternEntry,
            CanonicalCommandType.EnterFinal => PlanWrite.PatternEntry,
            CanonicalCommandType.ClearedApproach => PlanWrite.ApproachClearance,
            CanonicalCommandType.JoinApproach => PlanWrite.ApproachClearance,
            CanonicalCommandType.ClearedApproachStraightIn => PlanWrite.ApproachClearance,
            CanonicalCommandType.JoinApproachStraightIn => PlanWrite.ApproachClearance,
            CanonicalCommandType.ClearedApproachForce => PlanWrite.ApproachClearance,
            CanonicalCommandType.JoinApproachForce => PlanWrite.ApproachClearance,
            CanonicalCommandType.JoinFinalApproachCourse => PlanWrite.ApproachClearance,
            CanonicalCommandType.PositionTurnAltitudeClearance => PlanWrite.ApproachClearance,
            CanonicalCommandType.PositionTurnAltitudeClearanceForce => PlanWrite.ApproachClearance,
            CanonicalCommandType.ClearedVisualApproach => PlanWrite.ApproachClearance,
            CanonicalCommandType.ClearedVisualApproachForce => PlanWrite.ApproachClearance,
            CanonicalCommandType.FlyHeading => PlanWrite.Vector,
            CanonicalCommandType.TurnLeft => PlanWrite.Vector,
            CanonicalCommandType.TurnRight => PlanWrite.Vector,
            CanonicalCommandType.RelativeLeft => PlanWrite.Vector,
            CanonicalCommandType.RelativeRight => PlanWrite.Vector,
            CanonicalCommandType.FlyPresentHeading => PlanWrite.Vector,
            CanonicalCommandType.ForceHeading => PlanWrite.Vector,
            CanonicalCommandType.DirectTo => PlanWrite.Vector,
            CanonicalCommandType.ForceDirectTo => PlanWrite.Vector,
            CanonicalCommandType.TurnLeftDirectTo => PlanWrite.Vector,
            CanonicalCommandType.TurnRightDirectTo => PlanWrite.Vector,
            CanonicalCommandType.JoinRadialOutbound => PlanWrite.Vector,
            CanonicalCommandType.JoinAirway => PlanWrite.Vector,
            CanonicalCommandType.OnCourse => PlanWrite.Vector,
            CanonicalCommandType.CircleAirport => PlanWrite.Sequence,
            CanonicalCommandType.Follow => PlanWrite.Sequence,
            CanonicalCommandType.FollowForce => PlanWrite.Sequence,
            CanonicalCommandType.Warp => PlanWrite.Clear,
            CanonicalCommandType.WarpGround => PlanWrite.Clear,
        };
#pragma warning restore CS8524

    /// <summary>
    /// A takeoff clearance's plan, in effect at once: closed traffic stays with the tower (AIM 4-3-3), a pattern-exit departure is
    /// transferred on its exit heading, and every other departure about 1/2 mile beyond the runway end. 7110.65 3-9-3.b.1 binds
    /// that point only for IFR, SVFR, VFR receiving radar service and TRSA VFR departures; for any other departure it is a
    /// simplification.
    /// </summary>
    private static TowerPlan? TakeoffPlan(AircraftState aircraft, ParsedCommand command) =>
        DepartureOf(command) switch
        {
            ClosedTrafficDeparture => New(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, immediate: true, ClosedTraffic.Assigned),
            PatternExitDeparture => New(aircraft, AfterRunway.Transfer, TransferAt.ExitHeading, immediate: true, ClosedTraffic.None),
            _ => New(aircraft, AfterRunway.Transfer, TransferAt.RunwayEndHalfMile, immediate: true, ClosedTraffic.None),
        };

    private static DepartureInstruction? DepartureOf(ParsedCommand command) =>
        command switch
        {
            ClearedForTakeoffCommand cto => cto.Departure,
            ClearedTakeoffPresentCommand present => present.Departure,
            _ => null,
        };

    /// <summary>
    /// A touch-and-go, stop-and-go, low approach or option, in effect after its runway operation (7110.65 3-8-2). A touch-and-go,
    /// stop-and-go or option is a VFR operation and always stays with the tower, and so does a low approach given with a traffic
    /// pattern or to an aircraft in closed traffic (<see cref="IsInClosedTraffic"/>). Any other low approach is planned by its
    /// approach (<see cref="LowApproachPlanByApproach"/>).
    /// </summary>
    private static TowerPlan? OptionPlan(AircraftState aircraft, ParsedCommand command)
    {
        ClosedTraffic closedTraffic = ClosedTrafficUnder(aircraft, command);
        if (aircraft.Phases is null)
        {
            return PreIssuedOptionPlan(aircraft, command, closedTraffic);
        }

        return ((command is LowApproachCommand) && (closedTraffic == ClosedTraffic.None))
            ? LowApproachPlanByApproach(aircraft)
            : PendingKeep(aircraft, closedTraffic);
    }

    /// <summary>
    /// The closed traffic an option-type clearance leaves in force: the one in force before it, else its own. A touch-and-go,
    /// stop-and-go or option always brings its own; a low approach only with a traffic pattern.
    /// </summary>
    private static ClosedTraffic ClosedTrafficUnder(AircraftState aircraft, ParsedCommand command)
    {
        if (IsInClosedTraffic(aircraft))
        {
            return ClosedTraffic.Assigned;
        }

        return command is LowApproachCommand { TrafficPattern: null } ? ClosedTraffic.None : ClosedTraffic.WithClearance;
    }

    private static PatternDirection? TrafficPatternOf(ParsedCommand command) =>
        command switch
        {
            TouchAndGoCommand touchAndGo => touchAndGo.TrafficPattern,
            StopAndGoCommand stopAndGo => stopAndGo.TrafficPattern,
            LowApproachCommand lowApproach => lowApproach.TrafficPattern,
            ClearedForOptionCommand option => option.TrafficPattern,
            _ => null,
        };

    /// <summary>
    /// An option-type clearance given while the pattern entry it is for is still queued. With a traffic pattern and no plan in
    /// effect, it writes its plan for the runway the clearance names, which the entry leaves standing; a plan in effect stands
    /// until the entry fires (<see cref="ApplyPreIssuedTrafficPattern"/>). A bare low approach replaces an earlier clearance's
    /// closed traffic. Any other plan stands until the entry builds the approach (<see cref="EntryPlan"/>).
    /// </summary>
    private static TowerPlan? PreIssuedOptionPlan(AircraftState aircraft, ParsedCommand command, ClosedTraffic closedTraffic) =>
        closedTraffic switch
        {
            ClosedTraffic.WithClearance
                when (TrafficPatternOf(command) is not null)
                    && !IsPlanInEffect(aircraft)
                    && PatternCommandHandler.PreIssuedClearanceRunway(aircraft) is { } runway => new TowerPlan(
                AfterRunway.Keep,
                TransferAt.RunwayEndHalfMile,
                runway,
                aircraft.RunwayOperationCount,
                Immediate: false,
                closedTraffic
            ),
            ClosedTraffic.None when aircraft.TowerPlan is { ClosedTraffic: ClosedTraffic.WithClearance } replaced => replaced with
            {
                ClosedTraffic = ClosedTraffic.None,
            },
            _ => aircraft.TowerPlan,
        };

    private static bool IsPlanInEffect(AircraftState aircraft) =>
        (aircraft.TowerPlan is { } plan) && TowerTrafficRoles.InEffect(plan, aircraft.RunwayOperationCount);

    /// <summary>
    /// Whether closed traffic is in force whatever landing-type clearance comes next: given on its own, or with a clearance
    /// whose runway operation has been flown. One given with a clearance still to be flown goes when another replaces it.
    /// </summary>
    internal static bool IsInClosedTraffic(AircraftState aircraft) =>
        aircraft.TowerPlan?.ClosedTraffic switch
        {
            ClosedTraffic.Assigned => true,
            ClosedTraffic.WithClearance => !IsPending(aircraft),
            _ => false,
        };

    /// <summary>
    /// Whether the aircraft is IFR traffic on an instrument approach: not VFR, and not on a visual approach. An IFR aircraft with
    /// no active approach counts as on an instrument approach.
    /// </summary>
    internal static bool IsOnAnInstrumentApproach(AircraftState aircraft) =>
        !aircraft.FlightPlan.IsVfr && !ApproachIds.TryParseVisual(aircraft.Phases?.ActiveApproach?.ApproachId, out _);

    /// <summary>
    /// Closed traffic (MLT/MRT) keeps the aircraft in the pattern, in effect at once; over a touch-and-go, low approach or option
    /// not yet flown it stays pending until that runway operation (7110.65 3-8-2), so "TG, MLT" and "MLT, TG" write the same plan.
    /// </summary>
    private static TowerPlan? ClosedTrafficPlan(AircraftState aircraft) =>
        New(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, immediate: !IsPending(aircraft), ClosedTraffic.Assigned);

    /// <summary>A go-around given with a traffic pattern (GA MLT) is closed traffic given on its own; any other leaves the plan.</summary>
    private static TowerPlan? GoAroundPatternPlan(AircraftState aircraft, ParsedCommand command) =>
        ((command is GoAroundCommand { TrafficPattern: not null }) && (aircraft.TowerPlan is { AfterRunway: AfterRunway.Keep } plan))
            ? plan with
            {
                ClosedTraffic = ClosedTraffic.Assigned,
            }
            : aircraft.TowerPlan;

    /// <summary>
    /// A cancelled IFR flight plan turns a low approach's transfer into a keep (the aircraft is now VFR): still pending before the
    /// threshold, in effect at once while the low approach is flown past it. Any other transfer in effect, a departure's, stands.
    /// </summary>
    private static TowerPlan? CancelIfrPlan(AircraftState aircraft) =>
        ((aircraft.TowerPlan is { AfterRunway: AfterRunway.Transfer } plan) && (IsPending(aircraft) || IsFlyingALowApproach(aircraft)))
            ? plan with
            {
                AfterRunway = AfterRunway.Keep,
                TransferAt = TransferAt.RunwayEndHalfMile,
            }
            : aircraft.TowerPlan;

    private static bool IsFlyingALowApproach(AircraftState aircraft) => aircraft.Phases?.CurrentPhase is LowApproachPhase;

    /// <summary>
    /// A pattern entry is the path of an aircraft approaching to land (AIM 4-3-2.b): a full stop, which overwrites a transfer in
    /// effect or a standing full stop (a departure brought back to land is an arrival). A landing-type plan not yet in effect
    /// and closed traffic stand, and an entry that builds a standing touch-and-go, low approach or option ending writes that
    /// clearance's plan.
    /// </summary>
    private static TowerPlan? EntryPlan(AircraftState aircraft)
    {
        if (IsPending(aircraft))
        {
            return aircraft.TowerPlan;
        }

        if (IsOptionClearance(aircraft.Phases?.LandingClearance))
        {
            return IsInClosedTraffic(aircraft) ? PendingKeep(aircraft, ClosedTraffic.Assigned) : StoredOptionPlan(aircraft);
        }

        return (aircraft.TowerPlan is { AfterRunway: AfterRunway.Keep }) ? aircraft.TowerPlan : FullStopPlan(aircraft);
    }

    private static bool IsOptionClearance(ClearanceType? clearance) =>
        clearance
            is ClearanceType.ClearedTouchAndGo
                or ClearanceType.ClearedStopAndGo
                or ClearanceType.ClearedLowApproach
                or ClearanceType.ClearedForOption;

    /// <summary>
    /// An approach clearance writes a full stop, except over a landing-type plan not yet in effect. One applied in place, which
    /// keeps the landing-type clearance, leaves that plan as it is; one that builds the approach anew drops the clearance and ends
    /// closed traffic with it, however it was given, and the aircraft is kept until its next landing-type clearance.
    /// </summary>
    private static TowerPlan? ApproachPlan(AircraftState aircraft)
    {
        if (!IsPending(aircraft))
        {
            return FullStopPlan(aircraft);
        }

        return IsOptionClearance(aircraft.Phases?.LandingClearance) ? aircraft.TowerPlan : PendingKeep(aircraft, ClosedTraffic.None);
    }

    /// <summary>
    /// The plan of the option-type clearance the phase list holds, with no closed traffic in force: a low approach's by the
    /// approach flown, a pending keep with its own closed traffic for any other.
    /// </summary>
    private static TowerPlan? StoredOptionPlan(AircraftState aircraft) =>
        (aircraft.Phases?.LandingClearance is ClearanceType.ClearedLowApproach)
            ? LowApproachPlanByApproach(aircraft)
            : PendingKeep(aircraft, ClosedTraffic.WithClearance);

    /// <summary>
    /// A low approach's plan by the approach flown, pending until its runway operation: IFR traffic on an instrument approach
    /// flies its climb-out and is transferred, on a standing climb-out's transfer point (7110.65 4-8-12 NOTE) or else about
    /// 1/2 mile beyond the runway end; VFR traffic and traffic on a visual approach stay with the tower.
    /// </summary>
    private static TowerPlan? LowApproachPlanByApproach(AircraftState aircraft) =>
        IsOnAnInstrumentApproach(aircraft)
            ? New(aircraft, AfterRunway.Transfer, StandingTransferAt(aircraft), immediate: false, ClosedTraffic.None)
            : PendingKeep(aircraft, ClosedTraffic.None);

    private static TransferAt StandingTransferAt(AircraftState aircraft) =>
        (aircraft.TowerPlan is { AfterRunway: AfterRunway.Transfer } standing) ? standing.TransferAt : TransferAt.RunwayEndHalfMile;

    private static TowerPlan? PendingKeep(AircraftState aircraft, ClosedTraffic closedTraffic) =>
        New(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, immediate: false, closedTraffic);

    /// <summary>A transfer or keep plan written by a landing-type clearance whose runway operation is still to come.</summary>
    private static bool IsPending(AircraftState aircraft) =>
        (aircraft.TowerPlan is { AfterRunway: not AfterRunway.FullStop } plan) && !TowerTrafficRoles.InEffect(plan, aircraft.RunwayOperationCount);

    private static TowerPlan? FullStopPlan(AircraftState aircraft) =>
        New(aircraft, AfterRunway.FullStop, TransferAt.RunwayEndHalfMile, immediate: false, ClosedTraffic.None);

    /// <summary>
    /// The plan after an instruction that leaves the pattern exit: the transfer point moves past the runway end only once no exit
    /// leg is pending or active. A command applied at once has cleared the list by now; a conditional one that fires leaves the
    /// exit legs to be flown, and the plan with them.
    /// </summary>
    private static TowerPlan? VectoredPlan(AircraftState aircraft) =>
        (aircraft.Phases?.Phases.Exists(phase => phase is PatternExitPhase { Status: PhaseStatus.Pending or PhaseStatus.Active }) == true)
            ? aircraft.TowerPlan
            : TransferredPastTheRunwayEnd(aircraft.TowerPlan);

    /// <summary>
    /// A transfer on the exit heading becomes a transfer about 1/2 mile beyond the runway end, once another instruction (a vector,
    /// direct, hold, route join or crossing restriction) has replaced the exit legs or the exit completes
    /// (<see cref="TransferAt.RunwayEndHalfMile"/>); any other plan stands.
    /// </summary>
    private static TowerPlan? TransferredPastTheRunwayEnd(TowerPlan? plan) =>
        plan is { AfterRunway: AfterRunway.Transfer, TransferAt: TransferAt.ExitHeading }
            ? plan with
            {
                TransferAt = TransferAt.RunwayEndHalfMile,
            }
            : plan;

    /// <summary>A plan for the aircraft's runway, stamped at its runway operations so far; the standing plan when no runway is known.</summary>
    private static TowerPlan? New(
        AircraftState aircraft,
        AfterRunway afterRunway,
        TransferAt transferAt,
        bool immediate,
        ClosedTraffic closedTraffic
    ) =>
        (aircraft.Phases?.AssignedRunway ?? aircraft.Phases?.DepartureRunway) is { } runway
            ? new TowerPlan(afterRunway, transferAt, runway, aircraft.RunwayOperationCount, immediate, closedTraffic)
            : aircraft.TowerPlan;

    private static string Describe(TowerPlan? plan) =>
        plan is null
            ? "none"
            : $"{plan.AfterRunway} {plan.TransferAt} runway {plan.Runway.Designator} at operation {plan.OperationCount}, "
                + $"immediate {plan.Immediate}, closed traffic {plan.ClosedTraffic}";

    private static void Write(AircraftState aircraft, TowerPlan? plan, string reason)
    {
        if (Equals(plan, aircraft.TowerPlan))
        {
            return;
        }

        aircraft.TowerPlan = plan;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.TowerPlanWritten(aircraft.Callsign, reason, Describe(plan));
        }
    }
}

internal static partial class TowerPlanWriterLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[TowerPlan] {Callsign}: {Reason} -> {Plan}")]
    internal static partial void TowerPlanWritten(this ILogger logger, string callsign, string reason, string plan);
}
