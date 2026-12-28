using Yaat.ControllerAi.Runways;

namespace Yaat.ControllerAi.Picture;

/// <summary>Refuses a malformed picture: the core never repairs its input.</summary>
internal static class PictureCheck
{
    /// <summary>Checks that the picture's lists are sorted by id, ordinal, with no id twice.</summary>
    /// <param name="picture">The picture.</param>
    /// <exception cref="ArgumentException">A list is unsorted or repeats an id.</exception>
    public static void Check(TrafficPicture picture)
    {
        CheckIds(nameof(TrafficPicture.Aircraft), picture.Aircraft.Select(aircraft => aircraft.Id));
        CheckIds(nameof(TrafficPicture.Positions), picture.Positions.Select(position => position.Id));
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
