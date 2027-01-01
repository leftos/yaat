using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using static Yaat.Sim.Tests.ControllerAi.SfoWestEndStage;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// A jet held short of San Francisco's west end after the 28s have stopped departing, whose hold Ground does not know as its own: a rewind
/// has made it forget, or an instructor gave it. Ground leaves it there and says so once.
/// </summary>
public class SfoWestEndForgottenHoldTests
{
    private const string Jet = "UAL4607";
    private const string Traffic = "UAL9";
    private const string Report = "UAL4607 still holds short of Z2; the west end is free: RES releases it";
    private const double ReportedAfterSeconds = 120.0;

    public SfoWestEndForgottenHoldTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>
    /// The time the jet has stood there is its phase's own, which a rewind brings back: the report comes two minutes after it stopped, not
    /// after the rewind.
    /// </summary>
    [Fact]
    public void AfterARewind_TheHoldIsReportedOnce_AndTheEpisodeClosesWhenTheJetGoes()
    {
        (SimulationEngine engine, List<string> reports) = RewoundAfterThe28sStopped();
        engine.World.RemoveAircraft(DepartureCallsign);
        List<AiAnomalyEvent> anomalies = [];
        double standingAtRewind = Standing(engine);
        Assert.InRange(standingAtRewind, 40.0, ReportedAfterSeconds - 20.0);

        int waited = Tick(engine, anomalies, () => reports.Count > 0, 180);

        Assert.InRange(Standing(engine), ReportedAfterSeconds, ReportedAfterSeconds + 2.0);
        Assert.True(waited < ReportedAfterSeconds, $"the two minutes began again: {waited} s");
        Tick(engine, anomalies, () => false, 200);
        Assert.Equal([Report], reports);
        AiAnomalyEvent opened = Assert.Single(anomalies, anomaly => anomaly.Kind == AiAnomalyKind.ForgottenHold);
        Assert.Equal((Jet, AiAnomalyEventKind.Opened, Report), (opened.SubjectKey, opened.Event, opened.Detail));
        Assert.Equal(0, ReleasesOf(engine));

        CommandResult released = engine.SendCommand(Jet, "RES");
        Assert.True(released.Success, released.Message);
        Tick(engine, anomalies, () => false, 10);
        Assert.Equal(AiAnomalyEventKind.Closed, anomalies.Last(anomaly => anomaly.Kind == AiAnomalyKind.ForgottenHold).Event);
        Assert.Equal([Report], reports);
    }

    /// <summary>The west end is not free while the last departure is still to go, so nothing is said until it has gone.</summary>
    [Fact]
    public void WhileADepartureIsInTheWay_NothingIsReported()
    {
        (SimulationEngine engine, List<string> reports) = RewoundAfterThe28sStopped();
        AiTestFixture.Tick(engine, 150);
        Assert.True(Standing(engine) > ReportedAfterSeconds);
        Assert.Empty(reports);

        engine.World.RemoveAircraft(DepartureCallsign);
        AiTestFixture.Tick(engine, 2);

        Assert.Equal([Report], reports);
    }

    /// <summary>
    /// Nothing is said of a jet told HOLD, and the two minutes begin when the HOLD is lifted. The test lifts it alone: a RES at the bar ends
    /// the hold short with the HOLD, and the jet goes.
    /// </summary>
    [Fact]
    public void WhileAnInstructorHoldsTheJet_NothingIsReported()
    {
        (SimulationEngine engine, List<string> reports) = RewoundAfterThe28sStopped();
        engine.World.RemoveAircraft(DepartureCallsign);
        CommandResult held = engine.SendCommand(Jet, "HOLD");
        Assert.True(held.Success, held.Message);

        AiTestFixture.Tick(engine, 150);
        Assert.True(Standing(engine) > ReportedAfterSeconds);
        Assert.Empty(reports);

        engine.FindAircraft(Jet)!.Ground.Hold = null;
        AiTestFixture.Tick(engine, (int)ReportedAfterSeconds - 10);
        Assert.Empty(reports);

        AiTestFixture.Tick(engine, 20);
        Assert.Equal([Report], reports);
    }

    /// <summary>The same for a GIVEWAY, which ends by itself when the traffic has passed.</summary>
    [Fact]
    public void WhileTheJetGivesWay_NothingIsReported()
    {
        (SimulationEngine engine, List<string> reports) = RewoundAfterThe28sStopped();
        engine.World.RemoveAircraft(DepartureCallsign);
        Told(engine, "GIVEWAY UAL9");

        AiTestFixture.Tick(engine, 150);
        Assert.NotNull(engine.FindAircraft(Jet)!.Ground.Hold);
        Assert.True(Standing(engine) > ReportedAfterSeconds);
        Assert.Empty(reports);

        CommandResult moving = engine.SendCommand(Traffic, "TAXI B M 1R");
        Assert.True(moving.Success, moving.Message);
        AiTestFixture.TickUntil(engine, Jet, aircraft => aircraft.Ground.Hold is null, 600);
        Assert.NotNull(engine.FindAircraft(Traffic));
        Assert.Empty(reports);

        AiTestFixture.Tick(engine, (int)ReportedAfterSeconds - 10);
        Assert.Empty(reports);

        AiTestFixture.Tick(engine, 20);
        Assert.Equal([Report], reports);
    }

