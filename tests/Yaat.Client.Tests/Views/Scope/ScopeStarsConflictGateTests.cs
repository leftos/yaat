using Xunit;
using Yaat.Client.Services;
using Yaat.Client.Views.Scope;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// Pins <see cref="ScopeStarsConflictGate"/>, the Scope's half of the STARS conflict display rule: a pair shows only in a
/// facility that owns one of its two aircraft (the server lists them in <see cref="ConflictAlertDto.ShownFacilities"/>), a pair
/// no STARS facility owns shows nowhere, and a viewer with no STARS facility is shown every owned pair. A suppressed pair still
/// passes, since the Scope draws it dimmed.
/// </summary>
public class ScopeStarsConflictGateTests
{
    private static ConflictAlertDto StarsPair(params string[] shownFacilities) =>
        new("CA_AAL1_UAL2", "AAL1", "UAL2") { ShownFacilities = [.. shownFacilities] };

    private static ScopeViewer StarsViewer(string? facility) => new(null, null, null, facility);

    public static TheoryData<string[], string?, bool> GateRows =>
        new()
        {
            // shown facilities, viewer STARS facility, shown
            { ["NCT"], "NCT", true },
            { ["NCT"], "FAT", false },
            { [], "NCT", false },
            { [], null, false },
            { ["NCT"], null, true },
            { ["FAT", "NCT"], "FAT", true },
        };

    [Theory]
    [MemberData(nameof(GateRows))]
    public void IsShown_PassesAPairOwnedInTheViewersFacility(string[] shownFacilities, string? viewer, bool shown) =>
        Assert.Equal(shown, ScopeStarsConflictGate.IsShown(StarsPair(shownFacilities), StarsViewer(viewer)));

    [Fact]
    public void ASuppressedPair_OwnedInTheViewersFacility_IsShown()
    {
        ConflictAlertDto pair = StarsPair("NCT") with { Suppressed = true };

        Assert.True(ScopeStarsConflictGate.IsShown(pair, StarsViewer("NCT")));
    }

    [Fact]
    public void AnEramPair_IsNeverShownByTheStarsGate()
    {
        var pair = new ConflictAlertDto("ESTCA_AAL1_UAL2", "AAL1", "UAL2", ConflictAlertKind.Eram) { ShownFacilities = ["NCT"] };

        Assert.False(ScopeStarsConflictGate.IsShown(pair, StarsViewer("NCT")));
    }

    [Fact]
    public void TheFacilityCompare_IsOrdinal() => Assert.False(ScopeStarsConflictGate.IsShown(StarsPair("NCT"), StarsViewer("nct")));
}
