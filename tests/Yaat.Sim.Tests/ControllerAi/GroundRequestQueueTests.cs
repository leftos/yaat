using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// <see cref="GroundRequestQueue"/>'s ordering over hand-made entries — urgency tier first; within a tier crossings before
/// pilot requests, crossings by distance to the bar, requests by first ask; then the callsign's ordinal order; an entry
/// waiting longer than <see cref="GroundRequestQueue.AgePromotionSeconds"/> ranks one tier higher, once — and Ground's
/// urgency tiers (<see cref="GroundRequestQueue.GroundTier"/>) over aircraft on OAK's real layout.
/// </summary>
public class GroundRequestQueueTests
{
    private const double Now = 1000;

    public GroundRequestQueueTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Order_TierThenFirstAskThenCallsignOrdinal()
    {
        GroundRequestQueue queue = Build(
            Request("N3", 3, 20),
            Request("SWA969", 3, 10),
            Request("N2", 2, 50),
            Request("SWA1905", 3, 10),
            Request("N4", 4, 5)
        );

        Assert.Equal(["N2", "SWA1905", "SWA969", "N3", "N4"], Callsigns(queue));
    }

    [Fact]
    public void Order_PastTheAgeLimit_AnEntryRanksOneTierHigherOnce()
    {
        double justPast = Now - GroundRequestQueue.AgePromotionSeconds - 1;
        double justShort = Now - GroundRequestQueue.AgePromotionSeconds + 1;
        GroundRequestQueue queue = Build(
            Request("FRESH3", 3, Now - 10),
            Request("OLD4", 4, justPast),
            Request("YOUNG4", 4, justShort),
            Request("HOLD2", 2, Now - 5)
        );

        Assert.Equal(["HOLD2", "OLD4", "FRESH3", "YOUNG4"], Callsigns(queue));
        Assert.Equal(3, queue.Entries.Single(e => e.Aircraft.Callsign == "OLD4").EffectiveTier);
        Assert.Equal(4, queue.Entries.Single(e => e.Aircraft.Callsign == "YOUNG4").EffectiveTier);
    }

    [Fact]
    public void Order_AgedTopTier_StaysTopTier()
    {
        GroundRequestQueue queue = Build(Request("OLD1", 1, 0));

        Assert.Equal(1, Assert.Single(queue.Entries).EffectiveTier);
    }

    [Fact]
    public void Order_WithinATier_CrossingsBeforePilotRequests_CrossingsByDistanceToTheBar()
    {
        GroundRequestQueue queue = Build(Request("AREQ", 2, Now - 10), Crossing("ZFAR", 2, 400), Crossing("YNEAR", 2, 50), Crossing("XTOP", 1, 450));

        Assert.Equal(["XTOP", "YNEAR", "ZFAR", "AREQ"], Callsigns(queue));
    }

    [Fact]
    public void Order_ACrossingIsNeverAgePromoted()
    {
        GroundRequestQueue queue = Build(Crossing("CROSS", 2, 100));

        Assert.Equal(2, Assert.Single(queue.Entries).EffectiveTier);
    }

    [Fact]
    public void GroundTier_Crossing_MovingIsTierOne_StoppedAtTheBarIsTierTwo()
    {
        AirportGroundLayout layout = OakLayout();
        AircraftState moving = OnTheGround("MOVING", TaxiwayPosition(layout), layout, new HoldingInPositionPhase());
        moving.IndicatedAirspeed = 8;
        AircraftState stopped = OnTheGround("STOPPED", TaxiwayPosition(layout), layout, new HoldingInPositionPhase());

        Assert.Equal(1, Tier(moving, QueuedRequestKind.Crossing, layout));
        Assert.Equal(2, Tier(stopped, QueuedRequestKind.Crossing, layout));
    }

