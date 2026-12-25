using System.Collections.Generic;
using System.IO;
using System.Linq;
using DDS.SaveSystem;
using DDS.Vehicles;
using DumpsterCoop.Net;
using HarmonyLib;
using UnityEngine;

namespace DumpsterCoop.Game
{
    /// <summary>
    /// People sitting in vehicles. The game has a driver figure for each vehicle but only shows it for the player at this
    /// PC. Here it also shows for a friend at the wheel, one sits on the seat next to it for who rides along, and the others in the back, or in between where there is no back seat.
    /// </summary>
    internal sealed class Seats
    {
        private sealed class Passenger { public GameObject Figure; public Transform Seat; public Place At; }
        private enum Place { Front, Between, BackLeft, BackRight }

        private readonly WorldSync sync;
        private readonly SortedDictionary<int, string> riders = new SortedDictionary<int, string>(); // Player, vehicle.
        private readonly Dictionary<VehicleDriverVisual, Passenger[]> passengers = new Dictionary<VehicleDriverVisual, Passenger[]>();
        private string told = "";

        internal Seats(WorldSync s) { sync = s; }

        internal void Tick()
        {
            string now = Riding.Car == null ? "" : SaveableIdentity.IdFor(Riding.Car);
            if (now == told) return;
            told = now;
            Set(sync.Me, now);
            Send(sync.Me, now, -1);
        }

        private void Set(int id, string car) { if (car == "") riders.Remove(id); else riders[id] = car; }

        private void Send(int id, string car, int except) => sync.Session.SendGame((byte)Kind.Seat, w => { w.Write(id); w.Write(car); }, except);

        internal void SendTo(int id)
        {
            foreach (var r in riders) sync.Session.SendGameTo(id, (byte)Kind.Seat, w => { w.Write(r.Key); w.Write(r.Value); });
        }

        internal void OnMessage(int from, BinaryReader r)
        {
            int id = r.ReadInt32();
            string car = r.ReadString();
            if (sync.IsHost) id = from;
            if (id == sync.Me) return;
            Set(id, car);
            if (sync.IsHost) Send(id, car, from);
        }

        internal void PlayerLeft(int id)
        {
            if (riders.Remove(id) && sync.IsHost) Send(id, "", id);
        }

        internal void Close()
        {
            foreach (var p in passengers.Values.SelectMany(x => x).Where(x => x != null)) { if (p.Figure != null) Object.Destroy(p.Figure); if (p.Seat != null) Object.Destroy(p.Seat.gameObject); }
            passengers.Clear();
            riders.Clear();
        }

        private int Riders(string car) => riders.Values.Count(x => x == car);

        /// <summary>Where the middle of the vehicle is, left to right. Not every model has its zero point there; the wheels do tell.</summary>
        private static float Middle(VehicleEnterExit car)
        {
            List<float> x = WheelsAt(car);
            return x.Count == 0 ? 0f : (x.Min() + x.Max()) / 2f;
        }

        private static readonly string[] Wheels = { "frontLeftWheelMesh", "frontRightWheelMesh", "rearLeftWheelMesh", "rearRightWheelMesh" };

        private static List<float> WheelsAt(VehicleEnterExit car)
        {
            var c = Traverse.Create(car.CarController);
            return Wheels.Select(n => c.Field(n).GetValue<Transform>()).Where(t => t != null).Select(t => car.BodyTransform.InverseTransformPoint(t.position).x).ToList();
        }

        /// <summary>The hatchbacks, which carry their load on the roof, have a back seat. Trucks and vans have one row.</summary>
        private static bool BackSeat(VehicleEnterExit car)
        {
            VehicleCargoBed bed = car.BodyTransform == null ? null : car.BodyTransform.GetComponentInChildren<VehicleCargoBed>(true) ?? car.GetComponentInChildren<VehicleCargoBed>(true);
            return bed != null && Traverse.Create(bed).Field("yalnizPosetKutu").GetValue<bool>();
        }

