using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// The points behind a stopped aircraft that <c>PUSHP</c> takes (<see cref="GroundCommandHandler.FindPushPastOffers"/>), on the
/// real SFO and OAK layouts: what is listed and in which order, and that the simulation takes every command listed and
/// tows the aircraft as far as the offer says.
/// </summary>
public class PushPastOfferTests(ITestOutputHelper output)
{
    private const string Pusher = "UAL1";
    private const string Narrowbody = "B738";
    private const string LightAircraft = "C172";
    private const string Taxiway = "A";

    /// <summary>The tick budget for one tow, seconds.</summary>
    private const int MaxTowSeconds = 900;

    /// <summary>How far a tow's length may be from the distance its offer gives, feet.</summary>
    private const double DistanceToleranceFt = 30.0;

    /// <summary>How much shorter than the way along it the straight line past a bend is, at least, feet.</summary>
    private const double BendFt = 100.0;

    [Fact]
    public void StoppedOnATaxiway_ListsThePointsBehindNearestFirst()
    {
        if (Load("SFO") is not { } layout)
        {
            return;
        }

        PushPastStance stance = NoseSouthOnA(layout);

        PushPastOffers offers = Offers(layout, stance);

        Assert.Equal(Taxiway, offers.Taxiway);
        Assert.Equal("south", offers.FacingWord);
        List<string> labels = [.. offers.Offers.Select(o => o.Label)];
        Assert.Equal(["BC", "G", "spot 23"], labels.Take(3));
        Assert.DoesNotContain("AY2", labels);
        Assert.InRange(labels.Count, 1, GroundCommandHandler.MaxPushPastOffers);
        Assert.Equal(offers.Offers.OrderBy(o => o.DistanceFt), offers.Offers);
        Assert.Equal(["PUSHP A BC S", "PUSHP A G S", "PUSHP A $23 S"], offers.Offers.Take(3).Select(o => o.Command));
        Assert.All(offers.Offers, o => Assert.False(Resolve(layout, stance, o.Command).Past.Projected, $"{o.Label} is projected"));
        Assert.All(offers.Offers, o => AssertTowsAsFarAsItSays(layout, stance, o));
    }

    /// <summary>
    /// AY1 leaves A almost along it, so a push past it stops far beyond its junction: its row stands where the tow ends, not
    /// where the junction, nearer than G's, is.
    /// </summary>
    [Fact]
    public void ACrossingAlmostAlongTheTaxiway_IsListedByWhereTheTowStops()
    {
        if (Load("SFO") is not { } layout)
        {
            return;
        }

        PushPastStance stance = NoseSouthOnA(layout);
        LatLon ay1 = Junction(layout, Taxiway, "AY1").Position;
        LatLon g = Junction(layout, Taxiway, "G").Position;
        Assert.True(DistanceFt(stance.Position, ay1) < DistanceFt(stance.Position, g), "AY1 does not meet A before G");

        List<string> labels = [.. Offers(layout, stance).Offers.Select(o => o.Label)];

        Assert.True(labels.IndexOf("AY1") > labels.IndexOf("G"), string.Join(", ", labels));
    }

    [Fact]
    public void OffAnyTaxiway_OffersNothing()
    {
        if (Load("SFO") is not { } layout)
        {
            return;
        }

        List<GroundEdge> taxiways = [.. layout.Edges.Where(e => !e.IsRamp && !e.IsRunwayCenterline && !e.IsRunwayCrossingLink)];
        GroundNode stand = layout
            .Nodes.Values.Where(n => n.Type == GroundNodeType.Parking)
            .OrderBy(n => n.Id)
            .First(n =>
                taxiways.All(e =>
                    GeoMath.DistanceToSegmentFt(n.Position, e.Nodes[0].Position, e.Nodes[^1].Position) > GroundCommandHandler.OnPushTaxiwayFt
                )
            );

        Assert.Null(GroundCommandHandler.FindPushPastOffers(layout, new PushPastStance(stand.Position, new TrueHeading(0.0), Narrowbody, false)));
    }

