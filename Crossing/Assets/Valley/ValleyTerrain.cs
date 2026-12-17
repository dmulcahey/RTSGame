#nullable enable
using System.Collections.Generic;
using UnityEngine;
using Random = System.Random;

namespace Crossing
{
    // The channel lip stays inside |x|=10. Only the stone mesh supports
    // walkers on the outcrops. Tree crowns do not affect elevation.
    internal static class ValleyTerrain
    {
        private const float Extent = 6200;
        private const float Bank = 10;
        private const int WestEdge = 88, SouthEdge = -48, NorthEdge = 68;

        public readonly struct Outcrop
        {
            public readonly string Name;
            public readonly ValleyMesh Stone;
            public readonly ValleyMesh Canopy;

            public Outcrop(string name, ValleyMesh stone, ValleyMesh canopy)
            {
                Name = name;
                Stone = stone;
                Canopy = canopy;
            }
        }

        private readonly struct Site
        {
            public readonly string Name;
            public readonly float X, Z, Width, Depth, Height;
            public readonly int Trees;
            public Site(string name, float x, float z, float width, float depth, float height, int trees)
            {
                Name = name;
                X = x;
                Z = z;
                Width = width;
                Depth = depth;
                Height = height;
                Trees = trees;
            }
        }

        // Leave the east exit, reserve lanes and both approaches clear.
        // Layer the two flanks at different depths beyond the relay.
        private static readonly Site[] Sites =
        {
            new Site("West spur", -50, -19.6f, 6.1f, 4.5f, 3.1f, 5),
            new Site("Broken shelf", -25, -20.2f, 8.1f, 3.8f, 2.2f, 4),
            new Site("East cut", 18, -18.1f, 5.6f, 4.2f, 2.5f, 3),
            new Site("Fir stand", 46, -20.5f, 10, 5.5f, 3.5f, 7),
            new Site("Drift", -54, 12.3f, 6.5f, 4.4f, 2.6f, 5),
            new Site("Old scar", 56, 11, 5.6f, 5.5f, 2, 4),
            new Site("Northwest bluff", -36, 42, 18.2f, 8.4f, 6.3f, 14),
            new Site("Switchback", 24.5f, 42, 10.5f, 7.7f, 4.2f, 9),
            new Site("West moraine", -105, 44, 25, 34, 14, 17),
            new Site("East moraine", 97, -32, 19, 31, 10, 15),
            new Site("Cutting", 76, 14, 11, 6, 4.3f, 8),
            new Site("Fir hollow", 57, 51, 21, 13, 12, 24),
            new Site("Relay shoulder", 97, 63, 24, 25, 17, 35),
            new Site("Upper valley", 60, 107, 43, 42, 31, 24),
            new Site("Talus", 118, 2, 15, 19, 14, 21),
            new Site("East divide", 164, 49, 39, 85, 37, 29),
            new Site("North saddle", 135, 119, 56, 43, 42, 14)
        };

        public static IEnumerable<Outcrop> Outcrops()
        {
            for (int i = 0; i < Sites.Length; i++)
            {
                var grove = new Landscape(new ValleyMesh(), 7237 + i * 911);
                yield return grove.Ridge(Sites[i]);
            }
        }

        private static float Smooth(float lo, float hi, float value)
        {
            float t = Mathf.Clamp01((value - lo) / (hi - lo));
            return t * t * (3 - 2 * t);
        }

        private static float DistanceToSpan(float z) => Mathf.Min(Mathf.Abs(z), Mathf.Abs(z - 26));

        // Match the inset strips of paving in the material. The verge follows
        // the actual alignments, including the off-center staging and relay pads.
        private static float Verge(float x, float z)
        {
            float east = Mathf.Abs(x);
            float bend = Mathf.Max(0, east - 51);
            float road = DistanceToSpan(z - bend * bend * .0038f) - 4.85f;
            float bypass = Mathf.Max(Mathf.Abs(east - 18.5f) - 3.35f, Mathf.Abs(z - 13) - 13);
            float k = Mathf.Clamp01(.5f + (road - bypass) / 6);
            float merge = Mathf.Lerp(road, bypass, k) - 3 * k * (1 - k);
            float apron = new Vector2(.83f * (x + 25), z + 4).magnitude - 6.4f;
            float depot = new Vector2(x - 32, z + 7).magnitude - 6.5f;
            return Mathf.Min(merge, Mathf.Min(apron, depot));
        }

        private static float Meadow(float x, float z)
        {
            float sweep = Mathf.PerlinNoise(37 + .071f * x, 41 + .069f * z);
            float broad = Mathf.PerlinNoise(54 + .052f * x + sweep * .28f, 18 + .13f * z + sweep);
            float fine = Mathf.PerlinNoise(127 + .35f * x, 83 + .43f * z);
            return Smooth(.28f, .677f, broad * .86f + fine * .14f);
        }

