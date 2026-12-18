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

            // CU-W01, lower market. Each station follows a rolled plate from
            // the sheltered stock room out to the return enclosing the lens.
            // The subdivided curved skin, the frame, and the inset all meet on
            // the same station lines, including the end cheeks over the piers.
            private const uint Porcelain=0xe4e5df, WarmWhite=0xeceae3, Chalk=0xd8dcd9,
                Steel=0xabb6bb, Seal=0x182533, PearlBlue=0x285b88, Satin=0xb99c68,
                ShelfLight=RidgeMarketLighting.Trim;
            private const float Spring=2.24f, FaceZ=2.12f, SpineZ=-2.12f, CabinetZ=.53f;
            private const int WestStart=3, WestEnd=11, EastStart=12, EastEnd=24, End=27;
            private const int LightBack=4,LightFront=8,Toe=15;
            private const int CutStart=EastStart+2,CutEnd=EastEnd-2;

            private readonly struct Section
            {
                internal readonly float x,head,roof,lip,rise;
                internal Section(float station)
                {
                    float arch=0;
                    bool east=station>=EastStart && station<=EastEnd;
                    if(east || station>=WestStart && station<=WestEnd)
                    {
                        float t=east?(station-EastStart)/(EastEnd-EastStart):
                            (station-WestStart)/(WestEnd-WestStart);
                        float c=Mathf.Cos(t*Mathf.PI);
                        float s=t<=0 || t>=1?0:Mathf.Sin(t*Mathf.PI);
                        arch=s*Mathf.Sqrt(1+.75f*c*c);
                        x=east?Mathf.Lerp(-.69f,5.84f,(1-c)*.5f):
                            Mathf.Lerp(-5.84f,-1.79f,(1-c)*.5f);
                    }
                    else if(station<WestStart)x=Mathf.Lerp(-6.52f,-5.84f,station/WestStart);
                    else if(station>EastEnd)x=Mathf.Lerp(5.84f,6.52f,(station-EastEnd)/(End-EastEnd));
                    else x=Mathf.Lerp(-1.79f,-.69f,station-WestEnd);
                    float e=x/6.565f;
                    roof=3.28f+2.765f*Mathf.Sqrt(1-e*e*e*e)+.045f*e;
                    head=Spring+arch*(east?1.745f:1.58f);
                    lip=FaceZ+arch*(east?1.38f:.75f);
                    rise=east?1.32f*arch:0;
                }

                // The low end of each glass course sits over the inner
                // transom. The projecting end turns upwards to catch light.
                internal Vector3 Edge(float t) =>
                    P(x,head+rise*t*(.83f+.17f*t),Mathf.Lerp(.98f,lip,t));

                // The shoulder forms one curved piece with the fascia.
                // Leave the front light well open over the cobalt roof.
                internal Vector3 SkinPoint(int k)
                {
                    float rim=head+rise;
                    switch(k)
                    {
                        case 0: return P(x,roof-.354f,SpineZ);
                        case 1: return P(x,roof-.132f,-1.34f+.021f*x);
                        case 2: return P(x,roof-.025f,-.28f+.016f*x);
                        case 3: return P(x,roof,.56f);
                        case 4: return P(x,roof-.034f,1.19f);
                        case 8: return P(x,rim+.43f,lip-.335f);
                        case 9: return P(x,rim+.33f,lip-.163f);
                        case 10:return P(x,rim+.214f,lip-.044f);
                        case 11:return P(x,rim+.117f,lip+.038f);
                        case 12:return P(x,rim+.018f,lip+.061f);
                        case 13:return P(x,rim-.047f,lip+.042f);
                        case 14:return P(x,rim-.056f,lip-.024f);
                        case 15:return Edge(1);
                    }
                    // A tangent-preserving cubic on the turn into the pier.
                    float f=(k-LightBack)/(float)(LightFront-LightBack);
                    float g=1-f;
                    Vector3 a=SkinPoint(LightBack),d=SkinPoint(LightFront);
                    float dz=d.z-a.z, dy=d.y-a.y;
                    Vector3 b=a+P(0,-.042f,dz*.56f);
                    Vector3 c=d-P(0,dy*.29f,dz*.077f);
                    return a*(g*g*g)+b*(3*g*g*f)+c*(3*g*f*f)+d*(f*f*f);
                }
            }

            private int Steps=>Fine?4:Mid?2:1;
            private const int Courses=4;
            private static Color32 Tint(uint paint)
            {
                Color color=new Color32((byte)(paint>>16),(byte)(paint>>8),(byte)paint,(byte)(paint>>24));
                return color.linear;
            }
            private static uint Skin(int cell) => (cell%13) switch
            {
                0 or 5 => 0xe0dfd8, 3 or 7 or 10 => 0xd2d7d6, _ => 0xdadcda
            };

            // Distances to the four true tile edges, in metres. Adjacent
            // subdivisions of one curved pane share its edge coordinates.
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

            private void Pane(Vector3 a,Vector3 b,Vector3 c,Vector3 d) =>
                Sheet(a,b,c,d,new Color32(255,255,255,0));

            // Pressed access panels at the foot of the structural skin.
            private void Press(Vector3 a,Vector3 b,Vector3 c,Vector3 d,uint paint)
            {
                if(!Mid){m.Quad(a,b,c,d,paint);return;}
                Vector3 n=Vector3.Cross(b-a,d-a).normalized;
                Vector3 Offset(Vector3 p,Vector3 along,Vector3 up) =>
                    p+(along-p).normalized*.006f+(up-p).normalized*.006f+n*.009f;
                var p=Offset(a,b,d);
                var q=Offset(b,c,a);
                var r=Offset(c,d,b);
                var s=Offset(d,a,c);
                m.Quad(a,b,c,d,Iron);
                Sheet(p,q,r,s,Tint(paint));
                if(!Fine)return;
                m.Quad(a,b,q,p,Steel);
                m.Quad(b,c,r,q,Steel);
                m.Quad(c,d,s,r,Steel);
                m.Quad(d,a,p,s,Steel);
            }

            internal void Arcade(bool glass)
            {
                int steps=Steps;
                var profile=new Section[End*steps+1];
                for(int k=0;k<profile.Length;k++)profile[k]=new Section(k/(float)steps);
                for(int k=0;k<profile.Length-1;k++)
                {
                    int i=k/steps;
                    Section a=profile[k],b=profile[k+1];
                    Shell(profile,k,glass);
                    if(i>=EastStart && i<EastEnd)BlueHood(profile,k,glass);
                    if(glass)continue;
                    if(i>=WestStart && i<WestEnd || i>=EastStart && i<EastEnd)
                    {
                        var p=P(a.x,a.head,CabinetZ);
                        var q=P(b.x,b.head,CabinetZ);
                        Vector3 left=a.Edge(0),right=b.Edge(0);
                        m.Quad(p,q,right,left,Graphite);
                        if(i<WestEnd)
                        {
                            m.Quad(left,right,b.Edge(1),a.Edge(1),0x1f957960);
                            if(Mid && k%steps==0 && (i&1)==0)
                                m.Beam(left,a.Edge(1),.031f,.045f,Steel);
                        }
                        if(Mid)m.Beam(p,q,.045f,.061f,Iron);
                    }
                    else
                    {
                        // Continuous cap over the whole pier including the
                        // cut corners. No daylight slot behind the front lip.
                        m.Quad(P(a.x,Spring,.425f),P(b.x,Spring,.425f),b.Edge(1),a.Edge(1),Iron);
                    }
                }
                for(int side=-1;side<=1;side+=2)Cheek(side,glass);
                Shopfront(profile,glass);
                if(glass)return;
                UpperRoom(profile);
                Threshold();
                Pier(-6.52f,-5.84f,false);
                Pier(-1.79f,-.69f,true);
                Pier(5.84f,6.52f,false);
                for(int i=-2;i<=2;i++)Service(i*2.50f,-1.83f,i==0 || i==-2);
                m.Box(0,3.18f,-1.94f,12.64f,.16f,.40f,Pearl);
                HangingStrip(profile,Plan.MarketLamp,.35f,1.24f);
                HangingStrip(profile,WestLamp,0,1.76f);
                HangingStrip(profile,EastLamp,0,2.18f);
            }

            // One unbroken normal field across the formed outer sheets.
            // A seam is added only at an actual joint, never per facet.
            private static Vector3 CrownNormal(Section[] profile,int k,int row)
            {
                int l=Mathf.Max(k-1,0),r=Mathf.Min(profile.Length-1,k+1);
                Vector3 side=profile[r].SkinPoint(row)-profile[l].SkinPoint(row);
                Section a=profile[k];
                Vector3 roll=a.SkinPoint(Mathf.Min(row+1,Toe))-a.SkinPoint(Mathf.Max(0,row-1));
                return Vector3.Cross(roll,side).normalized;
            }

            private void Joint(Vector3 a,Vector3 b,Vector3 an,Vector3 bn,float width)
            {
                Vector3 along=(b-a).normalized;
                var left=Vector3.Cross(an,along).normalized*width;
                var right=Vector3.Cross(bn,along).normalized*width;
                a+=an*.004f;
                b+=bn*.004f;
                m.Quad(a-left,b-right,b+right,a+left,0x566064);
                if(Fine)m.Quad(a+left,b+right,b+right*1.41f,a+left*1.41f,0xb8c2c1);
            }

            private void Shell(Section[] profile,int k,bool glass)
            {
                int steps=Steps,i=k/steps;
                Section a=profile[k],b=profile[k+1];
                bool slot=i>=8 && i<17;
                bool glazing=i>=CutStart && i<CutEnd;
                if(glass)
                {
                    if(slot)
                    {
                        Vector3 inset=Vector3.down*.068f;
                        ClearStrip(profile,k,a.SkinPoint(1)+inset,a.SkinPoint(2)+inset,
                             b.SkinPoint(2)+inset,b.SkinPoint(1)+inset);
                    }
                    var lo=P(a.x,3.205f,SpineZ+.054f);
                    var to=P(b.x,3.205f,SpineZ+.054f);
                    var top=P(0,-.12f,.054f);
                    ClearStrip(profile,k,lo,a.SkinPoint(0)+top,b.SkinPoint(0)+top,to);
                    return;
                }

                Vector3 rear=P(0,-.12f,.054f);
                m.Quad(a.SkinPoint(0)+rear,a.SkinPoint(0),b.SkinPoint(0),b.SkinPoint(0)+rear,Chalk);
                if(Mid && (k%(2*steps))==0)
                    m.Beam(P(a.x,3.205f,SpineZ+.054f),a.SkinPoint(0)+rear,.056f,.105f,Iron);

                for(int row=0;row<Toe;row++)
                {
                    Vector3 p=a.SkinPoint(row),q=b.SkinPoint(row);
                    Vector3 u=a.SkinPoint(row+1),v=b.SkinPoint(row+1);
                    if(slot && row==1)
                    {
                        var drop=Vector3.down*.068f;
                        m.Quad(p,p+drop,q+drop,q,Enamel);
                        m.Quad(u,v,v+drop,u+drop,Enamel);
                        if(k==8*steps)m.Quad(p,u,u+drop,p+drop,Enamel);
                        if(k==17*steps-1)m.Quad(q,q+drop,v+drop,v,Enamel);
                        if(Mid && k%(2*steps)==0)m.Beam(p+drop,u+drop,.059f,.088f,Graphite);
                        continue;
                    }
                    if(glazing && row>=LightBack && row<LightFront)
                    {
                        // Splayed reveals in the roof opening return all the
                        // way to the glazing. The same four curves bound both.
                        if(row==LightBack)m.Quad(p,a.Edge(0),b.Edge(0),q,Enamel);
                        if(row==LightFront-1)m.Quad(u,v,b.Edge(1),a.Edge(1),Graphite);
                        if(k==CutStart*steps || k==CutEnd*steps-1)
                        {
                            Section end=k==CutStart*steps?a:b;
                            float t=(row-LightBack)/(float)(LightFront-LightBack);
                            float next=t+1f/(LightFront-LightBack);
                            Vector3 x=end.SkinPoint(row),y=end.SkinPoint(row+1);
                            if(k==CutStart*steps)m.Quad(x,y,end.Edge(next),end.Edge(t),Steel);
                            else m.Quad(y,x,end.Edge(t),end.Edge(next),Steel);
                        }
                        continue;
                    }

                    Vector3 np=CrownNormal(profile,k,row),nu=CrownNormal(profile,k,row+1);
                    Vector3 nq=CrownNormal(profile,k+1,row),nv=CrownNormal(profile,k+1,row+1);
                    uint paint=row>=13?Enamel:row==12?Satin:row>=10?Porcelain:
                        Skin((i+1)/2+(row>=9?7:row>=5?3:row>=2?5:0));
                    var color=Tint(paint);
                    int start=m.Add(p,np,color);
                    m.Add(u,nu,color);m.Add(v,nv,color);m.Add(q,nq,color);
                    m.Face(start,start+1,start+2,start+3);
                    bool joint=k%steps==0 && (i&1)==1;
                    if(Mid && joint && row<12)Joint(p,u,np,nu,.0055f);
                    if(Mid && (row==2 || row==5 || row==9))Joint(p,q,np,nq,.006f);
                    if(Fine && joint && (row==2 || row==9))
                        m.Pipe(p+np*.004f,p+np*.011f,.016f,Zinc,7);
                }
            }
            // The roof vent and rear windows are curved individual panes.
            // Keep one UV rectangle per framed window across all subdivisions.
            private void ClearStrip(Section[] profile,int k,Vector3 a,Vector3 b,Vector3 c,Vector3 d)
            {
                int begin=k-k%Steps;
                float left=profile[begin].x,right=profile[begin+Steps].x;
                var normal=Vector3.Cross(b-a,d-a).normalized;
                var clear=new Color32(255,255,255,0);
                float h=((b-a).magnitude+(c-d).magnitude)*.5f;
                int i=m.Add(a,normal,clear,new Vector4(0,a.x-left,h,right-a.x));
                m.Add(b,normal,clear,new Vector4(h,b.x-left,0,right-b.x));
                m.Add(c,normal,clear,new Vector4(h,c.x-left,0,right-c.x));
                m.Add(d,normal,clear,new Vector4(0,d.x-left,h,right-d.x));
                m.Face(i,i+1,i+2,i+3);
            }

            private static Vector3 HoodNormal(Section[] profile,int k,float t)
            {
                Section a=profile[k];
                var across=profile[Mathf.Min(k+1,profile.Length-1)].Edge(t)-
                    profile[Mathf.Max(k-1,0)].Edge(t);
                return Vector3.Cross(a.Edge(t+.01f)-a.Edge(t-.01f),across).normalized;
            }

            private void BlueHood(Section[] profile,int k,bool glass)
            {
                int count=Steps,begin=k-k%count;
                Section a=profile[k],b=profile[k+1];
                bool rib=k==begin;
                // Swept edges share one metric rectangle and one smooth
                // vertex normal. Leave a gasket only at a physical division.
                var cobalt=new Color32(6,32,159,255);
                float Length(int from,int to,float t)
                {
                    float distance=0;
                    for(int j=from;j<to;j++)
                        distance+=(profile[j+1].Edge(t)-profile[j].Edge(t)).magnitude;
                    return distance;
                }
                int Tile(float t,float h,float end,int index)
                {
                    float lo=Length(begin,index,t),hi=Length(index,begin+count,t);
                    return m.Add(profile[index].Edge(t),HoodNormal(profile,index,t),cobalt,
                        new Vector4(h,lo,end,hi));
                }
                for(int j=0;j<Courses;j++)
                {
                    float t=j/(float)Courses,next=(j+1f)/Courses;
                    var p=a.Edge(t);
                    var q=b.Edge(t);
                    var u=a.Edge(next);
                    if(glass)
                    {
                        float h=(u-p).magnitude,w=(b.Edge(next)-q).magnitude;
                        int first=Tile(t,0,h,k);
                        Tile(next,h,0,k);
                        Tile(next,w,0,k+1);
                        Tile(t,0,w,k+1);
                        m.Face(first,first+1,first+2,first+3);
                        continue;
                    }
                    if(rib && (Mid || (begin/count)%2==0))
                    {
                        float taper=.087f-.038f*t;
                        var overlap=(u-p).normalized*.013f;
                        m.Beam(p-overlap,u+overlap,taper,.08f,Enamel);
                        if(Fine)
                        {
                            var inset=Vector3.down*.044f;
                            m.Beam(p+inset,u+inset,taper*.39f,.016f,Steel);
                            if(j==1 || j==3)
                                m.Pipe(p+inset,p+inset*1.31f,.023f,Brass,7);
                        }
                    }
                    if(j==0 || Mid && (Fine || j==2))
                    {
                        float w=j==0?.073f:.037f;
                        Vector3 reach=(q-p).normalized*.009f;
                        m.Beam(p-reach,q+reach,w,.052f,Enamel);
                    }
                }
            }

            private void Cheek(int side,bool glass)
            {
                // Close the cap to exactly the same curved hem as the roof.
                float outboard=6.52f*side;
                float from=side==1?-1.47f:.40f,to=side==1?.40f:-1.47f;
                if(glass)
                {
                    float x=side*6.472f;
                    Pane(P(x,.72f,from),P(x,3.09f,from),P(x,3.09f,to),P(x,.72f,to));
                    return;
                }
                Section end=new(side<0?0:End);
                var hub=P(outboard,3.018f,.637f);
                void Close(Vector3 p,Vector3 q)
                {
                    if(Vector3.Cross(p-hub,q-hub).x*side>0)m.Triangle(hub,p,q,Chalk);
                    else m.Triangle(hub,q,p,Chalk);
                }
                for(int j=0;j<Toe;j++)Close(end.SkinPoint(j),end.SkinPoint(j+1));
                Vector3 a=P(outboard,Spring,.49f),b=P(outboard,2.993f,.49f);
                Vector3 c=P(outboard,2.993f,SpineZ);
                Close(end.SkinPoint(Toe),a);
                Close(a,b);
                Close(b,c);
                Close(c,end.SkinPoint(0));
                // Backing extends under the entire side return. The small
                // overlap at the sill hides the shadow joint from underneath.
                m.Box(side*6.395f,.36f,-.846f,.242f,.72f,2.547f,Chalk);
                m.Box(side*6.387f,1.92f,-1.794f,.258f,2.47f,.652f,Porcelain);
                m.Box(side*6.412f,1.88f,.472f,.188f,2.42f,.148f,Steel);
                m.Box(side*6.408f,.727f,-.535f,.278f,.086f,1.881f,Satin);
                m.Box(side*6.420f,3.000f,-.531f,.216f,.092f,2.08f,Steel);
                m.Box(side*6.420f,2.282f,.506f,.213f,1.483f,.178f,Iron);
                if(!Mid)return;
                m.Box(side*6.489f,1.87f,-.497f,.092f,2.28f,.056f,Iron);
                m.Box(side*6.513f,.215f,-.828f,.112f,.43f,2.583f,Graphite);
                m.Pipe(P(side*6.55f,.21f,-1.85f),P(side*6.55f,3.27f,-1.85f),.064f,Zinc,8);
                if(Fine)for(int j=0;j<5;j++)
                    m.Box(side*6.549f,2.033f+.128f*j,-1.642f,.069f,.044f,.254f,Steel);
            }

            private void UpperRoom(Section[] profile)
            {
                // Upper storage and service ceiling. Both rear windows and
                // front transoms have a real, independently enclosed reveal.
                // The backing also survives with all transparent draws off.
                for(int k=0;k<profile.Length-1;k++)
                {
                    Section a=profile[k],b=profile[k+1];
                    float ha=a.roof-.366f,hb=b.roof-.366f;
                    Vector3 p=P(a.x,3.06f,-1.314f),q=P(b.x,3.06f,-1.314f);
                    Vector3 u=P(a.x,ha,-1.314f),v=P(b.x,hb,-1.314f);
                    m.Quad(p,q,v,u,0x25775842);
                    var depth=Vector3.back*.208f;
                    m.Quad(p+depth,u+depth,v+depth,q+depth,Graphite);
                    m.Quad(u,v,v+depth,u+depth,Graphite);
                    // Underside of the roof well and a lower acoustic liner.
                    var wallA=P(a.x,ha,.59f);
                    var wallB=P(b.x,hb,.59f);
                    m.Quad(u,v,wallB,wallA,0x258a7158);
                    m.Quad(wallA,wallB,v,u,Iron);
                    float aa=Mathf.Min(4.12f,ha-.075f),bb=Mathf.Min(4.12f,hb-.075f);
                    var l=P(a.x,aa,.58f);
                    var r=P(b.x,bb,.58f);
                    m.Quad(P(a.x,aa,-1.344f),P(b.x,bb,-1.344f),r,l,0x26927c60);
                    m.Quad(l,r,wallB,wallA,0x27725c46);
                    // A downstand closes the gap to the inner arch at every
                    // station, even at the two different spring heights.
                    float topA=Mathf.Min(a.head,aa-.018f),topB=Mathf.Min(b.head,bb-.018f);
                    var la=P(a.x,topA,.582f);
                    var rb=P(b.x,topB,.582f);
                    m.Quad(la,rb,r,l,0x185e4b39);
                    m.Quad(la,P(a.x,topA,CabinetZ),P(b.x,topB,CabinetZ),rb,Enamel);
                }
                for(int s=-1;s<=1;s+=2)
                {
                    // Close the side view through the last bay and rear sill.
                    m.Box(s*6.296f,1.718f,-.574f,.068f,3.436f,2.247f,0x1549382e);
                    m.Box(s*6.342f,3.227f,-1.578f,.216f,.365f,.88f,Graphite);
                }
                m.Box(0,3.21f,-.51f,12.52f,.11f,1.701f,0x544339);
                m.Box(0,3.176f,.363f,12.55f,.115f,.095f,0x8e7149);
                m.Box(0,3.137f,.412f,12.467f,.029f,.038f,ShelfLight);
                for(int i=0;i<5;i++)
                {
                    float x=(i-2)*2.5f;
                    m.Box(x,3.54f,-.954f,2.42f,.574f,.189f,i==1?0x19574538u:0x2355402au);
                    if(!Mid)continue;
                    m.Box(x,3.78f,-.47f,2.42f,.054f,.873f,0x986a40);
                    m.Box(x,3.737f,-.04f,2.277f,.034f,.062f,ShelfLight);
                    for(int s=-1;s<=1;s+=2)
                        m.Box(x+s*1.186f,3.524f,-.425f,.042f,.566f,.845f,Steel);
                    for(int j=0;j<6;j++)
                    {
                        int item=(i*7+j*3)%11;
                        float dx=x-1.00f+.375f*j;
                        float h=.157f+.021f*item;
                        float z=-.319f-.035f*(item%4);
                        uint tint=(item%4) switch {0=>0x345758u,1=>0xe2c185u,2=>0x952f23u,_=>0x345389u};
                        m.Box(dx,3.265f+h*.5f,z,.264f,h,.33f,tint);
                        if(Fine)
                        {
                            m.Box(dx,3.265f+h*.48f,z+.169f,.137f,.057f,.01f,Porcelain);
                            m.Box(dx,3.263f+h,z,.297f,.032f,.353f,Satin);
                        }
                    }
                }
                foreach(float x in new[]{1.08f,3.72f})
                {
                    m.Box(x,3.814f,-.11f,1.719f,.124f,.278f,Seal);
                    m.Box(x,3.752f,-.019f,1.592f,.066f,.148f,ShelfLight);
                    if(!Mid)continue;
                    for(int s=-1;s<=1;s+=2)m.Box(x+s*.679f,3.986f,-.11f,.038f,.27f,.054f,Satin);
                }
            }

            private void Threshold()
            {
                // Flush wet slabs, recess darkening and a turned sill in
                // front of both openings. All grilles stay below 10 mm.
                const float plane=Plan.Floor;
                const float left=-6.45f,right=6.45f,rear=-1.70f,front=3.55f;
                m.Box(0,plane-.009f,(rear+front)*.5f,right-left,.010f,front-rear,0x0256514d);
                int nx=Mid?9:6,nz=Mid?4:3;
                for(int i=0;i<nx;i++)
                for(int j=0;j<nz;j++)
                {
                    float x=Mathf.Lerp(left,right,i/(float)nx)+.003f;
                    float end=Mathf.Lerp(left,right,(i+1f)/nx)-.003f;
                    float z=Mathf.Lerp(rear,front,j/(float)nz)+.003f;
                    float to=Mathf.Lerp(rear,front,(j+1f)/nz)-.003f;
                    uint tint=((i*2+j)%5) switch { 0=>0x02767166u,1=>0x0272746fu,_=>0x0279776fu };
                    m.Quad(P(x,plane,z),P(x,plane,to),P(end,plane,to),P(end,plane,z),tint);
                }
                m.Quad(P(left,plane,front),P(left,.001f,3.61f),P(right,.001f,3.61f),P(right,plane,front),Satin);
                m.Box(2.047f,plane+.001f,1.193f,1.634f,.002f,.141f,Graphite);
                if(!Mid)return;
                for(int s=-1;s<=1;s+=2)
                    m.Box(2.047f,plane+.002f,1.193f+s*.063f,1.661f,.003f,.013f,Satin);
                if(Fine)for(int j=0;j<18;j++)
                    m.Box(1.302f+.087f*j,plane+.003f,1.193f,.049f,.002f,.087f,Steel);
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

            private void HangingStrip(Section[] profile,Vector3 socket,float offset,float width)
            {
                // Aim origins are just below the diffuser. A down-facing
                // panel and an inclined front facet remain visible in orbit.
                float x=socket.x+offset,y=socket.y,z=socket.z;
                float l=x-width*.5f,r=x+width*.5f;
                const uint light=RidgeMarketLighting.Diffuser;
                if(Fine)m.Housing(P(x,y+.151f,z),P(width+.088f,.104f,.251f),.045f,.028f,Graphite);
                else m.Box(x,y+.151f,z,width+.088f,.104f,.251f,Graphite);
                m.Box(x,y+.127f,z+.131f,width+.034f,.029f,.041f,ShelfLight);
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
                    while(profile[i+1].x<pin)i++;
                    Section a=profile[i],b=profile[i+1];
                    float t=(pin-a.x)/(b.x-a.x);
                    // Attach to the vault, or to a travelling rail immediately
                    // under the glazed tiles, at the corresponding station.
                    float Along(Section column)
                    {
                        float h=Mathf.Clamp01((z-.98f)/(column.lip-.98f))*Courses;
                        int j=Mathf.Min((int)h,Courses-1);
                        return Mathf.Lerp(column.Edge(j/(float)Courses).y,column.Edge((j+1f)/Courses).y,h-j);
                    }
                    float head=Mathf.Lerp(Along(a),Along(b),t);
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

            private void Shopfront(Section[] profile,bool glass)
            {
                // EastShopGlass closes four displays at z=0. The fourth
                // column is a walk-in, right through to the service wall.
                // The fore-screen has two folded leaves and a clear centre.
                // The transoms follow each vault, including the lower west end.
                const float rail=2.41f;
                for(int k=0;k<profile.Length-1;k++)
                {
                    int i=k/Steps;
                    if(!(i>WestStart && i<WestEnd-1 || i>EastStart && i<EastEnd-1))continue;
                    Section a=profile[k],b=profile[k+1];
                    var p=P(a.x,rail,CabinetZ);
                    var q=P(b.x,rail,CabinetZ);
                    var u=P(a.x,a.head,CabinetZ);
                    var v=P(b.x,b.head,CabinetZ);
                    if(glass)Pane(p,q,v,u);
                    else
                    {
                        if(k%Steps==0 && (i==WestStart+1 || i==EastStart+1 || Mid && i%3==0))
                            m.Beam(p,u,.063f,.081f,Steel);
                        if((k+1)%Steps==0 && (i==WestEnd-2 || i==EastEnd-2))
                            m.Beam(q,v,.063f,.081f,Steel);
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
                    m.Box(x,Plan.Floor+.001f,1.992f,.042f,.003f,1.592f,Satin);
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
                    if(i==Plan.DoorBay)
                    {
                        // Pair the missing display and its glass with an
                        // uninterrupted floor. The existing service door
                        // backs onto this room at z=-1.735. Return the top,
                        // jambs and cill right to that face at every LOD.
                        m.Box(mid,2.699f,-.873f,2.5f,.101f,1.747f,0x26755e4b);
                        m.Box(mid,Plan.Floor-.003f,-1.721f,2.5f,.006f,.044f,Iron);
                        for(int s=-1;s<=1;s+=2)
                        {
                            float edge=mid+s*1.24f;
                            m.Box(edge,1.327f,-.852f,.016f,2.654f,1.774f,0x24695343);
                            if(Mid)m.Box(edge,.997f,.039f,.018f,1.994f,.027f,Satin);
                        }
                        if(Mid)
                        {
                            // Lit recess and the inside face of the paired
                            // doors, flush to within 3 cm of the rear wall.
                            m.Box(mid,2.601f,-.916f,1.48f,.097f,.143f,Graphite);
                            m.Box(mid,2.548f,-.916f,1.398f,.027f,.101f,ShelfLight);
                            m.Box(mid,1.205f,-1.725f,2.46f,2.41f,.022f,0x2069533d);
                            for(int s=-1;s<=1;s+=2)
                            {
                                m.Box(mid+s*.609f,1.21f,-1.711f,1.184f,2.342f,.009f,Pearl);
                                m.Box(mid+s*.111f,1.086f,-1.704f,.082f,.424f,.006f,Brass);
                            }
                        }
                        continue;
                    }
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
                Stock(-4.755f,.586f,flasks:true,low:false);
                Stock(-2.579f,.559f,flasks:false,low:true);
                Stock(4.714f,.627f,flasks:true,low:true);
                Stock(3.46f,-.839f,flasks:false,low:false,returning:true);
            }

            // One cabinet in two heights. The inner dry-goods return faces
            // across the room, leaving the full width of the public aisle.
            private void Stock(float x,float z,bool flasks,bool low,bool returning=false)
            {
                Vector3 Point(float u,float y,float v) =>
                    returning ? P(x-v,y,z+u) : P(x+u,y,z+v);
                void Box(float u,float y,float v,float w,float h,float d,uint tint) =>
                    m.Prism(Point(u,y,v),P(w,h,d),tint,returning?Quaternion.Euler(0,-90,0):Quaternion.identity);

                int rows=low?2:3;
                float cap=low?(flasks?1.758f:1.578f):2.142f;
                Box(0,.266f,0,1.245f,.532f,.449f,Iron);
                Box(0,.088f,0,.992f,.152f,.501f,Seal);
                Box(0,cap,0,1.245f,.086f,.382f,0x784f32);
                Box(0,cap-.034f,.168f,1.117f,.033f,.042f,ShelfLight);
                if(returning)Box(0,cap*.5f,-.243f,1.238f,cap,.031f,0x29674735);
                if(Fine)for(int side=-1;side<=1;side+=2)
                {
                    float knot=side*.298f;
                    Box(knot,.317f,.229f,.553f,.326f,.044f,0x4c5d61);
                    Box(knot,.369f,.257f,.179f,.041f,.044f,Satin);
                }
                for(int s=-1;s<=1;s+=2)
                    Box(s*.59f,(cap+.49f)*.5f,0,.041f,cap-.49f,.332f,Steel);
                for(int shelf=0;shelf<rows;shelf++)
                {
                    float top=.591f+(low && flasks?.619f:.518f)*shelf;
                    Box(0,top-.031f,0,1.27f,.062f,.474f,0x755137);
                    Box(0,top-.024f,.228f,1.244f,.039f,.062f,Satin);
                    int count=flasks?(low && shelf==1?3:4):3;
                    for(int j=0;j<count;j++)
                    {
                        float u=(j-(count-1)*.5f)*1.04f/count;
                        int type=(j+2*shelf+(x>0?1:0))%5;
                        if(type==4 && shelf==0 && flasks && low)continue;
                        float h=.187f+.031f*type;
                        uint paint=type switch { 0=>Satin, 1=>PearlBlue, 2=>Chalk, 3=>0x537259u, _=>0x995236u };
                        if(flasks && Fine)
                        {
                            // Wide stoppered jars above the low counter and
                            // taller bottle necks in the freight cabinet.
                            bool jar=low && shelf==1;
                            float r=jar?.125f:.097f;
                            float depth=j%2==0?.044f:-.041f;
                            float shoulder=jar?.029f:.068f;
                            float neck=jar?.083f:.046f;
                            m.Drum(Point(u,top+h*.5f,depth),r,r-.005f,h,paint,8);
                            m.Drum(Point(u,top+h+shoulder*.5f,depth),r-.005f,neck,shoulder,paint,8);
                            m.Drum(Point(u,top+h+shoulder+.019f,depth),neck+.002f,neck+.002f,.038f,Satin,8);
                            Box(u,top+h*.55f,depth+r-.006f,.092f,.064f,.013f,WarmWhite);
                        }
                        else
                        {
                            float w=flasks?.167f:low?.264f:.292f;
                            float d=(shelf+j)%2==0?.032f:-.047f;
                            Box(u,top+h*.5f,d,w,h,.219f,paint);
                            if(Fine)Box(u,top+h*.5f,d,.026f,h+.002f,.23f,Steel);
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
