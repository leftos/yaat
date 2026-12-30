using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.Helpers.FollowTestHelpers;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// An arrival flies the approach speed for the wind its own airport reports, and everything that predicts or limits that speed (the
/// arrival generator, the follower's floor, a forced landing, the exit forecast) reads the same wind.
/// </summary>
public sealed class LandingWindApproachSpeedTests
{
    private const string Callsign = "UAL463";
    private const string B738 = "B738";
    private const double SpawnNm = 4;

    /// <summary>Inside the distance at which the last stage of the speed schedule sets Vapp.</summary>
    private const double ConfiguredNm = 1.5;

    private const int TickLimitSeconds = 180;

    private readonly ITestOutputHelper _output;

    public LandingWindApproachSpeedTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    private static WeatherProfile Weather(bool marked, params string[] metars) => SurfaceWindFieldTests.LiveWeather([.. metars], null, marked);

    private static WeatherProfile BayWeather() => Weather(true, SurfaceWindFieldTests.Ksfo, SurfaceWindFieldTests.Koak, SurfaceWindFieldTests.Ksql);

    private static ShortFinalArrival.Spawned Spawn(string airport, string designator, string type, WeatherProfile weather)
    {
        ShortFinalArrival.Spawned? spawned = ShortFinalArrival.SpawnClearedToLand(airport, designator, type, Callsign, SpawnNm);
        Assert.True(spawned is not null, $"the {airport} layout is missing");
        spawned.Engine.World.Weather = weather;
        return spawned;
    }

