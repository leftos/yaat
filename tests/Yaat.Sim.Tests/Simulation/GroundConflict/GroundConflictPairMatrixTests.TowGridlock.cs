using System.Globalization;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundConflict;

/// <summary>A taxier entering a turn beside a tow whose run comes past it: one of the two always goes.</summary>
public partial class GroundConflictPairMatrixTests
{
    /// <summary>How long the pair has for one to go past the other, seconds.</summary>
    private const int GoPastSeconds = 300;

    /// <summary>
    /// An A332 rolling down OAK's T, just short of its turn onto U, when a CRJ7 is pushed off stand 17 onto TC: standing in its turn
    /// it would leave the tow too little room, so one of them goes on past the other, and the two never touch.
    /// </summary>
    [Fact]
    public void PushTaxier_TaxierTurningBesideTheTowsRun_OneGoesPastTheOther()
    {
        if (StageOakTow() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState tow) = staged;
        SimulationEngine engine = ground.Engine;
        GroundNode stand = ground.Layout.FindParkingByName("17")!;
        AircraftState taxier = SfoGroundHarness.SpawnAt(ground, "ARR", "A332", (stand, new TrueHeading(126.9)), new HoldingInPositionPhase());
        taxier.Position = new LatLon(37.7091091, -122.2163650);
        Send(engine, "ARR", "TAXI T U W");
        taxier.IndicatedAirspeed = 12.6;
        Send(engine, "PSH", "PUSH TC");

        double leastFt = double.MaxValue;
        int? wentAt = null;
        for (int second = 1; (second <= GoPastSeconds) && (wentAt is null); second++)
        {
            engine.TickOneSecond();
            leastFt = Math.Min(leastFt, GroundOutline.ClearanceBetween(tow, false, taxier));
            bool taxierPast = taxier.Ground.AssignedTaxiRoute?.CurrentSegment?.TaxiwayName == "W";
            wentAt = (taxierPast || (tow.Phases?.CurrentPhase is HoldingAfterPushbackPhase)) ? second : null;
            if ((second <= 40) || (second % 20 == 0))
            {
                _output.WriteLine(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{second}: ARR {taxier.GroundSpeed:F1} kt hdg {taxier.TrueHeading.Degrees:F1} limit {taxier.Ground.SpeedLimit:F2}"
                            + $", PSH {tow.GroundSpeed:F1} kt limit {tow.Ground.SpeedLimit:F2}, {leastFt:F1} ft"
                    )
                );
            }
        }

        _output.WriteLine(FormattableString.Invariant($"past at {wentAt} s, closest {leastFt:F1} ft"));
        Assert.True(wentAt is not null, "both stand still: neither the taxier nor the tow went past the other");
        Assert.True(leastFt > 0.0, "the tow and the taxier touched");
    }

    /// <summary>
    /// A B738 nosed at the run of a CRJ7 pushed off OAK's stand 17, standing 1 ft or 3 ft over the pair's floor from that run.
    /// With 1 ft it is given no hold: the run is simulated again as the tow moves, and the taxier could end up inside the
    /// floor. With 3 ft it is held, and over 300 detector passes it stays outside the floor.
    /// </summary>
    [Theory]
    [InlineData(1.0, false)]
    [InlineData(3.0, true)]
    public void PushTaxier_HoldPointBesideTheTowsRun_GivenOnlyWithRoomToSpare(double overFloorFt, bool given)
    {
        if (StageOakTow() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState tow) = staged;
        Send(ground.Engine, "PSH", "PUSH TC");
        for (int second = 0; second < 5; second++)
        {
            ground.Engine.TickOneSecond();
        }

        var besideRun = new LatLon(37.7096193, -122.2160673);
        const double noseDeg = 216.6;
        double nearFt = 0.0;
        double farFt = 400.0;
        for (int halving = 0; halving < 40; halving++)
        {
            double middleFt = (nearFt + farFt) / 2.0;
            var pose = new PushbackPose(Project(besideRun, noseDeg + 180.0, middleFt), noseDeg);
            (nearFt, farFt) = (RoomOverFloorFt(tow, pose) < overFloorFt) ? (middleFt, farFt) : (nearFt, middleFt);
        }

        LatLon at = Project(besideRun, noseDeg + 180.0, farFt);
        AircraftState taxier = RoutedTaxierTo(at, noseDeg, RouteNodeToward(ground.Layout, at, noseDeg), "B738");
        taxier.IndicatedAirspeed = 0.0;
        taxier.Ground.Layout = ground.Layout;
        ground.Engine.World.AddAircraft(taxier);
        var stand = new PushbackPose(at, noseDeg);
        double startFt = RoomOverFloorFt(tow, stand);
        ground.Engine.TickOneSecond();
        _output.WriteLine(FormattableString.Invariant($"stands {startFt:F2} ft over the floor, limit {taxier.Ground.SpeedLimit:F2}"));
        Assert.Equal(given, taxier.Ground.TaxierHeldFor.Contains("PSH"));
        if (!given)
        {
            Assert.Null(taxier.Ground.SpeedLimit);
            return;
        }

        double leastFt = double.MaxValue;
        double standLeastFt = startFt;
        for (int second = 0; (second < 75) && (tow.Phases?.CurrentPhase is PushbackPhase); second++)
        {
            ground.Engine.TickOneSecond();
            standLeastFt = Math.Min(standLeastFt, RoomOverFloorFt(tow, stand));
            if (taxier.Ground.TaxierHeldFor.Contains("PSH"))
            {
                leastFt = Math.Min(leastFt, RoomOverFloorFt(tow, new PushbackPose(taxier.Position, taxier.TrueHeading.Degrees)));
            }
        }

        _output.WriteLine(FormattableString.Invariant($"least {leastFt:F2} ft over the floor; the run came {startFt - standLeastFt:F2} ft nearer"));
        Assert.InRange(leastFt, 0.0, overFloorFt);
        Assert.True(startFt - standLeastFt < GroundConflictDetector.NewHoldMarginFt, "the run moved by more than the margin");
    }

    /// <summary>How much more than the pair's floor the tow's remaining run leaves an aircraft of type B738 at a pose, feet.</summary>
    private static double RoomOverFloorFt(AircraftState tow, PushbackPose pose)
    {
        RemainingSweep run = GroundConflictDetector.TowSweep(tow) ?? throw new InvalidOperationException("the tow has no run");
        var towFootprint = AircraftFootprint.FromType(tow.AircraftType);
        var standing = AircraftFootprint.FromType("B738");
        IEnumerable<PushbackPose> poses = (run.Path.Count > 0) ? run.Path.Select(sample => sample.Pose) : run.Poses;
        double closestFt = poses.Min(p => GroundOutline.ClearanceBetween(p, towFootprint, run.TowedNoseFirst, pose, standing));
        return closestFt - GroundOutlineSweep.FloorFt(double.MaxValue, GroundOutlineSweep.WingtipBufferFt);
    }

    /// <summary>A CRJ7 parked on OAK's stand 17 in an engine of its own; null when OAK's layout is missing.</summary>
    private static (SfoGround Ground, AircraftState Tow)? StageOakTow()
    {
        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout("OAK") is not { } layout)
        {
            return null;
        }

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-tow-gridlock",
                ScenarioName = "Tow gridlock",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
            },
        };
        var ground = new SfoGround(engine, layout);
        GroundNode stand = layout.FindParkingByName("17") ?? throw new InvalidOperationException("OAK has no stand 17");
        return (ground, SfoGroundHarness.SpawnAt(ground, "PSH", "CRJ7", (stand, stand.TrueHeading!.Value), new AtParkingPhase()));
    }
}
