using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Weather;

namespace Yaat.Sim.Tests;

/// <summary>
/// The surface wind over an area with several stations (<see cref="SurfaceWindField"/>): each airport's own METAR wind around it,
/// a blend by distance between airports, and the averaged surface layer far from all of them.
/// </summary>
public sealed class SurfaceWindFieldTests
{
    public const string Ksfo = "KSFO 161456Z 18018G29KT 10SM FEW010 18/11 A3000";
    public const string Koak = "KOAK 161453Z 14017G25KT 10SM FEW010 18/11 A2990";
    public const string Ksql = "KSQL 161447Z 10015KT 10SM FEW010 18/11 A2995";

    private const double DegToRad = Math.PI / 180.0;

    private readonly ITestOutputHelper _output;

    public SurfaceWindFieldTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    /// <summary>
    /// Live weather of <paramref name="metars"/>: the averaged layer the Bay's three stations give (132 at 16 gusting 28) at 0 ft
    /// under forecast layers from 3,000 ft up, true directions, and the station mark set or not.
    /// </summary>
    public static WeatherProfile LiveWeather(List<string> metars, GriddedWindField? grid, bool marked) =>
        new()
        {
            Metars = metars,
            WindLayers =
            [
                new WindLayer
                {
                    Altitude = 0,
                    Direction = 132,
                    Speed = 16,
                    Gusts = 28,
                },
                new WindLayer
                {
                    Altitude = 3_000,
                    Direction = 220,
                    Speed = 25,
                },
                new WindLayer
                {
                    Altitude = 6_000,
                    Direction = 240,
                    Speed = 35,
                },
                new WindLayer
                {
                    Altitude = 9_000,
                    Direction = 250,
                    Speed = 45,
                },
            ],
            WindGrid = grid,
            WindDirectionsAreTrue = true,
            StationSurfaceWinds = marked,
        };

    public static LatLon Airport(string id)
    {
        (double lat, double lon) = NavigationDatabase.Instance.GetAirportPosition(id)!.Value;
        return new LatLon(lat, lon);
    }

    private static SurfaceWindSample At(LatLon position, params string[] metars)
    {
        SurfaceWindSample? sample = LiveWeather([.. metars], null, marked: true).SurfaceWindAt(position);
        Assert.NotNull(sample);
        return sample.Value;
    }

    private static (double North, double East) Vector(SurfaceWindSample wind) =>
        (wind.SpeedKts * Math.Cos(wind.DirectionTrueDeg * DegToRad), wind.SpeedKts * Math.Sin(wind.DirectionTrueDeg * DegToRad));

    private static LatLon Along(LatLon from, LatLon to, double distanceNm) =>
        GeoMath.ProjectPoint(from, new TrueHeading(GeoMath.BearingTo(from, to)), distanceNm);

    private static LatLon West(string airport, double distanceNm) => GeoMath.ProjectPoint(Airport(airport), new TrueHeading(270), distanceNm);

    private static void AssertIsOwnWind(SurfaceWindSample actual, double directionDeg, double speedKts, double? gustKts)
    {
        (double gustExcess, double halfSpread) = WindVariation.ResolveAmplitudes(speedKts, gustKts, null, false);
        Assert.Equal((directionDeg, speedKts), (actual.DirectionTrueDeg, actual.SpeedKts));
        Assert.Equal((gustExcess, halfSpread), (actual.GustExcessKts, actual.HalfSpreadDeg));
        Assert.Equal(0, actual.WanderKts);
    }

    private static void AssertIsAveragedLayer(SurfaceWindSample actual) => AssertIsOwnWind(actual, 132, 16, 28);

    [Theory]
    [InlineData("KSFO", 180, 18, 29.0)]
    [InlineData("KOAK", 140, 17, 25.0)]
    [InlineData("KSQL", 100, 15, null)]
    public void AtAnAirport_IsItsOwnReport(string airport, double directionDeg, double speedKts, double? gustKts)
    {
        SurfaceWindSample wind = At(Airport(airport), Ksfo, Koak, Ksql);

        AssertIsOwnWind(wind, directionDeg, speedKts, gustKts);
        Assert.Equal(NavigationDatabase.Instance.GetAirportElevation(airport), wind.ElevationFt);
    }

