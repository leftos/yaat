using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.Simulation;

namespace Yaat.Sim.Tests;

/// <summary>
/// A direct to a fix inside a filed SID keeps the rest of the route after it, while a direct to a fix of an active SID
/// still preserves the procedure.
/// </summary>
public class Yaat3201FiledProcedureDirectTests(ITestOutputHelper output)
{
    private static readonly string[] RouteAfterRebas = ["REBAS", "TAMMM", "TIPRE"];

    [Fact]
    public void DctfToFixInsideFiledSid_KeepsTheRestOfTheRoute()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClimbViaTopAltitudeTests.BuildHussh2Harness(output);
        Assert.Null(aircraft.Procedure.ActiveSidId);

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCTF REBAS");

        Assert.True(result.Success, $"DCTF REBAS refused: {result.Message}");
        Assert.Equal(RouteAfterRebas, aircraft.Targets.NavigationRoute.Select(t => t.Name));
    }

    [Fact]
    public void DctfToFixOfActiveSid_KeepsTheProcedure()
    {
        (SimulationEngine engine, AircraftState aircraft) = ClimbViaTopAltitudeTests.BuildHussh2Harness(output);
        aircraft.Procedure.ActiveSidId = "HUSSH2";

        CommandResult result = engine.SendCommand(aircraft.Callsign, "DCTF REBAS");

        Assert.True(result.Success, $"DCTF REBAS refused: {result.Message}");
        Assert.Equal("HUSSH2", aircraft.Procedure.ActiveSidId);
        Assert.Equal(RouteAfterRebas, aircraft.Targets.NavigationRoute.Select(t => t.Name));
    }
}
