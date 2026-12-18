using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3884: <c>CTO ODPnn</c> flies the airport's textual obstacle departure from the committed ZOA <c>Odps</c> files, and
/// <c>CTO ODPnn</c> / <c>CTO VCOAnn</c> are refused, with nothing about the aircraft changed, where the procedure cannot be flown.
/// Aircraft are spawned lined up on the runway on real navdata, as <see cref="NimiRadarVectorsSidTests"/> spawns them.
/// </summary>
public class CtoOdpTests
{
    private readonly ITestOutputHelper _output;

    public CtoOdpTests(ITestOutputHelper output)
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

    private static void AssertLeg(ProcedureLeg leg, ProcedureLegType type, double course, double? altitude, TurnDirection? turn)
    {
        Assert.Equal(type, leg.Type);
        Assert.Equal(course, leg.CourseMagnetic);
        Assert.Equal(altitude, leg.TargetAltitudeFt);
        Assert.Equal(turn, leg.Turn);
    }

    /// <summary>
    /// Flies the aircraft from its takeoff clearance until its DepartureProcedurePhase hands over, and returns at the hand-over
    /// tick, before that second's physics.
    /// </summary>
    private void FlyUntilTheProcedureHandsOver(AircraftState ac) => FlyUntilTheProcedureHandsOver(ac, _ => { });

    /// <summary>
    /// As <see cref="FlyUntilTheProcedureHandsOver(AircraftState)"/>, running <paramref name="onProcedureStart"/> once, on the
    /// first tick the DepartureProcedurePhase is current.
    /// </summary>
    private void FlyUntilTheProcedureHandsOver(AircraftState ac, Action<AircraftState> onProcedureStart) =>
        FlyUntilTheProcedureHandsOver(ac, onProcedureStart, _ => { }, 1200);

    /// <summary>
    /// As <see cref="FlyUntilTheProcedureHandsOver(AircraftState, Action{AircraftState})"/>, running <paramref name="eachTick"/>
    /// after every tick's phases (the hand-over tick included), for at most <paramref name="seconds"/>.
    /// </summary>
    private void FlyUntilTheProcedureHandsOver(AircraftState ac, Action<AircraftState> onProcedureStart, Action<AircraftState> eachTick, int seconds)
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

            if (inProcedure && !sawProcedure)
            {
                onProcedureStart(ac);
            }

