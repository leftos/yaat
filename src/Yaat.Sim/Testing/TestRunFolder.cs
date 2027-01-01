using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace Yaat.Sim.Testing;

/// <summary>
/// The temp folder one test process keeps its app data in, and the sweep that reaps the folders of ended processes. A
/// <c>.yaat-pid</c> marker in each folder names the process that owns it. A run leaves its folder behind for the next
/// run's sweep, because xUnit's exit watchdog fails a run whose process outlives Main by 11 s.
/// </summary>
public static class TestRunFolder
{
    private const string PidMarker = ".yaat-pid";

    // A run creates its folder before it writes the marker, and other test processes sweep concurrently, so a folder with
    // no usable marker is reaped only once nothing has written it for this long.
    private static readonly TimeSpan MarkerlessGraceAge = TimeSpan.FromHours(1);

    /// <summary>
    /// Sweeps <paramref name="rootName"/> under the temp folder, then creates and marks a new folder there for this process.
    /// </summary>
    /// <returns>The new folder's full path.</returns>
    public static string Create(string rootName)
    {
        string rootDir = Path.Combine(Path.GetTempPath(), rootName);
        SweepStaleDirs(rootDir);

        string runDir = Path.Combine(rootDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runDir);
        File.WriteAllText(Path.Combine(runDir, PidMarker), Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        return runDir;
    }

    /// <summary>Deletes each folder in <paramref name="rootDir"/> that no process can still be using.</summary>
    public static void SweepStaleDirs(string rootDir)
    {
        if (!Directory.Exists(rootDir))
        {
            return;
        }

        try
        {
            foreach (string subdir in Directory.EnumerateDirectories(rootDir))
            {
                if (!IsProvablyStale(subdir))
                {
                    continue;
                }
                TryDeleteDir(subdir);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// True when nothing can still be using <paramref name="dir"/>: its marker names a process that has exited, or it has
    /// no usable marker and nothing has written the folder for <see cref="MarkerlessGraceAge"/>.
    /// </summary>
    private static bool IsProvablyStale(string dir)
    {
        string pidFile = Path.Combine(dir, PidMarker);
        try
        {
            string pidText = File.ReadAllText(pidFile).Trim();
            if (int.TryParse(pidText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid))
            {
                return !IsProcessAlive(pid);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir)) > MarkerlessGraceAge;
    }

    private static bool IsProcessAlive(int pid)
    {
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
