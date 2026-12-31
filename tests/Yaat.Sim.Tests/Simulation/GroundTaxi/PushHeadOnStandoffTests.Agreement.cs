using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// The answer to a <c>PUSHP</c> and the conflict detector agree: a push that is accepted moves the aircraft without touching the
/// one staged beside it, and one that is refused is one the detector would hold at a standstill.
/// </summary>
public partial class PushHeadOnStandoffTests
{
    /// <summary>A follower that had a taxi route before its follow stands this far behind, feet between reference points.</summary>
    private const double StaleRouteBehindFt = 150.0;

    /// <summary>Just past the conflict detector's push buffer, inside the least distance a tow must move to count, feet.</summary>
    private const double JustPastBufferFt = 203.0;

    /// <summary>Two B77Ws this far apart are past the push buffer, but their outlines meet before the tow reaches it, feet.</summary>
    private const double LongPairBehindFt = 290.0;

    /// <summary>The push a B77W can make from <see cref="LongPushPastFt"/> past the crossing taxiway.</summary>
    private const string LongPush = "PUSHP A M1 N";

    /// <summary>How far past the crossing taxiway a B77W stands to make <see cref="LongPush"/>, feet.</summary>
    private const double LongPushPastFt = 150.0;

    /// <summary>The spacing of the parallel lane the other aircraft stands on, feet.</summary>
    private const double ParallelLaneFt = 140.0;

    /// <summary>How far behind abeam the one on the parallel lane stands, feet.</summary>
    private const double SlightlyBehindFt = 30.0;

    /// <summary>The one pushed round a corner starts between this far and <see cref="FarShortOfCornerFt"/> short of it, feet.</summary>
    private const double ShortOfCornerFt = 100.0;

    /// <summary>The farthest the one pushed round a corner starts short of it, so the one beside stays within the push buffer, feet.</summary>
    private const double FarShortOfCornerFt = 180.0;

    /// <summary>How far to the side of the first push direction the aircraft round the corner stands, feet.</summary>
    private const double RoundCornerSideFt = 100.0;

    /// <summary>Reference points this far apart put two C172s' wingtips 10 to 25 ft apart, feet.</summary>
    private const double WingtipPairSideFt = 54.0;

    /// <summary>How far back along the push the second small aircraft stands, feet.</summary>
    private const double WingtipPairBehindFt = 10.0;

    /// <summary>The one to be pushed stands short of the crossing taxiway: a C172's push from here moves about 100 ft, feet.</summary>
    private const double ShortPushPastFt = -250.0;

    /// <summary>Just inside the conflict detector's push buffer, feet between reference points.</summary>
    private const double JustInsideBufferFt = 195.0;

    /// <summary>A B77W this far behind a B738 is well past the push buffer, feet between reference points.</summary>
    private const double FarBehindBigFt = 500.0;

    /// <summary>A B77W this far behind another is past the end of <see cref="LongPush"/>, feet between reference points.</summary>
    private const double BeyondThePushFt = 1900.0;

    /// <summary>How far from the push buffer the detector's stop may leave the tow as it brakes, feet.</summary>
    private const double StopSlackFt = 15.0;

    /// <summary>How far behind abeam the one inside the floor from the start stands, feet.</summary>
    private const double JustBehindAbeamFt = 1.0;

    /// <summary>The room between the outlines of the one to be pushed and one held beside it, inside a small pair's floor, feet.</summary>
    private const double HeldBesideGapFt = 4.0;

    /// <summary>How many steps to the side bring the two outlines to the gap a row asks for.</summary>
    private const int GapPasses = 20;

    /// <summary>How near the staged gap must come to the one asked for, feet.</summary>
    private const double GapToleranceFt = 0.05;

    /// <summary>What the aircraft of a refused row is.</summary>
    public enum Refused
    {
        /// <summary>A follower that had a taxi route before its follow.</summary>
        FollowerWithStaleRoute,

        /// <summary>A routed aircraft just past the push buffer.</summary>
        RoutedJustPastBuffer,

