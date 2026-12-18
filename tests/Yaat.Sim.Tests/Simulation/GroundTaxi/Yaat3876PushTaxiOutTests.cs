using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3876: a bare push beside an aircraft at its stand ends where the first turn onto the taxilane clears it, pushed
/// further straight back when the usual end does not, so the aircraft taxis out past it. Real SFO stands, both aircraft
/// staged with the type that really parks there.
/// </summary>
public class Yaat3876PushTaxiOutTests(ITestOutputHelper output)
{
    private const string Pusher = "UAL300";
    private const string Parked = "UAL462";

    /// <summary>Well past the longest of these pushes.</summary>
    private const int PushBudgetSeconds = 600;

    /// <summary>The hang guard on the taxi: far longer than 300 ft takes at taxi speed.</summary>
    private const int TaxiBudgetSeconds = 300;

    /// <summary>How far the aircraft must move along its taxi to count as taxiing out, feet.</summary>
    private const double TaxiesOutFt = 300.0;

    /// <summary>
    /// A bare PUSH beside an aircraft at its stand, flown to its end, then a TAXI: the push's answer is exactly
    /// <paramref name="pushAnswer"/>, and the aircraft taxis more than 300 ft.
    /// </summary>
    [Theory]
    [InlineData("E6", "E3K", "A", "Push straight back (nose southeast) (passes close to UAL462 at E3K)")]
    [InlineData("E6", "E3T", "A", "Push straight back (nose southeast) (passes close to UAL462 at E3T)")]
    [InlineData("E3K", "E2", "A", "Push straight back (nose south) (passes close to UAL462 at E2)")]
    [InlineData("F10", "F9", "A", "Push straight back (nose southeast) (passes close to UAL462 at F9)")]
    public void BarePush_ThenTaxi_TaxisOutPastTheParkedNeighbour(string stand, string parkedStand, string taxiway, string pushAnswer)
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState parked = SfoGroundHarness.SpawnParked(ground, Parked, TypeAt(parkedStand), parkedStand);
        parked.Ground.ParkingSpot = parkedStand;
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, TypeAt(stand), stand);
        pusher.Ground.ParkingSpot = stand;

        CommandResult push = ground.Engine.SendCommand(Pusher, "PUSH");
        output.WriteLine($"{stand} ({pusher.AircraftType}) beside {parkedStand} ({parked.AircraftType}): PUSH {push.Success} \"{push.Message}\"");
        Assert.True(push.Success, push.Message);
        SfoGroundHarness.TickUntil(ground.Engine, () => pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase, PushBudgetSeconds, null);
        Assert.IsType<HoldingAfterPushbackPhase>(pusher.Phases?.CurrentPhase);
        string endLane = ground.Layout.FindNearestTaxiEdge(pusher.Position)?.Edge.TaxiwayName ?? "none";
        output.WriteLine($"push ended {GroundOutline.ClearanceBetween(pusher, false, parked):F1} ft from {Parked}, nearest lane {endLane}");

        CommandResult taxi = ground.Engine.SendCommand(Pusher, $"TAXI {taxiway}");
        double movedFt = taxi.Success ? TaxiedFt(ground, pusher) : 0.0;
        output.WriteLine($"TAXI {taxiway}: {taxi.Success} \"{taxi.Message}\", moved {movedFt:F1} ft");
        string yieldsTo = pusher.Ground.AutoYieldTarget ?? "nobody";
        double apartFt = GroundOutline.ClearanceBetween(pusher, false, parked);
        output.WriteLine(
            $"then {pusher.Phases?.CurrentPhase?.Name}, {pusher.GroundSpeed:F1} kt, yields to {yieldsTo}, {apartFt:F1} ft from {Parked}"
        );

        Assert.Equal(pushAnswer, push.Message);
        Assert.True(movedFt > TaxiesOutFt, $"moved {movedFt:F1} ft along TAXI {taxiway}: {taxi.Message}");
    }

    /// <summary>
    /// A bare PUSH beside an aircraft at its stand, both of the types that really park there, where the usual straight back
    /// swings into the parked one and no longer straight back clears it, so the push is planned onto a faced stop where it
    /// would have ended, and from that stop the first turn onto the taxilane comes inside the parked one's floor either way:
    /// the answer says the taxi out is blocked, and by whom, after the passes-close note when the push passes close.
    /// </summary>
    [Theory]
    [InlineData("D2", "D3", "Push straight back (nose northwest) (passes close to UAL462 at D3) (taxi out blocked by UAL462 at D3)")]
    [InlineData("D3", "D4", "Push straight back (nose north) (passes close to UAL462 at D4) (taxi out blocked by UAL462 at D4)")]
    [InlineData("D4", "D5", "Push straight back (nose northwest) (passes close to UAL462 at D5) (taxi out blocked by UAL462 at D5)")]
    public void BarePush_OntoAFacedStopWhoseTaxiOutIsBlocked_AnswerSaysSo(string stand, string parkedStand, string pushAnswer)
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState parked = SfoGroundHarness.SpawnParked(ground, Parked, TypeAt(parkedStand), parkedStand);
        parked.Ground.ParkingSpot = parkedStand;
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, TypeAt(stand), stand);
        pusher.Ground.ParkingSpot = stand;

        CommandResult push = ground.Engine.SendCommand(Pusher, "PUSH");
        output.WriteLine($"{stand} ({pusher.AircraftType}) beside {parkedStand} ({parked.AircraftType}): PUSH {push.Success} \"{push.Message}\"");
        Assert.True(push.Success, push.Message);
        Assert.Equal(pushAnswer, push.Message);
    }

    /// <summary>
    /// A bare PUSH beside an aircraft at its stand, both of the types that really park there, whose every plain path swings
    /// the outline into the parked one (E10V straight back crosses E8's outline; E9's push-off reaches E11V's) is refused,
    /// offering PUSHF.
    /// </summary>
    [Theory]
    [InlineData("E10V", "E8", "Unable, the pushback would swing into UAL462 at E8. To force it: PUSHF")]
    [InlineData("E9", "E11V", "Unable, the pushback would swing into UAL462 at E11V. To force it: PUSHF")]
    public void BarePush_ThatSwingsIntoTheParkedNeighbour_IsRefused(string stand, string parkedStand, string refusal)
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState parked = SfoGroundHarness.SpawnParked(ground, Parked, TypeAt(parkedStand), parkedStand);
        parked.Ground.ParkingSpot = parkedStand;
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, TypeAt(stand), stand);
        pusher.Ground.ParkingSpot = stand;

        CommandResult push = ground.Engine.SendCommand(Pusher, "PUSH");
        output.WriteLine($"{stand} ({pusher.AircraftType}) beside {parkedStand} ({parked.AircraftType}): PUSH {push.Success} \"{push.Message}\"");
        Assert.False(push.Success, push.Message);
        Assert.Equal(refusal, push.Message);
    }

    /// <summary>
    /// The type that really parks at a stand: D2 takes its neighbours' B737 and E6 a B39M (owner rulings); a lettered stand the
    /// table does not list takes its base stand's (E3T and E3K E3's, E10V E10's).
    /// </summary>
    private static string TypeAt(string stand) =>
        stand switch
        {
            "D2" => "B737",
            "E6" => "B39M",
            _ => RealStandTypes.MostCommon("KSFO", stand)
                ?? RealStandTypes.MostCommon("KSFO", stand.TrimEnd('T', 'K', 'V'))
                ?? throw new InvalidOperationException($"no stand type for {stand}"),
        };

    /// <summary>How far the aircraft rolls along its taxi before it has gone more than 300 ft or the hang guard ends it, feet.</summary>
    private static double TaxiedFt(SfoGround ground, AircraftState pusher)
    {
        double movedFt = 0.0;
        LatLon last = pusher.Position;
        SfoGroundHarness.TickUntil(
            ground.Engine,
            () =>
            {
                movedFt += GeoMath.DistanceNm(last, pusher.Position) * GeoMath.FeetPerNm;
                last = pusher.Position;
                return movedFt > TaxiesOutFt;
            },
            TaxiBudgetSeconds,
            null
        );
        return movedFt;
    }
}
