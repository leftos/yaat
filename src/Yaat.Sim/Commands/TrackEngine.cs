using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Coast;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Commands;

/// <summary>
/// Pure domain logic for STARS track operations. All methods mutate <see cref="AircraftState"/>
/// directly and return a <see cref="CommandResult"/>. No server-specific dependencies.
/// </summary>
public static partial class TrackEngine
{
    private static readonly ILogger Log = SimLog.CreateLogger("TrackEngine");

    public static string FormatOwner(TrackOwner owner)
    {
        string tcp;
        if ((owner.OwnerType == TrackOwnerType.Eram) && owner.SectorId is not null)
        {
            tcp = $"C{owner.SectorId}";
        }
        else if (owner.Subset is not null && owner.SectorId is not null)
        {
            tcp = $"{owner.Subset}{owner.SectorId}";
        }
        else
        {
            tcp = "";
        }

        return string.IsNullOrEmpty(tcp) ? owner.Callsign : $"{owner.Callsign} ({tcp})";
    }

    public static bool IsTrackCommand(ParsedCommand? cmd) =>
        cmd
            is TrackAircraftCommand
                or DropTrackCommand
                or InitiateHandoffCommand
                or ForceHandoffCommand
                or AcceptHandoffCommand
                or CancelHandoffCommand
                or PointOutCommand
                or AcknowledgeCommand
                or RejectPointoutCommand
                or RetractPointoutCommand
                or ConvertPointoutCommand
                or ForceQuicklookCommand
                or ForceQuicklookClearCommand
                or AcknowledgeConflictAlertCommand
                or InhibitConflictAlertCommand
                or SuppressConflictAlertCommand
                or InhibitDuplicateBeaconCommand
                or PilotReportedAltitudeCommand
                or LeaderDirectionCommand
                or JRingCommand
                or ConeCommand
                or Scratchpad1Command
                or Scratchpad2Command
                or TemporaryAltitudeCommand
                or CruiseCommand
                or OnHandoffCommand
                or SetActivePositionCommand
                or AsdexEditCommand
                or AsdexVerbCommand;

    public static bool IsStripCommand(ParsedCommand? cmd) =>
        cmd
            is StripMoveCommand
                or StripScanCommand
                or StripAnnotateCommand
                or StripDeleteCommand
                or StripOffsetCommand
                or HalfStripCreateCommand
                or HalfStripAmendCommand
                or HalfStripDeleteCommand
                or HalfStripMoveCommand
                or HalfStripOffsetCommand
                or HalfStripSlideCommand
                or SeparatorCreateCommand
                or SeparatorDeleteCommand
                or SeparatorEditCommand
                or SeparatorMoveCommand
                or RackSortCommand
                or BlankCreateCommand
                or BlankDeleteCommand
                or BlankMoveCommand;

    public static bool IsTdlsCommand(ParsedCommand? cmd) => cmd is TdlsQueueCommand or TdlsSendCommand or TdlsWilcoCommand or TdlsDumpCommand;

    public static bool IsCoordinationCommand(ParsedCommand? cmd) =>
        cmd
            is CoordinationReleaseCommand
                or CoordinationHoldCommand
                or CoordinationRecallCommand
                or CoordinationAcknowledgeCommand
                or CoordinationAutoAckCommand
                or CoordinationDeleteCommand
                or CoordinationReorderCommand
                or CoordinationModifyCommand;

    public static CommandResult NotOwnedError(AircraftState ac)
    {
        if (ac.Track.Owner is null)
        {
            return new CommandResult(false, $"{ac.Callsign} is not tracked");
        }

        string ownerDisplay = FormatOwner(ac.Track.Owner);
        return new CommandResult(false, $"{ac.Callsign} owned by {ownerDisplay}, not you — use AS to switch position, or HOF to force");
    }

    public static CommandResult HandleTrack(AircraftState ac, TrackOwner identity)
    {
        // Re-starting track on a QH-frozen track unfreezes it (7110.65 §5-2-15 "track start from frozen
        // status") and re-pairs it to the live target — even when the frozen track is still owned by the
        // acting position, which the normal already-tracked guard below would otherwise reject. A track
        // frozen but owned by a different position still cannot be stolen.
        if (ac.Eram.IsFrozen)
        {
            if (ac.Track.Owner is not null && !ac.Track.Owner.MatchesPosition(identity))
            {
                return new CommandResult(false, $"{ac.Callsign} already tracked by {ac.Track.Owner.Callsign}");
            }

            ac.Track.Owner = identity;
            ac.Eram.IsFrozen = false;
            ac.Eram.FrozenLat = null;
            ac.Eram.FrozenLon = null;
            ac.Eram.FrozenAltitude = null;
            return new CommandResult(true, $"Tracking {ac.Callsign}");
        }

        if (ac.Track.Owner is not null)
        {
            return new CommandResult(false, $"{ac.Callsign} already tracked by {ac.Track.Owner.Callsign}");
        }

        ac.Track.Owner = identity;
        return new CommandResult(true, $"Tracking {ac.Callsign}");
    }

    /// <summary>
    /// <c>TRACK [position]</c>: claims the track for the position named by <paramref name="tcpCode"/>
    /// rather than the acting identity (mirrors <c>HO [position]</c>). When <paramref name="tcpCode"/>
    /// is null this is a plain <c>TRACK</c> that claims the track for <paramref name="fallbackIdentity"/>.
    /// </summary>
    public static CommandResult HandleTrack(AircraftState ac, string? tcpCode, TrackOwner? fallbackIdentity, SimScenarioState scenario)
    {
        if (tcpCode is not null)
        {
            TrackOwner? owner = TrackResolver.ResolveTcpToOwner(scenario, tcpCode, fallbackIdentity?.FacilityId);
            return owner is null ? new CommandResult(false, $"Unknown position: {tcpCode}") : HandleTrack(ac, owner);
        }

        return fallbackIdentity is null ? new CommandResult(false, "No active position — use AS to set one") : HandleTrack(ac, fallbackIdentity);
    }

    public static CommandResult HandleDrop(AircraftState ac)
    {
        if (ac.Track.Owner is null)
        {
            return new CommandResult(false, $"{ac.Callsign} is not tracked");
        }

        ac.Track.Owner = null;
        ac.Track.HandoffPeer = null;
        ac.Track.HandoffInitiatedAt = null;
        ac.Track.HandoffRedirectedBy = null;
        // A dropped Track has no owner, so any pending accepted indicator (Oxxx/Kxxx) is meaningless and
        // would render against a null owner — clear it.
        ClearRecentHandoffAccepted(ac);
        // The previous owners' kept-open FDBs end with the track, so a later re-track does not reopen them.
        List<EramSectorKey> fdbOpen = ac.Eram.FdbOpenSectors;
        lock (fdbOpen)
        {
            fdbOpen.Clear();
        }
        // A QT coast ends with the track it coasts (QX Drop Track).
        ac.Eram.EndCoast();
        // Consume both auto-track entitlements so the next tick doesn't immediately re-acquire:
        // TickFlightPlanCreatorAutoTrack while the pilot still squawks the assigned code (bug N427MX
        // six-drop loop), and TickDeferredAutoTrack for a departure above the display floor.
        // Without this, manual TERM CTLs are silently undone every tick.
        ac.FlightPlan.CreatedByOwner = null;
        ac.Track.AirportAutoTrackConsumed = true;
        return new CommandResult(true, $"Dropped {ac.Callsign}");
    }

    public static CommandResult HandleAccept(AircraftState ac, SimScenarioState scenario)
    {
        if (ac.Track.HandoffPeer is null)
        {
            return new CommandResult(false, $"No pending handoff for {ac.Callsign}");
        }

        TrackOwner? previousOwner = ac.Track.Owner;
        ac.Track.Owner = ac.Track.HandoffPeer;
        ac.Track.HandoffPeer = null;
        ac.Track.HandoffInitiatedAt = null;
        ac.Track.HandoffRedirectedBy = null;
        ac.Track.HandoffAccepted = true;
        TuneToStudentOnAccept(ac, previousOwner, ac.Track.Owner, scenario);
        MarkPreviousOwnerRetained(ac, previousOwner, scenario);
        MarkRecentHandoffAccepted(ac, previousOwner, wasForced: false, scenario);
        return new CommandResult(true, $"Accepted {ac.Callsign}");
    }

