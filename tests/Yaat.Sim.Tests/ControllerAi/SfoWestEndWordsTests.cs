using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.SfoWestEndStage;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// What Ground says of the holds on a taxi that runs San Francisco's west end: the first one the aircraft must stop at, in the taxi, and the
/// next one with the release. The pilot reads the same hold back.
/// </summary>
public class SfoWestEndWordsTests
{
    private const string Callsign = "UAL1";
    private const string Across1L = "TAXI C Z B M 1R HS Z";

    private static readonly ActiveRunways InUse = ActiveRunways.Empty.With(
        "SFO",
        [.. new[] { "28L", "28R", "1L", "1R" }.Select(end => new ActiveRunway(end, ActiveRunwayUse.Both))]
    );

    private readonly ITestOutputHelper _output;

    public SfoWestEndWordsTests(ITestOutputHelper output)
    {
        TestVnasData.EnsureInitialized();
        _output = output;
    }

    /// <summary>North side to 1R with 1L to cross beyond the west end: the taxi stops at Z, the release at 1L.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void ADepartureAcross1L_HearsOfTheWestEndFirst_AndOf1LWithTheRelease(int reactionSeconds)
    {
        SfoGround ground = Sfo(AutoCrossRunwayMode.Off);
        AircraftState jet = SfoGroundHarness.SpawnParked(ground, Callsign, "B738", "41-12");
        PilotSpeechText told = Words(ground, Across1L);
        Assert.EndsWith(", hold short of Z", told.Terminal);
        Assert.EndsWith(", hold short of zulu", told.Tts);
        Assert.DoesNotContain("1L", told.Terminal);

        StandAtTheHold(ground);
        PilotSpeechText release = Words(ground, "RES");
        Assert.EndsWith(", continue taxiing, hold short of runway 1L", release.Terminal);
        Assert.EndsWith(", continue taxiing, hold short of runway one left", release.Tts);

        PilotSpeechText readBack = ReadBackOfTheRelease(ground, jet, reactionSeconds);
        Assert.Contains(", hold short of", readBack.Terminal);
        Assert.Contains("1L", readBack.Terminal);
        Assert.Contains("hold short of runway one left", readBack.Tts);
    }

    /// <summary>A crossing cleared with the taxi lies beyond the west end, and is said with the release that leads to it.</summary>
    [Fact]
    public void ACrossingClearedBeyondTheWestEnd_IsSaidWithTheRelease()
    {
        SfoGround ground = Sfo(AutoCrossRunwayMode.All);
        AircraftState jet = SfoGroundHarness.SpawnParked(ground, Callsign, "B738", "41-12");

        PilotSpeechText told = Words(ground, Across1L);
        Assert.EndsWith(", hold short of Z", told.Terminal);
        Assert.DoesNotContain("cross", told.Terminal);

        StandAtTheHold(ground);
        Assert.Contains("continue taxiing, cross runway 1L", Words(ground, "RES").Terminal);
        Assert.Contains("cross runway one left", ReadBackOfTheRelease(ground, jet, 0).Tts);
    }

