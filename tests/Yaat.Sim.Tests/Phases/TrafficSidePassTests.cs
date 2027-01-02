using Xunit;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Tests.Phases;

/// <summary>
/// <see cref="TrafficSidePass"/>: the offset that keeps the traffic on the named side, over the encounters a pair meets in. The
/// aircraft flies its course; angles are off that course, right positive, and the traffic's track is given the same way.
/// </summary>
public class TrafficSidePassTests(ITestOutputHelper output)
{
    private const double CourseDeg = 40.0;
    private const double TurnRateDegPerSec = 3.0;
    private static readonly LatLon Here = new(37.75, -122.0);

    private static SidePassEncounter Encounter(double bearing, double nm, double track, double ownKts, double trafficKts) =>
        new(
            new GroundMotion(Here, CourseDeg, ownKts),
            new GroundMotion(GeoMath.ProjectPoint(Here, new TrueHeading(CourseDeg + bearing), nm), CourseDeg + track, trafficKts),
            CourseDeg,
            TurnRateDegPerSec
        );

    private static (SidePassFigures Figures, double Kts) Type(string type) =>
        type switch
        {
            "C172" => (SidePassFigures.For(AircraftCategory.Piston), 110.0),
            "PC12" => (SidePassFigures.For(AircraftCategory.Turboprop), 200.0),
            _ => (SidePassFigures.For(AircraftCategory.Jet), 250.0),
        };

    private SidePassVerdict Judge(string type, string geometry, SidePassEncounter encounter, WingSide side)
    {
        SidePassVerdict verdict = TrafficSidePass.Judge(encounter, side, Type(type).Figures);
        string answer = verdict.Chosen is { } o
            ? $"offset {o.OffsetDeg}, miss {o.MissNm:F2} NM, traffic {o.TrafficSide}{(o.PassesAhead ? ", ahead" : "")}"
            : $"unable: {verdict.Refusal}";
        output.WriteLine($"{type} | {geometry} | off the {side} | {answer}");
        return verdict;
    }

