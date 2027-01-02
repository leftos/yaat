using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// Pins the declared <c>CommandDefinition.QueuedDimension</c> table — what a command occupies while it is
/// still waiting in the queue, i.e. which incoming commands displace it before it fires.
///
/// Before the table, <c>CommandDescriber.GetQueuedCommandDimension</c> was a hand-maintained <c>or</c> chain
/// (pattern entries, approaches, holds, and — after #422 — MLT/MRT) and every other verb fell through
/// <c>ClassifyCommand</c> to <c>Immediate</c> → <c>None</c>. Meanwhile <c>CommandBlock.Dimensions</c> is built
/// from <c>GetCommandDimension</c>, which reports a tower verb as <c>All</c> and a surface verb as <c>Ground</c>. So in
/// <c>SplitBlockNonConflicting</c> the block reported a conflict in aggregate while every one of its commands
/// tested as non-conflicting, and the whole block survived the supersede — for ~50 verbs.
///
/// The cases below are the behaviours that were wrong, not a restatement of the table.
/// </summary>
public class QueuedCommandDimensionTests
{
    public QueuedCommandDimensionTests() => TestVnasData.EnsureInitialized();

    private static AircraftState Airborne() =>
        new()
        {
            Callsign = "N929AW",
            AircraftType = "BE33",
            Position = new LatLon(37.7, -122.2),
            TrueHeading = new TrueHeading(090),
            TrueTrack = new TrueHeading(090),
            Altitude = 3000,
            IndicatedAirspeed = 120,
            IsOnGround = false,
        };

    /// <summary>
    /// The same airborne aircraft, operating at KOAK so <c>CommandDispatcher.ResolveRunway</c> can resolve
    /// "28R" — <c>Airborne()</c> files no airport, and an unresolvable runway would reject RWY for a reason
    /// that has nothing to do with the dimension under test. Kept separate so the shared factory stays
    /// airport-free for every other case.
    /// </summary>
    private static AircraftState AirborneAtOakland()
    {
        AircraftState ac = Airborne();
        ac.AirportId = "KOAK";
        return ac;
    }

    private static DispatchContext Ctx(bool preserveConditionals) =>
        TestDispatch.Context(Random.Shared, validateDctFixes: false, preserveConditionals: preserveConditionals);

