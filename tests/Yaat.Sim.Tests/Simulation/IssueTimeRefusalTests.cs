using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3094: a reaction-delayed command that an immediate dispatch would refuse at its dry run is refused when it is
/// issued, with the immediate refusal's result, instead of "Pilot complying in Ns" followed later by "[Deferred] could not
/// apply". KFAT 29R,
/// a B738 ten miles out at 4000 ft, real navdata. The routing cases are in <see cref="IssueTimeRoutingTests"/>.
/// </summary>
public sealed class IssueTimeRefusalTests(ITestOutputHelper output)
{
    private const string Callsign = "N3094";
    private const string FieldNotInSight = "Field not in sight — issue RFIS first";
    private const string TrafficNotInSight = "Traffic not in sight — issue RTIS first";
    private const string UnableTheVisual = "unable the visual, negative field in sight.";
    private const string UnableNegativeContact = "unable the visual, negative contact on the traffic.";
    private const string SpokenCallsign = "november three zero nine four";
    private const int Seed = 42;
    private const int FixedDelay = 5;
    private const string Complying = "Pilot complying in 5s";

    [Fact]
    public void DelayedCva_FieldNotInSight_RefusedAtIssue() => AssertRefusedAtIssue([], "CVA 29R");

    [Fact]
    public void DelayedBareCappAfterEappVis_FieldNotInSight_RefusedAtIssue() => AssertRefusedAtIssue(["EAPP VIS29R"], "CAPP");

    [Fact]
    public void DelayedRfisCappOneBlock_AfterEappVis_AcceptedAndDescends()
    {
        (SimulationEngine engine, AircraftState ac) = Build(FixedDelay, FixedDelay, fieldInSight: false, Seed);

        CommandResult result = Issue(engine, ["EAPP VIS29R"], "RFIS, CAPP");

        Assert.True(result.Success, result.Message);
        Assert.Equal(Complying, result.Message);
        Assert.True(Assert.Single(ac.DeferredDispatches).IsReactionDelay);
        Tick(engine, 120);
        Assert.True(ac.Altitude < 2000, $"altitude {ac.Altitude}");
    }

    [Fact]
    public void DelayedCva_BehindPendingDelayedRfis_DeferredThenDescends()
    {
        (SimulationEngine engine, AircraftState ac) = Build(FixedDelay, FixedDelay, fieldInSight: false, Seed);
        Assert.True(engine.SendCommand(Callsign, "RFIS").Success);
        Tick(engine, 1);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        Assert.Contains("Pilot complying in", result.Message, StringComparison.Ordinal);
        Assert.Contains(ac.DeferredDispatches, d => (d.IsReactionDelay) && (d.SourceText == "CVA 29R"));
        Tick(engine, 120);
        Assert.True(ac.Approach.HasReportedFieldInSight);
        Assert.Empty(ac.DeferredDispatches);
        Assert.True(ac.Altitude < 2000, $"altitude {ac.Altitude}");
    }

    [Fact]
    public void DelayedBareCapp_BehindPendingEappVis_FieldInSight_NotRefusedAndClearsTheCvaVisual()
    {
        (SimulationEngine engine, AircraftState ac) = Build(FixedDelay, FixedDelay, fieldInSight: true, Seed);

        Assert.True(engine.SendCommand(Callsign, "EAPP VIS29R").Success);
        CommandResult result = engine.SendCommand(Callsign, "CAPP");

        Assert.True(result.Success, result.Message);
        Assert.Equal(Complying, result.Message);
        Tick(engine, 120);

        (SimulationEngine cva, AircraftState cvaAc) = Build(FixedDelay, FixedDelay, fieldInSight: true, Seed);
        Assert.True(cva.SendCommand(Callsign, "EAPP VIS29R").Success);
        Tick(cva, FixedDelay + 1);
        Assert.True(cva.SendCommand(Callsign, "CVA 29R").Success);
        Tick(cva, 120);

        Assert.Equal("VIS29R", cvaAc.Phases?.ActiveApproach?.ApproachId);
        Assert.Equal(cvaAc.Phases?.ActiveApproach?.ApproachId, ac.Phases?.ActiveApproach?.ApproachId);
        Assert.True(ac.Altitude < 2000, $"altitude {ac.Altitude}");
    }

    [Fact]
    public void DelayedCvaFollow_BehindPendingFollowf_NotRefusedAtIssue()
    {
        (SimulationEngine engine, AircraftState ac) = Build(FixedDelay, FixedDelay, fieldInSight: false, Seed);
        Assert.True(engine.SendCommand(Callsign, "FOLLOWF N456").Success);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R FOLLOW N456");

        Assert.True(result.Success, result.Message);
        Assert.Equal(Complying, result.Message);
        Tick(engine, FixedDelay);
        Assert.True(ac.Approach.HasReportedTrafficInSight);
        Assert.Equal("N456", ac.Approach.FollowingCallsign);
        Assert.Equal("VIS29R", ac.Phases?.ActiveApproach?.ApproachId);
    }

