using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Client.Views.Settings;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// What the Settings window's texts must do whatever they say: a renamed setting is still found by its old words, a grayed
/// button says why, a count has a singular, no text states a default by hand, and a setting that was removed leaves an old
/// preferences file loading.
/// </summary>
public partial class SettingsTextTests
{
    [Theory]
    [InlineData(SettingsSectionId.General, "ImportExportButton", "import export settings files")]
    [InlineData(SettingsSectionId.Appearance, "SelectedTdlsThemeIndex", "tdls theme")]
    [InlineData(SettingsSectionId.Appearance, "RadarFlyoutFontSize", "radar tag flyouts")]
    [InlineData(SettingsSectionId.Appearance, "GroundLabelFontSize", "ground labels taxi/runway/node")]
    [InlineData(SettingsSectionId.Appearance, "StarsScopeTextSize", "scope text stars size")]
    [InlineData(SettingsSectionId.CommandInput, "AutoExpandSuggestionOnEnter", "auto-expand highlighted suggestion")]
    [InlineData(SettingsSectionId.QuickCommands, "ResetAllQuickCommandSituationsCommand", "reset all")]
    [InlineData(SettingsSectionId.Radar, "FlashNoLandingClearance", "approaching final without landing clearance")]
    [InlineData(SettingsSectionId.Radar, "ShowConflictAlerts", "show conflict alerts on the radar")]
    [InlineData(SettingsSectionId.Radar, "ShowTypeMismatchHints", "filed-vs-actual type mismatches")]
    [InlineData(SettingsSectionId.Radar, "ShowAtpa", "atpa cones")]
    [InlineData(SettingsSectionId.Radar, "EramToolbarScalePercent", "eram toolbar scale")]
    [InlineData(SettingsSectionId.Radar, "ScopeBarScalePercent", "yaat scope bar scale")]
    [InlineData(SettingsSectionId.Radar, "MarkStudentLimitedDatablocks", "limited datablocks ldb pdb")]
    [InlineData(SettingsSectionId.Radar, "MvaHintDefaultApp", "tint datablock altitude red below amber")]
    [InlineData(SettingsSectionId.Radar, "SpeechBubblesStayUntilClicked", "clicked to dismiss")]
    [InlineData(SettingsSectionId.Radar, "SpeechBubbleDurationMultiplier", "duration multiplier")]
    [InlineData(SettingsSectionId.Radar, "ShowWarningSpeechBubbles", "warn messages speech bubbles")]
    [InlineData(SettingsSectionId.Radar, "AlwaysShowGroundBubblesOnRadar", "radar view bubbles")]
    [InlineData(SettingsSectionId.Radar, "ScrollSensitivityPercent", "scroll zoom sensitivity")]
    [InlineData(SettingsSectionId.Ground, "GroundRampEdgeColor", "ramp edge color")]
    [InlineData(SettingsSectionId.ScenarioDefaults, "SoloGoAroundProbabilityPercent", "go-around probability default")]
    [InlineData(SettingsSectionId.ScenarioDefaults, "SoloArrivalGeneratorRatePercent", "solo training arrival rate")]
    [InlineData(SettingsSectionId.ScenarioDefaults, "SelectedAutoDeleteIndex", "default auto-delete")]
    [InlineData(SettingsSectionId.ScenarioDefaults, "AutoPullUpToParallel", "auto pull-up to hold short of parallel runway")]
    [InlineData(SettingsSectionId.ScenarioDefaults, "AutoRejectTakeoffOnOccupiedRunway", "auto rejected takeoff")]
    [InlineData(SettingsSectionId.ScenarioDefaults, "AutoArrivalSpacingOnOccupiedRunwayTwr", "auto arrival spacing")]
    [InlineData(SettingsSectionId.ScenarioDefaults, "RpoShowPilotSpeech", "sim-initiated pilot transmissions")]
    [InlineData(SettingsSectionId.ScenarioDefaults, "PilotsSayWhenToDescendApp", "top of descent")]
    [InlineData(SettingsSectionId.ScenarioDefaults, "PilotsSayWhenToDescendCtr", "request lower")]
    [InlineData(SettingsSectionId.ScenarioDefaults, "ValidateDctFixes", "validate programmed route")]
    [InlineData(SettingsSectionId.ScenarioEditor, "ResetHiddenMetricCardsCommand", "reset hidden metric cards")]
    [InlineData(SettingsSectionId.ScenarioEditor, "NNumberFinderExcludeHelicopters", "finder hides helicopters")]
    [InlineData(SettingsSectionId.Terminal, "SoundCueWarningEnabled", "sound for wrn")]
    [InlineData(SettingsSectionId.Terminal, "SoundCueVolume", "cue volume")]
    [InlineData(SettingsSectionId.Terminal, "TerminalChatColor", "terminal channels chat")]
    [InlineData(SettingsSectionId.Speech, "SpeechEnabled", "speech-to-text stt")]
    [InlineData(SettingsSectionId.Speech, "AutoFocusInputAfterSpeech", "auto-focus after ptt")]
    [InlineData(SettingsSectionId.Speech, "SelectedSttModelCard.ViewLicenceCommand", "view licence")]
    [InlineData(SettingsSectionId.Speech, "StartPttKeyCaptureCommand", "ptt key")]
    [InlineData(SettingsSectionId.Speech, "SpeechSampleCaptureEnabled", "samples locally for review")]
    [InlineData(SettingsSectionId.Speech, "SpeechSampleCacheMaxMb", "max retained audio")]
    [InlineData(SettingsSectionId.Speech, "OpenSpeechSamplesFolderCommand", "open samples folder")]
    [InlineData(SettingsSectionId.Speech, "DeleteAllSpeechSamplesCommand", "delete all saved samples")]
    [InlineData(SettingsSectionId.Speech, "PilotVoiceEnabled", "text-to-speech tts")]
    [InlineData(SettingsSectionId.Speech, "UninstallPiperVoicePackCommand", "delete cached")]
    [InlineData(SettingsSectionId.Keys, "Keybind.AircraftSelect", "aircraft select key")]
    [InlineData(SettingsSectionId.Keys, "Keybind.TakeControl", "take control key")]
    [InlineData(SettingsSectionId.Keys, "Keybind.QuickBookmark", "quick bookmark key")]
    [InlineData(SettingsSectionId.Keys, "Keybind.RadarDialect", "radar dialect")]
    public void ASetting_IsFoundByItsFormerWords(SettingsSectionId section, string key, string query)
    {
        SettingsSearchResult result = SettingsSearch.Run(query, SettingsSearchCatalog.Entries);

        Assert.Contains(result.Matches, e => (e.Section == section) && (e.Key == key));
    }

