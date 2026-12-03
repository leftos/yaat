using System.Runtime.Versioning;
using Xunit;
using Xunit.Sdk;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The scenario editor fixture's own teardown: whatever throws, the shared preferences and the temp folder are put back and
/// the queued post is disposed; the first exception is the one the test sees, and with none the unscoped-prompt check runs.
/// </summary>
public sealed class ScenarioEditorFixtureTests
{
    [Fact]
    public void Dispose_AnOwnedDisposeThrowsWithAnUnscopedPrompt_ThrowsTheOwnedExceptionAndRestores()
    {
        var fixture = new ScenarioEditorFixture();
        SavedState saved = Change(fixture);
        try
        {
            fixture.Own(new ThrowingDisposable());
            fixture.Prompts.UnscopedPrompts.Add(0);

            InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(fixture.Dispose);

            Assert.Equal("owned dispose failed", thrown.Message);
            AssertRestored(fixture, saved);
            Assert.False(Directory.Exists(saved.Root));
        }
        finally
        {
            Restore(fixture, saved);
        }
    }

    [Fact]
    public void Dispose_TheTempRootDeleteThrowsWithAnUnscopedPrompt_ThrowsTheDeleteExceptionAndRestores()
    {
        var fixture = new ScenarioEditorFixture();
        SavedState saved = Change(fixture);
        try
        {
            fixture.Prompts.UnscopedPrompts.Add(0);
            Type expected = OperatingSystem.IsWindows() ? typeof(IOException) : typeof(UnauthorizedAccessException);
            using (BlockDelete(fixture.ArtccCacheDir))
            {
                Exception? thrown = Record.Exception(fixture.Dispose);

                Assert.NotNull(thrown);
                Assert.Equal(expected, thrown.GetType());
            }

            AssertRestored(fixture, saved);
        }
        finally
        {
            Restore(fixture, saved);
        }
    }

    [Fact]
    public void Dispose_NothingThrowsWithAnUnscopedPrompt_FailsTheScopeCheck()
    {
        var fixture = new ScenarioEditorFixture();
        SavedState saved = Change(fixture);
        try
        {
            fixture.Prompts.UnscopedPrompts.Add(0);

            Assert.Throws<EmptyException>(fixture.Dispose);

            AssertRestored(fixture, saved);
            Assert.False(Directory.Exists(saved.Root));
        }
        finally
        {
            Restore(fixture, saved);
        }
    }

    [Fact]
    public void Dispose_AnOwnedDisposeThrows_DisposesTheQueuedPost()
    {
        var fixture = new ScenarioEditorFixture();
        SavedState saved = Change(fixture);
        try
        {
            fixture.Own(new ThrowingDisposable());

            Assert.Throws<InvalidOperationException>(fixture.Dispose);

            Assert.True(fixture.Ui.IsDisposed);
        }
        finally
        {
            Restore(fixture, saved);
        }
    }

