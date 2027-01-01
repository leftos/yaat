using System.Globalization;
using Yaat.Sim;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// Names one fillet corner across validation runs by what the author sees of it, never by a node id (ids renumber on every
/// parse): its pre-fillet apex, its two taxiways and the bearing of each arm from the apex.
/// </summary>
/// <param name="ApexLat">The apex's latitude, degrees.</param>
/// <param name="ApexLon">The apex's longitude, degrees.</param>
/// <param name="TaxiwayA">The first arm's taxiway.</param>
/// <param name="TaxiwayB">The second arm's taxiway.</param>
/// <param name="BearingA">The first arm's true bearing from the apex, degrees.</param>
/// <param name="BearingB">The second arm's true bearing from the apex, degrees.</param>
public sealed record AirportEditorCornerKey(double ApexLat, double ApexLon, string TaxiwayA, string TaxiwayB, double BearingA, double BearingB)
{
    /// <summary>Gets the apex.</summary>
    public LatLon Apex => new(ApexLat, ApexLon);

    /// <summary>The key of a report row's corner.</summary>
    /// <param name="corner">The row.</param>
    /// <returns>The key, or null for a junction-level row, which names no arm pair.</returns>
    public static AirportEditorCornerKey? Of(FilletCornerReport corner)
    {
        ArgumentNullException.ThrowIfNull(corner);
        return corner is { TaxiwayA: { } a, TaxiwayB: { } b, BearingA: { } bearingA, BearingB: { } bearingB }
            ? new AirportEditorCornerKey(corner.ApexLat, corner.ApexLon, a, b, bearingA, bearingB)
            : null;
    }

    /// <summary>Whether a report row is this corner: the same apex, and the same two arms in either order.</summary>
    /// <param name="corner">The row.</param>
    /// <returns>True when the row names this corner.</returns>
    public bool Matches(FilletCornerReport corner)
    {
        if (
            (Of(corner) is not { } other)
            || (Math.Abs(other.ApexLat - ApexLat) > CornerFilletOverride.ApexToleranceDeg)
            || (Math.Abs(other.ApexLon - ApexLon) > CornerFilletOverride.ApexToleranceDeg)
        )
        {
            return false;
        }

        return (SameArm(TaxiwayA, BearingA, other.TaxiwayA, other.BearingA) && SameArm(TaxiwayB, BearingB, other.TaxiwayB, other.BearingB))
            || (SameArm(TaxiwayA, BearingA, other.TaxiwayB, other.BearingB) && SameArm(TaxiwayB, BearingB, other.TaxiwayA, other.BearingA));
    }

    private static bool SameArm(string taxiway, double bearing, string otherTaxiway, double otherBearing) =>
        string.Equals(taxiway.Trim(), otherTaxiway.Trim(), StringComparison.OrdinalIgnoreCase)
        && (Math.Abs((((bearing - otherBearing) % 360.0) + 540.0) % 360.0 - 180.0) <= CornerFilletOverride.BearingToleranceDeg);
}

/// <summary>One label-and-value row of the "Fillet corner" section.</summary>
/// <param name="Name">The row's label.</param>
/// <param name="Value">The row's value.</param>
public sealed record AirportEditorCornerRow(string Name, string Value);

/// <summary>
/// One override of the list of overrides that match no single corner: it matches none (orphaned) or several (ambiguous),
/// so it is never applied.
/// </summary>
/// <param name="TaxiwaysText">Its two taxiways, e.g. <c>A / C</c>.</param>
/// <param name="ApexText">Its saved apex, latitude and longitude.</param>
/// <param name="Detail">
/// For an orphaned override the fillet pass's account of the failed match; for an ambiguous one <c>Matches several corners.</c>
/// </param>
/// <param name="Apex">Its saved apex, where Show on map centers the map.</param>
public sealed record AirportEditorOrphanRow(string TaxiwaysText, string ApexText, string Detail, LatLon Apex)
{
    /// <summary>What an ambiguous override's row reads.</summary>
    public const string AmbiguousDetail = "Matches several corners.";

    /// <summary>The row of an orphaned or ambiguous override.</summary>
    /// <param name="report">The override's report row.</param>
    /// <returns>The row.</returns>
    public static AirportEditorOrphanRow Of(FilletOverrideReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        CornerFilletOverride entry = report.Override;
        string apex = string.Create(CultureInfo.InvariantCulture, $"{entry.ApexLat:F6}, {entry.ApexLon:F6}");
        return new AirportEditorOrphanRow(
            AirportEditorCornerText.Taxiways(entry.TaxiwayA, entry.TaxiwayB),
            apex,
            report.Match == FilletOverrideMatch.Ambiguous ? AmbiguousDetail : report.Detail,
            new LatLon(entry.ApexLat, entry.ApexLon)
        );
    }
}

