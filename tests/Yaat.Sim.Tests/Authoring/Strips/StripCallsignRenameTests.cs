using Xunit;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Authoring.Strips;

/// <summary>
/// The callsign rename over the strip references it is keyed to: an arrival's own owned step stays owned, another
/// aircraft's half-strip key follows, and an unrelated id, a callsign the old one is a prefix of or has as its own prefix,
/// and a note that only contains the callsign are left alone. Ownership comes from <see cref="StripPresets"/>, the reader
/// the editor uses.
/// </summary>
public class StripCallsignRenameTests
{
    private const string ArrivalCallsign = "CS";

    private static readonly StartingConditions Airborne = new()
    {
        Type = "Coordinates",
        Coordinates = new ScenarioCoordinates { Lat = 37.85, Lon = -122.3 },
        Altitude = 6000,
        Speed = 250,
    };

    public StripCallsignRenameTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static ScenarioAircraft Aircraft(string callsign, string departure, string destination) =>
        new()
        {
            Id = "a1",
            AircraftId = callsign,
            AircraftType = "B738",
            StartingConditions = Airborne,
            FlightPlan = new ScenarioFlightPlan
            {
                Rules = "IFR",
                Departure = departure,
                Destination = destination,
                CruiseAltitude = 35000,
            },
        };

    private static ScenarioAircraft Arrival(string callsign) => Aircraft(callsign, "KSEA", "KOAK");

    private static ScenarioAircraft Departure(string callsign) => Aircraft(callsign, "KOAK", "KSEA");

    private static PresetCommand Preset(string id, string command) =>
        new()
        {
            Id = id,
            Command = command,
            TimeOffset = 0,
        };

    [Fact]
    public void ArrivalsOwnedSteps_StayOwned_UnderTheNewCallsign()
    {
        ScenarioAircraft arrival = Arrival(ArrivalCallsign);
        arrival.PresetCommands = [Preset("P1", "AN ARRIVAL_CS 10 X")];
        var scenario = new Scenario { Aircraft = [arrival] };
        StripStep before = Assert.Single(StripPresets.Read(arrival, "OAK", []).Owned);

        int rewritten = StripCallsignRename.Rename(scenario, ArrivalCallsign, "NEWCS");
        arrival.AircraftId = "NEWCS";

        Assert.Equal(1, rewritten);
        Assert.Equal("AN ARRIVAL_NEWCS 10 X", arrival.PresetCommands[0].Command);
        (IReadOnlyList<StripStep> owned, IReadOnlyList<StripStep> external) = StripPresets.Read(arrival, "OAK", []);
        Assert.Empty(external);
        StripStep after = Assert.Single(owned);
        Assert.Equal((before.Kind, before.Box?.Canonical, before.Text), (after.Kind, after.Box?.Canonical, after.Text));
    }

    [Fact]
    public void AnotherAircraftsKeyedHalfStrip_FollowsTheRename()
    {
        ScenarioAircraft other = Departure("SWA1");
        other.PresetCommands = [Preset("P9", "HSD OAK/Local/1 CS")];
        var scenario = new Scenario { Aircraft = [Arrival(ArrivalCallsign), other] };

        Assert.Equal(1, StripCallsignRename.Rename(scenario, ArrivalCallsign, "NEWCS"));

        Assert.Equal("HSD OAK/Local/1 NEWCS", other.PresetCommands[0].Command);
    }

