using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

[Collection("NavDbMutator")]
/// <summary>
/// Tests for ERB/ELB without a distance argument: aircraft should turn
/// perpendicular to the extended centerline from its current position,
/// producing a base leg whose length equals the aircraft's current
/// cross-track distance. The derived FinalDistanceNm equals the aircraft's
/// along-track distance (outbound from threshold).
///
/// Uses OAK 28R (heading ~292°, threshold at east end). For right pattern:
/// - crosswind heading = 22° (NNE) → pattern side is NNE of runway
/// - base heading = 202° (SSW, turning right onto final)
/// For left pattern:
/// - crosswind heading = 202° (SSW) → pattern side is SSW of runway
/// - base heading = 22° (NNE, turning left onto final)
/// </summary>
public sealed class ErbElbNoDistanceTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly IDisposable _navDbScope;

    public ErbElbNoDistanceTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
        _navDbScope = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(MakeOak28R()));
    }

    public void Dispose() => _navDbScope.Dispose();

    private static RunwayInfo MakeOak28R()
    {
        return TestRunwayFactory.Make(
            designator: "28R",
            airportId: "KOAK",
            thresholdLat: 37.72152,
            thresholdLon: -122.20065,
            endLat: 37.73089,
            endLon: -122.21926,
            heading: 292,
            elevationFt: 9,
            widthFt: 150
        );
    }

    private static AircraftState MakeAircraft(double lat, double lon, double alt, double heading)
    {
        return new AircraftState
        {
            Callsign = "N775JW",
            AircraftType = "C182",
            Position = new LatLon(lat, lon),
            Altitude = alt,
            TrueHeading = new TrueHeading(heading),
            IndicatedAirspeed = 120,
            IsOnGround = false,
            Phases = new PhaseList(),
        };
    }

    /// <summary>
    /// Build an aircraft position relative to the runway threshold using runway-relative coordinates:
    /// <paramref name="alongTrackOutboundNm"/> is NM outbound along the reciprocal of runway heading
    /// (i.e., along the approach direction away from the threshold).
    /// <paramref name="crossTrackRightNm"/> is NM perpendicular to centerline (positive = to the right
    /// of the landing direction, i.e., NNE for runway 28).
    /// </summary>
    private static (double Lat, double Lon) PositionFromThreshold(RunwayInfo runway, double alongTrackOutboundNm, double crossTrackRightNm)
    {
        var reciprocal = new TrueHeading((runway.TrueHeading.Degrees + 180) % 360);
        (double Lat, double Lon) centerline = GeoMath.ProjectPoint(
            runway.ThresholdLatitude,
            runway.ThresholdLongitude,
            reciprocal,
            alongTrackOutboundNm
        );

        // crossTrackRightNm positive = project at (runwayHeading + 90°) from the centerline point
        // (right of the landing direction = NNE for runway 28).
        double crossHdg = crossTrackRightNm >= 0 ? (runway.TrueHeading.Degrees + 90) % 360 : (runway.TrueHeading.Degrees + 270) % 360;
        (double Lat, double Lon) result = GeoMath.ProjectPoint(
            centerline.Lat,
            centerline.Lon,
            new TrueHeading(crossHdg),
            Math.Abs(crossTrackRightNm)
        );
        return (result.Lat, result.Lon);
    }

    private void DumpPhases(AircraftState aircraft)
    {
        List<Phase> phases = aircraft.Phases!.Phases;
        _output.WriteLine($"Phases ({phases.Count}):");
        foreach (Phase p in phases)
        {
            _output.WriteLine($"  {p.GetType().Name}: {p.Name}");
        }
    }

    // ───────────────────────────────────────────────────────────────────────
    // Happy path: perpendicular base from present position
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void ERB_NoDistance_AlongTrack2nm_CrossTrack3nmNNE_SkipsPatternEntryAndSetsDerivedFinalDistance()
    {
        RunwayInfo runway = MakeOak28R();

        // Right pattern on 28R: NNE side is correct side.
        // Position aircraft 2nm outbound + 3nm NNE of centerline.
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 2.0, crossTrackRightNm: 3.0);
        AircraftState aircraft = MakeAircraft(lat, lon, 2000, heading: 90);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        // First phase should be BasePhase directly — PatternEntryPhase skipped
        // because the entry point equals aircraft's current position.
        Assert.IsType<BasePhase>(aircraft.Phases!.Phases[0]);

        var basePhase = (BasePhase)aircraft.Phases.Phases[0];
        Assert.NotNull(basePhase.FinalDistanceNm);

        // Derived FinalDistanceNm should equal aircraft's along-track distance (~2nm)
        _output.WriteLine($"BasePhase.FinalDistanceNm = {basePhase.FinalDistanceNm:F2}");
        Assert.InRange(basePhase.FinalDistanceNm!.Value, 1.8, 2.2);
    }

    [Fact]
    public void ERB_NoDistance_PistonAt1_5nmAlong_BasePhaseFinalDistanceApprox1_5nm()
    {
        RunwayInfo runway = MakeOak28R();
        // C182 is a piston (minimum 1.0nm floor). 1.5nm along-track clears the floor.
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 1.5, crossTrackRightNm: 2.0);
        AircraftState aircraft = MakeAircraft(lat, lon, 1000, heading: 270);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        Assert.IsType<BasePhase>(aircraft.Phases!.Phases[0]);
        var basePhase = (BasePhase)aircraft.Phases.Phases[0];
        Assert.NotNull(basePhase.FinalDistanceNm);
        Assert.InRange(basePhase.FinalDistanceNm!.Value, 1.3, 1.7);
    }

    // ───────────────────────────────────────────────────────────────────────
    // Left pattern mirror
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void ELB_NoDistance_AircraftOnLeftPatternSide_SkipsPatternEntryAndSetsDerivedFinalDistance()
    {
        RunwayInfo runway = MakeOak28R();

        // Left pattern on 28R: SSW side is correct side (crossTrackRightNm negative).
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 2.0, crossTrackRightNm: -3.0);
        AircraftState aircraft = MakeAircraft(lat, lon, 2000, heading: 90);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        Assert.IsType<BasePhase>(aircraft.Phases!.Phases[0]);
        var basePhase = (BasePhase)aircraft.Phases.Phases[0];
        Assert.NotNull(basePhase.FinalDistanceNm);
        Assert.InRange(basePhase.FinalDistanceNm!.Value, 1.8, 2.2);
    }

    // ───────────────────────────────────────────────────────────────────────
    // Regression: with-distance path unchanged
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void ERB_WithDistance_RegressionPreserved_PatternEntryPhaseInserted()
    {
        RunwayInfo runway = MakeOak28R();

        // 2nm outbound + 5nm NNE — large enough to trigger distToEntry > 1nm
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 2.0, crossTrackRightNm: 5.0);
        AircraftState aircraft = MakeAircraft(lat, lon, 3000, heading: 270);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = 3.0,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        // With explicit distance, existing path: PatternEntryPhase → BasePhase(FinalDistanceNm=3.0)
        Assert.IsType<PatternEntryPhase>(aircraft.Phases!.Phases[0]);
        Assert.IsType<BasePhase>(aircraft.Phases.Phases[1]);

        var basePhase = (BasePhase)aircraft.Phases.Phases[1];
        Assert.Equal(3.0, basePhase.FinalDistanceNm);
    }

    // ───────────────────────────────────────────────────────────────────────
    // ERB/ELB with distance: entry-point geometry
    //
    // The entry point must place the aircraft at along-track = finalDistanceNm
    // (not finalDistanceNm + pattern-length) and offset perpendicularly by the
    // pattern width on the correct side. BasePhase.OnTick triggers the final
    // turn when cross-track ≤ turn radius, regardless of along-track, so the
    // entry's along-track determines where the aircraft rolls onto centerline.
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void ERB_WithDistance3nm_EntryPointAtAlong3nmCrossOnRightPatternSide()
    {
        RunwayInfo runway = MakeOak28R();

        // Far enough out to take the PatternEntryPhase path (distToEntry > 1nm).
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 7.0, crossTrackRightNm: 3.0);
        AircraftState aircraft = MakeAircraft(lat, lon, 3000, heading: 270);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = 3.0,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        var entry = (PatternEntryPhase)aircraft.Phases!.Phases[0];

        // Decompose entry against runway threshold/heading.
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        var entryPos = new LatLon(entry.EntryLat, entry.EntryLon);
        TrueHeading reciprocal = runway.TrueHeading.ToReciprocal();
        double along = GeoMath.AlongTrackDistanceNm(entryPos, threshold, reciprocal);
        double crossSigned = GeoMath.SignedCrossTrackDistanceNm(entryPos, threshold, runway.TrueHeading);

        _output.WriteLine(
            $"Right base entry: along={along:F3}nm crossSigned={crossSigned:F3}nm (expected along≈3.0, cross>0 for right pattern on 28R)"
        );

        Assert.True(Math.Abs(along - 3.0) < 0.05, $"Entry along-track should be ≈3.0nm, got {along:F3}nm");
        // Right-traffic on 28R = north of runway. SignedCrossTrack is positive
        // to the right of FinalHeading (292°); right of 292° = 22° (NNE/north),
        // so the right-pattern side is *positive*.
        Assert.True(crossSigned > 0.3, $"Entry should be on right-pattern (north) side, got crossSigned={crossSigned:F3}nm");
    }

    [Fact]
    public void ELB_WithDistance3nm_EntryPointAtAlong3nmCrossOnLeftPatternSide()
    {
        RunwayInfo runway = MakeOak28R();

        // Position aircraft on the LEFT pattern side (south of centerline) so
        // it isn't flagged as wrong-side and the explicit-distance branch runs.
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 7.0, crossTrackRightNm: -3.0);
        AircraftState aircraft = MakeAircraft(lat, lon, 3000, heading: 270);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = 3.0,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        var entry = (PatternEntryPhase)aircraft.Phases!.Phases[0];

        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        var entryPos = new LatLon(entry.EntryLat, entry.EntryLon);
        TrueHeading reciprocal = runway.TrueHeading.ToReciprocal();
        double along = GeoMath.AlongTrackDistanceNm(entryPos, threshold, reciprocal);
        double crossSigned = GeoMath.SignedCrossTrackDistanceNm(entryPos, threshold, runway.TrueHeading);

        _output.WriteLine(
            $"Left base entry: along={along:F3}nm crossSigned={crossSigned:F3}nm (expected along≈3.0, cross<0 for left pattern on 28R)"
        );

        Assert.True(Math.Abs(along - 3.0) < 0.05, $"Entry along-track should be ≈3.0nm, got {along:F3}nm");
        // Left-traffic on 28R = south of runway = negative SignedCrossTrack
        // (left of FinalHeading 292°).
        Assert.True(crossSigned < -0.3, $"Entry should be on left-pattern (south) side, got crossSigned={crossSigned:F3}nm");
    }

    // ───────────────────────────────────────────────────────────────────────
    // Past-threshold rejection
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void ERB_NoDistance_AircraftPastThreshold_RejectsAsTooClose()
    {
        RunwayInfo runway = MakeOak28R();

        // Negative along-track = aircraft is on the landing side (past threshold).
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: -1.0, crossTrackRightNm: 2.0);
        AircraftState aircraft = MakeAircraft(lat, lon, 1000, heading: 90);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.False(result.Success);
        _output.WriteLine($"Rejection message: {result.Message}");
        Assert.Equal("Unable, too close for base (past the threshold, minimum 1 NM); add a distance, e.g. ERB 28R 1", result.Message);
    }

    [Fact]
    public void ELB_NoDistance_PistonAt0_8nmAlongOnTheLeftSide_RejectsBelowPistonFloor()
    {
        RunwayInfo runway = MakeOak28R();

        // 0.8nm outbound on the left pattern side (SSW of 28R) — below the 1.0nm piston floor (C182).
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 0.8, crossTrackRightNm: -2.0);
        AircraftState aircraft = MakeAircraft(lat, lon, 1000, heading: 90);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(aircraft, BaseRequest(PatternDirection.Left, finalDistanceNm: null));

        Assert.False(result.Success);
        Assert.Equal("Unable, too close for base (0.8 NM final from present position, minimum 1 NM); add a distance, e.g. ELB 28R 1", result.Message);
    }

    // ───────────────────────────────────────────────────────────────────────
    // ERB/ELB with an explicit distance below the category floor: refused,
    // naming the minimum, and the aircraft keeps what it was doing.
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void ERB_ExplicitDistanceBelowPistonFloor_IsRefused_AndKeepsThePhases()
    {
        RunwayInfo runway = MakeOak28R();

        // Right downwind for 28R: abeam the runway on the NNE side, flying the reciprocal heading.
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: -0.5, crossTrackRightNm: 1.0);
        AircraftState aircraft = MakeAircraft(lat, lon, 1000, heading: 112);
        aircraft.Phases!.AssignedRunway = runway;
        CommandResult downwind = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );
        Assert.True(downwind.Success, downwind.Message);
        Phase? currentBefore = aircraft.Phases.CurrentPhase;
        Type[] phasesBefore = [.. aircraft.Phases.Phases.Select(p => p.GetType())];
        Assert.NotEmpty(phasesBefore);

        CommandResult result = PatternCommandHandler.TryEnterPattern(aircraft, BaseRequest(PatternDirection.Right, finalDistanceNm: 0.3));

        Assert.False(result.Success);
        Assert.Equal("Unable, too close for base (0.3 NM final requested, minimum 1 NM); e.g. ERB 28R 1", result.Message);
        Assert.Same(currentBefore, aircraft.Phases.CurrentPhase);
        Type[] phasesAfter = [.. aircraft.Phases.Phases.Select(p => p.GetType())];
        Assert.Equal(phasesBefore, phasesAfter);
    }

    [Fact]
    public void ERB_ExplicitDistanceBelowJetFloor_IsRefused()
    {
        RunwayInfo runway = MakeOak28R();
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 2.0, crossTrackRightNm: 5.0);
        var aircraft = new AircraftState
        {
            Callsign = "DAL123",
            AircraftType = "B738",
            Position = new LatLon(lat, lon),
            Altitude = 3000,
            TrueHeading = new TrueHeading(270),
            IndicatedAirspeed = 200,
            IsOnGround = false,
            Phases = new PhaseList { AssignedRunway = runway },
        };

        CommandResult result = PatternCommandHandler.TryEnterPattern(aircraft, BaseRequest(PatternDirection.Right, finalDistanceNm: 1.5));

        Assert.False(result.Success);
        Assert.Equal("Unable, too close for base (1.5 NM final requested, minimum 2 NM); e.g. ERB 28R 2", result.Message);
    }

    [Fact]
    public void ERB_ExplicitDistanceAtThePistonFloor_IsAccepted()
    {
        RunwayInfo runway = MakeOak28R();
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 2.0, crossTrackRightNm: 5.0);
        AircraftState aircraft = MakeAircraft(lat, lon, 3000, heading: 270);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(aircraft, BaseRequest(PatternDirection.Right, finalDistanceNm: 1.0));

        Assert.True(result.Success, result.Message);
    }

    private static EnterPatternRequest BaseRequest(PatternDirection direction, double? finalDistanceNm) =>
        new()
        {
            AtOrAboveFt = null,
            RequestedDirection = direction,
            EntryLeg = PatternEntryLeg.Base,
            RunwayId = "28R",
            FinalDistanceNm = finalDistanceNm,
            ActiveRunways = ActiveRunways.Empty,
            WarnRunwayCrossing = true,
            GroundLayout = null,
        };

    [Fact]
    public void ERB_NoDistance_PistonAt0_8nmAlong_RejectsBelowPistonFloor()
    {
        RunwayInfo runway = MakeOak28R();

        // 0.8nm outbound — below the 1.0nm piston floor (C182).
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 0.8, crossTrackRightNm: 2.0);
        AircraftState aircraft = MakeAircraft(lat, lon, 1000, heading: 90);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.False(result.Success);
        Assert.Equal("Unable, too close for base (0.8 NM final from present position, minimum 1 NM); add a distance, e.g. ERB 28R 1", result.Message);
    }

    [Fact]
    public void ERB_NoDistance_JetAt1_5nmAlong_RejectsBelowJetFloor()
    {
        RunwayInfo runway = MakeOak28R();

        // 1.5nm outbound — above piston floor (1.0nm) but below jet floor (2.0nm).
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 1.5, crossTrackRightNm: 3.0);

        // Force jet category by using a known jet ICAO type (B738 — 737-800).
        var aircraft = new AircraftState
        {
            Callsign = "DAL123",
            AircraftType = "B738",
            Position = new LatLon(lat, lon),
            Altitude = 2500,
            TrueHeading = new TrueHeading(90),
            IndicatedAirspeed = 200,
            IsOnGround = false,
            Phases = new PhaseList { AssignedRunway = runway },
        };

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.False(result.Success);
        _output.WriteLine($"Jet rejection message: {result.Message}");
        Assert.Equal("Unable, too close for base (1.5 NM final from present position, minimum 2 NM); add a distance, e.g. ERB 28R 2", result.Message);
    }

    [Fact]
    public void ERB_NoDistance_AircraftTooHighForDescent_RejectsAsTooHigh()
    {
        RunwayInfo runway = MakeOak28R();

        // Short path (2nm along + 2nm cross = 4nm). At piston base speed 80 kt,
        // that's 3 min; at 700 fpm descent, max descent = 2100 ft. Aircraft at
        // 5000 ft (4991 ft AGL from field elev 9) exceeds that.
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 2.0, crossTrackRightNm: 2.0);
        AircraftState aircraft = MakeAircraft(lat, lon, 5000, heading: 270);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.False(result.Success);
        _output.WriteLine($"Too-high rejection message: {result.Message}");
        Assert.Contains("too high for base", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Issue #401 geometry: 2500 ft, ≈3.4 nm along-track, ≈1.75 nm cross-track. Above the 3°
    /// glideslope at rollout (~1200 ft) by ~1300 ft, shed over the 1.75 nm base leg at ~85 kt —
    /// about 1100 fpm, inside a light aircraft's maximum pattern descent capability.
    /// </summary>
    [Theory]
    [InlineData("C182")]
    [InlineData("C208")]
    public void ERB_NoDistance_LightAircraftAt2500ftWithFiveMilesOfBaseAndFinal_Accepts(string aircraftType)
    {
        RunwayInfo runway = MakeOak28R();
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 3.4, crossTrackRightNm: 1.75);
        AircraftState aircraft = MakeAircraft(lat, lon, 2500, heading: 125);
        aircraft.AircraftType = aircraftType;
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        Assert.IsType<BasePhase>(aircraft.Phases!.Phases[0]);
        Assert.Empty(aircraft.PendingWarnings);
    }

    /// <summary>
    /// Same geometry 500 ft higher: ~1300 fpm on base is more than the 7.5° angle ceiling allows
    /// at ~80 kt (~1050 fpm) but under 1.5× it — the pilot takes the base and asks for S-turns
    /// or goes around rather than refusing (AIM 4-4-1.b), so the entry accepts with a warning.
    /// </summary>
    [Fact]
    public void ERB_NoDistance_MarginallyHigh_AcceptsWithWarning()
    {
        RunwayInfo runway = MakeOak28R();
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 3.4, crossTrackRightNm: 1.75);
        AircraftState aircraft = MakeAircraft(lat, lon, 3000, heading: 125);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        Assert.IsType<BasePhase>(aircraft.Phases!.Phases[0]);
        Assert.Contains(aircraft.PendingWarnings, w => w.Contains("high for base", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A controller-assigned speed outranks the type's base speed (7110.65 §5-7-4) in the
    /// feasibility budget, and slowing down buys no descent room: drag limits the path angle,
    /// so at 60 kt the 7.5° ceiling is only ~800 fpm. The marginal geometry above (accepted
    /// with a warning at the type's ~80 kt) is refused when the aircraft is pinned at 60 kt.
    /// </summary>
    [Fact]
    public void ERB_NoDistance_AssignedSlowSpeed_DoesNotBuyDescentRoom()
    {
        RunwayInfo runway = MakeOak28R();
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 3.4, crossTrackRightNm: 1.75);
        AircraftState aircraft = MakeAircraft(lat, lon, 3600, heading: 125);
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Targets.HasExplicitSpeedCommand = true;
        aircraft.Targets.TargetSpeed = 60;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.False(result.Success);
        Assert.Contains("too high for base", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ERB_NoDistance_AircraftAtTpa_AcceptsDescentFeasible()
    {
        RunwayInfo runway = MakeOak28R();

        // Aircraft near TPA — altitude feasibility passes easily.
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 2.0, crossTrackRightNm: 2.0);
        AircraftState aircraft = MakeAircraft(lat, lon, 1000, heading: 270);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        Assert.IsType<BasePhase>(aircraft.Phases!.Phases[0]);
    }

    // ───────────────────────────────────────────────────────────────────────
    // Wrong-side preservation
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void ERB_NoDistance_WrongSide_StillGoesThroughMidfieldCrossing()
    {
        RunwayInfo runway = MakeOak28R();

        // Right pattern wants NNE side; SSW is wrong side.
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 2.0, crossTrackRightNm: -3.0);
        AircraftState aircraft = MakeAircraft(lat, lon, 2500, heading: 90);
        aircraft.Phases!.AssignedRunway = runway;

        CommandResult result = PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        Assert.True(result.Success, result.Message);
        DumpPhases(aircraft);

        // Wrong-side path: MidfieldCrossingPhase first, then downwind + base;
        // BasePhase.FinalDistanceNm must remain null (derivation must not fire).
        Assert.IsType<MidfieldCrossingPhase>(aircraft.Phases!.Phases[0]);

        BasePhase? basePhaseInCircuit = aircraft.Phases.Phases.OfType<BasePhase>().FirstOrDefault();
        Assert.NotNull(basePhaseInCircuit);
        Assert.Null(basePhaseInCircuit!.FinalDistanceNm);
    }

    // ───────────────────────────────────────────────────────────────────────
    // Sanity check: base heading matches expected pattern geometry
    // ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void ERB_NoDistance_BasePhaseWaypointsHaveRightBaseHeading()
    {
        RunwayInfo runway = MakeOak28R();
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 2.0, crossTrackRightNm: 3.0);
        AircraftState aircraft = MakeAircraft(lat, lon, 2000, heading: 90);
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Right,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        var basePhase = (BasePhase)aircraft.Phases!.Phases[0];
        Assert.NotNull(basePhase.Waypoints);

        // Right base for rwy 292° → base heading 292 + 90 - 180 = 202°
        double baseHdg = basePhase.Waypoints!.BaseHeading.Degrees;
        _output.WriteLine($"BaseHeading={baseHdg:F1}° (expected ~202°)");
        Assert.InRange(baseHdg, 200.0, 204.0);
    }

    [Fact]
    public void ELB_NoDistance_BasePhaseWaypointsHaveLeftBaseHeading()
    {
        RunwayInfo runway = MakeOak28R();
        (double lat, double lon) = PositionFromThreshold(runway, alongTrackOutboundNm: 2.0, crossTrackRightNm: -3.0);
        AircraftState aircraft = MakeAircraft(lat, lon, 2000, heading: 90);
        aircraft.Phases!.AssignedRunway = runway;

        PatternCommandHandler.TryEnterPattern(
            aircraft,
            new EnterPatternRequest
            {
                AtOrAboveFt = null,
                RequestedDirection = PatternDirection.Left,
                EntryLeg = PatternEntryLeg.Base,
                RunwayId = "28R",
                FinalDistanceNm = null,
                ActiveRunways = ActiveRunways.Empty,
                WarnRunwayCrossing = true,
                GroundLayout = null,
            }
        );

        var basePhase = (BasePhase)aircraft.Phases!.Phases[0];
        Assert.NotNull(basePhase.Waypoints);

        // Left base for rwy 292° → base heading 292 - 90 + 180 = 22° (wraps via reciprocal + (-90))
        double baseHdg = basePhase.Waypoints!.BaseHeading.Degrees;
        _output.WriteLine($"BaseHeading={baseHdg:F1}° (expected ~22°)");
        Assert.InRange(baseHdg, 20.0, 24.0);
    }
}
