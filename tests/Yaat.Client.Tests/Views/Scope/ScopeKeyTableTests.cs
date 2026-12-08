using Avalonia.Input;
using Xunit;
using Yaat.Client.Views.Scope.Entries;
using Yaat.Client.Views.Scope.Profiles;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// The Radar's key table: STARS binds F3, F4, F5, F6, F7, F9, F11 and End, ERAM binds F1-F9 and Shift+F1 and Shift+F8, a key
/// matches only the exact modifiers it names so Shift or Ctrl never finds a bare row, and the bound-dialects lookup answers which
/// dialects bind a key for the Mixed profile's rule.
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
    [InlineData(Key.F4)]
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
    [InlineData(Key.F8)]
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
        Assert.Equal([ScopeProfileKind.Stars], ScopeKeyTable.DialectsOf(Key.F3, KeyModifiers.Shift));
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
    public void OnStars_F9_FindsTheVfrPlanWord() => Assert.Equal("VP ", ScopeKeyTable.Find(Key.F9, KeyModifiers.None, ScopeProfileKind.Stars)?.Word);

    [Fact]
    public void F9_IsBoundInBothDialects_AndListedAsTheStarsVpChord()
    {
        Assert.Equal([ScopeProfileKind.Stars, ScopeProfileKind.Eram], ScopeKeyTable.DialectsOf(Key.F9, KeyModifiers.None));
        Assert.Equal("QB ", ScopeKeyTable.Find(Key.F9, KeyModifiers.None, ScopeProfileKind.Eram)?.Word);
        Assert.Contains(("Radar STARS VP", "F9"), ScopeKeyTable.ChordsFor(mac: false));
    }

    [Fact]
    public void OnStars_F6_FindsTheFlightDataWord() =>
        Assert.Equal("DA ", ScopeKeyTable.Find(Key.F6, KeyModifiers.None, ScopeProfileKind.Stars)?.Word);

    [Fact]
    public void F6_IsBoundInBothDialects_AndListedAsTheStarsDaChord()
    {
        Assert.Equal([ScopeProfileKind.Stars, ScopeProfileKind.Eram], ScopeKeyTable.DialectsOf(Key.F6, KeyModifiers.None));
        Assert.Equal("QU ", ScopeKeyTable.Find(Key.F6, KeyModifiers.None, ScopeProfileKind.Eram)?.Word);
        Assert.Contains(("Radar STARS DA", "F6"), ScopeKeyTable.ChordsFor(mac: false));
    }

    [Fact]
    public void OnStars_F2_FindsTheTrackRepositionWord() =>
        Assert.Equal("RP ", ScopeKeyTable.Find(Key.F2, KeyModifiers.None, ScopeProfileKind.Stars)?.Word);

    [Fact]
    public void F2_IsBoundInBothDialects_AndListedAsTheStarsRpChord()
    {
        Assert.Equal([ScopeProfileKind.Stars, ScopeProfileKind.Eram], ScopeKeyTable.DialectsOf(Key.F2, KeyModifiers.None));
        Assert.Equal("QP ", ScopeKeyTable.Find(Key.F2, KeyModifiers.None, ScopeProfileKind.Eram)?.Word);
        Assert.Contains(("Radar STARS RP", "F2"), ScopeKeyTable.ChordsFor(mac: false));
    }

    [Fact]
    public void OnStars_F13_AndShiftF3_FindTheCoordinationWord()
    {
        Assert.Equal("CO ", ScopeKeyTable.Find(Key.F13, KeyModifiers.None, ScopeProfileKind.Stars)?.Word);
        Assert.Equal("CO ", ScopeKeyTable.Find(Key.F3, KeyModifiers.Shift, ScopeProfileKind.Stars)?.Word);
    }

    [Fact]
    public void F13_AndShiftF3_AreBoundOnlyOnStars()
    {
        Assert.Equal([ScopeProfileKind.Stars], ScopeKeyTable.DialectsOf(Key.F13, KeyModifiers.None));
        Assert.Equal([ScopeProfileKind.Stars], ScopeKeyTable.DialectsOf(Key.F3, KeyModifiers.Shift));
        Assert.Null(ScopeKeyTable.Find(Key.F13, KeyModifiers.None, ScopeProfileKind.Eram));
        Assert.Null(ScopeKeyTable.Find(Key.F3, KeyModifiers.Shift, ScopeProfileKind.Eram));
        Assert.Contains(("Radar STARS CO", "F13"), ScopeKeyTable.ChordsFor(mac: false));
        Assert.Contains(("Radar STARS CO", "Shift+F3"), ScopeKeyTable.ChordsFor(mac: false));
    }

    /// <summary>
    /// On Mixed with no owned track selected F13 and Shift+F3 start nothing, though only STARS binds them: CO needs a
    /// STARS-owned track there, so the key never seeds an entry that would read as ERAM's CO.
    /// </summary>
    [Fact]
    public void UnownedMixedDialectOf_F13AndShiftF3_AreNone()
    {
        Assert.Null(ScopeKeyTable.UnownedMixedDialectOf(Key.F13, KeyModifiers.None));
        Assert.Null(ScopeKeyTable.UnownedMixedDialectOf(Key.F3, KeyModifiers.Shift));
    }

    /// <summary>
    /// On Mixed with no owned track selected F9 stays ERAM's QB and F6 ERAM's QU (VP and DA need a STARS-owned track); every
    /// other key keeps the one-binding-dialect rule, a key both dialects bind passing on.
    /// </summary>
    [Fact]
    public void UnownedMixedDialectOf_F9AndF6AreEram_AndOtherKeysKeepTheOnlyDialectRule()
    {
        Assert.Equal(ScopeProfileKind.Eram, ScopeKeyTable.UnownedMixedDialectOf(Key.F9, KeyModifiers.None));
        Assert.Equal(ScopeProfileKind.Eram, ScopeKeyTable.UnownedMixedDialectOf(Key.F6, KeyModifiers.None));
        Assert.Equal(ScopeProfileKind.Eram, ScopeKeyTable.UnownedMixedDialectOf(Key.F2, KeyModifiers.None));
        Assert.Null(ScopeKeyTable.UnownedMixedDialectOf(Key.F3, KeyModifiers.None));
        Assert.Equal(ScopeProfileKind.Stars, ScopeKeyTable.UnownedMixedDialectOf(Key.F11, KeyModifiers.None));
        Assert.Equal(ScopeProfileKind.Eram, ScopeKeyTable.UnownedMixedDialectOf(Key.F1, KeyModifiers.None));
        Assert.Null(ScopeKeyTable.UnownedMixedDialectOf(Key.F9, KeyModifiers.Shift));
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

    [Fact]
    public void TheActionRows_AreTheStarsDcbKeysThenTheEramKeys_EachWithItsDialectAndLabel()
    {
        (Key, KeyModifiers, ScopeProfileKind, ScopeKeyAction, string)[] expected =
        [
            (Key.F1, KeyModifiers.Control, ScopeProfileKind.Stars, ScopeKeyAction.Center, "CNTR"),
            (Key.F2, KeyModifiers.Control, ScopeProfileKind.Stars, ScopeKeyAction.Maps, "MAPS"),
            (Key.F3, KeyModifiers.Control, ScopeProfileKind.Stars, ScopeKeyAction.Brite, "BRITE"),
            (Key.F4, KeyModifiers.Control, ScopeProfileKind.Stars, ScopeKeyAction.Leader, "LDR"),
            (Key.F5, KeyModifiers.Control, ScopeProfileKind.Stars, ScopeKeyAction.CharSize, "CHAR SIZE"),
            (Key.F7, KeyModifiers.Control, ScopeProfileKind.Stars, ScopeKeyAction.Shift, "SHIFT"),
            (Key.F8, KeyModifiers.Control, ScopeProfileKind.Stars, ScopeKeyAction.Dcb, "DCB"),
            (Key.F9, KeyModifiers.Control, ScopeProfileKind.Stars, ScopeKeyAction.RangeRing, "RNG RING"),
            (Key.F11, KeyModifiers.Control, ScopeProfileKind.Stars, ScopeKeyAction.Weather, "WX"),
            (Key.Insert, KeyModifiers.None, ScopeProfileKind.Stars, ScopeKeyAction.PrefSet, "PREF SET"),
            (Key.PageUp, KeyModifiers.None, ScopeProfileKind.Eram, ScopeKeyAction.VectorLonger, "VECTOR LONGER"),
            (Key.PageDown, KeyModifiers.None, ScopeProfileKind.Eram, ScopeKeyAction.VectorShorter, "VECTOR SHORTER"),
            (Key.B, KeyModifiers.Control | KeyModifiers.Shift, ScopeProfileKind.Eram, ScopeKeyAction.BriteDefault, "BRITE DEFAULT"),
            (Key.O, KeyModifiers.Control | KeyModifiers.Shift, ScopeProfileKind.Eram, ScopeKeyAction.RdbOffsetNext, "RDB OFFSET"),
            (Key.D, KeyModifiers.Control | KeyModifiers.Shift, ScopeProfileKind.Eram, ScopeKeyAction.DeclutterNext, "DECLUTTER"),
            (Key.Insert, KeyModifiers.None, ScopeProfileKind.Eram, ScopeKeyAction.InsertToggle, "INSERT"),
        ];

        Assert.Equal(expected, ScopeKeyTable.Actions.Select(row => (row.Key, row.Modifiers, row.Dialect, row.Action!.Value, row.Label)));
        Assert.All(ScopeKeyTable.Actions, row => Assert.Null(row.Word));
    }

    [Fact]
    public void EachActionKeyButIns_FindsItsAction_InItsOwnDialectOnly_AndNoWord()
    {
        // Ins is the one action key both dialects bind (STARS's PREF SET, ERAM's insert toggle); its own test covers it.
        foreach (ScopeKeyBinding row in ScopeKeyTable.Actions.Where(row => row.Key != Key.Insert))
        {
            ScopeProfileKind other = (row.Dialect == ScopeProfileKind.Stars) ? ScopeProfileKind.Eram : ScopeProfileKind.Stars;
            Assert.Same(row, ScopeKeyTable.FindAction(row.Key, row.Modifiers, row.Dialect));
            Assert.Null(ScopeKeyTable.Find(row.Key, row.Modifiers, row.Dialect));
            Assert.Null(ScopeKeyTable.FindAction(row.Key, row.Modifiers, other));
            Assert.Equal(row.Dialect, ScopeKeyTable.OnlyDialectOf(row.Key, row.Modifiers));
        }
    }

    [Theory]
    [InlineData(Key.PageUp, KeyModifiers.None)]
    [InlineData(Key.PageDown, KeyModifiers.None)]
    [InlineData(Key.B, KeyModifiers.Control | KeyModifiers.Shift)]
    [InlineData(Key.O, KeyModifiers.Control | KeyModifiers.Shift)]
    [InlineData(Key.D, KeyModifiers.Control | KeyModifiers.Shift)]
    public void UnownedMixedDialectOf_TheEramActionKeys_IsEram(Key key, KeyModifiers modifiers) =>
        Assert.Equal(ScopeProfileKind.Eram, ScopeKeyTable.UnownedMixedDialectOf(key, modifiers));

    [Fact]
    public void Ins_IsPrefSetOnStars_AndTheInsertToggleOnEram_WhichWinsOnUnownedMixed()
    {
        Assert.Equal(ScopeKeyAction.PrefSet, ScopeKeyTable.FindAction(Key.Insert, KeyModifiers.None, ScopeProfileKind.Stars)?.Action);
        Assert.Equal(ScopeKeyAction.InsertToggle, ScopeKeyTable.FindAction(Key.Insert, KeyModifiers.None, ScopeProfileKind.Eram)?.Action);
        Assert.Equal(ScopeProfileKind.Eram, ScopeKeyTable.UnownedMixedDialectOf(Key.Insert, KeyModifiers.None));
        Assert.Contains(("Radar ERAM INSERT", "Insert"), ScopeKeyTable.ChordsFor(mac: false));
    }

    [Theory]
    [InlineData(KeyModifiers.Shift)]
    [InlineData(KeyModifiers.Control)]
    public void AModifiedPageKey_FindsNoAction(KeyModifiers modifiers)
    {
        Assert.Null(ScopeKeyTable.FindAction(Key.PageUp, modifiers, ScopeProfileKind.Eram));
        Assert.Null(ScopeKeyTable.FindAction(Key.PageDown, modifiers, ScopeProfileKind.Eram));
    }

    [Fact]
    public void TheChords_ListTheEramActionRows_WithThePageKeysAsSettingsWritesThem()
    {
        IReadOnlyList<(string Name, string Chord)> chords = ScopeKeyTable.ChordsFor(mac: false);

        Assert.Contains(("Radar ERAM VECTOR LONGER", "PageUp"), chords);
        Assert.Contains(("Radar ERAM VECTOR SHORTER", "PageDown"), chords);
        Assert.Contains(("Radar ERAM BRITE DEFAULT", "Ctrl+Shift+B"), chords);
        Assert.Contains(("Radar ERAM RDB OFFSET", "Ctrl+Shift+O"), chords);
        Assert.Contains(("Radar ERAM DECLUTTER", "Ctrl+Shift+D"), chords);
    }

    [Fact]
    public void CtrlShiftD_IsEramsDeclutterRow_TheOnlyRowThatFiresOnRelease()
    {
        ScopeKeyBinding? row = ScopeKeyTable.FindAction(Key.D, KeyModifiers.Control | KeyModifiers.Shift, ScopeProfileKind.Eram);

        Assert.NotNull(row);
        Assert.Equal(ScopeKeyAction.DeclutterNext, row.Action);
        Assert.Equal("DECLUTTER", row.Label);
        Assert.True(row.FiresOnRelease);
        Assert.Null(ScopeKeyTable.FindAction(Key.D, KeyModifiers.Control | KeyModifiers.Shift, ScopeProfileKind.Stars));
        Assert.Equal([row], ScopeKeyTable.Actions.Where(r => r.FiresOnRelease));
    }

    [Fact]
    public void OnMac_CmdShiftD_IsFoundAsTheDeclutterRow()
    {
        KeyModifiers read = ScopeKeyTable.NormalizeModifiers(KeyModifiers.Meta | KeyModifiers.Shift, mac: true);

        Assert.Equal(ScopeKeyAction.DeclutterNext, ScopeKeyTable.FindAction(Key.D, read, ScopeProfileKind.Eram)?.Action);
    }

    [Fact]
    public void OnMac_TheChordsKeepThePageKeys_AndLeaveOutCtrlShiftB()
    {
        IReadOnlyList<(string Name, string Chord)> chords = ScopeKeyTable.ChordsFor(mac: true);

        Assert.Contains(("Radar ERAM VECTOR LONGER", "PageUp"), chords);
        Assert.Contains(("Radar ERAM VECTOR SHORTER", "PageDown"), chords);
        Assert.DoesNotContain(chords, c => c.Name == "Radar ERAM BRITE DEFAULT");
        Assert.DoesNotContain(chords, c => c.Name == "Radar ERAM RDB OFFSET");
        Assert.DoesNotContain(chords, c => c.Name == "Radar ERAM DECLUTTER");
    }

    [Fact]
    public void OnStars_CtrlF10_StartsTheRangeWord() =>
        Assert.Equal("RANGE ", ScopeKeyTable.Find(Key.F10, KeyModifiers.Control, ScopeProfileKind.Stars)?.Word);

    [Fact]
    public void ABareFunctionKey_FindsNoAction() => Assert.Null(ScopeKeyTable.FindAction(Key.F2, KeyModifiers.None, ScopeProfileKind.Stars));

    [Theory]
    [InlineData(KeyModifiers.Meta, true, KeyModifiers.Control)]
    [InlineData(KeyModifiers.Meta | KeyModifiers.Shift, true, KeyModifiers.Control | KeyModifiers.Shift)]
    [InlineData(KeyModifiers.Control, true, KeyModifiers.Meta)]
    [InlineData(KeyModifiers.Control, false, KeyModifiers.Control)]
    [InlineData(KeyModifiers.Meta, false, KeyModifiers.Meta)]
    [InlineData(KeyModifiers.None, true, KeyModifiers.None)]
    public void NormalizeModifiers_OnMacReadsCmdAsCtrl_AndCtrlAsNoRowsModifier(KeyModifiers held, bool mac, KeyModifiers read) =>
        Assert.Equal(read, ScopeKeyTable.NormalizeModifiers(held, mac));

    [Fact]
    public void OnMac_MetaF2_IsFoundAsCtrlF2()
    {
        KeyModifiers read = ScopeKeyTable.NormalizeModifiers(KeyModifiers.Meta, mac: true);

        Assert.Equal(ScopeKeyAction.Maps, ScopeKeyTable.FindAction(Key.F2, read, ScopeProfileKind.Stars)?.Action);
    }

    [Fact]
    public void OnMac_APhysicalCtrlF2_FindsNothing()
    {
        KeyModifiers read = ScopeKeyTable.NormalizeModifiers(KeyModifiers.Control, mac: true);

        Assert.Null(ScopeKeyTable.FindAction(Key.F2, read, ScopeProfileKind.Stars));
    }

    [Fact]
    public void TheChords_ListEveryWordActionAndHoldRow_OffMac()
    {
        IReadOnlyList<(string Name, string Chord)> chords = ScopeKeyTable.ChordsFor(mac: false);

        Assert.Contains(("Radar STARS MAPS", "Ctrl+F2"), chords);
        Assert.Contains(("Radar STARS PREF SET", "Insert"), chords);
        Assert.Contains(("Radar STARS RANGE", "Ctrl+F10"), chords);
        Assert.Contains(("Radar STARS INIT", "F3"), chords);
        Assert.Contains(("Radar ERAM QT", "F3"), chords);
        Assert.Contains(("Radar ERAM DM", "Shift+F1"), chords);
        Assert.Contains(("Radar STARS MIN", "End"), chords);
        Assert.Contains(("Radar STARS beacon readout", "F1"), chords);
        Assert.Contains(("Radar ERAM type readout", "F10"), chords);
    }

    [Fact]
    public void OnMac_TheChordsLeaveOutTheControlRows()
    {
        IReadOnlyList<(string Name, string Chord)> chords = ScopeKeyTable.ChordsFor(mac: true);

        Assert.DoesNotContain(chords, c => c.Chord.StartsWith("Ctrl+", StringComparison.Ordinal));
        Assert.Contains(("Radar STARS INIT", "F3"), chords);
        Assert.Contains(("Radar STARS PREF SET", "Insert"), chords);
    }
}
