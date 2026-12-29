using System;
using System.Collections.Generic;
using System.IO;
using DDS.SaveSystem;
using DumpsterCoop.Net;
using HarmonyLib;
using UnityEngine;

namespace DumpsterCoop.Game
{
    internal enum Kind : byte
    {
        WalletChange = 1, WalletState, Ledger, Clock, Refill,
        Claim, Granted, Denied, Release,
        Can, Section,
        ObjState, ObjMove, ObjGone,
        Vehicle,
        Weigh, Carried, Pockets, Condition, Quest, Fuel, Job, Market, Auction, Stall, Neighbours, Door, Channel, Seat, Rest, Town, Sort
    }

    /// <summary>Everything the players share besides seeing each other. One instance per session.</summary>
    internal sealed class WorldSync
    {
        internal static WorldSync Current { get; private set; }
        /// <summary>Set while a change from another player is being applied, so our own hooks ignore it.</summary>
        internal static bool Applying;
        /// <summary>This PC shows the host's world. Clock-driven rent, tax, sales and so on must only run on the host.</summary>
        internal static bool IsGuest => GuestWorld.Active;

        internal readonly Session Session;
        internal readonly Claims Claims;
        internal readonly Money Money;
        internal readonly Cans Cans;
        internal readonly Sections Sections;
        internal readonly Objects Objects;
        internal readonly Vehicles Vehicles;
        internal readonly Weighing Weighing;
        internal readonly OfficeJobs OfficeJobs;
        internal readonly Market Market;
        internal readonly Auction Auction;
        internal readonly Containers Containers;
        internal readonly Sorting Sorting;
        internal readonly Stall Stall;
        internal readonly Neighbours Neighbours;
        internal readonly Doors Doors;
        internal readonly Channel Channel;
        internal readonly Seats Seats;
        internal readonly Rest Rest;
        internal readonly Counters Counters;
        internal readonly Town Town;
        private float nextClock;
        private bool started;

        internal bool Started => started;
        internal bool IsHost => Session.IsHost;
        internal int Me => Session.LocalId;
        internal bool Live => started && Session.Phase == Phase.Playing && GameWorld.InGame;

        internal WorldSync(Session s)
        {
            Session = s;
            Claims = new Claims(this);
            Sorting = new Sorting(this);
            Money = new Money(this);
            Cans = new Cans(this);
            Sections = new Sections(this);
            Objects = new Objects(this);
            Vehicles = new Vehicles(this);
            Weighing = new Weighing(this);
            OfficeJobs = new OfficeJobs(this);
            Market = new Market(this);
            Auction = new Auction(this);
            Containers = new Containers(this);
            Stall = new Stall(this);
            Neighbours = new Neighbours(this);
            Doors = new Doors(this);
            Channel = new Channel(this);
            Seats = new Seats(this);
            Rest = new Rest(this);
            Counters = new Counters(this);
            Town = new Town(this);
            s.GameMessage += OnMessage;
            s.PlayerReady += OnReady;
            s.PlayerLeft += OnLeft;
            Current = this;
        }

        /// <summary>worldGone: the scene was already replaced, so nothing can be put down in it.</summary>
        internal void Close(bool worldGone)
        {
            if (IsHost && started && !worldGone && GameWorld.InGame) Objects.EveryoneLeaves();
            Riding.Close(worldGone);
            if (Current == this) Current = null;
            Objects.Close();
            Seats.Close();
            Vehicles.Close();
            started = false;
        }

