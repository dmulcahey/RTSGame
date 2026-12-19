#nullable enable
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    // Atlas 1.0 CU-W01, south bend beyond the ferry gardens. All elevations
    // are world metres. Both the ferry loop and the high walk hug this bank.
    internal sealed class RidgeEast : MonoBehaviour
    {
        const uint Ivory = 0x01eee8da, Shell = 0x01d9d7cc, Seat = 0x01919894,
            Mortar = 0x01636868, Dark = 0x142530, Bronze = 0x956940, Metal = 0x839093,
            Glass = 0x29516a, Cobalt = 0x0e47ad, Enamel = 0x132e69, Glow = 0x9fffd69b;
        const uint Pavers = 0x02958c7e, Slate = 0x027b7974, Plank = 0x01806546;
        const float Floor = .38f, Storey = 3.67f;
        readonly List<Mesh> owned = new();
        Material glazing = null!;
        Transform cabin = null!;
        float cabinDatum;

        static Vector3 V(float x, float y, float z) => new(x,y,z);
        static Vector3 Up(float height) => Vector3.up * height;
        static Vector3 R(float a) => ValleyMesh.Radial(a);

        internal static void Build(Transform basin, Material alloy, Material foliage, Material stone, RidgePlanting stands)
        {
            var district = new GameObject("Ridge | Custodian bend") {layer = basin.gameObject.layer};
            district.transform.SetParent(basin,false);
            var owner = district.AddComponent<RidgeEast>();
            Transform Draw(string name, ValleyMesh data, Material material, bool fine = false)
            {
                var part = new GameObject(name) {layer = district.layer};
                part.transform.SetParent(district.transform,false);
                stands.Add(data,part.transform,material);
                if(!data.HasFaces)
                {
                    data.PlaceChildren(part.transform,material);
                    return part.transform;
                }
                var mesh = data.Bake(name);
                owner.owned.Add(mesh);
                part.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = part.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                data.PlaceChildren(part.transform,material);
                renderer.lightProbeUsage = LightProbeUsage.Off;
                if (!fine) return part.transform;
                // These are also the pedestrians and cart wheels. Keep their
                // shadows on the quay for the whole life of the close LOD.
                renderer.shadowCastingMode = ShadowCastingMode.On;
                var lod = part.AddComponent<LODGroup>();
                lod.SetLODs(new[]{new LOD(.24f,new Renderer[]{renderer})});
                lod.RecalculateBounds();
                return part.transform;
            }

            // The dark blue service spine and the clear observation panels
            // use separate finishes. Only the latter transmit the interior.
            var frit = new ValleyMesh();
            var windows = new ValleyMesh();
            owner.glazing = new Material(Resources.Load<Material>("RiverLit")) {name="Lift | cobalt frit"};
            owner.glazing.SetColor("_BaseColor",new Color(.038f,.191f,.57f));
            owner.glazing.SetFloat("_Metallic",.36f);
            owner.glazing.SetFloat("_Smoothness",.91f);
            var square = new ValleyMesh();
            var fittings = new ValleyMesh();
            var green = new ValleyMesh();
            var rock = new ValleyMesh();
            Embankment(square,fittings,rock,green);
            Terrace(square,green,V(26.2f,Floor,-57),6.6f,4,0,fittings,glass:windows);
            var basePoint=V(17.2f,Floor,-62);
            var sill=new GameObject("Passenger lift sill") {layer = district.layer};
            sill.transform.SetParent(district.transform,false);
            sill.transform.localPosition=basePoint;
            owner.cabin=RidgeKit.Lift(sill.transform,alloy,east:true);
            owner.cabinDatum=owner.cabin.localPosition.y;
            // The resident's identity, stance and coat use the original
            // world-space anchor. Parent only the rider to the moving car.
            var rider=new ValleyMesh();
            var seat=Shaft(square,frit,windows,basePoint,4);
            RidgeWaterfront.Passenger(rider,basePoint+seat,1.17f);
            Transform passenger=Draw("Lift passenger",rider,alloy);
            passenger.SetParent(owner.cabin,false);
            passenger.localPosition=-basePoint;
            var fit=owner.cabin.localScale;
            if(!fit.Equals(Vector3.one))
            {
                // Cancel the car ratio only on the person. The seat still
                // follows the cabin floor and lateral clearance at each stop.
                passenger.localScale=RidgeKit.BeforeFit(Vector3.one,fit);
                passenger.localPosition=seat-RidgeKit.BeforeFit(basePoint+seat,fit);
            }
            owner.Update();
            Market(square,fittings,green,district.transform,alloy);
            Garden(square,fittings,green);
            Tree(square,green,V(17.86f,Floor,-51.45f),12.6f,3);
            Tree(square,green,V(10.28f,Floor+.36f,-69),6.76f,7);
            Tree(square,green,V(24.6f,Floor,-67.84f),10.63f,2);
            Draw("Steps and rock gardens",rock,stone);
            Draw("Lower market and lift",square,alloy);
            Draw("Gardens of the lower court",green,foliage);

            var circuit = new ValleyMesh();
            var stops = new ValleyMesh();
            Tramway(circuit,stops);
            Draw("Water arcade and tram",circuit,alloy);
            Draw("Tram fittings",stops,alloy,true);

            var slope = new ValleyMesh();
            var canopy = new ValleyMesh();
            Terrace(slope,canopy,V(23.9f,Floor,-89.8f),5.9f,3,1,staff:fittings,glass:windows);
            Shaft(slope,frit,windows,V(16.1f,Floor,-87),3);
            RidgeKit.Lift(district.transform,alloy,true,V(16.1f,Floor+2*Storey,-87));
            Terrace(slope,canopy,V(30.4f,Floor,-103.6f),4.55f,4,2);
            Terrace(slope,canopy,V(49.8f,6.8f,-71),5.52f,3,3);
            Terrace(slope,canopy,V(48.6f,6.8f,-92),5.98f,2,4);
            Terrace(slope,canopy,V(50.2f,6.8f,-107.6f),5.3f,3,5);
            Shaft(slope,frit,windows,V(40.7f,6.8f,-92.4f),2);
            RidgeKit.Lift(district.transform,alloy,true,V(40.7f,6.8f+Storey,-92.4f));
            Gallery(slope,canopy);
            Draw("Glazed lifts",frit,owner.glazing);
            RidgeGlass.Finish(Draw("Shop windows and lift heads",windows,RidgeGlass.Clear));
            Tree(slope,canopy,V(14.7f,Floor,-82.2f),5.9f,1);
            Tree(slope,canopy,V(29.8f,Floor,-80.2f),8.6f,9);
            Tree(slope,canopy,V(42.27f,6.8f,-79.72f),8.2f,6);
            Tree(slope,canopy,V(54.7f,6.5f,-99.9f),6,10);
            Draw("Upper terraces",slope,alloy);
            Draw("Upper canopy",canopy,foliage);
            Draw("Shop fittings and walkers",fittings,alloy,true);

            var high = new ValleyMesh();
            var glade = new ValleyMesh();
            HighLine(high,glade);
            Draw("High viaduct",high,alloy);
            Draw("Hanging gardens",glade,foliage);
            var city = new ValleyMesh();
            var ridge = new ValleyMesh();
            Skyline(city,ridge);
            Draw("Civic needles",city,alloy);
            Draw("Hill gardens",ridge,foliage);
            var works = new ValleyMesh();
            var heaps = new ValleyMesh();
            var margin = new ValleyMesh();
            Aggregate(works,heaps,margin);
            Draw("South spit | aggregate hall",works,alloy);
            Draw("South spit | graded spoil",heaps,stone);
            Draw("South spit | planted margin",margin,foliage);
        }

        void OnDestroy()
        {
            foreach (var mesh in owned) Destroy(mesh);
            if(glazing) Destroy(glazing);
        }

        void Update()
        {
            // One car between the quay, galleries and roof. Ease into each
            // storey, keep the rails, sheaves and platforms stationary.
            float stop=Mathf.PingPong(Time.time*.224f+1.12f,3);
            float landing=Mathf.Floor(stop);
            float fraction=Mathf.InverseLerp(.14f,.87f,stop-landing);
            cabin.localPosition=Up(cabinDatum+(landing+Mathf.SmoothStep(0,1,fraction))*Storey);
        }

        // Battered stone foot, recessed strip of drainage and a raised walk.
        // The inner edge meets the frontage and the public path fans out
        // where the two ends of the tram circuit return to this bank.
        static Vector3 Edge(float distance)
        {
            float x = ValleyTerrain.RiverX(10,-distance);
            float flare = Mathf.SmoothStep(0,1,Mathf.InverseLerp(56,71,distance));
            return V(x-1.36f-1.62f*flare,Floor,-distance);
        }

        static void Embankment(ValleyMesh m, ValleyMesh detail, ValleyMesh stone, ValleyMesh leaves)
        {
            Vector3 up = Up(.97f);
            // Square the short opening to the intake stair. Preserve the
            // surveyed bank on either side and meet both rails at the post.
            const float halfRail=1.91f, setback=.072f;
            Vector3 landing=V(ValleyTerrain.IntakeHead,Floor,ValleyTerrain.IntakeZ);
            Vector3 Lip(int d) => d>=54 && d<=58 ? V(landing.x,Floor,-d) : Edge(d);
            Vector3 Newel(int side) => landing+V(setback,0,side*halfRail);
            for(int d=48;d<108;d+=2)
            {
                Vector3 a=Lip(d), b=Lip(d+2);
                Vector3 c=V(34,Floor,b.z), e=V(34,Floor,a.z);
                Vector3 fall=Up(-.59f);
                m.Quad(a,e,c,b,d%6==0 ? 0x02979187u : Pavers);
                m.Quad(a+fall,a,b,b+fall,Shell);
                m.Quad(e+fall,c+fall,c,e,Mortar);
                if(d==48) m.Quad(e+fall,e,a,a+fall,Seat);
                if(d==106) m.Quad(b+fall,b,c,c+fall,Seat);
                // Cut into the local rock, keep the stones at the wet lip.
                Vector3 foot=V(-.37f,ValleyFall.Water-Floor-.67f,0);
                stone.Quad(a+foot,a+fall,b+fall,b+foot,0x949389);
                if(d!=54 && d!=56)
                    m.Beam(a+Up(.027f),b+Up(.027f),.31f,.066f,Ivory);
                Vector3 grate=V(.53f,.011f,0);
                m.Beam(a+grate,b+grate,.08f,.018f,Dark);
                if(d<54 || d>=58 && d<68 || d>=74 && d<102)
                {
                    var start=d==58 ? Newel(-1) : a;
                    var end=d==52 ? Newel(1) : b;
                    if(d!=58) detail.Beam(start,start+up,.056f,.056f,Metal);
                    detail.Beam(start+up,end+up,.066f,.072f,Metal);
                    detail.Beam(start+up*.4f,end+up*.4f,.033f,.036f,Metal);
                    if(d%6==0) detail.Box(a.x,a.y+1,a.z,.133f,.087f,.133f,Glow);
                }
                if(d%8==0 && d!=56) Trail(leaves,a-Vector3.right*.1f,Vector3.left,d);
                if(d>74 || d==54 || d==56) continue;
                for(int i=0;i<4;i++)
                {
                    float z=a.z-.5f*i;
                    float reach=ValleyTerrain.Shore(1,z)-.2f-.67f*Mathf.Sin(i*2+d);
                    var p=V(Mathf.Min(a.x-.52f,reach),ValleyFall.Water-.14f,z);
                    float h=.68f+.48f*Mathf.Sin(i*2.9f+d);
                    stone.Pipe(p-Up(.74f),p+V(.2f,h,0),.92f,0x827c6d,6,.66f);
                    if((d+i)%4!=1) continue;
                    for(int j=0;j<5;j++)
                        leaves.Bough(p+Up(h-.05f),R(j*1.25f)*.72f,R(j*1.25f+1.57f)*.31f,
                            .15f,0x2e3722,0x888040,.28f,.12f);
                }
            }
            // Cut a short flight down to the intake shelf, clear of the loop.
            const int steps=13;
            const float tread=.2925f, rise=.17f;
            for(int i=0;i<steps;i++)
            {
                float x=landing.x-tread*(i+.5f), y=Floor-rise*(i+1);
                m.Box(x,y-1.64f,landing.z,tread,3.28f,3.97f,Slate);
                detail.Box(x-tread*.5f+.024f,y+.004f,landing.z,.044f,.008f,3.97f,Shell);
            }
            // A service shelf cut into this bank at the bottom of the flight.
            // Follow the clear notch. The outer lip falls away for drainage
            // and the blackened return continues below the actual water line.
            var heel=landing-V(tread*steps,rise*steps,0);
            var near=heel+V(-1.23f,-.024f,1.985f);
            var far=heel+V(-1.47f,-.024f,-1.985f);
            var cheek=Vector3.forward*1.985f;
            m.Quad(heel+cheek,heel-cheek,far,near,Slate);
            var toe=V(.12f,ValleyFall.Water-.55f-near.y,0);
            var apron=Up(-.21f);
            m.Quad(near,far,far+apron,near+apron,Seat);
            m.Quad(near+apron,far+apron,far+toe,near+toe,Mortar);
            m.Quad(heel+cheek,near,near+toe,heel+cheek+toe,Mortar);
            m.Quad(far,heel-cheek,heel-cheek+toe,far+toe,Mortar);
            // The rails turn at the last post rather than leaving a two
            // metre drop in front of the stair. Keep the shelf walkable.
            Vector3 Return(int side) => Vector3.Lerp(far,near,.5f+side*halfRail/3.97f)
                                         +Vector3.right*.082f;
            for(int side=-1;side<=1;side+=2)
            {
                var a=Newel(side);
                var b=landing+V(-tread*(steps-.5f),-steps*rise,side*halfRail);
                detail.Beam(a+up,b+up,.068f,.068f,Metal);
                detail.Beam(a+up*.4f,b+up*.4f,.033f,.036f,Metal);
                foreach(int i in new[]{0,5,9,steps})
                {
                    var foot=i==0 ? a : landing+V(-tread*(i-.5f),-i*rise,side*halfRail);
                    var top=Vector3.Lerp(a,b,(a.x-foot.x)/(a.x-b.x))+up;
                    detail.Beam(foot,top,.065f,.067f,Metal);
                    detail.Box(foot.x,foot.y+.019f,foot.z,.122f,.04f,.115f,Metal);
                }
                var end=Return(side);
                detail.Beam(b+up,end+up,.068f,.068f,Metal);
                detail.Beam(b+up*.4f,end+up*.4f,.033f,.036f,Metal);
                detail.Beam(end,end+up,.065f,.067f,Metal);
            }
            detail.Beam(Return(1)+up,Return(-1)+up,.068f,.068f,Metal);
            detail.Beam(Return(1)+up*.4f,Return(-1)+up*.4f,.033f,.036f,Metal);
            var centre=Return(0);
            detail.Beam(centre,centre+up,.065f,.067f,Metal);
        }

        // Share edge points at each pier so daylight stays below the barrel
        // and the paved surface remains continuous through the two curves.
        static void Arcade(ValleyMesh m, Vector3[] path, float halfWidth, float rise,
                           ValleyMesh? tram=null, ValleyMesh? garden=null,bool gallery=false)
        {
            bool high=garden!=null;
            int count=path.Length-1;
            // The high route starts between the roof garden and the
            // lantern, then opens over the river. All three arch faces,
            // spandrels and rails use the same bearing at each abutment.
            float Width(int i) => high && !gallery && i==0 ? 1.36f : halfWidth;
            Vector3 Across(int i)
            {
                Vector3 tangent=path[Mathf.Min(count,i+1)]-path[Mathf.Max(0,i-1)];
                return Vector3.Cross(Vector3.up,tangent).normalized;
            }
            for(int i=0;i<=count;i++)
            {
                Vector3 a=path[i], u=Across(i);
                Vector3 foot=a+Up((gallery ? -.26f : ValleyFall.Water-.71f)-a.y);
                float w=Width(i);
                if(tram!=null)
                {
                    // Two narrow supports per crosshead leave the channel
                    // and its reflections visible beneath the curved track.
                    Vector3 head=a-Up(rise+.36f);
                    m.Beam(head-u*halfWidth,head+u*halfWidth,.79f,.29f,Shell);
                    for(int side=-1;side<=1;side+=2)
                    {
                        Vector3 d=u*(side*(halfWidth-.58f));
                        m.Pipe(foot+d,head+d,.456f,Seat,10,.69f);
                        m.Pipe(head+d-Up(.64f),head+d-Up(.103f),.32f,Shell,10,1.69f);
                        m.Pipe(foot+d,foot+d+Up(.84f),.551f,0x0140433d,10,.93f);
                    }
                }
                else
                {
                    Vector3 centre=(foot+a-Up(rise+.11f))*.5f;
                    m.Beam(centre-u*(w-.16f),centre+u*(w-.16f),1.32f,
                        a.y-foot.y-rise-.11f,Seat);
                    m.Beam(a-u*w-Up(rise+.51f),a+u*w-Up(rise+.51f),1.91f,.42f,Shell);
                }
                if(i==count) break;
                Vector3 b=path[i+1], v=Across(i+1);
                float next=Width(i+1);
                Vector3 Rib(float t, float side, float level) =>
                    Vector3.Lerp(a+u*side,b+v*(side+Mathf.Sign(side)*(next-w)),t)+Up(level);
                m.Quad(a-u*w,b-v*next,b+v*next,a+u*w,gallery ? Pavers : high ? Seat : Slate);
                for(int k=0;k<12;k++)
                {
                    float t=k/12f,q=(k+1)/12f;
                    float Height(float s) => (high ? -.48f : -.312f)-rise*(1-2*Mathf.Sqrt(s*(1-s)));
                    float h=Height(t), j=Height(q);
                    Vector3 c=Rib(t,w,h),d=Rib(q,w,j),e=Rib(t,-w,h),f=Rib(q,-w,j);
                    m.Quad(c,Rib(t,w,0),Rib(q,w,0),d,k%5==2 ? Shell : Ivory);
                    m.Quad(f,Rib(q,-w,0),Rib(t,-w,0),e,Shell);
                    m.Quad(c,d,f,e,Mortar);
                    m.Beam(c,d,high ? .106f : .079f,high ? .103f : .072f,Seat);
                    if(tram!=null && k==5)
                    {
                        // A recessed soffit light and a darker inner rib
                        // reveal the depth of each arch above the water.
                        Vector3 fixture=Rib(q,w-.68f,j-.061f);
                        m.Beam(fixture-u*.24f,fixture+u*.24f,.23f,.136f,Dark);
                        m.Beam(fixture-u*.19f-Up(.074f),fixture+u*.19f-Up(.074f),.16f,.03f,0x5df5b25e);
                    }
                    if(tram!=null)
                        tram.Beam(Rib(t,w-.29f,h),Rib(q,w-.29f,j),.126f,.12f,Dark);
                }
                for(int sign=-1;sign<=1;sign+=2)
                {
                    if(gallery && sign<0) continue; // Flush with the upper landings.
                    float margin=(w-.09f)*sign;
                    var p=Rib(0,margin,0);
                    var end=Rib(1,margin,0);
                    if(gallery && i==4) p=Vector3.Lerp(p,end,.401f); // Stair mouth
                    m.Beam(p+Up(.058f),end+Up(.058f),.18f,.143f,Ivory);
                    m.Beam(p+Up(1.07f),end+Up(1.07f),.075f,.085f,Metal);
                    for(int j=0;j<3;j++)
                    {
                        Vector3 post=Vector3.Lerp(p,end,j/3f);
                        m.Beam(post,post+Up(1.08f),.067f,.07f,Metal);
                    }
                    if(garden!=null && (i+sign)%2==1)
                        Trail(garden,p+Up(.47f)+u*(sign*.24f),u*sign,i+4);
                }
                if(tram==null) continue;
                m.Beam(Rib(0,-.32f,.013f),Rib(1,-.32f,.013f),.085f,.026f,Metal);
                m.Beam(Rib(0,-1.52f,.013f),Rib(1,-1.52f,.013f),.085f,.026f,Metal);
                var pole=Rib(0,-w+.12f,.04f);
                if(i%2==0)
                {
                    tram.Pipe(pole,pole+Up(4.34f),.069f,Metal,6,.59f);
                    tram.Beam(pole+Up(4.1f),pole+Up(4.1f)+u*1.71f,.047f,.06f,Metal);
                    tram.Beam(pole+Up(3.97f)+u*.3f,pole+Up(3.97f)+u*.89f,.13f,.078f,Glow);
                }
                // The two cars stop on the return tangent. Each one follows
                // its own section so the joint bends with the rail alignment.
                if(i!=7 && i!=8) continue;
                var left=Rib(.061f,-.92f,0);
                var right=Rib(.939f,-.92f,0);
                void Car(float height,float width,float thickness,uint color) =>
                    m.Beam(left+Up(height),right+Up(height),width,thickness,color);
                Car(.26f,1.68f,.46f,Dark);
                Car(.64f,2.07f,.38f,Shell);
                Car(1.62f,2.04f,1.6f,0x011c292eu);
                Car(2.37f,2.13f,.21f,Enamel);
                Car(2.51f,2.16f,.11f,Ivory);
                Vector3 normal=Vector3.Cross(Vector3.up,right-left).normalized;
                for(int j=0;j<5;j++)
                {
                    var frame=Vector3.Lerp(left,right,j*.25f);
                    tram.Beam(frame-normal*1.06f+Up(1.59f),frame+normal*1.06f+Up(1.59f),.132f,1.65f,Dark);
                    if(j==4) continue;
                    var window=Vector3.Lerp(left,right,j*.25f+.125f);
                    tram.Beam(window-normal*1.033f+Up(1.59f),window+normal*1.033f+Up(1.59f),
                              .71f,1.19f,j%2==0 ? 0x0b916838u : 0x07465965u);
                    tram.Beam(window-normal*1.046f+Up(2.12f),window+normal*1.046f+Up(2.12f),
                              .62f,.055f,0x99fac580);
                }
            }
        }

        static void Tramway(ValleyMesh m, ValleyMesh trim)
        {
            // Return to the same quay below the market. Leave the opposite
            // shore and channel visibly separate throughout the bend.
            Vector3[] path={
                V(10,Floor,-70.7f),V(6.1f,Floor,-74.1f),V(2.77f,Floor,-78.47f),
                V(.53f,Floor,-83.4f),V(-.12f,Floor,-88.3f),V(.66f,Floor,-92.7f),
                V(2.94f,Floor,-96.9f),V(6.54f,Floor,-100.4f),V(11.1f,Floor,-102.95f),
                V(16.28f,Floor,-104.48f),V(21.8f,Floor,-104.8f)
            };
            // A shallow threshold separates the running rails from the walk.
            for(int i=0;i<path.Length;i++) path[i]+=Up(.055f);
            Arcade(m,path,2.45f,1.68f,tram:trim);
            RidgeWaterfront.Attendant(trim,path[2]-Vector3.right*1.21f,true,true,.89f);
            var transfer=path[5]-Vector3.right*1.55f;
            RidgeWaterfront.Attendant(trim,transfer,true,false,-2.68f);
            RidgeWaterfront.Attendant(trim,transfer+V(.49f,0,-1.05f),true,true,.39f);
        }

        // The cut behind the shops is also the public stair. Its lower
        // route remains open beneath the planted walk to the upper lift.
        static void Gallery(ValleyMesh m, ValleyMesh leaves)
        {
            const float top=6.8f, bay=5.4f;
            var path=new Vector3[11];
            for(int i=0;i<path.Length;i++) path[i]=V(35.5f,top,-56.8f-bay*i);
            Arcade(m,path,2.1f,2.34f,garden:leaves,gallery:true);
            for(int i=0;i<path.Length-1;i++)
            {
                float z=path[i].z-.5f*bay;
                float reach=i==0 ? 2.3f : i==1 ? 3.82f : i==9 ? 4.6f : 5.65f;
                m.Box(37.6f+reach*.5f,3.17f,z,reach,6.86f,bay,Mortar);
                m.Box(37.6f+reach*.5f,6.69f,z,reach,.22f,bay,Shell);
                m.Box(35.69f,.049f,z,4.36f,.68f,bay,Slate);
                m.Box(37.51f,4.93f,z,.45f,.43f,bay,Ivory);
                m.Box(37.54f,2.01f,z,.14f,3.3f,3.56f,i%3==1 ? Glass : Dark);
                m.Box(37.39f,3.77f,z,.38f,.16f,3.81f,Metal);
                m.Box(37.31f,3.65f,z,.13f,.07f,1.53f,0x77f9c589);
                if(i==6 || i==4) continue;
                // The gardens widen at the heads of the two shorter bays.
                float x=i%3==0 ? 34.12f : 38.6f;
                m.Housing(V(x,7.05f,z),V(1.37f,.54f,3.77f),.48f,.056f,Shell);
                m.Housing(V(x,7.33f,z),V(1.18f,.085f,3.54f),.45f,.03f,0x01384126);
                Tree(m,leaves,V(x,7.344f,z+.63f),3.57f+i%3*.86f,8+i);
                for(int k=0;k<3;k++)
                    Trail(leaves,V(x-.72f,7.37f,z+.48f-k*.59f),Vector3.left,13+i+k);
            }
            // Two flights of 19 equal risers with a resting terrace halfway.
            const float rise=(top-Floor)/38, tread=.28f;
            float z0=-65.86f;
            for(int flight=0;flight<2;flight++)
            {
                for(int i=0;i<19;i++)
                {
                    float h=rise*(flight*19+i+1);
                    float z=z0-tread*(i+.5f);
                    m.Box(32.14f,Floor+h*.5f,z,2.42f,h,tread,Ivory);
                    m.Box(32.14f,Floor+h+.008f,z,2.39f,.016f,tread-.022f,Slate);
                }
                Vector3 a=V(31.026f,Floor+rise*flight*19,z0);
                Vector3 b=a+V(0,19*rise,-19*tread);
                m.Beam(a+Up(1),b+Up(1),.066f,.069f,Bronze);
                for(int k=0;k<=4;k++)
                {
                    var foot=Vector3.Lerp(a,b,k*.25f);
                    m.Beam(foot,foot+Up(1),.068f,.065f,Metal);
                }
                z0-=19*tread;
                float depth=flight==0 ? 1.9f : 2.16f;
                float lift=(flight+1)*19*rise;
                m.Box(32.28f,Floor+lift*.5f+.006f,z0-depth*.5f,2.7f,lift+.012f,depth,Shell);
                m.Beam(b+Up(1),b+Up(1)-Vector3.forward*depth,.067f,.068f,Bronze);
                z0-=depth;
            }
            // Shared two-storey frontage between the first two gardens.
            // The lower course meets the bank and the recessed upper
            // bays carry the footway at the height of the second roof.
            for(int storey=0;storey<2;storey++)
            {
                float y=top+storey*Storey;
                float west=43.78f+1.74f*storey;
                float east=54.3f-storey*1.14f;
                float centre=(east+west)*.5f;
                if(storey==0)
                    m.Housing(V(centre,6.04f,-81.28f),V(east-west,1.62f,12.8f),1.36f,.09f,Seat);
                m.Housing(V(centre,y+1.82f,-81.28f),V(east-west-2.44f,3.34f,12.7f),1.3f,.13f,Dark);
                m.Housing(V(centre,y+.12f,-81.28f),V(east-west,.26f,12.8f),1.16f,.082f,Shell);
                m.Housing(V(centre,y+3.68f,-81.28f),V(east-west,.41f,12.52f),1.02f,.08f,Ivory);
                for(int sign=-1;sign<=1;sign+=2)
                {
                    float x=sign<0 ? west : east;
                    for(int j=0;j<5;j++)
                    {
                        float z=-77.1f-j*2.12f;
                        m.Box(x-sign*1.21f,y+1.82f,z,.18f,2.85f,1.99f,
                              (j+storey)%3==1 ? 0x14906239u : Glass);
                        m.Box(x-sign*.78f,y+1.86f,z+.99f,.95f,3.45f,.157f,Shell);
                        m.Box(x-sign*.18f,y+1.21f,z,.09f,.083f,2.12f,Metal);
                        m.Box(x-sign*.18f,y+.71f,z+.98f,.081f,.98f,.092f,Metal);
                        if((j+storey)%3==0) Trail(leaves,V(x+sign*.076f,y+.54f,z),Vector3.right*sign,3+j);
                    }
                }
            }
            m.Housing(V(47.15f,14.56f,-81.14f),V(2.93f,.58f,10.17f),1.31f,.07f,Seat);
            m.Housing(V(47.15f,14.87f,-81.14f),V(2.71f,.118f,9.91f),1.25f,.04f,0x013d5032);
            for(int i=0;i<3;i++)
                Tree(m,leaves,V(46.85f+.58f*(i%2),14.88f,-78.15f-2.79f*i),3.05f+1.29f*(i%2),13+i);
            // The roofs of the two-storey house and its lift are level
            // with the recessed balconies either side of the court.
            void Bridge(float start,float end)
            {
                Vector3 a=V(50.72f,top+2*Storey+.263f,start);
                Vector3 b=V(a.x,a.y,end);
                m.Beam(a-Up(.185f),b-Up(.185f),2.79f,.37f,Shell);
                for(int sign=-1;sign<=1;sign+=2)
                {
                    Vector3 side=Vector3.right*(1.31f*sign);
                    m.Beam(a+side+Up(.19f),b+side+Up(.19f),.19f,.39f,Seat);
                    m.Beam(a+side+Up(1.04f),b+side+Up(1.04f),.071f,.071f,Enamel);
                    for(int j=0;j<=5;j++)
                    {
                        var p=Vector3.Lerp(a,b,j*.2f)+side;
                        m.Beam(p,p+Up(1.04f),.056f,.062f,Metal);
                        if(j%3==1) Trail(leaves,p+side*.071f+Up(.41f),side.normalized,j*3+sign);
                    }
                }
            }
            Bridge(-77.03f,-86.61f);
            Bridge(-97.65f,-101.72f);
        }

        static readonly Vector3 LastPier=V(26.46f,19.48f,-151.57f);
        static readonly Vector3 UpperLanding=V(31.61f,20.37f,-159.79f);
        const float WalkHalfWidth=2.82f;

        static void HighLine(ValleyMesh m, ValleyMesh leaves)
        {
            // From the roof of the last house to the upper civic terrace.
            Vector3[] path={
                V(30.4f,Floor+4*Storey+.243f,-103.6f),V(28.2f,16,-113.9f),V(25.8f,16.91f,-123.6f),
                V(23.4f,17.86f,-132.37f),V(23.35f,18.76f,-142.66f),
                LastPier,UpperLanding
            };
            Arcade(m,path,WalkHalfWidth,6.72f,garden:leaves);
            for(int i=1;i<path.Length-1;i++)
            {
                Vector3 p=path[i]+Vector3.right*.91f;
                m.Drum(p+Up(.17f),1.17f,1.29f,.39f,Shell,10);
                Tree(m,leaves,p+Up(.31f),i==2 ? 4.4f : 3.6f+i%3*.72f,3+i);
            }
        }

        // The courthouse and its smaller neighbours share a stepped common
        // podium. Narrow fans of glazing remain legible above the treeline.
        static void Skyline(ValleyMesh m, ValleyMesh leaves)
        {
            // The hill is benched at +20. Carry the deck into the civic
            // forecourt at the exact two corners of the final span. Turn
            // the outer edge down into the sloping shoulder on the west.
            var half=Vector3.Cross(Vector3.up,UpperLanding-LastPier).normalized*WalkHalfWidth;
            Vector3[] lip={
                V(27.64f,20.37f,-162.83f),UpperLanding+half,UpperLanding-half,
                V(38.24f,20.37f,-157.25f),V(43.45f,20.37f,-156.58f),
                V(51.3f,20.37f,-155.85f),V(59.17f,20.37f,-156.52f),
                V(64.48f,20.37f,-156.91f),V(71.31f,20.37f,-161.8f)
            };
            for(int i=1;i<lip.Length;i++)
            {
                var a=lip[i-1];
                var b=lip[i];
                m.Quad(a,b,V(b.x,b.y,-164.7f),V(a.x,a.y,-164.7f),Slate);
                var returnA=a-Up(i==1 ? 5.91f : i<4 ? 3.81f : 1.48f);
                var returnB=b-Up(i<3 ? 3.81f : 1.48f);
                m.Quad(returnA,returnB,b,a,Mortar);
                if(i==2) continue;
                var outward=Vector3.Cross(b-a,Vector3.up).normalized;
                m.Beam(a-Up(.068f),b-Up(.068f),.29f,.21f,Shell);
                m.Beam(a+Up(.27f),b+Up(.27f),.48f,.55f,Seat);
                m.Beam(a+Up(.56f),b+Up(.56f),.54f,.087f,Ivory);
                // Recess a warm strip beneath the long civic overhang.
                if(i>=4 && i<=7)
                    m.Beam(Vector3.Lerp(a,b,.12f)+outward*.242f+Up(.21f),
                           Vector3.Lerp(a,b,.88f)+outward*.242f+Up(.21f),.024f,.081f,0x4bffc37a);
            }
            m.Quad(lip[0]-Up(5.91f),lip[0],V(lip[0].x,20.37f,-164.7f),V(lip[0].x,14.46f,-164.7f),Mortar);
            var last=lip[lip.Length-1];
            m.Quad(last,last-Up(1.48f),V(last.x,18.89f,-164.7f),V(last.x,20.37f,-164.7f),Mortar);
            void Needle(float x,float z,float h,float radius,int seed)
            {
                var p=V(x,20.31f,z);
                m.Drum(p-Up(1.07f),radius*2.8f,radius*2.5f,2.4f,Mortar,14);
                m.Drum(p+Up(.86f),radius*1.99f,radius*1.95f,1.76f,Glass,14);
                m.Drum(p+Up(1.83f),radius*2.54f,radius*2.31f,.4f,Shell,14);
                Vector3 crown=p+Up(h);
                m.Pipe(p+Up(1.13f),crown,radius,0x213e56,9,.11f);
                for(int i=0;i<7;i++)
                {
                    Vector3 dir=R(i*2*Mathf.PI/7+seed);
                    Vector3 basePoint=p+Up(1.92f)+dir*(radius*1.19f);
                    Vector3 tip=crown+dir*radius*.11f-Up(i%3*.071f*h);
                    m.Pipe(basePoint,tip,.19f*radius,i%2==0 ? Shell : Metal,5,.31f);
                }
                m.Pipe(crown-Up(.16f),crown+Up(.74f),.096f,Metal,5,.52f);
            }
            Needle(34.5f,-166.9f,15.28f,1.84f,1);
            Needle(38.4f,-170.9f,10.17f,.95f,3);
            Needle(29.8f,-184.5f,11.77f,.92f,2);
            Needle(56.3f,-185.1f,13.4f,1.36f,5);
            Needle(73,-163.5f,8.75f,1.17f,4);
            Needle(65,-197.5f,5.7f,1.39f,0);
            m.Housing(V(48.4f,19.1f,-164),V(31.2f,2.47f,10.3f),4.8f,.14f,Seat);
            for(int i=0;i<7;i++)
            {
                bool rear=i>=4;
                Vector3 p=V(rear ? 39+(i-4)*10.3f : 42+i*7.1f,20.43f,rear ? -195 : -165+i%2*1.52f);
                float r=2.64f+.49f*(i%3);
                m.Drum(p-Up(1.45f),r*1.21f,r,3,Seat,12);
                int count=i%3+1;
                for(int j=0;j<count;j++)
                {
                    Vector3 level=p+Up(j*2.9f);
                    m.Drum(level+Up(1.32f),r,r*.94f,2.8f,Glass,12);
                    m.Drum(level+Up(2.7f),r+.54f,r+.49f,.53f,Shell,12);
                    r-=.2f;
                }
                Tree(m,leaves,p+V(0,2.9f*count,.58f),2.7f+i%3*.54f,i);
                // The front grove roots in paving, the rear row in the
                // +20 m natural bench. Preserve contact on both grades.
                Tree(m,leaves,V(p.x+.29f,rear ? 20f : UpperLanding.y,p.z+4.71f),
                     rear ? 4.35f+i%2*1.57f : 5.28f+i%3*1.43f,4+i);
            }
        }

        internal static readonly Vector3 LoaderOrigin=V(-20.48f,1.205f,-122.79f);

        // Across the backwater CU-W01 has one pale industrial hall, with
        // a completely different footprint from the inhabited waterfront.
        static void Aggregate(ValleyMesh m, ValleyMesh rock, ValleyMesh leaves)
        {
            m.Housing(V(-15.7f,-.34f,-125),V(19.73f,2.95f,24.8f),1.83f,.22f,Mortar);
            // The older casting shed steps down toward the bank. Retain
            // the pale roof above the belt but recess the wall behind an
            // open loading shade and daylight strip on the public side.
            const uint lime=0x01aaa99d, curb=0x01767565, zinc=0x01586465;
            m.Housing(V(-16.37f,2.72f,-131.6f),V(17.98f,3.26f,10.73f),1.49f,.25f,lime);
            m.Housing(V(-16.37f,4.61f,-131.6f),V(17.12f,.91f,10.28f),1.36f,.088f,Glass);
            m.Housing(V(-16.37f,4.22f,-131.6f),V(18.17f,.23f,10.88f),1.54f,.069f,curb);
            m.Housing(V(-16.37f,4.974f,-131.6f),V(18.32f,.173f,11.18f),1.8f,.046f,zinc);
            m.Housing(V(-16.37f,5.21f,-131.6f),V(18.49f,.372f,11.32f),1.81f,.147f,0x01c8c4b4);
            for(int bay=0;bay<12;bay++)
            {
                float x=-23.37f+bay*1.267f;
                m.Box(x,4.62f,-126.427f,.104f,.651f,.21f,curb);
                if(bay==11 || bay%4==2) continue;
                m.Box(x+.634f,4.59f,-126.425f,1.145f,.365f,.089f,
                      bay==1 || bay==7 ? 0x28d3ab65u : 0x0154686cu);
            }
            m.Box(-16.29f,1.47f,-126.174f,4.41f,.85f,.25f,curb);
            m.Box(-16.15f,2.52f,-126.062f,3.9f,1.31f,.38f,zinc);
            for(int i=0;i<5;i++)
                m.Box(-16.15f,2.04f+i*.227f,-125.823f,3.78f,.089f,.19f,Metal);
            m.Box(-16.3f,3.56f,-125.64f,4.56f,.21f,1.59f,curb);
            m.Box(-16.3f,3.48f,-124.9f,4.52f,.17f,.093f,zinc);
            // Low opening on the river side of the shed leading to the
            // hardstand. The outer face follows its chamfer, with daylight
            // between the columns and the door standing in their shade.
            m.Housing(V(-8.59f,3.86f,-125.49f),V(4.34f,.29f,4.18f),1.14f,.111f,curb);
            m.Housing(V(-8.59f,4.046f,-125.49f),V(4.05f,.151f,3.94f),1.17f,.072f,0x01aaa995);
            m.Box(-9.25f,2.38f,-126.164f,1.52f,2.47f,.214f,Dark);
            m.Box(-9.02f,2.286f,-125.995f,.74f,2.162f,.142f,0x01445b61);
            m.Box(-9.25f,3.48f,-125.993f,1.455f,.089f,.112f,0x64fec277);
            foreach(var p in new[]{V(-9.52f,1.187f,-123.67f),V(-7.63f,1.187f,-123.67f),
                                    V(-6.86f,1.187f,-124.68f),V(-6.86f,1.187f,-126.44f)})
            {
                m.Pipe(p,p+Up(2.64f),.117f,zinc,7);
                m.Pipe(p-Up(.055f),p+Up(.37f),.188f,curb,7);
            }
            for(int i=0;i<3;i++)
            {
                var p=V(-9.53f+.99f*i,4.075f,-125.23f+.32f*(i%2));
                m.Housing(p,V(1.09f,.35f,1.79f),.26f,.05f,curb);
                RidgeGrove.Crown(leaves,p+Up(.158f),.88f+.18f*i,291+i);
                Trail(leaves,p+V(.15f,.121f,.897f),Vector3.forward,12+i);
            }
            // Roof intake and duct stand behind the belt. Keep their
            // silhouette low where the conveyor reaches its discharge.
            m.Housing(V(-11.12f,5.746f,-134.82f),V(4.64f,.763f,2.71f),.41f,.109f,curb);
            m.Housing(V(-11.12f,6.16f,-134.82f),V(4.9f,.21f,2.79f),.46f,.078f,lime);
            m.Box(-11.12f,5.74f,-133.434f,3.76f,.434f,.16f,zinc);
            m.Pipe(V(-13.32f,5.682f,-134.9f),V(-21.17f,5.682f,-134.9f),.259f,Metal,9);
            for(int i=0;i<3;i++)
            {
                m.Box(-14.7f-i*3.12f,5.55f,-134.9f,.376f,.37f,.734f,curb);
                m.Pipe(V(-19.06f-i*1.14f,5.27f,-134.9f),V(-19.06f-i*1.14f,6.621f-i*.192f,-134.9f),
                       .178f,zinc,7);
            }
            m.Box(-12,2.42f,-126.19f,3.64f,2.63f,.18f,Dark);
            m.Box(-12,3.87f,-125.74f,4.28f,.17f,1.16f,Seat);
            m.Box(-12,3.73f,-125.69f,2.4f,.086f,.21f,Glow);
            // Separate the loading doors and lay-by from the aggregate belt.
            // The forklift returns via the narrow strip behind the stockpiles.
            m.Housing(V(-16.04f,1.158f,-123.64f),V(18.6f,.094f,5.68f),.59f,.027f,Slate);
            m.Housing(V(-8.55f,1.146f,-118.61f),V(3.48f,.096f,9.44f),.51f,.023f,Pavers);
            m.Box(-20.3f,2.61f,-126.11f,4.18f,3.06f,.25f,Dark);
            m.Box(-20.3f,4.25f,-125.36f,4.94f,.29f,2.06f,Enamel);
            m.Box(-20.3f,4.067f,-124.73f,3.74f,.088f,.24f,Glow);
            for(int i=0;i<4;i++)
                m.Box(-20.3f,3.98f-.14f*i,-125.88f,3.83f,.116f,.21f,Seat);
            for(int j=-1;j<=1;j+=2)
            {
                m.Box(-20.3f+2.05f*j,2.61f,-125.79f,.26f,3.06f,.52f,Shell);
                m.Box(-20.3f+1.93f*j,1.68f,-124.71f,.21f,.95f,.21f,0xd39b34);
                m.Box(-16.12f,1.213f,-123.52f+j*1.88f,7.63f,.015f,.086f,0xc2a069);
            }
            for(int j=0;j<4;j++)
                m.Box(-22.84f+j*.16f,1.73f,-123.91f+j*.93f,1.07f,1.07f,.86f,Plank);
            m.AddPlacement((parent,material)=>RidgeForklift.Place(parent,material,LoaderOrigin));
            for(int j=0;j<11;j++)
            {
                float x=-23.6f+j*1.43f;
                if((x>-14 && x<-10) || (x>-22.64f && x<-18)) continue;
                if(x>-10 || x<-23.48f) continue;
                m.Box(x,2.67f,-126.2f,.089f,2.94f,.12f,Seat);
            }
            for(int i=0;i<6;i++)
            {
                float z=-128.08f-i*1.39f;
                m.Box(-7.34f,3.7f,z,.127f,1.13f,1.24f,Glass);
                m.Box(-7.21f,3.17f,z,.41f,.16f,1.35f,Seat);
                m.Box(-7.25f,4.39f,z,.44f,.18f,1.39f,Metal);
                if(i%2==0) m.Box(-7.24f,3.95f,z,.073f,.047f,1.09f,0x5fefc281);
            }
            for(int i=0;i<3;i++)
            {
                float z=-129.24f-2.36f*i;
                m.Box(-14.07f,5.46f,z,7.66f,.16f,1.29f,Seat);
                m.Box(-14.07f,5.56f,z,7.46f,.074f,1.18f,Glass);
            }
            for(int i=0;i<4;i++)
            {
                float x=-23.12f+i*1.52f;
                m.Box(x,5.68f,-132,1.19f,.65f,2.58f,Seat);
                m.Box(x,6,-132,1.32f,.089f,2.73f,Metal);
            }
            for(int i=0;i<5;i++)
            {
                var foot=V(-22+i*2.91f,.81f,-117.4f-1.67f*Mathf.Cos(i*2));
                float size=i==2 ? 2.81f : 1.42f+.33f*(i%3);
                rock.Pipe(foot,foot+V(.37f,size,.02f),size*1.49f,
                    i%3==0 ? 0xbc8662u : 0x918370u,8,.24f);
                rock.Pipe(foot+V(.67f,0,1),foot+V(1,size*.58f,1.36f),size*.83f,0x908375,7,.34f);
            }
            Vector3 intake=V(-12,1.61f,-126.22f),tip=V(-18.2f,5.71f,-117.5f);
            m.Beam(intake,tip,1.44f,.51f,Metal);
            Vector3 cross=Vector3.Cross(Vector3.up,tip-intake).normalized;
            for(int sign=-1;sign<=1;sign+=2)
            {
                Vector3 d=cross*(sign*.68f);
                m.Beam(intake+d+Up(.29f),tip+d+Up(.29f),.113f,.21f,0xd39b34);
                var saddle=Vector3.Lerp(intake,tip,.71f)+d;
                m.Beam(saddle,V(saddle.x,1.08f,saddle.z),.16f,.18f,Bronze);
                m.Beam(intake+d+Up(.86f),tip+d+Up(.86f),.089f,.089f,Bronze);
                for(int j=0;j<8;j++)
                {
                    var a=Vector3.Lerp(intake,tip,j/8f)+d;
                    var b=Vector3.Lerp(intake,tip,(j+1)/8f)+d;
                    m.Beam(a+Up(.25f),a+Up(.86f),.071f,.082f,Metal);
                    m.Beam(a+Up(.24f),b+Up(.83f),.069f,.077f,Bronze);
                }
            }
            m.Box(tip.x,tip.y-.3f,tip.z,1.92f,1.22f,1.42f,0xc18d37);
            m.Box(tip.x,tip.y+.28f,tip.z,2.05f,.16f,1.54f,Dark);
            m.Box(tip.x,tip.y-.88f,tip.z,1.42f,.72f,1.18f,Mortar);
            for(int i=0;i<4;i++)
            {
                var p=V(-22.27f+4.07f*i,1.1f,-113.4f-.58f*(i%2));
                m.Housing(p+Up(.128f),V(3.73f,.325f,1.36f),.44f,.07f,curb);
                for(int k=0;k<6;k++)
                {
                    var root=p+V(k*.57f-1.46f,.26f,.167f*Mathf.Sin(k*3.57f));
                    if(k%3==1) RidgeGrove.Crown(leaves,root,.78f+.165f*((i+k)%3),i*21+k);
                    for(int j=0;j<5;j++)
                        RidgeGrove.Spray(leaves,root,R(j*1.26f)*.71f+Up(.37f+.14f*((k+i)%3)),
                                         R(j*1.26f+1.57f)*.44f,.17f,0x2e411f,0x829135,.19f,1);
                }
                if(i==0 || i==3) Tree(m,leaves,p+Up(.36f),i==0 ? 4.89f : 3.57f,4+i);
            }
        }

        // The open end of the vault looks diagonally up the river. The light
        // comes from under the ribs and from inside the individual kiosks.
        static void Market(ValleyMesh m, ValleyMesh detail, ValleyMesh leaves,
                           Transform district, Material alloy)
        {
            var centre=V(16.98f,Floor,-72.5f);
            var front=V(-.32f,0,.9474f).normalized;
            var across=Vector3.Cross(Vector3.up,front);
            Vector3 At(float x,float y,float setback) => centre+across*x+Up(y)-front*setback;
            Vector3 Eave(int i,float setback,float depth=0)
            {
                float a=i*Mathf.PI/22;
                float arch=Mathf.Lerp(4.89f,2.54f,(setback+1.17f)/10.97f);
                return At((6.5f-depth)*Mathf.Cos(a),2.52f+(arch-depth)*Mathf.Sin(a),setback);
            }
            for(int i=0;i<22;i++)
            {
                Vector3 a=Eave(i,-1.17f), b=Eave(i+1,-1.17f);
                Vector3 c=Eave(i,-1.08f,.49f), d=Eave(i+1,-1.08f,.49f);
                Vector3 rear=Eave(i,9.8f), next=Eave(i+1,9.8f);
                Vector3 inner=Eave(i,9.8f,.49f), adjacent=Eave(i+1,9.8f,.49f);
                uint roof=i>=9 && i<13 ? 0x07345c8du : i%5==1 ? Ivory : 0x00f3ecdfu;
                m.Quad(a,rear,next,b,roof);
                m.Quad(c,d,adjacent,inner,i>=8 && i<14 ? 0x291863beu : 0x131053afu);
                m.Quad(a,b,d,c,Ivory);
                m.Quad(next,rear,inner,adjacent,Seat);
                // Recess the cobalt liner behind the rounded white reveal.
                var lip=Eave(i,-1.19f,.27f);
                m.Beam(lip,Eave(i+1,-1.19f,.27f),.092f,.046f,Seat);
                m.Beam(c,d,.18f,.192f,Cobalt);
                m.Beam(c,inner,.14f,.18f,Enamel);
                detail.Beam(a,rear,.034f,.037f,Seat);
                for(int j=0;j<6;j++)
                {
                    float s=1.86f*j-.49f;
                    detail.Beam(Eave(i,s,.58f),Eave(i+1,s,.58f),.131f,.143f,Enamel);
                    if((j==1 || j==3) && (i==4 || i==5 || i==16 || i==17))
                        detail.Beam(Eave(i,s,.671f),Eave(i+1,s,.671f),.084f,.059f,0xafffb762);
                    detail.Beam(Eave(i,s),Eave(i+1,s),.04f,.026f,Metal);
                }
            }
            for(int s=-1;s<=1;s+=2)
            {
                for(int j=0;j<=4;j++)
                {
                    float d=-.76f+2.55f*j;
                    m.Beam(At(6.18f*s,0,d),At(6.18f*s,2.65f,d),.61f,.71f,Ivory);
                    if(j==4) continue;
                    m.Beam(At(6.14f*s,2.51f,d),At(6.14f*s,2.51f,d+2.55f),.72f,.34f,Shell);
                    if(j!=1) m.Beam(At(6.14f*s,.19f,d),At(6.14f*s,.19f,d+2.55f),.33f,.39f,Seat);
                }
            }
            // Link the east haunch back into the first apartment gallery.
            // A goods door between open counters faces the lift landing.
            void Wing(float x,float y,float start,float end,float w,float h,uint paint)
                => m.Beam(At(x,y,start),At(x,y,end),w,h,paint);
            Wing(7.19f,3.53f,-9.35f,1.1f,3.82f,.51f,Shell);
            Wing(7.19f,3.78f,-9.48f,1.1f,3.91f,.21f,Ivory);
            Wing(8.82f,1.68f,-9.23f,1.1f,.42f,3.39f,Dark);
            Wing(7.16f,1.62f,-5.38f,-3.24f,.21f,3.28f,Glass);
            Wing(6.99f,1.48f,-5.21f,-3.41f,.13f,2.68f,Enamel);
            for(int t=0;t<9;t++) Wing(6.9f,.31f+.272f*t,-5.21f,-3.41f,.069f,.036f,Metal);
            for(int j=0;j<4;j++)
            {
                float a=-8.13f+2.49f*j;
                Wing(5.81f,1.64f,a,a+.24f,.41f,3.29f,Ivory);
                if(j==3) continue;
                Wing(5.65f,3.07f,a+.22f,a+2.43f,.36f,.23f,Dark);
                Wing(5.59f,2.94f,a+.48f,a+2.18f,.15f,.062f,Glow);
                if(j==1) continue;
                Wing(6.05f,.5f,a+.22f,a+2.45f,.61f,.97f,Plank);
                Wing(6.05f,1.04f,a+.22f,a+2.45f,.74f,.131f,Shell);
                for(int t=0;t<3;t++)
                {
                    Wing(7.95f,1.15f+.61f*t,a+.27f,a+2.4f,.45f,.092f,Plank);
                    for(int k=0;k<5;k++)
                        Wing(7.93f,1.34f+.61f*t,a+.34f+.4f*k,a+.59f+.4f*k,.25f,.31f,Goods(t*5+k));
                }
            }
            // A full-height glazed return behind the roof. Individual shop
            // entrances remain open on the public side of the counters.
            m.Beam(At(-4.93f,3.39f,9.66f),At(4.93f,3.39f,9.66f),.22f,.73f,Glass);
            m.Beam(At(-3.36f,4.03f,9.66f),At(3.36f,4.03f,9.66f),.23f,.57f,Enamel);
            // Linked shells, counters and panes are an artist-editable unit.
            // The row centre is at the threshold. Its +Z faces the quay.
            var row=RidgeKit.PlaceMarketRow(district,At(0,0,8),Quaternion.LookRotation(front,Vector3.up),useLiveLayer:false);
            for(int sign=-1;sign<=1;sign+=2)
            {
                var (feet,grip)=RidgeCourtPlan.Counter(row.localScale,-sign,.23f,0);
                RidgeWaterfront.Resident(detail,row.localPosition+row.localRotation*feet,true,false,
                    sign==1 ? .326f : -2.816f,row.localPosition+row.localRotation*grip,gripScale:row.localScale.x);
            }
            // Suspended pools of light under the dark blue roof.
            for(int i=-1;i<=2;i++)
            {
                float x=i==2 ? 0 : i*3.3f,z=i==2 ? 6.2f : i==0 ? 1.84f : 3.22f;
                float h=i==2 ? 3.052f : 3.52f;
                for(int sign=-1;sign<=1;sign+=2)
                {
                    float t=x+sign*.71f;
                    float spring=2.52f+(4.89f-2.35f*(z+1.17f)/10.97f-.43f)
                        *Mathf.Sqrt(1-t*t/(6.04f*6.04f));
                    detail.Pipe(At(t,h,z),At(t,spring,z),.023f,Metal,4);
                }
                m.Beam(At(x-1,h,z),At(x+1,h,z),.28f,.15f,Enamel);
                m.Beam(At(x-.91f,h-.11f,z),At(x+.91f,h-.11f,z),.221f,.087f,0xdfffb96c);
            }
            // A separate tea room curves around the landing and opens onto
            // the water. Its smaller canopy leaves the second lift visible.
            var kiosk=V(11.02f,Floor,-84.6f);
            m.Drum(kiosk+Up(.58f),2.26f,2.26f,1.16f,Plank,18);
            m.Drum(kiosk+Up(1.16f),2.53f,2.58f,.17f,Shell,18);
            m.Drum(kiosk+Up(2.98f),2.97f,2.43f,.45f,Ivory,20);
            m.Drum(kiosk+Up(3.31f),2.45f,1.12f,.27f,Shell,20);
            m.Drum(kiosk+Up(2.67f),2.39f,2.42f,.081f,Glow,20);
            for(int i=0;i<9;i++)
            {
                var post=kiosk+R(i*2*Mathf.PI/9)*2.21f;
                m.Pipe(post+Up(1.21f),post+Up(2.91f),.066f,Metal,6);
            }
            // A pair of market carts, produce, a loaded crate and slatted tops.
            for(int j=0;j<2;j++)
            {
                float x=j==0 ? 3.2f : -1.45f, d=j==0 ? -.91f : 2.29f;
                detail.Beam(At(x-.73f,.49f,d),At(x+.73f,.49f,d),.83f,.51f,
                    j==0 ? 0x016e7a69u : 0xd59b27u);
                for(int k=-1;k<=1;k+=2)
                {
                    const float radius=.235f;
                    var hub=At(x+.49f*k,radius,d);
                    detail.Pipe(hub+front*.51f,hub-front*.51f,radius,Dark,12);
                    var crate=At(x+k*.36f,.92f,d);
                    detail.Box(crate.x,crate.y,crate.z,.61f,.39f,.65f,Bronze,-18.66f);
                    for(int l=0;l<4;l++)
                        leaves.Bough(crate+Up(.21f),R(l*1.57f)*.42f+Up(.27f),
                            R(l*1.57f+1.57f)*.3f,.06f,0x304224,0x7d9634,.27f,.05f);
                }
            }
            // One handover on either side of the cart, stallholder and
            // customer under the vault, next consignment arriving by lift.
            RidgeWaterfront.Attendant(detail,At(2.04f,0,-1.07f),true,true,-1.17f);
            RidgeWaterfront.Attendant(detail,At(4.33f,0,-.67f),true,false,1.91f);
            RidgeWaterfront.Attendant(detail,At(-4.88f,0,5.22f),true,false,.27f);
            RidgeWaterfront.Attendant(detail,At(-5.21f,0,3.49f),true,true,-2.73f);
            RidgeWaterfront.Attendant(detail,V(16.02f,Floor,-63.57f),true,false,-.51f);
        }

        internal static uint Goods(int seed) => (seed%7) switch
        {
            0 => 0x01555339u, 1 => 0x01806b3du, 2 => 0x01c3a264u, 3 => 0x01aa612fu,
            4 => 0x01505f75u, 5 => 0x01697a68u, _ => 0x01e6dccdu
        };

        // Living floors step back at different rates. Recess the glass behind
        // the columns. The sunlit edge is continuous across each apartment.
        static void Terrace(ValleyMesh m, ValleyMesh leaves, Vector3 p, float r, int levels,
                            int seed, ValleyMesh? detail=null,ValleyMesh? staff=null,ValleyMesh? glass=null)
        {
            int n=detail!=null ? 32 : 20;
            float step=2*Mathf.PI/n;
            m.Drum(p-Up(1.28f),r+1.85f,r+1.48f,2.55f,Mortar,n);
            for(int floor=0;floor<levels;floor++)
            {
                Vector3 c=p+Up(floor*Storey);
                float bayDepth=detail!=null ? 1.78f : seed==1 ? 1.32f : .72f;
                float rim=r+1.58f+(seed%2==1 ? .34f*Mathf.Sin(floor*1.7f) : 0);
                m.Drum(c+Up(.12f),rim-.34f,rim,.26f,Ivory,n);
                m.Drum(c+Up(1.81f),r-bayDepth-.04f,r-bayDepth-.04f,3.19f,0x011d2726,n);
                m.Drum(c+Up(3.45f),r-bayDepth-.07f,rim-.27f,.46f,Shell,n);
                m.Drum(c+Up(3.68f),rim-.26f,rim-.29f,.18f,Ivory,n);
                // Three distinct approach bearings. Fit each sill to the
                // actual retreat of that storey rather than a fixed length.
                // A gate occupies one near bay or two on the wider courts.
                int gate=seed==0 ? 18 : seed==1 ? 8 : seed==4 ? 9 : -3;
                int bays=seed==0 ? 1 : 2;
                if(gate>=0)
                {
                    var basePt=seed==0 ? V(17.2f,Floor,-62) :
                               seed==1 ? V(16.1f,Floor,-87) : V(40.7f,6.8f,-92.4f);
                    var lift=basePt+Up(floor*Storey);
                    var gateCentre=c+R((gate+.5f*bays)*step)*(rim*Mathf.Cos(step*.5f));
                    var toward=(gateCentre-lift).normalized;
                    var start=lift+toward*1.269f+Up(.4215f);
                    float span=Mathf.Max(.54f,(gateCentre-lift).magnitude-1.269f+.096f);
                    var end=start+toward*span-Up(.1715f);
                    m.Beam(start-Up(.111f),end-Up(.111f),1.31f,.222f,Shell);
                    if(span>1)
                    {
                        var side=Vector3.Cross(Vector3.up,toward)*.611f;
                        for(int sign=-1;sign<=1;sign+=2)
                        {
                            var a=start+side*sign+toward*.24f;
                            var b=end+side*sign;
                            m.Beam(a-Up(.06f),a+Up(.99f),.064f,.064f,Metal);
                            m.Beam(b,b+Up(.99f),.064f,.064f,Metal);
                            m.Beam(a+Up(.99f),b+Up(.99f),.071f,.071f,Metal);
                        }
                    }
                }
                for(int j=0;j<n;j++)
                {
                    var u=R(j*step);
                    var v=R((j+1)*step);
                    var a=c+u*r;
                    var b=c+v*r;
                    var left=c+u*rim;
                    var right=c+v*rim;
                    int k=(j*13+floor*5+seed*3)%17;
                    bool visible=(seed==0 || seed==1) && j>=n/4 && j<n*.68f;
                    bool shop=visible && floor==0;
                    float inset=shop || k%3==0 ? bayDepth : bayDepth*.67f;
                    Vector3 l=a-u*inset, q=b-v*inset;
                    uint pane=k switch
                    {
                        2 or 5 or 6 => 0x0a9c774du,
                        3 or 11 or 15 => 0x04425a62u,
                        9 or 13 => 0x0426343eu,
                        _ => shop ? 0x095c4734u : 0x01344342u
                    };
                    m.Quad(l+Up(.25f),l+Up(3.29f),q+Up(3.29f),q+Up(.25f),pane);
                    if(j%2==0)
                    {
                        m.Beam(a+Up(1.74f),a-u*bayDepth+Up(1.74f),.153f,3.17f,Seat);
                        m.Beam(a+Up(.16f),a+Up(3.32f),.213f,.23f,Ivory);
                    }
                    else m.Beam(a+Up(.16f),a+Up(3.32f),.081f,.1f,Bronze);
                    if(k<6 || shop && j%2==0)
                        m.Beam(a+Up(2.97f),b+Up(2.97f),.14f,.059f,Glow);
                    if(visible) Room(detail??m,leaves,a,b,u,v,shop,inset,k,j);
                    bool bridge=(j>=gate && j<gate+bays) ||
                                (floor==2 && ((seed==3 && (j==14 || j==15)) ||
                                              (seed==5 && (j==4 || j==5))));
                    if(visible && !bridge && glass!=null)
                    {
                        // A single skin runs between the existing uprights.
                        // Keep the stall handover and lift landing open.
                        float sill=shop ? (j%4==3 ? 2.46f : 1.21f) : .25f;
                        var low=Up(sill);
                        var high=Up(3.24f);
                        glass.Quad(a+low,a+high,b+high,b+low,Glass);
                        if(shop) m.Beam(a+low,b+low,.049f,.045f,Bronze);
                    }
                    if(floor!=0 && !bridge)
                    {
                        m.Beam(left+Up(.37f),right+Up(.37f),.19f,.34f,Shell);
                        m.Beam(left+Up(1.27f),right+Up(1.27f),.069f,.076f,Metal);
                        m.Beam(left+Up(.48f),left+Up(1.27f),.065f,.068f,Metal);
                        // Plant the occupied fronts around, rather than
                        // across, their washing lines and working rails.
                        bool lowerGarden=seed==0 && j>=14 && j<=17;
                        bool upperGarden=seed==1 && floor==2 && (j==5 || j==10);
                        if(lowerGarden || upperGarden)
                            BalconyGarden(m,leaves,left,right,u,v,j,floor,upperGarden);
                        else if(visible && (k%4==0 || k==9 || k==5 || k==7))
                        {
                            m.Beam(left-u*.23f+Up(.46f),right-v*.23f+Up(.46f),.46f,.49f,Seat);
                            for(int i=0;i<7;i++)
                            {
                                var root=Vector3.Lerp(left,right,i/6f)+Up(.67f)-u*.136f;
                                leaves.Bough(root,R(i*2.41f)*.33f+Up(.39f+.092f*(k%4)),
                                    R(i*2.41f+1.57f)*.31f,.096f,0x354221,0x83993b,.17f,.12f);
                            }
                            Trail(leaves,left+u*.13f+Up(.73f),u,j+floor);
                            Trail(leaves,Vector3.Lerp(left,right,.34f)+u*.127f+Up(.73f),u,j+floor+4);
                        }
                        else if(k%5==0) Trail(leaves,left+u*.16f+Up(.55f),u,j+floor);
                    }
                    if(staff!=null && floor==2)
                    {
                        if(j==6) Linen(staff,left-u*.56f,right-v*.56f,u);
                        if(j==7)
                        {
                            var bar=Vector3.Lerp(left,right,.25f)+Up(1.27f);
                            var radial=Vector3.Lerp(u,v,.25f).normalized;
                            var feet=bar-Up(1.02f)-radial*.52f;
                            RidgeWaterfront.Resident(staff,feet,true,false,Mathf.Atan2(-radial.x,radial.z),bar);
                        }
                    }
                    if(detail==null || j<5 || j>21) continue;
                    Vector3 centre=(a+b)*.5f;
                    if(floor==1 && (j==16 || j==17))
                        RidgeWaterfront.Attendant(detail,centre+(u+v)*.42f+Up(.25f),true,j==16,j==16 ? .82f : 2.77f);
                    if(floor==0 && j==15)
                        RidgeWaterfront.Attendant(detail,centre+u*.23f+Up(.25f),true,false,.77f);
                    if(floor>0) detail.Beam(centre+Up(.4f),centre+Up(3.18f),.056f,.06f,Metal);
                    if(k<5)
                    {
                        for(int i=0;i<4;i++)
                            detail.Beam(a+u*.064f+Up(2.39f+i*.16f),b+v*.064f+Up(2.39f+i*.16f),
                                .073f,.071f,Bronze);
                    }
                    if(j==15 && floor==1 || j==16 && floor==2)
                        Linen(detail,left-u*.61f,right-v*.61f,u);
                }
                r-=seed%2==0 ? .34f : .23f;
                if(seed==1 || seed==3 || seed==5) p+=V(.46f,0,.13f);
            }
            Vector3 roof=p+Up(levels*Storey+.11f);
            m.Drum(roof+Up(.047f),r+1.14f,r+1.068f,.167f,Pavers,n);
            // Keep the central route open on the lift and viaduct roofs.
            // The planting terraces are partial arcs around their lanterns.
            bool through=seed==4 || seed==2;
            float first=seed==2 ? 1.61f : through ? 1.93f : 1.14f+.49f*(seed%3);
            float sweep=seed==2 ? 2.10f : through ? 2.44f : seed%2==0 ? 2.65f : 3.86f;
            int beds=through ? 2 : 3;
            for(int j=0;j<beds;j++)
            {
                float a=first+j*sweep/beds, b=a+sweep/beds-.091f;
                float outer=r+1.03f-.27f*(j%2);
                float inner=outer-(j==1 ? 1.94f : 1.21f);
                float lift=.38f+.22f*j;
                m.Arc(roof+Up(.12f+.5f*lift),inner,outer,lift,Shell,a,b,7);
                m.Arc(roof+Up(.128f+lift),inner+.105f,outer-.102f,.036f,0x01384425,a+.017f,b-.017f,7);
                for(int k=0;k<8;k++)
                {
                    Vector3 ray=R(Mathf.Lerp(a,b,(k+.5f)/8));
                    Vector3 plant=roof+ray*(outer-.65f)+Up(lift+.146f);
                    var side=Vector3.Cross(ray,Vector3.up);
                    RidgeGrove.Spray(leaves,plant,ray*.57f+Up(.42f+.11f*(k%4)),side*.51f,.137f,
                                    0x263d20,(k+seed)%4==0 ? 0xa09852u : 0x749135u,.21f,1);
                    if(seed==1 && j==0 && k%2==1)
                    {
                        RidgeGrove.Crown(leaves,plant+Up(.049f),.81f+.117f*(k%3),41+k);
                        if(k==5) Cascade(leaves,plant+ray*.68f,ray,35,12);
                    }
                    if(k%4==1) Trail(leaves,plant+ray*.72f,ray,k+j+seed);
                }
            }
            if(seed!=4)
            {
                float dx=through ? 2.79f : 1.89f;
                var platform=roof+V(dx,.36f,seed==3 ? 1.45f : 0);
                m.Housing(platform,V(through ? 1.94f : 3.51f,.51f,5.02f),.63f,.09f,Shell);
            }
            Vector3 lantern=roof+V(through ? 2.79f : 1.89f,.605f,seed==3 ? 1.45f : 0);
            if(seed%2==1)
            {
                for(int i=-2;i<=2;i+=4)
                for(int j=-1;j<=1;j+=2)
                {
                    Vector3 foot=lantern+V(j*.91f,0,i);
                    m.Pipe(foot,foot+Up(2.14f),.1f,Shell,6);
                }
                for(int i=-4;i<=4;i++)
                    m.Beam(lantern+V(-1.49f,2.26f,i*.61f),lantern+V(1.49f,2.09f,i*.61f),.46f,.14f,
                        i%2==0 ? Ivory : Plank);
            }
            else if(!through)
            {
                m.Housing(lantern+Up(.73f),V(2.96f,1.49f,4.24f),.54f,.07f,Glass);
                m.Housing(lantern+Up(1.54f),V(3.47f,.24f,4.81f),.68f,.07f,Shell);
                for(int j=-2;j<=2;j++)
                    m.Box(lantern.x,lantern.y+1.703f,lantern.z+.77f*j,2.99f,.091f,.51f,Enamel);
            }
            else if(seed==2)
                for(int j=-2;j<=2;j++)
                    m.Box(lantern.x,lantern.y+.26f,lantern.z+.84f*j,1.37f,.53f,.49f,Glass);
            float treeAngle=seed==2 ? 3.2f : through ? 3.62f : first+sweep*.5f;
            Tree(m,leaves,roof+R(treeAngle)*(r+.08f)+Up(.73f),3.5f+seed%3*.68f,seed);
        }

        static void BalconyGarden(ValleyMesh m,ValleyMesh leaves,
                                  Vector3 a,Vector3 b,Vector3 u,Vector3 v,
                                  int bay,int floor,bool far)
        {
            // Recess a planter in the rail. The interior side stays free
            // for walking. Long shoots start in the soil, overhang the
            // ledge, then hang down across the exposed concrete face.
            bool low=!far && (floor==1 && (bay==16 || bay==17) || floor==2 && bay==16);
            float height=low ? .65f : .765f;
            int seed=bay+floor*11;
            Vector3 left=a-u*.155f, right=b-v*.155f;
            var baseLine=Up((height+.245f)*.5f);
            m.Beam(left+baseLine,right+baseLine,.51f,height-.245f,Seat);
            m.Beam(left+Up(height-.034f),right+Up(height-.034f),.564f,.099f,Shell);
            m.Beam(left+Up(height+.018f),right+Up(height+.018f),.493f,.029f,0x01343b23);
            for(int j=0;j<7;j++)
            {
                float t=(j+.5f)/7;
                Vector3 ray=Vector3.Lerp(u,v,t).normalized;
                Vector3 root=Vector3.Lerp(left,right,t)+Up(height+.024f)+ray*(.093f*Mathf.Sin(j*1.95f));
                float spread=low ? .255f : .42f+.11f*Mathf.Sin(seed+2.12f*j);
                for(int k=0;k<6;k++)
                {
                    float angle=k*2.4f+seed+j;
                    Vector3 reach=R(angle)*(.9f*spread)+Up(spread*(.53f+.24f*(k%4)));
                    Vector3 side=R(angle+1.57f)*(.63f*spread);
                    uint light=(seed+j)%3==0 ? 0x9da43au : k%2==1 ? 0x798f29u : 0x568034u;
                    RidgeGrove.Spray(leaves,root,reach,side,.13f*spread,0x1f3517,light,.113f,1);
                    if(k==1) leaves.Bough(root,reach*.78f,side*.75f,.08f,0x233618,light,.068f,.078f);
                }
                if(j!=1 && j!=5 && (j!=3 || low)) continue;
                var lip=Vector3.Lerp(a,b,t)+Up(height+.08f)+ray*.169f;
                leaves.Pipe(root,lip,.023f,0x405620,4,.8f,false);
                int length=low ? 6+j%3 : 9+(seed+j*5)%12;
                // Keep heads and hands beneath the centre rail visible.
                if(floor==2 && !far && bay==17 && j!=5) length=6;
                Cascade(leaves,lip,ray,seed+j,length);
            }
            if(low || !(bay==17 || far && bay==5)) return;
            var trunk=Vector3.Lerp(left,right,.51f)+Up(height);
            var tip=trunk+(u+v)*.112f+Up(1.03f);
            RidgeGrove.Limb(m,trunk,tip,.053f,.41f,seed);
            RidgeGrove.Crown(leaves,tip,far ? .85f : .63f,seed*31);
        }

        static void Cascade(ValleyMesh leaves,Vector3 start,Vector3 ray,int seed,int length)
        {
            Vector3 lateral=Vector3.Cross(ray,Vector3.up);
            var last=start;
            for(int i=0;i<length;i++)
            {
                float t=i/(float)length;
                float phase=i*2.39996f+seed;
                float spread=.47f*(1-.64f*t)*(.98f+.18f*Mathf.Sin(phase));
                Vector3 q=start+ray*(.061f+.057f*Mathf.Sin(i*.44f))
                    +lateral*(.143f*Mathf.Sin(i*.4f+seed)) - Up(.127f*i);
                leaves.Pipe(last,q,.021f*(1-.58f*t),0x374b17,4,.8f,false);
                for(int side=-1;side<=1;side+=2)
                {
                    var wing=lateral*(side*.67f*spread)+ray*(.151f+.082f*Mathf.Cos(phase+side));
                    var axis=wing-Up(spread*(.39f+.26f*Mathf.Sin(phase+side)));
                    Vector3 width=Vector3.Cross(ray,axis).normalized*spread*.5f;
                    uint paint=(seed+i+side)%3==0 ? 0xa7aa38u : side<0 ? 0x87a231u : 0x55752au;
                    RidgeGrove.Spray(leaves,q,axis,width,.188f,0x223818,paint,.126f,1);
                }
                last=q;
            }
        }

        static void Linen(ValleyMesh m,Vector3 a,Vector3 b,Vector3 outward)
        {
            foreach(var post in new[]{a,b})
                m.Pipe(post+Up(.26f),post+Up(3.36f),.026f,Metal,5);
            m.Cable(a+Up(2.54f),b+Up(2.54f),.074f,.011f,Dark);
            for(int i=0;i<4;i++)
            {
                uint fabric=i==1 ? 0x01985c43u : i==2 ? 0x0197afbau : Ivory;
                Vector3 Point(float t,float drop)
                {
                    float u=i*.24f+.026f+t*.224f;
                    float y=2.54f-.296f*u*(1-u)-drop*(.82f+.13f*(i%3)+.044f*Mathf.Sin(t*13+i));
                    return Vector3.Lerp(a,b,u)+Up(y)+outward*(.049f*Mathf.Sin(t*16+i)+drop*.095f);
                }
                for(int k=0;k<8;k++)
                {
                    float l=k/8f,r=(k+1)/8f;
                    m.Quad(Point(l,0),Point(r,0),Point(r,1),Point(l,1),fabric);
                    m.Quad(Point(l,0),Point(l,1),Point(r,1),Point(r,0),fabric);
                }
            }
        }

        static void Room(ValleyMesh m, ValleyMesh leaves, Vector3 a, Vector3 b, Vector3 u, Vector3 v,
                         bool shop,float depth,int seed,int bay)
        {
            Vector3 At(float t,float h,float d) => Vector3.Lerp(a-u*d,b-v*d,t)+Up(h);
            if(seed%5==1)
            {
                m.Beam(At(.04f,1.74f,depth*.68f),At(.96f,1.74f,depth*.68f),.14f,2.83f,Glass);
                m.Beam(At(.5f,.24f,depth*.57f),At(.5f,3.21f,depth*.57f),.073f,.073f,Metal);
                m.Beam(At(0,1.42f,depth*.57f),At(1,1.42f,depth*.57f),.09f,.052f,Bronze);
                return;
            }
            m.Beam(At(.04f,2.82f,.3f),At(.96f,2.82f,.3f),.37f,.18f,Plank);
            if(shop || seed%3==0)
                m.Beam(At(.17f,2.71f,.24f),At(.83f,2.71f,.24f),.093f,.057f,0xbef4bf7d);
            if(shop && bay%4!=3)
            {
                m.Beam(At(.04f,.67f,.21f),At(.95f,.67f,.21f),.48f,.86f,seed%2==0 ? Plank : Seat);
                m.Beam(At(.025f,1.13f,.21f),At(.975f,1.13f,.21f),.61f,.11f,Shell);
            }
            for(int row=0;row<(shop ? 3 : 1);row++)
            {
                float h=1.17f+row*.51f;
                float d=shop && row==0 ? .19f : depth-.26f;
                m.Beam(At(.02f,h,d),At(.98f,h,d),.335f,.066f,Plank);
                int n=3+(seed+row)%3;
                for(int i=0;i<n;i++)
                {
                    float x=(i+.5f)/n;
                    int k=bay*5+row*3+i;
                    float high=.13f+.043f*(k%6);
                    var basePoint=At(x,h+.036f,d);
                    uint paint=Goods(k+seed);
                    if(k%4==0)
                    {
                        m.Pipe(basePoint,basePoint+Up(high),.087f,paint,7,1.18f);
                        if(!shop)
                            for(int j=0;j<5;j++)
                                leaves.Bough(basePoint+Up(high),R(j*1.25f)*.24f+Up(.26f),
                                    R(j*1.25f+1.57f)*.14f,.06f,0x284025,0x78974a,.15f,.03f);
                    }
                    else
                    {
                        m.Beam(At(x-.36f/n,h+high*.5f,d),At(x+.36f/n,h+high*.5f,d),.18f,high,paint);
                    }
                }
            }
            if(!shop && seed%2==0)
            {
                m.Beam(At(.07f,1.64f,.16f),At(.37f,1.64f,.16f),.12f,2.34f,
                    seed%4==0 ? 0x01966853u : 0x01b4aa95u);
            }
        }

        static Vector3 Shaft(ValleyMesh m, ValleyMesh frit, ValleyMesh windows, Vector3 p, int floors)
        {
            var design=RidgeScale.Get("Lift-east");
            var fit=RidgeKit.Factor(design);
            float span=Mathf.Max(fit.x,fit.z);
            float height=Mathf.Max(floors*Storey+.65f,
                (floors-1)*Storey+design.HeightM+RidgeKit.LiftDatum(true,fit.y)+.18f);
            Vector3 front=R(Mathf.PI*.65f), across=Vector3.Cross(Vector3.up,front);
            // The upper lift projects past the garden bench onto the slope.
            if(p.y>Floor)
                m.Drum(p-Up((p.y+.13f)*.5f),1.71f*span,1.54f*span,p.y+.17f,Mortar,20);
            float pitch=Mathf.PI*.1f;
            for(int k=0;k<20;k++)
            {
                Vector3 a=p+R(k*pitch)*(1.48f*span),b=p+R((k+1)*pitch)*(1.48f*span);
                if(k<4 || k>=9)
                {
                    // Polished outer panes, cobalt laminated backing. The
                    // reveals are visible from both banks and in reflection.
                    frit.Quad(a,a+Up(height),b+Up(height),b,Cobalt);
                    m.Quad(b,b+Up(height),a+Up(height),a,
                        k%3==1 ? 0x121359c9u : k%3==0 ? 0x0613378au : 0x08092473u);
                }
                else
                {
                    // At each stop the central arc opens above the sill.
                    // Transoms bridge the blind strip between successive doors.
                    for(int level=0;level<floors;level++)
                    {
                        Vector3 head=Up(level*Storey+Mathf.Min(Storey,2.83f*fit.y+RidgeKit.LiftDatum(true,fit.y)));
                        Vector3 ring=Up((level+1)*Storey+.23f);
                        windows.Quad(a+head,a+ring,b+ring,b+head,Glass);
                        m.Beam(a+head,b+head,.045f,.05f,Metal);
                    }
                }
                if(k>4 && k<9) continue;
                m.Pipe(a,a+Up(height),k==4 || k==9 ? .088f : .052f,k%3==0 ? Metal : Enamel,6);
            }
            for(int j=0;j<=floors;j++)
            {
                Vector3 q=p+Up(j*Storey+.23f);
                m.Arc(q,1.39f*span,1.56f*span,.116f,Metal,0,2*Mathf.PI,20);
                m.Beam(q-front*(1.21f*span)-across*.72f,q-front*(1.21f*span)+across*.72f,.105f,.054f,Glow);
            }
            m.Drum(p+Up(height),1.68f*span,1.55f*span,.32f,Ivory,20);
            m.Drum(p+Up(height+.27f),1.25f*span,1.17f*span,.24f,Metal,16);
            for(int sign=-1;sign<=1;sign+=2)
            {
                Vector3 guide=p+Vector3.Scale(across*(sign*1.29f),fit);
                m.Pipe(guide,guide+Up(height),.056f,Metal,6);
                Vector3 winch=guide-front*.36f+Up(height-.5f);
                m.Pipe(winch-across*.065f,winch+across*.065f,.302f,Bronze,10);
                for(int j=-1;j<=1;j+=2)
                {
                    Vector3 cable=winch+front*(.297f*j);
                    m.Pipe(cable,cable-Up(height-.47f),.027f,Metal,5);
                }
            }
            return Up(RidgeKit.EastDeck+.0005f)+across*.16f+front*.15f;
        }

        static void Trail(ValleyMesh leaves, Vector3 p, Vector3 outward,int seed)
        {
            Vector3 cross=Vector3.Cross(Vector3.up,outward);
            int n=7+seed%10;
            var stem=p-outward*.15f;
            for(int i=0;i<n;i++)
            {
                float phase=i*2.4f+seed;
                float radius=(.252f-.147f*i/n)*(1+.21f*Mathf.Sin(phase*.71f));
                Vector3 q=p-Up(.134f*i)+cross*(.138f*Mathf.Sin(i*.43f+seed))
                    +outward*(.079f+.043f*Mathf.Cos(phase*.68f));
                leaves.Pipe(stem,q,.019f,0x34421d,4,.87f,false);
                stem=q;
                for(int k=0;k<3;k++)
                {
                    float angle=phase+2.09f*k;
                    var branch=cross*(Mathf.Sin(angle)*radius)+outward*(.088f+.055f*Mathf.Cos(angle));
                    var blade=Vector3.Cross(Vector3.up,branch).normalized*(radius*.44f);
                    var tip=q+branch-Up(.14f+.083f*Mathf.Sin(angle*1.25f));
                    uint paint=(seed+k)%3==0 ? 0x779737u : i%3==1 ? 0x9ba039u : 0x648332u;
                    RidgeGrove.Spray(leaves,q,tip-q+Up(.075f),blade*1.33f,.102f,0x314323,paint,.16f,1);
                    if(k==0) leaves.Bough(q,branch-Up(.098f),blade,.11f,0x26391f,paint,.18f,.09f);
                }
            }
        }

        // Raised gardens follow the bulb of the walk and contain the roots
        // of the two nearest trees. Warm points mark the slatted seats.
        static void Garden(ValleyMesh m, ValleyMesh detail, ValleyMesh leaves)
        {
            void Plant(Vector3 p,float r,int seed)
            {
                m.Drum(p+Up(.156f),r,r+.085f,.331f,Seat,18);
                m.Drum(p+Up(.334f),r+.11f,r+.084f,.097f,Shell,18);
                m.Drum(p+Up(.385f),r-.045f,r-.063f,.052f,0x013b372b,18);
                int count=Mathf.CeilToInt(r*11);
                for(int i=0;i<count;i++)
                {
                    float angle=2*Mathf.PI*i/count;
                    var foot=p+R(angle)*(r-.22f-.19f*Mathf.Sin(i*4.7f))+Up(.405f);
                    uint fresh=(seed+i/4)%3==0 ? 0x8ea649u : 0x607d31u;
                    for(int k=0;k<6;k++)
                    {
                        float a=k*2.4f+i;
                        var tip=R(a)*(.29f+k*.025f)+Up(.21f+.074f*((i+k)%4));
                        if(k==0) leaves.Bough(foot,tip,R(a+1.57f)*.21f,.088f,0x264527,fresh,.1f,.03f);
                        else RidgeGrove.Spray(leaves,foot,tip,R(a+1.57f)*.26f,.088f,0x264527,fresh,.1f,1);
                        if((i+seed)%3!=1)
                        {
                            var bloom=foot+tip*.89f;
                            leaves.Bough(bloom,R(a)*.112f+Up(.05f),R(a+1.57f)*.077f,
                                .04f,0x503853,i%4==0 ? 0xd8b575u : 0xbc92ccu,.16f,.04f);
                        }
                    }
                }
                if(r<1.3f) return;
                for(int i=0;i<3;i++)
                    detail.Arc(p+Up(.479f),r+.073f+i*.133f,r+.19f+i*.133f,.085f,Plank,.38f,2.4f,14);
                for(int i=0;i<4;i++)
                {
                    var direction=R(.49f+i*.59f);
                    var foot=p+direction*(r+.28f);
                    detail.Beam(foot,foot+Up(.453f),.068f,.11f,Metal);
                    detail.Beam(foot+Up(.31f),foot+Up(.394f),.068f,.16f,Glow);
                }
            }
            Plant(V(10.28f,Floor,-69),1.33f,1);
            Plant(V(11.52f,Floor,-71.46f),.94f,0);
            Plant(V(16.97f,Floor,-55.94f),.96f,2);
            Plant(V(11.91f,Floor,-61.98f),.58f,0);
            Plant(V(13.44f,Floor,-77.1f),.79f,4);
            Plant(V(12.9f,Floor,-90.08f),1.39f,1);
            // Low distribution cart by the lift, waiting in the clear strip.
            Vector3 cart=V(15.37f,Floor,-58.23f);
            Vector3 axis=R(1.21f), b=Vector3.Cross(axis,Vector3.up);
            var push=cart+axis*.804f+Up(1.105f);
            detail.Pipe(push-b*.341f,push+b*.341f,.017f,Bronze,6);
            for(int side=-1;side<=1;side+=2)
                detail.Beam(push+b*(side*.326f),cart+axis*.49f+Up(.99f)+b*(side*.42f),.049f,.055f,Metal);
            RidgeWaterfront.Resident(detail,cart+axis*1.337f,true,false,2.78f,push);
            RidgeWaterfront.Attendant(detail,cart+b*.87f-axis*.26f,true,true,-1.08f);
            for(int j=-1;j<=1;j+=2)
            {
                const float radius=.155f;
                Vector3 hub=cart+axis*(j*.49f)+Up(radius);
                for(int k=-1;k<=1;k+=2)
                {
                    var u=hub+b*(k*.42f);
                    detail.Pipe(u-b*.074f,u+b*.074f,radius,Dark,8);
                    detail.Pipe(u-b*.086f,u+b*.086f,.073f,Metal,7);
                    detail.Beam(u,u+Up(.83f),.05f,.045f,Metal);
                }
                detail.Beam(hub-b*.42f+Up(.84f),hub+b*.42f+Up(.84f),.05f,.046f,Metal);
            }
            for(int j=0;j<2;j++)
            {
                var deck=cart+Up(.29f+.39f*j);
                detail.Beam(deck-axis*.7f,deck+axis*.7f,.79f,.132f,0x014c654cu);
                for(int k=0;k<4;k++)
                {
                    var pot=deck+axis*(k*.31f-.47f)+Up(.07f);
                    detail.Pipe(pot,pot+Up(.22f),.107f,0x97654d,7,1.27f);
                    for(int i=0;i<5;i++)
                        leaves.Bough(pot+Up(.21f),R(i*1.25f)*.23f+Up(j*.166f+.07f),
                            R(i*1.25f+1.57f)*.119f,.052f,0x2b4b24,0x719933,.24f,.02f);
                }
            }
        }

        // The three prototypes retain their original scale and bearing on
        // the lower quay. Each other socket reuses a tree at its own height.
        internal static (string name, float height, int phase) TreeDesign(int seed) => (seed % 3) switch
        {
            1 => ("QuayParasol", 6.76f, 7),
            2 => ("QuayTier", 10.63f, 2),
            _ => ("QuayUpright", 8.6f, 9)
        };

        static void Tree(ValleyMesh m, ValleyMesh leaves, Vector3 foot, float h, int seed)
        {
            if (seed == 3 && h > 12)
            {
                MarketTree(m, leaves, foot, h, seed);
                return;
            }

            var (name, height, phase) = TreeDesign(seed);
            var rotation = Quaternion.Euler(0f, (phase - seed) * Mathf.Rad2Deg, 0f);
            // Clear the lift at the second landing and stagger the gallery crowns.
            float spread = seed == phase ? 1f : seed == 1 ? .84f : .91f + .032f * (seed % 5);
            var scale = new Vector3(spread, 1, spread) * (h / height);
            var pose = Matrix4x4.TRS(foot,rotation,scale);
            m.AddStand(name+"Wood",pose);
            leaves.AddStand(name+"Leaf",pose);
        }

        // One crown reaches across the balcony and avoids the moving lift.
        // Its five joints and the trailing plants belong only to this landing.
        static void MarketTree(ValleyMesh m, ValleyMesh leaves, Vector3 foot, float h, int seed)
        {
            float radius=h*.026f;
            Vector3 stem=foot+R(seed)*(.079f*h)+Up(h*.36f);
            Vector3 fork=stem+R(seed+1.85f)*(.103f*h)+Up(h*.24f);
            RidgeGrove.Limb(m,foot-Up(.14f),stem,radius,.76f,seed*19);
            RidgeGrove.Limb(m,stem,fork,radius*.8f,.75f,seed*19+1);
            var elbow=fork+V(-1.87f,2.52f,-.84f);
            var leader=elbow+V(-1.85f,.82f,-.91f);
            RidgeGrove.Limb(m,fork,elbow,.179f,.73f,801);
            var previous=elbow;
            for(int k=0;k<5;k++)
            {
                var joint=Vector3.Lerp(elbow,leader,k*.25f)+Up(.16f*Mathf.Sin(k*.7854f));
                if(k!=0) RidgeGrove.Limb(m,previous,joint,.14f-.014f*k,.885f,802+k);
                previous=joint;
                var tip=joint+V(.39f-k*.059f,k%2==0 ? .46f : -.11f,k%2==0 ? 1.16f : -.96f);
                RidgeGrove.Limb(m,joint,tip,.061f,.37f,820+k);
                RidgeGrove.Crown(leaves,tip,k==3 ? 1.17f : 1.43f,410+3*k);
                if(k==1 || k==3) Trail(leaves,tip,Vector3.left,k+2);
            }
            for(int i=0;i<7;i++)
            {
                var d=R(i*2.4f+seed*.46f);
                var q=i%3==1 ? stem : fork;
                var b=fork+d*(h*(.17f+.06f*(i%3)))+Up(h*(.09f+.045f*(i%4)));
                var a=b+d*(.105f*h)+Up(h*(.078f+.037f*(i%3)));
                RidgeGrove.Limb(m,q,b,radius*.47f,.57f,seed*19+2*i+2);
                RidgeGrove.Limb(m,b,a,radius*.28f,.39f,seed*19+2*i+3);
                RidgeGrove.Crown(leaves,a,h*.182f,seed*31+i);
            }
        }
    }
}
