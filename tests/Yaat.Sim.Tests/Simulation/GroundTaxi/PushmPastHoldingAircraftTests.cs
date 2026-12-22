using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A push is refused or passed close only when every aircraft that decides it has had its say: a <c>PUSHM</c> whose last point
/// is blocked by an aircraft holding after its push waits for it, one an aircraft at its stand decides names that one, and an
/// aircraft parked far beyond the start is planned around at the usual floor before it is passed close. Real SFO stands, spots
/// and taxiways, B738s.
/// </summary>
public class PushmPastHoldingAircraftTests(ITestOutputHelper output)
{
    private const string Type = "B738";
    private const string Pusher = "UAL462";
    private const string Holder = "UAL300";
    private const string Parked = "UAL301";

    /// <summary>Well past the longest of these pushes that completes.</summary>
    private const int BudgetSeconds = 600;

    private static readonly LatLon BehindE11 = new(37.619317, -122.383271);
    private static readonly LatLon AheadOfC8 = new(37.613966, -122.383028);

    private const double UsualFloorFt = GroundOutlineSweep.WingtipBufferFt - GroundOutlineSweep.OutlineClearanceSlackFt;

    /// <summary>
    /// Off E11V the push to 6A passes a ramp node behind E11 on its way, and no tow off the stand lines up on that node itself.
    /// With an aircraft holding on 6A the push is accepted all the same, names it, waits, and ends once it taxies.
    /// </summary>
    [Fact]
    public void Pushm_OnlyAHoldingAircraftInTheWay_NamesIt_WaitsAndCompletesOnceItTaxies()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState pusher = Spawn(ground, Pusher, "E11V");
        HoldOnSpot(ground, "E10U", "6A");