/// <summary>
/// The Properties panel's read-only "Fillet corner" section for the corner selected in Fillet mode: its taxiways, what the
/// fillet pass did there and why, the radius asked and achieved, the applied override's edits, and the warnings.
/// </summary>
public sealed class AirportEditorCornerPanel
{
    private AirportEditorCornerPanel(FilletCornerReport corner, FilletOverrideReport? applied)
    {
        TaxiwaysText = AirportEditorCornerText.Taxiways(corner.TaxiwayA, corner.TaxiwayB);
        OutcomeText = AirportEditorCornerText.Outcome(corner.Outcome);
        WhyText = corner.SkipReason is { } reason ? AirportEditorCornerText.SkipReason(reason) : null;
        RadiusText = AirportEditorCornerText.Radius(corner.RequestedRadiusFt, corner.AchievedRadiusFt);
        OverrideText = applied is null ? "None" : AirportEditorCornerText.Edits(applied.Override);
        RejectedText = applied is null ? null : AirportEditorCornerText.Refusal(applied);
        Warnings = [.. corner.Warnings, .. applied?.Warnings ?? []];
        List<AirportEditorCornerRow> rows = [new("Taxiways", TaxiwaysText), new("Outcome", OutcomeText)];
        if (WhyText is not null)
        {
            rows.Add(new AirportEditorCornerRow("Reason", WhyText));
        }

        if (RadiusText is not null)
        {
            rows.Add(new AirportEditorCornerRow("Radius", RadiusText));
        }

        rows.Add(new AirportEditorCornerRow("Override", OverrideText));
        Rows = rows;
    }

    /// <summary>Gets the section's heading.</summary>
    public string Title => $"Fillet corner {TaxiwaysText}";

    /// <summary>Gets the corner's two taxiways, e.g. <c>A / B</c>.</summary>
    public string TaxiwaysText { get; }

    /// <summary>Gets what the pass did: <c>Built</c>, <c>Chord: too tight to round</c> or <c>Skipped</c>.</summary>
    public string OutcomeText { get; }

    /// <summary>Gets why the corner has no arc, in words, or null for a built corner.</summary>
    public string? WhyText { get; }

    /// <summary>Gets the radius asked and achieved, e.g. <c>asked 150 ft, achieved 133 ft</c>, or null when neither is known.</summary>
    public string? RadiusText { get; }

    /// <summary>Gets the applied override's edits, e.g. <c>Radius 150 ft, Force</c>, or <c>None</c> when no override names it.</summary>
    public string OverrideText { get; }

    /// <summary>Gets why the override did not apply, or null when it applied or there is none.</summary>
    public string? RejectedText { get; }

    /// <summary>Gets the pass's warnings for the corner, then the override's ignored edits.</summary>
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>Gets the label-and-value rows: Taxiways, Outcome, Why and Radius when known, and Override.</summary>
    public IReadOnlyList<AirportEditorCornerRow> Rows { get; }

    /// <summary>The section for a corner of a report.</summary>
    /// <param name="corner">The corner's row.</param>
    /// <param name="report">The report the row belongs to, whose overrides the row indexes.</param>
    /// <returns>The section.</returns>
    public static AirportEditorCornerPanel Of(FilletCornerReport corner, FilletReport report)
    {
        ArgumentNullException.ThrowIfNull(corner);
        ArgumentNullException.ThrowIfNull(report);
        return new AirportEditorCornerPanel(corner, AppliedOverride(corner, report));
    }

    /// <summary>The override a corner row names, or null when none does.</summary>
    /// <param name="corner">The corner's row.</param>
    /// <param name="report">The report the row belongs to.</param>
    /// <returns>The override's report row, or null.</returns>
    internal static FilletOverrideReport? AppliedOverride(FilletCornerReport corner, FilletReport report) =>
        (corner.AppliedOverrideIndex is int index) && (index >= 0) && (index < report.Overrides.Count) ? report.Overrides[index] : null;
}

