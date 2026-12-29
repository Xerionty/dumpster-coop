using DDS.FirstPerson;
using DumpsterCoop.Net;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DumpsterCoop.Game
{
    /// <summary>The co-op window (F8).</summary>
    internal sealed class Menu
    {
        private readonly Driver driver;
        private readonly SteamLobby steam;
        private bool open, locked;
        private CursorLockMode oldLock;
        private bool oldVisible;
        private Rect rect = new Rect(0, 0, 420, 330);
        private GUIStyle window, text, button, title;

        internal bool Open => open;

        internal Menu(Driver d, SteamLobby s) { driver = d; steam = s; Updates.InSession = () => driver.Session != null && driver.Session.Phase != Phase.Ended; }

        internal void Tick()
        {
            Keyboard k = Keyboard.current;
            if (k != null && k.f8Key.wasPressedThisFrame) Show(!open);
            if (open && k != null && k.escapeKey.wasPressedThisFrame) Show(false);
            if (open && GameWorld.InGame) { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; }
        }

        internal void Show(bool on)
        {
            if (on == open) return;
            open = on;
            if (on && GameWorld.InGame)
            {
                oldLock = Cursor.lockState; oldVisible = Cursor.visible;
                FirstPersonController.LockCount++;
                locked = true;
            }
            else if (!on) Unlock();
        }

        private void Unlock()
        {
            if (!locked) return;
            locked = false;
            FirstPersonController.LockCount = Mathf.Max(0, FirstPersonController.LockCount - 1);
            Cursor.lockState = oldLock; Cursor.visible = oldVisible;
        }

        /// <summary>A new scene resets the game's own lock counter.</summary>
        internal void SceneChanged() { locked = false; open = false; }

        private void Styles()
        {
            if (window != null) return;
            var dark = new Texture2D(1, 1);
            dark.SetPixel(0, 0, new Color(0.07f, 0.09f, 0.11f, 0.96f));
            dark.Apply();
            Object.DontDestroyOnLoad(dark);
            window = new GUIStyle(GUI.skin.box) { padding = new RectOffset(18, 18, 14, 14) };
            window.normal.background = dark;
            title = new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold };
            text = new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true, richText = true };
            button = new GUIStyle(GUI.skin.button) { fontSize = 15, fixedHeight = 34 };
        }

        internal void Draw()
        {
            if (!open) return;
            Styles();
            float scale = Mathf.Max(1f, Screen.height / 900f);
            Matrix4x4 old = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            rect.x = (Screen.width / scale - rect.width) / 2f;
            rect.y = (Screen.height / scale - rect.height) / 2f;
            GUILayout.BeginArea(rect, window);
            GUILayout.Label("Dumpster Co-op " + Plugin.Version, title);
            if (OtherGame.Risky) GUILayout.Label("<color=#FF6055><b>NOT TESTED with game " + UnityEngine.Application.version + ". The host's world can break. A copy of your saves was made.</b></color>", text);
            Session s = driver.Session;
            bool on = s != null && s.Phase != Phase.Ended;
            if (!on)
            {
                GUILayout.Label("Host: load your world, press F8 and open it to friends.\nJoin: accept an invite, or right-click your friend in Steam and choose Join Game.", text);
                GUI.enabled = GameWorld.InGame && !GuestWorld.Active && steam.Ready && !steam.Busy;
                if (GUILayout.Button("Open my world to friends", button)) steam.Host(4);
                GUI.enabled = true;
                if (!GameWorld.InGame) GUILayout.Label("Load a world to host.", text);
            }
            else
            {
                GUILayout.Label(s.IsHost ? "You are hosting. Money, dumpsters and items are shared." : s.Phase == Phase.Playing ? "You are a guest. Only the host's game is saved." : "Joining: " + s.Phase, text);
                foreach (Remote r in s.Remotes.Values) GUILayout.Label("• " + r.Name, text);
                if (s.IsHost && s.Remotes.Count == 0) GUILayout.Label("Nobody has joined yet.", text);
                if (steam.HasLobby && GUILayout.Button("Invite friends", button)) steam.Invite();
                if (GUILayout.Button(s.IsHost ? "Close the session" : "Leave", button)) { Show(false); driver.LeaveByChoice(); }
            }
            string m = driver.Notice != "" ? driver.Notice : steam.Message;
            if (m != "") GUILayout.Label(m, text);
            Updates.Instance?.Draw(text, button);
            GUILayout.FlexibleSpace();
            GUILayout.Label("F8 or Esc closes this window.", text);
            GUILayout.EndArea();
            GUI.matrix = old;
        }
    }
}
