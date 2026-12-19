#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using static Crossing.RidgeCivicModel;

namespace Crossing
{
    // Rigid masters for the shared transfer. Metres, Y up, positive Z ahead.
    // The smooth porcelain is rolled around the opening, including the deep
    // returns and lower lips. Roof glazing is a separate sheet in a real cut.
    public static class RidgeCivicGeometry
    {
        public static readonly string[] Keys =
        {
            Hall, HallGlass, Traverse, Clinic, ClinicGlass, Arm, Gurney, Station, StationGlass, Bus,
            Cradle, CradleGlass, Tyre, Jack, Sling, Ramps, Floats,
            Ward, WardGlass, Wing, WardScreen, Brace, Bailiff, BailiffGlass, Boot, Pincer
        };

        private const uint Ivory = 0xefece3, Pearl = 0xdcdad6, Ash = 0xb6b5b1, Nickel = 0xaca69b,
            Steel = 0x62646a, Seal = 0x252c39, Rubber = 0x292829, Tread = 0x3d3b39,
            Ocher = 0xe6a43b, Brass = 0xae8047, Blue = 0x1348b1, Lapis = 0x153783,
            Navy = 0x10264d, Stitch = 0x8c8c8d, Cool = 0x6a479aff, Amber = 0xa9ffcf82,
            Enamel = 0xfbf5e3, Pavement = 0x02847f77, Guide = 0xff1558f8, Clear = 0x86b5dc;
        private const float Pi = Mathf.PI;
        private static int N(int lod, int close, int game, int distant) =>
            lod == 0 ? close : lod == 1 ? game : distant;
        private static Vector3 V(float x, float y, float z) => new Vector3(x, y, z);
        private static Vector3 Up(float y) => Vector3.up * y;
        private static readonly int[] Signs = { -1, 1 };
        private const float CradleTrack = 5.44f, CradlePitch = 1.35f, WardTrack = 1.05f,
            WardPitch = .902f, WardFront = 1.68f, JawX = .64f, JawY = 1.58f,
            JawRail = 1.46f, JawHead = 1.755f, SlingX = 2.3f, SlingZ = 3.33f;

        public static (string name,Vector3 point)[] Sockets(string key)
        {
            var sockets = new List<(string,Vector3)>();
            void Pair(float x, float y, float z)
            {
                sockets.Add(("Port", V(-x, y, z)));
                sockets.Add(("Starboard", V(x, y, z)));
            }
            void Feet(float x, float fore, float aft)
            {
                int i = 0;
                foreach (int s in Signs)
                {
                    sockets.Add(("Foot" + i++, V(s * x, 0, fore)));
                    sockets.Add(("Foot" + i++, V(s * x, 0, aft)));
                }
            }
            void Wheels(int n, float x, float y, float z, float pitch)
            {
                int i = 0;
                foreach (int s in Signs)
                for (int j = -n; j <= n; j++)
                    sockets.Add(("Wheel" + i++, V(s * x, y, z + pitch * j)));
            }
            switch (key)
            {
                case Hall: sockets.Add(("Rail", V(0, 8.45f, 0))); break;
                case Clinic:
                    sockets.Add(("FrontCot", V(-4.3f, DoorFloor, 4.7f)));
                    sockets.Add(("RearCot", V(-4.3f, DoorFloor, -4.7f)));
                    sockets.Add(("Bench", V(5.83f, 1.31f, .93f)));
                    break;
                case Station: sockets.Add(("Switch", Vector3.zero)); break;
                case Cradle:
                    Wheels(2, CradleTrack, WheelRadius, 0, CradlePitch);
                    Feet(CradleTrack, 3.92f, -3.92f);
                    sockets.Add(("Winch", Up(5.36f)));
                    sockets.Add(("Rack", Vector3.zero));
                    break;
                case Ward:
                    Wheels(1, WardTrack, WardRadius, WardFront, WardPitch);
                    Feet(1.15f, 3.17f, -3.22f);
                    Pair(WardHinge, WardTop, -1.7f);
                    sockets.Add(("Shutter", V(0, 0, -3.19f)));
                    sockets.Add(("PortCot", V(-.53f, 0, -1.72f)));
                    sockets.Add(("StarboardCot", V(.53f, 0, -1.72f)));
                    break;
                case Bailiff:
                    Feet(1.26f, 1.24f, -1.24f);
                    Pair(JawX, JawY, 0);
                    break;
                default:
                    if (Array.IndexOf(Keys, key) < 0)
                        throw new ArgumentOutOfRangeException(nameof(key), key, null);
                    break;
            }
            return sockets.ToArray();
        }

        public static Mesh Take(string key, int lod)
        {
            if ((uint)lod > 2) throw new ArgumentOutOfRangeException(nameof(lod));
            var m = new ValleyMesh();
            switch (key)
            {
                case Hall: case HallGlass: Transit(m, lod, key == HallGlass); break;
                case Traverse: Transfer(m, lod); break;
                case Clinic: case ClinicGlass: Infirmary(m, lod, key == ClinicGlass); break;
                case Arm: Manipulator(m, lod); break;
                case Gurney: Cot(m, lod); break;
                case Station: case StationGlass: Substation(m, lod, key == StationGlass); break;
                case Bus: Contacts(m, lod); break;
                case Cradle: case CradleGlass: Recovery(m, lod, key == CradleGlass); break;
                case Tyre: Wheel(m, lod); break;
                case Jack: Outrigger(m, lod, false); break;
                case Sling: Webbing(m, lod); break;
                case Ramps: RampSet(m, lod); break;
                case Floats: Pontoon(m, lod); break;
                case Ward: case WardGlass: Ambulance(m, lod, key == WardGlass); break;
                case Wing: Awning(m, lod); break;
                case WardScreen: Divider(m, lod); break;
                case Brace: Outrigger(m, lod, true); break;
                case Bailiff: case BailiffGlass: Restraint(m, lod, key == BailiffGlass); break;
                case Boot: Strider(m, lod); break;
                case Pincer: Jaw(m, lod); break;
                default: throw new ArgumentOutOfRangeException(nameof(key), key, null);
            }
            return m.Bake(key + "_LOD" + lod, true);
        }

        private static Color32 Pigment(uint paint)
        {
            Color c = new Color32((byte)(paint >> 16), (byte)(paint >> 8), (byte)paint, (byte)(paint >> 24));
            return c.linear;
        }

        // Smooth the two principal rolls within a panel. Separate patches
        // retain their own reveal normals. UV0 carries metric edge distances
        // to the shared worn-enamel and laminate shaders.
        private static void Patch(ValleyMesh m, int nu, int nv, Func<float,float,Vector3> at,
                                  uint paint, bool reverse = false, bool wrap = false)
        {
            var color = Pigment(paint);
            int stride = nu + 1;
            float du = .08f / nu, dv = .08f / nv;
            float width = Vector3.Distance(at(0, .5f), at(1, .5f));
            float depth = Vector3.Distance(at(.5f, 0), at(.5f, 1));
            for (int j = 0; j <= nv; j++)
            for (int i = 0; i <= nu; i++)
            {
                float u = (float)i / nu, v = (float)j / nv;
                var a = at(wrap ? u+du : Mathf.Min(1, u+du), v) - at(wrap ? u-du : Mathf.Max(0, u-du), v);
                var b = at(u, Mathf.Min(1, v+dv)) - at(u, Mathf.Max(0, v-dv));
                var n = Vector3.Cross(a.normalized, b.normalized).normalized;
                var edges = wrap ? new Vector4(1, depth*v, 1, depth*(1-v))
                                 : new Vector4(width*u, depth*v, width*(1-u), depth*(1-v));
                int k = m.Add(at(u, v), reverse ? -n : n, color, edges);
                if (i == 0 || j == 0) continue;
                if (reverse) m.Face(k-stride-1, k-1, k, k-stride);
                else m.Face(k-stride-1, k-stride, k, k-1);
            }
        }

