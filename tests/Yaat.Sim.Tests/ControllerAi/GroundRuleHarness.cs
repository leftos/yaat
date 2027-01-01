using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Services;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// What the Ground brain's rule tests share: aircraft staged on OAK's ground, their open requests, and the standby and move
/// commands.
/// </summary>
internal static class GroundRuleHarness
{
    /// <summary>
    /// A B738 in the engine holding in position at <paramref name="at"/> on OAK's ground (not parked), facing
    /// <paramref name="toward"/>.
    /// </summary>
    internal static AircraftState HoldingOnTheTaxiway(SimulationEngine engine, AirportGroundLayout layout, string callsign, LatLon at, LatLon toward)
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = at,
            TrueHeading = new TrueHeading(GeoMath.BearingTo(at, toward)),
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(new HoldingInPositionPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        engine.World.AddAircraft(aircraft);
        return aircraft;
    }

    /// <summary>A B738 in the engine holding in position at runway 30's bar on <paramref name="exit"/>, facing W.</summary>
    internal static AircraftState AtTheExitOf30(SimulationEngine engine, AirportGroundLayout layout, string callsign, string exit) =>
        PastTheBarOf30(engine, layout, callsign, (exit, 0.0));

    /// <summary>
    /// A B738 in the engine holding in position <paramref name="at"/>'s feet past runway 30's bar on its exit, toward W and facing it:
    /// where an arrival clear of the runway stops, off any map node.
    /// </summary>
    internal static AircraftState PastTheBarOf30(SimulationEngine engine, AirportGroundLayout layout, string callsign, (string Exit, double Feet) at)
    {
        (string exit, double feet) = at;
        LatLon onW = GroundNodeOf(layout.FindIntersectionNode("W", exit), $"W/{exit} intersection").Position;
        GroundNode? bar = layout
            .GetRunwayHoldShortNodes("30")
            .Where(node => node.Edges.Any(edge => edge.MatchesTaxiway(exit)))
            .MinBy(node => GeoMath.DistanceNm(node.Position, onW));
        LatLon atBar = GroundNodeOf(bar, $"runway 30 bar on {exit}").Position;
        var towardW = new TrueHeading(GeoMath.BearingTo(atBar, onW));
        LatLon position = (feet > 0.0) ? GeoMath.ProjectPoint(atBar, towardW, feet / GeoMath.FeetPerNm) : atBar;
        return HoldingOnTheTaxiway(engine, layout, callsign, position, onW);
    }

    /// <summary>The route service's first choice for <paramref name="aircraft"/>, before it is put into words.</summary>
    internal static TaxiRoute FirstChoiceOf(AiRuleScope scope, AircraftState aircraft, TaxiDestination to)
    {
        var routes = new RouteService(scope);
        var query = new RouteQuery(aircraft.Callsign, new TaxiGoal(to.Runway, to.Parking), new HashSet<(int From, int To)>(), null);
        return routes.RouteOf(Assert.IsType<RouteInMind>(routes.Find(query)).Ticket);
    }

    /// <summary>
    /// Gives <paramref name="aircraft"/>, parked, an open request to taxi in to <paramref name="parking"/>, first made at
    /// <paramref name="askedAt"/>.
    /// </summary>
    internal static void TaxiInRequested(AircraftState aircraft, string parking, double askedAt)
    {
        var line = new PilotSpeechText($"Oakland Ground, request taxi to parking {parking}.", "…");
        PilotRequestTracker.RecordRequest(
            aircraft,
            PilotPendingRequestKind.Taxi,
            askedAt,
            line,
            PilotRequestContext.TaxiIn("Oakland Ground", parking)
        );
        Assert.True(AnswerTaxiInRule.Applies(aircraft, askedAt), $"{aircraft.Callsign} is not a taxi-in asker");
    }

    /// <summary>
    /// Ticks until the aircraft's request of <paramref name="kind"/> is open, within <paramref name="budgetSeconds"/>, and then until
    /// its call has been heard, so a rule run from there on may answer it.
    /// </summary>
    internal static AircraftState TickUntilHeard(SimulationEngine engine, string callsign, PilotPendingRequestKind kind, int budgetSeconds)
    {
        AiTestFixture.TickUntil(engine, callsign, ac => (ac.PendingPilotRequest is { IsOpen: true } open) && (open.Kind == kind), budgetSeconds);
        return AiTestFixture.TickUntil(
            engine,
            callsign,
            ac => ac.PendingPilotRequest?.IsHeardBy(engine.Scenario!.ElapsedSeconds) == true,
            HeardBudgetSeconds
        );
    }

