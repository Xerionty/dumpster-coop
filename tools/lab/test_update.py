#!/usr/bin/env python3
"""The updater in a real copy of the game: test_update.py <zip with a newer version> <repo folder as Windows writes it>
Uses files instead of GitHub. Needs run-lab.bat. Run prepare.py again afterwards: the guest copy ends with the newer version."""
import hashlib, json, os, re, shutil, sys, time
from lab import LAB, cmd, job, wait
G, release, win = "guest", sys.argv[1], sys.argv[2].replace("\\", "/")
root = os.path.join(LAB, G); plugin = os.path.join(root, "BepInEx", "plugins", "DumpsterCoop"); ask = os.path.join(root, "coop-lab.update")
version = re.search(r"DumpsterCoop-(.+)\.zip", release).group(1)
log = lambda: open(os.path.join(root, "BepInEx", "LogOutput.log"), encoding="utf-8", errors="ignore").read()
sha = lambda p: hashlib.sha256(open(p, "rb").read()).hexdigest()

def start(tag, digest):
    job("stop " + G); time.sleep(5)
    if tag is None:
        if os.path.exists(ask): os.remove(ask)
    else:
        shutil.copyfile(release, os.path.join(root, "coop-update.zip"))
        url = "file:///%s/lab/%s/" % (win, G)
        json.dump({"tag_name": "v" + tag, "body": "x \"y\"", "assets": [{"name": "other.txt"}, {"name": "DumpsterCoop-%s.zip" % tag, "digest": "sha256:" + digest, "size": os.path.getsize(release), "browser_download_url": url + "coop-update.zip"}]}, open(os.path.join(root, "coop-update.json"), "w"))
        open(ask, "w").write(url + "coop-update.json")
    old = os.path.join(root, "BepInEx", "LogOutput.log")
    if os.path.exists(old): os.remove(old)
    job("start " + G); wait("game answers", lambda: cmd(G, "status", 5), 90)

try:
    dll = os.path.join(plugin, "DumpsterCoop.dll"); before = sha(dll)
    start(None, ""); time.sleep(3); assert cmd(G, "update").strip() == "off"; print("PASS test copies do not go online")
    start("0.0.1", "0" * 64); wait("answer", lambda: "no newer version" in log(), 30); assert cmd(G, "update").split()[0] == "None"; print("PASS an older version is not offered")
    start(version, "0" * 64); wait("offered", lambda: cmd(G, "update").startswith("Found"), 30)
    cmd(G, "update go"); wait("refused", lambda: "damaged" in cmd(G, "update"), 30); assert sha(dll) == before; print("PASS a damaged download changes nothing")
    start("9.9.9", sha(release)); wait("offered", lambda: cmd(G, "update").startswith("Found"), 30)
    cmd(G, "update go"); wait("refused", lambda: "not version" in cmd(G, "update"), 30); assert sha(dll) == before and sorted(os.listdir(plugin)) == ["DumpsterCoop.dll"]; print("PASS a wrong version changes nothing")
    start(version, sha(release)); wait("offered", lambda: cmd(G, "update").startswith("Found"), 30)
    time.sleep(4); cmd(G, "shot update"); cmd(G, "update go"); wait("installed", lambda: cmd(G, "update").startswith("Done"), 30); assert sha(dll) != before
    start(None, ""); assert "Dumpster Co-op %s," % version in log(); assert sorted(os.listdir(plugin)) == ["DumpsterCoop.dll"]; print("PASS the new version runs after a restart, and the old one is gone")
finally: job("stop " + G)
