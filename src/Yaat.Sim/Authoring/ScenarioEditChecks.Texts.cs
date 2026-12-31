namespace Yaat.Sim.Authoring;

// The findings whose text a caller or another file of the checks names.
public static partial class ScenarioEditChecks
{
    /// <summary>The scenario-level finding when navdata is not loaded: nothing else is checked.</summary>
    public const string NavdataNotLoadedText = "Not checked: navdata is not loaded.";

    /// <summary>What leads the finding on an aircraft type YAAT has no data for; the type follows.</summary>
    public const string UnknownTypeLead = "YAAT doesn't recognize type ";

    // A check that threw: YAAT did not look, and the log holds the exception.
    private const string CheckFailedText = "Not checked: YAAT hit an error in this check. The log has the details.";

    /// <summary>The finding on two aircraft that name one stand.</summary>
    /// <param name="callsign">The aircraft the finding is on.</param>
    /// <param name="other">The other aircraft.</param>
    /// <param name="stand">The stand, as the first claim wrote it.</param>
    /// <param name="airport">The airport.</param>
    /// <returns>The text.</returns>
    public static string SharedStandText(string callsign, string other, string stand, string airport) =>
        $"{callsign} and {other} both name stand {stand} at {airport}.";

    /// <summary>What leads the finding on a preset command YAAT cannot read; the reason follows.</summary>
    public const string UnreadableCommandLead = "YAAT can't read this command: ";

    /// <summary>The finding on a position the ARTCC and its neighbors do not have.</summary>
    /// <param name="positionId">The position id as written.</param>
    /// <returns>The text.</returns>
    public static string NotInConfig(string positionId) => $"{positionId.Trim()} is not a position of this ARTCC or its neighbors.";
}
