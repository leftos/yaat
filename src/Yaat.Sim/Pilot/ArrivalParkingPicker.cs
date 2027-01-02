using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Pilot;

/// <summary>
/// Where an arriving pilot says it is going. Nothing in a scenario assigns an arrival a parking spot, so the pilot picks
/// one itself — deterministically per callsign (an FNV-1a draw, replay-safe, no RNG state) — from the layout's parking
/// nodes that fit the operator: the operator's own ramp when the layout names one (FDX*, JSX*, DHL*), a cargo apron or
/// a gate for an airline, a non-gate spot (FBO ramps, tie-down rows) for everyone else — an operator the airport's
/// sidecar lists in <c>gaOperators</c> among them, whatever the fleet data says — general aviation avoids every
/// gate name, so a layout whose airline hardstands match the gate shape keeps them out of the GA pool, and a GA arrival
/// whose pool is empty picks nothing rather than a gate. A gate name is an optional leading upper-case letter, one to
/// three digits, and an optional trailing upper-case letter ("29", "F8", "A13R", "G101"); an airline's pool is the
/// digit-led gates when they are at least half of the layout's gates (OAK's 1-32, whose lettered names are hardstands)
/// and every gate otherwise. Names the airport's sidecar lists in <c>nonGateParking</c> (the runway and terminal markers
/// SMF and FLL draw as parking, and placeholders such as SMF's GA, FAA and TEXT) are never in any pool. Spots another
/// aircraft holds (<see cref="TakenSpots"/>) are skipped, and so is a drawn stand no taxi route reaches from where the
/// aircraft stands. The stand the flight plan's remarks name comes before all of this: <see cref="Pick(AircraftState, AirportGroundLayout?,
/// IReadOnlyList{AircraftState}, int, AirportSidecarCatalog)"/> asks for it whenever it can be had, whatever the operator's pool holds.
/// </summary>
public static partial class ArrivalParkingPicker
{
    private static readonly ILogger Log = SimLog.CreateLogger("ArrivalParkingPicker");

    /// <summary>
    /// How many draws without a taxi route the pilot goes through before it names no stand: each failed search explores the whole
    /// reachable graph.
    /// </summary>
    private const int MaxUnreachableDraws = 5;

    /// <summary>Operators whose callsign prefix differs from the ramp name a layout uses for them.</summary>
    private static readonly Dictionary<string, string> RampAliases = new(StringComparer.Ordinal)
    {
        ["DHK"] = "DHL",
        ["BCS"] = "DHL",
        ["DAE"] = "DHL",
        ["DHX"] = "DHL",
    };

    private static readonly HashSet<string> CargoOperators = new(StringComparer.Ordinal)
    {
        "FDX",
        "UPS",
        "DHK",
        "BCS",
        "DAE",
        "DHX",
        "GTI",
        "ABX",
        "ATN",
        "CLX",
        "BOX",
        "GEC",
        "CKS",
        "PAC",
        "NCA",
        "KFS",
    };

    private const string CargoApronPrefix = "CARGO";

