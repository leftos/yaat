using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Yaat.Client.Automation;
using Yaat.Client.Automation.Handlers;
using Yaat.Client.Automation.Protocol;
using Yaat.Client.UI.Tests.Helpers;

namespace Yaat.Client.UI.Tests.Automation;

/// <summary>
/// <c>wait_for</c> over a real named pipe: each condition met at once or across a delayed UI change, the timeout and its
/// clamp, the coded param errors, and the poll stopping when the host stops or the client goes.
/// </summary>
public sealed class AutomationWaitForTests : AutomationHostFixture
{
    private static readonly TimeSpan ChangeDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan PollDeadline = TimeSpan.FromMinutes(2);

    /// <summary>wait_for's own pause between polls; a test advances the clock by one to queue the next poll.</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>A border whose <see cref="Probe"/> getter counts its reads, so a test sees each UI-thread poll of <c>[Probe=...]</c>.</summary>
    private sealed class ProbeBorder : Border
    {
        private int _reads;

        public int Reads => _reads;

        public string Probe
        {
            get
            {
                _reads++;
                return "idle";
            }
        }
    }

    private async Task<JsonElement> WaitFor(object parameters)
    {
        using AutomationHost host = StartHost(() => Windows);
        await using AutomationPipeTestClient client = await Connect();
        return await Send(client, ProtocolMethods.WaitFor, parameters);
    }

    /// <summary>
    /// Connects, checks the condition does not hold yet, arms <paramref name="change"/> to run after <see cref="ChangeDelay"/>,
    /// then sends <c>wait_for</c>, and checks the answer came after the change.
    /// </summary>
    private async Task<JsonElement> WaitForAcross(Func<bool> conditionHolds, Action change, object parameters)
    {
        using AutomationHost host = StartHost(() => Windows);
        await using AutomationPipeTestClient client = await Connect();
        Assert.False(conditionHolds(), "The condition already holds before the change.");
        bool changed = false;
        DispatcherTimer.RunOnce(
            () =>
            {
                change();
                changed = true;
            },
            ChangeDelay
        );

        JsonElement response = await Send(client, ProtocolMethods.WaitFor, parameters);

        Assert.True(changed, $"wait_for answered before the change: {response}");
        return response;
    }

    private static string NeverMetRequest() =>
        JsonSerializer.Serialize(
            new
            {
                id = "wait",
                method = ProtocolMethods.WaitFor,
                @params = new
                {
                    selector = "ProbeBorder[Probe=ready]",
                    condition = "exists",
                    timeoutMs = 30000,
                },
            }
        );

    private static async Task UntilPolled(ProbeBorder probe)
    {
        var stopwatch = Stopwatch.StartNew();
        while (probe.Reads == 0)
        {
            Assert.True(stopwatch.Elapsed < PollDeadline, "hung: wait_for never polled the probe.");
            await Task.Delay(20);
        }
    }

    [AvaloniaFact]
    public async Task WaitFor_Exists_SucceedsWithTheMatchCount()
    {
        ShowWindow("WaitWindow", Pad(), null);

        JsonElement result = Result(
            await WaitFor(
                new
                {
                    selector = "#Pad",
                    condition = "exists",
                    timeoutMs = WaitForHandler.MaxTimeoutMs,
                }
            )
        );

        Assert.Equal(1, result.GetProperty("matchCount").GetInt32());
    }

    [AvaloniaFact]
    public async Task WaitFor_NotExists_SucceedsAfterTheElementIsRemoved()
    {
        var panel = new StackPanel();
        panel.Children.Add(Pad());
        ShowWindow("WaitWindow", panel, null);

        JsonElement result = Result(
            await WaitForAcross(
                () => panel.Children.Count == 0,
                () => panel.Children.Clear(),
                new
                {
                    selector = "#Pad",
                    condition = "not_exists",
                    timeoutMs = WaitForHandler.MaxTimeoutMs,
                }
            )
        );

        Assert.Equal(0, result.GetProperty("matchCount").GetInt32());
    }

    [AvaloniaFact]
    public async Task WaitFor_Visible_SucceedsAfterTheElementIsShown()
    {
        Border pad = Pad();
        pad.IsVisible = false;
        ShowWindow("WaitWindow", pad, null);

        JsonElement result = Result(
            await WaitForAcross(
                () => pad.IsVisible,
                () => pad.IsVisible = true,
                new
                {
                    selector = "#Pad",
                    condition = "visible",
                    timeoutMs = WaitForHandler.MaxTimeoutMs,
                }
            )
        );

        Assert.Equal(1, result.GetProperty("matchCount").GetInt32());
    }

    [AvaloniaFact]
    public async Task WaitFor_Enabled_SucceedsAfterTheElementIsEnabled()
    {
        var box = new TextBox { Name = "Box", IsEnabled = false };
        ShowWindow("WaitWindow", box, null);

        JsonElement result = Result(
            await WaitForAcross(
                () => box.IsEffectivelyEnabled,
                () => box.IsEnabled = true,
                new
                {
                    selector = "#Box",
                    condition = "enabled",
                    timeoutMs = WaitForHandler.MaxTimeoutMs,
                }
            )
        );

        Assert.Equal(1, result.GetProperty("matchCount").GetInt32());
    }

