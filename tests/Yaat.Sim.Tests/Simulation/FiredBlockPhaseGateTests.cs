using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// When a queued or conditional block fires, every command in it is judged against the current phase, the block's first
/// command and a single-command block included: a fired command the phase rejects is refused with the same text as typed
/// live (the driver's own reason, a later command's "unable {command}: {reason}"), nothing of the block applies, and the
/// rest of the transmission is discarded.
/// </summary>
public class FiredBlockPhaseGateTests
{
    // OAK north cargo ramp spawn (same siting as ChainAbortAndCompletionTests).
    private const double SpawnLat = 37.7184;
    private const double SpawnLon = -122.2187;
    private const double SpawnHeading = 297;

    private const string TaxiingRefusal = "aircraft is taxiing; only HOLD/RES, CROSS, HS, SPD, or FOLLOWG apply, or issue a new TAXI";

    private readonly ITestOutputHelper _output;
    private readonly List<string> _warnings = [];

    public FiredBlockPhaseGateTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    private SimulationEngine BuildEngine()
    {
        var groundData = new TestAirportGroundData();
        Assert.NotNull(groundData.GetLayout("OAK"));
        SimLogBuilder.CreateForTest(_output).InitializeSimLog();

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "fired-block-phase-gate",
                ScenarioName = "fired-block-phase-gate",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
            },
        };
        engine.World.GroundLayout = groundData.GetLayout("OAK");
        engine.World.ReactionDelayRng = new SerializableRandom(42);
        engine.WarningEmitted += (_, warning) => _warnings.Add(warning);
        return engine;
    }

    /// <summary>A parked B763 at the OAK cargo ramp with an <see cref="AtParkingPhase"/> installed.</summary>
    private static AircraftState AddParked(SimulationEngine engine, string callsign)
    {
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B763",
            Position = new LatLon(SpawnLat, SpawnLon),
            TrueHeading = new TrueHeading(SpawnHeading),
            Altitude = 9,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK", Destination = "MEM" },
            Transponder = new AircraftTransponder
            {
                AssignedCode = 4611,
                Code = 7654,
                Mode = "Standby",
            },
            Phases = new PhaseList(),
        };
        ac.Phases.Add(new AtParkingPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        engine.World.AddAircraft(ac);

        return ac;
    }

    /// <summary>
    /// Sends <paramref name="text"/> (a taxi, then a block conditioned on reaching B3) and ticks until the block fails or the
    /// squawk behind it applies, at most 180 s.
    /// </summary>
    private void SendAndFire(SimulationEngine engine, AircraftState ac, string text)
    {
        CommandResult result = engine.SendCommand(ac.Callsign, text);
        _output.WriteLine($"{text}: Success={result.Success} Message={result.Message}");
        Assert.True(result.Success, result.Message);

        for (int t = 0; (t < 180) && (_warnings.Count == 0) && (ac.Transponder.Code == 7654u); t++)
        {
            engine.TickOneSecond();
        }

        _output.WriteLine($"phase={ac.Phases?.CurrentPhase?.GetType().Name ?? "null"} warnings=[{string.Join(" | ", _warnings)}]");
        _output.WriteLine($"heading={ac.Targets.AssignedMagneticHeading?.Degrees} speed={ac.Targets.AssignedSpeed}");
    }

    /// <summary>A single-command block the taxi rejects (FH 270) is refused at fire with the taxi's own reason.</summary>
    [Fact]
    public void SingleCommandBlock_PhaseRejects_RefusedWithTheDriverTextAndRestDiscarded()
    {
        SimulationEngine engine = BuildEngine();
        AircraftState ac = AddParked(engine, "FBG1");

        SendAndFire(engine, ac, "TAXI B3; AT B3 FH 270; SQ 1234");

        string warning = Assert.Single(_warnings);
        Assert.Contains($": {TaxiingRefusal} — rest of transmission discarded", warning, StringComparison.Ordinal);
        Assert.Null(ac.Targets.AssignedMagneticHeading);
        Assert.Equal(7654u, ac.Transponder.Code);
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied);
    }

    /// <summary>A block whose first command the taxi rejects is refused with the driver text; its accepted sibling does not apply.</summary>
    [Fact]
    public void DriverFirstBlock_PhaseRejectsDriver_RefusedWithTheDriverTextNothingApplied()
    {
        SimulationEngine engine = BuildEngine();
        AircraftState ac = AddParked(engine, "FBG2");
        double? speedBefore = ac.Targets.AssignedSpeed;

        SendAndFire(engine, ac, "TAXI B3; AT B3 FH 270, SPD 10; SQ 1234");

        string warning = Assert.Single(_warnings);
        Assert.Contains($": {TaxiingRefusal} — rest of transmission discarded", warning, StringComparison.Ordinal);
        Assert.Null(ac.Targets.AssignedMagneticHeading);
        Assert.Equal(speedBefore, ac.Targets.AssignedSpeed);
        Assert.Equal(7654u, ac.Transponder.Code);
    }

    /// <summary>A block whose later command the taxi rejects is refused with the sibling text, as typed live.</summary>
    [Fact]
    public void SiblingRejected_RefusedWithTheSiblingText()
    {
        SimulationEngine engine = BuildEngine();
        AircraftState ac = AddParked(engine, "FBG3");
        double? speedBefore = ac.Targets.AssignedSpeed;

        SendAndFire(engine, ac, "TAXI B3; AT B3 SPD 10, FH 270; SQ 1234");

        string warning = Assert.Single(_warnings);
        Assert.Contains($": unable fly heading 270: {TaxiingRefusal} — rest of transmission discarded", warning, StringComparison.Ordinal);
        Assert.Null(ac.Targets.AssignedMagneticHeading);
        Assert.Equal(speedBefore, ac.Targets.AssignedSpeed);
        Assert.Equal(7654u, ac.Transponder.Code);
    }
}