        internal void Tick()
        {
            if (Session.Phase != Phase.Playing || !GameWorld.InGame || GameWorld.Player == null) return;
            if (!started)
            {
                started = true;
                Objects.Start();
                Stall.Start();
                Neighbours.Start();
                Doors.Start();
                Channel.Start();
                Sections.Start();
                Money.Start();
            }
            RememberPlaces();
            Try("Claims", () => Claims.Tick());
            Try("Cans", () => Cans.Tick());
            Try("Auction", () => Auction.Tick());
            Try("Objects", () => Objects.Tick());
            Try("Vehicles", () => Vehicles.Tick());
            Try("Market", () => Market.Tick());
            Try("Containers", () => Containers.Tick());
            Try("Sorting", () => Sorting.Tick());
            Try("Stall", () => Stall.Tick());
            Try("Neighbours", () => Neighbours.Tick());
            Try("Doors", () => Doors.Tick());
            Try("Channel", () => Channel.Tick());
            Try("Counters", () => Counters.Tick());
            Try("Riding", () => Riding.Tick());
            Try("Seats", () => Seats.Tick());
            Try("Rest", () => Rest.Tick());
            Try("Town", () => Town.Tick());
            Try("Sections", () => Sections.Tick());
            if (IsHost && Time.unscaledTime >= nextClock)
            {
                nextClock = Time.unscaledTime + 1f;
                TimeOfDay t = TimeOfDay.Instance;
                if (t != null) Session.SendGame((byte)Kind.Clock, w => { w.Write(t.Day); w.Write(t.CurrentHour); });
            }
        }

        /// <summary>Lab only: this part goes wrong every time.</summary>
        internal static string FailForTest = "";
        private static readonly HashSet<string> failed = new HashSet<string>();

        /// <summary>
        /// One part that goes wrong, for example on something odd in someone's world, must not end the session for everyone.
        /// The rest goes on. The log gets each problem once.
        /// </summary>
        private static void Try(string part, Action what)
        {
            try { if (part == FailForTest) throw new ArgumentException("a test fault in " + part); what(); }
            catch (Exception e)
            {
                string where = part + ": " + e.GetType().Name + " " + new System.Diagnostics.StackTrace(e, false).GetFrame(0)?.GetMethod()?.Name;
                if (failed.Add(where)) Plugin.Out.LogError("part of co-op failed, the rest goes on. " + part + ": " + e);
            }
        }

        private readonly Dictionary<int, Vector3> lastPlace = new Dictionary<int, Vector3>();

        /// <summary>Where a player was last seen. Still known just after they left.</summary>
        internal bool LastPlace(int id, out Vector3 at) => lastPlace.TryGetValue(id, out at);

        internal void RememberPlaces()
        {
            foreach (Remote r in Session.Remotes.Values) if (r.HasPose) lastPlace[r.Id] = new Vector3(r.Pose.X, r.Pose.Y, r.Pose.Z);
        }

        /// <summary>Called right before the host's world is captured for a new guest.</summary>
        internal void BeforeHostCapture() => Tick();

        private void OnReady(int id)
        {
            Try("Money", () => Money.SendState());
            Try("Cans", () => Cans.SendChangedTo(id));
            Try("Sections", () => Sections.SendAllTo(id));
            Try("OfficeJobs", () => OfficeJobs.SendTo(id));
            Try("Auction", () => Auction.SendTo(id));
            Try("Objects", () => Objects.SendAllTo(id));
            Try("Vehicles", () => Vehicles.SendAllTo(id));
            Try("Market", () => Market.SendTo(id));
            Try("Neighbours", () => Neighbours.SendTo(id));
            Try("Doors", () => Doors.SendTo(id));
            Try("Channel", () => Channel.SendTo(id));
            Try("Seats", () => Seats.SendTo(id));
            Try("Rest", () => Rest.SendTo(id));
            Try("Stall", () => Stall.SendTo(id));
            Try("Weighing", () => Weighing.SendTo(id));
            Try("QuestCard", () => QuestCard.SendTo(id));
            Try("Town", () => Town.SendTo(id));
        }

        private void OnLeft(int id)
        {
            Try("Claims", () => Claims.PlayerLeft(id));
            Try("Sorting", () => Sorting.PlayerLeft(id));
            Try("Money", () => Money.PlayerLeft(id));
            Try("Objects", () => Objects.PlayerLeft(id));
            Try("Vehicles", () => Vehicles.PlayerLeft(id));
            Try("Stall", () => Stall.PlayerLeft(id));
            Try("Market", () => Market.PlayerLeft(id));
            Try("Channel", () => Channel.PlayerLeft(id));
            Try("Seats", () => Seats.PlayerLeft(id));
            Try("Rest", () => Rest.PlayerLeft(id));
        }