    [Fact]
    public void TwoMilesFromKsfo_IsStillKsfosAlone()
    {
        SurfaceWindSample wind = At(Along(Airport("KSFO"), Airport("KOAK"), 2), Ksfo, Koak, Ksql);

        AssertIsOwnWind(wind, 180, 18, 29);
        Assert.Equal(30.00, wind.AltimeterInHg);
    }

    [Fact]
    public void HalfwayBetweenKsfoAndKoak_IsBetweenTheTwo()
    {
        LatLon ksfo = Airport("KSFO");
        LatLon koak = Airport("KOAK");
        SurfaceWindSample wind = At(Along(ksfo, koak, GeoMath.DistanceNm(ksfo, koak) / 2), Ksfo, Koak, Ksql);

        (double north, double east) = Vector(wind);
        (double sfoNorth, double sfoEast) = Vector(At(ksfo, Ksfo));
        (double oakNorth, double oakEast) = Vector(At(koak, Koak));
        Assert.InRange(north, sfoNorth, oakNorth);
        Assert.InRange(east, sfoEast, oakEast);
        Assert.InRange(wind.GustExcessKts, 7, 11);
        Assert.InRange(wind.AltimeterInHg, 29.90, 30.00);
    }

    /// <summary>Each component of the wind, its gust excess included, along a walk in steps of 0.1 NM.</summary>
    private static double LargestStepKts(Func<double, SurfaceWindSample> at, double fromNm, double toNm)
    {
        double largest = 0;
        SurfaceWindSample previous = at(fromNm);
        for (int step = 1; fromNm + (step * 0.1) <= toNm; step++)
        {
            SurfaceWindSample next = at(fromNm + (step * 0.1));
            (double north, double east) = Vector(next);
            (double previousNorth, double previousEast) = Vector(previous);
            largest = Math.Max(largest, Math.Max(Math.Abs(north - previousNorth), Math.Abs(east - previousEast)));
            largest = Math.Max(largest, Math.Abs(next.GustExcessKts - previous.GustExcessKts));
            previous = next;
        }

        return largest;
    }

    [Fact]
    public void WalkingFromKsfoToKoak_NoStepIsLargerThanOneAndAHalfKnots()
    {
        LatLon ksfo = Airport("KSFO");
        LatLon koak = Airport("KOAK");
        WeatherProfile weather = LiveWeather([Ksfo, Koak, Ksql], null, marked: true);

        double largest = LargestStepKts(nm => weather.SurfaceWindAt(Along(ksfo, koak, nm))!.Value, 0, GeoMath.DistanceNm(ksfo, koak));

        Assert.InRange(largest, 0.01, 1.5);
    }

    [Fact]
    public void WalkingOutPastFiftyMiles_ReachesTheAveragedLayerWithoutAStep()
    {
        WeatherProfile weather = LiveWeather([Ksfo, Koak, Ksql], null, marked: true);

        double largest = LargestStepKts(nm => weather.SurfaceWindAt(West("KSFO", nm))!.Value, 35, 55);

        // The whole way from KSFO's wind to the layer's takes 10 NM, a hundred steps, so a share of a knot is each one's.
        Assert.InRange(largest, 0.01, 0.4);
        AssertIsAveragedLayer(weather.SurfaceWindAt(West("KSFO", 50.1))!.Value);
        Assert.NotEqual(132, weather.SurfaceWindAt(West("KSFO", 45))!.Value.DirectionTrueDeg, 0.5);
    }

    [Fact]
    public void CalmStation_IsCalmAtItsField_AndSlowsTheWindBesideIt()
    {
        const string calm = "KSFO 161456Z 00000KT 10SM CLR 18/11 A3000";
        LatLon ksfo = Airport("KSFO");
        LatLon koak = Airport("KOAK");

        Assert.Equal(0, At(ksfo, calm, Koak).SpeedKts);
        SurfaceWindSample halfway = At(Along(ksfo, koak, GeoMath.DistanceNm(ksfo, koak) / 2), calm, Koak);
        Assert.InRange(halfway.SpeedKts, 8.4, 8.6);
        Assert.Equal(140, halfway.DirectionTrueDeg, 6);
    }