    [Fact]
    public void AnUnrelatedId_AndAShorterCallsignSharingTheOldOnesPrefix_AreUntouched()
    {
        ScenarioAircraft own = Arrival("N123");
        own.PresetCommands = [Preset("P1", "AN ARRIVAL_N123 10 X"), Preset("P2", "STRIP STRIP_N123 OAK/Local/1")];
        ScenarioAircraft other = Departure("SWA1");
        other.PresetCommands = [Preset("P3", "STRIP STRIP_OTHER OAK/Local/1"), Preset("P4", "HSD N12")];
        var scenario = new Scenario { Aircraft = [own, other] };

        Assert.Equal(2, StripCallsignRename.Rename(scenario, "N123", "N456"));

        Assert.Equal("AN ARRIVAL_N456 10 X", own.PresetCommands[0].Command);
        Assert.Equal("STRIP STRIP_N456 OAK/Local/1", own.PresetCommands[1].Command);
        Assert.Equal("STRIP STRIP_OTHER OAK/Local/1", other.PresetCommands[0].Command);
        Assert.Equal("HSD N12", other.PresetCommands[1].Command);
    }

    [Fact]
    public void APresetWithNoStripCommand_IsByteIdentical()
    {
        ScenarioAircraft own = Departure(ArrivalCallsign);
        own.PresetCommands = [Preset("P1", "FH 090; DM 30")];
        var scenario = new Scenario { Aircraft = [own] };

        Assert.Equal(0, StripCallsignRename.Rename(scenario, ArrivalCallsign, "NEWCS"));

        Assert.Equal("FH 090; DM 30", own.PresetCommands[0].Command);
    }

    [Fact]
    public void ANoteThatMerelyContainsTheCallsign_IsUntouched()
    {
        ScenarioAircraft own = Departure("N123");
        own.PresetCommands = [Preset("P1", "AN 10 N123")];
        var scenario = new Scenario { Aircraft = [own] };

        Assert.Equal(0, StripCallsignRename.Rename(scenario, "N123", "N456"));

        Assert.Equal("AN 10 N123", own.PresetCommands[0].Command);
    }

    [Fact]
    public void SameOrEmptyCallsign_ChangesNothing()
    {
        ScenarioAircraft own = Departure("N123");
        own.PresetCommands = [Preset("P1", "STRIP STRIP_N123 OAK/Local/1")];
        var scenario = new Scenario { Aircraft = [own] };

        Assert.Equal(0, StripCallsignRename.Rename(scenario, "N123", "n123"));
        Assert.Equal(0, StripCallsignRename.Rename(scenario, "", "N456"));
        Assert.Equal(0, StripCallsignRename.Rename(scenario, "N123", ""));
        Assert.Equal(0, StripCallsignRename.Rename(scenario, "N123", "  "));

        Assert.Equal("STRIP STRIP_N123 OAK/Local/1", own.PresetCommands[0].Command);
    }

    [Fact]
    public void OnlyTheCommandsOwnId_IsRewritten_NotTheSameTextInItsNote()
    {
        ScenarioAircraft own = Arrival("N123");
        own.PresetCommands = [Preset("P1", "AN ARRIVAL_N123 10 see ARRIVAL_N123")];
        var scenario = new Scenario { Aircraft = [own] };

        Assert.Equal(1, StripCallsignRename.Rename(scenario, "N123", "N456"));

        Assert.Equal("AN ARRIVAL_N456 10 see ARRIVAL_N123", own.PresetCommands[0].Command);
    }

    [Fact]
    public void ANoteTextThatIsOnlyAnId_IsUntouched()
    {
        ScenarioAircraft own = Arrival("N123");
        own.PresetCommands = [Preset("P1", "AN 10 ARRIVAL_N123")];
        var scenario = new Scenario { Aircraft = [own] };

        Assert.Equal(0, StripCallsignRename.Rename(scenario, "N123", "N456"));

        Assert.Equal("AN 10 ARRIVAL_N123", own.PresetCommands[0].Command);
    }

