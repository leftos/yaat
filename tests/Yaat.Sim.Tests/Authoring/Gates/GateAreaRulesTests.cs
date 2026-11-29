using Xunit;
using Yaat.Sim.Authoring.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Speech;

namespace Yaat.Sim.Tests.Authoring.Gates;

/// <summary><see cref="GateAreaRules"/>: the gate area panel's refusals, warnings and information lines, on committed layouts.</summary>
public class GateAreaRulesTests
{
    private const string OakFile = "src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/oak.json";

    [Fact]
    public void CheckAirline_TwoLetters_RefusedAsIata()
    {
        AirlineCodeCheck check = GateAreaRules.CheckAirline(" ua ", [], "OAK");

        Assert.False(check.Accepted);
        Assert.Equal("'UA' looks like an IATA two-letter code. Use the ICAO three-letter code (for example UAL).", check.Refusal);
    }

    [Fact]
    public void CheckAirline_NotThreeLetters_RefusedAsBadFormat()
    {
        AirlineCodeCheck check = GateAreaRules.CheckAirline("UA1", [], "OAK");

        Assert.False(check.Accepted);
        Assert.Equal("'UA1' is not a three-letter ICAO airline code.", check.Refusal);
    }

    [Fact]
    public void CheckAirline_UnknownCode_WarnedAndAccepted()
    {
        AirlineCodeCheck check = GateAreaRules.CheckAirline("qzx", ["SWA"], "OAK");

        Assert.Equal("QZX", check.Code);
        Assert.Equal(["'QZX' is not a known ICAO airline code. It will still match callsigns starting with QZX."], check.Notes);
    }

    [Fact]
    public void CheckAirline_KnownCodeNotServingTheAirport_GetsTheServedHereInfo()
    {
        Assert.True(AirlineDirectory.TryGetName("QFA", out string? name));

        AirlineCodeCheck check = GateAreaRules.CheckAirline("QFA", ["SWA"], "OAK");

        Assert.Equal("QFA", check.Code);
        Assert.Equal([$"{name} (QFA) is not among the airlines that serve OAK in YAAT's airline data."], check.Notes);
    }

    [Fact]
    public void CheckAirline_FirstCode_AddsTheExclusiveInfo_AndADuplicateIsDroppedSilently()
    {
        AirlineCodeCheck first = GateAreaRules.CheckAirline("SWA", [], "OAK");
        AirlineCodeCheck again = GateAreaRules.CheckAirline("swa", ["SWA"], "OAK");

        Assert.Equal(
            ["Tagged areas are kept for the listed airlines: other airlines and general-aviation callsigns will not be assigned here."],
            first.Notes
        );
        Assert.False(again.Accepted);
        Assert.Null(again.Refusal);
        Assert.Empty(again.Notes);
    }

    [Fact]
    public void SizeNotes_AboveTheEstimate_CountsTheStandsAndNamesTheTightest()
    {
        AirportGroundLayout layout = Oak();
        GateAreaFitResult fit = GateAreaFit.ForArea(layout, new ParkingAreaAlias("NORTHFIELD", ["MTN*"], null));
        StandEstimate tightest = fit.Tightest!;
        int below = fit.CountBelow(AirplaneDesignGroup.V);
        Assert.InRange(below, 1, fit.Stands.Count);

        IReadOnlyList<string> notes = GateAreaRules.SizeNotes(AirplaneDesignGroup.V, fit, GateAreaFit.AirportCeiling(layout));

        string expected =
            $"ADG V is larger than stand spacing suggests for {below} of {fit.Stands.Count} stands "
            + $"(tightest: {tightest.Name}, about ADG {tightest.About}). "
            + "Every stand in this area will take ADG V aircraft. Keep it only if the airport's gate chart says these stands take ADG V; "
            + "otherwise split the area.";
        Assert.Equal([expected], notes);
    }

    [Fact]
    public void SizeNotes_AboveTheAirportCeiling_Warns_AndViAddsItsInfo()
    {
        AirportGroundLayout layout = Oak();
        GateAreaFitResult fit = GateAreaFit.ForArea(layout, new ParkingAreaAlias("NORTHFIELD", ["MTN*"], null));

        IReadOnlyList<string> notes = GateAreaRules.SizeNotes(AirplaneDesignGroup.VI, fit, GateAreaFit.AirportCeiling(layout));

        Assert.Equal(3, notes.Count);
        Assert.Equal(
            "ADG VI is larger than this airport's design group (ADG V, from its widest runway). Aircraft that size are unlikely to operate here.",
            notes[1]
        );
        Assert.Equal("Only an area marked ADG VI takes aircraft with a wingspan of 262 ft or more.", notes[2]);
        Assert.Empty(GateAreaRules.SizeNotes(null, fit, AirplaneDesignGroup.V));
        Assert.Empty(GateAreaRules.SizeNotes(AirplaneDesignGroup.I, fit, AirplaneDesignGroup.V));
    }