    /// <summary>
    /// The pick for <paramref name="aircraft"/> over the layout's parking names. The stand the flight plan's remarks name is
    /// picked, whatever the salt and the operator's pool, when no other aircraft holds it and a taxi route reaches it; a remark
    /// naming only a parking area gets a free stand of the area (<see cref="PickFreeStandInArea"/>) on the same terms. Otherwise
    /// the pick is a draw: <paramref name="sidecars"/> supplies the
    /// airport's <c>gaOperators</c>, so an operator the airport lists is pooled as general aviation, and its
    /// <c>nonGateParking</c>, whose names are left out before any pool is drawn. A drawn stand no taxi route reaches
    /// (<see cref="GroundCommandHandler.TaxiReachesStand"/>) leaves the pool and the pilot draws again, up to
    /// <see cref="MaxUnreachableDraws"/> stands.
    /// </summary>
    /// <returns>
    /// The picked name; null with no layout, and, when the remarks give no stand to ask for, when the layout has no parking names,
    /// when the operator's pool is empty, and when no route reaches any stand drawn.
    /// </returns>
    public static string? Pick(
        AircraftState aircraft,
        AirportGroundLayout? layout,
        IReadOnlyList<AircraftState> others,
        int salt,
        AirportSidecarCatalog sidecars
    )
    {
        if (layout is null)
        {
            return null;
        }

        IReadOnlySet<string> nonGate = sidecars.GetNonGateParking(layout.AirportId);
        var names = ParkingNames(layout).Where(n => !nonGate.Contains(n)).ToList();
        if (RemarkStand(aircraft, layout, names, others) is { } remarked)
        {
            return remarked;
        }

        List<string> pool = FreePool(aircraft.Callsign, names, TakenSpots(others, aircraft.Callsign), sidecars.GetGaOperators(layout.AirportId));
        return DrawReachable(aircraft, layout, pool, salt);
    }

    /// <summary>
    /// The stand the flight plan's remarks give the arrival: the stand they name when it is one of <paramref name="names"/>, or
    /// with only an area a free stand of it; null when they give none that can be had.
    /// </summary>
    private static string? RemarkStand(
        AircraftState aircraft,
        AirportGroundLayout layout,
        IReadOnlyList<string> names,
        IReadOnlyList<AircraftState> others
    )
    {
        if (FlightPlanParking.Parse(aircraft.FlightPlan.Remarks, layout.HasStand) is not { } remark)
        {
            return null;
        }

        if (remark.Stand is { } asked)
        {
            return NamedStand(aircraft, layout, names.FirstOrDefault(n => string.Equals(n, asked, StringComparison.OrdinalIgnoreCase)), others);
        }

        return (remark.Area is { } area) ? AreaStand(aircraft, layout, area, others) : null;
    }

    /// <summary><paramref name="stand"/> when no other aircraft holds it and a taxi route reaches it, else null.</summary>
    private static string? NamedStand(AircraftState aircraft, AirportGroundLayout layout, string? stand, IReadOnlyList<AircraftState> others)
    {
        if (stand is null)
        {
            return null;
        }

        if (TakenSpots(others, aircraft.Callsign).Contains(stand))
        {
            Log.TheRemarkStandIsHeld(aircraft.Callsign, stand);
            return null;
        }

        return Reached(aircraft, layout, stand);
    }

    /// <summary>A free stand of the remarks' parking <paramref name="area"/> a taxi route reaches, else null.</summary>
    private static string? AreaStand(AircraftState aircraft, AirportGroundLayout layout, string area, IReadOnlyList<AircraftState> others) =>
        (PickFreeStandInArea(aircraft.Callsign, aircraft.AircraftType, layout, area, others) is { } stand) ? Reached(aircraft, layout, stand) : null;

    private static string? Reached(AircraftState aircraft, AirportGroundLayout layout, string stand)
    {
        if (GroundCommandHandler.TaxiReachesStand(aircraft, layout, stand))
        {
            return stand;
        }

        Log.NoTaxiRouteReachesTheStand(aircraft.Callsign, stand);
        return null;
    }

    /// <summary>
    /// The first draw from <paramref name="pool"/> a taxi route reaches, each one without a route leaving the pool; null once
    /// <see cref="MaxUnreachableDraws"/> had none or the pool is empty.
    /// </summary>
    private static string? DrawReachable(AircraftState aircraft, AirportGroundLayout layout, List<string> pool, int salt)
    {
        for (int unreachable = 0; (unreachable < MaxUnreachableDraws) && (pool.Count > 0); unreachable++)
        {
            string stand = Choose(aircraft.Callsign, pool, salt);
            if (GroundCommandHandler.TaxiReachesStand(aircraft, layout, stand))
            {
                return stand;
            }

            Log.NoTaxiRouteReachesTheStand(aircraft.Callsign, stand);
            pool.Remove(stand);
        }

        return null;
    }

