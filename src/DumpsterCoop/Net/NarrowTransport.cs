using System;
using System.Collections.Generic;

namespace DumpsterCoop.Net
{
    /// <summary>For tests: takes only so much at a time, like Steam, which holds 512 KB and sends about 256 KB per second.</summary>
    public sealed class NarrowTransport : ITransport
    {
        private sealed class Pipe { public Outbox Out; public Chunks.Joiner In = new Chunks.Joiner(); public double Held, At; }

        public const double Room = 512 * 1024, PerSecond = 256 * 1024;
        private readonly ITransport net;
        private readonly Func<double> clock;
        private readonly Dictionary<int, Pipe> pipes = new Dictionary<int, Pipe>();

        /// <summary>Do what 1.3.0 did: what is refused is gone.</summary>
        public bool Forget;
        /// <summary>Bytes that are always taken by something else, as in a bigger world.</summary>
        public double Load;
        public int Refused { get; private set; }
        public int Biggest { get; private set; }
        public int BiggestKind { get; private set; }
        public long Total { get; private set; }
        public int Waiting { get { int n = 0; foreach (Pipe p in pipes.Values) n += p.Out.Waiting; return n; } }

        public NarrowTransport(ITransport net, Func<double> secondsNow) { this.net = net; clock = secondsNow; }

        private Pipe Of(int link)
        {
            if (pipes.TryGetValue(link, out Pipe p)) return p;
            pipes[link] = p = new Pipe { At = clock() };
            p.Out = new Outbox(part =>
            {
                double now = clock();
                p.Held = Math.Max(0, p.Held - (now - p.At) * PerSecond); p.At = now;
                if (p.Held + Load + part.Length > Room) { Refused++; return Forget ? SendResult.Failed : SendResult.Full; }
                p.Held += part.Length;
                net.Send(link, part, true);
                return SendResult.Sent;
            });
            return p;
        }

        public void Send(int link, byte[] m, bool reliable)
        {
            Total += m.Length;
            if (m.Length > Biggest) { Biggest = m.Length; BiggestKind = m[0] == (byte)Msg.Game ? m[1] : -m[0]; }
            if (reliable || m.Length > 1000) foreach (byte[] part in Chunks.Split(m)) Of(link).Out.Add(part);
            else net.Send(link, Chunks.Alone(m), false);
        }

        public bool TryNext(out LinkEvent e)
        {
            foreach (Pipe p in pipes.Values) p.Out.Flush();
            while (net.TryNext(out e))
            {
                if (e.Kind != LinkEventKind.Data) return true;
                byte[] whole;
                try { whole = Of(e.Link).In.Add(e.Data); }
                catch (System.IO.InvalidDataException) { net.Close(e.Link); e = new LinkEvent { Kind = LinkEventKind.Closed, Link = e.Link, Why = "bad part" }; return true; }
                if (whole != null) { e.Data = whole; return true; }
            }
            return false;
        }

        public int Backlog(int link)
        {
            Pipe p = Of(link);
            return (int)Math.Max(0, p.Held - (clock() - p.At) * PerSecond) + p.Out.Bytes;
        }

        public void Close(int link) => net.Close(link);
        public void Dispose() => net.Dispose();
    }
}