    /// <summary>
    /// The last speed the aircraft targeted before short final, which it has reached there: a reached target is cleared.
    /// </summary>
    private static double FlownVappKts(SimulationEngine engine, AircraftState aircraft, RunwayInfo runway)
    {
        double? targetKts = null;
        for (int i = 0; (i < TickLimitSeconds) && (GeoMath.DistanceNm(aircraft.Position, Threshold(runway)) > ConfiguredNm); i++)
        {
            engine.TickOneSecond();
            targetKts = aircraft.Targets.TargetSpeed ?? targetKts;
        }

        Assert.InRange(GeoMath.DistanceNm(aircraft.Position, Threshold(runway)), 0, ConfiguredNm);
        Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);
        Assert.NotNull(targetKts);
        Assert.Equal(targetKts.Value, aircraft.IndicatedAirspeed, 1.0);
        return targetKts.Value;
    }

    /// <summary>
    /// KSFO's 18018G29KT gives 19L half of 15.9 kt of headwind and 11 kt of gust; KOAK's 14017G25KT is a tailwind on runway 30, which
    /// leaves the 8 kt of gust.
    /// </summary>
    [Theory]
    [InlineData("SFO", "19L", 18.95)]
    [InlineData("OAK", "30", 8.0)]
    public void B738OnFinal_FliesVappForItsOwnAirportsWind(string airport, string designator, double additiveKts)
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = Spawn(airport, designator, B738, BayWeather());

        double flownKts = FlownVappKts(engine, aircraft, runway);

        double bareKts = AircraftPerformance.ApproachSpeed(B738, AircraftCategory.Jet);
        _output.WriteLine($"{airport} {designator} (true {runway.TrueHeading.Degrees:F1}): {flownKts:F2} kt over {bareKts:F2} kt");
        Assert.Equal(additiveKts, flownKts - bareKts, 0.1);
    }

    public enum Reader
    {
        Generator,
        FollowerFloor,
        ForcedLanding,
    }

    /// <summary>Each other reader of the final approach speed gives the figure the phase flies for the same aircraft and runway.</summary>
    [Theory]
    [InlineData(Reader.Generator, "SFO", "19L", "B738")]
    [InlineData(Reader.Generator, "SFO", "19L", "C172")]
    [InlineData(Reader.Generator, "OAK", "30", "B738")]
    [InlineData(Reader.Generator, "OAK", "30", "C172")]
    [InlineData(Reader.FollowerFloor, "SFO", "19L", "B738")]
    [InlineData(Reader.FollowerFloor, "SFO", "19L", "C172")]
    [InlineData(Reader.FollowerFloor, "OAK", "30", "B738")]
    [InlineData(Reader.FollowerFloor, "OAK", "30", "C172")]
    [InlineData(Reader.ForcedLanding, "SFO", "19L", "B738")]
    [InlineData(Reader.ForcedLanding, "SFO", "19L", "C172")]
    [InlineData(Reader.ForcedLanding, "OAK", "30", "B738")]
    [InlineData(Reader.ForcedLanding, "OAK", "30", "C172")]
    public void EveryReader_GivesTheSpeedThePhaseFlies(Reader reader, string airport, string designator, string type)
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = Spawn(airport, designator, type, BayWeather());
        double flownKts = FlownVappKts(engine, aircraft, runway);

        double readKts = reader switch
        {
            Reader.Generator => engine.TowerFinalApproachSpeedKts(aircraft, runway),
            Reader.FollowerFloor => AirborneFollowHelper.PreFinalSpacingFloorKts(Context(engine, aircraft, runway)),
            _ => ForcedLandingTargetKts(Context(engine, aircraft, runway), runway),
        };

        Assert.True(flownKts > AircraftPerformance.ApproachSpeed(type, AircraftCategorization.Categorize(type)), "the row exercises the additive");
        Assert.Equal(flownKts, readKts, 6);
    }

    private static double ForcedLandingTargetKts(PhaseContext ctx, RunwayInfo runway)
    {
        ForcedLandingProfile.ApplyAirborneGuidance(ctx, Threshold(runway), runway.TrueHeading, runway.ElevationFt);
        return ctx.Targets.TargetSpeed!.Value;
    }

    private static PhaseContext Context(SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) =>
        new()
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = AircraftCategorization.Categorize(aircraft.AircraftType),
            DeltaSeconds = 1.0,
            Runway = runway,
            FieldElevation = runway.ElevationFt,
            GroundLayout = aircraft.Ground.Layout,
            Logger = NullLogger.Instance,
            Weather = engine.World.Weather,
        };

    /// <summary>The landing plan's Vref carries the gust part of the landing airport's report: 11 kt at KSFO, 8 kt at KOAK.</summary>
    [Theory]
    [InlineData("SFO", "19L", "B738", 11)]
    [InlineData("SFO", "19L", "C172", 5.5)]
    [InlineData("OAK", "30", "B738", 8)]
    [InlineData("OAK", "30", "C172", 4)]
    public void LandingPlan_VrefCarriesTheAirportsGustPart(string airport, string designator, string type, double gustPartKts)
    {
        (_, AircraftState aircraft, RunwayInfo runway) = Spawn(airport, designator, type, BayWeather());
        AircraftCategory category = AircraftCategorization.Categorize(type);
        LatLon threshold = Threshold(runway);
        var geometry = new LandingPhase.LandingGeometry(runway.ElevationFt, runway.TrueHeading, threshold.Lat, threshold.Lon);

        LandingPlan plan = LandingPhase.BuildPlan(aircraft, category, BayWeather(), geometry);

        Assert.Equal(CategoryPerformance.ApproachSpeed(category) + gustPartKts, plan.Vref, 3);
    }

    /// <summary>
    /// The landing's stabilization gate for a C172 on runway 30: 1.3 times the approach speed plus half of KOAK's 8 kt of gust. A
    /// knot over it goes around, a knot under it lands on.
    /// </summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(-1, false)]
    public void StabilizationGate_LimitsTheC172ByItsAirportsWind(double overLimitKts, bool goesAround)
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = Spawn("OAK", "30", "C172", BayWeather());
        double limitKts = 1.3 * (AircraftPerformance.ApproachSpeed("C172", AircraftCategory.Piston) + 4);
        aircraft.Position = Threshold(runway);
        aircraft.Altitude = runway.ElevationFt + 25;
        aircraft.IndicatedAirspeed = limitKts + overLimitKts;
        var landing = new LandingPhase();
        aircraft.Phases = new PhaseList { AssignedRunway = runway, LandingClearance = ClearanceType.ClearedToLand };
        aircraft.Phases.Add(landing);
        PhaseContext ctx = Context(engine, aircraft, runway);
        aircraft.Phases.Start(ctx);

        landing.OnTick(ctx);
        landing.OnTick(ctx);

        Assert.Equal(goesAround, landing.CurrentState == LandingPhase.State.GoAround);
    }

    /// <summary>
    /// A B738 over San Carlos assigned OAK 30 is judged by KOAK's 8 kt of gust; with no runway by the report nearest it, KSQL's, which
    /// has none. The overtake is structural past 10 kt over the lead.
    /// </summary>
    [Theory]
    [InlineData(true, 8)]
    [InlineData(false, 0)]
    public void StructuralOvertake_JudgesTheFollowerByItsLandingWind(bool runwayAssigned, double gustPartKts)
    {
        (SimulationEngine engine, AircraftState follower, RunwayInfo runway) = Spawn("OAK", "30", B738, BayWeather());
        follower.Position = SurfaceWindFieldTests.Airport("KSQL");
        follower.Phases = runwayAssigned ? new PhaseList { AssignedRunway = runway } : null;
        PhaseContext ctx = Context(engine, follower, runway);
        double followerKts = AircraftPerformance.ApproachSpeed(B738, AircraftCategory.Jet) + gustPartKts;
        double breakEvenKts = followerKts - AirborneFollowHelper.StructuralOvertakeMarginKts;

        Assert.True(AirborneFollowHelper.IsStructuralOvertake(ctx, Lead(breakEvenKts - 1)));
        Assert.False(AirborneFollowHelper.IsStructuralOvertake(ctx, Lead(breakEvenKts + 1)));
    }

    private static AircraftState Lead(double iasKts) =>
        new()
        {
            Callsign = "LEAD",
            AircraftType = B738,
            IndicatedAirspeed = iasKts,
        };

    /// <summary>
    /// A steady 35 kt on 19L puts half its headwind on a B350 and nothing on the BE20 ahead, so the B350 cannot slow to it although
    /// their bare approach speeds are close. Two B738s add the same. Without a runway there is no headwind to add. On final
    /// throughout, where the follower flies Vapp.
    /// </summary>
    [Theory]
    [InlineData("B350", "BE20", true, true)]
    [InlineData("B350", "BE20", false, false)]
    [InlineData("B738", "B738", true, false)]
    [InlineData("B738", "B738", false, false)]
    public void StructuralOvertake_CountsTheFollowersHeadwindPart(string type, string leadType, bool runwayAssigned, bool overtakes)
    {
        WeatherProfile weather = Weather(true, "KSFO 161456Z 18035KT 10SM FEW010 18/11 A3000");
        (SimulationEngine engine, AircraftState follower, RunwayInfo runway) = Spawn("SFO", "19L", type, weather);
        Assert.IsType<FinalApproachPhase>(follower.Phases!.CurrentPhase);
        follower.Phases = runwayAssigned ? follower.Phases : null;
        double leadKts = AircraftPerformance.FinalApproachSpeedKts(
            leadType,
            AircraftCategorization.Categorize(leadType),
            LandingWind.At(weather, runway),
            runway.TrueHeading.Degrees
        );
        double bareKts = AircraftPerformance.ApproachSpeed(type, AircraftCategorization.Categorize(type));
        Assert.True(bareKts <= leadKts + AirborneFollowHelper.StructuralOvertakeMarginKts, $"{type} {bareKts:F1} kt, lead {leadKts:F1} kt");

        Assert.Equal(overtakes, AirborneFollowHelper.IsStructuralOvertake(Context(engine, follower, runway), Lead(leadKts)));
    }

    /// <summary>
    /// A B738 on final behind one flying its bare approach speed, below its own Vapp: an overtake. The follower will not fly below
    /// Vapp there, 15 kt over the lead in this wind, whatever the lead ought to fly.
    /// </summary>
    [Fact]
    public void StructuralOvertake_OnFinal_BehindALeadBelowItsOwnVapp()
    {
        WeatherProfile weather = Weather(true, "KSFO 161456Z 18035KT 10SM FEW010 18/11 A3000");
        (SimulationEngine engine, AircraftState follower, RunwayInfo runway) = Spawn("SFO", "19L", B738, weather);
        Assert.IsType<FinalApproachPhase>(follower.Phases!.CurrentPhase);

        AircraftState lead = Lead(AircraftPerformance.ApproachSpeed(B738, AircraftCategory.Jet));

        Assert.True(AirborneFollowHelper.IsStructuralOvertake(Context(engine, follower, runway), lead));
    }

    private static TouchdownForecast Forecast(WeatherProfile weather)
    {
        (_, AircraftState aircraft, _) = Spawn("SFO", "19L", B738, weather);
        return Assert.IsType<TouchdownForecast>(FinalApproachExitForecast.ProjectTouchdown(aircraft, aircraft.Ground.Layout, weather, 0));
    }

    /// <summary>KSFO's own headwind shortens the forecast flare and slows the wheels, against a report of the same speed from behind.</summary>
    [Fact]
    public void ExitForecast_MarkedWeather_FollowsTheAirportsWind()
    {
        TouchdownForecast headwind = Forecast(Weather(true, "KSFO 161456Z 21018KT 10SM FEW010 18/11 A3000"));
        TouchdownForecast tailwind = Forecast(Weather(true, "KSFO 161456Z 03018KT 10SM FEW010 18/11 A3000"));

        _output.WriteLine($"headwind {headwind}, tailwind {tailwind}");
        Assert.InRange(tailwind.WheelSpeedKts - headwind.WheelSpeedKts, 25, 45);
        Assert.True(headwind.AlongFt < tailwind.AlongFt, $"{headwind.AlongFt:F0} ft against {tailwind.AlongFt:F0} ft");
    }

    /// <summary>Without the mark the forecast reads the layers, whatever the airport reports: the figures it gave before stations counted.</summary>
    [Theory]
    [InlineData("KSFO 161456Z 21018KT 10SM FEW010 18/11 A3000")]
    [InlineData("KSFO 161456Z 03018KT 10SM FEW010 18/11 A3000")]
    public void ExitForecast_UnmarkedWeather_IsUnchanged(string metar)
    {
        TouchdownForecast forecast = Forecast(Weather(false, metar));

        _output.WriteLine($"{forecast.AlongFt:R} ft, {forecast.WheelSpeedKts:R} kt");
        Assert.Equal(1110.503, forecast.AlongFt, 3);
        Assert.Equal(135.968, forecast.WheelSpeedKts, 3);
    }
}
