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
        private const uint Basalt = 0x353534, Ash = 0x565451, Slate = 0x74716c;
        private const uint Gunmetal = 0x313844, Brush = 0xb8b7ae, Nickel = 0xd6c6a7;
        private const uint Indigo = 0x102445, Sapphire = 0x103fac, Ochre = 0xd39445;
        private const uint Copper = 0xa46832, Bronze = 0x89572e, Foil = 0xe4a841;
        private const uint Gold = 0xf3be58, Amber = 0x9affb652;
        private const float Seat = RidgeCombatMount.Bearing, Turn = Mathf.PI * 2;
        private static readonly Vector3 GuardTube = new(0, .425f, .648f);
        private static readonly Vector3 GuardRail = new(0, .354f, .623f);
        private static readonly Vector3 HeavyTube = new(0, .346f, .795f);
        private static readonly Vector3 CustodianTube = new(.058f, .353f, .362f);
        private static readonly Vector3 Magazine = new(0, .313f, -.079f);

        public static (string name, Vector3 point)[] Sockets(string key) => key switch
        {
            PatrolCU => new[] { ("Muzzle", GuardTube) },
            PatrolFS => new[] { ("Muzzle", GuardRail) },
            HeavyFS => new[] { ("Muzzle", FitPoint(false,HeavyTube,true)), ("Magazine", FitPoint(false,Magazine)) },
            HeavyCU => new[] { ("Muzzle", FitPoint(true,CustodianTube)), ("PortB", Mirror(FitPoint(true,CustodianTube))),
                              ("Magazine", FitPoint(true,Magazine)) },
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
            var mesh=m.Bake(key + "_LOD" + lod,true);
            if(key==HeavyCU || key==HeavyFS) FitHead(mesh,key==HeavyCU,lod);
            return mesh;
        }

        // Preserve the existing authored kit sections and transform the
        // whole ring before shortening the projecting tube. Apply once at
        // import. No runtime mesh copy or independent muzzle adjustment.
        private static float Junction(bool flat) => flat ? .170f/.68f : .238f/.86f;
        private static float RimZ(bool flat) => flat ? -.008f : -.009f;
        private static float BarrelScale(bool flat)
        {
            float cut=Junction(flat), end=flat ? CustodianTube.z : HeavyTube.z;
            float shoulder=RimZ(flat)+(cut+.032f)*RidgeCombatMount.RingScale(flat);
            return ((flat ? .285f : .620f)-shoulder)/(end-cut);
        }

        private static Vector3 FitPoint(bool flat, Vector3 p, bool breech=false)
        {
            float radial=RidgeCombatMount.RingScale(flat),cut=Junction(flat);
            float z=RimZ(flat)+(Mathf.Min(cut,p.z)+.032f)*radial;
            if(p.z>cut) z+=(p.z-cut)*BarrelScale(flat);
            return V(p.x*radial,Seat+(p.y-Seat)*RidgeCombatMount.RiseScale(flat)
                     +(breech ? .059f : 0),z);
        }

        // The lower ceramic course is concentric with the winding. Its
        // front edge now reaches just beyond the barrel fitting plane.
        // Only the barrel uses axial compression there.
        private static class Skirt
        {
            private static float InRise(float z) =>
                Seat + (z-RidgeCombatMount.SeatHeight(true))/RidgeCombatMount.RiseScale(true);
            public static readonly float Bottom = InRise(.7675f);
            public const float Top = .312f;
            public static readonly float Neck = InRise(.8054f);
            public static readonly float Foot = .223f/RidgeCombatMount.RingScale(true);
            public static readonly float Waist = .220f/RidgeCombatMount.RingScale(true);
            public static bool Forward(Vector3 p)
            {
                if (p.z<=Junction(true)) return false;
                float r = Mathf.Abs(p.y-Bottom)<1e-6f ? Foot :
                    Mathf.Abs(p.y-Top)<1e-6f || Mathf.Abs(p.y-Neck)<1e-6f ? Waist : 0;
                return r>0 && Mathf.Abs(p.x*p.x+(p.z+.032f)*(p.z+.032f)-r*r)<1e-6f;
            }
        }

        private static void FitHead(Mesh mesh,bool flat,int lod)
        {
            var vertices=mesh.vertices;
            var normals=mesh.normals;
            int gun=vertices.Length;
            if(!flat)
            {
                // The single gun begins at the first lower bevel after the
                // receiver. Lift this complete subassembly to the FS crown.
                Vector3 start=ReceiverJoint.Point(0,lod==2);
                gun=Array.FindIndex(vertices,p=>(p-start).sqrMagnitude<1e-10f);
                if(gun<=0) throw new InvalidOperationException("Missing FS fairing");
            }
            float radial=RidgeCombatMount.RingScale(flat), vertical=RidgeCombatMount.RiseScale(flat);
            for(int i=0;i<vertices.Length;i++)
            {
                var p=vertices[i];
                var n=normals[i];
                bool skirt=flat && Skirt.Forward(p);
                float forward=!skirt && p.z>Junction(flat) ? BarrelScale(flat) : radial;
                vertices[i]=FitPoint(flat,p,i>=gun);
                if(skirt) vertices[i].z=RimZ(true)+(p.z+.032f)*radial;
                normals[i]=V(n.x/radial,n.y/vertical,n.z/forward).normalized;
            }
            mesh.vertices=vertices;
            mesh.normals=normals;
            mesh.RecalculateBounds();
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
                m.Pipe(Y(-.0245f),Y(.009f),.068f,Boot,6);
                m.Pipe(Y(0),Y(Seat),.189f,cu ? Steel : Gunmetal,8,.84f);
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

        // A fixed collar is part of the chassis. The weapon rotates above
        // Seat. Between the two returns leave the sensor and struts exposed.
        private static void CustodianMantle(ValleyMesh m,int lod)
        {
            Bearing(m,lod,true);
            for(int s=-1;s<=1;s+=2)
            {
                Vector3 axis=Vector3.right*s;
                m.Beam(V(.11f*s,.109f,-.052f),V(.347f*s,.122f,.037f),.139f,.05f,Rim);
                m.Beam(V(.311f*s,.113f,-.211f),V(.35f*s,.114f,.387f),.096f,.058f,Indigo);
                // CU-N14. Long bevel and angled front return. A dark sill
                // connects the two plates without painting a seam on top.
                Fairing(m,lod,Enamel,
                    new(-.254f,.298f*s,.051f,.096f,.148f),
                    new(-.14f,.326f*s,.113f,.086f,.212f),
                    new(.085f,.343f*s,.103f,.089f,.206f),
                    new(.139f,.343f*s,.086f,.11f,.188f));
                Fairing(m,lod,Enamel,
                    new(.148f,.346f*s,.087f,.104f,.19f),
                    new(.248f,.356f*s,.098f,.089f,.205f),
                    new(.393f,.347f*s,.083f,.109f,.179f),
                    new(.464f,.323f*s,.063f,.126f,.151f));
                m.Beam(V(.329f*s,.205f,.247f),V(.317f*s,.16f,.427f),.071f,.012f,Cobalt);
                m.Box(.323f*s,.138f,.465f,.108f,.018f,.009f,Indigo);
                if(lod==2) continue;
                m.Box(.323f*s,.139f,.471f,.075f,.009f,.004f,Glint);
                var a=V(.335f*s,.136f,.143f);
                m.Pipe(a-axis*.044f,a+axis*.081f,.027f,Alloy,lod==0 ? 12 : 6);
                m.Pipe(a+axis*.079f,a+axis*.089f,.019f,Steel,7);
                m.Beam(V(.354f*s,.214f,.252f),V(.343f*s,.17f,.421f),.012f,.009f,Pearl);
                // Side register, with a real dark return under its blades.
                m.Box(.442f*s,.140f,-.018f,.012f,.054f,.159f,Shadow);
                if(lod!=0) continue;
                for(int i=-1;i<=1;i+=2)
                    m.Box(.45f*s,.14f+i*.011f,-.018f,.007f,.006f,.146f,Alloy);
                for(int i=0;i<3;i++)
                {
                    float z=-.127f+i*.091f;
                    var p=V(.314f*s,.213f-i*.0025f,z);
                    m.Pipe(p-Y(.006f),p+Y(.003f),.009f,Steel,8);
                    m.Pipe(p+Y(.002f),p+Y(.004f),.004f,Nickel,6);
                }
                m.Beam(V(.156f*s,.137f,-.041f),V(.319f*s,.129f,-.195f),.028f,.031f,Steel);
            }
        }

        // FS-M01 / FS-N12. A wide, pitched three-scale carapace over a pair
        // of exposed rams. Deep cuts run across the shoulder, not along it.
        private static void FarShoreMantle(ValleyMesh m,int lod)
        {
            Bearing(m,lod,false);
            for(int s=-1;s<=1;s+=2)
            {
                m.Beam(V(.124f*s,.108f,-.056f),V(.346f*s,.129f,.05f),.161f,.065f,Gunmetal);
                m.Beam(V(.316f*s,.099f,-.227f),V(.355f*s,.114f,.403f),.131f,.055f,Boot);
                for(int i=0;i<3;i++)
                {
                    float z=-.244f+i*.202f,x=.325f+i*.014f;
                    Fairing(m,lod,i==1 ? Ash : Basalt,
                        new(z,x*s,.076f,.112f,.16f),
                        new(z+.042f,x*s,.106f,.089f,.216f),
                        new(z+.181f,(x+.004f)*s,.10f,.092f,.20f),
                        new(z+.221f,(x+.006f)*s,.071f,.104f,.166f));
                    var p=V(x*s,.212f,z+.06f);
                    m.Beam(p-V(s*.051f,0,.006f),p+V(s*.054f,0,.006f),.023f,.009f,Slate);
                    if(lod!=0) continue;
                    for(int side=-1;side<=1;side+=2)
                    {
                        var screw=p+Vector3.right*(.043f*side);
                        m.Pipe(screw-Y(.004f),screw+Y(.006f),.01f,Bronze,8);
                        m.Pipe(screw+Y(.005f),screw+Y(.009f),.005f,Gold,6);
                    }
                }
                Fairing(m,lod,Ash,
                    new(.362f,.353f*s,.084f,.091f,.182f),
                    new(.402f,.341f*s,.08f,.099f,.177f),
                    new(.479f,.321f*s,.064f,.12f,.145f));
                m.Beam(V(.349f*s,.181f,.39f),V(.323f*s,.145f,.478f),.044f,.009f,Ochre);
                if(lod==2) continue;
                for(int j=0;j<2;j++)
                {
                    var a=V(s*(.269f+j*.054f),.092f,-.236f);
                    var b=V(s*(.287f+j*.057f),.079f,.395f);
                    var centre=Vector3.Lerp(a,b,.57f);
                    m.Pipe(a,centre,.023f,Copper,lod==0 ? 10 : 6);
                    m.Pipe(centre,b,.016f,Gold,lod==0 ? 10 : 6);
                    if(lod==0) m.Pipe(centre,centre+Vector3.forward*.022f,.029f,Steel,12);
                }
            }
        }

        // A hollow tube with an annular turned lip. The bore remains open
        // at the two gameplay distances and at the coarsest survey level.
        private static void Bore(ValleyMesh m,int lod,Vector3 end,float from,float radius,uint edge)
        {
            int n=lod==0 ? 16 : lod==1 ? 10 : 6;
            float seat=end.z-.046f;
            m.Pipe(At(end,from),At(end,seat),radius,Steel,n,.92f);
            m.Pipe(At(end,seat-.009f),At(end,seat+.005f),radius*1.14f,edge,n);
            m.Pipe(At(end,seat+.004f),end,radius*1.045f,Steel,n,1,false);
            Vector3 Radial(int i) => V(Mathf.Cos(Turn*i/n),Mathf.Sin(Turn*i/n),0);
            for(int i=0;i<n;i++)
            {
                var a=Radial(i); var b=Radial(i+1);
                var l=end+a*(radius*.738f); var r=end+b*(radius*.738f);
                m.Quad(l,end+a*(radius*1.045f),end+b*(radius*1.045f),r,edge);
                var depth=Vector3.forward*.036f;
                m.Quad(l,r,r-depth,l-depth,Shadow);
            }
            m.Pipe(At(end,end.z-.037f),At(end,end.z-.035f),radius*.76f,Shadow,n);
        }

        // N12. A high, blue-edged rear guard and two low ceramic leaves
        // clear the exposed silver tube. The centre remains visibly open.
        private static void Cordon(ValleyMesh m,int lod)
        {
            Bearing(m,lod,true);
            bool near=lod==0, far=lod==2;
            int n=near ? 32 : far ? 12 : 20;
            m.Pipe(Y(Seat),Y(.252f),.305f,Steel,n,.97f);
            m.Pipe(Y(.249f),Y(.281f),.248f,Shadow,n,.93f);
            m.Pipe(Y(.28f),Y(.312f),.179f,Alloy,n,.87f);
            m.Pipe(Y(.311f),Y(.367f),.118f,Boot,n,.89f);
            m.Pipe(Y(.365f),Y(.464f),.103f,Brush,n,.90f);
            m.Pipe(Y(.464f),Y(.478f),.091f,Cobalt,n,.89f);
            m.Pipe(Y(.477f),Y(.481f),.065f,Steel,n,.96f);
            Vector3 Edge(float a,float r,float y)
                => V(r*Mathf.Sin(a),y,.045f+.884f*r*Mathf.Cos(a));
            // Two working hinge pins and a fine slotted seam centred forward.
            void Leaf(float a,float b,float high,int count)
            {
                var profile=new[]{(.349f,.236f),(.389f,.236f),(.401f,.252f),
                    (.399f,high-.014f),(.389f,high),(.354f,high),(.347f,high-.013f)};
                Vector3 P(int i,int j)
                {
                    (float r,float y)=profile[j];
                    return Edge(Mathf.Lerp(a,b,(float)i/count),r,y);
                }
                for(int j=0;j<profile.Length;j++)
                {
                    int k=(j+1)%profile.Length;
                    uint paint=j switch { 0=>Steel, 1=>Rim, 2=>Enamel, 3=>Pearl,
                        4=>Cobalt, 5=>Indigo, _=>Rim };
                    for(int i=0;i<count;i++)
                        m.Quad(P(i,j),P(i+1,j),P(i+1,k),P(i,k),paint);
                }
                for(int j=1;j<profile.Length-1;j++)
                {
                    m.Triangle(P(0,0),P(0,j),P(0,j+1),Rim);
                    m.Triangle(P(count,0),P(count,j+1),P(count,j),Rim);
                }
            }
            const float end=1.17f;
            Leaf(.019f,end,.344f,n/5);
            Leaf(-end,-.019f,.344f,n/5);
            Leaf(end+.082f,Turn-end-.082f,.455f,n*3/5);
            for(int s=-1;s<=1;s+=2)
            {
                var hinge=Edge(s*(end+.041f),.392f,0);
                m.Beam(V(s*.156f,.246f,.052f),hinge+Y(.25f),.075f,.034f,Steel);
                m.Pipe(hinge+Y(.24f),hinge+Y(.353f),.023f,Alloy,near ? 12 : 6);
                var p=Edge(s*2.42f,.375f,.25f);
                m.Beam(V(s*.124f,.246f,-.091f),p,.061f,.028f,Rim);
                if(far) continue;
                foreach(float y in new[]{.25f,.315f})
                    m.Pipe(hinge+Y(y),hinge+Y(y+.02f),.031f,Steel,8);
                m.Pipe(hinge+Y(.353f),hinge+Y(.36f),.017f,Nickel,8);
            }
            m.Pipe(At(GuardTube,.076f),At(GuardTube,.284f),.053f,Alloy,near ? 16 : 8,.81f);
            Bore(m,lod,GuardTube,.266f,.034f,Brush);
            if(far) return;
            m.Pipe(At(GuardTube,.177f),At(GuardTube,.194f),.052f,Cobalt,12);
            m.Pipe(At(GuardTube,.256f),At(GuardTube,.285f),.046f,Rim,12);
            m.Arc(Y(.281f),.201f,.21f,.011f,Cobalt,0,Turn,near ? 36 : 14);
            if(!near) return;
            for(int i=0;i<16;i++)
            {
                var p=Rad(Turn*i/16)*.215f+Y(.279f);
                m.Pipe(p,p+Y(.009f),.008f,Bronze,6);
            }
            for(int i=0;i<4;i++)
                m.Box(0,.317f+i*.012f,.114f,.112f,.006f,.022f,Steel);
        }
        // FS-N07. The low snout, firing slot and ring of swept graphite
        // blades are separate from the small upright scout fan. A pleat is
        // visible under each cutback, even at the coarsest level.
        private static void Leaves(ValleyMesh m,int lod)
        {
            Bearing(m,lod,false);
            bool near=lod==0, far=lod==2;
            int n=near ? 24 : far ? 9 : 14;
            Vector3 hub=Vector3.forward*.064f;
            m.Pipe(Y(Seat),Y(.326f),.163f,Basalt,n,.82f);
            m.Pipe(hub+Y(.301f),hub+Y(.424f),.146f,Copper,n,.925f);
            m.Pipe(hub+Y(.421f),hub+Y(.463f),.145f,Bronze,n,.678f);
            m.Pipe(hub+Y(.462f),hub+Y(.48f),.084f,Gold,n,.81f);
            m.Pipe(hub+Y(.479f),hub+Y(.483f),.056f,Basalt,n);
            if(!far) m.Arc(hub+Y(.43f),.131f,.147f,.012f,Nickel,0,Turn,n);
            const int blades=12;
            for(int i=0;i<blades;i++)
            {
                float a=Mathf.Lerp(.598f,Turn-.598f,i/(blades-1f));
                float lap=(i%2)*.014f;
                float reach=i==0||i==blades-1 ? .387f : i%2==0 ? .446f : .43f;
                Vector3 Point(float r,float angle,float y) => hub+
                    V(Mathf.Sin(a+angle)*r,y+lap,.844f*r*Mathf.Cos(a+angle));
                var heel=Point(.121f,0,.381f);
                var l0=Point(.139f,-.118f,.377f);
                var r0=Point(.139f,.118f,.377f);
                var tail=Point(.131f,0,.398f);
                var l1=Point(.287f,-.202f,.35f);
                var r1=Point(.287f,.232f,.341f);
                var crest=Point(.294f,.046f,.38f);
                var l2=Point(reach-.032f,-.089f,.287f);
                var r2=Point(reach-.035f,.216f,.279f);
                var nose=Point(reach,.077f,.284f);
                var ridge=Point(reach-.069f,.069f,.322f);
                var belly=Point(.282f,.012f,.326f);
                m.Quad(l0,l1,crest,tail,Ash); m.Quad(tail,crest,r1,r0,Basalt);
                m.Quad(l1,l2,ridge,crest,i%3==0 ? Slate : Ash);
                m.Quad(crest,ridge,r2,r1,Gunmetal);
                m.Triangle(l2,nose,ridge,Ash); m.Triangle(ridge,nose,r2,Basalt);
                m.Quad(l0,heel,belly,l1,Boot); m.Quad(heel,r0,r1,belly,Steel);
                m.Triangle(l1,belly,l2,Boot); m.Triangle(belly,r1,r2,Boot);
                m.Triangle(l2,belly,nose,Boot); m.Triangle(nose,belly,r2,Steel);
                m.Triangle(l0,tail,heel,Steel); m.Triangle(heel,tail,r0,Steel);
                // Fold from a common clamped root, exposing gold on the
                // underside of the leading black blade. No flat colour decal.
                int folds=near ? 8 : far ? 2 : 4;
                Vector3 Fold(int j) => Point(.434f-(j%2)*.012f,
                    Mathf.Lerp(.091f,.307f,(float)j/folds),.248f+(j%2)*.022f);
                var lug=Point(.129f,.144f,.326f);
                for(int j=0;j<folds;j++)
                {
                    var a0=Fold(j); var a1=Fold(j+1);
                    m.Triangle(lug,a0,a1,j%2==0 ? Gold : Foil);
                    m.Triangle(lug,a1,a0,j%2==0 ? Bronze : Copper);
                }
                if(far) continue;
                m.Beam(heel,tail,.041f,.035f,Bronze);
                m.Beam(crest,ridge,.01f,.009f,Slate);
                if(!near) continue;
                var hinge=Point(.155f,0,.383f);
                var axis=V(Mathf.Cos(a),0,-Mathf.Sin(a));
                m.Pipe(hinge-axis*.036f,hinge+axis*.036f,.017f,Copper,9);
                m.Pipe(hinge+axis*.035f,hinge+axis*.042f,.012f,Gold,7);
                m.Pipe(l1-Y(.006f),l1+Y(.004f),.0075f,Nickel,6);
                m.Pipe(crest-Y(.004f),crest+Y(.009f),.007f,Steel,6);
                m.Beam(tail,crest,.012f,.008f,Steel);
            }

            // A single slender projector with daylight between the two
            // truss chords. Only the central axial tip emits.
            Fairing(m,lod,Basalt,
                new(.131f,0,.074f,.306f,.391f),
                new(.21f,0,.089f,.299f,.414f),
                new(.295f,0,.056f,.312f,.395f));
            for(int s=-1;s<=1;s+=2)
            {
                m.Beam(V(0,.354f+.04f*s,.271f),V(0,.354f+.031f*s,.541f),
                        .053f,.015f,s==1 ? Slate : Boot);
                if(!far)
                {
                    var p=V(.078f*s,.356f,.222f);
                    m.Pipe(p,p+Vector3.right*(s*.021f),.035f,Bronze,near ? 12 : 6);
                }
            }
            for(int i=0;i<3;i++)
            {
                float z=.284f+.087f*i;
                m.Beam(V(0,.32f,z),V(0,.39f,z+.059f),.028f,.018f,i==0 ? Copper : Gunmetal);
            }
            Bore(m,lod,GuardRail,.511f,.034f,Bronze);
        }

        // Use the actual runtime fit for the editor checks, including the
        // native drum's half-axle and the fill-dependent radial scale.
        public static (Vector3 center,Quaternion turn,Vector3 scale) Cartridge(
            string key,Bounds native,int rounds)
        {
            if(key!=HeavyCU && key!=HeavyFS) throw new ArgumentOutOfRangeException(nameof(key));
            var seat=new RidgeCombatMount.ReelSeat(key==HeavyCU);
            var full=seat.FullScale(native);
            return (FitPoint(key==HeavyCU,Magazine)+seat.Offset,seat.Turn,RidgeCombatMount.ReelSeat.Loaded(full,rounds));
        }

        // FS-N12. Two opposed journals capture the longitudinal axle of the
        // existing removable cartridge. Their short inner faces meet its two
        // ends. Leave both sides open to the copper winding, even at LOD2.
        private static void FarShoreReceiver(ValleyMesh m,int lod)
        {
            bool near=lod==0,far=lod==2;
            int n=near ? 32 : far ? 10 : 16;
            var seat=new RidgeCombatMount.ReelSeat(false,authoring:true);
            var axle=Magazine+seat.Offset;
            var hub=axle-Y(seat.Offset.y);
            var floor=axle-Y(seat.Radius+.008f);
            m.Pipe(Y(Seat),Y(.27f),.177f,Boot,n);
            m.Pipe(hub-Y(.055f),floor,.283f,Gunmetal,n,.984f);
            m.Arc(hub-Y(.002f),.234f,.284f,.059f,Boot,0,Turn,n);
            m.Arc(hub+Y(.081f),.234f,.276f,.108f,Copper,0,Turn,n);
            m.Arc(hub+Y(.131f),.232f,.283f,.026f,Nickel,0,Turn,n);
            m.Arc(hub+Y(.146f),.232f,.244f,.009f,Slate,0,Turn,n);
            for(int s=-1;s<=1;s+=2)
            {
                var axis=Vector3.forward*s;
                var basePoint=floor+axis*.198f;
                m.Housing(basePoint+Y(.055f),V(.098f,.116f,.088f),.018f,.011f,Basalt);
                var contact=axle+axis*(seat.HalfSpan-.001f);
                m.Pipe(contact,axle+axis*.198f,.033f,Bronze,near ? 16 : 8);
                m.Pipe(axle+axis*.157f,axle+axis*.237f,.042f,Gunmetal,near ? 16 : 8);
                m.Pipe(axle+axis*.151f,axle+axis*.163f,.038f,Nickel,near ? 16 : 8);
                if(far) continue;
                for(int side=-1;side<=1;side+=2)
                {
                    var a=basePoint+V(side*.037f,.012f,0);
                    m.Beam(a,axle+axis*.196f+Vector3.right*(side*.026f),.015f,.019f,Copper);
                    if(near) m.Pipe(a-Y(.009f),a+Y(.009f),.008f,Gold,7);
                }
            }
            if(far) return;
            m.Arc(hub+Y(.043f),.274f,.284f,.013f,Bronze,0,Turn,n);
            m.Arc(hub+Y(.106f),.274f,.28f,.006f,Bronze,0,Turn,n);
            for(int i=0;i<12;i++)
            {
                float a=Turn*i/12;
                var radial=Rad(a);
                var lug=hub+.263f*radial;
                m.Pipe(lug+Y(.142f),lug+Y(.154f),.011f,Steel,6);
                if(!near) continue;
                m.Pipe(lug+Y(.153f),lug+Y(.157f),.006f,Nickel,6);
                var point=hub+radial*.277f;
                m.Box(point.x,point.y+.074f,point.z,.015f,.069f,.022f,Bronze,-a*Mathf.Rad2Deg);
                var clamp=hub+.236f*radial;
                m.Box(clamp.x,clamp.y+.077f,clamp.z,.012f,.026f,.029f,Gold,-a*Mathf.Rad2Deg);
            }
        }

        private static readonly Section ReceiverJoint = new(.197f,0,.077f,.286f,.417f);

        private static void FarShoreSingle(ValleyMesh m,int lod)
        {
            FarShoreReceiver(m,lod);
            bool near=lod==0,far=lod==2;
            int sides=near ? 16 : far ? 6 : 9;
            // The breech sits directly on the forward ring. The only
            // luminous eye belongs in the lower glacis of the fixed body.
            Fairing(m,lod,Bronze,
                ReceiverJoint,
                new(.242f,0,.093f,.278f,.431f),
                new(.332f,0,.068f,.294f,.415f));
            m.Pipe(At(HeavyTube,.317f),At(HeavyTube,.371f),.053f,Gunmetal,sides);
            Bore(m,lod,HeavyTube,.355f,.032f,Bronze);
            if(far) return;
            m.Pipe(At(HeavyTube,.362f),At(HeavyTube,.378f),.039f,Copper,sides);
            m.Pipe(At(HeavyTube,.671f),At(HeavyTube,.687f),.037f,Gunmetal,sides);
            for(int s=-1;s<=1;s+=2)
            {
                var ear=V(.079f*s,.35f,.259f);
                var axis=Vector3.right*s;
                m.Pipe(ear,ear+axis*.031f,.031f,Copper,sides);
                if(!near) continue;
                m.Pipe(ear+axis*.031f,ear+axis*.036f,.018f,Gold,8);
                for(int row=0;row<3;row++)
                {
                    var bolt=V(s*.045f,.407f,.236f+.032f*row);
                    m.Pipe(bolt,bolt+Y(.023f),.007f,Steel,6);
                }
            }
        }

        // CU-N14. The reel lies flat in a continuous blue recess. The rear
        // shoulder rolls into the top lip without any raised side supports.
        // Only the lower end of QuayReel's vertical pin needs a bearing.
        private static void PorcelainSocket(ValleyMesh m,int lod)
        {
            bool near=lod==0, far=lod==2;
            int n=near ? 36 : far ? 12 : 20;
            var seat=new RidgeCombatMount.ReelSeat(true,authoring:true);
            var axle=Magazine+seat.Offset;
            var hub=axle-Y(seat.Offset.y);
            var foot=axle-Y(seat.HalfSpan);
            m.Pipe(hub-Y(.003f),hub+Y(.009f),.077f,Gunmetal,n,.87f);
            m.Pipe(hub+Y(.008f),foot+Y(.001f),.048f,Bronze,near ? 16 : 8);
            // Metric wear follows the panel joints. Give the liner a
            // distinct lit bevel, shadowed wall and continuous bottom land.
            void Band(float r0,float y0,float r1,float y1,uint paint)
            {
                var a=hub+Y(y0-hub.y);
                var b=hub+Y(y1-hub.y);
                for(int i=0;i<n;i++)
                {
                    var u=Rad(Turn*i/n); var v=Rad(Turn*(i+1)/n);
                    m.Quad(a+u*r0,b+u*r1,b+v*r1,a+v*r0,paint);
                }
            }
            m.Pipe(hub-Y(.005f),hub,.279f,Indigo,n);
            Band(Skirt.Waist,Skirt.Neck,.285f,.329f,Enamel);
            Band(.285f,.329f,.273f,.41f,Enamel);
            Band(.273f,.41f,.245f,.449f,Pearl);
            Band(.245f,.449f,.222f,.46f,Enamel);
            Band(.222f,.46f,.202f,.46f,Steel);
            Band(.202f,.46f,.198f,.444f,Sapphire);
            Band(.198f,.444f,.199f,.33f,Indigo);
            Band(.199f,.33f,.188f,.313f,Cobalt);
            if(far) return;
            m.Arc(hub+Y(.008f),.108f,.186f,.016f,Cobalt,0,Turn,n);
            m.Arc(hub+Y(.053f),.195f,.202f,.005f,Sapphire,0,Turn,n);
            for(int side=-1;side<=1;side+=2)
            {
                var outboard=V(.824f*side,0,.567f);
                var across=V(.567f,0,-.824f*side);
                Vector3 Hinge(float t) => hub+Y(.015f+.091f*t)+outboard*(.282f-.012f*t);
                m.Pipe(Hinge(0),Hinge(1),.012f,Bronze,near ? 12 : 6);
                m.Pipe(Hinge(.36f),Hinge(.66f),.015f,Nickel,near ? 10 : 6);
                for(int s=-1;s<=1;s+=2)
                {
                    var off=across*(.022f*s);
                    m.Beam(Hinge(.126f)+off,Hinge(.81f)+off,.024f,.012f,Brush);
                    if(!near) continue;
                    var a=Hinge(.46f)+off;
                    m.Pipe(a,a+outboard*.011f,.006f,Steel,7);
                }
            }
            if(!near) return;
            for(int i=0;i<16;i++)
            {
                var p=hub+Rad(Turn*i/16)*.23f+Y(.143f);
                m.Pipe(p-Y(.007f),p+Y(.004f),.006f,Bronze,7);
            }
        }

        private static void CustodianHeavy(ValleyMesh m,int lod)
        {
            bool near=lod==0,far=lod==2;
            int n=near ? 36 : far ? 12 : 20;
            var hub=Magazine+new RidgeCombatMount.ReelSeat(true,authoring:true).Offset;
            // A continuous ceramic skirt follows the journal, including
            // its setback from the mouth. The cartridge remains removable.
            m.Pipe(Y(Seat),Y(.258f),.201f,Boot,n);
            m.Pipe(At(Y(Skirt.Bottom),hub.z),At(Y(Skirt.Top),hub.z),Skirt.Foot,Enamel,n,Skirt.Waist/Skirt.Foot);
            PorcelainSocket(m,lod);
            Fairing(m,lod,Enamel,
                new(.184f,0,.161f,.26f,.427f),
                new(.225f,0,.148f,.266f,.434f),
                new(.265f,0,.123f,.28f,.412f));
            for(int side=-1;side<=1;side+=2)
            {
                var end=side<0 ? Mirror(CustodianTube) : CustodianTube;
                int sides=near ? 20 : far ? 6 : 10;
                m.Pipe(At(end,.248f),At(end,.275f),.056f,Gunmetal,sides);
                m.Pipe(At(end,.27f),At(end,.288f),.053f,Brush,sides);
                Bore(m,lod,end,.278f,.044f,Nickel);
                if(!near) continue;
                m.Pipe(At(end,.289f),At(end,.298f),.047f,Alloy,sides);
                foreach(float h in new[]{.302f,.398f})
                {
                    var point=V(side*.102f,h,.255f);
                    m.Pipe(point,point+Vector3.forward*.014f,.006f,Bronze,6);
                }
            }
        }
    }
}
#endif
