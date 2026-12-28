using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Mva;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Situation;

namespace Yaat.Sim.LiveTraffic;

/// <summary>
/// What <see cref="LiveTrafficAssumer.Rollback"/> needs to make an assumed aircraft a live-traffic shadow again:
/// everything <see cref="LiveTrafficAssumer.Assume"/> replaces, captured before it seeds anything. The rollback is a
/// pure function of the aircraft and this token — no RNG, no recorded action, nothing outside the aircraft — so a
/// replay of the same refused command re-derives the same shadow at the same second.
/// <para>
/// Three invariants of a shadow are what make the token safe, and they are owned elsewhere: it has <b>no phase list</b>
/// (so <see cref="Phases"/> can be a reference — the seed's approach install would otherwise mutate the captured
/// object in place through <c>PhaseList.Clear</c>; <see cref="LiveTrafficAssumer.Assume"/> throws rather than trust
/// this silently), <b>no pending observations</b> and <b>no armed reports or queued transmissions</b> (nothing ticks
/// a shadow's pilot and no <c>REPORT</c> can be issued to one). The lists are captured anyway so that a change to any
/// of the three cannot leak seeded state onto a restored shadow.
/// </para>
/// </summary>
public readonly record struct AssumeUndo
{
    /// <summary>The satellite the aircraft was driven by — the same object, so its sample history survives.</summary>
    public required AircraftLiveTraffic LiveTraffic { get; init; }

    public required PhaseList? Phases { get; init; }

    /// <summary>The tower plan before the assume, which the seed writes over (a cleared landing, a rolling takeoff).</summary>
    public required TowerPlan? TowerPlan { get; init; }

    /// <summary>The last runway use before the assume, which seeding a rolling takeoff writes over; a shadow has none.</summary>
    public required LastRunwayUse? LastRunwayUse { get; init; }

    /// <summary>The aircraft's field before the seed; a shadow carries none.</summary>
    public required string AirportId { get; init; }

    public required ControlTargetsDto Targets { get; init; }

    public required AircraftProcedureDto Procedure { get; init; }

    public required AircraftApproachStateDto Approach { get; init; }

    /// <summary>Warnings the aircraft already carried; the seed's own notes are appended past this and are dropped.</summary>
    public required int PendingWarningCount { get; init; }

    /// <summary>
    /// A copy, not a count: the seed's approach install <em>removes</em> entries
    /// (<c>ApproachCommandHandler.ClearExistingPhases</c> drops every traffic-acquisition observation), which a
    /// truncation could not undo.
    /// </summary>
    public required IReadOnlyList<PilotObservation> PendingObservations { get; init; }

    /// <summary>Solo pilot transmissions the first seeded phase's <c>OnStart</c> can queue; appended, so a count.</summary>
    public required int PendingPilotTransmissionCount { get; init; }

    /// <summary>The RPO-mode form of the same transmissions.</summary>
    public required int PendingPilotSpeechCount { get; init; }

    /// <summary>
    /// The plan's rules before the seed. When they were Unknown the seed rewrote them to VFR, or to IFR at or above the
    /// Class A floor, and re-kinded the filed altitude, so the rollback puts them, the altitude and the altitude's ERAM and
    /// fix-passage state back.
    /// </summary>
    public required string FlightRules { get; init; }

    /// <summary>The plan's filed altitude before the seed.</summary>
    public required PlannedAltitude FiledAltitude { get; init; }

    /// <summary>The plan's ERAM assigned altitude before the seed.</summary>
    public required int? EramAssignedAltitudeFeet { get; init; }

    /// <summary>The filed altitude's fix-passage flag before the seed.</summary>
    public required bool AltitudeFixApproached { get; init; }

    /// <summary>The filed altitude's fix-passage flag before the seed.</summary>
    public required bool AltitudeFixPassed { get; init; }
}

/// <summary>
/// <c>ASSUME</c>: converts a live-traffic shadow in place into an ordinary simulated aircraft. Never
/// refused — the RPO always gets control — so the job is to seed a controllable state for whatever
/// the aircraft is doing: clearance fields from the feed win, then the inference rules
/// (level/climbing/descending, established on a final, initial climb, route rejoin, hold, VFR,
/// runway/surface kinds via <see cref="RunwayOccupancy"/>). Nothing is said on frequency: the real
/// crew has been talking to the controller all along.
/// </summary>
public static class LiveTrafficAssumer
{
    private static readonly ILogger Log = SimLog.CreateLogger("LiveTrafficAssumer");

    /// <summary>Above 10 000 ft the speed seed is clamped to this band around the type's default; physics then holds it to Vmo/Mmo.</summary>
    public const double SpeedClampLowRatio = 0.75;
    public const double SpeedClampHighRatio = 1.25;

    /// <summary>14 CFR §91.117: the IAS seed is capped at 250 kt below 10 000 ft (anything above is a wind-model artefact).</summary>
    public const double SpeedLimitBelow10kKts = 250;

    /// <summary>Below this a VFR cruising altitude (§91.159) is not required; a descending VFR aircraft levels instead of targeting one.</summary>
    public const double VfrCruisingAltitudeFloorFt = 3_500;
    public const double MachSeedFloorFt = 24_000;

    /// <summary>Level when the last samples span ≤ 200 ft (Mode C is 100-ft quantised) and the smoothed rate is ≤ 400 fpm.</summary>
    public const double LevelAltitudeSpanFt = 200;
    public const double LevelMaxVerticalSpeedFpm = 400;
    public const int LevelSampleCount = 3;

    /// <summary>Descent floor when neither the feed nor a procedure gives a target: destination elevation + this, to the next 1 000 ft.</summary>
    public const double DescentFloorAboveFieldFt = 2_000;

    /// <summary>Established on a final: within the approach gate, ≤ 10° off the final course, ≤ 0.3 nm cross-track.</summary>
    public const double EstablishedHeadingDeg = 10;
    public const double EstablishedCrossTrackNm = 0.3;

    /// <summary>Visual-approach install: inside the gate, ≤ 30° off the final, ≤ 1 nm cross-track, within 10 nm, field VMC.</summary>
    public const double VisualHeadingDeg = 30;
    public const double VisualCrossTrackNm = 1.0;
    public const double VisualMaxDistanceNm = 10;
    public const int VmcCeilingFt = 1_000;
    public const double VmcVisibilitySm = 3;

    /// <summary>Initial climb: airborne, climbing, within this of a runway end, aligned within <see cref="InitialClimbHeadingDeg"/>.</summary>
    public const double InitialClimbDistanceNm = 3;
    public const double InitialClimbHeadingDeg = 30;
    public const double ClimbingMinFpm = 300;

