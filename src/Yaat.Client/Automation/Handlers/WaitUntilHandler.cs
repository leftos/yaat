using System.Diagnostics;
using System.Globalization;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Yaat.Client.Automation.Protocol;
using Yaat.Client.Logging;
using Yaat.Client.Models;

namespace Yaat.Client.Automation.Handlers;

/// <summary>
/// <c>wait_until</c>: polls the simulation state the client sees on the UI thread every 100 ms until its <c>conditions</c>
/// hold (any one, or all with <c>mode: all</c>) or <c>timeoutMs</c> (default 30000, clamped to 100–600000) on the host's clock runs
/// out. Conditions: <c>on_ground</c>, <c>landed</c> (on the ground after being airborne at an earlier poll of this wait),
/// <c>phase_is</c> and <c>phase_is_not</c> (case-insensitive, exact), <c>queue_empty</c> (no pending conditional commands),
/// each with a <c>callsign</c>; <c>log_matches</c> (a terminal line added after the call matching <c>pattern</c>, from
/// <c>callsign</c> when given); <c>client_log_matches</c> (a line the client's log file gains after the first poll matching
/// <c>pattern</c>, read off the UI thread, or with <c>fromStart</c> any line of the whole log from its first line matching it);
/// and <c>sim_seconds</c> (<c>atLeast</c>). An aircraft not in the client holds no condition and
/// reads <c>absent</c>. At the poll that sees the match it captures the optional <c>screenshot</c> target and starts the
/// <c>then</c> actions (<c>pause</c>, <c>set_rate</c>) in order. Met or not, the answer is a <see cref="WaitUntilResult"/>,
/// never a timeout error; while the main window is not up it is <c>UNSUPPORTED_OPERATION</c>. The poll stops when the
/// client disconnects or the host stops.
/// </summary>
public sealed class WaitUntilHandler(Func<IAutomationState?> stateProvider, ScreenshotHandler screenshots, TimeProvider time) : IRequestHandler
{
    private static readonly ILogger Log = AppLog.CreateLogger("WaitUntilHandler");
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>A <c>then</c> action started at the matching poll, and the task that says how it ended.</summary>
    private sealed record StartedAction(WaitUntilAction Action, Task<AutomationActionOutcome> Outcome);

    /// <summary>
    /// A poll that ended the wait: the conditions held, with the screenshot it captured (a <see cref="RenderedTarget"/> or an
    /// error message) and the actions it started, or the main window was not up (<see cref="NoState"/>), or this client writes
    /// no log file for a <c>client_log_matches</c> to read (<paramref name="NoClientLog"/>).
    /// </summary>
    private sealed record Decision(bool NoState, bool NoClientLog, WaitUntilResult Result, object? Captured, IReadOnlyList<StartedAction> Started);

    /// <summary>The clock a wait measures its timeout and polls on, and the timestamp it started at.</summary>
    private readonly record struct WaitClock(TimeProvider Clock, long Start)
    {
        /// <summary>The time that has passed since the wait started, on <see cref="Clock"/>.</summary>
        public TimeSpan Elapsed => Clock.GetElapsedTime(Start);
    }

    public string Method => ProtocolMethods.WaitUntil;

    public async Task<object> Handle(AutomationRequest request, CancellationToken cancellationToken)
    {
        object parsed = WaitUntilParams.Read(request.Params);
        if (parsed is not WaitUntilParams parameters)
        {
            return parsed;
        }

        return await Poll(new Progress(parameters, screenshots), cancellationToken).ConfigureAwait(false);
    }

