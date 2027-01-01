using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundConflict;

/// <summary>The nose a turn-about sweep predicts against the one the live aircraft flies.</summary>
public partial class RemainingSweepTests
{
    /// <summary>PushWaitsOnStandTests' third aircraft, forced off D4 and turning about past the aircraft held in the D alley.</summary>
    private const string ThirdCallsign = "UAL301";

    /// <summary>How long D2's pull waits on its stand before D4's forced push, seconds (PushWaitsOnStandTests' wait).</summary>
    private const int WaitOnStandTicks = 30;

    /// <summary>How far a turn-about sweep's slow-turn sample may turn from the nose flown at its distance along, degrees.</summary>
    private const double FlownNoseToleranceDeg = 1.0;

    /// <summary>How close to a slow turn's own speed the live aircraft rolls to count as playing it unbraked, knots.</summary>
    private const double TurnSpeedToleranceKts = 0.05;

    /// <summary>
    /// The turn about off D4 that PushWaitsOnStandTests' third aircraft flies past the aircraft held in the D alley
    /// (D3 pushed into the alley, D4 forced off its stand and cleared TAXI A, D2 waiting to pull to 5A): every slow-turn sample
    /// of its turn-about sweep carries the nose the live aircraft flies at the same distance along, within
    /// <see cref="FlownNoseToleranceDeg"/>. The live heading at a sample's distance is read between the two whole-second
    /// poses that bracket it while the navigator still plays the same slow turn at the turn's own speed, where the nose turns at
    /// a constant rate; where a detector limit brakes the live aircraft (a stop no sweep foresees) no sample is compared.
    /// </summary>
    [Fact]
    public void TurnAboutSweep_SlowTurnCarriesTheFlownNose()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState third = StageThirdTurningAbout(ground);
        (TaxiingPhase phase, TaxiRoute route) = TaxiOf(third);
        GroundNavigator navigator = phase.Navigator;
        output.WriteLine(Pieces(third));
        PathPrimitiveSlowTurn turn = navigator.CurrentSlowTurn ?? throw new InvalidOperationException($"{ThirdCallsign} has no slow turn");
        Assert.Null(navigator.TurnAboutBrake);
        double turnEndFt = turn.RadiusFt * (turn.SweepDeg - SweptSoFarDeg(turn, third.Position)) * Math.PI / 180.0;
        RemainingSweep sweep = GroundConflictDetector.TaxierTurnAboutSweep(third, phase, route);
        List<(PushbackPose Pose, double AlongFt)> turnSamples = [.. sweep.Path.Where(s => (s.AlongFt > 0.0) && (s.AlongFt <= turnEndFt))];
        Assert.NotEmpty(turnSamples);

        List<FlownPose> flown = FlyTheTurn(ground, third, turn);
        output.WriteLine(FormattableString.Invariant($"flew {flown[^1].AlongFt:F1} ft of its {turnEndFt:F1} ft turn; {Pieces(third)}"));

        foreach (FlownPose pose in flown)
        {
            output.WriteLine(
                FormattableString.Invariant(
                    $"flown {pose.AlongFt:F1} ft hdg {pose.HeadingDeg:F2} gs {pose.GroundSpeedKts:F2} limit {pose.SpeedLimitKts} for {pose.YieldsTo}"
                )
            );
        }

        double worstDeg = 0.0;
        int compared = 0;
        foreach ((PushbackPose pose, double alongFt) in turnSamples)
        {
            if (FlownNoseAt(flown, alongFt, turn.MaxSpeedKts) is not { } flownDeg)
            {
                continue;
            }

            compared++;
            double offDeg = GeoMath.SignedBearingDifference(flownDeg, pose.NoseTrueDeg);
            output.WriteLine(
                FormattableString.Invariant($"{alongFt, 7:F1} ft: sample {pose.NoseTrueDeg:F2}, flown {flownDeg:F2}, off {offDeg:+0.00;-0.00}")
            );
            worstDeg = Math.Abs(offDeg) > Math.Abs(worstDeg) ? offDeg : worstDeg;
        }

