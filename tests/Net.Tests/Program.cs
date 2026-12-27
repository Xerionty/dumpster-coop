// Tests of the network layer over real localhost sockets, without the game.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using DumpsterCoop.Net;

class FakeWorld : IWorld
{
    public bool Can = true; public string Json = "{}"; public string Loaded; public int Captures;
    public bool CanCapture => Can;
    public string Capture() { Captures++; return Json; }
    public void Load(string j) => Loaded = j;
}

static class Program
{
    static int fails;
    static void Check(bool ok, string what) { if (!ok) { fails++; Console.WriteLine("    FAILED: " + what); } }
    static bool Pump(Func<bool> until, params Session[] all)
    {
        var t = Stopwatch.StartNew();
        while (t.ElapsedMilliseconds < 5000) { foreach (var s in all) s.Tick(); if (until()) return true; Thread.Sleep(2); }
        return false;
    }
    static Session Host(FakeWorld w, out int port, int max = 4)
    { var t = TcpTransport.Host(0); port = t.Port; return new Session(true, t, w, "1", "g", "Host", max); }
    static Session Join(FakeWorld w, int port, string name = "Guest", string mod = "1", string game = "g") =>
        new Session(false, TcpTransport.Join(port), w, mod, game, name);
    static void Enter(Session h, Session g, FakeWorld gw)
    { Check(Pump(() => gw.Loaded != null, h, g), "guest gets world"); g.WorldLoaded(); }

