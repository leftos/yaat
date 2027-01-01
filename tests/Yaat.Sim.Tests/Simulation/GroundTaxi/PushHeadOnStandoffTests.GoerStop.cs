using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>Where the released aircraft of a standoff stops: judged on its free path and on the one it flies while it brakes.</summary>
public partial class PushHeadOnStandoffTests
{
    /// <summary>How far on either side of where an aircraft stands a turn counts as the bend it stands in, feet.</summary>
    private const double BendNearFt = 60.0;

    /// <summary>A turn of the nose that counts as a bend, degrees.</summary>
    private const double BendTurnDeg = 3.0;

    /// <summary>How near each other the two are when the staging's orders are given, feet between reference points.</summary>
    private const double OrderApartFt = 500.0;

    /// <summary>How far back an aircraft is put to be out of the other's way, feet.</summary>
    private const double OutOfTheWayFt = 600.0;

    /// <summary>How long an aircraft let go is given to roll, seconds.</summary>
    private const int RollOnSeconds = 3;

    /// <summary>How long a meeting is watched sub-tick by sub-tick, seconds.</summary>
    private const int SubTickWatchSeconds = 90;

    /// <summary>A crossing too far ahead to bound a stop, feet.</summary>
    private const double FarCrossingFt = 10000.0;

    /// <summary>How far the distance a stop shrank by may be from the straight line between two positions in a bend, feet.</summary>
    private const double RolledToleranceFt = 0.05;

    /// <summary>What the two are doing when they meet.</summary>
    public enum Encounter
    {
        /// <summary>Both taxi at each other, nobody held.</summary>
        BothFree,

        /// <summary>One is told to HOLD and the other brakes for it.</summary>
        OneHeld,

        /// <summary>One brakes for a hold short of the crossing taxiway, the other is free.</summary>
        OneHoldsShort,

        /// <summary>Both are stopped under HOLD, then released together.</summary>
        BothStopped,
    }

    /// <summary>Where the released aircraft came to rest.</summary>
    public enum StopAt
    {
        /// <summary>No turn close behind it or ahead of it.</summary>
        Straight,

        /// <summary>The bend lies ahead.</summary>
        BeforeABend,

        /// <summary>Part of the turn flown, part of it ahead.</summary>
        InABend,

        /// <summary>The bend lies behind.</summary>
        AfterABend,
    }

    /// <summary>A way the two are set at each other: where, which types, and how long after the first the second sets off, seconds.</summary>
    private readonly record struct Pairing(string Place, string PushedType, string PartnerType, int DelaySeconds);

