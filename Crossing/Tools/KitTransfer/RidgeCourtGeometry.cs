#if UNITY_EDITOR
#nullable enable
using System;
using UnityEngine;
using Plan = Crossing.RidgeCourtPlan;

namespace Crossing
{
    // One-time edit-time transfer, in the same assembly as ValleyMesh. Individual
    // native meshes, their paired glazing and the inspector sockets are reusable.
    public static class RidgeCourtGeometry
    {
        public static readonly string[] Keys =
        {
            Plan.Apron, Plan.Arcade, Plan.Skylight, Plan.Loft, Plan.Windows,
            Plan.Workshop, Plan.Gantry, Plan.Nursery, Plan.GreenhouseGlass
        };

        private static readonly Vector3 WestLamp=P(-3.93f,3.16f,1.38f), EastLamp=P(3.51f,3.32f,1.83f);

        public static (string name,Vector3 point)[] Sockets(string key) => key switch
        {
            Plan.Apron => new[] { ("Road", P(0,-Plan.Paving,4.93f)) },
            Plan.Arcade => new[] { ("Counter", Vector3.zero), ("Pendant", Plan.MarketLamp),
                (RidgeMarketLighting.West, WestLamp), (RidgeMarketLighting.East, EastLamp) },
            Plan.Loft => new[] { ("Landing", P(0,Plan.Storey,1.95f)), ("Stock", Plan.LoftDesk),
                ("Clerk", Plan.Reader), ("Pendant", Plan.UpperLamp) },
            Plan.Workshop => new[] { ("Counter", Vector3.zero), ("Pendant", Plan.CounterLamp) },
            Plan.Gantry => new[] { ("Landing", P(0,Plan.Storey,1.95f)), ("Lower rack", P(0,-.015f,.31f)),
                ("Upper rack", P(0,Plan.Storey-.015f,-.66f)) },
            Plan.Nursery => new[] { ("Propagation", P(0,0,.16f)), ("Pendant", Plan.GreenhouseLamp) },
            _ => Array.Empty<(string,Vector3)>()
        };

        public static Mesh Take(string key,int lod)
        {
            if((uint)lod>2)throw new ArgumentOutOfRangeException(nameof(lod));
            var shape=new Court(lod);
            // Maximum local half-spans, including fittings. Leave space for
            // sloped shoe edges, neighbouring wings and the public lift.
            Vector3 limit;
            switch(key)
            {
                case Plan.Apron: shape.Paving(); limit=P(11.91f,.02f,4.94f); break;
                case Plan.Arcade:
                case Plan.Skylight:
                    shape.Arcade(key==Plan.Skylight); limit=P(6.65f,6.54f,3.62f); break;
                case Plan.Nursery:
                case Plan.GreenhouseGlass:
                    shape.Glasshouse(key==Plan.GreenhouseGlass); limit=P(2.35f,4.22f,2.98f); break;
                case Plan.Loft:
                case Plan.Windows:
                    shape.Office(key==Plan.Windows); limit=P(2.36f,8.36f,2.34f); break;
                case Plan.Workshop: shape.Workshop(); limit=P(2.35f,4.87f,2.89f); break;
                case Plan.Gantry: shape.Hoist(); limit=P(2.35f,6.73f,2.35f); break;
                default: throw new ArgumentException("Unknown court master "+key,nameof(key));
            }
            var mesh=shape.Data.Bake(key+"_LOD"+lod,true);
            var bounds=mesh.bounds;
            var min=bounds.min;
            var max=bounds.max;
            if(mesh.vertexCount==0 || !(min.x>=-limit.x && max.x<=limit.x &&
                min.z>=-Mathf.Min(limit.z,key==Plan.Apron?4.94f:2.40f) && max.z<=limit.z &&
                min.y>= (key==Plan.Apron?-.19f:-.01f) && max.y<=limit.y))
                throw new InvalidOperationException(mesh.name+" outside its court envelope "+min+" to "+max);
            return mesh;
        }

        private static Vector3 P(float x,float y,float z) => new(x,y,z);

        private sealed class Court
        {
            // RidgeEast's warm white cast skin, the cobalt reveal and the
            // waterfront's weathered brass. Alpha 1 is cast, 2 is wet stone.
            private const uint Ivory=0x01eee8da, Pearl=0x01d9d7cc, Shade=0x01919894,
                Blue=0x16488a, Enamel=0x152f5c, Zinc=0x869596, Brass=0xb88948,
                Dark=0x24313a, Graphite=0x38444b, Rubber=0x01252b2f,
                Iron=0x505b61, Glow=0xafffd69b, Amber=0xcfffaf5c, Clear=0x00ffffff;
            private const float Floor=Plan.Storey;
            private readonly int level;
            private readonly ValleyMesh m=new();
            internal ValleyMesh Data=>m;
            internal Court(int lod) { level=lod; }
            private bool Fine=>level==0;
            private bool Mid=>level<=1;

            internal void Paving()
            {
                // Continuous load plane. Slightly recessed joints are below
                // every foot and axle. The fall to grade ends before the road.
                const float half=11.76f, back=-4.76f, front=4.40f;
                m.Box(0,-.092f,(front+back)*.5f,2*half,.14f,front-back,0x0154514b);
                int cols=Fine?14:7,rows=Fine?6:3;
                float w=2*half/cols,d=(front-back)/rows;
                for(int j=0;j<rows;j++)
                for(int i=0;i<cols;i++)
                {
                    int k=(i*17+j*3+i*j)%11;
                    uint tile=k<3?0x02828077u:k==6?0x02919084u:0x028b8980u;
                    float x=-half+i*w,z=back+j*d;
                    const float gap=.005f;
                    m.Quad(P(x+gap,0,z+gap),P(x+gap,0,z+d-gap),
                        P(x+w-gap,0,z+d-gap),P(x+w-gap,0,z+gap),tile);
                }
                m.Quad(P(-half,0,front),P(-half,-Plan.Paving,4.93f),
                    P(half,-Plan.Paving,4.93f),P(half,0,front),0x027f807a);
                for(int s=-1;s<=1;s+=2)
                {
                    m.Box(s*(half+.033f),-.069f,-.18f,.066f,.138f,front-back,Shade);
                    m.Box(s*6.74f,.002f,4.25f,9.69f,.012f,.13f,Iron);
                    if(!Mid)continue;
                    m.Box(s*6.74f,.006f,4.25f,9.68f,.01f,.075f,Rubber);
                    m.Box(s*1.87f,.004f,3.87f,.041f,.01f,.99f,Brass);
                    if(Fine)for(int i=0;i<51;i++)
                    {
                        float x=s*(1.96f+.19f*i);
                        m.Quad(P(x-.013f,.014f,4.19f),P(x-.013f,.014f,4.31f),
                            P(x+.013f,.014f,4.31f),P(x+.013f,.014f,4.19f),Zinc);
                    }
                }
                m.Box(0,-.065f,back-.038f,2*half,.13f,.076f,Shade);
            }

