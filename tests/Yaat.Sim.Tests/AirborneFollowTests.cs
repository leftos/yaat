using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

[Collection("NavDbMutator")]
public sealed class AirborneFollowTests : IDisposable
{
    private readonly IDisposable _navDbScope;

    public AirborneFollowTests()
    {
        TestVnasData.EnsureInitialized();
        _navDbScope = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(DefaultRunway()));
    }

    public void Dispose() => _navDbScope.Dispose();

    // Runway 28 at KTEST: heading 280°
    private static RunwayInfo DefaultRunway() => TestRunwayFactory.Make(designator: "28", heading: 280, elevationFt: 0);

    private static AircraftState MakeAircraft(
        string callsign = "N123",
        string type = "C172",
        double lat = 37.0,
        double lon = -122.0,
        double heading = 280,
        double altitude = 1000,
        double ias = 90,
        string? followingCallsign = null
    )
    {
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = type,
            Position = new LatLon(lat, lon),
            TrueHeading = new TrueHeading(heading),
            TrueTrack = new TrueHeading(heading),
            Altitude = altitude,
            IndicatedAirspeed = ias,
            Approach = new AircraftApproachState { FollowingCallsign = followingCallsign },
            FlightPlan = new AircraftFlightPlan { Destination = "KTEST" },
            Phases = new PhaseList(),
        };
        return ac;
    }

    private static PhaseContext Ctx(AircraftState ac, Func<string, AircraftState?>? lookup = null, double dt = 1.0, WeatherProfile? weather = null)
    {
        RunwayInfo rwy = DefaultRunway();
        return new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategorization.Categorize(ac.AircraftType),
            DeltaSeconds = dt,
            Runway = rwy,
            FieldElevation = rwy.ElevationFt,
            AircraftLookup = lookup,
            Logger = NullLogger.Instance,
            Weather = weather,
        };
    }

    // -------------------------------------------------------------------------
    // GetAdjustedSpeed
    // -------------------------------------------------------------------------

    [Fact]
    public void GetAdjustedSpeed_ReturnsNull_WhenNoFollowingCallsign()
    {
        AircraftState ac = MakeAircraft(followingCallsign: null);
        PhaseContext ctx = Ctx(ac);

        double? result = AirborneFollowHelper.GetAdjustedSpeed(ctx, 90.0, 65.0, AirborneFollowHelper.MaxSpeedAdjustKts);

        Assert.Null(result);
    }

    [Fact]
    public void GetAdjustedSpeed_ClearsFollow_WhenLeaderNotFound()
    {
        AircraftState ac = MakeAircraft(followingCallsign: "LEADER");
        PhaseContext ctx = Ctx(ac, lookup: _ => null);

        double? result = AirborneFollowHelper.GetAdjustedSpeed(ctx, 90.0, 65.0, AirborneFollowHelper.MaxSpeedAdjustKts);

        Assert.Null(result);
        Assert.Null(ac.Approach.FollowingCallsign);
    }

    [Fact]
    public void GetAdjustedSpeed_CeilingDoesNotCompoundAcrossTicks()
    {
        // The helper's output must ONLY depend on the phase baseline fed in — feeding
        // the prior tick's adjusted value back in is what allowed IAS to escape the
        // stabilized-approach gate. Repeated calls with the same baseline must yield
        // the same upper bound (baseline + MaxSpeedAdjustKts).
        AircraftState follower = MakeAircraft(callsign: "FOLL", lat: 37.0, lon: -122.0, followingCallsign: "LEAD");
        AircraftState leader = MakeAircraft(callsign: "LEAD", type: "C172", lat: 37.0, lon: -122.05);

        PhaseContext ctx = Ctx(follower, lookup: cs => cs == "LEAD" ? leader : null);
        double baseline = 90.0;

        double? first = AirborneFollowHelper.GetAdjustedSpeed(ctx, baseline, 65.0, AirborneFollowHelper.MaxSpeedAdjustKts);
        double? second = AirborneFollowHelper.GetAdjustedSpeed(ctx, baseline, 65.0, AirborneFollowHelper.MaxSpeedAdjustKts);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(first.Value, second.Value, precision: 6);
        Assert.True(first.Value <= baseline + AirborneFollowHelper.MaxSpeedAdjustKts + 1e-6, $"Expected <= {baseline + 20}, got {first}");
    }

    [Fact]
    public void GetAdjustedSpeed_FinalCeilingTighter_KeepsUnderStabilizedGate()
    {
        // On final approach the unstabilized go-around gate fires at IAS > 1.3·Vref.
        // For a C172 with Vref=75, that's 97.5 kt — and FAS+20 = 95 would leave only
        // 2.5 kt of margin. MaxSpeedAdjustFinalKts caps catch-up closer to Vref so
        // chasing the leader can't trip the gate.
        AircraftState follower = MakeAircraft(callsign: "FOLL", lat: 37.0, lon: -122.0, followingCallsign: "LEAD");
        AircraftState leader = MakeAircraft(callsign: "LEAD", type: "C172", lat: 37.0, lon: -122.05);

        PhaseContext ctx = Ctx(follower, lookup: cs => cs == "LEAD" ? leader : null);
        double vref = 75.0;

        double? result = AirborneFollowHelper.GetAdjustedSpeed(ctx, vref, vref, AirborneFollowHelper.MaxSpeedAdjustFinalKts);

        Assert.NotNull(result);
        Assert.True(result <= vref + AirborneFollowHelper.MaxSpeedAdjustFinalKts + 1e-6, $"Expected <= {vref + 10}, got {result}");
        Assert.True(result < vref * 1.3, $"Expected below unstabilized gate {vref * 1.3}, got {result}");
    }

    [Fact]
    public void GetAdjustedSpeedFreeFlight_IncreasesSpeed_WhenTooFarFromLeader()
    {
        // Outside the pattern (VfrFollow / PatternEntry) the follower still needs to
        // chase the leader — preserve the +MaxSpeedAdjustKts ceiling for free-flight.
        AircraftState follower = MakeAircraft(callsign: "FOLL", lat: 37.0, lon: -122.0, followingCallsign: "LEAD");
        AircraftState leader = MakeAircraft(callsign: "LEAD", type: "C172", lat: 37.0, lon: -122.05);

        PhaseContext ctx = Ctx(follower, lookup: cs => cs == "LEAD" ? leader : null);
        double normalSpeed = 90.0;

        double? result = AirborneFollowHelper.GetAdjustedSpeedFreeFlight(ctx, normalSpeed, 65.0);

        Assert.NotNull(result);
        Assert.True(result > normalSpeed, $"Expected free-flight speed above {normalSpeed}, got {result}");
    }

    [Fact]
    public void GetAdjustedSpeed_DecreasesSpeed_WhenTooCloseToLeader()
    {
        // Place follower and leader very close (0.2nm)
        AircraftState follower = MakeAircraft(callsign: "FOLL", lat: 37.0, lon: -122.0, followingCallsign: "LEAD");
        AircraftState leader = MakeAircraft(
            callsign: "LEAD",
            type: "C172",
            lat: 37.0,
            lon: -122.0 + (0.2 / 60.0) // ~0.2nm east
        );

        PhaseContext ctx = Ctx(follower, lookup: cs => cs == "LEAD" ? leader : null);
        double normalSpeed = 90.0;

        double? result = AirborneFollowHelper.GetAdjustedSpeed(ctx, normalSpeed, 65.0, AirborneFollowHelper.MaxSpeedAdjustKts);

        Assert.NotNull(result);
        Assert.True(result < normalSpeed, $"Expected speed below {normalSpeed}, got {result}");
    }

    [Fact]
    public void GetAdjustedSpeed_NeverBelowMinSpeed()
    {
        // Place follower extremely close to leader so max deceleration kicks in
        AircraftState follower = MakeAircraft(callsign: "FOLL", lat: 37.0, lon: -122.0, followingCallsign: "LEAD");
        AircraftState leader = MakeAircraft(callsign: "LEAD", type: "C172", lat: 37.0, lon: -122.0 + (0.01 / 60.0));

        PhaseContext ctx = Ctx(follower, lookup: cs => cs == "LEAD" ? leader : null);
        double minSpeed = 65.0;

        double? result = AirborneFollowHelper.GetAdjustedSpeed(ctx, 90.0, minSpeed, AirborneFollowHelper.MaxSpeedAdjustKts);

        Assert.NotNull(result);
        Assert.True(result >= minSpeed, $"Expected speed >= {minSpeed}, got {result}");
    }

    [Fact]
    public void GetAdjustedSpeed_LargerDesiredDistance_ForJetLeader()
    {
        // Piston follower behind a jet leader — should want more distance
        AircraftState follower = MakeAircraft(callsign: "FOLL", lat: 37.0, lon: -122.0, followingCallsign: "LEAD");
        // Leader is 1.5nm away — close for a jet (desired 2.0) but ok for a piston (desired 1.0)
        AircraftState jetLeader = MakeAircraft(callsign: "LEAD", type: "B738", lat: 37.0, lon: -122.0 + (1.5 / 54.0));
        AircraftState pistonLeader = MakeAircraft(callsign: "LEAD", type: "C172", lat: 37.0, lon: -122.0 + (1.5 / 54.0));

        PhaseContext ctxJet = Ctx(follower, lookup: cs => cs == "LEAD" ? jetLeader : null);
        double? resultJet = AirborneFollowHelper.GetAdjustedSpeed(ctxJet, 90.0, 65.0, AirborneFollowHelper.MaxSpeedAdjustKts);

        // Reset follow state (cleared if leader disappears)
        follower.Approach.FollowingCallsign = "LEAD";

        PhaseContext ctxPiston = Ctx(follower, lookup: cs => cs == "LEAD" ? pistonLeader : null);
        double? resultPiston = AirborneFollowHelper.GetAdjustedSpeed(ctxPiston, 90.0, 65.0, AirborneFollowHelper.MaxSpeedAdjustKts);

        Assert.NotNull(resultJet);
        Assert.NotNull(resultPiston);
        // Behind a jet at 1.5nm (want 2.0nm) → too close, slows down
        // Behind a piston at 1.5nm (want 1.0nm) → too far, speeds up
        // So piston result is faster (more correction needed to open distance)
        Assert.True(resultJet < resultPiston, $"Expected jet speed ({resultJet}) < piston speed ({resultPiston})");
    }

    // -------------------------------------------------------------------------
    // ShouldExtendDownwind
    // -------------------------------------------------------------------------

    [Fact]
    public void ShouldExtendDownwind_False_WhenNoFollow()
    {
        AircraftState ac = MakeAircraft(followingCallsign: null);
        PhaseContext ctx = Ctx(ac);

        Assert.False(AirborneFollowHelper.ShouldExtendDownwind(ctx));
    }

    [Fact]
    public void ShouldExtendDownwind_False_WhenLeaderNotFound()
    {
        AircraftState ac = MakeAircraft(followingCallsign: "LEAD");
        PhaseContext ctx = Ctx(ac, lookup: _ => null);

        Assert.False(AirborneFollowHelper.ShouldExtendDownwind(ctx));
    }

    [Fact]
    public void ShouldExtendDownwind_True_WhenTooClose()
    {
        // Place follower and leader very close (0.3nm < 1.0 * 0.6 = 0.6nm for piston)
        AircraftState follower = MakeAircraft(callsign: "FOLL", lat: 37.0, lon: -122.0, followingCallsign: "LEAD");
        AircraftState leader = MakeAircraft(callsign: "LEAD", type: "C172", lat: 37.0, lon: -122.0 + (0.3 / 60.0));

        PhaseContext ctx = Ctx(follower, lookup: cs => cs == "LEAD" ? leader : null);

        Assert.True(AirborneFollowHelper.ShouldExtendDownwind(ctx));
    }

    [Fact]
    public void ShouldExtendDownwind_False_WhenAdequateSpacing()
    {
        // Place follower and leader at 2nm apart (>> 1.0 * 0.6 for piston)
        AircraftState follower = MakeAircraft(callsign: "FOLL", lat: 37.0, lon: -122.0, followingCallsign: "LEAD");
        AircraftState leader = MakeAircraft(callsign: "LEAD", type: "C172", lat: 37.0, lon: -122.0 + (2.0 / 60.0));

        PhaseContext ctx = Ctx(follower, lookup: cs => cs == "LEAD" ? leader : null);

        Assert.False(AirborneFollowHelper.ShouldExtendDownwind(ctx));
    }

    // -------------------------------------------------------------------------
    // DesiredDistanceForLeader
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(AircraftCategory.Jet, 3.0)] // FAA 7110.65 §5-5-4 IFR radar separation minimum
    [InlineData(AircraftCategory.Turboprop, 1.5)]
    [InlineData(AircraftCategory.Piston, 1.0)]
    [InlineData(AircraftCategory.Helicopter, 1.0)]
    public void DesiredDistance_VariesByLeaderCategory(AircraftCategory cat, double expected) =>
        Assert.Equal(expected, AirborneFollowHelper.DesiredDistanceForLeader(cat));

    [Theory]
    [InlineData("B738", 3.0)]
    [InlineData("B744", 3.0)]
    [InlineData("C172", 1.0)]
    public void PatternSpacing_IsTheCategorySpacingNotTheWakeMinimum(string leadType, double expected)
    {
        AircraftState lead = MakeAircraft(callsign: "LEAD", type: leadType);

        Assert.Equal(expected, AirborneFollowHelper.PatternSpacingNm(lead));
    }

    // -------------------------------------------------------------------------
    // Airborne FOLLOW command dispatch
    // -------------------------------------------------------------------------

    [Fact]
    public void Follow_Airborne_SetsFollowingCallsign()
    {
        AircraftState ac = MakeAircraft();
        ac.FlightPlan.FlightRules = "VFR";
        ac.Approach.HasReportedTrafficInSight = true;
        ac.Phases = new PhaseList();
        ac.Phases.Add(new DownwindPhase());
        // Start the phase so CurrentPhase is set.
        PhaseContext startCtx = CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty);
        ac.Phases.Start(startCtx);

        CommandResult result = CommandDispatcher.Dispatch(new FollowCommand("LEAD", false), ac, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success, $"Expected success but got: {result.Message}");
        Assert.Equal("LEAD", ac.Approach.FollowingCallsign);
    }

    [Fact]
    public void Follow_ClassifiedVfrOnly()
    {
        // FOLLOW models a VFR operation — IFR traffic normally uses CVA FOLLOW for visual
        // separation. Since issue #317 the restriction is the client's to enforce against the
        // controller's "VFR commands for IFR aircraft" setting, so it lives in the policy.
        var follow = new FollowCommand("LEAD", false);

        Assert.True(VfrCommandPolicy.IsVfrOnly(follow));
        Assert.False(VfrCommandPolicy.AllowsForIfr(follow, VfrCommandsForIfr.None));
        Assert.False(VfrCommandPolicy.AllowsForIfr(follow, VfrCommandsForIfr.EnterFinalOnly));
        Assert.True(VfrCommandPolicy.AllowsForIfr(follow, VfrCommandsForIfr.All));
    }

    [Fact]
    public void Follow_Airborne_NotVfr_DispatcherDoesNotGate()
    {
        AircraftState ac = MakeAircraft();
        ac.FlightPlan.FlightRules = "IFR";
        ac.Approach.HasReportedTrafficInSight = true;
        ac.Phases = new PhaseList();
        ac.Phases.Add(new DownwindPhase());
        PhaseContext startCtx = CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty);
        ac.Phases.Start(startCtx);

        CommandResult result = CommandDispatcher.Dispatch(new FollowCommand("LEAD", false), ac, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success, $"Expected success but got: {result.Message}");
        Assert.Equal("LEAD", ac.Approach.FollowingCallsign);
    }

    [Fact]
    public void Followf_Succeeds_WithoutRtis()
    {
        // FOLLOWF folds the RTISF in — no prior traffic-in-sight report needed.
        AircraftState ac = MakeAircraft();
        ac.FlightPlan.FlightRules = "VFR";
        Assert.False(ac.Approach.HasReportedTrafficInSight);

        CommandResult result = CommandDispatcher.Dispatch(new FollowCommand("LEAD", true), ac, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success, $"Expected success but got: {result.Message}");
        Assert.Equal("LEAD", ac.Approach.FollowingCallsign);
        Assert.True(ac.Approach.HasReportedTrafficInSight);
    }

    [Fact]
    public void Followf_BlockedInSoloMode()
    {
        // FOLLOWF is RPO-only, like RTISF — solo students must use RTIS first.
        AircraftState ac = MakeAircraft();
        ac.FlightPlan.FlightRules = "VFR";

        CommandResult result = CommandDispatcher.Dispatch(
            new FollowCommand("LEAD", true),
            ac,
            TestDispatch.Context(Random.Shared, soloTrainingMode: true)
        );

        Assert.False(result.Success);
        Assert.Contains("RPO-only", result.Message);
    }

    [Fact]
    public void FollowGround_RoutesToGroundHandler()
    {
        AircraftState ac = MakeAircraft();
        ac.IsOnGround = true;

        // Ground follow needs a ground layout — without one, it should fail gracefully
        CommandResult result = CommandDispatcher.Dispatch(new FollowGroundCommand("LEAD"), ac, TestDispatch.Context(Random.Shared));

        // Ground handler rejects without ground layout
        Assert.False(result.Success);
    }

    // -------------------------------------------------------------------------
    // CVA FOLLOW + RTIS gate
    // -------------------------------------------------------------------------

    [Fact]
    public void CvaFollow_Fails_WhenRtisNotReported()
    {
        AircraftState ac = MakeAircraft(type: "B738", heading: 280, altitude: 3000, lat: 37.05, lon: -122.1);
        ac.Approach.HasReportedTrafficInSight = false;

        var cmd = new ClearedVisualApproachCommand("28", null, null, "LEAD", false, null);
        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, ac, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Contains("traffic not in sight", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CvaFollow_Succeeds_WithTrafficInSight_WithoutFieldInSight()
    {
        // 7110.65 §7-4-3.a.2 NOTE: a following aircraft need not report the airport in sight —
        // reporting the preceding traffic is sufficient. Field-in-sight is deliberately false.
        AircraftState ac = MakeAircraft(type: "B738", heading: 280, altitude: 3000, lat: 37.05, lon: -122.1);
        ac.Approach.HasReportedFieldInSight = false;
        ac.Approach.HasReportedTrafficInSight = true;

        var cmd = new ClearedVisualApproachCommand("28", null, null, "LEAD", false, null);
        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, ac, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success, $"Expected success but got: {result.Message}");
        Assert.Equal("LEAD", ac.Approach.FollowingCallsign);
    }

    [Fact]
    public void CvaFollow_RejectedBehindSuper()
    {
        // Visual separation is not authorized behind a super (7110.65 §7-4-3.a.4 NOTE, §7-2-1).
        AircraftState ac = MakeAircraft(type: "B738", heading: 280, altitude: 3000, lat: 37.05, lon: -122.1);
        ac.Approach.HasReportedTrafficInSight = true;
        AircraftState superLead = MakeAircraft(callsign: "BAW1", type: "A388", lat: 37.03, lon: -122.1);
        DispatchContext ctx = TestDispatch.Context(Random.Shared, findAircraft: cs => cs == "BAW1" ? superLead : null);

        var cmd = new ClearedVisualApproachCommand("28", null, null, "BAW1", false, null);
        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, ac, ctx);

        Assert.False(result.Success);
        Assert.Contains("super", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Rtisf_ForcesTrafficInSight()
    {
        AircraftState ac = MakeAircraft();
        ac.Approach.HasReportedTrafficInSight = false;

        CommandResult result = CommandDispatcher.Dispatch(new ReportTrafficInSightForcedCommand("LEAD"), ac, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.True(ac.Approach.HasReportedTrafficInSight);
    }

    [Fact]
    public void Rfisf_ForcesFieldInSight()
    {
        AircraftState ac = MakeAircraft();
        ac.Approach.HasReportedFieldInSight = false;

        CommandResult result = CommandDispatcher.Dispatch(new ReportFieldInSightForcedCommand(), ac, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.True(ac.Approach.HasReportedFieldInSight);
    }

    [Fact]
    public void CvaFollow_Succeeds_AfterRtisf()
    {
        AircraftState ac = MakeAircraft(type: "B738", heading: 280, altitude: 3000, lat: 37.05, lon: -122.1);
        ac.Approach.HasReportedTrafficInSight = false;

        // Force traffic in sight via RTISF
        CommandDispatcher.Dispatch(new ReportTrafficInSightForcedCommand("LEAD"), ac, TestDispatch.Context(Random.Shared));

        // Now CVA FOLLOW should work
        var cmd = new ClearedVisualApproachCommand("28", null, null, "LEAD", false, null);
        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, ac, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Equal("LEAD", ac.Approach.FollowingCallsign);
    }

    [Fact]
    public void Cvaf_Succeeds_WithoutRtisOrRfis_WhenFollowing()
    {
        // CVAF folds both the RFISF and RTISF in — a following visual approach needs no
        // prior field-in-sight or traffic-in-sight report.
        AircraftState ac = MakeAircraft(type: "B738", heading: 280, altitude: 3000, lat: 37.05, lon: -122.1);
        ac.Approach.HasReportedFieldInSight = false;
        ac.Approach.HasReportedTrafficInSight = false;

        var cmd = new ClearedVisualApproachCommand("28", null, null, "LEAD", true, null);
        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, ac, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Equal("LEAD", ac.Approach.FollowingCallsign);
    }

    [Fact]
    public void Cvaf_BlockedInSoloMode()
    {
        AircraftState ac = MakeAircraft(type: "B738", heading: 280, altitude: 3000, lat: 37.05, lon: -122.1);

        var cmd = new ClearedVisualApproachCommand("28", null, null, "LEAD", true, null);
        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, ac, TestDispatch.Context(Random.Shared, soloTrainingMode: true));

        Assert.False(result.Success);
        Assert.Contains("RPO-only", result.Message);
    }

    // -------------------------------------------------------------------------
    // Follow acceptance in pattern phases
    // -------------------------------------------------------------------------

    [Fact]
    public void Follow_AcceptedInDownwindPhase()
    {
        var phase = new DownwindPhase();
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.Follow));
    }

    [Fact]
    public void Follow_AcceptedInBasePhase()
    {
        var phase = new BasePhase();
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.Follow));
    }

    [Fact]
    public void Follow_AcceptedInFinalApproachPhase()
    {
        var phase = new FinalApproachPhase();
        Assert.Equal(CommandAcceptance.Allowed, phase.CanAcceptCommand(CanonicalCommandType.Follow));
    }

    // -------------------------------------------------------------------------
    // CheckLeadLifecycle: pattern-flow-ahead guard
    // -------------------------------------------------------------------------

    /// <summary>
    /// Build an aircraft already "established" on a pattern phase of a given type.
    /// Skips the phase's OnStart (Waypoints/Runway needed) and just stamps the
    /// PhaseList's CurrentIndex via the public Start path on a phase that no-ops
    /// when its required setup is missing. <see cref="AirborneFollowHelper.CheckLeadLifecycle"/>
    /// only inspects <c>CurrentPhase</c>'s type and <c>AssignedRunway.Designator</c>.
    /// </summary>
    private static AircraftState MakeAircraftOnPatternPhase<TPhase>(
        string callsign,
        string type,
        double lat,
        double lon,
        double heading,
        string runwayDesignator = "28",
        string? followingCallsign = null
    )
        where TPhase : Phase, new()
    {
        AircraftState ac = MakeAircraft(callsign: callsign, type: type, lat: lat, lon: lon, heading: heading, followingCallsign: followingCallsign);
        ac.Phases = new PhaseList { AssignedRunway = TestRunwayFactory.Make(designator: runwayDesignator, heading: 280, elevationFt: 0) };
        ac.Phases.Add(new TPhase());
        // Phase.OnStart returns early when Waypoints / Runway are unset; calling Start
        // here only flips Status to Active and pins CurrentIndex=0.
        var startCtx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategorization.Categorize(type),
            DeltaSeconds = 1.0,
            Runway = null,
            FieldElevation = 0,
            Logger = NullLogger.Instance,
        };
        ac.Phases.Start(startCtx);
        return ac;
    }

    /// <summary>
    /// Reproduces the geometry from the N342T bug bundle: follower on Downwind
    /// (eastbound) and lead on FinalApproach (westbound) of the same runway.
    /// The point-to-point gap grows for the entire duration of the follower's
    /// downwind leg, but this is expected pattern flow — the lead is on a later
    /// pattern leg and the gap will close once the follower turns base. The
    /// pattern-flow guard must suppress the loss-of-visual cancel here, so the
    /// follow survives the whole downwind leg.
    /// </summary>
    [Fact]
    public void CheckLeadLifecycle_DoesNotCancel_WhenLeadOnFinalAndFollowerOnDownwind()
    {
        const string LeadCallsign = "LEAD";

        // Follower piston on Downwind, eastbound, south of centerline. Lead piston
        // on FinalApproach, westbound, on centerline at the same longitude as the
        // follower — closest-approach geometry, so any motion from here can only
        // grow the gap (no initial closing phase that would let the runaway timer
        // reset bestSoFar to a smaller value before the test windows ends).
        const double StartLon = -121.99;
        AircraftState follower = MakeAircraftOnPatternPhase<DownwindPhase>(
            callsign: "FOLL",
            type: "C172",
            lat: 36.99,
            lon: StartLon,
            heading: 100,
            followingCallsign: LeadCallsign
        );
        AircraftState lead = MakeAircraftOnPatternPhase<FinalApproachPhase>(
            callsign: LeadCallsign,
            type: "C172",
            lat: 37.00,
            lon: StartLon,
            heading: 280
        );

        // Lead heads west (lon decreases), follower heads east (lon increases) —
        // the longitudinal gap grows monotonically every tick and ends up well beyond
        // a C172's visual detection range, so only the pattern-flow guard keeps the
        // follow alive.
        const int Ticks = 35;
        const double LonStepDeg = 0.001;
        for (int i = 0; i < Ticks; i++)
        {
            follower.Position = new LatLon(follower.Position.Lat, follower.Position.Lon + LonStepDeg);
            lead.Position = new LatLon(lead.Position.Lat, lead.Position.Lon - LonStepDeg);
            PhaseContext ctx = Ctx(follower, lookup: cs => cs == LeadCallsign ? lead : null);
            AirborneFollowHelper.CheckLeadLifecycle(ctx);
        }

        Assert.Equal(LeadCallsign, follower.Approach.FollowingCallsign);
    }

    // -------------------------------------------------------------------------
    // Fix 3: Upwind / Crosswind follow-aware spacing wiring
    // -------------------------------------------------------------------------

    private static PatternWaypoints DefaultPatternWaypoints() =>
        PatternGeometry.Compute(
            new PatternGeometryRequest(DefaultRunway(), AircraftCategory.Piston, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );

    /// <summary>
    /// Upwind followers must call <see cref="AirborneFollowHelper.CheckLeadLifecycle"/>
    /// in their OnTick so a vanished lead clears <c>FollowingCallsign</c> instead
    /// of leaking for the duration of the climb-out.
    /// </summary>
    [Fact]
    public void UpwindPhase_OnTick_ClearsFollow_WhenLeadDespawns()
    {
        PatternWaypoints wp = DefaultPatternWaypoints();
        AircraftState ac = MakeAircraft(
            lat: wp.DepartureEndLat,
            lon: wp.DepartureEndLon,
            heading: wp.UpwindHeading.Degrees,
            altitude: 500,
            followingCallsign: "GHOST"
        );
        var phase = new UpwindPhase { Waypoints = wp };
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategorization.Categorize(ac.AircraftType),
            DeltaSeconds = 1.0,
            Runway = DefaultRunway(),
            FieldElevation = DefaultRunway().ElevationFt,
            AircraftLookup = _ => null,
            Logger = NullLogger.Instance,
        };
        phase.OnStart(ctx);

        phase.OnTick(ctx);

        Assert.Null(ac.Approach.FollowingCallsign);
    }

    /// <summary>
    /// Upwind followers must apply <see cref="AirborneFollowHelper.GetAdjustedSpeed"/>
    /// so the climbing aircraft slows when it's bearing down on a lead too closely
    /// from behind. Without the wiring the climbout charges at full DownwindSpeed
    /// into the back of the lead.
    /// </summary>
    [Fact]
    public void UpwindPhase_OnTick_AppliesFollowSpeedAdjustment()
    {
        PatternWaypoints wp = DefaultPatternWaypoints();
        AircraftState ac = MakeAircraft(
            lat: wp.DepartureEndLat,
            lon: wp.DepartureEndLon,
            heading: wp.UpwindHeading.Degrees,
            altitude: 500,
            followingCallsign: "LEAD"
        );
        // Lead 0.7 nm ahead — close enough that piston desired (1.0 nm) calls
        // for a slowdown, but past the 0.5 nm "can't maintain separation"
        // threshold so the helper adjusts speed instead of cancelling follow.
        AircraftState lead = MakeAircraft(callsign: "LEAD", type: "C172", lat: ac.Position.Lat, lon: ac.Position.Lon + (0.7 / 48.0));

        var phase = new UpwindPhase { Waypoints = wp };
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategorization.Categorize(ac.AircraftType),
            DeltaSeconds = 1.0,
            Runway = DefaultRunway(),
            FieldElevation = DefaultRunway().ElevationFt,
            AircraftLookup = cs => cs == "LEAD" ? lead : null,
            Logger = NullLogger.Instance,
        };
        phase.OnStart(ctx);

        double baseline = AircraftPerformance.DownwindSpeed(ac.AircraftType, AircraftCategorization.Categorize(ac.AircraftType));
        ac.Targets.TargetSpeed = baseline; // OnStart already set this; pin it explicitly for clarity

        phase.OnTick(ctx);

        Assert.NotNull(ac.Targets.TargetSpeed);
        Assert.True(
            ac.Targets.TargetSpeed!.Value < baseline,
            $"Expected target speed below baseline {baseline} when too close to lead, got {ac.Targets.TargetSpeed}"
        );
    }

    /// <summary>
    /// Crosswind followers get the same lifecycle watchdog wiring as Upwind.
    /// </summary>
    [Fact]
    public void CrosswindPhase_OnTick_ClearsFollow_WhenLeadDespawns()
    {
        PatternWaypoints wp = DefaultPatternWaypoints();
        AircraftState ac = MakeAircraft(
            lat: wp.CrosswindTurnLat,
            lon: wp.CrosswindTurnLon,
            heading: wp.CrosswindHeading.Degrees,
            altitude: wp.PatternAltitude,
            followingCallsign: "GHOST"
        );
        var phase = new CrosswindPhase { Waypoints = wp };
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategorization.Categorize(ac.AircraftType),
            DeltaSeconds = 1.0,
            Runway = DefaultRunway(),
            FieldElevation = DefaultRunway().ElevationFt,
            AircraftLookup = _ => null,
            Logger = NullLogger.Instance,
        };
        phase.OnStart(ctx);

        phase.OnTick(ctx);

        Assert.Null(ac.Approach.FollowingCallsign);
    }

    /// <summary>
    /// Crosswind followers apply the same speed-adjustment as Upwind.
    /// </summary>
    [Fact]
    public void CrosswindPhase_OnTick_AppliesFollowSpeedAdjustment()
    {
        PatternWaypoints wp = DefaultPatternWaypoints();
        AircraftState ac = MakeAircraft(
            lat: wp.CrosswindTurnLat,
            lon: wp.CrosswindTurnLon,
            heading: wp.CrosswindHeading.Degrees,
            altitude: wp.PatternAltitude,
            followingCallsign: "LEAD"
        );
        // Lead 0.7 nm north — close enough for piston desired (1.0 nm) to call
        // for a slowdown, past the 0.5 nm "can't maintain separation" threshold.
        AircraftState lead = MakeAircraft(callsign: "LEAD", type: "C172", lat: ac.Position.Lat + (0.7 / 60.0), lon: ac.Position.Lon);

        double baseline = AircraftPerformance.DownwindSpeed(ac.AircraftType, AircraftCategorization.Categorize(ac.AircraftType));
        ac.Targets.TargetSpeed = baseline;

        var phase = new CrosswindPhase { Waypoints = wp };
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategorization.Categorize(ac.AircraftType),
            DeltaSeconds = 1.0,
            Runway = DefaultRunway(),
            FieldElevation = DefaultRunway().ElevationFt,
            AircraftLookup = cs => cs == "LEAD" ? lead : null,
            Logger = NullLogger.Instance,
        };
        phase.OnStart(ctx);

        phase.OnTick(ctx);

        Assert.NotNull(ac.Targets.TargetSpeed);
        Assert.True(
            ac.Targets.TargetSpeed!.Value < baseline,
            $"Expected target speed below baseline {baseline} when too close to lead, got {ac.Targets.TargetSpeed}"
        );
    }

    // -------------------------------------------------------------------------
    // Fix 1: FOLLOW dispatch clears IsExtended on all extended pattern legs
    // -------------------------------------------------------------------------

    private static AircraftState MakeAirborneVfrAircraft(string callsign = "FOLL", string type = "C172")
    {
        AircraftState ac = MakeAircraft(callsign: callsign, type: type);
        ac.FlightPlan.FlightRules = "VFR";
        ac.Approach.HasReportedTrafficInSight = true;
        ac.Phases = new PhaseList();
        return ac;
    }

    [Fact]
    public void Follow_ClearsExtendedUpwind()
    {
        AircraftState ac = MakeAirborneVfrAircraft();
        ac.Phases!.Add(new UpwindPhase { IsExtended = true });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = CommandDispatcher.Dispatch(new FollowCommand("LEAD", false), ac, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Equal("LEAD", ac.Approach.FollowingCallsign);
        Assert.False(((UpwindPhase)ac.Phases.CurrentPhase!).IsExtended);
    }

    [Fact]
    public void Follow_ClearsExtendedCrosswind()
    {
        AircraftState ac = MakeAirborneVfrAircraft();
        ac.Phases!.Add(new CrosswindPhase { IsExtended = true });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = CommandDispatcher.Dispatch(new FollowCommand("LEAD", false), ac, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Equal("LEAD", ac.Approach.FollowingCallsign);
        Assert.False(((CrosswindPhase)ac.Phases.CurrentPhase!).IsExtended);
    }

    [Fact]
    public void Follow_ClearsExtendedDownwind()
    {
        AircraftState ac = MakeAirborneVfrAircraft();
        ac.Phases!.Add(new DownwindPhase { IsExtended = true });
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        CommandResult result = CommandDispatcher.Dispatch(new FollowCommand("LEAD", false), ac, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Equal("LEAD", ac.Approach.FollowingCallsign);
        Assert.False(((DownwindPhase)ac.Phases.CurrentPhase!).IsExtended);
    }

    private static AircraftState MakePatternFollower(string runwayDesignator)
    {
        AircraftState ac = MakeAircraftOnPatternPhase<DownwindPhase>(
            callsign: "FOLL",
            type: "C172",
            lat: 37.00,
            lon: -122.00,
            heading: 100,
            runwayDesignator: runwayDesignator
        );
        ac.FlightPlan.FlightRules = "VFR";
        ac.Approach.HasReportedTrafficInSight = true;
        return ac;
    }

    /// <summary>
    /// Cross-runway FOLLOW: the follower is flying a pattern to 28L while the lead is
    /// landing 28R. In-trail sequencing only means something on a shared runway, so FOLLOW
    /// must re-sequence the follower onto the LEAD's runway — it drops into
    /// <see cref="VfrFollowPhase"/>, whose auto-join rebuilds the circuit / final for the
    /// lead's runway — rather than silently leaving it on its own pattern where nothing
    /// sequences. Recorded case: N342T (28L pattern) told to follow N655EX (landing 28R);
    /// the controller had to hand-fly <c>ELB 28R 2</c> to get the intended sequence.
    /// </summary>
    [Fact]
    public void Follow_CrossRunway_ReSequencesOntoLeadRunway()
    {
        const string LeadCallsign = "LEAD";
        AircraftState follower = MakePatternFollower("28L");
        AircraftState lead = MakeAircraftOnPatternPhase<FinalApproachPhase>(
            callsign: LeadCallsign,
            type: "C172",
            lat: 37.01,
            lon: -122.01,
            heading: 280,
            runwayDesignator: "28R"
        );

        AircraftState? lookup(string cs) => cs == LeadCallsign ? lead : null;
        CommandResult result = CommandDispatcher.Dispatch(
            new FollowCommand(LeadCallsign, false),
            follower,
            TestDispatch.Context(Random.Shared, findAircraft: lookup)
        );

        Assert.True(result.Success, result.Message);
        Assert.Equal(LeadCallsign, follower.Approach.FollowingCallsign);
        Assert.IsType<VfrFollowPhase>(follower.Phases!.CurrentPhase);
    }

    /// <summary>
    /// A cross-runway re-sequence needs room to maneuver. From Base or FinalApproach the
    /// follower is low and close in, and swinging it onto a closely-spaced parallel from
    /// there flies a low crossing of its original runway's final approach course — AIM
    /// §4-3-3 FIG 4-3-3 note 7 (do not penetrate the parallel's final) and §4-3-5 (no
    /// unexpected pattern maneuvers). FOLLOW must refuse and let the controller re-sequence
    /// explicitly (ELB/ERB), vector, or send it around. Recorded case 3: N342T was 2 s onto
    /// Base for 28L when told to follow N655EX (landing 28R); the controller then hand-flew
    /// <c>ELB 28R 2</c> — the correct, explicit re-entry.
    /// </summary>
    [Theory]
    [InlineData(typeof(BasePhase))]
    [InlineData(typeof(FinalApproachPhase))]
    public void Follow_CrossRunway_FromBaseOrFinal_IsRefused(Type legType)
    {
        const string LeadCallsign = "LEAD";
        AircraftState follower = MakeAircraft(callsign: "FOLL", type: "C172", lat: 37.00, lon: -122.00, heading: 190);
        follower.FlightPlan.FlightRules = "VFR";
        follower.Approach.HasReportedTrafficInSight = true;
        follower.Phases = new PhaseList { AssignedRunway = TestRunwayFactory.Make(designator: "28L", heading: 280, elevationFt: 0) };
        follower.Phases.Add((Phase)Activator.CreateInstance(legType)!);
        follower.Phases.Start(CommandDispatcher.BuildMinimalContext(follower, ActiveRunways.Empty));

        AircraftState lead = MakeAircraftOnPatternPhase<FinalApproachPhase>(
            callsign: LeadCallsign,
            type: "C172",
            lat: 37.01,
            lon: -122.01,
            heading: 280,
            runwayDesignator: "28R"
        );

        AircraftState? lookup(string cs) => cs == LeadCallsign ? lead : null;
        CommandResult result = CommandDispatcher.Dispatch(
            new FollowCommand(LeadCallsign, false),
            follower,
            TestDispatch.Context(Random.Shared, findAircraft: lookup)
        );

        Assert.False(result.Success, $"Cross-runway FOLLOW from {legType.Name} must be refused, got: {result.Message}");
        Assert.Contains("28L", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(follower.Approach.FollowingCallsign);
    }

    /// <summary>
    /// Control for <see cref="Follow_CrossRunway_ReSequencesOntoLeadRunway"/>: when the lead
    /// is landing the SAME runway the follower is already flying, FOLLOW retargets in place
    /// and the follower keeps its current pattern leg (rebuilding through VfrFollowPhase
    /// would route it back through PatternEntry for the runway it is already on).
    /// </summary>
    [Fact]
    public void Follow_SameRunway_KeepsExistingPatternLeg()
    {
        const string LeadCallsign = "LEAD";
        AircraftState follower = MakePatternFollower("28R");
        AircraftState lead = MakeAircraftOnPatternPhase<FinalApproachPhase>(
            callsign: LeadCallsign,
            type: "C172",
            lat: 37.01,
            lon: -122.01,
            heading: 280,
            runwayDesignator: "28R"
        );

        AircraftState? lookup(string cs) => cs == LeadCallsign ? lead : null;
        CommandResult result = CommandDispatcher.Dispatch(
            new FollowCommand(LeadCallsign, false),
            follower,
            TestDispatch.Context(Random.Shared, findAircraft: lookup)
        );

        Assert.True(result.Success, result.Message);
        Assert.Equal(LeadCallsign, follower.Approach.FollowingCallsign);
        Assert.IsType<DownwindPhase>(follower.Phases!.CurrentPhase);
    }

    /// <summary>
    /// A lead that simply outpaces the follower — same leg, gap growing monotonically —
    /// must NOT cancel the follow. A growing gap *increases* separation and removes the
    /// overtake risk; it is a controller efficiency concern to re-sequence, never the
    /// follower's cue to break off. The only self-generated cancel is loss of visual
    /// contact (AIM §5-5-12.a.2 / §4-4-14 NOTE); "unable to catch up" is not a real
    /// pilot transmission. Regression for the recorded N427MX → N655EX case, where the
    /// old runaway watchdog cancelled a perfectly good follow at ~1.1 nm in trail.
    /// </summary>
    [Fact]
    public void CheckLeadLifecycle_DoesNotCancel_WhenSameLegAndGapGrows()
    {
        const string LeadCallsign = "LEAD";

        AircraftState follower = MakeAircraftOnPatternPhase<DownwindPhase>(
            callsign: "FOLL",
            type: "C172",
            lat: 37.00,
            lon: -122.0,
            heading: 100,
            followingCallsign: LeadCallsign
        );
        AircraftState lead = MakeAircraftOnPatternPhase<DownwindPhase>(callsign: LeadCallsign, type: "C172", lat: 37.00, lon: -121.99, heading: 100);
        // Lead has been on Downwind 60 s longer than the follower, so it is ahead in the
        // same-leg ordering (IsLeadPatternFlowBehind is false and the extended-leg
        // flow-ahead exception does not apply) — i.e. exactly the geometry the old
        // runaway watchdog used to cancel on.
        lead.Phases!.CurrentPhase!.ElapsedSeconds = 60;

        for (int i = 0; i < 60; i++)
        {
            // Lead moves east faster than the follower — distance grows monotonically,
            // well past the old 0.1 nm tolerance / 30 s grace window.
            lead.Position = new LatLon(lead.Position.Lat, lead.Position.Lon + 0.001);
            PhaseContext ctx = Ctx(follower, lookup: cs => cs == LeadCallsign ? lead : null);
            bool cancelled = AirborneFollowHelper.CheckLeadLifecycle(ctx);
            Assert.False(cancelled, $"Follow cancelled at tick {i} — a lead pulling away must never break off the follow.");
        }

        Assert.Equal(LeadCallsign, follower.Approach.FollowingCallsign);
        Assert.DoesNotContain(follower.PendingWarnings, w => w.Contains("catch up", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Loss of visual contact IS a cancel: a BKN deck lying between the follower and the
    /// lead obscures the traffic, so the pilot reports losing sight and breaks off
    /// (AIM §5-5-12.a.2). This is the only self-generated follow cancel besides the lead
    /// landing or leaving the sim.
    /// </summary>
    [Fact]
    public void CheckLeadLifecycle_Cancels_WhenCloudLayerObscuresLead()
    {
        const string LeadCallsign = "LEAD";

        // Follower at 3000 ft, lead at 1000 ft, BKN020 (2000 ft AGL) between them.
        // Traffic-acquisition weather is sourced from the nearest reporting station
        // to the ownship's POSITION, so the KTEST station must have a resolvable
        // position in the (scoped, synthetic) nav database for its METAR to apply.
        using IDisposable _ = NavigationDatabase.ScopedOverride(
            NavigationDatabase.ForTesting(
                airportPositions: new Dictionary<string, (double Lat, double Lon)>(StringComparer.OrdinalIgnoreCase) { ["KTEST"] = (37.0, -122.0) },
                runways: [DefaultRunway()]
            )
        );
        AircraftState follower = MakeAircraft(
            callsign: "FOLL",
            type: "C172",
            lat: 37.00,
            lon: -122.0,
            altitude: 3000,
            followingCallsign: LeadCallsign
        );
        AircraftState lead = MakeAircraft(callsign: LeadCallsign, type: "C172", lat: 37.00, lon: -121.99, altitude: 1000);

        var weather = new WeatherProfile
        {
            ParsedMetarOverrides = new Dictionary<string, MetarParser.ParsedMetar>(StringComparer.OrdinalIgnoreCase)
            {
                ["KTEST"] = new MetarParser.ParsedMetar("KTEST", 2000, [new MetarParser.CloudLayer(MetarParser.CloudCover.Broken, 2000)], 10.0),
            },
        };

        follower.Approach.HasReportedTrafficInSight = true;
        PhaseContext ctx = Ctx(follower, lookup: cs => cs == LeadCallsign ? lead : null, weather: weather);

        bool cancelled = AirborneFollowHelper.CheckLeadLifecycle(ctx);

        Assert.True(cancelled, "A BKN deck between follower and lead must break off the follow (lost visual).");
        Assert.Null(follower.Approach.FollowingCallsign);
        Assert.False(follower.Approach.HasReportedTrafficInSight, "The in-sight report is consumed with the follow — cancelling must clear it.");
    }

    /// <summary>
    /// A flight-visibility collapse below the gap to the lead also breaks the follow —
    /// fog is weather, exactly like the BKN deck above (AIM §5-5-11.a.3: the pilot must
    /// at all times have the airport or the preceding aircraft in sight). The gap here
    /// (~3.35 nm) exceeds the maintained range for 3SM (3 × 0.869 × 1.25 ≈ 3.26 nm).
    /// </summary>
    [Fact]
    public void CheckLeadLifecycle_Cancels_WhenVisibilityCollapsesBelowGap()
    {
        const string LeadCallsign = "LEAD";

        using IDisposable _ = NavigationDatabase.ScopedOverride(
            NavigationDatabase.ForTesting(
                airportPositions: new Dictionary<string, (double Lat, double Lon)>(StringComparer.OrdinalIgnoreCase) { ["KTEST"] = (37.0, -122.0) },
                runways: [DefaultRunway()]
            )
        );
        AircraftState follower = MakeAircraft(
            callsign: "FOLL",
            type: "C172",
            lat: 37.00,
            lon: -122.0,
            altitude: 3000,
            followingCallsign: LeadCallsign
        );
        AircraftState lead = MakeAircraft(callsign: LeadCallsign, type: "C172", lat: 37.00, lon: -121.93, altitude: 3000);

        var weather = new WeatherProfile
        {
            ParsedMetarOverrides = new Dictionary<string, MetarParser.ParsedMetar>(StringComparer.OrdinalIgnoreCase)
            {
                ["KTEST"] = new MetarParser.ParsedMetar("KTEST", null, [], 3.0),
            },
        };

        follower.Approach.HasReportedTrafficInSight = true;
        PhaseContext ctx = Ctx(follower, lookup: cs => cs == LeadCallsign ? lead : null, weather: weather);

        bool cancelled = AirborneFollowHelper.CheckLeadLifecycle(ctx);

        Assert.True(cancelled, "A visibility collapse below the gap to the lead must break off the follow (lost visual).");
        Assert.Null(follower.Approach.FollowingCallsign);
        Assert.False(follower.Approach.HasReportedTrafficInSight, "The in-sight report is consumed with the follow — cancelling must clear it.");
    }

    private static ApproachClearance MakeVisualClearance() =>
        new()
        {
            TransitionName = null,
            ApproachId = "VIS28",
            AirportCode = "KTEST",
            RunwayId = "28",
            FinalApproachCourse = new TrueHeading(280),
            Procedure = null,
        };

    /// <summary>
    /// AIM §5-5-11.a.3 case (a): a visual-approach follower that loses the lead while still
    /// holding the FIELD keeps a valid clearance (7110.65 §7-4-3.c.3 — the controller reassumes
    /// radar separation) and is authorized to proceed to the airport on its own. The leg freeze
    /// (<c>IsExtended</c>) exists for followers whose ONLY outstanding instruction was to follow;
    /// it must not fire here — freezing would orbit a downwind the aircraft is cleared to leave.
    /// </summary>
    [Fact]
    public void CheckLeadLifecycle_VisualApproachFieldHeld_CancelsWithoutLegFreeze()
    {
        const string LeadCallsign = "LEAD";

        using IDisposable _ = NavigationDatabase.ScopedOverride(
            NavigationDatabase.ForTesting(
                airportPositions: new Dictionary<string, (double Lat, double Lon)>(StringComparer.OrdinalIgnoreCase) { ["KTEST"] = (37.0, -122.0) },
                runways: [DefaultRunway()]
            )
        );
        AircraftState follower = MakeAircraft(
            callsign: "FOLL",
            type: "C172",
            lat: 37.00,
            lon: -122.0,
            altitude: 3000,
            followingCallsign: LeadCallsign
        );
        AircraftState lead = MakeAircraft(callsign: LeadCallsign, type: "C172", lat: 37.00, lon: -121.93, altitude: 3000);

        follower.Phases = new PhaseList { ActiveApproach = MakeVisualClearance() };
        var downwind = new DownwindPhase();
        follower.Phases.Add(downwind);
        follower.Phases.Start(CommandDispatcher.BuildMinimalContext(follower, ActiveRunways.Empty));
        follower.Approach.HasReportedFieldInSight = true;
        follower.Approach.HasReportedTrafficInSight = true;

        var weather = new WeatherProfile
        {
            ParsedMetarOverrides = new Dictionary<string, MetarParser.ParsedMetar>(StringComparer.OrdinalIgnoreCase)
            {
                ["KTEST"] = new MetarParser.ParsedMetar("KTEST", null, [], 3.0),
            },
        };

        PhaseContext ctx = Ctx(follower, lookup: cs => cs == LeadCallsign ? lead : null, weather: weather);

        bool cancelled = AirborneFollowHelper.CheckLeadLifecycle(ctx);

        Assert.True(cancelled);
        Assert.Null(follower.Approach.FollowingCallsign);
        Assert.False(follower.Approach.HasReportedTrafficInSight);
        Assert.False(downwind.IsExtended, "Field held: the visual continues on its own navigation — the leg must NOT freeze (§7-4-3.c.3).");
        Assert.True(follower.Approach.HasReportedFieldInSight, "The field report must survive a traffic-only loss.");
        Assert.NotNull(follower.Phases.ActiveApproach);
        Assert.Contains(follower.PendingWarnings, w => w.Contains("field in sight", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(follower.PendingWarnings, w => w.Contains("radar separation", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// AIM §5-5-11.a.3 case (c): a visual-approach follower that never held the field and now
    /// loses the lead has NOTHING in sight — the visual approach is no longer legal. Away from
    /// the runway (not committed) the pilot levels off, holds present heading, and requests
    /// vectors (7110.65 §7-4-1.a.2 puts the climb decision on ATC); the voided clearance must
    /// not silently resurrect.
    /// </summary>
    [Fact]
    public void CheckLeadLifecycle_VisualApproachFieldNeverHeld_EndsVisual()
    {
        const string LeadCallsign = "LEAD";

        using IDisposable _ = NavigationDatabase.ScopedOverride(
            NavigationDatabase.ForTesting(
                airportPositions: new Dictionary<string, (double Lat, double Lon)>(StringComparer.OrdinalIgnoreCase) { ["KTEST"] = (37.0, -122.0) },
                runways: [DefaultRunway()]
            )
        );
        AircraftState follower = MakeAircraft(
            callsign: "FOLL",
            type: "C172",
            lat: 37.00,
            lon: -122.0,
            altitude: 3000,
            followingCallsign: LeadCallsign
        );
        AircraftState lead = MakeAircraft(callsign: LeadCallsign, type: "C172", lat: 37.00, lon: -121.93, altitude: 3000);

        follower.Phases = new PhaseList { ActiveApproach = MakeVisualClearance() };
        follower.Phases.Add(new DownwindPhase());
        follower.Phases.Start(CommandDispatcher.BuildMinimalContext(follower, ActiveRunways.Empty));
        follower.Approach.HasReportedTrafficInSight = true;

        var weather = new WeatherProfile
        {
            ParsedMetarOverrides = new Dictionary<string, MetarParser.ParsedMetar>(StringComparer.OrdinalIgnoreCase)
            {
                ["KTEST"] = new MetarParser.ParsedMetar("KTEST", null, [], 3.0),
            },
        };

        PhaseContext ctx = Ctx(follower, lookup: cs => cs == LeadCallsign ? lead : null, weather: weather);

        bool cancelled = AirborneFollowHelper.CheckLeadLifecycle(ctx);

        Assert.True(cancelled);
        Assert.Null(follower.Approach.FollowingCallsign);
        Assert.Null(follower.Phases?.ActiveApproach);
        Assert.Equal(3000, follower.Targets.TargetAltitude);
        Assert.NotNull(follower.Targets.AssignedMagneticHeading);
        Assert.Contains(follower.PendingWarnings, w => w.Contains("unable the visual", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Same leg, but the lead has been told to EXTEND it (here Crosswind). The gap
    /// grows as the lead runs outbound — the controller deliberately holding the lead
    /// ahead in the sequence. The follow must survive, exactly as it does for any other
    /// growing gap (see <see cref="CheckLeadLifecycle_DoesNotCancel_WhenSameLegAndGapGrows"/>);
    /// the <c>IsExtended</c> flag additionally makes the lead flow-ahead for the
    /// leg-hold logic.
    /// </summary>
    [Fact]
    public void CheckLeadLifecycle_DoesNotCancel_WhenSameLegLeadExtended()
    {
        const string LeadCallsign = "LEAD";

        AircraftState follower = MakeAircraftOnPatternPhase<CrosswindPhase>(
            callsign: "FOLL",
            type: "C172",
            lat: 37.00,
            lon: -122.0,
            heading: 10,
            followingCallsign: LeadCallsign
        );
        AircraftState lead = MakeAircraftOnPatternPhase<CrosswindPhase>(callsign: LeadCallsign, type: "C172", lat: 37.00, lon: -121.99, heading: 10);
        ((CrosswindPhase)lead.Phases!.CurrentPhase!).IsExtended = true;

        bool cancelled = false;
        for (int i = 0; i < 35; i++)
        {
            // Lead runs outbound on its extended crosswind — gap grows monotonically.
            lead.Position = new LatLon(lead.Position.Lat + 0.001, lead.Position.Lon);
            PhaseContext ctx = Ctx(follower, lookup: cs => cs == LeadCallsign ? lead : null);
            if (AirborneFollowHelper.CheckLeadLifecycle(ctx))
            {
                cancelled = true;
                break;
            }
        }

        Assert.False(cancelled, "A follow must not cancel while the lead is extending its (same) pattern leg.");
        Assert.Equal(LeadCallsign, follower.Approach.FollowingCallsign);
    }

    // -------------------------------------------------------------------------
    // ShouldHoldForLeadSequencing: extend downwind to sequence behind an
    // ahead lead instead of turning base early and overtaking it.
    // -------------------------------------------------------------------------

    private static readonly LatLon SeqThreshold = new(37.0, -122.0);

    // Downwind axis = reciprocal of runway 28's 280° heading.
    private static readonly TrueHeading SeqDownwindHeading = new(100.0);

    // Pattern geometry for the sequencing gate: base turn 1.0 nm out along the downwind axis,
    // crosswind turn 1.0 nm the other way, 0.8 nm wide. The aircraft below sit ON the axis
    // (zero perpendicular offset), so a downwind follower's remaining path is its remaining
    // downwind plus a final of max(along-track, 1.0) nm.
    private static readonly PatternWaypoints SeqWaypoints = BuildSeqWaypoints();

    private static PatternWaypoints BuildSeqWaypoints()
    {
        LatLon baseTurn = GeoMath.ProjectPoint(SeqThreshold, SeqDownwindHeading, 1.0);
        LatLon crosswindTurn = GeoMath.ProjectPoint(SeqThreshold, SeqDownwindHeading.ToReciprocal(), 1.0);
        var offsetHeading = new TrueHeading(SeqDownwindHeading.Degrees + 90.0);
        LatLon downwindStart = GeoMath.ProjectPoint(crosswindTurn, offsetHeading, 0.8);
        LatLon abeam = GeoMath.ProjectPoint(SeqThreshold, offsetHeading, 0.8);
        return new PatternWaypoints
        {
            DepartureEndLat = crosswindTurn.Lat,
            DepartureEndLon = crosswindTurn.Lon,
            CrosswindTurnLat = crosswindTurn.Lat,
            CrosswindTurnLon = crosswindTurn.Lon,
            DownwindStartLat = downwindStart.Lat,
            DownwindStartLon = downwindStart.Lon,
            DownwindAbeamLat = abeam.Lat,
            DownwindAbeamLon = abeam.Lon,
            BaseTurnLat = baseTurn.Lat,
            BaseTurnLon = baseTurn.Lon,
            ThresholdLat = SeqThreshold.Lat,
            ThresholdLon = SeqThreshold.Lon,
            UpwindHeading = SeqDownwindHeading.ToReciprocal(),
            CrosswindHeading = offsetHeading,
            DownwindHeading = SeqDownwindHeading,
            BaseHeading = new TrueHeading(SeqDownwindHeading.Degrees - 90.0),
            FinalHeading = SeqDownwindHeading.ToReciprocal(),
            PatternAltitude = 1000,
            PatternSizeNm = 0.8,
            Direction = PatternDirection.Left,
        };
    }

    /// <summary>Lat/lon of a point at along-track distance <paramref name="alongTrackNm"/>
    /// from <see cref="SeqThreshold"/> along the downwind axis (larger = further out
    /// in the approach direction = further back in the landing sequence).</summary>
    private static (double Lat, double Lon) AtAlongTrack(double alongTrackNm)
    {
        LatLon p = GeoMath.ProjectPoint(SeqThreshold, SeqDownwindHeading, alongTrackNm);
        return (p.Lat, p.Lon);
    }

    private static AircraftState FollowerOnDownwindAt(double alongTrackNm, string? leadCallsign, string type = "C172")
    {
        (double lat, double lon) = AtAlongTrack(alongTrackNm);
        return MakeAircraftOnPatternPhase<DownwindPhase>(
            callsign: "FOLL",
            type: type,
            lat: lat,
            lon: lon,
            heading: SeqDownwindHeading.Degrees,
            followingCallsign: leadCallsign
        );
    }

    private static AircraftState LeadOnPhaseAt<TPhase>(double alongTrackNm, string type = "C172")
        where TPhase : Phase, new()
    {
        (double lat, double lon) = AtAlongTrack(alongTrackNm);
        return MakeAircraftOnPatternPhase<TPhase>(callsign: "LEAD", type: type, lat: lat, lon: lon, heading: 280);
    }

    [Fact]
    public void ShouldHoldForLeadSequencing_True_WhenLeadAheadOnFinal_AndUnderSpaced()
    {
        // Follower on Downwind 0.5 nm out; lead on Final 0.86 nm out (just rolled out
        // ahead, still forward of the follower's 3-9 line) → hold: the base leg would be
        // flown into it.
        AircraftState follower = FollowerOnDownwindAt(0.5, "LEAD");
        AircraftState lead = LeadOnPhaseAt<FinalApproachPhase>(0.86);
        PhaseContext ctx = Ctx(follower, lookup: cs => cs == "LEAD" ? lead : null);

        Assert.True(AirborneFollowHelper.ShouldHoldForLeadSequencing(ctx, SeqWaypoints));
    }

    [Fact]
    public void ShouldHoldForLeadSequencing_True_WhenLeadAheadOnBase()
    {
        AircraftState follower = FollowerOnDownwindAt(0.5, "LEAD");
        AircraftState lead = LeadOnPhaseAt<BasePhase>(0.9);
        PhaseContext ctx = Ctx(follower, lookup: cs => cs == "LEAD" ? lead : null);

        Assert.True(AirborneFollowHelper.ShouldHoldForLeadSequencing(ctx, SeqWaypoints));
    }

    [Fact]
    public void ShouldHoldForLeadSequencing_False_WhenFollowerAlreadyAdequatelyBehind()
    {
        // Follower has extended well downwind (2.5 nm out) while the lead is short final
        // (0.3 nm, aft of the 3-9 line). Follower ETA ≈ 100 s vs lead touchdown ≈ 12 s + 40 s
        // clearance, and it would roll out 2.2 nm behind → release, turn base.
        AircraftState follower = FollowerOnDownwindAt(2.5, "LEAD");
        AircraftState lead = LeadOnPhaseAt<FinalApproachPhase>(0.3);
        PhaseContext ctx = Ctx(follower, lookup: cs => cs == "LEAD" ? lead : null);

        Assert.False(AirborneFollowHelper.ShouldHoldForLeadSequencing(ctx, SeqWaypoints));
    }

    [Fact]
    public void ShouldHoldForLeadSequencing_True_WhenLeadPassed_ButRunwayNotClearInTime()
    {
        // Lead has passed (0.3 nm final, aft of the follower at 0.5 nm) but is crawling at
        // 40 kt: touchdown in ~27 s, clear at ~67 s, while the follower (1.5 nm of path less
        // the two corner cuts, at 90 kt) would cross the threshold at ~50 s → hold.
        AircraftState follower = FollowerOnDownwindAt(0.5, "LEAD");
        AircraftState lead = LeadOnPhaseAt<FinalApproachPhase>(0.3);
        lead.IndicatedAirspeed = 40;
        PhaseContext ctx = Ctx(follower, lookup: cs => cs == "LEAD" ? lead : null);

        Assert.True(AirborneFollowHelper.ShouldHoldForLeadSequencing(ctx, SeqWaypoints));
    }

    [Fact]
    public void ShouldHoldForLeadSequencing_False_WhenLeadPassed_AndFollowerArrivesAfterRunwayClear()
    {
        // Lead on 0.2 nm final (touchdown in ~11 s, clear at ~51 s); the follower, 2.0 nm out
        // and already past its base point, arrives at ~70 s and would roll out 1.8 nm behind →
        // release. This is the "traffic passed abeam, turn base now" case.
        AircraftState follower = FollowerOnDownwindAt(2.0, "LEAD");
        AircraftState lead = LeadOnPhaseAt<FinalApproachPhase>(0.2);
        PhaseContext ctx = Ctx(follower, lookup: cs => cs == "LEAD" ? lead : null);

        Assert.False(AirborneFollowHelper.ShouldHoldForLeadSequencing(ctx, SeqWaypoints));
    }

    [Fact]
    public void ShouldHoldForLeadSequencing_True_WhenJetLeadStillAirborneAtRollout_UnderSpaced()
    {
        // Follower already past its base point (3.0 nm out, rollout immediate). A jet lead at
        // 1.2 nm final lands ~31 s in, well before the follower's ~108 s arrival (clearance
        // satisfied), but at rollout the follower would be only 1.8 nm behind a still-airborne
        // jet — under the 3.0 nm jet trail → hold.
        AircraftState follower = FollowerOnDownwindAt(3.0, "LEAD");
        AircraftState lead = LeadOnPhaseAt<FinalApproachPhase>(1.2, type: "B738");
        lead.IndicatedAirspeed = 150;
        PhaseContext ctx = Ctx(follower, lookup: cs => cs == "LEAD" ? lead : null);

        Assert.True(AirborneFollowHelper.ShouldHoldForLeadSequencing(ctx, SeqWaypoints));
    }

    [Fact]
    public void ShouldHoldForLeadSequencing_False_WhenLeadIsPatternFlowBehind()
    {
        // Lead is on an EARLIER leg (Upwind) — it is trailing, not leading. The
        // base-turn hold must not fire; spacing for a trailing lead is the speed
        // path's concern.
        AircraftState follower = FollowerOnDownwindAt(0.5, "LEAD");
        AircraftState lead = LeadOnPhaseAt<UpwindPhase>(0.5);
        PhaseContext ctx = Ctx(follower, lookup: cs => cs == "LEAD" ? lead : null);

        Assert.False(AirborneFollowHelper.ShouldHoldForLeadSequencing(ctx, SeqWaypoints));
    }

    [Fact]
    public void ShouldHoldForLeadSequencing_False_WhenLeadOnSameLeg()
    {
        // Both on Downwind — only a strictly later leg counts as pattern-flow-ahead,
        // so a co-leg lead does not trigger the sequencing hold (same-leg spacing is
        // handled by the proximity / speed paths).
        AircraftState follower = FollowerOnDownwindAt(0.3, "LEAD");
        AircraftState lead = LeadOnPhaseAt<DownwindPhase>(0.9);
        PhaseContext ctx = Ctx(follower, lookup: cs => cs == "LEAD" ? lead : null);

        Assert.False(AirborneFollowHelper.ShouldHoldForLeadSequencing(ctx, SeqWaypoints));
    }

    [Fact]
    public void ShouldHoldForLeadSequencing_False_WhenNoFollowOrLeadMissing()
    {
        AircraftState noFollow = FollowerOnDownwindAt(0.5, leadCallsign: null);
        Assert.False(AirborneFollowHelper.ShouldHoldForLeadSequencing(Ctx(noFollow), SeqWaypoints));

        AircraftState orphan = FollowerOnDownwindAt(0.5, "GHOST");
        PhaseContext ctx = Ctx(orphan, lookup: _ => null);
        Assert.False(AirborneFollowHelper.ShouldHoldForLeadSequencing(ctx, SeqWaypoints));
    }

    [Fact]
    public void ShouldHoldForLeadSequencing_WiderHoldForJetLead()
    {
        // A jet lead wants 3.0 nm of trail vs 1.0 for a piston. Both leads are 0.3 nm
        // final; the follower is already past its base point 2.0 nm out, so it would roll
        // out 1.7 nm behind a lead that is still airborne at that instant: fine behind a
        // piston, too tight behind a jet.
        AircraftState followerBehindPiston = FollowerOnDownwindAt(2.0, "LEAD");
        AircraftState pistonLead = LeadOnPhaseAt<FinalApproachPhase>(0.3, type: "C172");
        PhaseContext pistonCtx = Ctx(followerBehindPiston, lookup: cs => cs == "LEAD" ? pistonLead : null);
        Assert.False(AirborneFollowHelper.ShouldHoldForLeadSequencing(pistonCtx, SeqWaypoints));

        AircraftState followerBehindJet = FollowerOnDownwindAt(2.0, "LEAD");
        AircraftState jetLead = LeadOnPhaseAt<FinalApproachPhase>(0.3, type: "B738");
        jetLead.IndicatedAirspeed = 150;
        PhaseContext jetCtx = Ctx(followerBehindJet, lookup: cs => cs == "LEAD" ? jetLead : null);
        Assert.True(AirborneFollowHelper.ShouldHoldForLeadSequencing(jetCtx, SeqWaypoints));
    }
}
