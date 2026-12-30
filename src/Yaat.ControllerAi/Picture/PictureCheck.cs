using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Runways;

namespace Yaat.ControllerAi.Picture;

/// <summary>Refuses a malformed picture: the core never repairs its input.</summary>
internal static class PictureCheck
{
    /// <summary>
    /// Checks that the picture's lists are sorted by id, ordinal, with no id twice, that every aircraft's field is in the picture,
    /// that a place has a bar exactly when it is a hold short, that every route is sound, and that what is given of the rest is finite and
    /// in order.
    /// </summary>
    /// <param name="picture">The picture.</param>
    /// <exception cref="ArgumentException">
    /// A list is unsorted or repeats an id, a field is missing, or a place or a route contradicts itself.
    /// </exception>
    public static void Check(TrafficPicture picture)
    {
        CheckIds(nameof(TrafficPicture.Aircraft), picture.Aircraft.Select(aircraft => aircraft.Id));
        CheckIds(nameof(TrafficPicture.Positions), picture.Positions.Select(position => position.Id));
        CheckIds(nameof(TrafficPicture.Fields), picture.Fields.Select(field => field.Id));
        CheckNumber(nameof(TrafficPicture.ReactionSeconds), picture.ReactionSeconds);
        var fieldIds = picture.Fields.Select(field => field.Id).ToHashSet(StringComparer.Ordinal);
        foreach (AircraftPicture aircraft in picture.Aircraft)
        {
            CheckField(aircraft, fieldIds);
            CheckPlace(aircraft.Id, aircraft.Place);
            CheckNumbers(aircraft);
            CheckAsk(aircraft);
            CheckGivenTogether(aircraft);
            CheckHeldUp(aircraft);
            if (aircraft.Route is { } route)
            {
                CheckLegs(aircraft.Id, route);
                CheckBars(aircraft.Id, route);
                CheckNumbers(aircraft.Id, route);
            }
        }
    }

    /// <summary>Checks that the runway's users are sorted by aircraft id, ordinal, with no aircraft twice.</summary>
    /// <param name="runway">The runway.</param>
    /// <exception cref="ArgumentException">The users are unsorted or repeat an aircraft.</exception>
    public static void Check(RunwayPicture runway) =>
        CheckIds($"{nameof(RunwayPicture.Users)} of runway {runway.Id}", runway.Users.Select(user => user.AircraftId));

    /// <summary>
    /// Checks that the question's lists are sorted by aircraft id, ordinal, with no aircraft twice in one, that no leader and no row of
    /// crossing traffic is the departure itself, and that its numbers are finite.
    /// </summary>
    /// <param name="question">The question.</param>
    /// <exception cref="ArgumentException">
    /// A list is unsorted or repeats an aircraft, a leader or a row of crossing traffic is the departure itself, or a number is not finite.
    /// </exception>
    public static void Check(TakeoffQuestion question)
    {
        TakeoffRunway runway = question.Runway;
        CheckIds($"{nameof(TakeoffRunway.Arrivals)} to runway {runway.End}", runway.Arrivals.Select(arrival => arrival.AircraftId));
        CheckIds($"{nameof(TakeoffRunway.Surface)} of runway {runway.End}", runway.Surface.Select(use => use.AircraftId));
        CheckIds($"{nameof(TakeoffRunway.CrossingClaimants)} of runway {runway.End}", runway.CrossingClaimants);
        CheckLeaders(question);
        CheckCrossing(question);
        CheckNumber(nameof(TakeoffQuestion.NowSeconds), question.NowSeconds);
        CheckNumber(nameof(TakeoffQuestion.LagSeconds), question.LagSeconds);
        CheckNumber($"{nameof(TakeoffRunway.ArrivalCutoffNm)} of runway {runway.End}", runway.ArrivalCutoffNm);
        CheckNumbers(question.Departure);
        foreach (ArrivalRow arrival in runway.Arrivals)
        {
            CheckNumber($"{nameof(ArrivalRow.EarliestSeconds)} of {arrival.AircraftId}", arrival.EarliestSeconds);
            CheckNumber($"{nameof(ArrivalRow.DistanceNm)} of {arrival.AircraftId}", arrival.DistanceNm);
        }

        foreach (SurfaceUse use in runway.Surface)
        {
            CheckNumber($"{nameof(SurfaceUse.ClearSeconds)} of {use.AircraftId}", use.ClearSeconds);
        }
    }

