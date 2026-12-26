using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Odps;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3884 part C7: <c>CTO VCOAnn</c> is accepted where the runway's VCOA can be flown, and flies the climb over the airport
/// (<see cref="ProcedureLegType.ClimbOverAirport"/>) then the VCOA's own legs; elsewhere it is refused with the reason, in the
/// refusal order of the part C design. Aircraft are spawned lined up on the runway on real navdata and the committed
/// <c>Odps</c> files, as <see cref="CtoOdpTests"/> spawns them; the weather refusal reads a real-format METAR set in the
/// dispatch's <see cref="WeatherProfile"/>, as <see cref="ReportInSightTests"/> does. No ZOA runway publishes two different
/// VCOAs, so the choice refusal (R5-VCOA) has no case here.
/// </summary>
public class CtoVcoaTests
{
    private readonly ITestOutputHelper _output;

    public CtoVcoaTests(ITestOutputHelper output)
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

    private CommandResult Send(AircraftState ac, string text, int? altitude, WeatherProfile? weather)
    {
        ClearedForTakeoffCommand cto = Assert.IsType<ClearedForTakeoffCommand>(CommandParser.Parse(text).Value);
        if (altitude is not null)
        {
            cto = cto with { AssignedAltitude = altitude };
        }

        CommandResult result = CommandDispatcher.Dispatch(cto, ac, TestDispatch.Context(Random.Shared, weather: weather));
        _output.WriteLine($"{text}: Success={result.Success} Message={result.Message} filed={ac.FlightPlan.Altitude.CruiseFeet}");
        return result;
    }

    private CommandResult Cto(AircraftState ac, string text, int? altitude) => Send(ac, text, altitude, null);

    private static InitialClimbPhase Climb(AircraftState ac) => Assert.Single(ac.Phases!.Phases.OfType<InitialClimbPhase>());

    private static string AirportOf(AircraftState ac) => ac.Phases!.AssignedRunway?.AirportId ?? ac.FlightPlan.Departure!;

    private static List<ProcedureLeg> Legs(AircraftState ac) => Assert.IsType<List<ProcedureLeg>>(Climb(ac).DepartureProcedureLegs);

    private void AssertRefused(AircraftState ac, string text, string expected, int? altitude, WeatherProfile? weather)
    {
        List<Phase> before = [.. ac.Phases!.Phases];

        CommandResult result = Send(ac, text, altitude, weather);

        Assert.False(result.Success);
        Assert.Equal(expected, result.Message);
        Assert.Equal(before, ac.Phases.Phases, ReferenceEqualityComparer.Instance);
        Assert.Null(Climb(ac).Departure);
        Assert.Null(ac.Phases.DepartureClearance);
    }

    /// <summary>A VCOA cleared and flown: the climb over the airport leads the legs.</summary>
    private List<ProcedureLeg> AssertFlies(AircraftState ac, string text, int? altitude)
    {
        CommandResult result = Cto(ac, text, altitude);

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Legs(ac);
        _output.WriteLine(string.Join(", ", legs.Select(l => $"{l.Type} {l.FixName}")));
        Assert.Equal(ProcedureLegType.ClimbOverAirport, legs[0].Type);
        return legs;
    }

    [Fact]
    public void Merced13_IsClearedWithTheRemainWithinLimit_AndClimbsOverTheAirport()
    {
        AircraftState ac = Spawn("KMER", "I S P 13 FRA");

        CommandResult result = Cto(ac, "CTO VCOA13", null);

        Assert.True(result.Success, result.Message);
        string limit = $"remain within 3 miles of {AirportOf(ac)} during the climb";
        Assert.Equal($"Cleared for takeoff runway 13, climb in visual conditions over the airport, {limit}", result.Message);
        List<ProcedureLeg> legs = Legs(ac);
        Assert.Equal(ProcedureLegType.ClimbOverAirport, legs[0].Type);
        Assert.Equal(2_200, legs[0].TargetAltitudeFt);
        PilotSpeechText readback = ReadbackOf(ac, "CTO VCOA13");
        Assert.Contains($"climb in visual conditions over the airport, {limit}", readback.Terminal);
        string spoken = $"remain within three miles of {PhraseologyVerbalizer.SpellAirportName(AirportOf(ac))} during the climb";
        Assert.Contains($"climb in visual conditions over the airport, {spoken}", readback.Tts);
    }

