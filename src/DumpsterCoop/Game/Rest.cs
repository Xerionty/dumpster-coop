using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DDS.Progression;
using DDS.SaveSystem;
using DumpsterCoop.Net;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// The night passes for everyone at once, when everyone is in bed or agrees. Who agrees without a bed is still tired
    /// afterwards. The host counts, and its clock is the one that moves.
    /// </summary>
    internal sealed class Rest
    {
        private const Key AgreeKey = Key.F7;

        private enum What : byte { Ready, Go }

        private readonly WorldSync sync;
        private readonly Dictionary<int, float> ready = new Dictionary<int, float>(); // Player, hour to wake up (0: only agrees).
        private Action done;              // What the game wants to do when this player wakes up.
        private bool bed;                 // This player waits in bed.
        private Vector3 at;
        private static bool running, dozing;

        internal Rest(WorldSync s) { sync = s; }

        internal bool Waiting => ready.ContainsKey(sync.Me);
        private int Others => sync.Session.Remotes.Count;

        /// <summary>What the player reads at the top of the screen, or "".</summary>
        internal string Text
        {
            get
            {
                if (ready.Count == 0 || Others == 0 || SleepScreen.IsSleeping) return "";
                string count = " (" + ready.Count + "/" + (Others + 1) + ")";
                if (Waiting) return "Co-op: waiting for the others to sleep" + count + ". " + (bed ? "Walk away to get up." : "Press " + AgreeKey + " to stay awake.");
                int id = ready.Keys.First();
                string name = sync.Session.Remotes.TryGetValue(id, out Remote r) ? r.Name : "A friend";
                return "Co-op: " + name + " wants to sleep" + count + ". Go to a bed, or press " + AgreeKey + " to let the night pass.";
            }
        }

        internal void Tick()
        {
            if (ready.Count == 0 || SleepScreen.IsSleeping) return;
            if (Others == 0) { Alone(); return; }
            if (Waiting && bed && Vector3.Distance(GameWorld.Player.transform.position, at) > 1.5f) Wish(false, 0f);
            Keyboard k = Keyboard.current;
            if (k != null && k[AgreeKey].wasPressedThisFrame && !UiTextInput.IsTyping) Agree();
            if (sync.IsHost && ready.Count > Others) Go(ready.Values.Max());
        }

        internal void Agree()
        {
            if (ready.Count == 0 || bed) return;
            Wish(!Waiting, 0f);
        }

        /// <summary>The last friend left while this player was waiting in bed.</summary>
        private void Alone()
        {
            bool mine = Waiting && bed;
            float wake = mine ? ready[sync.Me] : 0f;
            ready.Clear();
            if (mine) Sleep(wake);
        }

        private void Wish(bool yes, float wake)
        {
            if (!yes) { bed = false; done = null; }
            Set(sync.Me, yes, wake);
            Send(sync.Me, yes, wake, -1);
        }

        private void Set(int id, bool yes, float wake) { if (yes) ready[id] = wake; else ready.Remove(id); }

        private void Send(int id, bool yes, float wake, int except) =>
            sync.Session.SendGame((byte)Kind.Rest, w => { w.Write((byte)What.Ready); w.Write(id); w.Write(yes); w.Write(wake); }, except);

        internal void SendTo(int id)
        {
            foreach (var r in ready) sync.Session.SendGameTo(id, (byte)Kind.Rest, w => { w.Write((byte)What.Ready); w.Write(r.Key); w.Write(true); w.Write(r.Value); });
        }

        internal void OnMessage(int from, BinaryReader r)
        {
            if ((What)r.ReadByte() == What.Go)
            {
                float hour = r.ReadSingle();
                if (!sync.IsHost) Sleep(hour);
                return;
            }
            int id = r.ReadInt32();
            bool yes = r.ReadBoolean();
            float wake = Mathf.Clamp(r.ReadSingle(), 0f, 24f);
            if (sync.IsHost) id = from;
            if (id == sync.Me) return;
            Set(id, yes, wake);
            if (sync.IsHost) Send(id, yes, wake, from);
        }

        internal void PlayerLeft(int id)
        {
            if (ready.Remove(id) && sync.IsHost) Send(id, false, 0f, id);
        }

        private void Go(float wake)
        {
            if (wake <= 0f) wake = 7.5f;
            sync.Session.SendGame((byte)Kind.Rest, w => { w.Write((byte)What.Go); w.Write(wake); });
            Sleep(wake);
        }

        private void Sleep(float wake)
        {
            Action then = done;
            if (then == null && sync.IsHost) then = () => SaveOrchestrator.AutoSave(Loc.K("Uyku"));
            dozing = !bed;
            ready.Clear(); done = null; bed = false;
            running = true;
            try { SleepScreen.Sleep(wake, then); }
            finally { running = false; }
        }

        internal string Dump() => "ready " + string.Join(",", ready.Keys.OrderBy(x => x)) + " bed " + bed + " sleeping " + SleepScreen.IsSleeping + " tired " + Mathf.RoundToInt(PlayerNeeds.Fatigue) + " text " + Text;

        internal void Draw()
        {
            string t = Text;
            if (t == "") return;
            var style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, wordWrap = true, fontSize = Mathf.Max(14, Screen.height / 50), normal = { textColor = Color.white } };
            float w = Mathf.Min(Screen.width * 0.6f, 900f), h = style.fontSize * 3f;
            var box = new Rect((Screen.width - w) / 2f, Screen.height * 0.1f, w, h);
            GUI.color = new Color(0f, 0f, 0f, 0.75f);
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(box, t, style);
        }

        [HarmonyPatch(typeof(SleepScreen), nameof(SleepScreen.Sleep))]
        private static class SleepPatch
        {
            private static bool Prefix(float wakeHour, Action onComplete)
            {
                WorldSync s = WorldSync.Current;
                if (SleepScreen.IsSleeping) return true;
                if (running || s == null || !s.Live || s.Rest.Others == 0) { if (!running) dozing = false; return true; }
                s.Rest.bed = true; s.Rest.done = onComplete; s.Rest.at = GameWorld.Player.transform.position;
                s.Rest.Wish(true, wakeHour);
                return false;
            }
        }

        /// <summary>Only a bed takes tiredness away.</summary>
        [HarmonyPatch]
        private static class TiredPatch
        {
            private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(PlayerNeeds), nameof(PlayerNeeds.ResetFatigue));
                yield return AccessTools.Method(typeof(PlayerNeeds), nameof(PlayerNeeds.Dinlen));
            }
            private static bool Prefix() => !(dozing && SleepScreen.IsSleeping);
        }
    }
}