    static void JoinAndSee()
    {
        var hw = new FakeWorld { Json = "{\"a\":\"çöp " + new string('x', 3000000) + "\"}" }; var gw = new FakeWorld();
        using var h = Host(hw, out int p); using var g = Join(gw, p);
        Enter(h, g, gw);
        Check(gw.Loaded == hw.Json, "world arrives unchanged");
        Check(Pump(() => { h.SendPose(new Pose { X = 1 }); g.SendPose(new Pose { X = 2 }); return h.Remotes.Count == 1 && g.Remotes.Count == 1; }, h, g), "both see each other");
        Check(h.Remotes[1].Pose.X == 2 && g.Remotes[0].Pose.X == 1, "positions are right");
        Check(h.Remotes[1].Name == "Guest" && g.Remotes[0].Name == "Host", "names are right");
    }
    static void ThreePlayersAndLeave()
    {
        var hw = new FakeWorld(); var w1 = new FakeWorld(); var w2 = new FakeWorld();
        using var h = Host(hw, out int p); using var a = Join(w1, p, "A"); Enter(h, a, w1);
        var b = Join(w2, p, "B");
        Check(Pump(() => w2.Loaded != null, h, a, b), "second guest gets world"); b.WorldLoaded();
        Check(Pump(() => { a.SendPose(new Pose { X = 5 }); b.SendPose(new Pose { X = 6 }); h.SendPose(new Pose()); return a.Remotes.Count == 2 && b.Remotes.Count == 2; }, h, a, b), "guests see each other through host");
        Check(a.Remotes.Values.Any(r => r.Name == "B" && r.Pose.X == 6), "relayed pose keeps its owner");
        b.Dispose();
        Check(Pump(() => h.Remotes.Count == 1 && a.Remotes.Count == 1, h, a), "leaving removes the player everywhere");
        var w3 = new FakeWorld(); using var c = Join(w3, p, "B");
        Check(Pump(() => w3.Loaded != null, h, a, c), "rejoin works");
    }
    static void Refusals()
    {
        var hw = new FakeWorld(); using var h = Host(hw, out int p, 2);
        using var m = Join(new FakeWorld(), p, mod: "2"); Check(Pump(() => m.Phase == Phase.Ended, h, m) && m.EndReason.Contains("mod version"), "mod mismatch: " + m.EndReason);
        using var v = Join(new FakeWorld(), p, game: "old"); Check(Pump(() => v.Phase == Phase.Ended, h, v) && v.EndReason.Contains("game version"), "game mismatch: " + v.EndReason);
        var gw = new FakeWorld(); using var g = Join(gw, p); Enter(h, g, gw);
        using var x = Join(new FakeWorld(), p); Check(Pump(() => x.Phase == Phase.Ended, h, g, x) && x.EndReason.Contains("full"), "full: " + x.EndReason);
        Check(hw.Captures == 1, "refused players never cause a capture");
    }
    static void WaitsUntilHostIsReady()
    {
        var hw = new FakeWorld { Can = false }; var gw = new FakeWorld(); using var h = Host(hw, out int p); using var g = Join(gw, p);
        Check(Pump(() => g.Phase == Phase.WaitingForWorld, h, g), "guest waits");
        for (int i = 0; i < 50; i++) { h.Tick(); g.Tick(); Thread.Sleep(1); }
        Check(gw.Loaded == null, "no world while host is loading");
        hw.Can = true; Check(Pump(() => gw.Loaded != null, h, g), "world sent when host is ready");
    }
    static void GarbageIsDropped()
    {
        var hw = new FakeWorld(); var gw = new FakeWorld(); using var h = Host(hw, out int p); using var g = Join(gw, p); Enter(h, g, gw);
        var rnd = new Random(1);
        for (int i = 0; i < 300; i++)
        {
            using var c = new TcpClient("127.0.0.1", p); var s = c.GetStream();
            var body = new byte[rnd.Next(1, 60)]; rnd.NextBytes(body); if (i % 2 == 0) body[0] = (byte)rnd.Next(0, 9);
            try { s.Write(BitConverter.GetBytes(i % 10 == 0 ? rnd.Next() : body.Length)); s.Write(body); } catch (IOException) { }
            h.Tick();
        }
        Check(Pump(() => { g.SendPose(new Pose { X = 9 }); return h.Remotes.Count == 1 && h.Remotes.Values.First().Pose.X == 9; }, h, g), "real guest unaffected by garbage");
        g.SendPose(new Pose { X = float.NaN }); for (int i = 0; i < 30; i++) { h.Tick(); Thread.Sleep(1); }
        Check(h.Remotes.Values.First().Pose.X == 9, "NaN position ignored");
    }
    static void OldPosesIgnored()
    {
        var t = new Queue<LinkEvent>(); var net = new Scripted(t); var s = new Session(false, net, new FakeWorld(), "1", "g", "G");
        void In(byte[] d) => t.Enqueue(new LinkEvent { Kind = LinkEventKind.Data, Link = 1, Data = d });
        t.Enqueue(new LinkEvent { Kind = LinkEventKind.Connected, Link = 1 });
        In(Wire.Welcome(1, "H")); In(Wire.PoseOf(0, "H", new Pose { Seq = 5, X = 5 })); In(Wire.PoseOf(0, "H", new Pose { Seq = 4, X = 4 }));
        s.Tick(); Check(s.Remotes[0].Pose.X == 5, "late pose ignored");
    }
    class Scripted : ITransport
    {
        readonly Queue<LinkEvent> q; public Scripted(Queue<LinkEvent> q) { this.q = q; }
        public bool TryNext(out LinkEvent e) => q.TryDequeue(out e);
        public void Send(int l, byte[] m, bool r) { } public void Close(int l) { } public int Backlog(int l) => 0; public void Dispose() { }
    }
    static void GameMessages()
    {
        var gw = new FakeWorld(); using var h = Host(new FakeWorld(), out int p); using var g = Join(gw, p);
        string atHost = null, atGuest = null; int ready = -1, left = -1;
        h.PlayerReady += i => ready = i; h.PlayerLeft += i => left = i;
        h.GameMessage += (from, k, r) => { if (k == 9) throw new Exception("boom"); atHost = from + ":" + k + ":" + r.ReadString(); };
        g.GameMessage += (from, k, r) => atGuest = from + ":" + k + ":" + r.ReadString();
        Enter(h, g, gw); Check(Pump(() => ready == 1, h, g), "host hears ready");
        g.SendGame(9, w => { }); g.SendGame(3, w => w.Write("hi")); h.SendGame(4, w => w.Write("yo"));
        Check(Pump(() => atHost == "1:3:hi" && atGuest == "0:4:yo", h, g), "messages both ways, a failing one is skipped: " + atHost + " " + atGuest);
        g.Dispose(); Check(Pump(() => left == 1, h), "host hears leaving");
    }
    // Three players spend from one wallet with random delays. The total must come out exactly right.
    static void WalletNeverLosesMoney()
    {
        for (int seed = 0; seed < 200; seed++)
        {
            var rnd = new Random(seed); int cash = 100, card = 50, truth = 150;
            var g = new[] { new GuestWallet(), new GuestWallet() }; var last = new uint[2];
            var up = new[] { new Queue<(uint s, int a, int b)>(), new Queue<(uint s, int a, int b)>() };
            var down = new[] { new Queue<(int, int, uint)>(), new Queue<(int, int, uint)>() };
            void Tell() { for (int i = 0; i < 2; i++) down[i].Enqueue((cash, card, last[i])); }
            foreach (var x in g) x.FromHost(cash, card, 0);
            for (int step = 0; step < 400; step++)
            {
                int i = rnd.Next(2);
                switch (rnd.Next(4))
                {
                    case 0: int d = rnd.Next(-40, 41); if (d < 0 && g[i].Cash < -d) break; truth += d; up[i].Enqueue((g[i].Add(d, 0), d, 0)); break;
                    case 1: int m = rnd.Next(1, 20); if (cash >= m) { cash -= m; card += m; Tell(); } break; // Host pays into the card.
                    case 2: if (up[i].TryDequeue(out var u)) { cash += u.a; card += u.b; last[i] = u.s; Tell(); } break;
                    case 3: if (down[i].TryDequeue(out var s)) g[i].FromHost(s.Item1, s.Item2, s.Item3); break;
                }
            }
            for (int i = 0; i < 2; i++) while (up[i].TryDequeue(out var u)) { cash += u.a; card += u.b; last[i] = u.s; Tell(); }
            for (int i = 0; i < 2; i++) while (down[i].TryDequeue(out var s)) g[i].FromHost(s.Item1, s.Item2, s.Item3);
            if (cash + card != truth || g.Any(x => x.Cash != cash || x.Card != card || x.Unconfirmed != 0)) { Check(false, "seed " + seed); return; }
        }
    }
    static void Locks()
    {
        var l = new LockTable();
        Check(l.Acquire("a", 1, 0, 5) && !l.Acquire("a", 2, 1, 5), "second player is refused");
        Check(l.Acquire("a", 1, 2, 5), "owner may ask again");
        l.Release("a", 2); Check(!l.Acquire("a", 2, 3, 5), "only the owner can release");
        Check(l.Acquire("a", 2, 8, 5), "a lock runs out");
        l.Acquire("b", 2, 8, 5); l.ReleaseAll(2); Check(l.Count == 0 && l.Acquire("a", 1, 8, 5), "leaving frees everything");
    }
    static void SplitMessages()
    {
        var rnd = new Random(3); var j = new Chunks.Joiner();
        foreach (int n in new[] { 1, 5, Chunks.Size - 1, Chunks.Size, Chunks.Size + 1, Chunks.Size * 3, 1500000 })
        {
            var m = new byte[n]; rnd.NextBytes(m); byte[] got = null; int parts = 0;
            foreach (var p in Chunks.Split(m)) { Check(got == null, "complete too early"); var a = j.Add(Chunks.Alone(new byte[] { 7, 8 })); Check(a.Length == 2 && a[0] == 7, "a single message between parts"); got = j.Add(p); parts++; Check(p.Length <= Chunks.Size + 1, "part fits"); }
            Check(got != null && got.SequenceEqual(m), "size " + n + " in " + parts + " parts");
        }
    }
    static void FullPipe()
    {
        int room = 3; var got = new List<byte>();
        var o = new Outbox(p => { if (room == 0) return SendResult.Full; room--; got.Add(p[0]); return SendResult.Sent; });
        for (byte i = 0; i < 10; i++) o.Add(new[] { i });
        Check(got.Count == 3 && o.Waiting == 7, "a full pipe keeps the rest");
        room = 2; o.Flush(); room = 99; o.Add(new byte[] { 10 });
        Check(o.Waiting == 0 && got.SequenceEqual(Enumerable.Range(0, 11).Select(i => (byte)i)), "everything arrives in order");
    }
    static void PicturesInPieces()
    {
        var a = new byte[100000]; var b = new byte[PieceSender.Size]; new Random(5).NextBytes(a); new Random(6).NextBytes(b);
        var s = new PieceSender(); var r = new PieceReceiver(); var got = new List<byte[]>(); int busy = 0, sent = 0;
        s.Add(1, "a", a); s.Add(1, "b", b); s.Add(1, "a", a); s.Add(2, "b", b); Check(s.Waiting == 3, "the same picture waits once");
        void Go() => s.Tick(id => busy, (id, p) => { sent++; Check(p.Data.Length <= PieceSender.Size, "small"); var w = r.Add(id, p, 1000000); if (w != null) got.Add(w); });
        busy = PieceSender.Quiet + 1; Go(); Check(sent == 0, "waits while the line is busy");
        busy = 0; for (int i = 0; i < 20; i++) Go();
        Check(s.Waiting == 0 && got.Count == 3 && got.Any(x => x.SequenceEqual(a)) && got.Count(x => x.SequenceEqual(b)) == 2, "complete, for both players");
        s.Add(1, "a", a); Go(); s.Forget(1); Check(s.Waiting == 0, "forgotten when the player leaves"); s.Add(1, "b", b); got.Clear(); Go(); Check(got.Count == 1, "a half one does not disturb the next");
        Piece P(string n, int total, int at, int len) => new Piece { Name = n, Total = total, At = at, Data = new byte[len] };
        Check(r.Add(9, P("x", 50, 10, 5), 100) == null && r.Add(9, P("x", 5, 0, 10), 100) == null && r.Add(9, P("x", 200, 0, 10), 100) == null && r.Add(9, P("x", -1, 0, 1), 100) == null && r.Add(9, P("x", 20, int.MaxValue, 10), 100) == null, "nonsense is dropped");
    }
    static void ReadyFault()
    {
        var gw = new FakeWorld(); var h = Host(new FakeWorld(), out int p); h.PlayerReady += _ => throw new ArgumentNullException("odd world"); using var g = Join(gw, p); Enter(h, g, gw);
        Pump(() => false, h, g);
        Check(g.Phase == Phase.Playing && h.Phase == Phase.Playing, "an error while telling a new player everything does not put them out");
        h.Dispose();
    }
    static void HostGone()
    {
        var gw = new FakeWorld(); var h = Host(new FakeWorld(), out int p); using var g = Join(gw, p); Enter(h, g, gw); h.Dispose();
        Check(Pump(() => g.Phase == Phase.Ended, g), "guest notices host leaving");
    }
    static void TwoChangesAtOnce()
    {
        var L = new Func<string, List<string>>(x => x.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList());
        Check(string.Join(" ", Merge.Set(L("a b"), L("a b c"), L("a b d"))) == "a b c d", "both additions stay");
        Check(string.Join(" ", Merge.Set(L("a b"), L("a"), L("a b d"))) == "a d", "a removal stays");
        Check(Merge.Value("5", "7", "8", true) == "10" && Merge.Value("5", "6", "6", true) == "7" && Merge.Value("5", "6", "6") == "6" && Merge.Value("5", "5", "8") == "8" && Merge.Value("5", "7", "5") == "7" && Merge.Value("", "1", "") == "1", "numbers add up");
        string F(string first, string rest) => first + string.Concat(Enumerable.Repeat(":0", 26)) + ":" + rest;
        Check(Merge.Quests(F("1", "x=1,y=2"), F("2", "x=2,y=2"), F("1", "x=1,y=3,z=1"), _ => true) == F("2", "x=2,y=3,z=1"), "quest record");
        Check(Merge.Quests(F("1", ""), F("2", "n=1,c=1"), F("2", "n=1,c=1"), n => n == "c") == F("2", "c=2,n=1"), "the same step twice is one step, a counter counts twice");
        Check(Merge.Quests("0", "1", "0", _ => false) == "1", "short record");
        Check(Merge.Quests(F("1", "p=1"), F("1", "p=3"), F("1", "p=5"), _ => false, bits: n => n == "p") == F("1", "p=7"), "two pieces of furniture placed at once: both stay");
        Check(Merge.Own(F("1", "a=1,k=3,b=2"), F("9", "k=1,c=5"), n => n == "k") == F("1", "a=1,b=2,k=1") && Merge.Own(F("1", "k=3"), "", n => n == "k") == F("1", "") && Merge.Own("x", "", _ => true) == "x", "what belongs to one player is not shared");
        Check(Merge.Bits("3", "2", "7") == "6", "one takes a piece away while the other places one");
    }
    static void SlowConnection()
    {
        double now = 0; int port;
        var ht = new LaggyTransport(TcpTransport.Host(0), () => now) { Delay = 100, Jitter = 80, Loss = 0.3 };
        ht.Dispose();
        var inner = TcpTransport.Host(0); port = inner.Port;
        ht = new LaggyTransport(inner, () => now) { Delay = 100, Jitter = 80, Loss = 0.3 };
        var hw = new FakeWorld(); var gw = new FakeWorld();
        using var h = new Session(true, ht, hw, "1", "g", "Host");
        using var g = new Session(false, new LaggyTransport(TcpTransport.Join(port), () => now) { Delay = 100, Jitter = 80, Loss = 0.3 }, gw, "1", "g", "Guest");
        bool Run(Func<bool> until) => Pump(() => { now += 0.02; return until(); }, h, g);
        Check(Run(() => gw.Loaded != null), "world arrives"); g.WorldLoaded();
        var got = new List<int>(); bool ready = false; h.PlayerReady += _ => ready = true; g.GameMessage += (_, k, r) => got.Add(r.ReadInt32());
        Check(Run(() => ready), "ready arrives");
        for (int i = 0; i < 200; i++) { int n = i; h.SendGame(1, w => w.Write(n)); h.SendPose(new Pose { X = i }); now += 0.001; }
        Check(Run(() => got.Count == 200), "nothing reliable is lost: " + got.Count);
        Check(got.SequenceEqual(Enumerable.Range(0, 200)), "and it stays in order"); Check(ht.Dropped > 20 && g.Remotes.Count == 1, "positions do get lost: " + ht.Dropped);
        using var bad = new Session(false, TcpTransport.Join(port), new FakeWorld(), "2", "g", "Old");
        Check(Pump(() => { now += 0.02; return bad.Phase == Phase.Ended; }, h, g, bad) && bad.EndReason.Contains("mod version"), "a refusal arrives before the link closes: " + bad.EndReason);
    }
    static int Main()
    {
        foreach (var t in new Action[] { JoinAndSee, ThreePlayersAndLeave, Refusals, WaitsUntilHostIsReady, GarbageIsDropped, OldPosesIgnored, GameMessages, WalletNeverLosesMoney, Locks, SplitMessages, FullPipe, PicturesInPieces, ReadyFault, HostGone, TwoChangesAtOnce, SlowConnection })
        {
            int before = fails;
            try { t(); } catch (Exception e) { fails++; Console.WriteLine("    " + e); }
            Console.WriteLine((fails == before ? "PASS " : "FAIL ") + t.Method.Name);
        }
        Console.WriteLine(fails == 0 ? "ALL PASS" : fails + " FAILED"); return fails == 0 ? 0 : 1;
    }
}
