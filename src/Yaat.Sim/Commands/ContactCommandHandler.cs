using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Commands;

/// <summary>
/// Handles CT (contact next controller), MON (monitor, the ground hand-off with no check-in) and FCA (frequency change
/// approved). All three are pilot-speech commands whose only state is the comms bookkeeping (the position the pilot is tuned to,
/// <see cref="AircraftState.TunedPosition"/>, and the handoff completion stamp, both student-origin only, except that a
/// scripted or AI contact to the student's position puts the pilot on the student's frequency).
/// Distinct from HOO/ACCEPT/DROP which are radar-side coordination actions invisible to the pilot (FAA 7110.65 §7-6-13).
///
/// <para>CT names its target in one of five forms:</para>
/// <list type="bullet">
///   <item><description><b>Position callsign</b> ("OAK_TWR") — exact match. Use this when multiple
///   positions share a STARS scope (e.g. OAK_TWR and OAK_GND both on TCP 3O).</description></item>
///   <item><description><b>Frequency in MHz</b> ("121.9", "128.525") — tolerance ±5 kHz.</description></item>
///   <item><description><b>TCP code</b> ("3O", "2B") — refused when several positions share it.</description></item>
///   <item><description><b>Facility word</b> (TWR, GND, DEP, APP, CTR) — the position of that kind that works the
///   aircraft's airport (<see cref="FacilityWordResolver"/>).</description></item>
///   <item><description><b>Radio name</b> ("OAKLAND TOWER") — the position that carries it.</description></item>
/// </list>
///
/// <para>With no argument, auto-resolves to <c>Track.HandoffPeer</c> (HOO initiated, awaiting/just
/// accepted) or <c>Track.Owner</c> after <c>HandoffAccepted</c> flips true. Rejects when neither
/// is available.</para>
/// </summary>
public static class ContactCommandHandler
{
    public static CommandResult HandleContact(ContactCommand cmd, AircraftState aircraft, DispatchContext ctx)
    {
        if (!TryResolveTransfer(cmd.Target, aircraft, ctx, out TransferTarget? to, out CommandResult? refusal))
        {
            return refusal;
        }

        aircraft.StopMonitoring();
        ReleaseToGround(aircraft, to);
        PilotSpeechText pilotSpeech = BuildContactReadback(aircraft, to.FacilityName, to.FrequencyMhz, ctx.SpeechContextFor(aircraft));
        PilotSpeechText canonicalSpeech = BuildContactReadback(aircraft, to.FacilityName, to.FrequencyMhz, PilotSpeechContext.Canonical);
        string warning = $"[Contact] {to.FacilityName}" + (to.FrequencyMhz is double f ? $" {f:0.000}" : "");
        string spokenOn = SimulationWorld.FrequencyKeyFor(aircraft.TunedPosition);
        MarkFrequencyChange(aircraft, ctx, to.IsTower, to.TunedTo);
        RouteReadback(aircraft, ctx, new TransferReadback(pilotSpeech, canonicalSpeech, warning), spokenOn);
        StampHandoffCompletion(aircraft, ctx, to.Detail);
        return new CommandResult(true, "");
    }

    /// <summary>The refusal of a MON to an airborne aircraft: an airborne transfer keeps CT and its check-in.</summary>
    public const string MonitorAirborneRefusal = "Unable, MON is for ground hand-offs; use CT";

