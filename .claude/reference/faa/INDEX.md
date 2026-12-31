# FAA Reference Library

Offline markdown reference for aviation simulation.

## Publications

- [FAA Order JO 7110.65 - Air Traffic Control](7110.65/INDEX.md): JO 7110.65CC, effective December 24, 2026, with its [Explanation of Changes](7110.65/explanation_of_changes.md) and the [Pilot/Controller Glossary](7110.65/pcg.md)
- [Aeronautical Information Manual (AIM)](aim/INDEX.md): the Basic edition effective December 24, 2026, with its [Explanation of Changes](aim/explanation_of_changes.md)
- [AC 90-66C - Non-Towered Airport Flight Operations](ac-90-66c/README.md)
- [AC 91-79B - Aircraft Landing Performance and Runway Excursion Mitigation](ac-91-79b/README.md)
- [AC 150/5300-13B - Airport Design (taxiway, taxilane and apron clearance extract)](ac-150-5300-13b/README.md)
- [Airplane Flying Handbook (FAA-H-8083-3C)](afh-8083-3c/README.md)
- [Pilot's Handbook of Aeronautical Knowledge (FAA-H-8083-25C)](phak-8083-25c/README.md)
- [14 CFR extracts: Part 1, Part 61 Subparts A and C, Part 91 Subparts A and B](14-cfr/README.md)

## Which one answers what

- **What a controller does**: 7110.65. **What a pilot is told to do**: the AIM.
- **Non-towered pattern practice** (entry, altitudes, runway choice, CTAF calls): AC 90-66C, then AIM 4-1-9 and 4-3-3.
- **How a maneuver is flown and taught** (pattern legs, takeoffs, landings, go-arounds, multiengine and turboprop transition): the AFH.
- **Performance, weather, airport operations background** (takeoff and landing distance, wind effects, density altitude): the PHAK, chapters 11 and 14.
- **Landing distance margins and runway excursions**: AC 91-79B.
- **What is binding law** (right-of-way, preflight action, student pilot limits, definitions): 14 CFR. ACs and handbooks are guidance only.
- **Airport geometry**: AC 150/5300-13B extract.

## Source

- 7110.65: https://www.faa.gov/air_traffic/publications/atpubs/atc_html/, the glossary https://www.faa.gov/air_traffic/publications/atpubs/pcg_html/. `uv run tools/refresh-faa-pubs.py 7110 --check` tells whether the FAA has a newer edition (exit 10); `uv run tools/refresh-faa-pubs.py 7110 --cache .tmp/faa-<edition>`, with an empty cache folder, fetches and converts it. Then correct the edition named above, and the citations of paragraphs that moved.
- AIM: https://www.faa.gov/air_traffic/publications/atpubs/aim_html/, by the same script with `aim` in place of `7110`
- AC 90-66C: https://www.faa.gov/documentLibrary/media/Advisory_Circular/AC_90-66C.pdf
- AC 91-79B: https://www.faa.gov/documentLibrary/media/Advisory_Circular/AC_91-79B_FAA.pdf
- AC 150/5300-13B: owner-supplied PDF, Change 1 with errata
- AFH: https://www.faa.gov/regulations_policies/handbooks_manuals/aviation/airplane_handbook
- PHAK: https://www.faa.gov/regulations_policies/handbooks_manuals/aviation/phak
- 14 CFR: eCFR versioner API, https://www.ecfr.gov/api/versioner/v1/full/<date>/title-14.xml?part=<n>&subpart=<x>