    /// <summary>A hold short of a spot ends the way a release leads: no runway beyond it is named.</summary>
    [Fact]
    public void ASpotHoldBeyondTheWestEnd_IsWhereTheReleaseLeads()
    {
        SfoGround ground = Sfo(AutoCrossRunwayMode.Off);
        AircraftState jet = SfoGroundHarness.SpawnParked(ground, Callsign, "B738", "41-12");
        StandAtTheHold(ground, Across1L + " $17", true);

        PilotSpeechText release = Words(ground, "RES");

        Assert.EndsWith(", continue taxiing", release.Terminal);
        Assert.EndsWith(", continue taxiing", release.Tts);
        Assert.Contains("spot 17", ReadBackOfTheRelease(ground, jet, 0).Terminal, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>An arrival from the south has the one hold, and no runway ahead of its release.</summary>
    [Fact]
    public void AnArrivalFromTheSouth_HearsOfTheWestEndAlone()
    {
        (SimulationEngine engine, AircraftState jet, AiPositionConfig position) = LandedAtE(The28sDepart);
        var ground = new SfoGround(engine, jet.Ground.Layout!);

        PilotSpeechText told = Words(ground, position, jet, "TAXI B Z C @41-12 HS Z2");
        Assert.EndsWith(", hold short of Z2", told.Terminal);
        Assert.DoesNotContain("runway", told.Terminal);

        Assert.True(engine.SendCommand(jet.Callsign, "TAXI B Z C @41-12 HS Z2").Success);
        AiTestFixture.TickUntil(engine, jet.Callsign, aircraft => aircraft.Phases?.CurrentPhase is HoldingShortPhase, 900);
        Assert.EndsWith(", continue taxiing", Words(ground, position, jet, "RES").Terminal);
    }

    /// <summary>A runway the aircraft must stop at comes before the west end: the taxi names the runway alone.</summary>
    [Fact]
    public void ATaxiWithARunwayFirst_NamesTheRunwayAlone()
    {
        SfoGround ground = Sfo(AutoCrossRunwayMode.Off);
        AircraftState jet = SfoGroundHarness.SpawnParked(ground, Callsign, "B738", "F21");
        var taxi = (TaxiCommand)CommandParser.ParseCompound("TAXI B Z C @41-12 HS Z2").Value!.Blocks[0].Commands[0];
        TaxiRoute route = GroundCommandHandler.ResolveTaxiRoute(
            jet,
            taxi,
            ground.Layout,
            TaxiInstruction.DispatchOf(ground.Engine.Scenario!, ground.Engine.World)
        )!;
        int hold = GroundCommandHandler.BarSegment(route, Assert.Single(route.HoldShortPoints));
        route.HoldShortPoints.Add(
            new HoldShortPoint
            {
                NodeId = route.Segments[hold - 1].ToNodeId,
                Reason = HoldShortReason.RunwayCrossing,
                TargetName = "28L/10R",
            }
        );

        PilotSpeechText? told = ControllerSpeech.Say(taxi, Context(ground, jet, route));

        Assert.EndsWith("via B, Z, C, hold short of runway 28L", told?.Terminal);
        Assert.EndsWith(", hold short of runway two eight left", told?.Tts);
    }

    private SfoGround Sfo(AutoCrossRunwayMode crossings)
    {
        SfoGround ground = SfoGroundHarness.Build(_output, crossings)!.Value;
        ground.Engine.Scenario!.ControllerAi = Configured(The28sDepart);
        ground.Engine.Scenario.ActiveRunways = InUse;
        return ground;
    }

    private static AiPositionConfig Position() => TestAiPositions.SfoGround(TestArtccConfig.LoadZoa()!);

    private static ControllerSpeechContext Context(SfoGround ground, AircraftState jet, TaxiRoute route) =>
        new()
        {
            Aircraft = jet,
            RadioName = "San Francisco Ground",
            FirstTransmission = false,
            ShortenRegistration = false,
            TaxiCondition = null,
            TaxiRoute = new ControllerTaxiRoute(route, [], new PhraseologyVerbalizer.RunwayEndChooser(jet, ground.Layout, InUse)),
            CrossingTaxiway = null,
            CrossingClearedRunways = [],
            CrossingHoldShortRunway = null,
            AfterTheRelease = new RunwaysOnTheWay([], null),
            ContactTarget = null,
            PushAtYourDiscretion = false,
            StandbyReason = null,
        };

    private static PilotSpeechText Words(SfoGround ground, string canonical) =>
        Words(ground, Position(), ground.Engine.FindAircraft(Callsign)!, canonical);

    private static PilotSpeechText Words(SfoGround ground, AiPositionConfig position, AircraftState jet, string canonical) =>
        TransmissionWords.For(ground.Engine, new AiCommandRequest(1, position, jet.Callsign, canonical, new AiIntent("test", "test"), null))
        ?? throw new InvalidOperationException($"no words for {canonical}");

    private static void StandAtTheHold(SfoGround ground) => StandAtTheHold(ground, Across1L, false);

    private static void StandAtTheHold(SfoGround ground, string taxi, bool byAPerson)
    {
        CommandResult told = byAPerson ? ground.Engine.SendCommand(Callsign, taxi) : ground.Engine.DispatchAiCommand(Position(), Callsign, taxi);
        Assert.True(told.Success, told.Message);
        AiTestFixture.TickUntil(ground.Engine, Callsign, aircraft => aircraft.Phases?.CurrentPhase is HoldingShortPhase, 900);
    }

    /// <summary>What the pilot reads back of Ground's release, as soon as it is given, whether or not the pilot acts on it at once.</summary>
    private static PilotSpeechText ReadBackOfTheRelease(SfoGround ground, AircraftState jet, int reactionSeconds)
    {
        ground.Engine.Scenario!.CommandRunDelayMinSeconds = reactionSeconds;
        ground.Engine.Scenario.CommandRunDelayMaxSeconds = reactionSeconds;
        CommandResult released = ground.Engine.DispatchAiCommand(Position(), Callsign, "RES");
        Assert.True(released.Success, released.Message);
        CompoundCommand release = CommandParser.ParseCompound("RES").Value!;
        return PilotResponder.BuildReadbackAsApplied(release, released, jet, PilotSpeechContext.Canonical, InUse)
            ?? throw new InvalidOperationException("no readback");
    }
}
