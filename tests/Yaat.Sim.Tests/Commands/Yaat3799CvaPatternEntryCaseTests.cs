using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-3799: the owner-approved rule for a CVA more than 90 degrees off the final. No entry target is aimed behind the
/// aircraft; in the runway's frame (d0 out from the threshold, c across, theta off the final course, H above the threshold
/// less the 50 ft crossing height) the base is turned at d_base = max((H / 318 - |c| + d0) / 2, 300 / 318 + R + 0.25, the circuit's
/// own base distance). Case A (theta >= 135, 0 <= d0 < d_base) continues the downwind at the aircraft's own offset; B
/// (d0 >= d_base) turns base now; C (d0 < 0) joins the downwind ahead at its own offset with no lead-in; D (90 < theta < 135) keeps
/// the lead-in entry only when its points are ahead. An aircraft between parallel finals, or on the side opposite a typed
/// direction, joins the pattern-side downwind as in C with |c| the standard offset, and turns base no closer than d0 plus the
/// lateral gap to that downwind plus R. Cases A and C fly a downwind at least 2R + 0.25 nm out; C and the wrong-side rejoin hold
/// their altitude to abeam. KFAT 29R and 29L, KOAK 30, KSQL 30 and KDFW 17C, real navdata.
/// </summary>
public sealed class Yaat3799CvaPatternEntryCaseTests
{
    private const string Callsign = "N3799";
    private const double IasKts = 100.0;
    private const double FeetPerNmOf3Deg = 318.0;
    private const double ThresholdCrossingFt = 50.0;
    private const double ToleranceNm = 0.06;
    private const double TurnFloorToleranceNm = 0.05;
    private const double MinFinalNm = 0.25;
    private const int GuardSeconds = 900;

    /// <summary>The IFR-visual downwind's height above the field (ApproachCommandHandler's IFR pattern altitude).</summary>
    private const double IfrPatternAglFt = 2000.0;
    private static readonly Field FatC172 = new("FAT", "29R", "C172", IasKts);

    public Yaat3799CvaPatternEntryCaseTests() => TestVnasData.EnsureInitialized();

    private static RunwayInfo Fat29R =>
        NavigationDatabase.Instance.GetRunway("FAT", "29R") ?? throw new InvalidOperationException("KFAT 29R missing");

    private static RunwayInfo Fat29L =>
        NavigationDatabase.Instance.GetRunway("FAT", "29L") ?? throw new InvalidOperationException("KFAT 29L missing");

