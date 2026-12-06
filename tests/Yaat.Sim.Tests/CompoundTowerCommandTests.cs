using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

/// <summary>
/// E2E tests for compound commands starting with tower commands (CTO, LUAW)
/// followed by post-departure blocks (DCT, FH, CM, etc.).
/// Verifies that blocks after `;` are enqueued and execute after phases complete.
/// </summary>
public class CompoundTowerCommandTests
{
    private readonly ITestOutputHelper _output;

    public CompoundTowerCommandTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    private static PhaseContext MakePhaseContext(AircraftState ac, double delta = 1.0)
    {
        RunwayInfo? runway = ac.Phases?.AssignedRunway;
        return new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = delta,
            Runway = runway,
            FieldElevation = runway?.ElevationFt ?? 0,
            Logger = NullLogger.Instance,
        };
    }

    /// <summary>
    /// EF 28R, CLAND — both clauses are tower commands that get applied in the same
    /// parallel block. The result message must include both verbs ("Make straight-in" AND
    /// "Cleared to land") so the RPO sees the full outcome. Pre-fix, only the first
    /// clause's message was returned and the second was silently dropped, which left
    /// the RPO unsure whether the landing clearance had taken effect.
    /// </summary>
    [Fact]
    public void EnterFinal_Comma_ClearedToLand_ReturnsBothMessages()
    {
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb);

        RunwayInfo rwy = NavigationDatabase.Instance.GetRunway("OAK", "28R")!;
        var ac = new AircraftState
        {
            Callsign = "N42416",
            AircraftType = "C172",
            // Place 0.05° south of the threshold, well into the OAK pattern bounds.
            Position = new LatLon(rwy.ThresholdLatitude - 0.05, rwy.ThresholdLongitude),
            TrueHeading = new TrueHeading(280),
            Altitude = 1500,
            IndicatedAirspeed = 90,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "OAK",
                Destination = "OAK",
                FlightRules = "VFR",
                HasFlightPlan = true,
            },
        };
        PatternWaypoints waypoints = PatternGeometry.Compute(
            new PatternGeometryRequest(rwy, AircraftCategory.Piston, "", 0, PatternDirection.Left)
            {
                SizeOverrideNm = null,
                AltitudeOverrideFt = null,
                AirportRunways = null,
                AuthoredRunway = null,
                ActiveRunways = ActiveRunways.Empty,
                Commanded = PatternCommanded.None,
            }
        );
        var phases = new PhaseList { AssignedRunway = rwy };
        phases.Add(new Yaat.Sim.Phases.Pattern.DownwindPhase { Waypoints = waypoints });
        ac.Phases = phases;
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        var compound = new CompoundCommand([new ParsedBlock(null, [new EnterFinalCommand("28R"), new ClearedToLandCommand()])]);
        CommandResult result = CommandDispatcher.DispatchCompound(compound, ac, TestDispatch.Context(new Random(42), validateDctFixes: false));

        Assert.True(result.Success, $"Dispatch failed: {result.Message}");
        Assert.NotNull(result.Message);
        Assert.Contains("Make straight-in", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Cleared to land", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ClearanceType.ClearedToLand, ac.Phases?.LandingClearance);
    }

    /// <summary>
    /// CTO MR270; DCT SUNOL — the DCT block must be enqueued after the
    /// tower command (CTO) is processed. Currently the DCT block is silently
    /// dropped because DispatchWithPhase returns early.
    /// </summary>
    [Fact]
    public void Cto_Semicolon_Dct_EnqueuesPostDepartureBlock()
    {
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }

        AircraftState ac = LinedUpAircraft.AtOak28R("TEST1");

        // Parse the compound command
        ParseResult<CompoundCommand> parseResult = CommandParser.ParseCompound("CTO MR270; DCT SUNOL", ac.FlightPlan.Route);
        Assert.True(parseResult.IsSuccess, $"Parse failed: {parseResult.Reason}");
        Assert.Equal(2, parseResult.Value!.Blocks.Count);

        // Dispatch the compound command
        CommandResult result = CommandDispatcher.DispatchCompound(
            parseResult.Value,
            ac,
            TestDispatch.Context(Random.Shared, validateDctFixes: false)
        );

        Assert.True(result.Success, $"Dispatch failed: {result.Message}");

        // The DCT block must be enqueued in the command queue
        Assert.True(ac.Queue.Blocks.Count > 0, "DCT block was not enqueued — remaining compound blocks after tower command were dropped");

        // The queue should not be complete yet (DCT hasn't executed)
        Assert.False(ac.Queue.IsComplete, "Queue should not be complete before phases finish");
    }

    /// <summary>
    /// Full E2E: CTO MR270; DCT SUNOL — aircraft takes off, turns right 270°,
    /// climbs through InitialClimb, then after phases complete the DCT block
    /// executes and sets SUNOL as navigation target.
    /// Logs position/heading/phase each tick for diagnostics.
    /// </summary>
    [Fact]
    public void Cto_MR270_Dct_ExecutesAfterPhasesComplete()
    {
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }

        AircraftState ac = LinedUpAircraft.AtOak28R("TEST1");

        // Parse and dispatch
        ParseResult<CompoundCommand> parseResult = CommandParser.ParseCompound("CTO MR270; DCT SUNOL", ac.FlightPlan.Route);
        Assert.True(parseResult.IsSuccess, $"Parse failed: {parseResult.Reason}");

        CommandResult result = CommandDispatcher.DispatchCompound(
            parseResult.Value!,
            ac,
            TestDispatch.Context(Random.Shared, validateDctFixes: false)
        );
        Assert.True(result.Success, $"Dispatch failed: {result.Message}");

        // Tick the simulation: PhaseRunner then FlightPhysics per tick
        bool phasesCompleted = false;
        bool dctApplied = false;
        int maxTicks = 600;

        for (int tick = 0; tick < maxTicks; tick++)
        {
            // PhaseRunner first (matches SimulationEngine order)
            PhaseContext ctx = MakePhaseContext(ac);
            PhaseRunner.Tick(ac, ctx);

            // FlightPhysics (includes UpdateCommandQueue)
            FlightPhysics.Update(ac, 1.0);

            // Log every 10 ticks or on key events
            string phaseName = ac.Phases?.CurrentPhase?.Name ?? (ac.Phases?.IsComplete == true ? "COMPLETE" : "NONE");
            bool isPhaseTransition = tick == 0 || (tick > 0 && phaseName != (ac.Phases?.CurrentPhase?.Name ?? ""));

            if (tick % 10 == 0 || isPhaseTransition || !phasesCompleted)
            {
                _output.WriteLine(
                    $"t={tick, 4}: phase={phaseName, -20} hdg={ac.TrueHeading.Degrees:F0} alt={ac.Altitude:F0} ias={ac.IndicatedAirspeed:F0} "
                        + $"onGround={ac.IsOnGround} navRoute={ac.Targets.NavigationRoute.Count} queueBlocks={ac.Queue.Blocks.Count} "
                        + $"queueIdx={ac.Queue.CurrentBlockIndex} queueDone={ac.Queue.IsComplete}"
                );
            }

            // Detect when phases complete
            if (!phasesCompleted && ac.Phases?.CurrentPhase is null)
            {
                phasesCompleted = true;
                _output.WriteLine($"*** Phases completed at tick {tick} ***");
            }

            // Detect when DCT block applies (navigation route gets SUNOL)
            if (phasesCompleted && !dctApplied && ac.Targets.NavigationRoute.Count > 0)
            {
                dctApplied = true;
                _output.WriteLine($"*** DCT applied at tick {tick}: route=[{string.Join(", ", ac.Targets.NavigationRoute.Select(r => r.Name))}] ***");
            }

            if (dctApplied)
            {
                break;
            }
        }

        // Assertions
        Assert.True(phasesCompleted, "Phases should have completed (InitialClimb departure heading reached)");
        Assert.True(dctApplied, "DCT SUNOL should have been applied after phases completed");
        Assert.Contains(ac.Targets.NavigationRoute, t => t.Name == "SUNOL");
    }

    // -------------------------------------------------------------------------
    // Compound pattern entry + tower command (dry-run validation)
    // -------------------------------------------------------------------------

    private static AircraftState MakeAircraftWithoutPhases()
    {
        return new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = "C172",
            Position = new LatLon(37.72, -122.22),
            TrueHeading = new TrueHeading(280),
            Altitude = 1500,
            IndicatedAirspeed = 100,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan { Destination = "OAK", FlightRules = "VFR" },
        };
    }

    [Fact]
    public void Erd_Comma_Cland_Succeeds_WithoutPriorPhases()
    {
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }

        AircraftState ac = MakeAircraftWithoutPhases();

        ParseResult<CompoundCommand> parseResult = CommandParser.ParseCompound("ERD 28R, CL", ac.FlightPlan.Route);
        Assert.True(parseResult.IsSuccess, $"Parse failed: {parseResult.Reason}");

        CommandResult result = CommandDispatcher.DispatchCompound(
            parseResult.Value!,
            ac,
            TestDispatch.Context(new Random(42), validateDctFixes: false)
        );

        Assert.True(result.Success, $"Dispatch failed: {result.Message}");
        Assert.NotNull(ac.Phases);
        Assert.Equal("28R", ac.Phases!.AssignedRunway?.Designator);
        Assert.Equal(ClearanceType.ClearedToLand, ac.Phases.LandingClearance);
    }

    [Fact]
    public void Erd_Semicolon_Cland_Succeeds_WithoutPriorPhases()
    {
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }

        AircraftState ac = MakeAircraftWithoutPhases();

        ParseResult<CompoundCommand> parseResult = CommandParser.ParseCompound("ERD 28R; CL", ac.FlightPlan.Route);
        Assert.True(parseResult.IsSuccess, $"Parse failed: {parseResult.Reason}");

        CommandResult result = CommandDispatcher.DispatchCompound(
            parseResult.Value!,
            ac,
            TestDispatch.Context(new Random(42), validateDctFixes: false)
        );

        Assert.True(result.Success, $"Dispatch failed: {result.Message}");
        Assert.NotNull(ac.Phases);
        Assert.Equal("28R", ac.Phases!.AssignedRunway?.Designator);
        // CLAND is in a deferred block — it won't be applied until the queue advances.
        // But the dispatch itself should succeed (not be rejected upfront).
    }

    [Fact]
    public void Cland_Alone_Fails_WithoutPhases()
    {
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }

        AircraftState ac = MakeAircraftWithoutPhases();

        ParseResult<CompoundCommand> parseResult = CommandParser.ParseCompound("CL", ac.FlightPlan.Route);
        Assert.True(parseResult.IsSuccess, $"Parse failed: {parseResult.Reason}");

        CommandResult result = CommandDispatcher.DispatchCompound(
            parseResult.Value!,
            ac,
            TestDispatch.Context(new Random(42), validateDctFixes: false)
        );

        Assert.False(result.Success, "CLAND without phases should fail");
    }

    [Fact]
    public void Ground_Command_Fails_While_Airborne()
    {
        AircraftState ac = MakeAircraftWithoutPhases();
        ac.IsOnGround = false;

        ParseResult<CompoundCommand> parseResult = CommandParser.ParseCompound("TAXI A", ac.FlightPlan.Route);
        Assert.True(parseResult.IsSuccess, $"Parse failed: {parseResult.Reason}");

        CommandResult result = CommandDispatcher.DispatchCompound(
            parseResult.Value!,
            ac,
            TestDispatch.Context(new Random(42), validateDctFixes: false)
        );

        Assert.False(result.Success, "Ground command while airborne should fail");
    }

    // --- Word-alias separators: AND for `,`, THEN for `;` (issue #164) ---

    [Fact]
    public void ParseCompound_AndAlias_ProducesSameStructureAsComma()
    {
        ParseResult<CompoundCommand> aliasResult = CommandParser.ParseCompound("CTO MRT 28R, CL");
        ParseResult<CompoundCommand> aliasResult2 = CommandParser.ParseCompound("CTO MRT 28R AND CL");

        Assert.True(aliasResult.IsSuccess, $"comma form failed: {aliasResult.Reason}");
        Assert.True(aliasResult2.IsSuccess, $"AND form failed: {aliasResult2.Reason}");

        List<ParsedBlock> commaBlocks = aliasResult.Value!.Blocks;
        List<ParsedBlock> andBlocks = aliasResult2.Value!.Blocks;

        Assert.Equal(commaBlocks.Count, andBlocks.Count);
        for (int b = 0; b < commaBlocks.Count; b++)
        {
            Assert.Equal(commaBlocks[b].Commands.Count, andBlocks[b].Commands.Count);
            for (int c = 0; c < commaBlocks[b].Commands.Count; c++)
            {
                Assert.Equal(commaBlocks[b].Commands[c].GetType(), andBlocks[b].Commands[c].GetType());
            }
        }
    }

    [Fact]
    public void ParseCompound_ThenAlias_ProducesSameStructureAsSemicolon()
    {
        ParseResult<CompoundCommand> semiResult = CommandParser.ParseCompound("CTO MRT 28R; CL");
        ParseResult<CompoundCommand> thenResult = CommandParser.ParseCompound("CTO MRT 28R THEN CL");

        Assert.True(semiResult.IsSuccess, $"semicolon form failed: {semiResult.Reason}");
        Assert.True(thenResult.IsSuccess, $"THEN form failed: {thenResult.Reason}");

        List<ParsedBlock> semiBlocks = semiResult.Value!.Blocks;
        List<ParsedBlock> thenBlocks = thenResult.Value!.Blocks;

        Assert.Equal(semiBlocks.Count, thenBlocks.Count);
        for (int b = 0; b < semiBlocks.Count; b++)
        {
            Assert.Equal(semiBlocks[b].Commands.Count, thenBlocks[b].Commands.Count);
            for (int c = 0; c < semiBlocks[b].Commands.Count; c++)
            {
                Assert.Equal(semiBlocks[b].Commands[c].GetType(), thenBlocks[b].Commands[c].GetType());
            }
        }
    }

    // --- Immediate takeoff: dispatcher wires CTO IMM → IsExpeditingLineup ---

    private static CompoundCommand Block(ParsedCommand cmd) => new([new ParsedBlock(null, [cmd])]);

    [Fact]
    public void CtoImmediate_SetsExpeditingLineupFlag()
    {
        AircraftState ac = LinedUpAircraft.AtOak28R("TEST1");
        CompoundCommand compound = Block(new ClearedForTakeoffCommand(new DefaultDeparture()) { Immediate = true });

        CommandResult result = CommandDispatcher.DispatchCompound(compound, ac, TestDispatch.Context(new Random(42), validateDctFixes: false));

        Assert.True(result.Success, $"Dispatch failed: {result.Message}");
        Assert.True(ac.Ground.IsExpeditingLineup);
    }

    [Fact]
    public void PlainCto_DoesNotSetExpeditingLineupFlag()
    {
        AircraftState ac = LinedUpAircraft.AtOak28R("TEST1");
        CompoundCommand compound = Block(new ClearedForTakeoffCommand(new DefaultDeparture()));

        CommandResult result = CommandDispatcher.DispatchCompound(compound, ac, TestDispatch.Context(new Random(42), validateDctFixes: false));

        Assert.True(result.Success, $"Dispatch failed: {result.Message}");
        Assert.False(ac.Ground.IsExpeditingLineup);
    }

    [Fact]
    public void Ctoc_ClearsExpeditingLineupFlag()
    {
        AircraftState ac = LinedUpAircraft.AtOak28R("TEST1");
        CommandDispatcher.DispatchCompound(
            Block(new ClearedForTakeoffCommand(new DefaultDeparture()) { Immediate = true }),
            ac,
            TestDispatch.Context(new Random(42), validateDctFixes: false)
        );
        Assert.True(ac.Ground.IsExpeditingLineup);

        CommandDispatcher.DispatchCompound(
            Block(new CancelTakeoffClearanceCommand()),
            ac,
            TestDispatch.Context(new Random(42), validateDctFixes: false)
        );

        Assert.False(ac.Ground.IsExpeditingLineup);
    }

    /// <summary>
    /// `CTO, R270` — the RPO means the departure modifier `CTO MR270`. Applied as typed, the turn would go in
    /// ahead of the takeoff chain and never complete on a stationary aircraft, wedging every phase behind it and
    /// leaving CTO/CTOC refused. The turn's refusal refuses the whole transmission (YAAT-93): no MakeTurnPhase anywhere
    /// in the list, no takeoff clearance, and a following CTO still applies.
    /// </summary>
    [Fact]
    public void CtoComma_R270_OnGround_DoesNotWedge()
    {
        AircraftState ac = LinedUpAircraft.AtOak28R("TEST1");

        ParseResult<CompoundCommand> parseResult = CommandParser.ParseCompound("CTO, R270", ac.FlightPlan.Route);
        Assert.True(parseResult.IsSuccess, $"Parse failed: {parseResult.Reason}");

        CommandResult result = CommandDispatcher.DispatchCompound(
            parseResult.Value!,
            ac,
            TestDispatch.Context(new Random(42), validateDctFixes: false)
        );

        _output.WriteLine($"CTO, R270: Success={result.Success} Message={result.Message}");

        Assert.False(result.Success, $"CTO, R270 should be refused on the ground but got: {result.Message}");
        Assert.DoesNotContain(ac.Phases!.Phases, p => p is MakeTurnPhase);

        // The turn's refusal refuses the whole transmission: the takeoff clearance did not apply either.
        LinedUpAndWaitingPhase lineUp = Assert.IsType<LinedUpAndWaitingPhase>(ac.Phases.CurrentPhase);
        Assert.False(
            lineUp.Requirements.Single(r => r.Type == ClearanceType.ClearedForTakeoff).IsSatisfied,
            "The refused transmission must not satisfy the takeoff clearance requirement"
        );

        // Nothing is wedged: a following plain CTO applies.
        ParseResult<CompoundCommand> cto = CommandParser.ParseCompound("CTO", ac.FlightPlan.Route);
        Assert.True(cto.IsSuccess, $"Parse failed: {cto.Reason}");
        CommandResult ctoResult = CommandDispatcher.DispatchCompound(cto.Value!, ac, TestDispatch.Context(new Random(42), validateDctFixes: false));

        _output.WriteLine($"CTO: Success={ctoResult.Success} Message={ctoResult.Message}");
        Assert.True(ctoResult.Success, $"CTO after the refused transmission should apply but got: {ctoResult.Message}");
        Assert.True(lineUp.Requirements.Single(r => r.Type == ClearanceType.ClearedForTakeoff).IsSatisfied);
    }
}
