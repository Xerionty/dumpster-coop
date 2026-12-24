using System;
using DDS.SaveSystem;
using DDS.UI;
using HarmonyLib;
using UnityEngine;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// Loads the host's world on a guest through the game's own loader, and keeps the guest's own saves safe.
    /// While Active, this PC is showing someone else's world and nothing may be written to a save slot.
    /// </summary>
    internal static class GuestWorld
    {
        private static string pending;      // Host world waiting to be loaded.
        private static bool serving;        // Our own load is running: SlotExists and ReadSlot answer from "pending".
        private static int servedFrame = -1;

        internal static bool Active { get; private set; }
        internal static int BlockedSaves { get; private set; }
        internal static bool Applied { get; private set; }

        internal static void Request(string json) { pending = json; Applied = false; }
        internal static void Cancel() { if (!serving) pending = null; }

        internal static void Tick()
        {
            if (pending == null || serving || LoadingScreen.IsActive) return;
            serving = true;
            GameSession.LoadFromSlot(0);
            if (GameSession.Pending != GameSession.PendingAction.LoadSlot) serving = false; // The game ignored it; try again.
        }

        internal static void OnSceneLoaded()
        {
            // The game's own handler may run before or after this one, so compare frames.
            if (servedFrame != Time.frameCount) Active = false;
        }

        [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.SlotExists))]
        private static class SlotExistsPatch
        {
            private static bool Prefix(ref bool __result)
            {
                if (!serving) return true;
                __result = true;
                return false;
            }
        }

        [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.ReadSlot))]
        private static class ReadSlotPatch
        {
            private static bool Prefix(ref SaveData __result)
            {
                if (!serving) return true;
                Active = true;
                servedFrame = Time.frameCount;
                string json = pending;
                pending = null;
                serving = false;
                __result = JsonUtility.FromJson<SaveData>(json);
                return false;
            }
        }

        [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.WriteSlot))]
        private static class WriteSlotPatch
        {
            [HarmonyPriority(Priority.First)]
            private static bool Prefix(ref bool __result)
            {
                if (!Active && !serving) return true;
                BlockedSaves++;
                __result = true;
                return false;
            }
        }

        /// <summary>The game deletes photo files that no save uses. Never do that on a guest's PC because of someone else's world.</summary>
        [HarmonyPatch(typeof(DDS.Phone.PhotoLibrary), "SweepOrphans")]
        private static class SweepPatch
        {
            private static bool Prefix() => !Active && !serving;
        }

        [HarmonyPatch(typeof(SaveOrchestrator), nameof(SaveOrchestrator.ApplyPhase2))]
        private static class Phase2Patch
        {
            private static void Postfix() { if (Active) Applied = true; }
        }
    }
}
