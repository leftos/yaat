using Yaat.Sim.Data.Airport;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim;

/// <summary>
/// Where a tow began and which way its first move went: the pose the row anchor of
/// <see cref="GroundOutlineSweep.FloorFt"/> slides the mover's outline from, and the direction it slides in. Set when a
/// tow is installed — off a stand or from wherever a new tug instruction finds the aircraft — and carried unchanged
/// through every later move of the same tow (continuations, a mid-push re-plan), so every move of it is judged against
/// the same row.
/// </summary>
/// <param name="TowStartPose">The aircraft's pose where the tow began.</param>
/// <param name="FirstKind">The tow's first move: a push slides the outline aft, a pull forward.</param>
public readonly record struct TugRowAnchor(PushbackPose TowStartPose, PushbackLegKind FirstKind)
{
    /// <summary>The anchor as its snapshot DTO.</summary>
    /// <returns>The DTO.</returns>
    public TugRowAnchorDto ToSnapshot() =>
        new()
        {
            Latitude = TowStartPose.Position.Lat,
            Longitude = TowStartPose.Position.Lon,
            NoseTrueDeg = TowStartPose.NoseTrueDeg,
            FirstKind = FirstKind,
        };

    /// <summary>The anchor a snapshot DTO carries.</summary>
    /// <param name="dto">The DTO.</param>
    /// <returns>The anchor.</returns>
    public static TugRowAnchor FromSnapshot(TugRowAnchorDto dto) =>
        new(new PushbackPose(new LatLon(dto.Latitude, dto.Longitude), dto.NoseTrueDeg), dto.FirstKind);
}

/// <summary>
/// The row clearances (<see cref="GroundOutlineSweep.RowClearanceFt"/>) measured so far, by row anchor and neighbour:
/// each is a pure function of the anchor, the two footprints and the neighbour's pose, so it is measured once and reused
/// for as long as those stay the same, and measured again when any of them changes. Never snapshotted — a restored
/// tow measures it again and gets the same figure.
/// </summary>
internal sealed class TugRowClearances
{
    private readonly record struct Measured(AircraftFootprint Mover, PushbackPose NeighbourPose, AircraftFootprint Neighbour, double? RowClearanceFt);

    private readonly Dictionary<(TugRowAnchor Anchor, string Neighbour), Measured> _measured = [];

    /// <summary>The row clearance against one neighbour, measured once for these inputs (<see cref="GroundOutlineSweep.RowClearanceFt"/>).</summary>
    /// <param name="anchor">Where the tow began and its first move's kind.</param>
    /// <param name="mover">The towed aircraft's dimensions.</param>
    /// <param name="neighbourCallsign">The neighbour's callsign, which keys it.</param>
    /// <param name="neighbourPose">Where the neighbour stands, with its nose.</param>
    /// <param name="neighbour">The neighbour's dimensions.</param>
    /// <returns>The row clearance, feet, or null when it does not count.</returns>
    internal double? RowClearanceFt(
        TugRowAnchor anchor,
        AircraftFootprint mover,
        string neighbourCallsign,
        PushbackPose neighbourPose,
        AircraftFootprint neighbour
    )
    {
        if (
            _measured.TryGetValue((anchor, neighbourCallsign), out Measured measured)
            && (measured.Mover == mover)
            && (measured.NeighbourPose == neighbourPose)
            && (measured.Neighbour == neighbour)
        )
        {
            return measured.RowClearanceFt;
        }

        double? rowFt = GroundOutlineSweep.RowClearanceFt(anchor, mover, neighbourPose, neighbour);
        _measured[(anchor, neighbourCallsign)] = new Measured(mover, neighbourPose, neighbour, rowFt);
        return rowFt;
    }

    /// <summary>Forgets every measurement.</summary>
    internal void Clear() => _measured.Clear();
}

/// <summary>Where a swept outline first falls through the clearance floor.</summary>
/// <param name="SampleIndex">
/// The index of the first fouled sample in the swept path; for a dip between two samples clear of the floor, the clear sample
/// that ends the chord.
/// </param>
/// <param name="AlongFt">
/// How far along the path that sample sits, feet; for a dip between two samples clear of the floor, the first point of
/// their split chord under the floor.
/// </param>
/// <param name="ClearanceFt">
/// The clearance at that sample, feet; for a dip between two samples clear of the floor, the least clearance along their
/// split chord.
/// </param>
/// <param name="CrossingAlongFt">How far along the path the clearance crosses the floor, interpolated between the last clear sample and it.</param>
internal readonly record struct GroundOutlineFoul(int SampleIndex, double AlongFt, double ClearanceFt, double CrossingAlongFt);

/// <summary>What sweeping a mover's outline along a path against one neighbour found.</summary>
/// <param name="StartClearanceFt">The clearance at the pose the floor is anchored to, feet.</param>
/// <param name="RowClearanceFt">
/// The row anchor's clearance (<see cref="GroundOutlineSweep.RowClearanceFt"/>), feet; null when it does not count.
/// </param>
/// <param name="FloorFt">The floor the sweep was judged against, feet.</param>
/// <param name="SampleCount">How many samples the path carried.</param>
/// <param name="ClosestFt">The closest the outlines came over the samples that were measured, feet; null when none was in reach.</param>
/// <param name="Foul">Where the clearance first fell through the floor, or null when the whole path clears it.</param>
internal readonly record struct GroundOutlineSweepResult(
    double StartClearanceFt,
    double? RowClearanceFt,
    double FloorFt,
    int SampleCount,
    double? ClosestFt,
    GroundOutlineFoul? Foul
);

