using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using DDS.Platform;
using DumpsterCoop.Net;
using Steamworks;
using UnityEngine;

namespace DumpsterCoop.Game
{
    /// <summary>Steam lobby for finding each other, Steam's relay network for the data. Uses the game's own Steam connection.</summary>
    internal sealed class SteamTransport : ITransport
    {
        private const int Channel = 71;
        private const int Reliable = 8, Unreliable = 0;

        private sealed class Peer
        {
            public int Link;
            public CSteamID Id;
            public Chunks.Joiner Reliable = new Chunks.Joiner();
            public Outbox Out;
            public float CloseAt = -1f;
        }

        private readonly bool host;
        private readonly CSteamID lobby;
        private readonly Queue<LinkEvent> events = new Queue<LinkEvent>();
        private readonly Dictionary<ulong, Peer> peers = new Dictionary<ulong, Peer>();
        private readonly HashSet<ulong> blocked = new HashSet<ulong>();
        private readonly IntPtr[] inbox = new IntPtr[32];
        private readonly Callback<SteamNetworkingMessagesSessionRequest_t> onRequest;
        private readonly Callback<SteamNetworkingMessagesSessionFailed_t> onFailed;
        private readonly Callback<LobbyChatUpdate_t> onMember;
        private int nextLink;
        private bool disposed;

        internal CSteamID Lobby => lobby;

        internal SteamTransport(bool host, CSteamID lobby)
        {
            this.host = host;
            this.lobby = lobby;
            onRequest = Callback<SteamNetworkingMessagesSessionRequest_t>.Create(Request);
            onFailed = Callback<SteamNetworkingMessagesSessionFailed_t>.Create(f =>
            {
                Plugin.Out.LogWarning("Steam lost the connection: " + f.m_info.m_eState + ", reason " + f.m_info.m_eEndReason + " " + f.m_info.m_szEndDebug);
                Gone(f.m_info.m_identityRemote.GetSteamID(), "The Steam connection was lost (" + f.m_info.m_eEndReason + ").");
            });
            onMember = Callback<LobbyChatUpdate_t>.Create(u =>
            {
                if (u.m_ulSteamIDLobby != lobby.m_SteamID) return;
                var state = (EChatMemberStateChange)u.m_rgfChatMemberStateChange;
                if ((state & EChatMemberStateChange.k_EChatMemberStateChangeEntered) == 0) { blocked.Remove(u.m_ulSteamIDUserChanged); Gone(new CSteamID(u.m_ulSteamIDUserChanged)); }
            });
            if (!host) Connect(SteamMatchmaking.GetLobbyOwner(lobby));
        }

        private bool InLobby(CSteamID id)
        {
            int n = SteamMatchmaking.GetNumLobbyMembers(lobby);
            for (int i = 0; i < n; i++) if (SteamMatchmaking.GetLobbyMemberByIndex(lobby, i) == id) return true;
            return false;
        }

        private bool Welcome(CSteamID id) => host ? InLobby(id) && !blocked.Contains(id.m_SteamID) : peers.ContainsKey(id.m_SteamID);

        private void Request(SteamNetworkingMessagesSessionRequest_t r)
        {
            // Only people in our lobby may connect.
            if (!Welcome(r.m_identityRemote.GetSteamID())) return;
            var who = r.m_identityRemote;
            SteamNetworkingMessages.AcceptSessionWithUser(ref who);
        }

        private Peer Connect(CSteamID id)
        {
            var p = new Peer { Link = ++nextLink, Id = id };
            p.Out = new Outbox(part => Hand(p, part, true));
            peers[id.m_SteamID] = p;
            events.Enqueue(new LinkEvent { Kind = LinkEventKind.Connected, Link = p.Link });
            return p;
        }

        private void Gone(CSteamID id, string why = null)
        {
            if (!peers.TryGetValue(id.m_SteamID, out Peer p)) return;
            peers.Remove(id.m_SteamID);
            var who = Identity(id);
            SteamNetworkingMessages.CloseSessionWithUser(ref who);
            events.Enqueue(new LinkEvent { Kind = LinkEventKind.Closed, Link = p.Link, Why = why });
        }

        private static SteamNetworkingIdentity Identity(CSteamID id)
        {
            var i = new SteamNetworkingIdentity();
            i.SetSteamID(id);
            return i;
        }

        private void Receive()
        {
            int n;
            while ((n = SteamNetworkingMessages.ReceiveMessagesOnChannel(Channel, inbox, inbox.Length)) > 0)
                for (int i = 0; i < n; i++)
                {
                    SteamNetworkingMessage_t m = SteamNetworkingMessage_t.FromIntPtr(inbox[i]);
                    CSteamID from = m.m_identityPeer.GetSteamID();
                    var data = new byte[m.m_cbSize];
                    if (m.m_cbSize > 0) Marshal.Copy(m.m_pData, data, 0, m.m_cbSize);
                    SteamNetworkingMessage_t.Release(inbox[i]);
                    if (!Welcome(from)) continue;
                    if (!peers.TryGetValue(from.m_SteamID, out Peer p)) p = Connect(from);
                    if (p.CloseAt >= 0f) continue;
                    try
                    {
                        byte[] whole = p.Reliable.Add(data);
                        if (whole != null) events.Enqueue(new LinkEvent { Kind = LinkEventKind.Data, Link = p.Link, Data = whole });
                    }
                    catch (System.IO.InvalidDataException x) { Plugin.Out.LogWarning("bad data from a player: " + x.Message); blocked.Add(from.m_SteamID); Gone(from); }
                }
        }

