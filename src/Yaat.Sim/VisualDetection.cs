namespace Yaat.Sim;

/// <summary>
/// Reasons an attempted visual acquisition of an airport or another aircraft
/// can fail. These map directly to the ordered checks inside
/// <see cref="VisualDetection"/> and exist so RPO-facing messages can explain
/// exactly why the pilot cannot see the target.
/// </summary>
public enum VisualAcquisitionFailure
{
    /// <summary>Acquisition succeeded.</summary>
    None,

    /// <summary>Ownship is at or above the Class A floor (FL180). Airport only.</summary>
    InClassA,

    /// <summary>Ownship is at or above the reported ceiling — field is in IMC. Airport only.</summary>
    AboveCeiling,

    /// <summary>Ownship and target are on opposite sides of the cloud layer. Traffic only.</summary>
    MixedCeiling,

    /// <summary>
    /// Target bearing lies outside the ownship's ±110° field of view (a point target
    /// must fall inside the forward scan). Traffic only; the airport's own case is
    /// <see cref="AirportBehind"/>.
    /// </summary>
    BehindOwnship,

    /// <summary>During a turn, the high wing blocks the view of the target.</summary>
    OccludedByBank,

    /// <summary>Distance exceeds the reported visibility or the maximum detection range.</summary>
    OutOfRange,

    /// <summary>Airport-with-runway variant: ownship would have to overfly the field to reach the approach end.</summary>
    OppositeSideOfRunway,

    /// <summary>
    /// The airport bears more than 150° off the nose while ownship is at least 1.5 NM from it horizontally. Airport only.
    /// </summary>
    AirportBehind,
}

/// <summary>
/// Result of a visual acquisition attempt. Always carries the computed distance
/// and the maximum range used for the distance check so failure messages can
/// say "5 nm too far" instead of just "too far". For <see cref="VisualAcquisitionFailure.AboveCeiling"/>
/// and <see cref="VisualAcquisitionFailure.MixedCeiling"/> failures, <see cref="BindingLayer"/>
/// identifies the specific BKN/OVC layer that blocked the view so messages can
/// name it ("below BKN070" rather than "below the layer").
/// </summary>
public readonly record struct VisualAcquisitionResult(bool Acquired, VisualAcquisitionFailure Reason, double DistanceNm, double MaxRangeNm)
{
    public MetarParser.CloudLayer? BindingLayer { get; init; }

    public static VisualAcquisitionResult Success(double distanceNm, double maxRangeNm) =>
        new(true, VisualAcquisitionFailure.None, distanceNm, maxRangeNm);

    public static VisualAcquisitionResult Fail(VisualAcquisitionFailure reason, double distanceNm, double maxRangeNm) =>
        new(false, reason, distanceNm, maxRangeNm);

    public static VisualAcquisitionResult FailLayer(
        VisualAcquisitionFailure reason,
        double distanceNm,
        double maxRangeNm,
        MetarParser.CloudLayer bindingLayer
    ) => new(false, reason, distanceNm, maxRangeNm) { BindingLayer = bindingLayer };
}

/// <summary>
/// Determines whether an aircraft can visually acquire the airport or another aircraft,
/// per FAA 7110.65 §7-4-3 and AIM §5-4-23.
/// Bank angle occlusion per 7110.65 §7-4-4.c.2 NOTE 1 and AIM §4-4-15.
/// </summary>
public static class VisualDetection
{
    private const double SmToNm = 0.869;
    private const double ClassAFloorFt = 18000.0;

    // Tracking a target already foveated holds well past the range at which it could
    // have been found — the same finding-vs-tracking asymmetry that removes the
    // detection-range/hemisphere/bank gates from the maintain checks. AIM §8-1-6.c.2
    // would license 10:1; 1.25 is a deliberately small credit whose job is only to
    // suppress threshold chatter (gap and visibility are both continuous quantities,
    // and one tick of boundary noise irreversibly cancels a follow via
    // AirborneFollowHelper.CancelFollowHoldingLeg). Stateless by design: a
    // consecutive-tick debounce would need new serialized state for snapshots/replay.
    private const double MaintainVisibilityToleranceFactor = 1.25;

