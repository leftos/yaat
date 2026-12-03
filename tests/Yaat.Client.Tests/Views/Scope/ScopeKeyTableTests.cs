using Avalonia.Input;
using Xunit;
using Yaat.Client.Views.Scope.Entries;
using Yaat.Client.Views.Scope.Profiles;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// The Radar's key table: STARS binds F3, F4, F5, F7, F11 and End, ERAM binds F1-F9 and Shift+F1 and Shift+F8, a key matches only
/// the exact modifiers it names so Shift or Ctrl never finds a bare row, and the bound-dialects lookup answers which dialects bind
/// a key for the Mixed profile's rule.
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
    [InlineData(Key.F1, "QF ")]
    [InlineData(Key.F2, "QP ")]
    [InlineData(Key.F3, "QT ")]
    [InlineData(Key.F4, "QX ")]
    [InlineData(Key.F5, "QZ ")]
    [InlineData(Key.F6, "QU ")]
    [InlineData(Key.F7, "QL ")]
    [InlineData(Key.F8, "QQ ")]
    [InlineData(Key.F9, "QB ")]
    public void OnEram_EachFunctionKeyFindsItsWord(Key key, string word) =>
        Assert.Equal(word, ScopeKeyTable.Find(key, KeyModifiers.None, ScopeProfileKind.Eram)?.Word);

    [Theory]
    [InlineData(Key.F1, "DM ")]
    [InlineData(Key.F8, "QR ")]
    public void OnEram_EachShiftRowFindsItsWord(Key key, string word) =>
        Assert.Equal(word, ScopeKeyTable.Find(key, KeyModifiers.Shift, ScopeProfileKind.Eram)?.Word);

    [Theory]
    [InlineData(Key.F1)]
    [InlineData(Key.F2)]
    [InlineData(Key.F3)]
    [InlineData(Key.F4)]
    [InlineData(Key.F5)]
    [InlineData(Key.F6)]
    [InlineData(Key.F7)]
    [InlineData(Key.F8)]
    [InlineData(Key.F9)]
    public void OnEram_CtrlOrAltFindsNothing(Key key)
    {
        Assert.Null(ScopeKeyTable.Find(key, KeyModifiers.Control, ScopeProfileKind.Eram));
        Assert.Null(ScopeKeyTable.Find(key, KeyModifiers.Alt, ScopeProfileKind.Eram));
    }

    [Theory]
    [InlineData(Key.F2)]
    [InlineData(Key.F3)]
    [InlineData(Key.F4)]
    [InlineData(Key.F5)]
    [InlineData(Key.F6)]
    [InlineData(Key.F7)]
    [InlineData(Key.F9)]
    public void OnEram_ShiftOnEveryKeyWithoutAShiftRow_FindsNothing(Key key) =>
        Assert.Null(ScopeKeyTable.Find(key, KeyModifiers.Shift, ScopeProfileKind.Eram));

    [Theory]
    [InlineData(Key.F11)]
    [InlineData(Key.End)]
    public void OnEram_TheStarsOnlyKeys_FindNothing(Key key) => Assert.Null(ScopeKeyTable.Find(key, KeyModifiers.None, ScopeProfileKind.Eram));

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
    [InlineData(Key.F1)]
    [InlineData(Key.F2)]
    [InlineData(Key.F6)]
    [InlineData(Key.F8)]
    [InlineData(Key.F9)]
    [InlineData(Key.Home)]
    [InlineData(Key.PageUp)]
    public void AnUnboundKey_FindsNothing(Key key) => Assert.Null(ScopeKeyTable.Find(key, KeyModifiers.None, ScopeProfileKind.Stars));

    [Theory]
    [InlineData(Key.F1)]
    [InlineData(Key.F8)]
    public void ShiftOnAnEramOnlyKey_OnStars_FindsNothing(Key key) =>
        Assert.Null(ScopeKeyTable.Find(key, KeyModifiers.Shift, ScopeProfileKind.Stars));

    [Theory]
    [InlineData(Key.F1, KeyModifiers.None)]
    [InlineData(Key.F2, KeyModifiers.None)]
    [InlineData(Key.F3, KeyModifiers.None)]
    [InlineData(Key.F4, KeyModifiers.None)]
    [InlineData(Key.F5, KeyModifiers.None)]
    [InlineData(Key.F6, KeyModifiers.None)]
    [InlineData(Key.F7, KeyModifiers.None)]
    [InlineData(Key.F8, KeyModifiers.None)]
    [InlineData(Key.F9, KeyModifiers.None)]
    [InlineData(Key.F11, KeyModifiers.None)]
    [InlineData(Key.End, KeyModifiers.None)]
    [InlineData(Key.F1, KeyModifiers.Shift)]
    [InlineData(Key.F8, KeyModifiers.Shift)]
    public void OnMixed_NoKeyFindsAWord(Key key, KeyModifiers modifiers) => Assert.Null(ScopeKeyTable.Find(key, modifiers, ScopeProfileKind.Mixed));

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
        Assert.Equal([ScopeProfileKind.Stars, ScopeProfileKind.Eram], ScopeKeyTable.DialectsOf(Key.F3, KeyModifiers.None));
        Assert.Equal([ScopeProfileKind.Eram], ScopeKeyTable.DialectsOf(Key.F8, KeyModifiers.None));
        Assert.Equal([ScopeProfileKind.Eram], ScopeKeyTable.DialectsOf(Key.F1, KeyModifiers.Shift));
        Assert.Empty(ScopeKeyTable.DialectsOf(Key.F3, KeyModifiers.Shift));
        Assert.Empty(ScopeKeyTable.DialectsOf(Key.F2, KeyModifiers.Shift));
        Assert.Empty(ScopeKeyTable.DialectsOf(Key.F7, KeyModifiers.Shift));
    }

    [Fact]
    public void OnlyDialectOf_AKeyOneDialectBinds_IsThatDialect()
    {
        Assert.Equal(ScopeProfileKind.Stars, ScopeKeyTable.OnlyDialectOf(Key.F11, KeyModifiers.None));
        Assert.Equal(ScopeProfileKind.Eram, ScopeKeyTable.OnlyDialectOf(Key.F1, KeyModifiers.None));
    }

    [Fact]
    public void OnlyDialectOf_AKeyNobodyBinds_IsNone() => Assert.Null(ScopeKeyTable.OnlyDialectOf(Key.F10, KeyModifiers.None));

    [Fact]
    public void OnlyDialectOf_AKeyBothDialectsBind_IsAmbiguous()
    {
        Assert.Null(ScopeKeyTable.OnlyDialectOf(Key.F3, KeyModifiers.None));
        Assert.Null(ScopeKeyTable.OnlyDialectOf([ScopeProfileKind.Stars, ScopeProfileKind.Eram]));
        Assert.Equal(ScopeProfileKind.Eram, ScopeKeyTable.OnlyDialectOf([ScopeProfileKind.Eram]));
        Assert.Null(ScopeKeyTable.OnlyDialectOf([]));
    }
}