        /// <summary>For the tests: is the passenger between the wheels, and not on top of the driver?</summary>
        private static bool Inside(VehicleEnterExit car, VehicleDriverVisual v, Passenger p)
        {
            float X(Vector3 at) => car.BodyTransform.InverseTransformPoint(at).x;
            List<float> wheels = WheelsAt(car);
            float d = X(v.seat.position), x = X(p.Seat.position);
            return wheels.Count > 0 && x > wheels.Min() && x < wheels.Max() && Mathf.Abs(x - d) * car.BodyTransform.lossyScale.x > (p.At == Place.Between ? 0.2f : p.At == Place.BackLeft ? -1f : 0.4f);
        }

        /// <summary>The seat next to the driver: the same place on the other side of the middle of the vehicle. Or the place between those two, or behind it.</summary>
        private Passenger Build(VehicleDriverVisual v, Transform body, float middle, Place place)
        {
            var p = new Passenger { Seat = new GameObject("CoopSeat").transform, At = place };
            p.Seat.SetParent(v.seat.parent, false);
            p.Seat.localScale = v.seat.localScale;
            Vector3 at = body.InverseTransformPoint(v.seat.position);
            if (place != Place.BackLeft) at.x = place == Place.Between ? middle : 2f * middle - at.x; // BackLeft: behind the driver.
            p.Seat.SetPositionAndRotation(body.TransformPoint(at) - body.forward * (place == Place.Front ? 0f : place == Place.Between ? 0.07f : 0.78f), v.seat.rotation); // Shoulders behind the others', where it is tight.
            p.Figure = Object.Instantiate(v.driverPrefab, p.Seat);
            p.Figure.name = "CoopPassenger";
            p.Figure.transform.localPosition = Vector3.zero;
            p.Figure.transform.localRotation = Quaternion.identity;
            p.Figure.transform.localScale = Vector3.one * (v.worldScale / Mathf.Max(0.0001f, p.Seat.lossyScale.x));
            foreach (var c in p.Figure.GetComponentsInChildren<Collider>(true)) Object.Destroy(c);
            foreach (var m in p.Figure.GetComponentsInChildren<SkinnedMeshRenderer>(true)) m.updateWhenOffscreen = true;
            Animator a = p.Figure.GetComponent<Animator>() ?? p.Figure.AddComponent<Animator>();
            a.runtimeAnimatorController = v.controller;
            a.applyRootMotion = false;
            a.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            var hands = p.Figure.AddComponent<LapHands>();
            hands.Seat = p.Seat;
            hands.FootMaxDrop = v.footMaxDrop;
            return p;
        }

        /// <summary>Without a wheel to hold, the hands lie on the knees.</summary>
        private sealed class LapHands : MonoBehaviour
        {
            public Transform Seat;
            public float FootMaxDrop;
            private Animator an;

            private void OnAnimatorIK(int layer)
            {
                if (an == null) an = GetComponent<Animator>();
                Transform hips = an.GetBoneTransform(HumanBodyBones.Hips), l = an.GetBoneTransform(HumanBodyBones.LeftLowerLeg), r = an.GetBoneTransform(HumanBodyBones.RightLowerLeg);
                if (hips == null || l == null || r == null) return;
                Hand(AvatarIKGoal.LeftHand, hips.position, l.position);
                Hand(AvatarIKGoal.RightHand, hips.position, r.position);
                Foot(AvatarIKGoal.LeftFoot, hips.position);
                Foot(AvatarIKGoal.RightFoot, hips.position);
            }

            private void Hand(AvatarIKGoal g, Vector3 hip, Vector3 knee)
            {
                an.SetIKPositionWeight(g, 1f);
                an.SetIKRotationWeight(g, 0f);
                an.SetIKPosition(g, Vector3.Lerp(hip, knee, 0.75f) + Seat.up * 0.09f);
            }

            private void Foot(AvatarIKGoal g, Vector3 hip)
            {
                Vector3 up = Seat.parent != null ? Seat.parent.up : Vector3.up, at = an.GetIKPosition(g);
                float under = Vector3.Dot(at - hip, up);
                bool deep = FootMaxDrop > 0f && under < -FootMaxDrop;
                an.SetIKPositionWeight(g, deep ? 1f : 0f);
                if (deep) an.SetIKPosition(g, at + up * (-FootMaxDrop - under));
            }
        }