/// <summary>The words the Fillet mode uses for a corner's outcome, skip reason, radius and override.</summary>
public static class AirportEditorCornerText
{
    private static readonly Dictionary<FilletSkipReason, string> SkipReasons = new()
    {
        [FilletSkipReason.ShapePoint] = "The junction is a shape point of a hand-drawn arc.",
        [FilletSkipReason.Ineligible] =
            "YAAT rounds no corner at this kind of junction: a bend in one taxiway, a lone runway edge or a point on a runway centerline.",
        [FilletSkipReason.JunctionSkipped] = "The junction has no corner to fillet.",
        [FilletSkipReason.NoCornerPairs] = "No corner of this junction leaves room for an arc.",
        [FilletSkipReason.SameFarNode] = "Both arms lead to the same next point.",
        [FilletSkipReason.Collinear] = "The arms are close to straight: a through route.",
        [FilletSkipReason.BelowMinAngle] = "The turn is too shallow to fillet.",
        [FilletSkipReason.NearHairpin] = "The arms are nearly parallel: a hairpin no aircraft turns through.",
        [FilletSkipReason.RadiusFloor] = "The arms leave room only for an arc tighter than YAAT's minimum radius.",
        [FilletSkipReason.DegenerateRadius] = "There is only room for an arc that is too tight, so YAAT joins the arms with a straight line.",
        [FilletSkipReason.NoOwningCut] = "YAAT found no point on one arm where this arc could start.",
        [FilletSkipReason.CoincidentCuts] = "The arc would start and end at the same point.",
        [FilletSkipReason.Deduplicated] = "Another corner's arc joins the same two points and was kept instead.",
        [FilletSkipReason.UnresolvedEndpoint] = "One end of the arc meets no point of the taxiway.",
        [FilletSkipReason.Suppressed] = "An override removes this fillet: the corner stays sharp.",
        [FilletSkipReason.Unsteerable] = "The forced arc would be tighter than an aircraft can steer.",
        [FilletSkipReason.NoTurn] = "The arms turn less than one degree: there is no corner to round.",
        [FilletSkipReason.SharedArmClearGap] = "The forced arc would end too close to the next junction's arc.",
        [FilletSkipReason.PinTooClose] = "A pinned tangent point is too close to the apex.",
        [FilletSkipReason.PinBeyondArm] = "A pinned tangent point reaches too near the far end of its arm.",
        [FilletSkipReason.PinConflict] = "Two pinned tangent points would merge into one.",
        [FilletSkipReason.PinPastIntersection] = "A pinned tangent point reaches past where another taxiway joins its arm.",
        [FilletSkipReason.PinOverlapsNeighbour] = "A pinned tangent point runs into the next junction's arc on the arm they share.",
        [FilletSkipReason.PinOnNode] = "A pinned tangent point lands on an existing node.",
    };

    // The refusals of a pinned tangent: an override rejected for one of them is badged P, any other refusal F.
    private static readonly HashSet<FilletSkipReason> PinReasons =
    [
        FilletSkipReason.PinTooClose,
        FilletSkipReason.PinBeyondArm,
        FilletSkipReason.PinConflict,
        FilletSkipReason.PinPastIntersection,
        FilletSkipReason.PinOverlapsNeighbour,
        FilletSkipReason.PinOnNode,
    ];

    /// <summary>A skip reason in one plain sentence.</summary>
    /// <param name="reason">The reason.</param>
    /// <returns>The sentence, or the reason's name for a value the editor does not know.</returns>
    public static string SkipReason(FilletSkipReason reason) => SkipReasons.TryGetValue(reason, out string? text) ? text : reason.ToString();

    /// <summary>
    /// Whether a Force override bypasses a skip reason (<see cref="FilletCornerReport.ForceBypasses"/>): the first filter,
    /// before the fillet pass's own verdict on the forced corner (<see cref="FilletCornerReport.ForceRefusal"/>).
    /// </summary>
    /// <param name="reason">The reason.</param>
    /// <returns>True when forcing the corner could build it.</returns>
    public static bool IsForceable(FilletSkipReason reason) => FilletCornerReport.ForceBypasses(reason);

    /// <summary>The Force toggle's tooltip while the fillet pass checks whether a force would build the corner.</summary>
    public const string ForceCheckingTip = "Checking whether Force can build this corner\u2026";

    /// <summary>The Force toggle's tooltip when the fillet pass's check of a forced corner threw.</summary>
    public const string ForceCheckFailedTip = "Force can't build this corner: the check failed (see the log).";

    /// <summary>The Force toggle's tooltip where it can act.</summary>
    public const string ForceTip = "Round this corner although YAAT skipped it.";

