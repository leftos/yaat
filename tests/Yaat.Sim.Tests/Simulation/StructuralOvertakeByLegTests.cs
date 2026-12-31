using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.Helpers.FollowTestHelpers;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Two B738s in KOAK 28R's right traffic in a steady 30 kt down the runway, the lead slowed to near its bare approach speed: before
/// the final the follower may slow as far, so the headwind part of his Vapp makes no structural overtake of the pair.
/// </summary>
public sealed class StructuralOvertakeByLegTests
{
    private const string LeadCallsign = "LEAD1";
    private const string FollowerCallsign = "FOLL1";
    private const string B738 = "B738";
    private const int TickLimitSeconds = 300;

    private readonly ITestOutputHelper _output;
    private readonly RunwayInfo _runway;
    private readonly SimulationEngine _engine;

    public StructuralOvertakeByLegTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
        _runway = Oak("28R");
        _engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        _engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = _runway.TrueHeading.Degrees, Speed = 30 }] };
    }

    /// <summary>Within the margin of the follower's bare approach speed, and more than the margin under his Vapp.</summary>
    private double SlowedLeadKts()
    {
        double bareKts = AircraftPerformance.ApproachSpeed(B738, AircraftCategory.Jet);
        double leadKts = bareKts + 2;
        double vappKts = AircraftPerformance.FinalApproachSpeedKts(
            B738,
            AircraftCategory.Jet,
            LandingWind.At(_engine.World.Weather, _runway),
            _runway.TrueHeading.Degrees
        );
        Assert.True(vappKts > leadKts + AirborneFollowHelper.StructuralOvertakeMarginKts, $"Vapp {vappKts:F1} kt, lead {leadKts:F1} kt");
        return leadKts;
    }

    /// <summary>A B738 on <paramref name="leg"/> of the circuit, placed by <paramref name="place"/> before the leg starts.</summary>
    private AircraftState Add(string callsign, PatternEntryLeg leg, double iasKts, Action<AircraftState> place)
    {
        AircraftState aircraft = MakeVfr(callsign, Threshold(_runway), _runway.TrueHeading, 1500, iasKts);
        aircraft.AircraftType = B738;
        List<Phase> circuit = PatternBuilder.BuildCircuit(
            new PatternCircuitRequest
            {
                Runway = _runway,
                Category = AircraftCategory.Jet,
                AircraftType = B738,
                WindSpeedKt = 0,
                Direction = PatternDirection.Right,
                EntryLeg = leg,
                TouchAndGo = false,
                FinalDistanceNm = null,
                PatternSizeNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = NavigationDatabase.Instance.GetRunways(_runway.AirportId),
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        aircraft.Phases = new PhaseList
        {
            AssignedRunway = _runway,
            PatternRunway = _runway,
            TrafficDirection = PatternDirection.Right,
            LandingClearance = ClearanceType.ClearedToLand,
            ClearedRunwayId = _runway.Designator,
        };
        foreach (Phase phase in circuit)
        {
            aircraft.Phases.Add(phase);
        }

        place(aircraft);
        aircraft.TrueTrack = aircraft.TrueHeading;
        _engine.World.AddAircraft(aircraft);
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));
        return aircraft;
    }

    private AircraftState AddOnDownwind(string callsign, double shortOfBaseNm, double iasKts) =>
        Add(
            callsign,
            PatternEntryLeg.Downwind,
            iasKts,
            aircraft =>
            {
                PatternWaypoints waypoints = Assert.IsType<DownwindPhase>(aircraft.Phases!.Phases[0]).Waypoints!;
                var baseTurn = new LatLon(waypoints.BaseTurnLat, waypoints.BaseTurnLon);
                aircraft.Position = GeoMath.ProjectPoint(baseTurn, waypoints.DownwindHeading.ToReciprocal(), shortOfBaseNm);
                aircraft.TrueHeading = waypoints.DownwindHeading;
                aircraft.Altitude = waypoints.PatternAltitude;
            }
        );

    private static void Follow(AircraftState follower)
    {
        follower.Approach.FollowingCallsign = LeadCallsign;
        follower.Approach.HasReportedTrafficInSight = true;
    }

    private void Tick(AircraftState lead, double leadKts)
    {
        lead.IndicatedAirspeed = leadKts;
        _engine.TickPhysics(0.25);
    }

    /// <summary>Closing at 1 NM, under half the 3 NM kept behind a jet: the follower slows, passes its base point and still follows.</summary>
    [Fact]
    public void SameDownwind_KeepsTheFollowAndExtends()
    {
        double leadKts = SlowedLeadKts();
        AircraftState lead = AddOnDownwind(LeadCallsign, 2.5, leadKts);
        AircraftState follower = AddOnDownwind(FollowerCallsign, 3.5, leadKts + 10);
        Follow(follower);

        double pastBaseNm = double.NegativeInfinity;
        for (int i = 0; (i < TickLimitSeconds * 4) && (pastBaseNm < 0.3); i++)
        {
            Tick(lead, leadKts);
            Assert.True(
                follower.Approach.FollowingCallsign == LeadCallsign,
                $"follow lost at {(i + 1) / 4.0:F2} s: {string.Join("; ", follower.PendingWarnings)}"
            );
            PatternWaypoints waypoints = Assert.IsType<DownwindPhase>(follower.Phases!.CurrentPhase).Waypoints!;
            var baseTurn = new LatLon(waypoints.BaseTurnLat, waypoints.BaseTurnLon);
            pastBaseNm = GeoMath.AlongTrackDistanceNm(follower.Position, baseTurn, waypoints.DownwindHeading);
        }

        _output.WriteLine($"follower {pastBaseNm:F2} nm past its base point, lead {lead.Phases!.CurrentPhase?.Name}");
        Assert.True(pastBaseNm >= 0.3, $"the follower got only to {pastBaseNm:F2} nm past its base point");
    }

    [Fact]
    public void OnBase_BehindALeadOnFinal_DoesNotGoAround()
    {
        double leadKts = SlowedLeadKts();
        AircraftState lead = Add(
            LeadCallsign,
            PatternEntryLeg.Final,
            leadKts,
            aircraft =>
            {
                aircraft.Position = OffFinal(_runway, 2.0, 0.0);
                aircraft.Altitude = _runway.ElevationFt + (318.0 * 2.0);
            }
        );
        AircraftState follower = Add(
            FollowerCallsign,
            PatternEntryLeg.Base,
            leadKts + 10,
            aircraft =>
            {
                aircraft.Position = OffFinal(_runway, 2.3, 0.6);
                aircraft.TrueHeading = _runway.TrueHeading - 90.0;
            }
        );
        Follow(follower);
        Assert.True(GeoMath.DistanceNm(follower.Position, lead.Position) < AirborneFollowHelper.FollowBreakOffGapNm);

        Tick(lead, leadKts);

        _output.WriteLine($"follower {follower.Phases!.CurrentPhase?.Name}: {string.Join("; ", follower.PendingWarnings)}");
        Assert.IsNotType<GoAroundPhase>(follower.Phases.CurrentPhase);
        Assert.Equal(LeadCallsign, follower.Approach.FollowingCallsign);
    }
}