            // CU-W01. Two unsupported openings in one porcelain-metal shell.
            // Each section carries the external crown and the internal reveal.
            // The long right-hand reveal projects past the skin as a glass hood.
            private const uint Porcelain=0xe4e5df, WarmWhite=0xeceae3, Chalk=0xd8dcd9,
                Steel=0xabb6bb, Seal=0x182533, PearlBlue=0x285b88, Satin=0xb99c68,
                ShelfLight=0xcfffbd78;
            private const float Spring=2.24f, FaceZ=2.12f, SpineZ=-2.12f, CabinetZ=.53f;
            private const int WestStart=3, WestEnd=11, EastStart=12, EastEnd=24;
            private readonly struct Section
            {
                internal readonly float x, head, roof, throat, lip;
                internal Section(float x,float head,float roof)
                {
                    this.x=x;
                    this.head=head;
                    this.roof=roof;
                    float rise=head-Spring;
                    throat=FaceZ+rise*(x< -1f?.49f:-.42f);
                    lip=x< -1f?throat:FaceZ+rise*.51f;
                }
                internal Vector3 Crown(float t) =>
                    P(x,roof-.23f*(1-t)*(1-t),Mathf.Lerp(SpineZ,throat-.255f,t));
                internal Vector3 Edge(float t) => P(x,head,Mathf.Lerp(throat,lip,t));
                internal Vector3 Fold(float v) =>
                    P(x,Mathf.Lerp(head+.12f,roof-.24f,v),throat+.045f*v);
            }
            private static readonly Section[] Arch =
            {
                new(-6.52f,Spring,3.67f),new(-6.43f,Spring,4.07f),new(-6.21f,Spring,4.46f),
                new(-5.84f,Spring,4.81f),new(-5.73f,2.85f,4.88f),new(-5.40f,3.31f,5.07f),
                new(-4.74f,3.64f,5.32f),new(-3.82f,3.77f,5.53f),new(-2.94f,3.70f,5.66f),
                new(-2.32f,3.47f,5.71f),new(-1.98f,3.06f,5.74f),new(-1.79f,Spring,5.75f),
                new(-.69f,Spring,5.79f),new(-.58f,3.13f,5.80f),new(-.38f,3.86f,5.81f),
                new(-.01f,4.28f,5.82f),new(.52f,4.53f,5.83f),new(1.21f,4.68f,5.84f),
                new(2.09f,4.76f,5.83f),new(3.04f,4.79f,5.77f),new(4.12f,4.75f,5.60f),
                new(4.90f,4.55f,5.39f),new(5.46f,4.16f,5.14f),new(5.73f,3.54f,4.98f),
                new(5.84f,Spring,4.90f),new(6.19f,Spring,4.53f),new(6.42f,Spring,4.10f),
                new(6.52f,Spring,3.67f)
            };

            // Distances in metres to each opposite pair, following the
            // sloping pane. Every facet resets the optical edge treatment.
            private void Sheet(Vector3 a,Vector3 b,Vector3 c,Vector3 d,Color32 color)
            {
                float width=((b-a).magnitude+(c-d).magnitude)*.5f;
                float height=((d-a).magnitude+(c-b).magnitude)*.5f;
                Vector3 n=Vector3.Cross(b-a,d-a).normalized;
                int i=m.Add(a,n,color,new Vector4(0,0,width,height));
                m.Add(b,n,color,new Vector4(width,0,0,height));
                m.Add(c,n,color,new Vector4(width,height,0,0));
                m.Add(d,n,color,new Vector4(0,height,width,0));
                m.Face(i,i+1,i+2,i+3);
            }

            private void Pane(Vector3 a,Vector3 b,Vector3 c,Vector3 d,bool cobalt=false) =>
                Sheet(a,b,c,d,cobalt?new Color32(6,32,159,255):new Color32(255,255,255,0));

            private static uint Skin(int cell) => (cell%13) switch
            {
                0 or 5 => WarmWhite, 3 or 7 or 10 => Chalk, _ => Porcelain
            };

            // A recessed bedding strip sits between pressed sheets. The tall
            // returns catch raking light, including at the edge of a shadow.
            private void Press(Vector3 a,Vector3 b,Vector3 c,Vector3 d,uint paint)
            {
                if(!Mid){m.Quad(a,b,c,d,paint);return;}
                Vector3 n=Vector3.Cross(b-a,d-a).normalized;
                Vector3 Offset(Vector3 p,Vector3 along,Vector3 up) =>
                    p+(along-p).normalized*.009f+(up-p).normalized*.009f+n*.021f;
                var p=Offset(a,b,d);
                var q=Offset(b,c,a);
                var r=Offset(c,d,b);
                var s=Offset(d,a,c);
                m.Quad(a,b,c,d,Iron);
                Color raw=new Color32((byte)(paint>>16),(byte)(paint>>8),(byte)paint,0);
                Sheet(p,q,r,s,raw.linear);
                if(!Fine)return;
                m.Quad(a,b,q,p,Steel);
                m.Quad(b,c,r,q,Steel);
                m.Quad(c,d,s,r,Steel);
                m.Quad(d,a,p,s,Steel);
            }