        private void OnMessage(int from, byte kind, BinaryReader r)
        {
            bool before = Applying;
            Applying = true;
            try
            {
                switch ((Kind)kind)
                {
                    case Kind.WalletChange: if (IsHost) Money.OnChange(from, r); break;
                    case Kind.WalletState: if (!IsHost) Money.OnState(r); break;
                    case Kind.Ledger: Money.OnLedger(from, r); break;
                    case Kind.Clock: if (!IsHost) OnClock(r.ReadInt32(), r.ReadSingle()); break;
                    case Kind.Refill: if (!IsHost) Cans.RefillAll(); break;
                    case Kind.Claim: if (IsHost) Claims.OnClaim(from, r.ReadString()); break;
                    case Kind.Granted: if (!IsHost) { Applying = false; Claims.OnAnswer(r.ReadString(), true); } break;
                    case Kind.Denied: if (!IsHost) Claims.OnAnswer(r.ReadString(), false); break;
                    case Kind.Release: if (IsHost) Claims.OnRelease(from, r.ReadString()); break;
                    case Kind.Can: Cans.OnState(from, r); break;
                    case Kind.Section: Sections.OnState(from, r); break;
                    case Kind.ObjState: Objects.OnState(from, r); break;
                    case Kind.ObjMove: Objects.OnMove(from, r); break;
                    case Kind.ObjGone: Objects.OnGone(from, r); break;
                    case Kind.Vehicle: Vehicles.OnState(from, r); break;
                    case Kind.Weigh: Weighing.OnState(from, r); break;
                    case Kind.Carried: Objects.OnCarried(from, r.ReadInt32(), r.ReadString()); break;
                    case Kind.Pockets: if (IsHost) Objects.OnPockets(from, r.ReadString()); break;
                    case Kind.Condition: Vehicles.OnCondition(from, r); break;
                    case Kind.Market: Market.OnMessage(from, r); break;
                    case Kind.Stall: Stall.OnMessage(from, r); break;
                    case Kind.Neighbours: Neighbours.OnMessage(from, r); break;
                    case Kind.Door: Doors.OnMessage(from, r); break;
                    case Kind.Channel: Channel.OnMessage(from, r); break;
                    case Kind.Rest: Applying = false; Rest.OnMessage(from, r); break;
                    case Kind.Town: Town.OnMessage(from, r); break;
                    case Kind.Sort: Sorting.OnMessage(from, r); break;
                    case Kind.Seat: Seats.OnMessage(from, r); break;
                    case Kind.Auction: Auction.OnMessage(from, r); break;
                    case Kind.Job: OfficeJobs.OnMessage(from, r); break;
                    case Kind.Fuel: Vehicles.OnFuel(from, r); break;
                    case Kind.Quest: if (!IsHost) QuestCard.OnState(r); break;
                    default: throw new InvalidDataException("unknown kind " + kind);
                }
            }
            finally { Applying = before; }
        }

        private static readonly System.Reflection.MethodInfo SetHour = AccessTools.PropertySetter(typeof(TimeOfDay), nameof(TimeOfDay.CurrentHour));
        internal static bool AdvancingClock;

        private static void OnClock(int day, float hour)
        {
            TimeOfDay t = TimeOfDay.Instance;
            if (t == null || float.IsNaN(hour) || hour < 0f || hour > 24f) return;
            float ahead = (day - t.Day) * 24f + hour - t.CurrentHour;
            if (ahead > 0.01f && ahead < 24f * 14f)
            {
                AdvancingClock = true;
                try { t.AdvanceHours(ahead); } finally { AdvancingClock = false; }
            }
            else if (day == t.Day && ahead < -0.01f) SetHour.Invoke(t, new object[] { hour });
            else if (ahead < -0.01f) t.SetDateTime(day, hour);
        }

        internal static void Toast(string text) => ScreenToast.Show(text, ScreenToast.Tone.Warn);
    }

