using System;
using UnityEngine;

namespace HelloWorldRoom.EditorTools
{
    // The materials themselves. Each is a function of a point on the part:
    // colour (linear), smoothness, metal and a height used for the relief.
    public static partial class BastionGuardBaker
    {
        private static readonly Color Dirt = new(.046f, .034f, .022f), Mud = new(.105f, .070f, .040f),
            Dust = new(.22f, .18f, .13f), Rust = new(.125f, .042f, .012f), Bare = new(.38f, .36f, .33f);

        private static float Step(float from, float to, float x)
        {
            x = Mathf.Clamp01((x - from) / (to - from));
            return x * x * (3 - 2 * x);
        }

        private static Color Mix(Color a, Color b, float t) => Color.Lerp(a, b, t);
        private static Color Shade(Color a, float k) => new(a.r * k, a.g * k, a.b * k, 1);

        private static Surface Finish(in Spot s, Vector3 p)
        {
            float cavity = 1 - s.ao;
            float edge = 9, along = 0;
            if (s.edged) edge = Distance(s.edge, p, out along);
            // The worn band along a sharp edge is far narrower on a pistol.
            float rim = s.edged ? 1 - Step(s.held ? .0001f : .0008f, s.held ? .0011f : .0062f, edge) : 0;
            var o = s.kind switch
            {
                Kind.Wool or Kind.Canvas or Kind.Armband => Cloth(s, p, edge, along, rim),
                Kind.Leather or Kind.Boot => Hide(s, p, edge, along, rim),
                Kind.Brass => Brass(s, p, cavity, rim),
                Kind.Iron or Kind.Steel => Metal(s, p, cavity, rim),
                Kind.Paint => s.part == "Carbine" ? Metal(s, p, cavity, rim) : Painted(s, p, cavity, edge),
                Kind.Black => Lacquer(s, p, cavity, rim),
                Kind.Rubber => Rubberised(s, p, cavity, rim),
                Kind.Lens or Kind.Glint => Glass(s, p),
                Kind.Blued or Kind.Groove => Blued(s, p, cavity, rim),
                Kind.Matte => BeadBlasted(s, p, rim),
                Kind.Bright => BrightSteel(s, p, cavity),
                Kind.Bore => new Surface { colour = new Color(.006f, .006f, .006f), smooth = .18f, metal = .3f, relief = 0 },
                Kind.Grip => Checkered(s, p, edge, rim),
                Kind.Glove or Kind.Pad => Gauntlet(s, p, edge, along, rim),
                Kind.Dot => new Surface { colour = Shade(new Color(.55f, .52f, .42f), 1 + .25f * Fbm(p, 700, 2)), smooth = .3f, metal = 0, relief = .0001f },
                _ => Stitched(s, p, cavity)
            };
            Weather(s, p, ref o);
            return o;
        }

