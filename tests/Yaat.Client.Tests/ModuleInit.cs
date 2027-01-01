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
// TestRunFolder marks the folder with the owning process and sweeps the ones
// ended runs left behind.
internal static class ModuleInit
{
    private const string RootName = "yaat-client-tests";

    [ModuleInitializer]
    public static void Initialize()
    {
        Environment.SetEnvironmentVariable("YAAT_APPDATA_DIR", TestRunFolder.Create(RootName));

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
}
