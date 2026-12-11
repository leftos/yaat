using System.Globalization;
using SkiaSharp;
using Yaat.Sim;

namespace Yaat.Client.Views.Map;

/// <summary>
/// One end of a range/bearing line. Either a fixed point on the map, or an aircraft the endpoint is
/// latched to — a latched endpoint is re-resolved to the aircraft's live position every frame, so the
/// line travels with the target.
/// </summary>
/// <param name="Callsign">Non-null when the endpoint is latched to an aircraft.</param>
/// <param name="FixedPosition">The map position when <paramref name="Callsign" /> is null; unused otherwise.</param>
/// <param name="Label">Display text for this end (callsign, fix name, or FRD).</param>
public readonly record struct RblEndpoint(string? Callsign, LatLon FixedPosition, string Label)
{
    /// <summary>True when this end follows an aircraft rather than staying put.</summary>
    public bool IsLatched => !string.IsNullOrEmpty(Callsign);

    /// <summary>An endpoint that follows <paramref name="callsign" />.</summary>
    public static RblEndpoint OnAircraft(string callsign) => new(callsign, default, callsign);

    /// <summary>An endpoint pinned to a fixed map position.</summary>
    public static RblEndpoint AtPoint(LatLon position, string label) => new(null, position, label);
}

/// <summary>Which map view a measurement belongs to. A line only renders in the view it was created in.</summary>
public enum RblView
{
    Ground,
    Scope,
}

/// <summary>
/// A placed range/bearing line occupying slot <paramref name="Slot" /> (1-based, as displayed), visible
/// only in <paramref name="View" />, and only on the one <paramref name="Surface" /> of the view that placed it: for a Scope,
/// the Scope window; null for every other view, whose one surface shows it.
/// </summary>
public sealed record RangeBearingLine(int Slot, RblEndpoint A, RblEndpoint B, RblView View, object? Surface);

/// <summary>
/// The first endpoint of a half-placed measurement, tagged with the view it was picked in and, for a Scope, the Scope window
/// that picked it (<paramref name="Surface" />; null for every other view). The surface is part of the anchor: two anchors
/// picked at one point on two Scope windows differ.
/// </summary>
public readonly record struct RblPendingAnchor(RblEndpoint Endpoint, RblView View, object? Surface)
{
    /// <summary>
    /// Whether the anchor belongs to <paramref name="view"/>'s <paramref name="surface"/>: the same view and, for a Scope, the
    /// same Scope window (null for every other view). Only the owning surface offers, completes, draws or cancels it.
    /// </summary>
    public bool BelongsTo(RblView view, object? surface) => (View == view) && ReferenceEquals(Surface, surface);
}

/// <summary>Live state of an aircraft an endpoint is latched to.</summary>
public readonly record struct RblTrack(LatLon Position, double? GroundSpeedKts);

/// <summary>Resolves a latched endpoint's callsign to its current position, or null if it is gone.</summary>
public delegate RblTrack? RblTrackLookup(string callsign);

/// <summary>Which units a view labels distances in.</summary>
public enum RblUnits
{
    /// <summary>Always nautical miles to two decimals (the Scopes).</summary>
    NauticalMiles,

    /// <summary>Feet below one mile, nautical miles above it (Ground View).</summary>
    FeetThenNauticalMiles,
}

/// <summary>A range/bearing line resolved to screen-ready geography for one frame.</summary>
/// <param name="Slot">1-based slot number, or 0 for the half-placed line following the cursor.</param>
/// <param name="ALatched">True when the first end follows an aircraft, so the renderer skips its marker.</param>
/// <param name="BLatched">True when the second end follows an aircraft.</param>
public sealed record ResolvedRbl(int Slot, LatLon A, LatLon B, string Label, bool ALatched, bool BLatched);

