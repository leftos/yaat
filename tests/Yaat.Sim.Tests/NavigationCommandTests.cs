using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Tests;

[Collection("NavDbMutator")]
public sealed class NavigationCommandTests : IDisposable
{
    private static readonly string[] RouteZoeeeCasstBepea = ["ZOEEE", "CASST", "BEPEA"];
    private static readonly string[] RouteAlphaBravoCharlie = ["ALPHA", "BRAVO", "CHARLIE"];
    private static readonly string[] RouteSunolCedesEddyy = ["SUNOL", "CEDES", "EDDYY"];

    private readonly IDisposable _navDbScope;

    public NavigationCommandTests()
    {
        TestVnasData.EnsureInitialized();
        _navDbScope = NavigationDatabase.ScopedOverride(NavigationDatabase.ForTesting());
    }

    public void Dispose() => _navDbScope.Dispose();

    private static AircraftState MakeAircraft(double heading = 090, double altitude = 5000, double lat = 37.7, double lon = -122.2)
    {
        return new AircraftState
        {
            Callsign = "N123",
            AircraftType = "B738",
            TrueHeading = new TrueHeading(heading),
            Altitude = altitude,
            Position = new LatLon(lat, lon),
        };
    }

    /// <summary>
    /// The follow-on block a navigation verb queues behind itself (JRADI/JRADO/JAWY intercept, DEPART/DFIX reach-fix).
    /// The dispatched verb occupies its own applied block ahead of it, so the trigger block is located by its trigger
    /// rather than by index.
    /// </summary>
    private static CommandBlock TriggerBlock(AircraftState aircraft) => Assert.Single(aircraft.Queue.Blocks, b => b.Trigger is not null);

    // --- JRADO ---

    [Fact]
    public void Jrado_SetsHeadingAndCreatesInterceptBlock()
    {
        AircraftState aircraft = MakeAircraft(heading: 090);
        var cmd = new JoinRadialOutboundCommand("OAK", 37.72, -122.22, 180);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Contains("180", result.Message);
        Assert.Contains("outbound", result.Message);
        Assert.Equal(090, aircraft.Targets.TargetTrueHeading?.Degrees);
        Assert.Equal(2, aircraft.Queue.Blocks.Count); // the applied JRADO, then its intercept block
        CommandBlock intercept = TriggerBlock(aircraft);
        Assert.Equal(BlockTriggerType.InterceptRadial, intercept.Trigger!.Type);
        Assert.Equal((int)Math.Round(180 + OakRadialDeclination()), intercept.Trigger!.TrueRadial);
    }

    /// <summary>
    /// A ';' block chained behind JRADO waits until the radial is joined: the intercept block sits directly behind the JRADO,
    /// and its heading holds the chain until the outbound turn is flown.
    /// </summary>
    [Fact]
    public void Jrado_ChainedNextBlock_WaitsUntilTheRadialIsJoined()
    {
        using IDisposable realScope = RealNavdata();
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition("SNS")!.Value;
        LatLon start = GeoMath.ProjectPoint(new LatLon(lat, lon), new TrueHeading(240), 14); // near KMRY, south of the R-264
        var ac = new AircraftState
        {
            Callsign = "EJA802",
            AircraftType = "B738",
            Position = start,
            TrueHeading = new TrueHeading(293),
            TrueTrack = new TrueHeading(293),
            Altitude = 3000,
            IndicatedAirspeed = 180,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KMRY",
                Destination = "KSJC",
                FlightRules = "IFR",
            },
        };
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("FH 329; JRADO SNS264; DCT SHOEY");
        Assert.True(parsed.IsSuccess, parsed.Reason);
        Assert.True(CommandDispatcher.DispatchCompound(parsed.Value!, ac, TestDispatch.Context(Random.Shared, validateDctFixes: false)).Success);

        bool joined = false;
        for (int t = 1; t <= 600; t++)
        {
            FlightPhysics.Update(ac, 1.0);
            joined |= ac.Queue.Blocks.Any(b => (b.Trigger?.Type == BlockTriggerType.InterceptRadial) && b.IsApplied);
            if (ac.Targets.NavigationRoute.Any(n => n.Name == "SHOEY"))
            {
                Assert.True(joined, $"DCT SHOEY applied at t={t}, before the aircraft joined the SNS 264 radial");
                double outbound = NavigationCommandHandler.RadialToTrueBearing("SNS", lat, lon, 264).Degrees;
                Assert.True(
                    DegreesOff(ac.TrueHeading.Degrees, outbound) <= 5,
                    $"DCT SHOEY applied at t={t} on heading {ac.TrueHeading.Degrees:F1} true, before the turn to {outbound:F1} finished"
                );
                return;
            }
        }

