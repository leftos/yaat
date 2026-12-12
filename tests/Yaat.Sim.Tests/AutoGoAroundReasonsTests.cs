using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.ControllerAi;
using static Yaat.Sim.Tests.Helpers.FollowTestHelpers;

namespace Yaat.Sim.Tests;

/// <summary>
/// The room's "Automatic go-arounds" setting (<see cref="AutoGoAroundReasons"/>): each automatic go-around answers to one reason,
/// fires as before with it on, and with it off the aircraft keeps flying what it was flying. Runway occupied gates the
/// occupied-runway go-around and a late base break-off for the lead's runway occupancy; traffic spacing the spacing break-offs
/// on final and on base and a lost sight of the traffic to follow; approach quality the unstable approach, too high at the MAP,
/// not aligned, and a lost sight of the field. The no-landing-clearance go-around is never gated, and a simulated tower obeys
/// the setting.
/// </summary>
public class AutoGoAroundReasonsTests(ITestOutputHelper output)
{
    private const AutoGoAroundReasons All = AutoGoAroundReasonsExtensions.All;
    private const AutoGoAroundReasons NoRunwayOccupied = AutoGoAroundReasons.TrafficSpacing | AutoGoAroundReasons.ApproachQuality;
    private const AutoGoAroundReasons NoTrafficSpacing = AutoGoAroundReasons.RunwayOccupied | AutoGoAroundReasons.ApproachQuality;
    private const AutoGoAroundReasons NoApproachQuality = AutoGoAroundReasons.RunwayOccupied | AutoGoAroundReasons.TrafficSpacing;

    private const string Leader = "LEAD1";
    private const string Follower = "FOLL1";

    // ─── 1. Occupied runway (OccupiedRunwayGoAround) ───

    /// <summary>OAK 28R, real navdata, and the OAK ground layout the occupied-runway check reads.</summary>
    private static RunwayInfo OccupiedRunway => Oak("28R");

