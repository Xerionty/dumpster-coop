using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using HarmonyLib;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// Texts for players with another language. The game makes sentences from a key and a table per language. The host
    /// remembers which key a sentence came from and sends that; the friend's game makes the sentence again from its own table.
    /// What did not come from the table, such as " (2 / 5)", is sent as it is.
    /// </summary>
    internal static class Words
    {
        private const char Open = '\u0001', Close = '\u0002', Arg = '\u0003';
        private const int Many = 3000;
        private sealed class Source { public string Key; public object[] Args; }

        // Two boxes: when the first is full it becomes the second, so that old sentences are forgotten.
        private static Dictionary<string, Source> now = new Dictionary<string, Source>(), before = new Dictionary<string, Source>();

        private static bool Wanted { get { WorldSync s = WorldSync.Current; return s != null && s.IsHost && s.Live; } }

        private static void Remember(string text, string key, object[] args)
        {
            if (string.IsNullOrEmpty(text) || text.Length < 2 || string.IsNullOrEmpty(key)) return;
            if (args == null && now.TryGetValue(text, out Source s) && s.Key == key) return;
            if (now.Count >= Many) { before = now; now = new Dictionary<string, Source>(); }
            now[text] = new Source { Key = key, Args = args };
        }

        private static readonly Dictionary<string, string> kept = new Dictionary<string, string>();

        /// <summary>For texts that are looked at again and again: the answer stays the same, also when the source was forgotten.</summary>
        internal static string PackKept(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (kept.TryGetValue(text, out string p)) return p;
            if (kept.Count > 200) kept.Clear();
            return kept[text] = Pack(text, 0);
        }

        internal static string Pack(string text) => Pack(text, 0);

        private static string Pack(string text, int depth)
        {
            if (string.IsNullOrEmpty(text) || depth > 3) return text ?? "";
            var o = new StringBuilder();
            for (int at = 0; at < text.Length;)
            {
                Source best = null; int length = 0;
                foreach (var box in new[] { now, before })
                    foreach (var kv in box)
                        if (kv.Key.Length > length && kv.Key.Length <= text.Length - at && (kv.Key.Length > 3 || kv.Key.Length == text.Length) && string.CompareOrdinal(text, at, kv.Key, 0, kv.Key.Length) == 0) { best = kv.Value; length = kv.Key.Length; }
                if (best == null)
                {
                    // Go on at the next word: a sentence never starts in the middle of one.
                    int next = at + 1;
                    while (next < text.Length && !(char.IsLetterOrDigit(text[next]) && !char.IsLetterOrDigit(text[next - 1]))) next++;
                    o.Append(text, at, next - at); at = next;
                    continue;
                }
                o.Append(Open).Append(best.Key);
                if (best.Args != null)
                    foreach (object a in best.Args)
                    {
                        o.Append(Arg);
                        if (a is int || a is long || a is short || a is byte) o.Append('i').Append(Convert.ToInt64(a).ToString(CultureInfo.InvariantCulture));
                        else if (a is float || a is double) o.Append('f').Append(Convert.ToDouble(a).ToString("R", CultureInfo.InvariantCulture));
                        else o.Append('s').Append(Pack(Convert.ToString(a, CultureInfo.InvariantCulture), depth + 1));
                    }
                o.Append(Close);
                at += length;
            }
            return o.ToString();
        }

        internal static string Unpack(string packed)
        {
            if (string.IsNullOrEmpty(packed) || packed.IndexOf(Open) < 0) return packed ?? "";
            int at = 0;
            return Read(packed, ref at, 0);
        }

        /// <summary>Reads until the end, or until the sentence around it goes on.</summary>
        private static string Read(string p, ref int at, int depth)
        {
            var o = new StringBuilder();
            while (at < p.Length && p[at] != Close && p[at] != Arg)
            {
                if (p[at] != Open || depth > 4) { o.Append(p[at++]); continue; }
                at++;
                int from = at;
                while (at < p.Length && p[at] != Close && p[at] != Arg) at++;
                string key = p.Substring(from, at - from);
                var args = new List<object>();
                while (at < p.Length && p[at] == Arg)
                {
                    char kind = ++at < p.Length ? p[at++] : 's';
                    string v = Read(p, ref at, depth + 1);
                    if (kind == 'i' && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out long i)) args.Add(i);
                    else if (kind == 'f' && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double f)) args.Add(f);
                    else args.Add(v);
                }
                if (at < p.Length) at++; // Close
                o.Append(args.Count == 0 ? Loc.T(key) : Loc.F(key, args.ToArray()));
            }
            return o.ToString();
        }

        [HarmonyPatch(typeof(Loc), nameof(Loc.T))]
        private static class OnePatch { private static void Postfix(string tr, string __result) { if (Wanted) Remember(__result, tr, null); } }

        [HarmonyPatch(typeof(Loc), nameof(Loc.F))]
        private static class FilledPatch { private static void Postfix(string trTemplate, object[] args, string __result) { if (Wanted && args != null && args.Length > 0) Remember(__result, trTemplate, (object[])args.Clone()); } }
    }
}
