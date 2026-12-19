#if UNITY_EDITOR
#nullable enable
using System;
using UnityEngine;
using static Crossing.RidgeCollectors;

namespace Crossing
{
    // One-off source for native Mesh and prefab masters. Compile in the
    // same non-Editor assembly as ValleyMesh and RidgeCollectors at transfer.
    // All local frames are metres, Y up, +Z into the cut. No runtime builder.
    public static class RidgeIndustrialGeometry
    {
        public static readonly string[] Keys =
        {
            Sluice,Axle,Bowl,Canopy,HopperLoad,Bite,
            Sifter,Step,Rake,RidgeCollectors.Screen,Lift,Bin,BinLoad
        };

        private static Vector3 V(float x,float y,float z)=>new Vector3(x,y,z);
        private static Vector3 Up(float y)=>Vector3.up*y;
        private const float Turn=2*Mathf.PI;
        private static readonly Vector3 Curl=V(0,.78f,1.25f),ArcPivot=V(0,.39f,.04f),
            SievePivot=V(0,.48f,-.10f),LiftPin=V(0,.63f,-2.16f),Trunnion=V(0,.57f,.87f);
        private const float Front=.40f,Mid=-.82f,Rear=-2.04f,LoadFloor=1.445f;

        public static (string name,Vector3 point)[] Sockets(string key) => key switch
        {
            Sluice=>new[]{("FrontAxle",V(0,.50f,Front)),("CentreAxle",V(0,.50f,Mid)),
                ("RearAxle",V(0,.50f,Rear)),("BowlPivot",Curl),("Hopper",V(0,LoadFloor,-.2f)),
                ("Engine",V(0,1.62f,-1.98f))},
            Bowl=>new[]{("CuttingEdge",V(0,-.78f,1.55f)),("ScoopLoad",V(0,-.43f,.72f))},
            Sifter=>new[]{("LeftBeam",V(-.84f,.63f,-.39f)),("RightBeam",V(.84f,.63f,-.39f)),
                ("RearBeam",V(0,.63f,-.86f)),("CrescentPivot",ArcPivot),
                ("ScreenPivot",SievePivot),("LiftPivot",LiftPin),("Hub",V(0,.865f,-.36f))},
            Step=>new[]{("Knee",V(0,.09f,.827f)),("Foot",V(0,-.63f,1.192f))},
            Rake=>new[]{("LeftTip",Horn(-1)),("RightTip",Horn(1))},
            Lift=>new[]{("TipPivot",Trunnion)},
            Bin=>new[]{("BinLoad",V(0,.081f,-.66f)),("Discharge",V(0,.8f,-1.395f))},
            Axle or Canopy or HopperLoad or Bite or RidgeCollectors.Screen or BinLoad=>Array.Empty<(string,Vector3)>(),
            _=>throw new ArgumentOutOfRangeException(nameof(key),key,null)
        };

        public static Mesh Take(string key,int lod)
        {
            if(lod<0 || lod>2)throw new ArgumentOutOfRangeException(nameof(lod));
            var m=new ValleyMesh();
            switch(key)
            {
                case Sluice: Civic(m,lod);break;
                case Axle: Wheels(m,lod);break;
                case Bowl: DiggingLip(m,lod);break;
                case Canopy: Blister(m,lod,true);break;
                case HopperLoad: Stones(m,lod,0);break;
                case Bite: Stones(m,lod,1);break;
                case Sifter: Lunar(m,lod);break;
                case Step: WalkingBeam(m,lod);break;
                case Rake: Crescent(m,lod);break;
                case RidgeCollectors.Screen: Screens(m,lod);break;
                case Lift: Rockers(m,lod);break;
                case Bin: Hopper(m,lod);break;
                case BinLoad: Stones(m,lod,2);break;
                default:throw new ArgumentOutOfRangeException(nameof(key),key,null);
            }
            return m.Bake(key+"_LOD"+lod,true);
        }

        // Match RidgeWorks' sRGB paint convention. Alpha is reserved for
        // specific surface tags and real running lights, never transparency.
        private const uint Opal=0xede9df, Pearl=0xd7d6d2, Worn=0xb3aa99, Sill=0x74706a,
            Cobalt=0x1847a5, Sapphire=0x13367e, Night=0x112552, Cold=0x2c63cf,
            Iron=0x55545a, Nickel=0x9e9e9a, Alloy=0xb7b4aa, Boot=0x24272c,
            Rubber=0x302f2f, Mud=0x464038, Seam=0x23272a, Bronze=0x9f7644,
            Lamp=0x99ffcd87, Gold=0xe6ae4a, Burnish=0xffd37a, Fold=0xb8792c,
            Basalt=0x01403e3e, Graphite=0x01565350, Obsidian=0x012a292c,
            Scrape=0x817366, Tooth=0xb39269, Ore=0x37373a;
        private static int Detail(int lod,int close,int middle,int far)=>lod==0?close:lod==1?middle:far;
        private static Color32 Pigment(uint paint)
        {
            Color c=new Color32((byte)(paint>>16),(byte)(paint>>8),(byte)paint,(byte)(paint>>24));
            return c.linear;
        }

