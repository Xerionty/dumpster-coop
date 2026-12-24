"""A long session: two players do random things at the same time, without ever reconnecting.
python3 soak.py start          a new session
python3 soak.py 150 [seed]     that many seconds of play; run it again to go on in the same session
Every round ends with a comparison of both worlds. Results are added to soak.txt next to the lab copies."""
import random, sys
argv, sys.argv = sys.argv[1:], sys.argv[:1]
from test_coop import *

LOG = os.path.join(LAB, "soak.txt")
def note(t): print(t, flush=True); open(LOG, "a").write(t + "\n")
def quiet(w, c):
    try: return cmd(w, c, 25)
    except RuntimeError as e: refused[c.split()[0]] = refused.get(c.split()[0], 0) + 1; return ""
refused = {}

def play(w, rnd, until_, base):
    """One player, some seconds of random things."""
    names = [n for n in cmd(w, "names").split("\n") if n]
    while time.time() < until_:
        a = rnd.choice(["bag", "take", "take", "drop", "drop", "item", "pocket", "pocket drop", "snack", "earn", "spend", "quest", "walk", "walk", "walk", "tp", "heavy", "drive", "coffee"])
        if a == "bag": quiet(w, "bag 1")
        elif a == "take": quiet(w, "take GarbageBag")
        elif a == "heavy": quiet(w, "take HeavyItem")
        elif a == "drop": quiet(w, "drop")
        elif a == "item": quiet(w, "item " + rnd.choice(names))
        elif a == "pocket": quiet(w, "pocket add %d" % rnd.randrange(5))
        elif a == "pocket drop": quiet(w, "pocket drop")
        elif a == "snack": quiet(w, "shop snacks 1")
        elif a == "earn": quiet(w, "money %d" % rnd.randrange(1, 60))
        elif a == "spend": quiet(w, "spend %d" % rnd.randrange(1, 40))
        elif a == "quest": quiet(w, "quest soak%d 1" % rnd.randrange(4))
        elif a == "coffee": quiet(w, "shop coffee")
        elif a == "walk": quiet(w, "walk %.1f %.1f" % (rnd.uniform(-2, 2), rnd.uniform(-2, 2)))
        elif a == "tp": quiet(w, "tp %s %s %s %d 0" % (base[0] + rnd.uniform(-6, 6), base[1] + 0.4, base[2] + rnd.uniform(-6, 6), rnd.randrange(360)))
        elif a == "drive":
            quiet(w, "drop"); car = rnd.choice(cmd(w, "cars").split("\n")).split(" driver")[0]; quiet(w, "drive " + car); time.sleep(1); quiet(w, "push %.1f 0.3 %.1f" % (rnd.uniform(-3, 3), rnd.uniform(-3, 3))); time.sleep(1); quiet(w, "unride"); quiet(w, "exit"); time.sleep(0.5)
        time.sleep(rnd.uniform(0.05, 0.6))

def rested(w):
    """Everybody out of the cars and back near the start."""
    quiet(w, "unride"); quiet(w, "exit")

if __name__ == "__main__":
    if argv[0] == "start":
        open(LOG, "w").close(); start_world(); join(); cmd(H, "money 2000"); time.sleep(2)
        open(LOG + ".at", "w").write(status(H)["pos"]); note("started " + time.strftime("%H:%M:%S")); sys.exit()
    end = time.time() + float(argv[0]); seed = int(argv[1]) if len(argv) > 1 else int(time.time()); base = [float(x) for x in open(LOG + ".at").read().split()[:3]]; r = 0
    while time.time() < end - 30:
        r += 1; ts = [threading.Thread(target=play, args=(w, random.Random(seed * 1000 + r * 10 + i), time.time() + 14, base)) for i, w in enumerate((H, G))]; [t.start() for t in ts]; [t.join() for t in ts]
        [rested(w) for w in (H, G)]
        if r % 3 == 0: cmd(H, "clock 2")
        time.sleep(3); n = len(results); same("objects", objects, 14); same("money", money, 10); same("ownership and quests", lambda w: cmd(w, "sections"), 14)
        a, b = status(H), status(G); check("Playing" in a["session"] and "Playing" in b["session"], "still connected", (a["session"], b["session"]))
        note("%s seed %d round %d: %s | day %s | %s objects | fps %s %s | MB %s, %s" % (time.strftime("%H:%M:%S"), seed, r, "ok" if all(x[0] for x in results[n:]) else "FAIL " + ", ".join(x[1] for x in results[n:] if not x[0]), a["clock"], a["objects"], a["fps"], b["fps"], a["memory"], b["memory"]))
    errors(); note("%d of %d checks passed, refused by the lab: %s" % (sum(x[0] for x in results), len(results), refused)); sys.exit(not all(x[0] for x in results))
