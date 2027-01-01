using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// What <see cref="TransmissionWords"/> gathers from the aircraft for a command about to be given, and the memory of which AI
/// positions have spoken to it (<see cref="AircraftState.AiSpokenToByPositionIds"/>).
/// </summary>
public class TransmissionWordsTests
{
    private const string ZoaSnapshotPath = "TestData/artcc-zoa-snapshot.json";
    private const string Callsign = AiTestFixture.Callsign;
    private const string AcrossBothRunways = "TAXI D C B W 30";
    private static readonly AiIntent Intent = new("test", "because");

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public TransmissionWordsTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData(
        "SWA2374",
        "B738",
        "29",
        "PUSH TE FACE S",
        "Southwest 2374, Oakland Ground, pushback onto TE at your discretion, face south, call for taxi"
    )]
    [InlineData("SWA919", "B738", "14", "PUSH T FACE S", "Southwest 919, Oakland Ground, pushback onto T approved, face south")]
    public void Push_IsAtTheCrewsDiscretionOnlyFromAMarkedStand(string callsign, string type, string stand, string command, string expected)
    {
        Stage stage = AtOak(callsign, type, stand);

        Assert.Equal(expected, stage.Words(command)?.Terminal);
    }

    [Fact]
    public void Push_AtSfo_NamesSanFranciscoGround()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        AiPositionConfig ground = TestAiPositions.SfoGround(_zoa!);
        var stage = new Stage(Load(Scenario("UAL12", "B738", "D11").Replace("\"OAK\"", "\"SFO\""), ground), ground, "UAL12");

        string? words = stage.Words("PUSH A")?.Terminal;

        Assert.Equal($"United 12, {ground.RadioName}, pushback onto A approved", words);
    }

    [Fact]
    public void Taxi_WithACrossingAhead_HoldsShortOfIt_AndLeavesTheAircraftAsItWas()
    {
        Stage stage = AtOak(Callsign, "C172", "SIG1");
        string before = JsonSerializer.Serialize(stage.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);

        string? words = stage.Words(AcrossBothRunways)?.Terminal;

        Assert.Equal("N152SP, Oakland Ground, runway 30, taxi via D, C, B, W, hold short of runway 28R", words);
        Assert.Equal(before, JsonSerializer.Serialize(stage.Engine.CaptureSnapshot(), RecordingJsonOptions.Default));
    }

    [Fact]
    public void Taxi_WithTheCrossingsPreCleared_CrossesThem()
    {
        Stage stage = AtOak(Callsign, "C172", "SIG1");
        stage.Engine.Scenario!.AutoCrossRunwayMode = AutoCrossRunwayMode.All;

        string words = stage.Words(AcrossBothRunways)!.Terminal;

        Assert.EndsWith("cross runway 28R, cross runway 28L", words, StringComparison.Ordinal);
    }

    [Fact]
    public void Taxi_ToAStand_NamesIt()
    {
        Stage stage = AtOak(Callsign, "C172", "SIG1");

        string words = stage.Words("TAXI D C B W U TE @29")!.Terminal;

        Assert.StartsWith("N152SP, Oakland Ground, taxi to gate 29 via D, C, B, W, U, TE", words, StringComparison.Ordinal);
    }

    [Fact]
    public void Taxi_ToAnAircraftInItsLandingPhase_HasNoWords()
    {
        Stage stage = AtOak(Callsign, "C172", "SIG1");
        Assert.NotNull(stage.Words(AcrossBothRunways));

        stage.Aircraft.Phases = new PhaseList();
        stage.Aircraft.Phases.Add(new LandingPhase());

        Assert.Null(stage.Words(AcrossBothRunways));
    }

    [Fact]
    public void Taxi_ThatResolvesToNoRoute_HasNoWords() => Assert.Null(AtOak(Callsign, "C172", "SIG1").Words("TAXI ZZ 30"));

    [Fact]
    public void Cross_NamesItsTaxiwayAndTheNextRunwayNotCleared()
    {
        Stage stage = AtOak(Callsign, "C172", "SIG1");
        stage.Give(AcrossBothRunways);

        Assert.Equal("N2SP, cross runway 28R at B, hold short of runway 28L", stage.Words("CROSS 28R")?.Terminal);

        stage.Give("CROSS 28R");
        string? second = stage.Words("CROSS 28L")?.Terminal;
        Assert.Equal("N2SP, cross runway 28L at B, hold short of runway 30", second);
    }

    [Fact]
    public void Cross_SaysACrossingAlreadyClearedBeforeTheNextHoldShort()
    {
        Stage stage = AtOak(Callsign, "C172", "SIG1");
        stage.Give(AcrossBothRunways);
        stage.Give("CROSS 28L");

        Assert.Equal("N2SP, cross runway 28R at B, cross runway 28L, hold short of runway 30", stage.Words("CROSS 28R")?.Terminal);
    }

    [Fact]
    public void Cross_SaysACrossingTheRoomClearedAsAnInactiveRunway()
    {
        Stage stage = AtOak(Callsign, "C172", "SIG1");
        SimScenarioState scenario = stage.Engine.Scenario!;
        scenario.AutoCrossRunwayMode = AutoCrossRunwayMode.InactiveOnly;
        scenario.ActiveRunways = ActiveRunways.Empty.With("OAK", [new ActiveRunway("28R", ActiveRunwayUse.Both)]);
        stage.Give(AcrossBothRunways);

        Assert.Equal("N2SP, cross runway 28R at B, cross runway 28L, hold short of runway 30", stage.Words("CROSS 28R")?.Terminal);
    }

    [Fact]
    public void AfterAContact_ThePositionNamesItselfAgain()
    {
        Stage stage = AtOak(Callsign, "C172", "SIG1");
        stage.Give(AcrossBothRunways);
        Assert.Equal("N2SP, contact Tower, 127.2", stage.Words("CT OAK_TWR")?.Terminal);

        stage.Give("CT OAK_TWR");

        Assert.Empty(stage.Aircraft.AiSpokenToByPositionIds);
        Assert.Equal("N152SP, Oakland Ground, hold position", stage.Words("HP")?.Terminal);
    }

    [Fact]
    public void Contact_WithinTheFacility_SaysTheFunctionAlone_AndAnotherFacilityByName()
    {
        Stage stage = AtOak(Callsign, "C172", "SIG1");

        Assert.Equal("N152SP, Oakland Ground, contact Tower, 127.2", stage.Words("CT OAK_TWR")?.Terminal);
        Assert.StartsWith("N152SP, Oakland Ground, contact NorCal ", stage.Words("CT NCT_APP")?.Terminal, StringComparison.Ordinal);
        Assert.Null(stage.Words("CT NOPE_TWR"));
    }

    [Fact]
    public void Standby_SaysTheWordsMadeWithItsReason()
    {
        Stage stage = AtOak(Callsign, "C172", "SIG1");
        AiCommandRequest request = stage.Request("STBY traffic SWA on W") with
        {
            StandbyWords = new PilotSpeechText("traffic Southwest on W", "traffic southwest on whiskey"),
        };

        PilotSpeechText? words = TransmissionWords.For(stage.Engine, request);

        Assert.Equal("N152SP, Oakland Ground, stand by, traffic Southwest on W", words?.Terminal);
        Assert.EndsWith("stand by, traffic southwest on whiskey", words?.Tts, StringComparison.Ordinal);
    }

    [Fact]
    public void ALaterTransmission_LeavesThePositionOut_AndAnotherPositionNamesItself()
    {
        Stage stage = AtOak(Callsign, "C172", "SIG1");
        Assert.Equal("N152SP, Oakland Ground, hold position", stage.Words("HP")?.Terminal);

        stage.Give("STBY");

        Assert.Equal("N2SP, hold position", stage.Words("HP")?.Terminal);
        Stage tower = stage with { From = TestAiPositions.OakTower(_zoa!) };
        Assert.Equal("N152SP, Oakland Tower, hold position", tower.Words("HP")?.Terminal);
    }

    [Fact]
    public void ARefusedCommand_IsNotRememberedAsTheFirstTransmission()
    {
        Stage stage = AtOak(Callsign, "C172", "SIG1");

        CommandResult result = stage.Engine.DispatchAiCommand(stage.From, Callsign, "CTO");

        Assert.False(result.Success);
        Assert.Empty(stage.Aircraft.AiSpokenToByPositionIds);
    }

    [Theory]
    [InlineData("N772SP", true, "N152SP")]
    [InlineData("N772SP", false, "N2SP")]
    [InlineData("N773SP", true, "N152SP")]
    [InlineData("SKW2SP", true, "N152SP")]
    public void ARegistrationIsShortened_UnlessASimilarOneTalksToThePosition(string other, bool onFrequency, string expected)
    {
        Stage stage = AtOak(Callsign, "C172", "SIG1");
        stage.Give("STBY");
        stage.Engine.World.AddAircraft(
            new AircraftState
            {
                Callsign = other,
                AircraftType = "C172",
                Position = stage.Aircraft.Position,
                IsOnGround = true,
                AirportId = "OAK",
                TunedPosition = onFrequency ? stage.From.Identity : null,
            }
        );

        Assert.Equal($"{expected}, hold position", stage.Words("HP")?.Terminal);
    }

    [Fact]
    public void WhoHasSpokenToTheAircraft_SurvivesASnapshot()
    {
        Stage stage = AtOak(Callsign, "C172", "SIG1");
        stage.Give("STBY");
        Assert.Equal([stage.From.PositionId], stage.Aircraft.AiSpokenToByPositionIds);

        string json = JsonSerializer.Serialize(stage.Aircraft.ToSnapshot(), RecordingJsonOptions.Default);
        SimulationEngine restored = Load(Scenario(Callsign, "C172", "SIG1"), stage.From);
        restored.RestoreFromSnapshot(stage.Engine.CaptureSnapshot());

        Assert.Contains("AiSpokenToByPositionIds", json, StringComparison.Ordinal);
        Assert.Equal([stage.From.PositionId], restored.FindAircraft(Callsign)!.AiSpokenToByPositionIds);
    }

    [Fact]
    public void AReplay_EndsWithTheSamePositionsAsTheLiveRun()
    {
        Assert.SkipWhen(!File.Exists(ZoaSnapshotPath), "ZOA config not available");
        Stage live = AtOak(Callsign, "C172", "SIG1");
        AiTestFixture.Tick(live.Engine, 3);
        live.Give("STBY");
        AiTestFixture.Tick(live.Engine, 3);
        (live with { From = TestAiPositions.OakTower(_zoa!) }).Give("HP");
        AiTestFixture.Tick(live.Engine, 2);
        Assert.Equal(2, live.Aircraft.AiSpokenToByPositionIds.Count);
        live.Give("CT OAK_TWR");
        AiTestFixture.Tick(live.Engine, 2);
        Assert.Single(live.Aircraft.AiSpokenToByPositionIds);

        var replay = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        SimScenarioState scenario = live.Engine.Scenario!;
        replay.Replay(
            new SessionRecording
            {
                Version = 2,
                ScenarioJson = Scenario(Callsign, "C172", "SIG1"),
                RngSeed = 7,
                SessionStartUtc = scenario.SessionStartUtc,
                ArtccConfigJson = File.ReadAllText(ZoaSnapshotPath),
                Actions = [.. scenario.ActionLog],
                TotalElapsedSeconds = scenario.ElapsedSeconds,
                InitialControllerAi = scenario.ControllerAi!.ToSnapshot(),
            },
            scenario.ElapsedSeconds
        );

        Assert.Equal(live.Aircraft.AiSpokenToByPositionIds, replay.FindAircraft(Callsign)!.AiSpokenToByPositionIds);
    }

    [Theory]
    [InlineData("BEHIND SWA100 TAXI T U W 30", "behind the ")]
    [InlineData("GIVEWAY SWA100 TAXI T U W 30", "behind the ")]
    [InlineData("TAXI T U W 30 GIVEWAY SWA100", "give way to the ")]
    [InlineData("TAXI T U W 30, GIVEWAY SWA100", "give way to the ")]
    [InlineData("GIVEWAY SWA100", null)]
    [InlineData("BEHIND SWA100 PUSH", null)]
    [InlineData("BEHIND SWA100 TAXI T U W 30 GIVEWAY UAL200", null)]
    [InlineData("TAXI T U W 30; GIVEWAY SWA100", null)]
    public void ATaxiThatWaits_HasWords_AndNoOtherCompoundDoes(string command, string? lead)
    {
        Stage stage = WithTraffic(taxiingKts: 15);

        PilotSpeechText? words = stage.Words(command);

        if (lead is null)
        {
            Assert.Null(words);
        }
        else
        {
            Assert.NotNull(words);
            Assert.Contains(lead, words.Terminal);
        }
    }

    [Theory]
    [InlineData("BEHIND SWA100 TAXI T U W 30", "behind", 15, " taxiing east", " taxiing east")]
    [InlineData("TAXI T U W 30 GIVEWAY SWA100", "give way to", 15, " taxiing east", " taxiing east")]
    [InlineData("BEHIND SWA100 TAXI T U W 30", "behind", 0, "", "")]
    public void ATaxiThatWaits_NamesTheTrafficItsWayAndItsTaxiway(string command, string lead, int taxiingKts, string moving, string said)
    {
        Stage stage = WithTraffic(taxiingKts);
        string plain = stage.Words("TAXI T U W 30")!.Terminal;
        string plainSpoken = stage.Words("TAXI T U W 30")!.Tts;
        const string Station = "Oakland Ground, ";

        PilotSpeechText? words = stage.Words(command);

        Assert.NotNull(words);
        string spokenTaxi = plainSpoken[plainSpoken.IndexOf("runway", StringComparison.Ordinal)..];
        string traffic = $"{lead} the Southwest{moving} on T";
        string trafficSpoken = $"{lead} the southwest{said} on tango";
        bool yieldsOnTheWay = lead == "give way to";
        Assert.Equal(yieldsOnTheWay ? $"{plain}, {traffic}" : plain.Replace(Station, $"{Station}{traffic}, "), words.Terminal);
        Assert.EndsWith(yieldsOnTheWay ? $"{spokenTaxi}, {trafficSpoken}" : $"{trafficSpoken}, {spokenTaxi}", words.Tts);
    }

    [Theory]
    [InlineData("BEHIND SWA100 TAXI T U W 30", "behind the Southwest")]
    [InlineData("TAXI T U W 30 GIVEWAY SWA100", "give way to the Southwest")]
    public void TheControllerAndThePilot_NameTheTrafficAlike(string command, string named)
    {
        Stage stage = WithTraffic(taxiingKts: 15);
        var applied = new PilotResponder.AppliedCompound(CommandParser.ParseCompound(command).Value!, new CommandResult(true), ActiveRunways.Empty)
        {
            FindTraffic = stage.Engine.FindAircraft,
        };

        PilotSpeechText? said = stage.Words(command);
        PilotSpeechText? readBack = PilotResponder.BuildReadbackAsApplied(applied, stage.Aircraft, PilotSpeechContext.Canonical);

        Assert.Contains(named, said!.Terminal);
        Assert.Contains(named, readBack!.Terminal);
    }

    [Fact]
    public void ATaxiBehindAnAircraftThatIsNotThere_HasNoWords() => Assert.Null(WithTraffic(taxiingKts: 15).Words("BEHIND NOPE1 TAXI T U W 30"));

    /// <summary>The asker on its stand and SWA100 on taxiway T, heading east at <paramref name="taxiingKts"/>.</summary>
    private Stage WithTraffic(int taxiingKts)
    {
        Stage stage = AtOak("SWA919", "B738", "14");
        AirportGroundLayout layout = new TestAirportGroundData().GetLayout("OAK")!;
        GroundEdge edge = layout
            .Edges.OfType<GroundEdge>()
            .Where(e => e.TaxiwayName == "T")
            .MaxBy(e => GeoMath.DistanceNm(e.Nodes[0].Position, e.Nodes[1].Position))!;
        LatLon from = edge.Nodes[0].Position;
        LatLon to = edge.Nodes[1].Position;
        stage.Engine.World.AddAircraft(
            new AircraftState
            {
                Callsign = "SWA100",
                AircraftType = "B738",
                Position = new LatLon((from.Lat + to.Lat) / 2, (from.Lon + to.Lon) / 2),
                TrueHeading = new TrueHeading(90),
                IndicatedAirspeed = taxiingKts,
                IsOnGround = true,
                AirportId = "OAK",
            }
        );
        return stage;
    }

    private Stage AtOak(string callsign, string type, string stand)
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa!);
        return new Stage(Load(Scenario(callsign, type, stand), ground), ground, callsign);
    }

    private SimulationEngine Load(string scenario, AiPositionConfig position) => AiTestFixture.Load(scenario, _zoa!, 7, [position]);

    private static string Scenario(string callsign, string type, string stand) =>
        AiTestFixture.ParkedAtOak.Replace("N152SP", callsign).Replace("C172", type).Replace("SIG1", stand);

    /// <summary>One aircraft on its stand and the AI position that speaks to it.</summary>
    private sealed record Stage(SimulationEngine Engine, AiPositionConfig From, string AircraftId)
    {
        public AircraftState Aircraft => Engine.FindAircraft(AircraftId)!;

        public AiCommandRequest Request(string canonical) => new(1, From, AircraftId, canonical, Intent, StandbyWords: null);

        public PilotSpeechText? Words(string canonical) => TransmissionWords.For(Engine, Request(canonical));

        public void Give(string canonical)
        {
            CommandResult result = Engine.DispatchAiCommand(From, AircraftId, canonical);
            Assert.True(result.Success, $"{canonical}: {result.Message}");
        }
    }
}
