using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Pilot;

/// <summary>The pilot's question after a takeoff or line-up clearance that leaves the runway open.</summary>
public static partial class PilotResponder
{
    /// <summary>
    /// "which runway? we're holding short of runway 28R/10L at J": a takeoff or line-up clearance named no runway and none is assigned, so
    /// both ends of <paramref name="heldShortOf"/> are named. "which runway?" alone when the aircraft holds short of none (null), and no
    /// "at" without a known <paramref name="taxiway"/>. Nothing changes.
    /// </summary>
    public static PilotSpeechText BuildWhichRunway(AircraftState aircraft, RunwayIdentifier? heldShortOf, string? taxiway)
    {
        string spoken = SpokenOwnCallsign(aircraft);
        if (heldShortOf is not { } runway)
        {
            return new PilotSpeechText("which runway?", $"{spoken}, which runway?");
        }

        string ends = string.Join(", ", new[] { runway.End1, runway.End2 }.Distinct().Select(PhraseologyVerbalizer.SpellRunway));
        string at = (taxiway is null) ? "" : $" at {taxiway}";
        string spokenAt = (taxiway is null) ? "" : $" at {PhraseologyVerbalizer.SpellTaxiway(taxiway)}";
        return new PilotSpeechText(
            $"which runway? we're holding short of runway {runway.ToDisplayString()}{at}",
            $"{spoken}, which runway? we're holding short of runway {ends}{spokenAt}"
        );
    }
}