    /// <summary>On taxiway F across runway 1L/19R: an aircraft holding over the runway is offered nothing, as its PUSHP is refused.</summary>
    [Fact]
    public void HoldingOverARunway_OffersNothing()
    {
        if (Load("SFO") is not { } layout)
        {
            return;
        }

        SfoCrossing crossing = SfoGroundHarness.ResolveSfoCrossing(layout);
        PushPastStance over = new(crossing.BeyondNode.Position, Toward(crossing.ApproachBar, crossing.FarBar), Narrowbody, true);

        Assert.Null(GroundCommandHandler.FindPushPastOffers(layout, over));
        Assert.Null(GroundCommandHandler.FindPushPastOfferAt(layout, over, crossing.ApproachNode.Id));
        Assert.NotNull(GroundCommandHandler.FindPushPastOffers(layout, over with { Holds = false }));
    }

    /// <summary>Holding on taxiway F short of runway 1L/19R, clear of its pavement, the aircraft is offered F's points behind it.</summary>
    [Fact]
    public void HoldingClearOfTheRunway_IsOfferedThePointsBehind()
    {
        if (Load("SFO") is not { } layout)
        {
            return;
        }

        SfoCrossing crossing = SfoGroundHarness.ResolveSfoCrossing(layout);

        PushPastOffers offers = Offers(
            layout,
            new PushPastStance(crossing.ApproachNode.Position, Toward(crossing.ApproachBar, crossing.FarBar), Narrowbody, true)
        );

        Assert.Equal(SfoGroundHarness.CrossingTaxiway, offers.Taxiway);
        Assert.NotEmpty(offers.Offers);
    }

    /// <summary>
    /// Taxied across runway 1L/19R on F and stopped at its far bar, every taxiway behind but those short of the bar lies across
    /// the runway: PUSHP never takes B, so it is not offered, as a row or at its node.
    /// </summary>
    [Fact]
    public void APointAcrossARunway_IsNotOffered()
    {
        if (Load("SFO") is not { } layout)
        {
            return;
        }

        const string F = SfoGroundHarness.CrossingTaxiway;
        SfoCrossing crossing = SfoGroundHarness.ResolveSfoCrossing(layout);
        var stance = new PushPastStance(crossing.FarBar.Position, Toward(crossing.ApproachBar, crossing.FarBar), Narrowbody, true);
        var facing = new MagneticHeading(MagneticDeclination.TrueToMagnetic(stance.Heading.Degrees, stance.Position));
        string pastB = $"PUSHP {F} B {GroundCommandParser.CardinalToken(facing)}";
        PushPastStop stop = Resolve(layout, stance, pastB);
        (CommandResult refused, _, _) = Give(layout, stance, pastB);
        output.WriteLine($"{pastB}: {refused.Message}");
        Assert.False(refused.Success, refused.Message);
        Assert.Contains("runway", refused.Message);

        PushPastOffers offers = Offers(layout, stance);

        Assert.Equal(F, offers.Taxiway);
        Assert.DoesNotContain("B", offers.Offers.Select(o => o.Label));
        Assert.Null(
            GroundCommandHandler.FindPushPastOfferAt(layout, stance, stop.Past.Node?.Id ?? throw new InvalidOperationException("B has no node on F"))
        );
        Assert.All(offers.Offers, o => Assert.True(Give(layout, stance, o.Command).Result.Success, $"{o.Command} is refused"));
    }

    /// <summary>On A between K and T7A, nose west, more than eight points lie behind: T6B, the next one, is taken but not listed.</summary>
    [Fact]
    public void MoreThanEightPointsBehind_ListsTheNearestEight()
    {
        if (Load("SFO") is not { } layout)
        {
            return;
        }

        PushPastStance stance = Between(Junction(layout, Taxiway, "T7A"), Junction(layout, Taxiway, "K"), Narrowbody);

        PushPastOffers offers = Offers(layout, stance);
        PushPastOffer? beyond = GroundCommandHandler.FindPushPastOfferAt(layout, stance, Junction(layout, Taxiway, "T6B").Id)?.Offers.Single();

        Assert.Equal(GroundCommandHandler.MaxPushPastOffers, offers.Offers.Count);
        Assert.NotNull(beyond);
        Assert.DoesNotContain(beyond.Command, offers.Offers.Select(o => o.Command));
        Assert.True(beyond.DistanceFt >= offers.Offers[^1].DistanceFt, $"T6B at {beyond.DistanceFt:F0} ft was left out for one farther");
    }

