using System.Collections.Immutable;
using System.Text.Json;
using Xunit;
using Yaat.Sim.Asdex;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Simulation.Asdex;

/// <summary>
/// The ASDE-X Safety Logic detector pass on the bare engine: <see cref="SimulationEngine.TickAsdexAlerts"/> reads the
/// scenario's pushed configuration, runs the stateless detector over the world, and diffs the result against the
/// alerts the scenario is already holding. Only the diff leaves the engine, through
/// <see cref="IStateChangeConsumer.OnAsdexAlertsChanged"/>, because CRC's alert topic is additive with an explicit
/// delete. The standing set is snapshotted scenario state, so a replay, a rewind and a session restore all land on
/// the alert picture the live room had rather than re-announcing everything that was already up.
/// </summary>
public class AsdexAlertStepTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public AsdexAlertStepTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private SimulationEngine? Engine() => _zoa is null ? null : AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);

    /// <summary>SFO, the facility the taxiway-landing tests alert at.</summary>
    private const string Sfo = "SFO";

    /// <summary>OAK 28R, the runway the tests close.</summary>
    private static RunwayInfo Oak28R() =>
        NavigationDatabase.Instance.GetRunway("OAK", "28R")
        ?? NavigationDatabase.Instance.GetRunway("KOAK", "28R")
        ?? throw new InvalidOperationException("OAK 28R is not in navdata");

    /// <summary>A point on the 28R centreline 1,500 ft past its threshold, where the scenario's one aircraft is put.</summary>
    private static LatLon OnTheRunway()
    {
        RunwayInfo runway = Oak28R();
        return GeoMath.ProjectPoint(new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), runway.TrueHeading, 1500 / GeoMath.FeetPerNm);
    }

    /// <summary>Well clear of <see cref="RunwayArea"/>, on the field but off every configured footprint.</summary>
    private static readonly LatLon OffTheRunway = new(37.7350, -122.2100);

    /// <summary>The footprint ring a CRC surface display pushes for the runway: a box around <see cref="OnTheRunway"/>.</summary>
    private static IReadOnlyList<LatLon> RunwayArea()
    {
        const double Half = 0.002;
        LatLon centre = OnTheRunway();
        return
        [
            new(centre.Lat - Half, centre.Lon - Half),
            new(centre.Lat + Half, centre.Lon - Half),
            new(centre.Lat + Half, centre.Lon + Half),
            new(centre.Lat - Half, centre.Lon + Half),
        ];
    }

    private static AsdexSafetyLogicConfig ClosedRunways(params string[] runwayIds) =>
        new(
            [.. runwayIds.Select(id => new AsdexRunwayConfig(id, RunwayArea(), IsClosed: true))],
            "WEST-PLAN",
            [],
            RunwayConfigurationChosen: false,
            AsdexSafetyLogicConfig.NoSeconds,
            AsdexSafetyLogicConfig.NoSeconds
        );

    /// <summary>
    /// Puts the scenario's one aircraft onto the configured footprint, rolling down the 28R centreline at 80 kt: a runway
    /// user, which a stopped aircraft is not.
    /// </summary>
    private static AircraftState PutOnTheRunway(SimulationEngine engine)
    {
        RunwayInfo runway = Oak28R();
        AircraftState ac = engine.World.GetSnapshot()[0];
        ac.Position = OnTheRunway();
        ac.TrueHeading = runway.TrueHeading;
        ac.TrueTrack = runway.TrueHeading;
        ac.IsOnGround = true;
        ac.Altitude = runway.ElevationFt;
        ac.IndicatedAirspeed = 80;
        // Off its parking phase and holding 80 kt, so a whole second of physics keeps it rolling down the runway.
        ac.Phases = new PhaseList();
        ac.Targets.TargetSpeed = 80;
        return ac;
    }

    [Fact]
    public void Tick_WithAClosedRunwayAndAnAircraftOnIt_RaisesTheAlert_AndTellsTheConsumer()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var spine = new SpineCapturingHost(engine);
        engine.ApplyRecordedAsdexSafetyLogic(new RecordedAsdexSafetyLogicChange(0, "OAK", ClosedRunways("28R")));
        AircraftState ac = PutOnTheRunway(engine);

        // Through the whole second, not the body alone: the spine entry is what has to deliver this on every run kind.
        engine.RunSecond(spine);

        AsdexSafetyAlert standing = Assert.Single(engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault("OAK", SimScenarioState.NoAsdexAlerts).Values);
        Assert.Equal(AsdexAlertKind.ClosedRunway, standing.Kind);
        Assert.Equal([ac.Callsign], standing.Callsigns);
        Assert.Equal(["RWY 28R", ac.Callsign, "RWY CLOSED"], standing.MessageLines);

        (IReadOnlyList<AsdexSafetyAlert> newAlerts, IReadOnlyList<string> clearedAlertIds) = Assert.Single(spine.AsdexAlertChanges);
        Assert.Equal(standing.Id, Assert.Single(newAlerts).Id);
        Assert.Empty(clearedAlertIds);

        // A second tick with the same picture is silent: the id is the display's identity for the alert, so a
        // standing alert is not re-announced.
        engine.RunSecond(spine);
        Assert.Single(spine.AsdexAlertChanges);
        Assert.Single(engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault("OAK", SimScenarioState.NoAsdexAlerts));
    }

    [Fact]
    public void Tick_WhenTheConflictEnds_ClearsTheAlert_AndTellsTheConsumerItsId()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var spine = new SpineCapturingHost(engine);
        engine.ApplyRecordedAsdexSafetyLogic(new RecordedAsdexSafetyLogicChange(0, "OAK", ClosedRunways("28R")));
        AircraftState ac = PutOnTheRunway(engine);

        engine.TickAsdexAlerts(spine);
        string raisedId = Assert.Single(engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault("OAK", SimScenarioState.NoAsdexAlerts).Keys);

        ac.Position = OffTheRunway;
        engine.TickAsdexAlerts(spine);

        Assert.Empty(engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault("OAK", SimScenarioState.NoAsdexAlerts));
        Assert.Equal(2, spine.AsdexAlertChanges.Count);

        (IReadOnlyList<AsdexSafetyAlert> newAlerts, IReadOnlyList<string> clearedAlertIds) = spine.AsdexAlertChanges[1];
        Assert.Empty(newAlerts);
        Assert.Equal([raisedId], clearedAlertIds);
    }

    [Fact]
    public void AReaderHoldingTheStandingSet_IsNotDisturbedByALaterTick()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var spine = new SpineCapturingHost(engine);
        engine.ApplyRecordedAsdexSafetyLogic(new RecordedAsdexSafetyLogicChange(0, "OAK", ClosedRunways("28R")));
        AircraftState ac = PutOnTheRunway(engine);
        engine.TickAsdexAlerts(spine);

        // What the CRC initial-data build does off the tick thread: take the reference once, enumerate it later.
        ImmutableSortedDictionary<string, AsdexSafetyAlert> captured = engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault(
            "OAK",
            SimScenarioState.NoAsdexAlerts
        );
        string raisedId = Assert.Single(captured.Keys);

        // The tick that clears the alert must not reach into what the reader is holding.
        ac.Position = OffTheRunway;
        engine.TickAsdexAlerts(spine);

        AsdexSafetyAlert held = Assert.Single(captured.Values);
        Assert.Equal(raisedId, held.Id);
        Assert.Equal(AsdexAlertKind.ClosedRunway, held.Kind);
        Assert.Empty(engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault("OAK", SimScenarioState.NoAsdexAlerts));
    }

    [Fact]
    public void Tick_WithNoConfig_RaisesNothing()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var spine = new SpineCapturingHost(engine);
        PutOnTheRunway(engine);

        // No display has pushed a safety-logic configuration, so there are no runway footprints to alert on — the
        // detector is not even reached, and the aircraft sitting where a closed runway would be is not an alert.
        Assert.Null(engine.Scenario!.AsdexSafetyLogicConfigs.GetValueOrDefault("OAK"));
        engine.RunSecond(spine);

        Assert.Empty(engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault("OAK", SimScenarioState.NoAsdexAlerts));
        Assert.Empty(spine.AsdexAlertChanges);
    }

    [Fact]
    public void Alerts_RoundTripThroughASnapshot()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var spine = new SpineCapturingHost(engine);
        engine.ApplyRecordedAsdexSafetyLogic(new RecordedAsdexSafetyLogicChange(0, "OAK", ClosedRunways("28R")));
        PutOnTheRunway(engine);
        engine.TickAsdexAlerts(spine);

        AsdexSafetyAlert raised = Assert.Single(engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault("OAK", SimScenarioState.NoAsdexAlerts).Values);

        // Through the serializer a recording writes the snapshot with, not just the in-memory DTO: the nested
        // callsign and message-line lists are the part a plain object graph would hide.
        StateSnapshotDto snapshot = engine.CaptureSnapshot();
        StateSnapshotDto reread = JsonSerializer.Deserialize<StateSnapshotDto>(JsonSerializer.Serialize(snapshot))!;

        engine.Scenario!.ActiveAsdexAlerts = engine.Scenario!.ActiveAsdexAlerts.Clear();
        engine.RestoreFromSnapshot(reread);

        AsdexSafetyAlert restored = Assert.Single(engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault("OAK", SimScenarioState.NoAsdexAlerts).Values);
        Assert.Equal(raised.Id, restored.Id);
        Assert.Equal(raised.Kind, restored.Kind);
        Assert.Equal(raised.RunwayIds, restored.RunwayIds);
        Assert.Equal(raised.Callsigns, restored.Callsigns);
        Assert.Equal(raised.MessageLines, restored.MessageLines);
        Assert.Equal(raised.PlayAuralAlert, restored.PlayAuralAlert);

        // And the restored set is the identity the next diff works against: nothing is re-announced.
        engine.TickAsdexAlerts(spine);
        Assert.Single(spine.AsdexAlertChanges);
    }

    [Fact]
    public void Alerts_AbsentFromASnapshot_RestoreAsEmpty()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        StateSnapshotDto snapshot = engine.CaptureSnapshot();
        Assert.Null(snapshot.Scenario.ActiveAsdexAlerts);

        var spine = new SpineCapturingHost(engine);
        engine.ApplyRecordedAsdexSafetyLogic(new RecordedAsdexSafetyLogicChange(0, "OAK", ClosedRunways("28R")));
        PutOnTheRunway(engine);
        engine.TickAsdexAlerts(spine);
        Assert.NotEmpty(engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault("OAK", SimScenarioState.NoAsdexAlerts));

        // A rewind onto a second before the alert went up: the set is replaced, never merged, so the alert that the
        // rewind has undone is gone and the next tick decides afresh whether the restored world still warrants it.
        engine.RestoreFromSnapshot(snapshot);
        Assert.Empty(engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault("OAK", SimScenarioState.NoAsdexAlerts));
    }

    [Fact]
    public void ScenarioUnload_ClearsTheAlerts()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var spine = new SpineCapturingHost(engine);
        engine.ApplyRecordedAsdexSafetyLogic(new RecordedAsdexSafetyLogicChange(0, "OAK", ClosedRunways("28R")));
        PutOnTheRunway(engine);
        engine.TickAsdexAlerts(spine);
        Assert.NotEmpty(engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault("OAK", SimScenarioState.NoAsdexAlerts));

        // The engine-level unload/reload: a fresh scenario replaces the state the alerts live on, and the
        // configuration they were raised against goes with it.
        engine.LoadScenario(AiTestFixture.ParkedAtOak, 7, new DateTime(2026, 8, 26, 12, 0, 0, DateTimeKind.Utc));

        Assert.Empty(engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault("OAK", SimScenarioState.NoAsdexAlerts));
    }

    [Fact]
    public void AlertOrder_IsDeterministicAcrossRuns()
    {
        if ((Engine() is not { } first) || (Engine() is not { } second))
        {
            return;
        }

        // Two closed runways sharing one footprint: 10L and 28R are the same axis, so the one aircraft claims both
        // and a single tick raises two alerts. The raise order is the configuration's; the clear order is the
        // standing set's, which is ordinal by id — "ClosedRunway|10L|…" before "ClosedRunway|28R|…".
        List<string> firstRun = RunPayloads(first);
        Assert.Equal(firstRun, RunPayloads(second));

        Assert.Equal(
            ["new=ClosedRunway|28R|N152SP,ClosedRunway|10L|N152SP cleared=", "new= cleared=ClosedRunway|10L|N152SP,ClosedRunway|28R|N152SP"],
            firstRun
        );
    }

    /// <summary>Raises the two-runway alert pair and then clears it, returning every consumer payload as text.</summary>
    private static List<string> RunPayloads(SimulationEngine engine)
    {
        var spine = new SpineCapturingHost(engine);
        engine.Scenario!.ActiveAsdexAlerts = engine.Scenario!.ActiveAsdexAlerts.Clear();
        engine.ApplyRecordedAsdexSafetyLogic(new RecordedAsdexSafetyLogicChange(0, "OAK", ClosedRunways("28R", "10L")));

        AircraftState ac = PutOnTheRunway(engine);
        engine.TickAsdexAlerts(spine);

        ac.Position = OffTheRunway;
        engine.TickAsdexAlerts(spine);

        return
        [
            .. spine.AsdexAlertChanges.Select(change =>
                $"new={string.Join(",", change.NewAlerts.Select(a => a.Id))} cleared={string.Join(",", change.ClearedAlertIds)}"
            ),
        ];
    }

    /// <summary>
    /// One SFO aircraft — the scenario for the taxiway-landing tests, which need the SFO ground layout and a facility whose own
    /// ASDE-X configuration names the configuration the test alerts under.
    /// </summary>
    private const string OneAtSfo = """
        {
          "id": "asdex-taxiway-landing", "name": "ASDE-X taxiway landing at SFO", "artccId": "ZOA", "primaryAirportId": "SFO",
          "aircraft": [
            {
              "id": "a1", "aircraftId": "UAL1", "aircraftType": "B738", "transponderMode": "C",
              "startingConditions": {
                "type": "Coordinates", "coordinates": { "lat": 37.9, "lon": -122.6 }, "altitude": 5000, "heading": 280, "speed": 250
              },
              "flightplan": {
                "rules": "IFR", "departure": "KSFO", "destination": "KLAX", "cruiseAltitude": 35000, "cruiseSpeed": 450,
                "route": "", "remarks": "", "aircraftType": "B738"
              }
            }
          ]
        }
        """;

    /// <summary>SFO's L28D01 runway configuration, by the config id the ZOA snapshot names it with.</summary>
    private const string SfoConfiguration = "01GVF4AGA8HX03NSN8QJS4WJS4";

    /// <summary>
    /// The bare engine on an SFO scenario under a named SFO runway configuration. OAK has no ASDE-X facility configuration, so
    /// with an OAK facility the detector always runs LIMITED and raises closed-runway alerts only: a taxiway landing is
    /// observable only under a facility whose configuration is named, hence SFO and the real ZOA config the other ASDE-X tests
    /// seed from.
    /// </summary>
    private static SimulationEngine SfoEngine()
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(
            OneAtSfo,
            7,
            new DateTime(2026, 8, 26, 12, 0, 0, DateTimeKind.Utc),
            scenario => scenario.ArtccConfig = ZoaArtccConfig.Full
        );
        AsdexSafetyLogicConfig config = engine.Scenario!.AsdexSafetyLogicConfigs[Sfo];
        engine.Scenario.AsdexSafetyLogicConfigs = engine.Scenario.AsdexSafetyLogicConfigs.SetItem(
            Sfo,
            config with
            {
                RunwayConfigurationId = SfoConfiguration,
            }
        );
        return engine;
    }

    /// <summary>
    /// The navigation data reading an SFO sidecar that lists <paramref name="taxiways"/> as its only ASDE-X landing taxiways, in
    /// place of the shipped sidecars.
    /// </summary>
    private static IDisposable LandingTaxiwaysSidecar(params string[] taxiways) =>
        NavigationDatabase.ScopedOverride(
            NavigationDatabase.Instance.WithAirportSidecars(
                new AirportSidecarCatalog([
                    new AirportSidecar("KSFO") { AsdexLandingTaxiways = new HashSet<string>(taxiways, StringComparer.OrdinalIgnoreCase) },
                ])
            )
        );

    /// <summary>
    /// The middle of a real SFO taxiway edge clear of every configured footprint, with the taxiway name the layout spells and
    /// the edge's own direction: a spot where only a taxiway landing can be judged.
    /// </summary>
    private static (LatLon Point, string Taxiway, TrueHeading Track) TaxiwayOffEveryFootprint(SimulationEngine engine)
    {
        AsdexSafetyLogicConfig config = engine.Scenario!.AsdexSafetyLogicConfigs[Sfo];
        foreach (GroundEdge edge in engine.World.GroundLayout!.Edges)
        {
            if (edge.IsRunwayCenterline || edge.IsRunwayCrossingLink || edge.IsRamp || (edge.Nodes.Length < 2))
            {
                continue;
            }

            LatLon point = new(
                (edge.Nodes[0].Position.Lat + edge.Nodes[^1].Position.Lat) / 2,
                (edge.Nodes[0].Position.Lon + edge.Nodes[^1].Position.Lon) / 2
            );
            if (!config.Runways.Any(runway => (runway.AreaPoints.Count >= 3) && GeoMath.PointInRing(point, runway.AreaPoints)))
            {
                return (point, edge.TaxiwayName, new TrueHeading(GeoMath.BearingTo(edge.Nodes[0].Position, edge.Nodes[^1].Position)));
            }
        }

        throw new InvalidOperationException("SFO's layout has no taxiway edge clear of every configured footprint");
    }

    /// <summary>
    /// The scenario's one aircraft 60 ft above the field over <paramref name="point"/>, airborne and tracking along the
    /// taxiway: a taxiway landing.
    /// </summary>
    private static void PutLanderOver(SimulationEngine engine, LatLon point, TrueHeading track)
    {
        AircraftState ac = engine.World.GetSnapshot()[0];
        ac.Position = point;
        ac.IsOnGround = false;
        ac.Altitude = (NavigationDatabase.Instance.GetAirportElevation(Sfo) ?? 0) + 60;
        ac.IndicatedAirspeed = 100;
        ac.TrueHeading = track;
        ac.TrueTrack = track;
    }

    /// <summary>
    /// The taxiway-landing alert is limited to the airport's sidecar <c>asdexLandingTaxiways</c>: a lander over a taxiway the
    /// list omits raises nothing, while over a listed taxiway it raises as it does with no list at all. The list's case does not
    /// matter — the test authors the layout's upper-case name in lower case.
    /// </summary>
    [Fact]
    public void TaxiwayLanding_OverATaxiwayTheSidecarOmits_RaisesNothing_AndOverAListedOne_Raises()
    {
        SimulationEngine engine = SfoEngine();

        (LatLon point, string taxiway, TrueHeading track) = TaxiwayOffEveryFootprint(engine);
        PutLanderOver(engine, point, track);

        using (LandingTaxiwaysSidecar("NOT A TAXIWAY"))
        {
            engine.TickAsdexAlerts(new SpineCapturingHost(engine));
        }

        Assert.DoesNotContain(
            engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault(Sfo, SimScenarioState.NoAsdexAlerts).Values,
            alert => alert.Kind == AsdexAlertKind.TaxiwayLanding
        );

        using (LandingTaxiwaysSidecar(taxiway.ToLowerInvariant()))
        {
            engine.TickAsdexAlerts(new SpineCapturingHost(engine));
        }

        AsdexSafetyAlert alert = Assert.Single(
            engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault(Sfo, SimScenarioState.NoAsdexAlerts).Values,
            candidate => candidate.Kind == AsdexAlertKind.TaxiwayLanding
        );
        Assert.Equal([taxiway, "UAL1", "TAXIWAY LANDING"], alert.MessageLines);
    }

    /// <summary>
    /// With no <c>asdexLandingTaxiways</c> list for SFO the default path stands: a lander over any layout taxiway raises the alert.
    /// </summary>
    [Fact]
    public void TaxiwayLanding_WithNoSidecarList_Raises()
    {
        SimulationEngine engine = SfoEngine();

        (LatLon point, string taxiway, TrueHeading track) = TaxiwayOffEveryFootprint(engine);
        PutLanderOver(engine, point, track);
        engine.TickAsdexAlerts(new SpineCapturingHost(engine));

        AsdexSafetyAlert alert = Assert.Single(
            engine.Scenario!.ActiveAsdexAlerts.GetValueOrDefault(Sfo, SimScenarioState.NoAsdexAlerts).Values,
            candidate => candidate.Kind == AsdexAlertKind.TaxiwayLanding
        );
        Assert.Equal([taxiway, "UAL1", "TAXIWAY LANDING"], alert.MessageLines);
    }
}
