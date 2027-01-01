using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// The words an AI controller says for a command it issued (<see cref="ControllerSpeech"/>): the callsign, the parts of the
/// command in 7110.65 order, and nothing the command does not hold.
/// </summary>
public sealed partial class ControllerSpeechTests
{
    private const string ToRunway30 = "TAXI T U W 30";
    private const string Southwest = "southwest nine nineteen";

    private static readonly ControllerContactTarget OaklandTower = new("OAK_TWR", "Oakland Tower", 127.2, SameFacility: true);

    public ControllerSpeechTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void TaxiToRunway_SaysTheRunwayFirst()
    {
        PilotSpeechText said = Said(ToRunway30, OakTaxi(ToRunway30, "T/S1", "U/T"));

        Assert.Equal("Southwest 919, runway 30, taxi via T, U, W", said.Terminal);
        AssertInOrder(said.Tts, Southwest, "runway three zero", "taxi via", "tango", "uniform", "whiskey");
        Assert.DoesNotContain("hold short", said.Tts);
    }

    [Fact]
    public void TaxiWithACrossingAhead_SaysHoldShort()
    {
        const string command = "TAXI C B W 30";
        ControllerSpeechContext context = OakTaxi(command, "D/C", "C/B");
        TaxiRoute route = context.TaxiRoute!.Route;
        List<HoldShortPoint> crossings = [.. route.HoldShortPoints.Where(bar => bar.Reason == HoldShortReason.RunwayCrossing)];
        Assert.Contains(crossings, bar => RunwayIdentifier.Parse(bar.TargetName!).Contains("28R"));
        Assert.Contains(crossings, bar => RunwayIdentifier.Parse(bar.TargetName!).Contains("28L"));

        PilotSpeechText said = Said(command, context);

        AssertInOrder(said.Terminal, "runway 30", "taxi via C, B, W", "hold short of runway 28R");
        AssertInOrder(said.Tts, "whiskey", "hold short of runway two eight right");
        Assert.DoesNotContain("28L", said.Terminal);
        Assert.DoesNotContain("hold short of runway 30", said.Terminal);
        Assert.DoesNotContain("cross", said.Terminal);

        crossings.Single(bar => RunwayIdentifier.Parse(bar.TargetName!).Contains("28R")).IsCleared = true;
        PilotSpeechText cleared = Said(command, context);
        AssertInOrder(cleared.Terminal, "taxi via C, B, W", "cross runway 28R", "hold short of runway 28L");
    }

    [Fact]
    public void TaxiWithATaxiwayHoldShort_SaysItLast()
    {
        const string command = "TAXI T U W 30 HS W";
        PilotSpeechText said = Said(command, OakTaxi(command, "T/S1", "U/T"));

        Assert.Equal("Southwest 919, runway 30, taxi via T, U, W, hold short of W", said.Terminal);
        Assert.EndsWith("hold short of whiskey", said.Tts);
    }

    [Fact]
    public void Resume_SaysContinueTaxiing() => Assert.Equal("Southwest 919, continue taxiing", Said("RES", Later("SWA919", "B738")).Terminal);

    [Fact]
    public void TaxiWithCrossingsAutoCrossed_SaysCross()
    {
        const string command = "TAXI C B W 30";
        PilotSpeechText said = Said(command, OakTaxi(command, "D/C", "C/B", AutoCrossRunwayMode.All));

        AssertInOrder(said.Terminal, "taxi via C, B, W", "cross runway 28R", "cross runway 28L");
        AssertInOrder(said.Tts, "whiskey", "cross runway two eight right", "cross runway two eight left");
        Assert.DoesNotContain("hold short", said.Terminal);
    }

    /// <summary>
    /// An aircraft on 28R that leaves it southbound on B, as an arrival on its exit or standing in position: its own runway's bar
    /// is on the route and settled as cleared, and nothing is said of it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TaxiOffTheRunwayTheAircraftIsOn_SaysNothingOfIt(bool exiting)
    {
        const string command = "TAXI B W 30";
        AirportGroundLayout layout = Oak();
        AircraftState aircraft = On28RAtB(
            layout,
            southbound: true,
            exiting ? new HoldingAfterExitPhase("28R", "B", null, null) : new HoldingInPositionPhase()
        );

        ControllerSpeechContext context = TaxiOf(aircraft, layout, command, AutoCrossRunwayMode.Off);
        HoldShortPoint own = context.TaxiRoute!.Route.HoldShortPoints.First(bar => IsBarOf(bar, "28R"));
        Assert.True(own.IsCleared);

        PilotSpeechText said = Said(command, context);
        AssertInOrder(said.Terminal, "taxi via B, W", "hold short of runway 28L");
        Assert.DoesNotContain("28R", said.Terminal);
        Assert.DoesNotContain("two eight right", said.Tts);
    }

