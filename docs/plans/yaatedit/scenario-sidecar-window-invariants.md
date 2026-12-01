# Scenario Editor sidecar: invariant pass and split (YAAT-3220)

Design record for YAAT-3220, from the invariant pass over feat/yaatedit after the owner's rulings (the editor holds both files; merged everywhere; warn only when a file changed on disk from under YAAT; writing the sidecar saves the copy). The exploration map beside it is [scenario-sidecar-window-map.md](scenario-sidecar-window-map.md); where they disagree, this file wins.

## Corrections to the map

- The server already merges every fresh load (yaat-server `ScenarioLifecycleService`), but from its bundled `Data/ARTCCs`, never the author's checkout.
- Clearing the parts with `session.Edit` is wrong under "merged everywhere": the move changes where each part is written, not the document the panels show.

## Actors

The editor session in memory; its one save path (`TrySaveAsync`, writes off the UI thread), which writes both files; imports, merges and compares writing the copy in-process (`ReplacingAsync`); Test in Room (carries the editor's sidecar, which the server uses over its bundled one); Duplicate / fresh copy / import with a new id (each copies the source's sidecar to the new id) / delete; writers outside the process (a second YAAT, a text editor, git); satellite windows editing the session; the merge editor's own session.

## What "changed on disk from under YAAT" means

Per file the session keeps a stamp: the store's `ComputeVersion` hash of the decoded text, or "absent", plus the sidecar's resolved path. Both are read with the open (or Reload); each is refreshed only by that file's own successful write (or the writer's Unchanged result), and the copy's also by an in-process import or merge (`ApplyReplaced`). "Changed" means the current stamp differs when the next write of either file starts. Stamps live in memory only.

## Invariants

- I1 Nothing is lost, at most duplicated: sidecar first, then copy; the copy is backed up first (forced even with backups set to 0).
- I2 The merged view is the same at every step of the move (the sidecar wins per kind and carries every kind).
- I3 A YAAT-only kind belongs to the sidecar when the sidecar file holds its key; editing it writes the sidecar. The window's Write puts all five scenario keys in the sidecar, empty where empty.
- I4 Parts the merge cannot address (no id, or a repeated id) stay in the copy.
- I5 Stamps kept as above. I6 The check happens inside the write call (store under its lock before the backup; writer after it reads the file). I7 One question per cause (the on-disk question and the overwrite-an-import question never fire for the same change). I8 Every refusal is decided before the first byte is written. I9 One writer at a time (the save path). I10 A save snapshots the merged text, both stamps and the target when it starts, and writes only that snapshot.
- I11 The sidecar is resolved once at open from the checkout setting and the JSON's `artccId` and `id`; if the store's folder or id differs from the JSON's, sidecar writing is off.
- I12 Readers that stand for what the editor shows read the copy merged: Test in Room, full export, Duplicate, the RPO sheet, the merge's Apply checks. Merges and compares keep working on plain copies.
- I13 Test in Room runs what the editor shows (a yaat-server change: the load carries the editor's sidecar).
- I14 NONE airports survive as empty token lists (the `ActiveRunways` type drops them today).

## Failure order of the window's Write

| Stops after | On disk | Merged view on reopen | Live session |
|---|---|---|---|
| The checks | nothing written | unchanged | message only |
| Sidecar write fails | nothing changed | unchanged | "Couldn't write the sidecar: …" |
| Sidecar written; copy backup or write fails | parts in both files | unchanged | sidecar stamp refreshed, copy dirty; Save finishes the move |
| Crash between the writes | parts in both files | unchanged | reopens clean; duplicates go at the next Write |
| Both written | parts in the sidecar only | unchanged | clean |

## Model

Extend `ScenarioEditSession` in place: its document is the merged scenario, with a stamp and saved text per file and per-kind sidecar routing; one undo stack; the move is not an undo step; `IsDirty` covers both files; a save splits the document back into the two files. Every panel already reads `Document`. Main risk: the split must exactly reverse the merge for every kind and never drop an unaddressable part, proved by property tests over the committed scenarios.

## Split (in order, each landable alone)

1. Sim: file stamps and compare-and-write (store, writer, a single-file sidecar read sharing the writer's target path).
2. Sim: NONE survives to the writer (check yaat-server's runway seeding first).
3. Sim: the split that reverses the merge (property tests over committed scenarios).
4. Sim: the session holds both files.
5. Client: the on-disk question in the save path.
6. Client and yaat-server: Test in Room and Duplicate carry the merged parts.
7. Client: full export, RPO sheet and merge checks read merged.
8. Client: the window's view-model.
9. The window, its Tools menu item, the settings reword and docs (map briefs E and F).

## Decisions

- Owner: there is no sidecar window. The sidecar is never exposed in the UI: the editor makes one load (copy and sidecar merged) and one save (each part to the file it belongs in). Active runways and the student's lowest position are edited in the editor like any other field. Every save routes each YAAT-only part to the sidecar, so split items 8 and 9 become those editor fields and the settings and docs work.
- Owner: Test in Room runs the editor's sidecar; the load carries it and the server uses it instead of its bundled one (split item 6).
- Owner: the on-disk change check runs on every save.
- Owner: duplicating a copy whose parts live in the sidecar creates a new sidecar under the new id.
- Owner: settings that make a scenario YAAT-only (they need its sidecar, and the scenario is no longer ATCTrainer-compatible) are clearly labelled as YAAT-only in the Scenario Editor, so an author can keep a scenario ATCTrainer-compatible by not using them (YAAT-3221).
- Owner: every path that writes a copy under a new id (Duplicate, an import with a new id, a fresh copy saved under a new id) copies the source's sidecar to the new id (YAAT-3266).
- Owner: YAAT-only settings are not grouped into one section or tab: each sits where it belongs as a first-level field, flagged with a small "YAAT-only" badge beside its label; a status-bar chip says "ATCTrainer-compatible" or "YAAT-only: N settings" and lists them on click; active runways are one runway-list text box per scenario airport, NONE typed as a word (YAAT-3268, YAAT-3221; mock [`canvases/scenario-yaat-only`](../canvases/scenario-yaat-only/index.html), whose Q1 lanes are all superseded by the first-level-field ruling).
- Orchestrator: the split is tracked as YAAT-3261 to YAAT-3269 (items 1-9 in order) and YAAT-3260 (sharing as a two-file zip); the exporter's YAAT-only check and the ARWY finding read merged in YAAT-3267.
- Orchestrator: a move takes one backup even with backups set to 0; the on-disk question offers Overwrite, Reload from disk and Cancel; a copy whose sidecar cannot be read shows a status line.