        private static Color32 ApronTint(float x, float z)
        {
            float edge = Verge(x, z);
            float moisture = Meadow(x, z);
            // Lichen and fines collect in slivers between the pavement and
            // exposed granite. This mask modulates the scan in linear space.
            var dry = new Color(.97f, .858f, .77f, 0);
            var moss = new Color(.35f, .673f, .562f, 0);
            var wet = new Color(.47f, .555f, .592f, 0);
            Color soil = Color.Lerp(dry, moss, moisture);
            soil = Color.Lerp(soil, wet, 1 - Smooth(.3f, 4.1f, Mathf.Abs(x) - Bank));
            float occlusion = .71f + .29f * Smooth(-.18f, 1.52f, Mathf.Abs(edge));
            occlusion *= 1 - .21f * moisture * Smooth(.11f, .93f, edge);
            for (int i = 0; i < Sites.Length; i++)
            {
                Site s = Sites[i];
                if (s.Height > 9) continue;
                float dx = (x - s.X) / s.Width, dz = (z - s.Z) / s.Depth;
                occlusion *= .63f + .37f * Smooth(.28f, 1.58f, dx * dx + dz * dz);
            }
            Color tint = Color.Lerp(new Color(1, 1, 1, 0), soil, Smooth(-.41f, .57f, edge)) * occlusion;
            float fade = Mathf.Min(WestEdge - Mathf.Abs(x), Mathf.Min(z - SouthEdge, NorthEdge - z));
            return Color.Lerp(new Color(1, 1, 1, 0), tint, Smooth(0, 9, fade));
        }

        public static ValleyMesh Aprons()
        {
            var ground = new ValleyMesh();
            foreach (int side in new[] { -1, 1 })
            {
                int stride = NorthEdge - SouthEdge + 1;
                for (int x = (int)Bank; x <= WestEdge; x++)
                {
                    for (int z = SouthEdge; z <= NorthEdge; z++)
                    {
                        int p = ground.Add(new Vector3(side * x, 0, z), Vector3.up, ApronTint(side * x, z));
                        if (x == (int)Bank || z == SouthEdge) continue;
                        int a = p - stride - 1;
                        if (side > 0) ground.Face(a, a + 1, p, p - 1);
                        else ground.Face(a, p - 1, p, a + 1);
                    }
                }
                Plane(ground, side * WestEdge, side * Extent, -Extent, Extent, 0);
                Plane(ground, side * Bank, side * WestEdge, -Extent, SouthEdge, 0);
                Plane(ground, side * Bank, side * WestEdge, NorthEdge, Extent, 0);
            }
            return ground;
        }

        private static void Plane(ValleyMesh mesh, float a, float b, float z0, float z1, float y)
        {
            float left = Mathf.Min(a, b), right = Mathf.Max(a, b);
            mesh.Quad(new Vector3(left, y, z0), new Vector3(left, y, z1),
                      new Vector3(right, y, z1), new Vector3(right, y, z0), 0xffffff);
        }

        public static ValleyMesh Cliffs(ValleyMesh foliage)
        {
            var land = new Landscape(foliage, 731);
            land.Channel(-1);
            land.Channel(1);
            land.Scree();
            return land.Rock;
        }

        private sealed class Landscape
        {
            public readonly ValleyMesh Rock = new ValleyMesh();
            private readonly ValleyMesh leaves;
            private readonly Random random;
            private readonly Vector3[] baseRing = new Vector3[9];
            private readonly Vector3[] fractured = new Vector3[9];
            private readonly Vector3[] shoulder = new Vector3[9];
            private readonly Vector3[] crown = new Vector3[9];
            private readonly Vector3[] ledge = new Vector3[9];
            private readonly Vector3[] joint = new Vector3[9];
            private readonly Vector3[] overhang = new Vector3[9];
            private readonly float[] opening = new float[9];
            private readonly int[] rimA = new int[9], rimB = new int[9];

            public Landscape(ValleyMesh foliage, int seed)
            {
                leaves = foliage;
                random = new Random(seed);
            }

            private float Unit() => (float)random.NextDouble();
            private float Range(float a, float b) => a + Unit() * (b - a);
            private static Vector3 Up(float y) => new Vector3(0, y, 0);
            private static Vector3 Radial(float angle) => ValleyMesh.Radial(angle);
            private static uint Granite(int key) => (key % 6) switch
            {
                0 => 0xc3bbaaU, 1 => 0xaea99dU, 2 => 0x998e80U, 3 => 0x89939aU,
                4 => 0xbcb3a6U, _ => 0xabb0b1U
            };

            private static float Spur(float z, int side)
            {
                float crest = side < 0 ? 15.2f : 10.4f;
                float knuckle = 1 - Smooth(.3f, 6.7f, Mathf.Abs(z - crest));
                float south = 1 - Smooth(1, 8.6f, Mathf.Abs(z + (side < 0 ? 16.4f : 11.7f)));
                float north = 1 - Smooth(1, 10, Mathf.Abs(z - (side < 0 ? 36.3f : 42.1f)));
                return Mathf.Max(knuckle, Mathf.Max(south, north));
            }

            private static float Reach(float z, int side)
            {
                float bend = Mathf.PerlinNoise(28 + side * 7.4f, 24 + z * .118f);
                float tooth = Mathf.PerlinNoise(16 + side * 2.36f, 38 + z * .516f);
                float open = Smooth(5.42f, 8.22f, DistanceToSpan(z));
                return open * (1.13f + 1.65f * bend + tooth + 1.52f * Spur(z, side));
            }

            private static float Lip(float z, int side) =>
                .07f + .47f * Spur(z, side) + .26f * Mathf.PerlinNoise(76 + z * .29f, side + 13.7f);

            private static Color LinearTint(uint paint)
            {
                Color rgb = new Color32((byte)(paint >> 16), (byte)(paint >> 8), (byte)paint, 0);
                return rgb.linear;
            }

