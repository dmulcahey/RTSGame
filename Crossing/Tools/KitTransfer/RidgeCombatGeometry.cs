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
        private const uint Cobalt = 0x124291, Glint = 0x172168c3, Diode = 0x66bee6ff;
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
                case HeavyCU: CustodianPair(m,lod); break;
                case HeavyFS: FarShoreSingle(m,lod); break;
                case MantleCU: case MantleFS: Mantle(m,lod,key == MantleCU); break;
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
                m.Box(0,(Seat-.025f)*.5f,0,.336f,Seat+.025f,.246f,Steel);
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

        // Armour belongs to the hull. The scratched tips point forward even
        // when a gun behind the crew causes a 180 degree traverse.
        private static void Mantle(ValleyMesh m,int lod,bool cu)
        {
            Bearing(m,lod,cu);
            uint shell = cu ? Enamel : Basalt, trim = cu ? Cobalt : Copper;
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
                if(cu)
                {
                    m.Housing(V(.332f*side,.153f,.037f),V(.168f,.1f,.505f),.055f,.022f,shell,side*4);
                    m.Housing(V(.35f*side,.145f,.303f),V(.151f,.109f,.149f),.032f,.017f,shell,side*4);
                    m.Box(.352f*side,.167f,.303f,.154f,.023f,.075f,trim,side*4);
                    m.Box(.355f*side,.2f,.281f,.1f,.006f,.047f,Glint,side*4);
                }
                else
                {
                    // Overlapping black scales, shorter in the rear. Keep a
                    // physical vent between the forward pairs.
                    for(int i=0;i<3;i++)
                    {
                        var centre=V(side*(.322f+i*.016f),.147f,.078f+i*.184f-.184f);
                        m.Housing(centre,V(.182f,.102f,.178f),.03f,.013f,i==1 ? Ash : Basalt,side*4);
                        m.Box(centre.x,.194f,centre.z-.048f,.128f,.012f,.014f,Copper,side*4);
                    }
                    m.Box(.355f*side,.144f,.356f,.124f,.029f,.021f,Foil);
                }
                if(!near) continue;
                for(int i=0;i<3;i++)
                {
                    var x=side*(.395f+i*.015f);
                    float z=-.126f+i*.154f;
                    m.Pipe(V(x-side*.027f,.138f,z),V(x+side*.022f,.138f,z),.0125f,Alloy,10);
                    m.Pipe(V(x+side*.021f,.138f,z),V(x+side*.026f,.138f,z),.007f,Shadow,6);
                }
                m.Beam(V(.157f*side,.121f,-.047f),V(.295f*side,.13f,-.139f),.023f,.021f,trim);
                m.Box(.351f*side,.127f,cu ? .378f : .37f,.07f,.011f,.006f,Warm);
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

        // CU-U08. The visor is interrupted by the two exposed pin axes.
        // The open back and the sightline above the rim survive command LOD.
        private static void Cordon(ValleyMesh m,int lod)
        {
            Bearing(m,lod,true);
            var centre=V(0,.28f,-.123f);
            if(lod==2)
            {
                m.Box(0,.317f,.02f,.345f,.188f,.401f,Enamel);
                for(int i=-1;i<=1;i++)
                {
                    m.Box(i*.25f,.282f,i==0 ? .23f : .103f,.336f,.126f,.073f,Enamel,i*55);
                    m.Box(i*.25f,.348f,i==0 ? .23f : .103f,.336f,.021f,.073f,Cobalt,i*55);
                }
                Bore(m,lod,GuardTube,.131f,.041f,Alloy);
                return;
            }
            bool near=lod==0;
            m.Housing(V(0,.301f,-.018f),V(.329f,.156f,.329f),.071f,.024f,Rim);
            m.Housing(V(0,.387f,.084f),V(.207f,.15f,.301f),.037f,.014f,Enamel);
            m.Box(0,.466f,.08f,.119f,.013f,.163f,Cobalt);
            for(int side=-1;side<=1;side+=2)
            {
                var hinge=centre+Rad(Mathf.PI*.5f+side*.608f)*.329f;
                m.Beam(V(-side*.083f,.267f,.039f),hinge,.073f,.064f,Steel);
                m.Pipe(hinge-Y(.062f),hinge+Y(.068f),.022f,Alloy,near ? 12 : 6);
                if(near)
                {
                    m.Pipe(hinge+Y(.066f),hinge+Y(.075f),.014f,Boot,8);
                    m.Beam(V(-side*.118f,.264f,-.072f),V(-side*.318f,.264f,-.106f),.029f,.037f,Alloy);
                }
            }
            for(int panel=-1;panel<=1;panel++)
            {
                float a=Mathf.PI*.5f+panel*1.222f-.577f;
                float b=a+1.154f;
                int n=near ? 11 : 3;
                m.Arc(centre-Y(.011f),.308f,.357f,.092f,Enamel,a,b,n);
                m.Arc(centre+Y(.055f),.312f,.354f,.04f,Cobalt,a,b,n);
                if(!near) continue;
                m.Arc(centre+Y(.079f),.307f,.357f,.009f,Pearl,a,b,n);
                m.Arc(centre+Y(.041f),.353f,.356f,.006f,Glint,a,b,n);
                m.Arc(centre-Y(.053f),.348f,.359f,.009f,Rim,a,b,n);
                float mid=(a+b)*.5f;
                m.Arc(centre-Y(.028f),.357f,.36f,.009f,Warm,mid-.077f,mid+.077f,3);
            }
            m.Pipe(At(GuardTube,.166f),At(GuardTube,.335f),.052f,Boot,near ? 14 : 7);
            Bore(m,lod,GuardTube,.31f,.034f,Alloy);
            if(!near) return;
            m.Pipe(At(GuardTube,.242f),At(GuardTube,.291f),.054f,Enamel,18);
            for(int i=0;i<4;i++)
                m.Box(0,.384f,-.076f-i*.025f,.11f,.014f,.013f,Steel);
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
        private static void Receiver(ValleyMesh m,int lod,bool cu)
        {
            bool near=lod==0;
            int n=near ? 24 : 10;
            m.Pipe(Y(Seat),Y(.265f),.162f,Boot,n);
            if(cu)
            {
                m.Housing(V(0,.282f,-.068f),V(.523f,.062f,.485f),.083f,.018f,Enamel);
                m.Housing(V(0,.312f,-.073f),V(.427f,.018f,.395f),.068f,.007f,Cobalt);
            }
            else
                m.Housing(V(0,.282f,-.062f),V(.465f,.062f,.469f),.077f,.018f,Basalt);
            m.Pipe(Magazine-Y(.008f),Magazine+Y(.001f),.177f,Shadow,n);
            // Ten-sided LOD1 needs a wider lip so its inradius still clears
            // the .51 x .33 m magazine flange at maximum visual capacity.
            float lip = near ? .174f : .180f;
            m.Arc(Magazine+Y(.029f),lip+.003f,.206f,.058f,cu ? Rim : Bronze,0,Turn,n);
            m.Arc(Magazine+Y(.058f),lip,.202f,.009f,cu ? Cobalt : Gold,0,Turn,n);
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
                          .021f,.054f,.034f,cu ? Steel : Copper,-a*Mathf.Rad2Deg);
            }
        }

        // CU-U09 corner protection and blue inset. CU-B03 paired polished
        // tubes share one azimuth ring. The two bores have distinct sockets.
        private static void CustodianPair(ValleyMesh m,int lod)
        {
            if(lod==2)
            {
                m.Box(0,.289f,-.046f,.539f,.132f,.495f,Enamel);
                m.Box(0,.364f,-.072f,.376f,.02f,.366f,Cobalt);
                m.Box(0,.342f,.215f,.293f,.126f,.284f,Enamel);
                Bore(m,lod,CustodianTube,.301f,.045f,Alloy);
                Bore(m,lod,Mirror(CustodianTube),.301f,.045f,Alloy);
                return;
            }
            Receiver(m,lod,true);
            bool near=lod==0;
            m.Housing(V(0,.322f,.206f),V(.334f,.144f,.199f),.051f,.019f,Cobalt);
            m.Housing(V(0,.368f,.247f),V(.264f,.112f,.198f),.041f,.019f,Pearl);
            m.Box(0,.41f,.349f,.174f,.017f,.012f,Glint);
            for(int side=-1;side<=1;side+=2)
            {
                var end=side==1 ? CustodianTube : Mirror(CustodianTube);
                m.Housing(V(.236f*side,.312f,-.047f),V(.087f,.133f,.399f),.037f,.013f,Enamel);
                m.Box(.236f*side,.376f,-.036f,.055f,.01f,.189f,Cobalt);
                var pivot=V(.143f*side,.346f,.204f);
                m.Pipe(pivot,pivot+Vector3.right*(side*.056f),.074f,Steel,near ? 20 : 8);
                m.Pipe(pivot+Vector3.right*(side*.053f),pivot+Vector3.right*(side*.061f),
                    .055f,Rim,near ? 16 : 8);
                m.Pipe(At(end,.302f),At(end,.467f),.053f,Steel,near ? 18 : 8);
                Bore(m,lod,end,.44f,.038f,Alloy);
                if(!near) continue;
                m.Pipe(At(end,.339f),At(end,.422f),.054f,Enamel,18,.935f);
                m.Pipe(pivot+Vector3.right*(side*.06f),pivot+Vector3.right*(side*.068f),.031f,Cobalt,16);
                m.Pipe(pivot+Vector3.right*(side*.068f),pivot+Vector3.right*(side*.073f),.014f,Alloy,8);
                m.Box(.274f*side,.304f,-.052f,.015f,.033f,.244f,Cobalt);
                m.Box(.282f*side,.304f,-.004f,.005f,.008f,.094f,Diode);
                m.Box(.237f*side,.372f,-.181f,.051f,.016f,.027f,Warm);
                for(int i=0;i<3;i++)
                    m.Box(.236f*side,.382f,.017f-.048f*i,.035f,.004f,.009f,Glint);
            }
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
            Receiver(m,lod,false);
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