            internal void Arcade(bool glass)
            {
                for(int i=0;i<Arch.Length-1;i++)
                {
                    Section a=Arch[i],b=Arch[i+1];
                    RoofBay(i,a,b,glass);
                    if(i>=EastStart && i<EastEnd) BlueHood(i,a,b,glass);
                    if(glass)continue;

                    // The flange comes down the haunch without a joint at
                    // the spring. A second, inboard seal outlines the recess.
                    Vector3 l=a.Edge(0),r=b.Edge(0);
                    m.Quad(l,r,b.Fold(0),a.Fold(0),Enamel);
                    var gasket=P(0,.031f,.012f);
                    var chrome=P(0,.065f,.018f);
                    m.Quad(l+gasket,r+gasket,r+chrome,l+chrome,Satin);
                    int parts=Mid && a.roof+b.roof-a.head-b.head>3.85f?2:1;
                    for(int j=0;j<parts;j++)
                    {
                        float lo=j/(float)parts,hi=(j+1f)/parts;
                        Press(a.Fold(lo),b.Fold(lo),b.Fold(hi),a.Fold(hi),Skin(i+3*j));
                    }
                    var shoulder=P(0,.155f,-.079f);
                    Vector3 u=a.Fold(1),v=b.Fold(1);
                    m.Quad(u,v,v+shoulder,u+shoulder,Porcelain);
                    m.Quad(u+shoulder,v+shoulder,b.Crown(1),a.Crown(1),WarmWhite);

                    // Only the underside of the west vault is solid to its
                    // leading edge. The east lining ends at the glass rebate.
                    if(i>=WestStart && i<WestEnd || i>=EastStart && i<EastEnd)
                    {
                        var p=P(a.x,a.head,CabinetZ);
                        var q=P(b.x,b.head,CabinetZ);
                        m.Quad(p,q,r,l,i<EastStart?0x8c7b64u:PearlBlue);
                        if(Mid)
                        {
                            m.Beam(p,q,.086f,.078f,Graphite);
                            if(i%2==0)m.Beam(p,l,.045f,.052f,Iron);
                        }
                    }
                }
                for(int side=-1;side<=1;side+=2) Cheek(side,glass);
                Shopfront(glass);
                if(glass)return;
                Pier(-6.52f,-5.84f,false);
                Pier(-1.79f,-.69f,true);
                Pier(5.84f,6.52f,false);
                for(int i=-2;i<=2;i++)Service(i*2.50f,-1.83f,i==0 || i==-2);
                m.Box(0,3.18f,-1.94f,12.64f,.16f,.40f,Pearl);
                HangingStrip(Plan.MarketLamp,.35f,1.24f);
                HangingStrip(WestLamp,0,1.76f);
                HangingStrip(EastLamp,0,2.18f);
            }

            private void RoofBay(int i,Section a,Section b,bool glass)
            {
                // One narrow cut in the broad crown. Real inclined returns
                // separate the roof lights from the weatherproof metal.
                const int first=8, last=17;
                bool light=i>=first && i<last;
                float Cut(int j,Section s) => j switch
                {
                    0=>0, 1=>.258f+.009f*s.x, 2=>.561f+.006f*s.x, _=>1
                };
                var recess=Vector3.down*.082f;
                int rows=Mid||light?3:1;
                for(int j=0;j<rows;j++)
                {
                    Vector3 p=a.Crown(Cut(j,a)),q=b.Crown(Cut(j,b));
                    Vector3 u=a.Crown(Cut(rows==1?3:j+1,a)),v=b.Crown(Cut(rows==1?3:j+1,b));
                    if(light && j==1)
                    {
                        if(glass)Pane(p+recess,u+recess,v+recess,q+recess);
                        else
                        {
                            m.Quad(p,p+recess,q+recess,q,Enamel);
                            m.Quad(u,v,v+recess,u+recess,Enamel);
                            if(i==first)m.Quad(p,u,u+recess,p+recess,Enamel);
                            if(i==last-1)m.Quad(q,q+recess,v+recess,v,Enamel);
                            if(i==first || Mid && i%2==0)m.Beam(p+recess,u+recess,.063f,.095f,Graphite);
                            if(Mid)
                            {
                                m.Beam(p,q,.07f,.054f,Steel);
                                m.Beam(u,v,.07f,.054f,Steel);
                            }
                        }
                    }
                    else if(!glass)Press(p,u,v,q,Skin(i*5+j));
                }

                // The high, rear-facing strip is transparent above the
                // working shutters. Keep the sill independent of the glass.
                var lo=P(a.x,3.205f,SpineZ+.054f);
                var to=P(b.x,3.205f,SpineZ+.054f);
                var top=P(0,-.12f,.054f);
                var left=a.Crown(0)+top;
                var right=b.Crown(0)+top;
                if(glass){Pane(lo,left,right,to);return;}
                m.Quad(left,a.Crown(0),b.Crown(0),right,Chalk);
                if(Mid && i%2==0)m.Beam(lo,left,.056f,.11f,Iron);
                if(Fine && i%4==2)m.Beam(lo,to,.092f,.046f,Satin);
            }

            private void BlueHood(int i,Section a,Section b,bool glass)
            {
                // Under the edge cap a single outward-curved skin carries
                // the dedicated linear cobalt tint. The live glass shader
                // supplies both surfaces for this inset alone.
                var p=a.Edge(0);
                var q=b.Edge(0);
                var u=a.Edge(1);
                var v=b.Edge(1);
                if(i==EastStart || i==EastEnd-1)
                {
                    if(!glass)
                    {
                        if(i==EastStart)m.Triangle(p,v,q,PearlBlue);
                        else m.Triangle(p,u,q,PearlBlue);
                    }
                }
                else
                {
                    int courses=Fine?4:Mid?3:1;
                    for(int j=0;j<courses;j++)
                    {
                        float t=j/(float)courses,next=(j+1f)/courses;
                        if(glass)Pane(a.Edge(t),a.Edge(next),b.Edge(next),b.Edge(t),true);
                        else if(j>0)
                            m.Beam(a.Edge(t),b.Edge(t),.046f,.055f,Enamel);
                    }
                }
                if(glass)return;
                if(i>EastStart)m.Beam(p,u,Mid?.067f:.085f,.094f,Enamel);
                if(Fine && i>EastStart && (i&1)==0)
                    m.Beam(p+Vector3.up*.054f,u+Vector3.up*.054f,.03f,.022f,Steel);
                // Fold back over the lead edge, with a real dark slot under
                // the ivory lip. This is the brightest line of the silhouette.
                var foot=P(0,-.073f,.018f);
                var nose=P(0,.007f,.072f);
                var crown=P(0,.139f,.069f);
                var back=P(0,.169f,-.065f);
                m.Quad(u+foot,v+foot,v+nose,u+nose,Enamel);
                m.Quad(u+nose,v+nose,v+crown,u+crown,Porcelain);
                m.Quad(u+crown,v+crown,v+back,u+back,WarmWhite);
                m.Quad(u+back,v+back,v+foot,u+foot,Iron);
                if(Mid)m.Beam(u+foot,v+foot,.062f,.033f,PearlBlue);
            }

