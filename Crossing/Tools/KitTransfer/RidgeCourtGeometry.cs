#if UNITY_EDITOR
#nullable enable
using System;
using System.IO;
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
                    return Market(key,lod);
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

        // The same edit-time profile feeds clay review and the native LODs.
        // Run Tools/KitTransfer/Blender/market.py first. These intermediates
        // never enter Assets or the player.
        private static Mesh Market(string key,int lod)
        {
            string folder=Environment.GetEnvironmentVariable("MARKET_SOURCE")
                ?? throw new InvalidOperationException("Set MARKET_SOURCE to the market.py output folder");
            string name=key+"_LOD"+lod;
            using var file=File.OpenRead(Path.Combine(folder,name+".bin"));
            using var input=new BinaryReader(file);
            int count=input.ReadInt32(), faces=input.ReadInt32();
            if(count<=0 || count>=65536 || faces<=0 || faces>131072 || file.Length!=8L+44L*count+6L*faces)
                throw new InvalidDataException(name+" counts");
            var vertices=new Vector3[count];
            var normals=new Vector3[count];
            var colors=new Color32[count];
            var uv=new Vector4[count];
            var indices=new int[faces*3];
            Vector3 ReadVector()=>new Vector3(input.ReadSingle(),input.ReadSingle(),input.ReadSingle());
            for(int i=0;i<count;i++)
            {
                var p=vertices[i]=ReadVector();
                if(!((p.x>=-9.19f || (p.x>=-9.63f && p.y>=2.87f && p.y<=3.36f)) && p.x<=7.12f && p.y>=-.06f && p.y<=5.96f && p.z>=-2.31f && p.z<=4.4f))
                    throw new InvalidDataException(name+" bounds "+p);
                normals[i]=ReadVector();
                colors[i]=new Color32(input.ReadByte(),input.ReadByte(),input.ReadByte(),input.ReadByte());
                uv[i]=new Vector4(input.ReadSingle(),input.ReadSingle(),input.ReadSingle(),input.ReadSingle());
            }
            for(int i=0;i<indices.Length;i++)
                if((indices[i]=input.ReadUInt16())>=count)throw new InvalidDataException(name+" index");
            var mesh=new Mesh { name=name, vertices=vertices, normals=normals, colors32=colors, triangles=indices };
            mesh.SetUVs(0,uv);
            mesh.RecalculateBounds();
            return mesh;
        }

        // Both fresh and refreshed kits save the shell before the glass.
        // The aperture is shared. Separate LOD sizes would open a visible
        // gap during transitions on a distant or oblique approach.
        public static void AlignMarket(string key,LODGroup group)
        {
            if(key!=Plan.Skylight)return;
            var shell=UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/Valley/Resources/Valley/Kits/"+Plan.Arcade+".prefab");
            if(!shell)throw new InvalidOperationException("Save the market shell before the glazing");
            var body=shell.GetComponent<LODGroup>();
            group.size=body.size;
            group.localReferencePoint=body.localReferencePoint;
        }

        public static void FitActiveRow(Transform row,float wing) => Plan.Dress(row,wing);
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