    /// <summary>
    /// In solo training, a handoff the student accepts from another position (automatic, AI or an RPO's <c>HO</c>), or a
    /// pointout the student converts to a track (STARS <see cref="HandleConvertPointout"/>, the ERAM <c>QT</c> convert in
    /// <see cref="EramEntryEngine"/>), moves the pilot onto the student's frequency: <see cref="AircraftState.TunedPosition"/> becomes null, whatever it was
    /// (<see cref="TrackOwner.Elsewhere"/> included). Compared by callsign, never by TCP, because tower-cab positions share
    /// one. RPO rooms keep the pilot's tuning.
    /// </summary>
    internal static void TuneToStudentOnAccept(AircraftState aircraft, TrackOwner? previousOwner, TrackOwner newOwner, SimScenarioState scenario)
    {
        if (
            scenario.SoloTrainingMode
            && (scenario.StudentPosition is { } student)
            && newOwner.IsSamePositionByCallsign(student)
            && ((previousOwner is null) || !previousOwner.IsSamePositionByCallsign(student))
        )
        {
            aircraft.TunedPosition = null;
        }
    }

    /// <summary>
    /// True when auto-accept leaves a pending handoff alone because ERAM may show the track as CST: coverage-coasting, not
    /// visible on ERAM's coverage hysteresis side (below coverage, on the ground), or a QT coast track (7110.65 §5-4-5.e,
    /// §5-4-6.f.3 require verbal coordination then). An aircraft the coverage step has not yet evaluated falls back to the
    /// stateless floor check. Shared by the auto-accept timer and the controller-AI handoff watchdog so they cannot drift.
    /// </summary>
    public static bool IsAutoAcceptWithheld(AircraftState ac, NavigationDatabase navDb) =>
        ac.Eram.IsCoastTrack || ac.Eram.IsCoverageCoasting || !(ac.Eram.IsVisibleOnEramCoverage ?? DisconnectCoastRules.IsVisibleOnEram(ac, navDb));

    /// <summary>
    /// True when a CRC client works the handoff's receiving position <paramref name="peer"/>: an ERAM center whose
    /// sector is signed on, or a position whose TCP is attended or has consolidated under an attended position.
    /// Auto-accept leaves such a handoff for that controller to take. A peer that is neither an attended ERAM sector
    /// nor resolvable to an attended TCP counts as unattended. Shared by the auto-accept timer and the controller-AI
    /// handoff watchdog so they cannot drift.
    /// </summary>
    public static bool IsHandoffPeerControlledByCrc(
        TrackOwner peer,
        SimScenarioState scenario,
        Attendance attendance,
        ConsolidationState consolidation
    ) =>
        (TrackResolver.FindTcpForOwner(peer, scenario) is { } tcp && attendance.IsTcpControlledByCrc(tcp, scenario, consolidation))
        || attendance.IsEramOwnerAttended(peer);

    /// <summary>
    /// Whether <paramref name="position"/> is one the student works: the room's student position when that resolved,
    /// its student TCP when only the TCP did, or a sector whose airspace consolidates onto the student's TCP whether
    /// or not the student is connected. Shared by the auto-accept timer and the controller-AI handoff watchdog so they
    /// cannot drift.
    /// </summary>
    public static bool IsStudentWorkedPosition(
        TrackOwner? position,
        SimScenarioState scenario,
        Attendance attendance,
        ConsolidationState consolidation
    )
    {
        if (position is not { } owner)
        {
            return false;
        }

        if (scenario.StudentPosition is { } student)
        {
            if (owner.MatchesPosition(student))
            {
                return true;
            }
        }
        else if (
            (scenario.StudentTcp is { } studentTcp)
            && (owner.Subset == studentTcp.Subset)
            && string.Equals(owner.SectorId, studentTcp.SectorId, StringComparison.OrdinalIgnoreCase)
        )
        {
            return true;
        }

        return ConsolidatesOntoTheStudent(owner, scenario, attendance, consolidation);
    }

    /// <summary>
    /// Whether <paramref name="owner"/>'s airspace consolidates onto the student's TCP: the student's own TCP counts as
    /// attended here whether or not a CRC client is connected to it, so a sector folded under an unconnected student is
    /// still one the student works.
    /// </summary>
    private static bool ConsolidatesOntoTheStudent(
        TrackOwner owner,
        SimScenarioState scenario,
        Attendance attendance,
        ConsolidationState consolidation
    )
    {
        if (
            (scenario.StudentPosition is not { FacilityId: { } facilityId })
            || (scenario.StudentTcp is not { } studentTcp)
            || (scenario.ArtccConfig is not { } config)
        )
        {
            return false;
        }

        if (TrackResolver.FindTcpForOwner(owner, scenario) is not { } tcp)
        {
            return false;
        }

        Tcp? resolved = config.GetConsolidationOwner(facilityId, tcp, t => attendance.IsTcpAttended(t) || (t.Id == studentTcp.Id), consolidation);
        return (resolved is { } consolidationOwner) && (consolidationOwner.Id == studentTcp.Id);
    }

    /// <summary>
    /// Flags the previous owner's STARS <c>SharedState</c> entry as previously-owned so that, after a
    /// handoff is accepted, that controller's datablock stays a white FDB (CRC's <c>WasPreviouslyOwned</c>
    /// semantics) until they slew to acknowledge — instead of dropping straight to an unowned green PDB.
    /// No-op when the previous owner has no resolvable TCP. Shared by the manual accept path
    /// (<see cref="HandleAccept"/>), the accept-all path, and the auto-accept timer so they cannot drift.
    /// </summary>
    public static void MarkPreviousOwnerRetained(AircraftState ac, TrackOwner? previousOwner, SimScenarioState scenario)
    {
        Tcp? previousTcp = previousOwner is not null ? TrackResolver.FindTcpForOwner(previousOwner, scenario) : null;
        if (previousTcp is null)
        {
            return;
        }

        if (!ac.Stars.SharedState.TryGetValue(previousTcp.Id, out StarsTrackSharedState? shared))
        {
            shared = new StarsTrackSharedState();
        }

        shared.WasPreviouslyOwned = true;
        ac.Stars.SharedState[previousTcp.Id] = shared;
    }

    /// <summary>
    /// Records the ERAM Field-E accepted indicator on the previous owner: after a handoff is accepted or the owner
    /// retracts its own handoff (<paramref name="wasForced"/> = false → <c>Oxxx</c>), or the Track is force-taken by a
    /// handoff override or a <c>QT /OK</c> take (<paramref name="wasForced"/> = true → <c>Kxxx</c>), the previous
    /// owner's FDB shows the current owner's sector for a transient window (docs/crc/eram.md §Data Blocks). An ERAM previous owner also keeps
    /// its full data block: its sector is added to <see cref="AircraftEramState.FdbOpenSectors"/>, so the
    /// block stays an FDB until that sector cycles it back to an LDB with the bare-FLID implied command
    /// (docs/crc/eram.md §Changing Data Block Types). No-op when there was no previous owner (nothing to
    /// confirm). The 30 s indicator window is enforced by the CRC broadcast against
    /// <see cref="AircraftEramState.RecentHandoffAcceptedAtSeconds"/>; the ERAM-only rendering means STARS
    /// previous owners are simply never matched by an ERAM subscriber. Shared by the manual accept,
    /// accept-all, auto-accept, and force paths so they cannot drift.
    /// </summary>
    public static void MarkRecentHandoffAccepted(AircraftState ac, TrackOwner? previousOwner, bool wasForced, SimScenarioState scenario)
    {
        if (previousOwner is null)
        {
            return;
        }

        ac.Eram.RecentHandoffPreviousOwner = previousOwner;
        ac.Eram.RecentHandoffWasForced = wasForced;
        ac.Eram.RecentHandoffAcceptedAtSeconds = scenario.ElapsedSeconds;
        KeepFdbOpenForPreviousOwner(ac, previousOwner);
    }

    private static void KeepFdbOpenForPreviousOwner(AircraftState ac, TrackOwner previousOwner)
    {
        if (previousOwner is not { OwnerType: TrackOwnerType.Eram, FacilityId: { } facility, SectorId: { } sector })
        {
            return;
        }

        var key = new EramSectorKey(facility, sector);
        List<EramSectorKey> open = ac.Eram.FdbOpenSectors;
        lock (open)
        {
            if (!open.Contains(key))
            {
                open.Add(key);
            }
        }
    }

