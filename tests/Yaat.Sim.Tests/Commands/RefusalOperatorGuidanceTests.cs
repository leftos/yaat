using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// A refusal about YAAT's own command forms is operator guidance: shown in the terminal only, never voiced by the solo
/// pilot as an "unable". HPP and HFIX on an airplane, and FOLLOW without a traffic-in-sight report, are such refusals —
/// their wording is the instructor's to read, not the pilot's to say. Real navdata, SUNOL for the HFIX fix, and each
/// command runs through <see cref="SimulationEngine.SendCommand"/>, so the engine's dispatch path is under test too.
/// </summary>
public sealed class RefusalOperatorGuidanceTests(ITestOutputHelper output)
{
    private const string Subject = "N3056";
    private const string Traffic = "LEAD1";
    private const string HppRefusal = "HPP (hover) requires a helicopter — use HPPL or HPPR for 360s";
    private const string HfixRefusal = "HFIX (hover) requires a helicopter — use HFIXL or HFIXR for holding turns";
    private const string TrafficNotInSight = "Traffic not in sight — issue RTIS first";

    [Fact]
    public void Hpp_OnAnAirplane_IsOperatorGuidance()
    {
        SimulationEngine engine = Build();

        CommandResult result = engine.SendCommand(Subject, "HPP");

        Assert.False(result.Success, result.Message);
        Assert.True(result.IsOperatorGuidance, $"'{HppRefusal}' is operator guidance, not something a pilot can be unable to do");
        Assert.Equal(HppRefusal, result.Message);
    }

    [Fact]
    public void Hfix_OnAnAirplane_IsOperatorGuidance()
    {
        SimulationEngine engine = Build();

        CommandResult result = engine.SendCommand(Subject, "HFIX SUNOL");

        Assert.False(result.Success, result.Message);
        Assert.True(result.IsOperatorGuidance, $"'{HfixRefusal}' is operator guidance, not something a pilot can be unable to do");
        Assert.Equal(HfixRefusal, result.Message);
    }

    [Fact]
    public void Follow_WithoutTrafficInSight_IsOperatorGuidance()
    {
        SimulationEngine engine = Build();

        CommandResult result = engine.SendCommand(Subject, $"FOLLOW {Traffic}");

        Assert.False(result.Success, result.Message);
        Assert.True(result.IsOperatorGuidance, $"'{TrafficNotInSight}' is operator guidance, not something a pilot can be unable to do");
        Assert.Equal(TrafficNotInSight, result.Message);
    }

    /// <summary>An airborne C172 over the OAK final with its traffic three miles ahead.</summary>
    private SimulationEngine Build()
    {
        TestVnasData.EnsureInitialized();
        Assert.NotNull(TestVnasData.NavigationDb);
        SimLogBuilder.CreateForTest(output).InitializeSimLog();

        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-refusal-operator-guidance",
                ScenarioName = "Refusal Operator Guidance",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
            },
        };
        engine.World.AddAircraft(Airborne(Subject, milesFromThreshold: 6.0, altitude: 3000));
        engine.World.AddAircraft(Airborne(Traffic, milesFromThreshold: 3.0, altitude: 2500));
        return engine;
    }

    private static AircraftState Airborne(string callsign, double milesFromThreshold, double altitude)
    {
        RunwayInfo? rwy = NavigationDatabase.Instance.GetRunway("OAK", "30");
        Assert.NotNull(rwy);
        double reciprocal = (rwy.TrueHeading.Degrees + 180) % 360;
        (double lat, double lon) = GeoMath.ProjectPointRaw(rwy.ThresholdLatitude, rwy.ThresholdLongitude, reciprocal, milesFromThreshold);
        return new AircraftState
        {
            Callsign = callsign,
            AircraftType = "C172",
            Position = new LatLon(lat, lon),
            TrueHeading = rwy.TrueHeading,
            TrueTrack = rwy.TrueHeading,
            Altitude = altitude,
            IndicatedAirspeed = 110,
            IsOnGround = false,
            HasMadeInitialContact = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "OAK",
                Destination = "OAK",
                FlightRules = "VFR",
                Altitude = PlannedAltitude.Vfr((int)altitude),
            },
        };
    }
}
