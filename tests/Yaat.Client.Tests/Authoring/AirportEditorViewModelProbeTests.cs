using System.Collections.Immutable;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The Airport Editor's taxi probe on the committed OAK map: two picked stands give the route and its readout, a third pick
/// starts over, a stand no taxiway reaches says so, and a stale route, a mode change or a new layout leaves nothing behind.
/// </summary>
public sealed class AirportEditorViewModelProbeTests : IDisposable
{
    private static readonly ImmutableArray<MapPosition> Line = [new(-122.2, 37.7), new(-122.21, 37.71)];

    private readonly AirportEditorTestFolder _folder = new();

    public AirportEditorViewModelProbeTests() => TestVnasData.EnsureInitialized();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task PickTwoNodes_ComputesTheRouteAndReadout()
    {
        using IDisposable navData = RealNavData();
        using AirportEditorViewModel vm = await OpenOakInProbeModeAsync();
        AirportGroundLayout layout = LayoutOf(vm);

        vm.PickProbeNode(Stand(layout, "GA1"));
        vm.PickProbeNode(Stand(layout, "A"));
        await vm.ProbeLoad;

        Assert.NotNull(vm.ProbeRoute);
        Assert.False(vm.ProbeSearching);
        Assert.Equal("Stand GA1", vm.ProbeFromText);
        Assert.Equal("Stand A", vm.ProbeToText);
        Assert.EndsWith(" ft", vm.ProbeLengthText, StringComparison.Ordinal);
        Assert.Null(vm.ProbeNotFoundText);
        AirportMapTaxiProbeRoute route = vm.ProbeRoute;
        Assert.Equal(string.Join(" ", route.Taxiways), vm.ProbeTaxiwaysText);
        Assert.Equal(route.HoldShorts.Select(hold => AirportMapTaxiProbeReadout.HoldShortLabel(route, hold, layout)), vm.ProbeHoldShortLines);
    }

    [Fact]
    public async Task Dispose_WhileARouteIsSearching_AppliesNothing()
    {
        using IDisposable navData = RealNavData();
        var held = new TaskCompletionSource<AirportMapTaxiProbeRoute?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;
        using AirportEditorViewModel vm = await OpenOakInProbeModeAsync(
            (_, _, _, ct) =>
            {
                token = ct;
                return held.Task;
            }
        );
        AirportGroundLayout layout = LayoutOf(vm);
        int ga1 = Stand(layout, "GA1");
        int a = Stand(layout, "A");
        vm.PickProbeNode(ga1);
        vm.PickProbeNode(a);
        Task load = vm.ProbeLoad;

        vm.Dispose();
        held.SetResult(RealRoute(layout, ga1, a));
        await load;

        Assert.True(token.IsCancellationRequested);
        Assert.Null(vm.ProbeRoute);
        Assert.Null(vm.ProbeTaxiwaysText);
        Assert.Null(vm.ProbeLengthText);
    }

    [Fact]
    public async Task NewLayoutWhileSearching_DropsTheResult()
    {
        using IDisposable navData = RealNavData();
        var held = new TaskCompletionSource<AirportMapTaxiProbeRoute?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using AirportEditorViewModel vm = await OpenOakInProbeModeAsync((_, _, _, _) => held.Task);
        AirportGroundLayout layout = LayoutOf(vm);
        int ga1 = Stand(layout, "GA1");
        int a = Stand(layout, "A");
        vm.PickProbeNode(ga1);
        vm.PickProbeNode(a);
        Task load = vm.ProbeLoad;

        vm.AddFeature("taxiway", Line);
        await vm.ValidationLoad;
        Assert.NotSame(layout, vm.Validation?.Layout);
        held.SetResult(RealRoute(layout, ga1, a));
        await load;

        AssertCleared(vm);
    }

