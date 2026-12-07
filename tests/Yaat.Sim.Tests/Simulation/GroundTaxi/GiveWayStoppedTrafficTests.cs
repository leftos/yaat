using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Speech;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A GIVEWAY holds until the traffic has passed the point where the two routes meet, is gone or airborne, or the controller
/// releases it; traffic that stands still keeps it holding. Once the traffic has stood still for
/// <see cref="GiveWayConstants.TargetStationaryThresholdSeconds"/> while the hold is in effect, the pilot says, once per
/// GIVEWAY, "holding for {callsign}, it appears stopped, request instructions".
///
/// <para>The KOAK H2 ground scene (<see cref="KoakFollowClip"/>): N738SP taxis from GA16 via F, C, B toward runway 28R and is
/// told to give way to N52417, which either stands on K with no route or is told to taxi north on K across F and then to
/// hold short of the F/K junction.</para>
/// </summary>
public class GiveWayStoppedTrafficTests(ITestOutputHelper output)
{
    private const string Lead = KoakFollowClip.Lead;
    private const string Follower = KoakFollowClip.Follower;
    private const string StoppedCall = "it appears stopped, request instructions";
    private const string FollowerTaxi = "TAXI F C B CROSS 33 RWY 28R";
    private const int RoutelessGiveWaySecond = 10;
    private const int LeadTaxiSecond = 36;
    private const int MeetGiveWaySecond = 56;

    private static readonly (int Second, string Callsign, string Command)[] CheckInOnly = [(1, Lead, "CAINH"), (1, Follower, "CAINH")];

    private static readonly (int Second, string Callsign, string Command)[] ToTaxi = [.. CheckInOnly, (2, Follower, FollowerTaxi)];

    /// <summary>N738SP gives way to N52417, which stands on K with no route.</summary>
    private static readonly (int Second, string Callsign, string Command)[] RoutelessGiveWay =
    [
        .. ToTaxi,
        (RoutelessGiveWaySecond, Follower, $"GIVEWAY {Lead}"),
    ];

    /// <summary>N52417 taxis north on K across F and is held short of the junction as N738SP is told to give way to it.</summary>
    private static readonly (int Second, string Callsign, string Command)[] StoppedOnItsRoute =
    [
        .. ToTaxi,
        (LeadTaxiSecond, Lead, "TAXI K D @GA7 CROSS 33"),
        (MeetGiveWaySecond, Lead, "HOLD"),
        (MeetGiveWaySecond, Follower, $"GIVEWAY {Lead}"),
    ];

    [Fact]
    public void GiveWay_RoutelessTrafficStopped_HoldsAndAsksOnce()
    {
        if (Load() is not { } scene)
        {
            return;
        }

        scene.Run(RoutelessGiveWaySecond + 120, RoutelessGiveWay, stopWhen: () => false);

        AssertGivingWay(scene);
        StoppedTrafficCall call = Assert.Single(scene.Calls);
        Assert.Equal($"holding for {Lead}, {StoppedCall}", call.Text.Terminal);
        Assert.Contains($"holding for {CallsignParser.IcaoToSpoken(Lead)}, {StoppedCall}", call.Text.Tts, StringComparison.Ordinal);
        // N52417 stood still from the start, before the GIVEWAY: the call waits for the hold's own 30 s.
        Assert.InRange(call.HoldSeconds, GiveWayConstants.TargetStationaryThresholdSeconds, GiveWayConstants.TargetStationaryThresholdSeconds + 2);
        Assert.True(call.LeadStoppedSeconds > call.HoldSeconds + 5, $"test setup: {Lead} stood still {call.LeadStoppedSeconds:F0} s");
        Assert.True(call.GiverSpeedKts <= GiveWayConstants.StationarySpeedThresholdKts, $"called rolling at {call.GiverSpeedKts:F1} kt");
    }

    [Fact]
    public void GiveWay_TrafficStoppedOnItsRoute_For20Seconds_HoldsWithoutTheCall()
    {
        if (Load() is not { } scene)
        {
            return;
        }

        scene.Run(MeetGiveWaySecond + 20, StoppedOnItsRoute, stopWhen: () => false);

        AssertGivingWay(scene);
        Assert.NotNull(GroundConflictDetector.GiveWayRouteVerdictOf(scene.Giver, scene.Traffic));
        Assert.True(
            scene.Traffic.Ground.StationarySeconds < GiveWayConstants.TargetStationaryThresholdSeconds,
            $"test setup: {Lead} has stood still {scene.Traffic.Ground.StationarySeconds:F0} s"
        );
        Assert.Empty(scene.Calls);
    }