    /// <summary>Whether <paramref name="layout"/> names any parking node at all, whatever an arrival's pool would hold.</summary>
    public static bool HasParkingNames(AirportGroundLayout? layout) => (layout is not null) && ParkingNames(layout).Any();

    /// <summary>The layout's parking names, trimmed, each once, in ordinal order.</summary>
    private static IEnumerable<string> ParkingNames(AirportGroundLayout layout) =>
        layout
            .Nodes.Values.Where(n => (n.Type == GroundNodeType.Parking) && !string.IsNullOrWhiteSpace(n.Name))
            .Select(n => n.Name!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.Ordinal);

    /// <summary>
    /// The pure choice: <paramref name="names"/> in ordinal order, minus <paramref name="taken"/>, narrowed to the operator's
    /// pool; null when there are no names or the pool is empty.
    /// </summary>
    public static string? Pick(string callsign, IReadOnlyList<string> names, IReadOnlySet<string> taken, int salt, IReadOnlySet<string> gaOperators)
    {
        List<string> pool = FreePool(callsign, names, taken, gaOperators);
        return (pool.Count == 0) ? null : Choose(callsign, pool, salt);
    }

    /// <summary>
    /// The operator's pool (<see cref="Candidates"/>) over <paramref name="names"/> minus <paramref name="taken"/>, or over every
    /// name when all are taken.
    /// </summary>
    private static List<string> FreePool(string callsign, IReadOnlyList<string> names, IReadOnlySet<string> taken, IReadOnlySet<string> gaOperators)
    {
        var free = names.Where(n => !taken.Contains(n)).ToList();
        return [.. Candidates(callsign, (free.Count == 0) ? names : free, gaOperators)];
    }

    /// <summary>
    /// The deterministic draw from <paramref name="pool"/> as given: no operator narrowing and no fall-back, the same name
    /// for the same callsign, pool and salt.
    /// </summary>
    /// <param name="callsign">The aircraft the draw is for.</param>
    /// <param name="pool">The names to draw from, in a stable order; never empty.</param>
    /// <param name="salt">Varies the draw between asks by one aircraft.</param>
    /// <returns>One of <paramref name="pool"/>.</returns>
    public static string Choose(string callsign, IReadOnlyList<string> pool, int salt)
    {
        double u = FinalApproachSpeedVariety.UnitInterval(callsign, "taxi-in" + salt.ToString(CultureInfo.InvariantCulture));
        return pool[(int)(u * pool.Count)];
    }

    /// <summary>
    /// The free stand <paramref name="callsign"/> takes in parking <paramref name="area"/>: the area's stands that fit the type
    /// (<see cref="AreaPool"/>), less the stands other aircraft hold (<see cref="TakenSpots"/>), drawn by callsign with salt 0
    /// (<see cref="PickFree"/>), so the same traffic gives the same stand.
    /// </summary>
    /// <param name="callsign">The aircraft the pick is for.</param>
    /// <param name="aircraftType">Its type, whose wingspan decides which stands fit.</param>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="area">The parking area as the remark spells it.</param>
    /// <param name="traffic">Every aircraft in the world; the aircraft itself is skipped.</param>
    /// <returns>The picked stand; null when the area matches no stand or every stand of its pool is taken.</returns>
    internal static string? PickFreeStandInArea(
        string callsign,
        string aircraftType,
        AirportGroundLayout layout,
        string area,
        IReadOnlyList<AircraftState> traffic
    ) => (AreaPool(aircraftType, layout, area) is { } pool) ? PickFree(callsign, pool.Names, traffic) : null;