        /// <summary>A small aircraft stopped with no phase wingtip to wingtip.</summary>
        Wingtips,

        /// <summary>A small aircraft stopped with no phase on the push line, inside the push buffer.</summary>
        NoPhaseBehind,
    }

    /// <summary>What the aircraft that stands inside the pair's floor from the start is doing.</summary>
    public enum Inside
    {
        /// <summary>Cleared to taxi through the one to be pushed, not yet rolling.</summary>
        Taxi,

        /// <summary>Told to follow the one to be pushed, not yet rolling.</summary>
        Follower,

        /// <summary>Stopped with no phase.</summary>
        NoPhase,
    }

    /// <summary>
    /// The aircraft beside, the feet between the two outlines, and whether its nose points at the one to be pushed rather than along
    /// it. Every gap is inside a small pair's floor, and the push comes no closer than it.
    /// </summary>
    public static TheoryData<Inside, double, bool> InsideTheFloor =>
        new()
        {
            { Inside.Taxi, 3.5, false },
            { Inside.Taxi, 4.0, false },
            { Inside.Taxi, 7.9, false },
            { Inside.Taxi, 8.0, false },
            { Inside.Taxi, 3.5, true },
            { Inside.Taxi, 4.0, true },
            { Inside.Taxi, 7.9, true },
            { Inside.Taxi, 8.0, true },
            { Inside.Follower, 4.0, false },
            { Inside.NoPhase, 4.0, false },
        };

    [Theory]
    [InlineData(Refused.FollowerWithStaleRoute)]
    [InlineData(Refused.RoutedJustPastBuffer)]
    [InlineData(Refused.NoPhaseBehind)]
    public void Pushp_AgainstAWaitingAircraft_IsRefused(Refused row)
    {
        if (PushedHeldAlone("C172") is not { } alone)
        {
            return;
        }

        Meeting meeting = WithRow(alone, row);

        CommandResult result = Send(meeting, Pushed, SfoA.Push);

        Assert.False(result.Success, result.Message);
        Assert.Equal($"Unable, {Follower} is close behind", result.Message);
    }

    /// <summary>The same stagings with the push installed all the same: the detector holds the tow where it stands.</summary>
    [Theory]
    [InlineData(Refused.FollowerWithStaleRoute)]
    [InlineData(Refused.RoutedJustPastBuffer)]
    [InlineData(Refused.Wingtips)]
    [InlineData(Refused.NoPhaseBehind)]
    public void Pushp_InstalledAnyway_TheDetectorHoldsTheTow(Refused row)
    {
        if (PushedHeldAlone("C172") is not { } alone)
        {
            return;
        }

        LatLon start = alone.Pushed.Position;
        Assert.True(Send(alone, Pushed, SfoA.Push).Success);
        Meeting meeting = WithRow(alone, row);

        for (int second = 0; second < TugWatchSeconds; second++)
        {
            Tick(meeting);
        }

        output.WriteLine($"moved {DistanceFt(start, meeting.Pushed.Position):F1} ft; {Describe(meeting)}");
        Assert.True(DistanceFt(start, meeting.Pushed.Position) <= MovedFt, "the detector let the tow move");
    }

    /// <summary>A small aircraft stopped wingtip to wingtip is refused, or the tow moves past it without touching.</summary>
    [Fact]
    public void Pushp_WingtipToWingtipWithNoPhase_IsRefusedOrMoves()
    {
        if (PushedHeldAlone("C172") is not { } alone)
        {
            return;
        }

        Meeting meeting = WithRow(alone, Refused.Wingtips);

        CommandResult result = Send(meeting, Pushed, SfoA.Push);

        if (result.Success)
        {
            AssertTugMovesItClear(meeting);
        }
    }

