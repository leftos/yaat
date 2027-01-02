using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Training;
using static Yaat.Sim.Tests.Phases.TrafficSidePassE2ETests;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// What a solo student hears when the pilot cannot take a <c>KEEP</c>: "negative contact" without that traffic in sight, and the
/// reason in words that never hold the traffic's callsign, which the instructor's text keeps.
/// </summary>
public class KeepOffWingSoloTests
{
    private static (SimulationEngine Engine, AircraftState Own) Solo()
    {
        (SimulationEngine engine, AircraftState own) = ConvergingOnRoute(true, null);
        engine.Scenario!.SoloTrainingMode = true;
        return (engine, own);
    }

    private static (int Score, int Findings) ScoreAfter(SimulationEngine engine, int seconds)
    {
        for (int s = 0; s < seconds; s++)
        {
            engine.TickOneSecond();
        }

        SoloTrainingReportData report = engine.SoloTrainingEvaluator.BuildReport(
            soloTrainingMode: true,
            engine.Scenario!.ElapsedSeconds,
            new ApproachReportData([], [], 100, "N/A"),
            AircraftDebriefContext.Empty
        );
        return (report.Score, report.Timeline.Count);
    }

    [Theory]
    [InlineData(null, "KEEP L")]
    [InlineData(null, "KEEP L " + Traffic)]
    [InlineData("N9", "KEEP L " + Traffic)]
    public void WithoutThatTrafficInSight_AnswersNegativeContact_AndStaysOnCourse(string? reported, string text)
    {
        (SimulationEngine engine, AircraftState own) = Solo();
        if (reported is not null)
        {
            own.Approach.ReportTrafficInSight(reported);
        }

        (TrueHeading?, string) before = (own.Targets.TargetTrueHeading, string.Join(' ', own.Targets.NavigationRoute.Select(t => t.Name)));

        CommandResult result = engine.SendCommand(Own, text);

        Assert.False(result.Success);
        PilotTransmission said = Assert.Single(own.PendingPilotTransmissions);
        Assert.Equal("negative contact.", said.Text);
        Assert.EndsWith(", negative contact.", said.SpeechText, StringComparison.Ordinal);
        Assert.False(IsPassing(own));
        Assert.Equal(before, (own.Targets.TargetTrueHeading, string.Join(' ', own.Targets.NavigationRoute.Select(t => t.Name))));
        Assert.Equal(ScoreAfter(Solo().Engine, 10), ScoreAfter(engine, 10));
    }

    /// <summary>Reported in sight, then hidden: by visibility under the gap, or by a layer between the two.</summary>
    [Theory]
    [InlineData(true, "1SM BR", 3500, "Unable, negative contact")]
    [InlineData(true, "10SM OVC040", 6500, "Unable, negative contact")]
    [InlineData(false, "1SM BR", 3500, "Traffic not in sight — issue RTIS first")]
    public void ReportedButNoLongerSeen_IsRefused_AndStaysOnCourse(bool solo, string sky, int trafficAltitudeFt, string refusal)
    {
        (SimulationEngine engine, AircraftState own) = Solo();
        engine.Scenario!.SoloTrainingMode = solo;
        own.Approach.ReportTrafficInSight(Traffic);
        engine.FindAircraft(Traffic)!.Altitude = trafficAltitudeFt;
        engine.World.Weather = new() { Metars = [$"KOAK 121853Z 00000KT {sky} 20/12 A2992"] };
        string route = string.Join(' ', own.Targets.NavigationRoute.Select(t => t.Name));

        CommandResult result = engine.SendCommand(Own, "KEEP L");

        Assert.Equal((false, refusal), (result.Success, result.Message));
        Assert.False(IsPassing(own));
        Assert.Equal(route, string.Join(' ', own.Targets.NavigationRoute.Select(t => t.Name)));
        Assert.True(own.Approach.HasReportedInSight(Traffic));
    }

    private sealed record Pair(AircraftState Own, AircraftState Traffic)
    {
        /// <summary>Puts the traffic off the nose, and on a track, both taken from the aircraft's own track, right positive.</summary>
        public void Place(double bearing, double nm, double track)
        {
            Traffic.Position = GeoMath.ProjectPoint(Own.Position, Own.TrueTrack + bearing, nm);
            Traffic.TrueHeading = Own.TrueTrack + track;
            Traffic.TrueTrack = Own.TrueTrack + track;
        }
    }

    private static readonly Dictionary<string, Action<Pair>> SetUps = new()
    {
        ["following"] = p => PutIn(p.Own, new VfrFollowPhase(Traffic, patternReturn: null)),
        ["on the ground"] = p => p.Traffic.IsOnGround = true,
        ["super"] = p => p.Traffic.AircraftType = "A388",
        ["head-on"] = p => p.Place(0.0, 1.0, 180.0),
        ["passing ahead"] = p => p.Place(45.0, 1.2, -90.0),
        ["too close"] = p => p.Place(45.0, 0.5, -90.0),
        ["other side"] = p => p.Place(90.0, 5.0, 90.0),
    };

    [Theory]
    [InlineData("following", "KEEP L", "following the traffic")]
    [InlineData("on the ground", "KEEP L", "the traffic is on the ground")]
    [InlineData("super", "KEEP L", "behind a super")]
    [InlineData("head-on", "KEEP L", "head-on with the traffic")]
    [InlineData("passing ahead", "KEEP R", "ahead of the traffic")]
    [InlineData("too close", "KEEP L", "the traffic is too close")]
    [InlineData("other side", "KEEP L", "the traffic stays off the right wing")]
    public void ARefusal_IsSpokenWithoutTheTrafficsCallsign(string why, string text, string spoken)
    {
        (SimulationEngine engine, AircraftState own) = Solo();
        own.Approach.ReportTrafficInSight(Traffic);
        SetUps[why](new Pair(own, engine.FindAircraft(Traffic)!));

        CommandResult result = engine.SendCommand(Own, text);

        Assert.False(result.Success);
        Assert.Contains(Traffic, result.Message, StringComparison.Ordinal);
        PilotTransmission said = Assert.Single(own.PendingPilotTransmissions);
        Assert.DoesNotContain(Traffic, said.Text + said.SpeechText, StringComparison.Ordinal);
        Assert.Contains(spoken, said.Text, StringComparison.Ordinal);
        Assert.Contains(spoken, said.SpeechText, StringComparison.Ordinal);
    }
}
