using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// The way out past a runway's exit bar and back (<see cref="PullClearLeg"/>) at real exits whose taxiway bends, meets another a little
/// past the bar or leaves little room: wherever the leg fits, the flown aircraft turns about at its far end and holds at the bar, no part
/// back inside the line, on the path the dry run flew.
/// </summary>
public sealed class PullClearExitTests(ITestOutputHelper output)
{
    /// <summary>The flown aircraft and the dry run may be this far (ft) apart at equal times.</summary>
    private const double AgreementFt = 0.01;

    private static readonly LatLon OakG = new(37.728189, -122.212849);

    private static readonly string[] Types = ["C172", "PC12", "BE20", "C208"];

    private PullClearLeg FlyWhereItFits(PullClearFlight.Exit exit, PullClearFlight.Start start)
    {
        PullClearInput input = PullClearFlight.InputFor(exit, start);
        var leg = PullClearLeg.Of(input);
        output.WriteLine($"{start} at {exit}: fits {leg.Fits}, {OutFt(leg):F1} ft past the bar, {leg.Cost}");
        if (!leg.Fits)
        {
            Assert.Empty(leg.Back);
            return leg;
        }

        PullClearFlight.Flight flight = PullClearFlight.Fly(exit, start, input, leg);
        Assert.True(PullClearFlight.Failure(flight) is null, $"{start} at {exit}: {PullClearFlight.Failure(flight)}");
        double offDeg = PullClearFlight.OffTheWayInDeg(flight);
        double apartFt = PullClearFlight.ApartFt(flight);
        output.WriteLine($"  arc {PullClearFlight.ArcStartPastFt(flight):F1} ft past the turn-about point, holds {offDeg:F0} deg off");
        output.WriteLine($"  at most {apartFt:F4} ft from the dry run");
        Assert.True(offDeg < 90.0, $"{start} at {exit}: holds {offDeg:F0} deg off the way in");
        Assert.InRange(apartFt, 0.0, AgreementFt);
        return leg;
    }

    private static double OutFt(PullClearLeg leg) => leg.Out.Sum(s => s.Edge.DistanceNm) * GeoMath.FeetPerNm;

    private static double BendDeg(PullClearLeg leg) =>
        GeoMath.AbsBearingDifference(leg.Out[0].Edge.DepartureBearing, leg.Out[^1].Edge.ArrivalBearing);

    private static bool HasLayouts() => PullClearFlight.ExitsOf("OAK").Count > 0;

    [Theory]
    [InlineData("C172", 0.0, true, "SFO", "28R", "E", 37.622217, -122.375699)]
    [InlineData("C172", 15.0, true, "SFO", "28R", "E", 37.622217, -122.375699)]
    [InlineData("PC12", 0.0, true, "DAL", "31R", "A2", 32.845253, -96.841583)]
    [InlineData("PC12", 15.0, false, "DAL", "31R", "A2", 32.845253, -96.841583)]
    [InlineData("PC12", 0.0, true, "SFO", "28L", "P", 37.615140, -122.368624)]
    [InlineData("PC12", 15.0, true, "SFO", "28L", "P", 37.615140, -122.368624)]
    [InlineData("PC12", 0.0, true, "SFO", "28L", "S3", 37.626963, -122.392546)]
    [InlineData("PC12", 15.0, true, "SFO", "28L", "S3", 37.626963, -122.392546)]
    [InlineData("C172", 0.0, true, "BUF", "23", "A7", 42.946647, -78.720122)]
    [InlineData("C172", 15.0, true, "BUF", "23", "A7", 42.946647, -78.720122)]
    [InlineData("PC12", 0.0, true, "DAL", "31R", "A1", 32.842696, -96.838631)]
    [InlineData("PC12", 15.0, false, "DAL", "31R", "A1", 32.842696, -96.838631)]
    [InlineData("PC12", 0.0, true, "SNA", "20R", "H", 33.674560, -117.868547)]
    [InlineData("PC12", 15.0, false, "SNA", "20R", "H", 33.674560, -117.868547)]
    public void Exit_WithLittleRoom_TurnsClearOrDoesNotFit(
        string type,
        double speedKts,
        bool fits,
        string airport,
        string runway,
        string taxiway,
        double lat,
        double lon
    )
    {
        if (!HasLayouts())
        {
            return;
        }

        PullClearFlight.Exit exit = PullClearFlight.ExitAt(airport, runway, taxiway, new LatLon(lat, lon));
        Assert.Equal(fits, FlyWhereItFits(exit, new(type, speedKts, PullClearFlight.UsualStartFt)).Fits);
    }