    /// <summary>Route rejoin: the candidate fix must be within this cone of the track and at least the larger of 2 nm / 30 s ahead.</summary>
    public const double RejoinConeDeg = 45;
    public const double RejoinMinDistanceNm = 2;
    public const double RejoinMinSeconds = 30;
    public const double ArrivalProfileDistanceNm = 30;

    /// <summary>Hold signature: ≥ 180° of turn over ≤ 90 s within 3 nm (AIM 5-3-8: 3°/s standard rate with straight legs between).</summary>
    public const double HoldTurnSumDeg = 180;
    public const double HoldWindowSeconds = 90;
    public const double HoldMaxDisplacementNm = 3;

    /// <summary>A rollout still faster than this gets <see cref="RunwayExitPhase"/> rather than a bare ground state.</summary>
    public const double RolloutExitMinSpeedKts = 30;

    /// <summary>The amber note an ASSUME of a shadow with Unknown flight rules adds when it seeds the aircraft VFR.</summary>
    public const string UnknownRulesSeededVfrNote = "Flight rules were unknown from the feed; seeded VFR";

    /// <summary>The note when the shadow with Unknown rules is at or above <see cref="ClassAFloorFt"/> and is seeded IFR instead.</summary>
    public const string UnknownRulesSeededIfrNote = "Flight rules were unknown from the feed; seeded IFR (Class A)";

    /// <summary>Class A floor, 18 000 ft MSL (AIM 3-2-2; 14 CFR §71.33): IFR unless ATC authorizes otherwise (§91.135(d)).</summary>
    public const double ClassAFloorFt = 18_000;

    /// <summary>
    /// Takes the shadow. <paramref name="undo"/> comes back with everything the seed is about to replace, for the
    /// caller that has to hand the aircraft back (<c>CommandDispatcher</c>'s shadow gate, when the command the
    /// aircraft was taken for is refused); null when there was nothing to assume.
    /// </summary>
    public static CommandResult Assume(AircraftState aircraft, DispatchContext ctx, out AssumeUndo? undo)
    {
        undo = null;
        if (aircraft.LiveTraffic is not { } lt)
        {
            return new CommandResult(false, $"{aircraft.Callsign} is not live traffic");
        }

        // The token captures the phase list by reference, and the seed's approach install clears whatever list is
        // there in place (ApproachCommandHandler.ClearExistingPhases) — which would empty the captured one too. A
        // shadow has no phases (LiveTrafficKinematics.CreateShadow, and the tick loop never gives it any), so this
        // says so out loud instead of letting a future change corrupt a rollback silently.
        if (aircraft.Phases is not null)
        {
            throw new InvalidOperationException(
                $"{aircraft.Callsign} is a live-traffic shadow with a phase list; "
                    + "the assume undo captures Phases by reference and a shadow must have none"
            );
        }

        undo = new AssumeUndo
        {
            LiveTraffic = lt,
            Phases = aircraft.Phases,
            TowerPlan = aircraft.TowerPlan,
            LastRunwayUse = aircraft.LastRunwayUse,
            AirportId = aircraft.AirportId,
            Targets = aircraft.Targets.ToSnapshot(),
            Procedure = aircraft.Procedure.ToSnapshot(),
            Approach = aircraft.Approach.ToSnapshot(),
            PendingWarningCount = aircraft.PendingWarnings.Count,
            PendingObservations = [.. aircraft.PendingObservations],
            PendingPilotTransmissionCount = aircraft.PendingPilotTransmissions.Count,
            PendingPilotSpeechCount = aircraft.PendingPilotSpeech.Count,
            FlightRules = aircraft.FlightPlan.FlightRules,
            FiledAltitude = aircraft.FlightPlan.Altitude,
            EramAssignedAltitudeFeet = aircraft.FlightPlan.EramAssignedAltitudeFeet,
            AltitudeFixApproached = aircraft.FlightPlan.AltitudeFixApproached,
            AltitudeFixPassed = aircraft.FlightPlan.AltitudeFixPassed,
        };

        LiveTrafficKinematics.Advance(aircraft, 0, ctx.Weather, ctx.ScenarioElapsedSeconds, ctx.SessionStartUtc.Date);
        // Outlives the satellite: it is what tells UNASSUME there is a feed to hand this aircraft back to. A flag
        // rather than the feed identity, which is null for a track no product gave a GUFI.
        aircraft.AssumedFromLiveTraffic = true;
        aircraft.LiveTraffic = null;
        // An assumed aircraft is cleared to its filed destination, as a scenario spawn is.
        // The pilot's filed altitude is the one seeded when the shadow spawned (null when the feed filed none); a
        // controller's amendment to the shadow's plan before the assume is data only.
        aircraft.ClearToFiledDestination();
        aircraft.Queue.Blocks.Clear();
        aircraft.DeferredDispatches.Clear();

        var notes = new List<string>();
        NoteEmergencySquawk(aircraft, notes);
        if (lt.IsCoasting)
        {
            notes.Add("assumed from a coasting track — position is dead-reckoned; verbal coordination required (§5-4-5)");
        }

        string summary = SeedWithRules(aircraft, lt, ctx, notes);

        foreach (string note in notes)
        {
            aircraft.PendingWarnings.Add(note);
        }

        Log.Assumed(aircraft.Callsign, summary);
        return new CommandResult(true, $"{aircraft.Callsign} assumed — {summary}");
    }

    private static string SeedWithRules(AircraftState aircraft, AircraftLiveTraffic lt, DispatchContext ctx, List<string> notes)
    {
        // An Unknown shadow in Class A is IFR, and becomes so before the seed so that it never takes the VFR branch; below
        // Class A it is seeded VFR after the seed, which reads its Unknown rules as VFR (IsVfr).
        bool unknownRules = aircraft.FlightPlan.IsUnknownRules;
        bool inClassA = unknownRules && (aircraft.Altitude >= ClassAFloorFt);
        if (inClassA)
        {
            SeedUnknownRulesAs(aircraft.FlightPlan, "IFR", UnknownRulesSeededIfrNote, notes);
        }

        string summary = SeedState(aircraft, lt, ctx, notes);
        if (unknownRules && !inClassA)
        {
            SeedUnknownRulesAs(aircraft.FlightPlan, "VFR", UnknownRulesSeededVfrNote, notes);
        }

        return summary;
    }

