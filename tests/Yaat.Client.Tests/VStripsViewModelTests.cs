using System.Reflection;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Tests;

/// <summary>
/// Unit coverage for <see cref="VStripsViewModel"/> reconciliation logic. All tests
/// drive state synchronously by calling <see cref="VStripsViewModel.ApplyBayConfig"/>,
/// <see cref="VStripsViewModel.ReconcileItems"/>, and
/// <see cref="VStripsViewModel.ReconcileFullState"/> directly, avoiding the Avalonia
/// dispatcher; the tests that reach <see cref="VStripsViewModel.SetConnected"/> (whose
/// disconnect path checks UI-thread access) run on the headless UI thread as
/// <c>[AvaloniaFact]</c>. Command-emitting helpers use a capture delegate to assert the exact
/// canonical strings the VM would send to the server.
/// </summary>
public class VStripsViewModelTests
{
    // ── Helpers ──────────────────────────────────────────────────

    private static ServerConnection FakeConnection() => new();

    private static (VStripsViewModel Vm, List<(string Callsign, string Command)> Captured) MakeVm()
    {
        var captured = new List<(string, string)>();
        var vm = new VStripsViewModel(
            FakeConnection(),
            sendCommand: (cs, cmd, _) =>
            {
                captured.Add((cs, cmd));
                return Task.CompletedTask;
            },
            getUserInitials: null
        );
        return (vm, captured);
    }

    private static FlightStripsConfigDto SimpleConfig() =>
        new(
            FacilityId: "FAC1",
            FacilityName: "Fresno ATCT",
            Bays: [new StripBayConfigDto("bay-gnd", "GROUND", 2, "FAC1"), new StripBayConfigDto("bay-loc", "LOCAL", 2, "FAC1")],
            SeparatorsLocked: false,
            UnderlyingAirports: [],
            EnableArrivalStrips: true,
            EnableSeparateArrDepPrinters: true
        );

    private static StripItemDto FullStrip(string id, string callsign) =>
        new(id, callsign, IsDisconnected: false, StripItemType.DepartureStrip, IsOffset: false, FieldValues: [callsign, "", "B738/L"]);

    private static StripItemDto ArrivalStrip(string id, string callsign) =>
        new(id, callsign, IsDisconnected: false, StripItemType.ArrivalStrip, IsOffset: false, FieldValues: [callsign, "", "B738/L"]);

    private static StripItemDto HalfStrip(string id, string firstLine) =>
        new(id, AircraftId: null, IsDisconnected: false, StripItemType.HalfStripLeft, IsOffset: false, FieldValues: [firstLine]);

    private static StripItemDto Separator(string id, StripItemType style) =>
        new(id, AircraftId: null, IsDisconnected: false, style, IsOffset: false, FieldValues: [""]);

    private static StripItemDto BlankStrip(string id) =>
        new(id, AircraftId: null, IsDisconnected: false, StripItemType.BlankStrip, IsOffset: false, FieldValues: []);

    private static FlightStripsStateDto State(string[]? printer = null, params (string BayId, string[][] Racks)[] bays) =>
        StateWithSortedRacks(printer ?? [], [], bays);

    private static FlightStripsStateDto StateWithSortedRacks(
        string[] printer,
        Dictionary<string, int[]> autoSortedRacks,
        params (string BayId, string[][] Racks)[] bays
    ) =>
        new(
            PrinterItems: printer,
            BayItems: [.. bays.Select(b => new StripBayContentsDto(b.BayId, b.Racks))],
            NewItemInPrinter: false,
            NewItemInArrivalPrinter: false,
            NewItemInBayId: null,
            ItemMovedOrCreatedBySessionId: null,
            AutoSortedRacks: autoSortedRacks
        );

    // Workaround: ApplyBayConfig posts to the Avalonia dispatcher. Tests that
    // don't have Avalonia initialized must use the synchronous ReconcileItems /
    // ReconcileFullState paths directly — ApplyBayConfig is exercised through
    // a dedicated Avalonia-aware harness in the view-level tests.
    private static void SeedBays(VStripsViewModel vm, FlightStripsConfigDto config)
    {
        // Use reflection to bypass the dispatcher hop in tests so the VM is in
        // a usable state without a real UI thread. This mirrors the pattern
        // used in other client VM unit tests for observable-collection setup.
        FieldInfo baysField = typeof(VStripsViewModel).GetField(
            "_baysById",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
        )!;
        var baysDict = (Dictionary<string, StripBayViewModel>)baysField.GetValue(vm)!;

        foreach (StripBayConfigDto bayDto in config.Bays)
        {
            var bayVm = new StripBayViewModel(bayDto);
            vm.Bays.Add(bayVm);
            baysDict[bayDto.Id] = bayVm;
        }

        vm.FacilityId = config.FacilityId;
        vm.FacilityName = config.FacilityName;
        vm.SeparatorsLocked = config.SeparatorsLocked;

        // Mirror ApplyBayConfig's facility-airport capture so the METAR filter
        // (RebuildMetars) has the same scope it would in production.
        FieldInfo airportsField = typeof(VStripsViewModel).GetField(
            "_facilityAirports",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
        )!;
        airportsField.SetValue(vm, config.UnderlyingAirports);
    }

    // ── ReconcileItems ───────────────────────────────────────────

    [Fact]
    public void ReconcileItems_CreatesNewViewModelsForUnknownIds()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        vm.ReconcileItems([FullStrip("S1", "UAL100"), FullStrip("S2", "UAL200")]);

