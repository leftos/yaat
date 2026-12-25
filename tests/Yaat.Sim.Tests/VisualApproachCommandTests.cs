using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Tests;

[Collection("NavDbMutator")]
public sealed class VisualApproachCommandTests : IDisposable
{
    private readonly IDisposable _navDbScope;

    public VisualApproachCommandTests()
    {
        TestVnasData.EnsureInitialized();
        _navDbScope = NavigationDatabase.ScopedOverride(MakeRunwayLookup());
    }

    public void Dispose() => _navDbScope.Dispose();

    // Runway 28R at OAK: heading 280°, threshold at (37.72, -122.22)
    private static RunwayInfo MakeRunway(string designator = "28R", double heading = 280)
    {
        return TestRunwayFactory.Make(
            designator: designator,
            airportId: "OAK",
            thresholdLat: 37.72,
            thresholdLon: -122.22,
            endLat: 37.73,
            endLon: -122.27,
            heading: heading,
            elevationFt: 9
        );
    }

    private static AircraftState MakeAircraft(
        double heading = 280,
        double altitude = 3000,
        double lat = 37.75,
        double lon = -122.35,
        string destination = "OAK"
    )
    {
        return new AircraftState
        {
            Callsign = "N123",
            AircraftType = "B738",
            TrueHeading = new TrueHeading(heading),
            TrueTrack = new TrueHeading(heading),
            Altitude = altitude,
            IndicatedAirspeed = 180,
            Position = new LatLon(lat, lon),
            FlightPlan = new AircraftFlightPlan { Destination = destination },
        };
    }

    private static NavigationDatabase MakeRunwayLookup(RunwayInfo? runway = null)
    {
        runway ??= MakeRunway();
        return TestNavDbFactory.WithRunways(runway);
    }

    private static DispatchContext Ctx(bool soloTrainingMode = false) => TestDispatch.Context(Random.Shared, soloTrainingMode: soloTrainingMode);

    // -------------------------------------------------------------------------
    // Straight-in (angle off ≤ 30°)
    // -------------------------------------------------------------------------

    [Fact]
    public void Cva_StraightInHeadingPastTheThreshold_JoinsTheDownwindAhead()
    {
        // Heading 280 along runway heading 280 → angle off = 0°, but the default position lies west of the 28R threshold:
        // past it, the final is behind the aircraft, so the visual is a pattern entry whatever the heading. The lead-in
        // entry lies behind, so none is flown: the downwind ahead is joined.
        AircraftState aircraft = MakeAircraft(heading: 280);
        aircraft.Approach.HasReportedFieldInSight = true;
        var cmd = new ClearedVisualApproachCommand("28R", null, null, null, false, null);
        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, aircraft, Ctx());

        Assert.True(result.Success);
        Assert.NotNull(aircraft.Phases);
        Assert.Contains("visual approach", result.Message);
        Assert.Equal("VIS28R", aircraft.Phases.ActiveApproach!.ApproachId);

