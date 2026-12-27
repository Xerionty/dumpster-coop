using System;
using System.Collections.Generic;

namespace DumpsterCoop.Net
{
    public enum SendResult { Sent, Full, Failed }

    /// <summary>
    /// Steam takes only so much at a time and refuses the rest. What it refuses waits here, in order, until there is room.
    /// Without this a big world loses parts of what a new player has to know.
    /// </summary>
    public sealed class Outbox
    {
        private readonly Queue<byte[]> waiting = new Queue<byte[]>();
        private readonly Func<byte[], SendResult> send;

        public int Waiting => waiting.Count;
        public int Bytes { get { int n = 0; foreach (byte[] p in waiting) n += p.Length; return n; } }
        public Outbox(Func<byte[], SendResult> send) { this.send = send; }

        public void Add(byte[] part) { waiting.Enqueue(part); Flush(); }

        public void Flush()
        {
            while (waiting.Count > 0 && send(waiting.Peek()) != SendResult.Full) waiting.Dequeue();
        }
    }
}