        public bool TryNext(out LinkEvent e)
        {
            e = default;
            if (disposed) return false;
            if (events.Count == 0)
            {
                Receive();
                foreach (Peer p in peers.Values) p.Out.Flush();
                Peer late = null;
                foreach (Peer p in peers.Values) if (p.CloseAt >= 0f && Time.unscaledTime > p.CloseAt) late = p;
                if (late != null) Gone(late.Id);
            }
            if (events.Count == 0) return false;
            e = events.Dequeue();
            return true;
        }

        public void Send(int link, byte[] message, bool reliable)
        {
            foreach (Peer p in peers.Values)
            {
                if (p.Link != link) continue;
                // A split message must arrive completely and in order.
                if (reliable || message.Length > 1000) foreach (byte[] part in Chunks.Split(message)) p.Out.Add(part);
                else Hand(p, Chunks.Alone(message), false);
                return;
            }
        }

        public int Backlog(int link)
        {
            foreach (Peer p in peers.Values)
            {
                if (p.Link != link) continue;
                var who = Identity(p.Id);
                SteamNetworkingMessages.GetSessionConnectionInfo(ref who, out _, out SteamNetConnectionRealTimeStatus_t now);
                return p.Out.Bytes + now.m_cbPendingReliable + now.m_cbSentUnackedReliable;
            }
            return 0;
        }

        private static SendResult Hand(Peer p, byte[] part, bool safe)
        {
            var who = Identity(p.Id);
            GCHandle pin = GCHandle.Alloc(part, GCHandleType.Pinned);
            try
            {
                EResult r = SteamNetworkingMessages.SendMessageToUser(ref who, pin.AddrOfPinnedObject(), (uint)part.Length, safe ? Reliable : Unreliable, Channel);
                if (r == EResult.k_EResultOK) return SendResult.Sent;
                if (r == EResult.k_EResultLimitExceeded) return SendResult.Full;
                if (safe) Plugin.Out.LogWarning("Steam could not send: " + r);
                return SendResult.Failed;
            }
            finally { pin.Free(); }
        }

        public void Close(int link)
        {
            // Leave time for the last message, such as the reason for a refusal.
            foreach (Peer p in peers.Values) if (p.Link == link) { p.CloseAt = Time.unscaledTime + 2f; blocked.Add(p.Id.m_SteamID); }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            foreach (Peer p in new List<Peer>(peers.Values)) Gone(p.Id);
            onRequest.Dispose(); onFailed.Dispose(); onMember.Dispose();
            SteamMatchmaking.LeaveLobby(lobby);
        }
    }

    /// <summary>Creating, joining and inviting.</summary>
    internal sealed class SteamLobby
    {
        private const string Mark = "dumpstercoop";
        private readonly Driver driver;
        private readonly CallResult<LobbyCreated_t> created = new CallResult<LobbyCreated_t>();
        private readonly CallResult<LobbyEnter_t> entered = new CallResult<LobbyEnter_t>();
        private Callback<GameLobbyJoinRequested_t> asked;
        private SteamTransport net;
        private bool checkedStart;
        private float busySince = -100f;

        internal string Message = "";
        internal bool Busy => Time.unscaledTime - busySince < 15f;
        internal bool Ready => SteamBoot.Ready;
        internal bool HasLobby => net != null && driver.Session != null && driver.Session.IsHost && driver.Session.Phase == Phase.Playing;

        internal SteamLobby(Driver d) { driver = d; }

        internal void Tick()
        {
            if (!Ready || asked != null) return;
            asked = Callback<GameLobbyJoinRequested_t>.Create(r => Join(r.m_steamIDLobby)); // "Join Game" or an accepted invite.
            if (checkedStart) return;
            checkedStart = true;
            // Steam starts the game with this when a friend accepts an invite while the game is closed.
            string[] a = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < a.Length; i++)
                if (a[i] == "+connect_lobby" && ulong.TryParse(a[i + 1], out ulong id)) Join(new CSteamID(id));
        }

        internal void Host(int players)
        {
            if (!Ready) { Message = "Steam is not running."; return; }
            if (!GameWorld.InGame || GuestWorld.Active) { Message = "Load your own world first."; return; }
            busySince = Time.unscaledTime;
            Message = "Opening your world...";
            created.Set(SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, players), (r, failed) =>
            {
                busySince = -100f;
                if (failed || r.m_eResult != EResult.k_EResultOK) { Message = "Steam could not create a lobby."; return; }
                var lobby = new CSteamID(r.m_ulSteamIDLobby);
                if (!GameWorld.InGame || GuestWorld.Active) { SteamMatchmaking.LeaveLobby(lobby); return; }
                SteamMatchmaking.SetLobbyData(lobby, Mark, Plugin.Version);
                Message = "";
                net = new SteamTransport(true, lobby);
                driver.Begin(true, net, SteamFriends.GetPersonaName());
            });
        }

        internal void Join(CSteamID lobby)
        {
            if (!Ready || Busy) return;
            driver.Leave();
            busySince = Time.unscaledTime;
            Message = "Joining...";
            entered.Set(SteamMatchmaking.JoinLobby(lobby), (r, failed) =>
            {
                busySince = -100f;
                if (failed || r.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess) { Message = "Could not join. The session may be full or closed."; return; }
                if (SteamMatchmaking.GetLobbyData(lobby, Mark) == "") { SteamMatchmaking.LeaveLobby(lobby); Message = "That is not a Dumpster Co-op session."; return; }
                Message = "";
                net = new SteamTransport(false, lobby);
                driver.Begin(false, net, SteamFriends.GetPersonaName());
            });
        }

        internal void Invite()
        {
            if (!HasLobby) return;
            if (!SteamUtils.IsOverlayEnabled()) { Message = "The Steam overlay is off. Ask your friend to right-click you in Steam and choose Join Game."; return; }
            SteamFriends.ActivateGameOverlayInviteDialog(net.Lobby);
        }
    }
}
