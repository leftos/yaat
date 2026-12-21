using System.Globalization;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;

namespace Yaat.Sim.Commands;

/// <summary>
/// The one TCP→owner chain and the one identity resolver, shared by the live server, server-side reconstruction
/// and the in-engine replay applier. AS-prefix extraction, scenario-first TCP→Owner resolution with the ARTCC-config
/// fallback chain read from <see cref="SimScenarioState.ArtccConfig"/>, owner→TCP lookup, and connection→identity
/// resolution over a <see cref="PositionSelections"/>. No I/O, no broadcast, no state of its own.
/// </summary>
public static class TrackResolver
{
    /// <summary>
    /// Splits a command string into its AS-prefix override (if any) and the remainder.
    /// "AS 3Y ACCEPT" → ("ACCEPT", "3Y"). Standalone "AS 3Y" returns the original
    /// command and a null override so callers parse it as a normal SetActivePositionCommand.
    /// </summary>
    public static (string Remainder, string? AsOverrideTcp) ExtractAsPrefix(string command)
    {
        string trimmed = command.TrimStart();
        string upper = trimmed.ToUpperInvariant();
        if (!upper.StartsWith("AS ", StringComparison.Ordinal))
        {
            return (command, null);
        }

        string[] parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
        {
            // Standalone "AS" or "AS 3Y" — handled by SetActivePositionCommand path
            return (command, null);
        }

        string tcpCode = parts[1].ToUpperInvariant();
        string remainder = string.Join(' ', parts.Skip(2));
        return (remainder, tcpCode);
    }