    [Fact]
    public void ANodeBehind_IsOfferedByItsNumber()
    {
        if (Load("SFO") is not { } layout)
        {
            return;
        }

        PushPastStance stance = NoseSouthOnA(layout);
        GroundNode node = BareNodeOnA(layout, stance, 300.0);

        PushPastOffers? found = GroundCommandHandler.FindPushPastOfferAt(layout, stance, node.Id);

        Assert.NotNull(found);
        Assert.Equal((Taxiway, "south"), (found.Taxiway, found.FacingWord));
        PushPastOffer offer = Assert.Single(found.Offers);
        Assert.Equal((PushPastOfferKind.Node, $"node {node.Id}", $"PUSHP A #{node.Id} S"), (offer.Kind, offer.Label, offer.Command));
        AssertTowsAsFarAsItSays(layout, stance, offer);
    }

    [Theory]
    [InlineData("BC")]
    [InlineData("G")]
    [InlineData("$23")]
    public void ANodeWithARowInTheList_TakesThatRowsCommand(string point)
    {
        if (Load("SFO") is not { } layout)
        {
            return;
        }

        PushPastStance stance = NoseSouthOnA(layout);
        string command = $"PUSHP A {point} S";
        PushPastOffer row = Offers(layout, stance).Offers.Single(o => o.Command == command);
        GroundNode node = Resolve(layout, stance, command).Past.Node ?? throw new InvalidOperationException($"{point} has no node on A");

        PushPastOffer? offer = GroundCommandHandler.FindPushPastOfferAt(layout, stance, node.Id)?.Offers.Single();

        Assert.Equal((row.Label, row.Kind, row.Command, row.DistanceFt), (offer?.Label, offer?.Kind, offer?.Command, offer?.DistanceFt));
    }

    /// <summary>
    /// At MIA spots 9 and 10 stand off taxiway N, each at the end of its lead-in: a right click lands on the marker, which answers
    /// the row of the spot behind the aircraft, and nothing for the one ahead.
    /// </summary>
    [Theory]
    [InlineData("9", 292, "10", 285)]
    [InlineData("10", 285, "9", 292)]
    public void ASpotsMarkerOffTheTaxiway_TakesThatSpotsRow(string behind, int behindId, string ahead, int aheadId)
    {
        if (Load("MIA") is not { } layout)
        {
            return;
        }

        PushPastStance stance = Between(layout.Nodes[behindId], layout.Nodes[aheadId], Narrowbody);
        GroundNode marker = layout.FindSpotNodeByName(behind) ?? throw new InvalidOperationException($"MIA has no spot {behind}");
        GroundNode other = layout.FindSpotNodeByName(ahead) ?? throw new InvalidOperationException($"MIA has no spot {ahead}");
        PushPastOffers offers = Offers(layout, stance);
        PushPastOffer row = offers.Offers.Single(o => o.Label == $"spot {behind}");
        Assert.Equal("N", offers.Taxiway);
        Assert.NotEqual(marker.Id, Resolve(layout, stance, row.Command).Past.Node?.Id);

        PushPastOffer? offer = GroundCommandHandler.FindPushPastOfferAt(layout, stance, marker.Id)?.Offers.Single();

        Assert.Equal((row.Label, row.Kind, row.Command, row.DistanceFt), (offer?.Label, offer?.Kind, offer?.Command, offer?.DistanceFt));
        Assert.Null(GroundCommandHandler.FindPushPastOfferAt(layout, stance, other.Id));
    }

