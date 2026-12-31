namespace Yaat.Client.Services;

/// <summary>Why a joined room has no flight strips to show.</summary>
public enum NoStripsReason
{
    /// <summary>No scenario is loaded; loading one brings the strips.</summary>
    NoScenario,

    /// <summary>A scenario is loaded and the position has no flight strips.</summary>
    NoStripsForPosition,
}

/// <summary>Picks the reason a joined room has no flight strips.</summary>
public static class NoStrips
{
    /// <summary>The reason for a room with no strips config, from the name of its loaded scenario.</summary>
    /// <param name="scenarioName">The room's scenario, or null when none is loaded.</param>
    public static NoStripsReason ReasonFor(string? scenarioName) =>
        (scenarioName is null) ? NoStripsReason.NoScenario : NoStripsReason.NoStripsForPosition;
}