    /// <summary>
    /// Resolves a TCP code (e.g. "3Y") to a TrackOwner. Checks the scenario's student TCP first (CRC registers as
    /// the student position; multiple positions can share a TCP, e.g. OAK_TWR and OAK_GND both use 3O), then the
    /// scenario's ATC positions, then — when the scenario carries an ARTCC config — the student facility's TCP
    /// table, ERAM codes (<c>C44</c>), STARS interfacility handoff codes entered from the student facility
    /// (<c>`31H</c>), then ERAM→STARS prefixed codes (<c>Q2B</c>) and a neighbouring center's sector (<c>L25</c>, ZLA
    /// sector 25), which name their receiving facility and so resolve without a student facility. A code no table knows
    /// is tried as a position callsign (<c>OAK_GND</c>) — the form a CRC position outside the student facility, or one
    /// sharing its TCP with another position, is selected by.
    /// A callsign listed under two facilities names the twin in <paramref name="facilityHint"/> (the entering
    /// controller's facility), else the first in the config; the hint plays no part in any other step.
    /// </summary>
    public static TrackOwner? ResolveTcpToOwner(SimScenarioState scenario, string tcpCode, string? facilityHint)
    {
        if (
            scenario.StudentPosition is not null
            && scenario.StudentTcp is not null
            && string.Equals(scenario.StudentTcp.ToString(), tcpCode, StringComparison.OrdinalIgnoreCase)
        )
        {
            return scenario.StudentPosition;
        }

        foreach (ResolvedAtcPosition atc in scenario.AtcPositions)
        {
            if (atc.Tcp is not null && string.Equals(atc.Tcp.ToString(), tcpCode, StringComparison.OrdinalIgnoreCase))
            {
                return atc.Owner;
            }
        }

        ArtccConfigRoot? artccConfig = scenario.ArtccConfig;
        if (artccConfig is null)
        {
            return null;
        }

        string? facilityId = scenario.StudentPosition?.FacilityId;
        if (!string.IsNullOrEmpty(facilityId))
        {
            TrackOwner? resolved =
                artccConfig.ResolveTcpCode(facilityId, tcpCode)
                ?? artccConfig.ResolveEramCode(tcpCode)
                ?? artccConfig.ResolveStarsHandoffCode(facilityId, tcpCode, scenario.AtcPositions);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        return artccConfig.ResolveEramToStarsHandoffCode(tcpCode)
            ?? RosterCenterSector(scenario, artccConfig.ResolveEramToNeighborCenterHandoffCode(tcpCode))
            ?? ResolvePositionName(artccConfig, tcpCode, facilityHint);
    }

    /// <summary>
    /// The scenario ATC position working <paramref name="sector"/>'s center and sector under its own callsign (ZJX sector
    /// 30 is <c>JAX_30_CTR</c>), else <paramref name="sector"/> itself: a neighbouring center's sector resolves to a
    /// made-up callsign, which would never match the position the scenario created for it.
    /// </summary>
    private static TrackOwner? RosterCenterSector(SimScenarioState scenario, TrackOwner? sector)
    {
        if (sector is null)
        {
            return null;
        }

        foreach (ResolvedAtcPosition atc in scenario.AtcPositions)
        {
            TrackOwner owner = atc.Owner;
            if (
                (owner.OwnerType == TrackOwnerType.Eram)
                && string.Equals(owner.FacilityId, sector.FacilityId, StringComparison.OrdinalIgnoreCase)
                && (int.TryParse(owner.SectorId, NumberStyles.None, CultureInfo.InvariantCulture, out int rosterSector))
                && (int.TryParse(sector.SectorId, NumberStyles.None, CultureInfo.InvariantCulture, out int typedSector))
                && (rosterSector == typedSector)
            )
            {
                return owner;
            }
        }

        return sector;
    }

    /// <summary>
    /// The position named by a callsign (<c>OAK_GND</c>, the twin in <paramref name="facilityHint"/> when the callsign is
    /// listed under several facilities) or, where a config carries several positions of one callsign, by
    /// <c>{callsign}@{code}</c> (<c>NCT_APP@1M</c>, <c>OAK_TWR@1O</c>) with the code <see cref="AsPrefixCode"/> gives the
    /// position, which needs no hint. Null when no position matches.
    /// </summary>
    private static TrackOwner? ResolvePositionName(ArtccConfigRoot artccConfig, string name, string? facilityHint)
    {
        int at = name.IndexOf('@');
        if (at < 0)
        {
            PositionConfig? position = artccConfig.FindPositionByCallsign(name, facilityHint);
            return position is null ? null : artccConfig.ResolvePosition(position.Id);
        }

        string callsign = name[..at];
        string code = name[(at + 1)..];
        foreach (PositionConfig candidate in artccConfig.FindPositionsByCallsign(callsign))
        {
            TrackOwner? owner = artccConfig.ResolvePosition(candidate.Id);
            if ((owner is not null) && AsPrefixCode(owner).Equals(code, StringComparison.OrdinalIgnoreCase))
            {
                return owner;
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves a TCP code to a <see cref="Tcp"/> by searching the scenario's ATC positions, then the student
    /// facility's TCP table in the scenario's ARTCC config.
    /// </summary>
    public static Tcp? FindTcpByCode(SimScenarioState scenario, string tcpCode)
    {
        foreach (ResolvedAtcPosition atc in scenario.AtcPositions)
        {
            if (atc.Tcp is not null && string.Equals(atc.Tcp.ToString(), tcpCode, StringComparison.OrdinalIgnoreCase))
            {
                return atc.Tcp;
            }
        }

        ArtccConfigRoot? artccConfig = scenario.ArtccConfig;
        if (artccConfig is null)
        {
            return null;
        }

        string? facilityId = scenario.StudentPosition?.FacilityId;
        if (string.IsNullOrEmpty(facilityId))
        {
            return null;
        }

        return artccConfig.FindTcpByCode(facilityId, tcpCode);
    }

    /// <summary>
    /// The code an <c>AS {code}</c> prefix names <paramref name="owner"/> by, so a command issued as that owner
    /// round-trips through <see cref="ResolveTcpToOwner"/> on replay: <c>C{sector}</c> for an ERAM sector,
    /// <c>{subset}{sector}</c> for a STARS TCP, else the owner's callsign.
    /// </summary>
    public static string AsPrefixCode(TrackOwner owner)
    {
        if ((owner.OwnerType == TrackOwnerType.Eram) && (owner.SectorId is not null))
        {
            return $"C{owner.SectorId}";
        }

        if ((owner.Subset is not null) && (owner.SectorId is not null))
        {
            return $"{owner.Subset}{owner.SectorId}";
        }

        return owner.Callsign;
    }

    /// <summary>
    /// Returns the TCP corresponding to a given owner by searching the scenario's ATC positions, then falling back to
    /// the student TCP, each compared by <see cref="TrackOwner.MatchesPosition"/> (a same-callsign position in another
    /// facility is someone else). An owner the scenario does not list as an ATC position still resolves through the
    /// student facility's TCP table, so a handoff to an unstaffed, unlisted TCP can be redirected to the attended TCP it
    /// consolidates into and auto-accept can leave it for the CRC controller.
    /// </summary>
    public static Tcp? FindTcpForOwner(TrackOwner owner, SimScenarioState scenario)
    {
        foreach (ResolvedAtcPosition atc in scenario.AtcPositions)
        {
            if (atc.Owner.MatchesPosition(owner))
            {
                return atc.Tcp;
            }
        }

        if (scenario.StudentPosition is not null && scenario.StudentTcp is not null && owner.MatchesPosition(scenario.StudentPosition))
        {
            return scenario.StudentTcp;
        }

        if (
            (owner.FacilityId is { } facilityId)
            && (owner.Subset is { } subset)
            && (owner.SectorId is { } sectorId)
            && (scenario.ArtccConfig is { } artccConfig)
        )
        {
            return artccConfig.FindTcpByCode(facilityId, subset, sectorId);
        }

        return null;
    }

    /// <summary>
    /// The identity a command from <paramref name="connectionId"/> acts as: the AS override when given; else, for an
    /// AI-controller connection, the position its connection id names (resolved from the ARTCC config, so it needs
    /// no student facility and no AS prefix); else the position the connection selected earlier; else the student.
    ///
    /// The AI branch is checked before the selected-position map on purpose. An AI position works the position its
    /// connection id names and cannot select another, while the map is shared with replay and keyed only by
    /// connection id — so a recorded active-position selection carrying an AI connection id would otherwise
    /// displace the live AI's identity.
    ///
    /// An AS override naming a callsign listed under two facilities picks the twin in the facility of the identity the
    /// connection would have without the override.
    /// </summary>
    public static TrackOwner? ResolveIdentity(SimScenarioState scenario, PositionSelections selections, string connectionId, string? asOverrideTcp)
    {
        TrackOwner? own = ResolveOwnIdentity(scenario, selections, connectionId);
        return asOverrideTcp is null ? own : ResolveTcpToOwner(scenario, asOverrideTcp, own?.FacilityId);
    }

    /// <summary>
    /// The identity a connection acts as without an AS override: an AI connection's own position, else its selected
    /// position, else the student. The facility hint for a position the connection names by callsign.
    /// </summary>
    public static TrackOwner? ResolveOwnIdentity(SimScenarioState scenario, PositionSelections selections, string connectionId)
    {
        if (AiConnectionId.TryParse(connectionId, out string? positionId) && scenario.ArtccConfig?.ResolvePosition(positionId) is { } aiPosition)
        {
            return aiPosition;
        }

        if (selections.TryGet(connectionId, out TrackOwner? selected))
        {
            return selected;
        }

        return scenario.StudentPosition;
    }
}
