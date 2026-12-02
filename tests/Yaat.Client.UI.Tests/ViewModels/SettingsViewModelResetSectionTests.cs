using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Services.Speech;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Situation;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// Reset section puts every setting the selected section shows back to the fresh-file default as a pending edit:
/// the preferences keep the old value until Apply, and Cancel discards the reset. Link-only sections have nothing
/// to reset, so the command is disabled there.
/// </summary>
public class SettingsViewModelResetSectionTests
{
    private const CanonicalCommandType VerbUnderTest = CanonicalCommandType.FlyHeading;

    [AvaloniaFact(Timeout = 60_000)]
    public void General_ResetsDiscordAndWindows() =>
        AssertResetsToDefault(
            SettingsSectionId.General,
            vm =>
            {
                vm.DiscordRichPresenceEnabled = false;
                vm.RaiseWindowsTogether = false;
                vm.MainWindowTopmost = true;
            },
            vm => (vm.DiscordRichPresenceEnabled, vm.RaiseWindowsTogether, vm.MainWindowTopmost),
            p => (p.DiscordRichPresenceEnabled, p.RaiseWindowsTogether, p.MainWindowGeometry?.IsTopmost ?? false)
        );

    [AvaloniaFact(Timeout = 60_000)]
    public void General_KeepsTheInitials()
    {
        var vm = new SettingsViewModel { UserInitials = "QX" };
        vm.ApplyCommand.Execute(null);

        vm.SelectedSection = SettingsSectionId.General;
        vm.ResetSectionCommand.Execute(null);
        vm.ApplyCommand.Execute(null);

        Assert.Equal("QX", vm.UserInitials);
        Assert.Equal("QX", new UserPreferences().UserInitials);
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void Appearance_ResetsFontSizesZoomsAndRenderer() =>
        AssertResetsToDefault(
            SettingsSectionId.Appearance,
            vm =>
            {
                vm.TerminalFontSize = 16;
                vm.StripsZoomPercent = 120;
                vm.SelectedRendererModeIndex = 3;
            },
            vm => (vm.TerminalFontSize, vm.StripsZoomPercent, vm.SelectedRendererModeIndex),
            p => (p.TerminalFontSize, p.StripsZoomPercent, (int)p.RendererMode)
        );

    [AvaloniaFact(Timeout = 60_000)]
    public void ScenarioDefaults_ResetsItsSettings() =>
        AssertResetsToDefault(
            SettingsSectionId.ScenarioDefaults,
            vm =>
            {
                vm.AutoAcceptDelaySeconds = 9;
                vm.SelectedAutoCrossRunwayModeIndex = (int)AutoCrossRunwayMode.InactiveOnly;
                vm.SelectedAutoDeleteIndex = 2;
                vm.SoloParkingInitialCallupIntervalSeconds = 40;
                vm.SoloArrivalGeneratorRatePercent = 35;
                vm.SelectedSoloAdvisoryPrefillIndex = 1;
                vm.SoloAdvisoryLiveCheck = true;
            },
            vm =>
                (
                    vm.AutoAcceptDelaySeconds,
                    (AutoCrossRunwayMode)vm.SelectedAutoCrossRunwayModeIndex,
                    SettingsViewModel.IndexToAutoDeleteOverride(vm.SelectedAutoDeleteIndex),
                    SoloPacing.ParkingInitialCallupIntervalSecondsToRate(vm.SoloParkingInitialCallupIntervalSeconds),
                    vm.SoloArrivalGeneratorRatePercent,
                    (SoloAdvisoryPrefill)vm.SelectedSoloAdvisoryPrefillIndex,
                    vm.SoloAdvisoryLiveCheck
                ),
            p =>
                (
                    p.AutoAcceptDelaySeconds,
                    p.AutoCrossRunwayMode,
                    p.AutoDeleteOverride,
                    p.SoloParkingInitialCallupRatePercent,
                    p.SoloArrivalGeneratorRatePercent,
                    p.SoloAdvisoryPrefill,
                    p.SoloAdvisoryLiveCheck
                )
        );

    [AvaloniaFact(Timeout = 60_000)]
    public void ScenarioEditor_ResetsTheBackupCount() =>
        AssertResetsToDefault(
            SettingsSectionId.ScenarioEditor,
            vm => vm.ScenarioBackupsKept = 3,
            vm => vm.ScenarioBackupsKept,
            p => p.ScenarioBackupsKept
        );

    [AvaloniaFact(Timeout = 60_000)]
    public void Radar_ResetsItsSettingsAndColours() =>
        AssertResetsToDefault(
            SettingsSectionId.Radar,
            vm =>
            {
                vm.TpaConeHalfAngleDegrees = 6.0;
                vm.SelectedColor = "#123456";
                vm.AssignmentTintEnabled = true;
                vm.OtherRpoTintEnabled = true;
            },
            vm => (vm.TpaConeHalfAngleDegrees, vm.SelectedColor, vm.AssignmentTintEnabled, vm.OtherRpoTintEnabled),
            p => (p.TpaConeHalfAngleDegrees, p.SelectedColor, p.AssignmentTintEnabled, p.OtherRpoTintEnabled)
        );

    [AvaloniaFact(Timeout = 60_000)]
    public void Ground_ResetsItsSettingsAndColours() =>
        AssertResetsToDefault(
            SettingsSectionId.Ground,
            vm =>
            {
                vm.GroundBackgroundColor = "#123456";
                vm.GroundSatelliteImageBrightness = 10;
                vm.GroundShowAllTaxiRoutes = true;
            },
            vm => (vm.GroundBackgroundColor, vm.GroundSatelliteImageBrightness, vm.GroundShowAllTaxiRoutes),
            p => (p.GroundColors.Background, p.GroundSatelliteImageBrightness, p.GroundShowAllTaxiRoutes)
        );

    [AvaloniaFact(Timeout = 60_000)]
    public void Terminal_ResetsItsColoursAndTheClearOnLoadToggle() =>
        AssertResetsToDefault(
            SettingsSectionId.Terminal,
            vm =>
            {
                vm.TerminalSayColor = "#123456";
                vm.ClearTerminalOnScenarioLoad = true;
            },
            vm => (vm.TerminalSayColor, vm.ClearTerminalOnScenarioLoad),
            p => (p.TerminalColors.Say, p.ClearTerminalOnScenarioLoad)
        );

    [AvaloniaFact(Timeout = 60_000)]
    public void Terminal_ResetsTheSoundCues() =>
        AssertResetsToDefault(
            SettingsSectionId.Terminal,
            vm =>
            {
                vm.SoundCueSayEnabled = false;
                vm.SoundCueWarningEnabled = false;
                vm.SelectedSoundCueSayIndex = 1;
                vm.SelectedSoundCueWarningIndex = 2;
                vm.SoundCueVolume = 10;
            },
            vm =>
                (
                    vm.SoundCueSayEnabled,
                    vm.SoundCueWarningEnabled,
                    vm.SoundCueSaySoundId,
                    vm.SoundCueWarningSoundId,
                    vm.SoundCueVolume,
                    vm.SoundCueSayFile
                ),
            p => (p.SoundCueSayEnabled, p.SoundCueWarningEnabled, p.SoundCueSaySound, p.SoundCueWarningSound, p.SoundCueVolume, p.SoundCueSayFile)
        );

    [AvaloniaFact(Timeout = 60_000)]
    public void CommandInput_ResetsItsSettings() =>
        AssertResetsToDefault(
            SettingsSectionId.CommandInput,
            vm =>
            {
                vm.AutoExpandSuggestionOnEnter = false;
                vm.SelectedSignatureHelpPlacementIndex = 1;
            },
            vm => (vm.AutoExpandSuggestionOnEnter, vm.SelectedSignatureHelpPlacementIndex),
            p => (p.AutoExpandSuggestionOnEnter, p.SignatureHelpPlacement == "Below" ? 1 : 0)
        );

    [AvaloniaFact(Timeout = 60_000)]
    public void CommandVerbs_ResetsEveryVerb() =>
        AssertResetsToDefault(
            SettingsSectionId.CommandVerbs,
            vm => vm.VerbMappings.First(r => r.CommandType == VerbUnderTest).Aliases = "ZZTEST",
            vm => vm.VerbMappings.First(r => r.CommandType == VerbUnderTest).Aliases,
            p => string.Join(", ", p.CommandScheme.Patterns[VerbUnderTest].Aliases)
        );

    [AvaloniaFact(Timeout = 60_000)]
    public void Macros_ClearsEveryMacro_AndTheAliasFolder() =>
        AssertResetsToDefault(
            SettingsSectionId.Macros,
            vm =>
            {
                vm.MacroRows.Add(new MacroRow { Name = "TST", Expansion = "CM 50" });
                vm.CrcAliasDirectory = "C:/aliases";
            },
            vm => (vm.MacroRows.Count, vm.CrcAliasDirectory),
            p => (p.Macros.Count, p.CrcAliasDirectory ?? "")
        );

    [AvaloniaFact(Timeout = 60_000)]
    public void QuickCommands_ResetsEveryList() =>
        AssertResetsToDefault(
            SettingsSectionId.QuickCommands,
            vm =>
            {
                vm.SelectedQuickCommandSituation = vm.QuickCommandSituations.Single(r => r.Situation == AircraftSituation.Final);
                vm.MoveQuickCommandEntry(0, 2);
                Assert.True(vm.SelectedQuickCommandSituation!.IsChanged);
                vm.SelectedQuickCommandSituation = vm.QuickCommandSituations.Single(r => r.Situation == AircraftSituation.Taxiing);
                vm.RemoveQuickCommandEntry(vm.QuickCommandEntries[0]);
            },
            vm => vm.QuickCommandSituations.Count(r => r.IsChanged),
            p => p.QuickCommandOverrides.Count
        );

    [AvaloniaFact(Timeout = 60_000)]
    public void Keys_ResetsTheKeys() =>
        AssertResetsToDefault(
            SettingsSectionId.Keys,
            vm =>
            {
                vm.KeybindRows.Single(r => r.Id == "TakeControl").StartCaptureCommand.Execute(null);
                vm.CaptureKey(Key.Y, KeyModifiers.Control);
                vm.KeybindRows.Single(r => r.Id == "PopOutMetar").StartCaptureCommand.Execute(null);
                vm.CaptureKey(Key.J, KeyModifiers.Control);
            },
            vm => (vm.KeybindRows.Single(r => r.Id == "TakeControl").Display, vm.KeybindRows.Single(r => r.Id == "PopOutMetar").Display),
            p => (SettingsViewModel.KeyComboToDisplay(p.TakeControlKey), SettingsViewModel.KeyComboToDisplay(p.PopOutMetarKey))
        );

    [AvaloniaFact(Timeout = 60_000)]
    public void Speech_ResetsTheSettings() =>
        AssertResetsToDefault(
            SettingsSectionId.Speech,
            vm =>
            {
                vm.PilotVoiceVolume = 30;
                vm.LlmGpuLayers = 10;
                vm.AutoFocusInputAfterSpeech = false;
                vm.SelectedSttModelCard = vm.SttModelCards.Single(c => c.IsWhisper);
                vm.SelectedSttMode = SttMode.Fast;
                vm.SelectedSttDevice = SttDevice.Gpu;
            },
            vm =>
                (
                    vm.PilotVoiceVolume,
                    vm.LlmGpuLayers,
                    vm.AutoFocusInputAfterSpeech,
                    vm.SelectedSttModelCard?.Engine,
                    vm.SelectedSttMode,
                    vm.SelectedSttDevice
                ),
            p => (p.PilotVoiceVolume, p.LlmGpuLayers, p.AutoFocusInputAfterSpeech, (SttEngine?)p.SttEngine, p.SttMode, p.SttDevice)
        );

    [AvaloniaFact(Timeout = 60_000)]
    public void AudioDevices_ResetsToTheSystemDefault() =>
        AssertResetsToDefault(
            SettingsSectionId.AudioDevices,
            vm => vm.AudioInputDevice = "Test microphone",
            vm => vm.AudioInputDevice,
            p => p.AudioInputDevice
        );

    [AvaloniaFact(Timeout = 60_000)]
    public void ServerAdmin_TurnsAdminModeOff_AndEmptiesThePassword() =>
        AssertResetsToDefault(
            SettingsSectionId.ServerAdmin,
            vm =>
            {
                vm.IsAdminMode = true;
                vm.AdminPassword = "secret";
            },
            vm => (vm.IsAdminMode, vm.AdminPassword),
            p => (p.IsAdminMode, p.AdminPassword)
        );

    [AvaloniaTheory(Timeout = 60_000)]
    [InlineData(SettingsSectionId.AircraftList)]
    [InlineData(SettingsSectionId.StripsAndTdls)]
    public void LinkOnlySections_DisableReset(SettingsSectionId section)
    {
        var vm = new SettingsViewModel(UserPreferences.CreateDefaults()) { SelectedSection = section };

        Assert.False(vm.ResetSectionCommand.CanExecute(null));
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void TheFooterButton_FollowsTheSelectedSection()
    {
        var window = new SettingsWindow();
        window.ShowAndRunLayout();
        try
        {
            Button reset = window.FindControl<Button>("ResetSectionButton")!;
            Assert.True(reset.IsEffectivelyEnabled);

            window.SelectSection(SettingsSectionId.AircraftList);
            Dispatcher.UIThread.RunJobs();

            Assert.False(reset.IsEffectivelyEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void CancelAfterReset_LeavesThePreferencesUnchanged()
    {
        new UserPreferences().SetPilotVoiceSettings(enabled: true, volume: 30, radioFxEnabled: false, speechRate: 1.3);
        using var sttDownloads = new SttDownloads(SttDownloads.DefaultManifestPath, SttModelInstaller.InstallRootDefault, TimeProvider.System);
        var window = new SettingsWindow(
            new UserPreferences(),
            new SettingsWindowServices(
                AudioCapture: null,
                SpeechSampleStore: null,
                new FavoriteStore(FavoriteStore.DefaultRootDir),
                sttDownloads,
                SttBench: null
            )
        );
        window.ShowAndRunLayout();
        var vm = (SettingsViewModel)window.DataContext!;

        window.SelectSection(SettingsSectionId.Speech);
        Dispatcher.UIThread.RunJobs();
        vm.ResetSectionCommand.Execute(null);
        window.FindControl<Button>("CancelButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.False(window.IsVisible);
        Assert.Equal(30, new UserPreferences().PilotVoiceVolume);
    }

    // Edits the section away from its defaults and commits that, then checks Reset section shows the defaults while the
    // preferences keep the edit, and that Apply then commits the defaults.
    private static void AssertResetsToDefault<T>(
        SettingsSectionId section,
        Action<SettingsViewModel> edit,
        Func<SettingsViewModel, T> shown,
        Func<UserPreferences, T> stored
    )
    {
        var vm = new SettingsViewModel();
        edit(vm);
        vm.ApplyCommand.Execute(null);
        T edited = stored(new UserPreferences());
        T defaults = stored(UserPreferences.CreateDefaults());
        Assert.NotEqual(defaults, edited);

        vm.SelectedSection = section;
        vm.ResetSectionCommand.Execute(null);

        Assert.Equal(defaults, shown(vm));
        Assert.Equal(edited, stored(new UserPreferences()));

        vm.ApplyCommand.Execute(null);

        Assert.Equal(defaults, stored(new UserPreferences()));
    }
}
