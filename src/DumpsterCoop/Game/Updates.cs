using System;
using System.Collections;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using BepInEx;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// Looks for a newer release on GitHub and puts it in place when the player clicks. Nothing is sent but the question itself.
    /// The zip must match the SHA-256 that GitHub gives for it and hold the promised version; else everything stays as it was.
    /// Uses nothing of the game: after a game update this is the part that still has to work.
    /// </summary>
    internal sealed class Updates : MonoBehaviour
    {
        private const string Repo = "https://github.com/Xerionty/dumpster-coop/releases/";
        private const string Api = "https://api.github.com/repos/Xerionty/dumpster-coop/releases/latest";
        private const int MaxZip = 20 * 1024 * 1024;

        // Not JsonUtility: it leaves out lists of a mod's own classes.
        private sealed class Release { public string tag_name = ""; public Asset[] assets = new Asset[0]; }
        private sealed class Asset { public string name = "", digest = "", browser_download_url = ""; public int size = 0; }
        internal enum Step { None, Found, Busy, Done, Failed }

        internal static Updates Instance;
        internal static Func<bool> InSession = () => false;
        internal Step State;
        internal string Newest = "", Why = "";
        private Asset zip;
        private string api = Api, lab = "";
        private float nextCheck;
        private bool later;
        private GUIStyle text, button;

        internal static void Begin(bool wanted)
        {
            string plugin = Assembly.GetExecutingAssembly().Location;
            try { File.Delete(Old(plugin)); File.Delete(Fresh(plugin)); } catch (Exception e) { Plugin.Out.LogInfo("old version not removed: " + e.Message); }
            string test = Path.Combine(Paths.GameRootPath, "coop-lab.update"); // Test copies ask the address in this file, or nobody.
            bool copy = File.Exists(Path.Combine(Paths.GameRootPath, "coop-lab.flag"));
            if (!wanted || copy && !File.Exists(test)) return;
            var go = new GameObject("DumpsterCoopUpdates") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<Updates>();
            if (copy) Instance.lab = Instance.api = File.ReadAllText(test).Trim();
        }

        private static string Old(string plugin) => Path.Combine(Path.GetDirectoryName(plugin), "old-version.bak");
        private static string Fresh(string plugin) => Path.Combine(Path.GetDirectoryName(plugin), "new-version.tmp");
        private static bool InMenu => SceneManager.GetActiveScene().name == "MainMenu";

        internal string Label => State == Step.Busy ? "Downloading version " + Newest + "..."
            : State == Step.Done ? "Version " + Newest + " is installed. Restart the game to use it."
            : State == Step.Failed ? "The update did not work. Nothing was changed."
            : "Version " + Newest + " is out, you have " + Plugin.Version + ". Everyone you play with needs the same version.";
        internal string Action => State == Step.Found ? "Update now" : State == Step.Failed ? "Open the download page" : State == Step.Done && InMenu ? "Close the game" : "";

        internal void Click()
        {
            if (State == Step.Found && !InSession()) StartCoroutine(Download());
            else if (State == Step.Failed) Application.OpenURL(Repo + "latest");
            else if (State == Step.Done && InMenu) Application.Quit();
        }

        private void Update()
        {
            if (State != Step.None || Time.unscaledTime < nextCheck || !InMenu) return;
            nextCheck = Time.unscaledTime + 3600f;
            StartCoroutine(Check());
        }

        private static UnityWebRequest Ask(string url, int seconds)
        {
            UnityWebRequest r = UnityWebRequest.Get(url);
            r.timeout = seconds;
            r.SetRequestHeader("User-Agent", "DumpsterCoop-mod");
            return r;
        }

        private IEnumerator Check()
        {
            using (UnityWebRequest r = Ask(api, 20))
            {
                yield return r.SendWebRequest();
                if (r.result != UnityWebRequest.Result.Success) { Plugin.Out.LogInfo("no answer about updates: " + r.error); yield break; }
                try
                {
                    var found = JsonConvert.DeserializeObject<Release>(r.downloadHandler.text);
                    string v = found.tag_name.TrimStart('v');
                    if (!Version.TryParse(v, out Version theirs) || theirs <= new Version(Plugin.Version)) { Plugin.Out.LogInfo("no newer version, latest is " + found.tag_name); yield break; }
                    zip = Array.Find(found.assets, a => a.name == "DumpsterCoop-" + v + ".zip");
                    Newest = v;
                    State = Step.Found;
                    Plugin.Out.LogInfo("version " + v + " is out");
                }
                catch (Exception e) { Plugin.Out.LogInfo("answer about updates not understood: " + e.Message); }
            }
        }

        private IEnumerator Download()
        {
            State = Step.Busy;
            if (zip == null || lab == "" && !zip.browser_download_url.StartsWith(Repo + "download/", StringComparison.Ordinal)) { Fail("no download address"); yield break; }
            if (zip.size > MaxZip) { Fail("the download is too large"); yield break; }
            using (UnityWebRequest r = Ask(zip.browser_download_url, 180))
            {
                yield return r.SendWebRequest();
                if (r.result != UnityWebRequest.Result.Success) { Fail(r.error); yield break; }
                try { Install(r.downloadHandler.data); State = Step.Done; Plugin.Out.LogInfo("version " + Newest + " is in place, it runs after a restart"); }
                catch (Exception e) { Fail(e.Message); }
            }
        }

        private void Fail(string why) { State = Step.Failed; Why = why; Plugin.Out.LogWarning("update failed: " + why); }

        private void Install(byte[] data)
        {
            using (var h = SHA256.Create())
                if (zip.digest != "sha256:" + BitConverter.ToString(h.ComputeHash(data)).Replace("-", "").ToLowerInvariant()) throw new InvalidDataException("the download is damaged");
            string plugin = Assembly.GetExecutingAssembly().Location, old = Old(plugin), fresh = Fresh(plugin);
            try
            {
                using (var z = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read))
                using (Stream from = (z.GetEntry("DumpsterCoop.dll") ?? throw new InvalidDataException("the mod is not in the download")).Open())
                using (FileStream to = File.Create(fresh)) from.CopyTo(to);
                AssemblyName name = AssemblyName.GetAssemblyName(fresh);
                if (name.Name != "DumpsterCoop" || name.Version.ToString(3) != new Version(Newest).ToString(3)) throw new InvalidDataException("the download is not version " + Newest);
                File.Delete(old);
                File.Move(plugin, old); // Windows allows moving a file that is in use, not replacing it.
                try { File.Move(fresh, plugin); } catch { File.Move(old, plugin); throw; }
            }
            finally { if (File.Exists(fresh)) File.Delete(fresh); }
        }

        /// <summary>The lines in the co-op window (F8).</summary>
        internal void Draw(GUIStyle label, GUIStyle press)
        {
            if (State == Step.None) return;
            GUILayout.Label(Label, label);
            if (Action != "" && !InSession() && GUILayout.Button(Action, press)) Click();
        }

        private void OnGUI()
        {
            if (State == Step.None || later || !InMenu || InSession()) return;
            int size = Mathf.Max(14, Screen.height / 45);
            if (text == null) { text = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, wordWrap = true, normal = { textColor = Color.white } }; button = new GUIStyle(GUI.skin.button); }
            text.fontSize = button.fontSize = size;
            float w = Mathf.Min(Screen.width * 0.6f, 900f);
            var at = new Rect((Screen.width - w) / 2f, 12f + (Notice.Text != "" ? size * 4.5f + 8f : 0f), w, size * 5.4f); // Below the notice that co-op is off.
            GUI.color = new Color(0f, 0f, 0f, 0.85f);
            GUI.DrawTexture(at, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(at.x + 8f, at.y, w - 16f, size * 3f), "Dumpster Co-op: " + Label, text);
            float bw = size * 13f, by = at.y + size * 3.1f;
            if (Action != "" && GUI.Button(new Rect(at.center.x - bw - 6f, by, bw, size * 2f), Action, button)) Click();
            if (State != Step.Busy && GUI.Button(new Rect(Action == "" ? at.center.x - bw / 2f : at.center.x + 6f, by, bw, size * 2f), "Later", button)) later = true;
        }
    }
}