            // The material supplies the actual wet response. Iron and algae
            // stain the splash zone. Moss takes hold on sheltered shelves.
            // Use world coordinates so adjacent fragments share the pattern.
            private static Color Weather(Vector3 p, Vector3 normal, Color stone, float light)
            {
                float seep = Mathf.PerlinNoise(37 + .61f * p.x + .26f * p.y, 55 + .72f * p.z - .27f * p.y);
                float above = p.y - ValleyFall.Water;
                if (above < 1.72f)
                {
                    float line = .29f + .96f * seep;
                    float iron = 1 - Smooth(line - .32f, line + .44f, above);
                    stone = Color.Lerp(stone, new Color(.258f, .194f, .118f, 0), iron * .56f);
                }
                float moss = Smooth(.37f, .75f, seep + .16f * normal.y) * Smooth(.48f, 1.52f, above);
                Color lichen = new Color(.26f, .316f, .109f, 0);
                return Color.Lerp(stone, lichen, moss * (.34f + .57f * Mathf.Max(0, normal.y)))
                       * (light * (.78f + .39f * seep));
            }

            public void Channel(int side)
            {
                // A stitched bank descends in steps to the waterline. The wave
                // cut, split along the bedding plane and dry cap meander at
                // different wavelengths, leaving pockets of deep blue water.
                Rock.Box(side * 10.39f, -3.012f, 0, .78f, 6, Extent * 2, 0x847c74);
                var row = new Vector3[6];
                var last = new Vector3[6];
                int[] lower = rimA, upper = rimB;
                Color bedrock = LinearTint(0xaaa59b);
                bool first = true;
                for (float z = -210; z < 210; z += Mathf.Abs(z) < 66 ? Range(.36f, .87f) : Range(1.2f, 3.2f))
                {
                    float reach = Reach(z, side);
                    float top = Lip(z, side) * Smooth(0, 1.5f, reach);
                    row[0] = new Vector3(side * Bank, 0, z);
                    row[1] = new Vector3(side * (Bank - .31f * reach), top, z);
                    row[2] = new Vector3(side * (Bank - .72f * reach), top - Range(.17f, .57f), z);
                    row[3] = new Vector3(side * (Bank - .95f * reach), Range(-1.83f, -.6f), z);
                    row[4] = new Vector3(side * (Bank - reach * Range(.83f, 1.12f)), Range(-3.2f, -2.3f), z);
                    row[5] = new Vector3(side * (Bank - reach * 1.31f), -4.47f, z);
                    // Share the cross-section between adjacent strips. Keep the
                    // original diagonals used to intersect the water plane.
                    for (int j = 0; j < row.Length; j++)
                    {
                        Vector3 down = row[Mathf.Min(j + 1, 5)] - row[Mathf.Max(j - 1, 0)];
                        Vector3 along = first ? Vector3.forward : row[j] - last[j];
                        Vector3 n = Vector3.Cross(down, along).normalized * side;
                        if (n.sqrMagnitude < .1f) n = Vector3.up;
                        float light = j == 0 || j == 3 ? .67f : .87f;
                        upper[j] = Rock.Add(row[j], n, Weather(row[j], n, bedrock, light));
                    }
                    if (!first && reach + Mathf.Abs(last[1].x - side * Bank) > .001f)
                    {
                        for (int j = 0; j < 5; j++)
                        {
                            int a = lower[j], b = lower[j + 1], c = upper[j + 1], d = upper[j];
                            if (side > 0) Rock.Face(a, b, c, d);
                            else Rock.Face(d, c, b, a);
                        }
                    }
                    first = false;
                    (last, row) = (row, last);
                    (lower, upper) = (upper, lower);
                }

                for (float z = -121; z < 130; z += Range(.56f, 1.39f))
                {
                    float reach = Reach(z, side);
                    if (DistanceToSpan(z) < 6.1f || reach < .53f) continue;
                    float radius = Range(.58f, 1.48f);
                    float high = Lip(z, side);
                    Vector3 Origin(float depth, float y, float offset = 0) =>
                        new Vector3(side * (Bank - reach * depth), y, z + offset);
                    Slab(Origin(.71f, -3.9f), Mathf.Min(reach * .45f, radius),
                         3.79f + high * Range(.8f, 2.35f), radius * 1.26f, Range(-.26f, .29f), Granite(random.Next(6)));
                    Slab(Origin(1.06f, -4.48f), radius * .86f, Range(.81f, 2.16f), radius,
                         Range(-.64f, .43f), Granite(random.Next(6)));
                    if (Mathf.Abs(z) > 72) continue;
                    for (int j = 0; j < 4; j++)
                    {
                        float size = Range(.25f, 1);
                        Vector3 foot = Origin(Range(1, 1.46f), -4.19f, Range(-.69f, .87f));
                        Slab(foot, size, Range(.46f, 1.21f), size * Range(.65f, 1.19f), Range(-.6f, .76f),
                             Granite(j), 5);
                    }
                    for (int j = 0; j < 6; j++)
                    {
                        Vector3 tuft = Origin(Range(.09f, .43f), high * .56f - .08f, Range(-.49f, .49f));
                        Sedge(tuft, Range(.33f, .78f), j % 2 == 0, 7);
                    }
                    if (Unit() < .44f)
                        Bush(Origin(.29f, high * .51f), Range(.35f, 1.15f), Unit() < .28f);
                }

                // Offset the twin headlands instead of mirroring their foliage.
                // The southern trees are deliberately lower than the north.
                float[] roots = side < 0
                    ? new[] { -37.2f, -25.9f, -20.8f, -15.7f, -12.1f, 14.9f, 17.4f, 34.4f, 36.2f, 39.6f }
                    : new[] { -31.1f, -19.8f, -11.3f, -9.6f, 9.8f, 12.8f, 15.3f, 35.8f, 41.3f, 42.9f };
                foreach (float z in roots)
                {
                    float reach = Reach(z, side);
                    float high = Lip(z, side);
                    float h = z > 32 ? Range(4.9f, 9.4f) : z < -13 ? Range(3.1f, 5.8f) : Range(1.88f, 3.55f);
                    var p = new Vector3(side * (Bank - reach * .28f), high - .14f, z);
                    Pine(p, h, h > 6 ? 40 : 29, Unit() < .16f);
                    if (h > 4) Pine(p + new Vector3(-side * .51f, -.11f, 1.26f), h * .61f, 17, false);
                }
                for (float z = 46; z < 160; z += Range(3, 10))
                {
                    foreach (int sign in new[] { -1, 1 })
                    {
                        float root = sign * z;
                        Pine(new Vector3(side * (Bank - Reach(root, side) * .31f), -.07f, root),
                             Range(3.1f, 7.6f), 13, false);
                    }
                }
                Fallen(new Vector3(side * 8.91f, .4f, side < 0 ? -13 : 14), side);
            }

