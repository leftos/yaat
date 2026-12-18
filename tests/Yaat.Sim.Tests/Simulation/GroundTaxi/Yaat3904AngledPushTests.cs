using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3904: a bare PUSH that every existing candidate refuses tries a push angled from the stand, 2° to 8° away from the
/// neighbour the straight back passes closest. SFO D2 (B737, owner ruling) between D1 and D3 (each its usual B38M) is the
/// real case: the straight back passes D3 under the tight floor and the faced stop swings into D1.
/// </summary>
public class Yaat3904AngledPushTests(ITestOutputHelper output)
{
    private const string Pusher = "UAL300";
    private const string AtD1 = "UAL461";
    private const string AtD3 = "UAL462";

    /// <summary>Well past the longest push off D2.</summary>
    private const int PushBudgetSeconds = 600;

    /// <summary>
    /// The floor this push is accepted at, feet: the tight pass's buffer less the slack the outline clearance is measured
    /// with, as the conflict detector holds a tight pass to it.
    /// </summary>
    private const double TightFloorFt = TugMovePlanner.TightPassBufferFt - GroundOutlineSweep.OutlineClearanceSlackFt;

    /// <summary>How far the flown end's nose may lie off the plan's angled push, degrees.</summary>
    private const double EndNoseToleranceDeg = 0.5;