    /// <summary>
    /// The stands of parking <paramref name="area"/> (the airport's sidecar <c>parkingAreas</c>) that fit
    /// <paramref name="aircraftType"/> (<see cref="StandFit"/>), or every stand of the area when none fits.
    /// </summary>
    /// <param name="aircraftType">The type whose wingspan decides which stands fit.</param>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="area">The parking area as the remark spells it.</param>
    /// <returns>The pool; null when the area matches no stand of the layout.</returns>
    internal static ParkingAreaPool? AreaPool(string aircraftType, AirportGroundLayout layout, string area)
    {
        AirportSidecarCatalog sidecars = NavigationDatabase.InstanceOrNull?.AirportSidecars ?? AirportSidecarCatalog.Empty;
        if ((ArrivalExitSide.AreaStands(area, layout, sidecars.GetParkingAreas(layout.AirportId)) is not { } match) || (match.Stands.Count == 0))
        {
            return null;
        }

        List<string> fitting = FittingStandNames(aircraftType, layout, match.Alias.MaxAdg, match.Stands);
        List<string> all = StandNames(match.Stands);
        return new ParkingAreaPool((fitting.Count > 0) ? fitting : all, all.Count, fitting.Count > 0);
    }

    /// <summary>
    /// The stands a <c>@{prefix}*</c> destination draws from: the layout's parking whose name starts with
    /// <paramref name="prefix"/> (case-insensitive), less the airport's sidecar <c>nonGateParking</c>, narrowed to the stands
    /// that fit <paramref name="aircraftType"/> (<see cref="StandFit"/>), or all of them when none fits.
    /// </summary>
    /// <param name="aircraftType">The type whose wingspan decides which stands fit.</param>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="prefix">The stand-name prefix, without the <c>*</c>; never empty.</param>
    /// <param name="ownStand">The stand the aircraft is parked on, left out so it moves to another; null when it holds none.</param>
    /// <returns>The pool; null when no stand of the layout matches the prefix.</returns>
    internal static ParkingAreaPool? PrefixPool(string aircraftType, AirportGroundLayout layout, string prefix, string? ownStand)
    {
        List<(GroundNode Node, string Name)> stands = PrefixStands(layout, prefix, ownStand);
        if (stands.Count == 0)
        {
            return null;
        }

        List<string> fitting = FittingStandNames(aircraftType, layout, null, stands);
        List<string> all = StandNames(stands);
        return new ParkingAreaPool((fitting.Count > 0) ? fitting : all, all.Count, fitting.Count > 0);
    }

