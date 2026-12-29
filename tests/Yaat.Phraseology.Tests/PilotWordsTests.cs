using Xunit;

namespace Yaat.Phraseology.Tests;

/// <summary>The words of a pilot's first call-ups, both texts written out.</summary>
public class PilotWordsTests
{
    private static readonly Name Station = new("Oakland Ground", "Oakland Ground");
    private static readonly Said Callsign = new("N5", "november five");
    private static readonly FlightTo ToNapa = new(true, new Name("Napa Airport", "Napa Airport"));

    private static readonly Framing CallUp = new(Station, CallsignPlace.First, CallsignPlace.Left);
    private static readonly Framing Recall = new(Station, CallsignPlace.First, CallsignPlace.First);
    private static readonly Framing CallsignLast = new(null, CallsignPlace.Last, CallsignPlace.Left);
    private static readonly Framing NoStation = new(null, CallsignPlace.First, CallsignPlace.Left);
    private static readonly Framing CallsignAlone = new(null, CallsignPlace.First, CallsignPlace.First);

    private static Said Say(PilotCallItem item, WakeWord wake) => Say(item, CallUp, wake);

    private static Said Say(PilotCallItem item, Framing framing, WakeWord wake) =>
        PilotWords.Say(new Utterance(new CallsignForms(Callsign, null, wake), framing, [item]));

    private static void AssertSays(PilotCallItem item, string written, string spoken) => AssertSays(Say(item, WakeWord.None), written, spoken);