            // Form the original contact rings first. A ring may be reshaped
            // only where every face touching it clears the water plane.
            private void Slab(Vector3 foot, float width, float height, float depth, float yaw,
                              uint paint, int sides = 8)
            {
                Vector3 along = Radial(yaw);
                Vector3 across = new Vector3(-along.z, 0, along.x);
                Vector3 shift = along * (width * Range(-.18f, .14f)) + across * (depth * Range(-.09f, .13f));
                float phase = Range(0, .7f);
                float tilt = Range(-.17f, .22f);
                float crossTilt = Range(-.12f, .12f);
                float rim = Range(.54f, .83f);
                float split = Range(.23f, .51f);
                Vector3 apex = foot + Up(height) + shift;
                bool tall = height >= .52f;
                bool dryBase = true, drySplit = true, dryShoulder = true, dryTop = apex.y > ValleyFall.Water;
                float narrowest = height;
                for (int i = 0; i < sides; i++)
                {
                    float angle = phase + (i + Range(-.16f, .16f)) * 2 * Mathf.PI / sides;
                    float x = Mathf.Cos(angle), z = Mathf.Sin(angle);
                    float reach = Range(.83f, 1.03f) / Mathf.Lerp(1, Mathf.Max(Mathf.Abs(x), Mathf.Abs(z)), .63f);
                    Vector3 delta = (along * (x * width) + across * (z * depth)) * reach;
                    float y = height * (x * tilt + z * crossTilt);
                    baseRing[i] = foot + delta * 1.08f - Up(.08f + height * .24f);
                    fractured[i] = foot + delta * Range(.92f, 1.14f) + Up(height * split + y * .34f);
                    shoulder[i] = foot + delta * Range(.79f, .99f) + Up(height * Range(.65f, .88f) + y * .68f)
                                  + shift * .8f;
                    crown[i] = apex + delta * (rim * Range(.78f, 1.04f)) + Up(y);
                    dryBase &= baseRing[i].y > ValleyFall.Water;
                    drySplit &= fractured[i].y > ValleyFall.Water;
                    dryShoulder &= shoulder[i].y > ValleyFall.Water;
                    dryTop &= crown[i].y > ValleyFall.Water;
                    narrowest = Mathf.Min(narrowest, shoulder[i].y - fractured[i].y);
                }
                bool shapeTop = dryShoulder && dryTop;
                bool shapeShoulder = shapeTop && (tall ? drySplit : dryBase);
                bool fissure = shapeShoulder && height > 1.38f && Mathf.Abs(foot.z) < 53 &&
                               narrowest > .16f && (phase < .49f || height > 3);
                float smallRadius = Mathf.Min(width, depth);
                // Vary the degree and direction of abrasion. A windward face
                // can retain a steep wall while its lee side crumbles away.
                for (int i = 0; i < sides; i++)
                {
                    Vector3 p = shoulder[i];
                    Vector3 outward = p - foot;
                    outward.y = 0;
                    float grains = Mathf.PerlinNoise(26 + p.x * .96f, 19 + p.z * .83f);
                    float sweep = Vector3.Dot(outward.normalized, along);
                    float wear = Mathf.Clamp01(.09f + grains * .76f + sweep * (.27f - phase));
                    if (shapeShoulder)
                        shoulder[i] -= outward * (.037f + wear * wear * .26f);
                    if (shapeTop)
                    {
                        Vector3 crest = Vector3.Lerp(crown[i], apex, .12f + .52f * wear);
                        crest.y = Mathf.Max(shoulder[i].y + .028f * height,
                                            crest.y - height * (.034f + .154f * wear));
                        crown[i] = crest;
                    }
                    if (!fissure) continue;
                    // Water exploits inclined joints. A thin dark recess under
                    // the broken lip catches a shadow in grazing light.
                    float drift = .21f * Mathf.Sin(.63f * p.z + .47f * p.x) + .19f * (grains - .5f);
                    float bed = .51f + drift;
                    float gap = shoulder[i].y - fractured[i].y;
                    // The river exposes one continuous bedding plane across
                    // neighbouring blocks. Let it run out at the margins.
                    if (foot.y < -3) bed = (-1.48f + 1.34f * drift - fractured[i].y) / gap;
                    opening[i] = Smooth(.19f, .61f, grains) * Smooth(.01f, .26f, Mathf.Min(bed, 1 - bed));
                    bed = Mathf.Clamp(bed, .12f, .89f);
                    float notch = Mathf.Min(.18f, smallRadius * .18f) * opening[i];
                    Vector3 cut = notch * outward.normalized;
                    ledge[i] = Vector3.Lerp(fractured[i], shoulder[i], bed - .075f) + .17f * cut;
                    joint[i] = Vector3.Lerp(fractured[i], shoulder[i], bed) - cut;
                    overhang[i] = Vector3.Lerp(fractured[i], shoulder[i], bed + .058f) + .43f * cut;
                }

                // One vertex per joint around a ring. Blend adjacent slopes
                // using their directions, so a long face doesn't flatten a lip.
                Color tint = LinearTint(paint);
                int[] prior = rimA, next = rimB;
                void Ring(Vector3[] points, Vector3[]? below, Vector3[]? above, float exposure)
                {
                    for (int i = 0; i < sides; i++)
                    {
                        Vector3 p = points[i];
                        Vector3 arc = points[(i + 1) % sides] - points[(i + sides - 1) % sides];
                        Vector3 slope = ((above == null ? apex : above[i]) - p).normalized;
                        if (below != null) slope += (p - below[i]).normalized;
                        Vector3 n = Vector3.Cross(slope, arc).normalized;
                        if (n.sqrMagnitude < .1f) n = Vector3.up;
                        float light = points == joint ? Mathf.Lerp(.92f, exposure, opening[i]) : exposure;
                        next[i] = Rock.Add(p, n, Weather(p, n, tint, light));
                    }
                    if (below != null)
                    {
                        for (int i = 0; i < sides; i++)
                        {
                            int j = (i + 1) % sides;
                            Rock.Face(prior[i], next[i], next[j], prior[j]);
                        }
                    }
                    (prior, next) = (next, prior);
                }
                Ring(baseRing, null, tall ? fractured : shoulder, .54f);
                if (tall) Ring(fractured, baseRing, fissure ? ledge : shoulder, .82f);
                if (fissure)
                {
                    Ring(ledge, fractured, joint, .96f);
                    Ring(joint, ledge, overhang, .39f);
                    Ring(overhang, joint, shoulder, .78f);
                }
                Ring(shoulder, fissure ? overhang : tall ? fractured : baseRing, crown, .98f);
                Ring(crown, shoulder, null, 1.05f);
                Vector3 top = (Vector3.up - along * tilt - across * crossTilt).normalized;
                int tip = Rock.Add(apex, top, Weather(apex, top, tint, 1.09f));
                for (int i = 0; i < sides; i++) Rock.Face(tip, prior[(i + 1) % sides], prior[i]);
            }

