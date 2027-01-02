using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// A taxi told to wait for one aircraft, from the crew's own call to the end of the taxi, on the real engine with AI Ground staffed: the
/// pushed departure calls, is answered while the traffic rolls, waits, is released by the traffic passing and gets to its runway.
/// </summary>
public class ConditionalTaxiE2ETests
{
    private const string Departure = "SWA200";
    private const string Traffic = "SWA100";

    /// <summary>Sim seconds from the departure's call after which a run that has not ended counts as hung.</summary>
    private const int HangGuardSeconds = 1800;

    private readonly ITestOutputHelper _output;
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public ConditionalTaxiE2ETests(ITestOutputHelper output)
    {
        TestVnasData.EnsureInitialized();
        _output = output;
    }

    /// <summary>The departure at T/S1 wants U, which the arrival takes the other way to its stand.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    public void HeadOnOnU_TheDepartureWaitsForTheArrival(int maxDelaySeconds)
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        TaxiRun run = Oakland("TAXI W U TE @29");

        run.Play(maxDelaySeconds, () => run.TrafficIsParked);

        Report(run);
        Assert.NotEmpty(run.OpposedLegs());
        run.AssertDrivenCleanly();
        AssertForm(run, maxDelaySeconds, taxi => Assert.StartsWith($"BEHIND {Traffic} TAXI ", taxi, StringComparison.Ordinal));
    }

    /// <summary>The departure at T/S1 joins W from U, where another departure drives to the same runway.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    public void MergeOntoW_TheDepartureGivesWay(int maxDelaySeconds)
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        TaxiRun run = Oakland("TAXI W W1 30");

        run.Play(maxDelaySeconds, () => run.TrafficHasDeparted);

        Report(run);
        run.AssertDrivenCleanly();
        AssertForm(run, maxDelaySeconds, taxi => AssertGaveWay(run, taxi));
    }

    /// <summary>At SFO the departure leaves the ramp on F1 for runway 28L, and the arrival rolls down B across its way to its stand.</summary>
    [Fact]
    public void SfoJunctionOnB_TheDepartureGivesWay()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        var staging = new Staging("SFO", "28L", (("F1", "A"), ("F1", "B")), (("E", "B"), ("F", "B")), "TAXI B H @B14");
        var run = new TaxiRun(_zoa!, TestAiPositions.SfoGround(_zoa!), staging);

        run.Play(0, () => run.TrafficIsParked);

        Report(run);
        run.AssertDrivenCleanly();
        AssertForm(run, 0, taxi => AssertGaveWay(run, taxi));
    }

    /// <summary>
    /// Without a delay the staging makes the taxi conditional. With one, the traffic may have passed before the answer, so only a condition
    /// that was given is judged.
    /// </summary>
    private static void AssertForm(TaxiRun run, int maxDelaySeconds, Action<string> isTheForm)
    {
        string taxi = run.FirstTaxi;
        bool isConditional = taxi.Contains("BEHIND", StringComparison.Ordinal) || taxi.Contains("GIVEWAY", StringComparison.Ordinal);
        if ((maxDelaySeconds == 0) || isConditional)
        {
            isTheForm(taxi);
        }
    }

    private static void AssertGaveWay(TaxiRun run, string taxi)
    {
        Assert.EndsWith($", GIVEWAY {Traffic}", taxi, StringComparison.Ordinal);
        run.AssertTrafficWentFirst();
    }

    private void Report(TaxiRun run)
    {
        foreach (string line in run.Said)
        {
            _output.WriteLine(line);
        }
    }

    private TaxiRun Oakland(string trafficTaxi) =>
        new(_zoa!, TestAiPositions.OakGround(_zoa!), new Staging("OAK", null, (("T", "S1"), ("U", "T")), (("W", "B"), ("U", "W")), trafficTaxi));

    /// <summary>Where the two stand and look, each place the crossing of two taxiways, and the taxi the traffic drives.</summary>
    private sealed record Staging(
        string Airport,
        string? RunwayInUse,
        ((string A, string B) At, (string A, string B) Toward) Departure,
        ((string A, string B) At, (string A, string B) Toward) Traffic,
        string TrafficTaxi
    );

    /// <summary>Gives each command to the engine as the plain sink does, and keeps it with the words said for it.</summary>
    private sealed class SayingSink(SimulationEngine engine, List<string> said) : IAiCommandSink
    {
        private readonly EngineAiCommandSink _inner = new(engine);

        public List<AiCommandRequest> Issued { get; } = [];

        public void Issue(AiCommandRequest request)
        {
            string words = TransmissionWords.For(engine, request)?.Terminal ?? "(no words)";
            said.Add($"{engine.Scenario!.ElapsedSeconds:F0} s {request.From.Callsign} to {request.Callsign}: {words} [{request.Canonical}]");
            Issued.Add(request);
            _inner.Issue(request);
        }

        public IReadOnlyList<AiCommandOutcome> DrainOutcomes() => _inner.DrainOutcomes();
    }

    /// <summary>One run: who was told what, where both drove each second, and what the AI logged against itself.</summary>
    private sealed class TaxiRun
    {
        private readonly SimulationEngine _engine;
        private readonly SayingSink _sink;
        private readonly AirportGroundLayout _layout;
        private readonly Staging _staging;
        private readonly AircraftState _departure;
        private readonly List<AiAnomalyEvent> _anomalies = [];

        /// <summary>The leg the departure and the traffic were on, for each second both were on a route.</summary>
        private readonly List<((int From, int To) Departure, (int From, int To) Traffic)> _driven = [];

        private readonly HashSet<(int From, int To)> _departuresLegs = [];
        private readonly HashSet<(int From, int To)> _trafficsLegs = [];
        private readonly HashSet<string> _rolling = [];
        private bool _trafficCleared;

        public TaxiRun(ArtccConfigRoot zoa, AiPositionConfig ground, Staging staging)
        {
            _staging = staging;
            _engine = AiTestFixture.LoadWith(EmptyField(staging.Airport), zoa, 7, [ground], staging.RunwayInUse, p => new GroundBrain(p));
            SimScenarioState scenario = _engine.Scenario!;
            _sink = new SayingSink(_engine, Said);
            var staffing = new HeadlessAiStaffing([ground], scenario);
            _engine.ControllerAi = new AiControllerService([new GroundBrain(ground)], staffing, _sink, scenario.ControllerAi!);
            _engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
            _engine.TerminalEntryEmitted += entry =>
            {
                if (entry.Kind is "SayPilot" or "SayReadback")
                {
                    Said.Add($"{scenario.ElapsedSeconds:F0} s {entry.Callsign}: {entry.Message}");
                }
            };
            _layout = new TestAirportGroundData().GetLayout(staging.Airport) ?? throw new InvalidOperationException($"no {staging.Airport} layout");
            _departure = Pushed(Spawn(Departure, staging.Departure));
        }

        /// <summary>Every transmission, in the order made, with its sim second.</summary>
        public List<string> Said { get; } = [];

        public string FirstTaxi => _sink.Issued.First(issued => (issued.Callsign == Departure) && IsTaxi(issued.Canonical)).Canonical;

        public bool TrafficIsParked => _engine.FindAircraft(Traffic)?.Phases?.CurrentPhase is AtParkingPhase;

        /// <summary>It has left the runway's bar the departure waits at behind it.</summary>
        public bool TrafficHasDeparted => _trafficCleared && (_engine.FindAircraft(Traffic) is not { IsOnGround: true });

        private bool DepartureIsAtItsRunway => IsAtItsRunway(_departure);

        /// <summary>
        /// The departure calls, the traffic sets out in that second, and both go on until the departure holds short of its runway and
        /// <paramref name="trafficIsDone"/>. The delay is set once the traffic has its taxi, so that one rolls at the same second in every run.
        /// </summary>
        public void Play(int maxDelaySeconds, Func<bool> trafficIsDone)
        {
            AiTestFixture.TickUntil(_engine, Departure, aircraft => aircraft.PendingPilotRequest is { IsOpen: true }, HangGuardSeconds);
            Spawn(Traffic, _staging.Traffic);
            Tell(Traffic, _staging.TrafficTaxi);
            _engine.Scenario!.CommandRunDelayMinSeconds = 0;
            _engine.Scenario!.CommandRunDelayMaxSeconds = maxDelaySeconds;
            for (int second = 0; (second < HangGuardSeconds) && !(DepartureIsAtItsRunway && trafficIsDone()); second++)
            {
                AiTestFixture.Tick(_engine, 1);
                NoteWhereTheyDrive();
                _anomalies.AddRange(_engine.Scenario.AiAnomalies.Drain());
                ClearTheTrafficForTakeoff();
            }

            Assert.True(DepartureIsAtItsRunway && trafficIsDone(), $"hung: {Where(_departure)}, {Where(_engine.FindAircraft(Traffic))}\n{SaidSoFar}");
        }

        /// <summary>The legs of the departure's routes the traffic's drive the other way.</summary>
        public HashSet<(int From, int To)> OpposedLegs() => [.. _departuresLegs.Where(leg => _trafficsLegs.Contains((leg.To, leg.From)))];

        /// <summary>The traffic is past a place on both routes before the departure is past any.</summary>
        public void AssertTrafficWentFirst()
        {
            HashSet<int> shared = [.. _departuresLegs.Select(leg => leg.To).Intersect(_trafficsLegs.Select(leg => leg.To))];
            int traffic = _driven.FindIndex(second => shared.Contains(second.Traffic.From));
            int departure = _driven.FindIndex(second => shared.Contains(second.Departure.From));
            Assert.True((traffic >= 0) && ((departure < 0) || (traffic < departure)), $"traffic {traffic}, departure {departure}\n{SaidSoFar}");
        }

        /// <summary>Never both on the stretch they drive towards each other, nothing logged against the AI, and so no command refused.</summary>
        public void AssertDrivenCleanly()
        {
            HashSet<(int From, int To)> opposed = OpposedLegs();
            Assert.DoesNotContain(
                _driven,
                second => opposed.Contains(second.Departure) && opposed.Contains((second.Traffic.To, second.Traffic.From))
            );
            string[] logged = [.. _anomalies.Select(a => $"{a.Event} {a.Kind} {a.SubjectKey} @{a.AtSeconds:F0} s: {a.Detail}")];
            Assert.True(logged.Length == 0, $"{string.Join(" | ", logged)}\n{SaidSoFar}");
        }

        private string SaidSoFar => string.Join('\n', Said);

        private void NoteWhereTheyDrive()
        {
            TaxiRoute? departures = _departure.Ground.AssignedTaxiRoute;
            TaxiRoute? traffics = _engine.FindAircraft(Traffic)?.Ground.AssignedTaxiRoute;
            NoteStartsAndStops(Departure);
            NoteStartsAndStops(Traffic);
            _departuresLegs.UnionWith(LegsOf(departures));
            _trafficsLegs.UnionWith(LegsOf(traffics));
            if ((departures?.CurrentSegment is { } own) && (traffics?.CurrentSegment is { } other))
            {
                _driven.Add(((own.FromNodeId, own.ToNodeId), (other.FromNodeId, other.ToNodeId)));
            }
        }

        private void NoteStartsAndStops(string callsign)
        {
            if ((_engine.FindAircraft(callsign) is not { } aircraft) || ((aircraft.GroundSpeed > 1) == _rolling.Contains(callsign)))
            {
                return;
            }

            bool starts = _rolling.Add(callsign);
            if (!starts)
            {
                _rolling.Remove(callsign);
            }

            Said.Add($"{_engine.Scenario!.ElapsedSeconds:F0} s {callsign} {(starts ? "rolls" : "stops")} on {aircraft.Ground.CurrentTaxiway}");
        }

        /// <summary>The test as tower: nobody else clears the traffic, and the departure may have to hold in line behind it.</summary>
        private void ClearTheTrafficForTakeoff()
        {
            if (!_trafficCleared && (_engine.FindAircraft(Traffic) is { } traffic) && IsAtItsRunway(traffic))
            {
                Tell(Traffic, "CTO");
                _trafficCleared = true;
            }
        }

        private void Tell(string callsign, string command)
        {
            Said.Add($"{_engine.Scenario!.ElapsedSeconds:F0} s (test) to {callsign}: [{command}]");
            CommandResult result = _engine.SendCommand(callsign, command);
            Assert.True(result.Success, $"{callsign} {command}: {result.Message}");
        }

        private AircraftState Spawn(string callsign, ((string A, string B) At, (string A, string B) Toward) place)
        {
            AircraftState aircraft = HoldingOnTheTaxiway(_engine, _layout, callsign, Crossing(place.At), Crossing(place.Toward));
            aircraft.AirportId = _staging.Airport;
            aircraft.FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                Departure = $"K{_staging.Airport}",
                Destination = "KLAX",
            };
            return aircraft;
        }

        /// <summary>At the end of its push, where the crew calls for taxi once it has started its engines.</summary>
        private AircraftState Pushed(AircraftState aircraft)
        {
            aircraft.Phases = new PhaseList();
            aircraft.Phases.Add(new HoldingAfterPushbackPhase());
            aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, _layout));
            aircraft.Ground.InitialCallup = InitialCallupPlan.AfterPush;
            return aircraft;
        }

        private LatLon Crossing((string A, string B) taxiways) =>
            GroundNodeOf(_layout.FindIntersectionNode(taxiways.A, taxiways.B), $"{taxiways.A}/{taxiways.B} intersection").Position;

        private static IEnumerable<(int From, int To)> LegsOf(TaxiRoute? route) =>
            route?.Segments.Select(segment => (segment.FromNodeId, segment.ToNodeId)) ?? [];

        private static bool IsAtItsRunway(AircraftState aircraft) =>
            aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.Reason: HoldShortReason.DestinationRunway };

        private static string Where(AircraftState? aircraft) =>
            (aircraft is null)
                ? "gone"
                : $"{aircraft.Callsign} {aircraft.Phases?.CurrentPhase?.Name} on {aircraft.Ground.CurrentTaxiway} at {aircraft.GroundSpeed:F0} kt";

        private static string EmptyField(string airport) =>
            $$"""{ "id": "e2e", "name": "Conditional taxi", "artccId": "ZOA", "primaryAirportId": "{{airport}}", "aircraft": [] }""";
    }
}