    [Fact]
    public void GroundTier_TaxiAfterARunwayExit_IsTierTwo_AfterAPushTierFour_FromAParkedAircraftTierFive_PushbackTierSix()
    {
        AirportGroundLayout layout = OakLayout();
        LatLon stand = StandPosition(layout);
        AircraftState pushed = OnTheGround("PUSHED", stand, layout, new HoldingAfterPushbackPhase());
        AircraftState exited = OnTheGround("EXITED", TaxiwayPosition(layout), layout, new HoldingAfterExitPhase());
        AircraftState parked = OnTheGround("PARKED", stand, layout, new AtParkingPhase());

        Assert.Equal(4, Tier(pushed, QueuedRequestKind.TaxiOut, layout));
        Assert.Equal(2, Tier(exited, QueuedRequestKind.TaxiIn, layout));
        Assert.Equal(5, Tier(parked, QueuedRequestKind.TaxiOut, layout));
        Assert.Equal(6, Tier(parked, QueuedRequestKind.Pushback, layout));
    }

    [Fact]
    public void GroundTier_Transfer_IsTierThree()
    {
        AirportGroundLayout layout = OakLayout();
        AircraftState departing = OnTheGround("DEPART", TaxiwayPosition(layout), layout, new HoldingInPositionPhase());

        Assert.Equal(3, Tier(departing, QueuedRequestKind.Transfer, layout));
    }

    [Fact]
    public void Order_ATransferRanksAfterARunwayExitAndAStoppedCrossing_AheadOfAnAgedPostPushRequest()
    {
        double aged = Now - GroundRequestQueue.AgePromotionSeconds - 1;
        GroundRequestQueue queue = Build(
            Request("STAND", 5, 0),
            Request("PUSHED", 4, aged),
            ("TRANSFER", new QueueCandidate(QueuedRequestKind.Transfer, null, 1000), 3),
            Request("EXIT", 2, Now - 10),
            Crossing("CROSS", 2, 50)
        );

        Assert.Equal(["CROSS", "EXIT", "TRANSFER", "PUSHED", "STAND"], Callsigns(queue));
        Assert.Equal([2, 2, 3, 3, 4], queue.Entries.Select(e => e.EffectiveTier));
    }

    /// <summary>
    /// An arrival holding after a runway clearing (<c>CLRWY</c>) asking to taxi in: tier 2 once clear of the runway, even
    /// where its position alone would read as off the movement area, and tier 1 while its tail is still inside the runway.
    /// </summary>
    [Fact]
    public void GroundTier_TaxiInAfterARunwayClearing_IsTierTwo_TierOneWithTheTailInsideTheRunway()
    {
        AirportGroundLayout layout = OakLayout();
        AircraftState cleared = OnTheGround(
            "CLEARED",
            StandPosition(layout),
            layout,
            new ClearRunwayPhase(runwayNodeId: 0, approachNodeId: 0),
            new HoldingInPositionPhase()
        );
        AircraftState tailInside = OnTheGround("TAILIN", TaxiwayPosition(layout), layout, new HoldingInPositionPhase("28L", "30"));

        Assert.Equal(2, Tier(cleared, QueuedRequestKind.TaxiIn, layout));
        Assert.Equal(1, Tier(tailInside, QueuedRequestKind.TaxiIn, layout));
    }

    /// <summary>
    /// An aircraft holding in position, not after a runway clearing, asking to taxi: tier 4 on a movement-area taxiway, tier
    /// 5 at a parking stand.
    /// </summary>
    [Fact]
    public void GroundTier_TaxiFromAHoldInPosition_OnATaxiwayIsTierFour_AtAStandTierFive()
    {
        AirportGroundLayout layout = OakLayout();
        AircraftState onTaxiway = OnTheGround("ONTWY", TaxiwayPosition(layout), layout, new HoldingInPositionPhase());
        AircraftState atStand = OnTheGround("ATSTAND", StandPosition(layout), layout, new HoldingInPositionPhase());
        Assert.False(RampLaneReposition.StartsOffMovementArea(layout, onTaxiway.Position, atParking: false, onTaxiway.AircraftType));
        Assert.True(RampLaneReposition.StartsOffMovementArea(layout, atStand.Position, atParking: false, atStand.AircraftType));

        Assert.Equal(4, Tier(onTaxiway, QueuedRequestKind.TaxiOut, layout));
        Assert.Equal(5, Tier(atStand, QueuedRequestKind.TaxiOut, layout));
    }

