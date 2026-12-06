using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.Helpers.FollowTestHelpers;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// FOLLOW issued to a follower on an instrument approach when the lead is landing a different runway at the
/// same airport (OAK's 28L/28R pair): FOLLOW sequences arrivals onto one runway, and a re-sequence onto the
/// parallel from mid-approach is a maneuver the pilot does not expect (7110.65 §7-4-3.c.2; AIM §4-3-5).
///
/// A filed IFR follower is refused inside and outside the final approach fix — its approach is not a practice
/// one, so the controller vectors a re-sequence. A VFR follower, or one with no flight plan at all, is refused
/// inside the FAF only: established on the final, within <see cref="AirborneFollowHelper.OnFinalMaxCrossTrackNm"/>
/// of the extended centreline, at or inside the smaller of the published FAF distance and 5 NM (7110.65
/// §5-7-1.b.4's "inside the final approach fix on final"). Outside it, or off the final (abeam, on a feeder),
/// the follow falls through to the existing re-sequence onto the lead's runway. A lead on the follower's own
/// runway is not this refusal, and a lead on the ground takes the existing ground refusal first. A refusal
/// leaves the approach, its landing clearance and the follow untouched.
/// </summary>
public class FollowApproachCrossRunwayTests(ITestOutputHelper output)
{
    private const string Leader = "LEAD1";
    private const string Follower = "FOLL1";

    /// <summary>How far inside and outside the FAF boundary the positioned followers sit.</summary>
    private const double LimitOffsetNm = 1.0;

    private const string CrossRunwayText = $"Unable, on approach for runway 28R, {Leader} is landing runway 28L, request vectors";

