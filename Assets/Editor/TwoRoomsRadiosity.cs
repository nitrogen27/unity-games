#if !UNITY_6000_7_OR_NEWER
using UnityEditor;
using UnityEngine;
using static UnityEngine.Mathf;

namespace HelloWorldRoom.Editor
{
    // Static, low-frequency diffuse transfer for the rooms and the two arms of the T.
    // The lower half stores RGB indirect irradiance and direct light in alpha.
    // The upper half stores the angular moment of the same reflected flux.
    // Solve at unit power for each lamp, the sun and the sky separately, for all
    // four combinations of the two doors.
    // Reflections and the current light colours/intensities are evaluated at runtime.
    internal static class TwoRoomsRadiosity
    {
        // Layout and ordering match Interior() and Patch() in the lighting shaders.
        const int N = 12, Room = 6 * N * N, Count = Room * 4, States = 4;
        const int Sources = 3 + TwoRoomsLightScattering.PendantCount, Layers = Sources * States;
        const float Wall = .49f, FarDoor = 8.18f, Fork = 6f;
        static readonly Bounds[] Interiors = {
            new(new Vector3(0, 2.1f, -4.095f), new Vector3(8.307692f, 4.2f, 7.21f)),
            new(new Vector3(0, 2.1f, FarDoor + 4.095f), new Vector3(8.307692f, 4.2f, 7.21f)),
            new(new Vector3(-4.8f, 2.1f, FarDoor/2), new Vector3(21.6f, 4.2f, 7.2f)),
            new(new Vector3(9.6f, 2.1f, FarDoor/2), new Vector3(7.2f, 4.2f, 31.2f))
        };
        const string Path = "Assets/Materials/TwoRooms/";
        struct Patch
        {
            public Vector3 p, normal, reflectance;
            // Unit lantern, sun, sky, then the five independent pendant lights.
            public float[] direct;
            public float area;
            public int opening; // 1 entry, 2 window, 4 permanently open junction
            public bool Open(int state) => (opening & (state | 4)) != 0;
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
            var lighting = group.GetComponent<TwoRoomsLightScattering>();
            var pendants = new Vector4[TwoRoomsLightScattering.PendantCount];
            for (int i = 0; i < pendants.Length; ++i)
            {
                Light source = lighting.Pendant(i);
                if (!source) throw new System.InvalidOperationException($"Missing corridor light {i}");
                var centre = source.transform.position;
                pendants[i] = new Vector4(centre.x, centre.y, centre.z, 1 / (source.range * source.range));
            }
            var glass = Glass();
            var cookie = Photometry(glass, out float peak);
            var cells = new Patch[Count];
            var pixels = new Color[Count * Layers * 2];
            for (int i = 0; i < Count; ++i)
                cells[i] = Sample(i, lamp, sun, glass, peak, pendants);

            // Store the reciprocal exchange area A_i F_ij = A_j F_ji.
            // A symmetric finite-area kernel bounds the near-field approximation.
            var exchange = new float[Count * Count];
            for (int i = 0; i < Count; ++i)
            for (int j = 0; j < i; ++j)
            {
                Vector3 a = cells[i].p, b = cells[j].p, d = b - a;
                float ab = Vector3.Dot(cells[i].normal, d), ba = -Vector3.Dot(cells[j].normal, d);
                if (ab <= 0 || ba <= 0) continue;
                if (i / Room != j / Room && !Visible(a, b, i / Room, j / Room)) continue;
                float length2 = d.sqrMagnitude;
                float cosines = ab * ba / length2;
                float a0 = cells[i].area, a1 = cells[j].area;
                exchange[i * Count + j] = exchange[j * Count + i] =
                    cosines * a0 * a1 / (PI * length2 + .5f * (a0 + a1));
            }

            var links = new float[exchange.Length];
            for (int state = 0; state < States; ++state)
            {
                FormFactors(cells, exchange, links, state);
                for (int source = 0; source < Sources; ++source)
                    Solve(cells, links, pixels, source, state);
            }

            var tex = new Texture2D(N * 6, N * Interiors.Length * Layers * 2, TextureFormat.RGBAHalf, false, true)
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

