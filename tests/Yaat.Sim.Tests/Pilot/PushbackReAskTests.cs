using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// A pushback request re-asks in one short form, naming no ATIS, after a "standby" (150 s) and after silence (120 s)
/// alike and at every re-ask: the facility, callsign and stand clause are the first call's. The first call and every
/// other request kind's re-ask are unchanged.
/// </summary>
public sealed class PushbackReAskTests
{
    private const string Callsign = "N152SP";
    private const string Facility = "Oakland Ground";
    private const string ShortTerminal = "Oakland Ground, still waiting on pushback at gate S7.";
    private const string ShortSpoken = "Oakland Ground, november one five two sierra papa, still waiting on pushback at gate sierra seven.";

    public PushbackReAskTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void PushbackReAsk_AfterStandby_IsTheShortForm_WithoutAtis()
    {
        AircraftState ac = ParkedPushbackRequest(nowSeconds: 10, out SimulationEngine engine);
        Assert.True(engine.SendCommand(Callsign, "STBY").Success);
        double due = ac.PendingPilotRequest!.NextFollowUpDueSeconds;
        Assert.Equal(170, due);

        Assert.False(PilotRequestTracker.TryQueueFollowUp(ac, due - 0.01, studentPosition: null, airportLookup: _ => null));
        Assert.True(PilotRequestTracker.TryQueueFollowUp(ac, due, studentPosition: null, airportLookup: _ => null));

        PilotTransmission reAsk = Assert.Single(ac.PendingPilotTransmissions);
        Assert.Equal(ShortTerminal, reAsk.Text);
        Assert.Equal(ShortSpoken, reAsk.SpeechText);
        Assert.DoesNotContain("information", reAsk.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("information", reAsk.SpeechText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PushbackReAsk_AfterSilence_IsTheShortForm()
    {
        AircraftState ac = ParkedPushbackRequest(nowSeconds: 10, out _);
        double due = ac.PendingPilotRequest!.NextFollowUpDueSeconds;
        Assert.Equal(130, due);

        Assert.False(PilotRequestTracker.TryQueueFollowUp(ac, due - 0.01, studentPosition: null, airportLookup: _ => null));
        Assert.True(PilotRequestTracker.TryQueueFollowUp(ac, due, studentPosition: null, airportLookup: _ => null));
        PilotTransmission firstReAsk = Assert.Single(ac.PendingPilotTransmissions);
        Assert.Equal(ShortTerminal, firstReAsk.Text);
        Assert.Equal(ShortSpoken, firstReAsk.SpeechText);

        ac.PendingPilotTransmissions.Clear();
        Assert.True(
            PilotRequestTracker.TryQueueFollowUp(
                ac,
                due + PilotRequestTracker.NormalFollowUpDelaySeconds,
                studentPosition: null,
                airportLookup: _ => null
            )
        );
        PilotTransmission secondReAsk = Assert.Single(ac.PendingPilotTransmissions);
        Assert.Equal(ShortTerminal, secondReAsk.Text);
        Assert.Equal(ShortSpoken, secondReAsk.SpeechText);
    }

    [Fact]
    public void FirstPushbackCall_Unchanged()
    {
        AircraftState ac = NewAircraft();

        PilotSpeechText first = PilotResponder.BuildPushbackRequest(ac, Facility, "A", ReadyToTaxiLocation.ForStandCall(ac));

        Assert.Equal("Oakland Ground, at gate S7, with information Alpha, request pushback.", first.Terminal);
        Assert.Equal("Oakland Ground, november one five two sierra papa at gate sierra seven, with information Alpha, request pushback.", first.Tts);
    }

    [Fact]
    public void OtherRequestKindReAsk_Unchanged()
    {
        AircraftState ac = NewAircraft();
        PilotSpeechText first = PilotResponder.BuildReadyToTaxi(ac, Facility, "A", ReadyToTaxiLocation.ForStandCall(ac));
        PilotRequestTracker.RecordRequest(ac, PilotPendingRequestKind.Taxi, nowSeconds: 10, first, PilotRequestContext.Facility(Facility));

        Assert.True(PilotRequestTracker.TryQueueFollowUp(ac, 130, studentPosition: null, airportLookup: _ => null));

        PilotTransmission reAsk = Assert.Single(ac.PendingPilotTransmissions);
        Assert.Equal(first.Terminal, reAsk.Text);
        Assert.Equal(first.Tts, reAsk.SpeechText);
    }

    private static AircraftState ParkedPushbackRequest(double nowSeconds, out SimulationEngine engine)
    {
        engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test",
                ScenarioName = "Test",
                RngSeed = 1,
                OriginalScenarioJson = "{}",
                SoloTrainingMode = true,
                ElapsedSeconds = nowSeconds + 10,
            },
        };
        AircraftState ac = NewAircraft();
        engine.World.AddAircraft(ac);
        PilotSpeechText first = PilotResponder.BuildPushbackRequest(ac, Facility, "A", ReadyToTaxiLocation.ForStandCall(ac));
        PilotRequestTracker.RecordRequest(ac, PilotPendingRequestKind.Pushback, nowSeconds, first, PilotRequestContext.Facility(Facility));
        return ac;
    }

    private static AircraftState NewAircraft()
    {
        return new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "C172",
            Position = new LatLon(37.0, -122.0),
            TrueHeading = new TrueHeading(270),
            TrueTrack = new TrueHeading(270),
            IsOnGround = true,
            Ground = new AircraftGroundOps { ParkingSpot = "S7" },
            FlightPlan = new AircraftFlightPlan { FlightRules = "VFR", HasFlightPlan = true },
        };
    }
}