    /// <summary>Clears the ERAM accepted indicator (see <see cref="MarkRecentHandoffAccepted"/>).</summary>
    public static void ClearRecentHandoffAccepted(AircraftState ac)
    {
        ac.Eram.RecentHandoffPreviousOwner = null;
        ac.Eram.RecentHandoffWasForced = false;
        ac.Eram.RecentHandoffAcceptedAtSeconds = null;
    }

    /// <summary>
    /// Retracts the owner's outbound handoff. An ERAM initiator is recorded as the recent-handoff previous owner, so its
    /// FDB shows the <c>O</c> indicator with its own sector: CRC prints the owner's sector in Field E, never the peer's.
    /// A STARS owner's retract leaves the ERAM indicator as it is.
    /// </summary>
    public static CommandResult HandleCancel(AircraftState ac, SimScenarioState scenario)
    {
        if (ac.Track.Owner is null || ac.Track.HandoffPeer is null)
        {
            return new CommandResult(false, $"No pending outbound handoff for {ac.Callsign}");
        }

        ac.Track.HandoffPeer = null;
        ac.Track.HandoffInitiatedAt = null;
        ac.Track.HandoffRedirectedBy = null;
        if (ac.Track.Owner.OwnerType == TrackOwnerType.Eram)
        {
            MarkRecentHandoffAccepted(ac, ac.Track.Owner, wasForced: false, scenario);
        }
        return new CommandResult(true, $"Cancelled handoff for {ac.Callsign}");
    }

    public static CommandResult HandleAcknowledge(AircraftState ac)
    {
        if (ac.Track.Pointout is null || !ac.Track.Pointout.IsPending)
        {
            return new CommandResult(false, $"No pending pointout for {ac.Callsign}");
        }

        AcceptIncomingPointout(ac);
        return new CommandResult(true, $"Acknowledged {ac.Callsign}");
    }

    /// <summary>
    /// Marks the pending incoming pointout as accepted and sets the recipient's
    /// <see cref="StarsTrackSharedState.IsRecentlyAcceptedIncomingPointout"/> flag. CRC keeps the
    /// recipient's data block yellow (forced full) from the moment they slew to accept until they slew
    /// a second time to clear; that transient window is carried entirely by this per-TCP flag, which
    /// CRC reads back from the track DTO and never originates locally. Setting it here keeps the
    /// accepted pointout yellow on both CRC and YAAT's Scope until the recipient dismisses it
    /// (see <see cref="ClearDismissedIncomingPointout"/>).
    /// </summary>
    private static void AcceptIncomingPointout(AircraftState ac)
    {
        StarsPointout pointout = ac.Track.Pointout!;
        pointout.Status = StarsPointoutStatus.Accepted;

        string recipientId = pointout.Recipient.Id;
        if (!ac.Stars.SharedState.TryGetValue(recipientId, out StarsTrackSharedState? shared))
        {
            shared = new StarsTrackSharedState();
            ac.Stars.SharedState[recipientId] = shared;
        }

        shared.IsRecentlyAcceptedIncomingPointout = true;
    }

    public static CommandResult HandlePointOut(AircraftState ac, Tcp targetTcp, Tcp senderTcp, double elapsedSeconds)
    {
        if (ac.Track.Owner is null)
        {
            return new CommandResult(false, $"{ac.Callsign} is not tracked");
        }

        if (ac.Track.Pointout is { IsPending: true })
        {
            return new CommandResult(false, $"Pointout already pending for {ac.Callsign}");
        }

        ac.Track.Pointout = new StarsPointout(targetTcp, senderTcp) { InitiatedAt = elapsedSeconds };
        return new CommandResult(true, $"Point out {ac.Callsign} to {targetTcp}");
    }

    public static CommandResult HandlePointOutNoArgs(AircraftState ac, TrackOwner identity)
    {
        switch (ClassifyPointoutActor(ac, identity))
        {
            case PointOutActor.Recipient:
                AcceptIncomingPointout(ac);
                return new CommandResult(true, $"Acknowledged {ac.Callsign}");
            case PointOutActor.Sender:
                ac.Track.Pointout = null;
                return new CommandResult(true, $"Retracted pointout for {ac.Callsign}");
            default:
                return new CommandResult(false, $"No pending pointout for {ac.Callsign}");
        }
    }

    /// <summary>
    /// Which side of a non-accepted point-out <paramref name="identity"/> is on: its recipient (only while the
    /// point-out is pending), its sender (a pending or rejected outbound point-out), or neither. A bare
    /// <c>PO</c> and its acknowledge/retract handler both decide with this one test.
    /// </summary>
    private static PointOutActor ClassifyPointoutActor(AircraftState ac, TrackOwner identity)
    {
        if (ac.Track.Pointout is not { IsAccepted: false } pointout)
        {
            return PointOutActor.None;
        }

        string tcpStr = $"{identity.Subset}{identity.SectorId}";
        if (pointout.IsPending && (pointout.Recipient.ToString() == tcpStr))
        {
            return PointOutActor.Recipient;
        }

        return (pointout.Sender.ToString() == tcpStr) ? PointOutActor.Sender : PointOutActor.None;
    }

    private enum PointOutActor
    {
        None,
        Recipient,
        Sender,
    }

    public static CommandResult HandleScratchpad1(AircraftState ac, string text, int maxLength)
    {
        bool isClearing = string.IsNullOrEmpty(text);

        if (isClearing && ac.Stars.WasScratchpad1Cleared)
        {
            // Undo: clear again restores previous
            ac.Stars.Scratchpad1 = ac.Stars.PreviousScratchpad1;
            ac.Stars.WasScratchpad1Cleared = string.IsNullOrEmpty(ac.Stars.PreviousScratchpad1);
            return new CommandResult(true, $"SP1: {ac.Stars.Scratchpad1}");
        }

        if (!isClearing && text == ac.Stars.Scratchpad1)
        {
            // Toggle: same value restores previous
            ac.Stars.Scratchpad1 = ac.Stars.PreviousScratchpad1;
            ac.Stars.WasScratchpad1Cleared = string.IsNullOrEmpty(ac.Stars.PreviousScratchpad1);
            return new CommandResult(true, $"SP1: {ac.Stars.Scratchpad1}");
        }

        if (!isClearing && text.Length > maxLength)
        {
            // STARS rejects an over-length scratchpad entry; leave the current value unchanged.
            return new CommandResult(false, "FORMAT");
        }

        ac.Stars.PreviousScratchpad1 = ac.Stars.Scratchpad1;
        ac.Stars.Scratchpad1 = text;
        ac.Stars.WasScratchpad1Cleared = isClearing;
        return new CommandResult(true, $"SP1: {text}");
    }

    /// <summary>
    /// Apply an ASDE-X display-field override typed at the YAAT terminal (<c>ASDXSP1</c> and its family) to
    /// <c>AircraftStarsState</c>. An empty <paramref name="text"/> is how the typed form clears the override (the
    /// DTO then falls back to the scenario/derived value); every other value is written as given.
    /// </summary>
    public static CommandResult HandleAsdexEdit(AircraftState ac, AsdexEditField field, string text) =>
        SetAsdexField(ac, field, string.IsNullOrEmpty(text) ? null : text);

    /// <summary>
    /// Write one ASDE-X display-field override exactly as given: null clears it, and any other value — the empty
    /// string included — is stored as written. The typed form maps its empty argument to null before it gets here;
    /// a CRC <c>EditDbFields</c> mutation echoes the whole displayed row back, so an empty field there is the value
    /// the controller is looking at, not a request to clear the override.
    /// </summary>
    public static CommandResult SetAsdexField(AircraftState ac, AsdexEditField field, string? value)
    {
        switch (field)
        {
            case AsdexEditField.Scratchpad1:
                ac.Stars.AsdexScratchpad1 = value;
                return new CommandResult(true, $"ASDX SP1: {value ?? "(cleared)"}");
            case AsdexEditField.Scratchpad2:
                ac.Stars.AsdexScratchpad2 = value;
                return new CommandResult(true, $"ASDX SP2: {value ?? "(cleared)"}");
            case AsdexEditField.Callsign:
                ac.Stars.AsdexCallsignOverride = value;
                return new CommandResult(true, $"ASDX CS: {value ?? "(cleared)"}");
            case AsdexEditField.BeaconCode:
                ac.Stars.AsdexBeaconCodeOverride = value;
                return new CommandResult(true, $"ASDX BCN: {value ?? "(cleared)"}");
            case AsdexEditField.Category:
                ac.Stars.AsdexCategoryOverride = value;
                return new CommandResult(true, $"ASDX CAT: {value ?? "(cleared)"}");
            case AsdexEditField.AircraftType:
                ac.Stars.AsdexAircraftTypeOverride = value;
                return new CommandResult(true, $"ASDX TYPE: {value ?? "(cleared)"}");
            case AsdexEditField.Fix:
                ac.Stars.AsdexFixOverride = value;
                return new CommandResult(true, $"ASDX FIX: {value ?? "(cleared)"}");
            default:
                return new CommandResult(false, $"Unknown ASDE-X field '{field}'");
        }
    }

