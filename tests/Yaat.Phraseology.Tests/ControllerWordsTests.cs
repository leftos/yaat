using Xunit;

namespace Yaat.Phraseology.Tests;

/// <summary>What a controller says on the ground, written and spoken, from plain values.</summary>
public class ControllerWordsTests
{
    private static readonly RunwaysOnTheWay NoRunways = new([], null);
    private static readonly StandName GateS5 = new(StandNoun.Gate, "S5");
    private static readonly StandName ParkingRon9 = new(StandNoun.Parking, "RON9");
    private static readonly OperatedTraffic Company737 = new(new OwnCompany(), new Traffic(new Name("737", "seven thirty-seven"), WakeWord.None));
    private static readonly OperatedTraffic United777 = new(
        new OtherAirline(new Name("United", "united")),
        new Traffic(new Name("777", "triple seven"), WakeWord.Heavy)
    );

    /// <summary>One example of each kind of instruction, with its written and its spoken text.</summary>
    private static readonly (ControllerItem Item, string Written, string Spoken)[] Items =
    [
        (
            new TaxiItem(new ToRunway("01L"), [Taxiway("T"), Taxiway("W1")], new RunwaysOnTheWay(["28R"], Taxiway("Z2")), null),
            "runway 1L, taxi via T, W1, cross runway 28R, hold short of Z2",
            "runway one left, taxi via tango, whiskey one, cross runway two eight right, hold short of zulu two"
        ),
        (
            new ContinueTaxiingItem(new RunwaysOnTheWay(["1L"], Runway("1R"))),
            "continue taxiing, cross runway 1L, hold short of runway 1R",
            "continue taxiing, cross runway one left, hold short of runway one right"
        ),
        (
            new CrossRunwayItem("28R", "B", new RunwaysOnTheWay(["28L"], Runway("30"))),
            "cross runway 28R at B, cross runway 28L, hold short of runway 30",
            "cross runway two eight right at bravo, cross runway two eight left, hold short of runway three zero"
        ),
        (new HoldPositionItem(), "hold position", "hold position"),
        (new ContactItem(new Name("Tower", "tower"), 127.2), "contact Tower, 127.2", "contact tower, one two seven point two"),
        (
            new PushbackItem(new OntoTaxiway("T"), new PushFacing(ByTail: false, CompassPoint.South), AtYourDiscretion: false),
            "pushback onto T approved, face south",
            "pushback onto tango approved, face south"
        ),
        (new StandByItem(new WorkingOnRoute()), "stand by, working on your route", "stand by, working on your route"),
    ];

    /// <summary>One example of each kind of reason, with its written and its spoken text.</summary>
    private static readonly (StandbyReason Reason, string Written, string Spoken)[] Reasons =
    [
        (
            new TrafficOnRoute(new Traffic(new Name("Hawaiian", "hawaiian"), WakeWord.Heavy), CompassPoint.Southeast, "W"),
            "traffic Hawaiian heavy taxiing southeast on W",
            "traffic hawaiian heavy taxiing southeast on whiskey"
        ),
        (new MultipleOnRoute(), "multiple aircraft on your route", "multiple aircraft on your route"),
        (new WorkingOnRoute(), "working on your route", "working on your route"),
        (new TrafficPushing(Company737, GateS5), "company 737 pushing off gate S5", "company seven thirty-seven pushing off gate sierra five"),
        (
            new TwoPushing(GateS5, new StandName(StandNoun.Gate, "S6")),
            "traffic pushing off gates S5 and S6",
            "traffic pushing off gates sierra five and sierra six"
        ),
        (new MultiplePushing(), "multiple aircraft pushing in your area", "multiple aircraft pushing in your area"),
        (
            new BehindForPush(United777, ParkingRon9),
            "behind United 777 heavy at parking RON9 for push",
            "behind united triple seven heavy at parking romeo oscar november nine for push"
        ),
        (
            new PushingAhead(United777, GateS5),
            "United 777 heavy pushing off gate S5 ahead of you",
            "united triple seven heavy pushing off gate sierra five ahead of you"
        ),
        (
            new TaxiingIntoAlley(Company737),
            "company 737 taxiing into the alley behind you",
            "company seven thirty-seven taxiing into the alley behind you"
        ),
        (new HostReason(new Said("gate 5 is closed", "gate five is closed")), "gate 5 is closed", "gate five is closed"),
    ];

    [Fact]
    public void EachItemKind_HasItsWords() =>
        Assert.All(Items, example => Assert.Equal(new Said(example.Written, example.Spoken), SayAlone(example.Item)));

