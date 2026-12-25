#!/usr/bin/env python3
"""Make the zip for players on Windows and the archive for Linux and Steam Deck: build_release.py <DumpsterCoop.dll> <BepInEx zip> <output folder>"""
import hashlib, io, os, re, sys, tarfile, zipfile
LOADER = "6c57a714a892efb4e9e1fef63d608a3391f30ec984031c465404e4ee381a0755"
root = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
dll, loader, out = sys.argv[1:4]
version = re.search(r'Version = "([^"]+)"', open(os.path.join(root, "src/DumpsterCoop/Plugin.cs"), encoding="utf-8").read()).group(1)
if hashlib.sha256(open(loader, "rb").read()).hexdigest() != LOADER: sys.exit("wrong BepInEx zip")
os.makedirs(out, exist_ok=True)
name = os.path.join(out, "DumpsterCoop-%s.zip" % version)
crlf = lambda p: open(os.path.join(root, p), encoding="utf-8").read().replace("\r\n", "\n").replace("\n", "\r\n")
with zipfile.ZipFile(name, "w", zipfile.ZIP_DEFLATED) as z:
    for p in ("install.bat", "uninstall.bat", "installer/install.ps1"): z.writestr(p, crlf(p))
    z.writestr("HOW-TO-PLAY.txt", crlf("installer/HOW-TO-PLAY.txt"))
    z.writestr("LICENSE.txt", crlf("LICENSE"))
    z.writestr("THIRD-PARTY.txt", crlf("installer/THIRD-PARTY.txt"))
    z.write(dll, "DumpsterCoop.dll")
    z.write(loader, "installer/BepInEx_win_x64_5.4.23.6.zip")
print(name, hashlib.sha256(open(name, "rb").read()).hexdigest())

# Linux: a tar.gz, because a zip loses the mark that says a script can be run.
tar = os.path.join(out, "DumpsterCoop-%s-linux.tar.gz" % version); top = "DumpsterCoop-%s/" % version
text = lambda p: open(os.path.join(root, p), encoding="utf-8").read().replace("\r\n", "\n").encode()
with tarfile.open(tar, "w:gz") as t:
    def add(as_name, data, mode=0o644):
        i = tarfile.TarInfo(top + as_name); i.size = len(data); i.mode = mode; t.addfile(i, io.BytesIO(data))
    for p in ("install.sh", "uninstall.sh"): add(p, text(p), 0o755)
    add("installer/install.py", text("installer/install.py"))
    add("HOW-TO-PLAY.txt", text("installer/HOW-TO-PLAY-LINUX.txt")); add("LICENSE.txt", text("LICENSE")); add("THIRD-PARTY.txt", text("installer/THIRD-PARTY.txt"))
    add("DumpsterCoop.dll", open(dll, "rb").read()); add("installer/BepInEx_win_x64_5.4.23.6.zip", open(loader, "rb").read())
print(tar, hashlib.sha256(open(tar, "rb").read()).hexdigest())
