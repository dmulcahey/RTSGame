#if UNITY_EDITOR
#nullable enable
using System;
using UnityEngine;

namespace Crossing
{
    // Historical collector transfer beside ValleyMesh in Assembly-CSharp.
    // Dimensions are in WalkerMesh space, with the origin on the two clips.
    public static class RidgeBodyGeometry
    {
        public static readonly string[] Keys = { "CollectorCU", "CollectorFS" };
        // FS-Y38. Worn metal lining on the load-bearing face only.
        public const uint CollectorBed = 0xa49784;
        private const float Floor = .0495f;
        private const uint
            Porcelain = 0xe8e8e4, Opal = 0xfcf6e7, Ceramic = 0xd8c8aa, Gasket = 0x242931,
            Basalt = 0x3c3938, Iron = 0x535456, Steel = 0x92939a, Rub = 0xbeb4a3,
            Cobalt = 0x1637a0, Sapphire = 0x215acb,
            Brass = 0xad743e, Gold = 0xe4a452, Crest = 0xf4c372;

        public static (string name, Vector3 point)[] Sockets(string key) => key switch
        {
            "CollectorCU" or "CollectorFS" => new[] { ("Load", Vector3.up * Floor) },
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };

        public static Mesh Take(string key, int lod)
        {
            if ((uint)lod > 2) throw new ArgumentOutOfRangeException(nameof(lod));
            var m = new ValleyMesh();
            Seat(m, lod);
            switch (key)
            {
                case "CollectorCU": Hopper(m, lod, true); break;
                case "CollectorFS": Hopper(m, lod, false); break;
                default: throw new ArgumentOutOfRangeException(nameof(key));
            }
            return m.Bake(key + "_LOD" + lod, true);
        }

        private static Vector3 P(float x, float y, float z) => new Vector3(x, y, z);

        private static void Seat(ValleyMesh m, int lod)
        {
            // Under the near deck, two feet bear on WalkerMesh.BuildDeck's
            // strap clips. Above the handles the load spreads across a yoke.
            // The central pad meets the continuous plate on BuildTacticalHull.
            if (lod == 0)
            {
                for (int s = -1; s <= 1; s += 2)
                    m.Box(.154f * s, .009f, 0, .054f, .018f, .048f, Gasket);
            }
            else m.Box(0, -.00325f, 0, .148f, .0425f, .096f, Gasket);
        }

        // Clear opening for the widest pair of AssayAlloy batches, including
        // their full LOD bounds. The rounded corners stay outside the cargo.
        // The slight waist and rising back are on the CU outer skin only.
        private static Vector3[] Rim(int cuts, float y, float x, float nose, float tail,
                                     float trim, float waist = 0, float rise = 0)
        {
            var ring = new Vector3[4 * (cuts + 1) + 2];
            int n = 0;
            for (int q = 0; q < 4; q++)
            {
                var arc = P((q == 0 || q == 3 ? 1 : -1) * (x - trim), y,
                            q < 2 ? nose - trim : trim - tail);
                for (int j = 0; j <= cuts; j++)
                    ring[n++] = arc + trim * ValleyMesh.Radial((q + (float)j / cuts) * .5f * Mathf.PI);
                if (q == 0) ring[n++] = P(0, y - waist * .5f, nose - waist);
                if (q == 2) ring[n++] = P(0, y + rise, -tail);
            }
            return ring;
        }

        private static void Hopper(ValleyMesh m, int lod, bool civic)
        {
            int cuts = civic && lod == 0 ? 5 : 1;
            var rim = Rim(cuts, .018f, .364f, .188f, .194f, .031f);
            void Surface(Vector3[] next, uint paint)
            {
                for (int i = 0; i < rim.Length; i++)
                {
                    int j = (i + 1) % rim.Length;
                    m.Quad(rim[i], next[i], next[j], rim[j], paint);
                }
                rim = next;
            }
            void Cap(bool up, uint paint)
            {
                Vector3 centre = Vector3.up * rim[0].y;
                for (int i = 0; i < rim.Length; i++)
                {
                    int j = (i + 1) % rim.Length;
                    m.Triangle(centre, rim[up ? j : i], rim[up ? i : j], paint);
                }
            }
            Cap(false, Iron);
            if (civic)
            {
                // CU-U06 enamel return over the steel mouth. The continuous
                // raised sapphire cover is aft and clear of the assay floor.
                if (lod == 0)
                {
                    Surface(Rim(cuts,.038f,.383f,.201f,.222f,.042f), Iron);
                    Surface(Rim(cuts,.047f,.392f,.203f,.224f,.045f), Gasket);
                }
                Surface(Rim(cuts,.107f,.411f,.213f,.236f,.051f,.015f,.028f), Porcelain);
                if (lod < 2)
                    Surface(Rim(cuts,.141f,.399f,.213f,.232f,.046f,.015f,.021f), Opal);
                Surface(Rim(cuts,.146f,.357f,.189f,.196f,.017f,0,.006f), Porcelain);
                if (lod == 0)
                    Surface(Rim(cuts,.136f,.352f,.186f,.192f,.014f), Rub);
            }
            else
            {
                // FS-U02 cup materials and FS-M01's brass open guard.
                // Keep the sightline under the upper rail clear at play scale.
                if (lod == 0)
                    Surface(Rim(cuts,.043f,.392f,.207f,.207f,.027f), Brass);
                Surface(Rim(cuts,.083f,.398f,.211f,.211f,.027f), Basalt);
                if (lod < 2)
                    Surface(Rim(cuts,.111f,.398f,.211f,.211f,.027f), Ceramic);
                Surface(Rim(cuts,.118f,.367f,.191f,.199f,.022f), Gold);
            }
            Surface(Rim(cuts,Floor,.352f,.186f,.192f,.014f), civic ? Steel : Iron);
            Cap(true, civic ? Iron : CollectorBed);
            if (civic) Inspection(m, lod);
            else Rails(m, lod);
        }

