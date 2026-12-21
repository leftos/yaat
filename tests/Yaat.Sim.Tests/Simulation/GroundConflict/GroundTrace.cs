using System.Globalization;
using System.Text;
using Xunit;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundConflict;

/// <summary>
/// What the ground conflict detector leaves on each watched aircraft, second by second: its phase, its speed limit rounded to
/// 0.01 kt ("-" for none), the aircraft it is shown yielding to ("-" for none) and the warnings the engine emitted for it that
/// second. Per aircraft it also keeps the most restrictive limit seen, the yield target it carried the first second it had
/// that limit, and every warning, as one outcome line: <c>limit=… yield=… warn=[…]</c>.
/// </summary>
internal sealed class GroundTrace
{
    private readonly SimulationEngine _engine;
    private readonly string[] _callsigns;
    private readonly List<(string From, string Text)> _pending = [];
    private readonly Dictionary<string, Least> _least = new(StringComparer.Ordinal);
    private readonly StringBuilder _text = new();
    private int _second;

    internal GroundTrace(SimulationEngine engine, params string[] callsigns)
    {
        _engine = engine;
        _callsigns = callsigns;
        foreach (string callsign in callsigns)
        {
            _least[callsign] = new Least();
        }

        engine.WarningEmitted += (from, text) =>
        {
            if (Array.IndexOf(_callsigns, from) >= 0)
            {
                _pending.Add((from, text));
            }
        };
    }

    /// <summary>Every line recorded so far, one per watched aircraft per second, LF-terminated.</summary>
    internal string Text => _text.ToString();

    /// <summary>Records the watched aircraft as they stand after the second just run.</summary>
    internal void Record()
    {
        _second++;
        foreach (string callsign in _callsigns)
        {
            string[] warnings = [.. _pending.Where(p => string.Equals(p.From, callsign, StringComparison.Ordinal)).Select(p => p.Text)];
            AircraftState? aircraft = _engine.FindAircraft(callsign);
            _least[callsign].Observe(aircraft, warnings);
            _text.Append(CultureInfo.InvariantCulture, $"t={_second} {Describe(callsign, aircraft, warnings)}\n");
        }

        _pending.Clear();
    }

    /// <summary>
    /// Ticks the engine a second at a time, recording each, until <paramref name="done"/> holds or <paramref name="seconds"/> have
    /// run: true when it held.
    /// </summary>
    internal bool Tick(int seconds, Func<bool>? done)
    {
        for (int i = 0; i < seconds; i++)
        {
            _engine.TickOneSecond();
            Record();
            if ((done is not null) && done())
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The watched aircraft's outcome over everything recorded: its least limit, who it yielded to then, its warnings.</summary>
    internal string LeastOf(string callsign) => _least[callsign].ToString();

    /// <summary>The outcome one detector pass left on <paramref name="aircraft"/>, its warnings read from its pending list.</summary>
    internal static string OutcomeOf(AircraftState aircraft) =>
        $"limit={Kts(aircraft.Ground.SpeedLimit)} yield={aircraft.Ground.AutoYieldTarget ?? "-"} "
        + $"warn=[{string.Join(" | ", aircraft.PendingWarnings)}]";

    /// <summary>A limit rounded to 0.01 kt, with no negative zero, or "-" for none.</summary>
    internal static string Kts(double? kts)
    {
        if (kts is not { } value)
        {
            return "-";
        }

        double rounded = Math.Round(value, 2);
        return (rounded == 0.0 ? 0.0 : rounded).ToString("F2", CultureInfo.InvariantCulture);
    }

    private static string Describe(string callsign, AircraftState? aircraft, string[] warnings)
    {
        if (aircraft is null)
        {
            return $"{callsign} gone";
        }

        string line =
            $"{callsign} {aircraft.Phases?.CurrentPhase?.Name ?? "no phase"} limit={Kts(aircraft.Ground.SpeedLimit)} "
            + $"yield={aircraft.Ground.AutoYieldTarget ?? "-"}";
        return warnings.Length == 0 ? line : $"{line} warn=[{string.Join(" | ", warnings)}]";
    }

    /// <summary>The most restrictive limit one aircraft has had, who it yielded to the first second it had it, and its warnings.</summary>
    private sealed class Least
    {
        private readonly List<string> _warnings = [];
        private double? _limit;
        private string? _yield;

        internal void Observe(AircraftState? aircraft, string[] warnings)
        {
            _warnings.AddRange(warnings);
            if (aircraft?.Ground.SpeedLimit is not { } kts)
            {
                return;
            }

            double rounded = Math.Round(kts, 2);
            if ((_limit is null) || (rounded < _limit))
            {
                _limit = rounded;
                _yield = aircraft.Ground.AutoYieldTarget;
            }
        }

        public override string ToString() => $"limit={Kts(_limit)} yield={_yield ?? "-"} warn=[{string.Join(" | ", _warnings)}]";
    }
}

/// <summary>
/// Compares a ground trace with its committed golden under <c>TestData/GroundTraces/</c>, read from the test output folder.
/// With <see cref="RegenerateVariable"/> set to 1 it rewrites the golden in the source tree instead of comparing (on a routed
/// gate run, pass <c>--env YAAT_GROUND_GOLDEN_REGENERATE=1</c>; the rewritten files are synced back).
/// </summary>
internal static class GroundTraceGolden
{
    internal const string RegenerateVariable = "YAAT_GROUND_GOLDEN_REGENERATE";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    internal static void AssertMatches(string name, string actual, ITestOutputHelper output)
    {
        if (Environment.GetEnvironmentVariable(RegenerateVariable) == "1")
        {
            string sourcePath = Path.Combine(SourceTestProjectDirectory(), "TestData", "GroundTraces", name + ".txt");
            Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
            File.WriteAllText(sourcePath, actual, Utf8NoBom);
            output.WriteLine($"re-recorded the ground trace golden at {sourcePath}");
            return;
        }

        string path = Path.Combine(AppContext.BaseDirectory, "TestData", "GroundTraces", name + ".txt");
        Assert.True(File.Exists(path), $"{name}: no golden at {path}; rerun with {RegenerateVariable}=1");
        string expected = File.ReadAllText(path).ReplaceLineEndings("\n");
        Assert.True(
            string.Equals(expected, actual, StringComparison.Ordinal),
            $"{name}: {FirstDifference(expected, actual)}\nOnce the change is intended, rerun with {RegenerateVariable}=1."
        );
    }

    private static string FirstDifference(string expected, string actual)
    {
        string[] was = expected.Split('\n');
        string[] now = actual.Split('\n');
        for (int i = 0; i < Math.Max(was.Length, now.Length); i++)
        {
            string? before = i < was.Length ? was[i] : null;
            string? after = i < now.Length ? now[i] : null;
            if (!string.Equals(before, after, StringComparison.Ordinal))
            {
                return $"line {i + 1} differs\n- {before ?? "(end)"}\n+ {after ?? "(end)"}";
            }
        }

        return "no line differs";
    }

    private static string SourceTestProjectDirectory()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Yaat.Sim.Tests.csproj")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException($"no Yaat.Sim.Tests.csproj above {AppContext.BaseDirectory}");
    }
}
