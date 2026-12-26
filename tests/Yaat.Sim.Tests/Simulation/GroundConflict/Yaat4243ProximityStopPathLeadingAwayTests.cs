using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundConflict;

/// <summary>
/// YAAT-4243: staged on SFO as recorded (S1-SFO-3): DAL935 (A321) on node 29 of B, nose toward node 1388; SKW305 (E75L) held
/// 85 degrees off DAL935's nose, its nose 10 degrees left of DAL935's, outlines 10 ft apart, inside the pair's 24.5 ft floor.
/// </summary>
public sealed class Yaat4243ProximityStopPathLeadingAwayTests(ITestOutputHelper output, SfoGiveWayPrefixFixture prefix)
    : IClassFixture<SfoGiveWayPrefixFixture>
{
    private const string MoverCallsign = "DAL935";
    private const string HeldCallsign = "SKW305";
    private const int StartNodeId = 29;
    private const int AwayNodeId = 1388;
    private const int TurnNodeId = 1388;
    private const int TurnJunctionNodeId = 135;
    private const int TurnEndNodeId = 1389;
    private const double HeldOffNoseDeg = 85.0;
    private const double HeldNoseOffDeg = -10.0;
    private const double StagedClearanceFt = 10.0;
    private const double ContactClearanceFt = 0.25;
    private const double OutsideFloorClearanceFt = 25.5;
    private const double SwingBearingOffNoseDeg = 60.0;
    private const double SwingHeldNoseOffDeg = 10.0;
    private const double AlongsideBearingOffNoseDeg = -89.5;
    private const double AlongsideHeldNoseOffDeg = 2.0;
    private const double AlongsideClearanceFt = 14.5;
    private const double HeldMovedFt = 3.0;
    private const double ClearRadiusFt = 2500.0;
    private const int WatchSeconds = 20;
    private const double TaxiedOutFt = 50.0;

    [Fact]
    public void TaxierInsideAHeldAircraftsFloor_WhosePathOnlyOpensTheGap_TaxisAway()
    {
        if ((prefix.NewUnbrokenEngine() is not { } engine) || (prefix.Layout is not { } layout))
        {
            return;
        }

        (AircraftState mover, AircraftState held) = Stage(engine, layout, OriginalStaging(StagedClearanceFt));
        double startFt = GroundOutline.ClearanceBetween(mover, aTowedNoseFirst: false, held);
        double floorFt = PairFloorFt(mover, held);
        Assert.True(startFt < floorFt, $"test setup: the pair should start inside its {floorFt:F1} ft floor, not {startFt:F3} ft apart");
        Assert.True(held.Ground.IsImmobile, "test setup: SKW305 should be held");

        (double movedFt, double minFt) = Watch(engine, mover, held, startFt);
        Assert.True(
            movedFt >= TaxiedOutFt,
            string.Create(
                CultureInfo.InvariantCulture,
                $"DAL935 moved {movedFt:F1} ft in {WatchSeconds} s "
                    + $"(limit {mover.Ground.SpeedLimit?.ToString("F1", CultureInfo.InvariantCulture) ?? "none"}, "
                    + $"yielding to {mover.Ground.AutoYieldTarget ?? "none"}): "
                    + $"held though its path along B only opens the {startFt:F3} ft gap"
            )
        );
        Assert.True(
            minFt >= startFt - GroundOutlineSweep.OutlineClearanceSlackFt,
            string.Create(CultureInfo.InvariantCulture, $"DAL935 came to {minFt:F3} ft of SKW305, closer than the {startFt:F3} ft it started at")
        );
    }

    /// <summary>
    /// YAAT-4243: the taxier's first turn swings a wing and tail toward the held aircraft, so its swept outline dips under the
    /// anchored floor and it stays held at its start.
    /// </summary>
    [Fact]
    public void TaxierInsideAHeldAircraftsFloor_WhoseFirstTurnSwingsIntoIt_StaysHeld()
    {
        if ((prefix.NewUnbrokenEngine() is not { } engine) || (prefix.Layout is not { } layout))
        {
            return;
        }

        Staging staging = TurnStaging(SwingBearingOffNoseDeg, SwingHeldNoseOffDeg, StagedClearanceFt);
        (AircraftState mover, AircraftState held) = Stage(engine, layout, staging);
        double startFt = GroundOutline.ClearanceBetween(mover, aTowedNoseFirst: false, held);
        Assert.True(startFt < PairFloorFt(mover, held), $"test setup: the pair should start inside its floor, not {startFt:F3} ft apart");
        Assert.True(held.Ground.IsImmobile, "test setup: SKW305 should be held");

        (double movedFt, double minFt) = Watch(engine, mover, held, startFt);
        Assert.True(movedFt < HeldMovedFt, $"DAL935 moved {movedFt:F1} ft though its first turn swings into SKW305: least {minFt:F3} ft");
        Assert.Equal(HeldCallsign, mover.Ground.AutoYieldTarget);
    }

    /// <summary>
    /// YAAT-4243: a pair already in contact (outlines under <see cref="GroundOutlineSweep.OutlineClearanceSlackFt"/> apart) stays
    /// held: the anchored floor never drops below the slack, so contact is never released.
    /// </summary>
    [Fact]
    public void TaxierInsideFloor_InContact_StaysHeld()
    {
        if ((prefix.NewUnbrokenEngine() is not { } engine) || (prefix.Layout is not { } layout))
        {
            return;
        }

        (AircraftState mover, AircraftState held) = Stage(engine, layout, OriginalStaging(ContactClearanceFt));
        double startFt = GroundOutline.ClearanceBetween(mover, aTowedNoseFirst: false, held);
        Assert.True(startFt < GroundOutlineSweep.OutlineClearanceSlackFt, $"test setup: the pair should start in contact, not {startFt:F3} ft apart");
        Assert.True(held.Ground.IsImmobile, "test setup: SKW305 should be held");

        (double movedFt, double minFt) = Watch(engine, mover, held, startFt);
        Assert.True(movedFt < HeldMovedFt, $"DAL935 moved {movedFt:F1} ft from contact with SKW305: least {minFt:F3} ft");
        Assert.Equal(HeldCallsign, mover.Ground.AutoYieldTarget);
    }

    /// <summary>
    /// YAAT-4243: the inside-floor release never applies to a pair that starts outside the pair's floor; today's closing rules
    /// hold it at its stop ring and the taxier stays held.
    /// </summary>
    [Fact]
    public void PairStartingOutsideTheFloor_KeepsTodaysRules()
    {
        if ((prefix.NewUnbrokenEngine() is not { } engine) || (prefix.Layout is not { } layout))
        {
            return;
        }

        (AircraftState mover, AircraftState held) = Stage(engine, layout, OriginalStaging(OutsideFloorClearanceFt));
        double startFt = GroundOutline.ClearanceBetween(mover, aTowedNoseFirst: false, held);
        Assert.True(startFt > PairFloorFt(mover, held), $"test setup: the pair should start outside its floor, not {startFt:F3} ft apart");
        Assert.True(held.Ground.IsImmobile, "test setup: SKW305 should be held");

        (double movedFt, double minFt) = Watch(engine, mover, held, startFt);
        Assert.True(movedFt < HeldMovedFt, $"DAL935 moved {movedFt:F1} ft outside the floor: least {minFt:F3} ft");
        Assert.Equal(HeldCallsign, mover.Ground.AutoYieldTarget);
    }

    /// <summary>
    /// YAAT-4243: a path that runs alongside the held aircraft without leaving the pair's floor within one mover length or
    /// wingspan stays held (the owner ruling): the turn arc keeps it 14-16 ft off for its whole 118 ft route.
    /// </summary>
    [Fact]
    public void TaxierInsideFloor_WhosePathRunsAlongsideWithoutLeavingTheFloor_StaysHeld()
    {
        if ((prefix.NewUnbrokenEngine() is not { } engine) || (prefix.Layout is not { } layout))
        {
            return;
        }

        Staging staging = TurnStaging(AlongsideBearingOffNoseDeg, AlongsideHeldNoseOffDeg, AlongsideClearanceFt);
        (AircraftState mover, AircraftState held) = Stage(engine, layout, staging);
        double startFt = GroundOutline.ClearanceBetween(mover, aTowedNoseFirst: false, held);
        Assert.True(startFt < PairFloorFt(mover, held), $"test setup: the pair should start inside its floor, not {startFt:F3} ft apart");
        Assert.True(held.Ground.IsImmobile, "test setup: SKW305 should be held");

        (double movedFt, double minFt) = Watch(engine, mover, held, startFt);
        Assert.True(movedFt < HeldMovedFt, $"DAL935 moved {movedFt:F1} ft alongside SKW305: least {minFt:F3} ft");
        Assert.Equal(HeldCallsign, mover.Ground.AutoYieldTarget);
    }

    private static Staging OriginalStaging(double clearanceFt) =>
        new(StartNodeId, AwayNodeId, HeldOffNoseDeg, HeldNoseOffDeg, clearanceFt, "TAXI B K", AwayNodeId);

    private static Staging TurnStaging(double bearingOffNoseDeg, double heldNoseOffDeg, double clearanceFt) =>
        new(TurnNodeId, TurnJunctionNodeId, bearingOffNoseDeg, heldNoseOffDeg, clearanceFt, "TAXI K #1389", TurnEndNodeId);

    private static (AircraftState Mover, AircraftState Held) Stage(SimulationEngine engine, AirportGroundLayout layout, Staging staging)
    {
        GroundNode node = layout.Nodes[staging.StartNodeId];
        AircraftState mover = Assert.IsType<AircraftState>(engine.FindAircraft(MoverCallsign));
        AircraftState held = Assert.IsType<AircraftState>(engine.FindAircraft(HeldCallsign));
        DeleteNearbyTraffic(engine, node, mover, held);

        double headingDeg = GeoMath.BearingTo(node.Position, layout.Nodes[staging.TowardNodeId].Position);
        mover.Position = node.Position;
        mover.TrueHeading = new TrueHeading(headingDeg);
        mover.IndicatedAirspeed = 0;
        held.TrueHeading = new TrueHeading(headingDeg + staging.HeldNoseOffDeg);
        held.IndicatedAirspeed = 0;
        PlaceAtClearance(mover, held, headingDeg + staging.HeldBearingOffNoseDeg, staging.ClearanceFt);

        CommandResult hold = engine.SendCommand(HeldCallsign, "HOLD");
        Assert.True(hold.Success, hold.Message);
        CommandResult taxi = engine.SendCommand(MoverCallsign, staging.TaxiCommand);
        Assert.True(taxi.Success, taxi.Message);
        TaxiRoute route = Assert.IsType<TaxiRoute>(FollowingPhase.DrivenRouteOf(mover));
        Assert.Equal(staging.ExpectedToNodeId, route.Segments[route.CurrentSegmentIndex].ToNodeId);
        return (mover, held);
    }

    private static void DeleteNearbyTraffic(SimulationEngine engine, GroundNode node, AircraftState mover, AircraftState held)
    {
        foreach (AircraftState ac in engine.World.GetSnapshot().ToList())
        {
            bool near = GeoMath.DistanceNm(ac.Position, node.Position) * GeoMath.FeetPerNm < ClearRadiusFt;
            if ((ac != mover) && (ac != held) && ac.IsOnGround && near)
            {
                engine.DeleteAircraft(ac.Callsign, "test setup");
            }
        }
    }

    private (double MovedFt, double LeastFt) Watch(SimulationEngine engine, AircraftState mover, AircraftState held, double startFt)
    {
        LatLon start = mover.Position;
        double minFt = startFt;
        for (int t = 1; t <= WatchSeconds; t++)
        {
            engine.TickOneSecond();
            minFt = Math.Min(minFt, GroundOutline.ClearanceBetween(mover, aTowedNoseFirst: false, held));
        }

        double movedFt = GeoMath.DistanceNm(start, mover.Position) * GeoMath.FeetPerNm;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"start {startFt:F3} ft, least {minFt:F3} ft, moved {movedFt:F1} ft"));
        return (movedFt, minFt);
    }

    /// <summary>
    /// Puts <paramref name="held"/> on the bearing from <paramref name="mover"/> where their outlines are
    /// <paramref name="clearanceFt"/> apart.
    /// </summary>
    private static void PlaceAtClearance(AircraftState mover, AircraftState held, double bearingDeg, double clearanceFt)
    {
        double nearFt = 0.0;
        double farFt = 400.0;
        for (int i = 0; i < 60; i++)
        {
            double midFt = (nearFt + farFt) / 2.0;
            held.Position = GeoMath.ProjectPoint(mover.Position, new TrueHeading(bearingDeg), midFt / GeoMath.FeetPerNm);
            if (GroundOutline.ClearanceBetween(mover, aTowedNoseFirst: false, held) < clearanceFt)
            {
                nearFt = midFt;
            }
            else
            {
                farFt = midFt;
            }
        }
    }

    /// <summary>The pair's outline floor: its wingtip buffer by design group, less the 0.5 ft slack (24.5 ft for this ADG III pair).</summary>
    private static double PairFloorFt(AircraftState mover, AircraftState held)
    {
        double bufferFt = GroundOutlineSweep.PairWingtipBufferFt(
            GroundOutlineSize.Of(AircraftFootprint.FromType(mover.AircraftType), towedNoseFirst: false).DesignGroup,
            GroundOutlineSize.Of(AircraftFootprint.FromType(held.AircraftType), towedNoseFirst: false).DesignGroup
        );
        return GroundOutlineSweep.FloorFt(double.MaxValue, bufferFt);
    }

    private sealed record Staging(
        int StartNodeId,
        int TowardNodeId,
        double HeldBearingOffNoseDeg,
        double HeldNoseOffDeg,
        double ClearanceFt,
        string TaxiCommand,
        int ExpectedToNodeId
    );
}
