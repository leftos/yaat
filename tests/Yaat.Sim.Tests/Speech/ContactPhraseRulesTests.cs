using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;
using Yaat.Sim.Speech;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Speech;

/// <summary>
/// The spoken frequency transfers ("contact hayward tower one two zero point two", "monitor tower"), the push that faces a
/// way ("push onto alfa approved face southwest") and the taxi that waits for traffic ("behind alaska two forty six taxi alfa
/// charlie"), from phrases controllers said, beside the phrases with the same words that mean something else.
/// </summary>
public class ContactPhraseRulesTests
{
    public ContactPhraseRulesTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static string? Canonical(string transcript) => PhraseologyMapper.Map(transcript, MapContext.Empty)?.CanonicalCommand;

    [Theory]
    [InlineData("oscar two forty six contact departure", "CT DEP")]
    [InlineData("eight twelve seventy four contact maui approach", "CT MAUI APPROACH")]
    [InlineData("november one two three alfa bravo contact hayward tower one two zero point two", "CT 120.2")]
    [InlineData("ups twenty nine fifty six heavy contact tower one two seven point two", "CT 127.2")]
    [InlineData("execjet six thirteen contact hayward tower one two zero point two good day", "CT 120.2")]
    [InlineData(
        "november one two three alfa bravo descend to at or below one thousand four hundred and radar services are terminated "
            + "keep your code contact hayward tower see you later",
        "CT HAYWARD TOWER"
    )]
    [InlineData("contact the other ground on point seven five", "CT 121.75")]
    [InlineData("contact ground point eight", "CT 121.8")]
    [InlineData("contact ground 121.9", "CT 121.9")]
    [InlineData("contact san francisco tower", "CT SAN FRANCISCO TOWER")]
    [InlineData("contact oakland center one three four point four five", "CT 134.45")]
    [InlineData("contact tower", "CT TWR")]
    [InlineData("contact ground", "CT GND")]
    [InlineData("contact the ground", "CT GND")]
    [InlineData("contact approach", "CT APP")]
    [InlineData("contact center", "CT CTR")]
    [InlineData("november eight zero whiskey you can monitor tower", "MON TWR")]
    [InlineData("united nineteen fourteen passing hotel you can monitor tower", "MON TWR")]
    [InlineData("monitor ground point seven", "MON 121.7")]
    [InlineData("monitor oakland tower one one eight point three", "MON 118.3")]
    [InlineData(
        "fedex five six eight heavy reduce speed one seven zero knots contact oakland tower one two seven point two good day",
        "SPD 170, CT 127.2"
    )]
    [InlineData("fly heading three six zero contact departure", "FH 360, CT DEP")]
    [InlineData("taxi via alfa charlie contact ground", "TAXI A C, CT GND")]
    [InlineData("taxi via alfa charlie then contact ground point seven", "TAXI A C, CT 121.7")]
    [InlineData("contact hayward tower one two zero point two one two zero point two", "CT 120.2")]
    [InlineData("monitor ground point seven point seven", "MON 121.7")]
    [InlineData("contact tower one two zero niner one two zero niner", "CT 120.9")]
    [InlineData("contact departure one two zero niner", "CT 120.9")]
    [InlineData("contact oakland tower one one eight three", "CT 118.3")]
    [InlineData("contact tower on one one eight three", "CT 118.3")]
    [InlineData("monitor tower one one eight three", "MON 118.3")]
    [InlineData("contact departure one two six eight seven", "CT 126.87")]
    [InlineData("contact norcal departure one two four three two five", "CT 124.325")]
    [InlineData("contact norcal departure 124.325", "CT 124.325")]
    [InlineData("contact center one three six six five", "CT 136.65")]
    [InlineData("contact tower runway three zero", "CT TWR")]
    [InlineData("contact tower runway one two zero point two", "CT TWR")]
    public void ContactAndMonitor(string transcript, string expected) => Assert.Equal(expected, Canonical(transcript));