    /// <summary>A new destination still pending defers the CVA behind it rather than judging it at issue.</summary>
    [Fact]
    public void DelayedCva_BehindPendingDelayedApt_NotRefusedAtIssue()
    {
        (SimulationEngine engine, AircraftState ac) = Build(FixedDelay, FixedDelay, fieldInSight: false, Seed);
        Assert.True(engine.SendCommand(Callsign, "APT FAT").Success);
        Assert.Contains(ac.DeferredDispatches, d => (d.IsReactionDelay) && (d.SourceText == "APT FAT"));
        Tick(engine, 1);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        Assert.Contains("Pilot complying in", result.Message, StringComparison.Ordinal);
        Assert.Contains(ac.DeferredDispatches, d => (d.IsReactionDelay) && (d.SourceText == "CVA 29R"));
    }

    /// <summary>A forced visual clearance still pending defers the CAPP behind it rather than judging it at issue.</summary>
    [Fact]
    public void DelayedBareCapp_BehindPendingDelayedCvaf_NotRefusedAtIssue()
    {
        (SimulationEngine engine, AircraftState ac) = Build(FixedDelay, FixedDelay, fieldInSight: false, Seed);
        Assert.True(engine.SendCommand(Callsign, "CVAF 29R").Success);
        Assert.Contains(ac.DeferredDispatches, d => (d.IsReactionDelay) && (d.SourceText == "CVAF 29R"));
        Tick(engine, 1);

        CommandResult result = engine.SendCommand(Callsign, "CAPP");

        Assert.True(result.Success, result.Message);
        Assert.Contains("Pilot complying in", result.Message, StringComparison.Ordinal);
        Assert.Contains(ac.DeferredDispatches, d => (d.IsReactionDelay) && (d.SourceText == "CAPP"));
    }

    /// <summary>
    /// The IFR pattern entry grants the field in sight when it fires, so the CAPP deferred behind it passes its fire-time
    /// check. The pilot's own contact maintenance ends the visual later at this geometry (the field is not really visible),
    /// so the test pins the issue-time verdict and the fire-time pass, not the clearance's survival.
    /// </summary>
    [Fact]
    public void DelayedBareCapp_BehindPendingPatternEntry_NotRefusedAtIssue()
    {
        (SimulationEngine engine, AircraftState ac) = Build(FixedDelay, FixedDelay, fieldInSight: false, Seed);
        CommandResult entryResult = engine.SendCommand(Callsign, "ERD 29R");
        Assert.True(entryResult.Success, entryResult.Message);

        CommandResult result = engine.SendCommand(Callsign, "CAPP");

        Assert.True(result.Success, result.Message);
        Assert.Equal(Complying, result.Message);
        List<string> warnings = [];
        engine.TerminalEntryEmitted += entry =>
        {
            if (entry.Kind == "Warning")
            {
                warnings.Add(entry.Message);
            }
        };
        Tick(engine, FixedDelay);
        Assert.Empty(ac.DeferredDispatches);
        Assert.DoesNotContain(warnings, w => w.StartsWith("[Deferred] could not apply", StringComparison.Ordinal));
    }

    [Fact]
    public void DelayedCva_BehindPendingDelayedHeading_RefusedAtIssue()
    {
        (SimulationEngine engine, AircraftState ac) = Build(FixedDelay, FixedDelay, fieldInSight: false, Seed);
        Assert.True(engine.SendCommand(Callsign, "FH 290").Success);
        Tick(engine, 1);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.False(result.Success);
        Assert.Equal(FieldNotInSight, result.Message);
        DeferredDispatch heading = Assert.Single(ac.DeferredDispatches);
        Assert.Equal("FH 290", heading.SourceText);
    }

    [Fact]
    public void DelayedCva_BehindPendingDelayedAltitude_RefusedAtIssue()
    {
        (SimulationEngine engine, AircraftState ac) = Build(FixedDelay, FixedDelay, fieldInSight: false, Seed);
        Assert.True(engine.SendCommand(Callsign, "DM 3000").Success);
        Tick(engine, 1);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.False(result.Success);
        Assert.Equal(FieldNotInSight, result.Message);
        Assert.Equal("DM 3000", Assert.Single(ac.DeferredDispatches).SourceText);
    }