    /// <summary>
    /// MON (FAA 7110.65 §2-1-17.e): CT's transfer, on the ground only, with the read-back "monitor tower" and no check-in. The target
    /// resolves as CT's does; the pilot is retuned, a student's hand-off stamped, the simulated tower's takeoff clock started for a
    /// tower target and the aircraft released to ground for a ground target, as CT does. The pilot then monitors the target
    /// (<see cref="AircraftState.StartMonitoring"/>) until it is addressed. A queued MON is judged when it fires.
    /// </summary>
    public static CommandResult HandleMonitor(MonitorCommand cmd, AircraftState aircraft, DispatchContext ctx)
    {
        if (!aircraft.IsOnGround)
        {
            return new CommandResult(false, MonitorAirborneRefusal);
        }

        if (!TryResolveTransfer(cmd.Target, aircraft, ctx, out TransferTarget? to, out CommandResult? refusal))
        {
            return refusal;
        }

        ReleaseToGround(aircraft, to);
        double? givenMhz = ((cmd.Target is { } target) && LooksLikeFrequency(target)) ? to.FrequencyMhz : null;
        string facility = FacilityShortname.From(to.Detail).ToLowerInvariant();
        PilotSpeechText pilotSpeech = PilotResponder.BuildMonitorReadback(aircraft, facility, givenMhz, ctx.SpeechContextFor(aircraft));
        PilotSpeechText canonicalSpeech = PilotResponder.BuildMonitorReadback(aircraft, facility, givenMhz, PilotSpeechContext.Canonical);
        string warning = $"[Monitor] {to.FacilityName}" + (to.FrequencyMhz is double f ? $" {f:0.000}" : "");
        string spokenOn = SimulationWorld.FrequencyKeyFor(aircraft.TunedPosition);
        MarkFrequencyChange(aircraft, ctx, to.IsTower, to.TunedTo);
        aircraft.StartMonitoring(to.TunedTo);
        RouteReadback(aircraft, ctx, new TransferReadback(pilotSpeech, canonicalSpeech, warning), spokenOn);
        StampHandoffCompletion(aircraft, ctx, to.Detail);
        return new CommandResult(true, "");
    }

    /// <summary>
    /// Where a CT or MON sends the pilot: the facility the read-back names, the position's callsign (the hand-off detail), its
    /// frequency when the config gives one, the position the pilot is tuned to and the position's type (TWR, GND, ...).
    /// </summary>
    internal sealed record TransferTarget(string FacilityName, string Detail, double? FrequencyMhz, TrackOwner TunedTo)
    {
        public string? PositionType { get; } = AtcPositionTypeClassifier.Classify(Detail);

        public bool IsTower => string.Equals(PositionType, "TWR", StringComparison.OrdinalIgnoreCase);

