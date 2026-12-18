#if UNITY_EDITOR
#nullable enable
using System;
using UnityEngine;

namespace Crossing
{
    // One-time source beside ValleyMesh in the editor's player assembly.
    // Only the saved meshes, socket transforms and linked prefabs ship.
    // Local zero is the centre between the two WalkerMesh strap clips.
    public static class RidgeCombatGeometry
    {
        private const string PatrolCU = "CombatPatrolCU", PatrolFS = "CombatPatrolFS";
        private const string HeavyCU = "CombatHeavyCU", HeavyFS = "CombatHeavyFS";
        private const string MantleCU = "CombatMantleCU", MantleFS = "CombatMantleFS";
        public static readonly string[] Keys = { PatrolCU, PatrolFS, HeavyCU, HeavyFS, MantleCU, MantleFS };

        // ValleyMesh converts sRGB to linear once. No paving or concrete alpha.
        private const uint Shadow = 0x14191f, Boot = 0x212830, Steel = 0x4a535d, Alloy = 0x91999f;
        private const uint Enamel = 0xdce1e2, Pearl = 0xf2f2e9, Rim = 0xb9c4ce;
        private const uint Cobalt = 0x124291, Glint = 0x172168c3;
        private const uint Basalt = 0x353534, Ash = 0x565451, Stone = 0xb2a28e;
        private const uint Copper = 0xa46832, Bronze = 0x89572e, Foil = 0xe4a841;
        private const uint Gold = 0xf3be58, Amber = 0x9affb652, Warm = 0x5bfad08c;
        private const float Seat = .223f, Turn = Mathf.PI * 2;
        private static readonly Vector3 GuardTube = new(0, .425f, .648f);
        private static readonly Vector3 GuardRail = new(0, .354f, .623f);
        private static readonly Vector3 HeavyTube = new(0, .346f, .795f);
        private static readonly Vector3 CustodianTube = new(.058f, .353f, .795f);
        private static readonly Vector3 Magazine = new(0, .313f, -.079f);

        public static (string name, Vector3 point)[] Sockets(string key) => key switch
        {
            PatrolCU => new[] { ("Muzzle", GuardTube) },
            PatrolFS => new[] { ("Muzzle", GuardRail) },
            HeavyFS => new[] { ("Muzzle", HeavyTube), ("Magazine", Magazine) },
            HeavyCU => new[] { ("Muzzle", CustodianTube), ("PortB", Mirror(CustodianTube)),
                              ("Magazine", Magazine) },
            MantleCU or MantleFS => Array.Empty<(string, Vector3)>(),
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };

        public static Mesh Take(string key,int lod)
        {
            if ((uint)lod > 2) throw new ArgumentOutOfRangeException(nameof(lod));
            var m = new ValleyMesh();
            switch (key)
            {
                case PatrolCU: Cordon(m,lod); break;
                case PatrolFS: Leaves(m,lod); break;
                case HeavyCU: CustodianHeavy(m,lod); break;
                case HeavyFS: FarShoreSingle(m,lod); break;
                case MantleCU: CustodianMantle(m,lod); break;
                case MantleFS: FarShoreMantle(m,lod); break;
                default: throw new ArgumentOutOfRangeException(nameof(key));
            }
            return m.Bake(key + "_LOD" + lod,true);
        }

        private static Vector3 V(float x,float y,float z) => new(x,y,z);
        private static Vector3 Y(float h) => new(0,h,0);
        private static Vector3 Mirror(Vector3 p) => new(-p.x,p.y,p.z);
        private static Vector3 Rad(float angle) => ValleyMesh.Radial(angle);
        private static Vector3 At(Vector3 origin,float z) => new(origin.x,origin.y,z);

        // The base itself is rotationally symmetric. Patrol carries its race
        // on its own mesh. Heavy's race is fixed to two forward armour rails.
        private static void Bearing(ValleyMesh m,int lod,bool cu)
        {
            uint edge = cu ? Rim : Copper;
            if (lod == 2)
            {
                if(cu) m.Pipe(Y(-.0245f),Y(Seat),.18f,Steel,6,.861f);
                else m.Box(0,(Seat-.025f)*.5f,0,.336f,Seat+.025f,.246f,Steel);
                return;
            }
            bool near = lod == 0;
            int n = near ? 24 : 8;
            // Contact at x=±.154 y=0 on the clips. Small centre boss also
            // reaches the stripe on the articulated medium representation.
            m.Pipe(Y(-.0245f),Y(.002f),.067f,Boot,near ? 12 : 6);
            m.Pipe(Y(0),Y(.037f),.186f,Steel,n,.97f);
            m.Pipe(Y(.036f),Y(.195f),.153f,Boot,n,.77f);
            m.Pipe(Y(.178f),Y(Seat),.154f,edge,n,1.14f);
            if (!near) return;
            m.Arc(Y(.029f),.178f,.189f,.015f,edge,0,Turn,24);
            m.Drum(Y(.148f),.13f,.131f,.009f,Alloy,20);
            for(int i=0;i<8;i++)
            {
                var a = Rad(Turn*i/8);
                m.Beam(.158f*a+Y(.034f),.131f*a+Y(.161f),.017f,.023f,edge);
                m.Pipe(.162f*a+Y(.037f),.162f*a+Y(.044f),.011f,Boot,6);
            }
        }

