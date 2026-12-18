namespace Yaat.Sim.Data.Airport;

/// <summary>
/// The angled push a bare <c>PUSH</c> tries when every other way of planning it was refused
/// (<see cref="TugPlanBuilder.TryAngledPush"/>).
/// </summary>
internal sealed partial class TugPlanBuilder
{
    /// <summary>
    /// The angles an angled push is tried at, smallest first, degrees off the stand's push heading; the owner's rule is the
    /// smallest in 2° steps up to 8°.
    /// </summary>
    private static readonly double[] AngledPushStepsDeg = [2.0, 4.0, 6.0, 8.0];

    /// <summary>
    /// The nose turn of the angled push the plan was kept on, degrees, positive clockwise; null when it was kept on any other
    /// way (<see cref="TugPlan.AngledPushDeg"/>).
    /// </summary>
    private double? _angledPushDeg;

    /// <summary>
    /// For a bare push whose every other way was refused (<see cref="TryPlanAround"/>), and only once the aircraft at their
    /// stands are judged at the floor the other ways were judged at last (<see cref="TightPass"/>): the push angled from the
    /// stand away from the aircraft at its stand the straight back passes closest, the smallest of
    /// <see cref="AngledPushStepsDeg"/> whose end lets the taxi out clear (the first turn the navigator flies toward the usual
    /// taxi out keeps clear of every aircraft at its stand), else the smallest that keeps every rule with the taxi
    /// out noted as blocked (<see cref="TaxiOutChoice"/>). False, planning nothing, when none keeps every rule.
    /// </summary>
    private bool TryAngledPush(ResolvedTugGoal goal, (TugCandidate Candidate, TugParkedNeighbour Blocker) usual, bool offStand)
    {
        if (!TightPass || (goal.Shape != TugGoalShape.Clear))
        {
            return false;
        }

        double turnSign = AwaySign(usual);
        using IEnumerator<TugCandidate> kept = AngledPushCandidates(usual.Candidate, turnSign)
            .Where(c => KeepsEveryRule(goal, c, offStand))
            .GetEnumerator();
        if (!kept.MoveNext())
        {
            return false;
        }

        TugCandidate chosen = TaxiOutChoice(goal, kept.Current, Rest(kept));
        LogPlannedAround(goal, usual.Blocker, chosen.Template);
        _angledPushDeg = new TrueHeading(StartNoseDeg()).SignedAngleTo(new TrueHeading(chosen.Traces[0].Move.FacingTrueDeg));
        NoteAndCommit(goal, chosen, offStand);
        return true;
    }

    /// <summary>
    /// The push angled from the stand at each of <see cref="AngledPushStepsDeg"/>: a push turn at the routine radius onto the
    /// stand's nose plus the angle on the side of <paramref name="turnSign"/>, then a straight push, the two as long as the
    /// usual straight back.
    /// </summary>
    private IEnumerable<TugCandidate> AngledPushCandidates(TugCandidate usual, double turnSign)
    {
        double startNoseDeg = StartNoseDeg();
        foreach (double angleDeg in AngledPushStepsDeg)
        {
            TugCandidate candidate = NewCandidate($"angled push {angleDeg:F0}° {(turnSign > 0.0 ? "nose right" : "nose left")}", pushOff: null);
            candidate.Add(TugMove.TurnTo(PushbackLegKind.Push, startNoseDeg + (turnSign * angleDeg)));
            double remainingFt = usual.PathLengthFt - candidate.PathLengthFt;
            if (remainingFt > 0.0)
            {
                candidate.Add(TugMove.Straight(PushbackLegKind.Push, remainingFt));
            }

            yield return candidate;
        }
    }

    /// <summary>
    /// The way the nose turns to swing the tail away from the aircraft at its stand the straight back is kept from: +1
    /// (clockwise, tail to the left seen from the cockpit) when it lies right of the nose, else -1. That aircraft is the one
    /// that refused the straight back, or, with aircraft at their stands on both sides of it, the one it passes closest.
    /// </summary>
    private double AwaySign((TugCandidate Candidate, TugParkedNeighbour Blocker) usual)
    {
        PushbackPose start = NewCandidate("probe", pushOff: null).End;
        List<(TugParkedNeighbour Neighbour, double Side)> sided =
        [
            .. NeighboursInReach(usual.Candidate.Traces)
                .Where(n => n.AtStand)
                .Select(n => (n, Math.Sign(GeoMath.SignedCrossTrackDistanceNm(n.Position, start.Position, new TrueHeading(start.NoseTrueDeg))))),
        ];
        TugParkedNeighbour away = usual.Blocker;
        if (sided.Any(s => s.Side > 0.0) && sided.Any(s => s.Side < 0.0))
        {
            away = sided
                .MinBy(s => TugNeighbourSweep.ClosestFt(usual.Candidate.Traces, s.Neighbour, _request.Start.Position, _request.Footprint))
                .Neighbour;
        }

        double side = GeoMath.SignedCrossTrackDistanceNm(away.Position, start.Position, new TrueHeading(start.NoseTrueDeg));
        return side > 0.0 ? 1.0 : -1.0;
    }

    /// <summary>The nose the push starts with: where the plan has got to, the stand for a bare push.</summary>
    private double StartNoseDeg() => NewCandidate("probe", pushOff: null).End.NoseTrueDeg;
}
