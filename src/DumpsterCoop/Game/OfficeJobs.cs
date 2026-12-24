using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// The three jobs of the job office: parcel round, hardware store delivery, holiday town transport.
    /// Whoever takes a job sends it as the game saves it, and every PC builds the same truck and loads from that.
    /// Loading and delivering are sent as steps. Only the host counts parcels and pays.
    /// </summary>
    internal sealed class OfficeJobs
    {
        private enum Op : byte { State, Step, Finish }
        private const int Kargo = 0, Hardware = 1, Holiday = 2;

        private readonly WorldSync sync;
        internal OfficeJobs(WorldSync s) { sync = s; }

        private static readonly FieldInfo[] Loads = { AccessTools.Field(typeof(KargoIsi), "paketler"), AccessTools.Field(typeof(HirdavatIsi), "paletler"), AccessTools.Field(typeof(TatilNakliyesi), "yukler") };
        private static readonly MethodInfo[] Clean = { AccessTools.Method(typeof(KargoIsi), "Temizle"), AccessTools.Method(typeof(HirdavatIsi), "Temizle"), AccessTools.Method(typeof(TatilNakliyesi), "Temizle") };
        private static readonly MethodInfo Deliver = AccessTools.Method(typeof(KargoIsi), "TeslimEt");

        private static MonoBehaviour Get(int job) => job == Kargo ? KargoIsi.Instance : job == Hardware ? (MonoBehaviour)HirdavatIsi.Instance : TatilNakliyesi.Instance;
        private static int IndexOf(object job) => job is KargoIsi ? Kargo : job is HirdavatIsi ? Hardware : Holiday;
        private static string Save(int job) => job == Kargo ? KargoIsi.Kaydet() : job == Hardware ? HirdavatIsi.Kaydet() : TatilNakliyesi.Kaydet();

        private static void Load(int job, string json)
        {
            if (job == Kargo) KargoIsi.KayitUygula(json); else if (job == Hardware) HirdavatIsi.KayitUygula(json); else TatilNakliyesi.KayitUygula(json);
        }

        private static bool Active(int job) => Get(job) != null && Save(job) != "";

        private static IList List(int job) => Get(job) == null ? null : (IList)Loads[job].GetValue(Get(job));
        private static int StateOf(object load) => Traverse.Create(load).Field("durum").GetValue<int>();
        private static Component ThingOf(object load) => Traverse.Create(load).Field("nesne").GetValue<Component>();

        internal string Dump()
        {
            var l = new List<string>();
            for (int j = 0; j < 3; j++)
            {
                if (!Active(j)) { l.Add(j + " none"); continue; }
                string s = j + " active";
                foreach (object x in List(j)) s += " " + StateOf(x) + (ThingOf(x) == null ? "-" : "+");
                l.Add(s);
            }
            return string.Join("\n", l);
        }

        /// <summary>For the tests: load or unload one item, as the E key does.</summary>
        internal void Use(int job, int i)
        {
            Component t = ThingOf(List(job)[i]);
            if (job == Hardware) HirdavatIsi.Instance.PaletTamam((HirdavatPalet)t); else TatilNakliyesi.Instance.Tamam((TatilYuku)t);
        }

        internal Component Thing(int job, int i) => ThingOf(List(job)[i]);

        // ---- messages

        private void SendState(int job, string json, int only = -1, int except = -1)
        {
            Action<BinaryWriter> body = w => { w.Write((byte)Op.State); w.Write((byte)job); w.Write(json); };
            if (only >= 0) sync.Session.SendGameTo(only, (byte)Kind.Job, body); else sync.Session.SendGame((byte)Kind.Job, body, except);
        }

        private void SendStep(int job, int index, int state, int except = -1) =>
            sync.Session.SendGame((byte)Kind.Job, w => { w.Write((byte)Op.Step); w.Write((byte)job); w.Write(index); w.Write(state); }, except);

        /// <summary>For a player who just joined. Before the objects, which include the parcels.</summary>
        internal void SendTo(int id) { for (int j = 0; j < 3; j++) if (Active(j)) SendState(j, Save(j), id); }

        internal void OnMessage(int from, BinaryReader r)
        {
            var op = (Op)r.ReadByte();
            int job = r.ReadByte();
            if (job > Holiday || Get(job) == null) return;
            switch (op)
            {
                case Op.State:
                    string json = r.ReadString();
                    if (sync.IsHost)
                    {
                        if (json == "") return;
                        if (Active(Kargo) || Active(Hardware) || Active(Holiday))
                        {
                            // Someone else took a job at the same moment. This guest gets what really runs.
                            for (int j = 0; j < 3; j++) SendState(j, Save(j), from);
                            return;
                        }
                    }
                    Load(job, json);
                    Plugin.Out.LogInfo("job " + job + (json == "" ? " ended" : " started") + " by another player");
                    if (sync.IsHost) SendState(job, json, -1, from);
                    break;
                case Op.Step:
                    int index = r.ReadInt32(), state = r.ReadInt32();
                    if (sync.IsHost && job == Kargo) return; // Only the host decides about parcels.
                    IList list = List(job);
                    if (index < 0 || index >= list.Count) return;
                    object load = list[index];
                    Component thing = ThingOf(load);
                    if (thing != null && StateOf(load) < state)
                    {
                        if (job == Kargo) Deliver.Invoke(Get(job), new[] { load, index + 1 });
                        else if (StateOf(load) == state - 1) Use(job, index);
                    }
                    if (sync.IsHost) SendStep(job, index, state, from);
                    break;
                case Op.Finish:
                    if (!sync.IsHost || !Active(job)) return;
                    // As if the host stands at the counter: the payment must reach everyone's wallet.
                    WorldSync.Applying = false;
                    if (job == Kargo) KargoIsi.Instance.Bitir(); else if (job == Hardware) HirdavatIsi.Instance.Bitir(); else TatilNakliyesi.Instance.Bitir();
                    break;
            }
        }

        // ---- hooks

        private static WorldSync Tracking => WorldSync.Applying || WorldSync.Current == null || !WorldSync.Current.Live ? null : WorldSync.Current;

        [HarmonyPatch]
        private static class StartPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (Type t in new[] { typeof(KargoIsi), typeof(HirdavatIsi), typeof(TatilNakliyesi) }) yield return AccessTools.Method(t, "Basla");
            }
            private static void Postfix(object __instance, string __result)
            {
                if (__result != null || Tracking == null) return; // The text says why the job was not given.
                int job = IndexOf(__instance);
                Tracking.OfficeJobs.SendState(job, Save(job));
            }
        }

        [HarmonyPatch]
        private static class FinishPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (Type t in new[] { typeof(KargoIsi), typeof(HirdavatIsi), typeof(TatilNakliyesi) }) yield return AccessTools.Method(t, "Bitir");
            }

            private static bool Prefix(object __instance, ref int __result, out bool __state)
            {
                int job = IndexOf(__instance);
                __state = Active(job);
                if (!WorldSync.IsGuest || Tracking == null) return true;
                __result = 0;
                if (!__state) return false;
                // The counter shows this amount. The host pays it into the shared wallet.
                __result = Traverse.Create(__instance).Property("Kazanc").GetValue<int>();
                Tracking.Session.SendGame((byte)Kind.Job, w => { w.Write((byte)Op.Finish); w.Write((byte)job); });
                Clean[job].Invoke(__instance, null);
                __state = false;
                return false;
            }

            private static void Postfix(object __instance, bool __state)
            {
                if (__state && Tracking != null && Tracking.IsHost) Tracking.OfficeJobs.SendState(IndexOf(__instance), "");
            }
        }

        /// <summary>Parcels count as delivered when they lie at the address. Every PC sees that, only the host counts.</summary>
        [HarmonyPatch(typeof(KargoIsi), "TeslimEt")]
        private static class ParcelPatch
        {
            private static bool Prefix() => !WorldSync.IsGuest || WorldSync.Applying;
            private static void Postfix(int no) => Tracking?.OfficeJobs.SendStep(Kargo, no - 1, 2);
        }

        [HarmonyPatch]
        private static class LoadPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(HirdavatIsi), nameof(HirdavatIsi.PaletTamam));
                yield return AccessTools.Method(typeof(TatilNakliyesi), nameof(TatilNakliyesi.Tamam));
            }

            private static void Prefix(object __instance, object[] __args, out int __state)
            {
                __state = -1;
                IList l = List(IndexOf(__instance));
                for (int i = 0; i < l.Count; i++) if (ReferenceEquals(ThingOf(l[i]), __args[0])) __state = i * 10 + StateOf(l[i]);
            }

            private static void Postfix(object __instance, int __state)
            {
                if (__state < 0 || Tracking == null) return;
                int job = IndexOf(__instance), i = __state / 10, now = StateOf(List(job)[i]);
                if (now != __state % 10) Tracking.OfficeJobs.SendStep(job, i, now);
            }
        }
    }
}
