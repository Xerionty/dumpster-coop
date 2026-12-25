using System;
using System.Collections.Generic;
using System.IO;
using DDS.SaveSystem;
using DDS.Vehicles;
using DumpsterCoop.Net;
using HarmonyLib;
using UnityEngine;

namespace DumpsterCoop.Game
{
    /// <summary>Shared vehicles: one driver at a time; the others see it move and can ride along. Paint, parts, tyres, damage and fuel are shared.</summary>
    internal sealed class Vehicles
    {
        private sealed class Car
        {
            public string Id;
            public VehicleEnterExit V;
            public Rigidbody Body;
            public int Driver = -1;
            public int Mover;              // Host: who drove it last.
            public Vector3 Pos; public Quaternion Rot;   // Last state, sent or received.
            public bool Frozen, WasKinematic, Touched;
            public string Condition;       // Last state of paint, parts, tyres, fuel and damage, sent or received.
            public Vector3 Speed; public float Heard; // How fast someone else drives it.
            public bool Drifted;           // Someone else drove it, so this PC's own idea of the condition is worthless.
        }

        private readonly WorldSync sync;
        private readonly Dictionary<string, Car> cars = new Dictionary<string, Car>();
        private float next, nextFind, nextCondition;
        private int turn;

        [Serializable]
        private sealed class State { public string paint = "", colors = "", tyres = "", parts = ""; public float fuel = -1f, damage = -1f; public int faults; }

        private static string Take(Car c)
        {
            VehicleSave v = c.V.CaptureSave();
            // Rounded, so that driving does not send a message every moment.
            return JsonUtility.ToJson(new State
            {
                paint = v.paintHex ?? "", colors = v.ikiRenk ?? "", tyres = v.lastik ?? "", parts = v.modifiye ?? "",
                fuel = v.fuelSaved ? Mathf.Round(v.fuelLiters * 10f) / 10f : -1f, damage = v.damageSaved ? Mathf.Round(v.damagePct * 2f) / 2f : -1f, faults = v.damageFaults
            });
        }

        private static void Apply(Car c, string json)
        {
            var s = JsonUtility.FromJson<State>(json);
            var paint = c.V.GetComponent<PaintableVehicle>();
            if (paint != null && paint.CaptureHex() != s.paint) paint.ApplyHex(s.paint);
            if (AracBoya.KayitAl(c.V) != s.colors) AracBoya.KayitYukle(c.V, s.colors);
            if (AracLastik.KayitAl(c.V) != s.tyres) AracLastik.KayitYukle(c.V, s.tyres);
            if (AracModifiye.KayitAl(c.V) != s.parts) AracModifiye.KayitYukle(c.V, s.parts);
            if (s.fuel >= 0f && c.V.Fuel != null) c.V.Fuel.ApplyLiters(s.fuel);
            if (s.damage >= 0f && c.V.Damage != null) { c.V.Damage.SetDamage(s.damage); c.V.Damage.SetFaults((VehicleDamage.Fault)s.faults); }
        }

        /// <summary>One vehicle at a time. Whoever drives it knows its condition; a parked one can be changed by anyone.</summary>
        private void CheckCondition()
        {
            if (cars.Count == 0) return;
            int i = turn++ % cars.Count;
            foreach (Car c in cars.Values)
            {
                if (i-- != 0) continue;
                if (c.V == null || c.Body == null) return;
                if (c.Driver != -1 && c.Driver != sync.Me) { c.Drifted = true; return; }
                if (c.Drifted) { c.Drifted = false; Apply(c, c.Condition); c.Condition = Take(c); return; }
                string now = Take(c);
                if (now == c.Condition) return;
                c.Condition = now;
                SendCondition(c, -1);
                return;
            }
        }

        private void SendCondition(Car c, int except, int only = -1)
        {
            Action<BinaryWriter> body = w => { w.Write(c.Id); w.Write(c.Condition); };
            if (only >= 0) sync.Session.SendGameTo(only, (byte)Kind.Condition, body);
            else sync.Session.SendGame((byte)Kind.Condition, body, except);
        }

        internal void OnCondition(int from, BinaryReader r)
        {
            string id = r.ReadString(), json = r.ReadString();
            if (!cars.TryGetValue(id, out Car c)) { FindCars(); if (!cars.TryGetValue(id, out c)) return; }
            if (c.V == null || c.V.IsOccupied) return; // The driver knows better.
            Apply(c, json);
            c.Condition = Take(c);
            if (sync.IsHost) SendCondition(c, from);
        }

        /// <summary>Someone who is not at the wheel paid for fuel. The driver's PC decides about the tank, so it must be told.</summary>
        internal void OnFuel(int from, BinaryReader r)
        {
            string id = r.ReadString();
            float liters = r.ReadSingle();
            if (float.IsNaN(liters) || liters <= 0f || liters > 1000f || !cars.TryGetValue(id, out Car c) || c.V == null || c.V.Fuel == null) return;
            c.V.Fuel.AddLiters(liters);
            if (sync.IsHost) sync.Session.SendGame((byte)Kind.Fuel, w => { w.Write(id); w.Write(liters); }, from);
        }

