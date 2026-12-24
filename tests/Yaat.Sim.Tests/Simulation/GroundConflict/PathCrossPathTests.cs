using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundConflict;

/// <summary>
/// <see cref="GroundOutlineSweep.PathCrossPath"/>, the path-against-path query (YAAT-3941), on the geometry the pair matrix
/// (<see cref="GroundConflictPairMatrixTests"/>) stages off SFO's real D3: a B738 pushed 60 ft off the stand onto its push
/// track, its sweep the detector's own (<see cref="GroundConflictDetector.TugMoveRemainingSweep"/>), against E75L taxi paths
/// laid on that track, across it, alongside it at the alley lane spacing, and far off, each sampled at the taxier's 5 ft.
/// </summary>
public class PathCrossPathTests
{
    private const string PushStand = "D3";
    private const string Pusher = "B738";
    private const string Taxier = "E75L";

    /// <summary>How far the staged push has come off its stand, feet (the pair matrix's figure).</summary>
    private const double PushedOffFt = 60.0;

    /// <summary>How far ahead of the push, along its track, the head-on taxier starts, feet (the pair matrix's figure).</summary>
    private const double MoverAheadFt = 190.0;

    /// <summary>How far to the side of the push track the abeam taxier runs, feet: SFO's alley lane spacing (the pair matrix's figure).</summary>
    private const double AbeamFt = 139.0;

    /// <summary>How far ahead of the push, along its track, the crossing taxier crosses it, feet.</summary>
    private const double CrossAheadFt = 80.0;

    /// <summary>How far off the push the far taxier runs, feet: well past both reach circles.</summary>
    private const double FarFt = 2000.0;

    /// <summary>How long each taxi path is, feet, and how far apart it is sampled (the taxier sweep's spacing), feet.</summary>
    private const double TaxiPathFt = 300.0;

    private const double TaxiStepFt = 5.0;

    public PathCrossPathTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>A taxier crossing the push track ahead of the push shares a zone with it, entered before it is left on both paths.</summary>
    [Fact]
    public void Crossing_GivesAZone_EntryBeforeExitOnBoth()
    {
        if (PushOffD3() is not { } push)
        {
            return;
        }

        LatLon crossing = Project(push.Pusher.Position, push.PushDeg, CrossAheadFt);
        LatLon start = Project(crossing, push.PushDeg - 90.0, TaxiPathFt / 2.0);
        PathCrossZone zone = Assert.NotNull(GroundOutlineSweep.PathCrossPath(push.Side, TaxiSide(start, push.PushDeg + 90.0)));

        Assert.True(zone.EntryAFt < zone.ExitAFt, $"push zone {zone.EntryAFt:F1}-{zone.ExitAFt:F1} ft");
        Assert.True(zone.EntryBFt < zone.ExitBFt, $"taxi zone {zone.EntryBFt:F1}-{zone.ExitBFt:F1} ft");
    }

    /// <summary>
    /// A taxier running alongside the push track at the alley lane spacing never meets the push: their reach circles meet, so
    /// the samples are measured, and no pair of them comes under the floor.
    /// </summary>
    [Fact]
    public void AbeamInTheNextLane_NeverMeets_GivesNull()
    {
        if (PushOffD3() is not { } push)
        {
            return;
        }

        LatLon start = Project(Project(push.Pusher.Position, push.PushDeg, MoverAheadFt), push.PushDeg + 90.0, AbeamFt);

        Assert.Null(GroundOutlineSweep.PathCrossPath(push.Side, TaxiSide(start, push.PushDeg + 180.0)));
    }

    /// <summary>A taxier coming head-on down the push track (the pair matrix's head-on mover) shares a zone with the push.</summary>
    [Fact]
    public void HeadOnOnThePushTrack_GivesAZone()
    {
        if (PushOffD3() is not { } push)
        {
            return;
        }

        LatLon start = Project(push.Pusher.Position, push.PushDeg, MoverAheadFt);
        PathCrossZone zone = Assert.NotNull(GroundOutlineSweep.PathCrossPath(push.Side, TaxiSide(start, push.PushDeg + 180.0)));

        Assert.True(zone.EntryBFt < zone.ExitBFt, $"taxi zone {zone.EntryBFt:F1}-{zone.ExitBFt:F1} ft");
    }

    /// <summary>A taxier far off the push, beyond both reach circles, is rejected by the broad phase: no zone.</summary>
    [Fact]
    public void FarBeyondReach_GivesNull()
    {
        if (PushOffD3() is not { } push)
        {
            return;
        }

        LatLon start = Project(push.Pusher.Position, push.PushDeg + 90.0, FarFt);

        Assert.Null(GroundOutlineSweep.PathCrossPath(push.Side, TaxiSide(start, push.PushDeg)));
    }

