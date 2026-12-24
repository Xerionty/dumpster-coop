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
        private float shown;
        private bool saved;

        internal static void Show(string text)
        {
            Text = text;
            var go = new GameObject("DumpsterCoopNotice") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<Notice>();
        }

        private void OnGUI()
        {
            if (SceneManager.GetActiveScene().name != "MainMenu") return;
            if (style == null) style = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleCenter, wordWrap = true, normal = { textColor = Color.white } };
            style.fontSize = Mathf.Max(14, Screen.height / 45);
            float w = Mathf.Min(Screen.width * 0.6f, 900f), h = style.fontSize * 4.5f;
            var at = new Rect((Screen.width - w) / 2f, 12f, w, h);
            GUI.color = new Color(0f, 0f, 0f, 0.85f);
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