        // A rail or fairing has a lower return, hard shoulder and a raked
        // upper face. Follow the changing section along Z. This preserves
        // the plan taper and overhang that a stack of square housings lost.
        private readonly struct Section
        {
            internal readonly float X, Z, Width, Low, High;
            internal Section(float z,float x,float halfWidth,float low,float high)
            {
                X=x; Z=z; Width=halfWidth; Low=low; High=high;
            }

            internal Vector3 Point(int i,bool distant)
            {
                float h=High-Low;
                float bevel=distant ? 0 : Mathf.Min(.21f*Width,.18f*h);
                float upper=Mathf.Min(.39f*Width,.36f*h);
                return i switch
                {
                    0 => V(X+Width-bevel,Low,Z),
                    1 => V(X+Width,Low+bevel,Z),
                    2 => V(X+Width,High-upper,Z),
                    3 => V(X+Width-upper,High,Z),
                    4 => V(X-Width+upper,High,Z),
                    5 => V(X-Width,High-upper,Z),
                    6 => V(X-Width,Low+bevel,Z),
                    _ => V(X-Width+bevel,Low,Z)
                };
            }
        }

        private static void Fairing(ValleyMesh m,int lod,uint paint,params Section[] stations)
        {
            // At survey distance omit just the two lower bevels.
            bool far=lod==2;
            int count=far ? 6 : 8;
            Vector3 P(int k,int i) => stations[k].Point(far ? i+1 : i,far);
            for(int i=0;i<count;i++)
            {
                int j=(i+1)%count;
                uint colour=i==(far ? 5 : 7) ? Steel :
                    (i==(far ? 1 : 2) || i==(far ? 3 : 4)) && paint==Enamel ? Pearl : paint;
                // ValleySurface uses metric UV0 distances to reveal worn
                // edges. Keep stations inside one panel free of fake seams.
                Color srgb=new Color32((byte)(colour>>16),(byte)(colour>>8),(byte)colour,(byte)(colour>>24));
                Color32 tint=srgb.linear;
                for(int k=1;k<stations.Length;k++)
                {
                    var a=P(k-1,i); var b=P(k-1,j); var c=P(k,j); var d=P(k,i);
                    Vector3 normal=Vector3.Cross(c-a,d-b).normalized;
                    float u=(b-a).magnitude, v=(c-d).magnitude;
                    float left=(d-a).magnitude, right=(c-b).magnitude;
                    float tail=k==1 ? 0 : 1, tip=k==stations.Length-1 ? 0 : 1;
                    int first=m.Add(a,normal,tint,new Vector4(0,tail,u,left+tip));
                    m.Add(b,normal,tint,new Vector4(u,tail,0,right+tip));
                    m.Add(c,normal,tint,new Vector4(v,right+tail,0,tip));
                    m.Add(d,normal,tint,new Vector4(0,left+tail,v,tip));
                    m.Face(first,first+1,first+2,first+3);
                }
            }
            int last=stations.Length-1;
            for(int i=1;i<count-1;i++)
            {
                m.Triangle(P(0,0),P(0,i+1),P(0,i),paint);
                m.Triangle(P(last,0),P(last,i),P(last,i+1),paint);
            }
        }

