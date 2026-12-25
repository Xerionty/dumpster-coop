using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using DDS.FleaMarket;
using DDS.SaveSystem;
using DumpsterCoop.Net;
using HarmonyLib;
using UnityEngine;
using Talk = DDS.FleaMarket.MarketCustomer.TalkState;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// The players' stall at the flea market. Only the host has real customers and makes sales. Guests see copies of the
    /// customers and may haggle with them; what they say goes to the host. Renting, closing and laying out goods works
    /// for everyone. Goods on the stall are ordinary shared objects (Objects); every PC puts its own price tags on them.
    /// </summary>
    internal sealed class Stall
    {
        private enum Op : byte { State, Rent, Close, Reopen, Info, Places, Gone, Talk, Accept, Ask, Counter, Decline, Closed }

        [Serializable]
        private sealed class Info
        {
            public int id, prefab, state, list, offer, rounds, place;
            public string source = "", look = "", name = "", target = "", line = "";
            public Color tint = Color.white;
            public bool woman, final, leaving, waiting;
            public float mood;
            public List<int> history = new List<int>();
            public List<string> extra = new List<string>();
        }

        private sealed class Person { public MarketCustomer C; public Info I; public string Sent = ""; public Vector3 Pos; public float Yaw; public int Talker = -1; }

        private readonly WorldSync sync;
        private readonly Dictionary<int, Person> people = new Dictionary<int, Person>();
        private readonly Dictionary<MarketCustomer, Person> byCustomer = new Dictionary<MarketCustomer, Person>();
        private int counter;
        private float next, nextState;
        private string sentState = "";
        private bool first = true;
        private Person talking; // The customer this player is haggling with.

        internal Stall(WorldSync s) { sync = s; }

        private static PlayerMarketStall S => PlayerMarketStall.Instance;
        private static MarketCustomerManager manager;
        private static MarketCustomerManager Manager => manager != null ? manager : manager = UnityEngine.Object.FindFirstObjectByType<MarketCustomerManager>(FindObjectsInactive.Include);
        private static readonly Type TS = typeof(PlayerMarketStall), TC = typeof(MarketCustomer), TM = typeof(MarketCustomerManager);
        private static void Set(string f, object v) => AccessTools.Field(TS, f).SetValue(S, v);
        private static void Prop(MarketCustomer c, string p, object v) => AccessTools.PropertySetter(TC, p).Invoke(c, new[] { v });
        private static readonly FieldInfo Anim = AccessTools.Field(TC, "anim"), AnimName = AccessTools.Field(TC, "animAd"), Walkers = AccessTools.Field(TC, "yayaAg"), Rounds = AccessTools.Field(TC, "rounds"),
            Leaving = AccessTools.Field(TC, "leaving"), Customers = AccessTools.Field(TM, "customers"), Prefabs = AccessTools.Field(TM, "npcPrefabs"), Controller = AccessTools.Field(TM, "animController"),
            Queue = AccessTools.Field(TS, "queue");
        private static readonly MethodInfo Play = AccessTools.Method(TC, "Oynat"), StripPrefab = AccessTools.Method(TM, "StripGameplay"), CloseDay = AccessTools.Method(TS, "CloseDay");

        internal string Dump()
        {
            var l = new List<string>();
            foreach (Person p in people.Values) if (p.C != null) { Info i = Read(p); l.Add(i.id + " " + i.name + " " + (Talk)i.state + " target " + i.target + " list " + i.list + " offer " + i.offer + " final " + i.final + " rounds " + i.rounds + " place " + i.place + " extra " + i.extra.Count + " line " + i.line); }
            l.Sort(string.CompareOrdinal);
            return StateJson() + "\n" + string.Join("\n", l);
        }
        internal string DumpPlaces()
        {
            var l = new List<string>();
            foreach (Person p in people.Values) if (p.C != null) { Vector3 at = p.C.transform.position; l.Add(p.I.id + " " + Mathf.Round(at.x) + " " + Mathf.Round(at.y) + " " + Mathf.Round(at.z) + " " + AnimName.GetValue(p.C) + " " + p.C.name); }
            l.Sort(string.CompareOrdinal);
            return string.Join("\n", l);
        }
        internal MarketCustomer Find(int id) => people.TryGetValue(id, out Person p) ? p.C : null;

        // ---- reading

        private static string StateJson()
        {
            if (S == null) return "";
            PlayerStallSave s = S.CaptureSave();
            s.sergi.Clear(); // The goods are objects.
            return JsonUtility.ToJson(s);
        }

        /// <summary>What the customer says goes out as the game's own key, so that everyone reads it in their own language.</summary>
        private string ToSend(Person p)
        {
            Info i = Read(p);
            string said = i.line;
            i.line = Words.PackKept(said);
            try { return JsonUtility.ToJson(i); } finally { i.line = said; }
        }

        private Info Read(Person p)
        {
            MarketCustomer c = p.C;
            Info i = p.I;
            i.state = (int)c.State; i.list = c.ListPrice; i.offer = c.CurrentOffer; i.final = c.FinalOffer; i.rounds = c.Rounds; i.leaving = c.IsLeaving;
            i.line = c.SpeechLine ?? ""; i.target = c.TargetItem == null ? "" : sync.Objects.KeyOf(c.TargetItem); i.place = S == null ? -1 : S.QueueIndex(c);
            i.waiting = S != null && S.WaitingCustomer == c;
            i.mood = Mathf.Round(c.Mood * 20f) / 20f;
            i.history = new List<int>(c.OfferHistory);
            i.extra.Clear();
            foreach (HeavyItem h in c.Ekler) if (h != null) i.extra.Add(sync.Objects.KeyOf(h));
            return i;
        }

        // ---- each frame

        internal void Tick()
        {
            if (S == null) return;
            if (talking != null && (talking.C == null || NegotiationUI.Customer != talking.C))
            {
                int id = talking.I.id;
                talking = null;
                if (!sync.IsHost) Send(Op.Closed, id);
                sync.Claims.Release("cust:" + id);
            }
            if (sync.IsHost) HostTick(); else GuestTick();
        }

        private void HostTick()
        {
            if (Time.unscaledTime >= nextState)
            {
                nextState = Time.unscaledTime + 0.4f;
                string json = StateJson();
                if (json != sentState) { sentState = json; SendState(json, -1); }
            }
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + 0.15f;
            foreach (Person p in new List<Person>(people.Values))
            {
                if (p.C == null)
                {
                    people.Remove(p.I.id); byCustomer.Remove(p.C);
                    int id = p.I.id;
                    sync.Session.SendGame((byte)Kind.Stall, w => { w.Write((byte)Op.Gone); w.Write(id); });
                    continue;
                }
                string json = ToSend(p);
                if (json != p.Sent) { p.Sent = json; SendInfo(json, -1); }
            }
            if (people.Count > 0) SendPlaces(-1);
        }

        private void SendState(string json, int only) => Send(only, w => { w.Write((byte)Op.State); w.Write(json); });
        private void SendInfo(string json, int only) => Send(only, w => { w.Write((byte)Op.Info); w.Write(json); });
        private void SendPlaces(int only) => Send(only, w =>
        {
            w.Write((byte)Op.Places);
            w.Write(people.Count);
            foreach (Person p in people.Values)
            {
                Transform t = p.C == null ? null : p.C.transform;
                var a = p.C == null ? null : Anim.GetValue(p.C) as Animator;
                bool plain = p.C != null && Walkers.GetValue(p.C) as YayaAgi == null;
                w.Write(p.I.id);
                w.Write(t == null ? 0f : t.position.x); w.Write(t == null ? 0f : t.position.y); w.Write(t == null ? 0f : t.position.z); w.Write(t == null ? 0f : t.eulerAngles.y);
                w.Write(p.C == null ? "" : (string)AnimName.GetValue(p.C) ?? "");
                w.Write(a == null ? 0f : plain ? a.GetFloat("Speed") : a.speed);
            }
        });
        private void Send(int only, Action<BinaryWriter> body) { if (only >= 0) sync.Session.SendGameTo(only, (byte)Kind.Stall, body); else sync.Session.SendGame((byte)Kind.Stall, body); }
        private void Send(Op op, int id, int value = 0) => sync.Session.SendGame((byte)Kind.Stall, w => { w.Write((byte)op); w.Write(id); w.Write(value); });

        /// <summary>After the objects, because customers want one of them.</summary>
        internal void SendTo(int id)
        {
            if (S == null) return;
            SendState(StateJson(), id);
            foreach (Person p in people.Values) if (p.C != null) SendInfo(ToSend(p), id);
        }

        internal void PlayerLeft(int id)
        {
            foreach (Person p in people.Values) if (p.Talker == id) { p.Talker = -1; if (p.C != null && p.C.State == Talk.Talking) p.C.DialogClosed(); }
        }

        private void GuestTick()
        {
            float k = 1f - Mathf.Exp(-8f * Time.deltaTime);
            foreach (Person p in people.Values)
            {
                if (p.C == null) continue;
                Transform t = p.C.transform;
                t.position = (p.Pos - t.position).sqrMagnitude > 25f ? p.Pos : Vector3.Lerp(t.position, p.Pos, k);
                t.rotation = Quaternion.Slerp(t.rotation, Quaternion.Euler(0f, p.Yaw, 0f), k);
                if (p.C.TargetItem == null && p.I.target != "" && sync.Objects.Find(p.I.target) is HeavyItem h) Prop(p.C, "TargetItem", h); // It may arrive later than the customer.
            }
        }

        // ---- guest: copies of the customers

        private static YayaAgi walkers;
        private MarketCustomer Create(Info i, Vector3 at)
        {
            if (Manager == null) return null;
            if (walkers == null) walkers = Resources.Load<YayaAgi>("Yaya/YayaAgi");
            GameObject prefab = null;
            YayaAgi net = null;
            TownDirector town = TownDirector.Instance;
            if (i.source == "resident" && town != null && town.characterPrefabs != null && i.prefab >= 0 && i.prefab < town.characterPrefabs.Count) prefab = town.characterPrefabs[i.prefab];
            if (prefab == null && Prefabs.GetValue(Manager) is GameObject[] list && i.source == "plain") prefab = Array.Find(list, x => x != null && x.name == i.look);
            if (prefab == null && walkers != null && walkers.karakterler.Count > 0)
            {
                net = walkers;
                prefab = (walkers.karakterler.Find(x => x.prefab != null && x.prefab.name == i.look) ?? walkers.karakterler.Find(x => x.prefab != null && x.sokakta))?.prefab;
            }
            if (prefab == null) return null;
            GameObject go = UnityEngine.Object.Instantiate(prefab, at, Quaternion.identity);
            go.name = "MarketCustomer_" + (i.source == "resident" ? i.name : i.look);
            StripPrefab.Invoke(null, new object[] { go });
            if (i.source == "resident" && i.tint != Color.white) TownDirector.ApplyTint(go, i.tint);
            var a = go.GetComponentInChildren<Animator>(true);
            var plain = Controller.GetValue(Manager) as RuntimeAnimatorController;
            if (a != null && net != null) a.runtimeAnimatorController = net.denetleyici; else if (a != null && plain != null) a.runtimeAnimatorController = plain;
            var c = go.AddComponent<MarketCustomer>();
            c.Init(Manager, i.name, false, net, i.woman);
            ((List<MarketCustomer>)Customers.GetValue(Manager)).Add(c);
            return c;
        }

        private void ApplyInfo(Info i)
        {
            if (S == null) return;
            if (!people.TryGetValue(i.id, out Person p)) people[i.id] = p = new Person { I = i, Pos = Manager == null ? Vector3.zero : Manager.EntryPos };
            Info old = p.I;
            p.I = i;
            if (p.C == null)
            {
                p.C = Create(i, p.Pos);
                if (p.C == null) return;
                byCustomer[p.C] = p;
            }
            MarketCustomer c = p.C;
            var state = (Talk)i.state;
            bool nowWaiting = state == Talk.Awaiting && (Talk)old.state != Talk.Awaiting && (Talk)old.state != Talk.Talking && i.waiting;
            Prop(c, "State", state); Prop(c, "ListPrice", i.list); Prop(c, "CurrentOffer", i.offer); Prop(c, "FinalOffer", i.final); Prop(c, "Mood", i.mood); Prop(c, "SpeechLine", i.line);
            Prop(c, "TargetItem", i.target == "" ? null : sync.Objects.Find(i.target) as HeavyItem);
            Rounds.SetValue(c, i.rounds); Leaving.SetValue(c, i.leaving);
            c.OfferHistory.Clear(); c.OfferHistory.AddRange(i.history);
            c.Ekler.Clear();
            foreach (string k in i.extra) if (sync.Objects.Find(k) is HeavyItem h) c.Ekler.Add(h);
            var line = new List<Person>(people.Values);
            line.RemoveAll(x => x.C == null || x.I.place < 0);
            line.Sort((a, b) => a.I.place.CompareTo(b.I.place));
            var queue = (List<MarketCustomer>)Queue.GetValue(S);
            queue.Clear();
            foreach (Person x in line) queue.Add(x.C);
            S.NotifyCustomerWaiting(c, i.waiting);
            if (nowWaiting && !S.IsPlayerInside()) ScreenToast.Show(Loc.F("{0} tezgahında seni bekliyor, [E] ile pazarlık et.", c.CustomerName));
            // The deal is done, or the customer walked away. The game closes its own screen then, too.
            if (talking == p && (i.leaving || state == Talk.None || state == Talk.Deal || state == Talk.Left))
            {
                if (i.line != "") ScreenToast.Show(c.CustomerName + ": " + i.line);
                NegotiationUI.Hide();
            }
        }

        private void ApplyState(PlayerStallSave s)
        {
            if (S == null) return;
            PlayerStallSave old = S.CaptureSave();
            int day = TimeOfDay.Instance == null ? 1 : TimeOfDay.Instance.Day;
            Set("rentedDay", s.rentedDay); Set("salesCount", s.sales); Set("revenue", s.revenue); Set("repGained", s.rep); Set("unlocked", s.unlocked);
            Set("permitDay", s.permitDay); Set("permitUsed", s.permitUsed); Set("closedDay", s.closedDay); Set("rentPaid", s.rentPaid);
            var sold = (List<PlayerMarketStall.SaleRecord>)AccessTools.Field(TS, "soldToday").GetValue(S);
            sold.Clear();
            for (int i = 0; i < s.soldNames.Count; i++) sold.Add(new PlayerMarketStall.SaleRecord { name = s.soldNames[i], tag = s.soldTags[i], price = s.soldPrices[i], minute = s.soldMinutes[i] });
            if (first) Set("summaryShown", s.summaryShown);
            else
            {
                if (s.rentedDay != old.rentedDay)
                {
                    Set("summaryShown", false); Set("listedToday", 0);
                    ((HashSet<HeavyItem>)AccessTools.Field(TS, "listedEver").GetValue(S)).Clear();
                    if (s.rentedDay == day && !iRented) WorldSync.Toast("Co-op: the stall at the flea market is yours for today. Everyone can put things on it.");
                }
                if (s.closedDay != old.closedDay)
                {
                    if (s.closedDay == day) CloseDay.Invoke(S, null); // Closed early: the same summary for everyone.
                    else Set("summaryShown", false);
                }
                if (s.rentedDay == old.rentedDay) for (int i = old.soldNames.Count; i < s.soldNames.Count; i++) ScreenToast.Show(Loc.F("Satıldı: {0}, ${1}", Loc.T(s.soldNames[i]), s.soldPrices[i]));
            }
            iRented = false;
            first = false;
        }
        private bool iRented;

        // ---- messages

        internal void OnMessage(int from, BinaryReader r)
        {
            var op = (Op)r.ReadByte();
            if (!sync.IsHost)
            {
                switch (op)
                {
                    case Op.State: ApplyState(JsonUtility.FromJson<PlayerStallSave>(r.ReadString())); break;
                    case Op.Info: { var i = JsonUtility.FromJson<Info>(r.ReadString()); i.line = Words.Unpack(i.line); ApplyInfo(i); break; }
                    case Op.Places:
                        for (int n = r.ReadInt32(); n > 0; n--)
                        {
                            int id = r.ReadInt32();
                            var at = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                            float yaw = r.ReadSingle();
                            string anim = r.ReadString();
                            float speed = r.ReadSingle();
                            if (!people.TryGetValue(id, out Person p) || p.C == null || float.IsNaN(at.x + at.y + at.z + yaw)) continue;
                            p.Pos = at; p.Yaw = yaw;
                            if (!(Anim.GetValue(p.C) is Animator a) || a == null) continue;
                            if (Walkers.GetValue(p.C) as YayaAgi == null) a.SetFloat("Speed", speed);
                            else { if (anim != "") Play.Invoke(p.C, new object[] { anim, 0.25f }); a.speed = Mathf.Clamp(speed, 0f, 2f); }
                        }
                        break;
                    case Op.Gone:
                        if (people.TryGetValue(r.ReadInt32(), out Person gone))
                        {
                            people.Remove(gone.I.id);
                            if (gone.C == null) break;
                            byCustomer.Remove(gone.C);
                            if (Manager != null) ((List<MarketCustomer>)Customers.GetValue(Manager)).Remove(gone.C);
                            UnityEngine.Object.Destroy(gone.C.gameObject);
                        }
                        break;
                }
                return;
            }
            if (S == null || op <= Op.State || op >= Op.Info && op <= Op.Gone) return;
            int who = r.ReadInt32(), value = r.ReadInt32();
            bool applying = WorldSync.Applying;
            WorldSync.Applying = false; // Sales pay everyone.
            try
            {
                switch (op)
                {
                    case Op.Rent: Rented(who, value != 0); return;
                    case Op.Close: S.CloseEarly(); return;
                    case Op.Reopen: S.Reopen(); return;
                }
                if (!people.TryGetValue(who, out Person p) || p.C == null) return;
                MarketCustomer c = p.C;
                if (op == Op.Talk)
                {
                    if (c.State != Talk.Awaiting && c.State != Talk.Talking) return;
                    p.Talker = from;
                    Prop(c, "State", Talk.Talking);
                    S.NotifyCustomerWaiting(c, false);
                    return;
                }
                if (p.Talker != from) return;
                switch (op)
                {
                    case Op.Accept: if (value == c.CurrentOffer) c.Accept(); break; // Only for the price this player saw.
                    case Op.Ask: c.AskMore(); break;
                    case Op.Counter: c.Counter(value); break;
                    case Op.Decline: c.Decline(); break;
                    case Op.Closed: p.Talker = -1; c.DialogClosed(); break;
                }
            }
            finally { WorldSync.Applying = applying; }
        }

        /// <summary>A guest paid the rent. All checks were made there.</summary>
        private void Rented(int paid, bool permitUsed)
        {
            if (S.IsRentedToday)
            {
                // Two players paid at the same moment: one gets it back.
                if (paid > 0 && paid <= 1000) { PlayerEconomy.Instance.AddMoney(paid); BankLedger.Log(Loc.K("Bit Pazarı · kira"), paid, false); }
                return;
            }
            Set("rentedDay", TimeOfDay.Instance.Day); Set("rentPaid", paid); Set("salesCount", 0); Set("revenue", 0); Set("repGained", 0); Set("summaryShown", false); Set("listedToday", 0);
            if (permitUsed) Set("permitUsed", true);
            ((HashSet<HeavyItem>)AccessTools.Field(TS, "listedEver").GetValue(S)).Clear();
            ((IList)AccessTools.Field(TS, "soldToday").GetValue(S)).Clear();
            WorldSync.Toast("Co-op: the stall at the flea market is yours for today. Everyone can put things on it.");
        }

        // ---- hooks

        private static WorldSync Live => WorldSync.Current != null && WorldSync.Current.Live ? WorldSync.Current : null;

        /// <summary>Customers come from the host.</summary>
        [HarmonyPatch(typeof(MarketCustomerManager), "Update")]
        private static class SpawnPatch { private static bool Prefix() => !WorldSync.IsGuest; }
        [HarmonyPatch(typeof(MarketCustomer), "Update")]
        private static class CustomerUpdatePatch { private static bool Prefix() => !WorldSync.IsGuest; }
        [HarmonyPatch(typeof(MarketCustomer), "Life")]
        private static class LifePatch
        {
            private static void Postfix(ref IEnumerator __result) { if (WorldSync.IsGuest) __result = Nothing(); }
            private static IEnumerator Nothing() { yield break; }
        }
        [HarmonyPatch(typeof(PlayerMarketStall), nameof(PlayerMarketStall.CompleteSale))]
        private static class SalePatch { private static bool Prefix() => !WorldSync.IsGuest; }

        /// <summary>Remember what a customer looks like, so that guests can make the same one.</summary>
        [HarmonyPatch(typeof(MarketCustomer), nameof(MarketCustomer.Init))]
        private static class InitPatch
        {
            private static void Postfix(MarketCustomer __instance, string customName, YayaAgi ag, bool kadin)
            {
                WorldSync s = WorldSync.Current;
                if (s == null || !s.IsHost) return;
                s.Stall.Meet(__instance, customName, ag != null, kadin);
            }
        }

        private void Meet(MarketCustomer c, string resident, bool walker, bool woman)
        {
            if (byCustomer.ContainsKey(c)) return;
            var i = new Info { id = ++counter, name = c.CustomerName, woman = woman, look = c.name.Replace("MarketCustomer_", ""), source = walker ? "walker" : "plain" };
            if (!string.IsNullOrEmpty(resident))
            {
                i.source = "resident";
                if (TownDirector.Instance != null) foreach (NPCResident n in TownDirector.Instance.Roster) if (n != null && n.displayName == resident) { i.prefab = n.prefabIndex; i.tint = n.tint; break; }
            }
            var p = new Person { C = c, I = i };
            people[i.id] = p; byCustomer[c] = p;
        }

        /// <summary>Customers who were there before the session started.</summary>
        internal void Start()
        {
            if (!sync.IsHost || Manager == null) return;
            foreach (MarketCustomer c in Manager.Customers)
            {
                if (c == null) continue;
                string look = c.name.Replace("MarketCustomer_", "");
                bool resident = look == c.CustomerName && TownDirector.Instance != null && System.Linq.Enumerable.Any(TownDirector.Instance.Roster, x => x != null && x.displayName == look);
                Meet(c, resident ? look : null, Walkers.GetValue(c) as YayaAgi != null, false);
            }
        }

        /// <summary>One player haggles with a customer at a time.</summary>
        [HarmonyPatch(typeof(MarketCustomer), nameof(MarketCustomer.Interact))]
        private static class InteractPatch
        {
            private static bool Prefix(MarketCustomer __instance, out bool __state)
            {
                __state = false;
                WorldSync s = Live;
                if (s == null || !s.Stall.byCustomer.TryGetValue(__instance, out Person p)) return true;
                if (__instance.State != Talk.Awaiting && __instance.State != Talk.Talking) return false;
                if (s.Stall.talking == p) return false;
                if (!s.Claims.Ask("cust:" + p.I.id, () => { if (__instance != null) __instance.Interact(); })) return false;
                __state = true;
                return true;
            }
            private static void Postfix(MarketCustomer __instance, bool __state)
            {
                WorldSync s = Live;
                if (!__state || s == null || !s.Stall.byCustomer.TryGetValue(__instance, out Person p)) return;
                s.Stall.talking = p;
                if (!s.IsHost) s.Stall.Send(Op.Talk, p.I.id);
            }
        }

        private static bool Say(MarketCustomer c, Op op, int value = 0)
        {
            if (!WorldSync.IsGuest) return true;
            WorldSync s = Live;
            if (s != null && c.State == Talk.Talking && s.Stall.byCustomer.TryGetValue(c, out Person p)) s.Stall.Send(op, p.I.id, value);
            return false;
        }
        [HarmonyPatch(typeof(MarketCustomer), nameof(MarketCustomer.Accept))]
        private static class AcceptPatch { private static bool Prefix(MarketCustomer __instance) => Say(__instance, Op.Accept, __instance.CurrentOffer); }
        [HarmonyPatch(typeof(MarketCustomer), nameof(MarketCustomer.AskMore))]
        private static class AskPatch { private static bool Prefix(MarketCustomer __instance) => Say(__instance, Op.Ask); }
        [HarmonyPatch(typeof(MarketCustomer), nameof(MarketCustomer.Counter))]
        private static class CounterPatch { private static bool Prefix(MarketCustomer __instance, int value) => Say(__instance, Op.Counter, value); }
        [HarmonyPatch(typeof(MarketCustomer), nameof(MarketCustomer.Decline))]
        private static class DeclinePatch { private static bool Prefix(MarketCustomer __instance) => Say(__instance, Op.Decline); }
        [HarmonyPatch(typeof(MarketCustomer), nameof(MarketCustomer.DialogClosed))]
        private static class ClosedPatch { private static bool Prefix() => !WorldSync.IsGuest; } // Tick tells the host.

        /// <summary>
        /// While someone haggles, a customer's patience does not run. The game looks at the haggle screen on this PC;
        /// for a customer who talks to a guest it gets the same answer.
        /// </summary>
        [HarmonyPatch]
        private static class PatiencePatch
        {
            internal static MarketCustomer Busy;
            private static readonly MethodBase Step = AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(MarketCustomer), "BuyerFlow"));
            private static readonly FieldInfo Self = AccessTools.Field(Step.DeclaringType, "<>4__this");
            private static MethodBase TargetMethod() => Step;
            private static void Prefix(object __instance)
            {
                WorldSync s = Live;
                Busy = null;
                if (s != null && s.IsHost && Self.GetValue(__instance) is MarketCustomer c && s.Stall.byCustomer.TryGetValue(c, out Person p) && p.Talker > 0) Busy = c;
            }
            private static void Finalizer() => Busy = null;
        }
        [HarmonyPatch(typeof(NegotiationUI), nameof(NegotiationUI.IsOpen), MethodType.Getter)]
        private static class OpenPatch { private static void Postfix(ref bool __result) { if (!ReferenceEquals(PatiencePatch.Busy, null)) __result = true; } }
        [HarmonyPatch(typeof(NegotiationUI), nameof(NegotiationUI.Customer), MethodType.Getter)]
        private static class WhoPatch { private static void Postfix(ref MarketCustomer __result) { if (!ReferenceEquals(PatiencePatch.Busy, null)) __result = PatiencePatch.Busy; } }

        [HarmonyPatch(typeof(PlayerMarketStall), nameof(PlayerMarketStall.TryRent))]
        private static class RentPatch
        {
            private static void Postfix(PlayerMarketStall __instance, bool __result)
            {
                WorldSync s = Live;
                if (!__result || s == null || !WorldSync.IsGuest) return;
                PlayerStallSave now = __instance.CaptureSave();
                s.Stall.iRented = true;
                s.Stall.Send(Op.Rent, now.rentPaid, now.permitUsed ? 1 : 0);
            }
        }
        [HarmonyPatch(typeof(PlayerMarketStall), nameof(PlayerMarketStall.CloseEarly))]
        private static class ClosePatch
        {
            private static bool Prefix(PlayerMarketStall __instance)
            {
                if (!WorldSync.IsGuest) return true;
                if (__instance.IsRentedToday && !__instance.ClosedToday) Live?.Stall.Send(Op.Close, 0);
                return false;
            }
        }
        [HarmonyPatch(typeof(PlayerMarketStall), nameof(PlayerMarketStall.Reopen))]
        private static class ReopenPatch
        {
            private static bool Prefix(PlayerMarketStall __instance, ref bool __result)
            {
                if (!WorldSync.IsGuest) return true;
                __result = __instance.IsRentedToday && __instance.ClosedToday && __instance.IsOpenHours;
                if (__result) Live?.Stall.Send(Op.Reopen, 0);
                return false;
            }
        }
        /// <summary>Permission comes from the quests, which the host runs.</summary>
        [HarmonyPatch]
        private static class PermitPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(PlayerMarketStall), nameof(PlayerMarketStall.Ac));
                yield return AccessTools.Method(typeof(PlayerMarketStall), nameof(PlayerMarketStall.UnlockWithOpeningDay));
            }
            private static bool Prefix() => !WorldSync.IsGuest;
        }
    }
}