    /// <summary>An arrival clear of 28R on its north side, sent back over it: that is a crossing, and it is said.</summary>
    [Fact]
    public void TaxiBackOverTheRunwayJustLeft_SaysHoldShortOfIt()
    {
        const string command = "TAXI C B W 30";
        AirportGroundLayout layout = Oak();
        AircraftState aircraft = Standing(Aircraft("SWA919", "B738"), Crossing(layout, "D/C").Position, Crossing(layout, "C/B").Position);
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(new HoldingAfterExitPhase("28R", "C", null, null));

        PilotSpeechText said = Said(command, TaxiOf(aircraft, layout, command, AutoCrossRunwayMode.Off));

        AssertInOrder(said.Terminal, "taxi via C, B, W", "hold short of runway 28R");
        Assert.DoesNotContain("cross runway 28R", said.Terminal, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("TAXI W U TE @29", "taxi to gate 29 via W, U, TE", "taxi to gate two nine via whiskey, uniform, tango echo")]
    [InlineData("TAXI W U @RON9", "taxi to parking RON9 via W, U", "taxi to parking romeo oscar november nine via whiskey, uniform")]
    public void TaxiToAStand_NamesItWithItsNoun(string command, string written, string spoken)
    {
        PilotSpeechText said = Said(command, OakTaxi(command, "W/B", "U/W"));

        Assert.StartsWith($"Southwest 919, {written}", said.Terminal);
        Assert.StartsWith($"{Southwest}, {spoken}", said.Tts);
    }

    [Fact]
    public void Cross_NamesTheTaxiway()
    {
        PilotSpeechText said = Said("CROSS 28R", Later("SWA919", "B738") with { CrossingTaxiway = "B" });

        Assert.Equal("Southwest 919, cross runway 28R at B", said.Terminal);
        Assert.EndsWith("cross runway two eight right at bravo", said.Tts);
    }

    [Fact]
    public void Cross_WithAnotherRunwayAhead_SaysHoldShortOfIt()
    {
        PilotSpeechText said = Said("CROSS 28R", Later("SWA919", "B738") with { CrossingTaxiway = "B", CrossingHoldShortRunway = "28L" });

        Assert.Equal("Southwest 919, cross runway 28R at B, hold short of runway 28L", said.Terminal);
        Assert.EndsWith("cross runway two eight right at bravo, hold short of runway two eight left", said.Tts);
    }

    [Fact]
    public void Cross_OfAOneDigitRunway_NamesIt()
    {
        PilotSpeechText said = Said("CROSS 9", Later("SWA919", "B738"));

        Assert.EndsWith("cross runway 9", said.Terminal);
        Assert.EndsWith("cross runway nine", said.Tts);
    }

    [Theory]
    [InlineData("SWA919", "B763", "Southwest 919 heavy", "southwest nine nineteen heavy")]
    [InlineData("UAE225", "A388", "Emirates 225 super", "emirates two twenty five super")]
    public void Heavy_IsSaid(string callsign, string type, string written, string spoken)
    {
        PilotSpeechText said = Said("HP", Later(callsign, type));

        Assert.Equal($"{written}, hold position", said.Terminal);
        Assert.Equal($"{spoken}, hold position", said.Tts);
    }

    [Fact]
    public void FirstTransmission_NamesTheFacility()
    {
        PilotSpeechText said = Said("HP", Later("SWA919", "B738") with { FirstTransmission = true });

        Assert.StartsWith("Southwest 919, Oakland Ground, ", said.Terminal);
        Assert.StartsWith($"{Southwest}, oakland ground, ", said.Tts);
    }

    [Fact]
    public void LaterTransmission_DoesNot()
    {
        PilotSpeechText said = Said("HP", Later("SWA919", "B738"));

        Assert.DoesNotContain("oakland", said.Terminal, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("oakland", said.Tts, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("N123AB", false, "N123AB", "november one two three alpha bravo")]
    [InlineData("N123AB", true, "N3AB", "november three alpha bravo")]
    [InlineData("SWA919", true, "Southwest 919", Southwest)]
    public void NNumber_IsShortenedOnlyWhenTheCallerSaysSo(string callsign, bool shorten, string written, string spoken)
    {
        PilotSpeechText said = Said("HP", Later(callsign, "B738") with { ShortenRegistration = shorten });

        Assert.StartsWith($"{written}, ", said.Terminal);
        Assert.StartsWith($"{spoken}, ", said.Tts);
    }

    [Fact]
    public void Contact_WithinTheFacility_LeavesTheLocationOut()
    {
        PilotSpeechText said = Said("CT OAK_TWR", Later("SWA919", "B738") with { ContactTarget = OaklandTower });

        Assert.Equal("Southwest 919, contact Tower, 127.2", said.Terminal);
        Assert.EndsWith("contact tower, one two seven point two", said.Tts);
    }

    [Fact]
    public void Contact_ToAnotherPositionThanTheContexts_Throws()
    {
        ControllerSpeechContext context = Later("SWA919", "B738") with { ContactTarget = OaklandTower };

        Assert.Throws<ArgumentException>(() => ControllerSpeech.Say(Parsed("CT NCT_DEP"), context));
    }

    [Theory]
    [InlineData(ToRunway30)]
    [InlineData("CT OAK_TWR")]
    public void ACommandWithoutItsPartOfTheContext_Throws(string command) =>
        Assert.Throws<ArgumentException>(() => ControllerSpeech.Say(Parsed(command), Later("SWA919", "B738")));

    [Fact]
    public void Contact_AnotherFacility_NamesIt()
    {
        var departure = new ControllerContactTarget("NCT_DEP", "NorCal Departure", 135.1, SameFacility: false);
        PilotSpeechText said = Said("CT NCT_DEP", Later("SWA919", "B738") with { ContactTarget = departure });

        Assert.EndsWith("contact NorCal Departure, 135.1", said.Terminal);
        Assert.EndsWith("contact norcal departure, one three five point one", said.Tts);
    }

    [Theory]
    [InlineData("Monterey Tower", "MRY_APP", "Monterey Approach", "contact Approach, 133.0")]
    [InlineData("Oakland Tower", "NCT_DEP", "NorCal Departure", "contact NorCal Departure, 133.0")]
    [InlineData("Oakland Tower", "OAK_36_CTR", "Oakland Center", "contact Oakland Center, 133.0")]
    public void Contact_LeavesOutTheLocationBothRadioNamesCarry(string speaker, string callsign, string target, string expected)
    {
        var contact = new ControllerContactTarget(callsign, target, 133.0, SameFacility: false);

        PilotSpeechText said = Said($"CT {callsign}", Later("SWA919", "B738") with { RadioName = speaker, ContactTarget = contact });

        Assert.Equal($"Southwest 919, {expected}", said.Terminal);
    }

    [Fact]
    public void Push_Approved_NamesTheTaxiwayAndFacing()
    {
        PilotSpeechText said = Said("PUSH T FACE S", Later("SWA919", "B738"));

        Assert.Equal("Southwest 919, pushback onto T approved, face south", said.Terminal);
        AssertInOrder(said.Tts, "onto tango", "approved", "face south");
        Assert.DoesNotContain("call for taxi", said.Tts);
    }

    [Fact]
    public void Push_AtYourDiscretion_InOneSentence()
    {
        PilotSpeechText said = Said("PUSH TE FACE S", Later("SWA2374", "B738") with { PushAtYourDiscretion = true });

        Assert.Equal("Southwest 2374, pushback onto TE at your discretion, face south, call for taxi", said.Terminal);
        AssertInOrder(said.Tts, "onto tango echo", "at your discretion", "face south", "call for taxi");
        Assert.DoesNotContain("approved", said.Tts);
    }

    [Fact]
    public void Push_WithoutAFacing_SaysNone()
    {
        PilotSpeechText said = Said("PUSH T", Later("SWA919", "B738"));

        Assert.EndsWith("onto T approved", said.Terminal);
        Assert.EndsWith("onto tango approved", said.Tts);
    }

    [Fact]
    public void Push_OntoASpot()
    {
        PilotSpeechText said = Said("PUSH $7A", Later("SWA919", "B738"));

        Assert.Contains("onto spot 7A", said.Terminal);
        Assert.Contains("onto spot seven alpha", said.Tts);
    }

    [Fact]
    public void Push_TailDirection()
    {
        PilotSpeechText said = Said("PUSH T TAIL S", Later("SWA919", "B738"));

        Assert.EndsWith("tail south", said.Terminal);
        Assert.EndsWith("tail south", said.Tts);
    }

    [Fact]
    public void Standby_WithTraffic_SpeaksTaxiwayAndTelephony()
    {
        AirportGroundLayout layout = Oak();
        AircraftState traffic = OnW(layout, "SWA12", "B738");
        SaidReason reason = GroundTrafficSaid.Traffic(traffic, layout, hasRoute: true);
        Assert.Matches("^traffic SWA taxiing [a-z]+ on W$", reason.Coded);

        PilotSpeechText said = Said($"STBY {reason.Coded}", Later("AAL5", "B738") with { StandbyReason = reason.Words });

        Assert.Matches("^American 5, stand by, traffic Southwest taxiing [a-z]+ on W$", said.Terminal);
        Assert.Matches("^american five, stand by, traffic southwest taxiing [a-z]+ on whiskey$", said.Tts);
    }

    [Fact]
    public void Standby_Bare()
    {
        ControllerSpeechContext context = Later("SWA919", "B738");
        Assert.Equal("Southwest 919, stand by", Said("STBY", context).Terminal);
        Assert.Equal($"{Southwest}, stand by", Said("STBY", context with { StandbyReason = new("traffic", "traffic") }).Tts);

        PilotSpeechText typed = Said("STBY working on your route", context);
        Assert.EndsWith("stand by, working on your route", typed.Terminal);
        Assert.EndsWith("stand by, working on your route", typed.Tts);
    }

    [Fact]
    public void Standby_Reason_SpokenText_IsPreparedForAVoice()
    {
        ControllerSpeechContext context = Later("SWA919", "B738") with { StandbyReason = new("behind the 737", "behind the seven thirty-seven") };

        Assert.EndsWith("behind the seven thirty seven", Said("STBY behind the 737", context).Tts);
    }

    /// <summary>
    /// Each builder of a said reason, with traffic whose coded name, stand and taxiway differ from their spoken forms: the
    /// words name what the command's text names, with no code and no figure left in what is spoken.
    /// </summary>
    [Fact]
    public void EverySaidBuilder_HasASpokenForm()
    {
        AirportGroundLayout layout = Oak();
        AircraftState asker = Aircraft("AAL5", "B738");
        AircraftState one = OnW(layout, "SWA12", "B738");
        one.Ground.PushedBackFrom = "S5";
        one.Ground.TowedFromStand = "S5";
        AircraftState two = OnW(layout, "UAL7", "A321");
        two.Ground.PushedBackFrom = "RON9";
        two.Ground.TowedFromStand = "RON9";
        List<AircraftState> three = [one, two, OnW(layout, "DAL9", "B738")];

        AssertWords(GroundTrafficSaid.Traffic(one, layout, hasRoute: false), "southwest");
        AssertWords(TaxiChooser.MultipleAircraft, "multiple aircraft");
        AssertWords(TaxiChooser.WorkingOnRoute, "your route");
        AssertWords(PushOffStandRule.PushersSaid(asker, [one]), "southwest seven thirty-seven", "gate sierra five");
        AssertWords(PushOffStandRule.PushersSaid(asker, [one, two]), "gate sierra five and parking romeo oscar november nine");
        AssertWords(PushOffStandRule.PushersSaid(asker, three), "multiple aircraft");
        AssertWords(PushOffStandRule.InboundSaid(asker, [one]), "southwest seven thirty-seven");
        AssertWords(PushOffStandRule.BehindForPushSaid(asker, two, "RON9"), "united three twenty-one", "parking romeo oscar november nine");
        AssertWords(PushOffStandRule.PushingAheadSaid(asker, two, "S5"), "united three twenty-one", "gate sierra five");
    }

    /// <summary>
    /// Traffic in a push reason: by company or airline and model, "heavy" when it is, its designator only in the command's text.
    /// </summary>
    [Theory]
    [InlineData("SWA5", "UAL7", "B772", "UAL B772", "United 777 heavy", "united triple seven heavy")]
    [InlineData("SWA5", "SWA12", "B738", "company B738", "company 737", "company seven thirty-seven")]
    [InlineData("SWA5", "N12345", "DH8D", "DH8D", "Dash 8", "dash eight")]
    [InlineData("SWA5", "N12345", "C172", "C172", "Cessna", "cessna")]
    [InlineData("SWA5", "N12345", "ZZZZ", "ZZZZ", "traffic", "traffic")]
    [InlineData("SWA5", "ZZQ12", "B738", "ZZQ B738", "737", "seven thirty-seven")]
    [InlineData("SWA5", "ZZQ12", "ZZZZ", "ZZQ ZZZZ", "traffic", "traffic")]
    [InlineData("SWA5", "SWA12", "ZZZZ", "company ZZZZ", "company traffic", "company traffic")]
    public void PushReason_NamesTheTrafficByItsModel(string asker, string other, string type, string coded, string written, string spoken)
    {
        SaidReason? reason = PushOffStandRule.InboundSaid(Aircraft(asker, "B738"), [Aircraft(other, type)]);

        Assert.NotNull(reason);
        Assert.StartsWith($"{coded} taxiing", reason.Coded);
        Assert.StartsWith($"{written} taxiing", reason.Written);
        Assert.StartsWith($"{spoken} taxiing", reason.Spoken);
    }

    /// <summary>Traffic on the ground in a taxi reason: by its airline, else by its model, with "heavy" when it is.</summary>
    [Theory]
    [InlineData("UAL7", "B772", "traffic UAL heavy", "traffic United heavy", "traffic united heavy")]
    [InlineData("N12345", "B772", "traffic B772 heavy", "traffic 777 heavy", "traffic triple seven heavy")]
    [InlineData("ZZQ12", "B738", "traffic ZZQ", "traffic 737", "traffic seven thirty-seven")]
    [InlineData("ZZQ12", "ZZZZ", "traffic ZZQ", "traffic", "traffic")]
    [InlineData("N12345", "ZZZZ", "traffic ZZZZ", "traffic", "traffic")]
    public void TaxiReason_NamesTheTrafficByAirlineOrModel(string callsign, string type, string coded, string written, string spoken)
    {
        AirportGroundLayout layout = Oak();
        SaidReason reason = GroundTrafficSaid.Traffic(OnW(layout, callsign, type), layout, hasRoute: false);

        Assert.Equal(new SaidReason($"{coded} on W", $"{written} on W", $"{spoken} on whiskey"), reason);
    }

    /// <summary>One on an alley's ramp, nearer it than any named taxiway, is on no taxiway to name: the words point at the route.</summary>
    [Fact]
    public void TaxiReason_ForTrafficOnARampAlley_NamesTheRouteAndNoTaxiway()
    {
        AirportGroundLayout layout = Oak();
        AircraftState traffic = OnRampAlley(layout, "SWA12", "B738");

        Assert.Null(GroundTrafficSaid.Taxiway(traffic, layout));
        Assert.Equal(
            new SaidReason("traffic SWA on your route", "traffic Southwest on your route", "traffic southwest on your route"),
            GroundTrafficSaid.Traffic(traffic, layout, hasRoute: false)
        );
    }

    /// <summary>One taxiing through the same place may be on its way off the ramp, so it keeps the nearest taxiway's name.</summary>
    [Fact]
    public void TaxiReason_ForTrafficTaxiingThroughARampAlley_NamesTheNearestTaxiway()
    {
        AirportGroundLayout layout = Oak();
        AircraftState traffic = OnRampAlley(layout, "SWA12", "B738");
        string? nearest = layout.FindNearestTaxiEdge(traffic.Position)?.Edge.TaxiwayName;

        Assert.EndsWith($" on {nearest}", GroundTrafficSaid.Traffic(traffic, layout, hasRoute: true).Coded);
    }

    /// <summary>
    /// An aircraft 10 ft abeam the middle of the ramp edge nearest stand 27 that joins no stand, over 50 ft from every named taxiway.
    /// </summary>
    private static AircraftState OnRampAlley(AirportGroundLayout layout, string callsign, string type)
    {
        GroundNode stand = layout.FindParkingByName("27") ?? throw new InvalidOperationException("no stand 27");
        (GroundEdge edge, LatLon beside) = layout
            .Edges.Where(edge => edge.IsRamp && edge.Nodes.All(node => node.Type is not (GroundNodeType.Parking or GroundNodeType.Helipad)))
            .Select(edge => (Edge: edge, Beside: BesideMiddle(edge, 10)))
            .Where(alley => TaxiwayDistanceFt(layout, alley.Beside) > 50)
            .OrderBy(alley => GeoMath.DistanceNm(alley.Beside, stand.Position))
            .First();
        Assert.InRange(GeoMath.DistanceToSegmentFt(beside, edge.Nodes[0].Position, edge.Nodes[1].Position), 9, 11);
        Assert.InRange(TaxiwayDistanceFt(layout, beside), 50, double.MaxValue);
        Assert.False(string.IsNullOrEmpty(layout.FindNearestTaxiEdge(beside)?.Edge.TaxiwayName));
        return Standing(Aircraft(callsign, type), beside, edge.Nodes[0].Position);
    }

    private static LatLon BesideMiddle(GroundEdge edge, double asideFt)
    {
        LatLon first = edge.Nodes[0].Position;
        LatLon second = edge.Nodes[1].Position;
        var middle = new LatLon((first.Lat + second.Lat) / 2.0, (first.Lon + second.Lon) / 2.0);
        var abeam = new TrueHeading((GeoMath.BearingTo(first, second) + 90) % 360);
        return GeoMath.ProjectPoint(middle, abeam, asideFt / GeoMath.FeetPerNm);
    }

    private static double TaxiwayDistanceFt(AirportGroundLayout layout, LatLon position) =>
        (layout.FindNearestTaxiEdge(position)?.DistNm ?? throw new InvalidOperationException("no taxi edge")) * GeoMath.FeetPerNm;

    private static void AssertWords(SaidReason? reason, params string[] spoken)
    {
        Assert.NotNull(reason);
        Assert.All(spoken, part => Assert.Contains(part, reason.Words.Tts));
        Assert.DoesNotMatch("[0-9A-Z]", reason.Words.Tts);
        Assert.DoesNotMatch("SWA|UAL|DAL|AAL|B738", reason.Words.Terminal);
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

    private static PilotSpeechText Said(string canonical, ControllerSpeechContext context)
    {
        PilotSpeechText? said = ControllerSpeech.Say(Parsed(canonical), context);
        Assert.NotNull(said);
        return said;
    }

    private static ParsedCommand Parsed(string canonical)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(canonical);
        Assert.True(parsed.IsSuccess, $"{canonical}: {parsed.Reason}");
        return Assert.Single(Assert.Single(parsed.Value!.Blocks).Commands);
    }

    /// <summary>Oakland Ground speaking to the aircraft again, with nothing else known.</summary>
    private static ControllerSpeechContext Later(string callsign, string type) => Later(Aircraft(callsign, type));

    private static ControllerSpeechContext Later(AircraftState aircraft) =>
        new()
        {
            Aircraft = aircraft,
            RadioName = "Oakland Ground",
            FirstTransmission = false,
            ShortenRegistration = false,
            TaxiCondition = null,
            TaxiRoute = null,
            CrossingTaxiway = null,
            CrossingClearedRunways = [],
            CrossingHoldShortRunway = null,
            AfterTheRelease = new RunwaysOnTheWay([], null),
            ContactTarget = null,
            PushAtYourDiscretion = false,
            StandbyReason = null,
        };

    /// <summary>SWA919 at one taxiway intersection of OAK facing another, with the route <paramref name="command"/> resolves to.</summary>
    private static ControllerSpeechContext OakTaxi(string command, string at, string toward, AutoCrossRunwayMode autoCross = AutoCrossRunwayMode.Off)
    {
        AirportGroundLayout layout = Oak();
        AircraftState aircraft = Standing(Aircraft("SWA919", "B738"), Crossing(layout, at).Position, Crossing(layout, toward).Position);
        return TaxiOf(aircraft, layout, command, autoCross);
    }

    /// <summary>The aircraft with the route <paramref name="command"/> resolves to, its crossings settled as at install.</summary>
    private static ControllerSpeechContext TaxiOf(AircraftState aircraft, AirportGroundLayout layout, string command, AutoCrossRunwayMode autoCross)
    {
        var dispatch = new GroundCommandHandler.TaxiDispatch(
            autoCross,
            ActiveRunways.Empty,
            IsScenarioScripted: true,
            ResultReachesController: false,
            ListAircraft: null,
            GroundCommandHandler.DepartureRunwayClearance.Taxi
        )
        {
            ClearsHeldCrossing = false,
        };
        TaxiCommand taxi = Assert.IsType<TaxiCommand>(Parsed(command));
        TaxiRoute? route = GroundCommandHandler.ResolveTaxiRoute(aircraft, taxi, layout, dispatch);
        Assert.NotNull(route);
        GroundCommandHandler.TaxiCrossings settled = GroundCommandHandler.SettleRunwayCrossings(
            aircraft,
            layout,
            route,
            new GroundCommandHandler.RunwayCrossingRules(autoCross, ActiveRunways.Empty, dispatch.ClearsHeldCrossing)
        );
        var chooser = new PhraseologyVerbalizer.RunwayEndChooser(
            aircraft,
            layout,
            ActiveRunways.Empty.With("OAK", [new ActiveRunway("28R", ActiveRunwayUse.Both), new ActiveRunway("28L", ActiveRunwayUse.Both)])
        );
        return Later(aircraft) with { TaxiRoute = new ControllerTaxiRoute(route, settled.UnsaidBars, chooser) };
    }

    private static bool IsBarOf(HoldShortPoint bar, string runway) =>
        (bar.TargetName is { Length: > 0 } target) && RunwayIdentifier.Parse(target).Contains(runway);

    /// <summary>SWA919 on 28R's centreline at B, facing along B, 28R assigned, in <paramref name="phase"/>.</summary>
    private static AircraftState On28RAtB(AirportGroundLayout layout, bool southbound, Phase phase)
    {
        List<GroundNode> bars =
        [
            .. layout
                .Nodes.Values.Where(node => node.Type == GroundNodeType.RunwayHoldShort)
                .Where(node => (node.RunwayId is { } id) && id.Contains("28R") && node.Edges.Any(edge => edge.MatchesTaxiway("B")))
                .OrderBy(node => node.Position.Lat),
        ];
        Assert.Equal(2, bars.Count);
        LatLon toward = southbound ? bars[0].Position : bars[1].Position;
        var centre = new LatLon((bars[0].Position.Lat + bars[1].Position.Lat) / 2.0, (bars[0].Position.Lon + bars[1].Position.Lon) / 2.0);
        AircraftState aircraft = Standing(Aircraft("SWA919", "B738"), centre, toward);
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "28R") ?? throw new InvalidOperationException("no OAK 28R");
        aircraft.Phases = new PhaseList { AssignedRunway = runway };
        aircraft.Phases.Add(phase);
        return aircraft;
    }

    private static AirportGroundLayout Oak() => new TestAirportGroundData().GetLayout("OAK") ?? throw new InvalidOperationException("no OAK layout");

    private static GroundNode Crossing(AirportGroundLayout layout, string taxiways)
    {
        string[] names = taxiways.Split('/');
        return layout.FindIntersectionNode(names[0], names[1]) ?? throw new InvalidOperationException($"no {taxiways} intersection");
    }

    private static AircraftState Aircraft(string callsign, string type) => new() { Callsign = callsign, AircraftType = type };

    /// <summary>An aircraft in the middle of the W edge that leaves the W/W1 intersection.</summary>
    private static AircraftState OnW(AirportGroundLayout layout, string callsign, string type)
    {
        GroundNode junction = Crossing(layout, "W/W1");
        GroundNode along = junction.Edges.OfType<GroundEdge>().First(edge => edge.MatchesTaxiway("W")).OtherNode(junction);
        var middle = new LatLon((junction.Position.Lat + along.Position.Lat) / 2.0, (junction.Position.Lon + along.Position.Lon) / 2.0);
        return Standing(Aircraft(callsign, type), middle, junction.Position);
    }

    private static AircraftState Standing(AircraftState aircraft, LatLon at, LatLon toward)
    {
        aircraft.Position = at;
        aircraft.TrueHeading = new TrueHeading(GeoMath.BearingTo(at, toward));
        aircraft.IsOnGround = true;
        aircraft.AirportId = "OAK";
        return aircraft;
    }
}