    /// <summary>Case A: 3 nm wide, half a mile past abeam, flying the downwind direction at 2,500 ft AGL.</summary>
    [Fact]
    public void CaseA_WideDownwindPastAbeam_ContinuesAtItsOwnOffset()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(-0.5, 3.0, 180.0, 2500.0));

        Assert.True(engine.SendCommand(Callsign, "CVA 29R").Success);

        List<Phase> phases = Phases(ac);
        DownwindPhase downwind = Assert.IsType<DownwindPhase>(phases[0]);
        Assert.DoesNotContain(phases, p => p is PatternEntryPhase);
        PatternWaypoints wp = downwind.Waypoints!;
        Assert.Equal(PatternDirection.Right, wp.Direction);
        Assert.Equal(3.0, AbeamOffsetNm(wp), ToleranceNm);
        Assert.Equal(DBase(2500.0, 3.0, 0.5), BaseTurnOutNm(wp), ToleranceNm);
    }

    /// <summary>Case B: 5 nm out, already beyond d_base (about 3.3 nm at 1,500 ft AGL and 3 nm wide): base now.</summary>
    [Fact]
    public void CaseB_BeyondTheBasePoint_TurnsBaseNow()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(-5.0, 3.0, 180.0, 1500.0));

        Assert.True(engine.SendCommand(Callsign, "CVA 29R").Success);

        List<Phase> phases = Phases(ac);
        BasePhase basePhase = Assert.IsType<BasePhase>(phases[0]);
        Assert.DoesNotContain(phases, p => p is PatternEntryPhase or DownwindPhase);
        Assert.NotNull(basePhase.FinalDistanceNm);
        Assert.Equal(5.0, basePhase.FinalDistanceNm.Value, ToleranceNm);
    }

    /// <summary>Case C: abeam the runway, short of abeam the threshold: the downwind ahead at its own 2 nm offset, no lead-in.</summary>
    [Fact]
    public void CaseC_ShortOfAbeam_JoinsTheDownwindAheadWithoutALeadIn()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(1.0, 2.0, 180.0, 2500.0));

        Assert.True(engine.SendCommand(Callsign, "CVA 29R").Success);

        List<Phase> phases = Phases(ac);
        DownwindPhase downwind = Assert.IsType<DownwindPhase>(phases[0]);
        Assert.DoesNotContain(phases, p => p is PatternEntryPhase);
        Assert.True(downwind.RejoinTrack);
        PatternWaypoints wp = downwind.Waypoints!;
        Assert.Equal(2.0, AbeamOffsetNm(wp), ToleranceNm);
        Assert.Equal(DBase(2500.0, 2.0, -1.0), BaseTurnOutNm(wp), ToleranceNm);
    }

    /// <summary>Case D: 120 degrees off, beyond the departure end and 4 nm wide: lead-in and entry ahead, so today's entry.</summary>
    [Fact]
    public void CaseD_LeadInAhead_KeepsTheLeadInEntry()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(4.0, 4.0, -120.0, 2500.0));

        Assert.True(engine.SendCommand(Callsign, "CVA 29R").Success);

        PatternEntryPhase entry = Assert.IsType<PatternEntryPhase>(Phases(ac)[0]);
        Assert.NotNull(entry.LeadInLat);
        var leadIn = new LatLon(entry.LeadInLat.Value, entry.LeadInLon!.Value);
        Assert.True(GeoMath.AbsBearingDifference(GeoMath.BearingTo(ac.Position, leadIn), ac.TrueHeading.Degrees) <= 90.0);
    }

    /// <summary>Case D with the lead-in behind (120 degrees off, turning away): re-classified, here as case A.</summary>
    [Fact]
    public void CaseD_LeadInBehind_IsReclassified()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(-0.5, 3.0, 120.0, 2500.0));

        Assert.True(engine.SendCommand(Callsign, "CVA 29R").Success);

        List<Phase> phases = Phases(ac);
        DownwindPhase downwind = Assert.IsType<DownwindPhase>(phases[0]);
        Assert.DoesNotContain(phases, p => p is PatternEntryPhase);
        Assert.Equal(3.0, AbeamOffsetNm(downwind.Waypoints!), ToleranceNm);
        Assert.Equal(DBase(2500.0, 3.0, 0.5), BaseTurnOutNm(downwind.Waypoints!), ToleranceNm);
    }

    /// <summary>Between the 29R and 29L finals (inboard): the pattern is 29R's outboard (right) side, joined as in case C.</summary>
    [Fact]
    public void Inboard_BetweenTheParallelFinals_JoinsTheOutboardSide()
    {
        RunwayInfo rwy = Fat29R;
        double parallelOffsetNm = GeoMath.SignedCrossTrackDistanceNm(
            new LatLon(Fat29L.ThresholdLatitude, Fat29L.ThresholdLongitude),
            new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude),
            rwy.TrueHeading
        );
        Assert.True(parallelOffsetNm < 0.0, $"29L must lie left of 29R: {parallelOffsetNm:F2}");
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(-0.5, parallelOffsetNm / 2.0, 180.0, 2500.0));
        double turnRadiusNm = TurnRadiusNm(ac);

        Assert.True(engine.SendCommand(Callsign, "CVA 29R").Success);

        AssertWrongSideRejoin(Phases(ac), PatternDirection.Right, 0.5, parallelOffsetNm / 2.0, turnRadiusNm);
    }

    /// <summary>On the right, with left traffic typed: the left downwind, joined as in case C.</summary>
    [Fact]
    public void TypedDirectionOppositeTheAircraftsSide_JoinsThePatternSideDownwind()
    {
        (_, AircraftState ac) = Build(new Placement(-0.5, 3.0, 180.0, 2500.0));
        double turnRadiusNm = TurnRadiusNm(ac);
        var cmd = new ClearedVisualApproachCommand("29R", null, PatternDirection.Left, null, false);

        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, ac, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success, result.Message);
        AssertWrongSideRejoin(Phases(ac), PatternDirection.Left, 0.5, 3.0, turnRadiusNm);
    }

    /// <summary>
    /// On the extended centerline 8 nm past the departure end, inbound on the reciprocal (cross-track about 0): the lead-in
    /// and entry point both lie ahead, so the standard downwind entry through them is kept.
    /// </summary>
    [Fact]
    public void OnTheCenterlinePastTheDepartureEnd_KeepsTheLeadInEntry()
    {
        RunwayInfo rwy = Fat29R;
        double lengthNm = GeoMath.DistanceNm(
            new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude),
            new LatLon(rwy.EndLatitude, rwy.EndLongitude)
        );
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(lengthNm + 8.0, 0.0, 180.0, 3000.0));

        Assert.True(engine.SendCommand(Callsign, "CVA 29R").Success);

        PatternEntryPhase entry = Assert.IsType<PatternEntryPhase>(Phases(ac)[0]);
        Assert.NotNull(entry.LeadInLat);
        var leadIn = new LatLon(entry.LeadInLat.Value, entry.LeadInLon!.Value);
        Assert.True(GeoMath.AbsBearingDifference(GeoMath.BearingTo(ac.Position, leadIn), ac.TrueHeading.Degrees) <= 90.0);
    }

    /// <summary>
    /// A C172 at its pattern height on the standard downwind abeam midfield: the 3 degree budget does not bring the base
    /// inside the standard circuit's own base turn point, nor inside the point where the turn to final rolls out above the
    /// 300 ft stabilization gate (300 / 318 + R + 0.25 nm out).
    /// </summary>
    [Fact]
    public void AtPatternHeightOnACloseInDownwind_TurnsBaseAboveTheGateFloor()
    {
        RunwayInfo rwy = Fat29R;
        AircraftCategory category = AircraftCategorization.Categorize("C172");
        PatternWaypoints standard = PatternGeometry.Compute(
            new PatternGeometryRequest(rwy, category, "C172", 0, PatternDirection.Right)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = rwy.AirportElevationFt + 2000.0,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        double midfieldNm =
            GeoMath.DistanceNm(new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude), new LatLon(rwy.EndLatitude, rwy.EndLongitude)) / 2.0;
        double aglFt = CategoryPerformance.PatternAltitudeAgl(category);
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(midfieldNm, standard.PatternSizeNm, 180.0, aglFt));

        Assert.True(engine.SendCommand(Callsign, "CVA 29R").Success);

        BasePhase basePhase = Assert.Single(Phases(ac).OfType<BasePhase>());
        PatternWaypoints wp = basePhase.Waypoints!;
        // The base turn's distance out along the final; its offset across is the aircraft's own (cases A and C).
        double floorNm = (300.0 / FeetPerNmOf3Deg) + BasePhase.TurnRadiusNm(ac.GroundSpeed, category) + 0.25;
        double expectedNm = Math.Max(BaseTurnOutNm(standard), floorNm);
        double missNm = Math.Abs(BaseTurnOutNm(wp) - expectedNm);
        Assert.True(
            missNm <= 0.05,
            $"base turn {BaseTurnOutNm(wp):F2} nm out, expected {expectedNm:F2} (circuit {BaseTurnOutNm(standard):F2}, gate floor {floorNm:F2})"
        );
    }

    /// <summary>Rule A: a B738 at 180 kt on a 1 nm downwind half a mile past abeam KOAK 30 widens it to 2R + 0.25 nm.</summary>
    [Fact]
    public void CaseA_CloseInJetDownwind_WidensToTheTurnFloor()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(-0.5, 1.0, 180.0, 2500.0), new Field("OAK", "30", "B738", 180.0));
        double floorNm = (2.0 * TurnRadiusNm(ac)) + MinFinalNm;

        Assert.True(engine.SendCommand(Callsign, "CVA 30").Success);

        List<Phase> phases = Phases(ac);
        DownwindPhase downwind = Assert.IsType<DownwindPhase>(phases[0]);
        Assert.DoesNotContain(phases, p => p is PatternEntryPhase);
        Assert.Equal(floorNm, AbeamOffsetNm(downwind.Waypoints!), TurnFloorToleranceNm);
    }

    /// <summary>Rule A: on the approach side's extended final (offset about 0) heading outbound, the downwind is 2R + 0.25 nm out.</summary>
    [Fact]
    public void CaseA_OnTheExtendedFinalHeadingOutbound_WidensToTheTurnFloor()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(-2.0, 0.05, 180.0, 2500.0));
        double floorNm = (2.0 * TurnRadiusNm(ac)) + MinFinalNm;

        Assert.True(engine.SendCommand(Callsign, "CVA 29R").Success);

        List<Phase> phases = Phases(ac);
        DownwindPhase downwind = Assert.IsType<DownwindPhase>(phases[0]);
        Assert.DoesNotContain(phases, p => p is PatternEntryPhase);
        Assert.Equal(PatternDirection.Right, downwind.Waypoints!.Direction);
        Assert.Equal(floorNm, AbeamOffsetNm(downwind.Waypoints!), TurnFloorToleranceNm);
    }

    /// <summary>
    /// Rule B: 3 nm right with left traffic typed, half a mile short of abeam: the base is no closer than d0 + the gap to the
    /// left downwind + R, and the aircraft flies it on the left (pattern) side of the final when it turns base.
    /// </summary>
    [Fact]
    public void WrongSide_TypedLeft_TurnsBaseOnThePatternSide()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(0.5, 3.0, 180.0, 2500.0));
        double turnRadiusNm = TurnRadiusNm(ac);
        var cmd = new ClearedVisualApproachCommand("29R", null, PatternDirection.Left, null, false);

        CommandResult result = ApproachCommandHandler.TryClearedVisualApproach(cmd, ac, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success, result.Message);
        PatternWaypoints wp = Assert.IsType<DownwindPhase>(Phases(ac)[0]).Waypoints!;
        double minBaseNm = -0.5 + (3.0 + wp.PatternSizeNm) + turnRadiusNm;
        Assert.True(BaseTurnOutNm(wp) >= minBaseNm - ToleranceNm, $"base {BaseTurnOutNm(wp):F2} nm out, at least {minBaseNm:F2} expected");

        double crossNm = CrossTrackAtBaseNm(engine);
        Assert.True(crossNm < 0.0, $"base started {crossNm:F2} nm across the final, expected on the left (pattern) side");
    }

    /// <summary>Rule B: inboard between 29R and 29L, 5 nm out heading outbound at 1,500 ft AGL: the base point lies ahead.</summary>
    [Fact]
    public void Inboard_PastTheBasePoint_TurnsBaseAheadOfTheAircraft()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(-5.0, FatParallelOffsetNm() / 2.0, 180.0, 1500.0));

        Assert.True(engine.SendCommand(Callsign, "CVA 29R").Success);

        PatternWaypoints wp = Assert.IsType<DownwindPhase>(Phases(ac)[0]).Waypoints!;
        Assert.Equal(PatternDirection.Right, wp.Direction);
        Assert.True(BaseTurnOutNm(wp) > 5.0, $"base {BaseTurnOutNm(wp):F2} nm out, behind the aircraft 5 nm out");
    }

    /// <summary>Decision C: case C at 1,500 ft AGL, below the 2,000 ft AGL pattern: no climb back up before abeam.</summary>
    [Fact]
    public void CaseC_BelowPatternAltitude_DoesNotClimbBeforeAbeam()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(1.0, 2.0, 180.0, 1500.0));
        double startFt = ac.Altitude;

        Assert.True(engine.SendCommand(Callsign, "CVA 29R").Success);

        (double maxFt, _) = FlyToAbeam(engine);
        Assert.True(maxFt <= startFt + 50.0, $"climbed to {maxFt:F0} ft from {startFt:F0} before abeam");
    }

    /// <summary>Decision C: case C at 5,000 ft AGL, above the pattern: the altitude is held until abeam, the descent after it.</summary>
    [Fact]
    public void CaseC_AbovePatternAltitude_HoldsItsAltitudeToAbeam()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(1.0, 2.0, 180.0, 5000.0));
        double startFt = ac.Altitude;

        Assert.True(engine.SendCommand(Callsign, "CVA 29R").Success);

        (_, double atAbeamFt) = FlyToAbeam(engine);
        Assert.True(atAbeamFt >= startFt - 100.0, $"at {atAbeamFt:F0} ft abeam, from {startFt:F0}: descended before abeam");
    }

    /// <summary>
    /// Decision C's hold belongs to the CVA-built downwind alone: after case C at 1,500 ft AGL the leg keeps the standard IFR
    /// pattern altitude (2,000 ft AGL) and holds the aircraft's own to abeam; an MRT rebuild flies a downwind with no hold, at
    /// the rebuild's own pattern altitude (the category's), never the held one.
    /// </summary>
    [Fact]
    public void CaseC_MrtRebuild_CarriesNoHold()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(1.0, 2.0, 180.0, 1500.0));
        double startFt = ac.Altitude;
        double ifrPatternFt = Fat29R.AirportElevationFt + IfrPatternAglFt;

        Assert.True(engine.SendCommand(Callsign, "CVA 29R").Success);

        DownwindPhase cva = Assert.IsType<DownwindPhase>(Phases(ac)[0]);
        Assert.Equal<double?>(startFt, cva.HoldAltitudeUntilAbeamFt);
        Assert.Equal(ifrPatternFt, cva.Waypoints!.PatternAltitude, 1.0);

        engine.TickOneSecond();
        CommandResult mrt = engine.SendCommand(Callsign, "MRT");

        Assert.True(mrt.Success, mrt.Message);
        DownwindPhase rebuilt = Assert.Single(Phases(Aircraft(engine)).OfType<DownwindPhase>());
        Assert.NotSame(cva, rebuilt);
        Assert.Null(rebuilt.HoldAltitudeUntilAbeamFt);
        double rebuiltPatternFt = Fat29R.AirportElevationFt + CategoryPerformance.PatternAltitudeAgl(AircraftCategorization.Categorize("C172"));
        Assert.Equal(rebuiltPatternFt, rebuilt.Waypoints!.PatternAltitude, 1.0);
        Assert.NotEqual(startFt, rebuilt.Waypoints!.PatternAltitude, 1.0);
    }

    /// <summary>Decision C's hold before abeam survives a snapshot round trip and a resume copy (a 360 or a boundary hold).</summary>
    [Fact]
    public void CaseC_HoldSurvivesSnapshotAndResume()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(1.0, 2.0, 180.0, 1500.0));
        double startFt = ac.Altitude;

        Assert.True(engine.SendCommand(Callsign, "CVA 29R").Success);

        DownwindPhase downwind = Assert.IsType<DownwindPhase>(Phases(ac)[0]);
        DownwindPhaseDto dto = Assert.IsType<DownwindPhaseDto>(downwind.ToSnapshot());
        Assert.Equal<double?>(startFt, DownwindPhase.FromSnapshot(dto).HoldAltitudeUntilAbeamFt);
        Assert.Equal<double?>(startFt, downwind.CloneForResume().HoldAltitudeUntilAbeamFt);
    }

    /// <summary>Decision D: past the join 2 nm beyond the departure end, heading the landing direction: lead-in behind, no entry.</summary>
    [Fact]
    public void PastTheJoinWithin90_LeadInBehind_FliesNoEntry()
    {
        (SimulationEngine engine, AircraftState ac) = Build(new Placement(LengthNm(Fat29R) + 2.0, 1.0, 0.0, 2500.0));

        Assert.True(engine.SendCommand(Callsign, "CVA 29R").Success);

        List<Phase> phases = Phases(ac);
        Assert.DoesNotContain(phases, p => p is PatternEntryPhase);
        Assert.IsType<DownwindPhase>(phases[0]);
    }

    /// <summary>Decision E: a single runway's centerline beyond its departure end takes the runway's standard side, either sign.</summary>
    [Theory]
    [InlineData(-0.2)]
    [InlineData(0.2)]
    public void SingleRunway_OnTheCenterlineBeyondTheDepartureEnd_TakesTheStandardSide(double crossTrackNm)
    {
        RunwayInfo rwy = Runway("SQL", "30");
        Assert.Single(NavigationDatabase.Instance.GetRunways("SQL"));
        AircraftState ac = At(rwy, LengthNm(rwy) + 2.0, crossTrackNm);

        PatternDirection expected = PatternGeometry.InferDefaultPatternDirection(rwy) ?? PatternDirection.Left;
        Assert.Equal(expected, CvaPatternEntry.PatternSide(ac, rwy, null));
    }

    /// <summary>Decision G: inboard of 17L on KDFW's center runway 17C, with 17R on the other side: no outboard side, its own.</summary>
    [Fact]
    public void CenterRunway_InboardOfAParallel_KeepsItsOwnSide()
    {
        RunwayInfo rwy = Runway("DFW", "17C");
        double leftNm = ParallelOffsetNm(Runway("DFW", "17L"), rwy);
        double rightNm = ParallelOffsetNm(Runway("DFW", "17R"), rwy);
        Assert.True(Math.Sign(leftNm) == -Math.Sign(rightNm), $"17L {leftNm:F2} and 17R {rightNm:F2} nm must lie either side of 17C");
        AircraftState ac = At(rwy, -3.0, leftNm / 2.0);

        PatternDirection own = leftNm >= 0 ? PatternDirection.Right : PatternDirection.Left;
        Assert.Equal(own, CvaPatternEntry.PatternSide(ac, rwy, null));
    }

    /// <summary>Beyond the parallel (left of 29L at KFAT, 1 nm outside it): the aircraft keeps its own side.</summary>
    [Fact]
    public void BeyondTheParallel_KeepsItsOwnSide()
    {
        AircraftState ac = At(Fat29R, -3.0, FatParallelOffsetNm() - 1.0);

        Assert.Equal(PatternDirection.Left, CvaPatternEntry.PatternSide(ac, Fat29R, null));
    }

    private static void AssertWrongSideRejoin(List<Phase> phases, PatternDirection side, double d0Nm, double crossNm, double turnRadiusNm)
    {
        DownwindPhase downwind = Assert.IsType<DownwindPhase>(phases[0]);
        Assert.DoesNotContain(phases, p => p is PatternEntryPhase);
        Assert.True(downwind.RejoinTrack);
        PatternWaypoints wp = downwind.Waypoints!;
        Assert.Equal(side, wp.Direction);
        Assert.Equal(wp.PatternSizeNm, AbeamOffsetNm(wp), ToleranceNm);
        double standardNm = side == PatternDirection.Right ? wp.PatternSizeNm : -wp.PatternSizeNm;
        double rejoinBaseNm = d0Nm + Math.Abs(standardNm - crossNm) + turnRadiusNm;
        Assert.Equal(Math.Max(DBase(2500.0, wp.PatternSizeNm, d0Nm), rejoinBaseNm), BaseTurnOutNm(wp), ToleranceNm);
    }

    /// <summary>The base-to-final turn radius the entry sizes its geometry with, at the aircraft's present ground speed.</summary>
    private static double TurnRadiusNm(AircraftState ac) =>
        BasePhase.TurnRadiusNm(ac.GroundSpeed, AircraftCategorization.Categorize(ac.AircraftType));

    private static RunwayInfo Runway(string airport, string designator) =>
        NavigationDatabase.Instance.GetRunway(airport, designator) ?? throw new InvalidOperationException($"{airport} {designator} missing");

    private static double LengthNm(RunwayInfo rwy) =>
        GeoMath.DistanceNm(new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude), new LatLon(rwy.EndLatitude, rwy.EndLongitude));

    /// <summary>Signed offset (nm, positive right) of <paramref name="other"/>'s threshold from <paramref name="rwy"/>'s final.</summary>
    private static double ParallelOffsetNm(RunwayInfo other, RunwayInfo rwy) =>
        GeoMath.SignedCrossTrackDistanceNm(
            new LatLon(other.ThresholdLatitude, other.ThresholdLongitude),
            new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude),
            rwy.TrueHeading
        );

    private static double FatParallelOffsetNm() => ParallelOffsetNm(Fat29L, Fat29R);

    /// <summary>A point from <paramref name="rwy"/>'s threshold, along its heading and across it (positive right).</summary>
    private static LatLon Offset(RunwayInfo rwy, double alongNm, double crossNm)
    {
        LatLon onCenterline = GeoMath.ProjectPoint(new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude), rwy.TrueHeading, alongNm);
        return GeoMath.ProjectPoint(onCenterline, rwy.TrueHeading + 90.0, crossNm);
    }

    private static AircraftState At(RunwayInfo rwy, double alongNm, double crossNm) =>
        new()
        {
            Callsign = Callsign,
            AircraftType = "C172",
            TrueHeading = rwy.TrueHeading,
            TrueTrack = rwy.TrueHeading,
            Altitude = rwy.ElevationFt + 2500.0,
            Position = Offset(rwy, alongNm, crossNm),
        };

    /// <summary>Flies the KFAT 29R aircraft to abeam the threshold: the highest altitude on the way and the altitude there.</summary>
    private static (double MaxFt, double AtAbeamFt) FlyToAbeam(SimulationEngine engine)
    {
        AircraftState ac = Aircraft(engine);
        double maxFt = ac.Altitude;
        var threshold = new LatLon(Fat29R.ThresholdLatitude, Fat29R.ThresholdLongitude);
        for (int t = 0; t < GuardSeconds; t++)
        {
            ac = Aircraft(engine);
            maxFt = Math.Max(maxFt, ac.Altitude);
            if (GeoMath.AlongTrackDistanceNm(ac.Position, threshold, Fat29R.TrueHeading.ToReciprocal()) >= 0.0)
            {
                return (maxFt, ac.Altitude);
            }

            engine.TickOneSecond();
        }

        throw new InvalidOperationException($"never reached abeam the threshold within {GuardSeconds} s");
    }

    /// <summary>Flies the KFAT 29R aircraft until its base starts: its signed distance across the final (positive right) there.</summary>
    private static double CrossTrackAtBaseNm(SimulationEngine engine)
    {
        var threshold = new LatLon(Fat29R.ThresholdLatitude, Fat29R.ThresholdLongitude);
        for (int t = 0; t < GuardSeconds; t++)
        {
            engine.TickOneSecond();
            AircraftState ac = Aircraft(engine);
            if (ac.Phases?.CurrentPhase is BasePhase)
            {
                return GeoMath.SignedCrossTrackDistanceNm(ac.Position, threshold, Fat29R.TrueHeading);
            }
        }

        throw new InvalidOperationException($"never turned base within {GuardSeconds} s");
    }

    private static AircraftState Aircraft(SimulationEngine engine) =>
        engine.FindAircraft(Callsign) ?? throw new InvalidOperationException($"{Callsign} is not in the world");

    /// <summary>The rule's d_base where its glide-path term binds (every fixture here is placed so that it does).</summary>
    private static double DBase(double aglFt, double crossNm, double d0Nm) =>
        ((((aglFt - ThresholdCrossingFt) / FeetPerNmOf3Deg) - crossNm) + d0Nm) / 2.0;

    private static double AbeamOffsetNm(PatternWaypoints wp) =>
        Math.Abs(
            GeoMath.SignedCrossTrackDistanceNm(
                new LatLon(wp.DownwindAbeamLat, wp.DownwindAbeamLon),
                new LatLon(wp.ThresholdLat, wp.ThresholdLon),
                wp.FinalHeading
            )
        );

    private static double BaseTurnOutNm(PatternWaypoints wp) =>
        GeoMath.AlongTrackDistanceNm(
            new LatLon(wp.BaseTurnLat, wp.BaseTurnLon),
            new LatLon(wp.ThresholdLat, wp.ThresholdLon),
            wp.FinalHeading.ToReciprocal()
        );

    /// <summary>
    /// A position from the 29R threshold: along the runway heading (negative short of the threshold, on the approach side),
    /// across it (negative left of the centerline), the heading flown as an offset off the final, and the height.
    /// </summary>
    private readonly record struct Placement(double AlongTrackNm, double CrossTrackNm, double HeadingOffsetDeg, double AglFt);

    /// <summary>The airport, landing runway, aircraft type and indicated airspeed of a fixture.</summary>
    private readonly record struct Field(string Airport, string Runway, string AircraftType, double IasKts);

    private static (SimulationEngine Engine, AircraftState Aircraft) Build(Placement placement) => Build(placement, FatC172);

    private static (SimulationEngine Engine, AircraftState Aircraft) Build(Placement placement, Field field)
    {
        SimulationEngine engine = new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "3799",
                ScenarioName = "3799",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = field.Airport,
            },
        };

        RunwayInfo rwy = Runway(field.Airport, field.Runway);
        LatLon position = Offset(rwy, placement.AlongTrackNm, placement.CrossTrackNm);
        TrueHeading heading = rwy.TrueHeading + placement.HeadingOffsetDeg;
        AircraftState ac = new()
        {
            Callsign = Callsign,
            AircraftType = field.AircraftType,
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = rwy.ElevationFt + placement.AglFt,
            IndicatedAirspeed = field.IasKts,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = field.Airport,
                Destination = field.Airport,
                FlightRules = "IFR",
            },
        };
        ac.Declination = MagneticDeclination.GetDeclination(ac.Position, engine.Scenario.MagneticModelDateUtc);
        ac.Approach.HasReportedFieldInSight = true;
        engine.World.AddAircraft(ac);
        return (engine, ac);
    }

    private static List<Phase> Phases(AircraftState ac) => (ac.Phases ?? throw new InvalidOperationException("no phases")).Phases;
}
