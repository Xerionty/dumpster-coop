using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace DumpsterCoop.Net
{
    public enum Msg : byte { Hello = 1, Welcome = 2, Refuse = 3, World = 4, Ready = 5, Pose = 6, Left = 7, Game = 8 }

    public struct Pose
    {
        public uint Seq;
        public float X, Y, Z, Yaw, Pitch, Speed;
        public bool Crouch, Driving;

        public bool IsFinite => Ok(X) && Ok(Y) && Ok(Z) && Ok(Yaw) && Ok(Pitch) && Ok(Speed);
        private static bool Ok(float f) => !float.IsNaN(f) && !float.IsInfinity(f) && Math.Abs(f) < 1e6f;
    }

    public static class Wire
    {
        public const int Protocol = 16;
        public const int MaxWorldBytes = 128 * 1024 * 1024;

        private static byte[] Build(Msg m, Action<BinaryWriter> body)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write((byte)m);
                body(w);
                w.Flush();
                return ms.ToArray();
            }
        }

        public static byte[] Hello(string mod, string game, string name) =>
            Build(Msg.Hello, w => { w.Write(Protocol); w.Write(mod); w.Write(game); w.Write(name); });
        public static byte[] Welcome(int you, string hostName) =>
            Build(Msg.Welcome, w => { w.Write(you); w.Write(hostName); });
        public static byte[] Refuse(string why) => Build(Msg.Refuse, w => w.Write(why));
        public static byte[] Ready() => Build(Msg.Ready, w => { });
        public static byte[] Left(int id) => Build(Msg.Left, w => w.Write(id));

        public static byte[] Game(byte kind, Action<BinaryWriter> body) => Build(Msg.Game, w => { w.Write(kind); body(w); });

        public static byte[] World(string json)
        {
            var raw = Encoding.UTF8.GetBytes(json);
            using (var ms = new MemoryStream())
            {
                using (var z = new GZipStream(ms, CompressionLevel.Fastest, true)) z.Write(raw, 0, raw.Length);
                return Build(Msg.World, w => { w.Write((int)ms.Length); w.Write(ms.ToArray()); });
            }
        }

        public static string ReadWorld(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > r.BaseStream.Length - r.BaseStream.Position) throw new InvalidDataException("world length");
            using (var z = new GZipStream(new MemoryStream(r.ReadBytes(n)), CompressionMode.Decompress))
            using (var o = new MemoryStream())
            {
                var buf = new byte[81920];
                int got;
                while ((got = z.Read(buf, 0, buf.Length)) > 0)
                {
                    if (o.Length + got > MaxWorldBytes) throw new InvalidDataException("world too large");
                    o.Write(buf, 0, got);
                }
                return Encoding.UTF8.GetString(o.GetBuffer(), 0, (int)o.Length);
            }
        }

        public static byte[] PoseOf(int id, string name, Pose p) => Build(Msg.Pose, w =>
        {
            w.Write(id); w.Write(name); w.Write(p.Seq);
            w.Write(p.X); w.Write(p.Y); w.Write(p.Z); w.Write(p.Yaw); w.Write(p.Pitch); w.Write(p.Speed); w.Write(p.Crouch); w.Write(p.Driving);
        });

        public static Pose ReadPose(BinaryReader r) => new Pose
        {
            Seq = r.ReadUInt32(), X = r.ReadSingle(), Y = r.ReadSingle(), Z = r.ReadSingle(),
            Yaw = r.ReadSingle(), Pitch = r.ReadSingle(), Speed = r.ReadSingle(), Crouch = r.ReadBoolean(), Driving = r.ReadBoolean()
        };
    }
}
