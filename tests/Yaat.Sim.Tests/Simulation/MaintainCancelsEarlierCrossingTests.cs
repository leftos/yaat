using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// "Maintain (altitude)" alone cancels previously issued altitude restrictions unless they are restated, while speed
/// restrictions stay (7110.65 4-2-5.b NOTE 1, 4-5-7.h.11 NOTE 1; AIM 4-4-10.g, Example 3 for the arrival). YAAT-3101: SWA2091 at FAT,
/// given "CFIX SANGO 110" by its preset, was told "SPD 170; DM 060" and held 11,000 to SANGO instead of descending. Real
/// navdata: the bundle's position 28 nm north-east of SANGO, a B737 at 18,700 ft and 290 kt.
/// </summary>
public class MaintainCancelsEarlierCrossingTests
{
    private const string Fix = "SANGO";

    private readonly ITestOutputHelper _output;

    public MaintainCancelsEarlierCrossingTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    /// <summary>
    /// A maintain in a later transmission than the crossing, alone, beside a speed, or chained behind one, drops the
    /// crossing's altitude: the aircraft descends through 11,000 before SANGO.
    /// </summary>
    [Theory]
    [InlineData("DM 060")]
    [InlineData("SPD 170, DM 060")]
    [InlineData("SPD 170; DM 060")]
    public void MaintainAfterEarlierCrossing_DescendsThroughTheCrossingAltitude(string command)
    {
        (SimulationEngine engine, AircraftState aircraft) = Sango28NmArrival();
        SendOk(engine, aircraft, "CFIX SANGO 110");
        engine.TickOneSecond();
        SendOk(engine, aircraft, command);

        for (int t = 1; aircraft.Targets.AssignedAltitude != 6000; t++)
        {
            Assert.True(t <= 120, $"6,000 was not assigned within 120 s of '{command}'");
            engine.TickOneSecond();
        }

        NavigationTarget sango = Assert.Single(aircraft.Targets.NavigationRoute, f => f.Name == Fix);
        Assert.True(
            sango.AltitudeRestriction is not { Source: CifpAltitudeRestrictionSource.Atc },
            $"'{command}' left the earlier crossing at {Fix} ({sango.AltitudeRestriction?.Type} {sango.AltitudeRestriction?.Altitude1Ft})"
        );

        double altitudeAtFix = TickUntilPassed(engine, aircraft);
        _output.WriteLine($"{command}: crossed {Fix} at {altitudeAtFix:F0} ft");
        Assert.True(altitudeAtFix < 10000, $"'{command}': crossed {Fix} at {altitudeAtFix:F0} ft, held at the cancelled 11,000 crossing");
    }

    /// <summary>A crossing restated in the maintain's own transmission stays (7110.65 4-2-5.b Example 1): SANGO at 11,000.</summary>
    [Fact]
    public void CrossingAndMaintainInOneTransmission_KeepsTheCrossing()
    {
        (SimulationEngine engine, AircraftState aircraft) = Sango28NmArrival();
        SendOk(engine, aircraft, "CFIX SANGO 110, DM 060");

        double altitudeAtFix = TickUntilPassed(engine, aircraft);
        Assert.True(Math.Abs(altitudeAtFix - 11000) <= 100, $"Crossed {Fix} at {altitudeAtFix:F0} ft, not at 11,000");
        Assert.Equal(6000, aircraft.Targets.AssignedAltitude);
    }

    /// <summary>
    /// On a live route with an active STAR, the maintain gives the fix its STAR's published restriction back rather than
    /// none, and the crossing's speed stays with its revert (7110.65 4-2-5.b NOTE 1, 4-5-7.h.11 NOTE 1). The published
    /// restriction is not in force without a via, so the aircraft still descends below it.
    /// </summary>
    [Fact]
    public void StarFix_MaintainRestoresTheStarPublishedAltitude_KeepsTheCrossingSpeed()
    {
        if (DescendViaSupersedesEarlierAltitudeTests.BuildOakesHarness(_output, 16000) is not { } harness)
        {
            _output.WriteLine("KOAK ground layout is unavailable, skipping");
            return;
        }

        AircraftState aircraft = harness.Aircraft;
        string fixName = FirstPublishedCeilingFix(aircraft);
        SendOk(harness.Engine, aircraft, "SPD 280");
        SendOk(harness.Engine, aircraft, $"CFIX {fixName} 110 250");
        SendOk(harness.Engine, aircraft, "DM 060");

        NavigationTarget fix = aircraft.Targets.NavigationRoute.First(t => t.Name == fixName);
        CifpAltitudeRestriction published = Assert.IsType<CifpAltitudeRestriction>(fix.AltitudeRestriction);
        Assert.Equal(CifpAltitudeRestrictionSource.Procedure, published.Source);
        Assert.Null(fix.CrossingTransmissionId);
        Assert.Equal(new CifpSpeedRestriction(250, CifpSpeedRestrictionType.AtOrBelow), fix.SpeedRestriction);
        Assert.NotNull(fix.SpeedTransmissionId);
        Assert.True(NavigationCommandHandler.HasSpeedRevert(fix), "the maintain dropped the crossing speed's revert");

        double bound = Math.Min(published.Altitude1Ft, published.Altitude2Ft ?? published.Altitude1Ft);
        Assert.True(bound > 7000, $"setup: {fixName} publishes {published.Type} {published.Altitude1Ft}, nothing above 7,000");

        double lowest = aircraft.Altitude;
        for (int t = 1; (t <= 600) && (lowest > 7000); t++)
        {
            harness.Engine.TickOneSecond();
            lowest = Math.Min(lowest, aircraft.Altitude);
        }

        _output.WriteLine($"{fixName} publishes {published.Type} {published.Altitude1Ft}; lowest after the maintain {lowest:F0} ft");
        Assert.True(lowest <= 7000, $"the restored {fixName} restriction bound the descent: lowest {lowest:F0} ft");
    }

