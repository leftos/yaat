using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Faa;

namespace Yaat.Sim.Data;

/// <summary>
/// Static lookup for per-type aircraft performance profiles.
/// Initialized once at startup from AircraftProfiles.json.
/// </summary>
public static class AircraftProfileDatabase
{
    private static readonly ILogger Log = SimLog.CreateLogger("AircraftProfileDatabase");

    private static Dictionary<string, AircraftProfile> _lookup = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, IReadOnlySet<string>> _overriddenFields = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, (double? VmoKts, double? Mmo)> _speedEnvelopeOverrides = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, (double? GroundAccelRate, double? RotateSpeed)> _takeoffOverrides = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, VmoBandPoint[]> _vmoBands = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> _siblingFallbackWarned = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lock SiblingFallbackWarnedLock = new();

    public static bool IsInitialized => _lookup.Count > 0;

    public static int Count => _lookup.Count;

    /// <summary>
    /// Initialize the lookup from base profiles (AircraftProfiles.json) plus authoritative
    /// partial overrides (AircraftProfileOverrides.json). Each override is merged onto its base
    /// profile — a direct profile, a sibling's profile, or a synthesized category baseline for a
    /// type that has neither (e.g. the SF50) — and the resulting effective profile is stored so
    /// <see cref="Get"/> works unchanged. Overridden field names are recorded for
    /// <see cref="IsOverridden"/> so the correction adapter can treat them as authoritative. An override on a type
    /// with neither a profile nor a sibling that sets only the takeoff figures (ground acceleration, rotation speed)
    /// stores them in a takeoff-only table instead, so the type gains no profile (the A388).
    ///
    /// An override may also correct FAA ACD data rather than the profile (the main-gear width); those corrections are
    /// applied to <see cref="FaaAircraftDatabase"/> in the same pass, so the ACD record the turn-about gear fit reads
    /// carries them.
    ///
    /// Requires <see cref="AircraftSiblingMap"/> and <see cref="AircraftCategorization"/> to be
    /// initialized first (sibling resolution and category-baseline synthesis depend on them).
    /// </summary>
    public static void Initialize(Dictionary<string, AircraftProfile> baseProfiles, IReadOnlyList<AircraftProfileOverride> overrides)
    {
        var lookup = new Dictionary<string, AircraftProfile>(baseProfiles, StringComparer.OrdinalIgnoreCase);
        var overriddenFields = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);
        var speedEnvelopeOverrides = new Dictionary<string, (double? VmoKts, double? Mmo)>(StringComparer.OrdinalIgnoreCase);
        var vmoBands = new Dictionary<string, VmoBandPoint[]>(StringComparer.OrdinalIgnoreCase);
        var takeoffOverrides = new Dictionary<string, (double? GroundAccelRate, double? RotateSpeed)>(StringComparer.OrdinalIgnoreCase);

        foreach (AircraftProfileOverride ov in overrides)
        {
            if (string.IsNullOrWhiteSpace(ov.TypeCode))
            {
                Log.SkippingAircraftProfileOverrideWithEmpty();
                continue;
            }

            string type = ov.TypeCode.Trim().ToUpperInvariant();

            if ((ov.Vmo is not null) || (ov.Mmo is not null))
            {
                speedEnvelopeOverrides[type] = (ov.Vmo, ov.Mmo);
            }

            if (ov.VmoBands is not null)
            {
                ValidateVmoBands(ov);
                vmoBands[type] = [.. ov.VmoBands];
            }

            (AircraftProfile baseProfile, bool hasOwnProfile) = ResolveBaseProfile(type, lookup, baseProfiles);
            (AircraftProfile merged, IReadOnlySet<string> fields) = ov.ApplyTo(baseProfile);
            if (fields.Count == 0)
            {
                // A data-only override (e.g. the main-gear width): it corrects the FAA ACD record in
                // FaaAircraftDatabase, so it must not fabricate a profile entry — the type keeps whatever profile
                // (its own or its sibling's) the layers above give it.
                continue;
            }

            if (IsTakeoffOnly(hasOwnProfile, fields))
            {
                // A type with neither a profile nor a sibling that carries only takeoff figures (the A388): merging
                // them would fabricate a synthesized category profile for it, so they go to the takeoff-only table
                // AircraftPerformance reads between the profile lookups and the category fallback.
                takeoffOverrides[type] = (ov.GroundAccelRate, ov.RotateSpeed);
                continue;
            }

            lookup[type] = merged;
            overriddenFields[type] = fields;
        }

