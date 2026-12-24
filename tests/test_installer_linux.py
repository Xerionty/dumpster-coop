#!/usr/bin/env python3
"""Test the Linux archive on a pretend Steam folder: test_installer_linux.py <DumpsterCoop-x-linux.tar.gz>"""
import os, shutil, subprocess, sys, tarfile, tempfile
rel = sys.argv[1]; t = os.path.realpath(tempfile.mkdtemp()); fails = 0
APP = "3875750"; MOD = "BepInEx/plugins/DumpsterCoop/DumpsterCoop.dll"; ADD = 'WINEDLLOVERRIDES="winhttp=n,b"'
def check(ok, what, info=""):
    global fails; fails += not ok; print(("PASS " if ok else "FAIL ") + what + ("" if ok else "\n" + str(info)))
def put(p, s): os.makedirs(os.path.dirname(p), exist_ok=True); open(p, "w", newline="").write(s)
def get(p): return open(p, newline="").read()
def tree(d): return sorted(os.path.relpath(os.path.join(r, f), d) for r, ds, fs in os.walk(d) for f in fs + [x for x in ds if not os.listdir(os.path.join(r, x))])
def q(s): return s.replace("\\", "\\\\").replace('"', '\\"')
def config(options, app=True):
    a = '\t\t\t\t\t"%s"\n\t\t\t\t\t{\n\t\t\t\t\t\t"LastPlayed"\t\t"1"\n%s\t\t\t\t\t}\n' % (APP, "" if options is None else '\t\t\t\t\t\t"LaunchOptions"\t\t"%s"\n' % q(options)) if app else ""
    return '"UserLocalConfigStore"\n{\n\t"friends"\n\t{\n\t\t"name"\t\t"a \\"b\\" { é"\n\t}\n\t"Software"\n\t{\n\t\t"Valve"\n\t\t{\n\t\t\t"Steam"\n\t\t\t{\n\t\t\t\t"apps"\n\t\t\t\t{\n\t\t\t\t\t"10"\n\t\t\t\t\t{\n\t\t\t\t\t\t"LaunchOptions"\t\t"-keep"\n\t\t\t\t\t}\n' + a + '\t\t\t\t}\n\t\t\t}\n\t\t}\n\t}\n}\n'
def steam(n, options=None, app=True):
    """A Steam folder whose game is in a second library with a space in its name."""
    s, lib = os.path.join(t, n), os.path.join(t, n + " lib [1]"); g = os.path.join(lib, "steamapps/common/Dumpster Game")
    put(s + "/steamapps/libraryfolders.vdf", '"libraryfolders"\n{\n\t"0"\n\t{\n\t\t"path"\t\t"%s"\n\t}\n\t"1"\n\t{\n\t\t"path"\t\t"%s"\n\t}\n}\n' % (s, lib))
    put(lib + "/steamapps/appmanifest_%s.acf" % APP, '"AppState"\n{\n\t"installdir"\t\t"Dumpster Game"\n}\n')
    for f in ("DDS.exe", "DDS_Data/Managed/Assembly-CSharp.dll"): put(g + "/" + f, "x")
    c = s + "/userdata/123/config/localconfig.vdf"; put(c, config(options, app)); return s, g, c
def run(s, *a, script="install.sh", running="0"):
    p = subprocess.run([os.path.join(t, "z", script), "--yes", *a], capture_output=True, text=True, stdin=subprocess.DEVNULL, env={**os.environ, "COOP_STEAM_ROOT": s, "COOP_FAKE_STEAM_RUNNING": running})
    return p.returncode, p.stdout + p.stderr
with tarfile.open(rel) as z: z.extractall(os.path.join(t, "z"))
top = os.listdir(os.path.join(t, "z"))
if len(top) == 1: os.rename(os.path.join(t, "z", top[0]), os.path.join(t, "y")); os.rmdir(os.path.join(t, "z")); os.rename(os.path.join(t, "y"), os.path.join(t, "z"))

