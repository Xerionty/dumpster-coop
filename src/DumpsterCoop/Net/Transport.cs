using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace DumpsterCoop.Net
{
    public enum LinkEventKind { Connected, Data, Closed }

    public struct LinkEvent
    {
        public LinkEventKind Kind;
        public int Link;
        public byte[] Data;
        /// <summary>For Closed: why, if known.</summary>
        public string Why;
    }

    /// <summary>Moves whole messages between players. Events are read on the caller's thread.</summary>
    public interface ITransport : IDisposable
    {
        bool TryNext(out LinkEvent e);
        void Send(int link, byte[] message, bool reliable);
        void Close(int link);
        /// <summary>Bytes for this player that have not arrived yet, as far as known.</summary>
        int Backlog(int link);
    }

    /// <summary>Localhost transport for tests. Always reliable. Steam replaces it for real play.</summary>
    public sealed class TcpTransport : ITransport
    {
        public const int MaxMessage = 64 * 1024 * 1024;
        public int Backlog(int link) => 0;

        private sealed class Conn
        {
            public int Id;
            public TcpClient Client;
            public BlockingCollection<byte[]> Out = new BlockingCollection<byte[]>();
            public int Closed;
        }

        private readonly ConcurrentQueue<LinkEvent> events = new ConcurrentQueue<LinkEvent>();
        private readonly ConcurrentDictionary<int, Conn> conns = new ConcurrentDictionary<int, Conn>();
        private TcpListener listener;
        private int nextId;
        private volatile bool disposed;

        public int Port { get; private set; }

        public static TcpTransport Host(int port)
        {
            var t = new TcpTransport { listener = new TcpListener(IPAddress.Loopback, port) };
            t.listener.Start();
            t.Port = ((IPEndPoint)t.listener.LocalEndpoint).Port;
            Run("coop-accept", t.AcceptLoop);
            return t;
        }

        public static TcpTransport Join(int port)
        {
            var t = new TcpTransport { Port = port };
            var c = new TcpClient();
            c.Connect(IPAddress.Loopback, port);
            t.Add(c);
            return t;
        }

        private static void Run(string name, ThreadStart body)
        {
            new Thread(body) { IsBackground = true, Name = name }.Start();
        }

        private void AcceptLoop()
        {
            while (!disposed)
            {
                try { Add(listener.AcceptTcpClient()); }
                catch (Exception) { if (disposed) return; Thread.Sleep(50); }
            }
        }

        private void Add(TcpClient client)
        {
            client.NoDelay = true;
            var c = new Conn { Id = Interlocked.Increment(ref nextId), Client = client };
            conns[c.Id] = c;
            events.Enqueue(new LinkEvent { Kind = LinkEventKind.Connected, Link = c.Id });
            Run("coop-read-" + c.Id, () => ReadLoop(c));
            Run("coop-write-" + c.Id, () => WriteLoop(c));
        }

        private void ReadLoop(Conn c)
        {
            try
            {
                var s = c.Client.GetStream();
                var head = new byte[4];
                while (true)
                {
                    ReadExact(s, head, 4);
                    int n = BitConverter.ToInt32(head, 0);
                    if (n < 1 || n > MaxMessage) break;
                    var data = new byte[n];
                    ReadExact(s, data, n);
                    events.Enqueue(new LinkEvent { Kind = LinkEventKind.Data, Link = c.Id, Data = data });
                }
            }
            catch (Exception) { }
            Drop(c);
        }

        private static void ReadExact(Stream s, byte[] b, int n)
        {
            int at = 0;
            while (at < n)
            {
                int got = s.Read(b, at, n - at);
                if (got <= 0) throw new EndOfStreamException();
                at += got;
            }
        }

        private void WriteLoop(Conn c)
        {
            try
            {
                var s = c.Client.GetStream();
                foreach (var m in c.Out.GetConsumingEnumerable())
                {
                    s.Write(BitConverter.GetBytes(m.Length), 0, 4);
                    s.Write(m, 0, m.Length);
                }
            }
            catch (Exception) { }
            // Reached after CompleteAdding, once everything queued was sent.
            Drop(c);
        }

        private void Drop(Conn c)
        {
            if (Interlocked.Exchange(ref c.Closed, 1) != 0) return;
            conns.TryRemove(c.Id, out _);
            try { c.Out.CompleteAdding(); } catch (Exception) { }
            try { c.Client.Close(); } catch (Exception) { }
            events.Enqueue(new LinkEvent { Kind = LinkEventKind.Closed, Link = c.Id });
        }

        public bool TryNext(out LinkEvent e) => events.TryDequeue(out e);

        public void Send(int link, byte[] message, bool reliable)
        {
            if (!conns.TryGetValue(link, out var c)) return;
            try { c.Out.Add(message); } catch (InvalidOperationException) { }
        }

        public void Close(int link)
        {
            if (!conns.TryGetValue(link, out var c)) return;
            try { c.Out.CompleteAdding(); } catch (Exception) { }
        }

        public void Dispose()
        {
            disposed = true;
            try { listener?.Stop(); } catch (Exception) { }
            foreach (var c in new List<Conn>(conns.Values)) Drop(c);
        }
    }
}
