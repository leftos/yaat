using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3033: a line-up or takeoff clearance at a destination-runway bar on a taxiway that joins the runway downfield of its
/// full-length entry (SFO 1R at M, 1L at M, 1L at H) names the intersection in the readback, given at the bar or while taxiing
/// to it: "line up and wait runway 1R at M" (7110.65 3-9-4.m, 3-9-10.b).
/// </summary>
public class SfoDownfieldIntersectionLineUpTests(ITestOutputHelper output)
{
    private const string Callsign = "N3033";
    private const int TaxiLimitSeconds = 900;

    private static PilotSpeechText AppliedReadback(ParsedCommand command, CommandResult result, AircraftState aircraft)
    {
        var compound = new CompoundCommand([new ParsedBlock(null, [command])]);
        PilotSpeechText? readback = PilotResponder.BuildReadbackAsApplied(
            compound,
            result,
            aircraft,
            PilotSpeechContext.Canonical,
            ActiveRunways.Empty
        );
        Assert.NotNull(readback);
        return readback;
    }

    private (SfoGround Ground, AircraftState Aircraft)? TaxiedTo(string taxi)
    {
        SfoGround? built = SfoGroundHarness.Build(output, AutoCrossRunwayMode.All);
        if (built is not { } ground)
        {
            return null;
        }
        AircraftState aircraft = SfoGroundHarness.SpawnAtSpot(ground, Callsign, "B738", "1");
        CommandResult taxiResult = ground.Engine.SendCommand(Callsign, taxi);
        Assert.True(taxiResult.Success, $"{taxi} refused: {taxiResult.Message}");
        return (ground, aircraft);
    }