    [Fact]
    public void HsoHssAndHsmKeys_FollowTheRename()
    {
        ScenarioAircraft other = Departure("SWA1");
        other.PresetCommands = [Preset("P1", "HSO OAK/Local/1 N123"), Preset("P2", "HSS OAK/Local/1 N123"), Preset("P3", "HSM N123 OAK/Local 1/1")];
        var scenario = new Scenario { Aircraft = [Arrival("N123"), other] };

        Assert.Equal(3, StripCallsignRename.Rename(scenario, "N123", "N456"));

        Assert.Equal("HSO OAK/Local/1 N456", other.PresetCommands[0].Command);
        Assert.Equal("HSS OAK/Local/1 N456", other.PresetCommands[1].Command);
        Assert.Equal("HSM N456 OAK/Local 1/1", other.PresetCommands[2].Command);
    }

    [Fact]
    public void AThenSeparator_RewritesBothCommands()
    {
        ScenarioAircraft own = Arrival("N123");
        own.PresetCommands = [Preset("P1", "AN ARRIVAL_N123 10 X THEN HSD N123")];
        var scenario = new Scenario { Aircraft = [own] };

        Assert.Equal(1, StripCallsignRename.Rename(scenario, "N123", "N456"));

        Assert.Equal("AN ARRIVAL_N456 10 X THEN HSD N456", own.PresetCommands[0].Command);
    }

    [Fact]
    public void AConditionLedSegment_RewritesItsKey()
    {
        ScenarioAircraft other = Departure("SWA1");
        other.PresetCommands = [Preset("P1", "AT SUNOL HSO N123")];
        var scenario = new Scenario { Aircraft = [Arrival("N123"), other] };

        Assert.Equal(1, StripCallsignRename.Rename(scenario, "N123", "N456"));

        Assert.Equal("AT SUNOL HSO N456", other.PresetCommands[0].Command);
    }

    [Fact]
    public void ATwoCommandSegment_IsLeftAlone()
    {
        ScenarioAircraft other = Departure("SWA1");
        other.PresetCommands = [Preset("P1", "HSD N123 DM 30")];
        var scenario = new Scenario { Aircraft = [Arrival("N123"), other] };

        Assert.Equal(0, StripCallsignRename.Rename(scenario, "N123", "N456"));

        Assert.Equal("HSD N123 DM 30", other.PresetCommands[0].Command);
    }

    [Fact]
    public void ALowercaseId_IsRewritten()
    {
        ScenarioAircraft own = Arrival("N123");
        own.PresetCommands = [Preset("P1", "AN arrival_n123 10 X")];
        var scenario = new Scenario { Aircraft = [own] };

        Assert.Equal(1, StripCallsignRename.Rename(scenario, "N123", "N456"));

        Assert.Equal("AN ARRIVAL_N456 10 X", own.PresetCommands[0].Command);
    }

    [Fact]
    public void ALongerCallsignSharingTheOldOneAsItsPrefix_IsUntouched()
    {
        ScenarioAircraft own = Arrival("N123AB");
        own.PresetCommands = [Preset("P1", "AN ARRIVAL_N123ABC 10 X")];
        var scenario = new Scenario { Aircraft = [own] };

        Assert.Equal(0, StripCallsignRename.Rename(scenario, "N123AB", "N456CD"));

        Assert.Equal("AN ARRIVAL_N123ABC 10 X", own.PresetCommands[0].Command);
    }

    [Fact]
    public void ARenameMap_RewritesEachTokenOnce_NeverChaining()
    {
        ScenarioAircraft first = Arrival("N1");
        first.PresetCommands = [Preset("P1", "AN ARRIVAL_N1 10 X")];
        ScenarioAircraft second = Arrival("N11");
        second.PresetCommands = [Preset("P2", "AN ARRIVAL_N11 10 X")];
        var scenario = new Scenario { Aircraft = [first, second] };
        var renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["N1"] = "N11", ["N11"] = "N1111" };

        Assert.Equal(2, StripCallsignRename.Rename(scenario, renames));

        Assert.Equal("AN ARRIVAL_N11 10 X", first.PresetCommands[0].Command);
        Assert.Equal("AN ARRIVAL_N1111 10 X", second.PresetCommands[0].Command);
    }
}