    /// <summary>
    /// A taxi request from an aircraft whose tail is still inside a runway is tier 1: a hold after an exit stopped inside the
    /// holding distance, a hold after an exit held short of another runway, and a hold short of a taxiway with the tail over
    /// the runway behind it.
    /// </summary>
    [Fact]
    public void GroundTier_TaxiWithTheTailStillInsideARunway_IsTierOne()
    {
        AirportGroundLayout layout = OakLayout();
        LatLon taxiway = TaxiwayPosition(layout);
        var insideHoldingDistance = HoldingAfterExitPhase.FromSnapshot(
            new HoldingAfterExitPhaseDto
            {
                Status = (int)PhaseStatus.Active,
                ElapsedSeconds = 0,
                RunwayId = "30",
                StoppedInsideHoldingDistance = true,
            }
        );
        AircraftState stoppedInside = Unstarted("INSIDE", taxiway, insideHoldingDistance);
        AircraftState heldShort = Unstarted("HELDSHORT", taxiway, new HoldingAfterExitPhase("30", "W", null, "28L"));
        var tailOver = new HoldShortPoint
        {
            NodeId = 1,
            Reason = HoldShortReason.ExplicitHoldShort,
            TargetName = "W",
            TailOverRunwayNodeId = 2,
        };
        AircraftState overTheRunway = Unstarted("TAILOVER", taxiway, new HoldingShortPhase(tailOver, HoldShortArrival.HeldShort));

        Assert.Equal(1, Tier(stoppedInside, QueuedRequestKind.TaxiIn, layout));
        Assert.Equal(1, Tier(heldShort, QueuedRequestKind.TaxiIn, layout));
        Assert.Equal(1, Tier(overTheRunway, QueuedRequestKind.TaxiOut, layout));
    }

    /// <summary>
    /// An aircraft holding in position on a ramp taxilane away from any stand (the middle of OAK's longest TE edge, TE being a
    /// ramp taxilane) asking to taxi is tier 5; one holding short of a taxiway bar is tier 4 on a movement-area taxiway (W)
    /// and tier 5 on the TE ramp taxilane.
    /// </summary>
    [Fact]
    public void GroundTier_TaxiFromARampTaxilaneIsTierFive_FromATaxiwayBarTierFourOnTheMovementArea()
    {
        AirportGroundLayout layout = OakLayout();
        LatLon taxilane = MiddleOfLongestEdge(layout, "TE");
        GroundNode nearest = layout.FindNearestNode(taxilane) ?? throw new InvalidOperationException("OAK has no nodes");
        Assert.True(RampLaneReposition.IsRampTaxilane(layout, "TE"));
        Assert.False(
            (nearest.Type == GroundNodeType.Parking) && (GeoMath.DistanceNm(taxilane, nearest.Position) * GeoMath.FeetPerNm <= 30),
            "the TE point is at a stand"
        );
        Assert.True(RampLaneReposition.StartsOffMovementArea(layout, taxilane, atParking: false, "B738"));
        AircraftState onTaxilane = OnTheGround("ONLANE", taxilane, layout, new HoldingInPositionPhase());
        AircraftState shortOnTaxiway = Unstarted(
            "SHORTTWY",
            TaxiwayPosition(layout),
            new HoldingShortPhase(TaxiwayBar("W"), HoldShortArrival.HeldShort)
        );
        AircraftState shortOnTaxilane = Unstarted("SHORTLANE", taxilane, new HoldingShortPhase(TaxiwayBar("TE"), HoldShortArrival.HeldShort));

        Assert.Equal(5, Tier(onTaxilane, QueuedRequestKind.TaxiOut, layout));
        Assert.Equal(4, Tier(shortOnTaxiway, QueuedRequestKind.TaxiOut, layout));
        Assert.Equal(5, Tier(shortOnTaxilane, QueuedRequestKind.TaxiOut, layout));
    }

