using System.Globalization;
using Xunit;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>A third aircraft forced into the path of the waiting push, which turns about beside the one the push waits for.</summary>
public partial class PushWaitsOnStandTests
{
    /// <summary>How long UAL301's playback is watched sub-tick by sub-tick after the two TAXI A, seconds.</summary>
    private const int HeldPlaybackSeconds = 30;

    /// <summary>How long UAL300 must stay held after it is first stopped for UAL301, seconds.</summary>
    private const int YielderHeldSeconds = 40;

    /// <summary>How long the two cleared TAXI A beside the waiting push are watched for a standoff, seconds.</summary>
    private const int NoStandoffSeconds = 60;

    /// <summary>
    /// A forced push stops in the path mid-wait, then it and the taxier the push waits for are both cleared TAXI A: the one held
    /// stays held while the other turns about clear, so for 60 s no wait-cycle line is said and their outlines never come under
    /// the contact slack, and the push still finishes.
    /// </summary>
    [Fact]
    public void ThirdAircraftStopsInThePathMidWait_TheYielderHoldsWhileTheOtherTurnsAboutClear()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState holder) = Stage(ground);
        PushIntoTheAlley(ground, holder);
        AircraftState third = SfoGroundHarness.SpawnParked(ground, Third, TypeFor("D4"), "D4");
        third.Ground.ParkingSpot = "D4";
        var watch = new GapWatch(pusher, holder, third);
        Send(ground, Pusher, Push);
        Tick(ground, WaitSeconds, watch);
        AssertWaitsOnStand(pusher, watch.Start, Stand, Other);

        // A forced push, which does not wait for the aircraft in the alley, stops in the path mid-wait.
        Send(ground, Third, "PUSHF");
        TickUntil(ground, () => third.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(third.Phases?.CurrentPhase);
        Tick(ground, 1, watch);
        AssertWaitsOnStand(pusher, watch.Start, Stand, Other);
        Assert.Equal([Other, Third], pusher.Ground.TowWaitsFor.Order(StringComparer.Ordinal));

        Send(ground, Third, "TAXI A");
        Send(ground, Other, "TAXI A");
        for (int second = 1; second <= NoStandoffSeconds; second++)
        {
            ground.Engine.TickOneSecond();
            watch.Sample();
            Assert.False(
                StandoffBreak.IsAnnounced(ground.Engine, Other, Third),
                $"amber wait-cycle line for {Other}/{Third} {second} s after the TAXI A"
            );
            double clearanceFt = StandoffBreak.ClearanceFt(ground.Engine, Other, Third);
            Assert.True(
                clearanceFt >= GroundOutlineSweep.OutlineClearanceSlackFt,
                FormattableString.Invariant($"{Third} came {clearanceFt:F3} ft from {Other} {second} s after the TAXI A, under the contact slack")
            );
        }

        FlyToTheEnd(ground, pusher, new GapWatch(pusher, holder));
    }

    [Fact]
    public void ThirdAircraftTurningAboutBesideAHeldTaxier_NeverComesUnderTheContactFloor()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState third, AircraftState holder) = StageThirdTurningAboutBesideAHeldTaxier(ground);
        double closestFt = double.MaxValue;
        for (int t = 0; t < 30; t++)
        {
            ground.Engine.TickOneSecond();
            closestFt = Math.Min(closestFt, GroundOutline.ClearanceBetween(third, aTowedNoseFirst: false, holder));
        }

        Assert.True(
            closestFt >= GroundOutlineSweep.OutlineClearanceSlackFt,
            FormattableString.Invariant($"UAL301 came {closestFt:F3} ft from UAL300, under the contact floor")
        );
    }

    /// <summary>
    /// The same three aircraft stepped one physics sub-tick at a time for 30 s after the two TAXI A: UAL301 never moves back along
    /// the heading it had, and a pass that holds it while it plays a slow turn neither turns its nose nor moves it.
    /// </summary>
    [Fact]
    public void ThirdAircraftTurningAboutBesideAHeldTaxier_NeitherTurnsWhileHeldNorRollsBack()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState third, _) = StageThirdTurningAboutBesideAHeldTaxier(ground);
        var watch = new HeldArcWatch(third, HeldArcWatch.PlaysSlowTurn);
        int sub = 0;
        SubTickDriver.TickSubTicksUntil(
            ground.Engine,
            Third,
            _ => false,
            HeldPlaybackSeconds,
            _ => watch.Sample(FormattableString.Invariant($"t={++sub / (double)SimulationEngine.PhysicsSubTickRate:F2}"))
        );
        Assert.True(watch.HeldArcPasses > 0, $"test setup: {Third} was never held on its slow turn");
    }

    /// <summary>
    /// The same three aircraft stepped one physics sub-tick at a time, watched for 40 s from the first pass that stops UAL300 for
    /// UAL301: on every pass where UAL301's nose, the winner's, points less than 90° off the bearing to UAL300, the pair still
    /// converges and UAL300 stays stopped; on every pass their outlines stay at least the contact slack apart.
    /// </summary>
    [Fact]
    public void TheYielderUAL300_IsHeldOnEveryPassWhileThePairStillConverges()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState third, AircraftState holder) = StageThirdTurningAboutBesideAHeldTaxier(ground);
        int sub = 0;
        int? firstHeldSub = null;
        int heldSubTicks = YielderHeldSeconds * SimulationEngine.PhysicsSubTickRate;
        SubTickDriver.TickSubTicksUntil(
            ground.Engine,
            Other,
            _ => (firstHeldSub is { } first) && (sub >= first + heldSubTicks),
            BudgetSeconds,
            ac =>
            {
                sub++;
                bool stoppedForThird = (ac.Ground.SpeedLimit is <= 0.0) && (ac.Ground.WaitBlockersLastPass?.Contains(Third) == true);
                firstHeldSub ??= stoppedForThird ? sub : null;
                if (firstHeldSub is null)
                {
                    return;
                }

                string at = FormattableString.Invariant($"t={sub / (double)SimulationEngine.PhysicsSubTickRate:F2}");
                Assert.True(
                    !NoseToward(third, ac) || (ac.Ground.SpeedLimit is <= 0.0),
                    $"{Other} was let go at {at} while the pair still converges, "
                        + FormattableString.Invariant($"first held at t={firstHeldSub / (double)SimulationEngine.PhysicsSubTickRate:F2}; ")
                        + PairState(ac, third)
                );
                double clearanceFt = GroundOutline.ClearanceBetween(third, aTowedNoseFirst: false, ac);
                Assert.True(
                    clearanceFt >= GroundOutlineSweep.OutlineClearanceSlackFt,
                    FormattableString.Invariant($"{Third} came {clearanceFt:F3} ft from {Other} at {at}, under the contact floor")
                );
            }
        );
        Assert.True(firstHeldSub is not null, $"test setup: {Other} was never stopped for {Third}");
        Assert.True(sub >= firstHeldSub + heldSubTicks, $"{holder.Callsign} was watched for less than {YielderHeldSeconds} s after its first hold");
    }

    /// <summary>Whether <paramref name="ac"/>'s nose points less than 90° off the bearing to <paramref name="other"/>.</summary>
    private static bool NoseToward(AircraftState ac, AircraftState other) =>
        Math.Abs(GeoMath.SignedBearingDifference(ac.TrueHeading.Degrees, GeoMath.BearingTo(ac.Position, other.Position))) < 90.0;

    /// <summary>
    /// Both aircraft's limit, yield target and last-pass blockers, their centre distance and how far each nose points off the other.
    /// </summary>
    private static string PairState(AircraftState a, AircraftState b)
    {
        double distFt = GeoMath.DistanceNm(a.Position, b.Position) * GeoMath.FeetPerNm;
        return FormattableString.Invariant($"{Side(a, b)}; {Side(b, a)}; centres {distFt:F1} ft apart");

        static string Side(AircraftState ac, AircraftState other)
        {
            double offDeg = GeoMath.SignedBearingDifference(ac.TrueHeading.Degrees, GeoMath.BearingTo(ac.Position, other.Position));
            string blockers = string.Join(",", ac.Ground.WaitBlockersLastPass ?? []);
            string limit = ac.Ground.SpeedLimit?.ToString("F1", CultureInfo.InvariantCulture) ?? "none";
            string phase = ac.Phases?.CurrentPhase?.Name ?? "-";
            return FormattableString.Invariant($"{ac.Callsign} limit={limit} gs={ac.GroundSpeed:F2} hdg={ac.TrueHeading.Degrees:F1} off={offDeg:F2} ")
                + FormattableString.Invariant($"yield={ac.Ground.AutoYieldTarget ?? "-"} blockers=[{blockers}] phase={phase}");
        }
    }

    /// <summary>
    /// UAL300 pushed into the D alley and held there, the push off D2 waiting on its stand, and UAL301 pushed off D4 and held after
    /// its push; then UAL301 and UAL300 are both cleared TAXI A, UAL301 turning about beside the held UAL300.
    /// </summary>
    private (AircraftState Third, AircraftState Holder) StageThirdTurningAboutBesideAHeldTaxier(SfoGround ground)
    {
        (AircraftState pusher, AircraftState holder) = Stage(ground);
        PushIntoTheAlley(ground, holder);
        AircraftState third = SfoGroundHarness.SpawnParked(ground, Third, TypeFor("D4"), "D4");
        third.Ground.ParkingSpot = "D4";
        Send(ground, Pusher, Push);
        Tick(ground, WaitSeconds, new GapWatch(pusher));
        Send(ground, Third, "PUSHF");
        TickUntil(ground, () => third.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        ground.Engine.TickOneSecond();
        Send(ground, Third, "TAXI A");
        Send(ground, Other, "TAXI A");
        return (third, holder);
    }
}
