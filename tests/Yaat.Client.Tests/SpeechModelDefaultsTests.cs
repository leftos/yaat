using Xunit;
using Yaat.Client.Services;

namespace Yaat.Client.Tests;

/// <summary>
/// Guards against the shipped Whisper default drifting from the validated recommendation in
/// <see cref="LmKitModelCatalog"/>: a user who picks Whisper without ever opening its size picker runs whatever
/// <see cref="UserPreferences"/> defaults to.
/// </summary>
public class SpeechModelDefaultsTests
{
    [Fact]
    public void DefaultWhisperModel_MatchesCatalogRecommendation() =>
        Assert.Equal(LmKitModelCatalog.RecommendedWhisperId, new UserPreferences().WhisperModelSize);
}
