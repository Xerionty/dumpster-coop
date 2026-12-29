using System.IO;
using BepInEx;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DumpsterCoop.Game
{
    /// <summary>Tells the player in the main menu why co-op is off. Uses nothing of the game, because this may be any version.</summary>
    internal sealed class Notice : MonoBehaviour
    {
        internal static string Text = "";
        private GUIStyle style;
        private float shown, until;
        private bool saved, warning;

        internal static void Show(string text, float seconds = 0f, bool warning = false)
        {
            Text = text;
            var go = new GameObject("DumpsterCoopNotice") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            var n = go.AddComponent<Notice>();
            n.until = seconds > 0f ? Time.unscaledTime + seconds : float.MaxValue;
            n.warning = warning;
        }

        private void OnGUI()
        {
            if (Time.unscaledTime > until) { Destroy(gameObject); return; }
            if (SceneManager.GetActiveScene().name != "MainMenu") return;
            if (style == null) style = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleCenter, wordWrap = true, normal = { textColor = Color.white } };
            style.fontSize = Mathf.Max(14, Screen.height / 45);
            float w = Mathf.Min(Screen.width * 0.6f, 900f), h = style.fontSize * 4.5f;
            var at = new Rect((Screen.width - w) / 2f, 12f, w, h);
            GUI.color = warning ? new Color(0.55f, 0f, 0f, 0.95f) : new Color(0f, 0f, 0f, 0.85f);
            GUI.DrawTexture(at, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(at, Text, style);
            // Lab copies only: nothing else of the mod runs now, so keep a picture as proof.
            if (saved || !File.Exists(Path.Combine(Paths.GameRootPath, "coop-lab.othergame"))) return;
            if (shown == 0f) shown = Time.unscaledTime;
            if (Time.unscaledTime - shown < 4f) return;
            saved = true;
            ScreenCapture.CaptureScreenshot(Path.Combine(Paths.GameRootPath, "coop-lab-notice.png"));
        }
    }
}
