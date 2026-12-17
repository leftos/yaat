using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.Authoring;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-1245: a plain push never waits for an aircraft parked at its stand, which will not move. Either the push completes
/// past it, or the command is refused naming it. It does wait for an aircraft standing in the alley after its own push.
/// The real S1-OAK-2/3/4 scenario, every aircraft still at its stand.
/// </summary>
public class Yaat1245PushHeldByParkedNeighbourTests(ITestOutputHelper output)
{
    /// <summary>Well past the longest push off these stands that completes.</summary>
    private const int PushBudgetSeconds = 300;

    /// <summary>How far from the node a push to it may come to rest, feet.</summary>
    private const double StopToleranceFt = 15.0;

    /// <summary>The wingtip buffer less the half foot of sampling slack: the floor a plain push is held to, feet.</summary>
    private const double FloorFt = GroundOutlineSweep.WingtipBufferFt - GroundOutlineSweep.OutlineClearanceSlackFt;

    /// <summary>
    /// The pushes whose usual path comes inside the floor of an aircraft at its stand: off stand 24 past 25 and 23, and off
    /// stand 20 past 23, which lies beyond the 400 ft the planner chooses its templates within.
    /// </summary>
    [Theory]
    [InlineData("SWA1118", "PUSH TE FACE N")]
    [InlineData("SWA1118", "PUSH TE")]
    [InlineData("SWA1118", "PUSH TC")]
    [InlineData("SWA919", "PUSH TE")]
    [InlineData("SWA919", "PUSH TE FACE S")]
    public void PushPastAnAircraftParkedAtItsStand_CompletesClearOfEveryParkedAircraft(string callsign, string command)
    {
        if (Build() is not { } engine)
        {
            return;
        }

        AircraftState pusher = Aircraft(engine, callsign);
        List<AircraftState> parked =
        [
            .. engine.World.GetSnapshot().Where(a => (a.Callsign != callsign) && (a.Phases?.CurrentPhase is AtParkingPhase)),
        ];
        CommandResult push = engine.SendCommand(callsign, command);
        output.WriteLine($"{callsign} {command}: {push.Success} \"{push.Message}\"");
        Assert.True(push.Success, push.Message);
        Assert.DoesNotContain("holds short", push.Message);

        (string Callsign, double Ft) closest = ("nobody", double.MaxValue);
        double flownFt = 0.0;
        int seconds = 0;
        while ((seconds < PushBudgetSeconds) && (pusher.Phases?.CurrentPhase is not HoldingAfterPushbackPhase))
        {
            LatLon before = pusher.Position;
            engine.TickOneSecond();
            seconds++;
            flownFt += GeoMath.DistanceNm(before, pusher.Position) * GeoMath.FeetPerNm;
            bool pulled = pusher.Phases?.CurrentPhase is PushbackPhase { Move.Kind: PushbackLegKind.Pull };
            foreach (AircraftState other in parked)
            {
                double ft = GroundOutline.ClearanceBetween(pusher, pulled, other);
                closest = ft < closest.Ft ? (other.Callsign, ft) : closest;
            }
        }

        output.WriteLine(
            $"{callsign} {command}: {pusher.Phases?.CurrentPhase?.Name} after {seconds} s and {flownFt:F0} ft, closest {closest.Ft:F1} ft to "
                + $"{closest.Callsign}, ended {pusher.Position} heading {pusher.TrueHeading.Degrees:F0}"
        );
        Assert.True(
            pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase,
            $"{callsign} {command} was accepted (\"{push.Message}\") but after {PushBudgetSeconds} s stands in "
                + $"'{pusher.Phases?.CurrentPhase?.Name}' at {pusher.GroundSpeed:F1} kt, waiting for {pusher.Ground.AutoYieldTarget ?? "nobody"}"
        );
        Assert.All(parked, p => Assert.IsType<AtParkingPhase>(p.Phases?.CurrentPhase));
        Assert.True(closest.Ft >= FloorFt, $"{callsign} {command} came {closest.Ft:F1} ft from {closest.Callsign}");
    }