    [Fact]
    public void OverlapWarnings_AcrossFiles_CountEachStandUnderTheFirstAreaCoveringIt()
    {
        AirportGroundLayout layout = Sfo();
        SidecarParkingArea signature = Listed("Signature", "SIG*", "src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/a.json");
        SidecarParkingArea terminalA = Listed("Terminal A", "A*", "src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/sfo.json");
        SidecarParkingArea allSig = Listed("All SIG", "SIG*", "src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/sfo.json");
        var area = new ParkingAreaState("Mixed", ["SIG1", "SIG2", "A*"], [], null);

        IReadOnlyList<string> warnings = GateAreaRules.OverlapWarnings(layout, [signature, terminalA, allSig], area.ToAlias());

        int sig = Parking(layout).Count(n => n.Name is "SIG1" or "SIG2");
        int a = Parking(layout).Count(n => n.Name!.StartsWith('A'));
        const string Tail = "which comes first in the file; this area's airlines and size will not apply to them.";
        Assert.Equal(
            [$"{sig} of these stands are already in area 'Signature', {Tail}", $"{a} of these stands are already in area 'Terminal A', {Tail}"],
            warnings
        );
    }

    [Fact]
    public void NoMatchWarnings_APatternCoveringNoStand_IsNamed()
    {
        var area = new ParkingAreaState("North", ["ZZQ*", "MTN*", "S7"], [], null);

        Assert.Equal(["'ZZQ*' matches no stand in this layout."], GateAreaRules.NoMatchWarnings(Oak(), area));
    }

    [Fact]
    public void CheckStandEdit_StandAPatternCovers_TakingItOutRefused_AddingItANoOp()
    {
        AirportGroundLayout layout = Sfo();
        GroundNode sig1 = Parking(layout).First(n => n.Name == "SIG1");
        var signature = new ParkingAreaState("Signature", ["SIG*"], [], null);

        StandEditCheck takeOut = GateAreaRules.CheckStandEdit(layout, signature, sig1, add: false);
        StandEditCheck add = GateAreaRules.CheckStandEdit(layout, signature, sig1, add: true);

        Assert.Equal(StandEditOutcome.Refused, takeOut.Outcome);
        Assert.Equal("SIG1 is covered by the pattern 'SIG*'; edit it in the sidecar file.", takeOut.Message);
        Assert.Equal(StandEditOutcome.NoOp, add.Outcome);
    }

    [Fact]
    public void CheckStandEdit_AreaWithNumber_Refused()
    {
        AirportGroundLayout layout = Sfo();
        GroundNode stand = Parking(layout).First(n => n.Name == "SIG1");

        StandEditCheck check = GateAreaRules.CheckStandEdit(layout, new ParkingAreaState("Plot {n}", ["{n}-*"], [], null), stand, add: true);

        Assert.Equal(StandEditOutcome.Refused, check.Outcome);
        Assert.Equal("Stands of 'Plot {n}' follow its {n} pattern; edit them in the sidecar file.", check.Message);
    }

    [Fact]
    public void CheckAreaName_NamedAsAnInvalidEntry_Refused()
    {
        var invalid = new SidecarParkingArea("Bad", [], [], null, OakFile);
        var valid = new SidecarParkingArea("Terminal 1", ["S7"], [], null, OakFile) { Alias = new ParkingAreaAlias("TERMINAL1", ["S7"], null) };

        Assert.Equal(
            OakFile + " already has an invalid entry named 'Bad'; fix it by hand first.",
            GateAreaRules.CheckAreaName(" b a d ", null, [invalid, valid])
        );
        Assert.Equal(
            "An area named 'Terminal 1' already exists in " + OakFile + ".",
            GateAreaRules.CheckAreaName("terminal 1", null, [invalid, valid])
        );
        Assert.Null(GateAreaRules.CheckAreaName("TERMINAL 1", valid, [invalid, valid]));
        Assert.Equal("An area needs a name.", GateAreaRules.CheckAreaName("  ", null, [valid]));
    }

    [Fact]
    public void NewAreaName_SkipsEveryCompactedNameInUse()
    {
        SidecarParkingArea[] areas = [new("Area 1", ["S7"], [], null, OakFile), new("AREA2", [], [], null, "b.json")];

        Assert.Equal("Area 3", GateAreaRules.NewAreaName(areas));
    }

    [Fact]
    public void AirlineSuggestions_TheAirportsCarriersFirst_ByArrivals()
    {
        Assert.True(AirportAirlines.TryGetAirlinesForAirport("OAK", out IReadOnlyList<AirportAirlineEntry>? served));
        AirportAirlineEntry busiest = served.MaxBy(e => e.Arrivals)!;

        IReadOnlyList<AirlineSuggestion> suggestions = AirlineDirectory.Suggestions("OAK");

        Assert.Equal(busiest.Icao, suggestions[0].Icao);
        Assert.True(suggestions[0].ServesAirport);
        Assert.Contains(suggestions, s => (s.Label == "ASA  Alaska Airlines") || (s.Icao == "ASA"));
        Assert.Equal(suggestions.Count, suggestions.Select(s => s.Icao).Distinct(StringComparer.Ordinal).Count());
    }

    private static SidecarParkingArea Listed(string area, string stand, string file) =>
        new(area, [stand], [], null, file) { Alias = new ParkingAreaAlias(ParkingAreaState.Compact(area), [stand], null) };

    private static IEnumerable<GroundNode> Parking(AirportGroundLayout layout) =>
        layout.Nodes.Values.Where(n => (n.Type == GroundNodeType.Parking) && (n.Name is not null));

    private static AirportGroundLayout Oak() => new TestAirportGroundData().GetLayout("OAK") ?? throw new InvalidOperationException("no OAK layout");

    private static AirportGroundLayout Sfo() => new TestAirportGroundData().GetLayout("SFO") ?? throw new InvalidOperationException("no SFO layout");
}
