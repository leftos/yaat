using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Oracle;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The claim <see cref="SfoGiveWayPrefixFixture"/> rests on: an engine that restores the recording's band state behaves as a
/// fresh replay to that second does under the same clearances, second by simulated second. A restore that silently dropped
/// state the snapshot does not carry would change what the SFO give-way tests assert.
///
/// <para>
/// The comparison is behavioural — each run's callsigns, and each aircraft's position, heading, ground speed, indicated
/// airspeed, altitude and phase chain — rather than a tree comparison of the two snapshots. Four families of leaf can never
/// match between any two runs, none of them behaviour: strip ids are Guid-minted per print, a restored phase's
/// initialization and a line-up's planned manoeuvre are deliberately deferred to its first tick, and a restored aircraft's
/// layout id is the resolved layout's own (its case differs from the recorded one). <see cref="SnapshotTreeDiff"/> is still
/// what a failure prints, filtered of those families, so the diagnostic shows the state that does matter.
/// </para>
/// </summary>
public class SfoPrefixRestoreFidelityTests(ITestOutputHelper output, SfoGiveWayPrefixFixture sfo) : IClassFixture<SfoGiveWayPrefixFixture>
{
    /// <summary>The band's tests follow the pair to t=2400; the runs are compared at least that far.</summary>
    private const int SfoCompareThroughSecond = 2400;

    [Fact]
    public void RestoredInTheCrossingBand_TicksAsAFreshReplay()
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        if (!sfo.Available)
        {
            return;
        }

        var groundData = RecordingGroundData.VersionPinned(SfoGiveWayPrefixFixture.BundlePath, SfoGiveWayPrefixFixture.LayoutWhy);
        var fresh = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        fresh.Replay(sfo.Recording, SfoGiveWayPrefixFixture.BeforeTaxiClearance);
        for (int t = SfoGiveWayPrefixFixture.BeforeTaxiClearance; t < SfoGiveWayPrefixFixture.FirstBandSecond; t++)
        {
            fresh.TickOneSecond();
        }

        SimulationEngine restored = Assert.IsType<SimulationEngine>(sfo.NewEngine());

        // A representative continuation: the band's tests vary, and this one removes the frozen 1R holder, then clears
        // UAL2237 across 1R.
        fresh.DeleteAircraft("UAL512", "the shared-prefix fidelity pin");
        restored.DeleteAircraft("UAL512", "the shared-prefix fidelity pin");
        Assert.True(fresh.SendCommand("UAL2237", "CROSS 1R").Success, "CROSS 1R was refused on the fresh replay");
        Assert.True(restored.SendCommand("UAL2237", "CROSS 1R").Success, "CROSS 1R was refused on the restore");