    /// <summary>
    /// However the two meet, they keep the contact slack, and while the other stands still the released one's stop never moves on
    /// from pass to pass. Where nobody is released to stop short of the other (<paramref name="where"/> null), each goes by its
    /// own rules and no stop is given.
    /// </summary>
    [Theory]
    [InlineData("SFO A", "B738", "B738", Encounter.BothFree, 0, StopAt.Straight)]
    [InlineData("SFO A", "C172", "B738", Encounter.BothFree, 0, StopAt.Straight)]
    [InlineData("SFO A", "C172", "C172", Encounter.BothFree, 0, StopAt.Straight)]
    [InlineData("OAK D", "B738", "B738", Encounter.BothFree, 0, StopAt.Straight)]
    [InlineData("OAK D", "C172", "B738", Encounter.BothFree, 0, StopAt.Straight)]
    [InlineData("OAK D", "C172", "C172", Encounter.BothFree, 0, StopAt.Straight)]
    [InlineData("OAK T", "B738", "B738", Encounter.BothFree, 0, StopAt.InABend)]
    [InlineData("OAK T", "B738", "B738", Encounter.BothFree, 1, StopAt.BeforeABend)]
    [InlineData("OAK T", "B738", "B738", Encounter.BothFree, 8, StopAt.AfterABend)]
    [InlineData("OAK T", "C172", "B738", Encounter.BothFree, 0, StopAt.InABend)]
    [InlineData("OAK T", "C172", "B738", Encounter.BothFree, 1, StopAt.BeforeABend)]
    [InlineData("OAK T", "C172", "B738", Encounter.BothFree, 4, StopAt.AfterABend)]
    [InlineData("OAK T", "C172", "C172", Encounter.BothFree, 0, StopAt.Straight)]
    [InlineData("SFO 6", "B738", "B738", Encounter.BothFree, 13, StopAt.InABend)]
    [InlineData("SFO 6", "B738", "B738", Encounter.BothFree, 14, StopAt.BeforeABend)]
    [InlineData("SFO 6", "B738", "B738", Encounter.BothFree, 18, StopAt.Straight)]
    [InlineData("SFO 6", "C172", "B738", Encounter.BothFree, 14, StopAt.InABend)]
    [InlineData("SFO 6", "C172", "B738", Encounter.BothFree, 15, StopAt.BeforeABend)]
    [InlineData("SFO 6", "C172", "B738", Encounter.BothFree, 18, StopAt.Straight)]
    [InlineData("SFO 6", "C172", "C172", Encounter.BothFree, 15, StopAt.InABend)]
    [InlineData("SFO 6", "C172", "C172", Encounter.BothFree, 18, StopAt.Straight)]
    [InlineData("SFO A", "B738", "B738", Encounter.BothStopped, 0, StopAt.Straight)]
    [InlineData("SFO A", "C172", "B738", Encounter.BothStopped, 0, StopAt.Straight)]
    [InlineData("SFO A", "C172", "C172", Encounter.BothStopped, 0, StopAt.Straight)]
    [InlineData("OAK D", "B738", "B738", Encounter.BothStopped, 0, StopAt.Straight)]
    [InlineData("OAK D", "C172", "B738", Encounter.BothStopped, 0, StopAt.Straight)]
    [InlineData("OAK D", "C172", "C172", Encounter.BothStopped, 0, StopAt.Straight)]
    [InlineData("OAK T", "B738", "B738", Encounter.BothStopped, 0, StopAt.BeforeABend)]
    [InlineData("OAK T", "C172", "B738", Encounter.BothStopped, 0, StopAt.InABend)]
    [InlineData("OAK T", "C172", "C172", Encounter.BothStopped, 0, StopAt.Straight)]
    [InlineData("SFO 6", "B738", "B738", Encounter.BothStopped, 12, StopAt.BeforeABend)]
    [InlineData("SFO 6", "C172", "B738", Encounter.BothStopped, 13, StopAt.InABend)]
    [InlineData("SFO 6", "C172", "C172", Encounter.BothStopped, 15, StopAt.InABend)]
    [InlineData("SFO A", "B738", "B738", Encounter.OneHeld, 0, null)]
    [InlineData("SFO A", "C172", "B738", Encounter.OneHeld, 0, null)]
    [InlineData("SFO A", "C172", "C172", Encounter.OneHeld, 0, null)]
    [InlineData("OAK T", "B738", "B738", Encounter.OneHeld, 0, null)]
    [InlineData("OAK T", "C172", "B738", Encounter.OneHeld, 0, null)]
    [InlineData("OAK T", "C172", "C172", Encounter.OneHeld, 0, null)]
    [InlineData("OAK D", "B738", "B738", Encounter.OneHeld, 0, null)]
    [InlineData("OAK D", "C172", "B738", Encounter.OneHeld, 0, null)]
    [InlineData("OAK D", "C172", "C172", Encounter.OneHeld, 0, null)]
    [InlineData("SFO 6", "B738", "B738", Encounter.OneHeld, 0, null)]
    [InlineData("SFO 6", "C172", "B738", Encounter.OneHeld, 0, null)]
    [InlineData("SFO 6", "C172", "C172", Encounter.OneHeld, 0, null)]
    [InlineData("SFO A", "B738", "B738", Encounter.OneHoldsShort, 0, null)]
    [InlineData("SFO A", "C172", "B738", Encounter.OneHoldsShort, 0, null)]
    [InlineData("SFO A", "C172", "C172", Encounter.OneHoldsShort, 0, null)]
    [InlineData("OAK T", "B738", "B738", Encounter.OneHoldsShort, 0, null)]
    [InlineData("OAK T", "C172", "B738", Encounter.OneHoldsShort, 0, null)]
    [InlineData("OAK T", "C172", "C172", Encounter.OneHoldsShort, 0, null)]
    [InlineData("OAK D", "B738", "B738", Encounter.OneHoldsShort, 0, null)]
    [InlineData("OAK D", "C172", "B738", Encounter.OneHoldsShort, 0, null)]
    [InlineData("OAK D", "C172", "C172", Encounter.OneHoldsShort, 0, null)]
    [InlineData("SFO 6", "B738", "B738", Encounter.OneHoldsShort, 0, null)]
    [InlineData("SFO 6", "C172", "B738", Encounter.OneHoldsShort, 0, null)]
    [InlineData("SFO 6", "C172", "C172", Encounter.OneHoldsShort, 0, null)]
    public void TheReleasedOne_StopsShortAndItsStopStands(
        string place,
        string pushedType,
        string partnerType,
        Encounter encounter,
        int delaySeconds,
        StopAt? where
    )
    {
        if (Stage(new Pairing(place, pushedType, partnerType, delaySeconds), encounter) is not { } meeting)
        {
            return;
        }

        var track = new Dictionary<string, List<(double AlongFt, double NoseDeg)>> { [Pushed] = [], [Partner] = [] };
        AircraftState? goer = null;
        (double closestFt, string[] movedOn) = WatchToRest(
            meeting,
            _ =>
            {
                foreach (AircraftState ac in new[] { meeting.Pushed, meeting.Partner })
                {
                    List<(double AlongFt, double NoseDeg)> flown = track[ac.Callsign];
                    double rolledFt = ac.GroundSpeed * GeoMath.FeetPerNm / 3600.0;
                    flown.Add(((flown.Count > 0 ? flown[^1].AlongFt : 0.0) + rolledFt, ac.TrueHeading.Degrees));
                    goer = (ac.Ground.GoerStopsLastPass is not null) ? ac : goer;
                }
            }
        );
        StopAt? stoppedAt = (goer is null) ? null : WhereStopped(goer, track[goer.Callsign]);
        output.WriteLine($"{goer?.Callsign ?? "nobody"} stopped {stoppedAt?.ToString() ?? "-"}");
        Assert.True(closestFt >= GroundOutlineSweep.OutlineClearanceSlackFt, FormattableString.Invariant($"closest {closestFt:F2} ft"));
        Assert.True(movedOn.Length == 0, string.Join("\n", movedOn));
        Assert.Equal(where, stoppedAt);
    }