    [Theory]
    [InlineData("west jet eighteen fifty three push onto alfa approved face southwest", "PUSH A FACE SW")]
    [InlineData("american two five four push onto alfa face southwest", "PUSH A FACE SW")]
    [InlineData("push onto alfa approved facing south west", "PUSH A FACE SW")]
    [InlineData("pushback onto alfa approved tail north", "PUSH A TAIL N")]
    public void PushOntoATaxiwayFacingAWay(string transcript, string expected) => Assert.Equal(expected, Canonical(transcript));

    [Theory]
    [InlineData("united twelve seventy four behind alaska two forty six taxi alfa charlie", "GIVEWAY ASA246 TAXI A C")]
    [InlineData("behind the delta five twelve taxi via alfa charlie", "GIVEWAY DAL512 TAXI A C")]
    [InlineData("give way to delta five twelve taxi via alfa charlie", "GIVEWAY DAL512 TAXI A C")]
    [InlineData("behind delta five twelve taxi alfa charlie contact ground point seven", "CT 121.7; GIVEWAY DAL512 TAXI A C")]
    [InlineData("behind delta five twelve taxi alfa charlie monitor ground point seven", "MON 121.7; GIVEWAY DAL512 TAXI A C")]
    [InlineData("squawk one two zero one behind delta five twelve taxi alfa charlie contact ground", "SQ 1201, CT GND; GIVEWAY DAL512 TAXI A C")]
    [InlineData("behind delta five twelve taxi to runway two eight right via alfa charlie", "GIVEWAY DAL512 TAXI A C 28R")]
    [InlineData("behind the delta five twelve taxi to runway two eight right via alfa charlie", "GIVEWAY DAL512 TAXI A C 28R")]
    [InlineData("behind delta five twelve runway two eight right taxi via alfa charlie", "GIVEWAY DAL512 TAXI A C 28R")]
    [InlineData("behind delta five twelve then taxi via alfa charlie", "GIVEWAY DAL512 TAXI A C")]
    [InlineData("give way to the delta five twelve taxi via alfa charlie", "GIVEWAY DAL512 TAXI A C")]
    [InlineData("give way to delta five twelve taxi via alfa hold short of bravo", "GIVEWAY DAL512 TAXI A HS B")]
    [InlineData("give way to delta five twelve taxi alfa hold short of bravo", "GIVEWAY DAL512 TAXI A HS B")]
    [InlineData("behind delta five twelve taxi via alfa hold short of runway two eight right", "GIVEWAY DAL512 TAXI A HS 28R")]
    [InlineData("behind delta five twelve taxi via alfa hold short of spot one seven", "GIVEWAY DAL512 TAXI A HS $17")]
    [InlineData("behind delta five twelve taxi to spot six via alfa", "GIVEWAY DAL512 TAXI A $6")]
    [InlineData("behind delta five twelve heavy taxi via alfa charlie", "GIVEWAY DAL512 TAXI A C")]
    [InlineData("behind delta five twelve super taxi via alfa charlie", "GIVEWAY DAL512 TAXI A C")]
    [InlineData("behind delta five twelve heavy taxi via alfa charlie contact ground point seven", "CT 121.7; GIVEWAY DAL512 TAXI A C")]
    public void BehindTrafficThenTaxi(string transcript, string expected)
    {
        string? canonical = Canonical(transcript);

        Assert.Equal(expected, canonical);
        ParsedBlock last = CommandParser.ParseCompound(canonical!).Value!.Blocks[^1];
        Assert.IsType<GiveWayCondition>(last.Condition);
        Assert.IsType<TaxiCommand>(Assert.Single(last.Commands));
    }

    [Theory]
    [InlineData("behind delta five twelve", "taxi to runway two eight right")]
    [InlineData("behind the delta five twelve", "taxi via alfa charlie cross runway two eight left hold short of runway two eight right")]
    [InlineData("give way to delta five twelve", "taxi via alfa hold short of charlie at juliett")]
    [InlineData("give way to the delta five twelve", "runway three zero taxi via bravo charlie cross runway two eight right")]
    public void ATaxiBehindTraffic_IsTheTaxiAloneBehindItsCondition(string traffic, string taxi)
    {
        string? alone = Canonical(taxi);

        Assert.StartsWith("TAXI ", alone, StringComparison.Ordinal);
        Assert.Equal($"GIVEWAY DAL512 {alone}", Canonical($"{traffic} {taxi}"));
    }