        for (int t = SfoGiveWayPrefixFixture.FirstBandSecond + 1; t <= SfoCompareThroughSecond; t++)
        {
            TickAndCompare(fresh, restored, t);
        }
    }

    /// <summary>Ticks both engines one second and compares what each aircraft is doing at the new second.</summary>
    private static void TickAndCompare(SimulationEngine fresh, SimulationEngine restored, int second)
    {
        fresh.TickOneSecond();
        restored.TickOneSecond();

        Dictionary<string, AircraftState> freshByCallsign = ByCallsign(fresh);
        Dictionary<string, AircraftState> restoredByCallsign = ByCallsign(restored);

        List<string> freshOnly = [.. freshByCallsign.Keys.Except(restoredByCallsign.Keys, StringComparer.Ordinal)];
        List<string> restoredOnly = [.. restoredByCallsign.Keys.Except(freshByCallsign.Keys, StringComparer.Ordinal)];
        if ((freshOnly.Count > 0) || (restoredOnly.Count > 0))
        {
            Fail(
                second,
                fresh,
                restored,
                $"callsigns: fresh-only [{string.Join(", ", freshOnly)}], restore-only [{string.Join(", ", restoredOnly)}]"
            );
        }

        foreach ((string callsign, AircraftState aircraft) in freshByCallsign.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            AircraftState other = restoredByCallsign[callsign];
            Compare(second, fresh, restored, callsign, "Latitude", aircraft.Position.Lat, other.Position.Lat);
            Compare(second, fresh, restored, callsign, "Longitude", aircraft.Position.Lon, other.Position.Lon);
            Compare(second, fresh, restored, callsign, "TrueHeading", aircraft.TrueHeading.Degrees, other.TrueHeading.Degrees);
            Compare(second, fresh, restored, callsign, "GroundSpeed", aircraft.GroundSpeed, other.GroundSpeed);
            Compare(second, fresh, restored, callsign, "IndicatedAirspeed", aircraft.IndicatedAirspeed, other.IndicatedAirspeed);
            Compare(second, fresh, restored, callsign, "Altitude", aircraft.Altitude, other.Altitude);
            Compare(
                second,
                fresh,
                restored,
                callsign,
                "CurrentPhase",
                aircraft.Phases?.CurrentPhase?.GetType().Name ?? "(none)",
                other.Phases?.CurrentPhase?.GetType().Name ?? "(none)"
            );
            Compare(second, fresh, restored, callsign, "Phases", PhaseChain(aircraft), PhaseChain(other));
        }
    }

    private static Dictionary<string, AircraftState> ByCallsign(SimulationEngine engine) =>
        engine.World.GetSnapshot().ToDictionary(a => a.Callsign, StringComparer.Ordinal);

    /// <summary>The phase chain's type names in order, the current phase included.</summary>
    private static string PhaseChain(AircraftState aircraft) => string.Join(" > ", (aircraft.Phases?.Phases ?? []).Select(p => p.GetType().Name));

    private static void Compare<T>(
        int second,
        SimulationEngine fresh,
        SimulationEngine restored,
        string callsign,
        string field,
        T freshValue,
        T restoredValue
    )
    {
        if (EqualityComparer<T>.Default.Equals(freshValue, restoredValue))
        {
            return;
        }

        Fail(second, fresh, restored, $"{callsign}.{field}: fresh={freshValue} restore={restoredValue}");
    }

    /// <summary>Fails with the mismatch and the two captures' differences, minus the families a restore never reproduces.</summary>
    private static void Fail(int second, SimulationEngine fresh, SimulationEngine restored, string mismatch)
    {
        IReadOnlyList<SnapshotDivergence> divergences =
        [
            .. SnapshotTreeDiff.Compare(fresh.CaptureSnapshot(), restored.CaptureSnapshot()).Where(d => !IsKnownBenign(d.Path)),
        ];
        Assert.Fail($"t={second}: the restored run diverges from the fresh replay: {mismatch}\n{Describe(divergences)}");
    }

    /// <summary>
    /// The leaf families that cannot match between any two runs of a recording, none of them behaviour: a strip's id is
    /// minted from <c>Guid.NewGuid()</c> at print time (and the bay racks and printer queues hold those ids), a restored
    /// phase is left uninitialised so its first tick rebuilds its route slice or re-plans its line-up, and a restored
    /// aircraft carries the resolved layout's own <c>AirportId</c> rather than the recorded spelling. Only the diagnostic
    /// is shaped by this: the behavioural comparison above is what decides whether the pin passes.
    /// </summary>
    private static bool IsKnownBenign(string path)
    {
        if (path.StartsWith("Server.Strips", StringComparison.Ordinal) || path.EndsWith(".LayoutAirportId", StringComparison.Ordinal))
        {
            return true;
        }

        if (!path.Contains("Phases.Phases[", StringComparison.Ordinal))
        {
            return false;
        }

        return path.Contains(".Initialized", StringComparison.Ordinal)
            || path.Contains(".ManeuverState", StringComparison.Ordinal)
            || path.Contains(".Navigator", StringComparison.Ordinal)
            || path.Contains(".PlanStartLat", StringComparison.Ordinal)
            || path.Contains(".PlanStartLon", StringComparison.Ordinal)
            || path.Contains(".PlanStartHeadingDeg", StringComparison.Ordinal)
            || path.Contains(".RouteSegmentIndex", StringComparison.Ordinal);
    }

    private static string Describe(IReadOnlyList<SnapshotDivergence> divergences) =>
        divergences.Count == 0
            ? "(no other difference between the two captures)"
            : string.Join("\n", divergences.Take(100).Select(d => $"{d.Path}: {d.Left} | {d.Right}"))
                + (divergences.Count > 100 ? $"\n… {divergences.Count - 100} more" : "");
}
