using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim;

/// <summary>
/// Judges a push held at a stop for an aircraft resting off a stand alongside: the pass notes each tug move it stops
/// for a parked or held aircraft and, at its end, judges a push at rest stopped only by such aircraft. It finishes short where
/// it rests (<see cref="AircraftGroundOps.TowFinishesShortFor"/>) when it may, within <see cref="FinishShortWithinFt"/> of its
/// planned end, with its taxi out clear; otherwise it keeps holding (<see cref="AircraftGroundOps.TowPushHold"/>) and the RPO
/// gets one line for the hold.
/// </summary>
public static partial class GroundConflictDetector
{
    /// <summary>
    /// How near its planned end a push held at rest for an aircraft resting off a stand alongside must be to finish
    /// short there, feet, measured along the tow's remaining path to the end of its last tug move; further out it keeps holding.
    /// </summary>
    internal const double FinishShortWithinFt = 20.0;

    /// <summary>
    /// The tug moves the <see cref="ApplySpeedLimits"/> pass in flight stopped, keyed by mover: the aircraft resting off a stand
    /// it was last stopped beside, and whether any other stop vetoed the finish short for the pass. Thread-static, created by
    /// the first such stop and dropped when the pass ends, so a pass with none allocates nothing.
    /// </summary>
    [ThreadStatic]
    private static Dictionary<AircraftState, TugStopNote>? _tugFinishShortNotes;

    /// <summary>What the pass noted for one tug move's stops (<see cref="_tugFinishShortNotes"/>).</summary>
    /// <param name="Beside">The aircraft resting off a stand the move was stopped beside, or null for none.</param>
    /// <param name="Vetoed">A stop for anything else (an aircraft on a stand, or traffic free to keep moving) was noted.</param>
    private readonly record struct TugStopNote(string? Beside, bool Vetoed);

    /// <summary>
    /// Notes a tug-move limit the pass committed for <paramref name="mover"/> against <paramref name="obstacle"/>: a stop against an
    /// aircraft resting off a stand alongside (holding after its push, in position, after a runway exit, or any other rest) offers the
    /// finish short, unless an earlier stop this pass vetoed it; any other stop for a parked or held aircraft (one on its stand) vetoes it
    /// for the pass. A limit above 0 is not a stop and notes nothing.
    /// </summary>
    internal static void NoteTugOutlineStop(AircraftState mover, AircraftState obstacle, double limitKts)
    {
        if ((limitKts > 0.0) || (TugMoveAgainstParked(mover, obstacle) is not { } tugMove))
        {
            return;
        }

        _tugFinishShortNotes ??= new Dictionary<AircraftState, TugStopNote>(ReferenceEqualityComparer.Instance);
        _tugFinishShortNotes.TryGetValue(mover, out TugStopNote note);
        _tugFinishShortNotes[mover] = HoldsBesideRestingAircraft(mover, tugMove, obstacle)
            ? note with
            {
                Beside = obstacle.Callsign,
            }
            : note with
            {
                Vetoed = true,
            };
    }

    /// <summary>
    /// Whether <paramref name="mover"/>'s move holds beside <paramref name="obstacle"/> as an aircraft resting off a stand alongside
    /// (holding after its push, in position, after a runway exit, or any other rest): the move is a push (not a pull), not waiting on its
    /// stand, the obstacle rests off a stand (<see cref="IsRestingOffAStand"/>), and the tow was not planned to wait for it
    /// (<see cref="AircraftGroundOps.TowWaitsFor"/>). Whether it may finish short is judged at rest (<see cref="FinishShortVerdict"/>).
    /// </summary>
    private static bool HoldsBesideRestingAircraft(AircraftState mover, PushbackPhase tugMove, AircraftState obstacle) =>
        (tugMove.Kind == PushbackLegKind.Push)
        && !StandPresence.PushWaitsOnStand(mover)
        && IsRestingOffAStand(obstacle)
        && !mover.Ground.TowWaitsFor.Contains(obstacle.Callsign);

