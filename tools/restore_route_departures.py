"""Restore missing departure steps in matched APAP imports. Dry run unless --apply."""
import argparse
import json
import math
import os
from pathlib import Path
import shutil
import tempfile
from datetime import datetime


def load(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def departure(route, table, catalog, steps):
    first, *rest = route["waypoints"]
    positions = [s for s in steps if s["type"] in ("GroundMove", "FlyWaypoint")]
    if len(rest) != len(positions) or any(math.dist((p["x"], p["y"]), (q["x"], q["y"])) > .01
                                          for p, q in zip(rest, positions)):
        raise ValueError("waypoints differ")
    if first.get("must_reach") or not rest:
        raise ValueError("unsupported required first point")
    ref = first.get("departure_ref") or first
    xy = ref["x"], ref["y"]
    points = catalog["teleports"] + catalog["bosses"]
    distance = lambda p: math.dist(xy, (p["x"], p["y"]))
    target = min(points, key=distance)
    # Only repair known catalog starts. One legacy route uses a nearby non-catalog waypoint.
    offset = distance(target)
    if offset > .2 and not (route["id"] == "101005" and xy == (-2364.5, 1494.5)
                            and target["name"] == "丰饶谷地·简易节点" and offset < 81):
        raise ValueError("unverified departure")
    entries = table["teleports"] + table["boss_teleports"]
    matches = [p for p in entries if not p.get("cross_map") and
               math.dist((target["x"], target["y"]), (p["icon_map_x"], p["icon_map_y"])) < .2]
    if len(matches) != 1:
        raise ValueError("ambiguous teleport")
    tp = matches[0]
    prefix = [dict(type="Teleport", tpId=str(tp["mark_id"]) + " " + tp["name"],
                   clickPos=dict(x=tp["icon_map_x"], y=tp["icon_map_y"]),
                   landingPos=dict(x=tp["landing_map_x"], y=tp["landing_map_y"]))]
    if steps[0]["type"] == "FlyWaypoint":
        prefix.append(dict(type="Takeoff"))
        seconds = first.get("altitude_seconds", 0)
        if seconds:
            prefix.append(dict(type="VerticalHold", direction="Up" if seconds > 0 else "Down",
                               durationMs=round(abs(seconds) * 1000)))
    elif steps[0]["type"] != "Takeoff":
        raise ValueError("unexpected departure actions")
    if offset > 2:
        prefix.append(dict(type="FlyWaypoint", x=first["x"], y=first["y"], arrivalRadius=25, cruiseMode="cruise"))
    return prefix


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("library", type=Path, help="old patrol_routes.json")
    parser.add_argument("maps", type=Path, help="old assets/map directory")
    parser.add_argument("--data", type=Path, default=Path(os.environ["LOCALAPPDATA"]) / "APAP-Next/data")
    parser.add_argument("--apply", action="store_true")
    args = parser.parse_args()
    library = load(args.library)["maps"]
    official = load(args.maps / "official_tables/map_scale_and_tp.json")["maps"]
    updates = []
    for m in ("felis", "sprout_valley"):
        catalog = load(args.maps / (m + ".json"))
        for path in sorted((args.data / "routes/imported").glob(m + "_*.json")):
            doc = load(path)
            if doc["mapId"] != m or doc["steps"][0]["type"] == "Teleport":
                continue
            pairs = [r for k, r in library[m]["routes"].items() if path.name == f"{m}_{k}_{r['name']}.json"]
            if len(pairs) != 1:
                print("unmatched", path.name)
                continue
            prefix = departure(pairs[0], official[m], catalog, doc["steps"])
            doc["steps"] = prefix + doc["steps"]
            updates.append((path, json.dumps(doc, ensure_ascii=False, indent=2, allow_nan=False) + "\n"))
        print(m, sum(p.name.startswith(m + "_") for p, _ in updates))
    if not args.apply or not updates:
        return
    backup = args.data / "backups" / datetime.now().strftime("before-tp-%Y%m%d-%H%M%S")
    backup.mkdir(parents=True, exist_ok=False)
    for path, _ in updates:
        shutil.copy2(path, backup / path.name)
    print("backup", backup)
    for path, content in updates:
        if path.read_bytes() != (backup / path.name).read_bytes():
            raise ValueError("file changed during migration")
        with tempfile.NamedTemporaryFile("w", encoding="utf-8", dir=path.parent, delete=False) as tmp:
            tmp.write(content)
        os.replace(tmp.name, path)


if __name__ == "__main__":
    main()