    /// <summary>
    /// Hands an assumed aircraft back to the feed in place: it is a shadow again, driven by the same satellite object,
    /// with the field it had, the seeded phases, targets, procedure, approach state, observations and queued pilot
    /// transmissions put back and the seed's warnings dropped. A shadow whose rules were Unknown gets them back, with its
    /// filed altitude, the altitude's fix-passage flags and its ERAM assigned altitude. The queue and the deferred
    /// dispatches are not restored because <see cref="Assume"/> cleared nothing — a shadow refuses every command, so both are empty when it is taken.
    /// <para>
    /// Only what <see cref="Assume"/> seeds is restored. A <c>;</c>-sequenced compound whose earlier block succeeded
    /// and committed something outside that set (<c>SQ 1234; TAXI A</c> leaves the new beacon code) leaves that
    /// mutation on the restored shadow — the same partial-commit property an ordinary aircraft already has for a chain
    /// that fails halfway. The pose is not restored either: a shadow's position, heading and speed are re-derived from
    /// its samples on every tick (<see cref="LiveTrafficKinematics.Advance"/>), so the next tick writes them anyway.
    /// </para>
    /// </summary>
    public static void Rollback(AircraftState aircraft, AssumeUndo undo)
    {
        aircraft.AssumedFromLiveTraffic = false;
        aircraft.LiveTraffic = undo.LiveTraffic;
        aircraft.Phases = undo.Phases;
        aircraft.TowerPlan = undo.TowerPlan;
        aircraft.LastRunwayUse = undo.LastRunwayUse;
        aircraft.AirportId = undo.AirportId;
        ControlTargets.RestoreFrom(undo.Targets, aircraft.Targets);
        aircraft.Procedure = AircraftProcedure.FromSnapshot(undo.Procedure);
        aircraft.Approach = AircraftApproachState.FromSnapshot(undo.Approach);
        TruncateTo(aircraft.PendingWarnings, undo.PendingWarningCount);
        TruncateTo(aircraft.PendingPilotTransmissions, undo.PendingPilotTransmissionCount);
        TruncateTo(aircraft.PendingPilotSpeech, undo.PendingPilotSpeechCount);
        aircraft.PendingObservations.Clear();
        aircraft.PendingObservations.AddRange(undo.PendingObservations);
        RestoreUnknownRules(aircraft.FlightPlan, undo);

        Log.AssumeRolledBackTheAircraftIs(aircraft.Callsign);
    }

    /// <summary>
    /// A shadow whose feed never said VFR or IFR is taken as VFR, or as IFR in Class A: its plan's rules become
    /// <paramref name="rules"/>, a plain single filed altitude takes their kind
    /// (<see cref="AircraftFlightPlan.ApplyFlightRulesRekindingAltitude"/>, the rule the live apply path uses) and the
    /// controller is told why. Every other altitude form, the ERAM assigned altitude and the rest of the plan stay.
    /// </summary>
    private static void SeedUnknownRulesAs(AircraftFlightPlan plan, string rules, string note, List<string> notes)
    {
        plan.ApplyFlightRulesRekindingAltitude(rules);
        notes.Add(note);
    }

    /// <summary>Undoes <see cref="SeedUnknownRulesAs"/>; a no-op when the shadow was VFR or IFR at the assume.</summary>
    private static void RestoreUnknownRules(AircraftFlightPlan plan, AssumeUndo undo)
    {
        if (!undo.FlightRules.Equals(AircraftFlightPlan.UnknownRules, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        plan.FlightRules = undo.FlightRules;
        // The setter clears the ERAM assigned altitude and the fix-passage flags, so they go back after it.
        plan.Altitude = undo.FiledAltitude;
        plan.AltitudeFixApproached = undo.AltitudeFixApproached;
        plan.AltitudeFixPassed = undo.AltitudeFixPassed;
        if (undo.EramAssignedAltitudeFeet is int eram)
        {
            plan.AssignEramAltitude(eram);
        }
    }

    /// <summary>Drops everything appended past <paramref name="count"/>; a no-op when nothing was.</summary>
    private static void TruncateTo<T>(List<T> list, int count)
    {
        if (list.Count > count)
        {
            list.RemoveRange(count, list.Count - count);
        }
    }

    private static string SeedState(AircraftState ac, AircraftLiveTraffic lt, DispatchContext ctx, List<string> notes)
    {
        (RunwayInfo? runway, RunwayUseKind? kind) = ClassifyRunwayUse(ac, ctx);
        if (ac.IsOnGround)
        {
            return SeedSurface(ac, ctx, runway, kind);
        }

        if (kind == RunwayUseKind.Landing && runway is not null)
        {
            SeedSpeed(ac, lt);
            ac.Phases = new PhaseList { AssignedRunway = runway, LandingClearance = ClearanceType.ClearedToLand };
            // A rotorcraft settles onto the spot (§3-11-6); the fixed-wing flare/rollout/exit chain would snap it to the centreline.
            ac.Phases.Add(RunwayOccupancy.IsRotorcraft(ac) ? new HelicopterLandingPhase() : new LandingPhase());
            // The plan the landing clearance it holds states (7110.65 3-8-2).
            TowerPlanWriter.Apply(ac, new ClearedToLandCommand());
            return $"landing runway {RunwayIdentifier.ToDisplayDesignator(runway.Designator)}";
        }

        if (IsVfr(ac))
        {
            SeedSpeed(ac, lt);
            ac.Targets.TargetTrueHeading = ClearedOrCurrentHeading(ac, lt);
            return $"VFR, maintain VFR, {SeedVfrVertical(ac, lt)}";
        }

        if (DetectHold(ac, lt))
        {
            SeedSpeed(ac, lt);
            ac.Targets.TargetTrueHeading = ac.TrueHeading;
            ac.Targets.TargetAltitude = RoundTo100(ac.Altitude);
            ac.Targets.AssignedAltitude = ac.Targets.TargetAltitude;
            notes.Add(
                lt.HoldFix is { } fix
                    ? $"in a hold at {fix} per the feed — reissue holding or a rejoin (§4-6-1)"
                    : "in a hold — reissue holding or a rejoin (§4-6-1)"
            );
            return "holding, heading and altitude held";
        }

        // Lateral first: a STAR profile installed by the rejoin writes a speed restriction into the targets,
        // and the feed's cleared speed / the observed speed must win over it (seeded afterwards).
        string lateral = SeedLateral(ac, lt, ctx, notes);
        SeedSpeed(ac, lt);
        if (ac.Phases?.ActiveApproach is not null)
        {
            return lateral;
        }

        string vertical = SeedVertical(ac, lt, notes);
        return $"{lateral}, {vertical}";
    }

    // --- runway / surface ---

    private static (RunwayInfo? Runway, RunwayUseKind? Kind) ClassifyRunwayUse(AircraftState ac, DispatchContext ctx)
    {
        RunwayInfo? best = null;
        RunwayUseKind? bestKind = null;
        foreach (RunwayInfo runway in CandidateRunways(ac, ctx))
        {
            RunwayUseKind? kind = RunwayOccupancy.ClassifyByGeometry(ac, runway, ctx.GroundLayout);
            if (kind is null || (bestKind is not null && kind.Value >= bestKind.Value))
            {
                continue;
            }

            best = runway;
            bestKind = kind;
        }

        return (best, bestKind);
    }

    private static IReadOnlyList<RunwayInfo> RunwaysFor(string airport) => RunwayOccupancy.AirportRunways(airport);

    private static IEnumerable<RunwayInfo> CandidateRunways(AircraftState ac, DispatchContext ctx)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? airport in new[] { ctx.GroundLayout?.AirportId, ac.FlightPlan.Destination, ac.FlightPlan.Departure })
        {
            if (string.IsNullOrWhiteSpace(airport) || !seen.Add(airport))
            {
                continue;
            }

            // The nav DB lists pavements; orient each to the end the aircraft is tracking toward.
            foreach (RunwayInfo runway in RunwaysFor(airport))
            {
                yield return RunwayOccupancy.AlignedEnd(ac.TrueTrack.Degrees, runway);
            }
        }
    }