    /// <summary>
    /// Whether <paramref name="obstacle"/> rests (<see cref="Rests(AircraftState)"/>) off a stand: not on its stand
    /// (<see cref="StandPresence.IsStillOnStand"/>) and not parked on it to others (<see cref="StandPresence.IsParkedOnStandForOthers"/>),
    /// so an aircraft parked at its stand, a taxi waiting on its stand, and a push not yet off its stand are not.
    /// </summary>
    private static bool IsRestingOffAStand(AircraftState obstacle) =>
        Rests(obstacle) && !StandPresence.IsStillOnStand(obstacle) && !StandPresence.IsParkedOnStandForOthers(obstacle);

    /// <summary>
    /// Ends the pass's notes. An aircraft whose final limit is a stop and whose stops this pass were all against aircraft resting off a
    /// stand alongside (holding after a push, in position, after a runway exit, or any other rest) is judged (<see cref="JudgeHold"/>). One
    /// whose stops were vetoed, but still include a stop against the aircraft its hold is for, keeps that hold as it is and does not finish
    /// short. Every other aircraft's hold ends and it gets no finish short.
    /// </summary>
    private static void CloseTugFinishShortPass(List<AircraftState> aircraft, AirportGroundLayout? layout)
    {
        Dictionary<AircraftState, TugStopNote>? notes = _tugFinishShortNotes;
        foreach (AircraftState ac in aircraft)
        {
            ac.Ground.TowFinishesShortFor = StopNoteOf(notes, ac) switch
            {
                { Vetoed: false, Beside: { } blocker } => JudgeHold(ac, blocker, aircraft, layout),
                { Beside: { } blocker } when IsHoldFor(ac.Ground.TowPushHold, ac, blocker) => null,
                _ => EndHold(ac),
            };
        }
    }

    /// <summary>
    /// Whether <paramref name="hold"/> is the hold <paramref name="ac"/>'s push is in for <paramref name="blocker"/>: the same
    /// blocker, on the tug move now flying, so a new tow at the same pose starts a hold of its own.
    /// </summary>
    private static bool IsHoldFor(TugPushHold? hold, AircraftState ac, string blocker) =>
        (hold is not null)
        && ReferenceEquals(hold.Move, ac.Phases?.CurrentPhase)
        && string.Equals(hold.Blocker, blocker, StringComparison.OrdinalIgnoreCase);

    /// <summary>Ends any hold <paramref name="ac"/>'s push was in: the pass found it not held beside an aircraft resting off a stand.</summary>
    /// <returns>Null: no finish short.</returns>
    private static string? EndHold(AircraftState ac)
    {
        ac.Ground.TowPushHold = null;
        return null;
    }

    /// <summary>
    /// Judges a push held at a stop for <paramref name="blocker"/>, which rests off a stand alongside: nothing while it is
    /// still braking; at rest, the hold for <paramref name="blocker"/> starts or goes on, and the push finishes short beside it
    /// when the verdict allows (<see cref="FinishShortVerdict"/>); otherwise the RPO gets the holding line once per hold.
    /// </summary>
    /// <returns>The blocker when the push finishes short this tick; null when it keeps holding.</returns>
    private static string? JudgeHold(AircraftState ac, string blocker, List<AircraftState> world, AirportGroundLayout? layout)
    {
        if (ac.GroundSpeed > TugReleasePhase.AtRestKts)
        {
            return null;
        }

        TugPushHold hold =
            ((ac.Ground.TowPushHold is { } held) && IsHoldFor(held, ac, blocker))
                ? held
                : new TugPushHold(blocker, ac.Phases?.CurrentPhase as PushbackPhase);
        ac.Ground.TowPushHold = hold;
        if (FinishShortVerdict(ac, hold, world, layout))
        {
            LogFinishShort(ac, blocker);
            return blocker;
        }

        if (!hold.Announced)
        {
            hold.Announced = true;
            ac.PendingWarnings.Add($"{ac.Callsign} holding its push for {blocker}");
            LogHolding(ac, blocker);
        }

        return null;
    }

