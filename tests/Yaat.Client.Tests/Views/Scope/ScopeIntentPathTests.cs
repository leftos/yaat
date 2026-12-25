using SkiaSharp;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Sim;
using Yaat.Sim.Data;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// The pilot lens's intent path for one track, in screen points: the nav route's legs with a dashed leader from the symbol,
/// a diamond and label per named fix with its crossing-restriction lines, the server's shapes, and the vector tail of a
/// vectored aircraft; nothing for an aircraft with no route.
/// </summary>
public class ScopeIntentPathTests
{
    private static readonly NavigationDatabase NavDb = NavigationDatabase.ForTesting();

    private static MapViewport Viewport() =>
        new()
        {
            PixelWidth = 1000,
            PixelHeight = 800,
            CenterLat = 37.0,
            CenterLon = -122.0,
        };

    private static AircraftModel Aircraft()
    {
        AircraftModel ac = ScopeTestAircraft.CreateModel();
        ac.Position = new LatLon(37.0, -122.0);
        ac.AssignedHeading = null;
        ac.NavRouteFixes = [];
        ac.NavRouteShapes = [];
        return ac;
    }

    private static SKPoint Screen(double lat, double lon)
    {
        (float x, float y) = Viewport().LatLonToScreen(lat, lon);
        return new SKPoint(x, y);
    }

    /// <summary><paramref name="ac"/>'s intent path through a fresh cache, as the canvas's first frame draws it.</summary>
    private static ScopeIntentPath? PathOf(AircraftModel ac, NavigationDatabase? navDb) => new ScopeIntentPathCache().PathFor(ac, navDb, Viewport());

    /// <summary>A cache that counts its route builds per callsign.</summary>
    private static ScopeIntentPathCache CountingCache(Dictionary<string, int> builds) =>
        new(
            (a, db) =>
            {
                builds[a.Callsign] = builds.GetValueOrDefault(a.Callsign) + 1;
                return ScopeIntentPaths.Routes(a, db);
            }
        );

    [Fact]
    public void Cache_KeepsAHeadingTail_AndStartsItWhereTheAircraftNowIs()
    {
        AircraftModel ac = Aircraft();
        ac.AssignedHeading = new MagneticHeading(90);
        var builds = new Dictionary<string, int>();
        ScopeIntentPathCache cache = CountingCache(builds);

        cache.PathFor(ac, NavDb, Viewport());
        ac.Position = new LatLon(37.02, -121.98);
        ScopeIntentPath moved = Assert.IsType<ScopeIntentPath>(cache.PathFor(ac, NavDb, Viewport()));

        Assert.Equal(1, builds[ac.Callsign]);
        ScopeIntentTail tail = Assert.IsType<ScopeIntentTail>(Assert.Single(moved.Segments).Tail);
        Assert.Equal(Screen(37.02, -121.98), tail.From);
    }

    [Fact]
    public void Cache_RebuildsForAnotherNavigationDatabase()
    {
        AircraftModel ac = Aircraft();
        ac.NavRouteFixes = [new NavRouteFixDto("ALPHA", 37.05, -122.0, null, null)];
        var builds = new Dictionary<string, int>();
        ScopeIntentPathCache cache = CountingCache(builds);
        var other = NavigationDatabase.ForTesting();
        Assert.NotSame(NavDb, other);

        cache.PathFor(ac, NavDb, Viewport());
        cache.PathFor(ac, other, Viewport());

        Assert.Equal(2, builds[ac.Callsign]);
    }

    [Fact]
    public void Cache_SweepDropsATrackNoFrameAskedFor()
    {
        AircraftModel a = Aircraft();
        AircraftModel b = Aircraft();
        b.Callsign = "SWA1";
        var builds = new Dictionary<string, int>();
        ScopeIntentPathCache cache = CountingCache(builds);

        cache.PathFor(a, NavDb, Viewport());
        cache.PathFor(b, NavDb, Viewport());
        cache.Sweep();
        cache.PathFor(a, NavDb, Viewport());
        cache.Sweep();
        cache.PathFor(b, NavDb, Viewport());

        Assert.Equal(1, builds[a.Callsign]);
        Assert.Equal(2, builds[b.Callsign]);
    }