        // Loft a section around Y. The endpoints may translate, taper and
        // change aspect independently, as on a windscreen or knee fairing.
        private static void Loft(ValleyMesh m, int n, Vector3 a, Vector3 b, float ax, float az,
                                 float bx, float bz, uint paint, bool bottom = false, bool top = false)
        {
            Vector3 Skin(float u, float v)
            {
                float s = Mathf.Sin(2*Pi*u), c = Mathf.Cos(2*Pi*u);
                return Vector3.Lerp(a, b, v) + V(c*(1+.39f*s*s)*Mathf.Lerp(ax,bx,v), 0,
                                                s*(1+.39f*c*c)*Mathf.Lerp(az,bz,v));
            }
            Patch(m, n, 1, Skin, paint, true, true);
            if (!bottom && !top) return;
            for (int i = 0; i < n; i++)
            {
                float u = (float)i/n, v = (i+1f)/n;
                if (bottom) m.Triangle(a, Skin(u,0), Skin(v,0), paint);
                if (top) m.Triangle(b, Skin(v,1), Skin(u,1), paint);
            }
        }

        private readonly struct Vault
        {
            private readonly float x, baseY, z, w, rise, wall, gauge, halfDepth, light, shoulder, rake;
            private readonly bool inset;
            public Vault(float x, float baseY, float z, float width, float height, float wall,
                         float gauge, float depth, float light, float shoulder = .2f,
                         float rake = 0, bool inset = false)
            {
                this.x=x; this.baseY=baseY; this.z=z; w=width*.5f; rise=height;
                this.wall=wall; this.gauge=gauge; halfDepth=depth*.5f; this.light=light;
                this.shoulder=shoulder; this.rake=rake; this.inset=inset;
            }
            // a = normalised angle -1..1, h = inner..outer, t = rear..front.
            public Vector3 At(float a, float h, float t)
            {
                float c = Mathf.Cos(a*Pi*.5f), s = Mathf.Sin(a*Pi*.5f);
                float crown = 1 - (.035f+.19f*rake)*t*t;
                // The vehicle arches sweep back from their ends towards the
                // crown. The fixed buildings have a full rectangular bearing.
                return V(x + (w-wall*(1-h))*s*(1+shoulder*c*c)*(1-.24f*rake*t*t),
                         baseY + (rise-gauge*(1-h))*c*(1+.34f*s*s)*crown,
                         z + halfDepth*t*(1-rake*c));
            }

            public void Form(ValleyMesh m, int lod, bool glass, int bays, uint soffit)
            {
                var curve = this;
                int loops = N(lod, 9, 6, 3), lights = N(lod, 8, 5, 3);
                int count = lod == 2 ? (inset ? 3 : 1) : bays;
                float limit = light;
                float Crown(float u) => (2*u-1)*limit;
                for (int j = 0; j < count; j++)
                {
                    float lo = 2f*j/count - 1, hi = 2f*(j+1)/count - 1;
                    bool cap = inset && (j == 0 || j == count-1);
                    float Z(float t) => Mathf.Lerp(lo, hi, t);
                    if (glass)
                    {
                        if (!cap)
                            Patch(m, lights, lod == 2 ? 2 : 1,
                                (u,v) => curve.At(Crown(u), .8f, Z(v)), Guide, true);
                        continue;
                    }
                    if (cap)
                    {
                        Patch(m, lights, lod == 2 ? 2 : 1,(u,v)=>curve.At(Crown(u),1,Z(v)),Ivory,true);
                        Patch(m, lights, lod == 2 ? 2 : 1,(u,v)=>curve.At(Crown(u),0,Z(v)),soffit);
                        Patch(m, lights, 1,(u,v)=>curve.At(Crown(u),v,lo),j==0 ? Pearl : Navy,true);
                        Patch(m, lights, 1,(u,v)=>curve.At(Crown(u),v,hi),j==0 ? Navy : Pearl);
                    }
                    foreach (int sign in Signs)
                    {
                        float a = sign < 0 ? -1 : light, b = sign < 0 ? -light : 1;
                        float Arc(float u) => Mathf.Lerp(a,b,u);
                        Patch(m, loops, lod == 2 ? 2 : 1,
                            (u,v) => curve.At(Arc(u),1,Z(v)), (j & 1) == 0 ? Ivory : Pearl, true);
                        Patch(m, loops, lod == 2 ? 2 : 1,
                            (u,v) => curve.At(Arc(u),0,Z(v)), soffit);
                        foreach (float edge in new[]{a,b})
                        {
                            if (cap && Mathf.Abs(edge) < 1) continue;
                            Patch(m, 1, lod == 2 ? 2 : 1,
                                (u,v) => curve.At(edge,u,Z(v)), Mathf.Abs(edge) < 1 ? Lapis : Steel, edge == a);
                        }
                        if (j == 0)
                            Patch(m, loops, 1, (u,v) => curve.At(Arc(u),v,-1), Pearl, true);
                        if (j == count-1)
                            Patch(m, loops, 1, (u,v) => curve.At(Arc(u),v,1), Pearl);
                    }
                }
                if (glass) return;
                // Raised ferrules hold the panes. At the two open portals a
                // deeper rim closes the cut end and shelters the work lights.
                for (int k = 0; k <= count; k++)
                {
                    float t = 2f*k/count-1;
                    bool rim = k == 0 || k == count;
                    if (inset && rim) continue;
                    float d = Mathf.Min(.09f, (rim ? .085f : .044f) / halfDepth);
                    float outer = rim ? .95f : .87f, inner = rim ? .30f : .69f;
                    float edge = light*1.006f;
                    float A(float u) => (2*u-1)*edge;
                    Patch(m, lights, 1, (u,v) => curve.At(A(u), outer, t+d*(2*v-1)), rim ? Ivory : Nickel, true);
                    Patch(m, lights, 1, (u,v) => curve.At(A(u), inner, t+d*(2*v-1)), rim ? Lapis : Navy);
                    foreach (int s in Signs)
                        Patch(m, lights, 1, (u,v) => curve.At(A(u), Mathf.Lerp(inner,outer,v), t+s*d),
                            rim ? Pearl : Steel, s < 0);
                }
            }
        }

        private static void Floor(ValleyMesh m, int lod, float w, float d)
        {
            m.Housing(Up(.085f), V(w,.17f,d), .49f,.045f, Steel);
            m.Housing(Up(.185f), V(w-.15f,.07f,d-.15f), .42f,.02f, Pavement);
            if (lod == 2) return;
            foreach (int s in Signs)
            {
                m.Box(0,.227f,s*(d*.5f-.47f), w-.95f,.014f,.064f, Enamel);
                m.Box(s*(w*.5f-.49f),.227f,0, .07f,.014f,d-1.11f, Enamel);
                if (lod != 0) continue;
                for (int i = -2; i <= 2; i++)
                    m.Box(i*.49f,.23f,s*(d*.5f-.28f), .29f,.02f,.14f, Ocher);
            }
        }

        // A service opening formed in the same local section as its shell.
        // The return is raised around a dark bed, with real louvres above.
        private static void Inlet(ValleyMesh m, Vault shell, int lod, float angle,
                                  float width, float reach, int slats)
        {
            int n = N(lod,8,5,3), count = N(lod,6,4,2);
            Vector3 Point(float u, float v, float h)
            {
                float a = u*2-1, z = v*2-1;
                return shell.At(angle + width*a*(1-.16f*z*z), h, reach*z*(1-.16f*a*a));
            }
            Patch(m,n,count,(u,v)=>Point(u,v,1.017f),Seal,true);
            foreach (int end in Signs)
            {
                float t = end < 0 ? 0 : 1;
                Patch(m,1,count,(u,v)=>Point(t,v,.973f+.107f*u),Nickel,end < 0);
                Patch(m,n,1,(u,v)=>Point(u,t,.973f+.107f*v),Nickel,end < 0);
            }
            if (lod == 2) return;
            for (int j=0;j<slats;j++)
            {
                float z = (j+.3f)/slats;
                Patch(m,n,1,(u,v)=>Point(u,z+.32f*v/slats,1.069f-.05f*v),Steel,true);
            }
        }

