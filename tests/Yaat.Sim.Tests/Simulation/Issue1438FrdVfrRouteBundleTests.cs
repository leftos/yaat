using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Issue 1438 (S2-SFO-2): VFR routes filed as FRDs off the SFO VOR (e.g. <c>SFO145002 SFO250002</c>) were read as an
/// outdated version of the SFO SID at scenario load, logged "SID SFO145002 not found, using current version SFO5" and
/// rewrote the route to the SID. The reporter's bundle holds no snapshots: the scenario load alone shows the bug.
/// </summary>
public partial class Issue1438FrdVfrRouteBundleTests
{
    private const string RecordingPath = "TestData/issue1438-s2-sfo-2-frd-vfr-routes-recording.yaat-bug-report-bundle.zip";

    private static readonly string[] Callsigns = ["N786RH", "N209JA", "N393ML", "N850SP", "N23AT", "N15824"];

    public Issue1438FrdVfrRouteBundleTests()
    {
        // Pin singletons before any [Fact] body runs (parallel-class race guard).
        TestVnasData.EnsureInitialized();
    }

    [GeneratedRegex(@"^SFO\d{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex SfoFrd();

    [GeneratedRegex(@"(SID|STAR) .* not found", RegexOptions.CultureInvariant)]
    private static partial Regex VersionSubstitutionWarning();

    [Fact]
    public void ScenarioLoad_KeepsFiledSfoFrds_AndReportsNoProcedureSubstitution()
    {
        SessionRecording? recording = RecordingLoader.Load(RecordingPath);
        Assert.True(recording is not null, $"missing fixture {RecordingPath}");

        var engine = new SimulationEngine(RecordingGroundData.Evergreen("FRD route tokens survive the scenario load"), PushPlanStore.CreateShipped());

        // The scenario load a replay performs at t=0.
        List<string> warnings = engine.LoadScenario(
            recording.ScenarioJson,
            recording.RngSeed,
            recording.SessionStartUtc ?? SimScenarioState.ProcessDayUtc
        );

        Assert.DoesNotContain(warnings, w => VersionSubstitutionWarning().IsMatch(w));

        Dictionary<string, (string Route, string NavigationPath)> filed = FiledAircraft(recording.ScenarioJson);
        foreach (string callsign in Callsigns)
        {
            Assert.True(
                filed.TryGetValue(callsign, out (string Route, string NavigationPath) scenario),
                $"{callsign} is not in the bundle's scenario"
            );
            string[] filedFrds =
            [
                .. $"{scenario.Route} {scenario.NavigationPath}"
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Where(t => SfoFrd().IsMatch(t))
                    .Distinct(),
            ];
            Assert.True(filedFrds.Length > 0, $"{callsign} filed no SFO FRD: route '{scenario.Route}', path '{scenario.NavigationPath}'");

            // A delayed spawn is loaded (and its route resolved) at t=0 but waits in the delayed queue.
            AircraftState? aircraft =
                engine.FindAircraft(callsign)
                ?? engine.Scenario?.DelayedQueue.FirstOrDefault(d => d.Aircraft.State.Callsign == callsign)?.Aircraft.State;
            Assert.True(aircraft is not null, $"{callsign} was not loaded");

            // The filed route is kept as written, and every FRD the scenario routes the aircraft over stays on its route.
            Assert.Equal(scenario.Route, aircraft.FlightPlan.Route);
            string[] navNames = [.. aircraft.Targets.NavigationRoute.Select(n => n.Name)];
            foreach (string frd in filedFrds)
            {
                Assert.True(navNames.Contains(frd), $"{callsign}: filed FRD {frd} missing from the navigation route '{string.Join(' ', navNames)}'");
            }

            Assert.Null(aircraft.Procedure.ActiveSidId);
        }
    }

    private static Dictionary<string, (string Route, string NavigationPath)> FiledAircraft(string scenarioJson)
    {
        using var doc = JsonDocument.Parse(scenarioJson);
        var filed = new Dictionary<string, (string Route, string NavigationPath)>(StringComparer.Ordinal);
        foreach (JsonElement ac in doc.RootElement.GetProperty("aircraft").EnumerateArray())
        {
            string route =
                (ac.TryGetProperty("flightplan", out JsonElement fp) && fp.TryGetProperty("route", out JsonElement r)) ? r.GetString() ?? "" : "";
            string path =
                (ac.TryGetProperty("startingConditions", out JsonElement sc) && sc.TryGetProperty("navigationPath", out JsonElement p))
                    ? p.GetString() ?? ""
                    : "";
            filed[ac.GetProperty("aircraftId").GetString() ?? ""] = (route, path);
        }

        return filed;
    }
}