    [Fact]
    public void DelayedCva_FieldInSight_AcceptedDeferredDescends()
    {
        (SimulationEngine engine, AircraftState ac) = Build(FixedDelay, FixedDelay, fieldInSight: true, Seed);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        Assert.Equal(Complying, result.Message);
        Assert.True(Assert.Single(ac.DeferredDispatches).IsReactionDelay);
        Tick(engine, 120);
        Assert.True(ac.Altitude < 2000, $"altitude {ac.Altitude}");
    }

    [Fact]
    public void NoDelay_Cva_FieldNotInSight_RefusedImmediately()
    {
        (SimulationEngine engine, AircraftState ac) = Build(minDelay: 0, maxDelay: 0, fieldInSight: false, Seed);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.False(result.Success);
        Assert.Equal(FieldNotInSight, result.Message);
        Assert.Empty(ac.DeferredDispatches);
    }

    [Fact]
    public void Solo_DelayedRefusal_QueuesOnlyTheUnable_AsTheImmediateRefusalDoes()
    {
        (SimulationEngine delayed, AircraftState delayedAc) = BuildSolo(FixedDelay, fieldInSight: false);
        (SimulationEngine immediate, AircraftState immediateAc) = BuildSolo(0, fieldInSight: false);

        CommandResult delayedResult = delayed.SendCommand(Callsign, "CVA 29R");
        CommandResult immediateResult = immediate.SendCommand(Callsign, "CVA 29R");

        Assert.False(delayedResult.Success);
        Assert.False(immediateResult.Success);
        Assert.Empty(delayedAc.DeferredDispatches);
        PilotTransmission unable = Assert.Single(delayedAc.PendingPilotTransmissions);
        PilotTransmission immediateUnable = Assert.Single(immediateAc.PendingPilotTransmissions);
        Assert.Equal(PilotTransmissionKind.Readback, unable.Kind);
        Assert.Equal(UnableTheVisual, unable.Text);
        Assert.Equal(immediateUnable.Text, unable.Text);
        Assert.Equal(immediateUnable.SpeechText, unable.SpeechText);
    }

    [Fact]
    public void Solo_DelayedAcceptedCva_QueuesItsReadbackAtIssue()
    {
        (SimulationEngine engine, AircraftState ac) = BuildSolo(FixedDelay, fieldInSight: true);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.True(result.Success, result.Message);
        Assert.True(Assert.Single(ac.DeferredDispatches).IsReactionDelay);
        Assert.Contains(ac.PendingPilotTransmissions, t => t.Kind == PilotTransmissionKind.Readback);
    }

    /// <summary>
    /// The field refusal's solo "unable" opens with the callsign and "unable the visual", like the lost-reference advisory,
    /// with no stray comma after "unable".
    /// </summary>
    [Fact]
    public void Solo_FieldNotInSightRefusal_SpeaksTheUnableWithoutAStrayComma()
    {
        (SimulationEngine engine, AircraftState ac) = BuildSolo(FixedDelay, fieldInSight: false);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R");

        Assert.False(result.Success);
        PilotTransmission unable = Assert.Single(ac.PendingPilotTransmissions);
        Assert.Equal(UnableTheVisual, unable.Text);
        Assert.Equal($"{SpokenCallsign}, {UnableTheVisual}", unable.SpeechText);
    }

    /// <summary>
    /// A solo CVA FOLLOW refused for want of a traffic-in-sight report queues the pilot's "unable the visual, negative contact
    /// on the traffic", the same opening the field refusal uses.
    /// </summary>
    [Fact]
    public void Solo_TrafficNotInSightRefusal_SpeaksNegativeContactOnTheTraffic()
    {
        (SimulationEngine engine, AircraftState ac) = BuildSolo(FixedDelay, fieldInSight: false);

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R FOLLOW N456");

        Assert.False(result.Success);
        Assert.Equal(TrafficNotInSight, result.Message);
        PilotTransmission unable = Assert.Single(ac.PendingPilotTransmissions);
        Assert.Equal(UnableNegativeContact, unable.Text);
        Assert.Equal($"{SpokenCallsign}, {UnableNegativeContact}", unable.SpeechText);
    }

