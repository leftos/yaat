using System.Collections.Concurrent;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Faa;

namespace Yaat.Sim;

/// <summary>
/// Unified aircraft performance lookup: per-type profiles (AircraftProfiles.json) with
/// category-based fallback (CategoryPerformance). Replaces direct CategoryPerformance
/// calls for profile-covered fields (climb/descent rates, speeds, accel/decel, turn rate).
///
/// Profile values for approach speeds, climb speeds, pattern speeds, and climb rates can
/// be corrected at runtime via an <see cref="IProfileCorrectionAdapter"/>. The default
/// adapter passes values through unchanged; call <see cref="SetProfileCorrectionAdapter"/>
/// at startup to install a correction adapter (e.g. <see cref="EurocontrolProfileCorrectionAdapter"/>).
/// </summary>
public static class AircraftPerformance
{
    /// <summary>
    /// The headroom a decaying type (<see cref="DecaysToCeiling(string)"/>) may climb above its profile rate at its present altitude
    /// when a phase, the instructor or a planner commands a rate: no faster than this multiple of what the type can do there.
    /// </summary>
    public const double DecayingClimbRateHeadroom = 1.15;

    private const double Fl150Ft = 15000;
    private const double Fl240Ft = 24000;
    private const double PistonCeilingClimbFpm = 100;
    private const double TurbopropCeilingClimbMinFpm = 300;

    private static IProfileCorrectionAdapter _correctionAdapter = new PassthroughProfileCorrectionAdapter();

    /// <summary>
    /// Install a profile correction adapter. Call once at startup before any performance
    /// lookups. Pass null to revert to the default pass-through adapter.
    /// </summary>
    public static void SetProfileCorrectionAdapter(IProfileCorrectionAdapter? adapter)
    {
        _correctionAdapter = adapter ?? new PassthroughProfileCorrectionAdapter();
        ClearSpeedEnvelopeCache();
    }

    /// <summary>
    /// Resolve a speed value that may be Mach (values &lt; 1.0) to IAS at the given altitude.
    /// Values &gt;= 1.0 are treated as KIAS and returned as-is.
    /// </summary>
    public static double ResolveSpeed(double value, double altitudeFt) => IsMach(value) ? WindInterpolator.MachToIas(value, altitudeFt) : value;

    /// <summary>
    /// Linear interpolation between altitude-based breakpoints.
    /// Breakpoints must be sorted ascending by altitude.
    /// Clamps to first/last value outside the breakpoint range.
    /// Skips breakpoints with zero values (aircraft can't reach that altitude).
    /// </summary>
    public static double InterpolateByAltitude(double altitudeFt, ReadOnlySpan<(double Alt, double Value)> breakpoints)
    {
        // Find the last non-zero breakpoint as effective ceiling
        int lastValid = -1;
        for (int i = 0; i < breakpoints.Length; i++)
        {
            if (breakpoints[i].Value > 0)
            {
                lastValid = i;
            }
        }

        if (lastValid < 0)
        {
            return 0;
        }

        // Find first non-zero breakpoint
        int firstValid = 0;
        for (int i = 0; i < breakpoints.Length; i++)
        {
            if (breakpoints[i].Value > 0)
            {
                firstValid = i;
                break;
            }
        }

        if (altitudeFt <= breakpoints[firstValid].Alt)
        {
            return breakpoints[firstValid].Value;
        }

        if (altitudeFt >= breakpoints[lastValid].Alt)
        {
            return breakpoints[lastValid].Value;
        }

        // Find surrounding valid breakpoints and lerp
        for (int i = firstValid; i < lastValid; i++)
        {
            int next = i + 1;
            // Skip zero-value breakpoints
            while (next <= lastValid && breakpoints[next].Value <= 0)
            {
                next++;
            }

            if (next > lastValid)
            {
                return breakpoints[i].Value;
            }

            if (altitudeFt <= breakpoints[next].Alt)
            {
                double range = breakpoints[next].Alt - breakpoints[i].Alt;
                if (range <= 0)
                {
                    return breakpoints[i].Value;
                }

                double t = (altitudeFt - breakpoints[i].Alt) / range;
                return breakpoints[i].Value + t * (breakpoints[next].Value - breakpoints[i].Value);
            }
        }

        return breakpoints[lastValid].Value;
    }

    /// <summary>
    /// True when the type's profile climb rate decays to its service ceiling: a profile exists and its climbRateFinal is 0
    /// (pistons, turboprops and the H60). The one judge of "decaying type" for <see cref="ClimbRate"/> and the physics that
    /// clamp a climb at the ceiling and cap a commanded climb rate to what the type can do.
    /// </summary>
    public static bool DecaysToCeiling(string aircraftType) => (AircraftProfileDatabase.Get(aircraftType) is { } p) && DecaysToCeiling(p);

