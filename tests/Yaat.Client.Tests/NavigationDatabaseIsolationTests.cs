using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim;
using Yaat.Sim.Data;

namespace Yaat.Client.Tests;

/// <summary>
/// The process-wide <see cref="NavigationDatabase"/> is the real one for the whole run, so a test that installed a synthetic one
/// there would change what every later class reads, in whatever order the suite runs the classes. A test that needs another
/// database installs it with <see cref="NavigationDatabase.ScopedOverride"/> and disposes the scope.
/// </summary>
public class NavigationDatabaseIsolationTests
{
    private static readonly LatLon KoakPosition = new(37.7213, -122.2207);

    /// <summary>
    /// Builds each class whose constructor installs a synthetic database, then makes the airport lookup the airport editor's
    /// helipad writes depend on.
    /// </summary>
    [Fact]
    public void HelipadWrite_AfterAnotherClassRan_StillWrites()
    {
        Run(() => new AdctParserTests());
        Run(() => new AddCommandSuggesterFrdTests());
        Run(() => new ArgumentSuggesterAirTaxiTests());
        Run(() => new ArgumentSuggesterTaxiwayTests());
        Run(() => new CommandInputSuggestionTests());
        Run(() => new CtoClientParserTests());
        Run(() => new FixSuggesterTests());

        Assert.Equal("OAK", AirportEditorAirportId.Infer(null, "oak.geojson", KoakPosition));
    }

    /// <summary>
    /// No source file in this test project installs a process-wide navigation database. Each needle is built with <c>nameof</c>,
    /// so this guard's own source never matches it.
    /// </summary>
    [Fact]
    public void NoTestInstallsAProcessWideNavigationDatabase()
    {
        string[] needles =
        [
            $"{nameof(NavigationDatabase)}.{nameof(NavigationDatabase.SetInstance)}(",
            $"{nameof(NavigationDatabase)}.{nameof(NavigationDatabase.Initialize)}(",
        ];
        string projectDir = Path.Combine(ModuleInit.FindYaatCheckout(), "tests", "Yaat.Client.Tests");

        List<string> offenders = [];
        foreach (string path in Directory.EnumerateFiles(projectDir, "*.cs", SearchOption.AllDirectories))
        {
            string relativePath = Path.GetRelativePath(projectDir, path);
            if (!IsBuildOutput(relativePath))
            {
                offenders.AddRange(Offences(relativePath, File.ReadAllLines(path), needles));
            }
        }

        Assert.Empty(offenders);
    }

    private static void Run(Func<object> construct) => (construct() as IDisposable)?.Dispose();

    private static IEnumerable<string> Offences(string relativePath, string[] lines, string[] needles) =>
        lines
            .Select((text, index) => (Text: text, Number: index + 1))
            .Where(line => needles.Any(needle => line.Text.Contains(needle, StringComparison.Ordinal)))
            .Select(line => $"{relativePath}:{line.Number}: {line.Text.Trim()}");

    private static bool IsBuildOutput(string relativePath)
    {
        string first = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return first.Equals("bin", StringComparison.OrdinalIgnoreCase) || first.Equals("obj", StringComparison.OrdinalIgnoreCase);
    }
}
