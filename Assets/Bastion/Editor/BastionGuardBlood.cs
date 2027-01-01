using System.IO;
using UnityEditor;
using UnityEngine;

namespace HelloWorldRoom.EditorTools
{
    // The sheet of blood marks, drawn from scratch: four fans of spatter as a
    // wound throws them and four single drops as they flatten on landing. Each
    // pixel holds the thickness of the liquid.
    public static partial class BastionGuardBaker
    {
        private const int Tile = 256;

        private static void Sheet()
        {
            var map = new float[Tile * 4 * Tile * 2];
            for (int t = 0; t < 8; ++t)
            {
                var random = new System.Random(71 + t * 13);
                float R() => (float)random.NextDouble();
                int ox = t % 4 * Tile, oy = t / 4 * Tile;

                // A splat of liquid, in the tile's -1..1 space, long along `way`.
                void Blot(Vector2 centre, float length, float width, Vector2 way, float thick, float ragged)
                {
                    float reach = length * (1 + ragged) + .02f;
                    int x0 = Mathf.Max(0, (int)((centre.x - reach + 1) * .5f * Tile)), x1 = Mathf.Min(Tile - 1, (int)((centre.x + reach + 1) * .5f * Tile) + 1);
                    int y0 = Mathf.Max(0, (int)((centre.y - reach + 1) * .5f * Tile)), y1 = Mathf.Min(Tile - 1, (int)((centre.y + reach + 1) * .5f * Tile) + 1);
                    var side = new Vector2(way.y, -way.x);
                    for (int y = y0; y <= y1; ++y)
                    for (int x = x0; x <= x1; ++x)
                    {
                        var p = new Vector2((x + .5f) / Tile * 2 - 1, (y + .5f) / Tile * 2 - 1) - centre;
                        float u = Vector2.Dot(p, way) / length, v = Vector2.Dot(p, side) / width;
                        float e = Mathf.Sqrt(u * u + v * v);
                        if (ragged > 0 && e > 0)
                            e -= ragged * Noise(new Vector3(u / e, v / e, t * .37f + length * 7), 3.1f)
                                + ragged * .5f * Noise(new Vector3(u / e, v / e, t * .91f), 8.5f);
                        float soft = Mathf.Clamp01((1 - e) * width * Tile * .5f / 1.4f + .5f);
                        if (soft <= 0) continue;
                        float body = thick * soft * (.72f + .28f * Mathf.Clamp01(1.4f - e * 1.4f));
                        int at = ox + x + (oy + y) * Tile * 4;
                        map[at] = Mathf.Max(map[at], body);
                    }
                }

                Vector2 Polar(float angle) => new(Mathf.Sin(angle), Mathf.Cos(angle));

                if (t < 4)
                {
                    // The wound's line meets the wall low on the tile; the fan
                    // opens upward from it.
                    var origin = new Vector2(0, -.55f);
                    Blot(origin, .17f, .15f, Vector2.up, .95f, .42f);
                    for (int i = 0; i < 14; ++i)
                    {
                        float a = (R() + R() - 1) * 2.4f, far = .08f + R() * .2f;
                        Blot(origin + Polar(a) * far, .03f + R() * .075f, .025f + R() * .05f, Polar(a), .6f + R() * .4f, .3f);
                    }
                    for (int i = 0; i < 230; ++i)
                    {
                        float a = (R() + R() + R() - 1.5f) * (.85f + .25f * t % 2);
                        float far = .12f + Mathf.Pow(R(), 1.1f) * 1.3f;
                        float size = Mathf.Lerp(.034f, .0045f, far / 1.42f) * (.25f + R() * R() * 1.5f);
                        var way = Polar(a);
                        float stretch = 1 + 2.1f * far * R();
                        var at = origin + way * far;
                        if (at.x < -.94f || at.x > .94f || at.y > .94f) continue;
                        Blot(at, size * stretch, size * .72f, way, .45f + R() * .55f, 0);
                        // The tail it drew as it struck.
                        if (size > .016f) Blot(at - way * (size * stretch * 1.5f), size * stretch, size * .24f, way, .4f, 0);
                    }
                    for (int i = 0; i < 520; ++i)
                    {
                        float a = (R() + R() - 1) * 2.2f, far = Mathf.Sqrt(R()) * 1.3f;
                        var at = origin + Polar(a) * far;
                        if (at.x < -.95f || at.x > .95f || at.y > .95f || at.y < -.95f) continue;
                        float size = .0035f + R() * R() * .008f;
                        Blot(at, size, size, Vector2.up, .35f + R() * .5f, 0);
                    }
                }
                else
                {
                    // One drop: a flat body with a crown of short points, longer
                    // toward +y, where it was travelling.
                    Blot(Vector2.zero, .34f, .34f, Vector2.up, 1, .2f);
                    for (int i = 0; i < 17; ++i)
                    {
                        float a = i * 6.2832f / 17 + R() * .3f;
                        var way = Polar(a);
                        float ahead = Mathf.Max(0, way.y), length = .05f + R() * .1f + .12f * ahead * R();
                        Blot(way * (.31f + length * .5f), length, .018f + R() * .03f, way, .6f + R() * .3f, 0);
                    }
                    for (int i = 0; i < 26; ++i)
                    {
                        float a = R() * 6.2832f, far = .55f + R() * .36f;
                        var way = Polar(a);
                        float size = .01f + R() * R() * .03f;
                        Blot(way * far, size * 1.6f, size, way, .6f + R() * .4f, 0);
                    }
                }
            }
            var pixels = new Color32[map.Length];
            for (int i = 0; i < map.Length; ++i) pixels[i] = new Color32(Byte(map[i]), Byte(map[i]), Byte(map[i]), 255);
            var texture = new Texture2D(Tile * 4, Tile * 2, TextureFormat.RGBA32, false, true);
            texture.SetPixels32(pixels);
            File.WriteAllBytes(Folder + "BastionBlood.png", texture.EncodeToPNG());
            Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(Folder + "BastionBlood.png", ImportAssetOptions.ForceUpdate);
            var importer = (TextureImporter)AssetImporter.GetAtPath(Folder + "BastionBlood.png");
            importer.textureType = TextureImporterType.Default;
            importer.sRGBTexture = false;
            importer.alphaSource = TextureImporterAlphaSource.None;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.anisoLevel = 8;
            importer.mipmapEnabled = true;
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.SaveAndReimport();
        }

