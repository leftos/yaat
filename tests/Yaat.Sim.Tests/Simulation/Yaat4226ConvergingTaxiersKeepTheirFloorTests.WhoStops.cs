using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Which aircraft of a pair a mutual stop holds when the plain pick does not settle it: a holder that already touches the goer, a
/// lead turned back on its own FOLLOWG follower, and a hold carried through a snapshot.
/// </summary>
public partial class Yaat4226ConvergingTaxiersKeepTheirFloorTests
{
    /// <summary>The clearance (ft) the resting pair is staged at: under the 0.5 ft contact floor.</summary>
    private const double RestingGapFt = 0.3;

    /// <summary>How far (ft) from the edge's end node the held one stands, its tail just short of it.</summary>
    private const double HolderFromEndFt = 25.0;

    /// <summary>How far (ft) to the side of the end node the goer starts, before it is slid up to the held one.</summary>
    private const double GoerAsideFt = 60.0;

    /// <summary>How long (s) the resting pair is watched coming apart.</summary>
    private const int ComingApartSeconds = 12;

    /// <summary>
    /// Two C172s at rest <see cref="RestingGapFt"/> apart: the one the order releases has its nose at the held one's tailplane and
    /// its route through it, the held one's route leads straight away along the edge. The held one goes, the other holds, and
    /// the gap between them only grows.
    /// </summary>
    [Fact]
    public void SameEdgeHeadOn_AtRestAndTouching_TheHeldOneWhoseWayLeadsAwayGoes()
    {
        if (BuildStraightEdge() is not { } edge)
        {
            return;
        }

        AircraftState goer = PlaceOnEdge(edge, ("AAA1", edge.LengthFt, GoerAsideFt), towardTo: true);
        AircraftState held = PlaceOnEdge(edge, ("BBB2", edge.LengthFt - HolderFromEndFt, 0.0), towardTo: false);
        SlideUpTo(goer, held, RestingGapFt);
        Assert.True(ReferenceEquals(SameEdgeRoles(goer, held).Holder, held), "staging: the order does not hold BBB2");
        foreach (AircraftState taxier in new[] { goer, held })
        {
            taxier.IndicatedAirspeed = 0.0;
            taxier.Phases!.CurrentPhase!.Status = PhaseStatus.Pending;
            taxier.Phases.Start(CommandDispatcher.BuildMinimalContext(taxier, ActiveRunways.Empty, edge.Layout));
            edge.Ground.Engine.World.AddAircraft(taxier);
        }

        LatLon goerAt = goer.Position;
        double gapFt = GroundOutline.ClearanceBetween(goer, false, held);
        List<string> closer = [];
        RunSeconds(
            edge.Ground.Engine,
            (1, ComingApartSeconds),
            (second, sub) =>
            {
                double nowFt = GroundOutline.ClearanceBetween(goer, false, held);
                if ((nowFt < (gapFt - 0.001)) && (FeetBetween(goerAt, goer.Position) < 0.1))
                {
                    closer.Add(FormattableString.Invariant($"t={second}.{sub}: {gapFt:F3} to {nowFt:F3} ft"));
                }

                gapFt = nowFt;
            }
        );

        output.WriteLine($"gap after {ComingApartSeconds} s: {gapFt:F1} ft, goer moved {FeetBetween(goerAt, goer.Position):F1} ft");
        Assert.True(closer.Count == 0, $"the gap shrank: {string.Join("; ", closer)}");
        Assert.True(gapFt > 20.0, $"the pair did not come apart: {gapFt:F2} ft after {ComingApartSeconds} s");
    }

