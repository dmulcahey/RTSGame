#if UNITY_EDITOR
#nullable enable
using System;
using UnityEngine;

namespace Crossing
{
    // One-time transfer beside ValleyMesh in Assembly-CSharp. The resulting
    // native kit assets alone ship. All dimensions are in WalkerMesh space,
    // with the origin on the two clips and the forward optics toward +Z.
    public static class RidgeBodyGeometry
    {
        public static readonly string[] Keys = { "CollectorCU", "CollectorFS", "ScoutMountCU", "ScoutPaddleCU", "ScoutFanFS" };
        // FS-Y38. Worn metal lining on the load-bearing face only.
        public const uint CollectorBed = 0xa49784;
        private const float Floor = .0495f;
        private const uint
            Porcelain = 0xe8e8e4, Opal = 0xfcf6e7, Ceramic = 0xd8c8aa, Gasket = 0x242931,
            Basalt = 0x3c3938, Iron = 0x535456, Steel = 0x92939a, Rub = 0xbeb4a3,
            Cobalt = 0x1637a0, Sapphire = 0x215acb, BlueEdge = 0x4489df, Lens = 0x14223e,
            Brass = 0xad743e, Gold = 0xe4a452, Fold = 0xb16a29, Crest = 0xf4c372,
            Lamp = 0x64ffda94;

        public static (string name, Vector3 point)[] Sockets(string key) => key switch
        {
            "CollectorCU" or "CollectorFS" => new[] { ("Load", Vector3.up * Floor) },
            "ScoutMountCU" => new[] { ("Bearing", PaddlePoint(0, Sleeve)) },
            "ScoutPaddleCU" or "ScoutFanFS" => Array.Empty<(string, Vector3)>(),
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };

        public static Mesh Take(string key, int lod)
        {
            if ((uint)lod > 2) throw new ArgumentOutOfRangeException(nameof(lod));
            var m = new ValleyMesh();
            // The deployed mount followed by the paddle reproduces the
            // original streams in order. Only the paddle leaves its stop.
            if (key != "ScoutPaddleCU") Seat(m, lod);
            switch (key)
            {
                case "CollectorCU": Hopper(m, lod, true); break;
                case "CollectorFS": Hopper(m, lod, false); break;
                case "ScoutMountCU": InstrumentBase(m, lod, Porcelain); break;
                case "ScoutPaddleCU": Paddle(m, lod); break;
                case "ScoutFanFS": Fan(m, lod); break;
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

        // The instrument is one rigid article on the original rear straps.
        // Its yoke clears the two folded handles even at the outer corners.
        private static void InstrumentBase(ValleyMesh m, int lod, uint paint)
        {
            if (lod == 0)
            {
                m.Housing(P(0,.043f,0), P(.394f,.05f,.145f),.025f,.008f,paint);
                for (int s = -1; s <= 1; s += 2)
                {
                    var p = P(s*.154f,.068f,0);
                    m.Pipe(p,p+Vector3.up*.007f,.019f,Iron,10);
                    m.Pipe(p+Vector3.up*.007f,p+Vector3.up*.011f,.011f,Rub,6);
                }
            }
            else m.Box(0,.043f,0,.394f,.05f,.145f,paint);
        }

        private const float Sleeve = .043f;
        private static readonly Quaternion PaddleRake = Quaternion.Euler(-12,0,0);
        private static Vector3 PaddlePoint(float x,float y,float z = 0) => P(0,.061f,0) + PaddleRake * P(x,y,z);

        private static void Paddle(ValleyMesh m, int lod)
        {
            // CU-U07. The narrow sapphire body continues above both pale
            // transverse tabs. Rake the assembly back to reveal the two
            // shoulders from the command camera without tilting the chassis.
            var rake = PaddleRake;
            Vector3 At(float x,float y,float z = 0) => PaddlePoint(x,y,z);
            void Plate(Vector3 centre, float w, float h, float d, float radius, uint paint)
            {
                if (lod == 2)
                {
                    m.Prism(centre,P(w,h,d),paint,rake);
                    return;
                }
                var outline = Rim(lod == 0 ? 4 : 1, 0, w*.5f, h*.5f, h*.5f, radius);
                Vector3 point(int i) => centre + rake * P(outline[i].x,outline[i].z,0);
                Vector3 z = rake * (Vector3.forward * (d*.5f));
                for (int i = 0; i < outline.Length; i++)
                {
                    var a = point(i);
                    var b = point((i + 1) % outline.Length);
                    m.Triangle(centre+z,a+z,b+z,paint);
                    m.Triangle(centre-z,b-z,a-z,paint);
                    m.Quad(a-z,b-z,b+z,a+z,paint);
                }
            }

            Plate(At(0,.314f),.139f,.625f,.082f,.061f,Cobalt);
            if (lod != 2)
            {
                m.Prism(At(0,Sleeve),P(.183f,.086f,.111f),Gasket,rake);
                m.Prism(At(0,.076f),P(.165f,.027f,.116f),Steel,rake);
            }
            for (int s = -1; s <= 1; s += 2)
            {
                // Front and back carry the same layered enamel at the lens.
                if (lod == 0)
                {
                    Plate(At(0,.35f,s*.042f),.116f,.532f,.009f,.051f,Sapphire);
                    m.Prism(At(s*.041f,.351f,s*.047f),P(.009f,.426f,.003f),BlueEdge,rake);
                    m.Prism(At(s*.069f,.314f),P(.009f,.47f,.081f),Lens,rake);
                }
                Plate(At(.241f*s,.36f),.354f,.068f,.056f,.027f,Opal);
                if (lod == 2) continue;
                m.Prism(At(.091f*s,.36f),P(.056f,.081f,.084f),Steel,rake);
                if (lod != 0) continue;
                m.Pipe(At(.091f*s,.36f,-.049f),At(.091f*s,.36f,.049f),.018f,Iron,12);
                m.Pipe(At(.091f*s,.36f,-.05f),At(.091f*s,.36f,.05f),.009f,Brass,8);
                for (int face = -1; face <= 1; face += 2)
                {
                    var window = At(.309f*s,.36f,.03f*face);
                    m.Prism(window,P(.172f,.032f,.005f),Gasket,rake);
                    m.Prism(window + rake*P(0,0,.003f*face),P(.163f,.022f,.003f),Lamp,rake);
                }
            }
        }

        private static void Fan(ValleyMesh m, int lod)
        {
            // FS-U02. A single eccentric half-round sight, with genuine
            // folded foil on both faces. The hinge reaches the hub from the
            // opposite side, leaving daylight under the lower end of the D.
            InstrumentBase(m,lod,Basalt);
            var hub = P(.144f,.356f,-.064f);
            var turn = Quaternion.Euler(-16,-20,0);
            Vector3 At(float x,float y,float z = 0) => hub + turn * P(x,y,z);
            var heel = P(-.125f,.069f,0);
            var knee = P(-.078f,.198f,-.041f);
            if (lod == 2) m.Beam(heel,hub,.063f,.071f,Basalt);
            else
            {
                m.Beam(heel,knee,.083f,.07f,Basalt);
                m.Beam(knee,hub,.063f,.07f,Iron);
                m.Pipe(knee-Vector3.forward*.047f,knee+Vector3.forward*.047f,.058f,Brass,
                       lod == 0 ? 16 : 8);
                if (lod == 0)
                {
                    var axle = Vector3.forward;
                    m.Pipe(heel-axle*.054f,heel+axle*.054f,.046f,Iron,14);
                    m.Pipe(heel-axle*.057f,heel+axle*.057f,.031f,Gold,12);
                    m.Pipe(knee-axle*.051f,knee+axle*.051f,.042f,Gold,16);
                    m.Pipe(knee-axle*.055f,knee+axle*.055f,.022f,Brass,12);
                    var stem = P(.084f,.068f,0);
                    m.Pipe(stem,hub,.014f,Steel,10);
                    m.Pipe(stem,Vector3.Lerp(stem,hub,.59f),.025f,Gasket,10);
                }
            }

            const float radius = .307f;
            int folds = lod == 0 ? 32 : lod == 1 ? 14 : 8;
            m.Prism(hub,P(.028f,2*radius,.034f),Brass,turn);
            var thick = turn * (Vector3.forward * .004f);
            Vector3 Leaf(int i, float r)
            {
                float angle = Mathf.PI * (i / (float)folds - .5f);
                float pleat = ((i & 1) == 0 ? -1 : 1) * .017f * r / radius;
                return At(r*Mathf.Cos(angle),r*Mathf.Sin(angle),pleat);
            }
            for (int i = 0; i < folds; i++)
            {
                Vector3 a = Leaf(i,.039f), b = Leaf(i,radius);
                Vector3 c = Leaf(i+1,radius), d = Leaf(i+1,.039f);
                bool bright = (i & 1) == 0;
                m.Quad(a+thick,b+thick,c+thick,d+thick,bright ? Crest : Fold);
                m.Quad(a-thick,d-thick,c-thick,b-thick,bright ? Fold : Gold);
                if (lod == 2) continue;
                m.Quad(b-thick,c-thick,c+thick,b+thick,Gold);
                if (i == 0) m.Quad(a-thick,b-thick,b+thick,a+thick,Brass);
                if (i == folds-1) m.Quad(c-thick,d-thick,d+thick,c+thick,Brass);
                if (lod == 0 && !bright)
                    m.Pipe(a+thick,b+thick,.0028f,Gold,5,1,false);
            }
            m.Pipe(At(0,0,-.053f),At(0,0,.053f),.063f,Brass,lod==0 ? 20 : lod==1 ? 8 : 5);
            if (lod == 2) return;
            m.Pipe(At(0,0,-.058f),At(0,0,.058f),.043f,Gold,lod==0 ? 16 : 8);
            m.Pipe(At(0,radius,-.039f),At(0,radius,.039f),.033f,Lens,lod==0 ? 14 : 7);
            if (lod != 0) return;
            m.Pipe(At(0,radius,-.032f),At(0,radius,.032f),.037f,Iron,16);
            m.Pipe(At(0,radius,.039f),At(0,radius,.041f),.017f,BlueEdge,12);
            for (int s = -1; s <= 1; s += 2)
                m.Prism(At(0,s*.175f,-.012f),P(.018f,.197f,.028f),Gold,turn);
        }
    }
}
#endif
