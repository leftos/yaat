using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests;

/// <summary>
/// The "[Executing]" line of a block that fires after its WAIT names the wait as done rather than
/// starting it — "[Executing] Wait 30 seconds done; executing Descend and maintain 11000". A block whose commands
/// carry no wait keeps its plain line.
/// </summary>
public class ExecutingLineTests
{
    public ExecutingLineTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static AircraftState MakeArrival()
    {
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition("SUNOL")!.Value;
        var sunol = new LatLon(lat, lon);
        LatLon start = GeoMath.ProjectPoint(sunol, new TrueHeading(180), 6);
        var toward = new TrueHeading(GeoMath.BearingTo(start, sunol));
        return new AircraftState
        {
            Callsign = "TST3115",
            AircraftType = "B738",
            Position = start,
            TrueHeading = toward,
            TrueTrack = toward,
            Altitude = 12_000,
            IndicatedAirspeed = 250,
            IsOnGround = false,
        };
    }

    private static CommandBlock DispatchTriggeredBlock(AircraftState ac, string command)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(command);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        CommandResult result = CommandDispatcher.DispatchCompound(
            parsed.Value!,
            ac,
            TestDispatch.Context(new SerializableRandom(42), validateDctFixes: false)
        );
        Assert.True(result.Success, $"'{command}': {result.Message}");
        return Assert.Single(ac.Queue.Blocks, b => b.Trigger is not null);
    }

    /// <summary>Ticks until the triggered block fires, then returns the single "[Executing]" notification it emitted.</summary>
    private static string FiredLine(AircraftState ac, CommandBlock block)
    {
        for (int t = 0; (t < 600) && !block.IsApplied; t++)
        {
            FlightPhysics.Update(ac, 1.0);
        }

        Assert.True(block.IsApplied, $"the triggered block never fired: {block.Description}");
        List<string> lines = [.. ac.PendingNotifications.Where(n => n.StartsWith("[Executing] ", StringComparison.Ordinal))];
        Assert.True(
            lines.Count == 1,
            $"expected one line: block '{block.Description}' / '{block.NaturalDescription}'; "
                + $"notifications [{string.Join(" | ", ac.PendingNotifications)}]; warnings [{string.Join(" | ", ac.PendingWarnings)}]"
        );
        return lines[0];
    }

    [Fact]
    public void WaitSeconds_FiringBlock_ReportsWaitDone()
    {
        AircraftState ac = MakeArrival();
        CommandBlock block = DispatchTriggeredBlock(ac, "DCT SUNOL; AT SUNOL WAIT 30 DM 110");

        Assert.Equal("[Executing] Wait 30 seconds done; executing Descend and maintain 11000", FiredLine(ac, block));
    }

    [Fact]
    public void WaitDistance_FiringBlock_ReportsWaitDone()
    {
        AircraftState ac = MakeArrival();
        CommandBlock block = DispatchTriggeredBlock(ac, "DCT SUNOL; AT SUNOL WAITD 5 DM 110");

        Assert.Equal("[Executing] Wait 5 nm done; executing Descend and maintain 11000", FiredLine(ac, block));
    }

    [Fact]
    public void TwoWaits_FiringBlock_ReportsEachWaitDone()
    {
        AircraftState ac = MakeArrival();
        CommandBlock block = DispatchTriggeredBlock(ac, "DCT SUNOL; AT SUNOL WAIT 5 WAIT 10 DM 110");

        Assert.Equal("[Executing] Wait 5 seconds done, Wait 10 seconds done; executing Descend and maintain 11000", FiredLine(ac, block));
    }

    [Fact]
    public void BlockWithoutWait_KeepsItsLine()
    {
        AircraftState ac = MakeArrival();
        CommandBlock block = DispatchTriggeredBlock(ac, "DCT SUNOL; AT SUNOL DM 110");

        Assert.Equal("[Executing] Descend and maintain 11000", FiredLine(ac, block));
    }

    // A say verb returns an empty handler message, so the joined description ends in a dangling ", "
    // ("Wait 30 seconds, Descend and maintain 11000, "); it must not survive into the line.
    [Fact]
    public void SayVerbAfterPayload_DropsItsEmptyMessage()
    {
        AircraftState ac = MakeArrival();
        CommandBlock block = DispatchTriggeredBlock(ac, "DCT SUNOL; AT SUNOL WAIT 30 DM 110, SSPD");

        Assert.Equal("[Executing] Wait 30 seconds done; executing Descend and maintain 11000", FiredLine(ac, block));
    }

    [Fact]
    public void WaitOnly_ReportsTheWaitDoneAndNothingElse()
    {
        AircraftState ac = MakeArrival();
        CommandBlock block = DispatchTriggeredBlock(ac, "DCT SUNOL; AT SUNOL WAIT 30");

        Assert.Equal("[Executing] Wait 30 seconds done", FiredLine(ac, block));
    }
}
