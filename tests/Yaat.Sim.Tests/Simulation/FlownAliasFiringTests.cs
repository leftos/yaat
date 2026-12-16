using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A flown-route alias in a part that waits names its fix when the part runs, off the route the aircraft flies then; a part with
/// nothing to name is dropped alone. The aircraft flies KOAK to KSAC on V6, 2 nm short of OAK, so OAK is behind it within a
/// minute and the second fix is no longer the one it was when the line was sent.
/// </summary>
public class FlownAliasFiringTests
{
    private const string Callsign = "SWA100";
    private static readonly string[] Route = ["OAK", "FESIK", "COLLI", "PITTS", "RYMAR", "REJOY", "COUPS", "SAC"];

    public FlownAliasFiringTests() => TestVnasData.EnsureInitialized();

    private sealed record Flight(SimulationEngine Engine, AircraftState Aircraft)
    {
        public List<string> Warnings { get; } = [];
        public List<string> Terminal { get; } = [];
    }

    private static Flight Listening(SimulationEngine engine, AircraftState aircraft)
    {
        var flight = new Flight(engine, aircraft);
        engine.WarningEmitted += (_, warning) => flight.Warnings.Add(warning);
        engine.TerminalEntryEmitted += entry => flight.Terminal.Add(entry.Message);
        return flight;
    }

