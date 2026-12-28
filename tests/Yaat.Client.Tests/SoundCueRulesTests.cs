using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;

namespace Yaat.Client.Tests;

/// <summary>
/// The pure rules behind the SAY and WRN sound cues: which live terminal entries cue, and when a SAY entry counts as spoken
/// aloud (and so does not cue).
/// </summary>
public class SoundCueRulesTests
{
    private static readonly SoundCueSettings BothOn = new(SayEnabled: true, WarningEnabled: true);

    [Fact]
    public void Say_LiveVisibleUnspokenEnabled_CuesSay() =>
        Assert.Equal(SoundCue.Say, SoundCueRules.Decide(TerminalEntryKind.Say, isHistory: false, visible: true, spokenAloud: false, BothOn));

    [Fact]
    public void PilotSpeech_LiveVisibleUnspokenEnabled_CuesSay() =>
        Assert.Equal(SoundCue.Say, SoundCueRules.Decide(TerminalEntryKind.PilotSpeech, isHistory: false, visible: true, spokenAloud: false, BothOn));

    [Fact]
    public void Say_SpokenAloud_DoesNotCue() =>
        Assert.Null(SoundCueRules.Decide(TerminalEntryKind.Say, isHistory: false, visible: true, spokenAloud: true, BothOn));

    [Fact]
    public void Say_Voiced_WhileVoiceSpeaks_DoesNotCue()
    {
        bool spoken = SoundCueRules.IsSpokenAloud(pilotVoiceSpeaks: true, pilotVoiceVolume: 80, voiced: true);

        Assert.True(spoken);
        Assert.Null(SoundCueRules.Decide(TerminalEntryKind.Say, isHistory: false, visible: true, spoken, BothOn));
    }

    [Fact]
    public void Say_NotVoiced_WhileVoiceSpeaks_CuesSay()
    {
        bool spoken = SoundCueRules.IsSpokenAloud(pilotVoiceSpeaks: true, pilotVoiceVolume: 80, voiced: false);

        Assert.False(spoken);
        Assert.Equal(SoundCue.Say, SoundCueRules.Decide(TerminalEntryKind.Say, isHistory: false, visible: true, spoken, BothOn));
    }

    [Fact]
    public void Say_Voiced_WhileVoiceMuted_CuesSay()
    {
        bool spoken = SoundCueRules.IsSpokenAloud(pilotVoiceSpeaks: true, pilotVoiceVolume: 0, voiced: true);

        Assert.False(spoken);
        Assert.Equal(SoundCue.Say, SoundCueRules.Decide(TerminalEntryKind.Say, isHistory: false, visible: true, spoken, BothOn));
    }

    [Fact]
    public void Say_Voiced_WhileVoiceSilent_IsNotSpokenAloud() =>
        Assert.False(SoundCueRules.IsSpokenAloud(pilotVoiceSpeaks: false, pilotVoiceVolume: 80, voiced: true));

    [Fact]
    public void Say_Disabled_DoesNotCue() =>
        Assert.Null(
            SoundCueRules.Decide(TerminalEntryKind.Say, isHistory: false, visible: true, spokenAloud: false, new SoundCueSettings(false, true))
        );

    [Fact]
    public void Warning_LiveVisibleEnabled_CuesWarning() =>
        Assert.Equal(SoundCue.Warning, SoundCueRules.Decide(TerminalEntryKind.Warning, isHistory: false, visible: true, spokenAloud: false, BothOn));

    [Fact]
    public void Warning_Disabled_DoesNotCue() =>
        Assert.Null(
            SoundCueRules.Decide(TerminalEntryKind.Warning, isHistory: false, visible: true, spokenAloud: false, new SoundCueSettings(true, false))
        );

    [Theory]
    [InlineData(TerminalEntryKind.Say)]
    [InlineData(TerminalEntryKind.PilotSpeech)]
    [InlineData(TerminalEntryKind.Warning)]
    public void AnyHistoryEntry_DoesNotCue(TerminalEntryKind kind) =>
        Assert.Null(SoundCueRules.Decide(kind, isHistory: true, visible: true, spokenAloud: false, BothOn));

    [Theory]
    [InlineData(TerminalEntryKind.Say)]
    [InlineData(TerminalEntryKind.PilotSpeech)]
    [InlineData(TerminalEntryKind.Warning)]
    public void HiddenChannel_DoesNotCue(TerminalEntryKind kind) =>
        Assert.Null(SoundCueRules.Decide(kind, isHistory: false, visible: false, spokenAloud: false, BothOn));

    [Theory]
    [InlineData(null, "OAK_TWR")]
    [InlineData("", "OAK_TWR")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("oak_twr", "OAK_TWR")]
    [InlineData("OAK_TWR", "OAK_TWR")]
    public void StudentSideOrTheStudentsOwnPosition_IsOnTheStudentsFrequency(string? frequency, string? studentPositionKey) =>
        Assert.True(SoundCueRules.IsOnTheStudentsFrequency(frequency, studentPositionKey));

    [Theory]
    [InlineData("NCT_4U", "OAK_TWR")]
    [InlineData("?", "OAK_TWR")]
    [InlineData("OAK_TWR", null)]
    public void AnotherPosition_OrNoStudentPositionKnown_IsNotOnTheStudentsFrequency(string frequency, string? studentPositionKey) =>
        Assert.False(SoundCueRules.IsOnTheStudentsFrequency(frequency, studentPositionKey));

    [Theory]
    [InlineData(true, "NCT_4U", false)]
    [InlineData(true, "OAK_TWR", true)]
    [InlineData(true, null, true)]
    [InlineData(false, "NCT_4U", true)]
    [InlineData(false, null, true)]
    public void OffFrequencyLine_IsHeardOnlyOutsideASoloSession(bool soloSession, string? frequency, bool heard) =>
        Assert.Equal(heard, SoundCueRules.IsHeard(soloSession, frequency, "OAK_TWR"));

    [Theory]
    [InlineData(true, "s1", "s1", "", true)]
    [InlineData(true, "s1", "s1", "OAK_TWR", true)]
    [InlineData(false, "s1", "s1", "", false)]
    [InlineData(true, "s1", "s2", "", false)]
    [InlineData(true, "s1", "S1", "", false)]
    [InlineData(true, "s1", null, "", false)]
    [InlineData(true, "s1", "s1", "NCT_4U", false)]
    public void Transmission_IsVoicedOnlyWhenTheVoiceSpeaks_InTheLoadedScenario_OnTheStudentsFrequency(
        bool pilotVoiceSpeaks,
        string scenarioId,
        string? activeScenarioId,
        string frequency,
        bool voiced
    ) => Assert.Equal(voiced, SoundCueRules.IsVoiced(pilotVoiceSpeaks, scenarioId, activeScenarioId, frequency, "OAK_TWR"));

    [Theory]
    [InlineData(TerminalEntryKind.System)]
    [InlineData(TerminalEntryKind.Command)]
    [InlineData(TerminalEntryKind.Response)]
    [InlineData(TerminalEntryKind.Error)]
    [InlineData(TerminalEntryKind.Chat)]
    [InlineData(TerminalEntryKind.Tdls)]
    [InlineData(TerminalEntryKind.Strip)]
    public void OtherKinds_DoNotCue(TerminalEntryKind kind) =>
        Assert.Null(SoundCueRules.Decide(kind, isHistory: false, visible: true, spokenAloud: false, BothOn));
}