        private static void Pier(ValleyMesh m, int lod, float x, float z, float top, float w, float d)
        {
            int n = N(lod, 20,12,8);
            float y = DoorFloor;
            var low = V(x,y,z);
            var shoulder = V(x,top*.70f,z);
            var high = V(x,top,z);
            Loft(m,n,low,shoulder, w*.47f,d*.42f,w*.45f,d*.37f,Pearl,true);
            Loft(m,n,shoulder,high,w*.45f,d*.37f,w*.5f,d*.5f,Ivory,false,true);
            if (lod == 2) return;
            Loft(m,n,low,low+Up(.28f),w*.49f,d*.45f,w*.49f,d*.45f,Nickel,false,true);
            if (lod == 0)
                Loft(m,n,low+Up(.28f),low+Up(.326f),w*.48f,d*.44f,w*.48f,d*.44f,Steel);
        }


        // CU-B02. One through bay, a transverse loading court, and a
        // sheltered route for staff behind the swept envelope of a Cradle.
        private static void Transit(ValleyMesh m, int lod, bool glass)
        {
            var roof = new Vault(0, 5.05f, 0, 21.55f, 6.35f, 1.98f, 1.06f, 15.24f, .455f);
            roof.Form(m, lod, glass, 6, Pearl);
            if (glass)
            {
                foreach (int s in Signs)
                {
                    float x = s*10.72f;
                    foreach (int end in Signs)
                    {
                        float z = end*5.84f;
                        m.Quad(V(x,.79f,z-.95f),V(x,4.35f,z-.95f),V(x,4.35f,z+.95f),V(x,.79f,z+.95f),Guide);
                    }
                }
                return;
            }
            Floor(m, lod, 22, 16);
            // Twin ridge bars and compression hoops enclose the rolling
            // gantry. Keep the glass transparent above the carriage.
            foreach (int s in Signs)
                Patch(m,1,N(lod,12,6,2),
                    (u,v)=>roof.At(s*(.19f+.017f*u),.825f,2*v-1),Nickel,s > 0);
            if (lod < 2)
                foreach (int end in Signs)
                {
                    float z = .95f*end;
                    Patch(m,N(lod,22,12,6),1,
                        (u,v)=>roof.At((u-.5f)*.9f,.836f,z+.025f*v),Pearl,true);
                }
            foreach (int s in Signs)
            {
                // Runners never cross the clear height. The bridge and
                // lowering head are a separate rigid carriage below them.
                m.Box(s*5.76f,8.61f,0, .26f,.33f,13.25f, Steel);
                foreach (int end in Signs)
                {
                    float z = end*5.84f;
                    var upper = roof.At(.471f*s, .14f, z/7.62f);
                    m.Beam(V(s*5.76f,8.72f,z),upper,.24f,.32f,Nickel);
                    Pier(m,lod,s*9.73f,z,5.09f,2.07f,3.58f);
                    m.Box(s*10.66f,2.57f,z,.09f,3.72f,2.06f,Lapis);
                    // The cobalt end bands and light slits are visible at
                    // either approach. Ramps are stowed at the inner jamb.
                    m.Housing(V(s*9.73f,2.15f,z+end*1.13f),V(1.35f,3.85f,.93f),.4f,.12f,Blue);
                    m.Box(s*9.73f,3.13f,z+end*1.606f,.77f,.12f,.065f,Amber);
                    if (lod == 2) continue;
                    m.Housing(V(s*8.55f,1.78f,z),V(.73f,3.09f,2.18f),.17f,.07f,Steel);
                    for (int r = -1; r <= 1; r++)
                    {
                        var low = V(s*7.92f,.40f,z+r*.67f);
                        var high = V(s*8.18f,3.38f,z+r*.67f);
                        m.Beam(low,high,.56f,.18f,Nickel);
                        m.Beam(low,Vector3.Lerp(low,high,.14f),.59f,.22f,Ocher);
                        if (lod == 0)
                            for (int j = 2; j <= 7; j++)
                            {
                                var p = Vector3.Lerp(low,high,j*.118f) - Vector3.right*(s*.1f);
                                m.Box(p.x,p.y,p.z,.05f,.042f,.46f,Steel);
                            }
                    }
                }
                m.Box(s*5.43f,.236f,0,.48f,.034f,15.67f,Seal);
                m.Box(s*5.43f,.26f,0,.16f,.035f,15.67f,Nickel);
                m.Box(s*6.9f,.238f,0,.13f,.036f,14.66f,Ocher);
                if (lod == 2) continue;
                m.Box(s*9.73f,4.98f,0,1.9f,.24f,14.82f,Nickel);
                m.Box(s*9.73f,4.85f,0,.135f,.09f,8.13f,Amber);
                for (int j = -2; j <= 2; j++)
                {
                    var a = roof.At(.68f*s, .03f,j*.33f);
                    var b = roof.At(.68f*s,-.06f,j*.33f);
                    m.Pipe(a,b,.16f,Steel,8);
                    m.Box(b.x,b.y-.05f,b.z,.28f,.13f,1.64f,Amber);
                }
                // Low cases leave a direct cross-aisle between the piers.
                m.Housing(V(s*9.15f,.81f,-2.73f),V(1.38f,1.18f,1.65f),.15f,.08f,Ocher);
                m.Box(s*9.15f,1.23f,-2.73f,1.41f,.115f,1.68f,Seal);
                foreach (int end in Signs)
                {
                    float z = -2.73f+end*.38f;
                    m.Housing(V(s*9.15f,1.73f,z),V(1.21f,.66f,.71f),.13f,.061f,end < 0 ? Blue : Ocher);
                    m.Box(s*9.15f,1.72f,z,1.25f,.123f,.74f,Seal);
                }
                if (lod == 0)
                {
                    for (int j=-5;j<=5;j++)
                        m.Box(s*7.44f,.234f,j*1.19f,.17f,.028f,.72f,Enamel);
                    foreach (int end in Signs)
                    {
                        var p = V(s*8.25f,DoorFloor,end*3.76f);
                        m.Pipe(p,p+Up(1.34f),.105f,Steel,10);
                        m.Pipe(p+Up(.98f),p+Up(1.2f),.113f,Amber,10);
                    }
                }
            }
        }

        private static void Transfer(ValleyMesh m, int lod)
        {
            m.Housing(V(0,-.12f,0), V(11.9f,.46f,1.2f), .3f,.095f,Ocher);
            m.Housing(V(0,-.42f,0), V(3.13f,.56f,1.72f), .46f,.14f, Steel);
            foreach (int s in Signs)
            {
                m.Box(s*5.76f,-.06f,0,.65f,.53f,1.31f,Lapis);
                if (lod == 2) continue;
                m.Box(0,-.14f,s*.61f,10.78f,.14f,.055f,Brass);
                m.Box(0,-.49f,s*.87f,1.63f,.15f,.07f,Amber);
                m.Pipe(V(-1.33f,-.6f,s*.49f),V(1.33f,-.6f,s*.49f),.205f,Nickel,N(lod,16,8,6));
                if (lod == 0)
                    for (int i=-2;i<=2;i++)
                        m.Box(s*4.51f+i*.22f,.125f,0,.095f,.043f,.82f,Seal);
            }
        }