        internal string DumpConditions()
        {
            var l = new List<string>();
            foreach (Car c in cars.Values) if (c.V != null) l.Add(c.Id + " " + Take(c));
            l.Sort(string.CompareOrdinal);
            return string.Join("\n", l);
        }

        internal VehicleEnterExit Find(string id) => cars.TryGetValue(id, out Car c) ? c.V : null;

        internal Vehicles(WorldSync s) { sync = s; }

        internal static Rigidbody BodyOf(VehicleEnterExit v) => v.GetComponentInParent<Rigidbody>() ?? v.GetComponentInChildren<Rigidbody>(true);

        private void FindCars()
        {
            foreach (var v in UnityEngine.Object.FindObjectsByType<VehicleEnterExit>(FindObjectsSortMode.None))
            {
                string id = SaveableIdentity.IdFor(v);
                if (cars.TryGetValue(id, out Car known) && known.V != null) continue; // A job's truck comes back with the same name.
                Rigidbody rb = BodyOf(v);
                if (rb == null) continue;
                cars[id] = new Car { Id = id, V = v, Body = rb, Pos = rb.position, Rot = rb.rotation };
                cars[id].Condition = Take(cars[id]);
            }
        }

        internal void Tick()
        {
            if (Time.unscaledTime >= nextFind) { nextFind = Time.unscaledTime + 3f; FindCars(); }
            foreach (Car c in cars.Values)
                if (c.Frozen && c.Body != null)
                {
                    float k = 1f - Mathf.Exp(-12f * Time.unscaledDeltaTime);
                    bool far = Vector3.Distance(c.Body.position, c.Pos) > 15f;
                    c.Body.transform.SetPositionAndRotation(far ? c.Pos : Vector3.Lerp(c.Body.position, c.Pos, k), far ? c.Rot : Quaternion.Slerp(c.Body.rotation, c.Rot, k));
                }
            if (Time.unscaledTime >= nextCondition) { nextCondition = Time.unscaledTime + 0.12f; CheckCondition(); }
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + 1f / 15f;
            foreach (Car c in cars.Values)
            {
                if (c.V == null || c.Body == null) continue;
                bool mine = c.V.IsOccupied;
                if (mine) { c.Driver = sync.Me; Thaw(c); Send(c, -1); }
                else if (c.Driver == sync.Me)
                {
                    c.Driver = -1;
                    Send(c, -1);
                    sync.Claims.Release("car:" + c.Id);
                }
                else if (c.Driver == -1 && c.Touched && !c.Frozen && Vector3.Distance(c.Body.position, c.Pos) > 0.1f) Send(c, -1); // Still rolling.
            }
        }

        private static void Thaw(Car c)
        {
            if (!c.Frozen) return;
            c.Frozen = false;
            if (c.Body != null) c.Body.isKinematic = c.WasKinematic;
        }

        private void Send(Car c, int except, int only = -1)
        {
            if (!c.Frozen) { c.Pos = c.Body.position; c.Rot = c.Body.rotation; }
            c.Touched = true;
            Action<BinaryWriter> w0 = w =>
            {
                w.Write(c.Id); w.Write(c.Driver);
                w.Write(c.Pos.x); w.Write(c.Pos.y); w.Write(c.Pos.z);
                w.Write(c.Rot.x); w.Write(c.Rot.y); w.Write(c.Rot.z); w.Write(c.Rot.w);
            };
            if (only >= 0) sync.Session.SendGameTo(only, (byte)Kind.Vehicle, w0);
            else sync.Session.SendGame((byte)Kind.Vehicle, w0, except);
        }

        internal void SendAllTo(int id)
        {
            FindCars();
            foreach (Car c in cars.Values) {
                if (c.V == null || c.Body == null) continue;
                if (c.Touched) Send(c, -1, id);
                SendCondition(c, -1, id);
            }
        }

        internal void OnState(int from, BinaryReader r)
        {
            string id = r.ReadString();
            int driver = r.ReadInt32();
            var p = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            var q = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            if (float.IsNaN(p.x + p.y + p.z + q.x + q.y + q.z + q.w)) return;
            if (!cars.TryGetValue(id, out Car c)) { FindCars(); if (!cars.TryGetValue(id, out c)) return; }
            if (c.Body == null || c.V.IsOccupied) return;
            if (sync.IsHost && driver != -1) driver = from;
            float dt = Time.unscaledTime - c.Heard;
            c.Speed = driver == -1 || dt > 1f ? Vector3.zero : dt < 0.005f ? c.Speed : Vector3.Lerp(c.Speed, Vector3.ClampMagnitude((p - c.Pos) / dt, 60f), 0.4f);
            c.Heard = Time.unscaledTime;
            c.Mover = from;
            c.Driver = driver; c.Pos = p; c.Rot = q; c.Touched = true;
            if (!c.Frozen)
            {
                c.Frozen = true;
                c.WasKinematic = c.Body.isKinematic;
                if (!c.Body.isKinematic) { c.Body.linearVelocity = Vector3.zero; c.Body.angularVelocity = Vector3.zero; }
                c.Body.isKinematic = true;
            }
            if (sync.IsHost) Send(c, from);
        }

