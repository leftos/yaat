using System.Text.Json;
using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Phases;

/// <summary>
/// AIM 5-3-8.d: with 3 minutes or less to the clearance limit, the speed reduction starts, so the aircraft crosses the
/// holding fix at or below the maximum holding airspeed for its altitude (AIM 5-3-8.j's table). The hold's own
/// <c>DecelerateToHoldingSpeed</c> used to run only at the fix, leaving a fast aircraft at its cruise speed 1 nm out.
/// </summary>
public sealed class HoldingSpeedReductionTests
{
    private const string Fix = "SUNOL";
    private const string Type = "A320";
    private const double Mach = 0.78;

    private readonly ITestOutputHelper _output;

    public HoldingSpeedReductionTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void MachFromFl310_CrossesTheFixAtTheHoldingSpeed()
    {
        SimulationEngine engine = BuildEngine();
        LatLon fix = FixPosition();
        AircraftState ac = AddAirborne(engine, "SPD01", fix, 31_000, WindInterpolator.MachToIas(Mach, 31_000));
        Assert.True(engine.SendCommand(ac.Callsign, "MACH .78").Success);
        Assert.True(engine.SendCommand(ac.Callsign, $"HOLDP {Fix} 184 R").Success);
        HoldingPatternPhase phase = Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);

        double ias = FlyToTheFix(engine, ac, phase);
        double maxHold = AircraftPerformance.HoldingSpeed(Type, ac.Altitude);
        _output.WriteLine($"IAS at the fix: {ias:F0} KIAS, holding max {maxHold:F0} KIAS at {ac.Altitude:F0} ft");

