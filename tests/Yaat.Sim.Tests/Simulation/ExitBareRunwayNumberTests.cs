using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-4162 (YAAT-4142 P3): a bare number on <c>EXIT</c> ("EXIT 4", "EXIT 30") is a runway when it names a runway crossing
/// the landing runway ahead and no taxiway of that name exists at the airport; otherwise a taxiway. A suffix-less number both
/// ends of a parallel carry ("EXIT 1" with 1L and 1R crossing ahead) is refused: "Unable, say runway: 1L or 1R" /
/// "say again, runway one left or one right?".
/// </summary>
public class ExitBareRunwayNumberTests(ITestOutputHelper output)
{
    private const string GateF14 = "/V/ GATE F14, 28R";

    /// <summary>
    /// MSP 17 landing: "EXIT 4" rewrites to the designator "04" and turns off onto runway 4 exactly as "EXIT 04" does.
    /// </summary>
    [Fact]
    public void Exit4_AtMsp17_TurnsOnto04AsExit04Does()
    {
        if (Spawn("MSP", "17", "B738", remarks: null) is not { } bare || Spawn("MSP", "17", "B738", remarks: null) is not { } padded)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(bare.Engine, bare.Aircraft);
        Issue1467ExitOntoRunwayTests.TickUntilRolling(padded.Engine, padded.Aircraft);

        CommandResult bareResult = bare.Engine.SendCommand("UAL1", "EXIT 4");
        CommandResult paddedResult = padded.Engine.SendCommand("UAL1", "EXIT 04");
        output.WriteLine(
            $"EXIT 4: {bareResult.Success} '{bareResult.Message}' '{bareResult.PilotReadback?.Speech.Terminal}'; EXIT 04: {paddedResult.Success} '{paddedResult.Message}'"
        );
        Assert.True(bareResult.Success, bareResult.Message);
        Assert.True(paddedResult.Success, paddedResult.Message);
        Assert.Equal("04", bare.Aircraft.Phases?.RequestedExit?.Taxiway);
        Assert.Equal("04", padded.Aircraft.Phases?.RequestedExit?.Taxiway);
        Assert.Equal(paddedResult.PilotReadback?.Speech.Terminal, bareResult.PilotReadback?.Speech.Terminal);
        Assert.Contains("on runway 4", bareResult.PilotReadback?.Speech.Terminal, StringComparison.Ordinal);

        (LatLon bareRest, LatLon paddedRest) = (TickToRest(bare), TickToRest(padded));
        double driftFt = GeoMath.DistanceNm(bareRest, paddedRest) * GeoMath.FeetPerNm;
        output.WriteLine(
            $"rest: EXIT 4 ({bareRest.Lat:F6},{bareRest.Lon:F6}) EXIT 04 ({paddedRest.Lat:F6},{paddedRest.Lon:F6}) drift={driftFt:F2}ft"
        );
        Assert.True(driftFt < 1.0, $"EXIT 4 turned off {driftFt:F1} ft from where EXIT 04 does");
        Assert.NotEqual(RunwayUseKind.OnSurface, KindOn(bare.Aircraft, Nav("MSP", "17"), Layout("MSP")));
        Assert.True(OverlapsPavement(bare.Aircraft, Nav("MSP", "04"), Layout("MSP")), "EXIT 4 did not turn onto runway 4");
    }

