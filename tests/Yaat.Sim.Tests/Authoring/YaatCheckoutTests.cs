using Xunit;
using Yaat.Sim.Authoring;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// <see cref="YaatCheckout.Validate"/>: a YAAT source checkout holds yaat.slnx and ARTCC folders under
/// src/Yaat.Sim/Data/ARTCCs, with or without a .git directory.
/// </summary>
public sealed class YaatCheckoutTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "yaat-checkout-" + Guid.NewGuid().ToString("N"));

    public YaatCheckoutTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Validate_SolutionAndArtccFolders_IsACheckout()
    {
        MakeCheckout();

        YaatCheckoutCheck check = YaatCheckout.Validate(_root);

        Assert.True(check.IsCheckout);
        Assert.Null(check.Problem);
        Assert.Equal(Path.GetFullPath(Path.Combine(_root, "src", "Yaat.Sim", "Data", "ARTCCs")), check.ArtccsFolder);
    }

    [Fact]
    public void Validate_WorktreeWithGitFile_IsACheckout()
    {
        MakeCheckout();
        File.WriteAllText(Path.Combine(_root, ".git"), "gitdir: X/.git/worktrees/w\n");

        Assert.True(YaatCheckout.Validate(_root).IsCheckout);
    }

    [Fact]
    public void Validate_NoSolutionFile_IsNotACheckout()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src", "Yaat.Sim", "Data", "ARTCCs", "ZOA"));

        YaatCheckoutCheck check = YaatCheckout.Validate(_root);

        Assert.False(check.IsCheckout);
        Assert.Null(check.ArtccsFolder);
        Assert.Contains("yaat.slnx", check.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_NoArtccFolders_IsNotACheckout()
    {
        File.WriteAllText(Path.Combine(_root, "yaat.slnx"), "<Solution />");
        Directory.CreateDirectory(Path.Combine(_root, "src", "Yaat.Sim", "Data", "ARTCCs"));

        YaatCheckoutCheck check = YaatCheckout.Validate(_root);

        Assert.False(check.IsCheckout);
        Assert.Contains("src/Yaat.Sim/Data/ARTCCs", check.Problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void Validate_NoFolder_IsNotACheckout(string? folder) => Assert.False(YaatCheckout.Validate(folder).IsCheckout);

    [Fact]
    public void Validate_MissingFolder_IsNotACheckout()
    {
        YaatCheckoutCheck check = YaatCheckout.Validate(Path.Combine(_root, "missing"));

        Assert.False(check.IsCheckout);
        Assert.Contains("does not exist", check.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_UnreadableArtccsFolder_IsNotACheckout_WithoutThrowing()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no Unix mode to take a folder's read permission away");
        MakeCheckout();
        string artccs = Path.Combine(_root, "src", "Yaat.Sim", "Data", "ARTCCs");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.SetUnixFileMode(artccs, UnixFileMode.None);
        try
        {
            YaatCheckoutCheck check = YaatCheckout.Validate(_root);

            Assert.False(check.IsCheckout);
            Assert.StartsWith($"Reading {_root} failed: ", check.Problem, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(artccs, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private void MakeCheckout()
    {
        File.WriteAllText(Path.Combine(_root, "yaat.slnx"), "<Solution />");
        Directory.CreateDirectory(Path.Combine(_root, "src", "Yaat.Sim", "Data", "ARTCCs", "ZOA", "Airports"));
    }
}
