using DDS.FirstPerson;
using DDS.Vehicles;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// Riding along in a vehicle that another player drives. Works like driving in the game itself: the player object
    /// is switched off and the vehicle's cameras are used. Nothing here touches the vehicle's controls.
    /// </summary>
    internal static class Riding
    {
        internal static VehicleEnterExit Car { get; private set; }
        private static GameObject crosshair;
        private static Vector3 last;
        private static float since, speed;

        internal static void Begin(VehicleEnterExit car)
        {
            FirstPersonController me = GameWorld.Player;
            if (Car != null || me == null || car.CamerasRoot == null) return;
            if (HeavyCarrySystem.Instance != null && HeavyCarrySystem.Instance.IsHolding || BagSystem.Instance != null && BagSystem.Instance.IsHolding || ToteHold.IsHolding)
            {
                WorldSync.Toast("Co-op: put down what you are holding before you get in.");
                return;
            }
            var t = Traverse.Create(car);
            t.Method("OyuncuBul").GetValue(); // The game looks up the player; getting out needs it.
            crosshair = t.Property("Crosshair").GetValue<GameObject>();
            Car = car;
            since = Time.unscaledTime; speed = 0f; last = car.BodyTransform.position;
            ActionPromptHud.Hide(car);
            if (crosshair != null) crosshair.SetActive(false);
            me.gameObject.SetActive(false);
            car.CamerasRoot.SetActive(true);
            ScreenToast.Show("Co-op: riding along. Press " + KeyBinds.Get("Vehicle", Key.F) + " to get out.");
            Plugin.Out.LogInfo("riding along");
        }

        internal static void Tick()
        {
            if (ReferenceEquals(Car, null)) return;
            if (Car == null) { Out(last + Vector3.up, 0f); return; } // The vehicle is gone, for example sold.
            Vector3 at = Car.BodyTransform.position;
            if (Time.unscaledDeltaTime > 0f) speed = Mathf.Lerp(speed, (at - last).magnitude / Time.unscaledDeltaTime, 0.1f);
            last = at;
            // The rest of the game looks at where the player object is, also for the save.
            GameWorld.Player.transform.position = at - Car.BodyTransform.right * 2.5f + Vector3.up;
            Keyboard k = Keyboard.current;
            if (k != null && Time.unscaledTime - since > 0.5f && !UiTextInput.IsTyping && k[KeyBinds.Get("Vehicle", Key.F)].wasPressedThisFrame) TryLeave();
        }

        internal static string Refusal { get; private set; } = "";
        private static bool Refuse(string why) { Refusal = why; WorldSync.Toast(why); return false; }

        internal static bool TryLeave()
        {
            if (Car == null) return false;
            if (speed > 3f) return Refuse("Co-op: wait until the driver stops.");
            if (!Car.InisYeri(out Vector3 pos, out float yaw))
            {
                if (WorldSync.Current != null && WorldSync.Current.Vehicles.HasDriver(Car)) return Refuse("Co-op: no room to get out here.");
                pos = Car.GetSavePlayerPosition(); // Nobody can drive on to a better place, so do not leave the passenger stuck.
            }
            Out(pos, yaw);
            return true;
        }

        private static void Out(Vector3 pos, float yaw)
        {
            if (Car != null && !Car.IsOccupied) Car.CamerasRoot.SetActive(false);
            Car = null;
            if (crosshair != null) crosshair.SetActive(true);
            FirstPersonController me = GameWorld.Player;
            if (me == null) return;
            me.gameObject.SetActive(true);
            me.Teleport(pos, yaw);
        }

        /// <summary>The session ends. With the world gone there is nothing to get out of.</summary>
        internal static void Close(bool worldGone)
        {
            if (!worldGone && Car != null)
            {
                if (!Car.InisYeri(out Vector3 pos, out float yaw)) pos = Car.GetSavePlayerPosition();
                Out(pos, yaw);
            }
            Car = null;
        }
    }
}