        Assert.True(compared > 0, "no slow-turn sample fell between two poses flown on the turn");
        Assert.True(
            Math.Abs(worstDeg) <= FlownNoseToleranceDeg,
            FormattableString.Invariant($"a slow-turn sample's nose is {worstDeg:+0.00;-0.00} deg off the flown nose ({compared} compared)")
        );
    }

    /// <summary>One whole-second pose of the live aircraft: how far it has rolled, its nose, and whether it still plays the turn.</summary>
    private sealed record FlownPose(
        double AlongFt,
        double HeadingDeg,
        bool OnTheTurn,
        double GroundSpeedKts,
        double? SpeedLimitKts,
        string? YieldsTo
    );

    /// <summary>
    /// PushWaitsOnStandTests' staging of its third aircraft: D2's B737 waits to pull to 5A while D3's B38M is pushed into the alley,
    /// D4's B38M is forced off its stand, comes to rest, and is cleared TAXI A, as is D3's; returns D4's aircraft.
    /// </summary>
    private static AircraftState StageThirdTurningAbout(SfoGround ground)
    {
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Tow, "B737", "D2");
        pusher.Ground.ParkingSpot = "D2";
        AircraftState holder = SfoGroundHarness.SpawnParked(ground, Taxier, "B38M", "D3");
        holder.Ground.ParkingSpot = "D3";
        SendOk(ground, Taxier, "PUSH");
        SfoGroundHarness.TickUntil(ground.Engine, () => holder.Phases?.CurrentPhase is HoldingAfterPushbackPhase, PushBudgetTicks, null);
        Assert.IsType<HoldingAfterPushbackPhase>(holder.Phases?.CurrentPhase);
        AircraftState third = SfoGroundHarness.SpawnParked(ground, ThirdCallsign, "B38M", "D4");
        third.Ground.ParkingSpot = "D4";
        SendOk(ground, Tow, "PUSH $5A");
        SfoGroundHarness.TickUntil(ground.Engine, () => false, WaitOnStandTicks, null);
        SendOk(ground, ThirdCallsign, "PUSHF");
        SfoGroundHarness.TickUntil(ground.Engine, () => third.Phases?.CurrentPhase is HoldingAfterPushbackPhase, PushBudgetTicks, null);
        Assert.IsType<HoldingAfterPushbackPhase>(third.Phases?.CurrentPhase);
        ground.Engine.TickOneSecond();
        SendOk(ground, ThirdCallsign, "TAXI A");
        SendOk(ground, Taxier, "TAXI A");
        return third;
    }

    /// <summary>Ticks the live aircraft through <paramref name="turn"/>, a pose each second from where it stands, until it leaves the turn.</summary>
    private static List<FlownPose> FlyTheTurn(SfoGround ground, AircraftState aircraft, PathPrimitiveSlowTurn turn)
    {
        List<FlownPose> flown =
        [
            new FlownPose(
                0.0,
                aircraft.TrueHeading.Degrees,
                OnTheTurn: true,
                aircraft.GroundSpeed,
                aircraft.Ground.SpeedLimit,
                aircraft.Ground.AutoYieldTarget
            ),
        ];
        LatLon last = aircraft.Position;
        for (int t = 0; (t < TurnTicks) && flown[^1].OnTheTurn; t++)
        {
            ground.Engine.TickOneSecond();
            double alongFt = flown[^1].AlongFt + (GeoMath.DistanceNm(last, aircraft.Position) * GeoMath.FeetPerNm);
            last = aircraft.Position;
            bool onTurn = turn.Equals(NavigatorOf(aircraft)?.CurrentSlowTurn);
            flown.Add(
                new FlownPose(
                    alongFt,
                    aircraft.TrueHeading.Degrees,
                    onTurn,
                    aircraft.GroundSpeed,
                    aircraft.Ground.SpeedLimit,
                    aircraft.Ground.AutoYieldTarget
                )
            );
        }

        return flown;
    }

    /// <summary>
    /// The live nose at <paramref name="alongFt"/>, read linearly between the two flown poses that bracket it, both on the turn
    /// and both rolling at the turn's own speed <paramref name="turnKts"/> (where no detector limit has braked the live aircraft,
    /// which no sweep foresees); null where no such pair brackets it.
    /// </summary>
    private static double? FlownNoseAt(List<FlownPose> flown, double alongFt, double turnKts)
    {
        for (int i = 1; i < flown.Count; i++)
        {
            (FlownPose before, FlownPose after) = (flown[i - 1], flown[i]);
            if (RollsTheTurn(before, turnKts) && RollsTheTurn(after, turnKts) && (alongFt >= before.AlongFt) && (alongFt <= after.AlongFt))
            {
                double fraction = (alongFt - before.AlongFt) / (after.AlongFt - before.AlongFt);
                return before.HeadingDeg + (GeoMath.SignedBearingDifference(before.HeadingDeg, after.HeadingDeg) * fraction);
            }
        }

        return null;
    }

    /// <summary>Whether the live aircraft at <paramref name="pose"/> plays the turn at its own speed, <paramref name="turnKts"/>.</summary>
    private static bool RollsTheTurn(FlownPose pose, double turnKts) =>
        pose.OnTheTurn && (Math.Abs(pose.GroundSpeedKts - turnKts) <= TurnSpeedToleranceKts);
}