        // Shared smooth strips only on continuously rolled stock. Hard
        // adjacent breaks and their paint each retain separate normals.
        private static void Strip(ValleyMesh m,int n,Func<float,Vector3> a,
            Func<float,Vector3> b,uint paint,bool closed=true)
        {
            int nextA=0,nextB=0,firstA=0,firstB=0;
            var color=Pigment(paint);
            for(int i=0;i<=(closed?n-1:n);i++)
            {
                float u=(float)i/n,du=.125f/n;
                float before=closed?u-du:Mathf.Max(0,u-du),after=closed?u+du:Mathf.Min(1,u+du);
                var pa=a(u);var pb=b(u);
                var cross=pb-pa;
                var normalA=Vector3.Cross(cross,a(after)-a(before)).normalized;
                var normalB=Vector3.Cross(cross,b(after)-b(before)).normalized;
                int x=m.Add(pa,normalA,color),y=m.Add(pb,normalB,color);
                if(i>0)m.Face(nextA,nextB,y,x);
                else {firstA=x;firstB=y;}
                nextA=x;nextB=y;
            }
            if(closed)m.Face(nextA,nextB,firstB,firstA);
        }

        private static void Lid(ValleyMesh m,int n,Func<float,Vector3> line,Vector3 center,uint paint,bool up)
        {
            for(int i=0;i<n;i++)
            {
                var a=line((float)i/n);var b=line((i+1f)/n);
                if(up)m.Triangle(center,b,a,paint);
                else m.Triangle(center,a,b,paint);
            }
        }

        private static void Hub(ValleyMesh m,Vector3 c,Vector3 axis,float radius,float half,int lod)
        {
            int n=Detail(lod,14,8,6);
            m.Pipe(c-axis*half,c+axis*half,radius,Iron,n);
            m.Pipe(c+axis*half,c+axis*(half+radius*.22f),radius*.87f,Tooth,n,.9f);
            if(lod==2)return;
            var cap=c+axis*(half+radius*.22f);
            m.Pipe(cap,cap+axis*(radius*.17f),radius*.51f,Bronze,n);
            if(lod==0)m.Pipe(cap+axis*(radius*.17f),cap+axis*(radius*.22f),radius*.21f,Seam,6);
        }

