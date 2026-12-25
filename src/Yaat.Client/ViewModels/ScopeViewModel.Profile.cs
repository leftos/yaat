using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Client.Views.Scope.Toolbar;

namespace Yaat.Client.ViewModels;

/// <summary>
/// The Scope's profile: the room's profile (<see cref="MainViewModel.ScopeProfile"/>), applied to this scope whenever it
/// changes. Applying one orders the toolbar's buttons and the views by the profile's lists; the profile and the room's
/// datablock setting (<see cref="MainViewModel.ScopeDatablock"/>) pick the datablock look (<see cref="TemplateId"/>). Until the
/// room has a profile the scope runs the STARS profile.
/// </summary>
public sealed partial class ScopeViewModel
{
    // The toolbar name of the TEMPLATE button the profile replaced; a profile's toolbar list naming it is not warned about.
    private const string RetiredTemplateButton = "template";

    /// <summary>The kind of the profile the scope shows; the toolbar's PROFILE button names it.</summary>
    [ObservableProperty]
    private ScopeProfileKind _profileKind = ScopeProfileKind.Stars;

    /// <summary>The room's datablock setting the scope draws with; the toolbar's DATABLOCK button names it.</summary>
    [ObservableProperty]
    private ScopeDatablockKind _datablockKind;

    /// <summary>
    /// Whether the scope draws its range ring (<see cref="ShowRangeRing"/>, <see cref="RangeRingSizeNm"/> and
    /// <see cref="RangeRingCenter"/>); false under the ERAM profile, which has no range rings, while the saved settings stay
    /// and draw again under STARS or Mixed.
    /// </summary>
    public bool ShowsRangeRings => ProfileKind != ScopeProfileKind.Eram;

    /// <summary>The bar the scope shows, picked from <see cref="ProfileKind"/>.</summary>
    [ObservableProperty]
    private ScopeBarKind _barKind = ScopeBarKind.Stars;

    /// <summary>The bar's top-level buttons, left to right, in the order the profile gives them; every button is on it.</summary>
    [ObservableProperty]
    private IReadOnlyList<ScopeButton> _toolbarButtons = ScopeToolbarButtons.All;

    /// <summary>The profile the scope shows, as its file holds it.</summary>
    internal ScopeProfile Profile { get; private set; } = ScopeProfileStore.Shipped(ScopeProfileKind.Stars);

    /// <summary>The store the scope reads the profile files from, or null to use the shipped profiles.</summary>
    internal ScopeProfileStore? ProfileStore { get; }

    /// <summary>
    /// Applies a pref set's profile name <paramref name="kind"/>, as <c>.scope pref load</c> does: a known name switches the
    /// room's profile, saved for no position type; an unknown one is kept as it is with a warning.
    /// </summary>
    /// <returns>The note the load's echo adds when the profile changed, else empty.</returns>
    internal string ApplyPrefSetProfile(string kind)
    {
        if (!ScopeProfilePicker.TryParseKind(kind, out ScopeProfileKind parsed))
        {
            Log.APrefSetNamesUnknownProfile(kind, ProfileKind);
            return "";
        }

        if (parsed == Main.ScopeProfile)
        {
            return "";
        }

        Main.SetScopeProfileFromPrefSet(parsed);
        return $"; {MainViewModel.ScopeProfileEcho(parsed)}";
    }

    /// <summary>
    /// Applies a pref set's datablock setting name <paramref name="name"/>, as <c>.scope pref load</c> does: a known name
    /// switches the room's datablock setting, saved for no position type; an unknown one is kept as it is with a warning.
    /// </summary>
    /// <returns>The note the load's echo adds when the datablock setting changed, else empty.</returns>
    internal string ApplyPrefSetDatablock(string name)
    {
        if (!ScopeProfilePicker.TryParseDatablock(name, out ScopeDatablockKind parsed))
        {
            Log.APrefSetNamesUnknownDatablock(name, DatablockKind);
            return "";
        }

        if (parsed == Main.ScopeDatablock)
        {
            return "";
        }

        Main.SetScopeDatablockFromPrefSet(parsed);
        return $"; {MainViewModel.ScopeDatablockEcho(parsed)}";
    }