    private static SimulationEngine Engine(int reactionDelaySeconds)
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "t",
                ScenarioName = "t",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
                CommandRunDelayMinSeconds = reactionDelaySeconds,
                CommandRunDelayMaxSeconds = reactionDelaySeconds,
            },
        };
        engine.World.ReactionDelayRng = new SerializableRandom(42);
        return engine;
    }

    /// <summary>The aircraft at 8,500 ft, 2 nm short of OAK, with no route yet.</summary>
    private static Flight Airborne(int reactionDelaySeconds = 0)
    {
        SimulationEngine engine = Engine(reactionDelaySeconds);
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition("OAK")!.Value;
        LatLon start = GeoMath.ProjectPoint(new LatLon(lat, lon), new TrueHeading(225), 2);
        var aircraft = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "B738",
            Position = start,
            TrueHeading = new TrueHeading(45),
            TrueTrack = new TrueHeading(45),
            Altitude = 8500,
            IndicatedAirspeed = 250,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                FlightRules = "IFR",
                Departure = "KOAK",
                Destination = "KSAC",
                Route = "OAK V6 SAC",
            },
        };
        engine.World.AddAircraft(aircraft);
        return Listening(engine, aircraft);
    }

    /// <summary><see cref="Airborne"/>, flying its filed route.</summary>
    private static Flight OnRoute()
    {
        Flight flight = Airborne();
        Send(flight, "DCT OAK");
        Assert.Equal(Route, Names(flight.Aircraft));
        return flight;
    }

    private static Flight OnAHeading()
    {
        Flight flight = OnRoute();
        Send(flight, "FH 270");
        Assert.Empty(Names(flight.Aircraft));
        return flight;
    }

    private static string? Send(Flight flight, string command)
    {
        CommandResult result = flight.Engine.SendCommand(Callsign, command);
        Assert.True(result.Success, $"{command}: {result.Message}");
        return result.Message;
    }

    private static List<string> Names(AircraftState aircraft) => FlownRouteFixes.NamesOf(aircraft.Targets);

    private static void Tick(Flight flight, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            flight.Engine.TickOneSecond();
        }
    }

    /// <summary>Ticks until <paramref name="done"/>, at most 15 minutes, and returns the route names as they were before the last tick.</summary>
    private static List<string> TickUntil(Flight flight, Func<bool> done)
    {
        for (int i = 0; i < 900; i++)
        {
            List<string> before = Names(flight.Aircraft);
            flight.Engine.TickOneSecond();
            if (done())
            {
                return before;
            }
        }

        Assert.Fail($"never happened; warnings [{string.Join(" | ", flight.Warnings)}]");
        return [];
    }

    private static CommandBlock Held(Flight flight) =>
        Assert.Single(flight.Aircraft.Queue.Blocks, block => !block.IsApplied && block.Description.Contains("&NAV", StringComparison.Ordinal));

    private static string FirstFixOf(CommandBlock block) => Assert.Single(block.ParsedCommands!.OfType<DirectToCommand>()).Fixes[0].Name;

    private static string PendingLine(Flight flight) =>
        Assert.Single(
            ConditionalList.ToLines(flight.Aircraft, flight.Engine.Scenario!.ElapsedSeconds),
            line => line.Contains("&NAV", StringComparison.Ordinal)
        );

    private static string Dropped(string part, string reason) => $"{Callsign} dropped {part} ({reason})";

    // ---- Waits ----

    [Theory]
    [InlineData("WAIT 60 DCT &nav2")]
    [InlineData("WAIT 60; DCT &nav2")]
    [InlineData("DELAY 60 DCT &nav2")]
    public void Wait_NamesTheSecondFixWhenItEnds(string line)
    {
        Flight flight = OnRoute();

        Assert.Equal("Will execute in 60s: Proceed direct to &NAV2", Send(flight, line));
        Assert.Equal("[1] in 1:00: Proceed direct to &NAV2", PendingLine(flight));
        Tick(flight, 61);

        Assert.Equal("COLLI", Names(flight.Aircraft)[0]);
        Assert.Contains("[Deferred] WAIT expired → Proceed direct to COLLI", flight.Terminal);
        Assert.Empty(flight.Warnings);
    }

    [Theory]
    [InlineData("WAITD 5 DCT &nav2")]
    [InlineData("WAITD 5, DCT &nav2")]
    [InlineData("WAIT 5NM DCT &nav2")]
    public void WaitDistance_NamesTheSecondFixWhenTheMilesAreFlown(string line)
    {
        Flight flight = OnRoute();
        Send(flight, line);
        Assert.Equal("[1] in 5 nm: Proceed direct to &NAV2", PendingLine(flight));

        TickUntil(flight, () => flight.Aircraft.DeferredDispatches.Count == 0);

        Assert.Equal("COLLI", Names(flight.Aircraft)[0]);
    }

    [Fact]
    public void NestedWait_PicksWhenTheInnerWaitEnds()
    {
        Flight flight = OnRoute();
        Send(flight, "WAIT 60 WAIT 30 DCT &nav2");

        Tick(flight, 65);
        Assert.Single(flight.Aircraft.DeferredDispatches);
        Assert.DoesNotContain(flight.Terminal, entry => entry.Contains("COLLI", StringComparison.Ordinal));
        List<string> before = TickUntil(flight, () => flight.Aircraft.DeferredDispatches.Count == 0);

        Assert.Equal(before[1], Names(flight.Aircraft)[0]);
    }

    [Fact]
    public void CommaSibling_AppliesBesideThePickedDirect()
    {
        Flight flight = OnRoute();
        Send(flight, "WAIT 60 DCT &nav2, SPD 210");
        Tick(flight, 61);

        Assert.Equal("COLLI", Names(flight.Aircraft)[0]);
        Assert.Equal(210, flight.Aircraft.Targets.AssignedSpeed);
    }

    [Fact]
    public void NothingToName_DropsTheWholePart()
    {
        Flight flight = OnAHeading();
        Send(flight, "WAIT 60 DCT &nav2, SPD 210");
        Tick(flight, 61);

        Assert.Equal([Dropped("DCT &NAV2, SPD 210", "&NAV2: SWA100 is not flying a route")], flight.Warnings);
        Assert.Null(flight.Aircraft.Targets.AssignedSpeed);
        Assert.Equal(270, flight.Aircraft.Targets.AssignedMagneticHeading?.ToDisplayInt());
        Assert.DoesNotContain(flight.Terminal, entry => entry.Contains("[Deferred]", StringComparison.Ordinal));
    }

    [Fact]
    public void DroppedPart_LeavesThePartsBehind()
    {
        Flight flight = OnAHeading();
        Send(flight, "WAIT 60 DCT &nav2; CM 100");
        Tick(flight, 61);

        Assert.Equal([Dropped("DCT &NAV2", "&NAV2: SWA100 is not flying a route")], flight.Warnings);
        Assert.Equal(10000, flight.Aircraft.Targets.AssignedAltitude);
        Assert.Contains(flight.Terminal, entry => entry.StartsWith("[Deferred] WAIT expired", StringComparison.Ordinal) && !entry.Contains('&'));
    }

    [Fact]
    public void FreeText_SaysTheFixOfThatMoment()
    {
        Flight flight = OnRoute();
        Send(flight, "WAIT 60 SAY next &nav1");
        Tick(flight, 61);

        Assert.Contains(flight.Terminal, entry => entry.Contains("next FESIK", StringComparison.OrdinalIgnoreCase));
    }

    // ---- Sequence and conditions ----

    [Theory]
    [InlineData("CM 090; DCT &nav2")]
    [InlineData("CM 090; WAIT 30; DCT &nav2")]
    public void Sequence_PicksWhenItsPartRuns(string line)
    {
        Flight flight = OnRoute();
        Send(flight, line);
        CommandBlock held = Held(flight);
        Assert.EndsWith("Proceed direct to &NAV2", PendingLine(flight));

        List<string> before = TickUntil(flight, () => held.IsApplied);

        Assert.Equal(before[1], FirstFixOf(held));
        Assert.Equal(before[1], Names(flight.Aircraft)[0]);
        Assert.Empty(flight.Warnings);
    }

    [Theory]
    [InlineData("LV 090 DCT &nav2")]
    [InlineData("AT 9000 DCT &nav2")]
    public void Condition_PicksWhenMet(string line)
    {
        Flight flight = OnRoute();
        Send(flight, "CM 100");
        Send(flight, line);
        Assert.EndsWith("at 9,000 ft: Proceed direct to &NAV2", PendingLine(flight));
        CommandBlock held = Held(flight);

        List<string> before = TickUntil(flight, () => held.IsApplied);

        Assert.Equal(before[1], FirstFixOf(held));
    }

    [Theory]
    [InlineData("AT FESIK DCT &nav1")]
    [InlineData("AT FESIK WAIT 30 DCT &nav1")]
    public void AtAFix_NamesTheFixAfterIt(string line)
    {
        Flight flight = OnRoute();
        Send(flight, line);
        CommandBlock held = Held(flight);

        List<string> before = TickUntil(flight, () => held.IsApplied);

        Assert.Equal(before.First(name => name != "FESIK"), FirstFixOf(held));
        Assert.Empty(flight.Warnings);
    }

    /// <summary>An approach's own sequencing fires the trigger before the fix leaves the route; the alias skips it all the same.</summary>
    [Fact]
    public void AtAFixStillHeadingTheRoute_NamesTheFixAfterIt()
    {
        Flight flight = OnRoute();
        Send(flight, "AT OAK DCT &nav1");
        CommandBlock held = Held(flight);

        Assert.Null(CommandDispatcher.PickHeldFixes(flight.Aircraft, held));

        Assert.Equal("OAK", Names(flight.Aircraft)[0]);
        Assert.Equal("FESIK", FirstFixOf(held));
    }

    [Fact]
    public void DroppedConditional_LeavesThePartsBehind()
    {
        Flight flight = OnRoute();
        Send(flight, "AT FESIK DCT &nav9; FH 270");

        TickUntil(flight, () => flight.Aircraft.Targets.AssignedMagneticHeading is not null);

        Assert.Equal([Dropped("at FESIK: DCT &NAV9", "&NAV9: SWA100 has 6 fixes left to fly")], flight.Warnings);
        Assert.Equal(270, flight.Aircraft.Targets.AssignedMagneticHeading?.ToDisplayInt());
    }

    [Fact]
    public void DroppedPart_GivesNoHandoff()
    {
        Flight flight = OnRoute();
        Send(flight, "AT FESIK DCT &nav9 HO 2B");
        CommandBlock held = Held(flight);

        TickUntil(flight, () => held.IsApplied);
        Tick(flight, 2);

        Assert.StartsWith($"{Callsign} dropped at FESIK: ", Assert.Single(flight.Warnings));
        Assert.True(held.TrackApplied);
        Assert.Null(flight.Aircraft.Track.HandoffPeer);
    }

    [Fact]
    public void OnHandoff_PicksWhenTheHandoffIsAccepted()
    {
        Flight flight = OnRoute();
        Send(flight, "ONHO DCT &nav2");
        CommandBlock held = Held(flight);
        Tick(flight, 60);
        flight.Aircraft.Track.HandoffAccepted = true;

        List<string> before = TickUntil(flight, () => held.IsApplied);

        Assert.Equal(before[1], FirstFixOf(held));
    }

    // ---- The two judges: what the text keeps for a part that waits, the dispatch must not pick ----

    [Theory]
    [InlineData("WAIT 60 DCT &nav2")]
    [InlineData("WAIT 60; DCT &nav2")]
    [InlineData("WAITD 5, DCT &nav2")]
    [InlineData("DCT &nav2, WAITD 5")]
    [InlineData("WAIT 5NM DCT &nav2")]
    [InlineData("WAIT 60 WAIT 30 DCT &nav2")]
    [InlineData("WAIT 60 SAY next &nav1")]
    [InlineData("LV 090 DCT &nav2")]
    [InlineData("AT 9000 DCT &nav2")]
    [InlineData("AT FESIK DCT &nav2")]
    [InlineData("AT FESIK WAIT 30 DCT &nav2")]
    [InlineData("ATFN 5 DCT &nav2")]
    [InlineData("ONHO DCT &nav2")]
    [InlineData("ONH DCT &nav2, SPD 210")]
    [InlineData("ONHS DCT &nav2")]
    [InlineData("OTG DCT &nav2")]
    [InlineData("AT $5 DCT &nav2")]
    [InlineData("AT @B12 DCT &nav2")]
    [InlineData("AT A/B DCT &nav2")]
    [InlineData("BEHIND SWA5 TAXI B, DCT &nav2")]
    [InlineData("BEHIND SWA5 TAXI B; DCT &nav2")]
    public void EveryCondition_KeepsTheAlias(string line)
    {
        Flight flight = OnRoute();

        Assert.True(
            RouteFixAliasText.TryPickOnSending(
                line,
                CommandScheme.Default(),
                (alias, _) => AliasPick.Refused($"{alias} picked on sending"),
                out string kept,
                out string? refusal
            ),
            refusal
        );
        CompoundCommand compound = Parsed(kept);
        Assert.Single(AliasTexts(compound));

        CommandDispatcher.PickedCompound picked = CommandDispatcher.PickFixes(compound, flight.Aircraft);

        Assert.Equal(AliasTexts(compound), AliasTexts(picked.Compound));
        Assert.Empty(picked.Warnings);
    }

    private static CompoundCommand Parsed(string line)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(line, "OAK V6 SAC", null, FixResolutionContext.ForKeptText(null));
        Assert.True(parsed.IsSuccess, parsed.Reason);
        return parsed.Value!;
    }

    private static List<string> AliasTexts(CompoundCommand compound) =>
        [.. compound.Blocks.SelectMany(block => block.Commands).Select(command => command.AliasText).OfType<string>()];

    // ---- Verbs ----

    [Theory]
    [InlineData("DCT &NAV2")]
    [InlineData("DCTF &NAV2")]
    [InlineData("DCTF &NAV2/050")]
    [InlineData("ADCT &NAV2")]
    [InlineData("ADCTF &NAV2")]
    [InlineData("TLDCT &NAV2")]
    [InlineData("TRDCT &NAV2")]
    [InlineData("CFIX &NAV2 050")]
    [InlineData("HFIXL &NAV2")]
    [InlineData("HFIXR &NAV2")]
    [InlineData("HFIX &NAV2")]
    [InlineData("HOLDP &NAV2 090 R")]
    [InlineData("DVIA SPD 230 &NAV2")]
    [InlineData("DVXM 250 &NAV2")]
    [InlineData("DEPART &NAV2 270")]
    [InlineData("WARP &NAV2")]
    [InlineData("CAPP DCT &NAV2 I28R")]
    [InlineData("CAPP AT &NAV2 I28R")]
    [InlineData("SAY next &nav2")]
    public void EachFixVerb_PicksWhenItRuns(string text)
    {
        Flight flight = OnRoute();
        ParsedCommand expected = CommandParser.Parse(text.Replace("&NAV2", "FESIK", StringComparison.OrdinalIgnoreCase), "OAK V6 SAC").Value!;

        ParsedCommand picked = Assert.Single(Assert.Single(CommandDispatcher.PickFixes(Parsed(text), flight.Aircraft).Compound.Blocks).Commands);

        Assert.Null(picked.AliasText);
        Assert.IsType(expected.GetType(), picked);
        Assert.Equal(CommandDescriber.DescribeCommand(expected), CommandDescriber.DescribeCommand(picked));
        Assert.Equal(CommandDescriber.DescribeNatural(expected), CommandDescriber.DescribeNatural(picked));
    }

    [Fact]
    public void TheWholeRoute_BecomesEveryFixLeft()
    {
        Flight flight = OnRoute();
        Send(flight, "WAIT 60 DCT &nav");
        Tick(flight, 61);

        Assert.Equal(Route[1..], Names(flight.Aircraft));
        Assert.Contains("[Deferred] WAIT expired → Proceed direct to FESIK COLLI PITTS RYMAR REJOY COUPS SAC", flight.Terminal);
    }

    [Fact]
    public void AConstrainedDirect_ShowsItsAliasWhilePending()
    {
        Flight flight = OnRoute();
        Send(flight, "WAIT 60 DCTF &nav2/050");

        Assert.Equal("[1] in 1:00: Force direct &NAV2 (constrained)", PendingLine(flight));
    }

    [Theory]
    [InlineData("JRADO &nav2090")]
    [InlineData("JRADI &nav2090")]
    public void RadialVerbs_ReadTheRadialAsPartOfThePosition(string verb)
    {
        Flight flight = OnRoute();
        Send(flight, $"WAIT 60 {verb}");
        Tick(flight, 61);

        Assert.EndsWith("(&NAV2090: SWA100 has 7 fixes left to fly)", Assert.Single(flight.Warnings));
    }

    // ---- A part that acts at once ----

    [Fact]
    public void APartThatActsAtOnce_PicksOnReceipt()
    {
        Flight flight = OnRoute();
        Send(flight, "DCT &nav2");

        Assert.Equal("FESIK", Names(flight.Aircraft)[0]);
    }

    [Theory]
    [InlineData("DCT &nav9", "&nav9: SWA100 has 8 fixes left to fly")]
    [InlineData("WAIT 60 DCT &nav0", "&nav0: fixes count from 1")]
    public void AnAliasThatNamesNothingNow_RefusesTheLine(string line, string expected)
    {
        Flight flight = OnRoute();

        CommandResult result = flight.Engine.SendCommand(Callsign, line);

        Assert.False(result.Success);
        Assert.Equal(expected, result.Message);
        Assert.Empty(flight.Aircraft.DeferredDispatches);
    }

    [Fact]
    public void ATakeoffClearance_IsRefused()
    {
        CommandResult result = OnRoute().Engine.SendCommand(Callsign, "CTO DCT &nav2");

        Assert.False(result.Success);
        Assert.Contains("a takeoff clearance cannot take &NAV2", result.Message);
    }

    [Fact]
    public void TransparentHead_LeavesThePartBehindItActingAtOnce()
    {
        Flight flight = OnRoute();
        Send(flight, "SQ 1234; DCT &nav2");

        Assert.Equal(1234u, flight.Aircraft.Transponder.Code);
        Assert.Equal("FESIK", Names(flight.Aircraft)[0]);
        Assert.DoesNotContain(flight.Aircraft.Queue.Blocks, block => !block.IsApplied);
    }

    [Fact]
    public void TransparentHead_WithNothingToName_StillApplies()
    {
        Flight flight = OnAHeading();
        Send(flight, "SQ 1234; DCT &nav2");
        Tick(flight, 1);

        Assert.Equal(1234u, flight.Aircraft.Transponder.Code);
        Assert.Equal([Dropped("DCT &NAV2", "&NAV2: SWA100 is not flying a route")], flight.Warnings);
    }

    /// <summary>The router runs a handoff and what follows it as two commands, so the second acts at once and is refused alone.</summary>
    [Fact]
    public void RouterUnit_PicksOnReceipt()
    {
        Flight flying = OnRoute();
        flying.Engine.SendCommand(Callsign, "HO 2B; DCT &nav2");
        Assert.Equal("FESIK", Names(flying.Aircraft)[0]);

        CommandResult refused = OnAHeading().Engine.SendCommand(Callsign, "HO 2B; DCT &nav2");

        Assert.False(refused.Success);
        Assert.EndsWith("&nav2: SWA100 is not flying a route", refused.Message);
    }

    /// <summary>The strip of the aircraft, in a bay, so it can be annotated.</summary>
    private static void FileAStrip(Flight flight) =>
        flight.Engine.Strips.Items[$"STRIP_{Callsign}"] = new StripItemRecord(
            $"STRIP_{Callsign}",
            Callsign,
            (int)StripItemType.DepartureStrip,
            IsOffset: false,
            new string[18],
            "OAK",
            "Local 1",
            Rack: 0,
            Index: 0
        );

    private static string[] SentLines(Flight flight) =>
        [.. flight.Engine.Scenario!.ActionLog.OfType<RecordedCommand>().Skip(1).Select(record => record.Command)];

    [Fact]
    public void AStripUnit_WritesTheFixOfThatMoment()
    {
        Flight flight = OnRoute();
        FileAStrip(flight);

        Send(flight, "CM 090; AN 3 &nav1");

        string[] fields = flight.Engine.Strips.Items[$"STRIP_{Callsign}"].FieldValues;
        Assert.Contains("OAK", fields);
        Assert.DoesNotContain(fields, field => field?.Contains('&') == true);
        Assert.Equal(9000, flight.Aircraft.Targets.AssignedAltitude);
        Assert.Equal(["CM 090", "AN 3 &nav1"], SentLines(flight));
    }

    /// <summary>The words of an annotation are no waits, conditions or separators, so its alias is picked and its text kept.</summary>
    [Theory]
    [InlineData("AN 3 wait 5 &nav1", "wait 5 OAK")]
    [InlineData("CM 090; AN 3 wait 5 &nav1", "wait 5 OAK")]
    [InlineData("AN 3 rv then &nav1", "rv then OAK")]
    [InlineData("AN 3 rv, at &nav1", "rv, at OAK")]
    public void AStripLine_WritesItsWordsWithTheFix(string line, string written)
    {
        Flight flight = OnRoute();
        FileAStrip(flight);

        Send(flight, line);

        Assert.Contains(written, flight.Engine.Strips.Items[$"STRIP_{Callsign}"].FieldValues);
    }

    [Fact]
    public void AChainRefusal_NamesTheAliasAsSent()
    {
        CommandResult result = OnRoute().Engine.SendCommand(Callsign, "CM 090; NOTE report at &nav1");

        Assert.False(result.Success);
        Assert.Contains("&nav1", result.Message);
        Assert.DoesNotContain("QQ", result.Message);
    }

    [Fact]
    public void ATrackUnit_TakesTheFixOfThatMoment()
    {
        Flight flight = OnRoute();

        Send(flight, "CM 090; SP1 &nav1");

        Assert.Equal("OAK", flight.Aircraft.Stars.Scratchpad1);
        Assert.Equal(["CM 090", "SP1 &nav1"], SentLines(flight));
    }

    [Theory]
    [InlineData("CM 090; AN 3 &nav1")]
    [InlineData("CM 090; SP1 &nav1")]
    [InlineData("SP1 &nav1; CM 090")]
    [InlineData("SP1 ABC, CM 090; AT &nav1 SPD 180")]
    public void AUnitWithNothingToName_IsRefusedAlone(string line)
    {
        Flight flight = OnAHeading();
        FileAStrip(flight);

        CommandResult result = flight.Engine.SendCommand(Callsign, line);

        Assert.False(result.Success);
        Assert.Contains("&nav1: SWA100 is not flying a route", result.Message);
        Assert.Equal(9000, flight.Aircraft.Targets.AssignedAltitude);
        Assert.Empty(flight.Aircraft.DeferredDispatches);
        Assert.DoesNotContain(flight.Engine.Strips.Items[$"STRIP_{Callsign}"].FieldValues, field => field?.Contains('&') == true);
    }

    /// <summary>A condition's alias parts the line as a typed fix does, and the log keeps each part as it was sent.</summary>
    [Theory]
    [InlineData("SP1 ABC; AT &nav2 SPD 180", "AT &nav2 SPD 180")]
    [InlineData("SP1 ABC; WAIT &nav2 SPD 180", "WAIT &nav2 SPD 180")]
    [InlineData("SP1 ABC; SPD 210 UNTIL &nav2", "SPD 210 UNTIL &nav2")]
    public void AConditionsFixBehindATrackUnit_IsWaitedFor(string line, string unit)
    {
        Flight flight = OnRoute();

        Send(flight, line);

        Assert.Equal("ABC", flight.Aircraft.Stars.Scratchpad1);
        CommandBlock waiting = Assert.Single(flight.Aircraft.Queue.Blocks, block => block.Trigger is { Type: BlockTriggerType.ReachFix });
        Assert.Equal("FESIK", waiting.Trigger!.FixName);
        Assert.Equal(["SP1 ABC", unit], SentLines(flight));
    }

    [Fact]
    public void AHandoffAheadOfACondition_LeavesTheConditionItsPart()
    {
        Flight flight = OnRoute();

        flight.Engine.SendCommand(Callsign, "HO 2B; AT &nav2 SPD 180");

        Assert.Equal(["HO 2B", "AT &nav2 SPD 180"], SentLines(flight));
        Assert.Equal("FESIK", Assert.Single(flight.Aircraft.Queue.Blocks, block => !block.IsApplied).Trigger?.FixName);
    }

    /// <summary>Each unit of a split line is a line of its own: the aliases its text keeps are the ones the aircraft then holds.</summary>
    [Theory]
    [InlineData("SP1 ABC; DCT &nav2", 0)]
    [InlineData("SP1 &nav1; DCT &nav2", 0)]
    [InlineData("SP1 ABC, DCT &nav2", 0)]
    [InlineData("CM 090; SP1 &nav1", 0)]
    [InlineData("CM 090; AN 3 wait for &nav1", 0)]
    [InlineData("SP1 ABC; AT &nav2 DCT &nav1", 1)]
    [InlineData("SP1 ABC; AT FESIK DCT &nav2", 1)]
    [InlineData("SP1 ABC; LV 090 DCT &nav2", 1)]
    [InlineData("SP1 ABC; AT FESIK DCT &nav2, SPD 210", 1)]
    public void ASplitLine_HoldsWhatItsUnitsKeep(string line, int held)
    {
        Flight flight = OnRoute();
        FileAStrip(flight);

        Send(flight, line);

        string[] units = SentLines(flight);
        Assert.Equal(2, units.Length);
        string[] kept = [.. units.Select(unit => KeptOf(flight, unit))];
        Assert.Equal(held, kept.Sum(unit => unit.Count(c => c == '&')));
        Assert.Equal(
            held,
            flight.Aircraft.Queue.Blocks.SelectMany(block => block.ParsedCommands ?? []).Count(command => command.AliasText is not null)
        );
        Assert.DoesNotContain(flight.Engine.Strips.Items[$"STRIP_{Callsign}"].FieldValues, field => field?.Contains('&') == true);
        Assert.Empty(flight.Warnings);
    }

    private static string KeptOf(Flight flight, string unit)
    {
        Assert.True(
            RouteFixAliasText.TryPickOnSending(unit, CommandScheme.Default(), flight.Aircraft, out string kept, out string? refusal),
            refusal
        );
        return kept;
    }

    [Fact]
    public void FreeTextWithAConditionsWords_IsSpokenWhole()
    {
        Flight flight = OnRoute();
        Send(flight, "SAY expect the turn, at &nav1");
        Tick(flight, 1);

        Assert.Contains(flight.Terminal, entry => entry.Contains("expect the turn, at OAK", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(flight.Aircraft.Queue.Blocks, block => block.Trigger is not null);
    }

    [Fact]
    public void ReactionDelay_HoldsTheAliasUntilItsPartRuns()
    {
        Flight flight = Airborne(reactionDelaySeconds: 5);
        Send(flight, "DCT OAK");
        Tick(flight, 6);
        Send(flight, "CM 090; DCT &nav2");
        Tick(flight, 6);
        CommandBlock held = Held(flight);

        List<string> before = TickUntil(flight, () => held.IsApplied);

        Assert.Equal(before[1], FirstFixOf(held));
        Assert.Empty(flight.Warnings);
    }

    [Fact]
    public void ReactionDelay_PicksBehindATransparentHeadWhenTheDelayEnds()
    {
        Flight flight = Airborne(reactionDelaySeconds: 5);
        Send(flight, "DCT OAK");
        Tick(flight, 6);
        Send(flight, "SQ 1234; DCT &nav3");
        Tick(flight, 6);

        Assert.Contains(Names(flight.Aircraft)[0], (string[])["COLLI", "PITTS"]);
        Assert.Empty(flight.Warnings);
    }

    // ---- Pending work that is superseded, split, restored or replayed ----

    [Fact]
    public void Superseded_NamesTheAlias()
    {
        Flight flight = OnRoute();
        Send(flight, "AT FESIK DCT &nav2");
        Send(flight, "FH 270");
        Tick(flight, 1);

        Assert.Equal(["SWA100 queue cleared by FH 270 (lost: at FESIK: DCT &NAV2)"], flight.Warnings);
    }

    [Fact]
    public void Split_KeepsTheAlias()
    {
        Flight flight = OnRoute();
        Send(flight, "AT FESIK DCT &nav1, CM 070");
        Send(flight, "CM 100");
        CommandBlock held = Held(flight);
        Assert.Equal("at FESIK: DCT &NAV1", held.Description);

        TickUntil(flight, () => held.IsApplied);

        Assert.Equal("COLLI", FirstFixOf(held));
        Assert.Equal(10000, flight.Aircraft.Targets.AssignedAltitude);
    }

    /// <summary>A DEPART whose fix is still to be picked names one on the route, so it leaves the altitude behind the running leg.</summary>
    [Fact]
    public void AnUnpickedDepart_FliesTheRunningLegOn()
    {
        Flight flight = Airborne();
        Send(flight, "DCT OAK; CM 070");
        Send(flight, "SPD 210; DEPART &nav3 270");

        Assert.Contains("CM 7000", flight.Aircraft.Queue.Blocks.Where(block => !block.IsApplied).Select(block => block.Description));
    }

    [Theory]
    [InlineData("WAIT 60 DCT &nav2")]
    [InlineData("AT FESIK DCT &nav2")]
    [InlineData("SPD 210; AT FESIK DCT &nav2, SPD 230")]
    public void Restored_PicksTheSameFix(string line)
    {
        Flight live = OnRoute();
        Send(live, line);
        Tick(live, 5);
        Flight restored = Restored(live);

        TickUntil(live, () => !Waits(live.Aircraft));
        TickUntil(restored, () => !Waits(restored.Aircraft));

        Assert.Equal(Names(live.Aircraft), Names(restored.Aircraft));
        Assert.Contains(Names(restored.Aircraft)[0], (string[])["COLLI", "PITTS"]);
        Assert.Empty(restored.Warnings);
    }

    /// <summary>A part dropped ahead of a wait leaves the text the wait is restored from, so it neither runs nor warns again.</summary>
    [Fact]
    public void Restored_LeavesADroppedPartOut()
    {
        Flight live = OnAHeading();
        Send(live, "SQ 1234; DCT &nav9; WAIT 30; FH 280");
        Tick(live, 5);
        Assert.Equal([Dropped("DCT &NAV9", "&NAV9: SWA100 is not flying a route")], live.Warnings);

        Flight restored = Restored(live);
        TickUntil(restored, () => !Waits(restored.Aircraft));
        Tick(restored, 5);

        Assert.Equal(280, restored.Aircraft.Targets.AssignedMagneticHeading?.ToDisplayInt());
        Assert.Empty(Names(restored.Aircraft));
        Assert.Empty(restored.Warnings);
    }

    private static Flight Restored(Flight live)
    {
        string json = JsonSerializer.Serialize(live.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        SimulationEngine engine = Engine(0);
        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        return Listening(engine, engine.FindAircraft(Callsign)!);
    }

    /// <summary>The message of a direct that cancels the approach as it fires names the fixes it was picked to.</summary>
    [Fact]
    public void ADirectThatCancelsTheApproach_IsNamedByItsFix()
    {
        (SimulationEngine engine, AircraftState aircraft) = DctKeepsApproachTestKit.ClearedBeforeSns();
        Flight flight = Listening(engine, aircraft);
        DctKeepsApproachTestKit.Send(engine, aircraft, "AT SNS DCTF &nav2 &nav1");

        List<string> before = TickUntil(flight, () => aircraft.Phases?.ActiveApproach is null);
        Tick(flight, 1);

        before.Remove("SNS");
        string cancelled = Assert.Single(flight.Warnings, warning => warning.Contains("cancelled by", StringComparison.Ordinal));
        Assert.EndsWith($"cancelled by DCTF {before[1]} {before[0]}", cancelled);
    }

    private static bool Waits(AircraftState aircraft) =>
        (aircraft.DeferredDispatches.Count > 0) || aircraft.Queue.Blocks.Exists(block => !block.IsApplied);

    [Fact]
    public void Replay_PicksTheSameFix()
    {
        Flight live = OnRoute();
        Send(live, "WAIT 60; DCT &NAV2");
        RecordedCommand[] records = [.. live.Engine.Scenario!.ActionLog.OfType<RecordedCommand>()];
        Assert.Equal("WAIT 60; DCT &NAV2", records[^1].Command);

        Flight replayed = Airborne();
        foreach (RecordedCommand record in records)
        {
            Assert.True(replayed.Engine.Actions.Apply(record).Result.Success);
        }

        Tick(live, 61);
        Tick(replayed, 61);

        Assert.Equal("COLLI", Names(replayed.Aircraft)[0]);
        Assert.Equal(Names(live.Aircraft), Names(replayed.Aircraft));
    }
}