        // CU-S01. The taller vault protects beds. Its partner has the arm
        // and dry tool bench, with a vertical reserve between the entrances.
        private static void Infirmary(ValleyMesh m, int lod, bool glass)
        {
            if (!glass) Floor(m,lod,19,15);
            foreach (int s in Signs)
            {
                float x = s*4.58f, y = s < 0 ? 3.64f : 3.27f;
                float d = s < 0 ? 13.74f : 12.24f;
                var shell = new Vault(x,y,0,9.08f,s < 0 ? 3.76f : 2.98f,.79f,.57f,d,
                    s < 0 ? .335f : .19f, shoulder:.25f, inset:s > 0);
                shell.Form(m,lod,glass,5,s < 0 ? Pearl : Ash);
                if (glass)
                {
                    float side = s*8.67f;
                    m.Quad(V(side,.42f,-s*4.61f),V(side,y,-s*4.61f),V(side,y,s*4.61f),V(side,.42f,s*4.61f),Clear);
                    foreach (int end in Signs)
                    {
                        float z = end*(d*.5f-.66f);
                        float centre = x+s*2.535f, reach = end*.995f;
                        m.Quad(V(centre-reach,.55f,z),V(centre+reach,.55f,z),
                            V(centre+reach,y,z),V(centre-reach,y,z),Clear);
                    }
                    continue;
                }
                if (s < 0)
                {
                    // A glazed roof hatch supported by the two centre ribs
                    // carries the treatment-bay sign into the overhead view.
                    void Plate(float a, float b, float z, float depth, float h, uint paint) =>
                        Patch(m,N(lod,10,6,3),2,(u,v)=>shell.At(Mathf.Lerp(a,b,u),h,z+depth*v),paint,true);
                    Plate(-.242f,.242f,-.208f,.416f,.93f,Navy);
                    Plate(-.235f,.235f,-.199f,.398f,.99f,Blue);
                    Plate(-.054f,.054f,-.148f,.296f,1.046f,Enamel);
                    foreach (int e in Signs)
                        Plate(e < 0 ? -.149f : .054f,e < 0 ? -.054f : .149f,-.056f,.112f,1.046f,Enamel);
                }
                foreach (int end in Signs)
                {
                    float z = end*(d*.5f-.66f);
                    Pier(m,lod,s*8.66f,z,y+.12f,1.07f,1.76f);
                    Pier(m,lod,s*.45f,z,y+.12f,.86f,1.76f);
                    m.Box(x+s*2.62f,.48f,z,2.28f,.52f,.28f,Steel);
                    m.Box(x+s*1.55f,y*.5f+.13f,z,.135f,y-.22f,.21f,Nickel);
                    m.Box(x,y-.11f,z,7.76f,.22f,.24f,Steel);
                    m.Box(x,y-.19f,z+end*.06f,2.1f,.14f,.28f,Amber);
                    if (s < 0)
                    {
                        m.Housing(V(x,y+.94f,z),V(2.13f,2.18f,.36f),.105f,.052f,Ivory);
                        m.Box(x,y+.94f,z+end*.21f,.51f,1.68f,.08f,Blue);
                        m.Box(x,y+.94f,z+end*.23f,1.68f,.51f,.08f,Blue);
                    }
                    else
                    {
                        m.Box(x,y+.27f,z,5.83f,.68f,.56f,Lapis);
                        if (lod < 2)
                            for (int j=-2;j<=2;j++)
                                m.Box(x+j*.79f,y+.26f,z+end*.295f,.48f,.21f,.064f,Ocher);
                    }
                }
                m.Box(s*8.67f,.5f,0,.36f,.56f,d-1.4f,Pearl);
                m.Box(s*8.67f,y-.08f,0,.55f,.24f,d-1.34f,Nickel);
                if (lod == 2) continue;
                for (int j=-2;j<=2;j++)
                    m.Box(s*8.67f,y*.5f+.27f,j*1.94f,.18f,y-.55f,.11f,Steel);
                // Closed drawers, a recessed work surface, and brass handles.
                for (int i=-1;i<=1;i++)
                {
                    float z=i*1.79f;
                    m.Housing(V(s*7.67f,.69f,z),V(1.07f,.94f,1.68f),.09f,.04f,Pearl);
                    m.Housing(V(s*7.67f,1.21f,z),V(1.21f,.13f,1.74f),.09f,.04f,Nickel);
                    if (lod != 0) continue;
                    for (int j=0;j<3;j++)
                    {
                        m.Box(s*7.11f,.42f+j*.264f,z,.12f,.064f,.42f,Brass);
                        m.Box(s*7.128f,.56f+j*.264f,z,.035f,.017f,1.53f,Steel);
                    }
                }
            }
            foreach (int s in Signs)
            {
                var basePoint = V(0,DoorFloor,s*5.06f);
                if (glass)
                {
                    m.Pipe(basePoint+Up(.34f),basePoint+Up(4.48f),.56f,Guide,N(lod,20,12,6),1,false);
                    continue;
                }
                m.Pipe(basePoint,basePoint+Up(4.58f),.325f,Lapis,N(lod,14,8,6));
                for (int i=0; i<=3; i++)
                {
                    var p = basePoint+Up(.23f+1.4f*i);
                    m.Pipe(p-Up(.14f),p+Up(.14f),.63f,i==0||i==3 ? Ivory : Brass,N(lod,18,10,6));
                }
            }
            if (glass) return;
            // CU-B02 raised service truck. Its four tyres sit on the shared
            // lift datum and the forks face the centre of the service bay.
            m.Housing(ServiceLift-Up(.079f),V(2.13f,.158f,2.86f),.18f,.069f,Steel);
            m.Housing(V(ServiceLift.x,.29f,ServiceLift.z),V(2.04f,.14f,2.76f),.19f,.042f,Steel);
            foreach (int e in Signs)
            {
                var x = Vector3.right*(e*.755f);
                m.Beam(ServiceLift+x+V(0,-.68f,-1.06f),ServiceLift+x+V(0,-.135f,1.06f),.144f,.15f,Ocher);
                m.Beam(ServiceLift+x+V(0,-.68f,1.06f),ServiceLift+x+V(0,-.135f,-1.06f),.144f,.15f,Ocher);
            }
            m.Housing(V(5.83f,.744f,.93f),V(1.45f,1.048f,2.23f),.25f,.08f,Steel);
            m.Box(5.83f,1.29f,.93f,1.54f,.1f,2.32f,Ocher);
            m.Housing(V(0,1.99f,0),V(1.36f,3.54f,9.14f),.42f,.09f,Pearl);
            if (lod == 2) return;
            foreach (int s in Signs)
            {
                var p = V(s*.89f,DoorFloor,0);
                m.Pipe(p,p+Up(3.8f),.13f,Brass,10);
                m.Box(s*4.58f,.238f,0,.13f,.034f,4.51f,Enamel);
                m.Box(s*.69f,1.96f,0,.08f,.17f,8.43f,Blue);
            }
            if (lod == 0)
            {
                for (int j=-2;j<=2;j++)
                    m.Box(-.695f,2.53f,j*.72f,.085f,.15f,.58f,Amber);
                foreach (int s in Signs)
                {
                    var post = V(-3.51f,DoorFloor,s*5.18f);
                    m.Drum(post+Up(.046f),.235f,.21f,.092f,Steel,12);
                    m.Pipe(post,post+Up(2.05f),.033f,Nickel,8);
                    m.Box(post.x,2.24f,post.z,.49f,.06f,.07f,Brass);
                    m.Pipe(post+V(.19f,1.61f,0),post+V(.19f,1.99f,0),.08f,Ash,8);
                }
            }
        }

        private static void Manipulator(ValleyMesh m, int lod)
        {
            int n = N(lod,14,8,6);
            m.Drum(Up(.12f),.41f,.34f,.24f,Lapis,n);
            var a=Up(.26f); var b=V(-.21f,1.26f,0); var c=V(-1.48f,.86f,0);
            m.Beam(a,b,.34f,.34f,Pearl);
            m.Beam(b,c,.29f,.34f,Ivory);
            m.Pipe(c,c-Up(.51f),.12f,Steel,n,.63f);
            foreach (var point in new[]{a,b,c})
            {
                m.Pipe(point-Vector3.forward*.21f,point+Vector3.forward*.21f,.204f,Steel,n);
                if (lod < 2)
                    m.Pipe(point-Vector3.forward*.231f,point+Vector3.forward*.231f,.134f,Ocher,n);
            }
            if (lod == 0) m.Cable(b+Up(.14f),c+Up(.13f),.066f,.035f,Seal);
        }

