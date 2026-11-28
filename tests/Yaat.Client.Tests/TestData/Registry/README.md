# FAA registry fixture

A small real extract of the FAA releasable aircraft registry and the GeoNames US postal codes, read by `NNumberIndexTests`.

## Sources

- FAA releasable aircraft database: https://registry.faa.gov/database/ReleasableAircraft.zip (MASTER.txt, ACFTREF.txt; column layout in https://registry.faa.gov/database/ardata.pdf)
- GeoNames US postal codes: https://download.geonames.org/export/zip/US.zip (US.txt), licensed CC BY 4.0 by GeoNames

Downloaded 2026-11-28 (the FAA files are dated 2026-11-27).

## What the extract holds

- `MASTER.txt`: registrations whose owner ZIP centroid is within 10 NM of Oakland (KOAK), sampled evenly from those whose status is none of 3, 5, 6, 7, 9, 18, 20 and 22, plus every such one within 25 NM of Lone Pine (O26). The index itself keeps only the registered statuses `NNumberIndex.RegisteredStatusCodes` lists.

  Added to those: a few Cessna 172s and rotorcraft near Oakland; rows with one of those statuses near Oakland and Cessna 172s with one anywhere; registered US-owned Cessna 172s whose ZIP is not in US.txt; one registered US-owned row for each make and model in the script's `TARGETS`; a German-owned Cessna 172 whose postal code is also a US ZIP; and a Cessna 172 with status R.

  Each value is trimmed of the source's fixed-width padding, ZIP CODE is cut to its first five digits, and the owner name and street columns (NAME, STREET, STREET2, OTHER NAMES(1) to (5)) are left out; every other column keeps its header.
- `ACFTREF.txt`: the source rows for every MFR MDL CODE the MASTER extract uses, unchanged.
- `US.txt`: the source rows for every ZIP code the MASTER extract uses that US.txt carries, unchanged.

The FAA files are UTF-8 with a byte-order mark and CRLF line ends at the source; the repository stores them with LF line ends. US.txt is LF at the source.

## Commands that cut it

From the yaat root, with the script below saved as `.tmp/cut_registry_fixture.py`:

```bash
mkdir -p .tmp/registry/faa .tmp/registry/geo
curl -sSL -A "Mozilla/5.0" -o .tmp/ReleasableAircraft.zip https://registry.faa.gov/database/ReleasableAircraft.zip
curl -sSL -o .tmp/US.zip https://download.geonames.org/export/zip/US.zip
unzip -o -q .tmp/ReleasableAircraft.zip -d .tmp/registry/faa
unzip -o -q .tmp/US.zip -d .tmp/registry/geo
uv run python .tmp/cut_registry_fixture.py .tmp/registry/faa/MASTER.txt .tmp/registry/faa/ACFTREF.txt .tmp/registry/geo/US.txt tests/Yaat.Client.Tests/TestData/Registry
```

