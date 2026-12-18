# YAAT-3897: obstacle departure rows in the Cleared for takeoff flyout

Mock for the owner question of YAAT-3897 (CTO flyout offers the obstacle departure procedure where one applies): which shape the obstacle departure (ODP) row takes in the IFR Cleared for takeoff flyout.

## What it shows

The IFR Cleared for takeoff flyout for two aircraft, in three side-by-side lanes, one per option:

- KSTS runway 14, whose ODP climbs to 2500 on a heading between 110 and 315 clockwise. The row carries an inline heading box, like Fly heading, and sends `CTO ODP14 {hdg}`.
- KAUN runway 7, whose ODP is "use the YUBBA1 departure". The row is a fixed row sending `CTO ODP7`.

The lanes:

- **A**: one fixed row, "Obstacle departure"; for the heading-range ODP the row gains the heading box with the range as its hint.
- **B**: the same row and command, labelled with the procedure: "ODP: heading 110–315" and "ODP: YUBBA1 departure".
- **C**: an "Obstacle departure ▸" submenu at the top level, shown open, holding the ODP row ("Heading" with its box, or "YUBBA1 departure").

Every lane keeps the existing IFR rows as they are (Cleared for takeoff, Fly heading, Fly runway heading, Custom…), with the ODP row, marked by an amber edge, right after Fly runway heading. There is no VCOA row, since `CTO VCOA` is refused until a later part.

The page is live: typing in a box rewrites the row's command, and clicking a row says what it sends. The KSTS heading box is pre-filled with 200; empty or non-numeric leaves the row unsendable (the sim refuses `CTO ODP14` without a heading), and a heading outside 110–315 turns the box red and the row unsendable (the sim would refuse it).

It is adapted from [takeoff-flyout/takeoff-flyout-mock.html](../takeoff-flyout/takeoff-flyout-mock.html): the same styles and glyphs, plus an ODP glyph.

## Files

- `yaat-3897-odp-rows.html`: the mock; it has no media, so it opens on its own.
- `yaat-3897-odp-rows.png`: the whole page rendered headlessly.

## Rebuild the render

```
uv run ~/.claude/tools/mock-shot/mock_shot.py docs/plans/canvases/yaat-3897-odp-rows/yaat-3897-odp-rows.html <out-dir>
```

Then copy `<out-dir>/full.png` over `yaat-3897-odp-rows.png`.