        // Common rolling treatment bed. The raised head and the mattress
        // never depend on a patient being visible in the simulation.
        private static void Cot(ValleyMesh m, int lod)
        {
            m.Housing(Up(.62f),V(.83f,.16f,2.06f),.154f,.056f,Nickel);
            m.Housing(V(0,.753f,.27f),V(.79f,.17f,1.48f),.12f,.068f,Pearl);
            m.Prism(V(0,.91f,-.72f),V(.79f,.18f,.66f),Enamel,Quaternion.Euler(29,0,0));
            m.Housing(Up(.27f),V(.61f,.14f,1.38f),.13f,.046f,Steel);
            foreach (int s in Signs)
            {
                m.Beam(V(0,.26f,s*.52f),V(0,.59f,-s*.64f),.21f,.083f,Ash);
                foreach (int e in Signs)
                {
                    var wheel = V(s*.285f,.115f,e*.61f);
                    m.Pipe(wheel-Vector3.right*.067f,wheel+Vector3.right*.067f,.115f,Rubber,N(lod,12,8,6));
                    if (lod < 2)
                    {
                        var pin = V(s*.405f,.64f,e*.48f);
                        m.Pipe(pin,pin+Up(.35f),.026f,Steel,6);
                        m.Pipe(wheel-Vector3.right*.073f,wheel+Vector3.right*.073f,.067f,Ocher,6);
                    }
                }
                if (lod < 2)
                    m.Pipe(V(s*.405f,.99f,-.48f),V(s*.405f,.99f,.48f),.028f,Nickel,6);
            }
            if (lod == 0)
                m.Prism(V(0,1.106f,-.815f),V(.56f,.12f,.28f),Ivory,Quaternion.Euler(29,0,0));
        }

        // CU-L01. Each independently attackable site is one pair of swept
        // porcelain blades. The inboard bus and its grille sit behind glass.
        private static Vector3 Fin(int s, float u, float v, float w)
        {
            float toe = Mathf.Pow(v,4);
            float rake = .54f*toe;
            float z = -3.31f + 6.15f*u - rake;
            float arch = 12.42f - .94f*u - 3.2f*u*u*u;
            float swell = Mathf.Sin(u*Pi);
            float x = 1.51f + w*(1.02f + .42f*swell) - .32f*w*toe - .15f*swell;
            return V(x*s, Mathf.Lerp(.46f,arch,v), z);
        }

        private static void Substation(ValleyMesh m, int lod, bool glass)
        {
            int nx = N(lod,14,8,5), ny = N(lod,8,5,3);
            if (!glass) Floor(m,lod,14,14);
            foreach (int s in Signs)
            {
                Vector3 At(float a, float b, float w) => Fin(s,a,b,w);
                if (glass)
                {
                    Patch(m,nx,ny,(u,v)=>At(u,v,.018f),Guide,s < 0);
                    continue;
                }
                Patch(m,nx,ny,(u,v)=>At(u,v,1),Ivory,s > 0);
                Patch(m,nx,ny,(u,v)=>At(u,v,.17f),Lapis,s < 0);
                Patch(m,nx,1,(u,v)=>At(u,1,v),Pearl,s < 0);
                Patch(m,1,ny,(u,v)=>At(0,v,u),Pearl,s > 0);
                Patch(m,1,ny,(u,v)=>At(1,v,u),Pearl,s < 0);
                // Inner lip follows the full rake and hides the laminate ends.
                foreach (int end in Signs)
                {
                    float e = end > 0 ? 1 : 0;
                    Patch(m,1,ny,(u,v)=>At(e-end*.051f*u,v,0),Pearl,s*end > 0);
                    Patch(m,nx,1,(u,v)=>At(u,e-end*.04f*v,0),Ivory,s*end > 0);
                }
                m.Housing(V(s*2.11f,.54f,-.23f), V(2.1f,.64f,6.85f),.39f,.12f,Nickel);
                m.Housing(V(s*4.82f,1.57f,-2.26f), V(2.43f,2.7f,3.96f),.33f,.13f,Pearl);
                m.Housing(V(s*4.82f,2.99f,-2.26f), V(2.56f,.23f,4.09f),.23f,.056f,Steel);
                m.Housing(V(s*4.92f,1.03f,2.91f), V(2.4f,1.62f,2.68f),.23f,.094f,Nickel);
                if (lod == 2) continue;
                for (int j=1;j<=3;j++)
                {
                    float t = j*.25f;
                    Patch(m,1,ny,(u,v)=>At(t+(u-.5f)*.016f,v,.11f),Blue,s < 0);
                    Patch(m,nx,1,(u,v)=>At(u,t+(v-.5f)*.014f,.09f),Navy,s < 0);
                    Patch(m,nx,1,(u,v)=>At(u,t+(v-.5f)*.003f,1.007f),Stitch,s > 0);
                }
                for (int j=-1;j<=1;j++)
                {
                    float z = -2.26f+j*1.05f;
                    m.Box(s*6.052f,1.53f,z,.17f,2.09f,.98f,Steel);
                    m.Box(s*6.151f,2.21f,z,.072f,.13f,.61f,Brass);
                    if (lod == 0)
                        for (int i=0;i<9;i++)
                            m.Box(s*6.153f,.69f+.152f*i,z,.095f,.049f,.77f,Ash);
                    var pin = V(s*(4.94f+.71f*j),1.84f,3.2f);
                    m.Pipe(pin,pin+Up(1.43f),.09f,Brass,8);
                    m.Pipe(pin+Up(.12f),pin+Up(1.12f),.16f,Navy,8);
                    if (lod == 0)
                        for (int i=0;i<5;i++)
                        {
                            var ring = pin+Up(.16f+.18f*i);
                            m.Pipe(ring,ring+Up(.066f),.24f,Pearl,12,.8f);
                        }
                    m.Cable(pin+Up(1.43f),pin+V(0,1.56f,-4.04f),.59f,.05f,Seal,7);
                    m.Pipe(pin+V(0,1.56f,-4.04f),pin+V(0,1.2f,-4.04f),.13f,Brass,8);
                }
                m.Box(s*2.05f,.34f,4.04f,.64f,.22f,2.5f,Steel);
                m.Box(s*3.33f,.34f,5.26f,3.21f,.22f,.64f,Steel);
                m.Box(s*4.92f,.34f,4.52f,.64f,.22f,2.11f,Steel);
                if (lod == 0)
                    for (int j=-2;j<=2;j++)
                    {
                        var basePoint = V(s*6.57f,DoorFloor,2.11f*j);
                        m.Pipe(basePoint,basePoint+Up(1.28f),.054f,Nickel,8);
                        if (j == 2) continue;
                        foreach (float y in new[]{.67f,1.24f})
                            m.Pipe(basePoint+Up(y),basePoint+V(0,y,2.11f),.031f,Brass,6);
                    }
            }
        }

        private static void Contacts(ValleyMesh m, int lod)
        {
            foreach (int s in Signs)
            {
                for (int j=1;j<=3;j++)
                {
                    float t = j*.25f;
                    Patch(m,N(lod,12,6,3),1,(u,v)=>Fin(s,u,t+.023f+.017f*v,.052f),Cool,s < 0);
                }
                m.Box(s*4.92f,1.35f,4.265f,1.66f,.16f,.068f,Amber);
                if (lod == 2) continue;
                m.Box(s*4.82f,2.26f,-4.271f,1.74f,.16f,.091f,Cool);
                if (lod == 0)
                    for (int i=-1;i<=1;i++)
                        m.Box(s*(4.92f+i*.52f),1.02f,4.26f,.15f,.16f,.083f,Amber);
            }
        }

