#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // One-off native transfer. Root is the centre of the surveyed shore at
    // water height. +Z heads out to open water. All coordinates are metres.
    public static class RidgeDockGeometry
    {
        private const string Civic="DockCU", Panes="DockGlassCU", Shop="DockFS";
        public static readonly string[] Keys={Civic,Panes,Shop};
        private const float Deck=.75f, Plinth=Deck+.012f, Lane=2.5f, Slip=5.5f;
        private const float Pier=6.96f, WinchX=9.15f, EndPost=19.96f, LampX=4.38f, LampZ=-.47f;
        private const float DrumX=7.32f, DrumZ=-4.78f;
        private const float Entry=-9f, End=21f;
        private const uint Pearl=0xe8e3d9, Bone=0xcecbc1, Enamel=0xf3efe8, Clay=0xbab5a8,
            Weather=0xa09b90, Stone=0x01969489, DarkStone=0x0159544e, Wet=0x02888680,
            Graphite=0x434247, Coal=0x29292e, Shadow=0x16181d, Tyre=0x212329, Salt=0x57584a,
            Nickel=0x999fa4, Steel=0x686d74, RedBrass=0x9d6432, Brass=0xd79e52,
            Edge=0xf1c97f, Dull=0x77512d, Bronze=0xad7842, Yellow=0xecad32,
            Cobalt=0x1c469a, Blue=0x133378, Deep=0x0e234b, WhiteHeat=0xbeffdaa0, Ember=0xb9ff932f;
        private static Vector3 V(float x,float y,float z)=>new Vector3(x,y,z);
        private static readonly Vector3 Up=Vector3.up, Out=Vector3.forward, Across=Vector3.right;
        private static Vector3 Lamp(int side)=>V(side*LampX,1.62f,LampZ);
        private static Vector3 Bollard(int side)=>V(side*Pier,1.25f,EndPost);
        private static Vector3 WorkLight(bool fs)=>fs?V(DrumX,2.17f,-1.915f):V(0,4.28f,-2.53f);

        public static (string name,Vector3 point)[] Sockets(string key)
        {
            if(key==Panes)return Array.Empty<(string,Vector3)>();
            if(key!=Civic && key!=Shop)throw new ArgumentOutOfRangeException(nameof(key));
            var points=new List<(string,Vector3)>
            {
                ("LandAccess",V(0,Deck,Entry)),("Gangway",V(0,Plinth,-1.75f)),
                ("Transfer",V(0,Deck,0)),("Berth",V(0,0,End*.5f)),("Mouth",V(0,0,End)),
                ("PortBollard",Bollard(-1)),("StarboardBollard",Bollard(1)),
                ("PortLamp",Lamp(-1)),("StarboardLamp",Lamp(1)),("WorkLight",WorkLight(key==Shop)),
                ("PortFender",V(-Slip,.29f,10.5f)),("StarboardFender",V(Slip,.29f,10.5f))
            };
            if(key==Civic)points.Add(("Glass",Vector3.zero));
            else
            {
                points.Add(("PortWinch",V(-WinchX,1.67f,1.11f)));
                points.Add(("StarboardWinch",V(WinchX,1.67f,1.11f)));
            }
            return points.ToArray();
        }

        public static Mesh Take(string key,int lod)
        {
            if(lod<0 || lod>2)throw new ArgumentOutOfRangeException(nameof(lod));
            if(key!=Civic && key!=Shop && key!=Panes)throw new ArgumentOutOfRangeException(nameof(key));
            var model=new Model(lod,key==Shop);
            if(key!=Panes) model.Landing();
            if(key==Shop) model.Foundry();
            else model.Terminal(key==Panes);
            Mesh mesh=model.Mesh.Bake(key+"_LOD"+lod,true);
            CheckOpening(mesh);
            return mesh;
        }

        // Reject a wet triangle joining opposite fingers even when every
        // vertex is on a finger, e.g. a rail spanning the launch opening.
        private static void CheckOpening(Mesh mesh)
        {
            Vector3[] p=mesh.vertices;
            foreach(Vector3 v in p)
            {
                if(Mathf.Abs(v.x)>12.0001f || v.z<Entry-.0001f || v.z>End+.0001f)
                    throw new InvalidOperationException(mesh.name+" exceeds the surveyed footprint at "+v);
                if(Mathf.Abs(v.x)<Lane-.0001f && v.y>Plinth+.0001f && v.y<3.45f)
                    throw new InvalidOperationException(mesh.name+" blocks the approach at "+v);
            }
            int[] t=mesh.triangles;
            for(int i=0;i<t.Length;i+=3)
            {
                Vector3 a=p[t[i]], b=p[t[i+1]], c=p[t[i+2]];
                if(a.z<=.0001f && b.z<=.0001f && c.z<=.0001f)continue;
                if(Mathf.Min(a.x,Mathf.Min(b.x,c.x))>=Slip-.0001f ||
                   Mathf.Max(a.x,Mathf.Max(b.x,c.x))<=-Slip+.0001f)continue;
                throw new InvalidOperationException(mesh.name+" crosses the clear slip at "+a+" / "+b+" / "+c);
            }
        }

        private sealed class Model
        {
            internal readonly ValleyMesh Mesh=new ValleyMesh();
            private readonly int lod;
            private readonly bool fs;
            private bool Close=>lod==0;
            private bool Far=>lod==2;
            private int Count(int a,int b,int c)=>Close?a:Far?c:b;
            private uint Rail=>fs?Brass:Nickel;
            private uint Base=>fs?Graphite:Weather;
            internal Model(int detail,bool foundry){lod=detail;fs=foundry;}

            private void Rod(Vector3 a,Vector3 b,float radius,uint color)
                =>Mesh.Pipe(a,b,radius,color,Count(8,6,4),1,false);

            // Outward-wound plated surface with metric edge coordinates.
            // Ordinary paint is authored in sRGB. The clear material takes
            // white/zero on its outside only, with independent opaque seals.
            private void Plate(Vector3 a,Vector3 b,Vector3 c,Vector3 d,uint color)
            {
                Color tint=new Color32((byte)(color>>16),(byte)(color>>8),(byte)color,(byte)(color>>24));
                Color32 paint=tint.linear;
                Vector3 n=Vector3.Cross(b-a,d-a).normalized;
                float w=(b-a).magnitude,h=(d-a).magnitude,w1=(c-d).magnitude,h1=(c-b).magnitude;
                int i=Mesh.Add(a,n,paint,new Vector4(0,0,w,h));
                Mesh.Add(b,n,paint,new Vector4(w,0,0,h1));
                Mesh.Add(c,n,paint,new Vector4(w1,h1,0,0));
                Mesh.Add(d,n,paint,new Vector4(0,h,w1,0));
                Mesh.Face(i,i+1,i+2,i+3);
            }

            // Both level shoes seat on the sill behind a single ribbed fall.
            // The bank render batch yields to the new surface, not the collider.
            private const float Quay=4.03f, Bearing=2.18f, Approach=-2.34f;
            private void BluewayApron()
            {
                const float gate=-1.75f, shoe=-1.28f, rear=-8.74f;
                // The level service gauge overlaps 1.0 m or 0.5 m of bank.
                // Carry the last 100 mm of the shorter nose on the dry sill.
                const float knee=-.40f, toe=.04f;
                int flutes=Count(30,18,8);
                void Course(float a,float b,bool seam)
                {
                    uint skin=seam?Graphite:Clay;
                    void Strip(float start,float y0,float end,float y1,uint color)
                        =>Plate(V(a,y0,start),V(a,y1,end),V(b,y1,end),V(b,y0,start),color);
                    Strip(Entry,Deck,rear,Plinth,Base);
                    Strip(rear,Plinth,-3.24f,Plinth,seam?Steel:Weather);
                    Strip(-3.24f,Plinth,gate,Plinth,skin);
                    Strip(gate,Plinth,shoe,Deck,skin);
                    Strip(shoe,Deck,knee,Deck,skin);
                    Strip(knee,Deck,0,toe,skin);
                    Strip(0,toe,0,-.556f,seam?Graphite:Wet);
                }
                for(int i=0;i<flutes;i++)
                {
                    float a=Mathf.Lerp(-Bearing,Bearing,(float)i/flutes);
                    float b=Mathf.Lerp(-Bearing,Bearing,(i+1f)/flutes);
                    if(Far) Course(a,b,false);
                    else
                    {
                        float groove=Close?.032f:.054f;
                        Course(a,b-groove,false);
                        Course(b-groove,b,true);
                    }
                }
                for(int side=-1;side<=1;side+=2)
                {
                    const float wing=11.98f-Quay;
                    Mesh.Box(side*(Quay+wing*.5f),.094f,-.09f,wing,1.30f,.18f,Stone);
                    Color32 paint=new Color32(43,48,53,0);
                    // One fanned profile from the dry jamb to the waterline.
                    void Face(Vector3 a,Vector3 b,Vector3 c,Vector3 d,uint coat)
                    {
                        if(side>0)Plate(a,b,c,d,coat);
                        else Plate(d,c,b,a,coat);
                    }
                    Vector3 At(float x,float y,float z)=>V(side*x,y,z);
                    void Cover(float inner,float outer,float z0,float y0,float z1,float y1)
                        =>Face(At(inner,y0,z0),At(inner,y1,z1),At(outer,y1,z1),At(outer,y0,z0),Weather);
                    Cover(Bearing,Lane,Entry,Deck,rear,Plinth);
                    Cover(Bearing,Lane,rear,Plinth,Approach,Plinth);
                    Cover(Bearing,Quay,Approach,Plinth,gate,Plinth);
                    Cover(Bearing,Quay,gate,Plinth,shoe,Deck);
                    // Share the actual section edges across finish, apron
                    // and submerged face. No floating ends or inner gussets.
                    const float throat=3.48f;
                    int courses=Count(13,8,3);
                    Vector3 Head(float t)=>At(Mathf.Lerp(Bearing,throat,t),Deck,knee);
                    Vector3 Rim(float t)=>At(Mathf.Lerp(Bearing,Quay,t),toe,0);
                    void Panel(float t,float u,uint coat)
                    {
                        var a=Head(t);var b=Head(u);
                        var r=Rim(t);var q=Rim(u);
                        Face(At(side*a.x,Deck,shoe),a,b,At(side*b.x,Deck,shoe),coat);
                        Face(a,r,q,b,coat);
                        Face(r,At(side*r.x,-.556f,0),At(side*q.x,-.556f,0),q,coat==Clay?Wet:coat);
                    }
                    Cover(throat,Quay,shoe,Deck,knee,Deck);
                    for(int j=0;j<courses;j++)
                    {
                        float t=(float)j/courses,u=(j+1f)/courses;
                        float seam=Far?u:u-.23f/courses;
                        Panel(t,seam,Clay);
                        if(!Far) Panel(seam,u,Graphite);
                    }
                    // The cheek faces the water, the outer return the incline.
                    void Gusset(Vector3 a,Vector3 b,Vector3 c)
                    {
                        if(side<0)(b,c)=(c,b);
                        Vector3 n=Vector3.Cross(b-a,c-a).normalized;
                        int first=Mesh.Add(a,n,paint);
                        Mesh.Add(b,n,paint);Mesh.Add(c,n,paint);
                        Mesh.Face(first,first+1,first+2);
                    }
                    Gusset(Head(1),Rim(1),At(Quay,Deck,0));
                    Gusset(Head(1),At(Quay,Deck,0),At(Quay,Deck,knee));
                    var outer=At(2.79f,.786f,Approach);
                    var flare=At(Quay,.786f,-.06f);
                    Mesh.Beam(outer-Up*.018f,flare-Up*.018f,.102f,.108f,Steel);
                    RailRun(outer+Up*.032f-Out*.005f,flare+Up*.032f-Out*.135f,2,.84f);
                }
            }

            internal void Landing()
            {
                if(!fs) BluewayApron();
                else
                {
                    // Flush 5 m landing. Leave the last 1.01 m of the real level
                    // bank exposed for the two ramp noses and avoid a second
                    // coplanar top face. Both ends taper up to the 12 mm finish.
                    int bays=Count(28,14,4);
                    for(int i=0;i<bays;i++)
                    {
                        float z0=Mathf.Lerp(-8.74f,-1.75f,(float)i/bays);
                        float z1=Mathf.Lerp(-8.74f,-1.75f,(i+1f)/bays);
                        float seam=Close?z1-.038f:z1;
                        Plate(V(-Lane,Plinth,z0),V(-Lane,Plinth,seam),V(Lane,Plinth,seam),V(Lane,Plinth,z0),
                            i%3==0?Steel:Graphite);
                        if(Close) Mesh.Box(0,.747f,z1-.019f,4.997f,.03f,.038f,Bronze);
                    }
                    Plate(V(-Lane,Deck,Entry),V(-Lane,Plinth,-8.74f),V(Lane,Plinth,-8.74f),V(Lane,Deck,Entry),Base);
                    Plate(V(-Lane,Plinth,-1.75f),V(-Lane,Deck,-1.01f),V(Lane,Deck,-1.01f),V(Lane,Plinth,-1.75f),Base);
                    Mesh.Box(0,.094f,-.09f,23.96f,1.30f,.18f,DarkStone);
                }
                for(int s=-1;s<=1;s+=2)
                {
                    int rows=Count(6,3,1), cols=Count(6,4,1);
                    float w=(12-Lane)/cols,d=-Entry/rows;
                    for(int i=0;i<rows;i++)
                    for(int j=0;j<cols;j++)
                    {
                        float x=s*(Lane+w*(j+.5f));
                        uint coat=fs?((i+j)%4==1?DarkStone:Graphite):((i+j)%4==1?Stone:Wet);
                        if(fs || Lane+j*w>=Quay || Entry+d*(i+1)<=Approach)
                        {
                            Mesh.Box(x,Plinth-.068f,Entry+d*(i+.5f),w-.006f,.136f,d-.006f,coat);
                            continue;
                        }
                        // Trim actual paving to the apron, including reduced levels.
                        float x0=Lane+j*w,x1=x0+w,z0=Entry+d*i,z1=z0+d;
                        if(z0<Approach)
                            Mesh.Box(x,Plinth-.068f,(z0+Approach)*.5f,w-.006f,.136f,Approach-z0-.003f,coat);
                        if(x1>Quay)
                        {
                            float from=Mathf.Max(z0,Approach);
                            Mesh.Box(s*(x1+Quay)*.5f,Plinth-.068f,(from+z1)*.5f,x1-Quay-.003f,.136f,z1-from-.003f,coat);
                        }
                    }
                    if(fs)
                    {
                        Mesh.Box(s*2.555f,.784f,-4.49f,.105f,.07f,8.92f,Rail);
                        RailRun(V(s*2.71f,Plinth,-.21f),V(s*2.71f,Plinth,-8.81f),5,.84f);
                    }
                    else Mesh.Box(s*2.555f,.784f,-5.645f,.105f,.07f,6.61f,Rail);
                    RailRun(V(s*(fs?10.37f:8.39f),Plinth,-.18f),V(s*11.79f,Plinth,-.18f),fs?1:3,.84f);
                    if(!fs) RailRun(V(s*11.79f,Plinth,-.18f),V(s*11.79f,Plinth,-1.69f),1,.84f,true);
                    Light(s);
                    Finger(s);
                }
            }

            private void RailRun(Vector3 a,Vector3 b,int panels,float height,bool sharedFirst=false)
            {
                Vector3 top=Up*height;
                if(Far)
                {
                    Mesh.Beam(a+top,b+top,.068f,.072f,Rail);
                    panels=Mathf.Max(1,panels/2);
                }
                else
                {
                    Rod(a+top,b+top,.036f,Rail);
                    Rod(a+top*.52f,b+top*.52f,.021f,Rail);
                }
                for(int i=sharedFirst?1:0;i<=panels;i++)
                {
                    Vector3 p=Vector3.Lerp(a,b,(float)i/panels);
                    if(!Far)Rod(p,p+top,.032f,Rail);
                    else Mesh.Beam(p,p+top,.064f,.064f,Rail);
                    if(Close) Mesh.Drum(p+Up*.05f,.073f,.061f,.10f,Base,6);
                }
            }

            private void Light(int side)
            {
                Vector3 p=Lamp(side);
                int n=Count(12,8,5);
                Mesh.Drum(p-Up*.505f,.105f,.082f,.735f,fs?Dull:Steel,n);
                Mesh.Drum(p,.108f,.108f,.30f,WhiteHeat,n);
                if(!Far)
                {
                    Mesh.Drum(p-Up*.755f,.165f,.148f,.216f,Base,n);
                    Mesh.Drum(p-Up*.155f,.092f,.145f,.10f,Rail,n);
                    Mesh.Drum(p+Up*.151f,.14f,.095f,.071f,Rail,n);
                }
            }

            private void Moor(Vector3 top)
            {
                uint paint=fs?Brass:Nickel;
                int n=Count(16,9,6);
                Mesh.Drum(top-Up*.244f,.137f,.157f,.414f,paint,n);
                Mesh.Drum(top-Up*.045f,.239f,.217f,.09f,paint,n);
                Mesh.Drum(top-Up*.445f,.267f,.196f,.11f,fs?Bronze:Steel,n);
                if(!Close)return;
                Mesh.Drum(top-Up*.422f,.197f,.172f,.055f,fs?Edge:Bone,n);
                Mesh.Drum(top-Up*.005f,.066f,.068f,.018f,Coal,9);
            }

            private void Finger(int s)
            {
                float x=s*Pier;
                float end=fs?20.75f:20.92f;
                float mid=end*.5f;
                // FS carries a dry stringer above exposed piles. CU carries
                // the continuous immersed cheek of the pontoon instead.
                float underside=fs?.187f:-.115f;
                if(Far)Mesh.Box(x,(Deck+underside)*.5f,mid,2.12f,Deck-underside,end,Base);
                else
                {
                    Mesh.Housing(V(x,(.695f+underside)*.5f,mid),V(2.06f,.695f-underside,end),.23f,.065f,fs?Coal:Weather);
                    int spans=Close?14:7;
                    float step=end/spans;
                    for(int i=0;i<spans;i++)
                    {
                        float z=step*(i+.5f);
                        Mesh.Box(x,Deck-.055f,z,2.075f,.11f,step-.015f,fs?Steel:(i%4==1?Clay:Bone));
                        for(int side=-1;side<=1;side+=2)
                        {
                            float edge=x+side*1.05f;
                            Mesh.Box(edge,fs?.416f:.31f,z,.16f,fs?.538f:.75f,step-.038f,fs?(i%3==1?Graphite:Clay):Bone);
                            if(Close)
                            {
                                Mesh.Box(edge,.652f,z,.19f,.064f,step-.028f,fs?Bronze:Nickel);
                                Mesh.Box(edge,fs?.225f:.16f,z,.172f,.055f,step-.026f,Salt);
                                for(int j=-1;j<=1;j+=2)
                                {
                                    Vector3 bolt=V(edge,.498f,z+j*(step*.5f-.126f));
                                    Rod(bolt+Across*(side*.071f),bolt+Across*(side*.103f),.036f,Steel);
                                }
                            }
                        }
                        if(Close && fs)
                            for(int k=-3;k<=3;k++) Mesh.Box(x+k*.219f,.751f,z,.018f,.009f,step-.064f,Graphite);
                    }
                }
                RailRun(V(x+s*.958f,Deck,fs?2.36f:.18f),V(x+s*.958f,Deck,19.99f),10,.86f);
                if(fs) RailRun(V(x-s*.96f,Deck,.18f),V(x-s*.96f,Deck,19.99f),10,.86f);
                else if(!Far) RailRun(V(x-s*.94f,Deck,.08f),V(x-s*.94f,Deck,12.81f),7,.23f);
                Moor(Bollard(s));
                Moor(V(fs?s*5.22f:x-s*.33f,1.25f,fs?-.44f:16.58f));
                if(!fs && !Far)Moor(V(x,1.25f,5.05f));
                for(int i=0;i<=4;i++)
                {
                    float z=Mathf.Lerp(.61f,20.39f,i*.25f);
                    if(!Far || i%2==0)
                    {
                        for(int side=-1;side<=1;side+=2)
                        {
                            float px=x+.61f*side;
                            Mesh.Drum(V(px,-1.24f,z),.231f,.238f,3.63f,fs?DarkStone:Steel,Count(10,7,5));
                            if(!Far)Mesh.Drum(V(px,-.064f,z),.251f,.249f,.246f,Salt,8);
                            if(Close)Mesh.Drum(V(px,.364f,z),.28f,.327f,.19f,Base,10);
                        }
                    }
                    // The full inner rubber face is at x=±5.5, never a
                    // centre line of a bumper that projects into the berth.
                    float inner=s*(Slip+.17f);
                    Mesh.Box(inner,.29f,z,.34f,.91f,.317f,Tyre);
                    Mesh.Box(s*5.835f,.285f,z,.36f,.57f,.285f,Base);
                    if(!Far)
                    {
                        Mesh.Drum(V(inner,.76f,z),.11f,.094f,.091f,Rail,8);
                        if(!fs || i!=0)Mesh.Box(x+s*1.15f,.28f,z,.32f,.91f,.33f,Tyre);
                    }
                }
                if(fs)
                {
                    if(!Far)
                    {
                        Vector3 a=V(x-.96f,Deck+.86f,19.99f);
                        for(int j=1;j<=8;j++)
                        {
                            float angle=j*Mathf.PI/8;
                            Vector3 b=V(x-.96f*Mathf.Cos(angle),a.y,19.99f+.694f*Mathf.Sin(angle));
                            Rod(a,b,.036f,Brass);
                            if(j%2==0)Rod(b-Up*.86f,b,.033f,Brass);
                            a=b;
                        }
                    }
                    Mesh.Pipe(V(x-.78f,.37f,20.811f),V(x+.78f,.37f,20.811f),.184f,Tyre,Count(12,8,6));
                    Winch(s);
                }
                else if(!Far)
                {
                    // Return run on deck, clear of both the centre and the wet lip.
                    Vector3 a=V(s*8.46f,.915f,-.368f), b=V(s*11.33f,.915f,-.368f);
                    Rod(a,b,.081f,Nickel); Rod(a-Up*.172f,a,.087f,Steel); Rod(b-Up*.172f,b,.087f,Steel);
                    for(int i=0;i<4;i++) Rod(Vector3.Lerp(a,b,i/3f),Vector3.Lerp(a,b,i/3f)+Across*.061f,.112f,Base);
                }
            }

            // CU-N01. A round return on the port side, a swept crown and
            // quite different folded knuckle on starboard. Inner and outer
            // contours are independent to keep a real deep, chamfered lip.
            private readonly List<(Vector2 shell,Vector2 lining)> section=new();
            private static Vector2 Q(Vector2 a,Vector2 b,Vector2 c,float t)
                =>Vector2.Lerp(Vector2.Lerp(a,b,t),Vector2.Lerp(b,c,t),t);

            private void Profile()
            {
                section.Add((new Vector2(-11.86f,.735f),new Vector2(-11.12f,.735f)));
                void Bend(Vector2 a,Vector2 b,Vector2 c,Vector2 d,int count)
                {
                    var from=section[section.Count-1];
                    for(int j=1;j<=count;j++)
                    {
                        float t=(float)j/count;
                        section.Add((Q(from.shell,a,b,t),Q(from.lining,c,d,t)));
                    }
                }
                Bend(new(-11.91f,2.91f),new(-10.12f,3.59f),new(-11.16f,2.49f),new(-9.83f,3.01f),Count(6,4,2));
                Bend(new(-6.51f,5.51f),new(.72f,5.51f),new(-6.47f,4.92f),new(.72f,4.92f),Count(10,6,4));
                Bend(new(5.29f,5.47f),new(10.09f,3.54f),new(5.01f,4.92f),new(9.55f,2.97f),Count(8,5,3));
                section.Add((new(11.83f,1.69f),new(10.81f,1.69f)));
                section.Add((new(10.55f,.735f),new(9.45f,.735f)));
            }

            private static Vector3 RoofPoint(Vector2 p,float t)
            {
                float rise=Mathf.Clamp01((p.y-.76f)/3.74f);
                float lip=-1.39f-.73f*rise+.21f*p.x/12f;
                float sweep=Mathf.Sin(t*Mathf.PI)*rise;
                return V(p.x,p.y+.49f*sweep,Mathf.Lerp(-8.86f,lip,t));
            }

            private Vector3 Outer(int i,float t,float depth=0)
            {
                var p=section[i];
                return RoofPoint(p.shell,t)+depth*(RoofPoint(p.shell,t)-RoofPoint(p.lining,t)).normalized;
            }

            private Vector3 Inner(int i,float t)=>RoofPoint(section[i].lining,t);

            private float Ceiling(float x,float z)
            {
                for(int i=1;i<section.Count;i++)
                {
                    float left=section[i-1].lining.x,right=section[i].lining.x;
                    if(x<left || x>right)continue;
                    Vector2 p=Vector2.Lerp(section[i-1].lining,section[i].lining,(x-left)/(right-left));
                    return RoofPoint(p,Mathf.InverseLerp(-8.86f,RoofPoint(p,1).z,z)).y;
                }
                throw new ArgumentOutOfRangeException(nameof(x));
            }

            internal void Terminal(bool transparent)
            {
                Profile();
                if(!transparent)Shell();
                foreach(int side in new[]{-1,1})
                {
                    Lounge(side,-2.97f,true,transparent);
                    Lounge(side,-7.97f,false,transparent);
                    if(transparent)continue;
                    WaitingRoom(side);
                }
                if(transparent)return;
                Portal(-2.63f,1);
                Portal(-8.26f,-1);
                Vector3 lamp=WorkLight(false);
                Mesh.Box(lamp.x,lamp.y,lamp.z,1.13f,.056f,.091f,WhiteHeat);
                if(!Far)
                {
                    for(int i=0;i<3;i++)
                    {
                        float z=-3.48f-i*1.91f;
                        Mesh.Box(0,4.5f,z,4.22f,.12f,.182f,Deep);
                        Mesh.Box(0,4.426f,z,3.9f,.043f,.124f,WhiteHeat);
                        for(int sign=-1;sign<=1;sign+=2)Rod(V(sign*1.86f,4.55f,z),V(sign*1.86f,5.42f,z),.041f,Steel);
                    }
                }
            }

            private void Shell()
            {
                int bands=Count(8,5,3);
                for(int i=0;i<section.Count-1;i++)
                {
                    int j=i+1;
                    for(int r=0;r<bands;r++)
                    {
                        float t0=(float)r/bands,t1=(r+1f)/bands;
                        uint cladding=(i+3*r)%9==0?Bone:(3*i+r)%5==0?Enamel:Pearl;
                        Plate(Outer(i,t0),Outer(i,t1),Outer(j,t1),Outer(j,t0),cladding);
                        Mesh.Quad(Inner(i,t0),Inner(j,t0),Inner(j,t1),Inner(i,t1),r==bands-1?Clay:Weather);
                        if(Far || (r%2==1 && r!=bands-1))continue;
                        // Standing seams with a raised crown and two bevels.
                        float s=t1-.056f;
                        Plate(Outer(i,s),Outer(i,s+.017f,.088f),Outer(j,s+.017f,.088f),Outer(j,s),Bone);
                        Plate(Outer(i,s+.017f,.088f),Outer(i,s+.043f,.088f),
                              Outer(j,s+.043f,.088f),Outer(j,s+.017f,.088f),Enamel);
                        Plate(Outer(i,s+.043f,.088f),Outer(i,t1),Outer(j,t1),Outer(j,s+.043f,.088f),Clay);
                        if(Close && i%2==0)
                        {
                            Vector3 corner=Vector3.Lerp(Outer(i,s+.024f,.079f),Outer(j,s+.024f,.079f),.15f);
                            Vector3 axis=(Outer(i,s)-Inner(i,s)).normalized;
                            Mesh.Pipe(corner,corner+axis*.025f,.024f,Steel,6);
                        }
                    }
                    // The chamfered panel forehead turns continuously over
                    // the prow. The fascia has its own panel-edge wear.
                    Vector3 a=Outer(i,1),b=Outer(j,1),c=Inner(j,1),d=Inner(i,1);
                    Vector3 e=Vector3.Lerp(a,d,.73f)+Out*.089f,f=Vector3.Lerp(b,c,.73f)+Out*.089f;
                    Plate(e,f,b,a,i%6==0?Bone:Pearl);
                    Plate(d,c,f,e,Clay);
                    Plate(Outer(i,0),Outer(j,0),Inner(j,0),Inner(i,0),Bone);
                    if(Close)
                    {
                        Vector3 face=Vector3.Lerp(Vector3.Lerp(a,e,.29f),Vector3.Lerp(b,f,.29f),.16f);
                        Mesh.Pipe(face-Out*.019f,face+Out*.017f,.022f,Steel,6);
                    }
                    if(!Far)
                    {
                        Rod(Inner(i,.975f),Inner(j,.975f),.061f,Blue);
                        Rod(Inner(i,.027f),Inner(j,.027f),.052f,Blue);
                    }
                }
            }

            // Aperture, copper reveal and opaque framing share the window
            // endpoints with the separate single-surface transparent part.
            private void Lounge(int side,float z,bool front,bool glass)
            {
                float dir=front?1:-1;
                const float sill=.973f;
                int panels=Count(8,5,3);
                float Top(float x)=>Mathf.Min(3.99f,Ceiling(x,z)-.22f);
                float X(int i)=>side*Mathf.Lerp(3.155f,9.70f,(float)i/panels);
                void Facade(Vector3 a,Vector3 b,Vector3 c,Vector3 d,uint tint)
                {
                    if(side*dir>0)Plate(a,b,c,d,tint);
                    else Plate(b,a,d,c,tint);
                }
                for(int i=0;i<panels;i++)
                {
                    float x=X(i),u=X(i+1);
                    Vector3 a=V(x,sill,z),b=V(u,sill,z),c=V(u,Top(u),z),d=V(x,Top(x),z);
                    if(glass){Facade(a,b,c,d,0xffffff);continue;}
                    Facade(d,c,V(u,Ceiling(u,z)+.09f,z),V(x,Ceiling(x,z)+.09f,z),Cobalt);
                    Vector3 push=Out*(dir*.045f);
                    // A continuous flat header has no paired internal end caps.
                    if(d.y!=c.y)Mesh.Beam(d+push,c+push,.123f,.132f,Blue);
                    else if(i==0 || Top(X(i-1))!=d.y)
                    {
                        int endPanel=i+1;
                        while(endPanel<panels && Top(X(endPanel+1))==d.y)endPanel++;
                        Mesh.Beam(d+push,V(X(endPanel),d.y,z)+push,.123f,.132f,Blue);
                    }
                    if(!Far)Rod(d+push+Up*.089f,c+push+Up*.089f,.021f,Nickel);
                    if(!Far && i%2==0)
                    {
                        Vector3 e=a+Up*1.12f,f=b+Up*1.12f;
                        Mesh.Beam(e+push,f+push,.074f,.042f,Blue);
                    }
                    Mesh.Beam(a+push,d+push,.109f,.101f,Deep);
                    if(i==panels-1)Mesh.Beam(b+push,c+push,.148f,.157f,Cobalt);
                    if(Close)
                    {
                        Mesh.Beam(a+push*2,d+push*2,.052f,.027f,Cobalt);
                        Rod(d-push*3,c-push*3,.022f,WhiteHeat);
                    }
                }
                if(glass)return;
                Mesh.Box(side*6.42f,.881f,z,6.77f,.286f,.36f,Bone);
                Mesh.Box(side*6.42f,1.025f,z,6.77f,.078f,.415f,Blue);
                // Ceramic cheek terminates against the soffit at the spring.
                float end=side*9.70f, sx=side*(side>0?10.59f:11.04f);
                float h=Ceiling(end,z);
                Facade(V(end,.748f,z),V(sx,.748f,z),V(sx,1.79f,z),V(end,h+.071f,z),Blue);
                if(!Far)Mesh.Beam(V(end,.758f,z),V(end,h,z),.215f,.252f,Deep);
            }

            private void Portal(float z,int outward)
            {
                // Keep the jambs and crown registered to the glazing and lamp.
                // The bend starts high enough that even the full 67 mm radius
                // of the distant rolled bead clears the 3.45 m landing gauge.
                const float jamb=2.65f, crown=4.10f, high=3.56f;
                const float radius=crown-high, span=jamb-radius;
                int n=Count(7,4,2);
                var path=new List<Vector3>{V(-span-radius,Plinth,z)};
                for(int s=-1;s<=1;s+=2)
                for(int i=0;i<=n;i++)
                {
                    float a=(s<0?i:n-i)*Mathf.PI/(2*n);
                    path.Add(V(s*(span+radius*Mathf.Cos(a)),high+radius*Mathf.Sin(a),z));
                }
                path.Add(V(span+radius,Plinth,z));
                for(int i=1;i<path.Count;i++)
                {
                    Vector3 a=path[i-1],b=path[i];
                    Vector3 EdgePoint(Vector3 p,float offset)
                    {
                        Vector3 foot=V(Mathf.Sign(p.x)*span,Mathf.Min(p.y,high),z);
                        return p+(p-foot).normalized*offset;
                    }
                    Vector3 e=EdgePoint(a,.512f),f=EdgePoint(b,.512f),r=Out*outward;
                    if(outward>0)Plate(a,b,f,e,Cobalt);else Plate(e,f,b,a,Cobalt);
                    Mesh.Quad(a-Out*.126f,b-Out*.126f,b+Out*.126f,a+Out*.126f,Deep);
                    Mesh.Quad(e-Out*.126f,e+Out*.126f,f+Out*.126f,f-Out*.126f,Blue);
                    Rod(a+r*.124f,b+r*.124f,Far?.067f:.047f,Blue);
                    if(!Far)
                    {
                        Rod(EdgePoint(a,.164f)+r*.035f,EdgePoint(b,.164f)+r*.035f,.047f,Deep);
                        Rod(EdgePoint(a,.475f)+r*.021f,EdgePoint(b,.475f)+r*.021f,.059f,Blue);
                    }
                }
                // Close the supralight, with a real recessed head at each end.
                Mesh.Box(0,4.828f,z-outward*.084f,4.12f,.54f,.16f,Blue);
                for(int s=-1;s<=1;s+=2)
                {
                    Mesh.Box(s*2.885f,4.35f,z-outward*.144f,.61f,1.21f,.212f,Deep);
                    Mesh.Box(s*2.897f,1.182f,z+outward*.09f,.313f,.84f,.126f,Shadow);
                    if(!Far)
                    {
                        for(int k=0;k<4;k++)
                            Mesh.Beam(V(s*2.758f,.891f+k*.171f,z+outward*.158f),
                                      V(s*3.033f,1.042f+k*.171f,z+outward*.158f),.028f,.073f,Yellow);
                    }
                }
            }

            private void WaitingRoom(int side)
            {
                float x=side*6.42f;
                // Keep a room behind the glass at every level, including
                // the silhouette of the waiting bench and the lit cove.
                Mesh.Box(side*9.735f,1.734f,-5.46f,.16f,2.033f,5.08f,Blue);
                Mesh.Box(x,1.301f,-4.72f,4.21f,.168f,.669f,Clay);
                Mesh.Box(x,1.568f,-5.005f,4.21f,.501f,.151f,Cobalt);
                Mesh.Box(x,1.029f,-4.785f,3.67f,.536f,.338f,Deep);
                Mesh.Box(x,3.203f,-4.112f,5.21f,.133f,.294f,Deep);
                Mesh.Box(x,3.114f,-4.112f,4.75f,.069f,.174f,WhiteHeat);
                for(int i=-1;i<=1;i+=2)
                {
                    float xx=x+i*1.83f;
                    Mesh.Box(xx,2.47f,-6.59f,.154f,3.5f,.195f,Deep);
                    if(!Far)Rod(V(xx,3.21f,-4.112f),V(xx,3.872f,-4.112f),.022f,Steel);
                }
                if(Far)return;
                for(int i=-2;i<=2;i++)
                {
                    float seat=x+i*.80f;
                    Mesh.Housing(V(seat,1.418f,-4.698f),V(.74f,.11f,.601f),.069f,.028f,Weather);
                    if(Close)Mesh.Box(seat,1.594f,-4.913f,.741f,.358f,.064f,Blue);
                }
                for(int i=-1;i<=1;i+=2)
                {
                    float seat=x+i*2.094f;
                    Mesh.Box(seat,1.278f,-4.70f,.105f,1.032f,.723f,Bone);
                    Mesh.Box(seat,1.80f,-4.70f,.142f,.065f,.745f,Pearl);
                }
                // Two indoor saplings with cylindrical planters and shaped
                // folded leaves. No wind weights on the works material.
                for(int pot=0;pot<2;pot++)
                {
                    Vector3 p=V(side*(pot==0?3.87f:8.93f),Plinth,-3.612f-pot*.286f);
                    Mesh.Drum(p+Up*.32f,.208f,.288f,.635f,Pearl,Count(12,8,6));
                    Mesh.Drum(p+Up*.636f,.269f,.263f,.042f,DarkStone,12);
                    Rod(p+Up*.634f,p+Up*1.852f,.038f,0x715340);
                    for(int i=0;i<(Close?15:7);i++)
                    {
                        float angle=i*2.40f+pot+side*.541f;
                        Vector3 dir=ValleyMesh.Radial(angle),perp=Vector3.Cross(Up,dir)*.135f;
                        Vector3 start=p+Up*(1.37f+i*.032f),mid=start+Up*.25f+dir*.24f;
                        Vector3 tip=mid+dir*.214f+Up*.095f;
                        uint color=i%2==1?0x507349u:0x769154u;
                        Vector3 a=mid+perp-Up*.074f,b=mid-perp-Up*.074f;
                        // Separate folded faces give the upper leaf its own
                        // normals and a darker underside around the midrib.
                        Vector3 rib=(start+tip)*.5f-Up*.014f;
                        Mesh.Triangle(start,b,tip,color);
                        Mesh.Triangle(start,tip,a,color);
                        Mesh.Triangle(start,a,rib,0x365235);
                        Mesh.Triangle(a,tip,rib,0x365235);
                        Mesh.Triangle(tip,b,rib,0x365235);
                        Mesh.Triangle(b,start,rib,0x365235);
                    }
                }
            }

            // FS-N01. The lower drum has an actual sector removed. Folded
            // cheeks bring the cut armour up to a circular, open service well.
            private static Vector3 Barrel(float angle,float y,float radius)
                =>V(DrumX+Mathf.Sin(angle)*radius,y,DrumZ+Mathf.Cos(angle)*radius);

            internal void Foundry()
            {
                int n=Count(32,24,16);
                Mesh.Drum(V(DrumX,.809f,DrumZ),4.17f,4.12f,.182f,DarkStone,n);
                float[] radii={4.00f,3.956f,3.849f,3.627f,3.52f};
                float[] heights={.894f,1.23f,2.164f,3.112f,3.44f};
                const float cut=Mathf.PI/8;
                int slices=Count(28,21,14);
                for(int j=0;j<slices;j++)
                {
                    float a=Mathf.Lerp(cut,2*Mathf.PI-cut,(float)j/slices);
                    float b=Mathf.Lerp(cut,2*Mathf.PI-cut,(j+1f)/slices);
                    for(int k=0;k<heights.Length-1;k++)
                    {
                        float y=heights[k],r=radii[k],h=heights[k+1],q=radii[k+1];
                        uint paint=k==0 || k==3?Coal:(j+2*k)%5==0?0x555457u:Graphite;
                        Plate(Barrel(a,y,r),Barrel(b,y,r),Barrel(b,h,q),Barrel(a,h,q),paint);
                        if(Close && (k==1 || k==2))
                        {
                            Rod(Barrel(a,y,r+.021f),Barrel(a,h,q+.021f),.023f,Coal);
                            Rod(Barrel(a,y,r+.027f),Barrel(b,y,r+.027f),.025f,Steel);
                            for(int p=1;p<=2;p++)
                            {
                                float angle=Mathf.Lerp(a,b,p==1?.14f:.86f);
                                Vector3 head=Barrel(angle,y+.123f,r+.015f);
                                Mesh.Pipe(head-(head-V(DrumX,head.y,DrumZ)).normalized*.086f,head,.043f,Brass,6);
                            }
                        }
                    }
                    if(!Far && j%2==0)
                    {
                        Mesh.Beam(Barrel(a,3.083f,3.64f),Barrel(a,3.517f,3.435f),.123f,.153f,Bronze);
                        Rod(Barrel(a,3.056f,3.723f),Barrel(a,3.431f,3.581f),.031f,Edge);
                    }
                }
                for(int s=-1;s<=1;s+=2)
                {
                    for(int k=0;k<heights.Length-1;k++)
                    {
                        Vector3 a=Barrel(s*cut,heights[k],radii[k]);
                        Vector3 b=Barrel(s*cut,heights[k+1],radii[k+1]);
                        Vector3 c=V(DrumX+s*1.40f,b.y,-.919f),d=V(c.x,a.y,c.z);
                        if(s>0)Plate(d,a,b,c,Graphite);else Plate(a,d,c,b,Graphite);
                    }
                    Mesh.Beam(V(DrumX+s*1.4f,.894f,-.919f),V(DrumX+s*1.4f,3.44f,-.919f),.129f,.139f,Coal);
                }
                Mesh.Box(DrumX,3.511f,-1.313f,2.92f,.153f,.884f,Graphite);
                // Sloped armoured shoulder, nested brass races and heat cap.
                Mesh.Drum(V(DrumX,3.641f,DrumZ),3.53f,2.744f,.426f,Graphite,n);
                Mesh.Drum(V(DrumX,3.922f,DrumZ),2.776f,2.704f,.165f,Coal,n);
                Mesh.Drum(V(DrumX,4.099f,DrumZ),2.471f,2.401f,.202f,Graphite,n);
                Mesh.Drum(V(DrumX,4.285f,DrumZ),2.036f,1.935f,.215f,Coal,n);
                Mesh.Drum(V(DrumX,4.424f,DrumZ),1.51f,1.44f,.087f,Bronze,n);
                if(!Far)
                {
                    Mesh.Drum(V(DrumX,4.49f,DrumZ),1.358f,1.322f,.077f,Graphite,n);
                    for(int i=0;i<n;i++)
                    {
                        float a=i*2*Mathf.PI/n;
                        Mesh.Beam(Barrel(a,3.461f,3.517f),Barrel(a,3.872f,2.734f),.052f,.056f,Coal);
                        if(i%2==1)continue;
                        Rod(Barrel(a,3.94f,2.738f),Barrel(a,4.116f,2.426f),.069f,Brass);
                        if(Close)
                        {
                            Mesh.Drum(Barrel(a,4.233f,2.169f),.056f,.048f,.079f,Brass,6);
                            Mesh.Beam(Barrel(a,4.526f,.411f),Barrel(a,4.526f,1.245f),.056f,.037f,Steel);
                        }
                    }
                }
                Hatch(n);
                Radiator();
            }

            private void Hatch(int n)
            {
                const float cy=2.167f;
                Vector3 Circle(float r,float a,float z)=>V(DrumX+r*Mathf.Cos(a),cy+r*Mathf.Sin(a),z);
                Vector3 Corner(float angle)
                {
                    float u=Mathf.Cos(angle),v=Mathf.Sin(angle);
                    float k=Mathf.Max(Mathf.Abs(u),Mathf.Abs(v));
                    return V(DrumX+1.4f*u/k,cy+1.273f*v/k,-.919f);
                }
                void Ring(float outer,float inner,float back,float front,uint face,uint rim)
                {
                    for(int j=0;j<n;j++)
                    {
                        float a=2*j*Mathf.PI/n,b=2*(j+1)*Mathf.PI/n;
                        Vector3 p=Circle(outer,a,front),q=Circle(outer,b,front);
                        Vector3 s=Circle(inner,a,front),r=Circle(inner,b,front);
                        Plate(s,p,q,r,face);
                        Mesh.Quad(Circle(outer,a,back),Circle(outer,b,back),q,p,rim);
                        Mesh.Quad(Circle(inner,b,back),Circle(inner,a,back),s,r,rim);
                    }
                }
                for(int i=0;i<n;i++)
                {
                    float a=i*2*Mathf.PI/n,b=(i+1)*2*Mathf.PI/n;
                    Plate(Circle(1.14f,a,-.919f),Corner(a),Corner(b),Circle(1.14f,b,-.919f),Coal);
                    if(!Far && i%2==0)
                    {
                        Mesh.Pipe(Circle(1.129f,a,-.691f),Circle(1.129f,a,-.47f),.074f,Brass,6);
                        Mesh.Beam(Circle(1.067f,a,-.46f),Circle(1.282f,a,-.601f),.087f,.106f,Dull);
                    }
                }
                // Counterbored ring with a receding warm work shelf.
                Ring(1.219f,1.016f,-.943f,-.577f,Bronze,Coal);
                Ring(1.108f,.941f,-.598f,-.422f,Brass,Dull);
                Ring(.97f,.914f,-2.118f,-.431f,RedBrass,Dull);
                if(!Far)
                {
                    Ring(.939f,.878f,-1.243f,-1.168f,Bronze,Coal);
                    Ring(.932f,.887f,-1.735f,-1.663f,Edge,Dull);
                }
                Mesh.Pipe(V(DrumX,cy,-2.286f),V(DrumX,cy,-2.097f),.939f,Coal,n);
                Vector3 light=WorkLight(true);
                Mesh.Box(light.x,light.y-.25f,-1.522f,1.516f,.164f,1.08f,Bronze);
                Mesh.Box(light.x,light.y,-2.003f,1.55f,.326f,.159f,RedBrass);
                Mesh.Box(light.x,light.y,light.z,1.542f,.151f,.049f,Ember);
                Mesh.Box(DrumX,1.236f,-.881f,1.208f,.136f,1.226f,Graphite);
                for(int i=0;i<3;i++)
                    Mesh.Box(DrumX,1.05f-i*.127f,-.33f+i*.12f,1.305f,.183f,.161f,DarkStone);
                for(int s=-1;s<=1;s+=2)
                    Rod(V(DrumX+s*.62f,1.326f,-1.387f),V(DrumX+s*.62f,1.289f,-.289f),.039f,Brass);
            }

            private void Radiator()
            {
                // The opening fan is not a painted disc. Each corrugation
                // has both slopes, a dark return, and a rolled outer edge.
                const float axle=4.185f;
                int folds=Count(16,12,8);
                Vector3 Fold(int i,float radius,float inset=0)
                {
                    float angle=Mathf.Lerp(.105f,2.937f,i/(2f*folds));
                    float tooth=i%2==0?-.128f:.128f;
                    float dx=radius*Mathf.Cos(angle),dy=radius*Mathf.Sin(angle);
                    return V(DrumX+dx,axle+dy,DrumZ-.781f-.183f*dx-.104f*dy+tooth*radius*.26f+inset);
                }
                for(int i=0;i<folds*2;i++)
                {
                    Vector3 a=Fold(i,.514f),b=Fold(i,4.066f),c=Fold(i+1,4.066f),d=Fold(i+1,.514f);
                    Vector3 offset=Out*.053f;
                    Plate(a,b,c,d,i%2==0?Edge:Bronze);
                    Plate(d-offset,c-offset,b-offset,a-offset,i%2==0?Dull:Brass);
                    Mesh.Quad(b,b-offset,c-offset,c,Brass);
                    if(i==0)Mesh.Quad(a,a-offset,b-offset,b,Bronze);
                    if(i==folds*2-1)Mesh.Quad(c,c-offset,d-offset,d,Bronze);
                    if(!Far && i%2==1)Rod(a,b,.023f,Edge);
                    if(Close)
                    {
                        Rod(b,c,.031f,Brass);
                        Mesh.Beam(Fold(i,1.38f,.016f),Fold(i,1.75f,.016f),.077f,.069f,Bronze);
                    }
                }
                Vector3 hub=V(DrumX,axle,DrumZ-.781f);
                Mesh.Pipe(hub-Out*.31f,hub+Out*.275f,.742f,Coal,Count(20,12,8));
                Mesh.Pipe(hub+Out*.275f,hub+Out*.337f,.468f,Brass,Count(20,12,8));
                for(int s=-1;s<=1;s+=2)
                {
                    Vector3 a=V(DrumX+s*3.024f,3.213f,DrumZ+1.86f);
                    Vector3 b=V(DrumX+s*2.739f,4.644f,DrumZ+.712f);
                    Vector3 c=Fold(s==1?0:folds*2,3.68f);
                    Mesh.Beam(a,b,.252f,.231f,Coal);
                    Mesh.Beam(b,c,.213f,.197f,Bronze);
                    if(!Far)
                    {
                        Rod(a+Up*.17f,b+Up*.087f,.069f,Brass);
                        Rod(b+Up*.087f,c,.064f,Brass);
                    }
                    foreach(Vector3 joint in new[]{a,b,c})
                    {
                        Mesh.Pipe(joint-Across*.19f,joint+Across*.19f,.188f,Dull,Count(12,8,6));
                        if(!Far)Mesh.Pipe(joint-Across*.24f,joint+Across*.24f,.125f,Brass,8);
                    }
                }
            }

            private void Winch(int side)
            {
                // FS-N01 review. Each winch rides on its own outside ear,
                // leaving the walk between the two longitudinal rails free.
                Vector3 axis=V(WinchX*side,1.67f,1.11f);
                Mesh.Housing(V(9.151f*side,.459f,1.229f),V(2.334f,.582f,2.45f),.175f,.056f,Graphite);
                Mesh.Drum(V(9.815f*side,-1.322f,1.938f),.257f,.282f,3.466f,DarkStone,Count(12,8,5));
                RailRun(V(10.19f*side,Deck,.143f),V(10.19f*side,Deck,2.36f),2,.86f);
                RailRun(V(10.19f*side,Deck,2.36f),V((Pier+.958f)*side,Deck,2.36f),2,.86f);
                if(!Far)
                {
                    Mesh.Drum(V(9.815f*side,-.034f,1.938f),.289f,.292f,.276f,Salt,10);
                    Mesh.Beam(V(7.59f*side,-.551f,.61f),V(9.815f*side,.251f,1.938f),.17f,.203f,DarkStone);
                }
                int n=Count(18,12,8);
                Mesh.Housing(axis-Up*.765f,V(1.813f,.331f,1.836f),.138f,.053f,Coal);
                Mesh.Pipe(axis-Across*.744f,axis+Across*.744f,.445f,Bronze,n);
                Vector3 feed=axis+Out*.764f-Up*.397f;
                Mesh.Pipe(feed-Across*.686f,feed+Across*.686f,.218f,Dull,n);
                for(int s=-1;s<=1;s+=2)
                {
                    Vector3 boss=axis+Across*(s*.66f);
                    Mesh.Pipe(boss-Across*.098f,boss+Across*.098f,.622f,Coal,n);
                    Mesh.Pipe(boss+Across*(s*.096f),boss+Across*(s*.141f),.488f,Dull,n);
                    Mesh.Pipe(boss+Across*(s*.141f),boss+Across*(s*.244f),.207f,Brass,n);
                    Mesh.Beam(boss+Across*(s*.121f),boss+Across*(s*.121f)-Up*.756f-Out*.427f,.182f,.176f,Graphite);
                    Mesh.Beam(boss+Across*(s*.121f),feed+Across*(s*.734f),.154f,.163f,Graphite);
                    if(!Far)Mesh.Pipe(feed+Across*(s*.661f),feed+Across*(s*.829f),.286f,Coal,n);
                    if(Close)
                    {
                        for(int i=0;i<n;i++)
                        {
                            float a=i*360f/n;
                            Vector3 p=boss+Quaternion.AngleAxis(a,Across)*(Up*.617f);
                            Mesh.Prism(p,V(.136f,.095f,.128f),Brass,Quaternion.AngleAxis(a,Across));
                        }
                    }
                }
                if(Far)return;
                // Parallel grooves on both the cable roll and fairlead.
                int grooves=Close?11:6;
                for(int i=0;i<grooves;i++)
                {
                    float x=Mathf.Lerp(-.497f,.497f,(float)i/(grooves-1));
                    Mesh.Pipe(axis+Across*(x-.025f),axis+Across*(x+.025f),.463f,Brass,n,1,false);
                    Mesh.Pipe(feed+Across*(x-.024f),feed+Across*(x+.024f),.235f,Bronze,n,1,false);
                }
                Rod(axis+Up*.444f-Across*.43f,feed+Out*.205f-Across*.43f,.041f,Brass);
            }
        }
    }
}
#endif