    /// <summary>One already inside the pair's floor holds the tow though the push comes no closer to it, so the push is refused.</summary>
    [Theory]
    [MemberData(nameof(InsideTheFloor))]
    public void Pushp_InsideTheFloorFromTheStart_IsRefused(Inside inside, double gapFt, bool noseToward)
    {
        if (PushedHeldAlone("C172") is not { } alone)
        {
            return;
        }

        Meeting meeting = WithOneInsideTheFloor(alone, inside, gapFt, noseToward);

        CommandResult result = Send(meeting, Pushed, SfoA.Push);

        Assert.False(result.Success, result.Message);
        Assert.Equal($"Unable, {Follower} is close behind", result.Message);
    }

    /// <summary>The same stagings with the push installed all the same: the detector holds the tow where it stands.</summary>
    [Theory]
    [MemberData(nameof(InsideTheFloor))]
    public void Pushp_InsideTheFloorInstalledAnyway_TheDetectorHoldsTheTow(Inside inside, double gapFt, bool noseToward)
    {
        if (PushedHeldAlone("C172") is not { } alone)
        {
            return;
        }

        LatLon start = alone.Pushed.Position;
        Assert.True(Send(alone, Pushed, SfoA.Push).Success);
        Meeting meeting = WithOneInsideTheFloor(alone, inside, gapFt, noseToward);

        for (int second = 0; second < TugWatchSeconds; second++)
        {
            Tick(meeting);
        }

        output.WriteLine($"moved {DistanceFt(start, meeting.Pushed.Position):F1} ft; {Describe(meeting)}");
        Assert.True(DistanceFt(start, meeting.Pushed.Position) <= MovedFt, "the detector let the tow move");
    }

    /// <summary>One at rest inside the floor from the start is passed: the tow's own floor starts from the room there is.</summary>
    [Fact]
    public void Pushp_HeldInsideTheFloorFromTheStart_IsAcceptedAndMoves()
    {
        if (PushedHeldAlone("C172") is not { } alone)
        {
            return;
        }

        Meeting meeting = WithOneInsideTheFloor(alone, Inside.Taxi, HeldBesideGapFt, noseToward: false);
        Assert.True(Send(meeting, Follower, "HOLD").Success);

        CommandResult result = Send(meeting, Pushed, SfoA.Push);

        Assert.True(result.Success, result.Message);
        AssertTugMovesItClear(meeting);
    }

    /// <summary>A B738 on a parallel lane, routed and not held, is no obstacle: the push is accepted and the tow moves past.</summary>
    [Fact]
    public void Pushp_RoutedOnAParallelLane_IsAcceptedAndMoves()
    {
        if (PushedHeldAlone("B738") is not { } alone)
        {
            return;
        }

        AircraftState other = SpawnAlong(alone.Ground, Follower, "B738", ("B", "M", "G"));
        var meeting = new Meeting(alone.Ground, alone.Pushed, other);
        Assert.True(Send(meeting, Follower, "TAXI B G").Success);
        meeting.Partner.Position = Beside(alone.Pushed, SlightlyBehindFt, ParallelLaneFt);
        output.WriteLine($"{DistanceFt(alone.Pushed.Position, meeting.Partner.Position):F0} ft between; {Describe(meeting)}");

        CommandResult result = Send(meeting, Pushed, SfoA.Push);

        Assert.True(result.Success, result.Message);
        AssertTugMovesItClear(meeting);
    }

