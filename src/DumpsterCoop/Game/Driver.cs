using System;
using DDS.SaveSystem;
using DumpsterCoop.Net;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DumpsterCoop.Game
{
    /// <summary>Runs the session once per frame on the game's main thread.</summary>
    internal sealed class Driver : MonoBehaviour
    {
        private const float PoseInterval = 1f / 20f;

        internal static Driver Instance { get; private set; }
        internal Session Session { get; private set; }
        internal readonly Avatars Avatars = new Avatars();

        private readonly GameWorld world = new GameWorld();
        private LabBridge lab;
        private SteamLobby steam;
        private Menu menu;
        private float noticeUntil;
        private string notice = "";
        internal string Notice => Time.unscaledTime < noticeUntil ? notice : "";
        internal SteamLobby Steam => steam;
        internal Menu Menu => menu;
        private float nextPose;
        internal WorldSync Sync { get; private set; }

        private void Awake()
        {
            Instance = this;
            SceneManager.sceneLoaded += OnSceneLoaded;
            steam = new SteamLobby(this);
            menu = new Menu(this, steam);
            lab = LabBridge.TryCreate(this);
        }

        private void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            Leave(true);
        }

        private void OnSceneLoaded(Scene s, LoadSceneMode m)
        {
            GuestWorld.OnSceneLoaded();
            if (m == LoadSceneMode.Single) menu.SceneChanged();
            // Leaving the world, or loading another one, ends the session. The guest's own join is the exception.
            if (m == LoadSceneMode.Single && Session != null && Session.Phase == Phase.Playing && (!Session.IsHost || Sync.Started)) Leave(true);
        }

        internal void Begin(bool host, ITransport net, string playerName)
        {
            Leave();
            // A guest who is playing their own world gets it saved before the host's world replaces it.
            if (!host && GameWorld.InGame && !GuestWorld.Active && SaveSystemRuntime.KayitGuvenli(false)) SaveOrchestrator.AutoSave("Co-op");
            noticeUntil = 0f;
            Application.runInBackground = true;
            Session = new Session(host, net, world, Plugin.Version, Plugin.GameHash, playerName);
            Session.Log += s => Plugin.Out.LogInfo(s);
            Sync = new WorldSync(Session);
        }

        internal void Leave(bool worldGone = false)
        {
            Sync?.Close(worldGone); // First, so that nothing removed from here on is reported to the others.
            Sync = null;
            Session?.Dispose();
            Session = null;
            GuestWorld.Cancel();
            Avatars.Clear();
        }

        private void Say(string text) { notice = text; noticeUntil = Time.unscaledTime + 20f; Plugin.Out.LogInfo(text); }

        /// <summary>Leave from the menu or because the session ended. A guest goes back to the main menu, because the world is the host's.</summary>
        internal void LeaveByChoice(string why = "You left the session.")
        {
            Leave();
            Say(why);
            if (GuestWorld.Active && why != "You left the session.") Game.Notice.Show("Co-op stopped: " + why, 60f);
            if (GuestWorld.Active && GameWorld.InGame) GameSession.QuitToMenu();
        }

        private void Update()
        {
            lab?.Tick();
            steam.Tick();
            menu.Tick();
            GuestWorld.Tick();
            if (Session == null) return;
            try { Step(); }
            catch (Exception e)
            {
                Plugin.Out.LogError("session stopped after an error: " + e);
                LeaveByChoice("The session stopped because of an error. See BepInEx/LogOutput.log.");
            }
        }

        private void Step()
        {
            Session.Tick();
            if (Session.Phase == Phase.Ended)
            {
                LeaveByChoice(Session.EndReason);
                return;
            }
            if (Session.Phase == Phase.LoadingWorld && GuestWorld.Applied && GameWorld.InGame) Session.WorldLoaded();
            Sync.Tick();
            // A menu on one PC must not stop time while someone else is playing.
            if (Session.Remotes.Count > 0 && GameWorld.InGame && Time.timeScale == 0f) Time.timeScale = 1f;
            if (Time.unscaledTime >= nextPose && GameWorld.TryPose(out var p))
            {
                nextPose = Time.unscaledTime + PoseInterval;
                Session.SendPose(p);
            }
        }

        private void LateUpdate()
        {
            if (Session != null && Session.Phase == Phase.Playing && GameWorld.InGame) Avatars.Tick(Session.Remotes, Sync.Objects);
        }

        private void OnGUI()
        {
            menu.Draw();
            if (Notice != "" && !menu.Open) GUI.Label(new Rect(8f, Screen.height - 28f, 900f, 24f), Notice);
            if (Session == null) return;
            if (lab != null) GUI.Label(new Rect(8f, 4f, 700f, 22f), "Dumpster Co-op " + Plugin.Version + " test  |  " +
                (Session.IsHost ? "Host" : "Guest") + ", " + Session.Phase + ", others: " + Session.Remotes.Count);
            if (Sync != null && GameWorld.InGame && !menu.Open) Sync.Rest.Draw();
            Camera cam = Camera.main;
            if (cam == null || !GameWorld.InGame || PileDigScreen.IsOpen) return;
            foreach (var r in Session.Remotes.Values)
            {
                if (!Avatars.TryHead(r.Id, out var at)) continue;
                Vector3 s = cam.WorldToScreenPoint(at);
                if (s.z <= 0f || s.z > 120f) continue;
                var size = GUI.skin.label.CalcSize(new GUIContent(r.Name));
                GUI.Label(new Rect(s.x - size.x / 2f, Screen.height - s.y - size.y, size.x + 4f, size.y), r.Name);
            }
        }
    }
}
