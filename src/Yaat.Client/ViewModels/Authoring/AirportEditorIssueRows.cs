using System.Globalization;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>Builds the Airport Editor's issue rows from a validation result.</summary>
internal static class AirportEditorIssueRows
{
    // The codes that mean the map, or a feature of it, could not be read at all.
    private static readonly HashSet<string> ErrorCodes = new(StringComparer.Ordinal)
    {
        "parse-failure",
        "validation-failure",
        "malformed-feature",
        "unknown-feature-type",
    };

    // The editor's own words for each of the layout validator's codes: the validator's text names nodes by number.
    private static readonly Dictionary<string, Func<AirportMapIssue, AirportGroundLayout?, string>> Wordings = new(StringComparer.Ordinal)
    {
        ["arc-missing-node"] = (issue, _) => BuiltWrongly(issue, ""),
        ["edge-missing-node"] = (issue, _) => BuiltWrongly(issue, ""),
        // A stale node still has its place on the map, so the row can point at it.
        ["arc-stale-node-ref"] = (issue, _) => BuiltWrongly(issue, " here"),
        ["edge-stale-node-ref"] = (issue, _) => BuiltWrongly(issue, " here"),
        ["arc-tangent-misaligned"] = (issue, _) =>
            Led(
                issue,
                string.Create(CultureInfo.InvariantCulture, $"the rounded corner is {issue.AngleDeg}° out of line with the pavement it joins.")
            ),
        ["arc-degenerate-radius"] = (issue, _) =>
            Led(issue, string.Create(CultureInfo.InvariantCulture, $"the corner turns {issue.AngleDeg}° on a radius of only {issue.RadiusFt} ft.")),
        ["self-loop-edge"] = (issue, _) => Led(issue, "a segment starts and ends at the same point."),
        ["self-loop-arc"] = (issue, _) => Led(issue, "a rounded corner starts and ends at the same point."),
        ["orphan-node"] = OrphanText,
        ["disconnected-subgraph"] = (issue, _) => DisconnectedText(issue),
    };

    /// <summary>The rows: each issue in result order, then each unreachable stand whose node no issue names (by its node ids).</summary>
    /// <param name="validation">The result, or null for none.</param>
    /// <returns>The rows.</returns>
    public static IReadOnlyList<AirportEditorIssueRow> Build(AirportMapValidationResult? validation)
    {
        if (validation is null)
        {
            return [];
        }

        var rows = new List<AirportEditorIssueRow>(validation.Issues.Count + validation.DisconnectedStands.Count);
        var named = new HashSet<int>();
        foreach (AirportMapIssue issue in validation.Issues)
        {
            named.UnionWith(issue.NodeIds);
            rows.Add(new AirportEditorIssueRow(SeverityOf(issue, validation.Layout), TextOf(issue, validation.Layout), issue.Position));
        }

        foreach (GroundNode stand in validation.DisconnectedStands.Where(s => !named.Contains(s.Id)))
        {
            rows.Add(new AirportEditorIssueRow(AirportEditorIssueSeverity.Error, StandText(stand), stand.Position));
        }

        return rows;
    }

    /// <summary>The status bar's count: "No issues", "1 issue" or "{n} issues".</summary>
    /// <param name="count">How many issues there are.</param>
    /// <returns>The text.</returns>
    public static string CountText(int count) =>
        count switch
        {
            0 => "No issues",
            1 => "1 issue",
            _ => string.Create(CultureInfo.InvariantCulture, $"{count} issues"),
        };

    // A code with no wording here keeps the issue's own message.
    private static string TextOf(AirportMapIssue issue, AirportGroundLayout? layout) =>
        Wordings.TryGetValue(issue.Code, out Func<AirportMapIssue, AirportGroundLayout?, string>? words) ? words(issue, layout) : issue.Message;

    private static string BuiltWrongly(AirportMapIssue issue, string place) =>
        $"YAAT built {AirportEditorIssueNames.OfEdge(issue.TaxiwayName) ?? "a taxiway"} wrongly{place}. "
        + "The fault is YAAT's, not the map's: please report it.";

    // The sentence after what it is about; with no name to lead it, the sentence stands alone.
    private static string Led(AirportMapIssue issue, string sentence) =>
        AirportEditorIssueNames.OfEdge(issue.TaxiwayName) is { } lead
            ? $"{AirportEditorIssueNames.Capitalised(lead)}: {sentence}"
            : AirportEditorIssueNames.Capitalised(sentence);

    private static string OrphanText(AirportMapIssue issue, AirportGroundLayout? layout) =>
        (NodeOf(issue, layout) is { } node) && IsStand(node.Type) && (!string.IsNullOrWhiteSpace(node.Name))
            ? NamedStandText(node)
            : "This point is not connected to any taxiway.";

    private static string DisconnectedText(AirportMapIssue issue)
    {
        string points = issue.NodeCount == 1 ? "1 point here is" : string.Create(CultureInfo.InvariantCulture, $"{issue.NodeCount} points here are");
        string names = AirportEditorIssueNames.List(issue.TaxiwayNames ?? []);
        string opening = names.Length > 0 ? $"{names}: " : "";
        return $"{opening}{points} not connected to the rest of the taxiways.";
    }

    private static string StandText(GroundNode stand) =>
        string.IsNullOrWhiteSpace(stand.Name)
            ? $"A {StandWord(stand.Type).ToLowerInvariant()} here is not connected to any taxiway."
            : NamedStandText(stand);

    private static string NamedStandText(GroundNode stand) => $"{StandWord(stand.Type)} {stand.Name} is not connected to any taxiway.";

    // A parking node is what the editor calls a stand.
    private static string StandWord(GroundNodeType type) =>
        type switch
        {
            GroundNodeType.Spot => "Spot",
            GroundNodeType.Helipad => "Helipad",
            _ => "Stand",
        };

    private static bool IsStand(GroundNodeType type) => type is GroundNodeType.Parking or GroundNodeType.Spot or GroundNodeType.Helipad;

    private static AirportEditorIssueSeverity SeverityOf(AirportMapIssue issue, AirportGroundLayout? layout) =>
        (ErrorCodes.Contains(issue.Code)) || ((issue.Code == "orphan-node") && (NodeOf(issue, layout) is { } node) && IsStand(node.Type))
            ? AirportEditorIssueSeverity.Error
            : AirportEditorIssueSeverity.Warning;

    // The first node the issue names, where the layout has it.
    private static GroundNode? NodeOf(AirportMapIssue issue, AirportGroundLayout? layout) =>
        (issue.NodeIds.Count > 0) ? layout?.Nodes.GetValueOrDefault(issue.NodeIds[0]) : null;
}
