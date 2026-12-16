namespace Yaat.Sim.Data.Airport;

/// <summary>
/// The paths one plan has flown, kept for as long as it is being made. A goal is planned around one group of neighbours after
/// another, then again at the smaller margin, and most of the candidates built each time were built before: a path is flown
/// once, and its pavement judged once for each goal asked of it. Neither depends on the neighbours about or on the margin;
/// what does is measured afresh for every candidate. One instance serves every builder of one
/// <see cref="TugMovePlanner.Plan"/> call, which all plan the same aircraft from the same start on the same layout, and goes
/// with it.
/// </summary>
internal sealed class TugFlownPaths
{
    private readonly Dictionary<(PushbackPose Start, PushbackLegKind? PreviousKind), TugFlownPath> _starts = [];

    /// <summary>The towed aircraft's dimensions, those of the first path asked for; every path kept here is flown with them.</summary>
    private AircraftFootprint? _footprint;

    /// <summary>
    /// Whether a path flown before is used again. When not, every path is flown and judged each time it is asked for, and only
    /// told apart: what the planner tests compare a plan made with the kept paths against.
    /// </summary>
    internal bool Keeps { get; init; } = true;

    /// <summary>How many candidates have been judged.</summary>
    internal int Judged { get; private set; }

    /// <summary>How many different paths the candidates judged take: their start, the kind they start from and their moves.</summary>
    internal int Distinct { get; private set; }

    /// <summary>How many of the candidates judged had a move flown for them, rather than taken from here.</summary>
    internal int Flown { get; private set; }

    /// <summary>How many times a path's pavement has been judged.</summary>
    internal int PavementJudged { get; private set; }

    /// <summary>How many times a goal's usual push has been measured past a parked neighbour.</summary>
    internal int UsualTowsMeasured { get; private set; }

    /// <summary>The path that has not moved yet, from where a goal is planned.</summary>
    /// <param name="footprint">The towed aircraft's dimensions, the same for every path kept here.</param>
    /// <param name="start">The pose the goal is planned from.</param>
    /// <param name="previousKind">The kind of the move before it, or null when there is none.</param>
    /// <returns>The path.</returns>
    /// <exception cref="ArgumentException"><paramref name="footprint"/> is not the one the paths kept here were flown with.</exception>
    internal TugFlownPath From(AircraftFootprint footprint, PushbackPose start, PushbackLegKind? previousKind)
    {
        _footprint ??= footprint;
        if (footprint != _footprint)
        {
            throw new ArgumentException(
                $"The paths kept for one plan are flown with the {_footprint.TypeCode} footprint, not the {footprint.TypeCode}",
                nameof(footprint)
            );
        }

        if (!_starts.TryGetValue((start, previousKind), out TugFlownPath? path))
        {
            path = new TugFlownPath(this, footprint, start, previousKind);
            _starts.Add((start, previousKind), path);
        }

        return path;
    }

    /// <summary>Counts a candidate judged.</summary>
    /// <param name="firstOfItsPath">No candidate judged before took the same path.</param>
    /// <param name="flown">At least one of its moves was flown for it.</param>
    internal void CountJudged(bool firstOfItsPath, bool flown)
    {
        Judged++;
        Distinct += firstOfItsPath ? 1 : 0;
        Flown += flown ? 1 : 0;
    }

    /// <summary>Counts a path's pavement judged.</summary>
    internal void CountPavement() => PavementJudged++;

    /// <summary>Counts a goal's usual push measured.</summary>
    internal void CountUsualTow() => UsualTowsMeasured++;
}

/// <summary>
/// One path as flown: where a goal is planned from, or another path with one more move. Candidates that open with the same
/// moves share the path up to where they part.
/// </summary>
internal sealed class TugFlownPath
{
    private readonly TugFlownPaths _kept;
    private readonly AircraftFootprint _footprint;
    private readonly PushbackPose _start;
    private readonly Dictionary<TugMove, TugFlownPath> _onward = [];
    private readonly Dictionary<TugPavementQuestion, TugPathRefusal?> _pavement = [];
    private bool _judged;

    internal TugFlownPath(TugFlownPaths kept, AircraftFootprint footprint, PushbackPose start, PushbackLegKind? previousKind)
    {
        _kept = kept;
        _footprint = footprint;
        _start = start;
        LastKind = previousKind;
    }

