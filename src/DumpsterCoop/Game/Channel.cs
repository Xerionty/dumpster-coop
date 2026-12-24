using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using DDS.SaveSystem;
using DDS.Streaming;
using HarmonyLib;
using UnityEngine;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// The Twixel channel. There is one, with one camera, so one player streams at a time; that player's PC runs the stream.
    /// Followers, income and equipment belong to everyone. Changes travel as differences, so that two players can change
    /// the channel at the same moment. What the others do, such as a sale, reaches the viewers too.
    /// </summary>
    internal sealed class Channel
    {
        private enum Op : byte { Change, State, Live, Event }
        private const string Camera = "stream";
        private const float InPicture = 15f; // How near a friend digs to be seen by the viewers.

        private struct Step { public uint Seq; public StreamingSave Before, After; }

        private readonly WorldSync sync;
        private readonly List<Step> pending = new List<Step>(); // Guest: told to the host, not yet in its answer.
        private readonly Dictionary<int, uint> heard = new Dictionary<int, uint>(); // Host: the last change of each guest.
        private StreamingSave seen;
        private uint seq;
        private int streamer = -1;
        private bool wasLive;
        private float next;

        private static readonly FieldInfo Battery = AccessTools.Field(typeof(StreamManager), "battery");
        private static readonly Dictionary<string, FieldInfo> Mine = new Dictionary<string, FieldInfo>();
        private static readonly FieldInfo Gear = AccessTools.Field(typeof(StreamManager), "gearOwned");

        internal Channel(WorldSync s) { sync = s; }

        private static WorldSync Live => WorldSync.Current != null && WorldSync.Current.Live ? WorldSync.Current : null;
        private static bool IsLive => StreamManager.Instance != null && StreamManager.Instance.IsLive;

        // ---- the channel as the game saves it. The battery is left out: it changes all the time.

        private static StreamingSave Take() { StreamingSave s = StreamManager.CaptureSave(); s.battery = 1f; s.channelName = s.channelName ?? ""; return s; }
        private static bool Same(StreamingSave a, StreamingSave b) => JsonUtility.ToJson(a) == JsonUtility.ToJson(b);

        /// <summary>Not through the game's loader, which would end a running stream.</summary>
        private static void Put(StreamingSave s)
        {
            if (Same(s, Take())) return;
            StreamManager m = StreamManager.Ensure();
            foreach (string n in new[] { "channelName", "followers", "subscribers", "balance", "totalStreams", "totalSeconds", "bestViewers", "totalEarned", "lastStreamDay", "streamsToday", "firstDonationDone", "emreChatDone", "repMilestoneIdx" })
            {
                if (!Mine.TryGetValue(n, out FieldInfo f)) Mine[n] = f = AccessTools.Field(typeof(StreamManager), n) ?? throw new MissingFieldException("StreamManager", n);
                f.SetValue(m, typeof(StreamingSave).GetField(n).GetValue(s));
            }
            var gear = (bool[])Gear.GetValue(m);
            gear[0] = s.camOwned; gear[1] = s.micOwned; gear[2] = s.powerbankOwned; gear[3] = s.camProOwned; gear[4] = s.cam4kOwned;
        }

        /// <summary>The same change, made to another version of the channel.</summary>
        private static StreamingSave Add(StreamingSave to, StreamingSave before, StreamingSave after)
        {
            var r = JsonUtility.FromJson<StreamingSave>(JsonUtility.ToJson(to));
            r.followers += after.followers - before.followers;
            r.subscribers += after.subscribers - before.subscribers;
            r.balance += after.balance - before.balance;
            r.totalStreams += after.totalStreams - before.totalStreams;
            r.totalSeconds += after.totalSeconds - before.totalSeconds;
            r.totalEarned += after.totalEarned - before.totalEarned;
            r.bestViewers = Math.Max(to.bestViewers, after.bestViewers);
            r.repMilestoneIdx = Math.Max(to.repMilestoneIdx, after.repMilestoneIdx);
            if (after.lastStreamDay > to.lastStreamDay) { r.lastStreamDay = after.lastStreamDay; r.streamsToday = after.streamsToday; }
            else if (after.lastStreamDay == to.lastStreamDay && before.lastStreamDay == after.lastStreamDay) r.streamsToday += after.streamsToday - before.streamsToday;
            if (string.IsNullOrEmpty(to.channelName)) r.channelName = after.channelName ?? "";
            r.firstDonationDone |= after.firstDonationDone; r.emreChatDone |= after.emreChatDone;
            r.camOwned |= after.camOwned; r.micOwned |= after.micOwned; r.powerbankOwned |= after.powerbankOwned;
            r.camProOwned |= after.camProOwned; r.cam4kOwned |= after.cam4kOwned;
            return r;
        }

        internal string Dump() => JsonUtility.ToJson(Take()) + "\nstreamer " + streamer;

        internal void Start() { seen = Take(); if (IsLive) { wasLive = true; streamer = sync.Me; if (sync.IsHost) sync.Claims.Ask(Camera, null); } }

        internal void Tick()
        {
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + 0.2f;
            Check();
            if (IsLive == wasLive) return;
            wasLive = IsLive;
            if (!wasLive) sync.Claims.Release(Camera);
            streamer = wasLive ? sync.Me : -1;
            TellLive(sync.Me, wasLive, -1, -1);
        }

        // ---- followers, income, equipment

        private void Check()
        {
            StreamingSave now = Take();
            if (Same(now, seen)) return;
            StreamingSave before = seen;
            seen = now;
            if (sync.IsHost) { foreach (int id in sync.Session.ReadyGuests()) SendState(id); return; }
            pending.Add(new Step { Seq = ++seq, Before = before, After = now });
            uint n = seq;
            sync.Session.SendGame((byte)Kind.Channel, w => { w.Write((byte)Op.Change); w.Write(n); w.Write(JsonUtility.ToJson(before)); w.Write(JsonUtility.ToJson(now)); });
        }

        private void SendState(int id)
        {
            heard.TryGetValue(id, out uint last);
            sync.Session.SendGameTo(id, (byte)Kind.Channel, w => { w.Write((byte)Op.State); w.Write(last); w.Write(JsonUtility.ToJson(seen)); });
        }

        internal void SendTo(int id)
        {
            Check();
            SendState(id);
            if (streamer >= 0) TellLive(streamer, true, -1, id);
        }

        internal void PlayerLeft(int id)
        {
            heard.Remove(id);
            if (streamer != id) return;
            streamer = -1;
            if (sync.IsHost) TellLive(id, false, id, -1);
        }

        // ---- who is streaming

        private void TellLive(int who, bool on, int except, int only)
        {
            StreamManager m = StreamManager.Instance;
            int earned = !on && who == sync.Me && m != null ? m.EarnedThisStream : 0;
            SendLive(who, on, earned, m == null ? 1f : m.Battery01, except, only);
        }

        private void SendLive(int who, bool on, int earned, float battery, int except, int only)
        {
            Action<BinaryWriter> body = w => { w.Write((byte)Op.Live); w.Write(who); w.Write(on); w.Write(earned); w.Write(battery); };
            if (only >= 0) sync.Session.SendGameTo(only, (byte)Kind.Channel, body); else sync.Session.SendGame((byte)Kind.Channel, body, except);
        }

        private string NameOf(int id) => sync.Session.Remotes.TryGetValue(id, out Net.Remote r) && !string.IsNullOrEmpty(r.Name) ? r.Name : "a friend";

        internal void OnMessage(int from, BinaryReader r)
        {
            switch ((Op)r.ReadByte())
            {
                case Op.Change:
                {
                    if (!sync.IsHost) return;
                    Check();
                    uint n = r.ReadUInt32();
                    var before = JsonUtility.FromJson<StreamingSave>(r.ReadString());
                    var after = JsonUtility.FromJson<StreamingSave>(r.ReadString());
                    heard[from] = n;
                    seen = Add(seen, before, after);
                    Put(seen);
                    foreach (int id in sync.Session.ReadyGuests()) SendState(id);
                    break;
                }
                case Op.State:
                {
                    if (sync.IsHost) return;
                    Check();
                    uint n = r.ReadUInt32();
                    var s = JsonUtility.FromJson<StreamingSave>(r.ReadString());
                    pending.RemoveAll(p => p.Seq <= n);
                    foreach (Step p in pending) s = Add(s, p.Before, p.After);
                    Put(s);
                    seen = Take();
                    break;
                }
                case Op.Live:
                {
                    int who = r.ReadInt32();
                    bool on = r.ReadBoolean();
                    int earned = r.ReadInt32();
                    float battery = Mathf.Clamp01(r.ReadSingle());
                    if (sync.IsHost) { who = from; SendLive(who, on, earned, battery, from, -1); }
                    if (who == sync.Me) return;
                    if (on) { streamer = who; WorldSync.Toast("Co-op: " + NameOf(who) + " is live on Twixel."); return; }
                    if (streamer == who) streamer = -1;
                    if (StreamManager.Instance != null && !IsLive) Battery.SetValue(StreamManager.Instance, battery); // The same camera.
                    WorldSync.Toast("Co-op: " + NameOf(who) + " stopped streaming" + (earned > 0 ? ". Earned $" + earned + ", it is in the Twixel balance." : "."));
                    break;
                }
                case Op.Event:
                {
                    int to = r.ReadInt32(), which = r.ReadByte(), number = r.ReadInt32();
                    string text = r.ReadString();
                    float x = r.ReadSingle(), y = r.ReadSingle(), z = r.ReadSingle();
                    if (sync.IsHost && to != sync.Me) { SendEvent(to, which, number, text, new Vector3(x, y, z), to); return; }
                    if (to != sync.Me || !IsLive || which >= Events.Length) return;
                    if (Events[which] == nameof(StreamEvents.ReportRummage) && (!GameWorld.TryPose(out var me) || (new Vector3(me.X, me.Y, me.Z) - new Vector3(x, y, z)).magnitude > InPicture)) return;
                    MethodInfo m = AccessTools.Method(typeof(StreamEvents), Events[which]);
                    ParameterInfo[] ps = m.GetParameters();
                    var a = new object[ps.Length];
                    for (int i = 0; i < a.Length; i++) a[i] = ps[i].ParameterType == typeof(int) ? number : (object)(text == "" ? null : text);
                    m.Invoke(null, a);
                    break;
                }
            }
        }

        // ---- what the others do

        /// <summary>Things that concern everyone's business. Accidents and calls are the player's own.</summary>
        private static readonly string[] Events =
        {
            nameof(StreamEvents.ReportRummage), nameof(StreamEvents.ReportAuctionWin), nameof(StreamEvents.ReportAuctionLoss), nameof(StreamEvents.ReportScrapSale),
            nameof(StreamEvents.ReportVehicleBought), nameof(StreamEvents.ReportPaint), nameof(StreamEvents.ReportLootStolen), nameof(StreamEvents.ReportMarketSold),
            nameof(StreamEvents.ReportMarketDone), nameof(StreamEvents.ReportStallRented), nameof(StreamEvents.ReportStallSold)
        };

        private void SendEvent(int to, int which, int number, string text, Vector3 at, int only)
        {
            Action<BinaryWriter> body = w => { w.Write((byte)Op.Event); w.Write(to); w.Write((byte)which); w.Write(number); w.Write(text ?? ""); w.Write(at.x); w.Write(at.y); w.Write(at.z); };
            if (only >= 0) sync.Session.SendGameTo(only, (byte)Kind.Channel, body); else sync.Session.SendGame((byte)Kind.Channel, body);
        }

        [HarmonyPatch]
        private static class EventPatch
        {
            private static IEnumerable<MethodBase> TargetMethods() { foreach (string n in Events) yield return AccessTools.Method(typeof(StreamEvents), n); }

            private static void Postfix(MethodBase __originalMethod, object[] __args)
            {
                WorldSync s = Live;
                if (s == null || WorldSync.Applying || s.Channel.streamer < 0 || s.Channel.streamer == s.Me || !GameWorld.TryPose(out var me)) return;
                int number = 0; string text = "";
                foreach (object a in __args) if (a is int i) number = i; else if (a is string t) text = t;
                s.Channel.SendEvent(s.Channel.streamer, Array.IndexOf(Events, __originalMethod.Name), number, text, new Vector3(me.X, me.Y, me.Z), s.IsHost ? s.Channel.streamer : -1);
            }
        }

        // ---- hooks

        [HarmonyPatch(typeof(StreamManager), nameof(StreamManager.StartStream))]
        private static class StartPatch
        {
            private static bool Prefix(StreamManager __instance, ref bool __result, ref string msg)
            {
                WorldSync s = Live;
                if (s == null || !__instance.CanStartStream(out _)) return true; // The game says why not.
                if (s.Channel.streamer < 0 && s.Claims.Ask(Camera, () => Again(s, __instance))) return true;
                msg = s.Channel.streamer >= 0 ? "Co-op: " + s.Channel.NameOf(s.Channel.streamer) + " is using the camera." : "Co-op: one moment...";
                __result = false;
                return false;
            }

            private static void Again(WorldSync s, StreamManager m)
            {
                bool ok = m != null && m.StartStream(out string why) && Say(why);
                if (!ok) s.Claims.Release(Camera);
            }
        }

        private static bool Say(string text) { ScreenToast.Show(text); return true; }

        /// <summary>Two players could cash the same balance.</summary>
        [HarmonyPatch(typeof(StreamManager), nameof(StreamManager.TryWithdraw))]
        private static class CashPatch
        {
            private static bool Prefix(StreamManager __instance, ref bool __result, ref string msg)
            {
                WorldSync s = Live;
                if (s == null || __instance.Balance < 50 || s.Claims.Ask("pay:twixel", () => { if (__instance != null) { __instance.TryWithdraw(out string m); Say(m); } })) return true;
                msg = "Co-op: one moment...";
                __result = false;
                return false;
            }
        }
    }
}