    /// <summary>
    /// In SFO's six alley the released B738 turns past the C172 it holds with its tail still to swing by: its stop stands, so the
    /// two never touch, and as neither can go the standoff is said.
    /// </summary>
    [Theory]
    [InlineData(Encounter.BothFree, 14)]
    [InlineData(Encounter.BothStopped, 13)]
    public void TurningPastTheHeldOne_TheStopStandsAndTheStandoffIsSaid(Encounter encounter, int delaySeconds)
    {
        if (Stage(new Pairing("SFO 6", "C172", "B738", delaySeconds), encounter) is not { } meeting)
        {
            return;
        }

        (double closestFt, _) = WatchToRest(meeting, _ => { });

        Assert.True(closestFt >= GroundOutlineSweep.OutlineClearanceSlackFt, FormattableString.Invariant($"closest {closestFt:F2} ft"));
        Assert.Contains(meeting.Partner.Ground.GoerStopsLastPass ?? [], stop => stop.Other == Pushed);
        Assert.True(StandoffBreak.IsAnnounced(meeting.Ground.Engine, Pushed, Partner), $"no standoff said: {Describe(meeting)}");
    }

    /// <summary>The held one gone, or moved out of the way: the stop ends within two passes and the other rolls on.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheHeldOneOutOfTheWay_TheOtherGoesOn(bool isDeleted)
    {
        if (Stage(new Pairing("SFO 6", "C172", "B738", 14), Encounter.BothFree) is not { } meeting)
        {
            return;
        }

        WatchToRest(meeting, _ => { });
        AircraftState goer = meeting.Partner;
        Assert.NotNull(goer.Ground.GoerStopsLastPass);
        if (isDeleted)
        {
            meeting.Ground.Engine.World.RemoveAircraft(Pushed);
        }
        else
        {
            TrueHeading back = meeting.Pushed.TrueHeading.ToReciprocal();
            meeting.Pushed.Position = GeoMath.ProjectPoint(meeting.Pushed.Position, back, OutOfTheWayFt / GeoMath.FeetPerNm);
        }

        int passes = 0;
        int? endedAt = null;
        SubTickDriver.TickSubTicksUntil(
            meeting.Ground.Engine,
            Partner,
            _ => false,
            RollOnSeconds,
            ac =>
            {
                passes++;
                endedAt ??= (ac.Ground.GoerStopsLastPass is null) ? passes : null;
            }
        );
        output.WriteLine($"the stop ended on pass {endedAt}; {Describe(goer)}");
        Assert.InRange(endedAt ?? int.MaxValue, 1, 2);
        Assert.True(goer.GroundSpeed > 0.0, "the other never rolled on");
    }

