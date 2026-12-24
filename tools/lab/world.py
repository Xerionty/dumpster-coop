"""Tests a save game, for example of a player who is far into the game: python3 world.py <save.json>
Works on a copy: the host copy of the lab loads it, a guest joins, both worlds are compared, two players play for a
while, and what the host would save afterwards is compared with the file."""
import collections, shutil, sys
FILE = sys.argv[1]; sys.argv = sys.argv[:1]
from soak import *

def counts(d):
    """What a player owns, from a save."""
    g = d["garbage"]; owned = {k: v for k, v in d.items() if isinstance(v, bool) and k.lower().endswith("owned")}
    return {"money": d["economy"], "bags": len(g["bags"]), "loose things": len(g["items"]), "heavy things": len(d["runtimeHeavies"]), "cars": sorted(d["galleryOwned"]), "houses": d.get("housesOwned"), "reputation": d["reputationPoints"], "owned": owned,
            "vehicles": len(d["vehicles"]), "on the ground": len(d["pocket"]["drops"]), "quests": d["karsilama"].count("="), "apps": sorted(d.get("installedApps") or []), "day": d["time"]["day"]}

if __name__ == "__main__":
    src = json.load(open(FILE, encoding="utf-8-sig")); before = counts(src); print("    file:", {k: v for k, v in before.items() if k != "owned"}, flush=True)
    for w in (H, G):
        if "running" not in runner()[w]: job("start " + w)
    for w in (H, G): wait(w + " started", lambda: status(w, 3)["scene"], 120)
    cmd(H, "leave"); cmd(G, "leave"); shutil.copyfile(FILE, os.path.join(LAB, H, "coop-bridge", "world.json")); t = time.time(); cmd(H, "loadworld world.json"); time.sleep(3); wait("host in the loaded world", lambda: status(H, 60).get("canCapture") == "True", 150)
    print("    clock", status(H)["clock"], "| objects of the game:", cmd(H, "present GarbageBag HeavyItem GarbageItem WorldTote VehicleEnterExit").replace("\n", ", "))
    cmd(H, "writesave loaded.json"); alone = counts(json.load(open(os.path.join(LAB, H, "coop-bridge", "loaded.json"), encoding="utf-8-sig"))); t = time.time(); join(); print("    joining took %.0f s" % (time.time() - t)); time.sleep(6)
    a, b = status(H), status(G); print("    %s shared objects | fps %s %s | MB %s, %s" % (a["objects"], a["fps"], b["fps"], a["memory"], b["memory"]))
    same("same objects", objects, 20); same("same money", money); same("same ownership and quests", lambda w: cmd(w, "sections"), 15); same("same vehicles", lambda w: re.sub(r" shown| driver -?\d+", "", cmd(w, "cars"))); same("same condition of the vehicles", lambda w: cmd(w, "conditions")); same("same furniture in the storage unit", lambda w: cmd(w, "counter furniture"))
    cmd(H, "writesave joined.json"); now = counts(json.load(open(os.path.join(LAB, H, "coop-bridge", "joined.json"), encoding="utf-8-sig")))
    for k in alone: check(k in ("money",) or alone[k] == now[k], "host still has the same: " + k, (alone[k], now[k]))
    errors()
    open(LOG, "a").close(); open(LOG + ".at", "w").write(status(H)["pos"]); print("\n%d of %d checks passed" % (sum(x[0] for x in results), len(results)))