    private static string SeedSurface(AircraftState ac, DispatchContext ctx, RunwayInfo? runway, RunwayUseKind? kind)
    {
        ac.Targets.TargetSpeed = ac.IndicatedAirspeed;
        ac.Targets.TargetTrueHeading = ac.TrueHeading;
        if (ctx.GroundLayout is { } layout)
        {
            ac.Ground.Layout = layout;
            ac.Ground.LayoutAirportId = layout.AirportId;
            // On the surface the wheels' airport is the field; without it FieldAirport falls back to the filed pick.
            ac.AirportId = layout.AirportId;
        }

        if (runway is not null && kind == RunwayUseKind.Departing)
        {
            ac.Phases = new PhaseList { AssignedRunway = runway, DepartureRunway = runway };
            ac.Phases.Add(new TakeoffPhase());
            KeepOrStartRoll(ac, runway, ctx.ScenarioElapsedSeconds);
            ac.Procedure.DepartureRunway = runway.Designator;
            // The plan the takeoff clearance it rolls on states, as a CTO with the default departure (7110.65 3-9-3.b.1).
            TowerPlanWriter.Apply(ac, new ClearedForTakeoffCommand(new DefaultDeparture()));
            return $"rolling on runway {RunwayIdentifier.ToDisplayDesignator(runway.Designator)}";
        }

        if (runway is not null && kind == RunwayUseKind.OnSurface && ac.IndicatedAirspeed > RolloutExitMinSpeedKts)
        {
            ac.Phases = new PhaseList { AssignedRunway = runway };
            ac.Phases.Add(new RunwayExitPhase());
            return $"rolling out on runway {RunwayIdentifier.ToDisplayDesignator(runway.Designator)}";
        }

        if (kind is null or RunwayUseKind.Crossing && ctx.GroundLayout is { } snapLayout)
        {
            GroundSpawnSnap.Apply(ac, snapLayout);
        }

        return kind is null ? "on the surface" : $"on runway {RunwayIdentifier.ToDisplayDesignator(runway!.Designator)}";
    }

    /// <summary>
    /// Assumed already rolling: the roll the runway-use observer saw begin on this runway stands; else it starts now, its place
    /// on the runway unseen.
    /// </summary>
    private static void KeepOrStartRoll(AircraftState ac, RunwayInfo runway, double nowSeconds)
    {
        if (!TakeoffPhase.IsOpenRollOn(ac, runway))
        {
            GroundFrame.RecordRunwayUse(ac, runway, nowSeconds, null, null);
        }
    }

    // --- speed ---

    private static void SeedSpeed(AircraftState ac, AircraftLiveTraffic lt)
    {
        AircraftCategory cat = AircraftCategorization.Categorize(ac.AircraftType);
        double def = AircraftPerformance.DefaultSpeed(ac.AircraftType, cat, ac.Altitude, null);
        double ias;
        if (ac.Altitude < 10_000)
        {
            // Terminal: an arrival slowed for the approach must not be sped back up (§5-7-1.b.4), so the
            // floor is the type's approach speed and the cap is the §91.117 limit.
            double floor = AircraftPerformance.ApproachSpeed(ac.AircraftType, cat);
            ias = Math.Clamp(ac.IndicatedAirspeed, floor, Math.Max(floor, SpeedLimitBelow10kKts));
        }
        else
        {
            ias = Math.Clamp(ac.IndicatedAirspeed, def * SpeedClampLowRatio, def * SpeedClampHighRatio);
        }

        ac.Targets.TargetSpeed = lt.ClearedSpeedKts ?? ias;
        if (ac.Altitude >= MachSeedFloorFt)
        {
            ac.Targets.TargetMach = WindInterpolator.IasToMach(ac.IndicatedAirspeed, ac.Altitude);
        }
    }

    // --- vertical ---

    private static string SeedVertical(AircraftState ac, AircraftLiveTraffic lt, List<string> notes)
    {
        double vs = ac.VerticalSpeed;
        if (FlightPhysics.ClimbViaAltitude(ac) is { } viaTarget)
        {
            // The lateral seed put the filed SID's climb via in force: it drives the climb and, as after a CVIA, the
            // aircraft carries no assigned altitude. This is the one place the assumer clears it.
            ac.Targets.TargetAltitude = viaTarget;
            ac.Targets.AssignedAltitude = null;
            ac.Targets.DesiredVerticalRate = (vs > 0) ? Math.Abs(vs) : null;
            return $"climbing via the SID to {viaTarget:F0}";
        }

        // A controller altitude in the feed is the assigned altitude: neither the observed level nor present altitude
        // replaces it.
        double? cleared = FeedControllerAltitude(ac, lt, sidDeparture: ac.Procedure.ActiveSidId is not null)?.AltitudeFt;
        if (IsLevel(ac, lt))
        {
            ac.Targets.TargetAltitude = cleared ?? RoundTo100(ac.Altitude);
            ac.Targets.AssignedAltitude = ac.Targets.TargetAltitude;
            return $"level {ac.Targets.TargetAltitude:F0}";
        }

        ac.Targets.DesiredVerticalRate = Math.Abs(vs);
        if (vs > 0)
        {
            double target = cleared ?? Math.Max(ac.FiledCruiseAltitudeFt ?? RoundUpTo1000(ac.Altitude + 1), RoundTo100(ac.Altitude));
            ac.Targets.TargetAltitude = target;
            ac.Targets.AssignedAltitude = target;
            return $"climbing to {target:F0}";
        }

        double? floor = cleared ?? NextRestrictionBelow(ac) ?? DescentFloor(ac);
        if (floor is null)
        {
            // No clearance, no procedure, no MVA coverage, no destination: an unbounded descent is never
            // seeded (§5-6-1.a.3) — level off and let the controller assign an altitude.
            ac.Targets.DesiredVerticalRate = null;
            ac.Targets.TargetAltitude = RoundDownTo100(ac.Altitude);
            ac.Targets.AssignedAltitude = ac.Targets.TargetAltitude;
            notes.Add("descending with no altitude to descend to — levelled off; assign an altitude");
            return $"level {ac.Targets.TargetAltitude:F0}";
        }

        double descentTarget = Math.Min(floor.Value, RoundDownTo100(ac.Altitude));
        ac.Targets.TargetAltitude = descentTarget;
        ac.Targets.AssignedAltitude = descentTarget;
        return $"descending to {descentTarget:F0}";
    }