        // One rounded tyre, shared by the two carrier sizes. Both hubcaps
        // are detailed so a wheel can turn positively on either side.
        private static void Wheel(ValleyMesh m, int lod)
        {
            // Keep the rolling radius within 13 mm through a full turn. Recover
            // most of the distant contact faces from the central hub.
            int n = N(lod,28,16,16);
            var x = Vector3.right;
            m.Pipe(-x*.29f,x*.29f,WheelRadius,Rubber,n,1,false);
            foreach (int s in Signs)
            {
                var a = x*s;
                m.Pipe(a*.29f,a*.356f,WheelRadius,Tread,n,.88f);
                m.Pipe(a*.353f,a*.381f,.416f,Steel,lod == 2 ? 8 : n,.92f);
                if (lod == 2) continue;
                m.Pipe(a*.378f,a*.399f,.339f,Nickel,n,.91f);
                m.Pipe(a*.396f,a*.428f,.191f,Steel,n/2,.87f);
                if (lod == 0)
                {
                    m.Pipe(a*.427f,a*.438f,.135f,Brass,12);
                    for (int j=0;j<8;j++)
                    {
                        var centre = Quaternion.AngleAxis(j*45,x) * Up(.248f);
                        m.Pipe(centre+a*.393f,centre+a*.419f,.037f,Seal,6);
                    }
                }
            }
            if (lod != 0) return;
            for (int i=0;i<n;i++)
            {
                var q = Quaternion.AngleAxis(i*360f/n,x);
                m.Prism(q*Up(.641f),V(.523f,.019f,.053f),Tread,q*Quaternion.Euler(0,13,0));
            }
        }

        // CU-U01. Four hydraulic shoes sit beyond the five-wheel bogies.
        // Nothing spans the ground between the two sides of the carrier.
        private static void Recovery(ValleyMesh m, int lod, bool glass)
        {
            // Keep the original 8.94 m opening. Pull the fairing inboard of
            // the bogies and sweep its ends back behind the hoist drums.
            const float width = 11.04f;
            var roof = new Vault(0,1.86f,0,width,4.74f,width*.5f-4.47f,.73f,6.94f,.154f,
                shoulder:.049f, rake:.285f, inset:true);
            roof.Form(m,lod,glass,5,Lapis);
            if (glass)
            {
                foreach (int s in Signs)
                    Patch(m,N(lod,11,6,4),N(lod,6,4,2),
                        (u,v)=>roof.At(s*Mathf.Lerp(.154f,.85f,u),-.071f,v*2-1),Guide,s < 0);
                return;
            }
            foreach (int s in Signs)
            {
                Inlet(m,roof,lod,s*.655f,.109f,.306f,6);
                m.Housing(V(s*5.05f,1.54f,0),V(1.23f,.372f,8.41f),.27f,.086f,Steel);
                m.Housing(V(s*5.05f,1.83f,0),V(1.29f,.45f,8.36f),.342f,.11f,Pearl);
                m.Box(s*4.91f,.86f,0,.29f,1.08f,6.31f,Seal);
                if (lod < 2) m.Box(s*5.66f,1.54f,0,.062f,.11f,6.74f,Blue);
                foreach (int e in Signs)
                {
                    float z = 3.92f*e;
                    // Captive inner runners retain either cassette through
                    // its full downward stroke, clear of the wheel axles.
                    m.Box(s*4.548f,1.746f,e*2.43f,.205f,2.48f,.36f,Steel);
                    m.Housing(V(s*CradleTrack,1.38f,z),V(1.45f,1.61f,1.01f),.26f,.11f,Ivory);
                    m.Box(s*CradleTrack,1.54f,4.423f*e,1.07f,.213f,.118f,Seal);
                    m.Box(s*CradleTrack,1.55f,4.482f*e,.84f,.103f,.032f,e > 0 ? Amber : Ocher);
                    // The rails reach back under the arch. The free ends
                    // carry the winches forward of the rolled lip.
                    var central = V(s*SlingX,5.54f,e*SlingZ);
                    m.Housing(V(s*SlingX,5.596f,e*(SlingZ-.68f)),V(.83f,.466f,2.56f),.16f,.09f,Steel);
                    m.Housing(central,V(1.01f,.62f,1.16f),.23f,.095f,Pearl);
                    m.Pipe(central-V(0,.23f,.58f),central+V(0,-.23f,.58f),.253f,Brass,N(lod,16,10,6));
                    if (lod == 2) continue;
                    m.Box(s*6.146f,1.39f,z,.065f,.17f,.42f,Blue);
                    var a = roof.At(.73f*s,-.027f,.73f*e);
                    var b = roof.At(.73f*s,-.027f,.21f*e);
                    m.Beam(a,b,.13f,.108f,Amber);
                }
                for (int i=-2;i<=2;i++)
                {
                    var at = V(CradleTrack*s,WheelRadius,i*CradlePitch);
                    var axle = Vector3.right*(s*CradleAxle);
                    m.Pipe(at-axle,at+axle,.219f,Steel,lod == 2 ? 6 : 10);
                    if (lod == 0)
                    {
                        var top = roof.At(.53f*s,1.008f,.4f*i);
                        m.Pipe(top-Up(.072f),top+Up(.019f),.094f,Nickel,8);
                        m.Box(s*5.698f,1.82f,at.z,.034f,.043f,.66f,Stitch);
                    }
                }
            }
        }

        private static void Outrigger(ValleyMesh m, int lod, bool ward)
        {
            float k = ward ? .45f : 1;
            int n = N(lod,16,10,6);
            m.Housing(Up(.081f*k),V(1.36f,.162f,.88f)*k,.21f*k,.053f*k,Steel);
            m.Housing(Up(.218f*k),V(1.18f,.195f,.76f)*k,.23f*k,.065f*k,Ivory);
            m.Pipe(Up(.28f*k),Up(ward ? .85f : 1.24f),.212f*k,Nickel,n);
            if (lod == 2) return;
            m.Pipe(Up(.32f*k),Up(.448f*k),.31f*k,Brass,n,.82f);
            if (lod == 0)
                foreach (int s in Signs)
                    m.Pipe(V(s*.439f,.29f,0)*k,V(s*.439f,.341f,0)*k,.059f*k,Seal,6);
        }

        private static void Webbing(ValleyMesh m, int lod)
        {
            // Two pliant U loops pay out relative to their common drum line.
            foreach (int s in Signs)
            {
                float z = s*SlingZ;
                foreach (int side in Signs)
                {
                    m.Box(side*SlingX,-2.16f,z,.118f,4.32f,.507f,Navy);
                    int count = N(lod,12,7,4);
                    Vector3 Loop(float u, float radius, float offset) =>
                        V(side*(SlingX-.65f+radius*Mathf.Cos(.5f*Pi*u)),
                            -4.32f-radius*Mathf.Sin(.5f*Pi*u), z+offset);
                    foreach (int edge in Signs)
                    {
                        Patch(m,count,1,(u,v)=>Loop(u,.65f+edge*.059f,(v-.5f)*.507f),Seal,side*edge > 0);
                        Patch(m,count,1,(u,v)=>Loop(u,.591f+v*.118f,edge*.2535f),Seal,side*edge < 0);
                    }
                    if (lod < 2)
                    {
                        m.Box(side*SlingX,-3.96f,z,.155f,.34f,.55f,Ocher);
                        m.Box(side*SlingX,-2.16f,z+s*.21f,.124f,4.32f,.087f,Brass);
                    }
                }
                m.Box(0,-4.97f,z,2*(SlingX-.65f),.118f,.507f,Seal);
                m.Box(0,-4.97f,z,.92f,.19f,.532f,Ocher);
            }
        }

        private static void RampSet(ValleyMesh m, int lod)
        {
            foreach (int s in Signs)
            {
                var rail = V(s*4.18f,1.84f,0);
                m.Housing(rail,V(.65f,1.34f,7.22f),.19f,.104f,Steel);
                foreach (int e in Signs)
                {
                    m.Box(s*3.84f,1.84f+e*.54f,0,.169f,.19f,7.08f,Ocher);
                    m.Housing(V(s*4.118f,1.84f,e*3.57f),V(.74f,1.32f,.37f),.099f,.069f,Ocher);
                }
                if (lod == 2) continue;
                int n = lod == 0 ? 13 : 7;
                for (int i=0;i<n;i++)
                    m.Box(s*3.82f,1.84f,6.46f*i/(n-1)-3.23f,.11f,.97f,.105f,Nickel);
            }
        }