    /// <summary>An aircraft round the corner the push turns, clear of the first push direction, lets the tow move part of the way.</summary>
    [Fact]
    public void Pushp_NoPhaseRoundTheCorner_IsAcceptedAndNamed()
    {
        if (Build("SFO") is not { } ground)
        {
            return;
        }

        GroundNode junction = Junction(ground.Layout, "A", "H");
        GroundNode from = ground
            .Layout.GetNodesOnTaxiway("H")
            .Where(n => DistanceFt(n.Position, junction.Position) is > ShortOfCornerFt and < FarShortOfCornerFt)
            .MinBy(n => DistanceFt(n.Position, junction.Position))!;
        var away = new TrueHeading(GeoMath.BearingTo(junction.Position, from.Position));
        AircraftState pushed = SfoGroundHarness.SpawnAt(ground, Pushed, "C172", (from, away), new HoldingInPositionPhase());
        LatLon back = GeoMath.ProjectPoint(pushed.Position, away.ToReciprocal(), DistanceFt(from.Position, junction.Position) / GeoMath.FeetPerNm);
        var side = new TrueHeading(away.ToReciprocal().Degrees + 90.0);
        AircraftState other = SfoGroundHarness.SpawnAt(ground, Follower, "C172", (junction, away), new HoldingInPositionPhase());
        other.Position = GeoMath.ProjectPoint(back, side, RoundCornerSideFt / GeoMath.FeetPerNm);
        other.Phases = null;
        var meeting = new Meeting(ground, pushed, other);
        output.WriteLine($"{DistanceFt(pushed.Position, other.Position):F0} ft between; {Describe(meeting)}");

        CommandResult result = Send(meeting, Pushed, "PUSHP A M N");

        Assert.True(result.Success, result.Message);
        Assert.Contains($"(holds short of {Follower})", result.Message ?? "", StringComparison.Ordinal);
        AssertTugMovesItClear(meeting);
    }

    /// <summary>
    /// A stopped taxi routed through the one to be pushed, whose way a short push never fouls: the detector holds the taxi, not the
    /// tow, so the push is accepted and the tow completes.
    /// </summary>
    [Fact]
    public void Pushp_ShortOfARoutedTaxi_IsAcceptedAndCompletes()
    {
        if (PushedHeldAlone("C172", ShortPushPastFt) is not { } alone)
        {
            return;
        }

        Meeting meeting = WithOtherBehind(alone, "C172", JustInsideBufferFt);
        Assert.True(Send(meeting, Follower, "TAXI A G").Success);

        CommandResult result = Send(meeting, Pushed, SfoA.Push);

        Assert.True(result.Success, result.Message);
        AssertTugMovesItClear(meeting);
        Assert.IsType<HoldingAfterPushbackPhase>(meeting.Pushed.Phases?.CurrentPhase);
    }

    /// <summary>The same place with the one behind following the one to be pushed: the detector stops the tow for a follower.</summary>
    [Fact]
    public void Pushp_ShortOfAFollower_IsRefused()
    {
        if (PushedHeldAlone("C172", ShortPushPastFt) is not { } alone)
        {
            return;
        }

        Meeting meeting = WithFollowerBehind(alone);

        CommandResult result = Send(meeting, Pushed, SfoA.Push);

        Assert.False(result.Success, result.Message);
        Assert.Equal($"Unable, {Follower} is close behind", result.Message);
    }

    /// <summary>The short push installed ahead of the follower all the same: the detector holds the tow where it stands.</summary>
    [Fact]
    public void Pushp_ShortOfAFollowerInstalledAnyway_TheDetectorHoldsTheTow()
    {
        if (PushedHeldAlone("C172", ShortPushPastFt) is not { } alone)
        {
            return;
        }

        LatLon start = alone.Pushed.Position;
        Assert.True(Send(alone, Pushed, SfoA.Push).Success);
        Meeting meeting = WithFollowerBehind(alone);

        for (int second = 0; second < TugWatchSeconds; second++)
        {
            Tick(meeting);
        }

        output.WriteLine($"moved {DistanceFt(start, meeting.Pushed.Position):F1} ft; {Describe(meeting)}");
        Assert.True(DistanceFt(start, meeting.Pushed.Position) <= MovedFt, "the detector let the tow move");
    }

    /// <summary>The same routed taxi, and a push long enough to run into it.</summary>
    [Fact]
    public void Pushp_LongEnoughToFoulARoutedTaxi_IsRefused()
    {
        if (PushedHeldAlone("C172") is not { } alone)
        {
            return;
        }

        Meeting meeting = WithOtherBehind(alone, "C172", JustInsideBufferFt);
        Assert.True(Send(meeting, Follower, "TAXI A G").Success);

        CommandResult result = Send(meeting, Pushed, SfoA.Push);

        Assert.False(result.Success, result.Message);
        Assert.Equal($"Unable, {Follower} is close behind", result.Message);
    }

