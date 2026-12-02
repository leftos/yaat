using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.Views.Authoring;

/// <summary>How the Fillet mode draws one corner.</summary>
internal enum AirportEditorCornerShape
{
    /// <summary>Its arc between the tangent points: lilac, or mint when an override applies to it.</summary>
    Arc,

    /// <summary>An amber straight chord between the tangent points: too tight to round.</summary>
    Chord,

    /// <summary>A hollow dot inside the corner: amber when Force could build it, grey when not.</summary>
    SkipDot,

    /// <summary>Nothing but its badge: an override removes the fillet.</summary>
    None,
}

/// <summary>One corner the Fillet mode draws.</summary>
/// <param name="Key">The corner, by apex, taxiways and arm bearings.</param>
/// <param name="Shape">What is drawn for it.</param>
internal sealed record AirportEditorFilletCorner(AirportEditorCornerKey Key, AirportEditorCornerShape Shape)
{
    /// <summary>Gets the tangent point (or chord end) on arm A, or null when the corner has none.</summary>
    public LatLon? TangentA { get; init; }

    /// <summary>Gets the tangent point (or chord end) on arm B, or null when the corner has none.</summary>
    public LatLon? TangentB { get; init; }

    /// <summary>Gets the distances from the apex a pin on arm A may take, drawn as a guide while selected; null for none.</summary>
    public FilletPinRange? PinRangeA { get; init; }

    /// <summary>Gets the distances from the apex a pin on arm B may take, drawn as a guide while selected; null for none.</summary>
    public FilletPinRange? PinRangeB { get; init; }

    /// <summary>Gets arm A's centreline from the apex, as the report walks it, or null when the report has none.</summary>
    public IReadOnlyList<FilletArmPoint>? ArmPathA { get; init; }

    /// <summary>Gets arm B's centreline from the apex, as the report walks it, or null when the report has none.</summary>
    public IReadOnlyList<FilletArmPoint>? ArmPathB { get; init; }

    /// <summary>Gets a value indicating whether an override applies to the corner (its arc is mint).</summary>
    public bool Overridden { get; init; }

    /// <summary>Gets a value indicating whether Force could build the skipped corner (its dot is amber, not grey).</summary>
    public bool Forceable { get; init; }

    /// <summary>Gets the override's badge letter (R radius, F force, P pins, S removed), or null for no badge.</summary>
    public char? Badge { get; init; }

    /// <summary>Gets a value indicating whether the override did not apply (its badge is an amber outline).</summary>
    public bool BadgeRejected { get; init; }

    /// <summary>
    /// The point a distance from the apex along one arm: on the arm's path where the corner has one, else on the straight
    /// line along the arm's bearing.
    /// </summary>
    /// <param name="armA">Whether the arm is arm A; else arm B.</param>
    /// <param name="feet">The distance from the apex, feet.</param>
    /// <returns>The point.</returns>
    public LatLon PointAlong(bool armA, double feet)
    {
        IReadOnlyList<FilletArmPoint>? path = armA ? ArmPathA : ArmPathB;
        return (path is null)
            ? AirportEditorCornerPick.AlongArm(Key.Apex, armA ? Key.BearingA : Key.BearingB, feet)
            : FilletArmPath.PointAt(path, feet);
    }
}

/// <summary>The selected corner's tangent handle being dragged along its arm, as the canvas draws it until the release.</summary>
/// <param name="ArmA">Whether the dragged handle is on arm A; else on arm B.</param>
/// <param name="DistanceFt">The dragged handle's distance from the apex along its arm, feet, held to the arm's pin range.</param>
/// <param name="MirrorFt">
/// The other arm's handle, which follows at the same distance held to its own pin range while that arm has no pin, feet;
/// null when that arm is pinned and its handle stays.
/// </param>
internal sealed record AirportEditorTangentDrag(bool ArmA, double DistanceFt, double? MirrorFt);

/// <summary>An override drawn at its saved apex because it matches no single corner.</summary>
/// <param name="Apex">The override's saved apex.</param>
/// <param name="Ambiguous">Whether it matches several corners (amber) rather than none (red).</param>
internal sealed record AirportEditorFilletOrphan(LatLon Apex, bool Ambiguous);

/// <summary>
/// What the Fillet mode draws: every arm-pair corner of the report but the through routes no override names, the overrides
/// that match no single corner, and the selected corner's highlight, tangent handles and pin-range guides.
/// </summary>
/// <param name="Corners">The corners, in report order.</param>
/// <param name="Orphans">The orphaned and ambiguous overrides.</param>
internal sealed record AirportEditorFilletOverlay(IReadOnlyList<AirportEditorFilletCorner> Corners, IReadOnlyList<AirportEditorFilletOrphan> Orphans)
{
    /// <summary>Gets the selected corner, or null when none is.</summary>
    public AirportEditorCornerKey? Selected { get; init; }

