namespace Yaat.Sim.Tests.Authoring.Strips;

// Scenario JSON edits the strip tests share.
internal static class StripTestJson
{
    // The scenario with its aircraft's flight plan block taken out.
    internal static string WithoutFlightPlan(string json)
    {
        int start = json.IndexOf("\"flightplan\"", StringComparison.Ordinal);
        int end = json.IndexOf("},", start, StringComparison.Ordinal) + 2;
        return json.Remove(start, end - start);
    }
}