    // AIRPORT visibility envelope (never applied to point traffic targets, whose
    // detection is contrast- and resolution-limited — extended-object slant relief
    // does not transfer). Reported prevailing visibility is a systematically
    // pessimistic estimate of the flight visibility toward a lit runway complex:
    // it is the value equaled or exceeded over only HALF the horizon circle (AIM
    // §7-1-15.b — the paragraph's own example has one quadrant at 2 while the rest
    // is 3), and the LOWER of two observations is used when tower-level and
    // surface readings disagree (§7-1-15.c). 1.5 is deliberately bounded: in the
    // fully-immersed regime the pilot should not see the field materially beyond
    // the flight visibility they are required to maintain.
    private const double FlightVisibilityCreditFactor = 1.5;

    // Top of the presumed surface-based obscuration for the Koschmieder slab model
    // in AirportVisibilityRangeNm. Sub-10SM visibility is definitionally caused by
    // a surface-based phenomenon — fog, haze, smoke (AIM §7-1-15.a) — capped by the
    // boundary-layer mixing height. 3000 ft AGL is conservative against typical
    // continental haze tops (4000–6000 ft) and, being a divisor, the larger value
    // is the conservative choice; it also keeps the height credit inert at and
    // below the 2000 ft AGL IFR-visual downwind, where the aircraft is genuinely
    // inside the murk. A meteorological constant, not a regulatory one.
    private const double ObscurationTopFt = 3000.0;

    // Forward-hemisphere gates. Both start from AIM §8-1-6.c.2's ±100° eyes-only
    // arc and differ in head-turn credit. Traffic is a point target that must be
    // FOVEATED to be recognized (§8-1-6.c.2: an aircraft sharp in the foveal center
    // at 7 miles must be inside 7/10 mile to be recognized outside it), so it earns
    // a smaller credit than the airport: ±110° = the ±100° arc plus ~10°, against
    // the airport's +20°. RTIS is an alerted search by construction — 7110.65
    // §2-1-21.a hands the pilot a clock position — and the AIM's own recommended
    // scan starts "over the left shoulder" (§8-1-6.c.3, §8-1-8.j.1), so
    // aft-of-abeam looking is normal technique and a strict ±90° gate was too
    // tight. 110° is where head+eye yaw runs out for a seated, harnessed pilot
    // (~60° neck + ~45° eye), so it is a ceiling rather than a comfortable value —
    // it covers a 3 o'clock call fully and the near half of a 4 o'clock call.
    // The airport is a runway complex that only has to be within the field of
    // view, not foveated, and the FAA text puts no bearing limit on seeing it
    // (AIM 5-4-23.a; 7110.65 7-4-3.a and .f), so it counts as in view up to 150°
    // off the nose: a pilot moves around door posts and wings (§8-1-8.j.1) and
    // looks back over the shoulder through a downwind and abeam the numbers.
    // Inside AirportCloseInNm the angle test is skipped altogether: the pilot
    // looks down at the field, whose ARP bearing is meaningless there. Note the
    // visibility envelope below applies only under MetarParser.UnrestrictedVisibilitySm:
    // the 9SM-capped vs 10SM-uncapped step is deliberate, not a bug to smooth —
    // sub-10 visibility is definitionally an obscured air mass (AIM §7-1-15),
    // at-or-above-10 is a censored "10 or more" that asserts no limit.
    private const double TrafficForwardHemisphereDeg = 110.0;
    internal const double AirportViewLimitDeg = 150.0;
    private const double AirportCloseInNm = 1.5;

    // Approach-side window for the runway variant: the aircraft is on the approach
    // side or on a downwind/crosswind that can reasonably join.
    private const double ApproachSideLimitDeg = 120.0;

