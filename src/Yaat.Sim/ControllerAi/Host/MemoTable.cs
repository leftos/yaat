using Yaat.ControllerAi.Desks;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>The core's view of a position's memos: the <see cref="AiAircraftMemo.Memory"/> of each.</summary>
/// <param name="memos">The memos by callsign.</param>
internal sealed class MemoTable(Dictionary<string, AiAircraftMemo> memos) : IAircraftMemories
{
    public IEnumerable<(string AircraftId, AircraftMemory Memory)> All => memos.Select(entry => (entry.Key, entry.Value.Memory));

    public AircraftMemory? Find(string aircraftId) => memos.GetValueOrDefault(aircraftId)?.Memory;

    public AircraftMemory For(string aircraftId) => MemoFor(aircraftId).Memory;

    /// <summary>The aircraft's memo, a new one when there is none.</summary>
    public AiAircraftMemo MemoFor(string callsign)
    {
        if (!memos.TryGetValue(callsign, out AiAircraftMemo? memo))
        {
            memo = new AiAircraftMemo();
            memos[callsign] = memo;
        }

        return memo;
    }

    public void Clear() => memos.Clear();
}
