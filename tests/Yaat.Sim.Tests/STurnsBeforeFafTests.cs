using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests;

/// <summary>
/// S-turns (MRS/MLS) given on the approach navigation before the final approach fix are flown: the approach navigation is
/// suspended, the S-turns are flown, and the approach navigation resumes at the first fix still ahead of the aircraft, never
/// a fix it has passed (YAAT-3037). An ATC speed stays in force through them; with none, the aircraft keeps its approach
/// speed and never slows to holding speed. Real KSFO CIFP: ILS 28R (CEPIN, FAF AXMUL) and ILS 28L (HEMAN, FAF DUYET).
/// </summary>
public class STurnsBeforeFafTests(ITestOutputHelper output)
{
    private const string Callsign = "UAL123";

    [Fact]
    public void Mrs_OutsideTheFaf_FliesTwoTurns_ResumesTheApproach_AndLands()
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = OnApproachNav("I28R", "28R", "CEPIN");
        TickUntil(engine, aircraft, () => OnNav(aircraft) && (ThresholdNm(aircraft, runway) <= 9.5), 600);

        Send(engine, aircraft, "MRS");
        (double right, double left, bool rightFirst) = FlyTheSTurns(engine, aircraft);

        Assert.True(rightFirst, "the first S-turn was not to the right");
        Assert.InRange(right, 20.0, 35.0);
        Assert.InRange(left, 20.0, 35.0);
        Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        TickUntil(engine, aircraft, () => aircraft.Phases?.CurrentPhase is FinalApproachPhase, 600);
        TickUntil(engine, aircraft, () => aircraft.IsOnGround, 900);
        Assert.Equal("28R", aircraft.Phases?.AssignedRunway?.Designator);
    }

    [Fact]
    public void Mls1_OutsideTheFaf_FliesOneTurn_ResumesTheApproach_AndLands()
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = OnApproachNav("I28L", "28L", "HEMAN");
        TickUntil(engine, aircraft, () => OnNav(aircraft) && (ThresholdNm(aircraft, runway) <= 7.0), 600);

        Send(engine, aircraft, "MLS 1");
        ApproachNavigationPhase resume = QueuedResume(aircraft);
        Assert.NotNull(resume.ResumeFromFixIndex);
        (double right, double left, bool rightFirst) = FlyTheSTurns(engine, aircraft);
        double pastDuyetNm = GeoMath.AlongTrackDistanceNmRaw(
            aircraft.Position,
            DctKeepsApproachTestKit.FixPosition("DUYET"),
            GeoMath.BearingTo(DctKeepsApproachTestKit.FixPosition("HEMAN"), DctKeepsApproachTestKit.FixPosition("DUYET"))
        );
        output.WriteLine(
            $"past DUYET {pastDuyetNm:F2} nm, resume index {resume.CurrentFixIndex}/{resume.Fixes.Count} "
                + $"[{string.Join(" ", resume.Fixes.Select(f => f.Name))}], on {aircraft.Phases?.CurrentPhase?.Name}"
        );

        Assert.False(rightFirst, "the S-turn was not to the left");
        Assert.InRange(left, 20.0, 35.0);
        Assert.True(right < 10.0, $"one S-turn left swung {right:F1} deg right of the final heading");
        // The S-turn ends short of DUYET (the FAF) on the leg into it, so the resume starts at DUYET, not past it; it is within
        // the arrival distance of DUYET and sequences it on its first tick, and FinalApproach follows on the S-turn's last tick.
        Assert.True(pastDuyetNm < 0, $"fixture: the S-turn ended {pastDuyetNm:F2} nm past DUYET");
        Assert.Equal(1, resume.ResumeFromFixIndex);
        Assert.Equal(resume.Fixes.Count, resume.CurrentFixIndex);
        Assert.IsType<FinalApproachPhase>(aircraft.Phases?.CurrentPhase);
        TickUntil(engine, aircraft, () => aircraft.IsOnGround, 900);
        Assert.Equal("28L", aircraft.Phases?.AssignedRunway?.Designator);
    }

    [Fact]
    public void Mrs_ResumesAtTheFixItFlewTo_OrALaterOne_NeverAPassedFix()
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = OnApproachNav("I28R", "28R", "CEPIN");
        double cepinNm = FixThresholdNm("CEPIN", runway);
        TickUntil(engine, aircraft, () => OnNav(aircraft) && (ThresholdNm(aircraft, runway) <= cepinNm + 1.0), 600);
        ApproachNavigationPhase before = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal("CEPIN", before.Fixes[before.CurrentFixIndex].Name);
        List<string> names = [.. before.Fixes.Select(f => f.Name)];

        Send(engine, aircraft, "MRS");
        FlyTheSTurns(engine, aircraft);

        ApproachNavigationPhase resumed = Assert.IsType<ApproachNavigationPhase>(aircraft.Phases?.CurrentPhase);
        Assert.NotSame(before, resumed);
        string fix = resumed.Fixes[resumed.CurrentFixIndex].Name;
        output.WriteLine($"resumed at {fix}, {ThresholdNm(aircraft, runway):F2} nm from the threshold (CEPIN {cepinNm:F2})");
        Assert.True(names.IndexOf(fix) >= names.IndexOf("CEPIN"), $"the resume went back to {fix}");
        if (resumed.CurrentFixIndex < resumed.Fixes.Count - 1)
        {
            Assert.True(
                FixThresholdNm(fix, runway) <= ThresholdNm(aircraft, runway) + 0.3,
                $"the resume targets {fix}, which the aircraft has passed"
            );
        }
    }

    [Fact]
    public void Mrs_TwoMilesOutsideTheFaf_NeverTurnsBackToAPassedFix()
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = OnApproachNav("I28R", "28R", "CEPIN");
        double axmulNm = FixThresholdNm("AXMUL", runway);
        TickUntil(engine, aircraft, () => OnNav(aircraft) && (ThresholdNm(aircraft, runway) <= axmulNm + 2.0), 600);

        Send(engine, aircraft, "MRS");
        FlyTheSTurns(engine, aircraft);

        double course = runway.TrueHeading.Degrees;
        bool sawFinal = false;
        int t = 0;
        for (; (t < 900) && (!aircraft.IsOnGround); t++)
        {
            double off = Math.Abs(((aircraft.TrueHeading.Degrees - course + 540.0) % 360.0) - 180.0);
            Assert.True(off <= 35.0, $"t={t}: heading {aircraft.TrueHeading.Degrees:F0}, {off:F0} deg off the final course");
            sawFinal |= aircraft.Phases?.CurrentPhase is FinalApproachPhase;
            engine.TickOneSecond();
        }

        Assert.True(aircraft.IsOnGround, "the aircraft never landed");
        Assert.True(sawFinal, "FinalApproachPhase never followed the S-turns");
        Assert.Equal("28R", aircraft.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>
    /// KMRY ILS 10R from SNS: the leg SNS → ZEBED runs west and turns more than 60 deg at ZEBED (the IF) onto ZEBED → MINCK
    /// (the FAF). Abeam the field on SNS → ZEBED the aircraft is nearer the threshold than ZEBED, yet ZEBED is still ahead on
    /// the leg into it, so it is not passed; past it on that leg it is, and past MINCK on the leg into MINCK every fix is.
    /// </summary>
    [Fact]
    public void FirstFixNotPassed_OnABentLeg_JudgesEachFixOnTheLegIntoIt()
    {
        TestVnasData.EnsureInitialized();
        LatLon sns = DctKeepsApproachTestKit.FixPosition("SNS");
        LatLon zebed = DctKeepsApproachTestKit.FixPosition("ZEBED");
        LatLon minck = DctKeepsApproachTestKit.FixPosition("MINCK");
        double inbound = GeoMath.BearingTo(sns, zebed);
        double final = GeoMath.BearingTo(zebed, minck);
        double bend = Math.Abs(((final - inbound + 540.0) % 360.0) - 180.0);
        Assert.True(bend >= 60.0, $"fixture: the leg turns only {bend:F0} deg at ZEBED");
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("MRY", "10R"));
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);

        LatLon abeam = GeoMath.ProjectPoint(sns, new TrueHeading(inbound), GeoMath.AlongTrackDistanceNmRaw(threshold, sns, inbound));
        Assert.True(GeoMath.DistanceNm(abeam, threshold) < GeoMath.DistanceNm(zebed, threshold), "fixture: abeam is not nearer the threshold");
        Assert.True(GeoMath.AlongTrackDistanceNmRaw(abeam, zebed, inbound) < 0, "fixture: abeam is not short of ZEBED");

        var phase = new ApproachNavigationPhase
        {
            Fixes =
            [
                new ApproachFix("SNS", sns.Lat, sns.Lon),
                new ApproachFix("ZEBED", zebed.Lat, zebed.Lon, Role: CifpFixRole.IF),
                new ApproachFix("MINCK", minck.Lat, minck.Lon, Role: CifpFixRole.FAF),
            ],
        };

        Assert.Equal(1, phase.FirstFixNotPassed(1, ContextAt(abeam)));
        Assert.Equal(2, phase.FirstFixNotPassed(1, ContextAt(GeoMath.ProjectPoint(zebed, new TrueHeading(inbound), 0.3))));
        Assert.Equal(3, phase.FirstFixNotPassed(2, ContextAt(GeoMath.ProjectPoint(minck, new TrueHeading(final), 0.3))));
        // Abeam the field is past MINCK on the leg into it (ZEBED → MINCK runs back toward the field).
        Assert.Equal(3, phase.FirstFixNotPassed(2, ContextAt(abeam)));

        // The SNS transition ends at ZEBED where the common legs begin at it: the second ZEBED is judged on SNS → ZEBED.
        var sameSpot = new ApproachNavigationPhase
        {
            Fixes =
            [
                new ApproachFix("SNS", sns.Lat, sns.Lon),
                new ApproachFix("ZEBED", zebed.Lat, zebed.Lon),
                new ApproachFix("ZEBED", zebed.Lat, zebed.Lon, Role: CifpFixRole.IF),
                new ApproachFix("MINCK", minck.Lat, minck.Lon, Role: CifpFixRole.FAF),
            ],
        };
        Assert.Equal(2, sameSpot.FirstFixNotPassed(2, ContextAt(abeam)));
        Assert.Equal(3, sameSpot.FirstFixNotPassed(2, ContextAt(GeoMath.ProjectPoint(zebed, new TrueHeading(inbound), 0.3))));
        // From the first ZEBED, 0.3 nm past it on SNS → ZEBED: both ZEBEDs are passed, judged on SNS → ZEBED, and MINCK is not.
        Assert.Equal(3, sameSpot.FirstFixNotPassed(1, ContextAt(GeoMath.ProjectPoint(zebed, new TrueHeading(inbound), 0.3))));

        // A list that starts at ZEBED has no inbound leg, so the first fix is judged on the leg out of it (ZEBED → MINCK): 0.3 nm
        // short of ZEBED on SNS → ZEBED lies past both ZEBEDs on that course, and short of MINCK.
        var startsAtTheFix = new ApproachNavigationPhase
        {
            Fixes =
            [
                new ApproachFix("ZEBED", zebed.Lat, zebed.Lon),
                new ApproachFix("ZEBED", zebed.Lat, zebed.Lon, Role: CifpFixRole.IF),
                new ApproachFix("MINCK", minck.Lat, minck.Lon, Role: CifpFixRole.FAF),
            ],
        };
        LatLon shortOfZebed = GeoMath.ProjectPoint(zebed, new TrueHeading(inbound + 180.0), 0.3);
        Assert.Equal(2, startsAtTheFix.FirstFixNotPassed(0, ContextAt(shortOfZebed)));
    }

    [Fact]
    public void Mrs_WithAnAtcSpeed_KeepsTheAtcSpeedThroughTheSTurns()
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = OnApproachNav("I28R", "28R", "CEPIN");
        TickUntil(engine, aircraft, () => OnNav(aircraft) && (ThresholdNm(aircraft, runway) <= 10.5), 600);
        Send(engine, aircraft, "SPD 180");
        Tick(engine, 3);

        Send(engine, aircraft, "MRS");
        int ticks = 0;
        for (; (ticks < 300) && (aircraft.Phases?.CurrentPhase is STurnPhase); ticks++)
        {
            // A target reached is retired, the aircraft then holding it: the speed in force is the target or the airspeed.
            Assert.Equal(180, aircraft.Targets.AssignedSpeed);
            Assert.Equal(180.0, aircraft.Targets.TargetSpeed ?? aircraft.IndicatedAirspeed, 0.5);
            engine.TickOneSecond();
        }

        Assert.True(ticks > 10, $"the S-turns lasted {ticks} s");
    }

    [Fact]
    public void Mrs_WithNoAtcSpeed_NeverSlowsBelowTheApproachSpeed()
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = OnApproachNav("I28R", "28R", "CEPIN");
        TickUntil(engine, aircraft, () => OnNav(aircraft) && (ThresholdNm(aircraft, runway) <= 9.5), 600);
        Assert.Null(aircraft.Targets.AssignedSpeed);
        double held = aircraft.Targets.TargetSpeed ?? aircraft.IndicatedAirspeed;

        Send(engine, aircraft, "MRS");
        int ticks = 0;
        for (; (ticks < 300) && (aircraft.Phases?.CurrentPhase is STurnPhase); ticks++)
        {
            double target = aircraft.Targets.TargetSpeed ?? aircraft.IndicatedAirspeed;
            Assert.True(target >= held - 0.5, $"t={ticks}: target {target:F1} kt, below the {held:F1} kt held at the MRS");
            engine.TickOneSecond();
        }

        Assert.True(ticks > 10, $"the S-turns lasted {ticks} s");
    }

    [Fact]
    public void SnapshotMidSTurn_KeepsTheSpeedFlagAndTheResumeIndex_AndRunsIdentically()
    {
        (SimulationEngine engine, AircraftState aircraft, RunwayInfo runway) = OnApproachNav("I28R", "28R", "CEPIN");
        TickUntil(engine, aircraft, () => OnNav(aircraft) && (ThresholdNm(aircraft, runway) <= 9.5), 600);
        Send(engine, aircraft, "MRS");
        Tick(engine, 8);
        Assert.IsType<STurnPhase>(aircraft.Phases?.CurrentPhase);

        StateSnapshotDto snapshot = engine.CaptureSnapshot();
        SimulationEngine restoredEngine = DctKeepsApproachTestKit.NewEngine("SFO");
        restoredEngine.RestoreFromSnapshot(snapshot);
        AircraftState restored = Assert.IsType<AircraftState>(restoredEngine.FindAircraft(Callsign));

        STurnPhase sturn = Assert.IsType<STurnPhase>(restored.Phases?.CurrentPhase);
        Assert.True(sturn.KeepApproachSpeed);
        ApproachNavigationPhase original = QueuedResume(aircraft);
        ApproachNavigationPhase queued = QueuedResume(restored);
        Assert.NotNull(original.ResumeFromFixIndex);
        Assert.Equal(original.ResumeFromFixIndex, queued.ResumeFromFixIndex);
        Assert.Equal(PhaseTree(aircraft), PhaseTree(restored));

        // A follower's latched spacing ceiling survives the resume, as it survives the snapshot.
        var latched = ApproachNavigationPhase.FromSnapshot(
            new ApproachNavigationPhaseDto
            {
                Status = 0,
                ElapsedSeconds = 0,
                Fixes = [.. original.Fixes.Select(f => f.ToSnapshot())],
                CurrentFixIndex = 1,
                SpacingCeilingKts = 190,
            }
        );
        Assert.Equal(190, Assert.IsType<ApproachNavigationPhaseDto>(latched.CloneForSTurnResume().ToSnapshot()).SpacingCeilingKts);

        for (int t = 0; t < 60; t++)
        {
            engine.TickOneSecond();
            restoredEngine.TickOneSecond();
            Assert.Equal(aircraft.Position.Lat, restored.Position.Lat);
            Assert.Equal(aircraft.Position.Lon, restored.Position.Lon);
            Assert.Equal(aircraft.Altitude, restored.Altitude);
            Assert.Equal(aircraft.IndicatedAirspeed, restored.IndicatedAirspeed);
            Assert.Equal(aircraft.TrueHeading.Degrees, restored.TrueHeading.Degrees);
        }

        Assert.Equal(PhaseTree(aircraft), PhaseTree(restored));
    }

    private static ApproachNavigationPhase QueuedResume(AircraftState aircraft)
    {
        List<Phase> phases = [.. Assert.IsType<PhaseList>(aircraft.Phases).Phases];
        int at = phases.FindIndex(p => p is STurnPhase);
        Assert.True(at >= 0, "no S-turn phase in the list");
        return Assert.IsType<ApproachNavigationPhase>(phases[at + 1]);
    }

    private static PhaseContext ContextAt(LatLon position)
    {
        var aircraft = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "B738",
            Position = position,
            Phases = new PhaseList(),
        };
        return CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
    }

    private static string PhaseTree(AircraftState aircraft) =>
        JsonSerializer.Serialize(Assert.IsType<PhaseList>(aircraft.Phases).ToSnapshot(), RecordingJsonOptions.Default);

    /// <summary>
    /// Flies the S-turns to their end: the largest right and left deviations from the heading at the start, and whether the
    /// first deviation past 20 deg was to the right.
    /// </summary>
    private (double Right, double Left, bool RightFirst) FlyTheSTurns(SimulationEngine engine, AircraftState aircraft)
    {
        Assert.IsType<STurnPhase>(aircraft.Phases?.CurrentPhase);
        double final = aircraft.TrueHeading.Degrees;
        double right = 0;
        double left = 0;
        bool? rightFirst = null;
        int t = 0;
        for (; (t < 300) && (aircraft.Phases?.CurrentPhase is STurnPhase); t++)
        {
            engine.TickOneSecond();
            double dev = ((aircraft.TrueHeading.Degrees - final + 540.0) % 360.0) - 180.0;
            right = Math.Max(right, dev);
            left = Math.Max(left, -dev);
            if ((rightFirst is null) && (Math.Abs(dev) > 20.0))
            {
                rightFirst = dev > 0;
            }
        }

        output.WriteLine($"S-turns: {t} s, right {right:F1}, left {left:F1}; then {aircraft.Phases?.CurrentPhase?.Name}");
        Assert.True(t > 10, $"the S-turns ended after {t} s");
        Assert.True(t < 300, "the S-turns never ended");
        return (right, left, rightFirst ?? false);
    }

    /// <summary>
    /// A B738 three miles outside <paramref name="ifFix"/> on the extended runway centreline, heading inbound direct to it
    /// at its published altitude, cleared <paramref name="approachId"/> and to land.
    /// </summary>
    private (SimulationEngine Engine, AircraftState Aircraft, RunwayInfo Runway) OnApproachNav(string approachId, string rwyId, string ifFix)
    {
        TestVnasData.EnsureInitialized();
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", rwyId));
        LatLon fix = DctKeepsApproachTestKit.FixPosition(ifFix);
        LatLon position = GeoMath.ProjectPoint(fix, new TrueHeading(runway.TrueHeading.Degrees + 180.0), 3.0);
        var aircraft = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "B738",
            TrueHeading = new TrueHeading(GeoMath.BearingTo(position, fix)),
            Altitude = 3100,
            IndicatedAirspeed = 210,
            Position = position,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KLAX",
                Destination = "KSFO",
                Route = ifFix,
            },
        };
        aircraft.Targets.AssignedAltitude = 3100;
        aircraft.Targets.TargetAltitude = 3100;
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = ifFix, Position = fix });
        aircraft.Approach.Expected = approachId;
        aircraft.HasMadeInitialContact = true;
        aircraft.HasControllerAcknowledgedInitialContact = true;
        SimulationEngine engine = DctKeepsApproachTestKit.NewEngine("SFO");
        engine.World.AddAircraft(aircraft);
        Send(engine, aircraft, $"CAPP {approachId}");
        Send(engine, aircraft, "CLAND");
        Assert.True(OnNav(aircraft), $"fixture: cleared {approachId}, the aircraft is on {aircraft.Phases?.CurrentPhase?.Name}");
        return (engine, aircraft, runway);
    }

    private static bool OnNav(AircraftState aircraft) => aircraft.Phases?.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: false };

    private static double ThresholdNm(AircraftState aircraft, RunwayInfo runway) =>
        GeoMath.DistanceNm(aircraft.Position, new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude));

    private static double FixThresholdNm(string fix, RunwayInfo runway) =>
        GeoMath.DistanceNm(DctKeepsApproachTestKit.FixPosition(fix), new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude));

    private static void Send(SimulationEngine engine, AircraftState aircraft, string text) => DctKeepsApproachTestKit.Send(engine, aircraft, text);

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            engine.TickOneSecond();
        }
    }

    private static void TickUntil(SimulationEngine engine, AircraftState aircraft, Func<bool> done, int maxSeconds) =>
        DctKeepsApproachTestKit.TickUntil(engine, aircraft, done, maxSeconds);
}