    /// <summary>Spot 4 stands on M2, far from A: its marker answers nothing for an aircraft on A.</summary>
    [Fact]
    public void AMarkerOfAnotherTaxiwaysSpot_IsNotOffered()
    {
        if (Load("SFO") is not { } layout)
        {
            return;
        }

        GroundNode marker = layout.FindSpotNodeByName("4") ?? throw new InvalidOperationException("SFO has no spot 4");

        Assert.Null(GroundCommandHandler.FindPushPastOfferAt(layout, NoseSouthOnA(layout), marker.Id));
    }

    /// <summary>
    /// On B, nose southwest, where B turns south behind the aircraft: an offer says the facing at its stop where that is another
    /// one, and every taxiway whose clearance the stop is in, as the command's own answer does.
    /// </summary>
    [Theory]
    [InlineData("B5", "south", "B4")]
    [InlineData("B3", "south", null)]
    [InlineData("B2", null, "B1")]
    public void AnOffer_SaysWhatTheCommandsAnswerSaysOfTheStop(string past, string? endFacing, string? clearanceOf)
    {
        if (Load("SFO") is not { } layout)
        {
            return;
        }

        PushPastStance stance = Between(layout.Nodes[117], layout.Nodes[116], Narrowbody);
        PushPastOffers offers = Offers(layout, stance);
        Assert.Equal("southwest", offers.FacingWord);

        PushPastOffer offer = offers.Offers.Single(o => o.Label == past);

        Assert.Equal(endFacing, offer.EndFacingWord);
        Assert.Equal((clearanceOf is null) ? [] : [clearanceOf], offer.InClearanceOf);
        CommandResult answer = Give(layout, stance, offer.Command).Result;
        Assert.True(answer.Success, answer.Message);
        Assert.Equal(offer.InClearanceOf.Count, answer.Message!.Split("(stops in taxiway ").Length - 1);
        Assert.All(offer.InClearanceOf, taxiway => Assert.Contains($"(stops in taxiway {taxiway}'s clearance)", answer.Message));
    }

    /// <summary>The cheap question answers as the full search does whether there is a push back to start at all.</summary>
    [Fact]
    public void StandsOnPushTaxiway_AnswersWhetherThereIsAPushBackToStart()
    {
        if (Load("SFO") is not { } layout)
        {
            return;
        }

        SfoCrossing crossing = SfoGroundHarness.ResolveSfoCrossing(layout);
        PushPastStance over = new(crossing.BeyondNode.Position, Toward(crossing.ApproachBar, crossing.FarBar), Narrowbody, true);
        PushPastStance onA = NoseSouthOnA(layout);

        Assert.True(GroundCommandHandler.StandsOnPushTaxiway(layout, onA));
        Assert.False(GroundCommandHandler.StandsOnPushTaxiway(layout, over));
        Assert.True(GroundCommandHandler.StandsOnPushTaxiway(layout, over with { Holds = false }));
        Assert.False(GroundCommandHandler.StandsOnPushTaxiway(layout, onA with { Position = new LatLon(37.70, -122.30) }));
    }

    [Fact]
    public void ANodeAheadOrOfAnotherTaxiway_IsNotOffered()
    {
        if (Load("SFO") is not { } layout)
        {
            return;
        }

        PushPastStance stance = NoseSouthOnA(layout);
        GroundNode offA = layout.GetNodesOnTaxiway("B").First(n => !n.Edges.Any(e => e.MatchesTaxiway(Taxiway)));

        Assert.Null(GroundCommandHandler.FindPushPastOfferAt(layout, stance, BareNodeOnA(layout, stance, -300.0).Id));
        Assert.Null(GroundCommandHandler.FindPushPastOfferAt(layout, stance, offA.Id));
        Assert.Null(GroundCommandHandler.FindPushPastOfferAt(layout, stance, int.MaxValue));
    }

    /// <summary>Z turns between its ZS end and C: the offer's distance follows the taxiway round, as the tow does.</summary>
    [Fact]
    public void ATaxiwayThatBends_IsMeasuredAlongIt()
    {
        if (Load("SFO") is not { } layout)
        {
            return;
        }

        PushPastStance stance = Between(layout.Nodes[638], layout.Nodes[639], Narrowbody);

        PushPastOffer pastC = Offers(layout, stance).Offers.Single(o => o.Label == "C");

        double straightFt = DistanceFt(stance.Position, Resolve(layout, stance, pastC.Command).StopAt);
        output.WriteLine($"{pastC.DistanceFt:F0} ft along Z, {straightFt:F0} ft straight");
        Assert.True(pastC.DistanceFt > straightFt + BendFt, $"{pastC.DistanceFt:F0} ft is the straight line's {straightFt:F0} ft");
        AssertTowsAsFarAsItSays(layout, stance, pastC);
    }

