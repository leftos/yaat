using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Weather;
using Yaat.Sim.Weather;

namespace Yaat.Sim.Tests;

/// <summary>
/// Weather marked with <see cref="WeatherProfile.WindDirectionsAreTrue"/> holds true wind directions: aircraft fly them as they
/// stand, the runway in use reads them turned magnetic and a re-issued METAR reports them unturned. Weather without the mark
/// behaves as it did before the mark existed.
/// </summary>
public sealed class WindTrueFrameTests
{
    private const double DegToRad = Math.PI / 180.0;
    private const double RadToDeg = 180.0 / Math.PI;

    private static readonly DateTime ModelDate = new(2026, 10, 14, 0, 0, 0, DateTimeKind.Utc);
    private static readonly LatLon Sfo = new(37.62, -122.38);
    private static readonly WindSamplePoint AtSfo = new(Sfo, MagneticDeclination.GetDeclination(Sfo, ModelDate));

    public WindTrueFrameTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static WeatherProfile Wind(double directionDeg, double speedKts, bool marked) =>
        new() { WindLayers = [new WindLayer { Direction = directionDeg, Speed = speedKts }], WindDirectionsAreTrue = marked };

    private static WeatherProfile GridWeather(bool marked)
    {
        WeatherProfile weather = GriddedWindSamplingTests.LayersWithGrid(GriddedWindSamplingTests.Field);
        weather.WindDirectionsAreTrue = marked;
        return weather;
    }

