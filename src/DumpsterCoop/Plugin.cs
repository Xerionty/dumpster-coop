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
        public const string Version = "1.4.0";
        // Assembly-CSharp.dll of the game version below. See docs/NOTES.md.
        internal const string MadeFor = "1.3.2";
        private const string KnownGame = "805870ebf33fdbffe82dfdefbdde484cf3d7d4faaa4fe77ca8dddb4ef2a57232";

        internal static ManualLogSource Out;
        internal static string GameHash = "";
        internal static bool KnownBuild => GameHash == KnownGame && !File.Exists(Path.Combine(Paths.GameRootPath, "coop-lab.othergame"));

        private void Awake()
        {
            Out = Logger;
            GameHash = Sha256(Path.Combine(Paths.ManagedPath, "Assembly-CSharp.dll"));
            Out.LogInfo("Dumpster Co-op " + Version + ", game " + Application.version + ", Unity " + Application.unityVersion + ", code " + GameHash);
            Updates.Begin(Config.Bind("Updates", "Check", true, "Ask GitHub at the start of the game whether there is a newer version of the mod.").Value);
            if (!KnownBuild && Game.OtherGame.Allowed(Config))
            {
                Out.LogWarning("This game version has not been checked with the mod. The player chose to try it.");
                Game.Notice.Show("CO-OP IS NOT TESTED WITH THIS GAME VERSION\nDumpster Co-op " + Version + " was made for game " + MadeFor + ", this is " + Game.OtherGame.Ours + ". Things can break. A copy of your saves is in " + Path.GetFileName(Game.OtherGame.Backup) + ".", 0f, true);
            }
            else if (!KnownBuild)
            {
                Out.LogError("This game version has not been checked with the mod. Co-op is off.");
                Game.OtherGame.Ask();
                Game.Notice.Show("Dumpster Co-op " + Version + " is off. It was made for game version " + MadeFor + ", and this is " + Game.OtherGame.Ours + ".\nUpdate the game and the mod. The game itself works as usual.");
                return;
            }
            try { new Harmony(Id).PatchAll(typeof(Plugin).Assembly); }
            catch (Exception e)
            {
                Out.LogError("Could not hook the game. Co-op is off. " + e);
                Game.Notice.Show("Dumpster Co-op " + Version + " could not start" + (KnownBuild ? "" : " on game version " + Application.version) + ", so co-op is off. The game itself works as usual.");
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
