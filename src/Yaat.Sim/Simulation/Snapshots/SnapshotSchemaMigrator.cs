using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Simulation.Snapshots;

/// <summary>
/// Thrown when a snapshot's schema version cannot be upgraded to the current version.
/// Callers should fall back to command replay (v1 mode) for this recording.
/// </summary>
public sealed class SnapshotSchemaException(int snapshotVersion, int requiredVersion)
    : Exception(
        $"Snapshot schema version {snapshotVersion} cannot be migrated to version {requiredVersion}. " + "Use command replay mode for this recording."
    )
{
    public int SnapshotVersion { get; } = snapshotVersion;
    public int RequiredVersion { get; } = requiredVersion;
}

/// <summary>
/// Upgrades <see cref="StateSnapshotDto"/> instances from older schema versions
/// to <see cref="CurrentSchemaVersion"/> via a sequential migration chain.
/// Each migration step handles one version increment (e.g., 1→2, 2→3).
/// When a breaking change makes migration impossible, the step throws
/// <see cref="SnapshotSchemaException"/>.
/// </summary>
public static class SnapshotSchemaMigrator
{
    private static readonly ILogger Log = SimLog.CreateLogger("SnapshotSchemaMigrator");

    /// <summary>
    /// The route fix names the pattern phases write with their own altitude: PatternEntryPhase's PTN-ENTRY and
    /// TeardropReentryPhase's TDROP-OUT, TDROP-LI and TDROP-ABM.
    /// </summary>
    private static readonly HashSet<string> PatternPhaseFixNames = new(StringComparer.Ordinal) { "PTN-ENTRY", "TDROP-OUT", "TDROP-LI", "TDROP-ABM" };

    public const int CurrentSchemaVersion = 68;

    /// <summary>The airtime a pre-V39 transmission time migrates as: those meters stored only the second a call started.</summary>
    public const double LegacyTransmissionSeconds = 3.0;

