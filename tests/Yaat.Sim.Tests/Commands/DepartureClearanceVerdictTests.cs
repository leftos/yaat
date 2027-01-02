using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Situation;
using Yaat.Sim.Tests.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// The verdict on a bare <c>CTO</c> or <c>LUAW</c> (<see cref="DepartureClearanceHandler.JudgeBareClearance"/>) at OAK, and the situation
/// flags and runway read from it: for each place a departure can be, the verdict and the command dispatched on the same staging agree.
/// </summary>
public sealed class DepartureClearanceVerdictTests(ITestOutputHelper output, OakPrefixFixture prefix)
    : OakCtoAtTaxiwayHoldShortTestsBase(output, prefix)
{
    private const ClearanceType Cto = ClearanceType.ClearedForTakeoff;
    private const ClearanceType Luaw = ClearanceType.LineUpAndWait;

    /// <summary>
    /// Where the aircraft is, whether a bare CTO and a bare LUAW are taken there, the runway cleared, and whether each is still offered
    /// (a clearance already given is taken again, but not offered).
    /// </summary>
    public static TheoryData<string, bool, bool, string?, bool, bool> Places() =>
        new()
        {
            { "not taxiing yet", false, false, null, false, false },
            { "taxiing", true, true, "28R", true, true },
            { "taxiing with a runway to cross", true, true, "28L", true, true },
            { "taxiing, no runway assigned", false, false, null, false, false },
            { "taxiing, no departure bar", false, false, null, false, false },
            { "taxiing to a stand", false, false, null, false, false },
            { "taxiing, another runway assigned", false, false, null, false, false },
            { "taxiing, held for release", false, false, null, false, false },
            { "taxiing, LUAW stored", true, true, "28R", true, false },
            { "taxiing, CTO stored", true, true, "28R", false, true },
            { "crossing a runway", true, true, "28L", true, true },
            { "at the departure bar", true, true, "28R", true, true },
            { "at the departure bar, held for release", false, false, null, false, false },
            { "at a crossed runway's bar", false, false, null, false, false },
            { "at a crossed runway's bar, no runway assigned", false, false, null, false, false },
            { "at an explicit hold short of a runway the route goes past, no runway assigned", false, false, null, false, false },
            { "at an explicit hold short of a runway on J, 28R assigned before the taxi", true, true, "28R", true, true },
            { "at an explicit hold short of a runway on J, no runway assigned", false, false, null, false, false },
            { "at an explicit hold short of a runway on E, no runway assigned", false, false, null, false, false },
            { "at a taxiway hold, the departure bar ahead", true, true, "28R", true, true },
            { "at a taxiway hold, no runway assigned", false, false, null, false, false },
            { "at a taxiway hold, no runway on the route", false, false, null, false, false },
            { "at a taxiway hold that reaches the runway", true, true, "28R", true, true },
            { "at a taxiway hold that does not reach the runway", false, false, null, false, false },
            { "at a spot hold, the departure bar ahead", true, true, "28R", true, true },
            { "lining up", true, false, "28R", true, false },
            { "lining up, held", true, true, "28R", true, false },
            { "lining up, cleared for takeoff", false, false, null, false, false },
            { "lining up to wait, then cleared for takeoff", true, false, "28R", false, false },
            { "lining up, a heavy cleared for takeoff", true, false, "28R", false, false },
            { "lined up and waiting", true, false, "28R", true, false },
            { "lined up, cleared for takeoff", true, false, "28R", false, false },
            { "taking off", false, false, null, false, false },
        };

    [Theory]
    [MemberData(nameof(Places))]
    public void Verdict_AgreesWithTheDispatch(string place, bool takesCto, bool takesLuaw, string? runway, bool offersCto, bool offersLuaw)
    {
        AssertAgrees(place, Cto, takesCto, runway);
        AssertAgrees(place, Luaw, takesLuaw, runway);

        SimulationEngine engine = Stage(place);
        engine.TickSituation();

        AircraftSituationState situation = engine.FindAircraft(Callsign)!.Situation;
        Assert.Equal(offersCto, situation.Flags.HasFlag(SituationFlags.TakesTakeoffClearance));
        Assert.Equal(offersLuaw, situation.Flags.HasFlag(SituationFlags.TakesLineUp));
        Assert.Equal((offersCto || offersLuaw) ? runway : null, situation.DepartureClearanceRunway);
    }

    /// <summary>At the departure bar in the second the clearance is given, before the aircraft starts to line up.</summary>
    [Theory]
    [InlineData("LUAW", true, false)]
    [InlineData("CTO", false, true)]
    public void ReleasedAtTheBar_OffersOnlyTheOtherClearance(string given, bool offersCto, bool offersLuaw)
    {
        SimulationEngine engine = Stage("at the departure bar");
        SendCto(engine, given);
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);

        engine.TickSituation();

        Assert.Equal(offersCto, aircraft.Situation.Flags.HasFlag(SituationFlags.TakesTakeoffClearance));
        Assert.Equal(offersLuaw, aircraft.Situation.Flags.HasFlag(SituationFlags.TakesLineUp));
        Assert.Equal("28R", aircraft.Situation.DepartureClearanceRunway);
    }

    [Fact]
    public void Flags_AreComputedEachSecond_AndSurviveASnapshot()
    {
        SimulationEngine engine = Stage("taxiing with a runway to cross");

        engine.TickOneSecond();

        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        const SituationFlags Both = SituationFlags.TakesTakeoffClearance | SituationFlags.TakesLineUp;
        Assert.Equal(Both, aircraft.Situation.Flags & Both);
        Assert.Equal("28L", aircraft.Situation.DepartureClearanceRunway);

        string json = JsonSerializer.Serialize(aircraft.Situation.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = AircraftSituationState.FromSnapshot(
            JsonSerializer.Deserialize<AircraftSituationStateDto>(json, RecordingJsonOptions.Default)!
        );
        Assert.Equal(Both, restored.Flags & Both);
        Assert.Equal("28L", restored.DepartureClearanceRunway);
    }

    /// <summary>A paused room runs no <c>Situation</c> step: the accepted taxi itself brings the offer.</summary>
    [Fact]
    public void TaxiAcceptedWhilePaused_OffersBothBeforeAnyTick()
    {
        SimulationEngine engine = Stage("not taxiing yet");

        Assert.True(engine.SendCommand(Callsign, "TAXI D C E RWY 28R").Success);

        AircraftSituationState situation = engine.FindAircraft(Callsign)!.Situation;
        const SituationFlags Both = SituationFlags.TakesTakeoffClearance | SituationFlags.TakesLineUp;
        Assert.Equal(Both, situation.Flags & Both);
        Assert.Equal("28R", situation.DepartureClearanceRunway);
        Assert.Equal(AircraftSituation.Taxiing, situation.Current);
    }

    /// <summary>The verdict for <paramref name="type"/> is as expected, and the bare command on the same staging is answered as it says.</summary>
    private void AssertAgrees(string place, ClearanceType type, bool taken, string? runway)
    {
        SimulationEngine engine = Stage(place);
        AircraftState aircraft = engine.FindAircraft(Callsign)!;

        DepartureClearanceVerdict verdict = DepartureClearanceHandler.JudgeBareClearance(aircraft, type);
        string command = (type == Cto) ? "CTO" : "LUAW";
        Output.WriteLine($"[{place}] assigned={aircraft.Phases?.AssignedRunway?.Designator ?? "none"}");
        CommandResult result = engine.SendCommand(Callsign, command);

        Output.WriteLine($"[{place}] {command}: verdict={verdict.Refusal} {verdict.Runway?.Designator} dispatch={result.Success} {result.Message}");
        Assert.True(taken == verdict.IsTaken, $"{place}: the verdict on {command} is {verdict.Refusal}");
        Assert.True(taken == result.Success, $"{place}: {command} was answered {result.Success}: {result.Message}");
        Assert.Equal(AsksForTheRunway(place), verdict.Refusal == DepartureClearanceRefusal.NoRunwayAssigned);
        Assert.Equal(AsksForTheRunway(place), result.Message?.Contains("RWY 28R/10L", StringComparison.Ordinal) == true);
        if (taken)
        {
            Assert.Equal(runway, verdict.Runway?.Designator);
            Assert.Equal(runway, engine.FindAircraft(Callsign)!.Phases?.AssignedRunway?.Designator);
        }
    }

    private static bool AsksForTheRunway(string place) => place.EndsWith("no runway assigned", StringComparison.Ordinal);

    private SimulationEngine Stage(string place) =>
        place switch
        {
            "not taxiing yet" => Assert.IsType<SimulationEngine>(NewPrefixEngine()),
            "taxiing" => Taxiing("TAXI D C E RWY 28R"),
            "taxiing with a runway to cross" => Taxiing("TAXI D J RWY 28L"),
            "taxiing, no runway assigned" => With(Taxiing("TAXI D C E RWY 28R"), a => a.Phases!.AssignedRunway = null),
            "taxiing, no departure bar" => Taxiing("TAXI D C"),
            "taxiing to a stand" => Taxiing("TAXIAUTO @29"),
            "taxiing, another runway assigned" => With(
                Taxiing("TAXI D C E RWY 28R"),
                a => a.Phases!.AssignedRunway = NavigationDatabase.Instance.GetRunway("OAK", "30")!
            ),
            "taxiing, held for release" => With(Taxiing("TAXI D C E RWY 28R"), a => a.Ground.HeldForRelease = true),
            "taxiing, LUAW stored" => Sent(Taxiing("TAXI D C E RWY 28R"), "LUAW"),
            "taxiing, CTO stored" => Sent(Taxiing("TAXI D C E RWY 28R"), "CTO"),
            "crossing a runway" => Until<CrossingRunwayPhase>(Sent(AtBar("TAXI D J RWY 28L", HoldShortReason.RunwayCrossing), "CROSS 28R")),
            _ => StageHeldOrLinedUp(place),
        };

    private SimulationEngine StageHeldOrLinedUp(string place) =>
        place switch
        {
            "at the departure bar" => AtDepartureBar(),
            "at the departure bar, held for release" => With(AtDepartureBar(), a => a.Ground.HeldForRelease = true),
            "at a crossed runway's bar" => AtBar("TAXI D J RWY 28L", HoldShortReason.RunwayCrossing),
            "at a crossed runway's bar, no runway assigned" => With(
                AtBar("TAXI D J RWY 28L", HoldShortReason.RunwayCrossing),
                a => a.Phases!.AssignedRunway = null
            ),
            "at an explicit hold short of a runway the route goes past, no runway assigned" => With(
                AtBar("TAXI D J HS 28R RWY 28L", HoldShortReason.ExplicitHoldShort),
                a => a.Phases!.AssignedRunway = null
            ),
            "at an explicit hold short of a runway on J, 28R assigned before the taxi" => Until<HoldingShortPhase>(
                Sent(EngineTaxiing("TAXI D J RWY 28R"), "TAXI D J HS 28R")
            ),
            "at an explicit hold short of a runway on J, no runway assigned" => AtBar("TAXI D J HS 28R", HoldShortReason.ExplicitHoldShort),
            "at an explicit hold short of a runway on E, no runway assigned" => AtBar("TAXI D C E HS 28R", HoldShortReason.ExplicitHoldShort),
            "at a taxiway hold, the departure bar ahead" => HeldShortOf("TAXI D C E HS J RWY 28R", "J"),
            "at a taxiway hold, no runway assigned" => With(HeldShortOf("TAXI D C E HS J RWY 28R", "J"), a => a.Phases!.AssignedRunway = null),
            "at a taxiway hold, no runway on the route" => HeldShortOf("TAXI D C HS E", "E"),
            "at a taxiway hold that reaches the runway" => HeldShortOf("TAXI D C HS E RWY 28R", "E"),
            "at a taxiway hold that does not reach the runway" => With(
                HeldShortOf("TAXI D C HS E", "E"),
                a => a.Phases!.AssignedRunway = NavigationDatabase.Instance.GetRunway("OAK", "33")!
            ),
            "at a spot hold, the departure bar ahead" => With(HeldShortOf("TAXI D C E HS J RWY 28R", "J"), HoldAtASpotInstead),
            _ => StageOnTheRunway(place),
        };

    private SimulationEngine StageOnTheRunway(string place) =>
        place switch
        {
            "lining up" => Until<LineUpPhase>(Sent(AtDepartureBar(), "LUAW")),
            "lining up, held" => Sent(Until<LineUpPhase>(Sent(AtDepartureBar(), "LUAW")), "HOLD"),
            "lining up, cleared for takeoff" => Until<LineUpPhase>(Sent(AtDepartureBar(), "CTO")),
            "lining up to wait, then cleared for takeoff" => Sent(Until<LineUpPhase>(Sent(AtDepartureBar(), "LUAW")), "CTO"),
            "lining up, a heavy cleared for takeoff" => Until<LineUpPhase>(Sent(With(AtDepartureBar(), a => a.AircraftType = "B744"), "CTO")),
            "lined up and waiting" => Until<LinedUpAndWaitingPhase>(Sent(AtDepartureBar(), "LUAW")),
            "lined up, cleared for takeoff" => Sent(Until<LinedUpAndWaitingPhase>(Sent(AtDepartureBar(), "LUAW")), "CTO"),
            "taking off" => Until<TakeoffPhase>(Sent(AtDepartureBar(), "CTO")),
            _ => throw new ArgumentOutOfRangeException(nameof(place), place, "no such staging"),
        };

    private SimulationEngine Taxiing(string clearance) => Until<TaxiingPhase>(EngineTaxiing(clearance));

    private SimulationEngine AtDepartureBar() => AtBar("TAXI D C E RWY 28R", HoldShortReason.DestinationRunway);

    private SimulationEngine AtBar(string clearance, HoldShortReason reason) => EngineHoldingShortOfRunway(clearance, reason);

    private SimulationEngine HeldShortOf(string clearance, string target)
    {
        SimulationEngine engine = EngineTaxiing(clearance);
        TickUntil(engine, a => IsHoldingShortOf(a, target), TaxiToHoldLimitSeconds, $"holding short of {target}");
        return engine;
    }

    /// <summary>The bar held at, on the route and in the phase, becomes one short of OAK's spot I8R.</summary>
    private static void HoldAtASpotInstead(AircraftState aircraft)
    {
        HoldingShortPhase holding = Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        List<HoldShortPoint> bars = aircraft.Ground.AssignedTaxiRoute!.HoldShortPoints;
        var spot = new HoldShortPoint
        {
            NodeId = holding.HoldShort.NodeId,
            Reason = HoldShortReason.ExplicitHoldShort,
            TargetName = "$I8R",
        };
        bars[bars.IndexOf(holding.HoldShort)] = spot;
        holding.RebindHoldShort(spot);
    }

    private SimulationEngine Until<TPhase>(SimulationEngine engine)
        where TPhase : Phase
    {
        TickUntil(engine, a => a.Phases?.CurrentPhase is TPhase, CtoToTakeoffLimitSeconds, $"in {typeof(TPhase).Name}");
        return engine;
    }

    private SimulationEngine Sent(SimulationEngine engine, string command)
    {
        SendCto(engine, command);
        return engine;
    }

    private static SimulationEngine With(SimulationEngine engine, Action<AircraftState> change)
    {
        change(engine.FindAircraft(Callsign)!);
        return engine;
    }
}