    /// <summary>A Settings page reads its defaults from the preferences or leaves them out, so a changed default leaves no text wrong.</summary>
    [Fact]
    public void NoSectionText_StatesADefaultByHand()
    {
        List<string> found =
        [
            .. Enum.GetValues<SettingsSectionId>()
                .SelectMany(id => SectionTexts(id).Where(text => StatedDefaultRegex().IsMatch(text)).Select(text => $"{id}: {text}")),
        ];

        Assert.Empty(found);
    }

    /// <summary>The Export button for the selected macros says what it needs while it is grayed, and only then.</summary>
    [AvaloniaFact(Timeout = 300_000)]
    public void ExportSelectedMacros_SaysWhatItNeedsWhileGrayed()
    {
        var window = new SettingsWindow();
        window.ShowAndRunLayout();
        try
        {
            window.SelectSection(SettingsSectionId.Macros);
            window.ViewModel.StageMacros([new SavedMacro { Name = "M1", Expansion = "FH 10" }]);
            Dispatcher.UIThread.RunJobs();
            Control section = window.SectionView(SettingsSectionId.Macros);
            Button export = section.FindControl<Button>("ExportSelectedMacrosButton")!;
            DataGrid grid = section.FindControl<DataGrid>("MacroDataGrid")!;

            Assert.False(export.IsEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(export));
            Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(export) as string));

            grid.SelectedItems.Add(window.ViewModel.MacroRows[0]);
            Dispatcher.UIThread.RunJobs();
            Assert.True(export.IsEnabled);
            Assert.Null(ToolTip.GetTip(export));

