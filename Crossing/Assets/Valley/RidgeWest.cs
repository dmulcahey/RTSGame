#nullable enable
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    // Atlas 1.0 CW-W01, Three doors above the tide. The Roll Office,
    // engineering shed and Mill are on three different physical levels.
    // Keep them in the reflection and survey but out of all play surfaces.
    internal sealed class RidgeWest : MonoBehaviour
    {
        internal const string BoardingBay = "WestBoardingBay";
        internal const uint Olive=0x797956, Moss=0x616348, Shade=0x414739, Cream=0xe5d6b7,
            Iron=0x3c4144, Seal=0x222629, Metal=0x92928a, Brass=0xc89346,
            Ochre=0xd08a31, Lamp=0xcfffc887, Amber=0x38ef9538, Honey=0x25dd8028,
            Glass=0x455460, Cast=0x01989383, Sill=0x01b1a996, Plinth=0x01636159,
            Stone=0x938979, Track=0x0276746d;
        static readonly Vector3 OfficeSite = new(-26.45f,3.2f,75.2f);
        static readonly Quaternion OfficeBearing = Quaternion.Euler(0,-55,0);
        static readonly Quaternion ShedBearing = Quaternion.Euler(0,29,0);
        static readonly Vector3 ShedOrigin = new Vector3(-32.2f,0,99)-ShedBearing*new Vector3(-29.1f,0,94);
        static Vector3 YardPoint(float x,float z) => ShedOrigin+ShedBearing*new Vector3(x,5.1f,z);
        readonly List<Mesh> owned = new();
        Material works = null!, leaves = null!, rock = null!;
        static Vector3 P(float x,float y,float z) => new(x,y,z);
        static Vector3 Up(float h) => Vector3.up*h;
        static Vector3 Front(float x,float z) => OfficeSite+OfficeBearing*P(x,0,z);

        static Transform Child(Transform parent,string name)
        {
            var go=new GameObject(name) { layer=parent.gameObject.layer };
            go.transform.SetParent(parent,false);
            return go.transform;
        }

        internal static void Build(Transform basin,Material alloy,Material foliage,Material stone)
        {
            var west=Child(basin,"Ridge | Commonwealth river district").gameObject.AddComponent<RidgeWest>();
            west.works=alloy;
            west.leaves=foliage;
            west.rock=stone;
            west.Office();
            west.Yard();
            west.Mill();
            west.HighStreet();
            west.Railway();
            west.Exchange();
        }

        void OnDestroy()
        {
            foreach(var mesh in owned) Destroy(mesh);
        }

        // Independent renderer bounds for each bench. Only small fittings
        // fall away, leaving the stairs, all skylights and the roof returns.
        Transform Batch(Transform root,string label,ValleyMesh source,Material finish,float detail=0)
        {
            var item=Child(root,label);
            var mesh=source.Bake(label);
            owned.Add(mesh);
            item.gameObject.AddComponent<MeshFilter>().sharedMesh=mesh;
            var renderer=item.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial=finish;
            source.PlaceChildren(item,finish);
            renderer.lightProbeUsage=LightProbeUsage.Off;
            renderer.reflectionProbeUsage=ReflectionProbeUsage.BlendProbesAndSkybox;
            if(detail==0) return item;
            var group=item.gameObject.AddComponent<LODGroup>();
            group.SetLODs(new[]{ new LOD(detail,new Renderer[]{renderer}) });
            group.RecalculateBounds();
            return item;
        }

        // Both sections are measured in metres, with half spans at each
        // level. Successive bands share endpoints along the same rake.
        static void Band(ValleyMesh m,Vector3 basePoint,Vector3 lower,Vector3 upper,uint tint,bool roof=false,
                         uint[]? coats=null)
        {
            Vector3 V(Vector3 row,int i) => basePoint+P(i<2 ? -row.x : row.x,row.y,
                                                        i==0 || i==3 ? -row.z : row.z);
            for(int i=0;i<4;i++)
            {
                if(i!=3 || coats==null)
                {
                    m.Quad(V(lower,i),V(lower,(i+1)%4),V(upper,(i+1)%4),V(upper,i),tint);
                    continue;
                }
                // Separate sheets have been replaced in different years.
                // Keep the same physical crease and one continuous stripe.
                Vector3 Sheet(Vector3 row,float t) => basePoint+P(row.x*t,row.y,-row.z);
                float left=-1;
                for(int j=-5;j<=6;j++)
                {
                    float right=j==6 ? 1 : j*.195f;
                    m.Quad(Sheet(lower,left),Sheet(upper,left),Sheet(upper,right),Sheet(lower,right),coats[j+5]);
                    left=right;
                }
            }
            if(roof) m.Quad(V(upper,0),V(upper,1),V(upper,2),V(upper,3),tint);
        }

        static void Rail(ValleyMesh m,Vector3 a,Vector3 b,float riser=0)
        {
            int n=Mathf.CeilToInt(Vector3.Distance(a,b)/1.68f);
            // Extend the rail foot beneath the descending nosings, keeping
            // the hand line and the narrow landing returns continuous.
            var seat=Up(.055f-.5f*riser);
            m.Beam(a+seat,b+seat,.12f,.11f+riser,Plinth);
            m.Beam(a+Up(.52f),b+Up(.52f),.037f,.04f,Metal);
            m.Beam(a+Up(1.02f),b+Up(1.02f),.067f,.059f,Brass);
            for(int i=0;i<=n;i++)
            {
                Vector3 foot=Vector3.Lerp(a,b,(float)i/n);
                m.Beam(foot,foot+Up(1.04f),.065f,.065f,i%3==1 ? Metal : Iron);
            }
        }

        static void Aerial(ValleyMesh m,Vector3 root,float h)
        {
            m.Pipe(root,root+Up(.46f),.156f,Iron,8,.69f);
            m.Pipe(root+Up(.4f),root+Up(h),.078f,Seal,6,.31f);
            m.Pipe(root+Up(h*.43f),root+Up(h*.64f),.095f,Metal,6);
            m.Beam(root+Up(h*.48f),root+P(.31f,h*.48f,0),.05f,.06f,Iron);
            m.Pipe(root+P(.31f,h*.45f,0),root+P(.31f,h*.75f,0),.049f,Iron,6);
        }

        void Office()
        {
            var root=Child(transform,"CW-W01 | Roll Office");
            root.localPosition=OfficeSite;
            root.localRotation=OfficeBearing;
            var m=new ValleyMesh();
            var fine=new ValleyMesh();
            var verge=new ValleyMesh();
            // 18 m facade, 7 m public concourse. The near coping leaves
            // the opening to the pit stair clear of a continuous guardrail.
            m.Housing(P(-1.9f,-2.03f,-3.36f),P(22.2f,3.82f,15.28f),.42f,.08f,Plinth);
            m.Box(0,-.093f,-7.5f,18.18f,.115f,7,Iron);
            for(int i=-5;i<=5;i++)
            for(int j=0;j<5;j++)
            {
                // Preserve the wet stone byte. Only lower the colour of
                // worn stone, leaving wet highlights to the actual spots.
                uint paint=(i+3*j)%5==0 ? 0x02717470u : ((i+j)%3==0 ? 0x02696f70u : 0x02686259u);
                m.Box(1.65f*i,-.036f,-4.7f-1.4f*j,1.637f,.072f,1.389f,paint);
            }
            m.Box(-10.95f,-.065f,-3.33f,3.76f,.13f,14.72f,Track);
            for(int i=0;i<3;i++)
            {
                float x=(i-1)*5.53f;
                fine.Box(x,.005f,-8.93f,2.14f,.013f,.23f,Iron);
                for(int j=-7;j<=7;j++) fine.Box(x+j*.14f,.013f,-8.93f,.033f,.014f,.224f,Metal);
            }
            Rail(fine,P(-12.62f,0,-10.57f),P(-8.96f,0,-10.84f));
            Rail(fine,P(-8.96f,0,-10.84f),P(-2.2f,0,-10.84f));
            Rail(fine,P(.25f,0,-10.84f),P(8.94f,0,-10.84f));
            Rail(fine,P(8.94f,0,-10.84f),P(9.0685f,0,-8.755f));
            m.Housing(P(0,1.97f,.88f),P(18,4.04f,6.24f),.27f,.08f,Shade);
            // Each opening uses the same complete office bay. The lights in
            // ValleyScene stay at their original positions below the hoods.
            var fit=RidgeKit.Factor("Booth-west");
            Vector3 Bay(float x,float u,float h,float v) => P(x,0,-4)+Vector3.Scale(P(u,h,v),fit);
            for(int i=-1;i<=1;i++)
            {
                float x=i*5.53f;
                var bay=RidgeKit.Place(root,BoardingBay,P(x,0,-4),works);
                bay.localScale=fit;
                RidgeGlass.Place(bay,RidgeGlass.Counter);
                // The sliding leaves stop at different jambs. Mineral
                // deposits belong to the roof at this particular opening.
                for(int side=-1;side<=1;side+=2)
                    if(side==i || i==0)
                    {
                        var leaf=Bay(x,side*.96f,1.22f,.15f);
                        fine.Box(leaf.x,leaf.y,leaf.z,.35f*fit.x,1.93f*fit.y,.12f*fit.z,Shade);
                    }
                Runoff(fine,Bay(x,0,3.431f,-.04f),Bay(x,0,2.997f,-1.89f),3.06f*fit.x,84+i);
            }
            foreach(int s in new[]{-1,1})
            {
                m.Box(s*7.865f,1.9f,-3.05f,2.27f,3.86f,1.9f,Moss);
                m.Box(s*2.765f,1.9f,-3.05f,3.13f,3.86f,1.9f,0x666442);
                m.Box(s*8.918f,2.03f,0,.18f,3.95f,7.85f,Moss);
                m.Box(s*8.99f,3.07f,.42f,.09f,.28f,7.1f,Cream);
                foreach(float x in new[]{2.78f,7.99f})
                {
                    float width=x<5 ? 3.06f : 1.98f;
                    m.Box(s*x,.22f,-4.035f,width,.43f,.106f,Shade);
                    fine.Box(s*x,.46f,-4.073f,width,.082f,.086f,Metal);
                    Runoff(fine,P(s*x,3.32f,-4.013f),P(s*x,.49f,-4.013f),width*.87f,(int)(x*27)+s);
                    Runoff(fine,P(s*x,.435f,-4.096f),P(s*x,0,-4.096f),width*.94f,(int)(x*231)+s);
                    for(int j=0;j<3;j++)
                    {
                        float y=.49f+j*.97f;
                        fine.Box(x*s,y,-4.017f,width,.022f,.048f,Shade);
                        fine.Box(x*s+.08f,y+.47f,-4.019f,.026f,.97f,.043f,Shade);
                        for(int k=0;k<2;k++)
                            fine.Pipe(P(x*s+width*(k==0 ? -.42f : .42f),y+.081f,-4.02f),
                                      P(x*s+width*(k==0 ? -.42f : .42f),y+.081f,-4.058f),.027f,Metal,5);
                    }
                }
                for(int j=-1;j<=2;j++)
                {
                    m.Box(s*9.02f,2.2f,j*1.35f,.086f,1.08f,1.11f,Iron);
                    m.Box(s*9.08f,2.2f,j*1.35f,.06f,.91f,.94f,j==1 ? Honey : Glass);
                }
            }
            m.Box(0,3.68f,-3.17f,17.9f,.66f,1.68f,Olive);
            m.Housing(P(0,4.02f,0),P(18.42f,.31f,8.34f),.23f,.05f,Metal);
            m.Box(0,4.21f,0,17.92f,.19f,7.94f,Seal);
            var officeGlass=new ValleyMesh();
            Clerestory(m,fine,officeGlass);
            RidgeGlass.Finish(Batch(root,"Clerestory glass",officeGlass,RidgeGlass.Clear));
            // Louvered flood generator clear of the field road.
            m.Housing(P(-10.88f,1.17f,-1.41f),P(3.2f,2.39f,4.32f),.27f,.15f,Olive);
            m.Housing(P(-10.88f,2.28f,-1.41f),P(3.25f,.32f,4.44f),.29f,.08f,Cream);
            m.Box(-10.88f,1.27f,-3.6f,2.56f,1.5f,.08f,Seal);
            Runoff(fine,P(-10.88f,2.379f,-3.637f),P(-10.88f,2.174f,-3.637f),2.54f,782);
            Runoff(fine,P(-10.88f,.491f,-3.579f),P(-10.88f,.046f,-3.579f),2.44f,166);
            for(int i=0;i<10;i++) fine.Box(-10.88f,.59f+i*.148f,-3.68f,2.51f,.062f,.17f,Moss);
            // Leave the outer slats dark, with warm exhaust light visible
            // only in the gap behind the central blades.
            for(int i=0;i<5;i++)
                fine.Box(-10.92f,1.103f+i*.148f,-3.647f,1.64f-.13f*i,.061f,.012f,
                    i==2 ? 0x27e18931u : 0x14874e20u);
            fine.Box(-10.88f,1.27f,-3.788f,.092f,1.56f,.083f,Shade);
            fine.Housing(P(-9.117f,1.14f,-3.719f),P(.465f,.772f,.289f),.046f,.028f,Iron);
            fine.Box(-9.117f,1.14f,-3.881f,.397f,.672f,.054f,0x0182816bu);
            fine.Pipe(P(-9.117f,.027f,-3.746f),P(-9.117f,.817f,-3.746f),.071f,Shade,8);
            fine.Beam(P(-9.47f,1.14f,-3.493f),P(-9.117f,1.14f,-3.713f),.123f,.126f,Metal);
            for(int s=-1;s<=1;s+=2)
            {
                m.Pipe(P(-10.88f+s*.69f,2.43f,-1.1f),P(-10.88f+s*.69f,2.58f,-1.1f),.59f,Iron,12);
                fine.Pipe(P(-10.88f+s*.69f,2.58f,-1.1f),P(-10.88f+s*.69f,2.63f,-1.1f),.21f,Metal);
            }
            // Reuse the actual CW coat, helmet and tool case at human scale.
            RollTrolley(fine);
            RidgeWaterfront.Attendant(fine,P(-5.3f,0,-5.14f),false,false,2.72f);
            RidgeWaterfront.Resident(fine,P(-5.04f,0,-10.235f),false,false,Mathf.PI,P(-5.04f,1.02f,-10.84f));
            RidgeWaterfront.Attendant(fine,P(-4.19f,0,-9.74f),false,true,2.16f);
            RidgeWaterfront.Attendant(fine,P(-2.37f,0,-7.27f),false,true,-2.31f);
            RidgeWaterfront.Attendant(fine,P(-1.53f,0,-7.91f),false,false,.91f);
            RidgeWaterfront.Attendant(fine,P(.16f,.24f,-3.61f),false,true,3.68f);
            RidgeWaterfront.Attendant(fine,P(1.09f,0,-5.3f),false,false,.21f);
            var bar=Bay(5.53f,-.09f,1.36f,.925f);
            var clerk=P(bar.x,.24f*fit.y,bar.z-.595f);
            RidgeWaterfront.Resident(fine,clerk,false,false,0,bar,gripScale:fit.x);
            var reach=Vector3.right*(.35f*fit.x);
            fine.Pipe(bar-reach,bar+reach,.024f,Brass);
            foreach(int side in new[]{-1,1})
            {
                var post=bar+Vector3.right*(side*.33f*fit.x);
                fine.Pipe(post-Vector3.up*(.21f*fit.y),post,.026f,Iron);
            }
            RidgeWaterfront.Attendant(fine,P(4.827f,0,-5.38f),false,false,2.04f);
            RidgeWaterfront.Attendant(fine,P(6.12f,0,-6.16f),false,true,-1.206f);
            RidgeWaterfront.Attendant(fine,P(2.51f,0,-9.97f),false,false,-2.17f);
            Bed(m,verge,P(-10.53f,0,-9.21f),1.01f,4.81f,3);
            for(int j=0;j<3;j++) Bed(m,verge,P(6.81f+j*.64f,0,-10.32f),.316f,.57f,j+5);
            ServicePanels(m,fine);
            StairVerge(root,verge);
            Batch(root,"Three doors and stepped roof",m,works);
            Batch(root,"Concourse and shift",fine,works,.126f);
            Batch(root,"Concourse | rain beds",verge,leaves,.129f);
        }

        static void ServicePanels(ValleyMesh m,ValleyMesh trim)
        {
            // The maintenance light hangs off the frame clear of the
            // downpipe. Its diffuser sits over the receipts trolley lane.
            m.Box(-8.17f,2.791f,-4.71f,1.19f,.147f,.282f,Iron);
            m.Box(-8.17f,2.69f,-4.71f,1.06f,.069f,.139f,0x99ffb063);
            foreach(float x in new[]{-8.65f,-7.69f})
            {
                trim.Beam(P(x,2.842f,-4.03f),P(x,2.842f,-4.769f),.077f,.087f,Shade);
                trim.Beam(P(x,3.112f,-4.006f),P(x,2.842f,-4.626f),.046f,.055f,Metal);
            }
            // Different services in the blank piers between door hoods.
            foreach(float x in new[]{-8.18f,-2.79f,2.78f,8.18f})
            {
                float height=x<0 ? 1.25f : 1.06f;
                float width=Mathf.Abs(x)>5 ? .86f : 1.18f;
                m.Housing(P(x,height,-4.118f),P(width+.117f,1.08f,.218f),.069f,.028f,Shade);
                m.Box(x,height,-4.233f,width,.953f,.052f,Seal);
                if(x<0)
                {
                    for(int k=-4;k<=4;k++)
                    {
                        float y=height+.1f*k;
                        trim.Prism(P(x,y,-4.29f),P(width-.054f,.04f,.147f),
                            k%3==1 ? 0x016a6d51u : 0x01817d60u,Quaternion.Euler(-24,0,0));
                        if(k==1 || k==-2) trim.Box(x,y+.034f,-4.265f,width*.66f,.024f,.02f,0x1aaf671e);
                    }
                }
                else
                {
                    trim.Box(x,height,-4.277f,width-.041f,.918f,.067f,0x016f7056);
                    trim.Box(x,height+.231f,-4.314f,width*.58f,.162f,.064f,Iron);
                    trim.Box(x,height+.231f,-4.351f,width*.38f,.074f,.021f,0x0bb58749);
                    trim.Box(x+width*.31f,height-.063f,-4.342f,.047f,.211f,.077f,Brass);
                    Runoff(trim,P(x,height+.443f,-4.312f),P(x,height-.45f,-4.312f),width*.83f,(int)(x*18));
                }
                float edge=x+width*.5f+.11f;
                trim.Pipe(P(edge,.023f,-4.143f),P(edge,3.87f,-4.143f),.043f,Iron,8);
                for(int j=0;j<4;j++)
                    trim.Box(edge,.216f+j*1.131f,-4.108f,.135f,.082f,.197f,Metal);
                trim.Box(x,height+.562f,-4.174f,width+.18f,.055f,.364f,0x01737659);
                Runoff(trim,P(x,height-.556f,-4.028f),P(x,.464f,-4.028f),width,121+(int)(x*11));
            }
            for(int i=0;i<8;i++)
            {
                float x=-7.39f+2.087f*i;
                Runoff(trim,P(x,4.147f,-4.176f),P(x,3.922f,-4.176f),1.92f,640+i);
                Runoff(trim,P(x,3.833f,-4.016f),P(x,3.362f,-4.016f),1.89f,962+i);
            }
        }

        // Plants occupy joints just below the retaining cap. Both rail
        // breaks and the full 2.32 m tread width remain unobstructed.
        void StairVerge(Transform root,ValleyMesh garden)
        {
            var outcrops=new ValleyMesh();
            void Cluster(Vector3 lip,float radius,int seed)
            {
                Outcrop(outcrops,garden,lip,4.81f,radius,seed);
                for(int j=0;j<21;j++)
                {
                    var radial=ValleyMesh.Radial(seed+j*2.39996f);
                    var across=Vector3.Cross(Vector3.up,radial);
                    var foot=lip+radial*(radius*(.19f+.071f*(j%5)))-Up(.14f);
                    float h=.348f+.139f*Mathf.Sin(j*17+seed);
                    var tip=foot+Up(h)+radial*.16f;
                    garden.Blade(foot,foot+Up(h*.71f)+radial*.064f,across*.036f,tip,
                        0x303910,j%2==1 ? 0x798337u : 0x94955au,.12f);
                    if(j%3==2) continue;
                    var bloom=tip+Up(.096f);
                    garden.Pipe(foot,bloom,.009f,0x5b652d,3,.64f,false);
                    for(int k=0;k<4;k++)
                    {
                        var dir=ValleyMesh.Radial(seed+j+1.571f*k);
                        garden.Blade(bloom-Up(.016f),bloom+dir*.024f,Vector3.Cross(Vector3.up,dir)*.021f,
                            bloom+dir*.043f+Up(.028f),0xbc751e,j%5==0 ? 0xe3d8aeu : 0xffc634u,.04f);
                    }
                }
            }
            for(int i=0;i<12;i++)
            {
                float x=-12.76f+.826f*i;
                Vector3 lip=P(x,-.19f-.136f*Mathf.Sin(i*2.46f),-11.46f+.175f*Mathf.Cos(i*1.4f));
                Cluster(lip,.75f+.093f*Mathf.Cos(i),281+i);
                if(i==1 || i==5 || i==9)
                    Bush(garden,lip+P(.12f,.064f,-.143f),1.135f,77+i);
            }
            for(int j=0;j<8;j++)
            {
                float x=-11.37f+1.09f*j;
                Cluster(P(x,-.46f-.36f*Mathf.Sin(j*1.16f),-12.84f+.26f*Mathf.Sin(j*3.17f)),1.07f,351+j);
            }
            for(int i=0;i<6;i++)
            {
                float drop=.38f+.351f*i;
                Cluster(P(-2.86f-.09f*Mathf.Sin(i),-drop,-11.52f-i*.729f),.718f,424+i);
                if(i<4) Cluster(P(1.04f,-drop-.23f,-11.47f-i*.739f),.762f,496+i);
            }
            Batch(root,"Roll Office | broken retaining cap",outcrops,rock);
        }

        // Reuse the quay worker and two-handed dolly grip. Here the load
        // is the office dispatch chest and the day's cylindrical map tubes.
        static void RollTrolley(ValleyMesh m)
        {
            var foot=P(-8.72f,0,-8.04f);
            var bar=foot+P(.655f,1.162f,0);
            RidgeWaterfront.Resident(m,foot,false,false,-Mathf.PI*.5f,bar);
            m.Pipe(bar-Vector3.forward*.335f,bar+Vector3.forward*.335f,.018f,Brass,10);
            var bed=foot+P(1.47f,.392f,0);
            m.Housing(bed,P(1.21f,.16f,.858f),.061f,.036f,Iron);
            foreach(int s in new[]{-1,1})
            {
                var axle=bed+P(s*.416f,-.236f,0);
                m.Pipe(axle-P(0,0,.39f),axle+P(0,0,.39f),.047f,Metal);
                m.Beam(bar+P(0,0,.31f*s),bed+P(-.557f,0,.31f*s),.044f,.051f,Iron);
                foreach(int j in new[]{-1,1})
                {
                    var wheel=axle+P(0,0,.34f*j);
                    // A quadrant vertex sits on the paving at axle minus radius.
                    m.Pipe(wheel-P(0,0,.057f),wheel+P(0,0,.057f),.156f,Seal,16);
                    m.Pipe(wheel-P(0,0,.06f),wheel+P(0,0,.06f),.081f,Brass,10);
                    m.Box(wheel.x,wheel.y+.103f,wheel.z-.09f*j,.097f,.213f,.063f,Metal);
                }
            }
            m.Housing(bed+P(.154f,.311f,0),P(.817f,.462f,.77f),.065f,.031f,0x015b623f);
            m.Housing(bed+P(.154f,.52f,0),P(.847f,.107f,.791f),.048f,.018f,Olive);
            for(int i=-1;i<=1;i++)
            {
                Vector3 tube=bed+P(-.412f,.079f,i*.21f);
                float height=.61f+.117f*i;
                m.Pipe(tube,tube+Up(height),.091f,0x01bc9560,10);
                m.Pipe(tube+Up(height-.072f),tube+Up(height+.016f),.095f,Iron,10);
                m.Box(bed.x+.149f+i*.302f,bed.y+.371f,bed.z-.391f,.054f,.395f,.03f,Metal);
            }
        }

        // Streaks follow the fall of the actual panel, shedding from the
        // upstream joint and tapering before the drip edge.
        static void Runoff(ValleyMesh m,Vector3 from,Vector3 to,float width,int seed)
        {
            var along=to-from;
            var lift=Vector3.Cross(Vector3.right,along).normalized*.007f;
            var random=new System.Random(seed);
            float Next() => (float)random.NextDouble();
            for(int i=0;i<17;i++)
            {
                var edge=from+lift+Vector3.right*((Next()-.5f)*width);
                float start=i%4==0 ? Next()*.67f : Next()*.13f;
                float length=(1-start)*(.053f+.72f*Next()*Next());
                uint tint=i%3==0 ? 0x017c6848u : i%3==1 ? 0x01937f62u : 0x0167694cu;
                // Broken mineral deposits and small failed paint clusters.
                // Vary the dry intervals so no row of dark wedges forms.
                for(int j=0;j<7;j++)
                {
                    float f=j/7f;
                    Vector3 a=edge+Vector3.right*((Next()-.5f)*.069f)+along*(start+f*length);
                    Vector3 b=a+along*(length*(.071f+Next()*.105f));
                    var half=Vector3.right*((.012f+Next()*.043f)*(1-.68f*f));
                    m.Quad(b-half*.68f,a-half,a+half*.79f,b+half*.29f,j==2 && i%4==0 ? 0x01b8ad88u : tint);
                }
            }
        }

        // Shadowed returns, hanging work lights and illuminated dividers
        // several metres inside the raked frontage give the bay parallax.
        static void Clerestory(ValleyMesh m,ValleyMesh trim,ValleyMesh glass)
        {
            m.Box(0,5.23f,1.38f,17.34f,2.19f,4.88f,Shade);
            m.Box(0,5.18f,-1.108f,16.97f,1.86f,.12f,0x1256321c);
            m.Box(0,4.38f,-1.48f,16.78f,.22f,.84f,Brass);
            for(int i=-6;i<=6;i++)
            {
                float x=1.28f*i;
                m.Box(x,5.11f,-1.19f,1.22f,1.44f,.095f,
                    i==-5 || i==2 || i==4 ? 0x36c77729u : (i%2==0 ? 0x20a45f2au : 0x0d52331du));
                trim.Box(x,4.68f,-1.33f,.054f,.81f,.14f,Iron);
                trim.Box(x,4.55f,-1.59f,.93f,.16f,.36f,i%2==0 ? Olive : Iron);
                for(int j=0;j<(i==-1 || i==3 ? 1 : 3);j++)
                {
                    float h=4.82f+.334f*j+.079f*Mathf.Sin(3.97f*i);
                    trim.Box(x,h,-1.28f,1.21f,.038f,.23f,Shade);
                    int stock=1+Mathf.Abs((i*7+j*2)%4);
                    for(int slot=0;slot<stock;slot++)
                    {
                        float span=.097f+.043f*((slot+stock)%3);
                        float height=.19f+.066f*Mathf.Cos(8*i+j*1.7f+slot);
                        float offset=(i%2==0 ? 1 : -1)*(-.458f+slot*.212f);
                        trim.Box(x+offset,h+.019f+.5f*height,-1.36f,span,height,.14f,
                            (j+slot+i)%2==0 ? Moss : 0x0bb29769u);
                    }
                }
                if(i%3==0)
                {
                    trim.Pipe(P(x,5.71f,-2.49f),P(x,6.21f,-2.49f),.031f,Iron,5);
                    m.Drum(P(x,5.73f,-2.49f),.31f,.096f,.17f,Olive,8);
                    m.Drum(P(x,5.63f,-2.49f),.304f,.304f,.063f,0xb0ffad58,8);
                }
            }
            m.Box(0,4.44f,-2.06f,16.75f,.23f,.41f,0x0ab68845);
            m.Box(0,5.91f,-1.49f,16.5f,.12f,.22f,Honey);
            m.Box(0,5.36f,3.85f,16.8f,1.29f,.11f,Glass);
            // The amber returns meet the glass on the actual roof rake.
            // Keep the end panels closed and the ten working bays clear.
            Vector3 Pane(int i,float t) => P(i*1.445f*(1-.077f*t),4.23f+2*t,-3.9f+.56f*t);
            for(int i=-6;i<=6;i++)
            {
                float x=i*1.445f;
                m.Beam(P(x,4.23f,-3.9f),P(x*.923f,6.23f,-3.34f),.118f,.171f,Iron);
                trim.Box(x*.96f,5.28f,3.94f,.086f,1.56f,.15f,Shade);
                if(i==6) continue;
                float h=i==-6 || i==5 ? .849f : .235f;
                m.Quad(Pane(i,0),Pane(i,h),Pane(i+1,h),Pane(i+1,0),i%3==0 ? 0x0c87542au : 0x107b4c26u);
                if(h<.849f)
                    glass.Quad(Pane(i,h),Pane(i,.849f),Pane(i+1,.849f),Pane(i+1,h),Glass);
                m.Quad(Pane(i,.849f),Pane(i,1),Pane(i+1,1),Pane(i+1,.849f),0x2053381f);
                trim.Beam(Pane(i,.849f),Pane(i+1,.849f),.057f,.054f,Seal);
                trim.Beam(Pane(i,.236f),Pane(i+1,.236f),.066f,.074f,Shade);
                if(i%3==0) trim.Beam(Pane(i,.24f),Pane(i+1,.849f),.049f,.046f,Shade);
            }
            void Counter(float x,float width,float h)
            {
                m.Box(x,h,-2.97f,width,.116f,.62f,0x01887648);
                foreach(int s in new[]{-1,1})
                    trim.Box(x+s*(width*.5f-.153f),(h+4.305f)*.5f,-2.93f,.135f,h-4.305f,.44f,Iron);
            }
            Counter(-5.66f,2.88f,5.02f);
            Counter(-1.47f,3.93f,5.168f);
            Counter(3.85f,5.64f,4.97f);
            foreach(float x in new[]{-6.31f,-2.78f,2.47f,5.52f})
            {
                float h=x<-4 ? 5.02f : x<0 ? 5.168f : 4.97f;
                trim.Box(x,h+.204f,-3.07f,.47f,.298f,.11f,Seal);
                trim.Box(x,h+.204f,-3.14f,.38f,.19f,.05f,x<0 ? 0x10486355u : 0x0e674526u);
                trim.Box(x+.51f,h+.126f,-3.01f,.39f,.134f,.289f,Metal);
            }
            RidgeWaterfront.Attendant(trim,P(-5.82f,4.305f,-2.12f),false,true,-2.59f);
            RidgeWaterfront.Attendant(trim,P(-4.94f,4.305f,-2.36f),false,false,1.17f);
            var bar=P(-1.08f,5.407f,-2.77f);
            RidgeWaterfront.Resident(trim,P(-1.08f,4.305f,-2.164f),false,false,Mathf.PI,bar);
            trim.Pipe(bar-Vector3.right*.39f,bar+Vector3.right*.39f,.019f,Brass);
            foreach(float dx in new[]{-.36f,.36f})
                trim.Box(bar.x+dx,5.31f,bar.z,.071f,.201f,.069f,Iron);
            RidgeWaterfront.Attendant(trim,P(-.16f,4.305f,-2.22f),false,false,1.65f);
            RidgeWaterfront.Attendant(trim,P(1.69f,4.305f,-2.13f),false,true,3.31f);
            RidgeWaterfront.Attendant(trim,P(4.79f,4.305f,-2.12f),false,false,2.37f);
            for(int s=-1;s<=1;s+=2)
            {
                m.Beam(P(s*8.67f,4.22f,-3.89f),P(s*8,6.17f,-3.32f),.317f,.279f,Moss);
                m.Beam(P(s*8.67f,4.22f,3.83f),P(s*8,6.17f,3.32f),.28f,.25f,Moss);
                for(int i=0;i<4;i++)
                {
                    float z=-3.9f+1.95f*i;
                    Vector3 A(float v) => P(s*8.67f,4.24f,v);
                    Vector3 B(float v) => P(s*8,6.175f,v*.855f);
                    if(s>0) m.Quad(A(z),B(z),B(z+1.95f),A(z+1.95f),i==0 ? 0x0e794825u : Olive);
                    else m.Quad(A(z+1.95f),B(z+1.95f),B(z),A(z),i==0 ? 0x0e794825u : Olive);
                    if(i==0) trim.Beam(A(z+.89f),B(z+.89f),.078f,.095f,Iron);
                    trim.Beam(A(z),B(z),.135f,.141f,Iron);
                }
            }
            var a=P(8.19f,6.11f,3.48f);
            var b=P(6.38f,7.97f,2.33f);
            var c=Vector3.Lerp(a,b,.325f);
            var d=Vector3.Lerp(a,b,.652f);
            m.Box(0,6.14f,0,16.38f,.17f,6.97f,Iron);
            Band(m,Vector3.zero,a,c,Olive,false,new uint[]{
                Moss,0x6d6b4a,Olive,0x817e58,0x6f714e,Olive,0x656744,0x777454,Olive,0x828058,0x6d6e51,Moss});
            Band(m,Vector3.zero,c,d,Cream,false,new uint[]{
                Cream,0xc6b79b,0xcec1a8,Cream,0xd7c8a9,0xbdb197,0xcfc2a3,Cream,0xd6c59c,0xe0d1b8,0xc6baa2,Cream});
            Band(m,Vector3.zero,d,b,Moss,true,new uint[]{
                Shade,0x585d44,Moss,0x676a49,0x57593c,Moss,0x595941,0x676c50,Moss,0x606348,0x595d44,Shade});
            for(int i=-5;i<=5;i++)
            {
                float t=i*.195f;
                trim.Beam(P(a.x*t,a.y,-a.z),P(b.x*t,b.y,-b.z),.052f,.06f,Shade);
                for(int k=0;k<5;k++)
                {
                    var row=Vector3.Lerp(a,b,.127f+.19f*k);
                    var lug=P(row.x*t,row.y,-row.z);
                    trim.Pipe(lug,lug+P(0,.036f,-.057f),.029f,k%2==0 ? Metal : 0x0172583au,6);
                }
            }
            for(int i=-1;i<=1;i++)
            {
                float x=i*4.31f;
                m.Housing(P(x,8.25f,.47f),P(2.96f,.63f,2.22f),.26f,.16f,Olive);
                m.Box(x,8.21f,-.65f,2.31f,.38f,.084f,Seal);
                for(int j=0;j<3;j++) trim.Box(x,8.08f+.119f*j,-.71f,2.25f,.034f,.07f,Metal);
                // One fall from vent to eave. A stripe-only pass would lay
                // a second set of chips on the same plane above the paint.
                Runoff(trim,P(x,b.y,-b.z),P(x,a.y,-a.z),2.61f,311+i);
                for(int j=-4;j<=4;j++)
                    trim.Box(x+.26f*j,7.983f,-1.46f,.047f,.027f,1.54f+.103f*Mathf.Cos(j),Shade);
            }
            Aerial(trim,P(3,7.95f,-1.29f),3.34f);
            Aerial(trim,P(-4.73f,7.95f,-1.55f),2.73f);
            trim.Cable(P(-4.73f,8.62f,-1.55f),P(3,8.78f,-1.29f),.447f,.024f,Seal);
            trim.Pipe(P(-7.46f,0,-4.09f),P(-7.46f,4.3f,-4.09f),.084f,Iron);
            trim.Pipe(P(-7.46f,4.3f,-4.09f),P(-8.61f,4.3f,-4.09f),.084f,Iron);
        }

        // A closed ramp with mitred joints. Keep both edge rails attached
        // across the changes of direction and grade.
        // Where the ramp runs obliquely into paving, match the full lip
        // of each landing. On a hillside the two mitres also define the
        // cut line for the rock carrying the path. Water spans stay open.
        static void WalkEnds(ValleyMesh m,ValleyMesh? bank,float width,Vector3 entrance,Vector3 exit,
                             params Vector3[] points)
        {
            Vector3 Normal(int a,int b) => Vector3.Cross(Vector3.up,points[b]-points[a]).normalized;
            Vector3 prev=Normal(0,1);
            Vector3 across=entrance*(width*.5f);
            Vector3 left=points[0]-across, right=points[0]+across;
            Vector3 drop=Up(.355f);
            m.Quad(left-drop,left,right,right-drop,Plinth);
            // Thin coping above a battered face. Each joint follows the
            // actual approach and departure directions in the hillside.
            void Revet(Vector3 a,Vector3 b,Vector3 inA,Vector3 inB)
            {
                if(bank==null) return;
                Vector3 topA=a-drop+inA*.07f, topB=b-drop+inB*.07f;
                Vector3 footA=topA-inA*.28f, footB=topB-inB*.28f;
                footA.y=footB.y=-.67f;
                float Cut(Vector3 p)=>.65f+.18f*Mathf.Sin(p.x*.81f+p.z*.54f);
                Vector3 ledgeA=topA-Up(Cut(topA))-inA*.09f;
                Vector3 ledgeB=topB-Up(Cut(topB))-inB*.09f;
                bank.Quad(ledgeA,ledgeB,topB,topA,0x675f4d);
                bank.Quad(footA,footB,ledgeB,ledgeA,Stone);
            }
            for(int i=1;i<points.Length;i++)
            {
                Vector3 next=i==points.Length-1 ? prev : Normal(i,i+1);
                Vector3 side=(prev+next).normalized;
                side*=width*.5f/Mathf.Max(.55f,Vector3.Dot(side,prev));
                if(i==points.Length-1) side=exit*(width*.5f);
                Vector3 l=points[i]-side,r=points[i]+side;
                // Give each half of a turning ramp its actual slope.
                m.Triangle(left,l,r,Track);
                m.Triangle(left,r,right,Track);
                m.Quad(left-drop,right-drop,r-drop,l-drop,Plinth);
                m.Quad(left-drop,l-drop,l,left,Cast);
                m.Quad(right,r,r-drop,right-drop,Cast);
                Rail(m,left,l);
                Rail(m,right,r);
                if(bank!=null)
                {
                    Revet(left,l,across.normalized,side.normalized);
                    Revet(r,right,-side.normalized,-across.normalized);
                }
                else if(i<points.Length-1)
                    m.Pipe(P(points[i].x,ValleyFall.Water-4.3f,points[i].z),points[i]-Up(.21f),.59f,Plinth,8);
                left=l; right=r; prev=next; across=side;
            }
            m.Quad(right-drop,right,left,left-drop,Plinth);
        }

        void Yard()
        {
            var m=new ValleyMesh();
            var fine=new ValleyMesh();
            var root=Child(transform,"CW-W01 | through shed");
            root.localPosition=ShedOrigin;
            root.localRotation=ShedBearing;
            // A loading apron set into the rock. Leave the last four bays
            // over the river on open piers where the shoreline bends inland.
            m.Housing(P(-31.52f,1.88f,94),P(28.67f,5.94f,13.28f),.6f,.11f,Plinth);
            m.Housing(P(-29,4.86f,94),P(33.77f,.48f,13.64f),.51f,.089f,Track);
            for(int i=0;i<4;i++)
            {
                float z=87.98f+i*3.98f;
                m.Box(-17.37f,4.49f,z,9.52f,.45f,.57f,Sill);
                m.Pipe(P(-13.61f,ValleyFall.Water-4.3f,z),P(-13.61f,4.41f,z),.75f,Plinth,8,.71f);
                m.Beam(P(-13.61f,1.1f,z),P(-17.67f,4.4f,z),.51f,.53f,Cast);
            }
            // 32 m through shed. Wide portals admit the Stepvan between
            // racks. The gantry travels below a ridge of clerestory glass.
            for(int i=0;i<=8;i++)
            {
                float x=-45.1f+4*i;
                foreach(int side in new[]{-1,1})
                {
                    float z=94+side*5.52f;
                    m.Box(x,8.81f,z,.24f,7.47f,.32f,Iron);
                    m.Box(x,5.71f,z,.52f,1.22f,.59f,Sill);
                    m.Beam(P(x,12.43f,z),P(x,14.09f,94),.19f,.25f,Iron);
                    fine.Beam(P(x,10.74f,z),P(x,12.75f,z-side*2.12f),.14f,.15f,Metal);
                    if(i==8) continue;
                    uint roof=i==2 || i==6 ? Glass : (i%3==0 ? Olive : Moss);
                    m.Beam(P(x+2,12.33f,z+side*.39f),P(x+2,14.12f,94),3.95f,.182f,roof);
                    if(side<0) Runoff(fine,P(x+2,14.216f,94),P(x+2,12.426f,z-.39f),3.83f,812+i);
                    if(i==2 || i==6) for(int j=1;j<=3;j++)
                        fine.Beam(P(x+j,12.44f,z+side*.39f),P(x+j,14.23f,94),.062f,.086f,Metal);
                    if(i<3 || (side==1 && i<5))
                    {
                        m.Box(x+2,8.76f,z,3.8f,7.29f,.18f,Moss);
                        m.Box(x+2,11.11f,z-.13f,3.69f,1.72f,.13f,i%3==0 ? 0x0c704727u : 0x08685035u);
                        m.Box(x+2,9.82f,z-.14f,3.72f,.51f,.13f,Cream);
                        for(int j=0;j<=3;j++)
                            fine.Box(x+.23f+j*1.18f,11.13f,z-.23f,.088f,1.74f,.079f,Iron);
                        fine.Box(x+2,11.46f,z-.23f,3.8f,.059f,.082f,Metal);
                    }
                    else if(side==1)
                    {
                        // Let the bend show through the last three bays.
                        // The crane runway still bears on the outer frame.
                        m.Box(x+2,11.99f,z,3.81f,.64f,.21f,Shade);
                        m.Beam(P(x,7.08f,z),P(x+4,11.76f,z),.14f,.19f,Iron);
                        m.Beam(P(x+4,7.08f,z),P(x,11.76f,z),.098f,.15f,Metal);
                        Rail(fine,P(x,5.1f,z),P(x+4,5.1f,z));
                    }
                    else if(i==3 || i==7)
                        m.Beam(P(x,5.64f,z),P(x+4,11.99f,z),.12f,.14f,Metal);
                }
                m.Box(x,12.29f,94,.22f,.23f,11.22f,Iron);
                if(i%2==0) m.Box(x,12.11f,93,.24f,.092f,1.84f,Lamp);
            }
            m.Box(-29.1f,13.82f,94,32.22f,1.32f,2.11f,Olive);
            m.Box(-29.1f,14.58f,94,32.49f,.24f,2.47f,Metal);
            for(int i=0;i<15;i++)
            {
                float x=-44+i*2.13f;
                m.Box(x,13.99f,92.91f,1.99f,.59f,.09f,i%4==1 ? 0x118d542bu : 0x0b574734u);
                fine.Box(x+.42f,13.99f,92.82f,.078f,.59f,.092f,Shade);
            }
            foreach(int side in new[]{-1,1}) m.Box(-29.1f,11.29f,94+side*5.24f,32,.36f,.31f,Ochre);
            Gantry(m,fine);
            for(int i=0;i<2;i++)
            {
                Vector3 coil=P(-16.4f-5.7f*i,6.67f,90.57f);
                m.Pipe(coil-Vector3.forward,coil+Vector3.forward,1.45f,Metal,16);
                m.Pipe(coil-Vector3.forward*1.06f,coil+Vector3.forward*1.06f,1.08f,Iron,16);
                m.Box(coil.x,5.33f,coil.z,3.17f,.46f,2.41f,Ochre);
            }
            // Broken bands and a sunken rack below the gantry. Leave the
            // centre clear for the paired rails through the open end.
            foreach(int s in new[]{-1,1})
            {
                m.Box(-29.12f,5.125f,94.19f+s*.76f,33.38f,.065f,.118f,Metal);
                m.Box(-13.18f,11.49f,94+s*2.69f,.295f,.34f,5.24f,Ochre);
                m.Beam(P(-13.18f,9.41f,94+s*5.51f),P(-13.18f,11.49f,94+s*3.5f),.15f,.21f,Iron);
                for(int k=0;k<4;k++)
                    fine.Box(-12.99f,11.47f,94+s*(1.47f+.52f*k),.132f,.32f,.22f,Iron);
            }
            for(int i=0;i<5;i++)
            {
                float x=-19.11f-3.11f*i;
                m.Box(x,5.84f,97.84f,2.85f,1.37f,1.81f,i%2==0 ? Olive : Shade);
                m.Box(x,6.47f,97.84f,2.9f,.21f,1.91f,Cream);
                m.Box(x,8.92f,98.74f,.268f,2.31f,.37f,Iron);
                m.Box(x,9.26f,98.54f,.17f,.48f,.13f,Lamp);
            }
            Rail(fine,P(-14,5.1f,87.37f),P(-26.41f,5.1f,87.37f));
            Rail(fine,P(-12.41f,5.1f,96.31f),P(-12.41f,5.1f,100));
            RidgeWaterfront.Attendant(fine,P(-18.16f,5.1f,87.98f),false,false,-.73f);
            RidgeWaterfront.Attendant(fine,P(-12.86f,5.1f,96.77f),false,true,1.75f);
            m.Box(-12.83f,5.56f,94.19f,.39f,.91f,2.87f,Shade);
            m.Box(-12.83f,6.02f,94.19f,.48f,.19f,2.98f,Ochre);
            var truck=Child(root,"CW-U04 | loading apron");
            truck.localPosition=P(-30.36f,5.1f,90.66f);
            truck.localRotation=Quaternion.Euler(0,-90,0);
            var dray=new ValleyMesh();
            Dray(dray,Vector3.zero);
            Batch(truck,"CW-U04 | skip and cab",dray,works,.042f);
            Batch(root,"Yard | open loading bays",m,works);
            Batch(root,"Yard | lifting tackle",fine,works,.182f);
            var path=new ValleyMesh();
            // Roll Office pavers end at local x=9.0685. The upper edge of
            // the shed apron is at x=-12.204 after its 89 mm chamfer.
            WalkEnds(path,null,2.63f,OfficeBearing*Vector3.back,ShedBearing*Vector3.forward,
                 Front(9.0685f,-7.44f),P(-15.09f,3.49f,80.58f),
                 P(-15.96f,4.53f,83.56f),P(-16.59f,4.53f,84.79f),
                 YardPoint(-12.204f,90.69f));
            RidgeWaterfront.Attendant(path,P(-16.06f,4.53f,84.16f),false,false,.69f);
            Batch(transform,"Yard | river stair",path,works);
        }

        // A ring casting in its cradle, transverse to the open end. The
        // hoist tackles reach two separate lifting eyes on the upper rim.
        static void Gantry(ValleyMesh m,ValleyMesh fine)
        {
            var center=P(-15.86f,7.42f,95.31f);
            var axis=P(.58f,0,-.815f).normalized;
            var side=Vector3.Cross(axis,Vector3.up);
            Vector3 Rim(int i,float r,float offset)
            {
                float turn=i*(2*Mathf.PI/28);
                return center+r*(side*Mathf.Cos(turn)+Up(Mathf.Sin(turn)))+axis*offset;
            }
            m.Box(center.x,10.92f,94,.61f,.47f,10.59f,Ochre);
            m.Box(center.x,10.49f,center.z,.79f,.49f,1.41f,Iron);
            m.Beam(center+Up(2.72f)-side*1.08f,center+Up(2.72f)+side*1.08f,.21f,.26f,Brass);
            for(int i=0;i<28;i++)
            {
                m.Quad(Rim(i,1.79f,.54f),Rim(i+1,1.79f,.54f),Rim(i+1,1.79f,-.54f),Rim(i,1.79f,-.54f),
                       i%4==1 ? Iron : Metal);
                m.Quad(Rim(i,1.43f,-.54f),Rim(i+1,1.43f,-.54f),Rim(i+1,1.43f,.54f),Rim(i,1.43f,.54f),Shade);
                foreach(int s in new[]{-1,1})
                {
                    int k=s>0 ? i : i+1;
                    m.Quad(Rim(k,1.43f,s*.54f),Rim(k+s,1.43f,s*.54f),
                           Rim(k+s,1.79f,s*.54f),Rim(k,1.79f,s*.54f),i%3==0 ? Moss : Metal);
                    fine.Pipe(Rim(i,1.61f,s*.54f),Rim(i,1.61f,s*.615f),.069f,Seal,6);
                }
                if(i%2==0) fine.Beam(Rim(i,1.81f,-.56f),Rim(i,1.81f,.56f),.086f,.086f,Brass);
            }
            foreach(int s in new[]{-1,1})
            {
                var ear=center+side*(s*.78f);
                m.Pipe(ear+Up(1.56f),ear+Up(2.79f),.059f,Iron,6);
                m.Pipe(ear+Up(1.55f)-axis*.64f,ear+Up(1.55f)+axis*.64f,.12f,Ochre,8);
                Vector3 shoe=ear-Up(1.95f);
                m.Beam(shoe-axis*.87f,shoe+axis*.87f,.52f,.74f,Ochre);
                m.Box(center.x,10.54f,94+3.07f*s,.67f,1.08f,.48f,Shade);
                m.Box(center.x,9.99f,94+3.07f*s,.51f,.081f,.33f,Lamp);
                m.Box(center.x+.345f,10.13f,94+3.07f*s,.061f,.14f,.26f,Amber);
            }
            m.Beam(center-side*1.39f-Up(2.11f),center+side*1.39f-Up(2.11f),1.06f,.42f,Iron);
        }

        // Split stone faces step back at bedding planes. Planting follows
        // those breaks rather than a uniform ribbon above the waterline.
        static void Outcrop(ValleyMesh rock,ValleyMesh growth,Vector3 lip,float depth,float radius,int seed)
        {
            const int faces=7;
            Vector3 Edge(int k,int layer)
            {
                k%=faces;
                float angle=k*2*Mathf.PI/faces+seed*.576f;
                float r=(layer==0 ? .71f : (layer==1 ? 1 : 1.18f))*(.93f+.17f*Mathf.Sin(seed+k*17));
                float y=layer==0 ? -.16f*Mathf.Abs(Mathf.Cos(angle*3)) :
                    (layer==1 ? -depth*(.18f+.1f*Mathf.Cos(angle)) : -depth);
                return lip+ValleyMesh.Radial(angle)*(radius*r)+P(layer*.09f,y,0);
            }
            uint color=seed%3==0 ? 0x948a76u : (seed%3==1 ? 0x81796cu : 0x726e62u);
            for(int j=0;j<faces;j++)
            {
                rock.Triangle(lip,Edge(j+1,0),Edge(j,0),color);
                for(int k=0;k<2;k++)
                    rock.Quad(Edge(j,k),Edge(j+1,k),Edge(j+1,k+1),Edge(j,k+1),k==0 ? color : 0x766f61u);
            }
            if(seed%3==0) return;
            RidgeGrove.Crown(growth,lip-Up(.043f),radius*.74f,seed);
            for(int j=0;j<9;j++)
            {
                var dir=ValleyMesh.Radial(seed+j*2.4f);
                var foot=lip+dir*(radius*.37f)-Up(.12f);
                float rise=.28f+.13f*Mathf.Cos(seed+j*4.31f);
                growth.Blade(foot,foot+Up(rise*.81f)+dir*.081f,Vector3.Cross(dir,Vector3.up)*.041f,
                    foot+dir*.221f+Up(rise),0x494726,j%3==0 ? 0xc4ac46u : 0x90853cu,.25f);
            }
        }

        void Mill()
        {
            var m=new ValleyMesh();
            var slope=new ValleyMesh();
            var growth=new ValleyMesh();
            // Quarry face and lower haulage shelf. The breast runs back
            // under the inclined office, exposing the stone between lifts.
            for(int i=0;i<19;i++)
            {
                float z=60+1.17f*i;
                float x=ValleyTerrain.RiverX(-10,z)+.4f*Mathf.Sin(i*1.57f);
                float h=1.38f+1.27f*Mathf.Sin(.36f*i);
                Outcrop(slope,growth,P(x-.71f,.16f+.32f*Mathf.Sin(i*1.7f),z),5.71f,1.36f+.16f*Mathf.Sin(i),17+i);
                Outcrop(slope,growth,P(x+.21f,-2.91f+.59f*Mathf.Sin(i*.71f),z+.38f),2.55f,1.63f,39+i);
                if(i<13 && (i<5 || i>7))
                {
                    float along=Mathf.Lerp(-9.5f,7.87f,i/12f);
                    Vector3 lip=Front(along,-10.38f);
                    Outcrop(slope,growth,lip-Up(.39f+.12f*h),3.38f,1.21f,89+i);
                }
            }
            m.Housing(P(-14.21f,-.81f,65.87f),P(3.98f,3.34f,3.54f),.36f,.09f,Plinth);
            m.Housing(P(-14.21f,.93f,65.87f),P(4.05f,.18f,3.62f),.36f,.036f,Track);
            Rail(m,P(-15.36f,1.02f,64.18f),P(-12.62f,1.02f,64.18f));
            Rail(m,P(-12.62f,1.02f,64.18f),P(-12.63f,1.02f,67.644f));
            // The mill sits on the tidal shelf, one storey below the
            // freight court. Keep the flues full height, clear of the train.
            const float deck=-2.72f, service=1.02f;
            const float axis=-7.16f;
            // A continuous stepped cut follows the exact fall between the
            // two landings. Its two returns bear on the sloping soffit.
            const float headZ=72.56f, toeZ=78.92f;
            const int risers=21;
            float dropPerStep=(service-deck)/risers;
            Vector3 half=Vector3.right*.86f;
            Vector3 upper=P(axis,service,headZ), lower=P(axis,deck,toeZ);
            // At the fork, stay level for the service door or descend to
            // the flues. Keep both routes open through the landing rails.
            const float forkZ=69.66f, branchX=-10.41f;
            Vector3 fork=P(branchX,service,forkZ);
            WalkEnds(m,null,1.72f,Vector3.right,Vector3.right,
                 P(-13.49f,service,67.644f),fork);
            m.Box((branchX+axis)*.5f,service-.1775f,(forkZ+headZ)*.5f,
                  axis-branchX+1.72f,.355f,headZ-forkZ,Track);
            m.Pipe(P(branchX,ValleyFall.Water-4.3f,forkZ),fork-Up(.21f),.59f,Plinth,8);
            Rail(m,fork+half,P(axis+.86f,service,forkZ));
            Rail(m,P(axis+.86f,service,forkZ),upper+half);
            Rail(m,fork-half,P(branchX-.86f,service,headZ));
            Rail(m,P(branchX+.86f,service,headZ),upper-half);
            WalkEnds(m,null,1.72f,Vector3.right,Vector3.right,
                 P(branchX,service,headZ),P(branchX,service,76),P(branchX,service,79.58f));
            Vector3 a0=upper;
            for(int j=1;j<=risers;j++)
            {
                Vector3 b0=P(axis,Mathf.Lerp(service,deck,j/(float)risers),a0.z);
                m.Quad(b0-half,a0-half,a0+half,b0+half,Cast);
                if(j==risers) break;
                Vector3 tread=P(axis,b0.y,Mathf.Lerp(headZ,toeZ,j/(risers-1f)));
                m.Quad(b0-half,tread-half,tread+half,b0+half,Track);
                Vector3 low=b0-Up(.292f);
                Vector3 next=tread-Up(dropPerStep+.292f);
                m.Quad(low-half,next-half,tread-half,b0-half,Sill);
                m.Quad(b0+half,tread+half,next+half,low+half,Sill);
                m.Quad(low-half,low+half,next+half,next-half,Plinth);
                a0=tread;
            }
            Rail(m,upper-half,lower-half,dropPerStep);
            Rail(m,upper+half,lower+half,dropPerStep);
            WalkEnds(m,null,1.72f,Vector3.right,Vector3.right,lower,P(axis,deck,81.193f));
            // Both stair bearings run into the existing riverbed.
            m.Beam(P(axis,ValleyFall.Water-4.3f,headZ),upper-Up(.19f),1.48f,.56f,Plinth);
            m.Beam(P(axis,ValleyFall.Water-4.3f,toeZ),lower-Up(.19f),1.48f,.56f,Plinth);
            // Open the tide beneath the flues. Only their footings and
            // service chamber carry the little quay down to the water.
            Vector3 Bay(float x,float y,float z) => P(axis+x,deck+y,z);
            const float chamber=axis-2.82f;
            float bed=ValleyFall.Water-4.3f;
            // The two headers enter the plinth below the service floor.
            // Its front face bears the last span of the level footway.
            m.Housing(P(chamber,(service+bed-.1f)*.5f,82.17f),
                      P(3.61f,service-bed-.1f,5.72f),.31f,.079f,Plinth);
            m.Housing(Bay(-.43f,-.155f,85.07f),P(9.67f,.31f,7.89f),.67f,.068f,Track);
            Rail(m,Bay(4.13f,0,82.17f),Bay(4.13f,0,88.07f));
            Rail(m,Bay(4.13f,0,82.17f),Bay(.86f,0,81.193f));
            Rail(m,Bay(4.13f,0,88.07f),Bay(-4.44f,0,88.67f));
            m.Beam(Bay(3.5f,-.405f,82.31f),Bay(3.5f,-.405f,88.35f),.48f,.39f,Iron);
            m.Beam(Bay(2.6f,-2.065f,86.89f),Bay(3.5f,-.405f,82.31f),.43f,.49f,Metal);
            // Steps connect the opening in the concourse rail to the turn.
            Vector3 start=Front(-.975f,-10.95f);
            Vector3 outwards=OfficeBearing*Vector3.back;
            // Thirteenth tread is the landing itself at 1.02 m.
            for(int j=0;j<12;j++)
            {
                float drop=(j+1)*2.18f/13;
                Vector3 p=start+outwards*(.159f+j*.318f);
                m.Prism(p-Up((drop+3.33f)*.5f),P(2.32f,3.33f-drop,.324f),Cast,OfficeBearing);
                m.Beam(p+OfficeBearing*Vector3.left*1.09f-Up(drop-.012f),
                       p+OfficeBearing*Vector3.right*1.09f-Up(drop-.012f),.045f,.025f,Brass);
            }
            foreach(int s in new[]{-1,1})
            {
                Vector3 a=start+OfficeBearing*Vector3.right*(1.13f*s);
                Rail(m,a,a+outwards*4.13f-Up(2.18f),2.18f/13);
                Vector3 foot=Bay(1.43f+s*1.16f,0,85.75f+s*1.11f);
                m.Drum(foot-Up(4.91f),1.72f,1.36f,9.48f,Plinth,12);
                // Two flues, bone service bands, cap vents and inspection decks.
                m.Drum(foot+Up(.48f),1.06f,.89f,.96f,Plinth,14);
                float radius=.84f;
                float height=0;
                void Flue(float rise,float top,uint paint)
                {
                    m.Drum(foot+Up(height+rise*.5f),radius,top,rise,paint,14);
                    radius=top;
                    height+=rise;
                }
                Flue(2.56f,.69f,Shade);
                Flue(.54f,.67f,Cream);
                Flue(3.63f+s*.24f,.56f,Moss);
                Flue(2.11f,.51f,Cream);
                Flue(.79f,.51f,Iron);
                m.Drum(foot+Up(height+.108f),.57f,.46f,.216f,Metal,14);
                for(int j=0;j<12;j++)
                    m.Box(foot.x+.512f*Mathf.Cos(j*Mathf.PI/6),foot.y+height-.41f,
                          foot.z+.512f*Mathf.Sin(j*Mathf.PI/6),.094f,.32f,.094f,Honey);
                for(int j=1;j<7;j++)
                {
                    float r=.843f-j*.046f;
                    m.Drum(foot+Up(j*1.2f),r,r,.094f,Iron,14);
                }
                m.Pipe(foot+P(.01f,.48f,-.79f),foot+P(.01f,height,-.52f),.055f,Iron,6);
                // Keep the transfer pipes above the walk into the flue bay.
                Vector3 elbow=foot+P(0,2.61f,-2.07f);
                m.Pipe(foot+Up(2.61f),elbow,.25f,Metal,10);
                m.Pipe(elbow,Bay(-2.57f,2.555f,82.8f+s*.61f),.25f,Moss,10);
            }
            m.Housing(P(chamber,service+1.595f,82.17f),P(3.26f,3.55f,5.18f),.46f,.21f,Olive);
            // The threshold seats on the projecting plinth, clear of the
            // chamfer. The counter and vents occupy only the right bay.
            const float doorX=branchX-.17f, counterX=chamber+.556f;
            m.Box(doorX,service+.016f,79.43f,1.14f,.032f,.34f,Brass);
            m.Box(doorX,service+1.15f,79.554f,1.06f,2.3f,.103f,Seal);
            m.Box(doorX,service+1.12f,79.478f,.98f,2.184f,.063f,Shade);
            m.Box(doorX,service+1.605f,79.43f,.689f,.699f,.054f,Glass);
            m.Box(doorX+.35f,service+1.01f,79.384f,.162f,.055f,.136f,Brass);
            m.Box(counterX,service+1.754f,79.55f,1.21f,1.13f,.16f,Iron);
            for(int j=-1;j<=1;j++)
            {
                float x=counterX+j*.379f;
                m.Box(x,service+1.754f,79.445f,.34f,1.01f,.062f,j==0 ? Glass : 0x08674429u);
                if(j!=0)
                {
                    m.Box(x,service+2.103f,79.41f,.332f,.091f,.044f,Honey);
                    m.Box(x-.075f,service+1.485f,79.399f,.14f,.43f,.047f,Shade);
                }
                m.Box(x+.189f,service+1.754f,79.38f,.052f,1.13f,.097f,Shade);
            }
            m.Box(chamber,service+2.695f,79.55f,2.34f,.23f,.14f,Cream);
            m.Box(counterX,service+1.933f,79.36f,1.21f,.042f,.087f,Moss);
            m.Box(chamber,service+2.435f,79.36f,2.67f,.098f,.58f,Shade);
            m.Box(counterX,service+1.199f,79.38f,1.31f,.075f,.37f,Metal);
            for(int i=0;i<4;i++) m.Box(counterX,service+.351f+.19f*i,79.53f,1.16f,.085f,.18f,Metal);
            for(int i=-1;i<=1;i++) m.Box(chamber+.82f*i,service+3.389f,82.17f,.047f,.044f,4.71f,Shade);
            Outcrop(slope,growth,P(-11.89f,.61f,65.19f),5.48f,1.36f,107);
            Tree(m,growth,P(-11.88f,.56f,65.29f),2.91f,76);
            for(int j=0;j<8;j++)
            {
                float bankEdge=Mathf.Min(-10.42f,-11.62f+.42f*j+.41f*Mathf.Sin(j*1.8f));
                Vector3 edge=P(bankEdge,-.45f-.66f*Mathf.Cos(j),68.84f+j*1.67f);
                Outcrop(slope,growth,edge,5.81f,1.29f+j%3*.166f,132+j);
            }
            Batch(transform,"Mill | quarry wall",slope,rock);
            Batch(transform,"Mill | wet seam",growth,leaves,.147f);
            Batch(transform,"Mill | tidal level",m,works);
        }

        // CW-U04. Resting 5.9 m pit dray, offset driver and open high rim.
        static void Dray(ValleyMesh m,Vector3 p)
        {
            m.Housing(p+Up(1.13f),P(2.51f,.86f,5.75f),.39f,.14f,Moss);
            m.Housing(p+P(0,1.42f,-1.79f),P(3.28f,.46f,2.1f),.32f,.13f,Olive);
            m.Housing(p+P(0,.72f,-2.59f),P(3.18f,.41f,.71f),.14f,.08f,Shade);
            m.Box(p.x,p.y+1.03f,p.z-2.88f,1.09f,.48f,.13f,Seal);
            for(int i=-3;i<=3;i++) m.Box(p.x+i*.142f,p.y+1.03f,p.z-2.958f,.043f,.44f,.066f,Metal);
            foreach(int s in new[]{-1,1})
            {
                foreach(int end in new[]{-1,1})
                {
                    Vector3 wheel=p+P(s*1.3f,.725f,end*1.87f);
                    m.Pipe(wheel-Vector3.right*.35f,wheel+Vector3.right*.35f,.706f,Seal,16);
                    m.Pipe(wheel-Vector3.right*.36f,wheel+Vector3.right*.36f,.434f,Metal,12);
                    m.Pipe(wheel-Vector3.right*.375f,wheel+Vector3.right*.375f,.331f,Iron,12);
                    m.Pipe(wheel-Vector3.right*.386f,wheel+Vector3.right*.386f,.185f,Olive,8);
                    for(int j=0;j<16;j++)
                    {
                        Quaternion turn=Quaternion.Euler(j*22.5f,0,0);
                        m.Prism(wheel+turn*Up(.688f),P(.71f,.074f,.143f),0x01323533,turn);
                    }
                }
                m.Beam(p+P(s*1.32f,1.54f,.87f),p+P(s*1.5f,2.52f,.87f),3.91f,.15f,Olive);
                m.Box(p.x+s*1.49f,p.y+2.51f,p.z+.87f,.23f,.21f,4.1f,Cream);
                m.Box(p.x,p.y+2,p.z+.87f+1.93f*s,2.91f,1, .18f,Moss);
                m.Box(p.x,p.y+2.51f,p.z+.87f+1.93f*s,2.93f,.21f,.24f,Cream);
                for(int j=-1;j<=2;j++) m.Beam(p+P(s*1.38f,1.54f,j+.33f),p+P(s*1.56f,2.46f,j+.33f),.104f,.11f,Shade);
                m.Housing(p+P(s*.96f,1.11f,-2.81f),P(.78f,.66f,.31f),.056f,.045f,Iron);
                m.Box(p.x+s*.96f,p.y+1.16f,p.z-2.96f,.39f,.264f,.067f,Lamp);
                for(int j=-1;j<=1;j++)
                    m.Box(p.x+s*.96f+j*.117f,p.y+1.16f,p.z-3,.025f,.31f,.041f,Seal);
                m.Pipe(p+P(s*1.34f,.609f,-2.93f),p+P(s*1.34f,.889f,-2.93f),.077f,Brass);
            }
            m.Box(p.x,p.y+1.57f,p.z+.87f,2.84f,.084f,3.72f,Seal);
            for(int j=0;j<11;j++)
                m.Housing(p+P((j%3-1)*.78f,1.75f+(j%4)*.055f,-.44f+.83f*(j/3)),
                          P(.98f,.63f,1.12f),.31f,.25f,j%2==0 ? Iron : 0x015e6059u,j*17);
            Vector3 cab=p+P(.54f,0,-1.91f);
            Band(m,cab,P(.89f,1.61f,.95f),P(.75f,2.55f,.66f),0x1264462c);
            for(int s=-1;s<=1;s+=2)
            {
                m.Beam(cab+P(s*.89f,1.59f,-.95f),cab+P(s*.75f,2.61f,-.66f),.129f,.097f,Shade);
                m.Beam(cab+P(s*.89f,1.59f,.95f),cab+P(s*.75f,2.61f,.66f),.115f,.092f,Moss);
                m.Box(cab.x+s*.89f,cab.y+1.71f,cab.z,.087f,.159f,1.84f,Cream);
            }
            m.Box(cab.x,cab.y+1.74f,cab.z-.935f,1.8f,.136f,.106f,Moss);
            m.Box(cab.x,cab.y+2.47f,cab.z-.714f,1.49f,.136f,.104f,Seal);
            m.Housing(p+P(-.96f,1.79f,-1.86f),P(1.1f,.66f,1.68f),.12f,.08f,Moss);
            for(int j=0;j<6;j++) m.Box(p.x-.96f,p.y+2.14f,p.z-2.48f+j*.21f,.77f,.043f,.101f,Iron);
            m.Box(p.x-.96f,p.y+1.84f,p.z-2.72f,.83f,.164f,.054f,Cream);
            m.Housing(cab+Up(2.65f),P(1.65f,.22f,1.45f),.12f,.07f,Olive);
            m.Box(cab.x,cab.y+2.755f,cab.z-.47f,.45f,.096f,.17f,Amber);
            m.Beam(cab+P(-.19f,1.74f,-.93f),cab+P(-.19f,2.52f,-.699f),.054f,.077f,Iron);
            m.Beam(cab+P(.21f,1.75f,-.95f),cab+P(.531f,2.21f,-.805f),.037f,.061f,Seal);
        }

        static void Bed(ValleyMesh m,ValleyMesh leaves,Vector3 p,float r,float height,int seed)
        {
            m.Drum(p+Up(.135f),r*.864f,r,.27f,Plinth,10);
            m.Drum(p+Up(.298f),r*1.02f,r*1.02f,.06f,Cast,10);
            m.Drum(p+Up(.338f),r*.915f,r*.915f,.035f,0x013c3c26,10);
            for(int j=0;j<5;j++)
            {
                Vector3 root=p+ValleyMesh.Radial(1.257f*j+seed)*(r*.64f)+Up(.34f);
                RidgeGrove.Crown(leaves,root,.53f*r,j+seed*3);
            }
            if(height>1) Tree(m,leaves,p+Up(.31f),height,seed);
        }

        static void Bush(ValleyMesh crown,Vector3 p,float radius,int seed)
        {
            RidgeGrove.Crown(crown,p,radius,seed);
        }

        static void Tree(ValleyMesh trunk,ValleyMesh crown,Vector3 root,float h,int seed)
        {
            Vector3 fork=root+P(.26f,h*.46f,.17f);
            RidgeGrove.Limb(trunk,root-Up(.31f),fork,h*.029f,.69f,seed);
            for(int j=0;j<5;j++)
            {
                Vector3 end=fork+(ValleyMesh.Radial(seed+j*2.39f)*(.38f-.05f*(j%3))+Up(.17f+j*.058f))*h;
                RidgeGrove.Limb(trunk,fork,end,h*.014f,.36f,seed*31+j);
                RidgeGrove.Crown(crown,end,h*.22f,seed*31+j);
            }
        }

        void HighStreet()
        {
            var m=new ValleyMesh();
            var garden=new ValleyMesh();
            var bluff=new ValleyMesh();
            // Meet the chamfered tops of the two terraces. Both gates on
            // the low bench have separate openings on its eastern edge.
            WalkEnds(m,bluff,2.59f,OfficeBearing*Vector3.forward,Vector3.forward,
                Front(-12.83f,-7.02f),P(-34,4.27f,61.82f),P(-40,5.38f,65.44f),
                P(-43.15f,6.61f,71.11f),P(-41.46f,7.32f,76.16f),P(-44.97f,9.12f,81.5f),
                P(-49.76f,10.2f,83.08f));
            // The three figures stand on level sections between pitches.
            WalkEnds(m,bluff,2.76f,Vector3.right,Vector3.right,
                P(-53,10.2f,102.205f),P(-53.67f,11.55f,104.38f),
                P(-54.06f,11.55f,105.68f),P(-55.36f,13.37f,109.7f),
                P(-53.31f,14.88f,112.7f),P(-51.74f,16.4f,115.435f));
            // Follow the first terrace edge between the glazed tunnels
            // and the uphill walk. Several gaps expose the courses below.
            WalkEnds(m,bluff,2.2f,Vector3.back,Vector3.forward,
                P(-49.76f,10.2f,86.27f),P(-48.31f,10.5f,88.91f),P(-48.51f,10.5f,91),
                P(-48.87f,10.89f,94.77f),P(-49.76f,10.2f,99.65f));
            RidgeWaterfront.Attendant(m,P(-48.47f,10.5f,90.31f),false,false,2.78f);
            RidgeWaterfront.Attendant(m,P(-47.92f,10.5f,89.85f),false,true,3.28f);
            RidgeWaterfront.Attendant(m,P(-53.81f,11.55f,105.03f),false,false,.26f);
            for(int i=0;i<14;i++)
            {
                float z=83.66f+i*1.31f;
                Vector3 crest=P(-47.96f+.91f*Mathf.Sin(i*.32f),9.56f+.31f*Mathf.Sin(i*.62f),z);
                Outcrop(bluff,garden,crest,5.78f,1.17f+.19f*Mathf.Sin(i),329+i);
                if(i%4==2) Tree(m,garden,crest-Up(.29f),3.3f+.72f*Mathf.Cos(i),72+i);
            }
            for(int i=0;i<2;i++)
            {
                float y=i==0 ? 10.2f : 16.4f;
                float x=i==0 ? -60.24f : -58.79f;
                float z=i==0 ? 91.29f : 126.35f;
                m.Housing(P(x,y-.39f,z),P(21.2f,.78f,22.07f),1.36f,.12f,Cast);
                bluff.Housing(P(x,y*.5f-1,z),P(20.99f,y+1.57f,21.86f),1.9f,.55f,Stone);
                for(int k=0;k<10;k++)
                {
                    float b=2*Mathf.PI*k/10;
                    float r=10.78f+Mathf.Sin(b*4)*.44f;
                    Vector3 p=P(x,0,z)+ValleyMesh.Radial(b)*r;
                    bluff.Housing(p+Up(y*.5f-.98f),P(6.2f,y-.93f,3.86f),.94f,.57f,
                        k%3==0 ? 0x797566u : Stone,90-Mathf.Rad2Deg*b);
                    Bush(garden,p+Up(y-.23f),1.27f,k+i*3);
                }
                for(int k=0;k<5;k++)
                    Tree(m,garden,P(x-8.84f+k*3.66f,y,z+8.36f+.61f*Mathf.Sin(k)),4.6f+k%3,i*7+k);
            }
            // Two unheated tunnels. Ribbed, cool sky panels contrast
            // with the upland station's occupied amber gallery.
            for(int j=0;j<2;j++)
            {
                float x=-64+j*7.68f,z=89.6f+j*1.58f;
                Vector3 Rib(int k,float end) => P(x+2.94f*Mathf.Cos(k*Mathf.PI/10),
                    10.2f+3.47f*Mathf.Sin(k*Mathf.PI/10),z+end);
                for(int k=0;k<10;k++)
                {
                    m.Quad(Rib(k,-6),Rib(k+1,-6),Rib(k+1,6),Rib(k,6),k%3==1 ? 0x8f9c9eu : 0x6b7a78u);
                    m.Triangle(P(x,10.2f,z-6),Rib(k+1,-6),Rib(k,-6),Glass);
                    m.Triangle(P(x,10.2f,z+6),Rib(k,6),Rib(k+1,6),Glass);
                    for(int b=-6;b<=6;b+=2) m.Beam(Rib(k,b),Rib(k+1,b),.083f,.09f,Cream);
                }
            }
            var post=P(-58.7f,16.4f,126);
            m.Housing(post+Up(2.09f),P(14.72f,4.28f,9.46f),.83f,.31f,Moss);
            m.Box(post.x,19.26f,121.16f,13.11f,1.85f,.41f,Shade);
            for(int j=-5;j<=5;j++)
            {
                float x=post.x+j*1.17f;
                bool warm=j==-4 || j==-3 || j==1 || j==2;
                m.Box(x,19.23f,120.91f,1.08f,1.54f,.14f,warm ? 0x18693720u : Glass);
                m.Box(x,19.57f,120.81f,1.14f,.091f,.14f,Iron);
                m.Box(x+.47f,19.26f,120.76f,.113f,1.98f,.14f,Iron);
                if(!warm) continue;
                m.Box(x,19.78f,120.8f,.89f,.19f,.13f,Amber);
                m.Box(x-.19f,18.93f,120.77f,.37f,.57f,.13f,Shade);
                m.Box(x,18.62f,120.62f,1.13f,.16f,.18f,Iron);
            }
            Band(m,post,P(7.47f,4.01f,4.83f),P(6.86f,4.84f,4.04f),Cream);
            Band(m,post,P(6.86f,4.84f,4.04f),P(6.14f,5.63f,3.49f),Olive,true);
            Aerial(m,post+P(-3.36f,5.63f,.71f),5.62f);
            m.Box(-57,17.88f,121.21f,2.68f,2.96f,.36f,Seal);
            Rail(m,P(-66,16.4f,115.73f),P(-54,16.4f,115.73f));
            Tree(m,garden,P(-63.73f,16.4f,117.93f),4.69f,63);
            Tree(m,garden,P(-49.26f,16.4f,118.13f),3.82f,57);
            // Two low growing beds continue the upper bench past the
            // gatehouse. Keep them below the signal aerials and spires.
            for(int i=0;i<2;i++)
            {
                float z=125.74f+3.94f*i, y=16.11f+.41f*i;
                bluff.Housing(P(-43.35f,y-1.07f,z),P(9.81f,2.14f,3.43f),.88f,.21f,0x847967);
                for(int j=0;j<7;j++)
                {
                    float x=-47.17f+1.29f*j;
                    bluff.Housing(P(x,y+.061f,z-1.36f),P(1.23f,.27f,.54f),.126f,.047f,Stone);
                    if(j==3-i) continue;
                    Bush(garden,P(x,y,z-.63f+.31f*Mathf.Sin(j*3.77f)),1.29f+.18f*Mathf.Cos(j),211+i*7+j);
                    if(j==1+3*i) Tree(m,garden,P(x,y,z+.55f),3.37f+i*1.39f,386+i);
                }
            }
            for(int i=0;i<14;i++)
            {
                var crest=P(-66+i*1.14f,16.03f+.14f*Mathf.Sin(i*1.7f),115.12f);
                Outcrop(bluff,garden,crest,6.63f,1.1f+.25f*Mathf.Sin(i*2.31f),284+i);
                if(i%4==0) Bush(garden,crest+Up(.16f),1.34f,651+i);
            }
            Tree(m,garden,P(-36.75f,2.1f,72.12f),6.46f,13);
            Tree(m,garden,P(-46.4f,4.5f,91.6f),5.96f,24);
            Tree(m,garden,P(-37.1f,2.6f,79.5f),8.33f,29);
            Tree(m,garden,P(-39.1f,2.6f,72.31f),8.14f,31);
            Batch(transform,"Field gate | switchback and shelters",m,works);
            Batch(transform,"Field gate | outcropping",bluff,rock);
            Batch(transform,"Field gate | orchard",garden,leaves);
        }

        // CW-U05. Follow the water north from the back of the works,
        // remaining off the opposing shore even on the inside of the bend.
        static Vector3 Line(float t)
        {
            Vector3 Curve(float u,Vector3 a,Vector3 b,Vector3 c,Vector3 d)
            {
                float v=1-u;
                return v*v*v*a+3*v*u*(v*b+u*c)+u*u*u*d;
            }
            Vector3 near=P(-7,4.37f,125),turn=P(18,3.14f,156),far=P(7,2.86f,185);
            if(t<1) return Curve(t,P(-31,5.07f,112),P(-22,5.07f,113.5f),P(-14,4.64f,118),near);
            if(t<2) return Curve(t-1,near,P(2.1f,4.019f,134.1f),P(16.5f,3.41f,144.8f),turn);
            if(t<3) return Curve(t-2,turn,P(19.35f,2.897f,166),P(14,2.87f,177),far);
            return Curve(t-3,far,P(-1.4f,2.848f,194.6f),P(-14,2.93f,202),P(-25,2.93f,205));
        }

        void Railway()
        {
            var m=new ValleyMesh();
            var train=new ValleyMesh();
            const int Count=48;
            Vector3 Side(int i) => Vector3.Cross(Vector3.up,Line((i+.1f)/12)-Line((i-.1f)/12)).normalized;
            for(int i=0;i<=Count;i++)
            {
                Vector3 a=Line(i/12f);
                Vector3 right=Side(i);
                if(i%4==0)
                {
                    m.Pipe(P(a.x,ValleyFall.Water-4.3f,a.z),a-Up(.52f),.43f,Cast,9,.72f);
                    m.Pipe(a-Up(1.51f),a-Up(.49f),.32f,Plinth,9,2.35f);
                    m.Beam(a-right*1.41f-Up(.58f),a+right*1.41f-Up(.58f),.72f,.23f,Sill);
                    m.Drum(P(a.x,ValleyFall.Water-.09f,a.z),.89f,.66f,.71f,Plinth,10);
                }
                if(i%4==0 && i<Count)
                {
                    Vector3 mast=a+right*1.88f;
                    m.Pipe(mast-Up(.31f),mast+Up(5.26f),.057f,Iron,6);
                    m.Beam(mast+Up(4.92f),a+Up(4.92f)-right*.49f,.084f,.13f,Iron);
                    m.Beam(mast+Up(4.21f),a+Up(4.92f)+right*.47f,.067f,.072f,Metal);
                    m.Cable(a+Up(4.91f),Line((i+4)/12f)+Up(4.91f),.17f,.026f,Iron,5);
                }
                if(i==Count) break;
                Vector3 v=Line((i+1)/12f);
                Vector3 other=Side(i+1);
                m.Quad(a-right*1.91f,v-other*1.91f,v+other*1.91f,a+right*1.91f,Track);
                m.Beam(a-Up(.285f),v-Up(.285f),3.11f,.51f,Plinth);
                foreach(int s in new[]{-1,1})
                {
                    m.Beam(a+right*(1.84f*s)-Up(.11f),v+other*(1.84f*s)-Up(.11f),.23f,.36f,Sill);
                    m.Beam(a+right*(.76f*s)+Up(.06f),v+other*(.76f*s)+Up(.06f),.11f,.12f,Metal);
                    m.Beam(a+right*(1.85f*s)+Up(.6f),v+other*(1.85f*s)+Up(.6f),.052f,.061f,Metal);
                    m.Beam(a+right*(1.85f*s),a+right*(1.85f*s)+Up(.63f),.074f,.074f,Iron);
                }
            }
            // Covered sidings at both landings. The yard's loading rails
            // are a separate work spur with its own stop.
            foreach(int i in new[]{0,Count})
            {
                Vector3 p=Line(i/12f), across=Side(i);
                float yaw=Mathf.Atan2(-across.z,across.x)*Mathf.Rad2Deg;
                Vector3 end=p+Vector3.Cross(across,Vector3.up)*(i==0 ? -4.6f : 4.6f);
                m.Box(end.x,end.y-1.78f,end.z,7,3.56f,9.4f,Plinth,yaw);
                m.Box(end.x,end.y+5.42f,end.z,7.2f,.61f,9.6f,Moss,yaw);
                foreach(int s in new[]{-1,1})
                {
                    Vector3 wall=end+s*across*2.97f;
                    m.Box(wall.x,wall.y+2.54f,wall.z,.72f,5.16f,9.3f,Cast,yaw);
                    m.Beam(p+s*across*.76f+Up(.06f),end+s*across*.76f+Up(.06f),.11f,.12f,Metal);
                }
                m.Box(end.x,end.y+2.55f,end.z,5.61f,5.11f,.12f,Seal,yaw);
                m.Box(p.x,p.y+5.41f,p.z,5.62f,.17f,.15f,Cream,yaw);
            }
            // Fixed consist. Both bogie centres of each rigid car rest on
            // the track curve instead of bending the car mesh around it.
            Vector3 Car(float t,float length,bool tractor)
            {
                float span=tractor ? .094f : .127f;
                Vector3 a=Line(t-span),b=Line(t+span);
                Vector3 center=(a+b)*.5f;
                Quaternion yaw=Quaternion.LookRotation(b-a);
                void Part(float x,float y,float z,float w,float h,float d,uint color) =>
                    train.Prism(center+yaw*P(x,y,z),P(w,h,d),color,yaw);
                Part(0,.98f,0,2.82f,.81f,length,Shade);
                Part(0,2.48f,tractor ? -.28f : 0,2.64f,2.08f,length-(tractor ? 1.24f : .68f),Olive);
                Part(0,1.49f,0,2.93f,.27f,length-.36f,Cream);
                Part(0,3.66f,0,2.78f,.38f,length-.83f,Cream);
                Part(0,3.97f,0,2.17f,.25f,length-1.45f,Iron);
                foreach(int s in new[]{-1,1})
                {
                    int panes=tractor ? 3 : 8;
                    for(int j=0;j<panes;j++)
                    {
                        float z=length*.5f-1.72f-j*1.68f;
                        Part(s*1.341f,2.61f,z,.09f,1.23f,1.54f,Iron);
                        Part(s*1.39f,2.61f,z,.031f,1.03f,1.38f,j%3==2 ? Glass : 0x0e7f4322u);
                        if(j%3!=2) Part(s*1.417f,2.96f,z,.045f,.209f,1.22f,j%3==1 ? 0x89ffb955u : Amber);
                        Part(s*1.421f,2.61f,z+.25f,.046f,1.09f,.069f,Shade);
                        if(j%2==0) Part(s*1.419f,2.31f,z-.21f,.047f,.47f,.33f,Seal);
                    }
                    Vector3 axle=s>0 ? b : a;
                    train.Box(axle.x,axle.y+.4f,axle.z,2.18f,.56f,1.83f,Iron,yaw.eulerAngles.y);
                }
                Vector3 link=center+yaw*P(0,.88f,(tractor ? -1 : 1)*(length*.5f-.27f));
                if(!tractor) return link;
                train.Prism(center+yaw*P(0,2.52f,length*.5f-.51f),P(2.66f,1.85f,.33f),
                            Glass,yaw*Quaternion.Euler(-24,0,0));
                Part(0,1.43f,length*.5f,2.41f,.31f,.2f,Ochre);
                Part(0,1.04f,length*.5f,1.27f,.17f,.18f,Lamp);
                for(int j=0;j<5;j++) Part(0,2.7f,-4+j*.48f,2.76f,.16f,.23f,Iron);
                return link;
            }
            var tail=Car(1.42f,16,false);
            var head=Car(1.765f,11,true);
            train.Beam(tail,head,.42f,.35f,Seal);
            Batch(transform,"Tide viaduct",m,works);
            Batch(transform,"CW-U05 | valley train",train,works);
        }

        void Exchange()
        {
            var m=new ValleyMesh();
            // The station descends through the ring, distinct from the
            // inhabited hill profile. All towers meet the same flood sill.
            Vector3 p=P(-11.7f,2.22f,175);
            m.Housing(p-Up(2.35f),P(20.71f,4.7f,25.39f),3.28f,.24f,Plinth);
            m.Housing(p+P(5.57f,1.27f,-4.26f),P(5.9f,2.54f,15.93f),.66f,.13f,Cast);
            m.Housing(p+P(5.57f,8.06f,-4.26f),P(6.31f,.47f,16.12f),1.4f,.13f,Metal);
            m.Box(-6.12f,4.86f,170.75f,5.97f,.22f,15.98f,Track);
            m.Box(-6.12f,6.95f,175.14f,5.28f,4.12f,6.81f,Glass);
            m.Box(-6.12f,8.43f,171.66f,5.32f,.33f,.18f,Cream);
            Rail(m,P(-8.75f,4.97f,163.06f),P(-3.49f,4.97f,163.06f));
            for(int j=0;j<5;j++)
            {
                m.Box(-8.83f,7.42f,164.62f+j*3.39f,.23f,5.42f,.23f,Iron);
                m.Box(-3.42f,7.42f,164.62f+j*3.39f,.23f,5.42f,.23f,Iron);
            }
            // Lift the rim off the truss and wire silhouettes in the
            // upstream view, retaining all nine legs on the same sill.
            Vector3 hub=p+P(.77f,0,3.47f);
            const float rim=18.24f;
            m.Arc(hub+Up(rim),10.11f,11.61f,.71f,Iron,0,Mathf.PI*2,56);
            m.Arc(hub+Up(rim+.35f),10.08f,11.69f,.16f,Cream,0,Mathf.PI*2,56);
            m.Arc(hub+Up(rim-.39f),10.29f,11.54f,.12f,Shade,0,Mathf.PI*2,56);
            for(int i=0;i<9;i++)
            {
                float a=i*2*Mathf.PI/9;
                Vector3 root=hub+ValleyMesh.Radial(a)*8.16f;
                Vector3 cap=root+ValleyMesh.Radial(a)*2.51f+Up(rim);
                m.Pipe(root,cap,.38f,Metal,7,.69f);
                m.Beam(hub+Up(rim-2.13f),cap,.31f,.42f,Shade);
                m.Drum(root+Up(.8f),.65f,.47f,1.6f,Plinth,8);
                m.Pipe(Vector3.Lerp(root,cap,.86f),cap,.317f,Iron,8,.85f);
            }
            void Needle(float dx,float dz,float h,float r)
            {
                Vector3 q=hub+P(dx,0,dz);
                m.Drum(q+Up(h*.32f),r,r*.72f,h*.64f,Glass,9);
                m.Drum(q+Up(h*.765f),r*.74f,r*.43f,h*.25f,Iron,9);
                m.Pipe(q+Up(.88f*h),q+Up(h),.31f,Metal,7,.28f);
                for(int j=0;j<4;j++)
                {
                    var d=ValleyMesh.Radial(j*Mathf.PI*.5f)*r;
                    m.Beam(q+d,q+d*.47f+Up(h*.86f),.185f,.21f,Metal);
                }
            }
            Needle(0,0,31.25f,1.69f);
            Needle(-2.5f,-1.9f,24.2f,1.18f);
            Needle(5.19f,3.2f,26.48f,1.21f);
            Needle(-6.21f,1.15f,20.84f,.86f);
            Needle(2.34f,1.71f,21.73f,.91f);
            Batch(transform,"Ring station | distant spires",m,works);
        }
    }
}