    /// <summary>The first published at/at-or-below crossing altitude on the installed route that lies below the aircraft.</summary>
    private static double? NextRestrictionBelow(AircraftState ac)
    {
        foreach (NavigationTarget target in ac.Targets.NavigationRoute)
        {
            if (target.AltitudeRestriction is { } r && r.Type != CifpAltitudeRestrictionType.AtOrAbove && r.Altitude1Ft < ac.Altitude)
            {
                return r.Altitude1Ft;
            }
        }

        return null;
    }

    private static string SeedVfrVertical(AircraftState ac, AircraftLiveTraffic lt)
    {
        double vs = ac.VerticalSpeed;
        if (IsLevel(ac, lt))
        {
            ac.Targets.TargetAltitude = RoundTo100(ac.Altitude);
            return $"level {ac.Targets.TargetAltitude:F0}";
        }

        ac.Targets.DesiredVerticalRate = Math.Abs(vs);
        double course = ac.MagneticTrack.Degrees;
        if (vs > 0)
        {
            ac.Targets.TargetAltitude = NextVfrCruisingAltitude(ac.Altitude, course, up: true);
            return $"climbing to {ac.Targets.TargetAltitude:F0}";
        }

        double below = NextVfrCruisingAltitude(ac.Altitude, course, up: false);
        if (below < VfrCruisingAltitudeFloorFt)
        {
            ac.Targets.DesiredVerticalRate = null;
            ac.Targets.TargetAltitude = RoundDownTo100(ac.Altitude);
            return $"level {ac.Targets.TargetAltitude:F0}";
        }

        ac.Targets.TargetAltitude = below;
        return $"descending to {below:F0}";
    }

    /// <summary>§91.159: magnetic course 0–179° → odd thousands + 500; 180–359° → even thousands + 500.</summary>
    public static double NextVfrCruisingAltitude(double altitudeFt, double magneticCourseDeg, bool up)
    {
        bool odd = magneticCourseDeg < 180;
        double thousands = Math.Floor(altitudeFt / 1000.0);
        for (int i = 0; i < 60; i++)
        {
            double k = up ? thousands + i : thousands - i;
            double candidate = (k * 1000) + 500;
            bool parityOk = (((int)k) % 2 == 1) == odd;
            if (parityOk && ((up && candidate > altitudeFt + 1) || (!up && candidate < altitudeFt - 1)))
            {
                return candidate;
            }
        }

        return RoundTo100(altitudeFt);
    }

    private static bool IsLevel(AircraftState ac, AircraftLiveTraffic lt)
    {
        if (lt.IsCoasting)
        {
            return true;
        }

        var recent = lt.History.Skip(Math.Max(0, lt.History.Count - LevelSampleCount)).ToList();
        double span = recent.Count == 0 ? 0 : recent.Max(h => h.AltitudeFt) - recent.Min(h => h.AltitudeFt);
        return span <= LevelAltitudeSpanFt && Math.Abs(ac.VerticalSpeed) <= LevelMaxVerticalSpeedFpm;
    }

    private static double? DescentFloor(AircraftState ac)
    {
        double? mva = MvaDatabase.Default.GetFloorFtMsl(ac.Position, preferredFacility: null);
        double? fieldFloor = null;
        if (!string.IsNullOrWhiteSpace(ac.FlightPlan.Destination) && RunwaysFor(ac.FlightPlan.Destination) is { Count: > 0 } runways)
        {
            fieldFloor = RoundUpTo1000(runways[0].AirportElevationFt + DescentFloorAboveFieldFt);
        }

        if (mva is null && fieldFloor is null)
        {
            return null;
        }

        return Math.Max(mva ?? 0, fieldFloor ?? 0);
    }

    // --- lateral ---

    private static string SeedLateral(AircraftState ac, AircraftLiveTraffic lt, DispatchContext ctx, List<string> notes)
    {
        if (TrySeedFinal(ac, ctx, notes) is { } finalSummary)
        {
            return finalSummary;
        }

        if (TrySeedInitialClimb(ac, lt) is { } climbSummary)
        {
            return climbSummary;
        }

        (string? rejoinSummary, bool rejoined) = TrySeedRouteRejoin(ac, lt, notes);
        if (rejoined)
        {
            return rejoinSummary!;
        }

        ac.Targets.TargetTrueHeading = ClearedOrCurrentHeading(ac, lt);
        notes.Add(rejoinSummary ?? "assumed on vectors — no route rejoin");
        return $"heading {ac.MagneticHeading.Degrees:000}";
    }

    private static TrueHeading ClearedOrCurrentHeading(AircraftState ac, AircraftLiveTraffic lt) =>
        lt.ClearedHeadingDeg is { } cleared ? new MagneticHeading(cleared).ToTrue(ac.Declination) : ac.TrueHeading;

    private static string? TrySeedFinal(AircraftState ac, DispatchContext ctx, List<string> notes)
    {
        if (ac.VerticalSpeed > ClimbingMinFpm)
        {
            return null;
        }

        foreach (RunwayInfo runway in CandidateRunways(ac, ctx))
        {
            double distNm = RunwayOccupancy.DistanceToLandingThresholdNm(ac, runway, ctx.GroundLayout);
            LatLon threshold = LandingThreshold.Resolve(runway, ctx.GroundLayout);
            double displacementNm = GeoMath.DistanceNm(new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), threshold);
            double gateNm =
                ApproachGateDatabase.GetMinInterceptDistanceNm(runway.AirportId, runway.Designator, displacementNm)
                - ApproachGateDatabase.InterceptPaddingNm;
            double offDeg = Math.Abs(AngleDiff(ac.TrueTrack.Degrees, runway.TrueHeading.Degrees));
            double xtkNm = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(ac.Position, threshold, runway.TrueHeading));
            bool approachSide = GeoMath.AlongTrackDistanceNm(ac.Position, threshold, runway.TrueHeading) < 0;
            if (!approachSide || distNm > Math.Max(gateNm, VisualMaxDistanceNm) || offDeg > VisualHeadingDeg || xtkNm > VisualCrossTrackNm)
            {
                continue;
            }