        _lookup = lookup;
        _overriddenFields = overriddenFields;
        _speedEnvelopeOverrides = speedEnvelopeOverrides;
        _takeoffOverrides = takeoffOverrides;
        _vmoBands = vmoBands;
        AircraftPerformance.ClearSpeedEnvelopeCache();
        FaaAircraftDatabase.ApplyOverrides(overrides);
        ClearSiblingFallbackWarnings();
        Log.LoadedAircraftProfilesWithOverrides(_lookup.Count, overriddenFields.Count);
    }

    /// <summary>
    /// True if <paramref name="fieldName"/> (an <see cref="AircraftProfile"/> property name) was
    /// explicitly set by an override for this type. The correction adapter consults this to leave
    /// overridden fields un-rescaled — overrides are authoritative.
    /// </summary>
    public static bool IsOverridden(string? aircraftType, string fieldName)
    {
        if (string.IsNullOrEmpty(aircraftType))
        {
            return false;
        }

        string baseType = AircraftState.NormalizedBaseType(aircraftType);
        return _overriddenFields.TryGetValue(baseType, out IReadOnlySet<string>? set) && set.Contains(fieldName);
    }

    /// <summary>
    /// The Vmo (KCAS) and Mmo an override entry gives this exact type (TCDS or OpenAP figures), each null when the
    /// entry leaves it out; both null when the type has no such entry. No sibling fallback: the figures are per type.
    /// </summary>
    public static (double? VmoKts, double? Mmo) SpeedEnvelopeOverride(string? aircraftType)
    {
        if (string.IsNullOrEmpty(aircraftType))
        {
            return (null, null);
        }

        string baseType = AircraftState.NormalizedBaseType(aircraftType);
        return _speedEnvelopeOverrides.GetValueOrDefault(baseType);
    }

    /// <summary>
    /// The takeoff-roll figures (steady acceleration kt/s, rotation speed kt) an override entry gives this exact type,
    /// each null when the entry leaves it out; both null when the type has no such entry. These are the figures of a
    /// type with neither a profile nor a sibling (the A388), kept out of the profile merge so <see cref="Get"/> stays
    /// null for it. No sibling fallback, like <see cref="SpeedEnvelopeOverride"/>.
    /// </summary>
    public static (double? GroundAccelRate, double? RotateSpeed) TakeoffOverride(string? aircraftType)
    {
        if (string.IsNullOrEmpty(aircraftType))
        {
            return (null, null);
        }

        string baseType = AircraftState.NormalizedBaseType(aircraftType);
        return _takeoffOverrides.GetValueOrDefault(baseType);
    }

    /// <summary>
    /// The Vmo-by-altitude points an override entry gives this exact type (<see cref="AircraftProfileOverride.VmoBands"/>),
    /// or null when it gives none. No sibling fallback, like <see cref="SpeedEnvelopeOverride"/>. Callers must not modify
    /// the array.
    /// </summary>
    internal static VmoBandPoint[]? VmoBands(string? aircraftType)
    {
        if (string.IsNullOrEmpty(aircraftType))
        {
            return null;
        }

        string baseType = AircraftState.NormalizedBaseType(aircraftType);
        return _vmoBands.GetValueOrDefault(baseType);
    }

    /// <summary>
    /// Checks an override's <see cref="AircraftProfileOverride.VmoBands"/>, throwing an
    /// <see cref="InvalidOperationException"/> naming the type when it breaks a rule: at least one point, altitudes in
    /// non-decreasing order with at most two points at one altitude, every KIAS above zero, <see cref="AircraftProfileOverride.Vmo"/>
    /// equal to the largest KIAS, and the KIAS rising then falling, never rising again after a fall (so the lowest limit
    /// between two altitudes is at one of them). Does nothing for an override with no bands.
    /// </summary>
    internal static void ValidateVmoBands(AircraftProfileOverride ov)
    {
        if (ov.VmoBands is not { } points)
        {
            return;
        }

        string type = ov.TypeCode;
        if (points.Count == 0)
        {
            throw BandError(type, $"has no points");
        }

        bool fallen = false;
        for (int i = 0; i < points.Count; i++)
        {
            if (points[i].Kias <= 0)
            {
                throw BandError(type, $"has a non-positive KIAS at {points[i].AltitudeFt:F0} ft");
            }

            if (i == 0)
            {
                continue;
            }

            CheckBandStep(type, points, i, ref fallen);
        }

        double max = points.Max(p => p.Kias);
        if (ov.Vmo != max)
        {
            throw BandError(type, $"has a maximum of {max} kt but vmo is {(object?)ov.Vmo ?? "absent"}");
        }
    }

    /// <summary>Checks the point at <paramref name="i"/> against the one before it for <see cref="ValidateVmoBands"/>.</summary>
    private static void CheckBandStep(string type, IReadOnlyList<VmoBandPoint> points, int i, ref bool fallen)
    {
        VmoBandPoint prev = points[i - 1];
        VmoBandPoint cur = points[i];
        if (cur.AltitudeFt < prev.AltitudeFt)
        {
            throw BandError(type, $"goes down in altitude at {cur.AltitudeFt:F0} ft");
        }

        if ((i >= 2) && (cur.AltitudeFt == prev.AltitudeFt) && (points[i - 2].AltitudeFt == cur.AltitudeFt))
        {
            throw BandError(type, $"has more than two points at {cur.AltitudeFt:F0} ft");
        }

        if (cur.Kias < prev.Kias)
        {
            fallen = true;
        }
        else if ((cur.Kias > prev.Kias) && fallen)
        {
            throw BandError(type, $"rises again after a fall at {cur.AltitudeFt:F0} ft");
        }
    }

    private static InvalidOperationException BandError(string type, FormattableString problem) =>
        new($"Aircraft profile override {type}: vmoBands {FormattableString.Invariant(problem)}");

    /// <summary>
    /// The profile an override merges onto: the type's own profile, its sibling's (stamped with this type code), or a
    /// synthesized category baseline. <c>HasOwnProfile</c> is false for the baseline alone, so the caller can keep an
    /// entry that carries only takeoff figures out of the profile lookup.
    /// </summary>
    private static (AircraftProfile Base, bool HasOwnProfile) ResolveBaseProfile(
        string type,
        Dictionary<string, AircraftProfile> lookup,
        Dictionary<string, AircraftProfile> baseProfiles
    )
    {
        if (lookup.TryGetValue(type, out AircraftProfile? direct))
        {
            return (direct, true);
        }

        if (AircraftSiblingMap.TryResolve(type, out string? sibling) && baseProfiles.TryGetValue(sibling, out AircraftProfile? sibProfile))
        {
            return (sibProfile with { TypeCode = type }, true);
        }

        return (CategoryPerformance.BaselineProfile(AircraftCategorization.Categorize(type)) with { TypeCode = type }, false);
    }

    /// <summary>
    /// True when an override entry's merged fields go to the takeoff-only table rather than the profile lookup: the type
    /// has neither its own profile nor a sibling's (<paramref name="hasOwnProfile"/> false) and the entry sets nothing
    /// but the two takeoff figures — everything else an entry may carry (Vmo/Mmo, the note, the ACD gear-width
    /// correction) stays outside the profile merge.
    /// </summary>
    internal static bool IsTakeoffOnly(bool hasOwnProfile, IReadOnlySet<string> overriddenFields)
    {
        return (!hasOwnProfile)
            && overriddenFields.All(f => (f == nameof(AircraftProfile.GroundAccelRate)) || (f == nameof(AircraftProfile.RotateSpeed)));
    }

    /// <summary>
    /// Reset the per-type "used sibling fallback" warning set. Called when the
    /// sibling map is reloaded so a now-resolvable type warns again if it falls
    /// back to a different sibling in the new map.
    /// </summary>
    internal static void ClearSiblingFallbackWarnings()
    {
        lock (SiblingFallbackWarnedLock)
        {
            _siblingFallbackWarned.Clear();
        }
    }

    /// <summary>
    /// Get the performance profile for an ICAO type designator.
    /// Strips prefixes like "H/" and suffixes like "/L" automatically. Falls back
    /// to the sibling map (e.g. <c>B789 -&gt; B788</c>) if there is no direct hit.
    /// </summary>
    public static AircraftProfile? Get(string? aircraftType)
    {
        if (string.IsNullOrEmpty(aircraftType))
        {
            return null;
        }

        string baseType = AircraftState.NormalizedBaseType(aircraftType);
        if (_lookup.TryGetValue(baseType, out AircraftProfile? profile))
        {
            return profile;
        }

        if (AircraftSiblingMap.TryResolve(baseType, out string? sibling) && _lookup.TryGetValue(sibling, out AircraftProfile? sibProfile))
        {
            bool shouldWarn;
            lock (SiblingFallbackWarnedLock)
            {
                shouldWarn = _siblingFallbackWarned.Add(baseType);
            }

            if (shouldWarn)
            {
                Log.NoProfileForTypeUsingSibling(baseType, sibling);
            }
            return sibProfile;
        }

        return null;
    }

    /// <summary>
    /// Load profiles from a JSON file on disk.
    /// Returns a dictionary keyed by ICAO type code.
    /// </summary>
    public static Dictionary<string, AircraftProfile> LoadFromFile(string path)
    {
        string json = File.ReadAllText(path);
        List<AircraftProfile> profiles =
            JsonSerializer.Deserialize<List<AircraftProfile>>(json)
            ?? throw new InvalidOperationException($"Failed to deserialize aircraft profiles from {path}");

        var result = new Dictionary<string, AircraftProfile>(profiles.Count, StringComparer.OrdinalIgnoreCase);
        foreach (AircraftProfile profile in profiles)
        {
            result[profile.TypeCode] = profile;
        }

        return result;
    }

    /// <summary>
    /// Load authoritative partial overrides from a JSON file on disk. Returns an empty list when
    /// the file is absent so the caller can wire it unconditionally.
    /// </summary>
    public static IReadOnlyList<AircraftProfileOverride> LoadOverridesFromFile(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        string json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<List<AircraftProfileOverride>>(json)
            ?? throw new InvalidOperationException($"Failed to deserialize aircraft profile overrides from {path}");
    }
}

internal static partial class AircraftProfileDatabaseLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipping aircraft profile override with empty typeCode")]
    internal static partial void SkippingAircraftProfileOverrideWithEmpty(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded {Count} aircraft profiles ({OverrideCount} with overrides)")]
    internal static partial void LoadedAircraftProfilesWithOverrides(this ILogger logger, int count, int overrideCount);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "No profile for type {Type}; using sibling {Sibling}'s profile. Consider adding a real entry to AircraftProfiles.json."
    )]
    internal static partial void NoProfileForTypeUsingSibling(this ILogger logger, string type, string sibling);
}