    [Fact]
    public void EachReasonKind_HasItsWords() =>
        Assert.All(Reasons, example => Assert.Equal(new Said(example.Written, example.Spoken), ControllerWords.Reason(example.Reason)));

    /// <summary>A kind added to a closed family is in no example until it has words.</summary>
    [Fact]
    public void EveryKindOfAFamily_HasAnExample()
    {
        Assert.Equal(KindsOf<ControllerItem>(), NamesOf(Items.Select(example => example.Item)));
        Assert.Equal(KindsOf<StandbyReason>(), NamesOf(Reasons.Select(example => example.Reason)));
    }

    [Fact]
    public void EveryKindOfAPlace_HasWords()
    {
        TaxiTo[] ends = [new ToRunway("30"), new ToStand(GateS5)];
        PushPlace[] places = [new OntoTaxiway("T"), new OntoSpot("7A")];
        TrafficOperator[] operators = [new OwnCompany(), new OtherAirline(new Name("United", "united"))];
        Assert.Equal(KindsOf<TaxiTo>(), NamesOf(ends));
        Assert.Equal(KindsOf<PushPlace>(), NamesOf(places));
        Assert.Equal(KindsOf<TrafficOperator>(), NamesOf(operators));

        Assert.Equal(["runway 30, taxi", "taxi to gate S5"], ends.Select(end => SayAlone(new TaxiItem(end, [], NoRunways, null)).Written));
        Assert.Equal(
            ["pushback onto tango approved", "pushback onto spot seven alpha approved"],
            places.Select(place => SayAlone(new PushbackItem(place, null, AtYourDiscretion: false)).Spoken)
        );
        Assert.Equal(
            ["company traffic pushing in your area", "United traffic pushing in your area"],
            operators.Select(flownBy => Pushing(new OperatedTraffic(flownBy, new Traffic(null, WakeWord.None))).Written)
        );
    }

    [Theory]
    [InlineData(StandNoun.None, "CARGO1", "taxi to CARGO1", "taxi to cargo one")]
    [InlineData(StandNoun.Gate, "29", "taxi to gate 29", "taxi to gate two nine")]
    [InlineData(StandNoun.Parking, "RON9", "taxi to parking RON9", "taxi to parking romeo oscar november nine")]
    [InlineData(StandNoun.Spot, "SPOT7", "taxi to spot 7", "taxi to spot seven")]
    public void Stand_TakesItsNoun(StandNoun noun, string name, string written, string spoken) =>
        Assert.Equal(new Said(written, spoken), SayAlone(new TaxiItem(new ToStand(new StandName(noun, name)), [], NoRunways, null)));

    [Fact]
    public void Taxi_SaysThePathInOrder_AndARunwayTaxiedAlongAsOne()
    {
        Said said = SayAlone(
            new TaxiItem(new ToStand(GateS5), [Taxiway("A"), new PathPiece(PathPieceKind.Runway, "09"), Taxiway("28R")], NoRunways, null)
        );

        AssertInOrder(said.Written, "gate S5", "via A", "on runway 9", "28R");
        AssertInOrder(said.Spoken, "gate sierra five", "via alpha", "on runway nine", "two eight romeo");
        Assert.DoesNotContain("runway 28R", said.Written);
    }

