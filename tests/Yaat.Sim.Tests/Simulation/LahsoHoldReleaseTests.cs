using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The hold after a LAHSO stop over the real SFO layout: land 28R holding short of 1L, stop at the point, and release it.
///
/// <para>
/// AIM 4-3-11.c.2 and 7110.65 §3-7-2.a.1: the aircraft stopped short of the intersecting runway crosses it only on a crossing
/// clearance. A <c>CROSS</c> of that runway (bare, or naming it) releases the hold; a <c>CROSS</c> of another runway is refused;
/// an exit instruction is stored for after the crossing.
/// </para>
/// </summary>
public class LahsoHoldReleaseTests(ITestOutputHelper output)
{
    /// <summary>The layouts under <c>TestData</c>, cached across every run in this class.</summary>
    private static readonly TestAirportGroundData GroundData = new();

    private const string AircraftType = "E75L";
    private const double ApproachSpeedKts = 135;

    /// <summary>How far (ft) past the held aircraft an exit must lie to be one beyond the hold-short point.</summary>
    private const double ExitBeyondHoldFt = 1000;

    /// <summary>The LAHSO stop margin (ft), the tick guard held back from the hold-short point before the nose offset.</summary>
    private const double LahsoStopMarginFt = 50.0;

    /// <summary>The rolling speed (kt) the too-late staging places the LAHSO landing at.</summary>
    private const double RollingTooLateSpeedKts = 135.0;

    /// <summary>The deceleration (kt/s) the too-late staging needs to stop at the hold-short point, between firm and max effort.</summary>
    private const double RollingTooLateDecelKtsPerSec = 6.8;

    /// <summary>The 28R exit the held aircraft is told to take once across 1L.</summary>
    private const string ExitPastHold = "D";

    private sealed record HeldRun(
        SimulationEngine Engine,
        AircraftState Aircraft,
        AirportGroundLayout Layout,
        RunwayInfo Runway,
        string CrossingRunwayId
    );

    /// <summary>
    /// Spawns the aircraft on 1 nm final for SFO 28R, clears it to land and hold short of 1L, and ticks the production loop
    /// until it is stopped in the runway hold. Null when the layout or nav data is absent (silent skip).
    /// </summary>
    private HeldRun? StageHeld()
    {
        if (SpawnLahsoArrival() is not { } run)
        {
            return null;
        }

        for (int t = 1; t <= 420; t++)
        {
            run.Engine.TickOneSecond();
            if ((run.Aircraft.Phases!.CurrentPhase is RunwayHoldingPhase) && (run.Aircraft.GroundSpeed < 0.5))
            {
                output.WriteLine($"held at t+{t}s: {run.Aircraft.Phases.CurrentPhase.Name}");
                return run;
            }
        }

        Assert.Fail($"never stopped in the runway hold; final phase {run.Aircraft.Phases!.CurrentPhase?.Name ?? "none"}");
        return null;
    }

    /// <summary>
    /// Spawns the aircraft on 1 nm final for SFO 28R, clears it to land and hold short of 1L, and returns it before any tick.
    /// Null when the layout or nav data is absent (silent skip).
    /// </summary>
    private HeldRun? SpawnLahsoArrival()
    {
        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            return null;
        }

        SimLogBuilder.CreateForTest(output).EnableCategory("LandingPhase", LogLevel.Debug).InitializeSimLog();
        var engine = new SimulationEngine(GroundData, PushPlanStore.CreateShipped());

        AirportGroundLayout? layout = GroundData.GetLayout("SFO");
        if (layout is null)
        {
            return null;
        }

        RunwayInfo? runway28R = NavigationDatabase.Instance.GetRunway("SFO", "28R");
        Assert.NotNull(runway28R);

        double reciprocal = (runway28R.TrueHeading.Degrees + 180) % 360;
        (double acLat, double acLon) = GeoMath.ProjectPointRaw(runway28R.ThresholdLatitude, runway28R.ThresholdLongitude, reciprocal, 1.0);