    /// <summary>Seconds of a busy frequency and the call's own airtime a request may take to be heard.</summary>
    private const int HeardBudgetSeconds = 120;

    internal static bool IsMove(AiCommandRequest issued) =>
        issued.Canonical.StartsWith("PUSH ", StringComparison.Ordinal) || IsTaxi(issued.Canonical);

    /// <summary>Whether <paramref name="canonical"/> is a taxi, plain or one that waits for traffic.</summary>
    internal static bool IsTaxi(string canonical) => PlainTaxiOf(canonical).StartsWith("TAXI ", StringComparison.Ordinal);

    /// <summary>
    /// Whether <paramref name="canonical"/> is a taxi that names its taxiways and ends in <paramref name="destination"/>, plain or one that
    /// waits for traffic.
    /// </summary>
    internal static bool IsTaxiTo(string canonical, string destination) =>
        IsTaxi(canonical) && PlainTaxiOf(canonical).EndsWith($" {destination}", StringComparison.Ordinal);

    /// <summary>The command without the traffic a taxi waits for: <c>BEHIND SWA100</c> before it, or <c>GIVEWAY SWA100</c> after it.</summary>
    private static string PlainTaxiOf(string canonical)
    {
        string[] words = canonical.Split(' ');
        int from = (words[0] == "BEHIND") ? 2 : 0;
        int to = ((words.Length > 2) && (words[^2] == "GIVEWAY")) ? words.Length - 2 : words.Length;
        return string.Join(' ', words[from..to]).TrimEnd(',');
    }

    /// <summary>Gives the aircraft an open request of <paramref name="kind"/> first made (and last made) at <paramref name="atSeconds"/>.</summary>
    internal static void AskedAt(AircraftState aircraft, PilotPendingRequestKind kind, double atSeconds)
    {
        PilotPendingRequest? old = aircraft.PendingPilotRequest;
        aircraft.PendingPilotRequest = new PilotPendingRequest
        {
            Kind = kind,
            FirstRequestedAtSeconds = atSeconds,
            LastRequestedAtSeconds = atSeconds,
            NextFollowUpDueSeconds = atSeconds + 600,
            LastPilotLine = old?.LastPilotLine ?? $"{kind} request",
            LastPilotLineTts = old?.LastPilotLineTts ?? $"{kind} request",
            FacilityCallName = old?.FacilityCallName,
        };
    }

    internal static AirportGroundLayout OakLayout() =>
        new TestAirportGroundData().GetLayout("OAK") ?? throw new InvalidOperationException("OAK layout missing");

    internal static GroundNode GroundNodeOf(GroundNode? node, string what) => node ?? throw new InvalidOperationException($"OAK has no {what}");

    /// <summary>Whether <paramref name="canonical"/> is a bare standby or one carrying AI Ground's reason text.</summary>
    internal static bool IsStandby(string canonical) => (canonical == "STBY") || canonical.StartsWith("STBY ", StringComparison.Ordinal);

    /// <summary>Dispatches every standby still in flight, as the host would, and closes it on its memo.</summary>
    internal static void DispatchStandby(SimulationEngine engine, RuleProbe probe)
    {
        foreach ((string callsign, AiAircraftMemo memo) in probe.Memos)
        {
            if ((memo.InFlight is { } issued) && IsStandby(issued.Canonical))
            {
                Assert.True(engine.SendCommand(callsign, issued.Canonical).Success);
                memo.Complete(success: true, engine.Scenario!.ElapsedSeconds);
            }
        }
    }
}

/// <summary>Everything one rule needs to run alone: a recording sink, one pacing, one memo table, and scopes at chosen times.</summary>
internal sealed class RuleProbe(SimulationEngine engine, params AiPositionConfig[] staffed)
{
    public RecordingAiCommandSink Sink { get; } = new();

    public Dictionary<string, AiAircraftMemo> Memos { get; } = new(StringComparer.Ordinal);

    /// <summary>The one wait graph every scope of the probe shares, as the brain's does.</summary>
    public GroundWaitGraph Waits { get; } = new();

    /// <summary>The one coordination bus every scope of the probe shares; two positions' probes are given the same one.</summary>
    public AiCoordinationBus Coordination { get; init; } = new();

    /// <summary>The aircraft a test evaluates over, when it keeps one list for every evaluation.</summary>
    public List<AircraftState> World { get; init; } = [];

    private readonly AiPacing _pacing = new(1, staffed[0].PositionId);

    public AiRuleScope Scope(IReadOnlyList<AircraftState> aircraft, double now)
    {
        _pacing.BeginTick();
        AiTickContext context = AiTestFixture.Context(engine, aircraft, staffed, now, [], Sink, Coordination);
        return new AiRuleScope
        {
            Tick = context,
            Position = staffed[0],
            Jurisdiction = context.View.Jurisdiction(staffed[0]),
            Memos = Memos,
            Pacing = _pacing,
            Waits = Waits,
        };
    }
}

