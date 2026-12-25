using Microsoft.Extensions.Logging;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Sim.Simulation.Snapshots;

/// <summary>
/// <see cref="FlightStripState"/> ⇄ <see cref="FlightStripSnapshotDto"/>. Restore replaces, never merges: the
/// snapshot is the whole strip state at its second, so anything the target engine held is cleared first.
/// Capture writes the items and the bays ordered by id: a concurrent dictionary's enumeration order follows its insertion
/// history, which a restore cannot rebuild, so only an ordinal order makes a capture of the restored state equal the first.
/// </summary>
public static class FlightStripSnapshotMapper
{
    private static readonly ILogger Log = SimLog.CreateLogger("FlightStripSnapshotMapper");

    public static FlightStripSnapshotDto Capture(FlightStripState strips)
    {
        lock (strips.Gate)
        {
            var items = strips
                .Items.Values.OrderBy(i => i.Id, StringComparer.Ordinal)
                .Select(i => new StripItemSnapshotDto
                {
                    Id = i.Id,
                    AircraftId = i.AircraftId,
                    Type = i.Type,
                    IsOffset = i.IsOffset,
                    // Aliased, not copied: every writer of FieldValues builds a new array rather than mutating in place.
                    FieldValues = i.FieldValues,
                    FacilityId = i.FacilityId,
                    BayId = i.BayId,
                    Rack = i.Rack,
                    Index = i.Index,
                    Annotations = i.Ink is null ? null : StripInkCodec.Encode(i.Ink),
                })
                .ToList();

            var bayRacks = new List<StripBayRackSnapshotDto>();
            foreach ((string? bayId, Dictionary<string, List<string>[]>? racks) in strips.Bays.OrderBy(b => b.Key, StringComparer.Ordinal))
            {
                foreach ((string? rackKey, List<string>[]? columns) in racks)
                {
                    bayRacks.Add(
                        new StripBayRackSnapshotDto
                        {
                            BayId = bayId,
                            RackKey = rackKey,
                            Columns = [.. columns.Select(col => col.ToList())],
                            AutoSort = strips.AutoSortedRacks.Contains((bayId, ParseRackKey(rackKey))),
                        }
                    );
                }
            }

            return new FlightStripSnapshotDto
            {
                Items = items,
                BayRacks = bayRacks,
                DeparturePrinterQueue = [.. strips.DeparturePrinterQueue],
                ArrivalPrinterQueue = [.. strips.ArrivalPrinterQueue],
                NextBlankId = strips.NextBlankId,
            };
        }
    }

    public static void Restore(FlightStripState strips, FlightStripSnapshotDto dto)
    {
        lock (strips.Gate)
        {
            strips.Items.Clear();
            strips.Bays.Clear();
            strips.AutoSortedRacks.Clear();
            strips.DeparturePrinterQueue.Clear();
            strips.ArrivalPrinterQueue.Clear();

            foreach (StripItemSnapshotDto item in dto.Items)
            {
                strips.Items[item.Id] = new StripItemRecord(
                    item.Id,
                    item.AircraftId,
                    item.Type,
                    item.IsOffset,
                    item.FieldValues,
                    item.FacilityId,
                    item.BayId,
                    item.Rack,
                    item.Index,
                    RestoreInk(item)
                );
            }

            foreach (StripBayRackSnapshotDto rack in dto.BayRacks)
            {
                if (!strips.Bays.TryGetValue(rack.BayId, out Dictionary<string, List<string>[]>? racks))
                {
                    racks = [];
                    strips.Bays[rack.BayId] = racks;
                }

                racks[rack.RackKey] = [.. rack.Columns.Select(col => col.ToList())];
                if (rack.AutoSort)
                {
                    strips.AutoSortedRacks.Add((rack.BayId, ParseRackKey(rack.RackKey)));
                }
            }

            strips.DeparturePrinterQueue.AddRange(dto.DeparturePrinterQueue);
            strips.ArrivalPrinterQueue.AddRange(dto.ArrivalPrinterQueue);
            strips.NextBlankId = dto.NextBlankId;
        }
    }

    /// <summary>
    /// The strip's ink from its snapshot Annotations bytes, or none. Bytes that do not decode restore no ink and log a
    /// warning: the snapshot is the server's own, so an unreadable payload there is a defect, not client noise.
    /// </summary>
    private static StripInk? RestoreInk(StripItemSnapshotDto item)
    {
        if (item.Annotations is null)
        {
            return null;
        }

        StripInkDecodeResult decoded = StripInkCodec.Decode(item.Annotations);
        if (decoded.Ink is null)
        {
            Log.SnapshotStripHasUnreadableInkRestoring(item.Id, decoded.Error);
        }

        return decoded.Ink;
    }

    /// <summary>A rack key is its 0-based rack index written out ("0", "1", …), the form <c>EnsureRack</c> creates.</summary>
    private static int ParseRackKey(string rackKey) => int.Parse(rackKey, System.Globalization.CultureInfo.InvariantCulture);
}

internal static partial class FlightStripSnapshotMapperLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Snapshot strip {StripId} has unreadable ink ({Reason}); restoring it without ink")]
    internal static partial void SnapshotStripHasUnreadableInkRestoring(this ILogger logger, string stripId, string? reason);
}
