using System;
using System.Collections.Generic;

namespace DumpsterCoop.Net
{
    /// <summary>For tests: makes another transport as slow and lossy as a poor internet connection.</summary>
    public sealed class LaggyTransport : ITransport
    {
        private sealed class Item { public int Link; public byte[] Data; public bool Reliable; public double Due; }

        private readonly ITransport net;
        private readonly Func<double> clock;
        private readonly Random rnd = new Random(1);
        private readonly List<Item> waiting = new List<Item>();
        private readonly Dictionary<int, double> last = new Dictionary<int, double>();

        /// <summary>One way delay in ms, extra random delay in ms, and the part of unreliable messages that is lost (0 to 1).</summary>
        public double Delay, Jitter, Loss;
        public int Dropped { get; private set; }

        public LaggyTransport(ITransport net, Func<double> secondsNow) { this.net = net; clock = secondsNow; }

        public void Send(int link, byte[] message, bool reliable) => Put(link, message, reliable);
        public int Backlog(int link) => net.Backlog(link);
        public void Close(int link) => Put(link, null, true);

        private void Put(int link, byte[] data, bool reliable)
        {
            if (!reliable && rnd.NextDouble() < Loss) { Dropped++; return; }
            double due = clock() + (Delay + rnd.NextDouble() * Jitter) / 1000.0;
            if (reliable)
            {
                // Reliable messages stay in order. The others may overtake each other, like on Steam.
                if (last.TryGetValue(link, out double before) && before > due) due = before;
                last[link] = due;
            }
            waiting.Add(new Item { Link = link, Data = data, Reliable = reliable, Due = due });
            Flush();
        }

        private void Flush()
        {
            double now = clock();
            for (int i = 0; i < waiting.Count; i++)
            {
                Item m = waiting[i];
                if (m.Due > now) continue;
                waiting.RemoveAt(i--);
                if (m.Data == null) net.Close(m.Link); else net.Send(m.Link, m.Data, m.Reliable);
            }
        }

        public bool TryNext(out LinkEvent e) { Flush(); return net.TryNext(out e); }
        public void Dispose() => net.Dispose();
    }
}
