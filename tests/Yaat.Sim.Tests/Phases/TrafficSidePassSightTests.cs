using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using static Yaat.Sim.Tests.Helpers.FollowTestHelpers;
using static Yaat.Sim.Tests.Phases.TrafficSidePassE2ETests;

namespace Yaat.Sim.Tests.Phases;

/// <summary>
/// What the pilot says as a pass ends, and what he does when he loses the traffic during it: in S2-OAK-4, where N80ZU on a
/// southbound VFR transition passes behind FDX3807 on final, and for the spoken lines on the converging pair of
/// <see cref="TrafficSidePassE2ETests"/> in solo training.
/// </summary>
public class TrafficSidePassSightTests
{
    private const string Transition = "N80ZU";
    private const string Arrival = "FDX3807";

    /// <summary>Less than a mile of visibility: nothing further off stays in sight.</summary>
    private static readonly WeatherProfile Fog = new() { Metars = ["KOAK 121853Z 00000KT 1SM BR 20/12 A2992"] };

    private static void Send(SimulationEngine engine, string callsign, string text)
    {
        CommandResult result = engine.SendCommand(callsign, text);
        Assert.True(result.Success, $"{text}: {result.Message}");
    }

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int s = 0; s < seconds; s++)
        {
            engine.TickOneSecond();
        }
    }

    /// <summary>S2-OAK-4 with the transition half a minute into its pass, then the visibility gone and the pass over.</summary>
    private static (SimulationEngine Engine, AircraftState Own, List<string> Warnings) LostInTheScenario()
    {
        TestVnasData.EnsureInitialized();
        string path = Path.Combine(TickRecorder.FindRepoRoot(), "docs", "atctrainer-scenario-examples", "01HG3N8Q5PPR7QXZK33ZPC4D5M.json");
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(File.ReadAllText(path), rngSeed: 42, sessionStartUtc: MagneticDeclination.EvaluationDateUtc);
        for (int s = 0; (s < 1420) && !(Apart(engine) <= 4.5); s++)
        {
            engine.TickOneSecond();
        }

        AircraftState own = engine.FindAircraft(Transition)!;
        Send(engine, Transition, $"RTISF {Arrival}");
        Send(engine, Transition, $"KEEP R {Arrival}");
        Tick(engine, 30);
        Assert.True(IsPassing(own));

        List<string> warnings = [];
        engine.WarningEmitted += (callsign, warning) =>
        {
            if (callsign == Transition)
            {
                warnings.Add(warning);
            }
        };
        engine.World.Weather = Fog;
        engine.TickOneSecond();
        return (engine, own, warnings);
    }

    private static double? Apart(SimulationEngine engine) =>
        (engine.FindAircraft(Transition) is { IsOnGround: false } own) && (engine.FindAircraft(Arrival) is { IsOnGround: false } arrival)
            ? GeoMath.DistanceNm(own.Position, arrival.Position)
            : null;

    [Fact]
    public void SightLostDuringThePass_SaysSo_AndHoldsTheHeading()
    {
        (SimulationEngine engine, AircraftState own, List<string> warnings) = LostInTheScenario();

        Assert.False(IsPassing(own), "still keeps off traffic it cannot see");
        Assert.Equal($"lost sight of {Arrival}.", Assert.Single(warnings));
        Assert.False(own.Approach.HasReportedInSight(Arrival));
        TrueHeading heading = own.TrueHeading;

        Tick(engine, 120);

        Assert.InRange(own.TrueHeading.AbsAngleTo(heading), 0.0, 1.0);
        Assert.Empty(own.Targets.NavigationRoute);
        Assert.Null(own.Targets.AssignedMagneticHeading);
        Assert.Single(warnings);
    }

    [Fact]
    public void DctAfterLostSight_FliesThere()
    {
        (SimulationEngine engine, AircraftState own, _) = LostInTheScenario();
        Assert.False(IsPassing(own), "still keeps off traffic it cannot see");

        Send(engine, Transition, "DCT KPAO");
        Tick(engine, 90);

        NavigationTarget next = Assert.Single(own.Targets.NavigationRoute);
        Assert.Equal("KPAO", next.Name);
        Assert.InRange(GeoMath.AbsBearingDifference(own.TrueTrack.Degrees, GeoMath.BearingTo(own.Position, next.Position)), 0.0, 2.0);
    }

    /// <summary>What he was to do after the pass would turn him: only its altitude still holds.</summary>
    [Fact]
    public void SightLost_DropsTheLateralCommandsQueuedBehindThePass()
    {
        (SimulationEngine engine, AircraftState own) = ConvergingOnRoute(true, null);
        own.Approach.ReportTrafficInSight(Traffic);
        Send(engine, Own, "KEEP L; DCT COLLI, CM 045");
        TickSeconds(engine, 20);
        Assert.True(IsPassing(own));
        engine.World.Weather = Fog;

        TickSeconds(engine, 20);

        Assert.False(IsPassing(own), "still keeps off traffic it cannot see");
        Assert.Empty(own.Targets.NavigationRoute);
        Assert.Equal(4500.0, own.Targets.AssignedAltitude);
        Assert.Contains($"{Own} queue cleared by lost sight of {Traffic} (lost: DCT COLLI)", own.PendingWarnings);
    }

    /// <summary>The heading a DEPART turns to at its fix waits in the queue with no command context: it goes whole.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SightLost_DropsTheHeadingADepartQueued(bool restored)
    {
        (SimulationEngine engine, AircraftState own) = ConvergingOnRoute(true, null);
        own.Approach.ReportTrafficInSight(Traffic);
        Send(engine, Own, "DEPART FESIK 270, KEEP L");
        Tick(engine, 20);
        Assert.True(IsPassing(own));
        if (restored)
        {
            string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
            engine = Engine(null);
            engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
            own = engine.FindAircraft(Own)!;
        }

        List<string> warnings = [];
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        engine.World.Weather = Fog;
        Tick(engine, 20);

        Assert.False(IsPassing(own), "still keeps off traffic it cannot see");
        Assert.DoesNotContain(own.Queue.Blocks, b => !b.IsApplied);
        Assert.Contains(warnings.Concat(own.PendingWarnings), w => w.Contains("queue cleared by lost sight of", StringComparison.Ordinal));
    }

    /// <summary>A crossing puts its fix on the route, so it would turn him as a direct does.</summary>
    [Fact]
    public void SightLost_DropsACrossingQueuedBehindThePass()
    {
        (SimulationEngine engine, AircraftState own) = ConvergingOnRoute(true, null);
        own.Approach.ReportTrafficInSight(Traffic);
        Send(engine, Own, "KEEP L; CFIX COLLI 035");
        Tick(engine, 20);
        Assert.True(IsPassing(own));
        List<string> warnings = [];
        engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        engine.World.Weather = Fog;

        Tick(engine, 20);

        Assert.False(IsPassing(own), "still keeps off traffic it cannot see");
        Assert.Empty(own.Targets.NavigationRoute);
        Assert.Contains(warnings.Concat(own.PendingWarnings), w => w.Contains("(lost: CFIX COLLI", StringComparison.Ordinal));
    }

    [Fact]
    public void ASecondKeepAfterLostSight_GoesBackToTheHeldHeading()
    {
        (SimulationEngine engine, AircraftState own, _) = LostInTheScenario();
        TrueHeading held = own.TrueHeading;
        engine.World.Weather = null;
        Send(engine, Transition, $"RTISF {Arrival}");
        Send(engine, Transition, $"KEEP R {Arrival}");
        Tick(engine, 10);
        Assert.True(IsPassing(own));

        engine.World.RemoveAircraft(Arrival);
        Tick(engine, 60);

        Assert.False(IsPassing(own));
        Assert.Empty(own.Targets.NavigationRoute);
        Assert.InRange(own.TrueHeading.AbsAngleTo(held), 0.0, 1.0);
    }

    /// <summary>The converging pair in solo training, the traffic in sight and a pass to the left under way.</summary>
    private static (SimulationEngine Engine, AircraftState Own) SoloPass(string? headingFirst)
    {
        (SimulationEngine engine, AircraftState own) = ConvergingOnRoute(true, null);
        engine.Scenario!.SoloTrainingMode = true;
        own.Approach.ReportTrafficInSight(Traffic);
        if (headingFirst is not null)
        {
            Send(engine, Own, headingFirst);
        }

        Send(engine, Own, "KEEP L");
        TickSeconds(engine, 20);
        Assert.True(IsPassing(own));
        own.PendingPilotTransmissions.Clear();
        return (engine, own);
    }

    private static void AssertSaid(AircraftState own, string line)
    {
        PilotTransmission said = Assert.Single(own.PendingPilotTransmissions);
        Assert.Equal(line, said.Text);
        Assert.EndsWith($", {line}", said.SpeechText, StringComparison.Ordinal);
        Assert.DoesNotContain(Traffic, said.SpeechText, StringComparison.Ordinal);
    }

    /// <summary>The heading the pass took the aircraft off is not flown again: it could lead back to the traffic.</summary>
    [Fact]
    public void SightLost_OnAnAssignedHeading_IsSpoken_AndTheAssignedHeadingIsGivenUp()
    {
        (SimulationEngine engine, AircraftState own) = SoloPass("FH 040");
        TrueHeading heading = own.TrueHeading;
        engine.World.Weather = Fog;

        TickSeconds(engine, 20);

        Assert.False(IsPassing(own), "still keeps off traffic it cannot see");
        AssertSaid(own, "lost sight of the traffic.");
        Assert.Null(own.Targets.AssignedMagneticHeading);
        Assert.Null(own.Targets.PreferredTurnDirection);
        Assert.InRange(own.TrueHeading.AbsAngleTo(heading), 0.0, 1.0);
    }

    private static readonly Dictionary<string, Action<SimulationEngine>> Ends = new()
    {
        ["passed"] = _ => { },
        ["landed"] = engine => engine.FindAircraft(Traffic)!.IsOnGround = true,
        ["deleted"] = engine => engine.World.RemoveAircraft(Traffic),
    };

    [Theory]
    [InlineData("passed", true)]
    [InlineData("landed", true)]
    [InlineData("deleted", false)]
    public void ThePassEnds_ThePilotSaysClearOfTraffic(string how, bool saysSo)
    {
        (SimulationEngine engine, AircraftState own) = SoloPass(null);
        Ends[how](engine);

        for (int s = 0; (s < 600) && IsPassing(own); s++)
        {
            TickSeconds(engine, 1);
        }

        Assert.False(IsPassing(own), "the manoeuvre never ended");
        Assert.Equal(["FESIK", "COLLI"], own.Targets.NavigationRoute.Select(t => t.Name));
        if (saysSo)
        {
            AssertSaid(own, "clear of traffic.");
        }
        else
        {
            Assert.Empty(own.PendingPilotTransmissions);
        }
    }

    [Fact]
    public void ThePassEnds_TheInstructorReadsWhichTraffic()
    {
        (SimulationEngine engine, AircraftState own) = SoloPass(null);
        engine.Scenario!.SoloTrainingMode = false;
        engine.FindAircraft(Traffic)!.IsOnGround = true;

        TickSeconds(engine, 1);

        Assert.Equal($"clear of {Traffic}.", Assert.Single(own.PendingWarnings));
    }

    [Theory]
    [InlineData("FH 180")]
    [InlineData("KEEP L")]
    public void AnInstructionEndsThePass_ThePilotDoesNotSayClear(string text)
    {
        (SimulationEngine engine, AircraftState own) = SoloPass(null);
        Phase? first = own.Phases?.CurrentPhase;

        Send(engine, Own, text);
        TickSeconds(engine, 5);

        Assert.NotSame(first, own.Phases?.CurrentPhase);
        Assert.DoesNotContain(own.PendingPilotTransmissions, t => t.Text.Contains("clear of", StringComparison.Ordinal));
    }
}
