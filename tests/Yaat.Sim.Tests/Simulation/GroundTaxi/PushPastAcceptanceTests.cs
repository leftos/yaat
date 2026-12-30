using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// <c>PUSHP</c> is judged in every ground state where <c>PUSH</c> is, on the real SFO layout: after a push it plans a new
/// tow, during a tow it is refused in its own words, during the tug's release it is refused "tug stopping", and holding in
/// position on a taxiway it plans a tow. A <c>PUSH FACE</c> during a <c>PUSHP</c> tow is refused in words that
/// name the push past a point, and a tow restored from a snapshot taken mid-push still refuses it so.
/// </summary>
public class PushPastAcceptanceTests(ITestOutputHelper output)
{
    private const string Pusher = "UAL1";
    private const string Narrowbody = "B738";
    private const string Gate = "C11";
    private const string Pushp = "PUSHP A G N";

    /// <summary>
    /// A second push past A's BC junction, which is still behind the nose at the hold pose: A runs 27.7&deg; through
    /// A/G, and BC meets it at node 76, about 360 ft southwest of G.
    /// </summary>
    private const string SecondPushp = "PUSHP A BC N";

    /// <summary>The tick budget for the whole tow, seconds.</summary>
    private const int MaxTowSeconds = 600;

    /// <summary>How long the tow runs before it is amended or captured, seconds: well inside the push-off.</summary>
    private const int MidTowSeconds = 3;

    private const string PushPastKeepsItsPlan = "Unable, a push past a point keeps its plan — PUSHM re-plans it, or TAXI out";

    private const string PushpUnderWay = "Unable, a push past a point cannot change a tow under way — PUSHM re-plans it, or TAXI out";

    /// <summary>
    /// From the hold after a push, a PUSHP reaches its handler, which judges it from the hold pose: a second push past G
    /// facing north finds G ahead now, and says so.
    /// </summary>
    [Fact]
    public void Pushp_WhileHoldingAfterThePush_IsJudgedByItsHandler()
    {
        if (StartTow() is not var (ground, _))
        {
            return;
        }

        Assert.True(FlyToRest(ground.Engine) > 0, "the tow never came to rest");
        CommandResult again = ground.Engine.SendCommand(Pusher, Pushp);
        output.WriteLine($"{Pushp} after the push: {again.Success} \"{again.Message}\"");

        Assert.False(again.Success, again.Message);
        Assert.Equal("Unable, G is not behind us facing north", again.Message);
    }

    /// <summary>
    /// From the hold after the push, a second <c>PUSHP</c> whose point is still behind the nose plans another tow: A's BC
    /// junction sits southwest of the hold pose, behind the north-facing aircraft, and the push ends holding a new
    /// <see cref="PushbackPhase"/> that knows it is a push past a point.
    /// </summary>
    [Fact]
    public void Pushp_FromTheHoldAfterThePush_PlansAnotherTow()
    {
        if (StartTow() is not var (ground, aircraft))
        {
            return;
        }

        Assert.True(FlyToRest(ground.Engine) > 0, "the tow never came to rest");
        CommandResult again = ground.Engine.SendCommand(Pusher, SecondPushp);
        output.WriteLine($"{SecondPushp} after the push: {again.Success} \"{again.Message}\"");

        Assert.True(again.Success, again.Message);
        PushbackPhase move = Assert.IsType<PushbackPhase>(aircraft.Phases!.CurrentPhase);
        Assert.Equal(PushPlanKind.PushPast, move.KeptPlan);
        Assert.True(FlyToRest(ground.Engine) > 0, "the second tow never came to rest");
    }

    [Fact]
    public void Pushp_DuringAPushpTow_IsRefusedInItsOwnWords()
    {
        if (StartTow() is not var (ground, aircraft))
        {
            return;
        }

        Tick(ground.Engine, MidTowSeconds);
        CommandResult again = ground.Engine.SendCommand(Pusher, Pushp);

        Assert.False(again.Success, again.Message);
        Assert.Equal(PushpUnderWay, again.Message);
        Assert.IsType<PushbackPhase>(aircraft.Phases!.CurrentPhase);
    }

