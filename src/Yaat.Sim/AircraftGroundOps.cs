using System.Collections.Frozen;
using System.Text.Json.Serialization;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim;

/// <summary>
/// Ground-operations state: layout reference, taxi route, parking/taxiway position,
/// hold flags, conflict-detection overrides, pushback heading, and the spawn-readback
/// gate.
/// </summary>
public partial class AircraftGroundOps
{
    /// <summary>
    /// Cached ground layout for the airport this aircraft is currently at (or about to land at).
    /// Set at lifecycle events: spawn, CLAND, flight plan amend. Used by phases and commands.
    /// Excluded from JSON serialization — layouts are stored separately in recording archives.
    /// </summary>
    [JsonIgnore]
    public AirportGroundLayout? Layout { get; set; }

    /// <summary>
    /// Per-tick: a live-traffic shadow is on a runway by geometry (<see cref="Simulation.RunwayOccupancy"/>), giving it
    /// runway priority in <see cref="GroundConflictDetector"/>. Written by the detector each tick; never persisted.
    /// </summary>
    [JsonIgnore]
    public bool ExternalOnRunway { get; set; }

    /// <summary>
    /// Airport ID reference for the ground layout. When <see cref="Layout"/> is set,
    /// returns its AirportId. When deserialized from JSON (no layout attached), returns the
    /// stored reference so the layout can be reattached by the caller.
    /// </summary>
    public string? LayoutAirportId
    {
        get => Layout?.AirportId ?? _layoutAirportId;
        set => _layoutAirportId = value;
    }

    private string? _layoutAirportId;

    public TaxiRoute? AssignedTaxiRoute { get; set; }

    /// <summary>
    /// The shape of the turn about the assigned taxi route starts with on the taxiway the aircraft stood on, while the
    /// aircraft is still on segment 0 and has not reached the turn about's target on a route with no leg back to it
    /// (<see cref="TaxiRoute.PendingTurnAboutShape"/>); <see cref="TaxiTurnAboutShape.None"/> otherwise, including with no
    /// route.
    /// </summary>
    public TaxiTurnAboutShape TaxiTurnAboutShape => AssignedTaxiRoute?.PendingTurnAboutShape ?? TaxiTurnAboutShape.None;

    /// <summary>
    /// The node the pending turn about (<see cref="TaxiTurnAboutShape"/>) turns the aircraft toward
    /// (<see cref="TaxiRoute.TurnAboutTargetNodeId"/>); null when no turn about is pending.
    /// </summary>
    public int? TaxiTurnAboutTargetNodeId =>
        ((AssignedTaxiRoute is { } route) && (route.PendingTurnAboutShape != TaxiTurnAboutShape.None)) ? route.TurnAboutTargetNodeId : null;

    public string? ParkingSpot { get; set; }
    public string? CurrentTaxiway { get; set; }
    public NavTickDiag? LastNavDiag { get; set; }

    /// <summary>
    /// The straight taxi edges this aircraft has driven, oldest first, kept to about <see cref="Sim.TaxiEdgeTrail.CapFt"/>:
    /// written once per sim-second for a moving ground aircraft not rolling along a runway, kept through a new taxi
    /// clearance, and emptied by a warp and once it is airborne. Carried by <see cref="AircraftGroundOpsDto.TaxiEdgeTrail"/>, so it stays out of the
    /// aircraft's own JSON.
    /// </summary>
    [JsonIgnore]
    public TaxiEdgeTrail TaxiEdgeTrail { get; init; } = new();

    /// <summary>
    /// Active hold directive (HOLDPOSITION or GIVEWAY) or null when the aircraft is
    /// free to move under its phase's normal control. Set by ground command handlers
    /// (TryHoldPosition / TryGiveWay) and cleared by RES, TAXI, auto-resume geometry
    /// (FlightPhysics.UpdateGiveWayResume), and deferred-dispatch firing.
    /// Ground phases honour this via <see cref="IsImmobile"/>; each phase decides how
    /// to bring the aircraft to a stop (decel, snap-to-zero, etc).
    /// </summary>
    public HoldDirective? Hold { get; set; }

    /// <summary>
    /// True when the aircraft is under any active hold directive. All ground phases
    /// must short-circuit their motion logic on this predicate.
    /// <c>GroundPhaseConvention.EveryGroundMotionPhase_ReferencesIsImmobile</c> enforces that every
    /// ground motion phase references it.
    /// </summary>
    public bool IsImmobile => Hold is not null;

    public bool AutoDeleteExempt { get; set; }

    /// <summary>
    /// Per-aircraft auto-delete request raised by a queued <c>ONHS DEL</c> block
    /// (or any queued <see cref="Commands.DeleteCommand"/>) whose trigger has fired.
    /// <see cref="Simulation.SimulationEngine.TickAutoDelete"/> observes this flag and removes
    /// the aircraft; yaat-server's <c>TickProcessor.HandleAutoDeleted</c> (reached through
    /// <c>RoomHost.OnAutoDeleted</c>) then fires the teardown and delete broadcasts.
    /// Cleared by <see cref="Commands.CancelAutoDeleteCommand"/> (NODEL).
    /// </summary>
    public bool PendingAutoDelete { get; set; }

    /// <summary>
    /// Set by a controller's explicit <see cref="Commands.CancelAutoDeleteCommand"/> (NODEL). Unlike
    /// <see cref="AutoDeleteExempt"/>, which spawn also sets on every ground-started aircraft, this marks only the
    /// controller's own request, so the departure distance sweep in
    /// <see cref="Simulation.SimulationEngine.TickAutoDelete"/> can skip exactly the aircraft someone asked to keep.
    /// </summary>
    public bool NoDeleteRequested { get; set; }

    /// <summary>
    /// The tow under way is a forced one (<c>PUSHF</c> / <c>PUSHMF</c>): <see cref="GroundConflictDetector"/> does not
    /// brake it for parked or held aircraft, while moving traffic still stops it. Set when the forced tow is installed;
    /// cleared when its last move completes or a command clears the tow (<c>PushbackPhase.OnEnd</c>), and by any new
    /// tow that is not forced.
    /// </summary>
    public bool ForcedTowIgnoresParked { get; set; }

