using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using static Yaat.Sim.Tests.DctKeepsApproachTestKit;

namespace Yaat.Sim.Tests;

/// <summary>
/// A go-around on a published missed approach flies the final approach course, wind-corrected, to the missed approach point
/// before any turn (AIM 5-4-21.b), the MAP being the threshold when the procedure codes a runway fix there and passed on the
/// perpendicular to the final approach course through it. A missed approach whose first leg is a fix (KSFO ILS 28R: CF VIKYU
/// at or above 3,000; ILS 28L: CF OLYMM at or above 4,000) hands over to its navigation at the MAP, or once 400 ft above the
/// field when that comes later, instead of climbing on runway heading to the missed altitude first. Real KSFO CIFP.
/// </summary>
public class MissedApproachMapGateTests(ITestOutputHelper output)
{
    private const double NoTurnAglFt = 400.0;
    private const int OlymmAltitudeFt = 4000;

    /// <summary>
    /// ILS 28R, a go-around 2 NM before the threshold at 3,500, above the 3,000 missed approach altitude: it holds 3,500 and the
    /// final approach course to the threshold, and hands over to the missed navigation within a tick of crossing it.
    /// </summary>
    [Fact]
    public void FixFirstLeg_AboveTheClimbOut_TracksTheFinalApproachCourseToTheThreshold()
    {
        (SimulationEngine engine, AircraftState aircraft, Final final) = ShortFinal("I28R", ["CEPIN", "AXMUL"], 3000, a => DistanceNm(a) <= 2.0);
        aircraft.Altitude = 3500;
        aircraft.VerticalSpeed = 0;
        Send(engine, aircraft, "GA");
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);

        for (int t = 1; !final.IsPast(aircraft); t++)
        {
            Assert.True(t < 300, "never reached the threshold");
            Assert.Equal(PhaseStatus.Active, goAround.Status);
            engine.TickOneSecond();
            Assert.True(aircraft.Altitude >= 3499.5, $"t={t}: descended to {aircraft.Altitude:F1}, below 3,500");
            if (!final.IsPast(aircraft))
            {
                double off = final.Course.AbsAngleTo(aircraft.TrueTrack);
                Assert.True(off <= 2.0, $"t={t}: track {aircraft.TrueTrack.Degrees:F1} is {off:F1} deg off the final approach course");
                Assert.Equal(PhaseStatus.Active, goAround.Status);
            }
        }