s, g, c = steam("a"); before, cfg = tree(g), get(c)
r, o = run(s); check(r == 0 and MOD in tree(g) and "winhttp.dll" in tree(g), "finds the game in a second library and installs", o)
check("yours is different" in o, "warns about another game version", o)
check(get(c) == config(ADD + " %command%").replace('\t\t\t\t\t\t"LastPlayed"\t\t"1"\n\t\t\t\t\t\t"LaunchOptions"\t\t"%s"\n' % q(ADD + " %command%"), '\t\t\t\t\t\t"LaunchOptions"\t\t"%s"\n\t\t\t\t\t\t"LastPlayed"\t\t"1"\n' % q(ADD + " %command%")), "changes only the launch options of this game", get(c))
check(get(c + ".dumpster-coop.bak") == cfg, "keeps a copy of Steam's file")
r, o = run(s); check(r == 0 and "already installed" in o and "already right" in o, "updates over itself", o)
r, o = run(s, script="uninstall.sh"); check(r == 0 and tree(g) == before, "uninstall leaves the folder as it was", o + str(tree(g)))
check('winhttp' not in get(c) and '"-keep"' in get(c), "uninstall puts the launch options back", get(c))
for n, old, new in (("b", "gamemoderun %command% -x", ADD + " gamemoderun %command% -x"), ("c", "-novid", ADD + " %command% -novid"),
                    ("d", 'WINEDLLOVERRIDES="dxgi=n" PROTON_LOG=1 %command%', 'WINEDLLOVERRIDES="winhttp=n,b;dxgi=n" PROTON_LOG=1 %command%'),
                    ("e", "WINEDLLOVERRIDES=winhttp=n,b %command%", "WINEDLLOVERRIDES=winhttp=n,b %command%")):
    s, g, c = steam(n, old); run(s); now = get(c); check(now == config(new), "keeps existing launch options: " + old, now)
    run(s, "--uninstall"); check(get(c) == config(old), "and puts them back", get(c))
s, g, c = steam("f", app=False); r, o = run(s); check(r == 0 and q(ADD) in get(c) and '"-keep"' in get(c), "adds the game when Steam's file does not know it", get(c))
s, g, c = steam("h"); cfg = get(c); r, o = run(s, running="1"); check(r == 0 and get(c) == cfg and "ONE STEP LEFT" in o and ADD in o, "leaves Steam's file alone while Steam runs, and says what to do", o)
s, g, c = steam("i"); put(c, '"UserLocalConfigStore" { "Software"'); r, o = run(s); check(r == 0 and get(c) == '"UserLocalConfigStore" { "Software"' and "ONE STEP LEFT" in o, "leaves a damaged Steam file alone", o)
s, g, c = steam("j"); run(s); put(g + "/BepInEx/plugins/Other.dll", "y"); r, o = run(s, "--uninstall")
check(MOD not in tree(g) and os.path.exists(g + "/BepInEx/plugins/Other.dll") and "winhttp.dll" in tree(g) and "winhttp" in get(c), "keeps the loader and launch option for other mods", o)
s, g, c = steam("k"); put(g + "/winhttp.dll", "theirs"); before = tree(g); r, o = run(s); check(r == 1 and get(g + "/winhttp.dll") == "theirs" and tree(g) == before, "does not overwrite another loader", o)
s, g, c = steam("l"); run(s); put(os.path.join(t, "outside.txt"), "z"); open(g + "/dumpster-coop-files.txt", "a").write("../../../../outside.txt\n" + os.path.join(t, "outside.txt") + "\n"); run(s, "--uninstall"); check(os.path.exists(os.path.join(t, "outside.txt")), "never deletes outside the game folder")
s, g, c = steam("m"); run(s); put(c, config("mine %command%")); r, o = run(s, "--uninstall"); check(get(c) == config("mine %command%"), "leaves launch options the player changed later", get(c))
r, o = run(s, "--game-dir", os.path.join(t, "nope")); check(r == 1 and "Could not find" in o, "explains a wrong folder", o)
open(os.path.join(t, "z/installer/BepInEx_win_x64_5.4.23.6.zip"), "a").write("!"); s, g, c = steam("n"); before = tree(g); r, o = run(s); check(r == 1 and "damaged" in o and tree(g) == before, "refuses a damaged mod loader", o)
shutil.rmtree(t); print("%s failed" % fails); sys.exit(fails > 0)
