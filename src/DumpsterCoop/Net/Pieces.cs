using System;
using System.Collections.Generic;

namespace DumpsterCoop.Net
{
    public struct Piece { public string Name; public int Total, At; public byte[] Data; }

    /// <summary>Big files, sent a little at a time and only when the line is quiet, so that everything else goes first.</summary>
    public sealed class PieceSender
    {
        public const int Size = 16 * 1024, Quiet = 48 * 1024;
        private sealed class Job { public string Name; public byte[] Data; public int At; }
        private readonly Dictionary<int, List<Job>> jobs = new Dictionary<int, List<Job>>();

        public int Waiting { get { int n = 0; foreach (var l in jobs.Values) n += l.Count; return n; } }
        public bool Has(int to, string name) => jobs.TryGetValue(to, out var l) && l.Exists(j => j.Name == name);
        public void Forget(int to) => jobs.Remove(to);

        public void Add(int to, string name, byte[] data)
        {
            if (data.Length == 0 || Has(to, name)) return;
            if (!jobs.TryGetValue(to, out var l)) jobs[to] = l = new List<Job>();
            l.Add(new Job { Name = name, Data = data });
        }

        /// <summary>At most one piece for each player.</summary>
        public void Tick(Func<int, int> backlog, Action<int, Piece> send)
        {
            foreach (int to in new List<int>(jobs.Keys))
            {
                if (backlog(to) > Quiet) continue;
                Job j = jobs[to][0];
                var part = new byte[Math.Min(Size, j.Data.Length - j.At)];
                Buffer.BlockCopy(j.Data, j.At, part, 0, part.Length);
                send(to, new Piece { Name = j.Name, Total = j.Data.Length, At = j.At, Data = part });
                j.At += part.Length;
                if (j.At < j.Data.Length) continue;
                jobs[to].RemoveAt(0);
                if (jobs[to].Count == 0) jobs.Remove(to);
            }
        }
    }

    /// <summary>Puts the pieces together again. Each sender has one file on its way at a time.</summary>
    public sealed class PieceReceiver
    {
        private sealed class Part { public string Name; public byte[] Data; public int At; }
        private readonly Dictionary<int, Part> parts = new Dictionary<int, Part>();

        public void Forget(int from) => parts.Remove(from);

        /// <summary>The whole file with its last piece, otherwise null. What does not fit is dropped.</summary>
        public byte[] Add(int from, Piece p, int most)
        {
            if (p.Data == null || p.Data.Length == 0 || p.Total <= 0 || p.Total > most) return null;
            if (p.At == 0) parts[from] = new Part { Name = p.Name, Data = new byte[p.Total] };
            if (!parts.TryGetValue(from, out Part x)) return null;
            if (x.Name != p.Name || x.At != p.At || x.Data.Length != p.Total || p.Data.Length > p.Total - p.At) { parts.Remove(from); return null; }
            Buffer.BlockCopy(p.Data, 0, x.Data, x.At, p.Data.Length);
            x.At += p.Data.Length;
            if (x.At < p.Total) return null;
            parts.Remove(from);
            return x.Data;
        }
    }
}
