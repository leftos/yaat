# Marks on the ground view's taxi routes

The record of a settled mock for YAAT-4798 (the ground view's taxi route on hover shows planned hold shorts, approved crossings and a stored LUAW or CTO).

## The question

How a shown taxi route tells where the aircraft stops, which runways it may cross already, and whether it holds a line-up or takeoff clearance at the end. Three looks were drawn over real shots of the Oakland ground view.

| Look | What it does | Answer |
|---|---|---|
| A, bars and tags | An orange bar at each planned stop, a green bar with a tick at each approved crossing, tags on stops and on the clearance | **chosen** ([picture](lane-a.jpg)) |
| B, the line tells it | Solid as far as the aircraft may go, dashed after; green over an approved runway | no |
| C, badges | Round badges with text on every mark | no |

## The answers

- **Which routes:** every shown one, menu previews included ([picture](which-routes.jpg), the third column with the second). Where several routes are shown, each mark and tag carries its route's colour as a key.
- **Text:** on stops not cleared ("HS C", "HS 28R") and on the clearance ("LUAW 28L", "CTO 28L"). An approved crossing has none.
- **Colours:** stops `#FF8C1A`, approvals `#35E06F`, both with a black edge. LUAW is a dark tag with a green border, CTO a solid green one.
- A bar that carries a mark does not also show the Hold short filter's own label.

## Rebuilding the pictures

The base shots came from a throwaway GuideCapture scene, kept as [scene.cs.txt](scene.cs.txt): put it among yaat-server's `tools/Yaat.GuideCapture/Scenes/`, register it like its neighbours and run it by name. The marks were drawn over the shots in SVG at the positions the scene logs.