    /// <summary>Gets the selected corner's draft pin on arm A, feet, or null when that arm is not pinned.</summary>
    public double? SelectedPinA { get; init; }

    /// <summary>Gets the selected corner's draft pin on arm B, feet, or null when that arm is not pinned.</summary>
    public double? SelectedPinB { get; init; }

    /// <summary>Gets the selected corner's tangent handle being dragged, or null when none is.</summary>
    public AirportEditorTangentDrag? Drag { get; init; }

    /// <summary>The layer of a fillet report.</summary>
    /// <param name="report">The report.</param>
    /// <param name="selected">The selected corner, as the view model holds it (the key of its report row), or null.</param>
    /// <param name="probes">
    /// The force probes made on the report's corners (<see cref="AirportEditorViewModel.ForceProbes"/>), or null for none: a
    /// probed corner's amber dot follows its probe.
    /// </param>
    /// <returns>The layer, or null when the report has nothing to draw.</returns>
    public static AirportEditorFilletOverlay? Of(
        FilletReport report,
        AirportEditorCornerKey? selected,
        IReadOnlyDictionary<AirportEditorCornerKey, FilletSkipReason?>? probes
    )
    {
        ArgumentNullException.ThrowIfNull(report);
        List<AirportEditorFilletCorner> corners = [];
        foreach (FilletCornerReport row in report.Corners)
        {
            if (CornerOf(row, AirportEditorCornerPanel.AppliedOverride(row, report), probes) is { } corner)
            {
                corners.Add(corner);
            }
        }

        List<AirportEditorFilletOrphan> orphans =
        [
            .. report
                .Overrides.Where(o => o.Match != FilletOverrideMatch.Matched)
                .Select(o => new AirportEditorFilletOrphan(
                    new LatLon(o.Override.ApexLat, o.Override.ApexLon),
                    o.Match == FilletOverrideMatch.Ambiguous
                )),
        ];
        return (corners.Count == 0) && (orphans.Count == 0)
            ? null
            : new AirportEditorFilletOverlay(corners, orphans) { Selected = DrawnKeyOf(report, selected) };
    }

    // The selected corner as its report row names it: the drawn corner's key, which lists the arms in the row's order.
    private static AirportEditorCornerKey? DrawnKeyOf(FilletReport report, AirportEditorCornerKey? selected) =>
        (selected is not null) && (report.Corners.FirstOrDefault(selected.Matches) is { } row)
            ? AirportEditorCornerKey.Of(row) ?? selected
            : selected;

    private static AirportEditorFilletCorner? CornerOf(
        FilletCornerReport row,
        FilletOverrideReport? applied,
        IReadOnlyDictionary<AirportEditorCornerKey, FilletSkipReason?>? probes
    )
    {
        if ((!IsDrawn(row, applied)) || (AirportEditorCornerKey.Of(row) is not { } key))
        {
            return null;
        }

        (char? badge, bool overridden, bool rejected) = BadgeOf(applied);
        return new AirportEditorFilletCorner(key, ShapeOf(row))
        {
            TangentA = LatLonOf(row.TangentA),
            TangentB = LatLonOf(row.TangentB),
            PinRangeA = row.PinRangeA,
            PinRangeB = row.PinRangeB,
            ArmPathA = row.ArmPathA,
            ArmPathB = row.ArmPathB,
            Overridden = overridden,
            Forceable = AirportEditorCornerText.CanForce(row, probes?.GetValueOrDefault(key)),
            Badge = badge,
            BadgeRejected = rejected,
        };
    }

    // A through route no override names would mark every straight junction.
    private static bool IsDrawn(FilletCornerReport row, FilletOverrideReport? applied) =>
        (applied is not null) || (row.Outcome != FilletCornerOutcome.Skipped) || (row.SkipReason != FilletSkipReason.Collinear);

    // The badge of the override that names the corner: its letter, whether it applied with an edit (a mint arc), and
    // whether it did not apply (an amber outline).
    private static (char? Badge, bool Overridden, bool Rejected) BadgeOf(FilletOverrideReport? applied)
    {
        if (applied is null)
        {
            return (null, false, false);
        }

        char? badge = AirportEditorCornerText.BadgeLetter(applied);
        bool didApply = applied.Effect == FilletOverrideEffect.Applied;
        return (badge, didApply && (badge is not null), !didApply);
    }

    private static LatLon? LatLonOf(FilletTangent? tangent) => tangent is { } at ? new LatLon(at.Lat, at.Lon) : null;

    private static AirportEditorCornerShape ShapeOf(FilletCornerReport row) =>
        row.Outcome switch
        {
            FilletCornerOutcome.Built => AirportEditorCornerShape.Arc,
            FilletCornerOutcome.ChordDegraded => AirportEditorCornerShape.Chord,
            _ when row.SkipReason == FilletSkipReason.Suppressed => AirportEditorCornerShape.None,
            _ => AirportEditorCornerShape.SkipDot,
        };
}
