using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

/// <summary>
/// The descent target on an approach's fixes: the aircraft descends to meet every at-or-below, window and mandatory altitude
/// ahead by its fix, no steeper than 300 ft/NM to it (7110.65 4-8-1.h.2(a) NOTE), and never below the floor of the segment it
/// flies: the next fix's, or a skipped fix's still ahead (AIM 5-4-5.b, 5-4-7.f). The published missed approach climbs to its
/// published altitude from below and holds the present altitude above it. A jet, no altitude assigned, on the committed CIFP's
/// fix positions.
/// </summary>
public class Yaat3413ApproachDescentTargetTests
{
    private const double DescentFtPerNm = 300;

    /// <summary>Row 1. KOAK I28R from FFIST, NAGVY set at or below 4,000: eight miles out, the target meets it by NAGVY.</summary>
    [Fact]
    public void AtOrBelow_FarOut_DescendsToMeetItByTheFix()
    {
        List<ApproachFix> chain = WithAltitude(Oak28R(), "NAGVY", new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrBelow, 4000));
        LatLon position = Before(chain, "NAGVY", 8.0);
        double ceiling = 4000 + (DescentFtPerNm * GeoMath.DistanceNm(position, FixAt(chain, "NAGVY")));
        double profile = Profile(Oak28RRunway(), position);
        Assert.True(profile > ceiling, $"fixture: the 3-degree line {profile:F0} is not above the ceiling {ceiling:F0}");

        double target = TargetAt(From(chain, "NAGVY"), Oak28RRunway(), position, 9000, rejoinAt: null);

