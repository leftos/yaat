using Xunit;

namespace Yaat.Phraseology.Tests;

/// <summary>The words of a pilot's first call-ups, both texts written out.</summary>
public class PilotWordsTests
{
    private static readonly Name Station = new("Oakland Ground", "Oakland Ground");
    private static readonly Said Callsign = new("N5", "november five");
    private static readonly FlightTo ToNapa = new(true, new Name("Napa Airport", "Napa Airport"));

    private static Said Say(PilotCallItem item, WakeWord wake) =>
        PilotWords.Say(new Utterance(new CallsignForms(Callsign, null, wake), new Framing(Station, CallsignPlace.First, CallsignPlace.Left), [item]));

    private static void AssertSays(PilotCallItem item, string written, string spoken)
    {
        Said said = Say(item, WakeWord.None);

        Assert.Equal(written, said.Written);
        Assert.Equal(spoken, said.Spoken);
        Assert.Null(said.WrittenForInstructor);
    }

    [Fact]
    public void ReadyToTaxi_NamesThePlaceAtisAndDestination() =>
        AssertSays(
            new RequestItem(RequestKind.ReadyToTaxi, new CallPlace.AtStand(new StandName(StandNoun.Gate, "F8")), 'A', ToNapa),
            "Oakland Ground, at gate F8, with information Alpha, VFR to Napa Airport, ready to taxi.",
            "Oakland Ground, november five at gate foxtrot eight, with information Alpha, VFR to Napa Airport, ready to taxi."
        );

    [Fact]
    public void ReadyToTaxi_WithNoAtisOrDestination_SaysNeither() =>
        AssertSays(
            new RequestItem(RequestKind.ReadyToTaxi, new CallPlace.Ramp(), null, null),
            "Oakland Ground, at the ramp, ready to taxi.",
            "Oakland Ground, november five at the ramp, ready to taxi."
        );

    [Fact]
    public void TaxiToParking_LeavesTheDestinationOut() =>
        AssertSays(
            new RequestItem(RequestKind.TaxiToParking, new CallPlace.OnTaxiway("B6"), 'z', ToNapa),
            "Oakland Ground, on taxiway B6, with information Zulu, request taxi to parking.",
            "Oakland Ground, november five on taxiway bravo six, with information Zulu, request taxi to parking."
        );

    [Fact]
    public void Pushback_LeavesTheDestinationOut() =>
        AssertSays(
            new RequestItem(RequestKind.Pushback, new CallPlace.AtStand(new StandName(StandNoun.Parking, "GA13")), 'A', ToNapa),
            "Oakland Ground, at parking GA13, with information Alpha, request pushback.",
            "Oakland Ground, november five at parking golf alpha one three, with information Alpha, request pushback."
        );

    [Fact]
    public void StillWaitingOnPushback_PutsACommaAfterTheCallsign() =>
        AssertSays(
            new StillWaitingOnPushbackItem(new CallPlace.AtStand(new StandName(StandNoun.Gate, "29"))),
            "Oakland Ground, still waiting on pushback at gate 29.",
            "Oakland Ground, november five, still waiting on pushback at gate two nine."
        );

    [Fact]
    public void HoldingShortReady_NamesTheRunway() =>
        AssertSays(
            new HoldingShortReadyItem("08R"),
            "Oakland Ground, holding short runway 8R, ready for departure.",
            "Oakland Ground, november five holding short runway eight right, ready for departure."
        );

    [Fact]
    public void LinedUpReady_NamesTheRunway() =>
        AssertSays(new LinedUpReadyItem("28L"), "Oakland Ground, runway 28L, ready.", "Oakland Ground, november five runway two eight left, ready.");

    [Theory]
    [InlineData(WakeWord.Heavy, "november five heavy runway")]
    [InlineData(WakeWord.Super, "november five super runway")]
    public void WakeWord_FollowsTheSpokenCallsign(WakeWord wake, string expected)
    {
        Said said = Say(new LinedUpReadyItem("1"), wake);

        Assert.Equal($"Oakland Ground, {expected} one, ready.", said.Spoken);
        Assert.Equal("Oakland Ground, runway 1, ready.", said.Written);
    }

    public static TheoryData<CallPlace, string, string> Places() =>
        new()
        {
            { new CallPlace.Ramp(), "at the ramp", "at the ramp" },
            { new CallPlace.AtStand(new StandName(StandNoun.None, "KILO RAMP")), "at KILO RAMP", "at kilo ramp" },
            { new CallPlace.AtStand(new StandName(StandNoun.Spot, "9")), "at spot 9", "at spot nine" },
            {
                new CallPlace.PushedBackFrom(new StandName(StandNoun.Gate, "B22")),
                "pushed back from gate B22",
                "pushed back from gate bravo two two"
            },
            { new CallPlace.OnTaxiway("AA"), "on taxiway AA", "on taxiway alpha alpha" },
            {
                new CallPlace.HoldingShortAt(new HoldTarget(true, "01L", "1L"), "A"),
                "holding short of 1L at A",
                "holding short of one left at alpha"
            },
            {
                new CallPlace.HoldingShortAt(new HoldTarget(false, "TC", "TC"), "T41W"),
                "holding short of TC at T41W",
                "holding short of tango charlie at tango four one whiskey"
            },
        };