            private void Chip(Vector3 p, float radius)
            {
                Vector3 u = Radial(Range(0, 6.28f)) * radius;
                Vector3 v = new Vector3(-u.z, 0, u.x) * Range(.35f, 1);
                Vector3 crest = p + Up(radius * Range(.29f, .72f)) - u * .22f;
                Vector3 a = p + u, b = p + v, c = p - u, d = p - v;
                uint tint = Granite(random.Next(6));
                Rock.Triangle(crest, b, a, tint);
                Rock.Triangle(crest, c, b, tint);
                Rock.Triangle(crest, d, c, tint);
                Rock.Triangle(crest, a, d, tint);
            }

            private void GrassBed(Vector3 center, float length, float width, float height,
                                  float angle, bool dry, int clumps)
            {
                Vector3 along = Radial(angle);
                Vector3 side = new Vector3(-along.z, 0, along.x);
                float bend = Range(-.54f, .54f);
                float phase = Range(0, 6.28f);
                for (int i = 0; i < clumps; i++)
                {
                    // Roots follow a bent swale. Taller, closer growth near
                    // the damp center thins out into broken, short edges.
                    float radius = Mathf.Sqrt((i + .19f) / clumps);
                    float angleInBed = i * 2.39996f + phase;
                    float u = radius * Mathf.Cos(angleInBed);
                    float v = radius * Mathf.Sin(angleInBed);
                    Vector3 p = center + along * (length * u) + side * (width * (v + u * u * bend));
                    if (Mathf.Abs(p.x) < 10.04f || Verge(p.x, p.z) < .093f) continue;
                    float rise = height * Range(.83f, 1.21f) * (1.2f - radius * .61f);
                    Sedge(p, rise, dry, i < 4 ? 6 : 4);
                }
            }

            public void Scree()
            {
                for (int i = 0; i < 913; i++)
                {
                    float x = Range(10.76f, 73) * (i % 2 == 0 ? 1 : -1);
                    float z = Range(-30, 47);
                    float verge = Verge(x, z);
                    if (verge < .28f) continue;
                    float damp = Meadow(x, z);
                    Vector3 root = new Vector3(x, -.021f, z);
                    if (damp + Range(-.21f, .24f) > .44f)
                    {
                        float broad = Range(.53f, 1.05f);
                        float height = Range(.33f, .47f);
                        GrassBed(root, broad * 1.78f, broad * .86f, height, Range(-.47f, .73f),
                                 damp < .46f, 13);
                        if (verge > 1.2f && Unit() < .23f)
                        {
                            bool amber = Unit() < .18f;
                            Bush(root, Range(.31f, .52f), amber);
                            Bush(root + Radial(1.68f) * .53f, Range(.21f, .38f), amber);
                        }
                    }
                    if (verge > 1.1f && Unit() < .23f)
                    {
                        float w = Range(.37f, 1.25f);
                        Slab(new Vector3(x, -.033f, z), w, Range(.089f, .24f), w * Range(.37f, .86f),
                             Range(-.25f, .39f), Granite(i), 6);
                    }
                    if (damp > .48f) continue;
                    for (int j = 0; j < 5; j++)
                    {
                        Vector3 p = new Vector3(x + Range(-1.24f, 1.24f), -.012f, z + Range(-.58f, .58f));
                        if (Mathf.Abs(p.x) > 10 && Verge(p.x, p.z) > -.15f) Chip(p, Range(.054f, .29f));
                    }
                }

                // Concentrate detail along the ditch and leave the traffic
                // lanes exposed. Ballast catches on the outer lip of a drift.
                foreach (int sign in new[] { -1, 1 })
                foreach (int route in new[] { 0, 26 })
                foreach (int side in new[] { -1, 1 })
                {
                    for (float x = 10.6f; x < 86; x += Range(1.31f, 3.72f))
                    {
                        float bend = Mathf.Max(0, x - 51);
                        float z = route + side * Range(5.34f, 6.07f) + bend * bend * .0038f;
                        if (Verge(sign * x, z) < -.12f) continue;
                        var p = new Vector3(sign * x, -.017f, z);
                        GrassBed(p, Range(.83f, 1.97f), Range(.26f, .81f), Range(.29f, .44f),
                                 Range(-.19f, .17f), Meadow(p.x, p.z) < .44f, 11);
                        for (int j = 0; j < 3; j++)
                            Chip(p + Vector3.right * Range(-.63f, .74f), Range(.1f, .247f));
                    }
                }
            }

