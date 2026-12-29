namespace Yaat.ControllerAi.Desks;

/// <summary>Where a desk keeps its <see cref="AircraftMemory"/> of each aircraft: a host may keep it beside data of its own.</summary>
internal interface IAircraftMemories
{
    /// <summary>Every memory with its aircraft's id, in any order.</summary>
    IEnumerable<(string AircraftId, AircraftMemory Memory)> All { get; }

    /// <summary>The memory of the aircraft; null when there is none.</summary>
    AircraftMemory? Find(string aircraftId);

    /// <summary>The memory of the aircraft, a new one when there is none.</summary>
    AircraftMemory For(string aircraftId);

    /// <summary>Forgets every aircraft.</summary>
    void Clear();
}

/// <summary>The memories alone, for a host that keeps nothing beside them.</summary>
internal sealed class AircraftMemories : IAircraftMemories
{
    private readonly Dictionary<string, AircraftMemory> _byId = new(StringComparer.Ordinal);

    public IEnumerable<(string AircraftId, AircraftMemory Memory)> All => _byId.Select(entry => (entry.Key, entry.Value));

    public AircraftMemory? Find(string aircraftId) => _byId.GetValueOrDefault(aircraftId);

    public AircraftMemory For(string aircraftId)
    {
        if (!_byId.TryGetValue(aircraftId, out AircraftMemory? memory))
        {
            memory = new AircraftMemory();
            _byId[aircraftId] = memory;
        }

        return memory;
    }

    public void Clear() => _byId.Clear();
}
