using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// SALT inside a controller's at-or-below band answers the plain present altitude (P/CG SAY ALTITUDE: "the indicated
/// altitude rounded to the nearest 100 feet"), never "leaving X for Y" against the band bound that CM sets as the assigned
/// altitude. In solo training the answer is queued on the frequency as a SAY readback, so it follows the readback of the
/// commands before it (AIM 4-4-7.b: "say altitude" itself is never read back).
/// </summary>
public sealed class SaltBandAnswerTests
{
    private const string Callsign = "N12345";

    public SaltBandAnswerTests() => TestVnasData.EnsureInitialized();

    /// <summary>A VFR C172 level at 1,500 ft, airborne and inside a 2,000 ft at-or-below band once CM B020 applies.</summary>
    private static AircraftState Airborne()
    {
        var aircraft = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "C172",
            FlightPlan = new AircraftFlightPlan { FlightRules = "VFR", Destination = "KOAK" },
            Position = new LatLon(37.75, -122.221),
            TrueHeading = new TrueHeading(180),
            TrueTrack = new TrueHeading(180),
            Altitude = 1500,
            IndicatedAirspeed = 90,
            Phases = new PhaseList(),
        };
        aircraft.Targets.TargetTrueHeading = new TrueHeading(180);
        return aircraft;
    }

    private static SimulationEngine Engine(bool soloTrainingMode)
    {
        var scenario = new SimScenarioState
        {
            ScenarioId = "test",
            ScenarioName = "Test",
            RngSeed = 1,
            OriginalScenarioJson = "{}",
            SoloTrainingMode = soloTrainingMode,
            PrimaryAirportId = "OAK",
            StudentPositionType = "APP",
        };
        return new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped()) { Scenario = scenario };
    }

    [Fact]
    public void Solo_CmBandThenSalt_ReadsBackTheBandThenAnswersPresentAltitude()
    {
        SimulationEngine engine = Engine(soloTrainingMode: true);
        AircraftState aircraft = Airborne();
        engine.World.AddAircraft(aircraft);

        CommandResult result = engine.SendCommand(Callsign, "CM B020, SALT");

        Assert.True(result.Success, result.Message);
        Assert.Equal(2000, aircraft.Targets.AltitudeCeiling);
        Assert.Equal(2000, aircraft.Targets.AssignedAltitude);

        List<PilotTransmission> first = engine.World.DrainReadyPilotTransmissions(elapsedSeconds: 10, rngSeed: 1, studentPosition: null);
        PilotTransmission readback = Assert.Single(first);
        Assert.Equal(PilotTransmissionKind.Readback, readback.Kind);
        Assert.Contains("at or below", readback.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("say altitude", readback.Text, StringComparison.OrdinalIgnoreCase);

        List<PilotTransmission> second = engine.World.DrainReadyPilotTransmissions(elapsedSeconds: 60, rngSeed: 1, studentPosition: null);
        PilotTransmission answer = Assert.Single(second);
        Assert.Equal(PilotTransmissionKind.SayReadback, answer.Kind);
        Assert.Equal("1,500", answer.Text);
        Assert.DoesNotContain("leaving", answer.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Solo_LoneSalt_QueuesOnlyTheAnswer()
    {
        SimulationEngine engine = Engine(soloTrainingMode: true);
        AircraftState aircraft = Airborne();
        engine.World.AddAircraft(aircraft);

        CommandResult result = engine.SendCommand(Callsign, "SALT");

        Assert.True(result.Success, result.Message);
        PilotTransmission answer = Assert.Single(aircraft.PendingPilotTransmissions);
        Assert.Equal(PilotTransmissionKind.SayReadback, answer.Kind);
        Assert.Equal("1,500", answer.Text);
        Assert.DoesNotContain(aircraft.PendingPilotTransmissions, t => t.Kind == PilotTransmissionKind.Readback);
    }

    [Fact]
    public void NonSolo_Salt_EmitsOneSayAltitudeTerminalEntry()
    {
        SimulationEngine engine = Engine(soloTrainingMode: false);
        AircraftState aircraft = Airborne();
        engine.World.AddAircraft(aircraft);
        var entries = new List<TerminalEntry>();
        engine.TerminalEntryEmitted += entries.Add;

        CommandResult result = engine.SendCommand(Callsign, "CM B020, SALT");

        Assert.True(result.Success, result.Message);
        Assert.Equal("1,500", Assert.Single(entries, e => e.Kind == "SayAltitude").Message);
        Assert.Empty(aircraft.PendingPilotTransmissions);
    }

    [Fact]
    public void BuildAltitude_InsideControllerBand_AnswersPresentAltitude()
    {
        AircraftState aircraft = Airborne();
        aircraft.Targets.AltitudeCeiling = 2000;
        aircraft.Targets.AssignedAltitude = 2000;

        Assert.Equal("1,500", PilotSayBuilder.BuildAltitude(aircraft));
    }

    [Fact]
    public void BuildAltitude_AboveCeiling_KeepsLeavingFor()
    {
        AircraftState aircraft = Airborne();
        aircraft.Altitude = 2100;
        aircraft.Targets.AltitudeCeiling = 2000;
        aircraft.Targets.AssignedAltitude = 2000;
        aircraft.Targets.TargetAltitude = 2000;

        Assert.Equal("Leaving 2,100 for 2,000", PilotSayBuilder.BuildAltitude(aircraft));
    }

    [Fact]
    public void BuildAltitude_AtCeilingPlusSnap_AnswersPresentAltitude()
    {
        AircraftState aircraft = Airborne();
        aircraft.Altitude = 2010;
        aircraft.Targets.AltitudeCeiling = 2000;
        aircraft.Targets.AssignedAltitude = 2000;

        Assert.Equal("2,000", PilotSayBuilder.BuildAltitude(aircraft));
    }

    [Fact]
    public void BuildAltitude_ClassBCapOnly_DoesNotCountAsControllerBand()
    {
        AircraftState aircraft = Airborne();
        aircraft.Altitude = 2000;
        aircraft.Targets.AssignedAltitude = 3000;
        aircraft.StartBravoCap(new BravoCap("OAK", "volume", 3000, PriorCeiling: null, PriorTargetAltitude: null));

        Assert.Equal("Leaving 2,000 for 3,000", PilotSayBuilder.BuildAltitude(aircraft));
    }

    [Fact]
    public void Valt_AliasParsesToSayAltitude()
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse("VALT");

        Assert.IsType<SayAltitudeCommand>(parsed.Value);
        Assert.Equal(CanonicalCommandType.SayAltitude, CommandRegistry.AliasToCanonicType["VALT"]);
    }
}
