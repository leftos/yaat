namespace Yaat.Sim.Pilot;

/// <summary>
/// The model a controller names an airliner by when it gives it as traffic ("737", said "seven thirty-seven"; 7110.65 2-4-21.b), by
/// ICAO type designator.
/// </summary>
internal static class AirlinerModelNames
{
    private static readonly (string Written, string Spoken, string[] Designators)[] Models =
    [
        ("737", "seven thirty-seven", ["B731", "B732", "B733", "B734", "B735", "B736", "B737", "B738", "B739", "B37M", "B38M", "B39M", "B3XM"]),
        ("717", "seven seventeen", ["B712"]),
        ("747", "seven forty-seven", ["B741", "B742", "B743", "B744", "B745", "B746", "B747", "B748", "B74S"]),
        ("757", "seven fifty-seven", ["B752", "B753"]),
        ("767", "seven sixty-seven", ["B762", "B763", "B764"]),
        ("777", "triple seven", ["B772", "B773", "B77L", "B77W", "B778", "B779"]),
        ("787", "seven eighty-seven", ["B788", "B789", "B78X"]),
        ("A318", "three eighteen", ["A318"]),
        ("A319", "three nineteen", ["A319", "A19N"]),
        ("A320", "three twenty", ["A320", "A20N"]),
        ("A321", "three twenty-one", ["A321", "A21N"]),
        ("A330", "three thirty", ["A332", "A333", "A338", "A339"]),
        ("A350", "three fifty", ["A359", "A35K"]),
        ("A380", "three eighty", ["A388"]),
        ("A300", "three hundred", ["A306", "A30B"]),
        ("A220", "two twenty", ["BCS1", "BCS3"]),
        ("MD-11", "m d eleven", ["MD11"]),
        ("MD-80", "m d eighty", ["MD81", "MD82", "MD83", "MD84", "MD85", "MD86", "MD87", "MD88"]),
        ("MD-90", "m d ninety", ["MD90"]),
        ("E170", "one seventy", ["E170"]),
        ("E175", "one seventy-five", ["E75L", "E75S"]),
        ("E190", "one ninety", ["E190", "E290"]),
        ("E195", "one ninety-five", ["E195", "E295"]),
        ("CRJ", "c r j", ["CRJ1", "CRJ2", "CRJ7", "CRJ9", "CRJX"]),
        ("Dash 8", "dash eight", ["DH8A", "DH8B", "DH8C", "DH8D"]),
        ("ATR", "a t r", ["AT43", "AT45", "AT72", "AT75", "AT76"]),
    ];

    private static readonly Dictionary<string, (string Written, string Spoken)> ByDesignator = Models
        .SelectMany(model => model.Designators.Select(designator => (designator, words: (model.Written, model.Spoken))))
        .ToDictionary(entry => entry.designator, entry => entry.words, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What a controller calls the type of other traffic: an airliner's model, else the manufacturer; null for a type with neither,
    /// whose designator no controller spells out.
    /// </summary>
    internal static (string Written, string Spoken)? TypeWords(string type) =>
        ByDesignator.TryGetValue(type, out (string Written, string Spoken) model) ? model : TrafficName.ManufacturerWords(type);
}