    // Geometric horizon = 1.23 * sqrt(eye-height in ft), in nm.
    // Half is a defensible upper bound for visual airport acquisition: full
    // horizon ignores haze, scan limits, and the field-of-view problem
    // (finding a small target in a wide sky). At 4,000 ft AGL this gives
    // ~39 nm; at 1,000 ft, ~19 nm; at 100 ft, ~6 nm — all reasonable.
    private const double HorizonNmPerSqrtFt = 1.23;
    private const double HorizonScaleFactor = 0.5;

    // Bank occlusion thresholds
    private const double MinBankForOcclusion = 15.0;
    private const double SteepBankThreshold = 25.0;
    private const double SteepBankAltBuffer = 1000.0;
    private const double ModerateBankAltBuffer = 500.0;
    private const double NoseConeDeg = 10.0;

    /// <summary>
    /// Attempts to visually acquire the airport. Pass <paramref name="bankAngleDeg"/> for
    /// initial acquisition checks; pass 0 for maintained-contact checks.
    /// <paramref name="airportSizeCapNm"/> is the maximum acquisition range driven by
    /// airport conspicuity (lighting, runway length, terrain backdrop) — see
    /// <see cref="VisualAcquisition.AirportSizeCapNm"/> for the canonical lookup.
    /// </summary>
    public static VisualAcquisitionResult TryAcquireAirport(
        AircraftState aircraft,
        double airportLat,
        double airportLon,
        double airportElevation,
        IReadOnlyList<MetarParser.CloudLayer>? layers,
        double? visibilitySm,
        double bankAngleDeg,
        double airportSizeCapNm
    )
    {
        return TryAcquireAirportCore(
            aircraft,
            airportLat,
            airportLon,
            airportElevation,
            layers,
            visibilitySm,
            runwayHeading: null,
            bankAngleDeg,
            airportSizeCapNm
        );
    }

    /// <summary>
    /// Attempts to visually acquire the airport for a specific runway. In addition to
    /// the basic visual checks, ensures the aircraft is on the approach side of the
    /// runway (not on the opposite side, where the pilot would need to overfly the
    /// field). Pass <paramref name="bankAngleDeg"/> for initial acquisition checks;
    /// pass 0 for maintained-contact checks. See <see cref="TryAcquireAirport"/> for
    /// <paramref name="airportSizeCapNm"/>.
    /// </summary>
    public static VisualAcquisitionResult TryAcquireAirportForRunway(
        AircraftState aircraft,
        double airportLat,
        double airportLon,
        double airportElevation,
        IReadOnlyList<MetarParser.CloudLayer>? layers,
        double? visibilitySm,
        TrueHeading runwayHeading,
        double bankAngleDeg,
        double airportSizeCapNm
    )
    {
        return TryAcquireAirportCore(
            aircraft,
            airportLat,
            airportLon,
            airportElevation,
            layers,
            visibilitySm,
            runwayHeading,
            bankAngleDeg,
            airportSizeCapNm
        );
    }