    /// <summary>What a pin read-out shows for an arm with no pin.</summary>
    public const string NotPinned = "Not pinned";

    /// <summary>
    /// Whether Force might build a corner, as far as the fillet pass can say without a plan
    /// (<see cref="FilletArcGenerator.PreJudgeForce"/> leaves it undecided): only a probe can tell.
    /// </summary>
    /// <param name="corner">The corner's report row.</param>
    /// <returns>True when forcing the corner might build it.</returns>
    public static bool CanForce(FilletCornerReport corner) => !FilletArcGenerator.PreJudgeForce(corner, out _);

    /// <summary>
    /// Whether Force would build a corner: it passes <see cref="CanForce(FilletCornerReport)"/> and the fillet pass's probe of
    /// the forced corner (<see cref="FilletArcGenerator.ForceRefusal(string, string, string, LayoutInputs, FilletCornerReport)"/>)
    /// found no refusal.
    /// </summary>
    /// <param name="corner">The corner's report row.</param>
    /// <param name="probed">The probe's refusal, or null when it found none or the corner was not probed.</param>
    /// <returns>True when forcing the corner would build it.</returns>
    public static bool CanForce(FilletCornerReport corner, FilletSkipReason? probed) => CanForce(corner) && (probed is null);

    /// <summary>Why Force cannot build a corner: the probe's refusal, else the verdict made without a plan, else its skip.</summary>
    /// <param name="corner">The corner's report row.</param>
    /// <param name="probed">The probe's refusal, or null.</param>
    /// <returns>The reason, or null for a corner the pass built.</returns>
    public static FilletSkipReason? ForceRefusalOf(FilletCornerReport corner, FilletSkipReason? probed)
    {
        ArgumentNullException.ThrowIfNull(corner);
        return probed ?? (FilletArcGenerator.PreJudgeForce(corner, out FilletSkipReason? judged) ? judged : corner.SkipReason);
    }

    /// <summary>The Force toggle's tooltip where it cannot act: why the corner cannot be forced.</summary>
    /// <param name="reason">Why the pass skipped the corner, or null for a corner it built.</param>
    /// <returns>E.g. <c>Force can't build this corner: Both arms lead to the same next point.</c></returns>
    public static string ForceRefusal(FilletSkipReason? reason) =>
        $"Force can't build this corner: {(reason is { } skip ? SkipReason(skip) : "it already has a fillet.")}";

    /// <summary>A pin read-out.</summary>
    /// <param name="pinFt">The pinned distance from the apex, feet, or null.</param>
    /// <returns>E.g. <c>40 ft</c>, or <see cref="NotPinned"/>.</returns>
    public static string Pin(double? pinFt) => pinFt is { } pin ? string.Create(CultureInfo.InvariantCulture, $"{pin:0} ft") : NotPinned;

    /// <summary>The dragged tangent handle's read-out.</summary>
    /// <param name="taxiway">The dragged arm's taxiway.</param>
    /// <param name="distanceFt">The handle's distance from the apex, feet.</param>
    /// <param name="range">The distances a pin on the arm may take.</param>
    /// <returns>E.g. <c>Pin on A 120 ft  (5–380 ft)</c>.</returns>
    public static string DragReadout(string taxiway, double distanceFt, FilletPinRange range)
    {
        ArgumentNullException.ThrowIfNull(range);
        return string.Create(CultureInfo.InvariantCulture, $"Pin on {taxiway.Trim()} {distanceFt:0} ft  ({range.MinFt:0}\u2013{range.MaxFt:0} ft)");
    }

    /// <summary>The mirrored tangent handle's read-out while the other arm's handle is dragged.</summary>
    /// <param name="taxiway">The mirrored arm's taxiway.</param>
    /// <param name="distanceFt">The mirrored handle's distance from the apex, feet.</param>
    /// <returns>E.g. <c>B mirrors: 120 ft</c>.</returns>
    public static string MirrorReadout(string taxiway, double distanceFt) =>
        string.Create(CultureInfo.InvariantCulture, $"{taxiway.Trim()} mirrors: {distanceFt:0} ft");

    /// <summary>A corner's two taxiways, e.g. <c>A / B</c>.</summary>
    /// <param name="taxiwayA">The first arm's taxiway.</param>
    /// <param name="taxiwayB">The second arm's taxiway.</param>
    /// <returns>The pair.</returns>
    public static string Taxiways(string? taxiwayA, string? taxiwayB) => $"{taxiwayA?.Trim()} / {taxiwayB?.Trim()}";

