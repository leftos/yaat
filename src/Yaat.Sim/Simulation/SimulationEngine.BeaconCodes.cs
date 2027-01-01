using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Simulation;

// Where the session's discrete beacon codes come from, and which of them are in use.
public sealed partial class SimulationEngine
{
    /// <summary>
    /// Whether the session draws its codes at random. What the pool knows of the codes in use is kept exact only then: a session
    /// that gives codes in order has to give the ones its recording holds, which were given without it.
    /// </summary>
    private bool DrawsBankedCodes => Scenario is { BeaconAllocation: BeaconAllocation.Banked };

    /// <summary>
    /// Sets the pool up as the scenario's <see cref="SimScenarioState.BeaconAllocation"/> says, from its ARTCC config, student
    /// position and seed. Banked: at random from the banks <see cref="BeaconBankSource"/> finds, or in order from 0001 with none.
    /// Sequential: in order from the STARS banks of the student's own facility, as live sessions did before the switch; a load in
    /// the Sim alone skips this call then, since such a load never had banks and its replays keep their codes.
    /// </summary>
    public void ConfigureBeaconCodes()
    {
        SimScenarioState scenario = Scenario!;
        string? facilityId = scenario.StudentPosition?.FacilityId;
        BeaconCodePool.InBankedSession = scenario.BeaconAllocation == BeaconAllocation.Banked;
        if (scenario.BeaconAllocation == BeaconAllocation.Banked)
        {
            DrawBeaconCodesFromBanks(scenario, facilityId);
            return;
        }

        StarsConfig? stars = string.IsNullOrEmpty(facilityId) ? null : scenario.ArtccConfig?.GetStarsConfigForFacility(facilityId);
        BeaconCodePool.ConfigureBanks(stars?.BeaconCodeBanks ?? []);
    }

    /// <summary>Empties the pool for a load. A Banked session loaded before this one left it drawing from its own banks.</summary>
    private void ResetBeaconCodes()
    {
        BeaconCodePool.Clear();
        BeaconCodePool.ConfigureBanks([]);
        BeaconCodePool.InBankedSession = false;
    }

    /// <summary>
    /// Gives a load's aircraft their codes, once the ARTCC config and the student whose facility's banks they come from are known.
    /// Sequential configures no bank: a load in the Sim alone never had any.
    /// </summary>
    private void GiveLoadedAircraftBeaconCodes(IEnumerable<AircraftState> aircraft)
    {
        ConfigureBankedBeaconCodes();
        ScenarioLoader.AssignSpawnBeacons(BeaconCodePool, aircraft);
    }

    /// <summary>
    /// Empties the pool for a restore and takes the snapshot's way of giving codes. The snapshot's random stream goes only into a
    /// pool that already draws at random, and a checkpoint's reload runs on the default way: only the snapshot says the session
    /// is Banked.
    /// </summary>
    private void ResetBeaconCodesForRestore(BeaconAllocation allocation)
    {
        Scenario?.BeaconAllocation = allocation;
        BeaconCodePool.Clear();
        BeaconCodePool.InBankedSession = DrawsBankedCodes;
        ConfigureBankedBeaconCodes();
    }

    private void ConfigureBankedBeaconCodes()
    {
        if (DrawsBankedCodes)
        {
            ConfigureBeaconCodes();
        }
    }

    /// <summary>The pool as a snapshot carries it; <paramref name="byAircraft"/> names the aircraft present by their codes.</summary>
    private BeaconCodePoolDto CaptureBeaconCodes(Dictionary<uint, string> byAircraft) =>
        new()
        {
            AssignedCodes = byAircraft,
            NextCandidate = BeaconCodePool.NextCandidate,
            BankCursors = new Dictionary<int, uint>(BeaconCodePool.BankCursors),
            Rng = BeaconCodePool.DrawState,
            UsedCodes = DrawsBankedCodes ? BeaconCodePool.UsedCodes : null,
        };

    private void RestoreBeaconCodes(BeaconCodePoolDto pool)
    {
        IEnumerable<uint> used = pool.UsedCodes ?? (IEnumerable<uint>?)pool.AssignedCodes?.Keys ?? [];
        foreach (uint code in used)
        {
            BeaconCodePool.MarkUsed(code);
        }

        BeaconCodePool.RestoreCursors(pool.NextCandidate, pool.BankCursors);
        BeaconCodePool.RestoreDraw(pool.Rng);
    }

    /// <summary>
    /// What an amendment already applied to <paramref name="ac"/> owes the pool. Filing a plan on a target with none draws a code
    /// by the plan as amended, unless the amendment gave one or deleted it (ERAM <c>AM</c> BCN deletion); the transmitted code
    /// stays, since the pilot keeps squawking the current one until the controller issues SQ. A typed code is marked used, and
    /// the code it replaced, <paramref name="codeBefore"/>, is given up.
    /// </summary>
    private void SettleAmendedBeaconCode(AircraftState ac, FlightPlanAmendment amendment, bool filed, uint codeBefore)
    {
        if (filed && (ac.Transponder.AssignedCode == 0) && !amendment.ClearBeaconCode)
        {
            // Attribute the filing draw to whatever the amendment carries: the ERAM VP path stamps
            // its sector (7110.65 §5-2-7.a); instructor/STARS filing paths carry null.
            ac.Transponder.AssignCode(
                BeaconCodePool.AssignCode(new BeaconFlight(ac.FlightPlan.IsVfr, ac.FlightPlan.Destination)),
                amendment.BeaconAssignedByFacilityId,
                amendment.BeaconAssignedBySectorId
            );
        }
        else if (DrawsBankedCodes && (ac.Transponder.AssignedCode != codeBefore))
        {
            MarkBeaconCodeUsed(ac.Transponder.AssignedCode);
            ReleaseUnlessHeld(codeBefore, ac);
        }
    }

