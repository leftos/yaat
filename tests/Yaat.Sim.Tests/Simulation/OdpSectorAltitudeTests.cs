using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3918: a clause whose climb in hold crosses its fix at an altitude by radial sector (the note <c>sector_altitudes</c>)
/// flies the hold to the altitude of the sector holding the magnetic bearing from the fix to the next fix of the filed route after
/// it (else to the destination), and no hold when that bearing lies in a climb-on-course sector. San Bernardino 6 and Redlands 26
/// share the PDZ hold (R-281 CW R-090 7700, R-141 CW R-230 4900; on course R-091 CW R-140 and R-231 CW R-280). Kingman's clause
/// reverses course to the left onto its direct IGM. Real navdata and the shipped sidecars, set up as <see cref="CtoOdpTests"/> does.
/// </summary>
public class OdpSectorAltitudeTests
{
    private readonly ITestOutputHelper _output;

    public OdpSectorAltitudeTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData("KSBD", "6", "HEC", 281, 90, 7700)]
    [InlineData("KSBD", "6", "OCN", 141, 230, 4900)]
    [InlineData("KREI", "26", "HEC", 281, 90, 7700)]
    [InlineData("KREI", "26", "OCN", 141, 230, 4900)]
    [InlineData("KAJO", "25", "OCN", 141, 230, 4000)]
    [InlineData("KAJO", "25", "HEC", 281, 90, 6700)]
    public void PdzHold_NextFixInAnAltitudeSector_ClimbsInTheHoldToThatSectorsAltitude(
        string airport,
        string runway,
        string next,
        int from,
        int to,
        int feet
    )
    {
        AssertBearingFromPdzIn(FixPosition(next), from, to);
        AircraftState ac = Spawn(airport, $"I S P {runway} PDZ.{next}");

        CommandResult result = Cto(ac, $"CTO ODP{runway}");

        Assert.True(result.Success, result.Message);
        AssertHoldsAtPdz(ac, feet);
    }

    [Theory]
    [InlineData("KSBD", "6", "JLI", 91, 140)]
    [InlineData("KSBD", "6", "SLI", 231, 280)]
    [InlineData("KREI", "26", "JLI", 91, 140)]
    [InlineData("KREI", "26", "SLI", 231, 280)]
    [InlineData("KAJO", "25", "JLI", 91, 140)]
    [InlineData("KAJO", "25", "SLI", 231, 280)]
    public void PdzHold_NextFixInAClimbOnCourseSector_FliesNoHold(string airport, string runway, string next, int from, int to)
    {
        AssertBearingFromPdzIn(FixPosition(next), from, to);
        AircraftState ac = Spawn(airport, $"I S P {runway} PDZ.{next}");

        CommandResult result = Cto(ac, $"CTO ODP{runway}");

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        Assert.DoesNotContain(legs, l => l.Type == ProcedureLegType.HoldToAltitude);
        Assert.Equal("PDZ", legs[^1].FixName);
    }

    [Fact]
    public void SanBernardino6_NoRouteFixAfterPdz_TheBearingToTheDestinationPicksTheSector()
    {
        (double lat, double lon) = NavigationDatabase.Instance.GetAirportPosition("KSAN") ?? throw new InvalidOperationException("no KSAN");
        AssertBearingFromPdzIn(new LatLon(lat, lon), 141, 230);
        AircraftState ac = Spawn("KSBD", "I S P 6 PDZ.HEC");
        ac.FlightPlan.Route = "";
        ac.FlightPlan.Destination = "KSAN";

        CommandResult result = Cto(ac, "CTO ODP6");

        Assert.True(result.Success, result.Message);
        AssertHoldsAtPdz(ac, 4900);
    }

    /// <summary>Crescent City 12 holds at CEC to 4300 (the highest sector); a route leaving on R-351 CW R-048 needs only 2900.</summary>
    [Fact]
    public void CrescentCity12_NextFixInTheR351ToR048Sector_ClimbsInTheCecHoldTo2900()
    {
        AssertBearingFromIn("CEC", FixPosition("KMFR"), 351, 48);
        AircraftState ac = Spawn("KCEC", "I S P 12 CEC.KMFR");

        CommandResult result = Cto(ac, "CTO ODP12");

        Assert.True(result.Success, result.Message);
        ProcedureLeg hold = Assert.Single(Climb(ac).DepartureProcedureLegs!, l => l.Type == ProcedureLegType.HoldToAltitude);
        Assert.Equal("CEC", hold.FixName);
        Assert.Equal(new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 2900), hold.AltitudeRestriction);
    }

    [Fact]
    public void SanBernardino6_NoRouteFixAfterPdzAndNoDestination_IsRefusedWithNoBranchForTheFiledRoute()
    {
        AircraftState ac = Spawn("KSBD", "I S P 6 PDZ.HEC");
        ac.FlightPlan.Route = "";
        ac.FlightPlan.Destination = "";

        CommandResult result = Cto(ac, "CTO ODP6");

        Assert.False(result.Success);
        Assert.Contains("The runway 6 obstacle departure at SBD has no branch for the filed route", result.Message);
    }

    /// <summary>
    /// Troutdale 7 climbs on BTG R-125 to BTG, then in the BTG hold (R-329 outbound, right turns) to the altitude of the sector
    /// holding the course from BTG: R-355 CW R-055 needs 5000.
    /// </summary>
    [Fact]
    public void Troutdale7_RouteFixInTheR355ToR055Sector_ClimbsInTheBtgHoldTo5000()
    {
        AssertBearingFromIn("BTG", FixPosition("YKM"), 355, 55);
        AircraftState ac = Spawn("KTTD", "I S P 7 BTG.YKM");

        CommandResult result = Cto(ac, "CTO ODP7");

        Assert.True(result.Success, result.Message);
        AssertHoldsAt(ac, "BTG", 5000);
    }

    /// <summary>Troutdale 25's BTG hold climbs to 2500 for a course from BTG in R-116 CW R-354.</summary>
    [Fact]
    public void Troutdale25_RouteFixInTheR116ToR354Sector_ClimbsInTheBtgHoldTo2500()
    {
        AssertBearingFromIn("BTG", FixPosition("EUG"), 116, 354);
        AircraftState ac = Spawn("KTTD", "I S P 25 BTG.EUG");

        CommandResult result = Cto(ac, "CTO ODP25");

        Assert.True(result.Success, result.Message);
        AssertHoldsAt(ac, "BTG", 2500);
    }

    /// <summary>Bakersfield's sector altitudes cross EHF, where the clause codes no climb hold: still refused for the note.</summary>
    [Fact]
    public void Bakersfield_SectorAltitudesAtAFixWithNoHold_IsRefused()
    {
        AircraftState ac = Spawn("KBFL", "I S P 30R EHF.AVE");

        CommandResult result = Cto(ac, "CTO ODP30R");

        Assert.False(result.Success);
        Assert.Contains("needs crossing altitudes by radial sector, which YAAT does not fly yet", result.Message);
    }

    /// <summary>
    /// The direct IGM climbs to 9000 and the published IGM hold (027 inbound, left turns) to the same 9000 stays in the flown legs:
    /// a C172 that reaches IGM below 9000 climbs in it.
    /// </summary>
    [Fact]
    public void Kingman_C172ReachingIgmBelow9000_ClimbsInThePublishedIgmHold()
    {
        AircraftState ac = Spawn("KIGM", "I S P 21 IGM C172");

        CommandResult result = Cto(ac, "CTO ODP21");

        Assert.True(result.Success, result.Message);
        ProcedureLeg hold = Assert.Single(Climb(ac).DepartureProcedureLegs!, l => l.Type == ProcedureLegType.HoldToAltitude);
        Assert.Equal(("IGM", 27.0, TurnDirection.Left), (hold.FixName, hold.CourseMagnetic, hold.Turn));
        Assert.Equal(new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 9000), hold.AltitudeRestriction);
        (bool held, double altitude) = FlyUntilTheHoldOrTheEnd(ac);
        Assert.True(held, "the C172 never climbed in the IGM hold");
        Assert.True(altitude < 9000, $"entered the hold at {altitude:F0}");
    }

    /// <summary>
    /// Newcastle 14 flies direct ECS to 7500, then the published ECS hold to the same 7500: a slow climber reaching ECS below 7500
    /// climbs in it, a jet reaching it at or above 7500 does not. (Oakland's COMMO clause has the same shape, reached on its
    /// V107 airway course.)
    /// </summary>
    [Theory]
    [InlineData("I S P 14 ECS C172", true)]
    [InlineData("I L J 14 ECS B738", false)]
    public void Newcastle14_ReachingEcsBelow7500_ClimbsInThePublishedEcsHold(string spawn, bool holds)
    {
        AircraftState ac = Spawn("KECS", spawn);

        CommandResult result = Cto(ac, "CTO ODP14");

        Assert.True(result.Success, result.Message);
        ProcedureLeg hold = Assert.Single(Climb(ac).DepartureProcedureLegs!, l => l.Type == ProcedureLegType.HoldToAltitude);
        Assert.Equal("ECS", hold.FixName);
        Assert.Equal(new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, 7500), hold.AltitudeRestriction);
        (bool held, double altitude) = FlyUntilTheHoldOrTheEnd(ac);
        Assert.Equal(holds, held);
        if (held)
        {
            Assert.True(altitude < 7500, $"entered the hold at {altitude:F0}");
        }
    }

    [Fact]
    public void Kingman_ReverseCourseToTheLeft_IsAcceptedAndTurnsLeftOntoTheDirectIgm()
    {
        AircraftState ac = Spawn("KIGM", "I S P 21 IGM");

        CommandResult result = Cto(ac, "CTO ODP21");

        Assert.True(result.Success, result.Message);
        List<ProcedureLeg> legs = Climb(ac).DepartureProcedureLegs!;
        ProcedureLeg direct = Assert.Single(legs, l => l.Type == ProcedureLegType.DirectToFix);
        Assert.Equal(("IGM", TurnDirection.Left), (direct.FixName, direct.Turn));
        TurnDirection? preferred = null;
        FlyWhile(
            ac,
            a =>
            {
                if (
                    (a.Phases!.CurrentPhase is not DepartureProcedurePhase phase)
                    || (phase.Legs[phase.ActiveLegIndex].Type != ProcedureLegType.DirectToFix)
                )
                {
                    return true;
                }

                preferred = a.Targets.PreferredTurnDirection;
                return false;
            },
            1200
        );
        _output.WriteLine($"first DF tick: preferred {preferred}");
        Assert.Equal(TurnDirection.Left, preferred);
    }

    /// <summary>Flies until the aircraft first climbs in a hold (true, at its altitude then) or the procedure hands over (false).</summary>
    private (bool Held, double Altitude) FlyUntilTheHoldOrTheEnd(AircraftState ac)
    {
        bool started = false;
        bool held = false;
        double altitude = 0;
        FlyWhile(
            ac,
            a =>
            {
                if (a.Phases!.CurrentPhase is DepartureProcedurePhase phase)
                {
                    started = true;
                    held = phase.InClimbHold;
                    altitude = a.Altitude;
                    return !held;
                }

                return !started;
            },
            3600
        );
        _output.WriteLine($"climb hold flown: {held}, at {altitude:F0} ft");
        return (held, altitude);
    }

    private static LatLon FixPosition(string fix)
    {
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition(fix) ?? throw new InvalidOperationException($"no {fix}");
        return new LatLon(lat, lon);
    }

    private void AssertBearingFromPdzIn(LatLon to, int from, int last) => AssertBearingFromIn("PDZ", to, from, last);

    private void AssertBearingFromIn(string fix, LatLon to, int from, int last)
    {
        double bearing = OdpGroupSelector.MagneticBearing(fix, FixPosition(fix), to);
        _output.WriteLine($"magnetic bearing from {fix}: {bearing:F1}");
        Assert.True(OdpRouteResolver.InRange(from, last, true, (int)Math.Round(bearing)), $"{bearing:F1} is not in R-{from:000} CW R-{last:000}");
    }

    private static void AssertHoldsAtPdz(AircraftState ac, int feet) => AssertHoldsAt(ac, "PDZ", feet);

    private static void AssertHoldsAt(AircraftState ac, string fix, int feet)
    {
        ProcedureLeg hold = Assert.Single(Climb(ac).DepartureProcedureLegs!, l => l.Type == ProcedureLegType.HoldToAltitude);
        Assert.Equal(fix, hold.FixName);
        Assert.Equal(new CifpAltitudeRestriction(CifpAltitudeRestrictionType.AtOrAbove, feet), hold.AltitudeRestriction);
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

    private CommandResult Cto(AircraftState ac, string text)
    {
        ClearedForTakeoffCommand cto = Assert.IsType<ClearedForTakeoffCommand>(CommandParser.Parse(text).Value);
        CommandResult result = CommandDispatcher.Dispatch(cto, ac, TestDispatch.Context(Random.Shared));
        _output.WriteLine($"{text}: Success={result.Success} Message={result.Message}");
        return result;
    }

    private static InitialClimbPhase Climb(AircraftState ac) => Assert.Single(ac.Phases!.Phases.OfType<InitialClimbPhase>());

    private static void FlyWhile(AircraftState ac, Func<AircraftState, bool> keepGoing, int seconds)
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
            if (!keepGoing(ac))
            {
                return;
            }

            FlightPhysics.Update(ac, 1.0);
        }

        Assert.Fail($"the flight did not reach what the test waits for within {seconds} s");
    }
}
