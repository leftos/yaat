using Xunit;
using Yaat.Client.Services;

namespace Yaat.Client.UI.Tests.Services;

/// <summary>
/// The map centre the Load Scenario window infers an override's airport from: a position whose coordinate is not a finite
/// number is skipped, so a map holding only such positions has no centre rather than throwing or an infinite one.
/// </summary>
public class LayoutOverrideFileReaderTests
{
    [Fact]
    public void Centre_OfAMapWhosePositionHasAnOutOfRangeCoordinate_IsNone()
    {
        const string map =
            """{"type":"FeatureCollection","features":[{"type":"Feature","properties":{},"geometry":{"type":"Point","coordinates":[1e999,37.7]}}]}""";

        Assert.Null(LayoutOverrideFileReader.Centre(map));
    }
}