/// <summary>
/// The instructor's placed range/bearing lines. One store serves every map view (the Ground and the YAAT
/// Scope) — slot numbers are
/// globally unique, so <c>.rbl 3</c> is unambiguous — but each line is tagged with the view it was
/// created in and only renders there.
/// </summary>
/// <remarks>
/// Mirrors CRC STARS' <c>*T</c> tool: at most fifteen lines, each labelled with its slot number, each
/// endpoint either a fixed point or an aircraft it follows. UI-thread only — the render thread reads a
/// snapshot taken by <see cref="RangeBearingLineResolver" />, never this object.
/// </remarks>
public sealed class RangeBearingLineStore
{
    /// <summary>Slot ceiling, matching CRC STARS.</summary>
    public const int MaxLines = 15;

    private readonly RangeBearingLine?[] _slots = new RangeBearingLine?[MaxLines];

    /// <summary>Raised whenever the placed lines, the armed state, or the pending anchor change.</summary>
    public event Action? Changed;

    /// <summary>True while the tool is waiting for the user to pick endpoints.</summary>
    public bool IsArmed { get; private set; }

    /// <summary>The first endpoint once picked, while waiting for the second.</summary>
    public RblPendingAnchor? PendingAnchor { get; private set; }

    /// <summary>
    /// The id of the last anchor <see cref="SetAnchor"/> set; each anchor takes the next, so a holder can tell its own anchor
    /// from a later one with the same endpoint, view and surface.
    /// </summary>
    public long AnchorId { get; private set; }

    /// <summary>True when all <see cref="MaxLines" /> slots are occupied.</summary>
    public bool IsFull => LowestFreeSlotIndex() < 0;