        private static void Pontoon(ValleyMesh m, int lod)
        {
            int n = N(lod,20,12,8);
            foreach (int s in Signs)
            {
                float x = s*2.67f;
                m.Pipe(V(x,2.08f,-3.36f),V(x,2.08f,3.36f),.73f,Navy,n);
                foreach (int end in Signs)
                {
                    m.Pipe(V(x,2.08f,end*3.36f),V(x,2.29f,end*4.27f),.73f,Blue,n,.47f);
                    m.Box(x,2.23f,end*2.18f,1.58f,1.89f,.27f,Ocher);
                    if (lod < 2) m.Box(x,3.35f,end*2.18f,.86f,.41f,.34f,Steel);
                }
            }
            m.Housing(V(0,2.99f,0),V(8.99f,.58f,7.61f),.49f,.082f,Nickel);
            foreach (int e in Signs)
            {
                m.Housing(V(0,2.99f,e*3.886f),V(7.73f,.54f,.81f),.228f,.072f,Blue);
                m.Box(0,3.258f,e*4.063f,6.99f,.06f,.208f,Enamel);
            }
            if (lod == 2) return;
            for (int j=-3;j<=3;j++)
                m.Box(j*1.13f,3.34f,0,.104f,.127f,6.72f,Steel);
            if (lod == 0)
                for (int i=-6;i<=6;i++)
                    m.Box(0,2.64f,i*.481f,8.76f,.128f,.112f,Steel);
        }

        // CU-U02. A raked one-piece windshield narrows at both gaskets.
        // Its frame continues around the back to close the pilot cabin.
        private static void Windscreen(ValleyMesh m, int lod, bool glass)
        {
            int nu=N(lod,20,12,8), nv=N(lod,10,6,4);
            float Edge(float v) => .78f + .34f*Mathf.Sin(Pi*v) + .067f*v;
            Vector3 At(float angle, float v, float relief = 0)
            {
                float s = Mathf.Sin(angle), c = Mathf.Cos(angle);
                float tilt = v*v;
                return V(s*(1+.39f*c*c)*(1.105f-.225f*tilt+relief),1.22f+v*1.54f,
                    1.72f-.56f*tilt+c*(1+.39f*s*s)*(1.685f-.565f*tilt+relief));
            }
            if (glass)
            {
                Patch(m,nu,nv,(u,v)=>At(Edge(v)*(2*u-1),v),Guide);
                return;
            }
            Patch(m,nu+4,nv,(u,v)=>At(Mathf.Lerp(Edge(v),2*Pi-Edge(v),u),v),Ivory);
            foreach (int s in Signs)
            {
                Patch(m,1,nv,(u,v)=>At(s*(Edge(v)+.032f*u),v,.012f),Steel,s<0);
                // The paired service covers follow the cockpit roll and
                // provide a visible transition into the wing housings.
                Patch(m,nu/2,nv,(u,v)=>At(s*(1.39f+.92f*u),.064f+v*.84f,.024f),Pearl,s<0);
                if (lod == 2) continue;
                Patch(m,nu/2,nv,(u,v)=>At(s*(1.43f+.76f*u),.32f+v*.54f,.049f),Navy,s<0);
                Patch(m,nu/2,1,(u,v)=>At(s*(1.55f+.42f*u),.207f+.027f*v,.047f),Steel,s<0);
            }
        }

        // A single tapered cockpit canopy leads a narrow spine.
        // Both roofs fold along that spine before the beds can roll outward.
        private static void Ambulance(ValleyMesh m, int lod, bool glass)
        {
            int n = N(lod,28,16,10);
            var rim = V(0,1.22f,1.72f); var top = V(0,2.76f,1.16f);
            Windscreen(m,lod,glass);
            if (glass) return;
            m.Housing(V(0,.61f,1.61f),V(1.66f,.55f,3.52f),.43f,.081f,Seal);
            Loft(m,n,V(0,.44f,1.75f),V(0,.92f,1.69f),.88f,1.73f,1.012f,1.82f,Pearl,true);
            Loft(m,n,V(0,.92f,1.69f),V(0,1.07f,1.69f),1.27f,1.851f,1.29f,1.85f,Steel,true);
            Loft(m,n,V(0,1.07f,1.69f),rim,1.29f,1.85f,1.12f,1.7f,Ivory,false,true);
            Loft(m,n,top,V(0,3.02f,1.02f),.91f,1.15f,.86f,1.06f,Ivory,true);
            Loft(m,n,V(0,3.02f,1.02f),V(0,3.125f,.96f),.86f,1.06f,.55f,.89f,Pearl,false,true);
            // Bulkhead, instrumentation and empty operator chair are seen
            // through the wrapped nose. A thin light follows the bumper.
            m.Housing(V(0,1.92f,.46f),V(1.7f,1.72f,.72f),.25f,.12f,Pearl);
            m.Housing(V(0,1.43f,2.58f),V(1.37f,.41f,.63f),.19f,.056f,Steel);
            m.Housing(V(0,1.46f,1.47f),V(.68f,.36f,.79f),.172f,.062f,Navy);
            m.Housing(V(0,1.95f,1.19f),V(.65f,.93f,.23f),.091f,.048f,Seal);
            m.Housing(V(0,2.8f,-1.36f),V(1.65f,.62f,4.19f),.36f,.14f,Ivory);
            m.Housing(V(0,1.7f,-.143f),V(1.53f,2.52f,.5f),.19f,.092f,Lapis);
            m.Housing(V(0,1.69f,-3.33f),V(1.63f,2.47f,.39f),.16f,.083f,Pearl);
            m.Box(0,1.44f,-3.534f,1.14f,.83f,.048f,Lapis);
            m.Box(0,1.44f,-3.562f,.22f,.67f,.047f,Enamel);
            m.Box(0,1.44f,-3.569f,.72f,.205f,.048f,Enamel);
            m.Box(0,3.107f,-1.51f,.53f,.045f,2.21f,Seal);
            foreach (int s in Signs)
            {
                // The narrow central keel has no deck across the back half.
                // Folded and deployed cots stand on their own four casters.
                m.Box(s*.89f,.65f,-3.24f,.91f,.47f,.51f,Steel);
                m.Box(s*1.09f,.724f,3.12f,.43f,.38f,.451f,Pearl);
                m.Pipe(V(s*WardHinge,WardTop,-3.24f),V(s*WardHinge,WardTop,-.19f),.099f,Steel,N(lod,14,8,6));
                m.Beam(V(s*.055f,.988f,3.55f),V(s*.611f,.988f,3.465f),.056f,.082f,Amber);
                if (lod == 2) continue;
                m.Pipe(V(s*.86f,1.21f,.72f),V(s*.766f,2.82f,.77f),.091f,Ivory,9);
                m.Box(s*.462f,1.67f,2.534f,.27f,.059f,.25f,Cool);
                for (int i=-1;i<=1;i++)
                {
                    float z = WardFront + i*WardPitch;
                    m.Pipe(V(s*.72f,.438f,z),V(s*1.025f,.438f,z),.145f,Steel,8);
                }
            }
            if (lod == 0)
            {
                for (int i=-6;i<=6;i++)
                    m.Box(0,3.133f,-1.51f+i*.15f,.51f,.028f,.038f,Nickel);
                m.Pipe(V(-.36f,1.86f,2.04f),V(.36f,1.86f,2.04f),.038f,Seal,8);
                m.Pipe(V(0,1.86f,2.04f),V(0,1.56f,2.36f),.05f,Steel,8);
            }
        }

        private static void Awning(ValleyMesh m, int lod)
        {
            Vector3 Roof(float u, float v, float h)
            {
                float edge = 2*v-1;
                return V(1.39f*u*(1-.068f*edge*edge),
                    .305f*Mathf.Sin(u*Pi)-.208f*u*u+.111f*h,
                    1.48f*edge*(1-.074f*u*u));
            }
            int n=N(lod,12,7,4), d=N(lod,8,4,2);
            Patch(m,n,d,(u,v)=>Roof(u,v,0),Ash);
            Patch(m,n,d,(u,v)=>Roof(u,v,1),Ivory,true);
            foreach (int s in Signs)
            {
                float end = s > 0 ? 1 : 0;
                Patch(m,n,1,(u,v)=>Roof(u,end,v),Pearl,s < 0);
                Patch(m,1,d,(u,v)=>Roof(end,v,u),Pearl,s < 0);
                if (lod == 2) continue;
                float at = s*.94f;
                var joint = V(0,0,at);
                m.Pipe(joint-V(0,0,.19f),joint+V(0,0,.19f),.139f,Nickel,10);
                m.Beam(joint,Roof(.46f,.5f+.305f*s,0),.122f,.114f,Steel);
                m.Beam(Roof(.23f,.5f+.4f*s,-.25f),Roof(.62f,.5f+.4f*s,-.21f),.097f,.061f,Amber);
            }
            if (lod == 0)
                Patch(m,n,1,(u,v)=>Roof(u,.494f+.011f*v,1.04f),Stitch,true);
        }