    /// <summary>
    /// Slides <paramref name="mover"/> along its nose until its outline is <paramref name="gapFt"/> from
    /// <paramref name="other"/>'s.
    /// </summary>
    private static void SlideUpTo(AircraftState mover, AircraftState other, double gapFt)
    {
        double leftFt = GroundOutline.ClearanceBetween(mover, false, other) - gapFt;
        for (int step = 0; (step < 200) && (leftFt > 0.001); step++)
        {
            mover.Position = GeoMath.ProjectPoint(mover.Position, mover.TrueHeading, leftFt / GeoMath.FeetPerNm);
            leftFt = GroundOutline.ClearanceBetween(mover, false, other) - gapFt;
        }

        Assert.True(Math.Abs(leftFt) < 0.05, $"staging: {mover.Callsign} slid to {leftFt + gapFt:F2} ft of {other.Callsign}, not {gapFt:F2} ft");
    }

    /// <summary>A merge whose winner's way runs into the yielder: the junction's two taxiways, the two starts and their exits.</summary>
    private sealed record MergeStage(
        string Type,
        (string A, string B) Junction,
        (ArmSpot From, ArmSpot To) Winner,
        (ArmSpot From, ArmSpot To) Yielder
    );

    private static readonly Dictionary<string, MergeStage> MergeStages = new(StringComparer.Ordinal)
    {
        ["C172"] = new(
            "C172",
            ("A", "T7"),
            Winner: (new ArmSpot("A", 298.0, 40.0), new ArmSpot("T7", 208.0, ExitOutFt)),
            Yielder: (new ArmSpot("T7", 208.0, 55.0), new ArmSpot("A", 118.0, ExitOutFt))
        ),
        ["B738"] = new(
            "B738",
            ("A", "M1"),
            Winner: (new ArmSpot("A", 13.0, 120.0), new ArmSpot("M1", 267.0, ExitOutFt)),
            Yielder: (new ArmSpot("M1", 89.0, 70.0), new ArmSpot("M1", 267.0, ExitOutFt))
        ),
    };

    /// <summary>How long (s) a merge is run.</summary>
    private const int MergeSeconds = 60;

    /// <summary>How far (ft) the yielder must have got by then, past the junction.</summary>
    private const double MergeDrivenFt = 200.0;

    /// <summary>
    /// Two C172s merging at an SFO junction, under 100 ft apart: the one the convergence picks to go has the yielder in its way, and
    /// the yielder's own way is clear. The roles swap: the pick is held, the yielder is not limited, drives through and past, and no
    /// outlines touch. It passes with feet to spare; the B738s of
    /// <see cref="StageMergeStandoff"/> would pass with inches.
    /// </summary>
    [Theory]
    [InlineData("C172", 0.0, 100.0)]
    public void Merge_WinnersWayTouchesTheYielder_TheYielderDrivesOnAndThePairComesApart(string stageOf, double nearerFt, double furtherFt)
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        MergeStage stage = MergeStages[stageOf];
        GroundNode junction = Assert.IsType<GroundNode>(ground.Layout.FindIntersectionNode(stage.Junction.A, stage.Junction.B));
        AircraftState winner = SpawnMerging(ground, junction, ("AAA1", stage.Type), stage.Winner);
        AircraftState yielder = SpawnMerging(ground, junction, ("BBB2", stage.Type), stage.Yielder);
        double apartFt = FeetBetween(winner.Position, yielder.Position);
        output.WriteLine($"node {junction.Id}: {apartFt:F0} ft apart, outlines {GroundOutline.ClearanceBetween(winner, false, yielder):F1} ft");
        Assert.InRange(apartFt, nearerFt, furtherFt);

        List<string> first = OnePass(ground.Layout, winner, yielder);
        Assert.Contains(first, line => SwapOf(line) is ("AAA1", "BBB2"));
        Assert.True(winner.Ground.SpeedLimit is 0.0, $"the pick is not held: limit {Kts(winner.Ground.SpeedLimit)}");
        Assert.True(yielder.Ground.SpeedLimit is null, $"the yielder is limited: {Kts(yielder.Ground.SpeedLimit)}");
        Assert.Equal("BBB2", winner.Ground.AutoYieldTarget);
        Assert.Null(yielder.Ground.AutoYieldTarget);