        Assert.True(ias > 0, $"the aircraft never reached {Fix}");
        Assert.True(ias <= maxHold + 2, $"crossed the fix at {ias:F0} KIAS, above the {maxHold:F0} KIAS holding max");
    }

    [Fact]
    public void ThreeHundredKtsAtTenThousand_CrossesTheFixAtTheHoldingSpeed()
    {
        SimulationEngine engine = BuildEngine();
        LatLon fix = FixPosition();
        AircraftState ac = AddAirborne(engine, "SPD02", fix, 10_000, 300);
        Assert.True(engine.SendCommand(ac.Callsign, "SPD 300").Success);
        Assert.True(engine.SendCommand(ac.Callsign, $"HOLDP {Fix} 184 R").Success);
        HoldingPatternPhase phase = Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);

        double ias = FlyToTheFix(engine, ac, phase);
        double maxHold = AircraftPerformance.HoldingSpeed(Type, ac.Altitude);
        _output.WriteLine($"IAS at the fix: {ias:F0} KIAS, holding max {maxHold:F0} KIAS at {ac.Altitude:F0} ft");

        Assert.True(ias > 0, $"the aircraft never reached {Fix}");
        Assert.True(ias <= maxHold + 2, $"crossed the fix at {ias:F0} KIAS, above the {maxHold:F0} KIAS holding max");
    }

    /// <summary>
    /// AIM 5-3-8.d: the reduction is a ceiling, never a speed to fly up to. A TBM7 at FL290 (its real cruise regime, under
    /// its 30,000 ft ceiling) under M0.40 flies about 127 KIAS, well under its 220 KIAS holding speed (the profile's own
    /// figure, below the AIM table's 265 kt above 14,000 ft), so it crosses the fix no faster than it was flying when the
    /// reduction started.
    /// </summary>
    [Fact]
    public void MachBelowTheHoldingMax_IsNeverRaisedToIt()
    {
        const string propType = "TBM7";
        const double cruiseMach = 0.40;
        SimulationEngine engine = BuildEngine();
        LatLon fix = FixPosition();
        double machIas = WindInterpolator.MachToIas(cruiseMach, 29_000);
        AircraftState ac = AddAirborne(engine, "SPD06", fix, 29_000, machIas, propType);
        Assert.True(engine.SendCommand(ac.Callsign, "MACH .40").Success);
        Assert.True(engine.SendCommand(ac.Callsign, $"HOLDP {Fix} 184 R").Success);
        HoldingPatternPhase phase = Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);

        double maxHold = AircraftPerformance.HoldingSpeed(propType, 29_000);
        Assert.True(machIas < maxHold, $"premise: M0.40 at FL290 flies {machIas:F0} KIAS, under the {maxHold:F0} KIAS holding max");

        double triggerIas = -1;
        for (int second = 0; second < 1_800; second++)
        {
            engine.TickOneSecond();
            if (ac.Targets.TargetMach is null)
            {
                triggerIas = ac.IndicatedAirspeed;
                break;
            }
        }

        double ias = FlyToTheFix(engine, ac, phase);
        _output.WriteLine($"IAS at the trigger {triggerIas:F0} KIAS, at the fix {ias:F0} KIAS, holding max {maxHold:F0} KIAS");

        Assert.True(triggerIas > 0, "the reduction never started");
        Assert.True(ias > 0, $"the aircraft never reached {Fix}");
        Assert.True(ias <= triggerIas + 2, $"crossed the fix at {ias:F0} KIAS, faster than the {triggerIas:F0} KIAS it flew at the trigger");
    }

    [Fact]
    public void FiveMinutesFromTheFix_StillFliesThePreHoldSpeed()
    {
        SimulationEngine engine = BuildEngine();
        LatLon fix = FixPosition();
        AircraftState ac = AddAirborne(engine, "SPD03", fix, 31_000, WindInterpolator.MachToIas(Mach, 31_000));
        Assert.True(engine.SendCommand(ac.Callsign, "MACH .78").Success);
        Assert.True(engine.SendCommand(ac.Callsign, $"HOLDP {Fix} 184 R").Success);
        Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);

        double? minutesToFix = null;
        for (int second = 0; second < 1_800; second++)
        {
            engine.TickOneSecond();
            double left = FlightPhysics.MinutesTo(ac, fix);
            if (left <= 5.0)
            {
                minutesToFix = left;
                break;
            }
        }

        double maxHold = AircraftPerformance.HoldingSpeed(Type, ac.Altitude);
        double minutes = minutesToFix ?? -1;
        _output.WriteLine(
            $"At {minutes:F1} min to the fix: mach {ac.Targets.TargetMach:F2}, IAS {ac.IndicatedAirspeed:F0} KIAS, "
                + $"holding max {maxHold:F0} KIAS"
        );

        Assert.True(minutes > FlightPhysics.ClearanceLimitSlowdownMinutes, $"premise: {minutes:F1} min to the fix is past the reduction point");
        Assert.Equal(Mach, ac.Targets.TargetMach);
        Assert.True(ac.IndicatedAirspeed > maxHold + 2, $"flying {ac.IndicatedAirspeed:F0} KIAS 5 minutes out");
    }

    [Fact]
    public void AssignedSpeedBelowTheHoldingMax_IsKeptThroughTheFix()
    {
        SimulationEngine engine = BuildEngine();
        LatLon fix = FixPosition();
        AircraftState ac = AddAirborne(engine, "SPD04", fix, 10_000, 210);
        Assert.True(engine.SendCommand(ac.Callsign, "SPD 210").Success);
        Assert.True(engine.SendCommand(ac.Callsign, $"HOLDP {Fix} 184 R").Success);
        HoldingPatternPhase phase = Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);

        double ias = FlyToTheFix(engine, ac, phase);
        _output.WriteLine($"IAS at the fix: {ias:F0} KIAS");

        Assert.True(ias > 0, $"the aircraft never reached {Fix}");
        Assert.True(ias <= 212, $"crossed the fix at {ias:F0} KIAS, above the assigned 210");

        for (int second = 0; second < 60; second++)
        {
            engine.TickOneSecond();
        }

        _output.WriteLine($"IAS 60 s into the hold: {ac.IndicatedAirspeed:F0} KIAS");
        Assert.InRange(ac.IndicatedAirspeed, 205, 212);
    }

    /// <summary>
    /// The reduction's one-time end of the Mach hold and SMAX survives a rewind: a Mach the controller issues after the
    /// reduction has started is still flown in the restored run, so the restore does not treat it as the Mach the
    /// reduction was to end. The snapshot goes through its JSON, as a recording's does.
    /// </summary>
    [Fact]
    public void MachIssuedAfterTheReductionStarts_SurvivesARestore()
    {
        SimulationEngine engine = BuildEngine();
        LatLon fix = FixPosition();
        AircraftState ac = AddAirborne(engine, "SPD05", fix, 31_000, WindInterpolator.MachToIas(Mach, 31_000));
        Assert.True(engine.SendCommand(ac.Callsign, "MACH .78").Success);
        Assert.True(engine.SendCommand(ac.Callsign, $"HOLDP {Fix} 184 R").Success);
        HoldingPatternPhase phase = Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);

        bool reductionStarted = false;
        for (int second = 0; second < 1_800; second++)
        {
            engine.TickOneSecond();
            if (ac.Targets.TargetMach is null)
            {
                reductionStarted = true;
                break;
            }
        }

        Assert.True(reductionStarted, "the reduction never ended the Mach hold");
        Assert.True(SpeedReductionStarted(phase), "the started reduction is not captured");
        Assert.True(engine.SendCommand(ac.Callsign, "MACH .76").Success);
        Assert.Equal(0.76, ac.Targets.TargetMach);

        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        StateSnapshotDto snapshot = Assert.IsType<StateSnapshotDto>(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default));
        SimulationEngine restoredEngine = BuildEngine();
        restoredEngine.RestoreFromSnapshot(snapshot);
        AircraftState restored = Assert.IsType<AircraftState>(restoredEngine.FindAircraft(ac.Callsign));

        engine.TickOneSecond();
        restoredEngine.TickOneSecond();

        _output.WriteLine($"the Mach after one tick: issued {ac.Targets.TargetMach}, restored {restored.Targets.TargetMach}");
        Assert.Equal(0.76, restored.Targets.TargetMach);
        Assert.Equal(ac.Targets.TargetMach, restored.Targets.TargetMach);
        HoldingPatternPhase restoredPhase = Assert.IsType<HoldingPatternPhase>(restored.Phases?.CurrentPhase);
        Assert.True(SpeedReductionStarted(restoredPhase));
    }

    /// <summary>A snapshot written before the flag existed restores the reduction as not started.</summary>
    [Fact]
    public void SnapshotJsonWithoutTheFlag_RestoresTheReductionAsNotStarted()
    {
        LatLon fix = FixPosition();
        var phase = new HoldingPatternPhase
        {
            FixName = Fix,
            FixLat = fix.Lat,
            FixLon = fix.Lon,
            InboundCourse = 184,
            LegLength = 1.0,
            IsMinuteBased = true,
            Direction = TurnDirection.Right,
        };

        string json = JsonSerializer.Serialize<PhaseDto>(phase.ToSnapshot(), RecordingJsonOptions.Default);
        Assert.DoesNotContain("SpeedReductionStarted", json, StringComparison.Ordinal);

        HoldingPatternPhaseDto dto = Assert.IsType<HoldingPatternPhaseDto>(JsonSerializer.Deserialize<PhaseDto>(json, RecordingJsonOptions.Default));
        var restored = HoldingPatternPhase.FromSnapshot(dto);

        Assert.False(SpeedReductionStarted(restored));
    }

    /// <summary>The reduction's one-time latch as a snapshot carries it: a phase that never started the reduction writes
    /// no key, and a phase restored from such a JSON reads false.</summary>
    private static bool SpeedReductionStarted(HoldingPatternPhase phase) =>
        Assert.IsType<HoldingPatternPhaseDto>(phase.ToSnapshot()).SpeedReductionStarted;

    /// <summary>Flies until the hold leaves <c>NavigatingToFix</c>, returning the IAS then, or -1 if it never gets there.</summary>
    private static double FlyToTheFix(SimulationEngine engine, AircraftState ac, HoldingPatternPhase phase)
    {
        for (int second = 0; second < 1_800; second++)
        {
            engine.TickOneSecond();
            if (phase.State != HoldingPatternPhase.HoldState.NavigatingToFix)
            {
                return ac.IndicatedAirspeed;
            }
        }

        return -1;
    }

    private static LatLon FixPosition()
    {
        (double Lat, double Lon) position = Assert.IsType<(double Lat, double Lon)>(NavigationDatabase.Instance.GetFixPosition(Fix));
        return new LatLon(position.Lat, position.Lon);
    }

    private static AircraftState AddAirborne(SimulationEngine engine, string callsign, LatLon fix, double altitudeFt, double ias, string type = Type)
    {
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = type,
            Position = GeoMath.ProjectPoint(fix, new TrueHeading(4), 60),
            TrueHeading = new TrueHeading(184),
            TrueTrack = new TrueHeading(184),
            Altitude = altitudeFt,
            IndicatedAirspeed = ias,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                HasFlightPlan = true,
                Departure = "OAK",
                Destination = "MEM",
            },
        };
        ac.Targets.TargetAltitude = altitudeFt;
        engine.World.AddAircraft(ac);
        return ac;
    }

    /// <summary>
    /// An engine with the same scenario for the live and the restored run. It takes the real ground data whether or not
    /// this checkout carries the OAK layout: every aircraft here is airborne, so the layout is not needed and a missing
    /// one must not turn these tests into passes.
    /// </summary>
    private static SimulationEngine BuildEngine()
    {
        var groundData = new TestAirportGroundData();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "t",
                ScenarioName = "t",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
            },
        };
        engine.World.GroundLayout = groundData.GetLayout("OAK");
        engine.World.ReactionDelayRng = new SerializableRandom(42);
        return engine;
    }
}