    /// <summary>Each row gives the sign of the offset; the miss is at least the aim and the traffic on the named side.</summary>
    [Theory]
    [InlineData("C172", "converging from the right", 45.0, 4.2, -90.0, 1.0, WingSide.Left, 1, false)]
    [InlineData("C172", "converging from the right", 45.0, 4.2, -90.0, 1.0, WingSide.Right, -1, true)]
    [InlineData("C172", "converging from the left", -45.0, 4.2, 90.0, 1.0, WingSide.Right, -1, false)]
    [InlineData("C172", "converging from the left", -45.0, 4.2, 90.0, 1.0, WingSide.Left, 1, true)]
    [InlineData("C172", "head-on, 3 NM", 0.0, 3.0, 180.0, 1.0, WingSide.Left, 1, true)]
    [InlineData("C172", "head-on, 3 NM", 0.0, 3.0, 180.0, 1.0, WingSide.Right, -1, true)]
    [InlineData("C172", "overtaking, 2 NM behind", 0.0, 2.0, 0.0, 0.7, WingSide.Left, 1, false)]
    [InlineData("C172", "parallel, 2.5 NM", -90.0, 2.5, 0.0, 1.0, WingSide.Left, 0, false)]
    [InlineData("C172", "parallel, 2.5 NM", -90.0, 2.5, 0.0, 1.0, WingSide.Right, -1, false)]
    [InlineData("C172", "diverging", -60.0, 2.5, -60.0, 1.0, WingSide.Left, 0, false)]
    [InlineData("PC12", "converging from the right", 45.0, 7.0, -90.0, 1.0, WingSide.Left, 1, false)]
    [InlineData("PC12", "converging from the right", 45.0, 7.0, -90.0, 1.0, WingSide.Right, -1, true)]
    [InlineData("PC12", "converging from the left", -45.0, 7.0, 90.0, 1.0, WingSide.Right, -1, false)]
    [InlineData("PC12", "head-on, 6.5 NM", 0.0, 6.5, 180.0, 1.0, WingSide.Left, 1, true)]
    [InlineData("PC12", "overtaking, 3 NM behind", 0.0, 3.0, 0.0, 0.7, WingSide.Left, 1, false)]
    [InlineData("PC12", "parallel, 3.2 NM", -90.0, 3.2, 0.0, 1.0, WingSide.Left, 0, false)]
    [InlineData("PC12", "parallel, 3.2 NM", -90.0, 3.2, 0.0, 1.0, WingSide.Right, -1, false)]
    [InlineData("PC12", "diverging", -60.0, 2.5, -60.0, 1.0, WingSide.Left, 0, false)]
    [InlineData("jet", "converging from the right", 45.0, 8.5, -90.0, 1.0, WingSide.Left, 1, false)]
    [InlineData("jet", "converging from the right", 45.0, 8.5, -90.0, 1.0, WingSide.Right, -1, true)]
    [InlineData("jet", "converging from the left", -45.0, 8.5, 90.0, 1.0, WingSide.Right, -1, false)]
    [InlineData("jet", "head-on, 9 NM", 0.0, 9.0, 180.0, 1.0, WingSide.Left, 1, true)]
    [InlineData("jet", "overtaking, 4 NM behind", 0.0, 4.0, 0.0, 0.7, WingSide.Left, 1, false)]
    [InlineData("jet", "parallel, 4 NM", -90.0, 4.0, 0.0, 1.0, WingSide.Left, 0, false)]
    [InlineData("jet", "parallel, 4 NM", -90.0, 4.0, 0.0, 1.0, WingSide.Right, -1, false)]
    [InlineData("jet", "diverging", -60.0, 2.5, -60.0, 1.0, WingSide.Left, 0, false)]
    public void KeepsTheTrafficOnTheNamedSide(
        string type,
        string geometry,
        double bearing,
        double nm,
        double track,
        double speedRatio,
        WingSide side,
        int sign,
        bool ahead
    )
    {
        (SidePassFigures figures, double kts) = Type(type);

        SidePassVerdict verdict = Judge(type, geometry, Encounter(bearing, nm, track, kts, kts * speedRatio), side);

        SidePassOffset chosen = Assert.NotNull(verdict.Chosen);
        Assert.Null(verdict.Refusal);
        Assert.Equal(sign, Math.Sign(chosen.OffsetDeg));
        Assert.InRange(Math.Abs(chosen.OffsetDeg), 0, figures.MaxOffsetDeg);
        Assert.Equal(side, chosen.TrafficSide);
        Assert.Equal(ahead, chosen.PassesAhead);
        Assert.True(chosen.MissNm >= figures.AimNm, $"miss {chosen.MissNm:F2}");
    }

    /// <summary>
    /// The reasons in their order: on course it already passes clear on the other side; it comes head-on; the side is to be had
    /// only ahead of it; it is too close.
    /// </summary>
    [Theory]
    [InlineData("C172", "opposite, 30 degrees left, 5 NM", -30.0, 5.0, 180.0, 1.0, WingSide.Right, SidePassRefusal.OtherSide)]
    [InlineData("C172", "dead ahead, 5 NM, 90 kt left to right", 0.0, 5.0, 90.0, 0.82, WingSide.Left, SidePassRefusal.OtherSide)]
    [InlineData("C172", "diverging to the right, 5 NM", 90.0, 5.0, 90.0, 1.0, WingSide.Left, SidePassRefusal.OtherSide)]
    [InlineData("C172", "head-on, 1 NM", 0.0, 1.0, 180.0, 1.0, WingSide.Left, SidePassRefusal.HeadOnNoRoom)]
    [InlineData("PC12", "head-on, 1 NM", 0.0, 1.0, 180.0, 1.0, WingSide.Left, SidePassRefusal.HeadOnNoRoom)]
    [InlineData("jet", "head-on, 1 NM", 0.0, 1.0, 180.0, 1.0, WingSide.Left, SidePassRefusal.HeadOnNoRoom)]
    [InlineData("C172", "converging from the right, 1.2 NM", 45.0, 1.2, -90.0, 1.0, WingSide.Right, SidePassRefusal.OnlyByPassingAhead)]
    [InlineData("C172", "converging from the right, 0.5 NM", 45.0, 0.5, -90.0, 1.0, WingSide.Left, SidePassRefusal.TooClose)]
    public void CannotKeepTheSide_SaysWhy(
        string type,
        string geometry,
        double bearing,
        double nm,
        double track,
        double speedRatio,
        WingSide side,
        SidePassRefusal expected
    )
    {
        double kts = Type(type).Kts;

        SidePassVerdict verdict = Judge(type, geometry, Encounter(bearing, nm, track, kts, kts * speedRatio), side);

        Assert.Null(verdict.Chosen);
        Assert.Equal(expected, verdict.Refusal);
    }

