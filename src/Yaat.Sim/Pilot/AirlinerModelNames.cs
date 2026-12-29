namespace Yaat.Sim.Pilot;

/// <summary>What a controller calls the type of other traffic (7110.65 2-4-21.b).</summary>
internal static class AirlinerModelNames
{
    /// <summary>
    /// An airliner's model (<see cref="AirlinerModels"/>), else the manufacturer; null for a type with neither, whose designator no
    /// controller spells out.
    /// </summary>
    internal static (string Written, string Spoken)? TypeWords(string type) =>
        (AirlinerModels.Of(type) is { } model) ? (model.Written, model.Spoken) : TrafficName.ManufacturerWords(type);
}