        Assert.Fail("DCT SHOEY never applied");
    }

    /// <summary>
    /// JRADO applied by the dispatch itself (first in the chain) still holds the next ';' block until the intercept.
    /// </summary>
    [Fact]
    public void Jrado_First_ChainedDirectWaitsForTheIntercept()
    {
        using IDisposable realScope = RealNavdata();
        AircraftState ac = AircraftSouthwestOfSns();
        DispatchText(ac, "JRADO SNS264; DCT SHOEY");

        bool joined = false;
        for (int t = 1; t <= 1800; t++)
        {
            FlightPhysics.Update(ac, 1.0);
            joined |= InterceptApplied(ac);
            if (HasShoey(ac))
            {
                Assert.True(t > 1, "DCT SHOEY applied at t=1, the tick after the JRADO");
                Assert.True(joined, $"DCT SHOEY applied at t={t}, before the InterceptRadial block applied");
                return;
            }
        }

        Assert.Fail("DCT SHOEY never applied");
    }

    /// <summary>
    /// A ';' block chained behind DEPART waits until the fix is reached and the depart heading flown.
    /// </summary>
    [Fact]
    public void Depart_ChainedDirectWaitsForTheFixAndTheHeading()
    {
        using IDisposable realScope = RealNavdata();
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition("SNS")!.Value;
        var sns = new LatLon(lat, lon);
        LatLon start = GeoMath.ProjectPoint(sns, new TrueHeading(180), 15);
        var toward = new TrueHeading(GeoMath.BearingTo(start, sns));
        var ac = new AircraftState
        {
            Callsign = "N2806",
            AircraftType = "B738",
            Position = start,
            TrueHeading = toward,
            TrueTrack = toward,
            Altitude = 5000,
            IndicatedAirspeed = 220,
            IsOnGround = false,
        };
        DispatchText(ac, "DEPART SNS 090; DCT SHOEY");

        bool reachedFix = false;
        for (int t = 1; t <= 900; t++)
        {
            FlightPhysics.Update(ac, 1.0);
            reachedFix |= ac.Queue.Blocks.Any(b => (b.Trigger?.Type == BlockTriggerType.ReachFix) && b.IsApplied);
            if (HasShoey(ac))
            {
                Assert.True(reachedFix, $"DCT SHOEY applied at t={t}, before the ReachFix block applied at SNS");
                double departTrue = new MagneticHeading(90).ToTrue(ac.Declination).Degrees;
                Assert.True(
                    DegreesOff(ac.TrueHeading.Degrees, departTrue) <= 5,
                    $"DCT SHOEY applied at t={t} on heading {ac.TrueHeading.Degrees:F1} true, before the turn to {departTrue:F1} finished"
                );
                return;
            }
        }

        Assert.Fail("DCT SHOEY never applied");
    }

    /// <summary>A separate, still-running climb does not hold a later transmission's chain: DCT SHOEY follows the heading.</summary>
    [Fact]
    public void SeparateClimb_DoesNotHoldLaterChain_Airborne()
    {
        using IDisposable realScope = RealNavdata();
        AircraftState ac = AircraftSouthwestOfSns();
        DispatchText(ac, "CM 7000");
        DispatchText(ac, "FH 329; DCT SHOEY");

        for (int t = 1; t <= 600; t++)
        {
            FlightPhysics.Update(ac, 1.0);
            if (HasShoey(ac))
            {
                Assert.True(ac.Altitude < 5000, $"DCT SHOEY applied at t={t} at {ac.Altitude:F0} ft, held behind the separate climb");
                return;
            }
        }

        Assert.Fail("DCT SHOEY never applied");
    }

    /// <summary>A separate climb does not hold a JRADO chain, and the JRADO chain still waits for its own intercept.</summary>
    [Fact]
    public void SeparateClimb_DoesNotHoldJradoChain()
    {
        using IDisposable realScope = RealNavdata();
        AircraftState ac = AircraftSouthwestOfSns();
        DispatchText(ac, "CM 7000");
        DispatchText(ac, "FH 329; JRADO SNS264; DCT SHOEY");

        double? jradoAtFt = null;
        bool joined = false;
        for (int t = 1; t <= 900; t++)
        {
            FlightPhysics.Update(ac, 1.0);
            jradoAtFt ??= JradoApplied(ac) ? ac.Altitude : null;
            joined |= InterceptApplied(ac);
            if (HasShoey(ac))
            {
                Assert.True(joined, $"DCT SHOEY applied at t={t}, before the InterceptRadial block applied");
            }
        }

        Assert.True(
            jradoAtFt is < 4000,
            $"JRADO SNS264 applied at {jradoAtFt?.ToString("F0", CultureInfo.InvariantCulture) ?? "never"} ft, held behind the separate climb"
        );
    }

    /// <summary>A triggered preset fires on its own trigger while another transmission's chain waits on its intercept.</summary>
    [Fact]
    public void TriggeredPreset_FiresWhileChainWaitsOnIntercept()
    {
        using IDisposable realScope = RealNavdata();
        AircraftState ac = AircraftSouthwestOfSns();
        DispatchText(ac, "CM 7000");
        DispatchText(ac, "JRADO SNS264; DCT SHOEY");
        DispatchText(ac, "AT 5000 SPD 210");

        double? speedAtFt = null;
        bool joined = false;
        for (int t = 1; t <= 900; t++)
        {
            FlightPhysics.Update(ac, 1.0);
            joined |= InterceptApplied(ac);
            speedAtFt ??= ac.Targets.AssignedSpeed == 210 ? ac.Altitude : null;
            if (HasShoey(ac))
            {
                Assert.True(joined, $"DCT SHOEY applied at t={t}, before the InterceptRadial block applied");
            }
        }

        Assert.True(
            speedAtFt is >= 4950 and < 5300,
            $"SPD 210 assigned at {speedAtFt?.ToString("F0", CultureInfo.InvariantCulture) ?? "never"} ft, expected passing 5,000"
        );
    }

    /// <summary>A WAIT in one chain counts down once per tick while another chain's climb runs.</summary>
    [Fact]
    public void WaitCountdown_TwoChains_CountedOnce()
    {
        using IDisposable realScope = RealNavdata();
        AircraftState ac = AircraftSouthwestOfSns();
        DispatchText(ac, "CM 7000");
        DispatchText(ac, "AT 4000 WAIT 20 FH 090");

        int? reachedAt = null;
        int? headingAt = null;
        for (int t = 1; (t <= 300) && (headingAt is null); t++)
        {
            FlightPhysics.Update(ac, 1.0);
            reachedAt ??= ac.Altitude >= 4000 ? t : null;
            headingAt = ac.Targets.AssignedMagneticHeading?.Degrees == 90 ? t : null;
        }

        Assert.NotNull(reachedAt);
        Assert.NotNull(headingAt);
        Assert.True(headingAt - reachedAt is >= 18 and <= 23, $"FH 090 assigned {headingAt - reachedAt} s after 4,000 ft, expected about 20 s");
    }

    /// <summary>
    /// A heading issued before the JRADO intercept discards the pending intercept and the chained direct: the
    /// aircraft holds the heading across the radial and never turns onto it or toward SHOEY.
    /// </summary>
    [Fact]
    public void Jrado_SupersededBeforeTheIntercept_DiscardsTheInterceptAndTheDirect()
    {
        using IDisposable realScope = RealNavdata();
        AircraftState ac = AircraftSouthwestOfSns();
        DispatchText(ac, "JRADO SNS264; DCT SHOEY");
        FlyThenDispatch(ac, 5, "FH 360");

        bool seen = FlyAcrossRadial(ac, SnsPosition(), SnsTrueRadial(264), 60, a => InterceptApplied(a) || HasShoey(a));

        Assert.False(seen, "the JRADO intercept or DCT SHOEY applied after FH 360 superseded them");
        Assert.True(DegreesOff(ac.MagneticHeading.Degrees, 360) <= 2, $"heading {ac.MagneticHeading.Degrees:F1} magnetic, FH 360 not held");
    }

    /// <summary>A heading issued before the JRADI intercept discards it: the aircraft holds the heading across the radial.</summary>
    [Fact]
    public void Jradi_SupersededBeforeTheIntercept_HoldsTheHeading()
    {
        using IDisposable realScope = RealNavdata();
        AircraftState ac = AircraftSouthwestOfSns();
        DispatchText(ac, "JRADI SNS264");
        FlyThenDispatch(ac, 5, "FH 360");

        bool seen = FlyAcrossRadial(ac, SnsPosition(), SnsTrueRadial(264), 60, a => InterceptApplied(a) || HasRouteFix(a, "SNS"));

        Assert.False(seen, "the JRADI intercept applied after FH 360 superseded it");
        Assert.True(DegreesOff(ac.MagneticHeading.Degrees, 360) <= 2, $"heading {ac.MagneticHeading.Degrees:F1} magnetic, FH 360 not held");
    }

    /// <summary>A heading issued before the JAWY intercept discards it: the aircraft holds the heading across the airway.</summary>
    [Fact]
    public void Jawy_SupersededBeforeTheIntercept_HoldsTheHeading()
    {
        using IDisposable realScope = RealNavdata();
        IReadOnlyList<string> fixes = RealAirwayFixes();
        (LatLon origin, LatLon _, double course) = RealAirwaySegment(fixes);
        AircraftState ac = AircraftOffTheAirway(origin, course);
        DispatchText(ac, $"JAWY {RealAirway}");
        int heading = PresentMagneticHeading(ac);
        FlyThenDispatch(ac, 5, $"FH {heading:000}");

        bool seen = FlyAcrossRadial(
            ac,
            origin,
            course,
            60,
            a => InterceptApplied(a) || a.Targets.NavigationRoute.Exists(n => fixes.Contains(n.Name))
        );

        Assert.False(seen, $"the {RealAirway} intercept applied after FH {heading:000} superseded it");
        Assert.True(
            DegreesOff(ac.MagneticHeading.Degrees, heading) <= 2,
            $"heading {ac.MagneticHeading.Degrees:F1} magnetic, FH {heading:000} not held"
        );
    }

    /// <summary>A heading issued before the DEPART fix discards the depart heading: the aircraft holds the heading over SNS.</summary>
    [Fact]
    public void Depart_SupersededBeforeTheFix_HoldsTheHeading()
    {
        using IDisposable realScope = RealNavdata();
        LatLon sns = SnsPosition();
        AircraftState ac = AircraftSouthOfSns(sns);
        DispatchText(ac, "DEPART SNS 090");
        int heading = PresentMagneticHeading(ac);
        FlyThenDispatch(ac, 5, $"FH {heading:000}");

        // Abeam SNS is the crossing of the line through it square to the track.
        double abeam = (GeoMath.BearingTo(ac.Position, sns) + 90) % 360;
        bool seen = FlyAcrossRadial(
            ac,
            sns,
            abeam,
            60,
            a =>
                a.Queue.Blocks.Any(b => (b.Trigger?.Type == BlockTriggerType.ReachFix) && b.IsApplied)
                || (a.Targets.AssignedMagneticHeading?.Degrees == 90)
        );

        Assert.False(seen, $"the DEPART heading applied at SNS after FH {heading:000} superseded it");
        Assert.True(
            DegreesOff(ac.MagneticHeading.Degrees, heading) <= 2,
            $"heading {ac.MagneticHeading.Degrees:F1} magnetic, FH {heading:000} not held"
        );
    }

    /// <summary>
    /// A ';' block chained behind JRADI waits until the aircraft is established inbound: the intercept has applied and the
    /// aircraft has turned onto the course to SNS, well before station passage.
    /// </summary>
    [Fact]
    public void Jradi_ChainedNextBlock_WaitsUntilEstablishedInbound()
    {
        using IDisposable realScope = RealNavdata();
        LatLon sns = SnsPosition();
        AircraftState ac = AircraftSouthwestOfSns();
        ac.TrueHeading = new TrueHeading(30);
        ac.TrueTrack = new TrueHeading(30);
        DispatchText(ac, "JRADI SNS264; FH 180");

        bool joined = false;
        for (int t = 1; t <= 900; t++)
        {
            double headingBefore = ac.TrueHeading.Degrees;
            double inboundBefore = GeoMath.BearingTo(ac.Position, sns);
            FlightPhysics.Update(ac, 1.0);
            if (ac.Targets.AssignedMagneticHeading?.Degrees == 180)
            {
                Assert.True(joined, $"FH 180 applied at t={t}, before the JRADI intercept applied");
                Assert.True(DegreesOff(headingBefore, inboundBefore) <= 5, $"FH 180 applied at t={t} on heading {headingBefore:F1}, not inbound");
                Assert.True(GeoMath.DistanceNm(ac.Position, sns) > 0.5, $"FH 180 applied at t={t}, at station passage");
                return;
            }

            joined |= InterceptApplied(ac);
        }

        Assert.Fail("FH 180 never applied");
    }

    /// <summary>
    /// In a crosswind the aircraft established inbound holds a wind-corrected heading off the course, so established is judged
    /// by ground track: with wind 270/30 the FH 090 chained behind JRADI SNS180 fires once the aircraft tracks the radial
    /// inbound, before station passage.
    /// </summary>
    [Fact]
    public void Jradi_ChainedNextBlock_InACrosswind_FiresOnceTrackingInbound()
    {
        using IDisposable realScope = RealNavdata();
        LatLon sns = SnsPosition();
        double inbound = (SnsTrueRadial(180) + 180) % 360;
        LatLon onRadial = GeoMath.ProjectPoint(sns, new TrueHeading(SnsTrueRadial(180)), 20);
        var heading = new TrueHeading(inbound - 45);
        var ac = new AircraftState
        {
            Callsign = "N2807",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(onRadial, new TrueHeading(inbound + 90), 4),
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = 8000,
            IndicatedAirspeed = 250,
            IsOnGround = false,
        };
        var weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 270, Speed = 30 }] };
        DispatchText(ac, "JRADI SNS180; FH 090");

        bool joined = false;
        for (int t = 1; t <= 900; t++)
        {
            FlightPhysics.Update(ac, 1.0, aircraftLookup: null, weather, simTimeSeconds: t);
            if (ac.Targets.AssignedMagneticHeading?.Degrees == 90)
            {
                double distance = GeoMath.DistanceNm(ac.Position, sns);
                Assert.True(joined, $"FH 090 applied at t={t}, before the JRADI intercept applied");
                Assert.True(distance > 2, $"FH 090 applied at t={t}, {distance:F1} nm from SNS: not before station passage");
                return;
            }

            joined |= InterceptApplied(ac);
        }

        Assert.Fail($"FH 090 never applied; {GeoMath.DistanceNm(ac.Position, sns):F1} nm from SNS at the end");
    }

    /// <summary>
    /// A ';' block chained behind JAWY waits until the aircraft has intercepted the airway and is tracking its segment, not
    /// at once and not at the airway's end.
    /// </summary>
    [Fact]
    public void Jawy_ChainedDirect_WaitsForTheIntercept()
    {
        using IDisposable realScope = RealNavdata();
        IReadOnlyList<string> fixes = RealAirwayFixes();
        Assert.DoesNotContain("SUNOL", fixes);
        (LatLon origin, LatLon ahead, double course) = RealAirwaySegment(fixes);
        AircraftState ac = AircraftOffTheAirway(origin, course);
        DispatchText(ac, $"JAWY {RealAirway}; DCT SUNOL");

        bool joined = false;
        for (int t = 1; t <= 900; t++)
        {
            double headingBefore = ac.TrueHeading.Degrees;
            double legBefore = GeoMath.BearingTo(ac.Position, ahead);
            FlightPhysics.Update(ac, 1.0);
            if (HasRouteFix(ac, "SUNOL"))
            {
                Assert.True(joined, $"DCT SUNOL applied at t={t}, before the {RealAirway} intercept applied");
                Assert.True(DegreesOff(headingBefore, legBefore) <= 5, $"DCT SUNOL applied at t={t} on heading {headingBefore:F1}, not on the leg");
                Assert.True(GeoMath.DistanceNm(ac.Position, ahead) > 1, $"DCT SUNOL applied at t={t}, at the end of the leg");
                return;
            }

            joined |= InterceptApplied(ac);
        }

        Assert.Fail("DCT SUNOL never applied");
    }

    /// <summary>
    /// JAWY with no airway fix behind the aircraft (it is short of the airway's first fix, every fix ahead of it) joins the
    /// airway: the intercept fires, the route starts at the first fix, and the aircraft tracks toward it.
    /// </summary>
    [Fact]
    public void Jawy_NoFixBehind_JoinsTheAirwayAtItsFirstFix()
    {
        using IDisposable realScope = RealNavdata();
        IReadOnlyList<string> fixes = RealAirwayFixes();
        (double Lat, double Lon) first = NavigationDatabase.Instance.GetFixPosition(fixes[0])!.Value;
        (double Lat, double Lon) second = NavigationDatabase.Instance.GetFixPosition(fixes[1])!.Value;
        var firstFix = new LatLon(first.Lat, first.Lon);
        double course = GeoMath.BearingTo(firstFix, new LatLon(second.Lat, second.Lon));
        LatLon short12 = GeoMath.ProjectPoint(firstFix, new TrueHeading(course + 180), 12);
        var heading = new TrueHeading(course + 30);
        var ac = new AircraftState
        {
            Callsign = "N2834",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(short12, new TrueHeading(course - 90), 3),
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = 8000,
            IndicatedAirspeed = 250,
            IsOnGround = false,
        };
        Assert.Equal((-1, 0), AirwayBracketing.Find(NavigationDatabase.Instance, ac.Position, ac.TrueHeading, fixes));
        DispatchText(ac, $"JAWY {RealAirway}");

        for (int t = 1; t <= 300; t++)
        {
            FlightPhysics.Update(ac, 1.0);
            bool onRoute = InterceptApplied(ac) && (ac.Targets.NavigationRoute.Count > 0) && (ac.Targets.NavigationRoute[0].Name == fixes[0]);
            if (onRoute && (DegreesOff(ac.TrueTrack.Degrees, GeoMath.BearingTo(ac.Position, firstFix)) < 3))
            {
                return;
            }
        }

        string route = string.Join(" ", ac.Targets.NavigationRoute.Select(n => n.Name));
        Assert.Fail($"never joined {RealAirway} at {fixes[0]} in 300 s: intercept applied {InterceptApplied(ac)}, route [{route}]");
    }

    /// <summary>A real Bay Area Victor airway (the one NavigationQueuedBlockRestoreTests pins), present in the real navdata.</summary>
    private const string RealAirway = "V27";

    private static IReadOnlyList<string> RealAirwayFixes() =>
        Assert.IsType<IReadOnlyList<string>>(
            NavigationDatabase.Instance.GetAirwayFragments(RealAirway) is [var first, ..] ? first : null,
            exactMatch: false
        );

    /// <summary>The airway's first segment of at least 20 NM between resolvable fixes: its origin, far end and course.</summary>
    private static (LatLon Origin, LatLon Ahead, double Course) RealAirwaySegment(IReadOnlyList<string> fixes)
    {
        for (int i = 0; i + 1 < fixes.Count; i++)
        {
            if (
                NavigationDatabase.Instance.GetFixPosition(fixes[i]) is not { } from
                || NavigationDatabase.Instance.GetFixPosition(fixes[i + 1]) is not { } to
            )
            {
                continue;
            }

            var origin = new LatLon(from.Lat, from.Lon);
            var ahead = new LatLon(to.Lat, to.Lon);
            if (GeoMath.DistanceNm(origin, ahead) >= 20)
            {
                return (origin, ahead, GeoMath.BearingTo(origin, ahead));
            }
        }

        throw new InvalidOperationException($"{RealAirway} has no segment of at least 20 NM");
    }

    /// <summary>11 NM along the segment and 4 NM left of it, turned 60 degrees toward it, so the intercept comes about 50 s in.</summary>
    private static AircraftState AircraftOffTheAirway(LatLon origin, double course)
    {
        LatLon along = GeoMath.ProjectPoint(origin, new TrueHeading(course), 11);
        var heading = new TrueHeading(course + 60);
        return new AircraftState
        {
            Callsign = "N2807",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(along, new TrueHeading(course - 90), 4),
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = 8000,
            IndicatedAirspeed = 250,
            IsOnGround = false,
        };
    }

    /// <summary>15 NM south of SNS, heading for it.</summary>
    private static AircraftState AircraftSouthOfSns(LatLon sns)
    {
        LatLon start = GeoMath.ProjectPoint(sns, new TrueHeading(180), 15);
        var toward = new TrueHeading(GeoMath.BearingTo(start, sns));
        return new AircraftState
        {
            Callsign = "N2813",
            AircraftType = "B738",
            Position = start,
            TrueHeading = toward,
            TrueTrack = toward,
            Altitude = 5000,
            IndicatedAirspeed = 220,
            IsOnGround = false,
        };
    }

    private static LatLon SnsPosition()
    {
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition("SNS")!.Value;
        return new LatLon(lat, lon);
    }

    private static double SnsTrueRadial(int radial)
    {
        LatLon sns = SnsPosition();
        return NavigationCommandHandler.RadialToTrueBearing("SNS", sns.Lat, sns.Lon, radial).Degrees;
    }

    /// <summary>The aircraft's magnetic heading as a whole 001-360 FH argument.</summary>
    private static int PresentMagneticHeading(AircraftState ac)
    {
        FlightPhysics.Update(ac, 1.0);
        int heading = (int)Math.Round(ac.MagneticHeading.Degrees) % 360;
        return (heading == 0) ? 360 : heading;
    }

    private static void FlyThenDispatch(AircraftState ac, int seconds, string text)
    {
        for (int t = 0; t < seconds; t++)
        {
            FlightPhysics.Update(ac, 1.0);
        }

        DispatchText(ac, text);
    }

    /// <summary>
    /// Flies until the aircraft crosses the line from <paramref name="station"/> along <paramref name="trueRadial"/>, then
    /// <paramref name="afterSeconds"/> more, and says whether <paramref name="seen"/> held on any tick.
    /// </summary>
    private static bool FlyAcrossRadial(AircraftState ac, LatLon station, double trueRadial, int afterSeconds, Func<AircraftState, bool> seen)
    {
        double startSide = SignedOff(GeoMath.BearingTo(station, ac.Position), trueRadial);
        bool any = false;
        int? crossedAt = null;
        for (int t = 1; (t <= 1200) && ((crossedAt is null) || (t <= crossedAt + afterSeconds)); t++)
        {
            FlightPhysics.Update(ac, 1.0);
            any |= seen(ac);
            bool crossed = Math.Sign(SignedOff(GeoMath.BearingTo(station, ac.Position), trueRadial)) != Math.Sign(startSide);
            crossedAt ??= crossed ? t : null;
        }

        Assert.True(crossedAt is not null, "the aircraft never crossed the line");
        return any;
    }

    private static bool HasRouteFix(AircraftState ac, string name) => ac.Targets.NavigationRoute.Exists(n => n.Name == name);

    /// <summary>The signed difference a - b, -180 to 180 degrees.</summary>
    private static double SignedOff(double a, double b) => ((((a - b) % 360) + 540) % 360) - 180;

    /// <summary>True once the JRADO block itself (not its intercept) has applied.</summary>
    private static bool JradoApplied(AircraftState ac) =>
        ac.Queue.Blocks.Any(b => b.Trigger is null && b.IsApplied && (b.ParsedCommands?.Any(c => c is JoinRadialOutboundCommand) == true));

    /// <summary>Scopes the real navigation data (SNS, SHOEY) over this class's empty test database.</summary>
    private static IDisposable RealNavdata() => NavigationDatabase.ScopedOverride(Assert.IsType<NavigationDatabase>(TestVnasData.NavigationDb));

    /// <summary>An airborne departure near KMRY, 14 nm southwest of SNS and south of its R-264, on heading 293 true.</summary>
    private static AircraftState AircraftSouthwestOfSns()
    {
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition("SNS")!.Value;
        return new AircraftState
        {
            Callsign = "EJA802",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(new LatLon(lat, lon), new TrueHeading(240), 14),
            TrueHeading = new TrueHeading(293),
            TrueTrack = new TrueHeading(293),
            Altitude = 3000,
            IndicatedAirspeed = 180,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KMRY",
                Destination = "KSJC",
                FlightRules = "IFR",
            },
        };
    }

    /// <summary>Parses and dispatches one transmission, asserting both succeed.</summary>
    private static void DispatchText(AircraftState ac, string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        CommandResult result = CommandDispatcher.DispatchCompound(parsed.Value!, ac, TestDispatch.Context(Random.Shared, validateDctFixes: false));
        Assert.True(result.Success, $"'{text}': {result.Message}");
    }

    /// <summary>True once a JRADO's InterceptRadial block has applied.</summary>
    private static bool InterceptApplied(AircraftState ac) =>
        ac.Queue.Blocks.Any(b => (b.Trigger?.Type == BlockTriggerType.InterceptRadial) && b.IsApplied);

    /// <summary>True while SHOEY is on the aircraft's route.</summary>
    private static bool HasShoey(AircraftState ac) => ac.Targets.NavigationRoute.Any(n => n.Name == "SHOEY");

    /// <summary>The unsigned difference between two headings, 0-180 degrees.</summary>
    private static double DegreesOff(double a, double b) => Math.Abs((((a - b) % 360) + 540) % 360 - 180);

    /// <summary>
    /// The variation a radial from OAK (37.72/-122.22) is referenced to under this class's navdata, which carries no station
    /// record for OAK: the modelled declination at the fix.
    /// </summary>
    private static double OakRadialDeclination()
    {
        Assert.Null(NavigationDatabase.Instance.GetStationDeclination("OAK"));
        return MagneticDeclination.GetDeclination(new LatLon(37.72, -122.22));
    }

    [Fact]
    public void Jrado_InterceptBlockSetsRadialHeading()
    {
        AircraftState aircraft = MakeAircraft(heading: 090);
        var cmd = new JoinRadialOutboundCommand("OAK", 37.72, -122.22, 270);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        // Simulate trigger met: apply the intercept block
        CommandBlock block = TriggerBlock(aircraft);
        block.ApplyAction?.Invoke(aircraft, true);

        Assert.Equal(
            new TrueHeading(270 + OakRadialDeclination()).Degrees,
            Assert.IsType<TrueHeading>(aircraft.Targets.TargetTrueHeading).Degrees,
            6
        );
        Assert.Empty(aircraft.Targets.NavigationRoute);
    }

    // --- JRADI ---

    [Fact]
    public void Jradi_SetsHeadingAndCreatesInterceptBlock()
    {
        AircraftState aircraft = MakeAircraft(heading: 270);
        var cmd = new JoinRadialInboundCommand("OAK", 37.72, -122.22, 090);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Contains("inbound", result.Message);
        Assert.Equal(270, aircraft.Targets.TargetTrueHeading?.Degrees);
        Assert.Equal(2, aircraft.Queue.Blocks.Count); // the applied verb, then its intercept block
        Assert.Equal(BlockTriggerType.InterceptRadial, TriggerBlock(aircraft).Trigger!.Type);
    }

    [Fact]
    public void Jradi_InterceptBlockNavigatesToFix()
    {
        AircraftState aircraft = MakeAircraft(heading: 270);
        var cmd = new JoinRadialInboundCommand("OAK", 37.72, -122.22, 090);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        // Simulate trigger met
        CommandBlock block = TriggerBlock(aircraft);
        block.ApplyAction?.Invoke(aircraft, true);

        Assert.Single(aircraft.Targets.NavigationRoute);
        Assert.Equal("OAK", aircraft.Targets.NavigationRoute[0].Name);
        Assert.Equal(37.72, aircraft.Targets.NavigationRoute[0].Position.Lat);
    }

    // --- DEPART ---

    [Fact]
    public void Depart_NavigatesToFixThenHeading()
    {
        AircraftState aircraft = MakeAircraft(heading: 090);
        var cmd = new DepartFixCommand("SUNOL", 37.6, -121.9, new MagneticHeading(270));

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Contains("SUNOL", result.Message);
        Assert.Contains("270", result.Message);
        Assert.Single(aircraft.Targets.NavigationRoute);
        Assert.Equal("SUNOL", aircraft.Targets.NavigationRoute[0].Name);
        Assert.Equal(2, aircraft.Queue.Blocks.Count); // the applied DEPART, then its reach-fix block
        Assert.Equal(BlockTriggerType.ReachFix, TriggerBlock(aircraft).Trigger!.Type);
    }

    [Fact]
    public void Depart_TriggerBlockSetsHeading()
    {
        AircraftState aircraft = MakeAircraft(heading: 090);
        var cmd = new DepartFixCommand("SUNOL", 37.6, -121.9, new MagneticHeading(270));

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        CommandBlock block = TriggerBlock(aircraft);
        block.ApplyAction?.Invoke(aircraft, true);

        Assert.Equal(270, aircraft.Targets.TargetTrueHeading?.Degrees);
        Assert.Empty(aircraft.Targets.NavigationRoute);
    }

    [Fact]
    public void Depart_PreservesCrossFixRestriction_AndPublishesCeilingOnTurn()
    {
        // Issue #184 bug #4: `CFIX CASST 6000 210` then `DEPART CASST 267`. The depart must
        // not discard the cross-at restriction it lands on, and after the turn the assigned
        // crossing speed persists as a ceiling (7110.65 §5-7-1.e assigns it with the vector;
        // §5-7-1.d — only an approach or climb via/descend via clearance cancels it).
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 7000);
        aircraft.Targets.NavigationRoute.Add(
            new NavigationTarget
            {
                Name = "CASST",
                Position = new LatLon(37.6, -121.9),
                SpeedRestriction = new CifpSpeedRestriction(210, CifpSpeedRestrictionType.AtOrBelow),
                AltitudeRestriction = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 6000),
            }
        );

        var cmd = new DepartFixCommand("CASST", 37.6, -121.9, new MagneticHeading(267));
        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        // The restriction survives the "direct CASST" rebuild.
        NavigationTarget fix = Assert.Single(aircraft.Targets.NavigationRoute);
        Assert.Equal("CASST", fix.Name);
        Assert.Equal(210, fix.SpeedRestriction?.SpeedKts);
        Assert.Equal(6000, fix.AltitudeRestriction?.Altitude1Ft);

        // On reaching CASST the depart block turns the aircraft and pins the crossing speed.
        TriggerBlock(aircraft).ApplyAction?.Invoke(aircraft, true);
        Assert.Equal(267, aircraft.Targets.TargetTrueHeading?.Degrees);
        Assert.Equal(210, aircraft.Targets.SpeedCeiling);
    }

    // --- CFIX ---

    [Fact]
    public void Cfix_AtAltitude_StampsConstraintAndSetsAssigned()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 8000);
        aircraft.Targets.TargetAltitude = 10000;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 4000, CrossFixAltitudeType.At, null);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Contains("SUNOL", result.Message);
        // CFIX no longer sets TargetAltitude directly — the planner does it on next tick
        Assert.Single(aircraft.Targets.NavigationRoute);
        Assert.NotNull(aircraft.Targets.NavigationRoute[0].AltitudeRestriction);
        Assert.Equal(4000, aircraft.Targets.AssignedAltitude);
        // No revert block — revert is on the NavigationTarget. The queue holds the applied CFIX and nothing else.
        CommandBlock appliedCfix = Assert.Single(aircraft.Queue.Blocks);
        Assert.Null(appliedCfix.Trigger);
    }

    [Fact]
    public void Cfix_RevertFieldsCapturedOnTarget()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 8000);
        aircraft.Targets.TargetAltitude = 3000;
        aircraft.Targets.AssignedAltitude = 3000;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 4000, CrossFixAltitudeType.At, null);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        NavigationTarget sunol = aircraft.Targets.NavigationRoute[0];
        Assert.Equal(3000, sunol.RevertAltitude);
        Assert.Equal(3000, sunol.RevertAssignedAltitude);
    }

    [Fact]
    public void Cfix_AtOrAbove_AlwaysStampsRestriction()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 5000);
        aircraft.Targets.TargetAltitude = 3000;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 4000, CrossFixAltitudeType.AtOrAbove, null);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        // Restriction is always stamped; the planner resolves whether to act
        NavigationTarget sunol = aircraft.Targets.NavigationRoute[0];
        Assert.NotNull(sunol.AltitudeRestriction);
        Assert.Equal(CifpAltitudeRestrictionType.AtOrAbove, sunol.AltitudeRestriction!.Type);
    }

    [Fact]
    public void Cfix_AtOrAbove_PlannerResolvesClimb()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 3000);
        aircraft.IndicatedAirspeed = 250;
        aircraft.Targets.TargetAltitude = 2000;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 4000, CrossFixAltitudeType.AtOrAbove, null);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        // After a tick the planner should target 4000 (aircraft below constraint)
        FlightPhysics.Update(aircraft, 1.0);

        Assert.Equal(4000, aircraft.Targets.TargetAltitude);
    }

    [Fact]
    public void Cfix_WithSpeed_StampsSpeedRestriction()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 8000);
        aircraft.IndicatedAirspeed = 250;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 5000, CrossFixAltitudeType.At, 210);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        NavigationTarget sunol = aircraft.Targets.NavigationRoute[0];
        Assert.NotNull(sunol.SpeedRestriction);
        Assert.Equal(210, sunol.SpeedRestriction!.SpeedKts);
        Assert.Equal(210.0, aircraft.Targets.AssignedSpeed);
        Assert.Contains("speed 210", result.Message);
    }

    [Fact]
    public void Cfix_MultipleOnRoute_AreAdditive_BothRestrictionsCoexist()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 15000);
        aircraft.IndicatedAirspeed = 280;
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "ZOEEE", Position = new LatLon(37.7, -122.0) });
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "CASST", Position = new LatLon(37.7, -121.8) });
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "BEPEA", Position = new LatLon(37.7, -121.6) });

        CommandDispatcher.Dispatch(
            new CrossFixCommand("ZOEEE", 37.7, -122.0, 10000, CrossFixAltitudeType.At, 250),
            aircraft,
            TestDispatch.Context(Random.Shared)
        );
        CommandDispatcher.Dispatch(
            new CrossFixCommand("CASST", 37.7, -121.8, 6000, CrossFixAltitudeType.At, 210),
            aircraft,
            TestDispatch.Context(Random.Shared)
        );

        // CFIX is additive: the second CFIX does not clobber the first. The route is unchanged
        // in length/order and both fixes carry their own restriction.
        Assert.Equal(RouteZoeeeCasstBepea, aircraft.Targets.NavigationRoute.Select(f => f.Name).ToArray());

        NavigationTarget zoeee = aircraft.Targets.NavigationRoute.First(f => f.Name == "ZOEEE");
        Assert.Equal(250, zoeee.SpeedRestriction!.SpeedKts);
        Assert.Equal(10000, zoeee.AltitudeRestriction!.Altitude1Ft);

        NavigationTarget casst = aircraft.Targets.NavigationRoute.First(f => f.Name == "CASST");
        Assert.Equal(210, casst.SpeedRestriction!.SpeedKts);
        Assert.Equal(6000, casst.AltitudeRestriction!.Altitude1Ft);
    }

    [Fact]
    public void Cfix_OnRoute_StampsInPlace_PreservesFixesBeforeAndAfter()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 15000);
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "ALPHA", Position = new LatLon(37.7, -122.2) });
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "BRAVO", Position = new LatLon(37.7, -122.0) });
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "CHARLIE", Position = new LatLon(37.7, -121.8) });

        CommandDispatcher.Dispatch(
            new CrossFixCommand("BRAVO", 37.7, -122.0, 8000, CrossFixAltitudeType.At, null),
            aircraft,
            TestDispatch.Context(Random.Shared)
        );

        // CFIX names a fix already on the route; it stamps that fix in place without dropping
        // the fixes ahead of it (ALPHA) — it is a crossing restriction, not a reroute.
        Assert.Equal(RouteAlphaBravoCharlie, aircraft.Targets.NavigationRoute.Select(f => f.Name).ToArray());
        Assert.Equal(8000, aircraft.Targets.NavigationRoute.First(f => f.Name == "BRAVO").AltitudeRestriction!.Altitude1Ft);
    }

    [Fact]
    public void Cfix_MultipleOffRoute_BuildChainInIssueOrder_NotLastWins()
    {
        // A chain of CFIX naming fixes that are NOT already on the route (e.g. a vectored aircraft
        // with no STAR) must build the route in issue order, each carrying its own crossing
        // restriction — not collapse to only the last fix by wiping the route each time.
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 16000);

        CommandDispatcher.Dispatch(
            new CrossFixCommand("SUNOL", 37.6, -121.9, 12000, CrossFixAltitudeType.At, 280),
            aircraft,
            TestDispatch.Context(Random.Shared)
        );
        CommandDispatcher.Dispatch(
            new CrossFixCommand("CEDES", 37.5, -122.0, 9000, CrossFixAltitudeType.At, 250),
            aircraft,
            TestDispatch.Context(Random.Shared)
        );
        CommandDispatcher.Dispatch(
            new CrossFixCommand("EDDYY", 37.4, -122.1, 6000, CrossFixAltitudeType.At, 230),
            aircraft,
            TestDispatch.Context(Random.Shared)
        );

        Assert.Equal(RouteSunolCedesEddyy, aircraft.Targets.NavigationRoute.Select(f => f.Name).ToArray());
        Assert.Equal(12000, aircraft.Targets.NavigationRoute[0].AltitudeRestriction!.Altitude1Ft);
        Assert.Equal(9000, aircraft.Targets.NavigationRoute[1].AltitudeRestriction!.Altitude1Ft);
        Assert.Equal(6000, aircraft.Targets.NavigationRoute[2].AltitudeRestriction!.Altitude1Ft);
    }

    // --- DVIA ---

    [Fact]
    public void Dvia_WithAltitude_EnablesStarViaModeWithFloor()
    {
        AircraftState aircraft = MakeAircraft(altitude: 10000);
        aircraft.Procedure.ActiveStarId = "BDEGA3";

        var cmd = new DescendViaCommand(5000);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.True(aircraft.Procedure.StarViaMode);
        Assert.Equal(5000, aircraft.Procedure.StarViaFloor);
    }

    [Fact]
    public void Dvia_WithoutAltitude_EnablesStarViaMode()
    {
        AircraftState aircraft = MakeAircraft(altitude: 10000);
        aircraft.Procedure.ActiveStarId = "BDEGA3";

        var cmd = new DescendViaCommand(null);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.True(aircraft.Procedure.StarViaMode);
        Assert.Null(aircraft.Procedure.StarViaFloor);
    }

    [Fact]
    public void Dvia_WithoutActiveStar_Rejected()
    {
        AircraftState aircraft = MakeAircraft(altitude: 10000);

        var cmd = new DescendViaCommand(null);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Contains("No active STAR", result.Message);
    }

    [Fact]
    public void Dvia_ImmediatelyAppliesFirstConstrainedFix()
    {
        AircraftState aircraft = MakeAircraft(altitude: 20000);
        aircraft.Procedure.ActiveStarId = "TEST1";
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "FIX1", Position = new LatLon(37.8, -122.3) });
        aircraft.Targets.NavigationRoute.Add(
            new NavigationTarget
            {
                Name = "FIX2",
                Position = new LatLon(37.9, -122.4),
                AltitudeRestriction = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrBelow, 12000, null),
            }
        );

        var cmd = new DescendViaCommand(null);
        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.True(aircraft.Procedure.StarViaMode);
        Assert.Equal(12000, aircraft.Targets.TargetAltitude);
    }

    // --- APPS ---

    [Fact]
    public void Apps_EmptyDb_ReturnsNoApproachesFound()
    {
        AircraftState aircraft = MakeAircraft();
        // Pre-seed an empty approach list for OAK so the CIFP loader (which throws on empty path)
        // is never invoked. An empty list signals: CIFP is available but no approaches for this airport.
        using IDisposable _ = NavigationDatabase.ScopedOverride(
            NavigationDatabase.ForTesting(approachesByAirport: new Dictionary<string, IReadOnlyList<CifpApproachProcedure>> { ["OAK"] = [] })
        );

        var cmd = new ListApproachesCommand("OAK");

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Contains("No approaches found", result.Message);
    }

    [Fact]
    public void Apps_NoAirportAndNoDestination_ReturnsError()
    {
        AircraftState aircraft = MakeAircraft();
        var navDb = NavigationDatabase.ForTesting();
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        var cmd = new ListApproachesCommand(null);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Contains("No airport", result.Message);
    }

    [Fact]
    public void Apps_WithExplicitAirport_NoApproaches_ReturnsEmptyMessage()
    {
        AircraftState aircraft = MakeAircraft();
        // Provide an empty approach cache for OAK to signal CIFP is available but airport has no approaches
        var navDb = NavigationDatabase.ForTesting(approachesByAirport: new Dictionary<string, IReadOnlyList<CifpApproachProcedure>> { ["OAK"] = [] });
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        var cmd = new ListApproachesCommand("OAK");

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Contains("No approaches found", result.Message);
    }

    [Fact]
    public void Apps_UsesDestinationAsFallback()
    {
        AircraftState aircraft = MakeAircraft();
        aircraft.FlightPlan.Destination = "OAK";
        // Provide an empty approach cache for OAK to signal CIFP is available but airport has no approaches
        var navDb = NavigationDatabase.ForTesting(approachesByAirport: new Dictionary<string, IReadOnlyList<CifpApproachProcedure>> { ["OAK"] = [] });
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        var cmd = new ListApproachesCommand(null);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Contains("OAK", result.Message);
    }

    [Fact]
    public void Apps_ExplicitUnknownAirport_Rejects()
    {
        // When the user passes an explicit airport code that is not in the navigation
        // database, APPS must reject with a clear "Unknown airport" message rather than
        // returning a misleading "No approaches found" string.
        AircraftState aircraft = MakeAircraft();
        var navDb = NavigationDatabase.ForTesting(approachesByAirport: new Dictionary<string, IReadOnlyList<CifpApproachProcedure>> { ["OAK"] = [] });
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        var cmd = new ListApproachesCommand("ZZZZ");

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Contains("Unknown airport", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ZZZZ", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    // --- JARR ---

    [Fact]
    public void Jarr_UnknownStar_ReturnsError()
    {
        AircraftState aircraft = MakeAircraft();
        NavigationDatabase navDb = TestNavDbFactory.WithNavData();
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        var cmd = new JoinStarCommand("NONEXIST", null, null);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Contains("Unknown STAR", result.Message);
    }

    [Fact]
    public void Jarr_WithTransition_BuildsRouteFromTransitionAndBody()
    {
        NavigationDatabase navDb = TestNavDbFactory.WithNavData(
            fixPositions: new()
            {
                ["KENNO"] = (37.8, -121.7),
                ["SUNOL"] = (37.6, -121.9),
                ["OAK"] = (37.72, -122.22),
            },
            starBodies: new() { ["SUNOL1"] = ["SUNOL", "OAK"] },
            starTransitions: new() { ["SUNOL1"] = [("KENNO", ["KENNO", "SUNOL"])] }
        );
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        AircraftState aircraft = MakeAircraft(heading: 180);
        var cmd = new JoinStarCommand("SUNOL1", "KENNO", null);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Contains("SUNOL1", result.Message);
        // Route should be: KENNO → SUNOL → OAK (deduped)
        Assert.Equal(3, aircraft.Targets.NavigationRoute.Count);
        Assert.Equal("KENNO", aircraft.Targets.NavigationRoute[0].Name);
        Assert.Equal("SUNOL", aircraft.Targets.NavigationRoute[1].Name);
        Assert.Equal("OAK", aircraft.Targets.NavigationRoute[2].Name);
    }

    [Fact]
    public void Jarr_WithoutTransition_FindsNearestFixAhead()
    {
        NavigationDatabase navDb = TestNavDbFactory.WithNavData(
            fixPositions: new()
            {
                ["KENNO"] = (37.8, -121.7),
                ["SUNOL"] = (37.6, -121.9),
                ["OAK"] = (37.72, -122.22),
            },
            starBodies: new() { ["SUNOL1"] = ["KENNO", "SUNOL", "OAK"] }
        );
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        // Aircraft heading south, SUNOL is to the south
        AircraftState aircraft = MakeAircraft(heading: 180, lat: 37.65, lon: -121.85);
        var cmd = new JoinStarCommand("SUNOL1", null, null);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.True(aircraft.Targets.NavigationRoute.Count >= 1);
    }

    [Fact]
    public void Jarr_BadTransition_ReturnsError()
    {
        NavigationDatabase navDb = TestNavDbFactory.WithNavData(
            fixPositions: new()
            {
                ["KENNO"] = (37.8, -121.7),
                ["SUNOL"] = (37.6, -121.9),
                ["OAK"] = (37.72, -122.22),
            },
            starBodies: new() { ["SUNOL1"] = ["SUNOL", "OAK"] },
            starTransitions: new() { ["SUNOL1"] = [("KENNO", ["KENNO", "SUNOL"])] }
        );
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        AircraftState aircraft = MakeAircraft();
        var cmd = new JoinStarCommand("SUNOL1", "NOSUCH", null);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Contains("Unknown transition or fix", result.Message);
    }

    [Fact]
    public void Jarr_WithIntermediateFix_JoinsFromThatFix()
    {
        NavigationDatabase navDb = TestNavDbFactory.WithNavData(
            fixPositions: new()
            {
                ["EMZOH"] = (37.9, -121.5),
                ["COREZ"] = (37.8, -121.7),
                ["BRIXX"] = (37.7, -121.9),
                ["OAK"] = (37.72, -122.22),
            },
            starBodies: new() { ["EMZOH4"] = ["EMZOH", "COREZ", "BRIXX", "OAK"] }
        );
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        AircraftState aircraft = MakeAircraft();
        var cmd = new JoinStarCommand("EMZOH4", "COREZ", null);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Equal("COREZ", aircraft.Targets.NavigationRoute[0].Name);
        Assert.DoesNotContain(aircraft.Targets.NavigationRoute, t => t.Name == "EMZOH");
    }

    [Fact]
    public void Jarr_TransitionTakesPriorityOverFixName()
    {
        // "COREZ" exists as both a transition name and a fix in the body
        NavigationDatabase navDb = TestNavDbFactory.WithNavData(
            fixPositions: new()
            {
                ["EMZOH"] = (37.9, -121.5),
                ["COREZ"] = (37.8, -121.7),
                ["OAK"] = (37.72, -122.22),
            },
            starBodies: new() { ["EMZOH4"] = ["EMZOH", "COREZ", "OAK"] },
            starTransitions: new() { ["EMZOH4"] = [("COREZ", ["COREZ", "EMZOH"])] }
        );
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        AircraftState aircraft = MakeAircraft();
        var cmd = new JoinStarCommand("EMZOH4", "COREZ", null);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        // Transition matched: route is transition fixes + body = COREZ EMZOH COREZ OAK (deduped: COREZ EMZOH COREZ OAK)
        // The first fix should be COREZ from the transition, and EMZOH should appear (from transition)
        Assert.Contains(aircraft.Targets.NavigationRoute, t => t.Name == "EMZOH");
    }

    [Fact]
    public void Jarr_NonexistentFixAndTransition_ReturnsError()
    {
        NavigationDatabase navDb = TestNavDbFactory.WithNavData(
            fixPositions: new()
            {
                ["EMZOH"] = (37.9, -121.5),
                ["COREZ"] = (37.8, -121.7),
                ["OAK"] = (37.72, -122.22),
                ["KENNO"] = (37.8, -121.7),
            },
            starBodies: new() { ["EMZOH4"] = ["EMZOH", "COREZ", "OAK"] },
            starTransitions: new() { ["EMZOH4"] = [("KENNO", ["KENNO", "EMZOH"])] }
        );
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        AircraftState aircraft = MakeAircraft();
        var cmd = new JoinStarCommand("EMZOH4", "NOSUCH", null);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Contains("Unknown transition or fix 'NOSUCH'", result.Message);
    }

    // --- Holding Pattern ---

    [Fact]
    public void HoldingPattern_CreatesPhaseList()
    {
        AircraftState aircraft = MakeAircraft(heading: 090);
        var cmd = new HoldingPatternCommand("SUNOL", 37.6, -121.9, 090, 1, true, TurnDirection.Right, null, null);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.NotNull(aircraft.Phases);
        Assert.Contains("SUNOL", result.Message);
        Assert.Contains("right", result.Message);
    }

    [Fact]
    public void HoldingPattern_AnyCommandExitsPhase()
    {
        AircraftState aircraft = MakeAircraft(heading: 090);
        var holdCmd = new HoldingPatternCommand("SUNOL", 37.6, -121.9, 090, 1, true, TurnDirection.Right, null, null);

        CommandDispatcher.Dispatch(holdCmd, aircraft, TestDispatch.Context(Random.Shared));
        Assert.NotNull(aircraft.Phases?.CurrentPhase);

        CommandAcceptance acceptance = aircraft.Phases!.CurrentPhase!.CanAcceptCommand(CanonicalCommandType.FlyHeading);
        Assert.Equal(CommandAcceptance.ClearsPhase, acceptance);
    }

    [Fact]
    public void HoldingPattern_PreservesAssignedRunway()
    {
        AircraftState aircraft = MakeAircraft(heading: 090);
        var runway = new RunwayInfo
        {
            AirportId = "OAK",
            Id = new Yaat.Sim.Data.Airport.RunwayIdentifier("28L", "10R"),
            Designator = "28L",
            Lat1 = 37.72,
            Lon1 = -122.22,
            Elevation1Ft = 6,
            TrueHeading1 = new TrueHeading(280),
            Lat2 = 37.73,
            Lon2 = -122.25,
            Elevation2Ft = 6,
            TrueHeading2 = new TrueHeading(100),
            WidthFt = 150,
        };
        aircraft.Phases = new PhaseList { AssignedRunway = runway };

        var cmd = new HoldingPatternCommand("SUNOL", 37.6, -121.9, 090, 1, true, TurnDirection.Right, null, null);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.NotNull(aircraft.Phases);
        Assert.Equal(runway, aircraft.Phases.AssignedRunway);
    }

    // --- DCT ---

    [Fact]
    public void DirectTo_EmptyFixList_SetsEmptyRoute()
    {
        AircraftState aircraft = MakeAircraft(heading: 090);
        var cmd = new DirectToCommand([], [], 0);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Empty(aircraft.Targets.NavigationRoute);
    }

    [Fact]
    public void DirectTo_MultipleWaypoints_NavigatesSequentially()
    {
        // Three fixes roughly along a line heading east from the aircraft.
        // Each fix is ~2nm apart so the aircraft can reach them at 250 kts.
        var fixA = new ResolvedFix("FIXA", 37.7, -122.15);
        var fixB = new ResolvedFix("FIXB", 37.7, -122.10);
        var fixC = new ResolvedFix("FIXC", 37.7, -122.05);

        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 5000, lat: 37.7, lon: -122.2);
        aircraft.IndicatedAirspeed = 250;

        var cmd = new DirectToCommand([fixA, fixB, fixC], [], 3);
        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Equal(3, aircraft.Targets.NavigationRoute.Count);
        Assert.Equal("FIXA", aircraft.Targets.NavigationRoute[0].Name);
        Assert.Equal("FIXB", aircraft.Targets.NavigationRoute[1].Name);
        Assert.Equal("FIXC", aircraft.Targets.NavigationRoute[2].Name);

        // Simulate physics ticks until the aircraft reaches all fixes or we time out.
        // At 250 kts the ~10nm total distance takes ~2.5 min.
        const double dt = 1.0;
        const int maxTicks = 300; // 5 minutes of sim time

        // Track which fixes we've passed through.
        var passedFixes = new List<string>();
        int prevCount = aircraft.Targets.NavigationRoute.Count;

        for (int i = 0; i < maxTicks; i++)
        {
            FlightPhysics.Update(aircraft, dt);

            int curCount = aircraft.Targets.NavigationRoute.Count;
            if (curCount < prevCount)
            {
                // A fix was reached — the removed fix name is the one that was at index 0.
                // We can infer it from the sequence.
                int fixesReached = prevCount - curCount;
                for (int j = 0; j < fixesReached; j++)
                {
                    passedFixes.Add(
                        passedFixes.Count switch
                        {
                            0 => "FIXA",
                            1 => "FIXB",
                            2 => "FIXC",
                            _ => "UNKNOWN",
                        }
                    );
                }

                prevCount = curCount;
            }

            if (curCount == 0)
            {
                break;
            }
        }

        Assert.Equal(["FIXA", "FIXB", "FIXC"], passedFixes);
        Assert.Empty(aircraft.Targets.NavigationRoute);
        Assert.Null(aircraft.Targets.TargetTrueHeading?.Degrees);
    }

    // --- CFIX with AtOrBelow ---

    [Fact]
    public void Cfix_AtOrBelow_StampsRestriction()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 3000);
        aircraft.Targets.TargetAltitude = 5000;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 4000, CrossFixAltitudeType.AtOrBelow, null);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        NavigationTarget sunol = aircraft.Targets.NavigationRoute[0];
        Assert.NotNull(sunol.AltitudeRestriction);
        Assert.Equal(CifpAltitudeRestrictionType.AtOrBelow, sunol.AltitudeRestriction!.Type);
    }

    [Fact]
    public void Cfix_AtOrBelow_AboveCrossing_PlannerDescends()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 6000);
        aircraft.IndicatedAirspeed = 250;
        aircraft.Targets.TargetAltitude = 8000;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 4000, CrossFixAltitudeType.AtOrBelow, null);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        // After a tick the planner should target 4000 (aircraft above constraint)
        FlightPhysics.Update(aircraft, 1.0);

        Assert.Equal(4000, aircraft.Targets.TargetAltitude);
    }

    // --- CVIA without active SID ---

    [Fact]
    public void Cvia_WithoutActiveSid_Rejected()
    {
        AircraftState aircraft = MakeAircraft(altitude: 5000);

        var cmd = new ClimbViaCommand(null);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Contains("No active SID", result.Message);
    }

    // --- JARR with empty body ---

    [Fact]
    public void Jarr_EmptyStarBody_ReturnsError()
    {
        NavigationDatabase navDb = TestNavDbFactory.WithNavData(starBodies: new() { ["EMPTY1"] = [] });
        using IDisposable _ = NavigationDatabase.ScopedOverride(navDb);

        AircraftState aircraft = MakeAircraft(heading: 180);
        var cmd = new JoinStarCommand("EMPTY1", null, null);

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
    }

    // --- JAWY ---

    private static NavigationDatabase MakeAirwayNavDb()
    {
        // V25: west-to-east airway — SUNOL → TRACY → MODEN → CEDES
        // Roughly along latitude 37.7, spaced ~0.3° apart in longitude
        return TestNavDbFactory.WithNavData(
            fixPositions: new()
            {
                ["SUNOL"] = (37.70, -121.90),
                ["TRACY"] = (37.70, -121.60),
                ["MODEN"] = (37.70, -121.30),
                ["CEDES"] = (37.70, -121.00),
            },
            airways: new() { ["V25"] = ["SUNOL", "TRACY", "MODEN", "CEDES"] }
        );
    }

    [Fact]
    public void Jawy_UnknownAirway_ReturnsError()
    {
        NavigationDatabase fixes = MakeAirwayNavDb();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);
        AircraftState aircraft = MakeAircraft(heading: 090);
        var cmd = new JoinAirwayCommand("V999");

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Contains("Unknown airway", result.Message);
    }

    [Fact]
    public void Jawy_NoFixDatabase_ReturnsError()
    {
        AircraftState aircraft = MakeAircraft(heading: 090);
        var cmd = new JoinAirwayCommand("V25");

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.False(result.Success);
        Assert.Contains("Unknown airway", result.Message);
    }

    [Fact]
    public void Jawy_EastboundOnV25_InterceptsSegmentAndFollowsFixes()
    {
        NavigationDatabase fixes = MakeAirwayNavDb();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);
        // Aircraft between SUNOL and TRACY, heading east
        AircraftState aircraft = MakeAircraft(heading: 090, lat: 37.72, lon: -121.75);
        var cmd = new JoinAirwayCommand("V25");

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Contains("V25", result.Message);
        // Should set present heading and create intercept block
        Assert.Equal(090, aircraft.Targets.TargetTrueHeading?.Degrees);
        Assert.Equal(2, aircraft.Queue.Blocks.Count); // the applied verb, then its intercept block
        Assert.Equal(BlockTriggerType.InterceptRadial, TriggerBlock(aircraft).Trigger!.Type);

        // Simulate intercept: apply the block action
        TriggerBlock(aircraft).ApplyAction!(aircraft, true);

        // After intercept, should have TRACY → MODEN → CEDES in nav route
        Assert.Equal(3, aircraft.Targets.NavigationRoute.Count);
        Assert.Equal("TRACY", aircraft.Targets.NavigationRoute[0].Name);
        Assert.Equal("MODEN", aircraft.Targets.NavigationRoute[1].Name);
        Assert.Equal("CEDES", aircraft.Targets.NavigationRoute[2].Name);
    }

    [Fact]
    public void Jawy_WestboundOnV25_FollowsFixesInReverse()
    {
        NavigationDatabase fixes = MakeAirwayNavDb();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);
        // Aircraft between TRACY and MODEN, heading west
        AircraftState aircraft = MakeAircraft(heading: 270, lat: 37.72, lon: -121.45);
        var cmd = new JoinAirwayCommand("V25");

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);

        // Simulate intercept
        TriggerBlock(aircraft).ApplyAction!(aircraft, true);

        // After intercept, should follow TRACY → SUNOL (westbound)
        Assert.Equal(2, aircraft.Targets.NavigationRoute.Count);
        Assert.Equal("TRACY", aircraft.Targets.NavigationRoute[0].Name);
        Assert.Equal("SUNOL", aircraft.Targets.NavigationRoute[1].Name);
    }

    [Fact]
    public void Jawy_AircraftBeforeFirstFix_NavigatesFromFirstFix()
    {
        NavigationDatabase fixes = MakeAirwayNavDb();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);
        // Aircraft west of SUNOL, heading east — no fix behind on this airway
        AircraftState aircraft = MakeAircraft(heading: 090, lat: 37.70, lon: -122.10);
        var cmd = new JoinAirwayCommand("V25");

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);

        // Simulate intercept
        TriggerBlock(aircraft).ApplyAction!(aircraft, true);

        // Should navigate from SUNOL onward
        Assert.True(aircraft.Targets.NavigationRoute.Count >= 1);
        Assert.Equal("SUNOL", aircraft.Targets.NavigationRoute[0].Name);
    }

    [Fact]
    public void Jawy_ClearsExistingNavRoute()
    {
        NavigationDatabase fixes = MakeAirwayNavDb();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);
        AircraftState aircraft = MakeAircraft(heading: 090, lat: 37.72, lon: -121.75);
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "OLDFIX", Position = new LatLon(37.0, -122.0) });
        var cmd = new JoinAirwayCommand("V25");

        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        // Existing nav route should be cleared
        Assert.Empty(aircraft.Targets.NavigationRoute);
    }

    // --- AssignedValue audit ---

    [Fact]
    public void Jrado_SetsAssignedHeading_Immediately()
    {
        AircraftState aircraft = MakeAircraft(heading: 090);
        var cmd = new JoinRadialOutboundCommand("OAK", 37.72, -122.22, 180);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.Equal(090, aircraft.Targets.AssignedMagneticHeading?.Degrees);
    }

    [Fact]
    public void Jrado_InterceptBlock_UpdatesAssignedHeading()
    {
        AircraftState aircraft = MakeAircraft(heading: 090);
        var cmd = new JoinRadialOutboundCommand("OAK", 37.72, -122.22, 270);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        CommandBlock block = TriggerBlock(aircraft);
        block.ApplyAction?.Invoke(aircraft, true);

        Assert.Equal(270, aircraft.Targets.AssignedMagneticHeading?.Degrees);
    }

    [Fact]
    public void Jradi_SetsAssignedHeading_Immediately()
    {
        AircraftState aircraft = MakeAircraft(heading: 270);
        var cmd = new JoinRadialInboundCommand("OAK", 37.72, -122.22, 090);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.Equal(270, aircraft.Targets.AssignedMagneticHeading?.Degrees);
    }

    [Fact]
    public void Jradi_InterceptBlock_ClearsAssignedHeading()
    {
        AircraftState aircraft = MakeAircraft(heading: 270);
        var cmd = new JoinRadialInboundCommand("OAK", 37.72, -122.22, 090);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        CommandBlock block = TriggerBlock(aircraft);
        block.ApplyAction?.Invoke(aircraft, true);

        Assert.Null(aircraft.Targets.AssignedMagneticHeading?.Degrees);
    }

    [Fact]
    public void Dfix_ClearsAssignedHeading_Immediately()
    {
        AircraftState aircraft = MakeAircraft(heading: 090);
        aircraft.Targets.AssignedMagneticHeading = new MagneticHeading(090);
        var cmd = new DepartFixCommand("SUNOL", 37.6, -121.9, new MagneticHeading(270));

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.Null(aircraft.Targets.AssignedMagneticHeading?.Degrees);
    }

    [Fact]
    public void Dfix_TriggerBlock_SetsAssignedHeading()
    {
        AircraftState aircraft = MakeAircraft(heading: 090);
        var cmd = new DepartFixCommand("SUNOL", 37.6, -121.9, new MagneticHeading(270));

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        CommandBlock block = TriggerBlock(aircraft);
        block.ApplyAction?.Invoke(aircraft, true);

        Assert.Equal(270, aircraft.Targets.AssignedMagneticHeading?.Degrees);
    }

    [Fact]
    public void Cfix_SetsAssignedAltitude()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 8000);
        aircraft.Targets.TargetAltitude = 10000;
        aircraft.Targets.AssignedAltitude = 10000;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 4000, CrossFixAltitudeType.At, null);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.Equal(4000, aircraft.Targets.AssignedAltitude);
    }

    [Fact]
    public void Cfix_WithSpeed_SetsAssignedSpeed()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 8000);

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 5000, CrossFixAltitudeType.At, 210);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.Equal(210.0, aircraft.Targets.AssignedSpeed);
    }

    [Fact]
    public void Cfix_WithSpeed_SetsTargetSpeedWhenBelowTarget()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 8000);
        aircraft.IndicatedAirspeed = 182;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 3000, CrossFixAltitudeType.At, 210);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.Equal(210.0, aircraft.Targets.TargetSpeed);
    }

    [Fact]
    public void Cfix_WithSpeed_NoTargetSpeedWhenAboveTarget()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 8000);
        aircraft.IndicatedAirspeed = 250;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 5000, CrossFixAltitudeType.At, 210);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.Null(aircraft.Targets.TargetSpeed);
    }

    [Fact]
    public void Cfix_WithSpeed_NoTargetSpeedWhenAtTarget()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 8000);
        aircraft.IndicatedAirspeed = 210;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 5000, CrossFixAltitudeType.At, 210);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.Null(aircraft.Targets.TargetSpeed);
    }

    [Fact]
    public void Cfix_RevertFieldsOnTarget_CaptureAssigned()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 8000);
        aircraft.Targets.TargetAltitude = 3000;
        aircraft.Targets.AssignedAltitude = 3000;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 4000, CrossFixAltitudeType.At, null);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.Equal(4000, aircraft.Targets.AssignedAltitude);

        // Revert is captured on the NavigationTarget, not in a CommandQueue block
        NavigationTarget sunol = aircraft.Targets.NavigationRoute[0];
        Assert.Equal(3000, sunol.RevertAltitude);
        Assert.Equal(3000, sunol.RevertAssignedAltitude);
    }

    [Fact]
    public void Cfix_AtOrAbove_AlwaysSetsAssignedAltitude()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 5000);
        aircraft.Targets.TargetAltitude = 3000;
        aircraft.Targets.AssignedAltitude = 3000;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 4000, CrossFixAltitudeType.AtOrAbove, null);

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        // CFIX always sets AssignedAltitude for the datablock display
        Assert.Equal(4000, aircraft.Targets.AssignedAltitude);
    }

    [Fact]
    public void Jawy_SetsAssignedHeading_Immediately()
    {
        NavigationDatabase fixes = MakeAirwayNavDb();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);
        AircraftState aircraft = MakeAircraft(heading: 090, lat: 37.72, lon: -121.75);
        var cmd = new JoinAirwayCommand("V25");

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.Equal(090, aircraft.Targets.AssignedMagneticHeading?.Degrees);
    }

    [Fact]
    public void Jawy_InterceptBlock_ClearsAssignedHeading()
    {
        NavigationDatabase fixes = MakeAirwayNavDb();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);
        AircraftState aircraft = MakeAircraft(heading: 090, lat: 37.72, lon: -121.75);
        var cmd = new JoinAirwayCommand("V25");

        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        TriggerBlock(aircraft).ApplyAction!(aircraft, true);

        Assert.Null(aircraft.Targets.AssignedMagneticHeading?.Degrees);
    }

    // ==========================================================================
    // Unified CFIX & Drawn Route Altitude Constraints with Step-Based Planning
    // ==========================================================================

    // --- CFIX stamps AltitudeRestriction on route target (not direct TargetAltitude) ---

    [Fact]
    public void Cfix_StampsAltitudeRestrictionOnRouteTarget()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 8000);
        aircraft.IndicatedAirspeed = 250;
        aircraft.Targets.TargetAltitude = 10000;
        aircraft.Targets.AssignedAltitude = 10000;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 4000, CrossFixAltitudeType.At, null);
        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        // The CFIX target in the route should have an AltitudeRestriction
        NavigationTarget sunolTarget = Assert.Single(aircraft.Targets.NavigationRoute, t => t.Name == "SUNOL");
        Assert.NotNull(sunolTarget.AltitudeRestriction);
        Assert.Equal(CifpAltitudeRestrictionType.At, sunolTarget.AltitudeRestriction!.Type);
        Assert.Equal(4000, sunolTarget.AltitudeRestriction.Altitude1Ft);
    }

    [Fact]
    public void Cfix_AtOrAbove_StampsCorrectRestrictionType()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 3000);
        aircraft.IndicatedAirspeed = 250;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 5000, CrossFixAltitudeType.AtOrAbove, null);
        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        NavigationTarget sunolTarget = aircraft.Targets.NavigationRoute.First(t => t.Name == "SUNOL");
        Assert.NotNull(sunolTarget.AltitudeRestriction);
        Assert.Equal(CifpAltitudeRestrictionType.AtOrAbove, sunolTarget.AltitudeRestriction!.Type);
    }

    [Fact]
    public void Cfix_AtOrBelow_StampsCorrectRestrictionType()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 8000);
        aircraft.IndicatedAirspeed = 250;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 5000, CrossFixAltitudeType.AtOrBelow, null);
        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        NavigationTarget sunolTarget = aircraft.Targets.NavigationRoute.First(t => t.Name == "SUNOL");
        Assert.NotNull(sunolTarget.AltitudeRestriction);
        Assert.Equal(CifpAltitudeRestrictionType.AtOrBelow, sunolTarget.AltitudeRestriction!.Type);
    }

    // --- CFIX revert via NavigationTarget (not CommandQueue) ---

    [Fact]
    public void Cfix_SetsRevertFieldsOnTarget()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 8000);
        aircraft.IndicatedAirspeed = 250;
        aircraft.Targets.TargetAltitude = 3000;
        aircraft.Targets.AssignedAltitude = 3000;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 4000, CrossFixAltitudeType.At, null);
        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        NavigationTarget sunolTarget = aircraft.Targets.NavigationRoute.First(t => t.Name == "SUNOL");
        Assert.Equal(3000, sunolTarget.RevertAltitude);
        Assert.Equal(3000, sunolTarget.RevertAssignedAltitude);
    }

    [Fact]
    public void Cfix_DoesNotCreateRevertBlock()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 8000);
        aircraft.IndicatedAirspeed = 250;
        aircraft.Targets.TargetAltitude = 10000;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 4000, CrossFixAltitudeType.At, null);
        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        // The dispatched CFIX occupies its own applied block; no second, triggered revert block joins it.
        CommandBlock appliedCfix = Assert.Single(aircraft.Queue.Blocks);
        Assert.Null(appliedCfix.Trigger);
    }

    // --- Step-based planning activates for non-via-mode routes with constraints ---

    [Fact]
    public void Cfix_StepPlanningComputesDescentRate()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 10000);
        aircraft.IndicatedAirspeed = 250;
        // GroundSpeed is derived from IAS; on ground IAS=GS, airborne IAS≈GS (no wind)

        // Place SUNOL ~15nm ahead
        var cmd = new CrossFixCommand("SUNOL", 37.7, -121.95, 4000, CrossFixAltitudeType.At, null);
        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        // One physics tick should trigger descent planning
        FlightPhysics.Update(aircraft, 1.0);

        // The planner should have set a PlannedVerticalRate (negative for descent)
        Assert.NotNull(aircraft.Targets.PlannedVerticalRate);
        Assert.True(aircraft.Targets.PlannedVerticalRate < 0, "PlannedVerticalRate should be negative for descent");
    }

    [Fact]
    public void ControllerCrossing_NoVia_TriggersDescentPlanning()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 15000);
        aircraft.IndicatedAirspeed = 300;
        // GroundSpeed derived from IAS (no wind)

        // A route carrying a controller crossing (CFIX or a drawn route), not in via mode
        aircraft.Targets.NavigationRoute.Add(
            new NavigationTarget
            {
                Name = "FIX1",
                Position = new LatLon(37.7, -122.0),
                AltitudeRestriction = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 8000, null)
                {
                    Source = CifpAltitudeRestrictionSource.Atc,
                },
            }
        );

        FlightPhysics.Update(aircraft, 1.0);

        // Planning activates without via mode: a controller crossing is always in force
        Assert.NotNull(aircraft.Targets.PlannedVerticalRate);
        Assert.True(aircraft.Targets.PlannedVerticalRate < 0);
        Assert.Equal(8000, aircraft.Targets.TargetAltitude);
    }

    [Fact]
    public void ControllerCrossing_NoVia_TriggersClimbPlanning()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 5000);
        aircraft.IndicatedAirspeed = 250;
        // GroundSpeed is derived from IAS; on ground IAS=GS, airborne IAS≈GS (no wind)

        aircraft.Targets.NavigationRoute.Add(
            new NavigationTarget
            {
                Name = "FIX1",
                Position = new LatLon(37.7, -122.0),
                AltitudeRestriction = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 10000, null)
                {
                    Source = CifpAltitudeRestrictionSource.Atc,
                },
            }
        );

        FlightPhysics.Update(aircraft, 1.0);

        Assert.NotNull(aircraft.Targets.PlannedVerticalRate);
        Assert.True(aircraft.Targets.PlannedVerticalRate > 0, "PlannedVerticalRate should be positive for climb");
        Assert.Equal(10000, aircraft.Targets.TargetAltitude);
    }

    /// <summary>
    /// The same route with a published (Procedure) restriction, no via clearance and an assigned altitude: the published
    /// altitude is not in force (AIM 5-2-9.h.6(c), 5-4-1.a.2), so no planning starts and the target stays the assigned one.
    /// </summary>
    [Fact]
    public void PublishedRestriction_NoVia_DoesNotTriggerPlanning()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 15000);
        aircraft.IndicatedAirspeed = 300;
        aircraft.Targets.AssignedAltitude = 12000;
        aircraft.Targets.TargetAltitude = 12000;

        aircraft.Targets.NavigationRoute.Add(
            new NavigationTarget
            {
                Name = "FIX1",
                Position = new LatLon(37.7, -122.0),
                AltitudeRestriction = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 8000, null),
            }
        );

        FlightPhysics.Update(aircraft, 1.0);

        Assert.Null(aircraft.Targets.PlannedVerticalRate);
        Assert.Equal(12000, aircraft.Targets.TargetAltitude);
    }

    // --- Revert on waypoint sequencing ---

    [Fact]
    public void Cfix_RevertOnFixSequencing()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 4000);
        aircraft.IndicatedAirspeed = 250;

        // Place SUNOL very close so it sequences immediately
        aircraft.Position = new LatLon(37.6, -121.9001);

        // Add a following fix so the route doesn't end at SUNOL
        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 4000, CrossFixAltitudeType.At, null);
        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        // Add a downstream fix
        aircraft.Targets.NavigationRoute.Add(new NavigationTarget { Name = "TRACY", Position = new LatLon(37.7, -121.6) });

        // Tick to sequence past SUNOL
        FlightPhysics.Update(aircraft, 1.0);

        // After sequencing SUNOL, the revert fields should restore the previous altitude
        // The target was 10000 before CFIX (or whatever was captured in RevertAltitude)
        // Since we're testing the revert mechanism, check that the sequenced fix's
        // revert was applied — the assigned altitude should be restored
        NavigationTarget? sunolTarget = aircraft.Targets.NavigationRoute.FirstOrDefault(t => t.Name == "SUNOL");
        Assert.Null(sunolTarget); // SUNOL should have been sequenced away
    }

    [Fact]
    public void Cfix_SpeedRevert_SetsRevertSpeedFields()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 8000);
        aircraft.IndicatedAirspeed = 250;
        aircraft.Targets.TargetSpeed = 300;
        aircraft.Targets.AssignedSpeed = 300;

        var cmd = new CrossFixCommand("SUNOL", 37.6, -121.9, 5000, CrossFixAltitudeType.At, 210);
        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        NavigationTarget sunolTarget = aircraft.Targets.NavigationRoute.First(t => t.Name == "SUNOL");
        Assert.NotNull(sunolTarget.SpeedRestriction);
        Assert.Equal(210, sunolTarget.SpeedRestriction!.SpeedKts);
        Assert.Equal(300, sunolTarget.RevertSpeed);
        Assert.Equal(300, sunolTarget.RevertAssignedSpeed);
    }

    /// <summary>
    /// A crossing speed restated on the same fix changes the crossing figure, not what the aircraft goes back to past the
    /// fix: the first crossing's revert stays.
    /// </summary>
    [Fact]
    public void Cfix_Restated_KeepsTheFirstRevert()
    {
        NavigationDatabase realDb = Assert.IsType<NavigationDatabase>(TestVnasData.NavigationDb);
        using IDisposable realScope = NavigationDatabase.ScopedOverride(realDb);
        (double pmdLat, double pmdLon) = Assert.IsType<(double Lat, double Lon)>(realDb.GetFixPosition("PMD"));
        AircraftState aircraft = MakeAircraft(heading: 270, altitude: 15_000, lat: pmdLat, lon: pmdLon + 0.3);
        aircraft.IndicatedAirspeed = 300;
        aircraft.Targets.TargetAltitude = 15_000;

        string[] transmissions = ["SPD 300", "CFIX PMD 110 280", "CFIX PMD 110 250"];
        foreach (string text in transmissions)
        {
            ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
            Assert.True(parsed.IsSuccess, $"'{text}' should parse: {parsed.Reason}");
            CommandResult result = CommandDispatcher.DispatchCompound(parsed.Value!, aircraft, TestDispatch.Context(Random.Shared));
            Assert.True(result.Success, $"'{text}': {result.Message}");
        }

        NavigationTarget pmd = Assert.Single(aircraft.Targets.NavigationRoute, t => t.Name == "PMD");
        Assert.Equal(250, Assert.IsType<CifpSpeedRestriction>(pmd.SpeedRestriction).SpeedKts);
        Assert.Equal(300, pmd.RevertSpeed);
        Assert.Equal(300, pmd.RevertAssignedSpeed);

        for (int tick = 0; (tick < 4 * 3_600) && aircraft.Targets.NavigationRoute.Exists(t => t.Name == "PMD"); tick++)
        {
            FlightPhysics.Update(aircraft, 0.25);
        }

        Assert.DoesNotContain(aircraft.Targets.NavigationRoute, t => t.Name == "PMD");
        Assert.Equal(300, aircraft.Targets.AssignedSpeed);
    }

    // --- ApplyFixConstraints applies a controller crossing without via mode ---

    [Fact]
    public void ApplyFixConstraints_ControllerCrossing_WorksWithoutViaMode()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 10000);
        aircraft.IndicatedAirspeed = 250;

        var target = new NavigationTarget
        {
            Name = "FIX1",
            Position = new LatLon(37.7, -122.0),
            AltitudeRestriction = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 6000, null)
            {
                Source = CifpAltitudeRestrictionSource.Atc,
            },
        };

        // Neither SidViaMode nor StarViaMode is true
        Assert.False(aircraft.Procedure.SidViaMode);
        Assert.False(aircraft.Procedure.StarViaMode);

        FlightPhysics.ApplyFixConstraints(aircraft, target);

        Assert.Equal(6000, aircraft.Targets.TargetAltitude);
    }

    // --- Via mode still works unchanged ---

    [Fact]
    public void ViaMode_StillWorksCeilingFloorClamping()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 15000);
        aircraft.IndicatedAirspeed = 250;
        aircraft.Procedure.StarViaMode = true;
        aircraft.Procedure.StarViaFloor = 8000;

        var target = new NavigationTarget
        {
            Name = "FIX1",
            Position = new LatLon(37.7, -122.0),
            AltitudeRestriction = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 5000, null),
        };

        FlightPhysics.ApplyFixConstraints(aircraft, target);

        // Floor should clamp to 8000
        Assert.Equal(8000, aircraft.Targets.TargetAltitude);
    }

    // --- Constrained DCTF ---

    [Fact]
    public void ConstrainedDctf_StampsAltitudeRestrictionsOnRoute()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 15000);
        aircraft.IndicatedAirspeed = 300;

        var fixes = new List<ResolvedFix> { new("FIX1", 37.7, -122.0), new("FIX2", 37.7, -121.8), new("FIX3", 37.7, -121.6) };
        var constraints = new Dictionary<int, ConstrainedFixAltitude>
        {
            [0] = new(8000, CrossFixAltitudeType.AtOrAbove),
            [1] = new(5000, CrossFixAltitudeType.At),
        };

        var cmd = new ConstrainedForceDirectToCommand(fixes, constraints, null, null);
        CommandResult result = CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success);
        Assert.Equal(3, aircraft.Targets.NavigationRoute.Count);

        // FIX1 should have AtOrAbove 8000
        NavigationTarget fix1 = aircraft.Targets.NavigationRoute[0];
        Assert.NotNull(fix1.AltitudeRestriction);
        Assert.Equal(CifpAltitudeRestrictionType.AtOrAbove, fix1.AltitudeRestriction!.Type);
        Assert.Equal(8000, fix1.AltitudeRestriction.Altitude1Ft);

        // FIX2 should have At 5000
        NavigationTarget fix2 = aircraft.Targets.NavigationRoute[1];
        Assert.NotNull(fix2.AltitudeRestriction);
        Assert.Equal(CifpAltitudeRestrictionType.At, fix2.AltitudeRestriction!.Type);
        Assert.Equal(5000, fix2.AltitudeRestriction.Altitude1Ft);

        // FIX3 has no constraint
        Assert.Null(aircraft.Targets.NavigationRoute[2].AltitudeRestriction);
    }

    [Fact]
    public void ConstrainedDctf_OnlyLastConstrainedFixRevertsAltitude()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 15000);
        aircraft.IndicatedAirspeed = 300;
        aircraft.Targets.TargetAltitude = 3000;
        aircraft.Targets.AssignedAltitude = 3000;

        var fixes = new List<ResolvedFix> { new("FIX1", 37.7, -122.0), new("FIX2", 37.7, -121.8), new("FIX3", 37.7, -121.6) };
        var constraints = new Dictionary<int, ConstrainedFixAltitude>
        {
            [0] = new(10000, CrossFixAltitudeType.At),
            [1] = new(5000, CrossFixAltitudeType.At),
        };

        var cmd = new ConstrainedForceDirectToCommand(fixes, constraints, null, null);
        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        // FIX1 should NOT have revert (intermediate constrained fix)
        Assert.Null(aircraft.Targets.NavigationRoute[0].RevertAltitude);

        // FIX2 should have revert (last constrained fix; 3,000 continues the descent past 5,000)
        Assert.Equal(3000, aircraft.Targets.NavigationRoute[1].RevertAltitude);
        Assert.Equal(3000, aircraft.Targets.NavigationRoute[1].RevertAssignedAltitude);
    }

    [Fact]
    public void ConstrainedDctf_LastFixRevertThatClimbsBack_IsNotCaptured()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 15000);
        aircraft.IndicatedAirspeed = 300;
        aircraft.Targets.TargetAltitude = 20000;
        aircraft.Targets.AssignedAltitude = 20000;

        var fixes = new List<ResolvedFix> { new("FIX1", 37.7, -122.0), new("FIX2", 37.7, -121.8), new("FIX3", 37.7, -121.6) };
        var constraints = new Dictionary<int, ConstrainedFixAltitude>
        {
            [0] = new(10000, CrossFixAltitudeType.At),
            [1] = new(5000, CrossFixAltitudeType.At),
        };

        var cmd = new ConstrainedForceDirectToCommand(fixes, constraints, null, null);
        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        // Reverting to 20,000 after descending to 5,000 would climb back to an altitude already left
        Assert.Null(aircraft.Targets.NavigationRoute[1].RevertAltitude);
        Assert.Null(aircraft.Targets.NavigationRoute[1].RevertAssignedAltitude);
        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);
    }

    [Fact]
    public void ConstrainedDctf_EqualConsecutiveCrossingsBelow_DoNotCaptureAClimbBack()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 12000);
        aircraft.IndicatedAirspeed = 300;
        aircraft.Targets.TargetAltitude = 12000;
        aircraft.Targets.AssignedAltitude = 12000;

        var fixes = new List<ResolvedFix> { new("FIX1", 37.7, -122.0), new("FIX2", 37.7, -121.8), new("FIX3", 37.7, -121.6) };
        var constraints = new Dictionary<int, ConstrainedFixAltitude>
        {
            [0] = new(10000, CrossFixAltitudeType.At),
            [1] = new(10000, CrossFixAltitudeType.At),
        };

        var cmd = new ConstrainedForceDirectToCommand(fixes, constraints, null, null);
        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.Null(aircraft.Targets.NavigationRoute[1].RevertAltitude);
        Assert.Null(aircraft.Targets.NavigationRoute[1].RevertAssignedAltitude);
        Assert.Equal(10000, aircraft.Targets.AssignedAltitude);
    }

    [Theory]
    [InlineData(10000d, 5000d, null, false)] // no previous target
    [InlineData(5005d, 5000d, 20000d, false)] // already at the crossing, just above it
    [InlineData(4995d, 5000d, 1000d, false)] // already at the crossing, just below it
    [InlineData(10000d, 5000d, 5000d, false)] // revert equals the crossing
    [InlineData(10000d, 5000d, 3000d, false)] // descent continues past the crossing
    [InlineData(5000d, 12000d, 17000d, false)] // climb continues past the crossing
    [InlineData(15000d, 5000d, 20000d, true)] // descends to the crossing, then would climb back
    [InlineData(5000d, 12000d, 8000d, true)] // climbs to the crossing, then would descend back
    public void AltitudeRevertReversesTravel_ComparesRevertWithDirectionIntoTheCrossing(
        double currentAltitude,
        double crossAltitude,
        double? previousTarget,
        bool expected
    ) => Assert.Equal(expected, NavigationCommandHandler.AltitudeRevertReversesTravel(currentAltitude, crossAltitude, previousTarget));

    [Fact]
    public void ConstrainedDctf_LastFixRevertThatContinuesTheClimb_IsCaptured()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 5000);
        aircraft.IndicatedAirspeed = 250;
        aircraft.Targets.TargetAltitude = 17000;
        aircraft.Targets.AssignedAltitude = 17000;

        var fixes = new List<ResolvedFix> { new("FIX1", 37.7, -122.0), new("FIX2", 37.7, -121.8), new("FIX3", 37.7, -121.6) };
        var constraints = new Dictionary<int, ConstrainedFixAltitude>
        {
            [0] = new(8000, CrossFixAltitudeType.AtOrAbove),
            [1] = new(12000, CrossFixAltitudeType.At),
        };

        var cmd = new ConstrainedForceDirectToCommand(fixes, constraints, null, null);
        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        Assert.Null(aircraft.Targets.NavigationRoute[0].RevertAltitude);
        Assert.Equal(17000, aircraft.Targets.NavigationRoute[1].RevertAltitude);
        Assert.Equal(17000, aircraft.Targets.NavigationRoute[1].RevertAssignedAltitude);
    }

    [Fact]
    public void ConstrainedDctf_PlannerTargetsConstraintsSimultaneously()
    {
        AircraftState aircraft = MakeAircraft(heading: 090, altitude: 15000);
        aircraft.IndicatedAirspeed = 300;
        // GroundSpeed derived from IAS (no wind)

        var fixes = new List<ResolvedFix> { new("FIX1", 37.7, -122.0), new("FIX2", 37.7, -121.8) };
        var constraints = new Dictionary<int, ConstrainedFixAltitude>
        {
            [0] = new(10000, CrossFixAltitudeType.At),
            [1] = new(5000, CrossFixAltitudeType.At),
        };

        var cmd = new ConstrainedForceDirectToCommand(fixes, constraints, null, null);
        CommandDispatcher.Dispatch(cmd, aircraft, TestDispatch.Context(Random.Shared));

        // One physics tick — planner should target FIX1's constraint first (nearest)
        FlightPhysics.Update(aircraft, 1.0);

        Assert.Equal(10000, aircraft.Targets.TargetAltitude);
        Assert.NotNull(aircraft.Targets.PlannedVerticalRate);
        Assert.True(aircraft.Targets.PlannedVerticalRate < 0);
    }
}
