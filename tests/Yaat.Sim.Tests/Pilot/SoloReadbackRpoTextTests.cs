using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// A solo readback carries the instructor's form beside the pilot's: the dequeued <see cref="PilotTransmission"/>
/// keeps <see cref="PilotTransmission.Text"/> free of the traffic's callsign (a pilot identifies traffic by position,
/// never by callsign) while <see cref="PilotTransmission.RpoText"/> names it for the instructor and observers. A line
/// whose two forms are the same carries no RPO form.
/// </summary>
public sealed class SoloReadbackRpoTextTests
{
    private const string Follower = "N12345";
    private const string Lead = "N2468K";

    public SoloReadbackRpoTextTests() => TestVnasData.EnsureInitialized();

    /// <summary>A VFR aircraft south-bound at 3,000 ft; a second one at a lower latitude is ahead of it.</summary>
    private static AircraftState Airborne(string callsign, double latitude)
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "C172",
            FlightPlan = new AircraftFlightPlan { FlightRules = "VFR", Destination = "KOAK" },
            Position = new LatLon(latitude, -122.221),
            TrueHeading = new TrueHeading(180),
            TrueTrack = new TrueHeading(180),
            Altitude = 3000,
            IndicatedAirspeed = 90,
            Phases = new PhaseList(),
        };
        aircraft.Targets.TargetTrueHeading = new TrueHeading(180);
        return aircraft;
    }

    private static (SimulationEngine Engine, AircraftState Follower) SoloEngine()
    {
        var scenario = new SimScenarioState
        {
            ScenarioId = "test",
            ScenarioName = "Test",
            RngSeed = 1,
            OriginalScenarioJson = "{}",
            SoloTrainingMode = true,
            PrimaryAirportId = "OAK",
            StudentPositionType = "APP",
        };
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped()) { Scenario = scenario };
        AircraftState follower = Airborne(Follower, 37.75);
        AircraftState lead = Airborne(Lead, 37.73);
        follower.Approach.HasReportedTrafficInSight = true;
        follower.Approach.LastReportedTrafficCallsign = Lead;
        engine.World.AddAircraft(follower);
        engine.World.AddAircraft(lead);
        return (engine, follower);
    }

    /// <summary>Sends the command, then runs seconds through the capturing host until the follower's readback goes on air.</summary>
    private static PilotTransmission DequeuedReadback(string command)
    {
        (SimulationEngine engine, _) = SoloEngine();
        CommandResult result = engine.SendCommand(Follower, command);
        Assert.True(result.Success, result.Message);
        return OnAir(engine, IsFollowerReadback);
    }

    /// <summary>Runs seconds through the capturing host until the one transmission <paramref name="match"/> picks goes on air.</summary>
    private static PilotTransmission OnAir(SimulationEngine engine, Predicate<PilotTransmission> match)
    {
        var host = new SpineCapturingHost(engine);
        for (int second = 0; (second < 20) && (!host.PilotTransmissions.Exists(match)); second++)
        {
            engine.RunSecond(host);
        }

        return Assert.Single(host.PilotTransmissions, match);
    }

    private static bool IsFollowerReadback(PilotTransmission transmission) =>
        (transmission.Callsign == Follower) && (transmission.Kind == PilotTransmissionKind.Readback);

    [Fact]
    public void Follow_SoloReadback_RpoTextNamesTheLead()
    {
        PilotTransmission readback = DequeuedReadback($"FOLLOW {Lead}");

        Assert.DoesNotContain(Lead, readback.Text, StringComparison.Ordinal);
        Assert.NotNull(readback.RpoText);
        Assert.Contains(Lead, readback.RpoText, StringComparison.Ordinal);
    }

    [Fact]
    public void Rtis_SoloSayReadback_RpoTextNamesTheTarget()
    {
        (SimulationEngine engine, AircraftState follower) = SoloEngine();
        PilotResponder.RouteRpoSayReadback(
            follower,
            soloTrainingMode: true,
            rpoShowPilotSpeech: false,
            PilotResponder.BuildTrafficInSight(follower, Lead)
        );

        PilotTransmission readback = OnAir(engine, t => (t.Callsign == Follower) && (t.Kind == PilotTransmissionKind.SayReadback));

        Assert.DoesNotContain(Lead, readback.Text, StringComparison.Ordinal);
        Assert.NotNull(readback.RpoText);
        Assert.Contains(Lead, readback.RpoText, StringComparison.Ordinal);
    }

    [Fact]
    public void Readback_WithNoTrafficCallsign_HasNullRpoText()
    {
        PilotTransmission readback = DequeuedReadback("FH 270");

        Assert.Null(readback.RpoText);
    }
}