    [Fact]
    public void Cache_KeysTheFixListByIdentity_AndTheScalarsByValue()
    {
        AircraftModel ac = Aircraft();
        ac.NavRouteFixes = [new NavRouteFixDto("ALPHA", 37.05, -122.0, null, null)];
        ac.AssignedHeading = new MagneticHeading(90);
        var builds = new Dictionary<string, int>();
        ScopeIntentPathCache cache = CountingCache(builds);

        cache.PathFor(ac, NavDb, Viewport());
        // An equal heading in a new instance is the same scalar: no rebuild.
        ac.AssignedHeading = new MagneticHeading(90);
        cache.PathFor(ac, NavDb, Viewport());
        Assert.Equal(1, builds[ac.Callsign]);

        // A new list with the same fixes (an update from the server) rebuilds.
        ac.NavRouteFixes = [.. ac.NavRouteFixes];
        cache.PathFor(ac, NavDb, Viewport());
        Assert.Equal(2, builds[ac.Callsign]);

        ac.AssignedHeading = new MagneticHeading(180);
        cache.PathFor(ac, NavDb, Viewport());
        Assert.Equal(3, builds[ac.Callsign]);
    }

    [Fact]
    public void Route_DrawsItsLegs_ALeaderFromTheSymbol_AndADiamondPerNamedFix()
    {
        AircraftModel ac = Aircraft();
        List<List<NavRouteRestrictionToken>> restriction =
        [
            [new NavRouteRestrictionToken("A100", Latent: false)],
        ];
        ac.NavRouteFixes =
        [
            new NavRouteFixDto("ALPHA", 37.05, -122.0, null, restriction),
            new NavRouteFixDto("", 37.08, -121.98, null, null),
            new NavRouteFixDto("BRAVO", 37.1, -121.95, null, null),
        ];

        ScopeIntentPath path = Assert.IsType<ScopeIntentPath>(PathOf(ac, NavDb));

        ScopeIntentSegment segment = Assert.Single(path.Segments);
        Assert.Equal(Screen(37.0, -122.0), segment.LeaderFrom);
        Assert.Equal([Screen(37.05, -122.0), Screen(37.08, -121.98), Screen(37.1, -121.95)], segment.Points);
        Assert.Equal(["ALPHA", "BRAVO"], segment.Fixes.Select(f => f.Name));
        Assert.Equal(Screen(37.05, -122.0), segment.Fixes[0].At);
        Assert.Equal(
            "A100",
            Assert
                .Single(
                    Assert.Single(
                        Assert.IsType<IReadOnlyList<IReadOnlyList<NavRouteRestrictionToken>>>(segment.Fixes[0].Restrictions, exactMatch: false)
                    )
                )
                .Text
        );
        Assert.Null(segment.Fixes[1].Restrictions);
        Assert.Null(segment.Tail);
        Assert.Empty(path.Shapes);
    }

    [Fact]
    public void Shapes_DrawInScreenPoints_ThePendingHoldDashed_AndCarryTheirLabels()
    {
        AircraftModel ac = Aircraft();
        ac.NavRouteShapes =
        [
            new NavRouteShapeDto(
                NavRouteShapeKind.HoldRacetrack,
                [
                    [37.1, -122.1],
                    [37.12, -122.1],
                    [37.12, -122.05],
                ],
                ["HOLD"],
                37.11,
                -122.1
            ),
            new NavRouteShapeDto(
                NavRouteShapeKind.PendingHoldRacetrack,
                [
                    [36.9, -122.1],
                    [36.92, -122.1],
                ],
                null,
                null,
                null
            ),
        ];

        ScopeIntentPath path = Assert.IsType<ScopeIntentPath>(PathOf(ac, NavDb));

        Assert.Empty(path.Segments);
        Assert.Equal(2, path.Shapes.Count);
        Assert.Equal([Screen(37.1, -122.1), Screen(37.12, -122.1), Screen(37.12, -122.05)], path.Shapes[0].Points);
        Assert.False(path.Shapes[0].Dashed);
        Assert.Equal(Screen(37.11, -122.1), path.Shapes[0].LabelAt);
        Assert.Equal(["HOLD"], path.Shapes[0].Labels);
        Assert.True(path.Shapes[1].Dashed);
        Assert.Null(path.Shapes[1].LabelAt);
        Assert.Empty(path.Shapes[1].Labels);
    }

