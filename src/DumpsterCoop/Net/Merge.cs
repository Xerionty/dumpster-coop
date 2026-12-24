using System;
using System.Collections.Generic;
using System.Globalization;

namespace DumpsterCoop.Net
{
    /// <summary>
    /// Combines two changes made at the same moment. "old" is what both players started from,
    /// "mine" is this player's change, "host" is what the host has now.
    /// </summary>
    public static class Merge
    {
        /// <summary>Names both players may add or remove.</summary>
        public static List<string> Set(List<string> old, List<string> mine, List<string> host)
        {
            var o = new HashSet<string>(old); var m = new HashSet<string>(mine); var r = new HashSet<string>(host);
            foreach (string x in mine) if (!o.Contains(x)) r.Add(x);
            foreach (string x in old) if (!m.Contains(x)) r.Remove(x);
            var l = new List<string>(r);
            l.Sort(string.CompareOrdinal);
            return l;
        }

        /// <summary>One value. "add": it counts something, so both changes count, also when they are equal. Otherwise the higher number stays.</summary>
        public static string Value(string old, string mine, string host, bool add = false)
        {
            if (add && Int(old, out int x) && Int(mine, out int y) && Int(host, out int z)) return (z + y - x).ToString(CultureInfo.InvariantCulture);
            if (mine == old || mine == host) return host;
            if (host == old) return mine;
            if (Int(mine, out int m) && Int(host, out int h)) return m > h ? mine : host;
            return host;
        }

        /// <summary>A number whose bits are separate places, such as where furniture stands. Both changes stay.</summary>
        public static string Bits(string old, string mine, string host) =>
            Int(old, out int o) && Int(mine, out int m) && Int(host, out int h) ? ((h | (m & ~o)) & ~(o & ~m)).ToString(CultureInfo.InvariantCulture) : Value(old, mine, host);

        private static bool Int(string s, out int i) { i = 0; return string.IsNullOrEmpty(s) || int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out i); }

        /// <summary>The game's quest record: 27 fields separated by ":", then "name=number" pairs separated by ",".</summary>
        public static string Quests(string old, string mine, string host, Func<string, bool> counts, int fields = 27, Func<string, bool> bits = null)
        {
            string[] o = (old ?? "").Split(new[] { ':' }, fields + 1), m = (mine ?? "").Split(new[] { ':' }, fields + 1), h = (host ?? "").Split(new[] { ':' }, fields + 1);
            if (o.Length <= fields || m.Length <= fields || h.Length <= fields) return Value(old, mine, host);
            for (int i = 0; i < fields; i++)
            {
                // These are quest steps and flags. Two players finishing the same step must not count as two steps.
                if (m[i] == o[i]) continue;
                if (h[i] == o[i] || Int(m[i], out int a) && Int(h[i], out int b) && a > b) h[i] = m[i];
            }
            Dictionary<string, string> po = Pairs(o[fields]), pm = Pairs(m[fields]), ph = Pairs(h[fields]);
            var names = new SortedSet<string>(po.Keys, StringComparer.Ordinal);
            names.UnionWith(pm.Keys); names.UnionWith(ph.Keys);
            var l = new List<string>();
            foreach (string n in names)
            {
                string v = bits != null && bits(n) ? Bits(Get(po, n), Get(pm, n), Get(ph, n)) : Value(Get(po, n), Get(pm, n), Get(ph, n), counts(n));
                if (v != "" && v != "0") l.Add(n + "=" + v);
            }
            h[fields] = string.Join(",", l);
            return string.Join(":", h);
        }

        /// <summary>The quest record with some entries taken from another record instead. Entries that belong to one player are not shared.</summary>
        public static string Own(string record, string from, Func<string, bool> own, int fields = 27)
        {
            string[] r = (record ?? "").Split(new[] { ':' }, fields + 1), f = (from ?? "").Split(new[] { ':' }, fields + 1);
            if (r.Length <= fields) return record;
            var l = new List<string>();
            foreach (string p in r[fields].Split(',')) if (p != "" && !own(p.Split('=')[0])) l.Add(p);
            if (f.Length > fields) foreach (string p in f[fields].Split(',')) if (p != "" && own(p.Split('=')[0])) l.Add(p);
            r[fields] = string.Join(",", l);
            return string.Join(":", r);
        }

        private static string Get(Dictionary<string, string> d, string k) => d.TryGetValue(k, out string v) ? v : "";

        private static Dictionary<string, string> Pairs(string s)
        {
            var d = new Dictionary<string, string>();
            foreach (string p in s.Split(','))
            {
                int i = p.IndexOf('=');
                if (i > 0) d[p.Substring(0, i)] = p.Substring(i + 1);
            }
            return d;
        }
    }
}