    /// <summary>
    /// The layout's parking whose trimmed name starts with <paramref name="prefix"/> (case-insensitive), less the airport's
    /// sidecar <c>nonGateParking</c> and <paramref name="ownStand"/>.
    /// </summary>
    private static List<(GroundNode Node, string Name)> PrefixStands(AirportGroundLayout layout, string prefix, string? ownStand)
    {
        AirportSidecarCatalog sidecars = NavigationDatabase.InstanceOrNull?.AirportSidecars ?? AirportSidecarCatalog.Empty;
        IReadOnlySet<string> nonGate = sidecars.GetNonGateParking(layout.AirportId);
        return
        [
            .. layout
                .Nodes.Values.Select(n => (Node: n, Name: n is { Type: GroundNodeType.Parking, Name: { } name } ? name.Trim() : ""))
                .Where(s => s.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Where(s => !nonGate.Contains(s.Name) && !string.Equals(s.Name, ownStand, StringComparison.OrdinalIgnoreCase)),
        ];
    }

    /// <summary>
    /// The stand <paramref name="callsign"/> draws from <paramref name="pool"/> less the stands other aircraft in
    /// <paramref name="traffic"/> hold (<see cref="TakenSpots"/>), with salt 0.
    /// </summary>
    /// <param name="callsign">The aircraft the pick is for.</param>
    /// <param name="pool">The stands to draw from, in ordinal order.</param>
    /// <param name="traffic">Every aircraft in the world; the aircraft itself is skipped.</param>
    /// <returns>The picked stand; null when every stand of the pool is taken.</returns>
    internal static string? PickFree(string callsign, IReadOnlyList<string> pool, IReadOnlyList<AircraftState> traffic)
    {
        HashSet<string> taken = TakenSpots(traffic, callsign);
        List<string> free = [.. pool.Where(n => !taken.Contains(n))];
        return (free.Count == 0) ? null : Choose(callsign, free, salt: 0);
    }

    /// <summary>
    /// The names of the <paramref name="stands"/> that take the type, ordinal: the type's design group is at most the group of
    /// the stand's cap (<see cref="StandFit.MaxWingspanFt"/>), so a spacing estimate that lands inside the group's span band
    /// still takes the type. A sidecar area's <c>maxAdg</c> (<paramref name="overrideAdg"/>) gives every stand the same cap, so
    /// it is asked once, which also keeps its above-the-ceiling warning to one per area.
    /// </summary>
    /// <param name="aircraftType">The type whose wingspan decides which stands fit.</param>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="overrideAdg">The area's <c>maxAdg</c>, or null to estimate each stand from the layout.</param>
    /// <param name="stands">The stands to test; never empty.</param>
    private static List<string> FittingStandNames(
        string aircraftType,
        AirportGroundLayout layout,
        AirplaneDesignGroup? overrideAdg,
        List<(GroundNode Node, string Name)> stands
    )
    {
        AirplaneDesignGroup typeGroup = AirplaneDesignGroups.SmallestCoveringSpan(AircraftFootprint.ResolveWingspanFt(aircraftType));
        AirplaneDesignGroup ceiling = AirplaneDesignGroups.AirportCeiling(layout);
        double? areaCapFt = overrideAdg is null ? null : StandFit.MaxWingspanFt(layout, stands[0].Node, ceiling, overrideAdg);
        return StandNames(stands.Where(s => TakesGroup(typeGroup, areaCapFt ?? StandFit.MaxWingspanFt(layout, s.Node, ceiling, null))));
    }

    /// <summary>
    /// Whether <paramref name="typeGroup"/> fits a stand capped at <paramref name="capFt"/>, by design group; a cap that is not
    /// finite takes no type.
    /// </summary>
    private static bool TakesGroup(AirplaneDesignGroup typeGroup, double capFt) => double.IsFinite(capFt) && (typeGroup <= CapGroup(capFt));

    /// <summary>
    /// The design group a wingspan cap reads as, inclusively at the ceilings: the smallest group whose span ceiling is at least
    /// <paramref name="capFt"/>, else the largest. A cap exactly on a ceiling — a sidecar <c>maxAdg</c>'s, or a clamp in
    /// <see cref="StandFit.MaxWingspanFt"/> — reads as that ceiling's group, never one above it.
    /// </summary>
    private static AirplaneDesignGroup CapGroup(double capFt)
    {
        foreach (AirplaneDesignGroup group in Enum.GetValues<AirplaneDesignGroup>())
        {
            if (capFt <= AirplaneDesignGroups.MaxWingspanFt(group))
            {
                return group;
            }
        }

        return AirplaneDesignGroup.VI;
    }

    /// <summary>The stands' trimmed names, each once, in ordinal order.</summary>
    private static List<string> StandNames(IEnumerable<(GroundNode Node, string Name)> stands) =>
        [.. stands.Select(s => s.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)];

    /// <summary>
    /// Spots other aircraft occupy or are heading for: parked on, the stand a tow off a stand is bound for while it has not
    /// moved (<see cref="PushbackPhase.ParkingSpotOnFirstMove"/>), the destination of an assigned taxi route or of one stored on
    /// the landing rollout, named in a taxi clearance still inside the pilot's reaction delay, or asked for in a taxi-in request
    /// until the aircraft parks or is sent somewhere else (<see cref="PilotRequestTracker.RequestedStandHeldBy"/>).
    /// </summary>
    public static HashSet<string> TakenSpots(IReadOnlyList<AircraftState> others, string selfCallsign)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (AircraftState other in others)
        {
            if (!string.Equals(other.Callsign, selfCallsign, StringComparison.OrdinalIgnoreCase))
            {
                taken.UnionWith(SpotsHeldBy(other));
            }
        }

        return taken;
    }