    private static void LogFinishShort(AircraftState ac, string blocker) => Log.OutlineAtRestHeldForWhich(ac.Callsign, blocker, FinishShortWithinFt);

    private static void LogHolding(AircraftState ac, string blocker) => Log.OutlineAtRestHeldForWhich2(ac.Callsign, blocker);

    /// <summary>
    /// Whether a push at rest held for an aircraft resting off a stand alongside finishes short where it rests: the move
    /// may finish short (<see cref="PushbackPhase.CanFinishShort"/>), it rests within <see cref="FinishShortWithinFt"/> of the
    /// tow's planned end along the tow's remaining path (<see cref="RemainingFt"/>), and its taxi out from there is clear
    /// (<see cref="TaxiOutClear"/>). The cheap tests come first.
    /// </summary>
    private static bool FinishShortVerdict(AircraftState ac, TugPushHold hold, List<AircraftState> world, AirportGroundLayout? layout) =>
        (ac.Phases?.CurrentPhase is PushbackPhase tugMove)
        && tugMove.CanFinishShort(ac)
        && (RemainingFt(ac, tugMove, hold) <= FinishShortWithinFt)
        && TaxiOutClear(ac, hold, world, layout);

    /// <summary>
    /// How far <paramref name="ac"/>'s tow has left along its path (<see cref="PushbackPhase.TowRemainingFt"/>), kept on the hold
    /// and flown again only when the aircraft's pose changes.
    /// </summary>
    private static double RemainingFt(AircraftState ac, PushbackPhase tugMove, TugPushHold hold)
    {
        var pose = new PushbackPose(ac.Position, ac.TrueHeading.Degrees);
        if ((hold.Remaining is { } measured) && (measured.At == pose))
        {
            return measured.Ft;
        }

        double remainingFt = tugMove.TowRemainingFt(ac);
        hold.Remaining = (pose, remainingFt);
        return remainingFt;
    }

    /// <summary>
    /// Whether <paramref name="ac"/>'s taxi out from where it rests is clear of every aircraft at its stand
    /// (<see cref="TaxiOutBlockerAt"/>); clear with no layout, as the planner does not weigh it then. The judgement is kept on
    /// the hold and made again only when the pose or the neighbours change.
    /// </summary>
    private static bool TaxiOutClear(AircraftState ac, TugPushHold hold, List<AircraftState> world, AirportGroundLayout? layout)
    {
        if (layout is null)
        {
            return true;
        }

        var pose = new PushbackPose(ac.Position, ac.TrueHeading.Degrees);
        IReadOnlyList<TugParkedNeighbour> neighbours = TaxiOutNeighbours(ac, world);
        if ((hold.TaxiOut is { } judged) && (judged.At == pose) && SameNeighbours(judged.Neighbours, neighbours))
        {
            return judged.Blocker is null;
        }

        TugParkedNeighbour? blocker = TaxiOutBlockerAt(ac, neighbours, layout);
        hold.TaxiOut = new TugTaxiOutJudgement(pose, neighbours, blocker);
        return blocker is null;
    }

    /// <summary>What the pass noted for <paramref name="ac"/>'s stops, when it ends held at a stop; null otherwise.</summary>
    private static TugStopNote? StopNoteOf(Dictionary<AircraftState, TugStopNote>? notes, AircraftState ac) =>
        ((notes is not null) && notes.TryGetValue(ac, out TugStopNote note) && (ac.Ground.SpeedLimit is <= 0.0)) ? note : null;

    /// <summary>
    /// The parked or held aircraft about <paramref name="mover"/>, as the PUSH handler builds them
    /// (<see cref="TugParkedNeighbours.Build"/>), ranged about where it stands now.
    /// </summary>
    internal static IReadOnlyList<TugParkedNeighbour> TaxiOutNeighbours(AircraftState mover, IEnumerable<AircraftState> world) =>
        TugParkedNeighbours.Build(NeighbourCandidate.From(mover), NeighbourCandidate.OnGround(world));