    private TugFlownPath(TugFlownPath before, TugMoveTrace last)
        : this(before._kept, before._footprint, before._start, last.Move.Kind)
    {
        Last = last;
    }

    /// <summary>The last move as flown, or null before the first.</summary>
    internal TugMoveTrace? Last { get; private set; }

    internal PushbackPose End => Last?.End ?? _start;

    /// <summary>The kind of the last move, or of the move before the path when it has not moved yet.</summary>
    internal PushbackLegKind? LastKind { get; }

    /// <summary>
    /// The path with one more move, flown from this one's end unless it was flown before, and marked a reversal when its kind
    /// differs from the last one's.
    /// </summary>
    /// <param name="move">The move.</param>
    /// <returns>The path, and whether the move was flown for this call.</returns>
    internal (TugFlownPath Path, bool Flown) Onward(TugMove move)
    {
        TugMove flagged = move with { DwellBefore = (LastKind is { } last) && (last != move.Kind) };
        if (!_onward.TryGetValue(flagged, out TugFlownPath? path))
        {
            path = new TugFlownPath(this, Fly(flagged));
            _onward.Add(flagged, path);
            return (path, true);
        }

        if (!_kept.Keeps)
        {
            path.Last = Fly(flagged);
        }

        return (path, !_kept.Keeps);
    }

    private TugMoveTrace Fly(TugMove move) => TugKinematics.Simulate(End, [move], _footprint, TugMovePlanner.StepFt).Moves[0];

    /// <summary>The flown-path rule the path breaks for a goal, or null: judged by <paramref name="check"/> once for each question.</summary>
    /// <param name="question">All the check reads beside the path.</param>
    /// <param name="check">The flown-path check of this path for that question.</param>
    /// <returns>The refusal, or null.</returns>
    internal TugPathRefusal? PavementRefusal(TugPavementQuestion question, Func<TugPathRefusal?> check)
    {
        if (_kept.Keeps && _pavement.TryGetValue(question, out TugPathRefusal? answered))
        {
            return answered;
        }

        _kept.CountPavement();
        TugPathRefusal? answer = check();
        _pavement[question] = answer;
        return answer;
    }

    /// <summary>Counts a candidate of this path judged (<see cref="TugFlownPaths.CountJudged"/>).</summary>
    /// <param name="flown">At least one of the candidate's moves was flown for it.</param>
    internal void CountJudged(bool flown)
    {
        _kept.CountJudged(!_judged, flown);
        _judged = true;
    }
}

/// <summary>
/// All the flown-path check (<see cref="TugPathCheck.Check"/>) reads of a goal beside the path, by value: the taxiway names are
/// joined, since two resolutions of one goal hold equal sets that are not the same set.
/// </summary>
/// <param name="ExemptNames">The taxiways the movement-area rule lets the fuselage cross.</param>
/// <param name="OvershootTaxiways">The taxiways the overshoot is judged past.</param>
/// <param name="Rules">Which rules run: the crossing rule, the node goal's, and only those a forced tow keeps.</param>
/// <param name="Naming">How a refusal names the move, and the marked point it ends on or null.</param>
internal readonly record struct TugPavementQuestion(
    string ExemptNames,
    string OvershootTaxiways,
    (bool Crossing, bool NodeGoal, bool Forced) Rules,
    (string Subject, string? MarkedPoint) Naming
)
{
    /// <summary>The question for a goal's judging and naming.</summary>
    /// <param name="judging">How the goal's taxiways are judged.</param>
    /// <param name="naming">How a refusal names the move, and the marked point it ends on or null.</param>
    /// <param name="forced">The tow is forced.</param>
    /// <returns>The question.</returns>
    internal static TugPavementQuestion Of(TugTaxiwayJudging judging, (string Subject, string? MarkedPoint) naming, bool forced) =>
        new(Joined(judging.ExemptNames), Joined(judging.OvershootTaxiways), (judging.CrossingRule, judging.NodeGoal, forced), naming);

    private static string Joined(IReadOnlySet<string> names) => string.Join('\n', names.Order(StringComparer.Ordinal));
}
