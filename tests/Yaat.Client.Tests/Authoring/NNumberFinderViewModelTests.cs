using System.IO.Compression;
using System.Net;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Yaat.Client.Services.Registry;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The N-number finder over the committed Oakland scenario opened in the editor, its store built from the committed
/// registry extract (TestData/Registry) through a stub HTTP handler, so no test reaches the network: the rows near KOAK,
/// a pick that sets the selected aircraft's callsign and types as one undo step, taken callsigns refused, the download
/// prompt when no store exists, an unknown airport and the helicopter filter.
/// </summary>
public sealed class NNumberFinderViewModelTests : IDisposable
{
    private const string OakId = "01HHWYG5C2DCFR09A7S5A0Q0KP";

    // A real Oakland departure of the committed scenario, with a flight plan.
    private const string TargetCallsign = "SWA1822";

    private static readonly string RegistryDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "TestData", "Registry");

    private readonly ScenarioEditorFixture _fx = new();
    private readonly string _dir = YaatPaths.Combine("nnumber-finder-tests", Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _owned = [];

    public NNumberFinderViewModelTests()
    {
        TestVnasData.EnsureInitialized();
        TestVnasData.EnsureAircraftDataInitialized();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (IDisposable owned in _owned)
        {
            owned.Dispose();
        }

        _fx.Dispose();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public async Task BuiltStore_ListsRowsNearOakland_NearestFirst()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        NNumberFinderViewModel finder = await FinderAsync(editor, await BuiltCacheAsync(new StubRegistryHandler()));

        Assert.Equal(NNumberFinderStatus.Ready, finder.Status);
        Assert.Null(finder.AirportMessage);
        NNumberFinderRow row = Assert.Single(finder.Rows, r => r.NNumber == "N6605D");
        Assert.Equal("C172", row.Type);
        Assert.Contains("Alameda", row.RegisteredNear, StringComparison.OrdinalIgnoreCase);
        Assert.All(finder.Rows, r => Assert.InRange(r.DistanceNm, 0, 25));
        Assert.Equal(finder.Rows.Select(r => r.DistanceNm).Order(), finder.Rows.Select(r => r.DistanceNm));
    }

    [Fact]
    public async Task Pick_SetsCallsignAndTypes_InOneUndoStep()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        NNumberFinderViewModel finder = await FinderAsync(editor, await BuiltCacheAsync(new StubRegistryHandler()));
        int index = SelectTarget(editor);
        ScenarioAircraft before = editor.Session!.Document.Scenario.Aircraft[index];
        string beforeType = before.AircraftType;
        string beforePlanType = Assert.IsType<ScenarioFlightPlan>(before.FlightPlan).AircraftType;
        Assert.NotEqual("C172", beforeType);

        finder.SelectedRow = finder.Rows.Single(r => r.NNumber == "N6605D");
        Assert.True(finder.PickCommand.CanExecute(null));
        finder.PickCommand.Execute(null);

        ScenarioAircraft picked = editor.Session!.Document.Scenario.Aircraft[index];
        Assert.Equal("N6605D", picked.AircraftId);
        Assert.Equal("C172", picked.AircraftType);
        // The filed suffix stays: only the designator changes.
        Assert.Equal(NNumberFinderViewModel.WithType(beforePlanType, "C172"), picked.FlightPlan!.AircraftType);
        Assert.StartsWith("C172", picked.FlightPlan!.AircraftType, StringComparison.Ordinal);

        Assert.True(editor.Session!.Undo());

        ScenarioAircraft undone = editor.Session!.Document.Scenario.Aircraft[index];
        Assert.Equal(TargetCallsign, undone.AircraftId);
        Assert.Equal(beforeType, undone.AircraftType);
        Assert.Equal(beforePlanType, undone.FlightPlan!.AircraftType);
    }

    [Fact]
    public async Task Pick_CarriesTheStripPresetsKeyedToTheOldCallsign_InTheSameUndoStep()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        NNumberFinderViewModel finder = await FinderAsync(editor, await BuiltCacheAsync(new StubRegistryHandler()));
        int index = SelectTarget(editor);
        Assert.True(
            editor.Session!.Edit(
                "key a half strip to the callsign",
                s =>
                    s.Aircraft[index].PresetCommands = [
                        new PresetCommand
                        {
                            Id = "P1",
                            Command = "HSD OAK/Local/1 SWA1822",
                            TimeOffset = 0,
                        },
                    ]
            )
        );

        finder.SelectedRow = finder.Rows.Single(r => r.NNumber == "N6605D");
        finder.PickCommand.Execute(null);

        Assert.Equal("N6605D", editor.Session!.Document.Scenario.Aircraft[index].AircraftId);
        Assert.Equal("HSD OAK/Local/1 N6605D", editor.Session!.Document.Scenario.Aircraft[index].PresetCommands[0].Command);

        Assert.True(editor.Session!.Undo());

        Assert.Equal(TargetCallsign, editor.Session!.Document.Scenario.Aircraft[index].AircraftId);
        Assert.Equal("HSD OAK/Local/1 SWA1822", editor.Session!.Document.Scenario.Aircraft[index].PresetCommands[0].Command);
    }

    [Fact]
    public async Task CallsignTakenInOtherCase_IsFlagged_AndRefused()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        NNumberFinderViewModel finder = await FinderAsync(editor, await BuiltCacheAsync(new StubRegistryHandler()));
        int index = SelectTarget(editor);
        int other = (index == 0) ? 1 : 0;
        Assert.True(editor.Session!.Edit("Rename another aircraft", s => s.Aircraft[other].AircraftId = "n6605d"));
        finder.Refresh();

        NNumberFinderRow row = finder.Rows.Single(r => r.NNumber == "N6605D");
        Assert.True(row.IsTaken);
        Assert.Equal(NNumberFinderRow.TakenToolTipText, row.TakenToolTip);
        finder.SelectedRow = row;
        Assert.False(finder.PickCommand.CanExecute(null));

        finder.PickCommand.Execute(null);

        Assert.Equal(TargetCallsign, editor.Session!.Document.Scenario.Aircraft[index].AircraftId);
    }

    [Fact]
    public async Task PickIsDisabled_WithNoSelectedAircraft()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        NNumberFinderViewModel finder = await FinderAsync(editor, await BuiltCacheAsync(new StubRegistryHandler()));
        editor.Aircraft!.Selected = null;

        finder.SelectedRow = finder.Rows.Single(r => r.NNumber == "N6605D");

        Assert.False(finder.PickCommand.CanExecute(null));
    }

    [Fact]
    public async Task NoStore_NeedsDownload_WithTheSizeText()
    {
        var handler = new StubRegistryHandler();
        ScenarioEditorViewModel editor = await OpenOakAsync();
        NNumberFinderViewModel finder = await FinderAsync(editor, NewCache(handler));

        Assert.Equal(NNumberFinderStatus.NeedsDownload, finder.Status);
        Assert.True(finder.DownloadCommand.CanExecute(null));
        long bytes = handler.Registry.Length + handler.PostalCodes.Length;
        Assert.Equal($"Download (about {Math.Round(bytes / 1_048_576.0, MidpointRounding.AwayFromZero):0} MB)", finder.DownloadText);
        Assert.Equal("The FAA aircraft registry has not been downloaded yet.", NNumberFinderViewModel.NoStoreText);
        Assert.Empty(finder.Rows);
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task NoStore_UnknownSize_ShowsDownload()
    {
        var handler = new StubRegistryHandler { UnknownLength = true };
        ScenarioEditorViewModel editor = await OpenOakAsync();
        NNumberFinderViewModel finder = await FinderAsync(editor, NewCache(handler));

        Assert.Equal(NNumberFinderStatus.NeedsDownload, finder.Status);
        Assert.Equal("Download", finder.DownloadText);
    }

    [Fact]
    public async Task UnknownAirport_ShowsTheMessage_AndNoRows()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        Assert.True(editor.Session!.Edit("Unknown airport", s => s.PrimaryAirportId = "ZZZ9"));
        NNumberFinderViewModel finder = await FinderAsync(editor, await BuiltCacheAsync(new StubRegistryHandler()));

        Assert.Contains("ZZZ9", finder.AirportMessage, StringComparison.Ordinal);
        Assert.Empty(finder.Rows);
    }

    [Fact]
    public async Task ExcludeHelicopters_FollowsThePreference_AndTheToggle()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        bool kept = _fx.Preferences.NNumberFinderExcludeHelicopters;
        _fx.Preferences.SetNNumberFinderExcludeHelicopters(true);
        try
        {
            NNumberFinderViewModel finder = await FinderAsync(editor, await BuiltCacheAsync(new StubRegistryHandler()));

            // N2275Q: a rotorcraft registered near Oakland.
            Assert.True(finder.ExcludeHelicopters);
            Assert.DoesNotContain(finder.Rows, r => r.NNumber == "N2275Q");

            finder.ExcludeHelicopters = false;
            await SettleAsync(finder);

            Assert.Contains(finder.Rows, r => r.NNumber == "N2275Q");
        }
        finally
        {
            _fx.Preferences.SetNNumberFinderExcludeHelicopters(kept);
        }
    }

    [Fact]
    public async Task Pick_KeepsTheFiledCountIndicatorAndSuffix_AndUndoRestoresThem()
    {
        ScenarioEditorViewModel editor = await OpenOakAsync();
        NNumberFinderViewModel finder = await FinderAsync(editor, await BuiltCacheAsync(new StubRegistryHandler()));
        int index = SelectTarget(editor);
        Assert.True(editor.Session!.Edit("File A320/L", s => s.Aircraft[index].FlightPlan!.AircraftType = "A320/L"));
        finder.SelectedRow = finder.Rows.Single(r => r.NNumber == "N6605D");

        finder.PickCommand.Execute(null);

        Assert.Equal("C172/L", editor.Session!.Document.Scenario.Aircraft[index].FlightPlan!.AircraftType);
        Assert.True(editor.Session!.Undo());
        Assert.Equal("A320/L", editor.Session!.Document.Scenario.Aircraft[index].FlightPlan!.AircraftType);
    }

    [Theory]
    [InlineData("A320/L", "C172/L")]
    [InlineData("H/B744/L", "C172/L")]
    [InlineData("2H/B744/L", "2/C172/L")]
    [InlineData("H/A306", "C172")]
    [InlineData("B738", "C172")]
    public void WithType_KeepsTheCountAndSuffix_AndDropsTheOldWeightIndicator(string filed, string expected) =>
        Assert.Equal(expected, NNumberFinderViewModel.WithType(filed, "C172"));

    [Fact]
    public async Task CancelOfAJoinedRebuild_ShowsTheStoreOnceTheOtherWindowsBuildLands()
    {
        var handler = new StubRegistryHandler();
        NNumberStoreCache cache = NewCache(handler);
        ScenarioEditorViewModel editor = await OpenOakAsync();
        NNumberFinderViewModel first = await FinderAsync(editor, cache);
        NNumberFinderViewModel second = await FinderAsync(editor, cache);
        handler.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        first.DownloadCommand.Execute(null);
        await handler.Held.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        second.DownloadCommand.Execute(null);
        second.CancelCommand.Execute(null);
        while (second.Status == NNumberFinderStatus.Building)
        {
            await _fx.Ui.WaitForPending(1);
            _fx.Ui.Drain();
        }

        Assert.Equal(NNumberFinderStatus.NeedsDownload, second.Status);

        handler.Hold.SetResult();
        await SettleAsync(first);
        await SettleAsync(second);

        Assert.Equal(NNumberFinderStatus.Ready, first.Status);
        Assert.Equal(NNumberFinderStatus.Ready, second.Status);
        Assert.Contains(second.Rows, r => r.NNumber == "N6605D");
    }

    [Fact]
    public async Task CancelHandledAfterTheOtherWindowsBuildLanded_StillOpensTheStore()
    {
        var handler = new StubRegistryHandler();
        NNumberStoreCache cache = NewCache(handler);
        ScenarioEditorViewModel editor = await OpenOakAsync();
        NNumberFinderViewModel first = await FinderAsync(editor, cache);
        NNumberFinderViewModel second = await FinderAsync(editor, cache);
        handler.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.DownloadCommand.Execute(null);
        await handler.Held.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Task<NNumberStore> running = cache.RunningRebuild ?? throw new InvalidOperationException("No rebuild is running.");
        second.DownloadCommand.Execute(null);
        _fx.Ui.Drain();

        // While the hold blocks the first request no report is made, so the one post that arrives is the second's cancel.
        second.CancelCommand.Execute(null);
        await _fx.Ui.WaitForPending(1);
        handler.Hold.SetResult();
        await running.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Null(cache.RunningRebuild);
        _fx.Ui.Drain();
        await SettleAsync(second);
        await SettleAsync(first);

        Assert.Equal(NNumberFinderStatus.Ready, second.Status);
        Assert.Contains(second.Rows, r => r.NNumber == "N6605D");
    }

    [Fact]
    public async Task DisposeMidRebuild_CancelsTheRebuildItStarted_AndLeavesNoStore()
    {
        var handler = new StubRegistryHandler();
        NNumberStoreCache cache = NewCache(handler);
        ScenarioEditorViewModel editor = await OpenOakAsync();
        NNumberFinderViewModel finder = await FinderAsync(editor, cache);
        handler.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        finder.DownloadCommand.Execute(null);
        await handler.Held.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Task<NNumberStore> running = cache.RunningRebuild ?? throw new InvalidOperationException("No rebuild is running.");

        finder.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(30), Ct));

        Assert.Equal(NNumberStoreStatus.Missing, cache.GetState().Status);
        Assert.False(Directory.Exists(_dir) && Directory.EnumerateFiles(_dir).Any());
    }

    [Fact]
    public async Task StaleStore_ShowsItsAgeInWholeDays_AndRebuild()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero));
        NNumberStoreCache cache = await BuiltCacheAsync(new StubRegistryHandler(), clock);
        clock.Advance(TimeSpan.FromDays(31.9));
        ScenarioEditorViewModel editor = await OpenOakAsync();

        NNumberFinderViewModel finder = await FinderAsync(editor, cache);

        Assert.Equal("Registry data is 31 days old.", finder.StaleText);
        Assert.True(finder.ShowsStale);
        Assert.True(finder.DownloadCommand.CanExecute(null));
        Assert.Contains(finder.Rows, r => r.NNumber == "N6605D");
    }

    [Fact]
    public async Task FailedRebuild_ShowsTheMessageAndTryAgain_AndKeepsTheRows()
    {
        var handler = new StubRegistryHandler();
        NNumberStoreCache cache = await BuiltCacheAsync(handler);
        ScenarioEditorViewModel editor = await OpenOakAsync();
        NNumberFinderViewModel finder = await FinderAsync(editor, cache);
        handler.Status = HttpStatusCode.InternalServerError;

        finder.DownloadCommand.Execute(null);
        await SettleAsync(finder);

        Assert.Equal(NNumberFinderStatus.Failed, finder.Status);
        Assert.True(finder.ShowsFailure);
        Assert.StartsWith("Download failed: ", finder.FailureText, StringComparison.Ordinal);
        Assert.Contains("500", finder.FailureText, StringComparison.Ordinal);
        Assert.True(finder.DownloadCommand.CanExecute(null));
        Assert.Contains(finder.Rows, r => r.NNumber == "N6605D");
    }

    private async Task<ScenarioEditorViewModel> OpenOakAsync()
    {
        _fx.Store.CreateLocalScenario(ScenarioEditorFixture.Zoa, File.ReadAllText(SimTestData("issue153-s2-oak-5-2-scenario.json")), OakId);
        (_, ScenarioEditorViewModel editor) = await _fx.OpenEditorOn(OakId);
        return editor;
    }

    private async Task<NNumberFinderViewModel> FinderAsync(ScenarioEditorViewModel editor, NNumberStoreCache cache)
    {
        NNumberFinderViewModel finder = editor.CreateNNumberFinder(cache) ?? throw new InvalidOperationException("No copy is open.");
        _owned.Insert(0, finder);
        await SettleAsync(finder);
        return finder;
    }

    // Runs the posted results until no load, query or size request is pending.
    private async Task SettleAsync(NNumberFinderViewModel finder)
    {
        Task pending;
        do
        {
            pending = finder.Pending;
            await _fx.Ui.Run(pending);
        } while (!ReferenceEquals(pending, finder.Pending));
    }

    private static int SelectTarget(ScenarioEditorViewModel editor)
    {
        ScenarioAircraftViewModel aircraft = editor.Aircraft!;
        aircraft.Selected = aircraft.Rows.Single(r => r.Callsign == TargetCallsign);
        return aircraft.SelectedForStamp()!.Value.Index;
    }

    private async Task<NNumberStoreCache> BuiltCacheAsync(StubRegistryHandler handler, TimeProvider? clock = null)
    {
        NNumberStoreCache cache = NewCache(handler, clock);
        await cache.RebuildAsync(null, Ct);
        return cache;
    }

    private NNumberStoreCache NewCache(StubRegistryHandler handler, TimeProvider? clock = null)
    {
        var cache = new NNumberStoreCache(Path.Combine(_dir, "nnumber.sqlite"), clock ?? TimeProvider.System, new NNumberRegistryDownloader(handler));
        _owned.Add(cache);
        return cache;
    }

    private static string SimTestData(string name) =>
        Path.Combine(TestRepo.Root("the Oakland scenario"), "tests", "Yaat.Sim.Tests", "TestData", name);

    private static byte[] Zip(params string[] fileNames)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string name in fileNames)
            {
                zip.CreateEntryFromFile(Path.Combine(RegistryDir, name), name);
            }
        }

        return buffer.ToArray();
    }

    /// <summary>Serves the two zips built from the committed extract by URL and counts the requests.</summary>
    private sealed class StubRegistryHandler : HttpMessageHandler
    {
        private int _requests;

        public byte[] Registry { get; } = Zip("MASTER.txt", "ACFTREF.txt");

        public byte[] PostalCodes { get; } = Zip("US.txt");

        public bool UnknownLength { get; init; }

        public int RequestCount => Volatile.Read(ref _requests);

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        /// <summary>Gets or sets a gate each request waits on while set.</summary>
        public TaskCompletionSource? Hold { get; set; }

        /// <summary>Gets a signal set when a request starts waiting on the hold.</summary>
        public TaskCompletionSource Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Gets a signal set when a request's wait on the hold is cancelled.</summary>
        public TaskCompletionSource HoldCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            if (Hold is { } hold)
            {
                Held.TrySetResult();
                try
                {
                    await hold.Task.WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    HoldCancelled.TrySetResult();
                    throw;
                }
            }

            if (Status != HttpStatusCode.OK)
            {
                return new HttpResponseMessage(Status);
            }

            byte[] body = request.RequestUri!.AbsoluteUri switch
            {
                NNumberRegistryDownloader.RegistryUrl => Registry,
                NNumberRegistryDownloader.PostalCodeUrl => PostalCodes,
                _ => throw new InvalidOperationException($"No stub body for {request.RequestUri}."),
            };
            HttpContent content = UnknownLength ? new StreamContent(new UnknownLengthStream(body)) : new ByteArrayContent(body);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
    }

    /// <summary>A body whose length the client cannot read ahead, as a server that sends no Content-Length gives.</summary>
    private sealed class UnknownLengthStream(byte[] body) : MemoryStream(body)
    {
        public override bool CanSeek => false;
    }
}