            private void Cheek(int side,bool glass)
            {
                // The windows return round the end cabinets, inside the
                // casing. The lift-side joint has 100 mm of spare width.
                const float x=6.52f;
                float outboard=x*side;
                Vector3 Jamb(float y,float z) => P(outboard,y,z);
                float from=side==1?-1.47f:.40f,to=side==1?.40f:-1.47f;
                if(glass)
                {
                    float l=side*6.472f;
                    Pane(P(l,.72f,from),P(l,3.09f,from),P(l,3.09f,to),P(l,.72f,to));
                    return;
                }
                m.Box(side*6.399f,.36f,-.846f,.242f,.72f,2.547f,Chalk);
                m.Box(side*6.391f,1.92f,-1.794f,.258f,2.47f,.652f,Porcelain);
                m.Box(side*6.412f,1.88f,.472f,.188f,2.42f,.148f,Steel);
                m.Box(side*6.408f,.727f,-.535f,.278f,.086f,1.881f,Satin);
                m.Box(side*6.416f,2.63f,1.32f,.208f,.79f,1.60f,Chalk);
                Section end=Arch[side<0?0:Arch.Length-1];
                void Side(Vector3 a,Vector3 b,Vector3 c,Vector3 d)
                {
                    if(side>0)Press(a,b,c,d,Chalk);
                    else Press(d,c,b,a,Chalk);
                }
                Side(Jamb(3.02f,SpineZ),end.Crown(0),end.Crown(1),Jamb(3.02f,FaceZ-.255f));
                Side(Jamb(3.02f,FaceZ-.255f),end.Crown(1),end.Fold(1),Jamb(3.02f,FaceZ));
                if(!Mid)return;
                m.Box(side*6.489f,1.87f,-.497f,.092f,2.28f,.056f,Iron);
                m.Box(side*6.513f,.215f,-.828f,.112f,.43f,2.583f,Graphite);
                m.Pipe(P(side*6.55f,.21f,-1.85f),P(side*6.55f,3.27f,-1.85f),.064f,Zinc,8);
                if(Fine)for(int j=0;j<5;j++)
                    m.Box(side*6.549f,2.033f+.128f*j,-1.642f,.069f,.044f,.254f,Steel);
            }

            private void Pier(float left,float right,bool partition)
            {
                // Each leaf carries a broad, tapered load path. The projecting
                // shoe stops short of the scale, even at its widest point.
                float centre=(left+right)*.5f;
                float width=right-left;
                const float back=.43f;
                Vector3 Corner(int k,float y)
                {
                    float tuck=.042f*Mathf.Sin((y-.24f)*Mathf.PI/(Spring-.24f));
                    float l=left+tuck,r=right-tuck;
                    float run=FaceZ-.42f*tuck;
                    const float bevel=.115f;
                    return k switch
                    {
                        0=>P(l,y,back+bevel),1=>P(l,y,run-bevel),
                        2=>P(l+bevel,y,run),3=>P(r-bevel,y,run),
                        4=>P(r,y,run-bevel),5=>P(r,y,back+bevel),
                        6=>P(r-bevel,y,back),_=>P(l+bevel,y,back)
                    };
                }
                float lower=.24f;
                int courses=Fine?3:Mid?2:1;
                for(int j=0;j<courses;j++)
                {
                    float upper=j==courses-1?Spring:j==0?(partition?.89f:1.14f):1.61f;
                    for(int k=0;k<8;k++)
                    {
                        int next=(k+1)%8;
                        Vector3 a=Corner(k,lower),b=Corner(next,lower),c=Corner(next,upper),d=Corner(k,upper);
                        if(k==0 || k==2 || k==4)Press(a,b,c,d,Skin(k+5*j));
                        else m.Quad(a,b,c,d,k==6?Iron:Chalk);
                    }
                    lower=upper;
                }
                float runIn=(back+FaceZ)*.5f;
                // The survey mesh keeps the full clipped load footprint.
                // Only the upper chamfer and steel collar drop out at distance.
                m.Housing(P(centre,.126f,runIn),P(width+.096f,.252f,FaceZ-back+.098f),
                    .152f,Mid?.035f:0,Iron);
                if(Mid)m.Housing(P(centre,.298f,runIn),P(width+.032f,.110f,FaceZ-back+.045f),
                    .119f,.021f,Steel);
                // Recessed bell and an offset brass guard. No discontinuity
                // between the clear approach and the working apron.
                if(!Mid)return;
                float push=partition?.255f:0;
                m.Box(centre+push,1.235f,FaceZ+.018f,.116f,.208f,.079f,Graphite);
                m.Box(centre+push,1.265f,FaceZ+.063f,.063f,.048f,.018f,Glow);
                if(!Fine)return;
                m.Pipe(P(centre+push,1.186f,FaceZ+.059f),P(centre+push,1.186f,FaceZ+.076f),.024f,Satin,8);
                for(int s=-1;s<=1;s+=2)
                {
                    float x=centre+s*(width*.5f-.184f);
                    m.Box(x,.446f,FaceZ+.019f,.052f,.324f,.044f,Satin);
                    m.Pipe(P(x,.57f,FaceZ+.037f),P(x,.57f,FaceZ+.048f),.011f,Iron,6);
                }
            }

            private void HangingStrip(Vector3 socket,float offset,float width)
            {
                // Aim origins are just below the diffuser. A down-facing
                // panel and an inclined front facet remain visible in orbit.
                float x=socket.x+offset,y=socket.y,z=socket.z;
                float l=x-width*.5f,r=x+width*.5f;
                const uint light=RidgeMarketLighting.Diffuser;
                m.Box(x,y+.151f,z,width+.088f,.104f,.251f,Graphite);
                m.Box(x,y+.063f,z,width,.086f,.205f,light);
                m.Quad(P(l,y+.02f,z+.103f),P(r,y+.02f,z+.103f),
                    P(r,y+.107f,z+.155f),P(l,y+.107f,z+.155f),light);
                m.Quad(P(l,y+.107f,z+.155f),P(r,y+.107f,z+.155f),
                    P(r,y+.109f,z+.107f),P(l,y+.109f,z+.107f),light);
                if(Mid)m.Box(x,y+.172f,z+.12f,width+.047f,.043f,.043f,Satin);
                for(int s=-1;s<=1;s+=2)
                {
                    float pin=x+s*width*.365f;
                    int i=0;
                    while(Arch[i+1].x<pin)i++;
                    Section a=Arch[i],b=Arch[i+1];
                    float t=(pin-a.x)/(b.x-a.x);
                    // Attach to the vault, or to a travelling rail immediately
                    // under the glazed tiles, at the corresponding station.
                    float head=Mathf.Lerp(a.head,b.head,t);
                    if(Mid)
                    {
                        m.Pipe(P(pin,y+.20f,z),P(pin,head-.035f,z),.021f,Steel,Fine?7:4,1,false);
                        m.Box(pin,head-.038f,z,.162f,.083f,.098f,Enamel);
                        m.Box(x+s*(width*.5f+.018f),y+.102f,z,.056f,.165f,.285f,Satin);
                    }
                    else m.Beam(P(pin,y+.20f,z),P(pin,head,z),.031f,.031f,Iron);
                    if(!Fine)continue;
                    m.Pipe(P(pin,y+.198f,z),P(pin,y+.28f,z),.046f,Satin,8);
                    m.Box(x+s*(width*.5f-.136f),y+.066f,z+.131f,.018f,.091f,.043f,Graphite);
                }
            }