    /// <summary>A taxier whose way runs into an aircraft parked on its stand stops for it by the closing rules, with no stop given.</summary>
    [Fact]
    public void AParkedNeighbourInTheWay_GivesNoStop()
    {
        if (Build("SFO") is not { } ground)
        {
            return;
        }

        AircraftState taxier = SpawnAlong(ground, Pushed, "B738", ("A", "M", "G"));
        AircraftState parked = SfoGroundHarness.SpawnParked(ground, Partner, "B738", "E9");
        parked.Position = GeoMath.ProjectPoint(taxier.Position, taxier.TrueHeading, OrderApartFt / GeoMath.FeetPerNm);
        var meeting = new Meeting(ground, taxier, parked);
        Assert.True(Send(meeting, Pushed, SfoA.Taxi.Pushed).Success);

        bool wasGivenAStop = false;
        (double closestFt, _) = WatchToRest(meeting, _ => wasGivenAStop |= taxier.Ground.GoerStopsLastPass is not null);

        Assert.True(closestFt > 0.0, "the taxier drove into the parked aircraft");
        Assert.True(taxier.Phases?.CurrentPhase is TaxiingPhase, $"test setup: the taxier never stopped for it: {Describe(meeting)}");
        Assert.False(wasGivenAStop, "a parked neighbour gave the taxier a stop that stands");
    }

