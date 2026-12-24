using System.Diagnostics;
using DDS.FirstPerson;
using DDS.SaveSystem;
using DDS.UI;
using DumpsterCoop.Net;
using UnityEngine;
using UnityEngine.SceneManagement;
using Pose = DumpsterCoop.Net.Pose;

namespace DumpsterCoop.Game
{
    internal sealed class GameWorld : IWorld
    {
        private static FirstPersonController player;

        internal static double LastCaptureMs;
        internal static int LastCaptureChars;

        internal static bool InGame => SceneManager.GetActiveScene().name == GameSession.GameSceneName && !LoadingScreen.IsActive;

        internal static FirstPersonController Player
        {
            get
            {
                if (player == null) player = Object.FindFirstObjectByType<FirstPersonController>();
                return player;
            }
        }

        public bool CanCapture => InGame && Player != null && !GuestWorld.Active && SaveSystemRuntime.KayitGuvenli(false);

        public string Capture()
        {
            var t = Stopwatch.StartNew();
            WorldSync.Current?.BeforeHostCapture();
            SaveData d = SaveOrchestrator.Capture();
            // These belong to the host's person, not the world. Sending them would duplicate the items.
            d.garbage.held = new HeldBagSave();
            d.pocket.items.Clear();
            d.pocket.bag.Clear();
            d.toteJson = "";
            d.needs = new PlayerNeedsSave();
            d.karsilama = Merge.Own(d.karsilama, "", Sections.Personal.Contains);
            // Sent one by one after joining, so that both sides use the same key for each.
            d.garbage.bags.Clear();
            d.garbage.items.Clear();
            d.runtimeHeavies.Clear();
            HostOnly.Strip(d);
            string json = JsonUtility.ToJson(d);
            LastCaptureMs = t.Elapsed.TotalMilliseconds;
            LastCaptureChars = json.Length;
            Plugin.Out.LogInfo("captured world in " + LastCaptureMs.ToString("0") + " ms, " + json.Length + " characters");
            return json;
        }

        public void Load(string json) => GuestWorld.Request(json);

        internal static bool TryPose(out Pose p)
        {
            p = default;
            if (!InGame || Player == null) return false;
            Vector3 at = Player.transform.position;
            var car = DDS.Vehicles.VehicleEnterExit.Active;
            if (car == null) car = Riding.Car;
            // The game switches the player object off while driving. Of many cars only the body moves; the object around it stays where it was made.
            if (car != null) at = car.BodyTransform != null ? car.BodyTransform.position : car.transform.position;
            p = new Pose { X = at.x, Y = at.y, Z = at.z, Yaw = Player.Yaw, Pitch = Player.Pitch, Speed = Player.CurrentSpeed, Crouch = Player.IsCrouching, Driving = car != null };
            return true;
        }
    }
}
