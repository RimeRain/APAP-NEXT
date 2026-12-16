"""Convert a local APAP assets/map directory into a private APAP NEXT kibo/v1 directory.

Uses Python 3.10+ only. It never downloads data and never replaces existing files.
Pass --verify to compare the expected files with an existing installation.
"""

import argparse
import hashlib
import json
import math
import re
import sys
from collections import Counter
from pathlib import Path

MAPS = ("sprout_valley", "felis")
CATEGORIES = {"egg": "奇波蛋巢穴", "boss_minor": "小头目",
              "boss_elite": "精英首领", "boss_world": "世界首领"}


def read(path: Path) -> dict:
    return json.loads(path.read_text(encoding="utf-8-sig"))


def encode(obj: dict) -> bytes:
    return json.dumps(obj, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8")


def site(identifier, kind, label, category, position, species, capacity=1, altitude=None, teleportable=False):
    """Store original atlas pixels. The desktop applies the user's current metres-per-pixel calibration."""
    x = round(4096 + position[0], 3)
    y = round(4096 - position[1], 3)
    if not identifier or not label or not (0 <= x < 8192 and 0 <= y < 8192):
        raise ValueError(f"Invalid atlas point {identifier}")
    if altitude is not None and not math.isfinite(altitude):
        raise ValueError(f"Invalid elevation for {identifier}")
    return dict(id=identifier, kind=kind, label=label, category=category, x=x, y=y,
                species=species, capacity=capacity, altitude=altitude, teleportable=teleportable)


def convert(assets: Path) -> dict[str, bytes]:
    files = {}
    sources = {}
    habitats = {name: read(assets / "habitats" / (name + ".json")) for name in MAPS}
    eggs = read(assets / "official_tables" / "kibo_eggs.json")
    names = {s["name"]: s for doc in habitats.values() for s in doc["species"]}
    icons = {}

    def species(entry, details=None):
        species_id = str(entry["species_id"])
        if not re.fullmatch(r"[0-9]{6}", species_id) or not entry["name"]:
            raise ValueError(f"Invalid species {species_id}")
        key = entry.get("portrait_key")
        if key:
            if not re.fullmatch(r"tex_icon_pet_" + species_id + r"_[0-9]+", key):
                raise ValueError(f"Invalid portrait for {species_id}")
            if icons.setdefault(species_id, key) != key:
                raise ValueError(f"Ambiguous portrait for {species_id}")
        return dict(id=species_id, name=entry["name"], number=entry.get("iconography_num"),
                    time=(details or {}).get("time_label", ""),
                    probability=(details or {}).get("probability_percent"))

    for name, doc in habitats.items():
        fixed = read(assets / "fixed_sites" / (name + ".json"))
        projection = fixed["projection"]
        if doc["map_id"] != name or fixed["map_id"] != name:
            raise ValueError(f"Wrong map identity for {name}")
        if (projection["id"], projection["width"], projection["height"]) != (
                "ap-map-8k-pixel-center-v1", 8192, 8192):
            raise ValueError(f"Unsupported projection for {name}")
        map_id = name.replace("_", "-")
        sites = []
        entries = {s["species_id"]: s for s in doc["species"]}
        by_name = names | {s["name"]: s for s in doc["species"]}
        for h in doc["habitats"]:
            choices = [species(entries[s["species_id"]], s) for s in h["species"]]
            title = "、".join(dict.fromkeys(s["name"] for s in choices))
            sites.append(site(h["habitat_id"], "special", title, "奇波栖息地",
                              h["position"], choices, h["max_population"]))

        # The fixed-point file also has an overlapping spawn catalog in a different
        # revision. Its sites and population counts cannot be joined by proximity.
        for item in fixed["sites"]:
            kind = item["kind"]
            if kind not in CATEGORIES:
                continue
            label = item["name"]
            species_list = [species(by_name[label])] if label in by_name else []
            sites.append(site(item["site_id"], "egg" if kind == "egg" else "boss", label,
                              CATEGORIES[kind], item["position"], species_list,
                              altitude=item["source_world"][1], teleportable=kind in ("boss_elite", "boss_world")))

        for egg in eggs["maps"][name]["fixed_kibo_eggs"]:
            if egg["is_story"]:
                continue
            title = egg["name"]
            label = (title.split("(")[0].removeprefix("普通奇波蛋-") + " · 普通奇波蛋"
                     if title.startswith("普通奇波蛋-") else title)
            known = [species(by_name[t]) for t in by_name if title.startswith(f"普通奇波蛋-{t}(")]
            sites.append(site("fixed:" + str(egg["id"]), "egg", label, "固定普通蛋",
                              (egg["map_x"], egg["map_y"]), known, altitude=egg["world_y_alt"]))

        if len({p["id"] for p in sites}) != len(sites):
            raise ValueError(f"Duplicate site ID in {name}")
        files[map_id + ".json"] = encode(dict(mapId=map_id, version=doc["version"], sites=sites,
                                               sourceWidth=8192, sourceHeight=8192))
        sources[map_id] = dict(version=doc["version"], habitats=doc["source"], fixedSites=fixed["source"],
                               fixedEggs=eggs["source"], projection=projection)
        print(map_id, dict(Counter(s["kind"] for s in sites)))
    files["sources.json"] = encode(sources)
    for species_id, key in icons.items():
        file = assets / "portraits" / (key + ".png")
        if file.is_symlink() or file.stat().st_size > 4 * 1024 * 1024:
            raise ValueError(f"Unsupported portrait file for {species_id}")
        image = file.read_bytes()
        if not image.startswith(b"\x89PNG\r\n\x1a\n"):
            raise ValueError(f"Invalid PNG for {species_id}")
        files["portraits/" + species_id + ".png"] = image
    print(f"{len(icons)} portraits")
    return files


def main() -> int:
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--assets", type=Path, required=True, help="Source assets/map directory")
    cli.add_argument("--target", type=Path, required=True, help="Destination kibo/v1 directory")
    cli.add_argument("--verify", action="store_true", help="Read only. Compare expected file hashes.")
    args = cli.parse_args()
    try:
        files = convert(args.assets)
        if not args.verify:
            args.target.mkdir(parents=True, exist_ok=False)
            (args.target / "portraits").mkdir()
        for relative, content in files.items():
            dest = args.target / relative
            if not args.verify:
                with dest.open("xb") as stream:
                    stream.write(content)
            if hashlib.sha256(dest.read_bytes()).digest() != hashlib.sha256(content).digest():
                raise ValueError(f"Verification failed for {relative}")
        print(f"Verified {len(files)} files")
        return 0
    except (OSError, KeyError, IndexError, ValueError, TypeError) as exc:
        print(f"Import failed: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
