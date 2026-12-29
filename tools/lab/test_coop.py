"""Real game copies, one shared world. Run while run-lab.bat is open: python3 test_coop.py [group ...]"""
import difflib, json, os, threading, re, sys, time, traceback
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from lab import *

PORT = 27960
H, G = "host", "guest"
used = [H, G]
RENT = 10  # The motel room of an earlier test is paid at midnight, which can fall inside any test.
results = []
expected = []  # Errors that a test causes on purpose.

def check(ok, what, info=""):
    results.append((bool(ok), what)); print(("  PASS " if ok else "  FAIL ") + what + ("" if ok else "   <- " + str(info)), flush=True)

def near(a, b):
    """The list of objects rounds places to 20 cm. Two places next to each other can fall on both sides of an edge: then ask exactly."""
    x, y = [{l.split(" | ")[0]: l.split(" | ") for l in t.split("\n") if l} for t in (a, b)]
    if set(x) != set(y): return False
    for k in x:
        p, q = x[k], y[k]
        if p == q: continue
        if p[:3] + p[4:] != q[:3] + q[4:]: return False
        try: u, v = [[float(n) for n in cmd(w, "where " + k).split()] for w in (H, G)]
        except RuntimeError: return False
        d = max(abs(m - n) for m, n in zip(u, v)); print("    %s lies %.1f cm apart: %s and %s" % (k, d * 100, u, v), flush=True)
        if d > 0.15: return False  # What still sinks in the sea is a little behind for the friend.
    return True

def same(what, get, timeout=8):
    """Both copies must report the same value within the time limit."""
    end = time.time() + timeout
    while True:
        a, b = get(H), get(G)
        if a == b or time.time() > end: break
        time.sleep(0.3)
    if a != b and get is objects and near(a, b): b = a
    diff = "" if a == b else "\n".join(l[:260] for l in difflib.unified_diff(str(a).split("\n"), str(b).split("\n"), "host", "guest", n=0, lineterm=""))
    check(a == b, what, diff); return a

def money(w): s = status(w); return int(s["money"]), int(s["card"])
def objects(w): return cmd(w, "objects")
def in_game(w, t=5): s = status(w, t); return s["loading"] == "False" and "pos" in s and s["locks"].split()[1] == "0" and s

def start_world():
    for w in (H, G):
        if "running" not in runner()[w]: job("start " + w)
    for w in (H, G): wait(w + " started", lambda: status(w, 3)["scene"], 120)
    if status(H)["scene"] != "AnaSahne":
        cmd(H, "new"); wait("host in the world", lambda: status(H, 30).get("canCapture") == "True", 150)
    for w in (H, G): cmd(w, "timescale 1"); cmd(w, "lag 0 0 0")  # An earlier run can have been cut off in the middle.

def join():
    cmd(H, "leave"); cmd(G, "leave"); wait("guest at the main menu", lambda: status(G, 5)["scene"] == "MainMenu", 40)
    cmd(H, "host %d Boss" % PORT); cmd(G, "join %d Friend" % PORT)
    wait("guest in the world", lambda: "Playing" in status(G, 30)["session"] and in_game(G, 30), 120)
    wait("both see each other", lambda: status(H)["avatars"] == "1" and status(G)["avatars"] == "1", 20)

def t_wallet():
    cmd(H, "money 1000"); cmd(H, "card 500"); same("host income reaches guest", money)
    a = sum(money(H)); cmd(G, "money 250"); cmd(G, "card 40"); same("guest income reaches host", money)
    check(sum(money(H)) == a + 290, "no money lost or created", (a, money(H)))
    cash = money(H)[0]
    for i in range(12): cmd(H if i % 2 else G, "spend 10")
    same("fast alternating purchases agree", money); check(money(H)[0] == cash - 120, "each purchase counted once", (cash, money(H)))

def t_clock():
    cmd(H, "clock 3"); time.sleep(2.5)
    c = [status(w)["clock"].split() for w in (H, G)]
    d = (int(c[0][0]) - int(c[1][0])) * 24 + float(c[0][1]) - float(c[1][1]); check(abs(d) < 0.05, "clocks agree", c)
    cmd(G, "clock 5"); time.sleep(1.5); c2 = float(status(H)["clock"].split()[1]); check(c2 - float(c[0][1]) < 0.5, "guest cannot move the clock", (c, c2))

def t_items():
    same("same objects after joining", objects)
    names = [n for n in cmd(H, "names").split("\n") if n]
    for w, n in ((H, names[0]), (G, names[1])):
        before = len(objects(H).split("\n")); r = cmd(w, "item " + n); time.sleep(1)
        o = same("item from %s appears for both" % w, objects); check(len(o.split("\n")) == before + 1, "exactly one was added", r)
    for w in (H, G):
        k = new_bag(w); o = same("bag from %s appears for both" % w, objects); other = G if w == H else H
        for _ in range(3):
            try: cmd(other, "nudge %s 2" % k); break
            except RuntimeError: k = new_bag(w); time.sleep(3); o = objects(w)  # The game merged it with another bag.
        time.sleep(2.5); n = same("moved by the game on %s's PC: goes back" % other, objects); x, y = [[l.split(" | ")[3].split() for l in t.split("\n") if l.startswith(k + " |")] for t in (o, n)]; check(not y or x and abs(float(x[0][0]) - float(y[0][0])) < 1, "to where %s has it" % w, (x, y))

def t_hands():
    pos = status(H)["pos"].split(); cmd(G, "tp %s %s %s 90 0" % (float(pos[0]) + 1, float(pos[1]) + 0.1, pos[2])); time.sleep(0.5)
    n = len(objects(H).split("\n"))
    print("   ", cmd(G, "take GarbageBag").strip()); time.sleep(1.2)
    check("items" in cmd(G, "hands"), "guest holds the bag", cmd(G, "hands")); o = same("both know who holds it", objects)
    check(o.count("| holder 1 |") == 1 and len(o.split("\n")) == n, "the bag exists once", o)
    cmd(G, "drop"); time.sleep(3); o = same("dropped bag lands in the same place", objects); check("holder 1" not in o, "nobody holds it now", o)
    print("   ", cmd(H, "take GarbageBag").strip(), "|", cmd(G, "take GarbageBag").strip()); time.sleep(1.5)
    a, b = cmd(H, "hands"), cmd(G, "hands"); o = same("both grab: same view", objects); print("   ", a.strip(), "|", b.strip())
    held = o.count("| holder 0 |") + o.count("| holder 1 |"); check(held == a.count("items") + b.count("items"), "no bag is in two hands", (a, b, o))
    cmd(H, "drop"); cmd(G, "drop"); time.sleep(2.5); same("all dropped", objects)

def t_dumpster():
    ids = [l for l in cmd(H, "ids").split("\n")[1:185]]; can = ids[40]; other = ids[41]
    print("   ", cmd(G, "can open " + can)); wait("guest digs", lambda: "digging True" in cmd(G, "can info " + can) or "rummaging True" in cmd(G, "can info " + can), 10)
    cmd(H, "can open " + can); time.sleep(1); check("digging False rummaging False" in cmd(H, "can info " + can), "host cannot dig in the same one", cmd(H, "can info " + can))
    cmd(H, "can open " + other); time.sleep(2); check("True" in cmd(H, "can info " + other), "host can dig in another one"); cmd(H, "closedig")
    cmd(G, "shot dig"); cmd(G, "closedig"); time.sleep(2)
    f = lambda w: re.sub(r"cooldown \S+", "", cmd(w, "can info " + can)); s = same("what is left is the same for both", f); check("depth 0" not in s, "it counts as searched", s)
    cmd(H, "can open " + can); time.sleep(2); check("True" in cmd(H, "can info " + can), "host can dig after the guest"); cmd(H, "closedig"); time.sleep(1)

def t_ownership():
    cmd(G, "tool crowbar"); cmd(H, "tool sneakers"); cmd(G, "rep 120"); cmd(H, "money 5000"); time.sleep(1)
    before = sum(money(H)); print("   ", cmd(G, "home 1").strip()); same("motel room is rented for both", lambda w: cmd(w, "motel"), 12); s = same("tools, reputation and home are shared", lambda w: cmd(w, "tools"), 12)
    check(re.fullmatch(r"crowbar True sneakers True home True rep 12\d", s.strip()), "with the right values", s); m = same("rent paid from the shared wallet", money); check(sum(m) < before, "rent was charged", (before, m))
    time.sleep(3); a = money(H); time.sleep(4); check(a == money(H), "and charged only once", (a, money(H)))

def t_vehicles():
    cars = cmd(H, "cars").split("\n"); print("    " + "\n    ".join(cars)); car = "ATV" if any("ATV" in c for c in cars) else cars[0].split(" driver")[0]
    cmd(G, "drive " + car); wait("guest drives", lambda: "driver 1" in cmd(H, "cars"), 10)
    cmd(H, "drive " + car); time.sleep(1); check("driver 0" not in cmd(H, "cars"), "host cannot take the wheel", cmd(H, "cars")); check("riding nothing" not in cmd(H, "ride"), "but rides along", cmd(H, "ride"))
    print("   ", cmd(G, "push 6 1 0")); time.sleep(3)
    pos = lambda w: [tuple(round(float(x)) for x in re.search(r"\((.*?)\)", l).group(1).split(",")) for l in cmd(w, "cars").split("\n") if "driver 1" in l]
    same("car is in the same place", pos)
    time.sleep(1.5); r = cmd(H, "ride"); d = float(r.split("camera ")[1]); check("body False" in r and d < 15, "the passenger's camera follows the car", r); cmd(H, "shot ride"); check(status(H)["avatars"] == "1", "both still connected"); time.sleep(1)
    p = [float(x) for x in status(G)["remote0"].split()[1:4]]; q = [float(x) for x in status(G)["pos"].split()[:3]]; check(max(abs(a - b) for a, b in zip(p, q)) < 3, "the driver knows where the passenger is", (p, q))
    r = cmd(H, "unride").strip()
    if "no room" in r: print("    a wall is in the way: the driver gets out first"); cmd(G, "exit"); time.sleep(2); r = cmd(H, "unride").strip()
    check(r == "True", "passenger gets out", (r, cmd(H, "ride"), cmd(H, "cars"))); time.sleep(0.5); r = cmd(H, "ride"); check("riding nothing body True" in r, "and walks again", r); "driver 1" in cmd(H, "cars") and cmd(G, "exit"); time.sleep(3); check("driver 1" not in cmd(H, "cars"), "car is free again", cmd(H, "cars"))
    cmd(H, "drive " + car); wait("host can drive now", lambda: "driver 0" in cmd(G, "cars"), 10); cmd(H, "exit"); time.sleep(1)

def t_saves():
    b = int(status(G)["blockedSaves"]); cmd(G, "save"); s = status(G); check(int(s["blockedSaves"]) == b + 1 and s["guestWorld"] == "True", "guest save is blocked", s)
    cmd(H, "save"); check("[Save]" in open(os.path.join(LAB, H, "Player.log"), encoding="utf-8", errors="replace").read(), "host save works")

def t_lobby():
    """Steam itself: only checks that hosting opens a lobby. Joining needs a second Steam account."""
    cmd(H, "leave"); time.sleep(1); cmd(H, "lobby"); wait("Steam lobby opens", lambda: "lobby True" in cmd(H, "lobbyinfo"), 20)
    check("host Playing" in status(H)["session"], "hosting over Steam", status(H)); cmd(H, "leave"); time.sleep(1); check("lobby False" in cmd(H, "lobbyinfo"), "lobby closes"); join()

def beside():
    pos = status(H)["pos"].split(); cmd(G, "tp %s %s %s 90 0" % (float(pos[0]) + 1, float(pos[1]) + 0.1, pos[2])); time.sleep(0.5)

def new_bag(w):
    """Put a bag in the world and return its key."""
    f = lambda: {l.split(" | ")[0] for l in objects(w).split("\n") if "| Bag |" in l}
    for _ in range(4):  # The game merges bags that lie close together, sometimes at once.
        a = f(); cmd(w, "bag 1"); time.sleep(1.5); new = f() - a
        if new: return new.pop()
    raise AssertionError("no new bag")

def t_scale():
    f = lambda w: cmd(w, "scale info")
    if not f(H).startswith("Idle"): # An open receipt from an earlier test: finish it first.
        k = new_bag(H); cmd(H, "scale handin " + k); cmd(H, "scale out 900"); cmd(H, "scale collect"); time.sleep(1)
    start = sum(money(H))
    cmd(G, "scale in 1000"); s = same("weighing in is shared", f); check(s.startswith("WeighedIn gross 1000"), "guest weighed in", s)
    beside(); k = new_bag(G); bags = objects(H).count("| Bag |")
    s = cmd(H, "scale handin " + k); check("load 0 " in s, "host's copy does not hand in the guest's bag", s)
    s = cmd(G, "scale handin " + k); check("load 0 " not in s, "guest's copy does", s); s = same("the load is on both receipts", f)
    time.sleep(1); check(objects(H).count("| Bag |") == bags - 1, "the bag is used up"); same("for both", objects)
    cmd(H, "scale handin " + new_bag(H)); time.sleep(0.5); s2 = same("host adds a second bag", f); check(s2 != s, "the load grew", (s, s2))
    cmd(H, "scale out 900"); s = same("weighing out is shared", f); check(s.startswith("ReadyToPay"), "ready to pay", s); pays = int(s.split("pays ")[1])
    cmd(G, "scale collect"); cmd(H, "scale collect"); time.sleep(1.5); m = same("both collect: same wallet", money)
    check(pays > 0 and sum(m) == start + pays, "paid exactly once", (start, pays, m)); check(same("receipt is closed", f).startswith("Idle"), "ready for the next customer")

def t_truck():
    """The real way: a guest parks a truck on the scale and the game weighs it."""
    t = cmd(H, "truck").strip(); check(t == cmd(G, "truck").strip() and not t.startswith("none"), "a truck to weigh", t)
    cmd(G, "drive " + t); wait("guest drives the truck", lambda: "driver 1" in cmd(H, "cars"), 10); cmd(G, "toscale 1.2"); time.sleep(1)
    try: wait("the scale weighs it", lambda: cmd(G, "scale info").startswith("WeighedIn"), 25)
    except AssertionError: return check(False, "the scale weighs it", (cmd(G, "bridge"), cmd(H, "bridge"), cmd(G, "cars")))
    time.sleep(4); s = same("same weight on both receipts", lambda w: cmd(w, "scale info")); print("   ", s.strip(), "|", cmd(H, "bridge").strip()); cmd(G, "push 0 1 30"); time.sleep(3); cmd(G, "exit"); time.sleep(1)  # Off the scale, for the next run.

def t_hostonly():
    m = money(H); r = cmd(G, "hostonly"); print("   ", r.strip()); n = re.match(r"refused (\d+) of (\d+) ", r); check(n and int(n.group(1)) == int(n.group(2)) and "only the host" in r, "guest is refused with a message", r)
    time.sleep(1); check(money(H) == m, "and nothing was paid", (m, money(H)))

def t_tote():
    beside(); r = cmd(G, "tote new"); print("   ", r.strip()); n = int(re.search(r"items (\d+)", r).group(1)); check(n > 0, "guest holds a tote with items", r); time.sleep(1.5)
    a = objects(H).count("| Tote |"); cmd(G, "tote drop"); time.sleep(2); o = same("put down: both see it", objects); check(o.count("| Tote |") == a + 1, "one tote", o[:300])
    cmd(G, "take WorldTote"); time.sleep(2); check("holding True" in cmd(G, "tote info"), "picked up again", cmd(G, "tote info")); o = same("gone from the ground", objects); check(o.count("| Tote |") == a, "for both")
    cmd(G, "leave"); time.sleep(2); o = objects(H); t = [l for l in o.split("\n") if "| Tote |" in l]; check(len(t) == a + 1 and any(l.count('"name"') == n for l in t), "guest left: the tote and its items stay", t)
    join(); same("and the guest finds it after rejoining", objects)

def t_menu():
    cmd(H, "menuwindow on"); time.sleep(0.5); cmd(H, "shot menuwindow"); time.sleep(1); cmd(H, "menuwindow off"); check(status(H)["locks"].split()[0] == "0", "closing the menu gives control back", status(H)["locks"])

def t_leave():
    pos = status(H)["pos"].split(); cmd(G, "tp %s %s %s 90 0" % (float(pos[0]) + 1, float(pos[1]) + 0.1, pos[2])); time.sleep(0.5)
    cmd(H, "bag 1"); time.sleep(1.5); cmd(G, "take GarbageBag"); time.sleep(1.5); o = objects(H); check("| holder 1 |" in o, "guest is holding a bag", o)
    n = len(o.split("\n")); cmd(G, "leave"); time.sleep(1.5); o = objects(H); check("| holder 1 |" not in o and len(o.split("\n")) == n, "it stays in the host's world", o)
    s = status(H); check(s["avatars"] == "0", "guest's body is gone", s); wait("guest is back in the main menu", lambda: status(G, 5)["scene"] == "MainMenu", 40); check(status(G)["guestWorld"] == "False", "guest can play own games again")
    m = money(H); join(); check(money(H) == m, "rejoining keeps the money", (m, money(H))); same("rejoining gives the same objects", objects); same("and the same wallet", money)

def pocket(w): return [int(x) for x in re.findall(r"\d+", cmd(w, "pocket info"))]  # items, on the ground
def sections(w, skip=()): return "\n".join(l for l in cmd(w, "sections").split("\n") if l.split(" | ")[0] not in skip)

