using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>The open map's corner fillet overrides: the set it started from, the draft every validation run uses, and its report.</summary>
public sealed partial class AirportEditorViewModel
{
    private CornerFilletOverrides _filletBaseline = CornerFilletOverrides.None;
    private CornerFilletOverrides _filletDraft = CornerFilletOverrides.None;
    private FilletReport _filletReport = FilletReport.Empty;

    /// <summary>
    /// Gets the corner fillet overrides the open map started from: the sidecar catalog's for its airport, set on every open.
    /// </summary>
    public CornerFilletOverrides FilletBaseline => _filletBaseline;

    /// <summary>
    /// Gets the corner fillet overrides every validation run builds the layout with in place of the catalog's: the
    /// <see cref="FilletBaseline"/> on open, until <see cref="ReplaceFilletDraft"/> sets another.
    /// </summary>
    public CornerFilletOverrides FilletDraft => _filletDraft;

    /// <summary>
    /// Gets the fillet pass's per-corner report from the latest published validation, or <see cref="FilletReport.Empty"/>
    /// before the first result of the open map.
    /// </summary>
    public FilletReport FilletReport => _filletReport;

    /// <summary>
    /// Replaces the draft corner fillet overrides and validates the map again with them, debounced and off the UI thread as
    /// a document edit is.
    /// </summary>
    /// <param name="draft">The overrides every later validation run uses.</param>
    internal void ReplaceFilletDraft(CornerFilletOverrides draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        _filletDraft = draft;
        OnPropertyChanged(nameof(FilletDraft));
        StartValidation(debounce: true);
    }

    // An open starts from the catalog's overrides for the map's airport, the set the validation used before it had a draft.
    private void ResetFilletDraft()
    {
        AirportSidecarCatalog sidecars = NavigationDatabase.InstanceOrNull?.AirportSidecars ?? AirportSidecarCatalog.Empty;
        _filletBaseline = sidecars.GetCornerFillets(AirportId ?? MapLayoutId);
        _filletDraft = _filletBaseline;
        OnPropertyChanged(nameof(FilletBaseline));
        OnPropertyChanged(nameof(FilletDraft));
    }

    private void SetFilletReport(FilletReport report)
    {
        _filletReport = report;
        OnPropertyChanged(nameof(FilletReport));
    }
}
