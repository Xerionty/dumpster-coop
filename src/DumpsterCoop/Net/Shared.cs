using System.Collections.Generic;

namespace DumpsterCoop.Net
{
    /// <summary>
    /// A guest's view of the shared wallet. Changes show at once and are sent to the host as differences.
    /// The balance shown is the host's last balance plus every change the host has not confirmed yet,
    /// so money is never lost or created, whatever the delay.
    /// </summary>
    public sealed class GuestWallet
    {
        private struct Change { public uint Seq; public int Cash, Card; }
        private readonly List<Change> open = new List<Change>();
        private int hostCash, hostCard;
        private uint seq;

        public int Cash { get { int s = hostCash; foreach (var c in open) s += c.Cash; return s; } }
        public int Card { get { int s = hostCard; foreach (var c in open) s += c.Card; return s; } }
        public int Unconfirmed => open.Count;

        public uint Add(int cash, int card)
        {
            open.Add(new Change { Seq = ++seq, Cash = cash, Card = card });
            return seq;
        }

        public void FromHost(int cash, int card, uint confirmed)
        {
            hostCash = cash; hostCard = card;
            open.RemoveAll(c => (int)(c.Seq - confirmed) <= 0);
        }
    }

    /// <summary>Host side: who is using what. A lock may have a time limit, in seconds.</summary>
    public sealed class LockTable
    {
        private struct Lock { public int Owner; public double Until; }
        private readonly Dictionary<string, Lock> held = new Dictionary<string, Lock>();

        public int Count => held.Count;

        public bool Acquire(string key, int who, double now, double seconds)
        {
            if (held.TryGetValue(key, out var l) && l.Owner != who && l.Until > now) return false;
            held[key] = new Lock { Owner = who, Until = now + seconds };
            return true;
        }

        /// <summary>Somebody else than "who" has this now.</summary>
        public bool TakenFrom(string key, int who, double now) => held.TryGetValue(key, out var l) && l.Owner != who && l.Until > now;

        public void Release(string key, int who)
        {
            if (held.TryGetValue(key, out var l) && l.Owner == who) held.Remove(key);
        }

        public void ReleaseAll(int who)
        {
            var keys = new List<string>();
            foreach (var kv in held) if (kv.Value.Owner == who) keys.Add(kv.Key);
            foreach (string k in keys) held.Remove(k);
        }
    }
}