    /// <summary>
    /// Migrates a snapshot to <see cref="CurrentSchemaVersion"/> in place.
    /// No-op if already current. Throws <see cref="SnapshotSchemaException"/>
    /// if the schema is too old or too new to migrate.
    /// </summary>
    public static void Migrate(StateSnapshotDto snapshot)
    {
        if (snapshot.SchemaVersion == CurrentSchemaVersion)
        {
            return;
        }

        if (snapshot.SchemaVersion > CurrentSchemaVersion)
        {
            throw new SnapshotSchemaException(snapshot.SchemaVersion, CurrentSchemaVersion);
        }

        // Sequential migration chain: apply each step in order.
        // V1→V2: Added ServerSnapshotDto (consolidation, conflicts, beacon pool).
        //   No data transformation — V1 snapshots have Server = null, which
        //   RestoreFromSnapshot handles gracefully by clearing state.
        // V2→V3: Added AircraftFlightPlanDto.CreatedByOwner. No data transformation —
        //   legacy snapshots default to null, which makes TickFlightPlanCreatorAutoTrack
        //   a no-op for those aircraft (preserving prior replay behavior).
        // V3→V4: Split actual vs filed aircraft type — added AircraftFlightPlanDto.AircraftType.
        //   Legacy snapshots default the new field to "". Seed it from the parent aircraft's
        //   AircraftType so STARS/ASDE-X/FP-Editor still display a type when replaying old
        //   recordings (where filed and actual were always the same single field).
        // V4→V5: Added AircraftSnapshotDto.PendingPilotRequest. No data transformation —
        //   older snapshots default to null, meaning no unsatisfied pilot request was active.
        // V5→V6: Added AircraftSnapshotDto.HasLeftStudentFrequency. No data transformation —
        //   older snapshots default to false, preserving previous in-service behavior.
        // V6→V7: Added HoldShortPointDto.ClearedByAutoCross to track AutoCross-driven
        //   clearance. No data transformation — older snapshots default to false, which
        //   matches pre-feature semantics: a subsequent AutoCross-OFF toggle on replay
        //   will not revert any of their pre-cleared hold-shorts.
        // V7→V8: Added AircraftSnapshotDto.SpawnedAtSeconds / CompletedAtSeconds /
        //   CompletionReasonValue / CompletionDetail for M12.4 per-aircraft debrief.
        //   No data transformation — older snapshots default to spawn-at-0 / not-completed,
        //   which makes time-on-frequency report from session start and shows the aircraft
        //   as Active in the debrief tab until current-session lifecycle hooks fire.
        // V8→V9: Added AircraftGhostTrackDto.IsOverlay so the operator-facing Aircraft List
        //   can keep ghost overlays on real scenario aircraft visible while still hiding
        //   pure phantom DA/VP data blocks. No data transformation — older snapshots
        //   default to false; for replay correctness that is the safe choice because the
        //   field only affects the YAAT Aircraft List filter, not simulation behavior.
        // V9→V10: Added AircraftSnapshotDto.Note (instructor freetext datablock note).
        //   No data transformation — older snapshots default to "" (no note).
        // V10→V11: Added ScenarioSnapshotDto.MetarReissuanceEnabled + WeatherSourceJson so dynamic
        //   METAR re-issuance and v2 weather-timeline evolution survive a snapshot-based rewind.
        //   No data transformation — older snapshots default to false / null, matching the prior
        //   behavior where both stopped after rewind until weather was reloaded.
        // V11→V12: Added HoldShortPointDto.Reason + HoldingShortPhaseDto.Reason so the hold-short
        //   reason (DestinationRunway / RunwayCrossing / ExplicitHoldShort) survives a snapshot
        //   restore instead of being reclassified. No data transformation — older snapshots default
        //   to null, and FromSnapshot falls back to the prior hardcoded reason (ExplicitHoldShort for
        //   taxi-route hold-shorts, RunwayCrossing for HoldingShortPhase), preserving restore behavior.
        // V12→V13: Added PhaseListDto.RequestedExitTaxiway and started restoring RequestedExit in
        //   PhaseList.FromSnapshot (it was serialized lossily — side only — and never restored, so a
        //   controller's EXIT preference was dropped across rewind/reconnect). No data transformation —
        //   older snapshots default RequestedExitTaxiway to null; a legacy RequestedExit side now restores
        //   instead of being silently discarded.
        // V13→V14: Added AircraftSnapshotDto.DataBlock (STARS Track Reposition surveillance/datablock
        //   split). No data transformation — older snapshots default to a Bound datablock (no parked
        //   unsupported datablock), exactly the pre-feature behavior.
        // V14→V15: Reshaped ApproachScoreDto to faithfully round-trip ApproachScore and started
        //   restoring AircraftSnapshotDto.ActiveApproachScore in AircraftState.FromSnapshot (it was
        //   serialized lossily and never restored, so an approach established-but-not-yet-landed lost
        //   its score across rewind/reload and the subsequent landing was never stamped). No data
        //   transformation — the removed phantom fields are ignored on read and the added fields
        //   default cleanly (AircraftType to "", others to 0/false); a legacy ActiveApproachScore now
        //   restores best-effort instead of being silently dropped.
        // V15→V16: Added AircraftTransponderDto.CommandedSquawkVfr, the RPO-display latch that suppresses
        //   the assigned-vs-reported beacon-code mismatch flash after a squawk-VFR instruction. No data
        //   transformation — older snapshots default to false (unlatched), matching the prior behavior
        //   where the flash was never suppressed.
        // V16→V17: Added AircraftSnapshotDto.MilitaryRoute (AP/1B military training route clearance
        //   state) and the MilitaryRoute phase DTO. No data transformation — older snapshots default
        //   to "not on a military route", exactly the pre-feature behavior.
        // V17→V18: Removed RunwayInfoDto.LengthFt. It carried one end's published landing distance
        //   available and was read as a physical runway length; the length is now derived from the
        //   runway's own end coordinates, which every snapshot already carries. No data transformation —
        //   the field is ignored on read, and the derived length is strictly more correct than the value
        //   it replaces (at KSJC 12R/30L, 11,001 ft of pavement rather than an 8,587 ft landing distance).
        // V18→V19: Runway ends carry their own landing threshold elevation (from the CIFP) instead of both
        //   reading airport elevation, and RunwayInfoDto gained a nullable AirportElevationFt so traffic
        //   pattern altitude keeps its own field datum. No data transformation — older snapshots have no
        //   AirportElevationFt, and RunwayInfo.FromSnapshot falls back to the mean of the two ends, which
        //   in those snapshots are both airport elevation. That reproduces their pattern altitudes exactly.
        // V19→V20: MidfieldCrossingPhaseDto.BiasTurnToPatternSide (bool) replaced by InitialTurn (nullable
        //   TurnDirection ordinal), and CrossAtPatternAltitude added. The bias bool is ignored on read: a
        //   snapshot taken mid-crossing restores with no initial-turn bias, which only affects the first
        //   seconds of the turn onto the join heading (the phase releases the bias as soon as it is roughly
        //   pointed at the midfield target, and the target itself is unchanged). CrossAtPatternAltitude
        //   defaults to false — the pre-feature crossing altitude rule — so those snapshots fly as before.
        // V20→V21: ScenarioSnapshotDto.MagneticModelDateUtc (a day) replaced by SessionStartUtc (the instant t=0 is
        //   anchored to; the magnetic day is derived from it). The old field is ignored on read; a legacy snapshot
        //   restores with the session start the loader resolved from the manifest — the same day, so declinations
        //   are unchanged.
        // V21→V22: Added ServerSnapshotDto.Strips and .Tdls — the flight strips and the vTDLS session became
        //   engine state instead of the room's. No data transformation: both default to null, and
        //   RestoreFromSnapshot reads a null section as "restore empty", which is what those snapshots'
        //   engines held. A same-room rewind of an older recording therefore starts with no strips and no
        //   PDCs and rebuilds them from the recorded requests and the host's auto-print steps.
        // V22→V23: Added ServerSnapshotDto.TowerLists — the tower lists' dwell entries (which aircraft each STARS
        //   P-list holds and the elapsed second it came into range at) became engine state instead of the room's.
        //   No data transformation: it defaults to null and RestoreFromSnapshot reads a null section as "restore
        //   empty", which is what those snapshots carried. A restore of an older recording therefore starts with
        //   empty P-lists and the proximity step refills them on the next second, at that second — the entry order
        //   those lists sort on is only exact from a V23 snapshot onward. Since the lists were keyed by (facility,
        //   list id), a section written before that carries no TowerListEntriesDto.FacilityId, and a list id alone
        //   cannot be attributed to a facility (ZOA's FAT and NCT both declare "P1"): such a list is dropped whole
        //   on restore, with one aggregated warning naming it. No bump — the field is optional with a clean default
        //   and there is nothing to transform, since the facility a V23 list belonged to was never recorded.
        // V23→V24: SharedStateDto.IsQueriedUntil (the absolute instant CRC sent for the STARS query flash) replaced by
        //   QueriedUntilElapsedSeconds (session time). The legacy field has no meaningful mapping — it was minted on the
        //   sending client's clock during a session that has since ended — so it is ignored on read and the new field
        //   stays null: a restored older recording shows no query flash rather than one that expired long ago.
        //   The action log carries the same DTO on RecordedStarsSharedStateChange and Migrate never walks it — there the
        //   legacy property is simply an unmapped member the deserializer skips, which lands on the same no-flash outcome.
        // V24→V25: Added ControlTargetsDto.SpeedCommandIsControllerIssued, which separates a speed a human controller
        //   assigned from one a scenario preset or an AI position assigned (both set HasExplicitSpeedCommand alike).
        //   No data transformation — the field is optional and older snapshots default to false, i.e. "no controller owns
        //   this speed". That is the safe default: it never claims controller ownership for an assignment whose origin the
        //   snapshot never recorded, and the first controller speed command after the restore sets it.
        //   The same bump also added AircraftApproachStateDto.SameRunwayProtectionCeilingKts and
        //   SameRunwayProtectionDisplacedCeilingKts, which record the speed ceiling the same-runway arrival-protection pass
        //   stamped and the one it stamped over (so the release puts a published crossing-speed restriction back rather than
        //   deleting it). Equally optional and equally undemanding on read: an older snapshot restores with no ceiling
        //   attributed to the pass, which then re-engages on the next tick if the conflict it protects against is still
        //   predicted.
        // V25→V26: PushbackPhaseDto now carries one tug move: its Kind (Push or Pull; older snapshots default to Push,
        //   which every pushback written before tug moves was), Shape and shape fields, the Tight/Creep/DwellBefore
        //   flags, StartsAtStand, the planned end, the stand push-off's facing amendment, and the move's progress.
        //   The pre-tug-move fields (TargetHeading, TargetLatitude/Longitude, PullForwardLatitude/Longitude,
        //   PullingForward, StartLat/StartLon, TotalDistToTarget, ReachedTarget, IsAligned) keep their JSON names as
        //   read-only Legacy* properties. No data transformation here: a DTO with no Shape is an older snapshot, and
        //   PushbackPhase.FromSnapshot builds the equivalent move from its legacy fields, finishing it on the first
        //   tick because that needs the live aircraft pose.
        // V26→V27: Added AircraftApproachStateDto.SameRunwayProtectionFasInstructed, the latch recording that the
        //   simulated tower has already told this arrival to reduce to final approach speed (§5-7-3.f), which the
        //   same-runway protection holds through the §5-7-1.b.4 window instead of releasing there. No data
        //   transformation — the field is optional and older snapshots default to false: the pass simply re-issues the
        //   instruction on the next tick if the conflict persists and the follower is still outside 5 nm.
        // V27→V28: Added AircraftApproachStateDto.SameRunwayProtectionDropoutSeconds, the debounce clock the same-runway
        //   protection runs while an arrival it owns is momentarily outside the ±45° track window that makes a
        //   not-yet-cleared follower part of the runway's stream. The pass holds the reduction silently for that long
        //   instead of releasing it and issuing it again a tick later. No data transformation — the field is optional and
        //   older snapshots default to 0, which reads as "the drop-out starts now": a restore taken in the middle of one
        //   holds the reduction for the full hysteresis again rather than releasing it early.
        // V28→V29: Added the QT Coast Track fields to AircraftEramStateDto (IsCoastTrack, CoastLat/CoastLon,
        //   CoastStartSeconds, CoastAltitude, CoastSpeed, CoastTrueCourse, CoastRoute). No data transformation — the
        //   fields are optional and older snapshots default to not coasting, which is what every track written before the
        //   coast existed was.
        // V29→V30: AircraftHoldAnnotationDto.Efc became nullable, null meaning no EFC, so an ERAM EFC of 0000 can be
        //   stored. Before V30 the field was a plain int whose 0 meant no EFC, so a V29-or-older snapshot's 0 is rewritten
        //   to null here. The same DTO rides RecordedHoldAnnotationChange in the action log, which Migrate never walks;
        //   RecordingSchemaUpgrader rewrites those Efc 0s to null when the recording's snapshots predate V30.
        // V30→V31: flight plan gains AltitudeFix / AltitudeAfterFixFeet / AltitudeFixPassed / AltitudeFixApproached,
        //   IntrafacilityRemarks, CruiseMach, IsSpeedClassified; the Remarks key now holds the interfacility remarks; no data
        //   transformation.
        // V31: Added the ERAM vertical-conformance latch to AircraftEramStateDto (ReachedAssignedAltitude, ConformanceKey).
        //   No data transformation: both are optional, and an older snapshot's false/null reads as never evaluated, so the
        //   next tick stores the current assignment and re-evaluates the latch, as for a new aircraft. No bump — the fields
        //   are optional with a clean default and there is nothing to transform.
        // V31→V32: the per-aircraft ERAM IsDwellLocked, LeaderDirection, LeaderLength and DriHaloType became per-sector
        //   state (AircraftEramStateDto.SectorDisplays, keyed by facility and sector). No data transformation: the legacy
        //   values name no sector, so they are skipped on read and every sector restores at CRC's defaults (no dwell lock,
        //   the default leader, no halo). The step exists so the version names the reinterpretation.
        // V32: Added ScenarioSnapshotDto.SoloRpoCommandsAllowed. No bump — additive and optional, an older snapshot reads false.
        // V32→V33: AircraftGroundOpsDto.IsScriptedDeparture replaced by InitialCallup (the initial call-up plan the loader
        //   sets) and SpawnTaxiway added. A scripted departure never called, so it maps to None; any other aircraft whose
        //   call-up decision was still open and that still sits at its stand (current phase AtParking) would have made the
        //   stand call, so it maps to StandCall; the rest (an airborne arrival never decided) to None. The legacy field is
        //   nulled so a rewritten snapshot drops it. SpawnTaxiway stays null: the pre-snap position was never recorded.
        // V33: Added CommandBlockDto.IsScenarioScripted. No bump — additive and optional, an older snapshot reads false.
        // V33: Added StripBayRackSnapshotDto.AutoSort. No bump — additive and optional, an older snapshot reads false, and
        //   false is left out of the JSON.
        // V33: Added ScenarioSnapshotDto.ActiveRunways. No bump — additive and optional, and the field is left out of the
        //   JSON while the room has named no runways, so an older snapshot reads no runways and an empty room writes none.
        // V33: Added EramSectorDisplayDto.IsFourthLineSuppressed. No bump — additive and optional, an older snapshot reads
        //   false (line 4 not suppressed for any sector).
        if (snapshot.SchemaVersion < 4)
        {
            foreach (AircraftSnapshotDto ac in snapshot.Aircraft)
            {
                // A legacy snapshot can carry a null FlightPlan (the lenient resolver permits it);
                // there is nothing to seed then, so skip rather than dereference.
                if (ac.FlightPlan is { AircraftType: null or "" })
                {
                    ac.FlightPlan.AircraftType = ac.AircraftType;
                }
            }
        }

        if (snapshot.SchemaVersion < 30)
        {
            foreach (AircraftSnapshotDto ac in snapshot.Aircraft)
            {
                if (ac.HoldAnnotation is { Efc: 0 } hold)
                {
                    hold.Efc = null;
                }
            }
        }

        if (snapshot.SchemaVersion < 33)
        {
            foreach (AircraftSnapshotDto ac in snapshot.Aircraft)
            {
                // A legacy snapshot can carry a null Ground (the lenient resolver permits it); nothing to derive then.
                if (ac.Ground is { } ground)
                {
                    ground.InitialCallup = LegacyInitialCallup(ground, IsAtParking(ac.Phases));
                    ground.LegacyIsScriptedDeparture = null;
                }
            }
        }

        // V33→V34: BlockTriggerDto.Radial renamed TrueRadial, and IssuedRadial (the magnetic radial as issued) added. The old
        //   engine compared Radial as a true bearing from the fix, so it carries into TrueRadial and old replays fire where they
        //   did. Only an FRD trigger's Radial was surely the issued radial (every ReachFrdPoint came from AT {fix}{radial}{dist});
        //   an InterceptRadial's may be JAWY's true segment course, so its IssuedRadial stays null.
        if (snapshot.SchemaVersion < 34)
        {
            foreach (AircraftSnapshotDto ac in snapshot.Aircraft)
            {
                MigrateLegacyRadials(ac.Queue);
            }
        }

        // V34→V35: ScenarioSnapshotDto.AutoCrossRunway (bool) replaced by AutoCrossRunwayMode (Off / All / InactiveOnly). The
        //   old switch pre-cleared every crossing when on, so true maps to All and false (or a snapshot without it) to Off,
        //   and those replays clear exactly the crossings they did. The legacy field is nulled so a rewritten snapshot drops it.
        if (snapshot.SchemaVersion < 35)
        {
            snapshot.Scenario.AutoCrossRunwayMode =
                (snapshot.Scenario.LegacyAutoCrossRunway == true) ? AutoCrossRunwayMode.All : AutoCrossRunwayMode.Off;
            snapshot.Scenario.LegacyAutoCrossRunway = null;
        }

        // V35→V36: the single scenario-wide ScenarioSnapshotDto.AsdexSafetyLogicConfig replaced by AsdexSafetyLogicConfigs (one
        //   per ASDE-X facility), and AsdexSafetyAlertDto gained FacilityId. A legacy config and the legacy alerts move under one
        //   facility: the snapshot's PrimaryAirportId, a four-letter id losing its leading ICAO "K". With no PrimaryAirportId
        //   there is no facility to file them under, so both are dropped with a warning; the next tick re-raises whatever alert
        //   a configuration still standing warrants. The legacy field is nulled so a rewritten snapshot drops it.
        if (snapshot.SchemaVersion < 36)
        {
            MigrateLegacyAsdexSafetyLogic(snapshot.Scenario);
        }

        // V36→V37: NavigationTargetDto.SpeedTransmissionId added, the transmission that set a fix's speed restriction, apart
        //   from CrossingTransmissionId, which now answers for the crossing altitude only. Through V36 the crossing stamp also
        //   marked the speed, so it is copied onto every fix that carries both it and a speed restriction, in the live route and
        //   every route a phase keeps, and those replays keep or restore the speeds they did.
        if (snapshot.SchemaVersion < 37)
        {
            foreach (AircraftSnapshotDto ac in snapshot.Aircraft)
            {
                MigrateLegacySpeedStamps(ac);
            }
        }

        // V37→V38: ControlTargetsDto.SpeedMaxHeld added, true while SMAX ("maintain maximum forward speed") is in force, and
        //   NavigationTargetDto.RevertSpeedMax, true on a crossing fix past which SMAX is armed again. No aircraft before V38
        //   could have been given SMAX, so both members' absence restores false and needs no step.

        // V38→V39: StateSnapshotDto.FrequencyTransmissionTimes (the second each transmission started, the meter then
        //   counting transmissions) replaced by FrequencyTransmissions (start and duration, the meter now judging dead air).
        //   Each stored time becomes a LegacyTransmissionSeconds transmission from that second; a snapshot without times
        //   restores an empty meter. The legacy field is nulled so a rewritten snapshot drops it. (V65 moves the result under
        //   the default frequency key, below.)
        if (snapshot.SchemaVersion < 39)
        {
            MigrateLegacyFrequencyTransmissionTimes(snapshot);
        }

        // V39→V40: FollowingPhaseDto.HasBeenOnClearedRunway (the follower had been on some cleared runway, the whole clearance
        //   spent once clear of all) replaced by BeenOnClearedRunways (each runway spent on its own once clear of it). A true
        //   flag marks every cleared runway been-on, so each is spent once the follower is clear of it, as all were together;
        //   false or absent marks none. The legacy field is nulled so a rewritten snapshot drops it.
        if (snapshot.SchemaVersion < 40)
        {
            foreach (FollowingPhaseDto follow in snapshot.Aircraft.SelectMany(static ac => ac.Phases?.Phases ?? []).OfType<FollowingPhaseDto>())
            {
                MigrateLegacyBeenOnClearedRunway(follow);
            }
        }

        // V40→V41: AsdexAlertKind lost TaxiOntoActiveRunway (stored as 2): an aircraft taxiing onto an active runway now
        //   raises an occupied-runway alert, as vNAS does; the alert texts became vNAS's (a "RWY " prefix on the first
        //   line, the callsigns separated by ", ", new third lines); AsdexSafetyAlertDto.GoAround was added, whose
        //   absence reads false. Every standing alert of an older snapshot is dropped, whatever its kind: its stored
        //   lines cannot be rebuilt from the snapshot (the first two carry the old format and the third the old text,
        //   and a closed-runway alert does not say whether its aircraft was an arrival, which decides between "RWY
        //   CLOSED" and "RWY CLOSED, GO AROUND" and GoAround), and ApplyAsdexDetection never rewrites a standing alert.
        //   Dropped, the next tick raises each one again from live state under the same id in the current text, at the
        //   cost of one extra aural.
        if (snapshot.SchemaVersion < 41)
        {
            snapshot.Scenario.ActiveAsdexAlerts?.Clear();
        }

        // V41→V42: CTO/LUAW runway grammar; no snapshot data changes, the version stamps recordings so their actions are
        //   rewritten on load (DepartureGrammarCanonicalRewriter, gated in RecordingArchive.ReadActions and
        //   RecordingSchemaUpgrader on the first snapshot's schema).

        // V42→V43: ProcedureLegDto.RadialDeclinationDeg added, the declination a CR/VR leg's termination radial was
        //   charted against — its reference navaid's variation of record, not the aircraft's live one. No data
        //   transformation: the radial legs a pre-V43 snapshot already carries read null and convert with the live
        //   declination exactly as they did when that snapshot was taken, so those legs replay unchanged. A departure
        //   the older recording clears after that snapshot resolves its legs under V43, and so flies the corrected
        //   radial.

        // V43→V44: AltitudeRestrictionDto.Source added, recording who wrote a route altitude restriction: the published
        //   procedure, a published approach segment, a controller's crossing, or a phase inserting the pilot's own plan.
        //   Through V43 only a controller's crossing left a record — NavigationTargetDto.CrossingTransmissionId, stamped by a
        //   CFIX or a constrained DCTF — so every route fix carrying both it and an altitude restriction migrates as Atc
        //   and every other restriction stays the published procedure's, except the points the pattern phases insert as the
        //   pilot's own plan: a fix named PTN-ENTRY (PatternEntryPhase) or TDROP-OUT, TDROP-LI or TDROP-ABM
        //   (TeardropReentryPhase) migrates as System, so a snapshot taken mid-pattern-entry or mid-teardrop keeps its
        //   descent in force (those phases write their route in OnStart and their FromSnapshot rebuilds nothing). An
        //   approach-inserted restriction still migrates as Procedure; only a replay that runs the clearance again writes
        //   Approach onto the regenerated route.
        if (snapshot.SchemaVersion < 44)
        {
            foreach (AircraftSnapshotDto ac in snapshot.Aircraft)
            {
                MigrateLegacyAltitudeRestrictionSources(ac);
            }
        }

        // V44→V45: PendingApproachDto.ConnectingFix added, the STAR fix a deferred approach joins; the approach's altitudes
        //   take effect once the aircraft is past it. No data transformation: a pre-V45 pending clearance reads null, which
        //   keeps its approach altitudes in force while it is pending, as they were. A pre-V44 snapshot's appended approach
        //   fixes migrated as Procedure (V43→V44 above), so the approach arm never sees them.

        // V45→V46: the "unable to exit" latch moved from RunwayExitPhaseDto.ReportedNoExitAhead onto
        //   PhaseListDto.ReportedNoExitAhead, shared by the landing and the runway exit, and PhaseListDto.NoExitReachTestActive was
        //   added. A true legacy latch moves onto its own phase list, so an aircraft restored stopped after its call does not call
        //   again; the legacy field is nulled so a rewritten snapshot drops it. NoExitReachTestActive reads false on an older
        //   snapshot: no build before V46 judged an exit search by reach. LandingPhaseDto.RunwayExitSideResolved and
        //   RunwayExitSideValue were added too; an older snapshot reads unresolved, and the landing resolves the side on its next
        //   no-candidate rollout tick.
        if (snapshot.SchemaVersion < 46)
        {
            foreach (AircraftSnapshotDto ac in snapshot.Aircraft)
            {
                MigrateLegacyReportedNoExitAhead(ac.Phases);
            }
        }

        // V46→V47: CommandBlockDto's enqueue-time "a speed was assigned in an earlier block of this transmission" flag was
        //   removed; a via or approach clearance now judges the speed in force when it fires, by ControlTargetsDto's new
        //   AssignedSpeedTransmissionId (the transmission that accepted it), and every transmission now takes an id. The old
        //   member no longer exists on the DTO, so deserialization drops it from an older snapshot's queued blocks and no data
        //   transformation is needed. An older snapshot carries no AssignedSpeedTransmissionId, which restores null: "no speed
        //   accepted in any known transmission", so a restored queued clearance cancels the speed in force even where the old
        //   flag would have left it standing.

        // V47→V48: AircraftSnapshotDto.HasLeftStudentFrequency became TunedPosition, the position the pilot is tuned to. An
        //   aircraft that had left the student's frequency restores tuned to TrackOwner.Elsewhere, since the old flag never
        //   recorded the target; one that had not (false or absent) restores with none, which reads as on the student's side.
        //   The legacy member is nulled so a rewritten snapshot drops it.
        if (snapshot.SchemaVersion < 48)
        {
            foreach (AircraftSnapshotDto ac in snapshot.Aircraft)
            {
                if ((ac.LegacyHasLeftStudentFrequency == true) && (ac.TunedPosition is null))
                {
                    ac.TunedPosition = TrackOwner.Elsewhere.ToSnapshot();
                }

                ac.LegacyHasLeftStudentFrequency = null;
            }
        }

        // V48→V49: RunwayExitPhaseDto.VoidedLahsoCrossingRunwayId added, the crossing runway of a LAHSO clearance voided by the
        //   predicted-overrun call, whose pavement the rollout must not come to rest on. No data transformation: an older snapshot
        //   reads null, no voided clearance, which is all a pre-V49 build knew of one.

        // V49→V50: RunwayExitPhaseDto.Vacated added, latched when the exit's tail passes the landing runway's holding position
        //   marking. No data transformation: an older snapshot reads false, and the restored exit runs the vacate side effects
        //   at the latch or at its stop, as a pre-V50 build ran them at the stop. TaxiingPhaseDto.PullUpCapKts and PullUpCapBarNodeId
        //   added, the speed cap a pull-up handed off at speed from a runway exit holds to before the parallel runway's bar. No data
        //   transformation: an older snapshot reads null, no cap. RunwayExitPhaseDto.PullUpReachKts added, the pull-up speed the
        //   exit's route end leads on to, planned at the route build. No data transformation: an older snapshot reads null, and the
        //   restored exit stops at its end, as a pre-V50 build did.

        // V50→V51: HoldingInPositionPhaseDto.NotClearReportPositions removed: a hold's not-clear report now goes to the position the
        //   pilot is tuned to, not to a list of student position types. No data transformation: the deserializer ignores the member
        //   an older snapshot still carries, and a rewritten snapshot drops it.

        // V51→V52: AircraftSnapshotDto.AirborneCheckInHeldWarned added, latched when the instructor is warned that an airborne
        //   check-in is held because the pilot is tuned to another position. No data transformation: an older snapshot reads
        //   false, so a held aircraft restored from a pre-V52 snapshot warns once, then latches.

        // V52→V53: AircraftSnapshotDto.ClearedDestination added, the airport the pilot was cleared to and flies direct to when
        //   its route runs out. Seeded from the filed destination (empty without a flight plan), as a spawn clears it, so an
        //   aircraft restored from a pre-V53 snapshot flies its route end as a live one would. NavigationTargetDto.IsClearanceLimitDirect
        //   added, marking the direct to that destination; written only when true. No data transformation: an older snapshot
        //   reads false.

        // V53 (no bump): NavigationTargetDto.ArrivalTrueCourse, HoldingPatternPhaseDto.IsClearanceLimitHold,
        //   IsMissedApproachHold and ClearanceLimitReported added, optional; an older snapshot reads null/false.
        //   PilotPendingRequestKind.FurtherClearance
        //   appended last. AircraftProcedureDto.SentPdcAltitudeKind and SentPdcAltitudeFt added, optional and written only
        //   when set; an older snapshot reads None/null, the facility default.
        // V56 (no bump): PilotPendingRequestKind.InitialContact appended last, so every earlier kind keeps its number; an older
        //   snapshot never holds it. NavigationTargetDto.ForceFlyBy added, marking a phase's own lead-in point as flown
        //   fly-by whatever its course change; written only when true, and an older snapshot reads false.
        //   CommandBlockDto.IsPassed added, written only when true; CommandQueueDto.CurrentBlockIndex is written as the first
        //   block not passed, and an older snapshot's blocks ahead of it restore as passed.
        //   CommandBlockDto.IsNavigationFollowUp added, written only when true; an older snapshot reads false, so its JRADO, JRADI,
        //   JAWY and DEPART follow-ons restore as conditionals.
        //   TrackedCommandDto.CompletesAtFix and HasReachedFix and CommandBlockDto.FollowsFinishedDirect added, written only when
        //   set; an older snapshot reads null/false, so its applied directs finish when the route is flown.
        //   ApproachNavigationPhaseDto.KeepsAltitudeHold added, marking a direct's lead-in that keeps a held altitude;
        //   written only when true, and an older snapshot reads false.
        if (snapshot.SchemaVersion < 53)
        {
            foreach (AircraftSnapshotDto ac in snapshot.Aircraft)
            {
                ac.ClearedDestination ??= (ac.FlightPlan is { HasFlightPlan: true } plan) ? plan.Destination : "";
            }
        }

        // V53→V54: each DelayedSpawnDto carries its aircraft as an AircraftSnapshotDto (Aircraft, phases included) beside the
        //   loader's metadata (SpawnDelaySeconds, DeferralReason, PresetCommands, AutoTrackConditions, AutoTrackMessages),
        //   restored through AircraftState.FromSnapshot, and AircraftJson is written no more. No data transformation: an older
        //   snapshot's AircraftJson still loads as it did, its queued spawns without the phases it never wrote (nothing in its
        //   data rebuilds them). Strip items, bays, vTDLS items, active ops configs, dumped and expired keys and scheduled
        //   wilcos are also captured ordered by key, so a capture of a restored state equals the capture it came from; an
        //   older snapshot restores in whatever order it holds.

        // V54→V55: AircraftSnapshotDto.FiledCruiseAltitudeFt added, the altitude the pilot filed when the aircraft was created
        //   and climbs to on departure with no assigned altitude. Seeded from the plan's altitude as it stood in the snapshot
        //   (null without one, never 0), so a restored departure climbs as it would have before. That plan may have been
        //   amended since the spawn, while FiledAltitudeSpawnStateRewriter seeds a pre-55 tape's recorded spawns (a shadow's
        //   spawn state, an ADD's spawned aircraft, a generated-aircraft spawn) from the plan at spawn: a shadow amended
        //   before its assume can take a different filed altitude after a rewind to a pre-55 snapshot than in a replay from the
        //   start. Inherent to pre-55 data, which recorded no pilot's altitude.
        if (snapshot.SchemaVersion < 55)
        {
            foreach (AircraftSnapshotDto ac in snapshot.Aircraft)
            {
                ac.FiledCruiseAltitudeFt ??= ac.FlightPlan?.AltitudeCruiseFeet;
            }
        }

        // V55→V56: AircraftSnapshotDto.IsClearedIntoBravo removed; ClearedBravoIdent, HasEnteredClearedBravo and
        //   BravoExitSinceSeconds added (nullable / WhenWritingDefault), and PilotPendingRequestDto gained BravoWording. No
        //   data transformation — the old flag named no Class B, so a pre-56 snapshot restores no Class B clearance and the
        //   pilot asks again; a pre-56 open request restores 'into' wording. The removed field is ignored on read.

        // V56→V57: PushbackPhaseDto.KeepsItsPlan became KeptPlan, the kind of tow that keeps its plan (forced, free pose,
        //   push past), so a mid-push facing change is refused in words naming it. A legacy true migrates to FreePose when the
        //   move's own AmendmentGoalKind names a free pose, else to Forced: a pre-57 push past a point, or a marked-point move
        //   with no stand amendment, cannot be told from a forced one. False or absent migrates to None. The legacy field is
        //   nulled so a rewritten snapshot drops it.
        if (snapshot.SchemaVersion < 57)
        {
            foreach (AircraftSnapshotDto ac in snapshot.Aircraft)
            {
                MigrateLegacyKeepsItsPlan(ac.Phases);
            }
        }

        // V57→V58: ApproachFixDto.CrossingTransmissionId and HoldAfterAltitudeFt added (both nullable): the transmission of the
        //   kept direct's block whose crossing was written on the fix, and the maintain given in that transmission, held from
        //   the fix once the crossing is flown at a lead-in. No data transformation: a pre-58 fix restores both null, so a
        //   crossing on a lead-in restored from it is not flown there and the held altitude is kept, as for a crossing not
        //   given in the direct's block.

        // V58→V59: GroundNavigatorDto.ReacquireGateArmed added, the establish-straight gate's decision on the current straight,
        //   so a restore resumes it instead of re-deciding it from the restored speed. No data transformation: schema 58 carried
        //   no decision, so the field reads false and a straight restored from a pre-59 snapshot starts unarmed.

        // V59→V60: ApproachFixDto.SpeedTransmissionId added (nullable): the transmission of a controller's speed stamped on
        //   the fix, told apart from a published one so an ATC speed in force outranks the published speed alone. No data
        //   transformation: a pre-60 fix restores it null, so its speed reads as published and an ATC speed in force over it
        //   writes nothing at that fix, as it did before.

        // V60 (no bump): STurnPhaseDto.KeepApproachSpeed added, marking S-turns given before the FAF that keep the approach
        //   speed; written only when true, and an older snapshot reads false. ApproachNavigationPhaseDto.ResumeFromFixIndex
        //   added, the fix index a resume after those S-turns starts from; written only when set, and an older snapshot reads
        //   null. ApproachClearanceDto.MissedApproachTurnTriggerFt and MissedApproachFirstLegCourseDeg added, and
        //   GoAroundPhaseDto.ClimbBeyondTriggerFt, LegTrueCourseDeg, MapDistanceNm, MapFixLat, MapFixLon and MapInboundCourseDeg;
        //   optional and written only when set. An older snapshot reads null: its go-around flies runway heading to the
        //   missed-approach altitude, as before.

        // V60→V61: ScenarioSnapshotDto.AutoGoAroundOnOccupiedRunway (bool) replaced by AutoGoArounds (the reasons the room lets
        //   pilots go around for on their own). The old switch gated only the occupied-runway go-around and every other
        //   automatic go-around was ungated, so the reasons migrate to the simulation default (traffic spacing and approach
        //   quality) with runway occupied added when the switch was true. The legacy field is nulled so a rewritten snapshot
        //   drops it. AircraftApproachStateDto.SuppressedVisualLoss added, the reason a committed loss of visual reference was
        //   kept from going around; written only when set, and an older snapshot reads None.

        // V61 (no bump): ApproachNavigationPhaseDto.InterceptFixIndex and InterceptMode added, how a missed VI or CI leg into a
        //   fix is flown (its heading, the intercepted course, or direct); written only when set, and an older snapshot reads
        //   null, so the restored leg decides it anew from where the aircraft is. ApproachClearanceDto
        //   .MissedApproachFirstLegMagneticHeadingDeg added, a VA first leg's magnetic heading (MissedApproachFirstLegCourseDeg
        //   now holds CA and FA true courses only); written only for a VA, and an older snapshot's VA value, written there as a
        //   true course, reads as one. ApproachFixDto.InterceptHeadingDeg, InterceptIsCourse and InterceptInboundCourseDeg added,
        //   the VI or CI leg flown before a missed fix (its heading magnetic or course true, and the true course into the fix);
        //   ApproachClearanceDto.MissedApproachFinalHeadingDeg and MissedApproachFinalIsCourse added, the closing VM heading
        //   (magnetic) or FM course (true). All written only when set; an older snapshot reads null, its missed fixes flown to
        //   directly and its missed approach ending at its last fix.

        // V61 (no bump): ApproachFixDto.TurnDirection and InterceptTurnDirection added, the turn direction coded on the leg
        //   flown to a missed fix and on the VI or CI leg flown before it; written only when set, and an older snapshot reads
        //   null, its missed turns made the short way. ApproachNavigationPhaseDto.CodedTurn added, the coded turn direction the
        //   missed navigation set for the leg it flies, cleared as that leg ends; written only when set, and an older snapshot
        //   reads null, leaving a direction set before it to the physics. ApproachNavigationPhaseDto.RejoinedFixIndex added, the
        //   fix a controller's direct pointed the missed navigation at, where no coded turn is set; and FirstLegStartLat and
        //   FirstLegStartLon, where the first missed leg started after a CA, VA or FA climb, its coded turn measured from the
        //   climb's course to the bearing from there. All written only when set; an older snapshot reads null, the rejoined
        //   fix's coded turn measured fix to fix and the first leg from the MAP.

        // V61 (no bump): ApproachFixDto.LegTrueCourseDeg added, the true course of the CF leg flown to a missed fix, on which
        //   the coded turns onto and after that leg are measured; written only when set, and an older snapshot reads null, its
        //   coded turns measured on the fix-to-fix bearing.

        // V61 (no bump): GoAroundPhaseDto.HandsOverAtMissedApproachPoint added, a go-around that hands over to the missed
        //   navigation at the missed approach point; written only when true, and an older snapshot reads false and completes at
        //   its target altitude as before. GoAroundPhaseDto.MapDistanceNm removed: the MAP is a position (MapFixLat, MapFixLon),
        //   the runway threshold for a runway-fix MAP. An older snapshot carrying it (a MapInboundCourseDeg with no MapFixLat)
        //   takes the runway threshold as the MAP on its first tick after the restore.

        // V61 (no bump): GoAroundPhaseDto.LegIsCourse added, the first missed leg's LegTrueCourseDeg is a CA or FA course, flown
        //   past the MAP as a track corrected for the wind; written only when true, and an older snapshot reads null and flies
        //   the leg as a heading, uncorrected, as before.
        if ((snapshot.SchemaVersion < 61) && (snapshot.Scenario is { } scenario))
        {
            AutoGoAroundReasons legacy = AutoGoAroundReasonsExtensions.SimDefault;
            scenario.AutoGoArounds = (scenario.LegacyAutoGoAroundOnOccupiedRunway == true) ? legacy | AutoGoAroundReasons.RunwayOccupied : legacy;
            scenario.LegacyAutoGoAroundOnOccupiedRunway = null;
        }

        // V61 (no bump): FollowingPhaseDto.ControllerHoldShorts added, the controller's taxiway hold shorts a follow keeps;
        //   optional and written only when the follow has one, so an older snapshot reads null and restores none.

        // V61 (no bump): FinalApproachPhaseDto.SpeedGateNm added, the §5-7-1.b.4 speed window the final gates speed commands at;
        //   written only when the published FAF is closer than five miles, so an older snapshot reads null and restores five miles.

        // V61 (no bump): DownwindPhaseDto.HoldAltitudeUntilAbeamFt added, the altitude a CVA-built downwind holds until abeam in
        //   place of pattern altitude; written only when set, so an older snapshot reads null and the leg targets pattern altitude.

        // V61 (no bump): AircraftGroundOpsDto.TaxierHeldFor added, the tows a taxier held for in the last ground pass; written only
        //   when set, so an older snapshot reads null and a taxier inside a tow's floor is judged afresh on the first pass.

        // V61 (no bump): AircraftGroundOpsDto TowHoldElapsedSeconds and TowedFromStand are additive.

        // V61→V62: PushbackPhaseDto.MovePathAnchor and RunPathAnchor added, where each of a tug move's remaining-path caches
        //   last simulated (pose, progress and the continuation it was asked for), so a restore rebuilds the path a fresh run
        //   reuses. No data transformation: a pre-62 move restores both null and simulates from the live pose on first use, as
        //   it did before.

        // V62 (no bump): OdpDepartureDto and VcoaDepartureDto, new derived departure instructions; additive.

        // V62 (no bump): ProcedureLegDto.OnCourseTurn and JoinsRouteAhead added, the on-course turn and route join after an
        //   obstacle departure procedure's last leg; additive.

        // V62 (no bump): HoldingPatternPhaseDto.ClimbToAltitudeFt, written only when set.
        //   With it LegTimeByAltitude and SpeedCeilingHeld (written only when true) and PriorSpeedCeilingKts (written only when
        //   set); additive.

        // V62 (no bump): ProcedureLegDto HoldInboundTrueDeg/HoldLegMinutes and DepartureProcedurePhaseDto.ClimbHold are additive.

        // V62 (no bump): C6 ClimbOverAirport leg fields: ProcedureLegType.ClimbOverAirport appended last (ordinals unchanged),
        //   ProcedureLegDto.OrbitRadiusNm/CrossingCourseMagnetic/AirportId and DepartureProcedurePhaseDto.VcoaOrbitCentre/VcoaCrossing,
        //   each written only when set; additive.

        // V62 (no bump): ProcedureLegDto.SpeedLimit, an obstacle departure leg's speed limit and its end; absent reads as none,
        //   as pre-change legs flew.

        // V62 (no bump): DepartureProcedurePhaseDto SpeedLimitKts/PriorSpeedCeilingKts/SpeedLimitEndedLeg/SpeedLimitAltitudeReached, the
        //   obstacle departure speed limit held in flight, each written only when set; absent reads as none held, as pre-change phases flew.

        // V62 (no bump): DepartureProcedurePhaseDto.OwnedSpeedCeilingKts, the speed ceiling the limit's hold wrote while it is its own;
        //   InitialClimbPhaseDto OdpSpeedLimitKts/OdpPriorSpeedCeilingKts/OdpOwnedSpeedCeilingKts/OdpSpeedLimitCancelled, the same hold
        //   from liftoff. Each written only when set; absent reads as a ceiling not owned and no limit held, as pre-change phases flew.

        // V62 (no bump): OdpDepartureDto.Turn and VcoaDepartureDto.Turn, the controller's TL/TR; absent reads as no direction.
        //   DepartureProcedurePhaseDto.DirectTurnPending, a DF leg's published turn still to fly; absent reads false.

        // V62 (no bump): ProcedureLegDto.CrossingAtOrAboveFt, an ODP crossing floor at the leg's fix; absent reads null.
        // V62 (no bump): ProcedureLegDto.UnplannedCrossingHold, a climb hold inserted at a crossing fix reached low; absent reads false.
        // V63 (no bump): ProcedureLegDto.RemainWithinNm, DepartureProcedurePhaseDto.VcoaExcursionLogged; absent reads null/false.
        // V63 (no bump): ProcedureLegDto.CrossingCourseMagnetic on a DirectToFix leg marks a VCOA's crossing of a navaid or fix; no
        //   new field, and an older snapshot carries no such leg.
        // V63 (no bump): ProcedureLegDto.EndsAfterTurn, a SID's joined direct-to-fix leg that ends once its published turn is
        //   complete; absent reads false, so an older snapshot's leg flies to its fix as it did.

        // V62→V63: AircraftSnapshotDto.ClimbViaCruiseCapFt added, the altitude a climb via is capped at: the filed altitude's
        //   form, a single altitude or a block's ceiling, and null for any other form (above, fix-qualified, VFR, VFR-on-top).
        //   The plan's altitude form as it stood in the snapshot decides only whether the aircraft caps; the value is always
        //   FiledCruiseAltitudeFt (null without one). With no plan to tell the form, FiledCruiseAltitudeFt caps (today's
        //   behaviour). The form is read from the snapshot's plan, which an ERAM AM ALT or STARS amendment may have changed
        //   since the filing: an aircraft filed "A170" and amended to a single altitude migrates with a cap at 17,000, one filed
        //   at a single altitude and amended to an above form migrates with none. Inherent to pre-63 data: V62 never stored
        //   the filed notation.
        MigrateV63ClimbViaCap(snapshot);

        // V63→V64: PushbackPhaseDto.ProgressTravelTrueDeg, ProgressGridStep and HandOff added. A tug move flies a fixed
        //   1 ft grid of arcs, the planner's steps, a sub-tick at a time: its progress keeps the grid step it is part-way
        //   through and the tangent its path has reached (a pull's nose is aimed along the sub-tick's chord, not on it); a
        //   move run on into at speed begins its grid on the previous move's end (the hand-off). No data transformation: a
        //   pre-64 move restores all three null, begins a grid step from the live pose on its next tick and reads its travel
        //   off the nose until then.

        // V64 (no bump): CommandBlockDto.FacilityHint and DeferredDispatchDto.FacilityHint added;
        // an older snapshot reads null, which falls back to the student position's facility as before.

        // V64→V65: StateSnapshotDto.Frequency and FrequencyTransmissions (the one frequency's queue, gates and meter) replaced
        //   by Frequencies, one FrequencySnapshotDto per position key. The old single frequency was the default key's
        //   (SimulationWorld.DefaultFrequencyKey), so both legacy members move under it unchanged and are nulled.
        if (snapshot.SchemaVersion < 65)
        {
            MigrateLegacySingleFrequency(snapshot);
        }

        // V65→V66: consolidation's verbs moved from CON / CON+ to CONS / CONS+, and CON became an alias of Contact. No snapshot
        //   data transformation: recorded text written before 66 is rewritten on load (ConsolidationVerbCanonicalRewriter, gated
        //   in RecordingArchive.ReadActions, RecordingSchemaUpgrader and the server's recording and checkpoint loads).

        // V66→V67: RunwayExitPhaseDto.BacktrackStarted added, whether a forced rollout's backtrack route is built and its
        //   rollout datum flipped to the reciprocal. An additive nullable field: a pre-67 snapshot restores it false.
        //   No data transformation.

        // V67→V68: HoldShortPointDto.ExemptFromNodeId added. No data transformation: an older snapshot reads null, so its bars
        //   bind on every pass, as before.

        snapshot.SchemaVersion = CurrentSchemaVersion;
    }