            string display = RunwayIdentifier.ToDisplayDesignator(runway.Designator);
            if (distNm <= gateNm && offDeg <= EstablishedHeadingDeg && xtkNm <= EstablishedCrossTrackNm)
            {
                ac.Procedure.SetDestinationRunway(runway.Designator, fromStar: false);
                CommandResult result = ApproachCommandHandler.TryClearedApproach(
                    new ClearedApproachCommand(null, runway.AirportId, true, null, null, null, null, null, null, null, null),
                    ac,
                    0
                );
                if (result.Success)
                {
                    notes.Add($"on the approach to runway {display} — no landing clearance is implied");
                    return $"established on final runway {display}";
                }

                Log.NoCodedApproachForRunway(ac.Callsign, display, result.Message);
            }

            if (distNm <= gateNm && IsFieldVmc(ctx, runway.AirportId))
            {
                ac.Approach.HasReportedFieldInSight = true;
                CommandResult visual = ApproachCommandHandler.TryClearedVisualApproach(
                    new ClearedVisualApproachCommand(runway.Designator, runway.AirportId, null, null, false, null),
                    ac,
                    ctx
                );
                if (visual.Success)
                {
                    notes.Add($"on a visual approach to runway {display} — no landing clearance is implied");
                    return $"visual approach runway {display}";
                }

                Log.VisualApproachToNotInstalled(ac.Callsign, display, visual.Message);
            }