    /// <summary>
    /// Checks that the question's lists are sorted by aircraft id, ordinal, with no aircraft twice in one, that the arrival is in none of
    /// them and no aircraft ahead is on the surface as well, that no cleared departure is in position and done lining up, that its numbers are
    /// finite, and that no distance or wait is negative.
    /// </summary>
    /// <param name="question">The question.</param>
    /// <exception cref="ArgumentException">
    /// A list is unsorted, repeats an aircraft or holds the arrival itself, an aircraft is both ahead and on the surface, a cleared departure
    /// is in position and done lining up, or a number is not finite or is negative where it cannot be.
    /// </exception>
    public static void Check(LandingQuestion question)
    {
        CheckLandingIds(question);
        CheckNumber(nameof(LandingQuestion.NowSeconds), question.NowSeconds);
        CheckNotNegative(nameof(LandingQuestion.LagSeconds), question.LagSeconds);
        string follower = question.Follower.AircraftId;
        CheckNotNegative($"{nameof(LandingRow.SecondsToThreshold)} of {follower}", question.Follower.SecondsToThreshold);
        CheckNotNegative($"{nameof(LandingRow.DistanceNm)} of {follower}", question.Follower.DistanceNm);
        foreach (LandingLeader leader in question.Ahead)
        {
            CheckNumbers(leader);
        }

        foreach (SurfaceUse use in question.Surface)
        {
            CheckNotNegative($"{nameof(SurfaceUse.ClearSeconds)} of {use.AircraftId}", use.ClearSeconds);
        }

        foreach (LeaderRow row in question.Opposite)
        {
            CheckNumber($"{nameof(LeaderSpacing.DistanceSeconds)} of {row.AircraftId}", row.Ahead?.DistanceSeconds);
            CheckNumbers(row.Wake);
            CheckNotNegative($"{nameof(LeaderWake.Awaited)} centreline spacing of {row.AircraftId}", row.Wake.Awaited?.CentrelineFt);
            CheckNotNegative(
                $"{nameof(LeaderWake.AwaitedFromOtherEnd)} centreline spacing of {row.AircraftId}",
                row.Wake.AwaitedFromOtherEnd?.CentrelineFt
            );
            CheckNotNegative($"{nameof(LeaderWake.Departed)} centreline spacing of {row.AircraftId}", row.Wake.Departed?.Runway.CentrelineFt);
        }
    }

    /// <summary>Checks that the aircraft a runway may be claimed by are sorted by id, ordinal, each once, and their distances finite.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <exception cref="ArgumentException">They are unsorted or repeat one, or a distance is not finite.</exception>
    public static void Check(IReadOnlyList<ClaimRow> aircraft)
    {
        CheckIds("The list of aircraft that may claim a runway", aircraft.Select(row => row.AircraftId));
        foreach (ClaimRow row in aircraft)
        {
            CheckNumbers(row);
        }
    }

    /// <summary>
    /// Checks that each list of the crossing is sorted by aircraft id, ordinal, with no aircraft twice in one, and that its distances are
    /// finite. The runway's users are checked where they are judged.
    /// </summary>
    /// <param name="check">The crossing.</param>
    /// <exception cref="ArgumentException">A list is unsorted or repeats an aircraft, or a distance is not finite.</exception>
    public static void Check(CrossingCheck check)
    {
        CheckNumber(nameof(CrossingCheck.CrosserToBarFt), check.CrosserToBarFt);
        CheckIds(nameof(CrossingCheck.WaitingOnCrosser), check.WaitingOnCrosser);
        CheckIds(nameof(CrossingCheck.Holders), check.Holders.Select(holder => holder.AircraftId));
        foreach (TakeoffHolder holder in check.Holders)
        {
            CheckNumber($"{nameof(TakeoffHolder.ToCrossersBarFt)} of {holder.AircraftId}", holder.ToCrossersBarFt);
        }

        foreach (OtherTakeoffRunway runway in check.OtherRunways)
        {
            CheckIds(nameof(OtherTakeoffRunway.Others), runway.Others.Select(other => other.Claim.AircraftId));
            foreach (Claimant other in runway.Others)
            {
                CheckClaimant(other);
            }
        }
    }

