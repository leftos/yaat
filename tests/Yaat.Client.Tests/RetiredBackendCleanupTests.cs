using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Client.Services;

namespace Yaat.Client.Tests;

/// <summary>
/// The startup removal of the <c>cuda13</c> backend folder an earlier YAAT downloaded. Each test has a fresh temp root.
/// </summary>
public sealed class RetiredBackendCleanupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "yaat-retired-backend-tests", Guid.NewGuid().ToString("N"));
    private readonly CapturingLogger _log = new();

    private string BackendsRoot => Path.Combine(_root, "backends");

    private string Retired => Path.Combine(BackendsRoot, "cuda13");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void FolderWithFilesAndSubfolders_IsDeleted_AndTheSherpaSetStays()
    {
        string native = Path.Combine(Retired, "runtimes", "win-x64", "native", "cuda13");
        WriteFile(Path.Combine(Retired, ".installed"));
        WriteFile(Path.Combine(native, "cudart64_13.dll"));
        string sherpa = Path.Combine(BackendsRoot, "sherpa-cuda13", "onnxruntime.dll");
        WriteFile(sherpa);

        RetiredBackendCleanup.Remove(BackendsRoot, _log);

        Assert.False(Directory.Exists(Retired));
        Assert.True(File.Exists(sherpa));
        Assert.Contains(Retired, Assert.Single(_log.Messages(LogLevel.Information)), StringComparison.Ordinal);
    }

    [Fact]
    public void NoRetiredFolder_DoesNothing()
    {
        Directory.CreateDirectory(BackendsRoot);

        RetiredBackendCleanup.Remove(BackendsRoot, _log);

        Assert.True(Directory.Exists(BackendsRoot));
        Assert.DoesNotContain(_log.Entries, entry => entry.Level > LogLevel.Debug);
    }

    [Fact]
    public void NoBackendsRoot_DoesNothing()
    {
        RetiredBackendCleanup.Remove(BackendsRoot, _log);

        Assert.False(Directory.Exists(BackendsRoot));
        Assert.DoesNotContain(_log.Entries, entry => entry.Level > LogLevel.Debug);
    }

    [Fact]
    public void RetiredFolderThatIsALink_LosesOnlyTheLink()
    {
        string target = Path.Combine(_root, "elsewhere");
        string kept = Path.Combine(target, "keep.txt");
        WriteFile(kept);
        Directory.CreateDirectory(BackendsRoot);
        CreateDirectoryLink(Retired, target);

        RetiredBackendCleanup.Remove(BackendsRoot, _log);

        Assert.False(Directory.Exists(Retired));
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public void FileHeldOpen_LogsOneWarning_AndTheNextCallRemovesTheRest()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to delete a file that is held open.");
        string held = Path.Combine(Retired, "held.dll");
        WriteFile(held);

        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            RetiredBackendCleanup.Remove(BackendsRoot, _log);
        }

        Assert.Contains(Retired, Assert.Single(_log.Messages(LogLevel.Warning)), StringComparison.Ordinal);
        Assert.True(File.Exists(held));

        RetiredBackendCleanup.Remove(BackendsRoot, _log);

        Assert.False(Directory.Exists(Retired));
    }

    private static void WriteFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }

    /// <summary>A junction on Windows, which needs no privilege as a symbolic link does; a symbolic link elsewhere.</summary>
    private static void CreateDirectoryLink(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }

        var start = new ProcessStartInfo("cmd.exe") { CreateNoWindow = true };
        foreach (string argument in new[] { "/c", "mklink", "/J", link, target })
        {
            start.ArgumentList.Add(argument);
        }

        using Process mklink = Process.Start(start)!;
        mklink.WaitForExit();
        Assert.Equal(0, mklink.ExitCode);
    }
}