/// <summary>
/// The floor rule an outline cross is judged by (<see cref="GroundOutlineSweep.PathCrossPoses"/>): anchored to where the
/// move began and to the tow's row, as the tug rules judge a move; or the pair's floor alone, as the taxier-past-tow rule does;
/// the inside-floor taxier release anchors to the taxier's live pose (YAAT-4243).
/// </summary>
internal readonly record struct PathCrossFloor
{
    private PathCrossFloor(PushbackPose? startPose, double? rowClearanceFt, bool isContact)
    {
        StartPose = startPose;
        RowClearanceFt = rowClearanceFt;
        IsContact = isContact;
    }

    /// <summary>The pose the floor is anchored to, its clearance worked out against each obstacle pose; null for the pair's floor alone.</summary>
    public PushbackPose? StartPose { get; }

    /// <summary>
    /// The row clearance the floor is also anchored to (<see cref="GroundOutlineSweep.RowClearanceFt"/>), feet; null when it
    /// does not count.
    /// </summary>
    public double? RowClearanceFt { get; }

    /// <summary>
    /// Whether the floor is contact alone (<see cref="GroundOutlineSweep.OutlineClearanceSlackFt"/>, the path prediction's noise
    /// margin): only outlines that come within it of touching foul, whatever the pair's buffer.
    /// </summary>
    public bool IsContact { get; }

    /// <summary>
    /// The pair's floor alone, unanchored: <see cref="GroundOutlineSweep.FloorFt"/> at the pair's buffer
    /// (<see cref="GroundOutlineSweep.PairWingtipBufferFt"/>), the taxier rule's floor.
    /// </summary>
    public static PathCrossFloor PairBuffer => default;

    /// <summary>
    /// Contact alone, unanchored: <see cref="GroundOutlineSweep.OutlineClearanceSlackFt"/>, so a path fouls where the two
    /// outlines come within the path prediction's noise of touching, and the mover stops before its outline can touch; the
    /// goer-foul rule's floor.
    /// </summary>
    public static PathCrossFloor Contact => new(startPose: null, rowClearanceFt: null, isContact: true);

    /// <summary>
    /// <see cref="GroundOutlineSweep.AnchoredFloorFt"/> from the clearance at <paramref name="startPose"/> and the row, worked
    /// out against each obstacle pose: the tug rules' floor.
    /// <para>The inside-floor taxier release (YAAT-4243) anchors deliberately to the taxier's live pose, bounded by the
    /// exit-the-floor rule that the path must reach the pair's floor within one mover length or wingspan.</para>
    /// </summary>
    /// <param name="startPose">The pose the move began at.</param>
    /// <param name="rowClearanceFt">The row clearance, feet, or null for a floor anchored to the start alone.</param>
    /// <returns>The floor rule.</returns>
    public static PathCrossFloor Anchored(PushbackPose startPose, double? rowClearanceFt) => new(startPose, rowClearanceFt, isContact: false);
}

/// <summary>The swept side of an outline cross (<see cref="GroundOutlineSweep.PathCrossPoses"/>).</summary>
/// <param name="Path">The poses to sweep, each with how far along the path it sits, feet.</param>
/// <param name="Size">The mover's outline size, with the tug's lead when it is being pulled.</param>
/// <param name="Floor">The floor rule.</param>
/// <param name="Frame">
/// The flat frame both outlines are built in; null for a frame centred on each obstacle pose, as
/// <see cref="GroundOutline.ClearanceBetween"/> centres its frame on its first aircraft.
/// </param>
internal readonly record struct PathCrossMover(
    IReadOnlyList<(PushbackPose Pose, double AlongFt)> Path,
    GroundOutlineSize Size,
    PathCrossFloor Floor,
    GroundOutlineFrame? Frame
);

/// <summary>One side of a path-against-path cross (<see cref="GroundOutlineSweep.PathCrossPath"/>).</summary>
/// <param name="Sweep">The side's remaining sweep; its <see cref="RemainingSweep.Path"/> is what is swept, at its own spacing.</param>
/// <param name="Size">The side's outline size, with the tug's lead when it is towed nose first.</param>
internal readonly record struct PathCrossSide(RemainingSweep Sweep, GroundOutlineSize Size);

/// <summary>
/// The first zone two paths share (<see cref="GroundOutlineSweep.PathCrossPath"/>): where it begins and ends along each, feet
/// along that side's path.
/// </summary>
/// <param name="EntryAFt">How far along the first side's path its first sample in the zone sits, feet.</param>
/// <param name="ExitAFt">How far along the first side's path its last sample in the zone sits, feet.</param>
/// <param name="EntryBFt">How far along the second side's path its first sample in the zone sits, feet.</param>
/// <param name="ExitBFt">How far along the second side's path its last sample in the zone sits, feet.</param>
internal readonly record struct PathCrossZone(double EntryAFt, double ExitAFt, double EntryBFt, double ExitBFt)
{
    /// <summary>
    /// How far along the first side's path its last sample before the zone sits (its last clear sample), feet; 0 when its first
    /// sample is already in the zone.
    /// </summary>
    public double LastClearAFt { get; init; }

    /// <summary>
    /// How far along the second side's path its last sample before the zone sits (its last clear sample), feet; 0 when its first
    /// sample is already in the zone.
    /// </summary>
    public double LastClearBFt { get; init; }
}

/// <summary>
/// Sweeps an aircraft's <see cref="GroundOutline"/> along a path against another's poses, and says where it first comes
/// closer than its floor allows (<see cref="PathCrossPoses"/>). One body for every ground outline rule: the tug planner
/// judges a candidate with it before the move is planned, <see cref="GroundConflictDetector"/> judges the tug move under
/// way and a push waiting on its stand with it, and the taxier rule judges a taxier's path against a tow's poses with it.
/// A rule that measured this any other way would accept a swing another then dead-stops mid-manoeuvre.
/// </summary>
internal static class GroundOutlineSweep
{
    /// <summary>
    /// Wingtip room left between two aircraft passing abeam, on top of the pair's half-wingspans
    /// (<see cref="GroundConflictDetector.RequiredLateralClearanceFt"/>): a detector-frame figure [J], the same for every
    /// pair whatever its design group. It is also the outline floor's buffer when either aircraft is ADG III-VI
    /// (<see cref="PairWingtipBufferFt"/>): AC 150/5300-13B Table 5-1's recommended minimum parking position clearance
    /// for ADG III to VI. 7110.65 has no taxiway-separation paragraph; its §3-1-1 NOTE, AIM 4-3-18.b and AIM 2-3-4.b.1
    /// ("being centered on the taxiway centerline does not guarantee wingtip clearance") put wingtip avoidance on the
    /// pilot. [J] marks a judgement call.
    /// </summary>
    public const double WingtipBufferFt = 25.0;

    /// <summary>
    /// The outline floor's buffer when both aircraft are ADG I or II: AC 150/5300-13B Table 5-1's 10 ft recommended
    /// minimum parking position clearance for ADG I and II.
    /// </summary>
    public const double SmallPairWingtipBufferFt = 10.0;

    /// <summary>
    /// The buffer the outline floor (<see cref="FloorFt"/>) of a pair is built on, feet: <see cref="SmallPairWingtipBufferFt"/>
    /// when both aircraft are ADG I or II, else <see cref="WingtipBufferFt"/> — AC 150/5300-13B Table 5-1 read by the pair's
    /// more demanding group.
    /// </summary>
    /// <param name="a">One aircraft's design group.</param>
    /// <param name="b">The other aircraft's design group.</param>
    /// <returns>The buffer, feet.</returns>
    internal static double PairWingtipBufferFt(AirplaneDesignGroup a, AirplaneDesignGroup b) =>
        ((a <= AirplaneDesignGroup.II) && (b <= AirplaneDesignGroup.II)) ? SmallPairWingtipBufferFt : WingtipBufferFt;

    /// <summary>
    /// Slack under the "no closer than the move started" floor of <see cref="GroundConflictDetector.TugMoveFoulsParkedAt"/>,
    /// feet: sampling and rounding noise between the live outline and the path's samples, not room. It is also the floor's
    /// own lower bound, so the floor never goes to zero or below and a mover whose outline already touches a neighbour's is
    /// held rather than released. The command-time refusal of a tug move that starts inside a neighbour reads contact by the
    /// same slack, and so does the goer-foul rule's contact floor (<see cref="PathCrossFloor.Contact"/>): a released goer stops
    /// before its outline can touch.
    /// </summary>
    public const double OutlineClearanceSlackFt = 0.5;

