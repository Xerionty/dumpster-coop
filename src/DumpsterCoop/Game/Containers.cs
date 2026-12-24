using System;
using System.IO;
using HarmonyLib;

namespace DumpsterCoop.Game
{
    /// <summary>Boxes and safes: opened by one player at a time, and what is inside comes out once.</summary>
    internal sealed class Containers
    {
        private readonly WorldSync sync;
        private HeavyItem safe;
        private string safeKey;

        internal Containers(WorldSync s) { sync = s; }

        private static WorldSync Live => WorldSync.Current != null && WorldSync.Current.Live ? WorldSync.Current : null;

        internal void Tick()
        {
            if (safeKey == null || PileDigScreen.IsOpen) return;
            // First what is left in it, then the next player may look.
            if (safe != null) sync.Objects.SendNow(safe);
            sync.Claims.Release(safeKey);
            safeKey = null; safe = null;
        }

        [HarmonyPatch(typeof(CardboardBox), "Open")]
        private static class BoxPatch
        {
            private static readonly System.Reflection.MethodInfo Open = AccessTools.Method(typeof(CardboardBox), "Open");
            private static bool Prefix(CardboardBox __instance, out HeavyItem __state)
            {
                __state = null;
                WorldSync s = Live;
                HeavyItem h = __instance.GetComponent<HeavyItem>();
                string key = s == null || h == null ? "" : s.Objects.KeyOf(h);
                if (key == "") return true;
                if (!s.Claims.Ask("obj:" + key, () => { if (__instance != null) Open.Invoke(__instance, null); })) return false;
                __state = h;
                return true;
            }
            // The box stays a moment on this PC, for the animation. For the others it is gone now.
            private static void Postfix(HeavyItem __state) { if (__state != null) Live?.Objects.UsedUp(__state); }
        }

        [HarmonyPatch(typeof(KilitliKasa), nameof(KilitliKasa.IcineBak))]
        private static class SafePatch
        {
            private static bool Prefix(KilitliKasa __instance)
            {
                WorldSync s = Live;
                string key = s == null ? "" : s.Objects.KeyOf(__instance.GetComponent<HeavyItem>());
                return key == "" || s.Claims.Ask("safe:" + key, () => { if (__instance != null) __instance.IcineBak(); });
            }
            private static void Postfix(KilitliKasa __instance, bool __runOriginal)
            {
                WorldSync s = Live;
                HeavyItem h = __instance.GetComponent<HeavyItem>();
                string key = s == null ? "" : s.Objects.KeyOf(h);
                if (!__runOriginal || key == "") return;
                s.Containers.safe = h; s.Containers.safeKey = "safe:" + key; // Tick gives it back, also if it did not open.
            }
        }

        /// <summary>
        /// When the locksmith is done, the contents are drawn at random, on every PC differently. The host's draw counts.
        /// A lock that a player picks at their own table is that player's draw.
        /// </summary>
        [HarmonyPatch(typeof(Cilingir), "Update")]
        private static class LocksmithPatch
        {
            internal static bool Running;
            private static void Prefix() => Running = true;
            private static void Finalizer() => Running = false;
        }

        [HarmonyPatch(typeof(KilitliKasa), nameof(KilitliKasa.Ac))]
        private static class DrawPatch { private static bool Prefix() => !WorldSync.IsGuest || !LocksmithPatch.Running; }
    }
}
