namespace Yaat.Sim.Authoring;

// The store's texts that more than one of its files, or its callers, name.
public sealed partial class LocalScenarioStore
{
    /// <summary>The reason a scenario whose id cannot name a file is not stored.</summary>
    public const string UnusableIdText = "its id can't be used as a file name";

    /// <summary>What leads the problem of a mirror file the scenario list did not hold.</summary>
    public const string UnlistedNote = "not in YAAT's scenario list; ";

    /// <summary>What an export says when its file is written and the copy's record of it is not.</summary>
    public const string ExportUnmarkedText = "The file was exported, but YAAT could not mark this copy as exported";
}
