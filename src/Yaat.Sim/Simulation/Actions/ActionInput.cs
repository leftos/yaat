using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Simulation.Actions;

/// <summary>
/// One controller action for the <see cref="ActionRouter"/>: who issued what to whom, and — when the action comes from
/// a recording — the values the live run drew from a clock or a live-only random stream (<see cref="Baked"/>). A fresh
/// action carries <c>Baked = null</c> and the arm that draws bakes its draw into the record it returns; an action
/// applied from a record uses the baked value and draws nothing, so every run kind reproduces the live outcome.
/// </summary>
public sealed record ActionInput(string Callsign, string Command, string ConnectionId, string Initials, BakedDraws? Baked)
{
    /// <summary>
    /// Whether the host decided, when the command was issued, that its issuer is the solo-training student; null when
    /// no host decided it (the standalone engine, an AI or scripted dispatch, a CRC wire command). The not-heard rule reads
    /// it (only true is the student there), and so does solo scoring, which records a command for the evaluator unless the
    /// verdict is false (null counts as the student's). A fresh action's value is recorded so a replay reads the same verdict from
    /// <see cref="BakedDraws.IssuedByStudent"/> instead of deciding again.
    /// </summary>
    public bool? IssuedByStudent { get; init; }

    /// <summary>
    /// Where the ERAM entry that issued this action was typed (CRC or the YAAT Scope); null for an action no ERAM entry
    /// issued. Provenance only: the router copies it onto the <see cref="RecordedCommand"/> and nothing else reads it.
    /// </summary>
    public EramEntrySource? Source { get; init; }

    /// <summary>
    /// Whether the parse refuses a radial, a distance or a fix-radial-distance off a navaid that cannot give it
    /// (<see cref="Commands.FixResolutionContext.ChecksNavaidCapability"/>): set by the server's typed-command entry
    /// (RoomEngine.SendCommandAsync) for every hub connection that is not the controller AI's synthetic connection — so an
    /// RPO's and a headless soak's scripted instructor commands are checked, controller-AI commands never are — and off for
    /// scenario presets, scripted and deferred actions and CRC commands. Recorded with the command, so a replay reads the
    /// live verdict from <see cref="BakedDraws.ChecksNavaidCapability"/>.
    /// </summary>
    public bool ChecksNavaidCapability { get; init; }
}

/// <summary>
/// The values a live run decided while applying a command, stored on the <see cref="RecordedCommand"/> so no other run
/// has to decide them: the pilot-reaction delay, the airborne spawn jitter of an immediate <c>REL</c>, the aircraft an
/// <c>ADD</c> generated, the wall clock a <c>CFR</c> window was anchored to, the strip id a creating strip verb minted,
/// and whether the issuer was the student. Each is null when the command did not draw it.
/// </summary>
/// <param name="StripId">
/// The id a strip verb that mints one — <c>SEP</c>, <c>HSC</c>, <c>SCAN</c>, <c>BLANK</c> — drew live; reused on replay so a later
/// command addressing it resolves.
/// </param>
/// <param name="IssuedByStudent">
/// The host's issue-time verdict that the issuer was the solo-training student (<see cref="ActionInput.IssuedByStudent"/>);
/// null on a recording written before the verdict was recorded, which replays as heard.
/// </param>
public sealed record BakedDraws(
    double? ReactionDelaySeconds,
    int? SpawnJitterSeconds,
    AircraftSnapshotDto? SpawnedAircraft,
    DateTime? IssuedAtUtc,
    string? StripId,
    bool? IssuedByStudent
)
{
    /// <summary>
    /// Whether the live run checked the navaid capability of the command (<see cref="ActionInput.ChecksNavaidCapability"/>);
    /// false on a recording written before the check existed, which ran unchecked.
    /// </summary>
    public bool ChecksNavaidCapability { get; init; }

    public static BakedDraws Of(RecordedCommand record) =>
        new(
            record.ReactionDelaySeconds,
            record.SpawnJitterSeconds,
            record.SpawnedAircraft,
            record.IssuedAtUtc,
            record.StripId,
            record.IssuedByStudent
        )
        {
            ChecksNavaidCapability = record.ChecksNavaidCapability,
        };
}
