using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Ad = NpcPazar.Ilan;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// Things that townspeople sell through the phone. One list for everyone, made by the host each day. Any player haggles
    /// and agrees; a guest sends how the ad was and how it became, and the host ignores it if the ad has moved on.
    /// The seller stands at the same spot on every PC. Whoever pays gets the thing; the others see it leave the seller.
    /// </summary>
    internal sealed class Neighbours
    {
        private enum Op : byte { State, Change }
        private const int Done = NpcPazar.Tamam;

        private readonly WorldSync sync;
        private readonly Dictionary<string, string> known = new Dictionary<string, string>(); // Guest: as the host last had it.
        private readonly Dictionary<string, Vector3> places = new Dictionary<string, Vector3>();
        private static Vector3? placeNow; // The spot for the seller that is being made on a guest.
        private float next;
        private string sent = "";
        private bool heard;

        private static readonly FieldInfo Day = AccessTools.Field(typeof(NpcPazar), "sonGun");
        private static readonly FieldInfo Event = AccessTools.Field(typeof(NpcPazar), "Changed");
        private static readonly FieldInfo Thing = AccessTools.Field(typeof(PazarSatici), "esya");
        private static readonly MethodInfo SetFinished = AccessTools.PropertySetter(typeof(PazarSatici), nameof(PazarSatici.Bitti));
        private static readonly MethodInfo HandOver = AccessTools.Method(typeof(PazarSatici), "Teslim");

        internal Neighbours(WorldSync s) { sync = s; }

        private static WorldSync Live => WorldSync.Current != null && WorldSync.Current.Live ? WorldSync.Current : null;

        internal string Dump()
        {
            var l = new List<string> { "day " + Day.GetValue(null) };
            foreach (Ad a in NpcPazar.Ilanlar) l.Add(JsonUtility.ToJson(a));
            foreach (PazarSatici p in Sellers()) l.Add("seller " + p.Ilan.id + " at " + p.transform.position.ToString("F1") + " finished " + p.Bitti + " thing " + ((GameObject)Thing.GetValue(p) != null));
            l.Sort(1, l.Count - 1, StringComparer.Ordinal);
            return string.Join("\n", l);
        }

        internal static PazarSatici[] Sellers() => UnityEngine.Object.FindObjectsByType<PazarSatici>(FindObjectsSortMode.None);

        internal void Tick()
        {
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + 0.15f;
            if (sync.IsHost) { string now = State(); if (now != sent) { sent = now; Send(-1); } }
            else if (heard) foreach (Ad a in NpcPazar.Ilanlar) TellChange(a);
            SomeoneElseBought();
        }

        // ---- host

        private string State()
        {
            string s = Day.GetValue(null).ToString();
            foreach (Ad a in NpcPazar.Ilanlar) s += JsonUtility.ToJson(a) + (places.TryGetValue(a.id, out Vector3 p) ? p.ToString("F3") : "");
            return s;
        }

        private void Send(int only)
        {
            Action<BinaryWriter> body = w =>
            {
                w.Write((byte)Op.State); w.Write((int)Day.GetValue(null)); w.Write(NpcPazar.Ilanlar.Count);
                foreach (Ad a in NpcPazar.Ilanlar)
                {
                    w.Write(JsonUtility.ToJson(a));
                    bool stands = places.TryGetValue(a.id, out Vector3 p);
                    w.Write(stands);
                    if (stands) { w.Write(p.x); w.Write(p.y); w.Write(p.z); }
                }
            };
            if (only >= 0) sync.Session.SendGameTo(only, (byte)Kind.Neighbours, body); else sync.Session.SendGame((byte)Kind.Neighbours, body);
        }

        internal void SendTo(int id) => Send(id);

        private void OnChange(int from, string before, string after)
        {
            var wish = JsonUtility.FromJson<Ad>(after);
            Ad a = wish == null || wish.id == null ? null : NpcPazar.Bul(wish.id);
            // What has been paid counts, whatever else happened to the ad in the meantime.
            if (a != null && (JsonUtility.ToJson(a) == before || wish.durum == Done)) { JsonUtility.FromJsonOverwrite(after, a); Tell(); }
            sent = State();
            Send(-1);
        }

        // ---- messages

        internal void OnMessage(int from, BinaryReader r)
        {
            var op = (Op)r.ReadByte();
            if (sync.IsHost) { if (op == Op.Change) OnChange(from, r.ReadString(), r.ReadString()); return; }
            if (op == Op.State) OnState(r);
        }

        private void TellChange(Ad a)
        {
            string now = JsonUtility.ToJson(a);
            if (!known.TryGetValue(a.id, out string before) || before == now) return;
            known[a.id] = now;
            sync.Session.SendGame((byte)Kind.Neighbours, w => { w.Write((byte)Op.Change); w.Write(before); w.Write(now); });
        }

        private void OnState(BinaryReader r)
        {
            if (heard) foreach (Ad a in NpcPazar.Ilanlar) TellChange(a); // Our own change first.
            heard = true;
            Day.SetValue(null, r.ReadInt32());
            var list = new List<Ad>();
            for (int n = r.ReadInt32(); n > 0; n--)
            {
                string json = r.ReadString();
                var a = JsonUtility.FromJson<Ad>(json);
                Ad have = NpcPazar.Bul(a.id);
                if (have != null) { JsonUtility.FromJsonOverwrite(json, have); a = have; } // The phone and the seller hold on to it.
                list.Add(a);
                known[a.id] = JsonUtility.ToJson(a);
                if (r.ReadBoolean()) places[a.id] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            }
            NpcPazar.Ilanlar.Clear();
            NpcPazar.Ilanlar.AddRange(list);
            Tell();
        }

        private static void Tell() => (Event.GetValue(null) as Action)?.Invoke();

        /// <summary>The thing is now an object of the player who paid. The seller here says goodbye without it.</summary>
        private void SomeoneElseBought()
        {
            bool any = false;
            foreach (Ad a in NpcPazar.Ilanlar) any |= a.durum == Done;
            if (!any) return;
            foreach (PazarSatici p in Sellers())
            {
                if (p.Bitti || NpcPazar.Bul(p.Ilan.id)?.durum != Done) continue;
                SetFinished.Invoke(p, new object[] { true });
                var thing = (GameObject)Thing.GetValue(p);
                if (thing != null) UnityEngine.Object.Destroy(thing);
                Thing.SetValue(p, null);
                p.Kaldir(25f);
                ScreenToast.Show("Co-op: " + Loc.T(p.Ilan.ad) + " was picked up and paid for.");
            }
        }

        // ---- hooks

        /// <summary>The list of the day comes from the host.</summary>
        [HarmonyPatch(typeof(NpcPazar), nameof(NpcPazar.Guncelle))]
        private static class DayPatch { private static bool Prefix() => !WorldSync.IsGuest; }

        /// <summary>The game looks for a free spot, which can differ per PC. The host chooses.</summary>
        [HarmonyPatch(typeof(PazarSatici), nameof(PazarSatici.Kur))]
        private static class StandPatch
        {
            private static bool Prefix(Ad i, ref PazarSatici __result)
            {
                placeNow = null;
                if (!WorldSync.IsGuest) return true;
                if (Live != null && Live.Neighbours.places.TryGetValue(i.id, out Vector3 at)) { placeNow = at; return true; }
                __result = null; // Not known yet. The game tries again after a second.
                return false;
            }

            private static void Postfix(Ad i, PazarSatici __result)
            {
                placeNow = null;
                if (Live != null && Live.IsHost && __result != null) Live.Neighbours.places[i.id] = __result.transform.position;
            }
        }

        [HarmonyPatch(typeof(PazarSatici), "BosYer")]
        private static class SpotPatch
        {
            private static bool Prefix(ref Vector3 yer, ref bool __result)
            {
                if (placeNow == null) return true;
                yer = placeNow.Value;
                __result = true;
                return false;
            }
        }

        /// <summary>Two players can talk to the seller at the same moment. Only one pays.</summary>
        [HarmonyPatch(typeof(PazarSatici), "Teslim")]
        private static class PayPatch
        {
            private static bool Prefix(PazarSatici __instance)
            {
                WorldSync s = Live;
                if (s == null || __instance.Bitti) return true;
                if (NpcPazar.Bul(__instance.Ilan.id)?.durum != NpcPazar.Anlasildi) return false; // Sold or called off while talking.
                return s.Claims.Ask("pay:neighbour " + __instance.Ilan.id, () => { if (__instance != null) HandOver.Invoke(__instance, null); });
            }
        }

        /// <summary>Host: sellers that stood there before the first guest came.</summary>
        internal void Start() { if (sync.IsHost) foreach (PazarSatici p in Sellers()) if (p.Ilan != null) places[p.Ilan.id] = p.transform.position; }
    }
}
