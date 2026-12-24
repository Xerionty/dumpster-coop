#!/usr/bin/env python3
"""Test the player zip on a pretend game folder: test_installer.py <release zip> <pwsh or powershell>"""
import os, shutil, subprocess, sys, tempfile, zipfile
rel, ps = sys.argv[1:3]; t = tempfile.mkdtemp(); fails = 0
def check(ok, what, info=""):
    global fails; fails += not ok; print(("PASS " if ok else "FAIL ") + what + ("" if ok else "\n" + info))
def tree(d): return sorted(os.path.relpath(os.path.join(r, f), d) for r, _, fs in os.walk(d) for f in fs)
def game(n):
    g = os.path.join(t, n); os.makedirs(os.path.join(g, "DDS_Data", "Managed"))
    for f in ("DDS.exe", "DDS_Data/Managed/Assembly-CSharp.dll"): open(os.path.join(g, f), "w").write("x")
    return g
def run(g, *a):
    p = subprocess.run([ps, "-NoProfile", "-File", os.path.join(t, "z", "installer", "install.ps1"), "-NoPause", "-SkipRunningCheck", "-GameDir", g, *a], capture_output=True, text=True)
    return p.returncode, p.stdout + p.stderr
zipfile.ZipFile(rel).extractall(os.path.join(t, "z"))
g = game("My Game [1]"); before = tree(g); mod = os.path.join("BepInEx", "plugins", "DumpsterCoop", "DumpsterCoop.dll")
c, o = run(g); check(c == 0 and mod in tree(g) and "winhttp.dll" in tree(g), "installs", o); check("yours is different" in o, "warns about another game version", o)
c, o = run(g); check(c == 0 and "already installed" in o, "updates over itself", o)
c, o = run(g, "-Uninstall"); check(c == 0 and tree(g) == before, "uninstall leaves the folder as it was", o + str(tree(g)))
run(g); other = os.path.join(g, "BepInEx", "plugins", "Other.dll"); open(other, "w").write("y"); c, o = run(g, "-Uninstall")
check(mod not in tree(g) and os.path.exists(other) and "winhttp.dll" in tree(g), "keeps the loader for other mods", o)
g = game("b"); open(os.path.join(g, "winhttp.dll"), "w").write("theirs"); c, o = run(g); check(c == 1 and open(os.path.join(g, "winhttp.dll")).read() == "theirs", "does not overwrite another loader", o)
g = game("c"); open(os.path.join(t, "outside.txt"), "w").write("z"); run(g); open(os.path.join(g, "dumpster-coop-files.txt"), "a").write("../outside.txt\n"); run(g, "-Uninstall"); check(os.path.exists(os.path.join(t, "outside.txt")), "never deletes outside the game folder")
c, o = run(os.path.join(t, "nope")); check(c == 1 and "Could not find" in o, "explains a wrong folder", o)
shutil.rmtree(t); sys.exit(fails > 0)