    /// <summary>
    /// The least row clearance the row anchor of <see cref="FloorFt"/> counts, feet [J]: about ICAO Annex 14's smallest
    /// stand clearance. Under it the floor stays where the move started, with no row anchor to relax it: OAK 26 → 27
    /// holding a B738 on each stand is the case it holds, their 6.5 ft row gap leaving the anchor null, so a
    /// <c>PUSH TE</c> or <c>PUSH TC</c> from 26 is judged by the floor the push started with.
    /// </summary>
    public const double RowAnchorMinFt = 10.0;

    /// <summary>
    /// How far a neighbour's nose may point from the mover's nose where the tow began for the row anchor of <see cref="FloorFt"/> to
    /// count it, degrees [J]: the same direction, not modulo 180, so a nose-to-tail neighbour is not in the row.
    /// </summary>
    public const double RowAnchorNoseToleranceDeg = 10.0;

    /// <summary>
    /// The step the row anchor slides the mover's outline in, feet [J]: the slide's least clearance is read within about
    /// this much travel of where it really is, which over a wingtip passing abeam moves it by well under the
    /// <see cref="OutlineClearanceSlackFt"/>.
    /// </summary>
    public const double RowSlideStepFt = 1.0;

    /// <summary>
    /// The clearance a sweep may not fall through, feet: the pair's buffer (<see cref="PairWingtipBufferFt"/>), or — for
    /// a neighbour the move already starts closer to than that, as the aircraft on the next stand usually is, or one in
    /// the mover's own row that its wingtips pass closer than that — the least of where it started and the row clearance,
    /// less <see cref="OutlineClearanceSlackFt"/>. Never below that slack, so contact is never passable. In full,
    /// <c>max(0.5, min(buffer, start, row) − 0.5)</c>, for every tug move, turning ones included: a swing closer than the
    /// row lets the wings pass still falls through it.
    ///
    /// <para>The row anchor (<see cref="RowClearanceFt"/>) is the least clearance the mover's outline, at the pose the
    /// tow started from (<see cref="TugRowAnchor"/>), keeps from the neighbour as it slides along its own nose axis in the
    /// tow's first move's direction only — aft for a push, forward for a pull — from 0 past the neighbour's abeam point
    /// by the two outlines' reaches, and is carried unchanged through every later move of the same tow. A stand staggered
    /// further back in a row of parallel stands starts further off than the row's wingtip gap, and a straight push
    /// past it passes it abeam at that gap and never closer; anchored to the start alone, that push was held at the
    /// stand forever. The anchor counts only a neighbour whose nose is within <see cref="RowAnchorNoseToleranceDeg"/> of
    /// the mover's nose where the tow began, in the same direction [J], and only a row clearance of at least
    /// <see cref="RowAnchorMinFt"/> [J]; otherwise the floor is anchored to the start alone. A neighbour on the push line
    /// overlaps the slide and keeps that floor. [J] marks a judgement call.</para>
    ///
    /// <para>The floor this works out to is 24.5 ft for an ADG III-VI pair (the E75Ls on adjacent SFO gates), off
    /// <see cref="WingtipBufferFt"/>'s 25 ft, and 9.5 ft for an ADG I/II pair, off <see cref="SmallPairWingtipBufferFt"/>'s
    /// 10 ft: AC 150/5300-13B Table 5-1's parking position clearance. Table 5-1 is the AC's recommended minimum for an
    /// aircraft entering or exiting a parking position (§5.6.2.2); holding the whole tug move to it, turning tows
    /// included, is the owner's ruling, not the AC's. A tow past a parked aircraft is walked, and AC 00-65A §11.9 puts the
    /// swing in the wing walkers' judgement before the move; that AC is not in the repo's references.</para>
    /// </summary>
    /// <param name="anchorClearanceFt">
    /// The clearance the floor is anchored to, feet: the clearance at the move's start, or the row clearance when the row
    /// anchor counts and is the smaller.
    /// </param>
    /// <param name="bufferFt">The pair's buffer (<see cref="PairWingtipBufferFt"/>), feet.</param>
    /// <returns>The floor, feet.</returns>
    internal static double FloorFt(double anchorClearanceFt, double bufferFt) =>
        Math.Max(OutlineClearanceSlackFt, Math.Min(bufferFt, anchorClearanceFt) - OutlineClearanceSlackFt);

    /// <summary>
    /// <see cref="FloorFt"/> anchored to the clearance where the move started and to the row clearance when it counts:
    /// the one floor <see cref="PathCrossPoses"/> and <see cref="TowStartFloorFt"/> both judge by.
    /// </summary>
    /// <param name="startClearanceFt">The clearance where the move started, feet.</param>
    /// <param name="rowClearanceFt">The row clearance (<see cref="RowClearanceFt"/>), feet, or null when it does not count.</param>
    /// <param name="bufferFt">The pair's buffer (<see cref="PairWingtipBufferFt"/>), feet.</param>
    /// <returns>The floor, feet.</returns>
    internal static double AnchoredFloorFt(double startClearanceFt, double? rowClearanceFt, double bufferFt) =>
        FloorFt(Math.Min(startClearanceFt, rowClearanceFt ?? double.MaxValue), bufferFt);

    /// <summary>
    /// Sweeps a mover's outline along its path against one or more obstacle poses: the one query every ground outline
    /// rule judges a path by. Each pose is judged by the floor rule the caller gives (<see cref="PathCrossFloor"/>): anchored
    /// to <see cref="PathCrossFloor.StartPose"/> — where the move began, not where it has got to — because a floor read off
    /// the live pose follows the mover down and ratchets it into contact a foot at a time, and to the row the tow began in
    /// (<see cref="AnchoredFloorFt"/>); or the pair's floor alone. A sample whose reference point is far enough away that no
    /// part of either outline can be under the floor is not measured. Between two samples clear of the floor that could
    /// straddle a dip under it, the chord is split down to <see cref="ChordRefineMinFt"/> (<see cref="ChordDip"/>), so a
    /// narrow dip is found wherever the samples fall.
    ///
    /// <para>The result is the fouling pose's at the earliest path index any pose fouls, the earlier pose in the list on a
    /// tie; when no pose fouls, the one that came closest, the earlier on a tie. Each pose after a foul is swept only up to
    /// that foul's index, which finds the same first foul a whole sweep would.</para>
    ///
    /// <para>The inside-floor taxier release anchors its sweep deliberately to the taxier's live pose, bounded by the
    /// exit-the-floor rule that the path must reach the pair's floor within one mover length or wingspan.</para>
    /// </summary>
    /// <param name="mover">The swept side: its path, outline size, floor rule and frame.</param>
    /// <param name="obstaclePoses">The obstacle's poses, in order; at least one.</param>
    /// <param name="obstacleSize">The obstacle's outline size, the same at every pose, with the tug's lead when it is towed nose first.</param>
    /// <returns>The floor, the closest approach, and where the path first falls through the floor.</returns>
    /// <exception cref="ArgumentException"><paramref name="obstaclePoses"/> is empty.</exception>
    internal static GroundOutlineSweepResult PathCrossPoses(
        PathCrossMover mover,
        IReadOnlyList<PushbackPose> obstaclePoses,
        GroundOutlineSize obstacleSize
    )
    {
        if (obstaclePoses.Count == 0)
        {
            throw new ArgumentException("An outline cross needs at least one obstacle pose", nameof(obstaclePoses));
        }

        int limit = mover.Path.Count;
        GroundOutlineSweepResult? fouled = null;
        GroundOutlineSweepResult? closest = null;
        foreach (PushbackPose obstaclePose in obstaclePoses)
        {
            GroundOutlineSweepResult swept = SweepPose(JudgeFor(mover, obstaclePose, obstacleSize), mover.Path, limit);
            if (swept.Foul is { } foul)
            {
                fouled = swept;
                limit = foul.SampleIndex;
            }
            else if ((fouled is null) && IsCloser(swept, closest))
            {
                closest = swept;
            }
        }

        return (fouled ?? closest)!.Value;
    }