    /// <summary>A light aircraft on OAK's B, nose southwest, past its spot 2, B5 and S.</summary>
    [Fact]
    public void ALightAircraftAtOakland_IsOfferedThePointsBehind()
    {
        if (Load("OAK") is not { } layout)
        {
            return;
        }

        PushPastStance stance = Between(layout.Nodes[10], layout.Nodes[160], LightAircraft);

        PushPastOffers offers = Offers(layout, stance);

        Assert.Equal(("B", "southwest"), (offers.Taxiway, offers.FacingWord));
        Assert.Equal(["PUSHP B $2 SW", "PUSHP B B5 SW", "PUSHP B S SW"], offers.Offers.Select(o => o.Command));
        Assert.All(offers.Offers, o => AssertTowsAsFarAsItSays(layout, stance, o));
    }

    /// <summary>
    /// Points PUSHP refuses for what the layout alone gives: the tow cannot line up on the taxiway past them, or swings too far
    /// over it. SFO's L runs past L2 north of the aircraft, OAK's A past spot A8RS and its D past K.
    /// </summary>
    [Theory]
    [InlineData("SFO", "L", 316, 317, 0.5, Narrowbody, "L2", "N")]
    [InlineData("OAK", "A", 6, 5, 0.5, Narrowbody, "$A8RS", "N")]
    [InlineData("OAK", "D", 402, null, 0.25, LightAircraft, "K", "SE")]
    public void APointPushpRefusesOnTheLayoutAlone_IsNotOffered(
        string airport,
        string taxiway,
        int behindId,
        int? aheadId,
        double part,
        string aircraftType,
        string point,
        string facing
    )
    {
        if (Load(airport) is not { } layout)
        {
            return;
        }

        string command = $"PUSHP {taxiway} {point} {facing}";
        GroundNode behind = layout.Nodes[behindId];
        GroundNode ahead = aheadId is { } id ? layout.Nodes[id] : NextAwayFrom(behind, taxiway, Junction(layout, taxiway, point));
        PushPastStance stance = Along(behind, ahead, part, aircraftType);
        GroundNode at = Resolve(layout, stance, command).Past.Node ?? throw new InvalidOperationException($"{point} has no node on {taxiway}");
        CommandResult refused = Give(layout, stance, command).Result;
        output.WriteLine($"{command}: {refused.Message}");
        Assert.False(refused.Success, refused.Message);

        Assert.DoesNotContain(command, Offers(layout, stance).Offers.Select(o => o.Command));
        Assert.DoesNotContain(command, (GroundCommandHandler.FindPushPastOfferAt(layout, stance, at.Id)?.Offers ?? []).Select(o => o.Command));
    }

    /// <summary>With no other aircraft in the room, the simulation takes every command offered from every pose these tests use.</summary>
    [Theory]
    [InlineData("SFO")]
    [InlineData("OAK")]
    public void EveryOffer_SentAsItsCommand_IsAccepted(string airport)
    {
        if (Load(airport) is not { } layout)
        {
            return;
        }

        var refused = new List<string>();
        int sent = 0;
        foreach ((string pose, PushPastStance stance) in PosesAt(layout))
        {
            foreach (PushPastOffer offer in Offers(layout, stance).Offers)
            {
                sent++;
                CommandResult result = Give(layout, stance, offer.Command).Result;
                if (!result.Success)
                {
                    refused.Add($"{pose}, {offer.Command}: {result.Message}");
                }
            }
        }

        output.WriteLine($"{airport}: {sent} offers sent");
        Assert.NotEqual(0, sent);
        Assert.Empty(refused);
    }

