using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Aircraft holds at runway threshold, speed=0, heading=runway heading.
/// Requires ClearedForTakeoff clearance to advance to TakeoffPhase.
/// Stores departure instruction from CTO for TakeoffPhase.
/// </summary>
public sealed class LinedUpAndWaitingPhase : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("LinedUpAndWaitingPhase");

    public override string Name => "LinedUpAndWaiting";

    public override bool IsIdleAwaitingCommands => true;

    public override PhaseDto ToSnapshot() =>
        new LinedUpAndWaitingPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            Departure = Departure?.ToSnapshot(),
            AssignedAltitude = AssignedAltitude,
            BuiltForTakeoff = BuiltForTakeoff,
        };

    public static LinedUpAndWaitingPhase FromSnapshot(LinedUpAndWaitingPhaseDto dto)
    {
        var phase = new LinedUpAndWaitingPhase
        {
            Departure = dto.Departure is not null ? DepartureInstruction.FromSnapshot(dto.Departure) : null,
            AssignedAltitude = dto.AssignedAltitude,
            BuiltForTakeoff = dto.BuiltForTakeoff,
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
        };
        phase.RestoreRequirements(dto.Requirements);
        return phase;
    }

    /// <summary>
    /// True once the takeoff clearance has been issued (the phase's single requirement is
    /// satisfied) — the aircraft is waiting out its reaction delay, not waiting on the
    /// controller. Read by <see cref="Commands.RunwaySafetyAdvisor"/>: a lined-up aircraft with
    /// clearance in hand is anticipated separation, not a 3-9-4 "holding in position" conflict.
    /// </summary>
    public bool HasTakeoffClearance => Requirements[0].IsSatisfied;

    /// <summary>Departure instruction from CTO command.</summary>
    public DepartureInstruction? Departure { get; set; }

    /// <summary>Altitude override from CTO command.</summary>
    public int? AssignedAltitude { get; set; }

    /// <summary>
    /// True for the wait a takeoff clearance itself put in, for a type that needs time in position: the pilot was never told to wait, so it
    /// is still a departure on its way to the roll.
    /// </summary>
    public bool BuiltForTakeoff { get; internal set; }

    /// <summary>Takes the takeoff clearance back: what it gave the wait goes, and the wait is one the pilot was told of.</summary>
    public void WithdrawTakeoffClearance()
    {
        foreach (ClearanceRequirement requirement in Requirements.Where(requirement => requirement.Type == ClearanceType.ClearedForTakeoff))
        {
            requirement.IsSatisfied = false;
        }

        Departure = null;
        AssignedAltitude = null;
        BuiltForTakeoff = false;
    }

    /// <summary>
    /// Delay before the "ready, waiting on takeoff clearance" reminder fires once. Anchored at
    /// 90 seconds — the FAA's recommended interval after which the controller should reassert
    /// to a holding pilot why they are still waiting. A real pilot held silent through that
    /// window typically pings the tower right around the same threshold.
    /// </summary>
    public const double LinedUpReadyDelaySeconds = 90.0;

    public override void OnStart(PhaseContext ctx)
    {
        ctx.Aircraft.IsOnGround = true;
        // A phase that starts with its clearance already in hand completes on its first tick: a rolling
        // line-up passes through it for one sub-tick, and publishing the stop would brake the hand-off
        // speed TakeoffPhase seeds its roll clock from (a jet's taxi brake costs 1.25 kt in 0.25 s). A
        // phase actually waiting on the controller still stops the aircraft.
        if (!HasTakeoffClearance)
        {
            ctx.Targets.TargetSpeed = 0;
        }

        // Cross-runway closed traffic holds aligned with the DEPARTURE runway.
        RunwayInfo? rwy = ctx.Aircraft.Phases?.DepartureRunway ?? ctx.Runway;
        if (rwy is not null)
        {
            ctx.Targets.TargetTrueHeading = rwy.TrueHeading;
        }

        LogLinedUpAndWaiting(ctx, rwy);
    }

    /// <summary>Logs at Debug that the aircraft is lined up and waiting on its runway.</summary>
    private static void LogLinedUpAndWaiting(PhaseContext ctx, RunwayInfo? rwy)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LineUpLinedUpAndWaitingRwy(ctx.Aircraft.Callsign, rwy?.Designator ?? "?", ctx.Aircraft.Position.Lat, ctx.Aircraft.Position.Lon);
        }
    }

    public override bool OnTick(PhaseContext ctx)
    {
        // Hold position until ClearedForTakeoff is satisfied. A phase that is already satisfied completes on
        // this tick, so the stop is skipped for the same reason as OnStart: it would only brake the rolling
        // hand-off by the sub-tick it takes to leave.
        if (!HasTakeoffClearance)
        {
            ctx.Targets.TargetSpeed = 0;
        }

        if (
            !ctx.Aircraft.HasAnnouncedLinedUpReady
            && ctx.Aircraft.Phases?.DepartureClearance is null
            && (RunwaySpawnCall.RunwayOf(ctx.Aircraft) ?? ctx.Runway) is { } rwy
        )
        {
            RunwaySpawnCallKind kind = RunwaySpawnCall.Decide(
                ctx.Aircraft,
                ctx.PilotContacts.StudentWorksTowerAt(rwy.AirportId),
                RunwaySpawnCall.IsRadarStudent(ctx.PilotContacts.StudentPositionType),
                ctx.IsRunwaySpawnFieldTowered
            );
            if (ElapsedSeconds >= RunwaySpawnCall.CallPointSeconds(kind, ctx.Aircraft.Callsign))
            {
                MakeLinedUpCall(ctx, rwy, kind);
            }
        }

        return Requirements[0].IsSatisfied;
    }

    /// <summary>
    /// Leaving the position other than by the takeoff (a new taxi, a hold short, a phase list rebuilt) forgets the intersection the
    /// aircraft lined up at (<see cref="PhaseList.LineUpIntersectionTaxiway"/>), so a later takeoff clearance does not name it. The
    /// takeoff clears it itself (<see cref="TakeoffPhase"/>).
    /// </summary>
    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus)
    {
        if (endStatus != PhaseStatus.Completed)
        {
            ctx.Aircraft.Phases?.LineUpIntersectionTaxiway = null;
        }
    }

    /// <summary>
    /// The call at the lined-up call point, by the runway-spawn rules (<see cref="RunwaySpawnCall"/>); withheld while the pilot
    /// monitors the tower after a MON (<see cref="MonitoringCall"/>).
    /// </summary>
    private static void MakeLinedUpCall(PhaseContext ctx, RunwayInfo rwy, RunwaySpawnCallKind kind)
    {
        switch (kind)
        {
            case RunwaySpawnCallKind.Silent:
                return;
            case RunwaySpawnCallKind.ReleaseRequest when ctx.StudentPositionType is { } positionType:
                RunwaySpawnCall.TryRequestRelease(ctx, rwy, positionType);
                return;
            case RunwaySpawnCallKind.ReleaseRequest:
                return;
        }

        if (ctx.PilotContacts.ResolveFor(ctx.Aircraft, "TWR", rwy.AirportId, ctx.ToEligibilityContext(), false) is { } answering)
        {
            MonitoringCall.Make(ctx, answering, makesUnpromptedCall: false, () => AnnounceLinedUp(ctx, rwy, answering));
        }
    }

    private static bool AnnounceLinedUp(PhaseContext ctx, RunwayInfo rwy, PilotAnsweringPosition answering)
    {
        string facilityCallName = PilotResponder.ResolveAnsweringCallName(answering, "TWR", "tower");
        PilotSpeechText line = PilotResponder.BuildLinedUpReady(ctx.Aircraft, rwy.Designator, facilityCallName);
        PilotResponder.QueueSoloPilotTransmission(ctx.Aircraft, line, PilotTransmissionKind.Proactive, initialContact: false);
        PilotRequestTracker.RecordRequest(
            ctx.Aircraft,
            PilotPendingRequestKind.Takeoff,
            ctx.ScenarioElapsedSeconds,
            line,
            PilotRequestContext.Runway(rwy.Designator, facilityCallName)
        );
        ctx.Aircraft.HasAnnouncedLinedUpReady = true;
        answering.MarkInitialContact(ctx.Aircraft);
        return true;
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        return cmd switch
        {
            CanonicalCommandType.ClimbMaintain => CommandAcceptance.Allowed,
            CanonicalCommandType.DescendMaintain => CommandAcceptance.Allowed,
            CanonicalCommandType.PresentAltitude => CommandAcceptance.Rejected(TakeoffPhase.PresentAltitudeOnRunwayRefusal),
            CanonicalCommandType.ClearedForTakeoff => CommandAcceptance.Allowed,
            CanonicalCommandType.CancelTakeoffClearance => CommandAcceptance.Allowed,
            CanonicalCommandType.Delete => CommandAcceptance.ClearsPhase,
            _ => CommandAcceptance.Rejected("aircraft is lined up and waiting on the runway; only CTO/CTOC, CM/DM, or DEL apply"),
        };
    }

    protected override List<ClearanceRequirement> CreateRequirements() => [new ClearanceRequirement { Type = ClearanceType.ClearedForTakeoff }];
}

internal static partial class LinedUpAndWaitingPhaseLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[LineUp] {Callsign}: lined up and waiting, rwy={Rwy}, pos=({Lat:F6},{Lon:F6})")]
    internal static partial void LineUpLinedUpAndWaitingRwy(this ILogger logger, string callsign, string rwy, double lat, double lon);
}
