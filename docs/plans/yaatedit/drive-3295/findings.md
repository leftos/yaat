# YAATEdit drive pass (YAAT-3295)

The Scenario Editor and the Airport Editor driven in the running client through the client-driver MCP on feat/yaatedit (yaat c01a620e4, yaat-server 5d2c1523), against a throwaway app-data folder and a scratch sidecar checkout, with Test in Room on the feature server. Each finding is its own Linear issue under YAAT-3295's parent; screenshots sit beside this file.

## 1. Scenario Editor: the YAAT-only chip reads "ATCTrainer-compatible" for a copy whose sidecar holds YAAT-only settings

- Kind: functional bug; severity: major
- Repro: Open a vNAS scenario as a working copy; type `28R 30` in OAK Active runways (chip stays compatible); pick Student lowest position GND and tick Live session (chip: "YAAT-only: 3 settings"); undo twice (chip back to compatible with GND and runways still set); Save (sidecar holds activeRunways OAK, chip compatible); change the sidecar on disk and answer Reload from disk, or Import a zip with Keep id (chip compatible); toggle a generator Enabled box (chip jumps to "YAAT-only: 4").
- Expected and actual: The chip counts every YAAT-only setting on open, reload, import, undo and every edit (USER_GUIDE "YAAT-only settings"). Actual: only the pickers, checkboxes and generator rows recompute it. Related: Export clean JSON of such a copy says nothing about dropping active runways and the student lowest position.
- Screenshots: `03-general-after-edits.png`, `05-chip-still-compatible-after-three-yaat-only-settings.png`, `06-after-two-undos-chip.png`, `07-after-save.png`, `12-after-reload-from-disk.png`, `31-generators-after-enabled-toggle-and-vfr-add.png`

## 2. Scenario Editor: Test in Room stays disabled after joining a room until the list selection changes

- Kind: functional bug; severity: minor
- Repro: Open the Scenario Editor with a working copy open while offline; connect and create a room.
- Expected and actual: Test in Room enables once connected, in a room and a mentor. Actual: it stays disabled (enabled=False seven seconds after the room was created) until another list row is clicked.
- Screenshots: `33-test-in-room-disabled-in-room.png`, `34-main-window-in-room.png`

## 3. Airport Editor: Fillet mode offers Force on a corner it cannot build, and Write sidecar then writes the rejected override

- Kind: functional bug; severity: minor
- Repro: Open OAK, press Fillet, click the amber "Skipped, can force" RAMP/RAMP corner near B1 (Why: "The arms are nearly parallel: a hairpin no aircraft turns through."), tick Force, then File > Write sidecar.
- Expected and actual: Force is disabled with "Force can't build this corner: {reason}" (USER_GUIDE "Fillet corners") and no rejected override is written. Actual: Force is enabled, ticking it shows "Override rejected: The two tangent cuts fall on the same point.", and Write sidecar writes the rejected `{"taxiways":["RAMP","RAMP"],"force":true}` entry silently.
- Screenshots: `49-fillet-corner-selected.png`, `50-fillet-force.png`, `54-close-guard-sidecar-not-written.png`

## 4. Scenario Editor: a long status message pushes the YAAT-only chip and the Checks badge off the window and is cut off itself

- Kind: visual; severity: minor
- Repro: In a 1100 px editor, Save a copy changed on disk and answer Cancel, or Export clean JSON to a deep folder.
- Expected and actual: The chip and Checks badge stay visible and the verdict readable (ellipsis plus tooltip, verdict before the path). Actual: the message starts with the full path so the verdict is cut, and the chip is pushed to x=1116 in an 1100 px window until another message replaces it.
- Screenshots: `10-cancel-status-line-truncated.png`, `16-export-status-line.png`, `24-editor-after-keep-id.png`

## 5. Scenario Editor: the generator "YAAT-only" badge beside Enabled is clipped at the right edge

- Kind: visual; severity: minor
- Repro: Open S1-OAK-2/3/4 at the default 1100x700, collapse Settings, ATC positions and Initialization triggers, look at the Generators arrival rows.
- Expected and actual: The badge fits or the row wraps. Actual: it reads "YAAT-onl".
- Screenshots: `30-generators-section.png`

## 6. Scenario Editor: the status line does not report Import, merge Apply or Delete

- Kind: usability-polish; severity: minor
- Repro: Export clean JSON, then Import a zip with New id, Import with Keep id, Apply a Compare merge, Delete a copy.
- Expected and actual: The status line reports what the last command did. Actual: it keeps the export message through all four.
- Screenshots: `25-after-import-new-id.png`, `29-after-delete.png`

## 7. Scenario Editor: Duplicate and Import New id select the new row while the editor keeps the old copy, and the copies share one name

- Kind: usability-polish; severity: minor
- Repro: Open a working copy, press Duplicate (or Import the exported zip with New id), then Delete.
- Expected and actual: The new copy is told apart (e.g. a "(copy)" suffix) and the selection and editor agree. Actual: the new row is highlighted while the editor shows the source; Delete names two rows and deleted the New-id import; its dialog says "its server link and merge base are deleted" for a local-only copy.
- Screenshots: `13-after-duplicate.png`, `25-after-import-new-id.png`, `28-delete-confirm.png`