/// <summary>
/// The Ground brain's full pass over a test's world, tick after tick (every rule's begin, each queue entry served by its
/// rule, every rule's end), the engine run up to each pass's time first so the aircraft in it move. A standby is dispatched
/// to the engine as the host would, and settles on its memo <paramref name="standbySettlesAfterSeconds"/> after it was said;
/// every other command is dispatched as the AI position dispatches it (a push or a taxi starts after the pilot's reaction
/// delay) and settles at once. An aircraft pushed or taxied stays in the world and moves: it holds the others as a pusher or
/// an inbound taxier, its pending push is re-checked, and the ground conflict detector's yields show on it. An engine
/// aircraft the engine deletes leaves the world; one the test built outside the engine stays where it was put.
/// </summary>
internal sealed class GroundBrainRun(SimulationEngine engine, AiPositionConfig ground, List<AircraftState> world, double standbySettlesAfterSeconds)
{
    private readonly GroundBrain _brain = new(ground);

    private readonly List<(string Callsign, double DueAt)> _standbys = [];

    public RecordingAiCommandSink Sink { get; } = new();

    /// <summary>The aircraft the next tick evaluates over.</summary>
    public List<AircraftState> World => world;

    /// <summary>Each command the brain issued, with the time of the tick that issued it.</summary>
    public List<(double At, AiCommandRequest Command)> Timeline { get; } = [];

    /// <summary>The aircraft pushed or taxied, each once, in the order their first push or taxi was issued.</summary>
    public List<string> Moved { get; } = [];

    /// <summary>The brain's per-aircraft memos.</summary>
    public IReadOnlyDictionary<string, AiAircraftMemo> Memos => _brain.Memos;

    /// <summary>Every command issued so far, with its rationale, for a failure message.</summary>
    public string Issued =>
        string.Join(
            " | ",
            Timeline.Select(said => $"t{said.At:F0} {said.Command.Callsign} {said.Command.Canonical} ({said.Command.Intent.Rationale})")
        );

    public void Tick(double now)
    {
        RunEngineTo(now);
        SettleStandbys(now);
        int before = Sink.Issued.Count;
        _brain.Tick(AiTestFixture.Context(engine, world, [ground], now, [], Sink));
        foreach (AiCommandRequest issued in Sink.Issued.Skip(before).ToList())
        {
            Timeline.Add((now, issued));
            Dispatch(issued, now);
        }
    }

    /// <summary>Runs the engine's seconds up to <paramref name="now"/>; an engine aircraft it deletes on the way leaves the world.</summary>
    private void RunEngineTo(double now)
    {
        List<AircraftState> inEngine = [.. world.Where(aircraft => ReferenceEquals(engine.FindAircraft(aircraft.Callsign), aircraft))];
        while (engine.Scenario!.ElapsedSeconds < now)
        {
            AiTestFixture.Tick(engine, 1);
        }

        world.RemoveAll(aircraft => inEngine.Contains(aircraft) && (engine.FindAircraft(aircraft.Callsign) is null));
    }

    /// <summary>
    /// Sends <paramref name="issued"/> to the engine as the host would: a standby at once, settling later; any other command as
    /// the AI position dispatches it, settling now on its result.
    /// </summary>
    private void Dispatch(AiCommandRequest issued, double now)
    {
        if (IsStandby(issued.Canonical))
        {
            Assert.True(engine.SendCommand(issued.Callsign, issued.Canonical).Success);
            _standbys.Add((issued.Callsign, now + standbySettlesAfterSeconds));
            return;
        }

        CommandResult result = engine.DispatchAiCommand(ground, issued.Callsign, issued.Canonical);
        if (IsMove(issued))
        {
            Assert.True(result.Success, $"{issued.Callsign} {issued.Canonical} was refused: {result.Message}");
            if (!Moved.Contains(issued.Callsign))
            {
                Moved.Add(issued.Callsign);
            }
        }

        _brain.Memos[issued.Callsign].Complete(result.Success, now);
    }

    private void SettleStandbys(double now)
    {
        foreach ((string callsign, double dueAt) in _standbys.Where(standby => standby.DueAt <= now).ToList())
        {
            _standbys.Remove((callsign, dueAt));
            if (_brain.Memos.TryGetValue(callsign, out AiAircraftMemo? memo) && (memo.InFlight is { } inFlight) && IsStandby(inFlight.Canonical))
            {
                memo.Complete(success: true, now);
            }
        }
    }
}