    /// <summary>MSP 17 landing: "EXIT 22" rewrites to runway 22 and takes that runway off 17.</summary>
    [Fact]
    public void Exit22_AtMsp17_TurnsOntoRunway22()
    {
        if (Spawn("MSP", "17", "B738", remarks: null) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        CommandResult result = spawned.Engine.SendCommand("UAL1", "EXIT 22");
        output.WriteLine($"EXIT 22: {result.Success} '{result.Message}' '{result.PilotReadback?.Speech.Terminal}'");
        Assert.True(result.Success, result.Message);
        Assert.Equal("22", spawned.Aircraft.Phases?.RequestedExit?.Taxiway);
        Assert.Contains("on runway 22", result.PilotReadback?.Speech.Terminal, StringComparison.Ordinal);

        TickToRest(spawned);
        Assert.True(OverlapsPavement(spawned.Aircraft, Nav("MSP", "22"), Layout("MSP")), "EXIT 22 did not turn onto runway 22");
        Assert.NotEqual(RunwayUseKind.OnSurface, KindOn(spawned.Aircraft, Nav("MSP", "17"), Layout("MSP")));
    }

    /// <summary>
    /// SFO 28R rolling with 1L and 1R both crossing ahead: suffix-less "EXIT 1" is refused with the owner's words, and the
    /// earlier requested exit is left as it was.
    /// </summary>
    [Fact]
    public void Exit1_WithBoth1LAnd1RCrossingAhead_IsRefusedWithSayRunway()
    {
        if (Spawn("SFO", "28R", "B738", GateF14) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        CommandResult earlier = spawned.Engine.SendCommand("UAL1", "EXIT 1L");
        Assert.True(earlier.Success, earlier.Message);
        ExitPreference? before = spawned.Aircraft.Phases?.RequestedExit;
        Assert.Equal("1L", before?.Taxiway);

        CommandResult result = spawned.Engine.SendCommand("UAL1", "EXIT 1");
        output.WriteLine($"EXIT 1: {result.Success} '{result.Message}' / '{result.PilotUnable?.Terminal}' / '{result.PilotUnable?.Tts}'");
        Assert.False(result.Success, "suffix-less EXIT 1 was accepted");
        Assert.Equal("Unable, say runway: 1L or 1R", result.Message);
        Assert.NotNull(result.PilotUnable);
        Assert.Equal("Unable, say runway: 1L or 1R", result.PilotUnable.Terminal);
        Assert.Equal("say again, runway one left or one right?", result.PilotUnable.Tts);
        Assert.Same(before, spawned.Aircraft.Phases?.RequestedExit);
        Assert.Equal("1L", spawned.Aircraft.Phases?.RequestedExit?.Taxiway);
    }

    /// <summary>
    /// PHX has a taxiway named 8 and a runway 8/26: the bare number "8" is a taxiway there, so "EXIT 8" is never read as the
    /// runway.
    /// </summary>
    [Fact]
    public void BareNumberThatIsAlsoATaxiwayName_StaysATaxiway()
    {
        AirportGroundLayout layout = Layout("PHX");
        Assert.False(layout.TryGetExitRunwayCenterline("8", "25L", out _));

        if (Spawn("PHX", "25L", "B738", remarks: null) is not { } spawned)
        {
            return;
        }

        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        CommandResult result = spawned.Engine.SendCommand("UAL1", "EXIT 8");
        output.WriteLine($"EXIT 8 at PHX 25L: {result.Success} '{result.Message}' '{result.PilotReadback?.Speech.Terminal}'");
        if (result.Success)
        {
            Assert.Equal("8", spawned.Aircraft.Phases?.RequestedExit?.Taxiway);
            Assert.DoesNotContain("runway 8", result.PilotReadback?.Speech.Terminal ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("runway eight", result.PilotReadback?.Speech.Tts ?? "", StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            Assert.DoesNotContain("does not cross", result.Message ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.Contains("8", result.Message ?? "", StringComparison.Ordinal);
        }
    }

    private ShortFinalArrival.Spawned? Spawn(string airport, string runway, string type, string? remarks)
    {
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        if (ShortFinalArrival.SpawnClearedToLand(airport, runway, type, "UAL1", 2.0) is not { } spawned)
        {
            return null;
        }

        if (remarks is not null)
        {
            spawned.Aircraft.FlightPlan.ReplaceRemarks(remarks);
        }

        Assert.NotNull(spawned.Engine.Scenario);
        spawned.Engine.Scenario.AutoPullUpToParallel = false;
        return spawned;
    }

    private LatLon TickToRest(ShortFinalArrival.Spawned spawned)
    {
        for (int t = 1; t <= 500; t++)
        {
            spawned.Engine.TickOneSecond();
            if (spawned.Aircraft.Phases?.CurrentPhase is HoldingAfterExitPhase or HoldingShortPhase && (spawned.Aircraft.GroundSpeed < 0.5))
            {
                output.WriteLine(
                    $"rest t+{t}: phase={spawned.Aircraft.Phases?.CurrentPhase?.Name} pos=({spawned.Aircraft.Position.Lat:F6},{spawned.Aircraft.Position.Lon:F6})"
                );
                return spawned.Aircraft.Position;
            }
        }

        Assert.Fail($"UAL1 never came to rest; phase {spawned.Aircraft.Phases?.CurrentPhase?.Name}");
        return spawned.Aircraft.Position;
    }

    private static AirportGroundLayout Layout(string airport) => Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout(airport));

    private static RunwayInfo Nav(string airport, string runway) => Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway(airport, runway));

    private static RunwayUseKind? KindOn(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout layout) =>
        RunwayOccupancy.Classify(aircraft, runway, layout)?.Kind;

    private static bool OverlapsPavement(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout layout) =>
        RunwayOccupancy.AnyPartOverStrictPavement(
            AircraftBody.Of(aircraft.AircraftType),
            AircraftBody.AllParts,
            (aircraft.Position, aircraft.TrueHeading.Degrees),
            runway
        );
}
