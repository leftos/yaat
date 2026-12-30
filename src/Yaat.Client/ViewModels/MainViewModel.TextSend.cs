using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;

namespace Yaat.Client.ViewModels;

/// <summary>
/// Where <see cref="MainViewModel.SendTextAsync(string, ICommandTextSink, CommandScheme)"/> reports every outcome of a line,
/// so the line can come from an entry other than the main command line: its own steps (say-again guard, chat, the dot-command
/// fallthrough, bare-callsign select, callsign resolution, RPO control, parse errors, the VFR and compound gates, the send to
/// an aircraft) and the handlers it hands the line to (the global verbs, the dot commands <c>.scope</c>, <c>.view</c>, scope
/// markers, measure and CRC aliases, the take/give/release control calls, <c>ResolveAircraft</c>'s ambiguity message, the
/// measuring tool's reports and the bookmark seeks' rewind status). Each handler takes the sink as a parameter.
/// </summary>
internal interface ICommandTextSink
{
    /// <summary>Shows an outcome of the line that is not an error: a handler's echo, or the empty status of a success.</summary>
    void ReportStatus(string status);

    /// <summary>Shows why the line failed: a usage or parse error, a refusal, the server's rejection or a send error.</summary>
    void ReportError(string message);

    /// <summary>Takes the line out of the entry it was typed in. A line never cleared stays there for re-editing.</summary>
    void ClearInput();

    /// <summary>Records the line in the command history, under <paramref name="callsign"/> (empty for none).</summary>
    void AddHistory(string callsign, string command);

    /// <summary>Adds a warning line to the terminal.</summary>
    void AddWarning(string message);
}

public partial class MainViewModel
{
    /// <summary>What a command to an aircraft answers with no aircraft targeted: on the command line and on the Scope.</summary>
    internal const string NoAircraftMatchedMessage = "No aircraft matched — type a callsign (or partial) before the command";

    /// <summary>What an RPO verb (<c>TAKE</c>, <c>GIVE</c>, <c>GIVEUP</c>) answers with no aircraft targeted.</summary>
    internal const string SelectAircraftFirstMessage = "Select an aircraft first";

    /// <summary>
    /// Answers <see cref="SubmitCommandAsync"/> for a callsign (empty for a global verb) and a canonical command in the
    /// server's place; null sends to the server. Test seam.
    /// </summary>
    internal Func<string, string, Task<CommandResultDto>>? CommandSubmitter { get; set; }

    /// <summary>
    /// Runs one typed line as the main command line runs it on Enter: the staged say-again guard, the <c>** </c> override,
    /// chat, client dot commands, global verbs, a bare callsign that selects, then a command to an aircraft. Every outcome,
    /// the handlers' included, goes to <paramref name="sink"/>. Its verbs are read in <paramref name="scheme"/>.
    /// </summary>
    /// <param name="text">The line as typed.</param>
    /// <param name="sink">Where the line's status, errors, clear, history and warnings go.</param>
    /// <param name="scheme">The command scheme the line is written in: the user's own for a typed line.</param>
    internal async Task SendTextAsync(string text, ICommandTextSink sink, CommandScheme scheme)
    {
        string trimmed = text.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return;
        }

        // A staged say-again transcript is never sent through any command path (in solo mode the natural-command mapper
        // would map it to an aircraft the decoder declined to name). The user may still edit it, which clears the staged text.
        if (StagedSayAgainStatus(trimmed) is { } sayAgainStatus)
        {
            ResetLineRangeBearing();
            sink.ReportStatus(sayAgainStatus);
            return;
        }