        // Felted wool of the tunic and trousers, canvas of the gaiters and the
        // red cloth of the armband: heathering, fading, folds and seams.
        private static Surface Cloth(in Spot s, Vector3 p, float edge, float along, float rim)
        {
            bool red = s.kind == Kind.Armband, canvas = s.kind == Kind.Canvas, arm = s.held;
            // The player's sleeve lies aslant: folds and the seam are laid out
            // along the arm.
            if (arm) p = Forearm(p);
            Color colour = red ? new Color(.23f, .018f, .013f)
                : canvas ? new Color(.112f, .116f, .082f)
                : s.tile == 1 ? new Color(.118f, .128f, .103f)
                : s.tile == 2 ? new Color(.076f, .090f, .070f)
                : new Color(.152f, .170f, .128f);
            if (arm) colour = s.tile == 2 ? new Color(.050f, .058f, .050f) : new Color(.085f, .096f, .080f);
            float heather = Fbm(p, 170, 3), blotch = Fbm(p, 21, 4), fade = Fbm(p + Vector3.one * 3.1f, 7, 3);
            colour = Shade(colour, 1 + .34f * heather + .26f * blotch);
            colour = Mix(colour, Shade(new Color(colour.g, colour.g, colour.g * .9f), 1.35f), Step(.05f, .45f, fade) * (red ? .12f : .35f));
            // Stray light and dark fibres in the mix.
            float fibre = Noise(p, 280);
            colour = Shade(colour, 1 + .5f * Step(.42f, .62f, fibre) - .35f * Step(.42f, .62f, -fibre));
            float relief = .00035f * heather;

            // Folds gather where the cloth bends and where a belt holds it.
            float y = p.y, fold = 0;
            switch (s.part)
            {
                case "Sidearm": fold = Band(y, .04f, .045f) + .8f * Band(y, .13f, .05f) + .25f; break;
                case "Jacket": fold = Band(y, .075f, .07f) + .8f * Band(y, .36f, .08f) * Step(.1f, .18f, Mathf.Abs(p.x)) + .22f; break;
                case "LeftSleeve" or "RightSleeve": fold = Band(y, -.27f, .09f) + .6f * Band(y, -.04f, .06f) + .2f; break;
                case "Cuff": fold = .9f * Band(y, -.03f, .07f) + .5f * Band(y, -.24f, .05f) + .15f; break;
                case "Thigh": fold = .9f * Band(y, -.04f, .08f) + Band(y, -.40f, .08f) + .2f; break;
                case "Gaiter": fold = .7f * Band(y, -.03f, .07f) + .9f * Band(y, -.37f, .06f) + .15f; break;
            }
            var warp = new Vector3(.018f * Noise(p, 31), .040f * Noise(p, 17) + .014f * Noise(p, 49), .018f * Noise(p + Vector3.one, 31));
            float crease = 1 - Mathf.Abs(Noise(Vector3.Scale(p + warp, new Vector3(13, 40, 13)), 1));
            float broad = Noise(Vector3.Scale(p + warp, new Vector3(9, 22, 9)) + Vector3.one * 7, 1);
            crease = crease * crease * crease * Step(-.35f, .25f, Noise(p, 27));
            relief += fold * (canvas ? .3f : 1) * (.0036f * crease + .0030f * broad);
            colour = Shade(colour, 1 - .22f * fold * Step(.15f, .75f, -broad));

            // Where it stands proud the nap is worn pale.
            colour = Mix(colour, Shade(colour, 1.75f), rim * Step(-.25f, .35f, Noise(p, 110)));

            // Seams: a welt and two rows of thread.
            float seam = 9, run = p.y;
            if (s.part == "Jacket")
            {
                if (p.z > .07f && p.y > .0f && p.y < .5f) seam = Mathf.Abs(Mathf.Abs(p.x) - .019f);
                if (Mathf.Abs(p.x) > .09f) seam = Mathf.Min(seam, Mathf.Abs(p.z + .004f));
                if (p.z < -.07f) seam = Mathf.Min(seam, Mathf.Abs(p.x));
            }
            else if (s.part is "Thigh" or "LeftSleeve" or "RightSleeve" or "Cuff") { if (p.z < 0) seam = Mathf.Abs(p.x - .012f); }
            else if (arm && p.z > 0) seam = Mathf.Abs(p.x - .012f);
            if (!red && seam < .012f)
            {
                relief += .0012f * (1 - Step(.0015f, .004f, seam)) - .0008f * (1 - Step(.0003f, .0012f, Mathf.Abs(seam - .0048f)));
                float thread = (1 - Step(.0005f, .0014f, Mathf.Abs(seam - .0048f))) * Step(-.1f, .45f, Mathf.Sin(run * 1150));
                colour = Mix(colour, Shade(colour, 2.1f), thread * .75f);
                colour = Shade(colour, 1 - .25f * (1 - Step(.0006f, .002f, seam)));
            }
            if (s.edged && edge < .01f)
            {
                float stitch = (1 - Step(.0005f, .0013f, Mathf.Abs(edge - .0056f))) * Step(-.1f, .45f, Mathf.Sin(along * 1150));
                colour = Mix(colour, red ? new Color(.12f, .01f, .008f) : Shade(colour, 2.1f), stitch * .65f);
                relief -= .0006f * stitch;
            }
            return new Surface { colour = colour, smooth = .11f + .05f * blotch, metal = 0, relief = relief };
        }