    /// <summary>
    /// Where the tow under way began and its first move's kind: the row anchor every move of the tow is judged against
    /// (<see cref="GroundOutlineSweep.FloorFt"/>). Set when a tow is installed, kept through its continuations and a
    /// mid-push re-plan, and cleared with <see cref="ForcedTowIgnoresParked"/> when the tow ends
    /// (<c>PushbackPhase.OnEnd</c>). Null when no tow is under way, which anchors the floor to each move's start alone.
    /// </summary>
    public TugRowAnchor? TowRowAnchor
    {
        get => _towRowAnchor;
        set
        {
            if (value != _towRowAnchor)
            {
                TowRowClearances.Clear();
            }

            _towRowAnchor = value;
        }
    }

    private TugRowAnchor? _towRowAnchor;

    /// <summary>
    /// The callsigns the tow under way may pass at the smaller margin (<see cref="TugPlan.TightPasses"/>), ignoring case:
    /// <see cref="GroundConflictDetector"/> holds it to that margin against each while it is still at its stand, and to the
    /// usual floor against everything else. Set when a tow is installed or re-planned mid-push, and cleared with
    /// <see cref="TowRowAnchor"/> when the tow ends. Out of the plain JSON form, which cannot read a set it may not change; a
    /// snapshot carries it (<see cref="AircraftGroundOpsDto.TowTightPasses"/>).
    /// </summary>
    [JsonIgnore]
    public IReadOnlySet<string> TowTightPasses { get; private set; } = FrozenSet<string>.Empty;

    /// <summary>Sets <see cref="TowTightPasses"/>, frozen once here.</summary>
    /// <param name="callsigns">The callsigns the tow may pass at the smaller margin; empty for none.</param>
    public void SetTowTightPasses(IEnumerable<string> callsigns) => TowTightPasses = callsigns.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The callsigns a push off a stand waits on the stand for, ignoring case: set from the plan's neighbours in the way
    /// (<see cref="TugPassesNeighbourWarning"/>) when a tow is installed or re-planned mid-push, kept by
    /// <see cref="GroundConflictDetector"/> each pass while the push has not moved (an aircraft off its stand that comes into the
    /// way is added; one that has left it, by its pose and its remaining taxi route, is dropped), and cleared with
    /// <see cref="TowTightPasses"/> when the tow ends. Out of the plain JSON form; a snapshot carries it
    /// (<see cref="AircraftGroundOpsDto.TowWaitsFor"/>).
    /// </summary>
    [JsonIgnore]
    public IReadOnlySet<string> TowWaitsFor { get; private set; } = FrozenSet<string>.Empty;

    /// <summary>Sets <see cref="TowWaitsFor"/>, frozen once here.</summary>
    /// <param name="callsigns">The callsigns the push waits for; empty for none.</param>
    public void SetTowWaitsFor(IEnumerable<string> callsigns) => TowWaitsFor = callsigns.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every aircraft parked or held that the planner judged the tow under way against (<see cref="TugPlan.JudgedNeighbours"/>), by
    /// callsign ignoring case, each to the stand it stood on then or null: an aircraft at its stand that is not among them under
    /// its callsign with that stand parked there after the tow was accepted. Null for a tow the planner did not build, never
    /// empty for want of a plan. Set when a tow is installed or re-planned mid-push, and cleared with
    /// <see cref="TowTightPasses"/> when the tow ends. Out of the plain JSON form; a snapshot carries it
    /// (<see cref="AircraftGroundOpsDto.TowJudgedNeighbours"/>).
    /// </summary>
    [JsonIgnore]
    public FrozenDictionary<string, string?>? TowJudgedNeighbours { get; private set; }