        private static void Inspection(ValleyMesh m, int lod)
        {
            // A low half-elliptical hood matches the one blister in CU-U06.
            // Its shoulders flare into the rear wall, never into the payload.
            int sides = lod == 0 ? 16 : 8;
            Vector3 Hood(int i, float y, float width, float depth)
            {
                float a = i * (2 * Mathf.PI / sides);
                return P(width * Mathf.Cos(a), y, -.252f + depth * Mathf.Sin(a));
            }
            for (int i = 0; i < sides; i++)
            {
                int j = (i + 1) % sides;
                var a = Hood(i,.068f,.153f,.056f);
                var b = Hood(j,.068f,.153f,.056f);
                var c = Hood(i,.151f,.139f,.053f);
                var d = Hood(j,.151f,.139f,.053f);
                m.Triangle(P(0,.068f,-.252f), a, b, Gasket);
                m.Quad(a, c, d, b, Cobalt);
                if (lod == 0)
                {
                    a = Hood(i,.193f,.097f,.039f);
                    b = Hood(j,.193f,.097f,.039f);
                    m.Quad(c, a, b, d, Sapphire);
                    c = a;
                    d = b;
                }
                m.Triangle(P(0,.207f,-.252f), d, c, Sapphire);
            }
            if (lod != 0) return;
            m.Housing(P(0,.058f,-.251f), P(.327f,.033f,.109f),.044f,.008f,Gasket);
            // Short wear plates at the two edges that take returning loads.
            for (int s = -1; s <= 1; s += 2)
            {
                m.Box(s*.258f,.128f,.205f,.111f,.021f,.018f,Rub);
                var pin = P(.396f*s,.087f,-.083f);
                m.Pipe(pin, pin + Vector3.right * (s*.026f),.033f,Iron,12);
                m.Pipe(pin + Vector3.right * (s*.026f), pin + Vector3.right * (s*.031f),
                       .021f,Steel,10);
            }
        }

        private static void Rails(ValleyMesh m, int lod)
        {
            // Open on all four sides above the ivory band. Merge uprights
            // into end returns at distance, but retain a hollow load bed.
            for (int s = -1; s <= 1; s += 2)
            {
                m.Box(0,.178f,s*.202f,.766f,.019f,.018f,Gold);
                if (lod == 2)
                {
                    m.Box(s*.382f,.147f,0,.022f,.079f,.418f,Brass);
                    continue;
                }
                m.Box(s*.382f,.178f,0,.018f,.019f,.406f,Gold);
                for (int t = -1; t <= 1; t += 2)
                {
                    var post = P(s*.382f,.102f,t*.201f);
                    m.Box(post.x,.145f,post.z,.023f,.086f,.023f,Brass);
                    if (lod != 0) continue;
                    m.Pipe(post, post + Vector3.up*.028f,.019f,Gold,8);
                    m.Pipe(post + Vector3.up*.074f, post + Vector3.up*.091f,.016f,Crest,8);
                }
                if (lod != 0) continue;
                m.Box(0,.145f,s*.202f,.020f,.086f,.019f,Brass);
                for (int k = -2; k <= 2; k++)
                    m.Box(k*.056f,.064f,s*.208f,.038f,.011f,.008f,Gasket);
                m.Box(s*.398f,.083f,0,.015f,.059f,.089f,Brass);
                m.Pipe(P(s*.401f,.083f,0),P(s*.411f,.083f,0),.019f,Gold,10);
            }
        }
    }
}
#endif
