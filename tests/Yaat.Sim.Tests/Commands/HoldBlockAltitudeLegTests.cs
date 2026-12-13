using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases.Approach;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// A HOLDP with no leg flies the altitude standard (AIM 5-3-8.j.4(a)) judged at the altitude the aircraft will hold at: an
/// altitude assignment in the hold's own block counts, whichever order the block gives them in, for a block queued at a fix
/// and fired later and for a typed compound alike. The RSP's "N min leg" and the overlay's dashed racetrack agree with the
/// flown hold.
/// </summary>
public class HoldBlockAltitudeLegTests
{
    private const string QueuedHoldThenDescend = "AT SUNOL HOLDP SUNOL 184 R, DM 150";

    public HoldBlockAltitudeLegTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void QueuedHoldThenAltitudeInOneBlock_FiredLater_FliesTheLegOfTheBlockAltitude()
    {
        AircraftState ac = Airborne(10000);
        CommandResult issued = Dispatch(ac, QueuedHoldThenDescend);
        Assert.True(issued.Success, issued.Message);
        NavRouteShapeDto pending = PendingRacetrack(ac);
        CommandBlock block = Assert.Single(ac.Queue.Blocks, b => (b.ParsedCommands ?? []).OfType<HoldingPatternCommand>().Any());

        CommandResult fired = block.ApplyAction!(ac, true);

        Assert.True(fired.Success, fired.Message);
        AssertHold(ac, fired, 1.5);
        AssertSameShape(pending, SolidRacetrack(ac));
    }

    [Fact]
    public void TypedCompoundHoldThenAltitude_FliesTheLegOfTheBlockAltitude()
    {
        AircraftState ac = Airborne(10000);
        CommandResult result = Dispatch(ac, "HOLDP SUNOL 184 R, DM 150");

        Assert.True(result.Success, result.Message);
        AssertHold(ac, result, 1.5);
        AircraftState queued = Airborne(10000);
        Assert.True(Dispatch(queued, QueuedHoldThenDescend).Success);
        AssertSameShape(PendingRacetrack(queued), SolidRacetrack(ac));
    }

    [Fact]
    public void HoldAloneAt10000_FliesOneMinuteLegs()
    {
        AircraftState ac = Airborne(10000);
        CommandResult result = Dispatch(ac, "HOLDP SUNOL 184 R");

        Assert.True(result.Success, result.Message);
        AssertHold(ac, result, 1.0);
    }

    [Fact]
    public void TypedCompoundHoldThenExpediteToAnAltitude_FliesTheLegOfTheBlockAltitude()
    {
        AircraftState ac = Airborne(10000);
        CommandResult result = Dispatch(ac, "HOLDP SUNOL 184 R, EXP 150");

        Assert.True(result.Success, result.Message);
        AssertHold(ac, result, 1.5);
    }

    [Fact]
    public void TypedCompoundAltitudeThenHold_FliesTheLegOfTheBlockAltitude()
    {
        AircraftState ac = Airborne(10000);
        CommandResult result = Dispatch(ac, "DM 150, HOLDP SUNOL 184 R");

        Assert.True(result.Success, result.Message);
        AssertHold(ac, result, 1.5);
    }

    [Fact]
    public void TypedCompoundHoldThenDescentTo12000_From16000_FliesOneMinuteLegs()
    {
        AircraftState ac = Airborne(16000);
        CommandResult result = Dispatch(ac, "HOLDP SUNOL 184 R, DM 120");

        Assert.True(result.Success, result.Message);
        AssertHold(ac, result, 1.0);
    }

    private static AircraftState Airborne(double altitudeFt)
    {
        (double Lat, double Lon) sunol = Assert.IsType<(double Lat, double Lon)>(NavigationDatabase.Instance.GetFixPosition("SUNOL"));
        return new AircraftState
        {
            Callsign = "LEG01",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(new LatLon(sunol.Lat, sunol.Lon), new TrueHeading(0), 8),
            TrueHeading = new TrueHeading(180),
            Altitude = altitudeFt,
            IndicatedAirspeed = 250,
            IsOnGround = false,
        };
    }

    private static CommandResult Dispatch(AircraftState ac, string text)
    {
        ParseResult<CompoundCommand> compound = CommandParser.ParseCompound(text);
        Assert.True(compound.IsSuccess, compound.Reason);
        return CommandDispatcher.DispatchCompound(compound.Value!, ac, TestDispatch.Context(Random.Shared));
    }

    private static void AssertHold(AircraftState ac, CommandResult result, double legMinutes)
    {
        HoldingPatternPhase phase = Assert.IsType<HoldingPatternPhase>(ac.Phases?.CurrentPhase);
        Assert.True(phase.IsMinuteBased);
        Assert.Equal(legMinutes, phase.LegLength);
        Assert.Contains($"{legMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)} min leg", result.Message);
    }

    private static NavRouteShapeDto PendingRacetrack(AircraftState ac) =>
        Assert.Single(NavRouteOverlayProjector.BuildShapes(ac), s => s.Kind == NavRouteShapeKind.PendingHoldRacetrack);

    private static NavRouteShapeDto SolidRacetrack(AircraftState ac) =>
        Assert.Single(NavRouteOverlayProjector.BuildShapes(ac), s => s.Kind == NavRouteShapeKind.HoldRacetrack);

    private static void AssertSameShape(NavRouteShapeDto pending, NavRouteShapeDto solid)
    {
        Assert.Equal(solid.Points.Count, pending.Points.Count);
        for (int i = 0; i < solid.Points.Count; i++)
        {
            Assert.Equal(solid.Points[i][0], pending.Points[i][0], 9);
            Assert.Equal(solid.Points[i][1], pending.Points[i][1], 9);
        }
    }
}