    // An open's pickers load runs on the pool and creates the ARTCC config cache folder under the fixture's root
    // (HttpFileCache's CreateDirectory) before its first request; one still running at teardown writes there during or
    // after DeleteRoot ("Directory not empty", or a root left behind). Here the load is held on the pool, at its read
    // of the clock and before its first write, until the UI queue runs: the fixture must end it before deleting the root.
    [Fact]
    public async Task Dispose_AnOpensPickersLoadStillRunning_EndsItBeforeDeletingTheRoot()
    {
        var fixture = new ScenarioEditorFixture();
        string root = fixture.Root;
        using var held = new HeldStep();
        int armed = 0;
        Directory.CreateDirectory(fixture.ArtccCacheDir);
        File.WriteAllText(Path.Combine(fixture.ArtccCacheDir, "ZOA.json"), ScenarioEditorFixture.ZoaConfig());

        // A saved ZOA config makes the load read the clock first; once armed it holds there, then reads the copy as old,
        // so the load goes on to refresh the cache under the root.
        var configs = new ArtccConfigSource(
            new HttpClient(new StubArtccHandler(_ => ScenarioEditorFixture.ZoaConfig())),
            fixture.ArtccCacheDir,
            () =>
            {
                if (Interlocked.Exchange(ref armed, 0) == 1)
                {
                    held.Hold();
                    return DateTime.UtcNow.AddDays(1);
                }

                return DateTime.UtcNow;
            }
        );
        fixture.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await fixture.OpenEditorWith(s => s, s => s with { Configs = configs });
        Volatile.Write(ref armed, 1);
        await fixture.StartOpen(browser, "L1");
        await fixture.Ui.Run(editor.OpenTask);
        Task pickers = editor.General!.PickersLoaded;
        await held.Entered.WaitAsync(QueuedPost.Limit, TestContext.Current.CancellationToken);
        fixture.Ui.Post(held.Release);
        try
        {
            fixture.Dispose();

            Assert.True(pickers.IsCompleted, "The fixture deleted its root with an open's pickers load still running.");
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            held.Release();
            await Task.WhenAny(pickers, Task.Delay(QueuedPost.Limit, TestContext.Current.CancellationToken));
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    // Moves both shared preferences off their saved values and makes the temp root, so a teardown that skips either shows.
    private static SavedState Change(ScenarioEditorFixture fixture)
    {
        var saved = new SavedState(fixture.Preferences.ArtccId, fixture.Preferences.ScenarioEditorLastArtcc, fixture.Root);
        Directory.CreateDirectory(fixture.ArtccCacheDir);
        fixture.Preferences.SetArtccId(saved.ArtccId == "ZLA" ? "ZOA" : "ZLA");
        fixture.Preferences.SetScenarioEditorLastArtcc(saved.LastArtcc == "ZSE" ? "ZOA" : "ZSE");
        return saved;
    }

    // Makes deleting the folder fail until disposed: Windows refuses to delete a file held open with no sharing, and Unix to
    // unlink an entry of a folder the user cannot write to (a held file is only an advisory lock there).
    private static IDisposable BlockDelete(string dir)
    {
        string held = Path.Combine(dir, "held.txt");
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(held, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        }

        File.WriteAllText(held, "");
        return new ReadOnlyFolder(dir);
    }

    private static void AssertRestored(ScenarioEditorFixture fixture, SavedState saved)
    {
        Assert.Equal(saved.ArtccId, fixture.Preferences.ArtccId);
        Assert.Equal(saved.LastArtcc, fixture.Preferences.ScenarioEditorLastArtcc);
    }

    // Puts back what a failed teardown left, so a red test does not change the next one's preferences.
    private static void Restore(ScenarioEditorFixture fixture, SavedState saved)
    {
        if (fixture.Preferences.ArtccId != saved.ArtccId)
        {
            fixture.Preferences.SetArtccId(saved.ArtccId);
        }

        if (fixture.Preferences.ScenarioEditorLastArtcc != saved.LastArtcc)
        {
            fixture.Preferences.SetScenarioEditorLastArtcc(saved.LastArtcc);
        }

        if (Directory.Exists(saved.Root))
        {
            Directory.Delete(saved.Root, recursive: true);
        }
    }

    private sealed record SavedState(string ArtccId, string? LastArtcc, string Root);

    [UnsupportedOSPlatform("windows")]
    private sealed class ReadOnlyFolder : IDisposable
    {
        private readonly string _dir;
        private readonly UnixFileMode _mode;

        public ReadOnlyFolder(string dir)
        {
            _dir = dir;
            _mode = File.GetUnixFileMode(dir);
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        public void Dispose() => File.SetUnixFileMode(_dir, _mode);
    }

    private sealed class ThrowingDisposable : IDisposable
    {
        public void Dispose() => throw new InvalidOperationException("owned dispose failed");
    }
}
