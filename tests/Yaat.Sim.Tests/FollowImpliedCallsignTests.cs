using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;

namespace Yaat.Sim.Tests;

/// <summary>
/// When a pilot has reported specific traffic in sight (RTIS/RTISF), a subsequent
/// bare FOLLOW should default to that last-reported callsign. Explicit FOLLOW {cs}
/// still overrides. If no RTIS has succeeded, bare FOLLOW fails clearly.
/// </summary>
[Collection("NavDbMutator")]
public sealed class FollowImpliedCallsignTests : IDisposable
{
    // KOAK: ~37.721, -122.221, elevation 9ft
    private const double AptLat = 37.721;
    private const double AptLon = -122.221;

    private readonly IDisposable _navDbScope;

    public FollowImpliedCallsignTests()
    {
        TestVnasData.EnsureInitialized();
        _navDbScope = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(DefaultRunway()));
    }

    public void Dispose() => _navDbScope.Dispose();

    private static RunwayInfo DefaultRunway() => TestRunwayFactory.Make(designator: "28", heading: 280, elevationFt: 0);

    private static AircraftState MakeVfrOwnship(string callsign = "OWN1")
    {
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "C172",
            FlightPlan = new AircraftFlightPlan { FlightRules = "VFR", Destination = "KOAK" },
            Position = new LatLon(37.75, AptLon),
            TrueHeading = new TrueHeading(180),
            TrueTrack = new TrueHeading(180),
            Altitude = 3000,
            IndicatedAirspeed = 90,
            Phases = new PhaseList(),
        };
        return ac;
    }

    private static AircraftState MakeLeader(string callsign, double lat = 37.73, double lon = AptLon)
    {
        return new AircraftState
        {
            Callsign = callsign,
            AircraftType = "C172",
            FlightPlan = new AircraftFlightPlan { FlightRules = "VFR", Destination = "KOAK" },
            Position = new LatLon(lat, lon),
            TrueHeading = new TrueHeading(180),
            TrueTrack = new TrueHeading(180),
            Altitude = 3000,
            IndicatedAirspeed = 90,
        };
    }

    // -------------------------------------------------------------------------
    // Parser
    // -------------------------------------------------------------------------

    [Fact]
    public void Parser_AcceptsBareFollow_ReturnsFollowCommandWithNullCallsign()
    {
        ParseResult<ParsedCommand> result = CommandParser.Parse("FOLLOW");

        Assert.True(result.IsSuccess, $"Expected parse success but got: {result.Reason}");
        FollowCommand cmd = Assert.IsType<FollowCommand>(result.Value);
        Assert.Null(cmd.TargetCallsign);
    }

    // -------------------------------------------------------------------------
    // Implied from RTIS / RTISF
    // -------------------------------------------------------------------------

    [Fact]
    public void BareFollow_AfterRtisSuccess_TargetsReportedCallsign()
    {
        AircraftState ownship = MakeVfrOwnship();
        AircraftState lead = MakeLeader("LEAD");
        DispatchContext ctx = TestDispatch.Context(Random.Shared, findAircraft: cs => cs == "LEAD" ? lead : null);

        CommandResult rtis = CommandDispatcher.Dispatch(new ReportTrafficInSightCommand("LEAD"), ownship, ctx);
        Assert.True(rtis.Success, $"RTIS setup failed: {rtis.Message}");
        Assert.Equal("LEAD", ownship.Approach.LastReportedTrafficCallsign);

        // Bare FOLLOW — no explicit callsign.
        CommandResult follow = CommandDispatcher.Dispatch(new FollowCommand(null, false), ownship, ctx);

        Assert.True(follow.Success, $"Expected bare FOLLOW to succeed but got: {follow.Message}");
        Assert.Equal("LEAD", ownship.Approach.FollowingCallsign);
    }

    [Fact]
    public void BareFollow_AfterRtisfSuccess_TargetsForcedCallsign()
    {
        AircraftState ownship = MakeVfrOwnship();
        DispatchContext ctx = TestDispatch.Context(Random.Shared);

        // RTISF bypasses live visual acquisition and force-sets the flag.
        CommandResult rtisf = CommandDispatcher.Dispatch(new ReportTrafficInSightForcedCommand("LEAD"), ownship, ctx);
        Assert.True(rtisf.Success);
        Assert.Equal("LEAD", ownship.Approach.LastReportedTrafficCallsign);

        CommandResult follow = CommandDispatcher.Dispatch(new FollowCommand(null, false), ownship, ctx);

        Assert.True(follow.Success, $"Expected bare FOLLOW to succeed after RTISF but got: {follow.Message}");
        Assert.Equal("LEAD", ownship.Approach.FollowingCallsign);
    }

    [Fact]
    public void BareFollowF_WhileRtisPending_TargetsPendingTraffic()
    {
        // RTIS soft-fails (target behind the south-bound ownship → not visually acquirable),
        // leaving a pending TrafficAcquisitionObservation but no stored callsign. A bare
        // FOLLOWF (force) must fold in that pending traffic instead of rejecting.
        AircraftState ownship = MakeVfrOwnship(); // heading 180 (south)
        AircraftState lead = MakeLeader("LEAD", lat: 37.80); // north of ownship → behind
        DispatchContext ctx = TestDispatch.Context(Random.Shared, findAircraft: cs => cs == "LEAD" ? lead : null);

        CommandResult rtis = CommandDispatcher.Dispatch(new ReportTrafficInSightCommand("LEAD"), ownship, ctx);
        Assert.True(rtis.Success, $"RTIS soft-fail setup failed: {rtis.Message}");
        Assert.False(ownship.Approach.HasReportedTrafficInSight);
        Assert.Null(ownship.Approach.LastReportedTrafficCallsign);
        Assert.Single(ownship.PendingObservations);

        // Bare FOLLOWF — no explicit callsign, force = true.
        CommandResult follow = CommandDispatcher.Dispatch(new FollowCommand(null, true), ownship, ctx);

        Assert.True(follow.Success, $"Expected bare FOLLOWF to fold in the pending RTIS but got: {follow.Message}");
        Assert.Equal("LEAD", ownship.Approach.FollowingCallsign);
        Assert.Empty(ownship.PendingObservations); // pending look-for-traffic superseded
    }

    /// <summary>
    /// The same fold-in, with speed work already queued: FOLLOW is <see cref="CommandDimension.Lateral"/>, so a
    /// pending "AT 5000 SPD 180" is not the follow's to cancel and must still be waiting at its trigger afterwards.
    /// </summary>
    [Fact]
    public void BareFollowF_WhileRtisPending_KeepsQueuedSpeedBlock()
    {
        AircraftState ownship = MakeVfrOwnship(); // heading 180 (south)
        AircraftState lead = MakeLeader("LEAD", lat: 37.80); // north of ownship → behind
        DispatchContext ctx = TestDispatch.Context(Random.Shared, findAircraft: cs => cs == "LEAD" ? lead : null);

        CommandResult queued = CommandDispatcher.DispatchCompound(
            new CompoundCommand([new ParsedBlock(new LevelCondition(5000), [new SpeedCommand(180)])]),
            ownship,
            ctx
        );
        Assert.True(queued.Success, $"AT 5000 SPD 180 setup failed: {queued.Message}");
        Assert.Single(ownship.Queue.Blocks);

        CommandResult rtis = CommandDispatcher.Dispatch(new ReportTrafficInSightCommand("LEAD"), ownship, ctx);
        Assert.True(rtis.Success, $"RTIS soft-fail setup failed: {rtis.Message}");
        Assert.Single(ownship.PendingObservations);

        CommandResult follow = CommandDispatcher.Dispatch(new FollowCommand(null, true), ownship, ctx);

        Assert.True(follow.Success, $"Expected bare FOLLOWF to fold in the pending RTIS but got: {follow.Message}");
        Assert.Equal("LEAD", ownship.Approach.FollowingCallsign);
        Assert.IsType<VfrFollowPhase>(ownship.Phases?.CurrentPhase);

        // The surviving block is the AT 5000 SPD 180 itself, still unfired at its trigger — not merely
        // "something with a trigger".
        CommandBlock survivor = Assert.Single(ownship.Queue.Blocks, b => b.Trigger is { Type: BlockTriggerType.ReachAltitude });
        Assert.False(survivor.IsApplied);
        SpeedCommand queuedSpeed = Assert.IsType<SpeedCommand>(Assert.Single(survivor.ParsedCommands!));
        Assert.Equal(180, queuedSpeed.Speed);
    }

    // -------------------------------------------------------------------------
    // Override
    // -------------------------------------------------------------------------

    [Fact]
    public void ExplicitFollow_OverridesStoredCallsign()
    {
        AircraftState ownship = MakeVfrOwnship();
        DispatchContext ctx = TestDispatch.Context(Random.Shared);

        CommandDispatcher.Dispatch(new ReportTrafficInSightForcedCommand("OTHER"), ownship, ctx);
        CommandDispatcher.Dispatch(new ReportTrafficInSightForcedCommand("LEAD"), ownship, ctx);
        Assert.Equal("LEAD", ownship.Approach.LastReportedTrafficCallsign);

        // Explicit callsign wins over the last one reported.
        CommandResult follow = CommandDispatcher.Dispatch(new FollowCommand("OTHER", false), ownship, ctx);

        Assert.True(follow.Success);
        Assert.Equal("OTHER", ownship.Approach.FollowingCallsign);
    }

    // -------------------------------------------------------------------------
    // Newer RTIS overrides older stored callsign
    // -------------------------------------------------------------------------

    [Fact]
    public void NewerRtisf_OverridesStoredCallsign_ForImpliedFollow()
    {
        AircraftState ownship = MakeVfrOwnship();
        DispatchContext ctx = TestDispatch.Context(Random.Shared);

        CommandDispatcher.Dispatch(new ReportTrafficInSightForcedCommand("LEAD1"), ownship, ctx);
        Assert.Equal("LEAD1", ownship.Approach.LastReportedTrafficCallsign);

        // Second RTISF with a different callsign must update the stored value.
        CommandDispatcher.Dispatch(new ReportTrafficInSightForcedCommand("LEAD2"), ownship, ctx);
        Assert.Equal("LEAD2", ownship.Approach.LastReportedTrafficCallsign);

        CommandResult follow = CommandDispatcher.Dispatch(new FollowCommand(null, false), ownship, ctx);

        Assert.True(follow.Success);
        Assert.Equal("LEAD2", ownship.Approach.FollowingCallsign);
    }

    // -------------------------------------------------------------------------
    // No prior RTIS — bare FOLLOW fails clearly
    // -------------------------------------------------------------------------

    [Fact]
    public void BareFollow_WithoutPriorRtis_RejectedByGate()
    {
        // No RTIS at all — the existing RTIS gate rejects before callsign resolution.
        // This preserves the older behavior and covers the common no-RTIS case.
        AircraftState ownship = MakeVfrOwnship();
        Assert.False(ownship.Approach.HasReportedTrafficInSight);
        Assert.Null(ownship.Approach.LastReportedTrafficCallsign);

        DispatchContext ctx = TestDispatch.Context(Random.Shared);
        CommandResult follow = CommandDispatcher.Dispatch(new FollowCommand(null, false), ownship, ctx);

        Assert.False(follow.Success);
        Assert.Contains("not in sight", follow.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(ownship.Approach.FollowingCallsign);
    }

    [Fact]
    public void BareFollow_WhenGatePassedButNoStoredCallsign_FailsWithSayCallsign()
    {
        // Edge case: HasReportedTrafficInSight is true but no callsign is stored.
        // Reachable via legacy snapshots (field added after release) or any code
        // path that sets the flag without populating the callsign.
        AircraftState ownship = MakeVfrOwnship();
        ownship.Approach.HasReportedTrafficInSight = true;
        ownship.Approach.LastReportedTrafficCallsign = null;

        DispatchContext ctx = TestDispatch.Context(Random.Shared);
        CommandResult follow = CommandDispatcher.Dispatch(new FollowCommand(null, false), ownship, ctx);

        Assert.False(follow.Success);
        Assert.Contains("say traffic callsign", follow.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(ownship.Approach.FollowingCallsign);
    }
}
