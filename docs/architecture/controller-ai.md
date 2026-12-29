# Controller AI — tasks, tests and footguns

The controller AI staffs positions the room leaves open: identity, position resolution, staffing and jurisdiction, and the ground brain with its taxi and crossing rules. It consults checked-in facility SOP knowledge as an overlay on its generic 7110.65 rules.

## Subsystem docs

- [controller-ai.md](../controller-ai.md)
- [facility-ops-knowledge.md](../facility-ops-knowledge.md)

## Tasks

| Task | Files, in order |
|------|-----------------|
| **Controller-AI push-off-stand** | `src/Yaat.Sim/ControllerAi/Rules/PushOffStandRule.cs` → `src/Yaat.Sim/Data/Airport/Precompute/PushTargetLiveCheck.cs` → `TugKinematics.Simulate`, `TugNeighbourSweep.cs` |
