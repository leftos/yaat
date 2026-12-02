using Xunit;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Profiles;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>The datablock template each Scope profile kind draws with: the mapping a profile applies the look through.</summary>
public class ScopeProfilePickerTests
{
    [Theory]
    [InlineData(ScopeProfileKind.Stars, ScopeTemplates.StarsId)]
    [InlineData(ScopeProfileKind.Eram, ScopeTemplates.EramId)]
    [InlineData(ScopeProfileKind.Mixed, ScopeTemplates.MixedId)]
    public void TemplateIdFor_MapsEachKind(ScopeProfileKind kind, string expected) => Assert.Equal(expected, ScopeProfilePicker.TemplateIdFor(kind));

    [Theory]
    [InlineData("default", ScopeDatablockKind.Default)]
    [InlineData("EuroScope", ScopeDatablockKind.EuroScope)]
    public void TryParseDatablock_ReadsEachName_AnyCase(string text, ScopeDatablockKind expected)
    {
        Assert.True(ScopeProfilePicker.TryParseDatablock(text, out ScopeDatablockKind kind));
        Assert.Equal(expected, kind);
        Assert.Equal(text.ToLowerInvariant(), ScopeProfilePicker.NameOf(kind));
    }

    [Fact]
    public void TryParse_OfEuroScope_NamesNoProfile() => Assert.False(ScopeProfilePicker.TryParseKind("euroscope", out _));
}
