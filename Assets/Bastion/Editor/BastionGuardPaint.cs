using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace HelloWorldRoom.EditorTools
{
    // What the texels of the unwrapped parts are made of. Colours are linear,
    // lengths are metres of the unscaled part.
    public static partial class BastionGuardBaker
    {
        private enum Kind
        {
            Wool, Canvas, Leather, Boot, Brass, Iron, Steel, Paint, Black, Rubber, Lens, Glint, Armband, Thread,
            // The sidearm and the hands that hold it.
            Blued, Groove, Matte, Bright, Bore, Grip, Glove, Pad, Dot
        }

        private static Kind KindOf(int tile, string part) => tile switch
        {
            0 or 1 or 2 => part == "Gaiter" ? Kind.Canvas : Kind.Wool,
            3 or 10 => Kind.Leather,
            9 => part == "Boot" ? Kind.Boot : Kind.Leather,
            8 => part is "Boot" or "Gaiter" or "LeftGlove" or "RightGlove" ? Kind.Boot : part == "Mask" ? Kind.Rubber : Kind.Black,
            4 => Kind.Brass,
            5 => Kind.Iron,
            6 => Kind.Steel,
            7 => Kind.Armband,
            11 => Kind.Rubber,
            12 => Kind.Lens,
            13 => Kind.Glint,
            14 => Kind.Paint,
            15 => Kind.Black,
            16 => Kind.Thread,
            _ => Kind.Wool
        };

        private struct Edge
        {
            public Vector3 a, b;
            public bool raised;
        }

        private struct Spot
        {
            public Vector3 p, n;
            public float height, ao, upward;
            public Kind kind;
            public string part;
            public int tile;
            public bool edged, hollowed, held;
            public Edge edge, hollow;
            public Seam seam;
        }

        // A seam along a finger: its axis, the way across it and the side it is
        // sewn on. All zero where there is none.
        private struct Seam
        {
            public Vector3 hub, axis, across, crown;
        }

        private struct Surface
        {
            public Color colour;
            public float smooth, metal, relief;
        }

        private static void Paint(Dictionary<string, Part> parts, string maps)
        {
            var list = parts.Values.ToList();
            var owner = new int[Size * Size];
            var face = new int[Size * Size];
            var second = new Vector2[Size * Size];
            for (int i = 0; i < owner.Length; ++i) owner[i] = -1;
            Rasterise(list, owner, face, second, 0);
            Rasterise(list, owner, face, second, 1.2f);

            var albedo = new Color32[Size * Size];
            var normal = new Color32[Size * Size];
            var mask = new Color32[Size * Size];
            var filled = new bool[Size * Size];

            for (int index = 0; index < list.Count; ++index)
            {
                var part = list[index];
                var blockers = Blockers(part, parts);
                var edges = Edges(part, out var grid);
                var texels = new List<int>();
                for (int i = 0; i < owner.Length; ++i)
                    if (owner[i] == index) texels.Add(i);

                Parallel.For(0, texels.Count, k =>
                {
                    int at = texels[k], f = face[at];
                    float b1 = second[at].x, b2 = second[at].y, b0 = 1 - b1 - b2;
                    int i0 = part.tris[3 * f], i1 = part.tris[3 * f + 1], i2 = part.tris[3 * f + 2];
                    Vector3 p = part.p[i0] * b0 + part.p[i1] * b1 + part.p[i2] * b2;
                    Vector3 n = (part.n[i0] * b0 + part.n[i1] * b1 + part.n[i2] * b2).normalized;
                    Vector4 t4 = part.t[i0] * b0 + part.t[i1] * b1 + part.t[i2] * b2;
                    Vector3 tangent = Vector3.ProjectOnPlane(t4, n).normalized;
                    Vector3 binormal = Vector3.Cross(n, tangent) * (part.t[i0].w < 0 ? -1 : 1);

                    var spot = new Spot
                    {
                        p = p, n = n, part = part.name, tile = part.tile[f], held = part.held,
                        kind = part.kinds?[f] ?? KindOf(part.tile[f], part.name),
                        seam = part.seams != null ? part.seams[f] : default,
                        height = part.rest.MultiplyPoint3x4(p).y,
                        upward = part.rest.MultiplyVector(n).normalized.y,
                        ao = Occlusion(blockers, p, n, tangent, at, part.held ? .026f : .075f)
                    };
                    spot.edged = Nearest(edges, grid, p, true, out spot.edge);
                    spot.hollowed = Nearest(edges, grid, p, false, out spot.hollow);

                    var here = Finish(spot, p);
                    // The step of the relief follows the finest thing drawn.
                    float e = part.held ? .00028f : .0009f;
                    float across = Finish(spot, p + tangent * e).relief - Finish(spot, p - tangent * e).relief;
                    float along = Finish(spot, p + binormal * e).relief - Finish(spot, p - binormal * e).relief;
                    Vector3 bump = new Vector3(-across / (2 * e), -along / (2 * e), 1).normalized;

                    // Crevices stay dark under a direct lamp too.
                    var colour = Shade(here.colour, Mathf.Lerp(1, spot.ao, .45f));
                    albedo[at] = new Color32(Srgb(colour.r), Srgb(colour.g), Srgb(colour.b), 255);
                    normal[at] = new Color32(Byte(bump.x * .5f + .5f), Byte(bump.y * .5f + .5f), Byte(bump.z * .5f + .5f), 255);
                    byte detail = spot.kind switch
                    {
                        Kind.Wool or Kind.Canvas or Kind.Armband or Kind.Thread => 255,
                        // The grain map is a guard's, seen from metres: half of it
                        // is enough on the player's own glove.
                        Kind.Glove or Kind.Pad => 96,
                        Kind.Leather or Kind.Boot => 128,
                        _ => 0
                    };
                    mask[at] = new Color32(Byte(here.metal), Byte(spot.ao), detail, Byte(here.smooth));
                    filled[at] = true;
                });
                Debug.Log($"[BAKE] {part.name}: {texels.Count} texels, {edges.Count} edges");
            }

            Spread(filled, albedo, normal, mask);
            Write(maps + "_Albedo.png", albedo, true, false);
            Write(maps + "_Normal.png", normal, false, true);
            Write(maps + "_Mask.png", mask, false, false);
        }

        // ------------------------------------------------------------ texels

        private static void Rasterise(List<Part> parts, int[] owner, int[] face, Vector2[] weight, float reach)
        {
            for (int index = 0; index < parts.Count; ++index)
            {
                var part = parts[index];
                for (int f = 0; f < part.tris.Length / 3; ++f)
                {
                    Vector2 a = part.uv[part.tris[3 * f]] * Size, b = part.uv[part.tris[3 * f + 1]] * Size,
                        c = part.uv[part.tris[3 * f + 2]] * Size;
                    float area = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
                    if (Mathf.Abs(area) < 1e-6f) continue;
                    int x0 = Mathf.Max(0, (int)(Mathf.Min(a.x, Mathf.Min(b.x, c.x)) - reach)),
                        x1 = Mathf.Min(Size - 1, (int)(Mathf.Max(a.x, Mathf.Max(b.x, c.x)) + reach + 1)),
                        y0 = Mathf.Max(0, (int)(Mathf.Min(a.y, Mathf.Min(b.y, c.y)) - reach)),
                        y1 = Mathf.Min(Size - 1, (int)(Mathf.Max(a.y, Mathf.Max(b.y, c.y)) + reach + 1));
                    // How far outside each side a centre may lie, in weights.
                    float sa = reach * (c - b).magnitude / Mathf.Abs(area), sb = reach * (a - c).magnitude / Mathf.Abs(area),
                        sc = reach * (b - a).magnitude / Mathf.Abs(area);
                    for (int y = y0; y <= y1; ++y)
                    for (int x = x0; x <= x1; ++x)
                    {
                        var p = new Vector2(x + .5f, y + .5f);
                        float w1 = ((p.x - a.x) * (c.y - a.y) - (p.y - a.y) * (c.x - a.x)) / area;
                        float w2 = ((b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x)) / area;
                        float w0 = 1 - w1 - w2;
                        if (w0 < -sa - 1e-5f || w1 < -sb - 1e-5f || w2 < -sc - 1e-5f) continue;
                        int at = x + y * Size;
                        if (reach > 0 && owner[at] >= 0) continue;
                        owner[at] = index;
                        face[at] = f;
                        w1 = Mathf.Clamp01(w1);
                        weight[at] = new Vector2(w1, Mathf.Clamp(w2, 0, 1 - w1));
                    }
                }
            }
        }

        private static void Spread(bool[] filled, params Color32[][] maps)
        {
            var now = (bool[])filled.Clone();
            for (int pass = 0; pass < 12; ++pass)
            {
                var next = (bool[])now.Clone();
                for (int y = 0; y < Size; ++y)
                for (int x = 0; x < Size; ++x)
                {
                    int at = x + y * Size;
                    if (now[at]) continue;
                    int from = x > 0 && now[at - 1] ? at - 1 : x < Size - 1 && now[at + 1] ? at + 1
                        : y > 0 && now[at - Size] ? at - Size : y < Size - 1 && now[at + Size] ? at + Size : -1;
                    if (from < 0) continue;
                    foreach (var map in maps) map[at] = map[from];
                    next[at] = true;
                }
                now = next;
            }
            for (int at = 0; at < now.Length; ++at)
            {
                if (now[at]) continue;
                maps[0][at] = new Color32(70, 74, 64, 255);
                maps[1][at] = new Color32(128, 128, 255, 255);
                maps[2][at] = new Color32(0, 255, 0, 30);
            }
        }

        private static byte Byte(float value) => (byte)(Mathf.Clamp01(value) * 255 + .5f);

        private static byte Srgb(float value)
        {
            value = Mathf.Clamp01(value);
            return Byte(value <= .0031308f ? value * 12.92f : 1.055f * (float)Math.Pow(value, 1 / 2.4) - .055f);
        }

        // ------------------------------------------------------------ edges

        private static List<Edge> Edges(Part part, out Dictionary<Vector3Int, List<int>> grid)
        {
            var weld = new Dictionary<Vector3Int, int>();
            var ids = new int[part.p.Length];
            for (int i = 0; i < ids.Length; ++i)
            {
                var key = Vector3Int.RoundToInt(part.p[i] * 5000);
                if (!weld.TryGetValue(key, out ids[i])) weld.Add(key, ids[i] = weld.Count);
            }
            var sides = new Dictionary<(int, int), (int face, int a, int b, int opposite, int count)>();
            var edges = new List<Edge>();
            Vector3 Face(int f)
            {
                Vector3 a = part.p[part.tris[3 * f]], b = part.p[part.tris[3 * f + 1]], c = part.p[part.tris[3 * f + 2]];
                Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
                return Vector3.Dot(normal, part.n[part.tris[3 * f]] + part.n[part.tris[3 * f + 1]] + part.n[part.tris[3 * f + 2]]) < 0
                    ? -normal : normal;
            }
            for (int f = 0; f < part.tris.Length / 3; ++f)
                for (int k = 0; k < 3; ++k)
                {
                    int a = part.tris[3 * f + k], b = part.tris[3 * f + (k + 1) % 3], o = part.tris[3 * f + (k + 2) % 3];
                    var key = ids[a] < ids[b] ? (ids[a], ids[b]) : (ids[b], ids[a]);
                    if (!sides.TryGetValue(key, out var first))
                    {
                        sides.Add(key, (f, a, b, o, 1));
                        continue;
                    }
                    sides[key] = (first.face, first.a, first.b, first.opposite, 2);
                    Vector3 one = Face(first.face), two = Face(f);
                    if (Vector3.Dot(one, two) > .82f) continue;
                    edges.Add(new Edge { a = part.p[a], b = part.p[b], raised = Vector3.Dot(one, part.p[o] - part.p[a]) < 0 });
                }
            // Open borders of flaps and bands are raised edges too.
            foreach (var side in sides.Values)
                if (side.count == 1) edges.Add(new Edge { a = part.p[side.a], b = part.p[side.b], raised = true });

            grid = new Dictionary<Vector3Int, List<int>>();
            for (int i = 0; i < edges.Count; ++i)
            {
                var low = Vector3Int.FloorToInt((Vector3.Min(edges[i].a, edges[i].b) - Vector3.one * .012f) / .024f);
                var high = Vector3Int.FloorToInt((Vector3.Max(edges[i].a, edges[i].b) + Vector3.one * .012f) / .024f);
                for (int x = low.x; x <= high.x; ++x)
                for (int y = low.y; y <= high.y; ++y)
                for (int z = low.z; z <= high.z; ++z)
                {
                    var cell = new Vector3Int(x, y, z);
                    if (!grid.TryGetValue(cell, out var members)) grid.Add(cell, members = new List<int>());
                    members.Add(i);
                }
            }
            return edges;
        }

        private static float Distance(in Edge edge, Vector3 p, out float along)
        {
            Vector3 line = edge.b - edge.a;
            float length = line.magnitude;
            along = length < 1e-6f ? 0 : Mathf.Clamp(Vector3.Dot(p - edge.a, line) / length, 0, length);
            return length < 1e-6f ? (p - edge.a).magnitude : (p - edge.a - line * (along / length)).magnitude;
        }

        private static bool Nearest(List<Edge> edges, Dictionary<Vector3Int, List<int>> grid, Vector3 p, bool raised, out Edge nearest)
        {
            nearest = default;
            if (!grid.TryGetValue(Vector3Int.FloorToInt(p / .024f), out var members)) return false;
            float best = .012f;
            bool found = false;
            foreach (int i in members)
            {
                if (edges[i].raised != raised) continue;
                float d = Distance(edges[i], p, out _);
                if (d >= best) continue;
                best = d;
                nearest = edges[i];
                found = true;
            }
            return found;
        }

        // ------------------------------------------------------------ occlusion

        private static Tree Blockers(Part part, Dictionary<string, Part> parts)
        {
            var corners = new List<Vector3>();
            void Add(Part other)
            {
                var place = part.rest.inverse * other.rest;
                foreach (int i in other.tris) corners.Add(other == part ? other.p[i] : place.MultiplyPoint3x4(other.p[i]));
            }
            Add(part);
            if (part.name == "Jacket") Add(parts["Mask"]);
            if (part.name == "Mask") Add(parts["Jacket"]);
            if (part.name == "Sidearm") Add(parts["Slide"]);
            if (part.name == "Slide") Add(parts["Sidearm"]);
            return new Tree(corners);
        }

        private static float Occlusion(Tree blockers, Vector3 p, Vector3 n, Vector3 tangent, int seed, float reach)
        {
            const int rays = 40;
            Vector3 other = Vector3.Cross(n, tangent);
            float turn = (seed * .61803399f % 1) * 6.2832f, hidden = 0;
            for (int i = 0; i < rays; ++i)
            {
                float u = (i + .5f) / rays, radius = Mathf.Sqrt(u), angle = turn + i * 2.3999632f;
                Vector3 d = tangent * (radius * Mathf.Cos(angle)) + other * (radius * Mathf.Sin(angle)) + n * Mathf.Sqrt(1 - u);
                float hit = blockers.Cast(p + n * .0012f, d, reach);
                if (hit < reach) hidden += 1 - .6f * hit / reach;
            }
            return Mathf.Clamp01(1 - 1.15f * hidden / rays);
        }

        private sealed class Tree
        {
            private struct Node
            {
                public Vector3 low, high;
                public int left, first, count;
            }

            private readonly List<Node> nodes = new();
            private readonly Vector3[] a, ab, ac;

            public Tree(List<Vector3> corners)
            {
                int count = corners.Count / 3;
                var order = Enumerable.Range(0, count).ToArray();
                var middle = order.Select(i => (corners[3 * i] + corners[3 * i + 1] + corners[3 * i + 2]) / 3).ToArray();
                Build(corners, middle, order, 0, count);
                a = new Vector3[count];
                ab = new Vector3[count];
                ac = new Vector3[count];
                for (int i = 0; i < count; ++i)
                {
                    a[i] = corners[3 * order[i]];
                    ab[i] = corners[3 * order[i] + 1] - a[i];
                    ac[i] = corners[3 * order[i] + 2] - a[i];
                }
            }

            private int Build(List<Vector3> corners, Vector3[] middle, int[] order, int first, int count)
            {
                var node = new Node { low = Vector3.one * 1e9f, high = Vector3.one * -1e9f, first = first, count = count };
                Vector3 low = Vector3.one * 1e9f, high = -low;
                for (int i = first; i < first + count; ++i)
                {
                    for (int k = 0; k < 3; ++k)
                    {
                        node.low = Vector3.Min(node.low, corners[3 * order[i] + k]);
                        node.high = Vector3.Max(node.high, corners[3 * order[i] + k]);
                    }
                    low = Vector3.Min(low, middle[order[i]]);
                    high = Vector3.Max(high, middle[order[i]]);
                }
                int index = nodes.Count;
                nodes.Add(node);
                if (count <= 4) return index;
                Vector3 size = high - low;
                int axis = size.x > size.y && size.x > size.z ? 0 : size.y > size.z ? 1 : 2;
                Array.Sort(order, first, count, Comparer<int>.Create((x, y) => middle[x][axis].CompareTo(middle[y][axis])));
                int half = count / 2;
                Build(corners, middle, order, first, half);
                node.left = Build(corners, middle, order, first + half, count - half);
                node.count = 0;
                nodes[index] = node;
                return index;
            }

            // Distance to the nearest triangle along the ray, or `reach`.
            public float Cast(Vector3 o, Vector3 d, float reach)
            {
                var inverse = new Vector3(1 / (Mathf.Abs(d.x) < 1e-9f ? 1e-9f : d.x), 1 / (Mathf.Abs(d.y) < 1e-9f ? 1e-9f : d.y),
                    1 / (Mathf.Abs(d.z) < 1e-9f ? 1e-9f : d.z));
                Span<int> stack = stackalloc int[64];
                int depth = 0;
                stack[depth++] = 0;
                while (depth > 0)
                {
                    int self = stack[--depth];
                    var node = nodes[self];
                    Vector3 t0 = Vector3.Scale(node.low - o, inverse), t1 = Vector3.Scale(node.high - o, inverse);
                    Vector3 near = Vector3.Min(t0, t1), far = Vector3.Max(t0, t1);
                    float enter = Mathf.Max(0, Mathf.Max(near.x, Mathf.Max(near.y, near.z)));
                    if (enter > Mathf.Min(reach, Mathf.Min(far.x, Mathf.Min(far.y, far.z)))) continue;
                    if (node.count == 0)
                    {
                        // One child follows its parent in the list.
                        stack[depth++] = node.left;
                        stack[depth++] = self + 1;
                        continue;
                    }
                    for (int i = node.first; i < node.first + node.count; ++i)
                    {
                        Vector3 h = Vector3.Cross(d, ac[i]);
                        float det = Vector3.Dot(ab[i], h);
                        if (Mathf.Abs(det) < 1e-12f) continue;
                        float f = 1 / det;
                        Vector3 s = o - a[i];
                        float u = f * Vector3.Dot(s, h);
                        if (u < 0 || u > 1) continue;
                        Vector3 q = Vector3.Cross(s, ab[i]);
                        float v = f * Vector3.Dot(d, q);
                        if (v < 0 || u + v > 1) continue;
                        float t = f * Vector3.Dot(ac[i], q);
                        if (t > 1e-5f && t < reach) reach = t;
                    }
                }
                return reach;
            }
        }
    }
}