def t_pockets():
    beside(); a, floor = pocket(G); h, floorh = pocket(H); cmd(G, "pocket add 0"); cmd(G, "pocket add 1"); time.sleep(1.5); check(pocket(G)[0] == a + 2, "guest has two snacks", pocket(G))
    check(cmd(H, "pocket host").count('"count"') >= 2, "host remembers them", cmd(H, "pocket host")); check(re.match(r"drops ([2-9]|\d\d)", cmd(H, "savehas")), "a host save has them too", cmd(H, "savehas"))
    check(pocket(H)[0] == h, "they are not in the host's pockets")
    cmd(G, "leave"); time.sleep(2); check(pocket(H)[1] == floorh + a + 2, "guest left: the snacks lie in the world", (floorh, a, pocket(H)))
    join(); o = same("the guest sees them after rejoining", objects); check(o.count("| Pocket |") >= 2, "as real objects", o[-300:]); check(pocket(G)[0] == 0, "with empty pockets", pocket(G))
    n = pocket(H)[1]; beside(); cmd(G, "take PocketDrop"); time.sleep(1.5); check(pocket(G)[0] == 1 and pocket(H)[1] == n - 1, "guest picks one up, it is gone for the host", (pocket(G), pocket(H), n)); same("same view", objects)
    cmd(H, "take PocketDrop"); cmd(G, "take PocketDrop"); time.sleep(1.5); x, y = pocket(H), pocket(G); check(x[0] - h + y[0] + x[1] == n, "both grab: nothing doubled or lost", (h, n, x, y)); same("same view after both grab", objects)
    if not pocket(G)[0]: cmd(G, "pocket add 0")
    cmd(G, "pocket drop"); time.sleep(4); o = same("dropped again: same place for both", objects); check(not re.search(r"\| Pocket \| holder -1 \| \S+ -\d\d", o), "nothing fell out of the world", o)
    p = status(G)["pos"].split(); cmd(G, "tp 209.934 0.235 -247.604 90 0"); time.sleep(0.5); cmd(G, "pocket add 0"); time.sleep(0.5); cmd(G, "pocket drop"); time.sleep(5); o = same("dropped where the ground has a hole: comes back", objects)
    check(not re.search(r"\| Pocket \| holder -1 \| \S+ -\d\d", o), "and stays", o); cmd(G, "tp %s %s %s 90 0" % tuple(p[:3]))

def t_held():
    beside(); time.sleep(1.5)
    for w in (H, G):
        a, b = [[float(x) for x in l.split()] for l in cmd(w, "heights").split("\n")[:2]]; print("    head and foot height, own and other:", a, b)
        check(abs(a[0] - b[0]) < 0.1 and abs(a[1] - b[1]) < 0.1, w + " sees the other at normal size", (a, b))
    check("nothing" in cmd(H, "held"), "empty hands show nothing", cmd(H, "held")); cmd(G, "bag 1"); time.sleep(1.2); cmd(G, "take GarbageBag")
    try: s = wait("host sees the guest's bag", lambda: "renderers" in cmd(H, "held") and cmd(H, "held"), 6); check(re.search(r"renderers [1-9]\d* scripts 0 colliders 0", s), "as a picture only", s)
    except AssertionError as e: check(False, "host sees the guest's bag", e)
    look(); cmd(G, "drop"); time.sleep(1.2); check("nothing" in cmd(H, "held"), "put down: hands are empty", cmd(H, "held"))
    cmd(G, "tote new"); time.sleep(1.5); s = cmd(H, "held"); check("renderers" in s, "host sees the guest's tote", s); look("tote"); cmd(G, "tote drop"); time.sleep(1.2); check("nothing" in cmd(H, "held"), "and that it was put down", cmd(H, "held"))
    cmd(H, "tote new"); time.sleep(1.5); s = cmd(G, "held"); check("renderers" in s, "guest sees the host's tote", s); cmd(H, "tote drop"); time.sleep(1.2); check("nothing" in cmd(G, "held"), "until it is put down", cmd(G, "held"))

def look(name="held"):
    """A picture of the guest, seen by the host."""
    p = status(H)["pos"].split(); yaw = float(p[4]); import math
    x, z = float(p[0]) + 2.6 * math.sin(math.radians(yaw)), float(p[2]) + 2.6 * math.cos(math.radians(yaw)); cmd(G, "tp %s %s %s %s 0" % (x, float(p[1]) + 0.1, z, yaw + 180)); cmd(H, "tp %s %s %s %s 5" % (p[0], p[1], p[2], yaw)); time.sleep(1.2); cmd(H, "shot " + name); time.sleep(0.8)

def t_buying():
    """A guest buys in the real shops: the money leaves once and the host gets the thing too."""
    cmd(H, "money 90000"); cmd(H, "rep 5000"); time.sleep(3.5)
    for what in ("furniture", "vehicle", "camera", "rental", "course"):
        m = sum(money(H)); r = cmd(G, "buy " + what).strip(); print("   ", r)
        if not r.startswith("True"): check(False, what + " could be bought", r); continue
        time.sleep(4); check(sum(money(H)) < m, what + ": paid from the shared wallet", (m, money(H))); same(what + ": same objects", objects); same(what + ": same ownership", sections)
        if what == "vehicle":
            n = r.split()[1]; same("same vehicles", lambda w: sorted(re.sub(r" driver.*", "", l) for l in cmd(w, "cars").split("\n"))); time.sleep(3); same("in the same place", lambda w: sorted(re.sub(r" shown|\.\d", "", l) for l in cmd(w, "cars").split("\n")))
    cmd(G, "buy lamp"); cmd(G, "buy gloves"); time.sleep(3.5); s = same("head lamp and gloves are shared", sections); check('"headLampOwned":true' in s and '"gloveStock":3' in s, "with the right values", s[:300])

def t_ride():
    """Riding along when things go wrong."""
    car = cmd(H, "cars").split(" driver")[0]
    cmd(G, "drive " + car); wait("guest drives", lambda: "driver 1" in cmd(H, "cars"), 10); cmd(H, "drive " + car); time.sleep(1); check("riding nothing" not in cmd(H, "ride"), "host rides along")
    for _ in range(8): cmd(G, "push 4 0.3 0")
    r = cmd(H, "unride").strip(); check(r != "True", "no getting out at speed", (r, cmd(H, "ride"))); time.sleep(2)
    cmd(G, "leave"); time.sleep(2); check("riding nothing" not in cmd(H, "ride"), "driver disconnects: the passenger stays in", cmd(H, "ride")); r = cmd(H, "unride").strip(); check(r == "True" and "body True" in cmd(H, "ride"), "and can get out", (r, cmd(H, "ride")))
    join(); cmd(H, "drive " + car); wait("host drives", lambda: "driver 0" in cmd(G, "cars"), 10); cmd(G, "drive " + car); time.sleep(1); check("riding nothing" not in cmd(G, "ride"), "guest rides along")
    cmd(G, "leave"); time.sleep(3); check("Playing" in status(H)["session"] and status(H)["avatars"] == "0", "passenger disconnects: the driver drives on"); cmd(H, "exit"); join()
    cmd(H, "drive " + car); wait("host drives", lambda: "driver 0" in cmd(G, "cars"), 10); cmd(G, "drive " + car); time.sleep(1); cmd(H, "exit"); time.sleep(1); check(cmd(G, "unride").strip() == "True", "driver gets out first, then the passenger"); cmd(G, "drive " + car); wait("who can then drive", lambda: "driver 1" in cmd(H, "cars"), 10); cmd(G, "exit"); time.sleep(1)

def t_jobs():
    """Jobs of the job office. One takes it, everyone works on it, the host pays once."""
    print("   ", cmd(H, "job board").strip()); f = lambda w: cmd(w, "job info"); [cmd(H, "job finish %d" % j) for j in range(3)]; time.sleep(1); cmd(H, "job newday"); time.sleep(3)
    beds = lambda w: sorted(l.split(" driver")[0] for l in cmd(w, "cars").split("\n"))
    own = beds(H)
    for starter, other in ((G, H), (H, G)):
        m = sum(money(H)); r = cmd(starter, "job start 0").strip(); check(r == "started", starter + " takes the parcel round", r); time.sleep(4)
        s = same("the same parcels for both", f, 10); n = s.split("\n")[0].count("0+"); check(n >= 5, "all waiting", s); same("the same truck", beds); o = same("parcels in the same place", objects); check(o.count("job:") == n, "each parcel once", (n, o.count("job:")))
        check(cmd(other, "job start 1").strip() != "started", "no second job at the same time")
        for i, w in enumerate((starter, other, starter)):
            at = cmd(w, "job address %d" % i).strip(); cmd(w, "job goto %d" % i); time.sleep(0.4); cmd(w, "job hold %d" % i); time.sleep(1); check("KargoPaketi_%d" % (i + 1) in cmd(w, "hands"), w + " picks up parcel %d" % (i + 1), cmd(w, "hands")); who = "| holder %d |" % (w == G); check(who in objects(H) and who in objects(G), "both know who has it")
            cmd(w, "job put " + at)
            try: wait("delivered for both", lambda: all(cmd(x, "job info").split("\n")[0].split()[2 + i] == "2-" for x in (H, G)), 8)
            except AssertionError as e: check(False, "delivered for both", (f(H), f(G)))
        cmd(starter, "job goto 3"); time.sleep(0.4); cmd(starter, "job hold 3"); time.sleep(1); truck = cmd(starter, "job onto").strip(); time.sleep(3); check(all(cmd(w, "job loaded 3").strip() == "True" for w in (H, G)), "parcel 4 is on the truck for both", (truck, [cmd(w, "job loaded 3") for w in (H, G)]))
        car = next(l.split(" driver")[0] for l in cmd(H, "cars").split("\n") if l.split(" driver")[0] not in own); cmd(other, "drive " + car); time.sleep(1)
        for _ in range(4): cmd(other, "push 1 0.1 0")
        time.sleep(2.5); same("it rides along when " + other + " drives", objects); cmd(other, "exit"); time.sleep(1.5); check(all(cmd(w, "job loaded 3").strip() == "True" for w in (H, G)), "and is still on it")
        join(); same("same job after rejoining", f, 10); same("and parcels", objects)
        pay = int(cmd(other, "job finish 0")); time.sleep(3); k = same("same wallet after " + other + " collects", money); check(pay > 0 and sum(k) in (m + pay, m + pay - RENT), "paid exactly once", (m, pay, k)); s = same("job is over for both", f); check("active" not in s, "everything cleaned up", s); o = same("no parcels left", objects); check("job:" not in o, "none", o[-200:]); time.sleep(4); same("truck is gone", beds); cmd(H, "job newday"); time.sleep(3)

def t_jobs2():
    """Hardware delivery, holiday transport with an own car, and two jobs taken at once."""
    f = lambda w: cmd(w, "job info"); own = sorted(l.split(" driver")[0] for l in cmd(H, "cars").split("\n")); [cmd(H, "job finish %d" % j) for j in range(3)]; time.sleep(1); cmd(H, "job newday"); time.sleep(3)
    cmd(H, "money 200000"); time.sleep(0.5); r = cmd(G, "buy truck").strip(); print("   ", r); time.sleep(5)
    for job, count in ((1, 2), (2, 3)):
        if job == 2:
            # The holiday job uses the players' own truck, parked next to the loads.
            t = next(l.split(" driver")[0] for l in cmd(H, "cars").split("\n") if l.split(" driver")[0] not in own); at = cmd(H, "job harbour").strip(); cmd(H, "drive " + t); time.sleep(1); cmd(H, "driveto " + at); time.sleep(3); cmd(H, "exit"); time.sleep(2)
        m = sum(money(H)); r = cmd(G, "job start %d" % job).strip()
        if r != "started": check(False, "job %d can be taken" % job, r); continue
        time.sleep(4); same("job %d: same loads" % job, f)
        for i in range(count):
            cmd(G if i % 2 else H, "job use %d %d" % (job, i)); time.sleep(2); s = same("load %d is on the truck for both" % (i + 1), f); check(s.split("\n")[job].split()[2 + i] == "1+", "loaded", s)
        cmd(H, "job use %d 0" % job); cmd(G, "job use %d 0" % job); time.sleep(1.5); s = same("both unload the same one", f); check(s.split("\n")[job].split()[2] == "2-", "counts once", s)
        for i in range(1, count): cmd(G, "job use %d %d" % (job, i)); time.sleep(0.5)
        time.sleep(1); pay = int(cmd(G, "job finish %d" % job)); cmd(H, "job finish %d" % job); time.sleep(3); k = same("same wallet", money); check(pay > 0 and sum(k) in (m + pay, m + pay - RENT), "paid exactly once", (m, pay, k)); same("job is over", f); cmd(H, "job newday"); time.sleep(3)
    a, b = cmd(G, "job start 0").strip(), cmd(H, "job start 1").strip(); time.sleep(5); s = same("both take a different job at once: the same one runs", f, 12); check(s.count("active") == 1, "just one", (a, b, s)); cmd(H, "job finish 0"); cmd(H, "job finish 1"); time.sleep(2); same("dropped", f)

def t_condition():
    """Paint, tyres, damage and fuel of a vehicle."""
    f = lambda w: cmd(w, "conditions"); same("same condition to begin with", f)
    car = cmd(H, "cars").split(" driver")[0]
    cmd(G, "wear %s #C01020 7.5 40 1" % car); time.sleep(2.5); s = same("guest paints, damages and refuels a parked car", f); check("C01020" in s and '"fuel":7.5' in s and '"damage":40' in s, "with the right values", s[:600])
    cmd(H, "wear %s #1030C0 12 0 2" % car); time.sleep(2.5); s = same("host repairs and repaints it", f); check("1030C0" in s and '"fuel":12' in s, "with the right values", s[:600])
    cmd(G, "drive " + car); wait("guest drives", lambda: "driver 1" in cmd(H, "cars"), 10); cmd(G, "wear %s #1030C0 9 25 2" % car); time.sleep(3); cmd(G, "exit"); time.sleep(4); s = same("what the driver used up is known after parking", f); check('"damage":25' in s, "with the right values", s[:600])
    fuel = lambda w: float(re.search(re.escape(car) + r'.*?"fuel":([\d.]+)', f(w)).group(1))
    for driver, other in ((G, H), (H, G)):
        cmd(driver, "drive " + car); wait(driver + " drives", lambda: "driver %d" % (driver == G) in cmd(other, "cars"), 10); a = fuel(driver); r = cmd(other, "addfuel %s 3" % car).strip(); time.sleep(1.5); b = fuel(driver)
        check(r == "3" and 2.5 < b - a < 3.2, other + " refuels while " + driver + " is at the wheel: the driver gets it", (r, a, b)); cmd(driver, "exit"); time.sleep(4); s = same("and it stays after parking", f)
    join(); same("and after rejoining", f)

def t_card():
    f = lambda w: cmd(w, "qcard info"); cmd(H, "qcard show"); s = same("guest sees the host's quest card", f); cmd(H, "qcard done"); cmd(H, "qcard text"); time.sleep(1); s = same("steps and texts follow", f); check("one (1 / 2)" in s and "False True" in s, "with the right values", s)
    cmd(G, "qcard clear"); time.sleep(0.5); same("a guest's own quests leave it alone", f); join(); s = same("also after rejoining", f); check("one (1 / 2)" in s, "still there", s); cmd(H, "qcard clear"); time.sleep(1); same("and it goes away", f)

def t_words():
    """Each player reads the host's texts in their own language."""
    f = lambda w: cmd(w, "qcard info"); lang = lambda w, l: cmd(w, "lang " + l); own = [cmd(w, "lang").strip() for w in (H, G)]
    try:
        lang(H, "de"); lang(G, "de"); cmd(H, "qcard real"); german = same("the same card in the same language", f)
        lang(H, "en"); cmd(H, "qcard clear"); time.sleep(0.5); cmd(H, "qcard real"); time.sleep(1.5); english = f(H)
        check(english != german and "2/2" in english and "$40 / $300" in english, "the host reads English", english)
        check(f(G) == german, "the guest reads the same card in German", (f(G), german))
        lang(G, "en"); join(); same("back to one language, after joining again", f)
    finally:
        for w, l in zip((H, G), own): lang(w, l)
        cmd(H, "qcard clear")

def t_quests():
    a = int(cmd(H, "quest labA 1")); b = int(cmd(G, "quest labB 1")); time.sleep(4); same("quest counters of both players are kept", lambda w: cmd(w, "quest labA 0") + cmd(w, "quest labB 0"))
    check(cmd(H, "quest labB 0").strip() == str(b) and cmd(G, "quest labA 0").strip() == str(a), "none was lost", (cmd(H, "quest labB 0"), cmd(G, "quest labA 0")))
    n = int(cmd(H, "quest labC 0"))
    for i in range(6): cmd(H if i % 2 else G, "quest labC 1")
    time.sleep(6); same("the same counter raised by both", lambda w: cmd(w, "quest labC 0").strip()); check(int(cmd(H, "quest labC 0")) == n + 6, "adds up", (n, cmd(H, "quest labC 0")))
    x = int(cmd(H, "sectionsent")), int(cmd(G, "sectionsent")); time.sleep(12); y = int(cmd(H, "sectionsent")), int(cmd(G, "sectionsent")); check(y[0] - x[0] + y[1] - x[1] <= 2, "the two copies do not keep answering each other", (x, y))

def t_lag(groups=("wallet", "items", "hands", "dumpster", "vehicles")):
    """Everything again over a poor connection: 120 ms each way, up to 60 ms more at random, 5% of positions lost."""
    for w in (H, G): print("   ", cmd(w, "lag 120 60 0.05").strip())
    join()
    for g in groups: print(" lag:", g, flush=True); globals()["t_" + g]()
    print("   ", cmd(G, "lag 0 0 0").strip()); cmd(H, "lag 0 0 0"); join()

def t_lag2(): t_lag(("scale", "tote", "pockets", "quests", "held"))

def t_lag3(): t_lag(("jobs2",))
def t_lag4(): t_lag(("jobs",))

def t_lag5(): t_lag(("market",))
def t_lag8(): t_lag(("market2",))

def t_lag6(): t_lag(("auction", "auction2"))