        // CU-U09's angled shoulders face the drive direction independently
        // of the azimuth head. A black beam bridges the open waist of each
        // pair. The continuous blue cut and the chin lamp identify the front.
        private static void CustodianMantle(ValleyMesh m,int lod)
        {
            Bearing(m,lod,true);
            for(int side=-1;side<=1;side+=2)
            {
                float x=.351f*side;
                m.Beam(V(.103f*side,.114f,0),V(x,.125f,.054f),.11f,.048f,Steel);
                m.Beam(V(.31f*side,.115f,-.163f),V(.358f*side,.126f,.308f),.085f,.044f,Boot);
                Fairing(m,lod,Enamel,
                    new Section(-.213f,.305f*side,.048f,.128f,.163f),
                    new Section(-.127f,.327f*side,.091f,.093f,.213f),
                    new Section(.033f,.339f*side,.075f,.103f,.186f));
                Fairing(m,lod,Enamel,
                    new Section(.066f,.338f*side,.071f,.106f,.177f),
                    new Section(.206f,x,.095f,.092f,.211f),
                    new Section(.357f,.354f*side,.061f,.114f,.169f));
                m.Beam(V(.347f*side,.206f,.212f),V(.354f*side,.163f,.353f),.083f,.013f,Cobalt);
                if(lod==2) continue;
                m.Box(.354f*side,.14f,.359f,.098f,.036f,.011f,Shadow);
                m.Box(.354f*side,.142f,.366f,.077f,.013f,.004f,Amber);
                // Exposed cross-pin under the break between the two plates.
                Vector3 pin=V(.338f*side,.127f,.05f);
                Vector3 axis=Vector3.right*side;
                m.Pipe(pin-.04f*axis,pin+.052f*axis,.026f,Alloy,lod==0 ? 12 : 6);
                if(lod!=0) continue;
                m.Pipe(pin+.051f*axis,pin+.061f*axis,.017f,Steel,12);
                m.Pipe(pin+.061f*axis,pin+.064f*axis,.009f,Bronze,8);
                for(int slot=0;slot<3;slot++)
                {
                    float z=-.106f+slot*.027f;
                    float y=.213f-(z+.127f)*.169f;
                    m.Beam(V(.303f*side,y,z),V(.352f*side,y-.002f,z+.009f),.011f,.007f,Steel);
                }
                for(int i=0;i<2;i++)
                {
                    var p=V((i==0 ? .405f : .433f)*side,.144f,i==0 ? -.107f : .199f);
                    m.Pipe(p,p+.017f*axis,.012f,Alloy,10);
                    m.Pipe(p+.017f*axis,p+.02f*axis,.006f,Boot,6);
                }
                m.Beam(V(.158f*side,.119f,-.038f),V(.296f*side,.126f,-.142f),.026f,.027f,Rim);
                m.Beam(V(.36f*side,.210f,.211f),V(.367f*side,.169f,.35f),.009f,.006f,Glint);
            }
        }

        // Armour belongs to the hull. The scratched tips point forward even
        // when a gun behind the crew causes a 180 degree traverse.
        private static void FarShoreMantle(ValleyMesh m,int lod)
        {
            Bearing(m,lod,false);
            const uint shell = Basalt, trim = Copper;
            for(int side=-1;side<=1;side+=2)
            {
                if(lod==2)
                {
                    m.Box(.279f*side,.14f,.052f,.244f,.116f,.52f,shell);
                    m.Box(.303f*side,.152f,.323f,.153f,.079f,.049f,trim);
                    continue;
                }
                bool near = lod==0;
                m.Beam(V(.121f*side,.083f,0),V(.36f*side,.117f,.046f),.121f,.055f,Steel);
                m.Beam(V(.313f*side,.119f,-.176f),V(.35f*side,.119f,.317f),.111f,.068f,Boot);
                // Overlapping black scales, shorter in the rear. Keep a
                // physical vent between the forward pairs.
                for(int i=0;i<3;i++)
                {
                    var centre=V(side*(.322f+i*.016f),.147f,.078f+i*.184f-.184f);
                    m.Housing(centre,V(.182f,.102f,.178f),.03f,.013f,i==1 ? Ash : Basalt,side*4);
                    m.Box(centre.x,.194f,centre.z-.048f,.128f,.012f,.014f,Copper,side*4);
                }
                m.Box(.355f*side,.144f,.356f,.124f,.029f,.021f,Foil);
                if(!near) continue;
                for(int i=0;i<3;i++)
                {
                    var x=side*(.395f+i*.015f);
                    float z=-.126f+i*.154f;
                    m.Pipe(V(x-side*.027f,.138f,z),V(x+side*.022f,.138f,z),.0125f,Alloy,10);
                    m.Pipe(V(x+side*.021f,.138f,z),V(x+side*.026f,.138f,z),.007f,Shadow,6);
                }
                m.Beam(V(.157f*side,.121f,-.047f),V(.295f*side,.13f,-.139f),.023f,.021f,trim);
                m.Box(.351f*side,.127f,.37f,.07f,.011f,.006f,Warm);
            }
        }

