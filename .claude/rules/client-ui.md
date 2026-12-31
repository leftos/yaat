---
paths:
  - "src/Yaat.Client*/**"
  - "tools/Yaat.*.Web/**"
  - "**/*.axaml"
---

# Client UI

- **UI text**: every label, tooltip, description, question, error and notice follows [`docs/ui-text.md`](../../docs/ui-text.md); read it before writing or changing one.
- **No newlines in text strings**: Never split `Text="..."`, `Content="..."`, or interpolated strings across lines in `.axaml`/`.cs` — indentation whitespace shows at runtime.
- **Window geometry**: Every window uses `WindowGeometryHelper(window, preferences, "Name", defaultW, defaultH).Restore()`.