    /// <summary>
    /// Seeds each pre-V63 aircraft's climb-via cap: its filed cruise altitude when its plan's form caps (or it has no plan),
    /// else none.
    /// </summary>
    private static void MigrateV63ClimbViaCap(StateSnapshotDto snapshot)
    {
        if (snapshot.SchemaVersion >= 63)
        {
            return;
        }

        foreach (AircraftSnapshotDto ac in snapshot.Aircraft ?? [])
        {
            ac.ClimbViaCruiseCapFt =
                (
                    (ac.FiledCruiseAltitudeFt is { } filed)
                    && ((ac.FlightPlan is not { } plan) || (plan.ToPlannedAltitude().ClimbViaCapFeet is not null))
                )
                    ? filed
                    : null;
        }
    }

    /// <summary>Turns each pre-V57 tug move's KeepsItsPlan flag into its kind; a legacy snapshot may carry no phase list.</summary>
    private static void MigrateLegacyKeepsItsPlan(PhaseListDto? phases)
    {
        foreach (PushbackPhaseDto move in phases?.Phases?.OfType<PushbackPhaseDto>() ?? [])
        {
            if (move.LegacyKeepsItsPlan == true)
            {
                move.KeptPlan = (move.AmendmentGoalKind == TugGoalKind.FreePose) ? PushPlanKind.FreePose : PushPlanKind.Forced;
            }

            move.LegacyKeepsItsPlan = null;
        }
    }

