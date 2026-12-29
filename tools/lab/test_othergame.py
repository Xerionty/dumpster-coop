#!/usr/bin/env python3
"""A game version that the mod does not know: big warning, copy of the saves, and co-op only if the player wants it.
Needs run-lab.bat. Uses the copies host and guest, and leaves them as they were."""
import os, re, shutil, sys, time
from lab import LAB, cmd, job, wait
W = ("host", "guest")
at = lambda w, *p: os.path.join(LAB, w, *p)
log = lambda w: open(at(w, "BepInEx", "LogOutput.log"), encoding="utf-8", errors="ignore").read() if os.path.exists(at(w, "BepInEx", "LogOutput.log")) else ""
cfg = lambda w: at(w, "BepInEx", "config", "hypervize.dumpstercoop.cfg")
def restart():
    job("stop all"); time.sleep(6)
    for w in W:
        if os.path.exists(at(w, "BepInEx", "LogOutput.log")): os.remove(at(w, "BepInEx", "LogOutput.log"))
    for w in W: job("start " + w)
def forget():
    for w in W:
        if os.path.exists(cfg(w)): s = open(cfg(w), encoding="utf-8").read(); open(cfg(w), "w", encoding="utf-8").write(re.sub(r"(?m)^TryOn = .*$", "TryOn = ", s))
try:
    forget()
    for w in W:
        open(at(w, "coop-lab.othergame"), "w").write("x")
        for f in ("coop-lab-notice.png", "coop-lab.tryanyway"):
            if os.path.exists(at(w, f)): os.remove(at(w, f))
    restart(); [wait("warning in " + w, lambda: "Co-op is off" in log(w) and os.path.exists(at(w, "coop-lab-notice.png")), 90) for w in W]; time.sleep(3)
    try: cmd("host", "status", 5); sys.exit("FAIL co-op runs without being asked for")
    except SystemExit: raise
    except Exception: print("PASS co-op is off until the player chooses")
    shutil.copyfile(at("host", "coop-lab-notice.png"), at("host", "coop-lab-warning.png"))
    for w in W:
        try: open(at(w, "coop-lab.tryanyway"), "w").write("x")
        except FileNotFoundError: pass  # The mod was quicker: it takes the file away as soon as it sees it.
    [wait("chosen in " + w, lambda: "The player chose to try co-op" in log(w), 30) for w in W]; print("PASS chosen:", re.search(r"Copy of the saves: (.*)", log("host")).group(1).strip()[-40:])
    for w in W: os.remove(at(w, "coop-lab-notice.png"))
    restart(); [wait(w + " answers", lambda: cmd(w, "status", 5), 90) for w in W]; assert "The player chose to try it" in log("host"); wait("banner", lambda: os.path.exists(at("host", "coop-lab-notice.png")), 40); print("PASS after a restart co-op is on, with a red banner")
    if "--stay" in sys.argv: sys.exit(0)
finally:
    if "--stay" not in sys.argv:
        for w in W:
            if os.path.exists(at(w, "coop-lab.othergame")): os.remove(at(w, "coop-lab.othergame"))
        forget(); job("stop all")
