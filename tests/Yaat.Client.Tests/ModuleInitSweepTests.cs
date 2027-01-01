using System.Diagnostics;
using System.Globalization;
using Xunit;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests;

// Several processes of this assembly start together in a full test run. Each creates its folder a moment before its pid
// marker, so a sweep that reaps a folder with no marker yet takes a sibling's folder from under it.
public sealed class ModuleInitSweepTests : IDisposable
{
    private const string PidMarker = ".yaat-pid";

    private readonly string _root = Directory.CreateTempSubdirectory("yaat-client-sweep-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void FreshFolderWithoutMarker_IsKept()
    {
        string subdir = NewSubfolder();

        TestRunFolder.SweepStaleDirs(_root);

        Assert.True(Directory.Exists(subdir), $"a folder with no marker yet may belong to a starting process, but the sweep reaped {subdir}");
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
    public void FolderOfEndedProcess_IsReaped()
    {
        string subdir = NewSubfolder();
        using Process process =
            Process.Start("dotnet", "--version")
            ?? throw new InvalidOperationException("the sweep test needs a child process, but `dotnet --version` could not be started");
        process.WaitForExit();
        WriteMarker(subdir, process.Id);

        TestRunFolder.SweepStaleDirs(_root);

        Assert.False(Directory.Exists(subdir), $"an ended process left {subdir} behind, but the sweep kept it");
    }

    [Fact]
    public void FolderOfThisProcess_IsKept()
    {
        string subdir = NewSubfolder();
        WriteMarker(subdir, Environment.ProcessId);

        TestRunFolder.SweepStaleDirs(_root);

        Assert.True(Directory.Exists(subdir), $"this running process owns {subdir}, but the sweep reaped it");
    }

    private static void WriteMarker(string dir, int pid) =>
        File.WriteAllText(Path.Combine(dir, PidMarker), pid.ToString(CultureInfo.InvariantCulture));

    private string NewSubfolder() => Directory.CreateDirectory(Path.Combine(_root, Guid.NewGuid().ToString("N"))).FullName;
}