    /// <summary>Moves a pre-V46 runway exit's "unable to exit" latch onto its phase list; a legacy snapshot may carry no phase list.</summary>
    private static void MigrateLegacyReportedNoExitAhead(PhaseListDto? phases)
    {
        // A legacy snapshot can carry a null phase list or phases (the lenient resolver permits it); nothing to move then.
        if (phases?.Phases is not { } list)
        {
            return;
        }

        foreach (RunwayExitPhaseDto exit in list.OfType<RunwayExitPhaseDto>())
        {
            if (exit.LegacyReportedNoExitAhead == true)
            {
                phases.ReportedNoExitAhead = true;
            }

            exit.LegacyReportedNoExitAhead = null;
        }
    }

    /// <summary>Turns a pre-V40 follow's been-on flag into the runways it marks been on: every cleared runway, or none.</summary>
    private static void MigrateLegacyBeenOnClearedRunway(FollowingPhaseDto follow)
    {
        if (follow.LegacyHasBeenOnClearedRunway == true)
        {
            follow.BeenOnClearedRunways = [.. follow.CrossingClearedRunways];
        }

        follow.LegacyHasBeenOnClearedRunway = null;
    }

    /// <summary>Turns a pre-V39 snapshot's transmission start times into transmissions of <see cref="LegacyTransmissionSeconds"/>.</summary>
    private static void MigrateLegacyFrequencyTransmissionTimes(StateSnapshotDto snapshot)
    {
        if (snapshot.LegacyFrequencyTransmissionTimes is { Count: > 0 } times)
        {
            snapshot.LegacyFrequencyTransmissions =
            [
                .. times.Select(start => new FrequencyTransmissionDto { Start = start, Duration = LegacyTransmissionSeconds }),
            ];
        }

        snapshot.LegacyFrequencyTransmissionTimes = null;
    }

