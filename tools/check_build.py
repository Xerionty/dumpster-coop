#!/usr/bin/env python3
"""Is this build of the mod the version that the source says? Prints the version: check_build.py <DumpsterCoop.dll>"""
import os, re, sys
root = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
read = lambda p: open(os.path.join(root, p), encoding="utf-8").read()
version = re.search(r'Version = "([^"]+)"', read("src/DumpsterCoop/Plugin.cs")).group(1)
game = re.search(r'KnownGame = "([0-9a-f]{64})"', read("src/DumpsterCoop/Plugin.cs")).group(1)
dll = open(sys.argv[1], "rb").read()
if "<Version>%s</Version>" % version not in read("src/DumpsterCoop/DumpsterCoop.csproj"): sys.exit("Plugin.cs and DumpsterCoop.csproj name different versions")
for what in (version, game):
    if what.encode("utf-16-le") not in dll: sys.exit("this build is of another version: %s is not in it" % what)
for p in ("installer/install.ps1", "installer/install.py"):
    if game not in read(p): sys.exit("%s knows another version of the game" % p)
if "version %s" % version not in read("mod/RELEASE-NOTES.md"): sys.exit("mod/RELEASE-NOTES.md is not about version " + version)
print(version)