    /// <summary>
    /// Apply an ASDE-X per-aircraft verb (Tag/Terminate/Suspend/Unsuspend/InhibitAlerts) to
    /// <c>AircraftStarsState</c>. Tag clears the terminated bit (CRC's untermination path).
    /// Server-side <c>CrcBroadcastService</c> reads these bits to filter visibility / status.
    /// </summary>
    public static CommandResult HandleAsdexVerb(AircraftState ac, AsdexVerb verb)
    {
        switch (verb)
        {
            case AsdexVerb.Tag:
                ac.Stars.AsdexTerminated = false;
                return new CommandResult(true, $"ASDX TAG: {ac.Callsign}");
            case AsdexVerb.Terminate:
                ac.Stars.AsdexTerminated = true;
                return new CommandResult(true, $"ASDX TERM: {ac.Callsign}");
            case AsdexVerb.Suspend:
                ac.Stars.AsdexSuspended = true;
                return new CommandResult(true, $"ASDX SUSP: {ac.Callsign}");
            case AsdexVerb.Unsuspend:
                ac.Stars.AsdexSuspended = false;
                return new CommandResult(true, $"ASDX UNSUSP: {ac.Callsign}");
            case AsdexVerb.InhibitAlerts:
                ac.Stars.AsdexAlertsInhibited = true;
                return new CommandResult(true, $"ASDX INHIB: {ac.Callsign}");
            default:
                return new CommandResult(false, $"Unknown ASDE-X verb '{verb}'");
        }
    }

    /// <summary>
    /// The SAID twin of <see cref="SetAsdexField"/>: write one SAAB SAID display-field override exactly as given.
    /// SAID has no typed terminal form, so a CRC <c>EditSaabSaidDbFields</c> mutation is the only caller and the
    /// value is always stored as written; null clears the override the way the ASDE-X writer's does.
    /// </summary>
    public static CommandResult SetSaidField(AircraftState ac, SaidEditField field, string? value)
    {
        switch (field)
        {
            case SaidEditField.Scratchpad1:
                ac.Stars.SaidScratchpad1 = value;
                return new CommandResult(true, $"SAID SP1: {value ?? "(cleared)"}");
            case SaidEditField.Scratchpad2:
                ac.Stars.SaidScratchpad2 = value;
                return new CommandResult(true, $"SAID SP2: {value ?? "(cleared)"}");
            case SaidEditField.Callsign:
                ac.Stars.SaidCallsignOverride = value;
                return new CommandResult(true, $"SAID CS: {value ?? "(cleared)"}");
            case SaidEditField.BeaconCode:
                ac.Stars.SaidBeaconCodeOverride = value;
                return new CommandResult(true, $"SAID BCN: {value ?? "(cleared)"}");
            case SaidEditField.Category:
                ac.Stars.SaidCategoryOverride = value;
                return new CommandResult(true, $"SAID CAT: {value ?? "(cleared)"}");
            case SaidEditField.AircraftType:
                ac.Stars.SaidAircraftTypeOverride = value;
                return new CommandResult(true, $"SAID TYPE: {value ?? "(cleared)"}");
            case SaidEditField.Fix:
                ac.Stars.SaidFixOverride = value;
                return new CommandResult(true, $"SAID FIX: {value ?? "(cleared)"}");
            default:
                return new CommandResult(false, $"Unknown SAID field '{field}'");
        }
    }

    /// <summary>
    /// The SAID twin of <see cref="HandleAsdexVerb"/>: a per-aircraft verb (Tag/Terminate/Suspend/Unsuspend) on the
    /// <c>Said*</c> bits. Tag clears the terminated bit (CRC's untermination path). SAID carries no safety logic, so
    /// there is no alert inhibit here.
    /// </summary>
    public static CommandResult HandleSaidVerb(AircraftState ac, SaidVerb verb)
    {
        switch (verb)
        {
            case SaidVerb.Tag:
                ac.Stars.SaidTerminated = false;
                return new CommandResult(true, $"SAID TAG: {ac.Callsign}");
            case SaidVerb.Terminate:
                ac.Stars.SaidTerminated = true;
                return new CommandResult(true, $"SAID TERM: {ac.Callsign}");
            case SaidVerb.Suspend:
                ac.Stars.SaidSuspended = true;
                return new CommandResult(true, $"SAID SUSP: {ac.Callsign}");
            case SaidVerb.Unsuspend:
                ac.Stars.SaidSuspended = false;
                return new CommandResult(true, $"SAID UNSUSP: {ac.Callsign}");
            default:
                return new CommandResult(false, $"Unknown SAID verb '{verb}'");
        }
    }

    public static CommandResult HandleScratchpad2(AircraftState ac, string text, int maxLength)
    {
        bool isClearing = string.IsNullOrEmpty(text);

        if (isClearing && string.IsNullOrEmpty(ac.Stars.Scratchpad2))
        {
            // Undo: clear again restores previous
            ac.Stars.Scratchpad2 = ac.Stars.PreviousScratchpad2;
            return new CommandResult(true, $"SP2: {ac.Stars.Scratchpad2}");
        }

        if (!isClearing && text == ac.Stars.Scratchpad2)
        {
            // Toggle: same value restores previous
            ac.Stars.Scratchpad2 = ac.Stars.PreviousScratchpad2;
            return new CommandResult(true, $"SP2: {ac.Stars.Scratchpad2}");
        }

        if (!isClearing && text.Length > maxLength)
        {
            // STARS rejects an over-length scratchpad entry; leave the current value unchanged.
            return new CommandResult(false, "FORMAT");
        }

        ac.Stars.PreviousScratchpad2 = ac.Stars.Scratchpad2;
        ac.Stars.Scratchpad2 = text;
        return new CommandResult(true, $"SP2: {text}");
    }

    public static CommandResult HandleTemporaryAltitude(AircraftState ac, int altHundreds)
    {
        // 0 is the clear sentinel (CRC "M Δ000", RPO bare/0 TA): CRC blanks the FDB
        // altitude line only when the wire value is null, so a stored 0 renders "A000".
        ac.Stars.TemporaryAltitude = altHundreds == 0 ? null : altHundreds;
        return new CommandResult(true, altHundreds == 0 ? "Temp alt cleared" : $"Temp alt: {altHundreds * 100}");
    }

    public static CommandResult HandleCruise(AircraftState ac, int altHundreds)
    {
        int feet = altHundreds * 100;
        // Preserve the existing altitude notation (VFR-on-top vs plain VFR vs IFR) while updating the value.
        ac.FlightPlan.Altitude =
            ac.FlightPlan.Altitude.IsVfrOnTop ? PlannedAltitude.Otp(feet)
            : ac.FlightPlan.IsVfr ? PlannedAltitude.Vfr(feet)
            : PlannedAltitude.Ifr(feet);
        return new CommandResult(true, $"Cruise: {feet}");
    }

    public static CommandResult HandleOnHandoff(AircraftState ac)
    {
        ac.Track.OnHandoff = !ac.Track.OnHandoff;
        string state = ac.Track.OnHandoff ? "on" : "off";
        return new CommandResult(true, $"On-handoff {state} for {ac.Callsign}");
    }

    public static CommandResult HandleRejectPointout(AircraftState ac)
    {
        if (ac.Track.Pointout is null || !ac.Track.Pointout.IsPending)
        {
            return new CommandResult(false, $"No pending pointout for {ac.Callsign}");
        }

        ac.Track.Pointout.Status = StarsPointoutStatus.Rejected;
        return new CommandResult(true, $"Rejected pointout for {ac.Callsign}");
    }