        // A recessed bore with a lip and dark inner wall. The actual opening
        // is also the exported transform, including through every LOD change.
        private static void Bore(ValleyMesh m,int lod,Vector3 end,float from,float radius,uint edge)
        {
            if(lod==2)
            {
                m.Box(end.x,end.y,(from+end.z)*.5f,2*radius,2*radius,end.z-from,Steel);
                return;
            }
            bool near=lod==0;
            int n=near ? 16 : 8;
            float seat=end.z-.066f;
            m.Pipe(At(end,from),At(end,seat),radius,Steel,n,.92f);
            m.Pipe(At(end,seat-.014f),At(end,seat+.003f),radius*1.15f,edge,n);
            m.Pipe(At(end,seat+.003f),end,radius*1.055f,Steel,n,1,false);
            Vector3 Inner(int i,float amount)
            {
                float theta=Turn*i/n;
                return V(Mathf.Cos(theta)*amount,Mathf.Sin(theta)*amount,0);
            }
            for(int i=0;i<n;i++)
            {
                var a=Inner(i,radius*.70f);
                var b=Inner(i+1,radius*.70f);
                var c=Inner(i+1,radius*1.055f);
                var d=Inner(i,radius*1.055f);
                m.Quad(end+a,end+d,end+c,end+b,edge);
                m.Quad(end+b, end+b-Vector3.forward*.06f, end+a-Vector3.forward*.06f, end+a, Shadow);
            }
            m.Pipe(At(end,end.z-.061f),At(end,end.z-.059f),radius*.73f,Shadow,n);
            if(!near) return;
            for(int i=0;i<3;i++)
            {
                float z=from+.035f+i*.019f;
                m.Pipe(At(end,z),At(end,z+.008f),radius*1.12f,i==0 ? edge : Boot,14);
            }
        }

        // CU-U08 and CU-Y06. A raked apron rolls under the cobalt transom.
        // Keep the two exposed hinge gaps, the open rear and dark interior
        // visible at command distance. The pale roof is one folded rim.
        private static void Cordon(ValleyMesh m,int lod)
        {
            Bearing(m,lod,true);
            bool near=lod==0, far=lod==2;
            var centre=V(0,0,-.118f);
            const float pitch=1.184f, half=.553f;
            const float crown=.368f;
            int n=near ? 10 : far ? 2 : 4;
            for(int leaf=-1;leaf<=1;leaf++)
            {
                float start=Mathf.PI*.5f+leaf*pitch-half;
                // Panels taper towards the two free tips. Each section is
                // closed at both hinges, with no back-facing duplicate faces.
                Vector3 Edge(int i,int band)
                {
                    float u=(float)i/n;
                    float taper=leaf==0 ? 0 : (leaf>0 ? u : 1-u);
                    Vector3 radial=Rad(start+2*half*u);
                    (float r,float h)=band switch
                    {
                        0 => (.330f,.223f),
                        1 => (.379f,.240f),
                        2 => (.411f,.302f),
                        3 => (.389f,.356f),
                        4 => (.379f,crown),
                        5 => (.343f,.351f),
                        _ => (.331f,.302f)
                    };
                    return centre + radial*(r-.024f*taper) + Y(h+.014f*taper);
                }
                // From below the leading edge, up the front and down the back.
                int count=far ? 4 : 7;
                int Band(int j) => far ? (j==0 ? 0 : j==1 ? 2 : j==2 ? 3 : 5) : j;
                for(int j=0;j<count;j++)
                {
                    int a=Band(j), b=Band((j+1)%count);
                    uint paint=a switch
                    {
                        0 => far ? Enamel : Rim, 1 => Enamel, 2 => Cobalt,
                        3 => Pearl, 4 => Rim, 5 => Glint, _ => Enamel
                    };
                    for(int i=0;i<n;i++)
                        m.Quad(Edge(i,a),Edge(i,b),Edge(i+1,b),Edge(i+1,a),paint);
                }
                for(int j=1;j<count-1;j++)
                {
                    m.Triangle(Edge(0,0),Edge(0,Band(j+1)),Edge(0,Band(j)),Rim);
                    m.Triangle(Edge(n,0),Edge(n,Band(j)),Edge(n,Band(j+1)),Rim);
                }
                if(!near) continue;
                for(int i=0;i<n;i++)
                {
                    // Return lip at the sill. The outward offset follows the
                    // cut so the cold glint never floats over the free ends.
                    var a=Edge(i,2);
                    var b=Edge(i+1,2);
                    m.Quad(a-Y(.003f),a+Y(.004f),b+Y(.004f),b-Y(.003f),Glint);
                }
            }
            for(int side=-1;side<=1;side+=2)
            {
                var axis=centre+Rad(Mathf.PI*.5f+side*pitch*.5f)*.375f;
                m.Beam(V(-side*.098f,.269f,.036f),axis+Y(.283f),.046f,.052f,Steel);
                if(far) continue;
                m.Pipe(axis+Y(.228f),axis+Y(.366f),.019f,Alloy,near ? 12 : 6);
                if(!near) continue;
                foreach(float h in new[]{.25f,.331f})
                    m.Pipe(axis+Y(h),axis+Y(h+.018f),.026f,Rim,12);
                m.Pipe(axis+Y(.366f),axis+Y(.372f),.012f,Bronze,10);
                var tip=centre+Rad(Mathf.PI*.5f+side*(pitch+half))*.332f;
                m.Beam(V(-side*.105f,.274f,-.059f),tip+Y(.286f),.022f,.028f,Steel);
            }

            // Raised cheek lines meet a much narrower head above the rim.
            Fairing(m,lod,Enamel,
                new Section(-.174f,0,.089f,.251f,.351f),
                new Section(-.083f,0,.133f,Seat,.414f),
                new Section(.017f,0,.157f,Seat,.487f),
                new Section(.141f,0,.098f,.273f,.472f));
            Fairing(m,lod,Steel,
                new Section(.053f,0,.101f,.372f,.475f),
                new Section(.313f,0,.066f,.398f,.464f));
            m.Beam(V(0,.477f,.128f),V(0,.462f,.307f),.097f,.013f,Cobalt);
            if(far)
            {
                m.Pipe(At(GuardTube,.285f),GuardTube,.041f,Steel,6,.86f,false);
                m.Pipe(At(GuardTube,.614f),At(GuardTube,.619f),.035f,Shadow,6);
                return;
            }
            Bore(m,lod,GuardTube,.281f,.036f,Alloy);
            m.Pipe(At(GuardTube,.317f),At(GuardTube,.418f),.053f,Enamel,near ? 14 : 7,.80f);
            m.Beam(V(0,.483f,.015f),V(0,.401f,-.099f),.103f,.016f,Cobalt);
            if(!near) return;
            m.Pipe(At(GuardTube,.421f),At(GuardTube,.432f),.043f,Cobalt,14);
            for(int i=0;i<3;i++)
            {
                float z=-.084f+.028f*i;
                m.Box(0,.42f+.020f*i,z,.087f,.011f,.012f,Rim);
            }
        }