        Assert.Equal(Math.Min(profile, ceiling), target, 0.5);
    }

    /// <summary>Row 2. As row 1, a mile from NAGVY: no more than 300 ft above its at-or-below.</summary>
    [Fact]
    public void AtOrBelow_OneMileOut_IsWithin300FtOfIt()
    {
        List<ApproachFix> chain = WithAltitude(Oak28R(), "NAGVY", new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrBelow, 4000));
        LatLon position = Before(chain, "NAGVY", 1.0);

        double target = TargetAt(From(chain, "NAGVY"), Oak28RRunway(), position, 9000, rejoinAt: null);

        Assert.True(target <= 4300.5, $"target {target:F0} more than 300 ft above the at-or-below 4,000 a mile out");
    }

    /// <summary>Row 3. KOAK I28R, NAGVY set to a 3,800-4,200 window: above it, the target meets the top by the fix.</summary>
    [Fact]
    public void Window_AboveTheTop_DescendsToMeetIt()
    {
        List<ApproachFix> chain = WithAltitude(Oak28R(), "NAGVY", new CifpAltitudeRestriction(CifpAltitudeRestrictionType.Between, 4200, 3800));
        LatLon position = Before(chain, "NAGVY", 3.0);
        double ceiling = 4200 + (DescentFtPerNm * GeoMath.DistanceNm(position, FixAt(chain, "NAGVY")));
        double profile = Profile(Oak28RRunway(), position);
        Assert.True(profile > ceiling, $"fixture: the 3-degree line {profile:F0} is not above the ceiling {ceiling:F0}");

        double target = TargetAt(From(chain, "NAGVY"), Oak28RRunway(), position, 9000, rejoinAt: null);

        Assert.Equal(Math.Max(3800, ceiling), target, 0.5);
    }

    /// <summary>Row 3. KOAK I28R, NAGVY set to a 4,800-5,000 window above the 3-degree line: the target is the bottom.</summary>
    [Fact]
    public void Window_ProfileBelowTheBottom_HoldsTheBottom()
    {
        List<ApproachFix> chain = WithAltitude(Oak28R(), "NAGVY", new CifpAltitudeRestriction(CifpAltitudeRestrictionType.Between, 5000, 4800));
        LatLon position = Before(chain, "NAGVY", 0.6);
        Assert.True(Profile(Oak28RRunway(), position) < 4800, "fixture: the 3-degree line is not below the window");

        double target = TargetAt(From(chain, "NAGVY"), Oak28RRunway(), position, 6000, rejoinAt: null);

        Assert.Equal(4800, target, 0.5);
    }

    /// <summary>Row 4. KSJC I12R from HITIR, published "at 1,800" at HOOLU below the 3-degree line: met by the fix.</summary>
    [Fact]
    public void Mandatory_Above_DescendsToMeetItByTheFix()
    {
        List<ApproachFix> chain = Sjc12R();
        Assert.Equal(new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 1800), FixNamed(chain, "HOOLU").Altitude);
        LatLon position = Before(chain, "HOOLU", 1.5);
        double ceiling = 1800 + (DescentFtPerNm * GeoMath.DistanceNm(position, FixAt(chain, "HOOLU")));
        double profile = Profile(Sjc12RRunway(), position);
        Assert.True(profile > ceiling, $"fixture: the 3-degree line {profile:F0} is not above the ceiling {ceiling:F0}");

        double target = TargetAt(From(chain, "HOOLU"), Sjc12RRunway(), position, 4000, rejoinAt: null);

        Assert.Equal(ceiling, target, 0.5);
    }

    /// <summary>Row 4. As above, the aircraft below HOOLU's "at 1,800": it climbs to it.</summary>
    [Fact]
    public void Mandatory_Below_ClimbsToIt()
    {
        List<ApproachFix> chain = Sjc12R();

        double target = TargetAt(From(chain, "HOOLU"), Sjc12RRunway(), Before(chain, "HOOLU", 1.5), 1500, rejoinAt: null);

        Assert.Equal(1800, target, 0.5);
    }

    /// <summary>Row 5. KSJC I12R, published at or above 3,000 at ZUCKR above the 3-degree line: the target is 3,000.</summary>
    [Fact]
    public void AtOrAbove_AboveTheProfile_IsTheFloor()
    {
        List<ApproachFix> chain = Sjc12R();
        LatLon position = Before(chain, "ZUCKR", 1.0);
        Assert.True(Profile(Sjc12RRunway(), position) < 3000, "fixture: the 3-degree line is not below ZUCKR's 3,000");

        double target = TargetAt(From(chain, "ZUCKR"), Sjc12RRunway(), position, 4500, rejoinAt: null);

        Assert.Equal(3000, target, 0.5);
    }

    /// <summary>
    /// Row 6. KSJC RNAV 30L from ZULUP (at or above 2,800), HIVAK set at or above 4,500: the later floor is not flown before
    /// ZULUP.
    /// </summary>
    [Fact]
    public void LaterHigherFloor_NotAppliedBeforeTheNextFix()
    {
        List<ApproachFix> chain = WithAltitude(Sjc30L(), "HIVAK", new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 4500));
        LatLon position = Before(chain, "ZULUP", 1.0);

        double target = TargetAt(From(chain, "ZULUP"), Sjc30LRunway(), position, 5000, rejoinAt: null);

        Assert.InRange(target, 2800, 4499);
    }

    /// <summary>
    /// Row 7. KSJC RNAV 30L from BORED, pointed at ZULUP two miles short of SWIGS at 4,500: SWIGS's published 5,200 stays in
    /// force until the aircraft passes abeam it (AIM 5-4-7.f, 5-4-5.b.1).
    /// </summary>
    [Fact]
    public void SkippedFloorAhead_HoldsUntilAbeam()
    {
        List<ApproachFix> chain = Sjc30L();
        Assert.Equal(new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 5200), FixNamed(chain, "SWIGS").Altitude);

        double target = TargetAt(chain, Sjc30LRunway(), Before(chain, "SWIGS", 2.0), 4500, rejoinAt: "ZULUP");

        Assert.Equal(5200, target, 0.5);
    }

    /// <summary>Row 7. As above, a mile past SWIGS toward KLIDE: SWIGS's floor is released and the aircraft does not climb.</summary>
    [Fact]
    public void SkippedFloorBehind_IsReleased()
    {
        List<ApproachFix> chain = Sjc30L();
        LatLon swigs = FixAt(chain, "SWIGS");
        LatLon position = GeoMath.ProjectPoint(swigs, new TrueHeading(GeoMath.BearingTo(swigs, FixAt(chain, "KLIDE"))), 1.0);

        double target = TargetAt(chain, Sjc30LRunway(), position, 4500, rejoinAt: "ZULUP");

        Assert.True(target <= 4500, $"target {target:F0}: SWIGS's floor still applied past it");
    }

    /// <summary>Row 8. KSJC I12R, a controller's "cross HOOLU at 3,000" above the aircraft at 2,000: it climbs to it.</summary>
    [Fact]
    public void AtcAtCrossing_AboveTheAircraft_Climbs()
    {
        var crossing = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 3000) { Source = CifpAltitudeRestrictionSource.Atc };
        List<ApproachFix> chain = WithAltitude(Sjc12R(), "HOOLU", crossing);

        double target = TargetAt(From(chain, "HOOLU"), Sjc12RRunway(), Before(chain, "HOOLU", 1.5), 2000, rejoinAt: null);

        Assert.Equal(3000, target, 0.5);
    }

    /// <summary>
    /// Row 9. A missed approach over HOOLU ("at 1,800") then ZUCKR (at or above 3,000), at 4,000 with nothing assigned: above
    /// the published missed-approach altitude, it holds its present altitude until the controller assigns one; it does not
    /// descend to the profile or the floor.
    /// </summary>
    [Fact]
    public void MissedApproach_AboveThePublishedAltitude_HoldsThePresentAltitude()
    {
        List<ApproachFix> chain = Sjc12R();
        LatLon position = Before(chain, "HOOLU", 1.5);
        var phase = new ApproachNavigationPhase { Fixes = [FixNamed(chain, "HOOLU"), FixNamed(chain, "ZUCKR")], IsMissedApproach = true };

        double target = TargetAt(phase, Sjc12RRunway(), position, 4000, rejoinAt: null);

        Assert.Equal(4000, target);
    }

    /// <summary>
    /// Row 9b. As row 9 at 2,000: below the published missed-approach altitude (ZUCKR's 3,000) it holds 2,000 until HOOLU, whose
    /// "at 1,800" is held until the fix and caps the climb, never commanding a descent (YAAT-3745); past HOOLU it climbs to
    /// 3,000 (AIM 5-5-5.a.4).
    /// </summary>
    [Fact]
    public void MissedApproach_BelowThePublishedAltitude_HeldUnderTheCapUntilItsFix_ThenClimbsToIt()
    {
        List<ApproachFix> chain = Sjc12R();
        LatLon position = Before(chain, "HOOLU", 1.5);
        var phase = new ApproachNavigationPhase { Fixes = [FixNamed(chain, "HOOLU"), FixNamed(chain, "ZUCKR")], IsMissedApproach = true };

        double target = TargetAt(phase, Sjc12RRunway(), position, 2000, rejoinAt: null);

        Assert.Equal(2000, target);

        LatLon hoolu = FixAt(chain, "HOOLU");
        LatLon pastHoolu = GeoMath.ProjectPoint(hoolu, new TrueHeading(GeoMath.BearingTo(hoolu, FixAt(chain, "ZUCKR"))), 1.0);
        var pastPhase = new ApproachNavigationPhase { Fixes = [FixNamed(chain, "HOOLU"), FixNamed(chain, "ZUCKR")], IsMissedApproach = true };

        double targetPast = TargetAt(pastPhase, Sjc12RRunway(), pastHoolu, 2000, rejoinAt: "ZUCKR");

        Assert.Equal(3000, targetPast);
    }

    /// <summary>Row 10. KOAK I28R from NAGVY, no upper limit on any fix: the 3-degree line above NAGVY's floor, as before.</summary>
    [Fact]
    public void NoUpperLimit_FliesTheProfile()
    {
        List<ApproachFix> chain = Oak28R();
        LatLon position = Before(chain, "NAGVY", 3.0);
        double profile = Profile(Oak28RRunway(), position);
        Assert.True(profile > 4200, "fixture: the 3-degree line is not above NAGVY's 4,200");

        double target = TargetAt(From(chain, "NAGVY"), Oak28RRunway(), position, 8000, rejoinAt: null);

        Assert.Equal(profile, target, 0.5);
    }

    /// <summary>
    /// Row 11. KOAK I28R from NAGVY, pointed at GROVE 0.4 NM short of SKYLN at 3,100: SKYLN, sequenced at the arrival threshold,
    /// no longer sets the floor; the aircraft climbs to GROVE's 3,400, not SKYLN's 3,800.
    /// </summary>
    [Fact]
    public void SequencedAtTheArrivalThreshold_FloorNotClimbedTo()
    {
        List<ApproachFix> chain = Oak28R();

        double target = TargetAt(From(chain, "NAGVY"), Oak28RRunway(), Before(chain, "SKYLN", 0.4), 3100, rejoinAt: "GROVE");

        Assert.Equal(3400, target, 0.5);
    }

    /// <summary>
    /// Row 12. KSJC RNAV 30L from ZULUP, FORUL "at 1,000" past the FAF HIVAK: a mile short of ZULUP the target is the 3-degree
    /// profile, though FORUL's 1,000 plus 300 ft/NM along the route is below it.
    /// </summary>
    [Fact]
    public void AtInsideTheFaf_NotACeiling()
    {
        List<ApproachFix> chain = Sjc30L();
        Assert.Equal(CifpFixRole.FAF, FixNamed(chain, "HIVAK").Role);
        Assert.Equal(CifpAltitudeRestrictionType.At, FixNamed(chain, "FORUL").Altitude?.Type);
        LatLon position = Before(chain, "ZULUP", 1.0);
        double alongNm =
            GeoMath.DistanceNm(position, FixAt(chain, "ZULUP"))
            + GeoMath.DistanceNm(FixAt(chain, "ZULUP"), FixAt(chain, "HIVAK"))
            + GeoMath.DistanceNm(FixAt(chain, "HIVAK"), FixAt(chain, "FORUL"));
        double profile = Profile(Sjc30LRunway(), position);
        Assert.True(profile > 1000 + (DescentFtPerNm * alongNm), $"fixture: FORUL's ceiling is not below the profile {profile:F0}");

        double target = TargetAt(From(chain, "ZULUP"), Sjc30LRunway(), position, 5000, rejoinAt: null);

        Assert.Equal(profile, target, 0.5);
    }

    /// <summary>
    /// Row 13. KSJC RNAV 30L from KLIDE (at or above 4,000), flown in from SWIGS at 3,500: KLIDE turns about 85 degrees to
    /// ZULUP and is sequenced by turn anticipation; on the next tick its floor is behind and the aircraft does not climb to it.
    /// </summary>
    [Fact]
    public void FlyByFixSequenced_BelowItsFloor_DoesNotClimbToIt()
    {
        List<ApproachFix> chain = Sjc30L();
        LatLon klide = FixAt(chain, "KLIDE");
        double inbound = GeoMath.BearingTo(FixAt(chain, "SWIGS"), klide);
        var phase = new ApproachNavigationPhase { Fixes = From(chain, "KLIDE") };
        PhaseContext ctx = JetContext(Sjc30LRunway(), Before(chain, "KLIDE", 3.0), 3500, inbound);
        phase.OnStart(ctx);

        // Straight in to a mile short of KLIDE, then across the turn on the chord to a mile past it toward ZULUP.
        LatLon rollOut = GeoMath.ProjectPoint(klide, new TrueHeading(GeoMath.BearingTo(klide, FixAt(chain, "ZULUP"))), 1.0);
        for (int step = 0; (step < 120) && (phase.CurrentFixIndex == 0); step++)
        {
            double course = (GeoMath.DistanceNm(ctx.Aircraft.Position, klide) > 1.0) ? inbound : GeoMath.BearingTo(ctx.Aircraft.Position, rollOut);
            ctx.Aircraft.TrueHeading = new TrueHeading(course);
            ctx.Aircraft.Position = GeoMath.ProjectPoint(ctx.Aircraft.Position, new TrueHeading(course), 0.05);
            phase.OnTick(ctx);
        }

        Assert.Equal(1, phase.CurrentFixIndex);
        Assert.True(GeoMath.DistanceNm(ctx.Aircraft.Position, klide) > 0.5, "fixture: KLIDE sequenced within the arrival threshold");

        phase.OnTick(ctx);

        Assert.Equal(3500, Assert.NotNull(ctx.Targets.TargetAltitude), 0.5);
    }

    /// <summary>
    /// Row 14. KSJC RNAV 30L from BORED, pointed at ZULUP two miles short of SWIGS, KLIDE set at or above 7,000: KLIDE lies
    /// more than a mile off the direct track to ZULUP, so its floor is not applied.
    /// </summary>
    [Fact]
    public void SkippedFixOffTheDirectTrack_FloorNotApplied()
    {
        List<ApproachFix> chain = WithAltitude(Sjc30L(), "KLIDE", new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 7000));
        LatLon position = Before(chain, "SWIGS", 2.0);
        Assert.True(ApproachOnPath.CrossTrackNm(position, FixAt(chain, "ZULUP"), FixAt(chain, "KLIDE")) > 1.0, "fixture: KLIDE on the track");
        Assert.True(Profile(Sjc30LRunway(), position) < 7000, "fixture: the 3-degree line is above KLIDE's 7,000");

        double target = TargetAt(chain, Sjc30LRunway(), position, 8000, rejoinAt: "ZULUP");

        Assert.True(target < 7000, $"target {target:F0}: KLIDE's floor applied off the direct track");
    }

    /// <summary>Row 15. KSJC RNAV 30L from the FAF HIVAK, set "at 2,000": above the profile, the target meets it by the FAF.</summary>
    [Fact]
    public void MandatoryAtTheFaf_DescendsToMeetIt()
    {
        List<ApproachFix> chain = WithAltitude(Sjc30L(), "HIVAK", new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 2000));
        Assert.Equal(CifpFixRole.FAF, FixNamed(chain, "HIVAK").Role);
        LatLon position = Before(chain, "HIVAK", 1.0);
        double ceiling = 2000 + (DescentFtPerNm * GeoMath.DistanceNm(position, FixAt(chain, "HIVAK")));
        double profile = Profile(Sjc30LRunway(), position);
        Assert.True(profile > ceiling, $"fixture: the 3-degree line {profile:F0} is not above the ceiling {ceiling:F0}");

        double target = TargetAt(From(chain, "HIVAK"), Sjc30LRunway(), position, 4000, rejoinAt: null);

        Assert.Equal(ceiling, target, 0.5);
    }

    private static double TargetAt(List<ApproachFix> fixes, RunwayInfo runway, LatLon position, double altitude, string? rejoinAt)
    {
        var phase = new ApproachNavigationPhase { Fixes = fixes };
        return TargetAt(phase, runway, position, altitude, rejoinAt);
    }

    /// <summary>The target altitude the phase sets on its first tick for a jet at the position and altitude.</summary>
    private static double TargetAt(ApproachNavigationPhase phase, RunwayInfo runway, LatLon position, double altitude, string? rejoinAt)
    {
        double heading = GeoMath.BearingTo(position, new LatLon(phase.Fixes[0].Latitude, phase.Fixes[0].Longitude));
        PhaseContext ctx = JetContext(runway, position, altitude, heading);
        phase.OnStart(ctx);
        if (rejoinAt is not null)
        {
            phase.RejoinAt(phase.Fixes.ToList().FindIndex(f => f.Name == rejoinAt), ctx);
        }

        phase.OnTick(ctx);
        return Assert.NotNull(ctx.Targets.TargetAltitude);
    }

    /// <summary>A jet with no altitude assigned at the position, altitude and heading, on the runway's approach.</summary>
    private static PhaseContext JetContext(RunwayInfo runway, LatLon position, double altitude, double heading)
    {
        var aircraft = new AircraftState
        {
            Callsign = "N3413",
            AircraftType = "B738",
            Position = position,
            TrueHeading = new TrueHeading(heading),
            Altitude = altitude,
            IndicatedAirspeed = 210,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan { Departure = "KLAX" },
            Phases = new PhaseList(),
        };
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = 1.0,
            Runway = runway,
            FieldElevation = runway.ElevationFt,
            Logger = NullLogger.Instance,
        };
        return ctx;
    }

    /// <summary>The 3-degree path's altitude at the position: the threshold's elevation plus the jet's glideslope.</summary>
    private static double Profile(RunwayInfo runway, LatLon position) =>
        GlideSlopeGeometry.AltitudeAtDistance(
            GeoMath.DistanceNm(position, LandingThreshold.Resolve(runway, (AirportGroundLayout?)null)),
            runway.ElevationFt,
            AircraftCategory.Jet
        );

    private static List<ApproachFix> Oak28R() => Chain("KOAK", "I28R", "FFIST");

    private static List<ApproachFix> Sjc12R() => Chain("KSJC", "I12R", "HITIR");

    private static List<ApproachFix> Sjc30L() => Chain("KSJC", "R30LY", "BORED");

    private static RunwayInfo Oak28RRunway() => Runway("KOAK", "28R");

    private static RunwayInfo Sjc12RRunway() => Runway("KSJC", "12R");

    private static RunwayInfo Sjc30LRunway() => Runway("KSJC", "30L");

    private static RunwayInfo Runway(string airport, string runway)
    {
        TestVnasData.EnsureInitialized();
        return Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway(airport, runway));
    }

    private static List<ApproachFix> Chain(string airport, string approach, string transition)
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(NavigationDatabase.Instance.GetApproach(airport, approach));
        return ApproachCommandHandler.BuildApproachFixesWithTransition(procedure.Transitions[transition], procedure);
    }

    /// <summary>The chain from the named fix on.</summary>
    private static List<ApproachFix> From(List<ApproachFix> chain, string first) => [.. chain.SkipWhile(f => f.Name != first)];

    /// <summary>The chain with the named fix's altitude restriction set in the test.</summary>
    private static List<ApproachFix> WithAltitude(List<ApproachFix> chain, string name, CifpAltitudeRestriction altitude) =>
        [.. chain.Select(f => f.Name == name ? f with { Altitude = altitude } : f)];

    private static ApproachFix FixNamed(List<ApproachFix> chain, string name) => chain.Single(f => f.Name == name);

    private static LatLon FixAt(List<ApproachFix> chain, string name)
    {
        ApproachFix fix = FixNamed(chain, name);
        return new LatLon(fix.Latitude, fix.Longitude);
    }

    /// <summary>The point the distance short of the named fix on the leg from the fix before it.</summary>
    private static LatLon Before(List<ApproachFix> chain, string name, double nm)
    {
        int index = chain.FindIndex(f => f.Name == name);
        LatLon fix = FixAt(chain, name);
        LatLon previous = FixAt(chain, chain[index - 1].Name);
        return GeoMath.ProjectPoint(fix, new TrueHeading(GeoMath.BearingTo(fix, previous)), nm);
    }
}