    public static CommandResult HandleRetractPointout(AircraftState ac)
    {
        // Pending: the sender retracts. Rejected: the sender dismisses the flashing UN indication —
        // CRC forwards the sender's slew for both states expecting the pointout to clear.
        if (ac.Track.Pointout is null || ac.Track.Pointout.IsAccepted)
        {
            return new CommandResult(false, $"No pending pointout for {ac.Callsign}");
        }

        ac.Track.Pointout = null;
        return new CommandResult(true, $"Retracted pointout for {ac.Callsign}");
    }

    /// <summary>
    /// Drops a completed incoming point-out from sim state when the recipient dismisses the
    /// just-accepted track. CRC's <c>IsRecentlyAcceptedIncomingPointout</c> flag flips true-&gt;false
    /// on the recipient's slew-to-clear gesture; at that point the accepted point-out has served its
    /// purpose and should not linger in sim state. <paramref name="recipientTcpId"/> is the
    /// <see cref="Tcp.Id"/> (ULID) of the position whose shared state changed — matched against
    /// <see cref="StarsPointout.Recipient"/> so an unrelated position's update is ignored. The
    /// transition guard (was-true, now-false) avoids clearing during the window between the accept
    /// and CRC pushing the flag.
    /// </summary>
    public static void ClearDismissedIncomingPointout(AircraftState ac, string recipientTcpId, bool wasRecentlyAccepted, bool isRecentlyAccepted)
    {
        if (wasRecentlyAccepted && !isRecentlyAccepted && ac.Track.Pointout is { IsAccepted: true } po && po.Recipient.Id == recipientTcpId)
        {
            ac.Track.Pointout = null;
        }
    }

    /// <summary>
    /// A position's per-TCP shared display state on the track (a CRC <c>UpdateStarsSharedTrackState</c>, recorded as a
    /// <see cref="Simulation.RecordedStarsSharedStateChange"/>): the entry is replaced whole, and the recipient's
    /// slew-to-clear — the recently-accepted flag flipping true to false — drops the completed point-out
    /// (<see cref="ClearDismissedIncomingPointout"/>).
    /// </summary>
    public static void ApplySharedState(AircraftState ac, string tcpId, SharedStateDto state)
    {
        bool wasRecentlyAccepted =
            ac.Stars.SharedState.TryGetValue(tcpId, out StarsTrackSharedState? prior) && prior.IsRecentlyAcceptedIncomingPointout;
        ac.Stars.SharedState[tcpId] = StarsTrackSharedState.FromSnapshot(state);
        ClearDismissedIncomingPointout(ac, tcpId, wasRecentlyAccepted, state.IsRecentlyAcceptedIncomingPointout);
    }

    public static CommandResult HandlePilotReportedAltitude(AircraftState ac, int altHundreds)
    {
        ac.Stars.PilotReportedAltitude = altHundreds == 0 ? null : altHundreds;
        return new CommandResult(true, $"Pilot reported altitude: {(altHundreds == 0 ? "cleared" : $"{altHundreds * 100}")}");
    }

    /// <summary>
    /// Inhibits the flashing duplicate-beacon indication on the owner's data block (the owner's
    /// bare slew on a DB-flagged track). Set, not toggled: the flag only suppresses the current
    /// indication and is superseded once the duplicate resolves.
    /// </summary>
    public static CommandResult HandleInhibitDuplicateBeacon(AircraftState ac)
    {
        ac.Stars.IsDuplicateBeaconInhibited = true;
        return new CommandResult(true, $"Duplicate-beacon indication inhibited for {ac.Callsign}");
    }

    /// <summary>
    /// <c>CASUP</c>: toggles the suppression of the pair's active STARS conflict alert. Meant for an alert whose separation
    /// the sim cannot see (visual separation, dependent approaches). For aircraft routinely operating without standard
    /// separation (MARSA, formation), use <c>CAINH</c> (7110.65 §5-14-6c.2). Suppressing acknowledges the alert (§5-14-6c.3).
    /// The suppression belongs to that alert and its encounter (<see cref="ConflictAlertState.LatchedSuppressions"/>);
    /// ERAM STCA is not affected. With no active alert for the pair the entry is refused.
    /// </summary>
    public static CommandResult HandleSuppressConflictAlert(AircraftState ac, string otherCallsign, ConflictAlertState conflicts)
    {
        string other = otherCallsign.ToUpperInvariant();
        if (string.Equals(other, ac.Callsign, StringComparison.OrdinalIgnoreCase))
        {
            return new CommandResult(false, "CASUP needs another aircraft's callsign");
        }

        if (conflicts.FindPair(ac.Callsign, other) is not { } conflict)
        {
            return new CommandResult(false, $"No active STARS conflict alert between {ac.Callsign} and {other}");
        }

        conflict.Suppressed = !conflict.Suppressed;
        if (conflict.Suppressed)
        {
            conflict.IsAcknowledged = true;
        }

        return new CommandResult(
            true,
            conflict.Suppressed
                ? $"Conflict alert suppressed between {ac.Callsign} and {other}"
                : $"Conflict alert restored between {ac.Callsign} and {other}"
        );
    }

    public static CommandResult HandleInhibitConflictAlert(AircraftState ac)
    {
        ac.Stars.IsCaInhibited = !ac.Stars.IsCaInhibited;
        string state = ac.Stars.IsCaInhibited ? "inhibited" : "enabled";
        return new CommandResult(true, $"Conflict alert {state} for {ac.Callsign}");
    }

    public static CommandResult HandleLeaderDirection(AircraftState ac, int direction)
    {
        ac.Stars.GlobalLeaderDirection = direction == 5 ? null : direction;
        return new CommandResult(true, $"Leader direction: {(direction == 5 ? "default" : $"{direction}")}");
    }

    private const int TpaJRing = 1;
    private const int TpaCone = 2;

    public static CommandResult HandleJRing(AircraftState ac, bool enable, double? size)
    {
        ac.Stars.TpaType = enable ? TpaJRing : null;
        ac.Stars.TpaSize = enable ? (size ?? 0.0) : 0.0;
        string detail = enable ? $"on ({ac.Stars.TpaSize:0.#} NM)" : "off";
        return new CommandResult(true, $"J-Ring {detail} for {ac.Callsign}");
    }

    public static CommandResult HandleCone(AircraftState ac, bool enable, double? size)
    {
        ac.Stars.TpaType = enable ? TpaCone : null;
        ac.Stars.TpaSize = enable ? (size ?? 0.0) : 0.0;
        string detail = enable ? $"on ({ac.Stars.TpaSize:0.#} NM)" : "off";
        return new CommandResult(true, $"Cone {detail} for {ac.Callsign}");
    }

    /// <summary>
    /// <c>HO</c>: offers the track to a position. Three outcomes. The pending handoff's <em>recipient</em> — not the owner —
    /// entering a new handoff ID re-points the inbound handoff at that position (stars.md "Redirecting a Handoff"), with
    /// <c>HandoffRedirectedBy</c> carrying the recipient it was redirected away from, the convention CRC renders from.
    /// A target that is unattended but consolidated under an attended position receives the handoff there
    /// (<paramref name="redirect"/>, null when no host answers attendance), <c>HandoffRedirectedBy</c> carrying the
    /// addressed position. Otherwise the target itself becomes the peer.
    /// </summary>
    public static CommandResult ApplyHandoff(
        AircraftState ac,
        SimScenarioState scenario,
        TrackOwner? identity,
        string? tcpCode,
        ConsolidationRedirect? redirect
    )
    {
        if (ac.Track.Owner is not { } owner)
        {
            return new CommandResult(false, $"{ac.Callsign} is not tracked");
        }

        HandoffPlan plan;
        if (tcpCode is null)
        {
            if (scenario.StudentPosition is not { } studentPos)
            {
                return new CommandResult(false, "No student position configured");
            }

            plan = new HandoffPlan(studentPos, null, $"Handoff {ac.Callsign} to {FormatOwner(studentPos)}", IsPlain: false);
        }
        else if (TrackResolver.ResolveTcpToOwner(scenario, tcpCode, identity?.FacilityId) is { } target)
        {
            plan = PlanTcpHandoff(ac, target, tcpCode, identity, redirect);
        }
        else
        {
            return new CommandResult(false, $"Unknown position: {tcpCode}");
        }

        // By position, TCP included: positions sharing a TCP (a tower cab's GND/TWR/DEL) hand off by coordination, never by a STARS/ERAM handoff.
        if (owner.MatchesPosition(plan.Peer))
        {
            return new CommandResult(false, $"{ac.Callsign} is already owned by {FormatOwner(owner)}");
        }

        ac.Track.HandoffPeer = plan.Peer;
        ac.Track.HandoffRedirectedBy = plan.RedirectedBy;
        ac.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;
        if (plan.IsPlain)
        {
            LogPlainHandoff(ac.Callsign, owner, plan.Peer);
        }

        return new CommandResult(true, plan.Message);
    }