    /// <summary>
    /// A solo CVA FOLLOW whose standing traffic report names other traffic is refused at issue with the instructor's
    /// identity line, and the pilot answers "unable the visual, negative contact on the traffic" alone. The report is
    /// seeded on the aircraft, as <see cref="Build"/> seeds the field's: a solo RTIS naming a callsign is refused.
    /// </summary>
    [Fact]
    public void Solo_DelayedCvaFollow_TrafficReportedForOtherTraffic_RefusedAtIssueWithNegativeContact()
    {
        (SimulationEngine engine, AircraftState ac) = BuildSolo(FixedDelay, fieldInSight: false);
        ac.Approach.HasReportedTrafficInSight = true;
        ac.Approach.LastReportedTrafficCallsign = "N456";

        CommandResult result = engine.SendCommand(Callsign, "CVA 29R FOLLOW N789");

        Assert.False(result.Success);
        Assert.Equal("Traffic in sight was reported for N456 — issue RTIS N789 first", result.Message);
        Assert.Empty(ac.DeferredDispatches);
        PilotTransmission unable = Assert.Single(ac.PendingPilotTransmissions);
        Assert.Equal(UnableNegativeContact, unable.Text);
        Assert.Equal($"{SpokenCallsign}, {UnableNegativeContact}", unable.SpeechText);
    }

    /// <summary>A clear-in-place plan that lost its clearance fails loudly at the bypass apply instead of applying as transparent.</summary>
    [Fact]
    public void ApplyBypassRoute_ClearInPlacePlanWithoutClearance_Throws()
    {
        (_, AircraftState ac) = Build(minDelay: 0, maxDelay: 0, fieldInSight: false, Seed);
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("CAPP");
        Assert.True(parsed.IsSuccess, parsed.Reason);
        DispatchContext ctx = TestDispatch.Context(Random.Shared, validateDctFixes: false);
        var plan = new CommandDispatcher.DispatchRoutePlan(CommandDispatcher.DispatchRoute.ClearInPlace, parsed.Value!, ctx);

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() => CommandDispatcher.ApplyBypassRoute(plan, ac));

