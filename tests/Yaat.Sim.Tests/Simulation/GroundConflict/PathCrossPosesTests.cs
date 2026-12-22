using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundConflict;

/// <summary>
/// <see cref="GroundOutlineSweep.PathCrossPoses"/>, the one query every ground outline rule judges an outline swept along a
/// path against one or more obstacle poses by (YAAT-3937), on OAK's real gates 26, 27 and 29: B738 stands, with 29 staggered
/// further back along 27's push line so a push off 27 passes its wings at the row's own gap, under the pair's buffer.
/// </summary>
public class PathCrossPosesTests
{
    private const string Airport = "OAK";
    private const string Narrowbody = "B738";

    /// <summary>How far behind gate 27 along its push line the push-line neighbour is parked, feet, as in the Issue475 fixture.</summary>
    private const double PushLineNeighbourAftFt = 230.0;

    private static readonly GroundOutlineSize B738 = GroundOutlineSize.Of(AircraftFootprint.FromType(Narrowbody), towedNoseFirst: false);

    public PathCrossPosesTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>
    /// The taxier's floor (<see cref="PathCrossFloor.PairBuffer"/>) is the pair's buffer less the slack, 24.5 ft for two
    /// B738s, whatever the start or the row: a B738 pushed straight back off gate 27 to where its wings pass the one on gate
    /// 29, staggered further back, fouls it there. The tugs' floor (<see cref="PathCrossFloor.Anchored"/>) anchored at 27 and
    /// to its row is that row's wingtip gap less the slack, so the same pose keeps it.
    /// </summary>
    [Fact]
    public void PairBufferFloor_At27Past29_Is24Point5_WhereTheAnchoredFloorIsTheRowGap()
    {
        if (Layout() is not { } layout)
        {
            return;
        }

        var footprint = AircraftFootprint.FromType(Narrowbody);
        PushbackPose at27 = StandPose(layout, "27");
        PushbackPose at29 = StandPose(layout, "29");
        double rowFt = Assert.NotNull(GroundOutlineSweep.RowClearanceFt(new TugRowAnchor(at27, PushbackLegKind.Push), footprint, at29, footprint));
        PushbackPose passing = Enumerable
            .Range(0, 1600)
            .Select(step => new PushbackPose(
                GeoMath.ProjectPoint(at27.Position, new TrueHeading(at27.NoseTrueDeg + 180.0), step * 0.25 / GeoMath.FeetPerNm),
                at27.NoseTrueDeg
            ))
            .MinBy(pose => GroundOutline.ClearanceBetween(at29, footprint, false, pose, footprint));
        List<(PushbackPose Pose, double AlongFt)> path = [(passing, 0.0)];

        GroundOutlineSweepResult pairBuffer = GroundOutlineSweep.PathCrossPoses(
            new(path, B738, PathCrossFloor.PairBuffer, Frame: null),
            [at29],
            B738
        );
        GroundOutlineSweepResult anchored = GroundOutlineSweep.PathCrossPoses(
            new(path, B738, PathCrossFloor.Anchored(at27, rowFt), Frame: null),
            [at29],
            B738
        );

        Assert.True(rowFt < 24.5, $"test setup: the 27/29 row gap is {rowFt:F2} ft");
        Assert.True(anchored.StartClearanceFt > rowFt, $"test setup: 27 starts {anchored.StartClearanceFt:F2} ft from 29, inside the row gap");
        Assert.Equal(24.5, pairBuffer.FloorFt, 9);
        Assert.Equal(0, Assert.NotNull(pairBuffer.Foul).SampleIndex);
        Assert.Equal(rowFt - GroundOutlineSweep.OutlineClearanceSlackFt, anchored.FloorFt, 9);
        Assert.Null(anchored.Foul);
    }

    /// <summary>
    /// With no frame given, each obstacle pose carries its own (<see cref="PathCrossMover.Frame"/>), as
    /// <see cref="GroundOutline.ClearanceBetween"/> centres its frame on its first aircraft: a one-sample path on gate 27
    /// reads, against every real stand in reach, the very clearance that method gives, bit for bit.
    /// </summary>
    [Fact]
    public void NullFrame_ReadsClearanceBetweenBitForBit()
    {
        if (Layout() is not { } layout)
        {
            return;
        }

        var footprint = AircraftFootprint.FromType(Narrowbody);
        PushbackPose at27 = StandPose(layout, "27");
        List<(PushbackPose Pose, double AlongFt)> path = [(at27, 0.0)];
        int inReach = 0;
        foreach (GroundNode stand in layout.Nodes.Values.Where(n => (n.Type == GroundNodeType.Parking) && (n.TrueHeading is not null)))
        {
            var obstacle = new PushbackPose(stand.Position, stand.TrueHeading!.Value.Degrees);
            if (
                (obstacle == at27)
                || (
                    GroundOutlineSweep.PathCrossPoses(new(path, B738, PathCrossFloor.PairBuffer, Frame: null), [obstacle], B738)
                    is not { ClosestFt: { } closestFt }
                )
            )
            {
                continue;
            }

            inReach++;
            Assert.Equal(GroundOutline.ClearanceBetween(obstacle, footprint, false, at27, footprint), closestFt);
        }

        Assert.True(inReach > 0, "test setup: no OAK stand is in reach of gate 27");
    }

