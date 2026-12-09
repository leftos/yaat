using Xunit;
using Yaat.Sim.Commands;

namespace Yaat.Sim.Tests;

/// <summary>
/// The turn the clients preview onto an assigned heading (YAAT-2431): <see cref="HeadingTurnPreview.TurnSide"/> is the side
/// the sim turns, by the commanded direction (TL/TR, the long way when so commanded) or the short way, and the sim's own
/// pick for exactly 180; <see cref="HeadingTurnPreview.TurnRateDegPerSec"/> is the category's turn rate. A B738 (jet) at
/// 10,000 ft east of Oakland, commanded through the real parser and dispatcher.
/// </summary>
public class HeadingTurnPreviewTests
{
    private static readonly LatLon Start = new(37.721, -122.221);

    public HeadingTurnPreviewTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void TurnLeft090_From360_TurnsLeftTheLongWay()
    {
        AircraftState ac = Aircraft("B738", magneticHeading: 360);

        Apply(ac, "TL 090");

        Assert.Equal(-1, HeadingTurnPreview.TurnSide(ac));
    }

    [Fact]
    public void TurnRight270_From360_TurnsRightTheLongWay()
    {
        AircraftState ac = Aircraft("B738", magneticHeading: 360);

        Apply(ac, "TR 270");

        Assert.Equal(1, HeadingTurnPreview.TurnSide(ac));
    }

    [Fact]
    public void FlyHeading090_From360_TurnsRightTheShortWay()
    {
        AircraftState ac = Aircraft("B738", magneticHeading: 360);

        Apply(ac, "FH 090");

        Assert.Equal(1, HeadingTurnPreview.TurnSide(ac));
    }

    [Fact]
    public void FlyHeading180_From360_IsTheSideTheSimTurns()
    {
        AircraftState ac = Aircraft("B738", magneticHeading: 360);
        Apply(ac, "FH 180");
        int? side = HeadingTurnPreview.TurnSide(ac);
        double before = ac.TrueHeading.Degrees;

        FlightPhysics.Update(ac, 0.25, aircraftLookup: null, weather: null, simTimeSeconds: 0, PhysicsTickOptions.Default);

        double moved = GeoMath.SignedBearingDifference(before, ac.TrueHeading.Degrees);
        Assert.NotEqual(0, moved);
        Assert.Equal(Math.Sign(moved), side);
    }

    [Fact]
    public void AtTheAssignedHeading_HasNoSide()
    {
        AircraftState ac = Aircraft("B738", magneticHeading: 360);

        Apply(ac, "FH 360");

        Assert.Null(HeadingTurnPreview.TurnSide(ac));
    }

    [Fact]
    public void NoAssignedHeading_HasNoSide() => Assert.Null(HeadingTurnPreview.TurnSide(Aircraft("B738", magneticHeading: 360)));

    [Fact]
    public void DirectToAFix_SteersWithNoAssignedHeading_HasNoSide()
    {
        AircraftState ac = Aircraft("B738", magneticHeading: 360);
        Apply(ac, "DCT SFO");

        FlightPhysics.Update(ac, 0.25, aircraftLookup: null, weather: null, simTimeSeconds: 0, PhysicsTickOptions.Default);

        Assert.Null(ac.Targets.AssignedMagneticHeading);
        Assert.NotNull(ac.Targets.TargetTrueHeading);
        Assert.Null(HeadingTurnPreview.TurnSide(ac));
    }

    [Theory]
    [InlineData("B738", 2.5)]
    [InlineData("C172", 3.0)]
    public void TurnRate_WithNoOverride_IsTheTypesRate(string type, double rate) =>
        Assert.Equal(rate, HeadingTurnPreview.TurnRateDegPerSec(Aircraft(type, magneticHeading: 360)));

    [Fact]
    public void TurnRate_UnderATurnRateOverride_IsTheOverride()
    {
        AircraftState ac = Aircraft("B738", magneticHeading: 360);

        Apply(ac, "TRATE 1.5");
        Apply(ac, "FH 270");

        Assert.Equal(1.5, HeadingTurnPreview.TurnRateDegPerSec(ac));
    }

    private static AircraftState Aircraft(string type, double magneticHeading)
    {
        double declination = MagneticDeclination.GetDeclination(Start);
        TrueHeading heading = new MagneticHeading(magneticHeading).ToTrue(declination);
        return new AircraftState
        {
            Callsign = "TST100",
            AircraftType = type,
            Position = Start,
            Declination = declination,
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = 10000,
            IndicatedAirspeed = 250,
        };
    }

    private static void Apply(AircraftState ac, string text)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(text);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        CommandResult result = CommandDispatcher.Dispatch(parsed.Value!, ac, TestDispatch.Context(Random.Shared));
        Assert.True(result.Success, result.Message);
    }
}
