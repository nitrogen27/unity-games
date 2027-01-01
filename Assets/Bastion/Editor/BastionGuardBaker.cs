using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace HelloWorldRoom.EditorTools
{
    // The sentries' skin, made from their own geometry: a unique unwrap of each
    // part and one atlas of albedo, relief and metal / occlusion / smoothness,
    // computed texel by texel in the part's space. Materials come from the tile
    // of the Field Kit atlas that each triangle used. Nothing is downloaded.
    public static partial class BastionGuardBaker
    {
        private const string Folder = "Assets/Bastion/";
        private const string Prefab = Folder + "BastionEncounter.prefab";
        private const string Source = Folder + "BastionMeshes.asset";
        private const string Meshes = Folder + "BastionGuardMeshes.asset";
        private const int Size = 2048;

        private sealed class Part
        {
            public string name;
            public Mesh mesh;               // the new one, unwrapped
            public Vector3[] p, n;
            public Vector4[] t;
            public Vector2[] uv;            // in the atlas
            public int[] tris;
            public int[] tile;              // per triangle
            public Kind[] kinds;            // per triangle, where the tile is not enough
            public bool held;               // in the player's hands, looked at from centimetres
            public Seam[] seams;            // per triangle, the stitching of a gloved finger
            public Matrix4x4 rest;          // to the sentry's space, as the prefab stands
            public float area, cover;
            public Rect rect;
        }

        [MenuItem("Tools/Bastion/Bake guard, sidearm and blood textures")]
        public static void Bake()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var source = AssetDatabase.LoadAllAssetsAtPath(Source).OfType<Mesh>()
                .ToDictionary(m => m.name == "BastionMeshes" ? "Jacket" : m.name);
            var root = PrefabUtility.LoadPrefabContents(Prefab);
            try
            {
                var renderers = root.GetComponentsInChildren<BastionGuard>(true)
                    .SelectMany(g => g.GetComponentsInChildren<MeshRenderer>(true)).ToArray();
                var parts = new Dictionary<string, Part>();
                var owner = root.GetComponentsInChildren<BastionGuard>(true).OrderBy(g => g.name).First();
                foreach (var renderer in owner.GetComponentsInChildren<MeshRenderer>(true))
                {
                    string name = SourceName(renderer.name);
                    if (parts.ContainsKey(name)) continue;
                    var part = Unwrap(name, source[name]);
                    part.rest = owner.transform.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
                    parts.Add(name, part);
                }
                Lay(parts.Values.ToList());
                Debug.Log($"[BAKE] unwrapped {parts.Count} parts in {watch.Elapsed.TotalSeconds:F1} s");

                Paint(parts, "BastionGuard");
                Detail("BastionGuard_Weave.png", false);
                Detail("BastionGuard_Grain.png", true);
                Debug.Log($"[BAKE] painted in {watch.Elapsed.TotalSeconds:F1} s");

                var saved = Save(Meshes, "Guard Jacket", parts.Values.Select(p => p.mesh).ToList());
                var material = Skin("BastionGuard.mat", "BastionGuard", 52);
                foreach (var renderer in renderers)
                {
                    renderer.GetComponent<MeshFilter>().sharedMesh = saved["Guard " + SourceName(renderer.name)];
                    renderer.sharedMaterial = material;
                }
                Sheet();
                Gore(root);
                Sidearm(root);
                PrefabUtility.SaveAsPrefabAsset(root, Prefab);
                Debug.Log($"[BAKE] {renderers.Length} renderers dressed in {watch.Elapsed.TotalSeconds:F1} s");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
            AssetDatabase.SaveAssets();
        }

        private static string SourceName(string renderer) => renderer switch
        {
            "Jacket" or "Mask" or "Carbine" or "Left Sleeve" or "Right Sleeve" or "Left Glove" or "Right Glove" =>
                renderer.Replace(" ", ""),
            _ => renderer.Substring(renderer.IndexOf(' ') + 1)
        };

        private static Part Unwrap(string name, Mesh original)
        {
            // The tile of each triangle, found again by its corners afterwards.
            var uv = original.uv;
            var at = original.vertices;
            var index = original.triangles;
            var tiles = new Dictionary<(Vector3, Vector3, Vector3), int>();
            var kept = new List<int>(index.Length);
            for (int i = 0; i < index.Length; i += 3)
            {
                var c = uv[index[i]];
                int tile = (int)(c.x * 8) + 8 * (int)(c.y * 4);
                // The little white squares that stood for highlights on the
                // goggles: the lenses now take real ones from the lamps.
                if (tile == 13) continue;
                tiles[(at[index[i]], at[index[i + 1]], at[index[i + 2]])] = tile;
                kept.Add(index[i]);
                kept.Add(index[i + 1]);
                kept.Add(index[i + 2]);
            }

            var mesh = new Mesh { name = "Guard " + name, indexFormat = original.indexFormat };
            mesh.vertices = original.vertices;
            mesh.normals = original.normals;
            mesh.uv = original.uv;
            mesh.triangles = kept.ToArray();
            UnwrapParam.SetDefaults(out var how);
            how.hardAngle = 66;
            how.packMargin = 5f / 600;
            Unwrapping.GenerateSecondaryUVSet(mesh, how);

            var part = new Part
            {
                name = name, mesh = mesh, p = mesh.vertices, n = mesh.normals,
                uv = mesh.uv2, tris = mesh.triangles
            };
            part.tile = new int[part.tris.Length / 3];
            int lost = 0;
            for (int i = 0; i < part.tile.Length; ++i)
            {
                var key = (part.p[part.tris[3 * i]], part.p[part.tris[3 * i + 1]], part.p[part.tris[3 * i + 2]]);
                if (tiles.TryGetValue(key, out int tile)) part.tile[i] = tile;
                else ++lost;
                Vector3 a = key.Item1, b = key.Item2, c = key.Item3;
                part.area += Vector3.Cross(b - a, c - a).magnitude * .5f;
                Vector2 ua = part.uv[part.tris[3 * i]], ub = part.uv[part.tris[3 * i + 1]], uc = part.uv[part.tris[3 * i + 2]];
                part.cover += Mathf.Abs((ub.x - ua.x) * (uc.y - ua.y) - (ub.y - ua.y) * (uc.x - ua.x)) * .5f;
            }
            if (lost > 0) Debug.LogWarning($"[BAKE] {name}: {lost} triangles lost their material");
            return part;
        }

        // A square of the atlas for each part, and its uv moved into it.
        private static void Lay(List<Part> parts)
        {
            Pack(parts);
            foreach (var part in parts)
            {
                for (int i = 0; i < part.uv.Length; ++i)
                    part.uv[i] = part.rect.position + Vector2.Scale(part.uv[i], part.rect.size);
                part.mesh.uv = part.uv;
                part.mesh.uv2 = null;
                part.mesh.RecalculateTangents();
                part.t = part.mesh.tangents;
            }
        }

        // A square for each part, its texels in proportion to its surface; the
        // head and the weapon are looked at closest and get more.
        private static void Pack(List<Part> parts)
        {
            float Weight(Part p) => p.name == "Mask" ? 1.35f : p.name == "Carbine" ? 1.2f
                : p.name == "Jacket" ? 1.05f : p.name == "Boot" || p.name == "Thigh" ? .85f : 1;
            var side = parts.ToDictionary(p => p, p => Mathf.Sqrt(p.area / Mathf.Max(.15f, p.cover)) * Weight(p));
            var order = parts.OrderByDescending(p => side[p]).ToList();
            float low = 10, high = 4000;
            var placed = new Dictionary<Part, Rect>();
            for (int step = 0; step < 24; ++step)
            {
                float k = (low + high) * .5f;
                var trial = new Dictionary<Part, Rect>();
                var free = new List<RectInt> { new RectInt(0, 0, Size, Size) };
                bool fits = true;
                foreach (var part in order)
                {
                    int s = Mathf.CeilToInt(side[part] * k);
                    // Best short side fit among the free rectangles.
                    int best = -1, spare = int.MaxValue;
                    for (int i = 0; i < free.Count; ++i)
                    {
                        var f = free[i];
                        if (f.width < s || f.height < s) continue;
                        int left = Mathf.Min(f.width - s, f.height - s);
                        if (left < spare) { spare = left; best = i; }
                    }
                    if (best < 0) { fits = false; break; }
                    var slot = free[best];
                    free.RemoveAt(best);
                    trial[part] = new Rect(slot.x, slot.y, s, s);
                    if (slot.width - s > slot.height - s)
                    {
                        free.Add(new RectInt(slot.x + s, slot.y, slot.width - s, slot.height));
                        free.Add(new RectInt(slot.x, slot.y + s, s, slot.height - s));
                    }
                    else
                    {
                        free.Add(new RectInt(slot.x, slot.y + s, slot.width, slot.height - s));
                        free.Add(new RectInt(slot.x + s, slot.y, slot.width - s, s));
                    }
                }
                if (fits) { low = k; placed = trial; }
                else high = k;
            }
            foreach (var part in parts)
            {
                var r = placed[part];
                part.rect = new Rect((r.x + 2) / Size, (r.y + 2) / Size, (r.width - 4) / Size, (r.height - 4) / Size);
                Debug.Log($"[BAKE] {part.name}: {r.width} px, {part.area:F2} m2, {r.width * Mathf.Sqrt(part.cover / part.area):F0} texels/m");
            }
        }

        // The first mesh is the asset itself and so goes by the file's name.
        private static Dictionary<string, Mesh> Save(string path, string main, List<Mesh> made)
        {
            string file = Path.GetFileNameWithoutExtension(path);
            var existing = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>()
                .ToDictionary(m => m.name == file ? main : m.name);
            var result = new Dictionary<string, Mesh>();
            foreach (var mesh in made.OrderBy(m => m.name == main ? "" : m.name))
            {
                string name = mesh.name;
                if (existing.TryGetValue(name, out var old))
                {
                    string kept = old.name;
                    EditorUtility.CopySerialized(mesh, old);
                    old.name = kept;
                    result[name] = old;
                    continue;
                }
                if (AssetDatabase.LoadMainAssetAtPath(path) == null)
                {
                    mesh.name = file;
                    AssetDatabase.CreateAsset(mesh, path);
                }
                else AssetDatabase.AddObjectToAsset(mesh, path);
                result[name] = mesh;
            }
            return result;
        }

        private static Material Skin(string file, string maps, float detail)
        {
            string path = Folder + file;
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!material)
            {
                material = new Material(Shader.Find("WolfMini/Bastion/Guard"));
                AssetDatabase.CreateAsset(material, path);
            }
            material.shader = Shader.Find("WolfMini/Bastion/Guard");
            material.SetTexture("_MainTex", AssetDatabase.LoadAssetAtPath<Texture2D>(Folder + maps + "_Albedo.png"));
            material.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>(Folder + maps + "_Normal.png"));
            material.SetTexture("_MetallicGlossMap", AssetDatabase.LoadAssetAtPath<Texture2D>(Folder + maps + "_Mask.png"));
            material.SetFloat("_DetailScale", detail);
            material.SetTexture("_Weave", AssetDatabase.LoadAssetAtPath<Texture2D>(Folder + "BastionGuard_Weave.png"));
            material.SetTexture("_Grain", AssetDatabase.LoadAssetAtPath<Texture2D>(Folder + "BastionGuard_Grain.png"));
            material.enableInstancing = false;
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssetIfDirty(material);
            return material;
        }

        // One tile of cloth weave or leather grain, slopes in red and green and
        // shading in alpha, repeated over the atlas by the shader.
        private static void Detail(string file, bool leather)
        {
            const int size = 256;
            var height = new float[size * size];
            Parallel.For(0, size, y =>
            {
                for (int x = 0; x < size; ++x)
                {
                    float u = (x + .5f) / size, v = (y + .5f) / size;
                    if (leather)
                    {
                        float edge = Cells2(u, v, 19);
                        height[x + y * size] = .75f * Step(0, .4f, edge) + .25f * Ripple(u, v, 64) + .2f * Ripple(u, v, 11);
                        continue;
                    }
                    const int threads = 24;
                    float a = u * threads + .35f * Ripple(u, v, 13), b = v * threads + .35f * Ripple(v, u, 17);
                    int i = Mathf.FloorToInt(a), j = Mathf.FloorToInt(b);
                    float warp = Mathf.Sin(Mathf.PI * (a - i)), weft = Mathf.Sin(Mathf.PI * (b - j));
                    float weave = ((i - j) % 4 + 4) % 4 < 2 ? warp * (.6f + .4f * weft) : weft * (.6f + .4f * warp);
                    height[x + y * size] = .55f * weave + .45f * Ripple(u, v, 96) + .25f * Ripple(u, v, 40);
                }
            });
            float mean = height.Average();
            var pixels = new Color32[size * size];
            float strength = leather ? 2.6f : 1.9f;
            for (int y = 0; y < size; ++y)
            for (int x = 0; x < size; ++x)
            {
                float across = height[(x + 1) % size + y * size] - height[(x + size - 1) % size + y * size];
                float along = height[x + (y + 1) % size * size] - height[x + (y + size - 1) % size * size];
                pixels[x + y * size] = new Color32(Byte(.5f - .5f * strength * across), Byte(.5f - .5f * strength * along), 255,
                    Byte(.5f + .55f * (height[x + y * size] - mean)));
            }
            Write(file, pixels, false, false, size, true);
        }

        // Gradient noise that repeats every `period` steps of the tile.
        private static float Ripple(float u, float v, int period)
        {
            float x = u * period, y = v * period;
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
            x -= ix;
            y -= iy;
            float Corner(int dx, int dy) => Slope(Lattice(((ix + dx) % period + period) % period,
                ((iy + dy) % period + period) % period, period), x - dx, y - dy, 0);
            float s = x * x * (3 - 2 * x), t = y * y * (3 - 2 * y);
            return Mathf.Lerp(Mathf.Lerp(Corner(0, 0), Corner(1, 0), s), Mathf.Lerp(Corner(0, 1), Corner(1, 1), s), t);
        }

        private static float Cells2(float u, float v, int period)
        {
            float x = u * period, y = v * period, first = 9, second = 9;
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
            for (int dx = -1; dx <= 1; ++dx)
            for (int dy = -1; dy <= 1; ++dy)
            {
                int cx = ix + dx, cy = iy + dy;
                int h = Lattice((cx % period + period) % period, (cy % period + period) % period, 5);
                float px = cx + (h & 1023) / 1024f - x, py = cy + (h >> 10 & 1023) / 1024f - y;
                float d = px * px + py * py;
                if (d < first) { second = first; first = d; }
                else if (d < second) second = d;
            }
            return Mathf.Sqrt(second) - Mathf.Sqrt(first);
        }

        private static void Write(string file, Color32[] pixels, bool colour, bool normal, int size = Size, bool tiled = false)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false, !colour);
            texture.SetPixels32(pixels);
            File.WriteAllBytes(Folder + file, texture.EncodeToPNG());
            Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(Folder + file, ImportAssetOptions.ForceUpdate);
            var importer = (TextureImporter)AssetImporter.GetAtPath(Folder + file);
            importer.textureType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            importer.sRGBTexture = colour;
            importer.alphaSource = TextureImporterAlphaSource.FromInput;
            importer.alphaIsTransparency = false;
            importer.mipmapEnabled = true;
            importer.wrapMode = tiled ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            importer.anisoLevel = 8;
            importer.maxTextureSize = size;
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.SaveAndReimport();
        }
    }
}
