#if !UNITY_6000_7_OR_NEWER
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace HelloWorldRoom
{
    // Triangles of the rooms, the lantern and the sliding leaf for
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

        // Materials with a texture, the index is the layer of the colour array.
        public IReadOnlyList<Material> Materials => materials;
        public GraphicsBuffer Nodes { get; }
        public GraphicsBuffer Triangles { get; }
        public GraphicsBuffer Looks { get; }
        public RayTracingAccelerationStructure Hardware { get; }
        public int LanternRoot { get; }
        public int LeafRoot { get; }

        public TwoRoomsRayScene(IEnumerable<MeshRenderer> renderers, Transform leaf, Transform windowLeaf, Renderer lantern, bool hardware)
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
            Add(rooms, Vector3.zero, 1);
            LanternRoot = Add(lamp, Vector3.zero, 2);
            LeafRoot = Add(door, Vector3.left * leaf.localPosition.x, 1, true);

            Nodes = Upload(nodes);
            Triangles = Upload(triangles);
            Looks = Upload(looks);
        }

        public void Dispose()
        {
            Nodes.Dispose();
            Triangles.Dispose();
            Looks.Dispose();
            Hardware?.Dispose();
            foreach (var mesh in meshes) UnityEngine.Object.Destroy(mesh);
        }

        // Only for the acceleration structure. The compute shader moves the rays.
        public void Slide(CommandBuffer commands, Vector2 shift)
        {
            if (Hardware == null) return;
            Hardware.UpdateInstanceTransform(sliding, Matrix4x4.Translate(Vector3.right * shift.x));
            Hardware.UpdateInstanceTransform(windowSliding, Matrix4x4.Translate(new Vector3(shift.y, 0, 8.18f)));
            commands.BuildRayTracingAccelerationStructure(Hardware);
        }

        private static GraphicsBuffer Upload<T>(List<T> data) where T : struct
        {
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, data.Count, Marshal.SizeOf<T>());
            buffer.SetData(data);
            data.Clear();
            data.TrimExcess();
            return buffer;
        }

        private int Add(List<MeshRenderer> renderers, Vector3 shift, uint mask, bool movable = false)
        {
            var source = new List<(Triangle shape, Look look)>();
            foreach (var renderer in renderers) Read(renderer, shift, mask == 2, source);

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
            if (Hardware != null && count > 0) Instance(first, count, mask, movable);
            low = high = null;
            order = null;
            return root;
        }

        // The same triangles in the same order, so both ways share the shading.
        private void Instance(int first, int count, uint mask, bool movable)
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
            var config = new RayTracingMeshInstanceConfig(mesh, 0, null)
            {
                mask = mask,
                enableTriangleCulling = false,
                subMeshFlags = RayTracingSubMeshFlags.Enabled | RayTracingSubMeshFlags.ClosestHitOnly
            };
            int instance = Hardware.AddInstance(config, Matrix4x4.identity, null, (uint)first);
            if (!movable) return;
            sliding = instance;
            windowSliding = Hardware.AddInstance(config, Matrix4x4.identity, null, (uint)first);
        }

        private void Read(MeshRenderer renderer, Vector3 shift, bool lantern, List<(Triangle, Look)> source)
        {
            var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
            var toWorld = renderer.transform.localToWorldMatrix;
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

#endif
