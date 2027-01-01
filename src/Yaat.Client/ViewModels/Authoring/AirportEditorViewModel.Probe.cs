using Microsoft.Extensions.Logging;
using Yaat.Sim;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// The Airport Editor's two-point taxi probe: two layout nodes picked in Probe mode, the route the pathfinder gives a large
/// jet between them, and the Properties panel readout of it.
/// </summary>
/// <remarks>
/// The route is found off the UI thread once per pair, on the published validation's layout (the shipped ARTCC config, not
/// the sidecar edits); a result whose layout, from node or to node is no longer the current one is dropped. Leaving Probe
/// mode, or a validation with another layout, clears the probe.
/// </remarks>
public sealed partial class AirportEditorViewModel
{
    private int? _probeFrom;
    private int? _probeTo;
    private AirportMapTaxiProbeRoute? _probeRoute;
    private bool _probeSearching;
    private string? _probeFromText;
    private string? _probeToText;
    private string? _probeTaxiwaysText;
    private IReadOnlyList<string> _probeHoldShortLines = [];
    private string? _probeLengthText;
    private string? _probeNotFoundText;
    private CancellationTokenSource? _probeCts;

    /// <summary>Gets the latest probe route search, completed once its result is applied or dropped. Test seam.</summary>
    internal Task ProbeLoad { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Gets how the probe route is found off the UI thread, or null for <see cref="AirportMapTaxiProbe.Route"/> on a pool
    /// thread. Test seam.
    /// </summary>
    internal Func<AirportGroundLayout, int, int, CancellationToken, Task<AirportMapTaxiProbeRoute?>>? ProbeWork { get; init; }

    /// <summary>Gets a value indicating whether the editor is in Probe mode, where left clicks pick the probe's nodes.</summary>
    public bool IsProbeMode => Mode == AirportEditorMode.Probe;

    /// <summary>Gets the layout node the probe starts at, or null before the first pick.</summary>
    public int? ProbeFrom
    {
        get => _probeFrom;
        private set => SetProperty(ref _probeFrom, value);
    }

    /// <summary>Gets the layout node the probe ends at, or null before the second pick.</summary>
    public int? ProbeTo
    {
        get => _probeTo;
        private set => SetProperty(ref _probeTo, value);
    }

    /// <summary>Gets the probe's route, or null while none is found, being searched or picked.</summary>
    public AirportMapTaxiProbeRoute? ProbeRoute
    {
        get => _probeRoute;
        private set => SetProperty(ref _probeRoute, value);
    }

    /// <summary>Gets a value indicating whether the route between the picked nodes is being searched.</summary>
    public bool ProbeSearching
    {
        get => _probeSearching;
        private set => SetProperty(ref _probeSearching, value);
    }

    /// <summary>Gets the from node's label (<c>Stand GA1</c>), or null before the first pick.</summary>
    public string? ProbeFromText
    {
        get => _probeFromText;
        private set => SetProperty(ref _probeFromText, value);
    }

    /// <summary>Gets the to node's label (<c>Stand A</c>), or null before the second pick.</summary>
    public string? ProbeToText
    {
        get => _probeToText;
        private set => SetProperty(ref _probeToText, value);
    }

    /// <summary>Gets the route's taxiways, space-separated, or null while there is no route.</summary>
    public string? ProbeTaxiwaysText
    {
        get => _probeTaxiwaysText;
        private set => SetProperty(ref _probeTaxiwaysText, value);
    }

    /// <summary>Gets the route's hold-shorts in order, one label each; empty while there is no route.</summary>
    public IReadOnlyList<string> ProbeHoldShortLines
    {
        get => _probeHoldShortLines;
        private set => SetProperty(ref _probeHoldShortLines, value);
    }

    /// <summary>Gets the route's length (<c>6,840 ft</c>), or null while there is no route.</summary>
    public string? ProbeLengthText
    {
        get => _probeLengthText;
        private set => SetProperty(ref _probeLengthText, value);
    }

    /// <summary>Gets the message for a pair the pathfinder finds no route between, or null otherwise.</summary>
    public string? ProbeNotFoundText
    {
        get => _probeNotFoundText;
        private set => SetProperty(ref _probeNotFoundText, value);
    }

    /// <summary>The aircraft the probe routes: always a large jet.</summary>
    public const string ProbeAircraftText = "Large jet";

    /// <summary>What the probe routes with: the shipped ARTCC config, not the unsaved sidecar edits.</summary>
    public const string ProbeConfigText = "As shipped with YAAT; your unwritten sidecar edits are not used";

    /// <summary>The hint the probe section shows.</summary>
    public const string ProbeHintText = "Click a node to start, another to end. Esc clears.";

    /// <summary>
    /// Picks a probe node: the first pick is the from node, the second the to node and starts the route search, and a pick
    /// after both starts over from it. Does nothing outside Probe mode, with no published layout, or for a node the layout
    /// does not hold.
    /// </summary>
    /// <param name="nodeId">The picked layout node.</param>
    public void PickProbeNode(int nodeId)
    {
        if ((!IsProbeMode) || (_validation?.Layout is not { } layout) || (!layout.Nodes.ContainsKey(nodeId)))
        {
            return;
        }

        if ((ProbeFrom is not { } from) || (ProbeTo is not null))
        {
            ClearProbe();
            ProbeFrom = nodeId;
            ProbeFromText = AirportMapTaxiProbeReadout.NodeLabel(layout, nodeId);
            return;
        }

        ProbeTo = nodeId;
        ProbeToText = AirportMapTaxiProbeReadout.NodeLabel(layout, nodeId);
        ProbeLoad = FindProbeRouteAsync(new ProbeRequest(layout, from, nodeId));
    }

    /// <summary>Clears the probe's picks, route and readout, dropping a search in progress.</summary>
    /// <returns>True when a node was picked; false when there was nothing to clear.</returns>
    public bool ClearProbe()
    {
        bool wasSet = (ProbeFrom is not null) || (ProbeTo is not null);
        _probeCts?.Cancel();
        _probeCts = null;
        ProbeFrom = null;
        ProbeTo = null;
        ProbeFromText = null;
        ProbeToText = null;
        ProbeSearching = false;
        ShowProbeRoute(null, null);
        return wasSet;
    }

    partial void OnModeChanged(AirportEditorMode value)
    {
        OnPropertyChanged(nameof(IsProbeMode));
        if (value != AirportEditorMode.Probe)
        {
            ClearProbe();
        }
    }

    // A validation whose layout is not the one the probe was picked on clears it: the node ids belong to the old layout.
    private void ClearProbeUnlessLayout(AirportGroundLayout? probedLayout)
    {
        if (!ReferenceEquals(probedLayout, _validation?.Layout))
        {
            ClearProbe();
        }
    }

    private async Task FindProbeRouteAsync(ProbeRequest request)
    {
        _probeCts?.Cancel();
        var cts = new CancellationTokenSource();
        _probeCts = cts;
        ProbeSearching = true;
        AirportMapTaxiProbeRoute? route;
        try
        {
            route = await (ProbeWork ?? RouteOffThread)(request.Layout, request.From, request.To, cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProbeSearchFailed(request, cts, ex);
            return;
        }

        if (IsProbeCurrent(request, cts))
        {
            ProbeSearching = false;
            ShowProbeRoute(request, route);
        }
    }

    // A search that threw is logged and leaves the pair without a route or a not-found message: it did not answer.
    private void ProbeSearchFailed(ProbeRequest request, CancellationTokenSource cts, Exception ex)
    {
        Log.TheTaxiProbeFromToFailed(ex, request.From, request.To);

        if (IsProbeCurrent(request, cts))
        {
            ProbeSearching = false;
        }
    }

    // Only the search for the current layout and pair applies; one a newer pick or a new layout replaced is dropped.
    private bool IsProbeCurrent(ProbeRequest request, CancellationTokenSource cts) =>
        (!_disposed)
        && (!cts.IsCancellationRequested)
        && ReferenceEquals(_validation?.Layout, request.Layout)
        && (ProbeFrom == request.From)
        && (ProbeTo == request.To);

    // The route's readout, the not-found message for a searched pair with no route, or nothing when request is null.
    private void ShowProbeRoute(ProbeRequest? request, AirportMapTaxiProbeRoute? route)
    {
        ProbeRoute = route;
        if (route is null)
        {
            ProbeTaxiwaysText = null;
            ProbeHoldShortLines = [];
            ProbeLengthText = null;
            ProbeNotFoundText = request is null
                ? null
                : AirportMapTaxiProbeReadout.NotFoundText(ProbeFromText ?? string.Empty, ProbeToText ?? string.Empty);
            return;
        }

        ProbeTaxiwaysText = AirportMapTaxiProbeReadout.TaxiwaysText(route);
        ProbeHoldShortLines = request is null
            ? []
            : [.. route.HoldShorts.Select(hold => AirportMapTaxiProbeReadout.HoldShortLabel(route, hold, request.Layout))];
        ProbeLengthText = AirportMapTaxiProbeReadout.LengthText(route.LengthFt);
        ProbeNotFoundText = null;
    }

    private static Task<AirportMapTaxiProbeRoute?> RouteOffThread(AirportGroundLayout layout, int from, int to, CancellationToken ct) =>
        Task.Run(() => AirportMapTaxiProbe.Route(layout, from, to, AircraftCategory.Jet, WakeTurbulenceData.WakeClass.Large), ct);

    // One probe search: the layout it runs on and the pair it routes.
    private sealed record ProbeRequest(AirportGroundLayout Layout, int From, int To);
}

internal static partial class AirportEditorViewModelProbeLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "The taxi probe from #{From} to #{To} failed")]
    internal static partial void TheTaxiProbeFromToFailed(this ILogger logger, Exception ex, int from, int to);
}
