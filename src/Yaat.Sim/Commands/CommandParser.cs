using System.Collections.Frozen;
using System.Globalization;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Commands.CanonicalCommandType;
using PR = Yaat.Sim.Commands.ParseResult<Yaat.Sim.Commands.ParsedCommand>;

namespace Yaat.Sim.Commands;

public static class CommandParser
{
    /// <summary>
    /// Parses a compound command string that may contain ';' (sequential blocks)
    /// and ',' (parallel commands within a block). Returns a failure reason if any part fails to parse.
    /// Pass a <paramref name="debugLog"/> (e.g. Console.Out) to trace each decision point.
    /// </summary>
    public static ParseResult<CompoundCommand> ParseCompound(
        string input,
        string? aircraftRoute = null,
        TextWriter? debugLog = null,
        FixResolutionContext ctx = default
    )
    {
        string aliasNormalized = CommandSchemeParser.SplitTrailingGiveWay(CommandSchemeParser.NormalizeSeparatorAliases(input.Trim()));
        string trimmed = CommandSchemeParser.ExpandMultiCommand(
            CommandSchemeParser.ExpandWait(CommandSchemeParser.ExpandSpeedUntil(aliasNormalized)),
            ctx
        );
        debugLog?.WriteLine($"[ParseCompound] input=\"{input.Trim()}\" expanded=\"{trimmed}\"");
        if (string.IsNullOrEmpty(trimmed))
        {
            debugLog?.WriteLine("[ParseCompound] => empty after expansion, returning fail");
            return ParseResult<CompoundCommand>.Fail("empty after expansion");
        }

        // Check if this is a compound command (contains ; or ,)
        bool isCompound = trimmed.Contains(';') || trimmed.Contains(',');

        if (!isCompound)
        {
            // Check for standalone LV/AT conditions (makes it compound even without ; or ,)
            string upperCheck = trimmed.ToUpperInvariant();
            isCompound =
                upperCheck.StartsWith("LV ", StringComparison.Ordinal)
                || upperCheck.StartsWith("AT ", StringComparison.Ordinal)
                || upperCheck.StartsWith("ATFN ", StringComparison.Ordinal)
                || upperCheck.StartsWith("ONHO ", StringComparison.Ordinal)
                || upperCheck.StartsWith("ONHS ", StringComparison.Ordinal)
                || upperCheck.StartsWith("OTG ", StringComparison.Ordinal);

            // GIVEWAY/BEHIND/GW are compound only when followed by callsign + a known ground command verb
            if (
                !isCompound
                && (
                    upperCheck.StartsWith("GIVEWAY ", StringComparison.Ordinal)
                    || upperCheck.StartsWith("BEHIND ", StringComparison.Ordinal)
                    || upperCheck.StartsWith("GW ", StringComparison.Ordinal)
                )
            )
            {
                string[] tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                isCompound = tokens.Length >= 4 && IsGiveWayConditionVerb(tokens[2]);
            }
        }

        debugLog?.WriteLine($"[ParseCompound] isCompound={isCompound}");

        if (!isCompound)
        {
            // Single command — wrap in a compound structure
            PR single = Parse(trimmed, aircraftRoute, ctx);
            debugLog?.WriteLine($"[ParseCompound] single Parse => {(single.IsSuccess ? single.Value!.GetType().Name : $"FAIL: {single.Reason}")}");
            if (!single.IsSuccess)
            {
                return ParseResult<CompoundCommand>.Fail(single.Reason!);
            }

            return ParseResult<CompoundCommand>.Ok(new CompoundCommand([new ParsedBlock(null, [single.Value!])]) { SourceText = trimmed });
        }

        string[] blockStrings = trimmed.Split(';');
        var blocks = new List<ParsedBlock>();

        for (int i = 0; i < blockStrings.Length; i++)
        {
            string blockTrimmed = blockStrings[i].Trim();
            debugLog?.WriteLine($"[ParseCompound] block[{i}]=\"{blockTrimmed}\"");
            List<ParsedBlock>? parsed = ParseBlock(blockTrimmed, aircraftRoute, ctx, debugLog);
            if (parsed is null)
            {
                debugLog?.WriteLine($"[ParseCompound] block[{i}] => FAILED");
                return ParseResult<CompoundCommand>.Fail(_lastBlockFailure ?? $"failed to parse block: {blockTrimmed}");
            }

            // A bare condition only stands as the last thing in the input. With a block after it the
            // command was dropped — `AT SUNOL; DM 020` for `AT SUNOL DM 020`.
            if (IsBareConditionBlock(parsed) && TryGetFollowingBlock(blockStrings, i, out string followingBlock))
            {
                debugLog?.WriteLine($"[ParseCompound] block[{i}] => bare condition before \"{followingBlock}\"");
                return ParseResult<CompoundCommand>.Fail(CommandSchemeParser.EmptyConditionMessage(blockTrimmed, ';', followingBlock));
            }

            blocks.AddRange(parsed);
        }

        if (blocks.Count == 0)
        {
            return ParseResult<CompoundCommand>.Fail("no blocks parsed");
        }

        // CFIX implicit AT: when the first block is a CFIX command, subsequent blocks
        // without an explicit condition get an implicit AT <fixname> condition.
        if (blocks.Count >= 2)
        {
            InjectCfixImplicitAtCondition(blocks);
        }

        return ParseResult<CompoundCommand>.Ok(new CompoundCommand(blocks) { SourceText = trimmed });
    }

    /// <summary>
    /// When the first block is a CFIX command, inject AT {fixname} on subsequent
    /// blocks that don't already have a condition. A crossing whose fix is still to be picked injects none. Mutates
    /// <paramref name="blocks"/> in place.
    /// </summary>
    private static void InjectCfixImplicitAtCondition(List<ParsedBlock> blocks)
    {
        if (blocks[0].Condition is not null)
        {
            return;
        }

        ParsedCommand? firstCmd = blocks[0].Commands.FirstOrDefault();
        if (firstCmd is not CrossFixCommand { AliasText: null } cfix)
        {
            return;
        }

        for (int i = 1; i < blocks.Count; i++)
        {
            if (blocks[i].Condition is not null)
            {
                continue;
            }

            blocks[i] = blocks[i] with { Condition = new AtFixCondition(cfix.FixName, cfix.FixLat, cfix.FixLon) };
        }
    }

    private static bool IsWaitLikeCommand(ParsedCommand cmd) => cmd is WaitCommand or WaitDistanceCommand;

    /// <summary>
    /// True when a parsed block is a condition and nothing else — <c>AT SUNOL</c> with no command.
    /// </summary>
    private static bool IsBareConditionBlock(List<ParsedBlock> parsed) =>
        (parsed.Count == 1) && (parsed[0].Condition is not null) && (parsed[0].Commands.Count == 0);

    /// <summary>
    /// The first non-empty block after <paramref name="index"/>, for the "did you mean" suggestion.
    /// </summary>
    private static bool TryGetFollowingBlock(string[] blockStrings, int index, out string following)
    {
        for (int i = index + 1; i < blockStrings.Length; i++)
        {
            string trimmed = blockStrings[i].Trim();
            if (trimmed.Length > 0)
            {
                following = trimmed;
                return true;
            }
        }

        following = "";
        return false;
    }

    /// <summary>
    /// Splits an empty condition off a block that opens with a parallel separator, e.g. the
    /// <c>DM 020</c> of <c>AT SUNOL, DM 020</c>. The head before the comma is parsed on its own: only
    /// when it is a bare condition — the condition and no command — is the comma a sign of the dropped
    /// command, and the returned failure suggests writing the command before the separator.
    /// </summary>
    private static string? BareConditionBeforeCommaFailure(string blockStr, string? aircraftRoute, FixResolutionContext ctx, TextWriter? debugLog)
    {
        int comma = blockStr.IndexOf(',');
        if (comma < 0)
        {
            return null;
        }

        string head = blockStr[..comma].Trim();
        string next = blockStr[(comma + 1)..].Trim();
        if ((head.Length == 0) || (next.Length == 0))
        {
            return null;
        }

        string? savedFailure = _lastBlockFailure;
        List<ParsedBlock>? headBlocks = ParseBlock(head, aircraftRoute, ctx, debugLog);
        bool headIsBare = (headBlocks is not null) && IsBareConditionBlock(headBlocks);

        // The probe must leave no trace: a head that fails to parse writes the thread-static failure
        // reason that ParseCompound reports when the *full* block later fails for its own reason.
        _lastBlockFailure = savedFailure;

        if (!headIsBare)
        {
            return null;
        }

        return CommandSchemeParser.EmptyConditionMessage(head, ',', next);
    }

    // Thread-local storage for propagating block/command failure reasons through ParseBlock
    [ThreadStatic]
    private static string? _lastBlockFailure;

    private static List<ParsedBlock>? ParseBlock(string blockStr, string? aircraftRoute, FixResolutionContext ctx, TextWriter? debugLog = null)
    {
        if (string.IsNullOrWhiteSpace(blockStr))
        {
            _lastBlockFailure = "empty block";
            return null;
        }

        // A condition immediately followed by a parallel separator has no command of its own —
        // `AT SUNOL, DM 020` is the `;` typo in comma clothing.
        if (BareConditionBeforeCommaFailure(blockStr, aircraftRoute, ctx, debugLog) is { } commaFailure)
        {
            _lastBlockFailure = commaFailure;
            return null;
        }

        BlockCondition? condition = null;
        string remaining = blockStr;

        // Check for LV or AT condition prefix
        string upper = remaining.ToUpperInvariant();
        if (upper.StartsWith("LV ", StringComparison.Ordinal))
        {
            (BlockCondition Condition, string Remainder)? condResult = ParseLvCondition(remaining);
            if (condResult is null)
            {
                debugLog?.WriteLine($"  [ParseBlock] LV condition parse failed for \"{blockStr}\"");
                return null;
            }

            condition = condResult.Value.Condition;
            remaining = condResult.Value.Remainder;
        }
        else if (upper.StartsWith("AT ", StringComparison.Ordinal))
        {
            (BlockCondition Condition, string Remainder)? condResult = ParseAtCondition(remaining, ctx);
            if (condResult is null)
            {
                debugLog?.WriteLine($"  [ParseBlock] AT condition parse failed for \"{blockStr}\"");
                return null;
            }

            condition = condResult.Value.Condition;
            remaining = condResult.Value.Remainder;
        }
        else if (upper.StartsWith("ATFN ", StringComparison.Ordinal))
        {
            (BlockCondition Condition, string Remainder)? condResult = ParseAtfnCondition(remaining);
            if (condResult is null)
            {
                debugLog?.WriteLine($"  [ParseBlock] ATFN condition parse failed for \"{blockStr}\"");
                return null;
            }

            condition = condResult.Value.Condition;
            remaining = condResult.Value.Remainder;
        }
        else if (
            upper.StartsWith("GIVEWAY ", StringComparison.Ordinal)
            || upper.StartsWith("BEHIND ", StringComparison.Ordinal)
            || upper.StartsWith("GW ", StringComparison.Ordinal)
        )
        {
            // GW is a condition only when followed by callsign + a known ground command verb.
            // "GW JBU987 TAXI T U" → condition. "GW JBU987 N" → standalone command with location.
            string[] gwTokens = remaining.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (gwTokens.Length < 3 || !IsGiveWayConditionVerb(gwTokens[2]))
            {
                // Not a condition form — fall through to command list parsing
                debugLog?.WriteLine($"  [ParseBlock] GW not in condition form (no known command verb after callsign), treating as command");
            }
            else
            {
                (BlockCondition Condition, string Remainder)? condResult = ParseGiveWayCondition(remaining);
                if (condResult is null)
                {
                    debugLog?.WriteLine($"  [ParseBlock] GW condition parse failed for \"{blockStr}\"");
                    return null;
                }

                condition = condResult.Value.Condition;
                remaining = condResult.Value.Remainder;
                debugLog?.WriteLine(
                    $"  [ParseBlock] GW condition => callsign={((GiveWayCondition)condition).TargetCallsign}, remainder=\"{remaining}\""
                );
            }
        }
        else if (upper.StartsWith("ONHO ", StringComparison.Ordinal) || upper.StartsWith("ONH ", StringComparison.Ordinal))
        {
            string[] tokens = remaining.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2)
            {
                _lastBlockFailure = "ONHO requires a command";
                return null;
            }

            remaining = tokens[1];
            string remainingUpper = remaining.ToUpperInvariant();

            // ONHO followed by another condition (AT/LV/ATFN) → two sequential blocks:
            // block 1 = ONHO (no commands), block 2 = inner condition + commands
            if (
                remainingUpper.StartsWith("AT ", StringComparison.Ordinal)
                || remainingUpper.StartsWith("LV ", StringComparison.Ordinal)
                || remainingUpper.StartsWith("ATFN ", StringComparison.Ordinal)
            )
            {
                List<ParsedBlock>? innerBlocks = ParseBlock(remaining, aircraftRoute, ctx, debugLog);
                if (innerBlocks is null)
                {
                    return null;
                }

                var onhoBlock = new ParsedBlock(new OnHandoffCondition(), []);
                return [onhoBlock, .. innerBlocks];
            }

            condition = new OnHandoffCondition();
        }
        else if (upper.StartsWith("ONHS ", StringComparison.Ordinal))
        {
            string[] tokens = remaining.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2)
            {
                _lastBlockFailure = "ONHS requires a command";
                return null;
            }

            remaining = tokens[1];
            string remainingUpper = remaining.ToUpperInvariant();

            // ONHS followed by another condition (AT/LV/ATFN) → two sequential blocks
            if (
                remainingUpper.StartsWith("AT ", StringComparison.Ordinal)
                || remainingUpper.StartsWith("LV ", StringComparison.Ordinal)
                || remainingUpper.StartsWith("ATFN ", StringComparison.Ordinal)
            )
            {
                List<ParsedBlock>? innerBlocks = ParseBlock(remaining, aircraftRoute, ctx, debugLog);
                if (innerBlocks is null)
                {
                    return null;
                }

                var onhsBlock = new ParsedBlock(new OnHoldShortCondition(), []);
                return [onhsBlock, .. innerBlocks];
            }

