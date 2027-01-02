namespace Yaat.Sim.Pilot;

public enum PilotTransmissionKind
{
    Readback,
    Proactive,
    Report,
    SayReadback,
}

/// <summary>
/// Typed metadata for solo-training pilot speech. The frequency queue drains
/// these entries into delayed SAY terminal lines and client audio broadcasts.
/// </summary>
/// <param name="CanonicalAirtimeSeconds">
/// The airtime the frequency meter records for the transmission: <see cref="FrequencyState.EstimateAirtimeSeconds"/> of
/// the canonical spoken text, never of a load-varied <see cref="SpeechText"/>, so a terser busy read-back cannot make the
/// frequency read quieter.
/// </param>
public sealed record PilotTransmission(
    string Callsign,
    string Text,
    string SpeechText,
    string SourceKind,
    PilotTransmissionKind Kind,
    double CanonicalAirtimeSeconds
)
{
    /// <summary>
    /// The frequency's load band at the second the transmission went on air: the airtime of the minute up to that second,
    /// to which the transmission, keyed then, adds nothing yet. Null until <see cref="FrequencyState.TryDequeueReady"/> dequeues it.
    /// </summary>
    public FrequencyLoadBand? LoadBand { get; init; }

    /// <summary>
    /// Whether this is a pilot's initial contact with the position it is calling — an airborne check-in, a tower check-in
    /// on final, a pattern arrival's first call. Only such a call may butt in under the frequency's controller-response
    /// gate (<see cref="FrequencyState"/>); every other call and every read-back is false. A ground or departure first
    /// call — ready to taxi, pushback, clearance request, taxi-in, release request, ready for departure — is false on
    /// purpose: the flag marks airborne and pattern check-ins only.
    /// </summary>
    public bool IsInitialContact { get; init; }

    /// <summary>
    /// Whether this line is the repeat of the aircraft's last transmission, re-queued for a "say again". The frequency
    /// dequeues it like any other line, but it does not replace what the aircraft last said.
    /// </summary>
    public bool IsRepeat { get; init; }

    /// <summary>
    /// The transmission of the line-up or takeoff clearance this line reads back, so refusing or cancelling that clearance takes back its
    /// read-back and no other. Null on every other line.
    /// </summary>
    public int? TakeoffClearanceTransmission { get; init; }

    /// <summary>
    /// The instructor's form of <see cref="Text"/>, naming traffic by callsign where the pilot's form identifies it by
    /// position (<see cref="PilotSpeechText.RpoTerminal"/>). The server shows it to every viewer but the solo student, and
    /// only while it can tell the student's connections apart; otherwise every viewer gets <see cref="Text"/>. Null when it
    /// equals <see cref="Text"/>.
    /// </summary>
    public string? RpoText { get; init; }

    /// <summary>
    /// The earliest second this line may key: set only on a re-call a collision re-queued (<see cref="FrequencyState"/>),
    /// so the pilot listens for a few seconds before calling again (AIM 4-2-2). Null on every other line, which may key
    /// as soon as the frequency lets it.
    /// </summary>
    public double? EarliestKeySeconds { get; init; }

    /// <summary>
    /// Whether this dequeued line went out on the air garbled: another pilot keyed at the same instant, so neither was
    /// received. Set only on the lines <see cref="FrequencyState.DequeueReady"/> hands back from a collision; a queued line
    /// is never garbled.
    /// </summary>
    public bool IsGarbled { get; init; }

    /// <summary>
    /// The frequency key (<see cref="SimulationWorld.FrequencyKeyFor"/>; "" is the student's side) the line is spoken on. Null
    /// until set: a transfer's read-back carries the frequency the pilot was on before the retune, and a SAY answer the one the
    /// pilot was on as it answered, so one no frequency awaits still goes out there.
    /// <see cref="SimulationWorld.DrainReadyPilotTransmissions(double, int, TrackOwner?)"/> then stamps
    /// every dequeued line with the key of the queue it was drained from, the last word.
    /// </summary>
    public string? FrequencyKey { get; init; }

    /// <summary>Whether this line is a re-call a collision re-queued (<see cref="EarliestKeySeconds"/> is set).</summary>
    public bool IsRecall => EarliestKeySeconds is not null;
}

/// <summary>
/// Whether a frequency's dequeue may decide that two waiting pilots keyed together, and the frequency's key, which the
/// seeded draw is keyed on. <see cref="Off"/> is the behaviour of every session that did not record collisions as on.
/// </summary>
public readonly record struct RadioCollisionSettings(bool Enabled, string FrequencyKey)
{
    /// <summary>No collision is ever drawn.</summary>
    public static RadioCollisionSettings Off { get; } = new(false, "");
}
