using Xunit;
using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using TakeoffGate = Yaat.Sim.ControllerAi.Gates.TakeoffGate;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>Aircraft cleared or approved to cross the departure's runway that are not on it yet.</summary>
public partial class TakeoffGateTests
{
    private const string CrosserCallsign = "SWA2";

    /// <summary>The crossing counts from the moment it is issued, and one with none, or with its cleared bar still far off, does not.</summary>
    [Theory]
    [InlineData("released at the bar", true)]
    [InlineData("told at the bar, the pilot not moving yet", true)]
    [InlineData("taxiing 400 ft from its cleared bar", true)]
    [InlineData("taxiing 600 ft from its cleared bar", false)]
    [InlineData("holding at the bar, not cleared", false)]
    public void ClearedAcrossNotStarted_Closes(string state, bool closes)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState crosser = state switch
        {
            "released at the bar" => HeldAtCrossingBar(runway, cleared: true),
            "told at the bar, the pilot not moving yet" => ToldToCross(HeldAtCrossingBar(runway, cleared: false)),
            "taxiing 400 ft from its cleared bar" => TaxiingToCrossingBar(runway, 400, cleared: true),
            "taxiing 600 ft from its cleared bar" => TaxiingToCrossingBar(runway, 600, cleared: true),
            "holding at the bar, not cleared" => HeldAtCrossingBar(runway, cleared: false),
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Not a case of this test"),
        };

        GateResult result = EvaluateWithClaims(AtHoldShort(runway, "C172", DepartureCallsign), runway, new CrossingLedger(), crosser);

        AssertClosesOnly(closes, result, Claimed(CrosserCallsign));
    }

    /// <summary>An approval between positions counts wherever the aircraft is, before any clearance is issued.</summary>
    [Fact]
    public void ApprovedAcross_Closes()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState crosser = TaxiingToCrossingBar(runway, 3000, cleared: false);
        AircraftState departure = AtHoldShort(runway, "C172", DepartureCallsign);
        Assert.True(EvaluateWithClaims(departure, runway, new CrossingLedger(), crosser).IsOpen);

        AssertOnly(EvaluateWithClaims(departure, runway, ApprovedFor(CrosserCallsign, runway), crosser), Claimed(CrosserCallsign));
    }

    [Fact]
    public void DeparturesOwnClaim_IsIgnored()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = AtHoldShort(runway, "C172", DepartureCallsign);
        CrossingLedger ledger = ApprovedFor(DepartureCallsign, runway);
        Assert.Equal([DepartureCallsign], ClaimantsOf(runway, ledger, departure));

        Assert.True(EvaluateWithClaims(departure, runway, ledger).IsOpen);
    }

    private static GateBlock Claimed(string callsign) => new(GateBlockKind.CrossingInProgress, callsign, "3-1-3", null);

    private static AircraftState HeldAtCrossingBar(RunwayInfo runway, bool cleared)
    {
        AircraftState crosser = Aircraft(CrosserCallsign, "B738", runway, Abeam(runway, 3000, 600));
        crosser.Phases = new PhaseList();
        crosser.Phases.Add(HoldShort(HoldShortReason.RunwayCrossing, "28R/10L", cleared));
        crosser.Phases.Phases[0].Status = PhaseStatus.Active;
        return crosser;
    }

    private static AircraftState ToldToCross(AircraftState crosser)
    {
        Defer(crosser, isReactionDelay: true, new CrossRunwayCommand(["28R"], [], Expedite: false));
        return crosser;
    }

    /// <summary>An aircraft on a route across the runway, <paramref name="toBarFt"/> outside the bar it crosses at.</summary>
    private static AircraftState TaxiingToCrossingBar(RunwayInfo runway, double toBarFt, bool cleared)
    {
        TaxiRoute route = RouteTo(runway, HoldShortReason.RunwayCrossing, "28R/10L", endsAtBar: false);
        route.HoldShortPoints[0].IsCleared = cleared;
        LatLon bar = BarOf(Layout(runway.AirportId), runway).Position;
        var outward = new TrueHeading(runway.TrueHeading.Degrees + 90);
        AircraftState crosser = Aircraft(CrosserCallsign, "B738", runway, Move(bar, outward, toBarFt));
        crosser.Phases = new PhaseList();
        crosser.Phases.Add(new TaxiingPhase { Status = PhaseStatus.Active });
        crosser.Ground.AssignedTaxiRoute = route;
        return crosser;
    }

    private static CrossingLedger ApprovedFor(string callsign, RunwayInfo runway)
    {
        var ledger = new CrossingLedger();
        ClaimRunway claimed = CrossingRows.ClaimRunwayOf(runway.AirportId, runway);
        ledger.Request(
            new CrossingRequest
            {
                AircraftId = callsign,
                BarNode = 1,
                FieldId = claimed.FieldId,
                RunwayEndId = claimed.End1Id,
                RunwayEnd = runway.Designator,
                At = "B",
                RequestedBy = "GND",
                RequestedAtSeconds = 80,
            }
        );
        ledger.Approve(callsign, 1, "TWR", 90);
        return ledger;
    }

    private static IReadOnlyList<string> ClaimantsOf(RunwayInfo runway, CrossingLedger ledger, params AircraftState[] traffic) =>
        RunwayClaims.Of(CrossingRows.ClaimRunwayOf(runway.AirportId, runway), CrossingRows.ClaimRowsOf(traffic, runway.AirportId, runway), ledger);

    /// <summary>The gate at 100 s in still air, with the claims on the runway worked out as its caller does.</summary>
    private static GateResult EvaluateWithClaims(AircraftState departure, RunwayInfo runway, CrossingLedger ledger, params AircraftState[] others) =>
        TakeoffGate.Evaluate(
            departure,
            new GateInputs
            {
                Runway = runway,
                Layout = Layout(runway.AirportId),
                Aircraft = [.. others, departure],
                AirportRunways = RunwayOccupancy.AirportRunways(runway.AirportId),
                NowSeconds = 100,
                LagSeconds = LagSeconds,
                Wind = null,
                CrossingClaimants = ClaimantsOf(runway, ledger, [.. others, departure]),
            }
        );
}