    [Theory]
    [InlineData(
        TaxiConditionForm.Behind,
        "Southwest",
        WakeWord.None,
        CompassPoint.East,
        "T",
        "behind the Southwest taxiing east on T, runway 30, taxi via U, W",
        "behind the southwest taxiing east on tango, runway three zero, taxi via uniform, whiskey"
    )]
    [InlineData(
        TaxiConditionForm.GiveWay,
        "Southwest",
        WakeWord.None,
        CompassPoint.East,
        "T",
        "runway 30, taxi via U, W, cross runway 28R, hold short of Z2, give way to the Southwest taxiing east on T",
        "runway three zero, taxi via uniform, whiskey, cross runway two eight right, hold short of zulu two, "
            + "give way to the southwest taxiing east on tango"
    )]
    [InlineData(
        TaxiConditionForm.Behind,
        "Southwest",
        WakeWord.None,
        CompassPoint.East,
        null,
        "behind the Southwest taxiing east, runway 30, taxi via U, W",
        "behind the southwest taxiing east, runway three zero, taxi via uniform, whiskey"
    )]
    [InlineData(
        TaxiConditionForm.GiveWay,
        "Southwest",
        WakeWord.None,
        null,
        "T",
        "runway 30, taxi via U, W, cross runway 28R, hold short of Z2, give way to the Southwest on T",
        "runway three zero, taxi via uniform, whiskey, cross runway two eight right, hold short of zulu two, give way to the southwest on tango"
    )]
    [InlineData(
        TaxiConditionForm.Behind,
        null,
        WakeWord.Heavy,
        null,
        null,
        "behind the traffic, runway 30, taxi via U, W",
        "behind the traffic, runway three zero, taxi via uniform, whiskey"
    )]
    [InlineData(
        TaxiConditionForm.GiveWay,
        "Hawaiian",
        WakeWord.Heavy,
        null,
        null,
        "runway 30, taxi via U, W, cross runway 28R, hold short of Z2, give way to the Hawaiian heavy",
        "runway three zero, taxi via uniform, whiskey, cross runway two eight right, hold short of zulu two, give way to the hawaiian heavy"
    )]
    public void ConditionalTaxi_SaysTheTrafficWhereItIsWaitedFor(
        TaxiConditionForm form,
        string? name,
        WakeWord wake,
        CompassPoint? taxiing,
        string? taxiway,
        string written,
        string spoken
    )
    {
        var traffic = new Traffic((name is null) ? null : new Name(name, name.ToLowerInvariant()), wake);
        var condition = new TaxiCondition(form, new TrafficOnRoute(traffic, taxiing, taxiway));

        // A give-way is said after everything on the way, so its rows have a crossing and a hold short before it.
        RunwaysOnTheWay ahead = (form == TaxiConditionForm.GiveWay) ? new RunwaysOnTheWay(["28R"], Taxiway("Z2")) : NoRunways;

        Said said = SayAlone(new TaxiItem(new ToRunway("30"), [Taxiway("U"), Taxiway("W")], ahead, condition));

        Assert.Equal(new Said(written, spoken), said);
    }

    [Fact]
    public void PlainTaxi_SaysNoTraffic() =>
        Assert.Equal(
            new Said("runway 30, taxi via U, W", "runway three zero, taxi via uniform, whiskey"),
            SayAlone(new TaxiItem(new ToRunway("30"), [Taxiway("U"), Taxiway("W")], NoRunways, null))
        );

    [Fact]
    public void RunwaysOnTheWay_AreEachCrossedInOrder_AndTheHoldShortIsLast()
    {
        var ahead = new RunwaysOnTheWay(["28R", "28L", "30"], Runway("01R"));
        ControllerItem[] both = [new TaxiItem(new ToRunway("9"), [Taxiway("B")], ahead, null), new CrossRunwayItem("10L", null, ahead)];

        Assert.All(
            both,
            item =>
            {
                Said said = SayAlone(item);
                AssertInOrder(said.Written, "cross runway 28R", "cross runway 28L", "cross runway 30", "hold short of runway 1R");
                Assert.EndsWith("hold short of runway one right", said.Spoken);
            }
        );
    }

    [Fact]
    public void Crossing_WithNothingElseKnown_NamesTheRunwayAlone() =>
        Assert.Equal(new Said("cross runway 9", "cross runway nine"), SayAlone(new CrossRunwayItem("09", null, NoRunways)));

    [Theory]
    [InlineData(133.0, "133.0", "one three three point zero")]
    [InlineData(121.65, "121.65", "one two one point six five")]
    [InlineData(125.325, "125.325", "one two five point three two")]
    public void Contact_GivesTheFrequency(double mhz, string written, string spoken)
    {
        Said said = SayAlone(new ContactItem(new Name("NorCal Departure", "norcal departure"), mhz));

        Assert.Equal(new Said($"contact NorCal Departure, {written}", $"contact norcal departure, {spoken}"), said);
    }

    [Fact]
    public void Pushback_AtYourDiscretion_EndsWithTheCallForTaxi()
    {
        Said said = SayAlone(new PushbackItem(new OntoSpot("7A"), new PushFacing(ByTail: true, CompassPoint.West), AtYourDiscretion: true));

        Assert.Equal("pushback onto spot 7A at your discretion, tail west, call for taxi", said.Written);
    }

    [Fact]
    public void Standby_WithoutAReason_SaysNoMore() => Assert.Equal(new Said("stand by", "stand by"), SayAlone(new StandByItem(null)));

    [Fact]
    public void TrafficOnRoute_LeavesOutWhatIsUnknown()
    {
        Said said = ControllerWords.Reason(new TrafficOnRoute(new Traffic(null, WakeWord.Heavy), null, null));

        Assert.Equal(new Said("traffic on your route", "traffic on your route"), said);
    }

    [Fact]
    public void TrafficPushing_WithoutAStand_IsInYourArea() => Assert.Equal("traffic pushing in your area", Pushing(OperatedTraffic.Unnamed).Written);