    /// <summary>Moves a pre-V65 snapshot's single frequency under the default frequency key.</summary>
    private static void MigrateLegacySingleFrequency(StateSnapshotDto snapshot)
    {
        if ((snapshot.LegacyFrequency is not null) || (snapshot.LegacyFrequencyTransmissions is not null))
        {
            snapshot.Frequencies =
            [
                new FrequencySnapshotDto
                {
                    Key = SimulationWorld.DefaultFrequencyKey,
                    Transmissions = snapshot.LegacyFrequencyTransmissions,
                    State = snapshot.LegacyFrequency,
                },
            ];
        }

        snapshot.LegacyFrequency = null;
        snapshot.LegacyFrequencyTransmissions = null;
    }

    /// <summary>Gives each fix a pre-V37 aircraft carries with a crossing stamp and a speed restriction that stamp as its speed stamp.</summary>
    private static void MigrateLegacySpeedStamps(AircraftSnapshotDto ac)
    {
        foreach (NavigationTargetDto fix in LegacyRoutes(ac).SelectMany(route => route))
        {
            if ((fix.CrossingTransmissionId is { } stamp) && (fix.SpeedRestriction is not null))
            {
                fix.SpeedTransmissionId = stamp;
            }
        }
    }

    /// <summary>
    /// Marks a pre-V44 fix's altitude restriction Atc when the crossing stamp says a controller wrote it, and System when
    /// the fix is one a pattern phase inserts (<see cref="PatternPhaseFixNames"/>).
    /// </summary>
    private static void MigrateLegacyAltitudeRestrictionSources(AircraftSnapshotDto ac)
    {
        foreach (NavigationTargetDto fix in LegacyRoutes(ac).SelectMany(route => route))
        {
            if (fix.AltitudeRestriction is not { } restriction)
            {
                continue;
            }

            if (fix.CrossingTransmissionId is not null)
            {
                restriction.Source = (int)CifpAltitudeRestrictionSource.Atc;
            }
            else if (PatternPhaseFixNames.Contains(fix.Name))
            {
                restriction.Source = (int)CifpAltitudeRestrictionSource.System;
            }
        }
    }