    /// <summary>
    /// The aircraft at its stand that blocks <paramref name="mover"/>'s taxi out from where it stands, as the planner's taxi-out
    /// check judges it (<see cref="TugTaxiOutCheck.FirstBlocker"/>), or null when the taxi out is clear.
    /// </summary>
    internal static TugParkedNeighbour? TaxiOutBlockerAt(
        AircraftState mover,
        IReadOnlyList<TugParkedNeighbour> neighbours,
        AirportGroundLayout layout
    ) => TugTaxiOutCheck.FirstBlocker(TaxiOutQueryAt(mover, neighbours, layout), new PushbackPose(mover.Position, mover.TrueHeading.Degrees));

    /// <summary>
    /// What <paramref name="mover"/>'s taxi out is judged against at runtime: the stand its tow left
    /// (<see cref="AircraftGroundOps.TowedFromStand"/>) and that stand's usual taxi out, as <c>TugMovePlanner.TaxiOutQueryFor</c>
    /// builds it; with no stand, the taxi out is judged either way.
    /// </summary>
    private static TaxiOutQuery TaxiOutQueryAt(AircraftState mover, IReadOnlyList<TugParkedNeighbour> neighbours, AirportGroundLayout layout)
    {
        GroundNode? stand = mover.Ground.TowedFromStand is { } name ? layout.FindParkingByName(name) : null;
        var usual = UsualTaxiOut.Of(layout, stand, MovementAreaClassification.For(layout), out string whyNot);
        return new TaxiOutQuery(
            layout,
            AircraftFootprint.FromType(mover.AircraftType),
            neighbours,
            usual,
            mover.Ground.TowedFromStand,
            (usual is null) ? whyNot : null
        );
    }

    /// <summary>Whether two neighbour lists hold the same aircraft, in the same order, by value.</summary>
    private static bool SameNeighbours(IReadOnlyList<TugParkedNeighbour> a, IReadOnlyList<TugParkedNeighbour> b) => a.SequenceEqual(b);

    /// <summary>
    /// Notes a stop the pass committed for <paramref name="mover"/> against traffic free to keep moving: the lateral pushback
    /// yield (<see cref="PushbackYieldForTraffic"/>), or a priority stop short of a zone the tow's swept path shares with a routed
    /// taxier's (<see cref="HoldTugShortOfZone"/>). A stop vetoes any finish short for the pass, though a hold the push is still
    /// in for an aircraft resting off a stand goes on; a limit above 0 is not a stop and notes nothing.
    /// </summary>
    internal static void NoteTugTrafficStop(AircraftState mover, double limitKts)
    {
        if ((limitKts > 0.0) || (mover.Phases?.CurrentPhase is not PushbackPhase))
        {
            return;
        }

        _tugFinishShortNotes ??= new Dictionary<AircraftState, TugStopNote>(ReferenceEqualityComparer.Instance);
        _tugFinishShortNotes.TryGetValue(mover, out TugStopNote note);
        _tugFinishShortNotes[mover] = note with { Vetoed = true };
    }

    /// <summary>The aircraft the pass in flight offers <paramref name="ac"/>'s push to hold beside, as its end would read it.</summary>
    internal static string? TugFinishShortOffer(AircraftState ac) =>
        (StopNoteOf(_tugFinishShortNotes, ac) is { Vetoed: false, Beside: { } blocker }) ? blocker : null;
}

internal static partial class GroundConflictDetectorTugFinishShortLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Outline] {Callsign}: at rest held for {Blocker}, which rests off a stand alongside, within {WithinFt} ft of its end "
            + "with its taxi out clear: finishes short"
    )]
    internal static partial void OutlineAtRestHeldForWhich(this ILogger logger, string callsign, string blocker, double withinFt);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Outline] {Callsign}: at rest held for {Blocker}, which rests off a stand alongside; may not finish short: holds"
    )]
    internal static partial void OutlineAtRestHeldForWhich2(this ILogger logger, string callsign, string blocker);
}