    private static bool AtDestinationBar(AircraftState a) =>
        a.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.Reason: HoldShortReason.DestinationRunway };

    [Theory]
    [InlineData("TAXI A M 1R", "1R", "M", "one right", "mike")]
    [InlineData("TAXI A M 1L", "1L", "M", "one left", "mike")]
    [InlineData("TAXI A H 1L", "1L", "H", "one left", "hotel")]
    public void LuawAtDownfieldDestinationBar_ReadsBackTheIntersection_AndCtoNamesIt(
        string taxi,
        string runway,
        string taxiway,
        string spokenRunway,
        string spokenTaxiway
    )
    {
        if (TaxiedTo(taxi) is not ({ } ground, { } aircraft))
        {
            return;
        }
        Assert.True(
            SfoGroundHarness.TickUntil(ground.Engine, () => AtDestinationBar(aircraft), TaxiLimitSeconds, null) > 0,
            $"never held short of {runway} on {taxiway}"
        );
        HoldingShortPhase holding = Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(taxiway, RunwayEntryPoint.Resolve(ground.Layout, holding.HoldShort.NodeId, runway, currentTaxiway: null));

        CommandResult luaw = ground.Engine.SendCommand(Callsign, "LUAW");
        Assert.True(luaw.Success, luaw.Message);
        PilotSpeechText luawReadback = AppliedReadback(new LineUpAndWaitCommand(), luaw, aircraft);
        Assert.StartsWith($"line up and wait runway {runway} at {taxiway}", luawReadback.Terminal);
        Assert.Contains($"line up and wait runway {spokenRunway} at {spokenTaxiway}", luawReadback.Tts);
        Assert.Equal(taxiway, aircraft.Phases?.LineUpIntersectionTaxiway);

        Assert.True(
            SfoGroundHarness.TickUntil(ground.Engine, () => aircraft.Phases?.CurrentPhase is LinedUpAndWaitingPhase, TaxiLimitSeconds, null) > 0
        );
        CommandResult cto = ground.Engine.SendCommand(Callsign, "CTO");
        Assert.True(cto.Success, cto.Message);
        Assert.StartsWith(
            $"cleared for takeoff runway {runway} at {taxiway}",
            AppliedReadback(new ClearedForTakeoffCommand(new DefaultDeparture()), cto, aircraft).Terminal
        );
    }

    [Theory]
    [InlineData("TAXI A M 1R", "1R", "M")]
    [InlineData("TAXI A H 1L", "1L", "H")]
    public void CtoAtDownfieldDestinationBar_ReadsBackTheIntersection(string taxi, string runway, string taxiway)
    {
        if (TaxiedTo(taxi) is not ({ } ground, { } aircraft))
        {
            return;
        }
        Assert.True(SfoGroundHarness.TickUntil(ground.Engine, () => AtDestinationBar(aircraft), TaxiLimitSeconds, null) > 0);
        CommandResult cto = ground.Engine.SendCommand(Callsign, "CTO");
        Assert.True(cto.Success, cto.Message);
        Assert.StartsWith(
            $"cleared for takeoff runway {runway} at {taxiway}",
            AppliedReadback(new ClearedForTakeoffCommand(new DefaultDeparture()), cto, aircraft).Terminal
        );
    }

    [Theory]
    [InlineData("TAXI A M 1R", "1R", "M")]
    [InlineData("TAXI A H 1L", "1L", "H")]
    public void LuawWhileTaxiingToDownfieldBar_ReadsBackTheIntersection(string taxi, string runway, string taxiway)
    {
        if (TaxiedTo(taxi) is not ({ } ground, { } aircraft))
        {
            return;
        }
        CommandResult luaw = ground.Engine.SendCommand(Callsign, "LUAW");
        Assert.True(luaw.Success, luaw.Message);
        Assert.StartsWith($"line up and wait runway {runway} at {taxiway}", AppliedReadback(new LineUpAndWaitCommand(), luaw, aircraft).Terminal);
        Assert.Equal(taxiway, aircraft.Phases?.LineUpIntersectionTaxiway);
    }

    /// <summary>
    /// A line-up stored while taxiing to one runway's bar, then a re-taxi to another bar before arrival (which drops the stored line-up)
    /// and a line-up given again: the aircraft lines up at the new bar's taxiway, never the first route's, and at a full-length bar it
    /// names no intersection at all.
    /// </summary>
    [Theory]
    [InlineData("TAXI A M 1R", "TAXI A H 1L", "1L", "H")]
    [InlineData("TAXI A H 1L", "TAXI A M 1R", "1R", "M")]
    [InlineData("TAXI A M 1R", "TAXI A A1 1R", "1R", null)]
    public void LuawWhileTaxiing_ThenReTaxiToAnotherBar_LinesUpAtTheNewBarsTaxiway(string firstTaxi, string reTaxi, string runway, string? taxiway)
    {
        if (TaxiedTo(firstTaxi) is not ({ } ground, { } aircraft))
        {
            return;
        }
        CommandResult first = ground.Engine.SendCommand(Callsign, "LUAW");
        Assert.True(first.Success, first.Message);
        CommandResult retaxied = ground.Engine.SendCommand(Callsign, reTaxi);
        Assert.True(retaxied.Success, $"{reTaxi} refused: {retaxied.Message}");
        CommandResult luaw = ground.Engine.SendCommand(Callsign, "LUAW");
        Assert.True(luaw.Success, luaw.Message);
        string readback = AppliedReadback(new LineUpAndWaitCommand(), luaw, aircraft).Terminal;
        Assert.StartsWith(taxiway is null ? $"line up and wait runway {runway}" : $"line up and wait runway {runway} at {taxiway}", readback);
        if (taxiway is null)
        {
            Assert.DoesNotContain($"runway {runway} at", readback);
        }

        Assert.True(
            SfoGroundHarness.TickUntil(ground.Engine, () => aircraft.Phases?.CurrentPhase is LinedUpAndWaitingPhase, TaxiLimitSeconds, null) > 0
        );
        Assert.Equal(taxiway, aircraft.Phases?.LineUpIntersectionTaxiway);
    }

    /// <summary>
    /// A line-up stored while taxiing to 1L at M, then a re-taxi whose route ends at an explicit hold short of 1L on H with a takeoff
    /// clearance stored for it: the intersection remembered is the one that explicit hold names, the hold the clearance applies at,
    /// never the first route's M.
    /// </summary>
    [Fact]
    public void CtoStoredForAnExplicitRunwayHold_AfterReTaxi_NamesThatHoldsEntry_NeverTheOldBars()
    {
        if (TaxiedTo("TAXI A M 1L") is not ({ } ground, { } aircraft))
        {
            return;
        }
        CommandResult luaw = ground.Engine.SendCommand(Callsign, "LUAW");
        Assert.True(luaw.Success, luaw.Message);
        Assert.Equal("M", aircraft.Phases?.LineUpIntersectionTaxiway);

        CommandResult retaxied = ground.Engine.SendCommand(Callsign, "TAXI A H HS 1L");
        Assert.True(retaxied.Success, $"TAXI A H HS 1L refused: {retaxied.Message}");
        CommandResult cto = ground.Engine.SendCommand(Callsign, "CTO");
        Assert.True(cto.Success, cto.Message);

        TaxiRoute route = Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute);
        HoldShortPoint hold = route.HoldShortPoints.Last(h => h.Reason == HoldShortReason.ExplicitHoldShort);
        string? expected = RunwayEntryPoint.Resolve(ground.Layout, hold.NodeId, "1L", currentTaxiway: null);
        output.WriteLine($"explicit hold {hold.NodeId} ({hold.TargetName}) names {expected ?? "(full length)"}");
        Assert.NotEqual("M", aircraft.Phases?.LineUpIntersectionTaxiway);
        Assert.Equal(expected, aircraft.Phases?.LineUpIntersectionTaxiway);
        Assert.Equal("H", expected);
    }

    /// <summary>
    /// A line-up given while held short of a taxiway with no runway assigned is stored by the hold-short path
    /// (<c>LineUpFromHoldShort</c>'s taxiway-target branch), which remembers no intersection; the taxi applies it at the 1L bar on M and
    /// the aircraft lines up there remembering M. A TAXI always assigns the runway its route reaches, so the test clears the assignment
    /// on the held aircraft to reach that branch.
    /// </summary>
    [Fact]
    public void LuawAtATaxiwayHoldWithNoRunwayAssigned_LinesUpRememberingTheBarsIntersection()
    {
        if (TaxiedTo("TAXI A M RWY 1L HS M") is not ({ } ground, { } aircraft))
        {
            return;
        }
        Assert.True(
            SfoGroundHarness.TickUntil(
                ground.Engine,
                () => aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.Reason: HoldShortReason.ExplicitHoldShort },
                TaxiLimitSeconds,
                null
            ) > 0,
            "never held short of M"
        );
        aircraft.Phases!.AssignedRunway = null;
        CommandResult luaw = ground.Engine.SendCommand(Callsign, "LUAW");
        Assert.True(luaw.Success, luaw.Message);

        Assert.True(
            SfoGroundHarness.TickUntil(ground.Engine, () => aircraft.Phases?.CurrentPhase is LinedUpAndWaitingPhase, TaxiLimitSeconds, null) > 0
        );
        Assert.Equal("M", aircraft.Phases?.LineUpIntersectionTaxiway);
    }
}
