using System.Globalization;
using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Pilot;
using Yaat.Sim.Tests.Authoring;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-396: a TAXI off a nose-in stand is never refused. When an aircraft parked at its stand blocks the turn off the stand,
/// the response and the pilot's readback say so, and the aircraft waits until it can turn. The real KOAK scenarios S1-OAK-1 and
/// S1-OAK-2/3/4, every other aircraft still at its stand.
/// </summary>
public class Yaat396TaxiOffNoseInStandTests(ITestOutputHelper output) : Yaat396StandTestBase(output)
{
    private const int HeldSeconds = 60;

    /// <summary>Clear of the stand: stand 29's connector to TE is 237 ft long.</summary>
    private const double LeftStand29Ft = 237.0;

    private const string Blocked29Note = "(29 needs a push first: the turn is blocked by SWA1905 at 27)";

    /// <summary>SWA5456 on 29 waits where it stands for SWA1905 on 27, named from the first tick, and taxis once it is gone.</summary>
    [Fact]
    public void TaxiOffStand29_BesideAnOccupiedStand_NamesTheBlocker_WaitsAndTaxisOnceItIsGone()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, "SWA5456");
        LatLon stand = aircraft.Position;
        CommandResult taxi = Send(engine, "SWA5456", TaxiOut);
        Assert.EndsWith(Blocked29Note, taxi.Message);

        for (int second = 0; second < HeldSeconds; second++)
        {
            engine.TickOneSecond();
            Assert.Equal("SWA1905", aircraft.Ground.AutoYieldTarget);
        }

        Assert.Equal(0.0, MovedFt(stand, aircraft), 1);

        engine.DeleteAircraft("SWA1905", "DEL");
        Assert.True(TaxisOut(engine, aircraft, stand, LeftStand29Ft), $"moved {MovedFt(stand, aircraft):F0} ft after SWA1905 was deleted");
    }

    /// <summary>SWA1118 on 24 is stopped part way through its turn by SWA2436 on 23: named in the response.</summary>
    [Fact]
    public void TaxiOffStand24_StoppedInsideItsTurn_NamesTheBlocker()
    {
        if (Build(TrainingFixtures.IdB) is not { } engine)
        {
            return;
        }

        CommandResult taxi = Send(engine, "SWA1118", TaxiOut);
        Assert.EndsWith("(24 needs a push first: the turn is blocked by SWA2436 at 23)", taxi.Message);
    }

    /// <summary>SWA1118 off 24 asks for under 2 kt in its turn, and still shows whom it waits for once SWA2436 stops it there.</summary>
    [Fact]
    public void TaxiOffStand24_StoppedInsideItsTurn_ShowsWhomItWaitsFor()
    {
        if (Build(TrainingFixtures.IdB) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, "SWA1118");
        Send(engine, "SWA1118", TaxiOut);
        for (int second = 0; second < HeldSeconds; second++)
        {
            engine.TickOneSecond();
        }

        Assert.Equal(0.0, aircraft.GroundSpeed);
        Assert.Equal(0.0, aircraft.Ground.SpeedLimit);
        Assert.Equal("SWA2436", aircraft.Ground.AutoYieldTarget);
        Assert.False(aircraft.Ground.AutoYieldIsFollowing);
    }

    /// <summary>The stands whose turn no parked aircraft stops keep the plain note.</summary>
    [Theory]
    [InlineData("SWA2436", "23", TrainingFixtures.IdB)]
    [InlineData("SWA969", "25", TrainingFixtures.IdA)]
    [InlineData("SWA969", "25", TrainingFixtures.IdB)]
    [InlineData("SWA1905", "27", TrainingFixtures.IdA)]
    [InlineData("SWA1905", "27", TrainingFixtures.IdB)]
    [InlineData("SWA1391", "31", TrainingFixtures.IdA)]
    [InlineData("SWA1391", "31", TrainingFixtures.IdB)]
    public void TaxiOffAStandWithRoomToTurn_KeepsThePlainNote(string callsign, string stand, string scenario)
    {
        if (Build(scenario) is not { } engine)
        {
            return;
        }

        CommandResult taxi = Send(engine, callsign, TaxiOut);
        Assert.EndsWith($"({stand} normally needs a push first)", taxi.Message);
    }

    /// <summary>A TAXIAUTO, which no pilot reads back, carries the note alone.</summary>
    [Fact]
    public void TaxiAutoOffStand29_NamesTheBlocker()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        CommandResult taxi = Send(engine, "SWA5456", AutoTaxiOut);
        Assert.EndsWith(Blocked29Note, taxi.Message);
        Assert.Null(taxi.PilotReadback);
    }

    /// <summary>
    /// The pilot of the blocked taxi says what stops it, last in the transmission: after a hold short, after a crossing of the same
    /// block, and after the commands chained behind the taxi.
    /// </summary>
    [Theory]
    [InlineData(TaxiOut)]
    [InlineData("TAXI U T B C")]
    [InlineData("TAXI U T B C, CROSS 28L")]
    [InlineData("TAXI U T B C; CROSS 28L")]
    [InlineData("TAXI U T B C, CROSS 28R")]
    [InlineData("TAXI U T B C; HS C")]
    public void TaxiOffStand29_ThePilotSaysTheTurnIsBlocked_LastInTheTransmission(string command)
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        (_, PilotTransmission readback) = SendAndHear(engine, "SWA5456", command);
        Assert.EndsWith(", we're blocked by the aircraft at gate 27, we'll wait", readback.Text);
        Assert.EndsWith(", we're blocked by the aircraft at gate two seven, we'll wait, southwest fifty four fifty six.", readback.SpeechText);
    }

    /// <summary>
    /// The response and the conflict detector agree at every stand of both scenarios: the turn is said to be blocked exactly when
    /// the aircraft has not moved at the end of the budget.
    /// </summary>
    [Theory]
    [MemberData(nameof(ParkedAircraft))]
    public void TheBlockedTurnNote_IsGivenExactlyWhenTheAircraftDoesNotLeaveItsStand(string callsign, string scenario)
    {
        if (Build(scenario) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, callsign);
        LatLon stand = aircraft.Position;
        string? standName = aircraft.Ground.ParkingSpot;
        CommandResult taxi = Send(engine, callsign, AutoTaxiOut);
        bool left = TaxisOut(engine, aircraft, stand, LeftAnyStandFt);

        bool saidBlocked = taxi.Message?.Contains("the turn is blocked by", StringComparison.Ordinal) == true;
        string seen =
            $"{callsign} off {standName}: \"{taxi.Message}\", moved {MovedFt(stand, aircraft):F0} ft, in {aircraft.Phases?.CurrentPhase?.Name}, "
            + $"limit {aircraft.Ground.SpeedLimit?.ToString("F1", CultureInfo.InvariantCulture) ?? "none"}, "
            + $"yields to {aircraft.Ground.AutoYieldTarget ?? "nobody"}";
        Output.WriteLine(seen);
        Assert.True(saidBlocked != left, seen);
        Assert.True(saidBlocked == (MovedFt(stand, aircraft) == 0.0), seen);
    }

    /// <summary>Every aircraft the two scenarios park at KOAK.</summary>
    public static TheoryData<string, string> ParkedAircraft()
    {
        var rows = new TheoryData<string, string>();
        foreach (string scenario in new[] { TrainingFixtures.IdA, TrainingFixtures.IdB })
        {
            using var json = JsonDocument.Parse(TrainingFixtures.Read(scenario));
            foreach (JsonElement aircraft in json.RootElement.GetProperty("aircraft").EnumerateArray())
            {
                if (aircraft.GetProperty("startingConditions").GetProperty("type").GetString() == "Parking")
                {
                    rows.Add(aircraft.GetProperty("aircraftId").GetString()!, scenario);
                }
            }
        }

        return rows;
    }
}