        var line = new TypedLine(trimmed, sink, scheme);
        StripOverridePrefix(line);
        bool handled =
            await TrySendChatAsync(line) || TryRunClientCommand(line) || await TryRunGlobalCommandAsync(line) || TrySelectBareCallsign(line);
        if (!handled)
        {
            await SendAircraftCommandAsync(line);
        }
    }

    /// <summary>The status a staged say-again transcript answers with when <paramref name="text"/> is that transcript, else null.</summary>
    private string? StagedSayAgainStatus(string text) =>
        ((_sayAgainTranscript is not null) && string.Equals(text, _sayAgainTranscript, StringComparison.Ordinal)) ? _sayAgainStatus : null;

    /// <summary>Assignment override: a <c>"** "</c> prefix bypasses the ownership check.</summary>
    private static void StripOverridePrefix(TypedLine line)
    {
        int prefixLength = CommandInputController.OverridePrefixLength(line.Text);
        if (prefixLength > 0)
        {
            line.ForceOverride = true;
            line.OverridePrefix = line.Text[..prefixLength];
            line.Text = line.Text[prefixLength..];
        }
    }

    /// <summary>Chat messages: a <c>'</c>, <c>/</c> or <c>&gt;</c> prefix broadcasts text, not a command.</summary>
    private async Task<bool> TrySendChatAsync(TypedLine line)
    {
        string text = line.Text;
        if (!((text.Length > 1) && CommandInputController.StartsWithChatPrefix(text)))
        {
            return false;
        }

        ResetLineRangeBearing();
        string chatMessage = text[1..].TrimStart();
        if (!string.IsNullOrEmpty(chatMessage))
        {
            try
            {
                await _connection.SendChatAsync(_preferences.UserInitials, chatMessage);
                line.Sink.AddHistory("", text);
            }
            catch (Exception ex)
            {
                _log.ChatSendFailed(ex);
                line.Sink.ReportError(FailureText.CouldNot("send the chat message", ex));
            }
        }

        line.Sink.ClearInput();
        return true;
    }

    /// <summary>
    /// Client-only dot commands. Built-in scope markers (CRC .ff / .marker / .markers / .nomarkers) and the measuring tool
    /// (.rbl / .norbl, and CRC STARS' *T entries by CRC's grammar) win, then CRC aliases read from the user's CRC install.
    /// While a *T anchor this sink's line started is pending, a line that completes it does so; any other line cancels it and
    /// runs as usual (<see cref="TryCompleteLineRangeBearing"/>). Neither ever reaches the server.
    /// </summary>
    private bool TryRunClientCommand(TypedLine line)
    {
        bool forceAlias = StripCrcPrefix(line);
        string text = line.Text;
        if (forceAlias)
        {
            ResetLineRangeBearing();
        }

        if (forceAlias || !TryCompleteLineRangeBearing(text, line.Sink))
        {
            if (!forceAlias && !text.StartsWith('.') && !IsStarTCommand(text))
            {
                return false;
            }

            RunClientCommand(text, forceAlias, line.Sink);
        }

        line.Sink.AddHistory("", text);
        line.Sink.ClearInput();
        return true;
    }

    // A client-only command, or the error naming its unknown verb.
    private void RunClientCommand(string text, bool forceAlias, ICommandTextSink sink)
    {
        if (!TryHandleClientCommand(text, forceAlias, sink))
        {
            string verb = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? text;
            sink.ReportError($"Unknown command or alias: {verb}");
        }
    }

    /// <summary>"CRC " forces alias resolution, reaching an alias that a built-in dot command would shadow.</summary>
    private static bool StripCrcPrefix(TypedLine line)
    {
        if (!line.Text.StartsWith("CRC ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        line.Text = line.Text[4..].TrimStart();
        return true;
    }

    /// <summary>Runs a dot command or CRC alias; false when nothing knows <paramref name="text"/>.</summary>
    private bool TryHandleClientCommand(string text, bool forceAlias, ICommandTextSink sink)
    {
        bool handled =
            (!forceAlias)
            && (
                TryHandleScopeMarkerCommand(text, sink)
                || TryHandleMeasureCommand(text, sink)
                || TryHandleScopeCommand(text, sink, OpenScope)
                || TryHandleViewCommand(text, sink, OpenScope)
            );
        return handled || TryHandleCrcAlias(text, sink);
    }

    /// <summary>
    /// Global commands first (no callsign needed). SetActivePosition ("AS {tcp}") is global only when it's a standalone
    /// command. The prefix form "AS {tcp} {track_command}" is per-aircraft (server's ExtractAsPrefix strips the prefix and
    /// resolves RPO identity).
    /// </summary>
    private async Task<bool> TryRunGlobalCommandAsync(TypedLine line)
    {
        line.GlobalParsed = AsUnaddressedAnswer(line.Text, CommandSchemeParser.Parse(line.Text, line.Scheme), SelectedAircraft is not null);
        if ((line.GlobalParsed is not { } globalParsed) || !IsGlobalCommand(globalParsed.Type))
        {
            return false;
        }

        bool isAsPrefix = (globalParsed.Type == CanonicalCommandType.SetActivePosition) && (globalParsed.Argument?.Contains(' ') == true);
        if (isAsPrefix)
        {
            return false;
        }

        if (TryApplyGlobalRouteFixAliases(line, globalParsed) is { } substituted)
        {
            await HandleGlobalCommand(substituted, line.Sink);
        }

        return true;
    }

    /// <summary>
    /// The global command with its argument's route-fix aliases replaced with the selected aircraft's fixes; null, the reason
    /// reported, when one names nothing. The refusal is read from the typed line, since the parsed argument is upper case.
    /// </summary>
    private ParsedInput? TryApplyGlobalRouteFixAliases(TypedLine line, ParsedInput parsed)
    {
        if ((parsed.Argument is not { } argument) || !RouteFixAliases.ContainsAlias(argument))
        {
            return parsed;
        }

        NavigationDatabase? navDb = NavigationDatabase.InstanceOrNull;
        if (
            !RouteFixAliases.TrySubstitute(line.Text, SelectedAircraft, navDb, out _, out string? refusal)
            || !RouteFixAliases.TrySubstitute(argument, SelectedAircraft, navDb, out argument, out refusal)
        )
        {
            line.Sink.ReportError(refusal);
            return null;
        }

        return parsed with
        {
            Argument = argument,
        };
    }

    /// <summary>
    /// A single token that matches a callsign just selects it. A complete command verb (e.g. "TB" = turn base) must win over
    /// a *partial* (substring) callsign match, so a bare command never silently selects an aircraft whose callsign merely
    /// contains those letters. An exact callsign still selects; ambiguous substrings already fall through to command dispatch.
    /// </summary>
    private bool TrySelectBareCallsign(TypedLine line)
    {
        string text = line.Text;
        if (text.Contains(' ') || text.Contains(',') || text.Contains(';'))
        {
            return false;
        }

        (AircraftModel? callsignMatch, CallsignMatcher.Outcome outcome, IReadOnlyList<AircraftModel> _) = CallsignMatcher.Match(text, Aircraft);
        bool completeCommandOverrides = (line.GlobalParsed is not null) && (outcome == CallsignMatcher.Outcome.UniqueSubstring);
        if ((callsignMatch is null) || completeCommandOverrides)
        {
            return false;
        }

        SelectedAircraft = callsignMatch;
        line.Sink.ClearInput();
        return true;
    }

    /// <summary>Resolves the line's aircraft and command, then sends it, to that aircraft or, for a half-strip verb, to none.</summary>
    private async Task SendAircraftCommandAsync(TypedLine line)
    {
        if (!TryExpandMacros(line) || !TryResolveCallsigns(line))
        {
            return;
        }

        if (await TrySendAliasedPlainLanguageAsync(line))
        {
            return;
        }

        if (!TryApplyRouteFixAliases(line, out string? refusal))
        {
            line.Sink.ReportError(refusal);
            return;
        }

        // RPO control commands (client-local, bypass command pipeline)
        if (await TryHandleRpoCommand(line))
        {
            return;
        }

        CompoundParseResult? compound = await ParseCompoundOrReportAsync(line);
        if (compound is null)
        {
            return;
        }

        if (line.Target is not { } target)
        {
            await SendWithoutTargetAsync(line, compound);
            return;
        }

        await SendToTargetAsync(line, target, compound);
    }

    /// <summary>Expands macros first so callsign prefix resolution sees real commands, and starts from the selected aircraft.</summary>
    private bool TryExpandMacros(TypedLine line)
    {
        line.OriginalInput = line.Text;
        if (!TypedCommandText.TryExpandMacros(line.Text, _preferences.Macros, out string commandText, out string? macroError))
        {
            line.Sink.ReportError(macroError);
            return false;
        }

        line.Command = commandText;
        line.Target = SelectedAircraft;
        if (_log.IsEnabled(LogLevel.Debug))
        {
            _log.SendCommandTargetResolutionSelectedAircraftTarget(SelectedAircraft?.Callsign ?? "(none)", line.Target?.Callsign ?? "(none)");
        }

        return true;
    }

    /// <summary>
    /// Resolves a callsign prefix from the (possibly expanded) input, then rewrites partial callsign arguments (FOLLOW, RTIS,
    /// CVA FOLLOW, ...) into canonical callsigns before parsing, matching the first-word partial-match behavior.
    /// </summary>
    private bool TryResolveCallsigns(TypedLine line)
    {
        string expanded = line.Command;
        int commandStart = 0;
        CallsignPrefixResolver.Result prefixResult = CallsignPrefixResolver.Resolve(expanded, line.Scheme, Aircraft);
        if (prefixResult is CallsignPrefixResolver.Ambiguous ambiguousPrefix)
        {
            RefuseAmbiguousCallsign(line, expanded, ambiguousPrefix.Match, isForSelection: false);
            return false;
        }

        if (prefixResult is CallsignPrefixResolver.Resolved resolvedPrefix)
        {
            line.Target = resolvedPrefix.Aircraft;
            line.Command = resolvedPrefix.Remainder;
            commandStart = expanded.TrimEnd().Length - resolvedPrefix.Remainder.Length;
            line.ResolvedCallsign = resolvedPrefix.Aircraft.Callsign;
        }

        CallsignArgumentResolver.Result rewrite = CallsignArgumentResolver.TryRewrite(line.Command, line.Scheme, Aircraft);
        if (rewrite.Ambiguity is { } ambiguousArgument)
        {
            bool isForSelection = line.ResolvedCallsign is null;
            RefuseAmbiguousCallsign(line, expanded, ambiguousArgument.ShiftedBy(commandStart), isForSelection);
            return false;
        }

        line.Command = rewrite.Text ?? line.Command;
        return true;
    }

    /// <summary>
    /// Replaces the route-fix aliases with the target's fixes, once the macros and the callsign prefix have settled it, but for
    /// those of a part that waits, which the simulator picks when it runs. False, with the reason in <paramref name="refusal"/> for
    /// the caller to report, when one names nothing; the line is then unchanged.
    /// </summary>
    private static bool TryApplyRouteFixAliases(TypedLine line, [NotNullWhen(false)] out string? refusal)
    {
        var reader = new RouteFixAliases.AliasReader(line.Target, NavigationDatabase.InstanceOrNull, line.Scheme);
        if (!RouteFixAliases.TryPickOnSending(line.Command, reader, out string command, out refusal))
        {
            return false;
        }

        line.HeldAlias = RouteFixAliases.ContainsAlias(line.Command);
        line.Command = command;
        return true;
    }

    /// <summary>
    /// In a solo session, sends a plain-language line that holds a route-fix alias: the line is mapped with a placeholder fix for each
    /// alias, and the aliases of the mapped command are then picked for the aircraft the line names, or for its own target. False, with
    /// nothing reported, for a line that parses as a typed command or that maps to no command: that one goes on as a typed line.
    /// </summary>
    private async Task<bool> TrySendAliasedPlainLanguageAsync(TypedLine line)
    {
        if (!SessionSoloTrainingMode || !RouteFixAliases.ContainsAlias(line.Command))
        {
            return false;
        }

        // Chosen once, outside the fixes the mapping corrects a mistyped word to, and read by every step below.
        SpeechContext context = BuildSpeechContext(includeRoom: false, line.Target);
        RouteFixAliases.AliasPlaceholders placeholders = RouteFixAliases.ChoosePlaceholders(line.Command, context.ProgrammedFixes);
        if (CommandSchemeParser.ParseCompound(placeholders.Text, line.Scheme, out _, FixesOf(line.Target)) is not null)
        {
            return false;
        }

        context = context with { StandInFixes = placeholders.Fixes };
        if (await NormalizeSoloNaturalCommandAsync(placeholders.Text, context) is not { } normalization)
        {
            return false;
        }

        if (!TryAddressNamedAircraft(line, normalization.Callsign, out string? ambiguity))
        {
            if (ambiguity is null)
            {
                return false;
            }

            line.Sink.ReportError(ambiguity);
            return true;
        }

        return await PickAndSendMappedAsync(line, normalization, placeholders);
    }

    /// <summary>
    /// Makes the aircraft <paramref name="callsign"/> names the line's target; with no callsign the line keeps its own. False when it
    /// names none, or more than one, which <paramref name="ambiguity"/> then says.
    /// </summary>
    private bool TryAddressNamedAircraft(TypedLine line, string? callsign, out string? ambiguity)
    {
        ambiguity = null;
        if (string.IsNullOrWhiteSpace(callsign))
        {
            return true;
        }

        (AircraftModel? named, CallsignMatcher.Outcome outcome, IReadOnlyList<AircraftModel> candidates) = CallsignMatcher.Match(callsign, Aircraft);
        if (outcome == CallsignMatcher.Outcome.Ambiguous)
        {
            ambiguity = CallsignMatcher.FormatAmbiguityMessage(callsign, candidates);
        }

        if (named is null)
        {
            return false;
        }

        line.Target = named;
        line.ResolvedCallsign = callsign;
        return true;
    }

    /// <summary>
    /// Picks the aliases of a mapped plain-language line for its target and sends it. True once it is sent or refused: when an alias
    /// was lost in the mapping, or names nothing. False when the mapped text is no command.
    /// </summary>
    private async Task<bool> PickAndSendMappedAsync(
        TypedLine line,
        NaturalCommandNormalization normalization,
        RouteFixAliases.AliasPlaceholders placeholders
    )
    {
        if (placeholders.FirstLost(normalization.CanonicalCommand) is { } lost)
        {
            line.Sink.ReportError($"{lost}: not understood in this line");
            return true;
        }

        string mapped = placeholders.Restore(normalization.CanonicalCommand);
        var reader = new RouteFixAliases.AliasReader(line.Target, NavigationDatabase.InstanceOrNull, CommandScheme.Default());
        if (!RouteFixAliases.TryPickOnSending(mapped, reader, out string picked, out string? refusal))
        {
            line.Sink.ReportError(refusal);
            return true;
        }

        return (line.Target is { } target)
            && await TrySendSoloMappedAsync(line, target, normalization with { CanonicalCommand = picked }, line.ResolvedCallsign);
    }

    /// <summary>
    /// Replaces the route-fix aliases in a menu's command with the fixes of <paramref name="target"/>, the aircraft the menu was
    /// opened on, but for those of a part that waits. A refusal shows as the VFR gate's does
    /// (<see cref="SendGatedCommandForViewAsync"/>), and nothing may be sent.
    /// </summary>
    /// <param name="target">The aircraft the menu was opened on; null when it is gone.</param>
    /// <param name="command">The menu's command.</param>
    /// <param name="scheme">The scheme the command is written in: the canonical one for text the server reads as it stands.</param>
    /// <param name="substituted">The command to go on with.</param>
    internal bool TryApplyMenuRouteFixAliases(AircraftModel? target, string command, CommandScheme scheme, out string substituted)
    {
        // The override prefix is no part of the command, so the first part is read from behind it.
        int prefixLength = CommandInputController.OverridePrefixLength(command);
        var reader = new RouteFixAliases.AliasReader(target, NavigationDatabase.InstanceOrNull, scheme);
        if (RouteFixAliases.TryPickOnSending(command[prefixLength..], reader, out string picked, out string? refusal))
        {
            substituted = command[..prefixLength] + picked;
            return true;
        }

        substituted = command;
        StatusText = refusal;
        AddWarningEntry(refusal);
        return false;
    }

    private async Task<bool> TryHandleRpoCommand(TypedLine line)
    {
        string upper = line.Command.Trim().ToUpperInvariant();
        bool isGive = upper.StartsWith("GIVE ", StringComparison.Ordinal);
        if ((upper != "TAKE") && !isGive && (upper != "GIVEUP"))
        {
            return false;
        }

        if (line.Target is not { } target)
        {
            line.Sink.ReportError(SelectAircraftFirstMessage);
            return true;
        }

        string initials = isGive ? upper[5..].Trim() : "";
        if (isGive && (initials.Length == 0))
        {
            line.Sink.ReportError("Usage: GIVE <initials>");
            return true;
        }

        await RunRpoControlAsync(upper, target.Callsign, initials, line.Sink);
        line.Sink.AddHistory(target.Callsign, line.OriginalInput);
        line.Sink.ClearInput();
        return true;
    }

    /// <summary>Takes, gives or gives up control of <paramref name="callsign"/> for the RPO verb in <paramref name="upper"/>.</summary>
    private Task RunRpoControlAsync(string upper, string callsign, string initials, ICommandTextSink sink) =>
        upper switch
        {
            "TAKE" => TakeControlAsync(callsign, sink),
            "GIVEUP" => ReleaseControlAsync(callsign, sink),
            _ => GiveControlAsync(callsign, initials, sink),
        };

    /// <summary>
    /// Parses the line as a compound command (single and multi-block). A line that does not parse is tried as a solo natural
    /// command, else answered with the error; either way the result is null.
    /// </summary>
    private async Task<CompoundParseResult?> ParseCompoundOrReportAsync(TypedLine line)
    {
        CompoundParseResult? compound = CommandSchemeParser.ParseCompound(
            line.Command,
            line.Scheme,
            out ParseFailure? parseFailure,
            FixesOf(line.Target) with
            {
                ChecksNavaidCapability = true,
            }
        );
        if (compound is not null)
        {
            return compound;
        }

        // A line that held an alias has been tried as plain language already, before its aliases were picked.
        if (SessionSoloTrainingMode && !line.HeldAlias && await TryDispatchSoloNaturalCommandAsync(line))
        {
            return null;
        }

        // Never label a known callsign (partial or complete match) as the bad command —
        // focus the error on the verb that follows it.
        CommandErrorFormatter.Result commandError = CommandErrorFormatter.Format(line.Command, parseFailure, line.Scheme, Aircraft);
        _log.CommandInInput(commandError.Verb, commandError.Reason, line.Command);
        line.Sink.ReportError(commandError.StatusText);
        return null;
    }

    /// <summary>What the fixes of a line for <paramref name="target"/> are read against: its airports, when there is one.</summary>
    private static FixResolutionContext FixesOf(AircraftModel? target) =>
        ((target is null) ? FixResolutionContext.None : new FixResolutionContext(target.Destination, target.Departure)) with
        {
            AcceptsFlownAliases = true,
        };

    /// <summary>
    /// Half-strip commands (HSC/HSA/HSD) are dual-mode: when no aircraft is targeted, they run globally with an empty callsign
    /// and the server treats them as freeform. Any other command without a target is answered here.
    /// </summary>
    private async Task SendWithoutTargetAsync(TypedLine line, CompoundParseResult compound)
    {
        if (!(TryGetCanonicalVerb(compound.CanonicalString, out string verb) && IsHalfStripVerb(verb)))
        {
            line.Sink.ReportError(NoAircraftMatchedMessage);
            return;
        }

        try
        {
            string canonical = compound.CanonicalString;
            _log.SendCommandGlobalHalfStripInput(canonical, line.OriginalInput);

            CommandResultDto result = await SubmitCommandAsync("", canonical);

            // Always drop the typed text: even when the server rejects, the RPO has
            // seen the result and should not retype the whole command. The error
            // message surfaces through StatusText and the terminal history.
            line.Sink.AddHistory("", line.OriginalInput);
            line.Sink.ClearInput();

            ReportResult(line.Sink, result, "the half strip");
        }
        catch (Exception ex)
        {
            _log.HalfStripCommandFailed(ex);
            line.Sink.ReportError(FailureText.CommandNotSent(ex));
        }
    }

    private async Task SendToTargetAsync(TypedLine line, AircraftModel target, CompoundParseResult compound)
    {
        SelectedAircraft = target;

        VfrGateResult gate = VfrCommandGate.Evaluate(target, compound.CanonicalString, VfrCommandsForIfr);
        if (!gate.Allowed)
        {
            line.Sink.ReportError(gate.RejectionMessage!);
            line.Sink.AddWarning(gate.RejectionMessage!);
            return;
        }

        if (CompoundRejection(target, compound.CanonicalString) is { } rejectMsg)
        {
            line.Sink.ReportError(rejectMsg);
            line.Sink.AddWarning(rejectMsg);
            return;
        }

        try
        {
            string canonical = line.ForceOverride ? $"** {compound.CanonicalString}" : compound.CanonicalString;
            if (_log.IsEnabled(LogLevel.Debug))
            {
                _log.SendCommandInput(target.Callsign, canonical, line.OriginalInput);
            }

            CommandResultDto result = await SubmitCommandAsync(target.Callsign, canonical);
            NoteVfrBypassIfNeeded(gate, target.Callsign, result.Success);

            if (result.Success)
            {
                RecordCommandMarker(target.Callsign, compound.CanonicalString, result.ServerElapsedSeconds);
            }

            // Always drop the typed text: even when the server rejects (or the pilot
            // soft-fails e.g. RTIS "looking"), the RPO has seen the result and should
            // not retype the whole command. The error surfaces through StatusText and
            // the terminal history. The leading callsign is stripped so up-arrow recall
            // produces the canonical command alone — easy to rerun on a new aircraft.
            line.Sink.AddHistory(
                target.Callsign,
                CommandHistoryFormatter.Format(line.OriginalInput, line.ResolvedCallsign, compound.CanonicalString)
            );
            line.Sink.ClearInput();

            ReportResult(line.Sink, result, target.Callsign);
        }
        catch (Exception ex)
        {
            _log.CommandFailed(ex);
            line.Sink.ReportError(FailureText.CommandNotSent(ex));
        }
    }

    /// <summary>Reports the server's answer: an error with its reason when it rejected the command, else an empty status.</summary>
    private static void ReportResult(ICommandTextSink sink, CommandResultDto result, string contextLabel)
    {
        string status = CommandStatusResolver.Resolve(result, contextLabel);
        if (result.Success)
        {
            sink.ReportStatus(status);
        }
        else
        {
            sink.ReportError(status);
        }
    }

    /// <summary>
    /// Mirror of the server's chained non-compoundable rejection and of its paired takeoff-clearance-plus-turn rejection
    /// (`CTO, R270`, the mis-spelling of `CTO MR270`) — CompoundPolicy is the single shared predicate for both, so the
    /// verdicts cannot drift; this just saves the round-trip and gives the RPO immediate feedback while the typed text is
    /// still in the box. Null when the command may be sent.
    /// </summary>
    private static string? CompoundRejection(AircraftModel target, string canonical)
    {
        var targetFixes = new FixResolutionContext(target.Destination, target.Departure) { AcceptsFlownAliases = true };
        if (CompoundPolicy.FindNonCompoundableInChain(canonical, targetFixes) is { } nonCompoundable)
        {
            return $"{CommandDescriber.DescribeCommand(nonCompoundable)} cannot be part of a chained command";
        }

        return CompoundPolicy.FindTakeoffPairedWithImmediateTurn(canonical, targetFixes) is { } pairedTurn
            ? CompoundPolicy.TakeoffPairedWithImmediateTurnMessage(pairedTurn)
            : null;
    }

    private async Task<bool> TryDispatchSoloNaturalCommandAsync(TypedLine line)
    {
        NaturalCommandNormalization? normalization = await NormalizeSoloNaturalCommandAsync(
            line.OriginalInput,
            BuildSpeechContext(includeRoom: false, line.Target)
        );
        if (normalization is null)
        {
            return false;
        }

        // The target first: the mapped command is parsed with its airports, so a fix that is only a CIFP terminal
        // waypoint of them splits and resolves the way the server's parse does.
        AircraftModel? target = ResolveSoloTarget(line, normalization, out string? historyCallsign);
        if (target is null)
        {
            return false;
        }

        return await TrySendSoloMappedAsync(line, target, normalization, historyCallsign);
    }

    /// <summary>Parses a mapped command and sends it to <paramref name="target"/>; false when it is no command.</summary>
    private async Task<bool> TrySendSoloMappedAsync(
        TypedLine line,
        AircraftModel target,
        NaturalCommandNormalization normalization,
        string? historyCallsign
    )
    {
        CompoundParseResult? mappedCompound = CommandSchemeParser.ParseCompound(
            normalization.CanonicalCommand,
            _preferences.CommandScheme,
            out ParseFailure? mappedFailure,
            FixesOf(target) with
            {
                ChecksNavaidCapability = true,
            }
        );
        if (mappedCompound is null)
        {
            if (_log.IsEnabled(LogLevel.Debug))
            {
                _log.SoloNaturalMappingDidNotProduce(line.Command, normalization.CanonicalCommand, mappedFailure?.Reason ?? "parse failed");
            }

            return false;
        }

        await SendSoloMappedCommandAsync(line, target, mappedCompound, historyCallsign, normalization.UsedLlmFallback);
        return true;
    }

    private Task<NaturalCommandNormalization?> NormalizeSoloNaturalCommandAsync(string input, SpeechContext context)
    {
        bool allowLlmFallback = _preferences.SpeechEnabled && _llmService.IsConfigured;
        return NaturalCommandNormalizer.TryNormalizeAsync(
            input,
            context,
            _ruleMapper,
            allowLlmFallback ? _llmMapper : null,
            allowLlmFallback ? _llmCallsignResolver : null,
            CancellationToken.None
        );
    }

    /// <summary>The aircraft the mapped command goes to: the one it names, else the line's own target; null when neither resolves.</summary>
    private AircraftModel? ResolveSoloTarget(TypedLine line, NaturalCommandNormalization normalization, out string? historyCallsign)
    {
        historyCallsign = line.ResolvedCallsign;
        if (string.IsNullOrWhiteSpace(normalization.Callsign))
        {
            return line.Target;
        }

        historyCallsign = normalization.Callsign;
        return ResolveAircraft(normalization.Callsign, line.Sink);
    }

    private async Task SendSoloMappedCommandAsync(
        TypedLine line,
        AircraftModel target,
        CompoundParseResult mappedCompound,
        string? historyCallsign,
        bool usedLlmFallback
    )
    {
        SelectedAircraft = target;

        VfrGateResult gate = VfrCommandGate.Evaluate(target, mappedCompound.CanonicalString, VfrCommandsForIfr);
        if (!gate.Allowed)
        {
            line.Sink.ReportError(gate.RejectionMessage!);
            line.Sink.AddWarning(gate.RejectionMessage!);
            return;
        }

        try
        {
            string canonical = line.ForceOverride ? $"** {mappedCompound.CanonicalString}" : mappedCompound.CanonicalString;
            if (_log.IsEnabled(LogLevel.Information))
            {
                _log.SoloNaturalCommandMappedLLMFallback(line.OriginalInput, target.Callsign, canonical, usedLlmFallback);
            }

            CommandResultDto result = await SubmitCommandAsync(target.Callsign, canonical);
            NoteVfrBypassIfNeeded(gate, target.Callsign, result.Success);

            if (result.Success)
            {
                RecordCommandMarker(target.Callsign, mappedCompound.CanonicalString, result.ServerElapsedSeconds);
            }

            line.Sink.AddHistory(
                target.Callsign,
                CommandHistoryFormatter.Format(line.OriginalInput, historyCallsign, mappedCompound.CanonicalString)
            );
            line.Sink.ClearInput();

            ReportResult(line.Sink, result, target.Callsign);
        }
        catch (Exception ex)
        {
            _log.SoloNaturalCommandFailed(ex);
            line.Sink.ReportError(FailureText.CommandNotSent(ex));
        }
    }

    /// <summary>
    /// The main command line as an <see cref="ICommandTextSink"/>: its status line, its text box, the history and terminal. Two
    /// for the same <see cref="Owner"/> are equal, as they write to the same place.
    /// </summary>
    private sealed record CommandLineSink(MainViewModel Owner) : ICommandTextSink, ICallsignPickSink
    {
        public void ReportStatus(string status) => Owner.StatusText = status;

        public void ReportError(string message) => Owner.StatusText = message;

        public void ClearInput()
        {
            Owner._commandInput.DismissSuggestions();
            Owner._commandInput.ResetHistoryNavigation();
            Owner.CommandText = "";
        }

        public void AddHistory(string callsign, string command) => Owner.AddHistory(callsign, command);

        public void AddWarning(string message) => Owner.AddWarningEntry(message);

        public void OfferCallsigns(string line, AmbiguousCallsign ambiguity, AircraftModel? ownAircraft, bool isForSelection) =>
            Owner.OfferCallsigns(line, ambiguity, ownAircraft, isForSelection);
    }

    /// <summary>One typed line as the send steps narrow it down from the text to a command for an aircraft.</summary>
    private sealed class TypedLine(string text, ICommandTextSink sink, CommandScheme scheme)
    {
        public ICommandTextSink Sink { get; } = sink;

        /// <summary>The line once the <c>** </c> and <c>CRC </c> prefixes are off.</summary>
        public string Text { get; set; } = text;

        public bool ForceOverride { get; set; }

        /// <summary>The <c>** </c> prefix as typed, empty without one.</summary>
        public string OverridePrefix { get; set; } = "";

        public CommandScheme Scheme { get; } = scheme;

        /// <summary>The line parsed as a single command, read for global verbs; null when it is none.</summary>
        public ParsedInput? GlobalParsed { get; set; }

        /// <summary>The line before macro expansion, as the history and the logs show it.</summary>
        public string OriginalInput { get; set; } = "";

        /// <summary>
        /// The command to parse: macros expanded, the callsign prefix off, callsign arguments rewritten, route-fix aliases replaced
        /// but for those of a part that waits.
        /// </summary>
        public string Command { get; set; } = "";

        /// <summary>Whether the <see cref="Command"/> held a route-fix alias before its aliases were picked.</summary>
        public bool HeldAlias { get; set; }

        public AircraftModel? Target { get; set; }

        /// <summary>The callsign the typed prefix named, null when the line named none.</summary>
        public string? ResolvedCallsign { get; set; }
    }
}

internal static partial class MainViewModelTextSendLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Chat send failed")]
    internal static partial void ChatSendFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Debug, Message = "SendCommand target resolution: SelectedAircraft={Selected}, target={Target}")]
    internal static partial void SendCommandTargetResolutionSelectedAircraftTarget(this ILogger logger, string selected, string target);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Command '{Verb}' {Reason} in input '{Input}'")]
    internal static partial void CommandInInput(this ILogger logger, string verb, string reason, string input);

    [LoggerMessage(Level = LogLevel.Debug, Message = "SendCommand (global half-strip): '{Canonical}' (input: '{Input}')")]
    internal static partial void SendCommandGlobalHalfStripInput(this ILogger logger, string canonical, string input);

    [LoggerMessage(Level = LogLevel.Error, Message = "Half-strip command failed")]
    internal static partial void HalfStripCommandFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Debug, Message = "SendCommand: {Callsign} '{Canonical}' (input: '{Input}')")]
    internal static partial void SendCommandInput(this ILogger logger, string callsign, string canonical, string input);

    [LoggerMessage(Level = LogLevel.Error, Message = "Command failed")]
    internal static partial void CommandFailed(this ILogger logger, Exception ex);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Solo natural mapping did not produce a dispatchable command. Input='{Input}', Mapped='{Mapped}', Reason='{Reason}'"
    )]
    internal static partial void SoloNaturalMappingDidNotProduce(this ILogger logger, string input, string mapped, string reason);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Solo natural command mapped: {Input} -> {Callsign} {Canonical} (LLM fallback: {UsedLlmFallback})"
    )]
    internal static partial void SoloNaturalCommandMappedLLMFallback(
        this ILogger logger,
        string input,
        string callsign,
        string canonical,
        bool usedLlmFallback
    );

    [LoggerMessage(Level = LogLevel.Error, Message = "Solo natural command failed")]
    internal static partial void SoloNaturalCommandFailed(this ILogger logger, Exception ex);
}