    /// <summary>
    /// Asks the host before using something only one player may use at a time. On the host the answer is immediate.
    /// On a guest the action is stopped, and repeated when the host agrees.
    /// </summary>
    internal sealed class Claims
    {
        private const double Forever = 1e12;
        private readonly WorldSync sync;
        private readonly LockTable table = new LockTable();
        private string waiting;
        private Action onGranted;
        private float waitingSince;
        private static string bypass; // The claim that was just granted and is being acted on.

        internal Claims(WorldSync s) { sync = s; }

        private static double SecondsFor(string key) => key.StartsWith("obj:", StringComparison.Ordinal) || key.StartsWith("pay:", StringComparison.Ordinal) ? 3.0 : Forever;

        /// <summary>True: go ahead now. False: stop; "retry" runs if the host agrees.</summary>
        internal bool Ask(string key, Action retry)
        {
            if (bypass == key) return true;
            if (sync.IsHost)
            {
                if (Free(key, 0) && table.Acquire(key, 0, Time.realtimeSinceStartupAsDouble, SecondsFor(key))) return true;
                Refused(key);
                return false;
            }
            if (waiting != null && Time.unscaledTime - waitingSince < 3f) { Plugin.Out.LogInfo("still waiting for \"" + waiting + "\", so not asked: " + key); return false; }
            waiting = key; onGranted = retry; waitingSince = Time.unscaledTime;
            sync.Session.SendGame((byte)Kind.Claim, w => w.Write(key));
            return false;
        }

        private bool Free(string key, int who) => !key.StartsWith("obj:", StringComparison.Ordinal) || sync.Objects.CanTake(key.Substring(4), who);

        private static void Refused(string key) { Plugin.Out.LogInfo("refused: " + key); WorldSync.Toast("Another player is using this."); }

        internal void OnClaim(int from, string key)
        {
            bool ok = key.Length < 600 && Free(key, from) && table.Acquire(key, from, Time.realtimeSinceStartupAsDouble, SecondsFor(key));
            sync.Session.SendGameTo(from, (byte)(ok ? Kind.Granted : Kind.Denied), w => w.Write(key));
        }

        internal void OnAnswer(string key, bool ok)
        {
            if (waiting != key) { if (ok) Release(key); return; }
            Action act = onGranted;
            waiting = null; onGranted = null;
            if (!ok) { Refused(key); return; }
            bypass = key;
            try { act?.Invoke(); } finally { bypass = null; }
        }

        internal void Release(string key)
        {
            if (sync.IsHost) table.Release(key, 0);
            else sync.Session.SendGame((byte)Kind.Release, w => w.Write(key));
        }

        internal bool Busy(string key, int who) => table.TakenFrom(key, who, Time.realtimeSinceStartupAsDouble);
        internal bool Reserved(string key) => table.TakenFrom(key, 0, Time.realtimeSinceStartupAsDouble);
        internal void OnRelease(int from, string key) => table.Release(key, from);
        internal void PlayerLeft(int id) => table.ReleaseAll(id);
        internal void Tick() { if (waiting != null && Time.unscaledTime - waitingSince > 5f) { waiting = null; onGranted = null; } }
    }

    /// <summary>One wallet for everyone: cash and card.</summary>
    internal sealed class Money
    {
        private static readonly System.Reflection.MethodInfo SetCash = AccessTools.PropertySetter(typeof(PlayerEconomy), nameof(PlayerEconomy.Money));
        private static readonly System.Reflection.MethodInfo SetCard = AccessTools.PropertySetter(typeof(CreditCard), nameof(CreditCard.Balance));
        private static readonly System.Reflection.FieldInfo CashEvent = AccessTools.Field(typeof(PlayerEconomy), "OnMoneyChanged");
        private static readonly System.Reflection.FieldInfo CardEvent = AccessTools.Field(typeof(CreditCard), "OnBalanceChanged");

        private readonly WorldSync sync;
        private readonly GuestWallet guest = new GuestWallet();
        private readonly Dictionary<int, uint> confirmed = new Dictionary<int, uint>();

        internal Money(WorldSync s) { sync = s; }