    [Theory]
    [InlineData(NavRouteShapeKind.RouteEndCourse, true, true)]
    [InlineData(NavRouteShapeKind.HeadingVector, true, true)]
    [InlineData(NavRouteShapeKind.FinalApproachCourse, false, false)]
    [InlineData(NavRouteShapeKind.ExpectedFinalApproachCourse, true, false)]
    [InlineData(NavRouteShapeKind.PendingDepartHeading, true, true)]
    [InlineData(NavRouteShapeKind.PendingJoinRadial, true, false)]
    public void Shapes_OfTheIntentKinds_CarryTheirKindsDashAndArrow(NavRouteShapeKind kind, bool dashed, bool arrow)
    {
        AircraftModel ac = Aircraft();
        ac.NavRouteShapes =
        [
            new NavRouteShapeDto(
                kind,
                [
                    [37.1, -122.1],
                    [37.15, -122.05],
                ],
                null,
                null,
                null
            ),
        ];

        ScopeIntentPath path = Assert.IsType<ScopeIntentPath>(PathOf(ac, NavDb));

        ScopeIntentShape shape = Assert.Single(path.Shapes);
        Assert.Equal([Screen(37.1, -122.1), Screen(37.15, -122.05)], shape.Points);
        Assert.Equal(dashed, shape.Dashed);
        Assert.Equal(arrow, shape.Arrow);
    }

    [Fact]
    public void VectoredAircraft_DrawsAVectorTailFromItsSymbol_AlongItsHeading()
    {
        AircraftModel ac = Aircraft();
        ac.AssignedHeading = new MagneticHeading(90);

        ScopeIntentPath path = Assert.IsType<ScopeIntentPath>(PathOf(ac, NavDb));

        ScopeIntentSegment segment = Assert.Single(path.Segments);
        Assert.Empty(segment.Points);
        Assert.Null(segment.LeaderFrom);
        ScopeIntentTail tail = Assert.IsType<ScopeIntentTail>(segment.Tail);
        Assert.Equal(Screen(37.0, -122.0), tail.From);
        Assert.True(tail.To.X > tail.From.X + 20, "the tail does not run east");
        Assert.True(Math.Abs(tail.To.Y - tail.From.Y) < (tail.To.X - tail.From.X) / 2, "the tail is not near level");
    }

    /// <summary>
    /// An expected approach the server sends no final-approach shape for draws no approach line of the client's own: only
    /// the route.
    /// </summary>
    [Fact]
    public void ExpectedApproach_WithNoServerFinalShape_DrawsOnlyTheRoute()
    {
        Yaat.Sim.Testing.TestVnasData.EnsureInitialized();
        AircraftModel ac = Aircraft();
        ac.Destination = "OAK";
        ac.ExpectedApproach = "I28R";
        ac.ActiveApproachId = "";
        ac.NavRouteFixes = [new NavRouteFixDto("ALPHA", 37.05, -122.0, null, null)];

        ScopeIntentPath path = Assert.IsType<ScopeIntentPath>(PathOf(ac, NavigationDatabase.Instance));

        ScopeIntentSegment segment = Assert.Single(path.Segments);
        Assert.Equal([Screen(37.05, -122.0)], segment.Points);
        Assert.Empty(path.Shapes);
    }

    /// <summary>A vectored aircraft at the test point on <paramref name="headingTrue"/>, assigned <paramref name="assignedTrue"/> (true).</summary>
    private static AircraftModel Turning(double headingTrue, double assignedTrue, int? side, double groundSpeed, double rate)
    {
        AircraftModel ac = Aircraft();
        ac.Heading = new TrueHeading(headingTrue);
        ac.GroundSpeed = groundSpeed;
        ac.AssignedHeading = new MagneticHeading(MagneticDeclination.TrueToMagnetic(assignedTrue, 37.0, -122.0));
        ac.AssignedTurnSide = side;
        ac.TurnRateDegPerSec = rate;
        return ac;
    }

    private static ScopeIntentTailGeometry GeometryOf(AircraftModel ac) =>
        ScopeIntentPaths.TailGeometry(Assert.IsType<VectorTail>(ShownRouteBuilder.BuildPrimary(ac).Tail));

    /// <summary>A chord of the arc runs within half a five-degree step of the tangent at its end.</summary>
    private static void AssertBearing(double expected, LatLon from, LatLon to) =>
        Assert.InRange(Math.Abs(GeoMath.SignedBearingDifference(expected, GeoMath.BearingTo(from, to))), 0, 3.0);