def t_lag7(): t_lag(("stall",))
def t_lag9(): t_lag(("neighbours",))
def t_lag10(): t_lag(("doors2",))
def t_lag11(): t_lag(("stream",))
def t_lag12(): t_lag(("counters",))
def t_lag13(): t_lag(("people",))
def t_lag14(): t_lag(("shops",))
def t_lag15(): t_lag(("tables",))
def t_lag16(): t_lag(("sleep",))
def t_lag17(): t_lag(("merging",))
def t_lag18(): t_lag(("town",))

def four_players():
    """Two more guests. Four copies take 16 GB: never at the cost of what else runs on the owner's PC."""
    more = ["guest2", "guest3"]; every = [H, G] + more
    free = int(runner()["freeMemory"].split()[0]); need = 4500 * sum("running" not in runner()[w] for w in more) + 1500
    if free < need: raise AssertionError("not enough free memory for four copies: %d MB, %d needed" % (free, need))
    used.extend(more)
    for w in more:
        if "running" not in runner()[w]: job("start " + w)
    for w in more: wait(w + " started", lambda: status(w, 3)["scene"], 150); wait(w + " at the main menu", lambda: status(w)["scene"] == "MainMenu", 60)
    for w in more: cmd(w, "join %d %s" % (PORT, w))
    for w in more: wait(w + " in the world", lambda: "Playing" in status(w, 30)["session"] and in_game(w, 30), 150)
    wait("everyone sees everyone", lambda: all(status(w)["avatars"] == "3" for w in every), 30); print("    fps", [status(w)["fps"] for w in every], runner().get("freeMemory"))
    return more, every

def t_four():
    """Host and three guests."""
    # In a new world: with the flea market stall still open, customers buy the bags of this test.
    more, every = four_players()
    def agree(what, get, timeout=12):
        end = time.time() + timeout
        while True:
            v = [get(w) for w in every]
            if all(x == v[0] for x in v) or time.time() > end: break
            time.sleep(0.4)
        bad = next((x for x in v if x != v[0]), ""); check(all(x == v[0] for x in v), what, "\n".join(l[:240] for l in difflib.unified_diff(str(v[0]).split("\n"), str(bad).split("\n"), n=0, lineterm=""))); return v[0]
    agree("same objects for four players", objects); agree("same ownership", sections); m = sum(money(H))
    for w in every: cmd(w, "money 10")
    agree("same wallet", money); check(sum(money(H)) == m + 40, "every payment counted once", (m, money(H)))
    n = int(cmd(H, "quest labD 0"))
    for w in every: cmd(w, "quest labD 1")
    time.sleep(10); agree("same quest counter", lambda w: cmd(w, "quest labD 0").strip()); check(int(cmd(H, "quest labD 0")) == n + 4, "from all four", (n, cmd(H, "quest labD 0")))
    pos = status(H)["pos"].split()
    for i, w in enumerate(every[1:]): cmd(w, "tp %s %s %s 90 0" % (float(pos[0]) + 1 + i, float(pos[1]) + 0.1, pos[2]))
    cmd(H, "bag 1"); time.sleep(1.5); inbags = lambda o: sum(l.count('"name":') for l in o.split("\n") if "| Bag |" in l); a = inbags(objects(H))  # Items, because the game merges bags.
    for w in every: cmd(w, "take GarbageBag")
    time.sleep(2.5); o = agree("all four grab a bag: same view", objects); check(inbags(o) == a, "nothing in a bag doubled or lost", (a, inbags(o)))
    held = [w for w in every if "items" in cmd(w, "hands")]; check(len(held) == len(re.findall(r"\| Bag \| holder \d", o)), "each bag is in one hand", held)
    if len(held) and held[0] == H: check(all("renderers" in cmd(w, "held") for w in more), "the others see it", cmd("guest2", "held"))
    cmd("guest3", "tote new"); time.sleep(1.5); check("renderers" in cmd("guest2", "held"), "guests see what another guest holds", cmd("guest2", "held")); cmd("guest3", "tote drop"); time.sleep(1)
    for w in every: cmd(w, "drop")
    time.sleep(3); agree("all put down", objects)
    car = "ATV" if "ATV" in cmd(H, "cars") else cmd(H, "cars").split(" driver")[0]; cmd("guest2", "drive " + car); wait("guest2 drives, the others see it", lambda: all("driver 3" in cmd(w, "cars") or "driver 2" in cmd(w, "cars") for w in every), 10); cmd("guest3", "drive " + car); cmd(H, "drive " + car); time.sleep(1.5); check(all("riding nothing" not in cmd(w, "ride") for w in ("guest3", H)), "two passengers at once"); t = next((l for l in cmd(G, "seats").split("\n") if "driver" in l), ""); check(t.count(" passenger") == 2 and "outside" not in t, "the fourth player sees all three in the car", t); [cmd(w, "unride") for w in ("guest3", H)]; time.sleep(0.5); cmd("guest2", "exit"); time.sleep(2); agree("same vehicle condition", lambda w: cmd(w, "conditions"))
    cmd(H, "job newday"); time.sleep(3); m = sum(money(H)); r = cmd("guest3", "job start 1").strip(); time.sleep(4); s = agree("one guest takes a job, all four have it", lambda w: cmd(w, "job info")); check(r == "started" and "1 active 0+ 0+" in s, "with its loads", (r, s))
    for i, w in enumerate((G, "guest2")): cmd(w, "job use 1 %d" % i)
    time.sleep(2); [cmd(H, "job use 1 %d" % i) for i in (0, 1)]; time.sleep(1.5); s = agree("loaded and delivered for all four", lambda w: cmd(w, "job info")); pay = int(cmd("guest2", "job finish 1")); time.sleep(3); k = agree("same wallet after payment", money); check(pay > 0 and sum(k) in (m + pay, m + pay - RENT), "paid exactly once", (m, pay, k))
    cmd("guest2", "pocket add 0"); time.sleep(1.5); cmd("guest2", "leave"); time.sleep(2); check(status(H)["avatars"] == "2", "one leaves, the rest stay", status(H)["avatars"]); every.remove("guest2"); agree("and still agree", objects)
    cmd("guest2", "join %d guest2" % PORT); wait("guest2 is back", lambda: "Playing" in status("guest2", 30)["session"] and in_game("guest2", 30), 150); every.insert(2, "guest2"); agree("with the same world", objects); agree("and ownership", sections)
    for w in more: job("stop " + w)

def ads(w): return cmd(w, "market info")
def ad(w, id):
    """One ad as (state, fields)."""
    for l in ads(w).split("\n"):
        if '"id":"%s"' % id in l: j = json.loads(l[:l.rindex(" item ")]); return ["active", "sold", "shipped", "paid", "cancelled"][j["state"]], j
    return "gone", {}
def new_heavy(w):
    f = lambda: {l.split(" | ")[0] for l in objects(w).split("\n") if "| Heavy |" in l}
    a = f(); r = cmd(w, "buy furniture"); assert r.startswith("True"), r; time.sleep(2); return (f() - a).pop()
def state(w, id, want, what): 
    try: wait(what, lambda: ad(w, id)[0] == want, 10, 0.3); ok = True
    except AssertionError: ok = False
    check(ok, what, ad(w, id))

def t_market():
    """Ads for heavy items: placed, bought, shipped at the post office and paid, by different players."""
    cmd(G, "market unlock"); cmd(H, "money 3000"); time.sleep(1); beside(); check("open True" in ads(H), "a guest opens the market for everyone", ads(H)[:80])
    # The guest's ad, with a photo.
    k = new_heavy(G); time.sleep(1); a = cmd(G, "market ad %s 90" % k).strip(); check(len(a) == 32, "guest places an ad", a); s = same("both have the ad", ads); check(s.count('"id":"%s"' % a) == 1 and " item " + k in s, "once, for the right item", s)
    p = same("the photo is the same on both PCs", lambda w: cmd(w, "market photo " + a), 15); check("True" in p, "and can be shown", p); print("    photo", p.strip())
    # Offers.
    cmd(H, "market offer %s 70" % a); same("the offer reaches the guest", ads); cmd(G, "market reject " + a); s = same("guest refuses it", ads); check(not ad(H, a)[1]["offerActive"] and ad(H, a)[1]["offerBlockUntilAbsHour"] > 0, "the host knows", ad(H, a))
    cmd(H, "market offer %s 80" % a); time.sleep(1); cmd(H, "market accept " + a); cmd(G, "market accept " + a); state(H, a, "sold", "both accept: sold"); same("once, for both", ads); check(ad(G, a)[1]["soldPrice"] == 80, "for the offered price", ad(G, a))
    # Post office. The guest ships.
    m = money(H)[1]; at = cmd(G, "market zoneat").split(); home = status(G)["pos"].split(); cmd(G, "tp %s %s %s 0 0" % (at[0], float(at[1]) + 1, float(at[2]) - 3)); time.sleep(1.5); cmd(G, "market zone " + k); time.sleep(2.5)
    r = cmd(G, "market post").strip(); check(r == "sent 1", "guest hands it to the clerk", (r, objects(G)[-300:])); state(H, a, "shipped", "it is on its way for the host"); o = same("the item is gone for both", objects); check(k + " |" not in o, "really gone"); check(money(H)[1] == m, "nothing is paid yet", (m, money(H)))
    fee = ad(H, a)[1]["shipFee"]; cmd(H, "clock 13"); state(H, a, "paid", "delivered"); time.sleep(2); w = same("same wallet after payment", money); check(w[1] in (m + 80 - fee, m + 80 - fee - RENT), "paid exactly once, minus shipping", (m, fee, w)); time.sleep(3); check(money(H) == w, "and not again", money(H)); same("same ads afterwards", ads)
    cmd(G, "tp %s %s %s 0 0" % tuple(home[:3])); time.sleep(1)
    # The host's ad, cancelled by the guest. And the same ad changed by both at once.
    k = new_heavy(H); a = cmd(H, "market ad %s 5000" % k).strip(); time.sleep(1); same("the host's ad", ads); same("and its photo", lambda w: cmd(w, "market photo " + a), 15); check(ad(G, a)[0] == "active", "guest sees it")
    b = beside(); cmd(H, "market offer %s 60" % a); time.sleep(1); cmd(H, "market accept " + a); cmd(G, "market cancel " + a); time.sleep(2); s = same("host sells while the guest cancels: same ads", ads); print("    ended as", ad(H, a)[0]); check(ad(H, a)[0] in ("sold", "cancelled"), "with one outcome", ad(H, a))
    if ad(H, a)[0] == "sold": cmd(G, "market cancel " + a)
    state(H, a, "cancelled", "guest cancels the host's ad"); check(k + " |" in objects(H), "the item stays")
    # Joining late.
    a = cmd(H, "market ad %s 4000" % k).strip(); check(len(a) == 32, "it can be offered again", a); join(); s = same("a player who joins has the ads", ads); k = next(l.rsplit(" item ", 1)[1] for l in s.split("\n") if '"id":"%s"' % a in l).strip(); check(k + " | Heavy" in objects(G), "linked to the item", k); same("and the photo", lambda w: cmd(w, "market photo " + a), 15); cmd(G, "market cancel " + a); time.sleep(1); same("cancelled for both", ads); same("same objects", objects)

def t_pipe():
    """Steam takes 512 KB at a time and refuses the rest. In 1.3.0 what was refused was lost, and a joining player was put out."""
    expected.extend(["a test fault in", "bad message on link", "bad part"])
    def try_join():
        cmd(H, "leave"); cmd(G, "leave"); wait("guest at the main menu", lambda: status(G, 5)["scene"] == "MainMenu", 40)
        cmd(H, "host %d Boss" % PORT); cmd(G, "join %d Friend" % PORT); wait("guest in the world, or put out", lambda: "in the world" in newlog(), 120)
    log = os.path.join(LAB, H, "BepInEx", "LogOutput.log"); start = [0]
    def newlog(): return open(log, encoding="utf-8", errors="replace").read()[start[0]:]
    def mark(): start[0] = len(open(log, encoding="utf-8", errors="replace").read())
    cmd(H, "market unlock"); beside(); k = new_heavy(H); a = cmd(H, "market ad %s 4000" % k).strip(); check(len(a) == 32, "an ad", a); time.sleep(5)
    for w in (H, G): cmd(w, "pipe on")
    join(); time.sleep(5); print("    this world:", cmd(H, "pipe").strip())
    # A message whose first parts do not fit, while the last part does: the guest gets the end of it as if it were a message.
    for w in (H, G): cmd(w, "pipe forget 300")
    mark(); try_join(); time.sleep(4); check("Playing" in status(G)["session"], "a quiet start"); cmd(H, "bigsend 788"); time.sleep(3); s = status(G); print("    as in 1.3.0:", s["session"], s["scene"], "|", cmd(H, "pipe").strip()); check("Playing" not in s["session"], "without the fix the guest is put out, as testers reported", s["session"]); print("    the guest reads:", cmd(G, "notice").strip())
    check("Co-op stopped" in cmd(G, "notice"), "and is told so in the main menu", cmd(G, "notice"))
    for w in (H, G): cmd(w, "pipe on")
    join(); time.sleep(3); cmd(H, "bigsend 3000"); time.sleep(1); now = cmd(H, "pipe").strip(); print("    with the fix:", now); check("refused 0" not in now, "more than fits at once", now); same("money after it", money, 30); check("Playing" in status(G)["session"], "the guest stays", status(G)["session"])
    # Pictures of ads that a new player does not have. They go in pieces, so other news does not wait for them.
    b = new_heavy(H); a2 = cmd(H, "market ad %s 4000" % b).strip(); cmd(G, "leave"); time.sleep(1); f, was = cmd(H, "photo %s 6000" % a2).split(); f1 = ad(H, a)[1]["photoFile"]; print("    pictures of 6000 KB and %d KB" % (int(was) / 1024))
    for x in (f, f1): cmd(G, "photogone " + x)
    join(); worst = 0; seen = 0; end = time.time() + 90
    while time.time() < end:
        now = cmd(H, "pipe").strip(); busy = not now.endswith("photos 0"); seen += busy
        if seen and not busy: break
        cmd(H, "money 1"); want = money(H); t = time.time()
        while money(G) != want and time.time() - t < 20: time.sleep(0.05)
        worst = max(worst, time.time() - t); time.sleep(0.5)
    print("    slowest news %.1f s |" % worst, now); check(seen > 3 and worst < 1.5, "other news keeps coming while the pictures are on their way", (seen, worst)); check(not busy, "and they are all sent", now)
    for x in (a, a2): p = same("the picture arrived", lambda w: cmd(w, "market photo " + x), 15); check("True" in p, "and can be shown", p)
    join(); same("same objects", objects, 20); same("same ads", ads); same("same shared data", lambda w: cmd(w, "sections"), 15)
    c = cmd(G, "market ad %s 4000" % new_heavy(G)).strip(); same("a new ad by the guest", ads); p = same("its picture reaches the host in pieces", lambda w: cmd(w, "market photo " + c), 20); check("True" in p, "and can be shown", p); cmd(G, "market cancel " + c)
    for w in (H, G): cmd(w, "pipe off")
    # One part that goes wrong while telling a new player everything.
    for part in ("Vehicles", "Sorting"):
        cmd(H, "fail " + part); join(); time.sleep(5); check("Playing" in status(G)["session"] and "Playing" in status(H)["session"], "an error in %s does not end the session" % part, status(G)["session"]); same("the rest is shared", objects, 15)
        cmd(H, "fail"); time.sleep(1)
    for x in (a, a2): cmd(H, "market cancel " + x)
    join(); same("all fine afterwards", objects, 15)

def t_market2():
    """Ads for small items out of a tote, which are packed first."""
    cmd(H, "market unlock"); beside(); cmd(G, "tote new"); time.sleep(1.5); a = [cmd(G, "market small 21").strip() for _ in range(3)]; check(all(len(x) == 32 for x in a), "guest offers three items from the tote in hand", a); same("both have the ads", ads)
    time.sleep(8); check(all(ad(H, x)[0] == "active" for x in a), "the host does not close them while the guest holds the tote", [ad(H, x)[0] for x in a])
    for x in a: cmd(H, "market offer %s 20" % x)
    n = int(cmd(H, "quest pazarSatis 0")); on = cmd(G, "market counting").strip() == "True"; print("    quests are counting:", on)
    time.sleep(1); [cmd(G, "market accept " + x) for x in a]; [state(H, x, "sold", "sold") for x in a]
    time.sleep(4); same("same sales counter", lambda w: cmd(w, "quest pazarSatis 0").strip()); check(int(cmd(H, "quest pazarSatis 0")) == n + (3 if on else 0), "quests count each sale once", (n, cmd(H, "quest pazarSatis 0")))
    check(cmd(H, "market lost " + a[0]).strip() == "False", "the host knows it is not lost", cmd(H, "market lost " + a[0]))
    r = cmd(G, "market pack " + a[0]).strip(); check(r == "True", "guest packs one from the tote in hand", r); time.sleep(8); same("packed for both", ads); check(ad(H, a[0])[0] == "sold" and ad(H, a[0])[1]["paketlendi"], "and the ad stays open", ad(H, a[0]))
    cmd(G, "tote drop"); time.sleep(3); same("tote put down", objects); r = cmd(H, "market pack " + a[1]).strip(); check(r == "True", "host packs the second from the guest's tote", r); time.sleep(2.5); same("same ads", ads); o = same("same objects", objects); keys = [next((l.split(" | ")[0] for l in o.split("\n") if "PAKET|" + x in l), None) for x in a[:2]]; check(all(keys), "two parcels", keys)
    # Both parcels to the post office, shipped by the host, in one go.
    cmd(G, "drop"); cmd(H, "drop"); time.sleep(2.5); m = money(H)[1]; at = cmd(H, "market zoneat").split(); home = status(H)["pos"].split(); [cmd(w, "tp %s %s %s 0 0" % (at[0], float(at[1]) + 1, float(at[2]) - 3 - i)) for i, w in enumerate((H, G))]; time.sleep(1.5)
    [cmd(w, "market zone " + k) for w, k in zip((G, H), keys)]; time.sleep(3); r = cmd(H, "market post").strip(); check(r == "sent 2", "host ships both parcels, also the guest's", r); time.sleep(1); same("on their way for both", ads); o = same("parcels gone", objects); check("PAKET|" not in o, "for both", o[-300:])
    fee = sum(ad(H, x)[1]["shipFee"] for x in a[:2]); cmd(H, "clock 13"); [state(G, x, "paid", "delivered") for x in a[:2]]; time.sleep(2); w = same("same wallet", money); check(w[1] in (m + 40 - fee, m + 40 - fee - RENT), "both paid exactly once", (m, fee, w))
    [cmd(w, "tp %s %s %s 0 0" % (float(home[0]) + i, home[1], home[2])) for i, w in enumerate((H, G))]; time.sleep(1.5)
    # The third: packed, then cancelled. The parcel opens once.
    cmd(G, "market pack " + a[2]); time.sleep(2); cmd(G, "drop"); time.sleep(2); name = ad(H, a[2])[1]["itemName"]; inbags = lambda o: sum(l.count('"name":"%s"' % name) for l in o.split("\n") if "| Bag |" in l); bags = inbags(objects(H)); check("PAKET|" + a[2] in objects(H), "third parcel"); cmd(G, "market cancel " + a[2]); time.sleep(5); o = same("cancelled: the parcel opens", objects); check("PAKET|" not in o and inbags(o) == bags + 1, "the item is in a bag, once", (bags, inbags(o)))
    # An ad whose item is really gone is closed, by the host.
    cmd(G, "tote new"); time.sleep(1.5); x = cmd(G, "market small 21").strip(); time.sleep(1); same("a new ad", ads); cmd(G, "leave"); time.sleep(8); check(ad(H, x)[0] == "active", "guest left: the tote stays, and so does the ad", ad(H, x)); join(); same("same ads after rejoining", ads); cmd(G, "market cancel " + x); state(H, x, "cancelled", "and it can be cancelled")