    /// <summary>
    /// The service ceiling of a type whose climb rate decays to it (<see cref="DecaysToCeiling(string)"/>), from one profile lookup;
    /// null for any other type.
    /// </summary>
    public static double? DecayingCeilingFt(string aircraftType) =>
        ((AircraftProfileDatabase.Get(aircraftType) is { } p) && DecaysToCeiling(p)) ? p.Ceiling : null;

    private static bool DecaysToCeiling(AircraftProfile p) => p.ClimbRateFinal == 0;

    public static double ClimbRate(string aircraftType, AircraftCategory cat, double altitudeFt)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        if (p is null)
        {
            return CategoryPerformance.ClimbRate(cat, altitudeFt);
        }

        FaaAircraftRecord? acd = FaaAircraftDatabase.Get(aircraftType);
        double correctedInitial = _correctionAdapter.ClimbRateInitial(p, acd);
        if (DecaysToCeiling(p))
        {
            return DecayingClimbRate(p, cat, correctedInitial, altitudeFt);
        }

        ReadOnlySpan<(double, double)> breakpoints =
        [
            (0, correctedInitial),
            (15000, p.ClimbRateFl150),
            (24000, p.ClimbRateFl240),
            (p.Ceiling, p.ClimbRateFinal),
        ];
        return InterpolateByAltitude(altitudeFt, breakpoints);
    }

    /// <summary>
    /// The climb rate of a type whose climbRateFinal is 0 (<see cref="DecaysToCeiling(string)"/>): linear from the corrected initial
    /// rate at 0 ft through each upper band (FL150, FL240) that is set and below the ceiling, to the floor rate
    /// (<see cref="CeilingFloorRate"/>) at the ceiling itself; 0 above it. The physics level a decaying type at its ceiling
    /// (<c>FlightPhysics.CeilingClimbGoal</c>), so the floor rate never carries it past.
    /// </summary>
    private static double DecayingClimbRate(AircraftProfile p, AircraftCategory cat, double correctedInitial, double altitudeFt)
    {
        if (altitudeFt > p.Ceiling)
        {
            return 0;
        }

        Span<(double Alt, double Value)> anchors = stackalloc (double, double)[4];
        int count = 0;
        anchors[count++] = (0, correctedInitial);
        if ((p.ClimbRateFl150 > 0) && (Fl150Ft < p.Ceiling))
        {
            anchors[count++] = (Fl150Ft, p.ClimbRateFl150);
        }

        if ((p.ClimbRateFl240 > 0) && (Fl240Ft < p.Ceiling))
        {
            anchors[count++] = (Fl240Ft, p.ClimbRateFl240);
        }

        anchors[count] = (p.Ceiling, CeilingFloorRate(p, cat, anchors[count - 1].Value));
        count++;
        return InterpolateByAltitude(altitudeFt, anchors[..count]);
    }

    /// <summary>
    /// The climb rate a decaying type still makes at its service ceiling: 100 fpm for a helicopter (checked first) and for any
    /// category but turboprop, and max(300, half the last anchor below the ceiling) for the turboprop category.
    /// </summary>
    private static double CeilingFloorRate(AircraftProfile p, AircraftCategory cat, double lastAnchorFpm) =>
        (p.IsHelo || (cat != AircraftCategory.Turboprop)) ? PistonCeilingClimbFpm : Math.Max(TurbopropCeilingClimbMinFpm, lastAnchorFpm * 0.5);

    public static double DescentRate(string aircraftType, AircraftCategory cat, double altitudeFt)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        if (p is null)
        {
            return CategoryPerformance.DescentRate(cat);
        }

        // "Initial" is the initial descent *from cruise* (the gentle top-of-descent pushover)
        // and "Approach" the below-FL100 segment — the Eurocontrol source data reads top-down,
        // mirroring the DescentSpeed ladder below. B738: approach 1500 / FL100 3500 / initial 800.
        ReadOnlySpan<(double, double)> breakpoints = [(0, p.DescentRateApproach), (10000, p.DescentRateFl100), (p.Ceiling, p.DescentRateInitial)];
        return InterpolateByAltitude(altitudeFt, breakpoints);
    }

    /// <summary>
    /// Altitude-aware climb speed schedule (KIAS). Respects 250kt limit below 10k unless waived.
    /// </summary>
    public static double ClimbSpeed(string aircraftType, AircraftCategory cat, double altitudeFt)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        if (p is null)
        {
            return CategoryPerformance.DefaultSpeed(cat, altitudeFt);
        }

        double speed = ClimbScheduleIas(aircraftType, p, altitudeFt);

        // A Mach-final profile holds CAS to the crossover, then flies the Mach; the crossover can sit below FL240.
        if (IsMach(p.ClimbSpeedFinal))
        {
            speed = Math.Min(speed, WindInterpolator.MachToIas(p.ClimbSpeedFinal, altitudeFt));
        }

        if (altitudeFt < 10000 && !p.IsSpeedLimitWaived)
        {
            speed = Math.Min(speed, 250);
        }

        return speed;
    }

    /// <summary>
    /// Altitude-aware descent speed schedule (KIAS). Respects 250kt limit below 10k unless waived.
    /// </summary>
    public static double DescentSpeed(string aircraftType, AircraftCategory cat, double altitudeFt)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        if (p is null)
        {
            return CategoryPerformance.DefaultSpeed(cat, altitudeFt);
        }

        // Above 10,000 ft a Mach-initial profile flies its Mach down to the crossover, then holds its FL100 CAS.
        if ((altitudeFt > 10000) && IsMach(p.DescentSpeedInitial) && (p.DescentSpeedFl100 > 0))
        {
            return CasThenMach(p.DescentSpeedFl100, 10000, p.DescentSpeedInitial, altitudeFt);
        }

        FaaAircraftRecord? acd = FaaAircraftDatabase.Get(aircraftType);
        double correctedIas = _correctionAdapter.InitialApproachSpeed(p, acd);

        ReadOnlySpan<(double, double)> breakpoints =
        [
            (0, correctedIas),
            (10000, ResolveSpeed(p.DescentSpeedFl100, 10000)),
            (p.Ceiling, ResolveSpeed(p.DescentSpeedInitial, altitudeFt)),
        ];
        double speed = InterpolateByAltitude(altitudeFt, breakpoints);

        if (altitudeFt < 10000 && !p.IsSpeedLimitWaived)
        {
            speed = Math.Min(speed, 250);
        }

        return speed;
    }

    /// <summary>
    /// The climb schedule's band IAS before the Mach cap: a Mach-final profile holds its FL240 CAS above FL240,
    /// otherwise the altitude breakpoints are interpolated.
    /// </summary>
    private static double ClimbScheduleIas(string aircraftType, AircraftProfile p, double altitudeFt)
    {
        if ((altitudeFt > 24000) && IsMach(p.ClimbSpeedFinal) && (p.ClimbSpeedFl240 > 0))
        {
            return ResolveSpeed(p.ClimbSpeedFl240, 24000);
        }

        FaaAircraftRecord? acd = FaaAircraftDatabase.Get(aircraftType);
        double correctedInitial = _correctionAdapter.ClimbSpeedInitial(p, acd);

        ReadOnlySpan<(double, double)> breakpoints =
        [
            (0, correctedInitial),
            (15000, ResolveSpeed(p.ClimbSpeedFl150, 15000)),
            (24000, ResolveSpeed(p.ClimbSpeedFl240, 24000)),
            (p.Ceiling, ResolveSpeed(p.ClimbSpeedFinal, altitudeFt)),
        ];
        return InterpolateByAltitude(altitudeFt, breakpoints);
    }

    private static bool IsMach(double value) => (value > 0) && (value < 1.0);

    /// <summary>
    /// The constant-CAS/constant-Mach schedule (BADA 3): the band CAS until it reaches the Mach at the crossover
    /// altitude, the Mach's IAS at the current altitude above it.
    /// </summary>
    private static double CasThenMach(double cas, double casAltitudeFt, double mach, double altitudeFt) =>
        Math.Min(ResolveSpeed(cas, casAltitudeFt), WindInterpolator.MachToIas(mach, altitudeFt));

    /// <summary>
    /// Auto speed schedule: uses climb or descent speed profile based on whether the aircraft
    /// is above or below its target altitude. Falls back to cruise speed when level.
    /// </summary>
    public static double DefaultSpeed(string aircraftType, AircraftCategory cat, double altitudeFt, double? targetAltitude)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        if (p is null)
        {
            return CategoryPerformance.DefaultSpeed(cat, altitudeFt);
        }

        if (targetAltitude is not null)
        {
            bool isClimbing = targetAltitude.Value > altitudeFt;
            return isClimbing ? ClimbSpeed(aircraftType, cat, altitudeFt) : DescentSpeed(aircraftType, cat, altitudeFt);
        }

        // Level flight: cruise speed. Profile stores TAS in knots (e.g. CL60 = 460 KTAS at
        // its reference altitude p.CruiseAltitude) or Mach when < 1.0. Aircraft cruise at
        // roughly constant IAS, so resolve TAS once at the reference altitude and use the
        // resulting IAS at every altitude. Mach is altitude-dependent by definition and stays
        // resolved against the current altitude.
        double cruise = p.CruiseSpeed;
        if (cruise > 0 && cruise < 1.0)
        {
            cruise = WindInterpolator.MachToIas(cruise, altitudeFt);
        }
        else if (cruise > 0)
        {
            cruise = WindInterpolator.TasToIas(cruise, p.CruiseAltitude);
        }

        if (altitudeFt < 10000 && !p.IsSpeedLimitWaived)
        {
            cruise = Math.Min(cruise, 250);
        }

        return cruise;
    }

    public static double AccelRate(string aircraftType, AircraftCategory cat)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        return p is not null ? p.AirborneAccelRate : CategoryPerformance.AccelRate(cat);
    }

    public static double DecelRate(string aircraftType, AircraftCategory cat)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        return p is not null ? p.AirborneDecelRate : CategoryPerformance.DecelRate(cat);
    }

    /// <summary>
    /// Steady takeoff-roll acceleration (kt/s). Most profiles carry no value — the source database
    /// has no such field — so the category rate applies unless the type was hand-checked. A takeoff-only override
    /// entry (a type with no profile and no sibling, the A388) supplies it between the two.
    /// </summary>
    public static double GroundAccelRate(string aircraftType, AircraftCategory cat)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        return p?.GroundAccelRate
            ?? AircraftProfileDatabase.TakeoffOverride(aircraftType).GroundAccelRate
            ?? CategoryPerformance.GroundAccelRate(cat);
    }

    public static double RotationSpeed(string aircraftType, AircraftCategory cat)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        return p?.RotateSpeed ?? AircraftProfileDatabase.TakeoffOverride(aircraftType).RotateSpeed ?? CategoryPerformance.RotationSpeed(cat);
    }

    /// <summary>
    /// Decision speed (V1) — past V1, an aborted takeoff is no longer
    /// guaranteed to stop on remaining runway, so a takeoff is "go" instead.
    /// Approximated as Vr − 5 kts per FAA expert anchored to 14 CFR Part 25.
    /// </summary>
    public static double DecisionSpeed(string aircraftType, AircraftCategory cat) => Math.Max(0, RotationSpeed(aircraftType, cat) - 5);

    public static double InitialClimbSpeed(string aircraftType, AircraftCategory cat)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        if (p is null)
        {
            return CategoryPerformance.InitialClimbSpeed(cat);
        }

        FaaAircraftRecord? acd = FaaAircraftDatabase.Get(aircraftType);
        return _correctionAdapter.ClimbSpeedInitial(p, acd);
    }

    /// <summary>
    /// The minimum departure speed an obstacle departure's speed limit is judged against: a V2+10 departure floor, the lower of
    /// the initial climb speed and Vref + 15, with Vref the FAA ACD approach speed (else <see cref="ApproachSpeed"/>). Not
    /// <see cref="MinimumSafeSpeedKts"/>, the profile's initial approach speed.
    /// </summary>
    public static double MinimumDepartureSpeedKts(string aircraftType, AircraftCategory cat)
    {
        double vref = FaaAircraftDatabase.Get(aircraftType)?.ApproachSpeedKnot ?? ApproachSpeed(aircraftType, cat);
        return Math.Min(InitialClimbSpeed(aircraftType, cat), vref + 15);
    }

    public static double InitialClimbRate(string aircraftType, AircraftCategory cat)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        if (p is null)
        {
            return CategoryPerformance.InitialClimbRate(cat);
        }

        FaaAircraftRecord? acd = FaaAircraftDatabase.Get(aircraftType);
        return _correctionAdapter.ClimbRateInitial(p, acd);
    }

    public static double TurnRate(string aircraftType, AircraftCategory cat)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        if (p is not null && p.StandardTurnRateOverride > 0)
        {
            return p.StandardTurnRateOverride;
        }

        return CategoryPerformance.TurnRate(cat);
    }

    /// <summary>
    /// Final approach speed. Priority: ACD-corrected profile -> FAA ACD -> category default.
    /// </summary>
    public static double ApproachSpeed(string aircraftType, AircraftCategory cat)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        if (p is not null && p.FinalApproachSpeed > 0)
        {
            FaaAircraftRecord? acd = FaaAircraftDatabase.Get(aircraftType);
            return _correctionAdapter.FinalApproachSpeed(p, acd);
        }

        // Fall back to FAA ACD approach speed
        FaaAircraftRecord? record = FaaAircraftDatabase.Get(aircraftType);
        if (record?.ApproachSpeedKnot is { } faaSpeed)
        {
            return faaSpeed;
        }

        return CategoryPerformance.ApproachSpeed(cat);
    }

    /// <summary>Boeing FCTM / Airbus FCOM cap on the total wind additive applied to Vref.</summary>
    private const double MaxWindAdditiveKts = 20.0;

    /// <summary>
    /// Full approach-speed wind additive (Boeing FCTM / Airbus FCOM, FSF ALAR 8.2):
    /// Vapp = Vref + half the steady headwind component + the full gust increment
    /// (reported gust minus sustained), total capped at 20 kt. Tailwind never subtracts.
    /// The gust increment comes from the layer's AUTHORED gusts only — pilots fly the
    /// additive from the reported G group, so a spread-only wind with no G group adds
    /// nothing. The runway heading is true, and so is the layer direction in weather marked
    /// <see cref="WeatherProfile.WindDirectionsAreTrue"/>. An unmarked layer's magnetic number is read
    /// as it stands, as the rest of the flight model reads it (the declination error in the cosine is
    /// small for a wind anywhere near the runway axis).
    /// </summary>
    public static double WindApproachAdditive(WeatherProfile? weather, double runwayTrueHeadingDeg)
    {
        if (weather is null || weather.WindLayers.Count == 0)
        {
            return 0;
        }

        WindLayer surface = weather.WindLayers[0];
        if (surface.Variable ?? false)
        {
            return 0;
        }

        double headwind = Math.Max(0, WindInterpolator.HeadwindComponentKts(surface.Direction, surface.Speed, runwayTrueHeadingDeg));
        return Math.Min((0.5 * headwind) + AuthoredGustExcess(surface), MaxWindAdditiveKts);
    }

    /// <summary>
    /// The gust-only part of the wind additive, maintained to touchdown per the FCTM
    /// (only the steady-headwind half bleeds off in the flare).
    /// </summary>
    public static double GustApproachAdditive(WeatherProfile? weather)
    {
        if (weather is null || weather.WindLayers.Count == 0)
        {
            return 0;
        }

        WindLayer surface = weather.WindLayers[0];
        if (surface.Variable ?? false)
        {
            return 0;
        }

        return Math.Min(AuthoredGustExcess(surface), MaxWindAdditiveKts);
    }

    /// <summary>
    /// Vapp, the final approach speed flown: the type's <see cref="ApproachSpeed"/> plus the
    /// <see cref="WindApproachAdditive"/> (already capped at 20 kt) on the runway's true heading.
    /// </summary>
    public static double FinalApproachSpeedKts(
        string aircraftType,
        AircraftCategory category,
        WeatherProfile? weather,
        double runwayTrueHeadingDeg
    ) => ApproachSpeed(aircraftType, category) + WindApproachAdditive(weather, runwayTrueHeadingDeg);

    /// <summary>The type's Vref: its <see cref="ApproachSpeed"/> plus the <see cref="GustApproachAdditive"/>.</summary>
    public static double TypeVrefKts(string aircraftType, AircraftCategory category, WeatherProfile? weather) =>
        ApproachSpeed(aircraftType, category) + GustApproachAdditive(weather);

    private static double AuthoredGustExcess(WindLayer surface) => surface.Gusts is { } gust && gust > surface.Speed ? gust - surface.Speed : 0;

    public static double TouchdownSpeed(string aircraftType, AircraftCategory cat)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        return p is not null ? p.LandingSpeed : CategoryPerformance.TouchdownSpeed(cat);
    }

    public static double DownwindSpeed(string aircraftType, AircraftCategory cat)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        if (p is null)
        {
            return CategoryPerformance.DownwindSpeed(cat);
        }

        FaaAircraftRecord? acd = FaaAircraftDatabase.Get(aircraftType);
        return _correctionAdapter.PatternSpeed(p, acd);
    }

    /// <summary>
    /// Base leg speed. Derived as midpoint between corrected pattern and approach speeds.
    /// </summary>
    public static double BaseSpeed(string aircraftType, AircraftCategory cat)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        if (p is null)
        {
            return CategoryPerformance.BaseSpeed(cat);
        }

        FaaAircraftRecord? acd = FaaAircraftDatabase.Get(aircraftType);
        return _correctionAdapter.BaseSpeed(p, acd);
    }

    /// <summary>
    /// The altitude whose AIM 5-3-8.j holding maximum limits a hold's speed: the lower of the present altitude and the
    /// altitude the aircraft will hold at, since the limit is "especially critical when climbing or descending to a holding
    /// pattern altitude where time and speed restrictions are different than at the present aircraft altitude" (AIM
    /// 5-3-8.j.8(a)(3)). The hold altitude is <paramref name="holdAltitudeFt"/> when the hold has its own, else the
    /// assigned altitude, else the target altitude; with none known, the present altitude.
    /// </summary>
    public static double HoldingLimitAltitudeFt(AircraftState aircraft, double? holdAltitudeFt)
    {
        double holdFt = holdAltitudeFt ?? aircraft.Targets.AssignedAltitude ?? aircraft.Targets.TargetAltitude ?? aircraft.Altitude;
        return Math.Min(aircraft.Altitude, holdFt);
    }

    /// <summary>
    /// Holding speed. Uses profile value clamped to AIM altitude-band maximums.
    /// </summary>
    public static double HoldingSpeed(string aircraftType, double altitudeFt)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        double maxHolding = CategoryPerformance.MaxHoldingSpeed(altitudeFt);

        if (p is not null && p.HoldingSpeed > 0)
        {
            return Math.Min(p.HoldingSpeed, maxHolding);
        }

        return maxHolding;
    }

    /// <summary>
    /// Whether 14 CFR 91.117 (250kt below 10k) is waived for this aircraft type.
    /// </summary>
    public static bool IsSpeedLimitWaived(string aircraftType)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        return p is not null && p.IsSpeedLimitWaived;
    }

    /// <summary>
    /// Approximate minimum safe airspeed (kt) for 14 CFR 91.117(d), which permits that speed when it
    /// exceeds any cap in the section — including 91.117(c)'s 200 kt Class B shelf limit.
    ///
    /// The profile database publishes no minimum-safe-speed field, so the type's initial approach
    /// speed stands in: it is the slowest speed the profile asserts the aircraft is flown at in
    /// clean-ish configuration. Only types flagged <see cref="IsSpeedLimitWaived"/> consult this.
    /// </summary>
    public static double MinimumSafeSpeedKts(string aircraftType)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        return p?.InitialApproachSpeed ?? 0;
    }

    /// <summary>
    /// Airspeed (KIAS) flown on an IR or VR military training route, by category.
    ///
    /// Operating above 250 knots is what defines the program — the P/CG entry for Military Training
    /// Routes and AIM 3-5-2.c describe routes flown in excess of 250 KIAS, and AP/1B chapter 1 §I
    /// grants the 14 CFR 91.117(a) waiver that permits it. The waiver only lifts the cap, though;
    /// nothing publishes a speed, and AP/1B carries none per route. So this is a category default,
    /// not route data: a tactical jet works the route fast, and anything else has no reason to
    /// exceed the ordinary limit. A controller <c>SPD</c> assignment overrides it.
    /// </summary>
    public static double MilitaryRouteSpeedKts(AircraftCategory category) => category == AircraftCategory.Jet ? 400 : 250;

    /// <summary>
    /// Maximum operating indicated airspeed (KIAS) at <paramref name="altitudeFt"/>: the lower of Vmo and Mmo's IAS
    /// equivalent there, or Vmo alone where the type has no Mmo. Null when the type has neither a speed envelope class
    /// nor an override figure, so nothing is refused for a type whose limit is unknown.
    /// </summary>
    public static double? MaxOperatingIasKts(string aircraftType, double altitudeFt)
    {
        SpeedEnvelope envelope = ResolveSpeedEnvelope(aircraftType);
        double? vmo = VmoAt(envelope, altitudeFt);
        double? mmo = envelope.Mmo;
        if ((vmo is null) && (mmo is null))
        {
            return null;
        }

        double max = vmo ?? double.PositiveInfinity;
        if (mmo is { } mach)
        {
            max = Math.Min(max, WindInterpolator.MachToIas(mach, altitudeFt));
        }

        return max;
    }

    /// <summary>
    /// Maximum operating speed, the redline Vmo (Vne for a helicopter; for a banded type, its band maximum, see
    /// <see cref="VmoAtKts"/>), in KIAS, or null when the type has none.
    /// Unlike <see cref="MaxOperatingIasKts"/> it is not lowered by Mmo above the IAS/Mach crossover.
    /// </summary>
    public static double? MaxOperatingSpeedKts(string aircraftType) => ResolveSpeedEnvelope(aircraftType).Vmo;

    /// <summary>
    /// Vmo (Vne for a helicopter) in KIAS at <paramref name="altitudeFt"/>: for a type whose type certificate limits it by
    /// altitude, its band there (<see cref="AircraftProfileOverride.VmoBands"/>), else <see cref="MaxOperatingSpeedKts"/>.
    /// Not lowered by Mmo. Null when the type has no known Vmo.
    /// </summary>
    public static double? VmoAtKts(string aircraftType, double altitudeFt) => VmoAt(ResolveSpeedEnvelope(aircraftType), altitudeFt);

    /// <summary>The Vmo of a resolved envelope at <paramref name="altitudeFt"/>: its band there, else its scalar Vmo.</summary>
    private static double? VmoAt(SpeedEnvelope envelope, double altitudeFt) =>
        envelope.Bands is { } bands ? BandValueAt(bands, altitudeFt) : envelope.Vmo;

    /// <summary>
    /// The value of <paramref name="bands"/> at <paramref name="altitudeFt"/>: the straight line between the points either
    /// side, the first value below the first point and the last above the last, and the lower value at a step (two points
    /// at one altitude). A walk over the array, allocation-free.
    /// </summary>
    internal static double BandValueAt(VmoBandPoint[] bands, double altitudeFt)
    {
        if (altitudeFt < bands[0].AltitudeFt)
        {
            return bands[0].Kias;
        }

        for (int i = 0; i < bands.Length; i++)
        {
            VmoBandPoint here = bands[i];
            bool hasNext = i + 1 < bands.Length;
            if (altitudeFt == here.AltitudeFt)
            {
                return (hasNext && (bands[i + 1].AltitudeFt == altitudeFt)) ? Math.Min(here.Kias, bands[i + 1].Kias) : here.Kias;
            }

            if (hasNext && (altitudeFt < bands[i + 1].AltitudeFt))
            {
                VmoBandPoint next = bands[i + 1];
                double fraction = (altitudeFt - here.AltitudeFt) / (next.AltitudeFt - here.AltitudeFt);
                return here.Kias + (fraction * (next.Kias - here.Kias));
            }
        }

        return bands[^1].Kias;
    }

    /// <summary>Maximum operating Mach number, or null when the type has none (helicopters, unknown types).</summary>
    public static double? MaxOperatingMach(string aircraftType) => ResolveSpeedEnvelope(aircraftType).Mmo;

    /// <summary>
    /// How far a raw profile final approach speed sits above the type's Vref: the "~20% too high" recorded at
    /// <see cref="EurocontrolProfileCorrectionAdapter.FinalApproachSpeed"/>. Applied only to the helicopters and ground
    /// vehicles that keep their raw profile figure; a fixed-wing type flies its profile landing speed instead.
    /// </summary>
    private const double ProfileFinalApproachSpeedHighFactor = 1.2;

    /// <summary>
    /// The slowest speed the type is flown at, at every altitude: its final approach speed (<see cref="ApproachSpeed"/>),
    /// which for a fixed-wing type with no FAA ACD approach speed and no override is its profile landing speed. A
    /// helicopter or ground vehicle whose figure is the raw profile one takes that figure over
    /// <see cref="ProfileFinalApproachSpeedHighFactor"/>.
    /// </summary>
    public static double MinOperatingIasKts(string aircraftType, AircraftCategory cat)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        bool hasFaaFigure = FaaAircraftDatabase.Get(aircraftType)?.ApproachSpeedKnot is not null;
        if (
            (p is not null)
            && (p.FinalApproachSpeed > 0)
            && !hasFaaFigure
            && !EurocontrolProfileCorrectionAdapter.IsFixedWing(p)
            && !AircraftProfileDatabase.IsOverridden(p.TypeCode, nameof(AircraftProfile.FinalApproachSpeed))
        )
        {
            return p.FinalApproachSpeed / ProfileFinalApproachSpeedHighFactor;
        }

        return ApproachSpeed(aircraftType, cat);
    }

    /// <summary>
    /// The fastest IAS (kt) a controller speed is accepted at: the higher of the type's maximum
    /// (<see cref="MaxOperatingIasKts"/>) at <paramref name="altitudeFt"/> and at <paramref name="otherAltitudeFt"/> (the
    /// altitude it is cleared to). Null when the type has no known maximum, which refuses nothing. The speed unable and the
    /// client's speed picker both judge by it, so the picker offers what the pilot accepts.
    /// </summary>
    public static double? MaxAcceptedIasKts(string aircraftType, double altitudeFt, double? otherAltitudeFt)
    {
        if (MaxOperatingIasKts(aircraftType, altitudeFt) is not { } maxHere)
        {
            return null;
        }

        return otherAltitudeFt is { } other ? Math.Max(maxHere, MaxOperatingIasKts(aircraftType, other) ?? maxHere) : maxHere;
    }

    /// <summary>
    /// The slowest IAS (kt) a controller speed is accepted at, given the fastest, <paramref name="maxAcceptedKts"/>: the type's
    /// final approach speed (<see cref="MinOperatingIasKts"/>), or 0 for a helicopter (the radar-speed floor is its only
    /// minimum) and for a type whose minimum sits above that fastest, which is told only the fastest.
    /// </summary>
    public static double MinAcceptedIasKts(string aircraftType, double maxAcceptedKts)
    {
        AircraftCategory cat = AircraftCategorization.Categorize(aircraftType);
        if (cat == AircraftCategory.Helicopter)
        {
            return 0;
        }

        double min = MinOperatingIasKts(aircraftType, cat);
        return min > maxAcceptedKts ? 0 : min;
    }

    /// <summary>
    /// Whether the type can fly <paramref name="mach"/> at <paramref name="altitudeFt"/>: its IAS there lies between
    /// <see cref="MinAcceptedIasKts"/> and <see cref="MaxOperatingIasKts"/> there. False for a type with no known maximum.
    /// </summary>
    public static bool IsMachFlyableAt(string aircraftType, double mach, double altitudeFt)
    {
        if (MaxOperatingIasKts(aircraftType, altitudeFt) is not { } max)
        {
            return false;
        }

        double ias = WindInterpolator.MachToIas(mach, altitudeFt);
        return (ias <= max) && (ias >= MinAcceptedIasKts(aircraftType, max));
    }

    private const double ScheduleFloorStepFt = 100;

    /// <summary>A type's resolved speed limits: its scalar Vmo (the redline), its Mmo, and its Vmo by altitude, if banded.</summary>
    private readonly record struct SpeedEnvelope(double? Vmo, double? Mmo, VmoBandPoint[]? Bands);

    private static readonly ConcurrentDictionary<string, SpeedEnvelope> _speedEnvelopeCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Forget every resolved Vmo/Mmo. Called whenever a table the resolution reads is replaced (the profiles, the
    /// envelope classes, the correction adapter), so the next lookup resolves against the new one.
    /// </summary>
    internal static void ClearSpeedEnvelopeCache() => _speedEnvelopeCache.Clear();

    /// <summary>
    /// Vmo, Mmo and any Vmo bands for the type, resolved once and remembered until a table they come from is replaced
    /// (<see cref="ClearSpeedEnvelopeCache"/>).
    /// </summary>
    private static SpeedEnvelope ResolveSpeedEnvelope(string aircraftType) =>
        _speedEnvelopeCache.GetOrAdd(aircraftType, static type => ComputeSpeedEnvelope(type));

    /// <summary>
    /// Vmo and Mmo for the type: an override figure (TCDS or OpenAP) first, then the class figure, each then raised to
    /// the type's profile schedule so the limit never falls below a speed the profile itself flies
    /// (<see cref="ProfileScheduleFloor"/>). A type with Vmo bands (<see cref="AircraftProfileOverride.VmoBands"/>) keeps
    /// its type-certificate Vmo unraised: its profile is held under the bands instead. Its Mmo is still raised.
    /// </summary>
    private static SpeedEnvelope ComputeSpeedEnvelope(string aircraftType)
    {
        (double? overrideVmo, double? overrideMmo) = AircraftProfileDatabase.SpeedEnvelopeOverride(aircraftType);
        VmoBandPoint[]? bands = AircraftProfileDatabase.VmoBands(aircraftType);
        SpeedEnvelopeClass? cls = AircraftSpeedEnvelope.ClassFor(aircraftType);
        double? vmo = overrideVmo ?? cls?.VmoKts;
        double? mmo = overrideMmo ?? cls?.Mmo;

        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        if ((p is null) || ((vmo is null) && (mmo is null)))
        {
            return new SpeedEnvelope(vmo, mmo, bands);
        }

        (double floorIas, double floorMach) = ProfileScheduleFloor(aircraftType, p);
        double? flooredVmo = ((vmo is { } v) && (bands is null)) ? Math.Max(v, floorIas) : vmo;
        return new SpeedEnvelope(flooredVmo, mmo is { } m ? Math.Max(m, floorMach) : null, bands);
    }

    /// <summary>
    /// The highest IAS and the highest Mach the profile's schedule flies: the climb and descent schedules at every
    /// 100 ft from the ground to the ceiling and at each altitude the schedule changes band at (10,000, FL150, FL240, the
    /// cruise altitude and the ceiling), and level cruise up to the profile's cruise altitude. The fine grid catches a
    /// Mach peak between band points, where a constant IAS climbs toward Mmo as the air thins.
    /// </summary>
    private static (double Ias, double Mach) ProfileScheduleFloor(string aircraftType, AircraftProfile p)
    {
        AircraftCategory cat = AircraftCategorization.Categorize(aircraftType);
        double highestIas = 0;
        double highestMach = 0;
        SortedSet<double> altitudes = [10_000, 15_000, 24_000, p.CruiseAltitude, p.Ceiling];
        for (double grid = 0; grid <= p.Ceiling; grid += ScheduleFloorStepFt)
        {
            altitudes.Add(grid);
        }

        foreach (double alt in altitudes.Where(a => a <= p.Ceiling))
        {
            double flown = Math.Max(ClimbSpeed(aircraftType, cat, alt), DescentSpeed(aircraftType, cat, alt));

            // Above its cruise altitude the profile defines no cruise: the constant-IAS cruise there is an extrapolation
            // the cap holds, not a speed the type flies.
            if (alt <= p.CruiseAltitude)
            {
                flown = Math.Max(flown, DefaultSpeed(aircraftType, cat, alt, targetAltitude: null));
            }

            highestIas = Math.Max(highestIas, flown);
            highestMach = Math.Max(highestMach, WindInterpolator.IasToMach(flown, alt));
        }

        return (highestIas, highestMach);
    }

    /// <summary>
    /// Service ceiling (ft). Returns null if no profile exists.
    /// </summary>
    public static double? Ceiling(string aircraftType)
    {
        AircraftProfile? p = AircraftProfileDatabase.Get(aircraftType);
        return p?.Ceiling;
    }
}
