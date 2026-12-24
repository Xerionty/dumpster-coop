"""Drive the lab from scripts: runner jobs, in-game commands, status. Needs run-lab.bat to be open."""
import os, sys, time, itertools

LAB = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "lab")
_n = itertools.count()

def _put(folder, name, text):
    tmp = os.path.join(folder, name + ".tmp")
    with open(tmp, "w") as f: f.write(text)
    os.rename(tmp, os.path.join(folder, name))

def job(text): _put(os.path.join(LAB, "runner", "in"), "%d_%d.job" % (time.time_ns(), next(_n)), text)

def runner():
    return dict(l.strip().split("=", 1) for l in open(os.path.join(LAB, "runner", "out", "status.txt")) if "=" in l)

def cmd(who, text, timeout=20):
    """Run one in-game command and return its answer."""
    b = os.path.join(LAB, who, "coop-bridge"); name = "%d_%d" % (time.time_ns(), next(_n))
    _put(os.path.join(b, "in"), name + ".cmd", text)
    out = os.path.join(b, "out", name + ".txt"); end = time.time() + timeout
    while time.time() < end:
        if os.path.exists(out):
            time.sleep(0.1); a = open(out, encoding="utf-8").read(); os.remove(out)
            head, _, rest = a.partition("\n")
            if head.strip() != "ok": raise RuntimeError(who + ": " + text + ": " + rest[:600])
            return rest
        time.sleep(0.1)
    raise TimeoutError(who + " did not answer: " + text)

def status(who, timeout=20):
    return dict(l.split("=", 1) for l in cmd(who, "status", timeout).splitlines() if "=" in l)

def wait(what, test, timeout=60, every=0.5):
    """Wait until test() is true. Returns its value and prints how long it took."""
    t = time.time(); last = None
    while time.time() - t < timeout:
        try:
            v = test()
            if v: print("  ok   %s (%.1f s)" % (what, time.time() - t), flush=True); return v
            last = v
        except (OSError, TimeoutError, KeyError, ValueError) as e: last = e
        time.sleep(every)
    raise AssertionError("timed out: %s (last: %s)" % (what, last))

if __name__ == "__main__":
    if sys.argv[1] == "job": job(" ".join(sys.argv[2:]))
    elif sys.argv[1] == "runner": print(runner())
    else: print(cmd(sys.argv[1], " ".join(sys.argv[2:])))
