using Xunit;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The standby text AI Ground says for a push held by traffic: a pusher is named by operator and type with its stand, two
/// pushers name both stands, three or more speak of multiple aircraft, and an inbound taxier is traffic in the alley.
/// </summary>
public sealed class PushOffStandSaidTests
{
    [Theory]
    [InlineData("AAL123", "B738", "AAL456", "H/B738/L", "S5", "company B738 pushing off gate S5")]
    [InlineData("AAL123", "B738", "N9BLK", "C172", "S5", "C172 pushing off gate S5")]
    [InlineData("N9BLK", "C172", "AAL456", "B738", "S5", "AAL B738 pushing off gate S5")]
    public void PushersSaid_OnePusher_NamesOperatorTypeAndStand(
        string askerCallsign,
        string askerType,
        string pusherCallsign,
        string pusherType,
        string stand,
        string expected
    )
    {
        AircraftState asker = Aircraft(askerCallsign, askerType);
        AircraftState pusher = Aircraft(pusherCallsign, pusherType, stand);

        Assert.Equal(expected, PushOffStandRule.PushersSaid(asker, [pusher])?.Coded);
    }

    [Theory]
    [InlineData("S5", "B738 pushing off gate S5")]
    [InlineData("RON9", "B738 pushing off parking RON9")]
    [InlineData("CARGO1", "B738 pushing off CARGO1")]
    public void PushersSaid_OnePusher_NamesItsStandWithItsNoun(string stand, string expected)
    {
        AircraftState asker = Aircraft("N152SP", "B738");
        AircraftState pusher = Aircraft("N8PSH", "B738", stand);

        Assert.Equal(expected, PushOffStandRule.PushersSaid(asker, [pusher])?.Coded);
    }

    [Fact]
    public void PushersSaid_ParkedOnAnotherStand_NamesTheStandItIsParkedOn()
    {
        AircraftState asker = Aircraft("N152SP", "B738");
        AircraftState pusher = Parked("N8PSH", "B738", parkingSpot: "S9", pushedBackFrom: "S5");

        Assert.Equal("B738 pushing off gate S9", PushOffStandRule.PushersSaid(asker, [pusher])?.Coded);
    }

    [Fact]
    public void PushersSaid_OnePusherWithNoStand_SaysItPushesInYourArea()
    {
        AircraftState asker = Aircraft("N152SP", "B738");
        AircraftState pusher = Aircraft("N8PSH", "B738");

        Assert.Equal("B738 pushing in your area", PushOffStandRule.PushersSaid(asker, [pusher])?.Coded);
    }

    [Fact]
    public void PushersSaid_TwoPushersWithKnownStands_NamesBothStands()
    {
        AircraftState asker = Aircraft("N152SP", "B738");
        AircraftState first = Aircraft("N8PSH", "B738", "S5");
        AircraftState second = Aircraft("N9PSH", "A321", "S6");

        Assert.Equal("traffic pushing off gates S5 and S6", PushOffStandRule.PushersSaid(asker, [first, second])?.Coded);
    }

    [Theory]
    [InlineData("RON9", "RON10", "traffic pushing off parking RON9 and RON10")]
    [InlineData("S5", "RON9", "traffic pushing off gate S5 and parking RON9")]
    [InlineData("S5", "CARGO1", "traffic pushing off gate S5 and CARGO1")]
    public void PushersSaid_TwoPushers_NameEachStandWithItsNoun(string firstStand, string secondStand, string expected)
    {
        AircraftState asker = Aircraft("N152SP", "B738");
        AircraftState first = Aircraft("N8PSH", "B738", firstStand);
        AircraftState second = Aircraft("N9PSH", "A321", secondStand);

        Assert.Equal(expected, PushOffStandRule.PushersSaid(asker, [first, second])?.Coded);
    }

    [Fact]
    public void PushersSaid_TwoPushersWithAnUnknownStand_SaysTheyPushInYourArea()
    {
        AircraftState asker = Aircraft("N152SP", "B738");
        AircraftState first = Aircraft("N8PSH", "B738", "S5");
        AircraftState second = Aircraft("N9PSH", "A321");

        Assert.Equal("traffic pushing in your area", PushOffStandRule.PushersSaid(asker, [first, second])?.Coded);
    }

