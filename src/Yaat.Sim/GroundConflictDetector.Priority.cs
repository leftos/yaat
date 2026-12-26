// =============================================================================
// GroundConflictDetector.Priority
//
// The one ground priority order: who holds between two ground aircraft. Every
// handler that picks a holder — the crossing mutual stop and head-on hold
// (ChooseMutualStopHolder), the pusher tie-break (ChoosePushbackPairWinner),
// the convergence winner and the same-edge head-on holder — consults this order
// while staying in its handler.
//
//   1. Relations, above any key, checked by the handler before it asks: a path
//      that fouls the other's position (dead ahead, push leg clears), shadows
//      never held, the lead-chain exemption, and in a convergence the physics
//      relation: an aircraft that cannot stop before the shared zone goes and
//      the other holds (CannotStopHolder).
//      Between a FOLLOWG follower and the aircraft it follows, the follower
//      holds (LeadChainHolder) and OneSidedPair passes the stop to the lead.
//   2. Global keys (GlobalKeys), each between the two aircraft alone: shadow,
//      runway rank, committed push, push off a stand ahead of a repositioning
//      tow, FOLLOWG follower keeps its place (mutual stop and pusher tie-break
//      only), moved further. In a convergence, runway rank does not decide for a
//      runway crosser whose way off the runway ends before the shared node
//      (NodePastTheFarBar). WouldDeadlock keeps its own priority test
//      (PusherOutranksMover). A tug move against a mover with a swept path
//      (TugMoverHolder) holds the tow first against a shadow or a runway crosser
//      (NeverYieldsToATow), then reads the tow under way (a tow that has moved the
//      aircraft, on any leg) in place of the committed push, below the
//      physics relation (each side judged over its last clear distance) and
//      the runway rank carve-out. For swept paths (SweptHolder) an in-zone
//      override sits above TugMoverHolder: when exactly one side's live pose is already in the zone,
//      that side goes and the other holds, whatever the keys say.
//   3. Pair-local keys, only between equal global classes: nearer the shared
//      zone by ETA, then the right-hand rule (the mutual stop and the
//      convergence read them; the pusher tie-break and the same-edge head-on
//      do not).
//   4. Ordinal callsign: the lower goes, the higher holds.
// =============================================================================

using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim;

public static partial class GroundConflictDetector
{
    /// <summary>
    /// Two ETAs to the shared zone closer than this (seconds) are equal, so the pair-local order falls through to the right-hand
    /// rule.
    /// </summary>
    private const double PriorityEtaTieSec = 0.5;

    /// <summary>
    /// One aircraft of a pair the priority order compares: the aircraft, its closing direction (null when the handler has none or
    /// the right-hand rule does not apply to it) and its ETA to the zone the pair shares (null when the pair shares none).
    /// </summary>
    private readonly record struct PriorityParty(AircraftState Ac, double? Dir, double? ZoneEtaSec);

    /// <summary>The aircraft the order holds and the key that decided, in the words the handlers' logs use.</summary>
    private readonly record struct PriorityCall(AircraftState Holder, string Reason);

    /// <summary>Which rule switch of <see cref="PriorityRules"/> gates a global key, or none.</summary>
    private enum GlobalKeyGate
    {
        Always,
        FollowerKey,
        RunwayRank,
        CommittedPush,
        WholeTow,
    }

    /// <summary>
    /// The global keys in the order they decide, each with its reason and the <see cref="PriorityRules"/> switch that gates it; a
    /// key names the aircraft that holds, or null when it does not tell the two apart.
    /// </summary>
    private static readonly (string Reason, Func<PriorityParty, PriorityParty, AircraftState?> Holder, GlobalKeyGate Gate)[] GlobalKeys =
    [
        (ShadowReason, ShadowHolder, GlobalKeyGate.Always),
        (RunwayRankReason, RunwayRankHolder, GlobalKeyGate.RunwayRank),
        ("committed push", CommittedPushHolder, GlobalKeyGate.CommittedPush),
        ("tow under way", StartedTowHolder, GlobalKeyGate.WholeTow),
        ("push off a stand", OffStandHolder, GlobalKeyGate.Always),
        (FollowerKeyReason, FollowerHolder, GlobalKeyGate.FollowerKey),
        ("moved further", MovedFurtherHolder, GlobalKeyGate.Always),
    ];

