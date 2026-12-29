using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// The screen that sorts boxes and bags (Q). It works on everything within reach at once, while the host's game tidies
    /// up around it: it takes in empty boxes, closes full ones and puts bags together. So the host knows who is sorting
    /// what. Nobody else touches that, and the tidying leaves it alone until the screen closes.
    /// </summary>
    internal sealed class Sorting
    {
        private const float Settle = 0.5f; // What changed goes out first, then the things are free again.
        private readonly WorldSync sync;
        private readonly Dictionary<int, HashSet<string>> busy = new Dictionary<int, HashSet<string>>(); // Host: who sorts what. Me: what I may touch.
        private string asked = "";
        private float closedAt = -1f, nextLook, nextFull;

        internal Sorting(WorldSync s) { sync = s; }

        private static WorldSync Live => WorldSync.Current != null && WorldSync.Current.Live ? WorldSync.Current : null;
        private static KapDuzenleEkrani Screen => UnityEngine.Object.FindFirstObjectByType<KapDuzenleEkrani>();
        private static readonly System.Reflection.FieldInfo List = AccessTools.Field(typeof(KapDuzenleEkrani), "kaplar"), Inner = AccessTools.Field(AccessTools.Inner(typeof(KapDuzenleEkrani), "Kap"), "k");

        /// <summary>The bag or box in the world, null for what is in the hands.</summary>
        private static Component Thing(object kap)
        {
            var k = (YakinKaplar.Kap)Inner.GetValue(kap);
            if (k.elde) return null;
            return k.acik != null ? k.acik : k.kapali != null ? (Component)k.kapali.GetComponent<HeavyItem>() : k.poset;
        }

        /// <summary>Host: somebody else than this player is sorting it.</summary>
        internal bool Taken(string key, int who)
        {
            foreach (var kv in busy) if (kv.Key != who && kv.Value.Contains(key)) return true;
            return false;
        }

        internal string Dump() { var l = new List<string>(); foreach (var kv in busy) l.Add(kv.Key + ": " + string.Join(" ", kv.Value)); return string.Join("\n", l); }

        internal void Tick()
        {
            if (KapDuzenleEkrani.IsOpen) { closedAt = -1f; if (Time.unscaledTime >= nextLook) Look(); }
            else if (asked != "")
            {
                if (closedAt < 0f) closedAt = Time.unscaledTime;
                if (Time.unscaledTime - closedAt > Settle) { asked = ""; closedAt = -1f; Ask(new string[0]); }
            }
            // The game closes a full box in the hands. On a guest's PC the tidying is off, so that is done here.
            if (WorldSync.IsGuest && Time.unscaledTime >= nextFull)
            {
                nextFull = Time.unscaledTime + 1f;
                if (ToteHold.IsHolding && ToteSystem.Current != null && ToteSystem.Current.Dolu && !DDS.FirstPerson.FirstPersonController.Locked && !PileDigScreen.IsOpen && !RummageScreen.IsOpen
                    && DDS.Vehicles.VehicleEnterExit.Active == null) GarbageItem.KapaliKutuBirak(ToteSystem.Park());
            }
        }

        /// <summary>Tells the host about everything the screen shows now.</summary>
        private void Look()
        {
            nextLook = Time.unscaledTime + 0.15f;
            KapDuzenleEkrani screen = Screen;
            if (screen == null) return;
            var keys = new List<string>();
            foreach (object kap in (IList)List.GetValue(screen))
            {
                Component c = Thing(kap);
                string key = c == null ? "" : sync.Objects.KeyOf(c);
                if (key != "") keys.Add(key);
            }
            keys.Sort(string.CompareOrdinal);
            string now = string.Join("\n", keys);
            if (now == asked) return;
            asked = now;
            Ask(keys.ToArray());
        }

        private void Ask(string[] keys)
        {
            if (sync.IsHost) Decide(0, keys);
            else
            {
                if (keys.Length == 0) busy.Remove(sync.Me);
                sync.Session.SendGame((byte)Kind.Sort, w => Write(w, keys));
            }
        }

        private static void Write(BinaryWriter w, ICollection<string> keys) { w.Write((byte)Math.Min(keys.Count, 40)); int n = 0; foreach (string k in keys) if (n++ < 40) w.Write(k); }

        private HashSet<string> Decide(int who, string[] keys)
        {
            busy.TryGetValue(who, out HashSet<string> before);
            var ok = new HashSet<string>();
            foreach (string k in keys) if (before != null && before.Contains(k) || sync.Objects.CanTake(k, who) && !sync.Claims.Busy("obj:" + k, who)) ok.Add(k);
            if (ok.Count == 0) busy.Remove(who); else busy[who] = ok;
            // The game does not put things together again that a player just took apart. Only the host's game does that, so it must know.
            if (before != null && who != 0) foreach (string k in before) if (!ok.Contains(k)) { Component c = sync.Objects.Find(k); if (c != null) OtoBirlestir.AyriTut(c.gameObject); }
            return ok;
        }

        internal void OnMessage(int from, BinaryReader r)
        {
            var keys = new string[r.ReadByte()];
            for (int i = 0; i < keys.Length; i++) keys[i] = r.ReadString();
            if (!sync.IsHost) { if (KapDuzenleEkrani.IsOpen) busy[sync.Me] = new HashSet<string>(keys); return; }
            HashSet<string> ok = Decide(from, keys);
            if (keys.Length > 0) sync.Session.SendGameTo(from, (byte)Kind.Sort, w => Write(w, ok));
        }

        internal void PlayerLeft(int id) => busy.Remove(id);

        private bool May(object kap)
        {
            Component c = Thing(kap);
            if (c == null) return true; // In the hands, or gone; the game looks at that itself.
            string key = sync.Objects.KeyOf(c);
            return key != "" && busy.TryGetValue(sync.Me, out var mine) && mine.Contains(key);
        }

        [HarmonyPatch(typeof(KapDuzenleEkrani), "Ac")]
        private static class OpenPatch { private static void Postfix() { WorldSync s = Live; if (s != null && KapDuzenleEkrani.IsOpen) s.Sorting.Look(); } }

        /// <summary>The two buttons that open an empty box or bag.</summary>
        [HarmonyPatch]
        private static class NewBoxPatch
        {
            private static IEnumerable<System.Reflection.MethodBase> TargetMethods() { foreach (string n in new[] { "BosKutuAc", "BosPosetAc" }) yield return AccessTools.Method(typeof(KapDuzenleEkrani), n); }
            private static void Postfix() { WorldSync s = Live; if (s == null) return; s.Objects.LookForTotes(); s.Sorting.Look(); }
        }

        [HarmonyPatch(typeof(KapDuzenleEkrani), "TasiVeri")]
        private static class MovePatch
        {
            private static bool Prefix(object kaynak, object hedef, ref string __result)
            {
                WorldSync s = Live;
                if (s == null || kaynak == null || hedef == null || s.Sorting.May(kaynak) && s.Sorting.May(hedef)) return true;
                __result = "Another player is using this.";
                return false;
            }
        }

        /// <summary>The new button that puts a thing back into its own box takes from two places.</summary>
        [HarmonyPatch(typeof(KapDuzenleEkrani), "KutusunaKoy")]
        private static class PairPatch
        {
            private static bool Prefix(KapDuzenleEkrani __instance, object s)
            {
                WorldSync live = Live;
                if (live == null || s == null) return true;
                var t = Traverse.Create(s);
                foreach (string f in new[] { "uk", "bk" })
                {
                    object kap = t.Field(f).GetValue();
                    if (kap == null || live.Sorting.May(kap)) continue;
                    AccessTools.Method(typeof(KapDuzenleEkrani), "Uyar").Invoke(__instance, new object[] { "Another player is using this." });
                    return false;
                }
                return true;
            }
        }

        /// <summary>
        /// While the host's game tidies up, what a friend is using looks to it like something it may not touch: a box without
        /// contents to look at, a locked bag. That is how the game itself marks those.
        /// </summary>
        [HarmonyPatch(typeof(ToteToparla), "Update")]
        private static class TidyPatch
        {
            private static readonly List<Action> back = new List<Action>();
            private static void Prefix(float ___sonraki)
            {
                WorldSync s = Live;
                if (s == null || !s.IsHost || Time.unscaledTime < ___sonraki) return;
                foreach (Component c in s.Objects.InUseByOthers())
                {
                    if (c is WorldTote w) { ToteData d = w.data; w.data = null; back.Add(() => w.data = d); }
                    else if (c is GarbageBag b && !b.MergeLocked) { b.MergeLocked = true; back.Add(() => b.MergeLocked = false); }
                    else if (c is HeavyItem h && h.TryGetComponent(out ToteBox x)) { ToteData d = x.data; x.data = null; back.Add(() => x.data = d); }
                }
            }
            private static void Finalizer() { foreach (Action a in back) a(); back.Clear(); }
        }
    }
}
