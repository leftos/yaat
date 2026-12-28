using Yaat.ControllerAi.Runways;

namespace Yaat.ControllerAi.Picture;

/// <summary>Refuses a malformed picture: the core never repairs its input.</summary>
internal static class PictureCheck
{
    /// <summary>
    /// Checks that the picture's lists are sorted by id, ordinal, with no id twice, that every aircraft's field is in the picture,
    /// that a place has a bar exactly when it is a hold short, and that every route is sound.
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
        var fieldIds = picture.Fields.Select(field => field.Id).ToHashSet(StringComparer.Ordinal);
        foreach (AircraftPicture aircraft in picture.Aircraft)
        {
            CheckField(aircraft, fieldIds);
            CheckPlace(aircraft.Id, aircraft.Place);
            if (aircraft.Route is { } route)
            {
                CheckLegs(aircraft.Id, route);
                CheckBars(aircraft.Id, route);
            }
        }
    }

    /// <summary>Checks that the runway's users are sorted by aircraft id, ordinal, with no aircraft twice.</summary>
    /// <param name="runway">The runway.</param>
    /// <exception cref="ArgumentException">The users are unsorted or repeat an aircraft.</exception>
    public static void Check(RunwayPicture runway) =>
        CheckIds($"{nameof(RunwayPicture.Users)} of runway {runway.Id}", runway.Users.Select(user => user.AircraftId));

    /// <summary>
    /// Checks that the question's lists are sorted by aircraft id, ordinal, with no aircraft twice in one, that no block of the host names
    /// the departure, that no aircraft is both on the surface and in a use block, and that its numbers are finite.
    /// </summary>
    /// <param name="question">The question.</param>
    /// <exception cref="ArgumentException">
    /// A list is unsorted or repeats an aircraft, a block of the host names the departure, an aircraft is both on the surface and in a use
    /// block, or a number is not finite.
    /// </exception>
    public static void Check(TakeoffQuestion question)
    {
        TakeoffRunway runway = question.Runway;
        CheckIds($"{nameof(TakeoffRunway.Arrivals)} to runway {runway.End}", runway.Arrivals.Select(arrival => arrival.AircraftId));
        CheckIds($"{nameof(TakeoffRunway.Surface)} of runway {runway.End}", runway.Surface.Select(use => use.AircraftId));
        CheckBlocks($"{nameof(TakeoffQuestion.UseBlocks)} on runway {runway.End}", question.UseBlocks);
        CheckBlocks($"{nameof(TakeoffQuestion.WakeBlocks)} on runway {runway.End}", question.WakeBlocks);
        CheckBlockedAircraft(question);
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

    private static void CheckBlockedAircraft(TakeoffQuestion question)
    {
        string departure = question.Departure.AircraftId;
        if (question.UseBlocks.Concat(question.WakeBlocks).Any(block => string.Equals(block.AircraftId, departure, StringComparison.Ordinal)))
        {
            throw new ArgumentException($"A block names the departure '{departure}' itself; give blocks for other aircraft only");
        }

        var onSurface = question.Runway.Surface.Select(use => use.AircraftId).ToHashSet(StringComparer.Ordinal);
        if (question.UseBlocks.FirstOrDefault(block => onSurface.Contains(block.AircraftId!)) is { } both)
        {
            throw new ArgumentException(
                $"'{both.AircraftId}' is both in {nameof(TakeoffRunway.Surface)} and in {nameof(TakeoffQuestion.UseBlocks)}; give it in one"
            );
        }
    }

    private static void CheckNumbers(DepartureRow departure)
    {
        SeparationAfterRoll separation = departure.SeparationAfterRoll;
        CheckNumber($"{nameof(DepartureRow.SecondsToBar)} of {departure.AircraftId}", departure.SecondsToBar);
        CheckNumber($"{nameof(SeparationAfterRoll.CategoryI)} separation of {departure.AircraftId}", separation.CategoryI);
        CheckNumber($"{nameof(SeparationAfterRoll.CategoryII)} separation of {departure.AircraftId}", separation.CategoryII);
        CheckNumber($"{nameof(SeparationAfterRoll.CategoryIII)} separation of {departure.AircraftId}", separation.CategoryIII);
    }

    private static void CheckBlocks(string list, IReadOnlyList<GateBlock> blocks)
    {
        CheckIds(list, blocks.Select(block => block.AircraftId ?? throw new ArgumentException($"{list} holds a block that names no aircraft")));
        foreach (GateBlock block in blocks)
        {
            CheckNumber($"{nameof(GateBlock.OpensAtSeconds)} of {block.AircraftId} in {list}", block.OpensAtSeconds);
        }
    }

    private static void CheckNumber(string name, double? value)
    {
        if (value is { } number && !double.IsFinite(number))
        {
            throw new ArgumentException($"{name} is {number}; give a finite number, or null when it is not known");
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
