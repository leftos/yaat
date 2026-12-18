using System.Globalization;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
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
/// match between any two runs, none of them behaviour: strip ids are Guid-minted per print, a restored taxiing phase's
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

        SimulationEngine fresh = sfo.NewFreshEngine();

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

    /// <summary>
    /// The first second after the restore alone, with no commands in between: every aircraft's speed, its targets and its ground
    /// speed limits, and its pose, against the fresh replay's at the same second. A crossing's slice the restore had not yet built
    /// leaves the ground conflict detector's first pass reading the aircraft's stale entry segment, which no later second undoes.
    /// </summary>
    [Fact]
    public void RestoredInTheCrossingBand_FirstTickMatchesAFreshReplay()
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        if (!sfo.Available)
        {
            return;
        }

        SimulationEngine fresh = sfo.NewFreshEngine();

        SimulationEngine restored = Assert.IsType<SimulationEngine>(sfo.NewEngine());
        Assert.Contains(restored.World.GetSnapshot(), a => a.Phases?.CurrentPhase is CrossingRunwayPhase { Status: PhaseStatus.Active });

        fresh.TickOneSecond();
        restored.TickOneSecond();

        var restoredByCallsign = restored.World.GetSnapshot().ToDictionary(a => a.Callsign, StringComparer.Ordinal);
        List<string> mismatches = [];
        foreach (AircraftState aircraft in fresh.World.GetSnapshot().OrderBy(a => a.Callsign, StringComparer.Ordinal))
        {
            if (!restoredByCallsign.TryGetValue(aircraft.Callsign, out AircraftState? other))
            {
                mismatches.Add($"{aircraft.Callsign}: missing from the restore");
                continue;
            }

            Check(mismatches, aircraft.Callsign, "GroundSpeed", aircraft.GroundSpeed, other.GroundSpeed);
            Check(mismatches, aircraft.Callsign, "Targets.TargetSpeed", aircraft.Targets.TargetSpeed, other.Targets.TargetSpeed);
            Check(mismatches, aircraft.Callsign, "Ground.SpeedLimit", aircraft.Ground.SpeedLimit, other.Ground.SpeedLimit);
            Check(
                mismatches,
                aircraft.Callsign,
                "Ground.BrakedByDetectorLastPass",
                aircraft.Ground.BrakedByDetectorLastPass,
                other.Ground.BrakedByDetectorLastPass
            );
            Check(mismatches, aircraft.Callsign, "Latitude", aircraft.Position.Lat, other.Position.Lat);
            Check(mismatches, aircraft.Callsign, "Longitude", aircraft.Position.Lon, other.Position.Lon);
            Check(mismatches, aircraft.Callsign, "TrueHeading", aircraft.TrueHeading.Degrees, other.TrueHeading.Degrees);
        }

        Assert.True(
            mismatches.Count == 0,
            $"t={SfoGiveWayPrefixFixture.FirstBandSecond + 1}: the restore's first tick differs from the fresh replay's:\n"
                + string.Join("\n", mismatches)
        );
    }

    /// <summary>
    /// The remaining path a restored tug move hands the outline sweep and the turn-entry brake on its next pass: the same
    /// samples, at the same distances along, as the fresh replay's, whose cached simulation is anchored where it last ran.
    /// </summary>
    [Fact]
    public void RestoredPushback_RemainingPathMatchesTheFreshReplays()
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        if (!sfo.Available)
        {
            return;
        }

        SimulationEngine fresh = sfo.NewFreshEngine();
        SimulationEngine restored = Assert.IsType<SimulationEngine>(sfo.NewEngine());

        AircraftState freshTow = fresh.World.GetSnapshot().Single(a => a.Callsign == "UAL1390");
        AircraftState restoredTow = restored.World.GetSnapshot().Single(a => a.Callsign == "UAL1390");
        PushbackPhase freshMove = Assert.IsType<PushbackPhase>(freshTow.Phases?.CurrentPhase);
        PushbackPhase restoredMove = Assert.IsType<PushbackPhase>(restoredTow.Phases?.CurrentPhase);

        // The path the outline sweep and the turn-entry brake read, as each run would hand it to them on the next pass.
        string[] freshPath = [.. freshMove.RemainingPath(freshTow, PushbackPhase.RunContinuation(freshTow)).Select(Describe)];
        string[] restoredPath = [.. restoredMove.RemainingPath(restoredTow, PushbackPhase.RunContinuation(restoredTow)).Select(Describe)];

        Assert.Equal(freshPath, restoredPath);

        static string Describe((PushbackPose Pose, double AlongFt) sample) =>
            string.Create(
                CultureInfo.InvariantCulture,
                $"{sample.AlongFt:R} ft: {sample.Pose.Position.Lat:R},{sample.Pose.Position.Lon:R} nose {sample.Pose.NoseTrueDeg:R}"
            );
    }

    private static void Check<T>(List<string> mismatches, string callsign, string field, T freshValue, T restoredValue)
    {
        if (!EqualityComparer<T>.Default.Equals(freshValue, restoredValue))
        {
            mismatches.Add(string.Create(CultureInfo.InvariantCulture, $"{callsign}.{field}: fresh={freshValue} restore={restoredValue}"));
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
    /// taxiing phase is left uninitialised so its first tick rebuilds its route slice, a line-up re-plans its manoeuvre on
    /// that tick, and a restored aircraft carries the resolved layout's own <c>AirportId</c> rather than the recorded
    /// spelling. Only the diagnostic is shaped by this: the behavioural comparison above is what decides whether the pin
    /// passes.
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
