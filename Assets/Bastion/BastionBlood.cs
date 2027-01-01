using UnityEngine;
using UnityEngine.Rendering;

namespace HelloWorldRoom
{
    // Blood in flight, and what it leaves on the building: spatter on the wall
    // behind a hit, runs down it, drips, and pools that spread under the
    // fallen. The marks are written into the deferred buffers, so nothing here
    // glows: the room's own lamps light it like the stone around it.
    internal sealed class BastionBlood
    {
        // Mist is too fine to fall far or to leave anything where it ends.
        private struct Drop
        {
            public Vector3 point, velocity;
            public float size, life;
            public bool marks, mist;
        }

        // A cloud of the finest spray: it spreads where it was thrown and thins.
        private struct Puff
        {
            public Vector3 point, velocity;
            public float size, shape, turn, age, life;
        }

        // A mark keeps to what it landed on: a door carries it away, a broken
        // crate takes it along.
        private struct Stain
        {
            public Transform on;
            public Matrix4x4 local;
            public MaterialPropertyBlock block;
        }

        private enum Form { Sheet, Pool, Run }

        private static readonly int StainId = Shader.PropertyToID("_Stain");
        private static readonly RaycastHit[] Hits = new RaycastHit[16];

        private readonly Drop[] drops = new Drop[960];
        private readonly Matrix4x4[] flying = new Matrix4x4[960];
        private readonly Stain[] stains = new Stain[220];
        private readonly Stain[] pools = new Stain[8];
        private readonly Puff[] puffs = new Puff[128];
        private readonly Matrix4x4[] hazing = new Matrix4x4[128];
        private readonly Material marks, liquid, haze;
        private readonly Mesh quad, bead, card;
        private int nextDrop, nextStain, nextPool, nextPuff;

        public BastionBlood(Material marks, Material liquid, Material haze)
        {
            this.marks = marks;
            this.liquid = liquid;
            this.haze = haze;
            quad = MakeQuad();
            bead = MakeBead();
            card = MakeCard();
        }

        internal void Release()
        {
            Object.Destroy(quad);
            Object.Destroy(bead);
            Object.Destroy(card);
        }

        // Most goes out of the far side, fast and fine; a little comes back
        // toward the gun. A head throws far more than a limb.
        internal void Spray(Vector3 entry, Vector3 exit, Vector3 direction, bool head)
        {
            direction.Normalize();
            // Back to a wall there is no far side to come out of.
            if (Solid(entry, direction, Vector3.Distance(entry, exit) + .06f, out var behind))
                exit = behind.point - direction * .02f;
            int count = head ? 360 : 230;
            for (int i = 0; i < count; ++i)
            {
                bool back = i % 5 == 0, heavy = i % 17 == 0;
                Vector3 velocity = (back ? -direction : direction) * Random.Range(.3f, back ? 2.4f : heavy ? 3.4f : 5.2f)
                    + Random.insideUnitSphere * (back ? 1.4f : 1.25f) + Vector3.up * Random.Range(.2f, 1.2f);
                // Nearly all of it very fine, and a few heavy drops.
                float pick = Random.value;
                float size = heavy ? Random.Range(.013f, .024f) : Mathf.Lerp(.0035f, .013f, pick * pick * pick);
                Launch(back ? entry : exit, velocity, size, heavy || i % 7 == 0);
            }
            // The haze that hangs for a moment on both sides: specks, and the
            // cloud they hang in.
            for (int i = 0, fine = head ? 220 : 140; i < fine; ++i)
            {
                bool back = i % 3 == 0;
                Vector3 velocity = (back ? -direction : direction) * Random.Range(.1f, 2.6f) + Random.insideUnitSphere * 1.5f;
                Launch((back ? entry : exit) + Random.insideUnitSphere * .05f, velocity, Random.Range(.003f, .007f),
                    false, true, Random.Range(.18f, .5f));
            }
            for (int i = 0, clouds = head ? 26 : 14; i < clouds; ++i)
            {
                bool back = i % 4 == 0;
                puffs[nextPuff] = new Puff
                {
                    point = (back ? entry : exit) + Random.insideUnitSphere * .04f,
                    velocity = (back ? -direction : direction) * Random.Range(.2f, 2.4f) + Random.insideUnitSphere * .55f,
                    size = Random.Range(.07f, .14f) * (head ? 1.25f : 1),
                    shape = Random.Range(.7f, 1.3f),
                    turn = Random.Range(0, 360f),
                    life = Random.Range(.22f, .6f)
                };
                nextPuff = (nextPuff + 1) % puffs.Length;
            }
            Splash(entry, direction, head);
        }