        private static float Band(float y, float middle, float half) => 1 - Step(0, half, Mathf.Abs(y - middle));

        // Grained leather of the belt and straps, and the greased boots.
        private static Surface Hide(in Spot s, Vector3 p, float edge, float along, float rim)
        {
            bool boot = s.kind == Kind.Boot;
            Color colour = boot ? new Color(.030f, .021f, .015f)
                : s.tile == 10 ? new Color(.118f, .074f, .043f)
                : s.tile == 9 ? new Color(.044f, .031f, .022f)
                : new Color(.072f, .042f, .027f);
            float grain = Cells(p, boot ? 420 : 360, out float cell);
            float tone = Fbm(p, 31, 4), scuff = Fbm(p + Vector3.one * 5.7f, 58, 4);
            colour = Shade(colour, 1 + .42f * tone + .16f * (cell - .5f));
            float relief = .00022f * Step(0, .5f, grain) + .0004f * tone;
            float smooth = (boot ? .50f : .40f) + .14f * tone;

            // Creases across where it flexes.
            float flex = boot ? Band(p.z, .075f, .05f) * Step(-.02f, .03f, p.y) + .2f : .25f;
            float crease = 1 - Mathf.Abs(Noise(Vector3.Scale(p, boot ? new Vector3(20, 35, 120) : new Vector3(34, 110, 34)), 1));
            crease *= crease * crease * crease;
            relief -= .0011f * flex * crease;
            colour = Shade(colour, 1 - .3f * flex * crease);

            float worn = Mathf.Max(rim * Step(-.05f, .45f, Noise(p, 150)) * .6f, Step(.28f, .48f, scuff) * .6f);
            if (boot) worn = Mathf.Max(worn, Step(.13f, .19f, p.z) * Step(-.05f, .2f, Fbm(p, 120, 3)) * .8f);
            colour = Mix(colour, boot ? new Color(.095f, .066f, .045f) : new Color(.165f, .110f, .068f), worn);
            smooth = Mathf.Lerp(smooth, .24f, worn);
            relief -= .00025f * worn;

            if (s.edged && edge < .01f)
            {
                float groove = 1 - Step(.0004f, .0012f, Mathf.Abs(edge - .0048f));
                float stitch = groove * Step(-.2f, .4f, Mathf.Sin(along * 1250));
                colour = Mix(Shade(colour, 1 - .35f * groove), new Color(.20f, .155f, .095f), stitch);
                relief += .0004f * stitch - .0007f * groove;
            }
            return new Surface { colour = colour, smooth = smooth, metal = 0, relief = relief };
        }

        private static Surface Brass(in Spot s, Vector3 p, float cavity, float rim)
        {
            float noise = Fbm(p, 120, 4), tarnish = Step(-.1f, .45f, noise + cavity * .9f);
            var colour = Mix(new Color(.66f, .46f, .19f), new Color(.115f, .078f, .034f), tarnish * .85f);
            colour = Mix(colour, new Color(.80f, .60f, .28f), rim);
            return new Surface
            {
                colour = colour, metal = 1, smooth = Mathf.Lerp(.66f, .34f, tarnish) + .1f * rim,
                relief = .00018f * Fbm(p, 300, 2)
            };
        }

