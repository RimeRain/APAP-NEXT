"""Validate local APAP fixed-site snapshots and extract egg coordinates, never bundle them."""
import hashlib
import json
import os
import sys
from pathlib import Path

expected = {
    "felis": ("38560d9f658f8a5b7815d765c99cd30df42d45cbc7b112c6d32f308e2c330952", 47),
    "sprout_valley": ("c9d3dc90231d37e7d09dd22ac3fe85bc49c162f300d812ebfc90eec7d419e9c8", 51),
}
dest = Path(os.environ["LOCALAPPDATA"]) / "APAP-Next/data/maps"
for key, (digest, count) in expected.items():
    raw = (Path(sys.argv[1]) / (key + ".json")).read_bytes()
    if hashlib.sha256(raw).hexdigest() != digest:
        raise ValueError("unknown catalogue version")
    data = json.loads(raw)
    if (data["map_id"], data["schema"], data["projection"]["id"]) != (key, 1, "ap-map-8k-pixel-center-v1"):
        raise ValueError("invalid map")
    sites = []
    for site in data["sites"]:
        if site["kind"] != "egg":
            continue
        x, y = site["position"]
        u, v = site["source_pixel"]
        if max(abs(x + 4096 - u), abs(4096 - y - v)) > .11 or max(abs(x), abs(y)) > 4096:
            raise ValueError(site["site_id"])
        sites.append(dict(Id=site["site_id"], X=x, Y=y))
    if len({s["Id"] for s in sites}) != count or len(sites) != count:
        raise ValueError("bad site count")
    payload = json.dumps(sites, separators=(",", ":")).encode()
    path = dest / ("egg-sites-v1-" + key + ".json")
    if path.exists() and path.read_bytes() != payload:
        raise ValueError("existing file differs")
    path.write_bytes(payload)
    print(key, count, hashlib.sha256(payload).hexdigest())