    /// <summary>
    /// A B77W far behind a B738, whose outlines meet only inside the detector's push buffer: the push is accepted and names it, and
    /// the detector stops the tow at the buffer.
    /// </summary>
    [Fact]
    public void Pushp_LongPairMeetingInsideTheBuffer_IsAcceptedAndStopsThere()
    {
        if (PushedHeldAlone("B738") is not { } alone)
        {
            return;
        }

        Meeting meeting = WithOtherBehind(alone, "B77W", FarBehindBigFt);
        Assert.True(Send(meeting, Follower, "TAXI A G").Success);

        CommandResult result = Send(meeting, Pushed, SfoA.Push);

        Assert.True(result.Success, result.Message);
        Assert.Contains($"(holds short of {Follower})", result.Message ?? "", StringComparison.Ordinal);
        AssertTugMovesItClear(meeting);
        double apartFt = DistanceFt(meeting.Pushed.Position, meeting.Partner.Position);
        output.WriteLine($"{apartFt:F1} ft between at rest");
        Assert.InRange(apartFt, GroundConflictDetector.PushbackBufferFt - StopSlackFt, GroundConflictDetector.PushbackBufferFt + StopSlackFt);
    }

    /// <summary>Two B77Ws whose outlines meet farther apart than the buffer, so nothing would stop the tow short of the other.</summary>
    [Fact]
    public void Pushp_LongPairMeetingPastTheBuffer_IsRefused()
    {
        if (PushedHeldAlone("B77W", LongPushPastFt) is not { } alone)
        {
            return;
        }

        Meeting meeting = WithOtherBehind(alone, "B77W", LongPairBehindFt);
        Assert.True(Send(meeting, Follower, "TAXI A G").Success);

        CommandResult result = Send(meeting, Pushed, LongPush);

        Assert.False(result.Success, result.Message);
        Assert.Equal($"Unable, {Follower} is close behind", result.Message);
    }

    /// <summary>Two B77Ws so far apart that the planned push ends before the two would meet.</summary>
    [Fact]
    public void Pushp_LongPairPastTheEndOfThePush_IsAcceptedAndNeverTouches()
    {
        if (PushedHeldAlone("B77W", LongPushPastFt) is not { } alone)
        {
            return;
        }

        Meeting meeting = WithOtherBehind(alone, "B77W", BeyondThePushFt);
        Assert.True(Send(meeting, Follower, "TAXI A G").Success);

        CommandResult result = Send(meeting, Pushed, LongPush);

        Assert.True(result.Success, result.Message);
        AssertTugMovesItClear(meeting);
    }

    private Meeting WithFollowerBehind(Meeting alone)
    {
        Meeting meeting = WithOtherBehind(alone, "C172", JustInsideBufferFt);
        Assert.True(Send(meeting, Follower, $"FOLLOWG {Pushed}").Success);
        output.WriteLine($"{DistanceFt(alone.Pushed.Position, meeting.Partner.Position):F0} ft between; {Describe(meeting)}");
        return meeting;
    }

    /// <summary>A C172 just behind abeam, <paramref name="gapFt"/> between the two outlines, doing <paramref name="inside"/>.</summary>
    private Meeting WithOneInsideTheFloor(Meeting alone, Inside inside, double gapFt, bool noseToward)
    {
        AircraftState pushed = alone.Pushed;
        Meeting meeting = WithOtherBehind(alone, "C172", JustInsideBufferFt);
        AircraftState other = meeting.Partner;
        if (inside == Inside.NoPhase)
        {
            other.Phases = null;
        }
        else
        {
            Assert.True(Send(meeting, Follower, inside == Inside.Taxi ? "TAXI A G" : $"FOLLOWG {Pushed}").Success);
        }

        if (noseToward)
        {
            other.TrueHeading = new TrueHeading(pushed.TrueHeading.Degrees - 90.0);
        }

        // The outlines' gap closes foot for foot with the step to the side, so each pass takes off what is left over.
        double sideFt = JustInsideBufferFt;
        for (int pass = 0; pass < GapPasses; pass++)
        {
            other.Position = Beside(pushed, JustBehindAbeamFt, sideFt);
            sideFt -= ClearanceFt(meeting) - gapFt;
        }

        output.WriteLine($"{sideFt:F1} ft to the side; {Describe(meeting)}");
        Assert.Equal(gapFt, ClearanceFt(meeting), GapToleranceFt);
        return meeting;
    }

