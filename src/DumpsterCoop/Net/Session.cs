using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DumpsterCoop.Net
{
    /// <summary>What the session needs from the game. Kept free of Unity types so it can be tested without the game.</summary>
    public interface IWorld
    {
        /// <summary>True when the host's world is loaded and safe to capture.</summary>
        bool CanCapture { get; }
        string Capture();
        void Load(string json);
    }

    public enum Phase { Off, Connecting, WaitingForWorld, LoadingWorld, Playing, Ended }

    public sealed class Remote
    {
        public int Id;
        public string Name;
        public Pose Pose;
        public bool HasPose;
    }

    /// <summary>One co-op session. The host has id 0 and passes poses between guests.</summary>
    public sealed class Session : IDisposable
    {
        private sealed class Guest
        {
            public int Link, Id;
            public string Name;
            public bool WorldSent, Ready;
        }

        private readonly ITransport net;
        private readonly IWorld world;
        private readonly string mod, game, name;
        private readonly int maxPlayers;
        private readonly Dictionary<int, Guest> guests = new Dictionary<int, Guest>();
        private readonly HashSet<int> strangers = new HashSet<int>();
        private readonly Dictionary<int, Remote> remotes = new Dictionary<int, Remote>();
        private int hostLink = -1, nextId = 1;
        private uint seq;

        public bool IsHost { get; }
        public Phase Phase { get; private set; }
        public int LocalId { get; private set; }
        public string EndReason { get; private set; } = "";
        public IReadOnlyDictionary<int, Remote> Remotes => remotes;
        public event Action<string> Log;
        /// <summary>Shared game state. The number is the sender's player id. On the host it is checked, never taken from the message.</summary>
        public event Action<int, byte, BinaryReader> GameMessage;
        public event Action<int> PlayerReady, PlayerLeft;

        public Session(bool host, ITransport net, IWorld world, string mod, string game, string name, int maxPlayers = 4)
        {
            IsHost = host; this.net = net; this.world = world;
            this.mod = mod; this.game = game; this.name = Clean(name); this.maxPlayers = maxPlayers;
            LocalId = host ? 0 : -1;
            Phase = host ? Phase.Playing : Phase.Connecting;
        }

        public static string Clean(string s)
        {
            var b = new StringBuilder();
            foreach (char c in s ?? "") if (!char.IsControl(c) && c != '<' && c != '>' && b.Length < 32) b.Append(c);
            return b.Length == 0 ? "Player" : b.ToString();
        }

        public void Tick()
        {
            while (Phase != Phase.Ended && net.TryNext(out var e))
            {
                if (e.Kind == LinkEventKind.Connected) OnConnected(e.Link);
                else if (e.Kind == LinkEventKind.Closed) OnClosed(e.Link, e.Why);
                else
                {
                    try { using (var r = new BinaryReader(new MemoryStream(e.Data), Encoding.UTF8)) OnMessage(e.Link, r); }
                    catch (Exception x) when (x is IOException || x is InvalidDataException || x is ArgumentException || x is FormatException)
                    {
                        Say("bad message on link " + e.Link + ": " + x);
                        if (IsHost) net.Send(e.Link, Wire.Refuse("The host could not read a message from you: " + x.Message), true);
                        net.Close(e.Link);
                        OnClosed(e.Link);
                    }
                }
            }
            if (IsHost && Phase == Phase.Playing) SendWorlds();
        }

        private void SendWorlds()
        {
            byte[] packet = null;
            foreach (var g in guests.Values)
            {
                if (g.WorldSent) continue;
                if (packet == null)
                {
                    if (!world.CanCapture) return;
                    packet = Wire.World(world.Capture());
                }
                net.Send(g.Link, packet, true);
                g.WorldSent = true;
                Say("sent world to " + g.Name + " (" + packet.Length / 1024 + " KB)");
            }
        }

        private void OnConnected(int link)
        {
            if (IsHost) { strangers.Add(link); return; }
            hostLink = link;
            net.Send(link, Wire.Hello(mod, game, name), true);
        }

        private void OnClosed(int link, string why = null)
        {
            if (!IsHost) { if (link == hostLink) End(string.IsNullOrEmpty(why) ? "The host closed the session." : why); return; }
            strangers.Remove(link);
            if (!guests.TryGetValue(link, out var g)) return;
            guests.Remove(link);
            remotes.Remove(g.Id);
            foreach (var o in guests.Values) if (o.Ready) net.Send(o.Link, Wire.Left(g.Id), true);
            Say(g.Name + " left");
            if (g.Ready) PlayerLeft?.Invoke(g.Id);
        }

        private void OnMessage(int link, BinaryReader r)
        {
            var m = (Msg)r.ReadByte();
            if (IsHost) HostMessage(link, m, r); else GuestMessage(m, r);
        }

        private void HostMessage(int link, Msg m, BinaryReader r)
        {
            if (strangers.Contains(link))
            {
                if (m != Msg.Hello) throw new InvalidDataException("expected hello");
                int proto = r.ReadInt32();
                if (proto != Wire.Protocol) { Refuse(link, "Different mod version."); return; }
                string theirMod = r.ReadString(), theirGame = r.ReadString(), theirName = Clean(r.ReadString());
                if (theirMod != mod) { Refuse(link, "Different mod version: host has " + mod + ", you have " + Clean(theirMod) + "."); return; }
                if (theirGame != game) { Refuse(link, "Different game version. Update the game on both PCs."); return; }
                if (guests.Count + 1 >= maxPlayers) { Refuse(link, "The session is full."); return; }
                strangers.Remove(link);
                var g = new Guest { Link = link, Id = nextId++, Name = theirName };
                guests[link] = g;
                net.Send(link, Wire.Welcome(g.Id, name), true);
                Say(g.Name + " joined as " + g.Id);
                return;
            }
            if (!guests.TryGetValue(link, out var from)) return;
            if (m == Msg.Ready)
            {
                if (!from.WorldSent || from.Ready) throw new InvalidDataException("unexpected ready");
                from.Ready = true;
                Say(from.Name + " is in the world");
                try { PlayerReady?.Invoke(from.Id); }
                catch (Exception x) { Say("could not tell " + from.Name + " everything: " + x); } // Not the new player's fault: do not put them out.
            }
            else if (m == Msg.Pose)
            {
                if (!from.Ready) return;
                r.ReadInt32(); r.ReadString(); // The host decides who sent it, not the message.
                var p = Wire.ReadPose(r);
                if (!Accept(from.Id, from.Name, p)) return;
                foreach (var o in guests.Values)
                    if (o.Ready && o.Id != from.Id) net.Send(o.Link, Wire.PoseOf(from.Id, from.Name, p), false);
            }
            else if (m == Msg.Game) { if (from.Ready) Deliver(from.Id, r); }
            else throw new InvalidDataException("unexpected " + m);
        }

        private void Deliver(int from, BinaryReader r)
        {
            byte kind = r.ReadByte();
            try { GameMessage?.Invoke(from, kind, r); }
            catch (Exception x) { Say("could not apply message " + kind + " from " + from + ": " + x); } // One bad update must not end the session.
        }

        private void Refuse(int link, string why)
        {
            strangers.Remove(link);
            net.Send(link, Wire.Refuse(why), true);
            net.Close(link);
            Say("refused a player: " + why);
        }

        private void GuestMessage(Msg m, BinaryReader r)
        {
            switch (m)
            {
                case Msg.Welcome:
                    LocalId = r.ReadInt32();
                    Say("joined " + Clean(r.ReadString()) + " as " + LocalId);
                    Phase = Phase.WaitingForWorld;
                    break;
                case Msg.Refuse: End(r.ReadString()); break;
                case Msg.World:
                    if (Phase != Phase.WaitingForWorld) throw new InvalidDataException("unexpected world");
                    string json = Wire.ReadWorld(r);
                    Phase = Phase.LoadingWorld;
                    Say("received world (" + json.Length / 1024 + " KB of text)");
                    world.Load(json);
                    break;
                case Msg.Pose:
                    int id = r.ReadInt32();
                    string who = Clean(r.ReadString());
                    if (id != LocalId) Accept(id, who, Wire.ReadPose(r));
                    break;
                case Msg.Game: if (Phase == Phase.Playing) Deliver(0, r); break;
                case Msg.Left: remotes.Remove(r.ReadInt32()); break;
                default: throw new InvalidDataException("unexpected " + m);
            }
        }

        private bool Accept(int id, string who, Pose p)
        {
            if (!p.IsFinite) return false;
            if (!remotes.TryGetValue(id, out var o)) remotes[id] = o = new Remote { Id = id, Name = who };
            else if (o.HasPose && (int)(p.Seq - o.Pose.Seq) <= 0) return false; // Old or repeated.
            o.Pose = p; o.HasPose = true;
            return true;
        }

        /// <summary>Guest: call once the host's world has finished loading.</summary>
        public void WorldLoaded()
        {
            if (IsHost || Phase != Phase.LoadingWorld) return;
            Phase = Phase.Playing;
            net.Send(hostLink, Wire.Ready(), true);
        }

        public void SendPose(Pose p)
        {
            if (Phase != Phase.Playing) return;
            p.Seq = ++seq;
            var data = Wire.PoseOf(LocalId, name, p);
            if (!IsHost) { net.Send(hostLink, data, false); return; }
            foreach (var g in guests.Values) if (g.Ready) net.Send(g.Link, data, false);
        }

        /// <summary>Guest: to the host. Host: to every player in the world, except one if given.</summary>
        public void SendGame(byte kind, Action<BinaryWriter> body, int except = -1)
        {
            if (Phase != Phase.Playing) return;
            byte[] data = Wire.Game(kind, body);
            if (!IsHost) { net.Send(hostLink, data, true); return; }
            foreach (var g in guests.Values) if (g.Ready && g.Id != except) net.Send(g.Link, data, true);
        }

        /// <summary>Host: to one player.</summary>
        public void SendGameTo(int id, byte kind, Action<BinaryWriter> body)
        {
            foreach (var g in guests.Values) if (g.Ready && g.Id == id) net.Send(g.Link, Wire.Game(kind, body), true);
        }

        /// <summary>Host: for news that is replaced ten times a second. May get lost or arrive out of order.</summary>
        public void SendFast(int id, byte kind, Action<BinaryWriter> body)
        {
            foreach (var g in guests.Values) if (g.Ready && g.Id == id) net.Send(g.Link, Wire.Game(kind, body), false);
        }

        /// <summary>Bytes still on their way to a player. For a guest that is always the host.</summary>
        public int Backlog(int id)
        {
            if (!IsHost) return net.Backlog(hostLink);
            foreach (var g in guests.Values) if (g.Id == id) return net.Backlog(g.Link);
            return 0;
        }

        public IEnumerable<int> ReadyGuests()
        {
            foreach (var g in guests.Values) if (g.Ready) yield return g.Id;
        }

        public void End(string why)
        {
            if (Phase == Phase.Ended) return;
            Phase = Phase.Ended; EndReason = why;
            remotes.Clear(); guests.Clear();
            net.Dispose();
            Say("session ended: " + why);
        }

        private void Say(string s) => Log?.Invoke(s);
        public void Dispose() => End("Left the session.");
    }
}
