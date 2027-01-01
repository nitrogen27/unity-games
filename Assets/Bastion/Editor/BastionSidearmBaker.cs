using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace HelloWorldRoom.EditorTools
{
    // The player's pistol and the hand that holds it, baked the same way as the
    // sentries but seen from centimetres: finer grain, its own atlas, and no
    // floor mud. Colours are linear, lengths are metres of the unscaled model.
    public static partial class BastionGuardBaker
    {
        private static void Sidearm(GameObject root)
        {
            var source = AssetDatabase.LoadAllAssetsAtPath(Folder + "Sidearm.asset").OfType<Mesh>()
                .Where(m => m.name is "Sidearm" or "Slide").ToDictionary(m => m.name);
            var parts = new Dictionary<string, Part>();
            foreach (string name in new[] { "Sidearm", "Slide" })
            {
                var part = Unwrap(name, source[name]);
                part.mesh.name = "Held " + name;
                part.held = true;
                // Far above the floor: no mud on what is held at chest height.
                part.rest = Matrix4x4.Translate(Vector3.up * 10);
                Sort(name, source[name], part);
                parts.Add(name, part);
            }
            Lay(parts.Values.ToList());
            Paint(parts, "BastionSidearm");

            var saved = Save(Folder + "BastionSidearmMeshes.asset", "Held Sidearm",
                parts.Values.Select(p => p.mesh).ToList());
            var skin = Skin("BastionSidearm.mat", "BastionSidearm", 80);
            var encounter = new SerializedObject(root.GetComponentInChildren<BastionEncounter>(true));
            encounter.FindProperty("pistol.receiver").objectReferenceValue = saved["Held Sidearm"];
            encounter.FindProperty("pistol.slide").objectReferenceValue = saved["Held Slide"];
            encounter.FindProperty("pistol.skin").objectReferenceValue = skin;
            encounter.ApplyModifiedPropertiesWithoutUndo();
        }

        // ------------------------------------------------------------ what is what

        // Steel and leather share Field Kit tiles, so what a triangle is depends
        // on the piece of the model it belongs to as well.
        private static void Sort(string mesh, Mesh original, Part part)
        {
            var pieces = Pieces(original);
            part.kinds = new Kind[part.tile.Length];
            part.seams = new Seam[part.tile.Length];
            var sewn = new Dictionary<List<Vector3>, Seam>();
            for (int i = 0; i < part.kinds.Length; ++i)
            {
                var piece = pieces[part.p[part.tris[3 * i]]];
                var box = new Bounds(piece[0], Vector3.zero);
                foreach (var corner in piece) box.Encapsulate(corner);
                part.kinds[i] = HeldKind(mesh, part.tile[i], box);
                if (part.kinds[i] is not (Kind.Glove or Kind.Pad)) continue;
                if (!sewn.TryGetValue(piece, out var seam)) sewn.Add(piece, seam = Stitching(piece));
                part.seams[i] = seam;
            }
        }

        // A finger is longer than it is thick: its seam runs along the side of
        // it that the player looks down on, up and to the left.
        private static Seam Stitching(List<Vector3> corners)
        {
            Vector3 hub = Vector3.zero;
            foreach (var p in corners) hub += p / corners.Count;
            Vector3 axis = new Vector3(.4f, .3f, .87f).normalized;
            float spread = 0, total = 0;
            for (int i = 0; i < 24; ++i)
            {
                Vector3 next = Vector3.zero;
                foreach (var p in corners) next += (p - hub) * Vector3.Dot(p - hub, axis);
                axis = next.normalized;
            }
            foreach (var p in corners)
            {
                spread += Mathf.Pow(Vector3.Dot(p - hub, axis), 2);
                total += (p - hub).sqrMagnitude;
            }
            if (spread < total * .45f) return default;
            Vector3 crown = Vector3.ProjectOnPlane(new Vector3(-.75f, .66f, 0), axis).normalized;
            Vector3 across = Vector3.Cross(crown, axis).normalized;
            return new Seam { hub = hub, axis = axis, across = across, crown = crown };
        }

        // The corners of the connected piece each corner belongs to.
        private static Dictionary<Vector3, List<Vector3>> Pieces(Mesh mesh)
        {
            var p = mesh.vertices;
            var t = mesh.triangles;
            var weld = new Dictionary<Vector3Int, int>();
            var id = new int[p.Length];
            for (int i = 0; i < p.Length; ++i)
            {
                var key = Vector3Int.RoundToInt(p[i] * 20000);
                if (!weld.TryGetValue(key, out id[i])) weld.Add(key, id[i] = weld.Count);
            }
            var up = Enumerable.Range(0, weld.Count).ToArray();
            int Find(int a)
            {
                while (up[a] != a) a = up[a] = up[up[a]];
                return a;
            }
            for (int i = 0; i < t.Length; i += 3)
            {
                up[Find(id[t[i]])] = Find(id[t[i + 1]]);
                up[Find(id[t[i + 2]])] = Find(id[t[i + 1]]);
            }
            var pieces = new Dictionary<int, List<Vector3>>();
            var result = new Dictionary<Vector3, List<Vector3>>();
            for (int i = 0; i < p.Length; ++i)
            {
                int piece = Find(id[i]);
                if (!pieces.TryGetValue(piece, out var corners)) pieces.Add(piece, corners = new List<Vector3>());
                corners.Add(p[i]);
                result[p[i]] = corners;
            }
            return result;
        }

        private static Kind HeldKind(string mesh, int tile, Bounds piece)
        {
            bool slide = mesh == "Slide";
            Vector3 c = piece.center, size = piece.size;
            return tile switch
            {
                1 or 2 => Kind.Wool,
                // The thin plates of the grip, and the ribs laid over them.
                3 => size.x < .01f ? Kind.Grip : Kind.Leather,
                4 => Kind.Brass,
                6 => Kind.Bright,
                // Glove below the frame, steel on it and on the slide.
                8 => slide || c.y > -.005f && Mathf.Abs(c.x) < .03f ? Kind.Blued : Kind.Glove,
                9 => size.x < .003f ? Kind.Grip : Kind.Pad,
                14 => Kind.Matte,
                15 => !slide && c.z > .16f ? Kind.Bore : Kind.Groove,
                16 => Kind.Dot,
                _ => Kind.Blued
            };
        }

        // Arm coordinates of the player's sleeve: across it, from the wrist back
        // toward the elbow, and across it upward.
        private static Vector3 Forearm(Vector3 p)
        {
            Vector3 along = new Vector3(.09f, -.095f, -.165f).normalized, across = Vector3.Cross(Vector3.up, along).normalized;
            Vector3 q = p - new Vector3(.03f, -.075f, -.105f);
            return new Vector3(Vector3.Dot(q, across), Vector3.Dot(q, along), Vector3.Dot(q, Vector3.Cross(along, across)));
        }

        // ------------------------------------------------------------ materials

        // Blued steel: blue-black with browned clouds, polishing lines along the
        // barrel, bright where holster and hand have taken the finish off.
        private static Surface Blued(in Spot s, Vector3 p, float cavity, float rim)
        {
            bool groove = s.kind == Kind.Groove;
            float mottle = Fbm(p, 38, 4), cloud = Fbm(p + Vector3.one * 4.2f, 17, 3);
            var colour = Mix(new Color(.082f, .093f, .116f), new Color(.100f, .092f, .090f), Step(.15f, .6f, cloud));
            colour = Shade(colour, (1 + .1f * mottle) * (groove ? .62f : 1));
            float smooth = (groove ? .48f : .64f) + .09f * mottle;
            float brush = Noise(Vector3.Scale(p, new Vector3(2400, 2400, 70)), 1);
            colour = Shade(colour, 1 + .05f * brush);
            // Brushing, scratches and pits show in colour and polish only. The flame
            // at the muzzle grazes the sides of the slide, and the least unevenness
            // there breaks its highlight into rags: relief is left to what is cut.
            float relief = 0;

            float faded = Step(.22f, .55f, Fbm(p + Vector3.one * 2.7f, 26, 5));
            colour = Mix(colour, new Color(.17f, .17f, .17f), faded * .16f);
            smooth -= .08f * faded;
            // Through to the metal on the corners, and toward the muzzle.
            // Some edges are worn and some are not, and none of them evenly.
            float corner = rim * Step(-.2f, .25f, Fbm(p, 55, 3)) * (.65f + .35f * Step(-.2f, .3f, Noise(p, 420)));
            float holster = Step(.095f, .155f, p.z) * Step(.02f, .42f, Fbm(p + Vector3.one * 6.1f, 55, 4));
            float bare = Mathf.Max(corner * .8f, holster * .3f);
            colour = Mix(colour, new Color(.42f, .405f, .385f), bare);
            smooth = Mathf.Lerp(smooth, .72f, bare);

            // Short scratches in two directions.
            float one = Step(.50f, .68f, Noise(Vector3.Scale(p, new Vector3(1500, 1500, 90)), 1))
                * Step(.05f, .3f, Fbm(p, 34, 2));
            var q = new Vector3(p.x, (p.y + p.z) * .707f, (p.y - p.z) * .707f);
            float two = Step(.54f, .70f, Noise(Vector3.Scale(q, new Vector3(1300, 1300, 110)), 1))
                * Step(.1f, .35f, Fbm(p + Vector3.one * 5, 27, 2));
            float scratch = Mathf.Max(one, two);
            colour = Mix(colour, new Color(.38f, .37f, .35f), scratch * .6f);
            smooth = Mathf.Lerp(smooth, .45f, scratch);

            // Pitting, and the film a hand leaves.
            float pit = Step(.64f, .76f, Noise(p, 850)) * Step(.2f, .45f, Fbm(p + Vector3.one * 8, 46, 3)) * (1 - bare);
            colour = Mix(colour, Shade(Rust, .7f), pit * .55f);
            float film = Step(.05f, .45f, Fbm(p + Vector3.one * 12, 33, 4));
            smooth = Mathf.Lerp(smooth - .13f * film, .3f, pit);

            // Lines along the top of the slide that keep the glare off the sights.
            if (s.part == "Slide" && s.n.y > .9f && p.y > .049f && Mathf.Abs(p.x) < .0078f)
            {
                float line = Step(.25f, .85f, Mathf.Sin(p.x * (2 * Mathf.PI / .0022f)));
                colour = Shade(colour, 1 - .4f * line);
                relief -= .00016f * line;
            }
            float cut = Stamp(s, p);
            colour = Mix(colour, new Color(.26f, .25f, .23f), cut * .55f);
            relief -= .00012f * cut;
            smooth = Mathf.Lerp(smooth, .35f, cut);
            return new Surface { colour = colour, smooth = smooth, metal = .94f - .5f * pit, relief = relief };
        }

        // Three dots by five: a letter and the digits of a serial number.
        private static readonly string[] Glyphs =
        {
            "101101110101101", null, "101101111001001", "111101111101111", "111001111100111",
            "010110010010111", "111001111001111"
        };

        // The number and a proof ring, cut into the side the player sees.
        private static float Stamp(in Spot s, Vector3 p)
        {
            if (s.part != "Slide" || p.x > -.016f || s.n.x > -.9f) return 0;
            const float dot = .0011f;
            float ring = new Vector2(p.z - .112f, p.y - .0315f).magnitude;
            if (Mathf.Abs(ring - .0036f) < .0005f || ring < .0009f) return 1;
            // From the left the text runs toward the breech.
            float across = (.098f - p.z) / dot, down = (.0342f - p.y) / dot;
            if (across < 0 || down < 0 || down >= 5) return 0;
            int letter = (int)across / 4, column = (int)across % 4;
            if (letter >= Glyphs.Length || column == 3 || Glyphs[letter] == null) return 0;
            return Glyphs[letter][(int)down * 3 + column] == '1' ? 1 : 0;
        }

        // The matte top of the slide, its wear drawn out along it.
        private static Surface BeadBlasted(in Spot s, Vector3 p, float rim)
        {
            float mottle = Fbm(p, 45, 4), bead = Noise(p, 1900);
            var colour = Shade(new Color(.068f, .072f, .080f), 1 + .2f * mottle + .12f * bead);
            float streak = Step(.3f, .6f, Fbm(Vector3.Scale(p, new Vector3(330, 330, 14)), 1, 3));
            float wear = Mathf.Max(rim * Step(-.3f, .3f, Fbm(p, 170, 3)), streak * .35f);
            colour = Mix(colour, new Color(.42f, .41f, .39f), wear);
            return new Surface
            {
                colour = colour, smooth = Mathf.Lerp(.42f + .08f * mottle, .68f, wear), metal = .92f,
                relief = 0
            };
        }

        // The barrel in the open port, and the pins.
        private static Surface BrightSteel(in Spot s, Vector3 p, float cavity)
        {
            float mottle = Fbm(p, 60, 4), turned = Noise(Vector3.Scale(p, new Vector3(60, 60, 2600)), 1);
            var colour = Shade(new Color(.52f, .50f, .46f), 1 + .18f * mottle + .06f * turned);
            // Heat colours the chamber a pale straw.
            colour = Mix(colour, new Color(.42f, .30f, .17f), Band(p.z, .048f, .03f) * .45f);
            float soot = Step(.15f, .75f, cavity + .35f * mottle);
            colour = Mix(colour, new Color(.07f, .055f, .04f), soot * .6f);
            return new Surface { colour = colour, smooth = .68f - .2f * soot, metal = 1 - .4f * soot, relief = 0 };
        }

        // Brown bakelite cut into diamonds inside a plain border, their tips
        // polished by the palm.
        private static Surface Checkered(in Spot s, Vector3 p, float edge, float rim)
        {
            float mottle = Fbm(p, 55, 4), flow = Fbm(Vector3.Scale(p, new Vector3(60, 20, 90)), 1, 3);
            var colour = Shade(new Color(.036f, .015f, .009f), 1 + .35f * mottle + .25f * flow);
            float a = (p.y + p.z * .62f) * 400, b = (p.y - p.z * .62f) * 400;
            float tip = Mathf.Min(.6f, 1 - 2 * Mathf.Max(Mathf.Abs(a - Mathf.Floor(a) - .5f), Mathf.Abs(b - Mathf.Floor(b) - .5f)));
            float border = s.edged ? edge : 9, panel = Step(.0036f, .0042f, border);
            float line = 1 - Step(.0002f, .0008f, Mathf.Abs(border - .0036f));
            tip = Mathf.Lerp(.45f, tip, panel);
            float worn = Step(.4f, .6f, tip) * Step(-.1f, .4f, Fbm(p, 70, 3)) * panel;
            colour = Shade(colour, (.82f + .32f * tip) * (1 - .35f * line));
            colour = Mix(colour, new Color(.14f, .068f, .033f), Mathf.Max(worn * .55f, rim * .5f));
            return new Surface { colour = colour, smooth = .5f + .2f * worn + .06f * mottle, metal = 0, relief = .0007f * tip - .0003f * line };
        }

        // The leather glove: grain, folds, rubbed patches and stitching. The pads
        // on the palm and fingertips are a darker, duller hide.
        private static Surface Gauntlet(in Spot s, Vector3 p, float edge, float along, float rim)
        {
            bool pad = s.kind == Kind.Pad;
            var colour = pad ? new Color(.030f, .020f, .014f) : new Color(.054f, .035f, .023f);
            float grain = Cells(p, 1050, out float cell), tone = Fbm(p, 34, 4), scuff = Fbm(p + Vector3.one * 5.7f, 75, 4);
            colour = Shade(colour, 1 + .24f * tone + .05f * (cell - .5f));
            float relief = .000025f * Step(0, .6f, grain) + .00018f * tone;
            float smooth = (pad ? .36f : .47f) + .12f * tone;

            float one = 1 - Mathf.Abs(Noise(Vector3.Scale(p, new Vector3(60, 70, 190)), 1));
            float two = 1 - Mathf.Abs(Noise(Vector3.Scale(p, new Vector3(150, 130, 70)) + Vector3.one * 3.7f, 1));
            float crease = Mathf.Max(Mathf.Pow(Mathf.Clamp01(one), 5), Mathf.Pow(Mathf.Clamp01(two), 5) * .7f);
            relief -= .00045f * crease;
            colour = Shade(colour, 1 - .32f * crease);
            smooth -= .1f * crease;

            float worn = Mathf.Max(rim * Step(-.1f, .4f, Noise(p, 230)) * .6f, Step(.28f, .52f, scuff) * .55f);
            colour = Mix(colour, new Color(.115f, .078f, .050f), worn);
            smooth = Mathf.Lerp(smooth, .3f, worn);
            relief -= .0002f * worn;

            if (s.edged && edge < .006f)
            {
                float groove = 1 - Step(.0003f, .0009f, Mathf.Abs(edge - .003f));
                float stitch = groove * Step(-.2f, .4f, Mathf.Sin(along * 2100));
                colour = Mix(Shade(colour, 1 - .35f * groove), new Color(.17f, .128f, .076f), stitch);
                relief += .0003f * stitch - .0005f * groove;
            }
            // Along the finger only, not over its rounded end.
            if (s.seam.axis != Vector3.zero && Vector3.Dot(s.n, s.seam.crown) > .3f
                && Mathf.Abs(Vector3.Dot(s.n, s.seam.axis)) < .55f)
            {
                Vector3 q = p - s.seam.hub;
                float off = Vector3.Dot(q, s.seam.across), run = Vector3.Dot(q, s.seam.axis);
                float row = 1 - Step(.0003f, .0008f, Mathf.Abs(Mathf.Abs(off) - .0017f));
                float stitch = row * Step(-.3f, .3f, Mathf.Sin(run * 2000));
                float welt = 1 - Step(.0002f, .0011f, Mathf.Abs(off));
                colour = Mix(Shade(colour, 1 - .3f * row - .25f * welt), new Color(.125f, .095f, .058f), stitch);
                relief += .00025f * stitch - .0004f * row + .0005f * welt;
            }
            return new Surface { colour = colour, smooth = smooth, metal = 0, relief = relief };
        }

        // What a hand and a holster leave: grime in the corners and a little dust.
        private static void Handled(in Spot s, Vector3 p, ref Surface o)
        {
            bool soft = s.kind is Kind.Wool or Kind.Leather or Kind.Glove or Kind.Pad;
            float cavity = 1 - s.ao;
            float grime = Step(.2f, .85f, cavity + .4f * Fbm(p, 70, 4)) * (soft ? .4f : .16f);
            o.colour = Mix(o.colour, Dirt, grime);
            o.smooth = Mathf.Lerp(o.smooth, soft ? .1f : .28f, grime);
            o.metal *= 1 - .5f * grime;
            if (soft) o.colour = Mix(o.colour, Dirt, Step(.2f, .55f, Fbm(p + Vector3.one * 13, 16, 5)) * .3f);
            o.colour = Mix(o.colour, Dust, Step(.6f, .98f, s.upward) * Step(.1f, .5f, Fbm(p, 110, 3)) * (soft ? .1f : .05f));
        }
    }
}