        // A straight segment must pass through both reveals of every intervening
        // door and through the mouth of the T, not the walls beside it.
        static bool Visible(Vector3 a, Vector3 b, int from, int to)
        {
            if (from == to) return true;
            Vector3 d = b - a;
            if ((from == 0 || to == 0) && (!InDoor(a,d,-Wall) || !InDoor(a,d,Wall))) return false;
            if ((from == 1 || to == 1) && (!InDoor(a,d,FarDoor-Wall) || !InDoor(a,d,FarDoor+Wall))) return false;
            if (from != 3 && to != 3) return true;
            float z = a.z + (Fork - a.x) * d.z / d.x;
            return z > Wall && z < FarDoor-Wall;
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

        static Patch Sample(int index, Light lamp, Vector3 sun, (Vector3 p, Vector3 area)[] glass, float peak, Vector4[] pendants)
        {
            int face = index % Room / (N * N), axis = face / 2;
            int u = axis == 0 ? 2 : 0, v = axis == 1 ? 2 : 1;
            int room = index / Room;
            var size = Interiors[room].size;
            var p = Interiors[room].min;
            p[axis] += (face % 2) * size[axis];
            p[u] += (index % N + .5f) * size[u] / N;
            p[v] += ((index / N) % N + .5f) * size[v] / N;
            var normal = Vector3.zero;
            normal[axis] = face % 2 == 0 ? 1 : -1;
            int opening = 0;
            if (axis == 2 && Abs(p.x) < 1.73f && p.y < 3.73f)
            {
                if (Abs(p.z) < .5f) opening = 1;
                if (Abs(p.z-FarDoor) < .5f) opening = 2;
            }
            if ((room == 2 && face == 1) || (room == 3 && face == 0 && p.z > Wall && p.z < FarDoor-Wall))
                opening = 4;
            Vector3 rho = TwoRoomsLightScattering.Reflectance[opening != 0 ? 3 : face == 2 ? 0 : face == 3 ? 1 : 2];
            // Flux into the window leaves the room instead of bouncing off stone.
            if (room == 1 && face == 0 && p.y > 2.772f && p.y < 3.808f && p.z > FarDoor+3.92f && p.z < FarDoor+7)
                rho = Vector3.zero;
            // The window moved with the second room. Clip the visible sky by
            // the jambs and by both doorways before solving the bounces.
            float sky = 0;
            var low = Edge(p, 2.772f, FarDoor+3.92f, true);
            var gap = Vector2.Max(Edge(p, 3.808f, FarDoor+7, false) - low, Vector2.zero);
            float area = gap.x * gap.y * (1 - 8 * .06231f / 3.08f) / 8;
            for (int k = 0; k < 8; ++k)
            {
                // Same 2 x 4 quadrature and uncovered window area as WindowReturn.
                Vector3 r = new Vector3(-4.265f, low.x + (k%2 + .5f)*gap.x/2, low.y + (k/2 + .5f)*gap.y/4) - p;
                if (!Visible(p,p+r,room,1)) continue;
                Vector3 d = r.normalized;
                sky += Max(0,Vector3.Dot(normal,d)) * Max(0,-d.x) * area / (PI*r.sqrMagnitude+area);
            }
            var direct = new float[Sources];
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
                for (int j = 0; j < pendants.Length; ++j)
                {
                    Vector3 centre = pendants[j], delta = point - centre;
                    float dist2 = delta.sqrMagnitude, t2 = dist2 * pendants[j].w;
                    if (t2 >= 1 || !Visible(centre, point, centre.x < Fork ? 2 : 3, room)) continue;
                    float distance = Sqrt(dist2), facing = Max(0, -Vector3.Dot(normal,delta) / distance);
                    // Match PendantProfile and LampFalloff in TwoRoomsLight.cginc.
                    float down = -delta.y / distance, rim = Clamp01((down + .55f) / .55f), d = Clamp01(down);
                    float clear = Clamp01((distance - .55f) / .15f);
                    float profile = rim*rim*(3-2*rim) * (.46f + .56f*d) * clear*clear*(3-2*clear);
                    direct[3+j] += profile * facing * (1-t2*t2)*(1-t2*t2) / ((dist2+.04f)*samples*samples);
                }
                Vector3 r = point - bulb;
                float cosine = -Vector3.Dot(r.normalized, normal);
                if (cosine > 0 && Visible(bulb,point,0,room))
                {
                    // Same falloff as TwoRoomsLight.cginc.
                    float t = r.sqrMagnitude / (lamp.range * lamp.range), window = Clamp01(1 - t*t);
                    light += cosine * window * window / (r.sqrMagnitude + .04f) *
                        Distribution(glass, lamp.transform.InverseTransformDirection(r).normalized) / peak;
                }
                if (point.x > -4.265f)
                {
                    Vector3 hit = point - sun * ((point.x + 4.265f) / sun.x);
                    float bar = Abs(Repeat(hit.z - FarDoor - 4.26222f + .171111f, .342222f) - .171111f);
                    if (hit.y > 2.95f && hit.y < 3.69f && hit.z > FarDoor+3.98f && hit.z < FarDoor+6.92f &&
                        bar > .032f && Visible(point,hit,room,1))
                        day += Max(0, -Vector3.Dot(sun, normal));
                }
            }
            direct[0] = light / (samples*samples);
            direct[1] = day / (samples*samples);
            direct[2] = sky;
            return new Patch { p = p, normal = normal, reflectance = rho, opening = opening,
                area = size[u]*size[v]/(N*N), direct = direct };
        }