    /// <summary>What the pass did at a corner.</summary>
    /// <param name="outcome">The outcome.</param>
    /// <returns><c>Built</c>, <c>Chord: too tight to round</c> or <c>Skipped</c>.</returns>
    public static string Outcome(FilletCornerOutcome outcome) =>
        outcome switch
        {
            FilletCornerOutcome.Built => "Built",
            FilletCornerOutcome.ChordDegraded => "Chord: too tight to round",
            _ => "Skipped",
        };

    /// <summary>The radius asked of a corner and the one built.</summary>
    /// <param name="requestedFt">The radius asked, feet, or null.</param>
    /// <param name="achievedFt">The radius built, feet, or null.</param>
    /// <returns><c>asked 150 ft, achieved 133 ft</c>, either half alone, or null when neither is known.</returns>
    public static string? Radius(double? requestedFt, double? achievedFt)
    {
        string? asked = requestedFt is { } r ? string.Create(CultureInfo.InvariantCulture, $"asked {r:0} ft") : null;
        string? achieved = achievedFt is { } a ? string.Create(CultureInfo.InvariantCulture, $"achieved {a:0} ft") : null;
        string[] parts = [.. new[] { asked, achieved }.OfType<string>()];
        return parts.Length == 0 ? null : string.Join(", ", parts);
    }

    /// <summary>An override's edits, in the order the inspector lists them.</summary>
    /// <param name="entry">The override.</param>
    /// <returns>E.g. <c>Radius 150 ft, Force</c>, or <c>No edits</c>.</returns>
    public static string Edits(CornerFilletOverride entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var parts = new List<string>();
        if (entry.Suppress)
        {
            parts.Add("Remove fillet");
        }

        if (entry.RadiusFt is { } radius)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"Radius {radius:0} ft"));
        }

        if (entry.Force)
        {
            parts.Add("Force");
        }

        AddPin(parts, entry.TaxiwayA, entry.TangentAFt);
        AddPin(parts, entry.TaxiwayB, entry.TangentBFt);
        return parts.Count == 0 ? "No edits" : string.Join(", ", parts);
    }

    /// <summary>Why a matched override did not apply.</summary>
    /// <param name="report">The override's report row.</param>
    /// <returns>The refusal in words, or null when the override applied.</returns>
    public static string? Refusal(FilletOverrideReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.Effect switch
        {
            FilletOverrideEffect.NotReachable => "Not applied: YAAT rounds no corner at this junction.",
            FilletOverrideEffect.Rejected => RejectedText(report),
            _ => null,
        };
    }

    /// <summary>The letter a corner's override badge carries.</summary>
    /// <param name="report">The override's report row.</param>
    /// <returns>
    /// For a rejected override <c>P</c> when a pin was refused, else <c>F</c>; otherwise <c>S</c> (removed), <c>F</c>
    /// (force), <c>P</c> (pins) or <c>R</c> (radius), the first the override asks for, or null when it asks for none.
    /// </returns>
    public static char? BadgeLetter(FilletOverrideReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.Effect == FilletOverrideEffect.Rejected)
        {
            return (report.RejectedReason is { } reason) && PinReasons.Contains(reason) ? 'P' : 'F';
        }

        return AppliedLetter(report.Override.AsApplied());
    }

    // The first edit an applied override asks for: S (removed), F (force), P (pins) or R (radius); null for none.
    private static char? AppliedLetter(CornerFilletOverride applied)
    {
        if (applied.Suppress)
        {
            return 'S';
        }

        if (applied.Force)
        {
            return 'F';
        }

        if ((applied.TangentAFt is not null) || (applied.TangentBFt is not null))
        {
            return 'P';
        }

        return applied.RadiusFt is not null ? 'R' : null;
    }

    private static string RejectedText(FilletOverrideReport report)
    {
        string reason = report.RejectedReason is { } rejected ? SkipReason(rejected) : "YAAT could not build it.";
        string radius = report.RejectedRadiusFt is { } r ? string.Create(CultureInfo.InvariantCulture, $" Tightest radius {r:0} ft.") : "";
        return $"Override rejected: {reason}{radius}";
    }

    private static void AddPin(List<string> parts, string taxiway, double? pinFt)
    {
        if (pinFt is { } pin)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"Pin on {taxiway} {pin:0} ft"));
        }
    }
}
