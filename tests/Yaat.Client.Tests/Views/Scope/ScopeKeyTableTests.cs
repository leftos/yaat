using Avalonia.Input;
using Xunit;
using Yaat.Client.Views.Scope.Entries;
using Yaat.Client.Views.Scope.Profiles;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// The Radar's key table: F3, F4, F5, F7, F11 and End start their entry words on STARS and nothing on ERAM, a key matches only
/// the exact modifiers it names so Shift or Ctrl never finds a bare row, and the bound-dialects lookup answers which dialects
/// bind a key for the Mixed profile's rule.
/// </summary>
public class ScopeKeyTableTests
{
    [Theory]
    [InlineData(Key.F3, "INIT ")]
    [InlineData(Key.F4, "TERM ")]
    [InlineData(Key.F5, "HND ")]
    [InlineData(Key.F7, "MF ")]
    [InlineData(Key.F11, "CA ")]
    [InlineData(Key.End, "MIN ")]
    public void OnStars_EachKeyFindsItsWord(Key key, string word) =>
        Assert.Equal(word, ScopeKeyTable.Find(key, KeyModifiers.None, ScopeProfileKind.Stars)?.Word);

    [Theory]
    [InlineData(Key.F3)]
    [InlineData(Key.End)]
    public void WithAModifier_TheBareRowIsNotFound(Key key)
    {
        KeyModifiers[] modified = [KeyModifiers.Shift, KeyModifiers.Control, KeyModifiers.Alt];
        foreach (KeyModifiers held in modified)
        {
            Assert.Null(ScopeKeyTable.Find(key, held, ScopeProfileKind.Stars));
        }
    }

    [Theory]
    [InlineData(Key.F8)]
    [InlineData(Key.F1)]
    [InlineData(Key.Home)]
    [InlineData(Key.PageUp)]
    public void AnUnboundKey_FindsNothing(Key key) => Assert.Null(ScopeKeyTable.Find(key, KeyModifiers.None, ScopeProfileKind.Stars));

    [Theory]
    [InlineData(Key.F3)]
    [InlineData(Key.F4)]
    [InlineData(Key.F5)]
    [InlineData(Key.F7)]
    [InlineData(Key.F11)]
    [InlineData(Key.End)]
    public void OnEramAndMixed_NoKeyFindsAWord(Key key)
    {
        Assert.Null(ScopeKeyTable.Find(key, KeyModifiers.None, ScopeProfileKind.Eram));
        Assert.Null(ScopeKeyTable.Find(key, KeyModifiers.None, ScopeProfileKind.Mixed));
    }

    [Fact]
    public void EndIsFoundOnlyForStars_AndNotForAnyOtherKey()
    {
        Assert.NotNull(ScopeKeyTable.Find(Key.End, KeyModifiers.None, ScopeProfileKind.Stars));

        Key[] otherKeys = [Key.F3, Key.F4, Key.F5, Key.F7, Key.F11, Key.F8, Key.Home];
        foreach (Key key in otherKeys)
        {
            Assert.NotEqual("MIN ", ScopeKeyTable.Find(key, KeyModifiers.None, ScopeProfileKind.Stars)?.Word);
        }
    }

    [Fact]
    public void TheBoundDialects_AreTheKeysOwnRows()
    {
        Assert.Equal([ScopeProfileKind.Stars], ScopeKeyTable.DialectsOf(Key.End, KeyModifiers.None));
        Assert.Equal([ScopeProfileKind.Stars], ScopeKeyTable.DialectsOf(Key.F3, KeyModifiers.None));
        Assert.Empty(ScopeKeyTable.DialectsOf(Key.F8, KeyModifiers.None));
        Assert.Empty(ScopeKeyTable.DialectsOf(Key.F3, KeyModifiers.Shift));
    }

    [Fact]
    public void OnlyDialectOf_AKeyOneDialectBinds_IsThatDialect()
    {
        Assert.Equal(ScopeProfileKind.Stars, ScopeKeyTable.OnlyDialectOf(Key.End, KeyModifiers.None));
        Assert.Equal(ScopeProfileKind.Stars, ScopeKeyTable.OnlyDialectOf(Key.F3, KeyModifiers.None));
    }

    [Fact]
    public void OnlyDialectOf_AKeyNobodyBinds_IsNone() => Assert.Null(ScopeKeyTable.OnlyDialectOf(Key.F8, KeyModifiers.None));

    [Fact]
    public void OnlyDialectOf_AKeyBothDialectsBind_IsAmbiguous()
    {
        // No ERAM row exists yet, so the ambiguity rule is pinned on the lookup's contract: two dialects make the key pass on.
        Assert.Null(ScopeKeyTable.OnlyDialectOf([ScopeProfileKind.Stars, ScopeProfileKind.Eram]));
        Assert.Equal(ScopeProfileKind.Eram, ScopeKeyTable.OnlyDialectOf([ScopeProfileKind.Eram]));
        Assert.Null(ScopeKeyTable.OnlyDialectOf([]));
    }
}