    /// <summary>True when at least one line is placed.</summary>
    public bool HasLines
    {
        get
        {
            foreach (RangeBearingLine? slot in _slots)
            {
                if (slot is not null)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>The placed lines, ascending by slot number.</summary>
    public IReadOnlyList<RangeBearingLine> Lines
    {
        get
        {
            var result = new List<RangeBearingLine>(MaxLines);
            foreach (RangeBearingLine? slot in _slots)
            {
                if (slot is not null)
                {
                    result.Add(slot);
                }
            }

            return result;
        }
    }

    /// <summary>
    /// Arms the tool so the next map click picks the first endpoint. Returns false when every slot is
    /// already taken, so the caller can report it rather than arming a tool that cannot complete.
    /// </summary>
    public bool Arm()
    {
        if (IsFull)
        {
            return false;
        }

        IsArmed = true;
        PendingAnchor = null;
        Changed?.Invoke();
        return true;
    }

    /// <summary>Cancels the tool, discarding any half-placed line. Placed lines are kept.</summary>
    public void Disarm()
    {
        if (!IsArmed && PendingAnchor is null)
        {
            return;
        }

        IsArmed = false;
        PendingAnchor = null;
        Changed?.Invoke();
    }

    /// <summary>
    /// Picks the first endpoint. Returns false when every slot is taken — the anchor is not set, so the
    /// user is never left dragging a rubber band that cannot be committed. <paramref name="surface"/> is the Scope window that
    /// picked it, null for every other view.
    /// </summary>
    /// <exception cref="ArgumentException">A Scope anchor with no <paramref name="surface"/>.</exception>
    public bool SetAnchor(RblEndpoint anchor, RblView view, object? surface)
    {
        RequireScopeSurface(view, surface);
        if (IsFull)
        {
            return false;
        }

        IsArmed = true;
        PendingAnchor = new RblPendingAnchor(anchor, view, surface);
        AnchorId++;
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Picks the second endpoint and places the line in the lowest free slot. The line belongs to the
    /// view the anchor was picked in. Returns the slot number (1-based) or null when there was no anchor
    /// or no free slot.
    /// </summary>
    public int? Complete(RblEndpoint end)
    {
        if (PendingAnchor is not { } anchor)
        {
            return null;
        }

        int index = LowestFreeSlotIndex();
        if (index < 0)
        {
            return null;
        }

        int slot = index + 1;
        _slots[index] = new RangeBearingLine(slot, anchor.Endpoint, end, anchor.View, anchor.Surface);
        IsArmed = false;
        PendingAnchor = null;
        Changed?.Invoke();
        return slot;
    }

    /// <summary>
    /// Places a whole line at once, for the modifier-drag and text-command paths where both endpoints
    /// arrive together. <paramref name="surface"/> is the Scope window that placed it, null for every other view. Returns the
    /// slot number, or null when full. It drops the pending anchor and disarms the tool only when the placing surface owns the
    /// anchor (or there is none); an anchor another surface holds stays pending, with the tool armed.
    /// </summary>
    /// <exception cref="ArgumentException">A Scope line with no <paramref name="surface"/>.</exception>
    public int? Add(RblEndpoint a, RblEndpoint b, RblView view, object? surface)
    {
        RequireScopeSurface(view, surface);
        int index = LowestFreeSlotIndex();
        if (index < 0)
        {
            return null;
        }

        int slot = index + 1;
        _slots[index] = new RangeBearingLine(slot, a, b, view, surface);
        if ((PendingAnchor is not { } anchor) || anchor.BelongsTo(view, surface))
        {
            IsArmed = false;
            PendingAnchor = null;
        }

        Changed?.Invoke();
        return slot;
    }

    /// <summary>Removes the line in <paramref name="slot" /> (1-based). Returns false if it was empty.</summary>
    public bool Remove(int slot)
    {
        int index = slot - 1;
        if (index < 0 || index >= MaxLines || _slots[index] is null)
        {
            return false;
        }

        _slots[index] = null;
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Drops every line <paramref name="surface"/> placed and cancels the tool when that surface holds the pending anchor, as a
    /// Scope window closing does; other surfaces' lines and anchors are kept.
    /// </summary>
    public void RemoveSurface(object surface)
    {
        bool changed = false;
        for (int i = 0; i < MaxLines; i++)
        {
            if ((_slots[i] is { } line) && ReferenceEquals(line.Surface, surface))
            {
                _slots[i] = null;
                changed = true;
            }
        }

        if ((PendingAnchor is { } anchor) && ReferenceEquals(anchor.Surface, surface))
        {
            IsArmed = false;
            PendingAnchor = null;
            changed = true;
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Removes every line and cancels any pending pick.</summary>
    public void Clear()
    {
        bool changed = IsArmed || PendingAnchor is not null;
        for (int i = 0; i < MaxLines; i++)
        {
            if (_slots[i] is not null)
            {
                _slots[i] = null;
                changed = true;
            }
        }

        IsArmed = false;
        PendingAnchor = null;
        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Drops any line — and any pending anchor — latched to an aircraft that no longer exists, matching
    /// CRC's behaviour when a track is dropped. Call whenever the aircraft list changes.
    /// </summary>
    public void PruneMissing(Func<string, bool> aircraftExists)
    {
        bool changed = false;
        for (int i = 0; i < MaxLines; i++)
        {
            if (_slots[i] is not { } line)
            {
                continue;
            }

            if (IsMissing(line.A, aircraftExists) || IsMissing(line.B, aircraftExists))
            {
                _slots[i] = null;
                changed = true;
            }
        }

        if (PendingAnchor is { } anchor && IsMissing(anchor.Endpoint, aircraftExists))
        {
            PendingAnchor = null;
            changed = true;
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private static void RequireScopeSurface(RblView view, object? surface)
    {
        if ((view == RblView.Scope) && (surface is null))
        {
            throw new ArgumentException("A Scope measurement needs the Scope window that placed it", nameof(surface));
        }
    }

    private static bool IsMissing(RblEndpoint endpoint, Func<string, bool> aircraftExists) =>
        endpoint.Callsign is { } callsign && !aircraftExists(callsign);

    private int LowestFreeSlotIndex()
    {
        for (int i = 0; i < MaxLines; i++)
        {
            if (_slots[i] is null)
            {
                return i;
            }
        }

        return -1;
    }
}

/// <summary>
/// Builds the label a range/bearing line carries: magnetic bearing, distance, an optional time-to-go,
/// and the slot number.
/// </summary>
/// <remarks>
/// Follows CRC STARS' format (<c>DisplayElementRangeBearingLines.Render</c>), with one deliberate
/// difference: the bearing is zero-padded to three digits, which is how bearings are written
/// everywhere else in YAAT. A bearing of zero renders as <c>360</c>, matching CRC's
/// <c>NavCalc.NormalizeHeading</c>.
/// </remarks>
public static class RangeBearingLineFormatter
{
    private const double MaxDisplayNm = 999.99;
    private const int MaxDisplayMinutes = 99;

    /// <summary>
    /// Formats one line's label.
    /// </summary>
    /// <param name="distanceNm">Great-circle distance between the endpoints.</param>
    /// <param name="magneticBearing">Bearing from the first endpoint to the second, in magnetic degrees.</param>
    /// <param name="minutesToGo">
    /// Time for the moving endpoint to reach the fixed one, or null when the pair does not qualify —
    /// CRC shows it only when exactly one end is an aircraft with groundspeed.
    /// </param>
    /// <param name="slot">1-based slot number, or null while the line is still being placed.</param>
    /// <param name="units">Which units this view labels distance in.</param>
    public static string Format(double distanceNm, double magneticBearing, int? minutesToGo, int? slot, RblUnits units)
    {
        string bearing = FormatBearing(magneticBearing);
        string distance = FormatDistance(distanceNm, units);

        string label = $"{bearing}/{distance}";
        if (minutesToGo is { } minutes)
        {
            label += $"/{(minutes > MaxDisplayMinutes ? "##" : minutes.ToString("0", CultureInfo.InvariantCulture))}";
        }

        if (slot is { } number)
        {
            label += $"-{number}";
        }

        return label;
    }

    /// <summary>Rounds to whole degrees and renders zero as 360, as bearings are read aloud.</summary>
    private static string FormatBearing(double magneticBearing)
    {
        double normalized = ((magneticBearing % 360.0) + 360.0) % 360.0;
        int rounded = (int)Math.Round(normalized, MidpointRounding.AwayFromZero);
        if (rounded <= 0 || rounded > 360)
        {
            rounded = rounded <= 0 ? rounded + 360 : rounded - 360;
        }

        return rounded.ToString("000", CultureInfo.InvariantCulture);
    }

    private static string FormatDistance(double distanceNm, RblUnits units)
    {
        if (units == RblUnits.FeetThenNauticalMiles && distanceNm < 1.0)
        {
            int feet = (int)Math.Round(distanceNm * GeoMath.FeetPerNm, MidpointRounding.AwayFromZero);
            return $"{feet:N0} ft";
        }

        string nm = distanceNm > MaxDisplayNm ? "###.##" : distanceNm.ToString("0.00", CultureInfo.InvariantCulture);
        return units == RblUnits.FeetThenNauticalMiles ? $"{nm} NM" : nm;
    }

    /// <summary>
    /// Time for a moving endpoint to cover <paramref name="distanceNm" />, or null when the pair does not
    /// qualify: CRC shows it only when exactly one end is an aircraft and it has a positive groundspeed.
    /// </summary>
    public static int? MinutesToGo(RblTrack? a, RblTrack? b, double distanceNm)
    {
        RblTrack? mover = (a, b) switch
        {
            ({ } track, null) => track,
            (null, { } track) => track,
            _ => (RblTrack?)null,
        };

        if (mover is not { GroundSpeedKts: > 0 } moving)
        {
            return null;
        }

        return (int)Math.Round(distanceNm / moving.GroundSpeedKts!.Value * 60.0, MidpointRounding.AwayFromZero);
    }
}

/// <summary>
/// Turns the placed lines into per-frame geometry and labels. Called on the UI thread while building a
/// canvas render snapshot; the result is immutable and safe to hand to the render thread.
/// </summary>
public static class RangeBearingLineResolver
{
    /// <summary>
    /// Resolves the placed lines belonging to <paramref name="view" /> against the current aircraft
    /// positions. Lines created in another view are skipped — a measurement only renders where it was
    /// taken, and so is a line placed on another <paramref name="surface" /> of the view (another Scope window's); a view with
    /// one surface passes null, as its lines carry. Lines latched to an aircraft that has gone are skipped for this frame
    /// rather than drawn at a stale position.
    /// </summary>
    public static List<ResolvedRbl> Resolve(
        IReadOnlyList<RangeBearingLine> lines,
        RblTrackLookup lookup,
        RblUnits units,
        RblView view,
        object? surface
    )
    {
        var result = new List<ResolvedRbl>(lines.Count);
        foreach (RangeBearingLine line in lines)
        {
            if ((line.View != view) || !ReferenceEquals(line.Surface, surface))
            {
                continue;
            }

            if (ResolveOne(line.A, lookup) is not { } a || ResolveOne(line.B, lookup) is not { } b)
            {
                continue;
            }

            string label = BuildLabel(a, b, line.Slot, units);
            result.Add(new ResolvedRbl(line.Slot, a.Position, b.Position, label, line.A.IsLatched, line.B.IsLatched));
        }

        return result;
    }

    /// <summary>
    /// Resolves the half-placed line the user is dragging: from the pending anchor to the cursor. Returns
    /// null when nothing is pending or the anchored aircraft has gone.
    /// </summary>
    public static ResolvedRbl? ResolvePending(RblEndpoint? anchor, LatLon cursor, RblTrackLookup lookup, RblUnits units)
    {
        if (anchor is not { } endpoint || ResolveOne(endpoint, lookup) is not { } a)
        {
            return null;
        }

        (LatLon Position, RblTrack? Track) b = (Position: cursor, Track: (RblTrack?)null);
        return new ResolvedRbl(0, a.Position, cursor, BuildLabel(a, b, null, units), endpoint.IsLatched, false);
    }

    private static string BuildLabel((LatLon Position, RblTrack? Track) a, (LatLon Position, RblTrack? Track) b, int? slot, RblUnits units)
    {
        double distanceNm = GeoMath.DistanceNm(a.Position, b.Position);
        double trueBearing = GeoMath.BearingTo(a.Position, b.Position);

        // Both views are magnetic-north-up, so the bearing is read as magnetic. Declination is taken at
        // the origin end, which is where a controller would be reading the bearing from.
        double magnetic = MagneticDeclination.TrueToMagnetic(trueBearing, a.Position);
        int? minutes = RangeBearingLineFormatter.MinutesToGo(a.Track, b.Track, distanceNm);
        return RangeBearingLineFormatter.Format(distanceNm, magnetic, minutes, slot, units);
    }

    private static (LatLon Position, RblTrack? Track)? ResolveOne(RblEndpoint endpoint, RblTrackLookup lookup)
    {
        if (endpoint.Callsign is not { } callsign)
        {
            return (endpoint.FixedPosition, null);
        }

        return lookup(callsign) is { } track ? (track.Position, track) : null;
    }
}

/// <summary>
/// Keeps a measurement's label readable: anchors it at the far endpoint when that is on-screen, otherwise
/// where the line leaves the viewport (<see cref="RblReadoutPlacement"/> places it around that anchor), and
/// clamps the placed label so the whole text fits inside the viewport.
/// </summary>
public static class RblLabelPlacement
{
    /// <summary>Minimum gap kept between the label and the viewport edge.</summary>
    private const float EdgePad = 2f;

    /// <summary>
    /// The point a label is placed around: the far endpoint B when it is on-screen (or the viewport has no size yet),
    /// otherwise where the line leaves the viewport toward B; null when no part of the line is inside the viewport.
    /// </summary>
    public static (float X, float Y)? Anchor(float ax, float ay, float bx, float by, float viewWidth, float viewHeight)
    {
        if ((viewWidth < 1f) || (viewHeight < 1f) || IsInside(bx, by, viewWidth, viewHeight))
        {
            return (bx, by);
        }

        return ExitPointNearestB(ax, ay, bx, by, viewWidth, viewHeight);
    }

    /// <summary>Moves a placed label rect (bottom on the baseline) the least distance that keeps all of it inside the viewport.</summary>
    public static SKRect ClampIntoView(SKRect rect, float viewWidth, float viewHeight)
    {
        if ((viewWidth < 1f) || (viewHeight < 1f))
        {
            return rect;
        }

        float left = Math.Clamp(rect.Left, EdgePad, Math.Max(EdgePad, viewWidth - rect.Width - EdgePad));
        float bottom = Math.Clamp(rect.Bottom, rect.Height + EdgePad, Math.Max(rect.Height + EdgePad, viewHeight - EdgePad));
        return new SKRect(left, bottom - rect.Height, left + rect.Width, bottom);
    }

    private static bool IsInside(float x, float y, float width, float height) => (x >= 0f) && (x <= width) && (y >= 0f) && (y <= height);

    /// <summary>
    /// Liang–Barsky clip of the segment A→B against the viewport rectangle, returning the clipped point
    /// nearest B — where the line visually leaves the screen heading toward the off-screen endpoint.
    /// Null when the segment never crosses the viewport.
    /// </summary>
    private static (float X, float Y)? ExitPointNearestB(float ax, float ay, float bx, float by, float width, float height)
    {
        float dx = bx - ax;
        float dy = by - ay;
        float t0 = 0f;
        float t1 = 1f;

        Span<float> p = [-dx, dx, -dy, dy];
        Span<float> q = [ax, width - ax, ay, height - ay];
        for (int i = 0; i < 4; i++)
        {
            if (Math.Abs(p[i]) < 1e-9f)
            {
                if (q[i] < 0f)
                {
                    return null;
                }

                continue;
            }

            float t = q[i] / p[i];
            if (p[i] < 0f)
            {
                t0 = Math.Max(t0, t);
            }
            else
            {
                t1 = Math.Min(t1, t);
            }

            if (t0 > t1)
            {
                return null;
            }
        }

        return (ax + (t1 * dx), ay + (t1 * dy));
    }
}

/// <summary>Finds which drawn measurement the cursor is pointing at, for the "remove" menu item.</summary>
public static class RangeBearingHitTest
{
    /// <summary>
    /// Returns the slot number of the measurement whose drawn line passes nearest <paramref name="x" />/
    /// <paramref name="y" /> within <paramref name="maxPixels" />, or null when none is close enough.
    /// </summary>
    public static int? NearestSlot(IReadOnlyList<ResolvedRbl> lines, MapViewport viewport, float x, float y, float maxPixels)
    {
        int? best = null;
        float bestDistance = maxPixels;

        foreach (ResolvedRbl line in lines)
        {
            (float ax, float ay) = viewport.LatLonToScreen(line.A.Lat, line.A.Lon);
            (float bx, float by) = viewport.LatLonToScreen(line.B.Lat, line.B.Lon);
            float distance = DistanceToSegment(x, y, ax, ay, bx, by);
            if (distance <= bestDistance)
            {
                bestDistance = distance;
                best = line.Slot;
            }
        }

        return best;
    }

    private static float DistanceToSegment(float px, float py, float ax, float ay, float bx, float by)
    {
        float dx = bx - ax;
        float dy = by - ay;
        float lengthSquared = (dx * dx) + (dy * dy);
        if (lengthSquared < 1e-6f)
        {
            return MathF.Sqrt(((px - ax) * (px - ax)) + ((py - ay) * (py - ay)));
        }

        float t = Math.Clamp((((px - ax) * dx) + ((py - ay) * dy)) / lengthSquared, 0f, 1f);
        float cx = ax + (t * dx);
        float cy = ay + (t * dy);
        return MathF.Sqrt(((px - cx) * (px - cx)) + ((py - cy) * (py - cy)));
    }
}
