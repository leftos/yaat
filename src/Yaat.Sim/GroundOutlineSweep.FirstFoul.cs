using Yaat.Sim.Data.Airport;

namespace Yaat.Sim;

/// <summary>
/// The queries that ask only where a path first fouls, or whether a run keeps clear of one pose: a tow's run has hundreds of
/// poses and most are out of every sample's reach, so those are passed over before any outline is measured.
/// </summary>
internal static partial class GroundOutlineSweep
{
    /// <summary>How many consecutive samples of a path share one reach circle.</summary>
    private const int ReachRunSamples = 16;

    /// <summary>
    /// Room added to a reach circle, feet: the circles are laid in one flat frame and the outlines measured in a frame on each
    /// obstacle pose, and the two put a point a few hundredths of a foot apart over a path this long.
    /// </summary>
    private const double ReachFrameSlackFt = 1.0;

    /// <summary>What one sample of a sweep came to: its clearance when it was measured, the least it and its chord came to, its foul.</summary>
    private readonly record struct SampleJudged(double? MeasuredFt, double LeastFt, GroundOutlineFoul? Foul);

    /// <summary>
    /// A stretch of a path, the samples from <paramref name="From"/> to before <paramref name="To"/>, within one circle; no sample
    /// of it, nor a chord into or out of it, can foul a pose whose reference point is <paramref name="RadiusFt"/> and the outlines'
    /// reach and floor or more from <paramref name="Centre"/>.
    /// </summary>
    private readonly record struct ReachRun(int From, int To, OutlinePoint Centre, double RadiusFt);

    /// <summary>
    /// Where <paramref name="mover"/>'s path first fouls any of <paramref name="obstaclePoses"/>: the foul
    /// <see cref="PathCrossPoses"/> finds, without its closest approach. A pose out of reach of every sample is not measured.
    /// </summary>
    /// <param name="mover">The swept side: its path, outline size, floor rule and frame.</param>
    /// <param name="obstaclePoses">The obstacle's poses, in order.</param>
    /// <param name="obstacleSize">The obstacle's outline size, the same at every pose.</param>
    /// <returns>The first foul, or null when the whole path keeps the floor.</returns>
    internal static GroundOutlineFoul? FirstFoul(PathCrossMover mover, IReadOnlyList<PushbackPose> obstaclePoses, GroundOutlineSize obstacleSize)
    {
        if (mover.Path.Count == 0)
        {
            return null;
        }

        var frame = new GroundOutlineFrame(mover.Path[0].Pose.Position);
        List<ReachRun> runs = ReachRuns(frame, mover.Path);
        double bufferFt = PairWingtipBufferFt(mover.Size.DesignGroup, obstacleSize.DesignGroup);
        double reachFt = mover.Size.ReachFt + obstacleSize.ReachFt + bufferFt;
        GroundOutlineFoul? first = null;
        foreach (PushbackPose pose in obstaclePoses)
        {
            OutlinePoint centre = frame.ToLocal(pose.Position);

            // Not "nearer than": a distance that is not a number is measured, and fouls as it does in PathCrossPoses.
            List<ReachRun> near = runs.FindAll(run => !((OutlinePoint.Distance(centre, run.Centre) - run.RadiusFt) >= reachFt));
            if (near.Count > 0)
            {
                first = FoulWithin(JudgeFor(mover, pose, obstacleSize), mover.Path, near, first?.SampleIndex ?? mover.Path.Count) ?? first;
            }
        }

        return first;
    }

    /// <summary>
    /// The path cut into runs of <see cref="ReachRunSamples"/>, each with its circle: about its samples' bounding box, widened by
    /// twice its longest chord, the one into it and the one out of it included, since a dip lies on a chord and is judged from both
    /// its ends.
    /// </summary>
    private static List<ReachRun> ReachRuns(GroundOutlineFrame frame, IReadOnlyList<(PushbackPose Pose, double AlongFt)> path)
    {
        var runs = new List<ReachRun>((path.Count / ReachRunSamples) + 1);
        var centres = new OutlinePoint[ReachRunSamples];
        for (int from = 0; from < path.Count; from += ReachRunSamples)
        {
            int to = Math.Min(from + ReachRunSamples, path.Count);
            double chordFt = 0.0;
            for (int i = from; i < to; i++)
            {
                centres[i - from] = frame.ToLocal(path[i].Pose.Position);
                chordFt = Math.Max(chordFt, path[i].AlongFt - path[Math.Max(0, i - 1)].AlongFt);
            }

            chordFt = Math.Max(chordFt, path[Math.Min(to, path.Count - 1)].AlongFt - path[to - 1].AlongFt);
            (OutlinePoint centre, double radiusFt) = BoundingCircle(centres, to - from);
            runs.Add(new ReachRun(from, to, centre, radiusFt + (2.0 * chordFt) + ReachFrameSlackFt));
        }

        return runs;
    }