    [Fact]
    public void Pushp_DuringTheTugsRelease_IsRefusedTugStopping()
    {
        if (StartTow() is not var (ground, aircraft))
        {
            return;
        }

        Tick(ground.Engine, MidTowSeconds);
        CommandResult taxi = ground.Engine.SendCommand(Pusher, "TAXIAUTO 28R");
        Assert.True(taxi.Success, taxi.Message);
        Assert.IsType<TugReleasePhase>(aircraft.Phases!.CurrentPhase);

        CommandResult again = ground.Engine.SendCommand(Pusher, Pushp);

        Assert.False(again.Success, again.Message);
        Assert.Equal("Unable, tug stopping", again.Message);
    }

    /// <summary>
    /// Holding in position on A at G, facing north with no taxi route, the aircraft is pushed back past BC behind it, and the
    /// answer names no route dropped.
    /// </summary>
    [Fact]
    public void Pushp_HoldingInPositionOnATaxiway_PushesBackPastThePoint()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        GroundNode junction = ground.Layout.FindStraightIntersectionNodes("A", "G")[0];
        double northDeg = AirportGroundLayout.GetEdgeBearingForTaxiway(junction, "A", 0.0) ?? throw new InvalidOperationException("no A edge at G");
        AircraftState aircraft = SfoGroundHarness.SpawnAt(
            ground,
            Pusher,
            Narrowbody,
            (junction, new TrueHeading(northDeg)),
            new HoldingInPositionPhase()
        );
        CommandResult result = ground.Engine.SendCommand(Pusher, SecondPushp);
        output.WriteLine($"{SecondPushp} holding in position: {result.Success} \"{result.Message}\"");

        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain("taxi route cleared", result.Message);
        Assert.IsType<PushbackPhase>(aircraft.Phases!.CurrentPhase);
        Assert.True(FlyToRest(ground.Engine) > 0, "the tow never came to rest");
    }

    [Fact]
    public void PushFace_DuringAPushpTow_IsRefusedAsAPushPastKeepingItsPlan()
    {
        if (StartTow() is not var (ground, _))
        {
            return;
        }

        Tick(ground.Engine, MidTowSeconds);
        CommandResult amended = ground.Engine.SendCommand(Pusher, "PUSH FACE S");

        Assert.False(amended.Success, amended.Message);
        Assert.Equal(PushPastKeepsItsPlan, amended.Message);
    }

    /// <summary>
    /// A <c>PUSHP</c> tow captured mid-push, carried through the recording's JSON and restored into a fresh engine, still
    /// knows it is a push past a point: <c>PUSH FACE</c> is refused with the same words.
    /// </summary>
    [Fact]
    public void PushFace_AfterARewindIntoAPushpTow_IsStillRefusedAsAPushPast()
    {
        if (StartTow() is not var (ground, _))
        {
            return;
        }

        Tick(ground.Engine, MidTowSeconds);
        string json = JsonSerializer.Serialize(ground.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        StateSnapshotDto snapshot = JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!;

        SfoGround restoredGround =
            SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off)
            ?? throw new InvalidOperationException("SFO loaded once and not again");
        restoredGround.Engine.RestoreFromSnapshot(snapshot);
        AircraftState restored = restoredGround.Engine.FindAircraft(Pusher) ?? throw new InvalidOperationException("the restore lost the aircraft");
        PushbackPhase move = Assert.IsType<PushbackPhase>(restored.Phases!.CurrentPhase);
        Assert.Equal(PushPlanKind.PushPast, move.KeptPlan);

        CommandResult amended = restoredGround.Engine.SendCommand(Pusher, "PUSH FACE S");

        Assert.False(amended.Success, amended.Message);
        Assert.Equal(PushPastKeepsItsPlan, amended.Message);
    }

    private (SfoGround Ground, AircraftState Aircraft)? StartTow()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        AircraftState aircraft = SfoGroundHarness.SpawnParked(ground, Pusher, Narrowbody, Gate);
        CommandResult pushed = ground.Engine.SendCommand(Pusher, Pushp);
        Assert.True(pushed.Success, pushed.Message);
        Assert.IsType<PushbackPhase>(aircraft.Phases!.CurrentPhase);
        return (ground, aircraft);
    }

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int second = 0; second < seconds; second++)
        {
            engine.TickOneSecond();
        }
    }

    private static int FlyToRest(SimulationEngine engine) =>
        SfoGroundHarness.TickUntil(
            engine,
            () =>
                engine.FindAircraft(Pusher) is { Phases.CurrentPhase: HoldingAfterPushbackPhase } a
                && (a.GroundSpeed < SfoGroundHarness.StationarySpeedKts),
            MaxTowSeconds,
            null
        );
}