    private static T RoundTrip<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, RecordingJsonOptions.Default), RecordingJsonOptions.Default)!;

    // --- The mark ---

    private const string ProfileJson = """
        {"name":"Hand made","author":{"note":"kept"},"windLayers":[{"altitude":0,"direction":180,"speed":18,"color":"red"}]}
        """;

    private const string TimelineJson = """
        {"name":"Shift","author":"kept","periods":[
          {"startMinutes":0,"transitionMinutes":0,"windLayers":[{"altitude":0,"direction":180,"speed":10}]},
          {"startMinutes":10,"transitionMinutes":10,"windLayers":[{"altitude":0,"direction":220,"speed":20}]}
        ]}
        """;

    [Theory]
    [InlineData(ProfileJson)]
    [InlineData(TimelineJson)]
    public void Mark_SetsTheRootFieldAndKeepsEverythingElse(string json)
    {
        JsonObject marked = JsonNode.Parse(WindFrameMark.Mark(json))!.AsObject();

        Assert.True(marked["windDirectionsAreTrue"]!.GetValue<bool>());
        marked.Remove("windDirectionsAreTrue");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json), marked));
    }

    [Fact]
    public void Mark_ReplacesAnotherCasingOfTheField()
    {
        string marked = WindFrameMark.Mark("""{"WindDirectionsAreTrue":false,"windLayers":[],"WINDDIRECTIONSARETRUE":false}""");

        Assert.Equal("""{"windLayers":[],"windDirectionsAreTrue":true}""", marked);
        Assert.True(WindGridRegistryTests.ParseProfile(marked).WindDirectionsAreTrue);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("not json")]
    public void Mark_OnTextThatIsNoObject_Throws(string json) => Assert.ThrowsAny<JsonException>(() => WindFrameMark.Mark(json));

    [Fact]
    public void Mark_IsLeftOutOfTheJsonWhileFalse()
    {
        Assert.DoesNotContain(WindFrameMark.PropertyName, JsonSerializer.Serialize(Wind(180, 18, marked: false)), StringComparison.Ordinal);
        Assert.DoesNotContain(WindFrameMark.PropertyName, JsonSerializer.Serialize(new WeatherTimeline()), StringComparison.Ordinal);
        Assert.False(WindGridRegistryTests.ParseProfile(ProfileJson).WindDirectionsAreTrue);
    }

    [Theory]
    [InlineData(0)] // the first period
    [InlineData(15 * 60)] // half way through the transition
    [InlineData(30 * 60)] // past the transition
    public void Timeline_HandsItsMarkToEveryProfile(double elapsedSeconds)
    {
        WeatherTimeline marked = WeatherTimelineParser.Parse(WindFrameMark.Mark(TimelineJson)).Timeline!;
        WeatherTimeline unmarked = WeatherTimelineParser.Parse(TimelineJson).Timeline!;

        Assert.True(marked.GetWeatherAt(elapsedSeconds).WindDirectionsAreTrue);
        Assert.False(unmarked.GetWeatherAt(elapsedSeconds).WindDirectionsAreTrue);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mark_SurvivesASnapshot(bool marked)
    {
        SimulationEngine engine = LoadedEngine();
        engine.World.Weather = WindGridRegistryTests.ParseProfile(marked ? WindFrameMark.Mark(ProfileJson) : ProfileJson);

        SimulationEngine restored = LoadedEngine();
        restored.RestoreFromSnapshot(RoundTrip(engine.CaptureSnapshot()));

        Assert.Equal(marked, restored.World.Weather!.WindDirectionsAreTrue);
    }

    // --- The sampler ---

    [Fact]
    public void MarkedGrid_GivesAnAirborneSampleTheGridsTrueDirection()
    {
        IReadOnlyList<GriddedWindSample> column = GriddedWindSamplingTests.Field.SampleColumn(Sfo.Lat, Sfo.Lon)!;
        GriddedWindSample level = column.First(l => l.AltitudeFt > 10_000);

        WindAtAltitude wind = WindInterpolator.GetWindAt(GridWeather(marked: true), AtSfo, level.AltitudeFt, 0, 0);

        Assert.InRange(GeoMath.AbsBearingDifference(level.DirectionTrueDeg, wind.DirectionDeg), 0, 1e-6);
        Assert.Equal(level.SpeedKts, wind.SpeedKts, 6);
    }

    [Fact]
    public void TrueGridMean_TurnsTheSurfaceLayerOnlyWithoutTheMark()
    {
        Assert.Equal(280, WindInterpolator.GetGriddedMeanWindTrueAt(GridWeather(marked: true), AtSfo, 0)!.Value.DirectionDeg);
        Assert.Equal(
            280 + AtSfo.DeclinationDeg,
            WindInterpolator.GetGriddedMeanWindTrueAt(GridWeather(marked: false), AtSfo, 0)!.Value.DirectionDeg,
            9
        );
    }

    [Fact]
    public void MarkedWindFrom180At18_OnKsfo19L_IsEightPointFourKnotsOfCrosswind() =>
        Assert.InRange(CrosswindOnKsfo19L(Wind(180, 18, marked: true)), 8.3, 8.5);

    /// <summary>Live weather as the client sends it for this METAR, read as the server reads it.</summary>
    [Fact]
    public void LiveWeatherOfKsfo18018Kt_OnKsfo19L_IsEightPointFourKnotsOfCrosswind()
    {
        const string metar = "METAR KSFO 161456Z 18018KT 10SM FEW010 18/11 A3000";
        MetarParser.ParsedMetar report = MetarParser.Parse(metar)!;
        var live = new WeatherProfile
        {
            Id = "live",
            ArtccId = "ZOA",
            Name = "Live Weather (14:56Z)",
            WindLayers =
            [
                new WindLayer
                {
                    Id = "surface",
                    Direction = report.WindDirectionDeg!.Value,
                    Speed = report.WindSpeedKts!.Value,
                },
            ],
            Metars = [metar],
            WindDirectionsAreTrue = true,
        };

        WeatherProfile received = WeatherTimelineParser.Parse(JsonSerializer.Serialize(live)).Profile!;

        Assert.InRange(CrosswindOnKsfo19L(received), 8.3, 8.5);
    }

    private static double CrosswindOnKsfo19L(WeatherProfile weather)
    {
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("KSFO", "19L")!;
        var aircraft = new AircraftState
        {
            Callsign = "TEST01",
            AircraftType = "B738",
            Position = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = runway.ElevationFt,
            IsOnGround = true,
        };

        FlightPhysics.Update(aircraft, 1.0, null, weather, simTimeSeconds: 0);

        double heading = runway.TrueHeading.Degrees * DegToRad;
        return Math.Abs((aircraft.WindComponents.E * Math.Cos(heading)) - (aircraft.WindComponents.N * Math.Sin(heading)));
    }

    [Fact]
    public void HeadingNorthTrue_InAMarkedWindFrom090_DriftsDueWest()
    {
        AircraftState still = NorthboundOverSfo();
        AircraftState drifting = NorthboundOverSfo();
        for (int second = 0; second < 60; second++)
        {
            FlightPhysics.Update(still, 1.0, null, Wind(90, 0, marked: true), second);
            FlightPhysics.Update(drifting, 1.0, null, Wind(90, 30, marked: true), second);
        }

        double westNm = (still.Position.Lon - drifting.Position.Lon) * 60.0 * Math.Cos(Sfo.Lat * DegToRad);
        Assert.InRange(westNm, 0.49, 0.51);
        Assert.Equal(still.Position.Lat, drifting.Position.Lat, 6);
    }

    private static AircraftState NorthboundOverSfo() =>
        new()
        {
            Callsign = "TEST01",
            AircraftType = "B738",
            Position = Sfo,
            TrueHeading = new TrueHeading(360),
            TrueTrack = new TrueHeading(360),
            Altitude = 10_000,
            IndicatedAirspeed = 250,
        };

    [Theory]
    [InlineData(8_000)]
    [InlineData(17_500)]
    [InlineData(33_000)]
    public void UnmarkedSamples_AreTodaysToTheLastBit(double altitudeFt)
    {
        // Above the variability taper, so the mean is the whole wind. Layers: the authored numbers lerped as they stand.
        WeatherProfile weather = GridWeather(marked: false);
        int high = weather.WindLayers.FindIndex(l => l.Altitude >= altitudeFt);
        (WindLayer a, WindLayer b) = (weather.WindLayers[high - 1], weather.WindLayers[high]);
        Assert.Equal(
            Lerp((a.Altitude, a.Direction, a.Speed), (b.Altitude, b.Direction, b.Speed), altitudeFt),
            WindInterpolator.GetWindAt(weather, altitudeFt, 0, 0)
        );

        // Grid: its true levels each turned magnetic, then lerped.
        List<GriddedWindSample> column = [.. GriddedWindSamplingTests.Field.SampleColumn(Sfo.Lat, Sfo.Lon)!];
        int above = column.FindIndex(l => l.AltitudeFt >= altitudeFt);
        Assert.Equal(
            Lerp(MagneticLevel(column[above - 1]), MagneticLevel(column[above]), altitudeFt),
            WindInterpolator.GetWindAt(weather, AtSfo, altitudeFt, 0, 0)
        );
    }

    private static (double AltitudeFt, double DirectionDeg, double SpeedKts) MagneticLevel(GriddedWindSample sample) =>
        (sample.AltitudeFt, MagneticDeclination.NormalizeDeg(sample.DirectionTrueDeg - AtSfo.DeclinationDeg), sample.SpeedKts);

    private static WindAtAltitude Lerp(
        (double AltitudeFt, double DirectionDeg, double SpeedKts) low,
        (double AltitudeFt, double DirectionDeg, double SpeedKts) high,
        double altitudeFt
    )
    {
        double t = (altitudeFt - low.AltitudeFt) / (high.AltitudeFt - low.AltitudeFt);
        double lowRad = low.DirectionDeg * DegToRad;
        double highRad = high.DirectionDeg * DegToRad;
        double north = Math.Cos(lowRad) + (t * (Math.Cos(highRad) - Math.Cos(lowRad)));
        double east = Math.Sin(lowRad) + (t * (Math.Sin(highRad) - Math.Sin(lowRad)));
        double direction = Math.Atan2(east, north) * RadToDeg;
        return new WindAtAltitude(direction < 0 ? direction + 360.0 : direction, low.SpeedKts + (t * (high.SpeedKts - low.SpeedKts)));
    }

    // --- The magnetic and METAR readers ---

    private static string ReissuedAtKsfo(WindLayer layer, bool marked)
    {
        var weather = new WeatherProfile
        {
            Metars = ["KSFO 011840Z 09005KT 10SM CLR 18/12 A2992"],
            WindLayers = [layer],
            WindDirectionsAreTrue = marked,
        };
        var issuer = new MetarIssuer(weather, new DateTime(2026, 6, 1, 18, 40, 0, DateTimeKind.Utc), 0, Locate);
        Assert.True(issuer.Tick(13 * 60, weather, Locate));
        return Assert.Single(issuer.Reports);

        static (double Lat, double Lon)? Locate(string station) => NavigationDatabase.Instance.GetAirportPosition(station);
    }

    [Fact]
    public void MarkedLayer_IsReissuedAsItStands()
    {
        Assert.Contains(" 18012KT ", ReissuedAtKsfo(new WindLayer { Direction = 180, Speed = 12 }, marked: true), StringComparison.Ordinal);
        Assert.Contains(" 19012KT ", ReissuedAtKsfo(new WindLayer { Direction = 180, Speed = 12 }, marked: false), StringComparison.Ordinal);
    }

    [Fact]
    public void MarkedLayer_ReissuesItsVariableArcAsItStands()
    {
        var layer = new WindLayer
        {
            Direction = 210,
            Speed = 15,
            DirectionVariabilityDeg = 35,
        };

        Assert.Contains(" 180V250 ", ReissuedAtKsfo(layer, marked: true), StringComparison.Ordinal);
        Assert.Contains(" 190V260 ", ReissuedAtKsfo(layer, marked: false), StringComparison.Ordinal);
    }

    /// <summary>
    /// KSFO's 19 ends lie near 195° magnetic and its 28 ends near 285°, so 250° splits them: read as true it is about 237°
    /// magnetic, nearer the 19s; read as magnetic it is nearer the 28s.
    /// </summary>
    [Theory]
    [InlineData(true, "19")]
    [InlineData(false, "28")]
    public void WindFrom250At15_AtKsfo_PicksTheRunwayInUseInItsOwnFrame(bool marked, string expectedNumber)
    {
        IReadOnlyList<RunwayInfo> runways = RunwayOccupancy.AirportRunways("KSFO");
        foreach (RunwayInfo r in runways)
        {
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"{r.Id.End1} {RunwayInUseResolver.MagneticHeadingOf(r, r.Id.End1, ModelDate):F2}M {r.TrueHeading1.Degrees:F2}T, "
                    + $"{r.Id.End2} {RunwayInUseResolver.MagneticHeadingOf(r, r.Id.End2, ModelDate):F2}M {r.TrueHeading2.Degrees:F2}T"
            );
        }

        RunwayUseDecision? decision = RunwayInUseResolver.Resolve("KSFO", null, Wind(250, 15, marked), runways, ModelDate);

        Assert.StartsWith(expectedNumber, decision!.PrimaryDepartureRunway, StringComparison.Ordinal);
    }

    // --- The aircraft's flag ---

    [Fact]
    public void FlownAircraft_CarriesTheFrameOfTheWeatherItsWindCameFrom()
    {
        AircraftState aircraft = NorthboundOverSfo();

        FlightPhysics.Update(aircraft, 1.0, null, Wind(90, 30, marked: true), simTimeSeconds: 0);
        Assert.True(aircraft.WindComponentsAreTrue);

        FlightPhysics.Update(aircraft, 1.0, null, Wind(90, 30, marked: false), simTimeSeconds: 1);
        Assert.False(aircraft.WindComponentsAreTrue);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LiveTrafficShadow_CarriesTheFrameOfTheWeatherItsWindCameFrom(bool marked)
    {
        AircraftState shadow = LiveTrafficKinematics.CreateShadow(
            "UAL123",
            "B738",
            new LiveTrafficSample(0, Sfo.Lat, Sfo.Lon, 10_000, 250, 90, 0, LiveTrafficSource.Stars, 4521),
            new AircraftFlightPlan
            {
                HasFlightPlan = true,
                Departure = "KSFO",
                Destination = "KLAX",
            }
        );
        SimulationEngine engine = LoadedEngine();
        engine.World.Weather = Wind(90, 30, marked);
        engine.World.AddAircraft(shadow);

        engine.TickOneSecond();

        Assert.NotEqual((0.0, 0.0), shadow.WindComponents);
        Assert.Equal(marked, shadow.WindComponentsAreTrue);
    }

    [Fact]
    public void AircraftFlag_SurvivesASnapshot_AndIsLeftOutWhileFalse()
    {
        AircraftState aircraft = NorthboundOverSfo();
        aircraft.WindComponentsAreTrue = true;
        Assert.True(AircraftState.FromSnapshot(RoundTrip(aircraft.ToSnapshot()), null).WindComponentsAreTrue);

        aircraft.WindComponentsAreTrue = false;
        string json = JsonSerializer.Serialize(aircraft.ToSnapshot(), RecordingJsonOptions.Default);
        Assert.DoesNotContain(nameof(AircraftSnapshotDto.WindComponentsAreTrue), json, StringComparison.OrdinalIgnoreCase);
        Assert.False(AircraftState.FromSnapshot(RoundTrip(aircraft.ToSnapshot()), null).WindComponentsAreTrue);
    }

    private static SimulationEngine LoadedEngine()
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(WindGridRegistryTests.AirborneNearOakScenarioJson, 1, ModelDate);
        return engine;
    }
}
