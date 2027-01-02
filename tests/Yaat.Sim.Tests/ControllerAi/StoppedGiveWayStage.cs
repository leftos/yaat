using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.Simulation.GroundTaxi;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The KOAK H2 ground scene (<see cref="KoakFollowClip"/>) up to a pilot who gives way to traffic that stops: N738SP taxis from GA16 via F,
/// C, B, and N52417 comes up K toward F, where a person tells it to hold.
/// </summary>
internal sealed class StoppedGiveWayStage
{
    internal const string Asker = KoakFollowClip.Follower;
    internal const string Traffic = KoakFollowClip.Lead;
    internal const string AskerTaxi = "TAXI F C B CROSS 33 RWY 28R";
    internal const string StoppedCall = "it appears stopped, request instructions";

    /// <summary>
    /// How near the asker's route the traffic is told to hold when it is to stop on it, feet: K meets F at a slant, and braking from taxi
    /// speed brings it some 90 ft nearer, in the junction and short of its middle.
    /// </summary>
    private const double HoldOnTheRouteFt = 120;

    /// <summary>Sim seconds after which a wait for something the scene always brings counts as hung.</summary>
    private const int HangGuardSeconds = 600;

    /// <param name="zoa">The ARTCC's configuration.</param>
    /// <param name="positions">The AI positions staffed; none for a room without any.</param>
    /// <param name="brainFor">The brain of each.</param>
    internal StoppedGiveWayStage(ArtccConfigRoot zoa, IReadOnlyList<AiPositionConfig> positions, Func<AiPositionConfig, IPositionBrain> brainFor)
    {
        Engine = AiTestFixture.LoadWith(KoakFollowClip.H2Scenario, zoa, 1, positions, null, brainFor);
        Scenario = Assert.IsType<SimScenarioState>(Engine.Scenario);
        if (positions.Count > 0)
        {
            var staffing = new HeadlessAiStaffing(positions, Scenario);
            Engine.ControllerAi = new AiControllerService([.. positions.Select(brainFor)], staffing, new NotingSink(this), Scenario.ControllerAi!);
        }

        Engine.TerminalEntryEmitted += entry => Said.Add((Scenario.ElapsedSeconds, entry.Callsign, $"{entry.Kind}: {entry.Message}"));
    }

    internal SimulationEngine Engine { get; }

    internal SimScenarioState Scenario { get; }

    /// <summary>Every command an AI position gave the asker, in order.</summary>
    internal List<string> Answers { get; } = [];

    /// <summary>Everything on the terminal, for a count or a failure message.</summary>
    internal List<(double At, string Callsign, string Text)> Said { get; } = [];

    internal AircraftState AskerNow => Assert.IsType<AircraftState>(Engine.FindAircraft(Asker));

    internal AircraftState TrafficNow => Assert.IsType<AircraftState>(Engine.FindAircraft(Traffic));

    /// <summary>The asker's request while it is the open one about the stopped traffic.</summary>
    internal PilotPendingRequest? OpenRequest =>
        AskerNow.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.GiveWayStopped } request ? request : null;

    /// <summary>The times the asker said that the traffic appears stopped.</summary>
    internal IReadOnlyList<double> Calls =>
        [.. Said.Where(said => (said.Callsign == Asker) && said.Text.Contains(StoppedCall, StringComparison.Ordinal)).Select(said => said.At)];

    internal string SaidSoFar => string.Join('\n', Said.Select(said => $"{said.At:F0} s {said.Callsign} {said.Text}"));

    internal void Send(string callsign, string command)
    {
        CommandResult result = Engine.SendCommand(callsign, command);
        Assert.True(result.Success, $"{callsign} {command} was rejected: {result.Message}");
    }

    internal void Tick(int seconds) => AiTestFixture.Tick(Engine, seconds);

    internal void TickUntil(Func<bool> until, string what)
    {
        for (int second = 0; (second < HangGuardSeconds) && !until(); second++)
        {
            Tick(1);
        }

        Assert.True(until(), $"hung waiting until {what}\n{SaidSoFar}");
    }

    /// <summary>Has the asker give way, and the traffic stop: on K well short of F, or across F on the asker's route.</summary>
    internal void StopTheTraffic(bool onTheRoute)
    {
        Tick(1);
        Send(Traffic, "CAINH");
        Send(Asker, "CAINH");
        Tick(1);
        Send(Asker, AskerTaxi);
        Tick(34);
        Send(Traffic, "TAXI K D @GA7 CROSS 33");
        Tick(20);
        Send(Asker, $"GIVEWAY {Traffic}");
        if (onTheRoute)
        {
            TickUntil(() => TrafficToTheRouteFt() < HoldOnTheRouteFt, $"{Traffic} is at the junction of K and F");
        }

        Send(Traffic, "HOLD");
    }

    /// <summary>How far the traffic stands from the nearest leg left of the asker's route, feet.</summary>
    internal double TrafficToTheRouteFt()
    {
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(Engine.ResolveGroundLayout(AskerNow));
        FieldRoute route = Assert.IsType<FieldRoute>(RouteRows.RouteOf(AskerNow, layout));
        FieldPoint traffic = FieldFrame.Of(layout).Project(TrafficNow.Position);
        return route.Legs.Skip(route.LegsDriven).Min(leg => FieldMath.DistanceToPolylineFt(traffic, leg.Shape));
    }

    /// <summary>Notes what is told to the asker and hands every command to the engine.</summary>
    private sealed class NotingSink(StoppedGiveWayStage stage) : IAiCommandSink
    {
        private readonly EngineAiCommandSink _inner = new(stage.Engine);

        public void Issue(AiCommandRequest request)
        {
            stage.Said.Add((stage.Scenario.ElapsedSeconds, request.Callsign, $"told [{request.Canonical}] {request.Intent.Rationale}"));
            if (request.Callsign == Asker)
            {
                stage.Answers.Add(request.Canonical);
            }

            _inner.Issue(request);
        }

        public IReadOnlyList<AiCommandOutcome> DrainOutcomes() => _inner.DrainOutcomes();
    }
}
