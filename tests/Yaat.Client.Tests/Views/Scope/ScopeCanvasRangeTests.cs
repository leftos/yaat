using Xunit;
using Yaat.Client.Views.Scope;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>The range a view syncs the stored range to: CRC STARS's 0.125-256 NM window, in eighths below 1 NM.</summary>
public class ScopeCanvasRangeTests
{
    [Theory]
    [InlineData(300, 100, 256)]
    [InlineData(256.4, 256, 256)]
    [InlineData(200, 100, 200)]
    public void SyncedRangeNm_ClampsAViewPast256Nm(double viewNm, double storedNm, double expected) =>
        Assert.Equal(expected, ScopeCanvas.SyncedRangeNm(viewNm, storedNm));
}
