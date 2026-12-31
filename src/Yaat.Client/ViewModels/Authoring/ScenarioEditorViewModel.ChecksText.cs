namespace Yaat.Client.ViewModels.Authoring;

// The texts of the Checks badge and its list.
public sealed partial class ScenarioEditorViewModel
{
    internal const string FindingNoun = "finding";
    internal const string ErrorNoun = "error";
    internal const string WarningNoun = "warning";
    internal const string NoteNoun = "note";

    /// <summary>Gets the Checks list's header: "{n} findings in {scenario name}".</summary>
    public string ChecksHeaderText => $"{CountOf(Findings.Count, FindingNoun)} in {((Session is { } session) ? DisplayName(session) : "")}";

    /// <summary>Gets the Checks badge's tooltip: how many errors, warnings and notes it counts.</summary>
    public string ChecksTip =>
        $"{CountOf(ChecksErrorCount, ErrorNoun)}, {CountOf(ChecksWarningCount, WarningNoun)}, "
        + $"{CountOf(ChecksInfoCount, NoteNoun)}: click for the list";

    internal static string CountOf(int count, string noun) => (count == 1) ? $"1 {noun}" : $"{count} {noun}s";
}
