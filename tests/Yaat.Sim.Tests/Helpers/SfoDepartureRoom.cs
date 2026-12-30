using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Helpers;

/// <summary>
/// A solo room at SFO whose student works ground, so the tower is simulated, with four departures on their stands: UAL900 (B77W) and
/// SWA200, SWA300 and SWA400 (B738). A test puts them at runway bars, on a runway or on their taxi route.
/// </summary>
internal sealed class SfoDepartureRoom
{
    private const string SimTowerNote = "[Sim tower] Cleared for takeoff";
    private const string ReleaseNote = "[HFR] Released";

    private readonly List<TerminalEntry> _terminal = [];

    private readonly string _airport;

    private SfoDepartureRoom(SimulationEngine engine, AirportGroundLayout layout, string airport)
    {
        _airport = airport;
        Engine = engine;
        Layout = layout;
        engine.TerminalEntryEmitted += _terminal.Add;
    }

    public SimulationEngine Engine { get; }

    public AirportGroundLayout Layout { get; }

    public double Now => Engine.Scenario!.ElapsedSeconds;

    /// <summary>The callsigns cleared for takeoff automatically so far, in order.</summary>
    public IReadOnlyList<string> Cleared => [.. _terminal.Where(IsAutomaticClearance).Select(entry => entry.Callsign)];

    /// <summary>How often <paramref name="callsign"/> has been heard with <paramref name="words"/> in what it said.</summary>
    public int TimesSaid(string callsign, string words) =>
        _terminal.Count(entry => (entry.Callsign == callsign) && entry.Message.Contains(words, StringComparison.OrdinalIgnoreCase));

    /// <summary>Everything written to the terminal for <paramref name="callsign"/>, for a failure message.</summary>
    public string Heard(string callsign) => string.Join(" | ", _terminal.Where(entry => entry.Callsign == callsign).Select(entry => entry.Message));

    /// <summary>Has the student work the tower, in a solo room or in an RPO room that shows the pilots' speech.</summary>
    public void StaffTheTower(bool solo)
    {
        SimScenarioState scenario = Engine.Scenario!;
        ArtccConfigRoot config = scenario.ArtccConfig!;
        scenario.SoloTrainingMode = solo;
        scenario.RpoShowPilotSpeech = true;
        scenario.StudentPosition = config.ResolvePosition(config.FindPositionByCallsign("SFO_TWR", facilityHint: null)!.Id);
        scenario.StudentPositionType = "TWR";
        scenario.StudentLowestWorkedLevel = AtcPositionLevel.Tower;
    }

    /// <summary>The room, its engine logging to <paramref name="logger"/>; null when the ARTCC config or the layout is missing.</summary>
    public static SfoDepartureRoom? Load(ILogger? logger) => LoadAt("SFO", ["D3", "D2", "A8", "E4"], logger);

