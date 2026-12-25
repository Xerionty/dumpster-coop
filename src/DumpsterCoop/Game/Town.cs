using System;
using System.Collections.Generic;
using System.IO;
using DDS.Vehicles;
using DumpsterCoop.Net;
using HarmonyLib;
using UnityEngine;
using Car = TrafikSistemi.Arac;
using Ped = YayaSistemi.Yaya;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// The same traffic, traffic lights and townspeople for everyone. The host runs them, around every player instead of
    /// only its own; guests run nothing and show what the host tells, ten times a second. The game picks models and colours
    /// at random when it makes its stock of cars and people, so guests make that stock again from the host's seed.
    /// </summary>
    internal sealed class Town
    {
        private enum Op : byte { Setup, Cars, People, Horn, Hit }
        private const float Rate = 0.1f, Behind = 0.16f, CarRange = 430f, PedRange = 190f, Step = 0.02f;
        private const float OneGroup = 130f; // Players closer than this share the cars and people around them.

        private struct State { public float X, Y, Z, Yaw, Speed, Steer, Rate; public byte Anim; }
        private sealed class Shown { public byte Life; public float T0, T1; public State A, B; public bool Fresh; }
        private struct Someone { public Vector3 At; public float Yaw; public bool Walking, Local; public int Group; }

        private readonly WorldSync sync;
        private readonly Dictionary<int, Shown> cars = new Dictionary<int, Shown>(), people = new Dictionary<int, Shown>();
        private uint sent, carSeq, pedSeq;
        private float next, offset = float.NaN;
        private bool ready;               // Guest: has the host's stock.
        private float lastHit;

        // ---- the game's own systems

        private static readonly AccessTools.FieldRef<TrafikSistemi, List<Car>> CarsOf = AccessTools.FieldRefAccess<TrafikSistemi, List<Car>>("araclar");
        private static readonly AccessTools.FieldRef<TrafikSistemi, List<TrafikSistemi.Kavsak>> Crossings = AccessTools.FieldRefAccess<TrafikSistemi, List<TrafikSistemi.Kavsak>>("kavsaklar");
        private static readonly AccessTools.FieldRef<TrafikSistemi, List<Material>> Paints = AccessTools.FieldRefAccess<TrafikSistemi, List<Material>>("aracMat");
        private static readonly AccessTools.FieldRef<TrafikSistemi, List<Car>> Heard = AccessTools.FieldRefAccess<TrafikSistemi, List<Car>>("sesArac");
        private static readonly AccessTools.FieldRef<TrafikSistemi, List<VehicleEnterExit>> Watched = AccessTools.FieldRefAccess<TrafikSistemi, List<VehicleEnterExit>>("oyuncuAraclari");
        private static readonly AccessTools.FieldRef<TrafikSistemi, Vector3> CarCentre = AccessTools.FieldRefAccess<TrafikSistemi, Vector3>("oyuncuPoz");
        private static readonly AccessTools.FieldRef<TrafikSistemi, bool> Dark = AccessTools.FieldRefAccess<TrafikSistemi, bool>("gece");
        private static readonly AccessTools.FieldRef<TrafikSistemi, float> NextLight = AccessTools.FieldRefAccess<TrafikSistemi, float>("sonrakiIsik");
        private static readonly Action<TrafikSistemi> MakeCars = Call<Action<TrafikSistemi>>(typeof(TrafikSistemi), "HavuzKur");
        private static readonly Action<TrafikSistemi> ManageCars = Call<Action<TrafikSistemi>>(typeof(TrafikSistemi), "Yonet");
        private static readonly Action<TrafikSistemi> CheckNight = Call<Action<TrafikSistemi>>(typeof(TrafikSistemi), "GeceGunduz");
        private static readonly Action<TrafikSistemi, float> FollowPlayer = Call<Action<TrafikSistemi, float>>(typeof(TrafikSistemi), "OyuncuyuIzle");
        private static readonly Action<TrafikSistemi, float> RunLights = Call<Action<TrafikSistemi, float>>(typeof(TrafikSistemi), "IsiklariIlerlet");
        private static readonly Action<TrafikSistemi, float> RunSound = Call<Action<TrafikSistemi, float>>(typeof(TrafikSistemi), "SesGuncelle");
        private static readonly Action<TrafikSistemi, Car, float> PlaceCar = Call<Action<TrafikSistemi, Car, float>>(typeof(TrafikSistemi), "Yerlestir");
        private static readonly Action<TrafikSistemi, Car> LetGo = Call<Action<TrafikSistemi, Car>>(typeof(TrafikSistemi), "Birak");
        private static readonly Action<TrafikSistemi, Car> Honk = Call<Action<TrafikSistemi, Car>>(typeof(TrafikSistemi), "KornaCal");

        private static readonly AccessTools.FieldRef<YayaSistemi, List<Ped>> PedsOf = AccessTools.FieldRefAccess<YayaSistemi, List<Ped>>("yayalar");
        private static readonly AccessTools.FieldRef<YayaSistemi, List<int>> Looks = AccessTools.FieldRefAccess<YayaSistemi, List<int>>("sokakKar");
        private static readonly AccessTools.FieldRef<YayaSistemi, int> Made = AccessTools.FieldRefAccess<YayaSistemi, int>("kurulan");
        private static readonly AccessTools.FieldRef<YayaSistemi, int> Wanted = AccessTools.FieldRefAccess<YayaSistemi, int>("havuzBoy");
        private static readonly AccessTools.FieldRef<YayaSistemi, YayaAgi> Net = AccessTools.FieldRefAccess<YayaSistemi, YayaAgi>("ag");
        private static readonly AccessTools.FieldRef<YayaSistemi, Vector3> PedCentre = AccessTools.FieldRefAccess<YayaSistemi, Vector3>("oyuncuPoz");
        private static readonly AccessTools.FieldRef<YayaSistemi, bool> OnFoot = AccessTools.FieldRefAccess<YayaSistemi, bool>("oyuncuYaya");
        private static readonly Action<YayaSistemi> MakePed = Call<Action<YayaSistemi>>(typeof(YayaSistemi), "HavuzIlerlet");
        private static readonly Action<YayaSistemi> ManagePeds = Call<Action<YayaSistemi>>(typeof(YayaSistemi), "Yonet");
        private static readonly Action<YayaSistemi, Ped, string, float> Play = Call<Action<YayaSistemi, Ped, string, float>>(typeof(YayaSistemi), "Oynat");
        private static readonly Action<YayaSistemi, Ped, Vector3, Vector3, float, float> KnockOver = Call<Action<YayaSistemi, Ped, Vector3, Vector3, float, float>>(typeof(YayaSistemi), "Carp");
        private static readonly Action<YayaSistemi, Ped, Vector3, Vector3, float> JumpAside = Call<Action<YayaSistemi, Ped, Vector3, Vector3, float>>(typeof(YayaSistemi), "AractanKac");

        private static T Call<T>(Type t, string name) where T : Delegate => AccessTools.MethodDelegate<T>(AccessTools.Method(t, name), null, false);

        // How the stock of this world was made.
        private static readonly int[] carSeed = new int[2];
        private static int pedSeed;
        private static readonly byte[] lives = new byte[256]; // Counts up each time a person of the stock is used again.
        private static bool managing;

        internal Town(WorldSync s) { sync = s; }

        private static Town Host { get { WorldSync s = WorldSync.Current; return s != null && s.Live && s.IsHost && s.Session.Remotes.Count > 0 ? s.Town : null; } }

        // ---- host

        private readonly List<Someone> players = new List<Someone>();
        private readonly List<Vector3> groups = new List<Vector3>();
        private int playersAt = -1;

        /// <summary>Where everyone is, at most once a frame. Players near each other form one group.</summary>
        private List<Someone> Players()
        {
            if (playersAt == Time.frameCount) return players;
            playersAt = Time.frameCount;
            players.Clear(); groups.Clear();
            VehicleEnterExit mine = VehicleEnterExit.Active;
            Vector3 here = mine != null ? TrafikSistemi.Govde(mine).tr.position : GameWorld.Player.transform.position;
            players.Add(new Someone { At = here, Walking = mine == null, Local = true, Yaw = GameWorld.Player.transform.eulerAngles.y });
            foreach (Remote r in sync.Session.Remotes.Values)
            {
                if (!r.HasPose) continue;
                if (!r.Pose.Driving || !sync.Vehicles.PlaceOf(r.Id, out Vector3 at)) at = new Vector3(r.Pose.X, r.Pose.Y, r.Pose.Z);
                players.Add(new Someone { At = at, Walking = !r.Pose.Driving, Yaw = r.Pose.Yaw });
            }
            for (int i = 0; i < players.Count; i++)
            {
                Someone p = players[i];
                p.Group = groups.FindIndex(g => Flat(g, p.At) < OneGroup);
                if (p.Group < 0) { p.Group = groups.Count; groups.Add(p.At); }
                players[i] = p;
            }
            return players;
        }

        private static float Flat(Vector3 a, Vector3 b) { float x = a.x - b.x, z = a.z - b.z; return Mathf.Sqrt(x * x + z * z); }

        private Someone Nearest(Vector3 p)
        {
            Someone best = default; float d = float.MaxValue;
            foreach (Someone s in Players()) { float n = Flat(s.At, p); if (n < d) { d = n; best = s; } }
            return best;
        }

        /// <summary>The game's own rules for how many there are and where they appear, once for each group of players.</summary>
        private void PerGroup<T>(List<T> all, Func<T, bool> active, Func<T, Vector3> at, Action<Vector3> manage)
        {
            Players();
            var full = all.ToArray();
            try
            {
                for (int g = 0; g < groups.Count; g++)
                {
                    all.Clear();
                    foreach (T x in full) if (!active(x) || Nearest(at(x)).Group == g) all.Add(x);
                    manage(groups[g]);
                }
            }
            finally { all.Clear(); all.AddRange(full); }
        }

        private void Manage(TrafikSistemi t)
        {
            List<Car> all = CarsOf(t);
            Vector3 centre = CarCentre(t);
            int day = TrafikSistemi.GunduzArac, night = TrafikSistemi.GeceArac;
            managing = true;
            try
            {
                Players();
                TrafikSistemi.GunduzArac = Mathf.Min(day, (all.Count - 6) / groups.Count);
                TrafikSistemi.GeceArac = Mathf.Min(night, TrafikSistemi.GunduzArac);
                PerGroup(all, c => c.aktif, c => c.poz, p => { CarCentre(t) = p; ManageCars(t); });
            }
            finally { managing = false; TrafikSistemi.GunduzArac = day; TrafikSistemi.GeceArac = night; CarCentre(t) = centre; }
            foreach (Car c in all)
            {
                if (c.yoksay != null && !c.yoksay.aktif) c.yoksay = null;
                if (c.engelArac != null && !c.engelArac.aktif) c.engelArac = null;
            }
        }

        private void Manage(YayaSistemi y)
        {
            List<Ped> all = PedsOf(y);
            Vector3 centre = PedCentre(y);
            int day = YayaSistemi.GunduzYaya, night = YayaSistemi.GeceYaya;
            managing = true;
            try
            {
                Players();
                YayaSistemi.GunduzYaya = Mathf.Min(day, Mathf.Max(1, (all.Count - 4) / groups.Count));
                YayaSistemi.GeceYaya = Mathf.Min(night, YayaSistemi.GunduzYaya);
                PerGroup(all, p => p.aktif, p => p.poz, p => { PedCentre(y) = p; ManagePeds(y); });
            }
            finally { managing = false; YayaSistemi.GunduzYaya = day; YayaSistemi.GeceYaya = night; PedCentre(y) = centre; }
        }

        /// <summary>Whether a friend may be looking at this spot. Nothing should appear or vanish there.</summary>
        private bool FriendSees(Vector3 p, float near)
        {
            foreach (Someone s in Players())
            {
                if (s.Local) continue;
                float d = Flat(s.At, p);
                if (d < near) return true;
                if (d < 460f && Mathf.Abs(Mathf.DeltaAngle(s.Yaw, Mathf.Atan2(p.x - s.At.x, p.z - s.At.z) * Mathf.Rad2Deg)) < 65f) return true;
            }
            return false;
        }

        /// <summary>Friends on foot and at the wheel, for the cars to brake for.</summary>
        private void AddFriends()
        {
            foreach (Someone s in Players())
                if (!s.Local && s.Walking) TrafikSistemi.DisEngeller.Add(new TrafikSistemi.DisEngel { p = s.At, r = 0.55f });
            foreach (var d in sync.Vehicles.DrivenElsewhere())
            {
                TrafikSistemi.OyuncuGovde b = TrafikSistemi.Govde(d.Key);
                Vector3 mid = b.tr.TransformPoint(b.merkez), f = b.tr.forward;
                for (int i = -1; i <= 1; i++) TrafikSistemi.DisEngeller.Add(new TrafikSistemi.DisEngel { p = mid + f * (i * (b.yarimBoy - b.yarimEn)), hiz = d.Value, r = b.yarimEn + 0.05f });
            }
        }

        /// <summary>The game lets people jump aside for the car of the player at this PC. The same for cars that friends drive.</summary>
        private void PeopleMindFriends(YayaSistemi y)
        {
            foreach (var d in sync.Vehicles.DrivenElsewhere())
            {
                Vector3 v = d.Value; v.y = 0f;
                float speed = v.magnitude;
                if (speed < 2.55f) continue;
                TrafikSistemi.OyuncuGovde b = TrafikSistemi.Govde(d.Key);
                Vector3 at = b.tr.TransformPoint(b.merkez), f = v / speed, side = new Vector3(f.z, 0f, -f.x);
                foreach (Ped p in PedsOf(y))
                {
                    if (!p.aktif || p.durum == 5) continue;
                    float x = p.poz.x - at.x, z = p.poz.z - at.z, ahead = x * f.x + z * f.z, beside = x * side.x + z * side.z;
                    if (YayaSistemi.CarpmaAcik && ahead > -b.yarimBoy - 0.2f && ahead < b.yarimBoy + 0.35f && Mathf.Abs(beside) < b.yarimEn + 0.22f) KnockOver(y, p, f, side, speed, beside);
                    else if (p.durum != 4 || p.kacKalan <= 0f) JumpAside(y, p, at, v, b.yarimEn);
                }
            }
        }

        internal void SendTo(int id)
        {
            if (TrafikSistemi.Ornek == null || YayaSistemi.Ornek == null) return;
            // A second stock, for friends who are somewhere else.
            if (carSeed[1] == 0) MakeCars(TrafikSistemi.Ornek);
            Wanted(YayaSistemi.Ornek) = 2 * (Mathf.Max(YayaSistemi.GunduzYaya, YayaSistemi.GeceYaya) + 4);
            sync.Session.SendGameTo(id, (byte)Kind.Town, w => { w.Write((byte)Op.Setup); w.Write(carSeed[0]); w.Write(carSeed[1]); w.Write(pedSeed); w.Write(Wanted(YayaSistemi.Ornek)); });
        }

        internal void Tick()
        {
            if (!sync.IsHost || Time.unscaledTime < next || TrafikSistemi.Ornek == null || YayaSistemi.Ornek == null) return;
            next = Time.unscaledTime + Rate;
            sent++;
            foreach (int id in sync.Session.ReadyGuests())
            {
                if (!sync.LastPlace(id, out Vector3 at)) continue;
                if (sync.Vehicles.PlaceOf(id, out Vector3 car)) at = car;
                SendCars(id, at);
                SendPeople(id, at);
            }
        }

        private static short Pack(float v) => (short)Mathf.Clamp(Mathf.RoundToInt(v / Step), short.MinValue, short.MaxValue);
        private static ushort Turn(float degrees) => (ushort)Mathf.RoundToInt(Mathf.Repeat(degrees, 360f) * (65535f / 360f));

        private void Head(BinaryWriter w, Op op, Vector3 at) { w.Write((byte)op); w.Write(sent); w.Write(Time.unscaledTime); w.Write(at.x); w.Write(at.y); w.Write(at.z); }

        private void SendCars(int id, Vector3 at)
        {
            TrafikSistemi t = TrafikSistemi.Ornek;
            List<Car> all = CarsOf(t);
            var near = new List<int>();
            for (int i = 0; i < all.Count && i < 255; i++) if (all[i].aktif && Flat(all[i].poz, at) < CarRange) near.Add(i);
            sync.Session.SendFast(id, (byte)Kind.Town, w =>
            {
                Head(w, Op.Cars, at);
                w.Write((byte)near.Count);
                foreach (int i in near)
                {
                    Car c = all[i];
                    w.Write((byte)i); w.Write((byte)c.id); w.Write(Pack(c.poz.x - at.x)); w.Write(Pack(c.poz.z - at.z)); w.Write(Turn(c.yon * Mathf.Rad2Deg));
                    w.Write((byte)Mathf.Clamp(c.hiz * 6f, 0f, 255f)); w.Write((sbyte)Mathf.Clamp(c.dir * 120f, -127f, 127f));
                }
                bool lights = sent % 10 == 0;
                w.Write(lights);
                if (lights) foreach (var k in Crossings(t)) { w.Write((byte)(k.faz * 4 + k.durum)); w.Write((byte)Mathf.Clamp(k.sayac * 8f, 0f, 255f)); }
            });
        }

        private void SendPeople(int id, Vector3 at)
        {
            YayaSistemi y = YayaSistemi.Ornek;
            List<Ped> all = PedsOf(y);
            List<YayaAgi.Klip> clips = Net(y).klipler;
            var near = new List<Ped>();
            foreach (Ped p in all) if (p.aktif && p.no < 255 && Flat(p.poz, at) < PedRange) near.Add(p);
            sync.Session.SendFast(id, (byte)Kind.Town, w =>
            {
                Head(w, Op.People, at);
                w.Write((byte)near.Count);
                foreach (Ped p in near)
                {
                    w.Write((byte)p.no); w.Write(lives[p.no]); w.Write(Pack(p.poz.x - at.x)); w.Write(Pack(p.poz.y + p.kaldir - at.y)); w.Write(Pack(p.poz.z - at.z)); w.Write(Turn(p.yon * Mathf.Rad2Deg));
                    w.Write((byte)(clips.FindIndex(k => k.ad == p.anim) + 1)); w.Write((byte)Mathf.Clamp((p.an != null ? p.an.speed : 1f) * 100f, 0f, 255f));
                }
            });
        }

        /// <summary>A friend drove into this car on their PC. Push it the way the game does.</summary>
        private void OnHit(BinaryReader r)
        {
            int slot = r.ReadByte(); byte life = r.ReadByte();
            var push = new Vector3(r.ReadSingle(), 0f, r.ReadSingle());
            var at = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            TrafikSistemi t = TrafikSistemi.Ornek;
            if (t == null || slot >= CarsOf(t).Count || !(push.magnitude < 200000f)) return;
            Car a = CarsOf(t)[slot];
            if (!a.aktif || (byte)a.id != life || a.fizikSure > 0f || !(Vector3.Distance(at, a.poz) < 25f)) return;
            a.rb.isKinematic = false;
            a.rb.constraints = (RigidbodyConstraints)84;
            a.rb.linearVelocity = a.Ileri * a.hiz;
            a.rb.angularVelocity = Vector3.zero;
            at.y = a.rb.worldCenterOfMass.y;
            a.rb.AddForceAtPosition(push, at, ForceMode.Impulse);
            a.fizikSure = 2.4f; a.hiz = 0f; a.dir = 0f;
            LetGo(t, a);
            if (a.korna <= 0f) { a.korna = 6f; Honk(t, a); }
        }

        // ---- guest

        internal void OnMessage(int from, BinaryReader r)
        {
            var op = (Op)r.ReadByte();
            if (sync.IsHost) { if (op == Op.Hit) OnHit(r); return; }
            switch (op)
            {
                case Op.Setup: Setup(r); break;
                case Op.Cars: if (ready) OnCars(r); break;
                case Op.People: if (ready) OnPeople(r); break;
                case Op.Horn:
                    int slot = r.ReadByte();
                    if (ready && slot < CarsOf(TrafikSistemi.Ornek).Count && CarsOf(TrafikSistemi.Ornek)[slot].aktif) Honk(TrafikSistemi.Ornek, CarsOf(TrafikSistemi.Ornek)[slot]);
                    break;
            }
        }

        private void Setup(BinaryReader r)
        {
            TrafikSistemi t = TrafikSistemi.Ornek; YayaSistemi y = YayaSistemi.Ornek;
            int a = r.ReadInt32(), b = r.ReadInt32(), p = r.ReadInt32(), many = r.ReadInt32();
            if (t == null || y == null || many < 1 || many > 255) { Plugin.Out.LogWarning("no townspeople or traffic here"); return; }
            foreach (Car c in CarsOf(t)) if (c.go != null) UnityEngine.Object.Destroy(c.go);
            foreach (Material m in Paints(t)) if (m != null) UnityEngine.Object.Destroy(m);
            CarsOf(t).Clear(); Paints(t).Clear();
            for (int i = 0; i < Heard(t).Count; i++) Heard(t)[i] = null;
            foreach (var k in Crossings(t)) k.tutan.Clear();
            carSeed[0] = a; carSeed[1] = b;
            useGiven = true;
            try { MakeCars(t); MakeCars(t); } finally { useGiven = false; }
            Dark(t) = false; NextLight(t) = 0f; // New lamps: decide again whether they are on.
            foreach (Ped x in PedsOf(y)) if (x.go != null) UnityEngine.Object.Destroy(x.go);
            PedsOf(y).Clear(); Made(y) = 0; Looks(y).Sort(); Wanted(y) = many; pedSeed = p;
            cars.Clear(); people.Clear();
            ready = true;
        }

        private static bool useGiven;

        /// <summary>The host's clock as seen here, a little behind so that there is always a next position to move to.</summary>
        private float Now => Time.unscaledTime - offset - Behind;

        private float Arrived(float hostTime)
        {
            float o = Time.unscaledTime - hostTime;
            // Follow the quickest messages; drift back slowly, for when the connection gets slower for good.
            offset = float.IsNaN(offset) || o < offset || o > offset + 2f ? o : offset + Mathf.Min(0.002f, o - offset);
            return hostTime;
        }

        private static void Put(Dictionary<int, Shown> all, int slot, byte life, float time, State s, HashSet<int> seen)
        {
            seen.Add(slot);
            if (!all.TryGetValue(slot, out Shown x) || x.Life != life) { all[slot] = new Shown { Life = life, T0 = time, T1 = time, A = s, B = s, Fresh = true }; return; }
            x.A = x.B; x.T0 = x.T1; x.B = s; x.T1 = time;
        }

        private static readonly HashSet<int> seen = new HashSet<int>();
        private static readonly List<int> drop = new List<int>();

        private static void Forget(Dictionary<int, Shown> all, Action<int> hide)
        {
            drop.Clear();
            foreach (int k in all.Keys) if (!seen.Contains(k)) drop.Add(k);
            foreach (int k in drop) { all.Remove(k); hide(k); }
        }

        private void OnCars(BinaryReader r)
        {
            uint n = r.ReadUInt32(); float time = r.ReadSingle();
            float x = r.ReadSingle(), y0 = r.ReadSingle(), z = r.ReadSingle();
            if (n <= carSeq) return; // Overtaken by a newer one.
            carSeq = n; Arrived(time); seen.Clear();
            for (int i = r.ReadByte(); i > 0; i--)
            {
                int slot = r.ReadByte(); byte life = r.ReadByte();
                var s = new State { X = x + r.ReadInt16() * Step, Y = y0, Z = z + r.ReadInt16() * Step, Yaw = r.ReadUInt16() * (360f / 65535f), Speed = r.ReadByte() / 6f, Steer = r.ReadSByte() / 120f };
                Put(cars, slot, life, time, s, seen);
            }
            TrafikSistemi t = TrafikSistemi.Ornek;
            if (t == null) return;
            Forget(cars, slot => Hide(t, slot));
            if (r.ReadBoolean()) foreach (var k in Crossings(t)) { byte b = r.ReadByte(); k.faz = b / 4; k.durum = b % 4; k.sayac = r.ReadByte() / 8f; }
        }

        private void OnPeople(BinaryReader r)
        {
            uint n = r.ReadUInt32(); float time = r.ReadSingle();
            float x = r.ReadSingle(), y0 = r.ReadSingle(), z = r.ReadSingle();
            if (n <= pedSeq) return;
            pedSeq = n; Arrived(time); seen.Clear();
            for (int i = r.ReadByte(); i > 0; i--)
            {
                int slot = r.ReadByte(); byte life = r.ReadByte();
                var s = new State { X = x + r.ReadInt16() * Step, Y = y0 + r.ReadInt16() * Step, Z = z + r.ReadInt16() * Step, Yaw = r.ReadUInt16() * (360f / 65535f), Anim = r.ReadByte(), Rate = r.ReadByte() / 100f };
                Put(people, slot, life, time, s, seen);
            }
            YayaSistemi y = YayaSistemi.Ornek;
            if (y != null) Forget(people, slot => { if (slot < PedsOf(y).Count) { PedsOf(y)[slot].aktif = false; PedsOf(y)[slot].go.SetActive(false); } });
        }

        private static void Hide(TrafikSistemi t, int slot)
        {
            if (slot >= CarsOf(t).Count) return;
            Car c = CarsOf(t)[slot];
            c.aktif = false;
            if (c.go != null) c.go.SetActive(false);
        }

        /// <summary>Between the last two positions; a moment past the last one when messages are late.</summary>
        private static float Between(Shown s, float now, out float past)
        {
            past = Mathf.Clamp(now - s.T1, 0f, 0.4f);
            return s.T1 <= s.T0 ? 1f : Mathf.Clamp01((now - s.T0) / (s.T1 - s.T0));
        }

        private void ShowCars(TrafikSistemi t, float dt)
        {
            FollowPlayer(t, dt);
            RunLights(t, dt);
            if (Time.time >= NextLight(t)) { NextLight(t) = Time.time + 1f; CheckNight(t); }
            VehicleEnterExit mine = VehicleEnterExit.Active;
            if (mine != null) { TrafikSistemi.OyuncuGovde b = TrafikSistemi.Govde(mine); if (b.rb != null) b.hiz = b.rb.linearVelocity; }
            List<Car> all = CarsOf(t);
            foreach (var kv in cars)
            {
                if (kv.Key >= all.Count) continue;
                Car c = all[kv.Key]; Shown s = kv.Value;
                float k = Between(s, Now, out float past);
                c.yon = Mathf.LerpAngle(s.A.Yaw, s.B.Yaw, k) * Mathf.Deg2Rad;
                c.hiz = Mathf.Lerp(s.A.Speed, s.B.Speed, k);
                c.dir = Mathf.Lerp(s.A.Steer, s.B.Steer, k);
                c.poz = new Vector3(Mathf.Lerp(s.A.X, s.B.X, k), c.poz.y, Mathf.Lerp(s.A.Z, s.B.Z, k)) + c.Ileri * (s.B.Speed * past);
                if (s.Fresh)
                {
                    s.Fresh = false;
                    c.aktif = true; c.isinla = true; c.id = s.Life; c.rb.isKinematic = true;
                    c.go.SetActive(true);
                    if (c.leke != null) c.leke.SetActive(Dark(t));
                }
                PlaceCar(t, c, dt);
            }
            RunSound(t, dt);
        }

        private void ShowPeople(YayaSistemi y)
        {
            MakePed(y);
            Camera cam = Camera.main;
            Vector3 eye = cam != null ? cam.transform.position : GameWorld.Player.transform.position;
            PedCentre(y) = eye;
            List<Ped> all = PedsOf(y);
            List<YayaAgi.Klip> clips = Net(y).klipler;
            foreach (var kv in people)
            {
                if (kv.Key >= all.Count) continue; // Still being made.
                Ped p = all[kv.Key]; Shown s = kv.Value;
                float k = Between(s, Now, out float past);
                p.poz = new Vector3(Mathf.Lerp(s.A.X, s.B.X, k), Mathf.Lerp(s.A.Y, s.B.Y, k), Mathf.Lerp(s.A.Z, s.B.Z, k));
                if (past > 0f && s.T1 > s.T0) p.poz += new Vector3(s.B.X - s.A.X, 0f, s.B.Z - s.A.Z) * (past / (s.T1 - s.T0));
                p.yon = Mathf.LerpAngle(s.A.Yaw, s.B.Yaw, k) * Mathf.Deg2Rad;
                bool fresh = s.Fresh;
                if (fresh) { s.Fresh = false; p.aktif = true; p.anim = ""; p.go.SetActive(true); }
                p.tr.SetPositionAndRotation(p.poz, Quaternion.Euler(0f, p.yon * Mathf.Rad2Deg, 0f));
                if (p.an != null && s.B.Anim > 0 && s.B.Anim <= clips.Count)
                {
                    string clip = clips[s.B.Anim - 1].ad;
                    Play(y, p, clip, fresh ? 0f : clip.StartsWith("Dus") ? 0.08f : 0.25f);
                    p.an.speed = s.B.Rate;
                }
                bool shadow = (p.poz - eye).sqrMagnitude < 3025f;
                if (shadow == p.golge) continue;
                p.golge = shadow;
                foreach (Renderer x in p.rend) if (x != null) x.shadowCastingMode = shadow ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        /// <summary>This player drove into a car. Their own car bounces here at once; the host pushes the other one.</summary>
        private void Hit(Car a, Collision c)
        {
            VehicleEnterExit mine = VehicleEnterExit.Active;
            if (mine == null || !a.aktif || Time.time < lastHit + 0.5f) return;
            TrafikSistemi.OyuncuGovde b = TrafikSistemi.Govde(mine);
            if (b.rb == null || c.rigidbody != b.rb) return;
            Vector3 theirs = a.Ileri * a.hiz, v = b.hiz - theirs;
            v.y = 0f;
            if (v.magnitude < 1.4f) return;
            Vector3 n = c.contactCount > 0 ? c.GetContact(0).normal : -v.normalized;
            n.y = 0f;
            n = n.sqrMagnitude < 0.01f ? -v.normalized : n.normalized;
            if (Vector3.Dot(n, v) < 0f) n = -n;
            float along = Vector3.Dot(v, n), m = b.rb.mass, m2 = a.rb.mass;
            if (along < 1f) return;
            lastHit = Time.time;
            Vector3 push = n * (1.25f * m * m2 / (m + m2) * along), back = b.hiz - push / m, at = c.contactCount > 0 ? c.GetContact(0).point : a.tr.position;
            back.y = b.rb.linearVelocity.y;
            b.rb.linearVelocity = back;
            int slot = CarsOf(TrafikSistemi.Ornek).IndexOf(a);
            sync.Session.SendGame((byte)Kind.Town, w => { w.Write((byte)Op.Hit); w.Write((byte)slot); w.Write((byte)a.id); w.Write(push.x); w.Write(push.z); w.Write(at.x); w.Write(at.y); w.Write(at.z); });
        }

        // ---- lab

        private static string N(float f) => f.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

        internal static string Dump()
        {
            var l = new List<string>();
            TrafikSistemi t = TrafikSistemi.Ornek; YayaSistemi y = YayaSistemi.Ornek;
            if (t == null || y == null) return "none";
            for (int i = 0; i < CarsOf(t).Count; i++)
            {
                Car c = CarsOf(t)[i];
                if (c.aktif) l.Add("car " + i + " " + (byte)c.id + " " + N(c.poz.x) + " " + N(c.poz.y) + " " + N(c.poz.z) + " " + N(c.hiz) + " " + c.go.name.Replace(' ', '_') + "/" + Paint(c));
            }
            foreach (Ped p in PedsOf(y)) if (p.aktif) l.Add("ped " + p.no + " " + (WorldSync.IsGuest ? 0 : lives[p.no]) + " " + N(p.tr.position.x) + " " + N(p.tr.position.y) + " " + N(p.tr.position.z) + " " + p.anim + " " + p.go.name.Replace(' ', '_'));
            foreach (var k in Crossings(t)) if (k.isikli) l.Add("light " + k.dugum + " " + k.faz + " " + k.durum + " " + N(k.sayac));
            l.Add("stock " + CarsOf(t).Count + " " + PedsOf(y).Count);
            return string.Join("\n", l);
        }

        private static string Paint(Car c)
        {
            foreach (var m in c.go.GetComponentsInChildren<MeshRenderer>(true)) if (m.sharedMaterial != null && m.sharedMaterial.HasProperty("_BaseColor")) return ColorUtility.ToHtmlStringRGB(m.sharedMaterial.GetColor("_BaseColor"));
            return "?";
        }

        /// <summary>Lab: as if this player hit the nearest car.</summary>
        internal string Bump(float strength)
        {
            Car best = null; float d = float.MaxValue; Vector3 here = GameWorld.Player.transform.position;
            foreach (Car c in CarsOf(TrafikSistemi.Ornek)) if (c.aktif && Flat(c.poz, here) < d) { d = Flat(c.poz, here); best = c; }
            if (best == null) return "none";
            int slot = CarsOf(TrafikSistemi.Ornek).IndexOf(best);
            Vector3 push = new Vector3(best.Ileri.z, 0f, -best.Ileri.x) * strength, at = best.Orta;
            sync.Session.SendGame((byte)Kind.Town, w => { w.Write((byte)Op.Hit); w.Write((byte)slot); w.Write((byte)best.id); w.Write(push.x); w.Write(push.z); w.Write(at.x); w.Write(at.y); w.Write(at.z); });
            return slot + " " + (byte)best.id;
        }

        // ---- hooks

        /// <summary>The stock of cars is made from a number we know, so that a guest can make the same.</summary>
        [HarmonyPatch(typeof(TrafikSistemi), "HavuzKur")]
        private static class CarStockPatch
        {
            private static void Prefix(TrafikSistemi __instance, out UnityEngine.Random.State __state)
            {
                __state = UnityEngine.Random.state;
                int which = CarsOf(__instance).Count == 0 ? 0 : 1;
                if (!useGiven) { carSeed[which] = Environment.TickCount * 31 + which + 1; if (which == 0) carSeed[1] = 0; }
                UnityEngine.Random.InitState(carSeed[which]);
            }
            private static void Postfix(UnityEngine.Random.State __state) => UnityEngine.Random.state = __state;
        }

        [HarmonyPatch(typeof(YayaSistemi), "HavuzIlerlet")]
        private static class PedStockPatch
        {
            private static void Prefix(YayaSistemi __instance, out UnityEngine.Random.State __state)
            {
                __state = UnityEngine.Random.state;
                if (Made(__instance) != 0) return;
                if (!WorldSync.IsGuest) pedSeed = Environment.TickCount * 17 + 5;
                UnityEngine.Random.InitState(pedSeed);
            }
            private static void Postfix(UnityEngine.Random.State __state) => UnityEngine.Random.state = __state;
        }

        [HarmonyPatch(typeof(TrafikSistemi), "FixedUpdate")]
        private static class CarsPatch
        {
            private static bool Prefix(TrafikSistemi __instance)
            {
                if (!WorldSync.IsGuest) return true;
                WorldSync s = WorldSync.Current;
                if (s != null && s.Live && s.Town.ready && Time.fixedDeltaTime > 0f) s.Town.ShowCars(__instance, Time.fixedDeltaTime);
                return false;
            }
        }

        [HarmonyPatch(typeof(YayaSistemi), "Update")]
        private static class PedsPatch
        {
            private static bool Prefix(YayaSistemi __instance)
            {
                if (!WorldSync.IsGuest) return true;
                WorldSync s = WorldSync.Current;
                if (s != null && s.Live && s.Town.ready) s.Town.ShowPeople(__instance);
                return false;
            }
            private static void Postfix(YayaSistemi __instance) { Host?.PeopleMindFriends(__instance); }
        }

        [HarmonyPatch(typeof(TrafikSistemi), "Yonet")]
        private static class ManageCarsPatch
        {
            private static bool Prefix(TrafikSistemi __instance) { Town h = managing ? null : Host; h?.Manage(__instance); return h == null; }
        }

        [HarmonyPatch(typeof(YayaSistemi), "Yonet")]
        private static class ManagePedsPatch
        {
            private static bool Prefix(YayaSistemi __instance) { Town h = managing ? null : Host; h?.Manage(__instance); return h == null; }
        }

        // Each car and person looks at the player who is nearest to it: for detail, for the horn, for stepping aside.
        [HarmonyPatch(typeof(TrafikSistemi), "Adim")]
        private static class CarStepPatch
        {
            private static void Prefix(TrafikSistemi __instance, Car a) { Town h = Host; if (h != null) CarCentre(__instance) = h.Nearest(a.poz).At; }
        }

        [HarmonyPatch(typeof(YayaSistemi), "Adim")]
        private static class PedStepPatch
        {
            private static void Prefix(YayaSistemi __instance, Ped y)
            {
                Town h = Host;
                if (h == null) return;
                Someone s = h.Nearest(y.poz);
                PedCentre(__instance) = s.At; OnFoot(__instance) = s.Walking;
            }
        }

        [HarmonyPatch(typeof(YayaSistemi), "Dogur")]
        private static class NewLifePatch { private static void Postfix(Ped y) { if (y.no < 256) lives[y.no]++; } }

        [HarmonyPatch(typeof(TrafikSistemi), "Gorunur")]
        private static class CarSeenPatch { private static void Postfix(Vector3 p, ref bool __result) { if (!__result) __result = Host?.FriendSees(p, 28f) ?? false; } }

        [HarmonyPatch(typeof(YayaSistemi), "Gorunur")]
        private static class PedSeenPatch { private static void Postfix(Vector3 p, ref bool __result) { if (!__result) __result = Host?.FriendSees(p, 18f) ?? false; } }

        [HarmonyPatch(typeof(TrafikSistemi), "OyuncuyuIzle")]
        private static class WatchedPatch
        {
            private static void Postfix(TrafikSistemi __instance)
            {
                Town h = Host;
                if (h == null) return;
                List<VehicleEnterExit> l = Watched(__instance);
                l.Clear();
                foreach (VehicleEnterExit v in h.sync.Vehicles.NotDrivenElsewhere()) l.Add(v);
            }
        }

        [HarmonyPatch(typeof(TrafikSistemi), "DaireleriKur")]
        private static class ObstaclesPatch { private static void Prefix() => Host?.AddFriends(); }

        [HarmonyPatch(typeof(TrafikSistemi), "KornaCal")]
        private static class HornPatch
        {
            private static void Postfix(TrafikSistemi __instance, Car a)
            {
                Town h = Host;
                int slot = h == null ? -1 : CarsOf(__instance).IndexOf(a);
                if (slot >= 0 && slot < 255) h.sync.Session.SendGame((byte)Kind.Town, w => { w.Write((byte)Op.Horn); w.Write((byte)slot); });
            }
        }

        [HarmonyPatch(typeof(TrafikSistemi), nameof(TrafikSistemi.Carpildi))]
        private static class CrashPatch
        {
            private static bool Prefix(Car a, Collision c)
            {
                if (!WorldSync.IsGuest) return true;
                WorldSync s = WorldSync.Current;
                if (s != null && s.Live && s.Town.ready) s.Town.Hit(a, c);
                return false;
            }
        }
    }
}
