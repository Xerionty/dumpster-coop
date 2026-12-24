#!/usr/bin/env python3
"""Prepare lab/host, guest, guest2 and guest3: mod loader, plugin, separate save location, test flag.

usage: prepare.py <lab folder> <BepInEx zip> <DumpsterCoop.dll>
Safe to run again. Only writes inside the lab folder.
"""
import hashlib, os, shutil, sys, zipfile

LOADER = "6c57a714a892efb4e9e1fef63d608a3391f30ec984031c465404e4ee381a0755"  # BepInEx_win_x64_5.4.23.6.zip
REAL = b"Big Play Pera"
COMPANY = {"host": b"DDSCoopLab__A", "guest": b"DDSCoopLab__B", "guest2": b"DDSCoopLab__C", "guest3": b"DDSCoopLab__D"}
CFG = "[Chainloader]\nHideManagerGameObject = true\n\n[Logging.Disk]\nEnabled = true\nLogLevels = Fatal, Error, Warning, Message, Info\n"

def put(path, data):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    if os.path.exists(path):
        with open(path, "rb") as f:
            if f.read() == data: return
        os.remove(path)  # Never write through a hard link.
    with open(path, "wb") as f: f.write(data)

def main(lab, loader, plugin):
    raw = open(loader, "rb").read()
    if hashlib.sha256(raw).hexdigest() != LOADER: sys.exit("BepInEx zip has the wrong SHA-256")
    managers = open(os.path.join(lab, "host", "DDS_Data", "globalgamemanagers"), "rb").read()
    for who, company in COMPANY.items():
        root = os.path.join(lab, who)
        data = managers.replace(COMPANY["host"], REAL)
        at = data.find(REAL)
        if at < 0 or at > 4096 or data.count(REAL) != 1 or int.from_bytes(data[at-4:at], "little") != len(REAL):
            sys.exit("company name not found where expected")
        put(os.path.join(root, "DDS_Data", "globalgamemanagers"), data.replace(REAL, company))
        for name in ("boot.config", "app.info"):
            put(os.path.join(root, "DDS_Data", name), open(os.path.join(lab, "host", "DDS_Data", name), "rb").read())
        with zipfile.ZipFile(loader) as z:
            for i in z.infolist():
                if i.is_dir(): continue
                to = os.path.normpath(os.path.join(root, i.filename))
                if not to.startswith(os.path.normpath(root) + os.sep): sys.exit("bad path in zip")
                put(to, z.read(i))
        put(os.path.join(root, "BepInEx", "config", "BepInEx.cfg"), CFG.encode())
        put(os.path.join(root, "BepInEx", "plugins", "DumpsterCoop", "DumpsterCoop.dll"), open(plugin, "rb").read())
        put(os.path.join(root, "steam_appid.txt"), b"480")
        put(os.path.join(root, "coop-lab.flag"), b"test copy\n")
        print(who, "ready, saves under", company.decode())

if __name__ == "__main__":
    if len(sys.argv) != 4: sys.exit(__doc__)
    main(*sys.argv[1:])
