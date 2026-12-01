using System.Text;
using Xunit;

namespace Yaat.Sim.Tests;

/// <summary>
/// <see cref="StoreFiles.WriteAtomically"/> writes through a temp file and a replacing move: UTF-8 without a byte order
/// mark, no temp file left behind, a bare file name resolved against the current directory, and the old file kept when
/// the target stays locked through every attempt.
/// </summary>
public sealed class StoreFilesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "yaat-sim-tests", "store-files", Guid.NewGuid().ToString("N"));

    public StoreFilesTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void WriteAtomically_BareFileName_WritesInTheCurrentDirectory()
    {
        string name = $"store-files-{Guid.NewGuid():N}.txt";
        string full = Path.Combine(Directory.GetCurrentDirectory(), name);
        try
        {
            StoreFiles.WriteAtomically(name, "bare name");

            Assert.Equal("bare name", File.ReadAllText(full));
            Assert.Empty(Directory.GetFiles(Directory.GetCurrentDirectory(), name + ".*.tmp"));
        }
        finally
        {
            File.Delete(full);
        }
    }

    [Fact]
    public void WriteAtomically_WritesUtf8WithoutBom_AndLeavesNoTempFile()
    {
        string path = Path.Combine(_dir, "utf8.txt");
        const string Text = "café — Ünïcode";

        StoreFiles.WriteAtomically(path, Text);

        Assert.Equal(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(Text), File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void WriteAtomically_TargetLockedPastTheRetries_ThrowsAndLeavesTheTargetIntact()
    {
        // FileShare.None is a mandatory lock only on Windows; Unix file locks are advisory, so the move would succeed.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Holding the target open blocks the replacing move only on Windows.");
        string path = Path.Combine(_dir, "locked.txt");
        const string OldContent = "old";
        File.WriteAllText(path, OldContent);

        Exception? failure;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            failure = Record.Exception(() => StoreFiles.WriteAtomically(path, "new"));
        }

        Assert.True(failure is IOException or UnauthorizedAccessException, $"expected the replacing move to fail, got {failure}");
        Assert.Equal(OldContent, File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void WriteAtomically_EmptyPath_Throws() => Assert.Throws<ArgumentException>(() => StoreFiles.WriteAtomically("", "text"));

    [Fact]
    public void WriteAtomically_NullText_Throws() =>
        Assert.Throws<ArgumentNullException>(() => StoreFiles.WriteAtomically(Path.Combine(_dir, "null.txt"), null!));

    [Fact]
    public void WriteAtomically_MissingFolder_IsCreated()
    {
        string path = Path.Combine(_dir, "sub", "x.txt");

        StoreFiles.WriteAtomically(path, "created");

        Assert.Equal("created", File.ReadAllText(path));
    }
}