            private void Shopfront(bool glass)
            {
                // EastShopGlass closes the five original displays at z=0.
                // The fore-screen has two folded leaves and a clear centre.
                // The transoms follow each vault, including the lower west end.
                const float rail=2.41f;
                for(int i=0;i<Arch.Length-1;i++)
                {
                    if(!(i>WestStart && i<WestEnd-1 || i>EastStart && i<EastEnd-1))continue;
                    Section a=Arch[i],b=Arch[i+1];
                    var p=P(a.x,rail,CabinetZ);
                    var q=P(b.x,rail,CabinetZ);
                    var u=P(a.x,a.head,CabinetZ);
                    var v=P(b.x,b.head,CabinetZ);
                    if(glass)Pane(p,q,v,u);
                    else
                    {
                        if(i==WestStart+1 || i==EastStart+1 || Mid && i%3==0)
                            m.Beam(p,u,.063f,.081f,Steel);
                        if(i==WestEnd-2 || i==EastEnd-2)m.Beam(q,v,.063f,.081f,Steel);
                    }
                }
                void Leaf(float x,float z,float to,float end)
                {
                    Vector3 p=P(x,.103f,z),q=P(to,.103f,end);
                    var rise=Vector3.up*(rail-.103f);
                    if(glass)Pane(p,q,q+rise,p+rise);
                    else
                    {
                        m.Beam(p-Vector3.up*.05f,q-Vector3.up*.05f,.079f,.106f,Iron);
                        m.Beam(p+rise,q+rise,.087f,.080f,Steel);
                        m.Beam(P(x,0,z),p+rise,.067f,.061f,Steel);
                        m.Beam(P(to,0,end),q+rise,.067f,.061f,Steel);
                        if(!Mid)return;
                        var strike=Vector3.up*.937f;
                        m.Beam(p+strike,q+strike,.047f,.031f,Satin);
                        if(!Fine)return;
                        m.Beam(p+rise*.88f,q+rise*.88f,.027f,.019f,Steel);
                    }
                }
                Leaf(-.61f,.596f,.68f,.596f);
                Leaf(.68f,.596f,1.202f,1.18f);
                Leaf(2.894f,1.18f,3.74f,.596f);
                if(glass)return;
                m.Box(-3.812f,rail,CabinetZ,3.902f,.105f,.105f,Iron);
                m.Box(2.572f,rail,CabinetZ,6.401f,.105f,.105f,Iron);
                m.Box(2.044f,rail,1.18f,1.762f,.117f,.161f,Graphite);
                m.Box(2.044f,rail-.024f,1.26f,1.598f,.047f,.038f,ShelfLight);
                // Upper transom over the opening, with an open path beneath.
                for(int s=-1;s<=1;s+=2)
                {
                    float x=2.048f+s*.846f;
                    m.Beam(P(x,rail,CabinetZ),P(x,rail,1.18f),.056f,.091f,Graphite);
                    m.Box(x,.003f,1.992f,.042f,.006f,1.592f,Satin);
                    if(!Mid)continue;
                    m.Pipe(P(x,1.08f,1.224f),P(x,1.47f,1.224f),.021f,Brass,6);
                    m.Box(x,.216f,1.176f,.092f,.432f,.104f,Steel);
                }
                for(int i=-2;i<=2;i++)
                {
                    float mid=i*2.50f;
                    // The inboard light is backed and recessed above the stock.
                    m.Box(mid,2.658f,.268f,2.16f,.135f,.292f,Graphite);
                    m.Box(mid,2.602f,.377f,1.974f,.063f,.138f,ShelfLight);
                    if(!Mid)continue;
                    for(int s=-1;s<=1;s+=2)
                        m.Box(mid+s*1.13f,1.484f,.088f,.066f,2.953f,.048f,i==0?Brass:Iron);
                    m.Box(mid,.316f,.08f,2.117f,.57f,.124f,i==0?PearlBlue:Graphite);
                    m.Box(mid,.589f,.149f,2.113f,.034f,.079f,Satin);
                    if(!Fine)continue;
                    for(int row=0;row<3;row++)
                    {
                        float height=i==0?.667f+row*.623f:.552f+row*.705f;
                        float shelf=i==0?-.382f:-.088f;
                        m.Box(mid,height,shelf,1.99f,.046f,.033f,Brass);
                        for(int label=0;label<3;label++)
                            m.Box(mid-.74f+.72f*label,height,shelf+.018f,.138f,.037f,.009f,WarmWhite);
                    }
                }
                if(!Mid)return;
                Stock(-4.755f,true);
                Stock(-2.579f,false);
                Stock(4.714f,true);
            }

            private void Stock(float x,bool flasks)
            {
                // The apothecary and dry goods use the stock-room wall for
                // support. Items sit on the shelf surface, in front of the
                // recessed displays, with varying headroom for the taller jars.
                const float z=.603f;
                m.Box(x,.266f,z,1.245f,.532f,.449f,Iron);
                for(int s=-1;s<=1;s+=2)
                    m.Box(x+s*.59f,1.315f,z,.041f,1.66f,.332f,Steel);
                for(int shelf=0;shelf<3;shelf++)
                {
                    float top=.591f+.533f*shelf;
                    m.Box(x,top-.031f,z,1.27f,.062f,.474f,0x755137);
                    m.Box(x,top-.024f,z+.228f,1.244f,.039f,.062f,Satin);
                    int count=flasks?4:3;
                    for(int j=0;j<count;j++)
                    {
                        float u=x+(j-(count-1)*.5f)*1.04f/count;
                        int type=(j+2*shelf+(x>0?1:0))%5;
                        float h=.19f+.035f*type;
                        uint paint=type switch { 0=>Satin, 1=>PearlBlue, 2=>Chalk, 3=>0x537259u, _=>0x995236u };
                        if(flasks && Fine)
                        {
                            m.Drum(P(u,top+h*.5f,z),.097f,.092f,h,paint,7);
                            m.Drum(P(u,top+h+.034f,z),.092f,.046f,.068f,paint,7);
                            m.Drum(P(u,top+h+.087f,z),.048f,.048f,.038f,Satin,7);
                            m.Box(u,top+h*.55f,z+.092f,.092f,.064f,.013f,WarmWhite);
                        }
                        else
                        {
                            float w=flasks?.167f:.264f;
                            m.Box(u,top+h*.5f,z,w,h,.219f,paint);
                            if(Fine)m.Box(u,top+h*.5f,z,.026f,h+.002f,.23f,Steel);
                        }
                    }
                }
            }