    /// <summary>
    /// The first zone two paths share: where the outline of one side at a sample of its path comes under the pair's floor
    /// (<see cref="PathCrossFloor.PairBuffer"/>) of the other's outline at a sample of its path, each path sampled at its own
    /// spacing. The zone is the first run of consecutive samples of <paramref name="a"/> that foul any sample of
    /// <paramref name="b"/>, from its first such sample to its last; along <paramref name="b"/> it runs from the first to the last
    /// sample that fouls a sample of that run. Each side's reach circle (the circle about its samples, widened by its outline
    /// reach) is tested first, and a pair whose circles do not come within the floor is not measured. A clearance that is not a
    /// number counts as fouled, as it does in <see cref="PathCrossPoses"/>. Allocates nothing past its pooled buffers.
    /// </summary>
    /// <param name="a">The first side.</param>
    /// <param name="b">The second side.</param>
    /// <returns>The first shared zone, with each side's last clear sample before it, or null when the paths share none.</returns>
    /// <exception cref="ArgumentException">
    /// Either side's sweep has no path (a resting pose, a push waiting on its stand); the message names its
    /// <see cref="RemainingSweep.Kind"/>.
    /// </exception>
    internal static PathCrossZone? PathCrossPath(PathCrossSide a, PathCrossSide b)
    {
        ThrowIfNoPath(a, nameof(a));
        ThrowIfNoPath(b, nameof(b));
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> pathA = a.Sweep.Path;
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> pathB = b.Sweep.Path;

        var frame = new GroundOutlineFrame(pathA[0].Pose.Position);
        OutlinePoint[] centresA = LocalCentres(frame, pathA, ref _pathCrossCentresA);
        OutlinePoint[] centresB = LocalCentres(frame, pathB, ref _pathCrossCentresB);
        var scan = new PathCrossScan
        {
            A = a,
            B = b,
            CentresA = centresA,
            CentresB = centresB,
            OutlinesB = Outlines(centresB, pathB, b.Size),
            ReachFt = a.Size.ReachFt + b.Size.ReachFt,
            FloorFt = AnchoredFloorFt(double.MaxValue, null, PairWingtipBufferFt(a.Size.DesignGroup, b.Size.DesignGroup)),
        };
        if (!ReachCirclesMeet(scan) || (FirstSharedZone(scan) is not { } zone))
        {
            return null;
        }

        return zone with
        {
            LastClearAFt = LastClearBefore(pathA, zone.EntryAFt),
            LastClearBFt = LastClearBefore(pathB, zone.EntryBFt),
        };
    }

    /// <summary>
    /// How far along <paramref name="path"/> its last sample short of <paramref name="entryFt"/> sits, feet: the last clear sample
    /// before a zone that begins there; 0 when no sample lies short of it.
    /// </summary>
    private static double LastClearBefore(IReadOnlyList<(PushbackPose Pose, double AlongFt)> path, double entryFt)
    {
        double lastClearFt = 0.0;
        for (int i = 0; (i < path.Count) && (path[i].AlongFt < entryFt); i++)
        {
            lastClearFt = path[i].AlongFt;
        }

        return lastClearFt;
    }

    /// <summary>Throws when <paramref name="side"/>'s sweep has no path to cross, naming its kind.</summary>
    private static void ThrowIfNoPath(PathCrossSide side, string paramName)
    {
        if (side.Sweep.Path.Count == 0)
        {
            throw new ArgumentException($"A path cross needs a path; the {side.Sweep.Kind} sweep has none", paramName);
        }
    }

    /// <summary>The pooled reference points of the first side's samples (<see cref="PathCrossPath"/>), grown as needed.</summary>
    [ThreadStatic]
    private static OutlinePoint[]? _pathCrossCentresA;

    /// <summary>The pooled reference points of the second side's samples (<see cref="PathCrossPath"/>), grown as needed.</summary>
    [ThreadStatic]
    private static OutlinePoint[]? _pathCrossCentresB;

    /// <summary>The pooled outlines of the second side's samples (<see cref="PathCrossPath"/>), grown as needed.</summary>
    [ThreadStatic]
    private static GroundOutline[]? _pathCrossOutlinesB;

    /// <summary>A pooled buffer of at least <paramref name="count"/> items, grown (doubled) only when it is too small.</summary>
    private static T[] Pooled<T>(ref T[]? pool, int count)
    {
        if ((pool is null) || (pool.Length < count))
        {
            pool = new T[Math.Max(count, 2 * (pool?.Length ?? 0))];
        }

        return pool;
    }

    /// <summary>Each sample's reference point of <paramref name="path"/> in <paramref name="frame"/>, in a pooled buffer.</summary>
    private static OutlinePoint[] LocalCentres(
        GroundOutlineFrame frame,
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> path,
        ref OutlinePoint[]? pool
    )
    {
        OutlinePoint[] centres = Pooled(ref pool, path.Count);
        for (int i = 0; i < path.Count; i++)
        {
            centres[i] = frame.ToLocal(path[i].Pose.Position);
        }

        return centres;
    }

    /// <summary>Each sample's outline of <paramref name="path"/>, at <paramref name="centres"/>, in the pooled buffer.</summary>
    private static GroundOutline[] Outlines(OutlinePoint[] centres, IReadOnlyList<(PushbackPose Pose, double AlongFt)> path, GroundOutlineSize size)
    {
        GroundOutline[] outlines = Pooled(ref _pathCrossOutlinesB, path.Count);
        for (int i = 0; i < path.Count; i++)
        {
            outlines[i] = GroundOutline.At(centres[i], path[i].Pose.NoseTrueDeg, size);
        }

        return outlines;
    }