    /// <summary>
    /// Stand 20 facing south has no way past SWA2436 to the usual stop: it is pushed to node 932 on TE, the shortest tow of
    /// the taxiway nodes it can be lined up on.
    /// </summary>
    [Fact]
    public void PushRoundAParkedAircraft_EndsAtTheStopWithTheShortestTow()
    {
        if (Build() is not { } engine)
        {
            return;
        }

        GroundNode stop = new TestAirportGroundData().GetLayout("OAK")!.Nodes[932];
        AircraftState pusher = Aircraft(engine, "SWA919");
        CommandResult push = engine.SendCommand("SWA919", "PUSH TE FACE S");
        Assert.True(push.Success, push.Message);

        double flownFt = 0.0;
        LatLon last = pusher.Position;
        TickUntil(
            engine,
            () =>
            {
                flownFt += GeoMath.DistanceNm(last, pusher.Position) * GeoMath.FeetPerNm;
                last = pusher.Position;
                return pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase;
            }
        );

        double offFt = GeoMath.DistanceNm(pusher.Position, stop.Position) * GeoMath.FeetPerNm;
        output.WriteLine($"flown {flownFt:F0} ft, ended {offFt:F1} ft from node 932, heading {pusher.TrueHeading.Degrees:F0}");
        Assert.True(offFt <= StopToleranceFt, $"ended {offFt:F0} ft from node 932");
        Assert.InRange(flownFt, 642.0, 682.0);
    }

    /// <summary>FDX895's push off FDX4 onto B3 has no way past FDX7384 on FDX3: it is refused, naming it, and not started.</summary>
    [Fact]
    public void PushWithNoWayPastAParkedAircraft_IsRefusedNamingIt()
    {
        if (Build() is not { } engine)
        {
            return;
        }

        AircraftState pusher = Aircraft(engine, "FDX895");
        CommandResult push = engine.SendCommand("FDX895", "PUSH B3");
        output.WriteLine($"FDX895 PUSH B3: {push.Success} \"{push.Message}\"");

        Assert.False(push.Success);
        Assert.Contains("would swing into FDX7384 at FDX3", push.Message);
        Assert.IsType<AtParkingPhase>(pusher.Phases?.CurrentPhase);
    }

    /// <summary>
    /// SWA2436 stands on TE's dead end after its own push, where SWA969's push off 25 must end: the push is accepted, names
    /// SWA2436, waits for it, and completes by itself once SWA2436 taxies.
    /// </summary>
    [Fact]
    public void PushToWhereAnAircraftHoldsAfterItsPush_NamesIt_AndCompletesOnceItTaxies()
    {
        if (Build() is not { } engine)
        {
            return;
        }

        AircraftState holder = Aircraft(engine, "SWA2436");
        AircraftState pusher = Aircraft(engine, "SWA969");
        CommandResult first = engine.SendCommand("SWA2436", "PUSH TE FACE S");
        Assert.True(first.Success, first.Message);
        TickUntil(engine, () => holder.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(holder.Phases?.CurrentPhase);

        LatLon start = pusher.Position;
        CommandResult push = engine.SendCommand("SWA969", "PUSH TE FACE S");
        output.WriteLine($"SWA969 PUSH TE FACE S: {push.Success} \"{push.Message}\"");
        Assert.True(push.Success, push.Message);
        Assert.Contains("(waits at the gate for SWA2436)", push.Message);

        TickUntil(engine, () => (pusher.Ground.AutoYieldTarget == "SWA2436") && (pusher.GroundSpeed < 0.1));
        Assert.IsType<PushbackPhase>(pusher.Phases?.CurrentPhase);
        Assert.Equal("SWA2436", pusher.Ground.AutoYieldTarget);
        double movedFt = GeoMath.DistanceNm(start, pusher.Position) * GeoMath.FeetPerNm;
        Assert.True(movedFt < 0.1, $"left the stand by {movedFt:F1} ft while it waits");

        CommandResult taxi = engine.SendCommand("SWA2436", "TAXI TE U W RWY 30");
        Assert.True(taxi.Success, taxi.Message);
        int seconds = TickUntil(engine, () => pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        output.WriteLine($"SWA969 is in {pusher.Phases?.CurrentPhase?.Name} {seconds} s after SWA2436's taxi");
        Assert.IsType<HoldingAfterPushbackPhase>(pusher.Phases?.CurrentPhase);
    }

    private SimulationEngine? Build()
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout("OAK") is null)
        {
            return null;
        }

        SimLogBuilder.CreateForTest(output).EnableCategory("TugMovePlanner", LogLevel.Debug).InitializeSimLog();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.LoadScenario(TrainingFixtures.Read(TrainingFixtures.IdB), 42, new DateTime(2026, 10, 25, 18, 0, 0, DateTimeKind.Utc));
        return engine;
    }

    private static AircraftState Aircraft(SimulationEngine engine, string callsign) => Assert.IsType<AircraftState>(engine.FindAircraft(callsign));

    /// <summary>Ticks until <paramref name="done"/> or the push budget passes; returns the seconds ticked.</summary>
    private static int TickUntil(SimulationEngine engine, Func<bool> done)
    {
        int seconds = 0;
        while ((seconds < PushBudgetSeconds) && !done())
        {
            engine.TickOneSecond();
            seconds++;
        }

        return seconds;
    }
}