        CommandResult push = Send(ground, $"PUSHM #{RampNodeAt(ground, BehindE11)} $6A");
        Assert.True(push.Success, push.Message);
        Assert.Contains("(waits at the gate for UAL300)", push.Message);
        AssertWaitsThenCompletes(ground, pusher);
    }

    /// <summary>
    /// Off C8 past a ramp node ahead of the nose to 5B, with an aircraft holding on 5B and one parked on C10: still refused,
    /// now for the node ahead of the nose, whose check fails before the swing past the parked one is judged (YAAT-4083).
    /// </summary>
    [Fact]
    public void Pushm_AHoldingAndAParkedAircraftInTheWay_IsRefusedNamingTheNodeAheadOfTheNose()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState pusher = Spawn(ground, Pusher, "C8");
        HoldOnSpot(ground, "C9", "5B");
        Spawn(ground, Parked, "C10");

        int aheadNode = RampNodeAt(ground, AheadOfC8);
        CommandResult push = Send(ground, $"PUSHM #{aheadNode} $5B");
        Assert.False(push.Success, push.Message);
        Assert.Equal($"Unable, node {aheadNode} is ahead of the nose — the aircraft has to be pushed back off the stand first", push.Message);
        Assert.IsType<AtParkingPhase>(pusher.Phases?.CurrentPhase);
    }

    /// <summary>The usual path passes a stand over 1,200 ft from the start inside the floor, and another path does not.</summary>
    [Theory]
    [InlineData("B12", "5", "C7")]
    [InlineData("D10", "7", "E10U")]
    public void PastAParkedAircraftOver1200FtFromTheStart_KeepsTheUsualFloor(string stand, string spot, string parkedStand)
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState pusher = Spawn(ground, Pusher, stand);
        AircraftState parked = Spawn(ground, Parked, parkedStand);
        double apartFt = GeoMath.DistanceNm(pusher.Position, parked.Position) * GeoMath.FeetPerNm;
        Assert.True(apartFt > 1200.0, $"test setup: {parkedStand} lies {apartFt:F0} ft from {stand}");

        CommandResult push = Send(ground, $"PUSH ${spot}");
        Assert.True(push.Success, push.Message);
        Assert.DoesNotContain(Parked, push.Message);

        double closestFt = double.MaxValue;
        TickUntil(
            ground,
            () =>
            {
                closestFt = Math.Min(closestFt, ClearanceFt(pusher, parked));
                return pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase;
            }
        );
        output.WriteLine($"{pusher.Phases?.CurrentPhase?.Name}, closest {closestFt:F1} ft, waits for {pusher.Ground.AutoYieldTarget ?? "nobody"}");
        Assert.IsType<HoldingAfterPushbackPhase>(pusher.Phases?.CurrentPhase);
        Assert.True(closestFt >= UsualFloorFt, $"came {closestFt:F1} ft from {Parked}");
    }

    /// <summary>One push past both: it is planned clear of the parked aircraft, waits for the holding one, then completes.</summary>
    [Theory]
    [InlineData("E10U", "6A", "E7", "D10")]
    [InlineData("D9", "5A", "D3", "D4")]
    public void PastAParkedAndAHoldingAircraft_ClearsTheParkedOne_ThenWaitsForTheHoldingOne(
        string stand,
        string spot,
        string parkedStand,
        string holderStand
    )
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        HoldOnSpot(ground, holderStand, spot);
        AircraftState pusher = Spawn(ground, Pusher, stand);
        AircraftState parked = Spawn(ground, Parked, parkedStand);

        CommandResult push = Send(ground, $"PUSH ${spot}");
        Assert.True(push.Success, push.Message);
        Assert.Contains("(waits at the gate for UAL300)", push.Message);
        Assert.DoesNotContain(Parked, push.Message);

        double closestFt = AssertWaitsThenCompletes(ground, pusher, parked);
        Assert.True(closestFt >= UsualFloorFt, $"came {closestFt:F1} ft from {Parked}");
    }

    /// <summary>
    /// S ends at node 639, its one edge there leading north, away from its junction with S3 to the east: no stop facing that
    /// junction. The same node is one for a push facing the way S runs.
    /// </summary>
    [Fact]
    public void AStopTheTaxiwayRunsAwayFrom_IsNoStopFacingTheJunction()
    {
        TestVnasData.EnsureInitialized();
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        GroundNode bend = layout.Nodes[639];
        GroundNode junction = layout.Nodes[676];
        Assert.Contains(junction.Edges, e => e.MatchesTaxiway("S3"));
        GroundEdge only = Assert.IsType<GroundEdge>(Assert.Single(bend.Edges, e => e.MatchesTaxiway("S")));
        double alongDeg = GeoMath.BearingTo(bend.Position, only.OtherNode(bend).Position);
        double towardDeg = GeoMath.BearingTo(bend.Position, junction.Position);
        output.WriteLine($"S leaves node 639 on {alongDeg:F0}; the junction bears {towardDeg:F0}");

        Assert.False(TugPlanBuilder.LeadsToward(bend, "S", towardDeg));
        Assert.True(TugPlanBuilder.LeadsToward(bend, "S", alongDeg));
    }

    /// <summary>The ramp node at <paramref name="at"/>: a cut node, whose id shifts with the graph and whose place does not.</summary>
    private static int RampNodeAt(SfoGround ground, LatLon at)
    {
        GroundNode node = ground
            .Layout.Nodes.Values.Where(n => n.Type == GroundNodeType.TaxiwayIntersection)
            .MinBy(n => GeoMath.DistanceNm(n.Position, at))!;
        double offFt = GeoMath.DistanceNm(node.Position, at) * GeoMath.FeetPerNm;
        Assert.True(offFt < 10.0, $"test setup: the nearest node lies {offFt:F0} ft off");
        return node.Id;
    }

    private static AircraftState Spawn(SfoGround ground, string callsign, string stand)
    {
        AircraftState aircraft = SfoGroundHarness.SpawnParked(ground, callsign, Type, stand);
        aircraft.Ground.ParkingSpot = stand;
        return aircraft;
    }

    /// <summary><see cref="Holder"/> pushed off <paramref name="stand"/> onto the spot, where it holds.</summary>
    private void HoldOnSpot(SfoGround ground, string stand, string spot)
    {
        AircraftState holder = Spawn(ground, Holder, stand);
        CommandResult push = ground.Engine.SendCommand(Holder, $"PUSH ${spot}");
        output.WriteLine($"{Holder} off {stand}: {push.Success} \"{push.Message}\"");
        Assert.True(push.Success, push.Message);
        TickUntil(ground, () => holder.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(holder.Phases?.CurrentPhase);
    }

    private CommandResult Send(SfoGround ground, string command)
    {
        CommandResult result = ground.Engine.SendCommand(Pusher, command);
        output.WriteLine($"{command}: {result.Success} \"{result.Message}\"");
        return result;
    }

    /// <summary>
    /// The push stops for <see cref="Holder"/>, and completes once it taxies; returns the closest it came to each of
    /// <paramref name="others"/>, feet.
    /// </summary>
    private static double AssertWaitsThenCompletes(SfoGround ground, AircraftState pusher, params AircraftState[] others)
    {
        double closestFt = double.MaxValue;
        bool Ticked(bool done)
        {
            closestFt = others.Select(o => ClearanceFt(pusher, o)).Append(closestFt).Min();
            return done;
        }

        TickUntil(ground, () => Ticked((pusher.Ground.AutoYieldTarget == Holder) && (pusher.GroundSpeed < 0.1)));
        Assert.IsType<PushbackPhase>(pusher.Phases?.CurrentPhase);
        Assert.Equal(Holder, pusher.Ground.AutoYieldTarget);

        CommandResult taxi = ground.Engine.SendCommand(Holder, "TAXI A");
        Assert.True(taxi.Success, taxi.Message);
        TickUntil(ground, () => Ticked(pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase));
        Assert.IsType<HoldingAfterPushbackPhase>(pusher.Phases?.CurrentPhase);
        return closestFt;
    }

    private static double ClearanceFt(AircraftState pusher, AircraftState other) =>
        GroundOutline.ClearanceBetween(pusher, pusher.Phases?.CurrentPhase is PushbackPhase { Move.Kind: PushbackLegKind.Pull }, other);

    private static void TickUntil(SfoGround ground, Func<bool> done)
    {
        for (int t = 0; (t < BudgetSeconds) && !done(); t++)
        {
            ground.Engine.TickOneSecond();
        }
    }
}