    /// <summary>
    /// Between two passes inside a bend the distance left to the stop shrinks by what the aircraft rolled: the detector's own
    /// figure against the distance between its two positions.
    /// </summary>
    [Fact]
    public void RollingInABend_TheStopIsNearerByWhatItRolled()
    {
        if (Stage(new Pairing("OAK T", "B738", "B738", 0), Encounter.BothFree) is not { } meeting)
        {
            return;
        }

        AircraftState goer = meeting.Partner;
        LatLon last = goer.Position;
        double lastNoseDeg = goer.TrueHeading.Degrees;
        var offs = new List<double>();
        SubTickDriver.TickSubTicksUntil(
            meeting.Ground.Engine,
            Partner,
            _ => BothAtRest(meeting, 1),
            SubTickWatchSeconds,
            ac =>
            {
                double rolledFt = DistanceFt(last, ac.Position);
                double turnedDeg = TurnDeg(lastNoseDeg, ac.TrueHeading.Degrees);
                if ((ac.Ground.GoerStopsLastPass is { } stops) && (turnedDeg >= 1.0) && (rolledFt > StandsStillFt))
                {
                    double shrunkFt = stops.Min(stop => stop.AheadFt) - GroundConflictDetector.PresentStopFt(ac, FarCrossingFt);
                    offs.Add(Math.Abs(shrunkFt - rolledFt));
                    output.WriteLine($"turned {turnedDeg:F1} deg, rolled {rolledFt:F2} ft, stop nearer by {shrunkFt:F2} ft");
                }

                last = ac.Position;
                lastNoseDeg = ac.TrueHeading.Degrees;
            }
        );
        Assert.True(offs.Count > 0, "test setup: it never rolled through the bend with a stop");
        Assert.True(offs.Max() <= RolledToleranceFt, FormattableString.Invariant($"off by {offs.Max():F3} ft"));
    }

    /// <summary>What ends the route or the taxi a stop was measured on ends the stop at once, before another pass runs.</summary>
    [Theory]
    [InlineData("TAXI A G", false)]
    [InlineData("HOLD", false)]
    [InlineData("WARPG A H", false)]
    [InlineData("PUSHP A H N", true)]
    [InlineData(null, false)]
    public void ANewOrder_EndsTheStop(string? command, bool isAtRest)
    {
        if (Stage(new Pairing("SFO A", "B738", "B738", 0), Encounter.BothFree) is not { } meeting)
        {
            return;
        }

        AircraftState goer = meeting.Pushed;
        TickUntil(meeting, () => (goer.Ground.GoerStopsLastPass is not null) && (!isAtRest || BothAtRest(meeting, 1)), "it was never given a stop");

        if (command is not null)
        {
            CommandResult result = Send(meeting, Pushed, command);
            Assert.True(result.Success, result.Message);
        }
        else
        {
            // The taxi ends with its route still assigned, as at a hold short it comes to stand at.
            goer.Phases!.Clear(CommandDispatcher.BuildMinimalContext(goer, ActiveRunways.Empty, meeting.Ground.Layout));
            Assert.NotNull(goer.Ground.AssignedTaxiRoute);
        }

        Assert.Null(goer.Ground.GoerStopsLastPass);
    }

    /// <summary>
    /// A snapshot taken between two passes while the released one brakes, restored: both aircraft have the poses, speeds, limits
    /// and stops of the run without the rewind, second by second.
    /// </summary>
    [Fact]
    public void RewoundWhileBraking_TheSameStopsAndSpeeds()
    {
        if (Stage(new Pairing("OAK T", "B738", "B738", 0), Encounter.BothFree) is not { } meeting)
        {
            return;
        }

        SimulationEngine engine = meeting.Ground.Engine;
        var live = new List<string>();
        List<(int Second, StateSnapshotDto Snapshot)> braking = [];
        WatchToRest(
            meeting,
            _ =>
            {
                live.Add(StopsAndSpeeds(engine));
                if ((meeting.Partner.Ground.GoerStopsLastPass is not null) && (meeting.Partner.GroundSpeed > 0.0))
                {
                    braking.Add((live.Count, JsonRoundTrip(engine.CaptureSnapshot())));
                }
            }
        );
        Assert.True(braking.Count > 0, "test setup: no second ended with the released one braking");
        output.WriteLine($"rewound to second {string.Join(", ", braking.Select(b => b.Second))} of {live.Count}");
        foreach ((int second, StateSnapshotDto snapshot) in braking)
        {
            engine.RestoreFromSnapshot(snapshot);
            for (int at = second; at < live.Count; at++)
            {
                engine.TickOneSecond();
                Assert.Equal(live[at], StopsAndSpeeds(engine));
            }
        }
    }