        internal void Start()
        {
            if (!sync.IsHost && PlayerEconomy.Instance != null && CreditCard.Instance != null)
                guest.FromHost(PlayerEconomy.Instance.Money, CreditCard.Instance.Balance, 0);
        }

        internal void SendState()
        {
            if (!sync.IsHost || PlayerEconomy.Instance == null || CreditCard.Instance == null) return;
            int cash = PlayerEconomy.Instance.Money, card = CreditCard.Instance.Balance;
            foreach (int id in sync.Session.ReadyGuests())
            {
                confirmed.TryGetValue(id, out uint seq);
                sync.Session.SendGameTo(id, (byte)Kind.WalletState, w => { w.Write(cash); w.Write(card); w.Write(seq); });
            }
        }

        private void Changed(int cash, int card)
        {
            if (cash == 0 && card == 0) return;
            if (sync.IsHost) { SendState(); return; }
            uint seq = guest.Add(cash, card);
            sync.Session.SendGame((byte)Kind.WalletChange, w => { w.Write(seq); w.Write(cash); w.Write(card); });
        }

        internal void OnChange(int from, BinaryReader r)
        {
            uint seq = r.ReadUInt32();
            int cash = r.ReadInt32(), card = r.ReadInt32();
            // Two players can spend the last money at the same moment. The balance then goes below zero until it is earned back.
            Show(PlayerEconomy.Instance.Money + cash, CreditCard.Instance.Balance + card);
            confirmed[from] = seq;
            SendState();
        }

        internal void OnState(BinaryReader r)
        {
            guest.FromHost(r.ReadInt32(), r.ReadInt32(), r.ReadUInt32());
            Show(guest.Cash, guest.Card);
        }

        internal void PlayerLeft(int id) => confirmed.Remove(id);

        private static void Show(int cash, int card)
        {
            PlayerEconomy e = PlayerEconomy.Instance;
            CreditCard c = CreditCard.Instance;
            if (e != null && e.Money != cash)
            {
                SetCash.Invoke(e, new object[] { cash });
                (CashEvent.GetValue(e) as Action<int>)?.Invoke(cash);
            }
            if (c != null && c.Balance != card)
            {
                SetCard.Invoke(c, new object[] { card });
                (CardEvent.GetValue(c) as Action<int>)?.Invoke(card);
            }
        }

        internal void OnLedger(int from, BinaryReader r)
        {
            string title = r.ReadString();
            int amount = r.ReadInt32();
            bool card = r.ReadBoolean();
            BankLedger.Log(title, amount, card);
            if (sync.IsHost) SendLedger(title, amount, card, from);
        }

        private void SendLedger(string title, int amount, bool card, int except) =>
            sync.Session.SendGame((byte)Kind.Ledger, w => { w.Write(title ?? ""); w.Write(amount); w.Write(card); }, except);

        private static WorldSync Tracking => WorldSync.Applying || WorldSync.Current == null || !WorldSync.Current.Live ? null : WorldSync.Current;