```python
import csv, io, math, sys

# usage: python cut_registry_fixture.py <MASTER.txt> <ACFTREF.txt> <US.txt> <outdir>
master_p, acftref_p, us_p, out = sys.argv[1:5]
AIRPORTS = {"KOAK": (37.721278, -122.220722, 10.0, 200), "KO26": (36.587997, -118.052047, 25.0, 80)}
CANCELLED = {"3", "5", "7", "9", "6", "18", "20", "22"}
REGISTERED = {"V", "M", "T", "R", "N", "A", "S", "1", "8", "13", "14", "15", "16", "24", "25", "26", "27", "28"}
# (ACFTREF MFR, MODEL) pairs whose typing the tests pin: one registered, US-owned row each whose ZIP has a centroid.
TARGETS = [
    ("PIPER", "J3C-65"),
    ("PIPER", "J4A"),
    ("TEXTRON AVIATION INC", "B300"),
    ("CESSNA", "R182"),
    ("CESSNA", "T182T"),
    ("CESSNA", "T206H"),
    ("BEECH", "A36TC"),
    ("GRUMMAN", "J2F6"),
    ("BEECH", "35-B33"),
    ("BEECH", "65-A90"),
    ("PIPER", "PA-31T"),
]
DROP_COLS = {"NAME", "STREET", "STREET2", "OTHER NAMES(1)", "OTHER NAMES(2)", "OTHER NAMES(3)", "OTHER NAMES(4)", "OTHER NAMES(5)"}


def nm(a, b, c, d):
    r = math.radians
    h = math.sin(r(c - a) / 2) ** 2 + math.cos(r(a)) * math.cos(r(c)) * math.sin(r(d - b) / 2) ** 2
    return 3440.065 * 2 * math.asin(math.sqrt(h))


us_lines = {}
with open(us_p, encoding="utf-8", newline="") as f:
    for line in f:
        p = line.split("\t")
        us_lines.setdefault(p[1], line)


def centroid(z):
    p = us_lines[z].split("\t")
    return float(p[9]), float(p[10])


with open(acftref_p, encoding="utf-8-sig", newline="") as f:
    acft_lines = f.read().split("\r\n")
acft_header = acft_lines[0]
acft = {l.split(",", 1)[0]: l for l in acft_lines[1:] if l}

with open(master_p, encoding="utf-8-sig", newline="") as f:
    master_lines = f.read().split("\r\n")
header = master_lines[0].split(",")
ix = {h.strip(): i for i, h in enumerate(header)}
keep = [i for i, h in enumerate(header) if h.strip() not in DROP_COLS]
rows = [l.split(",") for l in master_lines[1:] if l]


def zip5(r):
    return r[ix["ZIP CODE"]].strip()[:5]


def status(r):
    return r[ix["STATUS CODE"]].strip()


def model(r):
    return acft.get(r[ix["MFR MDL CODE"]].strip(), "").split(",")


def country(r):
    return r[ix["COUNTRY"]].strip()


def usable(r):
    return status(r) in REGISTERED and country(r) == "US" and zip5(r) in us_lines


def is_c172(r):
    m = model(r)
    return len(m) > 2 and m[1].strip() == "CESSNA" and m[2].strip().startswith("172")


picked, seen = [], set()


def take(r):
    if r[0] not in seen:
        seen.add(r[0])
        picked.append(r)


for lid, (lat, lon, radius, cap) in AIRPORTS.items():
    near = [r for r in rows if zip5(r) in us_lines and nm(lat, lon, *centroid(zip5(r))) <= radius and status(r) not in CANCELLED]
    step = max(1, len(near) // cap)
    for r in near[::step][:cap]:
        take(r)
    for r in [r for r in near if is_c172(r)][:3]:
        take(r)
    if lid == "KOAK":
        for r in [r for r in near if r[ix["TYPE AIRCRAFT"]].strip() == "6"][:4]:
            take(r)
        cancelled = [r for r in rows if status(r) in CANCELLED and zip5(r) in us_lines and nm(lat, lon, *centroid(zip5(r))) <= 25.0]
        for r in [r for r in cancelled if is_c172(r)][:3] + cancelled[:3]:
            take(r)
for r in [r for r in rows if status(r) in CANCELLED and zip5(r) in us_lines and is_c172(r)][:3]:
    take(r)
unknown = [r for r in rows if len(zip5(r)) == 5 and zip5(r) not in us_lines and is_c172(r) and status(r) in REGISTERED and country(r) == "US"]
for r in unknown[:3]:
    take(r)
for mfr, mdl in TARGETS:
    hit = next(r for r in rows if usable(r) and len(model(r)) > 2 and model(r)[1].strip() == mfr and model(r)[2].strip() == mdl)
    take(r := hit)
    print("target", mfr, mdl, "N" + hit[0].strip())
german = next(r for r in rows if country(r) == "DE" and zip5(r) in us_lines and status(r) in REGISTERED and is_c172(r))
take(german)
print("german N" + german[0].strip(), zip5(german))
kept = next(r for r in rows if status(r) == "R" and country(r) == "US" and zip5(r) in us_lines and is_c172(r))
take(kept)
print("kept-status N" + kept[0].strip(), status(kept))
for r in unknown[:3]:
    print("unknown-zip N" + r[0].strip(), zip5(r))


def trim(r):
    return ",".join((r[i].strip()[:5] if i == ix["ZIP CODE"] else r[i].strip()) for i in keep)


with open(out + "/MASTER.txt", "w", encoding="utf-8-sig", newline="") as f:
    f.write("\r\n".join([",".join(header[i].strip() for i in keep)] + [trim(r) for r in picked]) + "\r\n")
codes = sorted({r[ix["MFR MDL CODE"]].strip() for r in picked})
with open(out + "/ACFTREF.txt", "w", encoding="utf-8-sig", newline="") as f:
    f.write("\r\n".join([acft_header] + [acft[c] for c in codes if c in acft]) + "\r\n")
zips = sorted({zip5(r) for r in picked if zip5(r) in us_lines})
with open(out + "/US.txt", "w", encoding="utf-8", newline="") as f:
    f.write("".join(us_lines[z] for z in zips))
print(len(picked), "MASTER rows,", len(codes), "ACFTREF codes,", len(zips), "ZIPs")
```
