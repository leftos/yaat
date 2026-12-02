using Xunit;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Sim.Data;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.ViewModels;

/// <summary>
/// The symbol a pinned marker takes, by CRC's rule on real navigation data: a fix by its id's length (2: NDB, 5: airway
/// intersection, any other: VOR) before an airport, and an FRD, which CRC lacks, the VOR ring.
/// </summary>
public class ScopeMarkerTests
{
    [Theory]
    [InlineData("KSJC", ScopeMarkerSymbol.Airport)]
    [InlineData("PAO", ScopeMarkerSymbol.Airport)]
    [InlineData("00A", ScopeMarkerSymbol.Airport)]
    [InlineData("SJC", ScopeMarkerSymbol.Vor)]
    [InlineData("SUNOL", ScopeMarkerSymbol.AirwayIntersection)]
    [InlineData("SB", ScopeMarkerSymbol.Ndb)]
    [InlineData("SJC090010", ScopeMarkerSymbol.Vor)]
    public void PlaceMarker_TakesCrcsSymbol(string token, ScopeMarkerSymbol expected)
    {
        TestVnasData.EnsureInitialized();

        ScopeMarker? marker = ScopeViewModel.PlaceMarker(token, NavigationDatabase.Instance);

        Assert.NotNull(marker);
        Assert.Equal((token, expected), (marker.Value.Name, marker.Value.Symbol));
    }

    [Fact]
    public void PlaceMarker_ANameThatNamesNothing_PlacesNone()
    {
        TestVnasData.EnsureInitialized();

        Assert.Null(ScopeViewModel.PlaceMarker("NOTAFIXX", NavigationDatabase.Instance));
    }

    [Fact]
    public void NavData_Pao_NamesNoNavaid()
    {
        TestVnasData.EnsureInitialized();

        // The theory's PAO row reads Airport because nothing else carries that name.
        Assert.Null(NavigationDatabase.Instance.GetNavaidType("PAO"));
    }
}
