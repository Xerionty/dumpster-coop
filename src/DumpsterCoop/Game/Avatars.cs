using System.Collections.Generic;
using System.Reflection;
using DDS.FirstPerson;
using DDS.Vehicles;
using DumpsterCoop.Net;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace DumpsterCoop.Game
{
    /// <summary>Shows the other players, using a stripped copy of the game's own player body.</summary>
    internal sealed class Avatars
    {
        private sealed class Avatar
        {
            public GameObject Root;
            public Animator Anim;
            public float Speed;
            public Transform Head;
            public string Holding = "";
            public GameObject Held;
            public float NextLook;
        }

        private const float SnapDistance = 8f;
        private static readonly int SpeedHash = Animator.StringToHash("Speed");
        private readonly Dictionary<int, Avatar> all = new Dictionary<int, Avatar>();
        private readonly List<int> gone = new List<int>();
        private bool warned;
        private static readonly Dictionary<Renderer, Material[]> clothes = new Dictionary<Renderer, Material[]>();

        [HarmonyPatch(typeof(PlayerBody), "GolgeMalzemesi")]
        private static class ClothesPatch
        {
            private static void Prefix(PlayerBody __instance)
            {
                foreach (var gone in new List<Renderer>(clothes.Keys)) if (gone == null) clothes.Remove(gone);
                foreach (var m in __instance.GetComponentsInChildren<SkinnedMeshRenderer>(true)) clothes[m] = m.sharedMaterials;
            }
        }

        /// <summary>Friends leave footprints and tyre tracks in the snow too. The game only looks at this player and the townspeople.</summary>
        [HarmonyPatch(typeof(KarIzleri), "Yayalar")]
        private static class TracksPatch
        {
            private static readonly MethodInfo Foot = AccessTools.Method(typeof(KarIzleri), "Ayak"), Wheel = AccessTools.Method(typeof(KarIzleri), "Teker");
            private static readonly Dictionary<VehicleEnterExit, WheelCollider[]> wheels = new Dictionary<VehicleEnterExit, WheelCollider[]>();
            private static void Postfix(KarIzleri __instance)
            {
                Driver d = Driver.Instance;
                if (d == null || d.Sync == null || !d.Sync.Live) return;
                foreach (var kv in d.Avatars.all)
                    if (kv.Value.Root != null && kv.Value.Anim.gameObject.activeSelf) Foot.Invoke(__instance, new object[] { -10 - kv.Key, kv.Value.Root.transform.position + Vector3.up * 0.02f, 1f });
                foreach (var car in d.Sync.Vehicles.DrivenElsewhere())
                {
                    if (!wheels.TryGetValue(car.Key, out WheelCollider[] w)) wheels[car.Key] = w = (car.Key.BodyTransform != null ? car.Key.BodyTransform : car.Key.transform).GetComponentsInChildren<WheelCollider>();
                    foreach (WheelCollider x in w)
                    {
                        if (x == null) continue;
                        x.GetWorldPose(out Vector3 at, out _);
                        Wheel.Invoke(__instance, new object[] { -100 - x.GetInstanceID() % 100000, at - Vector3.up * (x.radius - 0.02f), 0.22f });
                    }
                }
            }
        }

        internal int Count => all.Count;

        internal void Tick(IReadOnlyDictionary<int, Remote> remotes, Objects objects)
        {
            gone.Clear();
            foreach (var kv in all)
                if (!remotes.ContainsKey(kv.Key) || kv.Value.Root == null) gone.Add(kv.Key);
            foreach (int id in gone) { if (all[id].Root != null) Object.Destroy(all[id].Root); all.Remove(id); }

            foreach (var r in remotes.Values)
            {
                if (!r.HasPose) continue;
                var target = new Vector3(r.Pose.X, r.Pose.Y, r.Pose.Z);
                if (!all.TryGetValue(r.Id, out var a))
                {
                    a = Create(r);
                    if (a == null) return;
                    all[r.Id] = a;
                    a.Root.transform.position = target;
                }
                float k = 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime);
                Transform t = a.Root.transform;
                t.position = Vector3.Distance(t.position, target) > SnapDistance ? target : Vector3.Lerp(t.position, target, k);
                t.rotation = Quaternion.Slerp(t.rotation, Quaternion.Euler(0f, r.Pose.Yaw, 0f), k);
                a.Anim.gameObject.SetActive(!r.Pose.Driving); // Inside the car.
                a.Speed = Mathf.Lerp(a.Speed, r.Pose.Speed, k);
                if (!r.Pose.Driving) a.Anim.SetFloat(SpeedHash, a.Speed);
                if (Time.unscaledTime >= a.NextLook) { a.NextLook = Time.unscaledTime + 0.2f; ShowHeld(a, r.Id, objects); }
                if (a.Held != null) a.Held.SetActive(!r.Pose.Driving);
            }
        }

        /// <summary>Puts a copy of what a player holds in front of their chest.</summary>
        private static void ShowHeld(Avatar a, int id, Objects objects)
        {
            string now = objects.HoldingKey(id);
            if (now == a.Holding) return;
            a.Holding = now;
            if (a.Held != null) Object.Destroy(a.Held);
            a.Held = null;
            if (now == "") return;
            var box = new GameObject("Held");
            box.SetActive(false); // Nothing in the copy may wake up before it is stripped.
            box.transform.SetParent(a.Root.transform, false);
            GameObject copy = objects.BuildHeld(id, box.transform);
            if (copy == null) { Object.Destroy(box); return; }
            foreach (var t in copy.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = 0;
            copy.transform.localRotation = Quaternion.identity;
            copy.transform.localPosition = Vector3.zero;
            box.SetActive(true);
            a.Held = box;
            // Measure along the player's own axes, so that long things point forward at the right distance.
            Quaternion turn = a.Root.transform.rotation;
            a.Root.transform.rotation = Quaternion.identity;
            Bounds b = default;
            bool any = false;
            foreach (var m in copy.GetComponentsInChildren<Renderer>())
            {
                if (!(m is MeshRenderer) && !(m is SkinnedMeshRenderer)) { m.enabled = false; continue; }
                if (any) b.Encapsulate(m.bounds); else b = m.bounds;
                any = true;
            }
            if (any)
            {
                Transform hips = a.Anim.isHuman ? a.Anim.GetBoneTransform(HumanBodyBones.Hips) : null;
                float waist = hips != null ? hips.position.y - a.Root.transform.position.y : 1f;
                // In front of the belly. Tall things stay above the ground.
                var want = new Vector3(0f, Mathf.Max(waist - 0.05f, waist - 0.85f + b.extents.y), 0.28f + b.extents.z);
                copy.transform.position += a.Root.transform.position + want - b.center;
            }
            a.Root.transform.rotation = turn;
        }

        /// <summary>Height of the head above the player's position: this player's own body, then every other one as shown here.</summary>
        internal string DumpHeights()
        {
            var l = new List<string>();
            Animator own = GameWorld.Player.GetComponentInChildren<PlayerBody>(true).GetComponent<Animator>();
            void Put(Animator a, float y) => l.Add((a.GetBoneTransform(HumanBodyBones.Head).position.y - y).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " " +
                (a.GetBoneTransform(HumanBodyBones.LeftFoot).position.y - y).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
            Put(own, GameWorld.Player.transform.position.y);
            foreach (Avatar a in all.Values) Put(a.Anim, a.Root.transform.position.y);
            return string.Join("\n", l);
        }

        internal Transform AnyBody() { foreach (Avatar a in all.Values) return a.Root.transform; return null; }

        internal string DumpClothes()
        {
            var l = new List<string>();
            foreach (Avatar a in all.Values) foreach (var m in a.Anim.GetComponentsInChildren<SkinnedMeshRenderer>(true)) foreach (Material x in m.sharedMaterials) l.Add(m.name + " " + (x == null ? "none" : x.name + " " + x.shader.name));
            return string.Join("\n", l);
        }

        internal string DumpHeld()
        {
            var l = new List<string>();
            foreach (var kv in all)
            {
                GameObject h = kv.Value.Held;
                Transform t = h == null || h.transform.childCount == 0 ? null : h.transform.GetChild(0);
                l.Add(kv.Key + " " + (t == null ? "nothing" : t.name + " renderers " + t.GetComponentsInChildren<Renderer>().Length +
                    " scripts " + t.GetComponentsInChildren<MonoBehaviour>(true).Length + " colliders " + t.GetComponentsInChildren<Collider>(true).Length));
            }
            return string.Join("\n", l);
        }

        private Avatar Create(Remote r)
        {
            FirstPersonController me = GameWorld.Player;
            PlayerBody source = me == null ? null : me.GetComponentInChildren<PlayerBody>(true);
            if (source == null)
            {
                if (!warned) Plugin.Out.LogWarning("no player body found to copy");
                warned = true;
                return null;
            }
            var root = new GameObject("CoopPlayer" + r.Id);
            root.SetActive(false); // Nothing in the copy may wake up before it is stripped.
            GameObject body = Object.Instantiate(source.gameObject, root.transform);
            body.SetActive(true);

            var f = Traverse.Create(source);
            // The game makes its player smaller through the object above the body. The copy does not have that object.
            Transform above = source.transform.parent;
            body.transform.localScale = source.transform.lossyScale;
            body.transform.localPosition = Vector3.Scale(f.Field("baseLocalPos").GetValue<Vector3>(), above == null ? Vector3.one : above.lossyScale);
            body.transform.localRotation = source.transform.localRotation;
            // The local player's head is shrunk so the camera does not see it. Give the copy its real size back.
            var head = Traverse.Create(body.GetComponent<PlayerBody>()).Field("headBone").GetValue<Transform>();
            if (head != null) head.localScale = f.Field("headScale").GetValue<Vector3>();

            foreach (var c in body.GetComponentsInChildren<MonoBehaviour>(true)) if (c != null) Object.DestroyImmediate(c);
            foreach (var c in body.GetComponentsInChildren<Joint>(true)) Object.DestroyImmediate(c);
            foreach (var c in body.GetComponentsInChildren<Rigidbody>(true)) Object.DestroyImmediate(c);
            foreach (var c in body.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c);
            foreach (var c in body.GetComponentsInChildren<AudioListener>(true)) Object.DestroyImmediate(c);
            foreach (var c in body.GetComponentsInChildren<AudioSource>(true)) Object.DestroyImmediate(c);
            foreach (var c in body.GetComponentsInChildren<Camera>(true)) Object.DestroyImmediate(c);
            foreach (var t in body.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = 0;
            // Since 1.3.0 this body only throws a shadow, with a material that shows nothing else. Friends wear the real clothes.
            var worn = source.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var copied = body.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int i = 0; i < worn.Length && i < copied.Length; i++) if (clothes.TryGetValue(worn[i], out Material[] m)) copied[i].sharedMaterials = m;
            int meshes = 0;
            foreach (var m in body.GetComponentsInChildren<Renderer>(true)) { m.shadowCastingMode = ShadowCastingMode.On; meshes++; }

            var anim = body.GetComponent<Animator>();
            anim.applyRootMotion = false;
            root.SetActive(true);
            Plugin.Out.LogInfo("showing " + r.Name + " (" + meshes + " renderers)");
            return new Avatar { Root = root, Anim = anim, Head = anim.isHuman ? anim.GetBoneTransform(HumanBodyBones.Head) : null };
        }

        internal bool TryHead(int id, out Vector3 at)
        {
            at = default;
            if (!all.TryGetValue(id, out var a) || a.Root == null) return false;
            at = (a.Head != null ? a.Head.position + Vector3.up * 0.35f : a.Root.transform.position + Vector3.up * 2f);
            return true;
        }

        internal void Clear()
        {
            foreach (var a in all.Values) if (a.Root != null) Object.Destroy(a.Root);
            all.Clear();
        }
    }
}
