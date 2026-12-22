using Xunit;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>The range a view syncs the stored range to: CRC STARS's 0.125-256 NM window and ERAM's 0.25-1300 NM one, in eighths below 1 NM.</summary>
public class ScopeCanvasRangeTests
{
    [Theory]
    [InlineData(300, 100, 256)]
    [InlineData(256.4, 256, 256)]
    [InlineData(200, 100, 200)]
    public void SyncedRangeNm_ClampsAViewPast256Nm(double viewNm, double storedNm, double expected) =>
        Assert.Equal(expected, ScopeCanvas.SyncedRangeNm(viewNm, storedNm, ScopeViewModel.MinRangeNm, ScopeViewModel.MaxRangeNm));

    [Theory]
    [InlineData(1300, 300, 1300)]
    [InlineData(1400, 300, 1300)]
    [InlineData(0.1, 0.25, 0.25)]
    public void SyncedRangeNm_ClampsAnEramViewToCrcsLimits(double viewNm, double storedNm, double expected) =>
        Assert.Equal(expected, ScopeCanvas.SyncedRangeNm(viewNm, storedNm, ScopeViewModel.EramMinRangeNm, ScopeViewModel.EramMaxRangeNm));
}
