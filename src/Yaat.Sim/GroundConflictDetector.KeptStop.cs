using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;

namespace Yaat.Sim;

/// <summary>
/// A goer's stop stands until its way past the other aircraft is clear. The rules that judge a pair look at the direction each
/// moves in, so a goer turning past the one it holds stops counting as closing on it while its wing or tail has still to swing
/// by: let go there, it would sweep the other. The pass then judges the pair as the mutual stop it still is.
/// </summary>
public static partial class GroundConflictDetector
{
    /// <summary>The reason a stop kept past its pair's own rules is logged with.</summary>
    private const string KeptStopReason = "goer stop kept";

    /// <summary>
    /// The pairs the pass in flight judged a mutual stop for (<see cref="ApplyMutualStop"/>). Opened and dropped with
    /// <see cref="_goerStops"/>.
    /// </summary>
    [ThreadStatic]
    private static List<(AircraftState A, AircraftState B)>? _mutualStopsJudged;

    /// <summary>
    /// Runs the handler of the pair's kind (<see cref="ApplyPairResolution"/>) and, when one of the two carries a stop for the other
    /// (<see cref="CarriedGoerOf"/>) that the handler judged no mutual stop for, puts that mutual stop in the place of what the
    /// handler wrote, unless the goer's way is clear now (<see cref="GoerFoulOutcomeOf"/>). Returns the pusher the handler
    /// released, if any.
    /// </summary>
    private static AircraftState? ResolvePairKeepingStop(PairView pair, AirportGroundLayout? layout, Action<string>? diagnosticLog)
    {
        _pairStops?.Clear();
        if (((ProbeMode & 4) != 0) || (CarriedGoerOf(pair) is not { } kept))
        {
            return ResolvePairJudgingTheOneLetGo(pair, layout, diagnosticLog);
        }

        var goerBefore = GroundLimits.Of(kept.Goer);
        var otherBefore = GroundLimits.Of(kept.Other);
        int edgeMark = WaitEdgeCount;
        AircraftState? releasedPusher = ApplyPairResolution(pair, layout, diagnosticLog);
        if (WasMutualStopJudged(kept.Goer, kept.Other))
        {
            return releasedPusher;
        }

        var stop = new MutualStop(kept.Other, kept.Goer, KeptStopReason, KeptStopReason, pair.DistFt);
        (GoerFoulOutcome Outcome, double HoldFt) verdict = GoerFoulOutcomeOf(stop);
        if (verdict.Outcome == GoerFoulOutcome.AsChosen)
        {
            if (LetGoOf(pair) is { } other && !ReferenceEquals(other.Goer, kept.Goer))
            {
                JudgeLetGo(other, pair.DistFt, goerBefore, otherBefore, edgeMark, diagnosticLog);
            }

            return releasedPusher;
        }

        diagnosticLog?.Invoke($"  [GoerFoul] {kept.Goer.Callsign} keeps its stop for {kept.Other.Callsign}: its way is not clear");
        goerBefore.RestoreTo(kept.Goer);
        otherBefore.RestoreTo(kept.Other);
        DropWaitEdgesSince(kept.Goer, edgeMark);
        DropWaitEdgesSince(kept.Other, edgeMark);
        ApplyMutualStop(stop, verdict, diagnosticLog);
        if (verdict.Outcome == GoerFoulOutcome.Swap)
        {
            // Held where it stands while the other goes: its way is not clear until the other is out of it.
            NoteGoerStop(kept.Goer, kept.Other, stopFt: 0.0);
        }

        return releasedPusher;
    }

    /// <summary>
    /// The aircraft of <paramref name="pair"/> that carries a stop for the other from the last pass
    /// (<see cref="AircraftGroundOps.GoerStopsLastPass"/>), with that other; null when neither does, for a push, which its own rules
    /// judge by both swept paths, and when the other has parked on its stand, which the rules for a parked neighbour judge.
    /// </summary>
    private static (AircraftState Goer, AircraftState Other)? CarriedGoerOf(PairView pair)
    {
        if (pair.Kind == PairKind.Pushback)
        {
            return null;
        }

        return CarriesStopFor(pair.A.Ac, pair.B.Ac) ? (pair.A.Ac, pair.B.Ac)
            : CarriesStopFor(pair.B.Ac, pair.A.Ac) ? (pair.B.Ac, pair.A.Ac)
            : null;
    }

    private static bool CarriesStopFor(AircraftState goer, AircraftState other) =>
        (goer.Ground.GoerStopsLastPass is { } stops)
        && stops.Any(stop => string.Equals(stop.Other, other.Callsign, StringComparison.Ordinal))
        && !StandPresence.IsParkedOnStandForOthers(other);

    private static bool WasMutualStopJudged(AircraftState a, AircraftState b) =>
        _mutualStopsJudged?.Exists(pair =>
            (ReferenceEquals(pair.A, a) && ReferenceEquals(pair.B, b)) || (ReferenceEquals(pair.A, b) && ReferenceEquals(pair.B, a))
        ) == true;
}
