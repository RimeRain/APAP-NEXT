"""Convert the two local AA map snapshots. No downloads or changes to source assets."""
import base64
import hashlib
import json
import math
import os
from pathlib import Path
import sys

source = Path(sys.argv[1])
target = Path(os.environ["LOCALAPPDATA"]) / "APAP-Next/data/maps"
stage = Path("out/map-check")
stage.mkdir(parents=True, exist_ok=True)
target.mkdir(parents=True, exist_ok=True)


def read(name, digest):
    raw = (source / (name + ".json")).read_bytes()
    if hashlib.sha256(raw).hexdigest() != digest:
        raise ValueError(name + " changed")
    return json.loads(raw)


grids = read("official_tables/terrain_heightmaps", "c7f6be0496f005946780a2cf0fee865ed3ad8328a363925730379cc332d011d2")
scales = read("official_tables/map_scale_and_tp", "e1bedcda977968e93584c95187f95231579e74d826c9345a1d4d611dedf45310")
for key, digest, count in [
    ("felis", "38560d9f658f8a5b7815d765c99cd30df42d45cbc7b112c6d32f308e2c330952", 1348),
    ("sprout_valley", "c9d3dc90231d37e7d09dd22ac3fe85bc49c162f300d812ebfc90eec7d419e9c8", 769)
]:
    grid = grids["maps"][key]
    if len(base64.b64decode(grid["d"], validate=True)) != grid["w"] * grid["h"]:
        raise ValueError("bad grid")
    scale = scales["maps"][key]
    units = scale["px_per_meter_x"]
    ox, oy = scale["map_offset_world"]
    sites = []
    catalog = read("fixed_sites/" + key, digest)
    if catalog["map_id"] != key or catalog["projection"]["id"] != "ap-map-8k-pixel-center-v1":
        raise ValueError("wrong projection")
    for site in catalog["sites"]:
        kind = site["kind"]
        if kind not in ("habitat", "egg") and not kind.startswith("boss_"):
            continue
        x, y = site["position"]
        u, v = site["source_pixel"]
        if max(abs(x + 4096 - u), abs(4096 - y - v)) > .11 or max(abs(x), abs(y)) > 4096:
            raise ValueError(site["site_id"])
        z = site["source_world"][1]
        if not math.isfinite(z):
            raise ValueError("invalid height")
        sites.append(dict(Id=site["site_id"], Kind=kind, X=x, Y=y, Z=z))
    if len(sites) != count or len({s["Id"] for s in sites}) != count:
        raise ValueError("site count")
    payload = dict(MapId=key, Units=units, Ox=ox, Oy=oy, X0=grid["x0"], Y0=grid["z0"], Cell=grid["cell"],
                   Width=grid["w"], Height=grid["h"], Base=grid["min"], Step=grid["step"], Data=grid["d"], Sites=sites)
    temp = stage / ("patrol-v1-" + key + ".json")
    temp.write_bytes(json.dumps(payload, separators=(",", ":"), allow_nan=False).encode())
    out = target / temp.name
    if out.exists() and out.read_bytes() != temp.read_bytes():
        raise ValueError("existing local file differs")
    if not out.exists():
        out.write_bytes(temp.read_bytes())
    print(key, count, hashlib.sha256(out.read_bytes()).hexdigest())
