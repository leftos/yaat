# Backlog re-plan by user impact

Applies [user-impact.md](user-impact.md) to team YAAT's Linear plan: the project order and the vNext+1 release. No issue changed project, milestone or order within its project, and nothing was taken out of a release or touched in vNext or vHotfix.

## Project order

Feature-branch work, the triage projects and the background programmes stay first, then YAAT Scope as the active programme (owner ruling); the subsystem projects owning groups 1 to 15 follow in rank order; the other subsystem projects keep their relative order; the projects the report lists in its "Deprioritise or cancel in bulk" table come last, before Backlog.

1. Controller AI (feat/controller-ai)
2. Bug reports and feature requests
3. Taxi append
4. Programmes
5. YAAT Scope
6. Taxi routing and airport layouts
7. Ground commands: grammar and readbacks
8. Hold shorts and runway crossings
9. Server: CRC, ERAM, vEDST and rooms
10. Server: coordination, auto-accept and auto-track
11. Traffic pattern and airborne FOLLOW
12. Approaches and holds
13. SIDs, STARs and climb/descend via
14. Command parser and queue
15. Runway safety and solo scoring
16. Pushback, tug moves and stands
17. Ground traffic: follow, give-way and conflicts
18. Taxi navigator: speed, braking and turns
19. Runway exits and landing rollout
20. Pilot readbacks and phraseology
21. Client UI: views, menus and windows
22. STT tuning
23. Speed control and performance limits
24. Airport layout data and sidecars
25. Scenarios, spawning and fleets
26. Live traffic
27. Weather and winds
28. Context menus and flyouts
29. YAATEdit in YAAT
30. Controller-AI coaching
31. Solo training: simulated controllers and call-ups
32. Crossing speeds and speed revert
33. Direct-to, CFIX and crossings on approach
34. Navigation data and route geometry
35. Replay, snapshots and recordings
36. Client-driver MCP and automation pipe
37. Test fixtures and harness
38. Gate, test-all and CI runs
39. Docs, agent tooling and repo hygiene
40. GuideCapture, release and Discord tooling
41. Backlog

The order was written to the projects only, by `linear arrange`'s own project-ordering step (`_place_projects`). A full `linear arrange` would also have moved each listed issue's open sub-issues to its parent's project and milestone: 78 sub-issues to another project (most under YAAT-3022 and YAAT-4122) and 167 to another milestone (under the "Cause:" parents). That breaks the rule that no issue moves.

STT tuning is ranked (group 15), so it sits with the ranked projects, not with the bulk table. YAAT Scope is in that table too, but by owner ruling it sits right after the programmes, as the active programme.

## Added to vNext+1

Each group's "Cause:" parents, then its listed members that are open and in no Cause group. A member whose parent is closed counts as top-level. No candidate was already in a release.

- **1. Taxi routes wrong, refused, or read back wrong**: YAAT-1623, YAAT-409, YAAT-4361, YAAT-4360, YAAT-1905, YAAT-1906, YAAT-865, YAAT-872, YAAT-4385
- **2. Aircraft stop in the wrong place at hold bars and crossings, including auto-cross**: YAAT-4319, YAAT-4315, YAAT-4320, YAAT-3586, YAAT-1341
- **3. CRC STARS / ERAM / ASDE-X display and handoff faults**: YAAT-3804, YAAT-4357, YAAT-4022, YAAT-3715, YAAT-2840, YAAT-2841, YAAT-4356, YAAT-3808, YAAT-2930, YAAT-3258, YAAT-2848
- **4. Pattern aircraft ignore an assigned altitude or overshoot final**: YAAT-4364, YAAT-4362, YAAT-4367, YAAT-4363
- **5. Approach clearance does not intercept, or rebuilds wrong**: YAAT-4257, YAAT-4329, YAAT-4330, YAAT-4332
- **6. SID/STAR legs flown wrong; climb via kept or lost**: YAAT-4343, YAAT-4344, YAAT-4342, YAAT-1845, YAAT-1870, YAAT-2739, YAAT-3581
- **7. Queued, delayed, WAIT and preset commands run wrong**: YAAT-4322, YAAT-4323, YAAT-4324, YAAT-4326, YAAT-3132, YAAT-3170
- **8. Arrivals go around (or fail to) because runway occupancy is judged wrong**: YAAT-4337, YAAT-3733, YAAT-1371, YAAT-4340
- **9. Pushback ends in the wrong place or is refused**: YAAT-4383, YAAT-4381, YAAT-4384, YAAT-737
- **10. Ground deadlocks and head-ons between moving aircraft**: YAAT-911, YAAT-4198, YAAT-4371, YAAT-2016, YAAT-690, YAAT-4377, YAAT-4378, YAAT-4382, YAAT-4168
- **11. Taxiing aircraft turn, spin or crawl oddly**: YAAT-4370, YAAT-4369, YAAT-3879, YAAT-3471, YAAT-4372, YAAT-1994
- **12. EXIT accepted then ignored; wrong exit or overrun**: YAAT-1293, YAAT-1286, YAAT-4313, YAAT-236, YAAT-353, YAAT-4314
- **13. Readbacks missing, doubled or missing a clause**: YAAT-4308, YAAT-4304, YAAT-4305
- **14. Views keep stale state or draw a different route**: YAAT-4391, YAAT-4392, YAAT-4393
- **15. Speech recognition gets altitudes and callsigns wrong**: YAAT-4038, YAAT-3878, YAAT-1709, YAAT-1711, YAAT-345, YAAT-226, YAAT-1594, YAAT-1597

## Skipped

- YAAT-3025 (group 2): its parent is YAAT-3022 (Work the open rows of the SFO local-technique study), not a "Cause:" parent, so it was left out.
- YAAT-3035 (group 3): its parent is YAAT-3022 (Work the open rows of the SFO local-technique study), not a "Cause:" parent, so it was left out.
- YAAT-4288 (group 4): no longer open.
- YAAT-3536 (group 6): no longer open.
- YAAT-1336 (group 8): no longer open.
- YAAT-3023 (group 12): its parent is YAAT-3022 (Work the open rows of the SFO local-technique study), not a "Cause:" parent, so it was left out.
- YAAT-3024 (group 12): its parent is YAAT-3022 (Work the open rows of the SFO local-technique study), not a "Cause:" parent, so it was left out.
