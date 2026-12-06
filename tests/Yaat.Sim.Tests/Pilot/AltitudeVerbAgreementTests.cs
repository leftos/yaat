using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// The climb-or-descend verb of a CM/DM (and of an EXP with an altitude) follows the aircraft's actual altitude, in the RSP and in
/// the readback alike: a CM below the present altitude is "descend and maintain", a DM above it "climb and maintain".
/// </summary>
public class AltitudeVerbAgreementTests
{
    private static AircraftState Aircraft(double altitude) =>
        new()
        {
            Callsign = "N98W",
            AircraftType = "B738",
            Altitude = altitude,
            Position = new LatLon(37.72, -122.22),
        };

    private static (string Rsp, string Terminal) BothTexts(ParsedCommand command, double altitude)
    {
        AircraftState aircraft = Aircraft(altitude);
        CommandResult result = CommandDispatcher.Dispatch(command, aircraft, TestDispatch.Context(Random.Shared));
        Assert.True(result.Success, result.Message);
        string terminal = PilotResponder
            .BuildReadback(new CompoundCommand([new ParsedBlock(null, [command])]), aircraft, ActiveRunways.Empty)!
            .Terminal;
        return (result.Message!, terminal);
    }

    [Theory]
    [InlineData("CM", 3000, 5000, "descend and maintain 3000")]
    [InlineData("DM", 5000, 3000, "climb and maintain 5000")]
    [InlineData("CM", 5000, 3000, "climb and maintain 5000")]
    [InlineData("DM", 3000, 5000, "descend and maintain 3000")]
    public void MaintainVerb_FollowsActualAltitude(string verb, int target, double present, string expected)
    {
        ParsedCommand command = verb == "CM" ? new ClimbMaintainCommand(target) : new DescendMaintainCommand(target);

        (string rsp, string terminal) = BothTexts(command, present);

        Assert.StartsWith(expected, rsp, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(expected, terminal);
    }

    [Theory]
    [InlineData("CM")]
    [InlineData("DM")]
    public void MaintainVerb_AtEqualAltitude_SameWordInBoth(string verb)
    {
        ParsedCommand command = verb == "CM" ? new ClimbMaintainCommand(5000) : new DescendMaintainCommand(5000);

        (string rsp, string terminal) = BothTexts(command, 5000);

        Assert.Equal(rsp.Split(' ')[0].ToLowerInvariant(), terminal.Split(' ')[0]);
    }

    /// <summary>A conditioned block fires at an altitude unknown now, so it keeps the verb the controller typed.</summary>
    [Fact]
    public void ConditionedBlock_KeepsTypedVerb()
    {
        (double Lat, double Lon)? sunol = NavigationDatabase.Instance.GetFixPosition("SUNOL");
        Assert.NotNull(sunol);
        var compound = new CompoundCommand([
            new ParsedBlock(new AtFixCondition("SUNOL", sunol.Value.Lat, sunol.Value.Lon), [new ClimbMaintainCommand(3000)]),
        ]);

        string terminal = PilotResponder.BuildReadback(compound, Aircraft(5000), ActiveRunways.Empty)!.Terminal;

        Assert.Contains("climb and maintain 3000", terminal);
    }

    /// <summary>A later block fires after the first, at an altitude unknown now, so it keeps the verb the controller typed.</summary>
    [Fact]
    public void LaterBlock_KeepsTypedVerb()
    {
        var compound = new CompoundCommand([
            new ParsedBlock(null, [new FlyHeadingCommand(new MagneticHeading(270))]),
            new ParsedBlock(null, [new ClimbMaintainCommand(3000)]),
        ]);

        string terminal = PilotResponder.BuildReadback(compound, Aircraft(5000), ActiveRunways.Empty)!.Terminal;

        Assert.Contains("then climb and maintain 3000", terminal);
    }

    [Theory]
    [InlineData(3000, 5000, "descend and maintain 3000, expedite descent")]
    [InlineData(5000, 3000, "climb and maintain 5000, expedite climb")]
    public void ExpediteToAltitude_VerbFollowsActualAltitude(int target, double present, string expected)
    {
        (string rsp, string terminal) = BothTexts(new ExpediteCommand(target), present);

        Assert.Equal(expected, rsp, ignoreCase: true);
        Assert.StartsWith(expected, terminal);
    }
}
