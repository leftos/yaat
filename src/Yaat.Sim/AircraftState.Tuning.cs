namespace Yaat.Sim;

/// <summary>Whose frequency the pilot is on: the position it is tuned to, and what the last retune was.</summary>
public partial class AircraftState
{
    /// <summary>
    /// The position the pilot is tuned to, or null when none is recorded: the pilot is on the student's frequency
    /// (<see cref="TunedToStudent"/>) or was never tuned. Set by a controller's CT or MON (to the target,
    /// <see cref="TrackOwner.Elsewhere"/> when the target resolves to no position)
    /// and FCA (to <see cref="TrackOwner.Elsewhere"/>), a student's or an AI controller's, in both solo training and RPO modes;
    /// by the airborne spawn stamp; and, in solo training, cleared back to the student when the student accepts a handoff from
    /// another position. In solo training a student contact held by the reaction delay marks it
    /// <see cref="TrackOwner.Elsewhere"/> at issue (<see cref="IsToldToLeave"/>). A student instruction never brings a pilot
    /// tuned elsewhere back: it is not heard. A scenario preset only ever puts it on the student's side. Snapshot-serialized so replays / rewinds
    /// restore post-transfer state without re-firing dependent behavior (solo evaluator's advisory scoring;
    /// InitialClimbPhase's radar-vectors SID release). Every write clears <see cref="TunedByAiTransfer"/> and
    /// <see cref="TunedToStudent"/>: a retune ends the move either records.
    /// </summary>
    public TrackOwner? TunedPosition
    {
        get => _tunedPosition;
        set
        {
            _tunedPosition = value;
            TunedByAiTransfer = false;
            TunedToStudent = false;
        }
    }

    private TrackOwner? _tunedPosition;

    /// <summary>
    /// The pilot is on <see cref="TunedPosition"/> because an AI controller's CT moved it there (<see cref="TuneByAiTransfer"/>);
    /// cleared by the next retune. A pilot moved to an AI-staffed radar position this way waits for that position's own
    /// transfer before checking in with the student. Snapshot-serialized.
    /// </summary>
    public bool TunedByAiTransfer { get; private set; }

    /// <summary>
    /// Retunes the pilot to <paramref name="position"/> on an AI controller's CT and records that move
    /// (<see cref="TunedByAiTransfer"/>).
    /// </summary>
    public void TuneByAiTransfer(TrackOwner position)
    {
        TunedPosition = position;
        TunedByAiTransfer = true;
    }

    /// <summary>
    /// The pilot was put on the student's frequency (<see cref="TuneToStudent"/>), which tells a null <see cref="TunedPosition"/>
    /// there from one nothing ever recorded; cleared by the next retune. Snapshot-serialized.
    /// </summary>
    public bool TunedToStudent { get; private set; }

    /// <summary>Puts the pilot on the student's frequency and records it (<see cref="TunedToStudent"/>).</summary>
    public void TuneToStudent()
    {
        TunedPosition = null;
        TunedToStudent = true;
    }

    /// <summary>
    /// Whether the pilot is on the frequency of <paramref name="position"/>, compared by callsign: tuned to it, or put on the
    /// student's frequency (<see cref="TunedToStudent"/>) when it is <paramref name="studentPosition"/>.
    /// </summary>
    /// <param name="position">The position asked about.</param>
    /// <param name="studentPosition">The scenario's student position, whoever plays it; null for none.</param>
    /// <returns>False for a pilot nothing ever tuned.</returns>
    public bool IsOnFrequencyOf(TrackOwner position, TrackOwner? studentPosition) =>
        (TunedPosition is { } tuned)
            ? position.IsSamePositionByCallsign(tuned)
            : (TunedToStudent && (studentPosition is not null) && position.IsSamePositionByCallsign(studentPosition));

    /// <summary>
    /// Whether the pilot has left the student's frequency: tuned to a position (<see cref="TunedPosition"/>) that is not
    /// <paramref name="studentPosition"/> by callsign, or tuned to any position when there is no student. Compared by
    /// callsign, never by TCP, because tower-cab positions (OAK_GND, OAK_TWR) share one.
    /// </summary>
    public bool IsTunedAwayFrom(TrackOwner? studentPosition) =>
        (TunedPosition is not null) && ((studentPosition is null) || !TunedPosition.IsSamePositionByCallsign(studentPosition));

    /// <summary>
    /// Whether the pilot has been told to leave the frequency and the contact still waits out its reaction delay: tuned to
    /// <see cref="TrackOwner.Elsewhere"/> with the deferral that marked it pending (<see cref="DeferredDispatch.MarkedToldToLeave"/>).
    /// The crew acknowledges and switches (AIM 4-2-3), so it opens no call of its own meanwhile.
    /// </summary>
    public bool IsToldToLeave =>
        (TunedPosition?.IsSamePositionByCallsign(TrackOwner.Elsewhere) == true) && DeferredDispatches.Exists(d => d.MarkedToldToLeave);
}
