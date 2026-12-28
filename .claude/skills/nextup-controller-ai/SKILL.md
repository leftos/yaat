---
name: nextup-controller-ai
description: Use when the user invokes /nextup-controller-ai or asks for a nextup session on controller AI only ("work on controller AI", "nextup but controller AI only"). Runs the user-level nextup loop in yaat with the yaat-nextup profile's controller-AI scope, in place of the release fence.
---

# nextup, controller AI only

Load the user-level `nextup` skill with the argument `scope: controller-ai`, and run it exactly as it says, with the `yaat-nextup` profile. The profile's "Scopes" section, `controller-ai` entry, defines what the scope changes: which items the queue holds, the release fence, the slots and the hand-off line. Everything else in `nextup` and `orchestrator` holds unchanged.

Arguments after the command (for example `/nextup-controller-ai until 60% context`) are passed on to `nextup` after the scope.
