using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// Doors of houses and motel rooms, sliding doors, and the roller door of the rented storage unit. What a player does
    /// to a door happens on every PC. Townspeople open doors too, but they differ per PC, so that is not sent.
    /// A door that closes by itself waits until no player is near, on every PC. The auctions' roller doors are in Auction.
    /// </summary>
    internal sealed class Doors
    {
        private readonly WorldSync sync;
        private readonly Dictionary<string, Component> byKey = new Dictionary<string, Component>();
        private readonly Dictionary<Component, string> keys = new Dictionary<Component, string>();
        private readonly Dictionary<DepoKepenk, bool> rollers = new Dictionary<DepoKepenk, bool>();
        private readonly List<AracOtomatikKapi> gates = new List<AracOtomatikKapi>();
        private readonly List<OtoKepenk> workshops = new List<OtoKepenk>();
        private float next;
        internal int Doubles { get; private set; }

        private static readonly FieldInfo HouseOpen = F<HouseDoor>("open"), HouseSide = F<HouseDoor>("activeSign"), HouseNear = F<HouseDoor>("keepOpenRadius"),
            MotelOpen = F<MotelDoor>("open"), MotelSide = F<MotelDoor>("activeSign"), MotelNear = F<MotelDoor>("keepOpenRadius"),
            SlideOpen = F<SurguKapi>("acik"), SlideWait = F<SurguKapi>("bekle"),
            RollTarget = F<DepoKepenk>("hedef"), RollSound = F<DepoKepenk>("ses"), RollUp = F<DepoKepenk>("acilisSes"), RollDown = F<DepoKepenk>("kapanisSes"),
            ShopTarget = F<OtoKepenk>("hedefAcik"), ShopWait = F<OtoKepenk>("kapanmaBekle");
        private static readonly MethodInfo HouseSet = M<HouseDoor>("SetOpen"), MotelSet = M<MotelDoor>("SetOpen");
        private static readonly MethodInfo MotelLocked = AccessTools.PropertyGetter(typeof(MotelDoor), nameof(MotelDoor.LockedForPlayer));

        private static FieldInfo F<T>(string n) => AccessTools.Field(typeof(T), n) ?? throw new MissingFieldException(typeof(T).Name, n);
        private static MethodInfo M<T>(string n) => AccessTools.Method(typeof(T), n) ?? throw new MissingMethodException(typeof(T).Name, n);

        internal Doors(WorldSync s) { sync = s; }

        private static WorldSync Live => WorldSync.Current != null && WorldSync.Current.Live ? WorldSync.Current : null;

        internal void Start()
        {
            foreach (HouseDoor d in All<HouseDoor>()) Add("house", d, d.transform.position);
            foreach (MotelDoor d in All<MotelDoor>()) Add("motel", d, d.transform.position);
            // Several of these share one origin, so they go by their place in the scene.
            foreach (SurguKapi d in All<SurguKapi>()) Add("slide " + DDS.SaveSystem.SaveId.PathOf(d.transform).Replace(' ', '_'), d);
            foreach (DepoKepenk d in All<DepoKepenk>()) { Add("roller", d, d.transform.position); rollers[d] = d.Acik; }
            gates.AddRange(All<AracOtomatikKapi>());
            workshops.AddRange(All<OtoKepenk>());
        }

        private static T[] All<T>() where T : Component => UnityEngine.Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None);

        private void Add(string kind, Component c, Vector3 at) =>
            Add(kind + " " + Mathf.RoundToInt(at.x * 10f) + " " + Mathf.RoundToInt(at.y * 10f) + " " + Mathf.RoundToInt(at.z * 10f), c);

        private void Add(string key, Component c)
        {
            if (byKey.ContainsKey(key)) { Doubles++; return; }
            byKey[key] = c;
            keys[c] = key;
        }

        // ---- state of one door: 0 closed, 1 or -1 open to that side

        private static int Get(Component c)
        {
            switch (c)
            {
                case HouseDoor h: return (bool)HouseOpen.GetValue(h) ? (int)HouseSide.GetValue(h) : 0;
                case MotelDoor m: return (bool)MotelOpen.GetValue(m) ? (int)MotelSide.GetValue(m) : 0;
                case SurguKapi s: return s.Acik ? 1 : 0;
                case DepoKepenk d: return d.Acik ? 1 : 0;
                default: return 0;
            }
        }

        private void Set(Component c, int state)
        {
            bool open = state != 0;
            switch (c)
            {
                case HouseDoor h:
                    if (open && h.Locked) return;
                    if (open) HouseSide.SetValue(h, state);
                    HouseSet.Invoke(h, new object[] { open });
                    break;
                case MotelDoor m:
                    if (open && (bool)MotelLocked.Invoke(m, null)) return;
                    if (open) MotelSide.SetValue(m, state);
                    MotelSet.Invoke(m, new object[] { open });
                    break;
                case SurguKapi s:
                    if (open && s.kilitli) return;
                    SlideOpen.SetValue(s, open);
                    SlideWait.SetValue(s, s.otoKapanma);
                    s.enabled = true;
                    break;
                case DepoKepenk d:
                    rollers[d] = open;
                    if (d.Acik == open) return;
                    RollTarget.SetValue(d, open ? 1f : 0f);
                    var sound = (AudioSource)RollSound.GetValue(d);
                    var clip = (AudioClip)(open ? RollUp : RollDown).GetValue(d);
                    if (sound != null && clip != null) { sound.Stop(); sound.clip = clip; sound.Play(); }
                    break;
            }
        }

        internal string Dump()
        {
            var l = new List<string>();
            foreach (var kv in byKey) if (kv.Value != null && Get(kv.Value) != 0) l.Add(kv.Key + " open " + Get(kv.Value));
            l.Sort(string.CompareOrdinal);
            return string.Join("\n", l);
        }

        internal string Keys() { var l = new List<string>(byKey.Keys); l.Sort(string.CompareOrdinal); return string.Join("\n", l); }
        internal Component Find(string key) => byKey.TryGetValue(key, out Component c) ? c : null;

        // ---- telling the others

        private void Tell(Component c, int except = -1, int only = -1)
        {
            if (!keys.TryGetValue(c, out string key)) return;
            int state = Get(c);
            Action<BinaryWriter> body = w => { w.Write(key); w.Write((sbyte)state); };
            if (only >= 0) sync.Session.SendGameTo(only, (byte)Kind.Door, body); else sync.Session.SendGame((byte)Kind.Door, body, except);
        }

        internal void SendTo(int id) { foreach (Component c in byKey.Values) if (c != null && Get(c) != 0) Tell(c, -1, id); }

        internal void OnMessage(int from, BinaryReader r)
        {
            string key = r.ReadString();
            int state = Mathf.Clamp(r.ReadSByte(), -1, 1);
            Component c = Find(key);
            if (c == null) return;
            // Both opened it at the same moment, each to their own side. The host's side counts.
            if (sync.IsHost && state != 0 && Get(c) == -state) { Tell(c, -1, from); return; }
            Set(c, state);
            if (sync.IsHost) Tell(c, from);
        }

        internal void Tick()
        {
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + 0.2f;
            // The roller door has buttons, a remote control in the car and a sensor. Whatever moved it, tell the others.
            foreach (DepoKepenk d in new List<DepoKepenk>(rollers.Keys))
                if (d != null && d.Acik != rollers[d]) { rollers[d] = d.Acik; Tell(d); }
            foreach (Net.Remote p in sync.Session.Remotes.Values)
            {
                if (!p.HasPose || !p.Pose.Driving) continue;
                var at = new Vector3(p.Pose.X, p.Pose.Y, p.Pose.Z);
                foreach (AracOtomatikKapi g in gates) if (g != null && Flat(at - g.merkez) < g.yaricap) g.GetComponent<SurguKapi>().Ac();
                foreach (OtoKepenk w in workshops)
                    if (w != null && w.isActiveAndEnabled && Flat(at - w.esik) < w.acmaMesafe) { ShopTarget.SetValue(w, true); ShopWait.SetValue(w, 2.5f); }
            }
        }

        private static float Flat(Vector3 v) { v.y = 0f; return v.magnitude; }

        private static bool FriendNear(Component door, FieldInfo radius)
        {
            WorldSync s = Live;
            if (s == null) return false;
            float r = (float)radius.GetValue(door);
            Vector3 at = door.transform.position;
            foreach (Net.Remote p in s.Session.Remotes.Values)
                if (p.HasPose && (new Vector3(p.Pose.X, p.Pose.Y, p.Pose.Z) - at).sqrMagnitude <= r * r) return true;
            return false;
        }

        // ---- hooks

        [HarmonyPatch]
        private static class UsePatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(HouseDoor), nameof(HouseDoor.Interact));
                yield return AccessTools.Method(typeof(MotelDoor), nameof(MotelDoor.Interact));
                yield return AccessTools.Method(typeof(SurguKapi), nameof(SurguKapi.Interact));
            }
            private static void Prefix(MonoBehaviour __instance, out int __state) => __state = Get(__instance);
            private static void Postfix(MonoBehaviour __instance, int __state)
            {
                if (Get(__instance) != __state && !WorldSync.Applying) Live?.Doors.Tell(__instance);
            }
        }

        [HarmonyPatch(typeof(HouseDoor), "PlayerNear")]
        private static class HouseNearPatch { private static void Postfix(HouseDoor __instance, ref bool __result) { if (!__result) __result = FriendNear(__instance, HouseNear); } }

        /// <summary>The gate that opens by itself for whoever comes near, on foot or in a car.</summary>
        [HarmonyPatch(typeof(SurguluKapi), "OyuncuAlanda")]
        private static class GatePatch
        {
            private static readonly FieldInfo Middle = F<SurguluKapi>("alanMerkez"), Size = F<SurguluKapi>("alanBoyut"), CarSize = F<SurguluKapi>("AracAlan");
            private static void Postfix(SurguluKapi __instance, ref bool __result)
            {
                WorldSync s = Live;
                if (__result || s == null) return;
                var middle = (Vector3)Middle.GetValue(__instance);
                foreach (Net.Remote p in s.Session.Remotes.Values)
                {
                    if (!p.HasPose) continue;
                    var size = (Vector3)Size.GetValue(__instance);
                    if (p.Pose.Driving) size = Vector3.Max(size, (Vector3)CarSize.GetValue(null));
                    if (new Bounds(middle, size).Contains(new Vector3(p.Pose.X, p.Pose.Y + (p.Pose.Driving ? 0f : 1.6f), p.Pose.Z))) { __result = true; return; } // The game looks from the eyes.
                }
            }
        }

        [HarmonyPatch(typeof(MotelDoor), "PlayerNear")]
        private static class MotelNearPatch { private static void Postfix(MotelDoor __instance, ref bool __result) { if (!__result) __result = FriendNear(__instance, MotelNear); } }
    }
}