    /// <summary>
    /// The broad phase of <see cref="PathCrossPath"/>: whether the two sides' reach circles (each the circle about its
    /// samples' bounding box, widened by its outline's reach, here added for both) come within the floor.
    /// </summary>
    private static bool ReachCirclesMeet(PathCrossScan scan)
    {
        (OutlinePoint centreA, double radiusA) = BoundingCircle(scan.CentresA, scan.A.Sweep.Path.Count);
        (OutlinePoint centreB, double radiusB) = BoundingCircle(scan.CentresB, scan.B.Sweep.Path.Count);
        return (OutlinePoint.Distance(centreA, centreB) - radiusA - radiusB - scan.ReachFt) < scan.FloorFt;
    }

    /// <summary>The circle about the bounding box of the first <paramref name="count"/> points: its centre and radius, feet.</summary>
    private static (OutlinePoint Centre, double RadiusFt) BoundingCircle(OutlinePoint[] points, int count)
    {
        double minEast = double.MaxValue;
        double maxEast = double.MinValue;
        double minNorth = double.MaxValue;
        double maxNorth = double.MinValue;
        for (int i = 0; i < count; i++)
        {
            minEast = Math.Min(minEast, points[i].EastFt);
            maxEast = Math.Max(maxEast, points[i].EastFt);
            minNorth = Math.Min(minNorth, points[i].NorthFt);
            maxNorth = Math.Max(maxNorth, points[i].NorthFt);
        }

        var centre = new OutlinePoint((minEast + maxEast) / 2.0, (minNorth + maxNorth) / 2.0);
        double radiusFt = 0.0;
        for (int i = 0; i < count; i++)
        {
            radiusFt = Math.Max(radiusFt, OutlinePoint.Distance(centre, points[i]));
        }

        return (centre, radiusFt);
    }

    /// <summary>
    /// The narrow phase of <see cref="PathCrossPath"/>: walks the first side's samples in order for the first run that fouls the
    /// second side (<see cref="FoulsAlongB"/>), and the span of the second side's fouling samples over that run.
    /// </summary>
    private static PathCrossZone? FirstSharedZone(PathCrossScan scan)
    {
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> pathA = scan.A.Sweep.Path;
        PathCrossZone? zone = null;
        for (int i = 0; i < pathA.Count; i++)
        {
            if (FoulsAlongB(scan, i) is not { } span)
            {
                if (zone is not null)
                {
                    break;
                }

                continue;
            }

            zone = zone is { } open
                ? new PathCrossZone(open.EntryAFt, pathA[i].AlongFt, Math.Min(open.EntryBFt, span.EntryFt), Math.Max(open.ExitBFt, span.ExitFt))
                : new PathCrossZone(pathA[i].AlongFt, pathA[i].AlongFt, span.EntryFt, span.ExitFt);
        }

        return zone;
    }

    /// <summary>
    /// The span along the second side's path of its samples the first side's sample <paramref name="indexA"/> fouls, feet: the
    /// least and most distance along of those whose outline comes under the floor; null when none does. A sample whose
    /// reference point is too far off for either outline to come under the floor is not measured.
    /// </summary>
    private static (double EntryFt, double ExitFt)? FoulsAlongB(PathCrossScan scan, int indexA)
    {
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> pathB = scan.B.Sweep.Path;
        OutlinePoint centreA = scan.CentresA[indexA];
        var outlineA = GroundOutline.At(centreA, scan.A.Sweep.Path[indexA].Pose.NoseTrueDeg, scan.A.Size);
        double entryFt = double.MaxValue;
        double exitFt = double.MinValue;
        for (int j = 0; j < pathB.Count; j++)
        {
            bool inReach = (OutlinePoint.Distance(centreA, scan.CentresB[j]) - scan.ReachFt) < scan.FloorFt;

            // Not "clearance < floor": a clearance that is not a number counts as fouled, as it does in PathCrossPoses.
            if (inReach && !(GroundOutline.Clearance(outlineA, scan.OutlinesB[j]) >= scan.FloorFt))
            {
                entryFt = Math.Min(entryFt, pathB[j].AlongFt);
                exitFt = Math.Max(exitFt, pathB[j].AlongFt);
            }
        }

        return entryFt <= exitFt ? (entryFt, exitFt) : null;
    }

    /// <summary>The figures one <see cref="PathCrossPath"/> call judges every sample pair by.</summary>
    private readonly record struct PathCrossScan
    {
        /// <summary>The first side.</summary>
        public required PathCrossSide A { get; init; }

        /// <summary>The second side.</summary>
        public required PathCrossSide B { get; init; }

        /// <summary>The first side's samples' reference points in the frame (pooled; only the path's count is valid).</summary>
        public required OutlinePoint[] CentresA { get; init; }

        /// <summary>The second side's samples' reference points in the frame (pooled; only the path's count is valid).</summary>
        public required OutlinePoint[] CentresB { get; init; }

        /// <summary>The second side's samples' outlines in the frame (pooled; only the path's count is valid).</summary>
        public required GroundOutline[] OutlinesB { get; init; }

        /// <summary>The two outlines' reaches added, feet.</summary>
        public required double ReachFt { get; init; }

        /// <summary>The pair's floor (<see cref="PathCrossFloor.PairBuffer"/>), feet.</summary>
        public required double FloorFt { get; init; }
    }

    /// <summary>Whether a sweep that kept the floor came strictly closer than the closest so far, or is the first.</summary>
    private static bool IsCloser(GroundOutlineSweepResult swept, GroundOutlineSweepResult? closest) =>
        (closest is not { } best) || ((swept.ClosestFt ?? double.MaxValue) < (best.ClosestFt ?? double.MaxValue));

    /// <summary>
    /// The figures one obstacle pose is judged by: the frame (the mover's, or one on the pose), the obstacle's outline in
    /// it, the clearance the floor is anchored to and the floor.
    /// </summary>
    private static SweepJudge JudgeFor(PathCrossMover mover, PushbackPose obstaclePose, GroundOutlineSize obstacleSize)
    {
        GroundOutlineFrame frame = mover.Frame ?? new GroundOutlineFrame(obstaclePose.Position);
        OutlinePoint obstacleCentre = frame.ToLocal(obstaclePose.Position);
        var obstacleOutline = GroundOutline.At(obstacleCentre, obstaclePose.NoseTrueDeg, obstacleSize);
        double startFt = mover.Floor.StartPose is { } startPose ? ClearanceAt(startPose, frame, mover.Size, obstacleOutline) : double.MaxValue;
        double? rowFt = mover.Floor.RowClearanceFt;
        return new SweepJudge
        {
            Frame = frame,
            MoverSize = mover.Size,
            ObstacleCentre = obstacleCentre,
            ObstacleOutline = obstacleOutline,
            ReachFt = mover.Size.ReachFt + obstacleSize.ReachFt,
            MoverReachFt = mover.Size.ReachFt,
            FloorFt = mover.Floor.IsContact
                ? OutlineClearanceSlackFt
                : AnchoredFloorFt(startFt, rowFt, PairWingtipBufferFt(mover.Size.DesignGroup, obstacleSize.DesignGroup)),
            StartClearanceFt = startFt,
            RowClearanceFt = rowFt,
        };
    }

