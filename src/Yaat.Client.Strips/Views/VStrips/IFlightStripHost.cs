using Yaat.Client.ViewModels;

namespace Yaat.Client.Views.VStrips;

/// <summary>
/// What a <see cref="FlightStripControl"/> commits its edited cells to: the nearest ancestor that implements it. vStrips
/// (<see cref="VStripsView"/>) sends each commit to the session as a strip command; the Scenario Editor's Flight Strip
/// Editor writes annotation boxes as strip steps.
/// </summary>
public interface IFlightStripHost
{
    /// <summary>Commits an annotation box's text.</summary>
    /// <param name="strip">The strip the box belongs to.</param>
    /// <param name="box">The canonical box: <c>"1"</c>..<c>"9"</c>, <c>"8a"</c> or <c>"8b"</c>.</param>
    /// <param name="text">The box's text; empty or null clears it.</param>
    void CommitAnnotation(StripItemViewModel strip, string box, string? text);

    /// <summary>Commits a half-strip's six cells, one of them changed.</summary>
    /// <param name="strip">The half-strip.</param>
    /// <param name="cells">The six cells, row-major.</param>
    void CommitHalfStripCells(StripItemViewModel strip, IReadOnlyList<string> cells);

    /// <summary>Commits a separator's new label.</summary>
    /// <param name="strip">The separator.</param>
    /// <param name="label">The new label.</param>
    void CommitSeparatorLabel(StripItemViewModel strip, string label);
}
