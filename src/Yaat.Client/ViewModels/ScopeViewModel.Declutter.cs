using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Yaat.Client.Views.Scope.Toolbar;

namespace Yaat.Client.ViewModels;

/// <summary>
/// ERAM's declutter level, as CRC's: 0 hides nothing, 1 the toolbar, 2 also the lists, 3 also the MCA, the response area and
/// the time view, and stops the Radar's entry keys. Per Scope, kept in pref sets and the saved state; on the STARS layout it
/// has no effect. YAAT's level 1 hides the ERAM bar and its SHOW tile (<see cref="IsBarDecluttered"/>), 2 the CRR view docked
/// or floating (<see cref="HidesCrrView"/>, its open state kept), 3 the entry boxes and the clock line
/// (<see cref="HidesEntryBoxesAndClock"/>), the weather lines staying; targets, datablocks, maps and the YAAT-only views never
/// change.
/// </summary>
public sealed partial class ScopeViewModel
{
    /// <summary>The highest declutter level, which also stops the Radar's entry keys.</summary>
    internal const int MaxDeclutterLevel = 3;

    /// <summary>The declutter level, 0 to <see cref="MaxDeclutterLevel"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBarDecluttered))]
    private int _declutterLevel;

    /// <summary>
    /// Whether the declutter level hides the bar, SHOW tile included: level 1 and up on the ERAM bar. The user's
    /// <see cref="IsBarHidden"/> is left as it is, so level 0 shows what it says again; the STARS DCB and Mixed's classic bar
    /// never declutter.
    /// </summary>
    public bool IsBarDecluttered => (BarKind == ScopeBarKind.Eram) && (DeclutterLevel >= 1);

    /// <summary>Whether the declutter level hides the CRR view, docked or floating: level 2 and up on the ERAM layout.</summary>
    internal bool HidesCrrView => IsEramEntryLayout && (DeclutterLevel >= 2);

    /// <summary>
    /// Whether the declutter level hides the ERAM entry boxes (the MCA and the response area) and the clock line: level 3 on
    /// the ERAM layout (ERAM and Mixed).
    /// </summary>
    internal bool HidesEntryBoxesAndClock => IsEramEntryLayout && (DeclutterLevel == MaxDeclutterLevel);

    /// <summary>
    /// Whether the Radar's entry takes no keys and no typing: declutter level 3 on the ERAM layout (ERAM and Mixed), where only
    /// a key that fires on its release (Ctrl+Shift+D) still acts.
    /// </summary>
    internal bool BlocksEntryKeys => HidesEntryBoxesAndClock;

    /// <summary>Whether <paramref name="level"/> is a declutter level, 0 to <see cref="MaxDeclutterLevel"/>.</summary>
    internal static bool IsDeclutterLevel(int level) => level is >= 0 and <= MaxDeclutterLevel;

    /// <summary>
    /// Sets the declutter level to <paramref name="level"/>, as <c>.scope declutter</c> and a pref set do; a level outside 0 to
    /// <see cref="MaxDeclutterLevel"/> keeps the current one with a warning.
    /// </summary>
    internal void ApplyDeclutterLevel(int level)
    {
        if (IsDeclutterLevel(level))
        {
            DeclutterLevel = level;
            return;
        }

        Log.ADeclutterLevelOfIsNot(level, MaxDeclutterLevel, DeclutterLevel);
    }

    /// <summary>Steps the declutter level to the next one, 0 after <see cref="MaxDeclutterLevel"/>, as ERAM's Ctrl+Shift+D does.</summary>
    internal void StepDeclutter() => DeclutterLevel = (DeclutterLevel + 1) % (MaxDeclutterLevel + 1);

    // The CRR view shows or hides with the level.
    partial void OnDeclutterLevelChanged(int value) => SyncViewCollections();
}

internal static partial class ScopeViewModelDeclutterLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "A declutter level of {Value} is not one the scope takes (0 to {Max}); keeping {Current}")]
    internal static partial void ADeclutterLevelOfIsNot(this ILogger logger, int value, int max, int current);
}