        // CU-U06. Rolled porcelain sill under an open asymmetric bowl.
        // The inner steel surface drops to the load floor in CU-Y04.
        private static void Civic(ValleyMesh m,int lod)
        {
            int n=Detail(lod,48,24,12);
            m.Housing(V(0,.67f,-.83f),V(2.15f,.74f,3.64f),.40f,.088f,Seam);
            Vector3 Hull(float u,float scale,float y)
            {
                float a=Turn*u,s=Mathf.Sin(a),c=Mathf.Cos(a);
                return V(1.51f*scale*c*(1+.25f*s*s),y+.024f*s,-.855f+1.945f*scale*s);
            }
            // Hold the undertray within the inboard tyre faces until the
            // sill is above the complete 1 m wheel envelope, then flare.
            Lid(m,n,u=>Hull(u,.675f,.817f),V(0,.817f,-.855f),Boot,false);
            Strip(m,n,u=>Hull(u,.675f,.817f),u=>Hull(u,.71f,1.044f),Sill);
            Strip(m,n,u=>Hull(u,.71f,1.044f),u=>Hull(u,.98f,1.06f),Sill);
            Strip(m,n,u=>Hull(u,.98f,1.06f),u=>Hull(u,1,1.237f),Pearl);
            Strip(m,n,u=>Hull(u,1,1.237f),u=>Hull(u,.965f,1.32f),Opal);
            Lid(m,n,u=>Hull(u,.965f,1.32f),V(0,1.32f,-.855f),Pearl,true);
            Vector3 Kidney(float u,float r,float h)
            {
                float a=Turn*u,s=Mathf.Sin(a),c=Mathf.Cos(a);
                float lobes=1-.08f*s+.21f*s*s;
                return V(1.475f*r*c*lobes,h,-.20f+1.36f*r*s+.115f*c*c);
            }
            float Rim(float u)=>2.078f-.322f*Mathf.Sin(Turn*u)+.054f*Mathf.Sin(Turn*u*3);
            Strip(m,n,u=>Kidney(u,.905f,1.23f),u=>Kidney(u,.987f,Rim(u)-.134f),Pearl);
            Strip(m,n,u=>Kidney(u,.987f,Rim(u)-.134f),u=>Kidney(u,1,Rim(u)-.06f),Opal);
            Strip(m,n,u=>Kidney(u,1,Rim(u)-.06f),u=>Kidney(u,.965f,Rim(u)),Opal);
            Strip(m,n,u=>Kidney(u,.965f,Rim(u)),u=>Kidney(u,.847f,Rim(u)+.014f),Pearl);
            Strip(m,n,u=>Kidney(u,.847f,Rim(u)+.014f),u=>Kidney(u,.808f,Rim(u)-.02f),Opal);
            Strip(m,n,u=>Kidney(u,.808f,Rim(u)-.02f),u=>Kidney(u,.78f,Rim(u)-.081f),Scrape);
            Strip(m,n,u=>Kidney(u,.78f,Rim(u)-.081f),u=>Kidney(u,.68f,1.55f),Nickel);
            Strip(m,n,u=>Kidney(u,.68f,1.55f),u=>Kidney(u,.56f,LoadFloor),Iron);
            Lid(m,n,u=>Kidney(u,.56f,LoadFloor),V(0,LoadFloor,-.2f),Sill,true);
            if(lod==0)
            {
                for(int i=0;i<16;i++)
                {
                    float u=(i+.4f)/16;
                    m.Pipe(Kidney(u,.846f,Rim(u)+.017f),Kidney(u,.977f,Rim(u)-.006f),.004f,Sill,5);
                    var pt=Kidney(u,.922f,Rim(u)+.006f);
                    m.Pipe(pt,pt+Up(.008f),.014f,Sill,6);
                }
            }
            Blister(m,lod,false);
            foreach(int side in new[]{-1,1})
            {
                var axis=Vector3.right*side;
                foreach(float z in new[]{Front,Mid,Rear})
                {
                    float Crest(float u)=>Mathf.Lerp(.269f,2.873f,u);
                    Vector3 Arch(float u,float x,float r)
                    {
                        float a=Crest(u);
                        return V(x*side,.50f+r*Mathf.Sin(a),z+r*Mathf.Cos(a));
                    }
                    void Guard(float x0,float r0,float x1,float r1,uint paint)
                    {
                        Vector3 A(float u)=>Arch(u,x0,r0);
                        Vector3 B(float u)=>Arch(u,x1,r1);
                        int count=Detail(lod,16,8,5);
                        if(side>0)Strip(m,count,A,B,paint,false);else Strip(m,count,B,A,paint,false);
                    }
                    Guard(1.105f,.626f,1.574f,.626f,Pearl);
                    Guard(1.574f,.626f,1.644f,.586f,Opal);
                    Guard(1.644f,.586f,1.644f,.538f,Worn);
                    Guard(1.644f,.538f,1.102f,.538f,Boot);
                    if(lod<2)
                    {
                        var a=Arch(.32f,1.647f,.56f);var b=Arch(.51f,1.647f,.56f);
                        m.Pipe(a,b,.015f,Lamp,6);
                        if(lod==0)for(int i=0;i<5;i++)
                        {
                            var pin=Arch(.11f+.19f*i,1.638f,.577f);
                            m.Pipe(pin,pin+.013f*axis,.013f,Sill,6);
                        }
                    }
                }
                // Exposed hydraulic pair bears on the stationary trunnions.
                var pivot=Curl+axis*1.38f;
                var saddle=V(side*.99f,1.568f,.65f);
                m.Beam(V(.874f*side,.663f,.28f),pivot,.24f,.19f,Iron);
                m.Pipe(pivot,saddle,.081f,Alloy,Detail(lod,16,8,5));
                m.Pipe(Vector3.Lerp(pivot,saddle,.43f),saddle,.119f,Boot,Detail(lod,16,8,5));
                Hub(m,pivot,axis,.182f,.235f,lod);
                if(lod==2)continue;
                m.Cable(saddle-.14f*axis,pivot-.2f*axis,.135f,.028f,Bronze,5);
                m.Cable(saddle+.078f*axis,pivot+.08f*axis,.085f,.025f,Boot,5);
                m.Pipe(V(1.58f*side,1.084f,-2.21f),V(1.58f*side,1.084f,-1.94f),.024f,Lamp,6);
                if(lod!=0)continue;
                for(int i=0;i<6;i++)
                {
                    var a=Vector3.Lerp(pivot,saddle,.48f+i*.067f);
                    m.Pipe(a,a+(saddle-pivot)*.016f,.129f,Nickel,12);
                }
            }
        }