    private static AirportGroundLayout? Load(string airport)
    {
        TestVnasData.EnsureInitialized();
        return new TestAirportGroundData().GetLayout(airport);
    }

    private PushPastOffers Offers(AirportGroundLayout layout, PushPastStance stance)
    {
        PushPastOffers? offers = GroundCommandHandler.FindPushPastOffers(layout, stance);
        Assert.NotNull(offers);
        foreach (PushPastOffer offer in offers.Offers)
        {
            output.WriteLine($"{offers.Taxiway} {offers.FacingWord}: {offer.Label} ({offer.Kind}) {offer.DistanceFt:F0} ft, {offer.Command}");
        }

        return offers;
    }

    private static PushPastStop Resolve(AirportGroundLayout layout, PushPastStance stance, string command)
    {
        PushbackPastCommand push = Assert.IsType<PushbackPastCommand>(GroundCommandParser.ParsePushbackPast(command["PUSHP ".Length..]).Value);
        PushPastStop? stop = GroundCommandHandler.ResolvePushPast(layout, push, stance.Position, stance.AircraftType).Stop;
        Assert.NotNull(stop);
        return stop;
    }

    /// <summary>A fresh aircraft standing so takes the command and is towed, along its own track, as far as the offer says.</summary>
    private void AssertTowsAsFarAsItSays(AirportGroundLayout layout, PushPastStance stance, PushPastOffer offer)
    {
        (CommandResult result, SimulationEngine engine, AircraftState aircraft) = Give(layout, stance, offer.Command);
        Assert.True(result.Success, $"{offer.Command}: {result.Message}");
        LatLon last = aircraft.Position;
        double towedFt = 0.0;
        int seconds = SfoGroundHarness.TickUntil(
            engine,
            () => aircraft.Phases?.CurrentPhase is HoldingAfterPushbackPhase,
            MaxTowSeconds,
            _ =>
            {
                towedFt += DistanceFt(last, aircraft.Position);
                last = aircraft.Position;
            }
        );

        output.WriteLine($"{offer.Command}: towed {towedFt:F0} ft in {seconds} s, offered {offer.DistanceFt:F0} ft");
        Assert.True(seconds > 0, $"{offer.Command} never came to rest");
        Assert.InRange(towedFt, offer.DistanceFt - DistanceToleranceFt, offer.DistanceFt + DistanceToleranceFt);
    }

    /// <summary>The simulation's answer to the command, given to a fresh aircraft standing so.</summary>
    private static (CommandResult Result, SimulationEngine Engine, AircraftState Aircraft) Give(
        AirportGroundLayout layout,
        PushPastStance stance,
        string command
    )
    {
        SfoGround ground = new(Engine(layout.AirportId), layout);
        var stoppedAt = new GroundNode
        {
            Id = -1,
            Position = stance.Position,
            Type = GroundNodeType.TaxiwayIntersection,
        };
        AircraftState aircraft = SfoGroundHarness.SpawnAt(
            ground,
            Pusher,
            stance.AircraftType,
            (stoppedAt, stance.Heading),
            stance.Holds ? new HoldingInPositionPhase() : new TaxiingPhase()
        );
        return (ground.Engine.SendCommand(Pusher, command), ground.Engine, aircraft);
    }

