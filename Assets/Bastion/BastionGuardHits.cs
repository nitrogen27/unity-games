using UnityEngine;

namespace HelloWorldRoom
{
    // Collision capsules are for locomotion. A pistol round can go between the
    // legs, clip a moving hand, or reach a guard lying behind another guard.
    public sealed partial class BastionGuard
    {
        internal enum Region { Head, Chest, LeftArm, RightArm, LeftLeg, RightLeg }

        internal sealed class Part
        {
            public readonly Region region;
            private readonly MeshRenderer renderer;
            private readonly Bounds bounds;
            private readonly Vector3[] vertices;
            private readonly int[] indices;
            // Where it has been hit, in its own space, and when.
            private readonly Vector4[] wounds = new Vector4[4], opened = new Vector4[4];
            private int next;

            public Part(Transform bone, Region region)
            {
                this.region = region;
                renderer = bone.GetComponent<MeshRenderer>();
                var mesh = bone.GetComponent<MeshFilter>().sharedMesh;
                vertices = mesh.vertices;
                indices = mesh.triangles;
                bounds = mesh.bounds;
            }

            // Do the triangle test only on a click and only inside the local
            // bounds. Keep the unnormalised direction for world-space distance.
            public bool Trace(Ray shot, ref float nearest) => Cross(shot, false, ref nearest);

            // The nearest triangle short of `distance`, or the farthest past it.
            private bool Cross(Ray shot, bool farthest, ref float distance)
            {
                Matrix4x4 inverse = renderer.transform.worldToLocalMatrix;
                var origin = inverse.MultiplyPoint3x4(shot.origin);
                var dir = inverse.MultiplyVector(shot.direction);
                if (!bounds.IntersectRay(new Ray(origin, dir))) return false;

                bool found = false;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    Vector3 a = vertices[indices[i]];
                    Vector3 ab = vertices[indices[i + 1]] - a, ac = vertices[indices[i + 2]] - a;
                    Vector3 p = Vector3.Cross(dir, ac);
                    float det = Vector3.Dot(ab, p);
                    if (Mathf.Abs(det) < 1e-9f) continue;
                    Vector3 s = origin - a;
                    float u = Vector3.Dot(s, p) / det;
                    if (u < 0 || u > 1) continue;
                    Vector3 q = Vector3.Cross(s, ab);
                    float v = Vector3.Dot(dir, q) / det;
                    if (v < 0 || u + v > 1) continue;
                    float t = Vector3.Dot(ac, q) / det;
                    if (farthest ? t <= distance : t <= 0 || t >= distance) continue;
                    distance = t;
                    found = true;
                }
                return found;
            }

            // The hole where the round went in and, if it went through this
            // piece, the wider one where it came out.
            // Returns where the blood leaves the far side.
            public Vector3 Mark(Vector3 point, Vector3 direction)
            {
                float size = region == Region.Chest ? .1f : .07f;
                Open(point, size);
                float far = .09f;                    // clear of the entry itself
                var on = new Ray(point - direction * .05f, direction);
                bool through = Cross(on, true, ref far);
                Vector3 exit = through ? on.GetPoint(far) : point + direction * .3f;
                if (through) Open(exit, size * 1.4f);

                var block = new MaterialPropertyBlock();
                renderer.GetPropertyBlock(block);
                block.SetVectorArray("_Wounds", wounds);
                block.SetVectorArray("_Opened", opened);
                renderer.SetPropertyBlock(block);
                return exit;
            }

            private void Open(Vector3 point, float size)
            {
                Vector3 p = renderer.transform.InverseTransformPoint(point);
                wounds[next] = new Vector4(p.x, p.y, p.z, size);
                opened[next] = new Vector4(Time.timeSinceLevelLoad, 0, 0, 0);
                next = (next + 1) % wounds.Length;
            }
        }

        private Part[] parts;
        private int health = 100;
        private int badLeg, badArm;
        private float hurt, fall, collapse, lastDrop;
        private int hitSide;
        private bool grounded;
        private Quaternion restFacing;
        private CapsuleCollider body;