    /// <summary>
    /// Sweeps the first <paramref name="limit"/> samples of <paramref name="path"/> against one obstacle pose's figures:
    /// the first sample under the floor, or the first chord between two clear samples that dips under it, ends the sweep.
    /// </summary>
    /// <param name="judge">The pose's figures.</param>
    /// <param name="path">The poses to sweep, each with how far along the path it sits, feet.</param>
    /// <param name="limit">How many samples from the path's start to sweep.</param>
    /// <returns>What the sweep found; its sample count is the whole path's.</returns>
    private static GroundOutlineSweepResult SweepPose(SweepJudge judge, IReadOnlyList<(PushbackPose Pose, double AlongFt)> path, int limit)
    {
        double floorFt = judge.FloorFt;
        double closestFt = double.MaxValue;
        double? previousFt = null;
        for (int i = 0; i < limit; i++)
        {
            double? measuredFt = (judge.LeastPossibleFt(path[i].Pose) < floorFt) ? judge.ClearanceAt(path[i].Pose) : null;
            closestFt = Math.Min(closestFt, measuredFt ?? double.MaxValue);

            // Not "clearance < floor": a clearance that is not a number counts as fouled, as it always has.
            if ((measuredFt is { } clearanceFt) && !(clearanceFt >= floorFt))
            {
                return new GroundOutlineSweepResult(
                    judge.StartClearanceFt,
                    judge.RowClearanceFt,
                    floorFt,
                    path.Count,
                    closestFt,
                    SampleFoul(judge, path, i, clearanceFt, previousFt)
                );
            }

            (double LeastFt, GroundOutlineFoul? Foul)? dip = DipBefore(judge, path, i, previousFt, measuredFt);
            closestFt = Math.Min(closestFt, dip?.LeastFt ?? double.MaxValue);
            if (dip?.Foul is { } between)
            {
                return new GroundOutlineSweepResult(
                    judge.StartClearanceFt,
                    judge.RowClearanceFt,
                    floorFt,
                    path.Count,
                    closestFt,
                    between with
                    {
                        SampleIndex = i,
                    }
                );
            }

            previousFt = measuredFt;
        }

        double? measuredClosestFt = closestFt < double.MaxValue ? closestFt : null;
        return new GroundOutlineSweepResult(judge.StartClearanceFt, judge.RowClearanceFt, floorFt, path.Count, measuredClosestFt, null);
    }

    /// <summary>
    /// The floor a tow's first move is held to against one neighbour, feet: <see cref="FloorFt"/> anchored to the
    /// clearance where the tow began and to the row (<see cref="RowClearanceFt"/>), the figures <see cref="PathCrossPoses"/> works
    /// out for that move from the same anchor.
    /// </summary>
    /// <param name="rowAnchor">Where the tow began and its first move's kind.</param>
    /// <param name="mover">The towed aircraft's dimensions.</param>
    /// <param name="neighbourPose">Where the neighbour stands, with its nose.</param>
    /// <param name="neighbour">The neighbour's dimensions.</param>
    /// <returns>The floor, feet.</returns>
    internal static double TowStartFloorFt(TugRowAnchor rowAnchor, AircraftFootprint mover, PushbackPose neighbourPose, AircraftFootprint neighbour)
    {
        var frame = new GroundOutlineFrame(rowAnchor.TowStartPose.Position);
        var moverSize = GroundOutlineSize.Of(mover, towedNoseFirst: rowAnchor.FirstKind == PushbackLegKind.Pull);
        var neighbourSize = GroundOutlineSize.Of(neighbour, towedNoseFirst: false);
        var neighbourOutline = GroundOutline.At(frame.ToLocal(neighbourPose.Position), neighbourPose.NoseTrueDeg, neighbourSize);
        double startFt = ClearanceAt(rowAnchor.TowStartPose, frame, moverSize, neighbourOutline);
        double bufferFt = PairWingtipBufferFt(moverSize.DesignGroup, neighbourSize.DesignGroup);
        return AnchoredFloorFt(startFt, RowClearanceFt(rowAnchor, mover, neighbourPose, neighbour), bufferFt);
    }

    /// <summary>
    /// The row anchor's clearance, feet (<see cref="FloorFt"/>): the least clearance the mover's outline — no tug lead —
    /// keeps from the neighbour's as it slides from <see cref="TugRowAnchor.TowStartPose"/> along its own nose axis, aft
    /// for a tow whose first move is a push and forward for a pull, in steps of <see cref="RowSlideStepFt"/>, as far as
    /// the neighbour's abeam point along that axis plus the two outlines' reaches, so a neighbour staggered however far
    /// back is measured where the wings pass. A step whose reference point is too far off to come closer than the least
    /// clearance found so far is not measured. Null when it does not count: the neighbour's nose is more than
    /// <see cref="RowAnchorNoseToleranceDeg"/> off the mover's, or the slide comes closer than
    /// <see cref="RowAnchorMinFt"/> — as it does for a neighbour on the push line, which it overlaps. Measured in a frame
    /// on the tow's start, so the figure depends on its inputs alone and the same inputs always give the same figure
    /// (<see cref="TugRowClearances"/>).
    /// </summary>
    /// <param name="anchor">Where the tow began and its first move's kind.</param>
    /// <param name="mover">The towed aircraft's dimensions.</param>
    /// <param name="neighbourPose">Where the neighbour stands, with its nose.</param>
    /// <param name="neighbour">The neighbour's dimensions.</param>
    /// <returns>The row clearance, feet, or null when it does not count.</returns>
    internal static double? RowClearanceFt(TugRowAnchor anchor, AircraftFootprint mover, PushbackPose neighbourPose, AircraftFootprint neighbour)
    {
        PushbackPose start = anchor.TowStartPose;
        if (new TrueHeading(start.NoseTrueDeg).AbsAngleTo(new TrueHeading(neighbourPose.NoseTrueDeg)) > RowAnchorNoseToleranceDeg)
        {
            return null;
        }

        var frame = new GroundOutlineFrame(start.Position);
        var moverSize = GroundOutlineSize.Of(mover, towedNoseFirst: false);
        var neighbourSize = GroundOutlineSize.Of(neighbour, towedNoseFirst: false);
        OutlinePoint neighbourCentre = frame.ToLocal(neighbourPose.Position);
        var neighbourOutline = GroundOutline.At(neighbourCentre, neighbourPose.NoseTrueDeg, neighbourSize);
        double slideRad = (anchor.FirstKind == PushbackLegKind.Push ? start.NoseTrueDeg + 180.0 : start.NoseTrueDeg) * Math.PI / 180.0;
        var slideStep = new OutlinePoint(Math.Sin(slideRad), Math.Cos(slideRad));
        OutlinePoint origin = frame.ToLocal(start.Position);
        OutlinePoint toNeighbour = neighbourCentre - origin;
        double abeamFt = Math.Max(0.0, (toNeighbour.EastFt * slideStep.EastFt) + (toNeighbour.NorthFt * slideStep.NorthFt));
        double reachFt = moverSize.ReachFt + neighbourSize.ReachFt;
        double slideFt = abeamFt + reachFt;
        int steps = (int)Math.Ceiling(slideFt / RowSlideStepFt);
        double leastFt = double.MaxValue;
        for (int i = 0; i <= steps; i++)
        {
            OutlinePoint centre = origin + (Math.Min(i * RowSlideStepFt, slideFt) * slideStep);
            if ((OutlinePoint.Distance(centre, neighbourCentre) - reachFt) >= leastFt)
            {
                continue;
            }

            leastFt = Math.Min(leastFt, GroundOutline.Clearance(GroundOutline.At(centre, start.NoseTrueDeg, moverSize), neighbourOutline));
            if (leastFt < RowAnchorMinFt)
            {
                return null;
            }
        }

        return leastFt;
    }

