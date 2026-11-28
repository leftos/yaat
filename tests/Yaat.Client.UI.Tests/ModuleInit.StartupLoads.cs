using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;

namespace Yaat.Client.UI.Tests;

// Only Yaat.Client.UI.Tests compiles this part; the assemblies that link ModuleInit.cs alone build no MainViewModel.
internal static partial class ModuleInit
{
    // A view model a test builds runs offline, its primary Scope runs with no pref-set or profile files, and its sound cues
    // play nowhere: both cues are on by default, and a real PortAudio stream per warning would chime and crash headless runs.
    static partial void InstallStartupLoads()
    {
        MainViewModel.StartupLoads = new OfflineStartupLoads();
        MainViewModel.ScopeStoreFactory = () => (null, null);
        SoundCueService.OutputFactory = _ => SilentSoundCueOutput.Instance;
    }

    private sealed class SilentSoundCueOutput : ISoundCueOutput
    {
        public static readonly SilentSoundCueOutput Instance = new();

        public Task PlayAsync(float[] samples, int sampleRate) => Task.CompletedTask;
    }
}