    [Fact]
    public async Task PickAThirdNode_StartsOver()
    {
        using IDisposable navData = RealNavData();
        using AirportEditorViewModel vm = await OpenOakInProbeModeAsync();
        AirportGroundLayout layout = LayoutOf(vm);
        vm.PickProbeNode(Stand(layout, "GA1"));
        vm.PickProbeNode(Stand(layout, "A"));
        await vm.ProbeLoad;

        vm.PickProbeNode(Stand(layout, "A"));

        Assert.Equal(Stand(layout, "A"), vm.ProbeFrom);
        Assert.Null(vm.ProbeTo);
        Assert.Null(vm.ProbeRoute);
        Assert.Null(vm.ProbeToText);
        Assert.Null(vm.ProbeLengthText);
    }

    [Fact]
    public async Task UnreachablePair_SaysNoRoute()
    {
        using IDisposable navData = RealNavData();
        using AirportEditorViewModel vm = await OpenOakInProbeModeAsync();
        GroundNode ga1 = LayoutOf(vm).FindParkingByName("GA1")!;

        // GA1 moved past the parser's connector range: its connector is not built, so no taxiway reaches it.
        MapPosition away = new(ga1.Position.Lon, ga1.Position.Lat + (0.2 / 60.0));
        vm.MoveVertex(ParkingFeature(vm.Document!, "GA1"), 0, away);
        await vm.ValidationLoad;
        AirportGroundLayout cut = LayoutOf(vm);
        Assert.Empty(cut.FindParkingByName("GA1")!.Edges);

        vm.PickProbeNode(Stand(cut, "GA1"));
        vm.PickProbeNode(Stand(cut, "A"));
        await vm.ProbeLoad;

        Assert.Null(vm.ProbeRoute);
        Assert.Equal(AirportMapTaxiProbeReadout.NotFoundText("Stand GA1", "Stand A"), vm.ProbeNotFoundText);
    }

    [Fact]
    public async Task StaleRouteResult_IsDropped()
    {
        using IDisposable navData = RealNavData();
        var held = new List<TaskCompletionSource<AirportMapTaxiProbeRoute?>>();
        using AirportEditorViewModel vm = await OpenOakInProbeModeAsync(
            (_, _, _, _) =>
            {
                var answer = new TaskCompletionSource<AirportMapTaxiProbeRoute?>(TaskCreationOptions.RunContinuationsAsynchronously);
                held.Add(answer);
                return answer.Task;
            }
        );
        AirportGroundLayout layout = LayoutOf(vm);
        int ga1 = Stand(layout, "GA1");
        int a = Stand(layout, "A");
        AirportMapTaxiProbeRoute first = RealRoute(layout, ga1, a);
        AirportMapTaxiProbeRoute second = RealRoute(layout, a, ga1);

        vm.PickProbeNode(ga1);
        vm.PickProbeNode(a);
        Task firstLoad = vm.ProbeLoad;
        vm.PickProbeNode(a);
        vm.PickProbeNode(ga1);
        Assert.Equal(2, held.Count);

        held[0].SetResult(first);
        await firstLoad;

        Assert.Null(vm.ProbeRoute);
        Assert.True(vm.ProbeSearching);

        held[1].SetResult(second);
        await vm.ProbeLoad;

        Assert.Same(second, vm.ProbeRoute);
        Assert.False(vm.ProbeSearching);
        Assert.Equal("Stand A", vm.ProbeFromText);
    }

    [Fact]
    public async Task ClearProbe_ReturnsWhetherAnythingWasSet()
    {
        using IDisposable navData = RealNavData();
        using AirportEditorViewModel vm = await OpenOakInProbeModeAsync();
        vm.PickProbeNode(Stand(LayoutOf(vm), "GA1"));

        Assert.True(vm.ClearProbe());
        Assert.Null(vm.ProbeFrom);
        Assert.Null(vm.ProbeFromText);
        Assert.False(vm.ClearProbe());
    }

    [Fact]
    public async Task LeavingProbeMode_ClearsTheProbe()
    {
        using IDisposable navData = RealNavData();
        using AirportEditorViewModel vm = await OpenOakInProbeModeAsync();
        AirportGroundLayout layout = LayoutOf(vm);
        vm.PickProbeNode(Stand(layout, "GA1"));
        vm.PickProbeNode(Stand(layout, "A"));
        await vm.ProbeLoad;

        vm.PickMode(AirportEditorMode.Select);

        AssertCleared(vm);
        Assert.False(vm.IsProbeMode);

        vm.PickMode(AirportEditorMode.Probe);
        vm.PickProbeNode(Stand(layout, "GA1"));

        Assert.True(vm.ReturnToSelect());
        AssertCleared(vm);
    }