            // Only the propagation house uses the thin greenhouse frame.
            internal void Glasshouse(bool glass)
            {
                int divisions=Fine?24:Mid?16:8;
                const float half=2.24f,spring=2.59f,rise=1.39f,thick=.14f,rear=-2.04f,front=2.50f;
                int opening=divisions/8;
                Vector3 Arch(int i,float t)
                {
                    float angle=(i/(float)divisions-.5f)*Mathf.PI;
                    float crest=Mathf.Cos(angle);
                    return P(half*Mathf.Sin(angle),spring+(rise+.05f*t)*crest,
                        Mathf.Lerp(rear,front,t)+.25f*t*crest);
                }
                var drop=Vector3.down*thick;
                for(int i=0;i<divisions;i++)
                {
                    var a=Arch(i,0);
                    var b=Arch(i+1,0);
                    var c=Arch(i+1,1);
                    var d=Arch(i,1);
                    bool skylight=i>=opening && i<divisions-opening;
                    if(glass)
                    {
                        if(skylight)m.Quad(a,d,c,b,Clear);
                        // Rear clerestory with the outside normal at -Z.
                        var inset=Vector3.forward*.035f;
                        m.Quad(P(a.x,spring-.07f,rear)+inset,a+inset,b+inset,
                            P(b.x,spring-.07f,rear)+inset,Clear);
                        continue;
                    }
                    if(!skylight)
                    {
                        m.Quad(a,d,c,b,(i%5==1)?Pearl:Ivory);
                        m.Quad(a+drop,b+drop,c+drop,d+drop,Enamel);
                    }
                    // Deep white edge over the working threshold. The dark
                    // reveal and the rails survive to the survey LOD.
                    m.Quad(d,d+drop,c+drop,c,Ivory);
                    m.Quad(a,b,b+drop,a+drop,Pearl);
                    if(i==opening || i==divisions-opening)
                    {
                        m.Quad(a,a+drop,d+drop,d,Blue);
                        m.Quad(d,d+drop,a+drop,a,Blue);
                        m.Beam(a,d,.105f,.11f,Blue);
                    }
                    else if(Mid && i>0 && (Fine || i%2==0))
                        m.Beam(a,d,skylight?.058f:.024f,.052f,skylight?Enamel:Shade);
                    if(i>0 && i%(divisions/8)==0)
                        m.Box(a.x,(spring+a.y)*.5f-.04f,rear,.071f,a.y-spring+.16f,.11f,Iron);
                    if(!Mid)continue;
                    m.Beam(d+drop,c+drop,.16f,.075f,Blue);
                    int spans=Fine?4:2;
                    for(int j=1;j<spans;j++)
                    {
                        float t=j/(float)spans;
                        m.Beam(Arch(i,t),Arch(i+1,t),.063f,.074f,skylight?Enamel:Zinc);
                    }
                }
                const float sill=.69f;
                if(glass)
                {
                    m.Quad(P(-half,sill,rear),P(-half,spring,rear),
                        P(half,spring,rear),P(half,sill,rear),Clear);
                    for(int s=-1;s<=1;s+=2)
                    {
                        float x=s*(half-.09f);
                        float z0=rear+.06f,z1=front-.14f;
                        float z=s>0?z0:z1,to=s>0?z1:z0;
                        m.Quad(P(x,.68f,z),P(x,spring,z),P(x,spring,to),P(x,.68f,to),Clear);
                    }
                    return;
                }
                m.Box(0,spring-.037f,rear,half*2,.19f,.14f,Enamel);
                for(int s=-1;s<=1;s+=2)
                {
                    float x=s*(half-.12f);
                    m.Box(x,spring-.11f,(front+rear)*.5f,.236f,.26f,front-rear+.10f,Pearl);
                    m.Box(x,.328f,(front+rear)*.5f,.235f,.656f,front-rear,Pearl);
                    m.Box(x,.665f,(front+rear)*.5f,.261f,.074f,front-rear,Brass);
                    for(int j=0;j<3;j++)
                    {
                        float z=Mathf.Lerp(rear+.09f,front-.10f,j*.5f);
                        float w=j==1?.093f:.225f;
                        m.Box(x,spring*.5f,z,w,spring,.241f,j==1?Zinc:Ivory);
                        if(!Mid || j==1)continue;
                        m.Box(x,.174f,z,.295f,.348f,.317f,Graphite);
                        m.Box(x,.374f,z,.257f,.05f,.292f,Brass);
                    }
                    if(Mid)m.Pipe(P(x,.32f,rear-.12f),P(x,spring,rear-.12f),.055f,Zinc,7);
                }
                m.Box(0,.33f,rear,half*2,.66f,.19f,Pearl);
                m.Box(0,sill,rear,half*2,.095f,.21f,Enamel);
                for(int s=-1;s<=1;s+=2)m.Box(s*.78f,1.61f,rear,.08f,1.96f,.085f,Zinc);
                m.Box(0,3.06f,Plan.GreenhouseLamp.z,4.17f,.086f,.114f,Enamel);
                Pendant(Plan.GreenhouseLamp,3.06f,1.32f);
            }

            private void Service(float x,float z,bool loading)
            {
                m.Box(x,1.57f,z,2.495f,3.14f,.19f,Pearl);
                m.Box(x,1.33f,z-.112f,2.09f,2.66f,.063f,loading?Graphite:Shade);
                m.Box(x,2.88f,z-.21f,2.34f,.24f,.42f,Enamel);
                m.Box(x,2.83f,z-.425f,1.53f,.055f,.032f,Glow);
                if(!Mid)return;
                for(int s=-1;s<=1;s+=2)
                {
                    m.Box(x+s*1.027f,1.35f,z-.158f,.059f,2.7f,.072f,Iron);
                    m.Box(x+s*.91f,.27f,z-.176f,.13f,.54f,.115f,Brass);
                }
                if(loading)
                {
                    for(int i=1;i<(Fine?14:5);i++)
                        m.Box(x,i*(Fine?.188f:.52f),z-.144f,2,.019f,.022f,Zinc);
                }
                else
                {
                    m.Box(x,1.36f,z-.154f,.062f,2.66f,.049f,Graphite);
                    for(int s=-1;s<=1;s+=2)
                        m.Box(x+s*.14f,1.11f,z-.181f,.074f,.44f,.072f,Brass);
                }
            }

