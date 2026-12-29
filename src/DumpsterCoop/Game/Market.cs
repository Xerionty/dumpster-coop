using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using DDS.Phone;
using DDS.SaveSystem;
using DumpsterCoop.Net;
using HarmonyLib;
using UnityEngine;
using Listing = DDS.Phone.MarketplaceManager.Listing;
using Parcel = DDS.Phone.KargoPaketi;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// One list of ads for everyone. Any player can place an ad, answer offers, pack, ship and cancel. Only the host
    /// runs the clock: buyers, deadlines and payment. A guest sends which fields of an ad it changed, and from which
    /// state; the host refuses if the ad has moved on.
    /// </summary>
    internal sealed class Market
    {
        private enum Op : byte { Change, Full, Gone, Open, Photo, WantPhoto }
        private const int MaxPhoto = 8 * 1024 * 1024;

        private readonly WorldSync sync;
        private readonly Dictionary<string, MarketListingSave> known = new Dictionary<string, MarketListingSave>(); // As the host last had it.
        private readonly HashSet<string> asked = new HashSet<string>();
        private readonly PieceSender sending = new PieceSender();
        private readonly PieceReceiver arriving = new PieceReceiver();
        private float next, nextPhoto;
        private bool started, open;

        private static readonly FieldInfo Listings = AccessTools.Field(typeof(MarketplaceManager), "listings");
        private static readonly FieldInfo OpenField = AccessTools.Field(typeof(MarketplaceManager), "_unlocked");
        private static readonly FieldInfo[] Fields = typeof(MarketListingSave).GetFields(BindingFlags.Public | BindingFlags.Instance);
        private static readonly Regex PhotoName = new Regex("^[0-9a-f]{32}\\.png$");

        internal Market(WorldSync s) { sync = s; }

        private static MarketplaceManager Manager => MarketplaceManager.Instance;
        private static List<Listing> All => (List<Listing>)Listings.GetValue(Manager);
        private static Listing Find(string id) => All.Find(x => x != null && x.id == id);

        private static object Get(Listing l, FieldInfo f) => f.Name == "state" ? (int)l.state : typeof(Listing).GetField(f.Name).GetValue(l);

        private static void Set(Listing l, FieldInfo f, MarketListingSave from)
        {
            if (f.Name == "state") l.state = (MarketplaceManager.State)from.state;
            else typeof(Listing).GetField(f.Name).SetValue(l, f.GetValue(from));
        }

        private static MarketListingSave Take(Listing l)
        {
            var s = new MarketListingSave();
            foreach (FieldInfo f in Fields) f.SetValue(s, Get(l, f));
            return s;
        }

        private static List<string> Differences(MarketListingSave a, MarketListingSave b)
        {
            var l = new List<string>();
            foreach (FieldInfo f in Fields) if (!Equals(f.GetValue(a) ?? "", f.GetValue(b) ?? "")) l.Add(f.Name);
            return l;
        }

        internal string Dump()
        {
            var l = new List<string> { "open " + OpenField.GetValue(Manager) };
            foreach (Listing x in All) l.Add(JsonUtility.ToJson(Take(x)) + " item " + (x.esyaRef == null ? "-" : sync.Objects.KeyOf(x.esyaRef)));
            l.Sort(string.CompareOrdinal);
            return string.Join("\n", l);
        }

        // ---- local changes

        internal void Tick()
        {
            if (!started)
            {
                started = true;
                open = (bool)OpenField.GetValue(Manager);
                foreach (Listing l in All) known[l.id] = Take(l);
            }
            // The game packs an item once the player is near it. That is part of the manager's Update, which guests do not run.
            if (!sync.IsHost) PazarKucuk.BekleyeniDene();
            if (Time.unscaledTime >= next) { next = Time.unscaledTime + 0.15f; Check(); }
            if (Time.unscaledTime >= nextPhoto) { nextPhoto = Time.unscaledTime + 2f; AskForPhoto(); }
            sending.Tick(sync.Session.Backlog, (to, p) =>
            {
                Action<BinaryWriter> body = w => { w.Write((byte)Op.Photo); w.Write(p.Name); w.Write(p.Total); w.Write(p.At); w.Write(p.Data.Length); w.Write(p.Data); };
                if (sync.IsHost) sync.Session.SendGameTo(to, (byte)Kind.Market, body); else sync.Session.SendGame((byte)Kind.Market, body);
            });
        }

        internal int PhotosWaiting => sending.Waiting;

        internal void PlayerLeft(int id)
        {
            sending.Forget(id); arriving.Forget(id);
        }

        private void Check()
        {
            foreach (Listing l in new List<Listing>(All)) CheckOne(l);
            if (sync.IsHost)
                foreach (string id in new List<string>(known.Keys))
                    if (Find(id) == null) { known.Remove(id); sync.Session.SendGame((byte)Kind.Market, w => { w.Write((byte)Op.Gone); w.Write(id); }); }
            bool now = (bool)OpenField.GetValue(Manager);
            if (now != open) { open = now; SendOpen(-1); }
        }

        private void CheckOne(Listing l)
        {
            MarketListingSave now = Take(l);
            bool isNew = !known.TryGetValue(l.id, out MarketListingSave before);
            if (!isNew && Differences(before, now).Count == 0) return;
            known[l.id] = now;
            if (sync.IsHost) { SendFull(l, -1); if (isNew) SendPhoto(l.photoFile, -1); return; }
            List<string> changed = isNew ? new List<string>() : Differences(before, now);
            string key = sync.Objects.KeyOf(l.esyaRef), json = JsonUtility.ToJson(now);
            sync.Session.SendGame((byte)Kind.Market, w =>
            {
                w.Write((byte)Op.Change); w.Write(json); w.Write(key); w.Write(isNew ? -1 : before.state); w.Write(changed.Count);
                foreach (string f in changed) w.Write(f);
            });
            if (isNew) SendPhoto(l.photoFile, -1);
        }

        private void SendFull(Listing l, int only)
        {
            string json = JsonUtility.ToJson(Take(l)), key = sync.Objects.KeyOf(l.esyaRef);
            int place = All.IndexOf(l);
            Action<BinaryWriter> body = w => { w.Write((byte)Op.Full); w.Write(json); w.Write(key); w.Write(place); };
            if (only >= 0) sync.Session.SendGameTo(only, (byte)Kind.Market, body); else sync.Session.SendGame((byte)Kind.Market, body);
        }

        private void SendOpen(int only)
        {
            Action<BinaryWriter> body = w => { w.Write((byte)Op.Open); w.Write(open); };
            if (only >= 0) sync.Session.SendGameTo(only, (byte)Kind.Market, body); else sync.Session.SendGame((byte)Kind.Market, body);
        }

        /// <summary>After the objects, because an ad points at one.</summary>
        internal void SendTo(int id)
        {
            SendOpen(id);
            for (int i = 0; i < All.Count; i++) SendFull(All[i], id);
        }

        // ---- changes from other players

        internal void OnMessage(int from, BinaryReader r)
        {
            switch ((Op)r.ReadByte())
            {
                case Op.Change: if (sync.IsHost) OnChange(from, r); break;
                case Op.Full: if (!sync.IsHost) OnFull(r); break;
                case Op.Gone:
                {
                    string id = r.ReadString();
                    if (sync.IsHost) return;
                    known.Remove(id);
                    Listing l = Find(id);
                    if (l != null) { All.Remove(l); Manager.Degisti(); }
                    break;
                }
                case Op.Open:
                    bool now = r.ReadBoolean();
                    if (sync.IsHost && !now) return; // Only ever opens.
                    OpenField.SetValue(Manager, now);
                    bool relay = sync.IsHost && !open;
                    open = now;
                    if (relay) SendOpen(-1);
                    Manager.Degisti();
                    break;
                case Op.WantPhoto: SendPhoto(r.ReadString(), sync.IsHost ? from : -1); break;
                case Op.Photo: OnPhoto(from, r); break;
            }
        }

        private void OnChange(int from, BinaryReader r)
        {
            var s = JsonUtility.FromJson<MarketListingSave>(r.ReadString());
            string key = r.ReadString();
            int state = r.ReadInt32(), n = r.ReadInt32();
            var changed = new HashSet<string>();
            for (int i = 0; i < n && i < 64; i++) changed.Add(r.ReadString());
            if (string.IsNullOrEmpty(s.id) || s.id.Length > 64) return;
            Listing l = Find(s.id);
            if (l != null) CheckOne(l); // A change of our own first.
            if (state < 0)
            {
                if (l != null) return;
                l = new Listing();
                foreach (FieldInfo f in Fields) Set(l, f, s);
                l.esyaRef = sync.Objects.Find(key) as HeavyItem;
                if (l.esyaRef != null) l.esyaRef.IlanId = l.id;
                All.Insert(0, l);
            }
            else if (l == null) { sync.Session.SendGameTo(from, (byte)Kind.Market, w => { w.Write((byte)Op.Gone); w.Write(s.id); }); return; }
            else if ((int)l.state == state)
                foreach (FieldInfo f in Fields) if (changed.Contains(f.Name)) Set(l, f, s);
            // Quests count a sale on the PC of whoever accepted the offer; the shared record brings it to the host.
            // Otherwise it was already sold, shipped or cancelled. Everyone gets the ad as it is here.
            known[l.id] = Take(l);
            SendFull(l, -1);
            Manager.Degisti();
        }

        private void OnFull(BinaryReader r)
        {
            var s = JsonUtility.FromJson<MarketListingSave>(r.ReadString());
            string key = r.ReadString();
            int place = r.ReadInt32();
            Listing l = Find(s.id);
            if (l != null) CheckOne(l); // Send our own change before it is overwritten.
            int before = l == null ? -1 : (int)l.state;
            bool offer = l != null && l.offerActive;
            if (l == null) { l = new Listing(); All.Insert(Mathf.Clamp(place, 0, All.Count), l); }
            foreach (FieldInfo f in Fields) Set(l, f, s);
            if (l.esyaRef == null && key != "") l.esyaRef = sync.Objects.Find(key) as HeavyItem;
            if (l.esyaRef != null) l.esyaRef.IlanId = l.id;
            known[l.id] = Take(l);
            Manager.Degisti();
            if (before < 0) return;
            // What the host's own screen says at these moments.
            string name = Loc.T(l.title);
            if (before == (int)MarketplaceManager.State.Aktif && l.state == MarketplaceManager.State.Satildi) WorldSync.Toast("Co-op: " + name + " sold for $" + l.soldPrice + ". Ship it within two days.");
            else if (before == (int)MarketplaceManager.State.Kargoda && l.state == MarketplaceManager.State.Tamamlandi) WorldSync.Toast("Co-op: " + name + " was delivered and paid.");
            else if (!offer && l.offerActive) WorldSync.Toast("Co-op: an offer of $" + l.offerAmount + " for " + name + ".");
        }

        // ---- photos

        private static string PathOf(string file) => Path.Combine(PhotoLibrary.Dir, file);

        private void AskForPhoto()
        {
            foreach (Listing l in All)
            {
                if (string.IsNullOrEmpty(l.photoFile) || !PhotoName.IsMatch(l.photoFile) || asked.Contains(l.photoFile) || File.Exists(PathOf(l.photoFile))) continue;
                string file = l.photoFile;
                asked.Add(file); // Once: if nobody has it, the ad simply shows no picture.
                sync.Session.SendGame((byte)Kind.Market, w => { w.Write((byte)Op.WantPhoto); w.Write(file); });
                return;
            }
        }

        private void SendPhoto(string file, int only, int except = -1)
        {
            // The name comes from another PC: only a plain photo name of an ad, never a path.
            if (string.IsNullOrEmpty(file) || !PhotoName.IsMatch(file) || All.Find(x => x.photoFile == file) == null || !File.Exists(PathOf(file))) return;
            byte[] data = File.ReadAllBytes(PathOf(file));
            if (data.Length == 0 || data.Length > MaxPhoto) return;
            if (!sync.IsHost) sending.Add(0, file, data);
            else if (only >= 0) sending.Add(only, file, data);
            else foreach (int id in sync.Session.ReadyGuests()) if (id != except) sending.Add(id, file, data);
        }

        private void OnPhoto(int from, BinaryReader r)
        {
            string file = r.ReadString();
            int total = r.ReadInt32(), at = r.ReadInt32(), n = r.ReadInt32();
            if (!PhotoName.IsMatch(file) || n <= 0 || n > PieceSender.Size) return;
            byte[] data = arriving.Add(from, new Piece { Name = file, Total = total, At = at, Data = r.ReadBytes(n) }, MaxPhoto);
            if (data == null) return;
            // Only a real PNG that belongs to an ad, and never over an existing file.
            if (data.Length <= 8 || data[0] != 0x89 || data[1] != 'P' || data[2] != 'N' || data[3] != 'G') return;
            if (All.Find(x => x.photoFile == file) == null || File.Exists(PathOf(file))) return;
            Directory.CreateDirectory(PhotoLibrary.Dir);
            File.WriteAllBytes(PathOf(file), data);
            if (sync.IsHost) SendPhoto(file, -1, from);
            Manager.Degisti();
        }

        // ---- hooks

        private static WorldSync Live => WorldSync.Current != null && WorldSync.Current.Live ? WorldSync.Current : null;

        /// <summary>The host closes ads for things that are gone. What another player holds is not in this world, but not gone.</summary>
        [HarmonyPatch(typeof(PazarKucuk), nameof(PazarKucuk.Dogrula))]
        private static class GonePatch
        {
            private static void Prefix(ref List<Listing> ilanlar)
            {
                WorldSync s = Live;
                if (s != null) ilanlar = ilanlar.FindAll(x => x == null || !s.Objects.WithSomeone(x.id));
            }
        }

        [HarmonyPatch(typeof(MarketplaceManager), nameof(MarketplaceManager.EsyaKayip))]
        private static class LostPatch
        {
            private static void Postfix(Listing l, ref bool __result)
            {
                WorldSync s = Live;
                if (__result && s != null && l != null && l.kucuk && s.Objects.WithSomeone(l.id)) __result = false;
            }
        }

        [HarmonyPatch(typeof(MarketplaceManager), nameof(MarketplaceManager.OyuncununEsyasi))]
        private static class CountPatch
        {
            private static void Postfix(string itemName, ref int __result) { if (Live != null) __result += Live.Objects.HeavyWithSomeone(itemName); }
        }

        /// <summary>Of a cancelled ad the parcel opens by itself. Every PC has a copy of the parcel; only its owner opens it.</summary>
        [HarmonyPatch(typeof(Parcel), "Ac")]
        private static class UnpackPatch
        {
            private static bool Prefix(HeavyItem hi) => Live == null || Live.Objects.IsMine(hi);
        }

        /// <summary>The parcel locker still runs on the host only, so a guest cannot take an ad out of it.</summary>
        [HarmonyPatch(typeof(MarketplaceManager), nameof(MarketplaceManager.Cancel))]
        private static class CancelPatch
        {
            private static bool Prefix(Listing l)
            {
                if (!WorldSync.IsGuest || WorldSync.Applying || l == null || l.otomatGoz <= 0) return true;
                WorldSync.Toast(HostOnly.Text);
                return false;
            }
        }
    }
}
