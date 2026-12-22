using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Yaat.Sim.Data.Airport.Precompute;

/// <summary>
/// Marks the ground layouts parsed from a local airport layout override (a map file a room loaded in place of the airport's
/// vNAS map) rather than from vNAS. The mark lives beside the layout, not on it: the source of
/// <see cref="AirportGroundLayout"/> is hashed into the precompute cache key, so a member there would stale every airport's
/// shipped seed. The shipped push-target seed is keyed by airport id and was planned on the vNAS map, so
/// <see cref="PushPlanStore.PlanFromShippedData"/> never reads it for a marked layout, and
/// <see cref="Yaat.Sim.Simulation.GroundLayoutSerializer"/> writes the mark into the layout's JSON and marks the layout it
/// reads back from it.
/// </summary>
public static class LocalLayoutOverrides
{
    /// <summary>
    /// The most bytes an uploaded override's GeoJSON may take once JSON-escaped and UTF-8 encoded
    /// (<see cref="EncodedByteCount"/>), under the training hub's 1,000,000-byte message limit with room for the other
    /// arguments. The server refuses a larger upload, and a client checks it before sending.
    /// </summary>
    public const int MaxUploadEncodedBytes = 900_000;

    private static readonly ConditionalWeakTable<AirportGroundLayout, object> Marked = [];
    private static readonly object Marker = new();

    /// <summary>Marks <paramref name="layout"/> as parsed from a local layout override.</summary>
    /// <param name="layout">The layout an override's GeoJSON was parsed into.</param>
    public static void Mark(AirportGroundLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        Marked.AddOrUpdate(layout, Marker);
    }

    /// <summary>
    /// The bytes <paramref name="geoJson"/> takes as a JSON string value, escaped as the default JSON encoder escapes it and
    /// UTF-8 encoded: what an upload of it adds to a hub message, at most.
    /// </summary>
    /// <param name="geoJson">The override's GeoJSON text.</param>
    /// <returns>The escaped UTF-8 byte count.</returns>
    /// <exception cref="ArgumentException">The text holds an unpaired surrogate, which no JSON message can carry.</exception>
    public static int EncodedByteCount(string geoJson) => JsonEncodedText.Encode(geoJson).EncodedUtf8Bytes.Length;

    /// <summary>Whether <paramref name="layout"/> was parsed from a local layout override (<see cref="Mark"/>).</summary>
    /// <param name="layout">The layout to ask about.</param>
    /// <returns>True for a marked layout; false for one parsed from vNAS.</returns>
    public static bool IsLocalOverride(AirportGroundLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return Marked.TryGetValue(layout, out _);
    }
}
