using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The pass that gives a solo room's automatic takeoff clearances, at SFO: a departure released from a hold for release asks the runway guard as
/// one transferred to the simulated tower does, both kinds are taken by their due time, and no two of them wait for each other.
/// </summary>
[Collection("NavDbMutator")]
public class DueDeparturesTests
{
    public DueDeparturesTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReleasedDeparture_IsNotClearedInTheSecondAnotherIs(bool otherReleased)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState one = room.HoldShortAt("SWA200", "28R", room.Bar("28R", 500));
        AircraftState two = room.HoldShortAt("SWA300", "28R", room.Bar("28R", 0));
        SfoDepartureRoom.MakeDue(one, room.Now + 25, released: true);
        SfoDepartureRoom.MakeDue(two, room.Now + 25, otherReleased);

        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 60), "neither was cleared");
        AircraftState first = room.Aircraft(Assert.Single(room.Cleared));
        Assert.True(room.TickUntil(() => room.Cleared.Count == 2, 300), "the second was never cleared");
        Assert.False(first.IsOnGround, "the second was cleared before the first had left the runway");
    }

    [Fact]
    public void ReleasedBehindAHeavy_KeepsItsReleaseUntilTheWakeIntervalHasRun()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState heavy = room.HoldShortAt("UAL900", "28R", room.Bar("28R", 0));
        AircraftState released = room.HoldShortAt("SWA200", "28R", room.Bar("28R", 0));
        room.Send(heavy.Callsign, "CTO");
        SfoDepartureRoom.MakeDue(released, room.Now + 1, released: true);

        bool keptItsRelease = true;
        Assert.True(
            room.TickUntil(
                () =>
                {
                    bool cleared = room.Cleared.Count > 0;
                    keptItsRelease &= cleared || released.Ground.ReleasedForDeparture;
                    return cleared;
                },
                500
            ),
            "never cleared behind the heavy"
        );
        Assert.True(keptItsRelease, "the release was dropped while the departure waited");
        Assert.False(released.Ground.ReleasedForDeparture, "the release outlived the clearance");
        double rolledAt = heavy.LastRunwayUse?.RollStartedAtSeconds ?? throw new InvalidOperationException("the heavy never rolled");
        Assert.True(room.Now - rolledAt >= 120, $"cleared {room.Now - rolledAt:0} s after the heavy's roll began");
    }

    [Fact]
    public void RefusedDeparture_GoesOnceTheRunwayIsFree_AndDoesNotStopTheNext()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState blocker = room.LineUpAt("SWA300", "28R", 2500);
        AircraftState refused = room.HoldShortAt("SWA200", "28R", room.Bar("28R", 500));
        AircraftState next = room.HoldShortAt("SWA400", "1L", room.Bar("1L", 0));
        SfoDepartureRoom.MakeDue(refused, room.Now + 1, released: true);
        SfoDepartureRoom.MakeDue(next, room.Now + 5, released: true);

        Assert.True(room.TickUntil(() => !next.IsOnGround, 200), "the one that could go was stopped by the one that could not");
        Assert.Equal([next.Callsign], room.Cleared);
        Assert.True(refused.Ground.ReleasedForDeparture, "the refused departure lost its release");

        room.Send(blocker.Callsign, "CTO");
        Assert.True(room.TickUntil(() => !refused.IsOnGround, 300), "never cleared once the runway was free");
        Assert.Equal([next.Callsign, refused.Callsign], room.Cleared);
    }

    /// <summary>
    /// A takeoff clearance the controller gives at the bar ends the release; a line-up clearance leaves the takeoff to the controller.
    /// </summary>
    [Theory]
    [InlineData("CTO", false)]
    [InlineData("LUAW", true)]
    public void ClearedAtTheBarMeanwhile_GetsNoSecondClearance(string command, bool keepsItsRelease)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState departure = room.HoldShortAt("SWA200", "28R", room.Bar("28R", 500));
        SfoDepartureRoom.MakeDue(departure, room.Now, released: true);
        room.Send(departure.Callsign, command);
        room.TickUntil(() => false, 5);

        Assert.Empty(room.Cleared);
        Assert.Equal(keepsItsRelease, departure.Ground.ReleasedForDeparture);
        Assert.Single(departure.Phases!.Phases, phase => phase is TakeoffPhase);
    }

    /// <summary>
    /// A stored clearance to line up is no takeoff clearance: it does not end the release of a departure at its bar, which still gets its own.
    /// </summary>
    [Fact]
    public void StoredLineUpClearance_DoesNotEndTheRelease()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState departure = room.HoldShortAt("SWA200", "28R", room.Bar("28R", 500));
        departure.Phases!.DepartureClearance = new DepartureClearanceInfo { Type = ClearanceType.LineUpAndWait, Departure = new DefaultDeparture() };
        SfoDepartureRoom.MakeDue(departure, room.Now + 1, released: true);

        Assert.True(room.TickUntil(() => !departure.IsOnGround, 200), "never took off");
        Assert.Equal([departure.Callsign], room.Cleared);
    }

    /// <summary>Of two that can both go, on one runway, the one released or transferred first is cleared, whatever its kind or callsign.</summary>
    [Theory]
    [InlineData("SWA200", "SWA300", true)]
    [InlineData("SWA200", "SWA300", false)]
    [InlineData("SWA300", "SWA200", true)]
    [InlineData("SWA300", "SWA200", false)]
    public void EarlierDue_IsClearedFirst(string earlier, string later, bool earlierReleased)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState first = room.HoldShortAt(earlier, "28R", room.Bar("28R", 500));
        AircraftState second = room.HoldShortAt(later, "28R", room.Bar("28R", 0));
        SetDueSince(first, room.Now - 60, earlierReleased);
        SetDueSince(second, room.Now - 50, !earlierReleased);

        room.Engine.TickOneSecond();
        Assert.Equal([earlier], room.Cleared);
    }

    [Fact]
    public void DueSinceTheSameSecond_AreTakenByCallsign()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        SetDueSince(room.HoldShortAt("SWA200", "28R", room.Bar("28R", 500)), room.Now - 60, released: false);
        SetDueSince(room.HoldShortAt("SWA300", "28R", room.Bar("28R", 0)), room.Now - 60, released: true);

        room.Engine.TickOneSecond();
        Assert.Equal(["SWA200"], room.Cleared);
    }

    [Fact]
    public void SnapshotRestoredWhileAReleasedDepartureWaits_ClearsItAtTheSameSecond()
    {
        if ((SfoDepartureRoom.Load(null) is not { } straight) || (SfoDepartureRoom.Load(null) is not { } restored))
        {
            return;
        }

        double clearedAt = SecondClearedAt(straight, restore: false);
        Assert.Equal(clearedAt, SecondClearedAt(restored, restore: true));
    }

    public static TheoryData<string, bool, bool> Pairs()
    {
        string[] places =
        [
            "at two bars of one runway",
            "at bars of crossing runways",
            "at a bar and lined up",
            "at a bar and lined up on the crossing runway",
            "both lined up on one runway",
            "both lined up on crossing runways",
        ];
        var pairs = new TheoryData<string, bool, bool>();
        foreach (string place in places)
        {
            pairs.Add(place, true, true);
            pairs.Add(place, true, false);
            pairs.Add(place, false, true);
            pairs.Add(place, false, false);
        }

        return pairs;
    }

    /// <summary>Two departures that could each wait for the other, in every pairing of release and transfer, both take off.</summary>
    [Theory]
    [MemberData(nameof(Pairs))]
    public void NoTwoDeparturesWaitForEachOther(string places, bool oneReleased, bool twoReleased)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        (AircraftState one, AircraftState two) = places switch
        {
            "at two bars of one runway" => (AtBar(room, "SWA200", "28R", 500), AtBar(room, "SWA300", "28R", 0)),
            "at bars of crossing runways" => (AtBar(room, "SWA200", "28R", 500), AtBar(room, "SWA300", "1L", 0)),
            "at a bar and lined up" => (AtBar(room, "SWA200", "28R", 500), room.LineUpAt("SWA300", "28R", 2500)),
            "at a bar and lined up on the crossing runway" => (AtBar(room, "SWA200", "28R", 500), room.LineUpAt("SWA300", "1L", 100)),
            "both lined up on one runway" => (room.LineUpAt("SWA200", "28R", 100), room.LineUpAt("SWA300", "28R", 2500)),
            "both lined up on crossing runways" => (room.LineUpAt("SWA200", "28R", 100), room.LineUpAt("SWA300", "1L", 100)),
            _ => throw new ArgumentOutOfRangeException(nameof(places), places, "no such pair"),
        };
        SfoDepartureRoom.MakeDue(one, room.Now + 1, oneReleased);
        SfoDepartureRoom.MakeDue(two, room.Now + 1, twoReleased);

        Assert.True(room.TickUntil(() => !one.IsOnGround && !two.IsOnGround, 400), $"{places}: not both took off");
        Assert.Equal(2, room.Cleared.Count);
    }

    /// <summary>
    /// A departure and one on its way with a stored takeoff clearance, behind it, to another bar or to the crossing runway: both take off.
    /// </summary>
    [Theory]
    [InlineData("28R", true)]
    [InlineData("28R", false)]
    [InlineData("1L", false)]
    public void DepartureAndOneWithAStoredClearance_BothTakeOff(string runway, bool sameBar)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState onItsWay = room.TaxiTowards("SWA200", runway, "CTO", 20);
        AircraftState departure = room.HoldShortAt("SWA300", "28R", sameBar ? room.DepartureBarOf(onItsWay) : room.Bar("28R", 500));
        SfoDepartureRoom.MakeDue(departure, room.Now + 1, released: true);

        Assert.True(room.TickUntil(() => !departure.IsOnGround && !onItsWay.IsOnGround, 600), "not both took off");
    }

    [Fact]
    public void DepartureAndOneHeldForRelease_TheHeldOneStopsNobodyAndGoesOnItsRelease()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState departure = room.HoldShortAt("SWA200", "28R", room.Bar("28R", 500));
        AircraftState held = room.HoldShortAt("SWA300", "28R", room.Bar("28R", 0));
        held.Ground.HeldForRelease = true;
        SfoDepartureRoom.MakeDue(departure, room.Now + 1, released: true);
        Assert.True(room.TickUntil(() => !departure.IsOnGround, 200), "stopped by one that is held for release");
        Assert.Equal([departure.Callsign], room.Cleared);

        SimulationEngine engine = room.Engine;
        Assert.True(HeldReleaseService.Release(engine.Scenario!, engine.World, engine.World.Rng, held.Callsign, null).Success);
        Assert.True(room.TickUntil(() => !held.IsOnGround, 300), "never took off on its release");
    }

    private static AircraftState AtBar(SfoDepartureRoom room, string callsign, string runway, double minAlongFt) =>
        room.HoldShortAt(callsign, runway, room.Bar(runway, minAlongFt));

    private static void SetDueSince(AircraftState aircraft, double second, bool released)
    {
        aircraft.Ground.ReleasedForDeparture = released;
        if (released)
        {
            aircraft.Ground.ReleasedAtSeconds = second;
        }
        else
        {
            aircraft.Ground.LeftStudentFrequencyAtSeconds = second;
        }
    }

    /// <summary>
    /// The second a released departure is cleared behind one just cleared at another bar, with or without a snapshot restored while it waits.
    /// </summary>
    private static double SecondClearedAt(SfoDepartureRoom room, bool restore)
    {
        AircraftState ahead = room.HoldShortAt("SWA300", "28R", room.Bar("28R", 0));
        AircraftState waiting = room.HoldShortAt("SWA200", "28R", room.Bar("28R", 500));
        room.Send(ahead.Callsign, "CTO");
        SfoDepartureRoom.MakeDue(waiting, room.Now + 1, released: true);
        room.TickUntil(() => false, 10);
        Assert.Empty(room.Cleared);

        if (restore)
        {
            string json = JsonSerializer.Serialize(room.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
            room.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
            Assert.True(room.Aircraft(waiting.Callsign).Ground.ReleasedForDeparture, "the release was lost in the restore");
        }

        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 300), "never cleared");
        Assert.Equal([waiting.Callsign], room.Cleared);
        return room.Now;
    }
}