    /// <summary>A junction's corner fillets leave the taxiway before the junction; the straight past where they leave has the room.</summary>
    [Theory]
    [InlineData("PC12", "SFO", "28L", "D", 37.621384, -122.383508)]
    [InlineData("C172", "DAL", "31R", "A1", 32.842696, -96.838631)]
    public void Exit_WithOnlyCornerFilletsPastTheClearPoint_TurnsBeyondThem(
        string type,
        string airport,
        string runway,
        string taxiway,
        double lat,
        double lon
    )
    {
        if (!HasLayouts())
        {
            return;
        }

        PullClearFlight.Exit exit = PullClearFlight.ExitAt(airport, runway, taxiway, new LatLon(lat, lon));
        PullClearLeg leg = FlyWhereItFits(exit, new(type, 0.0, PullClearFlight.UsualStartFt));
        Assert.True(leg.Fits);
        Assert.Contains(leg.Out, s => s.Edge.ToNode.Edges.Exists(e => e is GroundArc));
    }

    [Theory]
    [InlineData("OAK", "33", "D", 37.740083, -122.222187, 60.0)]
    [InlineData("BUF", "23", "A1", 42.930843, -78.740761, 20.0)]
    public void Exit_BendingPastTheBar_TurnsPastTheBend(string airport, string runway, string taxiway, double lat, double lon, double bendDeg)
    {
        if (!HasLayouts())
        {
            return;
        }

        PullClearFlight.Exit exit = PullClearFlight.ExitAt(airport, runway, taxiway, new LatLon(lat, lon));
        PullClearLeg leg = FlyWhereItFits(exit, new("C172", 0.0, PullClearFlight.UsualStartFt));
        Assert.True(leg.Fits);
        Assert.True(BendDeg(leg) >= bendDeg, $"bends {BendDeg(leg):F0} deg");
    }

    /// <summary>
    /// However fast and wherever about the bar the aircraft is, the leg it is given is one it flies; a slow one before the bar fits.
    /// </summary>
    [Theory]
    [InlineData(0.0, 60.0)]
    [InlineData(8.0, 60.0)]
    [InlineData(15.0, 60.0)]
    [InlineData(25.0, 60.0)]
    [InlineData(0.0, 5.0)]
    [InlineData(8.0, 5.0)]
    [InlineData(15.0, 5.0)]
    [InlineData(25.0, 5.0)]
    [InlineData(0.0, -15.0)]
    [InlineData(8.0, -15.0)]
    [InlineData(15.0, -15.0)]
    [InlineData(25.0, -15.0)]
    public void AnySpeedAboutTheBar_FliesTheLegItIsGiven(double speedKts, double beforeBarFt)
    {
        if (!HasLayouts())
        {
            return;
        }

        PullClearFlight.Exit exit = PullClearFlight.ExitAt("OAK", "28R", "G", OakG);
        foreach (string type in Types)
        {
            PullClearLeg leg = FlyWhereItFits(exit, new(type, speedKts, beforeBarFt));
            Assert.True(leg.Fits || (speedKts > 8.0) || ((speedKts > 0.0) && (beforeBarFt < 0.0)), $"{type} does not fit");
        }
    }

    /// <summary>H off 20L meets 20R's line 81 ft on: no type turns about with its nose over it.</summary>
    [Fact]
    public void Exit_TowardAnotherRunwaysLine_KeepsTheNoseShortOfIt()
    {
        if (!HasLayouts())
        {
            return;
        }

        PullClearFlight.Exit exit = PullClearFlight.ExitAt("SNA", "20L", "H", new LatLon(33.674338, -117.868438));
        PullClearFlight.Exit other = PullClearFlight.ExitAt("SNA", "20R", "H", new LatLon(33.674560, -117.868547));
        foreach (string type in Types)
        {
            var start = new PullClearFlight.Start(type, 0.0, PullClearFlight.UsualStartFt);
            PullClearInput input = PullClearFlight.InputFor(exit, start);
            PullClearLeg leg = FlyWhereItFits(exit, start);
            if (leg.Fits)
            {
                PullClearFlight.Flight flight = PullClearFlight.Fly(exit, start, input, leg);
                double leastFt = flight.Track.Min(p => PullClearFlight.OutsideFt(other, type, p.Position, p.HeadingDeg));
                Assert.True(leastFt >= 0.0, $"{type} {-leastFt:F1} ft over 20R's line");
            }
        }
    }