        // One outer transparent surface, an inset sapphire engine cowling
        // and two visible banks of pipework in the space between them.
        private static void Blister(ValleyMesh m,int lod,bool glaze)
        {
            int spans=Detail(lod,24,12,6),levels=Detail(lod,10,6,3);
            float r=glaze?1:.895f;
            Vector3 Skin(float u,float v)
            {
                float theta=-Mathf.PI*u, phi=v*(Mathf.PI*.5f);
                float x=Mathf.Cos(theta)*Mathf.Cos(phi)*r;
                return V(1.345f*x,1.286f+1.214f*r*Mathf.Sin(phi),
                    -1.365f+.413f*x*x+1.376f*r*Mathf.Sin(theta)*Mathf.Cos(phi));
            }
            for(int i=0;i<levels-1;i++)
            {
                float low=(float)i/levels,high=(i+1f)/levels;
                // Circumference here proceeds through the back half (-Z).
                Strip(m,spans,u=>Skin(u,high),u=>Skin(u,low),glaze?Cold:
                    (i==0?Night:i<levels/2?Sapphire:Cobalt),false);
            }
            float edge=1-1f/levels;
            for(int i=0;i<spans;i++)
                m.Triangle(Skin((i+1f)/spans,edge),Skin(0,1),Skin((float)i/spans,edge),glaze?Cold:Cobalt);
            if(glaze)return;
            // The front return closes underneath the porcelain rear lip.
            for(int s=-1;s<=1;s+=2)
            {
                int side=s<0?1:0;
                for(int j=0;j<levels;j++)
                {
                    var a=Skin(side,(float)j/levels);var b=Skin(side,(j+1f)/levels);
                    var p=V(0,1.30f,-1.365f);
                    if(s==1)m.Triangle(p,a,b,Sapphire);else m.Triangle(p,b,a,Sapphire);
                }
            }
            if(lod==2)return;
            for(int i=0;i<spans;i++)
                m.Pipe(Skin((float)i/spans,0),Skin((i+1f)/spans,0),.033f,Night,6);
            for(int side=-1;side<=1;side+=2)
            {
                Vector3 Conduit(float u,float v)=>Skin(side>0?u:1-u,v)+V(.055f*side,.012f,-.041f);
                var a=Conduit(.061f,.075f);var b=Conduit(.061f,.185f);
                m.Pipe(a,b,.044f,Cold,8);
                int pairs=lod==0?9:3;
                for(int i=0;i<pairs;i++)
                {
                    float u=.061f+.283f*i/pairs,w=u+.283f/pairs;
                    m.Pipe(Conduit(u,.185f),Conduit(w,.185f),.028f,Nickel,6);
                    m.Pipe(Conduit(u,.075f),Conduit(w,.075f),.021f,i<3?Lamp:Bronze,6);
                    if(lod==0)m.Pipe(Conduit(u,.185f),Conduit(u+.008f,.185f),.036f,Boot,8);
                }
            }
        }

        // CU-A00 wheel spacing, CU-U06 block tread and concentric hubs.
        // One 1 m axle pair is instanced three times, not baked into the hull.
        private static void Wheels(ValleyMesh m,int lod)
        {
            int n=Detail(lod,24,12,8);
            var axis=Vector3.right;
            m.Pipe(-axis*1.24f,axis*1.24f,.084f,Iron,8);
            foreach(int s in new[]{-1,1})
            {
                Vector3 A(float d)=>axis*(s*d);
                float r=lod==0?.472f:.5f;
                m.Pipe(A(1.103f),A(1.189f),.413f,Boot,n,r/.413f);
                m.Pipe(A(1.189f),A(1.515f),r,Rubber,n,1,false);
                m.Pipe(A(1.515f),A(1.604f),r,Boot,n,.412f/r);
                m.Pipe(A(1.604f),A(1.616f),.3f,Scrape,n);
                m.Pipe(A(1.616f),A(1.642f),.237f,Nickel,n,.83f);
                if(lod==2)continue;
                m.Pipe(A(1.642f),A(1.655f),.173f,Sill,n);
                if(lod!=0)continue;
                m.Pipe(A(1.655f),A(1.667f),.125f,Nickel,16);
                for(int i=0;i<8;i++)
                {
                    float a=Turn*i/8;
                    var p=A(1.638f)+V(0,.203f*Mathf.Cos(a),.203f*Mathf.Sin(a));
                    m.Pipe(p,p+A(.023f),.023f,Boot,6);
                }
                // Offset each block so its outside corner touches grade.
                // The full swept tyre radius remains exactly .5 m.
                const float half=.057f;
                float radius=Mathf.Sqrt(.25f-half*half);
                for(int k=0;k<n;k++)
                {
                    var q=Quaternion.Euler(360f*k/n+Mathf.Asin(2*half)*Mathf.Rad2Deg,0,0);
                    m.Prism(A(1.346f)+q*Up(radius-.02f),V(.377f,.04f,2*half),
                        k%7==1?Mud:Rubber,q);
                }
            }
        }

