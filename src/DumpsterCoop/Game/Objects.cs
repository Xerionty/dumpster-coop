using System;
using System.Collections.Generic;
using System.IO;
using DDS.SaveSystem;
using DumpsterCoop.Net;
using DDS.FleaMarket;
using HarmonyLib;
using UnityEngine;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// Loose items, bags, open totes, heavy objects and dropped pocket items. Every object has a key that all players use.
    /// Whoever last held an object moves it; the others show a copy without physics.
    /// Picking up hides the others' copies, so an object can never be in two hands.
    /// </summary>
    internal sealed class Objects
    {
        private enum Type : byte { Item = 1, Bag, Tote, Heavy, Pocket }

        [Serializable]
        private sealed class State
        {
            public Vector3 pos;
            public Quaternion rot;
            public string body = "";       // Contents, as the game saves them.
            public int anchor;             // 0 loose, 1 rack, 2 truck bed.
            public string vehicle = "";
            public Vector3 localPos;
            public Quaternion localRot;
            public int slot;
        }

        private sealed class Obj
        {
            public string Key;
            public Type Type;
            public Component C;
            public int Holder = -1;
            public int Owner;              // Who moves it.
            public State Last;
            public string LastBody = "";
            public bool Hidden;
            public int Look;               // Spreads the content checks over time.
            public float Born;             // When another player made it.
        }

        private readonly WorldSync sync;
        private readonly Dictionary<string, Obj> byKey = new Dictionary<string, Obj>();
        private readonly Dictionary<Component, Obj> byComponent = new Dictionary<Component, Obj>();
        private readonly List<Obj> scratch = new List<Obj>();
        private int counter, turn;
        private float nextScan, nextMove;
        private bool open;
        private const int Types = 5;
        private readonly Dictionary<int, string> carried = new Dictionary<int, string>(); // The open tote each other player has in hand.
        private readonly Dictionary<int, string> pockets = new Dictionary<int, string>(); // Host: what each guest has in their pockets.
        private string lastPockets = "";
        private float nextPockets;
        private bool pocketsChanged;
        private void PocketsChanged() => pocketsChanged = true;
        private ToteData lastTote;
        private int lastToteCount = -1;
        private string lastToteJson = "";
        private float nextTote;

        internal Objects(WorldSync s) { sync = s; }

        internal int Count => byKey.Count;
        private int Me => sync.Me;

        internal string KeyOf(Component c) => c != null && byComponent.TryGetValue(c, out Obj o) ? o.Key : "";
        private readonly HashSet<Component> usedUp = new HashSet<Component>();

        /// <summary>It is gone for everyone, although this PC still shows it for a moment.</summary>
        internal void UsedUp(Component c)
        {
            if (!byComponent.TryGetValue(c, out Obj o)) return;
            Forget(o);
            usedUp.RemoveWhere(x => x == null);
            usedUp.Add(c);
            sync.Session.SendGame((byte)Kind.ObjGone, w => w.Write(o.Key));
        }

        /// <summary>The game here has just moved things on purpose, also things of others. Keep them where they are now.</summary>
        internal void KeepMoved()
        {
            foreach (Obj o in new List<Obj>(byKey.Values))
            {
                if (o.C == null || o.Hidden || o.Holder != -1 || o.Owner == Me || o.Last.anchor != 0 || (o.C.transform.position - o.Last.pos).sqrMagnitude < 0.0001f) continue;
                o.Owner = Me;
                SendState(o, -1);
            }
        }

        internal void SendNow(Component c) { if (byComponent.TryGetValue(c, out Obj o)) SendState(o, -1); }

        internal bool IsMine(Component c) => c == null || !byComponent.TryGetValue(c, out Obj o) || o.Owner == Me;

        /// <summary>True if another player holds something that contains this text, such as the id of an ad.</summary>
        internal bool WithSomeone(string id)
        {
            foreach (string json in carried.Values) if (json.Contains(id)) return true;
            foreach (Obj o in byKey.Values) if (o.Hidden && o.LastBody.Contains(id)) return true;
            return false;
        }

        /// <summary>Heavy things that other players have in their hands.</summary>
        internal IEnumerable<HeavyItem> HeaviesWithSomeone() { foreach (Obj o in byKey.Values) if (o.Hidden && o.C is HeavyItem h && h != null) yield return h; }
        /// <summary>Heavy things that another player touched last.</summary>
        internal IEnumerable<HeavyItem> HeaviesOfOthers() { foreach (Obj o in byKey.Values) if (o.Owner != Me && o.C is HeavyItem h && h != null) yield return h; }

        internal int HeavyWithSomeone(string name)
        {
            int n = 0;
            foreach (Obj o in byKey.Values) if (o.Hidden && o.C is HeavyItem h && h.DisplayName == name) n++;
            return n;
        }

        internal Component Find(string key) => byKey.TryGetValue(key, out Obj o) ? o.C : null;

        internal string Dump()
        {
            var lines = new List<string>();
            foreach (Obj o in byKey.Values)
            {
                if (o.C == null) continue;
                Vector3 p = o.C.transform.position;
                lines.Add(o.Key + " | " + o.Type + " | holder " + o.Holder + " | " + (o.Holder >= 0 ? "held" :
                    Mathf.Round(p.x * 5) / 5 + " " + Mathf.Round(p.y * 5) / 5 + " " + Mathf.Round(p.z * 5) / 5) + " | " + Body(o.Type, o.C));
            }
            lines.Sort(string.CompareOrdinal);
            return string.Join("\n", lines);
        }

        // ---- finding and reading objects

        private static string StaticKey(HeavyItem h) => "h:" + SaveableIdentity.IdFor(h);

        /// <summary>Parcels of the parcel round. Every PC makes its own from the job, so the number is the key. The job decides when they go.</summary>
        private const string JobKey = "job:";
        private static bool IsParcel(Component c) => c is HeavyItem && c.GetComponent<RuntimeHeavyItem>() == null && c.TryGetComponent(out KargoPaketi p) && p.no > 0;

        private static bool IsRuntime(HeavyItem h) => h.GetComponent<RuntimeHeavyItem>() != null || RuntimeHeavyItem.CalismaAni(h.name);

        private static bool Eligible(Type t, Component c)
        {
            switch (t)
            {
                case Type.Item:
                    var g = (GarbageItem)c;
                    return g.IsLive && g.GetComponentInParent<ShopShelf>() == null && g.GetComponentInParent<GarbageBag>() == null;
                case Type.Heavy:
                    var h = (HeavyItem)c;
                    if (IsParcel(h)) return true;
                    if (h.GetComponent<TezgahSergi>() != null) return true;
                    if (h.GetComponent<KayitDisiEsya>() != null) return false;
                    if (IsRuntime(h)) RuntimeHeavyItem.OtomatikIsaretle(h);
                    return !IsRuntime(h) || h.GetComponent<RuntimeHeavyItem>() != null;
                case Type.Pocket: return ((PocketDrop)c).item != null;
                default: return true;
            }
        }

        private static Component[] FindAll(Type t)
        {
            switch (t)
            {
                case Type.Item: return UnityEngine.Object.FindObjectsByType<GarbageItem>(FindObjectsSortMode.None);
                case Type.Bag: return UnityEngine.Object.FindObjectsByType<GarbageBag>(FindObjectsSortMode.None);
                case Type.Tote: return UnityEngine.Object.FindObjectsByType<WorldTote>(FindObjectsSortMode.None);
                case Type.Pocket: return UnityEngine.Object.FindObjectsByType<PocketDrop>(FindObjectsSortMode.None);
                default: return UnityEngine.Object.FindObjectsByType<HeavyItem>(FindObjectsSortMode.None);
            }
        }

        private static bool HeldByMe(Obj o)
        {
            if (o.Type == Type.Bag) return BagSystem.Instance != null && BagSystem.Instance.Current == o.C;
            if (o.Type == Type.Heavy) return HeavyCarrySystem.Instance != null && HeavyCarrySystem.Instance.HeldItem == o.C;
            return false;
        }

        private static string Body(Type t, Component c)
        {
            switch (t)
            {
                case Type.Item:
                    var g = (GarbageItem)c;
                    return JsonUtility.ToJson(new WorldItemSave { name = g.displayName, condition = (int)g.Condition, value = g.CurrentValue });
                case Type.Bag:
                    var b = (GarbageBag)c;
                    return JsonUtility.ToJson(new WorldBagSave { color = b.ColorIndex, items = b.CaptureItems(), elle = b.Elle });
                case Type.Tote: return JsonUtility.ToJson(((WorldTote)c).data);
                case Type.Pocket: return JsonUtility.ToJson(Pocket.SaveOf(((PocketDrop)c).item));
                default:
                    var h = (HeavyItem)c;
                    if (h.TryGetComponent(out TezgahSergi g2))
                        return JsonUtility.ToJson(new RuntimeHeavySave { key = OnStall, extra = JsonUtility.ToJson(new SergiKayit { ad = g2.ad, deger = g2.deger, taban = g2.taban, tz = g2.tz, sg = g2.sg, islak = g2.islak, kaynak = g2.kaynak, nadirlik = g2.nadirlik }) });
                    // The game draws the condition when it is first asked for, so every PC would draw its own. The first to share it draws.
                    if (h.SaglamlikKayit % 1000 == 0) _ = h.Durumlu;
                    var r = h.GetComponent<RuntimeHeavyItem>();
                    var box = h.GetComponent<ToteBox>();
                    return JsonUtility.ToJson(new RuntimeHeavySave
                    {
                        key = r == null ? Auction.KeyOf(h) : r.templateKey, sg1 = h.SaglamlikKayit, tamirBitis = h.TamirBitis, ekspertizBitis = h.EkspertizBitis,
                        kilitBitis = h.KilitBitis, kasaIci = h.KasaIci ?? "", ob = h.OyuncuBirakti, ug = h.Unutulan, kolRed = h.KoleksiyoncuRedGun,
                        belge = h.EkspertizBelgesi, ilanId = h.IlanId ?? "",
                        extra = box == null ? "" : JsonUtility.ToJson(box.data), kutuAdi = box == null ? "" : box.ad ?? ""
                    });
            }
        }

        private static State Read(Obj o)
        {
            Transform t = o.C.transform;
            var s = new State { pos = t.position, rot = t.rotation, body = Body(o.Type, o.C) };
            var bed = t.GetComponentInParent<VehicleCargoBed>();
            var rack = o.Type == Type.Bag ? t.GetComponentInParent<AtvBagRack>() : null;
            if (bed != null)
            {
                s.anchor = 2; s.vehicle = SaveableIdentity.IdFor(bed);
                s.localPos = VehicleCargoBed.RestLocalPos(t); s.localRot = VehicleCargoBed.RestLocalRot(t);
            }
            else if (rack != null)
            {
                s.anchor = 1; s.vehicle = SaveableIdentity.IdFor(rack);
                s.slot = rack.GetOccupant(0) == (GarbageBag)o.C ? 0 : 1;
            }
            return s;
        }

        // ---- local changes

        internal void Start()
        {
            open = true;
            Pocket.Changed += PocketsChanged;
            foreach (HeavyItem h in UnityEngine.Object.FindObjectsByType<HeavyItem>(FindObjectsSortMode.None))
                if (!IsParcel(h) && !IsRuntime(h) && Eligible(Type.Heavy, h) && !byKey.ContainsKey(StaticKey(h))) Register(StaticKey(h), Type.Heavy, h, 0);
            if (sync.IsHost) for (int i = 1; i <= Types; i++) Scan((Type)i);
        }

        private Obj Register(string key, Type t, Component c, int owner)
        {
            var o = new Obj { Key = key, Type = t, C = c, Owner = owner };
            byKey[key] = o;
            byComponent[c] = o;
            o.Last = Read(o);
            o.LastBody = o.Last.body;
            return o;
        }

        private void Forget(Obj o)
        {
            if (byKey.TryGetValue(o.Key, out Obj now) && now == o) byKey.Remove(o.Key);
            byComponent.Remove(o.C);
        }

        private void Scan(Type t)
        {
            foreach (Component c in FindAll(t))
            {
                if (byComponent.ContainsKey(c) || usedUp.Contains(c) || !Eligible(t, c)) continue;
                if (IsParcel(c))
                {
                    string key = JobKey + c.GetComponent<KargoPaketi>().no;
                    if (byKey.TryGetValue(key, out Obj old)) Forget(old);
                    Obj parcel = Register(key, t, c, 0);
                    if (sync.IsHost) SendState(parcel, -1);
                    continue;
                }
                Obj o = Register(Me + ":" + ++counter, t, c, Me);
                if (HeldByMe(o)) o.Holder = Me;
                SendState(o, -1);
            }
        }

        internal void Tick()
        {
            float now = Time.unscaledTime;
            if (now >= nextMove)
            {
                nextMove = now + 0.08f;
                TellCarried(); // Before Check, which reports the picked up tote as gone.
                if (!sync.IsHost && (pocketsChanged || now >= nextPockets)) { pocketsChanged = false; nextPockets = now + 1f; TellPockets(); }
                Check();
            }
            if (now >= nextScan)
            {
                nextScan = now + 0.08f;
                turn = turn % Types + 1;
                Scan((Type)turn);
            }
        }

        /// <summary>
        /// An open tote in the hands is not an object in the world. The host keeps a copy of a guest's tote,
        /// so that it stays behind if the guest leaves. The others use it to show what is in the hands.
        /// </summary>
        private void TellCarried()
        {
            ToteData t = ToteSystem.Current;
            if (t != null && t.items.Count == 0 && !ToteHold.IsHolding) t = null;
            int count = t == null ? -1 : t.items.Count;
            if (t == lastTote && count == lastToteCount && Time.unscaledTime < nextTote) return;
            nextTote = Time.unscaledTime + 1f;
            string json = t == null ? "" : JsonUtility.ToJson(t);
            bool put = t != lastTote;
            lastTote = t; lastToteCount = count;
            if (json == lastToteJson) return;
            lastToteJson = json;
            if (put) { Scan(Type.Tote); Scan(Type.Heavy); } // Put down or closed: the host must know the new object first.
            sync.Session.SendGame((byte)Kind.Carried, w => { w.Write(sync.Me); w.Write(json); });
        }

        internal void OnCarried(int from, int who, string json)
        {
            if (sync.IsHost) who = from;
            if (json == "") carried.Remove(who); else carried[who] = json;
            if (sync.IsHost) sync.Session.SendGame((byte)Kind.Carried, w => { w.Write(who); w.Write(json); }, from);
        }

        /// <summary>The host remembers a guest's pockets, so that snacks and medicine stay in the world when the guest leaves.</summary>
        private void TellPockets()
        {
            PocketSave p = Pocket.CaptureSave();
            p.drops.Clear();
            p.items.RemoveAll(x => x.empty);
            p.bag.RemoveAll(x => x.empty);
            string json = p.items.Count + p.bag.Count == 0 ? "" : JsonUtility.ToJson(p);
            if (json == lastPockets) return;
            lastPockets = json;
            Scan(Type.Pocket); // Dropped just now: the host must know the new object first.
            sync.Session.SendGame((byte)Kind.Pockets, w => w.Write(json));
        }

        internal void OnPockets(int from, string json) { if (json == "") pockets.Remove(from); else pockets[from] = json; }

        internal string DumpPockets()
        {
            var l = new List<string>();
            foreach (var kv in pockets) l.Add(kv.Key + " " + kv.Value);
            return string.Join("\n", l);
        }

        private static List<PocketDropSave> AsDrops(string json, Vector3 at)
        {
            var p = JsonUtility.FromJson<PocketSave>(json);
            p.items.AddRange(p.bag);
            var l = new List<PocketDropSave>();
            for (int i = 0; i < p.items.Count; i++)
            {
                // Side by side in rings, so that they do not push each other away.
                float turn = i * 1.05f, far = 0.45f + i / 6 * 0.3f;
                l.Add(new PocketDropSave
                {
                    item = p.items[i], x = at.x + Mathf.Cos(turn) * far, y = at.y + 0.3f, z = at.z + Mathf.Sin(turn) * far, yaw = 0f,
                    scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name
                });
            }
            return l;
        }

        // ---- what other players have in their hands

        /// <summary>Changes when another player takes or puts away something. Empty: free hands.</summary>
        internal string HoldingKey(int id)
        {
            if (carried.TryGetValue(id, out string tote)) return "tote " + tote;
            foreach (Obj o in byKey.Values) if (o.Holder == id && o.C != null) return o.Key + " " + o.LastBody;
            return "";
        }

        internal GameObject BuildHeld(int id, Transform parent)
        {
            GameObject copy = null;
            if (carried.TryGetValue(id, out string tote)) copy = ToteHold.BuildOpenVisual(JsonUtility.FromJson<ToteData>(tote), parent);
            else
                foreach (Obj o in byKey.Values)
                    if (o.Holder == id && o.C != null)
                    {
                        copy = UnityEngine.Object.Instantiate(o.C.gameObject, parent);
                        copy.name = o.C.name;
                        copy.SetActive(true);
                        break;
                    }
            if (copy != null) PileDigStage.StripToVisual(copy, false);
            return copy;
        }

        private void Check()
        {
            scratch.Clear();
            scratch.AddRange(byKey.Values);
            foreach (Obj o in scratch)
            {
                if (o.C == null)
                {
                    // It is gone on this PC and nobody told us: this player used it up, sold it or packed it.
                    Forget(o);
                    if (!o.Key.StartsWith(JobKey, StringComparison.Ordinal)) sync.Session.SendGame((byte)Kind.ObjGone, w => w.Write(o.Key));
                    continue;
                }
                if (o.Hidden) continue;
                bool held = HeldByMe(o);
                if (held != (o.Holder == Me))
                {
                    o.Holder = held ? Me : -1;
                    o.Owner = Me;
                    SendState(o, -1);
                    continue;
                }
                if (held)
                {
                    string b = Body(o.Type, o.C);
                    if (b != o.LastBody) SendState(o, -1);
                    continue;
                }
                Transform t = o.C.transform;
                bool moved = (t.position - o.Last.pos).sqrMagnitude > 0.0004f || Quaternion.Angle(t.rotation, o.Last.rot) > 2f;
                if (o.Owner != Me && (!moved || o.Last.anchor != 0))
                {
                    if (o.Last.anchor == 2 && Anchor(o, t) == 0 && o.Look % 8 == 0) Place(o); // It came off the truck on this PC only.
                    CheckBody(o);
                    continue;
                }
                int anchor = Anchor(o, t);
                if (anchor != o.Last.anchor) { o.Owner = Me; SendState(o, -1); continue; }
                if (o.Owner != Me)
                {
                    // The game here moved something that another PC decides about, for example out from under a vehicle.
                    if (++o.Look % 8 == 0) Place(o);
                    continue;
                }
                if (anchor == 0 && o.Owner == Me && FellOut(o, t)) moved = true;
                // Small moves are not worth a message each, but the place where it comes to rest is.
                bool rest = !moved && o.Look % 8 == 0 && (t.position - o.Last.pos).sqrMagnitude > 0.000004f;
                if ((moved || rest) && anchor == 0 && o.Owner == Me)
                {
                    o.Last.pos = t.position; o.Last.rot = t.rotation;
                    sync.Session.SendGame((byte)Kind.ObjMove, w => WriteMove(w, o));
                }
                CheckBody(o);
            }
        }

        /// <summary>In a few places small things fall through the ground, forever. Put them back at this player's feet.</summary>
        private static bool FellOut(Obj o, Transform t)
        {
            if (!GameWorld.TryPose(out var me) || t.position.y > me.Y - 40f) return false;
            var rb = t.GetComponent<Rigidbody>();
            if (rb == null || rb.isKinematic) return false;
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.position = t.position = new Vector3(me.X, me.Y + 0.6f, me.Z);
            Plugin.Out.LogInfo("put back " + o.Key + ", it fell out of the world");
            return true;
        }

        private static int Anchor(Obj o, Transform t) =>
            t.parent == null ? 0 : t.GetComponentInParent<VehicleCargoBed>() != null ? 2 : o.Type == Type.Bag && t.GetComponentInParent<AtvBagRack>() != null ? 1 : 0;

        private void CheckBody(Obj o)
        {
            // Contents rarely change on the ground; look at a tenth of the objects each time.
            if (++o.Look % 8 != 0) return;
            if (Body(o.Type, o.C) != o.LastBody) SendState(o, -1);
        }

        private static void WriteMove(BinaryWriter w, Obj o)
        {
            w.Write(o.Key);
            w.Write(o.Last.pos.x); w.Write(o.Last.pos.y); w.Write(o.Last.pos.z);
            w.Write(o.Last.rot.x); w.Write(o.Last.rot.y); w.Write(o.Last.rot.z); w.Write(o.Last.rot.w);
        }

        private void SendState(Obj o, int except, int only = -1)
        {
            if (!o.Hidden && o.C != null) o.Last = Read(o);
            o.LastBody = o.Last.body;
            string json = JsonUtility.ToJson(o.Last);
            Action<BinaryWriter> body = w => { w.Write(o.Key); w.Write((byte)o.Type); w.Write(o.Holder); w.Write(o.Owner); w.Write(json); };
            if (only >= 0) sync.Session.SendGameTo(only, (byte)Kind.ObjState, body);
            else sync.Session.SendGame((byte)Kind.ObjState, body, except);
        }

        internal void SendAllTo(int id)
        {
            foreach (Obj o in new List<Obj>(byKey.Values)) if (o.C != null) SendState(o, -1, id);
            foreach (var kv in carried) sync.Session.SendGameTo(id, (byte)Kind.Carried, w => { w.Write(kv.Key); w.Write(kv.Value); });
            if (lastToteJson != "") sync.Session.SendGameTo(id, (byte)Kind.Carried, w => { w.Write(0); w.Write(lastToteJson); });
        }

        // ---- changes from other players

        internal bool CanTake(string key, int who) => byKey.TryGetValue(key, out Obj o) && o.C != null && (o.Holder == -1 || o.Holder == who) && !Merging.Has(o.C.gameObject) && !sync.Sorting.Taken(key, who);

        internal void LookForTotes() { if (open) { Scan(Type.Tote); Scan(Type.Bag); } }

        /// <summary>Host: bags and boxes that the tidying has to leave alone.</summary>
        internal IEnumerable<Component> InUseByOthers()
        {
            foreach (Obj o in byKey.Values)
                if (o.C != null && o.Type != Type.Item && o.Type != Type.Pocket && (o.Holder > 0 || Time.unscaledTime - o.Born < 2f || sync.Sorting.Taken(o.Key, 0) || sync.Claims.Reserved("obj:" + o.Key))) yield return o.C;
        }

        /// <summary>Host: a guest was just told that they may take this.</summary>
        internal bool Reserved(GameObject go)
        {
            foreach (Obj o in byKey.Values) if (o.C != null && o.C.gameObject == go) return o.Holder > 0 || sync.Claims.Reserved("obj:" + o.Key) || sync.Sorting.Taken(o.Key, 0);
            return false;
        }

        internal void OnState(int from, BinaryReader r)
        {
            string key = r.ReadString();
            var type = (Type)r.ReadByte();
            int holder = r.ReadInt32(), owner = r.ReadInt32();
            var s = JsonUtility.FromJson<State>(r.ReadString());
            if (sync.IsHost) { owner = from; if (holder != -1) holder = from; }

            byKey.TryGetValue(key, out Obj o);
            if ((o == null || o.C == null) && key.StartsWith(JobKey, StringComparison.Ordinal))
            {
                Scan(Type.Heavy); // Just made by the job here.
                if (!byKey.TryGetValue(key, out o) || o.C == null) return;
            }
            if (sync.IsHost && o != null && o.Holder != -1 && o.Holder != from) return; // Someone else has it.
            if (o == null || o.C == null)
            {
                Component c = Create(type, s);
                if (c == null) { Plugin.Out.LogWarning("could not create " + type + " " + key + ": " + s.body); return; }
                if (o != null) Forget(o);
                o = Register(key, type, c, owner);
                o.Born = Time.unscaledTime;
            }
            else if (s.body != o.LastBody) ApplyBody(o, s.body);
            o.Holder = holder;
            o.Owner = owner;
            o.Last = s;
            o.LastBody = s.body;
            Place(o);
            if (sync.IsHost)
            {
                sync.Claims.OnRelease(from, "obj:" + key);
                SendState(o, from);
            }
        }

        internal void OnMove(int from, BinaryReader r)
        {
            string key = r.ReadString();
            var p = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            var q = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            if (!byKey.TryGetValue(key, out Obj o) || o.C == null || o.Holder != -1) return;
            if (sync.IsHost && o.Owner != from) return;
            if (float.IsNaN(p.x + p.y + p.z + q.x + q.y + q.z + q.w)) return;
            o.Last.pos = p; o.Last.rot = q;
            Place(o);
            if (sync.IsHost) sync.Session.SendGame((byte)Kind.ObjMove, w => WriteMove(w, o), from);
        }

        internal void OnGone(int from, BinaryReader r)
        {
            string key = r.ReadString();
            if (!byKey.TryGetValue(key, out Obj o)) return;
            if (sync.IsHost && o.Holder != -1 && o.Holder != from) return;
            Forget(o);
            if (o.C != null) UnityEngine.Object.Destroy(o.C.gameObject);
            if (sync.IsHost)
            {
                sync.Claims.OnRelease(from, "obj:" + key);
                sync.Session.SendGame((byte)Kind.ObjGone, w => w.Write(key), from);
            }
        }

        private static readonly System.Reflection.MethodInfo SpawnDrop = AccessTools.Method(typeof(PocketDrop), "Spawn");

        private static Component Create(Type t, State s)
        {
            switch (t)
            {
                case Type.Item:
                    var i = JsonUtility.FromJson<WorldItemSave>(s.body);
                    GarbageItem g = GarbageItem.SpawnForRestore(i.name, s.pos, s.rot, i.condition, i.value);
                    if (g != null) g.despawnSeconds = 0f; // Its owner decides when it disappears.
                    return g;
                case Type.Bag:
                    var b = JsonUtility.FromJson<WorldBagSave>(s.body);
                    GarbageBag bag = BagSystem.Instance == null ? null : BagSystem.Instance.SpawnBagForRestore(b.color, s.pos, s.rot);
                    if (bag != null) { bag.ApplyItems(b.items); bag.Elle = b.elle; bag.GetComponent<BagVisual>()?.Refresh(); }
                    return bag;
                case Type.Tote: return ToteHold.SpawnGround(JsonUtility.FromJson<ToteData>(s.body), s.pos, s.rot);
                case Type.Heavy:
                    var h = JsonUtility.FromJson<RuntimeHeavySave>(s.body);
                    if (h.key == OnStall)
                    {
                        var d = JsonUtility.FromJson<SergiKayit>(h.extra);
                        TezgahSergi laid = TezgahSergi.Kur(d.ad, d.deger, d.taban, d.tz, d.sg, d.islak, d.kaynak, d.nadirlik, s.pos, s.rot.eulerAngles.y);
                        if (laid == null) return null;
                        laid.transform.SetPositionAndRotation(s.pos, s.rot);
                        return laid.GetComponent<HeavyItem>();
                    }
                    if (h.key.StartsWith(Auction.LootKey, StringComparison.Ordinal))
                    {
                        HeavyItem loot = Auction.Create(h.key, s.pos, s.rot);
                        if (loot != null) ApplyHeavy(loot, h);
                        return loot;
                    }
                    HeavyItem template = RuntimeHeavyItem.FindTemplate(h.key);
                    if (template == null) return null;
                    GameObject go = UnityEngine.Object.Instantiate(template.gameObject, s.pos, s.rot);
                    go.name = h.key;
                    HeavyItem.BoyDuzelt(go);
                    go.SetActive(true);
                    foreach (Transform x in go.GetComponentsInChildren<Transform>(true)) x.gameObject.isStatic = false;
                    RuntimeHeavyItem.Mark(go, h.key);
                    HeavyItem item = go.GetComponent<HeavyItem>();
                    ApplyHeavy(item, h);
                    return item;
                case Type.Pocket:
                    Pocket.Item thing = Pocket.FromSave(JsonUtility.FromJson<PocketItemSave>(s.body));
                    return thing == null ? null : (Component)SpawnDrop.Invoke(null, new object[] { thing, s.pos, s.rot.eulerAngles.y });
                default: return null;
            }
        }

        /// <summary>A small thing laid out on the stall at the flea market.</summary>
        private const string OnStall = "stall:";

        private static void ApplyHeavy(HeavyItem i, RuntimeHeavySave h)
        {
            if (h.key == OnStall) return;
            i.SaglamlikKayit = h.sg1; i.TamirBitis = h.tamirBitis; i.EkspertizBitis = h.ekspertizBitis; i.KilitBitis = h.kilitBitis;
            Counters.LockWhileAppraised(i);
            i.KasaIci = h.kasaIci; i.OyuncuBirakti = h.ob; i.Unutulan = h.ug; i.KoleksiyoncuRedGun = h.kolRed;
            i.EkspertizBelgesi = h.belge; i.IlanId = h.ilanId ?? "";
            var box = i.GetComponent<ToteBox>();
            if (box == null) return;
            if (!string.IsNullOrEmpty(h.kutuAdi)) box.ad = h.kutuAdi;
            if (!string.IsNullOrEmpty(h.extra)) box.SetData(JsonUtility.FromJson<ToteData>(h.extra));
        }

        private static void ApplyBody(Obj o, string body)
        {
            switch (o.Type)
            {
                case Type.Bag:
                    var bag = JsonUtility.FromJson<WorldBagSave>(body);
                    ((GarbageBag)o.C).ApplyItems(bag.items);
                    ((GarbageBag)o.C).Elle = bag.elle; // Opened empty by a player: the tidying leaves it.
                    o.C.GetComponent<BagVisual>()?.Refresh();
                    break;
                case Type.Tote:
                    var tote = JsonUtility.FromJson<ToteData>(body);
                    ToteData old = ((WorldTote)o.C).data;
                    // The game does not save this: a box that something was taken from does not count as full.
                    if (old != null) tote.alinmis = tote.items.Count < old.items.Count ? tote.items.Count : old.alinmis;
                    ((WorldTote)o.C).data = tote;
                    ((WorldTote)o.C).RebuildContents();
                    break;
                case Type.Pocket: ((PocketDrop)o.C).item = Pocket.FromSave(JsonUtility.FromJson<PocketItemSave>(body)); break;
                case Type.Heavy: ApplyHeavy((HeavyItem)o.C, JsonUtility.FromJson<RuntimeHeavySave>(body)); break;
            }
        }

        /// <summary>Put the local copy where the last known state says.</summary>
        private void Place(Obj o)
        {
            GameObject go = o.C.gameObject;
            bool hide = o.Holder != -1 && o.Holder != Me;
            if (hide)
            {
                go.GetComponent<VehicleCargo>()?.Detach();
                if (go.transform.parent != null) go.transform.SetParent(null, true);
                o.Hidden = true;
                if (o.C is GarbageBag held) held.SokakSaat = 0f; // Picked up: not left in the street since then.
                go.SetActive(false);
                return;
            }
            if (o.Hidden) { o.Hidden = false; go.SetActive(true); }
            var cargo = go.GetComponent<VehicleCargo>();
            if (o.Last.anchor == 0)
            {
                if (cargo != null) cargo.Detach();
                if (go.GetComponentInParent<AtvBagRack>() != null || go.GetComponentInParent<VehicleCargoBed>() != null) go.transform.SetParent(null, true);
                var rb = go.GetComponent<Rigidbody>();
                if (rb != null && o.Owner != Me) rb.isKinematic = true;
                if (go.GetComponent<TezgahSergi>() == null) foreach (Collider c in go.GetComponentsInChildren<Collider>(true)) c.enabled = true;
                go.transform.SetPositionAndRotation(o.Last.pos, o.Last.rot);
                return;
            }
            if (o.Last.anchor == 2)
            {
                foreach (var bed in UnityEngine.Object.FindObjectsByType<VehicleCargoBed>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    if (SaveableIdentity.IdFor(bed) == o.Last.vehicle) 
                    {
                        bed.AnchorForRestore(go.transform, o.Last.localPos, o.Last.localRot);
                        Physics.SyncTransforms(); // The bed checks the physics position; with the old one it pushes the cargo off.
                        return;
                    }
            }
            else if (o.C is GarbageBag bag)
            {
                foreach (var rack in UnityEngine.Object.FindObjectsByType<AtvBagRack>(FindObjectsSortMode.None))
                    if (SaveableIdentity.IdFor(rack) == o.Last.vehicle) { rack.SeatForRestore(o.Last.slot, bag); return; }
            }
        }

        /// <summary>The host ends the session: what guests have stays in the host's world.</summary>
        internal void EveryoneLeaves() { foreach (int id in new List<int>(sync.Session.ReadyGuests())) PlayerLeft(id); }

        internal void PlayerLeft(int id)
        {
            if (sync.IsHost && pockets.TryGetValue(id, out string pocket))
            {
                pockets.Remove(id);
                sync.LastPlace(id, out Vector3 feet);
                foreach (PocketDropSave d in AsDrops(pocket, feet))
                {
                    Pocket.Item it = Pocket.FromSave(d.item);
                    if (it != null) SpawnDrop.Invoke(null, new object[] { it, new Vector3(d.x, d.y, d.z), d.yaw });
                }
                Scan(Type.Pocket);
            }
            if (carried.TryGetValue(id, out string json))
            {
                carried.Remove(id);
                sync.LastPlace(id, out Vector3 where);
                if (ToteHold.SpawnGround(JsonUtility.FromJson<ToteData>(json), where + Vector3.up * 0.1f, Quaternion.identity) == null)
                    Plugin.Out.LogWarning("could not leave a tote behind: " + json);
                Scan(Type.Tote);
            }
            // Whatever the player was holding stays behind where they stood.
            foreach (Obj o in new List<Obj>(byKey.Values))
            {
                if (o.C == null) continue;
                if (o.Holder == id)
                {
                    o.Holder = -1;
                    o.Owner = 0;
                    o.Last.anchor = 0;
                    if (sync.LastPlace(id, out Vector3 at)) { o.Last.pos = at + Vector3.up * 0.4f; o.Last.rot = Quaternion.identity; }
                    Place(o);
                    var rb = o.C.GetComponent<Rigidbody>();
                    if (rb != null) rb.isKinematic = false;
                    SendState(o, -1);
                }
                else if (o.Owner == id) o.Owner = 0;
            }
        }

        internal void Close()
        {
            foreach (Obj o in byKey.Values)
                if (o.Hidden && o.C != null) { o.Hidden = false; o.C.gameObject.SetActive(true); }
            byKey.Clear(); byComponent.Clear();
            open = false;
            Pocket.Changed -= PocketsChanged;
        }

        // ---- hooks

        private bool Gate(Component c, Action retry)
        {
            if (!open || !byComponent.TryGetValue(c, out Obj o)) return true;
            return sync.Claims.Ask("obj:" + o.Key, retry);
        }

        private static bool Allow(Component c, Action retry)
        {
            WorldSync s = WorldSync.Current;
            return s == null || !s.Live || WorldSync.Applying || c == null || s.Objects.Gate(c, () => { if (c != null) retry(); });
        }

        [HarmonyPatch(typeof(GarbageItem), nameof(GarbageItem.Interact))]
        private static class ItemPatch { private static bool Prefix(GarbageItem __instance) => Allow(__instance, __instance.Interact); }

        [HarmonyPatch(typeof(WorldTote), nameof(WorldTote.Interact))]
        private static class TotePatch { private static bool Prefix(WorldTote __instance) => Allow(__instance, __instance.Interact); }

        // Goods on the stall: laying out a bag or taking something back, by one player at a time.
        [HarmonyPatch(typeof(TezgahSergi), nameof(TezgahSergi.GeriAl))]
        private static class TakeBackPatch { private static bool Prefix(TezgahSergi __instance) => Allow(__instance.GetComponent<HeavyItem>(), __instance.GeriAl); }
        [HarmonyPatch(typeof(PlayerMarketStall), nameof(PlayerMarketStall.Ser), typeof(GarbageBag))]
        private static class LayBagPatch { private static bool Prefix(PlayerMarketStall __instance, GarbageBag bag) => Allow(bag, () => __instance.Ser(bag)); }
        [HarmonyPatch(typeof(PlayerMarketStall), nameof(PlayerMarketStall.Ser), typeof(ToteData), typeof(GameObject))]
        private static class LayTotePatch
        {
            private static bool Prefix(PlayerMarketStall __instance, ToteData d, GameObject kutu) =>
                kutu == null || Allow((Component)kutu.GetComponent<WorldTote>() ?? kutu.GetComponent<HeavyItem>(), () => { if (kutu != null) __instance.Ser(kutu.TryGetComponent(out WorldTote w) ? w.data : d, kutu); });
        }

        [HarmonyPatch(typeof(PocketDrop), nameof(PocketDrop.Interact))]
        private static class PocketPatch { private static bool Prefix(PocketDrop __instance) => Allow(__instance, __instance.Interact); }

        [HarmonyPatch(typeof(BagSystem), nameof(BagSystem.PickUp))]
        private static class BagPatch { private static bool Prefix(BagSystem __instance, GarbageBag bag) => Allow(bag, () => __instance.PickUp(bag)); }

        [HarmonyPatch(typeof(HeavyCarrySystem), nameof(HeavyCarrySystem.PickUp))]
        private static class HeavyPatch
        {
            private static bool Prefix(HeavyCarrySystem __instance, HeavyItem item, ref bool __result)
            {
                if (__instance.IsHolding || Allow(item, () => __instance.PickUp(item))) return true;
                __result = false;
                return false;
            }
        }

        /// <summary>
        /// The scrap yard takes in whatever enters its zone. Every PC sees the object enter, so only the one that
        /// owns it may hand it in. Otherwise each player would be paid for the same bag.
        /// </summary>
        [HarmonyPatch]
        private static class ScrapPatch
        {
            private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(ScrapDropZone), "OnTriggerEnter");
                yield return AccessTools.Method(typeof(ScrapZoneTrigger), "OnTriggerEnter");
            }
            private static bool Prefix(Collider other)
            {
                WorldSync s = WorldSync.Current;
                if (s == null || !s.Live) return true;
                Component c = other.GetComponentInParent<GarbageBag>();
                if (c == null) c = other.GetComponentInParent<HeavyItem>();
                if (c == null) c = other.GetComponentInParent<WorldTote>();
                return c == null || !s.Objects.byComponent.TryGetValue(c, out Obj o) || o.Owner == s.Me;
            }
        }

        /// <summary>The same fields as the game's own save of its totes.</summary>
        [Serializable]
        private sealed class ToteBlob { public int stock = 0; public bool open = false; public ToteData current = null; public List<ToteSystem.Parked> parked = new List<ToteSystem.Parked>(); }

        /// <summary>Objects in other players' hands are hidden here, and the game does not save hidden objects. Show them while saving.</summary>
        [HarmonyPatch(typeof(SaveOrchestrator), nameof(SaveOrchestrator.Capture))]
        private static class SavePatch
        {
            private static void Prefix(out List<Obj> __state)
            {
                __state = new List<Obj>();
                WorldSync s = WorldSync.Current;
                if (s == null || !s.IsHost) return;
                foreach (Obj o in s.Objects.byKey.Values)
                    if (o.Hidden && o.C != null) { o.C.gameObject.SetActive(true); __state.Add(o); }
            }
            /// <summary>The host may quit right after this save. What guests carry is saved as lying where they stand.</summary>
            private static void Postfix(SaveData __result)
            {
                WorldSync s = WorldSync.Current;
                if (s == null || !s.IsHost || __result == null) return;
                foreach (var kv in s.Objects.pockets)
                    if (s.LastPlace(kv.Key, out Vector3 at)) __result.pocket.drops.AddRange(AsDrops(kv.Value, at));
                if (s.Objects.carried.Count == 0) return;
                var totes = JsonUtility.FromJson<ToteBlob>(__result.toteJson);
                foreach (var kv in s.Objects.carried)
                    if (s.LastPlace(kv.Key, out Vector3 at)) totes.parked.Add(new ToteSystem.Parked { data = JsonUtility.FromJson<ToteData>(kv.Value), pos = at, rot = Quaternion.identity });
                __result.toteJson = JsonUtility.ToJson(totes);
            }

            private static void Finalizer(List<Obj> __state)
            {
                if (__state == null) return;
                foreach (Obj o in __state) if (o.C != null) o.C.gameObject.SetActive(false);
            }
        }
    }
}
