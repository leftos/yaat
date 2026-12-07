using SkiaSharp;
using Yaat.Sim;

namespace Yaat.Client.Views.Scope;

/// <summary>
/// The map tools' part of the overlays: the range ring, the FIX overlay, the pinned markers, the weather lines and the
/// Ctrl-hover MVA label.
/// </summary>
public sealed partial record ScopeOverlays
{
    /// <summary>The FIX overlay, drawn under the tracks; null while it is off or the navigation data has not loaded.</summary>
    public ScopeFixLayer? Fixes { get; init; }

    /// <summary>The pinned markers, drawn under the tracks; null while none is placed.</summary>
    public IReadOnlyList<ScopeMarker>? Markers { get; init; }

    /// <summary>The MVA label under the pointer while Control is held over an MVA sector, or null.</summary>
    public ScopeMvaHover? MvaHover { get; init; }

    /// <summary>The range ring, drawn under the tracks; null while it is off or has no centre.</summary>
    public ScopeRangeRing? RangeRing { get; init; }

    /// <summary>The weather lines, drawn over everything at the bottom left; null while the overlay is off or has no line.</summary>
    public ScopeWeatherText? Weather { get; init; }
}

/// <summary>The Ctrl-hover label: the MVA readout, a rule, then one row per sector slice over the pointer.</summary>
/// <param name="Lines">Its lines, top to bottom.</param>
/// <param name="HighlightIndex">The index in <paramref name="Lines"/> of the row drawn in inverse video, or null for none.</param>
/// <param name="At">The pointer, in canvas pixels; the label sits below and right of it.</param>
public readonly record struct ScopeMvaHover(IReadOnlyList<ScopeMvaLine> Lines, int? HighlightIndex, SKPoint At);

/// <summary>One line of the Ctrl-hover label.</summary>
/// <param name="Text">The line's text; empty for the rule.</param>
/// <param name="IsRule">True when the line draws as the rule between the MVA readout and the slice rows.</param>
public readonly record struct ScopeMvaLine(string Text, bool IsRule);

/// <summary>The range ring: concentric circles <paramref name="SizeNm"/> apart around <paramref name="Center"/>.</summary>
/// <param name="Center">The ring's centre.</param>
/// <param name="SizeNm">The spacing of its circles, in NM.</param>
public readonly record struct ScopeRangeRing(LatLon Center, double SizeNm);

/// <summary>
/// One pinned marker: CRC's .FF symbol for what it names, labelled with its fix name or FRD, in list green (the pinned
/// markers' symbols and labels on any Scope but an ERAM one) and ERAM green on an ERAM one.
/// </summary>
/// <param name="Name">The fix name or FRD it was pinned by, upper-cased.</param>
/// <param name="Position">Where it sits.</param>
/// <param name="Symbol">The symbol it draws with, chosen by CRC's rule (<see cref="ScopeMarkerSymbol"/>).</param>
public readonly record struct ScopeMarker(string Name, LatLon Position, ScopeMarkerSymbol Symbol);

/// <summary>
/// The symbol a pinned marker draws with, CRC's <c>SymbolStyle</c> for a .FF marker: a navdata fix by its id's length (2: NDB,
/// 5: airway intersection, any other: VOR), else an airport. An FRD, which CRC lacks, draws the VOR ring.
/// </summary>
public enum ScopeMarkerSymbol
{
    /// <summary>A hollow 5 x 5 px square.</summary>
    Airport,

    /// <summary>A hollow 7 x 11 px ring.</summary>
    Vor,

    /// <summary>A hollow 7 x 6 px triangle.</summary>
    AirwayIntersection,

    /// <summary>The VOR ring crossed by a slash running out past it, top right to bottom left.</summary>
    Ndb,
}

/// <summary>The FIX overlay: a cross per chart fix, the programmed and the hovered ones labelled.</summary>
/// <param name="Fixes">The chart's fixes.</param>
/// <param name="Programmed">The selected aircraft's programmed fixes, drawn larger in teal and labelled; empty with none selected.</param>
/// <param name="Hovered">The fix within 20 px of the pointer nearest it, labelled; null for none.</param>
public sealed record ScopeFixLayer(IReadOnlyList<(string Name, double Lat, double Lon)> Fixes, IReadOnlySet<string> Programmed, string? Hovered);

/// <summary>
/// The weather overlay: the clock line on top, then one line per METAR, or the note that stands in for them.
/// </summary>
/// <param name="Lines">The weather lines, top to bottom; the last sits lowest.</param>
/// <param name="BottomInset">How far above the canvas's bottom edge the lowest line ends, in pixels.</param>
/// <param name="Clock">The clock line (<see cref="Yaat.Client.Views.Map.ClockLine"/>) drawn above the weather lines, or null for none.</param>
public sealed record ScopeWeatherText(IReadOnlyList<string> Lines, float BottomInset, string? Clock)
{
    /// <summary>The lines as drawn, top to bottom: the clock line, then the weather lines.</summary>
    public IReadOnlyList<string> DrawnLines => (Clock is null) ? Lines : [Clock, .. Lines];
}