    /// <summary>A jet already reported is held and freed again at the same hold: it is not reported anew, and its episode stays open.</summary>
    [Theory]
    [InlineData("HOLD")]
    [InlineData("GIVEWAY UAL9")]
    public void AWaitAfterTheReport_BringsNoSecondOne(string told)
    {
        (SimulationEngine engine, List<string> reports, List<AiAnomalyEvent> anomalies) = Reported();
        Told(engine, told);
        Tick(engine, anomalies, () => false, 30);
        engine.FindAircraft(Jet)!.Ground.Hold = null;

        Tick(engine, anomalies, () => false, (int)ReportedAfterSeconds + 20);

        Assert.Equal([Report], reports);
        Assert.Equal([AiAnomalyEventKind.Opened], EpisodeOf(anomalies));
    }

    [Fact]
    public void TheEpisodeCloses_WhenTheReportedJetIsRemoved()
    {
        (SimulationEngine engine, _, List<AiAnomalyEvent> anomalies) = Reported();

        engine.World.RemoveAircraft(Jet);
        Tick(engine, anomalies, () => false, 2);

        Assert.Equal([AiAnomalyEventKind.Opened, AiAnomalyEventKind.Closed], EpisodeOf(anomalies));
    }

    /// <summary>Ground forgets the jet it reported in the second the jet is released, so nothing it remembers closes the episode.</summary>
    [Fact]
    public void TheEpisodeCloses_WhenTheBrainIsResetAsTheJetGoes()
    {
        (SimulationEngine engine, List<string> reports, List<AiAnomalyEvent> anomalies) = Reported();

        CommandResult released = engine.SendCommand(Jet, "RES");
        Assert.True(released.Success, released.Message);
        engine.ControllerAi!.Reset();
        Tick(engine, anomalies, () => false, 10);

        Assert.Equal([AiAnomalyEventKind.Opened, AiAnomalyEventKind.Closed], EpisodeOf(anomalies));
        Assert.Equal([Report], reports);
    }

    /// <summary>The jet standing at Z2 with the west end free, just reported.</summary>
    private static (SimulationEngine Engine, List<string> Reports, List<AiAnomalyEvent> Anomalies) Reported()
    {
        (SimulationEngine engine, List<string> reports) = RewoundAfterThe28sStopped();
        engine.World.RemoveAircraft(DepartureCallsign);
        List<AiAnomalyEvent> anomalies = [];
        Tick(engine, anomalies, () => reports.Count > 0, 180);
        Assert.Equal([Report], reports);
        Assert.Equal([AiAnomalyEventKind.Opened], EpisodeOf(anomalies));
        return (engine, reports, anomalies);
    }

    private static IEnumerable<AiAnomalyEventKind> EpisodeOf(List<AiAnomalyEvent> anomalies) =>
        anomalies.Where(anomaly => anomaly.Kind == AiAnomalyKind.ForgottenHold).Select(anomaly => anomaly.Event);

    /// <summary>An instructor's word to the jet, with parked traffic it may be told to give way to.</summary>
    private static void Told(SimulationEngine engine, string command)
    {
        SfoGroundHarness.SpawnParked(new SfoGround(engine, engine.FindAircraft(Jet)!.Ground.Layout!), Traffic, "B738", "F21");
        CommandResult told = engine.SendCommand(Jet, command);
        Assert.True(told.Success, told.Message);
    }

    /// <summary>The 28s stop departing with a departure still to go, and the room is rewound before Ground can release the jet.</summary>
    private static (SimulationEngine Engine, List<string> Reports) RewoundAfterThe28sStopped()
    {
        (SimulationEngine engine, _, _) = HeldInTheRoom(position => new ObserverBrain(position));
        engine.Scenario!.ControllerAi = Configured(The01sDepart);
        engine.ControllerAi!.RunwayInUse.Clear();
        AiTestFixture.Tick(engine, 50);
        StateSnapshotDto stopped = engine.CaptureSnapshot();
        AiTestFixture.Tick(engine, 10);
        engine.RestoreFromSnapshot(stopped);
        engine.Scenario!.ControllerAi = Configured(The01sDepart);
        engine.Scenario.AiAnomalies.Drain();

        List<string> reports = [];
        engine.WarningEmitted += (_, warning) =>
        {
            if (warning.Contains("still holds short", StringComparison.Ordinal))
            {
                reports.Add(warning);
            }
        };
        return (engine, reports);
    }

    private static double Standing(SimulationEngine engine) =>
        Assert.IsType<HoldingShortPhase>(engine.FindAircraft(Jet)?.Phases?.CurrentPhase).ElapsedSeconds;

    private static int Tick(SimulationEngine engine, List<AiAnomalyEvent> anomalies, Func<bool> done, int budgetSeconds)
    {
        int second = 0;
        for (; (second < budgetSeconds) && !done(); second++)
        {
            AiTestFixture.Tick(engine, 1);
            anomalies.AddRange(engine.Scenario!.AiAnomalies.Drain());
        }

        return second;
    }

    private static int ReleasesOf(SimulationEngine engine) =>
        engine.Scenario!.ActionLog.OfType<RecordedCommand>().Count(action => action.Command.StartsWith("RES", StringComparison.Ordinal));
}
