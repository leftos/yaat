# YAAT-3189: Info column look for descend via and climb via

The question: how the Aircraft List's Info column shows an aircraft descending via a STAR or climbing via a SID, so it reads differently from a plain route of fixes.

The mock ([mock.png](mock.png)) shows five lanes over the same five aircraft, drawn in the client's Inter 12 on the dark grid at a 240 px column:

- **Today**: "Descending → NIKKT …" reads like "→ WNDML FOOTO …".
- **A**: "DVIA RAZRR5 → NIKKT …" / "CVIA CNDEL6 → LEJAY …", the keyword replacing the leading word.
- **B**: "Descending via RAZRR5 → …" / "Climbing via CNDEL6 → …".
- **C**: today's word with the procedure name in SkyBlue SemiBold.
- **D**: today's word with a DV / CV chip.

The answer: **A**, recorded as an owner ruling on YAAT-3189. A STAR assigned but descended on a plain DM keeps "↓ 11,000 → …".

Rebuild: the mock page was an HTML file rendered headless with Playwright (`npx playwright screenshot --full-page`) using the client's Inter font extracted from Avalonia.Fonts.Inter.