    [Theory]
    [InlineData("behind delta five twelve taxi to the ramp")]
    [InlineData("give way to the delta five twelve taxi when ready")]
    [InlineData("behind delta five twelve taxi alfa then the ramp hold short of bravo")]
    [InlineData("behind the cessna taxi via alfa charlie")]
    [InlineData("give way to the company traffic taxi via alfa charlie")]
    [InlineData("behind delta five twelve on your right taxi via alfa")]
    [InlineData("give way to delta five twelve on alfa taxi via bravo")]
    [InlineData("behind delta five twelve taxi hold short of bravo")]
    public void ATaxiBehindTrafficThatCannotBeRead_IsNotGivenWithoutItsRestriction(string transcript) => Assert.Null(Canonical(transcript));

    [Fact]
    public void AnUnreadTaxiBehindTraffic_LeavesTheContactAfterIt() =>
        Assert.Equal("CT 121.7", Canonical("behind delta five twelve taxi to the ramp contact ground point seven"));

    [Fact]
    public void ATaxiAfterUnreadWordsBehindTraffic_LeavesTheContactAfterIt() =>
        Assert.Equal("CT 121.7", Canonical("behind delta five twelve on your right taxi via alfa contact ground point seven"));

    [Fact]
    public void DisregardAfterTheTraffic_TakesTheRestrictionBack() =>
        Assert.Equal("TAXI A", Canonical("give way to delta five twelve disregard taxi via alfa"));

    [Fact]
    public void ATrafficCallsignNotOnFrequency_GivesNoTaxiWithoutItsRestriction()
    {
        MapContext context = MapContext.Empty with { ActiveCallsigns = ["SWA5"] };

        Assert.Null(PhraseologyMapper.Map("behind delta five twelve taxi via alfa charlie", context)?.CanonicalCommand);
    }

    /// <summary>A change of frequency waits for no traffic: the pilot leaves at once and taxies when the traffic has passed.</summary>
    [Fact]
    public void AContactBehindATaxiThatWaits_IsFollowedOnReceipt()
    {
        ArtccConfigRoot? zoa = TestArtccConfig.LoadZoa();
        Assert.SkipWhen(zoa is null, "ZOA config not available");
        SimulationEngine engine = AiTestFixture.Load(TwoParkedAtOak, zoa!, 7, []);
        string? canonical = Canonical("behind delta five twelve taxi via charlie delta contact ground point seven five");

        CommandResult result = engine.SendCommand(AiTestFixture.Callsign, canonical!);

        Assert.True(result.Success, result.Message);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        Assert.Equal("OAK_GND", aircraft.TunedPosition?.Callsign);
        Assert.Null(aircraft.Ground.AssignedTaxiRoute);
        Assert.Contains(aircraft.DeferredDispatches, d => d.GiveWayTarget == "DAL512");
    }

    private const string TwoParkedAtOak = """
        {
          "id": "behind-traffic",
          "name": "Two parked at OAK",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N152SP",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "SIG1" },
              "flightplan": {
                "rules": "VFR",
                "departure": "KOAK", "destination": "KOAK", "cruiseAltitude": 1500, "cruiseSpeed": 100,
                "route": "", "remarks": "", "aircraftType": "C172"
              }
            },
            {
              "id": "a2",
              "aircraftId": "DAL512",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "NEW1" },
              "flightplan": {
                "rules": "VFR",
                "departure": "KOAK", "destination": "KOAK", "cruiseAltitude": 1500, "cruiseSpeed": 100,
                "route": "", "remarks": "", "aircraftType": "C172"
              }
            }
          ]
        }
        """;