        // The bucket is one curved shell. Its two cheeks and teeth travel
        // with it. The rigid forearm and ram terminate at the same bearing.
        private static void DiggingLip(ValleyMesh m,int lod)
        {
            int segments=Detail(lod,16,9,6);
            // Bend a near-vertical back into a shallow scraping floor.
            Vector3 Plate(float t,float x,float offset=0)
            {
                float a=t*(Mathf.PI*.5f);
                return V(x,.176f-(.908f+offset)*Mathf.Sin(a),
                    .058f+(1.30f+offset)*(1-Mathf.Cos(a))+.096f*Mathf.Sin(a)+.044f*t);
            }
            const float w=1.51f;
            for(int i=0;i<segments;i++)
            {
                float a=(float)i/segments,b=(i+1f)/segments;
                m.Quad(Plate(a,-w),Plate(b,-w),Plate(b,w),Plate(a,w),i%5==0?Sill:Scrape);
                m.Quad(Plate(a,w,.038f),Plate(b,w,.038f),Plate(b,-w,.038f),Plate(a,-w,.038f),Iron);
            }
            for(int side=-1;side<=1;side+=2)
            {
                float x=side*w;
                Vector3 Crest(float t,float at)=>V(at,.176f-.62f*t*t,Plate(t,at).z);
                for(int i=0;i<segments;i++)
                {
                    float a=(float)i/segments,b=(i+1f)/segments;
                    var A=Plate(a,x);var B=Plate(b,x);
                    var C=Crest(b,x);var D=Crest(a,x);
                    var grow=Vector3.right*side*.075f;
                    if(i==0)
                    {
                        if(side<0){m.Triangle(A,C,B,Iron);m.Triangle(A+grow,B+grow,C+grow,Nickel);}
                        else {m.Triangle(A,B,C,Iron);m.Triangle(A+grow,C+grow,B+grow,Nickel);}
                    }
                    else if(side<0){m.Quad(A,D,C,B,Iron);m.Quad(A+grow,B+grow,C+grow,D+grow,Nickel);}
                    else {m.Quad(A,B,C,D,Iron);m.Quad(A+grow,D+grow,C+grow,B+grow,Nickel);}
                    if(side>0)m.Quad(D,C,C+grow,D+grow,Worn);
                    else m.Quad(D+grow,C+grow,C,D,Worn);
                    if(lod==0 && i%2==1)
                    {
                        var p=Vector3.Lerp(B,C,.47f)+grow;
                        m.Pipe(p,p+grow*.22f,.024f,Seam,6);
                    }
                }
                m.Pipe(V(1.46f*side,0,0),V(1.574f*side,0,0),.17f,Scrape,Detail(lod,16,10,6));
            }
            m.Box(0,.145f,.072f,3.164f,.092f,.081f,Nickel);
            m.Box(0,-.752f,1.452f,3.4f,.056f,.196f,Alloy);
            if(lod==2)return;
            for(int k=-5;k<=5;k++)
            {
                float x=.293f*k;
                m.Box(x,-.711f,1.446f,.173f,.038f,.183f,Scrape);
                if(lod==0)m.Pipe(V(x,-.691f,1.417f),V(x,-.678f,1.417f),.02f,Seam,6);
            }
        }

        // FS-U07. Loading path splits at the sealed hub. Each rearward
        // channel has a real floor and side returns around the foil gaiter.
        private static void Lunar(ValleyMesh m,int lod)
        {
            int n=Detail(lod,28,16,8);
            var core=V(0,.58f,-.36f);
            m.Housing(V(0,.479f,-.71f),V(1.61f,.242f,1.39f),.28f,.043f,Graphite);
            m.Drum(core,.381f,.355f,.324f,Iron,n);
            m.Drum(core+Up(.185f),.356f,.324f,.045f,Bronze,n);
            m.Drum(core+Up(.23f),.297f,.284f,.047f,Scrape,n);
            m.Drum(core+Up(.269f),.19f,.182f,.032f,Tooth,n);
            if(lod==0)
            {
                m.Arc(core+Up(.254f),.224f,.237f,.01f,Seam,0,Turn,28);
                m.Arc(core+Up(.286f),.130f,.139f,.008f,Bronze,0,Turn,28);
            }
            m.Beam(core,V(0,.44f,.83f),.119f,.13f,Graphite);
            m.Beam(V(0,.39f,-1.04f),V(0,.41f,-2.18f),.268f,.145f,Obsidian);
            m.Pipe(LiftPin-Vector3.right*.474f,LiftPin+Vector3.right*.474f,.093f,Iron,10);
            for(int side=-1;side<=1;side+=2)
            {
                var basePin=V(side*.405f,.63f,-2.16f);
                m.Beam(V(side*.09f,.38f,-1.69f),basePin,.129f,.138f,Graphite);
                m.Beam(V(side*.793f,.52f,-.37f),V(side*1.41f,.31f,.056f),.104f,.112f,Iron);
                m.Beam(V(side*1.41f,.31f,.056f),V(side*1.48f,.41f,1.19f),.114f,.108f,Basalt);
                var start=V(side*.804f,.417f,-.115f);
                var end=V(side*.404f,1.199f,-1.30f);
                m.Beam(start,end,.262f,.041f,Nickel);
                for(int i=-1;i<=1;i+=2)
                {
                    var offset=V(i*.106f,.046f,0);
                    m.Beam(start+offset,end+offset,.037f,.117f,Scrape);
                }
                Hub(m,V(side*.837f,.626f,-.391f),Vector3.up,.125f,.08f,lod);
                if(lod==0)Hub(m,V(side*.315f,.633f,-.173f),Vector3.up,.052f,.06f,lod);
                // FS-A00 pleats: alternate actual ridges. Both sides are
                // visible beneath the raised lip. No wind or flat decals.
                int folds=Detail(lod,22,14,8);
                Vector3 Foil(int i,float r)
                {
                    float a=.14f+1.012f*i/folds;
                    return V(side*(.378f+Mathf.Cos(a)*r),.684f+(.169f+(i%2)*.132f)*r,
                        -.512f-Mathf.Sin(a)*r);
                }
                var leaf=Foil(0,0);
                m.Pipe(leaf-Up(.109f),leaf+Up(.082f),.087f,Bronze,8);
                for(int i=0;i<folds;i++)
                {
                    var a=Foil(i,.041f);var b=Foil(i,1.17f);var c=Foil(i+1,1.17f);var d=Foil(i+1,.041f);
                    var tint=i%2==0?Gold:Fold;
                    m.Quad(a,b,c,d,tint);
                    m.Quad(d,c,b,a,tint);
                    if(lod==0 && (i%2==0 || i==folds-1))m.Pipe(a,b,.006f,Burnish,5,1,false);
                }
            }
        }