    /// <summary>
    /// A bare PUSH off D2 with D1 and D3 both occupied: every angle keeps the floor, but from every angled end the turn the
    /// navigator flies toward the usual taxi out comes inside D3's floor, so the push is angled at the smallest, 2° away from
    /// D3, and the answer says the taxi out is blocked by D3. It is flown to its end never under the tight floor from either,
    /// ending on the planned angled heading.
    /// </summary>
    [Fact]
    public void BarePush_D2BetweenD1AndD3_EveryAngleBlocksTheTaxiOut_IsAngledAtTheSmallestAndSaysSo()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState d1 = Park(ground, AtD1, "D1");
        AircraftState d3 = Park(ground, AtD3, "D3");
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, "B737", "D2");
        pusher.Ground.ParkingSpot = "D2";

        TrueHeading startHeading = pusher.TrueHeading;
        TugPlan plan = Assert.IsType<TugPlan>(
            TugMovePlanner.Plan(ground.Layout, BarePushRequest(ground, pusher, d1, d3), out string refusal),
            exactMatch: true
        );
        double plannedTurnDeg = Assert.IsType<double>(plan.AngledPushDeg, exactMatch: true);
        output.WriteLine($"planned nose turn {plannedTurnDeg:F1}° ({refusal})");
        Assert.InRange(plannedTurnDeg, SmallestAngleDeg - EndNoseToleranceDeg, SmallestAngleDeg + EndNoseToleranceDeg);
        Assert.Contains(plan.Warnings, w => (w is TugTaxiOutBlockedWarning blocked) && (blocked.Aircraft == "UAL462 at D3"));
        CommandResult push = ground.Engine.SendCommand(Pusher, "PUSH");
        output.WriteLine($"PUSH {push.Success} \"{push.Message}\"");
        Assert.True(push.Success, push.Message);
        Assert.Equal(ExpectedAnswer, push.Message);

        double closestD1Ft = double.MaxValue;
        double closestD3Ft = double.MaxValue;
        SfoGroundHarness.TickUntil(
            ground.Engine,
            () =>
            {
                closestD1Ft = Math.Min(closestD1Ft, GroundOutline.ClearanceBetween(pusher, false, d1));
                closestD3Ft = Math.Min(closestD3Ft, GroundOutline.ClearanceBetween(pusher, false, d3));
                return pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase;
            },
            PushBudgetSeconds,
            null
        );
        output.WriteLine($"closest to D1 {closestD1Ft:F1} ft, to D3 {closestD3Ft:F1} ft");
        Assert.IsType<HoldingAfterPushbackPhase>(pusher.Phases?.CurrentPhase);
        Assert.True(closestD1Ft >= TightFloorFt, $"passed D1 at {closestD1Ft:F1} ft");
        Assert.True(closestD3Ft >= TightFloorFt, $"passed D3 at {closestD3Ft:F1} ft");

        double turnedDeg = startHeading.SignedAngleTo(pusher.TrueHeading);
        output.WriteLine($"nose turned {turnedDeg:F1}° from the stand");
        Assert.InRange(turnedDeg, plannedTurnDeg - EndNoseToleranceDeg, plannedTurnDeg + EndNoseToleranceDeg);
    }

    /// <summary>
    /// A bare PUSH off E9 (B738) beside the overlapping variant E11V (B39M), both their stands' real types, is refused: the
    /// parked wings are 1.7 ft apart, and the straight back and every angled push up to 8° swing E9's wing through E11V's,
    /// the 4° turn included (in contact from 0.33 ft to 2.89 ft along, in the turn).
    /// </summary>
    [Fact]
    public void BarePushOffE9BesideE11V_EveryAngleSwingsIntoItsWing_IsRefused()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState parked = Park(ground, AtD3, "E11V");
        AircraftState pusher = Park(ground, Pusher, "E9");
        CommandResult push = ground.Engine.SendCommand(Pusher, "PUSH");
        output.WriteLine($"E9 ({pusher.AircraftType}) beside E11V ({parked.AircraftType}): PUSH {push.Success} \"{push.Message}\"");
        Assert.False(push.Success, push.Message);
        Assert.Equal("Unable, the pushback would swing into UAL462 at E11V. To force it: PUSHF", push.Message);
    }

    /// <summary>
    /// An angled push reads back its angle and the way the tail swings seen from the cockpit, the spoken text spelling the
    /// degrees: a 6° nose turn clockwise swings the tail left.
    /// </summary>
    [Fact]
    public void AngledBack_ReadsTheAngleAndTheTailSide()
    {
        PushWords words = PushReadbackPhrases.AngledBack(6.0);
        Assert.Equal("push back angled 6° left", words.Terminal);
        Assert.Equal("push back angled six degrees left", words.Tts);
    }

    /// <summary>
    /// The answer the rule yields for the D2 row: angled at the smallest angle, 2°, the nose turned right so the tail swings
    /// left, away from D3, passing both neighbours close, with the taxi out blocked by D3, the note on D1 last.
    /// </summary>
    private const string ExpectedAnswer =
        "Push back angled 2° left (nose northwest) (passes close to UAL462 at D3) (taxi out blocked by UAL462 at D3) (passes close to UAL461 at D1)";

    /// <summary>The smallest angle an angled push is tried at, degrees, positive clockwise: the D2 row's nose turn.</summary>
    private const double SmallestAngleDeg = 2.0;

    /// <summary>The handler's request for a bare PUSH off the pusher's stand, judged against the aircraft parked about it.</summary>
    private static TugRequest BarePushRequest(SfoGround ground, AircraftState pusher, params AircraftState[] others)
    {
        var subject = NeighbourCandidate.From(pusher);
        List<NeighbourCandidate> about = [.. others.Select(NeighbourCandidate.From)];
        return new TugRequest
        {
            Start = new PushbackPose(pusher.Position, pusher.TrueHeading.Degrees),
            StartsAtStand = true,
            StandName = pusher.Ground.ParkingSpot,
            Footprint = AircraftFootprint.FromType(pusher.AircraftType),
            MovementArea = MovementAreaClassification.For(ground.Layout),
            Goals = [TugGoal.Clear()],
            ParkedNeighbours = TugParkedNeighbours.Build(subject, about),
            DistantNeighbours = TugParkedNeighbours.BuildDistant(subject, about),
            FinalFacingTrueDeg = null,
            PreviousKind = null,
            Forced = false,
        };
    }

    /// <summary>
    /// Parks an aircraft of the type that really parks at a stand, a lettered stand the table does not list taking its base
    /// stand's (E11V E11's).
    /// </summary>
    private static AircraftState Park(SfoGround ground, string callsign, string stand)
    {
        string type =
            RealStandTypes.MostCommon("KSFO", stand)
            ?? RealStandTypes.MostCommon("KSFO", stand.TrimEnd('V'))
            ?? throw new InvalidOperationException($"no stand type for {stand}");
        AircraftState parked = SfoGroundHarness.SpawnParked(ground, callsign, type, stand);
        parked.Ground.ParkingSpot = stand;
        return parked;
    }
}
