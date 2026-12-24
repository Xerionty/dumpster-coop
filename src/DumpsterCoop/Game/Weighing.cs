using System;
using System.Collections.Generic;
using System.IO;
using DDS.SaveSystem;
using DumpsterCoop.Net;
using HarmonyLib;
using UnityEngine;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// The scrap yard scale: one receipt for everyone. Loads are sent as additions, so two players can unload at
    /// the same time, and only one player can collect the payment.
    /// </summary>
    internal sealed class Weighing
    {
        private const byte Whole = 0, Added = 1, Step = 2;
        private readonly WorldSync sync;
        private WeighStation station;
        private WeighBridgeZone bridge;

        internal Weighing(WorldSync s) { sync = s; }

        private WeighStation Station
        {
            get
            {
                if (station == null) station = UnityEngine.Object.FindFirstObjectByType<WeighStation>(FindObjectsInactive.Include);
                return station;
            }
        }

        private static WorldSync Tracking => WorldSync.Applying || WorldSync.Current == null || !WorldSync.Current.Live ? null : WorldSync.Current;

        private void Send(byte what, WeighStationSave s, int except = -1) => sync.Session.SendGame((byte)Kind.Weigh, Body(what, s), except);
        private static Action<BinaryWriter> Body(byte what, WeighStationSave s)
        {
            string json = JsonUtility.ToJson(s);
            return w => { w.Write(what); w.Write(json); };
        }

        internal void SendTo(int id)
        {
            if (Station != null) sync.Session.SendGameTo(id, (byte)Kind.Weigh, Body(Whole, Station.CaptureSave()));
        }

        internal void OnState(int from, BinaryReader r)
        {
            byte what = r.ReadByte();
            var s = JsonUtility.FromJson<WeighStationSave>(r.ReadString());
            if (Station == null || s == null || float.IsNaN(s.gross + s.tare + s.bagKg)) return;
            if (what == Whole) { if (sync.IsHost) return; Station.ApplySave(s); }
            else if (what == Added) Station.ApplySave(Plus(Station.CaptureSave(), s, 1));
            else
            {
                // Weighing in and collecting start an empty receipt. Weighing out keeps every load, also one still on its way.
                WeighStationSave now = Station.CaptureSave();
                if (s.phase != (int)WeighStation.Phase.ReadyToPay) now = new WeighStationSave();
                now.phase = s.phase; now.gross = s.gross; now.tare = s.tare;
                Station.ApplySave(now);
            }
            if (sync.IsHost) Send(what, s, from);
        }

        /// <summary>a + sign * b, for the loads only.</summary>
        private static WeighStationSave Plus(WeighStationSave a, WeighStationSave b, int sign)
        {
            var kg = new SortedDictionary<int, float>();
            void Put(WeighStationSave x, int f)
            {
                for (int i = 0; i < x.matIds.Count && i < x.matKg.Count; i++) { kg.TryGetValue(x.matIds[i], out float v); kg[x.matIds[i]] = v + f * x.matKg[i]; }
            }
            Put(a, 1); Put(b, sign);
            var r = new WeighStationSave
            {
                phase = a.phase, gross = a.gross, tare = a.tare,
                bagKg = a.bagKg + sign * b.bagKg, bagValue = a.bagValue + sign * b.bagValue, bagCount = a.bagCount + sign * b.bagCount
            };
            foreach (var p in kg) if (p.Value > 0.0001f) { r.matIds.Add(p.Key); r.matKg.Add(p.Value); }
            return r;
        }

        /// <summary>The truck on the scale stands there on every PC. Only the PC that moves the truck may weigh it.</summary>
        private bool MayWeigh()
        {
            if (bridge == null) bridge = UnityEngine.Object.FindFirstObjectByType<WeighBridgeZone>(FindObjectsInactive.Include);
            return bridge == null || !sync.Vehicles.ShownHere(bridge.CurrentTruck);
        }

        [HarmonyPatch(typeof(WeighStation), nameof(WeighStation.AddDropped))]
        private static class AddPatch
        {
            private static void Prefix(WeighStation __instance, out WeighStationSave __state) => __state = Tracking == null ? null : __instance.CaptureSave();
            private static void Postfix(WeighStation __instance, WeighStationSave __state)
            {
                WorldSync s = Tracking;
                if (s == null || __state == null) return;
                WeighStationSave added = Plus(__instance.CaptureSave(), __state, -1);
                if (added.matIds.Count > 0 || added.bagCount != 0) s.Weighing.Send(Added, added);
            }
        }

        [HarmonyPatch(typeof(WeighStation), nameof(WeighStation.WeighIn))]
        private static class InPatch
        {
            private static bool Prefix(WeighStation __instance, out int __state)
            {
                __state = (int)__instance.State;
                return Tracking == null || Tracking.Weighing.MayWeigh();
            }
            private static void Postfix(WeighStation __instance, int __state) => Changed(__instance, __state);
        }

        [HarmonyPatch(typeof(WeighStation), nameof(WeighStation.WeighOut))]
        private static class OutPatch
        {
            private static bool Prefix(WeighStation __instance, out int __state)
            {
                __state = (int)__instance.State;
                return Tracking == null || Tracking.Weighing.MayWeigh();
            }
            private static void Postfix(WeighStation __instance, int __state) => Changed(__instance, __state);
        }

        [HarmonyPatch(typeof(WeighStation), nameof(WeighStation.Collect))]
        private static class CollectPatch
        {
            private static bool Prefix(WeighStation __instance, out int __state)
            {
                __state = (int)__instance.State;
                WorldSync s = Tracking;
                // After the host agrees this runs again. If someone else was first, the receipt is empty by then and pays nothing.
                return s == null || !__instance.ReadyToPay || s.Claims.Ask("pay:scale", () => { if (__instance != null) __instance.Collect(); });
            }
            private static void Postfix(WeighStation __instance, int __state) => Changed(__instance, __state);
        }

        private static void Changed(WeighStation w, int before)
        {
            if ((int)w.State != before) Tracking?.Weighing.Send(Step, w.CaptureSave());
        }
    }
}