    [Theory]
    [MemberData(nameof(Places))]
    public void Place_ReadsInBothForms(CallPlace place, string written, string spoken) =>
        Assert.Equal(new Said(written, spoken), PilotWords.PlaceWords(place));

    [Theory]
    [InlineData("SPOT7", "7")]
    [InlineData("SPOT-7", "7")]
    [InlineData("spot 7", "7")]
    [InlineData("SPOT", "SPOT")]
    [InlineData("SPOTA", "SPOTA")]
    public void SpotName_DropsARepeatedNounFromTheWrittenForm(string name, string written) =>
        Assert.Equal($"at spot {written}", PilotWords.PlaceWords(new CallPlace.AtStand(new StandName(StandNoun.Spot, name))).Written);

    [Fact]
    public void StandName_UnderAnotherNoun_KeepsItsSpotWord() =>
        Assert.Equal("at gate SPOT7", PilotWords.PlaceWords(new CallPlace.AtStand(new StandName(StandNoun.Gate, "SPOT7"))).Written);

    [Theory]
    [InlineData(null, "")]
    [InlineData('a', ", with information Alpha")]
    [InlineData('Z', ", with information Zulu")]
    [InlineData('3', ", with information 3")]
    public void AtisClause_NamesTheLetter(char? letter, string expected) => Assert.Equal(expected, PilotWords.AtisClause(letter));

    [Fact]
    public void EveryPilotCallItem_HasWords()
    {
        PilotCallItem[] items =
        [
            new RequestItem(RequestKind.Pushback, new CallPlace.Ramp(), null, null),
            new StillWaitingOnPushbackItem(new CallPlace.Ramp()),
            new HoldingShortReadyItem("28R"),
            new LinedUpReadyItem("28R"),
        ];

        Assert.Equal(Kinds(typeof(PilotCallItem)), items.Select(i => i.GetType().Name).Order());
        Assert.All(items, AssertSaysMoreThanItsFrame);
        Assert.All(Enum.GetValues<RequestKind>(), kind => AssertSaysMoreThanItsFrame(new RequestItem(kind, new CallPlace.Ramp(), null, null)));
    }

    private static void AssertSaysMoreThanItsFrame(PilotCallItem item)
    {
        Said said = Say(item, WakeWord.None);

        Assert.Matches("^Oakland Ground, \\w", said.Written);
        Assert.Matches("^Oakland Ground, november five,? \\w", said.Spoken);
    }

    [Fact]
    public void EveryPlace_IsCoveredAndHasWords()
    {
        List<CallPlace> places = [.. Places().Select(row => row.Data.Item1)];

        Assert.Equal(Kinds(typeof(CallPlace)), places.Select(p => p.GetType().Name).Distinct().Order());
        Assert.All(places, place => Assert.NotEmpty(PilotWords.PlaceWords(place).Spoken));
    }

    [Theory]
    [InlineData(false, CallsignPlace.First, CallsignPlace.Left)]
    [InlineData(true, CallsignPlace.Last, CallsignPlace.Left)]
    [InlineData(true, CallsignPlace.First, CallsignPlace.First)]
    public void Say_RefusesAFramingThisFamilyDoesNotUse(bool named, CallsignPlace spoken, CallsignPlace written)
    {
        var utterance = new Utterance(
            new CallsignForms(Callsign, null, WakeWord.None),
            new Framing(named ? Station : null, spoken, written),
            [new LinedUpReadyItem("1")]
        );

        Assert.Throws<ArgumentException>(() => PilotWords.Say(utterance));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Say_RefusesAnythingButOnePilotCall(int calls)
    {
        var utterance = new Utterance(
            new CallsignForms(Callsign, null, WakeWord.None),
            new Framing(Station, CallsignPlace.First, CallsignPlace.Left),
            [.. Enumerable.Repeat(new LinedUpReadyItem("1"), calls)]
        );

        Assert.Throws<ArgumentException>(() => PilotWords.Say(utterance));
    }

    private static IEnumerable<string> Kinds(Type family) =>
        family.Assembly.GetTypes().Where(t => t.IsSubclassOf(family) && !t.IsAbstract).Select(t => t.Name).Order();
}
