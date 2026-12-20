using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Odps;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A textual departure clause or VCOA whose note climbs to the MEA (<c>climb_to</c>) gets the MEA at its last fix as a floor
/// over the route, resolved with <see cref="OdpMinimumAltitudes"/>; no MEA there refuses the clearance with the unknown-MEA
/// text. Real navdata and the committed sidecars only, set up as <see cref="OdpHoldNoteTests"/> does.
/// </summary>
public class OdpMeaFloorTests
{
    private readonly ITestOutputHelper _output;

    public OdpMeaFloorTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    private static AircraftState Spawn(string airport, string spawn)
    {
        (SpawnRequest? request, string? parseError) = SpawnParser.Parse(spawn);
        Assert.Null(parseError);
        Assert.NotNull(request);
        (AircraftState? ac, string? error) = AircraftGenerator.Generate(
            request,
            primaryAirportId: airport,
            existingAircraft: [],
            groundLayout: null,
            rng: new Random(42),
            new BeaconCodePool()
        );
        Assert.True(ac is not null, error);
        ac.Phases!.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return ac;
    }

    private CommandResult Cto(AircraftState ac, string text, int? altitude)
    {
        ClearedForTakeoffCommand cto = Assert.IsType<ClearedForTakeoffCommand>(CommandParser.Parse(text).Value);
        if (altitude is not null)
        {
            cto = cto with { AssignedAltitude = altitude };
        }

        CommandResult result = CommandDispatcher.Dispatch(cto, ac, TestDispatch.Context(Random.Shared));
        _output.WriteLine($"{text}: Success={result.Success} Message={result.Message}");
        return result;
    }

    private static InitialClimbPhase Climb(AircraftState ac) => Assert.Single(ac.Phases!.Phases.OfType<InitialClimbPhase>());

    private static string AirportOf(AircraftState ac) => ac.Phases!.AssignedRunway?.AirportId ?? ac.FlightPlan.Departure!;

