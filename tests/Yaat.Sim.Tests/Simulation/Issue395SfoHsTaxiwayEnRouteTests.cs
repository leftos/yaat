using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// E2E tests for GitHub issue #395: a taxiway hold-short target that the cleared taxiways already
/// cross en route must not be appended to the path as a routing waypoint.
///
/// Recording: S2-SFO-3 | High Intensity — SKW6887 (CRJ7) spawns at parking F5 at t=37 with the
/// preset <c>TAXI T7A A A1 1R HS H</c>. Taxiway A crosses H on the way to A1, so the controller
/// meant "T7A, A, A1 to runway 1R, hold short of H on the way". The HS-taxiway fold
/// (<c>GroundCommandHandler.AugmentPathWithHoldShortTaxiways</c>, added for OAK
/// <c>TAXI D C HS E RWY 28R</c> where E lies BEYOND the last cleared taxiway) appended H after A1,
/// and the pathfinder obliged: A1 → A2 → M1 → A → H → the 1R bar on H — 170 segments crossing
/// 01L/19R twice, echoed as <c>T7A A A1 A2 M1 A H HS H RWY 1R</c>. The aircraft held short of H
/// correctly, then after RES flew the loop.
///
/// The fix resolves the clearance as cleared first and only folds the HS taxiway when the
/// as-cleared route cannot bind the target en route, reach the destination, and continue on a
/// cleared taxiway past the hold-short. The T-junction shape behind that last criterion (the
/// cleared path merely touches the HS taxiway and then reaches the runway over free numbered
/// pavement) has no known reproduction on the OAK/SFO layouts; it is guarded by construction only.
/// </summary>
public class Issue395SfoHsTaxiwayEnRouteTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/issue395-sfo-hs-taxiway-en-route-recording.zip";
    private const string Callsign = "SKW6887";
    private const int JustAfterSpawn = 40;

    private static SessionRecording? LoadRecording() => RecordingLoader.Load(RecordingPath);

    private SimulationEngine? BuildEngine()
    {
        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            return null;
        }

        var groundData = RecordingGroundData.Evergreen("an en-route HS taxiway not becoming a waypoint");
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        return new SimulationEngine(groundData, PushPlanStore.CreateShipped());
    }

    private static AirportGroundLayout? LoadSfo()
    {
        TestVnasData.EnsureInitialized();
        string path = Path.Combine("TestData", "sfo.geojson");
        return File.Exists(path) ? GeoJsonParser.Parse("SFO", File.ReadAllText(path), null, TestLayoutInputs.For("SFO", videoMap: null)) : null;
    }

    private static List<string> SegmentTaxiways(TaxiRoute route) =>
        [.. route.Segments.Select(s => s.TaxiwayName).Distinct(StringComparer.OrdinalIgnoreCase)];

    private void LogRoute(string label, TaxiRoute route)
    {
        output.WriteLine($"[{label}] segments={route.Segments.Count} sequence=\"{route.FormatTaxiwaySequence()}\" summary=\"{route.ToSummary()}\"");
        output.WriteLine($"[{label}] taxiways=[{string.Join(", ", SegmentTaxiways(route))}]");
        output.WriteLine($"[{label}] warnings=[{string.Join(" | ", route.Warnings)}]");
        foreach (HoldShortPoint hs in route.HoldShortPoints)
        {
            output.WriteLine($"[{label}]   HS node={hs.NodeId} target={hs.TargetName} reason={hs.Reason}");
        }
    }

    /// <summary>
    /// The route the controller meant: T7A, A, A1 to the 1R bar, holding short of H on A. No
    /// detour via A2/M1/H, no runway crossing.
    /// </summary>
    private static void AssertCleanRouteToRunway1R(TaxiRoute route)
    {
        Assert.Equal("T7A A A1", route.FormatTaxiwaySequence());

        List<string> taxiways = SegmentTaxiways(route);
        Assert.DoesNotContain("A2", taxiways, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("M1", taxiways, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("H", taxiways, StringComparer.OrdinalIgnoreCase);

        Assert.DoesNotContain(route.HoldShortPoints, hs => hs.Reason == HoldShortReason.RunwayCrossing);
        Assert.Single(
            route.HoldShortPoints,
            hs => (hs.Reason == HoldShortReason.ExplicitHoldShort) && string.Equals(hs.TargetName, "H", StringComparison.OrdinalIgnoreCase)
        );
        Assert.Contains(
            route.HoldShortPoints,
            hs => (hs.Reason == HoldShortReason.DestinationRunway) && string.Equals(hs.TargetName, "1R", StringComparison.OrdinalIgnoreCase)
        );

        string summary = route.ToSummary();
        Assert.Contains("HS H", summary, StringComparison.Ordinal);
        Assert.Contains("RWY 1R", summary, StringComparison.Ordinal);
        Assert.DoesNotContain(route.Warnings, w => w.Contains("not in the route issued", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Skw6887_HsH_RouteStaysOnAToA1()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if (recording is null || engine is null)
        {
            return;
        }

        engine.Replay(recording, JustAfterSpawn);

        AircraftState? aircraft = engine.FindAircraft(Callsign);
        Assert.NotNull(aircraft);
        TaxiRoute? route = aircraft.Ground.AssignedTaxiRoute;
        Assert.NotNull(route);
        LogRoute("replay", route);

        AssertCleanRouteToRunway1R(route);
    }

    [Fact]
    public void Skw6887_HoldsShortOfH_ThenResumesToRunway1R()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if (recording is null || engine is null)
        {
            return;
        }

        engine.Replay(recording, JustAfterSpawn);
        Assert.NotNull(engine.FindAircraft(Callsign));

        HoldingShortPhase? holdShortH = null;
        for (int t = 0; t < 300; t++)
        {
            engine.ReplayOneSecond();
            AssertNoOverlapWith(engine, Callsign, StandoffTraffic);
            AircraftState? ac = engine.FindAircraft(Callsign);
            Assert.NotNull(ac);
            Assert.False(
                ac.Phases?.CurrentPhase is CrossingRunwayPhase,
                $"Entered a runway crossing before holding short of H at t={JustAfterSpawn + t}"
            );

            if (ac.Phases?.CurrentPhase is HoldingShortPhase hs && string.Equals(hs.HoldShort.TargetName, "H", StringComparison.OrdinalIgnoreCase))
            {
                holdShortH = hs;
                output.WriteLine($"{Callsign} holding short of H after {t}s");
                break;
            }
        }

        Assert.NotNull(holdShortH);

        CommandResult result = engine.SendCommand(Callsign, "RES");
        Assert.True(result.Success, $"RES failed: {result.Message}");

        // Keep replaying the recording's other actions (the LUAW/CTO cycle that drains the 1R
        // departure queue ahead of SKW6887) — TickOneSecond would leave that queue frozen. FFT756 comes head-on at SKW6887 on A
        // near nodes 87/88: both stop short, the amber wait-cycle line is said, and the RPO deletes FFT756.
        HoldingShortPhase? holdShort1R = null;
        bool standoffBroken = false;
        for (int t = 0; t < 600; t++)
        {
            engine.ReplayOneSecond();
            AssertNoOverlapWith(engine, Callsign, StandoffTraffic);
            if (!standoffBroken && StandoffBreak.IsAnnounced(engine, Callsign, StandoffTraffic))
            {
                StandoffBreak.AssertAmberThenDelete(engine, (Callsign, StandoffTraffic), engine.ReplayOneSecond, withinSeconds: 0);
                output.WriteLine($"{Callsign}/{StandoffTraffic} standoff broken {t}s after RES: {StandoffTraffic} deleted");
                standoffBroken = true;
            }

            AircraftState? ac = engine.FindAircraft(Callsign);
            Assert.NotNull(ac);
            Assert.False(ac.Phases?.CurrentPhase is CrossingRunwayPhase, $"Entered a runway crossing on the way to 1R at +{t}s after RES");

            if (t % 60 == 0)
            {
                TaxiRoute? route = ac.Ground.AssignedTaxiRoute;
                output.WriteLine(
                    $"+{t}s phase={ac.Phases?.CurrentPhase?.GetType().Name} ias={ac.IndicatedAirspeed:F0} twy={ac.Ground.CurrentTaxiway} "
                        + $"seg={route?.CurrentSegmentIndex}/{route?.Segments.Count} queue={ac.Ground.RunwayQueuePosition} yield={ac.Ground.AutoYieldTarget}"
                );
            }

            if (ac.Phases?.CurrentPhase is HoldingShortPhase hs && string.Equals(hs.HoldShort.TargetName, "1R", StringComparison.OrdinalIgnoreCase))
            {
                holdShort1R = hs;
                output.WriteLine($"{Callsign} holding short of 1R {t}s after RES");
                break;
            }
        }

        Assert.True(standoffBroken, $"staging: no {Callsign}/{StandoffTraffic} standoff formed after RES");
        Assert.NotNull(holdShort1R);
    }

    /// <summary>The aircraft that comes head-on at SKW6887 on A after its RES.</summary>
    private const string StandoffTraffic = "FFT756";

    /// <summary>Fails when <paramref name="callsign"/>'s outline touches any other ground aircraft's.</summary>
    private static void AssertNoOverlapWith(SimulationEngine engine, string callsign, string traffic)
    {
        double clearanceFt = StandoffBreak.ClearanceFt(engine, callsign, traffic);
        Assert.True(clearanceFt > 0.0, $"{callsign}/{traffic} outlines touched ({clearanceFt:F2} ft)");
    }

    /// <summary>
    /// Layout-level twin of the replay test — the same clearance issued from parking F5 on the real
    /// SFO layout, with no recording and no node ids.
    /// </summary>
    [Fact]
    public void TaxiT7aAA1_1R_HsH_FromF5_DoesNotDetourViaH()
    {
        AirportGroundLayout? layout = LoadSfo();
        if (layout is null)
        {
            return;
        }

        GroundNode? f5 = layout.FindParkingByName("F5");
        Assert.NotNull(f5);

        var ac = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "CRJ7",
            Position = f5.Position,
            TrueHeading = new TrueHeading(349),
            Altitude = 13,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "SFO" },
            Phases = new PhaseList(),
        };

        ParseResult<ParsedCommand> parsed = CommandParser.Parse("TAXI T7A A A1 1R HS H");
        Assert.True(parsed.IsSuccess, $"parse failed: {parsed.Reason}");
        TaxiCommand taxi = Assert.IsType<TaxiCommand>(parsed.Value);

        CommandResult result = GroundCommandHandler.TryTaxi(ac, taxi, layout);
        Assert.True(result.Success, $"TAXI failed: {result.Message}");
        TaxiRoute? route = ac.Ground.AssignedTaxiRoute;
        Assert.NotNull(route);
        LogRoute("layout", route);

        AssertCleanRouteToRunway1R(route);
    }
}