    private static void Dispatch(string text, AircraftState ac, bool preserveConditionals)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, $"parse failed for '{text}': {parsed.Reason}");
        CommandResult result = CommandDispatcher.DispatchCompound(parsed.Value!, ac, Ctx(preserveConditionals));
        Assert.True(result.Success, $"dispatch failed for '{text}': {result.Message}");
    }

    /// <summary>True when a not-yet-fired block still holds a command of <paramref name="type"/>.</summary>
    private static bool StillQueued(AircraftState ac, CanonicalCommandType type) =>
        ac.Queue.Blocks.Any(b =>
            !b.IsApplied && (b.ParsedCommands ?? []).Any(c => c is not UnsupportedCommand && CommandDescriber.ToCanonicalType(c) == type)
        );

    /// <summary>Queues "AT 5000 {queued}", then issues {incoming} as a fresh command.</summary>
    private static AircraftState QueueThen(string queued, string incoming) => QueueThen(Airborne(), queued, incoming);

    /// <summary>
    /// As <see cref="QueueThen(string, string)"/>, on a caller-supplied aircraft — the runway cases need one
    /// operating at KOAK so the designator resolves.
    /// </summary>
    private static AircraftState QueueThen(AircraftState ac, string queued, string incoming)
    {
        Dispatch($"AT 5000 {queued}", ac, preserveConditionals: false);
        Dispatch(incoming, ac, preserveConditionals: false);
        return ac;
    }

    // ---------------------------------------------------------------------------------------------------
    // The family the finding named: pattern modifiers are lateral plans while they wait.
    // 7110.65 §3-8-1 lists EXTEND DOWNWIND / MAKE SHORT APPROACH / CIRCLE THE AIRPORT / MAKE LEFT THREE-SIXTY
    // under SEQUENCE/SPACING APPLICATION — each adjusts the horizontal path flown, so a fresh vector replaces
    // the plan. TryMakeTurn in particular never rejects: with no Phases it builds its own PhaseList and starts
    // the turn on any airborne aircraft, so a surviving queued L360 would spin the aircraft off the new vector.
    // ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("TD", CanonicalCommandType.TurnDownwind)]
    [InlineData("EXT", CanonicalCommandType.ExtendPattern)]
    [InlineData("SA", CanonicalCommandType.MakeShortApproach)]
    [InlineData("L360", CanonicalCommandType.MakeLeft360)]
    [InlineData("P270", CanonicalCommandType.Plan270)]
    [InlineData("CA", CanonicalCommandType.CircleAirport)]
    public void FreshVector_CancelsQueuedPatternModifier(string verb, CanonicalCommandType type)
    {
        AircraftState ac = QueueThen(verb, "FH 270");
        Assert.False(StillQueued(ac, type), $"the fresh FH vector should have cancelled the queued {verb}");
    }

    [Fact]
    public void AltitudeAssignment_LeavesQueuedPatternModifierAlone()
    {
        // The other half of the contract: a queued lateral plan occupies ONLY the lateral axis, so an
        // altitude assignment issued on the way to the trigger must not disturb it.
        AircraftState ac = QueueThen("EXT", "CM 7000");
        Assert.True(StillQueued(ac, CanonicalCommandType.ExtendPattern), "CM must not cancel a queued EXT — different axis");
    }

    // ---------------------------------------------------------------------------------------------------
    // Landing options are landing clearances, not annotations (7110.65 §3-8-1 phraseology block, §3-8-2
    // "arriving aircraft"). They were None, which did not preserve them: TrySetupOptionClearance ->
    // ReplaceApproachEnding hard-rejects with no pending terminal, so surviving a vector only converted a
    // clean warned supersede into a fire-time rejection that also aborts the rest of the chain.
    // ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("TG", CanonicalCommandType.TouchAndGo)]
    [InlineData("SG", CanonicalCommandType.StopAndGo)]
    [InlineData("LA", CanonicalCommandType.LowApproach)]
    [InlineData("COPT", CanonicalCommandType.ClearedForOption)]
    public void FreshVector_CancelsQueuedLandingOption(string verb, CanonicalCommandType type)
    {
        AircraftState ac = QueueThen(verb, "FH 270");
        Assert.False(StillQueued(ac, type), $"the fresh FH vector should have cancelled the queued {verb}");
    }

    // ---------------------------------------------------------------------------------------------------
    // The Ground bit. 7110.65 §5-8-2.a REQUIRES the initial heading be assigned before departure when a
    // departing aircraft is to be vectored off the runway ("FLY RUNWAY HEADING / TURN LEFT HEADING (degrees)").
    // If a takeoff clearance were Lateral, a controller complying with §5-8-2.a would delete their own
    // clearance. §3-7-2 taxi clearances and §5-6-2 vectors are disjoint clearance domains.
    // ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("CTO", CanonicalCommandType.ClearedForTakeoff)]
    [InlineData("LUAW", CanonicalCommandType.LineUpAndWait)]
    [InlineData("HS 28R", CanonicalCommandType.HoldShort)]
    [InlineData("PUSH", CanonicalCommandType.Pushback)]
    public void DepartureHeading_LeavesQueuedSurfaceClearanceAlone(string verb, CanonicalCommandType type)
    {
        AircraftState ac = QueueThen(verb, "FH 270");
        Assert.True(StillQueued(ac, type), $"a departure heading must not cancel the queued {verb} (7110.65 §5-8-2.a)");
    }

    [Fact]
    public void AltitudeAssignment_LeavesQueuedSurfaceClearanceAlone()
    {
        AircraftState ac = QueueThen("HS 28R", "CM 7000");
        Assert.True(StillQueued(ac, CanonicalCommandType.HoldShort), "an altitude assignment must not cancel a queued hold-short");
    }

    // ---------------------------------------------------------------------------------------------------
    // ...but a surface clearance still supersedes a queued surface clearance. This is the regression the
    // Ground bit could have introduced: a ground verb fires as Ground, and Ground & Ground is not None, so
    // the queued Ground value stays reachable by the only family that should reach it. It matters on the
    // reaction-delay path, where DeferForReaction re-dispatches with PreserveConditionals: true and the
    // clear-everything fast path for All is skipped, leaving the per-command QueuedDimension test decisive.
    // ---------------------------------------------------------------------------------------------------

    [Fact]
    public void FreshSurfaceClearance_ReachesAQueuedSurfaceClearance()
    {
        // Asserted on the classifier rather than end-to-end because a fresh HS/TAXI needs a real ground
        // layout, and a layout-dependent test silently skips when the fixture is absent — which would hide
        // exactly this regression. The end-to-end direction is covered by
        // DepartureHeading_LeavesQueuedSurfaceClearanceAlone above.
        ParsedCommand freshTaxi = CommandParser.Parse("TAXI 28R").Value!;
        ParsedCommand queuedHoldShort = CommandParser.Parse("HS 28R").Value!;
        ParsedCommand freshVector = CommandParser.Parse("FH 270").Value!;

        CommandDimension queued = CommandDescriber.GetQueuedCommandDimension(queuedHoldShort);
        Assert.Equal(CommandDimension.Ground, queued);

        // A surface clearance must still be able to displace a queued surface clearance. A ground verb fires
        // as Ground and the queued value is Ground, so the two overlap and the queued clearance stays
        // reachable. This matters on the reaction-delay path: DeferForReaction re-dispatches with
        // PreserveConditionals: true, which skips the clear-everything fast path and leaves this test decisive.
        Assert.NotEqual(CommandDimension.None, CommandDescriber.GetCommandDimension(freshTaxi) & queued);

        // ...while a vector cannot reach it at all. This is the whole point of the separate bit.
        Assert.Equal(CommandDimension.None, CommandDescriber.GetCommandDimension(freshVector) & queued);
    }

    // ---------------------------------------------------------------------------------------------------
    // RWY is a lateral re-plan, not a surface clearance. TryAssignRunway (GroundCommandHandler) carries no
    // ground guard: airborne it re-assigns the arrival runway and clears a pending approach clearance held
    // for a different runway, because the approach clearance names the runway it is issued for (7110.65
    // §3-10-5.c). That is lateral work (plus the Ground half, for the on-the-ground departure-runway
    // branch) and nothing more — a runway re-assignment must not cancel queued altitude or speed work.
    // TAXIAUTO was the same gap from the other side: until 2026-09-08 it was missing from IsGroundCommand, so
    // it fired as None and the fast path wiped the queue on its way to a rejection. It is in the predicate now,
    // and both cases below assert the taxi clearance behaviour it inherits from that membership.
    // ---------------------------------------------------------------------------------------------------

    [Fact]
    public void RunwayAssignment_LeavesQueuedSpeedAlone()
    {
        // Through the compound helper, which is the production path (ActionArms dispatches every controller
        // command through DispatchCompound) and asserts the dispatch succeeded — so the queued speed surviving
        // is the outcome of an APPLIED runway assignment, not of one that was harmlessly rejected.
        AircraftState ac = AirborneAtOakland();
        Dispatch("AT 5000 SPD 180", ac, preserveConditionals: false);
        Dispatch("RWY 28R", ac, preserveConditionals: false);

        Assert.Equal("28R", ac.Phases?.AssignedRunway?.Designator);
        Assert.True(StillQueued(ac, CanonicalCommandType.Speed), "a runway assignment must not cancel a queued speed");
    }

    [Fact]
    public void RunwayAssignment_CancelsQueuedLateralPlan()
    {
        // The other half: RWY does claim the lateral axis, so a queued pattern modifier goes. This pins the
        // Lateral bit rather than catching a regression — it passed before too, back when RWY read None and
        // ClearConflictingBlocks wiped the queue wholesale.
        AircraftState ac = AirborneAtOakland();
        Dispatch("AT 5000 EXT", ac, preserveConditionals: false);
        Dispatch("RWY 28R", ac, preserveConditionals: false);

        Assert.False(StillQueued(ac, CanonicalCommandType.ExtendPattern), "a runway assignment supersedes a queued lateral plan");
    }

    [Fact]
    public void FreshVector_CancelsQueuedRunwayAssignment()
    {
        // The production-visible half of the same bit: while it waits, a queued RWY holds the lateral axis, so
        // a fresh vector must take it out. It survived a vector before, because the block's aggregate
        // Dimensions came from GetCommandDimension and read None.
        AircraftState ac = QueueThen(AirborneAtOakland(), "RWY 28R", "FH 270");

        Assert.False(StillQueued(ac, CanonicalCommandType.AssignRunway), "the fresh FH vector should have cancelled the queued RWY");
    }

    [Fact]
    public void AltitudeAssignment_LeavesQueuedRunwayAssignmentAlone()
    {
        // ...and only the lateral axis: an altitude issued on the way to the trigger leaves it queued.
        AircraftState ac = QueueThen(AirborneAtOakland(), "RWY 28R", "CM 7000");

        Assert.True(StillQueued(ac, CanonicalCommandType.AssignRunway), "CM must not cancel a queued RWY — different axis");
    }

    [Theory]
    [InlineData("TAXIAUTO 28R")]
    [InlineData("TAXI 28R")]
    public void RejectedSurfaceClearance_LeavesQueueIntact(string text)
    {
        // A taxi clearance to an airborne aircraft must fail without side effects. No ground verb has a
        // phase-less arm in ApplyCommandCore (they all live in TryApplyTowerCommandCore), so the dry run's
        // ApplyCommand comes back NoDispatcherArm — which DryRunApplyCommand otherwise reads as "cannot
        // validate, assume valid". Dispatch then enqueues the block, ApplyBlock rejects it for real, and the
        // first-block failure path clears the WHOLE queue. The dry-run ground guard is what keeps the
        // rejection ahead of the clear. Asserted on DispatchCompound because that is where the dry run is;
        // CommandDispatcher.Dispatch routes ground verbs straight into it.
        AircraftState ac = Airborne();
        Dispatch("AT 5000 SPD 180", ac, preserveConditionals: false);

        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, $"parse failed for '{text}': {parsed.Reason}");
        CommandResult result = CommandDispatcher.DispatchCompound(parsed.Value!, ac, Ctx(false));

        Assert.False(result.Success, $"{text} must reject an airborne aircraft, got: {result.Message}");
        Assert.True(result.NoDispatcherArm, $"the rejection must carry the no-arm flag, got: {result.Message}");
        Assert.Contains("on the ground", result.Message);
        Assert.True(
            StillQueued(ac, CanonicalCommandType.Speed),
            $"a rejected '{text}' must not have destroyed the queue (rejection: {result.Message})"
        );
    }

    [Fact]
    public void FreshTaxiAuto_ReachesAQueuedSurfaceClearance()
    {
        // TAXIAUTO is a taxi clearance, so it must displace a queued surface clearance exactly as TAXI does
        // (see FreshSurfaceClearance_ReachesAQueuedSurfaceClearance for why this is asserted on the
        // classifier rather than end-to-end).
        ParsedCommand freshTaxiAuto = CommandParser.Parse("TAXIAUTO 28R").Value!;
        ParsedCommand queuedHoldShort = CommandParser.Parse("HS 28R").Value!;

        Assert.NotEqual(
            CommandDimension.None,
            CommandDescriber.GetCommandDimension(freshTaxiAuto) & CommandDescriber.GetQueuedCommandDimension(queuedHoldShort)
        );
    }

    // ---------------------------------------------------------------------------------------------------
    // CrossFix declared the wrong axis. 7110.65 §4-2-5.b NOTE 1: "If altitude to 'maintain' is changed or
    // restated ... previously issued altitude restrictions are canceled." Queued CFIX read Lateral (via
    // ClassifyCommand -> Navigation) while it fires as Vertical [| Speed], so a restated altitude did NOT
    // cancel it — the case §4-2-5.b actually governs. The vector direction happened to behave correctly
    // even then, because the block's aggregate Dimensions (Vertical, from GetCommandDimension) never
    // overlapped an incoming Lateral and the per-command test was never reached; it is pinned here so the
    // two sides cannot drift apart again. DispatchCrossFix never truncates or replaces the route.
    // ---------------------------------------------------------------------------------------------------

    [Fact]
    public void Vector_LeavesQueuedCrossingRestrictionAlone()
    {
        AircraftState ac = QueueThen("CFIX SUNOL 8000", "FH 270");
        Assert.True(StillQueued(ac, CanonicalCommandType.CrossFix), "a vector must not cancel a queued crossing restriction");
    }

    [Fact]
    public void AltitudeAssignment_CancelsQueuedCrossingRestriction()
    {
        AircraftState ac = QueueThen("CFIX SUNOL 8000", "DM 5000");
        Assert.False(StillQueued(ac, CanonicalCommandType.CrossFix), "a restated altitude cancels the crossing restriction (§4-2-5.b NOTE 1)");
    }

    // ---------------------------------------------------------------------------------------------------
    // The two verbs whose dimension depends on which optional argument was given, so no table value can
    // describe them and they stay as code in GetQueuedCommandDimension.
    // ---------------------------------------------------------------------------------------------------

    [Fact]
    public void BareExpedite_OccupiesNoAxis_ButExpediteWithAltitudeIsVertical()
    {
        ParseResult<ParsedCommand> bare = CommandParser.Parse("EXP");
        ParseResult<ParsedCommand> withAltitude = CommandParser.Parse("EXP 5000");
        Assert.NotNull(bare.Value);
        Assert.NotNull(withAltitude.Value);

        Assert.Equal(CommandDimension.None, CommandDescriber.GetQueuedCommandDimension(bare.Value!));
        Assert.Equal(CommandDimension.Vertical, CommandDescriber.GetQueuedCommandDimension(withAltitude.Value!));
    }

    // ---------------------------------------------------------------------------------------------------
    // Structural invariant: a command cannot occupy an axis while it waits that it does not seize when it
    // fires. This is what catches a misdeclared table row — the compiler only forces a value to exist, not
    // for it to be right. (ForceSpeedFinal is in the list because SPEEDF parses to SpeedCommand(Force: true)
    // and a table row of None there would silently have dropped its Speed axis.)
    // ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("FH 270")]
    [InlineData("CM 7000")]
    [InlineData("SPD 210")]
    [InlineData("SPEEDF 180")]
    [InlineData("EXT")]
    [InlineData("TD")]
    [InlineData("L360")]
    [InlineData("TG")]
    [InlineData("CTO")]
    [InlineData("LUAW")]
    [InlineData("HS 28R")]
    [InlineData("PUSH")]
    [InlineData("TAXI 28R")]
    [InlineData("TAXIAUTO 28R")]
    [InlineData("RWY 28R")]
    [InlineData("CFIX SUNOL 8000")]
    [InlineData("EXP 5000")]
    [InlineData("HPPL")]
    [InlineData("ELD")]
    public void QueuedDimension_IsNeverBroaderThanFiredDimension(string text)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(text);
        Assert.NotNull(parsed.Value);
        Assert.IsNotType<UnsupportedCommand>(parsed.Value);

        CommandDimension queued = CommandDescriber.GetQueuedCommandDimension(parsed.Value!);
        CommandDimension fired = CommandDescriber.GetCommandDimension(parsed.Value!);

        Assert.Equal(CommandDimension.None, queued & ~fired);
    }

    /// <summary>
    /// Every registry entry declares a queued dimension the compiler cannot check the shape of: a value
    /// outside the defined flags would silently never match an incoming command.
    /// </summary>
    [Fact]
    public void EveryRegistryEntry_DeclaresAKnownDimension()
    {
        const CommandDimension Known = CommandDimension.All;
        var bad = CommandRegistry.All.Values.Where(d => (d.QueuedDimension & ~Known) != CommandDimension.None).ToList();

        Assert.Empty(bad);
    }

    /// <summary>
    /// The fired column gets the same shape check as the queued one: a value outside the defined flags would claim
    /// no axis and supersede nothing, silently.
    /// </summary>
    [Fact]
    public void EveryRegistryEntry_DeclaresAKnownFiredDimension()
    {
        const CommandDimension Known = CommandDimension.All;
        var bad = CommandRegistry.All.Values.Where(d => (d.FiredDimension & ~Known) != CommandDimension.None).ToList();

        Assert.Empty(bad);
    }

    /// <summary>
    /// The declared-column form of the invariant: occupying an axis while queued that the verb never seizes when it
    /// fires would let it be superseded on an axis it does not own.
    /// </summary>
    [Fact]
    public void EveryRegistryEntry_QueuedDimensionIsNeverBroaderThanFired()
    {
        var violators = CommandRegistry
            .All.Values.Where(d => (d.QueuedDimension & ~d.FiredDimension) != CommandDimension.None)
            .Select(d => $"{d.Type} (queued {d.QueuedDimension}, fired {d.FiredDimension})")
            .ToList();

        Assert.True(
            violators.Count == 0,
            "queued dimension broader than fired — the verb occupies an axis while it waits that it never seizes: " + string.Join(", ", violators)
        );
    }

    // ---------------------------------------------------------------------------------------------------
    // The registry-wide form of the same invariant. The curated theory above pins the verbs a reader needs
    // to see; this sweep catches the ones nobody listed. A verb in no family predicate and no ClassifyCommand
    // arm fires as None while its registry row declares a real queued axis — "occupies the surface plan while
    // it waits, seizes nothing when it fires" — and that None claims no axis in ClearConflictingBlocks, so
    // the fired command supersedes nothing, not even the queued work on the axis it really takes.
    // ---------------------------------------------------------------------------------------------------

    [Fact]
    public void EveryCommandType_QueuedDimensionIsNeverBroaderThanFired()
    {
        var violators = new List<string>();
        var unconstructible = new List<string>();

        foreach (Type type in ParsedCommandDummies.ConcreteTypes())
        {
            ParsedCommand? dummy = ParsedCommandDummies.Create(type);
            if (dummy is UnsupportedCommand)
            {
                continue;
            }

            // A type no dummy can be built for is not a pass: it would leave its row unchecked and defeat the
            // guardrail silently. Fail on it too, the way CommandDescriberCompletenessTests does.
            if (dummy is null)
            {
                unconstructible.Add(type.Name);
                continue;
            }

            CommandDimension queued = CommandDescriber.GetQueuedCommandDimension(dummy);
            CommandDimension fired = CommandDescriber.GetCommandDimension(dummy);
            if ((queued & ~fired) != CommandDimension.None)
            {
                violators.Add($"{type.Name} (queued {queued}, fired {fired})");
            }
        }

        Assert.True(
            violators.Count == 0,
            "queued dimension broader than fired — the verb occupies an axis while it waits that it never seizes: " + string.Join(", ", violators)
        );
        Assert.True(
            unconstructible.Count == 0,
            "ParsedCommandDummies.Create cannot build (extend MakeDummyArg): " + string.Join(", ", unconstructible)
        );
    }

    // ---------------------------------------------------------------------------------------------------
    // What each family seizes when it fires. A surface clearance takes the surface plan and nothing else:
    // 7110.65 §3-7-2 taxi clearances, the departure clearance's altitude (§4-3-2.e) and its initial heading
    // (§5-8-2.a) are disjoint instruments, so a taxi never amends airborne work. The exit verbs are taxi
    // instructions too (§3-10-9.a/.b) — they sit in the tower family only because the tower issues them.
    // ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("TAXI 28R")]
    [InlineData("PUSH")]
    [InlineData("HS 28R")]
    [InlineData("CROSS 28R")]
    [InlineData("EL D")]
    [InlineData("ATXI 28R")]
    public void SurfaceClearance_SeizesTheGroundAxisOnly(string text)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(text);
        Assert.True(parsed.IsSuccess, $"parse failed for '{text}': {parsed.Reason}");
        Assert.Equal(CommandDimension.Ground, CommandDescriber.GetCommandDimension(parsed.Value!));
    }

    // ...while a landing clearance owns every axis from the moment it fires: LAND commits the helicopter to a
    // spot (7110.65 §3-11-6.a) — a lateral plan, a descent and a speed schedule in one clearance.
    [Theory]
    [InlineData("LAND @H1")]
    public void LandingClearance_SeizesEveryAxis(string text)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(text);
        Assert.True(parsed.IsSuccess, $"parse failed for '{text}': {parsed.Reason}");
        Assert.Equal(CommandDimension.All, CommandDescriber.GetCommandDimension(parsed.Value!));
    }

    // ---------------------------------------------------------------------------------------------------
    // The takeoff family fires the axes it assigns and no others. A takeoff clearance is a runway
    // authorization (7110.65 §3-9-10.a), not the route/altitude amendment of §4-2-5, so the axes it does not
    // name survive it — §5-8-2.a REQUIRES the initial heading be assigned BEFORE departure, and a CTO that
    // claimed Lateral would delete the very "AT 2000 TL 270" the controller pre-armed. §5-7-1.d names the
    // clearances that cancel a previously assigned speed — approach, and climb via/descend via. A takeoff
    // clearance is not among them, so the assigned speed stands. LUAW only positions (§3-9-4.a) and CTOC
    // only cancels the clearance (§3-9-11). What a clearance DOES name it takes, per AIM 4-4-10.g (last
    // clearance wins, per axis).
    // ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("CTO", CommandDimension.Ground)]
    [InlineData("CTO CWT", CommandDimension.Ground)]
    [InlineData("LUAW", CommandDimension.Ground)]
    [InlineData("CTOC", CommandDimension.Ground)]
    [InlineData("GO", CommandDimension.Ground)]
    [InlineData("CTO LT270", CommandDimension.Ground | CommandDimension.Lateral)]
    [InlineData("CTO RH", CommandDimension.Ground | CommandDimension.Lateral)]
    [InlineData("CTO 270 050", CommandDimension.Ground | CommandDimension.Lateral | CommandDimension.Vertical)]
    // MLT is a ClosedTrafficDeparture and MLC/MRC are PatternExitDepartures — the two shapes
    // DepartureClearanceHandler.IsCircuitDeparture pairs. Each drops the pending InitialClimbPhase and
    // appends a circuit flown at the pattern altitude (AIM 4-3-3), so each is vertical as well as lateral
    // even with no altitude token.
    [InlineData("CTO MLT", CommandDimension.Ground | CommandDimension.Lateral | CommandDimension.Vertical)]
    [InlineData("CTO MLC", CommandDimension.Ground | CommandDimension.Lateral | CommandDimension.Vertical)]
    [InlineData("CTO MRC", CommandDimension.Ground | CommandDimension.Lateral | CommandDimension.Vertical)]
    // A bare CTOPP parses to PresentPositionHoverDeparture — a hover height (25 ft AGL) and no track at all,
    // so it is the vertical half without the lateral one.
    [InlineData("CTOPP", CommandDimension.Ground | CommandDimension.Vertical)]
    // ...while "CTOPP 270" parses to FlyHeadingDeparture with AssignedAltitude null (ParseCtoppArg only fills
    // the altitude from a trailing token, which this form has none of), so it is lateral and NOT vertical.
    [InlineData("CTOPP 270", CommandDimension.Ground | CommandDimension.Lateral)]
    public void TakeoffFamily_FiresTheAxesItAssigns(string text, CommandDimension expected)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(text);
        Assert.True(parsed.IsSuccess, $"parse failed for '{text}': {parsed.Reason}");
        Assert.Equal(expected, CommandDescriber.GetCommandDimension(parsed.Value!));
    }

    [Fact]
    public void TakeoffClearance_WithAltitudeAndNoDeparture_TakesTheVerticalAxisOnly()
    {
        // The vertical-without-lateral shape of a CTO, asserted on a constructed command because no typed
        // form produces it: ParseCtoArg reads a lone number as a HEADING (1-360) and COMMANDS.md lists the
        // altitude only as the token AFTER a departure modifier, so "CTO 2000" does not parse at all. The
        // shape still reaches GetCommandDimension from a restored snapshot (DepartureInstruction.FromSnapshot
        // yields DefaultDeparture for anything it cannot read), and the axis rule has to hold for it.
        var cto = new ClearedForTakeoffCommand(new DefaultDeparture(), 2000);

        Assert.Equal(CommandDimension.Ground | CommandDimension.Vertical, CommandDescriber.GetCommandDimension(cto));
    }

    [Fact]
    public void TakeoffClearancePresentPosition_WithDefaultDeparture_TakesTheGroundAxisOnly()
    {
        // The CTOPP counterpart, also constructed: ParseCtoppArg never yields a DefaultDeparture (a bare
        // CTOPP is a PresentPositionHoverDeparture), but a restored snapshot can, and the hover's vertical
        // bit must not leak onto a CTOPP that assigns no altitude and no track.
        var ctopp = new ClearedTakeoffPresentCommand(new DefaultDeparture());

        Assert.Equal(CommandDimension.Ground, CommandDescriber.GetCommandDimension(ctopp));
    }

    // ...the re-plan that takes the lateral axis alone. FOLLOW installs VfrFollowPhase: a lateral plan that
    // accepts altitude and speed adjustments without being cancelled by them (VfrFollowPhase.CanAcceptCommand),
    // so it must not claim those axes on the way in either. APT/DEST takes no axis at all: a destination change
    // moves the clearance limit (AIM 4-4-3.a, 7110.65 §4-3-2.b), a flight-plan edit rather than a lateral
    // instruction, so it seizes nothing when it fires and occupies nothing while it waits.
    [Fact]
    public void LateralReplan_SeizesTheLateralAxisOnly()
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse("FOLLOW");
        Assert.True(parsed.IsSuccess, $"parse failed for 'FOLLOW': {parsed.Reason}");
        Assert.Equal(CommandDimension.Lateral, CommandDescriber.GetCommandDimension(parsed.Value!));
    }

    [Fact]
    public void DestinationChange_SeizesNoAxis()
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse("APT KSFO");
        Assert.True(parsed.IsSuccess, $"parse failed for 'APT KSFO': {parsed.Reason}");
        Assert.Equal(CommandDimension.None, CommandDescriber.GetCommandDimension(parsed.Value!));
    }

    // ---------------------------------------------------------------------------------------------------
    // End-to-end on the real OAK layout. With a ground phase active, DispatchWithPhase hands a surface
    // clearance to TryApplyTowerCommand, and the queue clear on that path runs for a compound of more than
    // one block or for a fresh TAXI / TAXIAUTO / PUSH / PUSHM (IsFreshGroundMovementClearance), on the union
    // GetCompoundDimensions reports. A chained ground compound is where the fired dimension bites, and where
    // the union of two ground verbs used to add up to All and take the clear-everything fast path through
    // queued airborne work.
    // ---------------------------------------------------------------------------------------------------

    /// <summary>The chained surface clearance under test: two ground verbs, so the dispatcher reaches the queue.</summary>
    private const string TaxiChain = "TAXI D; CROSS 28L EXP";

    private static AirportGroundLayout? OaklandLayout() => new TestAirportGroundData().GetLayout("OAK");

    /// <summary>A jet parked at OAK NEW7 in <see cref="AtParkingPhase"/> — the state a TAXI is issued from.</summary>
    private static AircraftState ParkedAtNew7(AirportGroundLayout layout)
    {
        GroundNode? parking = layout.Nodes.Values.FirstOrDefault(n =>
            (n.Type == GroundNodeType.Parking || n.Type == GroundNodeType.Spot) && string.Equals(n.Name, "NEW7", StringComparison.OrdinalIgnoreCase)
        );
        Assert.NotNull(parking);

        var ac = new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = "B738",
            Position = parking.Position,
            TrueHeading = new TrueHeading(280),
            Altitude = 6,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK" },
            Phases = new PhaseList(),
        };
        ac.Phases.Add(new AtParkingPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return ac;
    }

    private static void DispatchOnGround(string text, AircraftState ac, AirportGroundLayout layout, bool preserveConditionals)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, $"parse failed for '{text}': {parsed.Reason}");
        DispatchContext ctx = TestDispatch.Context(
            Random.Shared,
            validateDctFixes: false,
            groundLayout: layout,
            preserveConditionals: preserveConditionals
        );
        CommandResult result = CommandDispatcher.DispatchCompound(parsed.Value!, ac, ctx);
        Assert.True(result.Success, $"dispatch failed for '{text}': {result.Message}");
    }

    [Fact]
    public void ChainedTaxiClearance_LeavesQueuedAirborneBlockAlone()
    {
        AirportGroundLayout? layout = OaklandLayout();
        if (layout is null)
        {
            return;
        }

        AircraftState ac = ParkedAtNew7(layout);
        DispatchOnGround("AT 5000 SPD 180", ac, layout, preserveConditionals: false);
        DispatchOnGround(TaxiChain, ac, layout, preserveConditionals: false);

        Assert.True(StillQueued(ac, CanonicalCommandType.Speed), "a taxi clearance must not cancel queued airborne work (§3-7-2)");
        Assert.DoesNotContain(ac.PendingWarnings, w => w.Contains("queue cleared by", StringComparison.Ordinal));
    }

    [Fact]
    public void ChainedTaxiClearance_LeavesUntriggeredAirborneBlockAlone_OnReactionDelayPath()
    {
        AirportGroundLayout? layout = OaklandLayout();
        if (layout is null)
        {
            return;
        }

        AircraftState ac = ParkedAtNew7(layout);
        DispatchOnGround("AT 5000 SPD 180; CM 7000", ac, layout, preserveConditionals: false);

        // The chained second block carries no trigger of its own, so the reaction-delay path below cannot
        // spare it as a pending conditional: SimulationEngine.DeferForReaction re-dispatches with
        // PreserveConditionals: true, which skips the clear-everything fast path and leaves the per-command
        // dimension test decisive for this block.
        CommandBlock? climb = ac.Queue.Blocks.FirstOrDefault(b =>
            (b.ParsedCommands ?? []).Any(c =>
                c is not UnsupportedCommand && CommandDescriber.ToCanonicalType(c) == CanonicalCommandType.ClimbMaintain
            )
        );
        Assert.NotNull(climb);
        Assert.Null(climb.Trigger);

        DispatchOnGround(TaxiChain, ac, layout, preserveConditionals: true);

        Assert.True(StillQueued(ac, CanonicalCommandType.ClimbMaintain), "a taxi clearance must not cancel a queued altitude (§3-7-2 vs §4-3-2.e)");
    }

    [Fact]
    public void ChainedTaxiClearance_StillDisplacesQueuedSurfaceClearance()
    {
        // The half the narrowing must not break: a taxi clearance still supersedes queued surface work.
        // This passes on both sides of the change — before, the All/None fast path wiped the whole queue;
        // after, the incoming Ground overlaps the queued hold-short's Ground and the per-block test drops it.
        AirportGroundLayout? layout = OaklandLayout();
        if (layout is null)
        {
            return;
        }

        AircraftState ac = ParkedAtNew7(layout);
        DispatchOnGround("AT 5000 HS 28L", ac, layout, preserveConditionals: false);
        DispatchOnGround(TaxiChain, ac, layout, preserveConditionals: false);

        Assert.False(StillQueued(ac, CanonicalCommandType.HoldShort), "a fresh taxi clearance supersedes a queued hold-short");
    }

    [Fact]
    public void ChainedTaxiClearance_KeepsTheQueuedAirborneBlockAheadOfTheUntriggeredChainMate()
    {
        // Same ordering contract on the surface side: the queued climb predates the taxi compound, so it goes
        // back ahead of the compound's untriggered SQ. It is a transmission of its own, so the SQ would not hold it
        // either way; the order keeps the queue in the order the transmissions were given.
        AirportGroundLayout? layout = OaklandLayout();
        if (layout is null)
        {
            return;
        }

        AircraftState ac = ParkedAtNew7(layout);
        DispatchOnGround("AT 5000 CM 7000", ac, layout, preserveConditionals: false);
        DispatchOnGround("TAXI D; SQ 1234", ac, layout, preserveConditionals: false);

        int climbIdx = QueuedBlockIndex(ac, CanonicalCommandType.ClimbMaintain);
        int squawkIdx = QueuedBlockIndex(ac, CanonicalCommandType.Squawk);
        Assert.True(climbIdx >= 0, "the queued climb must survive the taxi clearance");
        Assert.True(squawkIdx >= 0, "the compound's squawk must still be queued");
        Assert.True(climbIdx < squawkIdx, $"the surviving climb must sit ahead of the compound's squawk (climb {climbIdx}, squawk {squawkIdx})");
    }

    // ---------------------------------------------------------------------------------------------------
    // The same shape for the takeoff clearance, which is where the fired dimension was wrong: a departure
    // holding short with "AT 2000 TL 270" pre-armed (7110.65 §5-8-2.a REQUIRES the initial heading be
    // assigned BEFORE departure) lost that turn the moment the clearance was chained with anything else —
    // CTO fired All, so the compound's union tripped the clear-everything fast path in
    // ClearConflictingBlocks. A LONE CTO never reaches the clear at all:
    // DispatchWithPhase hands it to the tower path and DispatchCompoundCore returns that result directly,
    // so the repro needs a second block.
    // ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// An IFR B738 holding short of OAK 28R — the state a takeoff clearance is issued from — filed on
    /// <paramref name="route"/> (empty for none). IFR because the SID-cap case below needs it (StoreSidInitialAltitude clears the
    /// cap for a VFR departure); the two dimension cases are indifferent to the flight rules.
    /// </summary>
    private static AircraftState HoldingShortOf28RAtOakland(string route)
    {
        var ac = new AircraftState
        {
            Callsign = "TEST2",
            AircraftType = "B738",
            Position = new LatLon(37.728, -122.218),
            TrueHeading = new TrueHeading(280),
            Altitude = 6,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "OAK",
                Destination = "KLAX",
                Route = route,
                FlightRules = "IFR",
            },
            Phases = new PhaseList { AssignedRunway = Yaat.Sim.Data.NavigationDatabase.Instance.GetRunway("OAK", "28R") },
        };
        ac.Phases.Add(
            new HoldingShortPhase(
                new HoldShortPoint
                {
                    NodeId = 10,
                    Reason = HoldShortReason.DestinationRunway,
                    TargetName = "28R",
                },
                HoldShortArrival.HeldShort
            )
        );
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return ac;
    }

    [Fact]
    public void ChainedTakeoffClearance_LeavesQueuedDepartureTurnAlone()
    {
        AircraftState ac = HoldingShortOf28RAtOakland(route: "");
        Dispatch("AT 2000 TL 270", ac, preserveConditionals: false);
        Assert.True(StillQueued(ac, CanonicalCommandType.TurnLeft), "setup: the departure turn should be queued behind its AT trigger");

        Dispatch("CTO; SQ 1234", ac, preserveConditionals: false);

        Assert.True(
            StillQueued(ac, CanonicalCommandType.TurnLeft),
            "a bare takeoff clearance assigns no heading, so the pre-armed departure turn must survive it (§3-9-10.a vs §5-8-2.a)"
        );
        Assert.DoesNotContain(ac.PendingWarnings, w => w.Contains("queue cleared by", StringComparison.Ordinal));
    }

    [Fact]
    public void ChainedTakeoffClearance_WithItsOwnTurn_SupersedesOnlyTheLateralAxis()
    {
        // The other half: a CTO that DOES name a heading is the later clearance on the lateral axis (AIM
        // 4-4-10.g), so the queued turn goes — while a queued speed stays: §5-7-1.d names the clearances
        // that cancel a previously assigned speed (approach, and climb via/descend via) and a takeoff
        // clearance is not among them.
        AircraftState ac = HoldingShortOf28RAtOakland(route: "");
        Dispatch("AT 2000 TL 270", ac, preserveConditionals: false);
        Dispatch("AT 2000 SPD 210", ac, preserveConditionals: false);

        Dispatch("CTO LT270; SQ 1234", ac, preserveConditionals: false);

        Assert.False(StillQueued(ac, CanonicalCommandType.TurnLeft), "CTO LT270 assigns the departure heading itself, so the queued turn goes");
        Assert.True(
            StillQueued(ac, CanonicalCommandType.Speed),
            "...but a takeoff clearance is not one of the clearances §5-7-1.d lists as cancelling an assigned speed"
        );
    }

    // ---------------------------------------------------------------------------------------------------
    // What the surviving block is FOR. An IFR departure cleared with a bare CTO climbs to its SID transition's
    // TDLS initial altitude — InitialClimbPhase.ResolveTargetAltitude step 1b, reading the maintain
    // StoreSidInitialAltitude resolved from the TDLS config when the clearance fired (OAK's NIMI6 carries
    // 3,000 ft). The pre-armed "AT 1000 CM 5000" survives the chained clearance, fires during the climb,
    // and step 0 — the controller-assigned altitude — outranks the cap, so the aircraft climbs through it
    // to 5,000. While the clearance fired All this block was wiped and the departure levelled at the cap.
    //
    // The clearance is chained with a CONDITIONAL second block here, not the "CTO; SQ 1234" of the cases
    // above. A preserved block is re-appended behind the compound's own blocks
    // (DispatchCompoundCore: EnqueueBlocks, then Queue.Blocks.AddRange(preserved)), and while a phase is
    // active FlightPhysics.ApplyReadyConditionalBlocks stops at the first unapplied UNTRIGGERED block — so
    // an untriggered chain-mate ahead of the survivor keeps it from being examined for the whole departure
    // climb, and its 1,000 ft trigger is long past by the time the phase ends. A triggered chain-mate is
    // skipped over by that scan, which is what lets the survivor fire on its own trigger.
    // ---------------------------------------------------------------------------------------------------

    /// <summary>The filed route of the SID-cap cases: OAK's NIMI6, whose TDLS transition default is a 3000FT initial altitude.</summary>
    private const string Nimi6Route = "NIMI6";

    /// <summary>NIMI6's TDLS initial altitude, the maintain a bare CTO stores.</summary>
    private const int Nimi6InitialAltitudeFt = 3000;

    private static void DispatchWithArtccConfig(string text, AircraftState ac, ArtccConfigRoot artccConfig)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, $"parse failed for '{text}': {parsed.Reason}");
        DispatchContext ctx = TestDispatch.Context(Random.Shared, validateDctFixes: false, artccConfig: artccConfig);
        CommandResult result = CommandDispatcher.DispatchCompound(parsed.Value!, ac, ctx);
        Assert.True(result.Success, $"dispatch failed for '{text}': {result.Message}");
    }

    /// <summary>The index of the first not-yet-applied block holding a command of <paramref name="type"/>, or -1.</summary>
    private static int QueuedBlockIndex(AircraftState ac, CanonicalCommandType type) =>
        ac.Queue.Blocks.FindIndex(b =>
            !b.IsApplied && (b.ParsedCommands ?? []).Any(c => c is not UnsupportedCommand && CommandDescriber.ToCanonicalType(c) == type)
        );

    /// <summary>
    /// Flies the departure the takeoff clearance installed: airborne past the DER, into
    /// <see cref="InitialClimbPhase"/> — the roll itself needs a ground layout this class does not load, so
    /// the lineup and takeoff phases are skipped the way KaseLindz1DepartureE2ETests skips them — and then
    /// <paramref name="seconds"/> ticks of phase + physics. The climb starts on the SID transition's TDLS maintain.
    /// </summary>
    private static void FlyTheDepartureClimb(AircraftState ac, int seconds, Action? afterTick)
    {
        RunwayInfo runway = ac.Phases!.AssignedRunway!;
        ac.IsOnGround = false;
        ac.Position = GeoMath.ProjectPoint(new LatLon(runway.EndLatitude, runway.EndLongitude), runway.TrueHeading, 0.3);
        ac.TrueHeading = runway.TrueHeading;
        ac.Altitude = runway.ElevationFt + 450;
        ac.IndicatedAirspeed = 210;

        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategorization.Categorize(ac.AircraftType),
            DeltaSeconds = 1.0,
            Runway = runway,
            FieldElevation = runway.ElevationFt,
            Logger = NullLogger.Instance,
        };
        ac.Phases.SkipTo<InitialClimbPhase>(ctx);
        Assert.Equal(Nimi6InitialAltitudeFt, ac.Targets.TargetAltitude);

        for (int t = 0; t < seconds; t++)
        {
            PhaseRunner.Tick(ac, ctx);
            FlightPhysics.Update(ac, 1.0);
            afterTick?.Invoke();
        }
    }

    [Fact]
    public void ChainedTakeoffClearance_LetsTheSurvivingClimbFireAheadOfTheUntriggeredChainMate()
    {
        // The survivor predates the compound, so it goes back AHEAD of the compound's own untriggered SQ. It
        // is a transmission of its own: the SQ waiting for the departure phases to end does not hold it in either
        // order (ConditionalAfterChainedTakeoff_FiresDuringClimbOut queues it behind), so its 1,000 ft trigger
        // fires during the departure climb rather than leaving the controller's altitude stranded in the queue.
        ArtccConfigRoot? artccConfig = TestArtccConfig.LoadZoa();
        if (artccConfig is null)
        {
            return;
        }

        AircraftState ac = HoldingShortOf28RAtOakland(Nimi6Route);
        DispatchWithArtccConfig("AT 1000 CM 5000", ac, artccConfig);
        DispatchWithArtccConfig("CTO; SQ 1234", ac, artccConfig);

        int climbIdx = QueuedBlockIndex(ac, CanonicalCommandType.ClimbMaintain);
        int squawkIdx = QueuedBlockIndex(ac, CanonicalCommandType.Squawk);
        Assert.True(climbIdx >= 0, "the queued climb must survive the takeoff clearance");
        Assert.True(squawkIdx >= 0, "the compound's squawk must be queued behind the phase");
        Assert.True(climbIdx < squawkIdx, $"the surviving climb must sit ahead of the compound's squawk (climb {climbIdx}, squawk {squawkIdx})");

        FlyTheDepartureClimb(ac, seconds: 240, afterTick: null);

        Assert.False(StillQueued(ac, CanonicalCommandType.ClimbMaintain), "the surviving climb must fire at its 1,000 ft trigger");
        Assert.True(
            ac.Altitude > 4900 && ac.Altitude < 5100,
            $"...and be flown: the aircraft should level at the commanded 5,000, but is at {ac.Altitude:F0}"
        );
        Assert.False(StillQueued(ac, CanonicalCommandType.Squawk), "and the squawk applies once the departure phase releases the queue");
    }

    [Fact]
    public void QueuedClimbSurvivingTheTakeoffClearance_OutranksThePublishedSidCap()
    {
        ArtccConfigRoot? artccConfig = TestArtccConfig.LoadZoa();
        if (artccConfig is null)
        {
            return;
        }

        AircraftState ac = HoldingShortOf28RAtOakland(Nimi6Route);
        DispatchWithArtccConfig("AT 1000 CM 5000", ac, artccConfig);
        DispatchWithArtccConfig("CTO; AT 5000 SPD 250", ac, artccConfig);

        Assert.Equal(Nimi6InitialAltitudeFt, ac.Procedure.SidInitialAltitudeFt);
        Assert.True(StillQueued(ac, CanonicalCommandType.ClimbMaintain), "setup: the queued climb must survive the takeoff clearance");

        FlyTheDepartureClimb(ac, seconds: 240, afterTick: null);

        Assert.False(StillQueued(ac, CanonicalCommandType.ClimbMaintain), "the queued climb should have fired passing 1,000 ft");
        Assert.Equal(5000, ac.Targets.AssignedAltitude);
        Assert.True(
            ac.Altitude > 4900 && ac.Altitude < 5100,
            $"the commanded 5,000 outranks the {Nimi6InitialAltitudeFt} ft TDLS maintain, but the aircraft is at {ac.Altitude:F0}"
        );
    }

    // ---------------------------------------------------------------------------------------------------
    // The lateral half of the same contract, on the reaction-delay path: DeferForReaction re-dispatches with
    // PreserveConditionals: true, which skips the clear-everything fast path, so the per-command test decides.
    // A destination change is a route amendment and takes the lateral axis; a queued altitude is on another
    // axis and must survive it.
    //
    // A pin, not a regression catcher: this case is green on both sides of APT's None → Lateral change
    // (verified by reverting the arm). An incoming None supersedes nothing on any path, so the queued
    // altitude survived for the wrong reason before. It is here so the right reason is asserted.
    // ---------------------------------------------------------------------------------------------------

    [Fact]
    public void LateralReplan_LeavesUntriggeredAltitudeAlone_OnReactionDelayPath()
    {
        AircraftState ac = Airborne();
        Dispatch("AT 5000 SPD 180; CM 7000", ac, preserveConditionals: false);
        Dispatch("APT KSFO", ac, preserveConditionals: true);

        Assert.True(StillQueued(ac, CanonicalCommandType.ClimbMaintain), "a destination change must not cancel a queued altitude — different axis");
    }

    // ---------------------------------------------------------------------------------------------------
    // Restore. CommandBlock.Dimensions IS serialized, so a queue restored from a rewind, a session restore or
    // a bug bundle carries whatever the writing build computed — a surface block written before this change
    // comes back claiming All, and would wipe airborne work the first time a fresh command tested against it.
    // RehydrateRestoredBlock re-derives the aggregate from the reparsed commands, so the live table wins.
    // ---------------------------------------------------------------------------------------------------

    [Fact]
    public void RestoredSurfaceBlock_TakesItsDimensionsFromTheLiveTable()
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse("HS 28L");
        Assert.True(parsed.IsSuccess, $"parse failed for 'HS 28L': {parsed.Reason}");

        // The snapshot an older build would have written: this block's own source text, and All for the
        // aggregate because every ground verb fired All then.
        var dto = new CommandBlockDto
        {
            Commands = [new TrackedCommandDto { Type = (int)CommandDescriber.ClassifyCommand(parsed.Value!), IsComplete = false }],
            IsApplied = false,
            TriggerMet = false,
            TriggerClosestApproach = double.MaxValue,
            TriggerMissed = false,
            IsWaitBlock = false,
            WaitRemainingSeconds = 0,
            WaitRemainingDistanceNm = 0,
            Description = CommandDescriber.DescribeCommand(parsed.Value!),
            NaturalDescription = CommandDescriber.DescribeNatural(parsed.Value!),
            SourceCommandText = "HS 28L",
            Dimensions = (int)CommandDimension.All,
        };

        var block = CommandBlock.FromSnapshot(dto);
        Assert.Equal(CommandDimension.All, block.Dimensions);

        Assert.True(
            CommandDispatcher.RehydrateRestoredBlock(block, Airborne(), Ctx(preserveConditionals: true)),
            "the block must rehydrate from its source text"
        );
        Assert.Equal(CommandDimension.Ground, block.Dimensions);
    }

    /// <summary>
    /// A leading APT is peeled off the front of its own block and applied before the rest of the block is
    /// dispatched, so the remainder holds fewer commands than the source text it carries. The matcher has to
    /// recognise the block in the tail of the re-parsed candidate; matching the candidate whole finds nothing
    /// and the restore drops the instruction with "queued command lost after restore".
    /// </summary>
    [Fact]
    public void RestoredPeeledRemainder_MatchesTheTailOfItsSourceText()
    {
        AircraftState ac = AirborneAtOakland();
        Dispatch("APT OAK, ELB 28L 4", ac, preserveConditionals: false);

        CommandBlock queued = ac.Queue.Blocks[^1];
        Assert.Equal("APT OAK, ELB 28L 4", queued.SourceCommandText);
        Assert.Single(queued.Commands);
        Assert.Equal(CommandDescriber.DescribeCommand(queued.ParsedCommands![0]), queued.Description);

        // What a snapshot restore leaves: the durable fields, with ParsedCommands and ApplyAction gone.
        var restored = CommandBlock.FromSnapshot(queued.ToSnapshot());
        Assert.Null(restored.ParsedCommands);

        Assert.True(
            CommandDispatcher.RehydrateRestoredBlock(restored, ac, Ctx(preserveConditionals: true)),
            "the peeled remainder must rehydrate from the tail of its source text"
        );
        Assert.Single(restored.ParsedCommands!);
        Assert.IsType<EnterLeftBaseCommand>(restored.ParsedCommands![0]);
        Assert.NotNull(restored.ApplyAction);
    }

    // ---------------------------------------------------------------------------------------------------
    // The dry-run clone must model the WHOLE partition. ClearConflictingBlocks removes every pending block
    // and returns the survivors for the caller to re-append (DispatchCompoundCore does that after
    // EnqueueBlocks); the clone only ever did the removing, so the survivors vanished and a handler that
    // reads the queue to accept — TryArmPendingEntryModifier, scanning for the pattern entry EXT exists to
    // modify — rejected on the clone what the real aircraft would have taken. Reachable only where the
    // clear-everything fast path is skipped: the PreserveConditionals reaction-delay re-dispatch.
    //
    // EXT leads a compound here because a LONE modifier never reaches the dry run at all — the
    // Blocks.All(IsImmediatePhaseModifierBlock) branch above DryRunValidate applies it directly.
    // ---------------------------------------------------------------------------------------------------

    [Fact]
    public void PreservedConditionalEntry_IsVisibleToTheDryRunClone()
    {
        AircraftState ac = AirborneAtOakland();
        Dispatch("AT 5000 ERD 28R", ac, preserveConditionals: false);
        Assert.True(StillQueued(ac, CanonicalCommandType.EnterRightDownwind), "setup: the pattern entry should be queued behind its AT trigger");

        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("EXT DOWNWIND; CLAND 28R");
        Assert.True(parsed.IsSuccess, $"parse failed: {parsed.Reason}");
        CommandResult result = CommandDispatcher.DispatchCompound(parsed.Value!, ac, Ctx(preserveConditionals: true));

        Assert.True(result.Success, $"EXT must arm against the preserved queued entry, but got: {result.Message}");
        Assert.True(StillQueued(ac, CanonicalCommandType.EnterRightDownwind), "the queued entry must survive the modifier that targets it");
        Assert.Equal(PendingEntryModifierKind.ExtendLeg, ac.Pattern.PendingEntryModifier?.Kind);
    }

    [Fact]
    public void ConditionalAfterChainedTakeoff_FiresDuringClimbOut()
    {
        // The two transmissions in the other order: the conditional climb queues behind the compound's untriggered SQ.
        // It is a transmission of its own, so the SQ waiting for the departure phases to end does not hold it.
        ArtccConfigRoot? artccConfig = TestArtccConfig.LoadZoa();
        if (artccConfig is null)
        {
            return;
        }

        AircraftState ac = HoldingShortOf28RAtOakland(Nimi6Route);
        DispatchWithArtccConfig("CTO; SQ 1234", ac, artccConfig);
        DispatchWithArtccConfig("AT 1000 CM 5000", ac, artccConfig);

        int climbIdx = QueuedBlockIndex(ac, CanonicalCommandType.ClimbMaintain);
        int squawkIdx = QueuedBlockIndex(ac, CanonicalCommandType.Squawk);
        Assert.True(climbIdx >= 0, "setup: the conditional climb must be queued");
        Assert.True(squawkIdx >= 0, "setup: the compound's squawk must be queued behind the phase");
        CommandBlock climb = ac.Queue.Blocks[climbIdx];
        CommandBlock squawk = ac.Queue.Blocks[squawkIdx];

        double? climbFiredAtFt = null;
        bool squawkDuringPhase = false;
        FlyTheDepartureClimb(
            ac,
            seconds: 240,
            afterTick: () =>
            {
                climbFiredAtFt ??= climb.IsApplied ? ac.Altitude : null;
                squawkDuringPhase |= squawk.IsApplied && (ac.Phases?.CurrentPhase is not null);
            }
        );

        Assert.True(
            climbFiredAtFt is >= 950 and < 1300,
            $"the climb must fire passing 1,000 ft, fired at {climbFiredAtFt?.ToString("F0", CultureInfo.InvariantCulture) ?? "never"}"
        );
        Assert.True(ac.Altitude > 4900 && ac.Altitude < 5100, $"...and be flown: the aircraft should level at 5,000, but is at {ac.Altitude:F0}");
        Assert.True(squawk.IsApplied, "the squawk applies once the departure phases end");
        Assert.False(squawkDuringPhase, "the squawk is chained behind the takeoff clearance and waits for its phases to end");
    }

    /// <summary>
    /// The fired dimension of every command type, captured from the pre-registry <c>GetCommandDimension</c>
    /// ladder before the table refactor and frozen here as literals: the characterization test the move into
    /// <see cref="CommandDefinition.FiredDimension"/> must leave unedited, never computed from <c>GetCommandDimension</c>.
    /// CTO, CTOPP and CrossFix are absent: what they seize depends on the clearance text, as their own theories above pin.
    /// </summary>
    public static TheoryData<string, CommandDimension> FiredDimensionRows =>
        new()
        {
            { "AcceptAllHandoffsCommand", CommandDimension.None },
            { "AcceptHandoffCommand", CommandDimension.None },
            { "AcknowledgeCommand", CommandDimension.None },
            { "AcknowledgeConflictAlertCommand", CommandDimension.None },
            { "AcknowledgePilotContactCommand", CommandDimension.None },
            { "ActiveRunwaysCommand", CommandDimension.None },
            { "AddAircraftCommand", CommandDimension.None },
            { "AirTaxiCommand", CommandDimension.Ground },
            { "AppendDirectToCommand", CommandDimension.Lateral },
            { "AppendForceDirectToCommand", CommandDimension.Lateral },
            { "AsdexEditCommand", CommandDimension.None },
            { "AsdexEnableAllAlertsCommand", CommandDimension.None },
            { "AsdexVerbCommand", CommandDimension.None },
            { "AssignRunwayCommand", CommandDimension.Lateral | CommandDimension.Ground },
            { "AssumeCommand", CommandDimension.None },
            { "BlankCreateCommand", CommandDimension.None },
            { "BlankDeleteCommand", CommandDimension.None },
            { "BlankMoveCommand", CommandDimension.None },
            { "BookmarkCommand", CommandDimension.None },
            { "BreakConflictCommand", CommandDimension.Ground },
            { "Cancel270Command", CommandDimension.All },
            { "CancelAltitudeRestrictionCommand", CommandDimension.Vertical },
            { "CancelAutoDeleteCommand", CommandDimension.None },
            { "CancelHandoffCommand", CommandDimension.None },
            { "CancelIfrCommand", CommandDimension.None },
            { "CancelLandingClearanceCommand", CommandDimension.All },
            { "CancelTakeoffClearanceCommand", CommandDimension.Ground },
            { "CfrDepartureCommand", CommandDimension.None },
            { "ChangeDestinationCommand", CommandDimension.None },
            { "CircleAirportCommand", CommandDimension.All },
            { "ClearRunwayCommand", CommandDimension.Ground },
            { "ClearTurnRateCommand", CommandDimension.None },
            { "ClearedApproachCommand", CommandDimension.All },
            { "ClearedApproachStraightInCommand", CommandDimension.All },
            { "ClearedBravoAirspaceCommand", CommandDimension.None },
            { "ClearedForOptionCommand", CommandDimension.All },
            { "ClearedIntoMilitaryRouteCommand", CommandDimension.Lateral },
            { "ClearedOutOfMilitaryRouteCommand", CommandDimension.Lateral },
            { "ClearedToConductRefuelingCommand", CommandDimension.Lateral },
            { "ClearedToLandCommand", CommandDimension.All },
            { "ClearedVisualApproachCommand", CommandDimension.All },
            { "ClimbMaintainCommand", CommandDimension.Vertical },
            { "ClimbViaCommand", CommandDimension.Lateral | CommandDimension.Vertical },
            { "ConeCommand", CommandDimension.None },
            { "ConsolidateCommand", CommandDimension.None },
            { "ConstrainedForceDirectToCommand", CommandDimension.Lateral },
            { "ContactCommand", CommandDimension.None },
            { "ConvertPointoutCommand", CommandDimension.None },
            { "CoordinationAcknowledgeCommand", CommandDimension.None },
            { "CoordinationAutoAckCommand", CommandDimension.None },
            { "CoordinationDeleteCommand", CommandDimension.None },
            { "CoordinationHoldCommand", CommandDimension.None },
            { "CoordinationModifyCommand", CommandDimension.None },
            { "CoordinationRecallCommand", CommandDimension.None },
            { "CoordinationReleaseCommand", CommandDimension.None },
            { "CoordinationReorderCommand", CommandDimension.None },
            { "CreateAbbreviatedFlightPlanCommand", CommandDimension.None },
            { "CreateFlightPlanCommand", CommandDimension.None },
            { "CrossRunwayCommand", CommandDimension.Ground },
            { "CruiseCommand", CommandDimension.None },
            { "DeconsolidateCommand", CommandDimension.None },
            { "DeleteCommand", CommandDimension.All },
            { "DeleteQueuedCommand", CommandDimension.None },
            { "DeleteSpeedRestrictionsCommand", CommandDimension.Speed },
            { "DepartFixCommand", CommandDimension.Lateral | CommandDimension.Vertical },
            { "DescendMaintainCommand", CommandDimension.Vertical },
            { "DescendViaCommand", CommandDimension.Lateral | CommandDimension.Vertical },
            { "DescendViaExceptSpeedCommand", CommandDimension.AllAirborne },
            { "DirectToCommand", CommandDimension.Lateral },
            { "DisarmHoldForReleaseCommand", CommandDimension.None },
            { "DropTrackCommand", CommandDimension.None },
            { "EnterFinalCommand", CommandDimension.All },
            { "EnterLeftBaseCommand", CommandDimension.All },
            { "EnterLeftCrosswindCommand", CommandDimension.All },
            { "EnterLeftDownwindCommand", CommandDimension.All },
            { "EnterRightBaseCommand", CommandDimension.All },
            { "EnterRightCrosswindCommand", CommandDimension.All },
            { "EnterRightDownwindCommand", CommandDimension.All },
            { "ExitLeftCommand", CommandDimension.Ground },
            { "ExitRightCommand", CommandDimension.Ground },
            { "ExitTaxiwayCommand", CommandDimension.Ground },
            { "ExpectApproachCommand", CommandDimension.None },
            { "ExpediteCommand", CommandDimension.None },
            { "ExtendPatternCommand", CommandDimension.All },
            { "FlyHeadingCommand", CommandDimension.Lateral },
            { "FlyPresentHeadingCommand", CommandDimension.Lateral },
            { "FollowCommand", CommandDimension.Lateral },
            { "FollowGroundCommand", CommandDimension.Ground },
            { "ForceAltitudeCommand", CommandDimension.Vertical },
            { "ForceDirectToCommand", CommandDimension.Lateral },
            { "ForceFinalApproachSpeedCommand", CommandDimension.Speed },
            { "ForceHandoffCommand", CommandDimension.None },
            { "ForceHeadingCommand", CommandDimension.Lateral },
            { "ForceLandingCommand", CommandDimension.All },
            { "ForceQuicklookClearCommand", CommandDimension.None },
            { "ForceQuicklookCommand", CommandDimension.None },
            { "ForceSpeedCommand", CommandDimension.Speed },
            { "FrequencyChangeApprovedCommand", CommandDimension.None },
            { "GhostTrackCommand", CommandDimension.None },
            { "GiveWayCommand", CommandDimension.Ground },
            { "GoAroundCommand", CommandDimension.All },
            { "GoCommand", CommandDimension.Ground },
            { "HalfStripAmendCommand", CommandDimension.None },
            { "HalfStripCreateCommand", CommandDimension.None },
            { "HalfStripDeleteCommand", CommandDimension.None },
            { "HalfStripMoveCommand", CommandDimension.None },
            { "HalfStripOffsetCommand", CommandDimension.None },
            { "HalfStripSlideCommand", CommandDimension.None },
            { "HoldAtFixHoverCommand", CommandDimension.Lateral },
            { "HoldAtFixOrbitCommand", CommandDimension.Lateral },
            { "HoldForReleaseCommand", CommandDimension.None },
            { "HoldPositionCommand", CommandDimension.Ground },
            { "HoldPresentPosition360Command", CommandDimension.Lateral },
            { "HoldPresentPositionHoverCommand", CommandDimension.Lateral },
            { "HoldShortCommand", CommandDimension.Ground },
            { "HoldingPatternCommand", CommandDimension.Lateral },
            { "IdentCommand", CommandDimension.None },
            { "InhibitConflictAlertCommand", CommandDimension.None },
            { "InhibitDuplicateBeaconCommand", CommandDimension.None },
            { "InitiateHandoffAllCommand", CommandDimension.None },
            { "InitiateHandoffCommand", CommandDimension.None },
            { "JRingCommand", CommandDimension.None },
            { "JoinAirwayCommand", CommandDimension.Lateral },
            { "JoinApproachCommand", CommandDimension.All },
            { "JoinApproachStraightInCommand", CommandDimension.All },
            { "JoinFinalApproachCourseCommand", CommandDimension.All },
            { "JoinRadialInboundCommand", CommandDimension.Lateral },
            { "JoinRadialOutboundCommand", CommandDimension.Lateral },
            { "JoinStarCommand", CommandDimension.Lateral },
            { "KeepTrafficOffWingCommand", CommandDimension.Lateral },
            { "LandAndHoldShortCommand", CommandDimension.All },
            { "LandCommand", CommandDimension.All },
            { "LeaderDirectionCommand", CommandDimension.None },
            { "LeftTurnCommand", CommandDimension.Lateral },
            { "LineUpAndWaitCommand", CommandDimension.Ground },
            { "ListApproachesCommand", CommandDimension.None },
            { "LowApproachCommand", CommandDimension.All },
            { "MachCommand", CommandDimension.Speed },
            { "MaintainMilitaryRouteAltitudesCommand", CommandDimension.Vertical },
            { "MaintainPresentAltitudeCommand", CommandDimension.Vertical },
            { "MakeLeft270Command", CommandDimension.All },
            { "MakeLeft360Command", CommandDimension.All },
            { "MakeLeftSTurnsCommand", CommandDimension.All },
            { "MakeLeftTrafficCommand", CommandDimension.All },
            { "MakeNormalApproachCommand", CommandDimension.All },
            { "MakeRight270Command", CommandDimension.All },
            { "MakeRight360Command", CommandDimension.All },
            { "MakeRightSTurnsCommand", CommandDimension.All },
            { "MakeRightTrafficCommand", CommandDimension.All },
            { "MakeShortApproachCommand", CommandDimension.All },
            { "NormalRateCommand", CommandDimension.None },
            { "NoteCommand", CommandDimension.None },
            { "OffsetLeftPatternCommand", CommandDimension.All },
            { "OffsetRightPatternCommand", CommandDimension.All },
            { "OnHandoffCommand", CommandDimension.None },
            { "PatternSizeCommand", CommandDimension.All },
            { "PauseCommand", CommandDimension.None },
            { "PilotReportedAltitudeCommand", CommandDimension.None },
            { "Plan270Command", CommandDimension.All },
            { "PointOutCommand", CommandDimension.None },
            { "PositionTurnAltitudeClearanceCommand", CommandDimension.All },
            { "ProceedOnCourseCommand", CommandDimension.Lateral },
            { "PushbackCommand", CommandDimension.Ground },
            { "PushbackMultiCommand", CommandDimension.Ground },
            { "PushbackPastCommand", CommandDimension.Ground },
            { "RackSortCommand", CommandDimension.None },
            { "RandomSquawkCommand", CommandDimension.None },
            { "ReRouteTaxiCommand", CommandDimension.Ground },
            { "ReduceToFinalApproachSpeedCommand", CommandDimension.Speed },
            { "RejectPointoutCommand", CommandDimension.None },
            { "ReleaseDepartureCommand", CommandDimension.None },
            { "RemainOutsideBravoCommand", CommandDimension.None },
            { "ReportCommand", CommandDimension.None },
            { "ReportFieldAdvisoryCommand", CommandDimension.None },
            { "ReportFieldInSightCommand", CommandDimension.None },
            { "ReportFieldInSightForcedCommand", CommandDimension.None },
            { "ReportTrafficAdvisoryCommand", CommandDimension.None },
            { "ReportTrafficInSightCommand", CommandDimension.None },
            { "ReportTrafficInSightForcedCommand", CommandDimension.None },
            { "ReportTrafficLandmarkCommand", CommandDimension.None },
            { "ReportTrafficPatternCommand", CommandDimension.None },
            { "ReportTrafficRelativeCommand", CommandDimension.None },
            { "RepositionMoveCommand", CommandDimension.None },
            { "RepositionToLocationCommand", CommandDimension.None },
            { "ResumeCommand", CommandDimension.Ground },
            { "ResumeNormalSpeedCommand", CommandDimension.Speed },
            { "ResumePublishedSpeedCommand", CommandDimension.Speed },
            { "RetractPointoutCommand", CommandDimension.None },
            { "RightTurnCommand", CommandDimension.Lateral },
            { "SafetyAlertCommand", CommandDimension.None },
            { "SayAgainCommand", CommandDimension.None },
            { "SayAgainUnaddressedCommand", CommandDimension.None },
            { "SayAltitudeCommand", CommandDimension.None },
            { "SayCommand", CommandDimension.None },
            { "SayExitFixEstimateCommand", CommandDimension.None },
            { "SayExpectedApproachCommand", CommandDimension.None },
            { "SayHeadingCommand", CommandDimension.None },
            { "SayMachCommand", CommandDimension.None },
            { "SayPositionCommand", CommandDimension.None },
            { "SaySpeedCommand", CommandDimension.None },
            { "SayStandByUnaddressedCommand", CommandDimension.None },
            { "Scratchpad1Command", CommandDimension.None },
            { "Scratchpad2Command", CommandDimension.None },
            { "SeparatorCreateCommand", CommandDimension.None },
            { "SeparatorDeleteCommand", CommandDimension.None },
            { "SeparatorEditCommand", CommandDimension.None },
            { "SeparatorMoveCommand", CommandDimension.None },
            { "SetActivePositionCommand", CommandDimension.None },
            { "SetRemarksCommand", CommandDimension.None },
            { "SetTurnRateCommand", CommandDimension.None },
            { "ShowQueuedCommand", CommandDimension.None },
            { "SimRateCommand", CommandDimension.None },
            { "SpawnDelayCommand", CommandDimension.None },
            { "SpawnNowCommand", CommandDimension.None },
            { "SpeedCommand", CommandDimension.Speed },
            { "SpeedMaxCommand", CommandDimension.Speed },
            { "SquawkAllCommand", CommandDimension.None },
            { "SquawkCommand", CommandDimension.None },
            { "SquawkNormalAllCommand", CommandDimension.None },
            { "SquawkNormalCommand", CommandDimension.None },
            { "SquawkResetCommand", CommandDimension.None },
            { "SquawkStandbyAllCommand", CommandDimension.None },
            { "SquawkStandbyCommand", CommandDimension.None },
            { "SquawkVfrCommand", CommandDimension.None },
            { "StopAndGoCommand", CommandDimension.All },
            { "StripAnnotateCommand", CommandDimension.None },
            { "StripDeleteCommand", CommandDimension.None },
            { "StripMoveCommand", CommandDimension.None },
            { "StripOffsetCommand", CommandDimension.None },
            { "StripScanCommand", CommandDimension.None },
            { "SuppressConflictAlertCommand", CommandDimension.None },
            { "TaxiAllCommand", CommandDimension.Ground },
            { "TaxiAutoCommand", CommandDimension.Ground },
            { "TaxiCommand", CommandDimension.Ground },
            { "TdlsDumpCommand", CommandDimension.None },
            { "TdlsOpsConfigCommand", CommandDimension.None },
            { "TdlsQueueCommand", CommandDimension.None },
            { "TdlsSendCommand", CommandDimension.None },
            { "TdlsWilcoCommand", CommandDimension.None },
            { "TemporaryAltitudeCommand", CommandDimension.None },
            { "TimerCommand", CommandDimension.None },
            { "TouchAndGoCommand", CommandDimension.All },
            { "TrackAircraftCommand", CommandDimension.None },
            { "TurnBaseCommand", CommandDimension.All },
            { "TurnCrosswindCommand", CommandDimension.All },
            { "TurnDownwindCommand", CommandDimension.All },
            { "TurnLeftCommand", CommandDimension.Lateral },
            { "TurnLeftDirectToCommand", CommandDimension.Lateral },
            { "TurnRightCommand", CommandDimension.Lateral },
            { "TurnRightDirectToCommand", CommandDimension.Lateral },
            { "UnassumeCommand", CommandDimension.None },
            { "UnpauseCommand", CommandDimension.None },
            { "WaitCommand", CommandDimension.None },
            { "WaitDistanceCommand", CommandDimension.None },
            { "WakeAdvisoryCommand", CommandDimension.None },
            { "WarpCommand", CommandDimension.All },
            { "WarpGroundCommand", CommandDimension.All },
        };

    [Theory]
    [MemberData(nameof(FiredDimensionRows))]
    public void FiredDimension_MatchesTheCapturedLadder(string typeName, CommandDimension expected)
    {
        Type type = ParsedCommandDummies.ConcreteTypes().Single(t => t.Name == typeName);
        ParsedCommand? dummy = ParsedCommandDummies.Create(type);
        Assert.NotNull(dummy);

        Assert.Equal(expected, CommandDescriber.GetCommandDimension(dummy!));
    }
}
