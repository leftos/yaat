using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Client.Views.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Routes;
using Yaat.Sim.Authoring.Stamping;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The Scenario Editor's browser view model over a real store in a temp folder: the ARTCCs the user can edit, the
/// Local and Server rows with their badges, the resync on open and on Refresh (the download seam stubbed, as it is the
/// network boundary), and the commands, with every prompt faked. The post action queues, so each test runs the UI
/// work when and in the order it chooses.
/// </summary>
public sealed class ScenarioBrowserViewModelTests : IDisposable
{
    private const string Zoa = "ZOA";
    private const string Zny = "ZNY";
    private const string Zse = "ZSE";
    private const int Seed = 7;

    // Every wait's backstop: it fires only on a hang, so it is minutes, far past any load delay (load-proof-tests).
    private static readonly TimeSpan HangGuard = TimeSpan.FromMinutes(5);

    private static readonly DateTimeOffset Now = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "yaat-scenario-browser-tests", Guid.NewGuid().ToString("N"));
    private readonly LocalScenarioStore _store;
    private readonly UserPreferences _preferences = new();
    private readonly string _savedArtccId;
    private readonly string? _savedLastArtcc;
    private readonly StubDownloads _downloads = new();
    private readonly FakePrompts _prompts = new();
    private readonly QueuedPost _ui = new();
    private readonly List<(string Json, string Name, string? OriginId)> _roomLoads = [];
    private readonly List<string?> _roomSidecars = [];
    private readonly List<ScenarioBrowserViewModel> _viewModels = [];
    private bool _canLoadInRoom;
    private bool _roomHasScenario;

    // When set, the room load a Test in Room runs waits for this task, so the test holds its flow open.
    private Func<Task>? _roomLoadHold;

    public ScenarioBrowserViewModelTests()
    {
        _store = new LocalScenarioStore(Path.Combine(_root, "store"), new FixedClock(Now), backupsKept: null, bundledArtccsFolder: null);
        _savedArtccId = _preferences.ArtccId;
        _savedLastArtcc = _preferences.ScenarioEditorLastArtcc;
    }

    public void Dispose()
    {
        foreach (ScenarioBrowserViewModel vm in _viewModels)
        {
            vm.Dispose();
        }

        _ui.Dispose();

        // The preferences file is shared by the test process: put back what these tests changed.
        if (_preferences.ArtccId != _savedArtccId)
        {
            _preferences.SetArtccId(_savedArtccId);
        }

        if (_preferences.ScenarioEditorLastArtcc != _savedLastArtcc)
        {
            _preferences.SetScenarioEditorLastArtcc(_savedLastArtcc);
        }

        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task NoArtcc_ListsNothing_SaysSo_CommandsDisabled()
    {
        ScenarioBrowserViewModel vm = NewViewModel();

        await _ui.Run(vm.InitializeAsync());

        Assert.Equal(ScenarioBrowserViewModel.OfflineNoArtccText, vm.StatusText);
        Assert.False(vm.HasArtcc);
        Assert.Empty(vm.LocalRows);
        Assert.Empty(vm.ServerRows);
        Assert.Empty(_downloads.Calls);
        Assert.True(vm.RefreshCommand.CanExecute(null));
        Assert.All(AllCommands(vm).Except([vm.RefreshCommand]), command => Assert.False(command.CanExecute(null)));
    }

    [Fact]
    public async Task AccessReadFails_StatusSaysWhy_NothingListed()
    {
        ScenarioBrowserViewModel vm = NewViewModel(new FailingArtccs("the server refused the request"));

        await _ui.Run(vm.InitializeAsync());

        Assert.Equal("ARTCC list unavailable: the server refused the request", vm.StatusText);
        Assert.Equal(vm.StatusText, vm.EmptyStateText);
        Assert.False(vm.HasArtcc);
        Assert.Empty(_downloads.Calls);
        Assert.True(vm.RefreshCommand.CanExecute(null));
        Assert.All(AllCommands(vm).Except([vm.RefreshCommand]), command => Assert.False(command.CanExecute(null)));
    }

    [Fact]
    public async Task EmptyState_ServerListsNone_SaysNoArtccsOnThisServer()
    {
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => Task.FromResult(Done([], ArtccListOrigin.Server, null))));

        await _ui.Run(vm.InitializeAsync());

        Assert.Equal(ScenarioBrowserViewModel.NoServerArtccsText, vm.EmptyStateText);
        Assert.Equal(vm.EmptyStateText, vm.StatusText);
        Assert.False(vm.HasArtcc);
        Assert.Empty(vm.Artccs);
    }

    [Fact]
    public async Task EmptyState_OfflineNoCacheNoSettings_SaysOffline()
    {
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => Task.FromResult(Done([], ArtccListOrigin.None, null))));

        await _ui.Run(vm.InitializeAsync());

        Assert.Equal(ScenarioBrowserViewModel.OfflineNoArtccText, vm.EmptyStateText);
        Assert.Equal(vm.EmptyStateText, vm.StatusText);
    }

    [Fact]
    public async Task EmptyState_ServerFailedAndNothingCached_SaysUnavailableWithTheReason()
    {
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => Task.FromResult(Done([], ArtccListOrigin.None, "boom"))));

        await _ui.Run(vm.InitializeAsync());

        Assert.Equal("ARTCC list unavailable: boom", vm.EmptyStateText);
        Assert.Equal(vm.EmptyStateText, vm.StatusText);
    }

    [Fact]
    public async Task EmptyState_ReadThrows_SaysUnavailableWithTheMessage_AndStatusLineShowsTheSameText()
    {
        ScenarioBrowserViewModel vm = NewViewModel(new FailingArtccs("the server refused the request"));

        await _ui.Run(vm.InitializeAsync());

        Assert.Equal("ARTCC list unavailable: the server refused the request", vm.EmptyStateText);
        Assert.Equal(vm.EmptyStateText, vm.StatusText);
    }

    [Fact]
    public async Task EmptyState_LegacySourceWithNoOrigin_SaysOffline()
    {
        ScenarioBrowserViewModel vm = NewViewModel(new FixedArtccs([]));

        await _ui.Run(vm.InitializeAsync());

        Assert.Equal(ScenarioBrowserViewModel.OfflineNoArtccText, vm.EmptyStateText);
    }

    [Fact]
    public async Task EmptyState_OfflineCachedEmptyList_SaysNoArtccsOnThisServer()
    {
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => Task.FromResult(Done([], ArtccListOrigin.Cache, null))));

        await _ui.Run(vm.InitializeAsync());

        Assert.Equal(ScenarioBrowserViewModel.NoServerArtccsText, vm.EmptyStateText);
        Assert.Equal(vm.EmptyStateText, vm.StatusText);
    }

    [Fact]
    public async Task Refresh_WithNoArtccShown_IsEnabled_AndReReadsTheList_AndShowsTheNewArtcc()
    {
        var reads = new Queue<EditableArtccs>();
        reads.Enqueue(Done([], ArtccListOrigin.None, null));
        reads.Enqueue(Done([Zoa], ArtccListOrigin.Server, null));
        var access = new OriginArtccs(_ => Task.FromResult(reads.Dequeue()));
        ScenarioBrowserViewModel vm = NewViewModel(access);
        await _ui.Run(vm.InitializeAsync());

        Assert.False(vm.HasArtcc);
        Assert.True(vm.RefreshCommand.CanExecute(null));

        await _ui.Run(vm.RefreshCommand.ExecuteAsync(null));

        Assert.True(vm.HasArtcc);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal([Zoa], vm.Artccs);
        Assert.Null(vm.EmptyStateText);
        Assert.Contains(Zoa, _downloads.Calls.Select(c => c.Artcc));
        Assert.Equal(2, access.Calls);
    }

    [Fact]
    public async Task Refresh_ShownArtccStillListed_KeepsItAndItsRows_AndResyncs()
    {
        Mirror(Zoa, "A1", "Alpha");
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<EditableArtccs>();
        reads.Enqueue(Done([Zoa], ArtccListOrigin.Server, null));
        reads.Enqueue(Done([Zoa, Zny], ArtccListOrigin.Server, null));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => Task.FromResult(reads.Dequeue())));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var run = new TaskCompletionSource<DownloadReport>();
        _downloads.Next = _ => run.Task;
        ScenarioBrowserRowViewModel row = Assert.Single(vm.LocalRows);

        Task refresh = vm.RefreshCommand.ExecuteAsync(null);
        await _ui.WaitForPending(1);
        _ui.Drain();
        await WaitUntil(() => _downloads.Calls.Length == 2);

        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal([Zoa, Zny], vm.Artccs);
        Assert.Same(row, Assert.Single(vm.LocalRows));
        Assert.True(vm.IsResyncRunning);
        Assert.Null(vm.EmptyStateText);

        run.SetResult(Online(Zoa));
        await _ui.Run(refresh);

        Assert.Equal(["Lima"], vm.LocalRows.Select(r => r.Name));
    }

    [Fact]
    public async Task ReloadArtccs_ShownArtccNoLongerListed_AsksTheGuard_AndKeepsItWhenDeclined()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<EditableArtccs>();
        reads.Enqueue(Done([Zoa], ArtccListOrigin.Server, null));
        reads.Enqueue(Done([Zny], ArtccListOrigin.Server, null));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => Task.FromResult(reads.Dequeue())));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        bool asked = false;
        vm.UnsavedCopy = () =>
            new UnsavedOpenCopy(
                Zoa,
                "L1",
                "Lima",
                () => Task.FromResult(false),
                () =>
                {
                    asked = true;
                    return false;
                }
            );

        await _ui.Run(vm.ReloadArtccsAsync());

        Assert.True(asked);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal([Zny, Zoa], vm.Artccs);
        Assert.Equal(["Lima"], vm.LocalRows.Select(r => r.Name));
        Assert.Null(vm.EmptyStateText);
    }

    [Fact]
    public async Task ReloadArtccs_TwoOverlappingReads_TheNewerWins()
    {
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var older = new TaskCompletionSource<EditableArtccs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var newer = new TaskCompletionSource<EditableArtccs>(TaskCreationOptions.RunContinuationsAsynchronously);
        reads.Enqueue(older.Task);
        reads.Enqueue(newer.Task);

        Task olderRead = vm.ReloadArtccsAsync();
        Task newerRead = vm.ReloadArtccsAsync();
        newer.SetResult(Done([Zoa, Zny], ArtccListOrigin.Server, null));
        await _ui.Run(newerRead);
        older.SetResult(Done([Zoa], ArtccListOrigin.Server, null));
        await _ui.Run(olderRead);

        Assert.Equal([Zoa, Zny], vm.Artccs);
        Assert.Equal(Zoa, vm.SelectedArtcc);
    }

    [Fact]
    public async Task Reload_ArtccPickedMidRead_StillAppliesTheList()
    {
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var midRead = new TaskCompletionSource<EditableArtccs>(TaskCreationOptions.RunContinuationsAsynchronously);
        reads.Enqueue(midRead.Task);

        Task reload = vm.ReloadArtccsAsync();
        vm.SelectedArtcc = Zny;
        await _ui.Run(vm.ArtccSwitch);
        await _ui.Run(vm.ResyncTask);
        midRead.SetResult(Done([Zoa, Zny], ArtccListOrigin.Server, null));
        await _ui.Run(reload);

        Assert.Equal([Zoa, Zny], vm.Artccs);
        Assert.Equal(Zny, vm.SelectedArtcc);
    }

    [Fact]
    public async Task Reload_WhileAGuardIsPending_AsksNoSecondQuestion()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var gate = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.UnexportedGate = gate.Task;

        vm.SelectedArtcc = Zny;
        Task pick = vm.ArtccSwitch;
        Assert.Equal(1, _prompts.UnexportedAsked);
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));

        await _ui.Run(vm.ReloadArtccsAsync());

        Assert.Equal([Zny], vm.Artccs);
        Assert.Equal(1, _prompts.UnexportedAsked);
        Assert.Equal(Zoa, vm.SelectedArtcc);

        gate.SetResult(UnexportedChangesChoice.Leave);
        await _ui.Run(pick);
        await _ui.Run(vm.ResyncTask);

        Assert.Equal(Zny, vm.SelectedArtcc);
    }

    [Fact]
    public async Task Reload_GuardAnsweredAfterANewerReadListsTheArtccAgain_KeepsIt()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var gate = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.UnexportedGate = gate.Task;
        var lost = new TaskCompletionSource<EditableArtccs>(TaskCreationOptions.RunContinuationsAsynchronously);
        reads.Enqueue(lost.Task);

        Task older = vm.ReloadArtccsAsync();
        lost.SetResult(Done([Zny], ArtccListOrigin.Server, null));
        await _ui.WaitForPending(1);
        _ui.RunAt(0);
        Assert.Equal(1, _prompts.UnexportedAsked);

        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        gate.SetResult(UnexportedChangesChoice.Leave);
        await _ui.Run(older);

        Assert.Equal([Zoa, Zny], vm.Artccs);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal(1, _prompts.UnexportedAsked);
    }

    [Fact]
    public async Task Reload_DeclineAnsweredAfterANewerReadListsIt_ALaterLossAsksAgain()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var gate = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.UnexportedGate = gate.Task;
        var lost = new TaskCompletionSource<EditableArtccs>(TaskCreationOptions.RunContinuationsAsynchronously);
        reads.Enqueue(lost.Task);

        Task older = vm.ReloadArtccsAsync();
        lost.SetResult(Done([Zny], ArtccListOrigin.Server, null));
        await _ui.WaitForPending(1);
        _ui.RunAt(0);
        Assert.Equal(1, _prompts.UnexportedAsked);

        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        gate.SetResult(UnexportedChangesChoice.Cancel);
        await _ui.Run(older);
        Assert.Equal([Zoa, Zny], vm.Artccs);
        Assert.Equal(1, _prompts.UnexportedAsked);

        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        Assert.Equal(2, _prompts.UnexportedAsked);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal([Zny, Zoa], vm.Artccs);
    }

    [Fact]
    public async Task Reload_FaultedLossGuard_IsNotRememberedAsADecline()
    {
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var save = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.SaveSettled = () => save.Task;
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));

        Task lost = vm.ReloadArtccsAsync();
        await _ui.WaitForPending(1);
        _ui.RunAt(0);
        save.SetException(new InvalidOperationException("the save failed"));
        await _ui.Run(lost);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal([Zny, Zoa], vm.Artccs);

        vm.SaveSettled = () => Task.CompletedTask;
        int asked = 0;
        vm.UnsavedCopy = () =>
            new UnsavedOpenCopy(
                Zoa,
                "L1",
                "Lima",
                () => Task.FromResult(false),
                () =>
                {
                    asked++;
                    return false;
                }
            );
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        Assert.Equal(1, asked);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal([Zny, Zoa], vm.Artccs);
    }

    [Fact]
    public async Task Reload_GuardAccepted_SwitchesToTheDefault()
    {
        _preferences.SetArtccId(Zoa);
        var reads = new Queue<EditableArtccs>();
        reads.Enqueue(Done([Zoa, Zny], ArtccListOrigin.Server, null));
        reads.Enqueue(Done([Zny], ArtccListOrigin.Server, null));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => Task.FromResult(reads.Dequeue())));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);

        await _ui.Run(vm.ReloadArtccsAsync());
        await _ui.Run(vm.ResyncTask);

        Assert.Equal(Zny, vm.SelectedArtcc);
        Assert.Equal([Zny], vm.Artccs);
        Assert.Equal([Zoa, Zny], _downloads.Calls.Select(c => c.Artcc));
    }

    [Fact]
    public async Task Reload_GuardAccepted_WithNoOtherArtcc_SwitchesToNone()
    {
        var reads = new Queue<EditableArtccs>();
        reads.Enqueue(Done([Zoa], ArtccListOrigin.Server, null));
        reads.Enqueue(Done([], ArtccListOrigin.Server, null));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => Task.FromResult(reads.Dequeue())));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);

        await _ui.Run(vm.ReloadArtccsAsync());

        Assert.False(vm.HasArtcc);
        Assert.Empty(vm.Artccs);
        Assert.Equal(ScenarioBrowserViewModel.NoServerArtccsText, vm.EmptyStateText);
        Assert.Equal(vm.EmptyStateText, vm.StatusText);
    }

    [Fact]
    public async Task Reload_GuardDeclined_KeepsTheArtccListedAndShown()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var run = new TaskCompletionSource<DownloadReport>();
        _downloads.Next = _ => run.Task;
        var reads = new Queue<EditableArtccs>();
        reads.Enqueue(Done([Zoa], ArtccListOrigin.Server, null));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => Task.FromResult(reads.Dequeue())));
        await _ui.Run(vm.InitializeAsync());
        await WaitUntil(() => _downloads.Calls.Length == 1);
        reads.Enqueue(Done([Zny], ArtccListOrigin.Server, null));
        bool declined = false;
        vm.UnsavedCopy = () =>
            new UnsavedOpenCopy(
                Zoa,
                "L1",
                "Lima",
                () => Task.FromResult(false),
                () =>
                {
                    declined = true;
                    return false;
                }
            );

        await _ui.Run(vm.ReloadArtccsAsync());

        Assert.True(declined);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal([Zny, Zoa], vm.Artccs);
        Assert.Equal(["Lima"], vm.LocalRows.Select(r => r.Name));
        Assert.True(vm.IsResyncRunning);
        Assert.False(_downloads.Calls[0].Ct.IsCancellationRequested);
        Assert.Null(vm.EmptyStateText);

        run.SetResult(Online(Zoa));
        await _ui.Run(vm.ResyncTask);

        Assert.Equal(["Lima"], vm.LocalRows.Select(r => r.Name));
    }

    [Fact]
    public async Task Reload_AfterDispose_DoesNothing_AndDoesNotFault()
    {
        ScenarioBrowserViewModel vm = NewViewModel(Zoa);

        vm.Dispose();
        await _ui.Run(vm.ReloadArtccsAsync());

        Assert.Empty(vm.Artccs);
        Assert.Equal("", vm.StatusText);
    }

    [Fact]
    public async Task GuardAnsweredAfterDispose_DoesNothing()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        ScenarioBrowserViewModel vm = NewViewModel(Zoa, Zny);
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var gate = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.UnexportedGate = gate.Task;

        vm.SelectedArtcc = Zny;
        Task pick = vm.ArtccSwitch;
        Assert.Equal(1, _prompts.UnexportedAsked);

        vm.Dispose();
        gate.SetResult(UnexportedChangesChoice.Leave);
        await _ui.Run(pick);

        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal([Zoa, Zny], vm.Artccs);
    }

    [Fact]
    public async Task Reload_GuardPending_SecondReadAlsoLacksTheArtcc_DeclineKeepsItListed()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var gate = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.UnexportedGate = gate.Task;
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));

        Task first = vm.ReloadArtccsAsync();
        await _ui.WaitForPending(1);
        _ui.RunAt(0);
        Assert.Equal(1, _prompts.UnexportedAsked);

        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        gate.SetResult(UnexportedChangesChoice.Cancel);
        await _ui.Run(first);

        Assert.Equal([Zny, Zoa], vm.Artccs);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal(1, _prompts.UnexportedAsked);
    }

    [Fact]
    public async Task Pick_PromptOpen_ReReadDropsThePick_LeaveDoesNotSwitchToIt()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var gate = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.UnexportedGate = gate.Task;

        vm.SelectedArtcc = Zny;
        Task pick = vm.ArtccSwitch;
        Assert.Equal(1, _prompts.UnexportedAsked);
        reads.Enqueue(Task.FromResult(Done([Zoa], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        gate.SetResult(UnexportedChangesChoice.Leave);
        await _ui.Run(pick);

        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal([Zoa], vm.Artccs);
        Assert.DoesNotContain(Zny, _downloads.Calls.Select(c => c.Artcc));
    }

    [Fact]
    public async Task Pick_PromptOpen_ReReadDropsTheShownArtcc_CancelKeepsItListedWithoutAsking()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var pickGate = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.UnexportedGate = pickGate.Task;

        vm.SelectedArtcc = Zny;
        Task pick = vm.ArtccSwitch;
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        pickGate.SetResult(UnexportedChangesChoice.Cancel);
        await _ui.Run(pick);

        Assert.Equal(1, _prompts.UnexportedAsked);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Contains(Zoa, vm.Artccs);
        Assert.Equal(["Lima"], vm.LocalRows.Select(r => r.Name));
    }

    [Fact]
    public async Task Pick_PromptOpen_ReReadDropsBothArtccs_LeaveSwitchesToTheDefaultWithoutAskingAgain()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var gate = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.UnexportedGate = gate.Task;

        vm.SelectedArtcc = Zny;
        Task pick = vm.ArtccSwitch;
        Assert.Equal(1, _prompts.UnexportedAsked);
        reads.Enqueue(Task.FromResult(Done([Zse], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        gate.SetResult(UnexportedChangesChoice.Leave);
        await _ui.Run(pick);
        await _ui.Run(vm.ResyncTask);

        Assert.Equal(1, _prompts.UnexportedAsked);
        Assert.Equal(Zse, vm.SelectedArtcc);
        Assert.Equal([Zse], vm.Artccs);
        Assert.Contains(Zse, _downloads.Calls.Select(c => c.Artcc));
    }

    [Fact]
    public async Task Refresh_ReadDropsTheShownArtccWhileAPickIsAsked_CancelStillResyncs()
    {
        _preferences.SetArtccId(Zoa);
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var pickGate = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.UnexportedGate = pickGate.Task;

        vm.SelectedArtcc = Zny;
        Task pick = vm.ArtccSwitch;
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.RefreshCommand.ExecuteAsync(null));

        pickGate.SetResult(UnexportedChangesChoice.Cancel);
        await _ui.Run(pick);
        await _ui.Run(vm.ResyncTask);

        Assert.Equal(1, _prompts.UnexportedAsked);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Contains(Zoa, vm.Artccs);
        Assert.Equal([Zoa, Zoa], _downloads.Calls.Select(c => c.Artcc));
        Assert.False(vm.IsResyncRunning);
    }

    [Fact]
    public async Task Refresh_ReadDropsTheShownArtccWhileAPickIsAsked_LeaveResyncsThePick()
    {
        _preferences.SetArtccId(Zoa);
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var zoaRun = new TaskCompletionSource<DownloadReport>();
        _downloads.Next = artcc => artcc == Zoa ? zoaRun.Task : Task.FromResult(Online(artcc));
        var pickGate = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.UnexportedGate = pickGate.Task;

        vm.SelectedArtcc = Zny;
        Task pick = vm.ArtccSwitch;
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        Task refresh = vm.RefreshCommand.ExecuteAsync(null);
        await _ui.Run(WaitUntil(() => vm.Artccs.SequenceEqual([Zny])));

        // Refresh's read started the shown ARTCC's resync; switch only once its download is in flight.
        Assert.True(vm.IsResyncRunning);
        await WaitUntil(() => _downloads.Calls.Count(c => c.Artcc == Zoa) == 2);
        pickGate.SetResult(UnexportedChangesChoice.Leave);
        await _ui.Run(pick);
        await _ui.Run(vm.ResyncTask);

        Assert.True(_downloads.Calls.Last(c => c.Artcc == Zoa).Ct.IsCancellationRequested);
        zoaRun.SetResult(Online(Zoa) with { Downloaded = ["ZOA2"] });
        await _ui.Run(refresh);

        Assert.Equal(1, _prompts.UnexportedAsked);
        Assert.Equal(Zny, vm.SelectedArtcc);
        Assert.Equal([Zoa, Zoa, Zny], _downloads.Calls.Select(c => c.Artcc));
        Assert.Empty(vm.LocalRows);
        Assert.Equal("0 downloaded, 0 updated, 0 failed", vm.StatusText);
        Assert.False(vm.IsResyncRunning);
    }

    [Fact]
    public async Task ForcedSwitchToTheDefault_LeavesTheLastArtccUnchanged()
    {
        _preferences.SetArtccId(Zoa);
        _preferences.SetScenarioEditorLastArtcc(Zoa);
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var gate = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.UnexportedGate = gate.Task;

        vm.SelectedArtcc = Zny;
        Task pick = vm.ArtccSwitch;
        reads.Enqueue(Task.FromResult(Done([Zse], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        gate.SetResult(UnexportedChangesChoice.Leave);
        await _ui.Run(pick);
        await _ui.Run(vm.ResyncTask);

        Assert.Equal(Zse, vm.SelectedArtcc);
        Assert.Equal(Zoa, _preferences.ScenarioEditorLastArtcc);
    }

    [Fact]
    public async Task Refresh_ReadApplies_ThenAReconnectReadStartsNoDownload()
    {
        var reads = new Queue<EditableArtccs>();
        reads.Enqueue(Done([Zoa], ArtccListOrigin.Server, null));
        reads.Enqueue(Done([Zoa], ArtccListOrigin.Server, null));
        reads.Enqueue(Done([Zoa], ArtccListOrigin.Server, null));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => Task.FromResult(reads.Dequeue())));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);

        await _ui.Run(vm.RefreshCommand.ExecuteAsync(null));
        await _ui.Run(vm.ReloadArtccsAsync());
        await _ui.Run(vm.ResyncTask);

        Assert.Equal([Zoa, Zoa], _downloads.Calls.Select(c => c.Artcc));
    }

    [Fact]
    public async Task Refresh_OvertakenByAConnectRead_StillResyncs()
    {
        var refreshRead = new TaskCompletionSource<EditableArtccs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        reads.Enqueue(refreshRead.Task);
        reads.Enqueue(Task.FromResult(Done([Zoa], ArtccListOrigin.Server, null)));

        Task refresh = vm.RefreshCommand.ExecuteAsync(null);
        Task connected = vm.ReloadArtccsAsync();
        await _ui.Run(connected);
        refreshRead.SetResult(Done([Zoa], ArtccListOrigin.Server, null));
        await _ui.Run(refresh);
        await _ui.Run(vm.ResyncTask);

        Assert.Equal([Zoa, Zoa], _downloads.Calls.Select(c => c.Artcc));
    }

    [Fact]
    public async Task Refresh_ArtccPickedDuringItsRead_DownloadsThePickOnce()
    {
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var midRead = new TaskCompletionSource<EditableArtccs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var znyRun = new TaskCompletionSource<DownloadReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        reads.Enqueue(midRead.Task);
        _downloads.Next = _ => znyRun.Task;

        Task refresh = vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedArtcc = Zny;
        await _ui.Run(vm.ArtccSwitch);
        await WaitUntil(() => _downloads.Calls.Any(c => c.Artcc == Zny));
        midRead.SetResult(Done([Zoa, Zny], ArtccListOrigin.Server, null));
        await _ui.WaitForPending(1);
        _ui.RunAt(0);

        Assert.False(refresh.IsCompleted);
        znyRun.SetResult(Online(Zny));
        await _ui.Run(refresh);
        await _ui.Run(vm.ResyncTask);

        Assert.Equal([Zoa, Zny], _downloads.Calls.Select(c => c.Artcc));
        Assert.Equal(Zny, vm.SelectedArtcc);
        Assert.False(vm.IsResyncRunning);
    }

    [Fact]
    public async Task Refresh_ReadAppliesBeforeThePicksResyncStarts_DownloadsThePickOnce()
    {
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var midRead = new TaskCompletionSource<EditableArtccs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var znyRun = new TaskCompletionSource<DownloadReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        reads.Enqueue(midRead.Task);
        _downloads.Next = _ => znyRun.Task;

        Task refresh = vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedArtcc = Zny;
        Task pick = vm.ArtccSwitch;
        await _ui.WaitForPending(1);
        midRead.SetResult(Done([Zoa, Zny], ArtccListOrigin.Server, null));
        await _ui.WaitForPending(2);
        _ui.RunAt(0);
        _ui.RunAt(0);
        await _ui.WaitForPending(1);
        _ui.RunAt(0);

        znyRun.SetResult(Online(Zny));
        await _ui.Run(pick);
        await _ui.Run(refresh);
        await _ui.Run(vm.ResyncTask);

        Assert.Equal([Zoa, Zny], _downloads.Calls.Select(c => c.Artcc));
        Assert.Equal(Zny, vm.SelectedArtcc);
        Assert.False(vm.IsResyncRunning);
    }

    [Fact]
    public async Task Refresh_DuringTheFirstLoad_DownloadsTheArtccOnce()
    {
        var firstRead = new TaskCompletionSource<EditableArtccs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = new Queue<Task<EditableArtccs>>();
        var run = new TaskCompletionSource<DownloadReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        reads.Enqueue(firstRead.Task);
        reads.Enqueue(Task.FromResult(Done([Zoa], ArtccListOrigin.Server, null)));
        _downloads.Next = _ => run.Task;
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));

        Task initialize = vm.InitializeAsync();
        firstRead.SetResult(Done([Zoa], ArtccListOrigin.Server, null));
        await _ui.WaitForPending(1);
        _ui.RunAt(0);
        Task refresh = vm.RefreshCommand.ExecuteAsync(null);
        await _ui.WaitForPending(1);
        _ui.Drain();
        await _ui.Run(vm.ArtccSwitch);

        run.SetResult(Online(Zoa));
        await _ui.Run(refresh);
        await _ui.Run(initialize);
        await _ui.Run(vm.ResyncTask);

        Assert.Equal([Zoa], _downloads.Calls.Select(c => c.Artcc));
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.False(vm.IsResyncRunning);
    }

    [Fact]
    public async Task Refresh_JoiningARunningResync_ShowsItsOutcomeOnce()
    {
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var midRead = new TaskCompletionSource<EditableArtccs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = new TaskCompletionSource<DownloadReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        reads.Enqueue(midRead.Task);
        _downloads.Next = _ => run.Task;

        Task refresh = vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedArtcc = Zny;
        await _ui.Run(vm.ArtccSwitch);
        await WaitUntil(() => _downloads.Calls.Any(c => c.Artcc == Zny));
        midRead.SetResult(Done([Zoa, Zny], ArtccListOrigin.Server, null));
        await _ui.WaitForPending(1);
        _ui.RunAt(0);
        Assert.False(refresh.IsCompleted);

        run.SetResult(DownloadReport.ListFailed(Zny, "the server is down"));
        await _ui.Run(refresh);
        await _ui.Run(vm.ResyncTask);

        Assert.Equal([Zoa, Zny], _downloads.Calls.Select(c => c.Artcc));
        Assert.StartsWith("Offline:", vm.StatusText);
        Assert.Single(vm.Notices, n => n.Contains("Download failed", StringComparison.Ordinal));
        Assert.False(vm.IsResyncRunning);
    }

    [Fact]
    public async Task Reload_DeclinedLoss_ALaterReadStillLacksIt_AsksNothing()
    {
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        int asked = 0;
        vm.UnsavedCopy = () =>
            new UnsavedOpenCopy(
                Zoa,
                "L1",
                "Lima",
                () => Task.FromResult(false),
                () =>
                {
                    asked++;
                    return false;
                }
            );

        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        Assert.Equal(1, asked);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal([Zny, Zoa], vm.Artccs);
        Assert.Null(vm.EmptyStateText);
    }

    [Fact]
    public async Task Refresh_DeclinedLoss_StillLacksIt_AsksNothingAndResyncs()
    {
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        int asked = 0;
        vm.UnsavedCopy = () =>
            new UnsavedOpenCopy(
                Zoa,
                "L1",
                "Lima",
                () => Task.FromResult(false),
                () =>
                {
                    asked++;
                    return false;
                }
            );

        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.RefreshCommand.ExecuteAsync(null));
        await _ui.Run(vm.ResyncTask);

        Assert.Equal(1, asked);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal([Zny, Zoa], vm.Artccs);
        Assert.Equal([Zoa, Zoa], _downloads.Calls.Select(c => c.Artcc));
        Assert.False(vm.IsResyncRunning);
    }

    [Fact]
    public async Task Reload_DeclinedLoss_ListedAgainThenLost_AsksAgain()
    {
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        int asked = 0;
        vm.UnsavedCopy = () =>
            new UnsavedOpenCopy(
                Zoa,
                "L1",
                "Lima",
                () => Task.FromResult(false),
                () =>
                {
                    asked++;
                    return false;
                }
            );

        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());
        Assert.Equal(1, asked);
        Assert.Equal([Zny, Zoa], vm.Artccs);

        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());
        Assert.Equal(1, asked);
        Assert.Equal([Zoa, Zny], vm.Artccs);

        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        Assert.Equal(2, asked);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal([Zny, Zoa], vm.Artccs);
    }

    [Fact]
    public async Task Pick_AfterADeclinedLoss_SwitchesAndTheDeclinedArtccLeavesTheList()
    {
        _preferences.SetArtccId(Zoa);
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        int asked = 0;
        vm.UnsavedCopy = () =>
            new UnsavedOpenCopy(
                Zoa,
                "L1",
                "Lima",
                () => Task.FromResult(false),
                () =>
                {
                    asked++;
                    return false;
                }
            );

        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());
        Assert.Equal(1, asked);
        Assert.Equal([Zny, Zoa], vm.Artccs);

        vm.UnsavedCopy = () => null;
        vm.SelectedArtcc = Zny;
        await _ui.Run(vm.ArtccSwitch);
        await _ui.Run(vm.ResyncTask);
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        Assert.Equal(Zny, vm.SelectedArtcc);
        Assert.Equal([Zny], vm.Artccs);
        Assert.Equal(1, asked);
        Assert.Equal([Zoa, Zny], _downloads.Calls.Select(c => c.Artcc));
    }

    [Fact]
    public async Task Pick_BackToADeclinedArtccBeforeARead_ALaterLossAsks()
    {
        _preferences.SetArtccId(Zoa);
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        int asked = 0;
        vm.UnsavedCopy = () =>
            new UnsavedOpenCopy(
                Zoa,
                "L1",
                "Lima",
                () => Task.FromResult(false),
                () =>
                {
                    asked++;
                    return false;
                }
            );

        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());
        Assert.Equal(1, asked);
        Assert.Equal([Zny, Zoa], vm.Artccs);

        vm.UnsavedCopy = () => null;
        vm.SelectedArtcc = Zny;
        await _ui.Run(vm.ArtccSwitch);
        await _ui.Run(vm.ResyncTask);
        vm.SelectedArtcc = Zoa;
        await _ui.Run(vm.ArtccSwitch);
        await _ui.Run(vm.ResyncTask);
        Assert.Equal(Zoa, vm.SelectedArtcc);

        vm.UnsavedCopy = () =>
            new UnsavedOpenCopy(
                Zoa,
                "L1",
                "Lima",
                () => Task.FromResult(false),
                () =>
                {
                    asked++;
                    return false;
                }
            );
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        Assert.Equal(2, asked);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal([Zny, Zoa], vm.Artccs);
    }

    [Fact]
    public async Task Pick_CancelledAfterAReadDroppedTheShown_ALaterReadAsksNothing()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var gate = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.UnexportedGate = gate.Task;

        vm.SelectedArtcc = Zny;
        Task pick = vm.ArtccSwitch;
        Assert.Equal(1, _prompts.UnexportedAsked);
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());
        Assert.Equal(1, _prompts.UnexportedAsked);

        gate.SetResult(UnexportedChangesChoice.Cancel);
        await _ui.Run(pick);
        Assert.Equal([Zny, Zoa], vm.Artccs);

        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        Assert.Equal(1, _prompts.UnexportedAsked);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal([Zny, Zoa], vm.Artccs);
    }

    [Fact]
    public async Task Reload_DeclinedLoss_EmptyList_KeepsItWithoutAsking()
    {
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        int asked = 0;
        vm.UnsavedCopy = () =>
            new UnsavedOpenCopy(
                Zoa,
                "L1",
                "Lima",
                () => Task.FromResult(false),
                () =>
                {
                    asked++;
                    return false;
                }
            );

        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());
        reads.Enqueue(Task.FromResult(Done([], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        Assert.Equal(1, asked);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal([Zoa], vm.Artccs);
        Assert.Null(vm.EmptyStateText);
    }

    [Fact]
    public async Task OneArtcc_ShowsALabel_NoSelector()
    {
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        Assert.True(vm.HasArtcc);
        Assert.True(vm.IsArtccLabelVisible);
        Assert.False(vm.IsArtccSelectorVisible);
        Assert.Equal(Zoa, vm.ArtccLabelText);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal([Zoa], _downloads.Calls.Select(c => c.Artcc));
    }

    [Fact]
    public async Task TwoArtccs_SelectorDefaultsToTheSettingsArtcc_PickIsRememberedNotWrittenToSettings()
    {
        _preferences.SetArtccId(Zoa);
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zny, Zoa);

        Assert.True(vm.IsArtccSelectorVisible);
        Assert.False(vm.IsArtccLabelVisible);
        Assert.Equal([Zny, Zoa], vm.Artccs);
        Assert.Equal(Zoa, vm.SelectedArtcc);

        vm.SelectedArtcc = Zny;
        await _ui.Run(vm.ArtccSwitch);
        await _ui.Run(vm.ResyncTask);

        Assert.Equal(Zny, vm.SelectedArtcc);
        Assert.Equal(Zny, _preferences.ScenarioEditorLastArtcc);
        Assert.Equal(Zoa, _preferences.ArtccId);
        Assert.Equal([Zoa, Zny], _downloads.Calls.Select(c => c.Artcc));
    }

    [Fact]
    public async Task TwoArtccs_SettingsArtccNotListed_DefaultsToTheRememberedPick()
    {
        _preferences.SetArtccId("ZLA");
        _preferences.SetScenarioEditorLastArtcc(Zny);

        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa, Zny);

        Assert.Equal(Zny, vm.SelectedArtcc);
        Assert.Equal([Zny], _downloads.Calls.Select(c => c.Artcc));
    }

    [Fact]
    public async Task SwitchArtccMidResync_CancelsTheOldRun_StaleCompletionIgnored()
    {
        Mirror(Zoa, "ZOA1", "Oakland One");
        Mirror(Zny, "ZNY1", "New York One");
        var zoaRun = new TaskCompletionSource<DownloadReport>();
        _downloads.Next = artcc => artcc == Zoa ? zoaRun.Task : Task.FromResult(Online(artcc));
        _preferences.SetArtccId(Zoa);
        ScenarioBrowserViewModel vm = NewViewModel(Zoa, Zny);
        await _ui.Run(vm.InitializeAsync());
        Task staleRun = vm.ResyncTask;
        Assert.Equal(["ZOA1"], vm.ServerRows.Select(r => r.Id));

        // The download starts on a pool thread: switch only once the ZOA call is in flight, or the switch's cancel
        // stops it before it is made.
        Task zoaStarted = _downloads.Started(Zoa);
        await WaitUntil(() => zoaStarted.IsCompleted);
        vm.SelectedArtcc = Zny;
        await _ui.Run(vm.ArtccSwitch);
        await _ui.Run(vm.ResyncTask);

        Assert.True(_downloads.Calls.Single(c => c.Artcc == Zoa).Ct.IsCancellationRequested);
        zoaRun.SetResult(Online(Zoa) with { Downloaded = ["ZOA2"], Failed = [new DownloadFailure("ZOA3", "Stale", "timeout")] });
        await _ui.Run(staleRun);

        Assert.Equal(["ZNY1"], vm.ServerRows.Select(r => r.Id));
        Assert.Equal("0 downloaded, 0 updated, 0 failed", vm.StatusText);
        Assert.DoesNotContain(vm.Notices, n => n.Contains("Stale", StringComparison.Ordinal));
        Assert.False(vm.IsResyncRunning);
    }

    [Fact]
    public async Task Offline_WithMirrors_ListsThemAtOnce_StatusSaysOffline()
    {
        Mirror(Zoa, "A1", "Alpha");
        Mirror(Zoa, "B1", "Bravo");
        var run = new TaskCompletionSource<DownloadReport>();
        _downloads.Next = _ => run.Task;
        ScenarioBrowserViewModel vm = NewViewModel(Zoa);

        await _ui.Run(vm.InitializeAsync());

        Assert.True(vm.IsResyncRunning);
        Assert.Equal(["Alpha", "Bravo"], vm.ServerRows.Select(r => r.Name));

        run.SetException(new HttpRequestException("no route to host"));
        await _ui.Run(vm.ResyncTask);

        Assert.False(vm.IsResyncRunning);
        Assert.Equal("Offline: 2 downloaded scenarios", vm.StatusText);
        Assert.Contains("Download failed: no route to host", vm.Notices);
        Assert.Equal(2, vm.ServerRows.Count);
        Assert.True(vm.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public async Task Offline_WithNothingDownloaded_ShowsEmptyStates_NewAndImportStillWork()
    {
        _downloads.Next = artcc => Task.FromResult(DownloadReport.ListFailed(artcc, "HTTP 503"));
        string file = WriteFile("imported.json", Scenario("IMP1", "Imported", Zoa));
        _prompts.ImportFiles = [file];

        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        Assert.Equal($"Offline: no downloaded scenarios for {Zoa}", vm.StatusText);
        Assert.Contains("Download failed: HTTP 503", vm.Notices);
        Assert.Empty(vm.ServerRows);
        Assert.Empty(vm.LocalRows);

        await _ui.Run(vm.NewCommand.ExecuteAsync(null));
        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));

        Assert.Equal(2, vm.LocalRows.Count);
        Assert.Contains(vm.LocalRows, r => (r.Id == "IMP1") && (r.Name == "Imported"));
        Assert.Contains(vm.LocalRows, r => r.Name == ScenarioBrowserViewModel.NewScenarioName);
        Assert.All(vm.LocalRows, r => Assert.Contains(ScenarioBadge.LocalOnly, r.Badges));
    }

    [Fact]
    public async Task CorruptEntries_AreListedWithTheirReason_NotOpenable_WorkingCopyDeletable()
    {
        Mirror(Zoa, "M1", "Mike");
        File.WriteAllText(_store.GetMirrorPath(Zoa, "M1"), "{ broken");
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        File.WriteAllText(_store.GetWorkingCopyPath(Zoa, "L1"), "[1, 2]");
        _prompts.ConfirmDelete = true;
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        ScenarioBrowserRowViewModel server = Assert.Single(vm.ServerRows);
        ScenarioBrowserRowViewModel local = Assert.Single(vm.LocalRows);
        Assert.Contains(ScenarioBadge.Corrupt, server.Badges);
        Assert.Contains(ScenarioBadge.Corrupt, local.Badges);
        Assert.False(string.IsNullOrEmpty(server.Problem));
        Assert.False(string.IsNullOrEmpty(local.Problem));
        Assert.Contains(vm.Notices, n => n.StartsWith("server/M1.json: ", StringComparison.Ordinal));
        Assert.Contains(vm.Notices, n => n.StartsWith("local/L1.json: ", StringComparison.Ordinal));

        Select(vm, server);
        Assert.False(vm.OpenCommand.CanExecute(null));
        Assert.False(vm.StartWorkingCopyCommand.CanExecute(null));
        Assert.False(vm.DeleteCommand.CanExecute(null));

        Select(vm, local);
        Assert.False(vm.OpenCommand.CanExecute(null));
        Assert.False(vm.DuplicateCommand.CanExecute(null));
        Assert.True(vm.DeleteCommand.CanExecute(null));

        await _ui.Run(vm.DeleteCommand.ExecuteAsync(null));

        Assert.Empty(vm.LocalRows);
        Assert.False(File.Exists(_store.GetWorkingCopyPath(Zoa, "L1")));
        Assert.True(File.Exists(_store.GetMirrorPath(Zoa, "M1")));
    }

    [Fact]
    public async Task ServerChangedCopy_HasTheBadge_AndIsUntouched()
    {
        Mirror(Zoa, "S1", "Sierra");
        _store.CreateWorkingCopy(Zoa, "S1");
        _store.ApplyServerBody(Zoa, "S1", ScenarioWith("S1", "Sierra", Zoa, "\"description\": \"changed on the server\""));
        string before = _store.ReadWorkingCopyText(Zoa, "S1");
        _downloads.Next = artcc =>
        {
            _store.ApplyServerBody(artcc, "S1", ScenarioWith("S1", "Sierra", artcc, "\"description\": \"changed again\""));
            return Task.FromResult(Online(artcc) with { ServerChanged = ["S1"] });
        };

        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        ScenarioBrowserRowViewModel local = Assert.Single(vm.LocalRows);
        Assert.Equal(ScenarioRowKind.WorkingCopy, local.Kind);
        Assert.Equal("S1", local.OriginId);
        Assert.NotNull(local.BaseVersion);
        Assert.Contains(ScenarioBadge.ServerChanged, local.Badges);
        Assert.DoesNotContain(ScenarioBadge.Modified, local.Badges);
        Assert.DoesNotContain(ScenarioBadge.LocalOnly, local.Badges);
        Assert.True(Assert.Single(vm.ServerRows).HasWorkingCopy);
        Assert.Equal("0 downloaded, 1 updated, 0 failed", vm.StatusText);
        Assert.Equal(before, _store.ReadWorkingCopyText(Zoa, "S1"));
    }

    [Fact]
    public async Task Badges_ModifiedAndGoneFromServer()
    {
        Mirror(Zoa, "S1", "Sierra");
        Mirror(Zoa, "G1", "Golf");
        _store.CreateWorkingCopy(Zoa, "S1");
        _store.CreateWorkingCopy(Zoa, "G1");
        _store.SaveWorkingCopy(Zoa, "S1", Scenario("S1", "Sierra edited", Zoa));
        _store.MarkGoneFromServer(Zoa, ["S1"]);

        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        ScenarioBrowserRowViewModel edited = Assert.Single(vm.LocalRows, r => r.Id == "S1");
        ScenarioBrowserRowViewModel goneCopy = Assert.Single(vm.LocalRows, r => r.Id == "G1");
        Assert.Equal([ScenarioBadge.Modified, ScenarioBadge.Unexported], edited.Badges);
        Assert.Equal([ScenarioBadge.GoneFromServer], goneCopy.Badges);
        Assert.Equal([ScenarioBadge.GoneFromServer], Assert.Single(vm.ServerRows, r => r.Id == "G1").Badges);
        Assert.Empty(Assert.Single(vm.ServerRows, r => r.Id == "S1").Badges);
    }

    [Fact]
    public async Task Online_Refresh_RebuildsRows_KeepsTheSelection_StatusSummarizesTheReport()
    {
        Mirror(Zoa, "A1", "Alpha");
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.ServerRows));
        _downloads.Next = artcc =>
        {
            Mirror(artcc, "B1", "Bravo");
            return Task.FromResult(Online(artcc) with { Downloaded = ["B1"], Failed = [new DownloadFailure("C1", "Charlie", "HTTP 500")] });
        };

        await _ui.Run(vm.RefreshCommand.ExecuteAsync(null));

        Assert.Equal(["Alpha", "Bravo"], vm.ServerRows.Select(r => r.Name));
        Assert.Equal(ScenarioBrowserTab.Server, vm.SelectedTab);
        Assert.Equal("A1", vm.SelectedServerRow?.Id);
        Assert.Same(vm.ServerRows[0], vm.SelectedServerRow);
        Assert.Equal("1 downloaded, 0 updated, 1 failed", vm.StatusText);
        Assert.Contains("Charlie: HTTP 500", vm.Notices);
        Assert.Equal(vm.Notices.Count, vm.NoticeCount);
        Assert.Equal(2, _downloads.Calls.Length);
    }

    [Fact]
    public async Task NoticeFlagAndHeader_FollowTheNoticeCount()
    {
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        Assert.False(vm.HasNotices);
        Assert.Equal("0 problems", vm.NoticesHeaderText);

        _downloads.Next = artcc => Task.FromResult(Online(artcc) with { Failed = [Failure("C1", "Charlie")] });
        await _ui.Run(vm.RefreshCommand.ExecuteAsync(null));

        Assert.True(vm.HasNotices);
        Assert.Equal("1 problem", vm.NoticesHeaderText);

        _downloads.Next = artcc =>
            Task.FromResult(Online(artcc) with { Failed = [Failure("C1", "Charlie"), Failure("D1", "Delta"), Failure("E1", "Echo")] });
        await _ui.Run(vm.RefreshCommand.ExecuteAsync(null));

        Assert.True(vm.HasNotices);
        Assert.Equal("3 problems", vm.NoticesHeaderText);
    }

    [Fact]
    public async Task OfflineFlag_IsSetWithTheOfflineStatus_AndClearedByTheNextStatus()
    {
        var run = new TaskCompletionSource<DownloadReport>();
        _downloads.Next = _ => run.Task;
        ScenarioBrowserViewModel vm = NewViewModel(Zoa);
        await _ui.Run(vm.InitializeAsync());

        Assert.True(vm.IsResyncRunning);
        Assert.True(vm.IsProgressIndeterminate);
        Assert.False(vm.IsStatusOffline);

        run.SetResult(DownloadReport.ListFailed(Zoa, "HTTP 503"));
        await _ui.Run(vm.ResyncTask);

        Assert.True(vm.IsStatusOffline);

        _downloads.Next = artcc => Task.FromResult(Online(artcc));
        await _ui.Run(vm.RefreshCommand.ExecuteAsync(null));

        Assert.False(vm.IsStatusOffline);
        Assert.Equal("0 downloaded, 0 updated, 0 failed", vm.StatusText);
    }

    [Fact]
    public async Task NothingVisibleChanges_UntilThePostRuns()
    {
        Mirror(Zoa, "A1", "Alpha");
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        _downloads.Next = artcc =>
        {
            Mirror(artcc, "B1", "Bravo");
            return Task.FromResult(Online(artcc) with { Downloaded = ["B1"] });
        };

        // The re-read applies first; the resync it starts is the post after that.
        Task refresh = vm.RefreshCommand.ExecuteAsync(null);
        await _ui.WaitForPending(1);

        Assert.Equal(["A1"], vm.ServerRows.Select(r => r.Id));
        Assert.False(vm.IsResyncRunning);

        _ui.RunAt(0);

        Assert.Equal(["A1"], vm.ServerRows.Select(r => r.Id));
        Assert.Equal("Downloading…", vm.StatusText);
        Assert.True(vm.IsResyncRunning);

        await _ui.Run(refresh);

        Assert.Equal(["A1", "B1"], vm.ServerRows.Select(r => r.Id));
        Assert.Equal("1 downloaded, 0 updated, 0 failed", vm.StatusText);
    }

    [Fact]
    public async Task StaleResyncCompletion_DoesNotOverwriteNewerRows()
    {
        Mirror(Zoa, "A1", "Alpha");
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        _downloads.Next = artcc =>
        {
            Mirror(artcc, "B1", "Bravo");
            return Task.FromResult(Online(artcc) with { Downloaded = ["B1"] });
        };

        // The resync's load reads the rows first; a New command's load reads them after it, and its rows apply first.
        Task refresh = vm.RefreshCommand.ExecuteAsync(null);
        await _ui.WaitForPending(1);
        Task create = vm.NewCommand.ExecuteAsync(null);
        await _ui.WaitForPending(2);
        _ui.RunAt(1);
        _ui.RunAt(0);
        await _ui.Run(Task.WhenAll(refresh, create));

        ScenarioBrowserRowViewModel created = Assert.Single(vm.LocalRows);
        Assert.Equal(ScenarioBrowserViewModel.NewScenarioName, created.Name);
        Assert.Same(created, vm.SelectedLocalRow);
        Assert.Equal(["A1", "B1"], vm.ServerRows.Select(r => r.Id));
        Assert.Equal("1 downloaded, 0 updated, 0 failed", vm.StatusText);
    }

    [Fact]
    public async Task CommandReloadForTheOldArtcc_AfterASwitch_IsDropped()
    {
        Mirror(Zoa, "A1", "Alpha");
        Mirror(Zny, "N1", "November");
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        _preferences.SetArtccId(Zoa);
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa, Zny);
        Select(vm, Assert.Single(vm.LocalRows));
        var confirm = new TaskCompletionSource<bool>();
        _prompts.ConfirmGate = confirm.Task;

        Task delete = vm.DeleteCommand.ExecuteAsync(null);
        _ui.Drain();
        vm.SelectedArtcc = Zny;
        await _ui.Run(vm.ArtccSwitch);
        await _ui.Run(vm.ResyncTask);
        confirm.SetResult(true);
        await _ui.Run(delete);

        Assert.False(File.Exists(_store.GetWorkingCopyPath(Zoa, "L1")));
        Assert.Equal(Zny, vm.SelectedArtcc);
        Assert.Equal(["N1"], vm.ServerRows.Select(r => r.Id));
        Assert.Empty(vm.LocalRows);
    }

    [Fact]
    public async Task Progress_IsShownWhileDownloading()
    {
        var run = new TaskCompletionSource<DownloadReport>();
        var reporter = new TaskCompletionSource<IProgress<DownloadProgress>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _downloads.Next = _ => run.Task;
        _downloads.Report = progress => reporter.TrySetResult(progress);
        ScenarioBrowserViewModel vm = NewViewModel(Zoa);
        await _ui.Run(vm.InitializeAsync());
        IProgress<DownloadProgress> progress = await reporter.Task.WaitAsync(HangGuard, TestContext.Current.CancellationToken);
        // Reported off the queue: nothing shows until the post runs.
        progress.Report(new DownloadProgress(1, 3, "A1"));
        Assert.Equal(1, _ui.Count);
        Assert.Equal("Downloading…", vm.StatusText);
        _ui.Drain();

        Assert.Equal("Downloading 1/3…", vm.StatusText);
        Assert.Equal(1, vm.ProgressDone);
        Assert.Equal(3, vm.ProgressTotal);

        run.SetResult(Online(Zoa));
        await _ui.Run(vm.ResyncTask);

        Assert.Equal("0 downloaded, 0 updated, 0 failed", vm.StatusText);
    }

    [Fact]
    public async Task Dispose_CancelsTheRunningResync_LaterCompletionChangesNothing()
    {
        Mirror(Zoa, "A1", "Alpha");
        var run = new TaskCompletionSource<DownloadReport>();
        _downloads.Next = _ => run.Task;
        ScenarioBrowserViewModel vm = NewViewModel(Zoa);
        await _ui.Run(vm.InitializeAsync());
        Task resync = vm.ResyncTask;
        await WaitUntil(() => _downloads.Calls.Length == 1);

        vm.Dispose();
        Mirror(Zoa, "B1", "Bravo");
        run.SetResult(Online(Zoa) with { Downloaded = ["B1"] });
        await _ui.Run(resync);

        Assert.True(_downloads.Calls[0].Ct.IsCancellationRequested);
        Assert.Equal(["A1"], vm.ServerRows.Select(r => r.Id));
        Assert.Equal("Downloading…", vm.StatusText);
        Assert.True(vm.IsResyncRunning);
    }

    [Fact]
    public async Task Dispose_DuringStartUp_EndsQuietly()
    {
        ScenarioBrowserViewModel vm = NewViewModel(new BlockedArtccs());

        Task start = vm.InitializeAsync();
        vm.Dispose();
        await _ui.Run(start);

        Assert.False(vm.HasArtcc);
        Assert.Empty(vm.Artccs);
        Assert.Equal("", vm.StatusText);
        Assert.Empty(_downloads.Calls);
    }

    [Fact]
    public async Task Duplicate_MakesALocalOnlyCopyWithAFreshId()
    {
        Mirror(Zoa, "S1", "Sierra");
        _store.CreateWorkingCopy(Zoa, "S1");
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.LocalRows));
        string expectedId = ScenarioIdGenerator.Create(Now, new Random(Seed));

        await _ui.Run(vm.DuplicateCommand.ExecuteAsync(null));

        Assert.Equal(2, vm.LocalRows.Count);
        ScenarioBrowserRowViewModel copy = Assert.Single(vm.LocalRows, r => r.Id != "S1");
        Assert.Equal(expectedId, copy.Id);
        Assert.Equal("Sierra (copy)", copy.Name);
        Assert.Null(copy.OriginId);
        Assert.Contains(ScenarioBadge.LocalOnly, copy.Badges);
        Assert.DoesNotContain(ScenarioBadge.ServerChanged, copy.Badges);
        Assert.Same(copy, vm.SelectedLocalRow);
        Assert.Contains($"\"id\": \"{expectedId}\"", _store.ReadWorkingCopyText(Zoa, expectedId), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeleteQuestion_NamesTheServerLinkOnlyForACopyThatHasOne()
    {
        Mirror(Zoa, "S1", "Sierra");
        _store.CreateWorkingCopy(Zoa, "S1");
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.LocalRows));

        await _ui.Run(vm.DuplicateCommand.ExecuteAsync(null));

        const string Kept = "Its text is kept as a backup unless backups are off in Settings";
        ScenarioBrowserRowViewModel copy = Assert.Single(vm.LocalRows, r => r.Id != "S1");
        ScenarioBrowserRowViewModel linked = Assert.Single(vm.LocalRows, r => r.Id == "S1");
        Assert.Equal($"Delete the working copy \"Sierra (copy)\"? {Kept}.", ScenarioBrowserPrompts.DeleteQuestion(copy));
        Assert.Equal(
            $"Delete the working copy \"Sierra\"? {Kept}; its server link and merge base are deleted.",
            ScenarioBrowserPrompts.DeleteQuestion(linked)
        );
    }

    [Fact]
    public async Task Import_AFailedImportsNotice_OutlivesARefresh_AndClearsOnTheNextSuccessfulImport()
    {
        _prompts.ImportFiles = [Path.Combine(_root, "missing.json")];
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));
        Assert.Single(vm.Notices, n => n.StartsWith("missing.json: ", StringComparison.Ordinal));

        await _ui.Run(vm.RefreshCommand.ExecuteAsync(null));
        Assert.Single(vm.Notices, n => n.StartsWith("missing.json: ", StringComparison.Ordinal));

        _prompts.ImportFiles = [WriteFile("golf.json", Scenario("G1", "Golf", Zoa))];
        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));

        Assert.DoesNotContain(vm.Notices, n => n.StartsWith("missing.json: ", StringComparison.Ordinal));
        Assert.Equal("Imported Golf.", vm.StatusText);
    }

    [Fact]
    public async Task Import_SeveralFiles_StatusCountsTheImportedAndTheFailed()
    {
        _prompts.ImportFiles =
        [
            WriteFile("golf.json", Scenario("G1", "Golf", Zoa)),
            Path.Combine(_root, "missing.json"),
            WriteFile("hotel.json", Scenario("H1", "Hotel", Zoa)),
        ];
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));

        Assert.Equal("Imported 2 of 3 files; 1 failed (see notices).", vm.StatusText);
    }

    [Fact]
    public async Task NewDuplicateAndDelete_EachSayWhatTheyDid()
    {
        Mirror(Zoa, "S1", "Sierra");
        _store.CreateWorkingCopy(Zoa, "S1");
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        await _ui.Run(vm.NewCommand.ExecuteAsync(null));
        Assert.Equal("Created New scenario.", vm.StatusText);

        Select(vm, vm.LocalRows.Single(r => r.Id == "S1"));
        await _ui.Run(vm.DuplicateCommand.ExecuteAsync(null));
        Assert.Equal("Duplicated Sierra as Sierra (copy).", vm.StatusText);

        Select(vm, vm.LocalRows.Single(r => r.Name == "Sierra (copy)"));
        _prompts.ConfirmDelete = true;
        await _ui.Run(vm.DeleteCommand.ExecuteAsync(null));
        Assert.Equal("Deleted Sierra (copy).", vm.StatusText);
    }

    [Fact]
    public async Task Import_OneFileThatFails_SaysSoOnTheStatusLine()
    {
        _prompts.ImportFiles = [Path.Combine(_root, "missing.json")];
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));

        Assert.Equal("Couldn't import missing.json (see notices).", vm.StatusText);
    }

    [Fact]
    public async Task DuplicateWhoseReloadIsOutOfDate_StatusStillNamesTheCopy()
    {
        Mirror(Zoa, "S1", "Sierra");
        _store.CreateWorkingCopy(Zoa, "S1");
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.LocalRows));
        var statuses = new List<string?>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ScenarioBrowserViewModel.StatusText))
            {
                statuses.Add(vm.StatusText);
            }
        };

        // The duplicate's load reads the rows first; a New command's load reads them after it, and the duplicate's applies first.
        Task duplicate = vm.DuplicateCommand.ExecuteAsync(null);
        await _ui.WaitForPending(1);
        Task create = vm.NewCommand.ExecuteAsync(null);
        await _ui.WaitForPending(2);
        _ui.RunAt(0);
        _ui.RunAt(0);
        await _ui.Run(Task.WhenAll(duplicate, create));

        Assert.Contains("Duplicated Sierra as Sierra (copy).", statuses);
        Assert.DoesNotContain(
            statuses,
            s => (s ?? "").StartsWith("Duplicated", StringComparison.Ordinal) && !s!.EndsWith("(copy).", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task StoreFailureInACommand_IsANoticeNamingTheScenario()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.LocalRows));
        File.Delete(_store.GetWorkingCopyPath(Zoa, "L1"));

        await _ui.Run(vm.DuplicateCommand.ExecuteAsync(null));

        Assert.Single(vm.Notices, n => n.StartsWith("Lima: ", StringComparison.Ordinal));
        Assert.Single(vm.LocalRows);
    }

    [Fact]
    public async Task Delete_AsksFirst_DeclineKeepsTheCopy_ConfirmRemovesIt()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.LocalRows));

        _prompts.ConfirmDelete = false;
        await _ui.Run(vm.DeleteCommand.ExecuteAsync(null));

        Assert.Equal(["Lima"], _prompts.DeleteAsked.Select(r => r.Name));
        Assert.Single(vm.LocalRows);
        Assert.True(File.Exists(_store.GetWorkingCopyPath(Zoa, "L1")));

        _prompts.ConfirmDelete = true;
        await _ui.Run(vm.DeleteCommand.ExecuteAsync(null));

        Assert.Equal(2, _prompts.DeleteAsked.Count);
        Assert.Empty(vm.LocalRows);
        Assert.False(File.Exists(_store.GetWorkingCopyPath(Zoa, "L1")));
    }

    [Fact]
    public async Task Delete_BackupCannotBeWritten_ShowsANoticeAndKeepsTheCopy()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.LocalRows));
        Directory.CreateDirectory(Path.Combine(_store.RootDirectory, "_backups", Zoa));
        File.WriteAllText(Path.Combine(_store.RootDirectory, "_backups", Zoa, "L1"), "a file where the folder goes");
        _prompts.ConfirmDelete = true;

        await _ui.Run(vm.DeleteCommand.ExecuteAsync(null));

        Assert.Single(vm.Notices, n => n.StartsWith("Lima: Not written: the backup of L1 failed: ", StringComparison.Ordinal));
        Assert.Single(vm.LocalRows);
        Assert.True(File.Exists(_store.GetWorkingCopyPath(Zoa, "L1")));
    }

    // A save of the open copy started from the delete's SaveSettled step lands before the delete: the delete waits for a
    // UI turn after SaveSettled before it reaches the store, so the write ending while the delete is on its way changes
    // nothing: no changed-on-disk question, the copy and its files stay deleted, and the editor closes it.
    [Fact]
    public async Task Delete_ASaveStartedAfterTheSettle_LandsBeforeTheDelete_TheCopyStaysDeleted()
    {
        using var fx = new ScenarioEditorFixture();
        using var editorUi = new QueuedPost();
        int holding = 0;
        fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await fx.OpenEditorWith(
            s => s,
            s => s with { Post = a => ((Volatile.Read(ref holding) == 1) ? editorUi : fx.Ui).Post(a) }
        );
        await fx.OpenThrough(browser, editor, "L1");
        string path = fx.Store.GetWorkingCopyPath(Zoa, "L1");
        using HeldStep write = HoldWrites(editor);
        Func<Task> settled = browser.SaveSettled;
        Task save = Task.CompletedTask;
        bool saveStarted = false;
        browser.SaveSettled = async () =>
        {
            await settled();
            RenameOpenCopy(editor, "Lima Two");
            save = editor.SaveCommand.ExecuteAsync(null);
            saveStarted = true;
        };
        fx.Prompts.ConfirmDelete = true;
        fx.Prompts.ChangedAnswers.Enqueue(ChangedOnDiskChoice.Overwrite);
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == "L1");

        // The delete runs one posted step at a time up to its SaveSettled step, which starts the save. From then on the
        // editor posts to its own queue, so the save's write and completion (and a changed-on-disk question's rewrite) run
        // to the save's end before the delete's next step (the mark, or the event that closes the copy) runs.
        Task delete = browser.DeleteCommand.ExecuteAsync(null);
        while (!saveStarted)
        {
            await fx.Ui.WaitForPending(1);
            fx.Ui.RunAt(0);
        }

        Volatile.Write(ref holding, 1);
        write.Release();
        while (editor.IsSaving)
        {
            await editorUi.WaitForPending(1);
            editorUi.RunAt(0);
        }

        Volatile.Write(ref holding, 0);
        editorUi.Drain();
        await fx.Ui.Run(delete);
        await fx.Ui.Run(save);

        Assert.Empty(fx.Prompts.ChangedAsks);
        Assert.Equal(1, write.Calls);
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "L1*"));
        Assert.False(editor.IsOpen);
    }

    // A save of the open copy started once the delete's mark is placed waits for the delete, which closes the copy before
    // the mark ends: the save writes nothing, and the copy and its files stay deleted.
    [Fact]
    public async Task Delete_ASaveStartedAfterTheMark_WritesNothing_TheCopyStaysDeleted()
    {
        using var fx = new ScenarioEditorFixture();
        fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await fx.OpenEditorOn("L1");
        string path = fx.Store.GetWorkingCopyPath(Zoa, "L1");
        using HeldStep write = HoldWrites(editor);
        write.Release();
        RenameOpenCopy(editor, "Lima Two");
        Task save = Task.CompletedTask;
        bool marked = false;
        Func<string, string, Task> starting = browser.ReplaceStarting;
        browser.ReplaceStarting = async (artcc, id) =>
        {
            marked = true;
            await starting(artcc, id);
            save = editor.SaveCommand.ExecuteAsync(null);
        };
        fx.Prompts.ConfirmDelete = true;
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == "L1");

        await fx.Ui.Run(browser.DeleteCommand.ExecuteAsync(null));
        await fx.Ui.Run(save);

        Assert.True(marked);
        Assert.Equal(0, write.Calls);
        Assert.Empty(fx.Prompts.ChangedAsks);
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "L1*"));
        Assert.False(editor.IsOpen);
    }

    // A Keep-id import of "l1" over the open copy "L1" with unsaved edits replaces that copy: the editor asks first, a save
    // started after the answer waits for the import, and the Replaced event names the copy as the store holds it.
    [Fact]
    public async Task Import_KeepIdInAnotherLetterCase_OverTheOpenCopy_AsksHoldsTheSaveAndNamesTheStoredId()
    {
        using var fx = new ScenarioEditorFixture();
        fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, ScenarioEditorViewModel editor) = await fx.OpenEditorOn("L1");
        using HeldStep write = HoldWrites(editor);
        write.Release();
        RenameOpenCopy(editor, "Lima Two");
        fx.Prompts.ConfirmReplace = true;
        fx.Prompts.ImportChoice = ImportIdChoice.KeepId;
        fx.Prompts.ImportFiles = [fx.WriteImportFile("l1.json", ScenarioEditorFixture.ScenarioJson("l1", "Lima Imported"))];
        var marked = new List<string>();
        Func<string, string, Task> starting = browser.ReplaceStarting;
        browser.ReplaceStarting = (artcc, id) =>
        {
            marked.Add(id);
            return starting(artcc, id);
        };
        var replaced = new List<(string Id, int Writes)>();
        browser.WorkingCopyReplaced += (_, e) => replaced.Add((e.Id, write.Calls));
        Func<string, string, Task<bool>> guard = browser.ReplaceGuard;
        Task save = Task.CompletedTask;
        browser.ReplaceGuard = async (artcc, id) =>
        {
            bool replace = await guard(artcc, id);
            save = editor.SaveCommand.ExecuteAsync(null);
            return replace;
        };

        await fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));
        await fx.Ui.Run(save);

        Assert.Equal(["L1"], marked);
        Assert.Single(fx.Prompts.ReplaceAsked);
        Assert.Equal([("L1", 0)], replaced);
        Assert.Equal(0, write.Calls);
        Assert.Equal("Lima Imported", fx.CopyJsonString("L1", "name"));
    }

    // Apply in the merge window refuses when mine changed on disk after the window read it: the outside text stays, the
    // footer says why, the window stays open, nothing is replaced and every replace mark ends. Unchanged, Apply writes.
    [Fact]
    public async Task Compare_MineChangedOnDiskWhileTheWindowIsOpen_ApplyRefuses_WritesNothing()
    {
        using var fx = new ScenarioEditorFixture();
        fx.AddCopy("L1", "Lima");
        fx.AddCopy("L2", "Lima Two");
        (ScenarioBrowserViewModel browser, _) = await fx.OpenEditor();
        ReplaceCounts counts = CountReplaces(browser);
        string path = fx.Store.GetWorkingCopyPath(Zoa, "L1");
        var window = new MergeWindowRun();
        fx.Prompts.Compare = picker => CopiesPick(picker, "L1", "L2");
        fx.Prompts.Merge = ApplyTheirs(window, () => window.MineOnDisk = WriteOutside(path, ScenarioEditorFixture.ScenarioJson("L1", "Outside")));

        await fx.Ui.Run(browser.CompareCommand.ExecuteAsync(null));

        AssertRefused(path, window, counts);
    }

    [Fact]
    public async Task Compare_MineUnchangedWhileTheWindowIsOpen_ApplyWrites()
    {
        using var fx = new ScenarioEditorFixture();
        fx.AddCopy("L1", "Lima");
        fx.AddCopy("L2", "Lima Two");
        (ScenarioBrowserViewModel browser, _) = await fx.OpenEditor();
        ReplaceCounts counts = CountReplaces(browser);
        var window = new MergeWindowRun();
        fx.Prompts.Compare = picker => CopiesPick(picker, "L1", "L2");
        fx.Prompts.Merge = ApplyTheirs(window, () => { });

        await fx.Ui.Run(browser.CompareCommand.ExecuteAsync(null));

        AssertApplied(window, counts, replaced: 1);
        Assert.Equal("Lima Two", fx.CopyJsonString("L1", "name"));
        Assert.Equal("L1", fx.CopyJsonString("L1", "id"));
    }

    [Fact]
    public async Task ResolveServerChanges_MineChangedOnDiskWhileTheWindowIsOpen_ApplyRefuses_WritesNothing()
    {
        using var fx = new ScenarioEditorFixture();
        ServerChangedCopy(fx, "S1");
        (ScenarioBrowserViewModel browser, _) = await fx.OpenEditor();
        ReplaceCounts counts = CountReplaces(browser);
        string path = fx.Store.GetWorkingCopyPath(Zoa, "S1");
        string baseText = fx.Store.ReadBaseText(Zoa, "S1")!;
        var window = new MergeWindowRun();
        fx.Prompts.Merge = ApplyTheirs(window, () => window.MineOnDisk = WriteOutside(path, ScenarioEditorFixture.ScenarioJson("S1", "Outside")));

        await ResolveOn(fx, browser, "S1");

        AssertRefused(path, window, counts);
        Assert.Equal(baseText, fx.Store.ReadBaseText(Zoa, "S1"));
        Assert.True(fx.Store.Load(Zoa).WorkingCopies.Single(c => c.Id == "S1").ServerChanged);
    }

    [Fact]
    public async Task ResolveServerChanges_MineUnchangedWhileTheWindowIsOpen_ApplyWrites()
    {
        using var fx = new ScenarioEditorFixture();
        ServerChangedCopy(fx, "S1");
        (ScenarioBrowserViewModel browser, _) = await fx.OpenEditor();
        ReplaceCounts counts = CountReplaces(browser);
        var window = new MergeWindowRun();
        fx.Prompts.Merge = ApplyTheirs(window, () => { });

        await ResolveOn(fx, browser, "S1");

        AssertApplied(window, counts, replaced: 1);
        Assert.Equal("changed on the server", fx.CopyJsonString("S1", "description"));
        Assert.False(fx.Store.Load(Zoa).WorkingCopies.Single(c => c.Id == "S1").ServerChanged);
    }

    [Fact]
    public async Task ImportCompare_OverACopy_MineChangedOnDiskWhileTheWindowIsOpen_ApplyRefuses_WritesNothing()
    {
        using var fx = new ScenarioEditorFixture();
        fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, _) = await fx.OpenEditor();
        ReplaceCounts counts = CountReplaces(browser);
        string path = fx.Store.GetWorkingCopyPath(Zoa, "L1");
        var window = new MergeWindowRun();
        CompareOnImport(fx, ScenarioEditorFixture.ScenarioJson("L1", "Lima Imported"));
        fx.Prompts.Merge = ApplyTheirs(window, () => window.MineOnDisk = WriteOutside(path, ScenarioEditorFixture.ScenarioJson("L1", "Outside")));

        await fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));

        AssertRefused(path, window, counts);
    }

    [Fact]
    public async Task ImportCompare_OverACopy_MineUnchangedWhileTheWindowIsOpen_ApplyWrites()
    {
        using var fx = new ScenarioEditorFixture();
        fx.AddCopy("L1", "Lima");
        (ScenarioBrowserViewModel browser, _) = await fx.OpenEditor();
        ReplaceCounts counts = CountReplaces(browser);
        var window = new MergeWindowRun();
        CompareOnImport(fx, ScenarioEditorFixture.ScenarioJson("L1", "Lima Imported"));
        fx.Prompts.Merge = ApplyTheirs(window, () => { });

        await fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));

        AssertApplied(window, counts, replaced: 1);
        Assert.Equal("Lima Imported", fx.CopyJsonString("L1", "name"));
    }

    [Fact]
    public async Task ImportCompare_NoCopy_ACopyAppearsWhileTheWindowIsOpen_ApplyRefuses_WritesNothing()
    {
        using var fx = new ScenarioEditorFixture();
        fx.Store.ApplyServerBody(Zoa, "S1", ScenarioEditorFixture.ScenarioJson("S1", "Sierra"));
        (ScenarioBrowserViewModel browser, _) = await fx.OpenEditor();
        ReplaceCounts counts = CountReplaces(browser);
        string path = fx.Store.GetWorkingCopyPath(Zoa, "S1");
        var window = new MergeWindowRun();
        CompareOnImport(fx, ScenarioEditorFixture.ScenarioJson("S1", "Sierra Imported"));
        fx.Prompts.Merge = ApplyTheirs(
            window,
            () =>
            {
                fx.Store.CreateWorkingCopy(Zoa, "S1");
                window.MineOnDisk = File.ReadAllBytes(path);
            }
        );

        await fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));

        AssertRefused(path, window, counts);
    }

    [Fact]
    public async Task ImportCompare_NoCopy_NoneAppearsWhileTheWindowIsOpen_ApplyWrites()
    {
        using var fx = new ScenarioEditorFixture();
        fx.Store.ApplyServerBody(Zoa, "S1", ScenarioEditorFixture.ScenarioJson("S1", "Sierra"));
        (ScenarioBrowserViewModel browser, _) = await fx.OpenEditor();
        ReplaceCounts counts = CountReplaces(browser);
        var window = new MergeWindowRun();
        CompareOnImport(fx, ScenarioEditorFixture.ScenarioJson("S1", "Sierra Imported"));
        fx.Prompts.Merge = ApplyTheirs(window, () => { });

        await fx.Ui.Run(browser.ImportCommand.ExecuteAsync(null));

        AssertApplied(window, counts, replaced: 0);
        Assert.Equal("Sierra Imported", fx.CopyJsonString("S1", "name"));
    }

    private const string MineChangedOnDiskError =
        "Mine changed on disk since this window opened; nothing was written. Close and reopen the comparison to merge against the new text.";

    private static readonly ScenarioMergeChecks NoFindings = new(_ => Task.FromResult<IReadOnlyList<ScenarioEditIssue>>([]), _ => Task.CompletedTask);

    // The merge window as the author runs it: every difference taken from theirs, then whatever happens on disk meanwhile,
    // then Apply with no findings; what Apply left on the window is recorded, and the window answers what it wrote, or
    // nothing when it is still open.
    private static Func<ScenarioMergeRequest, Task<ScenarioMergeResult?>> ApplyTheirs(MergeWindowRun run, Action meanwhile) =>
        async request =>
        {
            var window = ScenarioMergeViewModel.Create(request);
            window.TakeTheirsForEverythingCommand.Execute(null);
            meanwhile();
            ScenarioMergeResult? result = await window.ApplyAsync(NoFindings);
            run.Applied = true;
            run.ApplyError = window.ApplyError;
            run.Ended = window.Completion.IsCompleted;
            return result;
        };

    // An outside writer's text over mine, and the bytes it left on disk.
    private static byte[] WriteOutside(string path, string text)
    {
        File.WriteAllText(path, text);
        return File.ReadAllBytes(path);
    }

    private static ScenarioComparePick CopiesPick(ScenarioComparePickerViewModel picker, string mine, string theirs) =>
        new(
            picker.MineOptions.Single(s => s.Id == mine),
            picker.TheirsOptions.Single(s => (s.Kind == ScenarioCompareSideKind.WorkingCopy) && (s.Id == theirs))
        );

    // One file to import whose id clashes, answered Compare… first and Skip after.
    private static void CompareOnImport(ScenarioEditorFixture fx, string text)
    {
        fx.Prompts.ImportFiles = [fx.WriteImportFile("import.json", text)];
        fx.Prompts.ImportAnswers.Enqueue(new ImportConflictAnswer(ImportIdChoice.Skip, ApplyToRemaining: false, Compare: true));
    }

    // A copy that started from the server's "Sierra"; the server then changed its description, so it reads server-changed.
    private static void ServerChangedCopy(ScenarioEditorFixture fx, string id)
    {
        fx.Store.ApplyServerBody(Zoa, id, ScenarioEditorFixture.ScenarioJson(id, "Sierra"));
        fx.Store.CreateWorkingCopy(Zoa, id);
        fx.Store.ApplyServerBody(Zoa, id, ScenarioEditorFixture.ScenarioJson(id, "Sierra", "\"description\": \"changed on the server\""));
    }

    private static Task ResolveOn(ScenarioEditorFixture fx, ScenarioBrowserViewModel browser, string id)
    {
        browser.SelectedTab = ScenarioBrowserTab.Local;
        browser.SelectedLocalRow = browser.LocalRows.Single(r => r.Id == id);
        return fx.Ui.Run(browser.ResolveServerChangesCommand.ExecuteAsync(null));
    }

    // Counts the browser's replace marks and each WorkingCopyReplaced.
    private static ReplaceCounts CountReplaces(ScenarioBrowserViewModel browser)
    {
        var counts = new ReplaceCounts();
        Func<string, string, Task> starting = browser.ReplaceStarting;
        browser.ReplaceStarting = (artcc, id) =>
        {
            counts.Starts++;
            return starting(artcc, id);
        };
        Action<string, string> ended = browser.ReplaceEnded;
        browser.ReplaceEnded = (artcc, id) =>
        {
            counts.Ends++;
            ended(artcc, id);
        };
        browser.WorkingCopyReplaced += (_, _) => counts.Replaced++;
        return counts;
    }

    private static void AssertRefused(string path, MergeWindowRun window, ReplaceCounts counts)
    {
        Assert.True(window.Applied);
        Assert.NotNull(window.MineOnDisk);
        Assert.Equal(window.MineOnDisk, File.ReadAllBytes(path));
        Assert.Equal(MineChangedOnDiskError, window.ApplyError);
        Assert.False(window.Ended);
        Assert.Equal(0, counts.Replaced);
        Assert.Equal(counts.Starts, counts.Ends);
    }

    private static void AssertApplied(MergeWindowRun window, ReplaceCounts counts, int replaced)
    {
        Assert.True(window.Applied);
        Assert.Null(window.ApplyError);
        Assert.True(window.Ended);
        Assert.Equal(replaced, counts.Replaced);
        Assert.Equal(counts.Starts, counts.Ends);
    }

    // What the merge window's Apply left: whether it ran, its footer error, whether the window ended, and mine's bytes
    // as the outside writer left them.
    private sealed class MergeWindowRun
    {
        public bool Applied { get; set; }

        public string? ApplyError { get; set; }

        public bool Ended { get; set; }

        public byte[]? MineOnDisk { get; set; }
    }

    private sealed class ReplaceCounts
    {
        public int Starts { get; set; }

        public int Ends { get; set; }

        public int Replaced { get; set; }
    }

    // The editor's writes held until the test releases them.
    private static HeldStep HoldWrites(ScenarioEditorViewModel editor)
    {
        var step = new HeldStep();
        editor.WriteSession = (session, ticket) =>
        {
            step.Hold();
            session.WriteSave(ticket);
        };
        return step;
    }

    private static void RenameOpenCopy(ScenarioEditorViewModel editor, string name)
    {
        ScenarioGeneralViewModel general = editor.General ?? throw new InvalidOperationException("nothing is open");
        general.Name = name;
        general.CommitNameCommand.Execute(null);
    }

    [Fact]
    public async Task Import_ThreeFiles_IdClashOnOne_ApplyToAllOnTheRest_AndAnArtccMismatchNotice()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        string original = _store.ReadWorkingCopyText(Zoa, "L1");
        _prompts.ImportFiles =
        [
            WriteFile("one.json", Scenario("L1", "One", Zoa)),
            WriteFile("two.json", Scenario("L1", "Two", Zoa)),
            WriteFile("three.json", Scenario("F3", "Three", Zny)),
        ];
        _prompts.ConflictAnswers.Enqueue(new ImportConflictAnswer(ImportIdChoice.NewId, ApplyToRemaining: true, Compare: false));
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));

        ImportConflictQuestion asked = Assert.Single(_prompts.ConflictsAsked);
        Assert.Equal("L1", asked.ScenarioId);
        Assert.Equal("One", asked.ScenarioName);
        Assert.Equal(ScenarioIdConflict.WorkingCopy, asked.Conflict);
        Assert.Equal(2, asked.RemainingFiles);
        Assert.Equal(["Lima", "One (copy)", "Three", "Two (copy)"], vm.LocalRows.Select(r => r.Name));
        Assert.Contains(vm.LocalRows, r => r.Id == "F3");
        Assert.Equal(4, vm.LocalRows.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(original, _store.ReadWorkingCopyText(Zoa, "L1"));
        string notice = Assert.Single(vm.Notices);
        Assert.StartsWith("Three: ", notice, StringComparison.Ordinal);
        Assert.Contains("artccId", notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Import_ApplyToAll_CoversOnlyLaterClashesOfTheSameKind()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        Mirror(Zoa, "M1", "Mike");
        _prompts.ImportFiles =
        [
            WriteFile("one.json", Scenario("L1", "One", Zoa)),
            WriteFile("two.json", Scenario("M1", "Two", Zoa)),
            WriteFile("three.json", Scenario("L1", "Three", Zoa)),
        ];
        _prompts.ConflictAnswers.Enqueue(new ImportConflictAnswer(ImportIdChoice.NewId, ApplyToRemaining: true, Compare: false));
        _prompts.ConflictAnswers.Enqueue(new ImportConflictAnswer(ImportIdChoice.Skip, ApplyToRemaining: false, Compare: false));
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));

        Assert.Equal([ScenarioIdConflict.WorkingCopy, ScenarioIdConflict.Mirror], _prompts.ConflictsAsked.Select(q => q.Conflict));
        Assert.Equal(["Two"], _prompts.ConflictsAsked.Skip(1).Select(q => q.ScenarioName));
        Assert.Equal(["Lima", "One (copy)", "Three (copy)"], vm.LocalRows.Select(r => r.Name));
    }

    [Fact]
    public async Task Import_KeepIdOverAServerId_BecomesThatScenariosWorkingCopy()
    {
        Mirror(Zoa, "A1", "Alpha");
        _prompts.ImportFiles = [WriteFile("alpha.json", Scenario("A1", "Alpha edited", Zoa))];
        _prompts.ConflictAnswers.Enqueue(new ImportConflictAnswer(ImportIdChoice.KeepId, ApplyToRemaining: false, Compare: false));
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));

        Assert.Equal(ScenarioIdConflict.Mirror, Assert.Single(_prompts.ConflictsAsked).Conflict);
        ScenarioBrowserRowViewModel copy = Assert.Single(vm.LocalRows);
        Assert.Equal("A1", copy.Id);
        Assert.Equal("A1", copy.OriginId);
        Assert.Equal("Alpha edited", copy.Name);
        Assert.Contains(ScenarioBadge.Modified, copy.Badges);
        Assert.Same(copy, vm.SelectedLocalRow);
        Assert.True(Assert.Single(vm.ServerRows).HasWorkingCopy);
    }

    [Fact]
    public async Task Import_UnreadableAndRejectedFiles_AreNotices()
    {
        _prompts.ImportFiles = [Path.Combine(_root, "missing.json"), WriteFile("bad.json", "[1, 2]")];
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));

        Assert.Contains(vm.Notices, n => n.StartsWith("missing.json: ", StringComparison.Ordinal));
        Assert.Contains(vm.Notices, n => n.StartsWith("bad.json: not imported: ", StringComparison.Ordinal));
        Assert.Empty(vm.LocalRows);
        Assert.Empty(_prompts.ConflictsAsked);
    }

    [Fact]
    public async Task Import_AFileWithARepeatedRootKey_IsRejected_AndStoresNothing()
    {
        _prompts.ImportFiles =
        [
            WriteFile(
                "repeated.json",
                """
                {
                  "id": "R1",
                  "name": "Repeated",
                  "name": "Repeated again",
                  "artccId": "ZOA"
                }
                """
            ),
        ];
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));

        Assert.Contains(
            vm.Notices,
            n => n == "repeated.json: not imported: not a scenario: the key \"name\" appears more than once at the top level"
        );
        Assert.Empty(vm.LocalRows);
    }

    [Fact]
    public async Task Import_OlderEditorNulls_NoticeSaysHowManyItFixed()
    {
        _prompts.ImportFiles =
        [
            WriteFile(
                "two.json",
                """
                {
                  "id": "N2",
                  "name": "Two nulls",
                  "artccId": "ZOA",
                  "aircraft": [
                    { "id": "ac1", "presetCommands": [{ "id": "p1", "command": "FH 010", "timeOffset": null }] }
                  ],
                  "initializationTriggers": [{ "command": "SQALL", "timeOffset": null }]
                }
                """
            ),
            WriteFile(
                "one.json",
                """
                {
                  "id": "N1",
                  "name": "One null",
                  "artccId": "ZOA",
                  "aircraft": [
                    { "id": "ac1", "presetCommands": [{ "id": "p1", "command": "FH 010", "timeOffset": null }] }
                  ]
                }
                """
            ),
            WriteFile("clean.json", Scenario("C0", "Clean", Zoa)),
        ];
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));

        Assert.Contains("Two nulls: imported; fixed 2 empty numbers YAAT could not read.", vm.Notices);
        Assert.Contains("One null: imported; fixed 1 empty number YAAT could not read.", vm.Notices);
        Assert.DoesNotContain(vm.Notices, n => n.StartsWith("Clean:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SaveCopy_WritesTheStoredTextByteForByte()
    {
        _store.ApplyServerBody(Zoa, "A1", Scenario("A1", "Alpha/Bravo", Zoa));
        byte[] stored =
        [
            0xEF,
            0xBB,
            0xBF,
            .. Encoding.UTF8.GetBytes("{\"id\":\"A1\",  \"name\":\"Alpha/Bravo\",\r \"speed\": 250.0, \"note\": \"café\"}\n"),
        ];
        File.WriteAllBytes(_store.GetMirrorPath(Zoa, "A1"), stored);
        string target = Path.Combine(_root, "saved.json");
        _prompts.SavePath = target;
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.ServerRows));

        await _ui.Run(vm.SaveCopyCommand.ExecuteAsync(null));

        Assert.Equal(["Alpha_Bravo.json"], _prompts.SaveSuggested);
        Assert.Equal(stored, File.ReadAllBytes(target));
        Assert.DoesNotContain(vm.Notices, n => n.StartsWith("Alpha/Bravo: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OpenServerRow_CreatesTheWorkingCopy_ThenRaisesOpenRequested()
    {
        Mirror(Zoa, "A1", "Alpha");
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.ServerRows));
        var opened = new List<(ScenarioOpenRequestedEventArgs Args, bool CopyExisted)>();
        vm.OpenRequested += (_, e) => opened.Add((e, File.Exists(_store.GetWorkingCopyPath(e.ArtccId, e.Id))));

        Assert.True(vm.OpenCommand.CanExecute(null));
        await _ui.Run(vm.OpenCommand.ExecuteAsync(null));

        (ScenarioOpenRequestedEventArgs args, bool copyExisted) = Assert.Single(opened);
        Assert.Equal(Zoa, args.ArtccId);
        Assert.Equal("A1", args.Id);
        Assert.Equal(ScenarioRowKind.WorkingCopy, args.Kind);
        Assert.True(copyExisted);
        ScenarioBrowserRowViewModel local = Assert.Single(vm.LocalRows);
        Assert.Equal("A1", local.OriginId);
        Assert.Equal(ScenarioBrowserTab.Local, vm.SelectedTab);
        Assert.Same(local, vm.SelectedLocalRow);
        Assert.True(Assert.Single(vm.ServerRows).HasWorkingCopy);
    }

    [Fact]
    public async Task OpenServerRow_WithItsCopy_SelectsTheCopyOnTheLocalTab_AndOpensIt()
    {
        Mirror(Zoa, "A1", "Alpha");
        _store.CreateWorkingCopy(Zoa, "A1");
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.ServerRows));
        var opened = new List<ScenarioOpenRequestedEventArgs>();
        vm.OpenRequested += (_, e) => opened.Add(e);

        await _ui.Run(vm.OpenCommand.ExecuteAsync(null));

        Assert.Equal("A1", Assert.Single(opened).Id);
        Assert.Equal(ScenarioBrowserTab.Local, vm.SelectedTab);
        Assert.Same(Assert.Single(vm.LocalRows), vm.SelectedLocalRow);
    }

    [Fact]
    public async Task OpenServerRow_WhoseCopyIsCorrupt_OpensNothing()
    {
        Mirror(Zoa, "A1", "Alpha");
        _store.CreateWorkingCopy(Zoa, "A1");
        File.WriteAllText(_store.GetWorkingCopyPath(Zoa, "A1"), "[1]");
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.ServerRows));
        var opened = new List<ScenarioOpenRequestedEventArgs>();
        vm.OpenRequested += (_, e) => opened.Add(e);

        Assert.False(vm.OpenCommand.CanExecute(null));
        await _ui.Run(vm.OpenCommand.ExecuteAsync(null));

        Assert.Empty(opened);
        Assert.Equal(ScenarioBrowserTab.Server, vm.SelectedTab);
    }

    [Fact]
    public async Task OpenWorkingCopy_RaisesOpenRequested()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.LocalRows));
        var opened = new List<ScenarioOpenRequestedEventArgs>();
        vm.OpenRequested += (_, e) => opened.Add(e);

        await _ui.Run(vm.OpenCommand.ExecuteAsync(null));

        ScenarioOpenRequestedEventArgs args = Assert.Single(opened);
        Assert.Equal("L1", args.Id);
        Assert.Equal(ScenarioRowKind.WorkingCopy, args.Kind);
    }

    [Fact]
    public async Task TestInRoom_NeedsAWorkingCopyAndARoom_LoadsTheStoredText()
    {
        Mirror(Zoa, "A1", "Alpha");
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.LocalRows));
        int changes = 0;
        vm.TestInRoomCommand.CanExecuteChanged += (_, _) => changes++;

        Assert.False(vm.TestInRoomCommand.CanExecute(null));
        _canLoadInRoom = true;
        vm.RefreshTestInRoom();

        Assert.True(changes > 0);
        Assert.True(vm.TestInRoomCommand.CanExecute(null));

        await _ui.Run(vm.TestInRoomCommand.ExecuteAsync(null));

        (string json, string name, string? originId) = Assert.Single(_roomLoads);
        Assert.Equal(_store.ReadWorkingCopyText(Zoa, "L1"), json);
        Assert.Equal("Lima", name);
        Assert.Null(originId);

        Select(vm, Assert.Single(vm.ServerRows));
        Assert.False(vm.TestInRoomCommand.CanExecute(null));
    }

    [Fact]
    public async Task TestInRoom_ACopyWithOlderEditorNulls_SendsTheRepairedText_AndLeavesTheFile()
    {
        const string Stored = """
            {
              "id": "L1",
              "name": "Lima",
              "artccId": "ZOA",
              "aircraft": [
                { "id": "ac1", "presetCommands": [{ "id": "p1", "command": "FH 010", "timeOffset": null }] }
              ]
            }
            """;
        _store.CreateLocalScenario(Zoa, Stored, "L1");
        string onDisk = _store.ReadWorkingCopyText(Zoa, "L1");
        _canLoadInRoom = true;
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.LocalRows));

        await _ui.Run(vm.TestInRoomCommand.ExecuteAsync(null));

        string sent = Assert.Single(_roomLoads).Json;
        Assert.Contains("\"timeOffset\": null", onDisk, StringComparison.Ordinal);
        Assert.Equal(ScenarioNullNormalizer.Repair(onDisk, out _), sent);
        Assert.DoesNotContain("\"timeOffset\": null", sent, StringComparison.Ordinal);
        Assert.Equal(onDisk, _store.ReadWorkingCopyText(Zoa, "L1"));
    }

    [Fact]
    public async Task TestInRoom_ServerDerivedCopy_PassesItsOriginId()
    {
        Mirror(Zoa, "A1", "Alpha");
        _store.CreateWorkingCopy(Zoa, "A1");
        _canLoadInRoom = true;
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.LocalRows));

        await _ui.Run(vm.TestInRoomCommand.ExecuteAsync(null));

        (string json, string name, string? originId) = Assert.Single(_roomLoads);
        Assert.Equal(_store.ReadWorkingCopyText(Zoa, "A1"), json);
        Assert.Equal("Alpha", name);
        Assert.Equal("A1", originId);
    }

    [Fact]
    public async Task TestInRoom_CarriesThePlainCopy_AndTheLocalSidecarsExactText()
    {
        const string Sidecar = "{\n  \"studentLowestPosition\": \"TWR\",\n  \"liveSession\": true\n}\n";

        string? carried = await TestInRoomCarries(Sidecar);

        Assert.Equal(Sidecar, carried);
    }

    [Fact]
    public async Task TestInRoom_NoSidecarFile_CarriesAnEmptySidecar() => Assert.Equal("{}", await TestInRoomCarries(null));

    [Fact]
    public async Task TestInRoom_UnreadableSidecar_CarriesAnEmptySidecar() => Assert.Equal("{}", await TestInRoomCarries("{ not json"));

    [Fact]
    public async Task Duplicate_CopiesTheLocalSidecar_ToTheNewId()
    {
        const string Sidecar = "{\n  \"zeta\": 1,\n  \"liveSession\": true\n}\n";
        string local = WriteSidecar("L1", Sidecar);

        (ScenarioBrowserViewModel vm, string newId) = await Duplicate();

        Assert.Equal(Sidecar, File.ReadAllText(SidecarPath(newId)));
        Assert.Equal(Sidecar, File.ReadAllText(local));
        Assert.DoesNotContain("sidecar", vm.StatusText ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task Duplicate_NoLocalSidecar_WritesNoSidecar_AndShowsNoStatus()
    {
        (ScenarioBrowserViewModel vm, string newId) = await Duplicate();

        Assert.False(File.Exists(SidecarPath(newId)));
        Assert.DoesNotContain("sidecar", vm.StatusText ?? "", StringComparison.Ordinal);
        Assert.Empty(vm.Notices);
    }

    [Fact]
    public async Task Duplicate_NewIdAlreadyHasASidecar_KeepsIt_AndSaysSo()
    {
        WriteSidecar("L1", "{ \"studentLowestPosition\": \"GND\" }");
        string newId = ScenarioIdGenerator.Create(Now, new Random(Seed));
        const string Existing = "{ \"studentLowestPosition\": \"TWR\" }";
        WriteSidecar(newId, Existing);

        (ScenarioBrowserViewModel vm, _) = await Duplicate();

        Assert.Equal(Existing, File.ReadAllText(SidecarPath(newId)));
        Assert.Equal($"A scenario sidecar already exists for {newId}; it was kept.", vm.StatusText);
    }

    [Fact]
    public async Task Import_NewId_BringsNoSidecar()
    {
        const string Sidecar = "{ \"studentLowestPosition\": \"GND\" }";
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        string local = WriteSidecar("L1", Sidecar);
        _prompts.ImportFiles = [WriteFile("one.json", Scenario("L1", "One", Zoa))];
        _prompts.ConflictAnswers.Enqueue(new ImportConflictAnswer(ImportIdChoice.NewId, ApplyToRemaining: false, Compare: false));
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));

        string newId = Assert.Single(vm.LocalRows, r => r.Id != "L1").Id;
        Assert.False(File.Exists(SidecarPath(newId)));
        Assert.Equal(Sidecar, File.ReadAllText(local));
    }

    private const string ZipSidecarText = "{ \"studentLowestPosition\": \"GND\", \"unknownKey\": [1, 2] }\n";

    // A notice about a scenario zip or its sidecar; a first import into an ARTCC folder also notes the rebuilt index.
    private static bool IsZipNotice(string notice) =>
        notice.StartsWith("The sidecar in ", StringComparison.Ordinal)
        || notice.StartsWith("A scenario sidecar already exists", StringComparison.Ordinal)
        || notice.Contains(" is not a scenario zip: ", StringComparison.Ordinal);

    private static string NotAScenarioZip(string fileName) =>
        $"{fileName} is not a scenario zip: it must hold {{id}}.json and, optionally, {{id}}.sidecar.json.";

    // A zip under the test root holding the named entries: a ".sidecar.json" entry holds the sidecar text, another ".json"
    // entry a scenario named by its base, anything else plain text.
    private string WriteZipFile(string name, params string[] entries)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(_root);
        using ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (string entry in entries)
        {
            string text =
                entry.EndsWith(".sidecar.json", StringComparison.Ordinal) ? ZipSidecarText
                : entry.EndsWith(".json", StringComparison.Ordinal)
                    ? Scenario(Path.GetFileNameWithoutExtension(entry).Replace(' ', '_'), "Zipped", Zoa)
                : "hello";
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open(), new UTF8Encoding(false));
            writer.Write(text);
        }

        return path;
    }

    [Fact]
    public async Task Import_ScenarioZip_RoundTrip_FromAnExport_BothFilesByteEqual()
    {
        var source = new LocalScenarioStore(Path.Combine(_root, "source"), new FixedClock(Now), backupsKept: null, bundledArtccsFolder: null);
        source.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        string sourceSidecar = source.GetScenarioSidecarPath(Zoa, "L1");
        File.WriteAllText(sourceSidecar, ZipSidecarText);
        var export = new ScenarioExportViewModel(source, TimeProvider.System);
        ScenarioExportSource exportSource = source.ReadExportSource(Zoa, "L1");
        ExportResult exported = export.Prepare(Zoa, "L1", ExportKind.Full, exportSource);
        string zipPath = Path.Combine(_root, "lima.zip");
        export.WriteZip(Zoa, "L1", exported, zipPath, exportSource);
        _prompts.ImportFiles = [zipPath];
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));

        Assert.Equal("L1", Assert.Single(vm.LocalRows).Id);
        Assert.Equal(new UTF8Encoding(false).GetBytes(exported.Json!), File.ReadAllBytes(_store.GetWorkingCopyPath(Zoa, "L1")));
        Assert.Equal(File.ReadAllBytes(sourceSidecar), File.ReadAllBytes(SidecarPath("L1")));
        Assert.DoesNotContain(vm.Notices, IsZipNotice);
    }

    [Fact]
    public async Task Import_ScenarioZip_NewId_TheSidecarGoesUnderTheNewId()
    {
        _store.CreateLocalScenario(Zoa, Scenario("S1", "Sierra", Zoa), "S1");
        _prompts.ImportFiles = [WriteZipFile("s1.zip", "S1.json", "S1.sidecar.json")];
        _prompts.ConflictAnswers.Enqueue(new ImportConflictAnswer(ImportIdChoice.NewId, ApplyToRemaining: false, Compare: false));
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));

        string newId = Assert.Single(vm.LocalRows, r => r.Id != "S1").Id;
        Assert.Equal(ZipSidecarText, File.ReadAllText(SidecarPath(newId)));
        Assert.False(File.Exists(SidecarPath("S1")));
    }

    [Theory]
    [InlineData("S1.json")]
    [InlineData("S1.json", "S1.sidecar.json")]
    [InlineData("My Scenario.json", "My Scenario.sidecar.json")]
    public async Task Import_ScenarioZip_OfTheScenarioZipShape_IsImported(params string[] entries)
    {
        _prompts.ImportFiles = [WriteZipFile("shared.zip", entries)];
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));

        string id = Assert.Single(vm.LocalRows).Id;
        Assert.Equal(entries.Length == 2, File.Exists(SidecarPath(id)));
        Assert.DoesNotContain(vm.Notices, IsZipNotice);
    }

    [Theory]
    [InlineData("S1.json", "S2.json")]
    [InlineData("S1.json", "S2.sidecar.json")]
    [InlineData("S1.json", "readme.txt")]
    [InlineData("dir/S1.json")]
    [InlineData("S1.sidecar.json")]
    [InlineData("S1.json", "S1.sidecar.json", "S1.sidecar.json")]
    [InlineData("S1.JSON")]
    [InlineData("S1.json", "S1.SIDECAR.json")]
    public async Task Import_ZipOfAnotherShape_IsNotImported_WithTheNote(params string[] entries)
    {
        _prompts.ImportFiles = [WriteZipFile("other.zip", entries)];
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));

        Assert.Empty(vm.LocalRows);
        Assert.Equal(NotAScenarioZip("other.zip"), Assert.Single(vm.Notices));
    }

    [Fact]
    public async Task Import_ScenarioZip_SidecarThatDoesNotParse_ImportsTheJsonWithoutIt_WithTheNote()
    {
        string path = Path.Combine(_root, "bad-sidecar.zip");
        Directory.CreateDirectory(_root);
        using (ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            WriteEntry(zip, "S1.json", Scenario("S1", "Sierra", Zoa));
            WriteEntry(zip, "S1.sidecar.json", "{ not json");
        }

        _prompts.ImportFiles = [path];
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));

        Assert.Equal("S1", Assert.Single(vm.LocalRows).Id);
        Assert.False(File.Exists(SidecarPath("S1")));
        Assert.Equal(
            "The sidecar in bad-sidecar.zip could not be read; the scenario was imported without it.",
            Assert.Single(vm.Notices, IsZipNotice)
        );
    }

    [Fact]
    public async Task Import_ScenarioZip_EntryOver16MiB_IsNotImported_WithTheNote()
    {
        string path = Path.Combine(_root, "big.zip");
        Directory.CreateDirectory(_root);
        using (ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            WriteEntry(zip, "S1.json", Scenario("S1", "Sierra", Zoa) + new string(' ', (16 * 1024 * 1024) + 1));
        }

        _prompts.ImportFiles = [path];
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);

        await _ui.Run(vm.ImportCommand.ExecuteAsync(null));

        Assert.Empty(vm.LocalRows);
        Assert.Equal(NotAScenarioZip("big.zip"), Assert.Single(vm.Notices));
    }

    private static void WriteEntry(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    [Fact]
    public async Task TestInRoom_CorruptCopy_IsDisabled()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        File.WriteAllText(_store.GetWorkingCopyPath(Zoa, "L1"), "[1, 2]");
        _canLoadInRoom = true;
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.LocalRows));

        Assert.False(vm.TestInRoomCommand.CanExecute(null));
        await _ui.Run(vm.TestInRoomCommand.ExecuteAsync(null));

        Assert.Empty(_roomLoads);
    }

    [Fact]
    public async Task TestInRoom_WithAScenarioRunning_AsksFirst_NoLeavesTheRoomAlone_YesLoads()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        _canLoadInRoom = true;
        _roomHasScenario = true;
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.LocalRows));

        _prompts.ConfirmReplaceRunning = false;
        await _ui.Run(vm.TestInRoomCommand.ExecuteAsync(null));

        Assert.Equal(["Lima"], _prompts.ReplaceRunningAsked);
        Assert.Empty(_roomLoads);

        _prompts.ConfirmReplaceRunning = true;
        await _ui.Run(vm.TestInRoomCommand.ExecuteAsync(null));

        Assert.Equal(["Lima", "Lima"], _prompts.ReplaceRunningAsked);
        Assert.Equal("Lima", Assert.Single(_roomLoads).Name);
    }

    [Fact]
    public async Task TestInRoom_WithNoScenarioRunning_AsksNothing()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        _canLoadInRoom = true;
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.LocalRows));

        await _ui.Run(vm.TestInRoomCommand.ExecuteAsync(null));

        Assert.Empty(_prompts.ReplaceRunningAsked);
        Assert.Single(_roomLoads);
    }

    // The Test in Room guard: the editor answers it, saving an open copy's unsaved edits before the load.
    [Fact]
    public async Task TestInRoom_AsksTheSaveFirstGuardBeforeLoading_AndAStopLoadsNothing()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        _canLoadInRoom = true;
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.LocalRows));
        var guarded = new List<(string Artcc, string Id, int LoadsBefore)>();
        bool allow = false;
        vm.TestInRoomGuard = (artcc, id) =>
        {
            guarded.Add((artcc, id, _roomLoads.Count));
            return Task.FromResult(allow);
        };

        await _ui.Run(vm.TestInRoomCommand.ExecuteAsync(null));

        Assert.Equal([(Zoa, "L1", 0)], guarded);
        Assert.Empty(_roomLoads);

        allow = true;
        await _ui.Run(vm.TestInRoomCommand.ExecuteAsync(null));

        Assert.Equal([(Zoa, "L1", 0), (Zoa, "L1", 0)], guarded);
        Assert.Single(_roomLoads);
    }

    // A working copy's local scenario sidecar, beside it in the store.
    private string SidecarPath(string id) => _store.GetScenarioSidecarPath(Zoa, id);

    private string WriteSidecar(string id, string text)
    {
        string path = SidecarPath(id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task<string?> TestInRoomCarries(string? sidecarText)
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        if (sidecarText is not null)
        {
            WriteSidecar("L1", sidecarText);
        }

        _canLoadInRoom = true;
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.LocalRows));

        await _ui.Run(vm.TestInRoomCommand.ExecuteAsync(null));

        Assert.Equal(_store.ReadWorkingCopyText(Zoa, "L1"), Assert.Single(_roomLoads).Json);
        return Assert.Single(_roomSidecars);
    }

    private async Task<(ScenarioBrowserViewModel Vm, string NewId)> Duplicate()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        ScenarioBrowserViewModel vm = await OpenedViewModel(Zoa);
        Select(vm, Assert.Single(vm.LocalRows));
        string newId = ScenarioIdGenerator.Create(Now, new Random(Seed));

        await _ui.Run(vm.DuplicateCommand.ExecuteAsync(null));

        Assert.Contains(vm.LocalRows, r => r.Id == newId);
        return (vm, newId);
    }

    [Fact]
    public async Task TwoReadsLoseTheArtccWhileAQuestionIsOpen_AskOnce()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var gate = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.UnexportedGate = gate.Task;
        Task<bool> closing = vm.CanCloseAsync();
        Assert.Equal(1, _prompts.UnexportedAsked);

        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        Task reload = _ui.Run(vm.ReloadArtccsAsync());
        await DrainUntil(() => reload.IsCompleted || (_prompts.UnexportedAsked > 1));
        Assert.Equal(1, _prompts.UnexportedAsked);
        await reload;
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        Assert.Equal(1, _prompts.UnexportedAsked);
        Assert.Equal(Zoa, vm.SelectedArtcc);

        gate.SetResult(UnexportedChangesChoice.Leave);
        await _ui.Run(closing);
        _ui.Drain();
        Assert.Equal(2, _prompts.UnexportedAsked);
        await _ui.Run(vm.ArtccSwitch);
        await _ui.Run(vm.ResyncTask);

        Assert.Equal(2, _prompts.UnexportedAsked);
        Assert.Equal(Zny, vm.SelectedArtcc);
    }

    [Fact]
    public async Task DeferredLoss_AfterDispose_DoesNothing()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var gate = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.UnexportedGate = gate.Task;
        Task<bool> closing = vm.CanCloseAsync();
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        Task reload = _ui.Run(vm.ReloadArtccsAsync());
        await DrainUntil(() => reload.IsCompleted || (_prompts.UnexportedAsked > 1));
        Assert.Equal(1, _prompts.UnexportedAsked);
        await reload;

        vm.Dispose();
        gate.SetResult(UnexportedChangesChoice.Leave);
        await _ui.Run(closing);
        _ui.Drain();

        Assert.Equal(1, _prompts.UnexportedAsked);
        Assert.Equal(Zoa, vm.SelectedArtcc);
    }

    [Fact]
    public async Task Refresh_LosesTheArtccWhileAQuestionIsOpen_FinishesAndResyncs()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var gate = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.UnexportedGate = gate.Task;
        Task<bool> closing = vm.CanCloseAsync();
        var download = new TaskCompletionSource<DownloadReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        _downloads.Next = _ => download.Task;
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));

        Task refresh = vm.RefreshCommand.ExecuteAsync(null);
        await DrainUntil(() => (_downloads.Calls.Length == 2) || (_prompts.UnexportedAsked > 1));
        Assert.Equal(1, _prompts.UnexportedAsked);

        Assert.False(refresh.IsCompleted);
        Assert.True(vm.IsResyncRunning);
        Assert.Equal(Zoa, vm.SelectedArtcc);

        download.SetResult(Online(Zoa));
        await DrainUntil(() => refresh.IsCompleted || (_prompts.UnexportedAsked > 1));
        Assert.Equal(1, _prompts.UnexportedAsked);
        await _ui.Run(refresh);

        Assert.Equal([Zny], vm.Artccs);
        Assert.Equal(Zoa, vm.SelectedArtcc);

        gate.SetResult(UnexportedChangesChoice.Leave);
        await _ui.Run(closing);
        await DrainUntil(() => _prompts.UnexportedAsked == 2);
        await _ui.Run(vm.ArtccSwitch);
        await _ui.Run(vm.ResyncTask);

        Assert.Equal(Zny, vm.SelectedArtcc);
    }

    [Fact]
    public async Task DeferredLoss_OfADeclinedArtcc_AsksNothing()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        _prompts.UnexportedGate = Task.FromResult(UnexportedChangesChoice.Cancel);
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        Assert.Equal(1, _prompts.UnexportedAsked);
        Assert.Contains(Zoa, vm.Artccs);

        var gate = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.UnexportedGate = gate.Task;
        Task<bool> closing = vm.CanCloseAsync();
        Assert.Equal(2, _prompts.UnexportedAsked);
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        gate.SetResult(UnexportedChangesChoice.Leave);
        await _ui.Run(closing);
        _ui.Drain();

        Assert.Equal(2, _prompts.UnexportedAsked);
        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Contains(Zoa, vm.Artccs);
    }

    [Fact]
    public async Task Pick_FlowEndsBeforeItsApply_TheDeferredLossDoesNotAsk()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa, Zny], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        var confirm = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.ConfirmGate = confirm.Task;
        Select(vm, Assert.Single(vm.LocalRows));

        Task deleting = vm.DeleteCommand.ExecuteAsync(null);
        await DrainUntil(() => _prompts.DeleteAsked.Count == 1);
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        await _ui.Run(vm.ReloadArtccsAsync());

        Assert.Equal(0, _prompts.UnexportedAsked);
        Assert.Equal(Zoa, vm.SelectedArtcc);

        var pick = new TaskCompletionSource<UnexportedChangesChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.UnexportedGate = pick.Task;
        vm.SelectedArtcc = Zny;
        Assert.Equal(1, _prompts.UnexportedAsked);

        confirm.SetResult(false);
        await _ui.Run(deleting);
        _ui.Drain();

        Assert.Equal(1, _prompts.UnexportedAsked);
        Assert.Equal(Zoa, vm.SelectedArtcc);

        pick.SetResult(UnexportedChangesChoice.Leave);
        await _ui.Run(vm.ArtccSwitch);
        await _ui.Run(vm.ResyncTask);
        _ui.Drain();

        Assert.Equal(1, _prompts.UnexportedAsked);
        Assert.Equal(Zny, vm.SelectedArtcc);
    }

    [Fact]
    public async Task LostArtcc_WhileTheTestInRoomQuestionIsOpen_WaitsForItsPrompts()
    {
        _store.CreateLocalScenario(Zoa, Scenario("L1", "Lima", Zoa), "L1");
        var reads = new Queue<Task<EditableArtccs>>();
        reads.Enqueue(Task.FromResult(Done([Zoa], ArtccListOrigin.Server, null)));
        ScenarioBrowserViewModel vm = NewViewModel(new OriginArtccs(_ => reads.Dequeue()));
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        _canLoadInRoom = true;
        _roomHasScenario = true;
        var replace = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _prompts.ReplaceRunningGate = replace.Task;
        var load = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _roomLoadHold = () => load.Task;
        Select(vm, Assert.Single(vm.LocalRows));

        Task testing = vm.TestInRoomCommand.ExecuteAsync(null);
        await DrainUntil(() => _prompts.ReplaceRunningAsked.Count == 1);
        reads.Enqueue(Task.FromResult(Done([Zny], ArtccListOrigin.Server, null)));
        Task reload = _ui.Run(vm.ReloadArtccsAsync());
        await DrainUntil(() => reload.IsCompleted || (_prompts.UnexportedAsked > 0));
        Assert.Equal(0, _prompts.UnexportedAsked);
        await reload;

        Assert.Equal(Zoa, vm.SelectedArtcc);

        replace.SetResult(true);
        await DrainUntil(() => _roomLoads.Count == 1);

        Assert.Equal(Zoa, vm.SelectedArtcc);
        Assert.Equal(0, _prompts.UnexportedAsked);

        _prompts.UnexportedGate = Task.FromResult(UnexportedChangesChoice.Leave);
        load.SetResult();
        await _ui.Run(testing);
        await DrainUntil(() => _prompts.UnexportedAsked == 1);
        await _ui.Run(vm.ArtccSwitch);
        await _ui.Run(vm.ResyncTask);

        Assert.Equal(Zny, vm.SelectedArtcc);
    }

    private async Task DrainUntil(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + HangGuard;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Hung: the queued step never arrived.");
            _ui.Drain();
            await Task.Delay(10);
        }
    }

    private static string Scenario(string id, string name, string artcc) => $"{{\"id\": \"{id}\", \"name\": \"{name}\", \"artccId\": \"{artcc}\"}}";

    private static string ScenarioWith(string id, string name, string artcc, string extra) =>
        $"{{\"id\": \"{id}\", \"name\": \"{name}\", \"artccId\": \"{artcc}\", {extra}}}";

    private static DownloadReport Online(string artcc) => new(artcc, null, [], [], [], [], [], [], []);

    private static IEnumerable<IRelayCommand> AllCommands(ScenarioBrowserViewModel vm) =>
        [
            vm.NewCommand,
            vm.DuplicateCommand,
            vm.DeleteCommand,
            vm.ImportCommand,
            vm.SaveCopyCommand,
            vm.RefreshCommand,
            vm.StartWorkingCopyCommand,
            vm.OpenCommand,
            vm.TestInRoomCommand,
            vm.ExportJsonCommand,
            vm.ExportCleanJsonCommand,
            vm.ExportAllUnexportedCommand,
            vm.ResolveServerChangesCommand,
        ];

    private static void Select(ScenarioBrowserViewModel vm, ScenarioBrowserRowViewModel row)
    {
        if (row.Kind == ScenarioRowKind.Server)
        {
            vm.SelectedTab = ScenarioBrowserTab.Server;
            vm.SelectedServerRow = row;
        }
        else
        {
            vm.SelectedTab = ScenarioBrowserTab.Local;
            vm.SelectedLocalRow = row;
        }
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        // A hang guard: a passing run never waits it out, so it is sized by the hang it rules out.
        DateTime deadline = DateTime.UtcNow + HangGuard;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Hung: the condition never held.");
            await Task.Delay(10);
        }
    }

    private void Mirror(string artcc, string id, string name) => _store.ApplyServerBody(artcc, id, Scenario(id, name, artcc));

    private string WriteFile(string name, string text)
    {
        string dir = Path.Combine(_root, "files");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task<ScenarioBrowserViewModel> OpenedViewModel(params string[] artccs)
    {
        ScenarioBrowserViewModel vm = NewViewModel(artccs);
        await _ui.Run(vm.InitializeAsync());
        await _ui.Run(vm.ResyncTask);
        return vm;
    }

    private static DownloadFailure Failure(string id, string name) => new(id, name, "HTTP 500");

    private ScenarioBrowserViewModel NewViewModel(params string[] artccs) => NewViewModel(new FixedArtccs(artccs));

    private ScenarioBrowserViewModel NewViewModel(IArtccAccessSource access)
    {
        var services = new ScenarioBrowserServices(
            _preferences,
            _store,
            access,
            _downloads.Download,
            _prompts,
            new FixedClock(Now),
            new Random(Seed),
            _ui.Post,
            () => _canLoadInRoom,
            (json, name, originId, sidecar) =>
            {
                _roomLoads.Add((json, name, originId));
                _roomSidecars.Add(sidecar);
                return _roomLoadHold?.Invoke() ?? Task.CompletedTask;
            },
            () => _roomHasScenario,
            ScenarioEditorFixture.OfflineConfigs(Path.Combine(_root, "artcc")),
            ScenarioEditorFixture.NoRouteFinding(),
            ScenarioEditorFixture.EchoVideoMaps(),
            new StampProfileStore(Path.Combine(_root, "stamp-profiles")),
            new RouteLibrary(Path.Combine(_root, "routes"))
        );
        var vm = new ScenarioBrowserViewModel(services);
        _viewModels.Add(vm);
        return vm;
    }

    private static EditableArtccs Done(IReadOnlyList<string> ids, ArtccListOrigin origin, string? serverFailure) => new(ids, origin, serverFailure);

    private sealed class FixedArtccs(IReadOnlyList<string> artccs) : IArtccAccessSource
    {
        public Task<IReadOnlyList<string>> GetEditableArtccsAsync(CancellationToken ct) => Task.FromResult(artccs);
    }

    // Answers each read through the given function and counts the reads; reads with the origin, never the legacy member.
    private sealed class OriginArtccs(Func<CancellationToken, Task<EditableArtccs>> read) : IArtccAccessSource
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task<EditableArtccs> GetEditableArtccsWithOriginAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            return read(ct);
        }

        public Task<IReadOnlyList<string>> GetEditableArtccsAsync(CancellationToken ct) =>
            throw new NotSupportedException("the browser reads the list with its origin");
    }

    private sealed class FailingArtccs(string reason) : IArtccAccessSource
    {
        public Task<IReadOnlyList<string>> GetEditableArtccsAsync(CancellationToken ct) =>
            Task.FromException<IReadOnlyList<string>>(new InvalidOperationException(reason));
    }

    // Never answers; a cancel ends the read as the window closing would.
    private sealed class BlockedArtccs : IArtccAccessSource
    {
        public async Task<IReadOnlyList<string>> GetEditableArtccsAsync(CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return [];
        }
    }

    private sealed class StubDownloads
    {
        private readonly ConcurrentQueue<(string Artcc, CancellationToken Ct)> _calls = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _started = new(StringComparer.Ordinal);

        public (string Artcc, CancellationToken Ct)[] Calls => [.. _calls];

        // Completes once a download for the ARTCC has been entered.
        public Task Started(string artcc) => StartedSource(artcc).Task;

        public Func<string, Task<DownloadReport>> Next { get; set; } = artcc => Task.FromResult(Online(artcc));

        public Action<IProgress<DownloadProgress>>? Report { get; set; }

        public Task<DownloadReport> Download(string artcc, IProgress<DownloadProgress> progress, CancellationToken ct)
        {
            _calls.Enqueue((artcc, ct));
            StartedSource(artcc).TrySetResult();
            Report?.Invoke(progress);
            return Next(artcc);
        }

        private TaskCompletionSource StartedSource(string artcc) =>
            _started.GetOrAdd(artcc, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    private sealed class FakePrompts : IScenarioBrowserPrompts
    {
        public bool ConfirmDelete { get; set; }

        public Task<bool>? ConfirmGate { get; set; }

        public List<ScenarioBrowserRowViewModel> DeleteAsked { get; } = [];

        public IReadOnlyList<string> ImportFiles { get; set; } = [];

        public string? SavePath { get; set; }

        public List<string> SaveSuggested { get; } = [];

        public Queue<ImportConflictAnswer> ConflictAnswers { get; } = new();

        public List<ImportConflictQuestion> ConflictsAsked { get; } = [];

        public Task<bool> ConfirmDeleteAsync(ScenarioBrowserRowViewModel row)
        {
            DeleteAsked.Add(row);
            return ConfirmGate ?? Task.FromResult(ConfirmDelete);
        }

        public Task<bool> ConfirmRemoveAircraftAsync(int count) => Task.FromResult(true);

        public Task<IReadOnlyList<string>> PickImportFilesAsync() => Task.FromResult(ImportFiles);

        public Task<string?> PickCompareFileAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickSavePathAsync(string suggestedFileName)
        {
            SaveSuggested.Add(suggestedFileName);
            return Task.FromResult(SavePath);
        }

        public Task<ImportConflictAnswer> AskImportConflictAsync(ImportConflictQuestion question)
        {
            ConflictsAsked.Add(question);
            return Task.FromResult(
                ConflictAnswers.Count > 0 ? ConflictAnswers.Dequeue() : new ImportConflictAnswer(ImportIdChoice.Skip, false, false)
            );
        }

        // The browser alone never asks it: only the editor's UnsavedCopy hook does.
        public Task<UnsavedChangesChoice> AskUnsavedChangesAsync(string scenarioName, UnsavedChangesContext context) =>
            Task.FromResult(UnsavedChangesChoice.Cancel);

        public Task<string?> PickExportPathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<string?> PickExportZipPathAsync(string suggestedFileName) => Task.FromResult<string?>(null);

        public Task<string?> PickExportFolderAsync() => Task.FromResult<string?>(null);

        // Asked only through the editor's replace guard.
        public Task<bool> ConfirmReplaceOpenCopyAsync(string scenarioName) => Task.FromResult(false);

        public bool ConfirmReplaceRunning { get; set; }

        public List<string> ReplaceRunningAsked { get; } = [];

        public Task<bool>? ReplaceRunningGate { get; set; }

        public Task<bool> ConfirmReplaceRunningScenarioAsync(string scenarioName)
        {
            ReplaceRunningAsked.Add(scenarioName);
            return ReplaceRunningGate ?? Task.FromResult(ConfirmReplaceRunning);
        }

        public Task<UnexportedChangesChoice>? UnexportedGate { get; set; }

        public int UnexportedAsked { get; private set; }

        public Task<UnexportedChangesChoice> AskUnexportedChangesAsync(IReadOnlyList<string> names, UnexportedChangesContext context)
        {
            UnexportedAsked++;
            return UnexportedGate ?? Task.FromResult(UnexportedChangesChoice.Leave);
        }

        public Task<UnsavedAndUnexportedChoice> AskUnsavedAndUnexportedAsync(
            string openName,
            IReadOnlyList<string> names,
            UnexportedChangesContext context
        ) => Task.FromResult(UnsavedAndUnexportedChoice.DiscardAndLeave);

        public Queue<ScenarioMergeResult?> MergeAnswers { get; } = new();

        public List<ScenarioMergeRequest> MergeRequests { get; } = [];

        public Task<ScenarioMergeResult?> ShowMergeAsync(ScenarioMergeRequest request)
        {
            MergeRequests.Add(request);
            return Task.FromResult(MergeAnswers.Count > 0 ? MergeAnswers.Dequeue() : null);
        }

        public Task<ScenarioComparePick?> PickCompareAsync(ScenarioComparePickerViewModel picker) =>
            Task.FromException<ScenarioComparePick?>(new NotSupportedException("no Compare in these tests"));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
