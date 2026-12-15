# vNAS strip ink: the `Annotations` byte format

vNAS's strip item DTO carries a nullable byte array `Annotations` (MessagePack key 6; base64 text over JSON). The deployed vStrips web client (https://strips.virtualnas.net/, client version 1.8.1) decodes and draws it; this is read from that client's public bundle. The web client only displays ink: it has no encoder and no pen input, so the writer is another client (presumably a pen client such as the iOS app the vStrips manual says is in development).

YAAT reads and writes this format with `StripInkCodec` alone and holds the decoded strokes; see Strip ink in [flight-strips.md](flight-strips.md).

## Encoding (confirmed from the decoder)

1. Over JSON the field is base64 text; it decodes to **raw DEFLATE** bytes (no zlib or gzip header; .NET `DeflateStream`).
2. The inflated payload is: `byte version` (must be 1), then `varint strokeCount`.
3. Each stroke:
   - `byte flags`: bit 0 set means the width varies along the stroke; bits 1-3 pick the colour from the palette `#000000`, `#D90000`, `#008C00`, `#004DE6` (indexes 4-7 fall back to black); bits 4-7 are never read.
   - `byte width`: stroke width = value / 10 (0 to 25.5 units).
   - `varint pointCount`.
   - Points: the first is `varint x, varint y`; each later point is `zigzag dx, zigzag dy` added to the previous one. Every coordinate is divided by 8 (a 1/8-unit grid).
   - When flags bit 0 is set, one `zigzag` width delta per point follows the point list: a running value starts at 16 and each delta is added to it (the first point gets one too); that point's width = width × value / 16.
4. Varints are LEB128 (7 bits per byte, low group first, high bit = more follows). Zigzag is the protobuf mapping (0→0, 1→-1, 2→1, 3→-2).

## Coordinates and drawing

- Strokes draw in an SVG over the strip with `viewBox 0 0 540 66` for a full strip and `0 0 270 66` for a half strip (a right-half strip's overlay is shifted right by half). Units are strip pixels, origin top-left, y down; strokes may overflow the strip.
- Points are smoothed with quadratic curves through segment midpoints, round caps and joins. A constant-width stroke is one path; a varying-width stroke draws each segment at its point's width.
- The overlay draws on every strip type (departure, arrival, blank, half strips, separators), above the typed annotation boxes. The ink is independent of the typed boxes (`FieldValues`).
- A string that fails to decode draws nothing (logged); null and zero strokes both draw nothing.

## Not known

How a writer quantises pen pressure into the width deltas; size limits; whether the vNAS server validates the bytes; whether clearing ink sends null or zero strokes; any version other than 1.