        // Blued and parkerised steel of the carbine: handled bright at the
        // corners, dull with oil and grit in the recesses.
        private static Surface Metal(in Spot s, Vector3 p, float cavity, float rim)
        {
            bool bare = s.kind == Kind.Steel;
            var colour = bare ? new Color(.36f, .365f, .35f) : s.kind == Kind.Paint ? new Color(.060f, .066f, .072f)
                : new Color(.088f, .092f, .096f);
            float mottle = Fbm(p, 55, 4);
            colour = Shade(colour, 1 + .45f * mottle);
            float smooth = (bare ? .63f : .50f) + .16f * mottle;
            // Fine scratches run along the piece.
            float scratch = Step(.46f, .66f, Noise(Vector3.Scale(p, new Vector3(900, 900, 38)), 1))
                * Step(0, .3f, Fbm(p, 24, 2));
            colour = Mix(colour, Bare, scratch * .65f);
            float wear = Mathf.Max(rim * Step(-.22f, .3f, Fbm(p, 90, 3)), Step(.27f, .47f, Fbm(p + Vector3.one * 2.3f, 34, 4)) * .55f);
            colour = Mix(colour, Bare, wear);
            smooth = Mathf.Lerp(smooth, .70f, Mathf.Max(wear, scratch));
            float rust = Step(.32f, .52f, Fbm(p + Vector3.one * 9, 95, 4) + cavity * .3f - .1f) * (1 - wear);
            colour = Mix(colour, Rust, rust * .6f);
            return new Surface
            {
                colour = colour, metal = Mathf.Lerp(.86f, .15f, rust), smooth = Mathf.Lerp(smooth, .2f, rust),
                relief = .00022f * Fbm(p, 420, 2) - .00025f * scratch + .0003f * rust * Noise(p, 500)
            };
        }

        // Field paint on the helmet: chipped to the steel at the rim, scratched,
        // streaked by rain and dulled by dust on top.
        private static Surface Painted(in Spot s, Vector3 p, float cavity, float edge)
        {
            var colour = new Color(.052f, .068f, .047f);
            float mottle = Fbm(p, 26, 4), speck = Fbm(p, 330, 3);
            colour = Shade(colour, 1 + .5f * mottle + .22f * speck);
            float streak = Step(.08f, .42f, Fbm(Vector3.Scale(p, new Vector3(95, 7, 95)), 1, 3));
            colour = Mix(colour, Dirt, streak * .42f);
            float smooth = .40f + .16f * mottle - .12f * streak;
            float relief = .00018f * speck + .0001f * Noise(p, 900);

            float nick = Fbm(p + Vector3.one * 4.4f, 82, 4) + .55f * (s.edged ? 1 - Step(.001f, .011f, edge) : 0);
            float scratch = Step(.5f, .68f, Noise(Vector3.Scale(p, new Vector3(620, 620, 46)) + Vector3.one * 11, 1))
                * Step(.02f, .3f, Fbm(p, 19, 2));
            float chip = Step(.43f, .50f, nick), halo = Step(.35f, .43f, nick) * (1 - chip);
            colour = Mix(colour, Rust, halo * .7f);
            colour = Mix(colour, Shade(Bare, .62f + .6f * speck), Mathf.Max(chip, scratch * .7f));
            relief -= .0005f * chip + .0002f * scratch;
            smooth = Mathf.Lerp(smooth, .52f, Mathf.Max(chip, scratch));
            float metal = Mathf.Max(chip * .88f, scratch * .6f);
            return new Surface { colour = colour, smooth = smooth, metal = metal, relief = relief };
        }

        private static Surface Lacquer(in Spot s, Vector3 p, float cavity, float rim)
        {
            float mottle = Fbm(p, 60, 4);
            var colour = Shade(new Color(.020f, .020f, .018f), 1 + .5f * mottle);
            float worn = Mathf.Max(rim * Step(-.15f, .35f, Fbm(p, 110, 3)), Step(.3f, .48f, Fbm(p + Vector3.one * 8, 47, 4)) * .6f);
            colour = Mix(colour, new Color(.15f, .14f, .125f), worn);
            return new Surface
            {
                colour = colour, smooth = .46f + .18f * mottle - .16f * worn, metal = .25f * worn,
                relief = .00014f * Fbm(p, 380, 2)
            };
        }