        Assert.Equal($"{Callsign}: dispatch route ClearInPlace reached the bypass apply without its payload", thrown.Message);
    }

    /// <summary>
    /// A field advisory (<c>RFIS 12 60</c>) still pending when the CVA is issued defers the CVA behind it; sixty miles out the
    /// pilot does not acquire the field, so the CVA fails when it fires. The pilot read the clearance back at issue and says
    /// nothing when it fails: the fire-time failure queues no "unable", only the instructor's warning. This pins the current
    /// backstop alone; a fire-time unable is a separate item.
    /// </summary>
    [Fact]
    public void Solo_PendingFieldAdvisoryNotDelivered_DeferredCvaFailsAtFire_BackstopOnly()
    {
        (SimulationEngine engine, AircraftState ac) = BuildSolo(FixedDelay, fieldInSight: false, distanceNm: 60);
        List<TerminalEntry> lines = [];
        engine.TerminalEntryEmitted += entry =>
        {
            if (entry.Callsign == Callsign)
            {
                output.WriteLine($"terminal {entry.Kind}: {entry.Message}");
                lines.Add(entry);
            }
        };
        Assert.True(engine.SendCommand(Callsign, "RFIS 12 60").Success);
        Tick(engine, 1);

        CommandResult cva = engine.SendCommand(Callsign, "CVA 29R");
        Tick(engine, 15);

        Assert.True(cva.Success, cva.Message);
        Assert.False(ac.Approach.HasReportedFieldInSight);
        Assert.Empty(ac.DeferredDispatches);
        Assert.Contains(lines, l => (l.Kind == "SayPilot") && (l.Message == "cleared visual approach runway 29R"));
        Assert.Contains(lines, l => (l.Kind == "Warning") && (l.Message == $"[Deferred] could not apply: {FieldNotInSight}"));
        Assert.DoesNotContain(
            lines,
            l => l.Kind.StartsWith("Say", StringComparison.Ordinal) && l.Message.Contains("unable", StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public void SameSeed_RunTwice_IdenticalSnapshots() => Assert.Equal(RunSequence(seed: 3094), RunSequence(seed: 3094));

    [Fact]
    public void Issued_RefusalIsRecordedWithItsDelay_AndReplaysAsTheSameRefusal()
    {
        (SimulationEngine engine, _) = Build(minDelay: 2, maxDelay: 10, fieldInSight: false, seed: 3094);

        ActionOutcome issued = engine.Actions.Issue(new ActionInput(Callsign, "CVA 29R", "conn-1", "XX", Baked: null));

        Assert.False(issued.Result.Success);
        Assert.Equal(FieldNotInSight, issued.Result.Message);
        Assert.NotNull(issued.ToRecord);
        Assert.NotNull(issued.ToRecord.ReactionDelaySeconds);
        Assert.False(issued.ToRecord.Accepted);

        (SimulationEngine fresh, AircraftState freshAc) = Build(minDelay: 2, maxDelay: 10, fieldInSight: false, seed: 1);
        ActionOutcome replayed = fresh.Actions.Apply(issued.ToRecord);

        Assert.False(replayed.Result.Success);
        Assert.Equal(issued.Result.Message, replayed.Result.Message);
        Assert.Equal(issued.Result.RejectedCommandType, replayed.Result.RejectedCommandType);
        Assert.Empty(freshAc.DeferredDispatches);
    }

    private static string RunSequence(int seed)
    {
        (SimulationEngine engine, AircraftState ac) = Build(minDelay: 2, maxDelay: 10, fieldInSight: false, seed);
        Assert.False(engine.SendCommand(Callsign, "CVA 29R").Success);
        Tick(engine, 3);
        engine.SendCommand(Callsign, "RFIS");
        Tick(engine, 1);
        engine.SendCommand(Callsign, "CVA 29R");
        Tick(engine, 90);
        return JsonSerializer.Serialize(ac.ToSnapshot());
    }

    /// <summary>
    /// Issues <paramref name="command"/> delayed and to a no-delay twin after the same <paramref name="lead"/> commands, and
    /// asserts the delayed one is refused exactly as the twin is, with nothing deferred and nothing read back.
    /// </summary>
    private static void AssertRefusedAtIssue(string[] lead, string command)
    {
        (SimulationEngine engine, AircraftState ac) = Build(FixedDelay, FixedDelay, fieldInSight: false, Seed);
        (SimulationEngine twin, _) = Build(minDelay: 0, maxDelay: 0, fieldInSight: false, Seed);

        CommandResult result = Issue(engine, lead, command);
        CommandResult immediate = Issue(twin, lead, command);

        Assert.False(immediate.Success);
        Assert.Equal(FieldNotInSight, immediate.Message);
        Assert.Equal(immediate.Success, result.Success);
        Assert.Equal(immediate.Message, result.Message);
        Assert.Equal(immediate.RejectedCommandType, result.RejectedCommandType);
        Assert.Empty(ac.DeferredDispatches);
        Assert.DoesNotContain(ac.PendingPilotTransmissions, t => t.Kind == PilotTransmissionKind.Readback);
        Tick(engine, 60);
        Assert.InRange(ac.Altitude, 3990, 4010);
    }

    /// <summary>Sends each lead command and lets its delay run out, then sends <paramref name="command"/>.</summary>
    private static CommandResult Issue(SimulationEngine engine, string[] lead, string command)
    {
        foreach (string leading in lead)
        {
            Assert.True(engine.SendCommand(Callsign, leading).Success);
            Tick(engine, FixedDelay + 1);
        }

        return engine.SendCommand(Callsign, command);
    }

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            engine.TickOneSecond();
        }
    }

    private static (SimulationEngine Engine, AircraftState Aircraft) BuildSolo(int delay, bool fieldInSight, double distanceNm = 10)
    {
        (SimulationEngine engine, AircraftState ac) = Build(delay, delay, fieldInSight, Seed, distanceNm);
        engine.Scenario!.SoloTrainingMode = true;
        engine.Scenario.StudentPositionType = "TWR";
        Assert.True(engine.Scenario.PilotContacts.AnyAnswering);
        return (engine, ac);
    }

    private static (SimulationEngine Engine, AircraftState Aircraft) Build(
        int minDelay,
        int maxDelay,
        bool fieldInSight,
        int seed,
        double distanceNm = 10
    )
    {
        TestVnasData.EnsureInitialized();
        SimulationEngine engine = new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "3094",
                ScenarioName = "3094",
                RngSeed = seed,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "FAT",
                CommandRunDelayMinSeconds = minDelay,
                CommandRunDelayMaxSeconds = maxDelay,
            },
        };
        engine.World.ReactionDelayRng = new SerializableRandom(seed);
        RunwayInfo rwy = NavigationDatabase.Instance.GetRunway("FAT", "29R") ?? throw new InvalidOperationException("KFAT 29R missing");
        (double Lat, double Lon) pos = GeoMath.ProjectPoint(
            rwy.ThresholdLatitude,
            rwy.ThresholdLongitude,
            rwy.TrueHeading.ToReciprocal(),
            distanceNm
        );
        AircraftState ac = new()
        {
            Callsign = Callsign,
            AircraftType = "B738",
            TrueHeading = rwy.TrueHeading,
            Altitude = 4000,
            IndicatedAirspeed = 210,
            Position = new LatLon(pos.Lat, pos.Lon),
            FlightPlan = new AircraftFlightPlan { Destination = "FAT", FlightRules = "IFR" },
        };
        ac.Approach.HasReportedFieldInSight = fieldInSight;
        engine.World.AddAircraft(ac);
        return (engine, ac);
    }
}