    private async Task<object> Poll(Progress progress, CancellationToken cancellationToken)
    {
        var clock = new WaitClock(time, time.GetTimestamp());
        var timeout = TimeSpan.FromMilliseconds(progress.Parameters.TimeoutMs);
        while (true)
        {
            Decision? decision;
            try
            {
                // The client log is read here, off the UI thread, before the poll that looks at what it found.
                progress.ReadClientLog();
                decision = await PollWithin(progress, clock, timeout - clock.Elapsed, cancellationToken).ConfigureAwait(false);
                if (decision is null)
                {
                    await Task.Delay(PollDelay(timeout - clock.Elapsed), time, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // No one will read the answer; a poll that decided meanwhile leaves a rendered bitmap to free.
                Release(progress.Close());
                throw;
            }

            if (decision is not null)
            {
                return await Answer(decision, cancellationToken).ConfigureAwait(false);
            }

            if (clock.Elapsed >= timeout)
            {
                // A poll the UI thread ran after this wait stopped waiting for it may still have decided; its answer stands.
                Decision? late = progress.Close();
                return (late is not null)
                    ? await Answer(late, cancellationToken).ConfigureAwait(false)
                    : progress.NotMet((int)clock.Elapsed.TotalMilliseconds);
            }
        }
    }

    /// <summary>The pause before the next poll: the poll interval, or what is left of the wait when less; zero once it has run out.</summary>
    private static TimeSpan PollDelay(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        return (remaining < PollInterval) ? remaining : PollInterval;
    }

    private static void Release(Decision? decision)
    {
        if (decision?.Captured is RenderedTarget rendered)
        {
            rendered.Bitmap.Dispose();
        }
    }

    /// <summary>
    /// One poll on the UI thread; null when the conditions do not hold or the UI thread does not run it within
    /// <paramref name="remaining"/>.
    /// </summary>
    private async Task<Decision?> PollWithin(Progress progress, WaitClock clock, TimeSpan remaining, CancellationToken cancellationToken)
    {
        if (remaining <= TimeSpan.Zero)
        {
            return null;
        }

        try
        {
            return await Dispatcher
                .UIThread.InvokeAsync(() => progress.Poll(stateProvider, clock, cancellationToken))
                .GetTask()
                .WaitAsync(remaining, clock.Clock, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    /// <summary>The answer to a decision: encodes its screenshot off the UI thread and waits for its actions to end.</summary>
    private static async Task<object> Answer(Decision decision, CancellationToken cancellationToken)
    {
        if (decision.NoState)
        {
            return NoMainWindow();
        }

        if (decision.NoClientLog)
        {
            return NoClientLogFile();
        }

        (ScreenshotResult? screenshot, string? screenshotError) = Encode(decision.Captured);
        List<WaitUntilActionResult>? then =
            (decision.Started.Count > 0) ? await Finish(decision.Started, cancellationToken).ConfigureAwait(false) : null;
        return decision.Result with { Screenshot = screenshot, ScreenshotError = screenshotError, Then = then };
    }

    private static (ScreenshotResult? Screenshot, string? Error) Encode(object? captured)
    {
        if (captured is not RenderedTarget rendered)
        {
            return (null, captured as string);
        }

        try
        {
            return (ScreenshotHandler.Encode(rendered), null);
        }
        catch (Exception ex)
        {
            Log.WaitUntilCouldNotEncodeThe(ex);
            return (null, ex.Message);
        }
    }

    /// <summary>How each started action ended, in order; stops when the call is cancelled, so a hung send does not hold it.</summary>
    private static async Task<List<WaitUntilActionResult>> Finish(IReadOnlyList<StartedAction> started, CancellationToken cancellationToken)
    {
        List<WaitUntilActionResult> results = [];
        foreach (StartedAction action in started)
        {
            try
            {
                AutomationActionOutcome outcome = await action.Outcome.WaitAsync(cancellationToken).ConfigureAwait(false);
                if (!outcome.Ok)
                {
                    Log.WaitUntilActionWasRefused(action.Action.Name, outcome.Error);
                }

                results.Add(new WaitUntilActionResult(action.Action.Name, outcome.Ok, outcome.Error));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.WaitUntilActionFailed(ex, action.Action.Name);
                results.Add(new WaitUntilActionResult(action.Action.Name, false, ex.Message));
            }
        }

        return results;
    }

    private static HandlerErrorResult NoMainWindow() =>
        HandlerResult.Error(
            AutomationErrorCodes.UnsupportedOperation,
            "The main window is not up yet, so there is no simulation state to wait on.",
            "Wait for the main window to open (wait_for on a selector in it), then call wait_until again.",
            null
        );

    private static HandlerErrorResult NoClientLogFile() =>
        HandlerResult.Error(
            AutomationErrorCodes.UnsupportedOperation,
            "The client writes no log file, so client_log_matches has nothing to read.",
            null,
            null
        );

    /// <summary>
    /// What the polls of one wait have seen: each condition's last value, whether each <c>landed</c> aircraft has been seen
    /// airborne, how far each <c>log_matches</c> has read the terminal and what it matched, how many lines of the client log
    /// the wait has read and which of them matched, and the poll that decided the wait. A lock keeps a poll the UI thread runs
    /// late from deciding after the wait has answered.
    /// </summary>
    private sealed class Progress(WaitUntilParams parameters, ScreenshotHandler screenshots)
    {
        private readonly Lock _gate = new();
        private readonly string[] _last = [.. parameters.Conditions.Select(_ => "not polled")];
        private readonly bool[] _seenAirborne = new bool[parameters.Conditions.Count];
        private readonly long[] _logCursor = new long[parameters.Conditions.Count];
        private readonly string?[] _matched = new string?[parameters.Conditions.Count];
        private readonly bool _wantsClientLog = parameters.Conditions.Any(condition => condition.Kind == WaitUntilKind.ClientLogMatches);
        private ClientLogTail? _clientLog;
        private string? _clientLogError;
        private long _clientLogLines;
        private bool _clientLogUnavailable;
        private List<int> _held = [];
        private double _simSeconds;
        private bool _polled;
        private bool _closed;
        private Decision? _decided;

        public WaitUntilParams Parameters => parameters;

        /// <summary>Evaluates every condition against the state, on the UI thread; the decision when the wait is over, else null.</summary>
        public Decision? Poll(Func<IAutomationState?> stateProvider, WaitClock clock, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (_closed || cancellationToken.IsCancellationRequested)
                {
                    return null;
                }

                IAutomationState? state = stateProvider();
                if (state is null)
                {
                    return Decide(new Decision(NoState: true, NoClientLog: false, Result(met: false, 0), null, []));
                }

                Evaluate(state);
                if (_clientLogUnavailable)
                {
                    return Decide(new Decision(NoState: false, NoClientLog: true, Result(met: false, 0), null, []));
                }

                bool met = parameters.RequireAll ? (_held.Count == parameters.Conditions.Count) : (_held.Count > 0);
                if (!met)
                {
                    return null;
                }

                WaitUntilResult result = Result(met: true, (int)clock.Elapsed.TotalMilliseconds);
                // The capture comes first, so it shows the state that met the conditions rather than what the actions change.
                object? captured = Capture();
                List<StartedAction> started = [.. parameters.Then.Select(action => Start(state, action))];
                return Decide(new Decision(NoState: false, NoClientLog: false, result, captured, started));
            }
        }

        /// <summary>Ends the polling; the decision a poll reached before this, if any.</summary>
        public Decision? Close()
        {
            lock (_gate)
            {
                _closed = true;
                return _decided;
            }
        }

        /// <summary>
        /// The answer for a wait that ran out of time: each unmatched <c>client_log_matches</c> takes the reader's count of every
        /// line read so far, including lines read after the last poll, so the answer counts what the wait read rather than a held
        /// poll's view.
        /// </summary>
        public WaitUntilResult NotMet(int elapsedMs)
        {
            lock (_gate)
            {
                if (_polled)
                {
                    for (int index = 0; index < parameters.Conditions.Count; index++)
                    {
                        if ((parameters.Conditions[index].Kind == WaitUntilKind.ClientLogMatches) && (_matched[index] is null))
                        {
                            _last[index] = EvaluateClientLog(index).Value;
                        }
                    }
                }

                return Result(met: false, elapsedMs);
            }
        }

        private Decision Decide(Decision decision)
        {
            _closed = true;
            _decided = decision;
            return decision;
        }

        private WaitUntilResult Result(bool met, int elapsedMs) =>
            new(
                met,
                [.. _held],
                _simSeconds,
                elapsedMs,
                [.. parameters.Conditions.Select((condition, index) => new WaitUntilLastValue(index, condition.Name, _last[index]))],
                null,
                null,
                null
            );

        /// <summary>The screenshot target rendered now, or the message saying why it could not be; null when none was asked for.</summary>
        private object? Capture()
        {
            if (parameters.Screenshot is not { } target)
            {
                return null;
            }

            try
            {
                object captured = screenshots.Capture(target);
                return (captured is HandlerErrorResult error) ? $"{error.Error.Code}: {error.Error.Message}" : captured;
            }
            catch (Exception ex)
            {
                Log.WaitUntilCouldNotCaptureThe(ex);
                return ex.Message;
            }
        }

        /// <summary>Starts <paramref name="action"/>: its synchronous part, which issues the command, runs here on the UI thread.</summary>
        private static StartedAction Start(IAutomationState state, WaitUntilAction action) => new(action, Run(state, action));

        private static Task<AutomationActionOutcome> Run(IAutomationState state, WaitUntilAction action) =>
            action.Kind switch
            {
                WaitUntilActionKind.Pause => state.PauseAsync(),
                WaitUntilActionKind.Unpause => state.UnpauseAsync(),
                WaitUntilActionKind.SetRate => state.SetRateAsync(action.Rate),
                _ => throw new UnreachableException($"wait_until action {action.Kind} has no run."),
            };

        private void Evaluate(IAutomationState state)
        {
            if (!_polled)
            {
                Array.Fill(_logCursor, state.TerminalCursor);
                StartClientLog(state);
                _polled = true;
            }

            _simSeconds = state.ScenarioElapsedSeconds;
            List<int> held = [];
            for (int index = 0; index < parameters.Conditions.Count; index++)
            {
                (bool holds, string value) = EvaluateOne(index, parameters.Conditions[index], state);
                _last[index] = value;
                if (holds)
                {
                    held.Add(index);
                }
            }

            _held = held;
        }

        /// <summary>
        /// Records where the client log stands at the wait's first poll: the wait reads lines written from then on, or with
        /// <c>fromStart</c> the whole log from its first line. A client that writes none leaves nothing to read, which decides
        /// the wait rather than timing it out.
        /// </summary>
        private void StartClientLog(IAutomationState state)
        {
            if (!_wantsClientLog)
            {
                return;
            }

            string path = state.ClientLogPath;
            if (string.IsNullOrEmpty(path))
            {
                _clientLogUnavailable = true;
                return;
            }

            // One FileInfo, so the existence check and the length cannot disagree about a file that appears or vanishes between them.
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                _clientLogUnavailable = true;
                return;
            }

            bool fromStart = parameters.Conditions.Any(condition => (condition.Kind == WaitUntilKind.ClientLogMatches) && condition.FromStart);
            _clientLog = new ClientLogTail(path, fromStart ? 0 : info.Length);
        }

        /// <summary>
        /// Reads the lines the client log gained since the last read, off the UI thread, and notes them: each still-unmatched
        /// condition takes the first line its regex matches. An unreadable log leaves its message as the condition's value and
        /// the wait keeps polling.
        /// </summary>
        public void ReadClientLog()
        {
            ClientLogTail? tail;
            lock (_gate)
            {
                tail = _clientLog;
            }

            if (tail is null)
            {
                return;
            }

            IReadOnlyList<string> lines;
            string? failure = null;
            try
            {
                lines = tail.Read();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lines = [];
                failure = ex.Message;
                Log.ClientLogMatchesCouldNotRead(ex, tail.FilePath);
            }

            lock (_gate)
            {
                if (_closed)
                {
                    return;
                }

                if (failure is not null)
                {
                    _clientLogError = failure;
                    return;
                }

                _clientLogError = null;
                _clientLogLines += lines.Count;
                RecordClientLogMatches(lines);
            }
        }

        /// <summary>Gives each not-yet-matched <c>client_log_matches</c> the first of <paramref name="lines"/> its regex matches.</summary>
        private void RecordClientLogMatches(IReadOnlyList<string> lines)
        {
            for (int index = 0; index < parameters.Conditions.Count; index++)
            {
                WaitUntilCondition condition = parameters.Conditions[index];
                if ((condition.Kind != WaitUntilKind.ClientLogMatches) || (_matched[index] is not null))
                {
                    continue;
                }

                foreach (string line in lines)
                {
                    if (condition.Pattern?.IsMatch(line) == true)
                    {
                        _matched[index] = line;
                        break;
                    }
                }
            }
        }

        /// <summary>A <c>client_log_matches</c>: the sticky line this wait's reader matched, else the read error, else how far it read.</summary>
        private (bool Holds, string Value) EvaluateClientLog(int index)
        {
            if (_matched[index] is { } line)
            {
                return (true, $"matched: {line}");
            }

            return (_clientLogError is { } error) ? (false, $"log unreadable: {error}") : (false, $"no match ({_clientLogLines} lines read)");
        }

        private (bool Holds, string Value) EvaluateOne(int index, WaitUntilCondition condition, IAutomationState state)
        {
            if (condition.Kind == WaitUntilKind.SimSeconds)
            {
                return (_simSeconds >= condition.AtLeast, $"sim {_simSeconds.ToString("F1", CultureInfo.InvariantCulture)}");
            }

            if (condition.Kind == WaitUntilKind.Paused)
            {
                return state.IsPaused ? (true, "paused") : (false, "running");
            }

            if (condition.Kind == WaitUntilKind.LogMatches)
            {
                _matched[index] ??= FirstMatch(index, condition, state);
                return (_matched[index] is { } message) ? (true, $"matched: {message}") : (false, "no match");
            }

            if (condition.Kind == WaitUntilKind.ClientLogMatches)
            {
                return EvaluateClientLog(index);
            }

            AircraftModel? aircraft = state.Aircraft.FirstOrDefault(candidate =>
                string.Equals(candidate.Callsign, condition.Callsign, StringComparison.OrdinalIgnoreCase)
            );
            return (aircraft is null) ? (false, "absent") : EvaluateAircraft(index, condition, aircraft);
        }

        private (bool Holds, string Value) EvaluateAircraft(int index, WaitUntilCondition condition, AircraftModel aircraft)
        {
            string groundValue = aircraft.IsOnGround ? "on ground" : "airborne";
            string phaseValue = $"phase {aircraft.CurrentPhase}";
            bool inPhase = string.Equals(aircraft.CurrentPhase, condition.Phase, StringComparison.OrdinalIgnoreCase);
            return condition.Kind switch
            {
                WaitUntilKind.OnGround => (aircraft.IsOnGround, groundValue),
                WaitUntilKind.Landed => EvaluateLanded(index, aircraft),
                WaitUntilKind.PhaseIs => (inPhase, phaseValue),
                WaitUntilKind.PhaseIsNot => (!inPhase, phaseValue),
                WaitUntilKind.QueueEmpty => string.IsNullOrEmpty(aircraft.PendingCommands)
                    ? (true, "queue empty")
                    : (false, $"queue: {aircraft.PendingCommands}"),
                _ => throw new UnreachableException($"wait_until kind {condition.Kind} is not an aircraft condition."),
            };
        }

        private (bool Holds, string Value) EvaluateLanded(int index, AircraftModel aircraft)
        {
            if (!aircraft.IsOnGround)
            {
                _seenAirborne[index] = true;
                return (false, "airborne");
            }

            return _seenAirborne[index] ? (true, "landed") : (false, "on ground, not seen airborne");
        }

        /// <summary>The message of the first terminal line past this condition's cursor that it matches; advances the cursor.</summary>
        private string? FirstMatch(int index, WaitUntilCondition condition, IAutomationState state)
        {
            foreach (TerminalEntry entry in state.TerminalEntriesSince(_logCursor[index]))
            {
                _logCursor[index] = entry.Sequence;
                if (!entry.IsHistory && Matches(condition, entry))
                {
                    return entry.Message;
                }
            }

            return null;
        }

        private static bool Matches(WaitUntilCondition condition, TerminalEntry entry)
        {
            if ((condition.Callsign.Length > 0) && !string.Equals(entry.Callsign, condition.Callsign, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return condition.Pattern?.IsMatch(entry.Message) == true;
        }
    }
}

internal static partial class WaitUntilHandlerLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "wait_until could not encode the screenshot taken at the match")]
    internal static partial void WaitUntilCouldNotEncodeThe(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "wait_until action {Action} was refused: {Error}")]
    internal static partial void WaitUntilActionWasRefused(this ILogger logger, string action, string? error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "wait_until action {Action} failed")]
    internal static partial void WaitUntilActionFailed(this ILogger logger, Exception ex, string action);

    [LoggerMessage(Level = LogLevel.Error, Message = "wait_until could not capture the screenshot at the match")]
    internal static partial void WaitUntilCouldNotCaptureThe(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "client_log_matches could not read the client log {Path}")]
    internal static partial void ClientLogMatchesCouldNotRead(this ILogger logger, Exception ex, string path);
}