    private SimulationEngine BuildEngine()
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).EnableCategory("CommandDispatcher", LogLevel.Debug).InitializeSimLog();

        return new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
    }

    /// <summary>The ground layout the engine hands the dispatcher for <paramref name="rwy"/>'s airport, for the threshold displacement.</summary>
    private static AirportGroundLayout? LayoutFor(RunwayInfo rwy) => new TestAirportGroundData().GetLayout(rwy.AirportId);

    /// <summary><paramref name="rwy"/>'s published threshold displacement, in nm (0 with no layout for its airport).</summary>
    private static double DisplacementNm(RunwayInfo rwy) => LandingThreshold.DisplacementFt(rwy, LayoutFor(rwy)) / GeoMath.FeetPerNm;

    /// <summary>
    /// The inside-the-FAF limit the dispatcher computes for <paramref name="rwy"/>: the smaller of its published
    /// FAF distance and 5 NM, read from whichever gate table is in scope. The KOAK cases run unscoped, where the
    /// process table holds no KOAK entry and every limit is the 5 NM ceiling; the published-FAF case scopes the real
    /// CIFP and takes FAT 29R's published distance instead.
    /// </summary>
    private static double FafLimit(RunwayInfo rwy) =>
        ApproachGateDatabase.InsideFafLimitNm(ApproachGateDatabase.GetFafDistanceNm(rwy.AirportId, rwy.Designator, DisplacementNm(rwy)));

    /// <summary>FAT's <paramref name="designator"/> runway: the published-FAF case's field, where the FAF is inside five miles.</summary>
    private static RunwayInfo Fat(string designator) =>
        NavigationDatabase.Instance.GetRunway("FAT", designator) ?? throw new InvalidOperationException($"FAT {designator} missing from navdata");

    /// <summary>
    /// The cross-runway refusal for a follower landing <paramref name="followerRwy"/> and a lead landing <paramref name="leadRwy"/>.
    /// </summary>
    private static string CrossRunwayTextFor(RunwayInfo followerRwy, RunwayInfo leadRwy) =>
        $"Unable, on approach for runway {followerRwy.Designator}, {Leader} is landing runway {leadRwy.Designator}, request vectors";

    /// <summary>A point whose along-final distance to the <em>landing</em> threshold is <paramref name="alongNm"/> nm.</summary>
    private static LatLon OnFinalAt(RunwayInfo rwy, double alongNm) => OffFinal(rwy, alongNm - DisplacementNm(rwy), 0);

    /// <summary>A lead in <paramref name="runway"/>'s downwind circuit, positioned by <paramref name="position"/>.</summary>
    private static AircraftState AddCircuitLead(SimulationEngine engine, RunwayInfo runway, LatLon position)
    {
        AircraftState lead = MakeVfr(Leader, position, runway.TrueHeading.ToReciprocal(), 1000);
        engine.World.AddAircraft(lead);
        lead.Phases = new PhaseList { AssignedRunway = runway, TrafficDirection = PatternDirection.Right };
        lead.Phases.Add(new DownwindPhase());
        lead.Phases.Add(new BasePhase());
        lead.Phases.Add(new FinalApproachPhase());
        lead.Phases.Add(new LandingPhase());
        return lead;
    }

    /// <summary>A VFR lead on <paramref name="rwy"/>'s final, <paramref name="alongNm"/> out.</summary>
    private static AircraftState AddFinalLead(SimulationEngine engine, RunwayInfo rwy, double alongNm)
    {
        AircraftState lead = MakeVfr(Leader, OffFinal(rwy, alongNm, 0), rwy.TrueHeading, 900);
        engine.World.AddAircraft(lead);
        lead.Phases = new PhaseList { AssignedRunway = rwy };
        lead.Phases.Add(new FinalApproachPhase());
        lead.Phases.Add(new LandingPhase());
        return lead;
    }

    /// <summary>A lead on 28L's final, <paramref name="alongNm"/> out: the parallel to the follower's 28R.</summary>
    private static AircraftState AddParallelFinalLead(SimulationEngine engine, double alongNm) => AddFinalLead(engine, Oak("28L"), alongNm);

    /// <summary>A lead on 28R's final, <paramref name="alongNm"/> out: the follower's own runway.</summary>
    private static AircraftState AddSameRunwayFinalLead(SimulationEngine engine, double alongNm) => AddFinalLead(engine, Oak("28R"), alongNm);

    /// <summary>A lead on the ground at 28L's threshold, assigned to 28L.</summary>
    private static AircraftState AddGroundParallelLead(SimulationEngine engine)
    {
        RunwayInfo rwy = Oak("28L");
        AircraftState lead = MakeVfr(Leader, new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude), rwy.TrueHeading, rwy.ElevationFt);
        lead.IsOnGround = true;
        lead.IndicatedAirspeed = 0;
        engine.World.AddAircraft(lead);
        lead.Phases = new PhaseList { AssignedRunway = rwy };
        return lead;
    }

    /// <summary>
    /// A follower intercepting <paramref name="rwy"/>'s final, its along-final distance to the landing threshold
    /// <paramref name="alongNm"/> nm and <paramref name="crossNm"/> nm right of the extended centreline (0 puts it on
    /// the final approach course line), turned onto the intercept heading off it so the offset closes rather than flying
    /// parallel, cleared to land.
    /// </summary>
    private static AircraftState AddApproachFollowerAt(SimulationEngine engine, RunwayInfo rwy, double alongNm, double crossNm)
    {
        LatLon position = (Math.Abs(crossNm) < 1e-9) ? OnFinalAt(rwy, alongNm) : OffFinal(rwy, alongNm - DisplacementNm(rwy), crossNm);
        AircraftState follower = MakeVfr(Follower, position, InterceptHeading(rwy, crossNm), 900);
        follower.Approach.HasReportedTrafficInSight = true;
        engine.World.AddAircraft(follower);
        follower.Phases = new PhaseList
        {
            AssignedRunway = rwy,
            LandingClearance = ClearanceType.ClearedToLand,
            ClearedRunwayId = rwy.Designator,
        };
        follower.Phases.Add(
            new InterceptCoursePhase
            {
                FinalApproachCourse = rwy.TrueHeading,
                ThresholdLat = rwy.ThresholdLatitude,
                ThresholdLon = rwy.ThresholdLongitude,
                AssignedInterceptHeading = null,
            }
        );
        follower.Phases.Add(new FinalApproachPhase());
        follower.Phases.Add(new LandingPhase());
        follower.Phases.Start(CommandDispatcher.BuildMinimalContext(follower, ActiveRunways.Empty));
        Assert.IsType<InterceptCoursePhase>(follower.Phases.CurrentPhase);
        return follower;
    }

    /// <summary>
    /// A VFR follower on an approach's fix sequence, established on the 28R final <paramref name="alongNm"/> nm from the
    /// landing threshold, its one fix further in on the centreline, cleared to land. The chain is left unstarted, as
    /// <see cref="FollowSequenceRefusalTests.AddApproachNavigationFollower"/> does: the current phase is the fixes either way.
    /// </summary>
    private static AircraftState AddApproachNavFollowerOnFinal(SimulationEngine engine, RunwayInfo rwy, double alongNm)
    {
        LatLon fix = OnFinalAt(rwy, Math.Max(alongNm - 2.0, 0.5));
        AircraftState follower = MakeVfr(Follower, OnFinalAt(rwy, alongNm), rwy.TrueHeading, 900);
        follower.Approach.HasReportedTrafficInSight = true;
        engine.World.AddAircraft(follower);
        follower.Phases = new PhaseList
        {
            AssignedRunway = rwy,
            LandingClearance = ClearanceType.ClearedToLand,
            ClearedRunwayId = rwy.Designator,
        };
        follower.Phases.Add(new ApproachNavigationPhase { Fixes = [new ApproachFix("FIX", fix.Lat, fix.Lon)] });
        follower.Phases.Add(new FinalApproachPhase());
        follower.Phases.Add(new LandingPhase());
        return follower;
    }

    /// <summary>The follower's state before FOLLOW, to prove a refusal leaves it untouched.</summary>
    private sealed record FollowerState(PhaseList? Phases, Phase? Current, int PhaseCount, ClearanceType? Clearance, string? ClearedRunwayId);

    private static FollowerState Capture(AircraftState ac) =>
        new(ac.Phases, ac.Phases?.CurrentPhase, ac.Phases?.Phases.Count ?? 0, ac.Phases?.LandingClearance, ac.Phases?.ClearedRunwayId);

    private CommandResult Send(SimulationEngine engine, string command)
    {
        CommandResult result = engine.SendCommand(Follower, command);
        output.WriteLine($"{command}: success={result.Success} — {result.Message}");
        return result;
    }

    /// <summary>Prints the inside-the-FAF limit and the follower's along-final distance to the landing threshold.</summary>
    private void LogLimit(AircraftState follower)
    {
        RunwayInfo rwy = follower.Phases!.AssignedRunway!;
        double alongNm = AirborneFollowHelper.AlongFinalNm(follower.Position, rwy) + DisplacementNm(rwy);
        output.WriteLine(
            $"{rwy.Designator} limit {FafLimit(rwy):F2} nm; follower along-final {alongNm:F2} nm, displacement {DisplacementNm(rwy):F3} nm"
        );
    }

    private static void AssertRefusedUnchanged(AircraftState follower, FollowerState before, CommandResult result) =>
        AssertRefusedUnchanged(follower, before, result, CrossRunwayText);

    private static void AssertRefusedUnchanged(AircraftState follower, FollowerState before, CommandResult result, string expected)
    {
        Assert.False(result.Success, result.Message);
        Assert.Equal(expected, result.Message);
        Assert.Equal(before, Capture(follower));
        Assert.Null(follower.Approach.FollowingCallsign);
    }

    /// <summary>Files <paramref name="aircraft"/> IFR: a flight plan that is not VFR, the codebase's IFR test.</summary>
    private static void AsIfr(AircraftState aircraft)
    {
        aircraft.FlightPlan.HasFlightPlan = true;
        aircraft.FlightPlan.FlightRules = "IFR";
    }

    /// <summary>An aircraft with no filed flight plan and no flight rules — neither IFR nor VFR.</summary>
    private static void AsUnfiled(AircraftState aircraft)
    {
        aircraft.FlightPlan.HasFlightPlan = false;
        aircraft.FlightPlan.FlightRules = "";
    }

    // ─── IFR: refused inside and outside the FAF ───

    [Fact]
    public void IfrFollowerOnIntercept_LeadLandingOtherRunway_OutsideFaf_IsRefused()
    {
        SimulationEngine engine = BuildEngine();
        RunwayInfo rwy = Oak("28R");
        AircraftState follower = AddApproachFollowerAt(engine, rwy, FafLimit(rwy) + LimitOffsetNm, ApproachFollowerCrossNm);
        AsIfr(follower);
        AddParallelFinalLead(engine, 2.0);
        FollowerState before = Capture(follower);
        LogLimit(follower);

        CommandResult result = Send(engine, $"FOLLOW {Leader}");

        AssertRefusedUnchanged(follower, before, result);
    }

    [Fact]
    public void IfrFollowerOnIntercept_LeadLandingOtherRunway_InsideFaf_IsRefused()
    {
        SimulationEngine engine = BuildEngine();
        RunwayInfo rwy = Oak("28R");
        AircraftState follower = AddApproachFollowerAt(engine, rwy, FafLimit(rwy) - LimitOffsetNm, ApproachFollowerCrossNm);
        AsIfr(follower);
        AddParallelFinalLead(engine, 2.0);
        FollowerState before = Capture(follower);
        LogLimit(follower);

        CommandResult result = Send(engine, $"FOLLOW {Leader}");

        AssertRefusedUnchanged(follower, before, result);
    }

    [Fact]
    public void IfrFollowerOnApproachNav_LeadLandingOtherRunway_IsRefused()
    {
        SimulationEngine engine = BuildEngine();
        AircraftState follower = FollowSequenceRefusalTests.AddApproachNavigationFollower(engine);
        AsIfr(follower);
        AddParallelFinalLead(engine, 2.0);
        FollowerState before = Capture(follower);
        LogLimit(follower);

        CommandResult result = Send(engine, $"FOLLOW {Leader}");

        AssertRefusedUnchanged(follower, before, result);
    }

    // ─── VFR: refused inside the FAF, re-sequenced outside it ───

    [Fact]
    public void VfrFollowerOnApproach_LeadLandingOtherRunway_InsideFaf_IsRefused()
    {
        SimulationEngine engine = BuildEngine();
        RunwayInfo rwy = Oak("28R");
        AircraftState follower = AddApproachFollowerAt(engine, rwy, FafLimit(rwy) - LimitOffsetNm, 0);
        AddParallelFinalLead(engine, 2.0);
        FollowerState before = Capture(follower);
        LogLimit(follower);

        CommandResult result = Send(engine, $"FOLLOW {Leader}");

        AssertRefusedUnchanged(follower, before, result);
    }

    [Fact]
    public void VfrFollowerOnApproachNav_LeadLandingOtherRunway_InsideFaf_IsRefused()
    {
        SimulationEngine engine = BuildEngine();
        RunwayInfo rwy = Oak("28R");
        AircraftState follower = AddApproachNavFollowerOnFinal(engine, rwy, FafLimit(rwy) - LimitOffsetNm);
        AddParallelFinalLead(engine, 2.0);
        FollowerState before = Capture(follower);
        LogLimit(follower);

        CommandResult result = Send(engine, $"FOLLOW {Leader}");

        AssertRefusedUnchanged(follower, before, result);
    }

    [Fact]
    public void VfrFollowerOnApproach_LeadLandingOtherRunway_OutsideFaf_IsResequenced()
    {
        SimulationEngine engine = BuildEngine();
        RunwayInfo rwy = Oak("28R");
        AircraftState follower = AddApproachFollowerAt(engine, rwy, FafLimit(rwy) + LimitOffsetNm, 0);
        RunwayInfo parallel = Oak("28L");
        AddCircuitLead(engine, parallel, OffFinal(parallel, -1.0, 1.0));
        LogLimit(follower);

        CommandResult result = Send(engine, $"FOLLOW {Leader}");

        Assert.True(result.Success, result.Message);
        Assert.Equal(Leader, follower.Approach.FollowingCallsign);
        Assert.Equal("28L", follower.Phases!.AssignedRunway?.Designator);
        Assert.IsNotType<InterceptCoursePhase>(follower.Phases.CurrentPhase);
    }

    /// <summary>The common case: a practice ILS 28R outside the FAF told to follow traffic on the 28L final.</summary>
    [Fact]
    public void VfrFollowerOnApproach_LeadOnParallelFinal_OutsideFaf_IsResequenced()
    {
        SimulationEngine engine = BuildEngine();
        RunwayInfo rwy = Oak("28R");
        AircraftState follower = AddApproachFollowerAt(engine, rwy, FafLimit(rwy) + LimitOffsetNm, 0);
        AddParallelFinalLead(engine, 2.0);
        LogLimit(follower);

        CommandResult result = Send(engine, $"FOLLOW {Leader}");

        Assert.True(result.Success, result.Message);
        Assert.Equal(Leader, follower.Approach.FollowingCallsign);
        Assert.Equal("28L", follower.Phases!.AssignedRunway?.Designator);
        Assert.IsNotType<InterceptCoursePhase>(follower.Phases.CurrentPhase);
    }

    /// <summary>Abeam the final, inside the limit by distance but several miles off the centreline: not on final, so outside.</summary>
    [Fact]
    public void VfrFollowerOnIntercept_AbeamFinal_IsNotInsideFaf()
    {
        SimulationEngine engine = BuildEngine();
        RunwayInfo rwy = Oak("28R");
        AircraftState follower = AddApproachFollowerAt(engine, rwy, FafLimit(rwy) - LimitOffsetNm, 3.0);
        RunwayInfo parallel = Oak("28L");
        AddCircuitLead(engine, parallel, OffFinal(parallel, -1.0, 1.0));
        LogLimit(follower);

        CommandResult result = Send(engine, $"FOLLOW {Leader}");

        Assert.DoesNotContain("is landing runway", result.Message, StringComparison.Ordinal);
        Assert.True(result.Success, result.Message);
        Assert.Equal(Leader, follower.Approach.FollowingCallsign);
    }

    /// <summary>
    /// A VFR follower one nm inside FAT 29R's published FAF (STORI, 4.37 nm) with the real CIFP scoped in: the dispatcher's limit
    /// is that distance rather than the five-mile ceiling, so a lead landing the parallel 29L is refused with the same wording.
    /// OAK's runways carry no published FAF, so only the scoped table reaches this branch.
    /// </summary>
    [Fact]
    public void VfrFollowerInsideAPublishedFaf_LeadLandingOtherRunway_IsRefused()
    {
        using IDisposable _ = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        SimulationEngine engine = BuildEngine();
        RunwayInfo rwy = Fat("29R");
        RunwayInfo parallel = Fat("29L");
        Assert.Equal("STORI", ApproachPublishedFafTests.Cifp.Value.FafFixes[("FAT", "29R")]);
        double limit = FafLimit(rwy);
        Assert.True(limit < ApproachGateDatabase.InsideFafCeilingNm, $"FAT 29R published FAF is {limit:F2} nm, not inside the five-mile ceiling");
        AircraftState follower = AddApproachFollowerAt(engine, rwy, limit - LimitOffsetNm, 0);
        AddFinalLead(engine, parallel, 2.0);
        FollowerState before = Capture(follower);
        LogLimit(follower);

        CommandResult result = Send(engine, $"FOLLOW {Leader}");

        AssertRefusedUnchanged(follower, before, result, CrossRunwayTextFor(rwy, parallel));
    }

    /// <summary>
    /// A VFR follower halfway between FAT 29R's published FAF (STORI, 4.37 nm) and the five-mile ceiling, with the real CIFP
    /// scoped in: outside the published FAF, so the cross-runway refusal does not fire and the follow is accepted. Without the
    /// scope the ceiling alone would call this inside and refuse it, which is what makes the scoped case a proof.
    /// </summary>
    [Fact]
    public void VfrFollowerOutsideAPublishedFafInsideFiveMiles_LeadLandingOtherRunway_IsAccepted()
    {
        using IDisposable _ = ApproachGateDatabase.ScopedOverride(ApproachPublishedFafTests.Cifp.Value);
        SimulationEngine engine = BuildEngine();
        RunwayInfo rwy = Fat("29R");
        RunwayInfo parallel = Fat("29L");
        double limit = FafLimit(rwy);
        Assert.True(limit < ApproachGateDatabase.InsideFafCeilingNm, $"FAT 29R published FAF is {limit:F2} nm, not inside the five-mile ceiling");
        AircraftState follower = AddApproachFollowerAt(engine, rwy, (limit + ApproachGateDatabase.InsideFafCeilingNm) / 2.0, 0);
        double alongNm = AirborneFollowHelper.AlongFinalNm(follower.Position, rwy) + DisplacementNm(rwy);
        Assert.True(alongNm < ApproachGateDatabase.InsideFafCeilingNm, $"follower is {alongNm:F2} nm out, not inside five miles");
        AddFinalLead(engine, parallel, 2.0);
        LogLimit(follower);

        CommandResult result = Send(engine, $"FOLLOW {Leader}");

        Assert.True(result.Success, result.Message);
        Assert.Equal(Leader, follower.Approach.FollowingCallsign);
    }

    // ─── A lead on the follower's own runway is not this refusal ───

    [Fact]
    public void FollowerOnApproach_SameRunwayLead_IsNotRefusedAsCrossRunway()
    {
        SimulationEngine engine = BuildEngine();
        RunwayInfo rwy = Oak("28R");
        AircraftState follower = AddApproachFollowerAt(engine, rwy, FafLimit(rwy) - LimitOffsetNm, 0);
        AddSameRunwayFinalLead(engine, 1.5);
        LogLimit(follower);

        CommandResult result = Send(engine, $"FOLLOW {Leader}");

        Assert.DoesNotContain("is landing runway", result.Message, StringComparison.Ordinal);
        Assert.True(result.Success, result.Message);
        Assert.Equal(Leader, follower.Approach.FollowingCallsign);
    }

    // ─── Chain order: a ground lead takes the ground refusal ───

    [Fact]
    public void FollowerOnApproach_GroundLeadOnOtherRunway_GetsTheGroundRefusal()
    {
        SimulationEngine engine = BuildEngine();
        RunwayInfo rwy = Oak("28R");
        AircraftState follower = AddApproachFollowerAt(engine, rwy, FafLimit(rwy) - LimitOffsetNm, 0);
        AsIfr(follower);
        AddGroundParallelLead(engine);
        FollowerState before = Capture(follower);
        LogLimit(follower);

        CommandResult result = Send(engine, $"FOLLOW {Leader}");

        Assert.False(result.Success, result.Message);
        Assert.Equal($"Unable, {Leader} is on the ground", result.Message);
        Assert.Equal(before, Capture(follower));
        Assert.Null(follower.Approach.FollowingCallsign);
    }

    // ─── No flight plan: VFR treatment ───

    [Fact]
    public void FollowerOnApproach_NoFlightPlan_IsTreatedAsVfr()
    {
        SimulationEngine engine = BuildEngine();
        RunwayInfo rwy = Oak("28R");
        AircraftState follower = AddApproachFollowerAt(engine, rwy, FafLimit(rwy) + LimitOffsetNm, 0);
        AsUnfiled(follower);
        RunwayInfo parallel = Oak("28L");
        AddCircuitLead(engine, parallel, OffFinal(parallel, -1.0, 1.0));
        LogLimit(follower);

        CommandResult result = Send(engine, $"FOLLOW {Leader}");

        Assert.DoesNotContain("is landing runway", result.Message, StringComparison.Ordinal);
        Assert.True(result.Success, result.Message);
        Assert.Equal(Leader, follower.Approach.FollowingCallsign);
    }

    // ─── A pattern follower re-sequenced onto another runway: the voided clearance is announced ───

    /// <summary>
    /// A follower on the 28R right downwind, 1 nm short of the base turn, lead in sight, cleared to land 28R when
    /// <paramref name="clearedToLand"/>.
    /// </summary>
    private static AircraftState AddDownwindFollower(SimulationEngine engine, bool clearedToLand)
    {
        RunwayInfo rwy = Oak("28R");
        AircraftState follower = MakeVfr(Follower, OffFinal(rwy, 1.0, 1.0), rwy.TrueHeading.ToReciprocal(), 1000);
        follower.Approach.HasReportedTrafficInSight = true;
        engine.World.AddAircraft(follower);
        List<Phase> circuit = PatternBuilder.BuildCircuit(
            new PatternCircuitRequest
            {
                Runway = rwy,
                Category = AircraftCategory.Piston,
                AircraftType = follower.AircraftType,
                WindSpeedKt = 0,
                Direction = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                TouchAndGo = false,
                FinalDistanceNm = null,
                PatternSizeNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = NavigationDatabase.Instance.GetRunways("KOAK"),
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        follower.Phases = new PhaseList { AssignedRunway = rwy, TrafficDirection = PatternDirection.Right };
        foreach (Phase phase in circuit)
        {
            follower.Phases.Add(phase);
        }

        follower.Phases.Start(CommandDispatcher.BuildMinimalContext(follower, ActiveRunways.Empty));
        DownwindPhase downwind = Assert.IsType<DownwindPhase>(follower.Phases.CurrentPhase);
        PatternWaypoints wp = downwind.Waypoints!;
        follower.Position = GeoMath.ProjectPoint(new LatLon(wp.BaseTurnLat, wp.BaseTurnLon), wp.DownwindHeading.ToReciprocal(), 1.0);
        follower.TrueHeading = wp.DownwindHeading;
        follower.TrueTrack = wp.DownwindHeading;
        if (clearedToLand)
        {
            follower.Phases.LandingClearance = ClearanceType.ClearedToLand;
            follower.Phases.ClearedRunwayId = "28R";
        }

        return follower;
    }

    /// <summary>
    /// A pattern follower cleared to land 28R, re-sequenced by FOLLOW onto a lead in the 28L circuit: the landing clearance
    /// is voided, and the RPO is told so with the text the approach path uses (7110.65 §3-10-5.c).
    /// </summary>
    [Fact]
    public void PatternFollowerClearedToLand_ResequencedOntoOtherRunway_WarnsTheClearanceIsCancelled()
    {
        SimulationEngine engine = BuildEngine();
        AircraftState follower = AddDownwindFollower(engine, clearedToLand: true);
        RunwayInfo parallel = Oak("28L");
        AddCircuitLead(engine, parallel, OffFinal(parallel, -1.0, 1.0));

        CommandResult result = Send(engine, $"FOLLOW {Leader}");

        Assert.True(result.Success, result.Message);
        Assert.Equal("28L", follower.Phases!.AssignedRunway?.Designator);
        Assert.Null(follower.Phases.LandingClearance);
        output.WriteLine($"warnings: {string.Join(" | ", follower.PendingWarnings)}");
        string warning = Assert.Single(follower.PendingWarnings, w => w.Contains("cancelled by FOLLOW", StringComparison.Ordinal));
        Assert.StartsWith($"{Follower} ", warning, StringComparison.Ordinal);
        Assert.EndsWith("cancelled by FOLLOW, landing clearance RWY 28R cancelled", warning, StringComparison.Ordinal);
    }

    /// <summary>
    /// A follower outside the pattern cleared to land 28R, told to follow a lead in the 28R circuit, is sequenced into that
    /// circuit by a pattern entry to its own runway: the clearance stands, and no voided-clearance warning is given.
    /// </summary>
    [Fact]
    public void FollowerClearedToLand_EnteringItsOwnRunwaysPattern_KeepsTheClearanceWithoutWarning()
    {
        SimulationEngine engine = BuildEngine();
        RunwayInfo rwy = Oak("28R");
        AircraftState follower = MakeVfr(Follower, OffFinal(rwy, -2.0, 4.0), new TrueHeading(180), 1500);
        follower.Approach.HasReportedTrafficInSight = true;
        follower.Phases = new PhaseList
        {
            AssignedRunway = rwy,
            LandingClearance = ClearanceType.ClearedToLand,
            ClearedRunwayId = "28R",
        };
        engine.World.AddAircraft(follower);
        AddCircuitLead(engine, rwy, OffFinal(rwy, -1.0, 1.0));

        CommandResult result = Send(engine, $"FOLLOW {Leader}");

        output.WriteLine($"phase {follower.Phases?.CurrentPhase?.Name}; warnings: {string.Join(" | ", follower.PendingWarnings)}");
        Assert.True(result.Success, result.Message);
        Assert.IsType<PatternEntryPhase>(follower.Phases!.CurrentPhase);
        Assert.Equal(ClearanceType.ClearedToLand, follower.Phases.LandingClearance);
        Assert.Equal("28R", follower.Phases.ClearedRunwayId);
        Assert.DoesNotContain(follower.PendingWarnings, w => w.Contains("landing clearance RWY", StringComparison.Ordinal));
    }

    /// <summary>The same re-sequence with no landing clearance to void warns nothing.</summary>
    [Fact]
    public void PatternFollowerNotCleared_ResequencedOntoOtherRunway_GivesNoClearanceWarning()
    {
        SimulationEngine engine = BuildEngine();
        AircraftState follower = AddDownwindFollower(engine, clearedToLand: false);
        RunwayInfo parallel = Oak("28L");
        AddCircuitLead(engine, parallel, OffFinal(parallel, -1.0, 1.0));

        CommandResult result = Send(engine, $"FOLLOW {Leader}");

        Assert.True(result.Success, result.Message);
        Assert.Equal("28L", follower.Phases!.AssignedRunway?.Designator);
        Assert.DoesNotContain(follower.PendingWarnings, w => w.Contains("cancelled by FOLLOW", StringComparison.Ordinal));
    }
}
