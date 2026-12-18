using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Soak;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3912: the dry run of the navigator's first turn (<see cref="GroundNavigator.FirstTurnFrom"/>) over the stand-in route toward
/// the stand's usual taxi out (<see cref="TugTaxiOutCheck.UsualRoute"/>) lays the same turn the live navigator lays for TAXI A
/// from where a bare PUSH left the aircraft. Real SFO stands, both aircraft of the type that really parks there.
/// </summary>
public class Yaat3912FirstTurnParityTests(ITestOutputHelper output)
{
    private const string Pusher = "UAL300";
    private const string Parked = "UAL462";

    /// <summary>Well past the longest of these pushes.</summary>
    private const int PushBudgetSeconds = 600;

    /// <summary>How long the TAXI may take to start its taxiing phase.</summary>
    private const int TaxiStartBudgetSeconds = 30;

    private const double RadiusToleranceFt = 0.5;
    private const double SweepToleranceDeg = 2.0;
    private const double CentreToleranceFt = 2.0;

    /// <summary>F6's taxi out toward A turns about to the left, through about 205 degrees.</summary>
    private const double F6SweepDeg = 205.0;

    /// <summary>
    /// Off F6 beside F7, D3 beside D4 and E3K beside E2: the dry run's first turn and pending reversal are the live navigator's.
    /// F6's is the long left turn about.
    /// </summary>
    [Theory]
    [InlineData("F6", "F7")]
    [InlineData("D3", "D4")]
    [InlineData("E3K", "E2")]
    public void FirstTurnFrom_TheUsualRoute_IsTheTurnTaxiAFlies(string stand, string parkedStand)
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState parked) = PushOff(ground, stand, parkedStand);
        FlownFirstTurn dry = DryRun(ground.Layout, pusher, parked, stand);
        output.WriteLine($"dry run: turn {Describe(dry.Turn)}, reversal {Describe(dry.PendingReversal)}, brake {dry.Brake}, held {dry.HeldUnable}");

        CommandResult taxi = ground.Engine.SendCommand(Pusher, "TAXI A");
        Assert.True(taxi.Success, taxi.Message);
        SfoGroundHarness.TickUntil(ground.Engine, () => pusher.Phases?.CurrentPhase is TaxiingPhase, TaxiStartBudgetSeconds, null);
        GroundNavigator live = Assert.IsType<TaxiingPhase>(pusher.Phases?.CurrentPhase).Navigator;
        output.WriteLine($"live: turn {Describe(live.CurrentSlowTurn)}, reversal {Describe(live.PendingTurnAboutArc)}");
        output.WriteLine($"live route: {Lead(pusher.Ground.AssignedTaxiRoute)}");

        AssertSameTurn(live.CurrentSlowTurn, dry.Turn, "first turn");
        AssertSameTurn(live.PendingTurnAboutArc, dry.PendingReversal, "pending reversal");
        if (stand == "F6")
        {
            PathPrimitiveSlowTurn turn = Assert.IsType<PathPrimitiveSlowTurn>(dry.Turn);
            Assert.False(turn.RightTurn, "F6 turns about to the right");
            Assert.True(Math.Abs(turn.SweepDeg - F6SweepDeg) <= SweepToleranceDeg, $"F6 sweeps {turn.SweepDeg:F1}°");
        }
    }

    /// <summary>
    /// The dry run logs nothing under the navigator's or the turn-about fit's categories, so a judge's dry run never shows
    /// in the log as an aircraft nobody flies; one that throws leaves logging on, and a live navigator on the same thread
    /// then still logs as it sets up its TAXI.
    /// </summary>
    [Fact]
    public void FirstTurnFrom_LogsNothing_AndLeavesTheLiveNavigatorLogging()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState parked) = PushOff(ground, "F6", "F7");
        using var capture = new CapturingSimLogProvider(LogLevel.Debug, CaptureCapacity);
        using ILoggerFactory factory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(capture));
        SimLog.InitializeForTest(factory);

        DryRun(ground.Layout, pusher, parked, "F6");
        List<CapturedLogRecord> dry = [.. capture.Drain().Where(IsNavigatorRecord)];
        output.WriteLine($"dry run logged {dry.Count} navigator line(s): {string.Join(" | ", dry.Select(r => r.Message))}");
        Assert.Empty(dry);

        var start = new FirstTurnStart(pusher.Position, pusher.TrueHeading.Degrees, pusher.AircraftType, AircraftCategory.Jet, ground.Layout);
        Assert.ThrowsAny<Exception>(() => GroundNavigator.FirstTurnFrom(null!, start));

        CommandResult taxi = ground.Engine.SendCommand(Pusher, "TAXI A");
        Assert.True(taxi.Success, taxi.Message);
        SfoGroundHarness.TickUntil(ground.Engine, () => pusher.Phases?.CurrentPhase is TaxiingPhase, TaxiStartBudgetSeconds, null);
        Assert.Contains(capture.Drain(), IsNavigatorRecord);
    }

    /// <summary>How many log lines the capture keeps: far more than one push's TAXI set-up writes.</summary>
    private const int CaptureCapacity = 100_000;

    private static bool IsNavigatorRecord(CapturedLogRecord record) => record.Category is "GroundNavigator" or "TurnAboutFit";

    /// <summary>The dry run from the aircraft's held pose over the stand-in route toward its stand's usual taxi out.</summary>
    private FlownFirstTurn DryRun(AirportGroundLayout layout, AircraftState pusher, AircraftState parked, string stand)
    {
        GroundNode standNode = layout.FindParkingByName(stand) ?? throw new InvalidOperationException($"SFO layout has no stand {stand}");
        UsualTaxiOut usual = Assert.IsType<UsualTaxiOut>(
            UsualTaxiOut.Of(layout, standNode, MovementAreaClassification.For(layout), out string whyNot),
            exactMatch: true
        );
        Assert.Equal("", whyNot);
        var end = new PushbackPose(pusher.Position, pusher.TrueHeading.Degrees);
        var footprint = AircraftFootprint.FromType(pusher.AircraftType);
        TaxiRoute route = Assert.IsType<TaxiRoute>(TugTaxiOutCheck.UsualRoute(layout, end, footprint, usual, [AtStand(parked)]), exactMatch: true);
        output.WriteLine($"dry route: {Lead(route)}");
        output.WriteLine(
            $"mid edge {Nodes(layout.FindMidEdgeTaxiStart(end.Position))}, nearest edge {Nodes(layout.FindNearestTaxiEdge(end.Position)?.Edge)}, "
                + $"usual {usual.Lane} end {usual.LaneEnd.Id} bearing {usual.BearingTrueDeg:F1}"
        );
        return GroundNavigator.FirstTurnFrom(
            route,
            new FirstTurnStart(pusher.Position, pusher.TrueHeading.Degrees, pusher.AircraftType, footprint.Category, layout)
        );
    }

    private static void AssertSameTurn(PathPrimitiveSlowTurn? live, PathPrimitiveSlowTurn? dry, string what)
    {
        if (live is null)
        {
            Assert.Null(dry);
            return;
        }

        Assert.NotNull(dry);
        Assert.Equal(live.RightTurn, dry.RightTurn);
        Assert.True(Math.Abs(live.RadiusFt - dry.RadiusFt) <= RadiusToleranceFt, $"{what}: radius {dry.RadiusFt:F1} ft, live {live.RadiusFt:F1} ft");
        Assert.True(Math.Abs(live.SweepDeg - dry.SweepDeg) <= SweepToleranceDeg, $"{what}: sweep {dry.SweepDeg:F1}°, live {live.SweepDeg:F1}°");
        double centreFt =
            GeoMath.DistanceNm(new LatLon(live.CenterLat, live.CenterLon), new LatLon(dry.CenterLat, dry.CenterLon)) * GeoMath.FeetPerNm;
        Assert.True(centreFt <= CentreToleranceFt, $"{what}: centre {centreFt:F1} ft off the live one");
    }

    /// <summary>
    /// UAL462 parked on <paramref name="parkedStand"/> first, UAL300 on <paramref name="stand"/>, a bare PUSH flown to its end.
    /// </summary>
    private static (AircraftState Pusher, AircraftState Parked) PushOff(SfoGround ground, string stand, string parkedStand)
    {
        AircraftState parked = SfoGroundHarness.SpawnParked(ground, Parked, TypeAt(parkedStand), parkedStand);
        parked.Ground.ParkingSpot = parkedStand;
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, TypeAt(stand), stand);
        pusher.Ground.ParkingSpot = stand;
        CommandResult push = ground.Engine.SendCommand(Pusher, "PUSH");
        Assert.True(push.Success, push.Message);
        SfoGroundHarness.TickUntil(ground.Engine, () => pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase, PushBudgetSeconds, null);
        Assert.IsType<HoldingAfterPushbackPhase>(pusher.Phases?.CurrentPhase);
        return (pusher, parked);
    }

    private static string Nodes(GroundEdge? edge) =>
        edge is null
            ? "none"
            : $"{edge.TaxiwayName} {edge.Nodes[0].Id}->{edge.Nodes[1].Id} brg {GeoMath.BearingTo(edge.Nodes[0].Position, edge.Nodes[1].Position):F1}";

    /// <summary>A route's first segments: their nodes and taxiways.</summary>
    private static string Lead(TaxiRoute? route) =>
        route is null ? "none" : string.Join(" ", route.Segments.Take(4).Select(s => $"{s.FromNodeId}->{s.ToNodeId}:{s.TaxiwayName}"));

    /// <summary>The parked aircraft as the planner's neighbour at its stand.</summary>
    private static TugParkedNeighbour AtStand(AircraftState parked) =>
        new()
        {
            Callsign = parked.Callsign,
            Position = parked.Position,
            TrueHeadingDeg = parked.TrueHeading.Degrees,
            Footprint = AircraftFootprint.FromType(parked.AircraftType),
            StandName = parked.Ground.ParkingSpot,
            AtStand = true,
            TowedNoseFirst = false,
        };

    private static string Describe(PathPrimitiveSlowTurn? turn) =>
        turn is null
            ? "none"
            : $"r={turn.RadiusFt:F1}ft sweep={turn.SweepDeg:F1}° {(turn.RightTurn ? "R" : "L")} centre {turn.CenterLat:F6},{turn.CenterLon:F6}";

    /// <summary>The type that really parks at a stand (KSFO stand-type table).</summary>
    private static string TypeAt(string stand) =>
        RealStandTypes.MostCommon("KSFO", stand)
        ?? RealStandTypes.MostCommon("KSFO", stand.TrimEnd('T', 'K', 'V'))
        ?? throw new InvalidOperationException($"no stand type for {stand}");
}