    [AvaloniaFact]
    public async Task WaitFor_TextEquals_SucceedsAfterADelayedTextChange()
    {
        var status = new TextBlock { Name = "Status", Text = "loading" };
        ShowWindow("WaitWindow", status, null);

        JsonElement result = Result(
            await WaitForAcross(
                () => status.Text == "ready",
                () => status.Text = "ready",
                new
                {
                    selector = "#Status",
                    condition = "text_equals",
                    text = "ready",
                    timeoutMs = WaitForHandler.MaxTimeoutMs,
                }
            )
        );

        Assert.Equal(1, result.GetProperty("matchCount").GetInt32());
    }

    [AvaloniaFact]
    public async Task WaitFor_TextContains_SucceedsOnAPartialText()
    {
        ShowWindow("WaitWindow", new TextBlock { Name = "Status", Text = "Status: ready" }, null);

        JsonElement result = Result(
            await WaitFor(
                new
                {
                    selector = "#Status",
                    condition = "text_contains",
                    text = "ready",
                    timeoutMs = WaitForHandler.MaxTimeoutMs,
                }
            )
        );

        Assert.Equal(1, result.GetProperty("matchCount").GetInt32());
    }

    [AvaloniaFact]
    public async Task WaitFor_CountEquals_SucceedsWhenTheCountIsReached()
    {
        var list = new StackPanel { Name = "List" };
        list.Children.Add(new TextBlock { Text = "one" });
        list.Children.Add(new TextBlock { Text = "two" });
        ShowWindow("WaitWindow", list, null);

        JsonElement result = Result(
            await WaitForAcross(
                () => list.Children.Count == 3,
                () => list.Children.Add(new TextBlock { Text = "three" }),
                new
                {
                    selector = "#List > TextBlock",
                    condition = "count_equals",
                    count = 3,
                    timeoutMs = WaitForHandler.MaxTimeoutMs,
                }
            )
        );

        Assert.Equal(3, result.GetProperty("matchCount").GetInt32());
    }

    [AvaloniaFact]
    public async Task WaitFor_ConditionNeverMet_ReturnsTimeoutAfterTheTimeout()
    {
        ShowWindow("WaitWindow", Pad(), null);
        using AutomationHost host = StartHost(() => Windows);
        await using AutomationPipeTestClient client = await Connect();
        var stopwatch = Stopwatch.StartNew();

        JsonElement error = Error(
            await Send(
                client,
                ProtocolMethods.WaitFor,
                new
                {
                    selector = "#Pad",
                    condition = "not_exists",
                    timeoutMs = 500,
                }
            ),
            AutomationErrorCodes.Timeout
        );

        stopwatch.Stop();
        // Only the lower bound is checked: the wait lasted its own 500 ms timeout. A loaded machine can stretch it without limit,
        // and the client's reply hang guard catches a wait that never returns.
        Assert.True(stopwatch.ElapsedMilliseconds >= 500, $"the wait ended before its 500 ms timeout: {stopwatch.ElapsedMilliseconds} ms");
        Assert.Contains("matched 1", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(1, error.GetProperty("details").GetProperty("matchCount").GetInt32());
    }

    [AvaloniaFact]
    public async Task WaitFor_TimeoutBelowTheFloor_IsClampedTo100Ms()
    {
        ShowWindow("WaitWindow", Pad(), null);
        using AutomationHost host = StartHost(() => Windows);
        await using AutomationPipeTestClient client = await Connect();
        var stopwatch = Stopwatch.StartNew();

        JsonElement error = Error(
            await Send(
                client,
                ProtocolMethods.WaitFor,
                new
                {
                    selector = "#Missing",
                    condition = "exists",
                    timeoutMs = 10,
                }
            ),
            AutomationErrorCodes.Timeout
        );

        stopwatch.Stop();
        Assert.True(stopwatch.ElapsedMilliseconds >= 100, $"Gave up after {stopwatch.ElapsedMilliseconds} ms");
        Assert.Equal(100, error.GetProperty("details").GetProperty("timeoutMs").GetInt32());
        Assert.Equal(0, error.GetProperty("details").GetProperty("matchCount").GetInt32());
    }

    /// <summary>A hang guard on a wait that holds the UI thread. A passing run never reaches it.</summary>
    private static readonly TimeSpan QueueHangGuard = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Holds the UI thread until wait_for's next poll is queued behind it: the pause after the poll that just ran fires, and
    /// the poll posts its job, which nothing runs. The clock's own timers say when, so a stray dispatcher job cannot pass for
    /// the poll.
    /// </summary>
    private static void UntilNextPollQueued(PollClock clock)
    {
        clock.UntilPaused(); // the pause after the poll that ran is armed
        int created = clock.Created;
        clock.Advance(PollInterval); // the pause fires: the next poll posts its job
        clock.UntilCreated(created + 1); // that poll armed its next timer, so its job is on the queue
    }

    /// <summary>
    /// A FakeTimeProvider that counts the timers made on it, and the poll pauses among them, so the test advances only once
    /// the wait has armed the one it means.
    /// </summary>
    private sealed class PollClock(FakeTimeProvider inner) : TimeProvider
    {
        private int _created;
        private int _pauses;

        public int Created => Volatile.Read(ref _created);

        public override long TimestampFrequency => inner.TimestampFrequency;

        public override long GetTimestamp() => inner.GetTimestamp();

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = inner.CreateTimer(callback, state, dueTime, period);
            Interlocked.Increment(ref _created);
            if (dueTime == PollInterval)
            {
                Interlocked.Increment(ref _pauses);
            }

            return timer;
        }

        public void Advance(TimeSpan by) => inner.Advance(by);

        /// <summary>Waits until wait_for has armed a pause between polls, failing as hung once the hang guard passes.</summary>
        public void UntilPaused() => Until(() => Volatile.Read(ref _pauses) > 0, "hung: wait_for never armed its poll pause.");

        /// <summary>Waits until the wait has created <paramref name="count"/> timers, failing as hung once the hang guard passes.</summary>
        public void UntilCreated(int count) =>
            Until(() => Volatile.Read(ref _created) >= count, $"hung: wait_for never armed timer {count} of its poll.");

        private static void Until(Func<bool> armed, string message)
        {
            var guard = Stopwatch.StartNew();
            while (!armed())
            {
                Assert.True(guard.Elapsed < QueueHangGuard, message);
                Thread.Sleep(5);
            }
        }
    }