            grid.SelectedItems.Clear();
            Dispatcher.UIThread.RunJobs();
            Assert.False(export.IsEnabled);
            Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(export) as string));
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>The note that Cancel does not undo a download or a delete stands above both groups, so it shows while they are collapsed.</summary>
    [AvaloniaFact(Timeout = 300_000)]
    public void Speech_SaysCancelDoesNotUndoADownload_AboveItsGroups()
    {
        var window = new SettingsWindow();
        window.ViewModel.SpeechEnabled = false;
        window.ViewModel.PilotVoiceEnabled = false;
        window.SelectSection(SettingsSectionId.Speech);
        window.ShowAndRunLayout();
        try
        {
            TextBlock? note = window.SectionView(SettingsSectionId.Speech).FindControl<TextBlock>("ImmediateActionsNote");

            Assert.NotNull(note);
            Assert.False(string.IsNullOrWhiteSpace(note.Text));
            Assert.True(note.IsEffectivelyVisible);
            Assert.Empty(note.GetLogicalAncestors().OfType<Expander>());
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public void TheCopyDialogsColumns_HaveASingular()
    {
        Assert.Equal("1", Digits(ColumnsPart(1)));
        Assert.Equal("12", Digits(ColumnsPart(12)));
        Assert.Equal(Words(ColumnsPart(2)), Words(ColumnsPart(3)));
        Assert.NotEqual(Words(ColumnsPart(1)), Words(ColumnsPart(2)));
    }

    /// <summary>A file written while the two removed settings existed still loads its other settings, and the next save drops the keys.</summary>
    [Fact]
    public void AnOldPreferencesFile_WithTheRemovedSettings_StillLoads()
    {
        string[] removed = ["tpaConeHalfAngleDegrees", "signatureHelpPlacement"];
        var file = new JsonObject
        {
            ["tpaConeHalfAngleDegrees"] = 6.5,
            ["signatureHelpPlacement"] = "Below",
            ["terminalFontSize"] = 17,
        };
        File.WriteAllText(UserPreferences.FilePath, file.ToJsonString());

        var preferences = new UserPreferences();
        Assert.Equal(17, preferences.TerminalFontSize);

        preferences.SetShowAtpa(!preferences.ShowAtpa);
        JsonObject written = JsonNode.Parse(File.ReadAllText(UserPreferences.FilePath))!.AsObject();
        Assert.Equal(17, written["terminalFontSize"]!.GetValue<int>());
        Assert.DoesNotContain(removed, written.ContainsKey);
    }

    private static string ColumnsPart(int columns)
    {
        LayoutCopyGroup group = ViewSettingsCopyCatalog.LayoutGroups.Single(g => g.Key == ViewSettingsCopyCatalog.LayoutColumnsKey);
        List<string> order = [.. Enumerable.Range(1, columns).Select(i => $"C{i}")];
        var layout = new SavedLayout { DataGridLayout = new SavedGridLayout { ColumnOrder = order } };
        return group.Describe(layout).Split(',')[0];
    }

    private static string Digits(string text) => new([.. text.Where(char.IsDigit)]);

    private static string Words(string text) => new([.. text.Where(char.IsLetter)]);

    private static IEnumerable<string> SectionTexts(SettingsSectionId id)
    {
        string path = Path.Combine(FindRepoRoot(), "src", "Yaat.Client", "Views", "Settings", $"{id}Section.axaml");
        return XDocument
            .Load(path)
            .Descendants()
            .SelectMany(e => e.Attributes())
            .Where(a => a.Name.LocalName is "Text" or "Content" or "ToolTip.Tip" or "PlaceholderText")
            .Select(a => a.Value)
            .Where(value => !value.StartsWith('{'));
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while ((directory is not null) && !File.Exists(Path.Combine(directory.FullName, "yaat.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException($"yaat.slnx not found above {AppContext.BaseDirectory}");
    }

    [GeneratedRegex(@"\b[Bb]y default\b|\b(?<!no )[Dd]efaults?(:| to\b| on\b| off\b| \d)|\bDefault [A-Z]\w+\.")]
    private static partial Regex StatedDefaultRegex();
}