        internal void Drip(Vector3 point) =>
            Launch(point + Random.insideUnitSphere * .06f, Random.insideUnitSphere * .22f, Random.Range(.026f, .04f), true);

        // Under a body that has come to rest, on the floor it stood on; smaller
        // by a ledge or a step.
        internal void Pool(Vector3 body, float ground)
        {
            body.y = ground + .5f;
            if (!Solid(body, Vector3.down, 1, out var floor) || Mathf.Abs(floor.point.y - ground) > .12f) return;
            float spin = Random.Range(0, 2 * Mathf.PI), size = Random.Range(2.7f, 3.3f);
            while (size > .9f && !Level(body, floor.point.y, size * .36f)) size *= .75f;
            Leave(pools, ref nextPool, floor.collider.transform, floor.point, floor.normal,
                new Vector3(Mathf.Sin(spin), 0, Mathf.Cos(spin)), new Vector2(size, size), Form.Pool, Random.Range(0, 90f), 1);
        }

        private static bool Level(Vector3 middle, float height, float reach)
        {
            for (int i = 0; i < 4; ++i)
            {
                Vector3 side = new Vector3(i == 0 ? reach : i == 1 ? -reach : 0, 0, i == 2 ? reach : i == 3 ? -reach : 0);
                if (!Solid(middle + side, Vector3.down, 1, out var at) || Mathf.Abs(at.point.y - height) > .06f) return false;
            }
            return true;
        }

        private void Launch(Vector3 point, Vector3 velocity, float size, bool marking, bool mist = false, float life = 1.6f)
        {
            drops[nextDrop] = new Drop { point = point, velocity = velocity, size = size, life = life, marks = marking, mist = mist };
            nextDrop = (nextDrop + 1) % drops.Length;
        }

        // What the round carries on into the wall, and some to the floor below.
        private void Splash(Vector3 point, Vector3 direction, bool head)
        {
            for (int i = 0; i < 3; ++i)
            {
                Vector3 way = i == 0 ? direction : (direction + Random.insideUnitSphere * .3f).normalized;
                if (!Solid(point, way, 5.5f, out var hit)) continue;
                float far = hit.distance / 5.5f;
                float half = (i == 0 ? Random.Range(.54f, .74f) : Random.Range(.22f, .36f))
                    * (head ? 1.3f : 1) * Mathf.Lerp(1.1f, .65f, far);
                // The fan opens away from the wound; met head on, it is flung up.
                Vector3 up = Vector3.ProjectOnPlane(way + Vector3.up * .55f + Random.insideUnitSphere * .25f, hit.normal);
                if (up.sqrMagnitude < .02f) up = Vector3.ProjectOnPlane(Vector3.forward, hit.normal);
                up.Normalize();
                if (!Fit(hit, up, ref half, out Vector3 centre)) continue;
                Leave(stains, ref nextStain, hit.collider.transform, centre, hit.normal, up, new Vector2(half, half) * 2,
                    Form.Sheet, Random.Range(0, 4), Mathf.Lerp(1, .7f, far));
                if (Mathf.Abs(hit.normal.y) < .3f)
                    for (int k = 0; k < (i == 0 ? 4 : 1); ++k)
                        Run(hit, half);
            }
            if (Solid(point + direction * Random.Range(.25f, .8f), Vector3.down, 4, out var floor) && floor.normal.y > .9f)
            {
                float half = Random.Range(.3f, .45f) * (head ? 1.35f : 1);
                Vector3 up = Vector3.ProjectOnPlane(direction, floor.normal).normalized;
                if (up.sqrMagnitude > .5f && Fit(floor, up, ref half, out Vector3 centre))
                    Leave(stains, ref nextStain, floor.collider.transform, centre, floor.normal, up, new Vector2(half, half) * 2,
                        Form.Sheet, Random.Range(0, 4), .85f);
            }
        }

        // A run creeps down from somewhere in the splash, as far as the wall goes.
        private void Run(RaycastHit wall, float half)
        {
            Vector3 up = Vector3.ProjectOnPlane(Vector3.up, wall.normal).normalized;
            Vector3 side = Vector3.Cross(wall.normal, up);
            Vector3 from = wall.point + side * (Random.Range(-.6f, .6f) * half) + up * (Random.Range(-.1f, .6f) * half);
            if (!Solid(from + wall.normal * .06f, -wall.normal, .1f, out var at)) return;
            float length = Random.Range(.22f, .85f), width = Random.Range(.045f, .085f);
            if (Solid(at.point + wall.normal * .02f, -up, length, out var end)) length = end.distance;
            if (length < .08f) return;
            Leave(stains, ref nextStain, at.collider.transform, at.point - up * (length * .5f), wall.normal, up,
                new Vector2(width, length), Form.Run, Random.Range(0, 90f), Random.Range(.8f, 1));
        }

