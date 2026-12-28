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