        private static Surface Rubberised(in Spot s, Vector3 p, float cavity, float rim)
        {
            float mottle = Fbm(p, 48, 4), pit = Cells(p, 520, out _);
            var colour = Shade(new Color(.036f, .040f, .033f), 1 + .55f * mottle);
            // Perished rubber blooms pale and cracks at the folds.
            float bloom = Step(.1f, .46f, Fbm(p + Vector3.one * 6, 29, 4));
            colour = Mix(colour, new Color(.105f, .105f, .090f), bloom * .5f + rim * .35f);
            float crack = 1 - Mathf.Abs(Noise(Vector3.Scale(p, new Vector3(95, 120, 95)), 1));
            crack = Step(.9f, .99f, crack) * Step(.05f, .3f, Fbm(p, 33, 2));
            colour = Shade(colour, 1 - .45f * crack);
            return new Surface
            {
                colour = colour, smooth = .40f + .16f * mottle - .18f * bloom, metal = 0,
                relief = .00022f * Step(0, .45f, pit) - .0006f * crack + .0004f * mottle
            };
        }

        // Dark glass. The highlights are left to the real lamps.
        private static Surface Glass(in Spot s, Vector3 p)
        {
            float smear = Fbm(p, 70, 4), dust = Step(.52f, .7f, Noise(p, 450)) * Step(0, .4f, Fbm(p, 40, 2));
            // A coated lens mirrors more than plain glass and has no colour of
            // its own, so the colour here is what it reflects.
            var colour = Mix(new Color(.085f, .125f, .14f), Dust, dust * .3f + .06f * Step(0, .5f, smear));
            return new Surface { colour = colour, smooth = .95f - .12f * Step(0, .45f, smear) - .25f * dust, metal = 1 - .6f * dust, relief = 0 };
        }

        private static Surface Stitched(in Spot s, Vector3 p, float cavity)
        {
            float ridge = Mathf.Sin((p.y + p.z * .6f) * 2600), fade = Fbm(p, 90, 3);
            var colour = Shade(new Color(.46f, .37f, .21f), 1 + .22f * ridge * .5f + .35f * fade);
            return new Surface { colour = colour, smooth = .22f, metal = 0, relief = .0003f * ridge + .0006f };
        }

        // What the war leaves on all of it.
        private static void Weather(in Spot s, Vector3 p, ref Surface o)
        {
            if (s.kind is Kind.Lens or Kind.Glint or Kind.Bore) return;
            if (s.held)
            {
                Handled(s, p, ref o);
                return;
            }
            bool soft = s.kind is Kind.Wool or Kind.Canvas or Kind.Armband or Kind.Leather or Kind.Boot or Kind.Thread;
            float cavity = 1 - s.ao;

            // Grime settles where nothing rubs it off.
            float grime = Step(.18f, .85f, cavity + .45f * Fbm(p, 45, 4)) * (soft ? .45f : .32f);
            o.colour = Mix(o.colour, Dirt, grime);
            o.smooth = Mathf.Lerp(o.smooth, soft ? .08f : .22f, grime);
            float soil = Step(.2f, .55f, Fbm(p + Vector3.one * 13, 12, 5));
            if (soft) o.colour = Mix(o.colour, Dirt, soil * .28f);

            // Dust on what faces up.
            float up = s.upward;
            o.colour = Mix(o.colour, Dust, Step(.45f, .95f, up) * Step(-.2f, .4f, Fbm(p, 70, 3)) * (soft ? .16f : .22f));

            // Floor mud: caked on the boots, splashed up the shins, and the
            // knees he kneels on.
            float low = 1 - Step(.06f, .62f, s.height);
            float knee = s.part == "Thigh" ? Band(p.y, -.44f, .12f) * Step(-.02f, .08f, p.z)
                : s.part == "Gaiter" ? Band(p.y, -.02f, .11f) * Step(-.02f, .08f, p.z) : 0;
            float splash = Fbm(p, 38, 5) + .35f * Noise(p, 190);
            float mud = Step(.62f - .48f * low - .2f * knee, .78f - .46f * low - .2f * knee, splash) * Mathf.Max(low, knee * .5f);
            float caked = s.part == "Boot" ? 1 - Step(-.085f, -.058f, p.y + .02f * Fbm(p, 55, 3)) : 0;
            mud = Mathf.Max(mud, caked);
            if (mud <= 0) return;
            var tone = Shade(Mix(Mud, Dust, Step(-.1f, .35f, Fbm(p, 95, 3))), 1 + .4f * Noise(p, 420));
            o.colour = Mix(o.colour, tone, mud * .68f);
            o.smooth = Mathf.Lerp(o.smooth, .14f, mud);
            o.metal *= 1 - mud;
            o.relief += .0011f * mud * (.6f + Fbm(p, 240, 3));
        }

