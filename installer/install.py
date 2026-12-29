#!/usr/bin/env python3
"""Dumpster Co-op installer for Linux and Steam Deck. The game runs through Proton there.

  ./install.sh                  install or update
  ./uninstall.sh                remove the mod
  ./install.sh --game-dir DIR   use this game folder instead of looking for it
  ./install.sh --yes            ask nothing

Changes no game file. It adds the mod loader (BepInEx) and the mod, and writes down every file it added,
so that uninstalling removes those and nothing else. Outside the game folder it changes one value: the
launch options of this game in Steam's localconfig.vdf, after making a copy of that file.
"""
import argparse, hashlib, json, os, re, shutil, subprocess, sys, zipfile

APP = "3875750"
EXE = "DDS.exe"
KNOWN_GAME = "805870ebf33fdbffe82dfdefbdde484cf3d7d4faaa4fe77ca8dddb4ef2a57232"  # Assembly-CSharp.dll of 1.3.2
LOADER_SHA = "6c57a714a892efb4e9e1fef63d608a3391f30ec984031c465404e4ee381a0755"  # BepInEx_win_x64_5.4.23.6.zip
HERE = os.path.dirname(os.path.abspath(__file__))
LOADER = os.path.join(HERE, "BepInEx_win_x64_5.4.23.6.zip")
PLUGIN = os.path.join(os.path.dirname(HERE), "DumpsterCoop.dll")
LIST = "dumpster-coop-files.txt"      # same name and meaning as the Windows installer
LAUNCH = "dumpster-coop-launch.json"  # launch options before and after, to put them back
OVERRIDE = "winhttp=n,b"
WANTED = 'WINEDLLOVERRIDES="%s" %%command%%' % OVERRIDE