        // Three walking beams. The slotted structural links remain open
        // between the hub, the elbow bearing and the narrow-contact shoe.
        private static void WalkingBeam(ValleyMesh m,int lod)
        {
            var knee=V(0,.09f,.827f);var foot=V(0,-.519f,1.192f);
            void Link(Vector3 a,Vector3 b,float width)
            {
                if(lod==2){m.Beam(a,b,width,.125f,Basalt);return;}
                var axis=(b-a).normalized;
                var up=Vector3.Cross(axis,Vector3.right);
                var q=up*.071f;
                m.Beam(a+q,b+q,width,.091f,Graphite);
                m.Beam(a-q,b-q,width,.079f,Basalt);
                m.Beam(a,a+axis*.173f,width,.2f,Basalt);
                m.Beam(b-axis*.145f,b,width,.2f,Basalt);
                if(lod==0)m.Beam(a+q*1.63f,b+q*1.63f,width*.65f,.018f,Scrape);
            }
            Link(Vector3.zero,knee,.206f);
            Link(knee,foot,.164f);
            foreach(int side in new[]{-1,1})
            {
                var x=Vector3.right*side;
                Hub(m,x*.084f,x,.099f,.064f,lod);
                Hub(m,knee+x*.069f,x,.134f,.076f,lod);
                Hub(m,foot+x*.05f,x,.088f,.047f,lod);
            }
            m.Pipe(foot-Vector3.right*.101f,foot+Vector3.right*.101f,.111f,Obsidian,Detail(lod,16,12,8));
        }

        private const float HornSweep=1.7951958f;
        private static Vector3 Horn(int side)=>
            V(side*(2.26f*Mathf.Sin(HornSweep)-.096f),0,2.668f-1.61f*Mathf.Cos(HornSweep))-ArcPivot;

        // The two horns run forward toward the seam. The mouth is open,
        // including in the survey representation. Tip metal follows the
        // ground arc while both shoulders lift clear of it.
        private static void Crescent(ValleyMesh m,int lod)
        {
            int n=Detail(lod,48,24,12);
            Vector3 Edge(float u,float across,float height)
            {
                float t=Mathf.Abs(2*u-1);
                // Each resolution samples the exact 4.6 m shoulders.
                float phi=Mathf.Sign(2*u-1)*(t<=5f/6f ? t*.6f*Mathf.PI :
                    Mathf.Lerp(Mathf.PI*.5f,HornSweep,(t-5f/6f)*6));
                float w=.319f-.239f*Mathf.Pow(t,3);
                float d=across*w;
                return V((2.30f-d)*Mathf.Sin(phi),
                    .012f+.013f*Mathf.Cos(phi)+(.337f-.245f*Mathf.Pow(t,5))*height,
                    2.48f-(1.65f-d)*Mathf.Cos(phi))-ArcPivot;
            }
            for(int i=0;i<n;i++)
            {
                float a=(float)i/n,b=(i+1f)/n;
                uint paint=a<.074f || b>.926f?Tooth:i%5==1?Graphite:Basalt;
                void Band(float x,float y,float p,float q,uint color)
                {
                    m.Quad(Edge(a,p,q),Edge(b,p,q),Edge(b,x,y),Edge(a,x,y),color);
                }
                Band(0,.1f,0,.86f,paint);
                Band(0,.86f,.14f,1,paint);
                Band(.14f,1,.91f,1,paint);
                Band(.91f,1,1,.82f,paint);
                Band(1,.82f,1,.1f,Scrape);
                Band(1,.1f,0,.1f,Nickel);
                if(lod==0 && i%2==1)
                {
                    var p=Edge(a,.41f,1);
                    m.Pipe(p-Up(.005f),p+Up(.004f),.016f,Obsidian,6);
                }
            }
            for(int s=-1;s<=1;s+=2)
            {
                float end=s>0?1:0;
                var outer=Edge(end,0,.1f);var inner=Edge(end,1,.1f);
                var top=Edge(end,.5f,1);
                var point=Horn(s);
                void ToothSide(Vector3 a,Vector3 b)
                {
                    m.Triangle(a,b,point,Tooth);
                    m.Triangle(b,a,point,Tooth);
                }
                ToothSide(outer,inner);ToothSide(inner,top);ToothSide(top,outer);
                var mount=V(1.494f*s,.405f,1.2f)-ArcPivot;
                var p=Edge(.5f+.214f*s,.52f,1);
                m.Beam(mount,p,.113f,.095f,Bronze);
                if(lod<2)Hub(m,mount,Vector3.up,.075f,.035f,lod);
            }
            int pins=lod==2?2:3;
            for(int i=-pins;i<=pins;i++)
                Hub(m,Edge(.5f+.419f*i/pins,.535f,1),Vector3.up,.072f,.029f,lod);
        }

