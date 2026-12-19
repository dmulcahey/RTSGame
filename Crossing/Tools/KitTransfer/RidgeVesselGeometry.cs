#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    /// <summary>
    /// Revision 1 shore masters. Transfer alongside ValleyMesh in the disposable authoring copy.
    /// Local metres, +Y up from surveyed water, +Z towards the bow. No runtime geometry.
    /// The named sockets survive every LOD switch, including the moving working end.
    /// </summary>
    public static class RidgeVesselGeometry
    {
        public static readonly string[] Keys =
        {
            "Rill","RillGlass","RillArm","Beachcomb","BeachcombRake","MarineOre","BeachcombOre","BeachcombCatch",
            "Cutwater","CutwaterGlass","CutwaterGun","Sundog","SundogGun",
            "Blueway","BluewayGlass","BluewayRamp","Pilgrim","PilgrimRamp"
        };

        private static Vector3 P(float x,float y,float z) => new Vector3(x,y,z);
        private static Vector3 Y(float y) => Vector3.up*y;
        private static Vector3 X(float x) => Vector3.right*x;
        private static Vector3 Z(float z) => Vector3.forward*z;
        private const float Deck=.75f, Run=4, Free=2, Rail=2.09f;
        private static readonly Vector3
            RillChute=P(1.48f,1.71f,-1.54f), BeachChute=P(1.39f,1.40f,-3.19f),
            Arm=P(0,1.32f,1.20f), Rake=P(0,.92f,1.27f),
            RillMouth=P(0,-.68f,2.88f), RakeMouth=P(0,-.54f,3.04f),
            RillHold=P(0,1.744f,-1.63f), BeachHold=P(0,1.09f,-2.71f),
            Twin=P(0,1.15f,2.37f), Single=P(0,1.08f,2.22f),
            Tube=P(.132f,.296f,1.92f), Emitter=P(0,.341f,1.89f);

        public static (string name,Vector3 point)[] Sockets(string key)
        {
            var a=new List<(string name,Vector3 point)>();
            void Hull(float length,float wakes)
            {
                a.Add(("Bow",Z(length*.5f)));
                a.Add(("WakeL",P(-wakes,0,-length*.5f)));
                a.Add(("WakeR",P( wakes,0,-length*.5f)));
            }
            switch(key)
            {
                case "Rill": case "Beachcomb":
                    bool rill=key=="Rill";
                    Hull(10,rill ? 1.47f : 1.19f);
                    a.Add(("Intake",rill ? Arm : Rake));
                    a.Add(("Cargo",rill ? RillHold : BeachHold));
                    a.Add(("Discharge",rill ? RillChute : BeachChute));
                    if(rill) a.Add(("Bowl",P(0,1.16f,.70f)));
                    break;
                case "RillArm": a.Add(("Mouth",RillMouth)); break;
                case "BeachcombOre": a.Add(("Foot",PitCentre-BeachHold)); break;
                case "BeachcombRake": a.Add(("Mouth",RakeMouth)); break;
                case "Cutwater": case "Sundog":
                    Hull(11.5f,key=="Cutwater" ? 1.22f : .84f);
                    a.Add(("Bearing",key=="Cutwater" ? Twin : Single));
                    break;
                case "CutwaterGun":
                    a.Add(("Muzzle",Tube-X(Tube.x*2)));
                    a.Add(("MuzzleB",Tube));
                    break;
                case "SundogGun": a.Add(("Muzzle",Emitter)); break;
                case "Blueway": case "Pilgrim":
                    bool blue=key=="Blueway";
                    Hull(blue ? 17 : 16,blue ? 2.78f : 2.85f);
                    a.Add(("Ramp",P(0,Deck,Hinge(blue))));
                    for(int i=0;i<4;i++)
                        a.Add(("Seat"+i,P((i%2==0 ? -1 : 1)*1.10f,Deck,i<2 ? -1.4f : 1.6f)));
                    a.Add(("Door",P(0,Deck,blue ? -3.17f : -4.67f)));
                    break;
                case "BluewayRamp": case "PilgrimRamp": a.Add(("Lip",Z(Run))); break;
            }
            return a.ToArray();
        }
        private static readonly Vector3 TubCentre=P(0,1.44f,-2.723f), PitCentre=TubCentre-Y(.434f);
        private static float Hinge(bool blue) => (blue ? 8.5f : 8f)+3-Run;

        public static Mesh Take(string key,int lod)
        {
            if((uint)lod>2) throw new ArgumentOutOfRangeException(nameof(lod));
            var v=new Yard(lod);
            switch(key)
            {
                case "Rill": v.Rill(); break;
                case "RillGlass": v.Heel(true); break;
                case "RillArm": v.Wishbone(); break;
                case "Beachcomb": v.Beachcomb(); break;
                case "BeachcombRake": v.Crescent(); break;
                case "MarineOre": v.Nodules(); break;
                case "BeachcombOre": v.Bulk(); break;
                case "BeachcombCatch": v.IntakeLoad(); break;
                case "Cutwater": v.Cutwater(); break;
                case "CutwaterGlass": v.Visor(true); break;
                case "CutwaterGun": v.Cradle(true); break;
                case "Sundog": v.Sundog(); break;
                case "SundogGun": v.Cradle(false); break;
                case "Blueway": v.Blueway(); break;
                case "BluewayGlass": v.Saloon(true); break;
                case "Pilgrim": v.Pilgrim(); break;
                case "BluewayRamp": v.Ramp(true); break;
                case "PilgrimRamp": v.Ramp(false); break;
                default: throw new ArgumentException("Unknown vessel master "+key,nameof(key));
            }
            return v.M.Bake(key+"_LOD"+lod,true);
        }

        private sealed class Yard
        {
            internal readonly ValleyMesh M=new ValleyMesh();
            private readonly bool near,far;
            private readonly int round;
            internal Yard(int lod)
            {
                near=lod==0; far=lod==2; round=N(20,12,8);
            }
            private int N(int a,int b,int c) => near ? a : far ? c : b;
            // RGB is authored in sRGB. A high byte is used only for actual lamps.
            private const uint Pearl=0xebe9e0, Frost=0xc7d0d2, Chalk=0xf9f6ee, Seal=0x596676,
                Ink=0x102a50, Blue=0x164176, Pane=0x89afc9, Bench=0xb8ae99,
                Nickel=0xbac3c3, Steel=0x727d80, Alloy=0x96a0a1, Oil=0x28353e, Black=0x141c24,
                Tyre=0x20262c, Iron=0x393c42, Slate=0x4b4b4d, Coal=0x21242a, Cream=0xd3c39d,
                Copper=0x99632f, Bronze=0xbd8645, Brass=0xe2af68, Foil=0xf6cb7a, Umber=0x725038,
                Auburn=0x925126, Soil=0x40342e, CoalOre=0x292c2d, Rust=0xb85e31,
                Lamp=0xa4ffca80, Wick=0x52ffbf60, Screen=0x334990ad;
            private const float Tau=2*Mathf.PI;
            private void Block(Vector3 c,Vector3 size,uint paint,float cut=.065f,float bevel=.025f)
            {
                if(far) M.Box(c.x,c.y,c.z,size.x,size.y,size.z,paint);
                else M.Housing(c,size,cut,bevel,paint);
            }
            private void Rod(Vector3 a,Vector3 b,float r,uint c) => M.Pipe(a,b,r,c,N(10,7,5));
            private void Wire(Vector3 a,Vector3 b,float r,uint c)
            {
                // Fine, continuous trim only. Adjacent runs share their endpoint.
                if(far) M.Beam(a,b,r*2,r*2,c);
                else M.Pipe(a,b,r,c,near ? 7 : 5,1,false);
            }
            private void Stud(Vector3 p,Vector3 n,float r,uint c)
            {
                if(near) M.Pipe(p-n*.007f,p+n*(r*.58f),r,c,6,.86f);
            }
            private void Pin(Vector3 p,float span,float r,uint c)
            {
                M.Pipe(p-X(span),p+X(span),r,Oil,round);
                for(int s=-1;s<=1;s+=2)
                {
                    Vector3 e=p+X(s*span);
                    M.Pipe(e-X(s*.042f),e+X(s*.024f),r*1.14f,c,round);
                    if(!far) M.Pipe(e+X(s*.023f),e+X(s*.044f),r*.69f,Steel,round);
                    Stud(e+X(s*.043f),X(s),r*.33f,Black);
                }
            }
            private void Ram(Vector3 a,Vector3 b,float r,uint c)
            {
                Vector3 mid=Vector3.Lerp(a,b,.62f);
                Rod(a,mid,r,c); Rod(mid,b,r*.62f,Nickel);
                if(!far) Rod(mid,Vector3.Lerp(a,b,.69f),r*1.1f,Oil);
            }

            // Station lofts run aft to bow. Real chine and shoulder cuts survive
            // the far LOD. Width, rise, rake and centreline vary independently.
            private readonly struct Station
            {
                private readonly float x,z,w,baseY,top,cut,heel;
                internal Station(float z,float x,float w,float baseY,float top,float cut,float heel)
                {
                    this.x=x; this.z=z; this.w=w; this.baseY=baseY; this.top=top;
                    this.cut=Mathf.Min(cut,Mathf.Min(w*.86f,(top-baseY)*.45f));
                    this.heel=Mathf.Min(heel,Mathf.Min(w*.89f,(top-baseY)*.49f));
                }
                internal Vector3[] Ring() => new[]{
                    P(x+w-heel,baseY,z), P(x+w,baseY+heel,z),
                    P(x+w,top-cut,z), P(x+w-cut,top,z),
                    P(x-w+cut,top,z), P(x-w,top-cut,z),
                    P(x-w,baseY+heel,z), P(x-w+heel,baseY,z)
                };
            }
            private static Station S(float z,float x,float w,float bottom,float top,float cut=.10f,float heel=.13f)
                => new Station(z,x,w,bottom,top,cut,heel);
            // Keep the stock ValleySurface edge-distance stream on exposed panels.
            // Do not light a false seam between the tessellated strips of a curved roof.
            private void Plate(Vector3 a,Vector3 b,Vector3 c,Vector3 d,uint paint)
            {
                if(far) { M.Quad(a,b,c,d,paint); return; }
                Vector3 n=Vector3.Cross(c-a,d-b).normalized;
                float u=((b-a).magnitude+(c-d).magnitude)*.5f;
                float v=((c-b).magnitude+(d-a).magnitude)*.5f;
                Color rgb=new Color32((byte)(paint>>16),(byte)(paint>>8),(byte)paint,(byte)(paint>>24));
                Color32 swatch=rgb.linear;
                int index=M.Add(a,n,swatch,new Vector4(0,0,u,v));
                M.Add(b,n,swatch,new Vector4(u,0,0,v));
                M.Add(c,n,swatch,new Vector4(u,v,0,0));
                M.Add(d,n,swatch,new Vector4(0,v,u,0));
                M.Face(index,index+1,index+2,index+3);
            }
            private void Body(uint side,uint crown,uint turn,params Station[] ss)
            {
                var a=ss[0].Ring();
                for(int i=1;i<7;i++) M.Triangle(a[0],a[i+1],a[i],side);
                for(int k=1;k<ss.Length;k++)
                {
                    var b=ss[k].Ring();
                    for(int i=0;i<8;i++)
                    {
                        int j=(i+1)%8;
                        uint c=i==3 ? crown : i==2||i==4 ? turn : side;
                        Plate(a[i],a[j],b[j],b[i],c);
                    }
                    a=b;
                }
                for(int i=1;i<7;i++) M.Triangle(a[0],a[i],a[i+1],side);
            }
            // Clockwise horizontal sections, viewed from above (+Z at angle zero).
            private static Vector3 Oval(Vector3 centre,float a,float w,float d,float slope=0)
            {
                float dz=d*Mathf.Cos(a);
                return centre+P(w*Mathf.Sin(a),-slope*dz,dz);
            }
            private void Band(Vector3[] low,Vector3[] high,uint c,bool wrap=true)
            {
                int count=low.Length;
                for(int i=0;i<(wrap ? count : count-1);i++)
                {
                    int j=(i+1)%count;
                    M.Quad(low[i],low[j],high[j],high[i],c);
                }
            }
            private void Cap(Vector3[] edge,Vector3 at,uint c,bool top=true)
            {
                for(int i=0;i<edge.Length;i++)
                {
                    int j=(i+1)%edge.Length;
                    if(top) M.Triangle(at,edge[i],edge[j],c);
                    else M.Triangle(at,edge[j],edge[i],c);
                }
            }
            private Vector3[] Loop(Vector3 p,float w,float d,float slope=0)
            {
                int n=N(36,20,12);
                var v=new Vector3[n];
                for(int i=0;i<n;i++) v[i]=Oval(p,Tau*i/n,w,d,slope);
                return v;
            }
            private void Rim(Vector3[] points,float r,uint c,bool wrap=true)
            {
                for(int i=0;i<(wrap ? points.Length : points.Length-1);i++)
                    Wire(points[i],points[(i+1)%points.Length],r,c);
            }
            private void RailRun(Vector3 a,Vector3 b,int posts,float h,uint c,bool doubleRail=true)
            {
                Wire(a+Y(h),b+Y(h),.027f,c);
                if(doubleRail && !far) Wire(a+Y(.47f*h),b+Y(.47f*h),.015f,c);
                int count=far ? 2 : posts;
                for(int i=0;i<=count;i++)
                {
                    var p=Vector3.Lerp(a,b,(float)i/count);
                    Wire(p,p+Y(h),.025f,c);
                    if(near) M.Drum(p+Y(.016f),.058f,.048f,.036f,Steel,8);
                }
            }
            private void Bollard(Vector3 p,uint c)
            {
                M.Drum(p+Y(.036f),.185f,.165f,.073f,Oil,round);
                M.Drum(p+Y(.152f),.104f,.093f,.17f,c,round);
                M.Drum(p+Y(.238f),.158f,.157f,.055f,c,round);
                if(near) M.Drum(p+Y(.268f),.09f,.076f,.012f,Steel,12);
            }
            private void Vent(Vector3 c,float w,float h,int count,uint edge)
            {
                M.Box(c.x,c.y,c.z,w,h,.035f,Black);
                if(far) return;
                for(int i=0;i<count;i++)
                    M.Box(c.x,c.y+(i-(count-1)*.5f)*h/count,c.z+.023f,w*.94f,h/count*.38f,.046f,edge);
            }
            private void Outfeed(Vector3 p,uint frame)
            {
                // An inset sliding gate between two runners, facing starboard.
                M.Box(p.x-.177f,p.y,p.z,.333f,.263f,.496f,frame);
                M.Box(p.x-.009f,p.y,p.z,.021f,.191f,.383f,Black);
                for(int s=-1;s<=1;s+=2)
                {
                    Rod(p+P(-.04f,-.149f,.222f*s),p+P(-.04f,.143f,.222f*s),.037f,Steel);
                    Stud(p+Z(.226f*s),X(1),.037f,Nickel);
                }
                if(!far) M.Box(p.x+.003f,p.y+.068f,p.z,.01f,.041f,.353f,frame);
            }

            // Pleated metal membranes. Every ridge is a fold in the model,
            // including the shadow face and the outer scalloped trailing edge.
            private void Fan(Vector3 hub,Vector3 u,Vector3 v,float degrees,int folds,bool swept=false)
            {
                Vector3 n=Vector3.Cross(u,v).normalized;
                if(swept && n.y<0) n=-n;
                int count=2*(far ? Mathf.Max(4,folds/2) : folds);
                Vector3 Leaf(int i,float radius)
                {
                    float t=(float)i/count;
                    float a=Mathf.Deg2Rad*degrees*t;
                    Vector3 ray=(Mathf.Cos(a)*u+Mathf.Sin(a)*v);
                    float crest=(i%2==0 ? 1 : -1);
                    if(swept)
                    {
                        float arc=Mathf.Sin(Mathf.PI*t);
                        float span=.89f+.14f*arc+.021f*crest;
                        return hub+radius*(span*ray+n*(.082f*crest+.123f*arc));
                    }
                    return hub+radius*((1+.019f*crest)*ray+n*(.053f*crest+.113f*Mathf.Sin(Mathf.PI*t)));
                }
                for(int i=0;i<count;i++)
                {
                    Vector3 a=Leaf(i,.085f),b=Leaf(i,1),c=Leaf(i+1,1),d=Leaf(i+1,.085f);
                    uint metal=i%2==0 ? Foil : Bronze;
                    M.Quad(a,b,c,d,metal); M.Quad(d,c,b,a,i%2==0 ? Copper : Brass);
                    if(swept && !far && i%2==0)
                    {
                        M.Beam(a,b,.022f,.034f,Brass);
                        if(near) M.Beam(Leaf(i,.257f),Leaf(i,.742f),.036f,.047f,Copper);
                    }
                    else if(!far && i%2==0) Wire(a,b,.012f,Brass);
                    if(near) Wire(b,c,.009f,Foil);
                }
                Rod(hub,Leaf(0,1),.034f,Copper);
                Rod(hub,Leaf(count,1),.034f,Copper);
                Rod(hub-n*.115f,hub+n*.115f,.151f,Bronze);
                if(!far) Rod(hub-n*.13f,hub+n*.13f,.082f,Coal);
            }

            // CU-N02 · Rill. The intake straddles an open moon pool. The
            // receiving dish is distinct from the inclined, deep cargo hold.
            internal void Rill()
            {
                Body(Oil,Steel,Alloy,S(-4.95f,0,1.59f,-.63f,.69f),S(-3,0,1.98f,-.79f,.69f),
                    S(1.58f,0,1.96f,-.41f,.69f),S(1.76f,0,1.78f,.22f,.69f));
                for(int s=-1;s<=1;s+=2)
                {
                    Body(Tyre,Oil,Black,
                        S(-5,s*1.57f,.45f,-.58f,.27f),S(-4.52f,s*1.67f,.59f,-.84f,.27f),
                        S(1.72f,s*1.69f,.61f,-.84f,.27f),S(3.26f,s*1.74f,.53f,-.57f,.27f),
                        S(4.74f,s*1.68f,.18f,-.12f,.27f),S(5,s*1.65f,.051f,.13f,.27f));
                    Body(Pearl,Frost,Chalk,
                        S(-4.99f,s*1.57f,.41f,.26f,.73f),S(-4.50f,s*1.67f,.545f,.26f,.83f),
                        S(-1.77f,s*1.69f,.54f,.26f,.84f),S(-1.34f,s*1.69f,.54f,.26f,.70f),
                        S(1.85f,s*1.69f,.54f,.26f,.70f),S(2.28f,s*1.7f,.55f,.26f,.96f,.17f),
                        S(2.97f,s*1.73f,.52f,.26f,.99f,.17f),S(3.82f,s*1.72f,.393f,.26f,.79f,.135f),
                        S(4.72f,s*1.68f,.166f,.26f,.49f),S(4.99f,s*1.65f,.05f,.26f,.34f));
                    Vector3 a=P(s*2.103f,.43f,3.91f), b=P(s*1.863f,.35f,4.67f);
                    M.Beam(a,b,.057f,.098f,Oil);
                    M.Beam(a+X(s*.03f),b+X(s*.03f),.022f,.05f,Lamp);
                    Bollard(P(s*1.68f,.967f,2.61f),Nickel);
                    RailRun(P(s*2.01f,.695f,-1.42f),P(s*2.01f,.695f,1.84f),4,.56f,Nickel);
                    RailRun(P(s*2.01f,.805f,-4.60f),P(s*2.01f,.825f,-1.78f),3,.41f,Nickel);
                    var leg=P(s*.99f,.69f,1.2f);
                    Block(leg+Y(.075f),P(.55f,.15f,.8f),Steel);
                    M.Beam(leg-Z(.29f)+Y(.10f),leg+Y(.63f),.29f,.25f,Frost);
                    M.Beam(leg+Z(.29f)+Y(.10f),leg+Y(.63f),.29f,.25f,Pearl);
                    Pin(Arm+X(s*.99f),.20f,.14f,Nickel);
                    if(far) continue;
                    for(int j=0;j<5;j++)
                    {
                        float z=-4.16f+j*1.27f;
                        Wire(P(s*2.239f,.366f,z),P(s*2.239f,.59f,z),.012f,Seal);
                        Stud(P(s*2.233f,.53f,z+.055f),X(s),.027f,Steel);
                    }
                    for(int j=0;j<6;j++)
                        M.Box(s*2.236f,.53f,-3.29f+j*.113f,.044f,.145f,.071f,Oil);
                    M.Beam(P(s*1.40f,.82f,-2.31f),P(s*1.21f,1.47f,-1.21f),.22f,.28f,Frost);
                }
                var c=P(0,.70f,.70f);
                var low=Loop(c,.59f,.56f);
                var high=Loop(c+Y(.58f),.865f,.814f);
                var lip=Loop(c+Y(.577f),.818f,.769f);
                var well=Loop(c+Y(.065f),.54f,.509f);
                Band(low,high,Steel); Band(high,lip,Nickel); Band(lip,well,Alloy); Cap(well,c+Y(.065f),Seal);
                Rim(high,.021f,Nickel);
                // Hollow tilted pearl frame. No permanent painted ore.
                Block(P(0,1.023f,-1.62f),P(2.01f,.665f,1.54f),Ink,.17f);
                var sole=Loop(P(0,1.125f,-1.63f),1.04f,.79f);
                var shoulder=Loop(P(0,1.795f,-1.63f),1.492f,1.135f,.25f);
                var trim=Loop(P(0,1.976f,-1.63f),1.305f,1.001f,.25f);
                var throat=Loop(P(0,1.963f,-1.63f),1.133f,.894f,.25f);
                var floor=Loop(P(0,1.265f,-1.63f),.945f,.694f);
                Band(sole,shoulder,Pearl); Band(shoulder,trim,Frost); Band(trim,throat,Chalk);
                Band(throat,floor,Oil); Cap(floor,P(0,1.265f,-1.63f),Black);
                if(!far) Rim(throat,.019f,Steel);
                Outfeed(RillChute,Alloy);
                Heel(false);
            }

            // A curved glass heel around a visible pump and strainer. A single
            // layer of glazing, independent of the opaque gasket and hoops.
            internal void Heel(bool glass)
            {
                int count=N(16,10,6);
                Vector3 Rib(float z,int i,float radius)
                {
                    float t=Mathf.PI*i/count;
                    return P(-1.525f*radius*Mathf.Cos(t),.92f+1.481f*radius*Mathf.Sin(t),z);
                }
                if(glass)
                {
                    for(int i=0;i<count;i++)
                    {
                        Vector3 a=Rib(-4.615f,i,.92f),b=Rib(-4.615f,i+1,.92f),
                            c=Rib(-2.41f,i+1,1),d=Rib(-2.41f,i,1);
                        M.Quad(a,d,c,b,Pane);
                        M.Triangle(P(0,.92f,-4.615f),a,b,Pane);
                        M.Triangle(P(0,.92f,-2.41f),c,d,Pane);
                    }
                    return;
                }
                Block(P(0,.794f,-3.52f),P(3.14f,.328f,2.36f),Pearl,.18f);
                for(int k=0;k<3;k++)
                {
                    float u=k*.5f, z=Mathf.Lerp(-4.613f,-2.41f,u),r=.92f+u*.08f;
                    if(k==1 && far) continue;
                    for(int i=0;i<count;i++)
                        Wire(Rib(z,i,r),Rib(z,i+1,r),k==2 ? .073f : .034f,k==2 ? Pearl : Ink);
                }
                for(int s=-1;s<=1;s+=2)
                {
                    M.Beam(Rib(-4.615f,s<0 ? 0 : count,.92f),Rib(-2.41f,s<0 ? 0 : count,1),.086f,.099f,Blue);
                    Block(P(s*.608f,1.316f,-3.43f),P(.731f,.729f,1.553f),Ink,.117f);
                    if(far) continue;
                    Vent(P(s*.61f,1.3f,-2.64f),.62f,.44f,4,Steel);
                    Rod(P(s*.742f,1.737f,-4.20f),P(s*.742f,1.737f,-2.75f),.11f,Alloy);
                    for(int i=0;i<3;i++)
                    {
                        float z=-4.08f+i*.54f;
                        M.Drum(P(s*1.126f,1.22f,z),.118f,.096f,.53f,Steel,12);
                        M.Drum(P(s*1.126f,1.515f,z),.117f,.113f,.063f,Blue,12);
                    }
                    M.Box(s*.978f,1.62f,-3.40f,.032f,.040f,1.195f,Wick);
                }
                M.Beam(P(0,2.204f,-4.615f),P(0,2.315f,-2.399f),.147f,.127f,Blue);
                M.Drum(P(0,1.504f,-3.31f),.337f,.276f,1.072f,Blue,round);
            }

            // Local origin is the shoulder axle. The double-ended ram, return
            // hose, dipper and slotted bucket pitch as one rigid transfer link.
            internal void Wishbone()
            {
                var apex=P(0,1.276f,1.434f); var knuckle=P(0,.447f,2.78f);
                for(int s=-1;s<=1;s+=2)
                {
                    var basePin=X(s*.794f); var elbow=P(s*.74f,.884f,.52f);
                    var top=apex+X(s*.316f); var fork=knuckle+X(s*.465f);
                    M.Beam(basePin,elbow,.195f,.20f,Bronze);
                    M.Beam(elbow,top,.173f,.21f,Bronze);
                    M.Beam(top,fork,.157f,.145f,Bronze);
                    Pin(elbow,.13f,.128f,Copper);
                    Ram(elbow+Y(.07f),top+Y(.104f),.072f,Iron);
                    Ram(top+Y(.067f),fork+Y(.031f),.066f,Oil);
                    if(!far)
                    {
                        M.Cable(basePin+X(-s*.06f),top+Y(.115f),-.29f,.031f,Black,7);
                        M.Beam(fork,fork+P(s*.174f,-.347f,.054f),.087f,.132f,Steel);
                    }
                }
                Pin(apex,.449f,.146f,Bronze); Pin(knuckle,.63f,.109f,Nickel);
                var lip=RillMouth;
                // Two separate curved sides meet at a narrow drain slot. Cross
                // strips bridge spaced ribs; the holes show through to the water.
                for(int s=-1;s<=1;s+=2)
                {
                    Vector3 V(float t,float depth)
                    {
                        float a=Mathf.PI*.5f*t;
                        return lip+P(s*(.013f+.71f*Mathf.Sin(a)),.82f*(1-Mathf.Cos(a)),depth);
                    }
                    int cols=N(9,6,3), rows=N(9,6,3);
                    for(int i=0;i<cols;i++)
                    {
                        float t=(float)i/cols,u=(i+1f)/cols;
                        for(int j=0;j<=rows;j++)
                        {
                            float d=Mathf.Lerp(-.51f,.51f,(float)j/rows);
                            M.Beam(V(t,d),V(u,d),far ? .26f : .052f,.046f,(j==0||j==rows) ? Alloy : Steel);
                        }
                        if(!far) M.Beam(V(t,-.54f),V(t,.54f),.062f,.046f,Alloy);
                    }
                    M.Beam(V(1,-.54f),V(1,.54f),.062f,.071f,Nickel);
                    for(int j=-1;j<=1;j+=2)
                    {
                        Vector3 a=V(1,j*.492f),b=knuckle+X(s*.563f);
                        M.Beam(a,b,.107f,.099f,Alloy);
                    }
                    M.Beam(V(0,-.563f),V(0,.563f),.023f,.065f,Steel);
                }
            }

            // FS-N02 · Beachcomb. A worn slate sole, bronze pivot, flanking
            // low radiators and an aft bin narrowing towards the loading end.
            internal void Beachcomb()
            {
                Body(Coal,Iron,Black,S(-5,0,1.60f,-.59f,.175f),S(-4.43f,0,1.97f,-.80f,.18f),
                    S(-1.27f,0,2.25f,-.85f,.18f),S(.88f,0,2.23f,-.61f,.18f),S(1.445f,0,1.44f,-.196f,.18f));
                Body(Cream,Slate,Cream,S(-5,0,1.61f,.164f,.275f),S(-4.43f,0,1.97f,.165f,.275f),
                    S(-1.27f,0,2.26f,.165f,.275f),S(.88f,0,2.24f,.165f,.275f),S(1.423f,0,1.41f,.165f,.275f));
                Body(Iron,Slate,Steel,S(-5,0,1.61f,.266f,.59f),S(-4.43f,0,1.99f,.266f,.65f),
                    S(-1.27f,0,2.295f,.266f,.68f),S(.88f,0,2.28f,.266f,.61f),S(1.405f,0,1.41f,.266f,.52f));
                // High trunnions carry the screen. Keep the pin axis fixed
                // while the return links rise over the full-width deck.
                var cap=P(0,1.34f,.08f);
                M.Drum(cap-Y(.445f),.534f,.428f,.55f,Iron,round);
                M.Drum(cap-Y(.226f),.453f,.48f,.254f,Bronze,round);
                M.Drum(cap-Y(.105f),.475f,.468f,.105f,Steel,round);
                M.Drum(cap-Y(.058f),.446f,.439f,.068f,Copper,round);
                M.Drum(cap-Y(.022f),.357f,.345f,.044f,Iron,round);
                M.Drum(cap-Y(.017f),.323f,.314f,.037f,Copper,round);
                M.Drum(cap-Y(.012f),.155f,.149f,.033f,Bronze,round);
                // Extend the stepped gearbox to the cross-shaft. The open
                // bore and separate axle stay on opposite sides of the hinge.
                Body(Iron,Steel,Slate,
                    S(.244f,0,.361f,.711f,1.124f),S(.608f,0,.359f,.676f,1.131f),
                    S(1.065f,0,.269f,.774f,1.063f,.056f,.072f));
                M.Pipe(P(-.285f,.92f,1.065f),P(.285f,.92f,1.065f),.139f,Oil,round);
                for(int side=-1;side<=1;side+=2)
                {
                    var shoe=P(side*.209f,.92f,1.116f);
                    M.Beam(shoe,shoe+Z(.154f),.112f,.156f,Steel);
                    Pin(shoe,.079f,.082f,Copper);
                    if(!far) Ram(P(side*.324f,.945f,.443f),P(side*.391f,.945f,1.233f),.064f,Copper);
                }
                M.Beam(cap-Y(.27f),P(0,1.015f,-1.24f),.285f,.183f,Iron);
                for(int s=-1;s<=1;s+=2)
                {
                    var fan=P(s*.543f,1.081f,-.046f);
                    // Mirror the camber as well as the fold positions on both wings.
                    // Each rib rises out of a short collar and flares into the foil.
                    Vector3 u=P(s*1.401f,.063f,-.176f), v=P(0,.283f,-1.409f);
                    Fan(fan,u,v,68,9,true);
                    M.Drum(fan-Y(.061f),.184f,.157f,.144f,Steel,round);
                    M.Drum(fan+Y(.025f),.125f,.112f,.062f,Bronze,round);
                    M.Beam(fan,cap-Y(.264f),.163f,.198f,Iron);
                    var pivot=Rake+X(s*1.147f);
                    var step=P(s*1.992f,.595f,.207f);
                    var shoulder=P(s*1.88f,1.215f,.41f);
                    var wrist=P(s*1.227f,1.155f,.725f);
                    M.Beam(step,shoulder,.208f,.292f,Iron);
                    M.Beam(shoulder,wrist,.262f,.237f,Steel);
                    M.Beam(wrist,pivot,.198f,.206f,Iron);
                    M.Beam(pivot,cap+P(s*.273f,-.275f,.016f),.217f,.198f,Steel);
                    Pin(pivot,.229f,.157f,Bronze);
                    Pin(step+Y(.117f),.151f,.121f,Copper);
                    Pin(shoulder,.175f,.158f,Bronze);
                    Pin(wrist,.169f,.133f,Copper);
                    Ram(wrist-X(s*.115f),cap+P(s*.405f,-.24f,.076f),.074f,Copper);
                    if(!far)
                    {
                        Ram(step+X(-s*.144f),wrist-X(s*.137f),.078f,Copper);
                        for(int i=0;i<14;i++)
                        {
                            float z=-4.365f+.375f*i;
                            float xx=1.886f+Mathf.Clamp01((z+4.41f)/3.1f)*.275f;
                            Stud(P(s*xx,.659f,z),Y(1),.029f,Brass);
                        }
                    }
                    for(int i=0;i<2;i++)
                    {
                        var post=P(s*(i==0 ? .703f : 1.326f),.616f,i==0 ? -1.605f : -3.456f);
                        M.Beam(post,post+P(-s*.148f,.524f,.064f),.171f,.206f,Oil);
                        Pin(post+P(-s*.148f,.524f,.064f),.202f,.116f,Bronze);
                    }
                }
                var centre=TubCentre;
                var baseRing=Tub(.865f,-.534f); var top=Tub(1,0); var inside=Tub(.93f,.012f); var pit=Tub(.79f,-.434f);
                Band(baseRing,top,Steel); Band(top,inside,Alloy); Band(inside,pit,Iron);
                Cap(pit,centre-Y(.434f),Coal); Cap(baseRing,centre-Y(.534f),Iron,false);
                Rim(top,.033f,Nickel);
                Outfeed(BeachChute,Bronze);
                if(near) for(int i=0;i<top.Length;i++) Stud(top[i],Y(1),.037f,Bronze);
            }

            private static Vector3[] Tub(float scale,float lift)
            {
                var a=new[]{P(.29f,0,1.538f),P(.44f,0,1.395f),P(1.269f,0,-1.181f),P(1.234f,0,-1.392f),
                    P(.977f,0,-1.52f),P(-.977f,0,-1.52f),P(-1.234f,0,-1.392f),P(-1.269f,0,-1.181f),
                    P(-.44f,0,1.395f),P(-.29f,0,1.538f)};
                for(int i=0;i<a.Length;i++)
                    a[i]=TubCentre+scale*a[i]+Y(lift-.167f*scale*a[i].z);
                return a;
            }
            private static Vector3 Jaw(float a,float radius,float lift)
            {
                float x=Mathf.Sin(a)*radius;
                float z=3.38f-2.104f*Mathf.Cos(a)*(radius/2.05f);
                return P(x,-.275f+.115f*Mathf.Cos(a)+lift,z);
            }

            private static Vector3 CatchScreen(float t,float f)
            {
                var joint=Jaw(Mathf.Asin(t*.986f),2.04f,-.065f);
                return Vector3.Lerp(joint,P(joint.x,RakeMouth.y+.146f*t*t,RakeMouth.z+.215f*t*t),f);
            }

            internal void Crescent()
            {
                // Two travelling knuckles carry a bowed cutting edge and open
                // screening bed. Pivot X passes through both fixed bronze pins.
                int n=N(28,18,10);
                for(int s=-1;s<=1;s+=2)
                {
                    Vector3 pivot=X(s*1.147f), elbow=P(s*1.746f,.041f,.651f),end=Jaw(s*1.044f,2.082f,.127f);
                    M.Beam(pivot,elbow,.163f,.184f,Iron); M.Beam(elbow,end,.19f,.178f,Steel);
                    Pin(elbow,.14f,.117f,Bronze); Pin(end,.142f,.125f,Copper);
                    Ram(pivot+X(-s*.241f),end-X(s*.106f),.083f,Copper);
                    var brace=Jaw(s*.36f,2.08f,.132f);
                    M.Beam(X(s*.245f),brace,.181f,.117f,Steel);
                    M.Drum(brace+Y(.068f),.101f,.095f,.083f,Bronze,round);
                    if(!far) M.Beam(X(s*.948f),X(s*.246f),.12f,.149f,Slate);

                    // The cheeks sweep forward with the rake. Leave the central
                    // perforated radial bed and the actuator slot open.
                    Body(Iron,Slate,Steel,
                        S(-.331f,s*1.931f,.302f,-.224f,-.089f,.033f,.038f),
                        S(.045f,s*1.602f,.642f,-.243f,.043f,.047f,.059f),
                        S(.721f,s*1.51f,.743f,-.319f,.069f),
                        S(1.615f,s*1.659f,.572f,-.369f,.034f),
                        S(2.371f,s*1.985f,.221f,-.431f,-.083f),
                        S(3.056f,s*2.037f,.155f,-.459f,-.112f),
                        S(3.289f,s*2.054f,.136f,-.494f,-.145f));
                    // One forged cutting tip in place of the box and spike.
                    Body(Copper,Bronze,Brass,
                        S(3.286f,s*2.054f,.136f,-.494f,-.145f),
                        S(3.42f,s*2.078f,.105f,-.531f,-.251f,.064f,.052f),
                        S(3.548f,s*2.101f,.058f,-.568f,-.391f,.037f,.028f),
                        S(3.639f,s*2.109f,.016f,-.576f,-.548f,.006f,.007f));
                }
                M.Beam(X(-1.13f),X(1.13f),.16f,.134f,Iron);
                for(int i=0;i<n;i++)
                {
                    float a=Mathf.PI*(i/(float)n-.5f),b=Mathf.PI*((i+1f)/n-.5f);
                    var l=Jaw(a,2.065f,0); var r=Jaw(b,2.065f,0);
                    M.Beam(l,r,.262f,.33f,Iron);
                    M.Beam(l+Y(.161f),r+Y(.161f),.224f,.039f,Slate);
                    if(i%4==2 && Mathf.Abs(Mathf.Abs(a)-.36f)>.17f)
                    {
                        M.Drum(l+Y(.192f),.078f,.068f,.07f,Bronze,round);
                        if(!far) M.Drum(l+Y(.228f),.044f,.039f,.008f,Oil,round);
                    }
                    Stud(l+Y(.183f),Y(1),.023f,Brass);
                }
                // Unfilled holes through both parts of the sieve. The open
                // rim drops exactly through Mouth when the head kneels.
                int bars=N(29,17,11);
                for(int i=0;i<=bars;i++)
                {
                    float t=i*2f/bars-1, angle=Mathf.Asin(t*.986f);
                    var mid=Jaw(angle,2.04f,-.065f);
                    Vector3 rear=P(mid.x*.785f,-.086f,.335f+1.35f*t*t);
                    Vector3 fore=CatchScreen(t,1);
                    M.Beam(mid,rear,near ? .092f : .139f,.064f,Steel);
                    M.Beam(mid,fore,near ? .067f : .104f,.073f,Iron);
                    if(i==0) continue;
                    float q=2f*(i-1)/bars-1;
                    Vector3 before=Jaw(Mathf.Asin(q*.986f),2.04f,-.065f);
                    Vector3 tail=P(before.x*.785f,-.086f,.335f+1.35f*q*q);
                    Vector3 tip=CatchScreen(q,1);
                    M.Beam(near ? tail : tail-Y(.015f),rear,.08f,.14f,Alloy);
                    M.Beam(tip,fore,.074f,.082f,Steel);
                }
                if(far) return;
                int strips=N(12,6,3);
                for(int i=1;i<strips;i++) for(int s=-1;s<=1;s+=2)
                {
                    float f=(float)i/strips;
                    Vector3 Row(float t)
                    {
                        Vector3 joint=Jaw(Mathf.Asin(t*.986f),2.04f,-.065f);
                        Vector3 p=s==1 ? P(joint.x,RakeMouth.y+.146f*t*t,RakeMouth.z+.215f*t*t)
                            : P(joint.x*.785f,-.086f,.335f+1.35f*t*t);
                        return Vector3.Lerp(joint,p,f)+Y(.025f);
                    }
                    for(int j=0;j<10;j++)
                        M.Beam(Row(j*.2f-1),Row((j+1)*.2f-1),.045f,.026f,Steel);
                }
            }

            // Dry bulk and wet gravel use the same cut. Offset caps break
            // straight highlight lines without per-frame mesh creation.
            private void Gravel(Vector3 p,float radius,int i)
            {
                // Fractured faces with an offset table rather than identical peaks.
                float a=i*2.399963f, twist=Mathf.Sin(i*3.597f);
                int n=N(6,5,4);
                var ring=new Vector3[n];
                var table=new Vector3[n];
                var cut=p+P(.17f*twist,.52f+.29f*Mathf.Sin(i*7.45f),.155f*Mathf.Cos(a))*radius;
                for(int j=0;j<n;j++)
                {
                    float phase=a+Tau*j/n;
                    float r=radius*(.895f+.105f*Mathf.Sin(j*4.25f+a));
                    ring[j]=Oval(p+Y(.021f*Mathf.Sin(i+j)),phase,.893f*r,r);
                    table[j]=Oval(cut+Y(radius*.114f*Mathf.Sin(phase)),phase+.144f,.54f*r,.656f*r);
                }
                uint tone=i%7==1 ? Soil : i%9==0 ? Slate : i%3==0 ? Iron : CoalOre;
                if(far)
                {
                    // Preserve coarse coverage without the close cut's extra band.
                    // Irregular table height and lean keep the small facets legible.
                    var ridge=cut+Y(.104f*radius);
                    Cap(ring,ridge,tone);
                    Cap(ring,p-Y(.59f*radius),Soil,false);
                    return;
                }
                Band(ring,table,tone);
                Cap(table,cut+Y(radius*.085f),tone);
                Cap(ring,p-Y(.65f*radius),Soil,false);
            }

            internal void Bulk()
            {
                var foot=Tub(.756f,-.434f);
                var crown=Tub(.81f,-.128f);
                for(int i=0;i<foot.Length;i++) {foot[i]-=BeachHold; crown[i]-=BeachHold;}
                Band(foot,crown,Soil);
                Cap(foot,PitCentre-BeachHold,Coal,false);
                Cap(crown,TubCentre-BeachHold,CoalOre);
                int rows=N(15,13,12);
                int k=0;
                for(int i=0;i<rows;i++)
                {
                    float t=(i+.5f)/rows;
                    float z=Mathf.Lerp(-1.094f,1.08f,t);
                    float width=.615f-.31f*z;
                    int columns=Mathf.Max(2,Mathf.RoundToInt(width*rows*.87f));
                    for(int j=0;j<columns;j++,k++)
                    {
                        float x=width*((j+.5f+.218f*Mathf.Sin(k*4.81f))*2/columns-1);
                        float h=-.167f*z-.104f*Mathf.Max(Mathf.Abs(x)/width,Mathf.Abs(z))+.038f*Mathf.Sin(k*3.87f);
                        Gravel(TubCentre-BeachHold+P(x,h,z+.045f*Mathf.Cos(4.137f*k)),N(111,127,140)*.001f+.031f*Mathf.Cos(k*2.65f),k);
                    }
                }
            }

            internal void IntakeLoad()
            {
                // A continuously supported gravel bed follows the same
                // curved bars. End short of the blade and inner rim.
                int strips=N(28,18,10);
                Vector3[] Section(float t)
                {
                    // Shorten the gravel bed near both returns. The oblique
                    // shoulder of the crescent otherwise cuts into the load.
                    var a=CatchScreen(t,.16f+.347f*t*t)+Y(.031f);
                    var b=CatchScreen(t,.986f)+Y(.031f);
                    float rise=.166f+.101f*(1-t*t);
                    return new[]{a,b,b+Y(.094f),CatchScreen(t,.605f)+Y(rise),a+Y(.127f)};
                }
                var prev=Section(-.862f);
                for(int i=1;i<4;i++) M.Triangle(prev[0],prev[i],prev[i+1],Soil);
                for(int i=1;i<=strips;i++)
                {
                    var next=Section(.862f*(2f*i/strips-1));
                    for(int j=0;j<5;j++)
                    {
                        int l=(j+1)%5;
                        M.Quad(prev[j],next[j],next[l],prev[l],j<2 ? Soil : CoalOre);
                    }
                    prev=next;
                }
                for(int i=1;i<4;i++) M.Triangle(prev[0],prev[i+1],prev[i],Soil);
                int columns=N(24,21,19), k=0;
                for(int i=0;i<columns;i++)
                {
                    float t=.806f*(2f*i/(columns-1)-1);
                    int rows=Mathf.Max(2,Mathf.RoundToInt(N(9,8,7)*(1-.57f*t*t)));
                    for(int j=0;j<rows;j++,k++)
                    {
                        float start=.219f+.374f*t*t;
                        float f=Mathf.Lerp(start,.93f,(j+.51f+.34f*Mathf.Cos(k*5.44f))/rows);
                        float h=.141f+(.118f-.067f*t*t)*Mathf.Sin((f-.21f)*4.38f)+.039f*Mathf.Cos(k*4.1f);
                        Gravel(CatchScreen(t+.031f*Mathf.Sin(k*2.41f),f)+Y(h),N(121,140,154)*.001f+.044f*Mathf.Sin(k*1.72f),k);
                    }
                }
            }

            // Shared cargo, never fused into a hull. A compact body beneath
            // individual cut mineral nodules keeps the load legible in silhouette.
            internal void Nodules()
            {
                var baseRing=Loop(P(0,-.394f,0),.493f,.59f);
                var shoulder=Loop(P(0,.192f,0),.593f,.631f);
                var crown=Loop(P(0,.413f,-.087f),.36f,.389f);
                Band(baseRing,shoulder,Soil); Band(shoulder,crown,CoalOre);
                Cap(crown,P(0,.452f,-.076f),Iron); Cap(baseRing,P(0,-.394f,0),Soil,false);
                int count=N(91,38,14);
                for(int i=0;i<count;i++)
                {
                    float t=Mathf.Sqrt((i+.5f)/count);
                    float a=2.399963f*i;
                    Vector3 p=P(.568f*t*Mathf.Cos(a),.476f-.201f*t*t,.607f*t*Mathf.Sin(a)-.061f);
                    float r=(.109f+.029f*Mathf.Cos(i*1.742f))*N(100,129,158)*.01f;
                    uint c=i%9==1 ? Rust : i%5==0 ? Auburn : i%4==0 ? Slate : CoalOre;
                    int sides=N(6,5,4);
                    var v=new Vector3[sides];
                    for(int j=0;j<sides;j++)
                        v[j]=Oval(p+Y(.024f*Mathf.Sin(i+j)),a+Tau*j/sides,.876f*r,r);
                    Cap(v,p+P(.031f,.90f*r,.013f),c);
                    Cap(v,p-Y(r),i%3==0 ? Soil : Iron,false);
                }
            }

            // CU-N03 · Cutwater. The split forefoot is open all the way to
            // the water. A single cradle traverses on a low porcelain race.
            internal void Cutwater()
            {
                Body(Tyre,Black,Oil,
                    S(-5.75f,0,1.49f,-.50f,.32f),S(-4.97f,0,1.92f,-.77f,.32f,.08f,.47f),
                    S(-1.72f,0,2,-.83f,.349f,.08f,.52f),S(1.34f,0,1.841f,-.77f,.384f,.07f,.54f),
                    S(3.27f,0,1.393f,-.515f,.402f),S(3.71f,0,1.166f,-.235f,.377f));
                Body(Frost,Pearl,Chalk,
                    S(-5.75f,0,1.48f,.312f,.749f),S(-4.97f,0,1.913f,.31f,.974f,.234f),
                    S(-1.72f,0,1.99f,.335f,.806f),S(.044f,0,1.89f,.361f,.937f,.235f),
                    S(1.07f,0,1.85f,.362f,1.07f,.31f),S(2.48f,0,1.601f,.375f,1.043f,.321f),
                    S(3.69f,0,1.159f,.373f,.785f,.241f));
                for(int s=-1;s<=1;s+=2)
                {
                    Body(Tyre,Oil,Black,
                        S(3.035f,s*.935f,.472f,-.493f,.387f),S(3.695f,s*.869f,.366f,-.397f,.379f),
                        S(5.12f,s*.755f,.226f,.007f,.365f),S(5.75f,s*.682f,.041f,.318f,.388f));
                    Body(Frost,Pearl,Chalk,
                        S(3.01f,s*.914f,.521f,.379f,.806f,.184f),S(3.69f,s*.87f,.376f,.379f,.774f,.14f),
                        S(5.11f,s*.755f,.223f,.358f,.488f),S(5.748f,s*.682f,.04f,.379f,.419f));
                    // Stressed outer hoop over a recessed working bay. Preserve
                    // the triangular daylight below it, including the far model.
                    Vector3 aft=P(s*1.733f,.819f,-4.427f),shoulder=P(s*1.426f,1.963f,-3.018f),
                        forward=P(s*1.678f,.816f,-1.089f);
                    M.Beam(aft,shoulder,.267f,.319f,Frost);
                    M.Beam(shoulder,forward,.246f,.285f,Pearl);
                    M.Beam(shoulder,shoulder+Z(.913f),.187f,.213f,Chalk);
                    M.Beam(aft,forward,.173f,.081f,Nickel);
                    M.Beam(P(s*1.082f,.936f,-4.459f),P(s*1.119f,.871f,-1.528f),.188f,.347f,Ink);
                    M.Beam(P(s*1.712f,.891f,-.141f),P(s*1.662f,.991f,.712f),.181f,.116f,Oil);
                    if(!far)
                    {
                        for(int i=0;i<8;i++)
                        {
                            float t=(i+.5f)/8;
                            var pos=Vector3.Lerp(P(1.856f*s,.58f,-4.971f),P(1.884f*s,.576f,-4.15f),t);
                            M.Box(pos.x,pos.y,pos.z,.129f,.19f,.073f,Black,7*s);
                        }
                        Block(P(s*.617f,.783f,-5.186f),P(.566f,.289f,.645f),Seal);
                        for(int i=0;i<5;i++)
                            M.Box(s*.617f,.955f,-5.398f+.089f*i,.495f,.044f,.055f,Oil);
                        for(int i=0;i<6;i++)
                        {
                            float z=1.18f+i*.371f;
                            float x=Mathf.Lerp(1.835f,1.476f,(z-1.18f)/1.855f);
                            Stud(P(s*x,.594f,z),X(s),.023f,Steel);
                        }
                        M.Beam(aft+Y(.072f),shoulder+Y(.139f),.04f,.035f,Nickel);
                        Rod(P(s*1.194f,.851f,-3.216f),P(s*1.194f,1.556f,-3.206f),.112f,Alloy);
                        M.Beam(P(s*1.186f,1.394f,-3.168f),P(s*1.186f,.884f,-2.186f),.119f,.089f,Oil);
                    }
                }
                Visor(false); Race(Twin,true);
            }
            internal void Visor(bool glass)
            {
                // Four windshield facets meet along the actual ridge here.
                // The frames and glass use these same endpoints at every LOD.
                var foot=new[]{P(-1.341f,.912f,-.411f),P(-.806f,.935f,.047f),P(0,.951f,.195f),
                    P(.806f,.935f,.047f),P(1.341f,.912f,-.411f)};
                var top=new[]{P(-1.221f,1.94f,-2.79f),P(-.821f,1.988f,-2.016f),P(0,2.041f,-1.857f),
                    P(.821f,1.988f,-2.016f),P(1.221f,1.94f,-2.79f)};
                for(int i=0;i<4;i++)
                    if(glass) M.Quad(foot[i],foot[i+1],top[i+1],top[i],Pane);
                    else
                    {
                        M.Beam(foot[i],foot[i+1],.063f,.074f,Ink);
                        M.Beam(top[i],top[i+1],.139f,.124f,Chalk);
                    }
                for(int s=-1;s<=1;s+=2)
                {
                    int i=s<0 ? 0 : 4;
                    Vector3 heel=P(s*1.221f,.818f,-3.327f);
                    if(glass)
                    {
                        if(s>0) M.Triangle(foot[i],heel,top[i],Pane);
                        else M.Triangle(foot[i],top[i],heel,Pane);
                    }
                    else
                    {
                        M.Beam(foot[i],top[i],.093f,.087f,Ink);
                        M.Beam(top[i],heel,.126f,.18f,Pearl);
                        M.Beam(foot[i],heel,.085f,.121f,Blue);
                        M.Beam(P(s*1.368f,.914f,-.439f),P(s*1.456f,.878f,-1.218f),.152f,.168f,Frost);
                    }
                }
                if(glass) return;
                for(int i=1;i<4;i++) Wire(foot[i],top[i],i==2 ? .024f : .041f,Ink);
                Body(Frost,Pearl,Chalk,S(-4.161f,0,1.195f,1.895f,1.987f),
                    S(-3.108f,0,1.47f,1.821f,2.178f,.135f),S(-2.631f,0,1.339f,1.908f,2.205f),
                    S(-2.016f,0,.857f,1.945f,2.12f),S(-1.85f,0,.178f,1.979f,2.082f));
                Body(Seal,Ink,Oil,S(-4.623f,0,.828f,.884f,1.142f),S(-3.375f,0,1.18f,.791f,1.957f),
                    S(-2.921f,0,1.162f,.812f,1.926f));
                Body(Blue,Ink,Blue,S(-3.074f,0,1.207f,.77f,.887f),
                    S(-1.626f,0,1.286f,.79f,.943f),S(.107f,0,.958f,.889f,.959f));
                if(far) return;
                for(int s=-1;s<=1;s+=2)
                {
                    Block(P(s*.57f,1.191f,-2.4f),P(.591f,.749f,.416f),Ink,.098f);
                    M.Prism(P(s*.553f,1.115f,-1.175f),P(.742f,.316f,.187f),Blue,Quaternion.Euler(-22,0,0));
                    M.Prism(P(s*.553f,1.125f,-1.085f),P(.597f,.208f,.024f),Screen,Quaternion.Euler(-22,0,0));
                    M.Beam(P(s*.537f,2.128f,-3.68f),P(s*.537f,2.19f,-2.555f),.127f,.052f,Alloy);
                    M.Box(s*1.037f,1.816f,-2.74f,.19f,.031f,.144f,Wick);
                }
            }
            private void Race(Vector3 bearing,bool cu)
            {
                var c=bearing;
                M.Drum(c-Y(.196f),.909f,.831f,.316f,cu ? Seal : Coal,round);
                M.Drum(c-Y(.065f),.816f,.797f,.083f,cu ? Frost : Bronze,round);
                M.Drum(c-Y(.027f),.688f,.683f,.057f,Oil,round);
                if(far) return;
                M.Arc(c-Y(.006f),.701f,.749f,.039f,cu ? Nickel : Brass,0,Tau,N(36,20,12));
                for(int j=0;j<16;j++) Stud(c+ValleyMesh.Radial(j*Tau/16)*.776f-Y(.022f),Y(1),.028f,Steel);
            }
            // The stationary race stays on the hull. The rotating upper part
            // and its true muzzle sockets translate together on recoil.
            internal void Cradle(bool cu)
            {
                M.Drum(Y(.071f),.575f,.544f,.141f,cu ? Oil : Copper,round);
                if(cu)
                {
                    Body(Frost,Pearl,Chalk,S(-.74f,0,.285f,.168f,.286f),
                        S(-.398f,0,.577f,.081f,.497f,.115f),S(.24f,0,.541f,.144f,.544f),
                        S(.497f,0,.423f,.204f,.46f));
                    Block(P(0,.296f,.515f),P(.602f,.237f,.062f),Oil,.044f,.011f);
                    for(int s=-1;s<=1;s+=2)
                    {
                        Rod(P(s*.49f,.311f,-.021f),P(s*.578f,.311f,-.021f),.091f,Steel);
                        Stud(P(s*.579f,.311f,-.021f),X(s),.055f,Black);
                        Bore(P(s*Tube.x,Tube.y,Tube.z),.507f,.083f,Nickel);
                    }
                    if(!far) Block(P(0,.533f,.048f),P(.46f,.045f,.307f),Frost,.06f,.01f);
                }
                else
                {
                    Pin(P(0,.328f,0),.268f,.183f,Bronze);
                    for(int s=-1;s<=1;s+=2)
                    {
                        M.Beam(P(s*.21f,.119f,-.279f),P(s*.21f,.37f,0),.128f,.114f,Iron);
                        M.Beam(P(s*.172f,.326f,-.048f),P(s*.113f,.35f,.838f),.061f,.104f,Bronze);
                        if(!far) Ram(P(s*.14f,.204f,.015f),P(s*.12f,.288f,.728f),.046f,Umber);
                    }
                    Block(P(0,.338f,.162f),P(.279f,.214f,.746f),Coal);
                    Bore(Emitter,.362f,.079f,Brass);
                }
            }
            private void Bore(Vector3 lip,float start,float radius,uint metal)
            {
                Vector3 A(float z) => P(lip.x,lip.y,z);
                int count=N(18,12,8);
                M.Pipe(A(start),lip-Z(.081f),radius*1.056f,Iron,count,.87f);
                M.Pipe(lip-Z(.144f),lip,radius,Oil,count,.94f,false);
                if(!far)
                {
                    M.Pipe(A(start+.051f),A(start+.326f),radius*1.239f,Seal,count);
                    M.Pipe(A(start+.286f),A(start+.34f),radius*1.251f,metal,count);
                    M.Pipe(lip-Z(.176f),lip-Z(.143f),radius*1.129f,metal,count);
                    M.Pipe(lip-Z(.812f),lip-Z(.775f),radius*1.038f,Steel,count);
                }
                for(int i=0;i<count;i++)
                {
                    Vector3 Radial(int j) => P(Mathf.Cos(Tau*j/count),Mathf.Sin(Tau*j/count),0)*radius;
                    var a=Radial(i); var b=Radial(i+1);
                    var u=lip+.664f*a; var v=lip+.664f*b;
                    M.Quad(u,lip+.94f*a,lip+.94f*b,v,metal);
                    M.Quad(u,v,v-Z(.085f),u-Z(.085f),Black);
                }
                M.Pipe(lip-Z(.083f),lip-Z(.079f),radius*.72f,Black,count);
            }

            // FS-N11 · Sundog. One continuous cutwater, chalk rubbing line,
            // staggered diagonal lames and a single swept starboard radiator.
            private static float BeamFS(float z)
            {
                if(z< -4.61f) return Mathf.Lerp(1.12f,1.584f,(z+5.75f)/1.14f);
                if(z< -2.145f) return Mathf.Lerp(1.584f,1.918f,(z+4.61f)/2.465f);
                if(z< .91f) return Mathf.Lerp(1.918f,1.894f,(z+2.145f)/3.055f);
                if(z<3.188f) return Mathf.Lerp(1.894f,1.38f,(z-.91f)/2.278f);
                if(z<4.845f) return Mathf.Lerp(1.38f,.614f,(z-3.188f)/1.657f);
                return Mathf.Lerp(.614f,.029f,(z-4.845f)/.905f);
            }
            internal void Sundog()
            {
                float[] zz={-5.75f,-4.61f,-2.145f,.91f,3.188f,4.845f,5.75f};
                float[] bottom={-.244f,-.567f,-.818f,-.88f,-.626f,-.153f,.547f};
                float[] stripe={.204f,.13f,.065f,.092f,.162f,.229f,.613f};
                float[] top={.783f,.753f,.79f,.792f,.794f,.81f,.908f};
                var keel=new Station[zz.Length];
                var chalk=new Station[zz.Length];
                var upper=new Station[zz.Length];
                for(int i=0;i<zz.Length;i++)
                {
                    float z=zz[i],w=BeamFS(z);
                    keel[i]=S(z,0,w*.946f,bottom[i],stripe[i]+.006f,.03f,.42f);
                    chalk[i]=S(z,0,w*.983f,stripe[i],stripe[i]+.133f,.026f,.022f);
                    upper[i]=S(z,0,w,stripe[i]+.126f,top[i],.048f,.055f);
                }
                Body(Black,Oil,Coal,keel); Body(Cream,Cream,Alloy,chalk); Body(Coal,Iron,Slate,upper);
                float Height(float z,float[] values)
                {
                    int i=1; while(i+1<zz.Length && zz[i]<z) i++;
                    return Mathf.Lerp(values[i-1],values[i],(z-zz[i-1])/(zz[i]-zz[i-1]));
                }
                for(int s=-1;s<=1;s+=2)
                {
                    int plates=N(22,18,10);
                    for(int i=0;i<plates;i++)
                    {
                        float z=-5.692f+10.254f*i/plates, dz=10.254f/plates;
                        float lean=.293f;
                        Vector3 Lame(float k,bool upperEnd,float extra)
                        {
                            float z0=z+dz*k+(upperEnd ? lean : 0);
                            float h=upperEnd ? Height(z0,top)-.03f : Height(z0,stripe)+.151f;
                            return P(s*(BeamFS(z0)+extra),h,z0);
                        }
                        Vector3 a=Lame(0,false,.014f),b=Lame(.991f,false,.044f),c=Lame(.991f,true,.044f),d=Lame(0,true,.014f);
                        if(s>0) Plate(a,d,c,b,i%3==1 ? Slate : Iron);
                        else Plate(a,b,c,d,i%3==1 ? Slate : Iron);
                        if(!far)
                        {
                            M.Beam(b,c,.044f,.048f,Coal);
                            Stud(Vector3.Lerp(d,a,.123f)+Z(.059f),X(s),.023f,Bronze);
                            Stud(Vector3.Lerp(c,b,.884f)-Z(.056f),X(s),.024f,Brass);
                        }
                        if(i%2==0)
                        {
                            Vector3 d0=d-X(s*.047f);
                            M.Box(d0.x,d0.y,d0.z,.124f,.115f,.123f,Copper);
                            Stud(d0+X(s*.06f),X(s),.026f,Brass);
                        }
                    }
                    Rod(P(s*.271f,.888f,-4.012f),P(s*.271f,.888f,.816f),.118f,Copper);
                    M.Beam(P(s*.251f,.817f,3.177f),P(s*.041f,.881f,5.529f),.057f,.037f,Umber);
                    if(far) continue;
                    for(int i=0;i<7;i++)
                    {
                        float z=-3.82f+i*.644f;
                        Rod(P(s*.271f,.888f,z),P(s*.271f,.888f,z+.091f),.146f,i%2==0 ? Oil : Bronze);
                    }
                    Wire(P(s*.51f,1.019f,-2.469f),P(s*.51f,1.019f,-.197f),.032f,Brass);
                    for(int j=0;j<3;j++)
                        Rod(P(s*.51f,.784f,-2.469f+j*1.136f),P(s*.51f,1.019f,-2.469f+j*1.136f),.037f,Copper);
                }
                Race(Single,false);
                M.Drum(P(.91f,.825f,.032f),.278f,.271f,.106f,Copper,round);
                M.Drum(P(.91f,.891f,.032f),.205f,.196f,.033f,Brass,round);
                Block(P(0,.939f,-3.45f),P(1.247f,.446f,2.22f),Oil,.19f);
                Rod(P(0,1.119f,-4.541f),P(0,1.119f,-2.31f),.291f,Iron);
                for(int i=0;i<4;i++)
                    Rod(P(0,1.119f,-4.51f+.634f*i),P(0,1.119f,-4.412f+.634f*i),.315f,Bronze);
                // One radiator only, never the paired Tideglass survey fans.
                Vector3 root=P(1.326f,.865f,-1.308f);
                M.Beam(root,P(.386f,.857f,-2.525f),.116f,.133f,Bronze);
                Fan(root,P(-.532f,.04f,-3.913f),P(-1.379f,1.562f,-.831f),82,12);
                if(!far)
                {
                    Block(P(-1.089f,.87f,-2.508f),P(.704f,.176f,2.633f),Iron);
                    for(int i=0;i<12;i++)
                        M.Box(-1.089f,.961f,-3.592f+i*.192f,.453f,.037f,.101f,Black,-12);
                    M.Beam(P(-.319f,.816f,-1.19f),P(-1.243f,.845f,-1.504f),.10f,.098f,Brass);
                }
            }

            // Both landing craft use the surveyed .75 m bank. Grooves are
            // below the walking plane, so a planted foot has one true surface.
            private void VehicleDeck(bool cu)
            {
                float hinge=Hinge(cu), aft=cu ? -8.34f : -7.94f, front=hinge-.016f;
                uint steel=cu ? Alloy : Iron;
                float half=cu ? 2.46f : 2.297f;
                Body(cu ? Frost : Iron,cu ? Seal : Coal,steel,
                    S(aft,0,half-.12f,.185f,Deck-.021f),
                    S(aft+.491f,0,half,.167f,Deck-.021f),
                    S(front,0,half,.291f,Deck-.021f));
                float length=front-aft;
                int bays=cu ? N(12,9,3) : N(16,10,4);
                int lanes=far ? 1 : cu ? 4 : 2;
                float w=half*2/lanes;
                for(int j=0;j<bays;j++)
                {
                    float z=aft+(j+.5f)*length/bays;
                    for(int i=0;i<lanes;i++)
                    {
                        float x=-half+(i+.5f)*w;
                        M.Box(x,Deck-.012f,z,w-.015f,.024f,length/bays-.018f,steel);
                        if(!near) continue;
                        for(int k=-1;k<=1;k+=2)
                            M.Box(x+k*(w*.5f-.068f),Deck-.003f,z-length/(2*bays)+.074f,.047f,.009f,.047f,Seal);
                    }
                }
                if(far) return;
                for(int s=-1;s<=1;s+=2)
                {
                    M.Box(s*2.134f,Deck+.003f,(front+aft)*.5f,.044f,.012f,length,cu ? Nickel : Bronze);
                    if(!near) continue;
                    for(int i=0;i<6;i++)
                    {
                        float z=-2.412f+i*1.742f;
                        Block(P(s*2.064f,Deck,z),P(.161f,.024f,.252f),cu ? Steel : Copper,.034f,.01f);
                        M.Box(s*2.064f,Deck+.012f,z,.058f,.006f,.121f,Black);
                    }
                }
                if(!cu)
                {
                    int ribs=N(138,47,0);
                    for(int i=0;i<ribs;i++)
                        M.Box(0,Deck+.002f,-4.681f+i*(front+4.681f)/ribs,4.07f,.009f,.023f,Slate);
                }
            }

            // A transverse stub axle on each stationary pontoon. No shaft crosses
            // the deck. Both lugs lie outside the 4 m clear walking corridor.
            private void Lug(bool cu,int side)
            {
                Vector3 p=P(side*2.386f,Deck,Hinge(cu));
                Block(p+Y(.045f),P(.342f,.379f,.453f),cu ? Frost : Iron);
                M.Pipe(p-X(side*.251f),p+X(side*.121f),.107f,Oil,round);
                M.Pipe(p-X(side*.204f),p-X(side*.138f),.163f,cu ? Nickel : Bronze,round);
                Stud(p+X(side*.16f),X(side),.074f,Steel);
                if(!far) Ram(p+P(side*.111f,.551f,-1.381f),p+P(side*.018f,.118f,-.079f),
                    .072f,cu ? Seal : Umber);
            }

            internal void Ramp(bool cu)
            {
                // Blueway lands closer to the bank than the service berth.
                // Allow 100 mm for yaw and final alignment at the outer rail.
                float bearing=RidgeCoast.FerryDistance*.001f-Hinge(cu)-.10f;
                uint skin=cu ? Alloy : Iron, edge=cu ? Nickel : Bronze;
                var profile=new List<Station>
                {
                    S(0,0,2.132f,.000f,.027f,.007f,.005f),
                    S(.194f,0,2.132f,-.103f,.036f,.013f,.015f),
                    S(cu ? bearing-.385f : 2.61f,0,2.132f,-.111f,.036f,.013f,.015f)
                };
                if(cu)profile.Add(S(bearing,0,2.132f,0,.036f,.009f,.011f));
                profile.Add(S(2.995f,0,2.132f,0,.034f,.009f,.011f));
                profile.Add(S(Run,0,2.132f,0,.013f,.004f,.003f));
                Body(skin,skin,edge,profile.ToArray());
                int bars=cu ? N(29,16,5) : N(49,21,7);
                for(int i=1;i<=bars;i++)
                {
                    float z=i*Run/(bars+1f);
                    float y=.038f-Mathf.Max(0,z-2.92f)*.021f;
                    M.Box(0,y,z,2*Free,.011f,far ? .053f : .029f,cu ? Nickel : Steel);
                }
                M.Box(0,.017f,Run-.041f,2*Free,.008f,.077f,edge);
                for(int s=-1;s<=1;s+=2)
                {
                    Vector3 root=X(s*Rail);
                    M.Pipe(root-X(.059f),root+X(.059f),.101f,Steel,round);
                    M.Box(s*Rail,.058f,1.92f,.116f,.073f,3.832f,edge);
                    M.Beam(root+P(0,.054f,3.785f),root+P(0,.024f,3.988f),.115f,.041f,edge);
                    if(cu)
                    {
                        RailRun(root+P(0,.088f,.165f),root+P(0,.088f,3.817f),4,.962f,Nickel);
                    }
                    else
                    {
                        M.Pipe(root+Z(.13f)+Y(.102f),root+Z(3.8f)+Y(.082f),.033f,Umber,round);
                        Vector3 roller=root+P(0,.094f,3.572f);
                        M.Pipe(roller-X(.056f),roller+X(.056f),.081f,Bronze,round);
                    }
                    if(near) for(int j=0;j<14;j++) Stud(root+P(0,.095f,.23f+j*.26f),Y(1),.019f,Oil);
                }
            }

            // One closed casting from aft to nose. The inboard return clears
            // the ram while the outer cheek rises continuously from the boot.
            private void BluewaySheer(int s)
            {
                // x = centre of sponson, w = half-beam. Seat remains the cap
                // height in the straight body. Rise pulls up the rolled crown.
                Vector3[] Ring(float z,float x,float w,float bottom,float seat,float rise,float reveal=0)
                {
                    float h=seat-bottom;
                    Vector3 At(float u,float v,float crest=0,float inner=0) =>
                        P(s*(x+w*u+reveal*inner),bottom+h*v+rise*crest,z);
                    return new[]{
                        At(.81f,0), At(1,.16f), At(1,.82f),
                        At(.941f,.934f,.31f), At(.824f,.99f,.58f),
                        At(.65f,1,.81f), At(.445f,1,.956f),
                        At(.236f,1,1), At(.031f,1,.991f),
                        // Roll a thin lip over the inboard ram pocket. The shoulder
                        // lands on a wide sill, then returns to the uncut hull.
                        At(-.176f,1,.969f), At(-.393f,1,.93f),
                        At(-.68f,1,.88f,.12f), At(-.76f,.95f,.791f,.49f),
                        At(-.84f,.884f,.716f,1.28f), At(-.89f,.81f,.65f,1.97f),
                        At(-1,.67f,.375f,2.21f), At(-1,.57f,.335f,1.91f),
                        At(-1,.45f,.335f), At(-1,.16f), At(-.81f,0)
                    };
                }
                var rows=new[]{
                    Ring(-8.441f,2.82f,.373f,.295f,1.051f,0),
                    Ring(-8.06f,2.866f,.691f,.306f,1.245f,0),
                    Ring(-7.411f,2.956f,.739f,.312f,1.318f,0),
                    Ring(4.78f,2.963f,.731f,.309f,1.324f,0),
                    Ring(5.08f,2.96f,.721f,.311f,1.318f,0),
                    Ring(5.207f,2.96f,.718f,.312f,1.282f,.103f,.012f),
                    Ring(5.277f,2.96f,.716f,.312f,1.256f,.452f,.022f),
                    Ring(5.324f,2.96f,.715f,.312f,1.24f,.813f,.033f),
                    Ring(5.362f,2.96f,.714f,.312f,1.232f,.924f,.044f),
                    Ring(5.436f,2.96f,.713f,.312f,1.219f,.996f,.082f),
                    Ring(5.58f,2.958f,.709f,.312f,1.191f,1.047f,.167f),
                    Ring(5.863f,2.954f,.705f,.311f,1.15f,1.07f,.278f),
                    Ring(6.306f,2.95f,.692f,.31f,1.096f,1.043f,.299f),
                    Ring(6.72f,2.946f,.679f,.309f,1.032f,.981f,.308f),
                    Ring(7.13f,2.94f,.663f,.308f,.957f,.882f,.298f),
                    Ring(7.49f,2.936f,.644f,.308f,.892f,.723f,.239f),
                    Ring(7.753f,2.931f,.628f,.308f,.821f,.555f,.196f),
                    Ring(7.994f,2.933f,.574f,.311f,.771f,.371f,.135f),
                    Ring(8.148f,2.934f,.497f,.314f,.722f,.244f,.06f),
                    Ring(8.292f,2.936f,.389f,.318f,.675f,.126f),
                    Ring(8.38f,2.937f,.288f,.321f,.642f,.067f),
                    Ring(8.427f,2.938f,.203f,.322f,.624f,.021f)
                };
                if(!near)
                {
                    // Retain the crest, the recess and the lamp seat even in silhouette LOD.
                    int[] stations=far ? new[]{0,1,2,3,5,7,10,12,14,16,18,20,21}
                        : new[]{0,1,2,3,4,5,7,8,10,11,12,13,14,15,16,17,18,19,20,21};
                    int[] arc=far ? new[]{0,1,2,5,7,10,11,12,13,14,15,16,17,18,19}
                        : new[]{0,1,2,4,5,7,9,11,12,13,14,15,16,17,18,19};
                    rows=Array.ConvertAll(stations,k=>Array.ConvertAll(arc,i=>rows[k][i]));
                }
                int count=rows[0].Length;
                int last=rows.Length-1;
                void CapEnd(int k,int direction)
                {
                    var row=rows[k];
                    var centre=(row[0]+row[count-1]+row[count/2]+row[count/2-1])*.25f;
                    for(int i=0;i<count;i++)
                        M.Triangle(centre,row[i],row[(i+count+direction*s)%count],Frost);
                }
                CapEnd(0,-1);
                CapEnd(last,1);
                Color32 swatch=((Color)new Color32((byte)((Pearl>>16)&255),(byte)((Pearl>>8)&255),(byte)(Pearl&255),0)).linear;
                for(int k=0;k<=last;k++)
                {
                    var row=rows[k];
                    for(int i=0;i<count;i++)
                    {
                        int next=(i+1)%count;
                        Vector3 across=(row[next]-row[i]).normalized+
                            (row[i]-row[(i+count-1)%count]).normalized;
                        Vector3 along=(rows[Math.Min(k+1,last)][i]-row[i]).normalized+
                            (row[i]-rows[Math.Max(k-1,0)][i]).normalized;
                        Vector3 n=Vector3.Cross(across,along).normalized*s;
                        int index=M.Add(row[i],n,swatch);
                        if(k==0) continue;
                        // Complete each cell after all four corners exist.
                        void Join(int a,int b)
                        {
                            if(s>0) M.Face(a-count,b-count,b,a);
                            else M.Face(b-count,a-count,a,b);
                        }
                        if(i>0) Join(index-1,index);
                        if(i==count-1) Join(index,index-count+1);
                    }
                }
            }

            // Sweep a rounded guard and the lamp profiles over their actual
            // contact paths. Coordinates are authored on the positive side.
            private void BluewayTrim(int s,Vector3[] path,float radius,float height,uint paint,bool lens)
            {
                int count=lens ? N(10,8,6) : N(14,10,8);
                int last=path.Length-1;
                Color32 tint=((Color)new Color32((byte)((paint>>16)&255),(byte)((paint>>8)&255),
                    (byte)(paint&255),(byte)(paint>>24))).linear;
                Vector3 Reflect(Vector3 p)=>P(s*p.x,p.y,p.z);
                int first=-1;
                var aft=new Vector3[count]; var fore=new Vector3[count];
                for(int k=0;k<=last;k++)
                {
                    Vector3 tangent=path[Math.Min(last,k+1)]-path[Math.Max(0,k-1)];
                    Vector3 outboard=Vector3.Cross(Vector3.up,tangent).normalized;
                    float taper=lens && (k==0 || k==last) ? .38f : 1;
                    for(int j=0;j<count;j++)
                    {
                        float t=Tau*j/count;
                        Vector3 side=outboard*Mathf.Cos(t), rise=Y(Mathf.Sin(t));
                        Vector3 position=path[k]+taper*(radius*side+height*rise);
                        int v=M.Add(Reflect(position),Reflect(side*height+rise*radius).normalized,tint);
                        if(k==0) aft[j]=Reflect(position);
                        if(k==last) fore[j]=Reflect(position);
                        if(first<0) first=v;
                    }
                }
                for(int k=1;k<=last;k++)
                for(int j=0;j<count;j++)
                {
                    int a=first+(k-1)*count+j, b=first+(k-1)*count+(j+1)%count;
                    if(s>0) M.Face(a,b,b+count,a+count);
                    else M.Face(b,a,a+count,b+count);
                }
                // At the narrow light ends an edge fan produces slivers too
                // small for Unity to normalize. Span each sector from its axis.
                for(int j=0;j<count;j++)
                {
                    int i=(j+(s>0?1:0))%count, h=(j+(s>0?0:1))%count;
                    M.Triangle(Reflect(path[0]),aft[i],aft[h],paint);
                    M.Triangle(Reflect(path[last]),fore[h],fore[i],paint);
                }
            }

            // CU-U11 and CU-N11 · Blueway. Rounded landing horns, protected
            // black waterline collar, open doors and actual seating behind glass.
            internal void Blueway()
            {
                VehicleDeck(true);
                for(int s=-1;s<=1;s+=2)
                {
                    Body(Tyre,Oil,Black,
                        S(-8.5f,2.80f*s,.39f,-.535f,.304f),S(-8.16f,2.87f*s,.74f,-.732f,.324f),
                        S(-7.46f,2.935f*s,.723f,-.88f,.329f),S(6.673f,2.987f*s,.659f,-.88f,.329f),
                        S(7.767f,2.974f*s,.59f,-.674f,.327f),
                        S(8.051f,2.956f*s,.504f,-.472f,.329f),
                        S(8.273f,2.941f*s,.351f,-.31f,.331f),
                        S(8.381f,2.934f*s,.208f,-.189f,.332f),
                        S(8.429f,2.929f*s,.116f,-.103f,.332f));
                    BluewayTrim(s,new[]{
                        P(3.442f,.144f,-8.104f),P(3.583f,.144f,-7.465f),
                        P(3.60f,.144f,6.673f),P(3.559f,.144f,7.575f),
                        P(3.506f,.144f,7.827f),P(3.435f,.144f,8.016f),
                        P(3.317f,.144f,8.176f),P(3.177f,.144f,8.283f),
                        P(3.046f,.144f,8.339f),P(2.927f,.144f,8.35f),
                        P(2.808f,.144f,8.335f),P(2.669f,.144f,8.278f),
                        P(2.549f,.144f,8.174f),P(2.462f,.144f,8.004f),
                        P(2.435f,.144f,7.784f),P(2.458f,.144f,7.45f)
                    },.15f,.216f,Tyre,false);
                    BluewaySheer(s);
                    // The lamp turns across the front face of the horn. A
                    // side-only strip disappears on the opposite quarter.
                    // Coarse stations interpolate across omitted cast sections.
                    var seat=new[]{
                        P(3.584f,.652f,7.49f),P(3.58f,.648f,7.54f),
                        P(3.559f,.634f,7.753f),P(far?3.481f:3.507f,.609f,7.994f),
                        P(3.431f,.591f,8.148f),P(far?3.357f:3.37f,.578f,8.23f),
                        P(far?3.303f:3.325f,.57f,8.292f),
                        P(far?3.267f:3.278f,.561f,8.333f),
                        P(3.225f,.55f,8.38f),P(3.18f,.545f,8.405f),
                        P(3.143f,.542f,8.426f),P(3.086f,.54f,8.429f),
                        P(2.938f,.54f,8.429f),P(2.79f,.54f,8.429f),
                        P(2.736f,.542f,8.426f),P(2.695f,.545f,8.405f),
                        P(2.649f,.55f,8.38f)
                    };
                    BluewayTrim(s,seat,.021f,.056f,Oil,true);
                    var light=(Vector3[])seat.Clone();
                    for(int j=0;j<seat.Length;j++)
                    {
                        Vector3 tangent=seat[Math.Min(seat.Length-1,j+1)]-seat[Math.Max(j-1,0)];
                        light[j]+=Vector3.Cross(Vector3.up,tangent).normalized*.019f;
                    }
                    light[0]=Vector3.Lerp(light[0],light[1],.68f);
                    int end=light.Length-1;
                    light[end]=Vector3.Lerp(light[end],light[end-1],.68f);
                    BluewayTrim(s,light,.009f,.029f,Lamp,true);
                    // Retain the existing ram axis. The fixed clevis now spans the recess.
                    if(!far)
                    {
                        Vector3 pin=P(s*2.497f,1.301f,6.119f);
                        Block(pin+X(s*.277f),P(.476f,.236f,.203f),Steel,.031f,.013f);
                        M.Pipe(pin-X(s*.084f),pin+X(s*.105f),.094f,Oil,N(12,8,6));
                        M.Pipe(pin-X(s*.094f),pin-X(s*.082f),.052f,Nickel,N(10,7,6));
                    }
                    RailRun(P(s*3.302f,1.283f,-7.401f),P(s*3.302f,1.312f,4.685f),12,.65f,Nickel);
                    Bollard(P(s*2.956f,1.312f,4.513f),Nickel);
                    Bollard(P(s*2.947f,1.303f,-7.238f),Nickel);
                    Lug(true,s);
                    if(far) continue;
                    Wire(P(s*3.692f,.539f,-7.225f),P(s*3.692f,.539f,4.671f),.021f,Nickel);
                    for(int j=0;j<10;j++)
                    {
                        float z=-7.024f+j*1.242f;
                        M.Box(s*3.695f,.809f,z,.012f,.586f,.014f,Seal);
                        Stud(P(s*3.694f,1.038f,z+.063f),X(s),.029f,Steel);
                        if(j%3!=0) continue;
                        M.Box(s*2.232f,1.067f,z,.069f,.171f,.604f,Steel);
                        M.Box(s*2.196f,1.064f,z,.012f,.047f,.472f,Lamp);
                        if(near) for(int k=0;k<6;k++)
                            M.Box(s*2.205f,.887f,z-.247f+k*.096f,.042f,.123f,.054f,Oil);
                    }
                }
                M.Beam(P(-2.702f,1.098f,-8.172f),P(2.702f,1.098f,-8.172f),.282f,.75f,Pearl);
                RailRun(P(-2.741f,1.426f,-8.169f),P(2.741f,1.426f,-8.169f),6,.363f,Nickel);
                Saloon(false);
            }

            // Open ring starts at the starboard jamb. Consecutive quadrants
            // trace the enclosure without spanning the forward opening.
            private Vector3[] Cabin(float y,float inset)
            {
                int steps=N(7,4,2);
                var v=new List<Vector3>();
                const float front=-3.17f,back=-7.57f,r=1.287f,w=2.134f;
                v.Add(P(.713f,y,front-inset));
                for(int k=0;k<4;k++)
                {
                    int sx=k<2 ? 1 : -1;
                    float cz=k==0||k==3 ? front-r : back+r;
                    Vector3 c=P((w-r)*sx,y,cz);
                    for(int j=0;j<=steps;j++)
                        v.Add(Oval(c,(k+(float)j/steps)*Mathf.PI*.5f,r-inset,r-inset));
                    if(k==0 || k==2) v.Add(P((w-inset)*sx,y,(front+back)*.5f));
                    if(k==1) v.Add(P(0,y,back+inset));
                }
                v.Add(P(-.713f,y,front-inset));
                return v.ToArray();
            }
            internal void Saloon(bool glass)
            {
                var sill=Cabin(1.286f,.057f);
                var head=Cabin(2.778f,.116f);
                if(glass)
                {
                    // Non-emissive cobalt. Use the existing RidgeGlass vertex tint and
                    // leave the shared clear material and other vessels untouched.
                    Band(sill,head,0x0a53cc,false);
                    return;
                }
                var foot=Cabin(.733f,0); var band=Cabin(1.248f,0);
                var inside=Cabin(1.285f,.146f); var floor=Cabin(.746f,.146f);
                Band(foot,band,Pearl,false); Band(band,sill,Frost,false);
                Band(sill,inside,Nickel,false); Band(inside,floor,Ink,false);
                // The centre station supports a mullion. A straight,
                // capped beam at the far level must run past that station
                // in one piece to avoid four pairs of internal end caps.
                void Frame(Vector3[] loop,float width)
                {
                    if(!far){Rim(loop,width,Ink,false);return;}
                    int from=0;
                    for(int i=1;i<loop.Length;i++)
                    {
                        if(i+1<loop.Length && loop[from].x==loop[i].x && loop[i].x==loop[i+1].x)continue;
                        Wire(loop[from],loop[i],width,Ink);
                        from=i;
                    }
                }
                Frame(sill,.041f);
                Frame(head,.069f);
                int stride=N(7,4,2)+2;
                for(int i=0;i<sill.Length;i++)
                {
                    bool jamb=i==0||i==sill.Length-1;
                    if(jamb)
                    {
                        M.Beam(foot[i],head[i],.115f,.091f,Blue);
                        M.Beam(foot[i]+Z(.059f),sill[i]+Z(.057f),.104f,.028f,Frost);
                    }
                    else if(i%stride==1 || i%stride==0)
                        M.Beam(sill[i],head[i],.067f,.061f,Ink);
                }
                // Curved rolled roof with a real underside and raised hatches.
                var eave=Cabin(2.742f,-.052f); var fascia=Cabin(2.846f,-.069f);
                var shoulder=Cabin(2.988f,.024f); var crown=Cabin(3.119f,.316f);
                var inner=Cabin(3.185f,.642f);
                Cap(eave,P(0,2.74f,-5.37f),Frost,false);
                Band(eave,fascia,Pearl); Band(fascia,shoulder,Chalk);
                Band(shoulder,crown,Pearl); Band(crown,inner,Frost);
                Cap(inner,P(0,3.212f,-5.37f),Pearl);
                M.Box(0,2.698f,-3.176f,1.572f,.112f,.171f,Ink);
                M.Box(0,2.692f,-3.084f,1.257f,.047f,.019f,Lamp);
                M.Box(0,.765f,-3.188f,1.343f,.034f,.199f,Steel);
                for(int s=-1;s<=1;s+=2)
                {
                    M.Box(s*1.032f,.878f,-3.149f,.49f,.06f,.039f,Lamp);
                    M.Box(s*1.758f,1.477f,-5.672f,.118f,.659f,1.724f,Bench);
                    Block(P(s*1.554f,1.101f,-5.658f),P(.557f,.181f,1.744f),Bench);
                    M.Box(s*1.533f,.911f,-5.658f,.404f,.31f,1.572f,Blue);
                    M.Box(s*1.705f,2.521f,-5.39f,.051f,.052f,2.022f,Wick);
                    M.Box(s*1.541f,3.139f,-5.769f,.447f,.083f,1.486f,Seal);
                    if(far) continue;
                    for(int i=0;i<3;i++)
                    {
                        float z=-6.242f+i*.571f;
                        Block(P(s*1.694f,1.514f,z),P(.161f,.619f,.539f),i==1 ? Frost : Bench);
                        Block(P(s*1.448f,1.208f,z),P(.545f,.107f,.548f),i==1 ? Frost : Bench);
                        Rod(P(s*1.281f,.755f,z),P(s*1.281f,1.175f,z),.025f,Nickel);
                    }
                    for(int i=0;i<8;i++)
                        M.Box(s*1.541f,3.184f,-6.36f+i*.17f,.287f,.024f,.083f,Oil);
                    M.Beam(P(s*.429f,3.199f,-6.827f),P(s*.429f,3.192f,-3.908f),.022f,.017f,Nickel);
                    Rod(P(s*1.705f,2.521f,-5.38f),P(s*1.705f,2.781f,-5.38f),.047f,Steel);
                    // A padded bench meets the back wall, clear of the entry.
                    Block(P(s*.476f,1.153f,-6.849f),P(.924f,.214f,.587f),Bench);
                    Block(P(s*.476f,1.493f,-7.114f),P(.924f,.659f,.147f),Bench,.041f,.018f);
                    M.Box(s*.475f,.902f,-6.872f,.696f,.311f,.371f,Ink);
                    Rod(P(s*1.067f,.748f,-4.672f),P(s*1.067f,1.624f,-4.672f),.059f,Nickel);
                    Block(P(s*1.04f,1.608f,-4.672f),P(.429f,.071f,.48f),Steel);
                    M.Box(s*1.033f,1.649f,-4.664f,.333f,.015f,.349f,Screen);
                }
                M.Drum(P(0,1.105f,-5.822f),.091f,.082f,.716f,Steel,round);
                Block(P(0,1.462f,-5.822f),P(1.175f,.082f,.732f),Pearl);
            }

            // FS-N04 · Pilgrim. A sparse open landing path with thick stepped
            // pontoon armour and a pressure door between two folded coamings.
            internal void Pilgrim()
            {
                VehicleDeck(false);
                for(int s=-1;s<=1;s+=2)
                {
                    Body(Coal,Iron,Black,S(-8,s*2.795f,.488f,-.608f,.522f),
                        S(-7.541f,s*2.806f,.66f,-.852f,.552f),S(7.204f,s*2.806f,.66f,-.853f,.552f),
                        S(7.991f,s*2.789f,.513f,-.335f,.497f));
                    Body(Iron,Slate,Steel,S(-7.982f,s*2.795f,.48f,.498f,1.133f),
                        S(-7.486f,s*2.808f,.638f,.49f,1.439f,.19f),
                        S(7.093f,s*2.808f,.638f,.49f,1.415f,.23f),
                        S(8,s*2.802f,.494f,.46f,.942f,.087f));
                    M.Box(s*3.419f,.485f,-.129f,.162f,.181f,14.825f,Tyre);
                    M.Box(s*2.143f,.819f,-.268f,.065f,.173f,14.292f,Steel);
                    int count=N(13,10,6);
                    for(int i=0;i<count;i++)
                    {
                        float z0=-7.294f+14.351f*i/count;
                        float z1=z0+14.351f/count-.027f;
                        float h=1.458f-.023f*i/count;
                        uint plate=i%3==0 ? Slate : Iron;
                        Body(plate,Slate,Steel,S(z0,s*2.809f,.652f,.608f,h,.224f,.071f),
                            S(z1,s*2.809f,.652f,.608f,h,.224f,.071f));
                        if(far) continue;
                        M.Box(s*3.449f,.92f,z0+.11f,.067f,.124f,.116f,Copper);
                        Stud(P(s*3.459f,1.106f,z0+.076f),X(s),.03f,Brass);
                        Stud(P(s*3.459f,.729f,z0+.076f),X(s),.031f,Steel);
                        Stud(P(s*3.111f,h,z0+.085f),Y(1),.033f,Steel);
                        if(near)
                        {
                            M.Box(s*2.714f,h+.012f,z1-.115f,.311f,.037f,.071f,Steel);
                            Stud(P(s*2.753f,h+.03f,z1-.115f),Y(1),.023f,Black);
                        }
                    }
                    RailRun(P(s*2.427f,1.428f,-4.549f),P(s*2.427f,1.427f,5.814f),12,.582f,Bronze);
                    Bollard(P(s*2.747f,1.433f,6.46f),Bronze);
                    Bollard(P(s*2.747f,1.443f,-7.21f),Bronze);
                    Lug(false,s);
                }
                const float front=-4.67f;
                Body(Iron,Slate,Steel,S(-7.811f,0,1.844f,.694f,2.545f,.221f),
                    S(-7.142f,0,2.084f,.694f,2.727f,.123f),
                    S(-4.681f,0,2.045f,.694f,2.715f,.187f));
                Block(P(0,2.798f,-6.246f),P(2.019f,.246f,1.786f),Coal,.25f);
                M.Drum(P(0,2.959f,-6.247f),.69f,.577f,.116f,Bronze,round);
                M.Drum(P(0,3.048f,-6.247f),.489f,.477f,.137f,Iron,round);
                M.Box(0,1.638f,front,1.395f,1.764f,.129f,Coal);
                M.Box(0,1.638f,front+.069f,1.161f,1.671f,.035f,Iron);
                Vector3 hatch=P(0,1.71f,front+.099f);
                M.Pipe(hatch,hatch+Z(.085f),.513f,Bronze,round);
                M.Pipe(hatch+Z(.083f),hatch+Z(.128f),.449f,Umber,round);
                M.Pipe(hatch+Z(.124f),hatch+Z(.214f),.128f,Brass,round);
                if(!far) for(int i=0;i<6;i++)
                {
                    Vector3 spoke=P(Mathf.Sin(i*Tau/6),Mathf.Cos(i*Tau/6),0);
                    M.Beam(hatch+Z(.169f),hatch+Z(.161f)+spoke*.474f,.047f,.049f,Bronze);
                    Stud(hatch+Z(.17f)+spoke*.407f,Z(1),.038f,Brass);
                }
                for(int s=-1;s<=1;s+=2)
                {
                    M.Box(s*1.939f,1.63f,front,.154f,1.751f,.156f,Coal);
                    M.Box(s*.651f,1.621f,front+.121f,.064f,1.71f,.061f,Bronze);
                    M.Pipe(P(s*1.319f,2.111f,front-.025f),P(s*1.319f,2.111f,front+.058f),.207f,Copper,round);
                    M.Pipe(P(s*1.319f,2.111f,front+.056f),P(s*1.319f,2.111f,front+.073f),.163f,Black,round);
                    Vent(P(s*1.307f,1.265f,front+.012f),.736f,.451f,5,Steel);
                    // Fans stop inside the outboard shell and above the rails.
                    var hub=P(s*2.066f,1.676f,-4.861f);
                    M.Pipe(hub-Z(.343f),hub+Z(.048f),.183f,Copper,round);
                    Fan(hub,P(1.242f*s,.433f,-.487f),P(0,1.074f,-.28f),84,10);
                    if(far) continue;
                    M.Box(s*1.019f,2.559f,front,.399f,.076f,.043f,Wick);
                    for(int j=0;j<4;j++)
                    {
                        M.Box(s*.568f,1.046f+.387f*j,front+.145f,.211f,.08f,.061f,Copper);
                        Stud(P(s*1.928f,1.076f+.381f*j,front+.078f),Z(1),.034f,Brass);
                    }
                }
                M.Box(0,2.541f,front+.019f,1.376f,.127f,.09f,Steel);
                M.Box(0,2.517f,front+.073f,.349f,.037f,.029f,Lamp);
            }
        }
    }
}
#endif