    /// <summary>
    /// Maintained-contact check for the airport, used after the pilot has already
    /// reported the field in sight. Runs ONLY weather-driven obstructions (Class A
    /// floor, BKN/OVC layer above the aircraft, and a flight-visibility collapse
    /// below the distance to the field); skips the target-finding geometric checks
    /// (AirportBehind, OppositeSideOfRunway, OccludedByBank, and the horizon /
    /// conspicuity range caps).
    ///
    /// Rationale: the airport is a multi-acre polygon the pilot is approaching or
    /// overflying. Once acquired, only weather can realistically obscure it. The
    /// initial-acquisition geometric checks (which use the airport reference point
    /// — a single lat/lon — as a proxy) produce false "lost sight of the field"
    /// reports as the aircraft crosses the threshold and the ARP falls behind the
    /// nose, even though the runway is directly under the cockpit.
    ///
    /// DistanceNm/MaxRangeNm in the result are zero (not meaningful for this
    /// regime) except on an <see cref="VisualAcquisitionFailure.OutOfRange"/>
    /// visibility failure, which carries the real distance and the visibility range.
    /// Callers should read <see cref="VisualAcquisitionResult.Acquired"/>,
    /// <see cref="VisualAcquisitionResult.Reason"/>, and <see cref="VisualAcquisitionResult.BindingLayer"/>.
    ///
    /// <paramref name="fieldDistanceNm"/> is the distance to the nearest salient part
    /// of the field — the minimum over the ARP and the assigned runway threshold ("field
    /// in sight" means seeing ANY salient part, so the nearest one governs). INVARIANT:
    /// it must never exceed the distance the acquisition path measured (the ARP), or the
    /// maintain check can manufacture a loss the acquisition geometry would not have
    /// allowed — at a sprawling field the assigned threshold can sit several nm FARTHER
    /// than the ARP, and a threshold-only datum would acquire-and-lose at 1 Hz with no
    /// weather change at all.
    /// </summary>
    public static VisualAcquisitionResult TryMaintainAirportContact(
        AircraftState aircraft,
        double airportElevation,
        IReadOnlyList<MetarParser.CloudLayer>? layers,
        double? visibilitySm,
        double fieldDistanceNm
    )
    {
        // Class A: no visual approaches at or above FL180 (7110.65 §7-2-1.a).
        // An aircraft that climbs back into Class A on a visual is a procedural
        // bust and should drop the visual clearance.
        if (aircraft.Altitude >= ClassAFloorFt)
        {
            return VisualAcquisitionResult.Fail(VisualAcquisitionFailure.InClassA, 0.0, 0.0);
        }

        // BKN/OVC layer between aircraft and ground obscures the field.
        MetarParser.CloudLayer? binding = FindBindingCeilingAbove(aircraft.Altitude, airportElevation, layers);
        if (binding is { } above)
        {
            return VisualAcquisitionResult.FailLayer(VisualAcquisitionFailure.AboveCeiling, 0.0, 0.0, above);
        }

        // Flight-visibility collapse: fog or heavy haze that leaves the field farther
        // away than the pilot can physically see genuinely breaks contact — unlike the
        // finding-geometry caps, this is weather (AIM §5-5-11.a.3: the pilot must "at
        // all times" have the airport or the preceding aircraft in sight). The envelope
        // is the same AirportVisibilityRangeNm the acquisition path uses (sharing one
        // function is what proves acquire-then-immediately-lose can never happen), with
        // the maintained-contact tracking credit on top.
        double altAgl = Math.Max(0, aircraft.Altitude - airportElevation);
        double visRangeNm = AirportVisibilityRangeNm(visibilitySm, altAgl) * MaintainVisibilityToleranceFactor;
        if (fieldDistanceNm > visRangeNm)
        {
            return VisualAcquisitionResult.Fail(VisualAcquisitionFailure.OutOfRange, fieldDistanceNm, visRangeNm);
        }

        return VisualAcquisitionResult.Success(0.0, 0.0);
    }

    /// <summary>
    /// Distance (nm) at which the FIELD can be seen through a surface-based obscuration,
    /// given the reported surface visibility and the observer's height above the field.
    /// Returns +infinity when visibility is at/above the censored METAR maximum
    /// ("10 or more" asserts no limit — AIM §7-1-15) or unreported.
    ///
    /// Koschmieder slab model: the obscuration occupies the surface layer up to
    /// <see cref="ObscurationTopFt"/>; for an observer at height h the line of sight to the
    /// field crosses <c>D × min(1, top/h)</c> of it, so contact holds while
    /// <c>D ≤ V_eff × max(1, h/top)</c>. Inside the layer this degenerates to the flat
    /// surface figure (with the <see cref="FlightVisibilityCreditFactor"/> pessimism
    /// correction); above it the envelope grows linearly with height — the familiar
    /// "can see straight down fine, nothing forward" phenomenon inverted. Used by BOTH
    /// the acquire and airport-maintain paths so the two can never disagree. Never
    /// applied to traffic targets.
    /// </summary>
    private static double AirportVisibilityRangeNm(double? visibilitySm, double heightAboveFieldFt)
    {
        if (visibilitySm is not { } vis || vis >= MetarParser.UnrestrictedVisibilitySm)
        {
            return double.PositiveInfinity;
        }

        double surfaceNm = vis * SmToNm;
        double layerRatio = Math.Max(1.0, heightAboveFieldFt / ObscurationTopFt);
        return surfaceNm * FlightVisibilityCreditFactor * layerRatio;
    }