        Assert.Equal(2, vm.ItemsByIdForTests.Count);
        Assert.Equal("UAL100", vm.ItemsByIdForTests["S1"].AircraftId);
        Assert.Equal("UAL200", vm.ItemsByIdForTests["S2"].AircraftId);
    }

    [Fact]
    public void ReconcileItems_UpdatesExistingInstanceInPlace()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        vm.ReconcileItems([FullStrip("S1", "UAL100")]);
        StripItemViewModel original = vm.ItemsByIdForTests["S1"];

        // Server writes annotation box 10 at FieldValues[box+9] = [10] per
        // StripMutations.SetAnnotationBox — FieldValues[9] is route/remarks,
        // NOT box 10. The VM's Annotation10 reads Field(10).
        string[] fieldsUpdated = new string[19];
        for (int i = 0; i < 19; i++)
        {
            fieldsUpdated[i] = "";
        }
        fieldsUpdated[0] = "UAL100";
        fieldsUpdated[10] = "RV"; // annotation box 10

        vm.ReconcileItems([new StripItemDto("S1", "UAL100", false, StripItemType.DepartureStrip, false, fieldsUpdated)]);

        // Same instance, updated fields — bindings stay stable.
        Assert.Same(original, vm.ItemsByIdForTests["S1"]);
        Assert.Equal("RV", original.Annotation10);
    }

    /// <summary>
    /// A strip's pen ink arrives as the vNAS Annotations bytes on the item DTO; an update that carries new ink reaches
    /// the same item view model and raises its change, so the overlay redraws.
    /// </summary>
    [Fact]
    public void ReconcileItems_CarriesTheInk_AndRaisesItsChange()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        vm.ReconcileItems([FullStrip("S1", "UAL100")]);
        StripItemViewModel item = vm.ItemsByIdForTests["S1"];
        Assert.Null(item.Annotations);
        var raised = new List<string?>();
        item.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        byte[] ink = [1, 2, 3];

        vm.ReconcileItems([FullStrip("S1", "UAL100") with { Annotations = ink }]);

        Assert.Same(item, vm.ItemsByIdForTests["S1"]);
        Assert.Equal(ink, item.Annotations);
        Assert.Contains(nameof(StripItemViewModel.Annotations), raised);
    }

    // ── ReconcileFullState ───────────────────────────────────────

    [Fact]
    public void ReconcileFullState_PlacesItemsInCorrectRacks()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());

        vm.ReconcileItems([FullStrip("S1", "UAL100"), FullStrip("S2", "UAL200")]);
        vm.ReconcileFullState(
            State(
                null,
                (
                    "bay-gnd",
                    [
                        ["S1", "S2"],
                        [],
                    ]
                ),
                (
                    "bay-loc",
                    [
                        [],
                        [],
                    ]
                )
            )
        );

        StripBayViewModel groundBay = vm.Bays.Single(b => b.BayId == "bay-gnd");
        Assert.Equal(2, groundBay.Racks[0].Strips.Count);
        Assert.Equal("S1", groundBay.Racks[0].Strips[0].Id);
        Assert.Equal("S2", groundBay.Racks[0].Strips[1].Id);
        Assert.Empty(groundBay.Racks[1].Strips);
    }

    [Fact]
    public void ReconcileFullState_DropsStaleItems()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());

        vm.ReconcileItems([FullStrip("S1", "UAL100"), FullStrip("S2", "UAL200")]);
        // S2 is no longer referenced anywhere.
        vm.ReconcileFullState(
            State(
                null,
                (
                    "bay-gnd",
                    [
                        ["S1"],
                        [],
                    ]
                )
            )
        );

        Assert.True(vm.ItemsByIdForTests.ContainsKey("S1"));
        Assert.False(vm.ItemsByIdForTests.ContainsKey("S2"));
    }

    [Fact]
    public void ReconcileFullState_HasNewItemFlaggedForTargetBay()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([FullStrip("S1", "UAL100")]);

        var state = new FlightStripsStateDto(
            PrinterItems: [],
            BayItems:
            [
                new StripBayContentsDto(
                    "bay-gnd",
                    [
                        ["S1"],
                        [],
                    ]
                ),
                new StripBayContentsDto(
                    "bay-loc",
                    [
                        [],
                        [],
                    ]
                ),
            ],
            NewItemInPrinter: false,
            NewItemInArrivalPrinter: false,
            NewItemInBayId: "bay-gnd",
            ItemMovedOrCreatedBySessionId: null,
            AutoSortedRacks: []
        );
        vm.ReconcileFullState(state);

        Assert.True(vm.Bays.Single(b => b.BayId == "bay-gnd").HasNewItem);
        Assert.False(vm.Bays.Single(b => b.BayId == "bay-loc").HasNewItem);
    }

    [Fact]
    public void ReconcileFullState_AutoSortedRacks_FlagsTheRacksAtThoseRows_AndClearsWhenDropped()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([FullStrip("S1", "UAL100"), FullStrip("S2", "UAL200")]);
        (string, string[][])[] bays =
        [
            (
                "bay-gnd",
                [
                    ["S1"],
                    ["S2"],
                ]
            ),
            (
                "bay-loc",
                [
                    [],
                    [],
                ]
            ),
        ];

        vm.ReconcileFullState(StateWithSortedRacks([], new Dictionary<string, int[]> { ["bay-gnd"] = [1] }, bays));

        StripBayViewModel ground = vm.Bays.Single(b => b.BayId == "bay-gnd");
        StripBayViewModel local = vm.Bays.Single(b => b.BayId == "bay-loc");
        Assert.False(ground.Racks[0].IsAutoSorted);
        Assert.True(ground.Racks[1].IsAutoSorted);
        Assert.All(local.Racks, r => Assert.False(r.IsAutoSorted));

        vm.ReconcileFullState(StateWithSortedRacks([], [], bays));

        Assert.All(ground.Racks, r => Assert.False(r.IsAutoSorted));
    }

    [Fact]
    public void ReconcileFullState_PrinterItems_PopulatePrinterQueue()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());

        vm.ReconcileItems([FullStrip("S1", "UAL100")]);
        vm.ReconcileFullState(State(printer: ["S1"]));

        Assert.Single(vm.Printer.Queue);
        Assert.Equal("S1", vm.Printer.Queue[0].Id);
    }

    [AvaloniaFact]
    public void ConnectionLost_ClearsPrinterCarousels()
    {
        // The reset paths used to clear only the aggregate Printer.Queue,
        // leaving the departure/arrival carousels — and the header badge
        // counts derived from them — showing stale strips until the next
        // broadcast reconciled them.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        vm.SetConnected(true);
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([FullStrip("S1", "UAL100"), ArrivalStrip("S2", "UAL200")]);
        vm.ReconcileFullState(State(printer: ["S1", "S2"]));
        Assert.Single(vm.Printer.DepartureQueue);
        Assert.Single(vm.Printer.ArrivalQueue);
        Assert.True(vm.Printer.HasQueuedStrips);

        vm.SetConnected(false);

        Assert.Empty(vm.Printer.Queue);
        Assert.Empty(vm.Printer.DepartureQueue);
        Assert.Empty(vm.Printer.ArrivalQueue);
        Assert.False(vm.Printer.HasQueuedStrips);
        Assert.Equal("0/0", vm.Printer.DepartureCounter);
        Assert.Equal("0/0", vm.Printer.ArrivalCounter);
    }

    // ── Command dispatch (canonical wire format) ─────────────────

    [Fact]
    public async Task MoveStripAsync_FullStrip_EmitsStripCanonical()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([FullStrip("S1", "UAL100")]);

        await vm.MoveStripAsync(vm.ItemsByIdForTests["S1"], vm.Bays.Single(b => b.BayId == "bay-loc"), rack: 1, index: 2);

        (string Callsign, string Command) entry = Assert.Single(captured);
        // UI dispatches by strip id, not callsign — keeps scanned copies
        // (which share a callsign with the original) addressable.
        Assert.Equal("", entry.Callsign);
        // Wire is slash-compound 1-based: rack 1 → "2", index 2 → "3".
        Assert.Equal("STRIP S1 FAC1/LOCAL/2/3", entry.Command);
    }

    [Fact]
    public async Task MoveStripAsync_IntoAutoSortedRack_LandsWhereTheSortPutsIt()
    {
        // Storage order is bottom-up; top-down the sorted rack reads N123AB, AAL200, UAL100. DAL300 dropped at the
        // bottom slot belongs between AAL200 and UAL100.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([FullStrip("UAL", "UAL100"), FullStrip("AAL", "AAL200"), FullStrip("N", "N123AB"), FullStrip("DAL", "DAL300")]);
        vm.ReconcileFullState(
            StateWithSortedRacks(
                [],
                new Dictionary<string, int[]> { ["bay-gnd"] = [0] },
                (
                    "bay-gnd",
                    [
                        ["UAL", "AAL", "N"],
                        [],
                    ]
                ),
                (
                    "bay-loc",
                    [
                        ["DAL"],
                        [],
                    ]
                )
            )
        );
        StripBayViewModel ground = vm.Bays.Single(b => b.BayId == "bay-gnd");

        await vm.MoveStripAsync(vm.ItemsByIdForTests["DAL"], ground, rack: 0, index: 0);

        string[] sortedBottomUp = ["UAL", "DAL", "AAL", "N"];
        Assert.Equal(sortedBottomUp, ground.Racks[0].Strips.Select(s => s.Id));
    }

    [Fact]
    public async Task MoveStripAsync_IntoUnsortedRack_LandsAtTheDroppedSlot()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([FullStrip("UAL", "UAL100"), FullStrip("AAL", "AAL200"), FullStrip("N", "N123AB"), FullStrip("DAL", "DAL300")]);
        vm.ReconcileFullState(
            State(
                null,
                (
                    "bay-gnd",
                    [
                        ["UAL", "AAL", "N"],
                        [],
                    ]
                ),
                (
                    "bay-loc",
                    [
                        ["DAL"],
                        [],
                    ]
                )
            )
        );
        StripBayViewModel ground = vm.Bays.Single(b => b.BayId == "bay-gnd");

        await vm.MoveStripAsync(vm.ItemsByIdForTests["DAL"], ground, rack: 0, index: 0);

        string[] droppedAtBottom = ["DAL", "UAL", "AAL", "N"];
        Assert.Equal(droppedAtBottom, ground.Racks[0].Strips.Select(s => s.Id));
    }

    [Fact]
    public async Task MoveAllToBay_Departure_MovesOnlyDepartureStripsById()
    {
        // Issue #278 — "Move All to Bay" in the Departure Printer section must
        // move only the departure strips, addressing each by id (not the bare
        // callsign form, which would mis-target an arrival's ARRIVAL_ id and
        // spawn a phantom server-side).
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.SelectedBay = vm.Bays.Single(b => b.BayId == "bay-gnd");
        vm.ReconcileItems([FullStrip("STRIP_UAL100", "UAL100"), ArrivalStrip("ARRIVAL_DAL200", "DAL200")]);
        vm.ReconcileFullState(State(printer: ["STRIP_UAL100", "ARRIVAL_DAL200"]));

        await vm.MoveAllPrinterStripsToBayAsync(PrinterQueueKind.Departure);

        (string Callsign, string Command) entry = Assert.Single(captured);
        Assert.Equal("", entry.Callsign);
        Assert.Equal("STRIP STRIP_UAL100 FAC1/GROUND/1", entry.Command);
    }

    [Fact]
    public async Task MoveAllToBay_Arrival_MovesOnlyArrivalStripsById()
    {
        // Issue #278 — the Arrival Printer section's "Move All to Bay" moves only
        // arrival strips, addressed by their ARRIVAL_ id so the server recognizes
        // and relocates them (no departure strips swept, no phantom).
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.SelectedBay = vm.Bays.Single(b => b.BayId == "bay-gnd");
        vm.ReconcileItems([FullStrip("STRIP_UAL100", "UAL100"), ArrivalStrip("ARRIVAL_DAL200", "DAL200")]);
        vm.ReconcileFullState(State(printer: ["STRIP_UAL100", "ARRIVAL_DAL200"]));

        await vm.MoveAllPrinterStripsToBayAsync(PrinterQueueKind.Arrival);

        (string Callsign, string Command) entry = Assert.Single(captured);
        Assert.Equal("", entry.Callsign);
        Assert.Equal("STRIP ARRIVAL_DAL200 FAC1/GROUND/1", entry.Command);
    }

    [Fact]
    public async Task MoveStripAsync_DropOnOwnIdx_EmitsNothing()
    {
        // User drops the strip back on its own slot — remove-then-insert is a
        // no-op, so the canonical dispatch is suppressed. Without the no-op
        // guard, the terminal buffer + command log would echo a redundant
        // STRIP that the server silently rewinds. Covers the "drop on own
        // position" branch of IsNoOpMove.
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([FullStrip("S1", "UAL100")]);
        vm.ReconcileFullState(
            State(
                null,
                (
                    "bay-gnd",
                    [
                        ["S1"],
                        [],
                    ]
                )
            )
        );

        await vm.MoveStripAsync(vm.ItemsByIdForTests["S1"], vm.Bays.Single(b => b.BayId == "bay-gnd"), rack: 0, index: 0);

        Assert.Empty(captured);
    }

    [Fact]
    public async Task MoveStripAsync_TopmostStripDroppedOnOwnIdx_EmitsNothing()
    {
        // Regression for the bug that motivated the source-hiding refactor:
        // dragging the topmost strip, ComputeDropIndex formerly returned
        // count (append-above-self) which slipped past the first no-op check
        // because strips[count] doesn't exist. With hiding + visual-idx math,
        // target == fromIdx (== count - 1) and the existing no-op guard fires.
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([FullStrip("S1", "UAL100"), FullStrip("S2", "UAL200"), FullStrip("S3", "UAL300")]);
        vm.ReconcileFullState(
            State(
                null,
                (
                    "bay-gnd",
                    [
                        ["S1", "S2", "S3"],
                        [],
                    ]
                )
            )
        );

        // S3 is topmost (model idx 2). Drop back on its own slot.
        await vm.MoveStripAsync(vm.ItemsByIdForTests["S3"], vm.Bays.Single(b => b.BayId == "bay-gnd"), rack: 0, index: 2);

        Assert.Empty(captured);
    }

    [Fact]
    public async Task MoveStripAsync_DropOneIdxUp_EmitsCanonical()
    {
        // Dropping one slot above the source in the same rack is NOT a no-op —
        // server does remove-then-insert, and with the source at fromIdx=1 in
        // a 3-strip rack, target=2 produces [A, C, B, D] (different from
        // original [A, B, C, D]). An earlier iteration of the no-op guard
        // included this as a no-op and suppressed a real move; this test
        // locks in the correct "emit" behavior.
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([FullStrip("S1", "UAL100"), FullStrip("S2", "UAL200"), FullStrip("S3", "UAL300"), FullStrip("S4", "UAL400")]);
        vm.ReconcileFullState(
            State(
                null,
                (
                    "bay-gnd",
                    [
                        ["S1", "S2", "S3", "S4"],
                        [],
                    ]
                )
            )
        );

        // S2 is at model idx 1; target idx 2 reorders to [S1, S3, S2, S4] server-side.
        await vm.MoveStripAsync(vm.ItemsByIdForTests["S2"], vm.Bays.Single(b => b.BayId == "bay-gnd"), rack: 0, index: 2);

        (string Callsign, string Command) entry = Assert.Single(captured);
        Assert.Equal("STRIP S2 FAC1/GROUND/1/3", entry.Command);
    }

    [Fact]
    public async Task MoveStripAsync_DifferentBay_EmitsCanonical()
    {
        // Cross-bay drags never qualify as no-op, even if the target idx
        // matches the source idx — the destination bay/rack is different, so
        // the strip moves. Pairs with the own-idx test above to confirm the
        // no-op guard keys on bay + rack, not just index.
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([FullStrip("S1", "UAL100")]);
        vm.ReconcileFullState(
            State(
                null,
                (
                    "bay-gnd",
                    [
                        ["S1"],
                        [],
                    ]
                )
            )
        );

        await vm.MoveStripAsync(vm.ItemsByIdForTests["S1"], vm.Bays.Single(b => b.BayId == "bay-loc"), rack: 0, index: 0);

        Assert.Single(captured);
    }

    [Fact]
    public async Task MoveStripAsync_NullIndex_AlwaysEmits()
    {
        // null index = "append to the tail of the rack" on the wire. Server
        // decides placement, so the client can't short-circuit even if the
        // strip is already in the target rack. Dispatch always fires.
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([FullStrip("S1", "UAL100")]);
        vm.ReconcileFullState(
            State(
                null,
                (
                    "bay-gnd",
                    [
                        ["S1"],
                        [],
                    ]
                )
            )
        );

        await vm.MoveStripAsync(vm.ItemsByIdForTests["S1"], vm.Bays.Single(b => b.BayId == "bay-gnd"), rack: 0, index: null);

        (string Callsign, string Command) entry = Assert.Single(captured);
        // Wire drops the trailing /index token; UI prefixes the strip id.
        Assert.Equal("STRIP S1 FAC1/GROUND/1", entry.Command);
    }

    [Fact]
    public async Task MoveStripAsync_HalfStrip_EmitsHsmWithStripId()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([HalfStrip("H1", "NORDO")]);

        await vm.MoveStripAsync(vm.ItemsByIdForTests["H1"], vm.Bays.Single(b => b.BayId == "bay-loc"), 0, 0);

        (string Callsign, string Command) entry = Assert.Single(captured);
        Assert.Equal("", entry.Callsign);
        // HSM addresses the half-strip by id (not first-line text) so two
        // half-strips with duplicate first-line cells stay distinguishable.
        // 1-based wire: rack 0 → "1", index 0 → "1".
        Assert.Equal("HSM H1 FAC1/LOCAL/1/1", entry.Command);
    }

    [Fact]
    public async Task MoveStripAsync_Blank_EmitsOneBlankMoveAndShowsItOnceInTheTarget()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([BlankStrip("BLANK_1"), FullStrip("S1", "UAL100")]);
        vm.ReconcileFullState(
            State(
                null,
                (
                    "bay-gnd",
                    [
                        ["BLANK_1"],
                        [],
                    ]
                ),
                (
                    "bay-loc",
                    [
                        [],
                        ["S1"],
                    ]
                )
            )
        );
        StripBayViewModel local = vm.Bays.Single(b => b.BayId == "bay-loc");

        await vm.MoveStripAsync(vm.ItemsByIdForTests["BLANK_1"], local, rack: 1, index: 0);

        (string Callsign, string Command) entry = Assert.Single(captured);
        Assert.Equal("", entry.Callsign);
        Assert.Equal("BLANKM BLANK_1 FAC1/LOCAL/2/1", entry.Command);
        Assert.Single(vm.Bays.SelectMany(b => b.Racks).SelectMany(r => r.Strips), s => s.Id == "BLANK_1");
        Assert.Equal(["BLANK_1", "S1"], local.Racks[1].Strips.Select(s => s.Id));
    }

    [Fact]
    public async Task MoveStripAsync_BlankWithNullIndex_SendsNoIndexAndLandsAtTheTail()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([BlankStrip("BLANK_1"), FullStrip("S1", "UAL100")]);
        vm.ReconcileFullState(
            State(
                ["BLANK_1"],
                (
                    "bay-loc",
                    [
                        ["S1"],
                        [],
                    ]
                )
            )
        );
        StripBayViewModel local = vm.Bays.Single(b => b.BayId == "bay-loc");

        await vm.MoveStripAsync(vm.ItemsByIdForTests["BLANK_1"], local, rack: 0, index: null);

        Assert.Equal("BLANKM BLANK_1 FAC1/LOCAL/1", Assert.Single(captured).Command);
        Assert.Empty(vm.Printer.Queue);
        Assert.Equal(["S1", "BLANK_1"], local.Racks[0].Strips.Select(s => s.Id));
    }

    [Fact]
    public async Task DeleteStripAsync_FullStrip_EmitsStripdById()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([FullStrip("S1", "UAL100")]);

        await vm.DeleteStripAsync(vm.ItemsByIdForTests["S1"]);

        (string Callsign, string Command) entry = Assert.Single(captured);
        // STRIPD addresses by strip id so a scanned copy
        // <c>STRIP_{callsign}_{shortGuid}</c> can be removed without
        // hitting the original.
        Assert.Equal("", entry.Callsign);
        Assert.Equal("STRIPD S1", entry.Command);
    }

    [Fact]
    public async Task ToggleOffsetAsync_FullStrip_EmitsStripoById()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([FullStrip("S1", "UAL100")]);

        await vm.ToggleOffsetAsync(vm.ItemsByIdForTests["S1"]);

        Assert.Equal(("", "STRIPO S1"), captured[0]);
    }

    [Fact]
    public async Task AnnotateAsync_EmitsAnByStripId()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([FullStrip("S1", "UAL100")]);

        await vm.AnnotateAsync(vm.ItemsByIdForTests["S1"], "3", "RV");

        Assert.Equal(("", "AN S1 3 RV"), captured[0]);
    }

    [Fact]
    public async Task AnnotateAsync_Box8a_EmitsVerbatim()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.ReconcileItems([FullStrip("S1", "UAL100")]);

        await vm.AnnotateAsync(vm.ItemsByIdForTests["S1"], "8a", "ENR");

        Assert.Equal(("", "AN S1 8a ENR"), captured[0]);
    }

    [Fact]
    public async Task CreateSeparatorAsync_WhenLocked_DoesNothing()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());
        vm.SeparatorsLocked = true;

        await vm.CreateSeparatorAsync(SeparatorStyle.White, vm.Bays[0], 0, 0, "HOLD");

        Assert.Empty(captured);
    }

    [Fact]
    public async Task CreateBlankAsync_NullBay_EmitsBareBlank()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, SimpleConfig());

        await vm.CreateBlankAsync(null, null, null);

        Assert.Equal(("", "BLANK"), captured[0]);
    }

    // ── External bay behavior (Item 2) ───────────────────────────

    private static FlightStripsConfigDto ConfigWithExternal() =>
        new(
            FacilityId: "FAC_OWN",
            FacilityName: "OAK ATCT",
            Bays:
            [
                new StripBayConfigDto("bay-gnd", "GROUND", 2, "FAC_OWN", IsExternal: false),
                new StripBayConfigDto("bay-loc", "LOCAL", 2, "FAC_OWN", IsExternal: false),
                new StripBayConfigDto("bay-nct", "NCT", 3, "NCT", IsExternal: true),
            ],
            SeparatorsLocked: false,
            UnderlyingAirports: [],
            EnableArrivalStrips: true,
            EnableSeparateArrDepPrinters: true
        );

    [Fact]
    public async Task SelectBayAsync_ExternalBay_LeavesSelectionUnchanged()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, ConfigWithExternal());
        // Pick the own ground bay first so there is a prior selection to preserve.
        await vm.SelectBayAsync(vm.Bays[0]);
        StripBayViewModel? priorSelection = vm.SelectedBay;
        Assert.NotNull(priorSelection);

        StripBayViewModel externalBay = vm.Bays.First(b => b.IsExternal);
        await vm.SelectBayAsync(externalBay);

        Assert.Same(priorSelection, vm.SelectedBay);
        Assert.False(externalBay.IsSelected);
    }

    [Fact]
    public async Task MoveStripAsync_ToExternalBay_EmitsPushCanonical()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        SeedBays(vm, ConfigWithExternal());
        vm.ReconcileItems([FullStrip("STRIP_UAL100", "UAL100")]);
        StripItemViewModel strip = vm.ItemsByIdForTests["STRIP_UAL100"];
        StripBayViewModel externalBay = vm.Bays.First(b => b.IsExternal);

        await vm.MoveStripAsync(strip, externalBay, rack: 0, index: 0);

        // Push to an external bay uses the exact same canonical verb as a
        // move within the same window — the server's GetAccessibleStripBay
        // already accepts external bays. The UI prefixes the strip id so
        // the dispatch targets this exact strip even if its callsign
        // collides with a scanned copy.
        (string? callsign, string? canonical) = captured[0];
        Assert.Equal("", callsign);
        Assert.StartsWith("STRIP STRIP_UAL100 NCT", canonical);
    }

    [Fact]
    public async Task NextBayAsync_SkipsExternalBays()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, ConfigWithExternal());
        await vm.SelectBayAsync(vm.Bays[0]); // GROUND (own)

        await vm.NextBayAsync();
        Assert.Equal("LOCAL", vm.SelectedBay?.Name);

        await vm.NextBayAsync();
        // After LOCAL, the external "NCT" is skipped, wrapping back to GROUND.
        Assert.Equal("GROUND", vm.SelectedBay?.Name);
    }

    [Fact]
    public void ApplyBayConfig_ExternalOnlyBays_LeavesNoSelection()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        // Simulate the edge case where ApplyBayConfig's post-dispatcher work
        // runs via the test seeding path: only external bays present.
        SeedBays(
            vm,
            new FlightStripsConfigDto(
                FacilityId: "FAC_OWN",
                FacilityName: "None",
                Bays: [new StripBayConfigDto("bay-ext", "EXT", 1, "FAC_EXT", IsExternal: true)],
                SeparatorsLocked: false,
                UnderlyingAirports: [],
                EnableArrivalStrips: true,
                EnableSeparateArrDepPrinters: true
            )
        );

        // With only external bays there is no viewable target — SelectedBay
        // must remain null so the main rack area renders empty.
        Assert.Null(vm.SelectedBay);
    }

    // ── Bay selection across a config re-apply (YAAT-3811) ───────

    private static void ApplyBayConfigNow(VStripsViewModel vm, FlightStripsConfigDto config)
    {
        vm.ApplyBayConfig(config);
        Dispatcher.UIThread.RunJobs();
    }

    private static FlightStripsConfigDto ConfigWithoutLocal() =>
        ConfigWithExternal() with
        {
            FacilityId = "FAC1",
            Bays =
            [
                new StripBayConfigDto("bay-nct", "NCT", 3, "NCT", IsExternal: true),
                new StripBayConfigDto("bay-del", "CLEARANCE", 2, "FAC1", IsExternal: false),
                new StripBayConfigDto("bay-gnd", "GROUND", 2, "FAC1", IsExternal: false),
            ],
        };

    [AvaloniaFact]
    public async Task ApplyBayConfig_SameFacilityAgain_KeepsTheSelectedBay()
    {
        // A rejoin after a reconnect re-applies the same facility's config: the user's bay stays selected rather
        // than jumping back to the first bay (an empty one at OAK, which made the strips look gone).
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        ApplyBayConfigNow(vm, SimpleConfig());
        await vm.SelectBayAsync(vm.Bays.Single(b => b.BayId == "bay-loc"));

        ApplyBayConfigNow(vm, SimpleConfig());

        Assert.Equal("bay-loc", vm.SelectedBay?.BayId);
        Assert.Same(vm.Bays.Single(b => b.BayId == "bay-loc"), vm.SelectedBay);
        Assert.True(vm.SelectedBay!.IsSelected);
    }

    [AvaloniaFact]
    public async Task ApplyBayConfig_SelectedBayGone_SelectsTheFirstOwnBay()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        ApplyBayConfigNow(vm, SimpleConfig());
        await vm.SelectBayAsync(vm.Bays.Single(b => b.BayId == "bay-loc"));

        ApplyBayConfigNow(vm, ConfigWithoutLocal());

        Assert.Equal("bay-del", vm.SelectedBay?.BayId);
        Assert.True(vm.SelectedBay!.IsSelected);
    }

    [AvaloniaFact]
    public void ApplyBayConfig_FirstApply_RestoresTheSavedBay()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        vm.SavedBayIdForFacility = facilityId => (facilityId == "FAC1") ? "bay-loc" : null;

        ApplyBayConfigNow(vm, SimpleConfig());

        Assert.Equal("bay-loc", vm.SelectedBay?.BayId);
        Assert.True(vm.SelectedBay!.IsSelected);
    }

    [AvaloniaFact]
    public async Task ApplyBayConfig_SelectedBayAndSavedBayDiffer_KeepsTheSelectedBay()
    {
        // The bay on screen wins over the saved one: a rejoin must not move the user back to an older saved bay.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        ApplyBayConfigNow(vm, SimpleConfig());
        await vm.SelectBayAsync(vm.Bays.Single(b => b.BayId == "bay-loc"));
        vm.SavedBayIdForFacility = _ => "bay-gnd";

        ApplyBayConfigNow(vm, SimpleConfig());

        Assert.Equal("bay-loc", vm.SelectedBay?.BayId);
        Assert.True(vm.SelectedBay!.IsSelected);
    }

    [AvaloniaTheory]
    [InlineData("bay-nct")]
    [InlineData("bay-loc")]
    public void ApplyBayConfig_SavedBayExternalOrGone_SelectsTheFirstOwnBay(string savedBayId)
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        vm.SavedBayIdForFacility = _ => savedBayId;

        ApplyBayConfigNow(vm, ConfigWithoutLocal());

        Assert.Equal("bay-del", vm.SelectedBay?.BayId);
        Assert.True(vm.SelectedBay!.IsSelected);
    }

    // ── Facility-scoped broadcast filter (Item 3) ────────────────

    private static StripItemDto FullStripFor(string id, string callsign, string facilityId, string bayId) =>
        new(
            id,
            callsign,
            IsDisconnected: false,
            StripItemType.DepartureStrip,
            IsOffset: false,
            FieldValues: [callsign],
            FacilityId: facilityId,
            BayId: bayId
        );

    [Fact]
    public void ReconcileItems_DropsItemsFromOtherFacility_WhenScopedToOwnFacility()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig()); // FacilityId = "FAC1"

        vm.ReconcileItems([
            FullStripFor("STRIP_OWN", "UAL1", facilityId: "FAC1", bayId: "bay-gnd"),
            FullStripFor("STRIP_OTHER", "UAL2", facilityId: "OTHER_FAC", bayId: "other-bay"),
        ]);

        Assert.True(vm.ItemsByIdForTests.ContainsKey("STRIP_OWN"));
        Assert.False(vm.ItemsByIdForTests.ContainsKey("STRIP_OTHER"));
    }

    [Fact]
    public void ReconcileItems_KeepsItemsBelongingToKnownBay_EvenIfFacilityIdMismatches()
    {
        // Edge case: when an item's FacilityId is stale but its BayId is one
        // we know about (e.g. external bay pushed from elsewhere), we keep
        // the item so drag-drop UX stays correct.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig()); // bays bay-gnd, bay-loc

        vm.ReconcileItems([FullStripFor("STRIP_X", "X1", facilityId: "UNKNOWN", bayId: "bay-loc")]);

        Assert.True(vm.ItemsByIdForTests.ContainsKey("STRIP_X"));
    }

    [Fact]
    public void ReconcileItems_UnscopedVm_AcceptsEverything()
    {
        // Legacy (FacilityId unset) path: VM accepts every broadcast item.
        // This matches the pre-Item-3 behavior used by existing tests.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();

        vm.ReconcileItems([
            FullStripFor("STRIP_A", "A1", facilityId: "FOO", bayId: "any"),
            FullStripFor("STRIP_B", "B1", facilityId: "BAR", bayId: "any"),
        ]);

        Assert.Equal(2, vm.ItemsByIdForTests.Count);
    }

    // ── Current-METAR bar (facility-scoped) ──────────────────────

    private const string MetarSfo = "KSFO 281953Z 28012KT 10SM FEW015 18/12 A2992";
    private const string MetarOak = "KOAK 281953Z 29010KT 10SM CLR 19/11 A2992";
    private const string MetarSjc = "KSJC 281953Z 30008KT 10SM CLR 22/10 A2991";

    private static FlightStripsConfigDto ConfigWithAirports(string facilityName, params string[] airports) =>
        new(
            FacilityId: "FAC1",
            FacilityName: facilityName,
            Bays: [new StripBayConfigDto("bay-gnd", "GROUND", 2, "FAC1")],
            SeparatorsLocked: false,
            UnderlyingAirports: airports,
            EnableArrivalStrips: true,
            EnableSeparateArrDepPrinters: true
        );

    [Fact]
    public void ApplyMetars_FiltersToFacilityAirports_AndMatchesFaaToIcao()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, ConfigWithAirports("NCT", "SFO", "OAK")); // FAA ids → KSFO/KOAK

        vm.ApplyMetars([MetarSfo, MetarOak, MetarSjc]);

        Assert.True(vm.HasMetars);
        Assert.Equal(["KSFO", "KOAK"], vm.Metars.Select(m => m.StationId));
        Assert.DoesNotContain(vm.Metars, m => m.StationId == "KSJC");
    }

    [Fact]
    public void ApplyMetars_OrdersByFacilityAirportList_PrimaryFirst()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        // OAK listed first → it leads the bar even though SFO arrives first.
        SeedBays(vm, ConfigWithAirports("NCT", "OAK", "SFO"));

        vm.ApplyMetars([MetarSfo, MetarOak]);

        Assert.Equal("KOAK", vm.PrimaryMetar?.StationId);
        Assert.Equal(["KOAK", "KSFO"], vm.Metars.Select(m => m.StationId));
    }

    [Fact]
    public void ApplyMetars_EmptyFacilityAirports_ShowsAllAsFallback()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, ConfigWithAirports("NoStars")); // no airports resolved

        vm.ApplyMetars([MetarSfo, MetarSjc]);

        Assert.Equal(["KSFO", "KSJC"], vm.Metars.Select(m => m.StationId));
    }

    [Fact]
    public void ApplyMetars_RefiltersWhenFacilitySwitches()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, ConfigWithAirports("NCT", "SFO", "OAK"));
        vm.ApplyMetars([MetarSfo, MetarOak, MetarSjc]);
        Assert.Equal(["KSFO", "KOAK"], vm.Metars.Select(m => m.StationId));

        // Switch the window to a facility that only owns SJC; the same loaded
        // weather now shows only that airport's METAR.
        SeedBays(vm, ConfigWithAirports("RCT", "SJC"));
        vm.ApplyMetars([MetarSfo, MetarOak, MetarSjc]);

        Assert.Equal(["KSJC"], vm.Metars.Select(m => m.StationId));
    }

    [AvaloniaFact]
    public void ApplyMetars_NoWeather_ShowsDefaultMetar()
    {
        // No weather loaded → the bar shows the calm/standard default the sim applies for the
        // facility's airports (matching the desktop METAR panel), rather than hiding.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        vm.SetConnected(true);
        SeedBays(vm, ConfigWithAirports("NCT", "SFO"));
        vm.ApplyMetars([MetarSfo]);
        Assert.True(vm.HasMetars);

        vm.ApplyMetars([]);

        Assert.True(vm.HasMetars);
        Assert.Equal(["KSFO"], vm.Metars.Select(m => m.StationId));
        Assert.Contains("AUTO 00000KT 10SM CLR A2992", vm.PrimaryMetar!.Raw);
    }

    [AvaloniaFact]
    public void ApplyMetars_NoWeather_Disconnected_EmptiesBar()
    {
        // Disconnected clients show no live data — the default must not be fabricated.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        vm.SetConnected(true);
        SeedBays(vm, ConfigWithAirports("NCT", "SFO"));
        vm.ApplyMetars([]);
        Assert.True(vm.HasMetars);

        vm.SetConnected(false);

        Assert.False(vm.HasMetars);
        Assert.Empty(vm.Metars);
        Assert.Null(vm.PrimaryMetar);
    }

    [AvaloniaFact]
    public void ApplyMetars_NoWeather_EmptyFacilityAirports_StaysEmpty()
    {
        // A facility with no resolvable airports has nothing to synthesize a default for.
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        vm.SetConnected(true);
        SeedBays(vm, ConfigWithAirports("NoStars"));

        vm.ApplyMetars([]);

        Assert.False(vm.HasMetars);
        Assert.Empty(vm.Metars);
    }

    // ── Auto-focus on half-strip create ──────────────────────────

    [Fact]
    public async Task CreateHalfStrip_MarksNewStripForFocus()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        StripBayViewModel bay = vm.Bays.Single(b => b.BayId == "bay-gnd");

        await vm.CreateHalfStripAsync(bay, 0, []);
        // Simulate the server's incremental broadcast for the new strip.
        vm.ReconcileItems([HalfStrip("HSTRIP_new", "")]);

        Assert.True(vm.ItemsByIdForTests["HSTRIP_new"].RequestFocusFirstCell);
    }

    [Fact]
    public async Task CreateHalfStrip_FlagSurvivesBroadcastArrivingDuringDispatch()
    {
        // Reproduces the live SignalR ordering: the StripItemsChanged broadcast
        // (ReconcileItems) lands while _sendCommand is still in flight — before
        // any code after the await runs. The focus flag must already be armed by
        // then, so it must be set BEFORE dispatch, not after.
        VStripsViewModel? vm = null;
        vm = new VStripsViewModel(
            FakeConnection(),
            sendCommand: (_, _, _) =>
            {
                vm!.ReconcileItems([HalfStrip("HSTRIP_new", "")]);
                return Task.CompletedTask;
            },
            getUserInitials: null
        );
        SeedBays(vm, SimpleConfig());
        StripBayViewModel bay = vm.Bays.Single(b => b.BayId == "bay-gnd");

        await vm.CreateHalfStripAsync(bay, 0, []);

        Assert.True(vm.ItemsByIdForTests["HSTRIP_new"].RequestFocusFirstCell);
    }

    [Fact]
    public void NewHalfStrip_WithoutLocalCreate_IsNotMarkedForFocus()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());

        // A half-strip arrives without this client issuing HSC (e.g. a remote
        // controller created it). It must not steal focus.
        vm.ReconcileItems([HalfStrip("HSTRIP_remote", "")]);

        Assert.False(vm.ItemsByIdForTests["HSTRIP_remote"].RequestFocusFirstCell);
    }

    [Fact]
    public async Task CreateHalfStrip_DoesNotMarkSubsequentFullStrip()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        StripBayViewModel bay = vm.Bays.Single(b => b.BayId == "bay-gnd");

        await vm.CreateHalfStripAsync(bay, 0, []);
        // The pending focus is consumed only by a new half-strip; a full strip
        // that happens to arrive first must not claim it.
        vm.ReconcileItems([FullStrip("STRIP_full", "UAL1")]);

        Assert.False(vm.ItemsByIdForTests["STRIP_full"].RequestFocusFirstCell);
    }

    // ── Auto-focus on separator create ───────────────────────────

    [Fact]
    public async Task CreateSeparator_MarksNewStripForFocus()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        StripBayViewModel bay = vm.Bays.Single(b => b.BayId == "bay-gnd");

        await vm.CreateSeparatorAsync(SeparatorStyle.Handwritten, bay, 0, index: null, label: null);
        vm.ReconcileItems([Separator("SEP_new", StripItemType.HandwrittenSeparator)]);

        Assert.True(vm.ItemsByIdForTests["SEP_new"].RequestFocusFirstCell);
    }

    [Fact]
    public void NewSeparator_WithoutLocalCreate_IsNotMarkedForFocus()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());

        vm.ReconcileItems([Separator("SEP_remote", StripItemType.WhiteSeparator)]);

        Assert.False(vm.ItemsByIdForTests["SEP_remote"].RequestFocusFirstCell);
    }

    [Fact]
    public async Task CreateSeparator_WhenLocked_DoesNotArmFocus()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)>? captured) = MakeVm();
        FlightStripsConfigDto locked = SimpleConfig() with { SeparatorsLocked = true };
        SeedBays(vm, locked);
        StripBayViewModel bay = vm.Bays.Single(b => b.BayId == "bay-gnd");

        // Locked separators short-circuit before dispatch, so no command is sent
        // and no focus flag is armed for the (illegitimate) next separator.
        await vm.CreateSeparatorAsync(SeparatorStyle.Handwritten, bay, 0, index: null, label: null);
        vm.ReconcileItems([Separator("SEP_x", StripItemType.HandwrittenSeparator)]);

        Assert.Empty(captured);
        Assert.False(vm.ItemsByIdForTests["SEP_x"].RequestFocusFirstCell);
    }

    // ── Auto-focus on blank create ───────────────────────────────

    [Fact]
    public async Task CreateBlank_MarksNewStripForFocus()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        StripBayViewModel bay = vm.Bays.Single(b => b.BayId == "bay-gnd");

        await vm.CreateBlankAsync(bay, 0, index: null);
        vm.ReconcileItems([BlankStrip("BLANK_new")]);

        Assert.True(vm.ItemsByIdForTests["BLANK_new"].RequestFocusFirstCell);
    }

    [Fact]
    public void NewBlank_WithoutLocalCreate_IsNotMarkedForFocus()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());

        vm.ReconcileItems([BlankStrip("BLANK_remote")]);

        Assert.False(vm.ItemsByIdForTests["BLANK_remote"].RequestFocusFirstCell);
    }

    [Fact]
    public async Task CreateSeparator_DoesNotMarkSubsequentHalfStrip()
    {
        (VStripsViewModel? vm, List<(string Callsign, string Command)> _) = MakeVm();
        SeedBays(vm, SimpleConfig());
        StripBayViewModel bay = vm.Bays.Single(b => b.BayId == "bay-gnd");

        // A separator's pending focus must not be claimed by a half-strip of a
        // different category arriving first.
        await vm.CreateSeparatorAsync(SeparatorStyle.Handwritten, bay, 0, index: null, label: null);
        vm.ReconcileItems([HalfStrip("HSTRIP_other", "")]);

        Assert.False(vm.ItemsByIdForTests["HSTRIP_other"].RequestFocusFirstCell);
    }

    // ── Pen ink send ─────────────────────────────────────────────

    [Fact]
    public async Task SendStripInk_Accepted_ReturnsNull_AndSendsTheStrokeForTheStrip()
    {
        var transport = new InkTransport((_, _) => Task.FromResult(new CommandResultDto(true, null)));
        (VStripsViewModel vm, StripItemViewModel strip) = InkVm(transport);
        byte[] stroke = [1, 2, 3];

        string? refusal = await vm.SendStripInkAsync(strip, stroke);

        Assert.Null(refusal);
        (string stripId, byte[] sent) = Assert.Single(transport.Sent);
        Assert.Equal("S1", stripId);
        Assert.Same(stroke, sent);
    }

    [Fact]
    public async Task SendStripInk_Refused_ReturnsTheServersText()
    {
        var transport = new InkTransport((_, _) => Task.FromResult(new CommandResultDto(false, "Strip ink is full (64 strokes)")));
        (VStripsViewModel vm, StripItemViewModel strip) = InkVm(transport);

        string? refusal = await vm.SendStripInkAsync(strip, [1, 2, 3]);

        Assert.Equal("Strip ink is full (64 strokes)", refusal);
    }

    [Fact]
    public async Task SendStripInk_TransportThrows_ReturnsAFailureTextWithoutThrowing()
    {
        var transport = new InkTransport((_, _) => throw new InvalidOperationException("hub down"));
        (VStripsViewModel vm, StripItemViewModel strip) = InkVm(transport);

        string? refusal = await vm.SendStripInkAsync(strip, [1, 2, 3]);

        Assert.False(string.IsNullOrWhiteSpace(refusal));
    }

    [Fact]
    public async Task SendStripInk_RefusedWithoutAMessage_ReturnsTheRefusedText()
    {
        var transport = new InkTransport((_, _) => Task.FromResult(new CommandResultDto(false, null)));
        (VStripsViewModel vm, StripItemViewModel strip) = InkVm(transport);

        string? refusal = await vm.SendStripInkAsync(strip, [1, 2, 3]);

        Assert.Equal(VStripsViewModel.InkRefusedText, refusal);
        Assert.Equal("Ink not sent: the server refused the stroke", refusal);
    }

    private static (VStripsViewModel Vm, StripItemViewModel Strip) InkVm(InkTransport transport)
    {
        var vm = new VStripsViewModel(transport, sendCommand: (_, _, _) => Task.CompletedTask, getUserInitials: null);
        vm.ReconcileItems([FullStrip("S1", "AAL1")]);
        return (vm, vm.ItemsByIdForTests["S1"]);
    }

    // A strips transport whose only live call is the ink send; it records each stroke and answers with the given result.
    private sealed class InkTransport(Func<string, byte[], Task<CommandResultDto>> send) : IStripsTransport
    {
        public List<(string StripId, byte[] Stroke)> Sent { get; } = [];

        public bool IsConnected => true;

        public event Action? Connected
        {
            add { }
            remove { }
        }

        public event Action<Exception?>? Closed
        {
            add { }
            remove { }
        }

        public event Action<Exception?>? Reconnecting
        {
            add { }
            remove { }
        }

        public event Action<string?>? Reconnected
        {
            add { }
            remove { }
        }

        public event Action<FlightStripsConfigDto?>? StripsConfigChanged
        {
            add { }
            remove { }
        }

        public event Action<FlightStripsStateDto>? FlightStripsStateChanged
        {
            add { }
            remove { }
        }

        public event Action<List<StripItemDto>>? StripItemsChanged
        {
            add { }
            remove { }
        }

        public event Action<IReadOnlyList<string>>? MetarsChanged
        {
            add { }
            remove { }
        }

        public Task<List<AccessibleFacilityDto>> GetAccessibleFacilitiesAsync() => Task.FromResult(new List<AccessibleFacilityDto>());

        public Task<FlightStripsConfigDto?> GetFlightStripsConfigForFacilityAsync(string facilityId) => Task.FromResult<FlightStripsConfigDto?>(null);

        public Task<CommandResultDto> RequestFlightStripForAircraftAsync(string callsign) => Task.FromResult(new CommandResultDto(true, null));

        public Task<CommandResultDto> SendStripInkAsync(string stripId, byte[] stroke)
        {
            Sent.Add((stripId, stroke));
            return send(stripId, stroke);
        }
    }
}