        private void Awake()
        {
            body = GetComponent<CapsuleCollider>();
            parts = new[]
            {
                new Part(mask, Region.Head), new Part(jacket, Region.Chest),
                new Part(left.sleeve, Region.LeftArm), new Part(left.cuff, Region.LeftArm), new Part(left.glove, Region.LeftArm),
                new Part(right.sleeve, Region.RightArm), new Part(right.cuff, Region.RightArm), new Part(right.glove, Region.RightArm),
                new Part(left.thigh, Region.LeftLeg), new Part(left.gaiter, Region.LeftLeg), new Part(left.boot, Region.LeftLeg),
                new Part(right.thigh, Region.RightLeg), new Part(right.gaiter, Region.RightLeg), new Part(right.boot, Region.RightLeg)
            };
            voice = gameObject.AddComponent<AudioSource>();
            voice.playOnAwake = false;
            voice.spatialBlend = 1;
            voice.minDistance = 5;
            voice.maxDistance = 40;
        }

        internal Part Trace(Ray shot, ref float nearest)
        {
            Part result = null;
            if (health > 0 && isActiveAndEnabled)
                foreach (Part part in parts)
                    if (part.Trace(shot, ref nearest)) result = part;
            return result;
        }

        internal Vector3 TakeHit(Part part, Vector3 point, Vector3 shooter)
        {
            Vector3 exit = part.Mark(point, (point - shooter).normalized);
            hitSide = transform.InverseTransformPoint(point).x < 0 ? -1 : 1;
            hurt = 1;
            cooldown = Mathf.Max(.64f, cooldown);
            burst = 0;
            reaction = Time.time + .35f;
            shove = transform.InverseTransformDirection((point - shooter).normalized);
            flinch = 1;
            Remember(shooter);
            awareness = 1;
            squad.Report(this, known);
            switch (part.region)
            {
                case Region.Head:
                    health = 0;
                    break;
                case Region.Chest:
                    health -= 42;
                    break;
                case Region.LeftLeg:
                case Region.RightLeg:
                    if (badLeg != 0) grounded = true;
                    badLeg = part.region == Region.LeftLeg ? -1 : 1;
                    health -= 29;
                    break;
                default:
                    badArm = part.region == Region.LeftArm ? -1 : 1;
                    health -= 23;
                    break;
            }

            if (health <= 26) grounded = true;
            if (grounded)
            {
                if (fall == 0) restFacing = FloorFacing(shooter - transform.position);
                state = health > 0 ? State.Down : State.Dead;
                if (health <= 0) body.enabled = false;
                return exit;
            }

            // A wounded guard has to move even when no hard cover is in reach.
            Retreat();
            return exit;
        }

        // Prefer falling toward the attacker, but keep the head and boots
        // inside the room when knocked down beside a wall.
        private Quaternion FloorFacing(Vector3 toward)
        {
            toward.y = 0;
            var facing = toward.sqrMagnitude > .01f ? Quaternion.LookRotation(toward) : transform.rotation;
            for (int i = 0; i < 10; ++i)
            {
                int step = (i + 1) / 2 * (i % 2 == 0 ? 1 : -1);
                var candidate = Quaternion.Euler(0, 20 * step, 0) * facing;
                Vector3 axis = candidate * Vector3.forward;
                // Room for the head and boots, and beside him for arms and carbine.
                Vector3 side = candidate * Vector3.right * .8f;
                if (navigation.Clear(transform.position, transform.position - axis * 1.24f, false, .36f) &&
                    navigation.Clear(transform.position, transform.position + axis * 1.19f, false, .36f) &&
                    (i > 7 || navigation.Clear(transform.position, transform.position + side, false, .2f) &&
                        navigation.Clear(transform.position, transform.position - side, false, .2f)))
                    return candidate;
            }
            return facing;
        }
    }
}
