using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.LiveTraffic;

/// <summary>
/// Conflict-alert policy for live-traffic shadows: never shadow↔shadow; shadow↔simulated only when the shadow is
/// IFR, not coasting, and not in an approach corridor; <c>CASUP</c> toggles the pair's active STARS alert from either side.
/// An Unknown-rules shadow never joins a STARS pair; on ERAM an unowned one is a Mode C intruder candidate against a
/// tracked simulated aircraft, at or above the intruder-alert floor, with a sample at most 30 s old.
/// </summary>
public class LiveTrafficConflictAlertTests
{
    private static readonly LatLon A = new(37.80, -122.00);
    private static readonly LatLon B = new(37.81, -122.00);

    public LiveTrafficConflictAlertTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static AircraftState Simulated(string callsign, LatLon pos) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = pos,
            Altitude = 4_500,
            IndicatedAirspeed = 250,
            TrueHeading = new TrueHeading(0),
            TrueTrack = new TrueHeading(0),
            Transponder = new AircraftTransponder
            {
                Code = 4521,
                AssignedCode = 4521,
                Mode = "C",
            },
            FlightPlan = new AircraftFlightPlan { HasFlightPlan = true, FlightRules = "IFR" },
            Track = new AircraftTrack(),
        };

    private static AircraftState Shadow(string callsign, LatLon pos, bool ifr) =>
        LiveTrafficKinematics.CreateShadow(
            callsign,
            "B738",
            new LiveTrafficSample(0, pos.Lat, pos.Lon, 4_500, 240, 0, 0, LiveTrafficSource.Stars, ifr ? 4522u : 1200u),
            ifr
                ? new AircraftFlightPlan { HasFlightPlan = true, FlightRules = "IFR" }
                : new AircraftFlightPlan { HasFlightPlan = false, FlightRules = "VFR" }
        );

    private static AircraftState UnknownShadow(string callsign, LatLon pos, bool withPlan) =>
        LiveTrafficKinematics.CreateShadow(
            callsign,
            "B738",
            new LiveTrafficSample(0, pos.Lat, pos.Lon, 4_500, 240, 0, 0, LiveTrafficSource.Stars, 4522u),
            new AircraftFlightPlan { HasFlightPlan = withPlan, FlightRules = AircraftFlightPlan.UnknownRules }
        );

    private static readonly TrackOwner Sector44 = TrackOwner.CreateEram("ZOA_44_CTR", "ZOA", "44");

    private static readonly DateTime SessionStart = new(2026, 9, 27, 12, 0, 0, DateTimeKind.Utc);

    private const string EramScenarioJson = """
        {
          "id": "eram-unknown-shadow",
          "name": "ERAM Unknown-rules shadow",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "AAL100",
              "aircraftType": "B738",
              "transponderMode": "C",
              "startingConditions": {
                "type": "Coordinates",
                "coordinates": { "lat": 37.80, "lon": -122.30 },
                "altitude": 20000,
                "heading": 90,
                "speed": 250
              },
              "flightplan": {
                "rules": "IFR",
                "departure": "KOAK",
                "destination": "KLAX",
                "cruiseAltitude": 20000,
                "cruiseSpeed": 250,
                "route": "",
                "remarks": "",
                "aircraftType": "B738"
              }
            }
          ]
        }
        """;

    /// <summary>
    /// An engine holding AAL100 tracked by an ERAM sector and an Unknown-rules shadow LIVE1 alongside it, both at
    /// <paramref name="altitudeFeet"/>: inside minima, before any conflict pass.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Shadow) LoadEramWithUnknownShadow(double altitudeFeet, bool withPlan)
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        List<string> warnings = engine.LoadScenario(EramScenarioJson, 42, SessionStart);
        Assert.DoesNotContain(warnings, w => w.Contains("error", StringComparison.OrdinalIgnoreCase));
        AircraftState sim = engine.FindAircraft("AAL100")!;
        sim.Track.Owner = Sector44;
        sim.Altitude = altitudeFeet;

        AircraftState shadow = UnknownShadow("LIVE1", new LatLon(37.80, -122.29), withPlan);
        shadow.Altitude = altitudeFeet;
        engine.World.AddAircraft(shadow);
        return (engine, shadow);
    }

    /// <summary>A plan-less, unowned shadow with <paramref name="rules"/> squawking <paramref name="code"/>.</summary>
    private static AircraftState PlanlessShadow(string callsign, LatLon pos, string rules, uint code) =>
        LiveTrafficKinematics.CreateShadow(
            callsign,
            "B738",
            new LiveTrafficSample(0, pos.Lat, pos.Lon, 4_500, 240, 0, 0, LiveTrafficSource.Stars, code),
            new AircraftFlightPlan { HasFlightPlan = false, FlightRules = rules }
        );

    /// <summary>An engine holding AAL100 tracked by an ERAM sector at 20,000 ft and <paramref name="shadow"/> alongside it.</summary>
    private static SimulationEngine LoadEramWith(AircraftState shadow)
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        List<string> warnings = engine.LoadScenario(EramScenarioJson, 42, SessionStart);
        Assert.DoesNotContain(warnings, w => w.Contains("error", StringComparison.OrdinalIgnoreCase));
        AircraftState sim = engine.FindAircraft("AAL100")!;
        sim.Track.Owner = Sector44;
        sim.Altitude = 20_000;
        shadow.Altitude = 20_000;
        engine.World.AddAircraft(shadow);
        return engine;
    }

    private static List<ConflictAlertDetector.ConflictPair> Detect(params AircraftState[] aircraft) =>
        ConflictAlertDetector.Detect([.. aircraft], new ConflictAlertContext([], []));

    [Fact]
    public void TwoShadows_NeverAlert()
    {
        Assert.Empty(Detect(Shadow("LIVE1", A, ifr: true), Shadow("LIVE2", B, ifr: true)));
        Assert.Empty(EramConflictDetector.Detect([Shadow("LIVE1", A, ifr: true), Shadow("LIVE2", B, ifr: true)], new HashSet<string>()));
    }

    [Fact]
    public void IfrShadowAndSimulated_Alert()
    {
        ConflictAlertDetector.ConflictPair pair = Assert.Single(Detect(Shadow("LIVE1", B, ifr: true), Simulated("SIM1", A)));
        Assert.Equal("LIVE1", pair.CallsignA);
    }

    [Fact]
    public void VfrShadow_DoesNotAlert() => Assert.Empty(Detect(Shadow("LIVE1", B, ifr: false), Simulated("SIM1", A)));

    [Fact]
    public void CoastingShadow_DoesNotAlert()
    {
        AircraftState shadow = Shadow("LIVE1", B, ifr: true);
        shadow.LiveTraffic!.IsCoasting = true;

        Assert.Empty(Detect(shadow, Simulated("SIM1", A)));
    }

    [Fact]
    public void ShadowWithAnOldObservation_DoesNotAlert()
    {
        // An en-route observation delivered ~50 s behind: the projection error rivals the separation standard.
        AircraftState shadow = Shadow("LIVE1", B, ifr: true);
        shadow.LiveTraffic!.SecondsSinceSample = ConflictAlertDetector.ShadowCaMaxSampleAgeSeconds + 1;

        Assert.Empty(Detect(shadow, Simulated("SIM1", A)));
    }

    [Fact]
    public void Casup_SuppressesThePair_FromEitherSide_AndToggles()
    {
        AircraftState shadow = Shadow("LIVE1", B, ifr: true);
        AircraftState sim = Simulated("SIM1", A);
        var scenario = new SimScenarioState
        {
            ScenarioId = "t",
            ScenarioName = "t",
            RngSeed = 1,
            OriginalScenarioJson = "{}",
        };
        ConflictAlertDetector.ConflictPair pair = Assert.Single(Detect(shadow, sim));
        var alerts = new ConflictAlertState();
        alerts.Conflicts[pair.Id] = new ActiveConflict
        {
            Id = pair.Id,
            CallsignA = pair.CallsignA,
            CallsignB = pair.CallsignB,
        };
        var context = new TrackDispatchContext(Identity: null, scenario, Redirect: null, alerts);

        ParseResult<ParsedCommand> parsed = CommandParser.Parse("CASUP LIVE1");
        Assert.True(parsed.IsSuccess, parsed.Reason);
        CommandResult? result = TrackEngine.Dispatch(parsed.Value!, sim, context);
        Assert.True(result!.Success, result.Message);
        Assert.True(alerts.Conflicts[pair.Id].Suppressed);
        Assert.Single(EramConflictDetector.Detect([shadow, sim], new HashSet<string>()));

        CommandResult? fromTheShadow = TrackEngine.Dispatch(new SuppressConflictAlertCommand("SIM1"), shadow, context);
        Assert.True(fromTheShadow!.Success, fromTheShadow.Message);
        Assert.False(alerts.Conflicts[pair.Id].Suppressed);
    }

    [Fact]
    public void Casup_OnItself_IsRejected()
    {
        AircraftState sim = Simulated("SIM1", B);
        var scenario = new SimScenarioState
        {
            ScenarioId = "t",
            ScenarioName = "t",
            RngSeed = 1,
            OriginalScenarioJson = "{}",
        };

        CommandResult? result = TrackEngine.Dispatch(
            new SuppressConflictAlertCommand("SIM1"),
            sim,
            new TrackDispatchContext(Identity: null, scenario, Redirect: null, new ConflictAlertState())
        );

        Assert.False(result!.Success);
    }

    [Fact]
    public void Casup_IsAllowedOnAShadow_ThroughTheTrackPath()
    {
        Assert.True(TrackEngine.IsTrackCommand(new SuppressConflictAlertCommand("X")));
        Assert.False(
            CommandDispatcher
                .Dispatch(new SuppressConflictAlertCommand("X"), Shadow("LIVE1", A, ifr: true), TestDispatch.Context(new Random(1)))
                .Success
        );
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void UnknownShadowAndSimulated_NeverAlertOnStars(bool owned, bool withPlan)
    {
        AircraftState shadow = UnknownShadow("LIVE1", B, withPlan);
        if (owned)
        {
            shadow.Track.Owner = Sector44;
        }

        Assert.Empty(Detect(shadow, Simulated("SIM1", A)));
    }

    [Theory]
    [InlineData(12_400, false)]
    [InlineData(12_500, true)]
    [InlineData(20_000, true)]
    [InlineData(99_600, false)]
    public void UnownedUnknownShadow_AgainstTrackedSimulated_IsAnEramModeCIntruderInsideTheMciBand(double altitudeFeet, bool alerts)
    {
        (SimulationEngine engine, _) = LoadEramWithUnknownShadow(altitudeFeet, withPlan: true);

        List<EramActiveConflict> opened = engine.TickEramConflictAlerts().New;

        if (alerts)
        {
            Assert.Equal("LIVE1", Assert.Single(opened).IntruderCallsign);
        }
        else
        {
            Assert.Empty(opened);
        }
    }

    [Fact]
    public void PlanlessUnownedUnknownShadow_AgainstTrackedSimulated_IsAnEramModeCIntruder()
    {
        (SimulationEngine engine, _) = LoadEramWithUnknownShadow(20_000, withPlan: false);

        Assert.Equal("LIVE1", Assert.Single(engine.TickEramConflictAlerts().New).IntruderCallsign);
    }

    [Fact]
    public void UnownedUnknownShadow_WithASampleOlderThan30Seconds_DoesNotAlertOnEram()
    {
        // A sample older than 30 s.
        (SimulationEngine engine, AircraftState shadow) = LoadEramWithUnknownShadow(20_000, withPlan: true);
        shadow.LiveTraffic!.SecondsSinceSample = ConflictAlertDetector.ShadowCaMaxSampleAgeSeconds + 1;

        Assert.Empty(engine.TickEramConflictAlerts().New);
    }

    [Fact]
    public void UnownedUnknownShadow_WithASampleExactly30SecondsOld_AlertsOnEram()
    {
        (SimulationEngine engine, AircraftState shadow) = LoadEramWithUnknownShadow(20_000, withPlan: true);
        shadow.LiveTraffic!.SecondsSinceSample = ConflictAlertDetector.ShadowCaMaxSampleAgeSeconds;

        Assert.Equal("LIVE1", Assert.Single(engine.TickEramConflictAlerts().New).IntruderCallsign);
    }

    [Fact]
    public void CoastingUnownedUnknownShadow_DoesNotAlertOnEram()
    {
        (SimulationEngine engine, AircraftState shadow) = LoadEramWithUnknownShadow(20_000, withPlan: true);
        shadow.LiveTraffic!.IsCoasting = true;

        Assert.Empty(engine.TickEramConflictAlerts().New);
    }

    [Fact]
    public void OwnedUnknownShadow_DoesNotAlertOnEram()
    {
        (SimulationEngine engine, AircraftState shadow) = LoadEramWithUnknownShadow(20_000, withPlan: true);
        shadow.Track.Owner = Sector44;

        Assert.Empty(engine.TickEramConflictAlerts().New);
    }

    [Fact]
    public void UnownedUnknownShadow_AgainstUntrackedSimulated_DoesNotAlertOnEram()
    {
        (SimulationEngine engine, _) = LoadEramWithUnknownShadow(20_000, withPlan: true);
        engine.FindAircraft("AAL100")!.Track.Owner = null;

        Assert.Empty(engine.TickEramConflictAlerts().New);
    }

    [Fact]
    public void UnownedUnknownShadow_AgainstAnotherShadow_DoesNotAlertOnEram()
    {
        AircraftState unknown = UnknownShadow("LIVE1", B, withPlan: true);
        AircraftState tracked = Shadow("LIVE2", A, ifr: true);
        tracked.Track.Owner = Sector44;
        unknown.Altitude = 20_000;
        tracked.Altitude = 20_000;

        Assert.Empty(EramConflictDetector.Detect([unknown, tracked], new HashSet<string>()));
    }

    [Theory]
    [InlineData("IFR")]
    [InlineData("VFR")]
    public void PlanlessShadowOnADiscreteCode_PairsAsAnIntruderWhateverItsRules(string rules)
    {
        SimulationEngine engine = LoadEramWith(PlanlessShadow("LIVE1", new LatLon(37.80, -122.29), rules, 4521));

        Assert.Equal("LIVE1", Assert.Single(engine.TickEramConflictAlerts().New).IntruderCallsign);
        Assert.Empty(Detect(PlanlessShadow("LIVE2", B, rules, 4521), Simulated("SIM1", A)));
    }

    [Fact]
    public void PlanlessVfrShadowOnAConspicuityCode_NeverPairs()
    {
        SimulationEngine engine = LoadEramWith(PlanlessShadow("LIVE1", new LatLon(37.80, -122.29), "VFR", 1200));

        Assert.Empty(engine.TickEramConflictAlerts().New);
    }
}
