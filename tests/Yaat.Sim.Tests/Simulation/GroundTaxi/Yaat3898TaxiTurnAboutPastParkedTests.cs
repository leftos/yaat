using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3898: after a bare PUSH beside an aircraft at its stand, TAXI A turns the aircraft about. The taxier is held for the
/// parked aircraft only when the turn it flies brings its outline inside the pair's floor, never by the centre stop ring its
/// nose happens to point into. Real SFO stands, both aircraft of the type that really parks there.
/// </summary>
public class Yaat3898TaxiTurnAboutPastParkedTests(ITestOutputHelper output)
{
    private const string Pusher = "UAL300";
    private const string Parked = "UAL462";

    /// <summary>Well past the longest of these pushes.</summary>
    private const int PushBudgetSeconds = 600;

    /// <summary>The hang guard on the taxi: far longer than 300 ft takes at taxi speed.</summary>
    private const int TaxiBudgetSeconds = 300;

    /// <summary>How far a taxier held where the push left it may creep before the hold binds, feet.</summary>
    private const double HeldMovedFt = 3.0;

    /// <summary>How far the aircraft must move along its taxi to count as taxiing out, feet.</summary>
    private const double TaxiesOutFt = 300.0;

    /// <summary>
    /// F6 (E75L) pushed straight back beside F7 (E75L), then TAXI A: the turn about keeps F7's outline at least 30.7 ft off,
    /// outside the 24.5 ft floor, so the aircraft taxis out. It was held at 0 by the proximity stop: centre 126.69 ft inside the
    /// 131.0 ft stop ring, F7 58° off the nose, and the route's first leg measured from its own centre, 0.01 ft under the
    /// 126.7 ft lateral clearance.
    /// </summary>
    [Fact]
    public void BarePushOffF6_ThenTaxiA_TurnsAboutPastF7OutsideTheFloor()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState parked, string pushAnswer) = PushOff(ground, "F6", "F7");
        Assert.Equal("Push straight back (nose west) (passes close to UAL462 at F7)", pushAnswer);
        CommandResult taxi = ground.Engine.SendCommand(Pusher, "TAXI A");
        Assert.True(taxi.Success, taxi.Message);
        Assert.Equal("Taxi via A (UAL300 pushed facing 263 and turns about to taxi; PUSH FACE SE would have faced the route)", taxi.Message);

        (double movedFt, double leastFt) = TaxiOut(ground, pusher, parked);
        output.WriteLine($"moved {movedFt:F1} ft, least outline to {Parked} {leastFt:F1} ft, floor {FloorFt(pusher, parked):F1} ft");
        Assert.True(movedFt > TaxiesOutFt, $"moved {movedFt:F1} ft along TAXI A, yielding to {pusher.Ground.AutoYieldTarget ?? "nobody"}");
        Assert.True(leastFt >= FloorFt(pusher, parked), $"came {leastFt:F1} ft from {Parked}'s outline");
    }

    /// <summary>
    /// Off D3 beside D4 and off D4 beside D5 the turn about TAXI A flies really fouls the parked aircraft (flown alone, it
    /// comes 18.3 ft and 10.7 ft from its outline), so the taxier stays where the push left it, yielding to it, and never comes
    /// inside the floor.
    /// </summary>
    [Theory]
    [InlineData("D3", "D4")]
    [InlineData("D4", "D5")]
    public void BarePush_ThenTaxiA_WhoseTurnAboutFoulsTheParkedAircraft_StaysHeldOutsideTheFloor(string stand, string parkedStand)
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState parked, _) = PushOff(ground, stand, parkedStand);
        CommandResult taxi = ground.Engine.SendCommand(Pusher, "TAXI A");
        Assert.True(taxi.Success, taxi.Message);

        (double movedFt, double leastFt) = TaxiOut(ground, pusher, parked);
        Assert.True(leastFt >= FloorFt(pusher, parked), $"came {leastFt:F1} ft from {Parked}'s outline after {movedFt:F1} ft");
        Assert.True(movedFt < HeldMovedFt, $"moved {movedFt:F1} ft along TAXI A");
        Assert.Equal(Parked, pusher.Ground.AutoYieldTarget);
    }

    /// <summary>
    /// UAL462 parked on <paramref name="parkedStand"/> first, UAL300 on <paramref name="stand"/>, a bare PUSH flown to its end;
    /// the push's answer with them.
    /// </summary>
    private static (AircraftState Pusher, AircraftState Parked, string PushAnswer) PushOff(SfoGround ground, string stand, string parkedStand)
    {
        AircraftState parked = SfoGroundHarness.SpawnParked(ground, Parked, TypeAt(parkedStand), parkedStand);
        parked.Ground.ParkingSpot = parkedStand;
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, TypeAt(stand), stand);
        pusher.Ground.ParkingSpot = stand;
        CommandResult push = ground.Engine.SendCommand(Pusher, "PUSH");
        Assert.True(push.Success, push.Message);
        SfoGroundHarness.TickUntil(ground.Engine, () => pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase, PushBudgetSeconds, null);
        Assert.IsType<HoldingAfterPushbackPhase>(pusher.Phases?.CurrentPhase);
        return (pusher, parked, push.Message ?? "");
    }

    /// <summary>
    /// How far the taxier rolls, and the least outline clearance to the parked aircraft, sampled each second until it has gone
    /// 300 ft or the hang guard ends it; the navigator's turn-about pieces are written out for the first seconds.
    /// </summary>
    private (double MovedFt, double LeastFt) TaxiOut(SfoGround ground, AircraftState pusher, AircraftState parked)
    {
        double movedFt = 0.0;
        double leastFt = GroundOutline.ClearanceBetween(pusher, aTowedNoseFirst: false, parked);
        int second = 0;
        LatLon last = pusher.Position;
        SfoGroundHarness.TickUntil(
            ground.Engine,
            () =>
            {
                movedFt += GeoMath.DistanceNm(last, pusher.Position) * GeoMath.FeetPerNm;
                last = pusher.Position;
                leastFt = Math.Min(leastFt, GroundOutline.ClearanceBetween(pusher, aTowedNoseFirst: false, parked));
                if (++second <= 5)
                {
                    output.WriteLine($"t={second}s moved {movedFt:F1} ft: {NavigatorPieces(pusher)}");
                }

                return movedFt > TaxiesOutFt;
            },
            TaxiBudgetSeconds,
            null
        );
        return (movedFt, leastFt);
    }

    /// <summary>The navigator's turn-about pieces now: its current slow turn, a pending reversal arc, a brake leg.</summary>
    private static string NavigatorPieces(AircraftState pusher) =>
        (pusher.Phases?.CurrentPhase is TaxiingPhase { Navigator: { } nav })
            ? $"slow turn {Describe(nav.CurrentSlowTurn)}, pending arc {Describe(nav.PendingTurnAboutArc)}, brake {nav.TurnAboutBrake?.ToString() ?? "none"}"
            : $"phase {pusher.Phases?.CurrentPhase?.Name}";

    private static string Describe(PathPrimitiveSlowTurn? turn) =>
        turn is null ? "none" : $"r={turn.RadiusFt:F1}ft sweep={turn.SweepDeg:F1}° {(turn.RightTurn ? "R" : "L")}";

    /// <summary>The pair's outline floor: its wingtip buffer by design group, less the 0.5 ft slack (24.5 ft for these ADG III pairs).</summary>
    private static double FloorFt(AircraftState pusher, AircraftState parked)
    {
        double bufferFt = GroundOutlineSweep.PairWingtipBufferFt(
            GroundOutlineSize.Of(AircraftFootprint.FromType(pusher.AircraftType), towedNoseFirst: false).DesignGroup,
            GroundOutlineSize.Of(AircraftFootprint.FromType(parked.AircraftType), towedNoseFirst: false).DesignGroup
        );
        return GroundOutlineSweep.FloorFt(bufferFt, bufferFt);
    }

    /// <summary>The type that really parks at a stand (KSFO stand-type table).</summary>
    private static string TypeAt(string stand) =>
        RealStandTypes.MostCommon("KSFO", stand) ?? throw new InvalidOperationException($"no stand type for {stand}");
}