    private static HoldShortPoint TaxiwayBar(string taxiway) =>
        new()
        {
            NodeId = 1,
            Reason = HoldShortReason.ExplicitHoldShort,
            TargetName = taxiway,
        };

    /// <summary>A B738 on OAK's ground at <paramref name="at"/> whose current phase is <paramref name="phase"/>, not started (as restored).</summary>
    private static AircraftState Unstarted(string callsign, LatLon at, Phase phase)
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = at,
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(phase);
        return aircraft;
    }

    private static (string Callsign, QueueCandidate Candidate, int Tier) Request(string callsign, int tier, double firstAsk) =>
        (callsign, new QueueCandidate(QueuedRequestKind.Pushback, firstAsk, 0), tier);

    private static (string Callsign, QueueCandidate Candidate, int Tier) Crossing(string callsign, int tier, double barDistanceFt) =>
        (callsign, new QueueCandidate(QueuedRequestKind.Crossing, null, barDistanceFt), tier);

    private static GroundRequestQueue Build(params (string Callsign, QueueCandidate Candidate, int Tier)[] rows)
    {
        List<AircraftState> jurisdiction = [.. rows.Select(row => new AircraftState { Callsign = row.Callsign, AircraftType = "B738" })];
        Dictionary<string, (string Callsign, QueueCandidate Candidate, int Tier)> byCallsign = rows.ToDictionary(
            row => row.Callsign,
            StringComparer.Ordinal
        );
        return GroundRequestQueue.Build(jurisdiction, [ac => byCallsign[ac.Callsign].Candidate], (ac, _) => byCallsign[ac.Callsign].Tier, Now);
    }

    private static List<string> Callsigns(GroundRequestQueue queue) => [.. queue.Entries.Select(e => e.Aircraft.Callsign)];

    private static int Tier(AircraftState aircraft, QueuedRequestKind kind, AirportGroundLayout layout) =>
        GroundRequestQueue.GroundTier(aircraft, new QueueCandidate(kind, kind == QueuedRequestKind.Crossing ? null : Now, 0), layout);

    private static AirportGroundLayout OakLayout() =>
        new TestAirportGroundData().GetLayout("OAK") ?? throw new InvalidOperationException("OAK layout missing");

    private static LatLon StandPosition(AirportGroundLayout layout) =>
        (layout.FindParkingByName("RON9") ?? throw new InvalidOperationException("OAK has no RON9")).Position;

    /// <summary>The middle of OAK's longest edge of taxiway W, a single-letter movement-area taxiway.</summary>
    private static LatLon TaxiwayPosition(AirportGroundLayout layout) => MiddleOfLongestEdge(layout, "W");

    private static LatLon MiddleOfLongestEdge(AirportGroundLayout layout, string taxiway)
    {
        GroundEdge edge = layout.Edges.OfType<GroundEdge>().Where(e => e.MatchesTaxiway(taxiway)).OrderByDescending(e => e.DistanceNm).First();
        LatLon a = edge.Nodes[0].Position;
        LatLon b = edge.Nodes[1].Position;
        return new LatLon((a.Lat + b.Lat) / 2, (a.Lon + b.Lon) / 2);
    }

    /// <summary>
    /// A B738 on OAK's ground at <paramref name="at"/> whose current phase is the last of <paramref name="phases"/> (any before
    /// it skipped through, as phases already flown).
    /// </summary>
    private static AircraftState OnTheGround(string callsign, LatLon at, AirportGroundLayout layout, params Phase[] phases)
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = at,
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList(),
        };
        foreach (Phase phase in phases)
        {
            aircraft.Phases.Add(phase);
        }

        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout);
        if (phases.Length == 1)
        {
            aircraft.Phases.Start(ctx);
        }
        else
        {
            aircraft.Phases.SkipAheadTo(phases.Length - 1, ctx);
        }

        return aircraft;
    }
}