    /// <summary>
    /// Attempts to visually acquire another aircraft. No FL180 gate — pilots can see
    /// traffic in Class A; only visual separation is prohibited (7110.65 §7-1-1).
    /// Pass <paramref name="bankAngleDeg"/> for initial acquisition checks; pass 0 for
    /// maintained-contact checks.
    /// </summary>
    public static VisualAcquisitionResult TryAcquireTraffic(
        AircraftState ownship,
        AircraftState target,
        IReadOnlyList<MetarParser.CloudLayer>? layers,
        double airportElevation,
        double? visibilitySm,
        double bankAngleDeg
    )
    {
        double distance = GeoMath.DistanceNm(ownship.Position, target.Position);
        double maxRange = WakeTurbulenceData.TrafficDetectionRangeNm(target.AircraftType, AircraftCategorization.Categorize(target.AircraftType));
        if (visibilitySm is { } trafficVis && trafficVis < MetarParser.UnrestrictedVisibilitySm)
        {
            maxRange = Math.Min(trafficVis * SmToNm, maxRange);
        }

        // Any BKN/OVC layer whose base lies strictly between the two altitudes
        // obstructs the line of sight. FEW/SCT have too many gaps to reliably block.
        MetarParser.CloudLayer? obstructing = FindObstructingLayerBetween(ownship.Altitude, target.Altitude, airportElevation, layers);
        if (obstructing is { } mixed)
        {
            return VisualAcquisitionResult.FailLayer(VisualAcquisitionFailure.MixedCeiling, distance, maxRange, mixed);
        }

        // Forward hemisphere check
        double bearing = GeoMath.BearingTo(ownship.Position, target.Position);
        double angleDiff = ownship.TrueHeading.AbsAngleTo(new TrueHeading(bearing));
        if (angleDiff > TrafficForwardHemisphereDeg)
        {
            return VisualAcquisitionResult.Fail(VisualAcquisitionFailure.BehindOwnship, distance, maxRange);
        }

        // Bank angle occlusion: high wing blocks view of targets on that side at/below altitude
        if (IsOccludedByBank(bankAngleDeg, ownship.TrueHeading, new TrueHeading(bearing), ownship.Altitude, target.Altitude))
        {
            return VisualAcquisitionResult.Fail(VisualAcquisitionFailure.OccludedByBank, distance, maxRange);
        }

        if (distance > maxRange)
        {
            return VisualAcquisitionResult.Fail(VisualAcquisitionFailure.OutOfRange, distance, maxRange);
        }

        return VisualAcquisitionResult.Success(distance, maxRange);
    }

