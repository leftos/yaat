using System.Text.Json;
using System.Text.Json.Serialization;

namespace Yaat.Sim.Soak;

/// <summary>
/// One finding produced from a closed condition, serialized as a JSON line with <c>"v": 1</c> using the detector-level
/// fields of the soak finding schema. The host merges the episode-owned fields (scenario, seed, recording, repro).
/// </summary>
public sealed record SoakFinding(
    string Id,
    string DetectorId,
    SoakTier Tier,
    string Severity,
    string SubjectKey,
    double SimTimeFirst,
    double SimTimeLast,
    double DurationSeconds,
    double? PeakValue,
    string? PeakUnit,
    string? Stack,
    string Message,
    IReadOnlyList<string> Aircraft,
    IReadOnlyList<string> Occurrences
)
{
    public string ToJsonLine()
    {
        var line = new FindingLine(
            1,
            Id,
            DetectorId,
            Tier.ToString(),
            Severity,
            SubjectKey,
            SimTimeFirst,
            SimTimeLast,
            DurationSeconds,
            Aircraft,
            Message,
            new FindingData(PeakValue, PeakUnit, Stack),
            Occurrences
        );
        return JsonSerializer.Serialize(line);
    }

    private sealed record FindingLine(
        [property: JsonPropertyName("v")] int Version,
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("detector")] string Detector,
        [property: JsonPropertyName("tier")] string Tier,
        [property: JsonPropertyName("severity")] string Severity,
        [property: JsonPropertyName("subject")] string Subject,
        [property: JsonPropertyName("simTimeFirst")] double SimTimeFirst,
        [property: JsonPropertyName("simTimeLast")] double SimTimeLast,
        [property: JsonPropertyName("durationSeconds")] double DurationSeconds,
        [property: JsonPropertyName("aircraft")] IReadOnlyList<string> Aircraft,
        [property: JsonPropertyName("message")] string Message,
        [property: JsonPropertyName("data")] FindingData Data,
        [property: JsonPropertyName("occurrences")] IReadOnlyList<string> Occurrences
    );

    private sealed record FindingData(
        [property: JsonPropertyName("peak")] double? Peak,
        [property: JsonPropertyName("unit")] string? Unit,
        [property: JsonPropertyName("stack"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Stack
    );
}
