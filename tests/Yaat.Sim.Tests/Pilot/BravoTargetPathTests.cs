using Xunit;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// The path predicted from what an aircraft with no running phase is flying
/// (<see cref="BravoPathPredictor.PredictFlown"/>): its heading, route and altitude targets, and the first entry of such a
/// path into a given list of volumes. Real airspace: the Bay Area's Class B and C.
/// </summary>
public sealed class BravoTargetPathTests
{
    private static readonly LatLon Start = new(37.62, -122.885);

    public BravoTargetPathTests() => TestVnasData.EnsureInitialized();

    /// <summary>Southbound, west is a quarter turn to the right and three quarters of a circle to the left.</summary>
    [Theory]
    [InlineData(null, 210, 30)]
    [InlineData(TurnDirection.Right, 210, 30)]
    [InlineData(TurnDirection.Left, 150, 90)]
    public void AHeading_IsTurnedToTheNamedWayRound(TurnDirection? direction, double trackAfter10s, int secondsToTheHeading)
    {
        AircraftState ac = Airborne(Start, trueHeading: 180);
        ac.Targets.TargetTrueHeading = new TrueHeading(270);
        ac.Targets.PreferredTurnDirection = direction;

        PredictedPath path = BravoPathPredictor.PredictFlown(ac, running: null, horizonSeconds: 120);

        Assert.Equal(trackAfter10s, TrackInto(path, 10), 0);
        Assert.NotEqual(270, TrackInto(path, secondsToTheHeading - 2), 0);
        Assert.Equal(270, TrackInto(path, secondsToTheHeading + 1), 0);
        Assert.Equal(270, TrackInto(path, 120), 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARoute_TurnsAtItsFix_ThenFliesItsTerminalCourse_ElseItsLastTrack(bool hasTerminalCourse)
    {
        AircraftState ac = Airborne(Start, trueHeading: 0);
        LatLon first = GeoMath.ProjectPoint(Start, new TrueHeading(0), 2);
        LatLon second = GeoMath.ProjectPoint(first, new TrueHeading(90), 3);
        MagneticHeading terminal = new TrueHeading(180).ToMagnetic(ac.Declination);
        ac.Targets.NavigationRoute.Add(
            new NavigationTarget
            {
                Name = "ONE",
                Position = first,
                IsFlyOver = true,
            }
        );
        ac.Targets.NavigationRoute.Add(
            new NavigationTarget
            {
                Name = "TWO",
                Position = second,
                TerminalCourseMagnetic = hasTerminalCourse ? terminal.Degrees : null,
            }
        );

        PredictedPath path = BravoPathPredictor.PredictFlown(ac, running: null, horizonSeconds: 300);

        Assert.Contains(path.Points, p => GeoMath.DistanceNm(p.Position, first) < 0.05);
        int atSecond = path.Points.Select((p, i) => (Nm: GeoMath.DistanceNm(p.Position, second), Index: i)).Min().Index;
        Assert.True(GeoMath.DistanceNm(path.Points[atSecond].Position, second) < 0.05);
        Assert.Equal(hasTerminalCourse ? 180 : TrackInto(path, atSecond), TrackInto(path, 300), 0);
    }

    [Fact]
    public void ALevelAircraftJustAssignedAHigherAltitude_ClimbsToItAndLevels()
    {
        AircraftState ac = Airborne(Start, trueHeading: 90);
        ac.Targets.TargetAltitude = 8000;
        double fpm = CategoryPerformance.ClimbRate(AircraftCategory.Piston, ac.Altitude);

        PredictedPath path = BravoPathPredictor.PredictFlown(ac, running: null, horizonSeconds: 120);

        Assert.Equal(7500 + (fpm / 2), path.Points[30].AltitudeFt, 3);
        Assert.Equal(8000, path.Points[^1].AltitudeFt);
    }

    /// <summary>A westerly that drifts a northbound aircraft 8 degrees right is all tailwind once it flies east.</summary>
    [Fact]
    public void TheWindsDrift_IsThatOfTheNewHeadingAfterTheTurn()
    {
        AircraftState ac = Airborne(Start, trueHeading: 0);
        double tasKts = WindInterpolator.IasToTas(ac.IndicatedAirspeed, ac.Altitude);
        ac.WindComponents = (0, tasKts * Math.Tan(8 * Math.PI / 180));
        ac.TrueTrack = new TrueHeading(8);
        ac.Targets.TargetTrueHeading = new TrueHeading(90);

        PredictedPath path = BravoPathPredictor.PredictFlown(ac, running: null, horizonSeconds: 60);

        Assert.Equal(90, TrackInto(path, 60), 0);
    }

    /// <summary>110 kt true airspeed in a wind from 360 at 25 kt: heading 270 makes good a track of 257.</summary>
    [Fact]
    public void AReciprocalTurn_MakesGoodTheTrackOfTheNewHeadingInTheWind()
    {
        AircraftState ac = Airborne(Start, trueHeading: 90);
        ac.IndicatedAirspeed = WindInterpolator.TasToIas(110, ac.Altitude);
        ac.WindComponents = (-25, 0);
        ac.TrueTrack = new TrueHeading(102.8);
        ac.Targets.TargetTrueHeading = new TrueHeading(270);

        PredictedPath path = BravoPathPredictor.PredictFlown(ac, running: null, horizonSeconds: 120);

        Assert.InRange(TrackInto(path, 120), 256, 258);
    }

    [Fact]
    public void FirstEntry_OverTheClassBVolumes_FindsTheClassBBehindAClassC()
    {
        // Westbound at 2,500 ft east of Oakland: the OAK Class C first, the SFO Class B 2,100 ft shelf about 6 nm later.
        AircraftState ac = Airborne(new LatLon(37.75, -122.115), trueHeading: 270);
        ac.Altitude = 2500;
        ac.IndicatedAirspeed = 220;
        PredictedPath path = BravoPathPredictor.PredictFlown(ac, running: null, horizonSeconds: 120);

        BravoPathEntry any = Assert.IsType<BravoPathEntry>(BravoPathPredictor.FirstEntry(path, AirspaceDatabase.Default.Volumes));
        BravoPathEntry bravo = Assert.IsType<BravoPathEntry>(BravoPathPredictor.FirstEntry(path, AirspaceDatabase.Default.BravoVolumes));

        Assert.Equal(AirspaceClass.Charlie, any.Volume.Class);
        Assert.Equal("SFO", AirspaceDatabase.ClassBAreaName(bravo.Volume));
        Assert.True(bravo.Seconds > any.Seconds);
    }

    /// <summary>The track flown in the second that ends at <paramref name="second"/>.</summary>
    private static double TrackInto(PredictedPath path, int second) =>
        GeoMath.BearingTo(path.Points[second - 1].Position, path.Points[second].Position);

    private static AircraftState Airborne(LatLon position, double trueHeading)
    {
        var ac = new AircraftState
        {
            Callsign = "N123AB",
            AircraftType = "C172",
            Position = position,
            TrueHeading = new TrueHeading(trueHeading),
            TrueTrack = new TrueHeading(trueHeading),
            Altitude = 7500,
            IndicatedAirspeed = 110,
            FlightPlan = new AircraftFlightPlan { FlightRules = "VFR", HasFlightPlan = true },
        };
        ac.Targets.TargetTrueHeading = new TrueHeading(trueHeading);
        return ac;
    }
}