    private static PilotSpeechText ReadbackOf(AircraftState ac, string text)
    {
        ClearedForTakeoffCommand cto = Assert.IsType<ClearedForTakeoffCommand>(CommandParser.Parse(text).Value);
        return PilotResponder.BuildReadback(new CompoundCommand([new ParsedBlock(null, [cto])]), ac, ActiveRunways.Empty)!;
    }

    [Fact]
    public void Merced13_VcoaTurnRight_OrbitsRight() =>
        Assert.Equal(TurnDirection.Right, AssertFlies(Spawn("KMER", "I S P 13 FRA"), "CTO VCOA13 TR", null)[0].Turn);

    [Fact]
    public void Merced13_VcoaTurnLeft_OrbitsLeft() =>
        Assert.Equal(TurnDirection.Left, AssertFlies(Spawn("KMER", "I S P 13 FRA"), "CTO VCOA13 TL", null)[0].Turn);

    [Fact]
    public void Merced13_VcoaTurnRight_ReadsBackTheTurnThenTheRunway_KeepingTheLimit()
    {
        AircraftState ac = Spawn("KMER", "I S P 13 FRA");

        CommandResult result = Cto(ac, "CTO VCOA13 TR", null);

        Assert.True(result.Success, result.Message);
        string limit = $"remain within 3 miles of {AirportOf(ac)} during the climb";
        Assert.Equal($"Cleared for takeoff runway 13, climb in visual conditions over the airport, {limit}, turn right", result.Message);
        PilotSpeechText readback = ReadbackOf(ac, "CTO VCOA13 TR");
        Assert.Equal("turn right, runway 13, cleared for takeoff, remain within 3 miles of MER during the climb", readback.Terminal);
        Assert.Equal(
            "turn right, runway one three, cleared for takeoff, remain within three miles of Castle Airport during the climb, "
                + "november two five one two seven.",
            readback.Tts
        );
    }

    [Fact]
    public void Monterey10L_LimitIsTwoAndAHalfMiles_WrittenAsAFraction_SpokenInWords()
    {
        AircraftState ac = Spawn("KMRY", "I S P 10L SNS.V25.CASRA");

        CommandResult result = Cto(ac, "CTO VCOA10L", null);

        Assert.True(result.Success, result.Message);
        Assert.Contains($", remain within 2½ miles of {AirportOf(ac)} during the climb", result.Message);
        PilotSpeechText readback = ReadbackOf(ac, "CTO VCOA10L");
        Assert.Contains($", remain within 2½ miles of {AirportOf(ac)} during the climb", readback.Terminal);
        string spoken = $", remain within two and one half miles of {PhraseologyVerbalizer.SpellAirportName(AirportOf(ac))} during the climb";
        Assert.Contains(spoken, readback.Tts);
    }

    [Fact]
    public void Merced13_FiledBelowAssignedAbove_RouteAmendedWhileTheClimbIsPending_TakesTheNewRoute()
    {
        AircraftState ac = Spawn("KMER", "I S P 13 FRA");
        ac.FlightPlan.Altitude = PlannedAltitude.Ifr(2_000);
        AssertFlies(ac, "CTO VCOA13", 3_000);

        ac.FlightPlan.Route = "LIN";
        DepartureClearanceHandler.RefreshStoredDepartureClearance(ac);
        DepartureClearanceHandler.RefreshPendingInitialClimbPhases(ac);

        Assert.Equal(ProcedureLegType.ClimbOverAirport, Legs(ac)[0].Type);
        Assert.Contains("LIN", Climb(ac).DepartureRoute.Select(t => t.Name));
        Assert.DoesNotContain("FRA", Climb(ac).DepartureRoute.Select(t => t.Name));
    }