    /// <summary>
    /// Run by the constructor before its seed and whenever the room's profile changes: the room's profile when it has one,
    /// else the STARS profile (its order, bands and bar) without writing it to the room, and the room's datablock setting;
    /// either way <see cref="TemplateId"/> is announced.
    /// </summary>
    private void InitProfile()
    {
        ScopeProfileKind kind = Main.ScopeProfile ?? ScopeProfileKind.Stars;
        DatablockKind = Main.ScopeDatablock;
        ApplyProfileOrder(ProfileFor(kind), kind);
        OnPropertyChanged(nameof(TemplateId));
        OnPropertyChanged(nameof(SymbolTemplateId));
    }

    /// <summary>Follows the room's profile; a cleared one brings back the STARS profile.</summary>
    private void OnMainScopeProfileChanged() => InitProfile();

    // The single-argument OnProfileKindChanged is ScopeViewModel.Measure's; this overload announces the derived looks.
    partial void OnProfileKindChanged(ScopeProfileKind oldValue, ScopeProfileKind newValue)
    {
        EntryCaret = EntryText.Length;
        OnPropertyChanged(nameof(TemplateId));
        OnPropertyChanged(nameof(SymbolTemplateId));
        OnPropertyChanged(nameof(ShowsRangeRings));
        RangeNm = Math.Clamp(RangeNm, ProfileMinRangeNm, ProfileMaxRangeNm);

        // ERAM has no range rings, so an armed PLACE RR has nothing to place.
        if (newValue == ScopeProfileKind.Eram)
        {
            IsPlacingRangeRing = false;
        }

        // The declutter level hides the CRR view on the ERAM layout only.
        SyncViewCollections();

        // The ERAM profile draws the current GeoMap, the others the on toggles.
        OnMapsChanged();

        // The home centre and so OFF CNTR follow the profile.
        SyncOffCenter();
    }

    partial void OnDatablockKindChanged(ScopeDatablockKind value) => OnPropertyChanged(nameof(TemplateId));

    private ScopeProfile ProfileFor(ScopeProfileKind kind) => ProfileStore?.Get(kind) ?? ScopeProfileStore.Shipped(kind);

    /// <summary>
    /// Makes <paramref name="profile"/> the shown one and orders the bar and the views by it, with one warning for the names
    /// it gives that are none. The retired TEMPLATE button's name, which an old copy of a profile file's toolbar list may
    /// still hold, is skipped there without a warning; a view of that name is warned of like any other.
    /// </summary>
    private void ApplyProfileOrder(ScopeProfile profile, ScopeProfileKind kind)
    {
        Profile = profile;
        ProfileKind = kind;
        ScopeBarKind barKind = ScopeBarPicker.KindFor(kind);

        // A tray left open on the bar being replaced (TOOLS arms the ring tool) closes with it.
        if (barKind != BarKind)
        {
            OpenMenu = null;
        }

        BarKind = barKind;
        RecomputeBand();
        List<string> unknown = [];
        IReadOnlyList<ScopeButton> buttons = ScopeProfilePicker.Order(ScopeToolbarButtons.All, profile.Toolbar, ScopeToolbarButtons.NameOf, unknown);
        unknown.RemoveAll(name => string.Equals(name, RetiredTemplateButton, StringComparison.OrdinalIgnoreCase));
        if (!buttons.SequenceEqual(ToolbarButtons))
        {
            ToolbarButtons = buttons;
        }

        OrderViews([.. ScopeProfilePicker.Order(_allViews, profile.Views, view => view.Name, unknown)]);
        if (unknown.Count > 0)
        {
            Log.ScopeProfileNamesUnknownButtonsOr(profile.Name, string.Join(", ", unknown));
        }
    }

    /// <summary>Makes <paramref name="ordered"/> the views' dock order, re-sorting the open ones.</summary>
    private void OrderViews(ScopeDockViewModel[] ordered)
    {
        if (ordered.SequenceEqual(_allViews))
        {
            return;
        }

        _allViews = ordered;
        _openViews.Sort((a, b) => Array.IndexOf(_allViews, a).CompareTo(Array.IndexOf(_allViews, b)));
        SyncViewCollections();
    }
}

internal static partial class ScopeViewModelProfileLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "A pref set names unknown profile '{Kind}'; keeping {Current}")]
    internal static partial void APrefSetNamesUnknownProfile(this ILogger logger, string kind, ScopeProfileKind current);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pref set names unknown datablock '{Datablock}'; keeping {Current}")]
    internal static partial void APrefSetNamesUnknownDatablock(this ILogger logger, string datablock, ScopeDatablockKind current);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scope profile '{Profile}' names unknown buttons or views {Names}; skipping them")]
    internal static partial void ScopeProfileNamesUnknownButtonsOr(this ILogger logger, string profile, string names);
}
