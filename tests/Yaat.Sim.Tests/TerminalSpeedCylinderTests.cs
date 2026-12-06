using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Data.MilitaryRoutes;

namespace Yaat.Sim.Tests;

/// <summary>
/// YAAT-189: 14 CFR 91.117(b) caps an aircraft at 200 KIAS at or below 2,500 ft AGL within 4 NM of a Class C primary or a
/// towered (generic Class D) airport, unless ATC authorizes more. An arrival is slowed by a lead so it is at 200 on entering
/// the cylinder; a departure is held at 200 until out of it. Real navigation data, the real airspace fixture, and the
/// towered airports of the committed ZOA config: Sacramento (KSMF) is a Class C primary in the fixture, Monterey (KMRY) a
/// Class C field outside it, and Camarillo (KCMA) a ZLA tower that the ZOA config does not load.
/// </summary>
public sealed class TerminalSpeedCylinderTests
{
    private const double CapKts = 200;
    private const double Below10kKts = 250;
    private const double SnapKts = FlightPhysics.SpeedSnapMarginKts;
    private const double InsideNm = 3.9;
    private const double OutsideNm = 4.1;
    private const double BelowTopAglFt = 2_400;
    private const double AboveTopAglFt = 2_600;
    private const string ClassC = "KSMF";

    private static readonly Lazy<ToweredAirports> ZoaTowers = new(() =>
        ToweredAirports.From([TestArtccConfig.LoadZoa() ?? throw new InvalidOperationException("ZOA snapshot missing")])
    );

    private static readonly Lazy<TerminalSpeedCylinders> ZoaCylinders = new(() =>
        TerminalSpeedCylinders.Build(ZoaTowers.Value, AirspaceDatabase.Default, NavigationDatabase.Instance)
    );

    public TerminalSpeedCylinderTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static TerminalSpeedCylinders Cylinders => ZoaCylinders.Value;

    private static PhysicsTickOptions Options => PhysicsTickOptions.Default with { SpeedCylinders = Cylinders };

    private static LatLon Arp(string airport)
    {
        (double Lat, double Lon) arp = NavigationDatabase.Instance.GetAirportPosition(airport) ?? throw new InvalidOperationException(airport);
        return new LatLon(arp.Lat, arp.Lon);
    }

    private static double Elevation(string airport) =>
        NavigationDatabase.Instance.GetAirportElevation(airport) ?? throw new InvalidOperationException(airport);

    private static LatLon From(string airport, double bearingDeg, double distanceNm) =>
        GeoMath.ProjectPoint(Arp(airport), new TrueHeading(bearingDeg), distanceNm);

    private static AircraftState JetAt(LatLon position, double altitudeFt, double ias, double trackDeg) =>
        TypeAt("B738", position, altitudeFt, ias, trackDeg);

