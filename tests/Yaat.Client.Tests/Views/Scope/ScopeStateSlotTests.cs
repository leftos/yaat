using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Client.Views.Scope.Prefs;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// Each Scope window keeps its current state in its own slot of the student position: the primary Scope (slot 1) in
/// <c>current-position/{CALLSIGN}.json</c>, an extra window #n in <c>current-position/{CALLSIGN}#n.json</c>; a scenario with
/// no student position keeps the same slots in <c>current-scenario/{id}.json</c> and <c>current-scenario/{id}#n.json</c>.
/// </summary>
public sealed class ScopeStateSlotTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "yaat-scope-slot-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void TwoSlotsOfOneCallsign_SaveAndLoadApart()
    {
        ScopePrefSetStore store = NewStore();
        store.SavePositionCurrent("OAK_TWR", ScopePrefSetStore.PrimarySlot, Set(30));
        store.SavePositionCurrent("OAK_TWR", 2, Set(70));

        Assert.Equal(30, NewStore().LoadPositionCurrent("OAK_TWR", ScopePrefSetStore.PrimarySlot)!.RangeNm);
        Assert.Equal(70, NewStore().LoadPositionCurrent("OAK_TWR", 2)!.RangeNm);
    }

    [Fact]
    public void AnExtraSlot_IsItsOwnFileBesideThePrimarys()
    {
        NewStore().SavePositionCurrent("OAK_TWR", 2, Set(70));

        Assert.True(File.Exists(Path.Combine(_root, "current-position", "OAK_TWR#2.json")));
        Assert.False(File.Exists(Path.Combine(_root, "current-position", "OAK_TWR.json")));
    }

    [Fact]
    public void TwoSlotsOfOneScenario_SaveAndLoadApart_EachInItsOwnFile()
    {
        ScopePrefSetStore store = NewStore();
        store.SaveScenarioCurrent("S2-SFO-SE", ScopePrefSetStore.PrimarySlot, Set(30));
        store.SaveScenarioCurrent("S2-SFO-SE", 2, Set(70));

        Assert.Equal(30, NewStore().LoadScenarioCurrent("S2-SFO-SE", ScopePrefSetStore.PrimarySlot)!.RangeNm);
        Assert.Equal(70, NewStore().LoadScenarioCurrent("S2-SFO-SE", 2)!.RangeNm);
        Assert.True(File.Exists(Path.Combine(_root, "current-scenario", "S2-SFO-SE.json")));
        Assert.True(File.Exists(Path.Combine(_root, "current-scenario", "S2-SFO-SE#2.json")));
    }

    [Fact]
    public void AnUnsavedSlot_LoadsNothing()
    {
        NewStore().SavePositionCurrent("OAK_TWR", ScopePrefSetStore.PrimarySlot, Set(30));

        Assert.Null(NewStore().LoadPositionCurrent("OAK_TWR", 3));
    }

    [Fact]
    public void ASlotBelowOne_IsRefused()
    {
        ScopePrefSetStore store = NewStore();

        Assert.Throws<ArgumentOutOfRangeException>(() => store.LoadPositionCurrent("OAK_TWR", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.SavePositionCurrent("OAK_TWR", 0, Set(30)));
    }

    private ScopePrefSetStore NewStore() => new(_root, NullLogger.Instance);

    private static ScopePrefSet Set(double rangeNm) =>
        new()
        {
            Name = null,
            RangeNm = rangeNm,
            CenterLat = 37.5,
            CenterLon = -122.5,
            Db = new ScopePrefDb(true, false, true, true, true, true, 14),
            Kind = "stars",
            Lens = new ScopePrefLens(false, false, false, false),
            MapTools = new ScopePrefMapTools(false, false, null, null, null),
        };
}