        // FS-U03 and the Far Shore plate. Each shield leaf has a proper
        // hinge, central ridge and two folded facets falling to a brass lip.
        // A short rail and a clear forward sector distinguish this from a fan.
        private static void Leaves(ValleyMesh m,int lod)
        {
            Bearing(m,lod,false);
            if(lod==2)
            {
                m.Drum(Y(.263f),.344f,.198f,.08f,Stone,8);
                m.Drum(Y(.312f),.15f,.124f,.029f,Foil,6);
                m.Box(0,.354f,.25f,.101f,.099f,.746f,Basalt);
                return;
            }
            bool near=lod==0;
            int facets=near ? 18 : 8;
            m.Pipe(Y(.223f),Y(.359f),.135f,Basalt,facets,.79f);
            m.Pipe(Y(.331f),Y(.379f),.117f,Copper,facets,.81f);
            m.Pipe(Y(.378f),Y(.39f),.077f,Gold,facets,.9f);
            m.Housing(V(0,.353f,.173f),V(.149f,.113f,.359f),.022f,.014f,Basalt);
            m.Box(0,.354f,.43f,.074f,.061f,.36f,Steel);
            for(int i=-1;i<=1;i+=2)
            {
                m.Box(.044f*i,.354f,.451f,.018f,.078f,.344f,Basalt);
                m.Box(.044f*i,.395f,.444f,.018f,.006f,.316f,Copper);
            }
            m.Box(0,.354f,.612f,.072f,.052f,.007f,Shadow);
            for(int i=0;i<8;i++)
            {
                // Leave a notch for the rail. Opposite pairs have different
                // lap heights, so no coincident leaf edges fight at distance.
                float a=Mathf.PI*.5f+(i+1)*Turn/9;
                var f=Rad(a);
                var r=Rad(a+Mathf.PI*.5f);
                float lift=(i%2)*.019f;
                Vector3 P(float radial,float width,float height)
                    => f*radial+r*width+Y(height+lift);
                var hinge=P(.107f,0,.298f);
                var a0=P(.139f,-.04f,.297f);
                var b0=P(.139f,.04f,.297f);
                var a1=P(.286f,-.104f,.261f);
                var b1=P(.286f,.104f,.261f);
                var tip=P(.371f,0,.242f);
                var spine=P(.295f,0,.284f);
                var tail=P(.128f,0,.313f);
                m.Quad(a0,tail,spine,a1,i%2==0 ? Stone : Ash);
                m.Quad(tail,b0,b1,spine,Stone);
                m.Triangle(spine,tip,a1,Stone);
                m.Triangle(b1,tip,spine,Stone);
                var belly=P(.285f,0,.225f);
                m.Triangle(a1,tip,belly,Gold);
                m.Triangle(belly,tip,b1,Copper);
                m.Quad(a1,belly,hinge,a0,Bronze);
                m.Quad(belly,b1,b0,hinge,Foil);
                m.Triangle(a0,hinge,tail,Copper);
                m.Triangle(tail,hinge,b0,Copper);
                if(!near) continue;
                m.Pipe(hinge-r*.04f,hinge+r*.04f,.022f,Copper,10);
                m.Pipe(hinge,tail,.016f,Foil,8);
                m.Pipe(hinge+Y(.02f),hinge+Y(.027f),.01f,Gold,8);
                m.Beam(P(.144f,0,.311f),spine,.009f,.006f,Rim);
                // Gold accordion tucked below the gap, supported at the hub.
                var edge=P(.086f,.042f,.276f);
                for(int k=0;k<6;k++)
                {
                    Vector3 Fold(int j) => P(.31f,.057f+.0135f*j,.242f+(j%2)*.012f);
                    var left=Fold(k);
                    var right=Fold(k+1);
                    uint tint=k%2==0 ? Gold : Copper;
                    m.Triangle(edge,right,left,tint);
                    m.Triangle(edge,left,right,tint);
                }
            }
            if(!near) return;
            m.Pipe(Y(.39f),Y(.408f),.035f,Bronze,14);
            m.Pipe(Y(.408f),Y(.412f),.022f,Stone,12);
            for(int i=0;i<5;i++)
                m.Box(0,.413f,.099f+.034f*i,.109f,.011f,.013f,Ash);
            for(int side=-1;side<=1;side+=2)
            {
                var p=V(side*.075f,.346f,.221f);
                m.Pipe(p,p+Vector3.right*(side*.023f),.039f,Copper,14);
                m.Pipe(p+Vector3.right*(side*.023f),p+Vector3.right*(side*.029f),.023f,Gold,10);
            }
        }