    [Fact]
    public void GiveWay_TrafficStoppedOnItsRoute_For40Seconds_HoldsAndAsksOnce()
    {
        if (Load() is not { } scene)
        {
            return;
        }

        scene.Run(MeetGiveWaySecond + 40, StoppedOnItsRoute, stopWhen: () => false);

        AssertGivingWay(scene);
        Assert.NotNull(GroundConflictDetector.GiveWayRouteVerdictOf(scene.Giver, scene.Traffic));
        StoppedTrafficCall call = Assert.Single(scene.Calls);
        Assert.True(
            call.LeadStoppedSeconds >= GiveWayConstants.TargetStationaryThresholdSeconds,
            $"called at {call.LeadStoppedSeconds:F1} s stopped"
        );
    }

    [Fact]
    public void GiveWay_NewTaxi_RemovesTheGiveWay_NoCallAfterwards()
    {
        if (Load() is not { } scene)
        {
            return;
        }

        scene.Run(MeetGiveWaySecond + 60, [.. StoppedOnItsRoute, (MeetGiveWaySecond + 10, Follower, FollowerTaxi)], stopWhen: () => false);

        Assert.Null(scene.Giver.Ground.Hold);
        Assert.Empty(scene.Calls);
    }

    [Fact]
    public void GiveWay_RestoredAfterTheCall_DoesNotAskAgain()
    {
        if (Load() is not { } scene)
        {
            return;
        }

        scene.Run(RoutelessGiveWaySecond + 120, RoutelessGiveWay, stopWhen: () => scene.Calls.Count > 0);
        Assert.Single(scene.Calls);
        StateSnapshotDto snapshot = scene.Engine.CaptureSnapshot();
        scene.Engine.RestoreFromSnapshot(snapshot);

        scene.Run(scene.Second + 60, RoutelessGiveWay, stopWhen: () => false);

        AssertGivingWay(scene);
        Assert.Single(scene.Calls);
    }

    [Fact]
    public void GiveWay_NewGiveWayAfterTheCall_AsksAgain()
    {
        if (Load() is not { } scene)
        {
            return;
        }

        scene.Run(RoutelessGiveWaySecond + 120, RoutelessGiveWay, stopWhen: () => scene.Calls.Count > 0);
        Assert.Single(scene.Calls);
        scene.Send(Follower, $"GIVEWAY {Lead}");

        scene.Run(scene.Second + 60, [], stopWhen: () => false);

        AssertGivingWay(scene);
        Assert.Equal(2, scene.Calls.Count);
    }

    [Fact]
    public void GiveWay_DeferredTaxi_RoutelessTrafficAt90Degrees_KeepsWaiting()
    {
        if (Load() is not { } scene)
        {
            return;
        }

        scene.Run(3, CheckInOnly, stopWhen: () => false);
        scene.Send(Follower, $"GIVEWAY {Lead} {FollowerTaxi}");
        for (int second = 0; second < 20; second++)
        {
            scene.TurnTrafficAcross();
            scene.Run(scene.Second + 1, [], stopWhen: () => false);
        }

        scene.AssertTrafficAcross();
        Assert.True(scene.Giver.DeferredDispatches.Exists(d => d.GiveWayTarget == Lead), "the deferred GIVEWAY fired for route-less traffic");
        Assert.Null(scene.Giver.Ground.AssignedTaxiRoute);
    }

    [Fact]
    public void GiveWay_QueuedBehindATaxi_RoutelessTrafficAt90Degrees_KeepsWaiting()
    {
        if (Load() is not { } scene)
        {
            return;
        }

        scene.Run(3, CheckInOnly, stopWhen: () => false);
        scene.Send(Follower, $"{FollowerTaxi}; GIVEWAY {Lead} RWY 28R");
        for (int second = 0; second < 20; second++)
        {
            scene.TurnTrafficAcross();
            scene.Run(scene.Second + 1, [], stopWhen: () => false);
        }

        scene.AssertTrafficAcross();
        Assert.True(
            scene.Giver.Queue.Blocks.Any(b => (b.Trigger?.Type == BlockTriggerType.GiveWay) && !b.TriggerMet),
            "the queued GIVEWAY passed for route-less traffic"
        );
    }

    [Fact]
    public void GiveWay_RestoredBeforeTheCall_AsksOnce()
    {
        if (Load() is not { } scene)
        {
            return;
        }

        scene.Run(RoutelessGiveWaySecond + 10, RoutelessGiveWay, stopWhen: () => false);
        AssertGivingWay(scene);
        Assert.Empty(scene.Calls);
        StateSnapshotDto snapshot = scene.Engine.CaptureSnapshot();
        scene.Engine.RestoreFromSnapshot(snapshot);

        scene.Run(scene.Second + 60, RoutelessGiveWay, stopWhen: () => false);

        AssertGivingWay(scene);
        Assert.Single(scene.Calls);
    }

