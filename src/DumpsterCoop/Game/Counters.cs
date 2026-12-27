using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Item = ElektronikAlimNoktasi.Kalem;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// Screens at counters and workbenches list the things around them when they open. Two players at one of them could
    /// sell, repair or take apart the same thing twice, so it is one player at a time. And just before a sale the
    /// list is made again, because a friend may have taken something from the pile.
    /// </summary>
    internal sealed class Counters
    {
        private readonly WorldSync sync;
        private readonly Dictionary<string, float> mine = new Dictionary<string, float>();
        private float next;

        internal Counters(WorldSync s) { sync = s; }

        private static WorldSync Live => WorldSync.Current != null && WorldSync.Current.Live ? WorldSync.Current : null;

        private static readonly Dictionary<Type, string> Screens = new Dictionary<Type, string>
        {
            { typeof(TamirEkrani), "repair" }, { typeof(KoleksiyoncuEkrani), "collector" }, { typeof(TezgahEkrani), "bench" }, { typeof(PcEkrani), "pc" }, { typeof(PcOS), "pc" },
            { typeof(MasaEkrani), "table" }, { typeof(ElektronikAlimEkrani), "buyer" }, { typeof(MobilyaEkrani), "furniture" }
        };
        private static readonly Dictionary<Type, MethodInfo> Open = new Dictionary<Type, MethodInfo>();
        private static bool IsOpen(Type t)
        {
            if (!Open.TryGetValue(t, out MethodInfo m)) Open[t] = m = AccessTools.PropertyGetter(t, "IsOpen");
            return (bool)m.Invoke(null, null);
        }

        private static bool AnyOpen(string name)
        {
            foreach (var kv in Screens) if (name.StartsWith(kv.Value, StringComparison.Ordinal) && IsOpen(kv.Key)) return true;
            return false;
        }

        internal string Dump() => string.Join(",", mine.Keys);

        internal void Tick()
        {
            if (mine.Count == 0 || Time.unscaledTime < next) return;
            next = Time.unscaledTime + 0.2f;
            foreach (string k in new List<string>(mine.Keys))
                if (Time.unscaledTime - mine[k] > 0.7f && !AnyOpen(k)) { mine.Remove(k); sync.Claims.Release("screen:" + k); }
        }

        [HarmonyPatch]
        private static class OpenPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(TamirEkrani), nameof(TamirEkrani.Ac));
                yield return AccessTools.Method(typeof(KoleksiyoncuEkrani), nameof(KoleksiyoncuEkrani.Ac));
                yield return AccessTools.Method(typeof(TezgahEkrani), nameof(TezgahEkrani.Ac));
                yield return AccessTools.Method(typeof(PcEkrani), nameof(PcEkrani.Ac));
                yield return AccessTools.Method(typeof(PcOS), nameof(PcOS.Ac));
                yield return AccessTools.Method(typeof(MasaEkrani), "Baslat");
                yield return AccessTools.Method(typeof(ElektronikAlimEkrani), nameof(ElektronikAlimEkrani.AcDukkan));
                yield return AccessTools.Method(typeof(ElektronikAlimEkrani), nameof(ElektronikAlimEkrani.Ac));
                yield return AccessTools.Method(typeof(MobilyaEkrani), nameof(MobilyaEkrani.AcAlim));
            }

            private static bool Prefix(MethodBase __originalMethod, object[] __args)
            {
                WorldSync s = Live;
                if (s == null || IsOpen(__originalMethod.DeclaringType)) return true;
                string name = Screens[__originalMethod.DeclaringType];
                if (__originalMethod.DeclaringType == typeof(ElektronikAlimEkrani))
                {
                    // There are several shops. Two players may sell in different ones.
                    Component shop = null;
                    foreach (object a in __args) if (a is Component c) shop = c; else if (a is Delegate d && d.Target is Component t) shop = t;
                    if (shop == null) return true; // The shop's own call to the general screen.
                    Vector3 p = shop.transform.position;
                    name += " " + Mathf.RoundToInt(p.x) + " " + Mathf.RoundToInt(p.z);
                }
                if (s.Counters.mine.ContainsKey(name)) return true;
                if (!s.Claims.Ask("screen:" + name, () => __originalMethod.Invoke(null, __args))) return false;
                s.Counters.mine[name] = Time.unscaledTime;
                return true;
            }

            /// <summary>The shop notes the place of the car right after it opens the screen. On a guest's PC the screen opens later, when the host agrees.</summary>
            private static void Postfix(MethodBase __originalMethod)
            {
                var car = DDS.Vehicles.VehicleEnterExit.Active;
                if (Live != null && car != null && __originalMethod.DeclaringType == typeof(ElektronikAlimEkrani) && ElektronikAlimEkrani.IsOpen)
                    ElektronikAlimEkrani.AracMerkezi = car.BodyTransform != null ? car.BodyTransform.position : car.transform.position;
            }
        }

        /// <summary>What is on the list but no longer there, is not bought.</summary>
        [HarmonyPatch(typeof(ElektronikAlimEkrani), "SeciliSat")]
        private static class SellPatch
        {
            private static void Prefix(List<Item> ___kalemler, bool ___elektronik)
            {
                if (Live == null || ___kalemler == null) return;
                Vector3? car = ElektronikAlimEkrani.AracMerkezi; // Selling from the car: what lies around the car counts.
                List<Item> now = ___elektronik ? car.HasValue ? ElektronikAlimNoktasi.Topla(car.Value, ElektronikAlimNoktasi.AracYaricap) : ElektronikAlimNoktasi.Topla()
                    : car.HasValue ? PawnAlimNoktasi.Topla(car.Value, PawnAlimNoktasi.AracYaricap) : PawnAlimNoktasi.Topla();
                int gone = 0;
                foreach (Item x in ___kalemler)
                {
                    if (x.satildi) continue;
                    int i = now.FindIndex(y => y.ad == x.ad && y.deger == x.deger && y.temizlik == x.temizlik && y.saglamlik == x.saglamlik);
                    if (i >= 0) { x.sil = now[i].sil; now.RemoveAt(i); continue; } // Take out exactly what is there now.
                    if (x.secili) gone++;
                    x.secili = false; x.satildi = true; x.teklif = 0;
                }
                if (gone > 0) WorldSync.Toast("Co-op: " + gone + (gone == 1 ? " thing was" : " things were") + " taken away by another player.");
            }
        }

        private static bool Here(HeavyItem h) => Live == null || h != null && h.gameObject.activeInHierarchy;

        [HarmonyPatch(typeof(MobilyaAlimNoktasi), nameof(MobilyaAlimNoktasi.Sat))]
        private static class FurniturePatch
        {
            private static bool Prefix(MobilyaAlimNoktasi.Kalem k, ref bool __result) { if (k == null || Here(k.esya)) return true; __result = false; return false; }
        }

        [HarmonyPatch(typeof(TamirAtolyesi), nameof(TamirAtolyesi.TamireVer))]
        private static class RepairPatch
        {
            private static bool Prefix(HeavyItem h, ref string __result) { if (Here(h)) return true; __result = "Co-op: another player has this now."; return false; }
        }

        /// <summary>The workbench lists what lies around when it opens. A friend may have taken some of it since then.</summary>
        [HarmonyPatch]
        private static class BenchPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (string n in new[] { "Tak", "Birlestir", "SetBirlestir", "SetKoliSok" }) yield return AccessTools.Method(typeof(TezgahEkrani), n);
            }
            private static void Prefix(TezgahEkrani __instance)
            {
                if (Live == null) return;
                var t = Traverse.Create(__instance);
                int before = t.Property("SetSayi").GetValue<int>();
                t.Method("Oku").GetValue();
                if (t.Property("SetSayi").GetValue<int>() >= before) return;
                t.Method("Ciz").GetValue();
                WorldSync.Toast("Co-op: another player took a part away.");
            }
        }

        /// <summary>
        /// Every PC would finish the work at the locksmith and appraisal tables, and count it for the quest. Only the host
        /// does; the others get the result with the object.
        /// </summary>
        [HarmonyPatch]
        private static class TablePatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(CilingirMasasi), "Update");
                yield return AccessTools.Method(typeof(EkspertizMasasi), "Update");
            }
            private static void Prefix(ref float ____tara) { if (Live != null && WorldSync.IsGuest) ____tara = Time.time + 1f; }
        }

        private static readonly MethodInfo LockIt = AccessTools.Method(typeof(EkspertizMasasi), "Kilit");

        /// <summary>Nobody can touch a thing while it is being appraised, also not when a friend had that done.</summary>
        internal static void LockWhileAppraised(HeavyItem h)
        {
            if (h == null || h.Collection == null) return;
            bool busy = h.EkspertizBitis > 0f || h.EkspertizBitis < -1f;
            if (h.Collection.AppraisalLocked != busy) LockIt.Invoke(null, new object[] { h, busy });
        }

        // ---- what stands in the storage unit and the houses

        /// <summary>
        /// The game builds all furniture again when the quest record is loaded. In a session that record changes with
        /// everything a friend does, and the bench would be pulled away from whoever is working at it.
        /// </summary>
        [HarmonyPatch(typeof(DepoYerlesim), "Yenile")]
        private static class FurnishPatch
        {
            private static readonly MethodInfo Put = AccessTools.Method(typeof(DepoYerlesim), "Koy"), Taken = AccessTools.Method(typeof(DepoYerlesim), "Dolu");
            private static bool Prefix(DepoYerlesim __instance, GameObject[] ____kurulu)
            {
                if (Sections.Only == null || ____kurulu == null || ____kurulu.Length != __instance.yuvalar.Count) return true;
                for (int i = 0; i < ____kurulu.Length; i++)
                {
                    bool want = (bool)Taken.Invoke(__instance, new object[] { i });
                    if (want && ____kurulu[i] == null) Put.Invoke(__instance, new object[] { i });
                    else if (!want && ____kurulu[i] != null) { UnityEngine.Object.Destroy(____kurulu[i]); ____kurulu[i] = null; }
                }
                return false;
            }
        }

        /// <summary>The same for the parts of the computer.</summary>
        [HarmonyPatch(typeof(PcMontaj), "Yenile")]
        private static class ComputerPatch
        {
            private static string shown;
            private static PcMontaj on;
            private static bool Prefix(PcMontaj __instance)
            {
                string now = "";
                for (int i = 0; i < PcDurum.TurSayisi; i++) now += GorevKayit.Al("pc_" + i) + "," + GorevKayit.Al("pcs_" + i) + " ";
                if (Sections.Only != null && on == __instance && shown == now) return false;
                on = __instance; shown = now;
                return true;
            }
        }
    }
}