            private void Pendant(Vector3 origin,float ceiling,float width,float fall=0)
            {
                var centre=origin+Vector3.up*.136f;
                m.Box(centre.x,centre.y,centre.z,width,.136f,.262f,Enamel);
                m.Box(centre.x,centre.y-.077f,centre.z,width-.14f,.047f,.214f,Glow);
                for(int s=-1;s<=1;s+=2)
                {
                    Vector3 hook=centre+Vector3.right*(s*width*.38f);
                    float stop=ceiling+fall*(hook.x-centre.x);
                    m.Pipe(hook,P(hook.x,stop,hook.z),.023f,Zinc,Mid?5:3,1,false);
                }
            }

            // These prefabricated service bays follow FS-B01's clipped ribs
            // and paired latch plates. Keep the load plane and access open.
            private void Bearing(float x,float z,float height,bool pale)
            {
                m.Box(x,height*.5f,z,.224f,height,.27f,pale?Ivory:Zinc);
                m.Box(x,.20f,z,.34f,.40f,.40f,Iron);
                m.Box(x,height-.23f,z,.323f,.44f,.37f,Graphite);
                if(!Mid)return;
                m.Box(x,.45f,z,.274f,.105f,.354f,Brass);
                m.Box(x,height-.47f,z,.29f,.07f,.33f,Brass);
                if(!Fine)return;
                float face=Mathf.Sign(z);
                for(int i=0;i<2;i++)
                {
                    float y=.97f+1.56f*i;
                    m.Box(x,y,z+face*.14f,.17f,.36f,.054f,Iron);
                    m.Box(x,y,z+face*.17f,.082f,.27f,.054f,Brass);
                    m.Box(x,y,z+face*.20f,.185f,.068f,.042f,Brass);
                }
            }

            private void Landing()
            {
                m.Housing(P(0,Floor-.18f,-.145f),P(4.67f,.36f,4.19f),.24f,.043f,Pearl);
                m.Box(0,Floor-.428f,-.15f,4.31f,.136f,3.89f,Graphite);
                for(int s=-1;s<=1;s+=2)
                {
                    float x=2.14f*s;
                    Bearing(x,-1.90f,Floor-.27f,true);
                    Bearing(x,1.67f,Floor-.27f,true);
                    m.Box(x,.45f,-.12f,.21f,.90f,3.53f,Iron);
                    m.Box(x,.90f,-.12f,.23f,.075f,3.53f,Brass);
                    m.Box(x,3.18f,-.12f,.175f,.19f,3.53f,Graphite);
                    m.Box(x,Floor-.27f,-.12f,.28f,.04f,3.53f,Blue);
                    if(!Mid)continue;
                    for(int j=-1;j<=1;j+=2)
                    {
                        m.Beam(P(x,j<0?.91f:3.17f,-1.79f),P(x,j<0?3.17f:.91f,1.57f),
                            .094f,.10f,Ivory);
                        float z=j<0?-1.90f:1.67f;
                        m.Beam(P(x,2.68f,z),P(1.41f*s,3.47f,z),.13f,.13f,Zinc);
                    }
                    m.Box(x,2.05f,-.11f,.188f,.26f,.23f,Brass);
                }
                m.Box(0,3.344f,-1.79f,2.64f,.057f,.15f,Glow);
            }

            // Folded end cap, crown panels, recessed liner and separate
            // outside trusses. Retain the silhouette in all three meshes.
            private void Fold(float spring,float crown,float rear,float nose,bool office)
            {
                float knee=office?1.35f:1.58f;
                Vector3 Ridge(int i,float z) => i switch
                {
                    0=>P(-2.27f,spring,z), 1=>P(-knee,crown,z),
                    2=>P(knee,crown,z), _=>P(2.27f,spring,z)
                };
                var drop=Vector3.down*.185f;
                for(int i=0;i<3;i++)
                {
                    var a=Ridge(i,rear);
                    var b=Ridge(i+1,rear);
                    var c=Ridge(i+1,nose);
                    var d=Ridge(i,nose);
                    m.Quad(a,d,c,b,i==1?(office?Pearl:Graphite):Ivory);
                    m.Quad(a+drop,b+drop,c+drop,d+drop,Dark);
                    m.Quad(d,d+drop,c+drop,c,Pearl);
                    m.Quad(a,b,b+drop,a+drop,Zinc);
                    if(!Mid)continue;
                    int n=Fine?5:3;
                    for(int j=0;j<=n;j++)
                    {
                        float z=Mathf.Lerp(rear,nose,j/(float)n);
                        m.Beam(Ridge(i,z),Ridge(i+1,z),.088f,.086f,j==0 || j==n?Brass:Shade);
                    }
                    if(Fine && i>0)m.Beam(a,d,.063f,.081f,Iron);
                }
                for(int s=-1;s<=1;s+=2)
                {
                    // Close the gables above the headlights, facing outward.
                    float z=s<0?rear+.089f:nose-.089f;
                    m.Quad(P(-2.27f*s,spring-.083f,z),P(2.27f*s,spring-.083f,z),
                        Ridge(s<0?1:2,z),Ridge(s<0?2:1,z),office?Blue:Iron);
                    m.Box(0,spring-.086f,z,4.53f,.205f,.14f,Ivory);
                    m.Box(0,spring+.245f,z+.03f*s,2.72f,.42f,.082f,Dark);
                    if(!Mid)continue;
                    for(int i=0;i<5;i++)
                    {
                        float x=(i-2)*.506f;
                        m.Beam(P(x-.24f,spring+.053f,z+s*.099f),
                            P(x,spring+.43f,z+s*.099f),.085f,.066f,Pearl);
                        m.Beam(P(x+.24f,spring+.053f,z+s*.099f),
                            P(x,spring+.43f,z+s*.099f),.085f,.066f,Pearl);
                    }
                    m.Box(0,spring-.073f,z+.077f*s,1.75f,.055f,.06f,Amber);
                }
                // Continuous side reveals and the ventilation cowl. The
                // hatches sit above the crown, clear of adjacent load rails.
                float centre=(rear+nose)*.5f;
                for(int s=-1;s<=1;s+=2)
                    m.Box(s*2.20f,spring-.15f,centre,.19f,.29f,nose-rear,office?Enamel:Iron);
                float px=office?.46f:-.61f;
                m.Housing(P(px,crown+.108f,centre-.39f),P(1.27f,.214f,1.66f),.13f,.055f,Iron);
                m.Box(px,crown+.218f,centre-.39f,1.04f,.035f,1.39f,Dark);
                if(Mid)
                {
                    int slats=Fine?10:5;
                    for(int i=0;i<slats;i++)
                        m.Box(px,crown+.248f,centre-.39f+(i-(slats-1)*.5f)*1.34f/slats,
                            1.02f,.036f,.47f/slats,Zinc);
                }
            }