## 8. Scenario Editor: a generator Enabled box with no sidecar entry draws indeterminate, and one click turns the generator off

- Kind: usability-polish; severity: minor
- Repro: Open S1-OAK-2/3/4 (sidecar aircraftGeneratorsEnabled empty), click an arrival generator's Enabled box once.
- Expected and actual: An unset switch reads as on. Actual: the indeterminate glyph; one click disables the generator and adds a YAAT-only setting.
- Screenshots: `30-generators-section.png`, `31-generators-after-enabled-toggle-and-vfr-add.png`

## 9. Scenario Editor: Compare of an imported zip ignores the zip's sidecar, and the id question returns after Apply

- Kind: usability-polish; severity: minor
- Repro: Export a copy as a zip, change its name, primary approach and sidecar studentLowestPosition, Import it, answer Compare..., choose sides, Apply.
- Expected and actual: The zip's YAAT-only differences show in the merge window (or the window says they are not merged), and the file is done after Apply. Actual: only scenario-file differences show, Apply keeps the working copy's sidecar, and the id question opens again with Compare... as the default.
- Screenshots: `19-merge-window-compare-import.png`, `20-merge-choices-made.png`, `22-import-question-asked-again-after-apply.png`

## 10. Scenario Editor: Active runways lists one unlabeled box per airport named anywhere in the scenario

- Kind: usability-polish; severity: minor
- Repro: Open S1-OAK-2/3/4.
- Expected and actual: The boxes a student session needs, or a collapsed "other airports" group, each with an accessible name. Actual: 19 boxes (one per destination) push Settings off screen, each with no name or AutomationId.
- Screenshots: `02-opened-oak-234-general.png`, `03-general-after-edits.png`

## 11. Airport Editor: movement-area marks are not on the undo stack

- Kind: usability-polish; severity: minor
- Repro: Open OAK, select taxiway P, choose Non-movement.
- Expected and actual: Undo takes the mark back. Actual: Undo stays disabled; only picking Inferred reverts it.
- Screenshots: `44-marked-non-movement.png`

## 12. Scenario Editor: Test in Room's save question says "before exporting it?"

- Kind: usability-polish; severity: minor
- Repro: With unsaved edits press Test in Room.
- Expected and actual: "... before testing it in the room?". Actual: "Save your changes to \"{name}\" before exporting it?"
- Screenshots: `35-test-in-room-save-question.png`

## 13. Merge window: shows raw ids and JSON where the editor shows names

- Kind: usability-polish; severity: minor
- Repro: Open any merge (Import > Compare...).
- Expected and actual: Readable values as the editor shows them. Actual: Student position shows a ULID, ATC position rows show truncated raw JSON under truncated ids, trigger rows are labelled by ULIDs.
- Screenshots: `19-merge-window-compare-import.png`

## 14. Scenario Editor: the notices popup heads an import failure "from the last refresh" and keeps it after later imports

- Kind: usability-polish; severity: minor
- Repro: Import a file that is gone when it is read.
- Expected and actual: A heading that names the import, cleared by a later success. Actual: "1 problem from the last refresh" over "modified.zip: Could not find file ...", kept after later imports succeed.
- Screenshots: `26-notices.png`, `27-notices-open.png`

## 15. Airport Editor: Write sidecar's no-checkout message names the wrong Settings place

- Kind: usability-polish; severity: minor
- Repro: With no sidecar checkout set, mark a taxiway and File > Write sidecar.
- Expected and actual: "Settings > Ground > Sidecar checkout folder". Actual: "Choose one under Settings > Sidecar checkout folder."
- Screenshots: `45-write-sidecar-without-checkout.png`, `46-settings-sidecar-checkout-set.png`

## 16. Airport Editor: the export question says "before closing?" when opening another map

- Kind: usability-polish; severity: minor
- Repro: Edit SFO, then File > Open from vNAS cache > OAK.
- Expected and actual: "... before opening OAK?". Actual: "Export your changes to SFO before closing?"
- Screenshots: `60-close-guard-export-question.png`, `61-second-guard-gate-area-unwritten.png`

## 17. Airport Editor: an issue row names a graph node number, not the feature

- Kind: usability-polish; severity: minor
- Repro: Graph on, place a spot in open water at SFO.
- Expected and actual: The row names SPOT1. Actual: "Error Node #33 (Spot) at (...) has no edges. Origin: GeoJson:spot".
- Screenshots: `57-spot-placed-live-validation.png`

## 18. Airport Editor: an empty window gives no hint and keeps the draw modes live

- Kind: usability-polish; severity: minor
- Repro: Tools > Airport Editor... with no map open.
- Expected and actual: A hint to open a map from File, draw toggles disabled. Actual: a blank canvas, "No issues", every draw mode enabled.
- Screenshots: `40-airport-editor-open.png`

## Could not reach

- A scenario seeded from a bundled sidecar: none ship on this build.
- Whether Test in Room ran the editor's sidecar values: the load succeeded, but no log names the runways or position applied.
- Fillet pin handles and handle drags: no reachable corner had a pin range, and the pipe does not send wheel zoom to the canvas.
- Closing the editor windows by their close box: the pipe has no close action; the guards were driven by opening another map and switching ARTCC.
