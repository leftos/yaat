using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-3114: the same visual clearance again (the same VIS runway, the same FOLLOW target or none, not CVAF and not an
/// airport-level CVA) is a pure no-op with the readback a first CVA gives: the phases, the queued blocks, the speeds, the follow
/// and the landing clearance stay, and nothing warns "cancelled by". A FOLLOW change, CVAF, an airport-level re-issue, a
/// different approach, a voided visual and a first clearance take the full handler as before. KFAT 29R, real navdata.
/// </summary>
public sealed class Yaat3114SameVisualReissueTests
{
    private const string CancelledBy = "cancelled by";
    private const string QueueClearedBy = "queue cleared by";
    private const int FixedDelay = 5;

    public Yaat3114SameVisualReissueTests() => TestVnasData.EnsureInitialized();

    /// <summary>Row 1: CVA 29R again on the straight-in visual keeps everything the first one built, the speed and the queue too.</summary>
    [Fact]
    public void SameCva_OnAStraightInVisual_IsANoOp()
    {
        var rig = Rig.StraightIn();
        CommandResult first = rig.Send("CVA 29R");
        rig.Send("SPD 170; ATFN 3 SPD 150");
        State before = rig.Snap();
        Assert.NotNull(before.AssignedSpeed);
        Assert.Contains(rig.Ac.Queue.Blocks, b => !b.IsApplied);

        CommandResult again = rig.Send("CVA 29R");

        Assert.Equal("Cleared visual approach runway 29R", again.Message);
        AssertSameReadback(first, again);
        rig.AssertNoOp(before);
    }

    /// <summary>Row 2: adding, removing or changing the traffic to follow is a new clearance, rebuilt with the warning.</summary>
    [Theory]
    [InlineData(null, "N2")]
    [InlineData("N2", null)]
    [InlineData("N2", "N3")]
    public void CvaWithADifferentFollow_Rebuilds(string? firstFollow, string? secondFollow)
    {
        var rig = Rig.StraightIn();
        rig.SendVisual(firstFollow);
        State before = rig.Snap();

        rig.SendVisual(secondFollow);

        rig.AssertRebuilt(before);
        Assert.Equal(secondFollow, rig.Ac.Approach.FollowingCallsign);
    }

    /// <summary>Row 3: a CVA that built a pattern entry (a join over 90 degrees) keeps that pattern when cleared again.</summary>
    [Fact]
    public void SameCva_AfterAPatternEntry_KeepsThePattern()
    {
        var rig = Rig.PatternJoin();
        CommandResult first = rig.Send("CVA 29R");
        Assert.Contains(rig.Ac.Phases!.Phases, p => p is DownwindPhase);
        State before = rig.Snap();

        CommandResult again = rig.Send("CVA 29R");

        AssertSameReadback(first, again);
        rig.AssertNoOp(before);
    }

    /// <summary>Row 4: CVA after EAPP VIS29R alone is the first clearance, built normally.</summary>
    [Fact]
    public void CvaAfterAnExpectedVisual_IsTheFirstClearance()
    {
        var rig = Rig.StraightIn();
        rig.Send("EAPP VIS29R");
        Assert.Null(rig.Ac.Phases?.ActiveApproach);

        CommandResult result = rig.Send("CVA 29R");

        Assert.Equal("VIS29R", rig.Ac.Phases?.ActiveApproach?.ApproachId);
        Assert.Equal(CanonicalCommandType.ClearedVisualApproach, result.PilotReadback?.Command);
        rig.AssertNoCancelledWarning();
    }

    /// <summary>Row 5: a go-around voids the visual, so CVA 29R after it is a fresh clearance, built normally.</summary>
    [Fact]
    public void CvaAfterAGoAround_Rebuilds()
    {
        var rig = Rig.StraightIn();
        rig.Send("CVA 29R");
        rig.Send("GA");
        Assert.Null(rig.Ac.Phases?.ActiveApproach);
        rig.Ac.Approach.HasReportedFieldInSight = true;
        State before = rig.Snap();

        rig.Send("CVA 29R");

        Assert.NotSame(before.List, rig.Ac.Phases);
        Assert.Equal("VIS29R", rig.Ac.Phases?.ActiveApproach?.ApproachId);
        Assert.IsNotType<GoAroundPhase>(rig.Ac.Phases?.CurrentPhase);
    }

    /// <summary>Row 6: a bare CAPP with the visual expected, again while on that visual, is the same clearance as CVA 29R.</summary>
    [Fact]
    public void SameBareCapp_WithTheVisualExpected_IsANoOp()
    {
        var rig = Rig.StraightIn();
        rig.Send("EAPP VIS29R");
        CommandResult first = rig.Send("CAPP");
        Assert.Equal(CanonicalCommandType.ClearedApproach, first.PilotReadback?.Command);
        State before = rig.Snap();

        CommandResult again = rig.Send("CAPP");

        AssertSameReadback(first, again);
        rig.AssertNoOp(before);
    }

    /// <summary>Row 7: an instrument approach for a visual, or a visual for an instrument approach, replaces it with the warning.</summary>
    [Theory]
    [InlineData("CAPP I29R", "CVA 29R")]
    [InlineData("CVA 29R", "CAPP I29R")]
    public void ADifferentApproach_Rebuilds(string firstClearance, string secondClearance)
    {
        var rig = Rig.StraightIn();
        rig.Send(firstClearance);
        State before = rig.Snap();

        rig.Send(secondClearance);

        rig.AssertRebuilt(before);
    }

    /// <summary>Row 8: the same instrument CAPP is still cleared in place.</summary>
    [Fact]
    public void SameInstrumentCapp_IsStillClearedInPlace()
    {
        var rig = Rig.StraightIn();
        rig.Send("CAPP I29R");
        State before = rig.Snap();

        rig.Send("CAPP I29R");

        Assert.Same(before.Current, rig.Ac.Phases?.CurrentPhase);
        rig.AssertNoCancelledWarning();
    }

    /// <summary>Row 9: CVAF again is the RPO's override, rebuilt as before.</summary>
    [Fact]
    public void Cvaf_Rebuilds()
    {
        var rig = Rig.StraightIn();
        rig.Send("CVA 29R");
        State before = rig.Snap();

        rig.Send("CVAF 29R");

        rig.AssertRebuilt(before);
    }

    /// <summary>Row 10: a reaction-delayed re-issue is accepted at issue and judged when it fires: still the same, a no-op.</summary>
    [Fact]
    public void DelayedSameCva_IsJudgedWhenItFires()
    {
        var rig = Rig.StraightIn();
        rig.Send("CVA 29R");
        rig.EnableDelay();
        State before = rig.Snap();

        CommandResult issued = rig.Send("CVA 29R");
        Assert.Equal($"Pilot complying in {FixedDelay}s", issued.Message);
        Assert.Contains(rig.Ac.DeferredDispatches, d => d.IsReactionDelay);
        rig.Tick(FixedDelay + 1);

        Assert.DoesNotContain(rig.Ac.DeferredDispatches, d => d.IsReactionDelay);
        Assert.Same(before.List, rig.Ac.Phases);
        Assert.Same(before.Current, rig.Ac.Phases?.CurrentPhase);
        rig.AssertNoCancelledWarning();
    }

    /// <summary>Row 12: an airport-level CVA is not the runway clearance again, even to the same runway; rebuilt as before.</summary>
    [Fact]
    public void AirportLevelCva_Rebuilds()
    {
        var rig = Rig.StraightIn();
        rig.Send("CVA 29R");
        State before = rig.Snap();

        rig.Send("CVA FAT");

        rig.AssertRebuilt(before);
    }

    /// <summary>Row 13: CVA 29R again after CLAND keeps the landing clearance with the rest.</summary>
    [Fact]
    public void SameCva_AfterTheLandingClearance_KeepsIt()
    {
        var rig = Rig.StraightIn();
        CommandResult first = rig.Send("CVA 29R");
        rig.Send("CLAND");
        State before = rig.Snap();
        Assert.Equal(ClearanceType.ClearedToLand, before.Landing);

        CommandResult again = rig.Send("CVA 29R");

        AssertSameReadback(first, again);
        rig.AssertNoOp(before);
    }

    /// <summary>On the landing's stabilized approach or flare the phase refuses CVA, as it did before.</summary>
    [Fact]
    public void SameCva_InTheStabilizedApproach_IsRefusedByTheLanding()
    {
        var rig = Rig.StraightIn();
        rig.Send("CVA 29R");
        rig.Send("CLAND");
        rig.TickUntil(a => (a.Phases?.CurrentPhase is LandingPhase) && !a.IsOnGround, 900);

        CommandResult again = rig.SendRaw("CVA 29R");

        Assert.False(again.Success);
        Assert.Equal("aircraft is committed to landing on stabilized approach / flare; only GA, EL/ER/EXIT, or DEL apply", again.Message);
    }

    /// <summary>On the rollout the landing refuses CVA, as it did before.</summary>
    [Fact]
    public void SameCva_OnTheRollout_IsRefusedByTheLanding()
    {
        var rig = Rig.StraightIn();
        rig.Send("CVA 29R");
        rig.Send("CLAND");
        rig.TickUntil(a => (a.Phases?.CurrentPhase is LandingPhase) && a.IsOnGround, 900);

        CommandResult again = rig.SendRaw("CVA 29R");

        Assert.False(again.Success);
        Assert.Equal("aircraft is rolling out after touchdown; only EL/ER/EXIT, runway HS, CROSS, TAXI or DEL apply", again.Message);
    }

    /// <summary>Exiting the runway the exit refuses CVA, as it did before.</summary>
    [Fact]
    public void SameCva_OnTheRunwayExit_IsRefusedByTheExit()
    {
        var rig = Rig.StraightIn();
        rig.Send("CVA 29R");
        rig.Send("CLAND");
        rig.TickUntil(a => a.Phases?.CurrentPhase is RunwayExitPhase, 1200);

        CommandResult again = rig.SendRaw("CVA 29R");

        Assert.False(again.Success);
        Assert.Equal("aircraft is rolling out / exiting the runway; only EL/ER/EXIT, runway HS, CROSS or a new TAXI apply", again.Message);
    }

    /// <summary>The pattern side flown, named again, is the same clearance: CVA 29R RIGHT on right traffic changes nothing.</summary>
    [Fact]
    public void SameCva_NamingTheSideFlown_IsANoOp()
    {
        var rig = Rig.PatternJoin();
        CommandResult first = rig.Send("CVA 29R RIGHT");
        Assert.Contains(rig.Ac.Phases!.Phases, p => p is DownwindPhase { Waypoints.Direction: PatternDirection.Right });
        State before = rig.Snap();

        CommandResult again = rig.Send("CVA 29R RIGHT");

        AssertSameReadback(first, again);
        rig.AssertNoOp(before);
    }

    /// <summary>The other pattern side is a new clearance: CVA 29R LEFT against right traffic rebuilds with the warning.</summary>
    [Fact]
    public void CvaNamingTheOtherSide_Rebuilds()
    {
        var rig = Rig.PatternJoin();
        rig.Send("CVA 29R RIGHT");
        State before = rig.Snap();

        rig.Send("CVA 29R LEFT");

        rig.AssertRebuilt(before);
    }

    /// <summary>The airport named in its ICAO form is the same airport: CVA 29R KFAT after CVA 29R changes nothing.</summary>
    [Fact]
    public void SameCva_NamingTheAirport_IsANoOp()
    {
        var rig = Rig.StraightIn();
        CommandResult first = rig.Send("CVA 29R");
        State before = rig.Snap();

        CommandResult again = rig.Send("CVA 29R KFAT");

        AssertSameReadback(first, again);
        rig.AssertNoOp(before);
    }

    /// <summary>CAPPF with the visual expected is forced, so not the same clearance: rebuilt with the warning.</summary>
    [Fact]
    public void Cappf_WithTheVisualExpected_Rebuilds()
    {
        var rig = Rig.StraightIn();
        rig.Send("EAPP VIS29R");
        rig.Send("CAPP");
        State before = rig.Snap();

        rig.Send("CAPPF");

        rig.AssertRebuilt(before);
    }

    /// <summary>A WAIT pending before the re-issue is still pending after it.</summary>
    [Fact]
    public void SameCva_KeepsAPendingWait()
    {
        var rig = Rig.StraightIn();
        rig.Send("CVA 29R");
        rig.Send("WAIT 60 SPD 160");
        State before = rig.Snap();
        Assert.Contains(rig.Ac.DeferredDispatches, d => !d.IsReactionDelay);

        rig.Send("CVA 29R");

        rig.AssertNoOp(before);
    }

    /// <summary>
    /// The same CVA under a pilot reaction delay keeps a pending WAIT too: the issue supersedes nothing, and the deferral
    /// reaches the same no-op when it fires.
    /// </summary>
    [Fact]
    public void SameCva_UnderAReactionDelay_KeepsAPendingWait()
    {
        var rig = Rig.StraightIn();
        rig.Send("CVA 29R");
        rig.Send("WAIT 60 SPD 160");
        DeferredDispatch wait = Assert.Single(rig.Ac.DeferredDispatches, d => !d.IsReactionDelay);
        rig.EnableDelay();

        CommandResult issued = rig.Send("CVA 29R");
        Assert.Equal($"Pilot complying in {FixedDelay}s", issued.Message);
        Assert.Contains(rig.Ac.DeferredDispatches, d => ReferenceEquals(d, wait));
        rig.Tick(FixedDelay + 1);

        Assert.DoesNotContain(rig.Ac.DeferredDispatches, d => d.IsReactionDelay);
        Assert.Contains(rig.Ac.DeferredDispatches, d => ReferenceEquals(d, wait));
        rig.AssertNoCancelledWarning();
    }

    /// <summary>
    /// The same CVA under a reaction delay while an earlier command is still inside its own keeps a pending WAIT when that
    /// command leaves the approach alone, as it does without the delay: the squawk changes nothing the visual reads.
    /// </summary>
    [Fact]
    public void SameCva_UnderAReactionDelay_BehindAnEarlierDeferral_KeepsThePendingWait()
    {
        var rig = Rig.StraightIn();
        rig.Send("CVA 29R");
        rig.Send("WAIT 60 SPD 160");
        DeferredDispatch wait = Assert.Single(rig.Ac.DeferredDispatches, d => !d.IsReactionDelay);
        rig.EnableDelay();
        rig.Send("SQ 4321");
        Assert.Contains(rig.Ac.DeferredDispatches, d => d.IsReactionDelay);
        Assert.Contains(rig.Ac.DeferredDispatches, d => ReferenceEquals(d, wait));

        rig.Send("CVA 29R");

        Assert.Contains(rig.Ac.DeferredDispatches, d => ReferenceEquals(d, wait));
        rig.AssertNoCancelledWarning();
    }

    /// <summary>
    /// When the earlier command does change the approach (CVA 29L), the CVA 29R after it is a new clearance, not a repeat: with
    /// both inside their delays the pending WAIT and the warnings end as they do without one.
    /// </summary>
    [Fact]
    public void CvaBack_BehindADelayedCvaToAnotherRunway_EndsAsUndelayed()
    {
        (List<string?> waits, List<string> warnings, string? approach) undelayed = VisualAwayAndBack(delayed: false);
        (List<string?> waits, List<string> warnings, string? approach) delayed = VisualAwayAndBack(delayed: true);

        Assert.Empty(undelayed.waits);
        Assert.Contains(undelayed.warnings, w => w.Contains(QueueClearedBy, StringComparison.Ordinal));
        Assert.Equal("VIS29R", undelayed.approach);
        Assert.Equal(undelayed.waits, delayed.waits);
        Assert.Equal(undelayed.warnings, delayed.warnings);
        Assert.Equal(undelayed.approach, delayed.approach);
    }

    /// <summary>
    /// On CVA 29R with a WAIT pending, sends CVA 29L and, a second later, CVA 29R again; returns the WAITs left, the distinct
    /// warnings (sorted, since a delay moves some of them) and the approach flown once both have applied.
    /// </summary>
    private static (List<string?> Waits, List<string> Warnings, string? Approach) VisualAwayAndBack(bool delayed)
    {
        var rig = Rig.StraightIn();
        rig.Send("CVA 29R");
        rig.Send("WAIT 60 SPD 160");
        if (delayed)
        {
            rig.EnableDelay();
        }

        rig.Send("CVA 29L");
        rig.Tick(1);
        rig.Send("CVA 29R");
        rig.Tick(FixedDelay + 1);
        Assert.DoesNotContain(rig.Ac.DeferredDispatches, d => d.IsReactionDelay);
        return (
            [.. rig.Ac.DeferredDispatches.Select(d => d.SourceText)],
            [.. rig.Warnings.Distinct().Order(StringComparer.Ordinal)],
            rig.Ac.Phases?.ActiveApproach?.ApproachId
        );
    }

    /// <summary>A visual to a different runway under a reaction delay is a new clearance: it cancels the pending WAIT at issue.</summary>
    [Fact]
    public void DifferentCva_UnderAReactionDelay_CancelsThePendingWait()
    {
        var rig = Rig.StraightIn();
        rig.Send("CVA 29R");
        rig.Send("WAIT 60 SPD 160");
        DeferredDispatch wait = Assert.Single(rig.Ac.DeferredDispatches, d => !d.IsReactionDelay);
        rig.EnableDelay();

        rig.Send("CVA 29L");

        Assert.DoesNotContain(rig.Ac.DeferredDispatches, d => ReferenceEquals(d, wait));
        rig.AssertWarned(QueueClearedBy);
    }

    private static void AssertSameReadback(CommandResult first, CommandResult again)
    {
        Assert.Equal(first.Message, again.Message);
        Assert.NotNull(first.PilotReadback);
        Assert.NotNull(again.PilotReadback);
        Assert.Equal(first.PilotReadback.Command, again.PilotReadback.Command);
        Assert.Equal(first.PilotReadback.Speech, again.PilotReadback.Speech);
    }

    /// <summary>What a re-issue may change: the phase list and its phases, the queue, the speed, the follow and the landing clearance.</summary>
    private sealed record State(
        PhaseList? List,
        Phase? Current,
        Phase[] Phases,
        object[] Queue,
        object[] Deferred,
        object? AssignedSpeed,
        string? Following,
        ClearanceType? Landing,
        string? ApproachId
    );

    private sealed class Rig
    {
        private const string Callsign = "N3114";
        private readonly List<string> _warnings = [];

        private Rig(SimulationEngine engine, AircraftState ac)
        {
            Engine = engine;
            Ac = ac;
            engine.WarningEmitted += (cs, warning) =>
            {
                if (cs == Callsign)
                {
                    _warnings.Add(warning);
                }
            };
        }

        public SimulationEngine Engine { get; }

        public AircraftState Ac { get; }

        /// <summary>Every warning seen so far; one left pending by a send is seen again when the engine raises it.</summary>
        public IReadOnlyList<string> Warnings => _warnings;

        /// <summary>Ten miles out on the KFAT 29R final course, heading for the runway: a straight-in visual.</summary>
        public static Rig StraightIn()
        {
            RunwayInfo rwy = Runway29R();
            return Build(rwy.TrueHeading.ToReciprocal(), 10, rwy.TrueHeading);
        }

        /// <summary>Five miles abeam KFAT 29R heading the opposite way: a join over 90 degrees, so a visual pattern entry.</summary>
        public static Rig PatternJoin()
        {
            RunwayInfo rwy = Runway29R();
            return Build(new TrueHeading((rwy.TrueHeading.Degrees + 90.0) % 360.0), 5, rwy.TrueHeading.ToReciprocal());
        }

        public CommandResult Send(string command)
        {
            CommandResult result = SendRaw(command);
            Assert.True(result.Success, $"{command}: {result.Message}");
            return result;
        }

        /// <summary>Sends <paramref name="command"/>, keeping the warnings it leaves pending, whether or not it is accepted.</summary>
        public CommandResult SendRaw(string command)
        {
            int pendingBefore = Ac.PendingWarnings.Count;
            CommandResult result = Engine.SendCommand(Callsign, command);
            _warnings.AddRange(Ac.PendingWarnings.Skip(Math.Min(pendingBefore, Ac.PendingWarnings.Count)));
            return result;
        }

        /// <summary>Ticks until <paramref name="until"/> holds, failing after <paramref name="maxSeconds"/>.</summary>
        public void TickUntil(Func<AircraftState, bool> until, int maxSeconds)
        {
            for (int second = 0; !until(Ac); second++)
            {
                Assert.True(second < maxSeconds, $"not reached in {maxSeconds}s; phase {Ac.Phases?.CurrentPhase?.Name}");
                Engine.TickOneSecond();
            }
        }

        /// <summary>CVA 29R, following <paramref name="follow"/> when given, with that traffic reported in sight.</summary>
        public CommandResult SendVisual(string? follow)
        {
            if (follow is null)
            {
                return Send("CVA 29R");
            }

            Ac.Approach.HasReportedTrafficInSight = true;
            Ac.Approach.LastReportedTrafficCallsign = follow;
            return Send($"CVA 29R FOLLOW {follow}");
        }

        public State Snap() =>
            new(
                Ac.Phases,
                Ac.Phases?.CurrentPhase,
                [.. Ac.Phases?.Phases ?? []],
                [.. Ac.Queue.Blocks],
                [.. Ac.DeferredDispatches],
                Ac.Targets.AssignedSpeed,
                Ac.Approach.FollowingCallsign,
                Ac.Phases?.LandingClearance,
                Ac.Phases?.ActiveApproach?.ApproachId
            );

        /// <summary>Nothing changed: the same phase list and phase instances, queue, speed, follow and landing clearance, no warning.</summary>
        public void AssertNoOp(State before)
        {
            Assert.Same(before.List, Ac.Phases);
            AssertSameInstances(before.Phases, [.. Ac.Phases?.Phases ?? []]);
            AssertSameInstances(before.Queue, [.. Ac.Queue.Blocks]);
            AssertSameInstances(before.Deferred, [.. Ac.DeferredDispatches]);
            Assert.Equal(before.AssignedSpeed, Ac.Targets.AssignedSpeed);
            Assert.Equal(before.Following, Ac.Approach.FollowingCallsign);
            Assert.Equal(before.Landing, Ac.Phases?.LandingClearance);
            Assert.Equal(before.ApproachId, Ac.Phases?.ActiveApproach?.ApproachId);
            AssertNoCancelledWarning();
        }

        /// <summary>The full handler ran: a new current phase, and the old chain's "cancelled by" warning.</summary>
        public void AssertRebuilt(State before)
        {
            Assert.NotSame(before.Current, Ac.Phases?.CurrentPhase);
            Assert.Contains(_warnings, w => w.Contains(CancelledBy, StringComparison.Ordinal));
        }

        /// <summary>No "cancelled by" warning: neither raised by the engine nor still pending on the aircraft.</summary>
        public void AssertNoCancelledWarning() =>
            Assert.DoesNotContain(_warnings.Concat(Ac.PendingWarnings), w => w.Contains(CancelledBy, StringComparison.Ordinal));

        /// <summary>A warning containing <paramref name="fragment"/> was raised by the engine or is still pending on the aircraft.</summary>
        public void AssertWarned(string fragment) =>
            Assert.Contains(_warnings.Concat(Ac.PendingWarnings), w => w.Contains(fragment, StringComparison.Ordinal));

        public void EnableDelay()
        {
            Engine.Scenario!.CommandRunDelayMinSeconds = FixedDelay;
            Engine.Scenario.CommandRunDelayMaxSeconds = FixedDelay;
            Engine.World.ReactionDelayRng = new SerializableRandom(42);
        }

        public void Tick(int seconds)
        {
            for (int i = 0; i < seconds; i++)
            {
                Engine.TickOneSecond();
            }
        }

        private static void AssertSameInstances(object[] before, object[] after)
        {
            Assert.Equal(before.Length, after.Length);
            for (int i = 0; i < before.Length; i++)
            {
                Assert.Same(before[i], after[i]);
            }
        }

        private static RunwayInfo Runway29R() =>
            NavigationDatabase.Instance.GetRunway("FAT", "29R") ?? throw new InvalidOperationException("KFAT 29R missing");

        private static Rig Build(TrueHeading bearingFromThreshold, double distanceNm, TrueHeading heading)
        {
            SimulationEngine engine = new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
            {
                Scenario = new SimScenarioState
                {
                    ScenarioId = "3114",
                    ScenarioName = "3114",
                    RngSeed = 42,
                    OriginalScenarioJson = "{}",
                    PrimaryAirportId = "FAT",
                },
            };
            RunwayInfo rwy = Runway29R();
            (double Lat, double Lon) pos = GeoMath.ProjectPoint(rwy.ThresholdLatitude, rwy.ThresholdLongitude, bearingFromThreshold, distanceNm);
            AircraftState ac = new()
            {
                Callsign = Callsign,
                AircraftType = "B738",
                TrueHeading = heading,
                Altitude = 4000,
                IndicatedAirspeed = 210,
                Position = new LatLon(pos.Lat, pos.Lon),
                FlightPlan = new AircraftFlightPlan { Destination = "FAT", FlightRules = "IFR" },
            };
            ac.Approach.HasReportedFieldInSight = true;
            engine.World.AddAircraft(ac);
            return new Rig(engine, ac);
        }
    }
}