    private static AirportGroundLayout OakLayout => Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout("OAK"));

    /// <summary>A B738 0.6 nm out at 150 ft AGL on the OAK 28R final, cleared to land, and a B738 lined up 300 ft down it.</summary>
    private static (AircraftState Arrival, AircraftState Occupant) OccupiedRunwayPair()
    {
        RunwayInfo rwy = OccupiedRunway;
        var threshold = new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude);
        var arrival = new AircraftState
        {
            Callsign = "ARR1",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(threshold, rwy.TrueHeading.ToReciprocal(), 0.6),
            TrueHeading = rwy.TrueHeading,
            TrueTrack = rwy.TrueHeading,
            Altitude = rwy.ElevationFt + 150,
            IndicatedAirspeed = 130,
            VerticalSpeed = -600,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan { Departure = "KTEST", Destination = "KTEST" },
            Phases = new PhaseList { AssignedRunway = rwy, LandingClearance = ClearanceType.ClearedToLand },
        };
        arrival.Phases.Add(new FinalApproachPhase { SkipInterceptCheck = true });

        var occupant = new AircraftState
        {
            Callsign = "OCC1",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(threshold, rwy.TrueHeading, 300 / GeoMath.FeetPerNm),
            TrueHeading = rwy.TrueHeading,
            TrueTrack = rwy.TrueHeading,
            Altitude = rwy.ElevationFt,
            IsOnGround = true,
            Phases = new PhaseList { AssignedRunway = rwy },
        };
        occupant.Phases.Add(new LinedUpAndWaitingPhase());
        occupant.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        return (arrival, occupant);
    }

    private static PhaseContext OccupiedRunwayCtx(AircraftState arrival, AircraftState occupant, AutoGoAroundReasons reasons) =>
        new()
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = arrival,
            Targets = arrival.Targets,
            Category = AircraftCategorization.Categorize(arrival.AircraftType),
            DeltaSeconds = 1.0,
            Runway = OccupiedRunway,
            FieldElevation = OccupiedRunway.ElevationFt,
            GroundLayout = OakLayout,
            Logger = NullLogger.Instance,
            AutoClearedToLand = true,
            AutoGoArounds = reasons,
            ListAircraft = () => [arrival, occupant],
        };

    [Fact]
    public void RunwayOccupied_On_OccupiedRunway_GoesAround()
    {
        (AircraftState arrival, AircraftState occupant) = OccupiedRunwayPair();
        PhaseContext ctx = OccupiedRunwayCtx(arrival, occupant, All);
        arrival.Phases!.Start(ctx);

        arrival.Phases.CurrentPhase!.OnTick(ctx);

        Assert.IsType<GoAroundPhase>(arrival.Phases.CurrentPhase);
        Assert.Contains(arrival.PendingWarnings, w => w.Contains("going around, traffic on the runway", StringComparison.Ordinal));
    }

    [Fact]
    public void RunwayOccupied_Off_OccupiedRunway_KeepsItsFinalAndClearance()
    {
        (AircraftState arrival, AircraftState occupant) = OccupiedRunwayPair();
        PhaseContext ctx = OccupiedRunwayCtx(arrival, occupant, NoRunwayOccupied);
        arrival.Phases!.Start(ctx);

        arrival.Phases.CurrentPhase!.OnTick(ctx);

        Assert.IsType<FinalApproachPhase>(arrival.Phases.CurrentPhase);
        Assert.Equal(ClearanceType.ClearedToLand, arrival.Phases.LandingClearance);
        Assert.DoesNotContain(arrival.PendingWarnings, w => w.Contains("going around", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void RunwayOccupied_TurnedBackOnWhileTheRunwayIsStillOccupied_GoesAround()
    {
        (AircraftState arrival, AircraftState occupant) = OccupiedRunwayPair();
        PhaseContext off = OccupiedRunwayCtx(arrival, occupant, NoRunwayOccupied);
        arrival.Phases!.Start(off);
        arrival.Phases.CurrentPhase!.OnTick(off);
        Assert.IsType<FinalApproachPhase>(arrival.Phases.CurrentPhase);

        PhaseContext on = OccupiedRunwayCtx(arrival, occupant, All);
        arrival.Phases.CurrentPhase!.OnTick(on);

        Assert.IsType<GoAroundPhase>(arrival.Phases.CurrentPhase);
    }

    // ─── 2-4. Spacing break-offs (real OAK 28R, two C172s right traffic) ───

    private SimulationEngine BuildOakEngine(AutoGoAroundReasons reasons)
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder
            .CreateForTest(output)
            .EnableCategory("BasePhase", LogLevel.Debug)
            .EnableCategory("BaseFollowSpacing", LogLevel.Debug)
            .EnableCategory("FinalApproachPhase", LogLevel.Debug)
            .InitializeSimLog();

        var engine = new SimulationEngine(
            RecordingGroundData.Evergreen("the automatic go-around gates on today's airport"),
            PushPlanStore.CreateShipped()
        )
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "auto-go-arounds",
                ScenarioName = "auto-go-arounds",
                RngSeed = 1,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
                ToweredAirports = ToweredAirports.FromIds(["OAK"]),
                AutoGoArounds = reasons,
            },
        };
        return engine;
    }

    private static AircraftState MakeVfr(string callsign, LatLon position, TrueHeading heading, double altitude, double iasKt) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "C172",
            Position = position,
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = altitude,
            IndicatedAirspeed = iasKt,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KOAK",
                Destination = "KOAK",
                FlightRules = "VFR",
                Altitude = PlannedAltitude.Vfr(2000),
                CruiseSpeed = 110,
            },
        };

    private static void PutOnCircuit(AircraftState ac, RunwayInfo rwy, PatternEntryLeg leg)
    {
        List<Phase> circuit = PatternBuilder.BuildCircuit(
            new PatternCircuitRequest
            {
                Runway = rwy,
                Category = AircraftCategory.Piston,
                AircraftType = ac.AircraftType,
                WindSpeedKt = 0,
                Direction = PatternDirection.Right,
                EntryLeg = leg,
                TouchAndGo = false,
                FinalDistanceNm = null,
                PatternSizeNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = NavigationDatabase.Instance.GetRunways(rwy.AirportId),
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        ac.Phases = new PhaseList
        {
            AssignedRunway = rwy,
            TrafficDirection = PatternDirection.Right,
            LandingClearance = ClearanceType.ClearedToLand,
            ClearedRunwayId = rwy.Designator,
        };
        foreach (Phase phase in circuit)
        {
            ac.Phases.Add(phase);
        }

        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
    }

    private static double ApproachSpeedKt => AircraftPerformance.ApproachSpeed("C172", AircraftCategory.Piston);

    /// <summary>A C172 established on the 28R final <paramref name="alongNm"/> out, on the glidepath.</summary>
    private static AircraftState AddOnFinal(SimulationEngine engine, string callsign, double alongNm, double iasKt)
    {
        RunwayInfo rwy = Oak("28R");
        AircraftState ac = MakeVfr(callsign, OffFinal(rwy, alongNm, 0.0), rwy.TrueHeading, rwy.ElevationFt + (318.0 * alongNm), iasKt);
        engine.World.AddAircraft(ac);
        PutOnCircuit(ac, rwy, PatternEntryLeg.Final);
        Assert.IsType<FinalApproachPhase>(ac.Phases!.CurrentPhase);
        return ac;
    }

    /// <summary>
    /// The follower on the right base to 28R, <paramref name="alongNm"/> out and <paramref name="crossNm"/> right, following the lead.
    /// </summary>
    private static AircraftState AddBaseFollower(SimulationEngine engine, double alongNm, double crossNm)
    {
        RunwayInfo rwy = Oak("28R");
        double baseSpeed = AircraftPerformance.BaseSpeed("C172", AircraftCategory.Piston);
        AircraftState follower = MakeVfr(Follower, OffFinal(rwy, alongNm, crossNm), rwy.TrueHeading - 90.0, 1000, baseSpeed);
        engine.World.AddAircraft(follower);
        PutOnCircuit(follower, rwy, PatternEntryLeg.Base);
        Follow(follower);
        Assert.IsType<BasePhase>(follower.Phases!.CurrentPhase);
        return follower;
    }

    private static void Follow(AircraftState follower)
    {
        follower.Approach.FollowingCallsign = Leader;
        follower.Approach.HasReportedTrafficInSight = true;
    }

    /// <summary>
    /// A follower on final 0.5 nm behind a lead slowed to 40 kt: a structural overtake inside the break-off gap, closing
    /// (<see cref="AirborneFollowHelper.ShouldBreakOffFollowForSpacing"/>). One tick.
    /// </summary>
    private AircraftState FinalFollowerBehindASlowLead(AutoGoAroundReasons reasons)
    {
        SimulationEngine engine = BuildOakEngine(reasons);
        AircraftState lead = AddOnFinal(engine, Leader, 1.2, 40);
        AircraftState follower = AddOnFinal(engine, Follower, 1.7, ApproachSpeedKt);
        Follow(follower);

        lead.IndicatedAirspeed = 40;
        engine.TickPhysics(0.25);
        return follower;
    }

    [Fact]
    public void TrafficSpacing_On_FinalFollowerOvertakingItsLead_GoesAround()
    {
        AircraftState follower = FinalFollowerBehindASlowLead(All);

        Assert.IsType<GoAroundPhase>(follower.Phases!.CurrentPhase);
        Assert.Null(follower.Approach.FollowingCallsign);
    }

    [Fact]
    public void TrafficSpacing_Off_FinalFollowerOvertakingItsLead_KeepsFollowingOnFinal()
    {
        AircraftState follower = FinalFollowerBehindASlowLead(NoTrafficSpacing);

        Assert.IsType<FinalApproachPhase>(follower.Phases!.CurrentPhase);
        Assert.Equal(Leader, follower.Approach.FollowingCallsign);
    }

    /// <summary>
    /// The structural overtake on base: a lead at 40 kt 2.0 nm out on final, the follower on base 2.3 nm out, 0.6 nm right.
    /// One tick.
    /// </summary>
    private AircraftState BaseFollowerBehindASlowLead(AutoGoAroundReasons reasons)
    {
        SimulationEngine engine = BuildOakEngine(reasons);
        AircraftState lead = AddOnFinal(engine, Leader, 2.0, 40);
        AircraftState follower = AddBaseFollower(engine, 2.3, 0.6);

        lead.IndicatedAirspeed = 40;
        engine.TickPhysics(0.25);
        return follower;
    }

    [Fact]
    public void TrafficSpacing_On_BaseFollowerOvertakingItsLead_GoesAround()
    {
        AircraftState follower = BaseFollowerBehindASlowLead(All);

        Assert.IsType<GoAroundPhase>(follower.Phases!.CurrentPhase);
        Assert.Null(follower.Approach.FollowingCallsign);
    }

    [Fact]
    public void TrafficSpacing_Off_BaseFollowerOvertakingItsLead_KeepsItsBase()
    {
        AircraftState follower = BaseFollowerBehindASlowLead(NoTrafficSpacing);

        Assert.IsType<BasePhase>(follower.Phases!.CurrentPhase);
        Assert.Equal(Leader, follower.Approach.FollowingCallsign);
    }

    /// <summary>
    /// The late break-off for spacing: the lead slowing on final 3.3 nm out while the follower is on base 3.0 nm out and 0.55 nm
    /// right, under 0.4 nm from its final-turn point with the lead not abeam. Ten seconds, or until it goes around.
    /// </summary>
    private AircraftState LateBaseFollowerForSpacing(AutoGoAroundReasons reasons, out bool turnedOut)
    {
        SimulationEngine engine = BuildOakEngine(reasons);
        AircraftState lead = AddOnFinal(engine, Leader, 3.3, ApproachSpeedKt);
        AircraftState follower = AddBaseFollower(engine, 3.0, 0.55);

        turnedOut = false;
        for (int i = 0; (i < 10 * 4) && (follower.Phases?.CurrentPhase is not GoAroundPhase); i++)
        {
            lead.IndicatedAirspeed = ApproachSpeedKt - 5.0;
            engine.TickPhysics(0.25);
            turnedOut |= follower.Phases?.CurrentPhase is VfrFollowPhase;
        }

        return follower;
    }

    [Fact]
    public void TrafficSpacing_On_LateBaseBreakOffForSpacing_GoesAround()
    {
        AircraftState follower = LateBaseFollowerForSpacing(All, out bool turnedOut);

        Assert.False(turnedOut, "a late break-off must not turn out");
        Assert.IsType<GoAroundPhase>(follower.Phases!.CurrentPhase);
    }

    [Fact]
    public void TrafficSpacing_Off_LateBaseBreakOffForSpacing_KeepsTheBaseAndTurnsFinal()
    {
        AircraftState follower = LateBaseFollowerForSpacing(NoTrafficSpacing, out bool turnedOut);

        Assert.False(turnedOut, "a late break-off must not turn out");
        Assert.IsNotType<GoAroundPhase>(follower.Phases!.CurrentPhase);
        Assert.True(
            follower.Phases.CurrentPhase is BasePhase or FinalApproachPhase,
            $"expected the base or the final, got {follower.Phases.CurrentPhase?.Name}"
        );
    }

    /// <summary>
    /// The late break-off for the lead's runway occupancy only: the lead in its landing 0.6 nm out, the follower on a tight base
    /// 0.45 nm out and 0.55 nm right, the lead not yet abeam it. The projection judges only the lead's runway-occupancy
    /// allowance (it is in its landing), and that fails. One tick.
    /// </summary>
    private AircraftState LateBaseFollowerForOccupancy(AutoGoAroundReasons reasons)
    {
        SimulationEngine engine = BuildOakEngine(reasons);
        RunwayInfo rwy = Oak("28R");
        AircraftState lead = MakeVfr(Leader, OffFinal(rwy, 0.6, 0.0), rwy.TrueHeading, rwy.ElevationFt + (318.0 * 0.6), ApproachSpeedKt);
        lead.Phases = new PhaseList
        {
            AssignedRunway = rwy,
            LandingClearance = ClearanceType.ClearedToLand,
            ClearedRunwayId = rwy.Designator,
        };
        lead.Phases.Add(new LandingPhase());
        engine.World.AddAircraft(lead);
        lead.Phases.Start(CommandDispatcher.BuildMinimalContext(lead, ActiveRunways.Empty));
        Assert.IsType<LandingPhase>(lead.Phases.CurrentPhase);

        AircraftState follower = AddBaseFollower(engine, 0.45, 0.55);
        engine.TickPhysics(0.25);
        return follower;
    }

    [Fact]
    public void RunwayOccupied_On_LateBaseBreakOffForTheLeadsOccupancy_GoesAround()
    {
        AircraftState follower = LateBaseFollowerForOccupancy(All);

        Assert.IsType<GoAroundPhase>(follower.Phases!.CurrentPhase);
    }

    [Fact]
    public void RunwayOccupied_Off_TrafficSpacingOn_LateBaseBreakOffForTheLeadsOccupancy_KeepsTheBase()
    {
        AircraftState follower = LateBaseFollowerForOccupancy(NoRunwayOccupied);

        Assert.IsType<BasePhase>(follower.Phases!.CurrentPhase);
    }

    // ─── 5. Lost visual reference on a committed visual approach (real KOAK 30) ───

    private static RunwayInfo Koak30() => Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KOAK", "30"));

    /// <summary>A B738 on a visual approach to KOAK 30, cleared to land, 1.5 nm out at 500 ft AGL: committed (≤ 1,000 ft AGL on final).</summary>
    private static AircraftState CommittedVisualArrival(string flightRules = "IFR")
    {
        TestVnasData.EnsureInitialized();
        RunwayInfo rwy = Koak30();
        var threshold = new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude);
        var ac = new AircraftState
        {
            Callsign = "UAL325",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(threshold, rwy.TrueHeading.ToReciprocal(), 1.5),
            TrueHeading = rwy.TrueHeading,
            TrueTrack = rwy.TrueHeading,
            Altitude = rwy.ElevationFt + 500,
            IndicatedAirspeed = 140,
            IsOnGround = false,
            HasMadeInitialContact = true,
            HasControllerAcknowledgedInitialContact = true,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                FlightRules = flightRules,
                Destination = "KOAK",
            },
            Phases = new PhaseList
            {
                AssignedRunway = rwy,
                LandingClearance = ClearanceType.ClearedToLand,
                ClearedRunwayId = rwy.Designator,
                ActiveApproach = new ApproachClearance
                {
                    TransitionName = null,
                    ApproachId = "VIS30",
                    AirportCode = "KOAK",
                    RunwayId = "30",
                    FinalApproachCourse = rwy.TrueHeading,
                },
            },
        };
        ac.Phases.Add(new FinalApproachPhase { SkipInterceptCheck = true });
        ac.Phases.Start(VisualCtx(ac, All));
        ac.PendingPilotTransmissions.Clear();
        return ac;
    }

    private static PhaseContext VisualCtx(AircraftState aircraft, AutoGoAroundReasons reasons) =>
        new()
        {
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = AircraftCategorization.Categorize(aircraft.AircraftType),
            DeltaSeconds = 1,
            ActiveRunways = ActiveRunways.Empty,
            Runway = aircraft.Phases?.AssignedRunway,
            FieldElevation = aircraft.Phases?.AssignedRunway?.ElevationFt ?? 0,
            Logger = NullLogger.Instance,
            ScenarioElapsedSeconds = 100,
            AutoGoArounds = reasons,
        };

    private static void AssertKeepsTheVisualAndLands(AircraftState aircraft)
    {
        Assert.IsType<FinalApproachPhase>(aircraft.Phases!.CurrentPhase);
        Assert.Equal("VIS30", aircraft.Phases.ActiveApproach?.ApproachId);
        Assert.Equal(ClearanceType.ClearedToLand, aircraft.Phases.LandingClearance);
        Assert.DoesNotContain(aircraft.PendingPilotTransmissions, tx => tx.Text.Contains("going around", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// How many of the pilot's reports so far say one of <paramref name="words"/>: transmissions, or in this RPO room the terminal
    /// warnings they become (the RPO form names the traffic's callsign).
    /// </summary>
    private static int Reports(AircraftState aircraft, params string[] words) =>
        aircraft.PendingPilotTransmissions.Count(tx => words.Any(w => tx.Text.Contains(w, StringComparison.OrdinalIgnoreCase)))
        + aircraft.PendingWarnings.Count(x => words.Any(w => x.Contains(w, StringComparison.OrdinalIgnoreCase)));

    private static int ReportsLostTraffic(AircraftState aircraft) => Reports(aircraft, "lost sight of the traffic", $"lost sight of {Leader}");

    private static bool WarnsVisualSeparationTerminated(AircraftState aircraft) =>
        aircraft.PendingWarnings.Any(w => w.Contains("visual separation terminated", StringComparison.Ordinal));

    [Fact]
    public void TrafficSpacing_On_CommittedVisual_LostTheTraffic_GoesAround()
    {
        AircraftState aircraft = CommittedVisualArrival();

        // Traffic spacing alone, approach quality off: the traffic lost from sight answers to traffic spacing.
        VisualApproachHelper.EndVisualLostReference(VisualCtx(aircraft, AutoGoAroundReasons.TrafficSpacing), false, true, Leader);

        Assert.IsType<GoAroundPhase>(aircraft.Phases!.CurrentPhase);
    }

    [Fact]
    public void TrafficSpacing_Off_CommittedVisual_LostTheTraffic_KeepsTheApproach_ReportsTheLossOnce()
    {
        AircraftState aircraft = CommittedVisualArrival();
        PhaseContext ctx = VisualCtx(aircraft, NoTrafficSpacing);

        VisualApproachHelper.EndVisualLostReference(ctx, false, true, Leader);
        AssertKeepsTheVisualAndLands(aircraft);
        Assert.Equal(1, ReportsLostTraffic(aircraft));
        Assert.True(WarnsVisualSeparationTerminated(aircraft), "an IFR follower's instructor warning that visual separation ended");

        // The next ticks' AIM 5-5-11.a.3 backstop (nothing in sight) answers to the same reason, so approach quality being on
        // does not send it around for the loss that was kept, and the loss is not reported again.
        VisualApproachHelper.EndVisualLostReference(ctx, false, false, null);
        AssertKeepsTheVisualAndLands(aircraft);
        Assert.Equal(AutoGoAroundReasons.TrafficSpacing, aircraft.Approach.SuppressedVisualLoss);
        Assert.Equal(1, ReportsLostTraffic(aircraft));
        Assert.Equal(0, Reports(aircraft, "lost sight of the field"));
    }

    [Fact]
    public void TrafficSpacing_TurnedBackOn_AfterAKeptLossOfTheTraffic_TheBackstopGoesAround()
    {
        AircraftState aircraft = CommittedVisualArrival();
        VisualApproachHelper.EndVisualLostReference(VisualCtx(aircraft, NoTrafficSpacing), false, true, Leader);
        AssertKeepsTheVisualAndLands(aircraft);

        VisualApproachHelper.EndVisualLostReference(VisualCtx(aircraft, All), false, false, null);

        Assert.IsType<GoAroundPhase>(aircraft.Phases!.CurrentPhase);
        Assert.Equal(AutoGoAroundReasons.None, aircraft.Approach.SuppressedVisualLoss);
    }

    [Fact]
    public void ApproachQuality_On_CommittedVisual_LostTheField_GoesAround()
    {
        AircraftState aircraft = CommittedVisualArrival();

        // Approach quality alone, traffic spacing off: the field lost from sight answers to approach quality.
        VisualApproachHelper.EndVisualLostReference(VisualCtx(aircraft, AutoGoAroundReasons.ApproachQuality), true, false, null);

        Assert.IsType<GoAroundPhase>(aircraft.Phases!.CurrentPhase);
    }

    [Fact]
    public void ApproachQuality_Off_CommittedVisual_LostTheField_KeepsTheApproach_ReportsTheLossOnce()
    {
        AircraftState aircraft = CommittedVisualArrival();
        PhaseContext ctx = VisualCtx(aircraft, NoApproachQuality);

        VisualApproachHelper.EndVisualLostReference(ctx, true, false, null);
        AssertKeepsTheVisualAndLands(aircraft);
        Assert.Equal(1, Reports(aircraft, "lost sight of the field"));

        VisualApproachHelper.EndVisualLostReference(ctx, false, false, null);
        AssertKeepsTheVisualAndLands(aircraft);
        Assert.Equal(1, Reports(aircraft, "lost sight of the field"));
        Assert.Equal(0, ReportsLostTraffic(aircraft));
    }

    /// <summary>The field and the traffic lost the same tick count under both reasons: either one on sends it around.</summary>
    [Theory]
    [InlineData(AutoGoAroundReasons.RunwayOccupied | AutoGoAroundReasons.ApproachQuality)]
    [InlineData(AutoGoAroundReasons.RunwayOccupied | AutoGoAroundReasons.TrafficSpacing)]
    public void FieldAndTrafficLostTogether_EitherReasonOn_GoesAround(AutoGoAroundReasons reasons)
    {
        AircraftState aircraft = CommittedVisualArrival();

        VisualApproachHelper.EndVisualLostReference(VisualCtx(aircraft, reasons), true, true, Leader);

        Assert.IsType<GoAroundPhase>(aircraft.Phases!.CurrentPhase);
    }

    [Fact]
    public void FieldAndTrafficLostTogether_BothReasonsOff_KeepsTheApproach_ReportsBothLosses()
    {
        AircraftState aircraft = CommittedVisualArrival();
        PhaseContext ctx = VisualCtx(aircraft, AutoGoAroundReasons.RunwayOccupied);

        VisualApproachHelper.EndVisualLostReference(ctx, true, true, Leader);
        VisualApproachHelper.EndVisualLostReference(ctx, false, false, null);

        AssertKeepsTheVisualAndLands(aircraft);
        Assert.Equal(1, ReportsLostTraffic(aircraft));
        Assert.Equal(1, Reports(aircraft, "lost sight of the field"));
        Assert.Equal(AutoGoAroundReasons.TrafficSpacing | AutoGoAroundReasons.ApproachQuality, aircraft.Approach.SuppressedVisualLoss);
    }

    /// <summary>
    /// An OAK engine with <paramref name="reasons"/> and fog at KOAK (1/4 SM, sky obscured at 200 ft), so the pilot cannot
    /// acquire the field and the nothing-in-sight backstop is what the visual detection step reaches, with
    /// <paramref name="aircraft"/> (a committed KOAK 30 visual arrival) in it.
    /// </summary>
    private SimulationEngine FoggedOakEngine(AutoGoAroundReasons reasons, AircraftState aircraft)
    {
        SimulationEngine engine = BuildOakEngine(reasons);
        engine.World.Weather = new WeatherProfile { Metars = ["KOAK 121853Z 30005KT 1/4SM FG VV002 12/12 A2992"] };
        engine.World.AddAircraft(aircraft);
        return engine;
    }

    /// <summary>
    /// The backstop's first entry on a committed arrival with no loss kept yet (a follower whose lead landed, the follow ended
    /// silently, the field never reported), approach quality off: the pilot keeps the approach and makes the backstop's
    /// "don't have the field in sight" call once, not every tick.
    /// </summary>
    [Fact]
    public void Backstop_FirstEntry_ApproachQualityOff_KeepsTheApproach_CallsOnce()
    {
        AircraftState aircraft = CommittedVisualArrival();
        SimulationEngine engine = FoggedOakEngine(NoApproachQuality, aircraft);

        engine.TickVisualDetection();
        engine.TickVisualDetection();

        AssertKeepsTheVisualAndLands(aircraft);
        Assert.Equal(1, Reports(aircraft, "don't have the field in sight"));
        Assert.Equal(AutoGoAroundReasons.ApproachQuality, aircraft.Approach.SuppressedVisualLoss);
    }

    /// <summary>
    /// A kept loss, then the aircraft climbs out of the committed band (a touch-and-go or a low approach climbing above
    /// 1,000 ft) with nothing in sight: the engine's backstop is no longer held back, and ends the visual with a level-off and
    /// a request for vectors.
    /// </summary>
    [Fact]
    public void KeptLoss_ThenClimbingAboveTheCommittedHeight_TheBackstopEndsTheVisualWithVectors()
    {
        AircraftState aircraft = CommittedVisualArrival();
        SimulationEngine engine = FoggedOakEngine(NoTrafficSpacing, aircraft);
        VisualApproachHelper.EndVisualLostReference(VisualCtx(aircraft, NoTrafficSpacing), false, true, Leader);
        engine.TickVisualDetection();
        AssertKeepsTheVisualAndLands(aircraft);

        aircraft.Altitude = Koak30().ElevationFt + VisualApproachHelper.CommittedAglFt + 500;
        engine.TickVisualDetection();

        Assert.Null(aircraft.Phases!.ActiveApproach);
        Assert.Equal(PilotPendingRequestKind.Approach, Assert.IsType<PilotPendingRequest>(aircraft.PendingPilotRequest).Kind);
        Assert.Equal(AutoGoAroundReasons.None, aircraft.Approach.SuppressedVisualLoss);
    }

    [Fact]
    public void KeptLoss_ThenADestinationChange_ClearsTheLatch()
    {
        SimulationEngine engine = BuildOakEngine(All);
        AircraftState aircraft = CommittedVisualArrival();
        engine.World.AddAircraft(aircraft);
        VisualApproachHelper.EndVisualLostReference(VisualCtx(aircraft, NoTrafficSpacing), false, true, Leader);
        Assert.Equal(AutoGoAroundReasons.TrafficSpacing, aircraft.Approach.SuppressedVisualLoss);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "APT KSFO");

        Assert.True(result.Success, result.Message);
        Assert.Equal(AutoGoAroundReasons.None, aircraft.Approach.SuppressedVisualLoss);
    }

    [Fact]
    public void VfrFollower_KeptLossOfTheTraffic_ReportsIt_WithoutTheIfrVisualSeparationWarning()
    {
        AircraftState aircraft = CommittedVisualArrival("VFR");

        VisualApproachHelper.EndVisualLostReference(VisualCtx(aircraft, NoTrafficSpacing), false, true, Leader);

        AssertKeepsTheVisualAndLands(aircraft);
        Assert.Equal(1, ReportsLostTraffic(aircraft));
        Assert.False(WarnsVisualSeparationTerminated(aircraft));
    }

    [Fact]
    public void KeptLoss_ClearedAtTouchdown()
    {
        RunwayInfo rwy = Koak30();
        var aircraft = new AircraftState
        {
            Callsign = "UAL325",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude), rwy.TrueHeading.ToReciprocal(), 0.1),
            TrueHeading = rwy.TrueHeading,
            TrueTrack = rwy.TrueHeading,
            Altitude = rwy.ElevationFt + 40,
            IndicatedAirspeed = 140,
            VerticalSpeed = -700,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                FlightRules = "IFR",
                Destination = "KOAK",
            },
            Phases = new PhaseList { AssignedRunway = rwy, LandingClearance = ClearanceType.ClearedToLand },
        };
        aircraft.Phases.Add(new LandingPhase());
        aircraft.Approach.SuppressedVisualLoss = AutoGoAroundReasons.TrafficSpacing;
        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        world.AddAircraft(aircraft);

        for (int i = 0; (i < 60 * 4) && !aircraft.IsOnGround; i++)
        {
            world.Tick(0.25, i * 0.25, (ac, dt) => PhaseRunner.Tick(ac, LandingCtx(ac, dt, All)));
        }

        Assert.True(aircraft.IsOnGround, "never touched down");
        Assert.Equal(AutoGoAroundReasons.None, aircraft.Approach.SuppressedVisualLoss);
    }

    private static PhaseContext LandingCtx(AircraftState ac, double dt, AutoGoAroundReasons reasons) =>
        new()
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategorization.Categorize(ac.AircraftType),
            DeltaSeconds = dt,
            Runway = ac.Phases?.AssignedRunway,
            FieldElevation = ac.Phases?.AssignedRunway?.ElevationFt ?? 0,
            Logger = NullLogger.Instance,
            AutoClearedToLand = true,
            AutoGoArounds = reasons,
        };

    [Fact]
    public void KeptLoss_ThenANewVisualClearance_StartsWithNoLatch()
    {
        SimulationEngine engine = BuildOakEngine(All);
        AircraftState aircraft = CommittedVisualArrival();
        engine.World.AddAircraft(aircraft);
        VisualApproachHelper.EndVisualLostReference(VisualCtx(aircraft, NoTrafficSpacing), false, true, Leader);
        Assert.Equal(AutoGoAroundReasons.TrafficSpacing, aircraft.Approach.SuppressedVisualLoss);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "CVAF 30");

        Assert.True(result.Success, result.Message);
        Assert.Equal(AutoGoAroundReasons.None, aircraft.Approach.SuppressedVisualLoss);
    }

    // ─── 6. Unstable approach (LandingPhase stabilization gate) ───

    /// <summary>
    /// A B738 in its landing 1 nm out at 200 ft and 200 kt, far above 1.3·Vref, ticked at 4 Hz for up to ten seconds. Returns
    /// the first "going around" warning, or null.
    /// </summary>
    private static string? UnstableLanding(AutoGoAroundReasons reasons, out AircraftState aircraft)
    {
        RunwayInfo rwy = Oak("28R");
        aircraft = new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude), rwy.TrueHeading.ToReciprocal(), 1.0),
            TrueHeading = rwy.TrueHeading,
            Altitude = rwy.ElevationFt + 200,
            IndicatedAirspeed = 200,
            VerticalSpeed = -700,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan { Destination = "KTEST" },
            Phases = new PhaseList { AssignedRunway = rwy, LandingClearance = ClearanceType.ClearedToLand },
        };
        aircraft.Phases.Add(new LandingPhase());
        aircraft.Targets.TargetSpeed = 200;

        var world = new SimulationWorld(PushPlanStore.CreateShipped());
        world.AddAircraft(aircraft);
        void PreTick(AircraftState ac, double dt)
        {
            if (ac.Phases is null || ac.Phases.IsComplete)
            {
                return;
            }

            var ctx = new PhaseContext
            {
                ActiveRunways = ActiveRunways.Empty,
                Aircraft = ac,
                Targets = ac.Targets,
                Category = AircraftCategorization.Categorize(ac.AircraftType),
                DeltaSeconds = dt,
                Runway = ac.Phases.AssignedRunway,
                FieldElevation = ac.Phases.AssignedRunway?.ElevationFt ?? 0,
                Logger = NullLogger.Instance,
                AutoClearedToLand = true,
                AutoGoArounds = reasons,
            };
            PhaseRunner.Tick(ac, ctx);
        }

        const double dt = 0.25;
        for (int i = 0; i < 10 * 4; i++)
        {
            world.Tick(dt, i * dt, PreTick);
            foreach ((string _, string? warning) in world.DrainAllWarnings())
            {
                if (warning.Contains("going around", StringComparison.OrdinalIgnoreCase))
                {
                    return warning;
                }
            }
        }

        return null;
    }

    [Fact]
    public void ApproachQuality_On_UnstableApproach_GoesAround()
    {
        string? warning = UnstableLanding(All, out _);

        Assert.NotNull(warning);
        Assert.Contains("unstable:", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void ApproachQuality_Off_UnstableApproach_TheLandingContinues()
    {
        string? warning = UnstableLanding(NoApproachQuality, out AircraftState aircraft);

        Assert.Null(warning);
        Assert.IsType<LandingPhase>(aircraft.Phases!.CurrentPhase);
    }

    // ─── 7. Too high at the MAP ───

    /// <summary>
    /// A B738 cleared to land on the OAK 28R final, 800 ft above the threshold 0.5 nm out with the MAP at threshold + 200 ft,
    /// ticked for ten seconds. True when it went around.
    /// </summary>
    private static bool TooHighAtTheMap(AutoGoAroundReasons reasons, out AircraftState aircraft)
    {
        RunwayInfo rwy = Oak("28R");
        aircraft = new AircraftState
        {
            Callsign = "UAL123",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude), rwy.TrueHeading.ToReciprocal(), 0.5),
            TrueHeading = rwy.TrueHeading,
            TrueTrack = rwy.TrueHeading,
            Altitude = rwy.ElevationFt + 800,
            IndicatedAirspeed = 140,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan { Destination = "OAK" },
            Phases = new PhaseList
            {
                AssignedRunway = rwy,
                LandingClearance = ClearanceType.ClearedToLand,
                ActiveApproach = new ApproachClearance
                {
                    TransitionName = null,
                    ApproachId = "I28R",
                    AirportCode = "OAK",
                    RunwayId = "28R",
                    FinalApproachCourse = rwy.TrueHeading,
                    MapAltitudeFt = (int)(rwy.ElevationFt + 200),
                },
            },
        };
        aircraft.Targets.TargetSpeed = 140;

        var phase = new FinalApproachPhase { SkipInterceptCheck = true };
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = 1.0,
            Runway = rwy,
            FieldElevation = rwy.ElevationFt,
            Logger = NullLogger.Instance,
            AutoClearedToLand = true,
            AutoGoArounds = reasons,
        };
        phase.OnStart(ctx);

        for (int tick = 0; tick < 10; tick++)
        {
            bool done = phase.OnTick(ctx);
            FlightPhysics.Update(aircraft, 1.0);
            if (aircraft.PendingWarnings.Any(w => w.Contains("going around", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            if (done)
            {
                break;
            }
        }

        return false;
    }

    [Fact]
    public void ApproachQuality_On_TooHighAtTheMap_GoesAround() => Assert.True(TooHighAtTheMap(All, out _));

    [Fact]
    public void ApproachQuality_Off_TooHighAtTheMap_KeepsItsApproach()
    {
        Assert.False(TooHighAtTheMap(NoApproachQuality, out AircraftState aircraft));
        Assert.IsNotType<GoAroundPhase>(aircraft.Phases!.CurrentPhase);
        Assert.Equal("I28R", aircraft.Phases.ActiveApproach?.ApproachId);
    }

    // ─── 8. Not aligned with the runway (issue #412 recording, N115SA far right of OAK 28L) ───

    /// <summary>
    /// The issue-412 snapshot at t=2255 (N115SA on final ~1,380 ft right of its assigned 28L), cleared to land, with
    /// <paramref name="reasons"/>, ticked for up to 120 s. Null when the recording is absent; else whether it went around and
    /// whether the not-lined-up call was voiced.
    /// </summary>
    private static (bool WentAround, bool NotAlignedVoiced)? MisalignedFinal(AutoGoAroundReasons reasons)
    {
        const string callsign = "N115SA";
        using RecordingArchive? archive = RecordingLoader.OpenArchive("TestData/issue412-wrong-runway-pattern-recording.zip");
        TestVnasData.EnsureInitialized();
        if (archive is null || TestVnasData.NavigationDb is null)
        {
            return null;
        }

        var engine = new SimulationEngine(RecordingGroundData.Evergreen("the lateral-alignment go-around on final"), PushPlanStore.CreateShipped());
        engine.Replay(archive.ToBaseSessionRecording(), 0);
        if (archive.ReadSnapshotAt(2255) is not { } snapshot)
        {
            return null;
        }

        engine.RestoreFromSnapshot(snapshot.State);
        engine.Scenario!.AutoGoArounds = reasons;
        Assert.True(engine.SendCommand(callsign, "CLAND").Success);

        bool voiced = false;
        engine.WarningEmitted += (cs, warning) =>
            voiced |= (cs == callsign) && warning.Contains("not lined up with runway 28L", StringComparison.OrdinalIgnoreCase);
        for (int t = 0; t < 120; t++)
        {
            engine.TickOneSecond();
            AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft(callsign));
            if (aircraft.Phases?.CurrentPhase is GoAroundPhase)
            {
                return (true, voiced);
            }
        }

        return (false, voiced);
    }

    [Fact]
    public void ApproachQuality_On_NotAlignedWithTheRunway_GoesAround()
    {
        if (MisalignedFinal(All) is not { } result)
        {
            return;
        }

        Assert.True(result.WentAround);
        Assert.True(result.NotAlignedVoiced);
    }

    [Fact]
    public void ApproachQuality_Off_NotAlignedWithTheRunway_KeepsConvergingWithoutGoingAround()
    {
        if (MisalignedFinal(NoApproachQuality) is not { } result)
        {
            return;
        }

        Assert.False(result.WentAround);
        Assert.False(result.NotAlignedVoiced);
    }

    // ─── Not gated: no landing clearance ───

    [Fact]
    public void None_NoLandingClearance_StillGoesAroundAt200FtAgl()
    {
        RunwayInfo rwy = Oak("28R");
        var ac = new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = "B738",
            Position = OffFinal(rwy, 0.3, 0.0),
            TrueHeading = rwy.TrueHeading,
            TrueTrack = rwy.TrueHeading,
            Altitude = rwy.ElevationFt + 200,
            IndicatedAirspeed = 140,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan { Departure = "TEST" },
            Phases = new PhaseList
            {
                AssignedRunway = rwy,
                ActiveApproach = new ApproachClearance
                {
                    TransitionName = null,
                    ApproachId = "VIS28R",
                    AirportCode = "OAK",
                    RunwayId = rwy.Designator,
                    FinalApproachCourse = rwy.TrueHeading,
                    MapDistanceNm = 0.5,
                },
            },
        };
        var phase = new FinalApproachPhase();
        ac.Phases.Add(phase);
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = 1.0,
            Runway = rwy,
            FieldElevation = rwy.ElevationFt,
            Logger = NullLogger.Instance,
            SoloTrainingMode = true,
            StudentPositionType = "APP",
            AutoGoArounds = AutoGoAroundReasons.None,
        };
        ac.Phases.Start(ctx);

        phase.OnTick(ctx);

        Assert.IsType<GoAroundPhase>(ac.Phases.CurrentPhase);
    }

    // ─── A simulated tower obeys the setting ───

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    /// <summary>N152SP (C172) on a 4 nm final to OAK 28R, AAL100 (B738) lined up on 28R holding in position.</summary>
    private const string SimulatedTowerOccupiedJson = """
        {
          "id": "sim-tower-occupied",
          "name": "Simulated tower arrival, runway occupied",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N152SP",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "OnFinal", "runway": "28R", "distanceFromRunway": 4 },
              "flightplan": {
                "rules": "VFR", "departure": "KOAK", "destination": "KOAK", "cruiseAltitude": 1500, "cruiseSpeed": 100,
                "route": "", "remarks": "", "aircraftType": "C172"
              }
            },
            {
              "id": "a2",
              "aircraftId": "AAL100",
              "aircraftType": "B738",
              "transponderMode": "C",
              "startingConditions": { "type": "OnRunway", "runway": "28R" },
              "airportId": "OAK",
              "flightplan": {
                "rules": "IFR", "departure": "KOAK", "destination": "KLAX", "cruiseAltitude": 35000, "cruiseSpeed": 450,
                "route": "", "remarks": "", "aircraftType": "B738"
              },
              "presetCommands": [ { "id": "p0", "command": "SAY HOLDING IN POSITION", "timeOffset": 0 } ]
            }
          ]
        }
        """;

    /// <summary>
    /// The simulated-tower arrival under a ground student (the tower is simulated silently), the room's automatic go-arounds
    /// <paramref name="reasons"/>, ticked until it goes around or touches down. Null without the ZOA fixture.
    /// </summary>
    private AircraftState? SimulatedTowerArrival(AutoGoAroundReasons reasons)
    {
        TestVnasData.EnsureInitialized();
        if (_zoa is not { } zoa)
        {
            return null;
        }

        SimulationEngine engine = AiTestFixture.Load(SimulatedTowerOccupiedJson, zoa, 7, []);
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        PositionConfig student = zoa.FindPositionByCallsign("OAK_GND", facilityHint: null)!;
        scenario.StudentPosition = zoa.ResolvePosition(student.Id);
        scenario.StudentPositionType = "GND";
        scenario.StudentLowestWorkedLevel = AtcPositionLevel.Ground;
        scenario.AutoClearedToLand = false;
        scenario.AutoGoArounds = reasons;
        Assert.NotNull(engine.FindAircraft("AAL100"));

        return AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => (ac.Phases?.CurrentPhase is GoAroundPhase) || ac.IsOnGround, 400);
    }

    [Fact]
    public void SimulatedTower_RunwayOccupiedOn_OccupiedRunway_GoesAround()
    {
        if (SimulatedTowerArrival(All) is not { } aircraft)
        {
            return;
        }

        Assert.IsType<GoAroundPhase>(aircraft.Phases!.CurrentPhase);
    }

    [Fact]
    public void SimulatedTower_RunwayOccupiedOff_OccupiedRunway_Lands()
    {
        if (SimulatedTowerArrival(NoRunwayOccupied) is not { } aircraft)
        {
            return;
        }

        Assert.IsNotType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(aircraft.IsOnGround, "the arrival neither went around nor landed");
    }

    // ─── Legacy reads ───

    /// <summary>The scenario after replaying <paramref name="changes"/> at t=0 over the 66fd6538542e bundle. Null without it.</summary>
    private SimScenarioState? Replayed(params RecordedSettingChange[] changes)
    {
        SessionRecording? baseline = RecordingLoader.Load("TestData/66fd6538542e.zip");
        TestVnasData.EnsureInitialized();
        if (baseline is null || TestVnasData.NavigationDb is null)
        {
            output.WriteLine("Skipped: TestData/66fd6538542e.zip not present");
            return null;
        }

        var recording = new SessionRecording
        {
            Version = baseline.Version,
            ScenarioJson = baseline.ScenarioJson,
            RngSeed = baseline.RngSeed,
            WeatherJson = baseline.WeatherJson,
            Actions = [.. changes],
            TotalElapsedSeconds = 1,
            ScenarioName = baseline.ScenarioName,
            ScenarioId = baseline.ScenarioId,
            ArtccId = baseline.ArtccId,
        };

        var engine = new SimulationEngine(
            RecordingGroundData.Evergreen("the automatic go-around gates on today's airport"),
            PushPlanStore.CreateShipped()
        );
        engine.Replay(recording, 1);
        return engine.Scenario;
    }

    [Fact]
    public void Recording_LegacyOccupiedRunwaySwitchFalse_ClearsOnlyRunwayOccupied()
    {
        if (
            Replayed(
                new RecordedSettingChange(0, "AutoGoArounds", "RunwayOccupied, TrafficSpacing, ApproachQuality"),
                new RecordedSettingChange(0, "AutoGoAroundOnOccupiedRunway", "False")
            )
            is not { } scenario
        )
        {
            return;
        }

        Assert.Equal(AutoGoAroundReasons.TrafficSpacing | AutoGoAroundReasons.ApproachQuality, scenario.AutoGoArounds);
    }

    [Fact]
    public void Recording_LegacyOccupiedRunwaySwitchTrue_SetsOnlyRunwayOccupied()
    {
        if (
            Replayed(
                new RecordedSettingChange(0, "AutoGoArounds", "ApproachQuality"),
                new RecordedSettingChange(0, "AutoGoAroundOnOccupiedRunway", "True")
            )
            is not { } scenario
        )
        {
            return;
        }

        Assert.Equal(AutoGoAroundReasons.RunwayOccupied | AutoGoAroundReasons.ApproachQuality, scenario.AutoGoArounds);
    }

    [Fact]
    public void Recording_AutoGoArounds_SetsExactlyThoseReasons()
    {
        if (Replayed(new RecordedSettingChange(0, "AutoGoArounds", "RunwayOccupied, ApproachQuality")) is not { } scenario)
        {
            return;
        }

        Assert.Equal(AutoGoAroundReasons.RunwayOccupied | AutoGoAroundReasons.ApproachQuality, scenario.AutoGoArounds);
    }

    [Theory]
    [InlineData(false, AutoGoAroundReasons.TrafficSpacing | AutoGoAroundReasons.ApproachQuality)]
    [InlineData(true, AutoGoAroundReasons.RunwayOccupied | AutoGoAroundReasons.TrafficSpacing | AutoGoAroundReasons.ApproachQuality)]
    public void V60Snapshot_OccupiedRunwaySwitch_MigratesToTheReasons(bool legacySwitch, AutoGoAroundReasons expected)
    {
        string json =
            "{\"SchemaVersion\":60,\"Scenario\":{\"ScenarioId\":\"s\",\"ScenarioName\":\"s\",\"RngSeed\":1,\"ElapsedSeconds\":0,"
            + "\"AutoClearedToLand\":false,\"AutoGoAroundOnOccupiedRunway\":"
            + (legacySwitch ? "true" : "false")
            + "}}";
        StateSnapshotDto legacy = Assert.IsType<StateSnapshotDto>(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default));

        SnapshotSchemaMigrator.Migrate(legacy);

        Assert.Equal(expected, legacy.Scenario.AutoGoArounds);
        Assert.Null(legacy.Scenario.LegacyAutoGoAroundOnOccupiedRunway);
    }
}
