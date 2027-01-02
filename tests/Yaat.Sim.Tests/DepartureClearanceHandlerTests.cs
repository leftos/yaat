using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

[Collection("NavDbMutator")]
public class DepartureClearanceHandlerTests
{
    private static readonly ILogger Logger = new NullLogger<DepartureClearanceHandlerTests>();

    public DepartureClearanceHandlerTests()
    {
        TestVnasData.EnsureInitialized();
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static AircraftState MakeAircraft(string departure = "OAK", string? route = null)
    {
        var ac = new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = "B738",
            Position = new LatLon(37.728, -122.218),
            TrueHeading = new TrueHeading(280),
            Altitude = 6,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = departure, Route = route! },
            Phases = new PhaseList(),
        };
        return ac;
    }

    private static AircraftState Assigned(AircraftState ac, RunwayInfo runway)
    {
        ac.Phases!.AssignedRunway = runway;
        return ac;
    }

    private static RunwayInfo DefaultRunway() => TestRunwayFactory.Make(designator: "30", airportId: "OAK", heading: 310, elevationFt: 6);

    private static HoldingShortPhase MakeHoldingShort(string runway = "30/12")
    {
        return new HoldingShortPhase(
            new HoldShortPoint
            {
                NodeId = 10,
                Reason = HoldShortReason.DestinationRunway,
                TargetName = runway,
            },
            HoldShortArrival.HeldShort
        );
    }

    private static PhaseContext MinCtx(AircraftState ac) => CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty);

    /// <summary>
    /// A scope amendment of the plan's destination never flies the pilot: the on-course departure goes direct to the
    /// airport the pilot was cleared to.
    /// </summary>
    [Fact]
    public void OnCourseDeparture_FliesToTheClearedDestination_NotAnAmendedPlan()
    {
        AircraftState ac = MakeAircraft();
        ac.FlightPlan.Destination = "KSJC";
        ac.ClearedDestination = "KOAK";

        DepartureRouteResult? result = DepartureClearanceHandler.ResolveDepartureRoute(new OnCourseDeparture(), ac, null);

        Assert.NotNull(result);
        Assert.Equal("KOAK", Assert.Single(result.Targets).Name);
    }

    // -------------------------------------------------------------------------
    // TryDepartureClearance from HoldingShort
    // -------------------------------------------------------------------------

    [Fact]
    public void TryDepartureClearance_FromHoldingShort_LUAW_Succeeds()
    {
        AircraftState ac = Assigned(MakeAircraft(), DefaultRunway());
        HoldingShortPhase holding = MakeHoldingShort();
        ac.Phases!.Add(holding);
        ac.Phases.Start(MinCtx(ac));

        RunwayInfo rwy = DefaultRunway();
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.LineUpAndWait,
                new DefaultDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.True(result.Success);
        Assert.Contains("Line up and wait", result.Message!);
        Assert.NotNull(ac.Phases.AssignedRunway);
    }

    [Fact]
    public void TryDepartureClearance_FromHoldingShort_CTO_Succeeds()
    {
        AircraftState ac = Assigned(MakeAircraft(), DefaultRunway());
        HoldingShortPhase holding = MakeHoldingShort();
        ac.Phases!.Add(holding);
        ac.Phases.Start(MinCtx(ac));

        RunwayInfo rwy = DefaultRunway();
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new RunwayHeadingDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.True(result.Success);
        Assert.Contains("Cleared for takeoff", result.Message!);
        Assert.Contains("runway heading", result.Message!);
    }

    /// <summary>
    /// A hold-short target that names a runway the airport does not have (KOAK has 10L/28R and 10R/28L, no 28C) is a real
    /// miss, not the taxiway probe: the old warning is logged again, and the branch taken is the non-taxiway one — the
    /// hold short is satisfied and the clearance stored on the route, which this aircraft has none of.
    /// </summary>
    [Fact]
    public void TryDepartureClearance_RunwayDesignatorHoldShortThatMisses_LogsRunwayLookupFailure()
    {
        AircraftState ac = MakeAircraft();
        HoldingShortPhase holding = MakeHoldingShort(runway: "28C");
        ac.Phases!.Add(holding);
        ac.Phases.Start(MinCtx(ac));
        var capture = WarningLogCapture.Install();

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new RunwayHeadingDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.False(result.Success);
        Assert.Equal("No taxi route assigned", result.Message);

        // Two identical lines, as before the quiet lookup: this branch's lookup and TryDepartureClearance's
        // occupancy probe both resolve the hold-short target while the aircraft is still held short.
        var misses = capture.Warnings.Where(w => w.Contains("Runway lookup failed", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, misses.Count);
        Assert.All(misses, warning => Assert.Contains("runway '28C' not found at OAK", warning));
    }

    [Fact]
    public void TryDepartureClearance_FromHoldingShort_CTO_OmitsLuawPhase()
    {
        // Rolling takeoff: when CTO is issued at the hold-short, the inserted
        // tower phase sequence must not contain LinedUpAndWaitingPhase.
        AircraftState ac = Assigned(MakeAircraft(), DefaultRunway());
        HoldingShortPhase holding = MakeHoldingShort();
        ac.Phases!.Add(holding);
        ac.Phases.Start(MinCtx(ac));

        RunwayInfo rwy = DefaultRunway();
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new RunwayHeadingDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.True(result.Success);
        Assert.Contains(ac.Phases!.Phases, p => p is LineUpPhase);
        Assert.DoesNotContain(ac.Phases.Phases, p => p is LinedUpAndWaitingPhase);
        Assert.Contains(ac.Phases.Phases, p => p is TakeoffPhase);
        Assert.Contains(ac.Phases.Phases, p => p is InitialClimbPhase);
    }

    [Fact]
    public void TryDepartureClearance_FromHoldingShort_LUAW_RetainsLuawPhase()
    {
        // Regression guard: the LUAW command must still produce the full
        // [LineUp, LinedUpAndWaiting, Takeoff, InitialClimb] sequence.
        AircraftState ac = Assigned(MakeAircraft(), DefaultRunway());
        HoldingShortPhase holding = MakeHoldingShort();
        ac.Phases!.Add(holding);
        ac.Phases.Start(MinCtx(ac));

        RunwayInfo rwy = DefaultRunway();
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.LineUpAndWait,
                new DefaultDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.True(result.Success);
        Assert.Contains(ac.Phases!.Phases, p => p is LineUpPhase);
        Assert.Contains(ac.Phases.Phases, p => p is LinedUpAndWaitingPhase);
        Assert.Contains(ac.Phases.Phases, p => p is TakeoffPhase);

        LinedUpAndWaitingPhase luaw = ac.Phases.Phases.OfType<LinedUpAndWaitingPhase>().First();
        Assert.False(luaw.Requirements[0].IsSatisfied);
    }

    [Fact]
    public void TryDepartureClearance_FromHoldingShort_CTO_HeavyAircraft_RetainsLuawPhase()
    {
        // FAA 7110.65 §3-9-5.3: Super and Heavy aircraft are prohibited
        // from rolling takeoffs. Heavy aircraft receiving CTO at the
        // hold-short must still go through LinedUpAndWaitingPhase so the
        // wake-turbulence separation timer keys off the standing-start
        // power application. LUAW must be pre-satisfied so the aircraft
        // doesn't hang waiting for a second clearance.
        var ac = new AircraftState
        {
            Callsign = "HEAVY1",
            AircraftType = "B744", // isHeavy: true in AircraftProfiles.json
            Position = new LatLon(37.728, -122.218),
            TrueHeading = new TrueHeading(280),
            Altitude = 6,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK" },
            Phases = new PhaseList { AssignedRunway = DefaultRunway() },
        };

        HoldingShortPhase holding = MakeHoldingShort();
        ac.Phases.Add(holding);
        ac.Phases.Start(MinCtx(ac));

        RunwayInfo rwy = DefaultRunway();
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new RunwayHeadingDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.True(result.Success);
        Assert.Contains(ac.Phases!.Phases, p => p is LineUpPhase);
        Assert.Contains(ac.Phases.Phases, p => p is LinedUpAndWaitingPhase);
        Assert.Contains(ac.Phases.Phases, p => p is TakeoffPhase);

        LinedUpAndWaitingPhase luaw = ac.Phases.Phases.OfType<LinedUpAndWaitingPhase>().First();
        Assert.True(luaw.Requirements[0].IsSatisfied);
    }

    // -------------------------------------------------------------------------
    // TryDepartureClearance from Taxiing (pre-store)
    // -------------------------------------------------------------------------

    [Fact]
    public void TryDepartureClearance_FromTaxiing_StoresClearance()
    {
        AircraftState ac = Assigned(MakeAircraft(), DefaultRunway());
        var taxiPhase = new TaxiingPhase();
        ac.Phases!.Add(taxiPhase);
        ac.Phases.Start(MinCtx(ac));

        // Need a taxi route with a destination hold-short
        ac.Ground.AssignedTaxiRoute = new TaxiRoute
        {
            Segments = [],
            HoldShortPoints =
            [
                new HoldShortPoint
                {
                    NodeId = 10,
                    Reason = HoldShortReason.DestinationRunway,
                    TargetName = "30/12",
                },
            ],
        };

        RunwayInfo rwy = DefaultRunway();
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new DefaultDeparture(),
                5000,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.True(result.Success);
        Assert.NotNull(ac.Phases.DepartureClearance);
        Assert.Equal(ClearanceType.ClearedForTakeoff, ac.Phases.DepartureClearance!.Type);
        Assert.Equal(5000, ac.Phases.DepartureClearance.AssignedAltitude);
    }

    [Fact]
    public void TryDepartureClearance_FromTaxiing_RunwayMismatch_Rejects()
    {
        // Silent-failure case: if the controller assigned a runway via RWY but
        // the active taxi route still terminates at a different physical runway,
        // CTO from Taxiing used to silently overwrite AssignedRunway with the
        // route's destination — masking the controller's RWY directive.
        AircraftState ac = MakeAircraft();
        RunwayInfo rwy33 = Runway33();
        RunwayInfo rwy28R = Runway28R();
        ac.Phases!.AssignedRunway = rwy28R;
        var taxiPhase = new TaxiingPhase();
        ac.Phases.Add(taxiPhase);
        ac.Phases.Start(MinCtx(ac));

        ac.Ground.AssignedTaxiRoute = new TaxiRoute
        {
            Segments = [],
            HoldShortPoints =
            [
                new HoldShortPoint
                {
                    NodeId = 10,
                    Reason = HoldShortReason.DestinationRunway,
                    TargetName = "33/15",
                },
            ],
        };

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy33, rwy28R));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new DefaultDeparture(),
                5000,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.False(result.Success);
        Assert.Contains("33", result.Message!);
        Assert.Contains("28R", result.Message);
        Assert.Null(ac.Phases.DepartureClearance);
        // AssignedRunway should NOT have been silently overwritten.
        Assert.Equal("28R", ac.Phases.AssignedRunway?.Designator);
    }

    [Fact]
    public void TryDepartureClearance_FromTaxiing_AssignedRunwayEndDifferent_PreservesAssignment()
    {
        // Same physical runway, different end: aircraft assigned 28R but route
        // hold-short is named "10L/28R" (the same physical runway). This must
        // succeed and preserve the controller's explicit end (28R), not flip
        // back to the route name.
        AircraftState ac = MakeAircraft();
        RunwayInfo rwy28R = Runway28R();
        ac.Phases!.AssignedRunway = rwy28R;
        var taxiPhase = new TaxiingPhase();
        ac.Phases.Add(taxiPhase);
        ac.Phases.Start(MinCtx(ac));

        ac.Ground.AssignedTaxiRoute = new TaxiRoute
        {
            Segments = [],
            HoldShortPoints =
            [
                new HoldShortPoint
                {
                    NodeId = 10,
                    Reason = HoldShortReason.DestinationRunway,
                    TargetName = "10L/28R",
                },
            ],
        };

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy28R));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new DefaultDeparture(),
                5000,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.True(result.Success);
        Assert.Equal("28R", ac.Phases.AssignedRunway?.Designator);
    }

    [Fact]
    public void ApplyDepartureClearanceIfPending_CTO_OmitsLuawPhase()
    {
        // Rolling takeoff (taxi consumption path): when the aircraft has
        // stored a CTO clearance during taxi and the taxi phase consumes it
        // at the hold-short, the inserted tower phase sequence must not
        // contain LinedUpAndWaitingPhase.
        AircraftState ac = Assigned(MakeAircraft(), DefaultRunway());
        var taxiPhase = new TaxiingPhase();
        ac.Phases!.Add(taxiPhase);
        ac.Phases.Start(MinCtx(ac));

        ac.Phases.DepartureClearance = new DepartureClearanceInfo
        {
            Type = ClearanceType.ClearedForTakeoff,
            Departure = new RunwayHeadingDeparture(),
            AssignedAltitude = 5000,
        };

        TaxiingPhase.ApplyDepartureClearanceIfPending(MinCtx(ac));

        Assert.Null(ac.Phases.DepartureClearance);
        Assert.Contains(ac.Phases.Phases, p => p is LineUpPhase);
        Assert.DoesNotContain(ac.Phases.Phases, p => p is LinedUpAndWaitingPhase);
        Assert.Contains(ac.Phases.Phases, p => p is TakeoffPhase);
        Assert.Contains(ac.Phases.Phases, p => p is InitialClimbPhase);
    }

    [Fact]
    public void ApplyDepartureClearanceIfPending_LUAW_RetainsLuawPhase()
    {
        // Regression guard for the taxi consumption path.
        AircraftState ac = Assigned(MakeAircraft(), DefaultRunway());
        var taxiPhase = new TaxiingPhase();
        ac.Phases!.Add(taxiPhase);
        ac.Phases.Start(MinCtx(ac));

        ac.Phases.DepartureClearance = new DepartureClearanceInfo
        {
            Type = ClearanceType.LineUpAndWait,
            Departure = new DefaultDeparture(),
            AssignedAltitude = null,
        };

        TaxiingPhase.ApplyDepartureClearanceIfPending(MinCtx(ac));

        Assert.Null(ac.Phases.DepartureClearance);
        Assert.Contains(ac.Phases.Phases, p => p is LineUpPhase);
        Assert.Contains(ac.Phases.Phases, p => p is LinedUpAndWaitingPhase);
        Assert.Contains(ac.Phases.Phases, p => p is TakeoffPhase);

        LinedUpAndWaitingPhase luaw = ac.Phases.Phases.OfType<LinedUpAndWaitingPhase>().First();
        Assert.False(luaw.Requirements[0].IsSatisfied);
    }

    [Fact]
    public void TryDepartureClearance_FromTaxiing_NoRoute_Fails()
    {
        AircraftState ac = MakeAircraft();
        var taxiPhase = new TaxiingPhase();
        ac.Phases!.Add(taxiPhase);
        ac.Phases.Start(MinCtx(ac));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new DefaultDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.False(result.Success);
        Assert.Contains("No taxi route", result.Message!);
    }

    // -------------------------------------------------------------------------
    // TryDepartureClearance from LineUp (pre-satisfy)
    // -------------------------------------------------------------------------

    [Fact]
    public void TryDepartureClearance_FromLineUp_CTO_SatisfiesUpcomingLUAW()
    {
        AircraftState ac = MakeAircraft();
        RunwayInfo rwy = DefaultRunway();
        ac.Phases!.AssignedRunway = rwy;

        var lineUp = new LineUpPhase();
        var luaw = new LinedUpAndWaitingPhase();
        var takeoff = new TakeoffPhase();
        var climb = new InitialClimbPhase { Departure = new DefaultDeparture() };

        ac.Phases.Add(lineUp);
        ac.Phases.Add(luaw);
        ac.Phases.Add(takeoff);
        ac.Phases.Add(climb);
        ac.Phases.Start(MinCtx(ac));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new RunwayHeadingDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.True(result.Success);
        Assert.True(luaw.Requirements[0].IsSatisfied);
    }

    [Fact]
    public void TryDepartureClearance_FromLineUp_LUAW_Rejected()
    {
        AircraftState ac = MakeAircraft();
        var lineUp = new LineUpPhase();
        ac.Phases!.Add(lineUp);
        ac.Phases.Start(MinCtx(ac));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.LineUpAndWait,
                new DefaultDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.False(result.Success);
    }

    // -------------------------------------------------------------------------
    // TryDepartureClearance from HoldingInPosition (e.g. after WARPG)
    // -------------------------------------------------------------------------

    [Fact]
    public void TryDepartureClearance_FromHoldingInPosition_CTO_Succeeds()
    {
        AircraftState ac = MakeAircraft();
        RunwayInfo rwy = DefaultRunway();
        ac.Phases!.AssignedRunway = rwy;

        var holdPhase = new HoldingInPositionPhase();
        ac.Phases.Add(holdPhase);
        ac.Phases.Start(MinCtx(ac));

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new RunwayHeadingDeparture(),
                5000,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.True(result.Success);
        Assert.Contains("Cleared for takeoff", result.Message!);
        Assert.Contains("runway heading", result.Message!);
        Assert.Contains("climb and maintain 5,000", result.Message!);

        // Verify tower phases were installed. Rolling takeoff: LUAW phase is
        // omitted because CTO was in hand at lineup time — the aircraft rolls
        // through the pivot onto the runway and into the takeoff roll without
        // a holding stop.
        Assert.Contains(ac.Phases!.Phases, p => p is LineUpPhase);
        Assert.DoesNotContain(ac.Phases.Phases, p => p is LinedUpAndWaitingPhase);
        Assert.Contains(ac.Phases.Phases, p => p is TakeoffPhase);
        Assert.Contains(ac.Phases.Phases, p => p is InitialClimbPhase);
    }

    [Fact]
    public void TryDepartureClearance_FromHoldingInPosition_LUAW_Succeeds()
    {
        AircraftState ac = MakeAircraft();
        RunwayInfo rwy = DefaultRunway();
        ac.Phases!.AssignedRunway = rwy;

        var holdPhase = new HoldingInPositionPhase();
        ac.Phases.Add(holdPhase);
        ac.Phases.Start(MinCtx(ac));

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.LineUpAndWait,
                new DefaultDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.True(result.Success);
        Assert.Contains("Line up and wait", result.Message!);

        // Tower phases installed but LUAW NOT pre-satisfied
        LinedUpAndWaitingPhase luaw = ac.Phases!.Phases.OfType<LinedUpAndWaitingPhase>().First();
        Assert.False(luaw.Requirements[0].IsSatisfied);
    }

    [Fact]
    public void TryDepartureClearance_FromHoldingInPosition_LUAW_StartsLineUpWithLayout()
    {
        // Issue #315: LineUpFromPosition started the rebuilt phase list itself with a
        // layout-less PhaseContext, so LineUpPhase.OnStart faulted on ctx.GroundLayout
        // while the command still reported success — the aircraft accepted "line up and
        // wait" and never moved. Reachable from any HoldingInPosition, including a WARPG
        // onto the pavement (a WARPG onto a gate parks the aircraft instead).
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout("OAK");
        RunwayInfo? rwy = NavigationDatabase.Instance?.GetRunway("OAK", "30");
        if (layout is null || rwy is null)
        {
            return;
        }

        GroundNode holdShortNode = GroundNodeLookup.HoldShortBar(layout, "30", "W2");

        AircraftState ac = MakeAircraft();
        ac.Position = holdShortNode.Position;
        ac.TrueHeading = new TrueHeading(GeoMath.BearingTo(holdShortNode.Position, NearestCenterlinePoint(layout, holdShortNode.Position)));
        ac.Ground.Layout = layout;
        ac.Phases!.AssignedRunway = rwy;

        var holdPhase = new HoldingInPositionPhase();
        ac.Phases.Add(holdPhase);
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty, layout));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.LineUpAndWait,
                new DefaultDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared, groundLayout: layout),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.True(result.Success);

        LineUpPhase lineUp = Assert.IsType<LineUpPhase>(ac.Phases!.CurrentPhase);
        Assert.NotEqual(LineUpPhase.State.Faulted, lineUp.CurrentState);
    }

    /// <summary>Closest point on runway 30's centerline to <paramref name="from"/>, for aiming the aircraft at the runway.</summary>
    private static LatLon NearestCenterlinePoint(AirportGroundLayout layout, LatLon from)
    {
        GroundRunway? runway = layout.FindRunway("30");
        Assert.NotNull(runway);
        (double Lat, double Lon) nearest = runway.Coordinates.MinBy(c => GeoMath.DistanceNm(from, new LatLon(c.Lat, c.Lon)));
        return new LatLon(nearest.Lat, nearest.Lon);
    }

    [Fact]
    public void TryDepartureClearance_FromHoldingInPosition_NoRunway_Fails()
    {
        AircraftState ac = MakeAircraft();
        // No AssignedRunway set

        var holdPhase = new HoldingInPositionPhase();
        ac.Phases!.Add(holdPhase);
        ac.Phases.Start(MinCtx(ac));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new DefaultDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.False(result.Success);
        Assert.Contains("No runway assigned", result.Message!);
    }

    // -------------------------------------------------------------------------
    // Closed-traffic departure
    // -------------------------------------------------------------------------

    [Fact]
    public void TryDepartureClearance_ClosedTraffic_SetsPatternMode_NoInitialClimb()
    {
        AircraftState ac = Assigned(MakeAircraft(), DefaultRunway());
        HoldingShortPhase holding = MakeHoldingShort();
        ac.Phases!.Add(holding);
        ac.Phases.Start(MinCtx(ac));

        RunwayInfo rwy = DefaultRunway();
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy));

        var departure = new ClosedTrafficDeparture(PatternDirection.Left, null, null);
        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                departure,
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.True(result.Success);
        Assert.Equal(PatternDirection.Left, ac.Phases.TrafficDirection);

        // No InitialClimbPhase should be in the phase list
        Assert.DoesNotContain(ac.Phases.Phases, p => p is InitialClimbPhase);
    }

    // -------------------------------------------------------------------------
    // ResolveLegsToTargets
    // -------------------------------------------------------------------------

    [Fact]
    public void ResolveLegsToTargets_PI_Skipped()
    {
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithFixes(("FIXPI", 37.0, -122.0), ("FIXNORM", 37.5, -122.5)));

        CifpLeg[] legs =
        [
            new CifpLeg("FIXPI", CifpPathTerminator.PI, null, null, null, CifpFixRole.None, 1, null, null, null),
            new CifpLeg("FIXNORM", CifpPathTerminator.TF, null, null, null, CifpFixRole.None, 2, null, null, null),
        ];

        List<NavigationTarget> targets = DepartureClearanceHandler.ResolveLegsToTargets(legs);

        // PI leg should be skipped, only FIXNORM should appear
        Assert.Single(targets);
        Assert.Equal("FIXNORM", targets[0].Name);
    }

    [Fact]
    public void ResolveLegsToTargets_UnknownFix_Skipped()
    {
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithFixes(("KNOWN", 37.0, -122.0)));

        CifpLeg[] legs =
        [
            new CifpLeg("UNKNOWN", CifpPathTerminator.TF, null, null, null, CifpFixRole.None, 1, null, null, null),
            new CifpLeg("KNOWN", CifpPathTerminator.TF, null, null, null, CifpFixRole.None, 2, null, null, null),
        ];

        List<NavigationTarget> targets = DepartureClearanceHandler.ResolveLegsToTargets(legs);

        Assert.Single(targets);
        Assert.Equal("KNOWN", targets[0].Name);
    }

    [Fact]
    public void ResolveLegsToTargets_WithAltitudeConstraint_Preserved()
    {
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithFixes(("FIX1", 37.0, -122.0)));

        var alt = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 5000);
        CifpLeg[] legs = [new CifpLeg("FIX1", CifpPathTerminator.TF, null, alt, null, CifpFixRole.None, 1, null, null, null)];

        List<NavigationTarget> targets = DepartureClearanceHandler.ResolveLegsToTargets(legs);

        Assert.Single(targets);
        Assert.NotNull(targets[0].AltitudeRestriction);
        Assert.Equal(5000, targets[0].AltitudeRestriction!.Altitude1Ft);
    }

    [Fact]
    public void ResolveLegsToTargets_DuplicateAdjacentFix_Deduplicated()
    {
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithFixes(("FIX1", 37.0, -122.0)));

        CifpLeg[] legs =
        [
            new CifpLeg("FIX1", CifpPathTerminator.IF, null, null, null, CifpFixRole.None, 1, null, null, null),
            new CifpLeg("FIX1", CifpPathTerminator.TF, null, null, null, CifpFixRole.None, 2, null, null, null),
        ];

        List<NavigationTarget> targets = DepartureClearanceHandler.ResolveLegsToTargets(legs);

        Assert.Single(targets);
    }

    // -------------------------------------------------------------------------
    // BuildDepartureMessage
    // -------------------------------------------------------------------------

    [Fact]
    public void BuildDepartureMessage_CTO_WithAltitude()
    {
        CommandResult result = DepartureClearanceHandler.BuildDepartureMessage(
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new DefaultDeparture(),
                5000,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            "30"
        );

        Assert.True(result.Success);
        Assert.Contains("Cleared for takeoff runway 30", result.Message!);
        Assert.Contains("climb and maintain 5,000", result.Message!);
    }

    [Fact]
    public void BuildDepartureMessage_LUAW()
    {
        CommandResult result = DepartureClearanceHandler.BuildDepartureMessage(
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.LineUpAndWait,
                new DefaultDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            "30"
        );

        Assert.True(result.Success);
        Assert.Contains("Line up and wait", result.Message!);
    }

    // -------------------------------------------------------------------------
    // FormatDepartureInstructionSuffix
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(typeof(DefaultDeparture), "")]
    [InlineData(typeof(RunwayHeadingDeparture), ", fly runway heading")]
    [InlineData(typeof(OnCourseDeparture), ", on course")]
    public void FormatDepartureInstructionSuffix_MatchesExpected(Type depType, string expected)
    {
        var dep = (DepartureInstruction)Activator.CreateInstance(depType)!;
        Assert.Equal(expected, DepartureClearanceHandler.FormatDepartureInstructionSuffix(dep));
    }

    [Fact]
    public void FormatDepartureInstructionSuffix_StraightOut()
    {
        Assert.Equal(
            ", straight-out departure",
            DepartureClearanceHandler.FormatDepartureInstructionSuffix(new RunwayHeadingDeparture { StraightOut = true })
        );
    }

    [Fact]
    public void FormatDepartureInstructionSuffix_DirectFix()
    {
        var dep = new DirectFixDeparture("EDDYY", 37.0, -122.0, null);
        Assert.Equal(", direct EDDYY", DepartureClearanceHandler.FormatDepartureInstructionSuffix(dep));
    }

    [Fact]
    public void FormatDepartureInstructionSuffix_ClosedTraffic()
    {
        var dep = new ClosedTrafficDeparture(PatternDirection.Right, null, null);
        Assert.Contains("right traffic", DepartureClearanceHandler.FormatDepartureInstructionSuffix(dep));
    }

    // -------------------------------------------------------------------------
    // Cross-runway closed traffic
    // -------------------------------------------------------------------------

    private static RunwayInfo Runway28R() =>
        TestRunwayFactory.Make(designator: "28R", airportId: "OAK", heading: 280, elevationFt: 6, thresholdLat: 37.727, thresholdLon: -122.218);

    private static RunwayInfo Runway33() =>
        TestRunwayFactory.Make(designator: "33", airportId: "OAK", heading: 330, elevationFt: 6, thresholdLat: 37.725, thresholdLon: -122.220);

    private static RunwayInfo Runway28L() =>
        TestRunwayFactory.Make(designator: "28L", airportId: "OAK", heading: 280, elevationFt: 6, thresholdLat: 37.730, thresholdLon: -122.218);

    [Fact]
    public void CrossRunway_FromHoldShort33_CTO_MRT_28R_BuildsCircuitFor28R()
    {
        RunwayInfo rwy33 = Runway33();
        RunwayInfo rwy28R = Runway28R();
        AircraftState ac = Assigned(MakeAircraft(), Runway33());
        HoldingShortPhase holding = MakeHoldingShort("33/15");
        ac.Phases!.Add(holding);
        ac.Phases.Start(MinCtx(ac));

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy33, rwy28R));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new ClosedTrafficDeparture(PatternDirection.Right, "28R", null),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.True(result.Success);
        // AssignedRunway carries the pattern runway (28R) — the circuit/final/landing phases read it.
        Assert.Equal("28R", ac.Phases.AssignedRunway?.Designator);
        // PatternRunway is the pattern runway (28R)
        Assert.NotNull(ac.Phases.PatternRunway);
        Assert.Equal("28R", ac.Phases.PatternRunway!.Designator);
        // DepartureRunway carries the takeoff runway (33) — lineup/takeoff phases read it.
        Assert.Equal("33", ac.Phases.DepartureRunway?.Designator);
        // Pattern direction is set
        Assert.Equal(PatternDirection.Right, ac.Phases.TrafficDirection);
        // First circuit climbs out on the departure runway (33) then joins 28R:
        // Upwind on 33's geometry (~330° in this test), then a MidfieldCrossing join leg.
        UpwindPhase? upwind = ac.Phases.Phases.OfType<UpwindPhase>().FirstOrDefault();
        Assert.NotNull(upwind);
        Assert.NotNull(upwind!.Waypoints);
        Assert.True(
            Math.Abs(upwind.Waypoints!.UpwindHeading.Degrees - 330.0) < 5.0,
            $"First upwind should be on runway 33 (~330°) but was {upwind.Waypoints.UpwindHeading.Degrees:F0}°"
        );
        Assert.Contains(ac.Phases.Phases, p => p is MidfieldCrossingPhase);
    }

    [Fact]
    public void CrossRunway_FromHoldShort33_CTO_MLT_28L_BuildsCircuitFor28L()
    {
        RunwayInfo rwy33 = Runway33();
        RunwayInfo rwy28L = Runway28L();
        AircraftState ac = Assigned(MakeAircraft(), Runway33());
        HoldingShortPhase holding = MakeHoldingShort("33/15");
        ac.Phases!.Add(holding);
        ac.Phases.Start(MinCtx(ac));

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy33, rwy28L));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new ClosedTrafficDeparture(PatternDirection.Left, "28L", null),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.True(result.Success);
        Assert.Equal("28L", ac.Phases.PatternRunway!.Designator);
        Assert.Equal(PatternDirection.Left, ac.Phases.TrafficDirection);
    }

    [Fact]
    public void CrossRunway_NoRunwayId_UsesTakeoffRunway()
    {
        RunwayInfo rwy33 = Runway33();
        AircraftState ac = Assigned(MakeAircraft(), Runway33());
        HoldingShortPhase holding = MakeHoldingShort("33/15");
        ac.Phases!.Add(holding);
        ac.Phases.Start(MinCtx(ac));

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy33));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new ClosedTrafficDeparture(PatternDirection.Right, null, null),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.True(result.Success);
        // PatternRunway is set to the takeoff runway (fallback)
        Assert.Equal("33", ac.Phases.PatternRunway!.Designator);
        Assert.Null(new ClosedTrafficDeparture(PatternDirection.Right, null, null).RunwayId);
    }

    [Fact]
    public void CrossRunway_Message_IncludesPatternRunway()
    {
        var dep = new ClosedTrafficDeparture(PatternDirection.Right, "28R", null);
        string suffix = DepartureClearanceHandler.FormatDepartureInstructionSuffix(dep);
        Assert.Contains("right traffic", suffix);
        Assert.Contains("runway 28R", suffix);
    }

    [Fact]
    public void CrossRunway_Message_NoRunwayId_OmitsRunway()
    {
        var dep = new ClosedTrafficDeparture(PatternDirection.Left, null, null);
        string suffix = DepartureClearanceHandler.FormatDepartureInstructionSuffix(dep);
        Assert.Contains("left traffic", suffix);
        Assert.DoesNotContain("runway", suffix);
    }

    [Fact]
    public void CrossRunway_FromLUAW_CTO_MRT_28R_BuildsCircuitFor28R()
    {
        RunwayInfo rwy33 = Runway33();
        RunwayInfo rwy28R = Runway28R();
        AircraftState ac = Assigned(MakeAircraft(), rwy33);

        var luaw = new LinedUpAndWaitingPhase();
        ac.Phases!.Add(luaw);
        ac.Phases.Start(MinCtx(ac));

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy33, rwy28R));
        var cto = new ClearedForTakeoffCommand(new ClosedTrafficDeparture(PatternDirection.Right, "28R", null));

        CommandResult result = DepartureClearanceHandler.TryClearedForTakeoff(cto, ac, luaw, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Equal("28R", ac.Phases.PatternRunway!.Designator);
        Assert.Equal(PatternDirection.Right, ac.Phases.TrafficDirection);
        // No InitialClimbPhase for closed traffic
        Assert.DoesNotContain(ac.Phases.Phases, p => p is InitialClimbPhase { Status: PhaseStatus.Pending });
    }

    [Fact]
    public void CrossRunway_StoreDuringTaxi_PreResolvesPatternRunway()
    {
        RunwayInfo rwy33 = Runway33();
        RunwayInfo rwy28R = Runway28R();
        AircraftState ac = Assigned(MakeAircraft(), Runway33());
        ac.Ground.AssignedTaxiRoute = new TaxiRoute
        {
            Segments = [],
            HoldShortPoints =
            [
                new HoldShortPoint
                {
                    NodeId = 10,
                    Reason = HoldShortReason.DestinationRunway,
                    TargetName = "33/15",
                },
            ],
        };

        var taxiing = new TaxiingPhase();
        ac.Phases!.Add(taxiing);
        ac.Phases.Start(MinCtx(ac));

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy33, rwy28R));

        CommandResult result = DepartureClearanceHandler.StoreDepartureClearanceDuringTaxi(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new ClosedTrafficDeparture(PatternDirection.Right, "28R", null),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            )
        );

        Assert.True(result.Success);
        Assert.NotNull(ac.Phases.DepartureClearance);
        Assert.NotNull(ac.Phases.DepartureClearance!.PatternRunway);
        Assert.Equal("28R", ac.Phases.DepartureClearance.PatternRunway!.Designator);
    }

    [Fact]
    public void CrossRunway_DepartureMessage_UsesTakeoffRunway()
    {
        RunwayInfo rwy33 = Runway33();
        RunwayInfo rwy28R = Runway28R();
        AircraftState ac = Assigned(MakeAircraft(), Runway33());
        HoldingShortPhase holding = MakeHoldingShort("33/15");
        ac.Phases!.Add(holding);
        ac.Phases.Start(MinCtx(ac));

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy33, rwy28R));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new ClosedTrafficDeparture(PatternDirection.Right, "28R", null),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.True(result.Success);
        // Departure message references the takeoff runway (33), not the pattern runway (28R)
        Assert.Contains("runway 33", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CrossRunway_CLAND_ClearsForPatternRunway()
    {
        RunwayInfo rwy33 = Runway33();
        RunwayInfo rwy28R = Runway28R();
        AircraftState ac = Assigned(MakeAircraft(), rwy33);

        var luaw = new LinedUpAndWaitingPhase();
        ac.Phases!.Add(luaw);
        ac.Phases.Start(MinCtx(ac));

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy33, rwy28R));
        var cto = new ClearedForTakeoffCommand(new ClosedTrafficDeparture(PatternDirection.Right, "28R", null));

        CommandResult ctoResult = DepartureClearanceHandler.TryClearedForTakeoff(cto, ac, luaw, TestDispatch.Context(Random.Shared));
        Assert.True(ctoResult.Success);

        // Simulate the aircraft becoming airborne — CLAND requires airborne state
        // (TryClearedToLand rejects on-ground aircraft).
        ac.IsOnGround = false;
        ac.Altitude = 1500;

        // Issue CLAND — should clear for the pattern runway (28R), not the takeoff runway (33)
        CommandResult clandResult = PatternCommandHandler.TryClearedToLand(new ClearedToLandCommand(), ac, TestDispatch.Context(Random.Shared));
        Assert.True(clandResult.Success);
        Assert.Equal("28R", ac.Phases.ClearedRunwayId);
        Assert.Contains("Runway 28R", clandResult.Message);
    }

    // -------------------------------------------------------------------------
    // Regression guards for invalidated prior-session claims (review §7 "Closed")
    // -------------------------------------------------------------------------

    [Fact]
    public void TryDepartureClearance_FromInitialClimb_LUAW_Fails()
    {
        // Locks in: LUAW IS phase-gated. The plan claim "LUAW could fire mid-air"
        // was wrong — TryDepartureClearance only accepts HoldingShort/Taxi/LineUp/
        // HoldingInPosition. Per 7110.65 §3-9-4, LUAW positions for imminent
        // departure and presupposes a hold-short.
        AircraftState ac = MakeAircraft();
        ac.Altitude = 3000;
        ac.IsOnGround = false;
        var initialClimb = new InitialClimbPhase();
        ac.Phases!.Add(initialClimb);
        ac.Phases.Start(MinCtx(ac));

        CommandResult result = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.LineUpAndWait,
                new DefaultDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            Logger
        );

        Assert.False(result.Success);
        Assert.Contains("requires aircraft to be taxiing or holding short", result.Message!);
    }

    [Fact]
    public void TryCancelTakeoff_DuringTakeoffPhase_GroundRoll_InstallsRejectedTakeoff()
    {
        // CTOC mid-roll below V1 routes through the rejected-takeoff machinery (issue #410):
        // the phase list survives, RejectedTakeoffPhase brakes the roll on the centerline, and
        // a HoldingInPositionPhase terminal follows — not the old "clear everything to null".
        AircraftState ac = MakeAircraft();
        ac.IsOnGround = true;
        ac.IndicatedAirspeed = 80; // mid-roll, well below V1
        var takeoff = new TakeoffPhase();
        ac.Phases!.Add(takeoff);
        ac.Phases.Start(MinCtx(ac));

        CommandResult result = DepartureClearanceHandler.TryCancelTakeoff(ac, takeoff, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Contains("Abort takeoff", result.Message!);
        Assert.NotNull(ac.Phases);
        Assert.IsType<RejectedTakeoffPhase>(ac.Phases.CurrentPhase);
        Assert.Null(ac.Targets.AssignedAltitude);
    }

    [Fact]
    public void TryCancelTakeoff_PastV1_RejectsAbort()
    {
        // Past V1 (≈ Vr - 5 kts) the aircraft is committed to takeoff —
        // stopping on remaining runway is no longer guaranteed. CTOC should
        // reject and the takeoff roll continues.
        AircraftState ac = MakeAircraft();
        ac.IsOnGround = true;
        AircraftCategory cat = AircraftCategorization.Categorize(ac.AircraftType);
        double v1 = AircraftPerformance.DecisionSpeed(ac.AircraftType, cat);
        ac.IndicatedAirspeed = v1 + 5; // past V1
        var takeoff = new TakeoffPhase();
        ac.Phases!.Add(takeoff);
        ac.Phases.Start(MinCtx(ac));

        CommandResult result = DepartureClearanceHandler.TryCancelTakeoff(ac, takeoff, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Contains("past V1", result.Message!);
        // Phases preserved — takeoff continues.
        Assert.NotNull(ac.Phases);
    }

    // -------------------------------------------------------------------------
    // CTOC during TaxiingPhase (controller cancels stored CTO mid-taxi)
    // -------------------------------------------------------------------------

    private static AircraftState MakeTaxiingAircraftWithRoute(IEnumerable<HoldShortPoint> holdShorts)
    {
        AircraftState ac = MakeAircraft();
        ac.Ground.AssignedTaxiRoute = new TaxiRoute { Segments = [], HoldShortPoints = [.. holdShorts] };
        var taxiing = new TaxiingPhase();
        ac.Phases!.Add(taxiing);
        ac.Phases.Start(MinCtx(ac));
        return ac;
    }

    [Fact]
    public void TryCancelTakeoff_DuringTaxi_WithStoredCto_RevokesAndRestoresHoldShort()
    {
        RunwayInfo rwy33 = Runway33();
        RunwayInfo rwy28R = Runway28R();
        var destHs = new HoldShortPoint
        {
            NodeId = 10,
            Reason = HoldShortReason.DestinationRunway,
            TargetName = "33/15",
        };
        AircraftState ac = Assigned(MakeTaxiingAircraftWithRoute([destHs]), Runway33());
        var taxiing = (TaxiingPhase)ac.Phases!.CurrentPhase!;

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy33, rwy28R));

        CommandResult storeResult = DepartureClearanceHandler.StoreDepartureClearanceDuringTaxi(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new FlyHeadingDeparture(new MagneticHeading(80), null),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            )
        );
        Assert.True(storeResult.Success);
        Assert.True(destHs.IsCleared, "precondition: store should have pre-cleared the destination hold-short");
        Assert.NotNull(ac.Phases.DepartureClearance);

        CommandResult result = DepartureClearanceHandler.TryCancelTakeoff(ac, taxiing, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success, $"expected success, got: {result.Message}");
        Assert.Equal("Cancel takeoff clearance (hold short, Runway 33)", result.Message);
        Assert.Null(ac.Phases.DepartureClearance);
        Assert.False(destHs.IsCleared, "destination hold-short should be reinstated after CTOC");
    }

    [Fact]
    public void TryCancelTakeoff_DuringTaxi_PreservesIndependentlyClearedCrossings()
    {
        RunwayInfo rwy33 = Runway33();
        RunwayInfo rwy28R = Runway28R();
        var destHs = new HoldShortPoint
        {
            NodeId = 10,
            Reason = HoldShortReason.DestinationRunway,
            TargetName = "28R",
        };
        var crossingHs = new HoldShortPoint
        {
            NodeId = 11,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = "10L/28R",
            IsCleared = true,
        };
        AircraftState ac = Assigned(MakeTaxiingAircraftWithRoute([destHs, crossingHs]), Runway28R());
        var taxiing = (TaxiingPhase)ac.Phases!.CurrentPhase!;

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy33, rwy28R));

        DepartureClearanceHandler.StoreDepartureClearanceDuringTaxi(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new FlyHeadingDeparture(new MagneticHeading(80), null),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            )
        );

        CommandResult result = DepartureClearanceHandler.TryCancelTakeoff(ac, taxiing, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.False(destHs.IsCleared, "store flipped destination hold-short — CTOC must revert it");
        Assert.True(crossingHs.IsCleared, "crossing was already cleared (LV/RC/CROSS) before CTO — CTOC must NOT touch it");
    }

    [Fact]
    public void TryCancelTakeoff_DuringTaxi_WithStoredLuaw_Rejects()
    {
        RunwayInfo rwy33 = Runway33();
        RunwayInfo rwy28R = Runway28R();
        var destHs = new HoldShortPoint
        {
            NodeId = 10,
            Reason = HoldShortReason.DestinationRunway,
            TargetName = "33/15",
        };
        AircraftState ac = Assigned(MakeTaxiingAircraftWithRoute([destHs]), Runway33());
        var taxiing = (TaxiingPhase)ac.Phases!.CurrentPhase!;

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy33, rwy28R));

        DepartureClearanceHandler.StoreDepartureClearanceDuringTaxi(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.LineUpAndWait,
                new DefaultDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            )
        );

        CommandResult result = DepartureClearanceHandler.TryCancelTakeoff(ac, taxiing, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Contains("No takeoff clearance to cancel", result.Message!);
        Assert.NotNull(ac.Phases.DepartureClearance);
        Assert.True(destHs.IsCleared, "LUAW remains in force; hold-short stays cleared");
    }

    [Fact]
    public void TryCancelTakeoff_DuringTaxi_NoStoredClearance_Rejects()
    {
        AircraftState ac = MakeTaxiingAircraftWithRoute([]);
        var taxiing = (TaxiingPhase)ac.Phases!.CurrentPhase!;

        CommandResult result = DepartureClearanceHandler.TryCancelTakeoff(ac, taxiing, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Contains("No takeoff clearance to cancel", result.Message!);
    }

    [Fact]
    public void RefreshStoredDepartureClearance_AfterRouteAmend_UpdatesRvHeading()
    {
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }

        var destHs = new HoldShortPoint
        {
            NodeId = 10,
            Reason = HoldShortReason.DestinationRunway,
            TargetName = "28R",
        };
        AircraftState ac = Assigned(MakeTaxiingAircraftWithRoute([destHs]), TestVnasData.NavigationDb.GetRunway("OAK", "28R")!);
        ac.FlightPlan.Departure = "KOAK";
        ac.FlightPlan.Route = "NIMI5 OAK SAC MOD";
        ac.FlightPlan.FlightRules = "IFR";

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb);

        DepartureClearanceHandler.StoreDepartureClearanceDuringTaxi(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new DefaultDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            )
        );
        Assert.Equal(315.0, ac.Phases!.DepartureClearance!.SidDepartureHeadingMagnetic);

        ac.FlightPlan.Route = "OAK6 OAK SYRAH";
        DepartureClearanceHandler.RefreshStoredDepartureClearance(ac);

        Assert.Equal(278.2, ac.Phases.DepartureClearance!.SidDepartureHeadingMagnetic);
    }

    [Theory]
    [InlineData("NIMI6 OAK SAC MOD", 315.0)]
    [InlineData("OAK6 OAK SYRAH", 278.2)]
    public void StoreDepartureClearanceDuringTaxi_RvSid_StoresPublishedHeadingBeforeRouteResolve(string route, double expectedHeadingMag)
    {
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }

        var destHs = new HoldShortPoint
        {
            NodeId = 10,
            Reason = HoldShortReason.DestinationRunway,
            TargetName = "28R",
        };
        AircraftState ac = Assigned(MakeTaxiingAircraftWithRoute([destHs]), TestVnasData.NavigationDb.GetRunway("OAK", "28R")!);
        ac.FlightPlan.Departure = "KOAK";
        ac.FlightPlan.Route = route;
        ac.FlightPlan.FlightRules = "IFR";

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb);

        CommandResult result = DepartureClearanceHandler.StoreDepartureClearanceDuringTaxi(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new DefaultDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            )
        );

        Assert.True(result.Success, result.Message);
        Assert.Equal("28R", ac.Phases!.AssignedRunway?.Designator);
        Assert.NotNull(ac.Phases.DepartureClearance);
        Assert.Equal(expectedHeadingMag, ac.Phases.DepartureClearance!.SidDepartureHeadingMagnetic);
    }

    [Fact]
    public void RollingCtoDuringTaxi_TypedLegSid_InitialClimbKeepsRunwayTransitionLegs()
    {
        // Regression for GitHub issue #289. COAST9 off OAK 28L (CIFP runway transition RW28B) has
        // coded runway-transition legs: VD -> VM -> CF SEGUL. When the takeoff clearance is issued
        // while the aircraft is still taxiing (a rolling CTO), the route is resolved with the runway
        // known, but DepartureClearanceInfo did not carry the typed ProcedureLegs, so
        // TaxiingPhase.ApplyDepartureClearanceIfPending built the InitialClimb without them. The
        // aircraft then flew the flat route direct to the CF fix (a sharp turn off runway heading)
        // instead of runway heading + vectors. The InitialClimb must keep the VD/VM/CF legs.
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }

        var destHs = new HoldShortPoint
        {
            NodeId = 10,
            Reason = HoldShortReason.DestinationRunway,
            TargetName = "28L",
        };
        AircraftState ac = Assigned(MakeTaxiingAircraftWithRoute([destHs]), TestVnasData.NavigationDb.GetRunway("OAK", "28L")!);
        ac.FlightPlan.Departure = "KOAK";
        ac.FlightPlan.Route = "COAST9 SXC";
        ac.FlightPlan.FlightRules = "IFR";

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb);

        // CTO while taxiing -> stores the clearance (runway 28L resolved from the hold-short).
        CommandResult store = DepartureClearanceHandler.StoreDepartureClearanceDuringTaxi(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new DefaultDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            )
        );
        Assert.True(store.Success, store.Message);
        Assert.Equal("28L", ac.Phases!.AssignedRunway?.Designator);

        // Taxi completes -> TaxiingPhase consumes the stored clearance and builds the tower chain.
        TaxiingPhase.ApplyDepartureClearanceIfPending(MinCtx(ac));

        InitialClimbPhase? climb = ac.Phases.Phases.OfType<InitialClimbPhase>().FirstOrDefault();
        Assert.NotNull(climb);
        Assert.NotNull(climb!.DepartureProcedureLegs);
        List<ProcedureLeg> legs = climb.DepartureProcedureLegs!;
        Assert.Equal(3, legs.Count);
        Assert.Equal(ProcedureLegType.HeadingToDistance, legs[0].Type);
        Assert.Equal(ProcedureLegType.HeadingToManual, legs[1].Type);
        Assert.Equal(ProcedureLegType.CourseToFix, legs[2].Type);
        Assert.Equal("SEGUL", legs[2].FixName);
    }

    [Fact]
    public void StoreDepartureClearanceDuringTaxi_RecordsOnlyHoldShortsItPreCleared()
    {
        RunwayInfo rwy33 = Runway33();
        RunwayInfo rwy28R = Runway28R();
        var destHs = new HoldShortPoint
        {
            NodeId = 10,
            Reason = HoldShortReason.DestinationRunway,
            TargetName = "28R",
        };
        var crossingClearedAlready = new HoldShortPoint
        {
            NodeId = 11,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = "10L/28R",
            IsCleared = true,
        };
        var crossingFresh = new HoldShortPoint
        {
            NodeId = 12,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = "10L/28R",
        };
        AircraftState ac = Assigned(MakeTaxiingAircraftWithRoute([destHs, crossingClearedAlready, crossingFresh]), Runway28R());

        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy33, rwy28R));

        DepartureClearanceHandler.StoreDepartureClearanceDuringTaxi(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new FlyHeadingDeparture(new MagneticHeading(80), null),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            )
        );

        IReadOnlyList<int>? tracked = ac.Phases!.DepartureClearance!.PreClearedHoldShortNodeIds;
        Assert.NotNull(tracked);
        Assert.Equal([10, 12], [.. tracked!.OrderBy(id => id)]);
    }

    // -------------------------------------------------------------------------
    // CTOC during LineUpPhase (controller cancels CTO while aircraft is taxiing
    // into position on the runway, before takeoff roll begins)
    // -------------------------------------------------------------------------

    [Fact]
    public void TryCancelTakeoff_DuringLineUp_NonRolling_UnsatisfiesUpcomingLuaw()
    {
        // CTO at hold-short with non-rolling aircraft (heavy/super) inserts:
        //   [LineUpPhase, LinedUpAndWaitingPhase (CTO pre-satisfied), TakeoffPhase, ...]
        // CTOC mid-line-up must reach forward to the pending LUAW and unsatisfy
        // its CTO requirement so the aircraft holds on the runway when the
        // line-up completes, instead of rolling.
        AircraftState ac = MakeAircraft();
        var lineup = new LineUpPhase { Status = PhaseStatus.Active };
        var luaw = new LinedUpAndWaitingPhase { Departure = new RunwayHeadingDeparture(), AssignedAltitude = 5000 };
        // Pre-satisfy the LUAW's CTO requirement, mirroring InsertTowerPhasesAfterCurrent.
        luaw.SatisfyClearance(ClearanceType.ClearedForTakeoff);
        ac.Phases!.Add(lineup);
        ac.Phases.Add(luaw);
        ac.Phases.Add(new TakeoffPhase());

        CommandResult result = DepartureClearanceHandler.TryCancelTakeoff(ac, lineup, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success, $"expected success, got: {result.Message}");
        Assert.Equal("Cancel takeoff clearance (hold in position)", result.Message);
        Assert.False(luaw.Requirements.First(r => r.Type == ClearanceType.ClearedForTakeoff).IsSatisfied);
        Assert.Null(luaw.Departure);
        Assert.Null(luaw.AssignedAltitude);
        // Hold position immediately rather than completing the line-up (7110.65 §3-9-11).
        Assert.True(lineup.HoldPosition, "CTOC must set HoldPosition so the aircraft stops where it is");
    }

    [Fact]
    public void TryCancelTakeoff_DuringLineUp_Rolling_FlipsRollingModeAndInsertsLuaw()
    {
        // Rolling-CTO insertion shape:
        //   [LineUpPhase (RollingMode=true), TakeoffPhase, ...]
        // CTOC must (1) revert RollingMode so the rollout brakes to a stop,
        // (2) insert a fresh unsatisfied LinedUpAndWaitingPhase between
        // LineUpPhase and TakeoffPhase so the aircraft holds when line-up ends.
        AircraftState ac = MakeAircraft();
        var lineup = new LineUpPhase { Status = PhaseStatus.Active, RollingMode = true };
        var takeoff = new TakeoffPhase();
        ac.Phases!.Add(lineup);
        ac.Phases.Add(takeoff);

        CommandResult result = DepartureClearanceHandler.TryCancelTakeoff(ac, lineup, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success, $"expected success, got: {result.Message}");
        Assert.Equal("Cancel takeoff clearance (hold in position)", result.Message);
        Assert.False(lineup.RollingMode, "rolling must be reverted so rollout brakes to stop");

        // A fresh LUAW must sit between LineUpPhase and TakeoffPhase
        int lineupIdx = ac.Phases.Phases.IndexOf(lineup);
        int takeoffIdx = ac.Phases.Phases.IndexOf(takeoff);
        Assert.Equal(lineupIdx + 2, takeoffIdx);
        var inserted = ac.Phases.Phases[lineupIdx + 1] as LinedUpAndWaitingPhase;
        Assert.NotNull(inserted);
        Assert.False(
            inserted!.Requirements.First(r => r.Type == ClearanceType.ClearedForTakeoff).IsSatisfied,
            "inserted LUAW must NOT have CTO pre-satisfied"
        );
        // Hold position immediately rather than rolling onto the centerline (7110.65 §3-9-11).
        Assert.True(lineup.HoldPosition, "CTOC must set HoldPosition so the aircraft stops where it is");
    }

    [Fact]
    public void TryCancelTakeoff_DuringLineUp_ThenReclear_ClearsHoldPosition()
    {
        // CTOC sets HoldPosition; a fresh CTO must lift it so the aircraft resumes
        // the line-up and departs.
        AircraftState ac = Assigned(MakeAircraft(), DefaultRunway());
        var lineup = new LineUpPhase { Status = PhaseStatus.Active, RollingMode = true };
        ac.Phases!.Add(lineup);
        ac.Phases.Add(new TakeoffPhase());

        CommandResult cancel = DepartureClearanceHandler.TryCancelTakeoff(ac, lineup, TestDispatch.Context(Random.Shared));
        Assert.True(cancel.Success);
        Assert.True(lineup.HoldPosition);

        CommandResult recleared = DepartureClearanceHandler.SatisfyUpcomingTakeoffClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new DefaultDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            Logger,
            ActiveRunways.Empty
        );

        Assert.True(recleared.Success, $"re-clear rejected: {recleared.Message}");
        Assert.False(lineup.HoldPosition, "re-clearing for takeoff must lift the CTOC hold-position");
    }

    [Fact]
    public void TryCancelTakeoff_DuringLineUp_Rolling_HelicopterTakeoffNext()
    {
        // Same as the previous test, but the next phase is HelicopterTakeoffPhase
        // (rolling helicopter). The LUAW must still be inserted before it.
        AircraftState ac = MakeAircraft();
        var lineup = new LineUpPhase { Status = PhaseStatus.Active, RollingMode = true };
        var heliTakeoff = new HelicopterTakeoffPhase();
        ac.Phases!.Add(lineup);
        ac.Phases.Add(heliTakeoff);

        CommandResult result = DepartureClearanceHandler.TryCancelTakeoff(ac, lineup, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.False(lineup.RollingMode);
        int lineupIdx = ac.Phases.Phases.IndexOf(lineup);
        int heliIdx = ac.Phases.Phases.IndexOf(heliTakeoff);
        Assert.Equal(lineupIdx + 2, heliIdx);
        Assert.IsType<LinedUpAndWaitingPhase>(ac.Phases.Phases[lineupIdx + 1]);
    }
}