            public Outcrop Ridge(Site site)
            {
                if (site.Height > 9) return Moraine(site);
                float yaw = Range(-.25f, .21f);
                Vector3 center = new Vector3(site.X, 0, site.Z);
                float width = site.Width, depth = site.Depth;
                Slab(center, width * .51f, site.Height * .58f, depth * .53f, yaw, 0x979990, 9);
                for (int i = 0; i < 8; i++)
                {
                    float offset = (i - 3.5f) * .193f;
                    float ridge = 1 - Mathf.Abs(offset);
                    float height = site.Height * Range(.48f, 1.11f) * ridge;
                    float radius = Range(.17f, .32f) * width;
                    Vector3 foot = center + new Vector3(width * offset, -.073f, depth * Range(-.3f, .28f));
                    Slab(foot, radius, height, depth * Range(.24f, .51f), yaw + Range(-.19f, .21f), Granite(i));
                    float rim = site.Z > 0 ? -1 : 1;
                    Slab(foot + Vector3.forward * (rim * depth * .35f), radius * .76f, height * .49f,
                         depth * .25f, yaw + .29f, Granite(i + 3), 6);
                }
                float angle = Range(0, 6);
                for (int i = 0; i < 38; i++)
                {
                    angle += 2.4f;
                    Vector3 arm = Radial(angle);
                    float distance = Range(.6f, .96f);
                    Vector3 p = center + new Vector3(arm.x * width, 0, arm.z * depth) * distance;
                    float size = site.Height * Range(.074f, .22f);
                    Slab(p, size * 1.41f, size, size * .77f, yaw + Range(-.34f, .5f), Granite(i), 6);
                    if (i % 2 == 0) Bush(p + arm * size, Range(.38f, 1.14f), Unit() < .18f);
                }
                // Allow saplings to press up against a rock wall. Offset the
                // crowns instead of lining evenly spaced trees along a crest.
                for (int i = 0; i < site.Trees; i++)
                {
                    angle += Range(1.1f, 2.94f);
                    Vector3 arm = Radial(angle);
                    float radius = Range(.59f, .99f);
                    Vector3 foot = center + new Vector3(arm.x * width, -.043f, arm.z * depth) * radius;
                    float h = Range(.9f, 1.9f) * Mathf.Min(site.Height, 6.2f);
                    Pine(foot, h, h > 5 ? 36 : 22, Unit() < .15f);
                    if (i % 3 == 1)
                        Pine(foot + Vector3.right * .86f, h * .59f, 15, false);
                }
                return new Outcrop(site.Name, Rock, leaves);
            }

            private Outcrop Moraine(Site site)
            {
                // The low camera sees through two stands to a continuous,
                // broken ridge. Broad folds define its skyline. Shorter
                // erosion channels cut across the faces toward the lowlands.
                float elevation = site.Height;
                float fold = Range(3.2f, 34.2f);
                float Surface(float x, float z)
                {
                    float warp = .31f * (Mathf.PerlinNoise(z * 3 + fold, 25 + x) - .51f);
                    float crest = x + warp + z * .24f;
                    float r = crest * crest + z * z * .78f;
                    float ridge = 1 - Smooth(.012f, 1.04f, r);
                    float high = Mathf.PerlinNoise(25 + crest * 2.78f, 84 + z * 3.21f);
                    float cut = Mathf.Abs(.49f - Mathf.PerlinNoise(fold + 6.1f * crest, 24 + z * 3.7f));
                    return elevation * ridge * (.39f + high * .99f + cut * .48f);
                }
                Vector3 Point(float x, float z) =>
                    new Vector3(site.X + x * site.Width, Surface(x, z) - .29f, site.Z + z * site.Depth);
                Rock.SmoothSharedVertices = true;
                const int Cells = 24;
                const float Step = 2.74f / Cells;
                for (int j = 0; j <= Cells; j++)
                {
                    for (int k = 0; k <= Cells; k++)
                    {
                        float x = (j - Cells * .5f + Range(-.23f, .23f)) * Step;
                        float z = (k - Cells * .5f + Range(-.23f, .23f)) * Step;
                        Vector3 location = Point(x, z);
                        float sky = Mathf.Clamp01(location.y / elevation);
                        Color tint = Color.Lerp(new Color(.139f, .187f, .132f, 0),
                                                new Color(.50f, .463f, .422f, 0), sky);
                        int p = Rock.Add(location, Vector3.up, tint);
                        if (j == 0 || k == 0) continue;
                        int prior = p - Cells - 2;
                        Rock.Face(prior, prior + 1, p, p - 1);
                    }
                }
                // Clumps share a hillside position. A few irregular outliers
                // break the skyline without the repeated spacing of a row.
                for (int i = 0; i < site.Trees; i++)
                {
                    float a = Range(0, 6.28f);
                    float r = Range(.38f, .99f);
                    float x = Mathf.Cos(a) * r, z = Mathf.Sin(a) * r;
                    float tall = Range(.33f, .71f) * Mathf.Min(18, elevation);
                    for (int j = 0; j < 2; j++)
                    {
                        Vector3 basePoint = Point(x + j * .081f, z + j * .056f);
                        basePoint.y = Mathf.Max(-.21f, basePoint.y - .59f);
                        Pine(basePoint, j == 0 ? tall : tall * .63f, j == 0 ? 14 : 10, Unit() < .106f);
                    }
                }
                return new Outcrop(site.Name, Rock, leaves);
            }