        private void Show(VehicleDriverVisual v, VehicleEnterExit car, bool cockpit)
        {
            int many = cockpit || riders.Count == 0 ? 0 : Riders(SaveableIdentity.IdFor(car));
            if (!passengers.TryGetValue(v, out Passenger[] all)) { if (many == 0) return; passengers[v] = all = new Passenger[BackSeat(car) ? 3 : 2]; }
            for (int i = 0; i < all.Length; i++)
            {
                bool want = i < many;
                if (want && (all[i] == null || all[i].Figure == null))
                {
                    if (v.driverPrefab == null || v.seat == null || car.BodyTransform == null) return;
                    all[i] = Build(v, car.BodyTransform, Middle(car), i == 0 ? Place.Front : all.Length == 2 ? Place.Between : i == 1 ? Place.BackRight : Place.BackLeft);
                }
                Passenger p = all[i];
                if (p != null && p.Figure != null && p.Figure.activeSelf != want) p.Figure.SetActive(want);
            }
        }

        /// <summary>For pictures in the lab: so many people ride along in this vehicle.</summary>
        internal void Pretend(string car, int many) { for (int i = 0; i < 3; i++) Set(1000 + i, i < many ? car : ""); }

        /// <summary>For the tests: who can be seen in which vehicle on this PC.</summary>
        internal string Dump()
        {
            var l = new List<string>();
            foreach (var v in Object.FindObjectsByType<VehicleDriverVisual>(FindObjectsSortMode.None))
            {
                var driver = Traverse.Create(v).Field("_driver").GetValue<GameObject>();
                passengers.TryGetValue(v, out Passenger[] all);
                bool d = driver != null && driver.activeInHierarchy;
                string r = all == null ? "" : string.Concat(all.Where(p => p != null && p.Figure != null && p.Figure.activeInHierarchy).Select(p => Inside(v.GetComponent<VehicleEnterExit>(), v, p) ? " passenger" : " passenger-outside"));
                if (d || r != "") l.Add(SaveableIdentity.IdFor(v.GetComponent<VehicleEnterExit>()) + (d ? " driver" : "") + r);
            }
            l.Sort(string.CompareOrdinal);
            return string.Join("\n", l);
        }

        [HarmonyPatch(typeof(VehicleDriverVisual), "LateUpdate")]
        private static class FigurePatch
        {
            private static bool Prefix(VehicleDriverVisual __instance, VehicleEnterExit ____vee, ref GameObject ____driver, GameObject ____cockpit, ref bool ____shown, Transform ____handRig, Quaternion ____wheelRest, Quaternion ____rigRest)
            {
                WorldSync s = WorldSync.Current;
                if (s == null || !s.Live || ____vee == null) return true;
                bool cockpit = ____cockpit != null && ____cockpit.activeInHierarchy;
                s.Seats.Show(__instance, ____vee, cockpit);
                if (____vee.IsOccupied || cockpit || !s.Vehicles.HasDriver(____vee)) return true; // The game itself shows this player, or nobody.
                if (____driver == null)
                {
                    AccessTools.Method(typeof(VehicleDriverVisual), "Build").Invoke(__instance, null);
                    ____driver = Traverse.Create(__instance).Field("_driver").GetValue<GameObject>();
                    ____handRig = Traverse.Create(__instance).Field("_handRig").GetValue<Transform>();
                    if (____driver == null) return true;
                }
                ____shown = true;
                if (!____driver.activeSelf) ____driver.SetActive(true);
                if (____handRig != null && __instance.steeringWheel != null)
                    ____handRig.localRotation = Quaternion.Slerp(Quaternion.identity, __instance.steeringWheel.localRotation * Quaternion.Inverse(____wheelRest), __instance.handFollow) * ____rigRest;
                return false;
            }
        }
    }
}
