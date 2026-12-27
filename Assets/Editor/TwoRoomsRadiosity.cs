using UnityEditor;
using UnityEngine;
using static UnityEngine.Mathf;

namespace HelloWorldRoom.Editor
{
    // Static, low-frequency diffuse transfer for the two rectangular interiors.
    // The lower half stores RGB indirect irradiance and direct light in alpha.
    // The upper half stores the angular moment of the same reflected flux.
    // Solve at unit power for the lamp, the sun and the sky separately, for both
    // end positions of the door.
    // Reflections and the current light colours/intensities are evaluated at runtime.
    internal static class TwoRoomsRadiosity
    {
        const int N = 12, Room = 6 * N * N, Count = Room * 2, Layers = 6;
        const float HalfWidth = 4.153846f, Height = 4.2f, End = 7.7f, Wall = .49f;
        const string Path = "Assets/Materials/TwoRooms/";
        struct Patch
        {
            public Vector3 p, normal, reflectance;
            // Unit lamp, sun and sky without any reflection.
            public Vector3 direct;
            public float area;
            public bool doorway;
        }

        [MenuItem("Tools/Two Rooms/Rebuild light transfer")]
        public static void Bake()
        {
            var group = GameObject.Find("06  Lighting");
            if (EditorApplication.isPlayingOrWillChangePlaymode || !group ||
                group.scene.path != "Assets/Scenes/TwoRooms.unity")
            {
                Debug.LogWarning("Open TwoRooms in Edit mode to rebuild its lighting.");
                return;
            }
            var root = group.transform;
            var lamp = root.Find("Lantern").GetComponent<Light>();
            var sun = root.Find("Window sun").forward;
            var glass = Glass();
            var cookie = Photometry(glass, out float peak);
            var cells = new Patch[Count];
            var pixels = new Color[Count * Layers * 2];
            for (int i = 0; i < Count; ++i)
                cells[i] = Sample(i, lamp, sun, glass, peak);

            // Store the reciprocal exchange area A_i F_ij = A_j F_ji.
            // A symmetric finite-area kernel bounds the near-field approximation.
            var exchange = new float[Count * Count];
            for (int i = 0; i < Count; ++i)
            for (int j = 0; j < i; ++j)
            {
                Vector3 a = cells[i].p, b = cells[j].p, d = b - a;
                float ab = Vector3.Dot(cells[i].normal, d), ba = -Vector3.Dot(cells[j].normal, d);
                if (ab <= 0 || ba <= 0) continue;
                if (a.z * b.z < 0 && (!InDoor(a, d, -Wall) || !InDoor(a, d, Wall))) continue;
                float length2 = d.sqrMagnitude;
                float cosines = ab * ba / length2;
                float a0 = cells[i].area, a1 = cells[j].area;
                exchange[i * Count + j] = exchange[j * Count + i] =
                    cosines * a0 * a1 / (PI * length2 + .5f * (a0 + a1));
            }

            foreach (bool open in new[] { false, true })
            {
                var links = FormFactors(cells, exchange, open);
                for (int source = 0; source < 3; ++source)
                    Solve(cells, links, pixels, source, open);
            }

            var tex = new Texture2D(N * 6, N * 2 * Layers * 2, TextureFormat.RGBAHalf, false, true)
                { name = "TwoRoomsTransfer", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            tex.SetPixels(pixels);
            tex.Apply(false, false);
            Store(tex);

            Store(cookie);
            AssetDatabase.SaveAssets();
        }

        static void Store(Texture texture)
        {
            string path = Path + texture.name + ".asset";
            var old = AssetDatabase.LoadAssetAtPath<Texture>(path);
            if (!old) AssetDatabase.CreateAsset(texture, path);
            else
            {
                EditorUtility.CopySerialized(texture, old);
                if (old is Texture2D response) response.Apply(false, false);
                if (old is Cubemap distribution) distribution.Apply(false, false);
                EditorUtility.SetDirty(old);
                Object.DestroyImmediate(texture);
            }
        }

        static bool InDoor(Vector3 a, Vector3 d, float z)
        {
            Vector3 p = a + d * ((z - a.z) / d.z);
            return Abs(p.x) < 1.73f && p.y < 3.73f;
        }

        // Elements of the opal glass: a cylinder closed by a half ellipsoid, in
        // the axes of the light. The area vector points outwards.
        static (Vector3 p, Vector3 area)[] Glass()
        {
            const int rings = 10, sides = 40;
            const float radius = .136f, bottom = -.114f, depth = .145f;
            var glass = new (Vector3, Vector3)[rings * 2 * sides];
            for (int i = 0; i < rings * 2 * sides; ++i)
            {
                float turn = 2 * PI * (i % sides + .5f) / sides, k = i / sides % rings + .5f;
                var round = new Vector3(Cos(turn), 0, Sin(turn));
                if (i < rings * sides)
                {
                    float step = (Hood - bottom) / rings;
                    glass[i] = (radius * round + (bottom + k * step) * Vector3.up, round * (step * radius * 2 * PI / sides));
                }
                else
                {
                    float step = PI / 2 / rings, c = Cos(k * step), v = Sin(k * step);
                    Vector3 normal = depth * c * round - radius * v * Vector3.up;
                    glass[i] = (radius * c * round + (bottom - depth * v) * Vector3.up,
                        normal * (step * radius * c * 2 * PI / sides));
                }
            }
            return glass;
        }

        // Luminous area seen from the direction d. The hood covers the glass from
        // above, the reflector covers the quarter that faces the wall (+z).
        const float Hood = .152f;
        static float Distribution((Vector3 p, Vector3 area)[] glass, Vector3 d)
        {
            const float brim = .194f, reflector = .156f;
            float flat = d.x * d.x + d.z * d.z, sum = 0;
            foreach (var (p, area) in glass)
            {
                float seen = Vector3.Dot(area, d);
                if (seen <= 0) continue;
                if (d.y > 1e-4f)
                {
                    Vector3 q = p + d * ((Hood - p.y) / d.y);
                    if (q.x * q.x + q.z * q.z < brim * brim) continue;
                }
                if (flat > 1e-6f)
                {
                    float b = p.x * d.x + p.z * d.z, c = p.x * p.x + p.z * p.z - reflector * reflector;
                    Vector3 q = p + d * ((Sqrt(b * b - flat * c) - b) / flat);
                    if (q.z > Abs(q.x) && q.y > -.2f) continue;
                }
                sum += seen;
            }
            return sum;
        }

        // Photometry of the lantern as a cookie of its point light, 1 at the peak.
        static Cubemap Photometry((Vector3 p, Vector3 area)[] glass, out float peak)
        {
            const int size = 64;
            var cookie = new Cubemap(size, TextureFormat.RGBAHalf, false) { name = "LanternDistribution" };
            var alpha = new Color[6][];
            peak = 0;
            for (int face = 0; face < 6; ++face)
            {
                alpha[face] = new Color[size * size];
                for (int i = 0; i < size * size; ++i)
                {
                    float u = (i % size + .5f) * 2 / size - 1, v = (i / size + .5f) * 2 / size - 1;
                    var d = face == 0 ? new Vector3(1, -v, -u) : face == 1 ? new Vector3(-1, -v, u) :
                        face == 2 ? new Vector3(u, 1, v) : face == 3 ? new Vector3(u, -1, -v) :
                        face == 4 ? new Vector3(u, -v, 1) : new Vector3(-u, -v, -1);
                    float seen = Distribution(glass, d.normalized);
                    alpha[face][i] = new Color(1, 1, 1, seen);
                    peak = Max(peak, seen);
                }
            }
            for (int face = 0; face < 6; ++face)
            {
                for (int i = 0; i < size * size; ++i) alpha[face][i].a /= peak;
                cookie.SetPixels(alpha[face], (CubemapFace)face);
            }
            cookie.Apply(false, false);
            return cookie;
        }

        // One corner of the window as seen from p past both faces of the wall, as
        // in VisibleWindow of the runtime shader. x is the height, y the z axis.
        static Vector2 Edge(Vector3 p, float height, float z, bool lower)
        {
            float depth = Max(1e-3f, p.x + 4.265f), f = Min(.999f, .111f / depth), g = -.166f / depth;
            Vector2 edge = new Vector2(height, z), at = new Vector2(p.y, p.z);
            Vector2 inner = (edge - f * at) / (1 - f), outer = (edge - g * at) / (1 - g);
            return lower ? Vector2.Max(inner, outer) : Vector2.Min(inner, outer);
        }

        static Patch Sample(int index, Light lamp, Vector3 sun, (Vector3 p, Vector3 area)[] glass, float peak)
        {
            int face = index % Room / (N * N), axis = face / 2;
            int u = axis == 0 ? 2 : 0, v = axis == 1 ? 2 : 1;
            var size = new Vector3(2 * HalfWidth, Height, End - Wall);
            var min = new Vector3(-HalfWidth, 0, index < Room ? -End : Wall);
            var p = min;
            p[axis] += (face % 2) * size[axis];
            p[u] += (index % N + .5f) * size[u] / N;
            p[v] += ((index / N) % N + .5f) * size[v] / N;
            var normal = Vector3.zero;
            normal[axis] = face % 2 == 0 ? 1 : -1;
            bool aperture = Abs(p.z) < .5f && Abs(p.x) < 1.73f && p.y < 3.73f;
            Vector3 rho = TwoRoomsLightScattering.Reflectance[aperture ? 3 : face == 2 ? 0 : face == 3 ? 1 : 2];
            // Flux into the window leaves the room instead of bouncing off stone.
            if (face == 0 && p.y > 2.772f && p.y < 3.808f && p.z > 3.92f && p.z < 7)
                rho = Vector3.zero;
            // The entry can see a portion of the sky when the leaf is open.
            // Include that flux in the solve so it can reflect back onto the
            // brass and the blue masonry around the opening.
            float sky = 0;
            var low = Edge(p, 2.772f, 3.92f, true);
            var gap = Vector2.Max(Edge(p, 3.808f, 7, false) - low, Vector2.zero);
            float area = gap.x * gap.y * (1 - 8 * .06231f / 3.08f) / 8;
            for (int k = 0; k < 8; ++k)
            {
                // Same 2 x 4 quadrature and uncovered window area as WindowReturn.
                Vector3 r = new Vector3(-4.265f, low.x + (k%2 + .5f)*gap.x/2, low.y + (k/2 + .5f)*gap.y/4) - p;
                if (index < Room && (!InDoor(p,r,-Wall) || !InDoor(p,r,Wall))) continue;
                Vector3 d = r.normalized;
                sky += Max(0,Vector3.Dot(normal,d)) * Max(0,-d.x) * area / (PI*r.sqrMagnitude+area);
            }
            float light = 0, day = 0;
            Vector3 bulb = lamp.transform.position;
            // Supersample the narrow bars and the steep falloff near the lamp.
            const int samples = 6;
            for (int y = 0; y < samples; ++y)
            for (int x = 0; x < samples; ++x)
            {
                var point = p;
                point[u] += ((x + .5f) / samples - .5f) * size[u] / N;
                point[v] += ((y + .5f) / samples - .5f) * size[v] / N;
                Vector3 r = point - bulb;
                float cosine = -Vector3.Dot(r.normalized, normal);
                if (cosine > 0 && (index < Room || InDoor(bulb, r, -Wall) && InDoor(bulb, r, Wall)))
                {
                    // Same falloff as TwoRoomsLight.cginc.
                    float t = r.sqrMagnitude / (lamp.range * lamp.range), window = Clamp01(1 - t*t);
                    light += cosine * window * window / (r.sqrMagnitude + .04f) *
                        Distribution(glass, lamp.transform.InverseTransformDirection(r).normalized) / peak;
                }
                if (index >= Room)
                {
                    Vector3 hit = point - sun * ((point.x + 4.265f) / sun.x);
                    float bar = Abs(Repeat(hit.z - 4.26222f + .171111f, .342222f) - .171111f);
                    if (hit.y > 2.95f && hit.y < 3.69f && hit.z > 3.98f && hit.z < 6.92f && bar > .032f)
                        day += Max(0, -Vector3.Dot(sun, normal));
                }
            }
            return new Patch { p = p, normal = normal, reflectance = rho, doorway = aperture,
                area = size[u]*size[v]/(N*N), direct = new Vector3(light, day, sky*samples*samples) / (samples*samples) };
        }

        static float[] FormFactors(Patch[] cells, float[] exchange, bool open)
        {
            var links = new float[exchange.Length];
            var scale = new float[Count];
            for (int i = 0; i < Count; ++i)
            {
                float area = 0;
                for (int j = 0; j < Count; ++j)
                {
                    if (open ? cells[j].doorway : i / Room != j / Room) continue;
                    area += exchange[i * Count + j];
                }
                // Never redistribute light lost through gaps. If a patch sees
                // more than a hemisphere, also limit the reverse transfer.
                scale[i] = cells[i].area / Max(area, cells[i].area);
            }
            float peak = 0;
            for (int i = 0; i < Count; ++i)
            {
                float total = 0;
                for (int j = 0; j < Count; ++j)
                {
                    if (open ? cells[j].doorway : i / Room != j / Room) continue;
                    int k = i * Count + j;
                    links[k] = exchange[k] * Min(scale[i],scale[j]) / cells[i].area;
                    total += links[k];
                }
                peak = Max(peak, total);
            }
            if (peak > 1.00001f) throw new System.InvalidOperationException("Non-conservative light transfer.");
            Debug.Log($"TwoRooms form factors, open={open}, maximum row sum={peak:F6}");
            return links;
        }

        static void Solve(Patch[] cells, float[] links, Color[] pixels, int source, bool open)
        {
            int layer = source * 2 + (open ? 1 : 0), home = source == 0 ? 0 : 1;
            var outgoing = new Vector3[Count];
            var next = new Vector3[Count];
            var direct = new float[Count];
            var returned = new Vector3[Count];
            var incoming = new Vector3[Count];
            for (int i = 0; i < Count; ++i)
            {
                if (open && cells[i].doorway) continue;
                if (open || i / Room == home) direct[i] = cells[i].direct[source];
                outgoing[i] = cells[i].reflectance * direct[i];
            }
            for (int bounce = 0; bounce < 7; ++bounce)
            {
                for (int i = 0; i < Count; ++i)
                {
                    int first = open ? 0 : i / Room * Room;
                    int last = open ? Count : first + Room;
                    Vector3 sum = Vector3.zero;
                    for (int j = first; j < last; ++j)
                    {
                        float f = links[i * Count + j];
                        if (f == 0) continue;
                        sum.x += outgoing[j].x * f;
                        sum.y += outgoing[j].y * f;
                        sum.z += outgoing[j].z * f;
                    }
                    incoming[i] += sum;
                    returned[i] += outgoing[i];
                    next[i] = open && cells[i].doorway ? Vector3.zero : Vector3.Scale(sum, cells[i].reflectance);
                }
                (outgoing, next) = (next, outgoing);
            }

            // Store a cosine-weighted mean direction, including the floor and all
            // wall returns. Its normal projection restores the flat-face result
            // when the material has no normal map. No extra light is added.
            var luma = new Vector3(.2126f, .7152f, .0722f);
            for (int i = 0; i < Count; ++i)
            {
                int first = open ? 0 : i / Room * Room;
                int last = open ? Count : first + Room;
                Vector3 moment = Vector3.zero;
                for (int j = first; j < last; ++j)
                {
                    float weight = links[i * Count + j] * Vector3.Dot(luma, returned[j]);
                    if (weight > 0) moment += (cells[j].p - cells[i].p).normalized * weight;
                }
                int row = i / Room * N + (i / N % N);
                int col = i % Room / (N*N) * N + i % N;
                int k = layer * Count + row * (6*N) + col;
                Vector3 e = incoming[i];
                pixels[k] = new Color(e.x, e.y, e.z, direct[i]);
                pixels[k + Layers * Count] = new Color(moment.x, moment.y, moment.z,
                    Vector3.Dot(moment, cells[i].normal));
            }
        }
    }
}