    private Scene? Load() => KoakFollowClip.Load(output, KoakFollowClip.H2Scenario) is { } engine ? new Scene(engine, output) : null;

    private static void AssertGivingWay(Scene scene) =>
        Assert.True(
            scene.Giver.Ground.Hold is { Kind: HoldKind.GiveWay },
            $"t={scene.Second}: {Follower} no longer gives way (hold={scene.Giver.Ground.Hold?.Kind})"
        );

    /// <summary>
    /// A stopped-traffic call: the sim-second it was made, how long the traffic had stood still, the hold's age, the giving-way
    /// aircraft's speed, and its text.
    /// </summary>
    private sealed record StoppedTrafficCall(int Second, double LeadStoppedSeconds, double HoldSeconds, double GiverSpeedKts, PilotSpeechText Text);

    /// <summary>The H2 engine with RPO pilot speech on, recording every stopped-traffic call N738SP makes.</summary>
    private sealed class Scene
    {
        private readonly ITestOutputHelper _output;

        internal Scene(SimulationEngine engine, ITestOutputHelper output)
        {
            Engine = engine;
            _output = output;
            Assert.NotNull(engine.Scenario);
            engine.Scenario.RpoShowPilotSpeech = true;
            engine.PilotSpeechEmitted += (callsign, speech) =>
            {
                if ((callsign == Follower) && speech.Terminal.Contains(StoppedCall, StringComparison.Ordinal))
                {
                    Calls.Add(
                        new StoppedTrafficCall(
                            Second + 1,
                            Traffic.Ground.StationarySeconds,
                            Giver.Ground.HoldElapsedSeconds,
                            Giver.GroundSpeed,
                            speech
                        )
                    );
                    _output.WriteLine($"t={Second + 1}: {Follower} said \"{speech.Terminal}\" / \"{speech.Tts}\"");
                }
            };
        }

        internal SimulationEngine Engine { get; }

        internal List<StoppedTrafficCall> Calls { get; } = [];

        /// <summary>The sim-seconds run so far.</summary>
        internal int Second { get; private set; }

        internal AircraftState Giver => Assert.IsType<AircraftState>(Engine.FindAircraft(Follower));

        internal AircraftState Traffic => Assert.IsType<AircraftState>(Engine.FindAircraft(Lead));

        /// <summary>Sends <paramref name="command"/> to <paramref name="callsign"/> now, asserting it is accepted.</summary>
        internal void Send(string callsign, string command)
        {
            CommandResult result = Engine.SendCommand(callsign, command);
            _output.WriteLine($"t={Second} {callsign} {command} -> success={result.Success} msg={result.Message}");
            Assert.True(result.Success, $"t={Second}: {callsign} {command} was rejected: {result.Message}");
        }

        /// <summary>Turns the stationary, route-less N52417 to face 90 degrees off N738SP's heading.</summary>
        internal void TurnTrafficAcross() => Traffic.TrueHeading = new TrueHeading((Giver.TrueHeading.Degrees + 90.0) % 360.0);

        /// <summary>Asserts the pair is still in the 60-120 degree band the geometry fallback releases in.</summary>
        internal void AssertTrafficAcross()
        {
            double apart = Math.Abs(Giver.TrueHeading.Degrees - Traffic.TrueHeading.Degrees) % 360.0;
            apart = Math.Min(apart, 360.0 - apart);
            Assert.True(apart is >= 60 and <= 120, $"test setup: headings {apart:F0} degrees apart");
        }

        /// <summary>
        /// Sends each second's commands of <paramref name="script"/> and ticks one second at a time up to
        /// <paramref name="untilSecond"/>, or until <paramref name="stopWhen"/> holds after a tick.
        /// </summary>
        internal void Run(int untilSecond, IReadOnlyList<(int Second, string Callsign, string Command)> script, Func<bool> stopWhen)
        {
            while (Second < untilSecond)
            {
                foreach ((_, string callsign, string command) in script.Where(line => line.Second == Second))
                {
                    Send(callsign, command);
                }

                Engine.TickOneSecond();
                Second++;
                if ((Second % 5) == 0)
                {
                    _output.WriteLine(
                        $"t={Second} {Follower} {Giver.Phases?.CurrentPhase?.Name} gs={Giver.GroundSpeed:F1} hold={Giver.Ground.Hold?.Kind} | "
                            + $"{Lead} gs={Traffic.GroundSpeed:F1} stopped={Traffic.Ground.StationarySeconds:F0} s "
                            + $"route={Traffic.Ground.AssignedTaxiRoute is not null}"
                    );
                }

                if (stopWhen())
                {
                    return;
                }
            }
        }
    }
}
