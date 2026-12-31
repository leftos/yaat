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
    [MemberData(nameof(ExitSpots))]
    public void TaxiBackRequest_NamesTheRunwayTwiceAndThePlace(ExitSpot spot, string written, string spoken) =>
        AssertSays(
            new TaxiBackRequestItem("28R", spot),
            $"Oakland Ground, clear of runway 28R {written}, request taxi back to runway 28R.",
            $"Oakland Ground, november five, clear of runway two eight right {spoken}, request taxi back to runway two eight right."
        );

    [Fact]
    public void TaxiBackRequest_WithNoPlace_SaysTheRunwayAlone() =>
        AssertSays(
            new TaxiBackRequestItem("30", null),
            "Oakland Ground, clear of runway 30, request taxi back to runway 30.",
            "Oakland Ground, november five, clear of runway three zero, request taxi back to runway three zero."
        );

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

    private static readonly AssignedVector NoVector = new(null, null);

    private static void AssertChecksIn(PilotCallItem item, string written, string spoken) =>
        AssertSays(Say(item, Recall, WakeWord.None), $"Oakland Ground, N5{written}", $"Oakland Ground, november five{spoken}");

    [Fact]
    public void TowerCheckIn_NamesTheRunwayAssignmentAndAtis() =>
        AssertChecksIn(
            new TowerCheckInItem("08R", new AssignedVector(90, new AssignedSpeed.Knots(210, SpeedBound.None)), 'k'),
            ", runway 8R, heading 090, assigned 210 knots, with information Kilo.",
            ", runway eight right, heading zero nine zero, assigned two one zero knots, with information Kilo."
        );

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void TowerCheckIn_WithNothingToReport_IsTheCallsignAlone(string? runway) =>
        AssertChecksIn(new TowerCheckInItem(runway, NoVector, null), ".", ".");

    [Fact]
    public void CheckIn_PutsTheWakeWordAfterBothCallsigns() =>
        AssertSays(
            Say(new RadarCheckInItem(new VerticalState.Level(6000), NoVector, 'A'), Recall, WakeWord.Heavy),
            "Oakland Ground, N5 heavy, level 6000, with information Alpha.",
            "Oakland Ground, november five heavy, level six thousand, with information Alpha."
        );

    private static readonly Name Razrr = new("RAZRR5", "razor five");
    private static readonly Name Cndel = new("CNDEL5", "candle five");

    public static TheoryData<VerticalState, string, string> VerticalStates() =>
        new()
        {
            { new VerticalState.Level(17900), "level 17900", "level one seven thousand nine hundred" },
            { new VerticalState.Level(18000), "FL180", "flight level one eight zero" },
            {
                new VerticalState.Leaving(8000, true, 14000),
                "leaving 8000, climbing to 14000",
                "leaving eight thousand, climbing to one four thousand"
            },
            {
                new VerticalState.Leaving(24000, false, 9000),
                "leaving FL240, descending to 9000",
                "leaving flight level two four zero, descending to nine thousand"
            },
            { new VerticalState.Leaving(8000, true, null), "leaving 8000, climbing", "leaving eight thousand, climbing" },
            { new VerticalState.Leaving(8000, false, null), "leaving 8000, descending", "leaving eight thousand, descending" },
            {
                new VerticalState.Via(15000, null, false, Razrr),
                "leaving 15000, descending via the RAZRR5 arrival",
                "leaving one five thousand, descending via the razor five arrival"
            },
            {
                new VerticalState.Via(3000, 12000, true, Cndel),
                "leaving 3000 for 12000, climbing via the CNDEL5 departure",
                "leaving three thousand for one two thousand, climbing via the candle five departure"
            },
        };

    [Theory]
    [MemberData(nameof(VerticalStates))]
    public void RadarCheckIn_ReportsTheVerticalState(VerticalState state, string written, string spoken) =>
        AssertChecksIn(new RadarCheckInItem(state, NoVector, null), $", {written}.", $", {spoken}.");

    [Fact]
    public void RadarCheckIn_WithNoAltitude_KeepsTheAssignmentAndAtis() =>
        AssertChecksIn(
            new RadarCheckInItem(null, new AssignedVector(270, null), 'A'),
            ", heading 270, with information Alpha.",
            ", heading two seven zero, with information Alpha."
        );

    public static TheoryData<AssignedSpeed, string, string> AssignedSpeeds() =>
        new()
        {
            { new AssignedSpeed.MaximumForward(), "assigned maximum forward speed", "assigned maximum forward speed" },
            { new AssignedSpeed.Knots(210, SpeedBound.None), "assigned 210 knots", "assigned two one zero knots" },
            { new AssignedSpeed.Knots(210, SpeedBound.OrGreater), "assigned 210 knots or greater", "assigned two one zero knots or greater" },
            { new AssignedSpeed.Knots(250, SpeedBound.OrLess), "assigned 250 knots or less", "assigned two five zero knots or less" },
            { new AssignedSpeed.Mach(0.78), "assigned Mach .78", "assigned Mach point seven eight" },
            { new AssignedSpeed.Mach(0.8), "assigned Mach .80", "assigned Mach point eight zero" },
        };

    [Theory]
    [MemberData(nameof(AssignedSpeeds))]
    public void CheckIn_StatesTheAssignedSpeed(AssignedSpeed speed, string written, string spoken) =>
        AssertChecksIn(
            new RadarCheckInItem(new VerticalState.Level(6000), new AssignedVector(null, speed), null),
            $", level 6000, {written}.",
            $", level six thousand, {spoken}."
        );

    [Theory]
    [InlineData(1, "001", "zero zero one")]
    [InlineData(360, "000", "zero zero zero")]
    public void CheckIn_StatesTheAssignedHeading(int heading, string written, string spoken) =>
        AssertChecksIn(new TowerCheckInItem(null, new AssignedVector(heading, null), null), $", heading {written}.", $", heading {spoken}.");

    private static VfrCheckInItem VfrCheckIn(VfrIntent intent) =>
        new()
        {
            ToCenter = false,
            Type = new Name("C172", "skyhawk"),
            Miles = 12,
            Direction = CompassPoint.Southwest,
            Anchor = null,
            AltitudeFt = 2500,
            Assigned = NoVector,
            Intent = intent,
            Atis = null,
        };

    public static TheoryData<VfrIntent, string> VfrIntents() =>
        new()
        {
            { new VfrIntent.InboundForLanding(), "inbound for landing" },
            { new VfrIntent.RequestLanding(), "request landing" },
            { new VfrIntent.Transition(CompassPoint.North, Napa), "request transition northbound to Napa Airport" },
            { new VfrIntent.Transition(CompassPoint.South, null), "request transition southbound" },
            { new VfrIntent.BravoTransition(CompassPoint.East, Napa), "request Bravo transition eastbound to Napa Airport" },
            { new VfrIntent.BravoTransition(CompassPoint.West, null), "request Bravo transition westbound" },
            { new VfrIntent.FollowingTo(Napa), "request flight following to Napa Airport" },
            { new VfrIntent.FollowingVfr(CompassPoint.West), "request flight following, VFR westbound" },
        };

    [Theory]
    [MemberData(nameof(VfrIntents))]
    public void VfrCheckIn_StatesTheRequest(VfrIntent intent, string words) =>
        AssertChecksIn(
            VfrCheckIn(intent),
            $", C172, 12 miles southwest at 2500, {words}.",
            $", skyhawk, one two miles southwest at two thousand five hundred, {words}."
        );

    [Fact]
    public void VfrCheckIn_NamesTheFieldBeforeTheAltitude() =>
        AssertChecksIn(
            VfrCheckIn(new VfrIntent.RequestLanding()) with
            {
                Miles = 1,
                Anchor = Napa,
                Assigned = new AssignedVector(270, null),
                Atis = 'B',
            },
            ", C172, 1 mile southwest of Napa Airport at 2500, heading 270, request landing, with information Bravo.",
            ", skyhawk, one mile southwest of Napa Airport at two thousand five hundred, heading two seven zero, request landing,"
                + " with information Bravo."
        );

    [Fact]
    public void VfrCheckIn_ToCenter_SaysTheAltitudeBeforeThePosition() =>
        AssertChecksIn(
            VfrCheckIn(new VfrIntent.FollowingTo(Napa)) with
            {
                ToCenter = true,
                Anchor = Napa,
                Assigned = new AssignedVector(null, new AssignedSpeed.Knots(110, SpeedBound.None)),
            },
            ", C172 at 2500, 12 miles southwest of Napa Airport, assigned 110 knots, request flight following to Napa Airport.",
            ", skyhawk at two thousand five hundred, one two miles southwest of Napa Airport, assigned one one zero knots,"
                + " request flight following to Napa Airport."
        );

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, -100)]
    [InlineData(true, 0)]
    public void VfrCheckIn_WithNoTypeOrAltitude_SaysNeither(bool toCenter, int altitudeFt) =>
        AssertChecksIn(
            VfrCheckIn(new VfrIntent.RequestLanding()) with
            {
                ToCenter = toCenter,
                Type = null,
                AltitudeFt = altitudeFt,
            },
            ", 12 miles southwest, request landing.",
            ", one two miles southwest, request landing."
        );

    [Fact]
    public void EveryCheckInFamilyMember_IsCovered()
    {
        Assert.Equal(Kinds(typeof(VerticalState)), VerticalStates().Select(row => row.Data.Item1.GetType().Name).Distinct().Order());
        Assert.Equal(Kinds(typeof(AssignedSpeed)), AssignedSpeeds().Select(row => row.Data.Item1.GetType().Name).Distinct().Order());
        Assert.Equal(Kinds(typeof(VfrIntent)), VfrIntents().Select(row => row.Data.Item1.GetType().Name).Distinct().Order());
        Assert.Equal(
            Enum.GetValues<SpeedBound>(),
            AssignedSpeeds().Select(row => row.Data.Item1).OfType<AssignedSpeed.Knots>().Select(knots => knots.Bound).Distinct().Order()
        );
    }

    [Fact]
    public void AnUnknownSpeedBound_IsRefused()
    {
        var item = new TowerCheckInItem(null, new AssignedVector(null, new AssignedSpeed.Knots(210, (SpeedBound)99)), null);

        Assert.Throws<ArgumentOutOfRangeException>(() => Say(item, Recall, WakeWord.None));
    }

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

    private static void AssertReports(PilotCallItem item, string written, string spoken) =>
        AssertSays(Say(item, NoStation, WakeWord.None), written, spoken);

    [Fact]
    public void MidfieldDownwindReminder_NamesTheRunway() =>
        AssertReports(
            new MidfieldDownwindReminderItem("08R"),
            "midfield downwind runway 8R.",
            "november five, midfield downwind runway eight right."
        );

    [Fact]
    public void ShortFinalReminder_NamesTheRunway() =>
        AssertReports(new ShortFinalReminderItem("28R"), "short final runway 28R.", "november five, short final runway two eight right.");

    [Theory]
    [InlineData(PatternLeg.Crosswind, "crosswind")]
    [InlineData(PatternLeg.Downwind, "downwind")]
    [InlineData(PatternLeg.Base, "base")]
    [InlineData(PatternLeg.Final, "final")]
    public void TurningLeg_NamesTheLegAndRunway(PatternLeg leg, string word) =>
        AssertReports(new TurningLegItem(leg, "28R"), $"turning {word} runway 28R.", $"november five, turning {word} runway two eight right.");

    [Theory]
    [InlineData(PatternSide.Left, DownwindSpot.Midfield, "midfield left downwind runway", "")]
    [InlineData(PatternSide.Right, DownwindSpot.PastMidfield, "right downwind runway", ", past midfield")]
    [InlineData(PatternSide.Left, DownwindSpot.AbeamNumbers, "left downwind runway", ", abeam the numbers")]
    public void MidfieldDownwind_IsWordedBySideAndSpot(PatternSide side, DownwindSpot spot, string lead, string tail) =>
        AssertReports(new MidfieldDownwindItem(side, spot, "9"), $"{lead} 9{tail}.", $"november five, {lead} nine{tail}.");

    [Fact]
    public void MileFinal_SaysNoHyphenAloud() =>
        AssertReports(new MileFinalItem(5, "28R"), "5-mile final runway 28R.", "november five, five mile final runway two eight right.");

    [Theory]
    [InlineData("Oakland Coliseum (VPCOL)", "Oakland Colliseum")]
    [InlineData("", "")]
    public void PassingFix_SaysTheNameAsGiven(string written, string spoken) =>
        AssertReports(new PassingFixItem(new Name(written, spoken)), $"passing {written}.", $"november five, passing {spoken}.");

    [Theory]
    [InlineData(5000, "5,000", "five thousand")]
    [InlineData(18000, "FL180", "flight level one eight zero")]
    [InlineData(18050, "FL180", "one eight thousand")]
    [InlineData(0, "0", "")]
    public void Level_GroupsTheWrittenAltitude(int feet, string written, string spoken) =>
        AssertReports(new LevelItem(feet), $"level {written}.", $"november five, level {spoken}.");

    [Fact]
    public void PassingAltitude_NamesWhereItIsGoing() =>
        AssertReports(new PassingAltitudeItem(5000, 9000), "passing 5,000 for 9,000.", "november five, passing five thousand for nine thousand.");

    [Fact]
    public void PassingAltitude_WithNothingAssigned_SaysNoForPart() =>
        AssertReports(new PassingAltitudeItem(5000, null), "passing 5,000.", "november five, passing five thousand.");

    [Fact]
    public void LeavingAltitude_NamesWhereItIsGoing() =>
        AssertReports(
            new LeavingAltitudeItem(25000, 5000),
            "leaving FL250 for 5,000.",
            "november five, leaving flight level two five zero for five thousand."
        );

    [Fact]
    public void LeavingAltitude_WithNothingAssigned_SaysNoForPart() =>
        AssertReports(new LeavingAltitudeItem(5000, null), "leaving 5,000.", "november five, leaving five thousand.");

    public static TheoryData<FollowCall, string, string, string> FollowCalls() =>
        new()
        {
            {
                new FollowCall.SeparationLost(),
                "unable to maintain separation, breaking off the follow.",
                "unable to maintain separation, breaking off the follow.",
                "unable to maintain separation from N10194, breaking off the follow."
            },
            {
                new FollowCall.TrafficLost(),
                "Lost sight of traffic, holding position, request taxi instructions",
                "lost the traffic, holding, request taxi.",
                "Lost sight of N10194, holding position, request taxi instructions"
            },
            {
                new FollowCall.UnableToTurn(ExtensionLeg.Upwind),
                "extending upwind behind the traffic, unable to turn — request instructions.",
                "extending upwind behind the traffic, unable to turn — request instructions.",
                "extending upwind behind N10194, unable to turn — request instructions."
            },
            {
                new FollowCall.UnableToTurn(ExtensionLeg.Crosswind),
                "extending crosswind behind the traffic, unable to turn — request instructions.",
                "extending crosswind behind the traffic, unable to turn — request instructions.",
                "extending crosswind behind N10194, unable to turn — request instructions."
            },
            {
                new FollowCall.UnableToTurn(ExtensionLeg.Downwind),
                "extending downwind behind the traffic, unable to turn — request instructions.",
                "extending downwind behind the traffic, unable to turn — request instructions.",
                "extending downwind behind N10194, unable to turn — request instructions."
            },
            {
                new FollowCall.UnableToFollow(),
                "unable to follow the traffic, extending downwind, request base turn.",
                "unable to follow the traffic, extending downwind, request base turn.",
                "unable to follow N10194, extending downwind, request base turn."
            },
            {
                new FollowCall.STurning(),
                "S-turning for spacing behind the traffic.",
                "S-turning for spacing behind the traffic.",
                "S-turning for spacing behind N10194."
            },
            {
                new FollowCall.FallingInBehind(),
                "We're ahead of the traffic, turning out to fall in behind.",
                "we're ahead of the traffic, turning out to fall in behind.",
                "We're ahead of N10194, turning out to fall in behind."
            },
            {
                new FollowCall.ExtendingDownwind(),
                "extending downwind for spacing behind the traffic.",
                "extending downwind for spacing behind the traffic.",
                "extending downwind for spacing behind N10194."
            },
            {
                new FollowCall.TurningDownwind(),
                "turning downwind for spacing behind the traffic, request base turn.",
                "turning downwind for spacing behind the traffic, request base turn.",
                "turning downwind for spacing behind N10194, request base turn."
            },
        };

    [Theory]
    [MemberData(nameof(FollowCalls))]
    public void Follow_NamesTheLeadToTheInstructorOnly(FollowCall call, string written, string spoken, string instructor)
    {
        Said said = Say(new FollowItem(call, "N10194"), NoStation, WakeWord.None);

        Assert.Equal(written, said.Written);
        Assert.Equal($"november five, {spoken}", said.Spoken);
        Assert.Equal(instructor, said.WrittenForInstructor);
    }

    [Fact]
    public void EveryFollowCall_IsCovered() =>
        Assert.Equal(Kinds(typeof(FollowCall)), FollowCalls().Select(row => row.Data.Item1.GetType().Name).Distinct().Order());

    public static TheoryData<ExitCall, string, string> ExitCalls() =>
        new()
        {
            { new ExitCall.ByTaxiway("W3"), "unable W3.", "unable whiskey three." },
            { new ExitCall.NoneAhead("W3"), "unable, no W3 ahead.", "unable, no whiskey three ahead." },
            { new ExitCall.OntoRunway("8R"), "Unable runway 8R", "unable runway eight right." },
            { new ExitCall.RunwayBehind("1R"), "Unable, runway 1R behind", "unable, runway one right is behind us." },
            {
                new ExitCall.RunwayDoesNotCross("10R", "28R"),
                "Unable, runway 10R does not cross runway 28R",
                "unable, runway one zero right doesn't cross two eight right."
            },
            {
                new ExitCall.NoRoomShortOf("1L", "28L"),
                "Unable runway 1L: no room short of 28L",
                "unable runway one left, not enough room short of two eight left."
            },
            { new ExitCall.OnSide(ExitTurn.Left, "4"), "Unable left on runway 4", "unable left on runway four." },
            { new ExitCall.OnSide(ExitTurn.Right, "28R"), "Unable right on runway 28R", "unable right on runway two eight right." },
            { new ExitCall.Stopped("W3"), "unable to exit, request back-taxi to W3.", "unable to exit, request back-taxi to W3." },
            { new ExitCall.Stopped(null), "unable to exit the runway.", "unable to exit the runway." },
        };

    [Theory]
    [MemberData(nameof(ExitCalls))]
    public void Exit_SaysWhatCannotBeDone(ExitCall call, string written, string spoken) =>
        AssertSays(Say(new ExitUnableItem(call), NoStation, WakeWord.None), written, $"november five, {spoken}");

    [Fact]
    public void EveryExitCall_IsCovered() =>
        Assert.Equal(Kinds(typeof(ExitCall)), ExitCalls().Select(row => row.Data.Item1.GetType().Name).Distinct().Order());

    [Fact]
    public void OtherCalls_HaveNoInstructorText() => Assert.Null(Say(new NothingToRepeatItem(), NoStation, WakeWord.None).WrittenForInstructor);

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
            { new TaxiBackRequestItem("28R", null), CallUp },
            { new ClosedTrafficRequestItem(1, CompassPoint.North, 1000, null), CallUp },
            { new OnFinalApproachItem(new Name("ILS 28R", "ILS two eight right")), CallUp },
            { new OnFinalMilesItem(3, "28R", null), CallUp },
            { new InitialContactRecallItem(), Recall },
            { new ApproachAssignmentRequestItem(), CallsignLast },
            { new NothingToRepeatItem(), NoStation },
            { new MidfieldDownwindReminderItem("28R"), NoStation },
            { new ShortFinalReminderItem("28R"), NoStation },
            { new TurningLegItem(PatternLeg.Base, "28R"), NoStation },
            { new MidfieldDownwindItem(PatternSide.Left, DownwindSpot.Midfield, "28R"), NoStation },
            { new MileFinalItem(5, "28R"), NoStation },
            { new PassingFixItem(new Name("SUNOL", "sunol")), NoStation },
            { new LevelItem(5000), NoStation },
            { new PassingAltitudeItem(5000, null), NoStation },
            { new LeavingAltitudeItem(5000, null), NoStation },
            { new CallsignOnlyItem(), CallsignAlone },
            { new FollowItem(new FollowCall.STurning(), "N10194"), NoStation },
            { new ExitUnableItem(new ExitCall.ByTaxiway("W3")), NoStation },
            { new TowerCheckInItem("28R", NoVector, null), Recall },
            { new RadarCheckInItem(new VerticalState.Level(6000), NoVector, null), Recall },
            { VfrCheckIn(new VfrIntent.RequestLanding()), Recall },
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