    /// <summary>
    /// Maintained-contact check for traffic the pilot has already reported in sight.
    /// Runs ONLY the weather obstructions — a BKN/OVC layer lying between the two
    /// aircraft, or a flight-visibility collapse below the gap to the target — and
    /// skips the target-finding geometry: the type-based detection range,
    /// <see cref="VisualAcquisitionFailure.BehindOwnship"/>, <see cref="VisualAcquisitionFailure.OccludedByBank"/>.
    ///
    /// <para>
    /// Rationale mirrors <see cref="TryMaintainAirportContact"/>: the geometric checks model the
    /// problem of <em>finding</em> an unknown target in a wide sky. Once the pilot has called the
    /// traffic in sight (the RTIS gate FOLLOW requires) they are actively tracking a known point,
    /// and re-applying the acquisition-range / forward-hemisphere / bank-occlusion gates every tick
    /// produces false "lost sight" reports as the follower flies its own pattern turns or lag-pursues
    /// a lead that is still opening. A lead that merely pulls ahead is <em>increasing</em> separation,
    /// which is never a reason for the follower to break off — that is the controller's to re-sequence
    /// (AIM §5-5-12.a.2 / §4-4-14 NOTE: the pilot reports only when it genuinely cannot maintain
    /// visual contact).
    /// </para>
    ///
    /// <para>
    /// DistanceNm/MaxRangeNm in the result are zero (not meaningful for this regime) except on an
    /// <see cref="VisualAcquisitionFailure.OutOfRange"/> visibility failure, which carries the real
    /// distance and the visibility range — matching <see cref="TryMaintainAirportContact"/>. Callers
    /// should read <see cref="VisualAcquisitionResult.Acquired"/>,
    /// <see cref="VisualAcquisitionResult.Reason"/>, and <see cref="VisualAcquisitionResult.BindingLayer"/>.
    /// </para>
    /// </summary>
    public static VisualAcquisitionResult TryMaintainTrafficContact(
        AircraftState ownship,
        AircraftState target,
        IReadOnlyList<MetarParser.CloudLayer>? layers,
        double airportElevation,
        double? visibilitySm
    )
    {
        MetarParser.CloudLayer? obstructing = FindObstructingLayerBetween(ownship.Altitude, target.Altitude, airportElevation, layers);
        if (obstructing is { } mixed)
        {
            return VisualAcquisitionResult.FailLayer(VisualAcquisitionFailure.MixedCeiling, 0.0, 0.0, mixed);
        }

        // Flight-visibility collapse: a target farther away than the pilot can
        // physically see through fog or heavy haze is genuinely lost — this is
        // weather, not finding-geometry (AIM §5-5-11.a.3: the pilot must "at all
        // times" have the airport or the preceding aircraft in sight). Visibility at
        // or above the censored METAR maximum ("10 or more") asserts no limit
        // (AIM §7-1-15), and the type-based detection range deliberately does not
        // reapply here.
        if (visibilitySm is { } vis && vis < MetarParser.UnrestrictedVisibilitySm)
        {
            double distance = GeoMath.DistanceNm(ownship.Position, target.Position);
            double visRangeNm = vis * SmToNm * MaintainVisibilityToleranceFactor;
            if (distance > visRangeNm)
            {
                return VisualAcquisitionResult.Fail(VisualAcquisitionFailure.OutOfRange, distance, visRangeNm);
            }
        }

        return VisualAcquisitionResult.Success(0.0, 0.0);
    }

    /// <summary>
    /// Check if the target is occluded by the aircraft's bank angle.
    /// During a turn, the high wing blocks the view of targets on that side
    /// at or below the aircraft's altitude.
    /// Per 7110.65 §7-4-4.c.2 NOTE 1 ("belly-up configuration") and AIM §4-4-15.
    /// </summary>
    public static bool IsOccludedByBank(
        double bankAngleDeg,
        TrueHeading ownshipHeading,
        TrueHeading bearingToTarget,
        double ownshipAltitude,
        double targetAltitude
    )
    {
        double absBankDeg = Math.Abs(bankAngleDeg);
        if (absBankDeg < MinBankForOcclusion)
        {
            return false;
        }

        // Signed angle from nose to target: positive = right of nose, negative = left
        double signedAngle = ownshipHeading.SignedAngleTo(bearingToTarget);

        // Target near the nose (within windscreen cone) → always visible
        if (Math.Abs(signedAngle) < NoseConeDeg)
        {
            return false;
        }

        // High-wing side: right bank (bank > 0) → high wing is LEFT (target signedAngle < 0)
        // Left bank (bank < 0) → high wing is RIGHT (target signedAngle > 0)
        bool targetOnHighWingSide = (bankAngleDeg > 0 && signedAngle < 0) || (bankAngleDeg < 0 && signedAngle > 0);

        if (!targetOnHighWingSide)
        {
            return false;
        }

        // Altitude buffer: steeper banks occlude higher targets
        double altBuffer = absBankDeg >= SteepBankThreshold ? SteepBankAltBuffer : ModerateBankAltBuffer;
        return targetAltitude <= ownshipAltitude + altBuffer;
    }