    private Meeting WithRow(Meeting alone, Refused row)
    {
        AircraftState pushed = alone.Pushed;
        if (row == Refused.NoPhaseBehind)
        {
            Meeting behind = WithOtherBehind(alone, "C172", JustInsideBufferFt);
            behind.Partner.Phases = null;
            output.WriteLine($"{DistanceFt(pushed.Position, behind.Partner.Position):F0} ft between; {Describe(behind)}");
            return behind;
        }

        if (row == Refused.Wingtips)
        {
            Meeting beside = WithOtherBehind(alone, "C172", WingtipPairBehindFt);
            beside.Partner.Position = Beside(pushed, WingtipPairBehindFt, WingtipPairSideFt);
            beside.Partner.Phases = null;
            output.WriteLine($"{ClearanceFt(beside):F1} ft wingtip to wingtip; {Describe(beside)}");
            return beside;
        }

        bool follows = row == Refused.FollowerWithStaleRoute;
        Meeting meeting = WithOtherBehind(alone, "C172", follows ? StaleRouteBehindFt : JustPastBufferFt);
        Assert.True(Send(meeting, Follower, follows ? "TAXI A H" : "TAXI A G").Success);
        if (follows)
        {
            Assert.True(Send(meeting, Follower, $"FOLLOWG {Pushed}").Success);
        }

        output.WriteLine($"{DistanceFt(pushed.Position, meeting.Partner.Position):F0} ft between; {Describe(meeting)}");
        return meeting;
    }

    /// <summary>Another aircraft of <paramref name="type"/> stood <paramref name="behindFt"/> behind, holding in position.</summary>
    private static Meeting WithOtherBehind(Meeting alone, string type, double behindFt)
    {
        AircraftState pushed = alone.Pushed;
        GroundNode crossing = Junction(alone.Ground.Layout, "A", "H");
        AircraftState other = SfoGroundHarness.SpawnAt(alone.Ground, Follower, type, (crossing, pushed.TrueHeading), new HoldingInPositionPhase());
        other.Position = Beside(pushed, behindFt, 0.0);
        return new Meeting(alone.Ground, pushed, other);
    }

    private static LatLon Beside(AircraftState pushed, double behindFt, double sideFt)
    {
        LatLon behind = GeoMath.ProjectPoint(pushed.Position, pushed.TrueHeading.ToReciprocal(), behindFt / GeoMath.FeetPerNm);
        return GeoMath.ProjectPoint(behind, new TrueHeading(pushed.TrueHeading.Degrees + 90.0), sideFt / GeoMath.FeetPerNm);
    }

    /// <summary>The tug moves the aircraft, and the two outlines never meet while it does.</summary>
    private void AssertTugMovesItClear(Meeting meeting)
    {
        LatLon start = meeting.Pushed.Position;
        double closestFt = ClearanceFt(meeting);
        for (int second = 0; second < TugWatchSeconds; second++)
        {
            Tick(meeting);
            closestFt = Math.Min(closestFt, ClearanceFt(meeting));
        }

        output.WriteLine($"moved {DistanceFt(start, meeting.Pushed.Position):F0} ft, closest {closestFt:F1} ft; {Describe(meeting)}");
        Assert.True(DistanceFt(start, meeting.Pushed.Position) > MovedFt, "the tug never moved the aircraft");
        Assert.True(closestFt > 0.0, "the two touched");
    }
}
