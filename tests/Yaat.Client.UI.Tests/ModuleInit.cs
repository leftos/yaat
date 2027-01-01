using System.Reflection;
using System.Runtime.CompilerServices;
using Yaat.Client.Logging;
using Yaat.Sim;
using Yaat.Sim.Testing;

namespace Yaat.Client.UI.Tests;

// Runs when the test assembly loads, before xUnit reflects TestAppBuilder and
// before any YAAT static that reads YaatPaths.AppDataRoot. Redirects every
// path YAAT derives from %LOCALAPPDATA%/yaat to a unique temp folder so tests
// never touch the developer's real prefs, logs, or vNAS cache.
//
// TestRunFolder marks the folder with the owning process and sweeps the ones
// ended runs left behind.
internal static partial class ModuleInit
{
    private const string RootName = "yaat-ui-tests";

    [ModuleInitializer]
    public static void Initialize()
    {
        // The menu goldens' magnetic bearings were rendered on this day; display readouts otherwise follow the UTC day
        // the process starts, so the goldens would drift at every UTC midnight the suite crosses. Pinned first, before
        // any test reads a display readout.
        MagneticDeclination.PinEvaluationDate(new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc));

        Environment.SetEnvironmentVariable("YAAT_APPDATA_DIR", TestRunFolder.Create(RootName));

        // The menu goldens load the committed CIFP through TestVnasData; pinning both resolves keeps them on the
        // committed cycle instead of whatever the FAA publishes, or the developer's cache holds, on the day of the run.
        ResolveCommittedNavData();

        // Logging is set up once, before any test or YAAT static runs, so every logger a class creates on first use (the
        // automation dispatcher's among them) writes to the per-run log and feeds AppLog.RecentErrors, whatever the order.
        AppLog.Initialize("yaat-ui-tests.log");

        // A view model a test builds reads that committed navdata and sends nothing to vNAS or the update feed. Only this
        // project implements the hook; an assembly that links this file alone builds no MainViewModel.
        InstallStartupLoads();
    }

    /// <summary>
    /// Installs the startup loads the view models a test builds run; implemented in <c>ModuleInit.StartupLoads.cs</c>,
    /// which only Yaat.Client.UI.Tests compiles, so the call compiles away in the assemblies that link this file.
    /// </summary>
    static partial void InstallStartupLoads();

    /// <summary>
    /// Resolves NavData and CIFP against the pins committed in <c>tests/Yaat.Sim.Tests/TestData</c> of this checkout before
    /// any test runs; every assembly that links this file reads them there, offline. Both resolvers keep their first answer
    /// for the whole process, so without this a <c>MainViewModel</c>'s background navdata load, which finds no cache in the
    /// per-process app-data folder and may not download, could store a null that the menu goldens'
    /// <see cref="TestVnasData"/> would then read.
    /// </summary>
    private static void ResolveCommittedNavData() =>
        TestVnasData.PinCommittedData(Path.Combine(FindRepoRoot(), "tests", "Yaat.Sim.Tests", "TestData"));

    /// <summary>
    /// The yaat checkout this test assembly reads from, the first that holds yaat.slnx of: the <c>YaatRoot</c> assembly metadata
    /// (set by a test project built outside yaat; a build on another machine bakes that machine's path); the nearest folder
    /// above the output holding yaat.slnx; the yaat checkout beside, or at <c>extern/yaat</c> inside, the nearest folder above
    /// the output holding yaat-server.slnx.
    /// </summary>
    /// <exception cref="InvalidOperationException">None of those places holds a yaat checkout.</exception>
    internal static string FindRepoRoot()
    {
        string? metadataRoot = typeof(ModuleInit)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(attribute => attribute.Key == "YaatRoot")
            ?.Value;
        if (!string.IsNullOrEmpty(metadataRoot) && IsYaatCheckout(metadataRoot))
        {
            return metadataRoot;
        }

        return FindYaatAboveOutput()
            ?? throw new InvalidOperationException(
                $"Cannot find the yaat checkout: YaatRoot metadata '{metadataRoot ?? "none"}' has no yaat.slnx, and no yaat.slnx or "
                    + $"yaat-server.slnx (with ../yaat or extern/yaat) is above {AppContext.BaseDirectory}."
            );
    }

    private static string? FindYaatAboveOutput()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (IsYaatCheckout(dir.FullName))
            {
                return dir.FullName;
            }

            if (File.Exists(Path.Combine(dir.FullName, "yaat-server.slnx")))
            {
                string[] candidates = [Path.GetFullPath(Path.Combine(dir.FullName, "..", "yaat")), Path.Combine(dir.FullName, "extern", "yaat")];
                return candidates.FirstOrDefault(IsYaatCheckout);
            }
        }

        return null;
    }

    private static bool IsYaatCheckout(string dir) => File.Exists(Path.Combine(dir, "yaat.slnx"));
}