    private static VisualAcquisitionResult TryAcquireAirportCore(
        AircraftState aircraft,
        double airportLat,
        double airportLon,
        double airportElevation,
        IReadOnlyList<MetarParser.CloudLayer>? layers,
        double? visibilitySm,
        TrueHeading? runwayHeading,
        double bankAngleDeg,
        double airportSizeCapNm
    )
    {
        double distance = GeoMath.DistanceNm(aircraft.Position, new LatLon(airportLat, airportLon));

        // Multi-factor acquisition range. Neither 7110.65 §7-4-3 nor AIM §5-4-23
        // prescribe a distance limit ("airport in sight" is the only criterion);
        // 7110.65 §7-4-3.g's own worked example asks a pilot to report an airport
        // in sight at 12 miles, and §7-4-3.f presumes the pilot hunts for a field
        // that is not yet visually obvious. We model the realistic limiters: the
        // slant-range visibility envelope (AirportVisibilityRangeNm — binds only
        // below the 10SM reporting maximum; without it a legally-clearable 1000/3
        // visual would cap field acquisition at ~2.6 nm and be unreachable), the
        // observer's geometric horizon scaled by HorizonScaleFactor (haze, scan,
        // field-of-view), and an airport-conspicuity cap (large hub vs GA field).
        double altAgl = Math.Max(0, aircraft.Altitude - airportElevation);
        double horizonNm = HorizonScaleFactor * HorizonNmPerSqrtFt * Math.Sqrt(altAgl);
        double maxRange = Math.Min(Math.Min(horizonNm, airportSizeCapNm), AirportVisibilityRangeNm(visibilitySm, altAgl));

        // Class A: no visual approaches at or above FL180 (7110.65 §7-2-1.a)
        if (aircraft.Altitude >= ClassAFloorFt)
        {
            return VisualAcquisitionResult.Fail(VisualAcquisitionFailure.InClassA, distance, maxRange);
        }

        // Aircraft must be below every BKN/OVC layer — if it's at or above any of
        // them, the deck obstructs the view of the field. Surface the lowest such
        // layer as the binding one so the failure message can name it.
        MetarParser.CloudLayer? binding = FindBindingCeilingAbove(aircraft.Altitude, airportElevation, layers);
        if (binding is { } above)
        {
            return VisualAcquisitionResult.FailLayer(VisualAcquisitionFailure.AboveCeiling, distance, maxRange, above);
        }

        // Field-of-view check: the airport is in view up to AirportViewLimitDeg off
        // the nose, and at any bearing inside AirportCloseInNm (see the constants above).
        double bearing = GeoMath.BearingTo(aircraft.Position, new LatLon(airportLat, airportLon));
        if (IsAirportBehind(aircraft.TrueHeading, bearing, distance))
        {
            return VisualAcquisitionResult.Fail(VisualAcquisitionFailure.AirportBehind, distance, maxRange);
        }

        // Bank angle occlusion: airport is always below the aircraft
        if (IsOccludedByBank(bankAngleDeg, aircraft.TrueHeading, new TrueHeading(bearing), aircraft.Altitude, airportElevation))
        {
            return VisualAcquisitionResult.Fail(VisualAcquisitionFailure.OccludedByBank, distance, maxRange);
        }

        if (distance > maxRange)
        {
            return VisualAcquisitionResult.Fail(VisualAcquisitionFailure.OutOfRange, distance, maxRange);
        }

        if ((runwayHeading is { } rwyHdg) && IsOnOppositeSideOfRunway(new LatLon(airportLat, airportLon), aircraft.Position, rwyHdg, distance))
        {
            return VisualAcquisitionResult.Fail(VisualAcquisitionFailure.OppositeSideOfRunway, distance, maxRange);
        }

        return VisualAcquisitionResult.Success(distance, maxRange);
    }