    /// <summary>
    /// An aircraft standing a little past the stop of the bar's own hold, with a node before the place to turn about, would be held there
    /// as soon as its turn begins, still facing away from the runway: that place is not taken.
    /// </summary>
    [Theory]
    [InlineData("C172")]
    [InlineData("PC12")]
    [InlineData("BE20")]
    public void AtRestPastTheStop_NeverHoldsFacingAway(string type)
    {
        if (!HasLayouts())
        {
            return;
        }

        PullClearFlight.Exit exit = PullClearFlight.ExitAt("APA", "35R", "B4", new LatLon(39.578969, -104.852332));
        FlyWhereItFits(exit, PullClearFlight.AtRestPastTheStop(type));
    }

    [Fact]
    public void Exit_WhoseTaxiwayEndsPastTheBar_DoesNotFit()
    {
        if (!HasLayouts())
        {
            return;
        }

        PullClearFlight.Exit exit = PullClearFlight.ExitAt("LAX", "25R", "B", new LatLon(33.940575, -118.380031));
        PullClearLeg leg = FlyWhereItFits(exit, new("C172", 0.0, PullClearFlight.UsualStartFt));
        Assert.False(leg.Fits);
        Assert.Null(leg.CutShortOf);
        Assert.True(OutFt(leg) < RunwayTailClearance.PastBarFt(AircraftLength.ResolveFt("C172")), $"runs {OutFt(leg):F1} ft on");
    }

    /// <summary>
    /// Places with no room are passed over before the way out and back is flown for them: behind the point, ahead of it, before
    /// another runway's bar, and on pavement that is no taxiway to turn about on.
    /// </summary>
    [Theory]
    [InlineData("PC12", "SFB", "27R", "B1", 28.781055, -81.255841)]
    [InlineData("BE20", "APA", "10", "D4", 39.569329, -104.837670)]
    [InlineData("PC12", "FHB", "13", "D", 30.613993, -81.466180)]
    [InlineData("C172", "LGA", "22", "Y", 40.772676, -73.882520)]
    public void Exit_WithNoRoomAnywhere_IsNotFlownAtAll(string type, string airport, string runway, string taxiway, double lat, double lon)
    {
        if (!HasLayouts())
        {
            return;
        }

        PullClearFlight.Exit exit = PullClearFlight.ExitAt(airport, runway, taxiway, new LatLon(lat, lon));
        PullClearLeg leg = FlyWhereItFits(exit, new(type, 0.0, PullClearFlight.UsualStartFt));
        Assert.False(leg.Fits);
        Assert.Equal(0, leg.Cost.Places);
    }

    [Fact]
    public void Helicopter_DoesNotFit()
    {
        if (!HasLayouts())
        {
            return;
        }

        PullClearFlight.Exit exit = PullClearFlight.ExitAt("OAK", "28R", "G", OakG);
        PullClearLeg leg = FlyWhereItFits(exit, new("R44", 0.0, PullClearFlight.UsualStartFt));
        Assert.False(leg.Fits);
        Assert.Equal(new PullClearCost(0, 0), leg.Cost);
    }

    /// <summary>
    /// A turn about judged with the line held is made with it cleared only when it goes the same way round; at no committed exit does it
    /// not, so the runs are made up here.
    /// </summary>
    [Theory]
    [InlineData(PullClearOutcome.HoldsClear, true, true)]
    [InlineData(PullClearOutcome.HoldsClear, false, false)]
    [InlineData(PullClearOutcome.TurnsPastTheSpot, true, false)]
    public void ClearedTurn_CountsOnlyTheSameWayRound(object clearedOutcome, bool clearedTurnsRight, bool same)
    {
        var held = new PullClearRun(PullClearOutcome.HoldsClear, true, []);
        var cleared = new PullClearRun((PullClearOutcome)clearedOutcome, clearedTurnsRight, []);
        Assert.Equal(same, PullClearLeg.TurnsTheSameWay(held, cleared));
    }
}