        // ------------------------------------------------------------ noise

        private static int Lattice(int x, int y, int z)
        {
            unchecked
            {
                int h = x * 73856093 ^ y * 19349663 ^ z * 83492791;
                h = (h ^ (h >> 13)) * 1274126177;
                return h ^ (h >> 16);
            }
        }

        private static float Slope(int h, float x, float y, float z)
        {
            h &= 15;
            float u = h < 8 ? x : y, v = h < 4 ? y : h == 12 || h == 14 ? x : z;
            return ((h & 1) == 0 ? u : -u) + ((h & 2) == 0 ? v : -v);
        }

        // Gradient noise, about -0.9 to 0.9.
        private static float Noise(Vector3 p, float f)
        {
            float x = p.x * f, y = p.y * f, z = p.z * f;
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y), iz = Mathf.FloorToInt(z);
            x -= ix; y -= iy; z -= iz;
            float u = x * x * x * (x * (x * 6 - 15) + 10), v = y * y * y * (y * (y * 6 - 15) + 10),
                w = z * z * z * (z * (z * 6 - 15) + 10);
            float Corner(int dx, int dy, int dz, float px, float py, float pz) =>
                Slope(Lattice(ix + dx, iy + dy, iz + dz), px - dx, py - dy, pz - dz);
            float a = Mathf.Lerp(Corner(0, 0, 0, x, y, z), Corner(1, 0, 0, x, y, z), u);
            float b = Mathf.Lerp(Corner(0, 1, 0, x, y, z), Corner(1, 1, 0, x, y, z), u);
            float c = Mathf.Lerp(Corner(0, 0, 1, x, y, z), Corner(1, 0, 1, x, y, z), u);
            float d = Mathf.Lerp(Corner(0, 1, 1, x, y, z), Corner(1, 1, 1, x, y, z), u);
            return Mathf.Lerp(Mathf.Lerp(a, b, v), Mathf.Lerp(c, d, v), w);
        }

        private static float Fbm(Vector3 p, float f, int octaves)
        {
            float sum = 0, amplitude = 1, total = 0;
            for (int i = 0; i < octaves; ++i)
            {
                sum += amplitude * Noise(p + new Vector3(i * .731f, i * .317f, i * .577f), f);
                total += amplitude;
                amplitude *= .55f;
                f *= 2.03f;
            }
            return sum / total * 1.35f;
        }

        // Distance between the two nearest seeds: zero on the borders of the
        // grains. `id` is a random value of the grain.
        private static float Cells(Vector3 p, float f, out float id)
        {
            Vector3 q = p * f;
            var at = Vector3Int.FloorToInt(q);
            float first = 9, second = 9;
            id = 0;
            for (int x = -1; x <= 1; ++x)
            for (int y = -1; y <= 1; ++y)
            for (int z = -1; z <= 1; ++z)
            {
                int cx = at.x + x, cy = at.y + y, cz = at.z + z;
                int h = Lattice(cx, cy, cz);
                var seed = new Vector3(cx + (h & 1023) / 1024f, cy + (h >> 10 & 1023) / 1024f, cz + (h >> 20 & 1023) / 1024f);
                float d = (seed - q).sqrMagnitude;
                if (d < first) { second = first; first = d; id = (h >> 5 & 255) / 255f; }
                else if (d < second) second = d;
            }
            return Mathf.Sqrt(second) - Mathf.Sqrt(first);
        }
    }
}