        // Materials for the marks, drops and mist, handed to the pistol that
        // draws them.
        private static void Gore(GameObject root)
        {
            Material Make(string file, string shader, bool instanced)
            {
                var material = AssetDatabase.LoadAssetAtPath<Material>(Folder + file);
                if (!material)
                {
                    material = new Material(Shader.Find(shader));
                    AssetDatabase.CreateAsset(material, Folder + file);
                }
                material.shader = Shader.Find(shader);
                material.enableInstancing = instanced;
                EditorUtility.SetDirty(material);
                return material;
            }
            var marks = Make("BastionStain.mat", "WolfMini/Bastion/Blood Stain", false);
            var liquid = Make("BastionDroplet.mat", "WolfMini/Bastion/Blood Drop", true);
            var haze = Make("BastionMist.mat", "WolfMini/Bastion/Blood Mist", true);
            marks.SetTexture("_MainTex", AssetDatabase.LoadAssetAtPath<Texture2D>(Folder + "BastionBlood.png"));
            EditorUtility.SetDirty(marks);

            var encounter = new SerializedObject(root.GetComponentInChildren<BastionEncounter>(true));
            encounter.FindProperty("pistol.gore").objectReferenceValue = marks;
            encounter.FindProperty("pistol.liquid").objectReferenceValue = liquid;
            encounter.FindProperty("pistol.haze").objectReferenceValue = haze;
            encounter.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