    /// <summary>The stops are in a snapshot only when an aircraft has any.</summary>
    [Fact]
    public void GoerStops_AreInTheSnapshotOnlyWhenSet()
    {
        var stop = new AircraftGroundOps.GoerStopNote(Partner, 12.5);
        string json = JsonSerializer.Serialize(new AircraftGroundOps { GoerStopsLastPass = [stop] }.ToSnapshot(), RecordingJsonOptions.Default);
        string without = JsonSerializer.Serialize(new AircraftGroundOps().ToSnapshot(), RecordingJsonOptions.Default);

        var restored = AircraftGroundOps.FromSnapshot(JsonSerializer.Deserialize<AircraftGroundOpsDto>(json, RecordingJsonOptions.Default)!, null);
        Assert.Equal([stop], restored.GoerStopsLastPass ?? []);
        Assert.DoesNotContain("GoerStops", without, StringComparison.OrdinalIgnoreCase);
    }

    private static StateSnapshotDto JsonRoundTrip(StateSnapshotDto snapshot) =>
        JsonSerializer.Deserialize<StateSnapshotDto>(JsonSerializer.Serialize(snapshot, RecordingJsonOptions.Default), RecordingJsonOptions.Default)
        ?? throw new InvalidOperationException("the snapshot read back as null");

    private static string StopsAndSpeeds(SimulationEngine engine) =>
        string.Join(
            " | ",
            new[] { Pushed, Partner }
                .Select(callsign => engine.FindAircraft(callsign)!)
                .Select(ac =>
                    FormattableString.Invariant($"{ac.Callsign} {ac.Position.Lat:F8},{ac.Position.Lon:F8} {ac.TrueHeading.Degrees:F4} ")
                    + FormattableString.Invariant($"{ac.GroundSpeed:F4}kt limit {ac.Ground.SpeedLimit:F4} ")
                    + string.Join(",", (ac.Ground.GoerStopsLastPass ?? []).Select(s => FormattableString.Invariant($"{s.Other} {s.AheadFt:F4}")))
                )
        );

    /// <summary>The two set at each other as <paramref name="pairing"/> says and given the orders of <paramref name="encounter"/>.</summary>
    private Meeting? Stage(Pairing pairing, Encounter encounter)
    {
        if (MeetAfter(pairing) is not { } meeting)
        {
            return null;
        }

        if (encounter == Encounter.OneHoldsShort)
        {
            Assert.True(Send(meeting, Pushed, HoldShortTaxi(pairing.Place)).Success);
        }

        if (encounter is Encounter.OneHeld or Encounter.BothStopped)
        {
            TickUntil(meeting, () => DistanceFt(meeting.Pushed.Position, meeting.Partner.Position) < OrderApartFt, "the two never met");
            Assert.True(Send(meeting, Partner, "HOLD").Success);
        }

        if (encounter == Encounter.BothStopped)
        {
            Assert.True(Send(meeting, Pushed, "HOLD").Success);
            TickUntil(meeting, () => BothAtRest(meeting, 1), "the two never came to rest");
            Assert.True(Send(meeting, Pushed, "RES").Success);
            Assert.True(Send(meeting, Partner, "RES").Success);
        }

        meeting.StillSeconds = 0;
        return meeting;
    }

    private static string HoldShortTaxi(string place) =>
        place switch
        {
            "SFO A" => "TAXI A G HS H",
            "OAK T" => "TAXI T B HS S",
            "OAK D" => "TAXI D H HS H",
            "SFO 6" => "TAXI T6A A HS A",
            _ => throw new ArgumentOutOfRangeException(nameof(place), place, "no such meeting place"),
        };