            sawProcedure |= inProcedure;
            FlightPhysics.Update(ac, 1.0);
        }

        Assert.Fail($"the DepartureProcedurePhase never handed over (saw it: {sawProcedure})");
    }

    private void AssertRefused(AircraftState ac, string text, string expected, int? altitude)
    {
        List<Phase> before = [.. ac.Phases!.Phases];

        CommandResult result = Cto(ac, text, altitude);

        Assert.False(result.Success);
        Assert.Equal(expected, result.Message);
        Assert.Equal(before, ac.Phases.Phases, ReferenceEqualityComparer.Instance);
        Assert.Null(Climb(ac).Departure);
        Assert.Null(ac.Phases.DepartureClearance);
    }

    [Fact]
    public void Merced31_FliesTheHeadingToAltitudeThenTheRoute()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");

        CommandResult result = Cto(ac, "CTO ODP31", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Cleared for takeoff runway 31, obstacle departure procedure", result.Message);
        InitialClimbPhase climb = Climb(ac);
        AssertLeg(Assert.Single(climb.DepartureProcedureLegs!), ProcedureLegType.HeadingToAltitude, 306, 1100, null);
        Assert.Equal(["FRA"], climb.DepartureRoute.Select(t => t.Name));
        Assert.Null(climb.DepartureSidId);
        Assert.IsType<OdpDeparture>(climb.Departure);
    }

    [Fact]
    public void Mer31_FlownPastTheVaAltitude_TurnsRightOnCourseToFra()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");
        Assert.True(Cto(ac, "CTO ODP31", null).Success);

        FlyUntilTheProcedureHandsOver(ac);

        Assert.Equal(TurnDirection.Right, ac.Targets.PreferredTurnDirection);
        Assert.Equal("FRA", ac.Targets.NavigationRoute[0].Name);
    }

    [Fact]
    public void O41Rwy18_AfterEmber_RouteAheadDropsIlaBehind()
    {
        AircraftState ac = Spawn("O41", "I S P 18 ILA.MYV");
        Assert.True(Cto(ac, "CTO ODP18", null).Success);

        FlyUntilTheProcedureHandsOver(ac);

        Assert.Equal(["MYV"], ac.Targets.NavigationRoute.Select(t => t.Name));
    }

    [Fact]
    public void O41Rwy18_CrossingSpeedOnIlaDuringTheOdp_IsRestoredWhenIlaIsDroppedAtHandover()
    {
        AircraftState ac = Spawn("O41", "I S P 18 ILA.MYV");
        Assert.True(Cto(ac, "CTO ODP18", null).Success);
        NavigationTarget? ila = null;

        FlyUntilTheProcedureHandsOver(
            ac,
            aircraft =>
            {
                CrossIlaAt140(aircraft);
                ila = Assert.Single(Assert.IsType<DepartureProcedurePhase>(aircraft.Phases!.CurrentPhase).PostRoute, t => t.Name == "ILA");
                Assert.True(NavigationCommandHandler.HasSpeedRevert(ila), "setup: the CFIX left no speed revert on ILA");
                Assert.Equal(140, aircraft.Targets.AssignedSpeed);
            }
        );

        Assert.Equal(["MYV"], ac.Targets.NavigationRoute.Select(t => t.Name));
        Assert.NotNull(ila);
        Assert.Equal(150, ac.Targets.AssignedSpeed);
        Assert.Equal(150, ac.Targets.TargetSpeed);
    }

    private void CrossIlaAt140(AircraftState ac)
    {
        DispatchCompound(ac, "SPD 150");
        DispatchCompound(ac, "CFIX ILA A080 140");
    }

    private void DispatchCompound(AircraftState ac, string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, $"parse failed for '{text}': {parsed.Reason}");
        CommandResult result = CommandDispatcher.DispatchCompound(
            Assert.IsType<CompoundCommand>(parsed.Value),
            ac,
            TestDispatch.Context(Random.Shared)
        );
        _output.WriteLine($"{text}: Success={result.Success} Message={result.Message}");
        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public void ProcedureLegDto_RoundTripsOnCourseTurnAndJoinsRouteAhead()
    {
        var last = new ProcedureLeg
        {
            Type = ProcedureLegType.HeadingToAltitude,
            CourseMagnetic = 306,
            TargetAltitudeFt = 1100,
            OnCourseTurn = TurnDirection.Left,
            JoinsRouteAhead = true,
        };
        var plain = new ProcedureLeg
        {
            Type = ProcedureLegType.HeadingToAltitude,
            CourseMagnetic = 306,
            TargetAltitudeFt = 1100,
        };

        var restored = ProcedureLeg.FromSnapshot(
            JsonSerializer.Deserialize<ProcedureLegDto>(
                JsonSerializer.Serialize(last.ToSnapshot(), RecordingJsonOptions.Default),
                RecordingJsonOptions.Default
            )!
        );
        string plainJson = JsonSerializer.Serialize(plain.ToSnapshot(), RecordingJsonOptions.Default);

        Assert.Equal(TurnDirection.Left, restored.OnCourseTurn);
        Assert.True(restored.JoinsRouteAhead);
        Assert.DoesNotContain("OnCourseTurn", plainJson, StringComparison.Ordinal);
        Assert.DoesNotContain("JoinsRouteAhead", plainJson, StringComparison.Ordinal);
        var plainRestored = ProcedureLeg.FromSnapshot(JsonSerializer.Deserialize<ProcedureLegDto>(plainJson, RecordingJsonOptions.Default)!);
        Assert.Null(plainRestored.OnCourseTurn);
        Assert.False(plainRestored.JoinsRouteAhead);
    }

    [Fact]
    public void MoffettField32L_FliesBothHeadingLegs()
    {
        AircraftState ac = Spawn("KNUQ", "I S P 32L OSI");

        CommandResult result = Cto(ac, "CTO ODP32L", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        AssertLeg(legs[0], ProcedureLegType.HeadingToAltitude, 322, 700, null);
        AssertLeg(legs[1], ProcedureLegType.HeadingToAltitude, 140, 4700, TurnDirection.Right);
    }

    [Fact]
    public void Montague36_FliesTheHeadingToInterceptThenTheCourseToIla()
    {
        AircraftState ac = Spawn("O41", "I S P 36 ILA.MYV");

        CommandResult result = Cto(ac, "CTO ODP36", null);

        Assert.True(result.Success, result.Message);
        InitialClimbPhase climb = Climb(ac);
        List<ProcedureLeg> legs = climb.DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        AssertLeg(legs[0], ProcedureLegType.HeadingToIntercept, 320, null, TurnDirection.Left);
        AssertLeg(legs[1], ProcedureLegType.CourseToFix, 325, null, null);
        Assert.Equal("ILA", legs[1].FixName);
        Assert.Equal(["ILA", "MYV"], climb.DepartureRoute.Select(t => t.Name));
    }

    [Fact]
    public void SanJose30L_FliesTheHeadingThenTheCourseToOakland()
    {
        AircraftState ac = Spawn("KSJC", "I S P 30L OAK");

        CommandResult result = Cto(ac, "CTO ODP30L", null);

        Assert.True(result.Success, result.Message);
        InitialClimbPhase climb = Climb(ac);
        List<ProcedureLeg> legs = climb.DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        AssertLeg(legs[0], ProcedureLegType.HeadingToAltitude, 315, 2000, null);
        AssertLeg(legs[1], ProcedureLegType.CourseToFix, 312, null, null);
        Assert.Equal("OAK", legs[1].FixName);
        Assert.Equal(["OAK"], climb.DepartureRoute.Select(t => t.Name));
    }

    [Fact]
    public void Monterey10L_RouteSnsAlone_NoMeaKnownForTheHold_IsRefused()
    {
        AircraftState ac = Spawn("KMRY", "I S P 10L SNS");

        AssertRefused(
            ac,
            "CTO ODP10L",
            $"The runway 10L obstacle departure at {AirportOf(ac)} climbs to the MEA/MCA at SNS for the route of flight, "
                + "and no MEA/MCA is known for the filed route from SNS",
            null
        );
    }

    [Fact]
    public void Monterey10L_SnsV25Casra_ReachesTheMeaBeforeSns_CrossesSnsAtTheMea() =>
        AssertFliesTheClimbHold(new ClimbHoldCase("KMRY", "I S P 10L SNS.V25.CASRA", "10L", "SNS", 5500, "CASRA"), holds: false);

    [Fact]
    public void Fresno29L_FraV230Nivee_CrossingAt6000MeetsTheMea_FliesNoHold()
    {
        AircraftState ac = Spawn("KFAT", "I S P 29L FRA.V230.NIVEE");

        CommandResult result = Cto(ac, "CTO ODP29L", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Cleared for takeoff runway 29L, obstacle departure procedure", result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.DoesNotContain(legs, l => l.Type == ProcedureLegType.HoldToAltitude);
        AssertAtOrAbove(legs[^1], ProcedureLegType.CourseToFix, "FRA", 6000);
        FlyCrossingTheFix(ac, legs[^1].FixPosition!.Value, 6000, "NIVEE", expectHold: false);
    }

    [Fact]
    public void Placerville23_HnwV338Swr_ClimbsInTheHnwHoldToTheMea() =>
        AssertFliesTheClimbHold(new ClimbHoldCase("KPVF", "I S P 23 HNW.V338.SWR", "23", "HNW", 11200, "SWR"), holds: true);

    /// <summary>
    /// Firebaugh 12 intercepts PXN R-061 to MENDO inbound (course 241) and hands over at MENDO; the spawn type reaches 3000
    /// before MENDO, so it flies no lap of the climb hold.
    /// </summary>
    [Fact]
    public void Firebaugh12_Prb_FliesInboundToMendoAndCrossesItAt3000() =>
        AssertFliesTheClimbHold(new ClimbHoldCase("F34", "I S P 12 PRB", "12", "MENDO", 3000, "PRB"), holds: false);

    /// <summary>
    /// Oakdale 10 intercepts LIN R-124 to WRAPS inbound (course 304) and hands over at WRAPS; the spawn type reaches 4000
    /// before WRAPS, so it flies no lap of the climb hold.
    /// </summary>
    [Fact]
    public void Oakdale10_WrapsV23Honez_FliesInboundToWrapsAndCrossesItAt4000() =>
        AssertFliesTheClimbHold(new ClimbHoldCase("O27", "I S P 10 WRAPS.V23.HONEZ", "10", "WRAPS", 4000, "HONEZ"), holds: false);

    [Fact]
    public void Oakdale10_WrapsV23Honez_EndsInTheWrapsHoldToTheMea() =>
        AssertClearedWithTheClimbHold("O27", "I S P 10 WRAPS.V23.HONEZ", "10", "WRAPS", 4000);

    [Fact]
    public void HalfMoonBay12_Osi_Reaches5100BeforeOsi_CrossesOsiAt5100() =>
        AssertFliesTheClimbHold(new ClimbHoldCase("KHAF", "I S P 12 OSI", "12", "OSI", 5100, null), holds: false);

    [Fact]
    public void SilverSprings6_JetOnHznV32Hotic_ReachesHznAboveTheMea_FliesNoHold()
    {
        AircraftState ac = Spawn("KSPZ", "I L J 6 HZN.V32.HOTIC");

        CommandResult result = Cto(ac, "CTO ODP6", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Cleared for takeoff runway 6, obstacle departure procedure", result.Message);
        ProcedureLeg hold = Assert.Single(Climb(ac).DepartureProcedureLegs!, l => l.Type == ProcedureLegType.HoldToAltitude);
        AssertAtOrAbove(hold, ProcedureLegType.HoldToAltitude, "HZN", 8000);
        Assert.Equal(8000, hold.TargetAltitudeFt);
        FlyCrossingTheFix(ac, hold.FixPosition!.Value, 8000, "HOTIC", expectHold: false);
    }

    [Fact]
    public void Concord13L_AirwayIntercept_IsRefused()
    {
        AircraftState ac = Spawn("KCIC", "I S P 13L RBL");

        AssertRefused(
            ac,
            "CTO ODP13L",
            $"The runway 13L obstacle departure at {AirportOf(ac)} needs an airway intercept, which YAAT does not fly yet",
            null
        );
    }

    [Fact]
    public void Stockton_NoOdpFile_IsRefused()
    {
        AircraftState ac = Spawn("KSCK", "I S P 29R ECA");

        AssertRefused(ac, "CTO ODP29R", $"No obstacle departure procedure is coded for {AirportOf(ac)}", null);
    }

    [Fact]
    public void Merced_Vcoa31_NonePublished_IsRefused()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");

        AssertRefused(ac, "CTO VCOA31", $"No VCOA is published for runway 31 at {AirportOf(ac)}", null);
    }

    [Fact]
    public void Merced_Vcoa13_Published_Flies()
    {
        AircraftState ac = Spawn("KMER", "I S P 13 FRA");

        CommandResult result = Cto(ac, "CTO VCOA13", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal(ProcedureLegType.ClimbOverAirport, Climb(ac).DepartureProcedureLegs![0].Type);
    }

    [Fact]
    public void MoffettField32L_FiledBelowTheOdpClimb_IsRefused_AndTheOfferAgrees()
    {
        AircraftState ac = Spawn("KNUQ", "I S P 32L OSI");
        ac.FlightPlan.Altitude = PlannedAltitude.Ifr(4_000);
        string expected = $"The runway 32L obstacle departure at {AirportOf(ac)} climbs to 4,700; the filed altitude 4,000 is below it";

        Assert.Equal(expected, OdpAvailability.Odp(OdpRequest.From(ac), "32L").Refusal);
        AssertRefused(ac, "CTO ODP32L", expected, null);
    }

    [Theory]
    [InlineData(4_700, null)]
    [InlineData(null, null)]
    [InlineData(4_000, 5_000)]
    public void MoffettField32L_FiledAtOrAboveTheOdpClimb_NoneFiled_OrAnAltitudeAssigned_Flies(int? filed, int? assigned)
    {
        AircraftState ac = Spawn("KNUQ", "I S P 32L OSI");
        ac.FlightPlan.Altitude = (filed is { } feet) ? PlannedAltitude.Ifr(feet) : PlannedAltitude.None;

        CommandResult result = Cto(ac, "CTO ODP32L", assigned);

        Assert.True(result.Success, result.Message);
        Assert.NotEmpty(Climb(ac).DepartureProcedureLegs ?? []);
    }

    [Fact]
    public void MoffettField32L_AssignedAltitudeBelowTheOdpClimb_IsRefused()
    {
        AircraftState ac = Spawn("KNUQ", "I S P 32L OSI");

        AssertRefused(
            ac,
            "CTO ODP32L",
            $"The runway 32L obstacle departure at {AirportOf(ac)} climbs to 4,700; climb and maintain 3,000 is below it",
            altitude: 3000
        );
    }

    [Fact]
    public void Merced31_HeadingGivenToAClauseThatAssignsNone_IsRefused()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");

        AssertRefused(ac, "CTO ODP31 270", $"The runway 31 obstacle departure at {AirportOf(ac)} assigns no heading: use CTO ODP31", null);
    }

    [Fact]
    public void Merced_Vcoa13_VfrAircraft_IsRefused()
    {
        AircraftState ac = Spawn("KMER", "I S P 13 FRA");
        ac.FlightPlan.FlightRules = "VFR";

        AssertRefused(ac, "CTO VCOA13", "CTO VCOA is an IFR departure procedure; the aircraft is VFR", null);
    }

    [Fact]
    public void Merced31_SvfrAircraft_IsRefusedAsVfr()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");
        ac.FlightPlan.FlightRules = "SVFR";

        AssertRefused(ac, "CTO ODP31", "CTO ODP is an IFR departure procedure; the aircraft is VFR", null);
    }

    [Fact]
    public void MoffettField14L_ClimbToTheMeaAtOsi_IsRefused()
    {
        AircraftState ac = Spawn("KNUQ", "I S P 14L OSI");

        AssertRefused(
            ac,
            "CTO ODP14L",
            $"The runway 14L obstacle departure at {AirportOf(ac)} climbs to the MEA at OSI for the route of flight, "
                + "and no MEA is known for the filed route from OSI",
            null
        );
    }

    [Fact]
    public void Merced31_VfrAircraft_IsRefused()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");
        ac.FlightPlan.FlightRules = "VFR";

        AssertRefused(ac, "CTO ODP31", "CTO ODP is an IFR departure procedure; the aircraft is VFR", null);
    }

    [Fact]
    public void Merced31_RouteAmendedAfterCtoOdp_KeepsTheOdpLegs()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");
        Assert.True(Cto(ac, "CTO ODP31", null).Success);

        ac.FlightPlan.Route = "LIN";
        DepartureClearanceHandler.RefreshStoredDepartureClearance(ac);
        DepartureClearanceHandler.RefreshPendingInitialClimbPhases(ac);

        InitialClimbPhase climb = Climb(ac);
        Assert.IsType<OdpDeparture>(climb.Departure);
        AssertLeg(Assert.Single(climb.DepartureProcedureLegs!), ProcedureLegType.HeadingToAltitude, 306, 1100, null);
        Assert.Equal(["LIN"], climb.DepartureRoute.Select(t => t.Name));
    }

    [Fact]
    public void Merced31_FiledBelowAssignedAbove_RouteAmendedWhileTheClimbIsPending_TakesTheNewRoute()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");
        ac.FlightPlan.Altitude = PlannedAltitude.Ifr(1_000);
        Assert.True(Cto(ac, "CTO ODP31", 3_000).Success);

        ac.FlightPlan.Route = "LIN";
        DepartureClearanceHandler.RefreshStoredDepartureClearance(ac);
        DepartureClearanceHandler.RefreshPendingInitialClimbPhases(ac);

        InitialClimbPhase climb = Climb(ac);
        AssertLeg(Assert.Single(climb.DepartureProcedureLegs!), ProcedureLegType.HeadingToAltitude, 306, 1100, null);
        Assert.Equal(["LIN"], climb.DepartureRoute.Select(t => t.Name));
    }

    [Fact]
    public void SanJose30L_NoFiledRoute_HeadsForTheDestinationAfterOakland()
    {
        AircraftState ac = Spawn("KSJC", "I S P 30L OAK");
        ac.FlightPlan.Route = "";
        ac.FlightPlan.Destination = "KSAC";
        ac.ClearedDestination = "KSAC";

        CommandResult result = Cto(ac, "CTO ODP30L", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal(["OAK", "KSAC"], Climb(ac).DepartureRoute.Select(t => t.Name));
    }

    [Fact]
    public void Merced31_AmendmentLeavesTheOdpUnresolved_KeepsTheEarlierRouteAndWarnsOnce()
    {
        AircraftState ac = Spawn("KMER", "I S P 31 FRA");
        Assert.True(Cto(ac, "CTO ODP31", null).Success);
        var capture = WarningLogCapture.Install();

        ac.FlightPlan.FlightRules = "VFR";
        ac.FlightPlan.Route = "LIN";
        DepartureClearanceHandler.RefreshStoredDepartureClearance(ac);
        DepartureClearanceHandler.RefreshPendingInitialClimbPhases(ac);

        InitialClimbPhase climb = Climb(ac);
        AssertLeg(Assert.Single(climb.DepartureProcedureLegs!), ProcedureLegType.HeadingToAltitude, 306, 1100, null);
        Assert.Equal(["FRA"], climb.DepartureRoute.Select(t => t.Name));
        string warning = Assert.Single(capture.Warnings, w => w.Contains("obstacle departure", StringComparison.Ordinal));
        Assert.Equal(
            $"{ac.Callsign}: the amended route leaves the runway 31 obstacle departure unresolved "
                + "(CTO ODP is an IFR departure procedure; the aircraft is VFR); the departure keeps its earlier route",
            warning
        );
    }

    [Fact]
    public void Oakland28R_HeadingCtoThenRvSidAmendment_KeepsNoRouteAndNoSidHeading()
    {
        AircraftState ac = Spawn("KOAK", "I S P 28R SAC");
        var cto = new ClearedForTakeoffCommand(new FlyHeadingDeparture(new MagneticHeading(270), null));
        CommandResult result = CommandDispatcher.Dispatch(cto, ac, TestDispatch.Context(Random.Shared));
        Assert.True(result.Success, result.Message);

        ac.FlightPlan.Route = "NIMI6 OAK SAU";
        DepartureClearanceHandler.RefreshPendingInitialClimbPhases(ac);

        InitialClimbPhase climb = Climb(ac);
        Assert.IsType<FlyHeadingDeparture>(climb.Departure);
        Assert.Empty(climb.DepartureRoute);
        Assert.Null(climb.SidDepartureHeadingMagnetic);
    }

    [Fact]
    public void SantaRosa14_HeadingInsideTheRange_FliesItToTheRangeAltitudeThenOnCourse()
    {
        AircraftState ac = Spawn("KSTS", "I S P 14 ENI");

        CommandResult result = Cto(ac, "CTO ODP14 200", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        AssertLeg(leg, ProcedureLegType.HeadingToAltitude, 200, 2500, null);
        Assert.True(leg.JoinsRouteAhead);
    }

    [Fact]
    public void SantaRosa14_HeadingOutsideTheRange_IsRefused()
    {
        AircraftState ac = Spawn("KSTS", "I S P 14 ENI");

        AssertRefused(
            ac,
            "CTO ODP14 090",
            $"Heading 090 is outside the runway 14 obstacle departure at {AirportOf(ac)}: it climbs on a heading between 110 and 315 clockwise",
            null
        );
    }

    [Fact]
    public void SantaRosa14_NoHeading_IsRefusedAskingForOne()
    {
        AircraftState ac = Spawn("KSTS", "I S P 14 ENI");

        AssertRefused(
            ac,
            "CTO ODP14",
            $"CTO ODP14 needs an initial heading: the runway 14 obstacle departure at {AirportOf(ac)} climbs on a heading between 110 and 315 "
                + "clockwise. Give it as CTO ODP14 HHH",
            null
        );
    }

    [Fact]
    public void SantaRosa2_HeadingInsideTheRange_FliesALeftTurnToTheRangeAltitude()
    {
        AircraftState ac = Spawn("KSTS", "I S P 2 ENI");

        CommandResult result = Cto(ac, "CTO ODP2 200", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        AssertLeg(leg, ProcedureLegType.HeadingToAltitude, 200, 2100, TurnDirection.Left);
        Assert.True(leg.JoinsRouteAhead);
    }

    [Fact]
    public void Beale15_HeadingInsideARangeWithNoAltitude_HoldsTheHeading()
    {
        AircraftState ac = Spawn("KBAB", "I S P 15 MYV");

        CommandResult result = Cto(ac, "CTO ODP15 120", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        AssertLeg(leg, ProcedureLegType.HeadingToManual, 120, null, null);
        Assert.False(leg.JoinsRouteAhead);
    }

    [Fact]
    public void Modesto28L_NoHeading_IsRefusedNamingTheRangeAcrossNorth()
    {
        AircraftState ac = Spawn("KMOD", "I S P 28L ECA");

        CommandResult result = Cto(ac, "CTO ODP28L", null);

        Assert.False(result.Success);
        Assert.StartsWith("CTO ODP28L needs an initial heading: ", result.Message, StringComparison.Ordinal);
        Assert.Contains("between 256 and 109 clockwise", result.Message, StringComparison.Ordinal);
    }

    private static void AssertYubba1Legs(List<ProcedureLeg>? legs)
    {
        Assert.NotNull(legs);
        Assert.Collection(
            legs,
            va =>
            {
                Assert.Equal(ProcedureLegType.HeadingToAltitude, va.Type);
                Assert.Equal(68, va.CourseMagnetic!.Value, 0);
                Assert.Equal(2400, va.TargetAltitudeFt);
            },
            vi =>
            {
                Assert.Equal(ProcedureLegType.HeadingToIntercept, vi.Type);
                Assert.Equal(310, vi.CourseMagnetic!.Value, 1);
                Assert.Equal(TurnDirection.Left, vi.Turn);
            },
            cfMyv =>
            {
                Assert.Equal(ProcedureLegType.CourseToFix, cfMyv.Type);
                Assert.Equal("MYV", cfMyv.FixName);
                Assert.Equal(263, cfMyv.CourseMagnetic!.Value, 1);
            },
            cfYubba =>
            {
                Assert.Equal(ProcedureLegType.CourseToFix, cfYubba.Type);
                Assert.Equal("YUBBA", cfYubba.FixName);
                Assert.Equal(263.4, cfYubba.CourseMagnetic!.Value, 1);
            }
        );
    }

    [Fact]
    public void Auburn7_ReferralOdp_FliesTheYubba1Departure()
    {
        AircraftState ac = Spawn("KAUN", "I S P 7 MYV");

        CommandResult result = Cto(ac, "CTO ODP7", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Cleared for takeoff runway 7, obstacle departure procedure, flying the YUBBA1 departure", result.Message);
        InitialClimbPhase climb = Climb(ac);
        AssertYubba1Legs(climb.DepartureProcedureLegs);
        Assert.Equal("YUBBA1", climb.DepartureSidId);
    }

    [Fact]
    public void Truckee29_ReferralOdp_FliesTheTruck5Departure()
    {
        AircraftState ac = Spawn("KTRK", "I S P 29 FMG");

        CommandResult result = Cto(ac, "CTO ODP29", null);

        Assert.True(result.Success, result.Message);
        InitialClimbPhase climb = Climb(ac);
        Assert.NotEmpty(climb.DepartureProcedureLegs!);
        Assert.Equal("TRUCK5", climb.DepartureSidId);
    }

    [Fact]
    public void Auburn7_PlainCto_FiledYubba1_FliesItAsAFiledSid()
    {
        AircraftState ac = Spawn("KAUN", "I S P 7 YUBBA1.MYV");

        CommandResult result = Cto(ac, "CTO", null);

        Assert.True(result.Success, result.Message);
        InitialClimbPhase climb = Climb(ac);
        Assert.Equal("YUBBA1", climb.DepartureSidId);
        AssertYubba1Legs(climb.DepartureProcedureLegs);
        Assert.DoesNotContain("YUBBA1", climb.DepartureRoute.Select(t => t.Name));
    }

    [Fact]
    public void Truckee29_PlainCto_FiledTruck5_FliesItAsAFiledSid()
    {
        AircraftState ac = Spawn("KTRK", "I S P 29 TRUCK5.FMG");

        CommandResult result = Cto(ac, "CTO", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("TRUCK5", Climb(ac).DepartureSidId);
    }

    [Fact]
    public void Auburn7_ReferralOdp_FiledYubba1_FliesTheFiledDeparture()
    {
        AircraftState ac = Spawn("KAUN", "I S P 7 YUBBA1.MYV");

        CommandResult result = Cto(ac, "CTO ODP7", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Cleared for takeoff runway 7, obstacle departure procedure, flying the YUBBA1 departure", result.Message);
        InitialClimbPhase climb = Climb(ac);
        AssertYubba1Legs(climb.DepartureProcedureLegs);
        Assert.Equal("YUBBA1", climb.DepartureSidId);
        Assert.DoesNotContain("YUBBA1", climb.DepartureRoute.Select(t => t.Name));
    }

    [Fact]
    public void ReidHillview31L_FiledTheOtherRunwaysChartedOdp_IsRefusedNamingIt()
    {
        AircraftState ac = Spawn("KRHV", "I S P 31L HENCE1.SJC");

        AssertRefused(ac, "CTO ODP31L", $"HENCE1 is filed; the runway 31L obstacle departure at {AirportOf(ac)} is the DECOT1 departure", null);
    }

    [Fact]
    public void HalfMoonBay12_FiledAChartedOdpOnATextualRunway_IsRefusedNamingIt()
    {
        AircraftState ac = Spawn("KHAF", "I S P 12 SEEMS1.OSI");

        AssertRefused(ac, "CTO ODP12", $"SEEMS1 is filed; the runway 12 obstacle departure at {AirportOf(ac)} is not the SEEMS1 departure", null);
    }

    [Fact]
    public void Petaluma29_ReferralTheNavigationDataDoesNotCarry_IsRefused()
    {
        AircraftState ac = Spawn("O69", "I S P 29 STS");

        AssertRefused(
            ac,
            "CTO ODP29",
            $"The runway 29 obstacle departure at {AirportOf(ac)} is the SCAGGS ISLAND departure, which the navigation data does not carry",
            null
        );
    }

    [Fact]
    public void Reno8_ReferralWithNoTransitionForTheRunway_IsRefused()
    {
        AircraftState ac = Spawn("KRNO", "I S P 8 FMG");

        AssertRefused(ac, "CTO ODP8", "The SPRKS1 departure has no transition for runway 8", null);
    }

    [Fact]
    public void Auburn7_ReferralOdpWithAnAltitude_NamesTheDepartureBeforeTheClimb()
    {
        AircraftState ac = Spawn("KAUN", "I S P 7 MYV");

        CommandResult result = Cto(ac, "CTO ODP7", 5000);

        Assert.True(result.Success, result.Message);
        Assert.Equal(
            "Cleared for takeoff runway 7, obstacle departure procedure, flying the YUBBA1 departure, climb and maintain 5,000",
            result.Message
        );
    }

    [Fact]
    public void SantaRosa14_HeadingInsideTheRange_AssignedAltitudeBelowTheRangeAltitude_IsRefused()
    {
        AircraftState ac = Spawn("KSTS", "I S P 14 ENI");

        AssertRefused(
            ac,
            "CTO ODP14 200",
            $"The runway 14 obstacle departure at {AirportOf(ac)} climbs to 2,500; climb and maintain 2,000 is below it",
            altitude: 2000
        );
    }

    [Fact]
    public void Modesto28L_HeadingAcrossNorth_FliesIt()
    {
        AircraftState ac = Spawn("KMOD", "I S P 28L ECA");

        CommandResult result = Cto(ac, "CTO ODP28L 010", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        AssertLeg(leg, ProcedureLegType.HeadingToManual, 10, null, null);
        Assert.False(leg.JoinsRouteAhead);

        AircraftState north = Spawn("KMOD", "I S P 28L ECA");
        CommandResult northResult = Cto(north, "CTO ODP28L 360", null);
        Assert.True(northResult.Success, northResult.Message);
        Assert.Equal(ProcedureLegType.HeadingToManual, Assert.Single(Climb(north).DepartureProcedureLegs!).Type);
    }

    [Fact]
    public void Modesto28L_HeadingOutsideTheRangeAcrossNorth_IsRefused()
    {
        AircraftState ac = Spawn("KMOD", "I S P 28L ECA");

        CommandResult result = Cto(ac, "CTO ODP28L 200", null);

        Assert.False(result.Success);
        Assert.StartsWith(
            $"Heading 200 is outside the runway 28L obstacle departure at {AirportOf(ac)}: it climbs on a heading between 256 and 109 clockwise",
            result.Message,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("")]
    public void Auburn7_ReferralOdp_NoDepartureAirportInTheFlightPlan_IsRefused(string departure)
    {
        AircraftState ac = Spawn("KAUN", "I S P 7 MYV");
        ac.FlightPlan.Departure = departure;

        AssertRefused(ac, "CTO ODP7", "The YUBBA1 departure needs a departure airport in the flight plan", null);
    }

    [Fact]
    public void Truckee29_ReferralOdp_FiledOrdinarySid_DropsItAndFliesTheReferral()
    {
        AircraftState ac = Spawn("KTRK", "I S P 29 MOWGL2.FMG");
        AircraftState plain = Spawn("KTRK", "I S P 29 FMG");

        CommandResult result = Cto(ac, "CTO ODP29", null);
        Assert.True(Cto(plain, "CTO ODP29", null).Success);

        Assert.True(result.Success, result.Message);
        InitialClimbPhase climb = Climb(ac);
        Assert.Equal("TRUCK5", climb.DepartureSidId);
        Assert.DoesNotContain("MOWGL2", climb.DepartureRoute.Select(t => t.Name));
        Assert.Equal(Climb(plain).DepartureRoute.Select(t => t.Name), climb.DepartureRoute.Select(t => t.Name));
    }

    [Fact]
    public void IsSameProcedure_MatchesAnyVersionOfTheReferredSid()
    {
        var hence = new Yaat.Sim.Data.Odps.OdpReferralEntry { Name = "HENCE", SidId = "HENCE1" };
        var unresolved = new Yaat.Sim.Data.Odps.OdpReferralEntry { Name = "SCAGGS ISLAND", SidId = null };

        Assert.True(OdpRouteResolver.IsSameProcedure("HENCE1", hence));
        Assert.True(OdpRouteResolver.IsSameProcedure("HENCE2", hence));
        Assert.False(OdpRouteResolver.IsSameProcedure("DECOT1", hence));
        Assert.True(OdpRouteResolver.IsSameProcedure("SCAGGSISLAND1", unresolved));
        Assert.False(OdpRouteResolver.IsSameProcedure("HENCE1", null));
    }

    private static void AssertAtOrAbove(ProcedureLeg leg, ProcedureLegType type, string fix, int feet)
    {
        Assert.Equal(type, leg.Type);
        Assert.Equal(fix, leg.FixName);
        Assert.Equal(new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, feet), leg.AltitudeRestriction);
    }

    /// <summary>
    /// <c>CTO ODP{runway}</c> is cleared with the plain readback and its legs end in a climb hold at <paramref name="fix"/> left at
    /// <paramref name="exit"/>; flown, the aircraft crosses the fix at or above the exit before the procedure hands over to the
    /// route (<see cref="FlyCrossingTheFix"/>), flying a lap of the climb hold exactly when <paramref name="holds"/>.
    /// </summary>
    private void AssertFliesTheClimbHold(ClimbHoldCase c, bool holds)
    {
        (AircraftState ac, ProcedureLeg hold) = AssertClearedWithTheClimbHold(c.Airport, c.Spawn, c.Runway, c.Fix, c.Exit);
        FlyCrossingTheFix(ac, hold.FixPosition!.Value, c.Exit, c.RouteFix, holds);
    }

    /// <summary>One flown climb-hold case: the airport, the spawn, the runway, the hold fix, its exit altitude, a fix of the route after it.</summary>
    private sealed record ClimbHoldCase(string Airport, string Spawn, string Runway, string Fix, int Exit, string? RouteFix);

    /// <summary>
    /// <c>CTO ODP{runway}</c> is cleared with the plain readback, and its one climb hold is at <paramref name="fix"/>, left at
    /// <paramref name="exit"/>.
    /// </summary>
    private (AircraftState Aircraft, ProcedureLeg Hold) AssertClearedWithTheClimbHold(
        string airport,
        string spawn,
        string runway,
        string fix,
        int exit
    )
    {
        AircraftState ac = Spawn(airport, spawn);

        CommandResult result = Cto(ac, $"CTO ODP{runway}", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal($"Cleared for takeoff runway {runway}, obstacle departure procedure", result.Message);
        ProcedureLeg hold = Assert.Single(Climb(ac).DepartureProcedureLegs!, l => l.Type == ProcedureLegType.HoldToAltitude);
        AssertAtOrAbove(hold, ProcedureLegType.HoldToAltitude, fix, exit);
        Assert.Equal(exit, hold.TargetAltitudeFt);
        return (ac, hold);
    }

    /// <summary>
    /// Flies the aircraft until its procedure hands over (an hour at most, else "never handed over"): its last altitude within
    /// 1 NM of <paramref name="fix"/> up to the hand-over is at or above <paramref name="exit"/>; it flew the climb hold
    /// (<see cref="DepartureProcedurePhase.InClimbHold"/>) exactly when <paramref name="expectHold"/> (an aircraft that reaches
    /// the exit before the fix flies none); and the route it flies on names <paramref name="routeFix"/> when one is given.
    /// </summary>
    private void FlyCrossingTheFix(AircraftState ac, LatLon fix, int exit, string? routeFix, bool expectHold)
    {
        double? atFix = null;
        bool sawHold = false;
        FlyUntilTheProcedureHandsOver(
            ac,
            _ => { },
            a =>
            {
                atFix = (GeoMath.DistanceNm(a.Position, fix) < 1.0) ? a.Altitude : atFix;
                sawHold |= a.Phases!.CurrentPhase is DepartureProcedurePhase { InClimbHold: true };
            },
            3600
        );

        _output.WriteLine($"last altitude within 1 NM of the fix: {atFix:F0}; climb hold flown: {sawHold}");
        Assert.True(atFix is not null, "the aircraft never came within 1 NM of the fix");
        Assert.True(atFix >= exit, $"crossed the fix at {atFix:F0}, below {exit}");
        Assert.Equal(expectHold, sawHold);
        if (routeFix is not null)
        {
            Assert.Contains(routeFix, ac.Targets.NavigationRoute.Select(t => t.Name));
        }
    }

    [Theory]
    [InlineData("I S P 14L OSI.V25.SAPID", 5100)]
    [InlineData("I S P 14L OSI.V25.SFO", 4700)]
    public void MoffettField14L_OsiOnV25_ClimbsToTheMeaTowardTheNextFix(string spawn, int mea)
    {
        AircraftState ac = Spawn("KNUQ", spawn);

        CommandResult result = Cto(ac, "CTO ODP14L", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        AssertAtOrAbove(leg, ProcedureLegType.DirectToFix, "OSI", mea);
        Assert.Equal(TurnDirection.Right, leg.Turn);
        Assert.True(leg.JoinsRouteAhead);
    }

    [Fact]
    public void MoffettField14L_OsiThenNoAirway_IsRefused()
    {
        AircraftState ac = Spawn("KNUQ", "I S P 14L OSI.SNS");

        AssertRefused(
            ac,
            "CTO ODP14L",
            $"The runway 14L obstacle departure at {AirportOf(ac)} climbs to the MEA at OSI for the route of flight, "
                + "and no MEA is known for the filed route from OSI",
            null
        );
    }

    [Theory]
    [InlineData("I S P 26 NIKOL.V244.LIN", 13100)]
    [InlineData("I S P 26 NIKOL.V381.BIH", 13000)]
    [InlineData("I S P 26 NIKOL.T298.ORANG", 12200)]
    [InlineData("I S P 26 NIKOL.T259.BNAKI", 12200)]
    [InlineData("I S P 26 NIKOL.V244.OAL", 11000)]
    public void Bishop26_CrossesNikolAtTheAltitudeOfTheRouteAfterIt(string spawn, int feet)
    {
        AircraftState ac = Spawn("KBIH", spawn);

        CommandResult result = Cto(ac, "CTO ODP26", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        AssertAtOrAbove(legs[1], ProcedureLegType.CourseToFix, "NIKOL", feet);
    }

    [Theory]
    [InlineData("19R")]
    [InlineData("1L")]
    public void Concord_RouteInsideTheOnCourseSector_FliesDirectCcrThenOnCourse(string runway)
    {
        AircraftState ac = Spawn("KCCR", $"I S P {runway} CCR.SAC");

        CommandResult result = Cto(ac, $"CTO ODP{runway}", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        Assert.Equal(ProcedureLegType.DirectToFix, leg.Type);
        Assert.Equal("CCR", leg.FixName);
        Assert.Equal(TurnDirection.Left, leg.Turn);
        Assert.True(leg.JoinsRouteAhead);
    }

    [Theory]
    [InlineData("19R")]
    [InlineData("1L")]
    public void Concord_RouteOutsideTheOnCourseSector_ClimbsInTheCcrHoldTo3400(string runway) =>
        AssertFliesTheClimbHold(new ClimbHoldCase("KCCR", $"I S P {runway} CCR.ALTAM", runway, "CCR", 3400, "ALTAM"), holds: true);

    [Fact]
    public void Placerville23_RouteInsideTheOnCourseSector_FliesToHnwThenOnCourse()
    {
        AircraftState ac = Spawn("KPVF", "I S P 23 SAC");

        CommandResult result = Cto(ac, "CTO ODP23", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        AssertLeg(legs[0], ProcedureLegType.CourseToAltitude, 226, 5000, null);
        Assert.Equal(ProcedureLegType.CourseToFix, legs[1].Type);
        Assert.Equal("HNW", legs[1].FixName);
        Assert.True(legs[1].JoinsRouteAhead);
    }

    [Fact]
    public void Placerville23_RouteOutsideTheOnCourseSector_NoMeaKnownForTheHold_IsRefused()
    {
        AircraftState ac = Spawn("KPVF", "I S P 23 SWR");

        AssertRefused(
            ac,
            "CTO ODP23",
            $"The runway 23 obstacle departure at {AirportOf(ac)} climbs to the MEA/MCA at HNW for the route of flight, "
                + "and no MEA/MCA is known for the filed route from HNW",
            null
        );
    }

    [Fact]
    public void Firebaugh12_RouteInsideTheOnCourseSector_FliesToMendoThenOnCourse()
    {
        AircraftState ac = Spawn("F34", "I S P 12 SNS");

        CommandResult result = Cto(ac, "CTO ODP12", null);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.Equal(2, legs.Count);
        Assert.Equal(ProcedureLegType.CourseToFix, legs[1].Type);
        Assert.Equal("MENDO", legs[1].FixName);
        Assert.True(legs[1].JoinsRouteAhead);
    }

    [Fact]
    public void Firebaugh12_RouteOutsideTheOnCourseSector_EndsInTheMendoHoldTo3000() =>
        AssertClearedWithTheClimbHold("F34", "I S P 12 PRB", "12", "MENDO", 3000);

    [Fact]
    public void Concord19R_RouteFixOnTheSectorsFirstRadial_FliesTheOnCourseBranch()
    {
        AircraftState ac = Spawn("KCCR", "I S P 19R CCR.MISON");

        CommandResult result = Cto(ac, "CTO ODP19R", null);

        Assert.True(result.Success, result.Message);
        ProcedureLeg leg = Assert.Single(Climb(ac).DepartureProcedureLegs!);
        Assert.Equal("CCR", leg.FixName);
        Assert.True(leg.JoinsRouteAhead);
    }

    [Fact]
    public void Concord19R_NoRouteFixAhead_FliesTheAllOthersBranch_ClimbsInTheCcrHold()
    {
        AircraftState ac = Spawn("KCCR", "I S P 19R CCR.SAC");
        ac.FlightPlan.Route = "";

        CommandResult result = Cto(ac, "CTO ODP19R", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Cleared for takeoff runway 19R, obstacle departure procedure", result.Message);
        ProcedureLeg hold = Assert.Single(Climb(ac).DepartureProcedureLegs!, l => l.Type == ProcedureLegType.HoldToAltitude);
        AssertAtOrAbove(hold, ProcedureLegType.HoldToAltitude, "CCR", 3400);
        FlyCrossingTheFix(ac, hold.FixPosition!.Value, 3400, null, expectHold: true);
    }

    [Theory]
    [InlineData("1,-,2", 3, 0, 1, 1, 2)]
    [InlineData("1,-,2", 3, 1, 1, 1, 1)]
    [InlineData("1,-,2", 3, 2, 1, 2, 3)]
    [InlineData("-,-", 2, 0, 2, 2, 2)]
    [InlineData("-,-", 2, 1, 2, 2, 2)]
    [InlineData("-,1", 2, 1, 1, 1, 2)]
    [InlineData("1,1", 2, 0, 1, 1, 1)]
    [InlineData("1,1", 2, 1, 1, 1, 2)]
    public void OdpGroupSelector_LegRanges_SharedLegsAndTheChosenGroupsLegs(string legs, int legCount, int chosen, int shared, int start, int end)
    {
        int?[] groupLegs =
        [
            .. legs.Split(',').Select(l => (l == "-") ? (int?)null : int.Parse(l, System.Globalization.CultureInfo.InvariantCulture)),
        ];

        Assert.Equal((shared, start, end), OdpGroupSelector.LegRanges(groupLegs, legCount, chosen));
    }
}