    /// <summary>
    /// Many obstacle poses give the foul at the first path index any of them fouls, whatever their order. The PUSH TE off gate
    /// 27, swept anchored at its start, fouls the B738 on gate 29 at sample 10 and a B738 parked on its push line 230 ft aft
    /// (the push-line fixture of <c>Issue475StaggeredStandPushTests</c>) at sample 29; against both, in either order, it
    /// returns gate 29's one-pose result.
    /// </summary>
    [Fact]
    public void ManyPoses_FoulAtTheFirstPathIndexAnyPoseFouls_OrderKeepsTheIndex()
    {
        if (Layout() is not { } layout)
        {
            return;
        }

        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-path-cross-poses",
                ScenarioName = "Sweep a push against two stands",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = Airport,
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
            },
        };
        AircraftState pusher = Spawn(engine, layout, StandPose(layout, "27"));
        Assert.True(engine.SendCommand(pusher.Callsign, "PUSH TE").Success);
        engine.TickOneSecond();
        PushbackPhase tugMove = Assert.IsType<PushbackPhase>(pusher.Phases?.CurrentPhase);
        RemainingSweep sweep = GroundConflictDetector.TugMoveRemainingSweep(pusher, tugMove);
        var mover = new PathCrossMover(
            sweep.Path,
            GroundOutlineSize.Of(AircraftFootprint.FromType(Narrowbody), sweep.TowedNoseFirst),
            PathCrossFloor.Anchored(tugMove.StartPose(pusher), rowClearanceFt: null),
            new GroundOutlineFrame(pusher.Position)
        );
        PushbackPose at29 = StandPose(layout, "29");
        PushbackPose at27 = StandPose(layout, "27");
        var onPushLine = new PushbackPose(
            GeoMath.ProjectPoint(at27.Position, new TrueHeading(at27.NoseTrueDeg + 180.0), PushLineNeighbourAftFt / GeoMath.FeetPerNm),
            at27.NoseTrueDeg
        );
        GroundOutlineSweepResult only29 = GroundOutlineSweep.PathCrossPoses(mover, [at29], B738);
        GroundOutlineSweepResult onlyPushLine = GroundOutlineSweep.PathCrossPoses(mover, [onPushLine], B738);

        Assert.Equal(10, Assert.NotNull(only29.Foul).SampleIndex);
        Assert.Equal(29, Assert.NotNull(onlyPushLine.Foul).SampleIndex);
        Assert.Equal(only29, GroundOutlineSweep.PathCrossPoses(mover, [at29, onPushLine], B738));
        Assert.Equal(only29, GroundOutlineSweep.PathCrossPoses(mover, [onPushLine, at29], B738));
    }

    [Fact]
    public void NoObstaclePose_Throws()
    {
        var pose = new PushbackPose(new LatLon(37.7213, -122.2208), 0.0);

        Assert.Throws<ArgumentException>(() =>
            GroundOutlineSweep.PathCrossPoses(new([(pose, 0.0)], B738, PathCrossFloor.PairBuffer, Frame: null), [], B738)
        );
    }

    private static AirportGroundLayout? Layout() => new TestAirportGroundData().GetLayout(Airport);

    private static PushbackPose StandPose(AirportGroundLayout layout, string standName)
    {
        GroundNode stand =
            layout.FindParkingByName(standName) ?? throw new InvalidOperationException($"{layout.AirportId} has no stand '{standName}'");
        return new PushbackPose(stand.Position, Assert.NotNull(stand.TrueHeading).Degrees);
    }

    private static AircraftState Spawn(SimulationEngine engine, AirportGroundLayout layout, PushbackPose pose)
    {
        var aircraft = new AircraftState
        {
            Callsign = "SWA1905",
            AircraftType = Narrowbody,
            Position = pose.Position,
            TrueHeading = new TrueHeading(pose.NoseTrueDeg),
            Altitude = 0,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = layout.AirportId,
                Destination = "KLAX",
                FlightRules = "IFR",
                Altitude = PlannedAltitude.Ifr(30000),
            },
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(new AtParkingPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        aircraft.Ground.Layout = layout;
        engine.World.AddAircraft(aircraft);
        return aircraft;
    }
}
