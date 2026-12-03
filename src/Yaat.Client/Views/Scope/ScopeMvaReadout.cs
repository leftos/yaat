using System.Globalization;
using SkiaSharp;
using Yaat.Sim;
using Yaat.Sim.Data.Mva;
using Yaat.Sim.Data.SectorSlices;

namespace Yaat.Client.Views.Scope;

/// <summary>The Ctrl-hover label's text: the MVA floor and sector at a point, then one row per sector slice over it.</summary>
internal static class ScopeMvaReadout
{
    /// <summary>
    /// The readout at <paramref name="position"/>: <c>MVA 3000 (9)</c>, the controlling sector's floor in feet MSL and its
    /// name, <paramref name="facilityId"/>'s chart winning where charts overlap; null where no sector of
    /// <paramref name="mva"/> covers the point.
    /// </summary>
    public static string? TextAt(MvaDatabase mva, LatLon position, string? facilityId) =>
        mva.FindSector(position, facilityId) is { } sector
            ? string.Create(CultureInfo.InvariantCulture, $"MVA {sector.FloorFtMsl} ({sector.Sector})")
            : null;

    /// <summary>
    /// The label at <paramref name="at"/>: the MVA readout <paramref name="mvaText"/>, a rule, then one row per slice of
    /// <paramref name="slices"/> highest first, each "{name} ({owner})" then its floor and ceiling as three-digit hundreds
    /// (SFC for 0, UNL for 999); the row whose ring holds <paramref name="aircraft"/> and whose band holds its altitude is
    /// the highlighted one, the higher where two bands share the altitude. Null when there is neither a readout nor a slice.
    /// </summary>
    public static ScopeMvaHover? Build(string? mvaText, IReadOnlyList<SectorSlice> slices, ScopeMvaAircraft? aircraft, SKPoint at)
    {
        if ((mvaText is null) && (slices.Count == 0))
        {
            return null;
        }

        var lines = new List<ScopeMvaLine>();
        if (mvaText is not null)
        {
            lines.Add(new ScopeMvaLine(mvaText, false));
            if (slices.Count > 0)
            {
                lines.Add(new ScopeMvaLine("", true));
            }
        }

        int? highlightIndex = AddRows(lines, slices, aircraft);
        return new ScopeMvaHover(lines, highlightIndex, at);
    }

    // Appends the slice rows, highest first, and returns the index in lines of the highlighted row, if any.
    private static int? AddRows(List<ScopeMvaLine> lines, IReadOnlyList<SectorSlice> slices, ScopeMvaAircraft? aircraft)
    {
        int nameWidth = 0;
        foreach (SectorSlice slice in slices)
        {
            nameWidth = Math.Max(nameWidth, NameOf(slice).Length);
        }

        int offset = lines.Count;
        int? highlightIndex = null;
        for (int i = 0; i < slices.Count; i++)
        {
            if ((highlightIndex is null) && Holds(slices[i], aircraft))
            {
                highlightIndex = offset + i;
            }

            lines.Add(new ScopeMvaLine(RowText(slices[i], nameWidth), false));
        }

        return highlightIndex;
    }

    private static string RowText(SectorSlice slice, int nameWidth) =>
        string.Create(CultureInfo.InvariantCulture, $"{NameOf(slice).PadRight(nameWidth)}  {Altitude(slice.MinAlt)}  {Altitude(slice.MaxAlt)}");

    private static string NameOf(SectorSlice slice) => $"{slice.SectorName} ({slice.Owner.Facility})";

    private static string Altitude(int hundreds) =>
        hundreds switch
        {
            0 => "SFC",
            SectorShelf.Unlimited => "UNL",
            _ => hundreds.ToString("D3", CultureInfo.InvariantCulture),
        };

    private static bool Holds(SectorSlice slice, ScopeMvaAircraft? aircraft) =>
        (aircraft is { } ac) && (slice.Holds(ac.AltitudeFt)) && (GeoMath.PointInRing(ac.Position, slice.Ring));
}

/// <summary>An aircraft the Ctrl-hover label may highlight: where it is and how high, in feet MSL.</summary>
/// <param name="Position">Its position.</param>
/// <param name="AltitudeFt">Its altitude in feet MSL.</param>
internal readonly record struct ScopeMvaAircraft(LatLon Position, double AltitudeFt);
