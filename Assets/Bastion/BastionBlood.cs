using UnityEngine;
using System.Collections.Generic;

namespace HelloWorldRoom
{
    // Bounded pool, two shared meshes and the ordinary lit Field Kit material.
    // Impacts scatter droplets, some settle on the floor and shrink away.
    internal sealed class BastionBlood
    {
        private struct Drop
        {
            public Vector3 point, velocity;
            public float size, life;
            public bool resting;
        }

        private readonly Drop[] drops = new Drop[72];
        private readonly MaterialPropertyBlock block = new();
        private readonly Mesh bead, stain;
        private int cursor;

        public BastionBlood()
        {
            bead = Resources.GetBuiltinResource<Mesh>("Sphere.fbx");
            stain = MakeStain();
            block.SetVector("_WoundA", new Vector4(0, 0, 0, -1));
        }

        internal void Release() => Object.Destroy(stain);

        // A flat, irregular main mark with a few much smaller satellite drops.
        private static Mesh MakeStain()
        {
            var points = new List<Vector3>();
            var triangles = new List<int>();
            void Patch(float x, float z, float size, int count)
            {
                int root = points.Count;
                points.Add(new Vector3(x, 0, z));
                for (int i = 0; i < count; ++i)
                {
                    float angle = 2 * Mathf.PI * i / count;
                    float r = size * (1 + .21f * Mathf.Cos(i * 5.3f) + .16f * Mathf.Sin(i * 1.94f));
                    points.Add(new Vector3(x + r * Mathf.Sin(angle), 0, z + r * Mathf.Cos(angle)));
                    triangles.Add(root);
                    triangles.Add(root + i + 1);
                    triangles.Add(root + (i + 1) % count + 1);
                }
            }
            Patch(0, 0, .49f, 35);
            Patch(.48f, .52f, .095f, 9);
            Patch(-.32f, .73f, .066f, 8);
            Patch(-.53f, -.39f, .145f, 13);
            Patch(.29f, -.82f, .047f, 8);
            var mesh = new Mesh { name = "Droplet contact", hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(points);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        internal void Spray(Vector3 point, Vector3 direction)
        {
            for (int i = 0; i < 16; ++i)
            {
                var velocity = Random.insideUnitSphere * 2.45f + Vector3.up * .86f -
                    direction * Random.Range(.32f, 2.1f);
                Add(point, velocity, Random.Range(.012f, .039f), i % 3 == 0 ? 14 : .45f);
            }
        }

        internal void Drip(Vector3 point) =>
            Add(point, Random.insideUnitSphere * .26f, Random.Range(.028f, .055f), 13);

        private void Add(Vector3 position, Vector3 velocity, float size, float life)
        {
            drops[cursor] = new Drop { point = position, velocity = velocity, size = size, life = life };
            cursor = (cursor + 1) % drops.Length;
        }

        internal void Draw(RenderParams render, float dt)
        {
            render.matProps = block;
            for (int i = 0; i < drops.Length; ++i)
            {
                ref Drop d = ref drops[i];
                if (d.life <= 0) continue;
                d.life -= dt;
                if (!d.resting)
                {
                    d.velocity.y -= 15.26f * dt;
                    var motion = d.velocity * dt;
                    if (Physics.Raycast(d.point, motion, out var hit, motion.magnitude,
                            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                        !hit.collider.TryGetComponent<BastionGuard>(out _) && hit.collider is not CharacterController)
                    {
                        if (hit.normal.y < .95f || hit.point.y > .05f) { d.life = 0; continue; }
                        d.point = hit.point;
                        d.resting = true;
                    }
                    else d.point += motion;
                    if (d.point.y <= 0)
                    {
                        d.point.y = 0;
                        d.resting = true;
                    }
                }
                var rotation = d.resting ? Quaternion.Euler(0, i * 137f, 0) : Quaternion.LookRotation(d.velocity);
                Vector3 scale = d.resting ? new Vector3(1.6f, 1, 2.1f) : new Vector3(.74f, .74f, 1.65f);
                var point = d.resting ? d.point + Vector3.up * .004f : d.point;
                float size = d.size * Mathf.Clamp01(d.life * 6);
                if (size > .0001f)
                    Graphics.RenderMesh(render, d.resting ? stain : bead, 0, Matrix4x4.TRS(point, rotation, scale * size));
            }
        }
    }
}