    /// <summary>
    /// The navigation routes a snapshot carries for <paramref name="ac"/>: the live route, the departure clearance's, and the
    /// routes its phases keep to fly or resume later. A legacy snapshot can carry a null Targets or Phases (the lenient
    /// resolver permits it), which has none.
    /// </summary>
    private static IEnumerable<List<NavigationTargetDto>> LegacyRoutes(AircraftSnapshotDto ac)
    {
        if (ac.Targets is { NavigationRoute: { } live })
        {
            yield return live;
        }

        if (ac.Phases is not { } phases)
        {
            yield break;
        }

        if (phases.DepartureClearance is { DepartureRoute: { } cleared })
        {
            yield return cleared;
        }

        foreach (PhaseDto phase in phases.Phases ?? [])
        {
            List<NavigationTargetDto>? kept = phase switch
            {
                AirspaceBoundaryHoldPhaseDto hold => hold.OriginalRoute,
                InitialClimbPhaseDto climb => climb.DepartureRoute,
                DepartureProcedurePhaseDto procedure => procedure.PostRoute,
                _ => null,
            };
            if (kept is not null)
            {
                yield return kept;
            }
        }
    }

    /// <summary>Files a pre-V36 snapshot's single safety-logic configuration and its alerts under the primary airport's facility.</summary>
    private static void MigrateLegacyAsdexSafetyLogic(ScenarioSnapshotDto scenario)
    {
        if ((scenario.LegacyAsdexSafetyLogicConfig is null) && (scenario.ActiveAsdexAlerts is not { Count: > 0 }))
        {
            return;
        }

        if (scenario.PrimaryAirportId is not { Length: > 0 } primaryAirportId)
        {
            Log.SnapshotBeforeSchema36HasAn();
            scenario.LegacyAsdexSafetyLogicConfig = null;
            scenario.ActiveAsdexAlerts = null;
            return;
        }

        string facilityId = NavigationDatabase.NormalizeAirport(primaryAirportId);
        if (scenario.LegacyAsdexSafetyLogicConfig is { } legacy)
        {
            scenario.AsdexSafetyLogicConfigs = new Dictionary<string, AsdexSafetyLogicConfigDto>(StringComparer.Ordinal) { [facilityId] = legacy };
        }

        foreach (AsdexSafetyAlertDto alert in scenario.ActiveAsdexAlerts ?? [])
        {
            alert.FacilityId = facilityId;
        }

        scenario.LegacyAsdexSafetyLogicConfig = null;
    }