    /// <summary>
    /// When it is over, the aircraft flying <paramref name="ownTrack"/> off its course: the distance must grow, and the traffic is
    /// behind the named wing with the way back keeping it there, or is past twice the aim on whichever side.
    /// </summary>
    [Theory]
    [InlineData("closing, behind the wing", -120.0, 0.8, 60.0, 1.5, 0, 0, false)]
    [InlineData("opening, behind the wing", -120.0, 0.8, -90.0, 1.0, 0, 0, true)]
    [InlineData("opening, abeam, within twice the aim", -80.0, 0.8, -90.0, 1.0, 0, 0, false)]
    [InlineData("opening, behind the wing, the way back cuts ahead of it", -110.0, 0.4, 10.0, 0.9, 40, 40, false)]
    [InlineData("opening, past twice the aim, the other side", 80.0, 1.5, 90.0, 1.0, 20, 20, true)]
    [InlineData("opening, past twice the aim, the way back closes again", 20.0, 1.5, 0.0, 0.5, 120, 120, false)]
    [InlineData("opening, past twice the aim, the offset track still to fly closes", 90.0, 1.5, 1.0, 1.0, 0, 30, false)]
    public void IsPast_Rules(string rule, double bearing, double nm, double track, double speedRatio, double ownTrack, int offset, bool expected)
    {
        SidePassEncounter encounter = Encounter(bearing, nm, track, 110.0, 110.0 * speedRatio);
        encounter = encounter with { Own = encounter.Own with { TrackTrueDeg = CourseDeg + ownTrack } };

        bool past = TrafficSidePass.IsPast(encounter, WingSide.Left, Type("C172").Figures, offset);

        output.WriteLine($"{rule}: {(past ? "over" : "goes on")}");
        Assert.Equal(expected, past);
    }

    /// <summary>
    /// The turn counts: 30 degrees at 3 degrees a second is 5 s flown straight on, which takes 0.3 NM off a 3 NM head-on and so
    /// 0.08 NM off the miss of one already on the offset track.
    /// </summary>
    [Fact]
    public void TheTurnToTheOffsetNarrowsTheMiss()
    {
        SidePassEncounter turning = Encounter(0.0, 3.0, 180.0, 110.0, 110.0);
        SidePassEncounter turned = turning with { Own = turning.Own with { TrackTrueDeg = CourseDeg + 30.0 } };

        double lost = TrafficSidePass.Evaluate(turned, 30).MissNm - TrafficSidePass.Evaluate(turning, 30).MissNm;
        Assert.Equal(0.08, lost, 0.01);
    }

    /// <summary>An offset that reaches the aim is kept though a smaller one would do; one that no longer holds is replaced.</summary>
    [Fact]
    public void JudgedAgain_KeepsTheOffsetWhileItHolds()
    {
        SidePassEncounter encounter = Encounter(45.0, 4.2, -90.0, 110.0, 110.0);
        SidePassFigures figures = Type("C172").Figures;
        int smallest = TrafficSidePass.Judge(encounter, WingSide.Left, figures).Chosen!.Value.OffsetDeg;

        Assert.Equal(smallest + 10, TrafficSidePass.Rejudge(encounter, WingSide.Left, figures, smallest + 10));
        Assert.Equal(smallest, TrafficSidePass.Rejudge(encounter, WingSide.Left, figures, 0));
    }
}