    /// <summary>
    /// The same room and departures at <paramref name="airport"/>, on its <paramref name="stands"/> in the order of the class summary. The student
    /// stays SFO's ground controller, so elsewhere a departure is cleared by its release only.
    /// </summary>
    public static SfoDepartureRoom? LoadAt(string airport, string[] stands, ILogger? logger)
    {
        var groundData = new TestAirportGroundData();
        if ((TestArtccConfig.LoadZoa() is not { } zoa) || (groundData.GetLayout(airport) is not { } layout))
        {
            return null;
        }

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped(), logger);
        engine.LoadScenario(ScenarioJson(airport, stands), 42, MagneticDeclination.EvaluationDateUtc);
        SimScenarioState scenario = engine.Scenario!;
        scenario.ArtccConfig = zoa;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = zoa.ResolvePosition(zoa.FindPositionByCallsign("SFO_GND", facilityHint: null)!.Id);
        scenario.StudentPositionType = "GND";
        scenario.StudentLowestWorkedLevel = AtcPositionLevel.Ground;
        engine.TickOneSecond();
        return new SfoDepartureRoom(engine, layout, airport);
    }

    public static RunwayInfo Runway(string designator) => RunwayAt("SFO", designator);

    /// <summary>The runway end of the room's own airport.</summary>
    public RunwayInfo RunwayHere(string designator) => RunwayAt(_airport, designator);

    private static RunwayInfo RunwayAt(string airport, string designator) =>
        NavigationDatabase.Instance.GetRunway(airport, designator) ?? throw new InvalidOperationException($"no runway {airport} {designator}");

    public AircraftState Aircraft(string callsign) =>
        Engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} is not in the room");

    /// <summary>The bar of <paramref name="designator"/> nearest its threshold that lies at least <paramref name="minAlongFt"/> down it.</summary>
    public GroundNode Bar(string designator, double minAlongFt)
    {
        RunwayInfo runway = RunwayHere(designator);
        return Layout
            .Nodes.Values.Where(node =>
                RunwayOccupancy.IsBarOf(Layout, node.Id, runway) && (GateTraffic.AlongFt(node.Position, runway) >= minAlongFt)
            )
            .OrderBy(node => GateTraffic.AlongFt(node.Position, runway))
            .First();
    }

    /// <summary>Feet down <paramref name="designator"/> to where it crosses <paramref name="crossing"/>.</summary>
    public static double IntersectionFt(string designator, string crossing) =>
        RunwayDepartureSeparation.TryResolveRunwayRelation(Runway(designator), Runway(crossing))?.PrecedingIntersectionFt
        ?? throw new InvalidOperationException($"{designator} does not cross {crossing}");

    /// <summary>Holds the departure short of <paramref name="designator"/> at <paramref name="bar"/>, with no clearance.</summary>
    public AircraftState HoldShortAt(string callsign, string designator, GroundNode bar)
    {
        AircraftState aircraft = Aircraft(callsign);
        RunwayInfo runway = RunwayHere(designator);
        aircraft.Position = bar.Position;
        aircraft.TrueHeading = runway.TrueHeading;
        aircraft.TrueTrack = runway.TrueHeading;
        aircraft.Ground.Layout = Layout;
        var hold = new HoldShortPoint
        {
            NodeId = bar.Id,
            Reason = HoldShortReason.DestinationRunway,
            TargetName = designator,
        };
        Start(aircraft, new PhaseList { AssignedRunway = runway }, new HoldingShortPhase(hold, HoldShortArrival.HeldShort));
        return aircraft;
    }

    /// <summary>
    /// Lines the departure up <paramref name="alongFt"/> down <paramref name="designator"/> as a runway spawn that needs no release
    /// request, waiting for its takeoff clearance.
    /// </summary>
    public AircraftState LineUpAt(string callsign, string designator, double alongFt)
    {
        AircraftState aircraft = Aircraft(callsign);
        RunwayInfo runway = RunwayHere(designator);
        aircraft.Position = GateTraffic.PointAlong(runway, alongFt);
        aircraft.TrueHeading = runway.TrueHeading;
        aircraft.TrueTrack = runway.TrueHeading;
        aircraft.Ground.Layout = Layout;
        aircraft.Ground.InitialCallup = InitialCallupPlan.RunwayNoPreset;
        aircraft.Ground.InitialCallupDecisionProcessed = true;
        aircraft.Ground.ReleasedAtSpawnGate = true;
        aircraft.HasAnnouncedLinedUpReady = true;
        Start(
            aircraft,
            new PhaseList { AssignedRunway = runway },
            new LinedUpAndWaitingPhase(),
            new TakeoffPhase(),
            new InitialClimbPhase { Departure = new DefaultDeparture(), CruiseAltitude = 35000 }
        );
        return aircraft;
    }

    /// <summary>
    /// Taxis the departure towards <paramref name="designator"/> with <paramref name="clearance"/> (CTO or LUAW) stored, every crossing on
    /// the way cleared, and puts it on its route <paramref name="seconds"/> of taxi at normal speed before its departure bar.
    /// </summary>
    public AircraftState TaxiTowards(string callsign, string designator, string clearance, double seconds) =>
        TaxiVia(callsign, $"TAXIAUTO {designator}", clearance, seconds);

    /// <summary>As <see cref="TaxiTowards"/>, on the route of <paramref name="taxi"/>, a taxi clearance to a runway.</summary>
    public AircraftState TaxiVia(string callsign, string taxi, string clearance, double seconds)
    {
        AircraftState aircraft = Aircraft(callsign);
        Send(callsign, taxi);
        Send(callsign, clearance);
        TaxiRoute route = aircraft.Ground.AssignedTaxiRoute!;
        route.HoldShortPoints.ForEach(point => point.IsCleared = true);

        PutBefore(aircraft, DepartureBarOf(aircraft), seconds);
        return aircraft;
    }

    /// <summary>
    /// Puts the aircraft on its taxi route <paramref name="seconds"/> of taxi at normal speed before <paramref name="node"/>, taxiing.
    /// </summary>
    public static void PutBefore(AircraftState aircraft, GroundNode node, double seconds)
    {
        double feet = seconds * CategoryPerformance.TaxiSpeed(AircraftCategorization.Categorize(aircraft.AircraftType)) * GateTiming.KtSecondsToFt;
        PutOnRoute(aircraft, aircraft.Ground.AssignedTaxiRoute!, node, feet);
        PhaseList before = aircraft.Phases!;
        Start(aircraft, new PhaseList { AssignedRunway = before.AssignedRunway, DepartureClearance = before.DepartureClearance }, new TaxiingPhase());
    }

    /// <summary>The bar the departure's taxi route ends at.</summary>
    public GroundNode DepartureBarOf(AircraftState aircraft) =>
        Layout.Nodes[aircraft.Ground.AssignedTaxiRoute!.HoldShortPoints.Single(point => point.Reason == HoldShortReason.DestinationRunway).NodeId];

    /// <summary>
    /// Makes the departure due for its automatic clearance at <paramref name="second"/>, by its release or by its transfer to the tower.
    /// </summary>
    public static void MakeDue(AircraftState aircraft, double second, bool released)
    {
        if (released)
        {
            aircraft.Ground.ReleasedForDeparture = true;
            aircraft.Ground.ReleasedAtSeconds = second - SimulationEngine.ReleaseAutoCtoJitterSeconds(aircraft.Callsign);
            return;
        }

        aircraft.Ground.LeftStudentFrequencyAtSeconds = second - SimulationEngine.SimulatedTowerCtoDelaySeconds(aircraft.Callsign);
    }

    public void Send(string callsign, string command)
    {
        CommandResult result = Engine.SendCommand(callsign, command);
        if (!result.Success)
        {
            throw new InvalidOperationException($"{callsign} {command}: {result.Message}");
        }
    }

    /// <summary>What keeps the departure waiting for a takeoff clearance off <paramref name="designator"/> now; null when nothing does.</summary>
    public string? ReasonToWait(AircraftState departure, string designator) =>
        SimulatedTowerRunwayGuard.ReasonToWait(new TowerTakeoff(departure, RunwayHere(designator), null), Engine.World.GetSnapshot(), Layout, Now);

    /// <summary>Ticks until <paramref name="done"/>; false when it is not within <paramref name="maxSeconds"/> of simulated time.</summary>
    public bool TickUntil(Func<bool> done, int maxSeconds)
    {
        for (int i = 0; i < maxSeconds; i++)
        {
            Engine.TickOneSecond();
            if (done())
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAutomaticClearance(TerminalEntry entry) =>
        entry.Message.StartsWith(SimTowerNote, StringComparison.Ordinal) || entry.Message.StartsWith(ReleaseNote, StringComparison.Ordinal);

    private static void Start(AircraftState aircraft, PhaseList phases, params Phase[] sequence)
    {
        foreach (Phase phase in sequence)
        {
            phases.Add(phase);
        }

        aircraft.Phases = phases;
        phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));
    }

    /// <summary>Puts the aircraft on <paramref name="route"/>, <paramref name="feet"/> of taxi before <paramref name="node"/>.</summary>
    private static void PutOnRoute(AircraftState aircraft, TaxiRoute route, GroundNode node, double feet)
    {
        route.CurrentSegmentIndex = 0;
        int segmentCount = route.SegmentIndexAhead(node.Id) + 1;
        for (int i = segmentCount - 1; i >= 0; i--)
        {
            route.CurrentSegmentIndex = i;
            LatLon from = route.Segments[i].Edge.FromNode.Position;
            LatLon to = route.Segments[i].Edge.ToNode.Position;
            if (route.RemainingDistanceFt(from, segmentCount) < feet)
            {
                continue;
            }

            double beforeItsEndFt = feet - route.RemainingDistanceFt(to, segmentCount);
            var back = new TrueHeading(GeoMath.BearingTo(to, from));
            aircraft.Position = GeoMath.ProjectPoint(to, back, beforeItsEndFt / GeoMath.FeetPerNm);
            aircraft.TrueHeading = back.ToReciprocal();
            aircraft.TrueTrack = aircraft.TrueHeading;
            return;
        }

        throw new InvalidOperationException($"{aircraft.Callsign}'s route is shorter than {feet:0} ft");
    }

    private static string ScenarioJson(string airport, string[] stands)
    {
        string[] aircraft =
        [
            Spawn("UAL900", "B77W", airport, stands[0]),
            Spawn("SWA200", "B738", airport, stands[1]),
            Spawn("SWA300", "B738", airport, stands[2]),
            Spawn("SWA400", "B738", airport, stands[3]),
        ];
        return $$"""
            {
              "id": "departures", "name": "{{airport}} departures", "artccId": "ZOA", "primaryAirportId": "{{airport}}",
              "aircraft": [ {{string.Join(',', aircraft)}} ]
            }
            """;
    }

    private static string Spawn(string callsign, string type, string airport, string stand) =>
        $$"""
            {
              "id": "{{callsign}}", "aircraftId": "{{callsign}}", "aircraftType": "{{type}}", "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "{{stand}}" },
              "flightplan": {
                "rules": "IFR", "departure": "K{{airport}}", "destination": "KLAX", "cruiseAltitude": 35000, "cruiseSpeed": 450,
                "route": "", "remarks": "", "aircraftType": "{{type}}"
              },
              "presetCommands": []
            }
            """;
}
