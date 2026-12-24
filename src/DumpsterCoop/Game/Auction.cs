using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using DDS.Jobs;
using DDS.Phone;
using DDS.Progression;
using DDS.SaveSystem;
using DumpsterCoop.Net;
using HarmonyLib;
using UnityEngine;
using Phase = DDS.Phone.StorageAuction.Phase;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// One storage auction for everyone, and all players bid as one team from the shared wallet. Only the host runs it:
    /// other bidders, the clock, payment, loot and thieves. Guests see a copy and send what they want to do.
    /// Loot travels like any other object; see KeyOf and Create. The roller doors are shared here too.
    /// </summary>
    internal sealed class Auction
    {
        private enum Op : byte { State, Unlock, Join, Bid, Auto, Box, Door }
        internal const string LootKey = "auction:";

        [Serializable]
        private sealed class State
        {
            public bool unlocked, any, leading, registered, joined, emptied;
            public int depot, day, seed, phase, bid, paidBid, finalBid, paidCard, paidCash, auto, gunNo, gunSira, start;
            public int items, unit, boxes, bags, chests, big, small, scrap, planned, by;
            public float left, wonAt, relistAt;
            public string leader = "", winner = "";
            public List<int> loot = new List<int>();
            public List<AuctionRecordSave> history = new List<AuctionRecordSave>();
            public List<string> bots = new List<string>(), out_ = new List<string>();
            public List<int> budgets = new List<int>();
            public List<string> feedName = new List<string>(), feedChat = new List<string>();
            public List<int> feedAmount = new List<int>();
            public List<bool> feedSystem = new List<bool>();
        }

        private readonly WorldSync sync;
        private float next, nextLeft, nextDoors;
        private string sent = "";
        private Phase sentPhase;
        private int by = -1;              // Who made the team's last bid. -1: the automatic bid.
        private static int bidder;        // Who is bidding right now, on the host.
        private static bool automatic;
        private bool first = true;
        private readonly Dictionary<string, GarageDoorOpener> doors = new Dictionary<string, GarageDoorOpener>();
        private readonly Dictionary<string, int> doorState = new Dictionary<string, int>();

        internal Auction(WorldSync s) { sync = s; bidder = 0; automatic = false; }

        private static StorageAuction A => StorageAuction.Instance;
        private static readonly Type T = typeof(StorageAuction);
        private static FieldInfo Field(string n) => AccessTools.Field(T, n) ?? throw new MissingFieldException(n);
        private static void Set(string n, object v) => Field(n).SetValue(A, v);
        private static V Get<V>(string n) => (V)Field(n).GetValue(A);
        private static void Prop(string n, object v) => AccessTools.PropertySetter(T, n).Invoke(A, new[] { v });
        private static readonly MethodInfo Activate = AccessTools.Method(T, "ActivateDepot"), Signs = AccessTools.Method(T, "UpdateAllSigns"),
            ShowBadge = AccessTools.Method(T, "ShowBadge"), RemoveBadge = AccessTools.Method(T, "RemoveBadge"), Prefab = AccessTools.Method(T, "PoolPrefab"),
            Add = AccessTools.Method(T, "RegisterLoot"), Inside = AccessTools.Method(T, "InsideArea");
        private static readonly FieldInfo LootF = Field("loot"), LootIdxF = Field("lootIdx"), StoredF = Field("storedLoot"), StoredIdxF = Field("storedIdx"), ChangedF = Field("Changed");
        private static readonly Type BotType = AccessTools.Inner(T, "Bot");
        private static readonly FieldInfo BotName = AccessTools.Field(BotType, "name"), BotBudget = AccessTools.Field(BotType, "budget");

        private static void Changed() => (ChangedF.GetValue(A) as Action)?.Invoke();

        internal string Dump() { if (A == null) return "none"; State s = Take(); s.left = 0f; return JsonUtility.ToJson(s) + "\n" + DumpDoors(); }
        private string DumpDoors()
        {
            FindDoors();
            var l = new List<string>();
            foreach (var kv in doors) l.Add(kv.Key + " " + DoorState(kv.Value));
            l.Sort(string.CompareOrdinal);
            return string.Join("\n", l);
        }

        // ---- loot

        /// <summary>Which kind of loot this is, or "" if it did not come from an auction.</summary>
        internal static string KeyOf(HeavyItem h)
        {
            if (A == null) return "";
            int i = ((List<HeavyItem>)LootF.GetValue(A)).IndexOf(h);
            if (i >= 0) { var idx = (List<int>)LootIdxF.GetValue(A); return i < idx.Count ? LootKey + idx[i] : ""; }
            i = ((List<HeavyItem>)StoredF.GetValue(A)).IndexOf(h);
            if (i >= 0) { var idx = (List<int>)StoredIdxF.GetValue(A); return i < idx.Count ? LootKey + idx[i] : ""; }
            return "";
        }

        /// <summary>Makes a copy of a piece of loot. It is entered in this PC's auction, so that the host saves it.</summary>
        internal static HeavyItem Create(string key, Vector3 pos, Quaternion rot)
        {
            if (A == null || !int.TryParse(key.Substring(LootKey.Length), out int idx) || idx < 0) return null;
            var template = (HeavyItem)Prefab.Invoke(A, new object[] { idx });
            if (template == null) return null;
            GameObject go = UnityEngine.Object.Instantiate(template.gameObject, pos, rot);
            HeavyItem h = go.GetComponent<HeavyItem>();
            h.GanimetYap();
            go.SetActive(true);
            foreach (Transform x in go.GetComponentsInChildren<Transform>(true)) x.gameObject.isStatic = false;
            Add.Invoke(A, new object[] { h, idx });
            return h;
        }

        // ---- host: tell the others

        private State Take()
        {
            var s = new State
            {
                unlocked = A.Unlocked, any = A.AnyBid, leading = A.PlayerLeading, registered = A.PlayerRegistered, joined = Get<bool>("playerJoined"), emptied = A.Emptied,
                depot = Get<int>("activeDepotIdx"), day = Get<int>("listingDay"), seed = Get<int>("seed"), phase = (int)A.Current, bid = A.CurrentBid, paidBid = A.PaidBid,
                finalBid = A.FinalBid, paidCard = A.PaidFromCard, paidCash = A.PaidFromCash, auto = A.AutoBidMax, gunNo = Get<int>("gunNo"), gunSira = Get<int>("gunSira"),
                start = Get<int>("listingStart"), items = A.ItemCount, unit = A.UnitNo, boxes = A.InfoBoxes, bags = A.InfoBags, chests = A.InfoChests, big = A.InfoBigItems,
                small = A.InfoSmallItems, scrap = Get<int>("totalScrapValue"), planned = Get<int>("plannedBags"), by = by, left = A.TimeLeft, wonAt = Get<float>("wonAtHours"),
                relistAt = Get<float>("relistAtHours"), leader = A.Leader, winner = A.WinnerName, history = new List<AuctionRecordSave>(A.History)
            };
            // Once it is won, every PC keeps its own list of the loot that is there.
            if (A.Current != Phase.WonByPlayer) s.loot.AddRange((List<int>)LootIdxF.GetValue(A));
            foreach (object b in Get<IEnumerable>("bots")) { s.bots.Add((string)BotName.GetValue(b)); s.budgets.Add((int)BotBudget.GetValue(b)); }
            s.out_.AddRange(Get<HashSet<string>>("withdrawn"));
            s.out_.Sort(string.CompareOrdinal);
            foreach (StorageAuction.BidEntry e in A.Feed) { s.feedName.Add(e.name ?? ""); s.feedChat.Add(e.chat ?? ""); s.feedAmount.Add(e.amount); s.feedSystem.Add(e.system); }
            return s;
        }

        /// <summary>Runs before the objects are looked at, so that a win is known before its loot arrives.</summary>
        internal void Tick()
        {
            if (A == null) return;
            if (sync.IsHost)
            {
                bool live = A.IsLive;
                if (Time.unscaledTime >= next || A.Current != sentPhase)
                {
                    next = Time.unscaledTime + (live ? 0.1f : 0.5f);
                    State s = Take();
                    float left = s.left;
                    s.left = 0f;
                    string json = JsonUtility.ToJson(s);
                    if (json != sent || live && Time.unscaledTime >= nextLeft)
                    {
                        sent = json; sentPhase = A.Current; nextLeft = Time.unscaledTime + 1f;
                        s.left = left;
                        Send(JsonUtility.ToJson(s), -1);
                    }
                }
            }
            else if (A.IsLive) Prop("TimeLeft", Mathf.Max(0f, A.TimeLeft - Time.deltaTime));
            if (Time.unscaledTime >= nextDoors) { nextDoors = Time.unscaledTime + 0.15f; CheckDoors(); }
        }

        private void Send(string json, int only)
        {
            Action<BinaryWriter> body = w => { w.Write((byte)Op.State); w.Write(json); };
            if (only >= 0) sync.Session.SendGameTo(only, (byte)Kind.Auction, body); else sync.Session.SendGame((byte)Kind.Auction, body);
        }

        /// <summary>Before the objects, because loot needs an auction to belong to.</summary>
        internal void SendTo(int id)
        {
            if (A == null) return;
            Send(JsonUtility.ToJson(Take()), id);
            FindDoors();
            foreach (var kv in doors) SendDoor(kv.Key, DoorState(kv.Value), id);
        }

        // ---- guest: show what the host has

        private void Apply(State s)
        {
            Phase before = A.Current, now = (Phase)s.phase;
            bool newListing = s.seed != Get<int>("seed"), wasEmptied = A.Emptied, team = s.leading && s.bid != A.CurrentBid && s.by >= 0 && s.by != sync.Me;
            var loot = (List<HeavyItem>)LootF.GetValue(A);
            var idx = (List<int>)LootIdxF.GetValue(A);
            if (newListing || before == Phase.WonByPlayer && now != Phase.WonByPlayer)
            {
                // What is left of the last one is kept, as the game does.
                var stored = (List<HeavyItem>)StoredF.GetValue(A);
                var storedIdx = (List<int>)StoredIdxF.GetValue(A);
                for (int i = 0; i < loot.Count; i++) if (loot[i] != null) { stored.Add(loot[i]); storedIdx.Add(i < idx.Count ? idx[i] : 0); }
                loot.Clear(); idx.Clear();
                if (Get<Texture2D[]>("fotolar") is Texture2D[] old) foreach (Texture2D t in old) if (t != null) UnityEngine.Object.Destroy(t);
                Set("fotolar", null);
            }
            if (now == Phase.WonByPlayer) { if (before != Phase.WonByPlayer) { loot.Clear(); idx.Clear(); } }
            else { idx.Clear(); idx.AddRange(s.loot); }
            if (s.depot != Get<int>("activeDepotIdx")) { RemoveBadge.Invoke(A, null); Activate.Invoke(A, new object[] { s.depot }); }
            Set("unlocked", s.unlocked); Set("playerJoined", s.joined); Set("listingDay", s.day); Set("seed", s.seed); Set("gunNo", s.gunNo); Set("gunSira", s.gunSira);
            Set("listingStart", s.start); Set("totalScrapValue", s.scrap); Set("plannedBags", s.planned); Set("wonAtHours", s.wonAt); Set("relistAtHours", s.relistAt);
            Prop("Current", now); Prop("AnyBid", s.any); Prop("CurrentBid", s.bid); Prop("Leader", s.leader); Prop("PlayerLeading", s.leading); Prop("TimeLeft", s.left);
            Prop("PlayerRegistered", s.registered); Prop("PaidBid", s.paidBid); Prop("FinalBid", s.finalBid); Prop("WinnerName", s.winner); Prop("Emptied", s.emptied);
            Prop("PaidFromCard", s.paidCard); Prop("PaidFromCash", s.paidCash); Prop("AutoBidMax", s.auto); Prop("ItemCount", s.items); Prop("UnitNo", s.unit);
            Prop("InfoBoxes", s.boxes); Prop("InfoBags", s.bags); Prop("InfoChests", s.chests); Prop("InfoBigItems", s.big); Prop("InfoSmallItems", s.small);
            var history = Get<List<AuctionRecordSave>>("history");
            history.Clear(); history.AddRange(s.history);
            var bots = Get<IList>("bots");
            bots.Clear();
            for (int i = 0; i < s.bots.Count && i < s.budgets.Count; i++) { object b = Activator.CreateInstance(BotType); BotName.SetValue(b, s.bots[i]); BotBudget.SetValue(b, s.budgets[i]); bots.Add(b); }
            var gone = Get<HashSet<string>>("withdrawn");
            gone.Clear(); gone.UnionWith(s.out_);
            var feed = Get<List<StorageAuction.BidEntry>>("feed");
            feed.Clear();
            for (int i = 0; i < s.feedName.Count; i++) feed.Add(new StorageAuction.BidEntry { name = s.feedName[i], chat = s.feedChat[i] == "" ? null : s.feedChat[i], amount = s.feedAmount[i], system = s.feedSystem[i] });
            by = s.by;

            bool mine = now == Phase.WonByPlayer && !s.emptied;
            (mine ? ShowBadge : RemoveBadge).Invoke(A, null);
            Signs.Invoke(A, null);
            if (!first)
            {
                // The game's own messages, in this player's language.
                if (before != Phase.Live && now == Phase.Live) ScreenToast.Show(Loc.F("Depo #{0} açık artırması BAŞLADI!", s.unit));
                if (before != Phase.WonByPlayer && now == Phase.WonByPlayer)
                {
                    ScreenToast.Show(Loc.F("KAZANDIN! Depo #{0} senin oldu (${1}), kapıyı açmaya git!", s.unit, s.paidBid.ToString("N0")));
                    if (GameAudio.Lib != null) GameAudio.Sfx(GameAudio.Lib.auctionWin);
                }
                if (before == Phase.Live && now == Phase.SoldToBot) WorldSync.Toast("Co-op: unit #" + s.unit + " went to " + s.winner + " for $" + s.finalBid + ".");
                if (team) SayBid(s.by, s.bid);
            }
            if (mine && (first || before != Phase.WonByPlayer) && A.ActiveDoor != null) A.GuideToDepot();
            if (s.emptied && !wasEmptied) JobTargetGuide.Clear(GuidePriority.Auction);
            first = false;
            Changed();
        }

        private void SayBid(int who, int bid)
        {
            if (sync.Session.Remotes.TryGetValue(who, out Remote r)) WorldSync.Toast("Co-op: " + r.Name + " bid $" + bid + " for you all.");
        }

        // ---- messages

        internal void OnMessage(int from, BinaryReader r)
        {
            var op = (Op)r.ReadByte();
            if (op == Op.Door) { OnDoor(from, r); return; }
            if (op == Op.State) { string json = r.ReadString(); if (!sync.IsHost && A != null) Apply(JsonUtility.FromJson<State>(json)); return; }
            if (!sync.IsHost || A == null) return;
            bool applying = WorldSync.Applying;
            WorldSync.Applying = false; // What this costs or pays goes to everyone.
            try
            {
                switch (op)
                {
                    case Op.Unlock: A.Unlock(); break;
                    case Op.Join:
                        if (r.ReadInt32() != Get<int>("seed") || A.Current != Phase.Scheduled || A.PlayerRegistered) break;
                        Prop("PlayerRegistered", true);
                        Signs.Invoke(A, null);
                        Changed();
                        WorldSync.Toast("Co-op: you all joined the auction of unit #" + A.UnitNo + ".");
                        break;
                    case Op.Bid:
                    {
                        int raise = r.ReadInt32(), seen = r.ReadInt32(), seed = r.ReadInt32();
                        if (seed != Get<int>("seed") || raise < 0 || A.PlayerLeading) break;
                        // Someone else bid in the meantime: never bid more than this player saw.
                        if (Price(raise) > seen) break;
                        int was = A.CurrentBid;
                        bidder = from;
                        try { A.PlayerBidRaise(raise); } finally { bidder = 0; }
                        if (A.PlayerLeading && A.CurrentBid != was) SayBid(from, A.CurrentBid);
                        break;
                    }
                    case Op.Auto: A.SetAutoBid(Mathf.Max(0, r.ReadInt32())); break;
                    case Op.Box:
                    {
                        string key = r.ReadString();
                        int value = r.ReadInt32();
                        A.KoliAcildi(sync.Objects.Find(key) as HeavyItem, value);
                        break;
                    }
                }
            }
            finally { WorldSync.Applying = applying; }
        }

        /// <summary>What a bid with this raise would cost now.</summary>
        private static int Price(int raise) => A.AnyBid ? A.CurrentBid + Mathf.Max(A.Increment, raise) : A.StartPrice;

        // ---- roller doors

        private void FindDoors()
        {
            if (doors.Count > 0) return;
            foreach (GarageDoorOpener d in UnityEngine.Object.FindObjectsByType<GarageDoorOpener>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                string id = SaveId.PathOf(d.transform);
                doors[id] = d; doorState[id] = DoorState(d);
            }
        }

        private static int DoorState(GarageDoorOpener d) => (d.IsLocked ? 1 : 0) | (d.IsOpen ? 2 : 0);
        private static readonly FieldInfo DoorLocked = AccessTools.Field(typeof(GarageDoorOpener), "locked"), DoorOpen = AccessTools.Field(typeof(GarageDoorOpener), "_open"),
            DoorOpened = AccessTools.Field(typeof(GarageDoorOpener), "OpenedByPlayer");

        private void CheckDoors()
        {
            FindDoors();
            foreach (var kv in doors)
            {
                if (kv.Value == null) continue;
                int now = DoorState(kv.Value);
                if (doorState[kv.Key] == now) continue;
                doorState[kv.Key] = now;
                if (sync.IsHost || (now & 2) != 0) SendDoor(kv.Key, now, -1); // Only the host closes and locks.
            }
        }

        private void SendDoor(string id, int state, int only)
        {
            Action<BinaryWriter> body = w => { w.Write((byte)Op.Door); w.Write(id); w.Write(state); };
            if (only >= 0) sync.Session.SendGameTo(only, (byte)Kind.Auction, body); else sync.Session.SendGame((byte)Kind.Auction, body);
        }

        private void OnDoor(int from, BinaryReader r)
        {
            string id = r.ReadString();
            int state = r.ReadInt32();
            FindDoors();
            if (!doors.TryGetValue(id, out GarageDoorOpener d) || d == null) return;
            bool opens = (state & 2) != 0 && !d.IsOpen;
            if (sync.IsHost)
            {
                if ((state & 2) == 0) return;
                if (d.IsLocked) { SendDoor(id, DoorState(d), from); return; } // Locked again in the meantime.
            }
            else DoorLocked.SetValue(d, (state & 1) != 0);
            DoorOpen.SetValue(d, (state & 2) != 0);
            if (opens && GameAudio.Lib != null && GameAudio.Lib.garageDoor != null) GameAudio.SfxAt(GameAudio.Lib.garageDoor, d.transform.position + Vector3.up * 1.5f, 0.8f);
            if (!sync.IsHost) { doorState[id] = DoorState(d); return; }
            if (opens) (DoorOpened.GetValue(null) as Action<GarageDoorOpener>)?.Invoke(d); // The story on the host waits for this.
            // The change is passed on by CheckDoors.
        }

        // ---- hooks

        private static WorldSync Live => WorldSync.Current != null && WorldSync.Current.Live ? WorldSync.Current : null;
        private static void Ask(Action<BinaryWriter> body) => Live?.Session.SendGame((byte)Kind.Auction, body);

        [HarmonyPatch(typeof(StorageAuction), nameof(StorageAuction.Unlock))]
        private static class UnlockPatch
        {
            private static bool Prefix(StorageAuction __instance)
            {
                if (!WorldSync.IsGuest) return true;
                if (!__instance.Unlocked) Ask(w => w.Write((byte)Op.Unlock));
                return false;
            }
        }

        /// <summary>Listings come from the host.</summary>
        [HarmonyPatch(typeof(StorageAuction), "NewListing")]
        private static class ListingPatch { private static bool Prefix() => !WorldSync.IsGuest; }

        /// <summary>The scan itself runs here, with the game's own checks and messages. Only the result goes to the host.</summary>
        [HarmonyPatch(typeof(StorageAuction), nameof(StorageAuction.HandleQrScan))]
        private static class ScanPatch
        {
            private static void Prefix(StorageAuction __instance, out bool __state) => __state = __instance.PlayerRegistered;
            private static void Postfix(StorageAuction __instance, bool __state)
            {
                if (WorldSync.IsGuest && !__state && __instance.PlayerRegistered) Ask(w => { w.Write((byte)Op.Join); w.Write(Get<int>("seed")); });
            }
        }

        [HarmonyPatch(typeof(StorageAuction), nameof(StorageAuction.PlayerBidRaise))]
        private static class BidPatch
        {
            private static bool Prefix(StorageAuction __instance, int raise, out int __state)
            {
                __state = __instance.CurrentBid;
                if (!WorldSync.IsGuest) return true;
                Phase p = __instance.Current;
                if (p != Phase.Live && p != Phase.Scheduled || __instance.PlayerLeading) return false;
                int price = Price(raise);
                // The game itself says why it is not possible.
                if (p == Phase.Scheduled && (!__instance.PlayerRegistered || __instance.BeginnerAuction && StorageAuction.PlayerFunds() < StorageAuction.BeginnerMaxPrice) || StorageAuction.PlayerFunds() < price) return true;
                Ask(w => { w.Write((byte)Op.Bid); w.Write(raise); w.Write(price); w.Write(Get<int>("seed")); });
                return false;
            }
            private static void Postfix(StorageAuction __instance, int __state)
            {
                WorldSync s = Live;
                if (s != null && s.IsHost && __instance.PlayerLeading && __instance.CurrentBid != __state) s.Auction.by = automatic ? -1 : bidder;
            }
        }

        [HarmonyPatch(typeof(StorageAuction), "TickAutoBid")]
        private static class AutoPatch
        {
            private static void Prefix() => automatic = true;
            private static void Finalizer() => automatic = false;
        }

        [HarmonyPatch(typeof(StorageAuction), nameof(StorageAuction.SetAutoBid))]
        private static class SetAutoPatch
        {
            private static bool Prefix(int max)
            {
                if (!WorldSync.IsGuest) return true;
                Ask(w => { w.Write((byte)Op.Auto); w.Write(max); });
                return false;
            }
        }

        /// <summary>The value found in a box belongs in the record of the auction, which the host keeps.</summary>
        [HarmonyPatch(typeof(StorageAuction), nameof(StorageAuction.KoliAcildi))]
        private static class BoxPatch
        {
            private static bool Prefix(HeavyItem koli, int deger)
            {
                if (!WorldSync.IsGuest) return true;
                string key = Live == null ? "" : Live.Objects.KeyOf(koli);
                Ask(w => { w.Write((byte)Op.Box); w.Write(key); w.Write(deger); });
                return false;
            }
        }

        /// <summary>The flight through the room is for the player who opened the door.</summary>
        [HarmonyPatch(typeof(DepotRevealCinematic), "OnDoorOpened")]
        private static class CinematicPatch { private static bool Prefix() => !WorldSync.Applying; }

        // A unit is not locked while any player is in it or at its door. The game only knows the player on this PC.

        private static bool AnyRemote(Func<Vector3, bool> test)
        {
            WorldSync s = Live;
            if (s == null || !s.IsHost) return false;
            foreach (int id in s.Session.Remotes.Keys) if (s.LastPlace(id, out Vector3 at) && test(at)) return true;
            return false;
        }

        [HarmonyPatch(typeof(StorageAuction), "PlayerInside")]
        private static class InsidePatch
        {
            private static void Postfix(BoxCollider area, float padM, ref bool __result)
            {
                if (!__result && area != null) __result = AnyRemote(p => (bool)Inside.Invoke(null, new object[] { area, p + Vector3.up * 0.5f, padM + 0.5f }));
            }
        }

        [HarmonyPatch(typeof(StorageAuction), "OyuncuKapida")]
        private static class AtDoorPatch
        {
            private static void Postfix(StorageAuction.Depot dp, ref bool __result)
            {
                if (__result || dp == null || dp.door == null) return;
                Vector3 door = dp.door.transform.position;
                __result = AnyRemote(p => { p -= door; p.y = 0f; return p.sqrMagnitude < 6.25f; });
            }
        }

        /// <summary>Before a new listing the host's game lifts things out of the floor. Guests' things too, and those must stay up.</summary>
        [HarmonyPatch(typeof(StorageAuction), "GomuluyuKaldir")]
        private static class LiftPatch { internal static void Postfix() { if (Live != null && Live.IsHost) Live.Objects.KeepMoved(); } }

        /// <summary>Thieves do not take what a guest is carrying. On the host that thing is hidden where it was picked up.</summary>
        [HarmonyPatch(typeof(StorageAuction), "ResolveLootDeadline")]
        private static class ThiefPatch
        {
            private static void Prefix(out List<KeyValuePair<Transform, Vector3>> __state)
            {
                __state = new List<KeyValuePair<Transform, Vector3>>();
                if (Live == null) return;
                foreach (HeavyItem h in Live.Objects.HeaviesWithSomeone()) { __state.Add(new KeyValuePair<Transform, Vector3>(h.transform, h.transform.position)); h.transform.position += Vector3.up * 5000f; }
            }
            private static void Postfix(List<KeyValuePair<Transform, Vector3>> __state) { foreach (var kv in __state) if (kv.Key != null) kv.Key.position = kv.Value; }
        }

        /// <summary>The game puts loot back that ended up in another unit, unless the player carried it there. Guests carry things too.</summary>
        [HarmonyPatch(typeof(StorageAuction), "GanimetKurtar")]
        private static class RescuePatch
        {
            private static readonly FieldInfo Touched = Field("_elleAlinan");
            private static void Prefix() { if (Live != null) ((HashSet<HeavyItem>)Touched.GetValue(null)).UnionWith(Live.Objects.HeaviesOfOthers()); }
        }
    }
}