    private static void AssertSays(Said said, string written, string spoken)
    {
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

    private static ClearanceRequestItem Clearance(char? atis, DepartureAsked departure) =>
        new(new CallPlace.AtStand(new StandName(StandNoun.Gate, "F8")), atis, departure);

    private static readonly Name Napa = new("Napa Airport", "Napa Airport");

    public static TheoryData<DepartureAsked, string, string> Departures() =>
        new()
        {
            { new DepartureAsked.IfrTo(Napa), ", IFR to Napa Airport", ", IFR to Napa Airport" },
            { new DepartureAsked.IfrTo(null), ", IFR", ", IFR" },
            { new DepartureAsked.Vfr(null, null), ", VFR departure", ", VFR departure" },
            { new DepartureAsked.Vfr(CompassPoint.North, null), ", VFR departure to the north", ", VFR departure to the north" },
            {
                new DepartureAsked.Vfr(CompassPoint.West, 4500),
                ", VFR departure to the west, at 4500",
                ", VFR departure to the west, at four thousand five hundred"
            },
            { new DepartureAsked.Vfr(null, 18000), ", VFR departure, at FL180", ", VFR departure, at flight level one eight zero" },
        };

    [Theory]
    [MemberData(nameof(Departures))]
    public void ClearanceRequest_NamesThePlaceAtisAndDeparture(DepartureAsked departure, string written, string spoken) =>
        AssertSays(
            Clearance('A', departure),
            $"Oakland Ground, at gate F8, with information Alpha{written}.",
            $"Oakland Ground, november five, at gate foxtrot eight, with information Alpha{spoken}."
        );

    [Fact]
    public void ClearanceRequest_WithNoAtis_SaysNone() =>
        AssertSays(
            Clearance(null, new DepartureAsked.IfrTo(null)),
            "Oakland Ground, at gate F8, IFR.",
            "Oakland Ground, november five, at gate foxtrot eight, IFR."
        );

    [Fact]
    public void ReleaseRequest_NamesTheRunwayAndTheField() =>
        AssertSays(
            new ReleaseRequestItem("08R", Napa),
            "Oakland Ground, runway 8R at Napa Airport, ready for departure, request release.",
            "Oakland Ground, november five, runway eight right at Napa Airport, ready for departure, request release."
        );

    public static TheoryData<ExitSpot, string, string> ExitSpots() =>
        new() { { new ExitSpot.OnTaxiway("B6"), "at B6", "at bravo six" }, { new ExitSpot.OnRunway("01L"), "on runway 1L", "on runway one left" } };

    [Theory]
    [MemberData(nameof(ExitSpots))]
    public void TaxiInRequest_NamesTheRunwayPlaceAndParking(ExitSpot spot, string written, string spoken) =>
        AssertSays(
            new TaxiInRequestItem("28R", spot, new StandName(StandNoun.Gate, "29")),
            $"Oakland Ground, clear of runway 28R {written}, taxi to gate 29.",
            $"Oakland Ground, november five, clear of runway two eight right {spoken}, taxi to gate two nine."
        );

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void TaxiInRequest_WithNoRunwayPlaceOrParking_SaysTheRunwayAndParking(string? runway) =>
        AssertSays(
            new TaxiInRequestItem(runway, null, null),
            "Oakland Ground, clear of the runway, taxi to parking.",
            "Oakland Ground, november five, clear of the runway, taxi to parking."
        );

    [Theory]
    [InlineData(StandNoun.None, "SPOT7", "SPOT7", "spot seven")]
    [InlineData(StandNoun.Parking, "SIG1", "parking SIG1", "parking sierra india golf one")]
    public void TaxiInRequest_SaysTheParkingAsNamed(StandNoun noun, string name, string written, string spoken)
    {
        Said said = Say(new TaxiInRequestItem(null, null, new StandName(noun, name)), WakeWord.None);

        Assert.Equal($"Oakland Ground, clear of the runway, taxi to {written}.", said.Written);
        Assert.Equal($"Oakland Ground, november five, clear of the runway, taxi to {spoken}.", said.Spoken);
    }

    [Theory]
    [InlineData(1, 1400, "1 mile south at 1400", "one mile south at one thousand four hundred")]
    [InlineData(12, 18000, "12 miles south at FL180", "one two miles south at flight level one eight zero")]
    [InlineData(2, 0, "2 miles south at ", "two miles south at ")]
    public void ClosedTrafficRequest_NamesDistanceDirectionAndAltitude(int miles, int altitude, string written, string spoken) =>
        AssertSays(
            new ClosedTrafficRequestItem(miles, CompassPoint.South, altitude, 'A'),
            $"Oakland Ground, {written}, request closed traffic, with information Alpha.",
            $"Oakland Ground, november five, {spoken}, request closed traffic, with information Alpha."
        );

    [Fact]
    public void OnFinalApproach_NamesTheApproach() =>
        AssertSays(
            new OnFinalApproachItem(new Name("RNAV Y 28R", "RNAV Yankee two eight right")),
            "Oakland Ground, RNAV Y 28R.",
            "Oakland Ground, november five, RNAV Yankee two eight right."
        );

    [Theory]
    [InlineData(1, "28R", 'A', "1-mile final runway 28R, with information Alpha", "one-mile final runway two eight right, with information Alpha")]
    [InlineData(12, "08R", null, "12-mile final runway 8R", "twelve-mile final runway eight right")]
    [InlineData(3, "the runway", null, "3-mile final runway THE RUNWAY", "three-mile final runway t h e   right u n w a y")]
    public void OnFinalMiles_NamesDistanceRunwayAndAtis(int miles, string runway, char? atis, string written, string spoken) =>
        AssertSays(new OnFinalMilesItem(miles, runway, atis), $"Oakland Ground, {written}.", $"Oakland Ground, november five {spoken}.");

    [Theory]
    [InlineData("Oakland Ground", WakeWord.None, "Oakland Ground, N5,", "Oakland Ground, november five,")]
    [InlineData("Oakland Ground", WakeWord.Super, "Oakland Ground, N5 super,", "Oakland Ground, november five super,")]
    [InlineData("", WakeWord.None, ", N5,", ", november five,")]
    public void InitialContactRecall_NamesTheCallsignInBothTexts(string station, WakeWord wake, string written, string spoken) =>
        AssertSays(
            Say(new InitialContactRecallItem(), Recall with { Station = new Name(station, station) }, wake),
            $"{written} how do you hear me?",
            $"{spoken} how do you hear me?"
        );

    [Theory]
    [InlineData(WakeWord.None, "november five")]
    [InlineData(WakeWord.Heavy, "november five heavy")]
    public void ApproachAssignmentRequest_EndsWithTheSpokenCallsign(WakeWord wake, string callsign) =>
        AssertSays(
            Say(new ApproachAssignmentRequestItem(), CallsignLast, wake),
            "request approach assignment.",
            $"request approach assignment, {callsign}."
        );

    [Fact]
    public void NothingToRepeat_TakesNoPeriod() =>
        AssertSays(Say(new NothingToRepeatItem(), NoStation, WakeWord.None), "I didn't say anything", "november five, I didn't say anything");

    [Theory]
    [InlineData(WakeWord.None, "N5", "november five")]
    [InlineData(WakeWord.Heavy, "N5 heavy", "november five heavy")]
    public void CallsignOnly_SaysNothingElse(WakeWord wake, string written, string spoken) =>
        AssertSays(Say(new CallsignOnlyItem(), CallsignAlone, wake), written, spoken);

    [Fact]
    public void EveryDepartureAndExitSpot_IsCovered()
    {
        Assert.Equal(Kinds(typeof(DepartureAsked)), Departures().Select(row => row.Data.Item1.GetType().Name).Distinct().Order());
        Assert.Equal(Kinds(typeof(ExitSpot)), ExitSpots().Select(row => row.Data.Item1.GetType().Name).Distinct().Order());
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

    /// <summary>One item of every kind, with the framing it takes.</summary>
    public static TheoryData<PilotCallItem, Framing> FramedItems() =>
        new()
        {
            { new RequestItem(RequestKind.Pushback, new CallPlace.Ramp(), null, null), CallUp },
            { new StillWaitingOnPushbackItem(new CallPlace.Ramp()), CallUp },
            { new HoldingShortReadyItem("28R"), CallUp },
            { new LinedUpReadyItem("28R"), CallUp },
            { Clearance(null, new DepartureAsked.IfrTo(null)), CallUp },
            { new ReleaseRequestItem("28R", Napa), CallUp },
            { new TaxiInRequestItem(null, null, null), CallUp },
            { new ClosedTrafficRequestItem(1, CompassPoint.North, 1000, null), CallUp },
            { new OnFinalApproachItem(new Name("ILS 28R", "ILS two eight right")), CallUp },
            { new OnFinalMilesItem(3, "28R", null), CallUp },
            { new InitialContactRecallItem(), Recall },
            { new ApproachAssignmentRequestItem(), CallsignLast },
            { new NothingToRepeatItem(), NoStation },
            { new CallsignOnlyItem(), CallsignAlone },
        };

    [Fact]
    public void EveryPilotCallItem_HasWords()
    {
        List<(PilotCallItem Item, Framing Framing)> rows = [.. FramedItems().Select(row => (row.Data.Item1, row.Data.Item2))];

        Assert.Equal(Kinds(typeof(PilotCallItem)), rows.Select(row => row.Item.GetType().Name).Order());
        Assert.All(rows.Where(row => row.Item is not CallsignOnlyItem), row => AssertSaysMoreThanItsFrame(row.Item, row.Framing));
        Assert.All(
            Enum.GetValues<RequestKind>(),
            kind => AssertSaysMoreThanItsFrame(new RequestItem(kind, new CallPlace.Ramp(), null, null), CallUp)
        );
    }

    private static void AssertSaysMoreThanItsFrame(PilotCallItem item, Framing framing)
    {
        Said said = Say(item, framing, WakeWord.None);

        string station = framing.Station is null ? "" : "Oakland Ground, ";
        Assert.Matches($"^{station}{Lead(framing.Written, "N5")}\\w", said.Written);
        Assert.Matches($"^{station}{Lead(framing.Spoken, "november five")}\\w", said.Spoken);
    }

    private static string Lead(CallsignPlace place, string callsign) => (place == CallsignPlace.First) ? $"{callsign},? " : "";

    [Fact]
    public void EveryPlace_IsCoveredAndHasWords()
    {
        List<CallPlace> places = [.. Places().Select(row => row.Data.Item1)];

        Assert.Equal(Kinds(typeof(CallPlace)), places.Select(p => p.GetType().Name).Distinct().Order());
        Assert.All(places, place => Assert.NotEmpty(PilotWords.PlaceWords(place).Spoken));
    }

    [Theory]
    [MemberData(nameof(FramedItems))]
    public void Say_RefusesEveryFramingButTheItemsOwn(PilotCallItem item, Framing own)
    {
        CallsignPlace[] places = Enum.GetValues<CallsignPlace>();
        IEnumerable<Framing> others =
            from station in new[] { Station, null }
            from spoken in places
            from written in places
            select new Framing(station, spoken, written) into framing
            where framing != own
            select framing;

        Assert.NotNull(Say(item, own, WakeWord.None));
        Assert.All(
            others,
            framing =>
            {
                ArgumentException refused = Assert.Throws<ArgumentException>(() => Say(item, framing, WakeWord.None));
                Assert.Contains(item.GetType().Name, refused.Message, StringComparison.Ordinal);
            }
        );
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