        [HarmonyPatch]
        private static class CashPatch
        {
            private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(PlayerEconomy), nameof(PlayerEconomy.AddMoney));
                yield return AccessTools.Method(typeof(PlayerEconomy), nameof(PlayerEconomy.TrySpend));
                yield return AccessTools.Method(typeof(PlayerEconomy), nameof(PlayerEconomy.SetMoney));
            }
            private static void Prefix(PlayerEconomy __instance, out int __state) => __state = __instance.Money;
            private static void Postfix(PlayerEconomy __instance, int __state) => Tracking?.Money.Changed(__instance.Money - __state, 0);
        }

        [HarmonyPatch]
        private static class CardPatch
        {
            private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(CreditCard), nameof(CreditCard.Deposit));
                yield return AccessTools.Method(typeof(CreditCard), nameof(CreditCard.TryWithdraw));
                yield return AccessTools.Method(typeof(CreditCard), nameof(CreditCard.SetBalance));
            }
            private static void Prefix(CreditCard __instance, out int __state) => __state = __instance.Balance;
            private static void Postfix(CreditCard __instance, int __state) => Tracking?.Money.Changed(0, __instance.Balance - __state);
        }

        [HarmonyPatch(typeof(BankLedger), nameof(BankLedger.Log))]
        private static class LedgerPatch
        {
            private static void Postfix(string title, int amount, bool card)
            {
                if (amount != 0) Tracking?.Money.SendLedger(title, amount, card, -1);
            }
        }
    }

    /// <summary>Dumpsters: one digger at a time, and everyone finds what is left.</summary>
    internal sealed class Cans
    {
        private readonly WorldSync sync;
        private readonly Dictionary<string, GarbageCan> byId = new Dictionary<string, GarbageCan>();
        private readonly HashSet<string> changed = new HashSet<string>();
        private string mine;       // The dumpster this player has claimed.
        private bool wasOpen;
        private float claimedAt;

        internal Cans(WorldSync s) { sync = s; }

        internal GarbageCan Find(string id)
        {
            if (byId.Count == 0)
                foreach (var c in UnityEngine.Object.FindObjectsByType<GarbageCan>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    byId[SaveableIdentity.IdFor(c)] = c;
            return byId.TryGetValue(id, out var found) ? found : null;
        }

        private bool Gate(GarbageCan can, Action open)
        {
            string id = SaveableIdentity.IdFor(can);
            if (mine == id) return true;
            if (!sync.Claims.Ask("can:" + id, open)) return false;
            mine = id; wasOpen = false; claimedAt = Time.unscaledTime;
            return true;
        }

        internal void Tick()
        {
            if (mine == null) return;
            bool open = PileDigScreen.IsOpen || RummageScreen.IsOpen;
            if (open) { wasOpen = true; return; }
            if (!wasOpen && Time.unscaledTime - claimedAt < 2f) return;
            string id = mine;
            mine = null;
            if (wasOpen) Send(id, -1);
            sync.Claims.Release("can:" + id);
        }

        private static GarbageCanSave Capture(string id, GarbageCan c) => new GarbageCanSave
        {
            id = id, open = c.IsOpen, pending = c.CapturePending(), cooldown = c.CooldownRemaining, depth = c.Depth, pile = c.CapturePile()
        };

        private void Send(string id, int except, int only = -1)
        {
            GarbageCan c = Find(id);
            if (c == null) return;
            changed.Add(id);
            string json = JsonUtility.ToJson(Capture(id, c));
            // JsonUtility turns "no pile" into an empty one, so say which it is.
            bool pile = c.CapturePile() != null;
            Action<BinaryWriter> body = w => { w.Write(json); w.Write(pile); };
            if (only >= 0) sync.Session.SendGameTo(only, (byte)Kind.Can, body);
            else sync.Session.SendGame((byte)Kind.Can, body, except);
        }

        internal void OnState(int from, BinaryReader r)
        {
            var s = JsonUtility.FromJson<GarbageCanSave>(r.ReadString());
            bool pile = r.ReadBoolean();
            GarbageCan c = Find(s.id);
            if (c == null) return;
            if (s.open) c.ApplyOpen(true);
            c.ApplyPending(s.pending);
            c.ApplyCooldown(s.cooldown);
            c.ApplyDepth(s.depth);
            c.ApplyPile(pile ? s.pile : null);
            if (sync.IsHost) Send(s.id, from);
        }

        internal void SendChangedTo(int id) { foreach (string c in new List<string>(changed)) Send(c, -1, id); }

        internal void RefillAll()
        {
            Find("");
            foreach (GarbageCan c in byId.Values) if (c != null) c.Tazele();
        }

        [HarmonyPatch(typeof(PileDigScreen), nameof(PileDigScreen.Open))]
        private static class DigPatch
        {
            private static bool Prefix(PileDigCan c)
            {
                WorldSync s = WorldSync.Current;
                if (s == null || !s.Live || c == null || c.Garbage == null || PileDigScreen.IsOpen) return true;
                return s.Cans.Gate(c.Garbage, () => { if (c != null) PileDigScreen.Open(c); });
            }
        }

        [HarmonyPatch(typeof(RummageScreen), nameof(RummageScreen.Open))]
        private static class RummagePatch
        {
            private static bool Prefix(GarbageCan c)
            {
                WorldSync s = WorldSync.Current;
                if (s == null || !s.Live || c == null || RummageScreen.IsOpen) return true;
                return s.Cans.Gate(c, () => { if (c != null) RummageScreen.Open(c); });
            }
        }

        /// <summary>Sleeping refills every dumpster. In a session only the host's sleep does, for everyone.</summary>
        [HarmonyPatch(typeof(GarbageCan), nameof(GarbageCan.Tazele))]
        private static class RefillPatch
        {
            private static int sentFrame = -1;
            private static bool Prefix()
            {
                WorldSync s = WorldSync.Current;
                if (WorldSync.Applying) return true;
                if (WorldSync.IsGuest) return !SleepScreen.IsSleeping; // The normal refill timer still runs.
                if (s != null && s.Live && SleepScreen.IsSleeping && sentFrame != Time.frameCount)
                {
                    sentFrame = Time.frameCount;
                    s.Session.SendGame((byte)Kind.Refill, w => { });
                }
                return true;
            }
        }
    }

    internal static class GuestLimits
    {
        /// <summary>The nightly round takes a bag only when nobody is near it. The game knows just one player.</summary>
        [HarmonyPatch(typeof(SokakPosetTemizligi), "Goruyor")]
        private static class StreetBagPatch
        {
            private static void Postfix(GarbageBag b, ref bool __result)
            {
                WorldSync s = WorldSync.Current;
                if (__result || s == null || !s.Live || !s.IsHost) return;
                __result = s.Objects.Reserved(b.gameObject);
                foreach (int id in s.Session.ReadyGuests()) if (s.LastPlace(id, out Vector3 at) && (at - b.transform.position).sqrMagnitude < 900f) __result = true;
            }
        }

        /// <summary>A guest's sleep rests the guest, but does not move the shared clock.</summary>
        [HarmonyPatch(typeof(TimeOfDay), nameof(TimeOfDay.AdvanceHours))]
        private static class SleepPatch
        {
            private static bool Prefix() => !WorldSync.IsGuest || WorldSync.AdvancingClock;
        }

        /// <summary>Clock-driven money and ownership. On a guest these would charge or pay everyone a second time.</summary>
        [HarmonyPatch]
        private static class HostOnlyPatch
        {
            private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                foreach (Type t in new[]
                {
                    typeof(LoanRuntime), typeof(TaxRuntime), typeof(HomeOwnership), typeof(MotelRoom), typeof(DDS.Phone.MarketplaceManager),
                    typeof(UsedCarMarket), typeof(DDS.Phone.SpamCallManager), typeof(TheftRuntime), typeof(KargoOtomati), typeof(KiralikArac),
                    typeof(OyuncuDeposu), typeof(UtilityOutageRuntime),
                    // The host decides when a quest is done and pays its reward once. What guests do still counts, through the shared record.
                    typeof(GorevYoneticisi), typeof(IlkGorev), typeof(IkinciGorev), typeof(UcuncuGorev), typeof(DorduncuGorev),
                    typeof(BesinciGorev), typeof(AltinciGorev), typeof(YedinciGorev), typeof(SekizinciGorev),
                    typeof(OtoBirlestir), typeof(ToteToparla), typeof(AcikEsyaHirsizligi), typeof(DDS.Phone.StorageAuction), // Theft of things left outside too.
                    typeof(SokakPosetTemizligi) // Bags left in the street, if the host has that on.
                    // Merging and tidying of nearby bags: the host does it for everyone.
                })
                    yield return AccessTools.DeclaredMethod(t, "Update");
            }
            private static bool Prefix(MonoBehaviour __instance) => !WorldSync.IsGuest || __instance is KiralikArac && RentRefund(__instance);
            private static readonly System.Reflection.FieldInfo Refund = AccessTools.Field(typeof(KiralikArac), "_satinAlmaIade");
            /// <summary>Whoever buys a car that was being rented gets the rest of the rent back, on their own PC.</summary>
            private static bool RentRefund(MonoBehaviour car) => (bool)Refund.GetValue(car);
        }
    }
}
