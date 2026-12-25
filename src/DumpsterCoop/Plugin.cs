using System;
using System.IO;
using System.Security.Cryptography;
using BepInEx;
using BepInEx.Logging;
using DumpsterCoop.Game;
using HarmonyLib;
using UnityEngine;

namespace DumpsterCoop
{
    [BepInPlugin(Id, "Dumpster Co-op", Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Id = "hypervize.dumpstercoop";
        public const string Version = "1.1.0";
        // Assembly-CSharp.dll of the game version below. See docs/NOTES.md.
        private const string MadeFor = "1.2.8";
        private const string KnownGame = "98e6ef95c474d029bc6f9682c790e994981aae40531d8f8bcfe3ae429cacaf3b";

        internal static ManualLogSource Out;
        internal static string GameHash = "";
        internal static bool KnownBuild => GameHash == KnownGame && !File.Exists(Path.Combine(Paths.GameRootPath, "coop-lab.othergame"));

        private void Awake()
        {
            Out = Logger;
            GameHash = Sha256(Path.Combine(Paths.ManagedPath, "Assembly-CSharp.dll"));
            Out.LogInfo("Dumpster Co-op " + Version + ", game " + Application.version + ", Unity " + Application.unityVersion + ", code " + GameHash);
            Updates.Begin(Config.Bind("Updates", "Check", true, "Ask GitHub at the start of the game whether there is a newer version of the mod.").Value);
            if (!KnownBuild)
            {
                Out.LogError("This game version has not been checked with the mod. Co-op is off.");
                Game.Notice.Show("Dumpster Co-op " + Version + " is off. It was made for game version " + MadeFor + ", and this is " + Application.version + ".\nUpdate the game and the mod. The game itself works as usual.");
                return;
            }
            try { new Harmony(Id).PatchAll(typeof(Plugin).Assembly); }
            catch (Exception e)
            {
                Out.LogError("Could not hook the game. Co-op is off. " + e);
                Game.Notice.Show("Dumpster Co-op " + Version + " could not start, so co-op is off. The game itself works as usual.");
                new Harmony(Id).UnpatchSelf();
                return;
            }
            var go = new GameObject("DumpsterCoop") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<Driver>();
            Out.LogInfo("ready");
        }

        private static string Sha256(string path)
        {
            using (var s = File.OpenRead(path))
            using (var h = SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }
    }
}