    /// <summary>The spots one aircraft occupies or is heading for (<see cref="TakenSpots"/>).</summary>
    private static IEnumerable<string> SpotsHeldBy(AircraftState other)
    {
        if (
            (StandPresence.IsStillOnStand(other) || (other.Phases?.CurrentPhase is PushbackPhase or HoldingAfterPushbackPhase))
            && other.Ground.ParkingSpot is { Length: > 0 } spot
        )
        {
            yield return spot;
        }

        if (other.Phases?.CurrentPhase is PushbackPhase { ParkingSpotOnFirstMove.StandName: { Length: > 0 } towedTo })
        {
            yield return towedTo;
        }

        if (other.ActiveOrStoredTaxiRoute?.DestinationParking is { Length: > 0 } destination)
        {
            yield return destination;
        }

        foreach (string stand in ClearedOrRequestedStands(other))
        {
            yield return stand;
        }
    }

    /// <summary>
    /// The stands of the taxi clearances <paramref name="other"/> is about to act on, or with none the stand it asked for: a pilot
    /// cleared elsewhere has read that back and no longer means the one it asked for.
    /// </summary>
    private static List<string> ClearedOrRequestedStands(AircraftState other)
    {
        List<string> cleared =
        [
            .. other
                .DeferredDispatches.Where(d => d.IsReactionDelay)
                .SelectMany(d => d.Payload.Blocks)
                .SelectMany(block => block.Commands)
                .Select(TaxiStandOf)
                .OfType<string>()
                .Where(stand => other.Ground.Layout?.HasStand(stand) ?? true),
        ];
        if (cleared.Count > 0)
        {
            return cleared;
        }

        return (PilotRequestTracker.RequestedStandHeldBy(other) is { } requested) ? [requested] : [];
    }

    /// <summary>The parking a taxi clearance names as typed, or null for any other command and any other destination.</summary>
    private static string? TaxiStandOf(ParsedCommand command) =>
        command switch
        {
            TaxiCommand taxi => taxi.DestinationParking,
            TaxiAutoCommand taxiAuto => taxiAuto.DestinationParking,
            _ => null,
        };

    /// <summary>
    /// The names an operator would taxi to, in ordinal order. An airline's is never empty when <paramref name="names"/> is
    /// not; general aviation's is empty when no name is a non-gate spot, since a GA arrival is never sent to an airline gate.
    /// An operator in <paramref name="gaOperators"/> pools as general aviation, whatever the fleet data says of it.
    /// </summary>
    public static IReadOnlyList<string> Candidates(string callsign, IReadOnlyList<string> names, IReadOnlySet<string> gaOperators)
    {
        string? operatorCode = OperatorCode(callsign, gaOperators);
        if (operatorCode is null)
        {
            return [.. names.Where(n => !IsGateName(n) && !IsOperatorRamp(n) && !n.StartsWith(CargoApronPrefix, StringComparison.OrdinalIgnoreCase))];
        }

        string ramp = RampAliases.GetValueOrDefault(operatorCode, operatorCode);
        var own = names.Where(n => IsRampOf(n, ramp)).ToList();
        if (own.Count > 0)
        {
            return own;
        }

        if (CargoOperators.Contains(operatorCode))
        {
            var apron = names.Where(n => n.StartsWith(CargoApronPrefix, StringComparison.OrdinalIgnoreCase)).ToList();
            if (apron.Count > 0)
            {
                return apron;
            }
        }

        var gates = names.Where(IsGateName).ToList();
        if (gates.Count > 0)
        {
            // The digit-led names are the pool only when they dominate the layout's gates: OAK's 1-32, where the lettered
            // names are hardstands. A minority of digit-led names sits beside the lettered gates, so every gate name is the
            // pool; markers that only look like gates are the sidecar's nonGateParking, left out before this.
            var digitLed = gates.Where(g => char.IsAsciiDigit(g[0])).ToList();
            return (digitLed.Count * 2 >= gates.Count) ? digitLed : gates;
        }

        return names;
    }

