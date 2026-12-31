using Yaat.Client.Views.Authoring;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data;

namespace Yaat.Client.ViewModels.Authoring;

/// <remarks>
/// Helipad flags: the selected parking's checkbox lists its name under the airport sidecar's <c>helipads</c>, kept in the
/// editor until Write sidecar writes it. The map file and the undo history never hold it. The layout the editor validates
/// is built with the effective set: the sidecar's list with the unwritten flags applied.
/// </remarks>
public sealed partial class AirportEditorViewModel
{
    // Stand name (upper case) to true to list it, false to unlist it; only stands that differ from the baseline.
    private readonly Dictionary<string, bool> _pendingHelipads = new(StringComparer.OrdinalIgnoreCase);

    // The helipads the airport's sidecar in the checkout lists today, else the app's loaded catalog's.
    private HashSet<string> _helipadBaseline = new(StringComparer.OrdinalIgnoreCase);

    // Stands the airport's other sidecars list, each with the files that list it: they are helipads whatever the target says.
    private IReadOnlyDictionary<string, IReadOnlyList<string>> _otherHelipads = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>Gets a value indicating whether the selection is a named parking, which can be flagged as a helipad.</summary>
    public bool CanFlagHelipad => SelectedParkingName() is not null;

    /// <summary>Gets a value indicating whether the selected parking is a helipad, by the target sidecar or any other one of the airport.</summary>
    public bool IsSelectedParkingHelipad
    {
        get
        {
            if (SelectedParkingName() is not { } stand)
            {
                return false;
            }

            EnsureBaseline();
            return EffectiveHelipads().Contains(stand);
        }
    }

    /// <summary>
    /// Lists the selected parking in the target sidecar, or unlists it when that file already lists it, as a click on the
    /// Properties-panel checkbox does. A stand only another sidecar lists stays as it is.
    /// </summary>
    public void ToggleSelectedHelipad()
    {
        if (SelectedParkingName() is not { } stand)
        {
            return;
        }

        // The target file's state, not the shown one: a stand another sidecar lists shows checked whatever the target says.
        EnsureBaseline();
        SetHelipadFlag(stand, !TargetHelipads().Contains(stand));
    }

    /// <summary>Flags a parking as a helipad, or clears the flag, as the Properties-panel checkbox does.</summary>
    /// <param name="stand">The parking's name.</param>
    /// <param name="flagged">True to list it under <c>helipads</c>.</param>
    /// <returns>The refusal, or null when the flag is as asked.</returns>
    public string? SetHelipadFlag(string stand, bool flagged)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stand);
        if (Document is not { } document)
        {
            return "No map is open.";
        }

        string name = stand.Trim().ToUpperInvariant();
        if (!ParkingNames(document).Contains(name))
        {
            return $"{name} is not a parking stand of this map.";
        }

        EnsureBaseline();
        // A stand only another sidecar lists is already a helipad: flagging it must not copy it into the target file.
        bool wanted = flagged && (_helipadBaseline.Contains(name) || (!_otherHelipads.ContainsKey(name)));
        if (wanted == TargetHelipads().Contains(name))
        {
            NotifyHelipadSelection();
            return null;
        }

        if (wanted == _helipadBaseline.Contains(name))
        {
            _pendingHelipads.Remove(name);
        }
        else
        {
            _pendingHelipads[name] = wanted;
        }

        HelipadsChanged();
        RebuildGateAreaPanel();
        StartValidation(debounce: true);
        return null;
    }

    private string? SelectedParkingName() =>
        (SelectedFeature is { FeatureType: "parking" } feature) && (AirportEditorScene.NameOf(feature)?.Trim() is { Length: > 0 } name) ? name : null;

    private static HashSet<string> ParkingNames(AirportMapDocument document) =>
        new(
            document.Features.Where(f => f.FeatureType == "parking").Select(f => AirportEditorScene.NameOf(f)?.Trim()).OfType<string>(),
            StringComparer.OrdinalIgnoreCase
        );

    // A flag for a name that is no parking of the map any more is dropped: a deleted or renamed stand keeps none.
    private void DropGoneHelipads()
    {
        if ((_pendingHelipads.Count == 0) || (Document is not { } document))
        {
            return;
        }

        HashSet<string> parkings = ParkingNames(document);
        foreach (string name in _pendingHelipads.Keys.Where(name => !parkings.Contains(name)).ToList())
        {
            _pendingHelipads.Remove(name);
        }
    }

    // The stands that are helipads: the target file's once the unwritten flags are applied, and every other sidecar's.
    private HashSet<string> EffectiveHelipads()
    {
        HashSet<string> effective = TargetHelipads();
        effective.UnionWith(_otherHelipads.Keys);
        return effective;
    }

    // The stands the target file lists once the unwritten flags are applied to the baseline.
    private HashSet<string> TargetHelipads()
    {
        var effective = new HashSet<string>(_helipadBaseline, StringComparer.OrdinalIgnoreCase);
        foreach ((string name, bool flagged) in _pendingHelipads)
        {
            if (flagged)
            {
                effective.Add(name);
            }
            else
            {
                effective.Remove(name);
            }
        }

        return effective;
    }

    // Reads the baseline beside the marks'; a pending flag the new baseline already gives is no longer pending.
    private void LoadHelipadBaseline()
    {
        IReadOnlySet<string>? read = AirportSidecarWriter.ReadHelipads(SidecarCheckoutFolder()?.Trim(), AirportId, _imageryArtccId);
        AirportSidecarCatalog catalog = NavigationDatabase.InstanceOrNull?.AirportSidecars ?? AirportSidecarCatalog.Empty;
        IEnumerable<string> listed = read ?? (IEnumerable<string>)catalog.GetHelipads(AirportId ?? MapLayoutId);
        _helipadBaseline = new HashSet<string>(listed.Select(name => name.Trim().ToUpperInvariant()), StringComparer.OrdinalIgnoreCase);
        _otherHelipads = AirportSidecarWriter.ReadOtherHelipadListings(SidecarCheckoutFolder()?.Trim(), AirportId, _imageryArtccId);
        List<string> settled =
        [
            .. _pendingHelipads
                .Where(pair => (pair.Value == _helipadBaseline.Contains(pair.Key)) || (pair.Value && _otherHelipads.ContainsKey(pair.Key)))
                .Select(pair => pair.Key),
        ];
        foreach (string name in settled)
        {
            _pendingHelipads.Remove(name);
        }

        HelipadsChanged();
    }

    private void DiscardHelipadEdits()
    {
        if (_pendingHelipads.Count == 0)
        {
            return;
        }

        _pendingHelipads.Clear();
        HelipadsChanged();
        StartValidation(debounce: true);
    }

    private void ForgetHelipads()
    {
        _pendingHelipads.Clear();
        _helipadBaseline = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _otherHelipads = new Dictionary<string, IReadOnlyList<string>>();
    }

    // Every change of the document comes through here (the selection rows are rebuilt for it), so the pruning does too.
    private void NotifyHelipadSelection()
    {
        DropGoneHelipads();
        OnPropertyChanged(nameof(CanFlagHelipad));
        OnPropertyChanged(nameof(IsSelectedParkingHelipad));
    }

    private void HelipadsChanged()
    {
        NotifyHelipadSelection();
        OnPropertyChanged(nameof(HasUnwrittenSidecarChanges));
        WriteSidecarCommand.NotifyCanExecuteChanged();
    }
}
