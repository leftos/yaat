namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// A YAAT source checkout folder for tests that point a reader at a working copy's scenario sidecar: a real checkout's shape
/// (<c>yaat.slnx</c>, then an ARTCC folder under <c>src/Yaat.Sim/Data/ARTCCs</c>) whose Scenarios folder holds the
/// scenario's sidecar file, at the path the sidecar writer resolves.
/// </summary>
internal static class SidecarCheckoutTestFolder
{
    /// <summary>Creates the checkout folder and the ARTCC's sidecar file for <paramref name="scenarioId"/>.</summary>
    /// <param name="artccId">The ARTCC the copy belongs to.</param>
    /// <param name="scenarioId">The scenario's id, the sidecar file's name.</param>
    /// <param name="sidecarJson">The sidecar file's text.</param>
    /// <returns>The checkout's root, which the caller deletes.</returns>
    public static string Create(string artccId, string scenarioId, string sidecarJson)
    {
        string root = Path.Combine(Path.GetTempPath(), "yaat-sidecar-checkout", Guid.NewGuid().ToString("N"));
        string scenarios = Path.Combine(root, "src", "Yaat.Sim", "Data", "ARTCCs", artccId, "Scenarios");
        Directory.CreateDirectory(scenarios);
        File.WriteAllText(Path.Combine(root, "yaat.slnx"), "");
        File.WriteAllText(Path.Combine(scenarios, scenarioId + ".json"), sidecarJson);
        return root;
    }
}