    private static void LogPlainHandoff(string callsign, TrackOwner owner, TrackOwner peer)
    {
        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.HandoffOwnerTypeFacPeerType(
                callsign,
                owner.Callsign,
                owner.OwnerType,
                owner.FacilityId ?? "(null)",
                owner.Subset?.ToString(CultureInfo.InvariantCulture) ?? "(null)",
                owner.SectorId ?? "(null)",
                peer.Callsign,
                peer.OwnerType,
                peer.FacilityId ?? "(null)",
                peer.Subset?.ToString(CultureInfo.InvariantCulture) ?? "(null)",
                peer.SectorId ?? "(null)"
            );
        }
    }

    /// <summary>
    /// Who receives an <c>HO {tcp}</c>: the recipient's redirect, the consolidation host of an unattended target, or the
    /// target itself (see <see cref="ApplyHandoff"/>).
    /// </summary>
    private static HandoffPlan PlanTcpHandoff(
        AircraftState ac,
        TrackOwner target,
        string tcpCode,
        TrackOwner? identity,
        ConsolidationRedirect? redirect
    )
    {
        if (
            (identity is not null)
            && (ac.Track.HandoffPeer is { } pendingPeer)
            && pendingPeer.MatchesPosition(identity)
            && (ac.Track.Owner is { } owner)
            && !owner.MatchesPosition(identity)
        )
        {
            return new HandoffPlan(
                redirect?.TryRedirect(target) ?? target,
                pendingPeer,
                $"Redirected handoff {ac.Callsign} to {tcpCode}",
                IsPlain: false
            );
        }

        if (redirect?.TryRedirect(target) is { } redirectOwner)
        {
            return new HandoffPlan(
                redirectOwner,
                target,
                $"Handoff {ac.Callsign} to {tcpCode} (redirected to {redirectOwner.Subset}{redirectOwner.SectorId})",
                IsPlain: false
            );
        }

        return new HandoffPlan(target, null, $"Handoff {ac.Callsign} to {tcpCode}", IsPlain: true);
    }

    /// <summary>The recipient a handoff would set, the position it was redirected from, and the success text.</summary>
    private readonly record struct HandoffPlan(TrackOwner Peer, TrackOwner? RedirectedBy, string Message, bool IsPlain);

    /// <summary>
    /// Mirrors yaat-server's <c>TrackCommandHandler.HandleForceHandoff</c>: transfer
    /// ownership to the target TCP without the standard ownership check.
    /// </summary>
    public static CommandResult ApplyForceHandoff(AircraftState ac, SimScenarioState scenario, string tcpCode, string? facilityHint)
    {
        TrackOwner? target = TrackResolver.ResolveTcpToOwner(scenario, tcpCode, facilityHint);
        if (target is null)
        {
            return new CommandResult(false, $"Unknown position: {tcpCode}");
        }

        TrackOwner? previousOwner = ac.Track.Owner;
        ac.Track.Owner = target;
        ac.Track.HandoffPeer = null;
        ac.Track.HandoffInitiatedAt = null;
        ac.Track.HandoffRedirectedBy = null;
        // A force-take (/OK steal) shows Kxxx on the sector it was taken from.
        MarkRecentHandoffAccepted(ac, previousOwner, wasForced: true, scenario);
        return new CommandResult(true, $"Force handoff {ac.Callsign} to {tcpCode}");
    }

    /// <summary>
    /// <c>PO {tcp}</c>: resolves the target and sender TCPs (the sender is the track owner — no acting position
    /// needed), then files the point-out. An unattended target consolidated under an attended position receives it
    /// there (<paramref name="redirect"/>, null when no host answers attendance): the controller working the combined
    /// position acts under the parent's identity, so a point-out left on the literal child TCP could never be
    /// acknowledged and would stick pending.
    /// </summary>
    public static CommandResult ApplyPointOut(
        AircraftState ac,
        SimScenarioState scenario,
        string tcpCode,
        ConsolidationRedirect? redirect,
        string? facilityHint
    )
    {
        if (ac.Track.Owner is not { } owner)
        {
            return new CommandResult(false, $"{ac.Callsign} is not tracked");
        }

        Tcp? targetTcp = TrackResolver.FindTcpByCode(scenario, tcpCode);
        if (targetTcp is null)
        {
            return new CommandResult(false, $"Unknown position: {tcpCode}");
        }

        TrackOwner? targetOwner = TrackResolver.ResolveTcpToOwner(scenario, tcpCode, facilityHint);
        if (targetOwner is not null)
        {
            targetTcp = RedirectPointOutTarget(targetTcp, targetOwner, scenario, redirect);
        }

        return PointOutFrom(ac, scenario, owner, targetTcp);
    }

    /// <summary>
    /// A <c>PO</c>: acknowledge or retract a non-accepted point-out that involves the acting position; otherwise,
    /// with no target code, point the aircraft out to the student's TCP like a bare <c>HO</c>.
    /// </summary>
    private static CommandResult DispatchPointOut(
        AircraftState ac,
        SimScenarioState scenario,
        TrackOwner? identity,
        ConsolidationRedirect? redirect,
        string? tcpCode
    )
    {
        if (tcpCode is not null)
        {
            return ApplyPointOut(ac, scenario, tcpCode, redirect, identity?.FacilityId);
        }

        if ((identity is not null) && (ClassifyPointoutActor(ac, identity) is not PointOutActor.None))
        {
            return HandlePointOutNoArgs(ac, identity);
        }

        return ApplyPointOutToStudent(ac, scenario, redirect);
    }

    /// <summary>
    /// A bare <c>PO</c>: point the aircraft out to the student's TCP, the way a bare <c>HO</c> hands it off to the
    /// student's position.
    /// </summary>
    private static CommandResult ApplyPointOutToStudent(AircraftState ac, SimScenarioState scenario, ConsolidationRedirect? redirect)
    {
        if (ac.Track.Owner is not { } owner)
        {
            return new CommandResult(false, $"{ac.Callsign} is not tracked");
        }

        if (scenario.StudentPosition is not { } studentPos)
        {
            return new CommandResult(false, "No student position configured");
        }

        if (owner.MatchesPosition(studentPos))
        {
            return new CommandResult(false, $"{ac.Callsign} is already owned by {FormatOwner(owner)}");
        }

        Tcp? targetTcp = TrackResolver.FindTcpForOwner(studentPos, scenario) ?? scenario.StudentTcp;
        if (targetTcp is null)
        {
            return new CommandResult(false, "No student position configured");
        }

        return PointOutFrom(ac, scenario, owner, RedirectPointOutTarget(targetTcp, studentPos, scenario, redirect));
    }

    /// <summary>
    /// The TCP a point-out addressed to <paramref name="targetOwner"/> lands on: the attended position whose
    /// airspace absorbed it, else the target itself.
    /// </summary>
    private static Tcp RedirectPointOutTarget(Tcp targetTcp, TrackOwner targetOwner, SimScenarioState scenario, ConsolidationRedirect? redirect)
    {
        if (redirect?.TryRedirect(targetOwner) is not { } redirectOwner)
        {
            return targetTcp;
        }

        return TrackResolver.FindTcpForOwner(redirectOwner, scenario) ?? targetTcp;
    }

    private static CommandResult PointOutFrom(AircraftState ac, SimScenarioState scenario, TrackOwner owner, Tcp targetTcp)
    {
        Tcp? senderTcp = TrackResolver.FindTcpForOwner(owner, scenario);
        if (senderTcp is null)
        {
            return new CommandResult(false, "Cannot determine sender TCP");
        }

        return HandlePointOut(ac, targetTcp, senderTcp, scenario.ElapsedSeconds);
    }

    /// <summary>
    /// STARS <c>**</c> on a track with an incoming pointout: convert it to a handoff and accept
    /// it — ownership transfers to the pointout recipient (stars.md Table 21). Mirrors
    /// <see cref="HandleAccept"/>'s transfer semantics (previous-owner white FDB + accepted
    /// indicator, ONHO trigger).
    /// </summary>
    public static CommandResult HandleConvertPointout(AircraftState ac, TrackOwner newOwner, SimScenarioState scenario)
    {
        if (ac.Track.Pointout is null || ac.Track.Pointout.IsRejected)
        {
            return new CommandResult(false, $"No pointout to convert for {ac.Callsign}");
        }

        TrackOwner? previousOwner = ac.Track.Owner;
        ac.Track.Pointout = null;
        ac.Track.Owner = newOwner;
        ac.Track.HandoffPeer = null;
        ac.Track.HandoffInitiatedAt = null;
        ac.Track.HandoffRedirectedBy = null;
        ac.Track.HandoffAccepted = true;
        TuneToStudentOnAccept(ac, previousOwner, newOwner, scenario);
        MarkPreviousOwnerRetained(ac, previousOwner, scenario);
        MarkRecentHandoffAccepted(ac, previousOwner, wasForced: false, scenario);
        return new CommandResult(true, $"Converted pointout to handoff; {ac.Callsign} now tracked by {FormatOwner(newOwner)}");
    }

    /// <summary>Resolves the pointout recipient to a TrackOwner, then converts (see above).</summary>
    public static CommandResult ApplyConvertPointout(AircraftState ac, SimScenarioState scenario, string? facilityHint)
    {
        if (ac.Track.Pointout is null || ac.Track.Pointout.IsRejected)
        {
            return new CommandResult(false, $"No pointout to convert for {ac.Callsign}");
        }

        Tcp recipient = ac.Track.Pointout.Recipient;
        TrackOwner? newOwner = TrackResolver.ResolveTcpToOwner(scenario, $"{recipient.Subset}{recipient.SectorId}", facilityHint);
        if (newOwner is null)
        {
            return new CommandResult(false, $"Cannot resolve pointout recipient {recipient.Subset}{recipient.SectorId}");
        }

        return HandleConvertPointout(ac, newOwner, scenario);
    }

    /// <summary>STARS force quicklook (<c>**</c> family): adds the TCPs to <see cref="AircraftStarsState.ForcedPointoutsTo"/>.</summary>
    public static CommandResult HandleForceQuicklook(AircraftState ac, List<Tcp> tcps)
    {
        foreach (Tcp tcp in tcps)
        {
            if (!ac.Stars.ForcedPointoutsTo.Any(t => t.Id == tcp.Id))
            {
                ac.Stars.ForcedPointoutsTo.Add(tcp);
            }
        }

        return new CommandResult(true, $"Forced quicklook at {string.Join(", ", tcps.Select(t => $"{t.Subset}{t.SectorId}"))}");
    }

    /// <summary>Resolves the TCP codes, then forces quicklook (see above).</summary>
    public static CommandResult ApplyForceQuicklook(AircraftState ac, SimScenarioState scenario, List<string> tcpCodes)
    {
        var tcps = new List<Tcp>();
        foreach (string code in tcpCodes)
        {
            Tcp? tcp = TrackResolver.FindTcpByCode(scenario, code);
            if (tcp is null)
            {
                return new CommandResult(false, $"Unknown position: {code}");
            }

            tcps.Add(tcp);
        }

        return HandleForceQuicklook(ac, tcps);
    }

    /// <summary>Removes a TCP's forced-quicklook entry (the forced TCP's own slew acknowledge).</summary>
    public static CommandResult HandleForceQuicklookClear(AircraftState ac, Tcp tcp)
    {
        return ac.Stars.ForcedPointoutsTo.RemoveAll(t => t.Id == tcp.Id) > 0
            ? new CommandResult(true, $"Cleared forced quicklook at {tcp.Subset}{tcp.SectorId}")
            : new CommandResult(false, $"No forced quicklook at {tcp.Subset}{tcp.SectorId} for {ac.Callsign}");
    }

    /// <summary>Resolves the TCP code, then clears its forced quicklook (see above).</summary>
    public static CommandResult ApplyForceQuicklookClear(AircraftState ac, SimScenarioState scenario, string tcpCode)
    {
        Tcp? tcp = TrackResolver.FindTcpByCode(scenario, tcpCode);
        return tcp is null ? new CommandResult(false, $"Unknown position: {tcpCode}") : HandleForceQuicklookClear(ac, tcp);
    }

    /// <summary>
    /// Top-level dispatch for any <see cref="ParsedCommand"/> classified as a track
    /// command (see <see cref="IsTrackCommand"/>). Routes to the appropriate
    /// <c>HandleX</c> / <c>ApplyX</c> with the resolved identity.
    ///
    /// Per-aircraft only: the position-scoped verbs (<see cref="DispatchGlobal"/>) and the ghost and reposition
    /// display objects (<c>TrackEngine.Ghost.cs</c>) have their own entry points. Everything the table needs beyond
    /// the aircraft travels in <see cref="TrackDispatchContext"/>: the acting identity, the scenario, the
    /// <see cref="ConsolidationRedirect"/> a handoff or point-out to an unattended TCP lands through, and the
    /// engine's conflict-alert set <c>CAACK</c> acknowledges into. Returns <see langword="null"/> when the parsed
    /// command is not one this method dispatches, so callers can fall through to their own logic.
    /// </summary>
    public static CommandResult? Dispatch(ParsedCommand parsed, AircraftState ac, TrackDispatchContext ctx)
    {
        (TrackOwner? identity, SimScenarioState? scenario, ConsolidationRedirect? redirect, ConflictAlertState? conflicts) = ctx;
        if ((identity is null) && RequiresIdentity(parsed, ac))
        {
            return new CommandResult(false, "No active position — use AS to set one");
        }

        StarsConfig? starsConfig = scenario.ArtccConfig?.GetStarsConfigForFacility(scenario.StudentPosition?.FacilityId ?? "");
        int maxScratchpad = ScratchpadRuleEngine.MaxScratchpadLength(starsConfig);

        return parsed switch
        {
            TrackAircraftCommand t => HandleTrack(ac, t.TcpCode, identity, scenario),
            DropTrackCommand => HandleDrop(ac),
            InitiateHandoffCommand ho => ApplyHandoff(ac, scenario, identity, ho.TcpCode, redirect),
            ForceHandoffCommand hof => ApplyForceHandoff(ac, scenario, hof.TcpCode, identity?.FacilityId),
            AcceptHandoffCommand => HandleAccept(ac, scenario),
            CancelHandoffCommand => HandleCancel(ac, scenario),
            PointOutCommand po => DispatchPointOut(ac, scenario, identity, redirect, po.TcpCode),
            AcknowledgeCommand => HandleAcknowledge(ac),
            RejectPointoutCommand => HandleRejectPointout(ac),
            RetractPointoutCommand => HandleRetractPointout(ac),
            ConvertPointoutCommand => ApplyConvertPointout(ac, scenario, identity?.FacilityId),
            ForceQuicklookCommand fql => ApplyForceQuicklook(ac, scenario, fql.TcpCodes),
            ForceQuicklookClearCommand fqlc => ApplyForceQuicklookClear(ac, scenario, fqlc.TcpCode),
            PilotReportedAltitudeCommand pra => HandlePilotReportedAltitude(ac, pra.AltitudeHundreds),
            LeaderDirectionCommand ldr => HandleLeaderDirection(ac, ldr.Direction),
            JRingCommand jr => HandleJRing(ac, jr.Enable, jr.Size),
            ConeCommand cone => HandleCone(ac, cone.Enable, cone.Size),
            Scratchpad1Command sp1 => HandleScratchpad1(ac, sp1.Text, maxScratchpad),
            Scratchpad2Command sp2 => HandleScratchpad2(ac, sp2.Text, maxScratchpad),
            AsdexEditCommand asdexEdit => HandleAsdexEdit(ac, asdexEdit.Field, asdexEdit.Text),
            AsdexVerbCommand asdexVerb => HandleAsdexVerb(ac, asdexVerb.Verb),
            TemporaryAltitudeCommand ta => HandleTemporaryAltitude(ac, ta.AltitudeHundreds),
            CruiseCommand cr => HandleCruise(ac, cr.AltitudeHundreds),
            OnHandoffCommand => HandleOnHandoff(ac),
            InhibitConflictAlertCommand => HandleInhibitConflictAlert(ac),
            SuppressConflictAlertCommand sup => HandleSuppressConflictAlert(ac, sup.OtherCallsign, conflicts),
            InhibitDuplicateBeaconCommand => HandleInhibitDuplicateBeacon(ac),
            AcknowledgeConflictAlertCommand => AcknowledgeConflictAlert(ac, conflicts),
            _ => null,
        };
    }

    /// <summary>
    /// The position-scoped track verbs — <c>ACCEPTALL</c> (every handoff offered to the issuing position) and
    /// <c>HOALL</c> (every track the issuing position owns and is not already handing off, to one TCP). Both need an
    /// identity; neither names an aircraft.
    /// </summary>
    public static CommandResult DispatchGlobal(ParsedCommand cmd, SimulationWorld world, SimScenarioState scenario, TrackOwner? identity)
    {
        if (identity is null)
        {
            return new CommandResult(false, "No active position — use AS to set one");
        }

        List<AircraftState> snapshot = world.GetSnapshot();
        if (cmd is AcceptAllHandoffsCommand)
        {
            int count = 0;
            foreach (AircraftState ac in snapshot)
            {
                if ((ac.Track.HandoffPeer is not null) && ac.Track.HandoffPeer.MatchesPosition(identity))
                {
                    TrackOwner? previousOwner = ac.Track.Owner;
                    ac.Track.Owner = ac.Track.HandoffPeer;
                    ac.Track.HandoffPeer = null;
                    ac.Track.HandoffInitiatedAt = null;
                    ac.Track.HandoffRedirectedBy = null;
                    ac.Track.HandoffAccepted = true;
                    TuneToStudentOnAccept(ac, previousOwner, ac.Track.Owner, scenario);
                    MarkPreviousOwnerRetained(ac, previousOwner, scenario);
                    MarkRecentHandoffAccepted(ac, previousOwner, wasForced: false, scenario);
                    count++;
                }
            }

            return new CommandResult(true, $"Accepted {count} handoff(s)");
        }

        if (cmd is InitiateHandoffAllCommand hoAll)
        {
            TrackOwner? target = TrackResolver.ResolveTcpToOwner(scenario, hoAll.TcpCode, identity.FacilityId);
            if (target is null)
            {
                return new CommandResult(false, $"Unknown position: {hoAll.TcpCode}");
            }

            if (target.MatchesPosition(identity))
            {
                return new CommandResult(false, $"Cannot hand off to your own position {hoAll.TcpCode}");
            }

            int count = 0;
            foreach (AircraftState ac in snapshot)
            {
                if (
                    (ac.Track.Owner is not null)
                    && ac.Track.Owner.MatchesPosition(identity)
                    && (ac.Track.HandoffPeer is null)
                    && !ac.Track.Owner.MatchesPosition(target)
                )
                {
                    ac.Track.HandoffPeer = target;
                    ac.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;
                    count++;
                }
            }

            return new CommandResult(true, $"Initiated handoff for {count} aircraft to {hoAll.TcpCode}");
        }

        return new CommandResult(false, "Unknown global track command");
    }

    /// <summary><c>CAACK</c>: acknowledges every unacknowledged conflict alert the aircraft is party to.</summary>
    public static CommandResult AcknowledgeConflictAlert(AircraftState ac, ConflictAlertState conflicts)
    {
        int count = 0;
        foreach (ActiveConflict conflict in conflicts.Conflicts.Values)
        {
            if (((conflict.CallsignA == ac.Callsign) || (conflict.CallsignB == ac.Callsign)) && !conflict.IsAcknowledged)
            {
                conflict.IsAcknowledged = true;
                count++;
            }
        }

        return count > 0
            ? new CommandResult(true, $"Acknowledged {count} conflict alert(s) for {ac.Callsign}")
            : new CommandResult(false, $"No active conflict alerts for {ac.Callsign}");
    }

    /// <summary>
    /// Track commands that need the issuer's identity. Ownership and pointout commands infer the
    /// acting position from track state (owner / handoff peer / pointout recipient or sender), so
    /// they are exempt; a bare pointout still needs identity while a non-accepted point-out exists, to tell
    /// an acknowledge from a retract.
    /// Used by <see cref="Dispatch"/> to skip the no-active-position guard.
    /// </summary>
    private static bool RequiresIdentity(ParsedCommand parsed, AircraftState ac) =>
        (parsed is PointOutCommand) ? (MayRequireIdentity(parsed) && (ac.Track.Pointout is { IsAccepted: false })) : MayRequireIdentity(parsed);

    /// <summary>
    /// <see cref="RequiresIdentity"/> without the track's state: whether <paramref name="parsed"/> can need the issuer's
    /// identity. A bare pointout counts, since it needs one while a non-accepted point-out exists. Every non-track command
    /// counts too (the table's default), so a caller asks it of track commands.
    /// </summary>
    internal static bool MayRequireIdentity(ParsedCommand parsed) =>
        parsed switch
        {
            // Pointout initiation infers the sender from the track owner; a bare pointout may have a non-accepted point-out
            // to acknowledge or retract, which needs identity.
            PointOutCommand po => po.TcpCode is null,
            // Ownership commands infer the acting position from the track's owner / handoff peer.
            DropTrackCommand or InitiateHandoffCommand or AcceptHandoffCommand or CancelHandoffCommand => false,
            // TRACK with a position argument names the owner explicitly, so it needs no active position.
            TrackAircraftCommand { TcpCode: not null } => false,
            // Pointout responses act as the pointout's recipient (ack/reject/convert) or sender (retract);
            // forced-quicklook commands name their TCPs explicitly.
            AcknowledgeCommand
            or RejectPointoutCommand
            or RetractPointoutCommand
            or ConvertPointoutCommand
            or ForceQuicklookCommand
            or ForceQuicklookClearCommand => false,
            // Pure state mutations that never needed identity.
            Scratchpad1Command
            or Scratchpad2Command
            or TemporaryAltitudeCommand
            or CruiseCommand
            or PilotReportedAltitudeCommand
            or LeaderDirectionCommand
            or JRingCommand
            or ConeCommand
            or OnHandoffCommand
            or InhibitConflictAlertCommand
            or SuppressConflictAlertCommand
            or InhibitDuplicateBeaconCommand
            or AcknowledgeConflictAlertCommand
            or AsdexEditCommand
            or AsdexVerbCommand => false,
            // TRACK (claims an unowned track), pointout acknowledge/reject/retract, force handoff.
            _ => true,
        };
}