    [Fact]
    public void PushersSaid_ThreePushers_SaysMultipleAircraft()
    {
        AircraftState asker = Aircraft("N152SP", "B738");
        AircraftState first = Aircraft("N8PSH", "B738", "S5");
        AircraftState second = Aircraft("N9PSH", "A321", "S6");
        AircraftState third = Aircraft("N7PSH", "B738", "S7");

        Assert.Equal("multiple aircraft pushing in your area", PushOffStandRule.PushersSaid(asker, [first, second, third])?.Coded);
    }

    [Theory]
    [InlineData("AAL123", "B738", "DAL789", "A321", "DAL A321 taxiing into the alley behind you")]
    [InlineData("AAL123", "B738", "AAL456", "A321", "company A321 taxiing into the alley behind you")]
    public void InboundSaid_OneTaxier_NamesOperatorTypeAndAlley(
        string askerCallsign,
        string askerType,
        string taxierCallsign,
        string taxierType,
        string expected
    )
    {
        AircraftState asker = Aircraft(askerCallsign, askerType);
        AircraftState taxier = Aircraft(taxierCallsign, taxierType);

        Assert.Equal(expected, PushOffStandRule.InboundSaid(asker, [taxier])?.Coded);
    }

    [Fact]
    public void InboundSaid_TwoTaxiers_SaysTrafficTaxiingIntoTheAlley()
    {
        AircraftState asker = Aircraft("N152SP", "B738");
        AircraftState first = Aircraft("N8PSH", "B738");
        AircraftState second = Aircraft("N9PSH", "A321");

        Assert.Equal("traffic taxiing into the alley behind you", PushOffStandRule.InboundSaid(asker, [first, second])?.Coded);
    }

    [Fact]
    public void PushersSaid_OnePusherWithBlankType_SaysTraffic()
    {
        AircraftState asker = Aircraft("AAL123", "B738");
        AircraftState pusher = Aircraft("AAL456", "", "S5");

        Assert.Equal("traffic pushing off gate S5", PushOffStandRule.PushersSaid(asker, [pusher])?.Coded);
    }

    [Fact]
    public void PushersSaid_PusherUnderTowWithOnlyADestinationSpot_SaysItPushesInYourArea()
    {
        AircraftState asker = Aircraft("N152SP", "B738");
        AircraftState pusher = Pushing("N8PSH", "B738", parkingSpot: "S5");

        Assert.Equal("B738 pushing in your area", PushOffStandRule.PushersSaid(asker, [pusher])?.Coded);
    }

    private static AircraftState Aircraft(string callsign, string type, string? stand = null)
    {
        var aircraft = new AircraftState { Callsign = callsign, AircraftType = type };
        aircraft.Ground.PushedBackFrom = stand;
        aircraft.Ground.TowedFromStand = stand;
        return aircraft;
    }

    private static AircraftState Parked(string callsign, string type, string parkingSpot, string pushedBackFrom)
    {
        var phases = new PhaseList();
        phases.Add(new AtParkingPhase());
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = type,
            Phases = phases,
        };
        aircraft.Ground.ParkingSpot = parkingSpot;
        aircraft.Ground.PushedBackFrom = pushedBackFrom;
        aircraft.Ground.TowedFromStand = pushedBackFrom;
        return aircraft;
    }

    private static AircraftState Pushing(string callsign, string type, string? parkingSpot)
    {
        LatLon at = new(37.7, -122.2);
        var phases = new PhaseList();
        phases.Add(
            new PushbackPhase
            {
                Move = TugMove.ToPoint(PushbackLegKind.Push, at),
                PlannedEnd = at,
                ContinuesIntoNextMove = false,
                ContinuesStandPushOff = false,
            }
        );
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = type,
            Phases = phases,
        };
        aircraft.Ground.ParkingSpot = parkingSpot;
        return aircraft;
    }
}