    /// <summary>The mover's outline clearance from the neighbour at one sample of its path, feet.</summary>
    /// <param name="pose">The sample's pose.</param>
    /// <param name="frame">The flat frame the outlines are built in.</param>
    /// <param name="moverSize">The mover's outline size.</param>
    /// <param name="obstacleOutline">The neighbour's outline, in the same frame.</param>
    /// <returns>The clearance, feet.</returns>
    private static double ClearanceAt(PushbackPose pose, GroundOutlineFrame frame, GroundOutlineSize moverSize, GroundOutline obstacleOutline) =>
        GroundOutline.Clearance(GroundOutline.At(frame.ToLocal(pose.Position), pose.NoseTrueDeg, moverSize), obstacleOutline);

    /// <summary>
    /// The shortest chord between two samples <see cref="PathCrossPoses"/> still splits when its ends could straddle a dip under
    /// the floor, feet: the sweep reads the least clearance along the chord to within about this much travel, so where it
    /// finds a narrow dip does not hang on where the samples fall (YAAT-3906). The planner and the conflict detector lay
    /// their samples on different grids, and a dip one grid steps over the other may land on.
    /// </summary>
    internal const double ChordRefineMinFt = 0.1;

    /// <summary>The figures one obstacle pose's sweep (<see cref="SweepPose"/>) judges every sample by.</summary>
    private readonly record struct SweepJudge
    {
        /// <summary>The flat frame both outlines are built in.</summary>
        public required GroundOutlineFrame Frame { get; init; }

        /// <summary>The mover's outline size.</summary>
        public required GroundOutlineSize MoverSize { get; init; }

        /// <summary>Where the neighbour stands, in the frame.</summary>
        public required OutlinePoint ObstacleCentre { get; init; }

        /// <summary>The neighbour's outline, in the frame.</summary>
        public required GroundOutline ObstacleOutline { get; init; }

        /// <summary>The two outlines' reaches added, feet.</summary>
        public required double ReachFt { get; init; }

        /// <summary>The mover's outline reach, feet: how far a turn of the nose can swing a point of its outline per radian.</summary>
        public required double MoverReachFt { get; init; }

        /// <summary>The floor, feet.</summary>
        public required double FloorFt { get; init; }

        /// <summary>The clearance at the pose the floor is anchored to, feet; <see cref="double.MaxValue"/> for the pair's floor alone.</summary>
        public required double StartClearanceFt { get; init; }

        /// <summary>The row clearance the floor is anchored to, feet; null when it does not count.</summary>
        public required double? RowClearanceFt { get; init; }

        /// <summary>The mover's clearance from the neighbour at a pose, feet.</summary>
        public double ClearanceAt(PushbackPose pose) => GroundOutlineSweep.ClearanceAt(pose, Frame, MoverSize, ObstacleOutline);

        /// <summary>The least clearance the outlines could have at a pose, feet: the reference points' distance less both reaches.</summary>
        public double LeastPossibleFt(PushbackPose pose) => OutlinePoint.Distance(Frame.ToLocal(pose.Position), ObstacleCentre) - ReachFt;
    }

    /// <summary>A pose on a chord with how far along the path it sits and its clearance, feet.</summary>
    private readonly record struct ChordPoint(PushbackPose Pose, double AlongFt, double ClearanceFt);

    /// <summary>
    /// Where sample <paramref name="index"/>, under the floor, fouls the neighbour: its along-distance and clearance, and the floor
    /// crossing interpolated from the sample before it (the sample itself at the path's start).
    /// </summary>
    /// <param name="judge">The sweep's figures.</param>
    /// <param name="path">The swept path.</param>
    /// <param name="index">The fouled sample's index.</param>
    /// <param name="clearanceFt">The fouled sample's clearance, feet.</param>
    /// <param name="previousFt">The sample before it's clearance as the sweep measured it, feet; null when it was not measured.</param>
    /// <returns>The foul.</returns>
    private static GroundOutlineFoul SampleFoul(
        SweepJudge judge,
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> path,
        int index,
        double clearanceFt,
        double? previousFt
    )
    {
        (PushbackPose Pose, double AlongFt) previous = path[Math.Max(0, index - 1)];
        double previousClearanceFt = index == 0 ? clearanceFt : previousFt ?? judge.ClearanceAt(previous.Pose);
        double crossingFt = FloorCrossingAlongFt(judge.FloorFt, (previous.AlongFt, previousClearanceFt), (path[index].AlongFt, clearanceFt));
        return new GroundOutlineFoul(index, path[index].AlongFt, clearanceFt, crossingFt);
    }

    /// <summary>
    /// The dip on the chord that ends at clear sample <paramref name="index"/> (<see cref="ChordDip"/>), handing it both ends'
    /// clearances as the sweep measured them; null at the path's start or when the chord cannot straddle a dip.
    /// </summary>
    private static (double LeastFt, GroundOutlineFoul? Foul)? DipBefore(
        SweepJudge judge,
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> path,
        int index,
        double? previousFt,
        double? measuredFt
    ) =>
        index > 0
            ? ChordDip(judge, (path[index - 1].Pose, path[index - 1].AlongFt, previousFt), (path[index].Pose, path[index].AlongFt, measuredFt), index)
            : null;