        internal void PlayerLeft(int id)
        {
            foreach (Car c in cars.Values)
            {
                if (c.Mover == id) { c.Mover = 0; Thaw(c); } // The host moves it from now on.
                if (c.Driver == id) { c.Driver = -1; Send(c, -1); }
            }
        }

        /// <summary>True if another player moves this vehicle and this PC only shows it.</summary>
        internal bool ShownHere(Transform t)
        {
            if (t == null) return false;
            foreach (Car c in cars.Values)
                if (c.Frozen && c.Body != null && (t.IsChildOf(c.Body.transform) || c.Body.transform.IsChildOf(t) || c.V != null && t.IsChildOf(c.V.transform))) return true;
            return false;
        }

        internal bool HasDriver(DDS.Vehicles.VehicleEnterExit v) { foreach (Car c in cars.Values) if (c.V == v) return c.Driver != -1; return false; }

        /// <summary>Vehicles that another player is driving, with their speed.</summary>
        internal IEnumerable<KeyValuePair<VehicleEnterExit, Vector3>> DrivenElsewhere()
        {
            foreach (Car c in cars.Values) if (c.V != null && c.Driver != -1 && c.Driver != sync.Me) yield return new KeyValuePair<VehicleEnterExit, Vector3>(c.V, Time.unscaledTime - c.Heard < 1f ? c.Speed : Vector3.zero);
        }

        internal IEnumerable<VehicleEnterExit> NotDrivenElsewhere() { foreach (Car c in cars.Values) if (c.V != null && (c.Driver == -1 || c.Driver == sync.Me)) yield return c.V; }

        internal bool PlaceOf(int driver, out Vector3 at)
        {
            at = default;
            foreach (Car c in cars.Values) if (c.Driver == driver && c.Body != null) { at = c.Body.position; return true; }
            return false;
        }

        internal string Dump()
        {
            var l = new List<string>();
            foreach (Car c in cars.Values) if (c.Body != null) l.Add(c.Id + " driver " + c.Driver + " " + c.Body.position.ToString("F1") + (c.Frozen ? " shown" : ""));
            l.Sort(string.CompareOrdinal);
            return string.Join("\n", l);
        }

        internal void Close()
        {
            foreach (Car c in cars.Values) Thaw(c);
            cars.Clear();
        }

        [HarmonyPatch(typeof(VehicleEnterExit), nameof(VehicleEnterExit.Enter), new[] { typeof(bool) })]
        private static class EnterPatch
        {
            private static bool Prefix(VehicleEnterExit __instance, bool quietStart)
            {
                WorldSync s = WorldSync.Current;
                if (s == null || !s.Live || __instance.IsOccupied) return true;
                string id = SaveableIdentity.IdFor(__instance);
                if (Riding.Car != null) return false;
                if (s.Vehicles.cars.TryGetValue(id, out Car taken) && taken.Driver != -1 && taken.Driver != s.Me) { Riding.Begin(__instance); return false; }
                if (!s.Claims.Ask("car:" + id, () => { if (__instance != null) __instance.Enter(quietStart); })) return false;
                if (s.Vehicles.cars.TryGetValue(id, out Car c)) Thaw(c);
                return true;
            }

            private static void Postfix(VehicleEnterExit __instance, bool __runOriginal)
            {
                // The game can still say no (hands full, impounded). Do not keep the car reserved then.
                WorldSync s = WorldSync.Current;
                if (__runOriginal && s != null && s.Live && !__instance.IsOccupied) s.Claims.Release("car:" + SaveableIdentity.IdFor(__instance));
            }
        }

        /// <summary>A vehicle that only follows another PC also bumps into things here. The driver's PC decides about damage.</summary>
        [HarmonyPatch(typeof(VehicleDamage), "ReportCollision")]
        private static class DamagePatch
        {
            private static bool Prefix(VehicleDamage __instance)
            {
                WorldSync s = WorldSync.Current;
                return s == null || !s.Live || !s.Vehicles.ShownHere(__instance.transform);
            }
        }

        [HarmonyPatch(typeof(VehicleFuelTank), nameof(VehicleFuelTank.AddLiters))]
        private static class FuelPatch
        {
            private static void Postfix(VehicleFuelTank __instance, float __result)
            {
                WorldSync s = WorldSync.Current;
                if (s == null || !s.Live || WorldSync.Applying || __result <= 0f) return;
                foreach (Car c in s.Vehicles.cars.Values)
                    if (c.V != null && c.V.Fuel == __instance && c.Driver != -1 && c.Driver != s.Me)
                    {
                        s.Session.SendGame((byte)Kind.Fuel, w => { w.Write(c.Id); w.Write(__result); });
                        return;
                    }
            }
        }
    }
}