            private void Sedge(Vector3 p, float height, bool dry, int blades)
            {
                float phase = Unit() * 6.28f;
                uint rootColor = dry ? 0x392f21U : 0x1b291cU;
                uint tipColor = dry ? (phase < 3 ? 0xa68b54U : 0x998450U) :
                                      (phase < 3 ? 0x657d49U : 0x89925bU);
                Vector3 lean = Radial(.42f + .33f * Mathf.Sin(.68f * p.z + .53f * p.x));
                for (int i = 0; i < blades; i++)
                {
                    Vector3 dir = Radial(phase + i * 2.39996f);
                    float high = height * Range(.65f, 1.06f);
                    Vector3 root = p + dir * (.16f * height);
                    Vector3 curl = (dir * .63f + lean * .41f) * high;
                    Vector3 tip = root + Up(high * Range(.73f, .99f)) + curl;
                    Vector3 middle = root + Up(high * .46f) + curl * .19f;
                    Vector3 wing = new Vector3(-dir.z, .08f, dir.x) * (height * Range(.063f, .13f));
                    leaves.Blade(root, middle, wing, tip, rootColor, tipColor, .57f);
                }
            }

            private void Bush(Vector3 root, float h, bool amber)
            {
                uint shade = amber ? 0x543021U : 0x263022U;
                float twist = Range(0, 5.6f);
                // Low willow heads are broad at ground level. The center
                // fills in with newer growth and a few wind-bent outer stems.
                for (int branch = 0; branch < 7; branch++)
                {
                    Vector3 arm = Radial(twist + branch * 2.4f);
                    float length = h * (branch < 5 ? Range(.68f, 1.07f) : .51f);
                    Vector3 side = new Vector3(-arm.z, 0, arm.x) * (length * .52f);
                    float high = branch < 5 ? Range(.47f, .76f) : Range(.78f, .98f);
                    Vector3 growth = arm * length + Up(h * high);
                    uint fresh = amber ? (branch % 2 == 0 ? 0xad5f37U : 0xd78943U) :
                                         (branch % 2 == 0 ? 0x728450U : 0x546543U);
                    leaves.Bough(root, growth, side, .14f * h, shade, fresh, .31f, Range(-.16f, .16f));
                }
            }

            // A spruce limb has a curved spine, two hanging skirts and an
            // upturned bud. Keep the needle clusters attached to the skirt
            // vertices so the material's wind never opens a gap at the base.
            private void SpruceLimb(Vector3 root, Vector3 reach, Vector3 lateral, float droop,
                                    float bias, Color core, Color shoot, bool fine)
            {
                Vector3 outward = new Vector3(reach.x, 0, reach.z).normalized;
                Vector3 across = lateral.normalized;
                float lift = reach.magnitude * .105f;
                int Point(float u, float v, float fall, float rise, float light)
                {
                    Vector3 p = root + reach * u + lateral * v + Up(lift * rise - droop * fall);
                    Vector3 n = (outward * (.17f + .51f * u) + across * v + Up(.38f + .53f * rise)).normalized;
                    float flex = .37f * (u + .32f * Mathf.Abs(v));
                    return leaves.Add(p, n, Color.Lerp(core, shoot, light), new Vector4(flex, 0, 0, 0));
                }

                int socket = Point(0, 0, 0, 0, 0);
                int neck = Point(.34f, 0, .09f, .83f, .38f);
                int elbow = Point(.71f, bias * .2f, .49f, .34f, .56f);
                int belly = Point(.34f, 0, .49f, -.73f, .08f);
                int low = Point(.71f, bias * .2f, .94f, -.4f, .19f);
                int bud = Point(1.03f, bias * .45f, .58f + bias, .27f, .98f);
                for (int side = -1; side <= 1; side += 2)
                {
                    float drift = bias * side;
                    int back = Point(.14f, side * (.38f + drift), .53f, 0, .28f);
                    int inner = Point(.42f + drift * .51f, side * (.94f + drift),
                                      1.23f + 1.56f * drift, -.24f, .65f);
                    int fork = Point(.48f, side * .37f, .56f + drift, .06f, .47f);
                    int outer = Point(.84f - drift * .66f, side * (.72f - drift),
                                      1.46f - drift * 1.71f, -.32f, .83f);
                    int tip = Point(.84f, side * .23f, .89f, 0, .64f);
                    void Skin(int a, int b, int c, bool underside = false)
                    {
                        if ((side > 0) != underside) leaves.Face(a, b, c);
                        else leaves.Face(c, b, a);
                    }
                    void Fan(int first, int last, bool lower)
                    {
                        Skin(socket, back, first, lower);
                        Skin(back, inner, first, lower);
                        Skin(inner, fork, first, lower);
                        Skin(fork, last, first, lower);
                        Skin(fork, outer, last, lower);
                        Skin(outer, tip, last, lower);
                        Skin(tip, bud, last, lower);
                    }
                    Fan(neck, elbow, false);
                    Fan(belly, low, true);
                    if (!fine) continue;
                    // Narrow, double-sided distal tufts. Root the first tuft a
                    // third of the way along the edge from inner to fork.
                    int split = Point(.44f + drift * .34f, side * (.75f + drift * (2f / 3)),
                                      (3.02f + 4.12f * drift) / 3, -.14f, .59f);
                    int bristle = Point(.69f + drift, side * (.98f - drift * .7f),
                                        1.71f + drift, -.34f, .72f);
                    int spur = Point(1.05f + drift * .36f, side * (.34f + drift),
                                     1.21f - drift, -.53f, .89f);
                    leaves.Face(inner, split, bristle);
                    leaves.Face(bristle, split, inner);
                    leaves.Face(tip, bud, spur);
                    leaves.Face(spur, bud, tip);
                }
            }