        // Twin perforated leaves on a common shaft. Actual holes reveal
        // the pan below. A lighter punched pattern carries through medium.
        private static void Screens(ValleyMesh m,int lod)
        {
            int nx=Detail(lod,12,7,5),nz=Detail(lod,7,4,1);
            for(int s=-1;s<=1;s+=2)
            {
                Vector3 P(float u,float v)
                {
                    float end=.893f+.368f*u*u;
                    float x=.076f+u*(1.185f+.199f*v);
                    return V(s*x,.48f-.167f*v,Mathf.Lerp(-.122f,end,v))-SievePivot;
                }
                void Panel(Vector3 a,Vector3 b,Vector3 c,Vector3 d)
                {
                    if(s<0)m.Quad(a,b,c,d,Nickel);else m.Quad(d,c,b,a,Nickel);
                }
                for(int x=0;x<nx;x++)
                {
                    float a=(float)x/nx,b=(x+1f)/nx;
                    m.Beam(P(a,0),P(b,0),.055f,.093f,Scrape);
                    m.Beam(P(a,1),P(b,1),.057f,.069f,Scrape);
                    if(lod==2){Panel(P(a,0),P(b,0),P(b,1),P(a,1));continue;}
                    for(int z=0;z<nz;z++)
                    {
                        float c=(float)z/nz,d=(z+1f)/nz;
                        int corners=lod==0?8:4;
                        Vector3 Cell(int i,bool hole)
                        {
                            float angle=i*Turn/corners+Mathf.PI*.25f;
                            float u=Mathf.Cos(angle),v=Mathf.Sin(angle);
                            float r=hole?.285f:.5f/Mathf.Max(Mathf.Abs(u),Mathf.Abs(v));
                            return P((x+.5f+u*r)/nx,(z+.5f+v*r)/nz);
                        }
                        for(int j=0;j<corners;j++)
                        {
                            var l=Cell(j,true);var r=Cell(j+1,true);
                            Panel(Cell(j,false),Cell(j+1,false),r,l);
                            if(lod==0)
                            {
                                var depth=Up(.027f);
                                if(s>0)m.Quad(l,r,r-depth,l-depth,Iron);
                                else m.Quad(l-depth,r-depth,r,l,Iron);
                            }
                        }
                    }
                }
                m.Beam(P(1,0),P(1,1),.061f,.099f,Bronze);
                m.Beam(P(0,0),P(0,1),.055f,.062f,Iron);
            }
            m.Pipe(V(-1.282f,0,0),V(1.282f,0,0),.034f,Iron,8);
        }

        // FS-M02. One rigid yoke with two lightened arms. Starting at
        // the rear bearing, rotation about -X raises and extends the load.
        private static void Rockers(ValleyMesh m,int lod)
        {
            for(int s=-1;s<=1;s+=2)
            {
                var axis=Vector3.right*s;
                var a=axis*.405f;var b=Trunnion+axis*.235f;
                var d=(b-a).normalized;
                var q=Vector3.Cross(d,Vector3.right).normalized;
                if(lod==2)m.Beam(a,b,.127f,.147f,Graphite);
                else
                {
                    m.Beam(a+q*.059f,b+q*.059f,.118f,.068f,Graphite);
                    m.Beam(a-q*.059f,b-q*.059f,.118f,.054f,Basalt);
                    m.Beam(a,a+d*.24f,.139f,.162f,Basalt);
                    m.Beam(b-d*.22f,b,.128f,.163f,Graphite);
                    m.Beam(Vector3.Lerp(a,b,.44f),Vector3.Lerp(a,b,.57f),.115f,.143f,Iron);
                }
                Hub(m,a,axis,.114f,.091f,lod);
                Hub(m,b,axis,.105f,.086f,lod);
            }
            m.Pipe(Trunnion-Vector3.right*.249f,Trunnion+Vector3.right*.249f,.073f,Iron,10);
        }