        // The ring and the loader share a real opening. The copper reel is
        // a separate, owner-visible item. Empty mounts retain the socket floor.
        private static void FarShoreReceiver(ValleyMesh m,int lod)
        {
            bool near=lod==0;
            int n=near ? 24 : 10;
            m.Pipe(Y(Seat),Y(.265f),.162f,Boot,n);
            m.Housing(V(0,.282f,-.062f),V(.465f,.062f,.469f),.077f,.018f,Basalt);
            m.Pipe(Magazine-Y(.008f),Magazine+Y(.001f),.177f,Shadow,n);
            // Ten-sided LOD1 needs a wider lip so its inradius still clears
            // the .51 x .33 m magazine flange at maximum visual capacity.
            float lip = near ? .174f : .180f;
            m.Arc(Magazine+Y(.029f),lip+.003f,.206f,.058f,Bronze,0,Turn,n);
            m.Arc(Magazine+Y(.058f),lip,.202f,.009f,Gold,0,Turn,n);
            if(!near) return;
            m.Arc(Magazine+Y(.022f),.206f,.21f,.01f,Boot,0,Turn,24);
            m.Drum(Magazine+Y(.003f),.092f,.089f,.005f,Steel,20);
            m.Drum(Magazine+Y(.009f),.046f,.042f,.009f,Boot,12);
            for(int i=0;i<10;i++)
            {
                float a=Turn*i/10;
                var radial=Rad(a);
                var socket=Magazine+.19f*radial;
                m.Pipe(socket+Y(.06f),socket+Y(.068f),.008f,Alloy,8);
                m.Pipe(socket+Y(.068f),socket+Y(.07f),.004f,Shadow,6);
                if(i%2==0)
                    m.Box(socket.x+.017f*radial.x,socket.y+.035f,socket.z+.017f*radial.z,
                          .021f,.054f,.034f,Copper,-a*Mathf.Rad2Deg);
            }
        }