            private void Pine(Vector3 basePoint, float height, int branches, bool larch)
            {
                float twist = Range(0, 6.28f);
                Vector3 lean = Radial(twist) * (height * Range(.021f, .091f));
                Vector3 bend = basePoint + Up(height * .46f) + lean * Range(.14f, .55f);
                Vector3 peak = basePoint + Up(height) + lean;
                Vector3 Axis(float t) => t < .46f ? Vector3.Lerp(basePoint, bend, t / .46f) :
                                                    Vector3.Lerp(bend, peak, (t - .46f) / .54f);
                float bark = height * Range(.011f, .017f);
                Rock.Pipe(basePoint - Up(height * .11f), bend, bark, 0x645244, 6, .61f, false);
                Rock.Pipe(bend, peak, bark * .61f, 0x85715d, 5, .047f, false);

                float width = Range(.213f, .288f);
                float low = Range(.19f, .31f);
                uint heart = larch ? 0x4d3820U : 0x102522U;
                uint deep = larch ? 0x735229U : 0x1d3d31U;
                bool near = branches >= 17 && Mathf.Abs(basePoint.z) < 47 && Mathf.Abs(basePoint.x) < 65;
                bool bank = Mathf.Abs(basePoint.x) < Bank;
                Color shade = LinearTint(heart);
                Color dark = LinearTint(larch ? 0x976835U : 0x355c46U);
                Color light = LinearTint(larch ? 0xc89545U : 0x5a7958U);
                // A dark, narrow inner crown bridges gaps between wind-swept
                // branches. The higher shoulder hides the trunk from above.
                Vector3 shoulder = Axis(low + .14f);
                leaves.Pipe(Axis(low - .08f), shoulder, height * width * .135f, heart, 7, 3.2f, false);
                leaves.Pipe(shoulder, peak, height * width * .435f, deep, 7, .017f, false);
                int count = branches >= 24 ? branches + 9 : branches + 2;
                for (int i = 0; i < count; i++)
                {
                    float level = (i + Range(.14f, .86f)) / count;
                    Vector3 start = Axis(Mathf.Lerp(low, .986f, level));
                    Vector3 arm = Radial(twist + i * 2.39996f + Range(-.33f, .34f));
                    Vector3 side = new Vector3(-arm.z, 0, arm.x);
                    bool detailed = near && level < (bank ? .92f : .72f);
                    float spread = (1 - .88f * level) * (detailed ?
                        .82f + .18f * Smooth(0, .23f, level) : .92f + .08f * Smooth(0, .2f, level));
                    float length = height * width * spread * Range(.72f, 1.18f);
                    float droop = length * Range(.26f, .51f) * (1 - level * (detailed ? .62f : .52f));
                    Vector3 reach = arm * length + lean * (.08f * spread) + Up(.019f * height * level);
                    float fan = Range(.41f, .6f) * length;
                    float bias = Range(-.154f, .155f);
                    if (detailed)
                    {
                        // A shortened secondary limb leaves a
                        // pocket of sky instead of a solid conical outline.
                        float trim = 1 - .43f * Smooth(.09f, .155f, bias);
                        droop = Mathf.Min(droop, .46f * (start.y - basePoint.y));
                        Color freshGrowth = Color.Lerp(dark, light, .22f + level * .52f + 1.62f * bias);
                        SpruceLimb(start, reach * trim, side * (fan * trim), droop * trim, bias,
                                   shade, freshGrowth, bank && bias < .079f);
                        continue;
                    }
                    uint fresh = larch ? (i % 3 == 0 ? 0x956530U : 0xc89545U) :
                                        (i % 3 == 0 ? 0x58775bU : 0x41654dU);
                    leaves.Bough(start, reach, side * fan, droop, heart, fresh, .38f, bias);
                }
                for (int i = 0; i < 3; i++)
                {
                    Vector3 arm = Radial(i * 2.4f + twist);
                    float radius = height * .044f;
                    leaves.Bough(Axis(.88f), arm * radius + Up(height * .117f),
                                 Vector3.Cross(arm, Vector3.up) * radius, radius * .74f,
                                 deep, larch ? 0xc9984eU : 0x6f8963U, .54f, .11f);
                }
            }

            private void Fallen(Vector3 p, int side)
            {
                Vector3 end = p + new Vector3(-side * 3.25f, -3.47f, 3.66f);
                Rock.Pipe(p, end, .145f, 0x937453, 9, .73f);
                for (int i = 0; i < 7; i++)
                {
                    Vector3 root = Vector3.Lerp(p, end, .11f + i * .13f);
                    Vector3 tip = root + new Vector3(Range(-.52f, .47f), Range(-.12f, .69f), .18f);
                    Rock.Pipe(root, tip, .041f, 0x8f735a, 5, .31f);
                }
            }
        }
    }
}