def auc(w): return cmd(w, "auction info")
def auction(w): return json.loads(auc(w).split("\n")[0])
def until(what, f, t=15):
    try: wait(what, f, t, 0.3); check(True, what)
    except AssertionError: check(False, what, (auc(H)[:500], auc(G)[:500]))
def to_hour(h): c = float(status(H)["clock"].split()[1]); cmd(H, "clock %s" % (((h - c) % 24) or 0.01)); time.sleep(2)
def go(w, *far): p = cmd(w, "auction at " + " ".join(map(str, far))).split(); cmd(w, "tp %s %s %s 0 0" % tuple(p))

def t_auction():
    """The team wins a unit: joined and paid by a guest, loot for everyone."""
    cmd(H, "money 5000"); to_hour(10); cmd(G, "auction unlock"); until("a guest opens the auctions for everyone", lambda: auction(G)["unlocked"] and auction(H)["unlocked"])
    if auction(H)["phase"] != 0: cmd(H, "auction again")
    s = same("same listing", auc); a = auction(G); check(a["phase"] == 0 and a["items"] > 0, "with contents", s[:300]); check(cmd(H, "auction photos") == cmd(G, "auction photos") and cmd(G, "auction photos").startswith("3"), "photos on both PCs", cmd(G, "auction photos")); time.sleep(1); same("photos leave nothing behind", objects)
    r = cmd(G, "auction scan"); until("guest scans the code: both take part", lambda: auction(H)["registered"] and auction(G)["registered"])
    m = sum(money(H)); cmd(G, "auction bid 10"); until("guest's first bid starts it for both", lambda: auction(H)["phase"] == 1 and auction(G)["phase"] == 1); check(auction(H)["leading"] and auction(H)["by"] == 1, "the host knows who bid", auc(H)[:300]); cmd(H, "auction bots 100000")
    until("another bidder goes over it, for both", lambda: auction(H)["any"] and not auction(H)["leading"] and not auction(G)["leading"])
    b = auction(H)["bid"]; cmd(H, "auction bid 10"); cmd(G, "auction bid 10"); time.sleep(0.6); x = auction(H); check(x["bid"] < b + 60, "both bid at once: the team does not bid against itself", (b, x["bid"])); same("same price for both", lambda w: (lambda x: [x[k] for k in ("bid", "leading", "leader")])(auction(w)), 8)
    cmd(G, "auction auto 700"); until("guest's automatic bid works", lambda: auction(H)["auto"] == 700 and auction(G)["auto"] == 700 and auction(H)["bid"] > b); cmd(H, "auction bots 0"); cmd(G, "shot auction")
    until("won, for both", lambda: auction(H)["phase"] == 2 and auction(G)["phase"] == 2, 40); time.sleep(3); w = same("same wallet", money); paid = auction(H)["paidBid"]; check(paid > 0 and sum(w) in (m - paid, m - paid - RENT), "paid exactly once", (m, paid, w)); same("same auction record", auc)
    o = same("same loot for both", objects, 15); l = same("in both lists", lambda w: cmd(w, "auction loot"), 10); n = int(l.split()[1]); print("   ", l[:200]); check(n >= 3 and "auction:" in o, "with things in it", l)
    # The door.
    go(G, 2); time.sleep(1); check("True locked False" in cmd(G, "auction door"), "guest opens the door"); same("open for both", auc); check("locked True" not in cmd(H, "auction door"), "for the host too"); time.sleep(12); cmd(G, "shot loot")
    # Boxes open once.
    go(H); go(G, 1); time.sleep(1); k = cmd(G, "auction box 0 key").strip(); before = len(objects(H).split("\n")); cmd(G, "auction box 0"); cmd(H, "auction box 0"); time.sleep(6); o = same("both open the same box at once: same objects", objects, 15); check(k + " |" not in o, "the box is gone", k); print("    objects", before, len(o.split("\n")))
    check(len(o.split("\n")) < before + 16, "its contents came out once", (before, len(o.split("\n")))); same("same record of what came out", auc)
    # Carried out by a guest, kept in the save, and still there after rejoining.
    k = cmd(G, "auction thing").strip();  p = [l for l in objects(H).split("\n") if l.startswith(k + " |")][0].split(" | ")[3].split(); cmd(G, "tp %s %s %s 0 0" % (p[0], float(p[1]) + 0.3, p[2])); time.sleep(0.7)  # The game drops what is more than 5 m away.
    r = cmd(G, "auction hold " + k); time.sleep(1.5); ok = k + " | Heavy | holder 1" in objects(H)
    check(ok, "guest carries something out", r); go(G, 6); time.sleep(0.5); cmd(G, "drop"); time.sleep(3); o = same("put down outside: same place", objects); check(k + " | Heavy | holder -1" in o, "it is there")
    l = cmd(H, "auction loot").split(); s = cmd(H, "auction saved").split(); check(int(l[1]) == int(s[1]), "all loot is in the host's save", (l[:4], s)); keys = lambda w: sorted(re.findall(r'"key":"(auction:\d+)"', objects(w))); a = keys(H); join(); same("a player who joins gets the loot", objects, 15); check(keys(G) == a, "each piece once", (len(a), len(keys(G)))); same("and the auction", auc)

def t_auction2():
    """Emptying the unit, the next listing, and losing one."""
    cmd(H, "money 3000"); go(H, 10); go(G, 8); time.sleep(1)
    if auction(H)["phase"] == 2:
        cmd(H, "auction door"); cmd(H, "auction clear"); time.sleep(1.5); until("everything carried out: emptied for both", lambda: auction(H)["emptied"] and auction(G)["emptied"]); same("same objects", objects, 15)
        old = auction(H)["seed"]; p = cmd(G, "auction at").split(); cmd(G, "tp %s %s %s 0 0" % tuple(p)); time.sleep(1.5); d = auction(H)["depot"]; is_open = lambda w: [l for l in auc(w).split("\n")[1:] if l.endswith((" 2", " 3"))]; check(is_open(H), "the door is open", auc(H)[-300:]); cmd(H, "clock 24")
        until("next day: a new listing for both", lambda: auction(H)["seed"] != old and auction(G)["seed"] == auction(H)["seed"]); time.sleep(2); check(is_open(H) and is_open(G), "a guest inside is not locked in", (auc(H)[-300:])); same("same objects after the change", objects, 15)
        cmd(G, "tp %s %s %s 0 0" % tuple(status(H)["pos"].split()[:3])); go(G, 12) if auction(H)["depot"] == d else None; time.sleep(3); print("    doors open now", len(is_open(H))); same("same doors", auc)
    # The host's game lifts sunken things before a new listing, also those of a guest.
    beside(); k = new_bag(G); time.sleep(2); y = lambda w: float([l for l in objects(w).split("\n") if l.startswith(k + " |")][0].split(" | ")[3].split()[1]); cmd(H, "lift %s 0.6" % k); time.sleep(2.5); a, b = y(H), y(G); check(abs(a - b) < 0.3, "what the host's game lifts out of the floor stays there for both", (a, b))
    # A chest: one player looks at a time.
    f = lambda: {l.split(" | ")[0] for l in objects(H).split("\n") if '"key":"auction:2007"' in l}
    b = f(); r = cmd(G, "auction safe"); time.sleep(2); k = f() - b; check(len(k) == 1 and "True True" in r, "a guest's opened chest is there for both", (r, k)); k = (list(k) or [""])[0]; same("with the same contents", objects)
    cmd(G, "auction look " + k); until("guest looks inside", lambda: "True" in cmd(G, "auction looking")); cmd(H, "auction look " + k); time.sleep(1.5); check("False" in cmd(H, "auction looking"), "host cannot at the same time"); cmd(G, "closedig"); time.sleep(3); same("same contents afterwards", objects)
    cmd(H, "auction look " + k); until("then the host can", lambda: "True" in cmd(H, "auction looking")); cmd(H, "closedig"); time.sleep(2); same("and nothing changed", objects)
    to_hour(11); s = auction(H)
    if s["phase"] != 0: cmd(H, "auction again"); time.sleep(1)
    n = objects(H).count('"key":"auction:'); m = sum(money(H)); cmd(H, "auction scan"); until("host scans: guest takes part too", lambda: auction(G)["registered"]); cmd(H, "auction bid 10"); time.sleep(1); cmd(H, "auction bots 100000"); until("overbid", lambda: not auction(H)["leading"] and auction(H)["any"])
    until("lost, for both", lambda: auction(H)["phase"] == 3 and auction(G)["phase"] == 3, 60) if not cmd(H, "auction bots 0").startswith("x") else None; time.sleep(1); w = same("same wallet", money); check(sum(w) in (m, m - RENT), "nothing is paid", (m, w)); check(objects(H).count('"key":"auction:') == n, "and no loot appears"); same("same record", auc)

def together(text):
    """The same command on both copies at the same moment."""
    ts = [threading.Thread(target=cmd, args=(w, text)) for w in (H, G)]; [t.start() for t in ts]; [t.join() for t in ts]
def stall(w): return cmd(w, "stall info")
def sstate(w): return json.loads(stall(w).split("\n")[0])
def people(w): return [l for l in stall(w).split("\n")[1:] if l]
def someone(state, t=90, w=None):
    """Wait for a customer in this state, on the given copy; time runs faster on the host meanwhile."""
    cmd(H, "timescale 5"); end = time.time() + t; r = None
    while time.time() < end and not r: r = next((l for l in people(w or H) if " %s target" % state in l), None); time.sleep(0.4)
    cmd(H, "timescale 1"); return r
def inside(k): return next(l for l in objects(H).split("\n") if l.startswith(k + " |")).count('"name":')  # Things in a bag or tote.
def laid(w): return [l for l in objects(w).split("\n") if '"key":"stall:"' in l]

def t_stall():
    """The stall at the flea market: rented and filled by a guest, customers for everyone."""
    cmd(H, "money 500"); to_hour(9); cmd(H, "stall stop on"); [cmd(w, "stall open") for w in (H, G)]; until2("host has a permit, guest knows", lambda: sstate(G)["unlocked"])
    if sstate(H)["rentedDay"] == int(status(H)["clock"].split()[0]): cmd(H, "clock 24"); time.sleep(3); to_hour(9)
    m = sum(money(H)); r = cmd(G, "stall rent"); check(r.startswith("True"), "guest rents the stall", r); time.sleep(1.5); s = same("rented for both", lambda w: sstate(w)["rentedDay"]); w = same("same wallet", money); check(sum(w) == m - 30, "rent is paid once", (m, w)); check(cmd(H, "stall rent").startswith("False"), "host cannot rent it again")
    at = cmd(G, "stall at").split(); [cmd(w, "tp %s %s %s 0 0" % (at[0], at[1], float(at[2]) + i)) for i, w in enumerate((G, H))]; time.sleep(1.5)
    # Goods: a heavy thing, and two bags or totes laid out.
    cmd(G, "tote new"); time.sleep(1); cmd(G, "tote drop"); time.sleep(2); k = [l.split(" | ")[0] for l in objects(G).split("\n") if "| Tote |" in l][-1]; n = len(laid(H)); q = inside(k); cmd(G, "stall lay " + k); time.sleep(3); o = same("guest lays out a tote: same goods", objects, 12); check(q >= 3 and len(laid(H)) == n + q, "everything in it is on the stall", (n, q, len(laid(H)))); r = cmd(H, "stall saved"); check(int(r.split()[0]) == len(laid(H)), "all goods are in the host's save", (r, len(laid(H))))
    b = new_bag(H); n = len(laid(H)); q = inside(b); together("stall lay " + b); time.sleep(3); same("both lay out the same bag: same goods", objects, 12); check(q >= 2 and len(laid(H)) == n + q, "each thing once", (n, q, len(laid(H)))); t = same("same price tags", lambda w: cmd(w, "stall tags"), 12); print("    " + t.replace("\n", " / ")[:300])
    x = laid(H)[0].split(" | ")[0]; n = len(laid(H)); d = sstate(H)["sales"]; together("stall take " + x); time.sleep(3); same("both take the same thing back: same goods", objects, 12); d = sstate(H)["sales"] - d; check(len(laid(H)) == n - 1 - d, "it is taken once", (n, len(laid(H)), "sold meanwhile", d)); print("    sold meanwhile:", d); [cmd(w, "tote drop") for w in (H, G)]; [cmd(w, "drop") for w in (H, G)]; time.sleep(2)
    # Customers.
    for _ in range(3): cmd(H, "stall spawn")
    until2("customers appear for both", lambda: len(people(H)) == len(people(G)) >= 3); time.sleep(1); near = lambda: all(abs(float(a) - float(b)) <= 2 for x, y in zip(cmd(H, "stall places").split("\n"), cmd(G, "stall places").split("\n")) for a, b in zip(x.split()[1:4], y.split()[1:4])); until2("in the same places", near); p = [[" ".join(l.split()[5:]) for l in cmd(w, "stall places").split("\n")] for w in (H, G)]; check(p[0] == p[1], "and they look the same", p)
    c = someone("Awaiting"); check(c, "a customer waits at the stall", stall(H)[-600:])
    if not c: return
    time.sleep(1); same("both see who wants what", lambda w: people(w), 6); cmd(G, "stall talk"); until2("guest haggles", lambda: cmd(G, "stall talking").startswith("True") and " Talking target" in stall(H)); cmd(G, "shot haggle"); cmd(H, "stall talk"); time.sleep(0.7); check(cmd(H, "stall talking").startswith("False"), "host cannot haggle with the same customer")
    f = lambda w: next((l for l in people(w) if " Talking " in l), ""); offer = lambda l: int(l.split(" offer ")[1].split()[0]); a = offer(f(H)); cmd(H, "timescale 12"); time.sleep(14); cmd(H, "timescale 1"); check(" Talking " in stall(H), "the customer keeps waiting while a guest haggles", stall(H)[-500:])
    cmd(G, "stall ask"); time.sleep(1.2); l = same("guest asks for more: same offer", f, 5)
    if " Talking " in l:
        b = offer(l); m = sum(money(H)); sales = sstate(H)["sales"]; extra = int(l.split(" extra ")[1].split()[0]); check(b >= a, "not lower than before", (a, b)); cmd(G, "stall accept"); time.sleep(2.5); w = same("sold: same wallet", money); s = sstate(H); check(s["sales"] == sales + 1 + extra and sum(w) - m == sum(s["soldPrices"][sales:]), "paid exactly once", (m, w, s["soldPrices"])); check(s["soldPrices"][sales] == b, "for the price the guest saw", (b, s["soldPrices"])); same("the goods are gone for both", objects, 12); check(cmd(G, "stall talking").startswith("False"), "the haggle screen closes", cmd(G, "stall talking"))
    same("same sales figures", lambda w: [sstate(w)[k] for k in ("sales", "revenue", "soldPrices")], 6)