        // CU-Y41 and CU-Y46. The coupling floor and transverse axle survive
        // depletion. Only the owner is shown the removable wound cartridge.
        private static void CustodianHeavy(ValleyMesh m,int lod)
        {
            bool near=lod==0, far=lod==2;
            m.Pipe(Y(Seat),Y(.271f),.165f,Boot,near ? 20 : far ? 6 : 9,.94f);
            Fairing(m,lod,Enamel,
                new Section(-.309f,0,.188f,.263f,.306f),
                new Section(-.217f,0,.266f,.246f,Magazine.y),
                new Section(.166f,0,.265f,.25f,Magazine.y),
                new Section(.25f,0,.201f,.276f,.307f));
            m.Box(0,.314f,Magazine.z,.372f,.006f,.416f,Boot);

            Vector3 axis=Magazine+Y(RidgeCombatMount.AxleRise);
            const float pin=RidgeCombatMount.AxleShoulder;
            m.Pipe(axis-Vector3.right*(pin+.045f),axis+Vector3.right*(pin+.045f),
                .026f,Steel,near ? 14 : 6);
            for(int side=-1;side<=1;side+=2)
            {
                var outboard=side*Vector3.right;
                var shoulder=axis+(pin+.025f)*outboard;
                // An open A-frame, with the ends of the pin and bronze
                // bushings visible from either side of the empty saddle.
                for(int leg=-1;leg<=1;leg+=2)
                {
                    var foot=Magazine+(pin+.03f)*outboard+Vector3.forward*(leg*.165f);
                    m.Beam(foot,shoulder,.033f,.046f,Enamel);
                    if(!near) continue;
                    m.Housing(foot+Y(.008f),V(.056f,.027f,.074f),.012f,.006f,Rim);
                    foreach(int sign in new[]{-1,1})
                    {
                        var bolt=foot+Y(.017f)+Vector3.forward*(sign*.025f);
                        m.Pipe(bolt,bolt+Y(.011f),.007f,Steel,6);
                    }
                }
                if(far) continue;
                // Maintain at least .004 m of clearance to the winding.
                m.Pipe(shoulder-.021f*outboard,shoulder+.029f*outboard,.044f,Rim,near ? 18 : 8);
                m.Pipe(shoulder+.027f*outboard,shoulder+.037f*outboard,.029f,Bronze,near ? 16 : 6);
                // The yellow hand rail stays below the exposed pin.
                float x=side*.252f;
                var a=V(x,.39f,-.227f);
                var b=V(x,.39f,.105f);
                m.Pipe(a,b,.009f,Foil,near ? 8 : 4);
                foreach(var point in new[]{a,b})
                    m.Pipe(point-Y(.09f),point,.009f,Foil,near ? 8 : 4);
                if(!near) continue;
                m.Pipe(shoulder+.036f*outboard,shoulder+.043f*outboard,.018f,Boot,10);
                m.Pipe(shoulder+.043f*outboard,shoulder+.047f*outboard,.013f,Gold,8);
                m.Box(x,.283f,-.029f,.036f,.03f,.171f,Cobalt);
                for(int vent=0;vent<5;vent++)
                    m.Box(side*.272f,.283f,-.09f+.03f*vent,.006f,.02f,.013f,Steel);
            }
            // The forward fairing sits below the pin and clears the full
            // flange. Its long sloping top breaks into two amber cheek lights.
            Fairing(m,lod,Enamel,
                new Section(.165f,0,.176f,.274f,.424f),
                new Section(.254f,0,.228f,.255f,.463f),
                new Section(.506f,0,.211f,.253f,.447f),
                new Section(.765f,0,.132f,.297f,.399f));
            m.Beam(V(0,.464f,.251f),V(0,.447f,.501f),.128f,.012f,Cobalt);
            // Keep the split event sockets on one warm aperture. The glass
            // and its black recess end behind both mouths, with clear air
            // between upper and lower returns, even on the survey mesh.
            Vector3 slit=CustodianTube-Vector3.right*CustodianTube.x;
            m.Box(0,slit.y,slit.z-.022f,.221f,.068f,.021f,Shadow);
            m.Box(0,slit.y,slit.z-.009f,.16f,.019f,.006f,Amber);
            m.Beam(V(0,.389f,slit.z-.055f),V(0,.383f,slit.z),.206f,.018f,Pearl);
            m.Beam(V(0,.31f,slit.z-.055f),V(0,.323f,slit.z),.196f,.012f,Rim);
            if(far) return;
            m.Beam(V(0,.267f,.33f),V(0,.31f,.743f),.181f,.028f,Boot);
            for(int side=-1;side<=1;side+=2)
            {
                Vector3 eye=V(.236f*side,.347f,.48f);
                m.Pipe(eye-Vector3.forward*.032f,eye+Vector3.forward*.041f,.049f,Steel,near ? 18 : 8,.896f);
                m.Pipe(eye+Vector3.forward*.04f,eye+Vector3.forward*.051f,.03f,Amber,near ? 16 : 8,.785f);
                // Bright folded plate borders the slot at the two outer ends.
                m.Beam(V(.119f*side,.35f,.753f),V(.11f*side,.351f,slit.z),.027f,.068f,Enamel);
                if(!near) continue;
                m.Pipe(eye+Vector3.forward*.033f,eye+Vector3.forward*.042f,.045f,Bronze,16);
                var head=V(.134f*side,.451f,.46f);
                m.Beam(head,V(.083f*side,.404f,.743f),.019f,.013f,Rim);
                // Inset fasteners are below the crease and above the throat.
                for(int row=0;row<3;row++)
                {
                    float z=.532f+.087f*row;
                    var p=V(side*(.206f-.0265f*row),.34f,z);
                    var d=V(.016f*side,0,.005f);
                    m.Pipe(p-d,p+d*.39f,.009f,Steel,8);
                    m.Pipe(p+d*.38f,p+d*.55f,.005f,Bronze,6);
                }
            }
            if(!near) return;
            for(int i=0;i<4;i++)
            {
                var y=.468f-i*.0033f;
                m.Box(0,y,.301f+i*.052f,.109f,.009f,.009f,Alloy);
            }
            m.Box(0,.37f,slit.z-.012f,.175f,.004f,.004f,Warm);
        }