    [Fact]
    public async Task NewValidationLayout_ClearsTheProbe()
    {
        using IDisposable navData = RealNavData();
        using AirportEditorViewModel vm = await OpenOakInProbeModeAsync();
        AirportGroundLayout layout = LayoutOf(vm);
        vm.PickProbeNode(Stand(layout, "GA1"));
        vm.PickProbeNode(Stand(layout, "A"));
        await vm.ProbeLoad;
        Assert.NotNull(vm.ProbeRoute);

        vm.AddFeature("taxiway", Line);
        await vm.ValidationLoad;

        Assert.NotSame(layout, vm.Validation?.Layout);
        Assert.True(vm.IsProbeMode);
        AssertCleared(vm);
    }

    [Fact]
    public void ModeText_Probe_IsProbe()
    {
        Assert.Equal("Probe", AirportEditorModes.Text(AirportEditorMode.Probe));
        Assert.Null(AirportEditorModes.FeatureType(AirportEditorMode.Probe));
    }

    private static void AssertCleared(AirportEditorViewModel vm)
    {
        Assert.Null(vm.ProbeFrom);
        Assert.Null(vm.ProbeTo);
        Assert.Null(vm.ProbeRoute);
        Assert.Null(vm.ProbeFromText);
        Assert.Null(vm.ProbeToText);
        Assert.Null(vm.ProbeTaxiwaysText);
        Assert.Null(vm.ProbeLengthText);
        Assert.Null(vm.ProbeNotFoundText);
        Assert.Empty(vm.ProbeHoldShortLines);
        Assert.False(vm.ProbeSearching);
    }

    // The airport id comes from the file stem checked against the real navdata; a parallel class may swap the process-wide
    // database for a synthetic one without OAK, so each test reads the real one through its own scope.
    private static IDisposable RealNavData() => NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);

    private async Task<AirportEditorViewModel> OpenOakInProbeModeAsync(
        Func<AirportGroundLayout, int, int, CancellationToken, Task<AirportMapTaxiProbeRoute?>>? probeWork = null
    )
    {
        string oak = _folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText);
        var vm = new AirportEditorViewModel(_folder.Loader(), new FakeAirportEditorPrompts(), NoAirportImagery.Instance, null)
        {
            ValidationDelay = (_, _) => Task.CompletedTask,
            ProbeWork = probeWork,
        };
        await vm.OpenFilePathAsync(oak);
        vm.PickMode(AirportEditorMode.Probe);
        return vm;
    }

    private static AirportGroundLayout LayoutOf(AirportEditorViewModel vm)
    {
        AirportGroundLayout? layout = vm.Validation?.Layout;
        Assert.NotNull(layout);
        return layout;
    }

    private static int Stand(AirportGroundLayout layout, string name)
    {
        GroundNode? node = layout.FindParkingByName(name);
        Assert.NotNull(node);
        return node.Id;
    }

    private static AirportMapTaxiProbeRoute RealRoute(AirportGroundLayout layout, int from, int to) =>
        Assert.IsType<AirportMapTaxiProbeRoute>(
            AirportMapTaxiProbe.Route(layout, from, to, AircraftCategory.Jet, WakeTurbulenceData.WakeClass.Large)
        );

    private static int ParkingFeature(AirportMapDocument document, string name)
    {
        for (int index = 0; index < document.Features.Count; index++)
        {
            MapFeature feature = document.Features[index];
            if ((feature.FeatureType == "parking") && string.Equals(NameOf(feature), name, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        throw new InvalidOperationException($"No parking {name} in the OAK map");
    }

    private static string? NameOf(MapFeature feature) => feature.CloneProperties()?["name"]?.GetValue<string>();
}