    private static void CheckClaimant(Claimant claimant)
    {
        string id = claimant.Claim.AircraftId;
        CheckNumbers(claimant.Claim);
        CheckNumber($"{nameof(Claimant.ToCrossersBarFt)} of {id}", claimant.ToCrossersBarFt);
        CheckNumber($"{nameof(OwnBar.ToItFt)} of {id}", claimant.OwnBar?.ToItFt);
        CheckIds($"{nameof(OwnBar.HeldBy)} of {id}", claimant.OwnBar?.HeldBy ?? []);
    }

    private static void CheckNumbers(ClaimRow row)
    {
        CheckNumber($"{nameof(ClaimRow.ClearedBarFt)} of {row.AircraftId}", row.ClearedBarFt);
        CheckNumber($"{nameof(ClaimRow.NextBarFt)} of {row.AircraftId}", row.NextBarFt);
    }

    private static void CheckLeaders(TakeoffQuestion question)
    {
        CheckIds($"{nameof(TakeoffQuestion.Leaders)} on runway {question.Runway.End}", question.Leaders.Select(leader => leader.AircraftId));
        string departure = question.Departure.AircraftId;
        foreach (LeaderRow leader in question.Leaders)
        {
            if (string.Equals(leader.AircraftId, departure, StringComparison.Ordinal))
            {
                throw new ArgumentException($"A leader is the departure '{departure}' itself; give rows for other aircraft only");
            }

            CheckNumber($"{nameof(LeaderSpacing.DistanceSeconds)} of {leader.AircraftId}", leader.Ahead?.DistanceSeconds);
            CheckNumbers(leader.Wake);
        }
    }

    private static void CheckCrossing(TakeoffQuestion question)
    {
        CheckIds($"{nameof(TakeoffQuestion.Crossing)} of runway {question.Runway.End}", question.Crossing.Select(row => row.AircraftId));
        string departure = question.Departure.AircraftId;
        foreach (CrossingTrafficRow row in question.Crossing)
        {
            if (string.Equals(row.AircraftId, departure, StringComparison.Ordinal))
            {
                throw new ArgumentException($"A row of crossing traffic is the departure '{departure}' itself; give rows for other aircraft only");
            }

            CheckNumbers(row);
        }
    }

    private static void CheckNumbers(CrossingTrafficRow row)
    {
        string id = row.AircraftId;
        CheckNumber($"{nameof(CrossingPreceding.ReleasedInSeconds)} of {id}", row.Ahead?.ReleasedInSeconds);
        CheckNumber($"{nameof(CrossingArrival.EarliestSeconds)} of {id}", row.Arrival?.EarliestSeconds);
        CheckNumber($"{nameof(CrossingArrival.ThresholdSeconds)} of {id}", row.Arrival?.ThresholdSeconds);
        CheckNumber($"{nameof(CrossingArrival.ThresholdDistanceNm)} of {id}", row.Arrival?.ThresholdDistanceNm);
        CheckNumber($"{nameof(CrossingArrival.PassAfterRollSeconds)} of {id}", row.Arrival?.PassAfterRollSeconds);
        CheckNumber($"{nameof(CrossingArrival.CutoffNm)} of {id}", row.Arrival?.CutoffNm);
        CheckNumber($"{nameof(CrossingWake.ClockStartedAtSeconds)} of {id}", row.Wake?.ClockStartedAtSeconds);
    }

    private static void CheckNumbers(LeaderWake leader)
    {
        CheckNumber($"{nameof(LeaderWake.Awaited)} centreline spacing of {leader.AircraftId}", leader.Awaited?.CentrelineFt);
        CheckNumber($"{nameof(LeaderWake.AwaitedFromOtherEnd)} centreline spacing of {leader.AircraftId}", leader.AwaitedFromOtherEnd?.CentrelineFt);
        CheckNumber($"{nameof(LeaderWake.Departed)} centreline spacing of {leader.AircraftId}", leader.Departed?.Runway.CentrelineFt);
        CheckNumber($"{nameof(LeaderDeparture.RollStartedAtSeconds)} of {leader.AircraftId}", leader.Departed?.RollStartedAtSeconds);
        CheckNumber($"{nameof(LeaderDeparture.AirborneAtSeconds)} of {leader.AircraftId}", leader.Departed?.AirborneAtSeconds);
    }