    /// <summary>A sweep with no path (a resting pose) cannot be crossed: the query throws, naming its kind, on either side.</summary>
    [Fact]
    public void ASweepWithNoPath_Throws_NamingItsKind()
    {
        if (PushOffD3() is not { } push)
        {
            return;
        }

        var restingPose = new PushbackPose(push.Pusher.Position, push.Pusher.TrueHeading.Degrees);
        var resting = new PathCrossSide(
            new RemainingSweep([], [restingPose], [], TowedNoseFirst: false, 0.0, SweepKind.Rest, Started: false, Frozen: false),
            push.Side.Size
        );

        ArgumentException asB = Assert.Throws<ArgumentException>(() => GroundOutlineSweep.PathCrossPath(push.Side, resting));
        ArgumentException asA = Assert.Throws<ArgumentException>(() => GroundOutlineSweep.PathCrossPath(resting, push.Side));

        Assert.Contains(nameof(SweepKind.Rest), asB.Message, StringComparison.Ordinal);
        Assert.Equal("b", asB.ParamName);
        Assert.Equal("a", asA.ParamName);
    }

    private sealed record StagedPush(AircraftState Pusher, double PushDeg, PathCrossSide Side);

    /// <summary>The pair matrix's push: a B738 straight push off D3, placed 60 ft along its track, with its tug move's sweep.</summary>
    private static StagedPush? PushOffD3()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return null;
        }

        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = new TrueHeading(stand.TrueHeading?.Degrees ?? 0.0).ToReciprocal().Degrees;
        var pusher = new AircraftState
        {
            Callsign = "PSH",
            AircraftType = Pusher,
            Position = stand.Position,
            TrueHeading = new TrueHeading(push + 180.0),
            IsOnGround = true,
            IndicatedAirspeed = 3.0,
            Ground = new AircraftGroundOps(),
            Phases = new PhaseList(),
        };
        pusher.Phases.Add(
            new PushbackPhase
            {
                Move = TugMove.Straight(PushbackLegKind.Push, TugMovePlanner.SimplePushbackFt(AircraftFootprint.FromType(Pusher))),
                PlannedEnd = GeoMath.ProjectPoint(stand.Position, new TrueHeading(push), CategoryPerformance.SimplePushbackDistanceNm(Pusher)),
                StartsAtStand = true,
                ContinuesIntoNextMove = false,
                ContinuesStandPushOff = false,
            }
        );
        pusher.Phases.Start(CommandDispatcher.BuildMinimalContext(pusher, ActiveRunways.Empty));
        pusher.Position = Project(stand.Position, push, PushedOffFt);
        pusher.Ground.PushbackTrueHeading = new TrueHeading(push);
        PushbackPhase tugMove = Assert.IsType<PushbackPhase>(pusher.Phases.CurrentPhase);
        RemainingSweep sweep = GroundConflictDetector.TugMoveRemainingSweep(pusher, tugMove);
        Assert.True(sweep.Path.Count > 1, "test setup: the push has no path left");
        var size = GroundOutlineSize.Of(AircraftFootprint.FromType(Pusher), sweep.TowedNoseFirst);
        return new StagedPush(pusher, push, new PathCrossSide(sweep, size));
    }

    /// <summary>An E75L taxi path from <paramref name="start"/> along <paramref name="bearingDeg"/>, sampled every 5 ft.</summary>
    private static PathCrossSide TaxiSide(LatLon start, double bearingDeg)
    {
        int steps = (int)(TaxiPathFt / TaxiStepFt);
        List<(PushbackPose Pose, double AlongFt)> path = [];
        for (int step = 0; step <= steps; step++)
        {
            double alongFt = step * TaxiStepFt;
            path.Add((new PushbackPose(Project(start, bearingDeg, alongFt), bearingDeg), alongFt));
        }

        var sweep = new RemainingSweep(path, [], [], TowedNoseFirst: false, path[^1].AlongFt, SweepKind.Taxi, Started: true, Frozen: false);
        return new PathCrossSide(sweep, GroundOutlineSize.Of(AircraftFootprint.FromType(Taxier), towedNoseFirst: false));
    }

    private static LatLon Project(LatLon from, double bearingDeg, double feet) =>
        GeoMath.ProjectPoint(from, new TrueHeading(bearingDeg), feet / GeoMath.FeetPerNm);
}