        AssertCompletesWithinOneTick(engine, goAround);
    }

    /// <summary>
    /// ILS 28L, a go-around at decision altitude (200 ft above the field on the glidepath): it hands over at the threshold or
    /// at 400 ft above the field, whichever is later, well below 1,500 ft, to the missed navigation toward OLYMM, which climbs
    /// on to 4,000.
    /// </summary>
    [Fact]
    public void FixFirstLeg_AtDecisionAltitude_HandsOverAtTheLaterOfTheThresholdAnd400Ft()
    {
        (SimulationEngine engine, AircraftState aircraft, Final final) = AtDecisionAltitude("I28L");
        Send(engine, aircraft, "GA");
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);

        AssertHandsOverAtTheLaterOfTheThresholdAnd400Ft(engine, aircraft, goAround, final);
        TickUntil(engine, aircraft, () => aircraft.Altitude >= OlymmAltitudeFt - 50, 600);
    }

    /// <summary>
    /// ILS 19L (CA 193.8 to 1,100), a go-around 0.4 NM before the threshold at 1,500: the MAP is the threshold, so it holds
    /// the final approach course and does not complete until it crosses the threshold, then completes within a tick.
    /// </summary>
    [Fact]
    public void RunwayMap_IsTheThreshold_OnTheTriggerPath()
    {
        (SimulationEngine engine, AircraftState aircraft, Final final) = ShortFinal("I19L", ["BERKS", "SHAKE"], 5000, a => DistanceNm(a) <= 0.4);
        aircraft.Altitude = 1500;
        aircraft.VerticalSpeed = 0;
        Send(engine, aircraft, "GA");
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);

        for (int t = 1; !final.IsPast(aircraft); t++)
        {
            Assert.True(t < 120, "never reached the threshold");
            Assert.Equal(PhaseStatus.Active, goAround.Status);
            double off = final.Course.AbsAngleTo(Assert.IsType<TrueHeading>(aircraft.Targets.TargetTrueHeading));
            Assert.True(off <= 0.5, $"t={t}: target heading {aircraft.Targets.TargetTrueHeading} is {off:F1} deg off the final approach course");
            engine.TickOneSecond();
        }

        AssertCompletesWithinOneTick(engine, goAround);
    }

    /// <summary>
    /// ILS 28R as in the first case, with a 20 kt direct crosswind from the go-around on: the final approach course is held
    /// as a track by the go-around itself, so the aircraft crosses the threshold within 0.05 NM of it.
    /// </summary>
    [Fact]
    public void FinalApproachCourse_IsWindCorrected_ToTheThreshold()
    {
        (SimulationEngine engine, AircraftState aircraft, Final final) = ShortFinal("I28R", ["CEPIN", "AXMUL"], 3000, a => DistanceNm(a) <= 2.0);
        aircraft.Altitude = 3500;
        aircraft.VerticalSpeed = 0;
        int from = (int)Math.Round((final.Course.Degrees + 90.0) % 360.0);
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = from, Speed = 20 }] };
        double startOff = final.CrossTrackNm(aircraft);
        Send(engine, aircraft, "GA");
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);

        for (int t = 1; !final.IsPast(aircraft); t++)
        {
            Assert.True(t < 300, "never reached the threshold");
            Assert.Equal(PhaseStatus.Active, goAround.Status);
            engine.TickOneSecond();
        }

        double off = final.CrossTrackNm(aircraft);
        output.WriteLine($"cross-track {startOff:F3} NM at the go-around, {off:F3} NM at the threshold");
        Assert.True(Math.Abs(off) < 0.05, $"crossed the threshold {off:F3} NM off the final approach course");
    }

    /// <summary>
    /// ILS 28L, a go-around with 3,000 only at decision altitude keeps the published missed approach: the missed navigation
    /// to OLYMM is queued, 3,000 is assigned, and the go-around hands over as a bare one does.
    /// </summary>
    [Fact]
    public void AltitudeOnlyGoAround_FixFirstLeg_KeepsThePublishedMissedAndHandsOverAtTheMap()
    {
        (SimulationEngine engine, AircraftState aircraft, Final final) = AtDecisionAltitude("I28L");
        CommandResult result = PatternCommandHandler.TryGoAround(new GoAroundCommand(null, 3000, null, RunwayHeading: false), aircraft, null);
        Assert.True(result.Success, result.Message);

        PhaseList phases = Assert.IsType<PhaseList>(aircraft.Phases);
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(phases.CurrentPhase);
        ApproachNavigationPhase missed = Assert.IsType<ApproachNavigationPhase>(phases.Phases[phases.CurrentIndex + 1]);
        Assert.True(missed.IsMissedApproach);
        Assert.Equal("OLYMM", missed.Fixes[0].Name);
        Assert.True(goAround.HandsOverAtMissedApproachPoint);
        Assert.Equal(3000, aircraft.Targets.AssignedAltitude);

        AssertHandsOverAtTheLaterOfTheThresholdAnd400Ft(engine, aircraft, goAround, final);
    }

    /// <summary>
    /// ILS 28L, a go-around at decision altitude snapshotted and restored mid-climb still hands over at the MAP: the restored
    /// go-around completes on the same tick as the one never restored.
    /// </summary>
    [Fact]
    public void HandOver_SurvivesASnapshotRoundTrip()
    {
        (SimulationEngine engine, AircraftState aircraft, Final _) = AtDecisionAltitude("I28L");
        Send(engine, aircraft, "GA");
        engine.TickOneSecond();
        engine.TickOneSecond();
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);

        AircraftState restored = RoundTrip(aircraft);
        SimulationEngine resumed = NewEngine("SFO");
        resumed.World.AddAircraft(restored);
        GoAroundPhase restoredGoAround = Assert.IsType<GoAroundPhase>(restored.Phases?.CurrentPhase);
        Assert.True(restoredGoAround.HandsOverAtMissedApproachPoint);

        int? original = null;
        int? copy = null;
        for (int t = 1; (original is null) || (copy is null); t++)
        {
            Assert.True(t < 300, "a go-around never completed");
            engine.TickOneSecond();
            resumed.TickOneSecond();
            original ??= (goAround.Status == PhaseStatus.Active) ? null : t;
            copy ??= (restoredGoAround.Status == PhaseStatus.Active) ? null : t;
        }

        output.WriteLine($"completed {original} s after the snapshot, restored {copy} s");
        Assert.Equal(original, copy);
    }

    /// <summary>
    /// KRFD ILS 7 (VA 068 to 3,000, then VM 068: no missed fix publishes an altitude): the go-around turns at the coded 3,000,
    /// so it climbs to it and does not hand over at the MAP.
    /// </summary>
    [Fact]
    public void CodedTurnAltitude_WithNoMissedAltitude_IsKept()
    {
        (SimulationEngine engine, AircraftState aircraft, Final _) = StraightIn("KRFD", "07", "I07", "CUDUP", 2500, 1.0);
        Assert.Equal(3000, aircraft.Phases?.ActiveApproach?.MissedApproachTurnTriggerFt);
        Send(engine, aircraft, "GA");
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);

        Assert.Equal(3000, goAround.TargetAltitude);
        Assert.Equal(3000, goAround.ClimbBeyondTriggerFt);
        Assert.False(goAround.HandsOverAtMissedApproachPoint);
    }

    /// <summary>
    /// MRT during a go-around 2 NM before the threshold turns it into a pattern climb-out: the next tick targets the runway
    /// heading, and the climb completes at its pattern target before the threshold, with no MAP wait.
    /// </summary>
    [Theory]
    [InlineData("I28L", "HEMAN", "DUYET", 3000)]
    [InlineData("I19L", "BERKS", "SHAKE", 5000)]
    public void RightTrafficDuringTheGoAround_DropsTheMissedApproachPointGate(string approachId, string iaf, string faf, int altitude)
    {
        (SimulationEngine engine, AircraftState aircraft, Final final) = ShortFinal(approachId, [iaf, faf], altitude, a => DistanceNm(a) <= 2.0);
        RunwayInfo runway = Assert.IsType<RunwayInfo>(aircraft.Phases?.AssignedRunway);
        Send(engine, aircraft, "GA");
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);
        engine.TickOneSecond();
        Send(engine, aircraft, "MRT");
        Assert.Same(goAround, aircraft.Phases?.CurrentPhase);
        Assert.Null(goAround.ClimbBeyondTriggerFt);
        Assert.False(goAround.HandsOverAtMissedApproachPoint);

        engine.TickOneSecond();
        double off = runway.TrueHeading.AbsAngleTo(Assert.IsType<TrueHeading>(aircraft.Targets.TargetTrueHeading));
        Assert.True(off <= 0.1, $"target heading {aircraft.Targets.TargetTrueHeading} is {off:F2} deg off the runway heading");
        int target = Assert.NotNull(goAround.TargetAltitude);
        for (int t = 1; goAround.Status == PhaseStatus.Active; t++)
        {
            Assert.True(t < 120, "the pattern climb-out never completed");
            Assert.False(final.IsPast(aircraft), $"t={t}: at {aircraft.Altitude:F0} ft past the threshold, still waiting");
            engine.TickOneSecond();
        }

        output.WriteLine($"completed at {aircraft.Altitude:F0} ft for a {target} ft pattern climb-out");
        Assert.True(aircraft.Altitude >= target - 50, $"completed at {aircraft.Altitude:F0} ft, below the {target} ft target");
    }

    /// <summary>
    /// A go-around with 3,000 only on an approach whose missed approach cannot be built (its procedure did not survive)
    /// replaces the approach as any override does: no missed navigation, the clearance ends, no MAP hand-over.
    /// </summary>
    [Fact]
    public void AltitudeOnlyGoAround_WithNoMissedPhasesBuilt_EndsTheApproach()
    {
        (SimulationEngine _, AircraftState aircraft, Final _) = AtDecisionAltitude("I28L");
        ApproachClearance cleared = Assert.IsType<ApproachClearance>(aircraft.Phases?.ActiveApproach);
        aircraft.Phases!.ActiveApproach = new ApproachClearance
        {
            ApproachId = cleared.ApproachId,
            AirportCode = cleared.AirportCode,
            RunwayId = cleared.RunwayId,
            FinalApproachCourse = cleared.FinalApproachCourse,
            TransitionName = cleared.TransitionName,
            MissedApproachFixes = cleared.MissedApproachFixes,
            Procedure = null,
        };

        CommandResult result = PatternCommandHandler.TryGoAround(new GoAroundCommand(null, 3000, null, RunwayHeading: false), aircraft, null);
        Assert.True(result.Success, result.Message);

        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(aircraft.Phases.CurrentPhase);
        Assert.DoesNotContain(aircraft.Phases.Phases, p => p is ApproachNavigationPhase { IsMissedApproach: true });
        Assert.Null(aircraft.Phases.ActiveApproach);
        Assert.False(goAround.HandsOverAtMissedApproachPoint);
        Assert.Equal(3000, goAround.TargetAltitude);
    }

    /// <summary>
    /// ILS 19L, a go-around snapshotted 0.4 NM before the threshold by an older build, which carried the MAP as a distance
    /// from the threshold (0.5 NM) and no MAP position: restored, it takes the threshold as its MAP and does not complete
    /// until it crosses it.
    /// </summary>
    [Fact]
    public void OlderSnapshot_WithAMapDistance_TakesTheThresholdAsTheMap()
    {
        (SimulationEngine engine, AircraftState aircraft, Final final) = ShortFinal("I19L", ["BERKS", "SHAKE"], 5000, a => DistanceNm(a) <= 0.4);
        aircraft.Altitude = 1500;
        aircraft.VerticalSpeed = 0;
        Send(engine, aircraft, "GA");
        Assert.IsType<GoAroundPhase>(aircraft.Phases?.CurrentPhase);

        string json = JsonSerializer.Serialize(aircraft.ToSnapshot(), RecordingJsonOptions.Default);
        JsonNode root = Assert.IsType<JsonNode>(JsonNode.Parse(json), exactMatch: false);
        JsonObject goAroundDto = Assert.Single(Objects(root), o => o.ContainsKey("ClimbBeyondTriggerFt") && o.ContainsKey("MapInboundCourseDeg"));
        Assert.True(goAroundDto.Remove("MapFixLat"));
        Assert.True(goAroundDto.Remove("MapFixLon"));
        goAroundDto["MapDistanceNm"] = 0.5;
        AircraftSnapshotDto dto = Assert.IsType<AircraftSnapshotDto>(
            JsonSerializer.Deserialize<AircraftSnapshotDto>(root.ToJsonString(), RecordingJsonOptions.Default)
        );
        var restored = AircraftState.FromSnapshot(dto, null);
        SimulationEngine resumed = NewEngine("SFO");
        resumed.World.AddAircraft(restored);
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(restored.Phases?.CurrentPhase);

        for (int t = 1; !final.IsPast(restored); t++)
        {
            Assert.True(t < 120, "never reached the threshold");
            Assert.Equal(PhaseStatus.Active, goAround.Status);
            resumed.TickOneSecond();
        }

        AssertCompletesWithinOneTick(resumed, goAround);
    }

    /// <summary>
    /// ILS 28L at decision altitude with no runway to take a threshold from and a runway-fix MAP: there is no MAP position, so
    /// the gate is open and the go-around hands over once 400 ft above the field, before the threshold.
    /// </summary>
    [Fact]
    public void NoMapPosition_OpensTheGate()
    {
        (SimulationEngine engine, AircraftState aircraft, Final final) = AtDecisionAltitude("I28L");
        aircraft.Phases!.AssignedRunway = null;
        Send(engine, aircraft, "GA");
        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(aircraft.Phases.CurrentPhase);
        Assert.True(goAround.HandsOverAtMissedApproachPoint);

        for (int t = 1; goAround.Status == PhaseStatus.Active; t++)
        {
            Assert.True(t < 120, "the go-around never completed");
            engine.TickOneSecond();
        }

        output.WriteLine($"completed at {aircraft.Altitude:F0} ft, past the threshold: {final.IsPast(aircraft)}");
        Assert.False(final.IsPast(aircraft), "waited for the threshold with no MAP position");
        Assert.True(aircraft.Altitude - final.FieldElevationFt >= NoTurnAglFt - 50, $"completed at {aircraft.Altitude:F0} ft, below 400 ft");
    }

    private static IEnumerable<JsonObject> Objects(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            yield return obj;
            foreach (KeyValuePair<string, JsonNode?> property in obj)
            {
                foreach (JsonObject inner in Objects(property.Value))
                {
                    yield return inner;
                }
            }
        }
        else if (node is JsonArray array)
        {
            foreach (JsonNode? item in array)
            {
                foreach (JsonObject inner in Objects(item))
                {
                    yield return inner;
                }
            }
        }
    }

    /// <summary>
    /// A C172 4 NM outside <paramref name="faf"/> on the runway course at <paramref name="fafAltitudeFt"/>, cleared straight in
    /// for <paramref name="approachId"/> and to land, flown to <paramref name="toThresholdNm"/> from the threshold.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft, Final Final) StraightIn(
        string airport,
        string runwayId,
        string approachId,
        string faf,
        int fafAltitudeFt,
        double toThresholdNm
    )
    {
        TestVnasData.EnsureInitialized();
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway(airport, runwayId));
        LatLon fafAt = FixPosition(faf);
        LatLon position = GeoMath.ProjectPoint(fafAt, new TrueHeading((runway.TrueHeading.Degrees + 180.0) % 360.0), 4.0);
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, fafAt)),
            Altitude = fafAltitudeFt,
            IndicatedAirspeed = 100,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = airport,
                Route = faf,
            },
        };
        aircraft.FlightPlan.FlightRules = "IFR";
        aircraft.Targets.AssignedAltitude = fafAltitudeFt;
        aircraft.Targets.TargetAltitude = fafAltitudeFt;
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = faf, Position = fafAt });
        aircraft.Approach.Expected = approachId;
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        SimulationEngine engine = NewEngine(airport[1..]);
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, $"CAPP {approachId}");
        Send(engine, aircraft, "CLAND");
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        TickUntil(
            engine,
            aircraft,
            () =>
                (aircraft.Phases?.CurrentPhase is FinalApproachPhase)
                && (-GeoMath.AlongTrackDistanceNm(aircraft.Position, threshold, runway.TrueHeading) <= toThresholdNm),
            900
        );
        ApproachClearance clearance = Assert.IsType<ApproachClearance>(aircraft.Phases?.ActiveApproach);
        return (engine, aircraft, new Final(threshold, clearance.FinalApproachCourse, runway.ElevationFt));
    }

    /// <summary>The runway's threshold, the final approach course (true) and the field elevation the go-around reads.</summary>
    private sealed record Final(LatLon Threshold, TrueHeading Course, double FieldElevationFt)
    {
        /// <summary>Across the perpendicular to the final approach course through the threshold.</summary>
        public bool IsPast(AircraftState aircraft) => GeoMath.AlongTrackDistanceNm(aircraft.Position, Threshold, Course) >= 0.0;

        public double CrossTrackNm(AircraftState aircraft) => GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, Threshold, Course);
    }

    private static double DistanceNm(AircraftState aircraft)
    {
        RunwayInfo runway = Assert.IsType<RunwayInfo>(aircraft.Phases?.AssignedRunway);
        return GeoMath.DistanceNm(aircraft.Position, new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude));
    }

    /// <summary>
    /// A B738 inbound to <paramref name="route"/>'s first fix at <paramref name="altitude"/>, cleared for the KSFO
    /// <paramref name="approachId"/>, cleared to land and flown down the final until <paramref name="reached"/>.
    /// </summary>
    private static (SimulationEngine Engine, AircraftState Aircraft, Final Final) ShortFinal(
        string approachId,
        List<string> route,
        double altitude,
        Func<AircraftState, bool> reached
    ) => ShortFinal("KSFO", approachId, route, altitude, reached);

    /// <summary>The same at <paramref name="airport"/>.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft, Final Final) ShortFinal(
        string airport,
        string approachId,
        List<string> route,
        double altitude,
        Func<AircraftState, bool> reached
    )
    {
        AircraftState aircraft = InboundAircraft(airport, approachId, route, 0, altitude);
        aircraft.AircraftType = "B738";
        aircraft.IndicatedAirspeed = 180;
        aircraft.FlightPlan.FlightRules = "IFR";
        SimulationEngine engine = NewEngine(airport[1..]);
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, $"CAPP {approachId}");
        // Cleared to land, so the final approach does not go around on its own at the MAP.
        Send(engine, aircraft, "CLAND");
        TickUntil(engine, aircraft, () => (aircraft.Phases?.CurrentPhase is FinalApproachPhase or LandingPhase) && reached(aircraft), 2400);
        ApproachClearance clearance = Assert.IsType<ApproachClearance>(aircraft.Phases?.ActiveApproach);
        RunwayInfo runway = Assert.IsType<RunwayInfo>(aircraft.Phases?.AssignedRunway);
        var final = new Final(new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), clearance.FinalApproachCourse, runway.ElevationFt);
        return (engine, aircraft, final);
    }

    private static (SimulationEngine Engine, AircraftState Aircraft, Final Final) AtDecisionAltitude(string approachId)
    {
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KSFO", approachId[1..]));
        return ShortFinal(approachId, ["HEMAN", "DUYET"], 3000, a => a.Altitude - runway.ElevationFt <= 200.0);
    }

    /// <summary>The go-around has completed, or completes on the next tick.</summary>
    private static void AssertCompletesWithinOneTick(SimulationEngine engine, GoAroundPhase goAround)
    {
        if (goAround.Status == PhaseStatus.Active)
        {
            engine.TickOneSecond();
        }

        Assert.NotEqual(PhaseStatus.Active, goAround.Status);
    }

    /// <summary>
    /// Ticks the go-around to completion: it completes on the tick the later of the threshold crossing and 400 ft above the
    /// field is reached, or the next, below 1,500 ft, and the missed navigation toward OLYMM runs from there.
    /// </summary>
    private void AssertHandsOverAtTheLaterOfTheThresholdAnd400Ft(SimulationEngine engine, AircraftState aircraft, GoAroundPhase goAround, Final final)
    {
        int? crossed = final.IsPast(aircraft) ? 0 : null;
        int? above = (aircraft.Altitude - final.FieldElevationFt >= NoTurnAglFt) ? 0 : null;
        int done = 0;
        for (int t = 1; goAround.Status == PhaseStatus.Active; t++)
        {
            Assert.True(t < 300, "the go-around never completed");
            engine.TickOneSecond();
            crossed ??= final.IsPast(aircraft) ? t : null;
            above ??= (aircraft.Altitude - final.FieldElevationFt >= NoTurnAglFt) ? t : null;
            done = t;
        }

        output.WriteLine($"threshold at t={crossed}, 400 ft at t={above}, completed at t={done}, {aircraft.Altitude:F0} ft");
        int later = Math.Max(Assert.NotNull(crossed), Assert.NotNull(above));
        Assert.InRange(done, later, later + 1);
        Assert.True(aircraft.Altitude < 1500, $"completed at {aircraft.Altitude:F0} ft, not at the MAP");

        ApproachNavigationPhase missed = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(missed.IsMissedApproach);
        Assert.Equal("OLYMM", missed.Fixes[0].Name);
        engine.TickOneSecond();
        Assert.Contains(aircraft.Targets.NavigationRoute, n => n.Name == "OLYMM");
    }
}