            ac.Targets.TargetTrueHeading = ac.TrueHeading;
            notes.Add($"on vectors to the runway {display} final — issue the approach clearance");
            return $"heading {ac.MagneticHeading.Degrees:000} toward runway {display}";
        }

        return null;
    }

    private static bool IsFieldVmc(DispatchContext ctx, string airportId)
    {
        MetarParser.ParsedMetar? metar = ctx.Weather?.GetWeatherForAirport(airportId);
        if (metar is null)
        {
            return true;
        }

        bool ceilingOk = metar.CeilingFeetAgl is not { } ceiling || ceiling >= VmcCeilingFt;
        bool visOk = metar.VisibilityStatuteMiles is not { } vis || vis >= VmcVisibilitySm;
        return ceilingOk && visOk;
    }

    /// <summary>
    /// Just off the departure end and climbing: the aircraft is on its cleared heading, the runway heading,
    /// or its SID — never turned direct to an enroute fix (§5-6-3 NOTE), which is why this runs before the
    /// route rejoin. When the route names a SID, the aircraft is put under its climb via.
    /// </summary>
    private static string? TrySeedInitialClimb(AircraftState ac, AircraftLiveTraffic lt)
    {
        if (ac.VerticalSpeed < ClimbingMinFpm || string.IsNullOrWhiteSpace(ac.FlightPlan.Departure))
        {
            return null;
        }

        foreach (RunwayInfo pavement in RunwaysFor(ac.FlightPlan.Departure))
        {
            RunwayInfo runway = RunwayOccupancy.AlignedEnd(ac.TrueTrack.Degrees, pavement);
            var end = new LatLon(runway.EndLatitude, runway.EndLongitude);
            if (
                GeoMath.DistanceNm(ac.Position, end) > InitialClimbDistanceNm
                || Math.Abs(AngleDiff(ac.TrueTrack.Degrees, runway.TrueHeading.Degrees)) > InitialClimbHeadingDeg
            )
            {
                continue;
            }

            ac.Procedure.DepartureRunway = runway.Designator;
            bool climbVia = TryPutFiledSidClimbViaInForce(ac, lt);
            TrueHeading held = lt.ClearedHeadingDeg is { } cleared ? new MagneticHeading(cleared).ToTrue(ac.Declination) : runway.TrueHeading;
            ac.Targets.TargetTrueHeading = held;
            return InitialClimbSummary(ac, lt, runway, held, climbVia);
        }

        return null;
    }

    /// <summary>
    /// The initial-climb summary: the runway and the heading <paramref name="held"/>, then the SID's state — its restrictions
    /// active under a climb via (naming the "except maintain" altitude when there is one), else the SID active, naming the
    /// feed's controller altitude when there is one.
    /// </summary>
    private static string InitialClimbSummary(AircraftState ac, AircraftLiveTraffic lt, RunwayInfo runway, TrueHeading held, bool climbVia)
    {
        string display = RunwayIdentifier.ToDisplayDesignator(runway.Designator);
        string heading = $"{held.ToMagnetic(ac.Declination).Degrees:000}";
        string summary = $"initial climb runway {display} heading {heading}";
        if (ac.Procedure.ActiveSidId is not { } activeSid)
        {
            return summary;
        }

        if (climbVia)
        {
            return (ac.Procedure.SidViaCeiling is { } exceptMaintain)
                ? $"{summary}, {activeSid} restrictions active, maintain {exceptMaintain}"
                : $"{summary}, {activeSid} restrictions active";
        }

        return (FeedControllerAltitude(ac, lt, sidDeparture: true) is { } maintain)
            ? $"{summary}, {activeSid} active, maintain {maintain.AltitudeFt:F0}"
            : $"{summary}, {activeSid} active";
    }

    /// <summary>
    /// Installs the filed route from the next fix ahead. Returns the summary and whether a route was
    /// installed; when not, the summary carries the reason for the terminal note.
    /// </summary>
    private static (string? Summary, bool Rejoined) TrySeedRouteRejoin(AircraftState ac, AircraftLiveTraffic lt, List<string> notes)
    {
        if (string.IsNullOrWhiteSpace(ac.FlightPlan.Route))
        {
            return (null, false);
        }

        (List<ResolvedFix> resolved, int candidate) = FindRouteRejoin(ac);
        if (resolved.Count == 0)
        {
            return ("filed route has no resolvable fixes", false);
        }

        if (candidate < 0)
        {
            return ("assumed on vectors — no route fix ahead within the rejoin cone", false);
        }

        // The assume takes over a track the sim never flew: no fix is behind the aircraft yet. OC's rejoin, which installs
        // the route the same way, keeps the list.
        ac.Targets.ClearSequencedFixes();
        InstallRouteFrom(ac, resolved, candidate);

        var warnings = new List<string>();
        if (IsWithinOfAirport(ac, ac.FlightPlan.Destination, ArrivalProfileDistanceNm))
        {
            ArrivalRouteResolver.ApplyAltitudeProfile(ac, ac.FlightPlan.Route, warnings);
        }
        else if (IsWithinOfAirport(ac, ac.FlightPlan.Departure, ArrivalProfileDistanceNm))
        {
            TryPutFiledSidClimbViaInForce(ac, lt);
        }

        notes.AddRange(warnings);
        return ($"direct {resolved[candidate].Name} then the filed route", true);
    }

    /// <summary>
    /// Activates the filed SID on an assumed departure (<see cref="NavigationCommandHandler.TryActivateFiledSid"/>) and
    /// decides from the feed sample <paramref name="lt"/> whether its climb via goes in force, by the path a TDLS-put climb
    /// via takes (<see cref="NavigationCommandHandler.TryPutTdlsClimbViaInForce"/>). Only a SID with published crossing
    /// restrictions that is not a radar-vectors SID
    /// (<see cref="NavigationCommandHandler.ActiveSidPublishesClimbViaAltitudes"/>) is a climb-via clearance (7110.65
    /// 4-3-2.e.5; AIM 5-2-9.h.5); on any other the SID is only activated. On one:
    /// <list type="bullet">
    /// <item>a feed interim altitude is "climb via SID except maintain" it: the published windows keep capping and the
    /// aircraft climbs to the interim;</item>
    /// <item>a feed assigned altitude other than the filed cruise (<see cref="FeedControllerAltitude"/>) is a plain
    /// maintain, the published altitudes out of force;</item>
    /// <item>with no feed altitude, a climbing departure gets the climb via (top:
    /// <see cref="NavigationCommandHandler.PublishedClimbViaTopFt"/>, the SID's highest published ceiling, else FL190,
    /// never below present altitude); one observed level gets none and keeps the level altitude.</item>
    /// </list>
    /// Under the climb via, <see cref="SeedVertical"/> clears the assigned altitude, as after a CVIA. True only when the
    /// climb via went in force.
    /// </summary>
    private static bool TryPutFiledSidClimbViaInForce(AircraftState ac, AircraftLiveTraffic lt)
    {
        if ((ac.Procedure.ActiveSidId is null) && !NavigationCommandHandler.TryActivateFiledSid(ac, transmissionId: 0))
        {
            return false;
        }

        if (!NavigationCommandHandler.ActiveSidPublishesClimbViaAltitudes(ac))
        {
            return false;
        }

        if (FeedControllerAltitude(ac, lt, sidDeparture: true) is { } feed)
        {
            return feed.IsInterim
                && NavigationCommandHandler.TryPutTdlsClimbViaInForce(ac, transmissionId: 0, exceptMaintainFt: (int)Math.Round(feed.AltitudeFt));
        }

        // Only a climbing departure, by the initial climb's own threshold, gets the climb via.
        if ((ac.VerticalSpeed < ClimbingMinFpm) || IsLevel(ac, lt))
        {
            return false;
        }

        return NavigationCommandHandler.TryPutTdlsClimbViaInForce(ac, transmissionId: 0, exceptMaintainFt: null);
    }

    /// <summary>
    /// The altitude a real controller cleared the aircraft to, per the feed, and whether it is the interim altitude: its
    /// interim altitude, else its assigned altitude; null when the feed carries neither. For a SID departure
    /// (<paramref name="sidDeparture"/>) an assigned altitude equal to the filed cruise is no amendment, so it is none.
    /// </summary>
    private static (double AltitudeFt, bool IsInterim)? FeedControllerAltitude(AircraftState ac, AircraftLiveTraffic lt, bool sidDeparture)
    {
        if (lt.InterimAltitudeFt is { } interim)
        {
            return (interim, true);
        }

        if (lt.AssignedAltitudeFt is not { } assigned)
        {
            return null;
        }

        return (sidDeparture && (assigned == ac.FiledCruiseAltitudeFt)) ? null : (assigned, false);
    }

    /// <summary>
    /// The filed route expanded (SIDs, STARs and airways) and resolved fix by fix, unresolvable names dropped, with the
    /// index of the fix to rejoin it at (<see cref="NextFixAhead"/>); -1 when the route resolves no fix or none is ahead.
    /// Shared by an assume's route rejoin and a proceed on course (<c>OC</c>).
    /// </summary>
    internal static (List<ResolvedFix> Resolved, int Candidate) FindRouteRejoin(AircraftState ac)
    {
        var resolved = new List<ResolvedFix>();
        if (string.IsNullOrWhiteSpace(ac.FlightPlan.Route))
        {
            return (resolved, -1);
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        foreach (string name in RouteExpander.Expand(ac.FlightPlan.Route, navDb, includeAllTransitionsOnMismatch: false))
        {
            if (navDb.ResolveFixOrFrd(name) is { } pos)
            {
                resolved.Add(new ResolvedFix(name, pos.Lat, pos.Lon));
            }
        }

        return (resolved, (resolved.Count == 0) ? -1 : NextFixAhead(ac, resolved));
    }

    /// <summary>
    /// Index of the fix a proceed on course (<c>OC</c>) rejoins the route at, whatever the track: the end fix of the closest
    /// route leg, skipping each fix the aircraft is already past along its leg or within the rejoin distance of. -1 only when
    /// that runs past the last fix. Unlike <see cref="NextFixAhead"/> there is no cone: a vector off the route still rejoins it.
    /// </summary>
    internal static int NextFixAlongRoute(AircraftState ac, IReadOnlyList<ResolvedFix> route) =>
        NextFixAlongRoute(ac.Position, ac.GroundSpeed, route);

    /// <summary>
    /// <see cref="NextFixAlongRoute(AircraftState, IReadOnlyList{ResolvedFix})"/> from a position and a ground speed in knots,
    /// for a reader with no aircraft state (the client's list of the fixes ahead).
    /// </summary>
    public static int NextFixAlongRoute(LatLon position, double groundSpeedKts, IReadOnlyList<ResolvedFix> route)
    {
        if (route.Count == 0)
        {
            return -1;
        }

        int candidate = (route.Count == 1) ? 0 : ClosestLeg(position, route) + 1;
        double minNm = Math.Max(RejoinMinDistanceNm, groundSpeedKts * RejoinMinSeconds / 3600.0);
        while ((candidate < route.Count) && IsPassedOrTooClose(position, route, candidate, minNm))
        {
            candidate++;
        }

        return (candidate < route.Count) ? candidate : -1;
    }

    /// <summary>Whether the aircraft is within <paramref name="minNm"/> of fix <paramref name="index"/> or past it along the leg into it.</summary>
    private static bool IsPassedOrTooClose(LatLon position, IReadOnlyList<ResolvedFix> route, int index, double minNm)
    {
        LatLon fix = Point(route[index]);
        if (GeoMath.DistanceNm(position, fix) < minNm)
        {
            return true;
        }

        if (index == 0)
        {
            return false;
        }

        var legCourse = new TrueHeading(GeoMath.BearingTo(Point(route[index - 1]), fix));
        return GeoMath.AlongTrackDistanceNm(position, fix, legCourse) >= 0;
    }

    /// <summary>Index of the route leg (from fix i to fix i + 1) closest to the aircraft; the route has at least two fixes.</summary>
    private static int ClosestLeg(LatLon position, IReadOnlyList<ResolvedFix> route)
    {
        int closestLeg = 0;
        double closestFt = double.MaxValue;
        for (int i = 0; i < route.Count - 1; i++)
        {
            double d = GeoMath.DistanceToSegmentFt(position, Point(route[i]), Point(route[i + 1]));
            if (d < closestFt)
            {
                closestFt = d;
                closestLeg = i;
            }
        }

        return closestLeg;
    }

    /// <summary>Replaces the route with <paramref name="resolved"/> from <paramref name="candidate"/> on.</summary>
    internal static void InstallRouteFrom(AircraftState ac, IReadOnlyList<ResolvedFix> resolved, int candidate)
    {
        ac.Targets.NavigationRoute.Clear();
        foreach (ResolvedFix fix in resolved.Skip(candidate))
        {
            ac.Targets.NavigationRoute.Add(new NavigationTarget { Name = fix.Name, Position = new LatLon(fix.Lat, fix.Lon) });
        }
    }

    /// <summary>
    /// Index of the fix to rejoin at: the fix after the closest route leg, skipping at most one fix
    /// the aircraft is already past or abeam (bearing outside ±90° of track). Requires the candidate
    /// within <see cref="RejoinConeDeg"/> of the track and at least the rejoin distance ahead. -1 when none.
    /// </summary>
    public static int NextFixAhead(AircraftState ac, IReadOnlyList<ResolvedFix> route)
    {
        int candidate;
        if (route.Count == 1)
        {
            candidate = 0;
        }
        else
        {
            candidate = ClosestLeg(ac.Position, route) + 1;
        }

        if (IsBehind(ac, route[candidate]))
        {
            candidate++;
            if (candidate >= route.Count)
            {
                return -1;
            }
        }

        LatLon fix = Point(route[candidate]);
        double bearingOff = Math.Abs(AngleDiff(GeoMath.BearingTo(ac.Position, fix), ac.TrueTrack.Degrees));
        double minNm = Math.Max(RejoinMinDistanceNm, ac.GroundSpeed * RejoinMinSeconds / 3600.0);
        return bearingOff <= RejoinConeDeg && GeoMath.DistanceNm(ac.Position, fix) >= minNm ? candidate : -1;
    }

    /// <summary>Abeam counts as behind: a fix at 90° off the track cannot be flown to without a turn back.</summary>
    private static bool IsBehind(AircraftState ac, ResolvedFix fix) =>
        Math.Abs(AngleDiff(GeoMath.BearingTo(ac.Position, Point(fix)), ac.TrueTrack.Degrees)) >= 90 - AbeamToleranceDeg;

    private const double AbeamToleranceDeg = 0.5;

    private static LatLon Point(ResolvedFix fix) => new(fix.Lat, fix.Lon);

    private static bool IsWithinOfAirport(AircraftState ac, string airport, double nm)
    {
        if (string.IsNullOrWhiteSpace(airport))
        {
            return false;
        }

        IReadOnlyList<RunwayInfo> runways = RunwaysFor(airport);
        return runways.Count > 0 && GeoMath.DistanceNm(ac.Position, new LatLon(runways[0].Lat1, runways[0].Lon1)) <= nm;
    }

    // --- hold / VFR / squawk ---

    /// <summary>
    /// The feed's own hold flag (ERAM <c>airborneHold</c>) is authoritative when set; otherwise a <c>HOLD</c> token in the
    /// clearance or route, or a racetrack signature in the history, stands in for it.
    /// </summary>
    private static bool DetectHold(AircraftState ac, AircraftLiveTraffic lt)
    {
        if ((lt.AirborneHold == true) || MentionsHold(lt.ClearanceText) || MentionsHold(ac.FlightPlan.Route))
        {
            return true;
        }

        List<LiveTrafficHistoryPoint> h = lt.History;
        if (h.Count < 3)
        {
            return false;
        }

        double turnSum = 0;
        for (int i = h.Count - 1; i > 0; i--)
        {
            if (h[^1].ObservedAtSimSeconds - h[i - 1].ObservedAtSimSeconds > HoldWindowSeconds)
            {
                break;
            }

            turnSum += Math.Abs(AngleDiff(h[i].TrueTrackDeg, h[i - 1].TrueTrackDeg));
            if (turnSum >= HoldTurnSumDeg)
            {
                var first = new LatLon(h[i - 1].Lat, h[i - 1].Lon);
                return GeoMath.DistanceNm(first, ac.Position) < HoldMaxDisplacementNm;
            }
        }

        return false;
    }

    private static bool MentionsHold(string? text) =>
        !string.IsNullOrWhiteSpace(text)
        && text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(t => t.Equals("HOLD", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// VFR for the seed: the plan says VFR, the rules are Unknown (the owner's ruling: an Unknown shadow is assumed VFR,
    /// which also covers a plan-less shadow on a discrete code), or there is no plan and the code is 1200.
    /// </summary>
    private static bool IsVfr(AircraftState ac) =>
        (ac.FlightPlan.IsVfr) || (ac.FlightPlan.IsUnknownRules) || (!ac.FlightPlan.HasFlightPlan && (ac.Transponder.Code == 1200));

    private static void NoteEmergencySquawk(AircraftState ac, List<string> notes)
    {
        switch (ac.Transponder.Code)
        {
            case 7700:
                notes.Add("squawking 7700 — treat as an emergency (§10-1-1)");
                break;
            case 7600:
                notes.Add("squawking 7600 — lost comms, will not comply with vectors (§10-4-4)");
                break;
        }
    }

    // --- helpers ---

    private static double RoundTo100(double ft) => Math.Round(ft / 100.0) * 100.0;

    private static double RoundUpTo1000(double ft) => Math.Ceiling(ft / 1000.0) * 1000.0;

    private static double RoundDownTo100(double ft) => Math.Floor(ft / 100.0) * 100.0;

    /// <summary>Signed smallest difference a − b in degrees, in (−180, 180].</summary>
    private static double AngleDiff(double a, double b)
    {
        double d = (a - b) % 360.0;
        if (d > 180)
        {
            d -= 360;
        }
        else if (d <= -180)
        {
            d += 360;
        }

        return d;
    }
}

internal static partial class LiveTrafficAssumerLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "{Callsign} assumed: {Summary}")]
    internal static partial void Assumed(this ILogger logger, string callsign, string summary);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Callsign}: assume rolled back — the aircraft is live traffic again")]
    internal static partial void AssumeRolledBackTheAircraftIs(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: no coded approach for runway {Runway}: {Reason}")]
    internal static partial void NoCodedApproachForRunway(this ILogger logger, string callsign, string runway, string? reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: visual approach to {Runway} not installed: {Reason}")]
    internal static partial void VisualApproachToNotInstalled(this ILogger logger, string callsign, string runway, string? reason);
}