    private static void CheckNumbers(DepartureRow departure)
    {
        SeparationAfterRoll separation = departure.SeparationAfterRoll;
        CheckNumber($"{nameof(DepartureRow.SecondsToBar)} of {departure.AircraftId}", departure.SecondsToBar);
        CheckNumber($"{nameof(SeparationAfterRoll.CategoryI)} separation of {departure.AircraftId}", separation.CategoryI);
        CheckNumber($"{nameof(SeparationAfterRoll.CategoryII)} separation of {departure.AircraftId}", separation.CategoryII);
        CheckNumber($"{nameof(SeparationAfterRoll.CategoryIII)} separation of {departure.AircraftId}", separation.CategoryIII);
    }

    private static void CheckNumber(string name, double? value)
    {
        if (value is { } number && !double.IsFinite(number))
        {
            throw new ArgumentException($"{name} is {number}; give a finite number, or null when it is not known");
        }
    }

    private static void CheckLandingIds(LandingQuestion question)
    {
        string follower = question.Follower.AircraftId;
        (string Name, IEnumerable<string> Ids)[] lists =
        [
            (nameof(LandingQuestion.Ahead), question.Ahead.Select(leader => leader.AircraftId)),
            (nameof(LandingQuestion.Surface), question.Surface.Select(use => use.AircraftId)),
            (nameof(LandingQuestion.CrossingClaimants), question.CrossingClaimants),
            (nameof(LandingQuestion.Opposite), question.Opposite.Select(row => row.AircraftId)),
        ];
        foreach ((string name, IEnumerable<string> ids) in lists)
        {
            CheckIds($"{name} on runway {question.RunwayEnd}", ids);
            if (ids.Contains(follower, StringComparer.Ordinal))
            {
                throw new ArgumentException($"{name} on runway {question.RunwayEnd} holds the arrival '{follower}' itself; give other aircraft only");
            }
        }

        if (lists[0].Ids.Intersect(lists[1].Ids, StringComparer.Ordinal).FirstOrDefault() is { } both)
        {
            throw new ArgumentException($"'{both}' is both ahead and on the surface of runway {question.RunwayEnd}; give it one row");
        }
    }

