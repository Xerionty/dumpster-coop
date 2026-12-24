using System;
using System.Collections.Generic;
using System.IO;

namespace DumpsterCoop.Net
{
    /// <summary>Steam limits the size of one message. Splits larger ones and puts them back together.</summary>
    public static class Chunks
    {
        public const int Size = 256 * 1024;
        private const byte Last = 0, More = 1, Single = 2;

        /// <summary>For a message sent outside the ordered stream. It may arrive between the parts of another one.</summary>
        public static byte[] Alone(byte[] m)
        {
            var p = new byte[m.Length + 1];
            p[0] = Single;
            Buffer.BlockCopy(m, 0, p, 1, m.Length);
            return p;
        }

        public static IEnumerable<byte[]> Split(byte[] m)
        {
            int at = 0;
            do
            {
                int n = Math.Min(Size, m.Length - at);
                var p = new byte[n + 1];
                p[0] = at + n < m.Length ? More : Last;
                Buffer.BlockCopy(m, at, p, 1, n);
                at += n;
                yield return p;
            } while (at < m.Length);
        }

        public sealed class Joiner
        {
            private MemoryStream part;

            /// <summary>Returns a complete message, or null if more parts must come. Throws on nonsense.</summary>
            public byte[] Add(byte[] p)
            {
                if (p.Length < 2 || p[0] > Single) throw new InvalidDataException("bad part");
                if (p[0] == Single || part == null && p[0] == Last)
                {
                    var whole = new byte[p.Length - 1];
                    Buffer.BlockCopy(p, 1, whole, 0, whole.Length);
                    return whole;
                }
                if (part == null) part = new MemoryStream();
                if (part.Length + p.Length > TcpTransport.MaxMessage) throw new InvalidDataException("message too large");
                part.Write(p, 1, p.Length - 1);
                if (p[0] == More) return null;
                byte[] done = part.ToArray();
                part = null;
                return done;
            }
        }
    }
}