    private static SimulationEngine Engine(string airport) =>
        new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-push-past-offers",
                ScenarioName = "Push past offers",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = airport,
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
            },
        };

    /// <summary>A B738 holding on A halfway between AY2 and BC, its nose south toward AY2.</summary>
    private static PushPastStance NoseSouthOnA(AirportGroundLayout layout) =>
        Between(Junction(layout, Taxiway, "BC"), Junction(layout, Taxiway, "AY2"), Narrowbody);

    /// <summary>Holding halfway from <paramref name="behind"/> to <paramref name="ahead"/>, facing the latter.</summary>
    private static PushPastStance Between(GroundNode behind, GroundNode ahead, string aircraftType) => Along(behind, ahead, 0.5, aircraftType);

    /// <summary>Holding <paramref name="part"/> of the way from <paramref name="behind"/> to <paramref name="ahead"/>, facing the latter.</summary>
    private static PushPastStance Along(GroundNode behind, GroundNode ahead, double part, string aircraftType)
    {
        TrueHeading heading = Toward(behind, ahead);
        double alongNm = GeoMath.DistanceNm(behind.Position, ahead.Position) * part;
        return new PushPastStance(GeoMath.ProjectPoint(behind.Position, heading, alongNm), heading, aircraftType, true);
    }

    /// <summary>The poses these tests use at the layout's airport, each with a name for a failure.</summary>
    private static List<(string Name, PushPastStance Stance)> PosesAt(AirportGroundLayout layout)
    {
        if (layout.AirportId.Equals("OAK", StringComparison.OrdinalIgnoreCase))
        {
            return
            [
                ("B, nose southwest", Between(layout.Nodes[10], layout.Nodes[160], LightAircraft)),
                ("A before A8RS", Between(layout.Nodes[6], layout.Nodes[5], Narrowbody)),
                ("D past K", Along(layout.Nodes[402], NextAwayFrom(layout.Nodes[402], "D", Junction(layout, "D", "K")), 0.25, LightAircraft)),
            ];
        }

        SfoCrossing crossing = SfoGroundHarness.ResolveSfoCrossing(layout);
        TrueHeading across = Toward(crossing.ApproachBar, crossing.FarBar);
        return
        [
            ("A, nose south", NoseSouthOnA(layout)),
            ("F over the runway", new PushPastStance(crossing.BeyondNode.Position, across, Narrowbody, false)),
            ("F short of the runway", new PushPastStance(crossing.ApproachNode.Position, across, Narrowbody, true)),
            ("F past the runway", new PushPastStance(crossing.FarBar.Position, across, Narrowbody, true)),
            ("A, nose west", Between(Junction(layout, Taxiway, "T7A"), Junction(layout, Taxiway, "K"), Narrowbody)),
            ("Z before its bend", Between(layout.Nodes[638], layout.Nodes[639], Narrowbody)),
            ("L past L2", Between(layout.Nodes[316], layout.Nodes[317], Narrowbody)),
        ];
    }

    /// <summary>The next node of <paramref name="taxiway"/>'s own line from <paramref name="node"/>, away from <paramref name="from"/>.</summary>
    private static GroundNode NextAwayFrom(GroundNode node, string taxiway, GroundNode from) =>
        node.Edges.OfType<GroundEdge>()
            .Where(e => e.MatchesTaxiway(taxiway))
            .Select(e => e.OtherNode(node))
            .MaxBy(n => DistanceFt(n.Position, from.Position))
        ?? throw new InvalidOperationException($"node {node.Id} has no edge of {taxiway}");

    private static TrueHeading Toward(GroundNode from, GroundNode to) => new(GeoMath.BearingTo(from.Position, to.Position));

    private static GroundNode Junction(AirportGroundLayout layout, string taxiway, string other) =>
        layout.FindStraightIntersectionNodes(taxiway, other).FirstOrDefault()
        ?? throw new InvalidOperationException($"{taxiway} and {other} do not meet");

    /// <summary>The node on A's own line alone nearest <paramref name="behindFt"/> behind the aircraft (ahead of it when negative).</summary>
    private static GroundNode BareNodeOnA(AirportGroundLayout layout, PushPastStance stance, double behindFt)
    {
        LatLon about = GeoMath.ProjectPoint(stance.Position, stance.Heading, -behindFt / GeoMath.FeetPerNm);
        GroundNode? node = layout
            .GetNodesOnTaxiway(Taxiway)
            .Where(n => (n.Type == GroundNodeType.TaxiwayIntersection) && n.Edges.OfType<GroundEdge>().All(e => e.MatchesTaxiway(Taxiway)))
            .Where(n => n.Edges.OfType<GroundEdge>().Any())
            .MinBy(n => DistanceFt(n.Position, about));
        Assert.NotNull(node);
        Assert.InRange(DistanceFt(node.Position, about), 0.0, 100.0);
        return node;
    }

    private static double DistanceFt(LatLon from, LatLon to) => GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm;
}
