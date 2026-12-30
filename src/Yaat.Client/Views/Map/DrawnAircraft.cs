using SkiaSharp;

namespace Yaat.Client.Views.Map;

/// <summary>What a view draws for one aircraft, in its canvas's coordinates.</summary>
/// <param name="Symbol">The position symbol.</param>
/// <param name="Block">The data block's rectangle; empty when the block is hidden.</param>
/// <param name="AltitudeFiltered">Whether the altitude limits leave the symbol out, so no hit finds it.</param>
/// <param name="Coasting">Whether the track coasts.</param>
/// <param name="Stale">Whether the track is a live-traffic shadow with no fresh report.</param>
internal readonly record struct DrawnAircraft(SKPoint Symbol, SKRect Block, bool AltitudeFiltered, bool Coasting, bool Stale);