    /// <summary>
    /// The first foul among the samples of <paramref name="runs"/> before <paramref name="limit"/>, and the chords that end at them.
    /// </summary>
    private static GroundOutlineFoul? FoulWithin(
        SweepJudge judge,
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> path,
        List<ReachRun> runs,
        int limit
    )
    {
        foreach (ReachRun run in runs)
        {
            double? previousFt = null;
            for (int i = run.From; i < Math.Min(run.To, limit); i++)
            {
                SampleJudged judged = JudgeSample(judge, path, i, previousFt);
                if (judged.Foul is { } foul)
                {
                    return foul;
                }

                previousFt = judged.MeasuredFt;
            }
        }

        return null;
    }

    /// <summary>
    /// Judges sample <paramref name="index"/> and the chord that ends at it: the sample's own foul first, else the dip on the chord.
    /// </summary>
    /// <param name="judge">The sweep's figures.</param>
    /// <param name="path">The swept path.</param>
    /// <param name="index">The sample's index.</param>
    /// <param name="previousFt">The clearance of the sample before it, feet; null when it was not measured.</param>
    private static SampleJudged JudgeSample(SweepJudge judge, IReadOnlyList<(PushbackPose Pose, double AlongFt)> path, int index, double? previousFt)
    {
        PushbackPose pose = path[index].Pose;
        double? measuredFt = (judge.LeastPossibleFt(pose) < judge.FloorFt) ? judge.ClearanceAt(pose) : null;

        // Not "clearance < floor": a clearance that is not a number counts as fouled, as it always has.
        if ((measuredFt is { } clearanceFt) && !(clearanceFt >= judge.FloorFt))
        {
            return new SampleJudged(measuredFt, clearanceFt, SampleFoul(judge, path, index, clearanceFt, previousFt));
        }

        (double LeastFt, GroundOutlineFoul? Foul)? dip = DipBefore(judge, path, index, previousFt, measuredFt);
        GroundOutlineFoul? between = (dip?.Foul is { } foul) ? foul with { SampleIndex = index } : null;
        return new SampleJudged(measuredFt, Math.Min(measuredFt ?? double.MaxValue, dip?.LeastFt ?? double.MaxValue), between);
    }

    /// <summary>
    /// Whether the outline of <paramref name="run"/>'s side, at every sample of its path, keeps the pair's floor and
    /// <paramref name="marginFt"/> more from an outline standing at <paramref name="stand"/>: the measure of
    /// <see cref="PathCrossPath"/>, against one pose.
    /// </summary>
    internal static bool RunKeepsClearOf(PathCrossSide run, PushbackPose stand, GroundOutlineSize standSize, double marginFt)
    {
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> path = run.Sweep.Path;
        var frame = new GroundOutlineFrame(stand.Position);
        OutlinePoint standCentre = frame.ToLocal(stand.Position);
        var standOutline = GroundOutline.At(standCentre, stand.NoseTrueDeg, standSize);
        double leastFt = AnchoredFloorFt(double.MaxValue, null, PairWingtipBufferFt(run.Size.DesignGroup, standSize.DesignGroup)) + marginFt;
        double reachFt = run.Size.ReachFt + standSize.ReachFt;
        foreach ((PushbackPose pose, _) in path)
        {
            OutlinePoint centre = frame.ToLocal(pose.Position);
            bool inReach = (OutlinePoint.Distance(centre, standCentre) - reachFt) < leastFt;

            // Not "clearance < floor": a clearance that is not a number counts as fouled, as it does in PathCrossPath.
            if (inReach && !(GroundOutline.Clearance(GroundOutline.At(centre, pose.NoseTrueDeg, run.Size), standOutline) >= leastFt))
            {
                return false;
            }
        }

        return true;
    }
}
