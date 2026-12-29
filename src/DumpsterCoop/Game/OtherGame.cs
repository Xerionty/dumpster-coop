using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// The game was updated and this version of the mod was not made for it. The player decides: a big warning, a copy of
    /// the saves, and only then co-op. Asked again for every other game version. Uses nothing of the game.
    /// </summary>
    internal sealed class OtherGame : MonoBehaviour
    {
        private static ConfigEntry<string> chosen;
        internal static string Problem = "";
        private GUIStyle title, text, button;
        private bool closed, accepted;

        /// <summary>Co-op runs on a game version that it was not made for.</summary>
        internal static bool Risky { get; private set; }
        /// <summary>The makers sometimes change the game without a new number.</summary>
        internal static string Ours => Application.version == Plugin.MadeFor ? "a changed " + Application.version : Application.version;
        private static string Saves => Path.Combine(Application.persistentDataPath, "Saves_AS");
        internal static string Backup => Path.Combine(Application.persistentDataPath, "Saves_AS_before_coop_on_" + Application.version);

        /// <summary>True if the player chose to try co-op on exactly this game.</summary>
        internal static bool Allowed(ConfigFile config)
        {
            chosen = config.Bind("Other game version", "TryOn", "", "Fingerprint of the game version on which you chose to try co-op, although this version of the mod was not made for it. Empty: ask.");
            return Risky = chosen.Value == Plugin.GameHash;
        }

        internal static void Ask()
        {
            var go = new GameObject("DumpsterCoopOtherGame") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<OtherGame>();
        }

        private void Accept()
        {
            try { CopySaves(); }
            catch (Exception e)
            {
                Plugin.Out.LogError("no copy of the saves, so co-op stays off: " + e);
                Problem = "Your saves could not be copied, so co-op stays off. (" + e.Message + ")";
                return;
            }
            chosen.Value = Plugin.GameHash;
            chosen.ConfigFile.Save();
            accepted = true;
            Plugin.Out.LogWarning("The player chose to try co-op on game " + Application.version + ". Copy of the saves: " + Backup);
        }

        /// <summary>The first copy for a game version stays: it is from before co-op ran on it.</summary>
        private static void CopySaves()
        {
            if (!Directory.Exists(Saves) || Directory.Exists(Backup)) return;
            string part = Backup + ".part";
            if (Directory.Exists(part)) Directory.Delete(part, true);
            foreach (string f in Directory.GetFiles(Saves, "*", SearchOption.AllDirectories))
            {
                string to = Path.Combine(part, f.Substring(Saves.Length).TrimStart('\\', '/'));
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                File.Copy(f, to);
            }
            if (Directory.Exists(part)) Directory.Move(part, Backup);
        }

        private void Update()
        {
            // Lab copies only: nobody clicks there.
            string lab = Path.Combine(Paths.GameRootPath, "coop-lab.tryanyway");
            if (accepted || !File.Exists(lab) || !File.Exists(Path.Combine(Paths.GameRootPath, "coop-lab.flag")) || SceneManager.GetActiveScene().name != "MainMenu" || Time.unscaledTime < 8f) return;
            File.Delete(lab);
            Accept();
        }

        private void OnGUI()
        {
            if (closed || SceneManager.GetActiveScene().name != "MainMenu") return;
            int size = Mathf.Max(14, Screen.height / 42);
            if (title == null)
            {
                title = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, wordWrap = true, normal = { textColor = Color.white } };
                text = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.UpperCenter, wordWrap = true, normal = { textColor = Color.white } };
                button = new GUIStyle(GUI.skin.button) { wordWrap = true };
            }
            title.fontSize = size * 7 / 4; text.fontSize = button.fontSize = size;
            float w = Mathf.Min(Screen.width * 0.8f, size * 46f), h = size * 22f;
            var at = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f + size * 2f, w, h);
            GUI.color = new Color(0.45f, 0f, 0f, 1f); GUI.DrawTexture(new Rect(at.x - 6f, at.y - 6f, at.width + 12f, at.height + 12f), Texture2D.whiteTexture);
            GUI.color = new Color(0.08f, 0.02f, 0.02f, 1f); GUI.DrawTexture(at, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(at.x, at.y + size * 0.6f, w, size * 4.8f), accepted ? "RESTART THE GAME" : "WARNING: CO-OP IS NOT READY FOR THIS GAME VERSION", title);
            string say = accepted
                ? "Close the game and start it again. Then co-op is on.\n\nYour friends need the same game version and the same mod version, and have to choose this too.\n\nThe copy of your saves is in the folder\n" + Path.GetFileName(Backup)
                : "Dumpster Co-op " + Plugin.Version + " was made for game version " + Plugin.MadeFor + ". You have " + Ours + ".\n\nYou can try it, but nobody has tested this. Co-op may not start, things can go missing or double, and THE HOST'S WORLD CAN BREAK FOR GOOD. "
                    + "Your saves are copied first.\n\nThe safe choice: leave co-op off and wait for a new version of the mod. This menu tells you when it is there. The game itself works as usual." + (Problem != "" ? "\n\n" + Problem : "");
            GUI.Label(new Rect(at.x + size, at.y + size * 5.8f, w - size * 2f, size * 12.6f), say, text);
            float bw = (w - size * 3f) / 2f, by = at.yMax - size * 3.4f;
            if (accepted) { if (GUI.Button(new Rect(at.center.x - bw / 2f, by, bw, size * 2.6f), "Close", button)) closed = true; return; }
            if (GUI.Button(new Rect(at.x + size, by, bw, size * 2.6f), "Leave co-op off (safe)", button)) closed = true;
            GUI.backgroundColor = new Color(1f, 0.35f, 0.3f);
            if (GUI.Button(new Rect(at.x + size * 2f + bw, by, bw, size * 2.6f), "Copy my saves and try co-op anyway", button)) Accept();
            GUI.backgroundColor = Color.white;
        }
    }
}