        private static void Divider(ValleyMesh m, int lod)
        {
            m.Housing(V(0,1.54f,0),V(4.21f,2.1f,.128f),.046f,.025f,Lapis);
            foreach (int s in Signs)
            {
                m.Box(s*2.1f,1.44f,0,.092f,2.27f,.19f,Nickel);
                m.Box(s*2.1f,2.4f,.095f,.11f,.28f,.033f,Amber);
            }
            if (lod == 2) return;
            int count = N(lod,12,6,3);
            for (int i=0;i<count;i++)
                m.Box(0,.56f+1.93f*i/(count-1),0,4.16f,.043f,.167f,Navy);
        }

        // CU-U13. The two closing jaws stand between, and independently
        // of, the four grounded walking assemblies. No target is baked in.
        private static void Restraint(ValleyMesh m, int lod, bool glass)
        {
            var roof = new Vault(0,1.49f,0,3.087f,.651f,.468f,.227f,3.43f,.096f,
                shoulder:-.125f, rake:.175f, inset:true);
            roof.Form(m,lod,glass,4,Blue);
            if (glass)
            {
                foreach (int s in Signs)
                    Patch(m,N(lod,10,6,4),N(lod,6,4,2),
                        (u,v)=>roof.At(s*Mathf.Lerp(.096f,.77f,u),-.093f,v*2-1),Guide,s < 0);
                return;
            }
            foreach (int s in Signs)
            {
                Inlet(m,roof,lod,s*.36f,.074f,.36f,5);
                foreach (int e in Signs)
                {
                    // The two cross-slides carry a longitudinal spindle. Its
                    // ends return over the rim where the stroke stays visible.
                    m.Housing(V(s*JawX,1.758f,e*JawRail),V(.81f,.226f,.228f),.065f,.047f,Seal);
                    m.Pipe(V(s*.272f,JawY,e*JawRail),V(s*1.03f,JawY,e*JawRail),.086f,Nickel,N(lod,12,8,6));
                    var centre = V(s*1.255f,1.534f,e*1.212f);
                    m.Housing(centre,V(.589f,.37f,1.036f),.162f,.073f,Pearl);
                    m.Box(s*1.255f,1.495f,e*1.736f,.311f,.073f,.046f,Amber);
                    m.Pipe(centre-Up(.32f),centre,.154f,Nickel,N(lod,16,8,6));
                    if (lod == 2) continue;
                    m.Pipe(centre-Up(.16f),centre-Up(.109f),.204f,Brass,10);
                    var pin = centre+V(s*.22f,.014f,0);
                    m.Pipe(pin,pin+Vector3.right*(s*.101f),.154f,Steel,10);
                    m.Pipe(pin,pin+Vector3.right*(s*.112f),.093f,Nickel,10);
                    var a=roof.At(.31f*s,-.12f,.87f*e);
                    var b=roof.At(.044f*s,-.12f,.87f*e);
                    m.Beam(a,b,.095f,.049f,Cool);
                }
            }
        }

        private static void Strider(ValleyMesh m, int lod)
        {
            int n=N(lod,18,10,8);
            m.Housing(Up(.087f),V(.666f,.174f,1.149f),.204f,.04f,Rubber);
            Loft(m,n,Up(.141f),Up(.342f),.325f,.557f,.254f,.359f,Tread,true,true);
            m.Pipe(Up(.29f),Up(.725f),.204f,Steel,n);
            Loft(m,n,Up(.483f),Up(.716f),.241f,.286f,.286f,.356f,Pearl,true);
            Loft(m,n,Up(.716f),Up(1.19f),.286f,.356f,.252f,.316f,Ivory);
            Loft(m,n,Up(1.19f),Up(1.31f),.252f,.316f,.224f,.27f,Pearl,false,true);
            if (lod == 2) return;
            m.Pipe(V(-.251f,.351f,0),V(.251f,.351f,0),.116f,Nickel,10);
            foreach (int s in Signs)
            {
                m.Box(s*.285f,.816f,0,.032f,.196f,.087f,Amber);
                if (lod == 0)
                    for (int j=-3;j<=3;j++)
                        m.Box(s*.321f,.06f,j*.1f,.031f,.118f,.062f,Seal);
            }
        }

        private static void Jaw(ValleyMesh m, int lod)
        {
            // A rolled shell thickens at the elbow and hooks back inwards
            // below it. The inboard rubber liner follows the gripping face.
            int n = N(lod,20,12,8);
            var pin=Vector3.zero;
            var neck=V(.073f,-.253f,0); var elbow=V(.158f,-.638f,0);
            var heel=V(.078f,-1.04f,0); var tip=V(-.14f,-1.353f,0);
            // One rigid jaw from the lined lower hook to both exposed drive
            // heads. Each blue shoe follows the same carriage and spindle.
            m.Pipe(V(0,0,-JawHead),V(0,0,JawHead),.082f,Steel,N(lod,12,8,6));
            foreach (int e in Signs)
            {
                float z = e*JawHead;
                m.Box(0,0,e*JawRail,.23f,.219f,.213f,Brass);
                Loft(m,n/2,V(0,-.107f,z),V(0,.327f,z),.112f,.128f,.147f,.176f,Steel,true);
                Loft(m,n,V(-.028f,.221f,z),V(-.109f,.508f,z),.199f,.208f,.231f,.24f,Blue,true,true);
                m.Box(-.31f,.398f,z,.103f,.237f,.327f,Seal);
                m.Box(-.175f,.507f,z,.098f,.041f,.349f,Amber);
                if (lod < 2)
                {
                    var cap = V(0,.044f,z);
                    m.Pipe(cap,cap+Vector3.forward*(e*.159f),.098f,Nickel,n/2);
                    m.Pipe(cap+Vector3.forward*(e*.153f),cap+Vector3.forward*(e*.18f),.061f,Brass,n/2);
                }
            }
            m.Pipe(pin,neck,.119f,Steel,n);
            Loft(m,n,elbow,neck,.218f,.491f,.153f,.354f,Ivory,false,true);
            Loft(m,n,heel,elbow,.189f,.418f,.218f,.491f,Pearl);
            Loft(m,n,tip,heel,.118f,.316f,.189f,.418f,Ivory);
            Loft(m,n,tip-V(.044f,.078f,0),tip,.064f,.217f,.118f,.316f,Nickel,true);
            var pad = Vector3.left*.19f;
            Loft(m,n,heel+pad,elbow+pad,.098f,.351f,.103f,.412f,Navy);
            Loft(m,n,tip+pad*.62f,heel+pad,.066f,.225f,.098f,.351f,Blue,true);
            Loft(m,n,elbow+pad,neck+pad*.74f,.103f,.412f,.049f,.315f,Lapis,false,true);
            if (lod == 2) return;
            m.Box(.366f,-.637f,0,.052f,.14f,.31f,Amber);
            foreach (int s in Signs)
            {
                m.Box(.157f,-.64f,s*.49f,.059f,.128f,.028f,Brass);
                if (lod == 0)
                    for (int k=0;k<4;k++)
                    {
                        var a = Vector3.Lerp(elbow,heel,.12f+.22f*k);
                        a += Vector3.left*.29f;
                        m.Pipe(a,a+Vector3.forward*(s*.242f),.019f,Tread,6);
                    }
            }
        }
    }
}
#endif
