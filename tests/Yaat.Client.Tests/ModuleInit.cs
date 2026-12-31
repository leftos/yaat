using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests;

// Runs when the test assembly loads, before any YAAT static that reads
// YaatPaths.AppDataRoot. Redirects every path YAAT derives from
// %LOCALAPPDATA%/yaat to a unique temp folder so tests never touch the
// developer's real prefs, logs, or vNAS cache. SpeechSampleStoreTests builds a
// UserPreferences and calls SetSpeechSampleSettings, which persists to disk;
// without this redirect that write lands on the real shared preferences.json
// and races other processes on the fixed .tmp scratch name (IOException in Save).
//
// Cleanup: a .yaat-pid file inside each dir records the owning process. The
// sweep at startup deletes any sibling dir whose owning process has exited;
// concurrent test runs are safe because their PIDs are still live. A run leaves
// its dir behind and the next run's startup sweep reaps it, because xUnit's exit
// watchdog fails a run whose process outlives Main by 11 s.
internal static class ModuleInit
{
    private const string RootName = "yaat-client-tests";
    private const string PidMarker = ".yaat-pid";

    [ModuleInitializer]
    public static void Initialize()
    {
        SweepStaleDirs();

        string testDir = Path.Combine(Path.GetTempPath(), RootName, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDir);
        File.WriteAllText(Path.Combine(testDir, PidMarker), Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        Environment.SetEnvironmentVariable("YAAT_APPDATA_DIR", testDir);

        // This project's output links the aircraft tables and the ground layouts but not the committed NavData and
        // CIFP, so point TestVnasData at the checkout's pins; a missing one fails here, naming the committed path,
        // rather than as a null database in the first navdata-dependent test.
        TestVnasData.PinCommittedData(Path.Combine(FindYaatCheckout(), "tests", "Yaat.Sim.Tests", "TestData"));
    }

    /// <summary>The yaat checkout above this assembly's output, the first folder holding <c>yaat.slnx</c>.</summary>
    /// <exception cref="InvalidOperationException">No folder above the output holds a yaat checkout.</exception>
    internal static string FindYaatCheckout()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "yaat.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException($"Cannot find the yaat checkout: no yaat.slnx is above {AppContext.BaseDirectory}.");
    }

    private static void SweepStaleDirs()
    {
        string rootDir = Path.Combine(Path.GetTempPath(), RootName);
        if (!Directory.Exists(rootDir))
        {
            return;
        }

        try
        {
            foreach (string subdir in Directory.EnumerateDirectories(rootDir))
            {
                if (IsOwnedByLiveProcess(subdir))
                {
                    continue;
                }
                TryDeleteDir(subdir);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static bool IsOwnedByLiveProcess(string dir)
    {
        string pidFile = Path.Combine(dir, PidMarker);
        if (!File.Exists(pidFile))
        {
            return false;
        }

        try
        {
            string pidText = File.ReadAllText(pidFile).Trim();
            if (!int.TryParse(pidText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid))
            {
                return false;
            }

            try
            {
                using var process = Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            catch (Win32Exception)
            {
                // Windows refuses to open another account's or an elevated process, and one it refuses to open is running.
                return true;
            }
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TryDeleteDir(string path)
    {
        // Best-effort delete: a dir that cannot go now is tried again by a later sweep.
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