        var aircraft = new AircraftState
        {
            Callsign = "TST001",
            AircraftType = AircraftType,
            Position = new LatLon(acLat, acLon),
            TrueHeading = runway28R.TrueHeading,
            TrueTrack = runway28R.TrueHeading,
            Altitude = GlideSlopeGeometry.AltitudeAtDistance(
                GeoMath.DistanceNm(new LatLon(acLat, acLon), LandingThreshold.Resolve(runway28R, layout)),
                runway28R.ElevationFt,
                AircraftCategorization.Categorize(AircraftType)
            ),
            IndicatedAirspeed = ApproachSpeedKts,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "SFO",
                Destination = "SFO",
                FlightRules = "IFR",
                Altitude = PlannedAltitude.Ifr(3000),
            },
            Phases = new PhaseList { AssignedRunway = runway28R },
        };

        // The chain ends at the landing, as a cleared-to-land chain does: PhaseRunner appends the runway hold after a LAHSO stop.
        aircraft.Phases.Add(new FinalApproachPhase { SkipInterceptCheck = true });
        aircraft.Phases.Add(new LandingPhase());
        aircraft.Ground.Layout = layout;
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));

        engine.World.AddAircraft(aircraft);
        engine.Scenario = new SimScenarioState
        {
            ScenarioId = "test-sfo-lahso-hold",
            ScenarioName = "SFO 28R LAHSO hold release",
            RngSeed = 42,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = "SFO",
        };

        CommandResult lahso = engine.SendCommand("TST001", "LAHSO 1L");
        Assert.True(lahso.Success, $"LAHSO 1L failed: {lahso.Message}");
        LahsoTarget? target = aircraft.Phases.LahsoHoldShort;
        Assert.NotNull(target);
        return new HeldRun(engine, aircraft, layout, runway28R, target.CrossingRunwayId);
    }

    /// <summary>Ticks until the runway hold ends (at most <paramref name="seconds"/>) and returns the phase that follows it.</summary>
    private static Phase? TickPastHold(HeldRun run, int seconds)
    {
        for (int t = 0; t < seconds; t++)
        {
            if (run.Aircraft.Phases!.CurrentPhase is not RunwayHoldingPhase)
            {
                break;
            }

            run.Engine.TickOneSecond();
        }

        return run.Aircraft.Phases!.CurrentPhase;
    }

    private static bool NamesRunway(string? targetName, string runway) =>
        (targetName is not null) && targetName.Split('/').Any(p => string.Equals(p.TrimStart('0'), runway, StringComparison.OrdinalIgnoreCase));

    /// <summary>The held runway as the controller reads it back.</summary>
    private static string HeldRunway(HeldRun run) => RunwayIdentifier.ToDisplayDesignator(run.CrossingRunwayId);

    /// <summary>The "without delay" tail an expedited clearance carries (7110.65 §3-7-2.j).</summary>
    private const string WithoutDelay = ", without delay";

    /// <summary>How many times <paramref name="value"/> appears in <paramref name="text"/>.</summary>
    private static int Occurrences(string text, string value) => text.Split(value, StringSplitOptions.None).Length - 1;

    /// <summary>
    /// Sends <paramref name="command"/> while held, asserts it is refused with the pilot's own "unable" and that the aircraft
    /// is still held after a tick, and returns the refusal.
    /// </summary>
    private CommandResult AssertRefusedWhileHeld(HeldRun run, string command, bool pilotUnable = true)
    {
        CommandResult result = run.Engine.SendCommand("TST001", command);
        output.WriteLine($"{command}: success={result.Success} message={result.Message}");
        Assert.False(result.Success, $"{command} was accepted");
        if (pilotUnable)
        {
            Assert.NotNull(result.PilotUnable);
        }
        else
        {
            Assert.Null(result.PilotUnable);
        }

        run.Engine.TickOneSecond();
        Assert.IsType<RunwayHoldingPhase>(run.Aircraft.Phases!.CurrentPhase);
        return result;
    }

    /// <summary>
    /// The pilot's readback of a CROSS that releases the post-LAHSO hold: "cross runway {held}", the runway the aircraft crosses,
    /// with "without delay" when the clearance was expedited (7110.65 §3-7-2.a.3, §3-7-2.j).
    /// </summary>
    private static void AssertCrossReadback(CommandResult result, string heldRunway, bool expedited)
    {
        HandlerReadback readback = Assert.IsType<HandlerReadback>(result.PilotReadback);
        Assert.Equal(CanonicalCommandType.CrossRunway, readback.Command);
        string suffix = expedited ? WithoutDelay : "";
        Assert.Equal($"cross runway {heldRunway}{suffix}", readback.Speech.Terminal);
        Assert.Equal($"cross runway {PhraseologyVerbalizer.SpellRunway(heldRunway)}{suffix}", readback.Speech.Tts);
    }

    [Theory]
    [InlineData("CROSS 1L")]
    [InlineData("CROSS 19R")]
    public void Cross_TheLahsoRunway_ReleasesTheHold(string command)
    {
        HeldRun? run = StageHeld();
        if (run is null)
        {
            return;
        }

        CommandResult cross = run.Engine.SendCommand("TST001", command);
        output.WriteLine($"{command} (held runway {run.CrossingRunwayId}): success={cross.Success} message={cross.Message}");
        Assert.True(cross.Success, $"{command} refused: {cross.Message}");
        Assert.Null(run.Aircraft.Phases!.LahsoHoldShort);
        AssertCrossReadback(cross, HeldRunway(run), expedited: false);

        Phase? next = TickPastHold(run, 5);
        Assert.IsType<RunwayExitPhase>(next);
    }

    [Fact]
    public void BareCross_ReleasesTheHold()
    {
        HeldRun? run = StageHeld();
        if (run is null)
        {
            return;
        }

        CommandResult cross = run.Engine.SendCommand("TST001", "CROSS");
        output.WriteLine($"CROSS: success={cross.Success} message={cross.Message}");
        Assert.True(cross.Success, $"bare CROSS refused: {cross.Message}");
        Assert.Null(run.Aircraft.Phases!.LahsoHoldShort);
        AssertCrossReadback(cross, HeldRunway(run), expedited: false);

        Phase? next = TickPastHold(run, 5);
        Assert.IsType<RunwayExitPhase>(next);
    }

    [Fact]
    public void Cross_AnotherRunway_IsRefused()
    {
        HeldRun? run = StageHeld();
        if (run is null)
        {
            return;
        }

        CommandResult cross = AssertRefusedWhileHeld(run, "CROSS 28L");
        Assert.Contains($"Unable, holding short of runway {HeldRunway(run)}", cross.Message);
    }

    /// <summary>
    /// A CROSS naming the held runway and another one crosses two runways, and the aircraft holds only one of them: releasing the
    /// hold would drop the other runway from the instruction, so the whole command is refused.
    /// </summary>
    [Fact]
    public void Cross_TheHeldRunwayAndAnother_IsRefused()
    {
        HeldRun? run = StageHeld();
        if (run is null)
        {
            return;
        }

        CommandResult cross = AssertRefusedWhileHeld(run, "CROSS 1L 28L");
        Assert.Contains($"Unable, holding short of runway {HeldRunway(run)}", cross.Message);
    }

    [Theory]
    [InlineData("CROSS HS B")]
    [InlineData("CROSS 1L HS B")]
    public void Cross_CarryingAHoldShort_IsRefused_AndKeepsHolding(string command)
    {
        HeldRun? run = StageHeld();
        if (run is null)
        {
            return;
        }

        // The clearance is legal; YAAT just cannot carry it from the runway hold, so only the controller is told and the pilot
        // never says "unable" (7110.65 §3-7-2: a crossing that names a hold short is the controller's to restate).
        CommandResult cross = AssertRefusedWhileHeld(run, command, pilotUnable: false);
        Assert.Contains("say crossing clearance without hold-short instructions", cross.Message);
    }

    /// <summary>
    /// <c>CROSS … EXP</c> while held releases the hold and carries its "without delay" onto the runway exit that follows, the
    /// field <c>RunwayExitPhase</c> reads for a max-effort exit. The hold has no route to carry the crossing, so the release reads
    /// the suffix back itself, whatever the command's shape: exactly once, never twice.
    /// </summary>
    [Theory]
    [InlineData("CROSS EXP")]
    [InlineData("CROSS 1L EXP")]
    [InlineData("CROSS 1L 19R EXP")]
    public void Cross_Expedite_ReleasesTheHoldAndExpeditesTheExit(string command)
    {
        HeldRun? run = StageHeld();
        if (run is null)
        {
            return;
        }

        CommandResult cross = run.Engine.SendCommand("TST001", command);
        output.WriteLine($"{command}: success={cross.Success} message={cross.Message}");
        Assert.True(cross.Success, $"{command} refused: {cross.Message}");
        Assert.Null(run.Aircraft.Phases!.LahsoHoldShort);
        Assert.True(run.Aircraft.Ground.IsExpeditingExit, $"{command} did not expedite the exit");
        string message = cross.Message ?? string.Empty;
        Assert.EndsWith(WithoutDelay, message);
        Assert.Equal(1, Occurrences(message, WithoutDelay));
        AssertCrossReadback(cross, HeldRunway(run), expedited: true);

        Phase? next = TickPastHold(run, 5);
        Assert.IsType<RunwayExitPhase>(next);
    }

    /// <summary>
    /// <c>EL C</c> while held is accepted by the hold phase itself (not by clearing it), is stored for after the crossing, and lets
    /// the aircraft keep holding. The pilot reads its exit back with the hold it leaves the aircraft in (7110.65 §3-10-9.d).
    /// </summary>
    [Fact]
    public void ExitLeft_WhileHeld_IsAllowedAndStored()
    {
        HeldRun? run = StageHeld();
        if (run is null)
        {
            return;
        }

        RunwayHoldingPhase hold = Assert.IsType<RunwayHoldingPhase>(run.Aircraft.Phases!.CurrentPhase);
        Assert.Equal(CommandAcceptance.Allowed, hold.CanAcceptCommand(CanonicalCommandType.ExitLeft));

        CommandResult exit = run.Engine.SendCommand("TST001", "EL C");
        output.WriteLine($"EL C: success={exit.Success} message={exit.Message}");
        Assert.True(exit.Success, $"EL C refused: {exit.Message}");
        Assert.Equal($"Exit left C, holding short of runway {HeldRunway(run)} (stored until cleared to cross)", exit.Message);

        HandlerReadback readback = Assert.IsType<HandlerReadback>(exit.PilotReadback);
        Assert.Equal(CanonicalCommandType.ExitLeft, readback.Command);
        Assert.EndsWith($"holding short of runway {HeldRunway(run)}", readback.Speech.Terminal);
        Assert.EndsWith($"holding short of runway {PhraseologyVerbalizer.SpellRunway(HeldRunway(run))}", readback.Speech.Tts);

        for (int t = 0; t < 5; t++)
        {
            run.Engine.TickOneSecond();
        }

        Assert.IsType<RunwayHoldingPhase>(run.Aircraft.Phases!.CurrentPhase);
        Assert.Equal(ExitSide.Left, run.Aircraft.Phases.RequestedExit?.Side);
        Assert.Equal("C", run.Aircraft.Phases.RequestedExit?.Taxiway);
    }

    [Fact]
    public void Exit_WhileHeld_IsStoredAndKeepsHolding()
    {
        HeldRun? run = StageHeld();
        if (run is null)
        {
            return;
        }

        string exit = PickExitBeyondHold(run);

        CommandResult exitResult = run.Engine.SendCommand("TST001", $"EXIT {exit}");
        output.WriteLine($"EXIT {exit}: success={exitResult.Success} message={exitResult.Message}");
        Assert.True(exitResult.Success, $"EXIT {exit} refused: {exitResult.Message}");
        Assert.Equal(
            $"Exit {exit}, holding short of runway {RunwayIdentifier.ToDisplayDesignator(run.CrossingRunwayId)} (stored until cleared to cross)",
            exitResult.Message
        );

        for (int t = 0; t < 5; t++)
        {
            run.Engine.TickOneSecond();
        }

        Assert.IsType<RunwayHoldingPhase>(run.Aircraft.Phases!.CurrentPhase);
        Assert.Equal(exit, run.Aircraft.Phases.RequestedExit?.Taxiway);

        CommandResult cross = run.Engine.SendCommand("TST001", "CROSS 1L");
        Assert.True(cross.Success, $"CROSS 1L refused: {cross.Message}");

        string? exitTaxiway = null;
        for (int t = 0; t < 300; t++)
        {
            run.Engine.TickOneSecond();
            Phase? current = run.Aircraft.Phases.CurrentPhase;
            if (current is RunwayExitPhase or HoldingAfterExitPhase)
            {
                exitTaxiway = run.Aircraft.Ground.CurrentTaxiway ?? exitTaxiway;
            }

            if (current is HoldingAfterExitPhase)
            {
                break;
            }
        }

        output.WriteLine($"after CROSS: phase={run.Aircraft.Phases.CurrentPhase?.Name ?? "none"} taxiway={exitTaxiway ?? "(none)"}");
        Assert.IsType<HoldingAfterExitPhase>(run.Aircraft.Phases.CurrentPhase);
        Assert.Equal(exit, exitTaxiway);
    }

    /// <summary>The crossing runway a held LAHSO landing is judged to hold short of, in the form the exit commands name it.</summary>
    private const string HeldRunwayToken = "1L";

    /// <summary>The 1L crossing exit from SFO 28R: its branch node on 28R, side, and braking data.</summary>
    private sealed record LahsoCrossing(
        GroundNode Branch,
        ExitSide? Side,
        AircraftCategory Category,
        double ExitSpeed,
        double TurnEntryLeadNm,
        double FirmLimit
    );

    /// <summary>
    /// Stopped short of the LAHSO crossing runway, <c>EXIT {that runway}</c> releases the hold: the pilot reads back the exit
    /// alone, the hold ends into the runway exit with the LAHSO hold-short kept (only that exit is exempt from it), and the
    /// aircraft turns onto that runway and stops on it.
    /// </summary>
    [Fact]
    public void Exit_TheHeldRunway_ReleasesTheHoldAndTurnsOntoIt()
    {
        if (StageHeld() is not { } run)
        {
            return;
        }

        string runway = HeldRunway(run);
        CommandResult exit = run.Engine.SendCommand("TST001", $"EXIT {runway}");
        output.WriteLine($"EXIT {runway}: success={exit.Success} message={exit.Message}");
        Assert.True(exit.Success, $"EXIT {runway} refused: {exit.Message}");
        Assert.NotNull(run.Aircraft.Phases!.LahsoHoldShort);
        ExitSide side = AssertReleasedExitReadback(exit, runway, expectedSide: null);

        AssertHoldReleasesIntoExit(run);
        AssertStopsOnRunway(run, side);
    }

    /// <summary>
    /// Stopped short of the LAHSO crossing runway, <c>EL</c>/<c>ER {that runway}</c> on the side the runway goes releases the
    /// hold and turns onto that runway, read back on the side given.
    /// </summary>
    [Fact]
    public void ExitSide_TheHeldRunway_ReleasesTheHoldAndTurnsOntoIt()
    {
        if (StageHeld() is not { } run)
        {
            return;
        }

        LahsoCrossing crossing = CrossingExit(run);
        ExitSide side = crossing.Side ?? throw new Xunit.Sdk.XunitException("SFO 28R's 1L exit names no side");
        string runway = HeldRunway(run);
        string command = $"{(side == ExitSide.Left ? "EL" : "ER")} {runway}";
        CommandResult exit = run.Engine.SendCommand("TST001", command);
        output.WriteLine($"{command}: success={exit.Success} message={exit.Message}");
        Assert.True(exit.Success, $"{command} refused: {exit.Message}");
        Assert.NotNull(run.Aircraft.Phases!.LahsoHoldShort);
        AssertReleasedExitReadback(exit, runway, expectedSide: side);

        AssertHoldReleasesIntoExit(run);
        AssertStopsOnRunway(run, side);
    }

    /// <summary>
    /// Rolling on the LAHSO landing, far enough from the crossing runway to make the turn at its normal exit speed,
    /// <c>EXIT {that runway}</c> is accepted with the LAHSO limit lifted for that exit alone: the exit is read back alone, the
    /// hold-short stays set (the landing's own LAHSO unchanged, no void, no overrun call), and the aircraft turns onto that
    /// runway and stops on it instead of at the LAHSO point.
    /// </summary>
    [Fact]
    public void Rolling_ExitTheCrossingRunway_ReleasesTheHoldAndTurnsOntoIt()
    {
        if (StageRollingReadyToTurn() is not { } staged)
        {
            return;
        }

        (HeldRun run, _) = staged;
        var lines = new List<string>();
        Capture(run.Engine, run.Aircraft, lines);
        string runway = HeldRunway(run);
        CommandResult exit = run.Engine.SendCommand("TST001", $"EXIT {runway}");
        output.WriteLine($"EXIT {runway}: success={exit.Success} message={exit.Message}");
        Assert.True(exit.Success, $"EXIT {runway} refused: {exit.Message}");
        Assert.NotNull(run.Aircraft.Phases!.LahsoHoldShort);
        Assert.True(Assert.IsType<LandingPhase>(run.Aircraft.Phases.CurrentPhase).ToSnapshot(null).HasLahso, "the landing dropped its LAHSO");
        ExitSide side = AssertReleasedExitReadback(exit, runway, expectedSide: null);

        AssertStopsOnRunway(run, side);
        Assert.DoesNotContain(lines, line => line.Contains("unable to hold short", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Rolling on the LAHSO landing, too close to the crossing runway to make the turn at its normal exit speed,
    /// <c>EXIT {that runway}</c> is refused with the can't-slow unable; the hold-short stays in force and the aircraft stops at
    /// the LAHSO point.
    /// </summary>
    [Fact]
    public void Rolling_ExitTheCrossingRunwayTooLate_IsRefusedAndStopsAtTheHoldShortPoint()
    {
        if (StageRollingTooLate() is not { } staged)
        {
            return;
        }

        (HeldRun run, _) = staged;
        var lines = new List<string>();
        Capture(run.Engine, run.Aircraft, lines);
        LahsoTarget? hold = run.Aircraft.Phases!.LahsoHoldShort;
        Assert.NotNull(hold);
        string runway = HeldRunway(run);
        CommandResult exit = run.Engine.SendCommand("TST001", $"EXIT {runway}");
        output.WriteLine($"EXIT {runway}: success={exit.Success} '{exit.Message}' / '{exit.PilotUnable?.Terminal}' / '{exit.PilotUnable?.Tts}'");
        Assert.False(exit.Success, $"EXIT {runway} was accepted");
        Assert.Equal($"Unable runway {runway}", exit.Message);
        Assert.NotNull(exit.PilotUnable);
        Assert.Equal($"Unable runway {runway}", exit.PilotUnable.Terminal);
        Assert.EndsWith($", unable runway {PhraseologyVerbalizer.SpellRunway(runway)}.", exit.PilotUnable.Tts, StringComparison.Ordinal);
        Assert.Same(hold, run.Aircraft.Phases.LahsoHoldShort);
        Assert.Null(run.Aircraft.Phases.RequestedExit?.Taxiway);

        bool sawRunwayExit = false;
        bool sawHolding = false;
        for (int t = 1; t <= 200; t++)
        {
            run.Engine.TickOneSecond();
            Phase? phase = run.Aircraft.Phases.CurrentPhase;
            sawRunwayExit |= phase is RunwayExitPhase;
            if (phase is RunwayHoldingPhase)
            {
                sawHolding = true;
                break;
            }
        }

        Assert.False(sawRunwayExit, "took a runway exit instead of stopping at the LAHSO hold-short point");
        Assert.True(sawHolding, $"never reached the LAHSO hold; phase {run.Aircraft.Phases.CurrentPhase?.Name}");
        for (int t = 0; (t < 20) && (run.Aircraft.GroundSpeed >= 0.5); t++)
        {
            run.Engine.TickOneSecond();
        }

        Assert.IsType<RunwayHoldingPhase>(run.Aircraft.Phases.CurrentPhase);
        Assert.True(run.Aircraft.GroundSpeed < 0.5, $"still moving at {run.Aircraft.GroundSpeed:F1} kt in the hold");
        Assert.DoesNotContain(lines, line => line.Contains("unable to hold short", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// <c>EXIT {the held runway}</c> authorizes entering that runway, not crossing it (7110.65 §3-7-2.c): a TAXI across it given
    /// right after, before the hold's next tick, replaces the exit and is stored as at an uncleared hold, and the aircraft keeps
    /// holding short of the runway instead of crossing it.
    /// </summary>
    [Fact]
    public void Exit_TheHeldRunway_ThenTaxiAcrossIt_DoesNotCross()
    {
        if (StageHeld() is not { } run)
        {
            return;
        }

        // E: the taxiway LahsoHoldTaxiTests routes across 1L from this hold ("taxi via E, hold short of runway 1L").
        const string past = "E";
        string runway = HeldRunway(run);
        CommandResult exit = run.Engine.SendCommand("TST001", $"EXIT {runway}");
        Assert.True(exit.Success, $"EXIT {runway} refused: {exit.Message}");
        CommandResult taxi = run.Engine.SendCommand("TST001", $"TAXI {past}");
        output.WriteLine($"TAXI {past}: success={taxi.Success} message={taxi.Message}");
        Assert.True(taxi.Success, $"TAXI {past} refused: {taxi.Message}");
        Assert.IsType<RunwayHoldingPhase>(run.Aircraft.Phases!.CurrentPhase);
        Assert.NotNull(run.Aircraft.Phases.TaxiRoute);
        Assert.Null(run.Aircraft.Phases.RequestedExit);
        Assert.NotNull(run.Aircraft.Phases.LahsoHoldShort);

        for (int t = 1; t <= 30; t++)
        {
            run.Engine.TickOneSecond();
            Assert.True(run.Aircraft.Phases.CurrentPhase is RunwayHoldingPhase, $"left the hold at t+{t}s: {run.Aircraft.Phases.CurrentPhase?.Name}");
            Assert.True(run.Aircraft.GroundSpeed < 0.5, $"moving at {run.Aircraft.GroundSpeed:F1} kt at t+{t}s");
        }
    }

    /// <summary>
    /// After <c>EXIT {the held runway}</c> ends the hold, the LAHSO hold-short still binds every other exit: an exit past the
    /// point given in the runway exit is refused with its beyond-the-point text, and the aircraft keeps turning onto the runway.
    /// </summary>
    [Fact]
    public void Exit_TheHeldRunway_ThenAnExitPastIt_IsRefusedAndKeepsTurningOntoIt()
    {
        if (StageHeld() is not { } run)
        {
            return;
        }

        string runway = HeldRunway(run);
        string past = PickExitBeyondHold(run);
        CommandResult exit = run.Engine.SendCommand("TST001", $"EXIT {runway}");
        Assert.True(exit.Success, $"EXIT {runway} refused: {exit.Message}");
        ExitSide side = AssertReleasedExitReadback(exit, runway, expectedSide: null);
        AssertHoldReleasesIntoExit(run);

        CommandResult refused = run.Engine.SendCommand("TST001", $"EXIT {past}");
        output.WriteLine($"EXIT {past}: success={refused.Success} message={refused.Message}");
        Assert.False(refused.Success, $"EXIT {past} past the hold-short point was accepted");
        Assert.Equal("Unable, beyond the hold short point", refused.Message);
        Assert.Equal(runway, run.Aircraft.Phases!.RequestedExit?.Taxiway);
        AssertStopsOnRunway(run, side);
    }

    /// <summary>
    /// After a rolling <c>EXIT {the crossing runway}</c> is accepted, an exit past the 1L intersection is still refused against
    /// the LAHSO hold-short, the stored exit onto the runway kept.
    /// </summary>
    [Fact]
    public void Rolling_ExitTheCrossingRunway_ThenAnExitPastIt_IsRefused()
    {
        if (StageRollingReadyToTurn() is not { } staged)
        {
            return;
        }

        (HeldRun run, _) = staged;
        var lines = new List<string>();
        Capture(run.Engine, run.Aircraft, lines);
        string runway = HeldRunway(run);
        string past = PickExitBeyondHold(run);
        CommandResult exit = run.Engine.SendCommand("TST001", $"EXIT {runway}");
        Assert.True(exit.Success, $"EXIT {runway} refused: {exit.Message}");
        ExitSide side = AssertReleasedExitReadback(exit, runway, expectedSide: null);

        CommandResult refused = run.Engine.SendCommand("TST001", $"EXIT {past}");
        output.WriteLine($"EXIT {past}: success={refused.Success} message={refused.Message}");
        Assert.False(refused.Success, $"EXIT {past} past the hold-short point was accepted");
        Assert.NotNull(refused.PilotUnable);
        Assert.Equal(runway, run.Aircraft.Phases!.RequestedExit?.Taxiway);
        Assert.NotNull(run.Aircraft.Phases.LahsoHoldShort);

        AssertStopsOnRunway(run, side);
        Assert.DoesNotContain(lines, line => line.Contains("unable to hold short", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A LAHSO landing already in the runway exit short of the hold-short point, the turn onto the crossing runway still makeable:
    /// <c>EXIT {that runway}</c> is accepted (the runway exit exempts that exit from the limit, as the landing does) and
    /// the aircraft turns onto the runway and stops on it.
    /// </summary>
    [Fact]
    public void HandedOff_ExitTheCrossingRunway_TurnsOntoIt()
    {
        if (StageHandedOffBeforeCrossing() is not { } run)
        {
            return;
        }

        var lines = new List<string>();
        Capture(run.Engine, run.Aircraft, lines);
        string runway = HeldRunway(run);
        CommandResult exit = run.Engine.SendCommand("TST001", $"EXIT {runway}");
        output.WriteLine($"EXIT {runway}: success={exit.Success} message={exit.Message}");
        Assert.True(exit.Success, $"EXIT {runway} refused: {exit.Message}");
        Assert.NotNull(run.Aircraft.Phases!.LahsoHoldShort);
        ExitSide side = AssertReleasedExitReadback(exit, runway, expectedSide: null);

        AssertStopsOnRunway(run, side);
        Assert.DoesNotContain(lines, line => line.Contains("unable to hold short", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The exit onto the held runway survives a snapshot round trip taken in the runway exit: the restored aircraft keeps the
    /// hold-short and the stored exit, and the exemption, derived from them, still carries it onto the runway.
    /// </summary>
    [Fact]
    public void Exit_TheHeldRunway_SurvivesSnapshotInTheExit()
    {
        if (StageHeld() is not { } live)
        {
            return;
        }

        string runway = HeldRunway(live);
        CommandResult exit = live.Engine.SendCommand("TST001", $"EXIT {runway}");
        Assert.True(exit.Success, $"EXIT {runway} refused: {exit.Message}");
        ExitSide side = AssertReleasedExitReadback(exit, runway, expectedSide: null);
        AssertHoldReleasesIntoExit(live);
        TickSeconds(live, 5);

        HeldRun run = RoundTrip(live);
        Assert.IsType<RunwayExitPhase>(run.Aircraft.Phases?.CurrentPhase);
        Assert.NotNull(run.Aircraft.Phases!.LahsoHoldShort);
        Assert.Equal(runway, run.Aircraft.Phases.RequestedExit?.Taxiway);
        AssertStopsOnRunway(run, side);
    }

    /// <summary>
    /// A rolling exit onto the crossing runway survives a snapshot round trip on the rollout: the restored landing keeps the
    /// hold-short and the stored exit, turns onto the runway and makes no overrun call.
    /// </summary>
    [Fact]
    public void Rolling_ExitTheCrossingRunway_SurvivesSnapshot()
    {
        if (StageRollingReadyToTurn() is not { } staged)
        {
            return;
        }

        (HeldRun live, _) = staged;
        string runway = HeldRunway(live);
        CommandResult exit = live.Engine.SendCommand("TST001", $"EXIT {runway}");
        Assert.True(exit.Success, $"EXIT {runway} refused: {exit.Message}");
        ExitSide side = AssertReleasedExitReadback(exit, runway, expectedSide: null);
        TickSeconds(live, 3);

        HeldRun run = RoundTrip(live);
        var lines = new List<string>();
        Capture(run.Engine, run.Aircraft, lines);
        Assert.NotNull(run.Aircraft.Phases!.LahsoHoldShort);
        Assert.Equal(runway, run.Aircraft.Phases.RequestedExit?.Taxiway);
        AssertStopsOnRunway(run, side);
        Assert.DoesNotContain(lines, line => line.Contains("unable to hold short", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The LAHSO hold-short is kept through the runway hold, and dropped with the sequence that replaces it: a TAXI whose route never
    /// enters the held runway installs a fresh phase list, which carries no hold-short.
    /// </summary>
    [Fact]
    public void Taxi_ReplacingTheHold_DropsTheLahsoHoldShort()
    {
        if (StageHeld() is not { } run)
        {
            return;
        }

        Assert.NotNull(run.Aircraft.Phases!.LahsoHoldShort);
        string behind = PickExitBehindHold(run);
        CommandResult taxi = run.Engine.SendCommand("TST001", $"TAXI 28R {behind}");
        output.WriteLine($"TAXI 28R {behind}: success={taxi.Success} message={taxi.Message}");
        Assert.True(taxi.Success, $"TAXI 28R {behind} refused: {taxi.Message}");
        Assert.IsType<TaxiingPhase>(run.Aircraft.Phases!.CurrentPhase);
        Assert.Null(run.Aircraft.Phases.LahsoHoldShort);
    }

    /// <summary>Ticks the engine <paramref name="seconds"/> times.</summary>
    private static void TickSeconds(HeldRun run, int seconds)
    {
        for (int t = 0; t < seconds; t++)
        {
            run.Engine.TickOneSecond();
        }
    }

    /// <summary>Captures a snapshot, restores it into the same engine, and returns the run on the restored aircraft.</summary>
    private static HeldRun RoundTrip(HeldRun live)
    {
        live.Engine.RestoreFromSnapshot(live.Engine.CaptureSnapshot());
        AircraftState restored = live.Engine.World.FindAircraft("TST001") ?? throw new Xunit.Sdk.XunitException("the aircraft was not restored");
        return live with { Aircraft = restored };
    }

    /// <summary>
    /// A LAHSO landing already in the runway exit on SFO 28R, rolling at <see cref="HandedOffSpeedKts"/> some
    /// <see cref="HandedOffShortOfPointFt"/> short of the hold-short point with no exit before the point to take, the hold-short the
    /// LAHSO command computes still standing: the runway-exit half of a LAHSO rollout, staged directly as the too-late staging
    /// stages its landing, since a natural 1 nm final under LAHSO keeps the rollout in the landing to the point. Null when the
    /// layout or nav data is absent.
    /// </summary>
    private HeldRun? StageHandedOffBeforeCrossing()
    {
        if (SpawnLahsoArrival() is not { } spawned)
        {
            return null;
        }

        LahsoTarget target = spawned.Aircraft.Phases!.LahsoHoldShort!;
        RunwayInfo runway = spawned.Runway;
        LatLon threshold = LandingThreshold.Resolve(runway, spawned.Layout);
        double alongNm = target.DistFromThresholdNm - (HandedOffShortOfPointFt / GeoMath.FeetPerNm);
        var aircraft = new AircraftState
        {
            Callsign = "TST001",
            AircraftType = AircraftType,
            Position = GeoMath.ProjectPoint(threshold, runway.TrueHeading, alongNm),
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = runway.ElevationFt,
            IndicatedAirspeed = HandedOffSpeedKts,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "SFO",
                Destination = "SFO",
                FlightRules = "IFR",
                Altitude = PlannedAltitude.Ifr(3000),
            },
            Phases = new PhaseList
            {
                AssignedRunway = runway,
                LahsoHoldShort = new LahsoTarget
                {
                    Lat = target.Lat,
                    Lon = target.Lon,
                    DistFromThresholdNm = target.DistFromThresholdNm,
                    CrossingRunwayId = target.CrossingRunwayId,
                },
            },
        };
        aircraft.Phases.Add(new RunwayExitPhase());
        aircraft.Phases.Add(new HoldingAfterExitPhase());
        aircraft.Ground.Layout = spawned.Layout;
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, spawned.Layout));

        var engine = new SimulationEngine(GroundData, PushPlanStore.CreateShipped());
        engine.World.AddAircraft(aircraft);
        engine.Scenario = new SimScenarioState
        {
            ScenarioId = "test-sfo-lahso-handed-off",
            ScenarioName = "SFO 28R LAHSO rollout handed off to the runway exit short of 1L",
            RngSeed = 42,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = "SFO",
        };

        var run = new HeldRun(engine, aircraft, spawned.Layout, runway, target.CrossingRunwayId);
        engine.TickOneSecond();
        Assert.IsType<RunwayExitPhase>(aircraft.Phases.CurrentPhase);
        LahsoCrossing crossing = CrossingExit(run);
        output.WriteLine($"in the runway exit: gs={aircraft.GroundSpeed:F1} kt ahead={AheadToCrossingFt(run, crossing):F0} ft");
        Assert.True(ReadyToTurn(run, crossing), "staged too late to make the turn onto the crossing runway");
        return run;
    }

    /// <summary>The ground speed (kt) the runway-exit staging rolls at.</summary>
    private const double HandedOffSpeedKts = 30.0;

    /// <summary>How far (ft) short of the LAHSO hold-short point the runway-exit staging places the aircraft.</summary>
    private const double HandedOffShortOfPointFt = 2500.0;

    /// <summary>The nearest 28R exit behind the held aircraft (toward the landing threshold). Prints every candidate.</summary>
    private string PickExitBehindHold(HeldRun run)
    {
        LatLon threshold = LandingThreshold.Resolve(run.Runway, run.Layout);
        double heldFt = GeoMath.AlongTrackDistanceNm(run.Aircraft.Position, threshold, run.Runway.TrueHeading) * GeoMath.FeetPerNm;
        var candidates = new List<(string Taxiway, double AlongFt)>();
        foreach (GroundNode node in run.Layout.Nodes.Values)
        {
            if ((node.Type != GroundNodeType.RunwayHoldShort) || !NamesRunway(node.RunwayId?.ToString(), "28R"))
            {
                continue;
            }

            string? taxiway = node.Edges.Select(e => e.TaxiwayName).FirstOrDefault(n => !string.IsNullOrEmpty(n));
            if (taxiway is not null)
            {
                candidates.Add((taxiway, GeoMath.AlongTrackDistanceNm(node.Position, threshold, run.Runway.TrueHeading) * GeoMath.FeetPerNm));
            }
        }

        (string Taxiway, double AlongFt) behind = candidates.Where(c => c.AlongFt < heldFt).MaxBy(c => c.AlongFt);
        Assert.NotNull(behind.Taxiway);
        output.WriteLine($"held {heldFt:F0} ft from the 28R threshold; nearest exit behind {behind.Taxiway} at {behind.AlongFt:F0} ft");
        return behind.Taxiway;
    }

    /// <summary>
    /// The 1L crossing exit from the landing runway, as the exit search finds it from the threshold: its branch node, side,
    /// turn-off speed and turn-entry lead.
    /// </summary>
    private static LahsoCrossing CrossingExit(HeldRun run)
    {
        LatLon threshold = LandingThreshold.Resolve(run.Runway, run.Layout);
        AirportGroundLayout.CenterlineExitResult exit =
            run.Layout.FindRunwayExitFrom(threshold, run.Runway.TrueHeading, run.Runway.Designator, HeldRunwayToken, side: null)
            ?? throw new Xunit.Sdk.XunitException($"SFO 28R has no exit onto runway {HeldRunwayToken}");
        AircraftCategory category = AircraftCategorization.Categorize(run.Aircraft.AircraftType);
        double exitSpeed = exit.TurnOffSpeed(category);
        return new LahsoCrossing(
            exit.Path[0],
            exit.Side,
            category,
            exitSpeed,
            RolloutBraking.TurnEntryLeadNm(category, exitSpeed, exit.ExitAngle),
            RolloutBraking.NamedExitBrakingLimit(category, expedite: false)
        );
    }

    private static double AheadToCrossingFt(HeldRun run, LahsoCrossing crossing) =>
        GeoMath.AlongTrackDistanceNm(crossing.Branch.Position, run.Aircraft.Position, run.Runway.TrueHeading) * GeoMath.FeetPerNm;

    private static double DistToCrossingTurnEntryNm(HeldRun run, LahsoCrossing crossing) =>
        (AheadToCrossingFt(run, crossing) / GeoMath.FeetPerNm) - crossing.TurnEntryLeadNm;

    private static double RequiredDecelToCrossing(HeldRun run, LahsoCrossing crossing, double distNm) =>
        RolloutBraking.RequiredDecelKtsPerSec(run.Aircraft.GroundSpeed, crossing.ExitSpeed, distNm, crossing.Category);

    /// <summary>
    /// The crossing exit is makeable at its normal exit speed from here: the distance to its turn-entry point needs no more
    /// than three quarters of the firm named-exit braking limit.
    /// </summary>
    private static bool ReadyToTurn(HeldRun run, LahsoCrossing crossing)
    {
        double distNm = DistToCrossingTurnEntryNm(run, crossing);
        return (distNm > 0)
            && (
                (run.Aircraft.IndicatedAirspeed <= crossing.ExitSpeed + RolloutBraking.TurnOffSpeedToleranceKts)
                || (RequiredDecelToCrossing(run, crossing, distNm) <= (0.75 * crossing.FirmLimit))
            );
    }

    /// <summary>
    /// Ticks a fresh LAHSO arrival until it is rolling on 28R far enough before 1L to make the turn at its normal exit speed,
    /// and returns it there. Null when the layout or nav data is absent (silent skip).
    /// </summary>
    private (HeldRun Run, LahsoCrossing Crossing)? StageRollingReadyToTurn()
    {
        if (SpawnLahsoArrival() is not { } run)
        {
            return null;
        }

        LahsoCrossing crossing = CrossingExit(run);
        for (int t = 1; t <= 420; t++)
        {
            run.Engine.TickOneSecond();
            Phase? current = run.Aircraft.Phases!.CurrentPhase;
            if (current is not LandingPhase landing)
            {
                if (current is RunwayHoldingPhase or RunwayExitPhase or HoldingAfterExitPhase)
                {
                    Assert.Fail($"left the landing before rolling ready to turn; phase {current?.Name}");
                }

                continue;
            }

            if ((landing.CurrentState != LandingPhase.State.Rollout) || !ReadyToTurn(run, crossing))
            {
                continue;
            }

            output.WriteLine(
                $"rolling ready to turn at t+{t}s: gs={run.Aircraft.GroundSpeed:F1} kt ahead={AheadToCrossingFt(run, crossing):F0} ft "
                    + $"exitSpeed={crossing.ExitSpeed:F0} kt firm={crossing.FirmLimit:F1} kt/s"
            );
            return (run, crossing);
        }

        Assert.Fail("never rolled into the ready-to-turn state");
        return null;
    }

    /// <summary>
    /// A LAHSO landing on SFO 28R already rolling too close to 1L to make the turn at its normal exit speed: at 135 kt, stopping
    /// at the hold-short point needs 6.8 kt/s (inside the LAHSO ceiling's max-effort 7.5, so holding short still works), while
    /// turning onto 1L at its standard exit speed needs more than the 5 kt/s firm named-exit limit over the turn-entry distance.
    /// A natural 1 nm final rollout brakes to the point comfortably and can always make the turn, so this stages the tight roll
    /// directly on the runway, with the hold-short the LAHSO command computes. Null when the layout or nav data is absent.
    /// </summary>
    private (HeldRun Run, LahsoCrossing Crossing)? StageRollingTooLate()
    {
        if (SpawnLahsoArrival() is not { } spawned)
        {
            return null;
        }

        LahsoTarget target = spawned.Aircraft.Phases!.LahsoHoldShort!;
        AirportGroundLayout layout = spawned.Layout;
        RunwayInfo runway = spawned.Runway;
        double noseOffsetFt = AircraftLength.ResolveFt(AircraftType) / 2.0;
        double stopAlongNm = target.DistFromThresholdNm - ((noseOffsetFt + LahsoStopMarginFt) / GeoMath.FeetPerNm);
        double stopDistNm = RolloutBraking.BrakingDistanceNm(RollingTooLateSpeedKts, 0, RollingTooLateDecelKtsPerSec);
        LatLon threshold = LandingThreshold.Resolve(runway, layout);
        LatLon position = GeoMath.ProjectPoint(threshold, runway.TrueHeading, stopAlongNm - stopDistNm);

        var aircraft = new AircraftState
        {
            Callsign = "TST001",
            AircraftType = AircraftType,
            Position = position,
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = runway.ElevationFt,
            IndicatedAirspeed = RollingTooLateSpeedKts,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "SFO",
                Destination = "SFO",
                FlightRules = "IFR",
                Altitude = PlannedAltitude.Ifr(3000),
            },
            Phases = new PhaseList
            {
                AssignedRunway = runway,
                LahsoHoldShort = new LahsoTarget
                {
                    Lat = target.Lat,
                    Lon = target.Lon,
                    DistFromThresholdNm = target.DistFromThresholdNm,
                    CrossingRunwayId = target.CrossingRunwayId,
                },
            },
        };
        aircraft.Phases.Add(new LandingPhase());
        aircraft.Ground.Layout = layout;
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));

        var engine = new SimulationEngine(GroundData, PushPlanStore.CreateShipped());
        engine.World.AddAircraft(aircraft);
        engine.Scenario = new SimScenarioState
        {
            ScenarioId = "test-sfo-lahso-rolling-too-late",
            ScenarioName = "SFO 28R LAHSO rolling too late to turn onto 1L",
            RngSeed = 42,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = "SFO",
        };

        var run = new HeldRun(engine, aircraft, layout, runway, target.CrossingRunwayId);
        LandingPhase landing = Assert.IsType<LandingPhase>(aircraft.Phases.CurrentPhase);
        Assert.Equal(LandingPhase.State.Rollout, landing.CurrentState);
        LahsoCrossing crossing = CrossingExit(run);
        double firm = crossing.FirmLimit;
        double maxEffort = CategoryPerformance.ExpediteExitDecelRate(crossing.Category);
        double distToEntryNm = DistToCrossingTurnEntryNm(run, crossing);
        double requiredStop = RolloutBraking.DecelOverDistanceKtsPerSec(RollingTooLateSpeedKts, 0, stopDistNm);
        double noseToPointNm = stopDistNm + (LahsoStopMarginFt / GeoMath.FeetPerNm);
        double overrunDecel = RolloutBraking.DecelOverDistanceKtsPerSec(RollingTooLateSpeedKts, 0, noseToPointNm);
        double requiredExit = RequiredDecelToCrossing(run, crossing, distToEntryNm);
        output.WriteLine(
            $"rolling too late: gs={aircraft.GroundSpeed:F1} kt ahead={AheadToCrossingFt(run, crossing):F0} ft "
                + $"dist={distToEntryNm * GeoMath.FeetPerNm:F0} ft stopDecel={requiredStop:F2} kt/s "
                + $"overrunDecel={overrunDecel:F2} kt/s exitDecel={requiredExit:F2} kt/s firm={firm:F1} max={maxEffort:F1}"
        );
        Assert.True(requiredStop > firm, $"the staged roll is firm-stoppable ({requiredStop:F2} <= {firm:F1} kt/s)");
        Assert.True(overrunDecel <= maxEffort, $"the staged roll is beyond max-effort stopping ({overrunDecel:F2} > {maxEffort:F1} kt/s)");
        Assert.True(requiredExit > (1.1 * firm), $"the staged turn is not past the firm limit ({requiredExit:F2} <= {1.1 * firm:F1} kt/s)");
        return (run, crossing);
    }

    /// <summary>
    /// Asserts an accepted exit that released a LAHSO hold-short reads back the exit alone: "Left on runway 1L" or "Right on
    /// runway 1L" (no "holding short", no "stored until cleared to cross"), terminal equal to the controller's message and the
    /// spoken form in runway words. Returns the side it names, checked against <paramref name="expectedSide"/> when given.
    /// </summary>
    private static ExitSide AssertReleasedExitReadback(CommandResult result, string runway, ExitSide? expectedSide)
    {
        string left = $"Left on runway {runway}";
        string right = $"Right on runway {runway}";
        string message = result.Message ?? "";
        Assert.True((message == left) || (message == right), $"readback '{message}' is not 'Left/Right on runway {runway}'");
        ExitSide side = (message == left) ? ExitSide.Left : ExitSide.Right;
        if (expectedSide is { } expected)
        {
            Assert.Equal(expected, side);
        }

        Assert.Equal(message, result.PilotReadback?.Speech.Terminal);
        string spokenSide = (side == ExitSide.Left) ? "left" : "right";
        Assert.Equal($"{spokenSide} on runway {PhraseologyVerbalizer.SpellRunway(runway)}", result.PilotReadback?.Speech.Tts);
        return side;
    }

    /// <summary>Asserts the released runway hold completes into the runway exit within five ticks.</summary>
    private static void AssertHoldReleasesIntoExit(HeldRun run)
    {
        for (int t = 0; t < 5; t++)
        {
            if (run.Aircraft.Phases!.CurrentPhase is RunwayExitPhase)
            {
                return;
            }

            run.Engine.TickOneSecond();
        }

        Assert.Fail($"the hold did not complete into the runway exit within 5 ticks; phase {run.Aircraft.Phases!.CurrentPhase?.Name}");
    }

    /// <summary>
    /// Ticks the released exit until the aircraft stops on the crossing runway: over its pavement with
    /// <see cref="RunwayUseKind.OnSurface"/> while in the exit, stopping in <see cref="HoldingAfterExitPhase"/> on the side the
    /// exit took, never back in the runway hold.
    /// </summary>
    private void AssertStopsOnRunway(HeldRun run, ExitSide side)
    {
        AirportGroundLayout layout = run.Layout;
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", HeldRunwayToken));
        var body = AircraftBody.Of(run.Aircraft.AircraftType);
        bool sawOnRunway = false;
        bool stoppedOnRunway = false;
        for (int t = 1; t <= 300; t++)
        {
            run.Engine.TickOneSecond();
            Phase? phase = run.Aircraft.Phases!.CurrentPhase;
            Assert.IsNotType<RunwayHoldingPhase>(phase);
            if (phase is not (RunwayExitPhase or HoldingAfterExitPhase))
            {
                continue;
            }

            bool overPavement = RunwayOccupancy.AnyPartOverStrictPavement(
                body,
                AircraftBody.AllParts,
                (run.Aircraft.Position, run.Aircraft.TrueHeading.Degrees),
                runway
            );
            if (overPavement)
            {
                Assert.Equal(RunwayUseKind.OnSurface, RunwayOccupancy.Classify(run.Aircraft, runway, layout)?.Kind);
                sawOnRunway = true;
            }

            if ((phase is HoldingAfterExitPhase) && (run.Aircraft.GroundSpeed < 0.5))
            {
                Assert.True(overPavement, $"{run.Aircraft.Callsign} stopped off runway {HeldRunwayToken}'s pavement");
                double fromLandingFt =
                    GeoMath.SignedCrossTrackDistanceNm(
                        run.Aircraft.Position,
                        new LatLon(run.Runway.ThresholdLatitude, run.Runway.ThresholdLongitude),
                        run.Runway.TrueHeading
                    ) * GeoMath.FeetPerNm;
                bool rightSide = (side == ExitSide.Left) ? (fromLandingFt < 0.0) : (fromLandingFt > 0.0);
                Assert.True(rightSide, $"{run.Aircraft.Callsign} stopped {fromLandingFt:F0} ft off the landing centreline, not the {side} side");
                stoppedOnRunway = true;
                break;
            }
        }

        output.WriteLine(
            $"stop: sawOnRunway={sawOnRunway} stopped={stoppedOnRunway} phase={run.Aircraft.Phases?.CurrentPhase?.Name} "
                + $"taxiway={run.Aircraft.Ground.CurrentTaxiway ?? "(none)"}"
        );
        Assert.True(sawOnRunway, $"never over runway {HeldRunwayToken}'s pavement");
        Assert.True(stoppedOnRunway, $"never stopped on runway {HeldRunwayToken}; phase {run.Aircraft.Phases?.CurrentPhase?.Name}");
    }

    /// <summary>Collects the engine's warning and terminal lines for this aircraft, as a test asserts calls made.</summary>
    private static void Capture(SimulationEngine engine, AircraftState aircraft, List<string> lines)
    {
        engine.WarningEmitted += (callsign, line) =>
        {
            if (callsign == aircraft.Callsign)
            {
                lines.Add(line);
            }
        };
        engine.TerminalEntryEmitted += entry =>
        {
            if (entry.Callsign == aircraft.Callsign)
            {
                lines.Add(entry.Message);
            }
        };
    }

    /// <summary>
    /// The 28R exit past the LAHSO hold-short point the test names, checked against the layout's exits (a runway hold-short
    /// node of a taxiway leaving the runway) to lie well past the held aircraft. Prints every candidate.
    /// </summary>
    private string PickExitBeyondHold(HeldRun run)
    {
        LatLon threshold = LandingThreshold.Resolve(run.Runway, run.Layout);
        double heldFt = GeoMath.AlongTrackDistanceNm(run.Aircraft.Position, threshold, run.Runway.TrueHeading) * GeoMath.FeetPerNm;
        output.WriteLine($"held {heldFt:F0} ft from the 28R threshold");

        var candidates = new List<(string Taxiway, double AlongFt)>();
        foreach (GroundNode node in run.Layout.Nodes.Values)
        {
            if ((node.Type != GroundNodeType.RunwayHoldShort) || !NamesRunway(node.RunwayId?.ToString(), "28R"))
            {
                continue;
            }

            string? taxiway = node.Edges.Select(e => e.TaxiwayName).FirstOrDefault(n => !string.IsNullOrEmpty(n));
            if (taxiway is null)
            {
                continue;
            }

            double alongFt = GeoMath.AlongTrackDistanceNm(node.Position, threshold, run.Runway.TrueHeading) * GeoMath.FeetPerNm;
            output.WriteLine($"  candidate {taxiway} node #{node.Id} at {alongFt:F0} ft");
            candidates.Add((taxiway, alongFt));
        }

        // D: the first right-angle exit past the 1L crossing (T, nearer, is a high-speed exit leaving from inside the crossing).
        Assert.Contains(candidates, c => (c.Taxiway == ExitPastHold) && (c.AlongFt > heldFt + ExitBeyondHoldFt));
        return ExitPastHold;
    }
}
