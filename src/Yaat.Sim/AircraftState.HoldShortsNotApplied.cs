using System.Text.Json.Serialization;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim;

public partial class AircraftState
{
    /// <summary>
    /// Which hold shorts the controller has been told were not applied. Not snapshot-serialized: it only keeps a warning from coming twice, and
    /// after a restore one may come twice.
    /// </summary>
    [JsonIgnore]
    internal HoldShortsNotApplied HoldShortsNotApplied { get; } = new();
}

/// <summary>
/// The hold shorts told of as not applied, each with the transmission it was given in. One hold short goes behind every taxi that waits, whose
/// blocks keep the transmissions they were given in, so which hold short added it is kept here.
/// </summary>
internal sealed class HoldShortsNotApplied
{
    private readonly Dictionary<(HoldShortTarget Target, int Given), int> _putBehind = [];
    private readonly HashSet<(HoldShortTarget Target, int HoldShort)> _told = [];

    /// <summary>The hold short of transmission <paramref name="holdShort"/> went behind what was given in <paramref name="given"/>.</summary>
    public void PutBehind(HoldShortTarget target, int given, int holdShort) => _putBehind.TryAdd((target, given), holdShort);

    /// <summary>
    /// Whether the controller has not been told yet of this hold short, which found no bar in a block given in <paramref name="given"/>; it
    /// counts as told from now on.
    /// </summary>
    public bool IsNew(HoldShortTarget target, int given) => _told.Add((target, _putBehind.GetValueOrDefault((target, given), given)));
}
