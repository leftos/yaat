using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Runways;

/// <summary>What one aircraft ahead means for a landing: it closes the gate, or it is traffic the arrival is told about.</summary>
/// <param name="AircraftId">The aircraft ahead.</param>
/// <param name="Block">The block it makes; null when the gate is open on it.</param>
/// <param name="GoneSeconds">Seconds until it is out of the way, on an open gate; null with a block.</param>
internal sealed record LandingAnswer(string AircraftId, GateBlock? Block, double? GoneSeconds);

/// <summary>
/// Whether an arrival has its separation from each aircraft ahead by the time it reaches the landing threshold at its present ground speed.
/// With that time not known, only an aircraft that is out of the way already leaves the gate open.
/// </summary>
internal static class LandingTraffic
{
    /// <summary>The paragraph for an arrival behind one that lands, and for an aircraft on the runway or not clear of it.</summary>
    public const string LandingRule = "3-10-3.a.1";

    /// <summary>The paragraph for an arrival behind a departure.</summary>
    private const string DepartureRule = "3-10-3.a.2";

    /// <summary>The paragraph for an aircraft in position with no safety logic to rely on.</summary>
    private const string InPositionRule = "3-10-5.e.1";

    /// <summary>What <paramref name="leader"/> means for the landing.</summary>
    /// <param name="leader">The other aircraft.</param>
    /// <param name="question">The arrival and the time.</param>
    /// <returns>The answer; null when it is not ahead, or has gone.</returns>
    public static LandingAnswer? Behind(LandingLeader leader, LandingQuestion question) =>
        leader switch
        {
            LandingLeader.ClearedDeparture cleared => BehindCleared(cleared, question),
            LandingLeader.RollingDeparture rolling => BehindRolling(rolling, question),
            LandingLeader.ArrivalAhead arrival => IsAhead(arrival, question.Follower) ? BehindArrival(arrival, question.Follower) : null,
            LandingLeader.InPosition => Closed(GateBlockKind.LineUpOperation, leader.AircraftId, InPositionRule, null),
            _ => throw new ArgumentOutOfRangeException(nameof(leader), leader, "Not a defined LandingLeader kind"),
        };

    /// <summary>What an aircraft on the surface of the runway means for the landing.</summary>
    /// <param name="use">The other aircraft's use of the runway.</param>
    /// <param name="question">The arrival and the time.</param>
    /// <returns>The answer.</returns>
    public static LandingAnswer Behind(SurfaceUse use, LandingQuestion question) =>
        use.Kind switch
        {
            SurfaceUseKind.LiningUp => Closed(GateBlockKind.LineUpOperation, use.AircraftId, InPositionRule, null),
            SurfaceUseKind.LanderOnPavement => BehindLander(use, GateBlockKind.RunwayOccupied, question),
            SurfaceUseKind.LanderOffPavement => BehindLander(use, GateBlockKind.RunwayFouled, question),
            SurfaceUseKind.OnSurface => Closed(GateBlockKind.RunwayOccupied, use.AircraftId, LandingRule, null),
            SurfaceUseKind.Fouling => Closed(GateBlockKind.RunwayFouled, use.AircraftId, LandingRule, null),
            SurfaceUseKind.Crossing => new LandingAnswer(use.AircraftId, SurfaceBlocks.CrossingBlock(use.AircraftId), null),
            _ => throw new ArgumentOutOfRangeException(nameof(use), use.Kind, "Not a defined SurfaceUseKind value"),
        };

    /// <summary>
    /// A departure that has not begun to roll may yet be held up, so its block has no opening time. Past its latest roll start nothing says
    /// when it rolls. A super or heavy still moving has its takeoff clearance already, which is what 3-9-6.c makes wait.
    /// </summary>
    private static LandingAnswer BehindCleared(LandingLeader.ClearedDeparture cleared, LandingQuestion question)
    {
        DepartureRow departure = cleared.Departure;
        double? rollsIn = ArrivalSpacing.LatestRollStart(departure, question.LagSeconds) - cleared.SecondsSinceCleared;
        bool mayNotRollYet = departure.HeldForRelease || departure.CrossingLeft || (rollsIn <= 0);
        double? separatedIn = rollsIn + departure.SeparationAfterRoll.For(question.Follower.Category);
        return !mayNotRollYet && (separatedIn + TakeoffTiming.NextArrivalSpareSeconds <= question.Follower.SecondsToThreshold)
            ? new LandingAnswer(departure.AircraftId, null, separatedIn)
            : Closed(GateBlockKind.PrecedingDeparture, departure.AircraftId, DepartureRule, null);
    }

    private static LandingAnswer? BehindRolling(LandingLeader.RollingDeparture departure, LandingQuestion question)
    {
        if (departure.SeparationSeconds <= 0)
        {
            return null;
        }

        return departure.SeparationSeconds + TakeoffTiming.NextArrivalSpareSeconds <= question.Follower.SecondsToThreshold
            ? new LandingAnswer(departure.AircraftId, null, departure.SeparationSeconds)
            : Closed(GateBlockKind.PrecedingDeparture, departure.AircraftId, DepartureRule, question.NowSeconds + departure.SeparationSeconds);
    }

    private static LandingAnswer BehindLander(SurfaceUse lander, GateBlockKind kind, LandingQuestion question) =>
        lander.ClearSeconds + TakeoffTiming.PrecedingTrafficSpareSeconds <= question.Follower.SecondsToThreshold
            ? new LandingAnswer(lander.AircraftId, null, lander.ClearSeconds)
            : Closed(kind, lander.AircraftId, LandingRule, question.NowSeconds + lander.ClearSeconds);

    /// <summary>It has no opening time: until it has landed nothing says that it will.</summary>
    private static LandingAnswer BehindArrival(LandingLeader.ArrivalAhead arrival, LandingRow follower) =>
        arrival is { ClearedToLand: true, WillNotLandFullStop: false }
        && (arrival.LatestSeconds + arrival.LandingIntervalSeconds <= follower.SecondsToThreshold)
            ? new LandingAnswer(arrival.AircraftId, null, arrival.LatestSeconds + arrival.LandingIntervalSeconds)
            : Closed(GateBlockKind.Arrival, arrival.AircraftId, LandingRule, null);

    /// <summary>
    /// Whether the other arrival may be first: its path is shorter or its time is less, or it cannot be compared. A slow aircraft on a short
    /// path and a fast one on a long path are so ahead of each other. Of two level in both, the lower id is ahead.
    /// </summary>
    private static bool IsAhead(LandingLeader.ArrivalAhead arrival, LandingRow follower)
    {
        if (
            (arrival is not { DistanceNm: { } distanceNm, SecondsToThreshold: { } seconds })
            || (follower is not { DistanceNm: { } followerNm, SecondsToThreshold: { } followerSeconds })
            || (distanceNm < followerNm)
            || (seconds < followerSeconds)
        )
        {
            return true;
        }

        bool level = (distanceNm <= followerNm) && (seconds <= followerSeconds);
        return level && (string.CompareOrdinal(arrival.AircraftId, follower.AircraftId) < 0);
    }

    private static LandingAnswer Closed(GateBlockKind kind, string aircraftId, string rule, double? opensAtSeconds) =>
        new(aircraftId, new GateBlock(kind, aircraftId, rule, opensAtSeconds), null);
}
