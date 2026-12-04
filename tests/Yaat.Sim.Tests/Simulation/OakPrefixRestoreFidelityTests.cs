using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Oracle;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The claim <see cref="OakPrefixFixture"/> rests on: an engine that restores the recording's shared prefix behaves as a
/// fresh replay to that second does under the same taxi and takeoff clearances, second by simulated second. A restore that
/// silently dropped state the snapshot does not carry would change what the three Oak hold-short classes assert.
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
public class OakPrefixRestoreFidelityTests(ITestOutputHelper output, OakPrefixFixture oak) : IClassFixture<OakPrefixFixture>
{
    private const string Callsign = "N45912";

    private const string ExitingTraffic = "N314WN";

    private const string Taxi = "TAXI D C HS E RWY 28R";

    /// <summary>Hang guard for the taxi to the hold short of E, in simulated seconds.</summary>
    private const int TaxiToHoldLimitSeconds = 900;

    /// <summary>How long after the CTO the two runs are compared once the aircraft holds short of E.</summary>
    private const int SecondsAfterCto = 60;

    /// <summary>
    /// The sequence the Oak hold-short tests run through <c>EngineHeldShortOfEWithTrafficOnE</c>: N314WN lands on E, N45912
    /// taxis to the hold short of E and waits there for the traffic, and only then is N314WN removed and the CTO given.
    /// </summary>
    [Fact]
    public void HeldShortOfEWithTrafficOnE_RestoredAtTheTaxi_TicksAsAFreshReplay()
    {
        if (!oak.Available)
        {
            return;
        }

        (SimulationEngine fresh, SimulationEngine restored) = StartRuns(oak.Recording);

        Assert.True(fresh.SendCommand(Callsign, Taxi).Success, "the taxi was refused on the fresh replay");
        Assert.True(restored.SendCommand(Callsign, Taxi).Success, "the taxi was refused on the restore");

        int heldAt = TickToHoldShort(fresh, restored, requireTraffic: true);
        Assert.True(fresh.FindAircraft(ExitingTraffic) is not null, $"test premise: {ExitingTraffic} is still on E when {Callsign} holds short");

        Assert.True(fresh.SendCommand(ExitingTraffic, "DEL").Success, $"DEL {ExitingTraffic} was refused on the fresh replay");
        Assert.True(restored.SendCommand(ExitingTraffic, "DEL").Success, $"DEL {ExitingTraffic} was refused on the restore");
        TickAfterCto(fresh, restored, heldAt);
    }

    /// <summary>
    /// The sequence the Oak tests run through <c>EngineTaxiing</c>: N314WN is removed before the taxi, and N45912 taxis to
    /// the hold short of E with E clear.
    /// </summary>
    [Fact]
    public void EngineTaxiing_RestoredAtTheTaxi_TicksAsAFreshReplay()
    {
        if (!oak.Available)
        {
            return;
        }

        (SimulationEngine fresh, SimulationEngine restored) = StartRuns(oak.Recording);

        Assert.True(fresh.SendCommand(ExitingTraffic, "DEL").Success, $"DEL {ExitingTraffic} was refused on the fresh replay");
        Assert.True(restored.SendCommand(ExitingTraffic, "DEL").Success, $"DEL {ExitingTraffic} was refused on the restore");
        Assert.True(fresh.SendCommand(Callsign, Taxi).Success, "the taxi was refused on the fresh replay");
        Assert.True(restored.SendCommand(Callsign, Taxi).Success, "the taxi was refused on the restore");

        int heldAt = TickToHoldShort(fresh, restored, requireTraffic: false);
        TickAfterCto(fresh, restored, heldAt);
    }

    /// <summary>A fresh replay and a restored engine both at the prefix, with this test's SimLog in place before either.</summary>
    private (SimulationEngine Fresh, SimulationEngine Restored) StartRuns(SessionRecording recording)
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var fresh = new SimulationEngine(RecordingGroundData.Evergreen(OakPrefixFixture.LayoutWhy), PushPlanStore.CreateShipped());
        fresh.Replay(recording, OakPrefixFixture.JustBeforeTaxi);
        return (fresh, Assert.IsType<SimulationEngine>(oak.NewEngine()));
    }

    /// <summary>Ticks both runs to the hold short of E, comparing every second, and returns the second it is reached.</summary>
    private static int TickToHoldShort(SimulationEngine fresh, SimulationEngine restored, bool requireTraffic)
    {
        for (int i = 1; i <= TaxiToHoldLimitSeconds; i++)
        {
            int second = OakPrefixFixture.JustBeforeTaxi + i;
            TickAndCompare(fresh, restored, second);
            if (HoldsShortOfE(fresh, requireTraffic))
            {
                return second;
            }
        }

        Assert.Fail($"{Callsign} never reached the hold short of E within {TaxiToHoldLimitSeconds}s");
        return 0;
    }

    private static void TickAfterCto(SimulationEngine fresh, SimulationEngine restored, int heldAt)
    {
        Assert.True(fresh.SendCommand(Callsign, "CTO").Success, "CTO was refused on the fresh replay");
        Assert.True(restored.SendCommand(Callsign, "CTO").Success, "CTO was refused on the restore");
        for (int i = 1; i <= SecondsAfterCto; i++)
        {
            TickAndCompare(fresh, restored, heldAt + i);
        }
    }

    private static bool HoldsShortOfE(SimulationEngine engine, bool requireTraffic)
    {
        AircraftState? aircraft = engine.FindAircraft(Callsign);
        if (aircraft?.Phases?.CurrentPhase is not HoldingShortPhase { HoldShort.TargetName: { } target })
        {
            return false;
        }

        if (!string.Equals(target, "E", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !requireTraffic || engine.FindAircraft(ExitingTraffic) is { IsOnGround: true };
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