    [Fact]
    public void Nervino8_OnlyANearbyStationReportsLowWeather_TheVcoaFlies()
    {
        AircraftState ac = Spawn("O02", "I S P 8 FMG");
        var weather = new WeatherProfile { Metars = ["KTRK 121853Z 27012KT 1SM BR OVC005 10/09 A2992"] };

        CommandResult result = Send(ac, "CTO VCOA8", 10_000, weather);

        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public void Nervino8_VcoaFlies_WhileItsOdpIsNotCoded()
    {
        AircraftState odp = Spawn("O02", "I S P 8 FMG");
        AssertRefused(odp, "CTO ODP8", $"No obstacle departure procedure is coded for runway 8 at {AirportOf(odp)}", null, null);

        AssertFlies(Spawn("O02", "I S P 8 FMG"), "CTO VCOA8", 10_000);
    }

    [Fact]
    public void Lovelock2_VcoaFlies_WhileItsOdpKnowsNoMeaAtLlc()
    {
        AircraftState odp = Spawn("KLOL", "I S P 2 FMG");
        AssertRefused(
            odp,
            "CTO ODP2",
            $"The runway 2 obstacle departure at {AirportOf(odp)} climbs to the MEA at LLC for the route of flight, "
                + "and no MEA is known for the filed route from LLC",
            null,
            null
        );

        AssertFlies(Spawn("KLOL", "I S P 2 FMG"), "CTO VCOA2", 9_000);
    }

    [Fact]
    public void Arcata1_Vcoa_NoAltitude_IsRefused_NoMeaKnownAtHocut()
    {
        AircraftState ac = Spawn("KACV", "I S P 1 HOCUT");

        AssertRefused(
            ac,
            "CTO VCOA1",
            $"The runway 1 VCOA at {AirportOf(ac)} climbs to the MEA at HOCUT for the route of flight, "
                + "and no MEA is known for the filed route from HOCUT",
            null,
            null
        );
    }

    [Fact]
    public void Arcata1_Vcoa_AltitudeGiven_ClimbsOverTheAirportThenCfHocut()
    {
        List<ProcedureLeg> legs = AssertFlies(Spawn("KACV", "I S P 1 HOCUT"), "CTO VCOA1", 6_000);

        Assert.Equal(ProcedureLegType.CourseToFix, legs[^1].Type);
        Assert.Equal("HOCUT", legs[^1].FixName);
    }

    [Fact]
    public void Palmdale22_Vcoa_IfNotAtMea_Flies()
    {
        List<ProcedureLeg> legs = AssertFlies(Spawn("KPMD", "I S P 22 FISCH"), "CTO VCOA22", 8_000);

        Assert.Equal([ProcedureLegType.ClimbOverAirport, ProcedureLegType.CourseToFix, ProcedureLegType.HoldToAltitude], legs.Select(l => l.Type));
        Assert.Equal("FISCH", legs[1].FixName);
        Assert.Equal(new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 8_000), legs[1].AltitudeRestriction);
        Assert.Equal("FISCH", legs[2].FixName);
        Assert.Equal(8_000, legs[2].TargetAltitudeFt);
        Assert.Equal(new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 8_000), legs[2].AltitudeRestriction);
        Assert.Equal(TurnDirection.Left, legs[2].Turn);
    }

    [Fact]
    public void Novato31_ClimbsOverTheAirport_ThenDirectSgd()
    {
        List<ProcedureLeg> legs = AssertFlies(Spawn("KDVO", "I S P 31 SAC"), "CTO VCOA31", null);

        Assert.Equal([ProcedureLegType.ClimbOverAirport, ProcedureLegType.DirectToFix], legs.Select(l => l.Type));
        Assert.Equal("SGD", legs[1].FixName);
    }

    [Theory]
    [InlineData("8")]
    [InlineData("13")]
    public void Lewistown_ClimbsOverTheAirport_ThenDirectLwt(string runway)
    {
        List<ProcedureLeg> legs = AssertFlies(Spawn("KLWT", $"I S P {runway} CIWXU"), $"CTO VCOA{runway}", null);

        Assert.Equal([ProcedureLegType.ClimbOverAirport, ProcedureLegType.DirectToFix], legs.Select(l => l.Type));
        Assert.Equal(5_900, legs[0].TargetAltitudeFt);
        Assert.Equal("LWT", legs[1].FixName);
        Assert.Null(legs[1].AltitudeRestriction);
    }

    [Theory]
    [InlineData("KSTS", "14", "ENI", "PYE", null)]
    [InlineData("KTVL", "18", "FMG", "SWR", 13_000)]
    public void VcoaLegs_EndAtTheirFix(string airport, string runway, string route, string lastFix, int? altitude)
    {
        List<ProcedureLeg> legs = AssertFlies(Spawn(airport, $"I S P {runway} {route}"), $"CTO VCOA{runway}", altitude);

        Assert.Equal(lastFix, legs[^1].FixName);
    }

    [Fact]
    public void Merced13_AssignedAltitudeBelowTheVcoaClimb_IsRefused()
    {
        AircraftState ac = Spawn("KMER", "I S P 13 FRA");

        AssertRefused(ac, "CTO VCOA13", $"The runway 13 VCOA at {AirportOf(ac)} climbs to 2,200; climb and maintain 2,000 is below it", 2_000, null);
    }

    [Fact]
    public void Merced13_FiledBelowTheVcoaClimb_IsRefused_AndTheOfferAgrees()
    {
        AircraftState ac = Spawn("KMER", "I S P 13 FRA");
        ac.FlightPlan.Altitude = PlannedAltitude.Ifr(2_000);
        string expected = $"The runway 13 VCOA at {AirportOf(ac)} climbs to 2,200; the filed altitude 2,000 is below it";

        Assert.Equal(expected, OdpAvailability.Vcoa(OdpRequest.From(ac), "13").Refusal);
        AssertRefused(ac, "CTO VCOA13", expected, null, null);
    }

    [Theory]
    [InlineData(2_200)]
    [InlineData(null)]
    public void Merced13_FiledAtOrAboveTheVcoaClimb_OrNoneFiled_Flies(int? filed)
    {
        AircraftState ac = Spawn("KMER", "I S P 13 FRA");
        ac.FlightPlan.Altitude = (filed is { } feet) ? PlannedAltitude.Ifr(feet) : PlannedAltitude.None;

        Assert.True(OdpAvailability.Vcoa(OdpRequest.From(ac), "13").Accepted);
        AssertFlies(ac, "CTO VCOA13", null);
    }

    [Fact]
    public void Merced13_FiledBelowTheVcoaClimb_AssignedAboveIt_Flies()
    {
        AircraftState ac = Spawn("KMER", "I S P 13 FRA");
        ac.FlightPlan.Altitude = PlannedAltitude.Ifr(2_000);

        AssertFlies(ac, "CTO VCOA13", 3_000);
        Assert.Contains("FRA", Climb(ac).DepartureRoute.Select(t => t.Name));
    }

    [Fact]
    public void Merced13_CeilingBelowTheVcoaMinimums_IsRefused()
    {
        AircraftState ac = Spawn("KMER", "I S P 13 FRA");
        string apt = AirportOf(ac);
        var weather = new WeatherProfile { Metars = ["KMER 121853Z 27012KT 10SM OVC015 20/12 A2992"] };

        AssertRefused(
            ac,
            "CTO VCOA13",
            $"The runway 13 VCOA at {apt} needs a ceiling of 2,200 and visibility 3 miles for the climb in visual conditions; "
                + $"{apt} reports ceiling 1,500, visibility 10 miles",
            null,
            weather
        );
    }

    [Fact]
    public void Oroville31_NoPublishedVcoaMinimums_IsRefused()
    {
        AircraftState ac = Spawn("KOVE", "I S P 31 RBL");

        AssertRefused(
            ac,
            "CTO VCOA31",
            $"The runway 31 VCOA at {AirportOf(ac)} has no published VCOA minimums, which YAAT needs to fly it",
            null,
            null
        );
    }

    [Fact]
    public void Oroville13_BorrowsRunway2sVcoaMinimums_IsCleared()
    {
        AircraftState ac = Spawn("KOVE", "I S P 13 RBL");

        CommandResult result = Cto(ac, "CTO VCOA13", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal(
            "Cleared for takeoff runway 13, climb in visual conditions over the airport, remain within 2½ miles of OVE during the climb",
            result.Message
        );
    }

    [Fact]
    public void Merced13_VfrAircraft_IsRefused()
    {
        AircraftState ac = Spawn("KMER", "I S P 13 FRA");
        ac.FlightPlan.FlightRules = "VFR";

        AssertRefused(ac, "CTO VCOA13", OdpRouteResolver.VcoaVfrRefusal, null, null);
    }

    /// <summary>
    /// A ticking context for the aircraft, as <see cref="CtoOdpTests"/> flies its departures; flies until <paramref name="until"/>
    /// holds after a tick's phases, failing after <paramref name="seconds"/>.
    /// </summary>
    private void FlyUntil(AircraftState ac, Func<AircraftState, bool> until, int seconds, string what)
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
        for (int t = 0; t < seconds; t++)
        {
            PhaseRunner.Tick(ac, ctx);
            if (until(ac))
            {
                _output.WriteLine($"{what} at t={t}: alt={ac.Altitude:F0}");
                return;
            }

            FlightPhysics.Update(ac, 1.0);
        }

        Assert.Fail($"never {what}");
    }

    /// <summary>OC while the procedure flies its climb over the airport or its climb hold: the procedure ends, on course now.</summary>
    private void AssertOnCourseEndsTheProcedure(AircraftState ac, string routeFix)
    {
        DepartureProcedurePhase procedure = Assert.IsType<DepartureProcedurePhase>(ac.Phases!.CurrentPhase);

        CommandResult result = CommandDispatcher.Dispatch(CommandParser.Parse("OC").Value!, ac, TestDispatch.Context(Random.Shared));

        _output.WriteLine($"OC: Success={result.Success} Message={result.Message}");
        Assert.True(result.Success, result.Message);
        FlyUntil(ac, a => a.Phases!.CurrentPhase is not DepartureProcedurePhase, 1, "off the departure procedure on the next tick");
        Assert.NotEqual(PhaseStatus.Active, procedure.Status);
        Assert.Contains(routeFix, ac.Targets.NavigationRoute.Select(t => t.Name));
    }

    [Fact]
    public void Merced13_OnCourseInTheOrbit_EndsTheVcoa_AndTurnsOnCourseNow()
    {
        AircraftState ac = Spawn("KMER", "I S P 13 FRA");
        Assert.True(Cto(ac, "CTO VCOA13", null).Success);

        FlyUntil(ac, a => a.Phases!.CurrentPhase is DepartureProcedurePhase { VcoaOrbitCentre: not null }, 1_200, "in the VCOA orbit");

        AssertOnCourseEndsTheProcedure(ac, "FRA");
    }

    [Fact]
    public void CrescentCity12_OnCourseInTheClimbHold_EndsTheOdp_AndTurnsOnCourseNow()
    {
        AircraftState ac = Spawn("KCEC", "I S P 12 CEC.ELENN");
        Assert.True(Cto(ac, "CTO ODP12", null).Success);

        FlyUntil(ac, a => a.Phases!.CurrentPhase is DepartureProcedurePhase { InClimbHold: true }, 3_600, "in the climb hold");

        AssertOnCourseEndsTheProcedure(ac, "ELENN");
    }

    [Fact]
    public void Offers_MatchDispatch_ForMerced13_Merced31_AndAVfrAircraft()
    {
        AircraftState merced13 = Spawn("KMER", "I S P 13 FRA");
        VcoaCheck offered = OdpAvailability.Vcoa(OdpRequest.From(merced13), "13");
        Assert.True(offered.Accepted, offered.Refusal);
        Assert.Equal("VCOA: climb over Castle to 2200", $"VCOA: climb over {offered.Airport} to {offered.AtOrAbove}");
        Assert.True(Cto(merced13, "CTO VCOA13", null).Success);

        AircraftState merced31 = Spawn("KMER", "I S P 31 FRA");
        VcoaCheck none = OdpAvailability.Vcoa(OdpRequest.From(merced31), "31");
        Assert.False(none.Accepted);
        Assert.Equal(none.Refusal, Cto(merced31, "CTO VCOA31", null).Message);

        AircraftState vfr = Spawn("KMER", "I S P 13 FRA");
        vfr.FlightPlan.FlightRules = "VFR";
        VcoaCheck refused = OdpAvailability.Vcoa(OdpRequest.From(vfr), "13");
        Assert.Equal(OdpRouteResolver.VcoaVfrRefusal, refused.Refusal);
        Assert.Equal(refused.Refusal, Cto(vfr, "CTO VCOA13", null).Message);
    }

    [Fact]
    public void TwelveN21_Vcoa_ClimbLegCarries180To1800()
    {
        AircraftState ac = Spawn("12N", "I L T 21 SAX DH8D");

        List<ProcedureLeg> legs = AssertFlies(ac, "CTO VCOA21", null);

        Assert.Equal(new ProcedureSpeedLimit(180, ProcedureSpeedLimitEnd.Altitude, 1800), legs[0].SpeedLimit);
    }

    [Fact]
    public void TwelveN21_B738_IsRefused_CannotRemainWithinOneAndAHalfMiles()
    {
        AircraftState ac = Spawn("12N", "I L J 21 SAX B738");
        Assert.Equal("12N", AirportOf(ac));

        AssertRefused(
            ac,
            "CTO VCOA21",
            "The runway 21 VCOA at 12N: unable VCOA, the B738 cannot remain within 1½ miles of 12N at its minimum departure speed of 159 KIAS",
            null,
            null
        );
    }

    [Fact]
    public void TwelveN21_A320_FitsInStillAir_IsRefusedWithA10KnotWind()
    {
        AircraftState ac = Spawn("12N", "I L J 21 SAX A320");
        Assert.True(OdpAvailability.Vcoa(OdpRequest.From(ac), "21").Accepted);
        var weather = new WeatherProfile { Metars = ["K12N 191853Z 21010KT 10SM CLR 10/M01 A3000"] };
        MetarParser.ParsedMetar? station = weather.GetStationWeather("12N");
        Assert.NotNull(station);
        Assert.Equal(10, station.WindSpeedKts);

        AssertRefused(
            ac,
            "CTO VCOA21",
            "The runway 21 VCOA at 12N: unable VCOA, unable to remain within 1½ miles of 12N with the wind, 10 knots",
            null,
            weather
        );
    }

    [Fact]
    public void TwelveN21_A320_CalmMetar_IsCleared()
    {
        AircraftState ac = Spawn("12N", "I L J 21 SAX A320");
        var weather = new WeatherProfile { Metars = ["K12N 191853Z 00000KT 10SM CLR 10/M01 A3000"] };

        CommandResult result = Send(ac, "CTO VCOA21", null, weather);

        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public void TwelveN21_A320_GustyMetar_IsCleared()
    {
        AircraftState ac = Spawn("12N", "I L J 21 SAX A320");
        var weather = new WeatherProfile { Metars = ["K12N 191853Z 21003G25KT 10SM CLR 10/M01 A3000"] };

        CommandResult result = Send(ac, "CTO VCOA21", null, weather);

        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public void Bendigo5_B738_IsCleared_ButB77W_IsRefusedWithA20KnotWind()
    {
        AircraftState b738 = Spawn("74N", "I L J 5 SAC B738");
        Assert.Equal("74N", AirportOf(b738));
        Assert.NotNull(NavigationDatabase.Instance.GetRunway("74N", "5"));
        Assert.True(OdpAvailability.Vcoa(OdpRequest.From(b738), "5").Accepted);
        Assert.True(Cto(b738, "CTO VCOA5", null).Success);

        AircraftState b77w = Spawn("74N", "I H J 5 SAC B77W");
        Assert.True(OdpAvailability.Vcoa(OdpRequest.From(b77w), "5").Accepted);
        var weather = new WeatherProfile { Metars = ["K74N 191853Z 05020KT 10SM CLR 10/M01 A3000"] };
        AssertRefused(
            b77w,
            "CTO VCOA5",
            "The runway 5 VCOA at 74N: unable VCOA, unable to remain within 2 miles of 74N with the wind, 20 knots",
            null,
            weather
        );
    }

    [Fact]
    public void Merced13_B77W_IsCleared()
    {
        AircraftState ac = Spawn("KMER", "I H J 13 FRA B77W");
        Assert.True(OdpAvailability.Vcoa(OdpRequest.From(ac), "13").Accepted);

        CommandResult result = Cto(ac, "CTO VCOA13", null);

        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public void TwelveN21_B738_With10KnotWind_GetsTheStillAirRefusal()
    {
        AircraftState ac = Spawn("12N", "I L J 21 SAX B738");
        var weather = new WeatherProfile { Metars = ["K12N 191853Z 21010KT 10SM CLR 10/M01 A3000"] };

        AssertRefused(
            ac,
            "CTO VCOA21",
            "The runway 21 VCOA at 12N: unable VCOA, the B738 cannot remain within 1½ miles of 12N at its minimum departure speed of 159 KIAS",
            null,
            weather
        );
    }

    [Fact]
    public void TwelveN21_A320_ClearedInCalm_RouteAmended_KeepsTheVcoaJudgedInStillAir()
    {
        AircraftState ac = Spawn("12N", "I L J 21 SAX A320");
        var weather = new WeatherProfile { Metars = ["K12N 191853Z 00000KT 10SM CLR 10/M01 A3000"] };
        Assert.True(Send(ac, "CTO VCOA21", null, weather).Success);

        var capture = WarningLogCapture.Install();
        ac.FlightPlan.Route = "STW";
        DepartureClearanceHandler.RefreshStoredDepartureClearance(ac);
        DepartureClearanceHandler.RefreshPendingInitialClimbPhases(ac);

        Assert.Equal(ProcedureLegType.ClimbOverAirport, Legs(ac)[0].Type);
        Assert.Contains("STW", Climb(ac).DepartureRoute.Select(t => t.Name));
        Assert.DoesNotContain(capture.Warnings, w => w.Contains("VCOA", StringComparison.Ordinal));
    }

    // A VCOA over a navaid or fix off the field climbs over the airport, then crosses the fix on the published course.

    /// <summary>The climb over the airport to the altitude with no crossing course of its own, then the crossing of the fix.</summary>
    private static void AssertCrossing(List<ProcedureLeg> legs, int altitudeFt, string fix, double courseMagnetic)
    {
        Assert.Equal(altitudeFt, legs[0].TargetAltitudeFt);
        Assert.Null(legs[0].CrossingCourseMagnetic);
        Assert.Equal((ProcedureLegType.DirectToFix, fix), (legs[1].Type, legs[1].FixName));
        Assert.Equal(
            (CifpAltitudeRestrictionType.AtOrAbove, altitudeFt),
            (legs[1].AltitudeRestriction?.Type, legs[1].AltitudeRestriction?.Altitude1Ft)
        );
        Assert.Equal(courseMagnetic, legs[1].CrossingCourseMagnetic);
    }

    [Fact]
    public void Boulder27_ClimbsTo4100_CrossesBldOn150_ThenCfLynsy()
    {
        List<ProcedureLeg> legs = AssertFlies(Spawn("KBVU", "I S P 27 LYNSY"), "CTO VCOA27", null);

        AssertCrossing(legs, 4_100, "BLD", 150);
        Assert.Equal((ProcedureLegType.CourseToFix, "LYNSY"), (legs[2].Type, legs[2].FixName));
    }

    [Fact]
    public void Mojave22_ClimbsTo5500_CrossesWavorOn203_ThenCfLhs()
    {
        List<ProcedureLeg> legs = AssertFlies(Spawn("KMHV", "I S P 22 LHS"), "CTO VCOA22", 8_000);

        AssertCrossing(legs, 5_500, "WAVOR", 203);
        Assert.Equal((ProcedureLegType.CourseToFix, "LHS"), (legs[2].Type, legs[2].FixName));
    }

    [Fact]
    public void Steamboat14_ClimbsTo10400_CrossesBqzOn172_ThenCfAndHoldAtSburg()
    {
        List<ProcedureLeg> legs = AssertFlies(Spawn("KSBS", "I S P 14 SBURG"), "CTO VCOA14", 14_000);

        AssertCrossing(legs, 10_400, "BQZ", 172);
        Assert.Equal((ProcedureLegType.CourseToFix, "SBURG"), (legs[2].Type, legs[2].FixName));
        Assert.Equal((ProcedureLegType.HoldToAltitude, "SBURG"), (legs[3].Type, legs[3].FixName));
    }

    [Fact]
    public void Butte15_ClimbsTo8900_CrossesMarrgOn277_ThenCfAndHoldAtCpn()
    {
        List<ProcedureLeg> legs = AssertFlies(Spawn("KBTM", "I S P 15 CPN"), "CTO VCOA15", 11_000);

        AssertCrossing(legs, 8_900, "MARRG", 277);
        Assert.Equal((ProcedureLegType.CourseToFix, "CPN"), (legs[2].Type, legs[2].FixName));
        Assert.Equal((ProcedureLegType.HoldToAltitude, "CPN"), (legs[3].Type, legs[3].FixName));
    }

    [Fact]
    public void Lanai3_ClimbsTo3700_CrossesLnyEastbound()
    {
        List<ProcedureLeg> legs = AssertFlies(Spawn("PHNY", "I S P 3 MKK"), "CTO VCOA3", null);

        Assert.Equal(2, legs.Count);
        AssertCrossing(legs, 3_700, "LNY", 90);
    }

    [Theory]
    [InlineData("KBKE", "13", "BKE", 10_000)]
    [InlineData("KCVO", "17", "UBG", null)]
    public void OnFieldNavaid_ClimbsOverTheAirport_WithNoCrossingLeg(string airport, string runway, string route, int? altitude)
    {
        List<ProcedureLeg> legs = AssertFlies(Spawn(airport, $"I S P {runway} {route}"), $"CTO VCOA{runway}", altitude);

        Assert.DoesNotContain(legs, l => l.CrossingCourseMagnetic is not null);
        Assert.DoesNotContain(legs, l => l.Type == ProcedureLegType.DirectToFix);
    }

    [Fact]
    public void Vandenberg30_IsClearedToRemainWithinThePublished4Miles_AndReadsItBack()
    {
        AircraftState ac = Spawn("KVBG", "I S P 30 GVO");

        CommandResult result = Cto(ac, "CTO VCOA30", null);

        Assert.True(result.Success, result.Message);
        Assert.Equal(
            $"Cleared for takeoff runway 30, climb in visual conditions over the airport, remain within 4 miles of {AirportOf(ac)} during the climb",
            result.Message
        );
        Assert.Equal(4.0, Legs(ac)[0].RemainWithinNm);
        PilotSpeechText readback = ReadbackOf(ac, "CTO VCOA30");
        Assert.Contains($", remain within 4 miles of {AirportOf(ac)} during the climb", readback.Terminal);
        Assert.Contains($", remain within four miles of {PhraseologyVerbalizer.SpellAirportName(AirportOf(ac))} during the climb", readback.Tts);
    }

    [Fact]
    public void Sparrevohn17_LegLimitIs3Nm_Not2_607()
    {
        AircraftState ac = Spawn("PASV", "I S P 17 MCG");

        List<ProcedureLeg> legs = AssertFlies(ac, "CTO VCOA17", null);

        Assert.Equal(3.0, legs[0].RemainWithinNm);
        AircraftCategory category = AircraftCategorization.Categorize(ac.AircraftType);
        Assert.Equal(VcoaClimbSteering.OrbitRadiusNm(ac.AircraftType, category, 3_600, 3.0), legs[0].OrbitRadiusNm);
    }

    [Fact]
    public void Vandenberg30_B738_With50KnotWind_IsCleared()
    {
        AircraftState ac = Spawn("KVBG", "I L J 30 GVO B738");
        var weather = new WeatherProfile { Metars = ["KVBG 191853Z 30050KT 10SM CLR 10/M01 A3000"] };

        CommandResult result = Send(ac, "CTO VCOA30", null, weather);

        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public void Btm15_Offer_MatchesDispatch()
    {
        AircraftState ac = Spawn("KBTM", "I S P 15 CPN");

        VcoaCheck offered = OdpAvailability.Vcoa(OdpRequest.From(ac), "15");

        // past the crossing of MARRG, the offer (no altitude assigned) stops where dispatch with none does: no MEA/MCA for the route
        Assert.Equal("VCOA: climb over MARRG to 8900", $"VCOA: climb over {offered.Airport} to {offered.AtOrAbove}");
        string expected =
            "The runway 15 VCOA at BTM climbs to the MEA/MCA at CPN for the route of flight, and no MEA/MCA is known for the filed route from CPN";
        Assert.Equal(expected, offered.Refusal);
        Assert.Equal(expected, Cto(ac, "CTO VCOA15", null).Message);
    }

    [Fact]
    public void VcoaCrossFixes_ResolveInNavData_OffTheFieldOrOnIt()
    {
        Assert.True(CrossFixDistanceNm("PHNY", "3") > 1.0);
        Assert.True(CrossFixDistanceNm("KBTM", "15") > VcoaClimbSteering.CrossingRadiusNm);
        Assert.True(CrossFixDistanceNm("KMHV", "22") > VcoaClimbSteering.CrossingRadiusNm);
        Assert.True(CrossFixDistanceNm("KBKE", "8") < VcoaClimbSteering.CrossingRadiusNm);
        Assert.True(CrossFixDistanceNm("KCVO", "17") < VcoaClimbSteering.CrossingRadiusNm);
    }

    private static double CrossFixDistanceNm(string airport, string runway)
    {
        OdpVcoaEntry vcoa = Assert.IsType<OdpVcoaEntry>(
            NavigationDatabase.Instance.Odps.For(airport)?.ClausesFor(runway).First(c => c.Vcoa is not null).Vcoa
        );
        OdpVcoaOverEntry over = Assert.IsType<OdpVcoaOverEntry>(vcoa.Over);
        LatLon fix = Assert.IsType<LatLon>(OdpRouteResolver.OverFixPosition(over));
        (double Lat, double Lon) arp = Assert.IsType<(double Lat, double Lon)>(NavigationDatabase.Instance.GetAirportPosition(airport));
        return GeoMath.DistanceNm(new LatLon(arp.Lat, arp.Lon), fix);
    }

    [Fact]
    public void VcoaCrossing_OfAFixNotInNavData_IsRefused()
    {
        var vcoa = new OdpVcoaEntry
        {
            Over = new OdpVcoaOverEntry { Ident = "QQQQQ", Course = 150 },
        };

        string? refusal = OdpRouteResolver.RefuseVcoaCrossing("KBVU", vcoa, new OdpRouteResolver.OdpPlace("KBVU", "27"));

        Assert.Equal("The runway 27 VCOA at KBVU crosses QQQQQ, which YAAT cannot find in its navigation data", refusal);
    }

    [Fact]
    public void VcoaCrossing_OffTheFieldInNoPublishedDirection_IsRefused()
    {
        var vcoa = new OdpVcoaEntry { Over = new OdpVcoaOverEntry { Ident = "BLD" } };

        string? refusal = OdpRouteResolver.RefuseVcoaCrossing("KBVU", vcoa, new OdpRouteResolver.OdpPlace("KBVU", "27"));

        Assert.Equal("The runway 27 VCOA at KBVU needs a crossing of BLD in no published direction, which YAAT does not fly yet", refusal);
    }
}