    [Fact]
    public void VariableStation_IsAllWanderAtItsField_AndHalfOfItHalfwayToTheNext()
    {
        const string variable = "KSFO 161456Z VRB06KT 10SM CLR 18/11 A3000";
        LatLon ksfo = Airport("KSFO");
        LatLon koak = Airport("KOAK");

        SurfaceWindSample own = At(ksfo, variable, Koak);
        Assert.Equal((6.0, 0.0, 0.0, 0.0), (own.WanderKts, own.SpeedKts, own.GustExcessKts, own.HalfSpreadDeg));

        SurfaceWindSample halfway = At(Along(ksfo, koak, GeoMath.DistanceNm(ksfo, koak) / 2), variable, Koak);
        Assert.InRange(halfway.WanderKts, 2.9, 3.1);
        Assert.InRange(halfway.SpeedKts, 8.4, 8.6);
        Assert.Equal(140, halfway.DirectionTrueDeg, 6);
        Assert.InRange(halfway.GustExcessKts, 3.9, 4.1); // half of KOAK's 8
        Assert.InRange(halfway.HalfSpreadDeg, 0.45 * At(koak, Koak).HalfSpreadDeg, 0.55 * At(koak, Koak).HalfSpreadDeg);
    }

    [Fact]
    public void BetweenVariableAndCalmStations_IsHalfTheWander()
    {
        LatLon ksfo = Airport("KSFO");
        LatLon koak = Airport("KOAK");
        SurfaceWindSample halfway = At(
            Along(ksfo, koak, GeoMath.DistanceNm(ksfo, koak) / 2),
            "KSFO 161456Z VRB06KT 10SM CLR 18/11 A3000",
            "KOAK 161453Z 00000KT 10SM CLR 18/11 A2990"
        );

        Assert.InRange(halfway.WanderKts, 2.9, 3.1);
        Assert.Equal(0, halfway.SpeedKts, 9);
    }

    [Theory]
    [InlineData("KSFO 161456Z 10SM FEW010 18/11 A3000")] // no wind group
    [InlineData("KZZZ 161456Z 36040KT 10SM FEW010 18/11 A3000")] // no such airport
    public void UnusableStation_IsLeftOut(string metar)
    {
        AssertIsOwnWind(At(Airport("KSFO"), metar, Koak), 140, 17, 25);
        Assert.Null(LiveWeather([metar], null, marked: true).SurfaceWindAt(Airport("KSFO")));
    }

    [Fact]
    public void FirstReportOfAStation_Counts() =>
        AssertIsOwnWind(At(Airport("KSFO"), Ksfo, "KSFO 161356Z 27009KT 10SM CLR 18/11 A3000"), 180, 18, 29);

    [Fact]
    public void NoStationInRange_IsTheAveragedLayer()
    {
        SurfaceWindSample wind = At(Airport("KRNO"), Ksfo, Koak, Ksql);

        AssertIsAveragedLayer(wind);
        Assert.Equal(NavigationDatabase.Instance.GetAirportElevation("KSFO"), wind.ElevationFt);
        Assert.Equal(30.00, wind.AltimeterInHg);
    }