    /// <summary>
    /// Past the SID handover the live route still carries the SID's fixes: a maintain cancels the earlier crossing there and
    /// gives the fix the SID's published restriction back, so a later climb via honours it (YAAT-3101).
    /// </summary>
    [Fact]
    public void SidFixPastTheHandover_MaintainRestoresTheSidPublishedAltitude_AndClimbViaHonoursIt()
    {
        AircraftState aircraft = ClimbViaTopAltitudeTests.Cndel5Departure(sidAlreadyActive: true, out CifpAltitudeRestriction published);
        SimulationEngine engine = new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "yaat-3101-sid",
                ScenarioName = "Maintain restores a SID fix's published altitude",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "KOAK",
            },
        };
        engine.World.AddAircraft(aircraft);
        const string FixName = "PORTE";

        SendOk(engine, aircraft, $"CFIX {FixName} 050");
        SendOk(engine, aircraft, "CM 120");

        NavigationTarget porte = aircraft.Targets.NavigationRoute.First(t => t.Name == FixName);
        Assert.Null(porte.CrossingTransmissionId);
        Assert.Equal(CifpAltitudeRestrictionSource.Procedure, porte.AltitudeRestriction?.Source);
        Assert.Equal(published, porte.AltitudeRestriction);

        SendOk(engine, aircraft, "CVIA");
        engine.TickOneSecond();

        _output.WriteLine($"after CVIA: target {aircraft.Targets.TargetAltitude}, {FixName} {published.Type} {published.Altitude1Ft}");
        Assert.True(aircraft.Procedure.SidViaMode, "the climb via is not in force");
        Assert.Equal(published, aircraft.Targets.NavigationRoute.First(t => t.Name == FixName).AltitudeRestriction);
        Assert.True(
            aircraft.Targets.TargetAltitude <= published.Altitude1Ft,
            $"the climb via targets {aircraft.Targets.TargetAltitude} through {FixName}, above its published {published.Altitude1Ft}"
        );
    }

    /// <summary>
    /// The first fix past the spawn's own that <paramref name="aircraft"/>'s route reaches and OAKES3 publishes an at,
    /// at-or-below or between altitude for, read from the CIFP legs.
    /// </summary>
    private static string FirstPublishedCeilingFix(AircraftState aircraft)
    {
        CifpStarProcedure star = Assert.IsType<CifpStarProcedure>(NavigationDatabase.Instance.GetStar("KOAK", "OAKES3"));
        List<CifpLeg> legs =
        [
            .. star.EnrouteTransitions.Values.SelectMany(t => t.Legs),
            .. star.CommonLegs,
            .. star.RunwayTransitions.Values.SelectMany(t => t.Legs),
        ];
        var ceilings = DepartureClearanceHandler
            .ResolveLegsToTargets(legs)
            .Where(t => t.AltitudeRestriction is { Type: not CifpAltitudeRestrictionType.AtOrAbove })
            .Select(t => t.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return aircraft.Targets.NavigationRoute.Skip(1).First(t => ceilings.Contains(t.Name)).Name;
    }

    /// <summary>SWA2091 at t=3330 of the YAAT-3101 bundle: B737, 18,706 ft descending, 290 kt, direct SANGO then KFAT.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) Sango28NmArrival()
    {
        SimulationEngine engine = new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "yaat-3101",
                ScenarioName = "Maintain cancels an earlier crossing",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "FAT",
            },
        };

        (double Lat, double Lon) sango = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition(Fix));
        (double Lat, double Lon) kfat = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("KFAT"));
        AircraftState aircraft = new()
        {
            Callsign = "SWA2091",
            AircraftType = "B737",
            Position = new LatLon(37.0205, -119.1465),
            TrueHeading = new TrueHeading(220),
            TrueTrack = new TrueHeading(220),
            Altitude = 18706,
            IndicatedAirspeed = 290,
            VerticalSpeed = -1900,
            IsOnGround = false,
            HasBeenAirborne = true,
        };
        aircraft.FlightPlan.HasFlightPlan = true;
        aircraft.FlightPlan.AircraftType = "B737";
        aircraft.FlightPlan.Departure = "KDEN";
        aircraft.FlightPlan.Destination = "KFAT";
        aircraft.FlightPlan.FlightRules = "IFR";
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = Fix, Position = new LatLon(sango.Lat, sango.Lon) });
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "KFAT", Position = new LatLon(kfat.Lat, kfat.Lon) });
        engine.World.AddAircraft(aircraft);
        return (engine, aircraft);
    }

    private double TickUntilPassed(SimulationEngine engine, AircraftState aircraft)
    {
        for (int t = 1; t <= 900; t++)
        {
            engine.TickOneSecond();
            if (!aircraft.Targets.NavigationRoute.Exists(f => f.Name == Fix))
            {
                _output.WriteLine($"Passed {Fix} after {t} s at {aircraft.Altitude:F0} ft");
                return aircraft.Altitude;
            }
        }

        Assert.Fail($"The aircraft did not pass {Fix} within 900 s");
        return double.NaN;
    }

    private void SendOk(SimulationEngine engine, AircraftState aircraft, string command)
    {
        CommandResult result = engine.SendCommand(aircraft.Callsign, command);
        _output.WriteLine($"{command} -> {result.Message}");
        Assert.True(result.Success, $"{command}: {result.Message}");
    }
}