    /// <summary>
    /// Which parts of the order a decider reads: the lead-chain relation is above every key in every decider; the FOLLOWG follower
    /// key decides only where it decided before the order (the mutual stop and the pusher tie-break); and the pair-local keys are
    /// read only where a handler has them (the mutual stop and the convergence; the pusher tie-break and the same-edge head-on skip
    /// them). The tug move against a routed taxier alone reads the whole tow (<see cref="WholeTow"/>: a tow under way, any leg) in
    /// place of the committed push off a stand.
    /// </summary>
    private readonly record struct PriorityRules(bool FollowerKey, bool RunwayRank, bool PairLocal, bool WholeTow)
    {
        public static readonly PriorityRules MutualStop = new(FollowerKey: true, RunwayRank: true, PairLocal: true, WholeTow: false);
        public static readonly PriorityRules PushbackPair = new(FollowerKey: true, RunwayRank: true, PairLocal: false, WholeTow: false);
        public static readonly PriorityRules Convergence = new(FollowerKey: false, RunwayRank: true, PairLocal: true, WholeTow: false);
        public static readonly PriorityRules SameEdgeHeadOn = new(FollowerKey: false, RunwayRank: true, PairLocal: false, WholeTow: false);
        public static readonly PriorityRules TugMover = new(FollowerKey: false, RunwayRank: true, PairLocal: false, WholeTow: true);
    }

    /// <summary>The reason of the FOLLOWG follower key, which only the mutual stop and the pusher tie-break read.</summary>
    private const string FollowerKeyReason = "follower keeps its place";

    /// <summary>
    /// The holder of the pair by the whole order: the lead-chain relation (<see cref="LeadChainHolder"/>, in every decider), the
    /// global keys (the follower key and runway rank only where <paramref name="rules"/> reads them), then the pair-local keys,
    /// then the ordinal callsign (the higher holds). The handler has already applied the other relations above the order.
    /// </summary>
    private static PriorityCall PriorityHolder(PriorityParty a, PriorityParty b, PriorityRules rules) =>
        LeadChainHolder(a.Ac, b.Ac)
        ?? GlobalKeyHolder(a, b, rules)
        ?? (rules.PairLocal ? PairLocalHolder(a, b) : null)
        ?? new PriorityCall(CallsignHolder(a.Ac, b.Ac), "lower callsign");

    /// <summary>
    /// The lead-chain relation, above every key: between a <c>FOLLOWG</c> follower and the aircraft it follows the follower is the
    /// holder, and the lead-chain exemption (<see cref="OneSidedPair.Finish"/>) passes its stop to the lead with the lead's yield
    /// target set. Null for any other pair.
    /// </summary>
    private static PriorityCall? LeadChainHolder(AircraftState a, AircraftState b)
    {
        if (Follows(a, b))
        {
            return new PriorityCall(a, "lead chain");
        }

        return Follows(b, a) ? new PriorityCall(b, "lead chain") : null;
    }

