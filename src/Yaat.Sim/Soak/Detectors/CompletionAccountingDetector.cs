using Yaat.Sim.Training;

namespace Yaat.Sim.Soak.Detectors;

/// <summary>
/// Tier A: an aircraft that leaves the world with no completed record. The detector keeps the previous second's aircraft
/// references; one that is no longer in the snapshot (removed, or replaced by a same-callsign spawn) while its
/// <see cref="AircraftState.CompletionReason"/> is still Active is a silent despawn, since the world records an exit only
/// for a stamped aircraft. One instant HardFailure finding per despawn, keyed and owned by the callsign. Live-traffic
/// shadows are not completions and are skipped. A pure phantom ghost track (<see cref="AircraftGhostTrack.IsUnsupported"/>
/// without <see cref="AircraftGhostTrack.IsOverlay"/>) is dropped without completing and is skipped; an overlay ghost on a real
/// aircraft is still reported. An aircraft spawned and removed inside one second is never seen.
/// </summary>
public sealed class CompletionAccountingDetector(FindingAggregator aggregator) : ISoakDetector
{
    public const string DetectorId = "completion-accounting";

    private List<AircraftState> _previous = [];

    public string Id => DetectorId;

    public SoakTier Tier => SoakTier.HardFailure;

    public void Observe(SoakTickContext ctx)
    {
        var present = new HashSet<AircraftState>(ctx.Snapshot, ReferenceEqualityComparer.Instance);
        foreach (AircraftState previous in _previous)
        {
            if (!present.Contains(previous) && IsSilentDespawn(previous))
            {
                Report(previous, ctx.ElapsedSeconds);
            }
        }

        _previous = SoakSnapshot.Ordered(ctx.Snapshot);
    }

    public void Finish(SoakTickContext ctx)
    {
        // Every despawn is opened and closed on the second it is seen, so nothing is left open.
    }

    private static bool IsSilentDespawn(AircraftState aircraft) =>
        !aircraft.IsShadow && (aircraft.CompletionReason == CompletionReason.Active) && !IsPurePhantom(aircraft);

    private static bool IsPurePhantom(AircraftState aircraft) => aircraft.Ghost.IsUnsupported && !aircraft.Ghost.IsOverlay;

    private void Report(AircraftState aircraft, double atSeconds)
    {
        string phase = aircraft.Phases?.CurrentPhase?.Name ?? "no phase";
        aggregator.Open(
            new SoakConditionOpen(
                DetectorId,
                aircraft.Callsign,
                aircraft.Callsign,
                Tier,
                atSeconds,
                $"left the world with no completion record ({phase})",
                null,
                null
            )
        );
        aggregator.Close(DetectorId, aircraft.Callsign, atSeconds);
    }
}