    [Fact]
    public void TurningAircraft_DrawsItsTurnArcFromItsSymbol_ThenTheArrowFromTheArcsEnd()
    {
        ScopeIntentPath path = Assert.IsType<ScopeIntentPath>(PathOf(Turning(0, 90, 1, 250, 2.5), NavDb));

        ScopeIntentTail tail = Assert.IsType<ScopeIntentTail>(Assert.Single(path.Segments).Tail);
        Assert.True(tail.Arc.Count > 2, "no turn arc");
        Assert.Equal(Screen(37.0, -122.0), tail.Arc[0]);
        Assert.Equal(tail.Arc[^1], tail.From);
        Assert.True(tail.To.X > tail.From.X + 20, "the arrow does not run east");
    }

    [Fact]
    public void RightTurn_LeavesOnThePresentHeading_EndsOnTheAssignedOne_AtTheRatesRadius()
    {
        ScopeIntentTailGeometry g = GeometryOf(Turning(0, 90, 1, 250, 2.5));
        double radiusNm = TurnShape.RadiusNm(250, 2.5);

        Assert.Equal(new LatLon(37.0, -122.0), g.Arc[0]);
        AssertBearing(0, g.Arc[0], g.Arc[1]);
        AssertBearing(90, g.Arc[^2], g.Arc[^1]);
        // A quarter circle's chord is the radius times the square root of two.
        Assert.Equal(radiusNm * Math.Sqrt(2), GeoMath.DistanceNm(g.Arc[0], g.Arc[^1]), radiusNm * Math.Sqrt(2) * 0.01);
        Assert.True(g.Arc[^1].Lon > g.Arc[0].Lon, "a right turn from north does not end east of the aircraft");
        Assert.Equal(g.Arc[^1], g.ArrowFrom);
        AssertBearing(90, g.ArrowFrom, g.ArrowTo);
        Assert.Equal(ShownRouteBuilder.TailLengthNm, GeoMath.DistanceNm(g.ArrowFrom, g.ArrowTo), 0.01);
    }

    [Fact]
    public void CommandedLeftTurnOf270_DrawsLeftTheLongWay()
    {
        ScopeIntentTailGeometry g = GeometryOf(Turning(0, 90, -1, 250, 2.5));
        double radiusNm = TurnShape.RadiusNm(250, 2.5);

        AssertBearing(0, g.Arc[0], g.Arc[1]);
        Assert.True(g.Arc[1].Lon < g.Arc[0].Lon, "the turn does not start to the left");
        AssertBearing(90, g.Arc[^2], g.Arc[^1]);
        // Round the long way the arc reaches the far side of its circle, a diameter from the aircraft.
        Assert.Equal(2 * radiusNm, g.Arc.Max(p => GeoMath.DistanceNm(g.Arc[0], p)), 2 * radiusNm * 0.01);
        // Three quarters of a left turn from north end a radius west and a radius south of the aircraft.
        Assert.True((g.Arc[^1].Lat < g.Arc[0].Lat) && (g.Arc[^1].Lon < g.Arc[0].Lon), "the long way left does not end south-west");
    }

    [Theory]
    [InlineData(null, 90.0, 250.0, 2.5)]
    [InlineData(1, 2.0, 250.0, 2.5)]
    [InlineData(1, 90.0, 25.0, 2.5)]
    [InlineData(1, 90.0, 250.0, 0.0)]
    [InlineData(1, 90.0, 30.0, 2.5)]
    [InlineData(1, 358.0, 250.0, 2.5)]
    public void NoSide_ASmallChange_ASlowAircraft_NoRate_OrANearFullCircle_DrawsTheStraightArrow(
        int? side,
        double assignedTrue,
        double groundSpeed,
        double rate
    )
    {
        ScopeIntentPath path = Assert.IsType<ScopeIntentPath>(PathOf(Turning(0, assignedTrue, side, groundSpeed, rate), NavDb));

        ScopeIntentTail tail = Assert.IsType<ScopeIntentTail>(Assert.Single(path.Segments).Tail);
        Assert.Empty(tail.Arc);
        Assert.Equal(Screen(37.0, -122.0), tail.From);
    }