    [Theory]
    [InlineData("cleared for the contact approach")]
    [InlineData("cleared for a contact approach")]
    [InlineData("clear contact approach")]
    [InlineData("unable contact approach")]
    [InlineData("negative the contact approach")]
    [InlineData("request contact approach")]
    [InlineData("are you requesting a contact approach")]
    [InlineData("expect the contact approach")]
    [InlineData("do not contact tower")]
    [InlineData("don't contact tower yet")]
    [InlineData("do not yet contact tower")]
    [InlineData("not to contact ground")]
    [InlineData("stand by to contact tower")]
    [InlineData("expect to contact departure")]
    [InlineData("unable to contact tower")]
    [InlineData("when airborne contact departure")]
    [InlineData("once airborne contact departure one two zero point nine")]
    [InlineData("until advised monitor tower")]
    [InlineData("until further advised monitor tower")]
    [InlineData("after departure contact norcal departure")]
    [InlineData("if you lose the airport contact tower")]
    [InlineData("contact tower one five zero point two")]
    [InlineData("contact tower one one seven niner")]
    [InlineData("contact tower one two zero")]
    [InlineData("contact tower point seven")]
    [InlineData("contact hayward tower one two")]
    [InlineData("contact ground one two one niner two five zero")]
    public void NoTransfer(string transcript) => Assert.Null(Canonical(transcript));

    [Theory]
    [InlineData("turn left when able contact ground point seven", "CT 121.7")]
    [InlineData("you can contact ground", "CT GND")]
    [InlineData("maintain two thousand until established contact tower", "CT TWR")]
    [InlineData("maintain one eight zero until BALTR contact tower one two zero point two", "CT 120.2")]
    [InlineData("if able turn left at charlie contact ground point seven", "CT 121.7")]
    [InlineData("cleared for the option contact norcal approach", "COPT, CT NORCAL APPROACH")]
    [InlineData("when you hear the traffic on the other side of it contact tower", "CT TWR")]
    public void StillATransfer(string transcript, string expected) => Assert.EndsWith(expected, Canonical(transcript), StringComparison.Ordinal);

    [Theory]
    [InlineData("radar contact", "(null)")]
    [InlineData("radar contact say altitude", "SALT")]
    [InlineData("radar contact altimeter two nine eight six", "(null)")]
    [InlineData("radar contact lost", "(null)")]
    [InlineData("radar contact departure", "(null)")]
    [InlineData("cleared contact approach", "(null)")]
    [InlineData("would like to contact the tower", "(null)")]
    [InlineData("maintain visual contact", "(null)")]
    [InlineData("visual contact tower", "(null)")]
    [InlineData("negative contact", "(null)")]
    [InlineData("negative contact approach", "(null)")]
    [InlineData("lost contact", "(null)")]
    [InlineData("lost contact tower", "(null)")]
    [InlineData("report in contact", "(null)")]
    [InlineData("in contact ground", "(null)")]
    [InlineData("monitor atis", "(null)")]
    [InlineData("monitor the frequency", "(null)")]
    [InlineData("behind the landing traffic line up and wait", "LUAW")]
    [InlineData("get in behind the seven three there", "(null)")]
    [InlineData("wait for your company to leave the line behind you then push to taxilane yankee", "(null)")]
    [InlineData("you're number two behind november three four six golf", "GIVEWAY N346G")]
    [InlineData("push to spot six bravo", "(null)")]
    [InlineData("push onto spot six", "(null)")]
    [InlineData("push your discretion", "(null)")]
    [InlineData("push back your discretion", "(null)")]
    [InlineData("behind the cessna taxi alfa", "(null)")]
    [InlineData("behind the company taxi alfa charlie", "(null)")]
    [InlineData("taxi alfa charlie", "(null)")]
    [InlineData("say again all after contact tower", "AGAIN")]
    [InlineData("standby to monitor tower one two zero point two", "STBY")]
    public void TheSameWordsMeaningSomethingElse_KeepTheirOutput(string transcript, string expected) =>
        Assert.Equal(expected, Canonical(transcript) ?? "(null)");
}
