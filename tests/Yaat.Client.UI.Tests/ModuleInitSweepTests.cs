using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Xunit;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Sim.Testing;

namespace Yaat.Client.UI.Tests;

// ModuleInit's startup sweep must never reap a sibling test process's folder before that process has written its pid
// marker: a run creates the folder a moment before the marker, and dotnet test starts the assemblies concurrently.
public sealed class ModuleInitSweepTests : IDisposable
{
    private const string PidMarker = ".yaat-pid";

    private static readonly string[] TempVariables = ["TMP", "TEMP", "TMPDIR"];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "yaat-sweep-tests", Guid.NewGuid().ToString("N"));

    public ModuleInitSweepTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void FreshFolderWithoutMarker_IsKept()
    {
        string subdir = NewSubfolder();

        TestRunFolder.SweepStaleDirs(_root);

        Assert.True(Directory.Exists(subdir), $"a folder with no marker yet is not provably stale, but the sweep reaped {subdir}");
    }

    [Fact]
    public void FreshFolderWithEmptyMarker_IsKept()
    {
        string subdir = NewSubfolder();
        File.WriteAllText(Path.Combine(subdir, PidMarker), string.Empty);

        TestRunFolder.SweepStaleDirs(_root);

        Assert.True(Directory.Exists(subdir), $"a marker written but not yet filled in is not provably stale, but the sweep reaped {subdir}");
    }

    [Fact]
    public void OldFolderWithoutMarker_IsReaped()
    {
        string subdir = NewSubfolder();
        Directory.SetLastWriteTimeUtc(subdir, DateTime.UtcNow.AddHours(-2));

        TestRunFolder.SweepStaleDirs(_root);

        Assert.False(Directory.Exists(subdir), $"a folder with no marker for two hours is stale, but the sweep kept {subdir}");
    }

    [Fact]
    public void FolderOfExitedProcess_IsReaped()
    {
        string subdir = NewSubfolder();
        using Process process =
            Process.Start("dotnet", "--version")
            ?? throw new InvalidOperationException("the sweep test needs a child process, but `dotnet --version` could not be started");
        process.WaitForExit();
        File.WriteAllText(Path.Combine(subdir, PidMarker), process.Id.ToString(CultureInfo.InvariantCulture));

        TestRunFolder.SweepStaleDirs(_root);

        Assert.False(Directory.Exists(subdir), $"an exited process left {subdir} behind, but the sweep kept it");
    }

    [Fact]
    public void FolderOfLiveProcess_IsKept()
    {
        string subdir = NewSubfolder();
        File.WriteAllText(Path.Combine(subdir, PidMarker), Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

        TestRunFolder.SweepStaleDirs(_root);

        Assert.True(Directory.Exists(subdir), $"a live process owns {subdir}, but the sweep reaped it");
    }

    [Fact]
    public void FolderWhosePidNowBelongsToAProcessWeMayNotOpen_IsKept()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows refuses to open another account's process to ask whether it has exited");

        // The System process: always running, and closed to every account that is not elevated.
        const int systemPid = 4;
        using (var system = Process.GetProcessById(systemPid))
        {
            Exception? denied = Record.Exception(() => system.HasExited);
            Assert.SkipWhen(denied is null, "this run is elevated enough to open the System process, so nothing is denied");
            Assert.IsType<Win32Exception>(denied);
        }

        string subdir = NewSubfolder();
        File.WriteAllText(Path.Combine(subdir, PidMarker), systemPid.ToString(CultureInfo.InvariantCulture));

        TestRunFolder.SweepStaleDirs(_root);

        Assert.True(Directory.Exists(subdir), $"a running process holds the pid in {subdir}, but the sweep reaped it");
    }

    // xUnit's exit watchdog fails the run when the process outlives Main by 11 s, so nothing ModuleInit sets up may work at
    // exit: a run leaves its folder behind and the next run's sweep reaps it.
    [Fact]
    public async Task ProcessExit_LeavesTheRunsFolderForTheNextSweep()
    {
        string tempRoot = Path.Combine(_root, "temp");
        Directory.CreateDirectory(tempRoot);
        using Process child = StartTestHostHelp(tempRoot);
        CancellationToken cancel = TestContext.Current.CancellationToken;
        Task<string> outputTask = child.StandardOutput.ReadToEndAsync(cancel);
        Task<string> errorsTask = child.StandardError.ReadToEndAsync(cancel);
        try
        {
            await HangGuard.AwaitOrHangAsync(child.WaitForExitAsync(cancel), "the child test host's --help run");
            await HangGuard.AwaitOrHangAsync(Task.WhenAll(outputTask, errorsTask), "the child test host's output");
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
            }
        }
        string output = (await outputTask).Trim();
        string errors = (await errorsTask).Trim();

        string runsRoot = Path.Combine(tempRoot, "yaat-ui-tests");
        Assert.True(
            Directory.Exists(runsRoot),
            $"the child test host never ran ModuleInit under {tempRoot}; exit {child.ExitCode}; stdout: {output}; stderr: {errors}"
        );
        Assert.True(child.ExitCode == 0, $"the child test host's --help run failed; exit {child.ExitCode}; stdout: {output}; stderr: {errors}");
        string? childDir = Directory
            .EnumerateDirectories(runsRoot)
            .SingleOrDefault(dir => ReadMarker(dir) == child.Id.ToString(CultureInfo.InvariantCulture));
        Assert.True(
            childDir is not null,
            $"the child's run folder under {runsRoot} was gone after it exited: ModuleInit deleted it at process exit, work that runs "
                + $"inside xUnit's 11 s exit watchdog; exit {child.ExitCode}; stderr: {errors}"
        );

        TestRunFolder.SweepStaleDirs(runsRoot);

        Assert.False(Directory.Exists(childDir), $"the child has exited, but the next run's sweep kept {childDir}");
    }

    private static Process StartTestHostHelp(string tempRoot)
    {
        string host = Environment.ProcessPath ?? throw new InvalidOperationException("the test host has no process path to start a child from");
        var start = new ProcessStartInfo(host)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(typeof(ModuleInit).Assembly.Location);
        }
        start.ArgumentList.Add("--help");
        foreach (string name in TempVariables)
        {
            start.Environment[name] = tempRoot;
        }

        return Process.Start(start) ?? throw new InvalidOperationException($"could not start the child test host {host}");
    }

    private static string? ReadMarker(string dir)
    {
        string marker = Path.Combine(dir, PidMarker);
        return File.Exists(marker) ? File.ReadAllText(marker).Trim() : null;
    }

    private string NewSubfolder()
    {
        string subdir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(subdir);
        return subdir;
    }
}