        LatLon yielderAt = yielder.Position;
        var held = new List<string>();
        GroundConflictDetector.DebugSink = line =>
        {
            if (MutualStopHold(line) is { } hold)
            {
                held.Add(hold.Held);
            }
        };
        double leastFt = double.MaxValue;
        try
        {
            RunSeconds(
                ground.Engine,
                (1, MergeSeconds),
                (_, _) => leastFt = Math.Min(leastFt, GroundOutline.ClearanceBetween(winner, false, yielder))
            );
        }
        finally
        {
            GroundConflictDetector.DebugSink = null;
        }

        double drivenFt = FeetBetween(yielderAt, yielder.Position);
        int changes = held.Zip(held.Skip(1)).Count(step => !string.Equals(step.First, step.Second, StringComparison.Ordinal));
        output.WriteLine($"yielder {drivenFt:F0} ft on, least clearance {leastFt:F1} ft, {held.Count} holds, {changes} changes");
        Assert.True(drivenFt >= MergeDrivenFt, $"the yielder got only {drivenFt:F0} ft in {MergeSeconds} s");
        Assert.True(leastFt > 0.0, $"the outlines touched: {leastFt:F2} ft");
        Assert.True(changes <= 1, $"the held aircraft changed {changes} times");
    }

    /// <summary>
    /// The pick and the yielder stopped too close to call, and the RPO moves one of them as the amber line says: the pick is pushed
    /// back along A past M, or the yielder is taxied down A instead of across it on M1. The other then goes on by itself, and the
    /// outlines never touch.
    /// </summary>
    [Theory]
    [InlineData("AAA1", "PUSHP A M FACE S")]
    [InlineData("BBB2", "TAXI A")]
    public void Merge_TheYieldersWayIsTooCloseToCall_TheStandoffIsSaidAndMovingOneLetsTheOtherGoOn(string moved, string command)
    {
        if (StageMergeStandoff() is not { } standoff)
        {
            return;
        }

        AircraftState other = string.Equals(moved, standoff.Winner.Callsign, StringComparison.Ordinal) ? standoff.Yielder : standoff.Winner;
        LatLon otherAt = other.Position;
        CommandResult result = standoff.Ground.Engine.SendCommand(moved, command);
        output.WriteLine($"{moved} {command}: {result.Success} \"{result.Message}\"");
        Assert.True(result.Success, result.Message);

        double leastFt = double.MaxValue;
        RunSeconds(
            standoff.Ground.Engine,
            (1, MergeSeconds),
            (_, _) => leastFt = Math.Min(leastFt, GroundOutline.ClearanceBetween(standoff.Winner, false, standoff.Yielder))
        );
        double drivenFt = FeetBetween(otherAt, other.Position);
        output.WriteLine($"{other.Callsign} drove {drivenFt:F0} ft, least clearance {leastFt:F2} ft");
        Assert.True(drivenFt >= MergeDrivenFt, $"{other.Callsign} got only {drivenFt:F0} ft in {MergeSeconds} s after {moved}'s {command}");
        Assert.True(leastFt > 0.0, $"the outlines touched after {moved}'s {command}: {leastFt} ft");
    }

    /// <summary>
    /// Two B738s merging at SFO's A and M1, 100 to 155 ft apart: the roles swap as for the C172s, but the yielder's way leads past
    /// the pick closer than the contact slack as judged, which is as near as a predicted path can be trusted. It would get by with
    /// inches, and the judgement may not count on that: its stop stands though it turns past the pick, neither goes on, and the
    /// standoff is said as soon as the two are at rest. Null when the layout is not there.
    /// </summary>
    private MergeStandoff? StageMergeStandoff()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        MergeStage stage = MergeStages["B738"];
        GroundNode junction = Assert.IsType<GroundNode>(ground.Layout.FindIntersectionNode(stage.Junction.A, stage.Junction.B));
        AircraftState winner = SpawnMerging(ground, junction, ("AAA1", stage.Type), stage.Winner);
        AircraftState yielder = SpawnMerging(ground, junction, ("BBB2", stage.Type), stage.Yielder);
        Assert.InRange(FeetBetween(winner.Position, yielder.Position), 100.0, 155.0);
        Assert.Contains(OnePass(ground.Layout, winner, yielder), line => SwapOf(line) is ("AAA1", "BBB2"));

        double leastFt = double.MaxValue;
        int? restedAt = null;
        int? saidAt = null;
        RunSeconds(
            ground.Engine,
            (1, MergeSeconds),
            (second, _) =>
            {
                leastFt = Math.Min(leastFt, GroundOutline.ClearanceBetween(winner, false, yielder));
                bool atRest = (winner.GroundSpeed <= TugReleasePhase.AtRestKts) && (yielder.GroundSpeed <= TugReleasePhase.AtRestKts);
                restedAt ??= atRest ? second : null;
                saidAt ??= StandoffBreak.IsAnnounced(ground.Engine, "AAA1", "BBB2") ? second : null;
            }
        );
        output.WriteLine($"at rest from second {restedAt}, said in second {saidAt}, least clearance {leastFt:F2} ft");
        Assert.True(leastFt >= GroundOutlineSweep.OutlineClearanceSlackFt, $"the two came {leastFt} ft apart");
        Assert.True(winner.GroundSpeed <= TugReleasePhase.AtRestKts, "the pick went on");
        Assert.True(yielder.GroundSpeed <= TugReleasePhase.AtRestKts, "the yielder went on");
        Assert.InRange(saidAt ?? int.MaxValue, restedAt ?? int.MaxValue, (restedAt ?? 0) + StandoffSaidWithinSeconds);
        return new MergeStandoff(ground, winner, yielder);
    }

    /// <summary>The A/M1 merge at its standoff: the pick "AAA1" on A and the yielder "BBB2" on M1, both at rest.</summary>
    private sealed record MergeStandoff(SfoGround Ground, AircraftState Winner, AircraftState Yielder);

    /// <summary>How long (s) after the two come to rest the standoff may take to be said: the rule waits for a second pass.</summary>
    private const int StandoffSaidWithinSeconds = 1;

    private static AircraftState SpawnMerging(
        SfoGround ground,
        GroundNode junction,
        (string Callsign, string Type) aircraft,
        (ArmSpot From, ArmSpot To) way
    )
    {
        GroundNode end = NodeAtOrBeyond(ArmOf(junction, (way.To.Taxiway, way.To.BearingDeg)), way.To.OutFt);
        AircraftState taxier = SpawnOnArm(ground, junction, aircraft, way.From, new RouteEnd(end.Id, way.To.Taxiway));
        taxier.IndicatedAirspeed = MergeSpeedKts;
        return taxier;
    }

    /// <summary>The speed (kt) the merging pair starts at.</summary>
    private const double MergeSpeedKts = 5.0;

    /// <summary>How far apart (ft) the lead turned back and its follower stand.</summary>
    private const double LeadBackFt = 200.0;

    /// <summary>
    /// A lead taxiing back along the edge it came along toward its own FOLLOWG follower <see cref="LeadBackFt"/> away, each on a
    /// route through the other: both would stop, the follower is exempt toward its lead, so the lead is stopped at once and shown
    /// yielding to its follower, and the RPO is told that the two block each other.
    /// </summary>
    [Fact]
    public void SameEdgeHeadOn_LeadReroutedBackAtItsFollower_TheLeadStopsAtOnceAndTheStandoffIsSaid()
    {
        if (BuildStraightEdge() is not { } edge)
        {
            return;
        }

        (AircraftState lead, AircraftState follower) = LeadBackAtItsFollower(edge, followRoute: true);

        OnePass(edge.Layout, lead, follower);

        Assert.True(lead.Ground.SpeedLimit is 0.0, $"the lead is not stopped at once: limit {Kts(lead.Ground.SpeedLimit)}");
        Assert.Equal(follower.Callsign, lead.Ground.AutoYieldTarget);
        Assert.Null(follower.Ground.SpeedLimit);

        lead.IndicatedAirspeed = 0.0;
        follower.IndicatedAirspeed = 0.0;
        OnePass(edge.Layout, lead, follower);
        OnePass(edge.Layout, follower, lead);
        string line = Assert.Single(lead.PendingWarnings);
        output.WriteLine(line);
        Assert.Contains(lead.Callsign, line, StringComparison.Ordinal);
        Assert.Contains(follower.Callsign, line, StringComparison.Ordinal);
    }

    /// <summary>
    /// The same lead and follower, the follower driving no route yet, so the pair is judged by its headings: the head-on hold is
    /// carried to the next pass on the lead, the one it stops, and not on the follower.
    /// </summary>
    [Fact]
    public void HeadOn_LeadReroutedBackAtItsFollower_TheHoldIsCarriedOnTheLead()
    {
        if (BuildStraightEdge() is not { } edge)
        {
            return;
        }

        (AircraftState lead, AircraftState follower) = LeadBackAtItsFollower(edge, followRoute: false);

        OnePass(edge.Layout, lead, follower);

        Assert.True(lead.Ground.SpeedLimit is 0.0, $"the lead is not stopped at once: limit {Kts(lead.Ground.SpeedLimit)}");
        Assert.Equal(new AircraftGroundOps.MutualStopNote(follower.Callsign, "head-on hold"), lead.Ground.MutualStopHeldForLastPass);
        Assert.Null(follower.Ground.MutualStopHeldForLastPass);
    }

    /// <summary>
    /// A C172 "AAA1" that came along the edge and taxies back at 5 kt, and "BBB2" on its FOLLOWG <see cref="LeadBackFt"/> behind it,
    /// nose to nose with it, with a follow route along the edge when <paramref name="followRoute"/>.
    /// </summary>
    private static (AircraftState Lead, AircraftState Follower) LeadBackAtItsFollower(StraightEdge edge, bool followRoute)
    {
        double followerFt = (edge.LengthFt - LeadBackFt) / 2.0;
        AircraftState lead = PlaceOnEdge(edge, ("AAA1", followerFt + LeadBackFt, 0.0), towardTo: false);
        lead.Ground.TaxiEdgeTrail.Record(edge.Edge, edge.From);
        AircraftState follower = PlaceOnEdge(edge, ("BBB2", followerFt, 0.0), towardTo: true);
        follower.Ground.TaxiEdgeTrail.Record(edge.Edge, edge.From);
        var follow = new FollowingPhaseDto
        {
            TargetCallsign = lead.Callsign,
            TimeSinceLastLog = 0.0,
            FollowRoute = followRoute ? follower.Ground.AssignedTaxiRoute!.ToSnapshot() : null,
            Status = (int)PhaseStatus.Active,
            ElapsedSeconds = 0.0,
        };
        follower.Ground.AssignedTaxiRoute = null;
        follower.Phases = new PhaseList();
        follower.Phases.Add(FollowingPhase.FromSnapshot(follow, edge.Layout));
        follower.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        return (lead, follower);
    }

    /// <summary>How long (s) the F/N/P run is watched for a standing head-on hold.</summary>
    private const int StandingHoldWatchSeconds = 40;

    /// <summary>How long (s) a restored run is compared with the live one.</summary>
    private const int RestoredCompareSeconds = 10;

    /// <summary>
    /// A snapshot taken at the end of each second a head-on hold stands in the F/N/P run, restored: every taxier is where the
    /// run without a restore has it, second by second.
    /// </summary>
    [Fact]
    public void HeadOnHoldStanding_SnapshotRestored_TheTaxiersMoveAsWithoutTheRestore()
    {
        if (StageFnp() is not { } fnp)
        {
            return;
        }

        SimulationEngine engine = fnp.Ground.Engine;
        var live = new Dictionary<int, string>();
        List<(int Second, StateSnapshotDto Snapshot)> standing = [];
        for (int second = 1; second <= StandingHoldWatchSeconds; second++)
        {
            RunSeconds(engine, (second, second), (_, _) => { });
            live[second] = PosesOf(engine, fnp);
            if (
                (second <= (StandingHoldWatchSeconds - RestoredCompareSeconds))
                && fnp.Taxiers.Exists(t => t.Ground.MutualStopHeldForLastPass is { Reason: "head-on hold" })
            )
            {
                standing.Add((second, JsonRoundTrip(engine.CaptureSnapshot())));
            }
        }

        Assert.True(standing.Count > 0, "staging: no second ended with a head-on hold standing");
        List<string> differ = [];
        foreach ((int from, StateSnapshotDto snapshot) in standing)
        {
            engine.RestoreFromSnapshot(snapshot);
            for (int second = from + 1; second <= (from + RestoredCompareSeconds); second++)
            {
                RunSeconds(engine, (second, second), (_, _) => { });
                if (!string.Equals(live[second], PosesOf(engine, fnp), StringComparison.Ordinal))
                {
                    differ.Add($"restored at t={from}, t={second}: live {live[second]}, restored {PosesOf(engine, fnp)}");
                    break;
                }
            }
        }

        output.WriteLine($"head-on hold standing at t={string.Join(",", standing.Select(s => s.Second))}");
        Assert.True(differ.Count == 0, string.Join("\n", differ));
    }

    private static StateSnapshotDto JsonRoundTrip(StateSnapshotDto snapshot) =>
        JsonSerializer.Deserialize<StateSnapshotDto>(JsonSerializer.Serialize(snapshot, RecordingJsonOptions.Default), RecordingJsonOptions.Default)
        ?? throw new InvalidOperationException("the snapshot read back as null");

    /// <summary>Where each taxier of the stage stands in <paramref name="engine"/>, its nose and its speed.</summary>
    private static string PosesOf(SimulationEngine engine, FnpStage fnp) =>
        string.Join(
            " | ",
            fnp.Taxiers.Select(t => engine.FindAircraft(t.Callsign)!)
                .Select(ac =>
                    FormattableString.Invariant(
                        $"{ac.Callsign} {ac.Position.Lat:F7},{ac.Position.Lon:F7} {ac.TrueHeading.Degrees:F2} {ac.GroundSpeed:F2}kt"
                    )
                )
        );

    /// <summary>The hold a pass carried is written to a snapshot and read back; a snapshot with none does not name it.</summary>
    [Fact]
    public void MutualStopHeldForLastPass_IsInTheSnapshotOnlyWhenSet()
    {
        var note = new AircraftGroundOps.MutualStopNote("BBB2", "head-on hold");
        var held = new AircraftGroundOps { MutualStopHeldForLastPass = note };

        string json = JsonSerializer.Serialize(held.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = AircraftGroundOps.FromSnapshot(JsonSerializer.Deserialize<AircraftGroundOpsDto>(json, RecordingJsonOptions.Default)!, null);
        string without = JsonSerializer.Serialize(new AircraftGroundOps().ToSnapshot(), RecordingJsonOptions.Default);

        Assert.Equal(note, restored.MutualStopHeldForLastPass);
        Assert.DoesNotContain("MutualStopHeldForLastPass", without, StringComparison.OrdinalIgnoreCase);
        Assert.Null(
            AircraftGroundOps
                .FromSnapshot(JsonSerializer.Deserialize<AircraftGroundOpsDto>(without, RecordingJsonOptions.Default)!, null)
                .MutualStopHeldForLastPass
        );
    }
}