    private static void AssertAtOrAbove(ProcedureLeg leg, ProcedureLegType type, string fix, int feet)
    {
        Assert.Equal(type, leg.Type);
        Assert.Equal(fix, leg.FixName);
        Assert.Equal(new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, feet), leg.AltitudeRestriction);
    }

    private static void AssertLeg(ProcedureLeg leg, ProcedureLegType type, double course, double? altitude, TurnDirection? turn)
    {
        Assert.Equal(type, leg.Type);
        Assert.Equal(course, leg.CourseMagnetic);
        Assert.Equal(altitude, leg.TargetAltitudeFt);
        Assert.Equal(turn, leg.Turn);
    }

    private void AssertRefused(AircraftState ac, string text, string expected)
    {
        List<Phase> before = [.. ac.Phases!.Phases];

        CommandResult result = Cto(ac, text, null);

        Assert.False(result.Success);
        Assert.Equal(expected, result.Message);
        Assert.Equal(before, ac.Phases.Phases, ReferenceEqualityComparer.Instance);
        Assert.Null(Climb(ac).Departure);
        Assert.Null(ac.Phases.DepartureClearance);
    }

    private void FlyUntilTheProcedureHandsOver(AircraftState ac, Action<AircraftState> eachTick, int seconds)
    {
        PhaseContext minimal = CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty);
        var ctx = new PhaseContext
        {
            ActiveRunways = minimal.ActiveRunways,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = minimal.Category,
            DeltaSeconds = 1.0,
            Runway = minimal.Runway,
            FieldElevation = minimal.FieldElevation,
            Logger = minimal.Logger,
        };
        bool sawProcedure = false;
        for (int t = 0; t < seconds; t++)
        {
            PhaseRunner.Tick(ac, ctx);
            eachTick(ac);
            bool inProcedure = ac.Phases!.CurrentPhase is DepartureProcedurePhase;
            if (sawProcedure && !inProcedure)
            {
                _output.WriteLine($"handed over at t={t}: alt={ac.Altitude:F0}");
                return;
            }

            sawProcedure |= inProcedure;
            FlightPhysics.Update(ac, 1.0);
        }

        Assert.Fail($"the DepartureProcedurePhase never handed over (saw it: {sawProcedure})");
    }

    /// <summary>An aircraft's arrival at the hold fix while its HA leg is active, and where it left that leg.</summary>
    private sealed class HoldWatch(int holdIndex, LatLon fix)
    {
        private bool _sawHoldLeg;

        public double? ArrivedFt { get; private set; }

        public double? LeftFt { get; private set; }

        public double? LeftNm { get; private set; }

        public bool SawClimbHold { get; private set; }

        public string Describe() => $"arrived {ArrivedFt:F0} ft, left {LeftFt:F0} ft {LeftNm:F2} NM from the fix, climb hold flown: {SawClimbHold}";

        public void Observe(AircraftState ac)
        {
            var phase = ac.Phases!.CurrentPhase as DepartureProcedurePhase;
            bool onHold = (phase is not null) && (phase.ActiveLegIndex == holdIndex);
            SawClimbHold |= (phase is not null) && phase.InClimbHold;
            double distance = GeoMath.DistanceNm(ac.Position, fix);
            if (onHold && (ArrivedFt is null) && (distance < 1.0))
            {
                ArrivedFt = ac.Altitude;
            }

            if (_sawHoldLeg && (!onHold) && (LeftFt is null))
            {
                LeftFt = ac.Altitude;
                LeftNm = distance;
            }

            _sawHoldLeg |= onHold;
        }
    }

    private static int? MvaAt(string fix, string airport)
    {
        (double Lat, double Lon)? at = NavigationDatabase.Instance.ResolveFixOrFrd(fix);
        Assert.NotNull(at);
        return OdpMinimumAltitudes.MvaAt(new LatLon(at.Value.Lat, at.Value.Lon), airport);
    }

    private static OdpPath? Resolve(string airport, string runway, string[] route, int? givenAltitude, out (string Symbol, string? Fix)? unknown)
    {
        OdpProcedure clause = NavigationDatabase.Instance.Odps.For(airport)!.ClausesFor(runway)[0];
        var path = OdpPath.Of(clause.Legs, clause.OnCourse, clause.OnCourseTurn);
        var query = new OdpAltitudeQuery(route, givenAltitude, airport) { ClimbsToMea = OdpMinimumAltitudes.ClimbsToMea(clause.Notes) };
        return OdpMinimumAltitudes.Resolve(clause, path, query, out unknown);
    }

    [Fact]
    public void MvaPreconditions()
    {
        Assert.Null(MvaAt("LLC", "KLOL"));
        Assert.Null(MvaAt("DVC", "KBDG"));
        Assert.Null(MvaAt("HOCUT", "KACV"));
        Assert.Null(MvaAt("RIGBY", "KRXE"));
        Assert.Equal(8000, MvaAt("HZN", "KFLX"));
    }

    [Fact]
    public void Flx3_NoAltitude_FloorsAtTheRoundedMva8000()
    {
        OdpPath? resolved = Resolve("FLX", "3", [], null, out (string Symbol, string? Fix)? unknown);

        Assert.NotNull(resolved);
        Assert.Null(unknown);
        Assert.Equal(8000, resolved.MeaFloorFt);
    }

    [Fact]
    public void Flx3_Given12000_FloorsAtTheGivenAltitude()
    {
        OdpPath? resolved = Resolve("FLX", "3", [], 12_000, out (string Symbol, string? Fix)? unknown);

        Assert.NotNull(resolved);
        Assert.Null(unknown);
        Assert.Equal(12_000, resolved.MeaFloorFt);
    }

    [Fact]
    public void Lol2_RouteFmg_NoMeaKnownAtLlc_IsRefusedWithUnknownMea()
    {
        OdpPath? resolved = Resolve("LOL", "2", ["FMG"], null, out (string Symbol, string? Fix)? unknown);

        Assert.Null(resolved);
        Assert.NotNull(unknown);
        Assert.Equal("MEA", unknown.Value.Symbol);
        Assert.Equal("LLC", unknown.Value.Fix);
    }

    [Fact]
    public void Rxe17_ViaV21Dbs_FloorsAt7600_AndResolvesTheHaTo7600()
    {
        OdpPath? resolved = Resolve("RXE", "17", ["RIGBY", "V21", "DBS"], null, out (string Symbol, string? Fix)? unknown);

        Assert.NotNull(resolved);
        Assert.Null(unknown);
        Assert.Equal(7600, resolved.MeaFloorFt);
        Assert.Equal<int?>(7600, resolved.Altitudes[2]);
    }

    [Fact]
    public void Rxe35_ViaV21Dbs_FloorsAt7600()
    {
        OdpPath? resolved = Resolve("RXE", "35", ["RIGBY", "V21", "DBS"], null, out (string Symbol, string? Fix)? unknown);

        Assert.NotNull(resolved);
        Assert.Null(unknown);
        Assert.Equal(7600, resolved.MeaFloorFt);
    }

    [Fact]
    public void Rxe35_ViaV365Sabat_FloorsAt8000()
    {
        OdpPath? resolved = Resolve("RXE", "35", ["RIGBY", "V365", "SABAT"], null, out (string Symbol, string? Fix)? unknown);

        Assert.NotNull(resolved);
        Assert.Null(unknown);
        Assert.Equal(8000, resolved.MeaFloorFt);
    }

    [Fact]
    public void Rexburg35_ViaV21Dbs_CrossingAtRigby_ResolvesTo7600()
    {
        OdpPath? viaDbs = Resolve("RXE", "35", ["RIGBY", "V21", "DBS"], null, out (string Symbol, string? Fix)? unknown);

        Assert.NotNull(viaDbs);
        Assert.Null(unknown);
        Assert.Equal([new OdpResolvedCrossing("RIGBY", 7600)], viaDbs.Crossings);

        OdpPath? viaSabat = Resolve("RXE", "35", ["RIGBY", "V365", "SABAT"], null, out unknown);

        Assert.NotNull(viaSabat);
        Assert.Null(unknown);
        Assert.Equal([new OdpResolvedCrossing("RIGBY", 8000)], viaSabat.Crossings);
    }

    [Fact]
    public void ClimbsToMea_ReadsMeaFromSlashParts_AndIsFalseWithoutClimbTo()
    {
        OdpProcedure tcm = NavigationDatabase.Instance.Odps.For("TCM")!.ClausesFor("16")[0];
        OdpProcedure rxe = NavigationDatabase.Instance.Odps.For("RXE")!.ClausesFor("17")[0];
        OdpProcedure pmd = NavigationDatabase.Instance.Odps.For("PMD")!.ClausesFor("4")[0];

        Assert.True(OdpMinimumAltitudes.ClimbsToMea(tcm.Notes));
        Assert.True(OdpMinimumAltitudes.ClimbsToMea(rxe.Notes));
        Assert.False(OdpMinimumAltitudes.ClimbsToMea(pmd.Notes));
    }

    [Fact]
    public void Lovelock2_NoAltitude_IsRefused_NoMeaKnownAtLlc()
    {
        AircraftState ac = Spawn("KLOL", "I S P 2 FMG");

        AssertRefused(
            ac,
            "CTO ODP2",
            $"The runway 2 obstacle departure at {AirportOf(ac)} climbs to the MEA at LLC for the route of flight, "
                + "and no MEA is known for the filed route from LLC"
        );
    }

    [Fact]
    public void Lovelock2_AltitudeGiven_FliesVaDfLlcThenTheLlcHoldTo8800()
    {
        AircraftState ac = Spawn("KLOL", "I S P 2 FMG");

        CommandResult result = Cto(ac, "CTO ODP2 90", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.Equal(3, legs.Count);
        Assert.Equal(ProcedureLegType.HeadingToAltitude, legs[0].Type);
        Assert.Equal(6500.0, legs[0].TargetAltitudeFt);
        Assert.Equal(ProcedureLegType.DirectToFix, legs[1].Type);
        Assert.Equal("LLC", legs[1].FixName);
        Assert.Equal(TurnDirection.Left, legs[1].Turn);
        AssertAtOrAbove(legs[2], ProcedureLegType.HoldToAltitude, "LLC", 8800);
        Assert.Equal(8800.0, legs[2].TargetAltitudeFt);
        Assert.Equal(TurnDirection.Left, legs[2].Turn);
    }

    [Fact]
    public void Lovelock2_AssignedBelowTheHold_IsRefused()
    {
        AircraftState ac = Spawn("KLOL", "I S P 2 FMG");

        AssertRefused(ac, "CTO ODP2 80", $"The runway 2 obstacle departure at {AirportOf(ac)} climbs to 8,800; climb and maintain 8,000 is below it");
    }

    [Fact]
    public void Lovelock2_C172_LeavesLlcAtTheFirstCrossingAtOrAbove8800_ThenClimbsTo9000()
    {
        AircraftState ac = Spawn("KLOL", "I S P 2 FMG C172");
        Assert.True(Cto(ac, "CTO ODP2 90", null).Success);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        LatLon fix = Assert.IsType<LatLon>(legs[^1].FixPosition);
        var watch = new HoldWatch(legs.Count - 1, fix);

        FlyUntilTheProcedureHandsOver(ac, watch.Observe, 3600);

        _output.WriteLine(watch.Describe());
        Assert.NotNull(watch.LeftFt);
        Assert.True(watch.LeftFt >= 8800, $"left the hold at {watch.LeftFt:F0} ft, below 8,800");
        Assert.NotNull(watch.LeftNm);
        Assert.True(watch.LeftNm < 1.0, $"left the hold {watch.LeftNm:F2} NM from LLC");
        Assert.Equal<double?>(9000, ac.Targets.TargetAltitude);
    }

    [Fact]
    public void Blanding17_NoAltitude_IsRefused()
    {
        AircraftState ac = Spawn("KBDG", "I S P 17 DVC");

        AssertRefused(
            ac,
            "CTO ODP17",
            $"The runway 17 obstacle departure at {AirportOf(ac)} climbs to the MEA at DVC for the route of flight, "
                + "and no MEA is known for the filed route from DVC"
        );
    }

    [Fact]
    public void Blanding17_AltitudeGiven_Flies()
    {
        AircraftState ac = Spawn("KBDG", "I S P 17 DVC");

        CommandResult result = Cto(ac, "CTO ODP17 120", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        AssertLeg(legs[0], ProcedureLegType.HeadingToIntercept, 90, null, TurnDirection.Left);
        Assert.Equal(ProcedureLegType.CourseToFix, legs[1].Type);
        Assert.Equal("DVC", legs[1].FixName);
    }

    [Fact]
    public void Arcata32_NoAltitude_IsRefused()
    {
        AircraftState ac = Spawn("KACV", "I S P 32 HOCUT");

        AssertRefused(
            ac,
            "CTO ODP32",
            $"The runway 32 obstacle departure at {AirportOf(ac)} climbs to the MEA at HOCUT for the route of flight, "
                + "and no MEA is known for the filed route from HOCUT"
        );
    }

    [Fact]
    public void Arcata32_AltitudeGiven_Flies()
    {
        AircraftState ac = Spawn("KACV", "I S P 32 HOCUT");

        CommandResult result = Cto(ac, "CTO ODP32 60", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        Assert.Equal(ProcedureLegType.CourseToFix, leg.Type);
        Assert.Equal("HOCUT", leg.FixName);
        Assert.Equal(TurnDirection.Left, leg.Turn);
    }

    [Fact]
    public void Rexburg17_ViaV21Dbs_HoldsAtRigbyTo7600()
    {
        AircraftState ac = Spawn("KRXE", "I S P 17 RIGBY.V21.DBS");

        CommandResult result = Cto(ac, "CTO ODP17 80", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        ProcedureLeg hold = Assert.Single(legs, l => l.Type == ProcedureLegType.HoldToAltitude);
        AssertAtOrAbove(hold, ProcedureLegType.HoldToAltitude, "RIGBY", 7600);
        Assert.Equal(7600.0, hold.TargetAltitudeFt);
    }

    [Fact]
    public void Rexburg17_ViaV21Dbs_AssignedBelowTheFloor_IsRefused()
    {
        AircraftState ac = Spawn("KRXE", "I S P 17 RIGBY.V21.DBS");

        AssertRefused(
            ac,
            "CTO ODP17 70",
            $"The runway 17 obstacle departure at {AirportOf(ac)} climbs to 7,600; climb and maintain 7,000 is below it"
        );
    }

    [Fact]
    public void Rexburg35_ViaV21Dbs_AssignedBelowTheMeaFloor_IsRefused()
    {
        AircraftState ac = Spawn("KRXE", "I S P 35 RIGBY.V21.DBS");

        AssertRefused(
            ac,
            "CTO ODP35 70",
            $"The runway 35 obstacle departure at {AirportOf(ac)} climbs to 7,600; climb and maintain 7,000 is below it"
        );
    }

    private const string Rxe35ViaV21DbsC172 = "I S P 35 RIGBY.V21.DBS C172";
    private const string UnableAtRigby = "unable to cross RIGBY at or above 7,600, entering the hold at RIGBY to climb, leaving ";
    private const string LeavingRigby = "leaving RIGBY at ";

    /// <summary>
    /// RXE 35 via V21 DBS crosses RIGBY at or above 7,600 and publishes no hold there. Put down to 6,800 a mile out, the C172
    /// reaches RIGBY low, says so, and climbs in a hold there; it leaves the hold at RIGBY at or above 7,600, says so, and the
    /// procedure hands over.
    /// </summary>
    [Fact]
    public void Rexburg35_C172ArrivingLowAtRigby_ClimbsInAnUnplannedHold()
    {
        AircraftState ac = Spawn("KRXE", Rxe35ViaV21DbsC172);
        Assert.True(Cto(ac, "CTO ODP35", 9000).Success);
        ProcedureLeg cf = Assert.Single(Climb(ac).DepartureProcedureLegs!, l => l.Type == ProcedureLegType.CourseToFix);
        Assert.Equal("RIGBY", cf.FixName);
        Assert.Equal(195.0, cf.CourseMagnetic);
        var low = new LowAtRigby(6800, 1.0);

        FlyUntilTheProcedureHandsOver(ac, low.Observe, 3600);

        string said = string.Join(" | ", ac.PendingWarnings);
        _output.WriteLine($"arrived {low.ArrivedFt:F0} ft, left {low.LeftFt:F0} ft {low.LeftNm:F2} NM from RIGBY: {said}");
        Assert.True(low.ArrivedFt < 7600, $"arrived at RIGBY at {low.ArrivedFt:F0} ft");
        ProcedureLeg hold = Assert.IsType<ProcedureLeg>(low.Hold);
        Assert.True(hold.UnplannedCrossingHold);
        Assert.Equal(ProcedureLegType.HoldToAltitude, hold.Type);
        Assert.Equal("RIGBY", hold.FixName);
        Assert.Equal(TurnDirection.Right, hold.Turn);
        Assert.Equal(7600, hold.TargetAltitudeFt);
        Assert.Null(hold.HoldLegMinutes);
        Assert.True(hold.JoinsRouteAhead);
        double cfTrueDeg = new MagneticHeading(cf.CourseMagnetic!.Value).ToTrue(ac.Declination).Degrees;
        double inboundOff = GeoMath.AbsBearingDifference(hold.HoldInboundTrueDeg!.Value, cfTrueDeg);
        Assert.True(inboundOff <= 3.0, $"hold inbound {hold.HoldInboundTrueDeg} is {inboundOff:F1} deg from the CF leg's true course {cfTrueDeg:F1}");
        int unable = ac.PendingWarnings.FindIndex(w => w.StartsWith(UnableAtRigby, StringComparison.Ordinal));
        int leaving = ac.PendingWarnings.FindIndex(w => w.StartsWith(LeavingRigby, StringComparison.Ordinal));
        Assert.True(unable >= 0, said);
        Assert.Equal(9000, low.HoldTargetFt);
        Assert.EndsWith(" for 9,000.", ac.PendingWarnings[unable], StringComparison.Ordinal);
        Assert.True(leaving > unable, said);
        Assert.EndsWith(", proceeding on course.", ac.PendingWarnings[leaving], StringComparison.Ordinal);
        Assert.True(low.LeftFt >= 7600, $"left the hold at {low.LeftFt:F0} ft");
        Assert.True(low.LeftNm < 1.0, $"left the hold {low.LeftNm:F2} NM from RIGBY");
        Assert.IsNotType<DepartureProcedurePhase>(ac.Phases!.CurrentPhase);
    }

    /// <summary>
    /// RXE 35 via V21 DBS crosses RIGBY at or above 7,600: both the C172's and the B738's still-air climb are predicted at or
    /// above 7,600 at RIGBY, so both takeoff clearances are accepted.
    /// </summary>
    [Fact]
    public void Rexburg35_ViaV21Dbs_CrossingAtRigby_BothTypesPredictedToReachItAreCleared()
    {
        AircraftState c172 = Spawn("KRXE", Rxe35ViaV21DbsC172);
        AircraftState b738 = Spawn("KRXE", "I L J 35 RIGBY.V21.DBS B738");
        double? c172Ft = PredictedAtRigby(c172);
        double? b738Ft = PredictedAtRigby(b738);
        _output.WriteLine($"predicted at RIGBY: C172 {c172Ft:F0} ft, B738 {b738Ft:F0} ft");

        Assert.NotNull(c172Ft);
        Assert.True(c172Ft >= 7600, $"C172 predicted at {c172Ft:F0} ft at RIGBY");
        CommandResult c172Cleared = Cto(c172, "CTO ODP35", null);
        Assert.True(c172Cleared.Success, c172Cleared.Message);

        Assert.NotNull(b738Ft);
        Assert.True(b738Ft >= 7600, $"B738 predicted at {b738Ft:F0} ft at RIGBY");
        CommandResult b738Cleared = Cto(b738, "CTO ODP35", null);
        Assert.True(b738Cleared.Success, b738Cleared.Message);
    }

    private static double? PredictedAtRigby(AircraftState ac)
    {
        var request = OdpRequest.From(ac);
        OdpProcedure clause = NavigationDatabase.Instance.Odps.For(request.Airport)!.ClausesFor("35")[0];
        var path = OdpPath.Of(clause.Legs, clause.OnCourse, clause.OnCourseTurn);
        var query = new OdpAltitudeQuery(["RIGBY", "V21", "DBS"], null, request.Airport)
        {
            ClimbsToMea = OdpMinimumAltitudes.ClimbsToMea(clause.Notes),
        };
        OdpPath? resolved = OdpMinimumAltitudes.Resolve(clause, path, query, out (string Symbol, string? Fix)? unknown);
        Assert.Null(unknown);
        Assert.NotNull(resolved);
        var odp = new OdpDeparture("35", null);
        var start = OdpPredictionStart.At(request.Airport, odp.Runway, request.DeclinationDeg);
        Assert.NotNull(start);
        List<ProcedureLeg> legs = OdpClimbPerformance.PredictedLegs(clause, resolved, odp, start, request.Airport);
        string type = AircraftState.NormalizedBaseType(request.AircraftType);
        return OdpClimbPredictor.AltitudeAtCrossing(legs, start, type, AircraftCategorization.Categorize(type));
    }

    /// <summary>
    /// Watches an RXE 35 flight toward RIGBY: puts it at <paramref name="lowFt"/> (when set) once within <paramref name="withinNm"/>
    /// of RIGBY on the leg ending there, and records where the unplanned hold was first seen, its target, and where the leaving
    /// call was made.
    /// </summary>
    private sealed class LowAtRigby(double? lowFt, double withinNm)
    {
        private bool _forced;
        private LatLon? _rigby;

        public double? ArrivedFt { get; private set; }
        public double? HoldTargetFt { get; private set; }
        public ProcedureLeg? Hold { get; private set; }
        public double? LeftFt { get; private set; }
        public double? LeftNm { get; private set; }

        public void Observe(AircraftState ac)
        {
            if (ac.Phases!.CurrentPhase is DepartureProcedurePhase phase)
            {
                ObservePhase(ac, phase);
            }

            if ((LeftFt is null) && (_rigby is { } rigby) && ac.PendingWarnings.Any(w => w.StartsWith(LeavingRigby, StringComparison.Ordinal)))
            {
                LeftFt = ac.Altitude;
                LeftNm = GeoMath.DistanceNm(ac.Position, rigby);
            }
        }

        private void ObservePhase(AircraftState ac, DepartureProcedurePhase phase)
        {
            if ((Hold is null) && (phase.Legs.FirstOrDefault(l => l.UnplannedCrossingHold) is { } hold))
            {
                Hold = hold;
                ArrivedFt = ac.Altitude;
                HoldTargetFt = ac.Targets.TargetAltitude;
            }

            if (phase.ActiveLegIndex >= phase.Legs.Count)
            {
                return;
            }

            ProcedureLeg leg = phase.Legs[phase.ActiveLegIndex];
            if ((leg.Type != ProcedureLegType.CourseToFix) || (leg.FixName != "RIGBY") || (leg.FixPosition is not { } fix))
            {
                return;
            }

            _rigby = fix;
            if ((lowFt is { } low) && (!_forced) && (GeoMath.DistanceNm(ac.Position, fix) < withinNm))
            {
                ac.Altitude = low;
                _forced = true;
            }
        }
    }
}