    /// <summary>
    /// The arc's change bounds: exactly three degrees draws it, a change within three degrees of a full circle does not; the
    /// boundary is pinned on the turn itself, since a heading through the magnetic round trip never lands on it exactly.
    /// </summary>
    [Fact]
    public void ArcBoundaries_ExactlyThreeDegreesDraws_ThreeShortOfACircleDoesNot()
    {
        var turn = new VectorTailTurn(0, 250, 1, 2.5);

        Assert.True(ScopeIntentPaths.DrawsArc(turn, 3.0));
        Assert.True(ScopeIntentPaths.DrawsArc(turn, 356.9));
        Assert.False(ScopeIntentPaths.DrawsArc(turn, 357.0));
    }

    [Fact]
    public void Cache_RebuildsTheTurnWhenTheGroundSpeedHeadingSideOrRateChanges()
    {
        AircraftModel ac = Turning(0, 90, 1, 250, 2.5);
        var builds = new Dictionary<string, int>();
        ScopeIntentPathCache cache = CountingCache(builds);

        cache.PathFor(ac, NavDb, Viewport());
        cache.PathFor(ac, NavDb, Viewport());
        Assert.Equal(1, builds[ac.Callsign]);

        ac.GroundSpeed = 260;
        cache.PathFor(ac, NavDb, Viewport());
        Assert.Equal(2, builds[ac.Callsign]);

        ac.Heading = new TrueHeading(10);
        cache.PathFor(ac, NavDb, Viewport());
        Assert.Equal(3, builds[ac.Callsign]);

        ac.AssignedTurnSide = -1;
        cache.PathFor(ac, NavDb, Viewport());
        Assert.Equal(4, builds[ac.Callsign]);

        ac.TurnRateDegPerSec = 3.0;
        ScopeIntentPath rebuilt = Assert.IsType<ScopeIntentPath>(cache.PathFor(ac, NavDb, Viewport()));
        Assert.Equal(5, builds[ac.Callsign]);
        Assert.NotEmpty(Assert.IsType<ScopeIntentTail>(rebuilt.Segments[0].Tail).Arc);
    }

    [Fact]
    public void NoRoute_DrawsNothing() => Assert.Null(PathOf(Aircraft(), NavDb));

    [Fact]
    public void Cache_BuildsTheGeometryOnceForUnchangedInputs_AndRebuildsOnARouteChange()
    {
        AircraftModel ac = Aircraft();
        ac.NavRouteFixes = [new NavRouteFixDto("ALPHA", 37.05, -122.0, null, null)];
        var counts = new Dictionary<string, int>();
        ScopeIntentPathCache cache = CountingCache(counts);

        ScopeIntentPath first = Assert.IsType<ScopeIntentPath>(cache.PathFor(ac, NavDb, Viewport()));
        cache.Sweep();
        ScopeIntentPath second = Assert.IsType<ScopeIntentPath>(cache.PathFor(ac, NavDb, Viewport()));

        Assert.Equal(1, counts[ac.Callsign]);
        Assert.Equal(first.Segments[0].Points, second.Segments[0].Points);

        ac.NavRouteFixes = [.. ac.NavRouteFixes, new NavRouteFixDto("BRAVO", 37.1, -121.95, null, null)];
        ScopeIntentPath rerouted = Assert.IsType<ScopeIntentPath>(cache.PathFor(ac, NavDb, Viewport()));

        Assert.Equal(2, counts[ac.Callsign]);
        Assert.Equal([Screen(37.05, -122.0), Screen(37.1, -121.95)], rerouted.Segments[0].Points);
    }

    [Fact]
    public void NoNavigationDatabase_DrawsTheShapesButNoLegs()
    {
        AircraftModel ac = Aircraft();
        ac.NavRouteFixes = [new NavRouteFixDto("ALPHA", 37.05, -122.0, null, null)];
        ac.NavRouteShapes =
        [
            new NavRouteShapeDto(
                NavRouteShapeKind.OrbitCircle,
                [
                    [36.9, -122.1],
                    [36.92, -122.1],
                ],
                null,
                null,
                null
            ),
        ];

        ScopeIntentPath path = Assert.IsType<ScopeIntentPath>(PathOf(ac, null));

        Assert.Empty(path.Segments);
        Assert.Single(path.Shapes);
    }
}