            condition = new OnHoldShortCondition();
        }
        else if (upper.StartsWith("OTG ", StringComparison.Ordinal))
        {
            string[] tokens = remaining.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2)
            {
                _lastBlockFailure = "OTG requires a command";
                return null;
            }

            remaining = tokens[1];
            string remainingUpper = remaining.ToUpperInvariant();

            // OTG followed by another condition (AT/LV/ATFN) → two sequential blocks
            if (
                remainingUpper.StartsWith("AT ", StringComparison.Ordinal)
                || remainingUpper.StartsWith("LV ", StringComparison.Ordinal)
                || remainingUpper.StartsWith("ATFN ", StringComparison.Ordinal)
            )
            {
                List<ParsedBlock>? innerBlocks = ParseBlock(remaining, aircraftRoute, ctx, debugLog);
                if (innerBlocks is null)
                {
                    return null;
                }

                var otgBlock = new ParsedBlock(new OnTheGoCondition(), []);
                return [otgBlock, .. innerBlocks];
            }

            condition = new OnTheGoCondition();
        }

        if (condition is not null)
        {
            debugLog?.WriteLine($"  [ParseBlock] condition={condition.GetType().Name}, remainder=\"{remaining}\"");

            // Chained conditions: remainder starts with another AT/LV/ATFN → split into sequential blocks
            string remUpper = remaining.ToUpperInvariant();
            if (
                remUpper.StartsWith("AT ", StringComparison.Ordinal)
                || remUpper.StartsWith("LV ", StringComparison.Ordinal)
                || remUpper.StartsWith("ATFN ", StringComparison.Ordinal)
            )
            {
                List<ParsedBlock>? innerBlocks = ParseBlock(remaining, aircraftRoute, ctx, debugLog);
                if (innerBlocks is null)
                {
                    return null;
                }

                var outerBlock = new ParsedBlock(condition, []);
                return [outerBlock, .. innerBlocks];
            }
        }

        // Bare condition with no following command (e.g., "AT BRIXX")
        if (string.IsNullOrWhiteSpace(remaining) && condition is not null)
        {
            return [new ParsedBlock(condition, [])];
        }

        if (string.IsNullOrWhiteSpace(remaining))
        {
            _lastBlockFailure = "empty command after condition";
            return null;
        }

        // After condition extraction, apply expansions to the remainder
        string expanded = CommandSchemeParser.ExpandMultiCommand(
            CommandSchemeParser.ExpandWait(CommandSchemeParser.ExpandSpeedUntil(remaining)),
            ctx
        );
        if (expanded != remaining)
        {
            debugLog?.WriteLine($"  [ParseBlock] remainder expanded: \"{remaining}\" => \"{expanded}\"");
        }

        if (expanded.Contains(';'))
        {
            // Expansion produced additional blocks — first gets this block's condition,
            // subsequent become standalone blocks
            var subBlocks = new List<string>();
            foreach (string raw in expanded.Split(';'))
            {
                string s = raw.Trim();
                if (s.Length > 0)
                {
                    subBlocks.Add(s);
                }
            }

            var results = new List<ParsedBlock>();
            int index = 0;

            if (subBlocks.Count > 0)
            {
                List<ParsedCommand>? firstCmds = ParseCommandList(subBlocks[0], aircraftRoute, ctx, debugLog);
                if (firstCmds is null)
                {
                    return null;
                }

                // Merge a leading WAIT into its conditioned block. `AT A WAIT n <cmd>` expands to
                // `WAIT n; <cmd>`; keeping `<cmd>` unconditioned would let CFIX-implicit-AT injection
                // (or the perpetual-nav current block) fire it at the fix instead of n seconds later.
                // Absorb the following unconditioned payload sub-blocks so the whole thing stays one
                // conditioned block whose payload the queue holds until the wait elapses (issue #286).
                if (condition is not null && firstCmds.Count > 0 && firstCmds.TrueForAll(IsWaitLikeCommand))
                {
                    var merged = new List<ParsedCommand>(firstCmds);
                    index = 1;
                    while (index < subBlocks.Count)
                    {
                        List<ParsedBlock>? nextParsed = ParseBlock(subBlocks[index], aircraftRoute, ctx, debugLog);
                        if (nextParsed is null)
                        {
                            return null;
                        }

                        // Stop at the first sub-block that introduces its own condition (or splits
                        // further); it stays a standalone block handled by the loop below.
                        if (nextParsed.Count != 1 || nextParsed[0].Condition is not null)
                        {
                            break;
                        }

                        merged.AddRange(nextParsed[0].Commands);
                        index++;
                    }

                    results.Add(new ParsedBlock(condition, merged));
                }
                else
                {
                    results.Add(new ParsedBlock(condition, firstCmds));
                    index = 1;
                }
            }

            for (; index < subBlocks.Count; index++)
            {
                // Recursive call for subsequent blocks (they may have their own conditions)
                List<ParsedBlock>? subParsed = ParseBlock(subBlocks[index], aircraftRoute, ctx, debugLog);
                if (subParsed is null)
                {
                    return null;
                }

                results.AddRange(subParsed);
            }

            return results.Count > 0 ? results : null;
        }

        remaining = expanded;

        // Split remaining by ',' for parallel commands
        List<ParsedCommand>? commands = ParseCommandList(remaining, aircraftRoute, ctx, debugLog);
        if (commands is null)
        {
            return null;
        }

        return [new ParsedBlock(condition, commands)];
    }

    private static List<ParsedCommand>? ParseCommandList(string input, string? aircraftRoute, FixResolutionContext ctx, TextWriter? debugLog = null)
    {
        // SAY, TIMER, BM and FLAG consume their entire remainder as literal text, ARWY's runway list may be
        // comma-separated, and STBY/STANDBY absorb the rest of the line as their reason — don't split on comma
        string trimmedInput = input.TrimStart();
        if (
            StartsWithRegisteredAlias(trimmedInput, Say)
            || StartsWithRegisteredAlias(trimmedInput, CanonicalCommandType.Timer)
            || StartsWithRegisteredAlias(trimmedInput, CanonicalCommandType.Bookmark)
            || StartsWithRegisteredAlias(trimmedInput, CanonicalCommandType.Flag)
            || StartsWithRegisteredAlias(trimmedInput, CanonicalCommandType.ActiveRunways)
            || StartsWithAlias(trimmedInput, "STBY")
            || StartsWithAlias(trimmedInput, "STANDBY")
        )
        {
            PR cmd = Parse(input.Trim(), aircraftRoute, ctx);
            if (!cmd.IsSuccess)
            {
                _lastBlockFailure = cmd.Reason;
                return null;
            }

            return [cmd.Value!];
        }

        string[] commandStrings = input.Split(',');
        var commands = new List<ParsedCommand>();

        foreach (string cmdStr in commandStrings)
        {
            string trimmedCmd = cmdStr.Trim();
            PR cmd = Parse(trimmedCmd, aircraftRoute, ctx);
            if (cmd.IsSuccess)
            {
                debugLog?.WriteLine($"    [ParseCommandList] \"{trimmedCmd}\" => {cmd.Value!.GetType().Name}");
                commands.Add(cmd.Value!);
                continue;
            }

            // Try expanding concatenated commands: "FH 270 CM 5000" → "FH 270, CM 5000"
            string expanded = CommandSchemeParser.ExpandMultiCommand(trimmedCmd, ctx);
            if (expanded == trimmedCmd)
            {
                debugLog?.WriteLine($"    [ParseCommandList] \"{trimmedCmd}\" => FAILED (no expansion available)");
                _lastBlockFailure = cmd.Reason;
                return null;
            }

            debugLog?.WriteLine($"    [ParseCommandList] \"{trimmedCmd}\" expanded to \"{expanded}\"");
            foreach (string subCmd in expanded.Split(','))
            {
                PR parsed = Parse(subCmd.Trim(), aircraftRoute, ctx);
                if (!parsed.IsSuccess)
                {
                    debugLog?.WriteLine($"    [ParseCommandList] sub \"{subCmd.Trim()}\" => FAILED");
                    _lastBlockFailure = parsed.Reason;
                    return null;
                }

                debugLog?.WriteLine($"    [ParseCommandList] sub \"{subCmd.Trim()}\" => {parsed.Value!.GetType().Name}");
                commands.Add(parsed.Value!);
            }
        }

        return commands.Count > 0 ? RefusingTakeoffAlias(commands) : null;
    }

    /// <summary><paramref name="commands"/>, or null with the failure noted when a takeoff clearance stands beside a flown-route alias.</summary>
    private static List<ParsedCommand>? RefusingTakeoffAlias(List<ParsedCommand> commands)
    {
        if (FlownAliasFix.TakeoffRefusal(commands) is not { } refusal)
        {
            return commands;
        }

        _lastBlockFailure = refusal;
        return null;
    }

    private static bool StartsWithRegisteredAlias(string input, CanonicalCommandType type)
    {
        foreach (string alias in CommandRegistry.AliasesFor(type))
        {
            if (StartsWithAlias(input, alias))
            {
                return true;
            }
        }

        return false;
    }

    private static bool StartsWithAlias(string input, string alias) =>
        (input.Length > alias.Length) && (input[alias.Length] == ' ') && input.StartsWith(alias, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether <paramref name="verb"/> is the STBY or STANDBY spelling, the two aliases that take the optional standby reason
    /// text.
    /// </summary>
    internal static bool TakesStandbyReason(string verb) =>
        (string.Equals(verb, "STBY", StringComparison.OrdinalIgnoreCase)) || (string.Equals(verb, "STANDBY", StringComparison.OrdinalIgnoreCase));

    private static (BlockCondition Condition, string Remainder)? ParseLvCondition(string input)
    {
        // "LV 050 FH 090" → condition=LevelCondition(5000), remainder="FH 090"
        string[] parts = input.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
        {
            _lastBlockFailure = "LV requires altitude and a command";
            return null;
        }

        // parts[0] = "LV", parts[1] = altitude (numeric or AGL), parts[2..] = remaining
        int? altitude = AltitudeResolver.Resolve(parts[1]);
        if (altitude is null)
        {
            _lastBlockFailure = $"invalid LV altitude '{parts[1]}'";
            return null;
        }

        string remainder = string.Join(' ', parts.Skip(2));
        return (new LevelCondition(altitude.Value), remainder);
    }

    private static (BlockCondition Condition, string Remainder)? ParseAtCondition(string input, FixResolutionContext ctx)
    {
        // "AT 5000 CM 190" → LevelCondition(5000), remainder="CM 190"
        // "AT SUNOL FH 090" → AtFixCondition(SUNOL, lat, lon), remainder="FH 090"
        // "AT BRIXX"        → AtFixCondition(BRIXX, lat, lon), remainder=""
        // "AT $5 ..."       → AtGroundEntityCondition(Spot, "5")
        // "AT @TERM2 ..."   → AtGroundEntityCondition(Parking, "TERM2")
        // "AT A/B ..."      → AtGroundEntityCondition(Intersection, "A", "B")
        // "AT A ..."        → bare token, falls through to taxiway after fix lookup misses
        string[] parts = input.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            _lastBlockFailure = "AT requires a fix name, ground entity, or altitude";
            return null;
        }

        string? shapeFailure = AtConditionTokenShapeFailure(parts[1], out string token);
        if (shapeFailure is not null)
        {
            _lastBlockFailure = $"AT {shapeFailure}";
            return null;
        }

        string remainder = parts.Length >= 3 ? string.Join(' ', parts.Skip(2)) : "";

        // Sigil-prefixed ground entities — resolved layout-side in CommandDispatcher.
        if (token.StartsWith('$'))
        {
            return (new AtGroundEntityCondition(GroundEntityKind.Spot, token[1..]), remainder);
        }

        if (token.StartsWith('@'))
        {
            return (new AtGroundEntityCondition(GroundEntityKind.Parking, token[1..]), remainder);
        }

        if (token.Contains('/'))
        {
            string[] pair = token.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return (new AtGroundEntityCondition(GroundEntityKind.Intersection, pair[0], pair[1]), remainder);
        }

        // Try altitude — "AT 5000 ..." means "when reaching altitude 5000".
        // Bare digits stay altitudes; numeric spot names (e.g. SFO "5") require the $ sigil.
        int? altitude = AltitudeResolver.Resolve(token);
        if (altitude is not null)
        {
            return (new LevelCondition(altitude.Value), remainder);
        }

        // Try direct airborne-fix lookup. Wins over taxiway on collision so all existing
        // AT <fix> behavior is preserved unchanged.
        NavigationDatabase navDb = NavigationDatabase.Instance;
        (double Lat, double Lon)? pos = navDb.GetFixPosition(token, ctx);
        if (pos is not null)
        {
            return (new AtFixCondition(token, pos.Value.Lat, pos.Value.Lon), remainder);
        }

        // Try FRD parse — only succeeds if the embedded fix name resolves.
        (string Fix, int? Radial, int? Distance)? parsed = FrdResolver.ParseFrd(token);
        if (parsed is { Radial: not null } frdWithRadial)
        {
            (string? fixName, int? radial, int? distance) = frdWithRadial;
            (double Lat, double Lon)? fixPos = navDb.GetFixPosition(fixName, ctx);
            if (NavaidCapabilities.TypedFrdRefusal(navDb, token, ctx) is { } refusal)
            {
                _lastBlockFailure = refusal;
                return null;
            }

            if (fixPos is not null)
            {
                return (new AtFixCondition(fixName, fixPos.Value.Lat, fixPos.Value.Lon, radial, distance), remainder);
            }

            _lastBlockFailure = $"fix '{fixName}' not found (from FRD '{token}')";
            return null;
        }

        return AtTaxiwayCondition(token, remainder);
    }

    /// <summary>
    /// The final fallback of an <c>AT</c> condition: a taxiway name, whose existence on the layout
    /// CommandDispatcher.ConvertCondition verifies (the parser stays layout-stateless). A route-fix alias is none: what a
    /// condition waits for is picked when the line is sent, so one still standing here is refused.
    /// </summary>
    private static (BlockCondition Condition, string Remainder)? AtTaxiwayCondition(string token, string remainder)
    {
        if (token.StartsWith('&'))
        {
            _lastBlockFailure = $"AT takes a fix, not {token}";
            return null;
        }

        return (new AtGroundEntityCondition(GroundEntityKind.Taxiway, token), remainder);
    }

    /// <summary>
    /// The shape check of an <c>AT</c> condition token that needs no navdata, shared by the server's
    /// <see cref="ParseAtCondition"/> and the client's pre-send canonicalizer so both refuse the same
    /// tokens with the same words. <paramref name="token"/> is the raw token uppercased with a trailing
    /// <c>,</c> dropped (<c>AT BRIXX,</c> is <c>AT BRIXX</c>). Returns the failure without the leading
    /// <c>AT</c> — no token left, an empty <c>$</c> spot or <c>@</c> parking name, or an intersection
    /// that is not two distinct taxiways — or null.
    /// </summary>
    internal static string? AtConditionTokenShapeFailure(string rawToken, out string token)
    {
        token = rawToken.TrimEnd(',').ToUpperInvariant();
        return token switch
        {
            "" => "requires a fix name, ground entity, or altitude",
            "$" => "$ requires a spot name",
            "@" => "@ requires a parking name",
            _ when token.StartsWith('$') || token.StartsWith('@') => null,
            _ when token.Contains('/') => AtIntersectionShapeFailure(token),
            _ => null,
        };
    }

    private static string? AtIntersectionShapeFailure(string token)
    {
        string[] pair = token.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (pair.Length != 2)
        {
            return $"intersection requires two taxiway names separated by '/' (got '{token}')";
        }

        return string.Equals(pair[0], pair[1], StringComparison.OrdinalIgnoreCase)
            ? $"intersection requires two distinct taxiways (got '{token}')"
            : null;
    }

    internal static bool IsGiveWayConditionVerb(string token)
    {
        return (CommandRegistry.IsAliasFor(Taxi, token))
            || (CommandRegistry.IsAliasFor(AssignRunway, token))
            || (CommandRegistry.IsAliasFor(Pushback, token))
            || (CommandRegistry.IsAliasFor(ForcedPushback, token))
            || (CommandRegistry.IsAliasFor(PushbackPast, token))
            || (CommandRegistry.IsAliasFor(FollowGround, token));
    }

    private static (BlockCondition Condition, string Remainder)? ParseGiveWayCondition(string input)
    {
        // "GIVEWAY SWA5456 TAXI T U W" → condition=GiveWayCondition(SWA5456), remainder="TAXI T U W"
        string[] parts = input.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
        {
            _lastBlockFailure = "GIVEWAY requires callsign and a command";
            return null;
        }

        string targetCallsign = parts[1].ToUpperInvariant();
        string remainder = string.Join(' ', parts.Skip(2));
        return (new GiveWayCondition(targetCallsign), remainder);
    }

    /// <summary>
    /// Parses a single command string. Extended to support DCT verb. A command holding a flown-route alias the parse accepts
    /// (<see cref="FixResolutionContext.AcceptsFlownAliases"/>) keeps its text (<see cref="ParsedCommand.AliasText"/>).
    /// </summary>
    public static PR Parse(string input, string? aircraftRoute = null, FixResolutionContext ctx = default)
    {
        PR result = ParseCommand(input, aircraftRoute, ctx);
        return (ctx.AcceptsFlownAliases && (result.Value is { } command) && (RouteFixAliasText.FirstFlownAlias(input) is not null))
            ? PR.Ok(command with { AliasText = input.Trim() })
            : result;
    }

    private static PR ParseCommand(string input, string? aircraftRoute, FixResolutionContext ctx)
    {
        string trimmed = input.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return PR.Fail("empty command");
        }

        // T{n}L/T{n}R concatenated relative turns (e.g. T30L → LeftTurnCommand(30))
        string upper = trimmed.ToUpperInvariant();
        if (upper.Length >= 3 && upper[0] == 'T' && char.IsDigit(upper[1]) && upper[^1] is 'L' or 'R' && int.TryParse(upper[1..^1], out int relDeg))
        {
            return PR.Ok(upper[^1] == 'L' ? new LeftTurnCommand(relDeg) : new RightTurnCommand(relDeg));
        }

        string[] parts = trimmed.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        string verb = parts[0].ToUpperInvariant();
        string? arg = parts.Length > 1 ? parts[1].Trim() : null;

        // Legacy merged forms not in registry
        switch (verb)
        {
            case "CTOMRT":
                return DepartureCommandParser.ParseCtoArg("MRT" + (arg is not null ? " " + arg : ""), ctx);
            case "CTOMLT":
                return DepartureCommandParser.ParseCtoArg("MLT" + (arg is not null ? " " + arg : ""), ctx);
            case "CTORH" when arg is null:
                return PR.Ok(new ClearedForTakeoffCommand(new RunwayHeadingDeparture()));
            case "GAMRT" when arg is null:
                return PR.Ok(new GoAroundCommand(null, null, PatternDirection.Right, RunwayHeading: false));
            case "GAMLT" when arg is null:
                return PR.Ok(new GoAroundCommand(null, null, PatternDirection.Left, RunwayHeading: false));
            case "T" when arg is not null:
                return ParseTurnWithDirection(arg);
        }

        // RWY {runway} [TAXI] {path} → rewrite to Taxi command
        if (verb == "RWY" && arg is not null)
        {
            string? rewritten = RewriteRwyToTaxiArg(arg);
            if (rewritten is not null)
            {
                return ParseByType(Taxi, rewritten, aircraftRoute, trimmed, ctx);
            }
        }

        // Resolve alias → CanonicalCommandType via registry
        if (!CommandRegistry.AliasToCanonicType.TryGetValue(verb, out CanonicalCommandType type))
        {
            return TryConcatenation(upper);
        }

        // Only STBY and STANDBY take the optional reason text; ROGER and RGR stay bare, refused as an unsupported command.
        if ((type == AcknowledgePilotContact) && (arg is not null))
        {
            return TakesStandbyReason(verb) ? PR.Ok(new AcknowledgePilotContactCommand { Reason = arg }) : PR.Ok(new UnsupportedCommand(trimmed));
        }

        PR result = ParseByType(type, arg, aircraftRoute, trimmed, ctx);
        if (!result.IsSuccess)
        {
            string expected = CommandRegistry.RenderSignature(type);
            return PR.Fail($"\"{verb}\" {result.Reason} — expected: {expected}");
        }
        return result;
    }

    private static PR ParseByType(CanonicalCommandType type, string? arg, string? aircraftRoute, string rawInput, FixResolutionContext ctx)
    {
        return type switch
        {
            // Heading
            FlyHeading => ParseFlyHeading(arg),
            TurnLeft => ParseHeading(arg, h => new TurnLeftCommand(new MagneticHeading(h))),
            TurnRight => ParseHeading(arg, h => new TurnRightCommand(new MagneticHeading(h))),
            RelativeLeft => ParseDegrees(arg, d => new LeftTurnCommand(d)),
            RelativeRight => ParseDegrees(arg, d => new RightTurnCommand(d)),
            FlyPresentHeading when arg is null => PR.Ok(new FlyPresentHeadingCommand()),
            // Altitude / Speed
            ClimbMaintain => ParseClimbMaintain(arg),
            DescendMaintain => ParseAltitude(arg, a => new DescendMaintainCommand(a)),
            PresentAltitude when arg is null => PR.Ok(new MaintainPresentAltitudeCommand()),
            PresentAltitude => PR.Fail("takes no argument"),
            Speed => ParseSpeed(arg),
            ForceSpeedFinal => ParseSpeed(arg, force: true),
            ResumeNormalSpeed when arg is null => PR.Ok(new ResumeNormalSpeedCommand()),
            ResumePublishedSpeed when arg is null => PR.Ok(new ResumePublishedSpeedCommand()),
            ReduceToFinalApproachSpeed when arg is null => PR.Ok(new ReduceToFinalApproachSpeedCommand()),
            DeleteSpeedRestrictions when arg is null => PR.Ok(new DeleteSpeedRestrictionsCommand()),
            Expedite => ParseExpedite(arg),
            NormalRate when arg is null => PR.Ok(new NormalRateCommand()),
            Mach when arg is not null => ParseMach(arg),
            SpeedMax when arg is null => PR.Ok(new SpeedMaxCommand()),
            // Force commands
            ForceHeading => ParseHeading(arg, h => new ForceHeadingCommand(new MagneticHeading(h))),
            ForceAltitude => ParseAltitude(arg, a => new ForceAltitudeCommand(a)),
            ForceSpeed => ParseForceSpeed(arg),
            Warp => ParseWarp(arg, ctx),
            WarpGround when arg is not null => ParseWarpGround(arg),
            // Transponder
            Squawk => ParseSquawkOrReset(arg),
            SquawkVfr when arg is null or "1200" => PR.Ok(new SquawkVfrCommand()),
            SquawkNormal when arg is null => PR.Ok(new SquawkNormalCommand()),
            SquawkStandby when arg is null => PR.Ok(new SquawkStandbyCommand()),
            Ident when arg is null => PR.Ok(new IdentCommand()),
            RandomSquawk when arg is null => PR.Ok(new RandomSquawkCommand()),
            SquawkAll when arg is null => PR.Ok(new SquawkAllCommand()),
            SquawkNormalAll when arg is null => PR.Ok(new SquawkNormalAllCommand()),
            SquawkStandbyAll when arg is null => PR.Ok(new SquawkStandbyAllCommand()),
            // Navigation
            DirectTo => ParseDirectTo(arg, aircraftRoute, ctx),
            ForceDirectTo => ParseForceDirectTo(arg, aircraftRoute, ctx),
            AppendDirectTo => ParseAppendDirectTo(arg, aircraftRoute, ctx),
            AppendForceDirectTo => ParseAppendForceDirectTo(arg, aircraftRoute, ctx),
            TurnLeftDirectTo => ParseTurnDirectTo(arg, aircraftRoute, TurnDirection.Left, ctx),
            TurnRightDirectTo => ParseTurnDirectTo(arg, aircraftRoute, TurnDirection.Right, ctx),
            OnCourse when arg is null => PR.Ok(new ProceedOnCourseCommand()),
            // Sim control
            Delete when arg is null => PR.Ok(new DeleteCommand()),
            Assume when arg is null => PR.Ok(new AssumeCommand()),
            Unassume when arg is null => PR.Ok(new UnassumeCommand()),
            CancelAutoDelete when arg is null => PR.Ok(new CancelAutoDeleteCommand()),
            Pause when arg is null => PR.Ok(new PauseCommand()),
            Unpause when arg is null => PR.Ok(new UnpauseCommand()),
            SimRate => ParseInt(arg, r => new SimRateCommand(r)),
            SetTurnRate => ParseTurnRate(arg),
            Wait => ParseWaitSeconds(arg),
            WaitDistance => ParseWaitDistance(arg),
            CanonicalCommandType.Timer => ParseTimer(arg),
            CanonicalCommandType.Bookmark => ParseBookmark(arg),
            CanonicalCommandType.Flag => ParseFlag(arg),
            SpawnNow when arg is null => PR.Ok(new SpawnNowCommand()),
            SpawnDelay => ParseInt(arg, s => new SpawnDelayCommand(s)),
            HoldForRelease when arg is { Length: > 0 } => PR.Ok(new HoldForReleaseCommand(arg.Trim().ToUpperInvariant())),
            HoldForRelease => PR.Fail("HFR requires an airport"),
            DisarmHoldForRelease => ParseDisarmHoldForRelease(arg),
            ReleaseDeparture => ParseRelease(arg),
            CanonicalCommandType.ActiveRunways => ParseActiveRunways(arg),
            Cfr => ParseCfr(arg),
            Add when arg is not null => PR.Ok(new AddAircraftCommand(arg)),
            // Tower
            LineUpAndWait => DepartureCommandParser.ParseLuawArg(arg),
            ClearedForTakeoff => DepartureCommandParser.ParseCtoArg(arg, ctx),
            CancelTakeoffClearance when arg is null => PR.Ok(new CancelTakeoffClearanceCommand()),
            GoAround => ParseGoAround(arg),
            ClearedToLand => ParseClearedToLand(arg),
            LandAndHoldShort when arg is not null => PR.Ok(new LandAndHoldShortCommand(arg.Trim().ToUpperInvariant())),
            CancelLandingClearance when arg is null => PR.Ok(new CancelLandingClearanceCommand()),
            ForceLanding when arg is null => PR.Ok(new ForceLandingCommand()),
            // Pattern
            EnterLeftDownwind => DepartureCommandParser.ParsePatternDownwindEntry(arg, right: false),
            EnterRightDownwind => DepartureCommandParser.ParsePatternDownwindEntry(arg, right: true),
            EnterLeftCrosswind => DepartureCommandParser.ParsePatternRunwayEntry(arg, rwy => new EnterLeftCrosswindCommand(rwy)),
            EnterRightCrosswind => DepartureCommandParser.ParsePatternRunwayEntry(arg, rwy => new EnterRightCrosswindCommand(rwy)),
            EnterLeftBase => DepartureCommandParser.ParsePatternBaseEntry(arg),
            EnterRightBase => DepartureCommandParser.ParsePatternBaseEntry(arg, right: true),
            EnterFinal => DepartureCommandParser.ParsePatternRunwayEntry(arg, rwy => new EnterFinalCommand(rwy)),
            MakeLeftTraffic => ParseMakeTraffic(arg, PatternDirection.Left),
            MakeRightTraffic => ParseMakeTraffic(arg, PatternDirection.Right),
            TurnCrosswind when arg is null => PR.Ok(new TurnCrosswindCommand()),
            TurnDownwind when arg is null => PR.Ok(new TurnDownwindCommand()),
            TurnBase when arg is null => PR.Ok(new TurnBaseCommand()),
            ExtendPattern => ParseExtendPattern(arg),
            MakeShortApproach when arg is null => PR.Ok(new MakeShortApproachCommand()),
            MakeNormalApproach when arg is null => PR.Ok(new MakeNormalApproachCommand()),
            Cancel270 when arg is null => PR.Ok(new Cancel270Command()),
            CancelAltitudeRestriction when arg is null => PR.Ok(new CancelAltitudeRestrictionCommand()),
            PatternSize when arg is not null => PR.Ok(ParsePatternSize(arg)),
            MakeLeftSTurns => PR.Ok(ParseSTurns(arg, TurnDirection.Left)),
            MakeRightSTurns => PR.Ok(ParseSTurns(arg, TurnDirection.Right)),
            OffsetLeftPattern => PR.Ok(ParseOffsetPattern(arg, TurnDirection.Left)),
            OffsetRightPattern => PR.Ok(ParseOffsetPattern(arg, TurnDirection.Right)),
            Plan270 when arg is null => PR.Ok(new Plan270Command()),
            MakeLeft360 when arg is null => PR.Ok(new MakeLeft360Command()),
            MakeRight360 when arg is null => PR.Ok(new MakeRight360Command()),
            MakeLeft270 when arg is null => PR.Ok(new MakeLeft270Command()),
            MakeRight270 when arg is null => PR.Ok(new MakeRight270Command()),
            CircleAirport when arg is null => PR.Ok(new CircleAirportCommand()),
            // Option / special ops (all accept optional MLT/MRT for traffic direction)
            TouchAndGo => ParseTouchAndGo(arg),
            StopAndGo => ParseOptionWithDirection(
                arg,
                "SG",
                (dir, rwy, alt, altText) => new StopAndGoCommand(dir, rwy, alt) { PatternAltitudeText = altText }
            ),
            LowApproach => ParseLowApproach(arg),
            ClearedForOption => ParseOptionWithDirection(
                arg,
                "COPT",
                (dir, rwy, alt, altText) => new ClearedForOptionCommand(dir, rwy, alt) { PatternAltitudeText = altText }
            ),
            // Hold
            HoldPresentPosition360Left when arg is null => PR.Ok(new HoldPresentPosition360Command(TurnDirection.Left)),
            HoldPresentPosition360Right when arg is null => PR.Ok(new HoldPresentPosition360Command(TurnDirection.Right)),
            HoldPresentPositionHover when arg is null => PR.Ok(new HoldPresentPositionHoverCommand()),
            HoldAtFixLeft => ParseHoldAtFix(arg, TurnDirection.Left, ctx),
            HoldAtFixRight => ParseHoldAtFix(arg, TurnDirection.Right, ctx),
            HoldAtFixHover => ParseHoldAtFixHover(arg, ctx),
            // Helicopter
            AirTaxi => PR.Ok(ParseAirTaxi(arg)),
            Land when arg is not null => ParseLand(arg),
            ClearedTakeoffPresent => DepartureCommandParser.ParseCtoppArg(arg, ctx),
            // Ground — HOLD is overloaded: bare = HoldPosition, with args = HoldingPattern
            Pushback => GroundCommandParser.ParsePushback(arg, forced: false),
            PushbackMulti => GroundCommandParser.ParsePushbackMulti(arg, forced: false),
            ForcedPushback => GroundCommandParser.ParsePushback(arg, forced: true),
            ForcedPushbackMulti => GroundCommandParser.ParsePushbackMulti(arg, forced: true),
            PushbackPast => GroundCommandParser.ParsePushbackPast(arg),
            Taxi => GroundCommandParser.ParseTaxi(arg),
            AssignRunway => GroundCommandParser.ParseRwyTaxi(arg),
            HoldPosition when arg is null => PR.Ok(new HoldPositionCommand()),
            HoldPosition when arg is not null => ApproachCommandParser.ParseHold(arg, ctx),
            Resume => GroundCommandParser.ParseResume(arg),
            CrossRunway => GroundCommandParser.ParseCross(arg),
            HoldShort => GroundCommandParser.ParseHoldShort(arg),
            Follow => ParseFollowAirborne(arg, force: false),
            FollowForce => ParseFollowAirborne(arg, force: true),
            FollowGround => GroundCommandParser.ParseFollowGround(arg),
            GiveWay => GroundCommandParser.ParseGiveWay(arg),
            TaxiAll => GroundCommandParser.ParseTaxiAll(arg),
            TaxiAuto => GroundCommandParser.ParseTaxiAuto(arg),
            ReRouteTaxi => GroundCommandParser.ParseReRouteTaxi(arg),
            TaxiToParking => GroundCommandParser.ParseTaxiToParking(arg),
            BreakConflict when arg is null => PR.Ok(new BreakConflictCommand()),
            ClearRunway when arg is null => PR.Ok(new ClearRunwayCommand()),
            CanonicalCommandType.Go when arg is null => PR.Ok(new GoCommand()),
            ExitLeft => GroundCommandParser.ParseExitLeft(arg),
            ExitRight => GroundCommandParser.ParseExitRight(arg),
            ExitTaxiway when arg is not null => GroundCommandParser.ParseExitTaxiway(arg),
            // Approach
            ExpectApproach => ParseExpectApproach(arg),
            ClearedApproach => ApproachCommandParser.ParseCapp(arg, false, ctx),
            ClearedApproachForce => ApproachCommandParser.ParseCapp(arg, true, ctx),
            ClearedApproachStraightIn => ApproachCommandParser.ParseCappSi(arg),
            JoinApproach => ApproachCommandParser.ParseJapp(arg, false),
            JoinApproachForce => ApproachCommandParser.ParseJapp(arg, true),
            JoinApproachStraightIn => ApproachCommandParser.ParseJappSi(arg),
            JoinFinalApproachCourse => ApproachCommandParser.ParseJfac(arg),
            JoinStar => ApproachCommandParser.ParseJarr(arg),
            JoinAirway => ApproachCommandParser.ParseJawy(arg),
            ClearedIntoMilitaryRoute => MilitaryRouteCommandParser.ParseClearedInto(arg),
            MaintainMilitaryRouteAltitudes => MilitaryRouteCommandParser.ParseMaintainRouteAltitudes(arg),
            ClearedOutOfMilitaryRoute => MilitaryRouteCommandParser.ParseClearedOutOf(arg),
            SayExitFixEstimate => MilitaryRouteCommandParser.ParseSayExitFixEstimate(arg),
            ClearedToConductRefueling => MilitaryRouteCommandParser.ParseClearedToConductRefueling(arg),
            JoinRadialOutbound => ApproachCommandParser.ParseJrado(arg, ctx),
            JoinRadialInbound => ApproachCommandParser.ParseJradi(arg, ctx),
            HoldingPattern => ApproachCommandParser.ParseHold(arg, ctx),
            PositionTurnAltitudeClearance => ApproachCommandParser.ParsePtac(arg, forced: false),
            PositionTurnAltitudeClearanceForce => ApproachCommandParser.ParsePtac(arg, forced: true),
            ClimbVia => ApproachCommandParser.ParseCvia(arg),
            DescendVia => ApproachCommandParser.ParseDvia(arg, ctx),
            DescendViaExceptSpeed => ApproachCommandParser.ParseDvxm(arg, ctx),
            CrossFix => ApproachCommandParser.ParseCfix(arg, ctx),
            DepartFix => ApproachCommandParser.ParseDepart(arg, ctx),
            ListApproaches => PR.Ok(ApproachCommandParser.ParseApps(arg)),
            ClearedVisualApproach => ApproachCommandParser.ParseCva(arg, force: false),
            ClearedVisualApproachForce => ApproachCommandParser.ParseCva(arg, force: true),
            ReportFieldInSight => ParseReportFieldInSight(arg),
            ReportFieldInSightForced when arg is null => PR.Ok(new ReportFieldInSightForcedCommand()),
            ReportTrafficInSight => ParseReportTrafficInSight(arg),
            ReportTrafficInSightForced => PR.Ok(new ReportTrafficInSightForcedCommand(arg?.Trim().ToUpperInvariant())),
            SafetyAlert => ParseSafetyAlert(arg),
            WakeAdvisory when arg is null => PR.Ok(new WakeAdvisoryCommand()),
            // Track operations
            SetActivePosition => ParseTcpArg(arg, tcp => new SetActivePositionCommand(tcp)),
            TrackAircraft => PR.Ok(new TrackAircraftCommand(arg?.Trim().ToUpperInvariant())),
            DropTrack when arg is null => PR.Ok(new DropTrackCommand()),
            InitiateHandoff when arg is null => PR.Ok(new InitiateHandoffCommand(null)),
            InitiateHandoff => ParseTcpArg(arg, tcp => new InitiateHandoffCommand(tcp)),
            ForceHandoff => ParseTcpArg(arg, tcp => new ForceHandoffCommand(tcp)),
            AcceptHandoff => PR.Ok(new AcceptHandoffCommand(arg?.Trim().ToUpperInvariant())),
            CancelHandoff when arg is null => PR.Ok(new CancelHandoffCommand()),
            CanonicalCommandType.Contact when string.IsNullOrWhiteSpace(arg) => PR.Ok(new ContactCommand(null)),
            CanonicalCommandType.Contact => PR.Ok(new ContactCommand(arg.Trim().ToUpperInvariant())),
            CanonicalCommandType.Monitor when string.IsNullOrWhiteSpace(arg) => PR.Ok(new MonitorCommand(null)),
            CanonicalCommandType.Monitor => PR.Ok(new MonitorCommand(arg.Trim().ToUpperInvariant())),
            CanonicalCommandType.FrequencyChangeApproved when arg is null => PR.Ok(new FrequencyChangeApprovedCommand()),
            CanonicalCommandType.ClearedBravoAirspace when arg is null => PR.Ok(new ClearedBravoAirspaceCommand()),
            CanonicalCommandType.RemainOutsideBravo when string.IsNullOrWhiteSpace(arg) => PR.Ok(new RemainOutsideBravoCommand(null)),
            CanonicalCommandType.RemainOutsideBravo
                when (int.TryParse(arg.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int minutes)) && (minutes is >= 1 and <= 60) =>
                PR.Ok(new RemainOutsideBravoCommand(minutes)),
            CanonicalCommandType.RemainOutsideBravo => PR.Fail("RMOB takes the minutes to expect clearance, 1 to 60"),
            CanonicalCommandType.AcknowledgePilotContact when arg is null => PR.Ok(new AcknowledgePilotContactCommand()),
            CanonicalCommandType.SayAgain when arg is null => PR.Ok(new SayAgainCommand(false)),
            CanonicalCommandType.SayAgain when string.Equals(arg.Trim(), "CS", StringComparison.OrdinalIgnoreCase) => PR.Ok(
                new SayAgainCommand(true)
            ),
            CanonicalCommandType.SayAgain => PR.Fail("AGAIN takes no argument, or CS for the callsign only"),
            CanonicalCommandType.SayAgainUnaddressed when arg is null => PR.Ok(new SayAgainUnaddressedCommand(false)),
            CanonicalCommandType.SayAgainUnaddressed when string.Equals(arg.Trim(), "CS", StringComparison.OrdinalIgnoreCase) => PR.Ok(
                new SayAgainUnaddressedCommand(true)
            ),
            CanonicalCommandType.SayAgainUnaddressed => PR.Fail("AGAINU takes no argument, or CS for the callsign only"),
            CanonicalCommandType.SayStandByUnaddressed when arg is null => PR.Ok(new SayStandByUnaddressedCommand()),
            CanonicalCommandType.SayStandByUnaddressed => PR.Fail("STBYU takes no argument"),
            AcceptAllHandoffs when arg is null => PR.Ok(new AcceptAllHandoffsCommand()),
            InitiateHandoffAll => ParseTcpArg(arg, tcp => new InitiateHandoffAllCommand(tcp)),
            PointOut => PR.Ok(new PointOutCommand(arg?.Trim().ToUpperInvariant())),
            Acknowledge when arg is null => PR.Ok(new AcknowledgeCommand()),
            RejectPointout when arg is null => PR.Ok(new RejectPointoutCommand()),
            RetractPointout when arg is null => PR.Ok(new RetractPointoutCommand()),
            ConvertPointout when arg is null => PR.Ok(new ConvertPointoutCommand()),
            ForceQuicklook when arg is not null => PR.Ok(
                new ForceQuicklookCommand([.. arg.Trim().ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)])
            ),
            ForceQuicklook => PR.Fail("FQL requires one or more TCP codes"),
            ForceQuicklookClear when arg is not null && !arg.Trim().Contains(' ') => PR.Ok(
                new ForceQuicklookClearCommand(arg.Trim().ToUpperInvariant())
            ),
            ForceQuicklookClear => PR.Fail("FQLCLR requires a single TCP code"),
            AcknowledgeConflictAlert when arg is null => PR.Ok(new AcknowledgeConflictAlertCommand()),
            InhibitConflictAlert when arg is null => PR.Ok(new InhibitConflictAlertCommand()),
            SuppressConflictAlert when arg is not null && !arg.Contains(' ') => PR.Ok(
                new SuppressConflictAlertCommand(arg.Trim().ToUpperInvariant())
            ),
            InhibitDuplicateBeacon when arg is null => PR.Ok(new InhibitDuplicateBeaconCommand()),
            PilotReportedAltitude when IsZeroAltitude(arg) => PR.Ok(new PilotReportedAltitudeCommand(0)),
            PilotReportedAltitude => ParseAltitudeHundreds(arg, h => new PilotReportedAltitudeCommand(h)),
            LeaderDirection when arg is not null && int.TryParse(arg.Trim(), out int ldr) && ldr >= 1 && ldr <= 9 => PR.Ok(
                new LeaderDirectionCommand(ldr)
            ),
            LeaderDirection => PR.Fail("leader direction must be 1-9"),
            JRing when arg is null => PR.Ok(new JRingCommand(false, null)),
            JRing => ParseTpaSize(arg, size => new JRingCommand(true, size)),
            Cone when arg is null => PR.Ok(new ConeCommand(false, null)),
            Cone => ParseTpaSize(arg, size => new ConeCommand(true, size)),
            GhostTrack when arg is not null => ParseGhostTrackArg(arg),
            RepositionToLocation when arg is not null => ParseRepositionToLocationArg(arg),
            RepositionMove when arg is not null => ParseRepositionMoveArg(arg),
            // Data operations
            Annotate when arg is not null => ParseStripAnnotate(arg),
            StripMove when arg is not null => ParseStripMove(arg),
            StripScan when arg is not null => ParseStripScan(arg),
            StripDelete => ParseStripDelete(arg),
            StripOffset => ParseStripOffset(arg),
            HalfStripCreate when arg is not null => ParseHalfStripCreate(arg),
            HalfStripAmend => ParseHalfStripMutate(arg ?? "", isDelete: false),
            HalfStripDelete => ParseHalfStripMutate(arg ?? "", isDelete: true),
            HalfStripMove when arg is not null => ParseHalfStripMove(arg),
            HalfStripOffset => ParseHalfStripOffsetOrSlide(arg ?? "", isSlide: false),
            HalfStripSlide => ParseHalfStripOffsetOrSlide(arg ?? "", isSlide: true),
            SeparatorCreate when arg is not null => ParseSeparatorCreate(arg),
            SeparatorDelete when arg is not null => ParseSeparatorDelete(arg),
            SeparatorEdit when arg is not null => ParseSeparatorEdit(arg),
            SeparatorMove when arg is not null => ParseSeparatorMove(arg),
            RackSort when arg is not null => ParseRackSort(arg),
            BlankCreate => PR.Ok(new BlankCreateCommand(SplitWhitespace(arg ?? ""))),
            BlankDelete when arg is not null => ParseBlankDelete(arg),
            BlankMove when arg is not null => ParseBlankMove(arg),
            // vTDLS — the first four are callsign-prefixed verbs.
            // TDLSQ / TDLSW / TDLSDUMP take no args; TDLSS carries nine positional fields
            // separated by '|' (empty between two '|' means null for that field).
            // TDLSOPS is global — it targets a facility, not an aircraft.
            TdlsQueue when arg is null => PR.Ok(new TdlsQueueCommand()),
            TdlsSend when arg is not null => ParseTdlsSend(arg),
            TdlsWilco when arg is null => PR.Ok(new TdlsWilcoCommand()),
            TdlsDump when arg is null => PR.Ok(new TdlsDumpCommand()),
            TdlsOpsConfig => ParseTdlsOpsConfig(arg ?? ""),
            Scratchpad1 when arg is null => PR.Ok(new Scratchpad1Command("")),
            Scratchpad1 => PR.Ok(new Scratchpad1Command(arg!.Trim().ToUpperInvariant())),
            Scratchpad2 when arg is null => PR.Ok(new Scratchpad2Command("")),
            Scratchpad2 => PR.Ok(new Scratchpad2Command(arg!.Trim().ToUpperInvariant())),
            // ASDE-X display overrides — empty arg clears the override.
            AsdexScratchpad1 => PR.Ok(new AsdexEditCommand(AsdexEditField.Scratchpad1, arg?.Trim().ToUpperInvariant() ?? "")),
            AsdexScratchpad2 => PR.Ok(new AsdexEditCommand(AsdexEditField.Scratchpad2, arg?.Trim().ToUpperInvariant() ?? "")),
            AsdexCallsign => PR.Ok(new AsdexEditCommand(AsdexEditField.Callsign, arg?.Trim().ToUpperInvariant() ?? "")),
            AsdexBeaconCode => PR.Ok(new AsdexEditCommand(AsdexEditField.BeaconCode, arg?.Trim() ?? "")),
            AsdexCategory => PR.Ok(new AsdexEditCommand(AsdexEditField.Category, arg?.Trim().ToUpperInvariant() ?? "")),
            AsdexAircraftType => PR.Ok(new AsdexEditCommand(AsdexEditField.AircraftType, arg?.Trim().ToUpperInvariant() ?? "")),
            AsdexFix => PR.Ok(new AsdexEditCommand(AsdexEditField.Fix, arg?.Trim().ToUpperInvariant() ?? "")),
            // ASDE-X verb commands — no argument.
            AsdexTagTarget when arg is null => PR.Ok(new AsdexVerbCommand(AsdexVerb.Tag)),
            AsdexTerminate when arg is null => PR.Ok(new AsdexVerbCommand(AsdexVerb.Terminate)),
            AsdexSuspend when arg is null => PR.Ok(new AsdexVerbCommand(AsdexVerb.Suspend)),
            AsdexUnsuspend when arg is null => PR.Ok(new AsdexVerbCommand(AsdexVerb.Unsuspend)),
            AsdexInhibitAlerts when arg is null => PR.Ok(new AsdexVerbCommand(AsdexVerb.InhibitAlerts)),
            AsdexEnableAllAlerts when arg is null => PR.Ok(new AsdexEnableAllAlertsCommand()),
            TemporaryAltitude when arg is null => PR.Ok(new TemporaryAltitudeCommand(0)),
            TemporaryAltitude when int.TryParse(arg, out int taVal) && taVal == 0 => PR.Ok(new TemporaryAltitudeCommand(0)),
            TemporaryAltitude => ParseDataBlockAltitude(arg, rawInput, h => new TemporaryAltitudeCommand(h)),
            Cruise => ParseDataBlockAltitude(arg, rawInput, h => new CruiseCommand(h)),
            OnHandoff when arg is null => PR.Ok(new OnHandoffCommand()),
            // Broadcast
            Say when arg is not null => PR.Ok(new SayCommand(arg)),
            Report => ParseReport(arg),
            SaySpeed when arg is null => PR.Ok(new SaySpeedCommand()),
            SayMach when arg is null => PR.Ok(new SayMachCommand()),
            SayExpectedApproach when arg is null => PR.Ok(new SayExpectedApproachCommand()),
            SayAltitude when arg is null => PR.Ok(new SayAltitudeCommand()),
            SayHeading when arg is null => PR.Ok(new SayHeadingCommand()),
            SayPosition when arg is null => PR.Ok(new SayPositionCommand()),
            // Queue
            DeleteQueuedCommands when arg is null => PR.Ok(new DeleteQueuedCommand()),
            DeleteQueuedCommands => int.TryParse(arg, out int delAtBlock)
                ? PR.Ok(new DeleteQueuedCommand(delAtBlock))
                : PR.Fail($"invalid block number '{arg}'"),
            ShowQueuedCommands when arg is null => PR.Ok(new ShowQueuedCommand()),
            // Coordination
            CoordinationRelease => PR.Ok(new CoordinationReleaseCommand(arg?.Trim().ToUpperInvariant())),
            CoordinationHold => PR.Ok(ParseHoldArgs(arg)),
            CoordinationRecall => PR.Ok(new CoordinationRecallCommand(arg?.Trim().ToUpperInvariant())),
            CoordinationAcknowledge => PR.Ok(new CoordinationAcknowledgeCommand(arg?.Trim().ToUpperInvariant())),
            CoordinationAutoAck => ParseAutoAckArgs(arg),
            CoordinationDelete => PR.Ok(new CoordinationDeleteCommand(arg?.Trim().ToUpperInvariant())),
            CoordinationReorder => ParseReorderArgs(arg),
            CoordinationModify => ParseModifyArgs(arg),
            // Consolidation
            Consolidate => ParseConsolidate(arg, false),
            ConsolidateFull => ParseConsolidate(arg, true),
            Deconsolidate => ParseDeconsolidate(arg),
            // Flight plan
            ChangeDestination => ParseChangeDestination(arg),
            CreateFlightPlan => ParseCreateFlightPlan(arg, "IFR"),
            CreateVfrFlightPlan => ParseCreateFlightPlan(arg, "VFR"),
            CreateAbbreviatedFlightPlan => ParseAbbreviatedFlightPlan(arg),
            SetRemarks when arg is not null => PR.Ok(new SetRemarksCommand(arg)),
            // NOTE preserves case/spaces (freetext); a bare NOTE clears the note.
            Note when arg is null => PR.Ok(new NoteCommand("")),
            Note => PR.Ok(new NoteCommand(arg!)),
            CancelIfr when arg is null => PR.Ok(new CancelIfrCommand()),
            // Verbs with arg-required guards: return fail when arg missing (invalid usage)
            Mach
            or WarpGround
            or LandAndHoldShort
            or PatternSize
            or Land
            or ExitTaxiway
            or Annotate
            or StripMove
            or StripScan
            or HalfStripCreate
            or HalfStripMove
            or SeparatorCreate
            or SeparatorDelete
            or SeparatorEdit
            or SeparatorMove
            or RackSort
            or BlankDelete
            or BlankMove
            or TdlsSend
            or Say
            or SetRemarks
            or Add when arg is null => PR.Fail($"{type} requires an argument"),
            // Registry-known but not yet handled
            _ => PR.Ok(new UnsupportedCommand(rawInput)),
        };
    }

    /// <summary>
    /// Concatenation fallback: tries prefix-matching registry aliases when verb+digits
    /// are written without a space (e.g. FH270, CM240, SQ1234).
    /// </summary>
    private static PR TryConcatenation(string upperInput)
    {
        foreach ((string? alias, CanonicalCommandType type) in ConcatenationCandidates.Value)
        {
            if (!upperInput.StartsWith(alias, StringComparison.Ordinal))
            {
                continue;
            }

            string remainder = upperInput[alias.Length..];
            if (remainder.Length == 0)
            {
                continue;
            }

            bool isAltitudeCommand = type is ClimbMaintain or DescendMaintain;
            if (isAltitudeCommand ? !IsAltitudeArg(remainder) : !int.TryParse(remainder, out _))
            {
                continue;
            }

            // A concatenated argument is numeric (an altitude, heading or speed), never a fix name.
            return ParseByType(type, remainder, null, upperInput, FixResolutionContext.None);
        }

        return PR.Fail(
            $"unrecognized verb '{upperInput}' — type does not match any known command alias (try autocomplete or check the command reference)"
        );
    }

    private static readonly Lazy<List<(string Alias, CanonicalCommandType Type)>> ConcatenationCandidates = new(BuildConcatenationCandidates);

    private static List<(string Alias, CanonicalCommandType Type)> BuildConcatenationCandidates()
    {
        var candidates = new List<(string Alias, CanonicalCommandType Type)>();
        foreach (CommandDefinition def in CommandRegistry.All.Values)
        {
            if (def.ArgMode == ArgMode.None)
            {
                continue;
            }

            if (IsConcatenationExcluded(def.Type))
            {
                continue;
            }

            foreach (string alias in def.DefaultAliases)
            {
                candidates.Add((alias.ToUpperInvariant(), def.Type));
            }
        }

        candidates.Sort((a, b) => b.Alias.Length.CompareTo(a.Alias.Length));
        return candidates;
    }

    internal static bool IsConcatenationExcluded(CanonicalCommandType type)
    {
        return type
            is RelativeLeft
                or RelativeRight
                or Pause
                or Unpause
                or SimRate
                or Wait
                or WaitDistance
                or Add
                or DirectTo
                or AppendDirectTo
                or TurnLeftDirectTo
                or TurnRightDirectTo
                or HoldAtFixLeft
                or HoldAtFixRight
                or HoldAtFixHover
                or SpawnNow
                or SpawnDelay
                or HoldForRelease
                or DisarmHoldForRelease
                or ReleaseDeparture
                or CanonicalCommandType.ActiveRunways
                or Cfr
                or CanonicalCommandType.Timer
                or Taxi
                or CrossRunway
                or HoldShort
                or Follow
                or Say
                or AcknowledgePilotContact;
    }

    internal static bool IsAltitudeArg(string arg) => AltitudeResolver.IsAltitudeShape(arg);

    /// <summary>
    /// Rewrites "RWY {runway} [TAXI] {path}" to "{path} RWY {runway}" for Taxi command.
    /// </summary>
    internal static string? RewriteRwyToTaxiArg(string arg)
    {
        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 2)
        {
            return null;
        }

        string runway = tokens[0].ToUpperInvariant();
        int startIdx = 1;

        if (startIdx < tokens.Length && tokens[startIdx].Equals("TAXI", StringComparison.OrdinalIgnoreCase))
        {
            startIdx++;
        }

        if (startIdx >= tokens.Length)
        {
            return null;
        }

        string remaining = string.Join(" ", tokens[startIdx..]);
        return $"{remaining} RWY {runway}";
    }

    /// <summary>
    /// Parses RDH [listId] [text].
    /// </summary>
    private static CoordinationHoldCommand ParseHoldArgs(string? arg)
    {
        if (arg is null)
        {
            return new CoordinationHoldCommand(null, null);
        }

        string[] parts = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return new CoordinationHoldCommand(null, null);
        }

        string listId = parts[0].Trim().ToUpperInvariant();
        string? text = parts.Length > 1 ? parts[1].Trim() : null;
        return new CoordinationHoldCommand(listId, text);
    }

    /// <summary>
    /// Parses <c>RDTXT [/listId] text</c>. A leading <c>/token</c> names the list — a message never starts with a
    /// slash — so a list-qualified form round-trips through <see cref="CommandDescriber.DescribeCommand"/>.
    /// </summary>
    private static PR ParseModifyArgs(string? arg)
    {
        string[] tokens = (arg ?? "").Trim().ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string? listId = null;
        if ((tokens.Length > 0) && tokens[0].StartsWith('/') && (tokens[0].Length > 1))
        {
            listId = tokens[0][1..];
            tokens = tokens[1..];
        }

        if (tokens.Length == 0)
        {
            return PR.Fail("RDTXT requires the message text");
        }

        return PR.Ok(new CoordinationModifyCommand(listId, string.Join(' ', tokens)));
    }

    private static PR ParseAutoAckArgs(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("RDAUTO requires a coordination channel");
        }

        string[] tokens = arg.Trim().ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return tokens switch
        {
            [var listId] => PR.Ok(new CoordinationAutoAckCommand(listId, null)),
            [var listId, "ON"] => PR.Ok(new CoordinationAutoAckCommand(listId, true)),
            [var listId, "OFF"] => PR.Ok(new CoordinationAutoAckCommand(listId, false)),
            _ => PR.Fail("RDAUTO takes a channel and optionally ON or OFF"),
        };
    }

    private static PR ParseReorderArgs(string? arg)
    {
        string[] tokens = (arg ?? "").Trim().ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return tokens switch
        {
            [var pos] when int.TryParse(pos, out int n) && n >= 1 => PR.Ok(new CoordinationReorderCommand(null, n)),
            [var listId, var pos] when int.TryParse(pos, out int n) && n >= 1 => PR.Ok(new CoordinationReorderCommand(listId, n)),
            _ => PR.Fail("RDPOS requires [channel] and a line number"),
        };
    }

    private static PR ParseOptionalListId(string? arg, Func<string, ParsedCommand> factory)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("requires a list ID argument");
        }

        return PR.Ok(factory(arg.Trim().ToUpperInvariant()));
    }

    private static PR ParseTcpArg(string? arg, Func<string, ParsedCommand> factory)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("requires a TCP code argument");
        }

        return PR.Ok(factory(arg.Trim().ToUpperInvariant()));
    }

    /// <summary>A bare zero in any digit count ("0", "00", "000") is the clear form of a hundreds altitude.</summary>
    private static bool IsZeroAltitude(string? arg) => (arg is not null) && int.TryParse(arg.Trim(), out int v) && (v == 0);

    /// <summary>
    /// TA/TEMPALT/TEMP and CRUISE (YAAT names) read the altitude through <see cref="AltitudeResolver"/> and keep it in
    /// hundreds; QQ and QZ, ERAM's names for the same commands, keep ERAM's hundreds-only field
    /// (<see cref="ParseAltitudeHundreds"/>). The typed verb is the leading letters of <paramref name="rawInput"/>, so a
    /// concatenated <c>QQ120</c> is read as QQ.
    /// </summary>
    private static PR ParseDataBlockAltitude(string? arg, string rawInput, Func<int, ParsedCommand> factory)
    {
        string verb = string.Concat(rawInput.TrimStart().TakeWhile(char.IsAsciiLetter));
        bool eramName = verb.Equals("QQ", StringComparison.OrdinalIgnoreCase) || verb.Equals("QZ", StringComparison.OrdinalIgnoreCase);
        return eramName ? ParseAltitudeHundreds(arg, factory) : ParseSharedAltitudeHundreds(arg, factory);
    }

    /// <summary>
    /// The shared altitude (<see cref="AltitudeResolver.Resolve"/>: 50 = 5,000 ft, 5000 = 5,000 ft, KOAK+010) after ERAM's
    /// optional P prefix, in hundreds; a result that is not a whole hundred of feet is refused, since the field holds hundreds.
    /// </summary>
    private static PR ParseSharedAltitudeHundreds(string? arg, Func<int, ParsedCommand> factory)
    {
        if (arg is null)
        {
            return PR.Fail("requires an altitude argument");
        }

        if (AltitudeResolver.Resolve(StripEramPPrefix(arg)) is not { } feet)
        {
            return PR.Fail($"invalid altitude '{arg}'");
        }

        if ((feet % 100) != 0)
        {
            return PR.Fail("takes whole hundreds of feet (5000 or 50)");
        }

        return PR.Ok(factory(feet / 100));
    }

    /// <summary>Strips ERAM's P prefix (P110 → 110).</summary>
    private static string StripEramPPrefix(string arg) => ((arg.Length > 1) && (arg[0] is 'P' or 'p') && char.IsDigit(arg[1])) ? arg[1..] : arg;

    /// <summary>
    /// ERAM's hundreds-only altitude field (QQ, QZ, PRA), kept apart from <see cref="AltitudeResolver"/>: after the optional
    /// P prefix, a value under 1000 is hundreds and a larger one is feet truncated to hundreds (5050 → 50).
    /// </summary>
    private static PR ParseAltitudeHundreds(string? arg, Func<int, ParsedCommand> factory)
    {
        if (arg is null)
        {
            return PR.Fail("requires an altitude argument");
        }

        string cleaned = StripEramPPrefix(arg);
        if (!int.TryParse(cleaned, out int value) || value <= 0)
        {
            return PR.Fail($"invalid altitude '{arg}'");
        }

        // Accepts the hundreds shorthand (50 = 5000 ft) and feet (5000 = 5000 ft), but a feet value is truncated to
        // hundreds (5050 = 50), unlike AltitudeResolver, which TA and CRUISE use (ParseSharedAltitudeHundreds).
        int hundreds = value < 1000 ? value : value / 100;
        return PR.Ok(factory(hundreds));
    }

    /// <summary>Min/max TPA J-Ring radius / Cone length in nm (CRC allowable range 1-30 NM).</summary>
    private const double TpaSizeMinNm = 1.0;
    private const double TpaSizeMaxNm = 30.0;

    private static PR ParseTpaSize(string? arg, Func<double, ParsedCommand> factory)
    {
        if (arg is null || !double.TryParse(arg.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double size))
        {
            return PR.Fail("TPA size must be a number");
        }

        if (size < TpaSizeMinNm || size > TpaSizeMaxNm)
        {
            return PR.Fail($"TPA size must be {TpaSizeMinNm:0}-{TpaSizeMaxNm:0} NM");
        }

        return PR.Ok(factory(size));
    }

    private static PR ParseGhostTrackArg(string arg)
    {
        string[] parts = arg.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // GHOST callsign lat lon — exact position (CRC replay)
        if (
            parts.Length == 3
            && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double lat)
            && double.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double lon)
        )
        {
            return PR.Ok(new GhostTrackCommand(parts[0].ToUpperInvariant(), null, null, lat, lon));
        }

        return parts.Length switch
        {
            // GHOST callsign 28R (airport implied from scenario)
            2 => PR.Ok(new GhostTrackCommand(parts[0].ToUpperInvariant(), null, parts[1].ToUpperInvariant(), null, null)),
            // GHOST callsign KOAK 28R
            3 => PR.Ok(new GhostTrackCommand(parts[0].ToUpperInvariant(), parts[1].ToUpperInvariant(), parts[2].ToUpperInvariant(), null, null)),
            _ => PR.Fail("GHOST requires callsign [airport] runway or callsign lat lon"),
        };
    }

    private static PR ParseRepositionToLocationArg(string arg)
    {
        string[] parts = arg.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (
            parts.Length == 3
            && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double lat)
            && double.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double lon)
        )
        {
            return PR.Ok(new RepositionToLocationCommand(parts[0].ToUpperInvariant(), lat, lon));
        }

        return PR.Fail("RPOSLOC requires callsign lat lon");
    }

    private static PR ParseRepositionMoveArg(string arg)
    {
        string[] parts = arg.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 2)
        {
            return PR.Ok(new RepositionMoveCommand(parts[0].ToUpperInvariant(), parts[1].ToUpperInvariant()));
        }

        return PR.Fail("RPOSMOVE requires source and target callsigns");
    }

    /// <summary>
    /// Resolves a space-separated list of fix names to positions.
    /// Every name must resolve (via navdb or FRD); returns a failure reason on the first unknown.
    /// </summary>
    private static (List<ResolvedFix>? Fixes, string? FailReason) ResolveAllFixes(string[] fixNames, FixResolutionContext ctx)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        var resolved = new List<ResolvedFix>();
        foreach (string name in fixNames)
        {
            (double Lat, double Lon)? pos = FlownAliasFix.PositionInList(navDb, name, ctx);
            if (pos is not null)
            {
                resolved.Add(new ResolvedFix(name.ToUpperInvariant(), pos.Value.Lat, pos.Value.Lon));
                continue;
            }

            if (NavaidCapabilities.TypedFrdRefusal(navDb, name, ctx) is { } refusal)
            {
                return (null, refusal);
            }

            LatLon? frd = FrdResolver.Resolve(name, navDb, ctx);
            if (frd is not null)
            {
                resolved.Add(new ResolvedFix(name.ToUpperInvariant(), frd.Value.Lat, frd.Value.Lon));
                continue;
            }

            return (null, $"fix not found: {name.ToUpperInvariant()}");
        }

        return resolved.Count > 0
            ? (resolved, null)
            : (null, $"no fixes found (tried: {string.Join(", ", fixNames.Select(n => n.ToUpperInvariant()))})");
    }

    private static PR ParseDirectTo(string? arg, string? aircraftRoute, FixResolutionContext ctx)
    {
        if (arg is null)
        {
            return PR.Fail("DCT requires at least one fix name");
        }

        string[] fixNames = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fixNames.Length == 0)
        {
            return PR.Fail("DCT requires at least one fix name");
        }

        (List<ResolvedFix>? resolved, string? fail) = ResolveAllFixes(fixNames, ctx);
        if (resolved is null)
        {
            return PR.Fail(fail!);
        }

        int typedFixCount = resolved.Count;
        if (aircraftRoute is not null)
        {
            RouteChainer.AppendRouteRemainder(resolved, aircraftRoute);
        }

        return PR.Ok(new DirectToCommand(resolved, [], typedFixCount));
    }

    private static PR ParseAppendDirectTo(string? arg, string? aircraftRoute, FixResolutionContext ctx)
    {
        if (arg is null)
        {
            return PR.Fail("ADCT requires at least one fix name");
        }

        string[] fixNames = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fixNames.Length == 0)
        {
            return PR.Fail("ADCT requires at least one fix name");
        }

        (List<ResolvedFix>? resolved, string? fail) = ResolveAllFixes(fixNames, ctx);
        if (resolved is null)
        {
            return PR.Fail(fail!);
        }

        int typedFixCount = resolved.Count;
        if (aircraftRoute is not null)
        {
            RouteChainer.AppendRouteRemainder(resolved, aircraftRoute);
        }

        return PR.Ok(new AppendDirectToCommand(resolved, [], typedFixCount));
    }

    private static PR ParseAppendForceDirectTo(string? arg, string? aircraftRoute, FixResolutionContext ctx)
    {
        if (arg is null)
        {
            return PR.Fail("AFDCT requires at least one fix name");
        }

        string[] fixNames = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fixNames.Length == 0)
        {
            return PR.Fail("AFDCT requires at least one fix name");
        }

        (List<ResolvedFix>? resolved, string? fail) = ResolveAllFixes(fixNames, ctx);
        if (resolved is null)
        {
            return PR.Fail(fail!);
        }

        int typedFixCount = resolved.Count;
        if (aircraftRoute is not null)
        {
            RouteChainer.AppendRouteRemainder(resolved, aircraftRoute);
        }

        return PR.Ok(new AppendForceDirectToCommand(resolved, [], typedFixCount));
    }

    /// <summary>
    /// A DCTF inline altitude (FIX/alt) as a constraint (<see cref="ApproachCommandParser.ParseCfixAltitudeToken"/>); null
    /// when it does not parse.
    /// </summary>
    private static ConstrainedFixAltitude? ReadInlineAltitude(string altToken)
    {
        (int? altitude, CrossFixAltitudeType altType) = ApproachCommandParser.ParseCfixAltitudeToken(altToken);
        return (altitude is { } feet) ? new ConstrainedFixAltitude(feet, altType) : null;
    }

    private static PR ParseForceDirectTo(string? arg, string? aircraftRoute, FixResolutionContext ctx)
    {
        if (arg is null)
        {
            return PR.Fail("FDCT requires at least one fix name");
        }

        string[] fixNames = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fixNames.Length == 0)
        {
            return PR.Fail("FDCT requires at least one fix name");
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        var resolved = new List<ResolvedFix>();
        var altConstraints = new Dictionary<int, ConstrainedFixAltitude>();
        bool hasConstraints = false;

        foreach (string token in fixNames)
        {
            // Check for inline altitude constraint: FIXNAME/altToken
            string name;
            string? altToken = null;
            int slashIdx = token.IndexOf('/');
            if (slashIdx > 0 && slashIdx < token.Length - 1)
            {
                name = token[..slashIdx];
                altToken = token[(slashIdx + 1)..];
            }
            else
            {
                name = token;
            }

            (double Lat, double Lon)? pos = FlownAliasFix.PositionInList(navDb, name, ctx);
            if (pos is not null)
            {
                int fixIndex = resolved.Count;
                resolved.Add(new ResolvedFix(name.ToUpperInvariant(), pos.Value.Lat, pos.Value.Lon));

                if (altToken is not null)
                {
                    if (ReadInlineAltitude(altToken) is not { } constraint)
                    {
                        return PR.Fail($"invalid altitude '{altToken}'");
                    }

                    altConstraints[fixIndex] = constraint;
                    hasConstraints = true;
                }

                continue;
            }

            if (NavaidCapabilities.TypedFrdRefusal(navDb, name, ctx) is { } refusal)
            {
                return PR.Fail(refusal);
            }

            LatLon? frd = FrdResolver.Resolve(name, navDb, ctx);
            if (frd is not null)
            {
                int fixIndex = resolved.Count;
                resolved.Add(new ResolvedFix(name.ToUpperInvariant(), frd.Value.Lat, frd.Value.Lon));

                if (altToken is not null)
                {
                    if (ReadInlineAltitude(altToken) is not { } constraint)
                    {
                        return PR.Fail($"invalid altitude '{altToken}'");
                    }

                    altConstraints[fixIndex] = constraint;
                    hasConstraints = true;
                }

                continue;
            }

            return PR.Fail($"fix not found: {name.ToUpperInvariant()}");
        }

        if (resolved.Count == 0)
        {
            return PR.Fail($"no fixes found (tried: {string.Join(", ", fixNames.Select(n => n.ToUpperInvariant()))})");
        }

        if (hasConstraints)
        {
            return PR.Ok(new ConstrainedForceDirectToCommand(resolved, altConstraints, null, []));
        }

        int typedFixCount = resolved.Count;
        if (aircraftRoute is not null)
        {
            RouteChainer.AppendRouteRemainder(resolved, aircraftRoute);
        }

        return PR.Ok(new ForceDirectToCommand(resolved, [], typedFixCount));
    }

    private static PR ParseTurnDirectTo(string? arg, string? aircraftRoute, TurnDirection direction, FixResolutionContext ctx)
    {
        string label = direction == TurnDirection.Left ? "TLDCT" : "TRDCT";
        if (arg is null)
        {
            return PR.Fail($"{label} requires at least one fix name");
        }

        string[] fixNames = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fixNames.Length == 0)
        {
            return PR.Fail($"{label} requires at least one fix name");
        }

        (List<ResolvedFix>? resolved, string? fail) = ResolveAllFixes(fixNames, ctx);
        if (resolved is null)
        {
            return PR.Fail(fail!);
        }

        int typedFixCount = resolved.Count;
        if (aircraftRoute is not null)
        {
            RouteChainer.AppendRouteRemainder(resolved, aircraftRoute);
        }

        return direction == TurnDirection.Left
            ? PR.Ok(new TurnLeftDirectToCommand(resolved, [], typedFixCount))
            : PR.Ok(new TurnRightDirectToCommand(resolved, [], typedFixCount));
    }

    private static PR ParseExpectApproach(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("requires an approach ID");
        }

        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return PR.Fail("requires an approach ID");
        }

        string approachId = tokens[0].ToUpperInvariant();
        string? airportCode = tokens.Length > 1 ? tokens[1].ToUpperInvariant() : null;
        return PR.Ok(new ExpectApproachCommand(approachId, airportCode));
    }

    private static PatternDirection? ParsePatternDir(string? arg)
    {
        if (arg is null)
        {
            return null;
        }

        if (arg.Equals("MLT", StringComparison.OrdinalIgnoreCase))
        {
            return PatternDirection.Left;
        }

        if (arg.Equals("MRT", StringComparison.OrdinalIgnoreCase))
        {
            return PatternDirection.Right;
        }

        return null;
    }

    /// <summary>
    /// Parses <c>TG [landingRwy] [MLT|MRT [patternRwy] [alt]]</c>. The leading runway must name the runway
    /// the aircraft is already established on — a different one is refused, since a new runway needs its own
    /// clearance (the RPO changes runway with MLT/MRT first). The modifier names the pattern the aircraft
    /// climbs out into.
    /// </summary>
    private static PR ParseTouchAndGo(string? arg)
    {
        string[] tokens = arg?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        if (tokens.Length == 0)
        {
            return PR.Ok(new TouchAndGoCommand(null, null, null, null));
        }

        // A leading token that is not MLT/MRT is the landing runway ("TG 28R", "TG 28R MLT 28L").
        string? landingRunwayId = ParsePatternDir(tokens[0]) is null ? tokens[0].ToUpperInvariant() : null;
        int modifierStart = landingRunwayId is null ? 0 : 1;

        return ParseOptionModifier(
            tokens,
            modifierStart,
            "TG",
            (dir, rwy, alt, altText) => new TouchAndGoCommand(landingRunwayId, dir, rwy, alt) { PatternAltitudeText = altText }
        );
    }

    /// <summary>
    /// Parses <c>SG|LA|COPT [MLT|MRT [patternRwy] [alt]]</c>. Unlike <c>TG</c> these carry no landing
    /// runway of their own — a leading runway token is not accepted; they clear the approach the aircraft
    /// is already flying.
    /// </summary>
    private static PR ParseOptionWithDirection(string? arg, string verb, Func<PatternDirection?, string?, int?, string?, ParsedCommand> factory)
    {
        string[] tokens = arg?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        return ParseOptionModifier(tokens, 0, verb, factory);
    }

    /// <summary>
    /// Parses <c>LA [alt] [MLT|MRT [patternRwy] [alt]]</c>. A leading token that is not MLT/MRT is the altitude the low
    /// approach is flown at or above (7110.65 3-10-10), resolved MSL by <see cref="AltitudeResolver.Resolve"/>
    /// (<c>LA 6</c>, <c>LA 1500</c>, <c>LA KOAK+005</c>); the trailing modifier keeps its own pattern altitude.
    /// </summary>
    private static PR ParseLowApproach(string? arg)
    {
        string[] tokens = arg?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        int? atOrAbove = null;
        string? atOrAboveText = null;
        int start = 0;
        if ((tokens.Length > 0) && (ParsePatternDir(tokens[0]) is null))
        {
            // Read as every command reads an altitude (LA 6 and LA 006 are 600 ft, LA 15 is 1,500 ft, LA 600 is 60,000 ft,
            // LA KOAK+005 is 500 ft above KOAK).
            atOrAbove = AltitudeResolver.Resolve(tokens[0]);
            if (atOrAbove is null)
            {
                return PR.Fail($"unexpected argument '{tokens[0]}' (expected an altitude, MLT or MRT)");
            }

            atOrAboveText = tokens[0];
            start = 1;
        }

        return ParseOptionModifier(
            tokens,
            start,
            "LA",
            (dir, rwy, alt, altText) =>
                new LowApproachCommand(dir, rwy, alt)
                {
                    PatternAltitudeText = altText,
                    AtOrAboveAltitude = atOrAbove,
                    AtOrAboveAltitudeText = atOrAboveText,
                }
        );
    }

    /// <summary>
    /// Parses an option clearance's optional <c>MLT|MRT [runway] [altitude]</c> tail starting at
    /// <paramref name="start"/>. No tokens left means no modifier; anything other than MLT/MRT where the
    /// modifier belongs is rejected rather than silently dropped — the pattern runway and altitude are
    /// flown, so a typo has to come back to the controller.
    /// </summary>
    private static PR ParseOptionModifier(
        string[] tokens,
        int start,
        string verb,
        Func<PatternDirection?, string?, int?, string?, ParsedCommand> factory
    )
    {
        if (start >= tokens.Length)
        {
            return PR.Ok(factory(null, null, null, null));
        }

        PatternDirection? dir = ParsePatternDir(tokens[start]);
        if (dir is null)
        {
            return PR.Fail($"unexpected argument '{tokens[start]}' (expected MLT or MRT)");
        }

        DepartureCommandParser.PatternModifierArgs args = DepartureCommandParser.ParsePatternModifierArgs(tokens, start + 1);
        if (args.Failure is { } failure)
        {
            return PR.Fail($"{verb} {tokens[start].ToUpperInvariant()} {failure}");
        }

        return PR.Ok(factory(dir, args.RunwayId, args.Altitude, args.AltitudeText));
    }

    /// <summary>
    /// Parses MLT/MRT with optional runway and/or altitude.
    /// Forms: MLT, MLT 28R, MLT 33, MLT 015, MLT 28R 15.
    /// Where a runway and an altitude compete the runway wins (MLT 15 is runway 15); the slot after a
    /// bound runway is an altitude (see <see cref="DepartureCommandParser.ParsePatternModifierArgs"/>).
    /// </summary>
    private static PR ParseMakeTraffic(string? arg, PatternDirection direction)
    {
        string[] tokens = arg?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        DepartureCommandParser.PatternModifierArgs args = DepartureCommandParser.ParsePatternModifierArgs(tokens, 0);
        string verb = direction == PatternDirection.Left ? "MLT" : "MRT";
        if (args.Failure is { } failure)
        {
            return PR.Fail($"{verb} {failure}");
        }

        return direction == PatternDirection.Left
            ? PR.Ok(new MakeLeftTrafficCommand(args.RunwayId, args.Altitude) { AltitudeText = args.AltitudeText })
            : PR.Ok(new MakeRightTrafficCommand(args.RunwayId, args.Altitude) { AltitudeText = args.AltitudeText });
    }

    /// <summary>
    /// Returns true if a token looks like a runway designator (contains a letter
    /// like L/R/C, or starts with 0 like "09"). Pure numbers like "15" are treated
    /// as altitudes by default.
    /// </summary>
    internal static bool IsRunwayDesignator(string token)
    {
        if (token.Length == 0)
        {
            return false;
        }

        // Contains L/R/C suffix → definitely a runway
        char last = char.ToUpperInvariant(token[^1]);
        if (last is 'L' or 'R' or 'C')
        {
            return true;
        }

        // Starts with 0 (e.g., "09") → runway, since altitude "09" = 900ft is unusual
        if (token[0] == '0' && token.Length <= 3)
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Parses GA (no args), GA MRT/MLT (pattern direction),
    /// GA hdg (heading only), or GA hdg alt (heading + altitude).
    /// Heading can be a number (1-360) or RH (runway heading).
    /// Altitude uses AltitudeResolver.
    /// </summary>
    private static PR ParseGoAround(string? arg)
    {
        if (arg is null)
        {
            return PR.Ok(new GoAroundCommand(null, null, null, RunwayHeading: false));
        }

        string[] parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // GA MRT [altitude] or GA MLT [altitude]
        if (parts[0].Equals("MRT", StringComparison.OrdinalIgnoreCase) || parts[0].Equals("MLT", StringComparison.OrdinalIgnoreCase))
        {
            PatternDirection dir = parts[0].Equals("MLT", StringComparison.OrdinalIgnoreCase) ? PatternDirection.Left : PatternDirection.Right;
            int? patternAlt = parts.Length > 1 ? AltitudeResolver.Resolve(parts[1]) : null;
            if (parts.Length > 1 && patternAlt is null)
            {
                return PR.Fail($"invalid go-around altitude '{parts[1]}'");
            }

            return PR.Ok(new GoAroundCommand(null, patternAlt, dir, RunwayHeading: false));
        }

        if (parts.Length < 1 || parts.Length > 2)
        {
            return PR.Fail($"invalid go-around args '{arg}' (expected heading, heading altitude, or MRT/MLT)");
        }

        int? heading = null;
        if (!parts[0].Equals("RH", StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(parts[0], out int h) || h < 1 || h > 360)
            {
                return PR.Fail($"invalid go-around heading '{parts[0]}' (expected 1-360 or RH)");
            }

            heading = h;
        }

        int? altitude = null;
        if (parts.Length == 2)
        {
            altitude = AltitudeResolver.Resolve(parts[1]);
            if (altitude is null)
            {
                return PR.Fail($"invalid go-around altitude '{parts[1]}'");
            }
        }

        return PR.Ok(
            new GoAroundCommand(heading is not null ? new MagneticHeading(heading.Value) : null, altitude, null, RunwayHeading: heading is null)
        );
    }

    private static PR ParseHoldAtFix(string? arg, TurnDirection direction, FixResolutionContext ctx)
    {
        if (arg is null)
        {
            return PR.Fail("hold at fix requires a fix name");
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        string fixName = arg.Trim().ToUpperInvariant();
        (double Lat, double Lon)? pos = FlownAliasFix.Position(navDb, fixName, ctx);
        if (pos is null)
        {
            if (NavaidCapabilities.TypedFrdRefusal(navDb, fixName, ctx) is { } refusal)
            {
                return PR.Fail(refusal);
            }

            LatLon? frd = FrdResolver.Resolve(fixName, navDb, ctx);
            if (frd is null)
            {
                return PR.Fail($"fix '{fixName}' not found");
            }
            return PR.Ok(new HoldAtFixOrbitCommand(fixName, frd.Value.Lat, frd.Value.Lon, direction));
        }

        return PR.Ok(new HoldAtFixOrbitCommand(fixName, pos.Value.Lat, pos.Value.Lon, direction));
    }

    private static PR ParseHoldAtFixHover(string? arg, FixResolutionContext ctx)
    {
        if (arg is null)
        {
            return PR.Fail("hold at fix hover requires a fix name");
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        string fixName = arg.Trim().ToUpperInvariant();
        (double Lat, double Lon)? pos = FlownAliasFix.Position(navDb, fixName, ctx);
        if (pos is null)
        {
            if (NavaidCapabilities.TypedFrdRefusal(navDb, fixName, ctx) is { } refusal)
            {
                return PR.Fail(refusal);
            }

            LatLon? frd = FrdResolver.Resolve(fixName, navDb, ctx);
            if (frd is null)
            {
                return PR.Fail($"fix '{fixName}' not found");
            }
            return PR.Ok(new HoldAtFixHoverCommand(fixName, frd.Value.Lat, frd.Value.Lon));
        }

        return PR.Ok(new HoldAtFixHoverCommand(fixName, pos.Value.Lat, pos.Value.Lon));
    }

    private static PR ParseLand(string arg)
    {
        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return PR.Fail("LAND requires a taxiway, @helipad/@parking or $spot");
        }

        if (!TryParseNoDeleteFlag(tokens, "LAND", out bool noDelete, out string? error))
        {
            return PR.Fail(error);
        }

        string raw = tokens[0];

        // @prefix = helipad, parking or spot (strip @), $prefix = taxi spot only, no prefix = taxiway name
        if (raw.StartsWith('@'))
        {
            return PR.Ok(new LandCommand(raw[1..].ToUpperInvariant(), noDelete, IsTaxiway: false));
        }

        if (raw.StartsWith('$'))
        {
            return PR.Ok(new LandCommand(raw[1..].ToUpperInvariant(), noDelete, IsTaxiway: false) { IsTaxiSpot = true });
        }

        return PR.Ok(new LandCommand(raw.ToUpperInvariant(), noDelete, IsTaxiway: true));
    }

    /// <summary>
    /// The ATXI destination, uppercased, with the markers a TAXI destination takes: <c>@</c> names a helipad or a
    /// gate, <c>$</c> a taxi spot, and a bare token is a runway. The marker moves into
    /// <see cref="AirTaxiCommand.TargetKind"/> and the name is kept verbatim — <c>$9L</c> is the spot called 9L,
    /// never runway 09L. A bare runway-shaped designator is zero-padded, the located <c>9@T</c> form included, so no
    /// unpadded designator enters sim state; a bare token that is not runway-shaped is left for the handler to refuse.
    /// </summary>
    private static AirTaxiCommand ParseAirTaxi(string? arg)
    {
        if (arg is null)
        {
            return new AirTaxiCommand(null);
        }

        string trimmed = arg.Trim().ToUpperInvariant();
        if ((trimmed.Length > 1) && (trimmed[0] is '@' or '$'))
        {
            AirTaxiTargetKind kind = trimmed[0] == '@' ? AirTaxiTargetKind.Stand : AirTaxiTargetKind.Spot;
            return new AirTaxiCommand(trimmed[1..]) { TargetKind = kind };
        }

        int at = trimmed.IndexOf('@');
        string target = at < 0 ? trimmed : trimmed[..at];
        bool singleDigit = (target.Length == 1) && char.IsAsciiDigit(target[0]);
        if (!singleDigit && !IsRunwayArg(target))
        {
            return new AirTaxiCommand(trimmed);
        }

        string padded = RunwayIdentifier.NormalizeDesignator(target);
        return new AirTaxiCommand(at < 0 ? padded : padded + trimmed[at..]);
    }

    private static PR ParseFollowAirborne(string? arg, bool force)
    {
        // Callsign is optional: bare FOLLOW defaults to the most recently
        // reported-in-sight traffic. The dispatcher handles the null case.
        if (arg is null)
        {
            return PR.Ok(new FollowCommand(null, force));
        }

        string callsign = arg.Trim();
        if (callsign.Length == 0)
        {
            return PR.Ok(new FollowCommand(null, force));
        }

        return PR.Ok(new FollowCommand(callsign.ToUpperInvariant(), force));
    }

    private static PR ParseWaitSeconds(string? arg)
    {
        if (arg is null || !int.TryParse(arg, out int seconds) || seconds < 0)
        {
            return PR.Fail($"invalid wait seconds '{arg}'");
        }

        return PR.Ok(new WaitCommand(seconds));
    }

    private static PR ParseWaitDistance(string? arg)
    {
        if ((arg is null) || !double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out double distNm) || (distNm <= 0))
        {
            return PR.Fail($"invalid wait distance '{arg}'");
        }

        return PR.Ok(new WaitDistanceCommand(distNm));
    }

    /// <summary>The eight 8-point compass cardinals <c>FH</c> accepts, and the heading each one flies.</summary>
    private static readonly FrozenDictionary<string, int> CardinalHeadings = new Dictionary<string, int>
    {
        ["N"] = 360,
        ["NE"] = 45,
        ["E"] = 90,
        ["SE"] = 135,
        ["S"] = 180,
        ["SW"] = 225,
        ["W"] = 270,
        ["NW"] = 315,
    }.ToFrozenDictionary();

    /// <summary>
    /// Parses the <c>FH</c> argument: a cardinal (<c>FH E</c>) keeps the controller's word beside the heading it
    /// flies, so the readback speaks the direction and an IFR aircraft can be refused with the numeric form. <c>FH PH</c>
    /// (any case) is fly present heading (<see cref="FlyPresentHeadingCommand"/>).
    /// </summary>
    private static PR ParseFlyHeading(string? arg)
    {
        if ((arg is not null) && arg.Trim().Equals("PH", StringComparison.OrdinalIgnoreCase))
        {
            return PR.Ok(new FlyPresentHeadingCommand());
        }

        string? cardinal = arg?.ToUpperInvariant();
        if ((cardinal is not null) && CardinalHeadings.TryGetValue(cardinal, out int heading))
        {
            return PR.Ok(new FlyHeadingCommand(new MagneticHeading(heading)) { Cardinal = cardinal });
        }

        return ParseHeading(arg, h => new FlyHeadingCommand(new MagneticHeading(h)));
    }

    private static PR ParseHeading(string? arg, Func<int, ParsedCommand> factory)
    {
        if (arg is null || !int.TryParse(arg, out int heading))
        {
            return PR.Fail($"invalid heading '{arg}' (expected 001-360)");
        }

        if (heading < 1 || heading > 360)
        {
            return PR.Fail($"invalid heading '{arg}' (expected 001-360)");
        }

        return PR.Ok(factory(heading));
    }

    /// <summary>
    /// Parses "T {degrees} {direction}" — ATCTrainer turn command.
    /// Direction: L, LEFT, R, RIGHT.
    /// </summary>
    private static PR ParseTurnWithDirection(string arg)
    {
        string[] parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !int.TryParse(parts[0], out int degrees))
        {
            return PR.Fail($"invalid turn format '{arg}' (expected degrees direction)");
        }

        if (degrees < 1 || degrees > 359)
        {
            return PR.Fail($"invalid turn degrees '{parts[0]}' (expected 1-359)");
        }

        return parts[1].ToUpperInvariant() switch
        {
            "L" or "LEFT" => PR.Ok(new LeftTurnCommand(degrees)),
            "R" or "RIGHT" => PR.Ok(new RightTurnCommand(degrees)),
            _ => PR.Fail($"invalid turn direction '{parts[1]}' (expected L/R)"),
        };
    }

    private static PR ParseDegrees(string? arg, Func<int, ParsedCommand> factory)
    {
        if (arg is null || !int.TryParse(arg, out int degrees))
        {
            return PR.Fail($"invalid turn degrees '{arg}' (expected 1-359)");
        }

        if (degrees < 1 || degrees > 359)
        {
            return PR.Fail($"invalid turn degrees '{arg}' (expected 1-359)");
        }

        return PR.Ok(factory(degrees));
    }

    internal static PR ParseAltitude(string? arg, Func<int, ParsedCommand> factory)
    {
        int? altitude = AltitudeResolver.Resolve(arg);
        return altitude is null ? PR.Fail($"invalid altitude '{arg}'") : PR.Ok(factory(altitude.Value));
    }

    private static PR ParseClearedToLand(string? arg)
    {
        if (arg is null)
        {
            return PR.Ok(new ClearedToLandCommand());
        }

        string[] tokens = SplitTokens(arg);
        bool noDelete = false;
        bool cautionWakeTurbulence = false;
        string? runwayId = null;
        foreach (string token in tokens)
        {
            if (token.Equals("NODEL", StringComparison.OrdinalIgnoreCase) && !noDelete)
            {
                noDelete = true;
            }
            else if (token.Equals("CWT", StringComparison.OrdinalIgnoreCase) && !cautionWakeTurbulence)
            {
                cautionWakeTurbulence = true;
            }
            else if (runwayId is null && IsRunwayArg(token))
            {
                // CLAND's only non-flag argument is a runway (no altitude/heading to disambiguate),
                // so accept a bare-2-digit runway like "33" too — CLAND 33 for a low-approach runway
                // change (#292), not just L/C/R-suffixed forms. Normalize to the zero-padded canonical
                // ("8R" -> "08R") so an unpadded FAA-form token never enters sim state and the runway
                // comparisons downstream line up with RunwayInfo.Designator.
                runwayId = RunwayIdentifier.NormalizeDesignator(token.ToUpperInvariant());
            }
            else
            {
                return PR.Fail($"unexpected CL argument '{token}'");
            }
        }

        return PR.Ok(new ClearedToLandCommand(noDelete) { CautionWakeTurbulence = cautionWakeTurbulence, RunwayId = runwayId });
    }

    private static PR ParseReportFieldInSight(string? arg)
    {
        if (arg is null)
        {
            return PR.Ok(new ReportFieldInSightCommand());
        }

        string[] tokens = SplitTokens(arg);
        if (tokens.Length != 2)
        {
            return PR.Fail("RFIS requires either no arguments or <clock> <miles>");
        }

        if (!TryParseClockMiles(tokens[0], tokens[1], out int clock, out int miles, out string error))
        {
            return PR.Fail(error);
        }

        return PR.Ok(new ReportFieldAdvisoryCommand(new FieldAdvisoryDetails(clock, miles)));
    }

    private static PR ParseReportTrafficInSight(string? arg)
    {
        if (arg is null)
        {
            return PR.Ok(new ReportTrafficInSightCommand(null));
        }

        string[] tokens = SplitTokens(arg);
        if (tokens.Length == 0)
        {
            return PR.Ok(new ReportTrafficInSightCommand(null));
        }

        string head = tokens[0].ToUpperInvariant();

        // Form dispatch on the first token. A numeric lead means the full radar-style call; the
        // keyword leads (OVER / leg / position word) select a VFR descriptive form; anything else
        // is the RPO callsign shorthand. Keyword leads are authoritative — a malformed keyword form
        // fails with a form-specific hint rather than silently degrading to a callsign lookup.
        if (int.TryParse(head, out _))
        {
            return ParseTrafficRadarForm(tokens);
        }
        if (head == "OVER")
        {
            return ParseTrafficLandmarkForm(tokens);
        }
        if (TryParseRtisPatternLeg(head, out PatternEntryLeg leg))
        {
            return ParseTrafficPatternForm(tokens, leg);
        }
        if (IsRelativePosition(head))
        {
            return ParseTrafficRelativeForm(tokens, head);
        }

        return PR.Ok(new ReportTrafficInSightCommand(arg.Trim().ToUpperInvariant()));
    }

    private static PR ParseTrafficRadarForm(string[] tokens)
    {
        if (tokens.Length is not (4 or 5))
        {
            return PR.Fail("RTIS descriptive form requires <clock> <miles> <direction> <type> [altitude]");
        }

        if (!TryParseClockMiles(tokens[0], tokens[1], out int clock, out int miles, out string error))
        {
            return PR.Fail(error);
        }

        string direction = tokens[2].ToUpperInvariant();
        if (!IsCardinalDirection(direction))
        {
            return PR.Fail("RTIS direction must be N, NE, E, SE, S, SW, W, or NW");
        }

        // Altitude is optional (§2-1-21.a.5 "if known"). Omit the fifth token for "altitude unknown".
        int? altitude = null;
        if (tokens.Length == 5)
        {
            altitude = AltitudeResolver.Resolve(tokens[4]);
            if (altitude is null)
            {
                return PR.Fail($"invalid altitude '{tokens[4]}'");
            }
        }

        return PR.Ok(new ReportTrafficAdvisoryCommand(new TrafficAdvisoryDetails(clock, miles, direction, tokens[3].ToUpperInvariant(), altitude)));
    }

    private static PR ParseTrafficRelativeForm(string[] tokens, string position)
    {
        if (tokens.Length != 3)
        {
            return PR.Fail("RTIS relative form requires <position> <miles> <type> (e.g. RTIS NR 2 C172)");
        }

        if (!int.TryParse(tokens[1], out int miles) || miles <= 0)
        {
            return PR.Fail("miles must be a positive whole number");
        }

        return PR.Ok(new ReportTrafficRelativeCommand(new TrafficRelativeDetails(position, miles, tokens[2].ToUpperInvariant())));
    }

    private static PR ParseTrafficPatternForm(string[] tokens, PatternEntryLeg leg)
    {
        // Final has no left/right base — RTIS FINAL <miles> <rwy> <type>. Other legs require an
        // explicit side — RTIS <leg> <side> <miles> <rwy> <type>.
        if (leg == PatternEntryLeg.Final)
        {
            if (tokens.Length != 4)
            {
                return PR.Fail("RTIS final form requires FINAL <miles> <runway> <type> (e.g. RTIS FINAL 2 28R C172)");
            }

            return BuildPatternCommand(leg, side: null, milesToken: tokens[1], runwayToken: tokens[2], typeToken: tokens[3]);
        }

        if (tokens.Length != 5)
        {
            return PR.Fail("RTIS pattern form requires <leg> <L|R> <miles> <runway> <type> (e.g. RTIS BASE R 2 28R C172)");
        }

        PatternDirection? side = tokens[1].ToUpperInvariant() switch
        {
            "L" => (PatternDirection?)PatternDirection.Left,
            "R" => PatternDirection.Right,
            _ => null,
        };
        if (side is null)
        {
            return PR.Fail("RTIS pattern side must be L or R");
        }

        return BuildPatternCommand(leg, side, milesToken: tokens[2], runwayToken: tokens[3], typeToken: tokens[4]);
    }

    private static PR BuildPatternCommand(PatternEntryLeg leg, PatternDirection? side, string milesToken, string runwayToken, string typeToken)
    {
        if (!int.TryParse(milesToken, out int miles) || miles <= 0)
        {
            return PR.Fail("miles must be a positive whole number");
        }

        string runwayId = RunwayIdentifier.NormalizeDesignator(runwayToken);
        if (runwayId.Length == 0)
        {
            return PR.Fail($"invalid runway '{runwayToken}'");
        }

        return PR.Ok(new ReportTrafficPatternCommand(new TrafficPatternDetails(leg, side, miles, runwayId, typeToken.ToUpperInvariant())));
    }

    private static PR ParseTrafficLandmarkForm(string[] tokens)
    {
        if (tokens.Length != 3)
        {
            return PR.Fail("RTIS landmark form requires OVER <landmark> <type> (e.g. RTIS OVER VPCOL C172)");
        }

        return PR.Ok(new ReportTrafficLandmarkCommand(new TrafficLandmarkDetails(tokens[1].ToUpperInvariant(), tokens[2].ToUpperInvariant())));
    }

    private static bool IsRelativePosition(string token) => token is "NOSE" or "NL" or "NR" or "L" or "R" or "LR" or "RR" or "TAIL";

    private static bool TryParseRtisPatternLeg(string token, out PatternEntryLeg leg)
    {
        switch (token)
        {
            case "UPWIND" or "UW":
                leg = PatternEntryLeg.Upwind;
                return true;
            case "CROSSWIND" or "CW" or "XW":
                leg = PatternEntryLeg.Crosswind;
                return true;
            case "DOWNWIND" or "DW":
                leg = PatternEntryLeg.Downwind;
                return true;
            case "BASE":
                leg = PatternEntryLeg.Base;
                return true;
            case "FINAL":
                leg = PatternEntryLeg.Final;
                return true;
            default:
                leg = PatternEntryLeg.Upwind;
                return false;
        }
    }

    private static PR ParseSafetyAlert(string? arg)
    {
        if (arg is null)
        {
            return PR.Fail("SAFAL requires <clock> <miles> [L|R] [C|D]");
        }

        string[] tokens = SplitTokens(arg);
        if (tokens.Length < 2 || tokens.Length > 4)
        {
            return PR.Fail("SAFAL requires <clock> <miles> [L|R] [C|D]");
        }

        if (!TryParseClockMiles(tokens[0], tokens[1], out int clock, out int miles, out string error))
        {
            return PR.Fail(error);
        }

        SafetyAlertTurn? turn = null;
        SafetyAlertVertical? vertical = null;
        for (int i = 2; i < tokens.Length; i++)
        {
            switch (tokens[i].ToUpperInvariant())
            {
                case "L" when turn is null:
                    turn = SafetyAlertTurn.Left;
                    break;
                case "R" when turn is null:
                    turn = SafetyAlertTurn.Right;
                    break;
                case "C" when vertical is null:
                    vertical = SafetyAlertVertical.Climb;
                    break;
                case "D" when vertical is null:
                    vertical = SafetyAlertVertical.Descend;
                    break;
                default:
                    return PR.Fail("SAFAL optional tokens must be one turn token (L/R) and one vertical token (C/D)");
            }
        }

        return PR.Ok(new SafetyAlertCommand(new SafetyAlertDetails(clock, miles, turn, vertical)));
    }

    private static PR ParseReport(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail(
                "REPORT requires a target (e.g. REPORT BASE, REPORT MIDFIELD, REPORT 5 FINAL, REPORT MENLO, REPORT REACHING 050, "
                    + "REPORT LEAVING 050, REPORT OFF)"
            );
        }

        string[] tokens = [.. SplitTokens(arg).Select(t => t.ToUpperInvariant())];

        // Cancel forms: any token is a cancel keyword. ParseReportCancel decides what it scopes.
        if (tokens.Any(IsReportCancelKeyword))
        {
            return ParseReportCancel(tokens);
        }

        // Altitude reports: REACHING or LEAVING, then one altitude. Read before the fix test, so the altitude is never a fix.
        if (IsReportAltitudeKeyword(tokens[0]))
        {
            return ParseReportAltitude(tokens);
        }

        if (ParseReportMileFinal(tokens) is { } mileFinal)
        {
            return mileFinal;
        }

        if (tokens.Length == 1)
        {
            if (TryParseReportLeg(tokens[0]) is { } leg)
            {
                return PR.Ok(new ReportCommand(leg));
            }

            if (IsReportFixName(tokens[0]))
            {
                return PR.Ok(new ReportCommand(ReportTrigger.AtFix, FixName: tokens[0]));
            }
        }

        return PR.Fail(UnrecognizedReportForm);
    }

    private const string UnrecognizedReportForm =
        "unrecognized REPORT form; try REPORT BASE, REPORT MIDFIELD, REPORT 5 FINAL, REPORT MENLO, REPORT REACHING 050, "
        + "REPORT LEAVING 050, or REPORT OFF";

    /// <summary>Whether <paramref name="token"/> opens an altitude report: <c>REACHING</c> or <c>LEAVING</c>.</summary>
    private static bool IsReportAltitudeKeyword(string token) => token is "REACHING" or "LEAVING";

    /// <summary>
    /// The n-mile-final report: a whole number of miles and the FINAL keyword, in either order (<see cref="TryReadFinalMiles"/>).
    /// A distance that is not positive is the final-distance error; null when <paramref name="tokens"/> are not a mile-final form.
    /// </summary>
    private static PR? ParseReportMileFinal(string[] tokens)
    {
        if (TryReadFinalMiles(tokens) is not { } miles)
        {
            return null;
        }

        return (miles <= 0)
            ? PR.Fail("final distance must be a positive whole number of miles")
            : PR.Ok(new ReportCommand(ReportTrigger.MileFinal, DistanceNm: miles));
    }

    /// <summary>
    /// <c>REPORT REACHING {altitude}</c> or <c>REPORT LEAVING {altitude}</c>: the keyword in <paramref name="tokens"/>[0]
    /// and exactly one altitude after it (<see cref="ResolveReportAltitude"/>). Anything else is the REPORT usage error.
    /// </summary>
    private static PR ParseReportAltitude(string[] tokens)
    {
        int? altitude = tokens.Length == 2 ? ResolveReportAltitude(tokens[1]) : null;
        if (altitude is null)
        {
            return PR.Fail(UnrecognizedReportForm);
        }

        ReportTrigger trigger = tokens[0] == "REACHING" ? ReportTrigger.ReachingAltitude : ReportTrigger.LeavingAltitude;
        return PR.Ok(new ReportCommand(trigger, AltitudeFt: altitude));
    }

    /// <summary>
    /// A REPORT altitude: a flight level (<c>FL</c> and one to three digits, <c>FL250</c>) or an altitude written with an
    /// <c>A</c> (<c>A50</c>, <c>A050</c>) has its prefix dropped; the rest goes through <see cref="AltitudeResolver.Resolve"/>
    /// (<c>050</c>, <c>5000</c>, <c>KOAK+010</c>). Null when it is no altitude.
    /// </summary>
    private static int? ResolveReportAltitude(string token)
    {
        if (token.StartsWith("FL", StringComparison.Ordinal) && (token.Length is >= 3 and <= 5) && token[2..].All(char.IsAsciiDigit))
        {
            return AltitudeResolver.Resolve(token[2..]);
        }

        if ((token.Length >= 2) && (token[0] == 'A') && token[1..].All(char.IsAsciiDigit))
        {
            return AltitudeResolver.Resolve(token[1..]);
        }

        return AltitudeResolver.Resolve(token);
    }

    /// <summary>
    /// The cancel half of <c>REPORT</c>: a cancel keyword plus, most specific first, a FINAL keyword
    /// with a whole number (the N-mile-final report alone), a leg keyword (that leg alone), or a lone
    /// remaining token shaped like a fix name (the at-fix report alone). Anything else — <c>ALL</c>
    /// included — cancels every standing report.
    /// </summary>
    private static PR ParseReportCancel(string[] tokens)
    {
        int? miles = TryReadFinalMiles(tokens);
        if (miles is not null)
        {
            if (miles <= 0)
            {
                return PR.Fail("final distance must be a positive whole number of miles");
            }

            return PR.Ok(new ReportCommand(ReportTrigger.Cancel, DistanceNm: miles, CancelTarget: ReportTrigger.MileFinal));
        }

        ReportTrigger? target = tokens.Select(TryParseReportLeg).FirstOrDefault(leg => leg is not null);
        if (target is not null)
        {
            return PR.Ok(new ReportCommand(ReportTrigger.Cancel, CancelTarget: target));
        }

        string[] names = [.. tokens.Where(t => !IsReportCancelKeyword(t))];
        if (names.Length == 1 && IsReportFixName(names[0]))
        {
            return PR.Ok(new ReportCommand(ReportTrigger.Cancel, FixName: names[0], CancelTarget: ReportTrigger.AtFix));
        }

        return PR.Ok(new ReportCommand(ReportTrigger.Cancel));
    }

    /// <summary>
    /// The mileage of an N-mile-final form: the whole number in <paramref name="tokens"/> when a
    /// FINAL token is present, else null. A later number wins.
    /// </summary>
    private static int? TryReadFinalMiles(string[] tokens)
    {
        if (!tokens.Any(t => t == "FINAL"))
        {
            return null;
        }

        int? miles = null;
        foreach (string token in tokens)
        {
            if (int.TryParse(token, out int n))
            {
                miles = n;
            }
        }

        return miles;
    }

    private static bool IsReportCancelKeyword(string token) => token is "OFF" or "CANCEL" or "NONE" or "STOP";

    private static ReportTrigger? TryParseReportLeg(string token) =>
        token switch
        {
            "CROSSWIND" or "XW" => ReportTrigger.Crosswind,
            "DOWNWIND" or "DW" => ReportTrigger.Downwind,
            "BASE" => ReportTrigger.Base,
            "FINAL" => ReportTrigger.Final,
            "MIDFIELD" => ReportTrigger.Midfield,
            _ => null,
        };

    /// <summary>
    /// Whether <paramref name="token"/> is shaped like a fix name in a <c>REPORT</c> command: at
    /// least two characters, an ASCII letter first, then ASCII letters and digits only, and neither a
    /// cancel keyword, <c>ALL</c>, nor a pattern leg. The navigation database is consulted by the
    /// dispatcher, not here, so a token can pass this check and still be refused as unknown.
    /// </summary>
    public static bool IsReportFixName(string token)
    {
        if (string.IsNullOrEmpty(token) || token.Length < 2)
        {
            return false;
        }

        string upper = token.ToUpperInvariant();
        return char.IsAsciiLetter(upper[0])
            && upper.All(char.IsAsciiLetterOrDigit)
            && !IsReportCancelKeyword(upper)
            && upper != "ALL"
            && (TryParseReportLeg(upper) is null);
    }

    private static string[] SplitTokens(string arg) => arg.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool TryParseClockMiles(string clockToken, string milesToken, out int clock, out int miles, out string error)
    {
        clock = 0;
        miles = 0;
        if (!int.TryParse(clockToken, out clock) || clock < 1 || clock > 12)
        {
            error = "clock position must be 1 through 12";
            return false;
        }

        if (!int.TryParse(milesToken, out miles) || miles <= 0)
        {
            error = "miles must be a positive whole number";
            return false;
        }

        error = "";
        return true;
    }

    private static bool IsCardinalDirection(string token) => token is "N" or "NE" or "E" or "SE" or "S" or "SW" or "W" or "NW";

    private static PR ParseClimbMaintain(string? arg)
    {
        if (arg is null)
        {
            return PR.Fail("requires an altitude argument");
        }

        string trimmed = arg.Trim();
        if (trimmed.Equals("PA", StringComparison.OrdinalIgnoreCase))
        {
            return PR.Ok(new MaintainPresentAltitudeCommand());
        }

        if (trimmed.Length > 1 && trimmed[0] is 'A' or 'a' or 'B' or 'b')
        {
            AltitudeAssignmentModifier modifier = trimmed[0] is 'A' or 'a'
                ? AltitudeAssignmentModifier.AtOrAbove
                : AltitudeAssignmentModifier.AtOrBelow;
            int? restrictedAltitude = AltitudeResolver.Resolve(trimmed[1..]);
            return restrictedAltitude is null
                ? PR.Fail($"invalid altitude '{arg}'")
                : PR.Ok(new ClimbMaintainCommand(restrictedAltitude.Value, modifier));
        }

        int? altitude = AltitudeResolver.Resolve(trimmed);
        return altitude is null ? PR.Fail($"invalid altitude '{arg}'") : PR.Ok(new ClimbMaintainCommand(altitude.Value));
    }

    private static PR ParseWarp(string? arg, FixResolutionContext ctx)
    {
        // WARP <FRD|FIX> [heading] [altitude] [speed]
        // heading/altitude/speed are optional and slot-filled left-to-right.
        // A token fills `heading` only if it parses as int in [1,360]; otherwise heading is skipped
        // and the same token is tried against altitude (via AltitudeResolver), then speed (positive int).
        // Skipped slots default to null and the handler reuses the aircraft's current value.
        if (arg is null)
        {
            return PR.Fail("WARP requires a fix");
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;

        string[] parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 4)
        {
            return PR.Fail($"invalid warp format '{arg}' (expected fix [heading] [altitude] [speed])");
        }

        string posToken = parts[0].ToUpperInvariant();

        double lat,
            lon;
        // A warp names a place, not a fix the pilot flies to, so a bare FAA airport id (RHV) still names its airport.
        (double Lat, double Lon)? fixPos = FlownAliasFix.Position(navDb, posToken, ctx) ?? navDb.GetAirportPosition(posToken);
        if (fixPos is not null)
        {
            lat = fixPos.Value.Lat;
            lon = fixPos.Value.Lon;
        }
        else
        {
            if (NavaidCapabilities.TypedFrdRefusal(navDb, posToken, ctx) is { } refusal)
            {
                return PR.Fail(refusal);
            }

            LatLon? frd = FrdResolver.Resolve(posToken, navDb, ctx) ?? FrdResolver.ResolveLocation(posToken, navDb);
            if (frd is null)
            {
                return PR.Fail($"fix '{posToken}' not found");
            }

            lat = frd.Value.Lat;
            lon = frd.Value.Lon;
        }

        int? heading = null;
        int? altitude = null;
        int? speed = null;
        bool headingOpen = true;
        bool altitudeOpen = true;
        bool speedOpen = true;

        for (int i = 1; i < parts.Length; i++)
        {
            string token = parts[i];

            if (headingOpen)
            {
                if (int.TryParse(token, out int h) && (h >= 1) && (h <= 360))
                {
                    heading = h;
                    headingOpen = false;
                    continue;
                }
                headingOpen = false;
            }

            if (altitudeOpen)
            {
                int? alt = AltitudeResolver.Resolve(token);
                if (alt is not null)
                {
                    altitude = alt;
                    altitudeOpen = false;
                    continue;
                }
                altitudeOpen = false;
            }

            if (speedOpen)
            {
                if (int.TryParse(token, out int s) && (s > 0))
                {
                    speed = s;
                    speedOpen = false;
                    continue;
                }
            }

            return PR.Fail($"invalid warp argument '{token}' (no remaining slot accepts it)");
        }

        return PR.Ok(new WarpCommand(posToken, lat, lon, heading is null ? null : new MagneticHeading(heading.Value), altitude, speed));
    }

    private static PR ParseWarpGround(string arg)
    {
        // WARPG <nodeRef>    — e.g., WARPG #42
        // WARPG @<parking>   — e.g., WARPG @B12
        // WARPG $<spot>      — e.g., WARPG $9
        // WARPG <tw1> <tw2>  — e.g., WARPG C B
        string[] parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1 && NodeRefToken.IsNodeReference(parts[0]))
        {
            return PR.Ok(new WarpGroundCommand("", "", NodeRefToken.ParseNodeId(parts[0])));
        }

        if (parts.Length == 1 && parts[0].StartsWith('@') && parts[0].Length > 1)
        {
            return PR.Ok(new WarpGroundCommand("", "", ParkingName: parts[0][1..]));
        }

        if (parts.Length == 1 && parts[0].StartsWith('$') && parts[0].Length > 1)
        {
            return PR.Ok(new WarpGroundCommand("", "", SpotName: parts[0][1..].ToUpperInvariant()));
        }

        if (parts.Length != 2)
        {
            return PR.Fail($"invalid WARPG format '{arg}' (expected nodeRef, @parking, $spot, or tw1 tw2)");
        }

        return PR.Ok(new WarpGroundCommand(parts[0].ToUpperInvariant(), parts[1].ToUpperInvariant()));
    }

    private static bool IsFinalApproachSpeedKeyword(string arg) => arg.Trim().ToUpperInvariant() is "RFAS" or "FAS";

    private static PR ParseForceSpeed(string? arg)
    {
        if ((arg is not null) && IsFinalApproachSpeedKeyword(arg))
        {
            return PR.Ok(new ForceFinalApproachSpeedCommand());
        }

        if (arg is null || !int.TryParse(arg, out int speed))
        {
            return PR.Fail($"invalid force speed '{arg}'");
        }

        return PR.Ok(new ForceSpeedCommand(speed));
    }

    private static PR ParseSpeed(string? arg, bool force = false)
    {
        if (arg is null)
        {
            return PR.Fail("speed requires an argument");
        }

        // Check for trailing +/- modifier
        if (arg.EndsWith('+') && int.TryParse(arg[..^1], out int floorSpeed))
        {
            return PR.Ok(new SpeedCommand(floorSpeed, SpeedModifier.Floor, force));
        }

        if (arg.EndsWith('-') && int.TryParse(arg[..^1], out int ceilSpeed))
        {
            return PR.Ok(new SpeedCommand(ceilSpeed, SpeedModifier.Ceiling, force));
        }

        // SPD M.80 or SPD M80 → delegate to Mach
        if (arg.StartsWith('M') || arg.StartsWith('m'))
        {
            return ParseMach(arg[1..]);
        }

        // SPD RFAS / SPD FAS — the same command as bare RFAS
        if (IsFinalApproachSpeedKeyword(arg))
        {
            return force
                ? PR.Fail("SPEEDF does not take RFAS; use SPD RFAS, or SPDN RFAS to set it instantly")
                : PR.Ok(new ReduceToFinalApproachSpeedCommand());
        }

        // SPD {speed} {termination_fix} — speed until waypoint, then resume normal
        string[] speedParts = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (!int.TryParse(speedParts[0], out int speed))
        {
            return PR.Fail($"invalid speed '{arg}'");
        }

        if ((speed == 0) && (speedParts.Length == 1))
        {
            return PR.Ok(new ResumeNormalSpeedCommand());
        }

        if (speedParts.Length == 1)
        {
            return PR.Ok(new SpeedCommand(speed, SpeedModifier.None, force));
        }

        // Second token must be a single word (no spaces) — if it contains spaces,
        // the extra tokens belong to a subsequent command, not to SPD.
        if (speedParts[1].Contains(' '))
        {
            return PR.Fail($"invalid speed argument '{arg}'");
        }

        // Second token must not be a known command verb — if it is, it belongs to the next command.
        string secondUpper = speedParts[1].ToUpperInvariant();
        if (CommandRegistry.AliasToCanonicType.ContainsKey(secondUpper))
        {
            return PR.Fail($"'{secondUpper}' is a command, not a waypoint");
        }

        // Single termination waypoint — ignored for now (not yet modeled),
        // but parse successfully so scenario validation passes
        return PR.Ok(new SpeedCommand(speed, SpeedModifier.None, force));
    }

    private static PR ParseExpedite(string? arg)
    {
        if (arg is null)
        {
            return PR.Ok(new ExpediteCommand());
        }

        int? altitude = AltitudeResolver.Resolve(arg);
        if (altitude is null)
        {
            return PR.Fail($"EXP does not understand '{arg}' — expected an altitude");
        }

        return PR.Ok(new ExpediteCommand(altitude.Value));
    }

    /// <summary>
    /// Validates the optional trailing NODEL flag for EXIT/LAND. After the first token there
    /// may be either nothing or exactly the literal NODEL; any other or extra token is rejected
    /// so a mistyped flag isn't silently dropped (which would auto-delete an aircraft the
    /// controller meant to keep).
    /// </summary>
    internal static bool TryParseNoDeleteFlag(
        string[] tokens,
        string verb,
        out bool noDelete,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out string? error
    )
    {
        noDelete = false;
        error = null;

        if (tokens.Length == 1)
        {
            return true;
        }

        if (tokens.Length > 2)
        {
            error = $"{verb} does not understand extra arguments: '{string.Join(' ', tokens[2..])}'";
            return false;
        }

        if (!tokens[1].Equals("NODEL", StringComparison.OrdinalIgnoreCase))
        {
            error = $"{verb} does not understand '{tokens[1]}' — expected NODEL";
            return false;
        }

        noDelete = true;
        return true;
    }

    internal static PR ParseMach(string arg)
    {
        // Accept ".82", "0.82", or "82" (hundredths)
        string trimmed = arg.Trim();

        if (trimmed.StartsWith('.'))
        {
            trimmed = "0" + trimmed;
        }

        if (double.TryParse(trimmed, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double mach))
        {
            // If value >= 1, treat as hundredths (e.g., "82" → 0.82)
            if (mach >= 1.0)
            {
                mach /= 100.0;
            }

            if (mach > 0 && mach < 1.0)
            {
                return PR.Ok(new MachCommand(mach));
            }
        }

        return PR.Fail($"invalid Mach number '{arg}'");
    }

    private static ParsedCommand ParsePatternSize(string arg)
    {
        if (
            double.TryParse(arg.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double size)
            && size > 0
        )
        {
            return new PatternSizeCommand(size);
        }

        return new UnsupportedCommand($"PS {arg}");
    }

    private static PR ParseExtendPattern(string? arg)
    {
        if (arg is null)
        {
            return PR.Ok(new ExtendPatternCommand());
        }

        string token = arg.Trim();
        if (token.Length == 0)
        {
            return PR.Ok(new ExtendPatternCommand());
        }

        PatternEntryLeg? leg = ParsePatternLegToken(token);
        if (leg is null)
        {
            return PR.Fail($"unknown leg '{arg}', expected UPWIND/UW, CROSSWIND/CW, or DOWNWIND/DW");
        }

        return PR.Ok(new ExtendPatternCommand(leg));
    }

    private static PatternEntryLeg? ParsePatternLegToken(string token)
    {
        return token.ToUpperInvariant() switch
        {
            "UPWIND" or "UW" => PatternEntryLeg.Upwind,
            "CROSSWIND" or "CW" => PatternEntryLeg.Crosswind,
            "DOWNWIND" or "DW" => PatternEntryLeg.Downwind,
            _ => null,
        };
    }

    private static ParsedCommand ParseSTurns(string? arg, TurnDirection direction)
    {
        if (arg is null)
        {
            return direction == TurnDirection.Left ? new MakeLeftSTurnsCommand() : new MakeRightSTurnsCommand();
        }

        if (int.TryParse(arg.Trim(), out int count) && count >= 1 && count <= 10)
        {
            return direction == TurnDirection.Left ? new MakeLeftSTurnsCommand(count) : new MakeRightSTurnsCommand(count);
        }

        return new UnsupportedCommand($"{(direction == TurnDirection.Left ? "MLS" : "MRS")} {arg}");
    }

    private static ParsedCommand ParseOffsetPattern(string? arg, TurnDirection direction)
    {
        if (arg is null || arg.Trim().Length == 0)
        {
            return direction == TurnDirection.Left ? new OffsetLeftPatternCommand() : new OffsetRightPatternCommand();
        }

        if (double.TryParse(arg.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double nm))
        {
            return direction == TurnDirection.Left ? new OffsetLeftPatternCommand(nm) : new OffsetRightPatternCommand(nm);
        }

        return new UnsupportedCommand($"{(direction == TurnDirection.Left ? "OFL" : "OFR")} {arg}");
    }

    private static (BlockCondition Condition, string Remainder)? ParseAtfnCondition(string input)
    {
        // "ATFN 10 SPD 180" → condition=DistanceFinalCondition(10), remainder="SPD 180"
        string[] parts = input.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
        {
            _lastBlockFailure = "ATFN requires distance and a command";
            return null;
        }

        if (!double.TryParse(parts[1], out double distNm) || distNm <= 0)
        {
            _lastBlockFailure = $"invalid ATFN distance '{parts[1]}'";
            return null;
        }

        string remainder = string.Join(' ', parts.Skip(2));
        return (new DistanceFinalCondition(distNm), remainder);
    }

    private static PR ParseTurnRate(string? arg)
    {
        if (arg is null or "")
        {
            return PR.Ok(new ClearTurnRateCommand());
        }

        if (double.TryParse(arg.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double rate))
        {
            if (rate == 0)
            {
                return PR.Ok(new ClearTurnRateCommand());
            }

            if ((rate >= 0.5) && (rate <= 45.0))
            {
                return PR.Ok(new SetTurnRateCommand(rate));
            }
        }

        return PR.Fail($"Turn rate must be 0.5-45 deg/sec, got '{arg}'");
    }

    private static PR ParseInt(string? arg, Func<int, ParsedCommand> factory)
    {
        if (arg is null || !int.TryParse(arg, out int value))
        {
            return PR.Fail($"invalid number '{arg}'");
        }

        return PR.Ok(factory(value));
    }

    /// <summary>Most catch-up minutes <c>HFROFF {airport} {minutes}</c> takes.</summary>
    private const int MaxHfroffIntervalMinutes = 30;

    private static PR ParseDisarmHoldForRelease(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("HFROFF requires an airport");
        }

        string[] tokens = arg.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string airport = tokens[0].ToUpperInvariant();
        if (tokens.Length == 1)
        {
            return PR.Ok(new DisarmHoldForReleaseCommand(airport, null));
        }

        if ((tokens.Length == 2) && int.TryParse(tokens[1], out int minutes) && (minutes >= 1) && (minutes <= MaxHfroffIntervalMinutes))
        {
            return PR.Ok(new DisarmHoldForReleaseCommand(airport, minutes * 60));
        }

        return PR.Fail($"HFROFF syntax: HFROFF <airport> [minutes 1-{MaxHfroffIntervalMinutes}]");
    }

    private static PR ParseRelease(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("REL requires an airport or callsign");
        }

        string[] tokens = arg.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string target = tokens[0].ToUpperInvariant();

        if (tokens.Length == 1)
        {
            return PR.Ok(new ReleaseDepartureCommand(target));
        }

        if (tokens.Length == 2 && int.TryParse(tokens[1], out int minutes) && minutes > 0)
        {
            return PR.Ok(new ReleaseDepartureCommand(target, minutes * 60));
        }

        return PR.Fail("REL syntax: REL <airport|callsign> [interval-minutes]");
    }

    /// <summary>
    /// <c>ARWY [airport] {runway}…</c>: splits the airport from the runway tokens and nothing more — it never fails, so
    /// every malformed ARWY reaches the global arm, which answers it in its own words. The first token is the airport
    /// exactly when it is neither runway-shaped nor <c>NONE</c>, or when it is runway-shaped but no runway can bear its number
    /// and it is a known airport followed only by runway tokens or <c>NONE</c> (<c>ARWY D86 13 31</c>); a bare airport is the
    /// show form (empty text), and no tokens at all is an airport-less, runway-less command the arm refuses.
    /// </summary>
    private static PR ParseActiveRunways(string? arg)
    {
        string[] tokens = (arg ?? "").ToUpperInvariant().Split(ActiveRunwayListParser.Separators, StringSplitOptions.RemoveEmptyEntries);
        bool namesAirport = (tokens.Length > 0) && (tokens[0] != "NONE") && (!IsActiveRunwayToken(tokens[0]) || IsRunwayShapedAirport(tokens));
        string? airport = namesAirport ? tokens[0] : null;
        string[] runways = namesAirport ? tokens[1..] : tokens;
        return PR.Ok(new ActiveRunwaysCommand(airport, string.Join(' ', runways)));
    }

    /// <summary>
    /// A runway-shaped first token that is still the airport (<c>D86</c> in <c>ARWY D86 13 31</c>): its number is above 36, so
    /// it cannot be a runway, the navigation data knows it as an airport, and at least one token follows, every one a runway
    /// token or <c>NONE</c>. A possible runway (<c>01L</c>, <c>A30</c>) stays a runway even where an airport has that name, and a
    /// lone <c>ARWY D86</c> stays a runway.
    /// </summary>
    private static bool IsRunwayShapedAirport(string[] tokens) =>
        (tokens.Length > 1)
        && (int.TryParse(tokens[0].AsSpan().TrimStart("DA").TrimEnd("LCR"), out int number) && (number > 36))
        && tokens[1..].All(token => IsActiveRunwayToken(token) || (token == "NONE"))
        && (NavigationDatabase.Instance.GetAirportPosition(tokens[0]) is not null);

    /// <summary>
    /// An upper-cased token's runway shape: an optional <c>D</c>/<c>A</c>, one or two digits, an optional L/C/R. This is
    /// broader than <see cref="ActiveRunwayListParser"/>'s own pattern (which accepts only 1–36) on purpose: the
    /// airport/runway split needs only the shape, and the list parser judges the number when the command fires, so
    /// <c>ARWY OAK 99</c> is refused as <c>Not a runway: 99</c> rather than taking 99 as an airport.
    /// </summary>
    private static bool IsActiveRunwayToken(string token)
    {
        ReadOnlySpan<char> rest = token;
        if ((rest.Length > 0) && (rest[0] is 'D' or 'A'))
        {
            rest = rest[1..];
        }

        if ((rest.Length > 0) && (rest[^1] is 'L' or 'C' or 'R'))
        {
            rest = rest[..^1];
        }

        return (rest.Length is 1 or 2) && (char.IsAsciiDigit(rest[0])) && (char.IsAsciiDigit(rest[^1]));
    }

    /// <summary>
    /// Parses the CFR argument. No arg → immediate release. <c>OFF</c> / <c>CANCEL</c> → clear the
    /// window. <c>CHECK</c> / <c>STATUS</c> → report the window without changing it. A 3–4 digit HHMM in
    /// 0000..2359 → a release around that assigned Zulu time.
    /// </summary>
    private static PR ParseCfr(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Ok(new CfrDepartureCommand(null, CfrAction.Set));
        }

        string token = arg.Trim().ToUpperInvariant();
        if (token is "OFF" or "CANCEL")
        {
            return PR.Ok(new CfrDepartureCommand(null, CfrAction.Clear));
        }

        if (token is "CHECK" or "STATUS")
        {
            return PR.Ok(new CfrDepartureCommand(null, CfrAction.Check));
        }

        if (token.Length is 3 or 4 && int.TryParse(token, out int hhmm) && hhmm is >= 0 and <= 2359 && hhmm % 100 < 60)
        {
            return PR.Ok(new CfrDepartureCommand(hhmm, CfrAction.Set));
        }

        return PR.Fail("CFR syntax: CFR [HHMM | OFF | CHECK]");
    }

    /// <summary>
    /// Parses the TIMER argument. Set form: <c>&lt;duration&gt; [message]</c> where duration is
    /// <c>mm:ss</c> or bare seconds and the rest is free-text (defaults to "timer expired" at fire
    /// time). Cancel form: <c>CANCEL &lt;id&gt;</c> or <c>CANCEL ALL</c>.
    /// </summary>
    private static PR ParseTimer(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("TIMER requires a duration (mm:ss or seconds) or CANCEL");
        }

        string trimmed = arg.Trim();
        int firstSpace = trimmed.IndexOf(' ');
        string firstToken = firstSpace < 0 ? trimmed : trimmed[..firstSpace];
        string rest = firstSpace < 0 ? "" : trimmed[(firstSpace + 1)..].Trim();

        if (firstToken.Equals("CANCEL", StringComparison.OrdinalIgnoreCase))
        {
            if (rest.Equals("ALL", StringComparison.OrdinalIgnoreCase))
            {
                return PR.Ok(new TimerCommand(null, null, IsCancel: true, CancelId: null, CancelAll: true));
            }

            if (int.TryParse(rest, out int id) && id >= 0)
            {
                return PR.Ok(new TimerCommand(null, null, IsCancel: true, CancelId: id, CancelAll: false));
            }

            return PR.Fail("TIMER CANCEL requires a timer id or ALL");
        }

        if (!TryParseDuration(firstToken, out int seconds))
        {
            return PR.Fail($"invalid timer duration '{firstToken}' (expected mm:ss or seconds)");
        }

        string? message = rest.Length > 0 ? rest : null;
        return PR.Ok(new TimerCommand(seconds, message, IsCancel: false, CancelId: null, CancelAll: false));
    }

    /// <summary>
    /// Parses the BM argument. A bare remainder is the new bookmark's name, so the sub-verbs
    /// (<c>ADD</c>, <c>LIST</c>, <c>REN</c>, <c>DEL</c>, <c>GO</c>, <c>NEXT</c>, <c>PREV</c>) shadow
    /// any name starting with one of those words — <c>BM ADD &lt;name&gt;</c> is the escape hatch.
    /// </summary>
    private static PR ParseBookmark(string? arg)
    {
        string trimmed = (arg ?? "").Trim();
        if (trimmed.Length == 0)
        {
            return PR.Ok(new BookmarkCommand(BookmarkAction.Add, null, null));
        }

        int firstSpace = trimmed.IndexOf(' ');
        string verb = (firstSpace < 0 ? trimmed : trimmed[..firstSpace]).ToUpperInvariant();
        string rest = firstSpace < 0 ? "" : trimmed[(firstSpace + 1)..].Trim();

        return verb switch
        {
            "ADD" => PR.Ok(new BookmarkCommand(BookmarkAction.Add, null, NullIfEmpty(rest))),
            "LIST" => PR.Ok(new BookmarkCommand(BookmarkAction.List, null, null)),
            "NEXT" => PR.Ok(new BookmarkCommand(BookmarkAction.Next, null, null)),
            "PREV" => PR.Ok(new BookmarkCommand(BookmarkAction.Prev, null, null)),
            "DEL" or "DELETE" => ParseBookmarkDelete(rest),
            "REN" or "RENAME" => ParseBookmarkRename(rest),
            "GO" or "GOTO" => TimelineBookmark.TryNormalizeId(rest, out string? goId)
                ? PR.Ok(new BookmarkCommand(BookmarkAction.Goto, goId, null))
                : PR.Fail("BM GO requires a bookmark id"),
            _ => PR.Ok(new BookmarkCommand(BookmarkAction.Add, null, trimmed)),
        };
    }

    /// <summary>Parses the FLAG argument: the whole remainder is the note, and there must be one.</summary>
    private static PR ParseFlag(string? arg) => string.IsNullOrWhiteSpace(arg) ? PR.Fail("FLAG requires a note") : PR.Ok(new FlagCommand(arg.Trim()));

    private static PR ParseBookmarkDelete(string rest)
    {
        if (rest.Equals("ALL", StringComparison.OrdinalIgnoreCase))
        {
            return PR.Ok(new BookmarkCommand(BookmarkAction.DeleteAll, null, null));
        }

        return TimelineBookmark.TryNormalizeId(rest, out string? id)
            ? PR.Ok(new BookmarkCommand(BookmarkAction.Delete, id, null))
            : PR.Fail("BM DEL requires a bookmark id or ALL");
    }

    private static PR ParseBookmarkRename(string rest)
    {
        int space = rest.IndexOf(' ');
        string idToken = space < 0 ? rest : rest[..space];
        string name = space < 0 ? "" : rest[(space + 1)..].Trim();
        return TimelineBookmark.TryNormalizeId(idToken, out string? id)
            ? PR.Ok(new BookmarkCommand(BookmarkAction.Rename, id, NullIfEmpty(name)))
            : PR.Fail("BM REN requires a bookmark id");
    }

    private static string? NullIfEmpty(string value) => value.Length > 0 ? value : null;

    /// <summary>Parses a <c>mm:ss</c> or bare-seconds duration token into total seconds (&gt; 0).</summary>
    internal static bool TryParseDuration(string token, out int seconds)
    {
        seconds = 0;
        int colon = token.IndexOf(':');
        if (colon >= 0)
        {
            string minPart = token[..colon];
            string secPart = token[(colon + 1)..];
            if (!int.TryParse(minPart, out int mins) || !int.TryParse(secPart, out int secs) || mins < 0 || secs < 0 || secs >= 60)
            {
                return false;
            }

            seconds = (mins * 60) + secs;
            return seconds > 0;
        }

        if (int.TryParse(token, out int bare) && bare > 0)
        {
            seconds = bare;
            return true;
        }

        return false;
    }

    private static PR ParseConsolidate(string? arg, bool full)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("consolidate requires two TCP codes");
        }

        string[] parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
        {
            return PR.Fail("consolidate requires exactly two TCP codes");
        }

        return PR.Ok(new ConsolidateCommand(parts[0].ToUpperInvariant(), parts[1].ToUpperInvariant(), full));
    }

    private static PR ParseDeconsolidate(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("deconsolidate requires a TCP code");
        }

        return PR.Ok(new DeconsolidateCommand(arg.Trim().ToUpperInvariant()));
    }

    private static PR ParseChangeDestination(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("change destination requires an airport code");
        }

        return PR.Ok(new ChangeDestinationCommand(arg.Trim().ToUpperInvariant()));
    }

    private static PR ParseCreateFlightPlan(string? arg, string flightRules)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("create flight plan requires type altitude route");
        }

        string[] parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
        {
            return PR.Fail("create flight plan requires type altitude route");
        }

        string aircraftType = parts[0].ToUpperInvariant();
        if (ParseCreateFlightPlanAltitude(parts[1].ToUpperInvariant(), flightRules) is not { } parsed)
        {
            return PR.Fail($"invalid altitude '{parts[1]}'");
        }

        string route = string.Join(" ", parts.Skip(2).Select(p => p.ToUpperInvariant()));
        return PR.Ok(new CreateFlightPlanCommand(parsed.Rules, aircraftType, parsed.Altitude, route));
    }

    /// <summary>
    /// The altitude of a typed <c>FP</c> / <c>VP</c>. A VFR plan's altitude reads as every command's does
    /// (<see cref="ParseVfrPlanAltitude"/>). An IFR plan's is a number
    /// in hundreds (above 999, feet), <c>OTP/NNN</c> the same way, or one of the other IFR forms
    /// <see cref="FlightPlanAltitude.Parse"/> accepts (<c>OTP</c>, <c>A170</c>, <c>170/SJC/110</c>). VFR-on-top files
    /// under the rules <c>OTP</c> so the notation survives to the filed altitude.
    /// </summary>
    /// <returns>The rules and the altitude, or null for a malformed altitude.</returns>
    private static (string Rules, PlannedAltitude Altitude)? ParseCreateFlightPlanAltitude(string altitudeText, string flightRules)
    {
        if (flightRules == "VFR")
        {
            return ParseVfrPlanAltitude(altitudeText) is { } vfrFeet ? ("VFR", FlightPlanAltitude.FromRulesAndFeet("VFR", vfrFeet)) : null;
        }

        if (ParseHundredsAltitude(altitudeText) is { } hundreds)
        {
            return hundreds;
        }

        return FlightPlanAltitude.Parse(altitudeText) is ("IFR", { } altitude) ? (altitude.IsVfrOnTop ? "OTP" : "IFR", altitude) : null;
    }

    /// <summary>
    /// A VFR plan's altitude, read by <see cref="AltitudeResolver.Resolve"/> (55 and 055 = 5,500 ft, 5500 = 5,500 ft); a
    /// bare zero (0, 00, 000) is the plan with no altitude.
    /// </summary>
    /// <returns>Feet, 0 for no altitude, or null when the text is not an altitude.</returns>
    private static int? ParseVfrPlanAltitude(string text) =>
        ((text.Length is >= 1 and <= 3) && text.All(c => c == '0')) ? 0 : AltitudeResolver.Resolve(text);

    /// <summary>
    /// An IFR plan's numeric altitude, <c>NNN</c> or <c>OTP/NNN</c>: hundreds of feet up to 999, feet above that. The
    /// <c>OTP/</c> prefix files under the rules <c>OTP</c>.
    /// </summary>
    /// <returns>The rules and the altitude, or null when the text (after any <c>OTP/</c>) is not a number.</returns>
    private static (string Rules, PlannedAltitude Altitude)? ParseHundredsAltitude(string text)
    {
        bool otp = text.StartsWith("OTP/", StringComparison.Ordinal);
        if (!int.TryParse(otp ? text[4..] : text, out int raw))
        {
            return null;
        }

        string rules = otp ? "OTP" : "IFR";
        int feet = raw <= 999 ? raw * 100 : raw;
        return (rules, FlightPlanAltitude.FromRulesAndFeet(rules, feet));
    }

    private static PR ParseAbbreviatedFlightPlan(string? arg)
    {
        ParseResult<CreateAbbreviatedFlightPlanCommand> fields = ReadAbbreviatedFlightPlanFields(arg);
        return fields.Value is { } command ? PR.Ok(command) : PR.Fail(fields.Reason!);
    }

    /// <summary>
    /// Reads the optional fields of a DA (abbreviated flight plan, STARS Flight Data) entry, in any order, as
    /// docs/crc/stars.md Table 12 lists them: a 4-digit octal beacon code, scratchpad 1 (a backtick or Δ followed by
    /// up to four characters), scratchpad 2 (a plus sign followed by up to four characters), the aircraft type (2 to 4
    /// alphanumerics starting with a letter, optionally a slash and a one-character equipment code), a 3-digit
    /// altitude in hundreds of feet, and the flight rules (.V, .P or .E; VFR by default). Both the typed command
    /// and the CRC keyboard path read DA through this one reader.
    /// </summary>
    /// <param name="arg">The fields after the verb (and, on the CRC path, after the aircraft ID), space separated.</param>
    /// <returns>
    /// The command, or a failure naming the first token that is none of the fields. A scratchpad is read up to four
    /// characters; the facility's own limit is the caller's to apply.
    /// </returns>
    public static ParseResult<CreateAbbreviatedFlightPlanCommand> ReadAbbreviatedFlightPlanFields(string? arg)
    {
        var fields = new CreateAbbreviatedFlightPlanCommand(null, null, null, null, null, "VFR");
        if (string.IsNullOrWhiteSpace(arg))
        {
            return ParseResult<CreateAbbreviatedFlightPlanCommand>.Ok(fields);
        }

        foreach (string token in arg.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (ApplyAbbreviatedFlightPlanField(fields, token.ToUpperInvariant()) is not { } next)
            {
                return ParseResult<CreateAbbreviatedFlightPlanCommand>.Fail(AbbreviatedFlightPlanRefusal(token));
            }

            fields = next;
        }

        return ParseResult<CreateAbbreviatedFlightPlanCommand>.Ok(fields);
    }

    private static CreateAbbreviatedFlightPlanCommand? ApplyAbbreviatedFlightPlanField(CreateAbbreviatedFlightPlanCommand fields, string upper)
    {
        if (DaFlightRules(upper) is { } rules)
        {
            return fields with { FlightRules = rules };
        }

        if ((upper[0] is '`' or '\u0394') && IsDaScratchpadText(upper[1..]))
        {
            return fields with { Scratchpad1 = upper[1..] };
        }

        if ((upper[0] == '+') && IsDaScratchpadText(upper[1..]))
        {
            return fields with { Scratchpad2 = upper[1..] };
        }

        if (IsDaBeacon(upper))
        {
            return fields with { BeaconCode = uint.Parse(upper, CultureInfo.InvariantCulture) };
        }

        if (IsDaAltitude(upper))
        {
            return fields with { CruiseAltitude = int.Parse(upper, CultureInfo.InvariantCulture) * 100 };
        }

        return IsDaAircraftType(upper) ? fields with { AircraftType = upper } : null;
    }

    private static string? DaFlightRules(string upper) =>
        upper switch
        {
            ".V" => "VFR",
            ".P" => "OTP",
            ".E" => "IFR",
            _ => null,
        };

    private static bool IsDaBeacon(string upper) => (upper.Length == 4) && upper.All(c => c is >= '0' and <= '7');

    private static bool IsDaAltitude(string upper) => (upper.Length == 3) && upper.All(char.IsAsciiDigit);

    private static bool IsDaScratchpadText(string text) =>
        (text.Length is >= 1 and <= 4) && text.All(c => char.IsAsciiLetterOrDigit(c) || (c is '+' or '.' or '*' or '/' or '`' or '\u0394'));

    private static bool IsDaAircraftType(string upper)
    {
        string[] parts = upper.Split('/');
        string type = parts[0];
        bool typeOk = (type.Length is >= 2 and <= 4) && char.IsAsciiLetter(type[0]) && type.All(char.IsAsciiLetterOrDigit);
        return typeOk && ((parts.Length == 1) || ((parts.Length == 2) && (parts[1].Length == 1) && char.IsAsciiLetterOrDigit(parts[1][0])));
    }

    private static string AbbreviatedFlightPlanRefusal(string token)
    {
        string[] airports = token.Split('*');
        bool departureDestination = (airports.Length == 2) && airports.All(a => (a.Length > 0) && a.All(char.IsAsciiLetterOrDigit));
        return departureDestination
            ? $"{token}: departure*destination is not a DA field"
            : $"{token} is not a DA field (beacon, `SP1, +SP2, type, altitude, .V/.P/.E)";
    }

    /// <summary>
    /// Recognizes the optional full-strip id-form prefix that strip-tab
    /// commands (STRIPD/STRIPO/AN/STRIP) use to address a specific full strip —
    /// a departure/scanned copy <c>STRIP_…</c> (most importantly a scanned copy
    /// <c>STRIP_{callsign}_{shortGuid}</c> sharing its callsign with the
    /// original) or an arrival strip <c>ARRIVAL_{callsign}</c>. Match is
    /// case-insensitive.
    /// </summary>
    private static bool IsFullStripIdToken(string token) =>
        token.StartsWith("STRIP_", StringComparison.OrdinalIgnoreCase) || token.StartsWith("ARRIVAL_", StringComparison.OrdinalIgnoreCase);

    private static PR ParseStripDelete(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Ok(new StripDeleteCommand());
        }
        string trimmed = arg.Trim();
        if (IsFullStripIdToken(trimmed) && !trimmed.Contains(' '))
        {
            return PR.Ok(new StripDeleteCommand(trimmed));
        }
        return PR.Fail($"STRIPD takes no argument or a STRIP_<id>/ARRIVAL_<id> token (got '{trimmed}')");
    }

    private static PR ParseStripOffset(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Ok(new StripOffsetCommand());
        }
        string trimmed = arg.Trim();
        if (IsFullStripIdToken(trimmed) && !trimmed.Contains(' '))
        {
            return PR.Ok(new StripOffsetCommand(trimmed));
        }
        return PR.Fail($"STRIPO takes no argument or a STRIP_<id>/ARRIVAL_<id> token (got '{trimmed}')");
    }

    private static PR ParseStripAnnotate(string arg)
    {
        string[] parts = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return PR.Fail($"invalid strip annotation box '{arg}'");
        }

        // Optional leading STRIP_<id> token: <c>AN STRIP_<id> 3 [text]</c>.
        // Peeled off here so the rest of the parser is unchanged. UI emit
        // sites that target a scanned copy use this form; terminal users
        // typing <c>AN 3 RV</c> hit the no-id branch.
        string? stripId = null;
        if (IsFullStripIdToken(parts[0]))
        {
            stripId = parts[0];
            if (parts.Length < 2)
            {
                return PR.Fail($"AN with strip id requires a box (got '{arg}')");
            }
            parts = parts[1].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                return PR.Fail($"AN with strip id requires a box (got '{arg}')");
            }
        }

        string boxToken = parts[0].ToLowerInvariant();

        // Canonicalize the three accepted forms into the three-character set
        // {"1".."9", "8a", "8b"}. "1".."9" pass through; "10".."18" alias to
        // "1".."9"; "8a" / "8b" normalize case.
        string canonical;
        if (boxToken is "8a" or "8b")
        {
            canonical = boxToken;
        }
        else if (int.TryParse(boxToken, out int box))
        {
            if (box >= 10 && box <= 18)
            {
                box -= 9;
            }
            if (box < 1 || box > 9)
            {
                return PR.Fail($"invalid strip annotation box {box} (expected 1-9, 10-18, 8a, or 8b)");
            }
            canonical = box.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            return PR.Fail($"invalid strip annotation box '{parts[0]}' (expected 1-9, 10-18, 8a, or 8b)");
        }

        string? text = parts.Length > 1 ? parts[1].Trim() : null;
        return PR.Ok(new StripAnnotateCommand(canonical, text, stripId));
    }

    private const int HalfStripMaxLines = 6;

    /// <summary>
    /// A parsed bay reference: the owning facility, the bay name, and an optional
    /// rack. <see cref="Rack"/> is the 0-based internal index (the wire is 1-based).
    /// </summary>
    private readonly record struct BaySpec(string FacilityId, string BayName, int? Rack);

    /// <summary>
    /// Parses a facility-qualified bay-spec of the form <c>facility/bay[/rack]</c>.
    /// The facility segment is <b>required</b> — bay names are only unique within a
    /// facility, and a strips window opened for a non-student facility would
    /// otherwise be unable to address its own bays (SFO, SJC and PAO all own a bay
    /// named "Ground"). The bay segment may contain spaces ("OAK/Ground 1/2"). Rack
    /// is <b>1-based</b> on the wire and returned as a 0-based index; omitting it
    /// leaves <see cref="BaySpec.Rack"/> null.
    /// </summary>
    private static bool TryParseBaySpec(string spec, out BaySpec bay, out string? error)
    {
        bay = default;
        error = null;

        string[] segments = spec.Split('/');
        if (segments.Length < 2)
        {
            error = $"bay '{spec.Trim()}' must name its facility — use FACILITY/BAY[/rack] (e.g. OAK/Ground 1/2)";
            return false;
        }
        if (segments.Length > 3)
        {
            error = $"invalid bay spec '{spec.Trim()}' (expected FACILITY/BAY[/rack])";
            return false;
        }

        string facilityId = segments[0].Trim().ToUpperInvariant();
        string bayName = segments[1].Trim().ToUpperInvariant();
        if (facilityId.Length == 0 || bayName.Length == 0)
        {
            error = $"invalid bay spec '{spec.Trim()}' (expected FACILITY/BAY[/rack])";
            return false;
        }

        if (segments.Length == 2)
        {
            bay = new BaySpec(facilityId, bayName, null);
            return true;
        }

        if (!int.TryParse(segments[2], out int rackWire) || rackWire < 1)
        {
            error = $"invalid rack index '{segments[2]}' (expected 1-based positive integer)";
            return false;
        }

        bay = new BaySpec(facilityId, bayName, rackWire - 1);
        return true;
    }

    private static PR ParseHalfStripCreate(string arg)
    {
        string trimmed = arg.Trim();
        if (trimmed.Length == 0)
        {
            return PR.Fail("HS requires a bay name");
        }

        // Bay-spec / lines split: the bay-spec ends at either (a) a token
        // carrying a `/digits` rack suffix, in which case the bay name spans
        // every token up to and including that one, or (b) the first token —
        // when no rack suffix is present, the historical single-word-bay rule
        // applies. This lets multi-word bays like "Ground 1/2" coexist with
        // `HSC LCL VFR pattern\Touch and go` where "LCL" is the bay and "VFR
        // pattern" is line content. The first token that contains a `\` (line
        // separator) caps the search for a rack-suffix.
        List<string> headTokens = SplitWhitespace(trimmed);
        int lineStartIdx = -1;
        for (int i = 0; i < headTokens.Count; i++)
        {
            if (headTokens[i].Contains('\\', StringComparison.Ordinal))
            {
                lineStartIdx = i;
                break;
            }
        }

        int rackTokIdx = -1;
        int searchEnd = lineStartIdx < 0 ? headTokens.Count : lineStartIdx;
        for (int i = 0; i < searchEnd; i++)
        {
            if (LooksLikeRackSuffix(headTokens[i]))
            {
                rackTokIdx = i;
                break;
            }
        }

        int bayEnd; // exclusive index — tokens[0..bayEnd) form the bay-spec
        if (rackTokIdx >= 0)
        {
            bayEnd = rackTokIdx + 1;
        }
        else
        {
            bayEnd = 1;
        }

        string headPart = string.Join(' ', headTokens.Take(bayEnd));
        if (headPart.Length == 0)
        {
            return PR.Fail("HS requires a bay name");
        }

        if (!TryParseBaySpec(headPart, out BaySpec bay, out string? bayError))
        {
            return PR.Fail(bayError!);
        }

        string[] lines = [];
        if (bayEnd < headTokens.Count)
        {
            string linesPart = string.Join(' ', headTokens.Skip(bayEnd));
            lines = linesPart.Split('\\', StringSplitOptions.TrimEntries);
        }

        if (lines.Length > HalfStripMaxLines)
        {
            return PR.Fail($"HS supports at most {HalfStripMaxLines} lines (got {lines.Length})");
        }

        return PR.Ok(new HalfStripCreateCommand(bay.FacilityId, bay.BayName, bay.Rack, lines));
    }

    /// <summary>
    /// True when <paramref name="token"/> ends with a `/digit+` rack suffix —
    /// the part before the slash may be empty ("/2"), a bay tail ("1/2"), or
    /// a single-token bay-spec ("GROUND/2"). The post-slash portion must be
    /// digits only so a `\`-separated line-content token like "line1/2" is
    /// not mistaken for a rack boundary.
    /// </summary>
    private static bool LooksLikeRackSuffix(string token)
    {
        // Last slash, not first: the facility qualifier adds a leading segment, so
        // "OAK/Local1/2" must still read as a rack suffix while "OAK/Local" must not.
        int slashIdx = token.LastIndexOf('/');
        if (slashIdx < 0)
        {
            return false;
        }
        string after = token[(slashIdx + 1)..];
        if (after.Length == 0)
        {
            return false;
        }
        foreach (char c in after)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// True when the leading whitespace token of <paramref name="trimmed"/> is a
    /// bay specifier rather than half-strip content: bay specs are always
    /// facility-qualified (they contain a <c>/</c>) and never carry the <c>\</c>
    /// line separator. Replaces the old "no backslash AND another token follows"
    /// heuristic, which could not tell <c>HSD Ground</c> (delete the half-strip
    /// whose first line is "Ground") from a bay-scoped delete.
    /// </summary>
    private static bool HeadIsBaySpec(string trimmed, int spaceIdx)
    {
        ReadOnlySpan<char> head = spaceIdx > 0 ? trimmed.AsSpan(0, spaceIdx) : trimmed.AsSpan();
        return head.Contains('/') && !head.Contains('\\');
    }

    /// <summary>
    /// Parses HSA/HSD arguments. The first whitespace token is a bay scope when
    /// <see cref="HeadIsBaySpec"/> accepts it; otherwise the entire trimmed arg is
    /// the body (bay = null) and the lookup runs room-wide.
    /// </summary>
    private static PR ParseHalfStripMutate(string arg, bool isDelete)
    {
        string trimmed = arg.Trim();
        string? facilityId = null;
        string? bayName = null;
        int? rack = null;

        string[] tokens;
        if (trimmed.Length == 0)
        {
            tokens = [];
        }
        else
        {
            int spaceIdx = trimmed.IndexOf(' ');
            // First-token bay-spec peel does not apply when the head is an
            // HSTRIP_<guid> strip id — the strips UI and the CRC translator
            // always address half-strips by id (empty ones have no first-line
            // text). Mirrors SEP_/BLANK_ id-prefix handling in SEPD/BLANKD.
            bool headIsStripId = spaceIdx > 0 && trimmed.AsSpan(0, spaceIdx).StartsWith("HSTRIP_");
            if (headIsStripId)
            {
                // HSTRIP_id [line0\line1\...] — id is its own token, the rest
                // is backslash-separated payload with empty entries preserved
                // so the inline cell grid can clear a single cell (HSA only;
                // HSD's cap rejects any payload below).
                string head = trimmed[..spaceIdx];
                string rest = trimmed[(spaceIdx + 1)..].TrimStart();
                tokens = rest.Length == 0 ? [head] : [head, .. rest.Split('\\', StringSplitOptions.TrimEntries)];
            }
            else if (HeadIsBaySpec(trimmed, spaceIdx))
            {
                string head = spaceIdx > 0 ? trimmed[..spaceIdx] : trimmed;
                string rest = spaceIdx > 0 ? trimmed[(spaceIdx + 1)..].TrimStart() : "";
                if (!TryParseBaySpec(head, out BaySpec parsedBay, out string? bayError))
                {
                    return PR.Fail(bayError!);
                }

                facilityId = parsedBay.FacilityId;
                bayName = parsedBay.BayName;
                rack = parsedBay.Rack;
                tokens = rest.Length == 0 ? [] : rest.Split('\\', StringSplitOptions.TrimEntries);
            }
            else
            {
                tokens = trimmed.Split('\\', StringSplitOptions.TrimEntries);
            }
        }

        if (isDelete)
        {
            if (tokens.Length > 1)
            {
                return PR.Fail($"HSD takes at most one lookup key (got {tokens.Length} tokens)");
            }

            return PR.Ok(new HalfStripDeleteCommand(facilityId, bayName, rack, tokens));
        }

        // Amend: up to 1 key + 6 new lines = 7 tokens.
        if (tokens.Length > HalfStripMaxLines + 1)
        {
            return PR.Fail($"HSA supports at most {HalfStripMaxLines + 1} tokens (1 key + {HalfStripMaxLines} lines)");
        }

        return PR.Ok(new HalfStripAmendCommand(facilityId, bayName, rack, tokens));
    }

    // ── Full-strip move (extended; wire verb stays "STRIP") ───────

    private static PR ParseStripMove(string arg)
    {
        List<string> tokens = SplitWhitespace(arg);
        if (tokens.Count == 0)
        {
            return PR.Fail("STRIP requires a bay name");
        }

        return PR.Ok(new StripMoveCommand(tokens));
    }

    // ── Full-strip scan (copy to external facility's bay) ─────────

    private static PR ParseStripScan(string arg)
    {
        List<string> tokens = SplitWhitespace(arg);
        if (tokens.Count == 0)
        {
            return PR.Fail("SCAN requires a bay name");
        }

        return PR.Ok(new StripScanCommand(tokens));
    }

    // ── vTDLS ops config (facility + config id-or-name) ───────────

    /// <summary>
    /// <c>TDLSOPS &lt;facility&gt; &lt;config&gt;</c>. The config token runs to end of line because
    /// Facility Engineers name configurations freely and some contain spaces (BOS ships "Logan Sid").
    /// Resolution to an id happens server-side, where the facility's config list is known.
    /// </summary>
    private static PR ParseTdlsOpsConfig(string arg)
    {
        string trimmed = arg.Trim();
        int split = trimmed.IndexOf(' ');
        if (split <= 0)
        {
            return PR.Fail("TDLSOPS requires a facility and a configuration, e.g. TDLSOPS OAK OAKE");
        }

        string facility = trimmed[..split].Trim().ToUpperInvariant();
        string config = trimmed[(split + 1)..].Trim();
        if (config.Length == 0)
        {
            return PR.Fail("TDLSOPS requires a configuration name or id");
        }

        return PR.Ok(new TdlsOpsConfigCommand(facility, config));
    }

    // ── vTDLS send (nine positional fields separated by '|') ──────

    /// <summary>
    /// TDLSS carries the nine ClearanceDto fields in fixed order separated by '|':
    /// Expect | Sid | Transition | Climbout | Climbvia | InitialAlt | ContactInfo | DepFreq | LocalInfo.
    /// Empty fields between separators mean null. Exactly nine fields must be present.
    /// </summary>
    private static PR ParseTdlsSend(string arg)
    {
        string[] fields = arg.Split('|');
        if (fields.Length != 9)
        {
            return PR.Fail($"TDLSS requires nine '|'-separated fields, got {fields.Length}");
        }

        return PR.Ok(new TdlsSendCommand(fields));
    }

    // ── Half-strip move / offset / slide ──────────────────────────

    /// <summary>
    /// HSM emits the raw token list to the handler. Bay names can be multi-word
    /// (e.g. "Local 1"), so the destination spec spans multiple whitespace tokens
    /// and disambiguating "src-bay vs lookup-key vs dest-bay-name-prefix" requires
    /// the bay registry — only the handler has it. The parser only validates that
    /// at least one token is present.
    /// </summary>
    private static PR ParseHalfStripMove(string arg)
    {
        List<string> tokens = SplitWhitespace(arg);
        if (tokens.Count == 0)
        {
            return PR.Fail("HSM requires a destination bay");
        }

        return PR.Ok(new HalfStripMoveCommand(tokens));
    }

    private static PR ParseHalfStripOffsetOrSlide(string arg, bool isSlide)
    {
        string verb = isSlide ? "HSS" : "HSO";
        string trimmed = arg.Trim();
        string? facilityId = null;
        string? bayName = null;
        int? rack = null;
        string? lookupKey = null;

        if (trimmed.Length > 0)
        {
            List<string> parts = SplitWhitespace(trimmed);
            if (parts.Count == 1)
            {
                // Single token = lookup key (aircraft-scoped form omits it entirely).
                lookupKey = parts[0];
            }
            else if (parts.Count == 2)
            {
                if (!TryParseBaySpec(parts[0], out BaySpec parsedBay, out string? bayError))
                {
                    return PR.Fail(bayError!);
                }

                facilityId = parsedBay.FacilityId;
                bayName = parsedBay.BayName;
                rack = parsedBay.Rack;
                lookupKey = parts[1];
            }
            else
            {
                return PR.Fail($"{verb} accepts at most [facility/bay[/rack]] [key]");
            }
        }

        return isSlide
            ? PR.Ok(new HalfStripSlideCommand(facilityId, bayName, rack, lookupKey))
            : PR.Ok(new HalfStripOffsetCommand(facilityId, bayName, rack, lookupKey));
    }

    // ── Separators ────────────────────────────────────────────────

    private static PR ParseSeparatorCreate(string arg)
    {
        List<string> tokens = SplitWhitespace(arg);
        if (tokens.Count == 0)
        {
            return PR.Fail("SEP requires a style (H, W, R, or G) followed by a bay");
        }

        if (!TryParseSeparatorStyle(tokens[0], out SeparatorStyle style))
        {
            return PR.Fail($"invalid separator style '{tokens[0]}' (expected H, W, R, or G)");
        }

        if (tokens.Count < 2)
        {
            return PR.Fail("SEP requires a bay name after the style");
        }

        // Tokens[0] was the style; pass the rest as the positional args.
        var rest = new List<string>(tokens.Count - 1);
        for (int i = 1; i < tokens.Count; i++)
        {
            rest.Add(tokens[i]);
        }

        return PR.Ok(new SeparatorCreateCommand(style, rest));
    }

    private static PR ParseSeparatorDelete(string arg)
    {
        List<string> tokens = SplitWhitespace(arg);
        if (tokens.Count == 0)
        {
            return PR.Fail("SEPD requires a bay name");
        }

        return PR.Ok(new SeparatorDeleteCommand(tokens));
    }

    /// <summary>
    /// SEPM: move a separator to a new bay/rack/index by stripId.
    /// Wire: <c>SEPM &lt;stripId&gt; [&lt;facility&gt;/]&lt;bay&gt;/&lt;rack&gt;/&lt;index&gt;</c>. The handler resolves the destination.
    /// </summary>
    private static PR ParseSeparatorMove(string arg)
    {
        string trimmed = arg.Trim();
        if (trimmed.Length == 0)
        {
            return PR.Fail("SEPM requires a strip id and destination");
        }
        int spaceIdx = trimmed.IndexOf(' ');
        if (spaceIdx < 0)
        {
            return PR.Fail("SEPM requires a destination (bay/rack/index)");
        }
        string stripId = trimmed[..spaceIdx];
        string destSpec = trimmed[(spaceIdx + 1)..].Trim();
        if (stripId.Length == 0)
        {
            return PR.Fail("SEPM requires a strip id");
        }
        return PR.Ok(new SeparatorMoveCommand(stripId, SplitWhitespace(destSpec)));
    }

    /// <summary>
    /// RACKSORT: turn a rack's auto-sort on or off.
    /// Wire: <c>RACKSORT &lt;facility&gt;/&lt;bay&gt;/&lt;rack&gt; ON|OFF</c>. The state is the last token, so a
    /// multi-word bay name ("Ground 1") stays whole in the destination spec before it.
    /// </summary>
    private static PR ParseRackSort(string arg)
    {
        List<string> tokens = SplitWhitespace(arg);
        if (tokens.Count < 2)
        {
            return PR.Fail("RACKSORT requires facility/bay/rack and ON or OFF");
        }

        bool on;
        string state = tokens[^1].ToUpperInvariant();
        if (state == "ON")
        {
            on = true;
        }
        else if (state == "OFF")
        {
            on = false;
        }
        else
        {
            return PR.Fail($"invalid RACKSORT state '{tokens[^1]}' (expected ON or OFF)");
        }

        string destSpec = string.Join(' ', tokens.Take(tokens.Count - 1));
        if (!TryParseStripDest(destSpec, out string? facilityId, out string? bayName, out int? rack, out int? index, out string? error))
        {
            return PR.Fail(error!);
        }
        if (rack is not int rackVal || index is not null)
        {
            return PR.Fail("RACKSORT destination requires facility/bay/rack (rack 1-based, no index)");
        }

        return PR.Ok(new RackSortCommand(facilityId, bayName, rackVal, on));
    }

    private static PR ParseSeparatorEdit(string arg)
    {
        List<string> tokens = SplitWhitespace(arg);
        if (tokens.Count < 2)
        {
            return PR.Fail("SEPE requires a locator (bay/rack/index or stripId) and a new label");
        }

        return PR.Ok(new SeparatorEditCommand(tokens));
    }

    private static bool TryParseSeparatorStyle(string token, out SeparatorStyle style)
    {
        switch (token.Trim().ToUpperInvariant())
        {
            case "H":
            case "HANDWRITTEN":
                style = SeparatorStyle.Handwritten;
                return true;
            case "W":
            case "WHITE":
                style = SeparatorStyle.White;
                return true;
            case "R":
            case "RED":
                style = SeparatorStyle.Red;
                return true;
            case "G":
            case "GREEN":
                style = SeparatorStyle.Green;
                return true;
            default:
                style = SeparatorStyle.Handwritten;
                return false;
        }
    }

    // ── Blanks ────────────────────────────────────────────────────

    private static PR ParseBlankDelete(string arg)
    {
        List<string> tokens = SplitWhitespace(arg);
        if (tokens.Count == 0)
        {
            return PR.Fail("BLANKD requires a bay name");
        }

        return PR.Ok(new BlankDeleteCommand(tokens));
    }

    /// <summary>
    /// BLANKM: move a blank strip to a new bay/rack/index by stripId.
    /// Wire: <c>BLANKM &lt;stripId&gt; [&lt;facility&gt;/]&lt;bay&gt;[/&lt;rack&gt;[/&lt;index&gt;]]</c>. The handler resolves the destination.
    /// </summary>
    private static PR ParseBlankMove(string arg)
    {
        List<string> tokens = SplitWhitespace(arg);
        return tokens.Count switch
        {
            0 => PR.Fail("BLANKM requires a strip id and destination"),
            1 => PR.Fail("BLANKM requires a destination (bay[/rack[/index]])"),
            _ => PR.Ok(new BlankMoveCommand(tokens[0], [.. tokens.Skip(1)])),
        };
    }

    // ── Shared helpers ────────────────────────────────────────────

    /// <summary>
    /// Parses a facility-qualified slash-compound destination spec,
    /// <c>facility/bay[/rack[/index]]</c>, as RACKSORT takes it. The facility
    /// segment is required here — bay names are only unique within a facility.
    /// The verbs that also accept a bare bay resolve their spec against the
    /// position's bays instead (<see cref="Simulation.Strips.StripMutations.ResolveStripDest"/>). Facility and bay are
    /// upper-cased. Rack and index are <b>1-based</b> on the wire and converted
    /// to the 0-based internal representation returned in
    /// <paramref name="rack"/> / <paramref name="index"/>. Tokens &lt; 1 are
    /// rejected so off-by-one bugs surface loudly.
    /// </summary>
    public static bool TryParseStripDest(string token, out string facilityId, out string bayName, out int? rack, out int? index, out string? error)
    {
        facilityId = "";
        bayName = "";
        rack = null;
        index = null;
        error = null;

        string[] parts = token.Split('/');
        if (parts.Length > 4)
        {
            error = "destination accepts at most facility/bay[/rack[/index]]";
            return false;
        }
        if (parts.Length < 2 || parts[0].Length == 0 || parts[1].Length == 0)
        {
            error = $"destination '{token}' must name its facility — use FACILITY/BAY[/rack[/index]]";
            return false;
        }

        facilityId = parts[0].ToUpperInvariant();
        bayName = parts[1].ToUpperInvariant();

        if (parts.Length >= 3)
        {
            if (!int.TryParse(parts[2], out int r) || r < 1)
            {
                error = $"invalid destination rack '{parts[2]}' (expected 1-based positive integer)";
                return false;
            }

            rack = r - 1;
        }

        if (parts.Length >= 4)
        {
            if (!int.TryParse(parts[3], out int i) || i < 1)
            {
                error = $"invalid destination index '{parts[3]}' (expected 1-based positive integer)";
                return false;
            }

            index = i - 1;
        }

        return true;
    }

    private static List<string> SplitWhitespace(string arg)
    {
        string trimmed = arg.Trim();
        if (trimmed.Length == 0)
        {
            return [];
        }

        return [.. trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    }

    private static PR ParseSquawkOrReset(string? arg)
    {
        if (arg is null)
        {
            return PR.Ok(new SquawkResetCommand());
        }

        if (!IsFourOctalDigits(arg))
        {
            return PR.Fail($"invalid squawk code '{arg}' (expected four digits 0-7)");
        }

        return PR.Ok(new SquawkCommand(uint.Parse(arg, CultureInfo.InvariantCulture)));
    }

    private static bool IsFourOctalDigits(string arg)
    {
        if (arg.Length != 4)
        {
            return false;
        }

        for (int i = 0; i < arg.Length; i++)
        {
            if (arg[i] is < '0' or > '7')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Determines if a token is a runway identifier rather than a distance.
    /// 1-2 digits with an L/C/R suffix → runway. Contains decimal → not runway.
    /// Exactly 2 digits (01-36) → runway. Otherwise → not runway.
    /// </summary>
    internal static bool IsRunwayArg(string token)
    {
        if (token.Length == 0)
        {
            return false;
        }

        // <1-2 digits> + L/C/R suffix → runway (28R, 10L, 9C). The prefix must be numeric so
        // taxiway names ending in L/C/R (e.g. TC) are not misclassified as runways.
        char last = char.ToUpperInvariant(token[^1]);
        if (last is 'L' or 'C' or 'R')
        {
            string prefix = token[..^1];
            return prefix.Length is 1 or 2 && prefix.All(char.IsDigit);
        }

        // Has decimal → distance
        if (token.Contains('.'))
        {
            return false;
        }

        // Exactly 2 digits → runway
        if (token.Length == 2 && char.IsDigit(token[0]) && char.IsDigit(token[1]))
        {
            return true;
        }

        // Otherwise numeric → distance
        return false;
    }
}