    /// <summary>Moves each trigger's pre-V34 <c>Radial</c> into <see cref="BlockTriggerDto.TrueRadial"/>; a legacy queue may be null.</summary>
    private static void MigrateLegacyRadials(CommandQueueDto? queue)
    {
        if (queue?.Blocks is not { } blocks)
        {
            return;
        }

        foreach (CommandBlockDto block in blocks)
        {
            if (block.Trigger is not { LegacyRadial: { } legacyRadial } trigger)
            {
                continue;
            }

            trigger.TrueRadial = legacyRadial;
            if (trigger.Type == (int)BlockTriggerType.ReachFrdPoint)
            {
                trigger.IssuedRadial = legacyRadial;
            }

            trigger.LegacyRadial = null;
        }
    }

    private static InitialCallupPlan LegacyInitialCallup(AircraftGroundOpsDto ground, bool atParking)
    {
        bool decisionOpen = (ground.LegacyIsScriptedDeparture != true) && !ground.InitialCallupDecisionProcessed;
        return (decisionOpen && atParking) ? InitialCallupPlan.StandCall : InitialCallupPlan.None;
    }

    /// <summary>Whether the aircraft's current phase is <see cref="AtParkingPhaseDto"/>; a legacy snapshot may carry no phase list.</summary>
    private static bool IsAtParking(PhaseListDto? phases)
    {
        if (phases?.Phases is not { } list)
        {
            return false;
        }

        return (phases.CurrentIndex >= 0) && (phases.CurrentIndex < list.Count) && (list[phases.CurrentIndex] is AtParkingPhaseDto);
    }
}

internal static partial class SnapshotSchemaMigratorLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Snapshot before schema 36 has an ASDE-X safety-logic configuration or alerts "
            + "but no primary airport to file them under; dropping them"
    )]
    internal static partial void SnapshotBeforeSchema36HasAn(this ILogger logger);
}
