using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.Services;
using Yaat.Sim;

namespace Yaat.Client.Tests;

/// <summary>
/// The Radar dialect key (the STARS delta and the ERAM clear-weather marker) is unset by default, and then it is the bare
/// backtick unless another YAAT key holds the bare backtick, when it is Ctrl+backtick; a key the user set always wins. A saved
/// preferences file that still carries the removed always-on-top key loads and drops it. Tests share the per-process
/// preferences.json and put the focus and dialect keys back when they end.
/// </summary>
public sealed class DialectKeyPreferenceTests : IDisposable
{
    private static readonly string PreferencesPath = YaatPaths.Combine("preferences.json");

    public void Dispose()
    {
        var preferences = new UserPreferences();
        preferences.SetFocusInputKey("OemTilde");
        preferences.SetDialectKey("");
    }

    [Fact]
    public void AtTheDefaults_TheFocusKeyHoldsTheBacktick_SoTheDialectKeyIsCtrlBacktick()
    {
        var defaults = UserPreferences.CreateDefaults();

        Assert.Equal("", defaults.DialectKeySetting);
        Assert.Equal("Ctrl+OemTilde", defaults.DialectKey);
    }

    [Fact]
    public void WithTheFocusKeyRebound_TheDialectKeyIsTheBareBacktick()
    {
        var preferences = new UserPreferences();
        preferences.SetDialectKey("");

        preferences.SetFocusInputKey("Ctrl+K");

        Assert.Equal("OemTilde", preferences.DialectKey);
        Assert.Equal("", new UserPreferences().DialectKeySetting);
    }

    [Theory]
    [InlineData("OemTilde")]
    [InlineData("Ctrl+K")]
    public void AUserSetDialectKey_Wins_WhateverTheFocusKey(string focusKey)
    {
        var preferences = new UserPreferences();
        preferences.SetFocusInputKey(focusKey);

        preferences.SetDialectKey("Alt+D");

        Assert.Equal("Alt+D", preferences.DialectKey);
        Assert.Equal("Alt+D", new UserPreferences().DialectKey);
    }

    [Fact]
    public void AnyOtherKeyHoldingTheBareBacktick_MakesTheDefaultCtrlBacktick() =>
        Assert.Equal("Ctrl+OemTilde", UserPreferences.EffectiveDialectKey("", ["Ctrl+K", "OemTilde"]));

    [Fact]
    public void AModifiedBacktickElsewhere_LeavesTheDefaultOnTheBareBacktick() =>
        Assert.Equal("OemTilde", UserPreferences.EffectiveDialectKey("", ["Ctrl+K", "Shift+OemTilde", "Ctrl+OemTilde"]));

    [Fact]
    public void ASavedFileHoldingTheAlwaysOnTopKey_Loads_AndDropsItOnTheNextSave()
    {
        JsonObject root = File.Exists(PreferencesPath) ? JsonNode.Parse(File.ReadAllText(PreferencesPath))!.AsObject() : [];
        root["alwaysOnTopKey"] = "Ctrl+Shift+T";
        root["focusInputKey"] = "Ctrl+K";
        root["preferencesVersion"] = UserPreferences.CurrentPreferencesVersion;
        Directory.CreateDirectory(YaatPaths.AppDataRoot);
        File.WriteAllText(PreferencesPath, root.ToJsonString());

        var preferences = new UserPreferences();

        Assert.Equal("Ctrl+K", preferences.FocusInputKey);
        preferences.SetFocusInputKey("OemTilde");
        Assert.False(JsonNode.Parse(File.ReadAllText(PreferencesPath))!.AsObject().ContainsKey("alwaysOnTopKey"));
    }
}