/// <summary>
/// Which SAAB SAID display-field override a CRC <c>EditSaabSaidDbFields</c> mutation writes. The twin of
/// <see cref="AsdexEditField"/>: SAID keeps its own <c>Said*</c> slots on <c>AircraftStarsState</c>, and there is no
/// typed terminal form for it, so no <c>ParsedCommand</c> carries this.
/// </summary>
public enum SaidEditField
{
    Scratchpad1,
    Scratchpad2,
    Callsign,
    BeaconCode,
    Category,
    AircraftType,
    Fix,
}

/// <summary>
/// A per-aircraft SAAB SAID verb a CRC client sends. The twin of <see cref="AsdexVerb"/> minus the alert inhibit:
/// SAID carries no safety logic.
/// </summary>
public enum SaidVerb
{
    Tag,
    Terminate,
    Suspend,
    Unsuspend,
}

internal static partial class TrackEngineLog
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "[Handoff] {Callsign}: Owner={OwnerCallsign} (type={OwnerType}, fac={OwnerFac}, {OwnerSubset}{OwnerSector}) → "
            + "Peer={PeerCallsign} (type={PeerType}, fac={PeerFac}, {PeerSubset}{PeerSector})"
    )]
    internal static partial void HandoffOwnerTypeFacPeerType(
        this ILogger logger,
        string callsign,
        string ownerCallsign,
        TrackOwnerType ownerType,
        string ownerFac,
        string ownerSubset,
        string ownerSector,
        string peerCallsign,
        TrackOwnerType peerType,
        string peerFac,
        string peerSubset,
        string peerSector
    );
}