    private static void CheckNumbers(LandingLeader leader)
    {
        string id = leader.AircraftId;
        switch (leader)
        {
            case LandingLeader.ClearedDeparture cleared:
                CheckCleared(cleared);
                break;
            case LandingLeader.RollingDeparture rolling:
                CheckNotNegative($"{nameof(LandingLeader.RollingDeparture.SeparationSeconds)} of {id}", rolling.SeparationSeconds);
                break;
            case LandingLeader.ArrivalAhead arrival:
                CheckNotNegative($"{nameof(LandingLeader.ArrivalAhead.DistanceNm)} of {id}", arrival.DistanceNm);
                CheckNotNegative($"{nameof(LandingLeader.ArrivalAhead.SecondsToThreshold)} of {id}", arrival.SecondsToThreshold);
                CheckNotNegative($"{nameof(LandingLeader.ArrivalAhead.LatestSeconds)} of {id}", arrival.LatestSeconds);
                CheckNotNegative($"{nameof(LandingLeader.ArrivalAhead.LandingIntervalSeconds)} of {id}", arrival.LandingIntervalSeconds);
                break;
            case LandingLeader.InPosition:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(leader), leader, "Not a defined LandingLeader kind");
        }
    }

    private static void CheckCleared(LandingLeader.ClearedDeparture cleared)
    {
        DepartureRow departure = cleared.Departure;
        string id = departure.AircraftId;
        if (departure is { InPosition: true, LiningUp: false })
        {
            throw new ArgumentException(
                $"{id} is in position and not lining up, so it is no {nameof(LandingLeader.ClearedDeparture)}; "
                    + $"give it as {nameof(LandingLeader.InPosition)}"
            );
        }

        CheckNotNegative($"{nameof(LandingLeader.ClearedDeparture.SecondsSinceCleared)} of {id}", cleared.SecondsSinceCleared);
        CheckNotNegative($"{nameof(DepartureRow.SecondsToBar)} of {id}", departure.SecondsToBar);
        CheckNotNegative($"{nameof(SeparationAfterRoll.CategoryI)} separation of {id}", departure.SeparationAfterRoll.CategoryI);
        CheckNotNegative($"{nameof(SeparationAfterRoll.CategoryII)} separation of {id}", departure.SeparationAfterRoll.CategoryII);
        CheckNotNegative($"{nameof(SeparationAfterRoll.CategoryIII)} separation of {id}", departure.SeparationAfterRoll.CategoryIII);
    }

    private static void CheckNotNegative(string name, double? value)
    {
        CheckNumber(name, value);
        if (value < 0)
        {
            throw new ArgumentException($"{name} is {value}; give a number of 0 or more, or null when it is not known");
        }
    }

    private static void CheckField(AircraftPicture aircraft, HashSet<string> fieldIds)
    {
        if ((aircraft.FieldId is { } fieldId) && !fieldIds.Contains(fieldId))
        {
            throw new ArgumentException($"{aircraft.Id} is at field '{fieldId}', which the picture does not hold; add it to the fields");
        }
    }

    private static void CheckPlace(string aircraftId, Place place)
    {
        if ((place.Kind == PlaceKind.HoldingShort) != (place.Bar is not null))
        {
            string bar = (place.Bar is null) ? "no bar" : "a bar";
            throw new ArgumentException($"The place of {aircraftId} is {place.Kind} with {bar}; give a bar to a hold short and to nothing else");
        }
    }

    private static void CheckNumbers(AircraftPicture aircraft)
    {
        CheckNumber($"{nameof(AircraftKind.LengthFt)} of {aircraft.Id}", aircraft.Kind.LengthFt);
        CheckNumber($"{nameof(AircraftKind.WingspanFt)} of {aircraft.Id}", aircraft.Kind.WingspanFt);
        CheckNumber($"{nameof(AircraftKind.TaxiSpeedKts)} of {aircraft.Id}", aircraft.Kind.TaxiSpeedKts);
        CheckNumber($"{nameof(FieldPoint.EastFt)} of {aircraft.Id}", aircraft.Position?.EastFt);
        CheckNumber($"{nameof(FieldPoint.NorthFt)} of {aircraft.Id}", aircraft.Position?.NorthFt);
        CheckNumber($"{nameof(AircraftPicture.Facing)} east of {aircraft.Id}", aircraft.Facing?.East);
        CheckNumber($"{nameof(AircraftPicture.Facing)} north of {aircraft.Id}", aircraft.Facing?.North);
        CheckNearestNode(aircraft);
    }

    // A node no rule has read is not looked up for the check: the lookup is the host's to make only when it is asked for.
    private static void CheckNearestNode(AircraftPicture aircraft)
    {
        if (aircraft.NearestNode is { IsValueCreated: true, Value: { } node })
        {
            CheckNumber($"{nameof(AircraftPicture.NearestNode)} east of {aircraft.Id}", node.Point.EastFt);
            CheckNumber($"{nameof(AircraftPicture.NearestNode)} north of {aircraft.Id}", node.Point.NorthFt);
        }
    }

    private static void CheckAsk(AircraftPicture aircraft)
    {
        CheckNumber($"{nameof(PilotAsk.HeardAtSeconds)} of {aircraft.Id}", aircraft.Ask?.HeardAtSeconds);
        CheckNumber($"{nameof(PilotAsk.FirstAskedAtSeconds)} of {aircraft.Id}", aircraft.Ask?.FirstAskedAtSeconds);
        if ((aircraft.Ask is { } ask) && (ask.FirstAskedAtSeconds > ask.HeardAtSeconds))
        {
            throw new ArgumentException(
                $"{aircraft.Id} first asked at {ask.FirstAskedAtSeconds} s and was heard at {ask.HeardAtSeconds} s; it is heard once it is made"
            );
        }
    }

    private static void CheckNumbers(string aircraftId, FieldRoute route)
    {
        CheckNumber($"{nameof(FieldRoute.StartsInSeconds)} of the route of {aircraftId}", route.StartsInSeconds);
        CheckNumber($"{nameof(FieldRoute.LegLeftFt)} of the route of {aircraftId}", route.LegLeftFt);
        CheckNumber($"{nameof(FieldRoute.CornerLeftFt)} of the route of {aircraftId}", route.CornerLeftFt);
    }

    private static void CheckGivenTogether(AircraftPicture aircraft)
    {
        if ((aircraft.Position is null) != (aircraft.Facing is null))
        {
            string given = (aircraft.Position is null) ? "a facing and no position" : "a position and no facing";
            throw new ArgumentException($"{aircraft.Id} has {given}; give both or neither");
        }

        // A picture made for a rule that times nothing may leave out both the position and the speed.
        double speedKts = aircraft.Kind.TaxiSpeedKts;
        if ((aircraft.Route is not null) && ((speedKts < 0) || ((speedKts == 0) && (aircraft.Position is not null))))
        {
            throw new ArgumentException($"{aircraft.Id} has a route and taxis at {speedKts} kt; give a speed above zero");
        }
    }

    private static void CheckHeldUp(AircraftPicture aircraft)
    {
        for (int i = 1; i < aircraft.HeldUpBy.Count; i++)
        {
            HeldUp before = aircraft.HeldUpBy[i - 1];
            HeldUp next = aircraft.HeldUpBy[i];
            int order = string.CompareOrdinal(before.By, next.By);
            if ((order > 0) || ((order == 0) && (before.Cause >= next.Cause)))
            {
                throw new ArgumentException($"{aircraft.Id} is held up by {next} after {before}; sort them by id, ordinal, then cause, each once");
            }
        }
    }

    private static void CheckLegs(string aircraftId, FieldRoute route)
    {
        if ((route.LegsDriven < 0) || (route.LegsDriven > route.Legs.Count))
        {
            throw new ArgumentException($"The route of {aircraftId} has {route.Legs.Count} legs and {route.LegsDriven} of them driven");
        }

        if (!double.IsFinite(route.DrivenFt))
        {
            throw new ArgumentException($"The route of {aircraftId} is driven for {route.DrivenFt} ft; give a finite distance");
        }

        double beforeFt = 0;
        foreach (RouteLeg leg in route.Legs)
        {
            if (!double.IsFinite(leg.EndFt) || (leg.EndFt < beforeFt))
            {
                throw new ArgumentException(
                    $"A leg of the route of {aircraftId} ends at {leg.EndFt} ft, after one ending at {beforeFt} ft; count from the start"
                );
            }

            beforeFt = leg.EndFt;
        }
    }

    private static void CheckBars(string aircraftId, FieldRoute route)
    {
        int before = -1;
        foreach (RouteBar bar in route.Bars)
        {
            if ((bar.Leg <= before) || (bar.Leg >= route.Legs.Count))
            {
                throw new ArgumentException(
                    $"The route of {aircraftId} has a bar on leg {bar.Leg} of {route.Legs.Count} after leg {before}; sort them by leg, one to a leg"
                );
            }

            if (bar.Bar.Node != route.Legs[bar.Leg].To)
            {
                throw new ArgumentException($"The route of {aircraftId} has a bar at {bar.Bar.Node} on a leg that ends at {route.Legs[bar.Leg].To}");
            }

            before = bar.Leg;
        }
    }

    private static void CheckIds(string list, IEnumerable<string> ids)
    {
        string? before = null;
        foreach (string id in ids)
        {
            int order = (before is null) ? -1 : string.CompareOrdinal(before, id);
            if (order == 0)
            {
                throw new ArgumentException($"{list} holds '{id}' twice; give each id once");
            }

            if (order > 0)
            {
                throw new ArgumentException($"{list} is not sorted: '{id}' follows '{before}'; sort it by id, ordinal");
            }

            before = id;
        }
    }
}