color = sys.stdout.isatty()
def say(m, c=""): print("  " + (("\033[%sm%s\033[0m" % (c, m)) if color and c else m))
def good(m): say(m, "32")
def warn(m): say(m, "33")
def fail(m): say(m, "31"); sys.exit(1)
def sha(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for b in iter(lambda: f.read(1 << 20), b""): h.update(b)
    return h.hexdigest()

# ---- Steam's text files

def tokens(t):
    """(kind, text, start, end) of a VDF file: 's' for a string, '{' and '}'."""
    for m in re.finditer(r'"((?:\\.|[^"\\])*)"|([{}])|//[^\n]*', t):
        if m.group(2): yield m.group(2), m.group(2), m.start(), m.end()
        elif m.group(1) is not None: yield "s", m.group(1), m.start(), m.end()

def parse(t):
    """Nested blocks: {"items": [(name, value or block, start, end of value)], "open": pos, "close": pos}"""
    root = {"items": [], "open": -1, "close": len(t)}; stack = [root]; key = None
    for kind, text, a, b in tokens(t):
        if kind == "s":
            if key is None: key = (text, a)
            else: stack[-1]["items"].append((key[0], text, a, b)); key = None
        elif kind == "{":
            if key is None: raise ValueError("unexpected {")
            block = {"items": [], "open": b, "close": None}
            stack[-1]["items"].append((key[0], block, key[1], b)); stack.append(block); key = None
        else:
            if key is not None or len(stack) == 1: raise ValueError("unexpected }")
            stack.pop()["close"] = a
    if len(stack) != 1 or key is not None: raise ValueError("file ends too early")
    return root

def child(block, name, want):
    for n, v, a, b in block["items"]:
        if n.lower() == name.lower() and isinstance(v, want): return v, a, b
    return None, None, None

def unescape(s): return re.sub(r"\\(.)", lambda m: {"n": "\n", "t": "\t"}.get(m.group(1), m.group(1)), s)
def escape(s): return s.replace("\\", "\\\\").replace('"', '\\"').replace("\n", "\\n").replace("\t", "\\t")

def read(p):
    with open(p, encoding="utf-8", errors="surrogateescape", newline="") as f: return f.read()

def apps_block(t):
    b = parse(t)
    for name in ("UserLocalConfigStore", "Software", "Valve", "Steam", "apps"):
        b, _, _ = child(b, name, dict)
        if b is None: raise ValueError("no list of games in it")
    return b

def get_options(t):
    app, _, _ = child(apps_block(t), APP, dict)
    if app is None: return ""
    v, _, _ = child(app, "LaunchOptions", str)
    return unescape(v or "")

def set_options(t, value):
    """The same text with only this game's launch options changed."""
    apps = apps_block(t); nl = "\r\n" if "\r\n" in t else "\n"; tab = "\t" * 5
    app, _, _ = child(apps, APP, dict); new = '"%s"' % escape(value)
    if app is None:
        at = apps["open"]
        out = t[:at] + nl + tab + '"%s"' % APP + nl + tab + "{" + nl + tab + '\t"LaunchOptions"\t\t' + new + nl + tab + "}" + t[at:]
    else:
        v, a, b = child(app, "LaunchOptions", str)
        if v is None: out = t[:app["open"]] + nl + tab + '\t"LaunchOptions"\t\t' + new + t[app["open"]:]
        else: out = t[:a] + new + t[b:]
    if get_options(out) != value: raise ValueError("could not change the launch options safely")
    return out

def with_override(old):
    """Launch options that also load winhttp.dll from the game folder. Keeps everything that was there."""
    m = re.search(r'WINEDLLOVERRIDES=("([^"]*)"|\'([^\']*)\'|(\S*))', old)
    if m:
        value = next(g for g in m.groups()[1:] if g is not None)
        if re.search(r"(^|[;,])\s*winhttp(\.dll)?\s*(,[^=;]*)?=\s*n", value, re.I): return old
        parts = [p for p in value.split(";") if p and not re.match(r"\s*winhttp(\.dll)?\s*=", p, re.I)]
        return old[:m.start()] + 'WINEDLLOVERRIDES="%s"' % ";".join([OVERRIDE] + parts) + old[m.end():]
    if "%command%" in old: return 'WINEDLLOVERRIDES="%s" %s' % (OVERRIDE, old)
    return (WANTED + " " + old).strip()

# ---- Finding things

def steam_roots():
    if os.environ.get("COOP_STEAM_ROOT"): return [os.environ["COOP_STEAM_ROOT"]]  # for the tests
    home = os.path.expanduser("~"); found = []
    for p in (".local/share/Steam", ".steam/steam", ".steam/root", ".steam/debian-installation",
              ".var/app/com.valvesoftware.Steam/.local/share/Steam", ".var/app/com.valvesoftware.Steam/data/Steam",
              "snap/steam/common/.local/share/Steam"):
        p = os.path.realpath(os.path.join(home, p))
        if os.path.isdir(os.path.join(p, "steamapps")) and p not in found: found.append(p)
    return found

def find_game(roots):
    libs = []
    for r in roots:
        libs.append(r)
        for vdf in ("steamapps/libraryfolders.vdf", "config/libraryfolders.vdf"):
            vdf = os.path.join(r, vdf)
            if os.path.isfile(vdf): libs += [unescape(p) for p in re.findall(r'"path"\s+"((?:\\.|[^"\\])*)"', read(vdf))]
    for lib in dict.fromkeys(libs):
        acf = os.path.join(lib, "steamapps", "appmanifest_%s.acf" % APP)
        if not os.path.isfile(acf): continue
        m = re.search(r'"installdir"\s+"((?:\\.|[^"\\])*)"', read(acf))
        if m:
            d = os.path.join(lib, "steamapps", "common", unescape(m.group(1)))
            if os.path.isfile(os.path.join(d, EXE)): return d
    return ""

def running(*args):
    try: return subprocess.run(["pgrep", *args], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL).returncode == 0
    except OSError: return False

def steam_running():
    fake = os.environ.get("COOP_FAKE_STEAM_RUNNING")  # for the tests
    return fake == "1" if fake is not None else running("-x", "steam")

def configs(roots):
    """localconfig.vdf of every Steam account on this PC that knows this game, else of the last one used."""
    every = []
    for r in roots:
        users = os.path.join(r, "userdata")
        for u in (os.listdir(users) if os.path.isdir(users) else []):
            p = os.path.join(users, u, "config", "localconfig.vdf")
            if u.isdigit() and u != "0" and os.path.isfile(p): every.append(p)
    known = []
    for p in every:
        try:
            if child(apps_block(read(p)), APP, dict)[0] is not None: known.append(p)
        except ValueError: pass
    return known or sorted(every, key=os.path.getmtime)[-1:]

def write_config(p, text):
    shutil.copy2(p, p + ".dumpster-coop.bak")
    tmp = p + ".dumpster-coop.tmp"
    with open(tmp, "w", encoding="utf-8", errors="surrogateescape", newline="") as f: f.write(text)
    shutil.copymode(p, tmp); os.replace(tmp, p)

def steam_closed(yes):
    """Steam writes its own copy of the file when it quits, so it has to be closed first."""
    while steam_running():
        if yes or not sys.stdin.isatty(): return False
        warn("Steam is running. Its launch options can only be set while Steam is closed.")
        if input("  Close Steam completely, then press Enter. Or type s to do it by hand: ").strip().lower() == "s": return False
    return True

# ---- Launch options

def by_hand():
    print(); warn("ONE STEP LEFT, or the mod will not load:")
    say("Steam > right-click the game > Properties > General > Launch options. Paste this:")
    print(); print("  " + WANTED); print()
    say("If something is there already, keep it and put the WINEDLLOVERRIDES part in front.")

def load_launch(game):
    try:
        with open(os.path.join(game, LAUNCH), encoding="utf-8") as f: d = json.load(f)
        return d if isinstance(d, dict) else {}
    except (OSError, ValueError): return {}

def add_launch(game, roots, yes):
    found = configs(roots)
    todo = []
    for p in found:
        try:
            old = get_options(read(p))
            if with_override(old) != old: todo.append(p)
        except (ValueError, OSError): return by_hand()
    if not found: return by_hand()
    if not todo: return say("Steam's launch options were already right.")
    if not steam_closed(yes): return by_hand()
    log = load_launch(game)
    for p in todo:
        try:
            t = read(p); old = get_options(t); new = with_override(old)
            log.setdefault(p, {"before": old})["after"] = new
            with open(os.path.join(game, LAUNCH), "w", encoding="utf-8") as f: json.dump(log, f, indent=1)
            write_config(p, set_options(t, new))
        except (ValueError, OSError) as e: warn("Could not change %s: %s" % (p, e)); return by_hand()
    say("Steam's launch options are set.")

def remove_launch(game, yes):
    log = load_launch(game); left = False
    for p, v in log.items():
        try:
            t = read(p); now = get_options(t)
            if now == v["before"]: continue
            if now != v["after"] or not steam_closed(yes): left = True; continue
            write_config(p, set_options(t, v["before"]))
        except (ValueError, OSError, KeyError, TypeError): left = True
    if left:
        warn("The launch options in Steam still contain this part. It does no harm; remove it if you like:")
        say('WINEDLLOVERRIDES="%s"' % OVERRIDE)
    if os.path.isfile(os.path.join(game, LAUNCH)): os.remove(os.path.join(game, LAUNCH))

# ---- Install and uninstall

def inside(game, rel):
    base = os.path.realpath(game); f = os.path.realpath(os.path.join(base, rel.replace("\\", "/")))
    return f if f.startswith(base + os.sep) else None

def uninstall(game, dest, yes):
    if os.path.isdir(dest): shutil.rmtree(dest)
    listed = os.path.join(game, LIST); kept = False
    plugins = os.path.dirname(dest)
    if any(files for _, _, files in os.walk(plugins)): kept = True  # Other mods need the loader.
    elif os.path.isfile(listed):
        with open(listed, encoding="utf-8-sig") as f: names = [l.strip() for l in f if l.strip()]
        for rel in names:
            p = inside(game, rel)
            if p and os.path.isfile(p): os.remove(p)
        for rel in sorted({os.path.dirname(n.replace("\\", "/")) for n in names} | {"BepInEx/plugins", "BepInEx"}, key=len, reverse=True):
            p = inside(game, rel) if rel else None
            if p and os.path.isdir(p) and not os.listdir(p): os.rmdir(p)
    if os.path.isfile(listed): os.remove(listed)
    if kept:
        if os.path.isfile(os.path.join(game, LAUNCH)): os.remove(os.path.join(game, LAUNCH))
    else: remove_launch(game, yes)
    good("The mod is removed. Your saves were not touched.")
    if kept: say("The mod loader and its launch option stay, because other mods use them.")

def install(game, dest, roots, yes):
    for f in PLUGIN, LOADER:
        if not os.path.isfile(f): fail("Missing file: %s. Unpack the whole archive first." % f)
    if sha(LOADER) != LOADER_SHA: fail("The mod loader file is damaged. Download the archive again.")
    managed = os.path.join(game, "DDS_Data", "Managed", "Assembly-CSharp.dll")
    if not os.path.isfile(managed): fail("The game is not complete. In Steam: Properties > Installed files > Verify integrity.")
    if sha(managed) != KNOWN_GAME:
        warn("This mod version was made for game version 1.3.2, and yours is different.")
        warn("It will be installed. The game asks you in the main menu whether you want to try co-op anyway.")
    if os.path.isfile(os.path.join(game, "BepInEx", "core", "BepInEx.dll")): say("A mod loader is already installed. Using it.")
    else:
        with zipfile.ZipFile(LOADER) as z:
            names = [n for n in z.namelist() if not n.endswith("/")]
            for n in names:
                if inside(game, n) is None: fail("The mod loader file is damaged. Download the archive again.")
                if os.path.lexists(os.path.join(game, n)): fail("%s is already in the game folder and is not ours. Another mod loader? Nothing was changed." % n)
            with open(os.path.join(game, LIST), "w", encoding="utf-8") as l:
                for n in names:
                    l.write(n + "\n"); l.flush()
                    to = os.path.join(game, n); os.makedirs(os.path.dirname(to), exist_ok=True)
                    with z.open(n) as src, open(to, "wb") as out: shutil.copyfileobj(src, out)
        say("Mod loader installed (BepInEx 5.4.23.6).")
    os.makedirs(dest, exist_ok=True)
    tmp = os.path.join(dest, "DumpsterCoop.dll.new")
    shutil.copyfile(PLUGIN, tmp); os.replace(tmp, os.path.join(dest, "DumpsterCoop.dll"))
    good("Mod installed.")
    add_launch(game, roots, yes)
    print(); good("Start the game from Steam and press F8.")
    say("Everyone who plays needs the same mod version and the same game version.")

def main():
    a = argparse.ArgumentParser(description="Dumpster Co-op installer for Linux and Steam Deck")
    a.add_argument("--uninstall", action="store_true", help="remove the mod")
    a.add_argument("--game-dir", default="", help="game folder, if it is not found by itself")
    a.add_argument("--yes", action="store_true", help="ask nothing")
    a = a.parse_args()
    print(); say("DUMPSTER CO-OP", "33"); say("Co-op for Dumpster Diving Simulator. Unofficial mod."); print()
    if os.geteuid() == 0 and not os.environ.get("COOP_STEAM_ROOT"): fail("Run this as your normal user, without sudo.")
    roots = steam_roots()
    game = os.path.expanduser(a.game_dir) if a.game_dir else find_game(roots)
    if not game or not os.path.isfile(os.path.join(game, EXE)):
        fail('Could not find Dumpster Diving Simulator. Run: ./install.sh --game-dir "/path/to/the/game"')
    game = os.path.abspath(game); say("Game folder: " + game)
    if not os.environ.get("COOP_STEAM_ROOT") and running("-f", r"[D]DS\.exe"): fail("The game is running. Close it and try again.")
    dest = os.path.join(game, "BepInEx", "plugins", "DumpsterCoop")
    try: uninstall(game, dest, a.yes) if a.uninstall else install(game, dest, roots, a.yes)
    except PermissionError as e: fail("No permission to write %s." % e.filename)
    except OSError as e: fail("Something went wrong: %s" % e)

if __name__ == "__main__":
    try: main()
    except (KeyboardInterrupt, EOFError): print(); fail("Stopped.")