    [AvaloniaFact]
    public async Task WaitFor_HostDisposedMidWait_StopsPolling()
    {
        var probe = new ProbeBorder();
        ShowWindow("WaitWindow", probe, null);
        var clock = new PollClock(new FakeTimeProvider());
        using AutomationHost host = StartHost(() => Windows, () => null, clock);
        await using AutomationPipeTestClient client = await Connect();
        await client.WriteLineAsync(NeverMetRequest());
        await UntilPolled(probe);
        UntilNextPollQueued(clock);
        int readsAtDispose = probe.Reads;

        host.Dispose();

        Assert.Null(await client.ReadLineAsync());
        // Every poll queued before the host stopped runs now; none may read the probe after the stop.
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(readsAtDispose, probe.Reads);
    }

    [AvaloniaFact]
    public async Task WaitFor_ClientDisconnectedMidWait_StopsPolling()
    {
        var probe = new ProbeBorder();
        ShowWindow("WaitWindow", probe, null);
        var clock = new PollClock(new FakeTimeProvider());
        using AutomationHost host = StartHost(() => Windows, () => null, clock);
        AutomationPipeTestClient client = await Connect();
        await client.WriteLineAsync(NeverMetRequest());
        await UntilPolled(probe);
        UntilNextPollQueued(clock);
        int readsAtDisconnect = probe.Reads;

        // Subscribed before the client goes, so the host's signal ends the wait.
        var withdrawn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.RequestCancelledByDisconnect += () => withdrawn.TrySetResult();

        // Started without yielding the UI thread, so the queued poll cannot run before the host has seen the client go.
        ValueTask disconnecting = client.DisposeAsync();
        Assert.True(withdrawn.Task.Wait(QueueHangGuard), "hung: the host never cancelled the wait_for after the client disconnected.");
        await disconnecting;

        Dispatcher.UIThread.RunJobs();
        Assert.Equal(readsAtDisconnect, probe.Reads);
    }

    [AvaloniaTheory]
    [InlineData("{\"selector\":\"#Pad\",\"condition\":\"appears\"}", "condition")]
    [InlineData("{\"selector\":\"#Pad\"}", "condition")]
    [InlineData("{\"selector\":\"#Pad\",\"condition\":\"text_equals\"}", "text")]
    [InlineData("{\"selector\":\"#Pad\",\"condition\":\"text_contains\",\"text\":5}", "text")]
    [InlineData("{\"selector\":\"#Pad\",\"condition\":\"count_equals\"}", "count")]
    [InlineData("{\"selector\":\"#Pad\",\"condition\":\"count_equals\",\"count\":\"3\"}", "count")]
    [InlineData("{\"selector\":\"#Pad\",\"condition\":\"exists\",\"timeoutMs\":\"fast\"}", "timeoutMs")]
    public async Task WaitFor_BadParams_ReturnInvalidParamNamingTheParam(string paramsJson, string param)
    {
        ShowWindow("WaitWindow", Pad(), null);
        using AutomationHost host = StartHost(() => Windows);
        await using AutomationPipeTestClient client = await Connect();

        JsonElement error = Error(await SendRawParams(client, ProtocolMethods.WaitFor, paramsJson), AutomationErrorCodes.InvalidParam);

        Assert.Equal(param, error.GetProperty("details").GetProperty("param").GetString());
    }

    [AvaloniaFact]
    public async Task WaitFor_BadSelector_ReturnsInvalidSelector()
    {
        ShowWindow("WaitWindow", Pad(), null);

        Error(await WaitFor(new { selector = "Button[", condition = "exists" }), AutomationErrorCodes.InvalidSelector);
    }
}
