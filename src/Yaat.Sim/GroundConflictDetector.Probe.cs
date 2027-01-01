using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim;

public static partial class GroundConflictDetector
{
    // 1: the one let go is judged when the other is stopped; 2: also when the other is only slowed; 4: no carried goer;
    // 8: a crosser past its near marking is judged too; 16: no stop carried at all; 32: an exempt FOLLOWG pair is judged at contact;
    // 64: a mover with no stop from a resting aircraft off its stand is judged; 128: a tow whose way leads clear takes no yield.
    public static int ProbeMode { get; set; } = int.TryParse(Environment.GetEnvironmentVariable("YAAT_PROBE_MODE"), out int mode) ? mode : 0;

    [ThreadStatic]
    private static List<(AircraftState Limited, double Kts)>? _pairStops;

    [ThreadStatic]
    internal static int ProbeJudged;

    [ThreadStatic]
    internal static int ProbeChanged;

    private static AircraftState? ResolvePairJudgingTheOneLetGo(PairView pair, AirportGroundLayout? layout, Action<string>? diagnosticLog)
    {
        var beforeA = GroundLimits.Of(pair.A.Ac);
        var beforeB = GroundLimits.Of(pair.B.Ac);
        int edgeMark = WaitEdgeCount;
        AircraftState? releasedPusher = ApplyPairResolution(pair, layout, diagnosticLog);
        if (LetGoOf(pair) is { } letGo)
        {
            bool stoppedIsA = ReferenceEquals(letGo.Stopped, pair.A.Ac);
            JudgeLetGo(letGo, pair.DistFt, stoppedIsA ? beforeA : beforeB, stoppedIsA ? beforeB : beforeA, edgeMark, diagnosticLog);
        }

        return releasedPusher;
    }

    private static (AircraftState Stopped, AircraftState Goer)? LetGoOf(PairView pair)
    {
        if (((ProbeMode & 64) != 0) && (pair.Kind != PairKind.Pushback) && (RestingAndGoer(pair) is { } resting))
        {
            return resting;
        }

        if (((ProbeMode & 3) == 0) || (pair.Kind == PairKind.Pushback) || (_pairStops is not { Count: > 0 } stops))
        {
            return null;
        }

        AircraftState a = pair.A.Ac;
        AircraftState b = pair.B.Ac;
        if (WasMutualStopJudged(a, b))
        {
            return null;
        }

        double? a0 = Least(stops, a);
        double? b0 = Least(stops, b);
        bool slowedCounts = (ProbeMode & 2) != 0;
        bool aHeld = (a0 is { } ak) && (slowedCounts || (ak <= 0.0));
        bool bHeld = (b0 is { } bk) && (slowedCounts || (bk <= 0.0));
        return (aHeld && !(b0 is <= 0.0) && (!bHeld || (a0 is <= 0.0))) ? (a, b)
            : (bHeld && !(a0 is <= 0.0)) ? (b, a)
            : null;
    }

    private static (AircraftState Stopped, AircraftState Goer)? RestingAndGoer(PairView pair)
    {
        bool aRests = pair.A.State == MovementState.Stationary;
        bool bRests = pair.B.State == MovementState.Stationary;
        if ((aRests == bRests) || (_pairStops is not { } stops) || WasMutualStopJudged(pair.A.Ac, pair.B.Ac))
        {
            return null;
        }

        (AircraftState rests, AircraftState goer) = aRests ? (pair.A.Ac, pair.B.Ac) : (pair.B.Ac, pair.A.Ac);
        return (IsOnATow(goer) || (Least(stops, goer) is <= 0.0)) ? null : (rests, goer);
    }

    private static void JudgeExemptPair(AircraftState a, AircraftState b, double distFt, Action<string>? diagnosticLog)
    {
        if (((ProbeMode & 32) == 0) || (_pairStops is null))
        {
            return;
        }

        StopExemptShort(a, b, distFt, diagnosticLog);
        StopExemptShort(b, a, distFt, diagnosticLog);
    }

