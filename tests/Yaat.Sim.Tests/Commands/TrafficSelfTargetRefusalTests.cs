using Xunit;
using Yaat.Sim.Commands;

namespace Yaat.Sim.Tests.Commands;

/// <summary>A traffic report or follow naming the aircraft's own callsign is refused.</summary>
public class TrafficSelfTargetRefusalTests
{
    private const string SelfReportMessage = "Aircraft cannot report itself as traffic";
    private const string SelfFollowMessage = "Aircraft cannot follow itself";

    public TrafficSelfTargetRefusalTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Rtis_OwnCallsign_Refused() => AssertSelfReportRefused("OWN1");

    [Fact]
    public void Rtis_OwnCallsignLowerCase_Refused() => AssertSelfReportRefused("own1");

    private static void AssertSelfReportRefused(string target)
    {
        AircraftState ownship = MakeAircraft();

        CommandResult result = Dispatch(new ReportTrafficInSightCommand(target), ownship);

        Assert.False(result.Success);
        Assert.Equal(SelfReportMessage, result.Message);
        Assert.Empty(ownship.PendingPilotReadbacks);
        Assert.Empty(ownship.PendingObservations);
        Assert.False(ownship.Approach.HasReportedTrafficInSight);
    }

    [Fact]
    public void Rtisf_OwnCallsign_Refused() => AssertForcedSelfReportRefused("OWN1");

    [Fact]
    public void Rtisf_OwnCallsignPaddedLowerCase_Refused() => AssertForcedSelfReportRefused(" own1 ");

    private static void AssertForcedSelfReportRefused(string target)
    {
        AircraftState ownship = MakeAircraft();

        CommandResult result = Dispatch(new ReportTrafficInSightForcedCommand(target), ownship);

        Assert.False(result.Success);
        Assert.Equal(SelfReportMessage, result.Message);
        Assert.Empty(ownship.PendingPilotReadbacks);
        Assert.False(ownship.Approach.HasReportedTrafficInSight);
        Assert.Null(ownship.Approach.LastReportedTrafficCallsign);
    }

    [Fact]
    public void FollowForced_OwnCallsign_Refused()
    {
        AircraftState ownship = MakeAircraft();

        CommandResult result = Dispatch(new FollowCommand("OWN1", true), ownship);

        Assert.False(result.Success);
        Assert.Equal(SelfFollowMessage, result.Message);
        Assert.False(ownship.Approach.HasReportedTrafficInSight);
    }

    [Fact]
    public void Follow_OwnCallsign_Refused()
    {
        AircraftState ownship = MakeAircraft();
        ownship.Approach.HasReportedTrafficInSight = true;

        CommandResult result = Dispatch(new FollowCommand("OWN1", false), ownship);

        Assert.False(result.Success);
        Assert.Equal(SelfFollowMessage, result.Message);
    }

    [Fact]
    public void Follow_BareWithOwnCallsignLastReported_Refused()
    {
        AircraftState ownship = MakeAircraft();
        ownship.Approach.HasReportedTrafficInSight = true;
        ownship.Approach.LastReportedTrafficCallsign = "OWN1";

        CommandResult result = Dispatch(new FollowCommand(null, false), ownship);

        Assert.False(result.Success);
        Assert.Equal(SelfFollowMessage, result.Message);
    }

    private static CommandResult Dispatch(ParsedCommand command, AircraftState ownship)
    {
        DispatchContext ctx = TestDispatch.Context(Random.Shared, findAircraft: cs => cs == "OWN1" ? ownship : null);
        return CommandDispatcher.Dispatch(command, ownship, ctx);
    }

    private static AircraftState MakeAircraft() =>
        new()
        {
            Callsign = "OWN1",
            AircraftType = "B738",
            Position = new LatLon(37.75, -122.221),
            TrueHeading = new TrueHeading(0),
            TrueTrack = new TrueHeading(0),
            Altitude = 3000,
            IndicatedAirspeed = 250,
            FlightPlan = new AircraftFlightPlan { Destination = "KOAK" },
        };
}
