using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

[Collection("NavDbMutator")]
public class MissedApproachTests
{
    public MissedApproachTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static readonly CifpLeg MapLeg1 = new(
        FixIdentifier: "MAPWP",
        PathTerminator: CifpPathTerminator.TF,
        TurnDirection: null,
        Altitude: new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 2000),
        Speed: null,
        FixRole: CifpFixRole.None,
        Sequence: 10,
        OutboundCourse: null,
        LegDistanceNm: null,
        VerticalAngle: null
    );

    private static readonly CifpLeg MapLeg2 = new(
        FixIdentifier: "MHOLD",
        PathTerminator: CifpPathTerminator.TF,
        TurnDirection: null,
        Altitude: new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 3000),
        Speed: null,
        FixRole: CifpFixRole.None,
        Sequence: 20,
        OutboundCourse: null,
        LegDistanceNm: null,
        VerticalAngle: null
    );

    private static readonly CifpLeg MapHoldLeg = new(
        FixIdentifier: "MHOLD",
        PathTerminator: CifpPathTerminator.HM,
        TurnDirection: 'R',
        Altitude: new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 3000),
        Speed: null,
        FixRole: CifpFixRole.None,
        Sequence: 30,
        OutboundCourse: 100.0,
        LegDistanceNm: null,
        VerticalAngle: null
    );

    private static readonly CifpLeg CommonLeg = new(
        FixIdentifier: "FINIX",
        PathTerminator: CifpPathTerminator.TF,
        TurnDirection: null,
        Altitude: new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 2500),
        Speed: null,
        FixRole: CifpFixRole.FAF,
        Sequence: 10,
        OutboundCourse: null,
        LegDistanceNm: null,
        VerticalAngle: null
    );

    private static CifpApproachProcedure MakeProcedure(IReadOnlyList<CifpLeg>? mapLegs = null)
    {
        return new CifpApproachProcedure(
            Airport: "KTEST",
            ApproachId: "I28",
            TypeCode: 'I',
            ApproachTypeName: "ILS",
            Runway: "28",
            CommonLegs: [CommonLeg],
            Transitions: new Dictionary<string, CifpTransition>(),
            MissedApproachLegs: mapLegs ?? [MapLeg1, MapLeg2],
            HasHoldInLieu: false,
            HoldInLieuLeg: null
        );
    }

    private static RunwayInfo MakeRunway() => TestRunwayFactory.Make(designator: "28", airportId: "KTEST", heading: 280, elevationFt: 100);

    private static AircraftState MakeAircraft(bool isPattern = false)
    {
        var aircraft = new AircraftState
        {
            Callsign = "N123",
            AircraftType = "B738",
            TrueHeading = new TrueHeading(280),
            Altitude = 200,
            Position = new LatLon(37.0, -122.0),
            FlightPlan = new AircraftFlightPlan { Destination = "KTEST" },
        };

        RunwayInfo runway = MakeRunway();
        aircraft.Phases = new PhaseList { AssignedRunway = runway };
        if (isPattern)
        {
            aircraft.Phases.TrafficDirection = PatternDirection.Left;
        }

        return aircraft;
    }

    private static NavigationDatabase MakeFixLookup() =>
        TestNavDbFactory.WithFixes(("FINIX", 37.01, -122.05), ("MAPWP", 37.02, -122.08), ("MHOLD", 37.03, -122.10));

    [Fact]
    public void BuildMissedApproachFixes_ResolvesFixPositions()
    {
        CifpApproachProcedure procedure = MakeProcedure();
        NavigationDatabase fixes = MakeFixLookup();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);

        List<ApproachFix> result = ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway: null);

        Assert.Equal(2, result.Count);
        Assert.Equal("MAPWP", result[0].Name);
        Assert.Equal(37.02, result[0].Latitude);
        Assert.Equal(-122.08, result[0].Longitude);
        Assert.NotNull(result[0].Altitude);
        Assert.Equal(2000, result[0].Altitude!.Altitude1Ft);
        Assert.Equal("MHOLD", result[1].Name);
    }

    [Fact]
    public void BuildMissedApproachFixes_EmptyLegs_ReturnsEmpty()
    {
        CifpApproachProcedure procedure = MakeProcedure(mapLegs: []);
        NavigationDatabase fixes = MakeFixLookup();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);

        List<ApproachFix> result = ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway: null);

        Assert.Empty(result);
    }

    [Fact]
    public void BuildMissedApproachFixes_SkipsUnresolvableFixes()
    {
        CifpApproachProcedure procedure = MakeProcedure();
        NavigationDatabase fixes = TestNavDbFactory.WithFixes(("MAPWP", 37.02, -122.08));
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);

        List<ApproachFix> result = ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway: null);

        Assert.Single(result);
        Assert.Equal("MAPWP", result[0].Name);
    }

    [Fact]
    public void BuildMissedApproachPhases_InstrumentWithMap_ReturnsNavigationPhase()
    {
        AircraftState aircraft = MakeAircraft();
        CifpApproachProcedure procedure = MakeProcedure();
        NavigationDatabase fixes = MakeFixLookup();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);
        List<ApproachFix> mapFixes = ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway: null);

        aircraft.Phases!.ActiveApproach = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = "I28",
            AirportCode = "KTEST",
            RunwayId = "28",
            FinalApproachCourse = new TrueHeading(280),
            Procedure = procedure,
            MissedApproachFixes = mapFixes,
        };

        List<Phase> result = ApproachCommandHandler.BuildMissedApproachPhases(aircraft);

        Assert.Single(result);
        Assert.IsType<ApproachNavigationPhase>(result[0]);
        var navPhase = (ApproachNavigationPhase)result[0];
        Assert.Equal(2, navPhase.Fixes.Count);
        Assert.Equal("MAPWP", navPhase.Fixes[0].Name);
    }

    [Fact]
    public void BuildMissedApproachPhases_NoMapData_ReturnsEmpty()
    {
        AircraftState aircraft = MakeAircraft();
        CifpApproachProcedure procedure = MakeProcedure(mapLegs: []);

        aircraft.Phases!.ActiveApproach = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = "I28",
            AirportCode = "KTEST",
            RunwayId = "28",
            FinalApproachCourse = new TrueHeading(280),
            Procedure = procedure,
            MissedApproachFixes = [],
        };

        List<Phase> result = ApproachCommandHandler.BuildMissedApproachPhases(aircraft);

        Assert.Empty(result);
    }

    [Fact]
    public void BuildMissedApproachPhases_VisualApproach_ReturnsEmpty()
    {
        AircraftState aircraft = MakeAircraft();

        aircraft.Phases!.ActiveApproach = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = "VIS28",
            AirportCode = "KTEST",
            RunwayId = "28",
            FinalApproachCourse = new TrueHeading(280),
            Procedure = MakeProcedure(),
            MissedApproachFixes = [new ApproachFix("MAPWP", 37.02, -122.08)],
        };

        List<Phase> result = ApproachCommandHandler.BuildMissedApproachPhases(aircraft);

        Assert.Empty(result);
    }

    [Fact]
    public void BuildMissedApproachPhases_NoProcedure_ReturnsEmpty()
    {
        AircraftState aircraft = MakeAircraft();

        aircraft.Phases!.ActiveApproach = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = "I28",
            AirportCode = "KTEST",
            RunwayId = "28",
            FinalApproachCourse = new TrueHeading(280),
            Procedure = null,
        };

        List<Phase> result = ApproachCommandHandler.BuildMissedApproachPhases(aircraft);

        Assert.Empty(result);
    }

    [Fact]
    public void GetMissedApproachAltitude_IsTheFinalHoldingAltitude()
    {
        var mapFixes = new List<ApproachFix>
        {
            new("MAPWP", 37.02, -122.08, new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 2000)),
            new("MHOLD", 37.03, -122.10, new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, 3000)),
        };

        int? alt = ApproachCommandHandler.GetMissedApproachAltitude(mapFixes);

        Assert.Equal(3000, alt);
    }

    [Fact]
    public void GetMissedApproachAltitude_NoRestriction_ReturnsNull()
    {
        var mapFixes = new List<ApproachFix> { new("MAPWP", 37.02, -122.08) };

        int? alt = ApproachCommandHandler.GetMissedApproachAltitude(mapFixes);

        Assert.Null(alt);
    }

    [Fact]
    public void GetMissedApproachAltitude_AtOrBelowOnly_IsTheLastOne()
    {
        CifpLeg first = MapLeg1 with { Altitude = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrBelow, 1600) };
        CifpLeg last = MapLeg2 with { Altitude = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrBelow, 2000) };
        CifpApproachProcedure procedure = MakeProcedure(mapLegs: [first, last]);
        using IDisposable _ = NavigationDatabase.ScopedOverride(MakeFixLookup());
        List<ApproachFix> mapFixes = ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway: null);

        Assert.Equal(2000, ApproachCommandHandler.GetMissedApproachAltitude(mapFixes));
    }

    public static TheoryData<int?, CifpAltitudeRestrictionType, int?> ClimbBeyondTriggerCases() =>
        new()
        {
            // The cap (at or below 1,600 at MAPWP) above the trigger: the cap.
            { 1000, CifpAltitudeRestrictionType.AtOrBelow, 1600 },
            // The cap below the trigger: the trigger, so the go-around reaches its own target and hands over.
            { 2000, CifpAltitudeRestrictionType.AtOrBelow, 2000 },
            // No cap (at or above 1,600): the final altitude.
            { 1000, CifpAltitudeRestrictionType.AtOrAbove, 5000 },
            // No trigger: none.
            { null, CifpAltitudeRestrictionType.AtOrBelow, null },
        };

    /// <summary>
    /// The go-around's climb beyond its turn trigger: the final altitude (MHOLD at or above 5,000), no higher than the first
    /// published cap and never below the trigger.
    /// </summary>
    [Theory]
    [MemberData(nameof(ClimbBeyondTriggerCases))]
    public void ResolveClimbBeyondTriggerFt_CappedButNeverBelowTheTrigger(int? triggerFt, CifpAltitudeRestrictionType firstType, int? expectedFt)
    {
        AircraftState aircraft = MakeAircraft();
        List<ApproachFix> mapFixes =
        [
            new("MAPWP", 37.02, -122.08, new CifpAltitudeRestriction(firstType, 1600)),
            new("MHOLD", 37.03, -122.10, new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 5000)),
        ];
        aircraft.Phases!.ActiveApproach = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = "I28",
            AirportCode = "KTEST",
            RunwayId = "28",
            FinalApproachCourse = new TrueHeading(280),
            Procedure = null,
            MissedApproachFixes = mapFixes,
            MissedApproachTurnTriggerFt = triggerFt,
        };
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        List<Phase> missed = [new ApproachNavigationPhase { Fixes = mapFixes, IsMissedApproach = true }];

        Assert.Equal(expectedFt, GoAroundHelper.ResolveClimbBeyondTriggerFt(ctx, missed));
    }

    [Fact]
    public void ManualGoAround_NoOverride_QueuesMapNavigation()
    {
        AircraftState aircraft = MakeAircraft();
        CifpApproachProcedure procedure = MakeProcedure();
        NavigationDatabase fixes = MakeFixLookup();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);
        List<ApproachFix> mapFixes = ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway: null);

        aircraft.Phases!.ActiveApproach = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = "I28",
            AirportCode = "KTEST",
            RunwayId = "28",
            FinalApproachCourse = new TrueHeading(280),
            Procedure = procedure,
            MissedApproachFixes = mapFixes,
        };

        // Add a current phase so ReplaceUpcoming works
        aircraft.Phases.Add(new FinalApproachPhase());
        PhaseContext startCtx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Phases.Start(startCtx);

        var ga = new GoAroundCommand(null, null, null, RunwayHeading: false);
        CommandResult result = PatternCommandHandler.TryGoAround(ga, aircraft, groundLayout: null, 1);

        Assert.True(result.Success);

        // Should have GoAroundPhase + ApproachNavigationPhase
        var phaseTypes = aircraft.Phases.Phases.Select(p => p.GetType()).ToList();
        Assert.Contains(typeof(GoAroundPhase), phaseTypes);
        Assert.Contains(typeof(ApproachNavigationPhase), phaseTypes);
    }

    [Fact]
    public void ManualGoAround_WithAtcOverride_NoMapPhases()
    {
        AircraftState aircraft = MakeAircraft();
        CifpApproachProcedure procedure = MakeProcedure();
        NavigationDatabase fixes = MakeFixLookup();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);
        List<ApproachFix> mapFixes = ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway: null);

        aircraft.Phases!.ActiveApproach = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = "I28",
            AirportCode = "KTEST",
            RunwayId = "28",
            FinalApproachCourse = new TrueHeading(280),
            Procedure = procedure,
            MissedApproachFixes = mapFixes,
        };

        aircraft.Phases.Add(new FinalApproachPhase());
        PhaseContext startCtx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Phases.Start(startCtx);

        // ATC override: explicit heading
        var ga = new GoAroundCommand(new MagneticHeading(090), null, null, RunwayHeading: false);
        CommandResult result = PatternCommandHandler.TryGoAround(ga, aircraft, groundLayout: null, 1);

        Assert.True(result.Success);

        var phaseTypes = aircraft.Phases.Phases.Select(p => p.GetType()).ToList();
        Assert.Contains(typeof(GoAroundPhase), phaseTypes);
        Assert.DoesNotContain(typeof(ApproachNavigationPhase), phaseTypes);
    }

    [Fact]
    public void ManualGoAround_WithAltOnly_KeepsMapPhases()
    {
        AircraftState aircraft = MakeAircraft();
        CifpApproachProcedure procedure = MakeProcedure();
        NavigationDatabase fixes = MakeFixLookup();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);
        List<ApproachFix> mapFixes = ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway: null);

        aircraft.Phases!.ActiveApproach = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = "I28",
            AirportCode = "KTEST",
            RunwayId = "28",
            FinalApproachCourse = new TrueHeading(280),
            Procedure = procedure,
            MissedApproachFixes = mapFixes,
        };

        aircraft.Phases.Add(new FinalApproachPhase());
        PhaseContext startCtx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Phases.Start(startCtx);

        var ga = new GoAroundCommand(null, 5000, null, RunwayHeading: false);
        CommandResult result = PatternCommandHandler.TryGoAround(ga, aircraft, groundLayout: null, 1);

        Assert.True(result.Success);

        GoAroundPhase goAround = Assert.IsType<GoAroundPhase>(aircraft.Phases.CurrentPhase);
        Assert.Contains(aircraft.Phases.Phases, p => p is ApproachNavigationPhase { IsMissedApproach: true });
        Assert.True(goAround.HandsOverAtMissedApproachPoint);
        Assert.Equal(5000, aircraft.Targets.AssignedAltitude);
    }

    [Fact]
    public void PatternTraffic_GoAround_NoMapPhases()
    {
        AircraftState aircraft = MakeAircraft(isPattern: true);
        CifpApproachProcedure procedure = MakeProcedure();
        NavigationDatabase fixes = MakeFixLookup();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);
        List<ApproachFix> mapFixes = ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway: null);

        aircraft.Phases!.ActiveApproach = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = "I28",
            AirportCode = "KTEST",
            RunwayId = "28",
            FinalApproachCourse = new TrueHeading(280),
            Procedure = procedure,
            MissedApproachFixes = mapFixes,
        };

        aircraft.Phases.Add(new FinalApproachPhase());
        PhaseContext startCtx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Phases.Start(startCtx);

        var ga = new GoAroundCommand(null, null, null, RunwayHeading: false);
        CommandResult result = PatternCommandHandler.TryGoAround(ga, aircraft, groundLayout: null, 1);

        Assert.True(result.Success);

        var phaseTypes = aircraft.Phases.Phases.Select(p => p.GetType()).ToList();
        Assert.DoesNotContain(typeof(ApproachNavigationPhase), phaseTypes);
    }

    [Fact]
    public void MapGoAround_TargetAltitude_FromFirstRestriction()
    {
        AircraftState aircraft = MakeAircraft();
        CifpApproachProcedure procedure = MakeProcedure();
        NavigationDatabase fixes = MakeFixLookup();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);
        List<ApproachFix> mapFixes = ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway: null);

        aircraft.Phases!.ActiveApproach = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = "I28",
            AirportCode = "KTEST",
            RunwayId = "28",
            FinalApproachCourse = new TrueHeading(280),
            Procedure = procedure,
            MissedApproachFixes = mapFixes,
        };

        aircraft.Phases.Add(new FinalApproachPhase());
        PhaseContext startCtx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Phases.Start(startCtx);

        var ga = new GoAroundCommand(null, null, null, RunwayHeading: false);
        PatternCommandHandler.TryGoAround(ga, aircraft, groundLayout: null, 1);

        GoAroundPhase? goAroundPhase = aircraft.Phases.Phases.OfType<GoAroundPhase>().FirstOrDefault();
        Assert.NotNull(goAroundPhase);
        Assert.Equal(2000, goAroundPhase.TargetAltitude);
    }

    private static CifpApproachProcedure MakeProcedureWithHold() => MakeProcedure(mapLegs: [MapLeg1, MapLeg2, MapHoldLeg]);

    [Fact]
    public void ExtractMissedApproachHold_ReturnsHoldFromHmLeg()
    {
        CifpApproachProcedure procedure = MakeProcedureWithHold();
        NavigationDatabase fixes = MakeFixLookup();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);

        MissedApproachHold? hold = ApproachCommandHandler.ExtractMissedApproachHold(procedure);

        Assert.NotNull(hold);
        Assert.Equal("MHOLD", hold.FixName);
        Assert.Equal(37.03, hold.FixLat);
        Assert.Equal(-122.10, hold.FixLon);
        // The HM course field (100°M) is the inbound course; with no navaid and no airport record it converts with
        // the modelled declination at the hold fix.
        Assert.Equal((int)Math.Round(100.0 + MagneticDeclination.GetDeclination(37.03, -122.10)) % 360, hold.InboundCourse);
        Assert.True(hold.IsMinuteBased);
        Assert.Equal(TurnDirection.Right, hold.Direction);
    }

    [Fact]
    public void ExtractMissedApproachHold_NoHoldLeg_ReturnsNull()
    {
        CifpApproachProcedure procedure = MakeProcedure(); // only TF legs
        NavigationDatabase fixes = MakeFixLookup();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);

        MissedApproachHold? hold = ApproachCommandHandler.ExtractMissedApproachHold(procedure);

        Assert.Null(hold);
    }

    [Fact]
    public void BuildMissedApproachPhases_WithHold_QueuesHoldingPhase()
    {
        AircraftState aircraft = MakeAircraft();
        CifpApproachProcedure procedure = MakeProcedureWithHold();
        NavigationDatabase fixes = MakeFixLookup();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);
        List<ApproachFix> mapFixes = ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway: null);
        MissedApproachHold? mapHold = ApproachCommandHandler.ExtractMissedApproachHold(procedure);

        aircraft.Phases!.ActiveApproach = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = "I28",
            AirportCode = "KTEST",
            RunwayId = "28",
            FinalApproachCourse = new TrueHeading(280),
            Procedure = procedure,
            MissedApproachFixes = mapFixes,
            MapHold = mapHold,
        };

        List<Phase> result = ApproachCommandHandler.BuildMissedApproachPhases(aircraft);

        Assert.Equal(2, result.Count);
        Assert.IsType<ApproachNavigationPhase>(result[0]);
        Assert.IsType<HoldingPatternPhase>(result[1]);
        var holdPhase = (HoldingPatternPhase)result[1];
        Assert.Equal("MHOLD", holdPhase.FixName);
        Assert.Null(holdPhase.MaxCircuits);
    }

    [Fact]
    public void BuildMissedApproachPhases_NoHold_NoHoldingPhase()
    {
        AircraftState aircraft = MakeAircraft();
        CifpApproachProcedure procedure = MakeProcedure(); // no hold leg
        NavigationDatabase fixes = MakeFixLookup();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);
        List<ApproachFix> mapFixes = ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway: null);

        aircraft.Phases!.ActiveApproach = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = "I28",
            AirportCode = "KTEST",
            RunwayId = "28",
            FinalApproachCourse = new TrueHeading(280),
            Procedure = procedure,
            MissedApproachFixes = mapFixes,
            MapHold = null,
        };

        List<Phase> result = ApproachCommandHandler.BuildMissedApproachPhases(aircraft);

        Assert.Single(result);
        Assert.IsType<ApproachNavigationPhase>(result[0]);
    }

    [Fact]
    public void ManualGoAround_WithHold_QueuesFullSequence()
    {
        AircraftState aircraft = MakeAircraft();
        CifpApproachProcedure procedure = MakeProcedureWithHold();
        NavigationDatabase fixes = MakeFixLookup();
        using IDisposable _ = NavigationDatabase.ScopedOverride(fixes);
        List<ApproachFix> mapFixes = ApproachCommandHandler.BuildMissedApproachFixes(procedure, runway: null);
        MissedApproachHold? mapHold = ApproachCommandHandler.ExtractMissedApproachHold(procedure);

        aircraft.Phases!.ActiveApproach = new ApproachClearance
        {
            TransitionName = null,
            ApproachId = "I28",
            AirportCode = "KTEST",
            RunwayId = "28",
            FinalApproachCourse = new TrueHeading(280),
            Procedure = procedure,
            MissedApproachFixes = mapFixes,
            MapHold = mapHold,
        };

        aircraft.Phases.Add(new FinalApproachPhase());
        PhaseContext startCtx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Phases.Start(startCtx);

        var ga = new GoAroundCommand(null, null, null, RunwayHeading: false);
        PatternCommandHandler.TryGoAround(ga, aircraft, groundLayout: null, 1);

        var phaseTypes = aircraft.Phases.Phases.Select(p => p.GetType()).ToList();
        Assert.Contains(typeof(GoAroundPhase), phaseTypes);
        Assert.Contains(typeof(ApproachNavigationPhase), phaseTypes);
        Assert.Contains(typeof(HoldingPatternPhase), phaseTypes);

        // Verify order: GoAround before ApproachNav before Holding
        int gaIdx = phaseTypes.IndexOf(typeof(GoAroundPhase));
        int navIdx = phaseTypes.IndexOf(typeof(ApproachNavigationPhase));
        int holdIdx = phaseTypes.IndexOf(typeof(HoldingPatternPhase));
        Assert.True(gaIdx < navIdx);
        Assert.True(navIdx < holdIdx);
    }
}