        // FS-M01, wet-bank heavy. Offset amber lens under the basalt lip,
        // one projecting gun, open dorsal socket and exposed gold fasteners.
        private static void FarShoreSingle(ValleyMesh m,int lod)
        {
            if(lod==2)
            {
                m.Box(0,.285f,-.032f,.531f,.124f,.5f,Basalt);
                m.Drum(Magazine+Y(.052f),.204f,.202f,.035f,Foil,8);
                m.Drum(Magazine+Y(.072f),.154f,.154f,.009f,Shadow,8);
                m.Box(0,.325f,.242f,.334f,.137f,.267f,Ash);
                Bore(m,lod,HeavyTube,.314f,.055f,Alloy);
                return;
            }
            FarShoreReceiver(m,lod);
            bool near=lod==0;
            m.Housing(V(0,.327f,.21f),V(.395f,.174f,.216f),.053f,.024f,Basalt);
            m.Housing(V(0,.406f,.231f),V(.331f,.052f,.249f),.042f,.012f,Ash);
            for(int side=-1;side<=1;side+=2)
            {
                var brace=V(.227f*side,.307f,.036f);
                m.Housing(brace,V(.093f,.127f,.397f),.029f,.019f,Basalt,-side*8);
                var pin=V(.204f*side,.331f,.213f);
                m.Pipe(pin-Vector3.right*(.036f*side),pin+Vector3.right*(.029f*side),.05f,Copper,near ? 14 : 7);
                if(!near) continue;
                m.Pipe(pin+Vector3.right*(.028f*side),pin+Vector3.right*(.037f*side),.034f,Gold,14);
                for(int i=0;i<3;i++)
                {
                    var p=V(side*(.23f-.014f*i),.37f,-.094f+.097f*i);
                    m.Pipe(p-Y(.004f),p+Y(.012f),.009f,Foil,8);
                }
            }
            var eye=V(.116f,.331f,.3f);
            m.Pipe(eye,eye+Vector3.forward*.06f,.049f,Boot,near ? 16 : 8);
            m.Pipe(eye+Vector3.forward*.06f,eye+Vector3.forward*.076f,.037f,Amber,near ? 16 : 7,.78f);
            m.Pipe(At(HeavyTube,.298f),At(HeavyTube,.471f),.073f,Steel,near ? 16 : 8,.81f);
            Bore(m,lod,HeavyTube,.436f,.047f,Alloy);
            if(!near) return;
            m.Pipe(At(HeavyTube,.362f),At(HeavyTube,.382f),.071f,Bronze,18);
            m.Pipe(At(HeavyTube,.418f),At(HeavyTube,.431f),.066f,Copper,18);
            for(int i=0;i<5;i++)
                m.Box(0,.433f,.159f+i*.021f,.114f,.008f,.011f,Shadow);
            for(int side=-1;side<=1;side+=2)
                m.Beam(V(.134f*side,.395f,.277f),V(.105f*side,.369f,.346f),.021f,.028f,Steel);
        }
    }
}
#endif