        // The square is moved so that its origin, low on the sheet, sits on the
        // wound's line, and shrunk until all of it lies on the surface.
        private static bool Fit(RaycastHit hit, Vector3 up, ref float half, out Vector3 centre)
        {
            Vector3 side = Vector3.Cross(hit.normal, up);
            for (; half > .045f; half *= .7f)
            {
                centre = hit.point + up * (half * .55f);
                bool held = true;
                for (int i = 0; i < 4 && held; ++i)
                {
                    Vector3 corner = centre + (side * ((i & 1) * 1.8f - .9f) + up * ((i >> 1) * 1.8f - .9f)) * half;
                    held = Solid(corner + hit.normal * .07f, -hit.normal, .12f, out var under)
                        && Vector3.Dot(under.normal, hit.normal) > .9f;
                }
                if (held) return true;
            }
            centre = hit.point;
            return false;
        }

        private static void Leave(Stain[] ring, ref int next, Transform on, Vector3 point, Vector3 normal, Vector3 up,
            Vector2 size, Form form, float seed, float strength)
        {
            ref Stain stain = ref ring[next];
            next = (next + 1) % ring.Length;
            var world = Matrix4x4.TRS(point + normal * .0015f, Quaternion.LookRotation(up, normal), new Vector3(size.x, 1, size.y));
            stain.on = on;
            stain.local = on.worldToLocalMatrix * world;
            stain.block ??= new MaterialPropertyBlock();
            stain.block.SetVector(StainId, new Vector4((float)form, Time.timeSinceLevelLoad, seed, strength));
        }

        // The building and its furniture, not the people.
        private static bool Solid(Vector3 from, Vector3 way, float reach, out RaycastHit nearest)
        {
            int n = Physics.RaycastNonAlloc(from, way, Hits, reach, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            nearest = default;
            float best = float.PositiveInfinity;
            for (int i = 0; i < n; ++i)
            {
                var c = Hits[i].collider;
                if (Hits[i].distance >= best || c is CharacterController || c.TryGetComponent<BastionGuard>(out _)) continue;
                best = Hits[i].distance;
                nearest = Hits[i];
            }
            return best < float.PositiveInfinity;
        }

        internal void Draw(Camera view, float dt)
        {
            Fly(dt);
            Drift(view, dt);
            var render = new RenderParams(marks)
            {
                camera = view, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true
            };
            Show(pools, ref render);
            Show(stains, ref render);
        }

        private void Show(Stain[] ring, ref RenderParams render)
        {
            for (int i = 0; i < ring.Length; ++i)
            {
                ref Stain stain = ref ring[i];
                if (stain.block == null || !stain.on || !stain.on.gameObject.activeInHierarchy) continue;
                render.matProps = stain.block;
                Graphics.RenderMesh(render, quad, 0, stain.on.localToWorldMatrix * stain.local);
            }
        }

        private void Drift(Camera view, float dt)
        {
            int count = 0;
            float hang = Mathf.Exp(-5 * dt);
            Quaternion facing = view.transform.rotation;
            for (int i = 0; i < puffs.Length; ++i)
            {
                ref Puff p = ref puffs[i];
                if (p.age >= p.life) continue;
                p.age += dt;
                p.velocity *= hang;
                p.velocity.y -= .9f * dt;
                p.point += p.velocity * dt;
                float t = p.age / p.life;
                if (t >= 1) continue;
                float size = p.size * (.5f + 1.5f * Mathf.Sqrt(t));
                // The third scale is not a size: the shader reads it as what is left.
                hazing[count++] = Matrix4x4.TRS(p.point, facing * Quaternion.Euler(0, 0, p.turn),
                    new Vector3(size, size * p.shape, Mathf.Max(.02f, 1 - t * t)));
            }
            if (count == 0) return;
            var render = new RenderParams(haze) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true };
            Graphics.RenderMeshInstanced(render, card, 0, hazing, count);
        }