    private static bool Follows(AircraftState follower, AircraftState lead) =>
        (follower.Phases?.CurrentPhase is FollowingPhase follow)
        && string.Equals(follow.TargetCallsign, lead.Callsign, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The holder by the global keys, each skipped that <paramref name="rules"/> does not read (<see cref="ReadsKey"/>), or null
    /// when none of them tells the two apart.
    /// </summary>
    private static PriorityCall? GlobalKeyHolder(PriorityParty a, PriorityParty b, PriorityRules rules)
    {
        foreach ((string reason, Func<PriorityParty, PriorityParty, AircraftState?> key, GlobalKeyGate gate) in GlobalKeys)
        {
            if (ReadsKey(rules, gate) && (key(a, b) is { } holder))
            {
                return new PriorityCall(holder, reason);
            }
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="rules"/> reads a global key gated by <paramref name="gate"/>: the follower key and runway rank by
    /// their flags, the committed push off a stand everywhere but where the whole tow is read, the whole tow only there, every
    /// other key always.
    /// </summary>
    private static bool ReadsKey(PriorityRules rules, GlobalKeyGate gate) =>
        gate switch
        {
            GlobalKeyGate.FollowerKey => rules.FollowerKey,
            GlobalKeyGate.RunwayRank => rules.RunwayRank,
            GlobalKeyGate.CommittedPush => !rules.WholeTow,
            GlobalKeyGate.WholeTow => rules.WholeTow,
            _ => true,
        };

    /// <summary>The holder by the pair-local keys, nearer the zone by ETA and then the right-hand rule, or null.</summary>
    private static PriorityCall? PairLocalHolder(PriorityParty a, PriorityParty b)
    {
        if (EtaHolder(a, b) is { } later)
        {
            return new PriorityCall(later, "nearer the zone");
        }

        return ((a.Dir is { } dirA) && (b.Dir is { } dirB) && (RightHandHolder(a.Ac, dirA, b.Ac, dirB) is { } rightHand))
            ? new PriorityCall(rightHand, "right-hand")
            : null;
    }

    /// <summary>A live-traffic shadow cannot be held (it moves as the real aircraft did): the simulated aircraft holds.</summary>
    private static AircraftState? ShadowHolder(PriorityParty a, PriorityParty b) =>
        (a.Ac.IsShadow == b.Ac.IsShadow) ? null : (a.Ac.IsShadow ? b.Ac : a.Ac);

    /// <summary>
    /// Runway rank (<see cref="PriorityRank"/>): of two aircraft of different rank the lower holds, when the higher keeps its
    /// priority against it (<see cref="KeepsRunwayPriority"/>).
    /// </summary>
    private static AircraftState? RunwayRankHolder(PriorityParty a, PriorityParty b)
    {
        RunwayRank rankA = PriorityRank(a.Ac);
        RunwayRank rankB = PriorityRank(b.Ac);
        if (rankA == rankB)
        {
            return null;
        }

        (PriorityParty high, RunwayRank highRank, PriorityParty low) = (rankA > rankB) ? (a, rankA, b) : (b, rankB, a);
        return KeepsRunwayPriority(high, highRank, low) ? low.Ac : null;
    }

    /// <summary>
    /// The aircraft's runway rank for the order: <see cref="RankOf"/>, with an aircraft in <see cref="CrossingRunwayPhase"/>
    /// counted as at least vacating, since a crosser can read <see cref="RunwayRank.Rest"/> from its position alone.
    /// </summary>
    private static RunwayRank PriorityRank(AircraftState ac)
    {
        RunwayRank rank = RankOf(ac);
        return ((rank == RunwayRank.Rest) && IsCrossingRunway(ac)) ? RunwayRank.Vacating : rank;
    }

    /// <summary>
    /// Whether the higher-ranked aircraft keeps its priority over the lower: always for a runway user and a runway crosser (never
    /// on priority does a crosser yield; it keeps its own closing check), and for a vacating aircraft on
    /// <see cref="RuleOneBinds"/>' conditions (<see cref="VacaterKeepsPriority"/>).
    /// </summary>
    private static bool KeepsRunwayPriority(PriorityParty high, RunwayRank highRank, PriorityParty low)
    {
        if ((highRank != RunwayRank.Vacating) || IsCrossingRunway(high.Ac))
        {
            return true;
        }

        double distFt = GeoMath.DistanceNm(high.Ac.Position, low.Ac.Position) * FtPerNm;
        return VacaterKeepsPriority(high.Ac, high.Dir, low.Ac, distFt);
    }

    /// <summary>
    /// Whether a vacating aircraft keeps its priority over <paramref name="other"/>: moving (<paramref name="dir"/>), unless
    /// <paramref name="other"/> lies ahead in its path or the crossing stop curve braked it in the last pass
    /// (<see cref="_crossingStopCurveCarried"/>); held, only against traffic ahead along its heading in the in-path corridor
    /// (<see cref="LiesInPath"/>), that is head-on into its way out.
    /// </summary>
    private static bool VacaterKeepsPriority(AircraftState vacater, double? dir, AircraftState other, double distFt) =>
        (dir is { } moving)
            ? (!LiesInPath(vacater, moving, other, distFt) && (_crossingStopCurveCarried?.Contains(vacater) != true))
            : LiesInPath(vacater, vacater.TrueHeading.Degrees, other, distFt);

    /// <summary>A committed push off a stand (<see cref="PushbackPhase.HasRampPriority"/>) goes; the other holds.</summary>
    private static AircraftState? CommittedPushHolder(PriorityParty a, PriorityParty b)
    {
        bool committedA = IsCommittedPush(a.Ac);
        return (committedA == IsCommittedPush(b.Ac)) ? null : (committedA ? b.Ac : a.Ac);
    }

    private static bool IsCommittedPush(AircraftState ac) => (ac.Phases?.CurrentPhase as PushbackPhase)?.HasRampPriority(ac) == true;

    /// <summary>
    /// The whole tow: a tug move whose tow has moved the aircraft (<see cref="PushbackPhase.TowHasMoved"/>: this leg has, or the move
    /// straight before it in the same tow ran to its end, so a reversal in its dwell and a later move before its first foot count)
    /// goes; the other holds.
    /// </summary>
    private static AircraftState? StartedTowHolder(PriorityParty a, PriorityParty b)
    {
        bool startedA = IsTowUnderWay(a.Ac);
        return (startedA == IsTowUnderWay(b.Ac)) ? null : (startedA ? b.Ac : a.Ac);
    }

    private static bool IsTowUnderWay(AircraftState ac) =>
        (ac.Phases is { CurrentPhase: PushbackPhase running } phases) && PushbackPhase.TowHasMoved(phases, running);

    /// <summary>
    /// Between two tows only: a push off a stand (<see cref="PushbackPhase.StartsAtStand"/> or
    /// <see cref="PushbackPhase.ContinuesStandPushOff"/>) goes ahead of a tow repositioning from a non-stand origin.
    /// </summary>
    private static AircraftState? OffStandHolder(PriorityParty a, PriorityParty b)
    {
        if ((a.Ac.Phases?.CurrentPhase is not PushbackPhase phaseA) || (b.Ac.Phases?.CurrentPhase is not PushbackPhase phaseB))
        {
            return null;
        }

        bool offStandA = phaseA.StartsAtStand || phaseA.ContinuesStandPushOff;
        bool offStandB = phaseB.StartsAtStand || phaseB.ContinuesStandPushOff;
        return (offStandA == offStandB) ? null : (offStandA ? b.Ac : a.Ac);
    }

    /// <summary>A FOLLOWG follower keeps its place in its chain: of one follower and one aircraft not following, the other holds.</summary>
    private static AircraftState? FollowerHolder(PriorityParty a, PriorityParty b)
    {
        bool followingA = IsFollowing(a.Ac);
        return (followingA == IsFollowing(b.Ac)) ? null : (followingA ? b.Ac : a.Ac);
    }

    /// <summary>
    /// Between two tows only: the one that has moved further (ft, compared exactly) from where its current move began goes.
    /// </summary>
    private static AircraftState? MovedFurtherHolder(PriorityParty a, PriorityParty b)
    {
        if ((a.Ac.Phases?.CurrentPhase is not PushbackPhase phaseA) || (b.Ac.Phases?.CurrentPhase is not PushbackPhase phaseB))
        {
            return null;
        }

        double movedA = GeoMath.DistanceNm(phaseA.StartPose(a.Ac).Position, a.Ac.Position);
        double movedB = GeoMath.DistanceNm(phaseB.StartPose(b.Ac).Position, b.Ac.Position);
        return (movedA == movedB) ? null : ((movedA > movedB) ? b.Ac : a.Ac);
    }

    /// <summary>
    /// Nearer the shared zone by ETA goes: the aircraft arriving later holds, when both have an ETA and they differ by more than
    /// <see cref="PriorityEtaTieSec"/>.
    /// </summary>
    private static AircraftState? EtaHolder(PriorityParty a, PriorityParty b)
    {
        if ((a.ZoneEtaSec is not { } etaA) || (b.ZoneEtaSec is not { } etaB) || (Math.Abs(etaA - etaB) <= PriorityEtaTieSec))
        {
            return null;
        }

        return (etaA > etaB) ? a.Ac : b.Ac;
    }

    /// <summary>
    /// The time (s) to cover <paramref name="distFt"/> at <see cref="ConvergenceNominalTaxiSpeedKts"/>:
    /// the same nominal speed for both aircraft, so the ETA order is the distance order the handlers used before the order.
    /// </summary>
    private static double ZoneEtaSec(double distFt) => distFt / (ConvergenceNominalTaxiSpeedKts * FtPerNm / 3600.0);

    /// <summary>
    /// Where the two closing tracks meet, as the distance (ft) along each from its aircraft, or null when they are within
    /// <see cref="HeadOnTieBreakDeg"/> of parallel or of reciprocal (a near head-on pair keeps the callsign order, as the right-hand
    /// rule does) or meet behind either aircraft. A flat local frame: the pair is close.
    /// </summary>
    private static (double AFt, double BFt)? TrackMeetFt(AircraftState a, double dirA, AircraftState b, double dirB)
    {
        double distFt = GeoMath.DistanceNm(a.Position, b.Position) * FtPerNm;
        double bearingRad = GeoMath.BearingTo(a.Position, b.Position) * Math.PI / 180.0;
        (double offE, double offN) = (distFt * Math.Sin(bearingRad), distFt * Math.Cos(bearingRad));
        (double uE, double uN) = (Math.Sin(dirA * Math.PI / 180.0), Math.Cos(dirA * Math.PI / 180.0));
        (double vE, double vN) = (Math.Sin(dirB * Math.PI / 180.0), Math.Cos(dirB * Math.PI / 180.0));
        double closingDeg = HeadingDifference(dirA, dirB);
        if ((closingDeg <= HeadOnTieBreakDeg) || (closingDeg >= (180.0 - HeadOnTieBreakDeg)))
        {
            return null;
        }

        double cross = (uE * vN) - (uN * vE);

        double alongA = ((offE * vN) - (offN * vE)) / cross;
        double alongB = ((offE * uN) - (offN * uE)) / cross;
        return ((alongA > 0.0) && (alongB > 0.0)) ? (alongA, alongB) : null;
    }

    /// <summary>
    /// The two parties of a crossing mutual stop or head-on hold, each with its closing direction and its ETA to where the two
    /// closing tracks meet (<see cref="TrackMeetFt"/>). Only a pair the right-hand rule reads as converging
    /// (<see cref="RightHandHolder"/>: exactly one has the other on its right) shares that zone; a pair passing with each on the
    /// same side of the other, or closing near head-on, gets no ETA, and none when the tracks do not meet ahead of both.
    /// </summary>
    private static (PriorityParty A, PriorityParty B) MutualStopParties(AircraftState a, double dirA, AircraftState b, double dirB)
    {
        (double AFt, double BFt)? meet = (RightHandHolder(a, dirA, b, dirB) is not null) ? TrackMeetFt(a, dirA, b, dirB) : null;
        double? etaA = (meet is { } m) ? ZoneEtaSec(m.AFt) : null;
        double? etaB = (meet is { } n) ? ZoneEtaSec(n.BFt) : null;
        return (new PriorityParty(a, dirA, etaA), new PriorityParty(b, dirB, etaB));
    }

    /// <summary>
    /// The right-hand rule (ICAO Annex 2 3.2.2.7.1): the aircraft with the other on its right holds. Null for a pair closing within
    /// <see cref="HeadOnTieBreakDeg"/> of reciprocal, since ICAO's head-on rule ("each shall stop") names no single holder, and
    /// when both or neither see the other on the right.
    /// </summary>
    private static AircraftState? RightHandHolder(AircraftState a, double dirA, AircraftState b, double dirB)
    {
        if (HeadingDifference(dirA, dirB) >= (180.0 - HeadOnTieBreakDeg))
        {
            return null;
        }

        bool aSeesBOnItsRight = OnItsRight(a, dirA, b);
        return (aSeesBOnItsRight == OnItsRight(b, dirB, a)) ? null : (aSeesBOnItsRight ? a : b);
    }

    /// <summary>
    /// The same-edge head-on holder (<see cref="ResolveSameEdgeHeadOn"/>): the lead-chain relation first, then the order with each
    /// aircraft's closing direction (<see cref="ClosingDirectionDeg"/>) for the runway-rank vacater conditions, no shared zone, no
    /// pair-local keys (the two are nose to nose) and no follower key, so runway rank and the other global keys, then the callsign.
    /// </summary>
    internal static (AircraftState Holder, string Reason) SameEdgeHeadOnHolder(AircraftState a, AircraftState b)
    {
        PriorityCall call = SameEdgeHeadOnCall(a, b);
        return (call.Holder, call.Reason);
    }

    private static PriorityCall SameEdgeHeadOnCall(AircraftState a, AircraftState b) =>
        PriorityHolder(
            new PriorityParty(a, ClosingDirectionDeg(a), ZoneEtaSec: null),
            new PriorityParty(b, ClosingDirectionDeg(b), ZoneEtaSec: null),
            PriorityRules.SameEdgeHeadOn
        );

    /// <summary>
    /// The convergence holder (<see cref="ResolveConvergence"/>), the yielder: the lead-chain relation first (a follower never passes
    /// its own lead), then physics (<see cref="CannotStopHolder"/> — an aircraft that cannot stop short of the shared node goes and
    /// the other holds), then the order with the shared node as the zone, each aircraft's ETA to it from its distance
    /// (<paramref name="distAFt"/>, <paramref name="distBFt"/>) and its closing direction, and no follower key. When runway rank
    /// would decide for an aircraft in <see cref="CrossingRunwayPhase"/> whose way off the runway ends before
    /// <paramref name="sharedNodeId"/> (<see cref="NodePastTheFarBar"/>), the rank does not decide and the pair falls to the
    /// remaining keys; with no node given the rank decides.
    /// </summary>
    internal static (AircraftState Holder, string Reason) ConvergenceHolder(
        AircraftState a,
        double distAFt,
        AircraftState b,
        double distBFt,
        int? sharedNodeId
    )
    {
        if (LeadChainHolder(a, b) is { } leadChain)
        {
            return (leadChain.Holder, leadChain.Reason);
        }

        if (CannotStopHolder(a, distAFt, b, distBFt) is { } cannotStopHolder)
        {
            return (cannotStopHolder, CannotStopBeforeZoneReason);
        }

        var partyA = new PriorityParty(a, ClosingDirectionDeg(a), ZoneEtaSec(distAFt));
        var partyB = new PriorityParty(b, ClosingDirectionDeg(b), ZoneEtaSec(distBFt));
        PriorityCall call = PriorityHolder(partyA, partyB, PriorityRules.Convergence);
        AircraftState ranked = ReferenceEquals(call.Holder, a) ? b : a;
        if ((call.Reason == RunwayRankReason) && NodePastTheFarBar(ranked, sharedNodeId))
        {
            call = PriorityHolder(partyA, partyB, PriorityRules.Convergence with { RunwayRank = false });
        }

        return (call.Holder, call.Reason);
    }

    /// <summary>
    /// The physics relation, above every key and below the lead-chain relation: the aircraft that cannot stop short of the shared
    /// node (<see cref="CannotStopBeforeZone"/>) goes and the other holds, when exactly one cannot; null when both or neither cannot.
    /// </summary>
    private static AircraftState? CannotStopHolder(AircraftState a, double distAFt, AircraftState b, double distBFt)
    {
        bool cannotA = CannotStopBeforeZone(a, distAFt);
        bool cannotB = CannotStopBeforeZone(b, distBFt);
        return (cannotA == cannotB) ? null : (cannotA ? b : a);
    }

    /// <summary>
    /// Whether <paramref name="ac"/> is moving and its firm-braking stop distance from its ground speed (<c>v^2 / (2 * rate)</c>,
    /// speed in ft/s) exceeds its distance to the shared node itself: a stopped aircraft (at or below
    /// <see cref="HeldStationarySpeedKts"/>) can always hold.
    /// </summary>
    private static bool CannotStopBeforeZone(AircraftState ac, double distFt)
    {
        double groundSpeedKts = ac.GroundSpeed;
        if (groundSpeedKts <= HeldStationarySpeedKts)
        {
            return false;
        }

        double firmBrakingRate = CategoryPerformance.FirmBrakingRate(AircraftCategorization.Categorize(ac.AircraftType));
        double stopFt = (groundSpeedKts * (FtPerNm / 3600.0)) * (groundSpeedKts / firmBrakingRate) / 2.0;
        return stopFt > distFt;
    }

    /// <summary>
    /// Whether <paramref name="ranked"/> is in <see cref="CrossingRunwayPhase"/> and its driven route reaches the crossing's far
    /// bar (<see cref="CrossingRunwayPhase.TargetNodeId"/>) at an earlier segment than <paramref name="sharedNodeId"/>, or reaches
    /// the bar and never the node: the shared node then lies past its way off the runway. False with no node, and when the route
    /// does not reach the far bar or reaches the node first (or at the bar itself).
    /// </summary>
    private static bool NodePastTheFarBar(AircraftState ranked, int? sharedNodeId)
    {
        if (
            (sharedNodeId is not { } nodeId)
            || (ranked.Phases?.CurrentPhase is not CrossingRunwayPhase crossing)
            || (FollowingPhase.DrivenRouteOf(ranked) is not { } route)
        )
        {
            return false;
        }

        int farBarSegment = SegmentReaching(route, crossing.TargetNodeId);
        int nodeSegment = SegmentReaching(route, nodeId);
        return (farBarSegment >= 0) && ((nodeSegment < 0) || (farBarSegment < nodeSegment));
    }

    /// <summary>The first segment from the route's cursor on that ends at <paramref name="nodeId"/>, or -1.</summary>
    private static int SegmentReaching(TaxiRoute route, int nodeId) =>
        route.Segments.FindIndex(Math.Clamp(route.CurrentSegmentIndex, 0, route.Segments.Count), s => s.ToNodeId == nodeId);

    private const string RunwayRankReason = "runway rank";

    /// <summary>The reason of the shadow key: a live-traffic shadow cannot be held.</summary>
    private const string ShadowReason = "shadow";

    /// <summary>
    /// Whether a holder was chosen by a relation the released aircraft may not give up to it: a live-traffic shadow, runway rank, or
    /// an aircraft that cannot stop before the zone (<see cref="GoerFoulOutcomeOf"/> never swaps such a pair).
    /// </summary>
    private static bool IsHeldByRelation(string reason) => reason is ShadowReason or RunwayRankReason or CannotStopBeforeZoneReason;

    /// <summary>The reason of the physics relation: the other aircraft cannot stop before the shared zone.</summary>
    private const string CannotStopBeforeZoneReason = "cannot stop before the zone";

    /// <summary>
    /// The pusher tie-break by the order, after the relations <see cref="ChoosePushbackPairWinner"/> checks first: no shared zone
    /// and no right-hand rule between two tows, so the global keys and then the callsign.
    /// </summary>
    private static PriorityCall PushbackPairCall(AircraftState a, AircraftState b) =>
        PriorityHolder(
            new PriorityParty(a, Dir: null, ZoneEtaSec: null),
            new PriorityParty(b, Dir: null, ZoneEtaSec: null),
            PriorityRules.PushbackPair
        );

    /// <summary>
    /// The priority half of <see cref="WouldDeadlock"/>, unchanged by the order: the committed push off a stand
    /// (<see cref="PushbackPhase.HasRampPriority"/>) outranks a mover only when the mover is neither a live-traffic shadow, nor
    /// ranked on a runway (<see cref="RankOf"/>, a vacating aircraft whatever its path), nor crossing one
    /// (<see cref="CrossingRunwayPhase"/>): those are never held for a ramp push.
    /// </summary>
    internal static bool PusherOutranksMover(AircraftState pusher, AircraftState mover) => !NeverHeldForATow(mover) && IsCommittedPush(pusher);

    /// <summary>
    /// The carve-outs above any tow's priority: a live-traffic shadow, an aircraft ranked on a runway (<see cref="RankOf"/>) and
    /// one crossing a runway (<see cref="CrossingRunwayPhase"/>) are never held for a ramp tow.
    /// </summary>
    private static bool NeverHeldForATow(AircraftState mover) => mover.IsShadow || (RankOf(mover) != RunwayRank.Rest) || IsCrossingRunway(mover);

    private const string NeverHeldForATowReason = "never held for a tow";

    /// <summary>
    /// The movers that never yield to a tow, whatever the physics: a live-traffic shadow and an aircraft crossing a runway
    /// (<see cref="CrossingRunwayPhase"/>). A swept pair never writes a limit on either (<see cref="TugMoverHolder"/>,
    /// <see cref="HandsSweptPairBack"/>).
    /// </summary>
    private static bool NeverYieldsToATow(AircraftState mover) => mover.IsShadow || IsCrossingRunway(mover);

    /// <summary>
    /// Whether <paramref name="tug"/>'s move cannot stop short of a zone <paramref name="distFt"/> along its path at the towbar rate
    /// its zone hold brakes at: the least the hold may ask of it this pass (<see cref="TowbarBrakingFloorKts"/>) is above the towbar
    /// braking curve over that distance (<see cref="TugMoveBrakingLimitKts"/>). A tug at rest has a floor of 0 and can always hold.
    /// </summary>
    private static bool TugCannotStopBeforeZone(AircraftState tug, double distFt) => TowbarBrakingFloorKts(tug) > TugMoveBrakingLimitKts(tug, distFt);

    /// <summary>
    /// The holder of a tug move and a mover whose swept paths share a zone (<see cref="ResolveSweptTugPair"/>), each with how far
    /// along its path its last clear sample before the zone lies, where its hold would stop it: a mover that never yields to a tow
    /// (<see cref="NeverYieldsToATow"/>: a live-traffic shadow, a runway crosser) first, the tow holds whatever the physics; then the
    /// physics relation (the one that cannot stop by its last clear sample goes, when only one cannot: the tug judged at the towbar rate its
    /// zone hold brakes at, <see cref="TugCannotStopBeforeZone"/>, the taxier at its firm braking rate,
    /// <see cref="CannotStopBeforeZone"/>), then the carve-outs (<see cref="NeverHeldForATow"/>: the tow holds), then the order
    /// with the whole tow in place of the committed push, no zone ETA and no right-hand rule (<see cref="PriorityRules.TugMover"/>).
    /// </summary>
    internal static (AircraftState Holder, string Reason) TugMoverHolder(
        AircraftState tug,
        double tugLastClearFt,
        AircraftState taxier,
        double taxierLastClearFt
    )
    {
        if (NeverYieldsToATow(taxier))
        {
            return (tug, NeverHeldForATowReason);
        }

        bool tugCannotStop = TugCannotStopBeforeZone(tug, tugLastClearFt);
        if (tugCannotStop != CannotStopBeforeZone(taxier, taxierLastClearFt))
        {
            return (tugCannotStop ? taxier : tug, CannotStopBeforeZoneReason);
        }

        if (NeverHeldForATow(taxier))
        {
            return (tug, NeverHeldForATowReason);
        }

        PriorityCall call = PriorityHolder(
            new PriorityParty(tug, Dir: null, ZoneEtaSec: null),
            new PriorityParty(taxier, Dir: null, ZoneEtaSec: null),
            PriorityRules.TugMover
        );
        return (call.Holder, call.Reason);
    }
}
