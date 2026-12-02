using Xunit;
using Yaat.Sim.Weather;

namespace Yaat.Sim.Tests.Weather;

/// <summary>
/// <see cref="WindGridRegistry.IsolateForTests"/> gives a test a registry of its own, so no test's reset reaches a grid
/// another test pinned in the process-wide store. This class opens no scope of its own: it reaches the process store, so it
/// asserts only on grids no other test registers.
/// </summary>
public sealed class WindGridIsolationTests
{
    [Fact]
    public void ProcessPin_SurvivesAResetInsideAnIsolatedScope()
    {
        using IDisposable pin = WindGridRegistry.RegisterAndPin(GridWithoutLevels(0, 1), out string hash);

        using (WindGridRegistry.IsolateForTests())
        {
            WindGridRegistry.ResetForTests();
        }

        Assert.True(WindGridRegistry.TryGetField(hash, out _));
    }

    [Fact]
    public void IsolatedScope_StartsEmpty()
    {
        using IDisposable isolation = WindGridRegistry.IsolateForTests();

        Assert.Equal(0, WindGridRegistry.Count);
        Assert.True(WindGridRegistry.IsIsolated);
    }

    [Fact]
    public void RegistrationInsideAScope_DoesNotLeakOut()
    {
        string hash;
        using (WindGridRegistry.IsolateForTests())
        {
            hash = WindGridRegistry.Register(GridWithoutLevels(0, 2));
            Assert.True(WindGridRegistry.TryGetBytes(hash, out _));
        }

        Assert.False(WindGridRegistry.IsIsolated);
        Assert.False(WindGridRegistry.TryGetBytes(hash, out _));
    }

    [Fact]
    public async Task Scope_FlowsIntoTaskRunAndParallelFor()
    {
        using IDisposable isolation = WindGridRegistry.IsolateForTests();
        string hash = WindGridRegistry.Register(Grib2ReaderTests.LoadSample());

        bool inTask = await Task.Run(() => WindGridRegistry.TryGetField(hash, out _), TestContext.Current.CancellationToken);
        bool[] inLoop = new bool[4];
        Parallel.For(0, inLoop.Length, i => inLoop[i] = WindGridRegistry.TryGetField(hash, out _));

        Assert.True(inTask);
        Assert.All(inLoop, Assert.True);
    }

    [Fact]
    public void HandleDisposedInAnotherScope_ReleasesInTheStoreThatPinnedIt()
    {
        List<byte[]> grids = WindGridRegistryTests.DistinctGrids(WindGridRegistry.MaxUnpinned + 2);
        using IDisposable scopeA = WindGridRegistry.IsolateForTests();
        IDisposable pin = WindGridRegistry.RegisterAndPin(grids[0], out string hash);
        using (WindGridRegistry.IsolateForTests())
        {
            pin.Dispose();
        }

        foreach (byte[] other in grids.Skip(1))
        {
            WindGridRegistry.Register(other);
        }

        Assert.False(WindGridRegistry.TryGetField(hash, out _));
    }

    [Fact]
    public void ResetForTests_OutsideAScope_Throws()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(WindGridRegistry.ResetForTests);

        Assert.Contains("WindGridRegistry.IsolateForTests()", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Scopes_Nest()
    {
        List<byte[]> grids = WindGridRegistryTests.DistinctGrids(2);
        using IDisposable outer = WindGridRegistry.IsolateForTests();
        string outerHash = WindGridRegistry.Register(grids[0]);
        string innerHash;
        using (WindGridRegistry.IsolateForTests())
        {
            Assert.Equal(0, WindGridRegistry.Count);
            innerHash = WindGridRegistry.Register(grids[1]);
        }

        Assert.True(WindGridRegistry.TryGetBytes(outerHash, out _));
        Assert.False(WindGridRegistry.TryGetBytes(innerHash, out _));
        Assert.Equal(1, WindGridRegistry.Count);
    }

    /// <summary>
    /// The real sample without the messages of the isobaric levels at <paramref name="dropped"/> (indexes in the sample's
    /// level order): two levels dropped, so no other test registers the same bytes.
    /// </summary>
    private static byte[] GridWithoutLevels(params int[] dropped)
    {
        List<(double Level, byte[] Bytes)> messages = WindGridRegistryTests.SampleMessagesByLevel();
        List<double> levels = [.. messages.Select(m => m.Level).Distinct()];
        HashSet<double> droppedLevels = [.. dropped.Select(i => levels[i])];
        return [.. messages.Where(m => !droppedLevels.Contains(m.Level)).SelectMany(m => m.Bytes)];
    }
}
