using System.Text.Json;
using System.Text.Json.Nodes;

namespace Yaat.Sim.Weather;

/// <summary>
/// Marks weather JSON as holding true wind directions (<see cref="WeatherProfile.WindDirectionsAreTrue"/>,
/// <see cref="WeatherTimeline.WindDirectionsAreTrue"/>). The mark travels inside the weather text, so recordings, snapshots and
/// saved files carry it, and weather recorded without it replays as it was flown.
/// </summary>
public static class WindFrameMark
{
    public const string PropertyName = "windDirectionsAreTrue";

    /// <summary>
    /// <paramref name="json"/>, a v1 profile or a v2 timeline, with the mark set at its root and every other field kept, those no
    /// weather type knows included. The parser matches names whatever their casing, so any other spelling of the mark is
    /// replaced: one left behind could overrule it.
    /// </summary>
    /// <exception cref="JsonException">The text is not a JSON object.</exception>
    public static string Mark(string json)
    {
        JsonObject root = JsonNode.Parse(json) as JsonObject ?? throw new JsonException("Weather to mark must be a JSON object");
        List<string> spellings = [.. root.Select(p => p.Key).Where(k => string.Equals(k, PropertyName, StringComparison.OrdinalIgnoreCase))];
        foreach (string spelling in spellings)
        {
            root.Remove(spelling);
        }

        root[PropertyName] = true;
        return root.ToJsonString();
    }
}