    [Theory]
    [InlineData(StandNoun.Parking, "RON9", StandNoun.Parking, "RON10", "parking RON9 and RON10")]
    [InlineData(StandNoun.Spot, "5", StandNoun.Spot, "6", "spots 5 and 6")]
    [InlineData(StandNoun.Gate, "S5", StandNoun.Parking, "RON9", "gate S5 and parking RON9")]
    [InlineData(StandNoun.None, "CARGO1", StandNoun.None, "KILO", "CARGO1 and KILO")]
    public void TwoPushing_ShareOneNounWhenTheyCan(StandNoun firstNoun, string first, StandNoun secondNoun, string second, string expected)
    {
        Said said = ControllerWords.Reason(new TwoPushing(new StandName(firstNoun, first), new StandName(secondNoun, second)));

        Assert.Equal($"traffic pushing off {expected}", said.Written);
    }

    [Theory]
    [InlineData(CallsignPlace.First, "N3AB heavy, Oakland Ground, hold position, stand by")]
    [InlineData(CallsignPlace.Last, "Oakland Ground, hold position, stand by, N3AB heavy")]
    [InlineData(CallsignPlace.Left, "Oakland Ground, hold position, stand by")]
    public void Utterance_PutsTheCallsignWhereTheFramingSays(CallsignPlace place, string expected)
    {
        var callsign = new CallsignForms(new Said("N123AB", "full"), new Said("N3AB", "november three alpha bravo"), WakeWord.Heavy);
        var framing = new Framing(new Name("Oakland Ground", "oakland ground"), CallsignPlace.First, place);

        Said said = ControllerWords.Say(new Utterance(callsign, framing, [new HoldPositionItem(), new StandByItem(null)]));

        Assert.Equal(expected, said.Written);
        Assert.Equal("november three alpha bravo heavy, oakland ground, hold position, stand by", said.Spoken);
    }

    [Fact]
    public void Utterance_WithoutAShortFormOrAStation_SaysTheFullCallsign()
    {
        var callsign = new CallsignForms(new Said("Emirates 225", "emirates two twenty five"), null, WakeWord.Super);

        Said said = ControllerWords.Say(
            new Utterance(callsign, new Framing(null, CallsignPlace.First, CallsignPlace.First), [new HoldPositionItem()])
        );

        Assert.Equal(new Said("Emirates 225 super, hold position", "emirates two twenty five super, hold position"), said);
    }

    [Fact]
    public void PushOntoSpot_DoesNotRepeatTheNounOfItsName() =>
        Assert.Equal(
            new Said("pushback onto spot 7 approved", "pushback onto spot seven approved"),
            SayAlone(new PushbackItem(new OntoSpot("SPOT7"), null, false))
        );

    [Fact]
    public void Utterance_SpokenText_IsNotPreparedForAVoice()
    {
        var item = new StandByItem(new HostReason(new Said("three-mile X-ray", "three-mile X-ray")));

        Assert.Equal(new Said("stand by, three-mile X-ray", "stand by, three-mile X-ray"), SayAlone(item));
    }

    private static PathPiece Taxiway(string name) => new(PathPieceKind.Taxiway, name);

    private static PathPiece Runway(string name) => new(PathPieceKind.Runway, name);

    private static Said Pushing(OperatedTraffic traffic) => ControllerWords.Reason(new TrafficPushing(traffic, null));

    private static Said SayAlone(ControllerItem item)
    {
        var callsign = new CallsignForms(new Said("Southwest 919", "southwest nine nineteen"), null, WakeWord.None);
        return ControllerWords.Say(new Utterance(callsign, new Framing(null, CallsignPlace.Left, CallsignPlace.Left), [item]));
    }

    private static void AssertInOrder(string text, params string[] parts)
    {
        int from = 0;
        foreach (string part in parts)
        {
            int at = text.IndexOf(part, from, StringComparison.Ordinal);
            Assert.True(at >= 0, $"\"{part}\" is missing or out of order in \"{text}\"");
            from = at + part.Length;
        }
    }

    private static string[] KindsOf<TFamily>() =>
        [
            .. typeof(TFamily)
                .Assembly.GetTypes()
                .Where(type => !type.IsAbstract && type.IsSubclassOf(typeof(TFamily)))
                .Select(type => type.Name)
                .Order(StringComparer.Ordinal),
        ];

    private static string[] NamesOf(IEnumerable<object> examples) =>
        [.. examples.Select(example => example.GetType().Name).Distinct().Order(StringComparer.Ordinal)];
}
