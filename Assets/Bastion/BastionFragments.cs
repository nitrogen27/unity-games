using System.Collections.Generic;
using UnityEngine;

namespace HelloWorldRoom
{
    // Short lived, non-blocking pieces. They use the existing material atlas.
    [System.Serializable]
    internal sealed class BastionFragments
    {
        public enum Kind { Wood, Bed, Kit, Tin, Metal }
        [SerializeField] private Mesh splinter, scrap, fabric, enamel, brass;
        private struct Piece
        {
            public Mesh mesh;
            public Vector3 position, velocity, axis, size;
            public Quaternion rotation;
            public float remaining, spin;
        }

        private readonly List<Piece> live = new(96);

        private Mesh Surface(Kind kind, int index) => kind switch
        {
            Kind.Wood => index % 8 == 7 ? scrap : splinter,
            Kind.Bed => index % 2 == 0 ? fabric : scrap,
            Kind.Kit => index % 3 == 2 ? scrap : fabric,
            Kind.Tin => index % 4 == 3 ? brass : enamel,
            _ => index % 2 == 0 ? scrap : brass
        };

        public void Chips(Vector3 point, Vector3 normal, Kind kind)
        {
            for (int i = 0; i < 7; ++i)
            {
                var velocity = normal * Random.Range(1.5f, 4f) + Random.insideUnitSphere * 1.65f;
                Add(Surface(kind, i), point + normal * .015f, velocity,
                    new Vector3(.016f, .022f, Random.Range(.046f, .135f)), .38f);
            }
        }

        public void Shatter(Transform model, Kind kind, Vector3 shot)
        {
            Bounds box = model.GetComponent<MeshFilter>().sharedMesh.bounds;
            bool large = kind == Kind.Bed || kind == Kind.Wood;
            for (int i = 0; i < (large ? 30 : 14); ++i)
            {
                Vector3 side = Random.insideUnitSphere;
                Vector3 position = model.TransformPoint(box.center + Vector3.Scale(side, box.extents));
                Vector3 velocity = side * 4 + Vector3.up * Random.Range(1f, 3.5f) + shot * 1.2f;
                Vector3 size = new Vector3(Random.Range(.035f, .10f), Random.Range(.06f, .18f), Random.Range(.16f, .72f));
                Add(Surface(kind, i), position, velocity, large ? size : size * .32f, Random.Range(.8f, 1.6f));
            }
        }

        private void Add(Mesh mesh, Vector3 position, Vector3 velocity, Vector3 size, float life)
        {
            live.Add(new Piece
            {
                mesh = mesh, position = position, velocity = velocity, size = size, remaining = life,
                rotation = Random.rotationUniform, axis = Random.onUnitSphere, spin = Random.Range(240f, 920f)
            });
        }

        public void Tick(RenderParams render, float dt)
        {
            for (int i = live.Count - 1; i >= 0; --i)
            {
                Piece p = live[i];
                p.remaining -= dt;
                if (p.remaining <= 0)
                {
                    live[i] = live[^1];
                    live.RemoveAt(live.Count - 1);
                    continue;
                }

                if (p.spin > 0)
                {
                    p.velocity.y -= 15.26f * dt;
                    var step = p.velocity * dt;
                    if (Physics.Raycast(p.position, step, out var hit, step.magnitude + p.size.x * .5f,
                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    {
                        p.position = hit.point + hit.normal * (p.size.x * .5f + .002f);
                        p.velocity = Vector3.Reflect(p.velocity, hit.normal) * .32f;
                        p.spin *= .45f;
                        if (hit.normal.y > .8f && p.velocity.sqrMagnitude < 1)
                        {
                            p.rotation = Quaternion.Euler(0, p.rotation.eulerAngles.y, 90);
                            p.spin = 0;
                        }
                    }
                    else p.position += step;
                    p.rotation = Quaternion.AngleAxis(p.spin * dt, p.axis) * p.rotation;
                }
                live[i] = p;
                var size = p.size * Mathf.Clamp01(6 * p.remaining);
                Graphics.RenderMesh(render, p.mesh, 0, Matrix4x4.TRS(p.position, p.rotation, size));
            }
        }
    }
}
