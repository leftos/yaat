using Yaat.Client.Models;
using Yaat.Sim;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ViewModels;

/// <summary>What the overlay's rebuilt route takes from the bars the server lists (<see cref="AircraftModel.TaxiHoldShorts"/>).</summary>
public partial class GroundViewModel
{
    /// <summary>
    /// The route rebuilt from <paramref name="request"/>, ending where the simulation's route does
    /// (<see cref="AircraftModel.TaxiRouteEndNodeId"/>). The bars listed are not always the clearance's: one given later never cut the
    /// route, one the aircraft has passed is listed no more, and the assigned runway can be one the route only crosses. So the first
    /// reading that reaches the end is cut there: as sent, without the hold shorts, then both again without the runway. As sent,
    /// uncut, when none reaches it, or when the end is not on the client's map (a free-space leg's).
    /// </summary>
    private TaxiRoute? ResolveToTheEnd(AircraftModel ac, RemainingRouteRequest request)
    {
        TaxiRoute? asSent = ResolveFromAnyStart(ac, request);
        if ((ac.TaxiRouteEndNodeId is { } end) && request.Layout.Nodes.ContainsKey(end))
        {
            TaxiRoute? reaching =
                CutAtEnd(asSent, end)
                ?? OtherReadings(request)
                    .Select(reading => CutAtEnd(ResolveFromAnyStart(ac, reading), end))
                    .FirstOrDefault(route => route is not null);
            if (reaching is not null)
            {
                return reaching;
            }
        }

        return EndAtRouteHold(asSent, ParseRouteHoldTaxiway(ac.TaxiRoute));
    }

    private static IEnumerable<RemainingRouteRequest> OtherReadings(RemainingRouteRequest request)
    {
        ExplicitPathOptions sent = request.Options;
        bool hasHoldShorts = sent.ExplicitHoldShorts is { Count: > 0 };
        if (hasHoldShorts)
        {
            yield return request with
            {
                Options = sent with { ExplicitHoldShorts = null },
            };
        }

        if (sent.DestinationRunway is null)
        {
            yield break;
        }

        yield return request with
        {
            Options = sent with { DestinationRunway = null },
        };
        if (hasHoldShorts)
        {
            yield return request with
            {
                Options = sent with { DestinationRunway = null, ExplicitHoldShorts = null },
            };
        }
    }

    /// <summary><paramref name="route"/> cut at the node <paramref name="end"/>, or null when it does not reach it.</summary>
    private static TaxiRoute? CutAtEnd(TaxiRoute? route, int end)
    {
        if (route is not { Segments.Count: > 0 })
        {
            return null;
        }

        if (route.Segments[^1].ToNodeId == end)
        {
            return route;
        }

        TaxiRoute cut = route.TruncateAt(end);
        return ReferenceEquals(cut, route) ? null : cut;
    }

    /// <summary>
    /// The controller's own hold shorts ahead of <paramref name="ac"/>, cleared or not (a cleared one still shaped the route), as the
    /// pathfinder takes them from a clearance on <paramref name="routeTaxiways"/>.
    /// </summary>
    private static List<HoldShortTarget> ExplicitHoldShortsOf(AirportGroundLayout layout, AircraftModel ac, IReadOnlyList<string> routeTaxiways) =>
        [
            .. (ac.TaxiHoldShorts ?? [])
                .Where(bar => (bar.Reason == nameof(HoldShortReason.ExplicitHoldShort)) && (bar.Target is not null))
                .Select(bar => ExplicitHoldShort(layout, bar, routeTaxiways)),
        ];

    /// <summary>
    /// <paramref name="bar"/> as a clearance names it. The server sends the node and not how the clearance told its crossing from
    /// another (<c>HS C@J</c>), so the hold short is located on the route taxiway the node lies on: a bare target would bind the
    /// first crossing the route meets. A runway's bar carries both its ends ("28R/10L") and is named by one.
    /// </summary>
    private static HoldShortTarget ExplicitHoldShort(AirportGroundLayout layout, TaxiHoldShortDto bar, IReadOnlyList<string> routeTaxiways)
    {
        string name = bar.Target!;
        var target = HoldShortTarget.Parse(name.Contains('/') ? RunwayIdentifier.Parse(name).End1 : name);
        if (target.IsSpot || !layout.Nodes.TryGetValue(bar.NodeId, out GroundNode? node))
        {
            return target;
        }

        string? onTaxiway = routeTaxiways.FirstOrDefault(taxiway =>
            !string.Equals(taxiway, target.Target, StringComparison.OrdinalIgnoreCase) && node.Edges.Any(edge => edge.MatchesTaxiway(taxiway))
        );
        return target with { OnTaxiway = onTaxiway };
    }
}
