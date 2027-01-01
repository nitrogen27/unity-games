using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace HelloWorldRoom
{
    // Triangles of the rooms, the lantern, the sliding leaf and the movers for
    // TwoRoomsRays.cginc. Graphics cards with ray tracing units get them as an
    // acceleration structure. For the others every group has a bounding volume
    // hierarchy, split with a binned surface area heuristic.
    internal sealed class TwoRoomsRayScene : IDisposable
    {
        // Two children. Next to the corners: child node or first triangle, and
        // the number of triangles or 0.
        [StructLayout(LayoutKind.Sequential)]
        private struct Box { public Vector3 low; public int child; public Vector3 high; public int count; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Node { public Box a, b; }

        // A corner, two edges and the packed normals of the three corners.
        [StructLayout(LayoutKind.Sequential)]
        private struct Triangle { public Vector3 p; public uint n0; public Vector3 e1; public uint n1; public Vector3 e2; public uint n2; }

        // Texture coordinates in half precision, or a colour without a texture.
        [StructLayout(LayoutKind.Sequential)]
        private struct Look { public uint uv0, uv1, uv2, kind; }

        // A renderer that walks, spins, breaks or is picked up. Its triangles stay
        // in the coordinates of its mesh and only its place changes.
        private sealed class Mover
        {
            public MeshRenderer renderer;
            public int root, instance;
            public bool shown;
            public Matrix4x4 place;
            public Bounds bounds;
        }

        // A mover for the compute shader: world to mesh by rows, its bounds in
        // the world and the first node of its hierarchy.
        [StructLayout(LayoutKind.Sequential)]
        private struct Placed { public Vector4 x, y, z; public Vector3 low; public int root; public Vector3 high; public int unused; }

        private const uint Plain = 255, Lantern = 256, Glass = 512, Pendant = 1024;
        // Depth: the stack in TwoRoomsRays.cginc.
        private const int Bins = 16, LeafSize = 4, Depth = 32;

        private readonly List<Node> nodes = new List<Node>();
        private readonly List<Triangle> triangles = new List<Triangle>();
        private readonly List<Look> looks = new List<Look>();
        private readonly List<Material> materials = new List<Material>();
        private readonly List<Mesh> meshes = new List<Mesh>();
        private readonly Box[] bins = new Box[Bins];
        private readonly float[] right = new float[Bins];
        private Vector3[] low, high;
        private int[] order;
        private int sliding, windowSliding;
        private readonly List<Mover> movers = new List<Mover>();
        private readonly Placed[] placed;
        private readonly Bounds[] around = new Bounds[16];

        // The movers that are drawn in this frame, for the compute shader.
        public GraphicsBuffer Movers { get; }
        public int MoverCount { get; private set; }
        // Spheres around what moved since the last frame, w: radius.
        public Vector4[] Moved { get; } = new Vector4[16];
        public int MovedCount { get; private set; }

        // Materials with a texture, the index is the layer of the colour array.
        public IReadOnlyList<Material> Materials => materials;
        public GraphicsBuffer Nodes { get; }
        public GraphicsBuffer Triangles { get; }
        public GraphicsBuffer Looks { get; }
        public RayTracingAccelerationStructure Hardware { get; }
        public int LanternRoot { get; }
        public int LeafRoot { get; }

        public TwoRoomsRayScene(IEnumerable<MeshRenderer> renderers, IEnumerable<MeshRenderer> moving, Transform leaf,
            Transform windowLeaf, Renderer lantern, bool hardware)
        {
            var rooms = new List<MeshRenderer>();
            var lamp = new List<MeshRenderer>();
            var door = new List<MeshRenderer>();
            foreach (var renderer in renderers)
            {
                // Both doors use the same prefab. Instance the first leaf twice, leaving
                // both stationary frames (but neither moving part) in the walls.
                if (renderer.transform.IsChildOf(windowLeaf)) continue;
                (renderer == lantern ? lamp : renderer.transform.IsChildOf(leaf) ? door : rooms).Add(renderer);
            }

            if (hardware)
                Hardware = new RayTracingAccelerationStructure(new RayTracingAccelerationStructure.Settings(
                    RayTracingAccelerationStructure.ManagementMode.Manual,
                    RayTracingAccelerationStructure.RayTracingModeMask.Everything, ~0));
            Fixed(rooms, Vector3.zero, 1);
            LanternRoot = Fixed(lamp, Vector3.zero, 2);
            LeafRoot = Fixed(door, Vector3.left * leaf.localPosition.x, 1, true);
            AddMovers(moving);
            placed = new Placed[Mathf.Max(1, movers.Count)];
            if (Hardware == null) Movers = new GraphicsBuffer(GraphicsBuffer.Target.Structured, placed.Length, Marshal.SizeOf<Placed>());

            Nodes = Upload(nodes);
            Triangles = Upload(triangles);
            Looks = Upload(looks);
        }

        public void Dispose()
        {
            Nodes.Dispose();
            Triangles.Dispose();
            Looks.Dispose();
            Movers?.Dispose();
            Hardware?.Dispose();
            foreach (var mesh in meshes) UnityEngine.Object.Destroy(mesh);
        }

        // Puts the movers, and the leaves in the acceleration structure, where
        // this frame draws them. The compute shader moves its rays to the leaves
        // itself. True when a mover appeared or vanished: the light gathered
        // before does not hold any more.
        public bool Place(CommandBuffer commands, Vector2 shift)
        {
            bool changed = false;
            int stirred = 0;
            MoverCount = 0;
            foreach (var mover in movers)
            {
                bool shown = Shown(mover.renderer);
                if (shown != mover.shown)
                {
                    changed = true;
                    Hardware?.UpdateInstanceMask(mover.instance, shown ? 1u : 0);
                }
                if (shown)
                {
                    var place = mover.renderer.localToWorldMatrix;
                    if (!mover.shown || !place.Equals(mover.place))
                    {
                        var bounds = mover.renderer.bounds;
                        if (mover.shown) Stir(mover.bounds, ref stirred);
                        Stir(bounds, ref stirred);
                        mover.place = place;
                        mover.bounds = bounds;
                        Hardware?.UpdateInstanceTransform(mover.instance, place);
                    }
                    if (Hardware == null)
                    {
                        var back = place.inverse;
                        placed[MoverCount++] = new Placed
                        {
                            x = back.GetRow(0), y = back.GetRow(1), z = back.GetRow(2),
                            low = mover.bounds.min, root = mover.root, high = mover.bounds.max
                        };
                    }
                }
                mover.shown = shown;
            }
            MovedCount = stirred;
            for (int i = 0; i < stirred; ++i)
            {
                Vector3 c = around[i].center;
                Moved[i] = new Vector4(c.x, c.y, c.z, around[i].extents.magnitude + .3f);
            }

            if (Hardware == null)
            {
                if (MoverCount > 0) commands.SetBufferData(Movers, placed, 0, 0, MoverCount);
                return changed;
            }
            Hardware.UpdateInstanceTransform(sliding, Matrix4x4.Translate(Vector3.right * shift.x));
            Hardware.UpdateInstanceTransform(windowSliding, Matrix4x4.Translate(new Vector3(shift.y, 0, 8.18f)));
            commands.BuildRayTracingAccelerationStructure(Hardware);
            return changed;
        }

        private static bool Shown(Renderer renderer) => renderer && renderer.enabled && renderer.gameObject.activeInHierarchy;

        // The parts of one body fall into one box.
        private void Stir(Bounds box, ref int count)
        {
            for (int i = 0; i < count; ++i)
                if (around[i].SqrDistance(box.center) < 1) { around[i].Encapsulate(box); return; }
            if (count < around.Length) around[count++] = box;
            else around[count - 1].Encapsulate(box);
        }

        // Equal meshes with equal materials share one hierarchy.
        private void AddMovers(IEnumerable<MeshRenderer> moving)
        {
            var shapes = new Dictionary<(Mesh, Material), (int root, int first, Mesh shell)>();
            var one = new List<MeshRenderer>(1) { null };
            foreach (var renderer in moving)
            {
                var key = (renderer.GetComponent<MeshFilter>().sharedMesh, renderer.sharedMaterial);
                if (!shapes.TryGetValue(key, out var shape))
                {
                    one[0] = renderer;
                    shape.first = triangles.Count;
                    shape.root = Add(one, Vector3.zero, 1, true);
                    shape.shell = Hardware != null ? Shell(shape.first, triangles.Count - shape.first) : null;
                    shapes.Add(key, shape);
                }
                var mover = new Mover
                {
                    renderer = renderer, root = shape.root, shown = Shown(renderer),
                    place = renderer.localToWorldMatrix, bounds = renderer.bounds
                };
                if (shape.shell) mover.instance = Instance(shape.shell, shape.first, mover.shown ? 1u : 0, mover.place);
                movers.Add(mover);
            }
        }

        // Walls, lantern and leaf, in the coordinates of the world.
        private int Fixed(List<MeshRenderer> renderers, Vector3 shift, uint mask, bool movable = false)
        {
            int first = triangles.Count, root = Add(renderers, shift, mask, false);
            if (Hardware == null || triangles.Count == first) return root;
            var shell = Shell(first, triangles.Count - first);
            int instance = Instance(shell, first, mask, Matrix4x4.identity);
            if (!movable) return root;
            sliding = instance;
            windowSliding = Instance(shell, first, mask, Matrix4x4.identity);
            return root;
        }

        private static GraphicsBuffer Upload<T>(List<T> data) where T : struct
        {
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, data.Count, Marshal.SizeOf<T>());
            buffer.SetData(data);
            data.Clear();
            data.TrimExcess();
            return buffer;
        }

        // A hierarchy over the renderers, in the coordinates of their meshes when local.
        private int Add(List<MeshRenderer> renderers, Vector3 shift, uint mask, bool local)
        {
            var source = new List<(Triangle shape, Look look)>();
            foreach (var renderer in renderers)
                Read(renderer, local ? Matrix4x4.identity : renderer.transform.localToWorldMatrix, shift, mask == 2, source);

            int count = source.Count, root = nodes.Count, first = triangles.Count;
            low = new Vector3[count];
            high = new Vector3[count];
            order = new int[count];
            for (int i = 0; i < count; ++i)
            {
                var t = source[i].shape;
                low[i] = Vector3.Min(t.p, Vector3.Min(t.p + t.e1, t.p + t.e2));
                high[i] = Vector3.Max(t.p, Vector3.Max(t.p + t.e1, t.p + t.e2));
                order[i] = i;
            }
            Emit(0, count, first, 0);
            foreach (int i in order)
            {
                triangles.Add(source[i].shape);
                looks.Add(source[i].look);
            }
            low = high = null;
            order = null;
            return root;
        }

        // The same triangles in the same order, so both ways share the shading.
        private Mesh Shell(int first, int count)
        {
            var corners = new Vector3[count * 3];
            var index = new int[count * 3];
            for (int i = 0; i < count; ++i)
            {
                var t = triangles[first + i];
                corners[3 * i] = t.p;
                corners[3 * i + 1] = t.p + t.e1;
                corners[3 * i + 2] = t.p + t.e2;
            }
            for (int i = 0; i < index.Length; ++i) index[i] = i;
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32, vertices = corners, triangles = index };
            meshes.Add(mesh);
            return mesh;
        }

        // The id of an instance is the first triangle of its group.
        private int Instance(Mesh shell, int first, uint mask, Matrix4x4 place)
        {
            var config = new RayTracingMeshInstanceConfig(shell, 0, null)
            {
                mask = mask,
                enableTriangleCulling = false,
                subMeshFlags = RayTracingSubMeshFlags.Enabled | RayTracingSubMeshFlags.ClosestHitOnly
            };
            return Hardware.AddInstance(config, place, null, (uint)first);
        }

        private void Read(MeshRenderer renderer, Matrix4x4 toWorld, Vector3 shift, bool lantern, List<(Triangle, Look)> source)
        {
            var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
            var toNormal = toWorld.inverse.transpose;
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var colours = new List<Color>();
            mesh.GetVertices(positions);
            mesh.GetNormals(normals);
            mesh.GetUVs(0, uvs);
            mesh.GetColors(colours);

            for (int part = 0; part < mesh.subMeshCount; ++part)
            {
                var material = renderer.sharedMaterials[Mathf.Min(part, renderer.sharedMaterials.Length - 1)];
                if (!material) continue;
                bool tiled = material.HasProperty("_TileMeters");
                bool pendant = material.HasProperty("_ReededOpal");
                uint kind = Plain;
                if (!lantern && !pendant && material.mainTexture && uvs.Count > 0)
                {
                    int layer = materials.IndexOf(material);
                    if (layer < 0) { layer = materials.Count; materials.Add(material); }
                    kind = (uint)layer;
                }
                Color plain = material.HasProperty("_Color") ? material.color.linear : Color.gray;
                float tile = tiled ? Mathf.Max(material.GetFloat("_TileMeters"), .001f) : 1;
                Vector2 origin = tiled ? material.GetVector("_Origin") : Vector4.zero;

                var index = mesh.GetTriangles(part);
                for (int i = 0; i < index.Length; i += 3)
                {
                    int i0 = index[i], i1 = index[i + 1], i2 = index[i + 2];
                    Vector3 a = toWorld.MultiplyPoint3x4(positions[i0]), b = toWorld.MultiplyPoint3x4(positions[i1]), c = toWorld.MultiplyPoint3x4(positions[i2]);
                    Vector3 Normal(int k) => (normals.Count > 0 ? toNormal.MultiplyVector(normals[k]) : Vector3.Cross(b - a, c - a)).normalized;
                    var shape = new Triangle { p = a + shift, e1 = b - a, e2 = c - a, n0 = Pack(Normal(i0)), n1 = Pack(Normal(i1)), n2 = Pack(Normal(i2)) };

                    var look = new Look { kind = kind };
                    if (kind != Plain)
                    {
                        // The projection of TwoRoomsSurface.shader, or the mesh's own.
                        uint Coordinate(int k, Vector3 p)
                        {
                            Vector2 uv = uvs[k];
                            if (tiled)
                            {
                                Vector3 n = Normal(k), t = Mathf.Abs(n.y) > .5f ? Vector3.right : Vector3.Cross(n, Vector3.up).normalized;
                                uv = new Vector2(Vector3.Dot(p, t), Vector3.Dot(p, Vector3.Cross(t, n))) / tile + origin;
                            }
                            return Pair(uv.x, uv.y);
                        }
                        look.uv0 = Coordinate(i0, a);
                        look.uv1 = Coordinate(i1, b);
                        look.uv2 = Coordinate(i2, c);
                    }
                    else
                    {
                        if (lantern)
                        {
                            // The parts that TwoRoomsLantern.shader tells apart.
                            float part3 = (colours[i0].r + colours[i1].r + colours[i2].r) / 3;
                            Vector3 middle = (positions[i0] + positions[i1] + positions[i2]) / 3;
                            bool reflector = part3 > .9f && middle.z > Mathf.Abs(middle.x) && middle.y > -.2f;
                            look.kind |= Lantern | (part3 > .9f && !reflector ? Glass : 0);
                            plain = part3 > .3f && !reflector ? new Color(.233f, .081f, .019f) : new Color(.018f, .015f, .010f);
                        }
                        // The ceiling fitting uses the texture only for grain.
                        if (pendant && colours.Count > i0)
                        {
                            float group = colours[i0].r;
                            look.kind |= Pendant;
                            if (group > .9f) look.kind |= Glass;
                            plain = group > .9f ? new Color(.42f,.39f,.34f) :
                                Color.white * (group > .6f ? .38f : group > .36f ? .195f : .054f);
                        }
                        look.uv0 = Pair(plain.r, plain.g);
                        look.uv1 = Pair(plain.b, 0);
                    }
                    source.Add((shape, look));
                }
            }
        }

        private static uint Pair(float x, float y) => Mathf.FloatToHalf(x) | (uint)Mathf.FloatToHalf(y) << 16;

        // Octahedral, see PackDirection in TwoRoomsRays.cginc.
        private static uint Pack(Vector3 n)
        {
            n /= Mathf.Abs(n.x) + Mathf.Abs(n.y) + Mathf.Abs(n.z);
            float x = n.x, y = n.y;
            if (n.z < 0)
            {
                x = (1 - Mathf.Abs(n.y)) * (n.x < 0 ? -1 : 1);
                y = (1 - Mathf.Abs(n.x)) * (n.y < 0 ? -1 : 1);
            }
            return (uint)Mathf.RoundToInt((x * .5f + .5f) * 65534) | (uint)Mathf.RoundToInt((y * .5f + .5f) * 65534) << 16;
        }

        private int Emit(int first, int count, int offset, int depth)
        {
            int index = nodes.Count;
            nodes.Add(default);
            int half = Partition(first, count, out _);
            var node = new Node { a = Child(first, half, offset, depth + 1), b = Child(first + half, count - half, offset, depth + 1) };
            nodes[index] = node;
            return index;
        }

        private Box Child(int first, int count, int offset, int depth)
        {
            // Nothing here, for example a hidden lantern: a box that no ray reaches.
            if (count == 0) return new Box { low = Vector3.one * 1e9f, high = Vector3.one * 1e9f };
            var box = Bounds(first, count);
            bool leaf = count == 1 || depth == Depth;
            if (!leaf && count <= LeafSize)
            {
                Partition(first, count, out float split);
                leaf = count <= split;
            }
            box.child = leaf ? first + offset : Emit(first, count, offset, depth);
            box.count = leaf ? count : 0;
            return box;
        }

        private Box Bounds(int first, int count)
        {
            var box = Empty;
            for (int i = first; i < first + count; ++i)
            {
                box.low = Vector3.Min(box.low, low[order[i]]);
                box.high = Vector3.Max(box.high, high[order[i]]);
            }
            return box;
        }

        private static Box Empty => new Box { low = Vector3.positiveInfinity, high = Vector3.negativeInfinity };

        private static float Area(in Box box)
        {
            Vector3 d = box.high - box.low;
            return d.x < 0 ? 0 : d.x * d.y + d.y * d.z + d.z * d.x;
        }

        private static void Grow(ref Box box, in Box other)
        {
            box.low = Vector3.Min(box.low, other.low);
            box.high = Vector3.Max(box.high, other.high);
            box.count += other.count;
        }

        // Sort the range into two parts and return the size of the first one,
        // with the expected cost of the split in units of a triangle test.
        private int Partition(int first, int count, out float cost)
        {
            Vector3 from = Vector3.positiveInfinity, to = Vector3.negativeInfinity;
            var whole = Bounds(first, count);
            for (int i = first; i < first + count; ++i)
            {
                Vector3 middle = low[order[i]] + high[order[i]];
                from = Vector3.Min(from, middle);
                to = Vector3.Max(to, middle);
            }

            cost = float.MaxValue;
            int axis = -1, plane = 0;
            for (int k = 0; k < 3; ++k)
            {
                float scale = Bins * .9999f / (to[k] - from[k]);
                if (!(scale < 1e6f)) continue;
                for (int i = 0; i < Bins; ++i) bins[i] = Empty;
                for (int i = first; i < first + count; ++i)
                {
                    int id = order[i];
                    Grow(ref bins[Bin(id, k, from[k], scale)], new Box { low = low[id], high = high[id], count = 1 });
                }
                var sum = Empty;
                for (int i = Bins - 1; i > 0; --i) { Grow(ref sum, bins[i]); right[i] = Area(sum) * sum.count; }
                sum = Empty;
                for (int i = 1; i < Bins; ++i)
                {
                    Grow(ref sum, bins[i - 1]);
                    float value = Area(sum) * sum.count + right[i];
                    if (sum.count > 0 && sum.count < count && value < cost) { cost = value; axis = k; plane = i; }
                }
            }
            if (axis < 0) { cost = 0; return count / 2; }

            cost = 1 + cost / Mathf.Max(Area(whole), 1e-12f);
            float width = Bins * .9999f / (to[axis] - from[axis]);
            int left = first;
            for (int i = first; i < first + count; ++i)
            {
                int id = order[i];
                if (Bin(id, axis, from[axis], width) >= plane) continue;
                order[i] = order[left];
                order[left++] = id;
            }
            return left - first;
        }

        private int Bin(int id, int axis, float from, float scale) =>
            Mathf.Clamp((int)((low[id][axis] + high[id][axis] - from) * scale), 0, Bins - 1);
    }
}