        // FS-U07 broad end aft. The small prow lies between the two
        // chutes. Keep the wide transfer lip and the centre open at all LODs.
        private static void Hopper(ValleyMesh m,int lod)
        {
            var rim=new[]{V(.694f,0,-1.28f),V(.195f,0,.15f),V(.118f,0,.22f),
                V(-.118f,0,.22f),V(-.195f,0,.15f),V(-.694f,0,-1.28f),
                V(-.63f,0,-1.395f),V(.63f,0,-1.395f)};
            Vector3 P(int i,float r,float h)
            {
                var p=rim[i%rim.Length];
                return V(p.x*r,h,(p.z+.66f)*r-.66f);
            }
            var mid=V(0,.081f,-.66f);
            for(int i=0;i<rim.Length;i++)
            {
                int j=i+1;
                void Join(float a,float y,float b,float h,uint color)=>
                    m.Quad(P(i,a,y),P(i,b,h),P(j,b,h),P(j,a,y),color);
                m.Triangle(mid,P(j,.746f,.081f),P(i,.746f,.081f),Iron);
                m.Triangle(mid-Up(.102f),P(i,.82f,-.021f),P(j,.82f,-.021f),Obsidian);
                Join(.82f,-.021f,.984f,.724f,Graphite);
                Join(.984f,.724f,1,.785f,Scrape);
                Join(1,.785f,.994f,.8f,Nickel);
                Join(.994f,.8f,.914f,.8f,i==6?Tooth:Alloy);
                Join(.914f,.8f,.746f,.081f,Iron);
                if(lod==0 && (i==0 || i==4 || i==6))
                {
                    for(int k=0;k<6;k++)
                    {
                        var a=P(i,.985f,.747f);var b=P(j,.985f,.747f);
                        var axis=Vector3.Cross(Vector3.up,(b-a).normalized);
                        var p=Vector3.Lerp(a,b,(k+.5f)/6);
                        m.Pipe(p-axis*.007f,p+axis*.012f,.016f,Seam,6);
                    }
                }
            }
            m.Housing(V(0,.014f,-.068f),V(.347f,.16f,.251f),.048f,.022f,Graphite);
            m.Pipe(V(-.185f,0,0),V(.185f,0,0),.096f,Scrape,10);
        }

        // Three fitted ore envelopes. RidgeHarvestModel moves the reported
        // load through the scoop and hopper or out of the Sifter's rear bin.
        private static void Stones(ValleyMesh m,int lod,int shape)
        {
            int n=Detail(lod,28,14,8);
            Vector3 Plan(float u,float r,float h)
            {
                float x=Mathf.Cos(Turn*u)*r,z=Mathf.Sin(Turn*u)*r;
                switch(shape)
                {
                    case 0:return V(x*(1.04f-.09f*z),h*(.639f-.256f*z),.969f*z+.07f*x*x);
                    case 1:return V(x*1.33f,h*.342f-.25f*z,.46f*z);
                    default:return V(x*(.318f-.175f*z),h*.734f,z*.58f);
                }
            }
            float Level(float t)=>.974f+.034f*Mathf.Cos(Turn*t*3)+.047f*Mathf.Sin(Turn*t*5);
            Strip(m,n,u=>Plan(u,.738f,.019f),u=>Plan(u,.94f,.748f),Ore);
            if(shape==2)
            {
                // Keep the Sifter's floor, shoulders and peak. Break up the
                // old smooth lid with visible ore even at the coarsest level.
                Vector3 Edge(float u)=>Plan(u,.613f,Level(u)-.13f);
                Strip(m,n,u=>Plan(u,.94f,.748f),Edge,Rubber);
                Lid(m,n,Edge,Plan(0,0,.905f),Ore,true);
                int chunks=Detail(lod,28,14,7);
                for(int i=0;i<chunks;i++)
                {
                    float t=i/(float)chunks;
                    float radius=.111f-.032f*t;
                    var p=Plan(i*.618034f,.616f*Mathf.Sqrt(t),1.056f-.089f*t);
                    AlloyChip(m,p-Up(radius),radius,i);
                }
                return;
            }
            Strip(m,n,u=>Plan(u,.94f,.748f),u=>Plan(u,.613f,Level(u)),Rubber);
            Lid(m,n,u=>Plan(u,.613f,Level(u)),Plan(0,0,1.056f),Ore,true);
            if(lod==2)return;
            int chips=lod==0?49:12;
            for(int i=0;i<chips;i++)
            {
                float u=i*.618034f,r=.847f*Mathf.Sqrt((i+.6f)/chips);
                float size=.092f*(.53f+.117f*(i%5));
                var p=Plan(u,r,Mathf.Lerp(1.006f,.735f,r*r));
                var paint=i%4==0?Sill:i%3==0?Iron:Boot;
                m.Prism(p,V(size*1.27f,size,size*1.17f),paint,Quaternion.Euler(i*19,i*41,i*29));
            }
        }
    }
}
#endif
