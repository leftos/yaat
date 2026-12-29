using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests.Data;

/// <summary>
/// <c>CacheFile</c> replaces a file several processes share: the old content stays when the target is held open, no
/// temporary file is left, and writers running at once leave one writer's content whole.
/// </summary>
public sealed class CacheFileTests : IDisposable
{
    private const string OldContent = "old";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "yaat-sim-tests", "cache-file", Guid.NewGuid().ToString("N"));
    private readonly string _path;

    public CacheFileTests()
    {
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "manifest.json");
        File.WriteAllText(_path, OldContent);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static Task<bool> Write(string path, string text) => Write(path, text, static (_, _) => Task.CompletedTask);

    private static Task<bool> Write(string path, string text, Func<TimeSpan, CancellationToken, Task> pause) =>
        CacheFile.WriteTextAsync(path, text, pause, NullLogger.Instance, TestContext.Current.CancellationToken);

    [Fact]
    public async Task TargetHeldThroughEveryTry_ReturnsFalse_AndKeepsTheOldContent()
    {
        // FileShare.None is a mandatory lock only on Windows; Unix file locks are advisory, so the move would succeed.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Holding the target open blocks the replacing move only on Windows.");

        bool written;
        using (new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            written = await Write(_path, "new");
        }

        Assert.False(written);
        Assert.Equal(OldContent, File.ReadAllText(_path));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public async Task TargetLetGoBeforeTheSecondTry_IsReplaced()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Holding the target open blocks the replacing move only on Windows.");
        var holder = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.None);
        int pauses = 0;

        bool written = await Write(
            _path,
            "new",
            (_, _) =>
            {
                pauses++;
                holder.Dispose();
                return Task.CompletedTask;
            }
        );

        Assert.True(written);
        Assert.Equal(1, pauses);
        Assert.Equal("new", File.ReadAllText(_path));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public async Task WritersAtOnce_NoneThrows_AndOneContentIsLeftWhole()
    {
        string[] contents = [.. Enumerable.Range(0, 16).Select(i => new string((char)('a' + i), 1024 * 1024))];
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>[] writers =
        [
            .. contents.Select(content =>
                Task.Run(
                    async () =>
                    {
                        await start.Task;
                        return await Write(_path, content);
                    },
                    TestContext.Current.CancellationToken
                )
            ),
        ];

        start.SetResult();
        bool[] written = await Task.WhenAll(writers);

        Assert.Contains(true, written);
        Assert.Contains(File.ReadAllText(_path), contents);
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }
}