        private void Fly(float dt)
        {
            int count = 0;
            float drag = Mathf.Exp(-1.1f * dt), hang = Mathf.Exp(-7 * dt);
            for (int i = 0; i < drops.Length; ++i)
            {
                ref Drop d = ref drops[i];
                if (d.life <= 0) continue;
                d.life -= dt;
                d.velocity *= d.mist ? hang : drag;
                d.velocity.y -= (d.mist ? 3.5f : 15.26f) * dt;
                Vector3 step = d.velocity * dt;
                float length = step.magnitude;
                if (!d.mist && length > 1e-5f && Solid(d.point, step / length, length, out var hit))
                {
                    d.life = 0;
                    if (d.marks) Dot(hit, d.velocity, d.size);
                    continue;
                }
                d.point += step;
                float speed = d.velocity.magnitude;
                if (speed < .01f || d.point.y < -6) continue;
                // A streak the length of its own travel while a shutter is open.
                float stretch = Mathf.Clamp(1 + speed * .014f / d.size, 1, 9), thin = d.size * Mathf.Lerp(1, .6f, stretch / 9);
                if (d.mist) thin = d.size * Mathf.Clamp01(d.life * 7);
                flying[count++] = Matrix4x4.TRS(d.point, Quaternion.LookRotation(d.velocity),
                    new Vector3(thin, thin, thin * stretch));
            }
            if (count == 0) return;
            var render = new RenderParams(liquid) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true };
            Graphics.RenderMeshInstanced(render, bead, 0, flying, count);
        }

        // A drop that arrives slantwise leaves a long mark.
        private void Dot(RaycastHit hit, Vector3 velocity, float size)
        {
            Vector3 along = Vector3.ProjectOnPlane(velocity, hit.normal);
            float slant = Mathf.Clamp(velocity.magnitude / Mathf.Max(.01f, Mathf.Abs(Vector3.Dot(velocity, hit.normal))), 1, 3);
            if (along.sqrMagnitude < 1e-4f) along = Vector3.ProjectOnPlane(Random.onUnitSphere, hit.normal);
            float wide = size * Random.Range(3.6f, 6.2f);
            Leave(stains, ref nextStain, hit.collider.transform, hit.point, hit.normal, along.normalized,
                new Vector2(wide, wide * slant), Form.Sheet, Random.Range(4, 8), .95f);
        }

        private static Mesh MakeQuad()
        {
            var mesh = new Mesh { name = "Blood mark", hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = new[] { new Vector3(-.5f, 0, -.5f), new Vector3(-.5f, 0, .5f), new Vector3(.5f, 0, .5f), new Vector3(.5f, 0, -.5f) };
            mesh.uv = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) };
            mesh.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            return mesh;
        }

        // The square a cloud is painted on, upright and facing -Z.
        private static Mesh MakeCard()
        {
            var mesh = new Mesh { name = "Blood haze", hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = new[] { new Vector3(-.5f, -.5f, 0), new Vector3(-.5f, .5f, 0), new Vector3(.5f, .5f, 0), new Vector3(.5f, -.5f, 0) };
            mesh.uv = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) };
            mesh.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            return mesh;
        }

        // A drop one unit across: an octahedron, split once.
        private static Mesh MakeBead()
        {
            Vector3[] corners = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
            int[] faces = { 4, 2, 0, 4, 1, 2, 4, 3, 1, 4, 0, 3, 5, 0, 2, 5, 2, 1, 5, 1, 3, 5, 3, 0 };
            var points = new System.Collections.Generic.List<Vector3>();
            var triangles = new System.Collections.Generic.List<int>();
            for (int f = 0; f < faces.Length; f += 3)
            {
                Vector3 a = corners[faces[f]], b = corners[faces[f + 1]], c = corners[faces[f + 2]];
                Vector3 ab = (a + b).normalized, bc = (b + c).normalized, ca = (c + a).normalized;
                int root = points.Count;
                points.AddRange(new[] { a, ab, ca, ab, b, bc, ca, bc, c, ab, bc, ca });
                for (int i = 0; i < 12; ++i) triangles.Add(root + i);
            }
            // Wind every face outward, whatever the order above gave.
            for (int i = 0; i < triangles.Count; i += 3)
            {
                Vector3 a = points[triangles[i]], b = points[triangles[i + 1]], c = points[triangles[i + 2]];
                if (Vector3.Dot(Vector3.Cross(b - a, c - a), a + b + c) < 0)
                    (triangles[i + 1], triangles[i + 2]) = (triangles[i + 2], triangles[i + 1]);
            }
            var mesh = new Mesh { name = "Blood drop", hideFlags = HideFlags.HideAndDontSave };
            var normals = new Vector3[points.Count];
            for (int i = 0; i < points.Count; ++i)
            {
                Vector3 p = points[i];
                normals[i] = p;
                // Round in front, drawn out into a tail behind.
                if (p.z < 0) p = new Vector3(p.x * (1 + p.z * .72f), p.y * (1 + p.z * .72f), p.z * 1.4f);
                points[i] = p * .5f;
            }
            mesh.SetVertices(points);
            mesh.SetNormals(normals);
            mesh.SetTriangles(triangles, 0);
            return mesh;
        }
    }
}
