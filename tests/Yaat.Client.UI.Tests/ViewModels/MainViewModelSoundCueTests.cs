using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// A warning the view model adds plays the WRN cue through the output <see cref="SoundCueService.OutputFactory"/> installs,
/// so the silent output the test assembly installs is the one every view model a test builds plays through.
/// </summary>
public class MainViewModelSoundCueTests
{
    [AvaloniaFact(Timeout = 300_000)]
    public async Task AWarningEntry_PlaysTheWarningCueThroughTheInstalledOutput()
    {
        Func<UserPreferences, ISoundCueOutput> installed = SoundCueService.OutputFactory;
        var recorder = new RecordingOutput();
        SoundCueService.OutputFactory = _ => recorder;
        try
        {
            var vm = new MainViewModel(new FakeFilePickerService());
            await vm.CrcAliasLoad;
            vm.Preferences.SetSoundCueWarning(true, UserPreferences.SoundCueWarningDefault, null);
            vm.Preferences.SetSoundCueVolume(UserPreferences.SoundCueVolumeDefault);
            vm.ShowWarningEntries = true;
            vm.TerminalSearchText = "";

            vm.AddWarningEntry("Sound cue hook check");

            Assert.True(recorder.PlayCount > 0);
        }
        finally
        {
            SoundCueService.OutputFactory = installed;
        }
    }

    // In a solo session a SAY line spoken on another position's frequency is not heard, so it plays no cue; a non-solo room
    // keeps every SAY cue.
    [AvaloniaTheory(Timeout = 300_000)]
    [InlineData(true, "NCT_4U", false)]
    [InlineData(true, "oak_twr", true)]
    [InlineData(true, "", true)]
    [InlineData(false, "NCT_4U", true)]
    public async Task ASayLine_CuesUnlessSoloAndOffTheStudentsFrequency(bool solo, string frequency, bool cues)
    {
        Func<UserPreferences, ISoundCueOutput> installed = SoundCueService.OutputFactory;
        var recorder = new RecordingOutput();
        SoundCueService.OutputFactory = _ => recorder;
        try
        {
            var vm = new MainViewModel(new FakeFilePickerService());
            await vm.CrcAliasLoad;
            vm.Preferences.SetSoundCueSay(true, UserPreferences.SoundCueSayDefault, null);
            vm.Preferences.SetSoundCueVolume(UserPreferences.SoundCueVolumeDefault);
            vm.ShowSayEntries = true;
            vm.TerminalSearchText = "";
            vm.SessionSoloTrainingMode = solo;
            vm.ActiveStudentPositionKey = "OAK_TWR";

            vm.OnTerminalEntry(new TerminalBroadcastDto("", "SayHeading", "N45912", "heading 270", DateTime.UtcNow, 10, null, false, frequency));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(cues, recorder.PlayCount > 0);
        }
        finally
        {
            SoundCueService.OutputFactory = installed;
        }
    }

    private sealed class RecordingOutput : ISoundCueOutput
    {
        private int _playCount;

        public int PlayCount => Volatile.Read(ref _playCount);

        public Task PlayAsync(float[] samples, int sampleRate)
        {
            Interlocked.Increment(ref _playCount);
            return Task.CompletedTask;
        }
    }
}