    /// <summary>
    /// The least clearance between two consecutive samples, and where the chord between them first falls through the floor,
    /// when the two could straddle a dip under it: either end is within the chord's swing (<see cref="ChordSwingFt"/>) of the floor.
    /// The chord is split in halves down to <see cref="ChordRefineMinFt"/>, each half split again only while its ends could straddle a dip.
    /// Null when the ends cannot straddle one; the foul is null when the split chord stays clear of the floor.
    /// </summary>
    /// <param name="judge">The sweep's figures.</param>
    /// <param name="from">The chord's start sample, clear of the floor, with its clearance when the sweep measured it.</param>
    /// <param name="to">The chord's end sample, clear of the floor, with its clearance when the sweep measured it.</param>
    /// <param name="toIndex">The end sample's index in the path, for the error a non-finite along-distance raises.</param>
    /// <returns>The chord's least clearance and its foul (sample index 0, for the caller to set), or null.</returns>
    /// <exception cref="InvalidOperationException">Either sample's along-distance is not finite, which no split can halve.</exception>
    private static (double LeastFt, GroundOutlineFoul? Foul)? ChordDip(
        SweepJudge judge,
        (PushbackPose Pose, double AlongFt, double? ClearanceFt) from,
        (PushbackPose Pose, double AlongFt, double? ClearanceFt) to,
        int toIndex
    )
    {
        if (!double.IsFinite(from.AlongFt) || !double.IsFinite(to.AlongFt))
        {
            int index = double.IsFinite(to.AlongFt) ? toIndex - 1 : toIndex;
            double value = double.IsFinite(to.AlongFt) ? from.AlongFt : to.AlongFt;
            throw new InvalidOperationException($"Outline sweep: sample {index} sits {value} ft along the path, which the chord split cannot halve");
        }

        double lengthFt = to.AlongFt - from.AlongFt;
        if ((Math.Min(judge.LeastPossibleFt(from.Pose), judge.LeastPossibleFt(to.Pose)) - lengthFt) >= judge.FloorFt)
        {
            return null;
        }

        var start = new ChordPoint(from.Pose, from.AlongFt, from.ClearanceFt ?? judge.ClearanceAt(from.Pose));
        var end = new ChordPoint(to.Pose, to.AlongFt, to.ClearanceFt ?? judge.ClearanceAt(to.Pose));
        if (!CouldStraddle(judge, start, end))
        {
            return null;
        }

        List<ChordPoint> points = [start];
        SplitChord(judge, start, end, points);
        points.Add(end);
        ChordPoint least = points.MinBy(p => p.ClearanceFt);
        // Not "clearance < floor": a clearance that is not a number counts as fouled, as it does at a sample.
        int under = points.FindIndex(p => !(p.ClearanceFt >= judge.FloorFt));
        if (under < 0)
        {
            return (least.ClearanceFt, null);
        }

        ChordPoint before = points[Math.Max(0, under - 1)];
        ChordPoint first = points[under];
        double crossingFt = FloorCrossingAlongFt(judge.FloorFt, (before.AlongFt, before.ClearanceFt), (first.AlongFt, first.ClearanceFt));
        return (least.ClearanceFt, new GroundOutlineFoul(0, first.AlongFt, least.ClearanceFt, crossingFt));
    }

    /// <summary>
    /// Whether a dip under the floor could lie between two chord points: either is within <see cref="ChordSwingFt"/> of it,
    /// the most any point of the mover's outline moves between them.
    /// </summary>
    private static bool CouldStraddle(SweepJudge judge, ChordPoint from, ChordPoint to) =>
        !((Math.Min(from.ClearanceFt, to.ClearanceFt) - ChordSwingFt(judge, from, to)) >= judge.FloorFt);

    /// <summary>
    /// The most any point of the mover's outline moves between two chord points, feet, and so the most the clearance can
    /// change between them: the chord's length for the reference point, plus the mover's reach times the nose's turn in
    /// radians for a point swung round it. A straight chord moves its outline by its length alone.
    /// </summary>
    private static double ChordSwingFt(SweepJudge judge, ChordPoint from, ChordPoint to)
    {
        double turnDeg = new TrueHeading(from.Pose.NoseTrueDeg).SignedAngleTo(new TrueHeading(to.Pose.NoseTrueDeg));
        return (to.AlongFt - from.AlongFt) + (judge.MoverReachFt * Math.Abs(turnDeg) * (Math.PI / 180.0));
    }

    /// <summary>
    /// Splits the chord from <paramref name="from"/> to <paramref name="to"/> at its middle, in order, appending the
    /// points strictly between the two to <paramref name="points"/>: each half is split again while its ends could
    /// straddle a dip (<see cref="CouldStraddle"/>) and it is longer than <see cref="ChordRefineMinFt"/>. The middle pose
    /// lies on the chord, its nose turned half the chord's turn.
    /// </summary>
    private static void SplitChord(SweepJudge judge, ChordPoint from, ChordPoint to, List<ChordPoint> points)
    {
        if ((to.AlongFt - from.AlongFt) <= ChordRefineMinFt)
        {
            return;
        }

        var position = new LatLon((from.Pose.Position.Lat + to.Pose.Position.Lat) / 2.0, (from.Pose.Position.Lon + to.Pose.Position.Lon) / 2.0);
        double turnDeg = new TrueHeading(from.Pose.NoseTrueDeg).SignedAngleTo(new TrueHeading(to.Pose.NoseTrueDeg));
        var pose = new PushbackPose(position, from.Pose.NoseTrueDeg + (turnDeg / 2.0));
        var middle = new ChordPoint(pose, (from.AlongFt + to.AlongFt) / 2.0, judge.ClearanceAt(pose));
        if (CouldStraddle(judge, from, middle))
        {
            SplitChord(judge, from, middle, points);
        }

        points.Add(middle);
        if (CouldStraddle(judge, middle, to))
        {
            SplitChord(judge, middle, to, points);
        }
    }

    /// <summary>
    /// How far along the path the clearance falls through <paramref name="floorFt"/> between the last sample that was
    /// clear of it (<paramref name="from"/>) and the first that is under it (<paramref name="to"/>), feet: the two
    /// samples' along-distances interpolated at the crossing.
    ///
    /// <para>The samples are a few feet apart and the simulation is redone every couple of feet of travel, so the along
    /// distance of the first fouled <em>sample</em> steps down in jumps of the sample spacing and back up whenever the
    /// grid moves. The braking limit is read off that distance, so those jumps would land in the tug's speed. The
    /// crossing point is a property of the path, not of the grid it was sampled on, and moves smoothly as the mover
    /// closes.</para>
    ///
    /// <para><paramref name="to"/>'s own along-distance is the answer when the clearance does not fall between the two
    /// — the live pose itself already fouling the neighbour, which is <c>from</c> and <c>to</c> at once.</para>
    /// </summary>
    /// <param name="floorFt">The floor the clearance falls through, feet.</param>
    /// <param name="from">The last clear sample's along-distance and clearance, feet.</param>
    /// <param name="to">The first fouled sample's along-distance and clearance, feet.</param>
    /// <returns>How far along the path the crossing sits, feet.</returns>
    private static double FloorCrossingAlongFt(double floorFt, (double AlongFt, double ClearanceFt) from, (double AlongFt, double ClearanceFt) to)
    {
        if ((from.ClearanceFt <= to.ClearanceFt) || (from.ClearanceFt < floorFt))
        {
            return to.AlongFt;
        }

        double fraction = (from.ClearanceFt - floorFt) / (from.ClearanceFt - to.ClearanceFt);
        return from.AlongFt + (fraction * (to.AlongFt - from.AlongFt));
    }
}