    private static AircraftState TypeAt(string type, LatLon position, double altitudeFt, double ias, double trackDeg)
    {
        var ac = new AircraftState
        {
            Callsign = "SWA189",
            AircraftType = type,
            Position = position,
            TrueHeading = new TrueHeading(trackDeg),
            TrueTrack = new TrueHeading(trackDeg),
            Altitude = altitudeFt,
            IndicatedAirspeed = ias,
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                HasFlightPlan = true,
                Departure = "KLAX",
                Destination = ClassC,
            },
        };
        ac.Targets.TargetTrueHeading = new TrueHeading(trackDeg);
        ac.Targets.TargetAltitude = altitudeFt;
        return ac;
    }

    /// <summary>A level jet 2 NM south of KSMF at 1,500 ft AGL, northbound at 200 KIAS: inside the Class C cylinder.</summary>
    private static AircraftState JetInsideClassC() => JetAt(From(ClassC, 180, 2.0), Elevation(ClassC) + 1_500, 200, 0);

    private static double Cap(AircraftState aircraft) => FlightPhysics.RegulatorySpeedLimit(aircraft, Cylinders);

    private static bool InCylinder(AircraftState aircraft) => Cylinders.Contains(aircraft.Position.Lat, aircraft.Position.Lon, aircraft.Altitude);

    private static void Send(AircraftState aircraft, string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, $"'{text}' should parse: {parsed.Reason}");
        CommandResult result = CommandDispatcher.DispatchCompound(parsed.Value!, aircraft, TestDispatch.Context(new SerializableRandom(1)));
        Assert.True(result.Success, $"{text}: {result.Message}");
    }

    /// <summary>Steps sub-tick by sub-tick with the ZOA cylinders until <paramref name="done"/> holds.</summary>
    private static void FlyUntil(AircraftState aircraft, Func<AircraftState, bool> done, double maxSeconds, Action<AircraftState> eachSubTick)
    {
        for (int i = 0; i < (int)(maxSeconds / 0.25); i++)
        {
            FlightPhysics.Update(aircraft, 0.25, null, null, 0, Options);
            eachSubTick(aircraft);
            if (done(aircraft))
            {
                return;
            }
        }

        Assert.Fail($"Not done within {maxSeconds} s: at {aircraft.Altitude:F0} ft, {aircraft.IndicatedAirspeed:F1} KIAS");
    }

    /// <summary>
    /// The first point within 3.5 NM of one of <paramref name="airports"/>, at or below 2,400 ft AGL, that
    /// <paramref name="wanted"/> accepts; null when none does.
    /// </summary>
    private static (LatLon Position, double AltitudeFt)? FindPoint(string[] airports, Func<LatLon, double, bool> wanted)
    {
        foreach (string airport in airports)
        {
            double elevation = Elevation(airport);
            for (double nm = 0.5; nm <= 3.5; nm += 0.5)
            {
                for (double bearing = 0; bearing < 360; bearing += 15)
                {
                    for (double agl = 300; agl <= BelowTopAglFt; agl += 300)
                    {
                        LatLon point = From(airport, bearing, nm);
                        if (wanted(point, elevation + agl))
                        {
                            return (point, elevation + agl);
                        }
                    }
                }
            }
        }

        return null;
    }

    private static bool InsideClassB(LatLon point, double altitudeFt) => AirspaceDatabase.Default.FindClassBContaining(point, altitudeFt).Any();

    private static double DistanceToNm(AircraftState aircraft, string airport) => GeoMath.DistanceNm(aircraft.Position, Arp(airport));

    [Fact]
    public void Row01_ArrivalLevelAboveTheTop_Inside4Nm_HasNoTerminalCap()
    {
        AircraftState ac = JetAt(From(ClassC, 180, InsideNm), Elevation(ClassC) + AboveTopAglFt, 250, 0);

        Assert.False(InCylinder(ac));
        Assert.Equal(Below10kKts, Cap(ac));
    }

    [Fact]
    public void Row02_ArrivalDescendingThroughTheTop_Inside4Nm_IsAt200WhenItEnters()
    {
        double top = Elevation(ClassC) + TerminalSpeedCylinders.HeightAglFt;
        AircraftState ac = JetAt(From(ClassC, 180, 3.5), Elevation(ClassC) + 4_500, 250, 0);
        ac.Targets.TargetAltitude = Elevation(ClassC) + 500;
        Assert.Equal(Below10kKts, Cap(ac));

        FlyUntil(ac, a => a.Altitude <= top, 240, _ => { });

        Assert.True(DistanceToNm(ac, ClassC) <= TerminalSpeedCylinders.RadiusNm, "premise: it entered through the top, inside 4 NM");
        Assert.True(ac.IndicatedAirspeed <= CapKts + SnapKts, $"entered the cylinder at {ac.IndicatedAirspeed:F1} KIAS");
        Assert.Equal(CapKts, Cap(ac));
    }

    [Fact]
    public void Row03_ArrivalBelowTheTop_CrossingTheEdgeInbound_IsAt200AtTheEdge()
    {
        AircraftState ac = JetAt(From(ClassC, 180, 10.0), Elevation(ClassC) + 2_000, 250, 0);
        Assert.Equal(Below10kKts, Cap(ac));

        FlyUntil(ac, a => DistanceToNm(a, ClassC) <= TerminalSpeedCylinders.RadiusNm, 300, _ => { });

        Assert.True(ac.IndicatedAirspeed <= CapKts + SnapKts, $"crossed the 4 NM edge at {ac.IndicatedAirspeed:F1} KIAS");
    }

    [Fact]
    public void Row04_Outside4Nm_At2400Agl_Is250()
    {
        AircraftState ac = JetAt(From(ClassC, 180, OutsideNm), Elevation(ClassC) + BelowTopAglFt, 250, 180);

        Assert.False(InCylinder(ac));
        Assert.True(InCylinder(JetAt(From(ClassC, 180, InsideNm), Elevation(ClassC) + BelowTopAglFt, 250, 180)), "premise: 3.9 NM is inside");
        Assert.Equal(Below10kKts, Cap(ac));
    }

    [Fact]
    public void Row05_UnderAClassBShelf_Is200AndTheTerminalCapAddsNothing()
    {
        (LatLon Position, double AltitudeFt)? found = FindPoint(
            ["KSQL", "KPAO", "KHWD", "KOAK"],
            (p, alt) => AirspaceDatabase.Default.IsUnderClassBShelf(p, alt) && Cylinders.Contains(p.Lat, p.Lon, alt)
        );
        Assert.True(found is not null, "premise: a cylinder point near SFO lies under a Class B shelf");
        AircraftState ac = JetAt(found.Value.Position, found.Value.AltitudeFt, 200, 0);

        Assert.Equal(CapKts, Cap(ac));
    }

    [Fact]
    public void Row06_InsideClassBAirspace_AtACylinderAirport_HasNoTerminalCap()
    {
        (LatLon Position, double AltitudeFt)? found = FindPoint(
            ["KSQL", "KPAO", "KHWD", "KOAK"],
            (p, alt) => InsideClassB(p, alt) && !AirspaceDatabase.Default.IsUnderClassBShelf(p, alt) && Cylinders.Cylinders.Any(c => c.Holds(p, alt))
        );
        Assert.True(found is not null, "premise: a cylinder point near SFO lies inside Class B airspace");
        AircraftState ac = JetAt(found.Value.Position, found.Value.AltitudeFt, 250, 0);

        Assert.False(InCylinder(ac));
        Assert.Equal(Below10kKts, Cap(ac));
    }

    [Fact]
    public void Row07_ClassDPointInsideClassC_HasNoTerminalCapFromTheD()
    {
        (LatLon Position, double AltitudeFt)? found = FindPoint(
            ["KRHV", "KHWD", "KCCR", "KLVK", "KPAO"],
            (p, alt) =>
                AirspaceDatabase.Default.FindContaining(p, alt).Any(v => v.Class == AirspaceClass.Charlie)
                && !InsideClassB(p, alt)
                && !AirspaceDatabase.Default.IsUnderClassBShelf(p, alt)
                && Cylinders.Cylinders.Any(c => !c.IsClassC && c.Holds(p, alt))
                && !Cylinders.Cylinders.Any(c => c.IsClassC && c.Holds(p, alt))
                && (StayingCutTrack(p, alt) is not null)
        );
        Assert.True(found is not null, "premise: a Class D cylinder point lies inside a Class C volume, on a track that stays cut");
        double track = StayingCutTrack(found.Value.Position, found.Value.AltitudeFt)!.Value;
        AircraftState ac = JetAt(found.Value.Position, found.Value.AltitudeFt, 250, track);

        Assert.False(InCylinder(ac));
        Assert.Equal(Below10kKts, Cap(ac));
    }

    [Fact]
    public void Row08_Departure_HeldAt200UntilOutOfTheCylinder_Then250()
    {
        // Reno, a Class C primary at 4,415 ft, where the climb schedule already asks for more than 200 kt below 2,500 ft AGL.
        double elevation = Elevation("KRNO");
        AircraftState ac = JetAt(From("KRNO", 0, 0.5), elevation + 500, 170, 340);
        ac.Targets.TargetAltitude = elevation + 6_000;
        double fastestInside = 0;
        double highestTargetInside = 0;

        FlyUntil(
            ac,
            a => !InCylinder(a),
            300,
            a =>
            {
                if (InCylinder(a))
                {
                    fastestInside = Math.Max(fastestInside, a.IndicatedAirspeed);
                    highestTargetInside = Math.Max(highestTargetInside, a.Targets.TargetSpeed ?? 0);
                }
            }
        );
        FlyUntil(ac, a => a.IndicatedAirspeed > CapKts + SnapKts, 120, _ => { });

        Assert.True(fastestInside <= CapKts + SnapKts, $"flew {fastestInside:F1} KIAS inside the cylinder");
        Assert.True(highestTargetInside > CapKts, $"premise: the auto schedule asked for more than 200 inside ({highestTargetInside:F0})");
        Assert.Equal(Below10kKts, Cap(ac));
    }

    [Fact]
    public void Row09_AtcSpeedAbove200_IsApproval_ButACeilingIsNot()
    {
        AircraftState ac = JetAt(From(ClassC, 180, 3.5), Elevation(ClassC) + 1_500, 200, 0);
        Send(ac, "SPD 250");
        FlyUntil(ac, a => a.IndicatedAirspeed >= 250 - SnapKts, 60, _ => { });
        Assert.True(InCylinder(ac), "premise: still inside the cylinder");
        Assert.Equal(Below10kKts, Cap(ac));

        Send(ac, "SPD 210");
        Assert.Equal(Below10kKts, Cap(ac));

        Send(ac, "SPD 230+");
        Assert.Equal(Below10kKts, Cap(ac));

        Send(ac, "SPD 180-");
        Assert.Equal(CapKts, Cap(ac));
    }

    /// <summary>
    /// YAAT-3515: a controller's crossing speed above 200 kt ahead is ATC approval to exceed 200 ("required by ATC"),
    /// as an explicit SPD above 200 is, even though a CFIX stamps it at-or-below: the pilot flies it as an exact speed.
    /// </summary>
    [Fact]
    public void CrossingSpeedAbove200AheadInside_IsApproval()
    {
        AircraftState ac = JetAt(From(ClassC, 180, 3.5), Elevation(ClassC) + 1_500, 200, 0);
        Send(ac, "CFIX SUNOL 090 230");
        Assert.True(InCylinder(ac), "premise: still inside the cylinder");
        Assert.Equal(Below10kKts, Cap(ac));
    }

    /// <summary>Past the fix the crossing's reverts restore the earlier speed state, so the approval ends with it.</summary>
    [Fact]
    public void CrossingSpeedPastTheFix_IsNotApproval()
    {
        (double Lat, double Lon) sunol = NavigationDatabase.Instance.GetFixPosition("SUNOL") ?? throw new InvalidOperationException("SUNOL");
        LatLon fix = new(sunol.Lat, sunol.Lon);
        AircraftState ac = JetAt(GeoMath.ProjectPoint(fix, new TrueHeading(270), 4.0), 9_000, 280, 90);
        Send(ac, "CFIX SUNOL 090 230");

        FlyUntil(ac, a => GeoMath.DistanceNm(a.Position, fix) > 1.0 && a.Position.Lon > fix.Lon, 180, _ => { });
        Assert.DoesNotContain(NavigationCommandHandler.EffectiveRoute(ac), FlightPhysics.IsControllerSetSpeed);

        ac.Position = From(ClassC, 180, 2.0);
        ac.Altitude = Elevation(ClassC) + 1_500;
        ac.Targets.TargetAltitude = ac.Altitude;
        Assert.Equal(CapKts, Cap(ac));
    }

    [Fact]
    public void Row10_AutoScheduleOrPublishedProcedureSpeed_IsCappedAt200()
    {
        AircraftState scheduled = JetInsideClassC();
        scheduled.Targets.TargetAltitude = scheduled.Altitude + 3_000;
        Assert.Equal(CapKts, Cap(scheduled));

        // A published "at or above 230" the procedure left as a floor, and its carried last-published-speed ceiling.
        AircraftState procedure = JetInsideClassC();
        procedure.Targets.SpeedFloor = 230;
        procedure.Targets.SpeedCeiling = 250;
        procedure.Procedure.LastProcedureSpeedKts = 230;
        Assert.False(procedure.Targets.HasExplicitSpeedCommand, "premise: no ATC speed");
        Assert.Equal(CapKts, Cap(procedure));
    }

    [Fact]
    public void Row11_ResumeNormalSpeedOrDeleteSpeedRestrictions_LeaveTheCap()
    {
        AircraftState resumed = JetInsideClassC();
        Send(resumed, "SPD 250");
        Send(resumed, "RNS");
        Assert.Equal(CapKts, Cap(resumed));

        AircraftState deleted = JetInsideClassC();
        Send(deleted, "SPD 250");
        Send(deleted, "DSR");
        Assert.Equal(CapKts, Cap(deleted));
    }

    [Fact]
    public void Row12_WaivedType_FliesItsMinimumSafeSpeed()
    {
        AircraftState ac = TypeAt("F16", From(ClassC, 180, 2.0), Elevation(ClassC) + 1_500, 250, 0);
        Assert.True(AircraftPerformance.IsSpeedLimitWaived("F16"), "premise: 91.117(d) waives the F-16");
        Assert.True(InCylinder(ac));

        Assert.Equal(Math.Max(CapKts, AircraftPerformance.MinimumSafeSpeedKts("F16")), Cap(ac));
    }

    [Fact]
    public void Row13_SpdnAndSmaxAreExempt_ButAMilitaryRouteIsNot()
    {
        AircraftState forced = JetInsideClassC();
        Send(forced, "SPDN 240");
        Assert.Equal(Below10kKts, Cap(forced));

        AircraftState max = JetInsideClassC();
        Send(max, "SMAX");
        Assert.Equal(Below10kKts, Cap(max));

        AircraftState onRoute = JetInsideClassC();
        onRoute.MilitaryRoute.Designator = "IR149";
        onRoute.MilitaryRoute.Kind = MilitaryRouteType.Ir;
        onRoute.MilitaryRoute.Status = MilitaryRouteStatus.Established;
        Assert.True(onRoute.MilitaryRoute.SpeedLimitWaived, "premise: on an IR route the 250 kt is waived");
        Assert.Equal(CapKts, Cap(onRoute));
    }

    [Fact]
    public void Row14_ClassCFieldOutsideTheFixture_IsAGenericClassD()
    {
        Assert.DoesNotContain(AirspaceDatabase.Default.Volumes, v => (v.Class == AirspaceClass.Charlie) && (v.IcaoId == "KMRY"));
        Assert.True(ZoaTowers.Value.IsTowered("KMRY"), "premise: the ZOA config gives Monterey a tower");
        AircraftState ac = JetAt(From("KMRY", 90, InsideNm), Elevation("KMRY") + BelowTopAglFt, 250, 0);

        Assert.True(InCylinder(ac));
        Assert.Equal(CapKts, Cap(ac));
    }

    [Fact]
    public void Row15_AirportOfAnArtccNotLoaded_HasNoCap()
    {
        Assert.False(ZoaTowers.Value.IsTowered("KCMA"), "premise: the ZOA config does not give Camarillo a tower");
        Assert.DoesNotContain(AirspaceDatabase.Default.Volumes, v => (v.Class == AirspaceClass.Charlie) && (v.IcaoId == "KCMA"));
        AircraftState ac = JetAt(From("KCMA", 90, InsideNm), Elevation("KCMA") + BelowTopAglFt, 250, 0);

        Assert.False(InCylinder(ac));
        Assert.Equal(Below10kKts, Cap(ac));
    }

    // ---- The lead's geometry, every cylinder, the cleared altitude, Mach and ATC approval ----------------------------

    /// <summary>A jet passing 5.4 NM abeam Monterey (KMRY) on a track that never enters the 4 NM circle gets no lead.</summary>
    [Fact]
    public void Lead_AbeamFlyBy_StaysAt250()
    {
        AircraftState ac = JetAt(From("KMRY", 90, 5.5), Elevation("KMRY") + 2_000, 250, 350);
        double slowest = ac.IndicatedAirspeed;

        FlyUntil(
            ac,
            a => (DistanceToNm(a, "KMRY") > 7.0) && (a.Position.Lat > Arp("KMRY").Lat),
            240,
            a => slowest = Math.Min(slowest, a.IndicatedAirspeed)
        );

        Assert.True(slowest >= Below10kKts - SnapKts, $"slowed to {slowest:F1} KIAS passing abeam");
    }

    /// <summary>Just outside the edge, tracking straight away from the airport: no lead.</summary>
    [Fact]
    public void Lead_TrackingAwayJustOutside_GetsNoLead()
    {
        AircraftState ac = JetAt(From(ClassC, 180, OutsideNm), Elevation(ClassC) + 2_000, 250, 180);

        Assert.Equal(Below10kKts, Cap(ac));
    }

    /// <summary>
    /// Just past Sacramento Executive's (KSAC) edge, bound for Mather (KMHR) 9.5 NM away, at 235 KIAS: the lead looks at
    /// every cylinder ahead, not only the nearest one (KSAC, behind it), so the jet is at 200 at Mather's edge.
    /// </summary>
    [Fact]
    public void Lead_JustPastOneCylinderTowardAnother_IsAt200AtTheSecondEdge()
    {
        Assert.True(ZoaTowers.Value.IsTowered("KSAC") && ZoaTowers.Value.IsTowered("KMHR"), "premise: both fields have a tower");
        double track = GeoMath.BearingTo(Arp("KSAC"), Arp("KMHR"));
        LatLon start = GeoMath.ProjectPoint(Arp("KSAC"), new TrueHeading(track), OutsideNm);
        AircraftState ac = JetAt(start, Elevation("KSAC") + 2_000, 235, track);

        FlyUntil(ac, a => DistanceToNm(a, "KMHR") <= TerminalSpeedCylinders.RadiusNm, 300, _ => { });

        Assert.True(ac.IndicatedAirspeed <= CapKts + SnapKts, $"reached Mather's edge at {ac.IndicatedAirspeed:F1} KIAS");
    }

    /// <summary>
    /// Descending over Sacramento Executive (KSAC), clear of any Class B shelf, toward a cleared 2,600 ft AGL, above the
    /// cylinder's top: the aircraft never enters,
    /// so no lead slows it however fast it is descending.
    /// </summary>
    [Fact]
    public void Lead_DescentClearedAboveTheTop_IsNotCapped()
    {
        double elevation = Elevation("KSAC");
        AircraftState ac = JetAt(From("KSAC", 90, 3.5), elevation + 3_700, 250, 270);
        ac.Targets.TargetAltitude = elevation + 2_600;
        ac.Targets.AssignedAltitude = elevation + 2_600;
        double tightest = double.MaxValue;
        string capped = "";

        FlyUntil(
            ac,
            a => Math.Abs(a.Altitude - (elevation + 2_600)) <= 10,
            120,
            a =>
            {
                double cap = (DistanceToNm(a, "KSAC") <= TerminalSpeedCylinders.RadiusNm) ? Cap(a) : double.MaxValue;
                if ((cap < tightest) && (cap < Below10kKts))
                {
                    capped =
                        $"capped {cap:F0} at {a.Altitude - elevation:F0} ft AGL, {DistanceToNm(a, "KSAC"):F2} NM, "
                        + $"{a.VerticalSpeed:F0} fpm, inside {InCylinder(a)}, "
                        + $"shelf {AirspaceDatabase.Default.IsUnderClassBShelf(a.Position, a.Altitude)}";
                }

                tightest = Math.Min(tightest, cap);
            }
        );

        Assert.True(DistanceToNm(ac, "KSAC") <= TerminalSpeedCylinders.RadiusNm, "premise: levelled over the field");
        Assert.True(tightest >= Below10kKts, capped);
    }

    /// <summary>A Mach handed over to an IAS keeps the assignment on the books, but a Mach is no ATC approval above 200.</summary>
    [Fact]
    public void MachHandedOverToIas_IsNotApproval()
    {
        AircraftState ac = JetAt(From(ClassC, 180, 30), 23_000, 290, 0);
        Send(ac, "MACH .68");
        FlightPhysics.Update(ac, 0.25, null, null, 0, Options);
        Assert.True(ac.Targets.TargetMach is null && ac.Targets.AssignedSpeed > CapKts, "premise: the Mach was handed over to an IAS");

        ac.Position = From(ClassC, 180, 2.0);
        ac.Altitude = Elevation(ClassC) + 1_500;
        ac.Targets.TargetAltitude = ac.Altitude;

        Assert.Equal(CapKts, Cap(ac));
    }

    /// <summary>
    /// An approach clearance captures the speed state and puts it back when the clearance is refused or the speed was
    /// restated in its transmission (FlightCommandHandler.AssignedSpeedState): a handed-over Mach comes back still marked
    /// as one, so it is still no approval above 200.
    /// </summary>
    [Fact]
    public void MachHandedOverToIas_RestoredAroundAClearance_IsStillNotApproval()
    {
        AircraftState ac = JetAt(From(ClassC, 180, 12), 9_000, 290, 0);
        Send(ac, "MACH .50");
        FlightPhysics.Update(ac, 0.25, null, null, 0, Options);
        Assert.True(ac.Targets.TargetMach is null && ac.Targets.AssignedSpeed > CapKts, "premise: the Mach was handed over to an IAS");

        var captured = FlightCommandHandler.AssignedSpeedState.Capture(ac);
        captured.Restore(ac);

        ac.Position = From(ClassC, 180, 2.0);
        ac.Altitude = Elevation(ClassC) + 1_500;
        ac.Targets.TargetAltitude = ac.Altitude;

        Assert.Equal(CapKts, Cap(ac));
    }

    [Fact]
    public void ScenarioPresetSpd230Inside_IsApproval()
    {
        AircraftState ac = JetInsideClassC();
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("SPD 230");
        CommandResult result = CommandDispatcher.DispatchCompound(
            parsed.Value!,
            ac,
            TestDispatch.Context(new SerializableRandom(1), isScenarioScripted: true)
        );
        Assert.True(result.Success, result.Message);
        Assert.False(ac.Targets.SpeedCommandIsControllerIssued, "premise: a scenario preset");

        Assert.Equal(Below10kKts, Cap(ac));
    }

    /// <summary>"Maintain present speed" is an SPD at the present IAS: above 200 it is ATC approval.</summary>
    [Fact]
    public void MaintainPresentSpeedAbove200_IsApproval()
    {
        AircraftState ac = JetAt(From(ClassC, 180, 2.0), Elevation(ClassC) + 1_500, 230, 0);
        Send(ac, $"SPD {ac.IndicatedAirspeed:F0}");

        Assert.Equal(Below10kKts, Cap(ac));
    }

    /// <summary>An SPD 230 issued before the cylinder is flown through it: no lead, no cap.</summary>
    [Fact]
    public void Spd230BeforeEntry_IsFlownThroughWithNoLead()
    {
        AircraftState ac = JetAt(From(ClassC, 180, 8.0), Elevation(ClassC) + 2_000, 230, 0);
        Send(ac, "SPD 230");
        double slowest = ac.IndicatedAirspeed;

        FlyUntil(ac, a => DistanceToNm(a, ClassC) <= 2.0, 300, a => slowest = Math.Min(slowest, a.IndicatedAirspeed));

        Assert.True(slowest >= 230 - SnapKts, $"slowed to {slowest:F1} KIAS through the edge");
    }

    /// <summary>
    /// Descending inside Sacramento's ring but above its top, tracking out: it would reach the top only after leaving the
    /// 4 NM circle, so it never enters and gets no lead.
    /// </summary>
    [Fact]
    public void Lead_DescentThatLeavesTheRingBeforeTheTop_GetsNoLead()
    {
        double top = Elevation(ClassC) + TerminalSpeedCylinders.HeightAglFt;
        AircraftState ac = JetAt(From(ClassC, 180, 3.0), top + 800, 250, 180);
        ac.Targets.TargetAltitude = Elevation(ClassC) + 1_500;
        ac.VerticalSpeed = -2_000;

        Assert.Equal(Below10kKts, Cap(ac));
    }

    /// <summary>
    /// The cut is judged where the aircraft would enter, not where it is: around a Class D next to a Class C ring, an
    /// approach from outside the Class C into a cut part of the cylinder gets no lead, and one from inside the Class C
    /// into an uncut part does. The first such approach found around the fields listed is used.
    /// </summary>
    [Fact]
    public void Lead_CutIsJudgedAtTheEntryPoint()
    {
        (LatLon Start, double Track, double Altitude)? intoCut = FindCutApproach(entryCut: true);
        (LatLon Start, double Track, double Altitude)? outOfCut = FindCutApproach(entryCut: false);
        Assert.True(intoCut is not null && outOfCut is not null, "premise: a Class D cylinder straddles a Class C boundary");

        Assert.Equal(Below10kKts, Cap(JetAt(intoCut.Value.Start, intoCut.Value.Altitude, 250, intoCut.Value.Track)));
        Assert.Equal(CapKts, Cap(JetAt(outOfCut.Value.Start, outOfCut.Value.Altitude, 250, outOfCut.Value.Track)));
    }

    private static readonly string[] CutFields = ["KMCC", "KHWD", "KRHV", "KCCR", "KSAC", "KMHR", "KLVK"];

    private static readonly double[] CutStartsNm = [5.5, 4.8];

    /// <summary>
    /// An approach to a Class D cylinder from 4.8 or 5.5 NM out, straight at a point of its edge on the near side and within
    /// 1.8 NM, whose entry point's cut is <paramref name="entryCut"/> and whose start point's is the opposite, with nothing
    /// else (a Class B shelf or airspace, another cylinder) deciding the cap at the start.
    /// </summary>
    private static (LatLon Start, double Track, double Altitude)? FindCutApproach(bool entryCut)
    {
        foreach (string airport in CutFields)
        {
            if (Cylinders.Cylinders.FirstOrDefault(c => !c.IsClassC && (GeoMath.DistanceNm(c.Centre, Arp(airport)) < 0.1)) is not { } d)
            {
                continue;
            }

            for (double agl = 1_000; agl <= BelowTopAglFt; agl += 200)
            {
                if (FindCutApproachAt(d, d.ElevationFtMsl + agl, entryCut) is { } found)
                {
                    return found;
                }
            }
        }

        return null;
    }

    private static (LatLon Start, double Track, double Altitude)? FindCutApproachAt(TerminalSpeedCylinder d, double alt, bool entryCut)
    {
        foreach (double startNm in CutStartsNm)
        {
            for (double bearing = 0; bearing < 360; bearing += 5)
            {
                LatLon start = GeoMath.ProjectPoint(d.Centre, new TrueHeading(bearing), startNm);
                bool clean = !AirspaceDatabase.Default.IsUnderClassBShelf(start, alt) && !InsideClassB(start, alt);
                if (!clean || Cylinders.Cylinders.Any(c => c.Holds(start, alt)) || (Cylinders.IsCut(d, start, alt) == entryCut))
                {
                    continue;
                }

                for (double offset = -20; offset <= 20; offset += 5)
                {
                    LatLon entry = GeoMath.ProjectPoint(d.Centre, new TrueHeading(bearing + offset), 3.95);
                    if ((GeoMath.DistanceNm(start, entry) <= 1.8) && (Cylinders.IsCut(d, entry, alt) == entryCut))
                    {
                        return (start, GeoMath.BearingTo(start, entry), alt);
                    }
                }
            }
        }

        return null;
    }

    /// <summary>An arrival about 40 degrees off the bearing to Sacramento whose track does cross the circle is at 200 there.</summary>
    [Fact]
    public void Lead_ObliqueArrival_IsAt200WhereItEnters()
    {
        AircraftState ac = JetAt(From(ClassC, 180, 6.0), Elevation(ClassC) + 2_000, 250, 40);
        Assert.Equal(Below10kKts, Cap(ac));

        FlyUntil(ac, a => DistanceToNm(a, ClassC) <= TerminalSpeedCylinders.RadiusNm, 300, _ => { });

        Assert.True(ac.IndicatedAirspeed <= CapKts + SnapKts, $"entered at {ac.IndicatedAirspeed:F1} KIAS");
    }

    /// <summary>
    /// A Mach replaced by a crossing speed comes back past the fix as an IAS low down (RestoreMachPastFix): still marked as
    /// a Mach, so it is no approval above 200.
    /// </summary>
    [Fact]
    public void MachRestoredPastAFix_IsNotApproval()
    {
        (double Lat, double Lon) sunol = NavigationDatabase.Instance.GetFixPosition("SUNOL") ?? throw new InvalidOperationException("SUNOL");
        LatLon fix = new(sunol.Lat, sunol.Lon);
        AircraftState ac = JetAt(GeoMath.ProjectPoint(fix, new TrueHeading(270), 4.0), 9_000, 280, 90);
        Send(ac, "MACH .50");
        Send(ac, "CFIX SUNOL 090 230");

        FlyUntil(ac, a => GeoMath.DistanceNm(a.Position, fix) > 1.0 && a.Position.Lon > fix.Lon, 180, _ => { });
        Assert.True(
            ac.Targets.TargetMach is null && ac.Targets.AssignedSpeed > CapKts,
            $"premise: the Mach came back as an IAS (Mach {ac.Targets.TargetMach}, assigned {ac.Targets.AssignedSpeed}, "
                + $"target {ac.Targets.TargetSpeed}, explicit {ac.Targets.HasExplicitSpeedCommand}, alt {ac.Altitude:F0})"
        );
        Assert.True(ac.Targets.AssignedSpeedFromMach, "the restored IAS is still a Mach");

        ac.Position = From(ClassC, 180, 2.0);
        ac.Altitude = Elevation(ClassC) + 1_500;
        ac.Targets.TargetAltitude = ac.Altitude;
        Assert.Equal(CapKts, Cap(ac));
    }

    /// <summary>The Mach mark survives a snapshot, and a snapshot written before it existed restores it false.</summary>
    [Fact]
    public void AssignedSpeedFromMach_RoundTripsThroughASnapshot()
    {
        var targets = new ControlTargets { AssignedSpeed = 280, AssignedSpeedFromMach = true };
        string json = System.Text.Json.JsonSerializer.Serialize(targets.ToSnapshot());
        var restored = new ControlTargets();
        ControlTargets.RestoreFrom(System.Text.Json.JsonSerializer.Deserialize<Yaat.Sim.Simulation.Snapshots.ControlTargetsDto>(json)!, restored);
        Assert.True(restored.AssignedSpeedFromMach);
        Assert.Equal(280, restored.AssignedSpeed);

        string old = json.Replace("\"AssignedSpeedFromMach\":true,", "").Replace(",\"AssignedSpeedFromMach\":true", "");
        Assert.DoesNotContain("AssignedSpeedFromMach", old);
        var fromOld = new ControlTargets();
        ControlTargets.RestoreFrom(System.Text.Json.JsonSerializer.Deserialize<Yaat.Sim.Simulation.Snapshots.ControlTargetsDto>(old)!, fromOld);
        Assert.False(fromOld.AssignedSpeedFromMach);
    }

    /// <summary>
    /// A Mach handed over to an IAS and then replaced by a crossing speed waits on the fix as the plain revert and comes back
    /// past it still marked as a Mach: inside a cylinder below 2,500 ft AGL it is no approval above 200.
    /// </summary>
    [Fact]
    public void MachHandedOverThenCrossingSpeed_RevertPastTheFix_IsNotApproval()
    {
        LatLon fix = Sunol();
        AircraftState ac = JetHandedOverWestOf(fix);
        Send(ac, "CFIX SUNOL 090 230");

        AssertRevertPastTheFixIsNotApproval(ac, fix);
    }

    /// <summary>The same through a constrained direct-to's speed: its plain revert carries the Mach mark past the fix.</summary>
    [Fact]
    public void MachHandedOverThenConstrainedDirectSpeed_RevertPastTheFix_IsNotApproval()
    {
        LatLon fix = Sunol();
        AircraftState ac = JetHandedOverWestOf(fix);
        CommandResult result = CommandDispatcher.Dispatch(
            SpeedEnvelopeRefusalTests.ConstrainedDirectToSunol(9_000, 230),
            ac,
            TestDispatch.Context(new SerializableRandom(1))
        );
        Assert.True(result.Success, result.Message);

        AssertRevertPastTheFixIsNotApproval(ac, fix);
    }

    /// <summary>A snapshot taken while the handed-over Mach waits on the fix keeps its mark: restored, it is still no approval.</summary>
    [Fact]
    public void MachHandedOverRevertWaitingOnTheFix_RestoredFromASnapshot_IsNotApproval()
    {
        LatLon fix = Sunol();
        AircraftState ac = JetHandedOverWestOf(fix);
        Send(ac, "CFIX SUNOL 090 230");
        string json = System.Text.Json.JsonSerializer.Serialize(ac.Targets.ToSnapshot());
        ControlTargets.RestoreFrom(System.Text.Json.JsonSerializer.Deserialize<Yaat.Sim.Simulation.Snapshots.ControlTargetsDto>(json)!, ac.Targets);

        AssertRevertPastTheFixIsNotApproval(ac, fix);
    }

    private static LatLon Sunol()
    {
        (double Lat, double Lon) sunol = NavigationDatabase.Instance.GetFixPosition("SUNOL") ?? throw new InvalidOperationException("SUNOL");
        return new LatLon(sunol.Lat, sunol.Lon);
    }

    /// <summary>A jet 4 NM west of <paramref name="fix"/> at FL230, eastbound, whose MACH .68 one tick handed over to an IAS.</summary>
    private static AircraftState JetHandedOverWestOf(LatLon fix)
    {
        AircraftState ac = JetAt(GeoMath.ProjectPoint(fix, new TrueHeading(270), 4.0), 23_000, 290, 90);
        Send(ac, "MACH .68");
        FlightPhysics.Update(ac, 0.25, null, null, 0, Options);
        Assert.True(
            (ac.Targets.TargetMach is null) && ac.Targets.AssignedSpeedFromMach && (ac.Targets.AssignedSpeed > CapKts),
            "premise: the Mach was handed over to an IAS assignment above 200"
        );
        return ac;
    }

    private static void AssertRevertPastTheFixIsNotApproval(AircraftState ac, LatLon fix)
    {
        Assert.True(
            ac.Targets.NavigationRoute.Exists(f => f.RevertAssignedSpeed > CapKts),
            "premise: the handed-over speed waits on the fix as a plain revert"
        );

        FlyUntil(ac, a => (GeoMath.DistanceNm(a.Position, fix) > 1.0) && (a.Position.Lon > fix.Lon), 180, _ => { });
        Assert.True(
            (ac.Targets.TargetMach is null) && (ac.Targets.AssignedSpeed > CapKts),
            $"premise: the handed-over speed came back past the fix (assigned {ac.Targets.AssignedSpeed}, Mach {ac.Targets.TargetMach})"
        );

        ac.Position = From(ClassC, 180, 2.0);
        ac.Altitude = Elevation(ClassC) + 1_500;
        ac.Targets.TargetAltitude = ac.Altitude;
        Assert.Equal(CapKts, Cap(ac));
    }

    private static readonly string[] LeaveCutFields = ["KRHV", "KHWD", "KSAC", "KMHR", "KMCC", "KPAO", "KCCR", "KLVK"];

    /// <summary>
    /// Inside a Class D ring and inside the Class C that cuts it, level below the D's top, on a track that leaves the C
    /// 2.5 to 3.5 NM ahead into the uncut D: it is at 200 by the time it is out of the C.
    /// </summary>
    [Fact]
    public void Lead_LeavingTheCutLaterally_IsAt200WhenItLeaves()
    {
        (TerminalSpeedCylinder D, LatLon Start, double Track, double Altitude)? found = FindLateralCutExit();
        Assert.True(found is not null, "premise: a level track inside a Class D ring leaves a Class C into the uncut D");
        (TerminalSpeedCylinder d, LatLon start, double track, double altitude) = found.Value;
        AircraftState ac = JetAt(start, altitude, 250, track);
        Assert.False(InCylinder(ac), "premise: it starts in the cut");

        FlyUntil(ac, a => !Cylinders.IsCut(d, a.Position, a.Altitude), 120, _ => { });

        Assert.True(d.Holds(ac.Position, ac.Altitude), "premise: it left the Class C inside the Class D ring");
        Assert.True(ac.IndicatedAirspeed <= CapKts + SnapKts, $"left the Class C at {ac.IndicatedAirspeed:F1} KIAS ({d.AirportId})");
    }

    /// <summary>
    /// The same lateral exit at 227 KIAS, level, so the speed it would fly uncapped is its IAS: the B738's lead window
    /// (1.1 x 27 kt at its 2 kt/s, 14.85 s) falls just under a 5 s sample of the cut-exit search. The lead starts by the
    /// last sample still cut, never after the first uncut one, so it is at 200 by the time it is out of the C.
    /// </summary>
    [Fact]
    public void Lead_LeavingTheCutLaterallyWithAWindowJustUnderASample_IsAt200WhenItLeaves()
    {
        (TerminalSpeedCylinder D, LatLon Start, double Track, double Altitude)? found = FindLateralCutExit();
        Assert.True(found is not null, "premise: a level track inside a Class D ring leaves a Class C into the uncut D");
        (TerminalSpeedCylinder d, LatLon start, double track, double altitude) = found.Value;
        AircraftState ac = JetAt(start, altitude, 227, track);
        Assert.False(InCylinder(ac), "premise: it starts in the cut");

        FlyUntil(ac, a => !Cylinders.IsCut(d, a.Position, a.Altitude), 120, _ => { });

        Assert.True(d.Holds(ac.Position, ac.Altitude), "premise: it left the Class C inside the Class D ring");
        Assert.True(ac.IndicatedAirspeed <= CapKts + 0.5, $"left the Class C at {ac.IndicatedAirspeed:F1} KIAS ({d.AirportId})");
    }

    /// <summary>
    /// Inside a Class D ring and inside the Class C that cuts it vertically (above the C's floor, below the D's top),
    /// descending below the C's floor inside the ring: it is at 200 by the time it is below the floor.
    /// </summary>
    [Fact]
    public void Lead_DescendingBelowTheCuttingFloor_IsAt200WhenBelowIt()
    {
        (TerminalSpeedCylinder D, LatLon Start, double Track, double Altitude)? found = FindFloorCutExit();
        Assert.True(found is not null, "premise: a Class C floor cuts a Class D ring above a track that stays in it");
        (TerminalSpeedCylinder d, LatLon start, double track, double altitude) = found.Value;
        AircraftState ac = JetAt(start, altitude, 250, track);
        ac.Targets.TargetAltitude = d.ElevationFtMsl + 600;
        Assert.False(InCylinder(ac), "premise: it starts in the cut");

        FlyUntil(ac, a => !Cylinders.IsCut(d, a.Position, a.Altitude), 120, _ => { });

        Assert.True(d.Holds(ac.Position, ac.Altitude), "premise: it descended out of the Class C inside the Class D ring");
        Assert.True(ac.IndicatedAirspeed <= CapKts + SnapKts, $"went below the Class C floor at {ac.IndicatedAirspeed:F1} KIAS ({d.AirportId})");
    }

    /// <summary>
    /// Inside a Class D ring and inside the Class C that cuts it, on a track that stays cut or outside the ring for 120 s: no lead.
    /// </summary>
    [Fact]
    public void Lead_TrackStayingCutFor120Seconds_GetsNoLead()
    {
        (TerminalSpeedCylinder D, LatLon Start, double Track, double Altitude)? found = FindStayingCut();
        Assert.True(found is not null, "premise: a level track inside a Class D ring stays in the Class C that cuts it");
        AircraftState ac = JetAt(found.Value.Start, found.Value.Altitude, 250, found.Value.Track);
        Assert.False(InCylinder(ac), "premise: it starts in the cut");

        Assert.Equal(Below10kKts, Cap(ac));
    }

    private static IEnumerable<TerminalSpeedCylinder> ClassDCylindersAt(string[] airports) =>
        airports
            .Select(a => Cylinders.Cylinders.FirstOrDefault(c => !c.IsClassC && (GeoMath.DistanceNm(c.Centre, Arp(a)) < 0.1)))
            .OfType<TerminalSpeedCylinder>();

    private static IEnumerable<LatLon> RingPoints(TerminalSpeedCylinder d)
    {
        for (double nm = 1.0; nm <= 3.5; nm += 0.5)
        {
            for (double bearing = 0; bearing < 360; bearing += 15)
            {
                yield return GeoMath.ProjectPoint(d.Centre, new TrueHeading(bearing), nm);
            }
        }
    }

    private static LatLon Along(LatLon start, double track, double nm) => GeoMath.ProjectPoint(start, new TrueHeading(track), nm);

    private static bool ClearOfBravo(LatLon point, double altitudeFt) =>
        !InsideClassB(point, altitudeFt) && !AirspaceDatabase.Default.IsUnderClassBShelf(point, altitudeFt);

    /// <summary>A start in the cut of a Class D ring, clear of Class B and of every cylinder.</summary>
    private static bool CutStart(TerminalSpeedCylinder d, LatLon start, double altitudeFt) =>
        Cylinders.IsCut(d, start, altitudeFt) && !Cylinders.Contains(start.Lat, start.Lon, altitudeFt) && ClearOfBravo(start, altitudeFt);

    private static (TerminalSpeedCylinder D, LatLon Start, double Track, double Altitude)? FindLateralCutExit()
    {
        foreach (TerminalSpeedCylinder d in ClassDCylindersAt(LeaveCutFields))
        {
            for (double agl = 1_000; agl <= BelowTopAglFt; agl += 400)
            {
                double altitude = d.ElevationFtMsl + agl;
                foreach (LatLon start in RingPoints(d).Where(p => CutStart(d, p, altitude)))
                {
                    for (double track = 0; track < 360; track += 15)
                    {
                        if (CutExitNm(d, start, track, altitude) is >= 2.5 and <= 3.5)
                        {
                            return (d, start, track, altitude);
                        }
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Where a level track first leaves the cut, in 0.1 NM steps: null when it leaves the ring or meets Class B first, or
    /// leaves the cut within 0.2 NM of the ring.
    /// </summary>
    private static double? CutExitNm(TerminalSpeedCylinder d, LatLon start, double track, double altitudeFt)
    {
        for (double nm = 0.1; nm <= 4.0; nm += 0.1)
        {
            LatLon point = Along(start, track, nm);
            if (!d.Holds(point, altitudeFt) || !ClearOfBravo(point, altitudeFt))
            {
                return null;
            }

            if (!Cylinders.IsCut(d, point, altitudeFt))
            {
                return (GeoMath.DistanceNm(point, d.Centre) <= 3.8) ? nm : null;
            }
        }

        return null;
    }

    private static (TerminalSpeedCylinder D, LatLon Start, double Track, double Altitude)? FindFloorCutExit()
    {
        foreach (TerminalSpeedCylinder d in ClassDCylindersAt(LeaveCutFields))
        {
            double top = d.TopFtMsl - 50;
            double low = d.ElevationFtMsl + 600;
            foreach (LatLon start in RingPoints(d).Where(p => CutStart(d, p, top)))
            {
                if ((CutFloorFt(d, start, low, top) is not { } floor) || (top - floor < 800))
                {
                    continue;
                }

                for (double track = 0; track < 360; track += 15)
                {
                    if (StaysCutAboveTheFloor(d, start, track, (top, floor, low)))
                    {
                        return (d, start, track, top);
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The lowest altitude, in 100 ft steps above <paramref name="low"/>, where the point is cut; null when low is cut or none is.
    /// </summary>
    private static double? CutFloorFt(TerminalSpeedCylinder d, LatLon point, double low, double top)
    {
        if (Cylinders.IsCut(d, point, low))
        {
            return null;
        }

        for (double altitude = low + 100; altitude <= top; altitude += 100)
        {
            if (Cylinders.IsCut(d, point, altitude))
            {
                return altitude;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether every point of the track's first 5 NM, in 0.25 NM steps, is well inside the ring, clear of Class B, cut at
    /// the top and just above the floor, and uncut low down.
    /// </summary>
    private static bool StaysCutAboveTheFloor(TerminalSpeedCylinder d, LatLon start, double track, (double Top, double Floor, double Low) alts)
    {
        for (double nm = 0.25; nm <= 5.0; nm += 0.25)
        {
            LatLon p = Along(start, track, nm);
            bool inRing = GeoMath.DistanceNm(p, d.Centre) <= 3.8;
            bool clear = ClearOfBravo(p, alts.Top) && ClearOfBravo(p, alts.Low);
            bool cutAbove = Cylinders.IsCut(d, p, alts.Top) && Cylinders.IsCut(d, p, alts.Floor + 100);
            if (!inRing || !clear || !cutAbove || Cylinders.IsCut(d, p, alts.Low))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// A track from a Class D cylinder point that stays cut or outside the ring for the lead's 120 s look-ahead
    /// (<see cref="StaysCutOrOutside"/>), so the D gives it no lead; null when the point is in no Class D ring or none does.
    /// </summary>
    private static double? StayingCutTrack(LatLon point, double altitudeFt)
    {
        if (Cylinders.Cylinders.FirstOrDefault(c => !c.IsClassC && c.Holds(point, altitudeFt)) is not { } d)
        {
            return null;
        }

        for (double track = 0; track < 360; track += 15)
        {
            if (StaysCutOrOutside(d, point, track, altitudeFt))
            {
                return track;
            }
        }

        return null;
    }

    private static (TerminalSpeedCylinder D, LatLon Start, double Track, double Altitude)? FindStayingCut()
    {
        foreach (TerminalSpeedCylinder d in ClassDCylindersAt(LeaveCutFields))
        {
            double altitude = d.ElevationFtMsl + 1_500;
            foreach (LatLon start in RingPoints(d).Where(p => CutStart(d, p, altitude)))
            {
                for (double track = 0; track < 360; track += 15)
                {
                    if (StaysCutOrOutside(d, start, track, altitude))
                    {
                        return (d, start, track, altitude);
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Whether for 10 NM (past 120 s at 250 KIAS), in 0.1 NM steps, the level track is outside the ring or cut, and for its
    /// first 3 NM more than 4.5 NM from every other cylinder.
    /// </summary>
    private static bool StaysCutOrOutside(TerminalSpeedCylinder d, LatLon start, double track, double altitudeFt)
    {
        for (double nm = 0.1; nm <= 10.0; nm += 0.1)
        {
            LatLon p = Along(start, track, nm);
            bool inUncutRing = (GeoMath.DistanceNm(p, d.Centre) <= TerminalSpeedCylinders.RadiusNm + 0.1) && !Cylinders.IsCut(d, p, altitudeFt);
            bool nearAnother = (nm <= 3.0) && Cylinders.Cylinders.Any(c => (c != d) && (GeoMath.DistanceNm(p, c.Centre) <= 4.5));
            if (inUncutRing || nearAnother)
            {
                return false;
            }
        }

        return true;
    }
}
