using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Authoring.Strips;

/// <summary>Where an aircraft's strip is placed without a command, and the facility it prints for.</summary>
/// <param name="Kind">Where it goes.</param>
/// <param name="Bay">The bay, for <see cref="StripSpawnTargetKind.Bay"/> and <see cref="StripSpawnTargetKind.TakeoffRollBay"/>.</param>
/// <param name="Rack">The 0-based rack in <paramref name="Bay"/>.</param>
/// <param name="FacilityId">The facility the strip prints for: the bay's owner, or the student's first own bay's for a printer.</param>
/// <param name="ShowDestination">That facility's displayDestinationAirportIds flag (field 8 shows the destination).</param>
/// <param name="IsConfigured">True when the scenario's spawn placement put it there, false for YAAT's default.</param>
public sealed record StripSpawnTarget(
    StripSpawnTargetKind Kind,
    AccessibleBay? Bay = null,
    int Rack = 0,
    string FacilityId = "",
    bool ShowDestination = false,
    bool IsConfigured = false
)
{
    /// <summary>Gets the target of an aircraft that gets no automatic strip.</summary>
    public static StripSpawnTarget None { get; } = new(StripSpawnTargetKind.None);

    /// <summary>Gets the destination as the editor names it: "OAK Ground 1, rack 1", "the departure printer", ….</summary>
    public string Destination =>
        Kind switch
        {
            StripSpawnTargetKind.Bay => string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{FacilityId} {Bay?.Bay.Name}, rack {Rack + 1}"
            ),
            StripSpawnTargetKind.DeparturePrinter => "the departure printer",
            StripSpawnTargetKind.TakeoffRollBay => $"the {Bay?.Bay.Name} bay at the takeoff roll",
            StripSpawnTargetKind.ArrivalPrinter => "the arrival printer",
            _ => "no strip",
        };
}