        // A closed leaf isolates its own room. The two corridor sections always communicate.
        static int Island(int room, int state) => (1 << room) & ~state & 3;

        static void FormFactors(Patch[] cells, float[] exchange, float[] links, int state)
        {
            System.Array.Clear(links, 0, links.Length);
            var scale = new float[Count];
            for (int i = 0; i < Count; ++i)
            {
                float area = 0;
                for (int j = 0; j < Count; ++j)
                {
                    if (cells[j].Open(state) || Island(i / Room,state) != Island(j / Room,state)) continue;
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
                    if (cells[j].Open(state) || Island(i / Room,state) != Island(j / Room,state)) continue;
                    int k = i * Count + j;
                    links[k] = exchange[k] * Min(scale[i],scale[j]) / cells[i].area;
                    total += links[k];
                }
                peak = Max(peak, total);
            }
            if (peak > 1.00001f) throw new System.InvalidOperationException("Non-conservative light transfer.");
            Debug.Log($"TwoRooms form factors, doors={state}, maximum row sum={peak:F6}");
        }

        static void Solve(Patch[] cells, float[] links, Color[] pixels, int source, int state)
        {
            int layer = source * States + state, home = Island(source == 0 ? 0 : source < 3 ? 1 : 2, state);
            var outgoing = new Vector3[Count];
            var next = new Vector3[Count];
            var direct = new float[Count];
            var returned = new Vector3[Count];
            var incoming = new Vector3[Count];
            for (int i = 0; i < Count; ++i)
            {
                if (cells[i].Open(state) || Island(i / Room,state) != home) continue;
                direct[i] = cells[i].direct[source];
                outgoing[i] = cells[i].reflectance * direct[i];
            }
            for (int bounce = 0; bounce < 7; ++bounce)
            {
                for (int i = 0; i < Count; ++i)
                {
                    if (Island(i / Room,state) != home) continue;
                    Vector3 sum = Vector3.zero;
                    for (int j = 0; j < Count; ++j)
                    {
                        float f = links[i * Count + j];
                        if (f == 0) continue;
                        sum.x += outgoing[j].x * f;
                        sum.y += outgoing[j].y * f;
                        sum.z += outgoing[j].z * f;
                    }
                    incoming[i] += sum;
                    returned[i] += outgoing[i];
                    next[i] = cells[i].Open(state) ? Vector3.zero : Vector3.Scale(sum, cells[i].reflectance);
                }
                (outgoing, next) = (next, outgoing);
            }

            // Store a cosine-weighted mean direction, including the floor and all
            // wall returns. Its normal projection restores the flat-face result
            // when the material has no normal map. No extra light is added.
            var luma = new Vector3(.2126f, .7152f, .0722f);
            for (int i = 0; i < Count; ++i)
            {
                if (Island(i / Room,state) != home) continue;
                Vector3 moment = Vector3.zero;
                for (int j = 0; j < Count; ++j)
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

#endif
