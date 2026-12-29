using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using DDS.Phone;
using DDS.Progression;
using DDS.SaveSystem;
using DDS.Story;
using DDS.Streaming;
using DumpsterCoop.Net;
using HarmonyLib;
using UnityEngine;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// Shares ownership and progress using the game's own save code. The game restores a save in named steps;
    /// a changed part is sent as save data and applied by running only its step.
    /// </summary>
    internal sealed class Sections
    {
        private sealed class Section
        {
            public string Step;            // Name of the step in SaveOrchestrator.
            public bool Late;              // The step is in ApplyPhase2.
            public string[] Fields;        // SaveData fields the step reads.
            public Action<SaveData> Read;
            public Action<SaveData> Keep;  // Fills in what the step also sets but belongs to this player.
            public string Last;            // Last state sent or received.
            public string Agreed;          // Guest: last state that came from the host.
            public int Version = -1;       // The host counts changes, so that it sees when two happen at once.
            public bool Waiting;           // Guest: a change was sent and the host has not answered.
        }

        private enum Answer : byte { News, Accepted, Refused }

        private readonly WorldSync sync;
        private readonly List<Section> all = new List<Section>();
        private int next;
        private float nextAt;
        internal static string Only;       // While set, every other restore step is skipped.
        internal int Sent { get; private set; }

        internal Sections(WorldSync s)
        {
            sync = s;
            Add("ev", false, d =>
            {
                HomeOwnership h = HomeOwnership.Instance;
                if (h != null) { d.homeOwned = h.IsRented; d.homeRentPlan = (int)h.Plan; d.homeExpiryDay = h.ExpiryDay; d.homeAutoRenew = h.AutoRenewEnabled; }
                d.roomInfoShown = RoomInfoScreen.Shown;
            }, "homeOwned", "homeRentPlan", "homeExpiryDay", "homeAutoRenew", "roomInfoShown");
            Add("hikaye", false, d =>
            {
                d.reputationPoints = Reputation.Points;
                if (ProgressStoryManager.Instance != null) d.progress = ProgressStoryManager.Instance.CaptureSave();
            }, "reputationPoints", "progress");
            Add("motel", false, d => { foreach (var m in Find<MotelRoom>()) d.motelRooms.Add(m.CaptureSave()); }, "motelRooms");
            Add("arac satin alma", false, d =>
            {
                foreach (var v in Find<VehiclePurchase>()) d.vehiclePurchases.Add(new VehiclePurchaseSave { id = SaveableIdentity.IdFor(v), bought = v.IsBought });
            }, "vehiclePurchases");
            Add("isletme", false, d =>
            {
                foreach (var b in Find<RentableBusiness>()) d.businesses.Add(new BusinessSave { name = b.BusinessName, rented = b.IsRented });
            }, "businesses");
            Add("galeri", false, d => { if (VehicleGallery.Instance != null) d.galleryOwned = VehicleGallery.Instance.CaptureOwned(); }, "galleryOwned");
            Add("envanter", false, d => d.inventory = AssetInventory.CaptureSave(), "inventory");
            Add("ekipman", true, d => { d.sneakersOwned = Sneakers.CaptureOwned(); d.backpackOwned = Backpack.CaptureOwned(); d.overallsOwned = Overalls.CaptureOwned(); },
                "sneakersOwned", "backpackOwned", "overallsOwned");
            Add("kanca", true, d => d.trashHookOwned = TrashHook.CaptureOwned(), "trashHookOwned");
            Add("barkod okuyucu", true, d => d.barcodeScannerOwned = BarcodeScanner.CaptureOwned(), "barcodeScannerOwned");
            Add("levye", true, d => d.crowbarOwned = Crowbar.CaptureOwned(), "crowbarOwned");
            Add("oyuncu deposu", true, d => { d.depotOwned = OyuncuDeposu.CaptureOwned(); d.depotRentEnd = OyuncuDeposu.CaptureRentEnd(); d.depotBought = OyuncuDeposu.CaptureBought(); }, "depotOwned", "depotRentEnd", "depotBought");
            Add("satilik evler", true, d => d.housesOwned = SatilikEv.Capture(), "housesOwned");
            Add("borc", true, d => d.borrowedMoney = BorrowedMoney.Capture(), "borrowedMoney");
            Add("kredi", true, d => d.loan = LoanSystem.Capture(), "loan");
            Add("vergi", true, d => d.tax = TaxSystem.Capture(), "tax");
            Add("banknot", true, d => { foreach (var b in UnityEngine.Object.FindObjectsByType<BanknotePickup>(FindObjectsSortMode.None)) d.existingBanknotes.Add(SaveableIdentity.IdFor(b)); }, "existingBanknotes");
            // What guests buy or earn in shops, at school and on the phone.
            Add("kafa lambasi", true, d => d.headLampOwned = HeadLamp.CaptureOwned(), "headLampOwned").Keep = d => d.headLampOn = HeadLamp.CaptureOn();
            Add("maket bicagi", true, d => { d.utilityKnifeOwned = UtilityKnife.CaptureOwned(); d.utilityKnifeUses = UtilityKnife.CaptureUses(); d.utilityKnifeYedek = UtilityKnife.CaptureYedek(); },
                "utilityKnifeOwned", "utilityKnifeUses", "utilityKnifeYedek");
            Add("eldiven", true, d => { d.needs.gloveStock = WorkGloves.Stock; d.needs.gloveUsesLeft = WorkGloves.UsesLeft; }, "needs");
            Add("kiralik arac", true, d => d.rentalCars = KiralikArac.Capture(), "rentalCars");
            Add("laptop", false, d => d.installedApps = LaptopOSUI.CaptureInstalled(), "installedApps").Keep = d =>
            {
                d.notepadText = LaptopOSUI.NotepadText; d.todo = LaptopOSUI.Todo; d.laptopSettings = LaptopOSUI.Settings; d.paintPng = LaptopOSUI.PaintPng;
            };
            Add("tablet magaza", true, d => d.tabletApps = TabletMagaza.Capture(), "tabletApps");
            Add("karsilama ve gorevler", true, d => d.karsilama = Merge.Own(Karsilama.Capture(), "", Personal.Contains), "karsilama") // Quests and school courses.
                .Keep = d => d.karsilama = Merge.Own(d.karsilama, Karsilama.Capture(), Personal.Contains);
            Add("cop gunu hedefi", true, d => TrashDay.Capture(out d.trashGoalDay, out d.trashGoalCans, out d.trashGoalPaid), "trashGoalDay", "trashGoalCans", "trashGoalPaid");
            Add("ganimet defteri", true, d => d.ganimetDefteriJson = GanimetDefteri.Capture(), "ganimetDefteriJson");
        }

        private static T[] Find<T>() where T : Component => UnityEngine.Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID);
        private Section Add(string step, bool late, Action<SaveData> read, params string[] fields)
        {
            var s = new Section { Step = step, Late = late, Read = read, Fields = fields };
            all.Add(s);
            return s;
        }

        private static string Take(Section s)
        {
            var d = new SaveData();
            s.Read(d);
            // Keep only this step's fields, so an unrelated default never looks like a change.
            var part = new SaveData();
            foreach (string f in s.Fields)
            {
                FieldInfo i = typeof(SaveData).GetField(f);
                object v = i.GetValue(d);
                if (v is List<MotelRoomSave> m) m.Sort((a, b) => a.roomNumber.CompareTo(b.roomNumber));
                if (v is List<VehiclePurchaseSave> p) p.Sort((a, b) => string.CompareOrdinal(a.id, b.id));
                if (v is List<BusinessSave> b2) b2.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
                if (v is List<string> t) { t = new List<string>(t); t.Sort(string.CompareOrdinal); v = t; }
                i.SetValue(part, v);
            }
            return JsonUtility.ToJson(part);
        }

        internal void Start()
        {
            foreach (Section s in all) { s.Last = s.Agreed = Take(s); if (sync.IsHost) s.Version = 0; }
        }

        internal string Dump()
        {
            var l = new List<string>();
            foreach (Section s in all) l.Add(s.Step + " | " + Take(s));
            return string.Join("\n", l);
        }

        internal void Tick()
        {
            if (Time.unscaledTime < nextAt) return;
            nextAt = Time.unscaledTime + 0.07f; // One section at a time, about 2 seconds for all of them.
            Section s = all[next];
            next = (next + 1) % all.Count;
            if (s.Waiting) return;
            string now = Take(s);
            if (now == s.Last) return;
            Plugin.Out.LogInfo("shared section changed: " + s.Step);
            Sent++;
            s.Last = now;
            if (sync.IsHost) { s.Version++; Tell(s, -1); return; }
            s.Waiting = true;
            sync.Session.SendGame((byte)Kind.Section, w => { w.Write(s.Step); w.Write(s.Version); w.Write(now); });
        }

        private void Tell(Section s, int except) =>
            sync.Session.SendGame((byte)Kind.Section, w => Write(w, s, Answer.News), except);

        private static void Write(BinaryWriter w, Section s, Answer a) { w.Write(s.Step); w.Write(s.Version); w.Write(s.Last); w.Write((byte)a); }

        internal void SendAllTo(int id)
        {
            foreach (Section s in all)
            {
                HostCheck(s);
                sync.Session.SendGameTo(id, (byte)Kind.Section, w => Write(w, s, Answer.News));
            }
        }

        /// <summary>Host: send a change of its own first, so that the version says whether a guest knew about it.</summary>
        private void HostCheck(Section s)
        {
            string now = Take(s);
            if (now == s.Last) return;
            s.Last = now; s.Version++;
            Tell(s, -1);
        }

        internal void OnState(int from, BinaryReader r)
        {
            string step = r.ReadString();
            int version = r.ReadInt32();
            string json = r.ReadString();
            Section s = all.Find(x => x.Step == step);
            if (s == null) return;
            if (sync.IsHost)
            {
                HostCheck(s);
                bool ok = version == s.Version;
                if (ok)
                {
                    if (json != s.Last) Apply(s, json);
                    s.Last = Take(s); s.Version++;
                    Tell(s, from);
                }
                sync.Session.SendGameTo(from, (byte)Kind.Section, w => Write(w, s, ok ? Answer.Accepted : Answer.Refused));
                return;
            }
            var a = (Answer)r.ReadByte();
            s.Version = version;
            if (a != Answer.News) s.Waiting = false;
            if (a == Answer.Accepted) { s.Agreed = s.Last; return; }
            string mine = Take(s);
            // Two players who each count one more end up with the same text, but it is two changes.
            bool counter = s.Step == "karsilama ve gorevler";
            if (mine == s.Agreed || mine == json && !counter)
            {
                if (mine != json) Apply(s, json);
                s.Last = s.Agreed = Take(s);
                return;
            }
            // Both changed it at the same moment: keep both changes. The next check sends the result.
            Plugin.Out.LogInfo("combining two changes of " + step);
            Apply(s, Combine(s, s.Agreed, mine, json));
            s.Last = s.Agreed = json;
        }

        private static void Apply(Section s, string json)
        {
            var d = JsonUtility.FromJson<SaveData>(json);
            s.Keep?.Invoke(d);
            Only = s.Step;
            try { if (s.Late) SaveOrchestrator.ApplyPhase2(d); else SaveOrchestrator.ApplyPhase1(d); }
            finally { Only = null; SaveOrchestrator.Faz2Bekliyor = false; }
            Plugin.Out.LogInfo("applied shared section: " + s.Step);
        }

        private static string Combine(Section s, string old, string mine, string host)
        {
            SaveData o = JsonUtility.FromJson<SaveData>(old), m = JsonUtility.FromJson<SaveData>(mine), h = JsonUtility.FromJson<SaveData>(host);
            foreach (string f in s.Fields)
            {
                FieldInfo i = typeof(SaveData).GetField(f);
                string a = One(i, o), b = One(i, m), c = One(i, h);
                if (b == a) continue;
                if (f == "karsilama") { h.karsilama = Merge.Quests(o.karsilama, m.karsilama, h.karsilama, Counters.Contains, bits: Places.Contains); continue; }
                if (b == c) continue;
                if (c == a) i.SetValue(h, i.GetValue(m));
                else if (i.FieldType == typeof(List<string>)) i.SetValue(h, Merge.Set((List<string>)i.GetValue(o), (List<string>)i.GetValue(m), (List<string>)i.GetValue(h)));
                else Plugin.Out.LogWarning("two changes of " + f + " at once: the host's was kept");
            }
            return JsonUtility.ToJson(h);
        }

        private static string One(FieldInfo f, SaveData d)
        {
            var x = new SaveData();
            f.SetValue(x, f.GetValue(d));
            return JsonUtility.ToJson(x);
        }

        [HarmonyPatch(typeof(SaveOrchestrator), "Safe")]
        private static class StepPatch
        {
            private static bool Prefix(string what) => Only == null || Only == what;
        }

        /// <summary>ApplyPhase1 also resets two systems outside its steps. Skip that when applying one part.</summary>
        [HarmonyPatch]
        private static class ResetPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(Karsilama), nameof(Karsilama.Sifirla));
                yield return AccessTools.Method(typeof(NpcPazar), nameof(NpcPazar.Sifirla));
            }
            private static bool Prefix() => Only == null;
        }

        /// <summary>Entries about one player's body: cups of coffee today, the meal cooked at home today, feeling rested. Everyone has their own.</summary>
        internal static readonly HashSet<string> Personal = new HashSet<string> { "mKahveGun", "mKahveSayi", "evYemekGun", "dincBitis" };

        /// <summary>Entries of the quest record that count something, learned from how the game changes them. The rest are flags, days and times.</summary>
        private static readonly HashSet<string> Counters = new HashSet<string>();
        [HarmonyPatch(typeof(GorevKayit), nameof(GorevKayit.Ekle))]
        private static class CounterPatch { private static void Prefix(string k) => Counters.Add(k); }

        /// <summary>
        /// The game counts income for the quests from the bank statement. A friend's line on it was already counted on their
        /// own PC, and that count is shared. Counting it here again would finish quests twice as fast.
        /// </summary>
        [HarmonyPatch(typeof(GorevYoneticisi), "DefterKaydi")]
        private static class IncomePatch { private static bool Prefix() => !WorldSync.Applying; }

        /// <summary>Entries whose bits are places, for example of furniture.</summary>
        private static readonly HashSet<string> Places = new HashSet<string>();
        [HarmonyPatch(typeof(GorevKayit), nameof(GorevKayit.BitYaz))]
        private static class PlacePatch { private static void Prefix(string k) => Places.Add(k); }

        /// <summary>The quest card is redrawn after a load. Not needed when only a counter changed.</summary>
        [HarmonyPatch(typeof(GorevYoneticisi), "KayitYuklendi")]
        private static class QuestCardPatch { private static bool Prefix() => Only == null; }
    }
}