    /// <summary>Gives up the code of an aircraft that is about to draw another; in order, whoever else has it.</summary>
    private void ReleaseBeforeRecycle(AircraftState ac) => ReleaseGivenUpCode(ac, ac.Transponder.AssignedCode);

    /// <summary>
    /// Gives up a code <paramref name="formerHolder"/> no longer has: at random unless another aircraft has it, in order whoever has it.
    /// </summary>
    private void ReleaseGivenUpCode(AircraftState formerHolder, uint code)
    {
        if (DrawsBankedCodes)
        {
            ReleaseUnlessHeld(code, formerHolder);
            return;
        }

        BeaconCodePool.Release(code);
    }

    /// <summary>Gives up the code of an aircraft that left the world or the spawn queue, unless another aircraft has it.</summary>
    private void ReleaseBeaconCodeOf(AircraftState departed)
    {
        if (DrawsBankedCodes)
        {
            ReleaseUnlessHeld(departed.Transponder.AssignedCode, departed);
        }
    }

    private void ReleaseUnlessHeld(uint code, AircraftState formerHolder)
    {
        IEnumerable<AircraftState> aircraft = World.GetSnapshot().Concat(Scenario?.DelayedQueue.Select(d => d.Aircraft.State) ?? []);
        if (!aircraft.Any(ac => HoldsBeaconCode(ac, code, formerHolder)))
        {
            BeaconCodePool.Release(code);
        }
    }

    /// <summary>A live-traffic shadow holds the code it squawks too: the feed's codes are reserved as long as it squawks them.</summary>
    private static bool HoldsBeaconCode(AircraftState ac, uint code, AircraftState formerHolder) =>
        ((ac.Transponder.AssignedCode == code) && !ReferenceEquals(ac, formerHolder)) || (ac.IsShadow && (ac.Transponder.Code == code));

    private void MarkBeaconCodeUsed(uint code)
    {
        if (code != 0)
        {
            BeaconCodePool.MarkUsed(code);
        }
    }

    /// <summary>
    /// Puts a spawned aircraft in the world. One with the same callsign that it replaces there leaves without
    /// <see cref="RemoveFromWorld"/>, so its code is given up here.
    /// </summary>
    private void AddToWorld(AircraftState spawned)
    {
        AircraftState? replaced = World.FindAircraft(spawned.Callsign);
        World.AddAircraft(spawned);
        if (replaced is not null)
        {
            ReleaseBeaconCodeOf(replaced);
        }
    }

    /// <summary>Drops the spawns waiting under <paramref name="callsign"/>, and with them the codes they were loaded with.</summary>
    public void DropQueuedSpawns(string callsign)
    {
        if (Scenario is not { } scenario)
        {
            return;
        }

        List<DelayedSpawn> dropped =
        [
            .. scenario.DelayedQueue.Where(e => e.Aircraft.State.Callsign.Equals(callsign, StringComparison.OrdinalIgnoreCase)),
        ];
        foreach (DelayedSpawn spawn in dropped)
        {
            scenario.DelayedQueue.Remove(spawn);
            ReleaseBeaconCodeOf(spawn.Aircraft.State);
        }
    }

    /// <summary>
    /// Takes a recorded spawn's code into the pool. A generator's spawn drew its code live, so the draw is made again, for the
    /// stream and the free codes to move as they did; a code recorded otherwise wins over it. A synthetic spawn stands in for an
    /// aircraft whose own draw, if it had one, is on the tape already, so nothing is drawn for it.
    /// </summary>
    private void TakeRecordedSpawnBeaconCode(AircraftState state, bool isSynthetic)
    {
        if (!DrawsBankedCodes || !state.FlightPlan.HasFlightPlan)
        {
            return;
        }

        uint recorded = state.Transponder.AssignedCode;
        if (!isSynthetic)
        {
            uint drawn = BeaconCodePool.AssignCode(new BeaconFlight(state.FlightPlan.IsVfr, state.FlightPlan.Destination));
            if (drawn != recorded)
            {
                BeaconCodePool.Release(drawn);
                _logger.ReplayFidelitySpawnBeaconCode(state.Callsign, Scenario!.ElapsedSeconds, drawn, recorded);
            }
        }

        MarkBeaconCodeUsed(recorded);
    }

    private void DrawBeaconCodesFromBanks(SimScenarioState scenario, string? facilityId)
    {
        BeaconCodePool.ConfigureBanks([]);
        if (scenario.ArtccConfig is not { } config)
        {
            return;
        }

        if (BeaconBankSource.For(config, facilityId) is not { } banks)
        {
            _logger.NoBeaconBanksForTheStudentFacility(facilityId, config.Facility.Id);
            return;
        }

        BeaconCodePool.DrawFromBanks(banks, scenario.RngSeed);
    }
}

internal static partial class SimulationEngineBeaconCodesLog
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "No beacon code banks for student facility {FacilityId} in {ArtccId}; codes are given in order from 0001"
    )]
    internal static partial void NoBeaconBanksForTheStudentFacility(this ILogger logger, string? facilityId, string artccId);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[replay-fidelity] spawn of {Callsign} at t={T} drew beacon code {Drawn:D4}, recorded {Recorded:D4}; the recorded code is kept"
    )]
    internal static partial void ReplayFidelitySpawnBeaconCode(this ILogger logger, string callsign, double t, uint drawn, uint recorded);
}