    /// <summary>Sets <see cref="TowJudgedNeighbours"/>, frozen once here; a callsign listed twice keeps its first stand.</summary>
    /// <param name="judged">The aircraft the plan was judged against, with their stands; null for a tow the planner did not build.</param>
    public void SetTowJudgedNeighbours(IEnumerable<TugJudgedNeighbour>? judged) =>
        TowJudgedNeighbours = judged
            ?.DistinctBy(n => n.Callsign, StringComparer.OrdinalIgnoreCase)
            .ToFrozenDictionary(n => n.Callsign, n => n.StandName, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The callsigns of the aircraft on their stands the tow has warned the RPO it is held for, ignoring case, so each warning is
    /// given once per tow (<see cref="GroundConflictDetector"/>): a tow under way held at a stop for a push waiting on its stand,
    /// and a push waiting on its own stand for an aircraft that parked in its path after the push was accepted. Cleared with
    /// <see cref="TowWaitsFor"/> when the tow ends. Out of the plain JSON form; a snapshot carries it
    /// (<see cref="AircraftGroundOpsDto.TowHeldWarnings"/>).
    /// </summary>
    [JsonIgnore]
    public IReadOnlySet<string> TowHeldWarnings { get; private set; } = FrozenSet<string>.Empty;

    /// <summary>Sets <see cref="TowHeldWarnings"/>, frozen once here.</summary>
    /// <param name="callsigns">The callsigns already warned of; empty for none.</param>
    public void SetTowHeldWarnings(IEnumerable<string> callsigns) => TowHeldWarnings = callsigns.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The callsigns of the tug-moved aircraft this taxier held for in the last <see cref="GroundConflictDetector"/> pass, ignoring
    /// case: a taxier at rest that was holding for a tow stays held while its own pose fouls that tow's path. Written by the pass
    /// that applied the holds; a snapshot carries it (<see cref="AircraftGroundOpsDto.TaxierHeldFor"/>).
    /// </summary>
    [JsonIgnore]
    public IReadOnlySet<string> TaxierHeldFor { get; private set; } = FrozenSet<string>.Empty;

    /// <summary>Sets <see cref="TaxierHeldFor"/>, frozen once here.</summary>
    /// <param name="callsigns">The tows the taxier held for; empty for none.</param>
    public void SetTaxierHeldFor(IEnumerable<string> callsigns) => TaxierHeldFor = callsigns.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Seconds this taxier has been held for a tug move at a stop, accumulated each tick by
    /// <see cref="FlightPhysics.UpdateTaxierTowHoldTimer"/> while <see cref="TowHoldStopped"/> and reset by the ground pass that
    /// lifts the hold or changes the tow. A taxier held long enough tells the controller once that it cannot pass the tow
    /// (<see cref="GroundConflictDetector"/>).
    /// </summary>
    public double TowHoldElapsedSeconds { get; set; }

    /// <summary>
    /// Whether the last ground pass bound this taxier at a stop for a tow (<see cref="GroundConflictDetector"/>): the ticks
    /// <see cref="FlightPhysics.UpdateTaxierTowHoldTimer"/> counts. Recomputed every pass; not snapshotted.
    /// </summary>
    internal bool TowHoldStopped { get; set; }

    /// <summary>
    /// The row clearances the tow under way has measured against its neighbours, reused tick after tick by
    /// <see cref="GroundConflictDetector"/> and forgotten when <see cref="TowRowAnchor"/> changes. Not snapshotted: each is
    /// a pure function of its inputs, measured again after a restore.
    /// </summary>
    [JsonIgnore]
    internal TugRowClearances TowRowClearances { get; } = new();

    /// <summary>
    /// The route expedite ("taxi without delay", 7110.65 §3-7-2.j): while true, TaxiingPhase and CrossingRunwayPhase raise their
    /// straight-line cap by <see cref="CategoryPerformance.GroundExpediteMultiplier"/> and accelerate at
    /// <see cref="CategoryPerformance.ExpediteTaxiAccelRate"/> (neither for a Super/Heavy). Set by <c>TAXI … EXP</c> /
    /// <c>TAXIAUTO … EXP</c> (on the rollout, for the stored route) and the standalone ground <c>EXP</c>. Cleared, with every crossing
    /// expedite on the route (<c>GroundCommandHandler.EndRouteExpedite</c>), by a TAXI or TAXIAUTO without EXP, HOLD, HS, GIVEWAY, SPD,
    /// NORM, RNS while taxiing, a RES that releases the aircraft from a stop or breaks a conflict stall, a CROSS without EXP that
    /// releases it from a stop, and a rollout route the exit cannot join; a bare RES or a CROSS pre-clearance while rolling, and
    /// stopping at a bar, leave it running.
    /// </summary>
    public bool IsExpeditingTaxi { get; set; }

    /// <summary>
    /// Controller-commanded taxi-speed cap (kts) for the active TaxiingPhase, or null to use
    /// the category default (<see cref="CategoryPerformance.TaxiSpeed"/>). Set by <c>SPD &lt;n&gt;</c>
    /// while taxiing (clamped to [<see cref="CategoryPerformance.MinCommandedTaxiSpeedKts"/>,
    /// 1.3× the category default]); applied as the navigator's straight-segment ceiling, so
    /// corner/arc/braking/conflict caps still win downstream. Mutually exclusive with
    /// <see cref="IsExpeditingTaxi"/> — setting one clears the other. Persists across HOLD/RES;
    /// cleared by <c>SPD 0</c> (resume normal), a new TAXI route, or deletion.
    /// </summary>
    public double? CommandedTaxiSpeedKts { get; set; }

    /// <summary>
    /// When true, a just-landed aircraft clears the runway as fast as possible:
    /// LandingPhase brakes at <see cref="CategoryPerformance.ExpediteExitDecelRate"/>
    /// (vs the per-category firm <see cref="CategoryPerformance.FirmBrakingRate"/>) to take the earliest
    /// reachable exit, and RunwayExitPhase's navigator brakes at max effort over the whole exit route.
    /// Set by <c>EXP</c> (standalone on rollout, or the <c>ER</c>/<c>EL</c>/<c>EXIT</c>
    /// modifier). Cleared on exit completion and by <c>NORM</c>.
    /// </summary>
    public bool IsExpeditingExit { get; set; }

    /// <summary>
    /// When true, a departing aircraft taxis briskly onto the runway: LineUpPhase raises
    /// its straight-segment lineup speed by <see cref="CategoryPerformance.GroundExpediteMultiplier"/> (no increase for a Super/Heavy).
    /// Set by the IMM/WD/ND modifier on <c>CTO</c> ("cleared for immediate takeoff", which
    /// also rolls without stopping at the centerline) or <c>LUAW</c> ("line up and wait,
    /// without delay", which still stops at the centerline). Cleared at takeoff-roll start,
    /// by <c>NORM</c>, and when the takeoff clearance is cancelled (<c>CTOC</c>).
    /// </summary>
    public bool IsExpeditingLineup { get; set; }

    /// <summary>
    /// Remaining seconds of BREAK conflict override. While positive, the aircraft
    /// ignores ground conflict speed limits imposed by GroundConflictDetector.
    /// </summary>
    public double ConflictBreakRemainingSeconds { get; set; }

    /// <summary>
    /// Max ground speed (kts) imposed by GroundConflictDetector.
    /// Null = no limit. Reset each tick before conflict detection runs.
    /// </summary>
    public double? SpeedLimit { get; set; }

    /// <summary>
    /// Display-only annotation: the callsign this aircraft is auto-yielding to, set by
    /// GroundConflictDetector when it picks this aircraft as the yielder for a converging or
    /// same-edge-trailing pair. Drives the "→{target} (auto)" ground datablock badge so the
    /// operator can see who an auto-slowdown is for. Null when not auto-yielding. Reset each tick
    /// before conflict detection runs and re-derived — does NOT make the aircraft immobile (that
    /// is <see cref="Hold"/>); the aircraft still slows via <see cref="SpeedLimit"/>.
    /// </summary>
    public string? AutoYieldTarget { get; set; }

    /// <summary>
    /// When <see cref="AutoYieldTarget"/> is set, distinguishes a same-edge in-trail follow
    /// (true — the aircraft is spacing behind the target) from a converging give-way (false — the
    /// aircraft is yielding to the target at a merge). Drives "Following" vs "Yielding to" wording.
    /// </summary>
    public bool AutoYieldIsFollowing { get; set; }

    /// <summary>
    /// The aircraft this one's push finishes short beside: an aircraft that finished its own push alongside, which the push's
    /// remaining path would come inside the floor of. Set only for a push at rest within
    /// <see cref="GroundConflictDetector.FinishShortWithinFt"/> of its planned end, along its remaining path, whose taxi out from
    /// there is clear, so it ends where it rests; any other push so held keeps holding (<see cref="TowPushHold"/>). Computed with
    /// the world by <see cref="GroundConflictDetector"/> at the end of every pass and read as own state by
    /// <see cref="Phases.Ground.PushbackPhase"/> in the same tick, the same computed-with-world / read-as-own pattern as
    /// <see cref="AutoYieldTarget"/>; null for every aircraft the pass did not offer it to. Rewritten every pass, so it is not in a
    /// snapshot: a restored world recomputes it on its first pass.
    /// </summary>
    internal string? TowFinishesShortFor { get; set; }

    /// <summary>
    /// The hold this aircraft's push is in, at rest at a stop held only by aircraft that finished their own push alongside:
    /// written by <see cref="GroundConflictDetector"/> each pass. It is kept through a pass where moving traffic also stops the
    /// push, while the push is still stopped beside the same aircraft on the same tug move, and is null once no stop against
    /// that aircraft is left. Not in a snapshot: a restored world starts the hold again on its first pass at rest.
    /// </summary>
    internal TugPushHold? TowPushHold { get; set; }

    /// <summary>
    /// The stopped wait cycle this aircraft was last announced in (<see cref="GroundConflictDetector"/>'s wait-for graph): its
    /// members' callsigns in ordinal order joined by commas, or null. Written by the pass that says the cycle's line and cleared by
    /// the pass that finds the aircraft in no stopped cycle of that signature for the second pass in a row
    /// (<see cref="WaitCycleMissedPasses"/>). Not in a snapshot: a restored world into a
    /// standing cycle says the line once more.
    /// </summary>
    internal string? AnnouncedWaitCycle { get; set; }

    /// <summary>
    /// How many passes in a row the cycle in <see cref="AnnouncedWaitCycle"/> has been missing from the wait-for graph; it is
    /// forgotten at <see cref="GroundConflictDetector.WaitCycleClearPasses"/>. Not in a snapshot, like it.
    /// </summary>
    internal int WaitCycleMissedPasses { get; set; }

    /// <summary>
    /// The signature of the stopped wait cycle the last pass found this aircraft in, or null: a cycle's line is said only once it
    /// has stood two passes in a row. Not in a snapshot: a restored world can say a standing cycle's line one pass later.
    /// </summary>
    internal string? WaitCycleSeenLastPass { get; set; }

    /// <summary>
    /// The aircraft the last <see cref="GroundConflictDetector"/> pass stopped this one for (callsigns), carried into the next pass's
    /// wait-for graph so a stop that flickers pass to pass still forms its cycle. Reused buffer, null until the first stop. Not in a
    /// snapshot: a restored world starts with no carry, which can delay a cycle's line by one pass.
    /// </summary>
    internal List<string>? WaitBlockersLastPass { get; set; }

    /// <summary>
    /// The crossing stop curve limited this aircraft in the last <see cref="GroundConflictDetector"/> pass. The next pass reads
    /// and clears it at its start, and gives the aircraft the curve again even once its crossing has ended, so a crossing that
    /// completes behind traffic keeps braking along the curve instead of handing off to a one-pass stop. Set again by every
    /// pass the curve limits it, so it lapses the first pass the curve does not.
    /// </summary>
    public bool CrossingStopCurveCarry { get; set; }

    /// <summary>
    /// The largest travel (ft) of traffic toward this aircraft that the crossing stop curve counted in a
    /// <see cref="GroundConflictDetector"/> pass that limited it, since its <see cref="CrossingStopCurveCarry"/> began: the
    /// traffic's travel while this aircraft stops at its taxi brake rate from the limit the curve set, no further than the
    /// traffic's own stop when it was braking. While the carry holds, the next pass reads it at its start to decide when an
    /// aircraft the curve holds at its ground speed is released; the pass that ends with the carry lapsed zeroes it.
    /// </summary>
    public double CrossingStopCurveBoundClosureTravelFt { get; set; }

    /// <summary>
    /// The <see cref="GroundConflictDetector"/> braked this aircraft in its last pass: the speed limit that pass set was below the
    /// aircraft's ground speed at the pass's start. The next pass reads and clears it at its start, and counts the aircraft as
    /// braking where it closes on another that is stopping (its travel capped at its own stop): physics has by then clamped the
    /// speed to the limit, so the limit alone no longer shows it. Set again at the end of every pass.
    /// </summary>
    public bool BrakedByDetectorLastPass { get; set; }

    /// <summary>
    /// The <see cref="GroundConflictDetector"/> held this aircraft short of a zone it shares with a tug move's swept path in its
    /// last pass (the mover's side of a swept push or pull pair). The next pass reads and clears it at its start, so a routeless
    /// mover that hold brought to rest, its commanded speed cleared, keeps its swept path while it stays held. Written again by
    /// every pass that holds it.
    /// </summary>
    public bool HeldBySweptPairLastPass { get; set; }

    /// <summary>
    /// Display-only 1-based position in the physical departure line at this aircraft's destination-runway
    /// hold-short node, or 0 when it is not in a countable line. Re-derived every sim-second by
    /// <see cref="Simulation.SimulationEngine"/> from full world context (aircraft holding short of, or
    /// taxiing up to within a short distance of, the same runway hold-short node), then read back as
    /// own-state — the same computed-with-world / read-as-own pattern as <see cref="AutoYieldTarget"/>.
    /// Drives the "#N" ground-datablock suffix and the "(#N)" Info-column status; never gates anything.
    /// </summary>
    public int RunwayQueuePosition { get; set; }

    /// <summary>
    /// Display designator of the runway this aircraft is queued for (e.g. "28R"), set alongside
    /// <see cref="RunwayQueuePosition"/> by <see cref="RunwayDepartureQueue"/> — empty when not in a line.
    /// Lets the ground datablock show the runway with the ordinal ("28R #3") so the RPO sees which runway a
    /// clumped departure is waiting on. Display only.
    /// </summary>
    public string RunwayQueueRunway { get; set; } = "";

    /// <summary>
    /// Taxiway name of the intersection this aircraft is departing from (e.g. "E"), set alongside
    /// <see cref="RunwayQueueRunway"/> by <see cref="RunwayDepartureQueue"/> — empty for a full-length
    /// departure and when not in a line. Displayed as "28R@E" so the RPO can tell an intersection departure
    /// apart from a full-length one at a glance. Display only.
    /// </summary>
    public string RunwayQueueIntersection { get; set; } = "";

    /// <summary>
    /// When set, FlightPhysics uses this heading for ground position updates
    /// instead of the aircraft's TrueHeading. Used by pushback (aircraft nose stays
    /// forward while tug pushes it backward along this direction).
    /// </summary>
    public TrueHeading? PushbackTrueHeading { get; set; }

    /// <summary>
    /// Seconds until the nose of an aircraft that touched down crabbed is on its steering target; null when no crab is being
    /// taken out. While set, the aircraft moves along that target and not along its nose. Set at touchdown
    /// (<see cref="GroundFrame.TouchDown"/>), counted down and ended by <see cref="FlightPhysics"/>.
    /// </summary>
    public double? CrabRemovalSecondsLeft { get; set; }

    /// <summary>
    /// The direction from the nose gear out along the towbar to the tug, degrees true — the tug's pose for anything
    /// that draws it. Null when no tug is attached. Set by <c>PushbackPhase</c> from the nose-gear steer angle the
    /// step it just flew implies, so on a straight tow it lies along the fuselage axis and in a turn it leans off it.
    /// </summary>
    public TrueHeading? TowbarTrueHeading { get; set; }

    /// <summary>
    /// Set by AtParkingPhase after the spawn check-in line has been emitted once.
    /// Prevents the ready-to-taxi readback from spamming the terminal every tick the
    /// aircraft sits at the gate. Snapshot-serialized so replays produce identical pilot output.
    /// </summary>
    public bool HasAnnouncedReady { get; set; }

    /// <summary>
    /// Set after AtParkingPhase evaluates whether this aircraft should make the automatic
    /// solo-training ready-to-taxi call-up. Suppressed aircraft set only this flag so later
    /// milestones can still tell they have not contacted ATC.
    /// </summary>
    public bool InitialCallupDecisionProcessed { get; set; }

    /// <summary>
    /// The initial call this aircraft makes in solo training, set once by the scenario loader from where it spawned and
    /// its timed presets. <see cref="InitialCallupPlan.None"/> for every aircraft the loader did not arm, so a stand an
    /// aircraft taxied to never starts a call. Only aircraft whose plan is not None count toward
    /// <c>HasSoloParkingInitialCallupSource</c> (the pacing slider's availability gate).
    /// </summary>
    public InitialCallupPlan InitialCallup { get; set; }

    /// <summary>
    /// The movement-area taxiway a coordinate ground spawn sits on (within <c>RampLaneReposition.CurrentLaneMaxFt</c> of
    /// it, before the spawn snap), or null — always null for a parking spawn and for a spawn on a ramp lane.
    /// </summary>
    public string? SpawnTaxiway { get; set; }

    /// <summary>
    /// The stand the aircraft's push started from, set when a tow is installed off a stand and kept through a further tow
    /// from the alley; null until then. Names the stand in the after-push call ("pushed back from gate F8"), and being set
    /// tells a completed push apart from the aircraft still at its spawn stand. Cleared when the aircraft takes a stand
    /// with no after-push call owed (<c>AtParkingPhase.OnStart</c>) and when it leaves a stand it waited on by taxi, the
    /// after-push call owed there dropped (<c>TaxiingPhase.EndStandWait</c>); a tow that ends on a stand keeps it for the
    /// call it owes.
    /// </summary>
    public string? PushedBackFrom { get; set; }

    /// <summary>The spot the aircraft's last tow ends on ("at spot 5" in the after-push call), or null when it ends elsewhere.</summary>
    public string? PushEndSpot { get; set; }

    /// <summary>
    /// The stand the aircraft's current or last tow started on, set when the tug move is installed
    /// (GroundCommandHandler.InstallTugMove); null for a tow that did not start on a stand; a redirect of a tow under way keeps
    /// it. Named in the taxier's notice that traffic is under tow off it.
    /// </summary>
    public string? TowedFromStand { get; set; }

    /// <summary>
    /// The stop the spawn's timed TAXI preset ends at, recorded at load for an <see cref="InitialCallupPlan.AfterTaxiArrival"/>
    /// aircraft (null otherwise): the after-taxi-arrival call fires only when the aircraft comes to rest there.
    /// </summary>
    public PresetTaxiStop? PresetTaxiStop { get; set; }

    /// <summary>
    /// The cardinal ("north", "east", "south", "west") a VFR departure names in its request to a delivery student, chosen
    /// once by <see cref="Pilot.VfrDepartureDirection"/> when it first asks and kept so a follow-up repeats it; null until then.
    /// </summary>
    public string? VfrDepartureDirection { get; set; }

    /// <summary>
    /// Set when the aircraft finishes its runway exit after landing: the pilot owes ground a taxi-in call (AIM 4-3-21.c)
    /// and makes it from whichever idle phase the exit ends in, once someone answers ground calls at the airport.
    /// Cleared by the call itself and by any taxi clearance.
    /// </summary>
    public bool AwaitingTaxiInCall { get; set; }

    /// <summary>
    /// The tower has sent the pilot to ground (a <c>CT</c> to a ground position, or a frequency change approved). Until then
    /// a landed aircraft stays on the tower's frequency (AIM 4-3-14.c, 4-3-21.c) and makes no taxi-in call while a
    /// separately staffed Local answers at the airport. Consumed by the call.
    /// </summary>
    public bool ReleasedToGround { get; set; }

    /// <summary>
    /// Seconds the current GIVEWAY hold has been active. Accumulated each tick by
    /// <see cref="FlightPhysics.UpdateGiveWayResume"/> while <see cref="Hold"/> is a GIVEWAY
    /// directive, reset to zero whenever no GIVEWAY hold is active. Drives the safety-timeout
    /// auto-release so an aircraft never waits forever on a target that will never pass.
    /// </summary>
    public double HoldElapsedSeconds { get; set; }

    /// <summary>
    /// Seconds this aircraft has been stopped on the ground (ground speed at or below
    /// <see cref="GiveWayConstants.StationarySpeedThresholdKts"/>). Reset when it moves or
    /// goes airborne. A held aircraft reads its yield target's value to decide whether the
    /// target-stationary stalemate-bypass fallback may fire.
    /// </summary>
    public double StationarySeconds { get; set; }

    private HoldDirective? _stoppedTrafficReportedFor;

    /// <summary>
    /// Whether the pilot has said, under the GIVEWAY now in <see cref="Hold"/>, that it holds for traffic that appears stopped
    /// (<see cref="Pilot.PilotResponder.BuildHoldingForStoppedTraffic"/>): said once per GIVEWAY. It belongs to that directive, so a
    /// new GIVEWAY, a TAXI or anything else that replaces or clears <see cref="Hold"/> drops it; set it after <see cref="Hold"/>.
    /// </summary>
    public bool GiveWayStoppedTrafficReported
    {
        get => (Hold is { Kind: HoldKind.GiveWay } hold) && ReferenceEquals(hold, _stoppedTrafficReportedFor);
        set => _stoppedTrafficReportedFor = value ? Hold : null;
    }

    /// <summary>
    /// True when this IFR departure is held for release — its departure airport is armed for
    /// hold-for-release and it has not yet been released. Set when the aircraft spawns at
    /// parking/taxiway under an armed airport, or by the arm sweep when an airport is armed while
    /// the aircraft is still on the ground pre-takeoff. While true, the runway-entry gate withholds
    /// LUAW and takeoff clearance so the aircraft holds short of the runway; ground movement
    /// (PUSH/TAXI up to the hold-short line) is never gated. Cleared by REL/CTOA or by disarming the
    /// airport.
    /// </summary>
    public bool HeldForRelease { get; set; }

    /// <summary>
    /// Set by REL/CTOA on a held ground departure to authorize its takeoff. Once it is holding short
    /// of its departure runway, the engine auto-issues a takeoff clearance (after a short jitter from
    /// <see cref="ReleasedAtSeconds"/>) and the aircraft departs via the normal hold-short → takeoff
    /// flow. Consumed once that auto-clearance fires.
    /// </summary>
    public bool ReleasedForDeparture { get; set; }

    /// <summary>
    /// Scenario-elapsed seconds at which this departure was released (see
    /// <see cref="ReleasedForDeparture"/>). The engine waits a short deterministic jitter past this
    /// before auto-issuing the takeoff clearance, simulating the tower clearing the released aircraft.
    /// </summary>
    public double ReleasedAtSeconds { get; set; }

    /// <summary>
    /// Set when a held runway spawn is released through the hold-for-release spawn gate (<c>REL</c> before it spawned): it
    /// already has its release, so it never asks for one, and it departs as a runway spawn that asked and got <c>REL</c>.
    /// </summary>
    public bool ReleasedAtSpawnGate { get; set; }

    /// <summary>
    /// Scenario-elapsed seconds at which the student first transferred this aircraft off its frequency (<c>CT</c> to a
    /// position that is not a ground position, or <c>FCA</c>) while it was on the ground; null until then. A later transfer
    /// keeps the first stamp. Where the tower is simulated silently, a transferred departure at its runway is cleared for
    /// takeoff a short delay after this.
    /// </summary>
    public double? LeftStudentFrequencyAtSeconds { get; set; }

    /// <summary>
    /// The takeoff clearance the pilot last refused for traffic on the runway, at its departure bar or lined up before the roll; null once it is
    /// cleared again, has a new taxi clearance or has left the ground. Where the tower is simulated silently, it stands in for the transfer of a
    /// departure the student never transferred, which nobody else would clear again, and the tower's next clearance says what this one said.
    /// </summary>
    public RefusedTakeoff? RefusedTakeoff { get; set; }

    /// <summary>
    /// Whether the controller took back a line-up or takeoff clearance of the aircraft (<c>CTOC</c>, <c>HS</c> or <c>HOLD</c>) and has had no word
    /// for it since: a <c>RES</c>, a line-up, takeoff or taxi clearance, carried out. Till then it gets no automatic takeoff clearance. False again
    /// once it has left the ground.
    /// </summary>
    public bool AwaitsWordAfterTakeBack { get; set; }

    /// <summary>
    /// The takeoff last given up during its roll, by the pilot or by the controller's cancellation, set when the aircraft comes to rest. It ends
    /// when the aircraft is cleared to line up or take off again, leaves the ground, reaches its own departure bar, is sent elsewhere or parks, or
    /// calls Ground. A taxi clearance back to the same runway keeps it.
    /// </summary>
    public RejectedTakeoffRecord? RejectedTakeoff { get; set; }

    /// <summary>
    /// The node of the hold line the aircraft last left to line up, which need not be the one its taxi route ends at; null for one that came by
    /// none, and once it has a new taxi clearance or has left the ground. A second line-up from where it stands keeps it.
    /// </summary>
    public int? RunwayEntryBarNodeId { get; set; }

    /// <summary>
    /// The transmission the last takeoff clearance given before lining up came in, which its read-back names too; null when none was
    /// given, or once it is given back. Lining up and the takeoff leave it as it is.
    /// </summary>
    public int? TakeoffClearedInTransmission { get; set; }

    /// <summary>
    /// The transmission the last line-up clearance given before lining up came in, which its read-back names too; null when none was given, once a
    /// takeoff clearance follows it, or once it is given back.
    /// </summary>
    public int? LineUpClearedInTransmission { get; set; }

    /// <summary>
    /// Scenario-elapsed seconds of the takeoff clearance in force, the latest one given; null when none was given, or once it is withdrawn.
    /// A rejected takeoff keeps it.
    /// </summary>
    public double? TakeoffClearedAtSeconds { get; set; }

    /// <summary>Scenario-elapsed seconds of <see cref="RefusedTakeoff"/>, or null.</summary>
    public double? RefusedTakeoffAtSeconds => RefusedTakeoff?.AtSeconds;

    /// <summary>
    /// Scenario-elapsed seconds at which this departure's clearance request was answered (a beacon code, or a PDC sent by data
    /// link); null until then. A student who works delivery and ground at the airport then gets the ordinary ground call, never
    /// a second clearance request, and no sooner than <see cref="Pilot.InitialCallupCall.TaxiCallAfterClearanceSeconds"/> after
    /// this.
    /// </summary>
    public double? ClearanceObtainedAtSeconds { get; set; }

    /// <summary>
    /// Absolute-UTC start of this departure's Call-For-Release window (<c>CFR</c>), or null
    /// when no window is set. Wall-clock based and used only for instructor-facing expiry alerts on the
    /// client — never gates takeoff and never influences the simulation (GitHub issue #230). Paired with
    /// <see cref="ReleaseWindowEndUtc"/>.
    /// </summary>
    public DateTime? ReleaseWindowStartUtc { get; set; }

    /// <summary>Absolute-UTC end of the Call-For-Release window (see <see cref="ReleaseWindowStartUtc"/>).</summary>
    public DateTime? ReleaseWindowEndUtc { get; set; }

    public AircraftGroundOpsDto ToSnapshot() =>
        new()
        {
            LayoutAirportId = LayoutAirportId,
            AssignedTaxiRoute = AssignedTaxiRoute?.ToSnapshot(),
            ParkingSpot = ParkingSpot,
            CurrentTaxiway = CurrentTaxiway,
            TaxiEdgeTrail = TaxiEdgeTrail.ToSnapshot(),
            IsHeld = Hold is not null,
            GiveWayTarget = Hold?.YieldTarget,
            GiveWayStoppedTrafficReported = GiveWayStoppedTrafficReported,
            AutoDeleteExempt = AutoDeleteExempt,
            PendingAutoDelete = PendingAutoDelete,
            NoDeleteRequested = NoDeleteRequested,
            ForcedTowIgnoresParked = ForcedTowIgnoresParked,
            TowRowAnchor = TowRowAnchor?.ToSnapshot(),
            TowTightPasses = TowTightPasses.Count == 0 ? null : [.. TowTightPasses.Order(StringComparer.Ordinal)],
            TowWaitsFor = TowWaitsFor.Count == 0 ? null : [.. TowWaitsFor.Order(StringComparer.Ordinal)],
            TowJudgedNeighbours = TowJudgedNeighbours is null
                ? null
                :
                [
                    .. TowJudgedNeighbours
                        .OrderBy(n => n.Key, StringComparer.Ordinal)
                        .Select(n => new TowJudgedNeighbourDto { Callsign = n.Key, StandName = n.Value }),
                ],
            TowHeldWarnings = TowHeldWarnings.Count == 0 ? null : [.. TowHeldWarnings.Order(StringComparer.Ordinal)],
            TaxierHeldFor = TaxierHeldFor.Count == 0 ? null : [.. TaxierHeldFor.Order(StringComparer.Ordinal)],
            IsOnFollowWay = IsOnFollowWay,
            RunwayHoldShorts = RunwayHoldShorts.Count == 0 ? null : [.. RunwayHoldShorts.Select(RunwayHoldShortDto.Of)],
            TowHoldElapsedSeconds = TowHoldElapsedSeconds,
            ConflictBreakRemainingSeconds = ConflictBreakRemainingSeconds,
            SpeedLimit = SpeedLimit,
            AutoYieldTarget = AutoYieldTarget,
            AutoYieldIsFollowing = AutoYieldIsFollowing,
            CrossingStopCurveCarry = CrossingStopCurveCarry,
            CrossingStopCurveBoundClosureTravelFt = CrossingStopCurveBoundClosureTravelFt,
            BrakedByDetectorLastPass = BrakedByDetectorLastPass,
            HeldBySweptPairLastPass = HeldBySweptPairLastPass,
            RunwayQueuePosition = RunwayQueuePosition,
            RunwayQueueRunway = RunwayQueueRunway,
            RunwayQueueIntersection = RunwayQueueIntersection,
            PushbackTrueHeadingDeg = PushbackTrueHeading?.Degrees,
            CrabRemovalSecondsLeft = CrabRemovalSecondsLeft,
            TowbarTrueHeadingDeg = TowbarTrueHeading?.Degrees,
            HasAnnouncedReady = HasAnnouncedReady,
            InitialCallupDecisionProcessed = InitialCallupDecisionProcessed,
            InitialCallup = InitialCallup,
            SpawnTaxiway = SpawnTaxiway,
            PushedBackFrom = PushedBackFrom,
            VfrDepartureDirection = VfrDepartureDirection,
            PushEndSpot = PushEndSpot,
            TowedFromStand = TowedFromStand,
            PresetTaxiStop = PresetTaxiStop?.ToSnapshot(),
            AwaitingTaxiInCall = AwaitingTaxiInCall,
            ReleasedToGround = ReleasedToGround,
            IsExpeditingTaxi = IsExpeditingTaxi,
            CommandedTaxiSpeedKts = CommandedTaxiSpeedKts,
            IsExpeditingExit = IsExpeditingExit,
            IsExpeditingLineup = IsExpeditingLineup,
            HoldElapsedSeconds = HoldElapsedSeconds,
            StationarySeconds = StationarySeconds,
            HeldForRelease = HeldForRelease,
            ReleasedForDeparture = ReleasedForDeparture,
            ReleasedAtSeconds = ReleasedAtSeconds,
            ReleasedAtSpawnGate = ReleasedAtSpawnGate,
            LeftStudentFrequencyAtSeconds = LeftStudentFrequencyAtSeconds,
            RefusedTakeoff = RefusedTakeoff?.ToSnapshot(),
            AwaitsWordAfterTakeBack = AwaitsWordAfterTakeBack,
            RejectedTakeoff = RejectedTakeoff?.ToSnapshot(),
            RunwayEntryBarNodeId = RunwayEntryBarNodeId,
            TakeoffClearedInTransmission = TakeoffClearedInTransmission,
            LineUpClearedInTransmission = LineUpClearedInTransmission,
            TakeoffClearedAtSeconds = TakeoffClearedAtSeconds,
            ClearanceObtainedAtSeconds = ClearanceObtainedAtSeconds,
            ReleaseWindowStartUtc = ReleaseWindowStartUtc,
            ReleaseWindowEndUtc = ReleaseWindowEndUtc,
        };

    public static AircraftGroundOps FromSnapshot(AircraftGroundOpsDto dto, AirportGroundLayout? layout) =>
        new()
        {
            Layout = layout,
            LayoutAirportId = dto.LayoutAirportId,
            AssignedTaxiRoute = dto.AssignedTaxiRoute is not null ? TaxiRoute.FromSnapshot(dto.AssignedTaxiRoute, layout) : null,
            ParkingSpot = dto.ParkingSpot,
            CurrentTaxiway = dto.CurrentTaxiway,
            TaxiEdgeTrail = TaxiEdgeTrail.FromSnapshot(dto.TaxiEdgeTrail),
            Hold = HoldFromSnapshot(dto.IsHeld, dto.GiveWayTarget),
            // After Hold: the latch belongs to the directive just restored.
            GiveWayStoppedTrafficReported = dto.GiveWayStoppedTrafficReported,
            AutoDeleteExempt = dto.AutoDeleteExempt,
            PendingAutoDelete = dto.PendingAutoDelete,
            NoDeleteRequested = dto.NoDeleteRequested,
            ForcedTowIgnoresParked = dto.ForcedTowIgnoresParked,
            TowRowAnchor = dto.TowRowAnchor is { } towRowAnchor ? TugRowAnchor.FromSnapshot(towRowAnchor) : null,
            TowTightPasses = (dto.TowTightPasses ?? []).ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            TowWaitsFor = (dto.TowWaitsFor ?? []).ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            TowJudgedNeighbours = dto.TowJudgedNeighbours?.ToFrozenDictionary(n => n.Callsign, n => n.StandName, StringComparer.OrdinalIgnoreCase),
            TowHeldWarnings = (dto.TowHeldWarnings ?? []).ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            TaxierHeldFor = (dto.TaxierHeldFor ?? []).ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            IsOnFollowWay = dto.IsOnFollowWay,
            RunwayHoldShorts = [.. (dto.RunwayHoldShorts ?? []).Select(static held => held.ToHoldShort())],
            TowHoldElapsedSeconds = dto.TowHoldElapsedSeconds,
            ConflictBreakRemainingSeconds = dto.ConflictBreakRemainingSeconds,
            SpeedLimit = dto.SpeedLimit,
            AutoYieldTarget = dto.AutoYieldTarget,
            AutoYieldIsFollowing = dto.AutoYieldIsFollowing,
            CrossingStopCurveCarry = dto.CrossingStopCurveCarry,
            CrossingStopCurveBoundClosureTravelFt = dto.CrossingStopCurveBoundClosureTravelFt,
            BrakedByDetectorLastPass = dto.BrakedByDetectorLastPass,
            HeldBySweptPairLastPass = dto.HeldBySweptPairLastPass,
            RunwayQueuePosition = dto.RunwayQueuePosition,
            RunwayQueueRunway = dto.RunwayQueueRunway,
            RunwayQueueIntersection = dto.RunwayQueueIntersection,
            PushbackTrueHeading = dto.PushbackTrueHeadingDeg.HasValue ? TrueHeading.FromSnapshot(dto.PushbackTrueHeadingDeg.Value) : null,
            CrabRemovalSecondsLeft = dto.CrabRemovalSecondsLeft,
            TowbarTrueHeading = dto.TowbarTrueHeadingDeg.HasValue ? TrueHeading.FromSnapshot(dto.TowbarTrueHeadingDeg.Value) : null,
            HasAnnouncedReady = dto.HasAnnouncedReady,
            InitialCallupDecisionProcessed = dto.InitialCallupDecisionProcessed,
            InitialCallup = dto.InitialCallup,
            SpawnTaxiway = dto.SpawnTaxiway,
            PushedBackFrom = dto.PushedBackFrom,
            VfrDepartureDirection = dto.VfrDepartureDirection,
            PushEndSpot = dto.PushEndSpot,
            TowedFromStand = dto.TowedFromStand,
            PresetTaxiStop = dto.PresetTaxiStop is { } presetTaxiStop ? PresetTaxiStop.FromSnapshot(presetTaxiStop) : null,
            AwaitingTaxiInCall = dto.AwaitingTaxiInCall,
            ReleasedToGround = dto.ReleasedToGround,
            IsExpeditingTaxi = dto.IsExpeditingTaxi,
            CommandedTaxiSpeedKts = dto.CommandedTaxiSpeedKts,
            IsExpeditingExit = dto.IsExpeditingExit,
            IsExpeditingLineup = dto.IsExpeditingLineup,
            HoldElapsedSeconds = dto.HoldElapsedSeconds,
            StationarySeconds = dto.StationarySeconds,
            HeldForRelease = dto.HeldForRelease,
            ReleasedForDeparture = dto.ReleasedForDeparture,
            ReleasedAtSeconds = dto.ReleasedAtSeconds,
            ReleasedAtSpawnGate = dto.ReleasedAtSpawnGate,
            LeftStudentFrequencyAtSeconds = dto.LeftStudentFrequencyAtSeconds,
            RefusedTakeoff = dto.RefusedTakeoff is { } refusedTakeoff ? RefusedTakeoff.FromSnapshot(refusedTakeoff) : null,
            AwaitsWordAfterTakeBack = dto.AwaitsWordAfterTakeBack,
            RejectedTakeoff = dto.RejectedTakeoff is { } rejectedTakeoff ? RejectedTakeoffRecord.FromSnapshot(rejectedTakeoff) : null,
            RunwayEntryBarNodeId = dto.RunwayEntryBarNodeId,
            TakeoffClearedInTransmission = dto.TakeoffClearedInTransmission,
            LineUpClearedInTransmission = dto.LineUpClearedInTransmission,
            TakeoffClearedAtSeconds = dto.TakeoffClearedAtSeconds,
            ClearanceObtainedAtSeconds = dto.ClearanceObtainedAtSeconds,
            ReleaseWindowStartUtc = dto.ReleaseWindowStartUtc,
            ReleaseWindowEndUtc = dto.ReleaseWindowEndUtc,
        };

    private static HoldDirective? HoldFromSnapshot(bool isHeld, string? giveWayTarget)
    {
        if (!isHeld)
        {
            return null;
        }
        return string.IsNullOrWhiteSpace(giveWayTarget) ? HoldDirective.HoldPosition : HoldDirective.GiveWay(giveWayTarget);
    }
}