    [Fact]
    public void StationWithoutAnAltimeter_IsLeftOutOfTheAltimeterAlone()
    {
        LatLon ksfo = Airport("KSFO");
        LatLon koak = Airport("KOAK");
        SurfaceWindSample halfway = At(
            Along(ksfo, koak, GeoMath.DistanceNm(ksfo, koak) / 2),
            Ksql,
            "KSFO 161456Z 18018G29KT 10SM FEW010 18/11",
            Koak
        );

        Assert.InRange(halfway.AltimeterInHg, 29.90, 29.91);
        Assert.InRange(halfway.DirectionTrueDeg, 150, 170);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void WithoutBothMarks_ThereIsNoStationWind(bool stationWinds, bool trueDirections)
    {
        WeatherProfile weather = LiveWeather([Ksfo], null, stationWinds);
        weather.WindDirectionsAreTrue = trueDirections;

        Assert.Null(weather.SurfaceWindAt(Airport("KSFO")));
    }

    // --- The flown wind never steps ---

    private const string Ksea = "KSEA 161453Z 18012KT 10SM CLR 18/11 A2992";
    private const string Kbfi = "KBFI 161453Z 34008KT 10SM CLR 18/11 A2992";
    private const string Khwd = "KHWD 161454Z 22006KT 10SM CLR 18/11 A2992";
    private const string KoakWest = "KOAK 161453Z 29015KT 10SM CLR 18/11 A2992";
    private const string KoakSteady = "KOAK 161453Z 14017KT 10SM CLR 18/11 A2992";
    private const string KsfoVariable = "KSFO 161456Z VRB06KT 10SM CLR 18/11 A2992";

    /// <summary>One second's flight at 140 kt, NM.</summary>
    private const double SecondNm = 0.04;

    private const double FeetPerNmAtThreeDegrees = 318.4;

    private static (double North, double East) FromVector(WindAtAltitude wind) =>
        (wind.SpeedKts * Math.Cos(wind.DirectionDeg * DegToRad), wind.SpeedKts * Math.Sin(wind.DirectionDeg * DegToRad));

    /// <summary>The mean wind flown at a point, and what the flown wind adds to it at one fixed time.</summary>
    private static ((double North, double East) Mean, (double North, double East) Wander) FlownAt(
        WeatherProfile weather,
        LatLon position,
        double altitudeFt
    )
    {
        var at = new WindSamplePoint(position, 0);
        (double north, double east) = FromVector(WindInterpolator.GetGriddedMeanWindTrueAt(weather, at, altitudeFt)!.Value);
        (double flownNorth, double flownEast) = FromVector(WindInterpolator.GetWindAt(weather, at, altitudeFt, 40, 11));
        return ((north, east), (flownNorth - north, flownEast - east));
    }

    private static double Change((double North, double East) from, (double North, double East) to) =>
        Math.Sqrt(((to.North - from.North) * (to.North - from.North)) + ((to.East - from.East) * (to.East - from.East)));

    /// <summary>The largest change of the mean and of the wander between two seconds along a path, and where each is.</summary>
    private static (double MeanKts, double MeanAt, double WanderKts, double WanderAt) LargestChanges(
        WeatherProfile weather,
        Func<double, (LatLon Position, double AltitudeFt)> path,
        double length,
        double step
    )
    {
        (double MeanKts, double MeanAt, double WanderKts, double WanderAt) largest = default;
        (LatLon position, double altitudeFt) = path(0);
        ((double North, double East) Mean, (double North, double East) Wander) previous = FlownAt(weather, position, altitudeFt);
        for (int i = 1; i * step <= length; i++)
        {
            (position, altitudeFt) = path(i * step);
            ((double North, double East) Mean, (double North, double East) Wander) next = FlownAt(weather, position, altitudeFt);
            double mean = Change(previous.Mean, next.Mean);
            double wander = Change(previous.Wander, next.Wander);
            largest = mean > largest.MeanKts ? largest with { MeanKts = mean, MeanAt = i * step } : largest;
            largest = wander > largest.WanderKts ? largest with { WanderKts = wander, WanderAt = i * step } : largest;
            previous = next;
        }

        return largest;
    }

    private void AssertNoStep(WeatherProfile weather, Func<double, (LatLon Position, double AltitudeFt)> path, double length, double step)
    {
        (double meanKts, double meanAt, double wanderKts, double wanderAt) = LargestChanges(weather, path, length, step);
        string figures = $"largest change: mean {meanKts:F3} kt at {meanAt:F2}, wander {wanderKts:F3} kt at {wanderAt:F2}";
        _output.WriteLine(figures);
        Assert.True((meanKts <= 1.0) && (wanderKts <= 1.0), figures);
    }

    private static Func<double, (LatLon Position, double AltitudeFt)> Level(string from, string to, double altitudeFt)
    {
        LatLon start = Airport(from);
        LatLon end = Airport(to);
        return nm => (Along(start, end, nm), altitudeFt);
    }

    /// <summary>Down a three-degree final of <paramref name="finalNm"/> to the threshold.</summary>
    private static Func<double, (LatLon Position, double AltitudeFt)> Final(string airport, string runwayId, double finalNm)
    {
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway(airport, runwayId)!;
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        var outbound = new TrueHeading(runway.TrueHeading.Degrees + 180);
        return nm =>
            (GeoMath.ProjectPoint(threshold, outbound, finalNm - nm), runway.ElevationFt + (Math.Max(finalNm - nm, 0) * FeetPerNmAtThreeDegrees));
    }

    [Theory]
    [InlineData(Ksea, Kbfi, 0)] // on the ground: below every field
    [InlineData(Ksea, Kbfi, 440)]
    [InlineData(KoakWest, Khwd, 0)]
    [InlineData(KoakWest, Khwd, 440)]
    public void BetweenACloseOpposedPair_TheFlownWindHasNoStep(string first, string second, double altitudeFt)
    {
        string from = first[..4];
        string to = second[..4];
        WeatherProfile weather = LiveWeather([first, second], null, marked: true);

        AssertNoStep(weather, Level(from, to, altitudeFt), GeoMath.DistanceNm(Airport(from), Airport(to)), SecondNm);
    }

    [Theory]
    [InlineData(Ksea, Kbfi, "16L", 3)]
    [InlineData(KoakWest, Khwd, "30", 6)]
    public void DownAFinalBesideAnotherStation_TheFlownWindHasNoStep(string own, string other, string runway, double finalNm)
    {
        WeatherProfile weather = LiveWeather([own, other], null, marked: true);

        AssertNoStep(weather, Final(own[..4], runway, finalNm), finalNm, SecondNm);
    }

    [Theory]
    [InlineData(KoakSteady, 0)] // out of the variable station's core and into the other's
    [InlineData(KoakSteady, 300)]
    [InlineData("KMRY 161453Z 14017KT 10SM CLR 18/11 A2992", 0)] // comes within reach on the way
    public void FromAVariableStationToADirectionalOne_NeitherMeanNorWanderSteps(string other, double altitudeFt)
    {
        WeatherProfile weather = LiveWeather([KsfoVariable, other], null, marked: true);
        string to = other[..4];

        AssertNoStep(weather, Level("KSFO", to, altitudeFt), GeoMath.DistanceNm(Airport("KSFO"), Airport(to)), SecondNm);
    }

    [Fact]
    public void OutPastFiftyMilesFromAVariableStationAlone_NeitherMeanNorWanderSteps()
    {
        WeatherProfile weather = LiveWeather([KsfoVariable], null, marked: true);

        AssertNoStep(weather, nm => (West("KSFO", nm), 0), 55, SecondNm);
    }

    private static WeatherProfile VariableUnderALowLayer()
    {
        WeatherProfile weather = LiveWeather([KsfoVariable], null, marked: true);
        weather.WindLayers =
        [
            new WindLayer
            {
                Altitude = 0,
                Direction = 0,
                Speed = 6,
                Variable = true,
            },
            new WindLayer
            {
                Altitude = 1_500,
                Direction = 230,
                Speed = 25,
            },
        ];
        return weather;
    }

    [Fact]
    public void DescendingToAVariableField_NeitherMeanNorWanderSteps_TouchdownIncluded()
    {
        WeatherProfile weather = VariableUnderALowLayer();
        LatLon ksfo = Airport("KSFO");
        double fieldFt = NavigationDatabase.Instance.GetAirportElevation("KSFO")!.Value;

        AssertNoStep(weather, down => (ksfo, 1_600 - down), 1_600, 20);

        var at = new WindSamplePoint(ksfo, 0);
        (double north, double east) = WindInterpolator.GetWindComponents(weather, at, fieldFt, 40, 11);
        Assert.InRange(Change((north, east), WindInterpolator.GetGroundWindComponents(weather, at, fieldFt, 40, 11)), 0, 1e-9);
    }

    /// <summary>A three-degree grid from its south-west corner (degrees east), 220 at 28 kt at every level.</summary>
    private static GriddedWindField UniformGrid(int southDeg, int westDeg)
    {
        var grid = new Grib2LatLonGrid
        {
            Ni = 2,
            Nj = 2,
            La1MicroDeg = southDeg * 1_000_000,
            Lo1MicroDeg = westDeg * 1_000_000,
            La2MicroDeg = (southDeg + 3) * 1_000_000,
            Lo2MicroDeg = (westDeg + 3) * 1_000_000,
            DiMicroDeg = 3_000_000,
            DjMicroDeg = 3_000_000,
            ScanningMode = 0x40,
        };
        Grib2Message Message(int category, int number, double pascals, double value) =>
            new()
            {
                Discipline = 0,
                ParameterCategory = category,
                ParameterNumber = number,
                FirstSurfaceType = 100,
                FirstSurfaceValue = pascals,
                ReferenceTimeUtc = new DateTime(2026, 10, 16, 12, 0, 0, DateTimeKind.Utc),
                ForecastHours = 0,
                Grid = grid,
                Values = [(float)value, (float)value, (float)value, (float)value],
            };

        const double SpeedMs = 28 * 0.514444;
        double[] levelsPa = [100_000, 97_500, 95_000, 90_000, 85_000, 70_000];
        return GriddedWindField.FromMessages([
            .. levelsPa.SelectMany(pa =>
                new[]
                {
                    Message(2, 2, pa, -SpeedMs * Math.Sin(220 * DegToRad)),
                    Message(2, 3, pa, -SpeedMs * Math.Cos(220 * DegToRad)),
                    Message(0, 0, pa, 285),
                }
            ),
        ]);
    }

    /// <summary>At 29.70 the 975 hPa level clears KBFI's floor and not KSEA's, 412 ft higher.</summary>
    [Fact]
    public void DownAFinalWhereAGridLevelMeetsTheRisingGround_TheFlownWindHasNoStep()
    {
        WeatherProfile weather = LiveWeather(
            ["KSEA 161453Z 00000KT 10SM CLR 18/11 A2970", "KBFI 161453Z 00000KT 10SM CLR 18/11 A2970"],
            UniformGrid(46, 236),
            marked: true
        );

        AssertNoStep(weather, Final("KSEA", "16L", 3), 3, SecondNm);
    }

    /// <summary>From Auburn up to Blue Canyon the ground passes 2,500 ft, where the 3,000 ft layer comes within its clearance.</summary>
    [Fact]
    public void WhereALayerMeetsTheRisingGround_TheFlownWindHasNoStep()
    {
        WeatherProfile weather = LiveWeather(
            ["KAUN 161453Z 00000KT 10SM CLR 18/11 A2970", "KBLU 161453Z 00000KT 10SM CLR 18/11 A2970"],
            null,
            marked: true
        );
        double lengthNm = GeoMath.DistanceNm(Airport("KAUN"), Airport("KBLU"));
        Assert.InRange(weather.SurfaceWindAt(Airport("KAUN"))!.Value.ElevationFt, 0, 2_400);
        Assert.InRange(weather.SurfaceWindAt(Airport("KBLU"))!.Value.ElevationFt, 2_600, 7_000);

        AssertNoStep(weather, Level("KAUN", "KBLU", 3_200), lengthNm, SecondNm);
    }

    [Fact]
    public void WanderOfAVariableField_IsGoneAThousandFeetAboveIt()
    {
        WeatherProfile weather = VariableUnderALowLayer();
        double fieldFt = NavigationDatabase.Instance.GetAirportElevation("KSFO")!.Value;

        Assert.True(Change(default, FlownAt(weather, Airport("KSFO"), fieldFt + 200).Wander) > 1);
        Assert.InRange(Change(default, FlownAt(weather, Airport("KSFO"), fieldFt + 1_000).Wander), 0, 1e-9);
    }

    /// <summary>In a variable station's core, and in the averaged layer of a variable region: a VRB layer's wind from 0 degrees.</summary>
    [Theory]
    [InlineData("KSFO")]
    [InlineData("KRNO")]
    public void VariableWindAtTheGround_IsAVrbLayersOfThatSpeed(string airport)
    {
        WeatherProfile weather = VariableUnderALowLayer();
        var at = new WindSamplePoint(Airport(airport), 0);
        var layer = new WeatherProfile
        {
            WindLayers =
            [
                new WindLayer
                {
                    Altitude = 0,
                    Direction = 0,
                    Speed = 6,
                    Variable = true,
                },
            ],
        };

        for (int second = 0; second < 600; second += 30)
        {
            (double north, double east) = WindInterpolator.GetWindComponents(layer, 0, second, 11);
            Assert.InRange(Change((north, east), WindInterpolator.GetGroundWindComponents(weather, at, 13, second, 11)), 0, 1e-9);
        }
    }

    private static WindLayer LayerOver(double fieldFt, double heightFt, double speedKts, double? gustKts) =>
        new()
        {
            Altitude = fieldFt + heightFt,
            Direction = 220,
            Speed = speedKts,
            Gusts = gustKts,
        };

    /// <summary>
    /// 700 ft over a calm field a layer counts for 0.4 and 900 ft over it for 0.8, the higher one first: 0.2 of the line to the
    /// 30 kt at 2,000 ft (13.5) and 0.8 of its own 20 give 18.7, and 0.6 of the line to that (14.544) and 0.4 of 10 give 12.727.
    /// </summary>
    [Fact]
    public void TwoLayersInTheClearanceBand_EachCountByTheirShare()
    {
        WeatherProfile weather = LiveWeather(["KSFO 161456Z 00000KT 10SM CLR 18/11 A2992"], null, marked: true);
        double fieldFt = NavigationDatabase.Instance.GetAirportElevation("KSFO")!.Value;
        weather.WindLayers =
        [
            LayerOver(0, 0, 0, null),
            LayerOver(fieldFt, 400, 40, null),
            LayerOver(fieldFt, 700, 10, 20),
            LayerOver(fieldFt, 900, 20, null),
            LayerOver(fieldFt, 2_000, 30, null),
        ];
        var at = new WindSamplePoint(Airport("KSFO"), 0);
        WindPerturbationInputs Over(double heightFt) => WindInterpolator.GetSteadyWindAt(weather, at, fieldFt + heightFt).Inputs;

        Assert.Equal(18.7, Over(900).MeanSpeedKts, 6);
        Assert.Equal((0.4 * 10) + (0.6 * 18.7 * 7 / 9), Over(700).MeanSpeedKts, 6);
        Assert.Equal(0.5 * Over(700).MeanSpeedKts, Over(350).MeanSpeedKts, 6);
        Assert.Equal(4, Over(700).GustExcessKts, 6);
        Assert.Equal(220, Over(350).MeanDirectionDeg, 6);
    }

    [Fact]
    public void LayerInTheClearanceBandWithNoneAbove_LeansOnTheSurfaceWind()
    {
        WeatherProfile weather = LiveWeather(["KSFO 161456Z 04005KT 10SM CLR 18/11 A2992"], null, marked: true);
        double fieldFt = NavigationDatabase.Instance.GetAirportElevation("KSFO")!.Value;
        weather.WindLayers = [LayerOver(0, 0, 0, null), LayerOver(fieldFt, 700, 20, null)];
        var at = new WindSamplePoint(Airport("KSFO"), 0);

        // 0.4 of 20 from 220 against 0.6 of 5 from the opposite way.
        foreach (double heightFt in new[] { 700.0, 5_000 })
        {
            WindPerturbationInputs inputs = WindInterpolator.GetSteadyWindAt(weather, at, fieldFt + heightFt).Inputs;
            Assert.Equal(5, inputs.MeanSpeedKts, 6);
            Assert.Equal(220, inputs.MeanDirectionDeg, 6);
        }
    }

    // --- Gusts along a walk ---

    private const string KseaGusting = "KSEA 161453Z 18012G20KT 10SM CLR 18/11 A2992";
    private const string KbfiGusting = "KBFI 161453Z 34008G16KT 10SM CLR 18/11 A2992";

    private static (double North, double East) ComponentsAt(WeatherProfile weather, (LatLon Position, double AltitudeFt) point, double second)
    {
        var at = new WindSamplePoint(point.Position, 0);
        return point.AltitudeFt <= 0
            ? WindInterpolator.GetGroundWindComponents(weather, at, 0, second, 0)
            : WindInterpolator.GetWindComponents(weather, at, point.AltitudeFt, second, 0);
    }

    /// <summary>
    /// Second by second along a path, at times late enough in a session that a noise period moving with the mean would redraw the
    /// gust: the flown wind changes at most a knot more than it does over the same seconds for an aircraft staying where it is.
    /// </summary>
    private void AssertGustsLikeAFixedPosition(WeatherProfile weather, Func<double, (LatLon Position, double AltitudeFt)> path, double lengthNm)
    {
        var failures = new List<string>();
        for (int start = 4_800; start <= 6_600; start += 200)
        {
            double moving = 0;
            double still = 0;
            for (int i = 0; (i + 1) * SecondNm <= lengthNm; i++)
            {
                (LatLon Position, double AltitudeFt) here = path(i * SecondNm);
                (double North, double East) now = ComponentsAt(weather, here, start + i);
                still = Math.Max(still, Change(now, ComponentsAt(weather, here, start + i + 1)));
                moving = Math.Max(moving, Change(now, ComponentsAt(weather, path((i + 1) * SecondNm), start + i + 1)));
            }

            string figures = $"from {start} s: largest change moving {moving:F3} kt, still {still:F3} kt";
            _output.WriteLine(figures);
            Assert.True(still > 0.1, $"the wind does not gust: {figures}");
            if (moving > still + 1.0)
            {
                failures.Add(figures);
            }
        }

        Assert.True(failures.Count == 0, string.Join("; ", failures));
    }

    [Theory]
    [InlineData(Ksfo, Koak, 500)]
    [InlineData(Ksfo, Koak, 0)]
    [InlineData(KbfiGusting, KseaGusting, 0)]
    [InlineData(KbfiGusting, KseaGusting, 440)]
    public void BetweenTwoGustingStations_TheGustIsNotRedrawnOnTheWay(string first, string second, double altitudeFt)
    {
        string from = first[..4];
        string to = second[..4];
        WeatherProfile weather = LiveWeather([first, second], null, marked: true);

        AssertGustsLikeAFixedPosition(weather, Level(from, to, altitudeFt), GeoMath.DistanceNm(Airport(from), Airport(to)));
    }

    [Fact]
    public void DownAFinalBesideAGustingStation_TheGustIsNotRedrawnOnTheWay()
    {
        WeatherProfile weather = LiveWeather([KbfiGusting, KseaGusting], null, marked: true);

        AssertGustsLikeAFixedPosition(weather, Final("KSEA", "16L", 3), 3);
    }

    /// <summary>
    /// Between two opposed gusting stations the mean at the ground passes through calm, which neither gusts nor swings. The 28 kt
    /// level over it does: it borrows the stations' amplitudes, not the calm's.
    /// </summary>
    [Fact]
    public void OverACalmBetweenOpposedGustingStations_TheLevelAloftKeepsItsSwing()
    {
        WeatherProfile weather = LiveWeather(
            ["KOAK 161453Z 18012G20KT 10SM CLR 18/11 A2992", "KHWD 161454Z 36012G20KT 10SM CLR 18/11 A2992"],
            UniformGrid(36, 236),
            marked: true
        );
        LatLon koak = Airport("KOAK");
        LatLon khwd = Airport("KHWD");
        double lengthNm = GeoMath.DistanceNm(koak, khwd);
        double levelFt = WindInterpolator.PressureToIsaAltitudeFt(975);

        foreach (double altitudeFt in new[] { levelFt, 1_000, 500 })
        {
            WindPerturbationInputs At(double nm) =>
                WindInterpolator.GetSteadyWindAt(weather, new WindSamplePoint(Along(koak, khwd, nm), 0), altitudeFt).Inputs;

            double ends = Math.Min(At(0).HalfSpreadDeg, At(lengthNm).HalfSpreadDeg);
            double least = Enumerable.Range(0, (int)(lengthNm / 0.01)).Min(i => At(i * 0.01).HalfSpreadDeg);
            string figures = $"{altitudeFt:F0} ft: least half-spread {least:F2}, at the ends {ends:F2}";
            _output.WriteLine(figures);
            Assert.True(ends > 10, figures);
            Assert.True((altitudeFt < levelFt) || (least >= ends - 1e-9), figures);
        }
    }

    [Fact]
    public void GustsOfStationWeather_AreTimedByOneSpeedEverywhere()
    {
        WeatherProfile weather = LiveWeather([Ksfo, Koak, Ksql], null, marked: true);
        WeatherProfile noLayers = LiveWeather([Ksfo], null, marked: true);
        noLayers.WindLayers = [];
        WeatherProfile unmarked = LiveWeather([Ksfo], null, marked: false);

        static double? EddySpeedAt(WeatherProfile profile, string airport, double altitudeFt) =>
            WindInterpolator.GetSteadyWindAt(profile, new WindSamplePoint(Airport(airport), 0), altitudeFt).Inputs.EddySpeedKts;

        foreach (string airport in new[] { "KSFO", "KOAK", "KRNO" })
        {
            foreach (double altitudeFt in new[] { 0.0, 1_000, 5_000 })
            {
                Assert.Equal(16, EddySpeedAt(weather, airport, altitudeFt));
                Assert.Equal(10, EddySpeedAt(noLayers, airport, altitudeFt));
                Assert.Null(EddySpeedAt(unmarked, airport, altitudeFt));
            }
        }
    }
}
