using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// The host's game puts bags and boxes that lie close together into one. Not while a friend is reaching for one of
    /// them: its contents would be gone and the bag would vanish from the friend's hands.
    /// </summary>
    internal static class Merging
    {
        private static readonly HashSet<GameObject> now = new HashSet<GameObject>();
        private static bool busy;

        /// <summary>This thing is being emptied into another one, or filled, at this moment.</summary>
        internal static bool Has(GameObject go) => busy && now.Contains(go);

        [HarmonyPatch(typeof(OtoBirlestir), "Uygun")]
        private static class CandidatePatch
        {
            private static void Postfix(object[] __args, ref bool __result)
            {
                WorldSync s = WorldSync.Current;
                if (!__result || s == null || !s.Live || !s.IsHost) return;
                var go = Traverse.Create(__args[0]).Field("go").GetValue<GameObject>();
                if (go != null && s.Objects.Reserved(go)) __result = false;
            }
        }

        [HarmonyPatch(typeof(OtoBirlestir), "Dene")]
        private static class StartPatch
        {
            private static void Postfix(object[] __args, bool __result)
            {
                if (!__result) return;
                now.Clear();
                foreach (object k in __args) now.Add(Traverse.Create(k).Field("go").GetValue<GameObject>());
                busy = true;
            }
        }

        [HarmonyPatch(typeof(OtoBirlestir), "Update")]
        private static class EndPatch { private static void Prefix(bool ___mesgul) => busy = ___mesgul; }
    }
}
