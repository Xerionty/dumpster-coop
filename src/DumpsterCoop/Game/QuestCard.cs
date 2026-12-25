using System.Collections.Generic;
using System.IO;
using DDS.Progression;
using HarmonyLib;

namespace DumpsterCoop.Game
{
    /// <summary>Guests see the host's quest card. The host says which texts, each player reads them in their own language.</summary>
    internal static class QuestCard
    {
        private enum What : byte { Show, Done, Text, Complete, Clear }

        private static string chapter, title, sentChapter, sentTitle;           // Host: what the card shows now, for players who join later.
        private static readonly List<string> steps = new List<string>(), sent = new List<string>(); // As shown here, and as others get them.
        private static readonly List<bool> done = new List<bool>();
        internal static string Shown { get; private set; } = ""; // For the tests.

        private static WorldSync Host => WorldSync.Current != null && WorldSync.Current.IsHost && WorldSync.Current.Live ? WorldSync.Current : null;

        private static void Send(What what, int index, bool yes, string a, string b, IList<string> list, int only = -1)
        {
            WorldSync s = Host;
            if (s == null) return;
            var copy = list == null ? new List<string>() : new List<string>(list);
            void Body(BinaryWriter w)
            {
                w.Write((byte)what); w.Write(index); w.Write(yes); w.Write(a ?? ""); w.Write(b ?? ""); w.Write(copy.Count);
                foreach (string x in copy) w.Write(x ?? "");
            }
            if (only >= 0) s.Session.SendGameTo(only, (byte)Kind.Quest, Body); else s.Session.SendGame((byte)Kind.Quest, Body);
        }

        internal static void SendTo(int id)
        {
            if (chapter == null) return;
            Send(What.Show, 0, false, sentChapter, sentTitle, sent, id);
            for (int i = 0; i < done.Count; i++) if (done[i]) Send(What.Done, i, true, "", "", null, id);
        }

        internal static void OnState(BinaryReader r)
        {
            var what = (What)r.ReadByte();
            int index = r.ReadInt32();
            bool yes = r.ReadBoolean();
            string a = r.ReadString(), b = r.ReadString();
            int n = r.ReadInt32();
            var list = new List<string>();
            for (int i = 0; i < n && i < 50; i++) list.Add(Words.Unpack(r.ReadString()));
            a = Words.Unpack(a); b = Words.Unpack(b);
            QuestHud hud = QuestHud.Get();
            if (hud == null) return;
            switch (what)
            {
                case What.Show: hud.ShowQuest(a, b, list); break;
                case What.Done: hud.SetStepDone(index, yes); break;
                case What.Text: hud.SetStepText(index, a); break;
                case What.Complete: hud.CompleteQuest(a); break;
                default: hud.Clear(); break;
            }
        }

        internal static void Reset() { chapter = title = null; steps.Clear(); sent.Clear(); done.Clear(); Shown = ""; }

        /// <summary>A guest's own copy of the quests would fight over the same card.</summary>
        private static bool Mine() => !WorldSync.IsGuest || WorldSync.Applying;

        private static void Note() => Shown = chapter + " | " + title + " | " + string.Join(", ", steps) + " | " + string.Join(" ", done);

        [HarmonyPatch(typeof(QuestHud), nameof(QuestHud.ShowQuest))]
        private static class ShowPatch
        {
            private static bool Prefix(string chapterLabel, string title, IList<string> steps)
            {
                if (!Mine()) return false;
                chapter = chapterLabel; QuestCard.title = title;
                QuestCard.steps.Clear(); QuestCard.steps.AddRange(steps);
                done.Clear(); foreach (string _ in steps) done.Add(false);
                Note();
                sentChapter = Words.Pack(chapterLabel); sentTitle = Words.Pack(title); sent.Clear(); foreach (string x in steps) sent.Add(Words.Pack(x));
                Send(What.Show, 0, false, sentChapter, sentTitle, sent);
                return true;
            }
        }

        [HarmonyPatch(typeof(QuestHud), nameof(QuestHud.SetStepDone))]
        private static class DonePatch
        {
            private static bool Prefix(int index, bool isDone)
            {
                if (!Mine()) return false;
                if (index >= 0 && index < done.Count && done[index] != isDone) { done[index] = isDone; Note(); Send(What.Done, index, isDone, "", "", null); }
                return true;
            }
        }

        [HarmonyPatch(typeof(QuestHud), nameof(QuestHud.SetStepText))]
        private static class TextPatch
        {
            private static bool Prefix(int index, string text)
            {
                if (!Mine()) return false;
                if (index >= 0 && index < steps.Count && steps[index] != text) { steps[index] = text; Note(); string t = Words.Pack(text); if (index < sent.Count) sent[index] = t; Send(What.Text, index, false, t, "", null); }
                return true;
            }
        }

        [HarmonyPatch(typeof(QuestHud), nameof(QuestHud.CompleteQuest))]
        private static class CompletePatch
        {
            private static bool Prefix(string message)
            {
                if (!Mine()) return false;
                Send(What.Complete, 0, false, Words.Pack(message), "", null);
                Reset();
                return true;
            }
        }

        [HarmonyPatch(typeof(QuestHud), nameof(QuestHud.Clear))]
        private static class ClearPatch
        {
            private static bool Prefix()
            {
                if (!Mine()) return false;
                if (chapter != null) Send(What.Clear, 0, false, "", "", null);
                Reset();
                return true;
            }
        }
    }
}