            internal void Office(bool glass)
            {
                const float rear=-2.02f,front=1.76f,side=2.164f,sill=Floor+.62f,head=7.015f;
                if(glass)
                {
                    // Clear, outward-facing panes. The shaft entry stays open
                    // to full standing height. No sheet over a second sheet.
                    m.Quad(P(-side,sill,rear),P(-side,head,rear),
                        P(side,head,rear),P(side,sill,rear),Clear);
                    for(int s=-1;s<=1;s+=2)
                    {
                        float x=s*side,a=s>0?rear:front,b=s>0?front:rear;
                        m.Quad(P(x,sill,a),P(x,head,a),P(x,head,b),P(x,sill,b),Clear);
                        float left=s>0?.90f:-side,right=s>0?side:-.90f;
                        m.Quad(P(left,sill,front),P(right,sill,front),
                            P(right,head,front),P(left,head,front),Clear);
                    }
                    return;
                }
                Landing();
                Fold(7.165f,8.02f,-2.21f,1.91f,true);
                m.Box(0,Floor+.315f,rear,4.36f,.63f,.188f,Pearl);
                m.Box(0,sill,rear,4.4f,.09f,.195f,Brass);
                for(int s=-1;s<=1;s+=2)
                {
                    float x=s*side;
                    m.Box(x,Floor+.315f,-.13f,.17f,.63f,front-rear,Pearl);
                    m.Box(x,sill,-.13f,.182f,.082f,front-rear,Brass);
                    m.Box(s*1.536f,Floor+.315f,front,1.28f,.63f,.166f,Ivory);
                    m.Box(x,5.46f,rear,.18f,3.10f,.22f,Ivory);
                    m.Box(x,5.46f,front,.18f,3.10f,.22f,Ivory);
                    m.Box(s*.90f,5.46f,front,.11f,3.10f,.19f,Enamel);
                    if(!Mid)continue;
                    m.Box(x,5.77f,-.11f,.097f,2.53f,.057f,Zinc);
                    m.Box(s*1.32f,5.77f,rear,.064f,2.53f,.14f,Zinc);
                    m.Box(s*1.53f,sill,front,1.23f,.074f,.20f,Brass);
                    m.Box(x,6.59f,-.13f,.132f,.06f,front-rear,Zinc);
                }
                m.Box(.145f,5.77f,rear,.073f,2.53f,.102f,Zinc);
                m.Box(0,6.59f,rear,4.33f,.062f,.091f,Zinc);
                Pendant(Plan.UpperLamp,7.89f,1.27f);
            }

            internal void Workshop()
            {
                Fold(3.36f,4.37f,-2.01f,2.51f,false);
                Service(0,-1.83f,true);
                for(int s=-1;s<=1;s+=2)
                {
                    float x=s*2.14f;
                    Bearing(x,-1.83f,3.21f,false);
                    Bearing(x,2.23f,3.21f,false);
                    m.Box(s*1.71f,1.59f,-1.86f,.92f,3.18f,.147f,Pearl);
                    m.Box(x,.55f,.20f,.18f,1.1f,3.98f,Zinc);
                    m.Box(x,1.12f,.20f,.23f,.12f,3.98f,Iron);
                    m.Box(x,2.94f,.20f,.18f,.29f,3.98f,Dark);
                    m.Box(x,2.87f,.20f,.21f,.095f,3.98f,Brass);
                    if(!Mid)continue;
                    for(int j=-1;j<=1;j+=2)
                    {
                        float z=.20f+j*1.98f;
                        m.Beam(P(x,1.15f,z),P(x,2.838f,.20f),.106f,.15f,Pearl);
                        m.Beam(P(x,2.838f,z),P(x,1.15f,.20f),.106f,.14f,Pearl);
                    }
                    m.Box(x,1.995f,.20f,.19f,1.82f,.132f,Zinc);
                    m.Box(s*1.67f,1.235f,-1.97f,.536f,1.92f,.112f,Graphite);
                    for(int i=0;i<(Fine?12:4);i++)
                        m.Box(s*1.67f,.46f+i*(Fine?.145f:.44f),-2.047f,.50f,.052f,.068f,Zinc);
                }
                Pendant(Plan.CounterLamp,4.25f,1.49f);
            }

            internal void Hoist()
            {
                Landing();
                for(int s=-1;s<=1;s+=2)
                {
                    float x=s*2.12f;
                    m.Box(x,5.16f,-.54f,.20f,2.50f,.25f,Iron);
                    m.Box(x,5.94f,-.54f,.244f,.146f,.292f,Brass);
                    m.Box(x,4.00f,-.15f,.14f,.18f,3.99f,Iron);
                    m.Box(x,4.97f,-.15f,.094f,.081f,3.99f,Brass);
                    float z=s>0?1.81f:-2.11f;
                    m.Box(0,4.97f,z,4.25f,.081f,.091f,Brass);
                    for(int j=0;j<=2;j++)
                    {
                        if(j!=1 || Mid)
                            m.Box(x,4.46f,Mathf.Lerp(-2.11f,1.81f,j*.5f),.064f,1.10f,.07f,Zinc);
                        if(j<2 && Mid)m.Box(s*1.06f*j,4.46f,z,.072f,1.10f,.065f,Zinc);
                    }
                    if(!Mid)continue;
                    m.Beam(P(x,5.445f,-.54f),P(1.37f*s,6.20f,-.54f),.124f,.094f,Zinc);
                    m.Box(x,4.45f,-.15f,.045f,.052f,3.99f,Zinc);
                    m.Box(0,4.45f,z,4.25f,.046f,.048f,Zinc);
                }
                m.Box(0,6.29f,-.54f,4.58f,.21f,.24f,Graphite);
                m.Box(0,6.415f,-.54f,4.63f,.067f,.30f,Brass);
                m.Box(0,6.152f,-.54f,4.63f,.068f,.30f,Brass);
                m.Box(-.33f,6.17f,-.54f,.69f,.445f,.466f,Iron);
                m.Box(-.33f,6.10f,-.54f,.55f,.131f,.486f,Amber);
                if(!Mid)return;
                for(int s=-1;s<=1;s+=2)
                    m.Pipe(P(-.33f+s*.186f,6,-.54f),P(-.33f+s*.186f,5.64f,-.54f),.027f,Graphite,6);
                m.Box(-.33f,5.62f,-.54f,.52f,.09f,.13f,Brass);
            }
        }
    }
}
#endif