def t_stall2():
    """Haggling by both, walking away, joining and leaving halfway, closing the stall."""
    if not sstate(H)["rentedDay"] == int(status(H)["clock"].split()[0]): return check(False, "needs the stall test before it")
    at = cmd(H, "stall at").split(); cmd(H, "tp %s %s %s 0 0" % tuple(at)); cmd(H, "tote new"); time.sleep(1); cmd(H, "tote drop"); time.sleep(1.5); k = [l.split(" | ")[0] for l in objects(H).split("\n") if "| Tote |" in l][-1]; cmd(H, "stall lay " + k); time.sleep(2)
    for _ in range(3): cmd(H, "stall spawn")
    join(); cmd(G, "stall open"); same("a player who joins sees the stall", stall, 12); same("and the goods", objects, 12)
    if not someone("Awaiting", w=G): return check(False, "a customer waits", stall(H)[-600:])
    cmd(G, "stall talk"); time.sleep(1.2); cmd(G, "stall walkaway"); until2("guest walks away: the customer waits again", lambda: " Awaiting " in stall(H)); time.sleep(1); cmd(H, "stall talk"); until2("then the host can haggle", lambda: cmd(H, "stall talking").startswith("True")); n = sstate(H)["sales"]; m = sum(money(H)); l = next(l for l in people(H) if " Talking " in l); o = int(l.split(" offer ")[1].split()[0]); cmd(H, "stall counter %d" % (o + 1)); time.sleep(1.5); same("same state after a counter-offer", stall, 8); print("   ", (people(H) or ["-"])[0][:160])
    if cmd(H, "stall talking").startswith("True"): cmd(H, "stall decline"); time.sleep(1.5)
    same("same wallet", money); s = sstate(H); check(sum(money(H)) - m == sum(s["soldPrices"][n:]), "sales and money agree", (m, money(H), s["soldPrices"][n:]))
    cmd(H, "tote new"); time.sleep(1); cmd(H, "tote drop"); time.sleep(1.5); k = [l.split(" | ")[0] for l in objects(H).split("\n") if "| Tote |" in l][-1]; cmd(H, "stall lay " + k); [cmd(H, "stall spawn") for _ in range(2)]
    c = someone("Awaiting", 60, G); check(c, "another customer waits", stall(H)[-600:])
    if c:
        cmd(G, "stall talk"); time.sleep(1.2); l = next((l for l in people(H) if " Talking " in l), None)
        if l: o = int(l.split(" list ")[1].split()[0]); m = sum(money(H)); n = sstate(H)["sales"]; cmd(G, "stall counter %d" % o); time.sleep(1.5); same("guest names a price: same state", stall, 8); w = same("same wallet", money); check(sum(w) - m == sum(sstate(H)["soldPrices"][n:]), "and money", (m, w));
        # Leave in the middle of a talk.
        if cmd(G, "stall talking").startswith("False"): cmd(H, "tote new"); time.sleep(1); cmd(H, "tote drop"); time.sleep(1.5); k = [l.split(" | ")[0] for l in objects(H).split("\n") if "| Tote |" in l][-1]; cmd(H, "stall lay " + k); [cmd(H, "stall spawn") for _ in range(3)]
        c = someone("Awaiting", 40, G) if cmd(G, "stall talking").startswith("False") else True; check(c, "one to walk away from", stall(H)[-600:])
        if c is not True: cmd(G, "stall talk"); time.sleep(1.2)
        check(" Talking " in stall(H), "guest is talking"); cmd(G, "leave"); time.sleep(2); check(" Talking " not in stall(H), "guest leaves: the customer is free again", stall(H)[-400:]); join(); cmd(G, "stall open"); time.sleep(1)
    cmd(G, "stall close"); until2("guest closes the stall for both", lambda: sstate(H)["closedDay"] == sstate(G)["closedDay"] == sstate(H)["rentedDay"]); time.sleep(1); check(cmd(H, "stall summary").strip() == cmd(G, "stall summary").strip() == "True", "both see the summary of the day", (cmd(H, "stall summary"), cmd(G, "stall summary"))); cmd(G, "shot summary"); time.sleep(0.5); [cmd(w, "stall summary close") for w in (H, G)]; same("no goods for sale", lambda w: cmd(w, "stall tags")); check(cmd(H, "stall tags").strip() == "", "none", cmd(H, "stall tags"))
    r = cmd(G, "stall reopen"); check("True" in r, "guest opens it again", r); until2("open for both", lambda: sstate(H)["closedDay"] == sstate(G)["closedDay"] == -1); same("same price tags", lambda w: cmd(w, "stall tags"), 8); cmd(H, "stall stop off"); same("same objects at the end", objects, 12)
    at = cmd(H, "stall at front").split(); [cmd(w, "tp %s %s %s 0 0" % (float(at[0]) + 2 + i, at[1], float(at[2]) + 8)) for i, w in enumerate((H, G))]; time.sleep(1)  # In the stall a bag would be laid out instead of picked up.

def until2(what, f, t=15):
    try: wait(what, f, t, 0.3); check(True, what)
    except AssertionError: check(False, what, (stall(H)[-700:], stall(G)[-700:]))

def deals(w): return cmd(w, "neighbour info")
def deal(w, id): return next((json.loads(l) for l in deals(w).split("\n") if l.startswith("{") and '"id":"%s"' % id in l), {})
def sellers(w): return [l for l in deals(w).split("\n") if l.startswith("seller ")]
def until4(what, f, t=12):
    try: wait(what, f, t, 0.3); check(True, what)
    except AssertionError: check(False, what, (deals(H), deals(G)))
def heavies(w): return {l.split(" | ")[0]: l for l in objects(w).split("\n") if "| Heavy |" in l}