        var phases = aircraft.Phases.Phases.Where(p => p.Status is PhaseStatus.Active or PhaseStatus.Pending).ToList();
        Assert.DoesNotContain(phases, p => p is PatternEntryPhase);
        Assert.IsType<DownwindPhase>(phases[0]);
        Assert.Contains(phases, p => p is FinalApproachPhase);
        Assert.Contains(phases, p => p is LandingPhase);
    }

    // -------------------------------------------------------------------------
    // Angled join (30°–90° off)
    // -------------------------------------------------------------------------

    [Fact]
    public void Cva_AngledHeadingPastTheThreshold_JoinsTheDownwindAhead()
    {
        // Heading 220° against runway heading 280° → 60° off, but past the 28R threshold: a pattern entry, no angled join.
        // The lead-in entry lies behind, so none is flown: the downwind ahead is joined.
        AircraftState aircraft = MakeAircraft(heading: 220);
        aircraft.Approach.HasReportedFieldInSight = true;
        var cmd = new ClearedVisualApproachCommand("28R", null, null, null, false, null);
        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, aircraft, Ctx());

        Assert.True(result.Success);
        var phases = aircraft.Phases!.Phases.Where(p => p.Status is PhaseStatus.Active or PhaseStatus.Pending).ToList();
        Assert.DoesNotContain(phases, p => p is PatternEntryPhase);
        Assert.IsType<DownwindPhase>(phases[0]);
        Assert.DoesNotContain(phases, p => p is ApproachNavigationPhase);
        Assert.Contains(phases, p => p is FinalApproachPhase);
    }

    // -------------------------------------------------------------------------
    // Pattern entry (> 90° off)
    // -------------------------------------------------------------------------

    [Fact]
    public void Cva_PatternEntry_CreatesDownwindBasePattern()
    {
        // Aircraft heading 100° toward runway heading 280° → 180° off
        AircraftState aircraft = MakeAircraft(heading: 100);
        aircraft.Approach.HasReportedFieldInSight = true;
        var cmd = new ClearedVisualApproachCommand("28R", null, null, null, false, null);
        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, aircraft, Ctx());

        Assert.True(result.Success);
        var phases = aircraft.Phases!.Phases.Where(p => p.Status is PhaseStatus.Active or PhaseStatus.Pending).ToList();
        Assert.Contains(phases, p => p is DownwindPhase);
        Assert.Contains(phases, p => p is BasePhase);
        Assert.Contains(phases, p => p is FinalApproachPhase);
    }

    // -------------------------------------------------------------------------
    // Field-in-sight gate (7110.65 §7-4-3)
    // -------------------------------------------------------------------------

    [Fact]
    public void Cva_Rejects_WhenFieldNotInSight()
    {
        // Plain CVA requires the pilot to have the airport in sight first (RFIS).
        AircraftState aircraft = MakeAircraft(heading: 280);
        Assert.False(aircraft.Approach.HasReportedFieldInSight);
        var cmd = new ClearedVisualApproachCommand("28R", null, null, null, false, null);
        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, aircraft, Ctx());

        Assert.False(result.Success);
        Assert.Contains("Field not in sight", result.Message);
        Assert.Null(aircraft.Phases);
    }

    [Fact]
    public void Cvaf_Succeeds_WithoutRfis()
    {
        // CVAF (forced) folds the RFISF in — no prior field-in-sight report needed.
        AircraftState aircraft = MakeAircraft(heading: 280);
        Assert.False(aircraft.Approach.HasReportedFieldInSight);
        var cmd = new ClearedVisualApproachCommand("28R", null, null, null, true, null);
        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, aircraft, Ctx());

        Assert.True(result.Success);
        Assert.Equal("VIS28R", aircraft.Phases!.ActiveApproach!.ApproachId);
    }

    [Fact]
    public void Cvaf_BlockedInSoloMode()
    {
        // CVAF is RPO-only, like RFISF/RTISF — solo students must use RFIS first.
        AircraftState aircraft = MakeAircraft(heading: 280);
        var cmd = new ClearedVisualApproachCommand("28R", null, null, null, true, null);
        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, aircraft, Ctx(soloTrainingMode: true));

        Assert.False(result.Success);
        Assert.Contains("RPO-only", result.Message);
        Assert.Null(aircraft.Phases);
    }

    // -------------------------------------------------------------------------
    // FOLLOW variant
    // -------------------------------------------------------------------------

    [Fact]
    public void Cva_WithFollow_SetsFollowingCallsign()
    {
        AircraftState aircraft = MakeAircraft(heading: 280);
        aircraft.Approach.HasReportedFieldInSight = true;
        aircraft.Approach.HasReportedTrafficInSight = true;
        var cmd = new ClearedVisualApproachCommand("28R", null, null, "UAL456", false, null);
        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, aircraft, Ctx());

        Assert.True(result.Success);
        Assert.Equal("UAL456", aircraft.Approach.FollowingCallsign);
        Assert.Contains("follow UAL456", result.Message);
    }

    /// <summary>
    /// 7110.65 §7-4-3.c.2: the pilot must report THE PRECEDING AIRCRAFT in sight — a report
    /// made about different traffic (e.g. a lead that has since landed) does not satisfy a
    /// follow clearance naming someone else. Mirrors the bare-FOLLOW identity gate.
    /// </summary>
    [Fact]
    public void Cva_WithFollow_RejectedWhenReportNamesDifferentTraffic()
    {
        AircraftState aircraft = MakeAircraft(heading: 280);
        aircraft.Approach.HasReportedFieldInSight = true;
        aircraft.Approach.HasReportedTrafficInSight = true;
        aircraft.Approach.LastReportedTrafficCallsign = "UAL456";

        var cmd = new ClearedVisualApproachCommand("28R", null, null, "DAL789", false, null);
        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, aircraft, Ctx());

        Assert.False(result.Success);
        Assert.Contains("RTIS", result.Message);
        Assert.Null(aircraft.Approach.FollowingCallsign);
    }

    // -------------------------------------------------------------------------
    // Traffic direction override
    // -------------------------------------------------------------------------

    [Fact]
    public void Cva_PatternEntry_RespectsTrafficDirection()
    {
        AircraftState aircraft = MakeAircraft(heading: 100);
        aircraft.Approach.HasReportedFieldInSight = true;
        var cmd = new ClearedVisualApproachCommand("28R", null, PatternDirection.Right, null, false, null);
        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, aircraft, Ctx());

        Assert.True(result.Success);
    }

    // -------------------------------------------------------------------------
    // Error: VFR aircraft (CVA is for IFR only)
    // -------------------------------------------------------------------------

    [Fact]
    public void Cva_VfrAircraft_Rejected()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.FlightPlan.FlightRules = "VFR";
        var cmd = new ClearedVisualApproachCommand("28R", null, null, null, false, null);
        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, aircraft, Ctx());

        Assert.False(result.Success);
        Assert.Contains("IFR", result.Message);
    }

    // -------------------------------------------------------------------------
    // Error: unknown runway
    // -------------------------------------------------------------------------

    [Fact]
    public void Cva_UnknownRunway_Fails()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.Approach.HasReportedFieldInSight = true;
        var cmd = new ClearedVisualApproachCommand("99L", null, null, null, false, null);
        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, aircraft, Ctx());

        Assert.False(result.Success);
        Assert.Contains("Unknown runway", result.Message);
    }

    // -------------------------------------------------------------------------
    // Speed restrictions cancelled
    // -------------------------------------------------------------------------

    [Fact]
    public void Cva_CancelsExplicitSpeedRestriction()
    {
        // FinalApproachPhase sets its own speed target on start, so we verify
        // the explicit 210kt assignment is gone (replaced by phase speed, not 210)
        AircraftState aircraft = MakeAircraft(heading: 280);
        aircraft.Approach.HasReportedFieldInSight = true;
        aircraft.Targets.TargetSpeed = 210;
        var cmd = new ClearedVisualApproachCommand("28R", null, null, null, false, null);
        ApproachCommandHandler.TryClearedVisualApproach(cmd, aircraft, Ctx());

        Assert.NotEqual(210, aircraft.Targets.TargetSpeed);
    }

    // -------------------------------------------------------------------------
    // Visual state cleared on new approach
    // -------------------------------------------------------------------------

    [Fact]
    public void Cva_ClearsStaleFollowButKeepsGatingFieldReport()
    {
        AircraftState aircraft = MakeAircraft(heading: 280);
        aircraft.Approach.HasReportedFieldInSight = true;
        aircraft.Approach.HasReportedTrafficInSight = true;
        aircraft.Approach.FollowingCallsign = "OLD123";

        var cmd = new ClearedVisualApproachCommand("28R", null, null, null, false, null);
        ApproachCommandHandler.TryClearedVisualApproach(cmd, aircraft, Ctx());

        // The field report is what the CVA gate consumed — it survives as the clearance basis
        // (AIM §5-5-11.a.3). The stale follow and its traffic report do not carry into a
        // clearance that isn't following anyone.
        Assert.True(aircraft.Approach.HasReportedFieldInSight);
        Assert.False(aircraft.Approach.HasReportedTrafficInSight);
        Assert.Null(aircraft.Approach.FollowingCallsign);
    }

    // -------------------------------------------------------------------------
    // RFIS / RTIS commands
    // -------------------------------------------------------------------------

    [Fact]
    public void ReportFieldInSight_WhenFieldSeen_AddsReadback()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.Approach.HasReportedFieldInSight = true;

        CommandResult result = CommandDispatcher.Dispatch(new ReportFieldInSightCommand(), aircraft, TestDispatch.Context(Random.Shared));
        Assert.True(result.Success);
        // Field acquisition routes through PendingPilotReadbacks (SAY channel) — gates the visual approach.
        Assert.Equal("field in sight.", Assert.Single(aircraft.PendingPilotReadbacks));
    }

    // Soft-fail behavior (visual reasons) and hard-fail (no destination / not in
    // nav database) are exhaustively covered in RfisSoftFailLookingTests and
    // ReportInSightTests using a real NavDb. The scoped runway-only NavDb used
    // here cannot exercise the airport visual-acquisition path.

    [Fact]
    public void ReportTrafficInSight_WhenTrafficSeen_AddsReadback()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.Approach.HasReportedTrafficInSight = true;
        // Re-confirming the same in-sight traffic takes the fast-path echo without re-running
        // acquisition (a different callsign would fall through to validation + acquisition).
        aircraft.Approach.LastReportedTrafficCallsign = "UAL456";

        CommandResult result = CommandDispatcher.Dispatch(new ReportTrafficInSightCommand("UAL456"), aircraft, TestDispatch.Context(Random.Shared));
        Assert.True(result.Success);
        // Traffic acquisition routes through PendingPilotReadbacks (SAY channel).
        Assert.Equal("traffic (UAL456) in sight.", Assert.Single(aircraft.PendingPilotReadbacks));
    }

    [Fact]
    public void ReportTrafficInSight_WhenNotSeen_Fails()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.Approach.HasReportedTrafficInSight = false;

        CommandResult result = CommandDispatcher.Dispatch(new ReportTrafficInSightCommand(null), aircraft, TestDispatch.Context(Random.Shared));
        Assert.False(result.Success);
    }
}
