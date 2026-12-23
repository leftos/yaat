using Xunit;
using Yaat.Client.Views.Scope;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// Pins CRC's RADAR FILTER re-admits (YAAT-4059) on <see cref="EramAltitudeFilter"/>: each flag only brings back what the
/// altitude limits or the no-Mode-C rule leave out. ALL PRIM re-admits a primary target and its history, SELECT BEACON a
/// target and history whose code the QB list holds, ALL LDBS every LDB, PR LDB and UNP LDB the LDB of a listed paired or
/// unpaired track, and NON MODE-C nothing.
/// </summary>
public class EramRadarFilterTests
{
    private static readonly EramAltitudeLimits Limits = new(100, 230);

    private static readonly Dictionary<string, EramFilterSubject> Subjects = new()
    {
        // A primary-only target (no Mode C), unpaired, its code not listed; then with its code listed (which a non-replying
        // transponder sends none of, so it is never beacon-selected), an FDB, a conflict.
        ["primary"] = new(null, HasFdb: false, InConflict: false, IsPrimary: true, IsPaired: false, BeaconSelected: false),
        ["primaryListed"] = new(null, HasFdb: false, InConflict: false, IsPrimary: true, IsPaired: false, BeaconSelected: false),
        ["primaryFdb"] = new(null, HasFdb: true, InConflict: false, IsPrimary: true, IsPaired: false, BeaconSelected: false),
        ["primaryConflict"] = new(null, HasFdb: false, InConflict: true, IsPrimary: true, IsPaired: false, BeaconSelected: false),
        // A beacon target replying Mode A only (no altitude), not primary.
        ["modeA"] = new(null, HasFdb: false, InConflict: false, IsPrimary: false, IsPaired: false, BeaconSelected: false),
        // Beacon targets at 300, outside the limits: unpaired or paired, their code listed or not.
        ["unpaired"] = new(300, HasFdb: false, InConflict: false, IsPrimary: false, IsPaired: false, BeaconSelected: false),
        ["unpairedListed"] = new(300, HasFdb: false, InConflict: false, IsPrimary: false, IsPaired: false, BeaconSelected: true),
        ["paired"] = new(300, HasFdb: false, InConflict: false, IsPrimary: false, IsPaired: true, BeaconSelected: false),
        ["pairedListed"] = new(300, HasFdb: false, InConflict: false, IsPrimary: false, IsPaired: true, BeaconSelected: true),
        // A beacon target at 180, inside the limits.
        ["inside"] = new(180, HasFdb: false, InConflict: false, IsPrimary: false, IsPaired: false, BeaconSelected: false),
    };

    /// <summary>
    /// The flag x subject table: <paramref name="shown"/> is the target, the history and the LDB, T shown and F hidden, under
    /// <see cref="Limits"/> for both blocks.
    /// </summary>
    [Theory]
    [InlineData("primary", EramRadarFilters.None, "FFT")]
    [InlineData("primary", EramRadarFilters.AllPrimary, "TTT")]
    [InlineData("primary", EramRadarFilters.SelectBeacon, "FFT")]
    [InlineData("primary", EramRadarFilters.NonModeC, "FFT")]
    [InlineData("primaryListed", EramRadarFilters.SelectBeacon, "FFT")]
    [InlineData("primaryListed", EramRadarFilters.None, "FFT")]
    [InlineData("primaryFdb", EramRadarFilters.None, "TTT")]
    [InlineData("primaryConflict", EramRadarFilters.None, "TFT")]
    [InlineData("modeA", EramRadarFilters.None, "FFT")]
    [InlineData("modeA", EramRadarFilters.AllPrimary, "FFT")]
    [InlineData("modeA", EramRadarFilters.NonModeC, "FFT")]
    [InlineData("unpaired", EramRadarFilters.None, "FFF")]
    [InlineData("unpaired", EramRadarFilters.AllLdbs, "FFT")]
    [InlineData("unpaired", EramRadarFilters.AllPrimary, "FFF")]
    [InlineData("unpaired", EramRadarFilters.SelectBeacon, "FFF")]
    [InlineData("unpaired", EramRadarFilters.UnpairedLdbs, "FFF")]
    [InlineData("unpaired", EramRadarFilters.NonModeC, "FFF")]
    [InlineData("unpairedListed", EramRadarFilters.SelectBeacon, "TTF")]
    [InlineData("unpairedListed", EramRadarFilters.UnpairedLdbs, "FFT")]
    [InlineData("unpairedListed", EramRadarFilters.PairedLdbs, "FFF")]
    [InlineData("paired", EramRadarFilters.PairedLdbs, "FFF")]
    [InlineData("pairedListed", EramRadarFilters.PairedLdbs, "FFT")]
    [InlineData("pairedListed", EramRadarFilters.UnpairedLdbs, "FFF")]
    [InlineData("pairedListed", EramRadarFilters.SelectBeacon | EramRadarFilters.PairedLdbs, "TTT")]
    [InlineData("inside", EramRadarFilters.None, "TTT")]
    public void Filter_FlagBySubjectTable(string subject, EramRadarFilters filters, string shown)
    {
        EramFilterSubject s = Subjects[subject];

        Assert.Equal(
            shown,
            string.Concat(
                Mark(EramAltitudeFilter.ShowsTarget(s, Limits, filters)),
                Mark(EramAltitudeFilter.ShowsHistory(s, Limits, filters)),
                Mark(EramAltitudeFilter.ShowsLdb(s, Limits, filters))
            )
        );
    }

    [Theory]
    [InlineData(EramTargetGlyph.CorrelatedPrimary, true)]
    [InlineData(EramTargetGlyph.UncorrelatedPrimary, true)]
    [InlineData(EramTargetGlyph.UncorrelatedPrimaryWeak, true)]
    [InlineData(EramTargetGlyph.CorrelatedBeacon, false)]
    [InlineData(EramTargetGlyph.UncorrelatedBeacon, false)]
    [InlineData(EramTargetGlyph.Vfr, false)]
    public void IsPrimary_IsCrcsThreePrimarySymbols(EramTargetGlyph glyph, bool primary) =>
        Assert.Equal(primary, EramAltitudeFilter.IsPrimary(glyph));

    private static char Mark(bool shown) => shown ? 'T' : 'F';
}