def t_neighbours():
    """Things for sale by townspeople, on the phone: haggled over, agreed and paid by different players."""
    cmd(H, "card 3000"); time.sleep(2); d = same("same ads for both", deals); a = [json.loads(l)["id"] for l in d.split("\n") if l.startswith("{") and json.loads(l)["durum"] == 0]; check(len(a) >= 5, "there are ads", d)
    # Haggling, by turns and at the same time.
    p = deal(H, a[0])["istenen"]; cmd(G, "neighbour offer %s %d" % (a[0], max(1, p // 3))); time.sleep(1.5); same("guest haggles", deals); x = deal(H, a[0]); check(x["durum"] == 1 and x["karsi"] > 0, "the host sees the answer", x)
    cmd(H, "neighbour offer %s %d" % (a[0], x["karsi"])); time.sleep(1.5); same("host goes on with it", deals); check(deal(G, a[0])["durum"] == 2 and deal(G, a[0])["anlasilan"] == x["karsi"], "and agrees on the seller's price", deal(G, a[0]))
    q = deal(H, a[1]); ts = [threading.Thread(target=cmd, args=(w, "neighbour offer %s %d" % (a[1], max(1, q["istenen"] // 3 + i)))) for i, w in enumerate((H, G))]; [t.start() for t in ts]; [t.join() for t in ts]; time.sleep(2); same("both haggle over the same ad at once: one outcome", deals)
    # The seller.
    until4("the seller waits in town, for both at the same spot", lambda: len(sellers(H)) == 1 and sellers(H) == sellers(G) and "thing True" in sellers(H)[0]); at = cmd(G, "neighbour at " + a[0]).split(); home = status(H)["pos"].split()
    for i, w in enumerate((H, G)): cmd(w, "tp %s %s %s 0 0" % (float(at[0]) + 1.2 * (1 - 2 * i), at[1], float(at[2]) + 1))
    time.sleep(1); before = heavies(H); m = sum(money(H)); price = deal(H, a[0])["anlasilan"]
    r = [None, None]; ts = [threading.Thread(target=lambda i=i, w=w: r.__setitem__(i, cmd(w, "neighbour pay " + a[0]))) for i, w in enumerate((H, G))]; [t.start() for t in ts]; [t.join() for t in ts]; time.sleep(3)
    w = same("both pay at once: same wallet", money); check(sum(w) in (m - price, m - price - RENT), "paid once", (m, price, w)); same("the ad is done", deals); check(deal(H, a[0])["durum"] == 3, "sold", deal(H, a[0])); check(all("finished True thing False" in s for w in (H, G) for s in sellers(w)), "the seller has nothing left, for both", (sellers(H), sellers(G)))
    o = same("same objects", objects); new = set(heavies(H)) - set(before); check(len(new) == 1, "the thing is there once", [heavies(H)[k] for k in new])
    # A guest talks to the seller like a player does.
    cmd(H, "neighbour accept " + a[2]); until4("host agrees on another: a seller for both", lambda: cmd(H, "neighbour at " + a[2]) == cmd(G, "neighbour at " + a[2]) != "nobody"); at = cmd(G, "neighbour at " + a[2]).split(); cmd(G, "tp %s %s %s 0 0" % (float(at[0]) + 1.2, at[1], float(at[2]) + 1)); time.sleep(1)
    before = heavies(H); m = sum(money(H)); price = deal(H, a[2])["anlasilan"]; r = cmd(G, "neighbour talk " + a[2]).strip(); check(r == "True", "guest talks to the seller", r); until4("and pays after the talk", lambda: deal(H, a[2])["durum"] == 3, 30); time.sleep(2); w = same("same wallet", money); check(sum(w) in (m - price, m - price - RENT), "paid once", (m, price, w)); same("same objects", objects); new = set(heavies(H)) - set(before); check(len(new) == 1, "the guest's thing is there for the host", new)
    k = new.pop(); cmd(H, "tp %s %s %s 0 0" % (float(at[0]) + 1.5, at[1], float(at[2]) + 1)); time.sleep(1); r = cmd(H, "auction hold " + k).strip(); time.sleep(2); check(r == "True", "and the host can pick it up", r); same("same objects", objects); cmd(H, "drop"); time.sleep(2)
    # Called off.
    cmd(G, "neighbour accept " + a[3]); until4("guest agrees on a third", lambda: cmd(H, "neighbour at " + a[3]) == cmd(G, "neighbour at " + a[3]) != "nobody"); m = money(H); cmd(H, "neighbour cancel " + a[3]); until4("host calls it off: the seller leaves, for both", lambda: cmd(H, "neighbour at " + a[3]).strip() == cmd(G, "neighbour at " + a[3]).strip() == "nobody"); same("same ads", deals)
    # Joining, and the next day.
    cmd(H, "neighbour accept " + a[4]); time.sleep(3); join(); until4("a player who joins finds the same seller", lambda: len(sellers(H)) >= 1 and [s for s in sellers(H) if a[4] in s] == [s for s in sellers(G) if a[4] in s] != []); check([l for l in deals(H).split("\n") if l[0] == "{"] == [l for l in deals(G).split("\n") if l[0] == "{"], "and the same ads", (deals(H), deals(G)))
    old = set(json.loads(l)["id"] for l in deals(H).split("\n") if l[0] == "{"); c = float(status(H)["clock"].split()[1]); cmd(H, "clock %s" % (24 - c + 0.5)); time.sleep(3); d = same("a new day: same new ads", deals); fresh = set(json.loads(l)["id"] for l in d.split("\n") if l[0] == "{"); check(len(fresh - old) >= 3 and a[4] in fresh, "new ones, and the deal stays", (old, fresh))
    cmd(G, "neighbour cancel " + a[4]); time.sleep(2); same("same at the end", deals); [cmd(w, "tp %s %s %s 0 0" % (float(home[0]) + i, home[1], home[2])) for i, w in enumerate((H, G))]; time.sleep(1.5)

def opened(w): return cmd(w, "door open").strip()
def shape(w, k): return abs(float(cmd(w, "door shape " + k)))
def until5(what, f, t=8):
    try: wait(what, f, t, 0.3); check(True, what)
    except AssertionError: check(False, what, (opened(H), opened(G)))

def t_doors():
    """Doors: what one player opens or closes, the other sees."""
    ks = same("same doors on both PCs", lambda w: cmd(w, "door keys")).split("\n"); check(ks[0] == "double 0", "every door has its own name", ks[0]); ks = ks[1:]; kinds = {}
    for k in ks: kinds.setdefault(k.split()[0], []).append(k)
    print("   ", {n: len(l) for n, l in kinds.items()}); to_hour(12); cmd(H, "money 500")
    free = lambda kind, auto: next((k for k in kinds.get(kind, []) if cmd(H, "door locked " + k).strip() == cmd(G, "door locked " + k).strip() == "False" and (float(cmd(H, "door auto " + k)) > 0) == auto), None)
    home = status(H)["pos"].split(); used_doors = []
    for kind in ("house", "slide", "motel"):
        for auto in (False, True):
            k = free(kind, auto); name = kind + (" door that closes by itself" if auto else " door")
            if not k: print("    no unlocked", name); continue
            used_doors.append(k); p = cmd(G, "door at " + k).split(); cmd(G, "tp %s %s %s 0 0" % (float(p[0]) + 1.2, float(p[1]) + 0.2, float(p[2]) + 1.2)); time.sleep(0.7)
            for w, o in ((G, H), (H, G)):
                if k in opened(H): time.sleep(1)
                cmd(w, "door use " + k); until5("%s: %s opens it for both" % (name, w), lambda: shape(H, k) > 0.5 and shape(H, k) == shape(G, k)); check(opened(H) == opened(G) or k in opened(H) and k in opened(G), "same side", (opened(H), opened(G)))
                if auto and kind != "slide" and w == G: time.sleep(9); check(shape(H, k) > 0.5 and shape(G, k) > 0.5, "it stays open for both while the guest stands there", (shape(H, k), shape(G, k)))
                if auto and w == H: cmd(G, "tp %s %s %s 0 0" % tuple(home[:3])); until5("nobody near: it closes for both", lambda: shape(H, k) == shape(G, k) == 0, 25)
                else: cmd(o, "door use " + k); until5("%s closes it for both" % o, lambda: shape(H, k) == shape(G, k) == 0)
    left = [k for k in used_doors if k in opened(H) + opened(G)]; check(not left, "all closed again", left)

def t_doors2():
    """Doors used by both at once, locked ones, the storage unit, and joining."""
    ks = cmd(H, "door keys").split("\n")[1:]; kinds = {}; used_doors = []; home = status(H)["pos"].split(); to_hour(12); cmd(H, "money 500")
    for k in ks: kinds.setdefault(k.split()[0], []).append(k)
    free = lambda kind, auto: next((k for k in kinds.get(kind, []) if cmd(H, "door locked " + k).strip() == cmd(G, "door locked " + k).strip() == "False" and (float(cmd(H, "door auto " + k)) > 0) == auto), None)
    n = 0
    for k in kinds.get("slide", [])[:5 if "lag10" in sys.argv else 99]:  # Every sliding door by itself: only this one may move.
        if cmd(H, "door locked " + k).strip() == "True": continue
        cmd(G, "door use " + k); time.sleep(0.6); ok = k in opened(H) and len(opened(H).split("\n")) == len(opened(G).split("\n")); n += 1
        cmd(G, "door use " + k); time.sleep(0.4)
        if not ok: check(False, "sliding door " + k, (opened(H), opened(G)))
    print("    sliding doors tried:", n, "of", len(kinds.get("slide", [])))
    # At the same moment, many times.
    k = free("house", False) or free("house", True)
    for i in range(6): ts = [threading.Thread(target=cmd, args=(w, "door use " + k)) for w in (H, G)]; [t.start() for t in ts]; [t.join() for t in ts]; time.sleep(1.2)
    time.sleep(1); check((k in opened(H)) == (k in opened(G)) and shape(H, k) == shape(G, k), "both use it at once, six times: the same in the end", (shape(H, k), shape(G, k)))
    if k in opened(H): cmd(H, "door use " + k)
    # Locked ones.
    k = next(k for k in kinds["house"] if cmd(G, "door locked " + k).strip() == "True"); cmd(G, "door use " + k); time.sleep(1.5); check(k not in opened(H) + opened(G), "a locked door stays shut for both", k)
    # The gate that opens by itself. Only the guest is near.
    g = cmd(H, "door gate").split()
    if len(g) == 4: check(g[3] == "False", "the automatic gate is shut", g); cmd(G, "tp %s %s %s 0 0" % (g[0], float(g[1]) - 1.5, g[2])); until5("it opens for both when the guest comes near", lambda: cmd(H, "door gate").split()[3] == cmd(G, "door gate").split()[3] == "True", 12); cmd(G, "tp %s %s %s 0 0" % tuple(home[:3])); until5("and shuts for both", lambda: cmd(H, "door gate").split()[3] == cmd(G, "door gate").split()[3] == "False", 12)
    # Gates for cars. The guest drives, the host is far away. Traffic can open the first one too, so the host's is only looked at while the guest is there.
    g = cmd(H, "door cargates").split(); ids = lambda: {l.split(" driver")[0] for l in cmd(G, "cars").split("\n")}; before = ids(); cmd(H, "money 200000"); time.sleep(1); b = cmd(G, "buy truck"); time.sleep(5); car = next(iter(ids() - before), None) or "ATV"; print("   ", b.strip()); cmd(G, "drive " + car); time.sleep(2); r = "driver 1" in cmd(H, "cars")
    if r:
        for i, name in ((0, "the gate for cars"), (4, "the workshop's roller door")):
            cmd(G, "driveto %s %s %s" % (g[i], float(g[i + 1]) + 1, g[i + 2])); until5(name + " opens for the guest's car, for the host too", lambda: cmd(H, "door cargates").split()[i + 3] == cmd(G, "door cargates").split()[i + 3] == "True", 6)
        cmd(G, "driveto %s %s %s" % (home[0], float(home[1]) + 1, float(home[2]) + 6)); until5("the workshop's roller door shuts again for both", lambda: cmd(H, "door cargates").split()[7] == cmd(G, "door cargates").split()[7] == "False", 15); cmd(G, "exit"); time.sleep(1); cmd(G, "tp %s %s %s 0 0" % tuple(home[:3]))
    else: check(False, "guest gets into a car", (car, r))
    # The rented storage unit.
    for k in kinds.get("roller", [])[:1]:
        if cmd(H, "read OyuncuDeposu IsOwned").strip() != "True": cmd(G, "door use " + k); time.sleep(1); check(shape(H, k) == shape(G, k) == 0, "the storage unit is locked before it is rented"); r = cmd(G, "door rent").strip(); check(r.startswith("True"), "guest rents the storage unit", r); time.sleep(5)
        cmd(G, "door use " + k); until5("guest opens the roller door for both", lambda: shape(H, k) == shape(G, k) == 1); cmd(H, "door use " + k); until5("host closes it for both", lambda: shape(H, k) == shape(G, k) == 0); time.sleep(1); check(shape(H, k) == shape(G, k) == 0, "and it stays closed")
        cmd(H, "door use " + k); time.sleep(4)
    # Joining.
    k2 = free("house", False)
    if k2: cmd(H, "door use " + k2)
    time.sleep(1); join(); time.sleep(4); check(k2 is None or k2 in opened(G) and shape(H, k2) == shape(G, k2), "a player who joins finds the door open", (opened(H), opened(G))); check(all(shape(H, k) == shape(G, k) == 1 for k in kinds.get("roller", [])[:1]), "and the roller door", opened(G))
    for k in kinds.get("roller", [])[:1] + ([k2] if k2 else []): cmd(G, "door use " + k)
    time.sleep(4.5); left = [k for k in used_doors + kinds.get("roller", []) if k in opened(H) + opened(G)]; check(not left, "everything closed again", left)

def t_seat():
    """The others know where the driver of a bought car is, and what a driver carries stays behind there."""
    ids = lambda: {l.split(" driver")[0] for l in cmd(G, "cars").split("\n")}; before = ids(); cmd(H, "money 200000"); time.sleep(1); b = cmd(G, "buy truck"); time.sleep(5); new = ids() - before; check(b.startswith("True") and len(new) == 1, "guest buys a car", b)
    if len(new) != 1: return
    car = new.pop(); p = status(H)["pos"].split(); cmd(G, "drive " + car); wait("guest drives", lambda: "driver 1" in cmd(H, "cars"), 10); cmd(G, "driveto %s %s %s" % (float(p[0]) + 12, float(p[1]) + 1, p[2])); time.sleep(3)
    at = lambda: [float(x) for x in re.search(r"\((.*?)\)", next(l for l in cmd(H, "cars").split("\n") if l.startswith(car))).group(1).split(",")]; you = [float(x) for x in status(H)["remote1"].split()[1:4]]; c = at(); check(max(abs(a - b) for a, b in zip(you, c)) < 3, "the host knows where the driver is", (you, c))
    drops = lambda: {l.split(" | ")[0]: [float(x) for x in l.split(" | ")[3].split()] for l in objects(H).split("\n") if "| Pocket |" in l}; old = drops(); cmd(G, "pocket add 0"); time.sleep(2.5); c = at(); cmd(G, "leave"); time.sleep(4); left = {k: v for k, v in drops().items() if k not in old}; check(len(left) == 1, "guest leaves while driving: what was in the pocket stays", left)
    if left: v = next(iter(left.values())); check(abs(v[0] - c[0]) < 6 and abs(v[2] - c[2]) < 6 and abs(v[1] - c[1]) < 3, "next to the car", (v, c))
    join(); same("same objects after coming back", objects)

def chan(w): return cmd(w, "stream info")
def cj(w): return json.loads(chan(w).split("\n")[0])
def streamer(w): return chan(w).split("streamer ")[1].strip()
def until6(what, f, t=8):
    try: wait(what, f, t, 0.3); check(True, what)
    except AssertionError: check(False, what, (chan(H), chan(G), cmd(H, "stream live"), cmd(G, "stream live")))
def go_live(w): cmd(w, "stream start"); time.sleep(2); return cmd(w, "stream live").startswith("True")
def end_live(w): cmd(w, "stream stop"); time.sleep(1.5); cmd(w, "stream closesummary")

def t_stream():
    """One Twixel channel: one streams, all share the income."""
    cmd(H, "money 5000"); time.sleep(1); beside()
    if not cj(H)["camOwned"]: r = cmd(G, "buy camera"); check(r.startswith("True"), "guest buys the camera", r)
    if not cj(H)["channelName"]: r = cmd(H, "stream account LabTV"); check(r.startswith("True"), "host opens the channel", r)
    until6("both have the camera and the channel", lambda: chan(H) == chan(G) and cj(G)["camOwned"] and cj(G)["channelName"] == "LabTV")
    # One at a time.
    check(go_live(G), "guest goes live", cmd(G, "stream live")); until6("the host knows who", lambda: streamer(H) == streamer(G) == "1"); r = cmd(H, "stream start"); check(r.startswith("False") and "Friend is using the camera" in r, "host cannot stream as well", r); check(cmd(H, "stream live").startswith("False"), "and does not")
    # Income is for everyone, at once from both sides.
    b = cj(H)["balance"]; cmd(G, "stream donate 60"); until6("a donation reaches the host's balance", lambda: cj(H)["balance"] == cj(G)["balance"] >= b + 60)
    if not cj(H)["micOwned"]: m = money(H)[0]; r = cmd(H, "buy mic").strip(); time.sleep(2); check(r.startswith("True") and cj(G)["micOwned"], "host buys a microphone meanwhile", (r, cj(G)))
    check(cmd(G, "stream live").startswith("True"), "and the stream goes on", cmd(G, "stream live"))
    whole = lambda: money(H)[1] + cj(H)["balance"]
    before = whole(), cj(H)["totalEarned"]; ts = [threading.Thread(target=lambda: [cmd(G, "stream donate 7") for _ in range(6)]), threading.Thread(target=lambda: (time.sleep(0.15), cmd(H, "stream cash")))]; [t.start() for t in ts]; [t.join() for t in ts]; time.sleep(2); same("host cashes while donations come in: same channel", chan); same("same wallet", money)
    d = cj(H)["totalEarned"] - before[1]; check(d >= 42 and whole() in (before[0] + d, before[0] + d - RENT), "nothing lost or paid twice", (before, d, whole()))
    cmd(G, "stream donate 80"); time.sleep(4); t0 = whole(), cj(H)["totalEarned"]; ts = [threading.Thread(target=cmd, args=(w, "stream cash")) for w in (H, G)]; [t.start() for t in ts]; [t.join() for t in ts]; time.sleep(3); same("both cash at once: same wallet", money); d = cj(H)["totalEarned"] - t0[1]; check(whole() in (t0[0] + d, t0[0] + d - RENT) and cj(H)["balance"] < 50, "paid once", (t0, d, whole(), cj(H)["balance"]))
    # What the friend does counts.
    hype = lambda: float(cmd(G, "stream live").split("hype ")[1].split()[0]); cmd(G, "stream hype 20"); cmd(H, "stream event sold"); time.sleep(1); check(hype() > 0.24, "a sale by the host excites the viewers", hype())
    cmd(G, "stream hype 20"); cmd(H, "stream event dig 2"); time.sleep(1); check(hype() > 0.33, "a find by a friend nearby too", hype()); p = status(H)["pos"].split(); cmd(H, "tp %s %s %s 0 0" % (float(p[0]) + 40, float(p[1]) + 1, p[2])); time.sleep(1); cmd(G, "stream hype 20"); cmd(H, "stream event dig 2"); time.sleep(1); check(hype() < 0.33, "but not from far away", hype()); cmd(H, "tp %s %s %s 0 0" % tuple(p[:3]))
    # The end, and the other's turn.
    end_live(G); until6("guest stops: the camera is free for both", lambda: streamer(H) == streamer(G) == "-1"); same("same channel afterwards", chan); check(cj(H)["totalStreams"] >= 1, "the stream is counted", cj(H)); bat = [float(cmd(w, "stream live").split("battery ")[1].split()[0]) for w in (H, G)]; check(abs(bat[0] - bat[1]) < 0.05, "the same battery", bat)
    check(go_live(H), "now the host can stream", cmd(H, "stream live")); join(); until6("a player who joins knows that", lambda: streamer(G) == "0"); r = cmd(G, "stream start"); check(r.startswith("False") and "using the camera" in r, "and cannot stream as well", r); cmd(H, "stream donate 9"); until6("and shares the income", lambda: cj(H)["balance"] == cj(G)["balance"]); end_live(H); time.sleep(1)
    check(go_live(G), "guest streams again", cmd(G, "stream live")); cmd(G, "stream donate 11"); time.sleep(1.5); b = cj(H)["balance"]; cmd(G, "leave"); time.sleep(3); check(streamer(H) == "-1" and cj(H)["balance"] == b, "guest drops out while live: the camera is free, the income stays", (streamer(H), b, cj(H)["balance"])); check(go_live(H), "and the host can stream", cmd(H, "stream live")); end_live(H); join(); same("same channel at the end", chan)

def screen(w, t): return cmd(w, "counter isopen " + t).strip()
def until7(what, f, t=8):
    try: wait(what, f, t, 0.3); check(True, what)
    except AssertionError: check(False, what, (cmd(H, "counter holding"), cmd(G, "counter holding")))
def one_at_a_time(name, use, ui):
    """The guest opens a screen, the host cannot until the guest is done."""
    cmd(G, "counter use " + use); until7(name + ": guest opens it", lambda: screen(G, ui) == "True", 5); cmd(H, "counter use " + use); time.sleep(1); check(screen(H, ui) == "False", name + ": the host has to wait", screen(H, ui))
    cmd(G, "counter close " + ui); time.sleep(1.8); cmd(H, "counter use " + use); until7(name + ": then the host can", lambda: screen(H, ui) == "True", 5); cmd(H, "counter close " + ui); time.sleep(1.5)

def t_counters():
    """Pawn shop and repair shop: one player at a time, and nothing is sold or repaired twice."""
    to_hour(12); cmd(H, "money 3000"); time.sleep(1); home = status(H)["pos"].split(); p = cmd(H, "counter at PawnAlimNoktasi").split()
    for i, w in enumerate((H, G)): cmd(w, "tp %s %s %s 0 0" % (float(p[0]) + i * 0.8, p[1], p[2]))
    time.sleep(1.5); one_at_a_time("pawn shop", "PawnAlimNoktasi", "ElektronikAlimEkrani")
    # The host takes a bag off the pile while the guest looks at the list.
    old = {l.split(" | ")[0] for l in objects(H).split("\n") if "| Bag |" in l}; cmd(G, "counter goods 0"); cmd(G, "walk 0 1"); time.sleep(0.5); cmd(H, "counter goods 3"); time.sleep(2.5); bags = [l.split(" | ")[0] for l in objects(H).split("\n") if "| Bag |" in l and l.split(" | ")[0] not in old]; left = lambda: sum(inside(k) for k in bags if k + " |" in objects(H)); n0 = left()
    cmd(G, "counter use PawnAlimNoktasi"); until7("guest looks at the list", lambda: screen(G, "ElektronikAlimEkrani") == "True", 5); l = [x for x in cmd(G, "counter list ElektronikAlimEkrani").strip().split("\n") if x]; print("   ", l, bags); m = money(H)[0]
    cmd(H, "take GarbageBag"); time.sleep(1.5); mine = next((x for x in objects(H).split("\n") if "| Bag | holder 0" in x), ""); keep = inside(mine.split(" | ")[0]) if mine else 0; check(mine and len(l) == n0, "host takes a bag from the list", (mine[:200], len(l), n0))
    r = int(cmd(G, "counter sell ElektronikAlimEkrani")); time.sleep(2); cmd(G, "counter close ElektronikAlimEkrani"); same("same wallet after selling", money); same("same objects", objects); price = {x.rsplit(" ", 2)[0]: int(x.rsplit(" ", 2)[1]) for x in l}; kept = [n for n in price if '"name":"%s"' % n in mine]; want = sum(v for n, v in price.items() if n not in kept)
    check(money(H)[0] in (m + r, m + r - RENT) and r == want and left() == keep, "paid for what was still there, and only that", (r, want, kept, left(), keep, m, money(H))); cmd(H, "drop"); time.sleep(2)
    # Repair.
    p = cmd(H, "counter shopat").split()
    for i, w in enumerate((H, G)): cmd(w, "tp %s %s %s 0 0" % (float(p[0]) + i, p[1], p[2]))
    time.sleep(1.5); old = set(heavies(H)); r = cmd(H, "counter broken"); time.sleep(2.5); k = (set(heavies(H)) - old).pop(); print("   ", r.strip()); one_at_a_time("repair shop", "TamirAtolyesi", "TamirEkrani")
    cost = int(r.rsplit(" ", 1)[1]); m = money(H)[0]; r = cmd(G, "counter repair " + k).strip(); time.sleep(1.5); check(r.startswith("taken in"), "guest has the host's thing repaired", r); check(cmd(H, "counter health " + k).strip() == "40 busy True", "the host sees that", cmd(H, "counter health " + k)); r = cmd(H, "counter repair " + k).strip(); time.sleep(1); w = same("same wallet", money); check(not r.startswith("taken") and w[0] in (m - cost, m - cost - RENT), "and cannot pay for it again", (r, m, cost, w))
    cmd(H, "clock 10"); time.sleep(6); check(cmd(H, "counter health " + k).strip() == cmd(G, "counter health " + k).strip() == "100 busy False", "repaired for both", (cmd(H, "counter health " + k), cmd(G, "counter health " + k))); same("in the same place", objects); same("same wallet afterwards", money)
    [cmd(w, "tp %s %s %s 0 0" % (float(home[0]) + i, home[1], home[2])) for i, w in enumerate((H, G))]; time.sleep(1.5)

def t_storage():
    """The rented storage unit: furniture, bench, computer."""
    cmd(H, "money 1000"); time.sleep(1)
    if cmd(H, "read OyuncuDeposu IsOwned").strip() != "True": cmd(G, "door rent"); time.sleep(4)
    print("   ", cmd(H, "counter kinds").strip()); places = cmd(H, "counter kinds").split(" places ")[1].split(); f = lambda w: cmd(w, "counter furniture"); have = lambda i: "\n%d Kurulu" % i in f(H)
    p = cmd(H, "counter depot").split(); home = status(H)["pos"].split(); [cmd(w, "tp %s %s %s 0 0" % (float(p[0]) + i * 0.8, p[1], p[2])) for i, w in enumerate((H, G))]; time.sleep(1)
    free = [i for i in range(len(places)) if not have(i)]; check(len(free) >= 3, "places for furniture", places)
    cmd(G, "counter furnish %d" % free[0]); time.sleep(4); same("guest puts up furniture: there for both", f); check(have(free[0]), "in its place", f(H))
    before = cmd(H, "counter bodies"), cmd(G, "counter bodies"); [cmd(w, "quest labC 1") for w in (H, G, H, G)]; time.sleep(6); same("same quest counter", lambda w: cmd(w, "quest labC 0").strip()); check((cmd(H, "counter bodies"), cmd(G, "counter bodies")) == before, "it is not built again when a friend does something", (before, cmd(H, "counter bodies"), cmd(G, "counter bodies")))
    ts = [threading.Thread(target=cmd, args=(w, "counter furnish %d" % i)) for w, i in ((H, free[1]), (G, free[2]))]; [t.start() for t in ts]; [t.join() for t in ts]; time.sleep(6); same("both put something up at once", f); check(have(free[1]) and have(free[2]), "and both pieces stay", f(H))
    cmd(G, "counter part 0"); time.sleep(4); same("guest puts in a computer part", lambda w: cmd(w, "counter parts"))
    for i in range(len(places)):
        if not have(i): cmd(H, "counter furnish %d" % i)
    time.sleep(5); same("everything in place", f); print("   ", cmd(H, "present BirlestirmeTezgahi PcMasa EkspertizMasasi CilingirMasasi TemizlikTezgahi").replace("\n", ", "))
    for name, use, ui in (("workbench", "BirlestirmeTezgahi", "TezgahEkrani"), ("computer desk", "PcMasa", "PcEkrani"), ("appraisal table", "EkspertizMasasi", "MasaEkrani")):
        if cmd(H, "present " + use).split()[1] == "0": print("    no", use); continue
        one_at_a_time(name, use, ui)
    join(); same("a player who joins sees the same furniture", f); same("and the same computer", lambda w: cmd(w, "counter parts")); [cmd(w, "tp %s %s %s 0 0" % (float(home[0]) + i, home[1], home[2])) for i, w in enumerate((H, G))]; time.sleep(1.5)

def seated(w): return [l.split(" ", 1)[1] if " " in l else "" for l in cmd(w, "seats").strip().split("\n") if l]
def until8(what, want, ws=None, t=8):
    try: wait(what, lambda: all(seated(w) == want for w in ws or (H, G)), t, 0.3); check(True, what)
    except AssertionError: check(False, what, [cmd(w, "seats") for w in (H, G)])

def t_people():
    """Friends can be seen in the car: who drives and who rides along."""
    cmd(H, "money 90000"); time.sleep(1)
    old = {l.split(" driver")[0] for l in cmd(G, "cars").split("\n")}; car = sorted(old)[0]; until8("nobody in a car", [])
    cmd(G, "drive " + car); until8("the driver can be seen by both", ["driver"]); cmd(H, "drive " + car); until8("and the passenger next to them", ["driver passenger"]); cmd(H, "cam %s 1.3 1.9 4.2" % car); time.sleep(0.5); cmd(H, "shot people"); time.sleep(0.7); cmd(H, "cam off")
    cmd(G, "exit"); until8("the driver gets out, the passenger stays", ["passenger"]); cmd(H, "unride"); until8("the car is empty again", [])
    cmd(H, "drive " + car); until8("the other way around: host drives", ["driver"]); cmd(G, "drive " + car); until8("guest rides along", ["driver passenger"]); cmd(G, "leave"); until8("a passenger who leaves the game is gone from the seat", ["driver"], (H,)); join(); until8("who joins sees the driver", ["driver"]); cmd(H, "exit"); until8("and sees them get out", [])
    b = cmd(H, "buy car:ac_van"); time.sleep(4); new = {l.split(" driver")[0] for l in cmd(G, "cars").split("\n")} - old; check(b.startswith("True") and len(new) == 1, "a van is bought", b)
    if new: car = new.pop(); cmd(H, "drive " + car); time.sleep(1.5); cmd(G, "drive " + car); until8("in the van the passenger sits inside", ["driver passenger"]); cmd(H, "cam %s 1.3 1.9 4.6" % car); time.sleep(0.5); cmd(H, "shot van"); time.sleep(0.7); cmd(H, "cam off"); cmd(G, "unride"); cmd(H, "exit"); until8("van empty", [])

def t_shops():
    """Food, medicine, coffee and the yard where furniture is sold."""
    to_hour(13); m = money(H)[0]; cmd(H, "money 500"); time.sleep(1.5); m = money(H)[0]; r = cmd(G, "shop snacks 3").split(); p = int(r[1]); time.sleep(1.5); w = same("guest buys three snacks: same wallet", money); check(r[0] == "True" and r[2] == "3" and w[0] == m - 3 * p, "three in the pocket, paid once", (r, m, w))
    m = w[0]; r = cmd(H, "shop medicine").split(); q = cmd(G, "shop medicine").split(); time.sleep(1.5); w = same("both buy medicine: same wallet", money); check(r[0] == q[0] == "True" and r[2] == q[2] == "1" and w[0] == m - 2 * int(r[1]), "each has one, both paid", (r, q, m, w))
    # Money for one basket only, both buy at the same moment.
    cmd(H, "shop spend %d" % (w[0] - 3 * p)); time.sleep(2); check(money(G)[0] == 3 * p, "money for one basket left", money(G)); out = {}; ts = [threading.Thread(target=lambda w=w: out.__setitem__(w, cmd(w, "shop snacks 3").split())) for w in (H, G)]; [t.start() for t in ts]; [t.join() for t in ts]; time.sleep(3); w = same("both spend the last money at once: same wallet", money); check(w[0] >= -3 * p, "never more than one basket on credit", (out, w)); print("   ", out, w); cmd(H, "money 1000"); time.sleep(1)
    r = [cmd(G, "shop coffee").strip() for _ in range(4)]; time.sleep(2.5); check(r == ["True 1", "True 2", "True 3", "False 3"], "guest drinks three cups, not four", r); r = [cmd(H, "shop coffee").strip() for _ in range(4)]; check(r == ["True 1", "True 2", "True 3", "False 3"], "the host still has three of their own", r)
    cmd(H, "shop meal eat"); time.sleep(2.5); check(cmd(G, "shop meal").strip() == "0", "the host's meal at home is not the guest's", cmd(G, "shop meal")); v = int(cmd(G, "quest labP 1")); time.sleep(3); check(int(cmd(H, "quest labP 0")) == v and cmd(H, "shop meal").strip() != "0", "the rest of the record is still shared", (cmd(H, "quest labP 0"), cmd(H, "shop meal"))); check(cmd(H, "shop coffee").strip() == cmd(G, "shop coffee").strip() == "False 3", "and nobody's cups are forgotten")
    # Furniture.
    home = status(H)["pos"].split(); a = cmd(H, "shop at").split()
    for i, w in enumerate((H, G)): cmd(w, "tp %s %s %s 0 0" % (float(a[0]) + 2.5 + i, float(a[1]) + 0.5, a[2]))
    time.sleep(1.5); before = len(cmd(H, "shop look").split("\n")) if cmd(H, "shop look").strip() else 0; n = cmd(H, "shop goods").strip(); time.sleep(3); check(n == "2", "two pieces of furniture in the yard", n); lists = [cmd(w, "shop look").strip().split("\n") for w in (H, G)]; check(sorted(lists[0]) == sorted(lists[1]) and len(lists[0]) == 2 + before, "both see the same offers", lists); total = sum(int(x.rsplit(" ", 1)[1]) for x in lists[0]); m = money(H)[0]
    ts = [threading.Thread(target=cmd, args=(w, "counter use MobilyaAlimNoktasi")) for w in (H, G)]; [t.start() for t in ts]; [t.join() for t in ts]; time.sleep(1.5); opened = [w for w in (H, G) if screen(w, "MobilyaEkrani") == "True"]; check(len(opened) == 1, "both go to the counter at once: one is served", opened); cmd(opened[0], "shop sell"); time.sleep(2.5); cmd(opened[0], "counter close MobilyaEkrani"); w = same("sold: same wallet", money); check(w[0] in (m + total, m + total - RENT), "paid for once", (total, m, w)); same("same objects", objects); check(cmd(H, "shop look").strip() == cmd(G, "shop look").strip() == "", "nothing left to sell")
    [cmd(w, "tp %s %s %s 0 0" % (float(home[0]) + i, home[1], home[2])) for i, w in enumerate((H, G))]; time.sleep(1.5)

def t_tables():
    """Work at the player's own tables: a set of parts, a lock, an appraisal."""
    cmd(H, "money 1000"); time.sleep(1)
    if cmd(H, "read OyuncuDeposu IsOwned").strip() != "True": cmd(H, "door rent"); time.sleep(4)
    for i in range(len(cmd(H, "counter kinds").split(" places ")[1].split())):
        if "\n%d Kurulu" % i not in cmd(H, "counter furniture"): cmd(H, "counter furnish %d" % i)
    time.sleep(5); same("the same tables", lambda w: cmd(w, "counter furniture")); home = status(H)["pos"].split(); p = cmd(H, "counter stand").split(); q = lambda w, k: int(cmd(w, "quest %s 0" % k)); bars = {k: q(H, k) for k in ("setBirlesti", "kendiKilit", "kendiEkspertiz")}
    [cmd(w, "tp %s %s %s 0 0" % (float(p[0]) + i * 0.7, p[1], p[2])) for i, w in enumerate((H, G))]; time.sleep(1.5); old = {l.split(" | ")[0] for l in objects(H).split("\n") if "| Bag |" in l}; r = cmd(H, "counter setbag"); time.sleep(2.5); check(r.startswith("4 "), "a bag with parts for a set", r); bag = [l.split(" | ")[0] for l in objects(H).split("\n") if "| Bag |" in l and l.split(" | ")[0] not in old][0]
    crates = lambda w: int(cmd(w, "counter crates")); c0 = crates(H); cmd(G, "counter use BirlestirmeTezgahi"); until7("guest at the workbench", lambda: screen(G, "TezgahEkrani") == "True", 5); r = cmd(G, "counter bench TezgahEkrani"); check(r.strip() == "4", "guest chooses all four parts", r); cmd(H, "take GarbageBag"); time.sleep(1.5); cmd(G, "counter make TezgahEkrani"); time.sleep(2.5); check(crates(H) == crates(G) == c0 and inside(bag) == 4, "the host took the bag: nothing is made of it", (crates(H), crates(G), inside(bag), cmd(H, "hands")))
    cmd(H, "drop"); time.sleep(2.5); r = cmd(G, "counter bench TezgahEkrani"); check(r.strip() == "4", "bag back, chosen again", r); cmd(G, "counter make TezgahEkrani"); time.sleep(3); cmd(G, "counter close TezgahEkrani"); check(crates(H) == crates(G) == c0 + 1, "one set for both", (crates(H), crates(G))); same("same objects", objects); check(bag + " |" not in objects(H) or inside(bag) == 0, "the parts are used up"); check(q(H, "setBirlesti") == q(G, "setBirlesti") == bars["setBirlesti"] + 1, "counted once", (q(H, "setBirlesti"), q(G, "setBirlesti")))
    table = lambda k: (lambda w: cmd(w, "counter table " + k).strip()); to_hour(12)
    for name, make, start, count in (("lock", "safe", "pick", "kendiKilit"), ("appraisal", "antique", "appraise", "kendiEkspertiz")):
        old = set(heavies(H)); r = cmd(H, "counter " + make).strip(); time.sleep(2.5); new = set(heavies(H)) - old; check(r.startswith("made") and len(new) == 1, name + ": something to work on", r)
        if len(new) != 1: continue
        k = new.pop(); r = cmd(G, "counter %s %s" % (start, k)).strip(); time.sleep(2); check(r == "started", name + ": guest starts it", r); same(name + ": the host sees that", table(k)); r = cmd(H, "counter %s %s" % (start, k)).strip(); check(r != "started", name + ": the host cannot start it again", r)
        if name == "appraisal": check("locked True" in table(k)(H) and "locked True" in table(k)(G), "nobody can take it away now", (table(k)(H), table(k)(G)))
        cmd(H, "clock 3"); time.sleep(5); print("   ", table(k)(H)); same(name + ": finished, the same for both", table(k)); check(table(k)(G).split()[0 if name == "lock" else 1].startswith("-1") and "locked False" in table(k)(G), name + ": done and free", table(k)(G)); check(q(H, count) == q(G, count) == bars[count] + 1, name + ": counted once", (bars[count], q(H, count), q(G, count)))
    same("same objects at the end", objects); [cmd(w, "tp %s %s %s 0 0" % (float(home[0]) + i, home[1], home[2])) for i, w in enumerate((H, G))]; time.sleep(1.5)

def rest(w): return cmd(w, "rest info").strip()
def until9(what, f, t=8):
    try: wait(what, f, t, 0.3); check(True, what)
    except AssertionError: check(False, what, (rest(H), rest(G)))
def tired(w): return int(re.search(r"tired (\d+)", rest(w)).group(1))
def day(w): return int(status(w)["clock"].split()[0])

def t_sleep():
    """The night passes when everyone sleeps or agrees."""
    to_hour(22); d = day(H); [cmd(w, "rest tire 40") for w in (H, G)]; cmd(G, "rest bed"); until9("guest in bed: the host is asked", lambda: "wants to sleep (1/2)" in rest(H) and "waiting for the others" in rest(G)); cmd(H, "shot sleep"); time.sleep(6); check(day(H) == d and "sleeping False" in rest(G), "the night does not pass yet", (day(H), rest(G)))
    cmd(G, "walk 0 1"); p = status(G)["pos"].split(); cmd(G, "tp %s %s %s 0 0" % (float(p[0]) + 2.5, p[1], p[2])); until9("guest walks away: nobody waits any more", lambda: "ready  bed" in rest(H) and "ready  bed" in rest(G))
    cmd(H, "rest bed"); until9("host in bed: the guest is asked", lambda: "wants to sleep (1/2)" in rest(G)); cmd(G, "rest bed"); until9("both sleep", lambda: all("sleeping True" in rest(w) for w in (H, G))); until9("and wake up", lambda: all("sleeping False" in rest(w) for w in (H, G)), 20)
    time.sleep(1.5); c = [status(w)["clock"].split() for w in (H, G)]; check(c[0][0] == c[1][0] == str(d + 1) and all(7.4 < float(x[1]) < 7.8 for x in c), "it is the next morning for both", c); check(tired(H) < 5 and tired(G) < 5, "both rested", (tired(H), tired(G)))
    # The friend only agrees.
    to_hour(23); d = day(H); [cmd(w, "rest tire 60") for w in (H, G)]; cmd(G, "rest bed"); until9("guest in bed again", lambda: "wants to sleep" in rest(H)); cmd(H, "rest agree"); until9("the host agrees with a key: the night passes", lambda: all("sleeping True" in rest(w) for w in (H, G))); until9("morning", lambda: all("sleeping False" in rest(w) for w in (H, G)), 20); time.sleep(1.5)
    c = [status(w)["clock"].split() for w in (H, G)]; check(c[0][0] == c[1][0] == str(d + 1), "one day later, once", (d, c)); check(tired(G) < 5 and tired(H) > 50, "who had no bed is still tired", (tired(H), tired(G)))
    to_hour(23); d = day(H); cmd(H, "rest bed"); until9("host waits", lambda: "wants to sleep" in rest(G)); cmd(G, "leave"); time.sleep(8); check("sleeping True" in rest(H) or day(H) == d + 1, "the last friend leaves: the host just sleeps", rest(H)); wait("host awake", lambda: "sleeping False" in rest(H), 20); join(); check(day(H) == day(G) == d + 1, "who joins has the same day", (d, day(H), day(G))); same("same wallet", money); same("same ownership and quests", lambda w: cmd(w, "sections"))

def t_merging():
    """A guest reaches for a bag while the host's game merges it with the one next to it."""
    p = status(H)["pos"].split(); cmd(H, "drop"); cmd(G, "drop"); empty = 0; tot = lambda: sum(l.count('"name":') for l in objects(H).split("\n") if "| Bag |" in l); bad = []
    for i in range(14):
        cmd(G, "tp %s %s %s 90 0" % (float(p[0]) + 1, float(p[1]) + 0.1, p[2])); time.sleep(0.3); n = tot(); cmd(H, "bagstock 3"); cmd(H, "bag 1"); cmd(H, "bag 2"); time.sleep(0.5 + i * 0.09); r = cmd(G, "take GarbageBag").strip(); time.sleep(1.8); h = cmd(G, "hands"); after = tot()
        if after != n + 4: bad.append((i, n, after, r, h))
        log = open(os.path.join(LAB, G, "BepInEx", "LogOutput.log"), encoding="utf-8", errors="replace").read().split("\n")[-8:]
        if "items" not in h and not any("refused" in l for l in log): empty += 1; print("   ", i, r, h.strip(), log)
        cmd(G, "drop"); time.sleep(1)
    check(not bad, "nothing lost or doubled", bad); check(empty == 0, "a bag that is given to the guest stays in their hands", empty); same("same objects", objects)

def errors():
    for w in used:
        t = open(os.path.join(LAB, w, "Player.log"), encoding="utf-8", errors="replace").read() + open(os.path.join(LAB, w, "BepInEx", "LogOutput.log"), encoding="utf-8", errors="replace").read()
        bad = [l[:300] for l in t.split("\n") if "DOTWEEN" not in l and not l.startswith("  at ") and re.search(r"Exception|\[Error|could not (create|apply)|Yükleme adımı başarısız", l) and not any(x in l for x in expected)]
        check(not bad, w + " log has no errors", "\n".join(dict.fromkeys(bad)))

def town(w):
    """Cars, people and traffic lights: {kind: {number: (life, x, y, z, speed or movement, looks)}}"""
    d = {"car": {}, "ped": {}, "light": {}}
    for l in cmd(w, "town").splitlines():
        a = l.split()
        if a[0] in ("car", "ped"): d[a[0]][int(a[1])] = (int(a[2]), float(a[3]), float(a[4]), float(a[5]), float(a[6]) if a[0] == "car" else a[6], a[7])
        elif a[0] == "light": d["light"][a[1]] = a[2:4]
    return d

def flat(a, b): return ((a[0] - b[0]) ** 2 + (a[1] - b[1]) ** 2) ** 0.5
def place(w): p = [float(x) for x in status(w)["pos"].split()[:3]]; return p[0], p[2], p[1]
def around(d, p, r): return [k for k, x in d.items() if flat((x[1], x[3]), p) < r]

def same_town(what, late=0.45):
    """Same cars and people, with the same looks, about where the host has them. They move, so being a moment behind is fine."""
    for n in range(4):
        h, g = town(H), town(G); bad = []
        me = place(G)
        for k, reach, slack in (("car", 400, 1.2), ("ped", 170, 0.6)):
            if set(around(h[k], me, reach)) - set(g[k]): bad.append("missing for the guest: %s %s" % (k, set(around(h[k], me, reach)) - set(g[k])))
            if set(g[k]) - set(h[k]): bad.append("only for the guest: %s %s" % (k, set(g[k]) - set(h[k])))
            for i in set(h[k]) & set(g[k]):
                a, b = h[k][i], g[k][i]
                if a[-1] != b[-1]: bad.append("%s %d looks different: %s %s" % (k, i, a[-1], b[-1]))
                d, ok = flat((a[1], a[3]), (b[1], b[3])), slack + late * (a[4] if k == "car" else 3.9)
                if d > ok or abs(a[2] - b[2]) > 1: bad.append("%s %d is %.1f m apart, %.1f allowed" % (k, i, d, ok))
        if not bad: break
        time.sleep(0.7)  # Something appeared or was pushed at this very moment.
    check(not bad, what + ": %d cars and %d people" % (len(g["car"]), len(g["ped"])), bad[:6]); return h, g

def to_town(people=10, cars=15):
    hour = float(status(H)["clock"].split()[1])
    if people > 5 and not 8.5 < hour < 17: cmd(H, "clock %.1f" % ((10 - hour) % 24)); time.sleep(2)  # At night and in the rain the game has fewer people.
    for i, w in enumerate((H, G)): cmd(w, "tp %d 1 %d 0 0" % (-139 + i, 167))
    wait("people in the street", lambda: len(town(G)["ped"]) >= people and len(town(G)["car"]) >= cars, 60)

def t_four2():
    """Four players and one town."""
    more, every = four_players()
    # Four players in four places, then together.
    spots = {H: (-139, 167), G: (-540, 140), "guest2": (-83, -400), "guest3": (-137, 167)}; [cmd(w, "tp %d 12 %d 0 0" % p) for w, p in spots.items()]; time.sleep(25)
    h = town(H)["car"]; check(all(len(around(h, spots[w], 330)) >= 6 for w in every), "traffic around all four", {w: len(around(h, spots[w], 330)) for w in every})
    for w in every[1:]:
        for n in range(4):
            a, b = town(H), town(w); bad = [(k, i) for k in ("car", "ped") for i in b[k] if i not in a[k] or a[k][i][-1] != b[k][i][-1] or flat(a[k][i][1:4:2], b[k][i][1:4:2]) > 9]
            if not bad: break
            time.sleep(0.7)
        check(not bad and len(b["car"]) >= 6, "the town of " + w + " is the host's: %d cars, %d people" % (len(b["car"]), len(b["ped"])), bad[:5])
    fps = {w: float(status(w)["fps"]) for w in every}; check(min(fps.values()) > 40, "still smooth", fps)
    for w in more: job("stop " + w)

def t_town():
    to_town(); h, g = same_town("same town for both"); time.sleep(2); same_town("and a while later")
    both = set(h["ped"]) & set(g["ped"]); check(sum(h["ped"][i][4] == g["ped"][i][4] for i in both) >= 0.75 * len(both), "people do the same", [(h["ped"][i][4], g["ped"][i][4]) for i in both if h["ped"][i][4] != g["ped"][i][4]])
    until6("same traffic lights", lambda: town(H)["light"] == town(G)["light"])
    # No jumps on the guest's screen.
    jumps, last, t0 = [], town(G), time.time()
    for n in range(25):
        time.sleep(0.12); now = town(G); t1 = time.time()
        for k, fast in (("car", 22), ("ped", 4.5)):
            for i in set(now[k]) & set(last[k]):
                a, b = last[k][i], now[k][i]
                if a[0] == b[0] and flat((a[1], a[3]), (b[1], b[3])) > fast * (t1 - t0) + 1.5: jumps.append((k, i, round(flat((a[1], a[3]), (b[1], b[3])), 1), round(t1 - t0, 2)))
        last, t0 = now, t1
    check(not jumps, "cars and people move without jumps for the guest", jumps[:5])
    # Drive into one.
    n = cmd(G, "bump 9000").split(); time.sleep(0.9); a = town(H)["car"].get(int(n[0])); same_town("a guest hits a car: it is pushed for both")
    check(a and a[4] == 0 and str(a[0]) == n[1], "and the host's car was really hit", (n, a))

def t_town2():
    to_town(); far = (-540, 140); cmd(G, "tp %d 1 %d 0 0" % far); wait("traffic around the guest too", lambda: len(around(town(H)["car"], far, 330)) >= 8, 60); time.sleep(3)
    h, g = same_town("friends far apart: the guest sees what the host runs there")
    check(len(around(h["car"], place(H), 330)) >= 12 and len(around(h["ped"], place(H), 180)) >= 7, "and the host still has a town too", (len(around(h["car"], place(H), 330)), len(around(h["ped"], place(H), 180))))
    fps = [float(status(w)["fps"]) for w in (H, G)]; check(min(fps) > 45, "and it runs smoothly", fps)
    cmd(G, "tp -138 1 167 0 0"); time.sleep(4); same_town("together again")
    cmd(G, "tp %d 1 %d 0 0" % far); wait("traffic there again", lambda: len(around(town(H)["car"], far, 330)) >= 5, 60)
    cmd(G, "leave"); wait("the guest is gone", lambda: status(H)["avatars"] == "0", 30); time.sleep(3)
    n = len(town(H)["car"]); check(all(flat((c[1], c[3]), place(H)) < 430 for c in town(H)["car"].values()) and 10 <= n <= 36, "a guest leaves: the host is back to its own traffic", n)
    cmd(H, "clock 14"); time.sleep(1); join(); to_town(4, 6); same_town("joining again, in the evening")

def t_sorting():
    """The Q screen of 1.3.0: a guest sorts bags and boxes while the host's game tidies up around it."""
    beside(); look = lambda r: [int(x) for x in re.search(r"hand (-?\d+) other (-?\d+) of (\d+) stock (\d+)", r).groups()]
    c = cmd(G, "clothes"); check(c.strip() and "Golge" not in c and "none" not in c, "a friend wears clothes, not the shadow", c); print("    " + "\n    ".join(c.strip().split("\n")[:4]))
    if look(cmd(H, "sort info"))[3] < 2: cmd(H, "totestock 5"); time.sleep(2)
    p = status(H)["pos"].split(); cmd(H, "tp %s %s %s 0 0" % (float(p[0]) + 14, p[1], p[2])); time.sleep(3)
    old = objects(H).count("| Bag |"); cmd(G, "bag 1"); time.sleep(0.6); cmd(G, "take GarbageBag"); time.sleep(1.2); check("items" in cmd(G, "hands"), "guest holds a bag", cmd(G, "hands"))
    r = cmd(G, "sort open"); check("open True" in r, "guest sorts", r); time.sleep(0.6); stock = look(cmd(G, "sort info"))[3]; r = cmd(G, "sort new"); print("   ", r.strip().split("\n")[0])
    if look(r)[3] == stock: check(stock == 0, "no box in stock, so none can be opened", r)
    else:
        time.sleep(4); r = cmd(G, "sort info"); check("| Tote |" in objects(H) and '"items":[]' in objects(H), "a new empty box stays while the guest sorts", (r, objects(H)[-400:])); check("1:" in cmd(H, "sort info"), "the host knows who sorts it", cmd(H, "sort info"))
        n = look(r)[0]; r = cmd(G, "sort out"); time.sleep(1.5); a = look(cmd(G, "sort info")); check(sum(a[:2]) >= n, "nothing gets lost when things move", (n, a, r)); print("   ", a, r.split("says")[1].strip()[:80])
        r = cmd(G, "sort in"); time.sleep(1)
    cmd(G, "sort close"); time.sleep(3); o = same("closed: both see the same", objects); check(cmd(H, "sort info").count("1:") == 0, "and everything is free again", cmd(H, "sort info")); cmd(G, "drop"); time.sleep(2)
    # A second player opens the same things.
    p = status(G)["pos"].split(); cmd(H, "tp %s %s %s 0 0" % (float(p[0]) + 0.8, p[1], p[2])); time.sleep(0.5)
    for w in (H, G): cmd(w, "bag 1"); time.sleep(0.4); cmd(w, "take GarbageBag"); time.sleep(1)
    cmd(G, "bag 2"); time.sleep(1.2); cmd(H, "sort open"); cmd(G, "sort open"); time.sleep(1); x, y = cmd(H, "sort info"), cmd(G, "sort info"); print("   ", x.split("\n")[0][:90], "|", y.split("\n")[0][:90])
    total = lambda: sum(len(re.findall(r'"name":"', l)) for l in objects(H).split("\n") if "| Bag |" in l); n = total(); r = cmd(G, "sort in"); time.sleep(1.5); check(total() == n, "both sort the same bag: nothing doubled or lost", (n, total(), r))
    if look(y)[1] >= 0: check("Another player" in cmd(G, "sort info"), "the second one is told", cmd(G, "sort info"))
    cmd(H, "sort in"); time.sleep(1); cmd(H, "sort close"); cmd(G, "sort close"); time.sleep(3); same("same afterwards", objects); check(total() == n, "still nothing doubled or lost", (n, total())); cmd(H, "drop"); cmd(G, "drop"); time.sleep(2); same("and put down", objects)

def t_game131():
    """New in game 1.3.1 and 1.3.2: empty bags and boxes that a player opens stay, a bought warehouse, papers of the appraiser, bags left in the street."""
    beside(); home = status(H)["pos"].split()[:3]; st = lambda w: [int(v) for v in cmd(w, "stocks").split()[1::2]]  # Everyone has their own stock.
    [cmd(w, c) for w in (H, G) for c in ("totestock 3", "bagstock 9")]; time.sleep(1)
    for what, kind, new in (("bag", "| Bag |", "newbag"), ("box", "| Tote |", "new")):
        for w in (G, H):
            old = {l.split(" | ")[0] for l in objects(H).split("\n")}; before = st(w); r = cmd(w, "sort open"); time.sleep(0.8); r = cmd(w, "sort " + new); time.sleep(1.5); cmd(w, "sort close"); time.sleep(12)  # The tidying of the host comes by a few times.
            o = same("%s opens an empty %s: same for both" % (w, what), objects); fresh = [l for l in o.split("\n") if kind in l and l.split(" | ")[0] not in old]; check(len(fresh) == 1 and '"elle":true' in fresh[0], "it stays where it was put", (r.split("\n")[0], fresh)); s = st(w); check(sum(before) - sum(s) == 1, "one less in the player's own stock", (before, s))
    # Take an empty one in hand and put it away.
    cmd(G, "take GarbageBag"); time.sleep(1.5); b = st(G); r = cmd(G, "putaway").strip(); time.sleep(2); s = st(G); check(r != "nothing empty in hand" and s[0] == b[0] + 1, "guest puts an empty bag away: back in stock", (b, r, s)); same("and gone from the world", objects)
    # Papers, and the link between an ad and its thing.
    cmd(H, "money 500"); time.sleep(1); k = new_heavy(H); same("a new thing", objects); cmd(G, "paper %s 1" % k); time.sleep(2.5); check("True" in same("papers from the guest's appraisal", lambda w: cmd(w, "paper " + k), 10), "are there"); cmd(H, "market unlock"); ad1 = cmd(G, "market ad %s 4000" % k).strip(); time.sleep(3); s = same("ad and thing know each other", lambda w: cmd(w, "paper " + k), 10); check(ad1 in s, "for both", (ad1, s)); check('"bagli":true' in ads(H), "and in the save", ads(H)[-300:]); cmd(G, "market cancel " + ad1); time.sleep(2)
    # The warehouse can be bought now.
    cmd(H, "money 5000"); time.sleep(1); m = sum(money(H)); r = cmd(G, "door buy").strip(); check(r.startswith("True"), "guest buys the warehouse", r); time.sleep(2.5); s = same("bought for both", lambda w: cmd(w, "door depot"), 12); check("owned True bought True" in s, "for good", s); w = same("same wallet", money); check(m - 2500 <= sum(w) < m, "paid once", (m, w)); check(cmd(H, "door buy").startswith("False"), "nobody pays twice", cmd(H, "door depot")); join(); check("bought True" in cmd(G, "door depot"), "who joins knows it too", cmd(G, "door depot"))
    # Bags in the street, collected at night if the host wants that.
    try:
        cmd(H, "street on"); cmd(G, "street off"); far = cmd(H, "door depot"); p = [float(v) for v in home]; k = None
        for dx, dz in ((60, 0), (-60, 0), (0, 60), (0, -60), (90, 30), (-90, -30), (40, 90)):
            cmd(G, "tp %s %s %s 0 0" % (p[0] + dx, p[1] + 0.5, p[2] + dz)); time.sleep(2.5); q = new_bag(G); time.sleep(1.5)
            if "street True" in cmd(H, "street " + q): k = q; break
        if not check(k is not None, "a bag in the street", cmd(H, "street " + q)): return
        print("   ", cmd(H, "street " + k).strip()); cmd(H, "street age %s 60" % k); time.sleep(8); check(cmd(H, "street " + k).strip() != "gone" and k in objects(G), "not collected while the guest stands next to it", cmd(H, "street " + k))
        cmd(G, "take GarbageBag"); time.sleep(1.5); cmd(G, "drop"); time.sleep(3); v = cmd(H, "street " + k).split(); check(v[0] == "gone" or float(v[0]) == 0 or float(v[-1]) - float(v[0]) < 5, "picked up and put down again: the time starts over", v)
        cmd(G, "tp %s %s %s 0 0" % tuple(home)); time.sleep(3); cmd(H, "street age %s 60" % k); time.sleep(8); o = same("collected when nobody is near", objects); check(k not in o, "for both", cmd(H, "street " + k)); cmd(H, "street off")
        cmd(G, "street on"); q = new_bag(H); time.sleep(8); check(q in same("a guest's own setting takes nothing away", objects), "the bag is there")
    finally:
        for w in (H, G): cmd(w, "street off")

def t_carsale():
    """Selling electronics from the car (1.3.0): what lies around the car counts, also when a guest drives."""
    to_hour(12); x, y, z = [float(v) for v in cmd(H, "counter carsale at").split()]; home = status(H)["pos"].split(); car = cmd(H, "cars").split("\n")[0].split(" driver")[0]
    cmd(H, "tp %s %s %s 0 0" % (x + 4.6, y + 0.4, z)); cmd(G, "drive " + car); wait("guest drives", lambda: "driver 1" in cmd(H, "cars"), 10); cmd(G, "driveto %s %s %s" % (x, y + 0.8, z)); time.sleep(3)
    print("   ", cmd(H, "counter carsale goods %s %s %s" % (x + 4.2, y + 0.5, z + 0.6)).strip()); time.sleep(2.5); m = money(H)[0]
    cmd(G, "counter carsale sell"); until7("guest sells from the car", lambda: screen(G, "ElektronikAlimEkrani") == "True", 5); check("True" in cmd(G, "counter carsale place"), "the place of the car is known", cmd(G, "counter carsale place")); l = [v for v in cmd(G, "counter list ElektronikAlimEkrani").strip().split("\n") if v]; check(len(l) >= 3, "the bag next to the car is on the list", l); print("   ", l)
    cmd(H, "take GarbageBag"); time.sleep(1.5); r = int(cmd(G, "counter sell ElektronikAlimEkrani")); time.sleep(1.5); rest = sum(sorted((int(v.rsplit(" ", 2)[1]) for v in l), reverse=True)[3:]); check(r == rest, "host took the bag: what is in it is not sold", (r, rest, m, money(H))); cmd(G, "counter close ElektronikAlimEkrani"); cmd(H, "drop"); time.sleep(2.5)
    cmd(G, "counter carsale sell"); until7("again", lambda: screen(G, "ElektronikAlimEkrani") == "True", 5); l = [v for v in cmd(G, "counter list ElektronikAlimEkrani").strip().split("\n") if v]; want = sum(int(v.rsplit(" ", 2)[1]) for v in l); m = money(H)[0]
    sold = lambda w: cmd(w, "quest satisAdet 0").strip(); earned = lambda w: cmd(w, "quest kazanc 0").strip(); n0, e0 = int(sold(H)), int(earned(H)); print("    quest is counting:", cmd(H, "market counting").strip())
    r = int(cmd(G, "counter sell ElektronikAlimEkrani")); time.sleep(1); cmd(G, "counter close ElektronikAlimEkrani"); w = same("same wallet", money); check(r == want > 0 and w[0] in (m + r, m + r - RENT), "paid once for what was there", (r, want, m, w)); same("same objects", objects)
    n = int(same("both count the same number of sales for the quest", sold, 15)); check(n in (n0, n0 + len(l)), "and each sale once", (n0, n, len(l))); e = int(same("and the same income", earned, 15)); check(e in (e0, e0 + r), "each dollar once", (e0, e, r)); cmd(G, "exit"); time.sleep(2); [cmd(v, "tp %s %s %s 0 0" % (float(home[0]) + i, home[1], home[2])) for i, v in enumerate((H, G))]; time.sleep(1.5)

def t_winter():
    """Snow, presents and selling from the car, all new in 1.3.0."""
    beside(); f = lambda w: cmd(w, "snow").split(" days ")[1]; d = same("the same snowy days", f)
    if "1" in d:
        i = d.index("1"); h = float(status(H)["clock"].split()[1]); cmd(H, "clock %s" % (i * 24 - h + 13)); time.sleep(4); print("   ", cmd(H, "snow").strip(), "|", cmd(G, "snow").strip())
        for k in range(3):
            if float(cmd(H, "snow").split()[1]) > 0.4: break
            cmd(H, "clock 3"); time.sleep(3)
        a, b = [cmd(w, "snow").split() for w in (H, G)]; check(a[3] == b[3] and abs(float(a[1]) - float(b[1])) < 0.25, "the same weather and about as much snow", (a, b)); beside()
        for _ in range(8): cmd(G, "walk 1 0"); time.sleep(0.4)
        cmd(H, "cam friend 1.6 1.7 3.2"); time.sleep(0.5); cmd(H, "shot snow"); time.sleep(1); cmd(H, "cam off"); errors()
    ids = [l for l in cmd(H, "ids").split("\n")[1:185]]; can = ids[60]; cmd(G, "can open " + can); wait("guest digs", lambda: "digging True" in cmd(G, "can info " + can), 10); time.sleep(1.5); cmd(G, "gift put"); time.sleep(2); cmd(G, "shot gift")
    wait("the present is open", lambda: "busy False" in cmd(G, "gift info"), 25); cmd(G, "closedig"); time.sleep(2.5); f = lambda w: re.sub(r"cooldown \S+", "", cmd(w, "can info " + can)); s = same("a guest opens a present: the dumpster is the same for both", f)
    cmd(H, "can open " + can); time.sleep(2.5); check("True" in cmd(H, "can info " + can), "and the host can dig there after that", cmd(H, "can info " + can)); cmd(H, "closedig"); time.sleep(1.5); same("same after closing", f)

ALL = [t_wallet, t_clock, t_items, t_hands, t_dumpster, t_ownership, t_vehicles, t_scale, t_truck, t_tote, t_hostonly, t_menu, t_saves, t_pockets, t_held, t_buying, t_jobs, t_jobs2, t_market, t_market2, t_pipe, t_auction, t_auction2, t_stall, t_stall2, t_neighbours, t_doors, t_doors2, t_seat, t_stream, t_counters, t_storage, t_people, t_shops, t_tables, t_sleep, t_merging, t_ride, t_sorting, t_game131, t_carsale, t_winter, t_condition, t_card, t_quests, t_leave, t_town, t_town2, t_words]
EXTRA = {"lobby": t_lobby, "four2": t_four2, "lag": t_lag, "lag2": t_lag2, "lag3": t_lag3, "lag4": t_lag4, "lag5": t_lag5, "lag6": t_lag6, "lag7": t_lag7, "lag8": t_lag8, "lag9": t_lag9, "lag10": t_lag10, "lag11": t_lag11, "lag12": t_lag12, "lag13": t_lag13, "lag14": t_lag14, "lag15": t_lag15, "lag16": t_lag16, "lag17": t_lag17, "lag18": t_lag18, "four": t_four}  # Only when named. lobby needs Steam, which then shows Spacewar and counts playtime.
if __name__ == "__main__":
    pick = sys.argv[1:]
    known = [t.__name__[2:] for t in ALL] + list(EXTRA) + ["lobby"]; assert all(x in known for x in pick), "unknown group in " + str(pick)
    if "lobby" in pick: open(os.path.join(LAB, H, "coop-lab.steam"), "w").close()
    elif os.path.exists(os.path.join(LAB, H, "coop-lab.steam")): os.remove(os.path.join(LAB, H, "coop-lab.steam"))
    start_world(); check(status(H)["steam"] == str("lobby" in pick), "Steam is only used for the lobby test", status(H)["steam"]); join()
    for t in ALL + [EXTRA[p] for p in pick if p in EXTRA]:
        if pick and t.__name__[2:] not in pick: continue
        print(t.__name__[2:], flush=True)
        try: t()
        except Exception as e: check(False, t.__name__ + " stopped", repr(e) if isinstance(e, (AssertionError, RuntimeError, TimeoutError)) else traceback.format_exc())
    errors(); bad = [w for ok, w in results if not ok]
    print("\n%d of %d checks passed" % (len(results) - len(bad), len(results))); sys.exit(bool(bad))
