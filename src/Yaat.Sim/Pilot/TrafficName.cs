using System.Globalization;
using Yaat.Sim.Authoring;
using Yaat.Sim.Speech;

namespace Yaat.Sim.Pilot;

/// <summary>
/// How other traffic is named on the radio: by its airline, or by its type for a non-airline callsign, never both, with its
/// weight class when heavy or super.
/// </summary>
/// <param name="Coded">The airline code, or the base type for a non-airline callsign ("HAL heavy").</param>
/// <param name="Written">The airline's telephony or the type's manufacturer as written ("Hawaiian heavy").</param>
/// <param name="Spoken">The same as said ("hawaiian heavy"); a designator standing for the name is spelled.</param>
internal sealed record TrafficName(string Coded, string Written, string Spoken)
{
    private const int FragmentMaxLetters = 3;

    /// <summary>The name of <paramref name="aircraft"/>; null when it has neither an airline nor a type.</summary>
    public static TrafficName? Of(AircraftState aircraft)
    {
        string? airline = ScenarioFleetRealism.AirlineOf(aircraft.Callsign);
        string type = ScenarioFleetRealism.BaseType(aircraft.AircraftType);
        string coded = airline ?? type;
        if (coded.Length == 0)
        {
            return null;
        }

        Said said = TrafficWords.Of(new Traffic(NameFrom(Words(airline, type)), WakeOf(aircraft.AircraftType)));
        return new TrafficName(coded + WakeSuffix(aircraft.AircraftType), said.Written, said.Spoken);
    }

    /// <summary>
    /// The written and spoken words: the airline's telephony, else the type's manufacturer (7110.65 §2-4-21), else the type
    /// designator (spelled when spoken); null when there is no type either. A telephony that is the airline's own code ("UPS") and
    /// ATR are written in capitals.
    /// </summary>
    private static (string Written, string Spoken)? Words(string? airline, string type)
    {
        if ((airline is not null) && (AirlineWords(airline) is { } telephony))
        {
            return telephony;
        }

        if (type.Length == 0)
        {
            return null;
        }

        return ManufacturerWords(type) ?? (type, string.Join(' ', type.Select(NatoPhoneticAlphabet.SpellChar)));
    }

    /// <summary>The airline's telephony, written in capitals when it is the airline's own code; null when it has none.</summary>
    internal static (string Written, string Spoken)? AirlineWords(string airline) =>
        AirlineTelephony.TryGetTelephony(airline, out string telephony)
            ? Named(telephony, string.Equals(telephony, airline, StringComparison.OrdinalIgnoreCase))
            : null;

    /// <summary>The type's manufacturer; null when the type data has none that is said.</summary>
    internal static (string Written, string Spoken)? ManufacturerWords(string type) =>
        (AircraftTypeNames.TryGetManufacturer(type, out string manufacturer) && IsSaid(manufacturer))
            ? Named(manufacturer, manufacturer.Length <= FragmentMaxLetters)
            : null;

    /// <summary>
    /// Whether crews say the manufacturer's word. The type data cuts some names to their first word or their initials ("air" for
    /// Air Tractor, "new" for New Glasair); of those, only ATR is what is said.
    /// </summary>
    private static bool IsSaid(string manufacturer) =>
        (manufacturer.Length > FragmentMaxLetters) || string.Equals(manufacturer, "atr", StringComparison.OrdinalIgnoreCase);

    private static (string Written, string Spoken) Named(string name, bool inCapitals)
    {
        string spoken = name.ToLowerInvariant();
        string written = inCapitals ? name.ToUpperInvariant() : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(spoken);
        return (written, spoken);
    }

    /// <summary>The words as the library takes a name; null when there are none.</summary>
    internal static Name? NameFrom((string Written, string Spoken)? words) => (words is { } said) ? new Name(said.Written, said.Spoken) : null;

    /// <summary>" heavy" or " super" by the type's wake class, else nothing.</summary>
    internal static string WakeSuffix(string aircraftType) => TrafficWords.WakeSuffix(WakeOf(aircraftType));

    /// <summary>The wake word by the type's wake class.</summary>
    internal static WakeWord WakeOf(string aircraftType)
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraftType);
        return WakeTurbulenceData.WakeClassForType(aircraftType, category) switch
        {
            WakeTurbulenceData.WakeClass.Heavy => WakeWord.Heavy,
            WakeTurbulenceData.WakeClass.Super => WakeWord.Super,
            _ => WakeWord.None,
        };
    }
}
