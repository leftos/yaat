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
/// An <c>expect_further_clearance</c> note (SKX 4) and a <c>conditional</c> note on a clause with an HA leg (ABQ 3, PMD 4, 6S8 4)
/// fly as the HA leg the clause codes, a number in a compound altitude (<c>6500/MCA</c>, <c>4000/MEA</c>) is a floor under the
/// stand-in, and <c>MEA/MCA</c> takes the MCA published for the route's direction (PMD 4 via V197 toward JERID). Real navdata and
/// the shipped sidecars, set up as <see cref="CtoOdpTests"/> does.
/// </summary>
public class OdpHoldNoteTests
{
    private readonly ITestOutputHelper _output;

    public OdpHoldNoteTests(ITestOutputHelper output)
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

    /// <summary>Flies the aircraft until its DepartureProcedurePhase hands over, running <paramref name="eachTick"/> after every tick.</summary>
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

    /// <summary>The clause's path with its altitudes resolved for an empty route and no altitude given.</summary>
    private static OdpPath Resolve(string airport, string runway, out (string Symbol, string? Fix)? unknown)
    {
        OdpProcedure clause = NavigationDatabase.Instance.Odps.For(airport)!.ClausesFor(runway)[0];
        var path = OdpPath.Of(clause.Legs, clause.OnCourse, clause.OnCourseTurn);
        OdpPath? resolved = OdpMinimumAltitudes.Resolve(clause, path, new OdpAltitudeQuery([], null, airport), out unknown);
        Assert.NotNull(resolved);
        return resolved;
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

    [Fact]
    public void Taos4_Efc_B738_FliesCfTasThenTheTasHoldTo11700()
    {
        AircraftState ac = Spawn("KSKX", "I L J 4 TAS B738");

        CommandResult result = Cto(ac, "CTO ODP4 130", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        Assert.Equal(ProcedureLegType.CourseToFix, legs[0].Type);
        Assert.Equal("TAS", legs[0].FixName);
        Assert.Equal(280.0, legs[0].CourseMagnetic);
        Assert.Equal(TurnDirection.Left, legs[0].Turn);
        AssertAtOrAbove(legs[1], ProcedureLegType.HoldToAltitude, "TAS", 11700);
        Assert.Equal(11700.0, legs[1].TargetAltitudeFt);
        Assert.Equal(TurnDirection.Right, legs[1].Turn);
        Assert.Equal(353.0, legs[1].CourseMagnetic);
    }

    [Fact]
    public void Taos4_AssignedBelowTheHold_IsRefused()
    {
        AircraftState ac = Spawn("KSKX", "I S P 4 TAS C172");

        AssertRefused(
            ac,
            "CTO ODP4 100",
            $"The runway 4 obstacle departure at {AirportOf(ac)} climbs to 11,700; climb and maintain 10,000 is below it"
        );
    }

    [Fact]
    public void Taos4_C172_HoldsAtTasUntilAFirstCrossingAtOrAbove11700_ThenHandsOver()
    {
        AircraftState ac = Spawn("KSKX", "I S P 4 TAS C172");
        Assert.True(Cto(ac, "CTO ODP4 120", null).Success);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        LatLon fix = Assert.IsType<LatLon>(legs[^1].FixPosition);
        var watch = new HoldWatch(legs.Count - 1, fix);

        FlyUntilTheProcedureHandsOver(ac, watch.Observe, 3600);

        _output.WriteLine(watch.Describe());
        Assert.NotNull(watch.ArrivedFt);
        Assert.True(watch.ArrivedFt < 11700, $"arrived at TAS at {watch.ArrivedFt:F0} ft, not below 11,700");
        Assert.NotNull(watch.LeftFt);
        Assert.True(watch.LeftFt >= 11700, $"left the hold at {watch.LeftFt:F0} ft, below 11,700");
        Assert.NotNull(watch.LeftNm);
        Assert.True(watch.LeftNm < 1.0, $"left the hold {watch.LeftNm:F2} NM from TAS");
        Assert.True(watch.SawClimbHold, "never flew the hold");
    }

    [Fact]
    public void Albuquerque3_IfRequired_ViaV12Hegma_HoldsAtAbqToTheMea9000()
    {
        AircraftState ac = Spawn("KABQ", "I S P 3 ABQ.V12.HEGMA C172");

        CommandResult result = Cto(ac, "CTO ODP3 100", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        Assert.Equal(ProcedureLegType.DirectToFix, legs[0].Type);
        Assert.Equal("ABQ", legs[0].FixName);
        Assert.Equal(TurnDirection.Left, legs[0].Turn);
        AssertAtOrAbove(legs[1], ProcedureLegType.HoldToAltitude, "ABQ", 9000);
        Assert.Equal(9000.0, legs[1].TargetAltitudeFt);
        Assert.Equal(TurnDirection.Left, legs[1].Turn);
        Assert.Equal(77.0, legs[1].CourseMagnetic);
    }

    [Fact]
    public void Albuquerque3_B738AboveTheMea_FliesNoLap_AndHandsOver()
    {
        AircraftState ac = Spawn("KABQ", "I L J 3 ABQ.V12.HEGMA B738");
        Assert.True(Cto(ac, "CTO ODP3 120", null).Success);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        LatLon fix = Assert.IsType<LatLon>(legs[^1].FixPosition);
        var watch = new HoldWatch(legs.Count - 1, fix);

        FlyUntilTheProcedureHandsOver(ac, watch.Observe, 1200);

        _output.WriteLine(watch.Describe());
        Assert.NotNull(watch.ArrivedFt);
        Assert.True(watch.ArrivedFt >= 9000, $"arrived at ABQ at {watch.ArrivedFt:F0} ft, below 9,000");
        Assert.False(watch.SawClimbHold, "flew a lap in the hold");
        Assert.NotNull(watch.LeftNm);
        Assert.True(watch.LeftNm < 1.0, $"the HA leg sequenced {watch.LeftNm:F2} NM from ABQ");
    }

    [Fact]
    public void Palmdale4_IfNotAtMea_GivenAltitudeStandsIn_HoldKeptOnTheTie()
    {
        AircraftState ac = Spawn("KPMD", "I S P 4 FISCH C172");

        CommandResult result = Cto(ac, "CTO ODP4 80", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        AssertAtOrAbove(legs[0], ProcedureLegType.CourseToFix, "FISCH", 8000);
        Assert.Equal(TurnDirection.Left, legs[0].Turn);
        AssertAtOrAbove(legs[1], ProcedureLegType.HoldToAltitude, "FISCH", 8000);
        Assert.Equal(8000.0, legs[1].TargetAltitudeFt);
        Assert.Equal(TurnDirection.Left, legs[1].Turn);
    }

    [Fact]
    public void Palmdale4_AssignedBelowTheFischFloor_IsRefused()
    {
        AircraftState ac = Spawn("KPMD", "I S P 4 FISCH C172");

        AssertRefused(ac, "CTO ODP4 50", $"The runway 4 obstacle departure at {AirportOf(ac)} climbs to 6,500; climb and maintain 5,000 is below it");
    }

    /// <summary>
    /// PMD 4's clause carries a conditional note: a path whose earlier leg crosses FISCH above the hold's own 6,500 keeps the HA for
    /// the legs and the prediction, leaves no crossing floor on the earlier leg, and leaves the hold at its own 6,500 (not 9,000).
    /// </summary>
    [Fact]
    public void Palmdale4_ConditionalPath_EarlierLegAboveTheHold_KeepsTheHoldAtItsOwnExit()
    {
        OdpProcedure clause = NavigationDatabase.Instance.Odps.For("PMD")!.ClausesFor("4")[0];
        OdpPath path = OdpPath.Of(clause.Legs, clause.OnCourse, clause.OnCourseTurn) with { Altitudes = [9000, 6500], Conditional = true };

        List<CifpLeg> cifpLegs = OdpRouteResolver.BuildCifpLegs(path, runwayMagnetic: null);
        Assert.Equal([CifpPathTerminator.CF, CifpPathTerminator.HA], cifpLegs.Select(l => l.PathTerminator));

        OdpPath withCrossing = OdpRouteResolver.WithHoldCrossings(
            [new OdpCrossingEntry { Fix = "FISCH", AtOrAbove = new OdpAltitudeValue(5000, null) }],
            path
        );
        Assert.All(withCrossing.CrossingFloors, floor => Assert.Null(floor));

        List<ProcedureLeg> legs = OdpRouteResolver.ProcedureLegsFor(withCrossing, runwayMagnetic: null, airport: "KPMD", openTurn: null);
        ProcedureLeg hold = Assert.Single(legs, l => l.Type == ProcedureLegType.HoldToAltitude);
        Assert.Equal(6500.0, hold.TargetAltitudeFt);

        OdpPredictionStart start = Assert.IsType<OdpPredictionStart>(OdpPredictionStart.At("KPMD", "4", declinationDeg: null));
        List<ProcedureLeg> predicted = OdpClimbPerformance.PredictedLegs(clause, withCrossing, new OdpDeparture("4", null), start, "KPMD");
        ProcedureLeg predictedHold = Assert.Single(predicted, l => l.Type == ProcedureLegType.HoldToAltitude);
        Assert.Equal("FISCH", predictedHold.FixName);
        Assert.Equal(6500.0, predictedHold.TargetAltitudeFt);
    }

    [Fact]
    public void Laurel4_IfRequired_HoldsAtBil()
    {
        AircraftState ac = Spawn("6S8", "I S P 4 BIL");

        CommandResult result = Cto(ac, "CTO ODP4 80", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        Assert.Equal(ProcedureLegType.DirectToFix, legs[0].Type);
        Assert.Equal("BIL", legs[0].FixName);
        Assert.Equal(TurnDirection.Left, legs[0].Turn);
        AssertAtOrAbove(legs[1], ProcedureLegType.HoldToAltitude, "BIL", 8000);
        Assert.Equal(8000.0, legs[1].TargetAltitudeFt);
        Assert.Equal(TurnDirection.Right, legs[1].Turn);
        Assert.Equal(72.0, legs[1].CourseMagnetic);
    }

    [Fact]
    public void Palmdale4_ViaV197Jerid_NoAltitude_CrossesFischAt8300_AndKeepsTheHold()
    {
        AircraftState ac = Spawn("KPMD", "I S P 4 FISCH.V197.JERID C172");

        CommandResult result = Cto(ac, "CTO ODP4", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        AssertAtOrAbove(legs[0], ProcedureLegType.CourseToFix, "FISCH", 8300);
        AssertAtOrAbove(legs[1], ProcedureLegType.HoldToAltitude, "FISCH", 8300);
        Assert.Equal(8300.0, legs[1].TargetAltitudeFt);
        LatLon fix = Assert.IsType<LatLon>(legs[1].FixPosition);
        var watch = new HoldWatch(legs.Count - 1, fix);

        FlyUntilTheProcedureHandsOver(ac, watch.Observe, 3600);

        _output.WriteLine(watch.Describe());
        Assert.NotNull(watch.ArrivedFt);
        Assert.True(watch.ArrivedFt < 8300, $"arrived at FISCH at {watch.ArrivedFt:F0} ft, not below 8,300");
        Assert.NotNull(watch.LeftFt);
        Assert.True(watch.LeftFt >= 8300, $"left the hold at {watch.LeftFt:F0} ft, below 8,300");
        Assert.NotNull(watch.LeftNm);
        Assert.True(watch.LeftNm < 1.0, $"left the hold {watch.LeftNm:F2} NM from FISCH");
        Assert.True(watch.SawClimbHold, "never flew the hold");
    }

    [Fact]
    public void Palmdale4_NoAltitude_FliesTheNumericFloorOverTheMva()
    {
        OdpPath resolved = Resolve("PMD", "4", out (string Symbol, string? Fix)? unknown);

        Assert.Null(unknown);
        Assert.Equal<int?>([4000, 6500], resolved.Altitudes);
        Assert.Equal<int>([0], resolved.MvaClimbs.Select(c => c.LegIndex));
    }

    [Fact]
    public void SanLuisObispo11_NoAltitude_FliesTheNumericFloorOverTheMva()
    {
        OdpPath resolved = Resolve("SBP", "11", out (string Symbol, string? Fix)? unknown);

        Assert.Null(unknown);
        Assert.Equal<int?>([700, null, 4000], resolved.Altitudes);
        Assert.Empty(resolved.MvaClimbs);
    }
}
