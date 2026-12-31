using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Authoring;

// How a finding is told from the others without reading its sentence.
public partial class ScenarioEditChecksTests
{
    private static bool IsUnknownTypeFinding(ScenarioEditIssue issue) =>
        issue.Message.StartsWith(ScenarioEditChecks.UnknownTypeLead, StringComparison.Ordinal);

    // The exit-distance finding of a generator, found by the field it names among the generator's own findings.
    private static string ExitFindingOf(OverflightGeneratorConfig generator) =>
        Assert.Single(OverflightFindings(generator), f => f.Item2.StartsWith("Exit distance", StringComparison.Ordinal)).Item2;

    private static void AssertOneWarningNaming(string part, IEnumerable<(ScenarioEditIssueSeverity Severity, string Message)> findings)
    {
        (ScenarioEditIssueSeverity severity, string message) = Assert.Single(findings);
        Assert.Equal(ScenarioEditIssueSeverity.Warning, severity);
        Assert.Contains(part, message, StringComparison.Ordinal);
    }
}