        public bool IsGround => string.Equals(PositionType, "GND", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The transfer's target: the named position, or with no target the handoff peer, else the accepted owner. False, with the
    /// refusal in <paramref name="refusal"/>, when nothing resolves.
    /// </summary>
    private static bool TryResolveTransfer(
        string? target,
        AircraftState aircraft,
        DispatchContext ctx,
        [NotNullWhen(true)] out TransferTarget? to,
        [NotNullWhen(false)] out CommandResult? refusal
    )
    {
        to =
            (target is { Length: > 0 })
                ? ResolveNamedTransfer(target, aircraft, ctx, out CommandResult? why)
                : ResolveHandoffTransfer(aircraft, ctx, out why);
        if (to is null)
        {
            refusal = why ?? throw new InvalidOperationException("transfer resolution gave neither a target nor a refusal");
            return false;
        }

        refusal = null;
        return true;
    }

    private static TransferTarget? ResolveHandoffTransfer(AircraftState aircraft, DispatchContext ctx, out CommandResult? refusal)
    {
        refusal = null;
        if (HandoffTargetOf(aircraft) is { } owner)
        {
            return TransferTo(owner, ctx);
        }

        refusal = new CommandResult(false, "no handoff target — issue HOO first or specify position");
        return null;
    }

    /// <summary>The position a handoff of the aircraft goes to: the peer, else the owner that has just accepted it.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <returns>The owner, or null when no handoff is under way or accepted.</returns>
    internal static TrackOwner? HandoffTargetOf(AircraftState aircraft) =>
        aircraft.Track.HandoffPeer ?? (aircraft.Track.HandoffAccepted ? aircraft.Track.Owner : null);

    private static TransferTarget TransferTo(TrackOwner owner, DispatchContext ctx)
    {
        PositionConfig? pos = ctx.ArtccConfig?.FindPositionByCallsign(owner.Callsign, owner.FacilityId);
        string facilityName = pos is not null ? ResolveFacilityName(pos) : FacilityShortname.From(owner.Callsign);
        return new TransferTarget(facilityName, owner.Callsign, pos is not null ? pos.Frequency / 1_000_000.0 : null, owner);
    }

    private static TransferTarget TransferTo(PositionConfig position, DispatchContext ctx) =>
        new(
            ResolveFacilityName(position),
            position.Callsign,
            position.Frequency / 1_000_000.0,
            ctx.ArtccConfig?.ResolvePosition(position.Id) ?? TrackOwner.Elsewhere
        );

    /// <summary>
    /// The transfer to the position <paramref name="target"/> names; null, with the refusal in <paramref name="refusal"/>, when it
    /// names none or several.
    /// </summary>
    internal static TransferTarget? ResolveNamedTransfer(string target, AircraftState aircraft, DispatchContext ctx, out CommandResult? refusal)
    {
        refusal = null;
        switch (FacilityWordResolver.Resolve(target, aircraft, ctx))
        {
            case FacilityWordTarget.WithPeer peer:
                return TransferTo(peer.Owner, ctx);
            case FacilityWordTarget.AtPosition position:
                return TransferTo(position.Config, ctx);
            case FacilityWordTarget.Refused refused:
                refusal = new CommandResult(false, refused.Message);
                return null;
            default:
                return ResolveExplicitTransfer(target, aircraft, ctx, out refusal);
        }
    }

    private static TransferTarget? ResolveExplicitTransfer(string target, AircraftState aircraft, DispatchContext ctx, out CommandResult? refusal)
    {
        refusal = null;
        string? airportId = ctx.ArtccConfig is { } config ? ContactAirport.Of(aircraft, config).AirportId : null;
        switch (ResolveExplicitTarget(target, ctx.ArtccConfig, ctx.FacilityHint, new FrequencyListener(ctx.StudentPosition, airportId)))
        {
            case ResolvedTarget.Ambiguous a:
                refusal = new CommandResult(
                    false,
                    $"ambiguous TCP {target.ToUpperInvariant()} — try {string.Join(" or ", a.Candidates.Select(p => p.Callsign))}"
                );
                return null;
            case ResolvedTarget.Found found:
                return TransferTo(found.Position, ctx);
            default:
                refusal = new CommandResult(false, $"unknown position {target}");
                return null;
        }
    }

    /// <summary>A transfer to a ground position releases an arrival held on the tower's frequency to call ground.</summary>
    private static void ReleaseToGround(AircraftState aircraft, TransferTarget to)
    {
        if (to.IsGround)
        {
            aircraft.Ground.ReleasedToGround = true;
        }
    }

    // Prefer the position's published RadioName ("NorCal Approach", "Oakland Tower") over the
    // generic FacilityShortname ("Approach", "Tower") so the readback identifies the actual
    // facility. Falls back when RadioName is empty (rare in well-formed vNAS configs).
    private static string ResolveFacilityName(PositionConfig position) =>
        string.IsNullOrWhiteSpace(position.RadioName) ? FacilityShortname.From(position.Callsign) : position.RadioName.Trim();

    public static CommandResult HandleFrequencyChangeApproved(AircraftState aircraft, DispatchContext ctx)
    {
        aircraft.StopMonitoring();
        aircraft.Ground.ReleasedToGround = true;
        PilotSpeechText pilotSpeech = PilotResponder.BuildFrequencyChangeApproved(aircraft, ctx.SpeechContextFor(aircraft));
        PilotSpeechText canonicalSpeech = PilotResponder.BuildFrequencyChangeApproved(aircraft, PilotSpeechContext.Canonical);
        string spokenOn = SimulationWorld.FrequencyKeyFor(aircraft.TunedPosition);
        // An FCA names no position: on the ground it counts as a transfer to the tower.
        MarkFrequencyChange(aircraft, ctx, towardTheTower: true, TrackOwner.Elsewhere);
        RouteReadback(aircraft, ctx, new TransferReadback(pilotSpeech, canonicalSpeech, "[FCA] frequency change approved"), spokenOn);
        StampHandoffCompletion(aircraft, ctx, detail: null);
        return new CommandResult(true, "");
    }

    // First CT/FCA on this aircraft owns the completion stamp. A controller re-issuing CT
    // after a HOO bounce should not overwrite the original handoff time / target. A scripted or
    // AI-controller CT is not the student handing the aircraft off (an AI Ground sends a taxiing
    // departure *to* the tower), so it never ends the aircraft's session-report life.
    private static void StampHandoffCompletion(AircraftState aircraft, DispatchContext ctx, string? detail)
    {
        if (ctx.IsScenarioScripted || (aircraft.CompletionReason != Training.CompletionReason.Active))
        {
            return;
        }

        aircraft.CompletedAtSeconds = ctx.ScenarioElapsedSeconds;
        aircraft.CompletionReason = Training.CompletionReason.HandedOff;
        aircraft.CompletionDetail = detail;
    }

    private static PilotSpeechText BuildContactReadback(
        AircraftState aircraft,
        string facilityName,
        double? frequencyMhz,
        PilotSpeechContext speechContext
    ) =>
        frequencyMhz is double freq
            ? PilotResponder.BuildContactReadback(aircraft, facilityName, freq, speechContext)
            : BuildContactReadbackNoFreq(aircraft, facilityName, speechContext);

    private static void MarkFrequencyChange(AircraftState aircraft, DispatchContext ctx, bool towardTheTower, TrackOwner tunedTo)
    {
        // Retune the pilot to tunedTo in both solo and RPO modes. Track ownership and comms
        // are independent (an auto-track to departure does not mean the pilot is on
        // departure's freq yet), so behavior that depends on "the controller has actually
        // handed comms off" — e.g. InitialClimbPhase releasing a radar-vectors SID heading
        // hold — must key off the tuned position rather than Track.Owner. Any CT naming the student's position (an AI
        // Ground sending the pilot to the student tower, or the student's own CT to it) puts the pilot on the student's
        // side (null), the one home of the student's frequency. Otherwise the student's CT and an AI position's CT (that position's
        // transfer) move the pilot; a scenario preset's CT is no position's transfer and leaves the tuning alone. The student
        // is matched by callsign alone: a config can list the student's callsign under two facilities (ZOA's OAK_TWR under
        // NCT and O90), and a contact resolving to the other facility's entry is still the student's position.
        RetunePilot(aircraft, ctx, tunedTo);

        // The student's first transfer of a ground aircraft toward the tower (a CT to a tower position, or an FCA) starts the
        // simulated tower's takeoff clock; a later transfer keeps the first stamp.
        if (!ctx.IsScenarioScripted && aircraft.IsOnGround && towardTheTower && (aircraft.Ground.LeftStudentFrequencyAtSeconds is null))
        {
            aircraft.Ground.LeftStudentFrequencyAtSeconds = ctx.ScenarioElapsedSeconds;
        }
    }

    private static void RetunePilot(AircraftState aircraft, DispatchContext ctx, TrackOwner tunedTo)
    {
        if ((ctx.StudentPosition is { } student) && string.Equals(tunedTo.Callsign, student.Callsign, StringComparison.OrdinalIgnoreCase))
        {
            aircraft.TuneToStudent();
            ctx.PilotRetuned?.Invoke(aircraft);
        }
        else if (ctx.IsControllerAi)
        {
            aircraft.TuneByAiTransfer(tunedTo);
        }
        else if (!ctx.IsScenarioScripted)
        {
            aircraft.TunedPosition = tunedTo;
            ctx.PilotRetuned?.Invoke(aircraft);
        }
    }

    /// <summary>
    /// A transfer's read-back: spoken as <paramref name="Pilot"/>, metered as long as <paramref name="Canonical"/>, and the RPO's
    /// warning line.
    /// </summary>
    private sealed record TransferReadback(PilotSpeechText Pilot, PilotSpeechText Canonical, string WarningText);

    /// <summary>
    /// Queues the pilot's read-back of the transfer on the frequency of <paramref name="spokenOnKey"/>, the one the pilot was on
    /// before the retune (<see cref="PilotTransmission.FrequencyKey"/>), so a read-back no frequency awaits (a scenario preset's
    /// transfer that fires late) is still spoken there; or shows it to the RPO outside solo training.
    /// </summary>
    private static void RouteReadback(AircraftState aircraft, DispatchContext ctx, TransferReadback readback, string spokenOnKey)
    {
        if (ctx.SoloTrainingMode)
        {
            PilotResponder.QueueSoloPilotTransmission(
                aircraft,
                readback.Pilot,
                readback.Canonical,
                PilotTransmissionKind.Readback,
                initialContact: false
            );
            List<PilotTransmission> pending = aircraft.PendingPilotTransmissions;
            pending[^1] = pending[^1] with { FrequencyKey = spokenOnKey };
            return;
        }
        PilotResponder.RouteRpoTransmission(aircraft, ctx.SoloTrainingMode, ctx.RpoShowPilotSpeech, readback.Pilot, readback.WarningText);
    }

    private static Pilot.PilotSpeechText BuildContactReadbackNoFreq(AircraftState aircraft, string facilityName, PilotSpeechContext speechContext)
    {
        string spoken = PilotResponder.SpokenReadbackCallsign(aircraft, speechContext);
        return new Pilot.PilotSpeechText($"{facilityName}, so long.", $"{facilityName}, {spoken}, so long.");
    }

    public abstract record ResolvedTarget
    {
        public sealed record Found(PositionConfig Position) : ResolvedTarget;

        public sealed record Ambiguous(IReadOnlyList<PositionConfig> Candidates) : ResolvedTarget;

        public sealed record NotFound : ResolvedTarget;
    }

    /// <summary>
    /// The position a frequency, a position callsign or a TCP code names. A callsign several positions share goes to
    /// <paramref name="facilityHint"/>'s first; a frequency goes to the student's own position first, then to
    /// <paramref name="facilityHint"/>'s, then to the one nearest the aircraft's airport, both named by
    /// <paramref name="listener"/> (<see cref="ArtccConfigResolver.FindPositionsByFrequency"/>).
    /// </summary>
    public static ResolvedTarget ResolveExplicitTarget(string target, ArtccConfigRoot? config, string? facilityHint, FrequencyListener? listener)
    {
        if (config is null)
        {
            return new ResolvedTarget.NotFound();
        }
        string trimmed = target.Trim();

        if (LooksLikeFrequency(trimmed) && double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double mhz))
        {
            PositionConfig? byFreq = config.FindPositionByFrequency(mhz, facilityHint, listener);
            return byFreq is null ? new ResolvedTarget.NotFound() : new ResolvedTarget.Found(byFreq);
        }

        if (trimmed.Contains('_'))
        {
            PositionConfig? byCallsign = config.FindPositionByCallsign(trimmed.ToUpperInvariant(), facilityHint);
            return byCallsign is null ? new ResolvedTarget.NotFound() : new ResolvedTarget.Found(byCallsign);
        }

        // TCP-code path can resolve to multiple positions (consolidated TWR + GND on shared
        // STARS scope). Force the controller to disambiguate rather than silently picking one.
        IReadOnlyList<PositionConfig> byTcp = config.FindPositionsByTcpCodeAnyFacility(trimmed.ToUpperInvariant());
        return byTcp.Count switch
        {
            0 => new ResolvedTarget.NotFound(),
            1 => new ResolvedTarget.Found(byTcp[0]),
            _ => new ResolvedTarget.Ambiguous(byTcp),
        };
    }

    private static bool LooksLikeFrequency(string s)
    {
        // "121.9" / "128.525" — three digits, dot, one or more digits, in the VHF aviation band.
        int dot = s.IndexOf('.');
        if (dot < 1 || dot >= s.Length - 1)
        {
            return false;
        }
        for (int i = 0; i < s.Length; i++)
        {
            if (i == dot)
            {
                continue;
            }
            if (!char.IsDigit(s[i]))
            {
                return false;
            }
        }
        return true;
    }
}