    // Inside AirportCloseInNm the pilot looks down at the field, so no bearing puts it behind.
    private static bool IsAirportBehind(TrueHeading heading, double bearingToAirport, double distanceNm) =>
        (distanceNm >= AirportCloseInNm) && (heading.AbsAngleTo(new TrueHeading(bearingToAirport)) > AirportViewLimitDeg);

    // Runway direction check: aircraft should not need to overfly the airport. The
    // bearing FROM the airport TO the aircraft should be within ApproachSideLimitDeg of
    // the runway's reciprocal (approach side). Inside AirportCloseInNm the aircraft is
    // over or beside the field, where that bearing says nothing about which side it is on.
    private static bool IsOnOppositeSideOfRunway(LatLon airport, LatLon aircraftPosition, TrueHeading runwayHeading, double distanceNm)
    {
        if (distanceNm < AirportCloseInNm)
        {
            return false;
        }

        double bearingFromAirport = GeoMath.BearingTo(airport, aircraftPosition);
        return runwayHeading.ToReciprocal().AbsAngleTo(new TrueHeading(bearingFromAirport)) > ApproachSideLimitDeg;
    }

    /// <summary>
    /// Returns the lowest BKN/OVC layer whose base MSL lies strictly between the
    /// two aircraft altitudes, i.e. one aircraft is below the layer and the other
    /// is at or above it. Returns null if no obstructing layer separates them.
    /// FEW and SCT layers are ignored — they have gaps and don't reliably block
    /// the line of sight.
    /// </summary>
    public static MetarParser.CloudLayer? FindObstructingLayerBetween(
        double altitudeMslA,
        double altitudeMslB,
        double airportElevation,
        IReadOnlyList<MetarParser.CloudLayer>? layers
    )
    {
        if (layers is null)
        {
            return null;
        }
        double low = Math.Min(altitudeMslA, altitudeMslB);
        double high = Math.Max(altitudeMslA, altitudeMslB);
        MetarParser.CloudLayer? binding = null;
        foreach (MetarParser.CloudLayer layer in layers)
        {
            if (layer.Cover is not (MetarParser.CloudCover.Broken or MetarParser.CloudCover.Overcast))
            {
                continue;
            }
            double baseMsl = layer.BaseFeetAgl + airportElevation;
            // Strictly between: low aircraft is genuinely below the base, high aircraft
            // is at or above it. Preserves the original "(A < base) != (B < base)" semantic.
            if (low < baseMsl && baseMsl <= high)
            {
                if (binding is null || layer.BaseFeetAgl < binding.BaseFeetAgl)
                {
                    binding = layer;
                }
            }
        }
        return binding;
    }

    /// <summary>
    /// Returns the lowest BKN/OVC layer that the aircraft is at or above. Any such
    /// layer blocks the view of the ground (and therefore the field) for an
    /// observer above it. Returns null if the aircraft is below every BKN/OVC
    /// layer — i.e. the view downward is clear.
    /// </summary>
    public static MetarParser.CloudLayer? FindBindingCeilingAbove(
        double altitudeMsl,
        double airportElevation,
        IReadOnlyList<MetarParser.CloudLayer>? layers
    )
    {
        if (layers is null)
        {
            return null;
        }
        MetarParser.CloudLayer? binding = null;
        foreach (MetarParser.CloudLayer layer in layers)
        {
            if (layer.Cover is not (MetarParser.CloudCover.Broken or MetarParser.CloudCover.Overcast))
            {
                continue;
            }
            double baseMsl = layer.BaseFeetAgl + airportElevation;
            if (altitudeMsl >= baseMsl)
            {
                if (binding is null || layer.BaseFeetAgl < binding.BaseFeetAgl)
                {
                    binding = layer;
                }
            }
        }
        return binding;
    }
}
