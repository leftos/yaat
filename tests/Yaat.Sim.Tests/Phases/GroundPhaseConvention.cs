using System.Reflection;
using Xunit;

namespace Yaat.Sim.Tests.Phases;

/// <summary>
/// Source-level convention guard: every ground motion phase under
/// <c>src/Yaat.Sim/Phases/Ground/</c> must reference <c>IsImmobile</c> so it
/// honours active HOLDPOSITION / GIVEWAY directives. Stationary-by-definition
/// phases (HoldingShortPhase, AtParkingPhase, etc.) are whitelisted because
/// they never command motion in the first place. Non-phase helpers in the same
/// folder (GroundNavigator, PathPrimitive, etc.) are also whitelisted.
///
/// Why source-level: the check is for "someone added a new motion phase but
/// forgot the IsImmobile guard". A reflection-based check can't observe
/// whether a method body uses a property without IL inspection, and an
/// empirical per-phase tick test misses any phase not enumerated. Reading the
/// source files is the most direct expression of the contract.
/// </summary>
public sealed class GroundPhaseConvention
{
    [Fact]
    public void EveryGroundMotionPhase_ReferencesIsImmobile()
    {
        string dir = LocateGroundPhasesDir();
        Assert.False(string.IsNullOrEmpty(dir), "Could not locate src/Yaat.Sim/Phases/Ground/ relative to test output dir");

        var stationaryWhitelist = new HashSet<string>(System.StringComparer.Ordinal)
        {
            "HoldingShortPhase.cs",
            "HoldingShortPhase.AutoCross.cs",
            "HoldingInPositionPhase.cs",
            "HoldingAfterExitPhase.cs",
            "HoldingAfterPushbackPhase.cs",
            "AtParkingPhase.cs",
        };

        var nonPhaseHelpers = new HashSet<string>(System.StringComparer.Ordinal)
        {
            "ChordChainPursuit.cs",
            "FollowGap.cs",
            // A part of FollowingPhase, whose OnTick (FollowingPhase.cs) holds the guard.
            "FollowingPhase.AutoCross.cs",
            "FollowRoutePlanner.cs",
            "GroundNavigator.cs",
            "GroundStopBraking.cs",
            "LoneBendArc.cs",
            "PathPrimitive.cs",
            "PathPrimitiveBuilder.cs",
            "PullClearLeg.cs",
            "RouteCrossings.cs",
            "RunwayTailClearance.cs",
            "StationaryHolds.cs",
            "TailWalk.cs",
            "TaxiPathTraffic.cs",
            "TurnAboutFit.cs",
        };

        var violations = new List<string>();
        foreach (string file in Directory.GetFiles(dir, "*.cs"))
        {
            string name = Path.GetFileName(file);
            // Every partial-class part of GroundNavigator (GroundNavigator.*.cs) is a non-phase helper too.
            // A {Stem}.Log.cs sibling holds only a generated LoggerMessage class, never a phase.
            if (
                stationaryWhitelist.Contains(name)
                || nonPhaseHelpers.Contains(name)
                || name.StartsWith("GroundNavigator.", System.StringComparison.Ordinal)
                || name.EndsWith(".Log.cs", System.StringComparison.Ordinal)
            )
            {
                continue;
            }

            string source = File.ReadAllText(file);
            if (!source.Contains("IsImmobile", System.StringComparison.Ordinal))
            {
                violations.Add(name);
            }
        }

        Assert.True(
            violations.Count == 0,
            $"Ground motion phases missing IsImmobile guard: [{string.Join(", ", violations)}]. "
                + "Either wire `if (ctx.Aircraft.Ground.IsImmobile) {{ /* phase-specific stop */ return false; }}` "
                + "into the phase's OnTick, or add the phase to the stationary-whitelist in GroundPhaseConvention."
        );
    }

    /// <summary>
    /// Pins the <see cref="Yaat.Sim.Phases.Phase.IsIdleAwaitingCommands"/> set to exactly the
    /// stationary whitelist above plus LinedUpAndWaitingPhase. A new stationary/command-waiting
    /// phase must opt in (or be consciously excluded here); a motion phase must never carry the
    /// override — it would let untriggered queued blocks fire mid-maneuver.
    /// </summary>
    [Fact]
    public void IdleAwaitingCommands_SetMatchesStationaryWhitelist()
    {
        var expected = new HashSet<string>(System.StringComparer.Ordinal)
        {
            "AtParkingPhase",
            "HoldingAfterPushbackPhase",
            "HoldingAfterExitPhase",
            "HoldingInPositionPhase",
            "HoldingShortPhase",
            "LinedUpAndWaitingPhase",
        };

        var actual = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (Type type in typeof(Yaat.Sim.Phases.Phase).Assembly.GetTypes())
        {
            if (!type.IsAbstract && typeof(Yaat.Sim.Phases.Phase).IsAssignableFrom(type))
            {
                PropertyInfo? prop = type.GetProperty(nameof(Yaat.Sim.Phases.Phase.IsIdleAwaitingCommands));
                if (prop?.DeclaringType == type)
                {
                    actual.Add(type.Name);
                }
            }
        }

        Assert.True(
            expected.SetEquals(actual),
            $"IsIdleAwaitingCommands overrides drifted from the pinned idle set. "
                + $"Missing: [{string.Join(", ", expected.Except(actual))}]; unexpected: [{string.Join(", ", actual.Except(expected))}]."
        );
    }

    private static string LocateGroundPhasesDir()
    {
        // Walk up from the test assembly's output dir looking for the source tree.
        // Works regardless of whether `dotnet test` cwd is the test project dir or
        // the output dir.
        var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "Yaat.Sim", "Phases", "Ground");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        return string.Empty;
    }
}