    /// <summary>The two taxied at each other, the second <see cref="Pairing.DelaySeconds"/> after the first.</summary>
    private Meeting? MeetAfter(Pairing pairing)
    {
        bool isAlley = pairing.Place == "SFO 6";
        if (Build(isAlley ? "SFO" : PlaceNamed(pairing.Place).Airport) is not { } ground)
        {
            return null;
        }

        (AircraftState pushed, AircraftState partner, (string Pushed, string Partner) taxi) = isAlley
            ? SpawnInTheSixAlley(ground, pairing)
            : SpawnAt(ground, PlaceNamed(pairing.Place), pairing);
        var meeting = new Meeting(ground, pushed, partner);
        Assert.True(Send(meeting, Pushed, taxi.Pushed).Success);
        for (int second = 0; second < pairing.DelaySeconds; second++)
        {
            Tick(meeting);
        }

        Assert.True(Send(meeting, Partner, taxi.Partner).Success);
        return meeting;
    }

    private static (AircraftState Pushed, AircraftState Partner, (string Pushed, string Partner) Taxi) SpawnAt(
        SfoGround ground,
        Place place,
        Pairing pairing
    ) =>
        (
            SpawnAlong(ground, Pushed, pairing.PushedType, (place.Taxiway, place.From.Pushed, place.From.Partner)),
            SpawnAlong(ground, Partner, pairing.PartnerType, (place.Taxiway, place.From.Partner, place.From.Pushed)),
            place.Taxi
        );

    /// <summary>SFO's six alley, on T6A: one comes out from its closed end, the other goes in from A.</summary>
    private static (AircraftState Pushed, AircraftState Partner, (string Pushed, string Partner) Taxi) SpawnInTheSixAlley(
        SfoGround ground,
        Pairing pairing
    )
    {
        GroundNode mouth = Junction(ground.Layout, "T6A", "A");
        GroundNode[] inward = [.. ground.Layout.GetNodesOnTaxiway("T6A").OrderBy(n => DistanceFt(n.Position, mouth.Position)).ThenBy(n => n.Id)];
        GroundNode end = inward[^1];
        GroundNode first = inward.First(n => n.Id != mouth.Id);
        var outbound = new TrueHeading(GeoMath.BearingTo(end.Position, inward[^2].Position));
        var inbound = new TrueHeading(GeoMath.BearingTo(mouth.Position, first.Position));
        return (
            SfoGroundHarness.SpawnAt(ground, Pushed, pairing.PushedType, (end, outbound), new HoldingInPositionPhase()),
            SfoGroundHarness.SpawnAt(ground, Partner, pairing.PartnerType, (mouth, inbound), new HoldingInPositionPhase()),
            ("TAXI T6A A", "TAXI T6A @E9")
        );
    }

    /// <summary>Whether <paramref name="goer"/>, which flew <paramref name="flown"/>, stands before, in or after a bend.</summary>
    private static StopAt WhereStopped(AircraftState goer, List<(double AlongFt, double NoseDeg)> flown)
    {
        (double atFt, double noseDeg) = flown[^1];
        bool turned = flown.Exists(f => (f.AlongFt >= atFt - BendNearFt) && (TurnDeg(f.NoseDeg, noseDeg) >= BendTurnDeg));
        bool turns =
            (goer.Phases?.CurrentPhase is TaxiingPhase phase)
            && (goer.Ground.AssignedTaxiRoute is { } route)
            && GroundConflictDetector
                .TaxierAheadSweep(goer, phase, route)
                .Path.Any(p => (p.AlongFt <= BendNearFt) && (TurnDeg(p.Pose.NoseTrueDeg, noseDeg) >= BendTurnDeg));
        return (turned, turns) switch
        {
            (true, true) => StopAt.InABend,
            (true, false) => StopAt.AfterABend,
            (false, true) => StopAt.BeforeABend,
            (false, false) => StopAt.Straight,
        };
    }

    private static double TurnDeg(double fromDeg, double toDeg) => Math.Abs(GeoMath.SignedBearingDifference(fromDeg, toDeg));
}