    /// <summary>
    /// An airline-style callsign: three upper-case letters, the ICAO operator, then a digit (<c>ATN3303</c>). A registration
    /// (<c>N377L</c>) is not one.
    /// </summary>
    public static bool IsAirlineStyleCallsign(string callsign) =>
        (callsign.Length >= 4) && callsign[..3].All(char.IsAsciiLetterUpper) && char.IsAsciiDigit(callsign[3]);

    /// <summary>
    /// The three-letter ICAO operator of an airline-style callsign (letters then digits) the fleet data knows and the
    /// airport's sidecar does not list in <c>gaOperators</c>; null for a registration and for a listed GA operator.
    /// </summary>
    private static string? OperatorCode(string callsign, IReadOnlySet<string> gaOperators)
    {
        if (!IsAirlineStyleCallsign(callsign))
        {
            return null;
        }

        string code = callsign[..3];
        if (gaOperators.Contains(code))
        {
            return null;
        }

        return AirlineFleets.TryGetAirline(code, out _) || RampAliases.ContainsKey(code) ? code : null;
    }

    /// <summary>A gate name: an optional upper-case letter, one to three digits, then an optional upper-case letter
    /// ("29", "8B", "F8", "A13R", "G101").</summary>
    public static bool IsGateName(string name)
    {
        int i = 0;
        if ((i < name.Length) && char.IsAsciiLetterUpper(name[i]))
        {
            i++;
        }

        int digits = 0;
        while ((i < name.Length) && char.IsAsciiDigit(name[i]))
        {
            digits++;
            i++;
        }

        if ((digits < 1) || (digits > 3))
        {
            return false;
        }

        if ((i < name.Length) && char.IsAsciiLetterUpper(name[i]))
        {
            i++;
        }

        return i == name.Length;
    }

    private static bool IsRampOf(string name, string ramp) =>
        (name.Length > ramp.Length) && name.StartsWith(ramp, StringComparison.OrdinalIgnoreCase) && char.IsAsciiDigit(name[ramp.Length]);

    /// <summary>An operator's named ramp (FDX1, DHL2, JSX3): a known operator code followed by a digit.</summary>
    private static bool IsOperatorRamp(string name) =>
        (name.Length >= 4)
        && name[..3].All(char.IsAsciiLetterUpper)
        && char.IsDigit(name[3])
        && (AirlineFleets.TryGetAirline(name[..3], out _) || RampAliases.ContainsValue(name[..3].ToUpperInvariant()));
}

/// <summary>A parking area's stand pool for one aircraft type (<see cref="ArrivalParkingPicker.AreaPool"/>).</summary>
/// <param name="Names">The stands that fit the type, or every stand of the area when none fits; ordinal order, never empty.</param>
/// <param name="AreaStandCount">How many stands the area has in all.</param>
/// <param name="Fits">Whether <paramref name="Names"/> are the stands that fit the type, not the whole-area fall-back.</param>
internal sealed record ParkingAreaPool(IReadOnlyList<string> Names, int AreaStandCount, bool Fits);

internal static partial class ArrivalParkingPickerLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[TaxiIn] {Callsign}: no taxi route reaches {Stand}; draws")]
    internal static partial void NoTaxiRouteReachesTheStand(this ILogger logger, string callsign, string stand);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[TaxiIn] {Callsign}: the remarks' stand {Stand} is held by another aircraft; draws instead")]
    internal static partial void TheRemarkStandIsHeld(this ILogger logger, string callsign, string stand);
}
