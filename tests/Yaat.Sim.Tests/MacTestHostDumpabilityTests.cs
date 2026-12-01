using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Xunit;

namespace Yaat.Sim.Tests;

/// <summary>
/// YAAT-3280: test-all.ps1 asks the runtime for a dump when a test host crashes on the Mac builder, and its stall watchdog
/// dumps a hung host with dotnet-dump. Both go through task_for_pid, which macOS refuses unless the target carries the
/// com.apple.security.get-task-allow entitlement; the SDK's ad-hoc-signed apphost does not, so the root
/// Directory.Build.targets re-signs each test apphost with build/macos/test-host.entitlements. This pins that the running
/// test host can be dumped.
/// </summary>
public sealed class MacTestHostDumpabilityTests
{
    [Fact]
    public async Task OnMacOS_TheRuntimesCreatedump_CanDumpThisTestHost()
    {
        // macOS refuses task_for_pid on a process whose signature lacks com.apple.security.get-task-allow; Windows and
        // Linux dump without it.
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS gates task_for_pid on the target's entitlements");

        string createdump = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "createdump");
        string dumpPath = Path.Combine(Path.GetTempPath(), $"yaat-dumpability-{Guid.NewGuid():N}.dmp");
        var start = new ProcessStartInfo(createdump) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "--normal", "-f", dumpPath, Environment.ProcessId.ToString(CultureInfo.InvariantCulture) })
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using Process process = Process.Start(start)!;
            Task<string> stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            Task<string> stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);

            // A hang guard only: a healthy dump of this host took 93 ms on the Mac builder.
            using var hangGuard = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            hangGuard.CancelAfter(TimeSpan.FromMinutes(5));
            try
            {
                await process.WaitForExitAsync(hangGuard.Token);
            }
            catch (OperationCanceledException)
                when (hangGuard.IsCancellationRequested && !TestContext.Current.CancellationToken.IsCancellationRequested)
            {
                // Kill and reap createdump before the finally deletes its dump, so no half-written file is left behind.
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(TestContext.Current.CancellationToken);
                Assert.Fail($"createdump hung for 5 min dumping pid {Environment.ProcessId}");
            }
            string output = await stdout + await stderr;

            Assert.True(
                (process.ExitCode == 0) && File.Exists(dumpPath),
                $"createdump could not dump this test host (exit {process.ExitCode}); test-all's Mac crash dumps cannot work:\n{output}"
            );
        }
        finally
        {
            File.Delete(dumpPath);
        }
    }
}