    private static void StopExemptShort(AircraftState goer, AircraftState other, double distFt, Action<string>? diagnosticLog)
    {
        if (
            goer.IsShadow
            || IsOnATow(goer)
            || (Classify(goer).State == MovementState.Stationary)
            || (FirstFoulOnto(goer, KnownWayOf(goer), other) is not { } way)
            || LeadsClear(goer, way, other)
        )
        {
            return;
        }

        ProbeJudged++;
        var stop = new MutualStop(other, goer, "follow pair", "follow pair", distFt);
        double holdFt = GoerStopFt(stop, way);
        double limitKts = GoerStopKts(goer, holdFt);
        if (limitKts < goer.GroundSpeed + 5.0)
        {
            ProbeChanged++;
            diagnosticLog?.Invoke($"  [FollowFoul] {goer.Callsign} stops {holdFt:F1}ft ahead at {limitKts:F2}kt short of {other.Callsign}");
        }

        NoteGoerStop(goer, other, holdFt);
        ApplyHolderLimit(goer, (limitKts, OutlineStopReason, holdFt, StopClosure.None), other, distFt, EdgeKind.Hard);
    }

    private static bool TowLeadsClear(AircraftState tow, AircraftState other) =>
        ((ProbeMode & 128) != 0) && (FirstFoulOnto(tow, TowSweep(tow), other) is { } way) && LeadsClear(tow, way, other);

    private static double? Least(List<(AircraftState Limited, double Kts)> stops, AircraftState ac)
    {
        double? least = null;
        foreach ((AircraftState limited, double kts) in stops)
        {
            if (ReferenceEquals(limited, ac))
            {
                least = Math.Min(least ?? kts, kts);
            }
        }

        return least;
    }

    [ThreadStatic]
    internal static long ProbeTicks;

    private static void JudgeLetGo(
        (AircraftState Stopped, AircraftState Goer) letGo,
        double distFt,
        GroundLimits stoppedBefore,
        GroundLimits goerBefore,
        int edgeMark,
        Action<string>? diagnosticLog
    )
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        JudgeLetGoCore(letGo, distFt, stoppedBefore, goerBefore, edgeMark, diagnosticLog);
        ProbeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
    }

    private static void JudgeLetGoCore(
        (AircraftState Stopped, AircraftState Goer) letGo,
        double distFt,
        GroundLimits stoppedBefore,
        GroundLimits goerBefore,
        int edgeMark,
        Action<string>? diagnosticLog
    )
    {
        if (StandPresence.IsParkedOnStandForOthers(letGo.Stopped) || letGo.Goer.IsShadow)
        {
            return;
        }

        ProbeJudged++;
        var stop = new MutualStop(letGo.Stopped, letGo.Goer, "let go", "let-go hold", distFt);
        (GoerFoulOutcome Outcome, double HoldFt) verdict = GoerFoulOutcomeOf(stop);
        if (verdict.Outcome == GoerFoulOutcome.AsChosen)
        {
            return;
        }

        ProbeChanged++;
        diagnosticLog?.Invoke($"  [GoerFoul] {letGo.Goer.Callsign} let go by {letGo.Stopped.Callsign}'s stop: its way is not clear");
        if (verdict.Outcome == GoerFoulOutcome.Swap)
        {
            stoppedBefore.RestoreTo(letGo.Stopped);
            goerBefore.RestoreTo(letGo.Goer);
            DropWaitEdgesSince(letGo.Stopped, edgeMark);
            DropWaitEdgesSince(letGo.Goer, edgeMark);
            ApplyMutualStop(stop, verdict, diagnosticLog);
            letGo.Goer.Ground.AutoYieldTarget = letGo.Stopped.Callsign;
            return;
        }

        _mutualStopsJudged?.Add((stop.Holder, stop.Goer));
        StopGoerShort(stop, verdict.HoldFt, diagnosticLog);
    }

    internal static string ProbeWay(AircraftState mover, AircraftState other)
    {
        RemainingSweep? way = KnownWayOf(mover);
        if (way is not { Path.Count: > 0 } sweep)
        {
            return $"{mover.Callsign}: no way (state {Classify(mover).State})";
        }

        double least = double.MaxValue;
        double at = 0.0;
        foreach ((PushbackPose pose, double alongFt) in sweep.Path)
        {
            double ft = ClearanceFrom(other, mover, pose, sweep.TowedNoseFirst);
            if (ft < least)
            {
                least = ft;
                at = alongFt;
            }
        }

        double now = ClearanceFrom(other, mover, sweep.Path[0].Pose, sweep.TowedNoseFirst);
        GroundOutlineFoul? foul = FirstFoulOnto(mover, way, other)?.Foul;
        return FormattableString.Invariant(
            $"{mover.Callsign} way {sweep.Kind} {sweep.Path.Count} samples {sweep.RemainingFt:F0}ft: now {now:F2}ft, least {least:F2}ft at {at:F1}ft, foul sample {foul?.SampleIndex} along {foul?.CrossingAlongFt:F2}"
        );
    }
}
