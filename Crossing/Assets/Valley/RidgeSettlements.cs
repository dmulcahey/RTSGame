#nullable enable
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    // Atlas 1.0 CU-W01 and FS-W01. The lunar collecting station is adapted
    // to a wet, inhabited bank. Nothing here participates in simulation.
    internal sealed class RidgeSettlements : MonoBehaviour
    {
        const int FirstLane=18, ReceivingLane=43;
        internal const float DriveHalfWidth=2f, DriveReach=6f;
        const float MaxDriveReach=2*DriveReach;
        const uint Stone = 0x019f9d92, Ivory = 0x01ece6d2, Dark = 0x262f37,
            Steel = 0x65717b, Brass = 0xd29a4e, Blue = 0x1554ad,
            Strip = 0xbfffc878, Glass = 0x1f4861, Basalt = 0x0144494a,
            Chalk = 0x01d9d7c8, Tile = 0x01878780, Hearth = 0x1ed39b60,
            Copper = 0xad7041, Graphite = 0x333b42, Enamel = 0xd5c9b2;
        readonly List<Mesh> meshes = new();
        readonly List<(Transform car, float bottom, float range, float phase, float step, float yaw)> lifts = new();
        Vector4 drives;
        Vector2 driveEnds,driveBends;
        RidgePlanting stands = null!;
        Material works = null!, leaf = null!;
        static Vector3 V(float x, float y, float z) => new Vector3(x,y,z);
        static Vector3 Y(float y) => Vector3.up * y;
        static Vector3 R(float angle) => ValleyMesh.Radial(angle);
        static Transform Child(Transform parent, string label)
        {
            var go = new GameObject(label) {layer = parent.gameObject.layer};
            go.transform.SetParent(parent,false);
            return go.transform;
        }

        internal static void Build(Transform basin, Material alloy, Material foliage, RidgePlanting stands)
        {
            var site = Child(basin,"Ridge | river wards").gameObject.AddComponent<RidgeSettlements>();
            site.stands = stands;
            site.Make(alloy,foliage);
        }

        // The caller supplies a discovered entrance in world space. The
        // kit faces local -Z and the service yard extends along local +Z.
        // Orient before baking because instanced plants store world poses.
        internal static GameObject HomeWard(Transform basin, Material alloy, Material foliage,
                                            Side faction, int seat, Vector3 entrance, RidgeMap survey)
        {
            const int liveLayer = 8;
            var host = Child(basin,"Ridge | home ward");
            host.gameObject.layer = liveLayer;
            host.SetPositionAndRotation(entrance,Quaternion.Euler(0,seat==1 ? 90 : -90,0));
            var site = host.gameObject.AddComponent<RidgeSettlements>();
            site.works = alloy;
            site.leaf = foliage;
            // Never register private scenery with the public valley stands.
            site.stands = new RidgePlanting(foliage,liveLayer);
            int district = faction==Side.Custodians ? 1 : -1;
            site.Ward(district,district,true);
            if(survey.Wilds && !survey.Flanks)
            {
                site.driveEnds.x=site.Headland(survey,site.drives.y,out site.driveBends.x);
                site.driveEnds.y=site.Headland(survey,site.drives.z,out site.driveBends.y);
            }
            // Include inactive prefab levels, skinned children and any lamps.
            // The whole hierarchy stays out of the permanent cubemap.
            foreach(var part in host.GetComponentsInChildren<Transform>(true))
                part.gameObject.layer = liveLayer;
            return host.gameObject;
        }

        // Match ValleySurface. Retain a straight throat at the paving and
        // approach the end of the worn strip on a parallel tangent.
        internal static float DriveOffset(float inward,float reach,float bend)
        {
            float t=Mathf.Clamp01((inward-DriveHalfWidth)/(Mathf.Max(DriveReach,reach)-DriveHalfWidth));
            return bend*t*t*(3-2*t);
        }

        // Only the original survey participates. Check the centre and both
        // shoulders before placing a bend through the cultivated ground.
        bool ClearTurn(RidgeMap survey,float z,float reach,float bend)
        {
            for(float d=DriveHalfWidth;d<=reach;d+=.5f)
            {
                int x=RidgeLayout.OriginX+Mathf.RoundToInt((drives.x+drives.w*d)*1000);
                float centre=z+DriveOffset(d,reach,bend);
                for(int side=-1;side<=1;side++)
                    if(survey.Blocked(x,survey.MainY-Mathf.RoundToInt((centre+side*DriveHalfWidth)*1000)))
                        return false;
            }
            return true;
        }

        // The two gates may face different diagonal cuts in a field.
        // Prefer a straight join. Look sideways only when none lies ahead,
        // once at placement. Leave a short fading turnout on an open plot.
        float Headland(RidgeMap survey,float z,out float bend)
        {
            const float step=.25f;
            bend=0;
            for(float d=DriveReach-DriveHalfWidth;d<=MaxDriveReach;d+=step)
            {
                float x=drives.x+drives.w*d;
                if(ValleyTerrain.ParcelEdge(survey,x,z)<=step)
                    return Mathf.Clamp(d+step,DriveReach,MaxDriveReach);
            }
            // Favor the gentlest turn. The maximum excursion keeps the
            // two approaches separate even when they bend toward each other.
            for(float d=MaxDriveReach;d>DriveReach;d-=1)
            for(float shift=step;shift<=.7f*(d-DriveHalfWidth);shift+=step)
            for(int side=-1;side<=1;side+=2)
            {
                float turn=side*shift;
                if(ValleyTerrain.ParcelEdge(survey,drives.x+drives.w*d,z+turn)>step) continue;
                if(!ClearTurn(survey,z,d,turn)) continue;
                bend=turn;
                return d;
            }
            return 0;
        }

        // Never stamp a private arrival into the shared survey. A concealed
        // entrance gives both the field material and the verge a zero mask.
        internal static Vector4 Drives(GameObject? home,out Vector2 ends,out Vector2 bends)
        {
            if(home!=null && home.activeInHierarchy && home.TryGetComponent<RidgeSettlements>(out var site))
            {
                ends=site.driveEnds;
                bends=site.driveBends;
                return site.drives;
            }
            ends=bends=default;
            return default;
        }

        // Call beside FrameShops after resolving this observer's visibility.
        // Inactive roots also stop normal lift and cart updates.
        internal static void DrawHome(GameObject? root, RidgePlanting.Submissions plants, float seconds)
        {
            if(root != null && root.activeInHierarchy && root.TryGetComponent<RidgeSettlements>(out var site))
            {
                site.PresentLifts(seconds);
                plants.Add(site.stands);
            }
        }

        void Make(Material alloy, Material foliage)
        {
            works = alloy;
            leaf = foliage;
            foreach (int shore in new[]{-1,1})
            foreach (int end in new[]{-1,1})
                Ward(shore,end);
        }

        Transform Batch(Transform parent, string name, ValleyMesh data, Material material, bool casts=true)
        {
            var child = Child(parent,name);
            var mesh = data.Bake(name);
            meshes.Add(mesh);
            child.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = child.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            data.PlaceChildren(child,material);
            stands.Add(data,child,material);
            renderer.shadowCastingMode = casts ? ShadowCastingMode.On : ShadowCastingMode.Off;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            return child;
        }

        void PresentLifts(float t)
        {
            foreach (var lift in lifts)
            {
                float cycle = Mathf.Clamp01(.5f + .64f*Mathf.Sin(t*.29f+lift.phase));
                float travel = lift.range*Mathf.SmoothStep(0,1,cycle);
                lift.car.localPosition = Y(lift.bottom + travel);
                // Only the quay entrance faces out. Finish turning before
                // the first bridge and face the hall at all upper landings.
                if(lift.step>0)
                    lift.car.localRotation = Quaternion.Euler(0,Mathf.SmoothStep(0,lift.yaw,(travel/lift.step-.1f)/.8f),0);
            }
        }

        void OnDestroy()
        {
            foreach (var mesh in meshes) Destroy(mesh);
        }

        // In ward space +Z is inland. Use a proper rotation so winding and
        // reflected normals agree on both fronts. Leave 18 and 43 open.
        void Ward(int shore, int end, bool home=false)
        {
            bool east = shore > 0;
            int s = shore * end;
            bool north = end > 0;
            string district = east ? (north ? "Ferry market" : "Garden court") :
                (north ? "Collector cut" : "Transfer yard");
            var root = Child(transform,district);
            // Centre the home on the four-metre receiving lane at 43. The
            // ward spans roughly -28..22 m across it and 0..22 m inland.
            if(home)
            {
                root.localPosition = V(-ReceivingLane*s,0,0);
                Vector3 side=root.TransformPoint(V(FirstLane*s,0,0));
                Vector3 main=root.TransformPoint(V(ReceivingLane*s,0,0));
                // Rim X, both Z centres, and direction from the ramp out to the field.
                drives=new Vector4(main.x,side.z,main.z,-Mathf.Sign(root.forward.x));
            }
            else
            {
                root.localPosition = V(0,0,end > 0 ? 36 : -10);
                root.localRotation = Quaternion.Euler(0,end > 0 ? 0 : 180,0);
            }
            var shell = new ValleyMesh();
            var detail = new ValleyMesh();
            var panes = new ValleyMesh();
            var trees = new ValleyMesh();
            // Recess the two access ramps into the apron. Keep a continuous
            // four metre clear path from the terrain roads to the dock doors.
            uint plinth = east ? Stone : 0x016d6c64u;
            shell.Housing(V(40*s,-.55f,10.51f),V(49.9f,1.46f,16.88f),.23f,.04f,plinth);
            shell.Box(15.525f*s,-.55f,1.06f,.95f,1.46f,2.02f,plinth);
            shell.Box(30.5f*s,-.55f,1.06f,21,1.46f,2.02f,plinth);
            shell.Box(54.95f*s,-.55f,1.06f,19.9f,1.46f,2.02f,plinth);
            Promenade(shell,detail,s,FirstLane+DriveHalfWidth,ReceivingLane-DriveHalfWidth,east);
            Promenade(shell,detail,s,ReceivingLane+DriveHalfWidth,64.9f,east);
            foreach (int x in new[]{FirstLane,ReceivingLane})
                Landing(root,shell,detail,panes,trees,x*s,s,east,north);
            // The public lift and the high fan exchange ends across the river.
            // Each secondary site has its own footprint, route and roof plant.
            float anchor = s*(north ? 31 : 55);
            if(east)
            {
                Garden(root,shell,detail,panes,trees,anchor,s,north,end);
                if(north) Market(root,shell,detail,panes,trees,s);
                else Court(root,shell,detail,panes,trees,s);
            }
            else
            {
                Collector(root,shell,detail,panes,trees,anchor,s,north || home,end);
                if(north) Cut(root,shell,detail,trees,s);
                else Freight(root,shell,detail,panes,trees,s);
            }
            RearTerraces(shell,detail,trees,s,east,north);
            RidgeWaterfront.Ward(root,works,leaf,shore,end,stands);
            Batch(root,"Quays and terraces",shell,works);
            RidgeGlass.Finish(Batch(root,"Glazing",panes,RidgeGlass.Clear,false));
            Batch(root,"Courtyard trees",trees,leaf);
            var fittings = Batch(root,"Balustrades and fittings",detail,works,false);
            var group = fittings.gameObject.AddComponent<LODGroup>();
            group.SetLODs(new[]{new LOD(.135f,new Renderer[]{fittings.GetComponent<MeshRenderer>()})});
            group.RecalculateBounds();
        }

        // Keep a flush 2.1 m opening from the new riverside stair at |X|=15.05
        // to the first ramp. The two pedestrian strips finish at y=.206.
        static void Promenade(ValleyMesh body, ValleyMesh trim, int s,
                               float start, float end, bool east)
        {
            // Stagger the stone bond across the runoff. The two paving tones
            // meet on the landing axis and share the alloy's rain response.
            int count=Mathf.CeilToInt((end-start)/1.27f);
            float unit=(end-start)/count;
            for(int line=0;line<12;line++)
            {
                float z=.54f+.737f*(line+.5f);
                float shift=line%2*.5f;
                for(int k=0;k<count+(line%2);k++)
                {
                    float a=start+unit*Mathf.Max(0,k-shift);
                    float b=start+unit*Mathf.Min(count,k+1-shift);
                    float x=(a+b)*.5f;
                    bool route=Mathf.Abs(x-(start+end)*.5f)<1.26f;
                    bool dark=(line*7+k*5+k*line)%11<3;
                    uint paint=east ? (route ? 0x02c3baabu : dark ? 0x02989185u : 0x02a9a296u)
                                    : (route ? 0x02979588u : dark ? 0x02686a65u : 0x02757974u);
                    body.Box(s*x,.191f,z,b-a-.014f,.03f,.721f,paint);
                }
            }
            float center=s*(start+end)*.5f;
            for(int j=-1;j<=1;j+=2)
            {
                trim.Box(center+j*1.42f,.209f,5.44f,.084f,.009f,7.26f,east ? Ivory : Brass);
                trim.Box(center+j*1.52f,.209f,5.44f,.056f,.009f,7.26f,Dark);
            }
            int bays = Mathf.CeilToInt((end-start)/2.16f);
            float pitch = (end-start)/bays;
            for(int i=0;i<bays;i++)
            {
                float x = s*(start + pitch*(i+.5f));
                body.Box(x,.245f,.42f,pitch-.014f,.15f,.22f,east ? Chalk : Basalt);
                float a=x-s*pitch*.5f, b=x+s*pitch*.5f;
                trim.Pipe(V(a,.29f,.42f),V(a,1.28f,.42f),.035f,Steel,6);
                if(i==bays-1) trim.Pipe(V(b,.29f,.42f),V(b,1.28f,.42f),.035f,Steel,6);
                for(int j=0;j<3;j++)
                    trim.Beam(V(a,.58f+.35f*j,.42f),V(b,.58f+.35f*j,.42f),
                        .052f,.046f,j==2 ? Brass : Steel);
                if(i%3==0)
                {
                    trim.Box(x,.326f,.42f,.41f,.034f,.079f,Strip);
                    trim.Box(x,.208f,.726f,.59f,.012f,.14f,Graphite);
                    for(int j=-3;j<=3;j++)
                        trim.Box(x+j*.075f,.217f,.726f,.024f,.012f,.15f,Steel);
                }
            }
        }

        void Landing(Transform root, ValleyMesh body, ValleyMesh trim, ValleyMesh glass,
                     ValleyMesh leaves, float x, int s, bool east, bool north)
        {
            bool inner = Mathf.Abs(x)<30;
            uint trimPaint = east ? Blue : Brass;
            uint wall = east ? Chalk : Graphite;
            // Leave a 5 mm joint on each side of the four-metre ramp.
            const float paving=2*DriveHalfWidth-.01f;
            body.Beam(V(x,-.025f,0),V(x,.168f,2.12f),paving,.084f,east ? 0x02989387u : 0x02606464u);
            body.Box(x,.188f,8.45f,paving,.046f,12.66f,east ? 0x02989387u : 0x02606464u);
            for(int j=-1;j<=1;j+=2)
            {
                float a=x+j*1.82f;
                trim.Beam(V(a,.03f,.03f),V(a,.22f,2.12f),.048f,.013f,Brass);
                trim.Box(a,.22f,7.57f,.048f,.013f,10.9f,Brass);
                if(!east) trim.Box(a-j*1.06f,.216f,8.92f,.13f,.013f,10.45f,Basalt);
            }
            for(int k=0;k<7;k++)
                trim.Box(x-1.5f+k*.5f,.219f,3.14f,.16f,.011f,.52f,east ? Chalk : Tile);
            body.Box(x,.222f,11.81f,3.24f,.015f,.094f,Tile);
            float height=inner==north ? 4.59f : 3.58f;
            body.Housing(V(x,.2f+height*.5f,16.48f),V(5.24f,height,4.09f),.5f,.16f,wall);
            body.Box(x,1.62f,14.4f,3.43f,2.87f,.18f,Dark);
            for(int j=0;j<11;j++)
                trim.Box(x,.377f+.249f*j,14.28f,3.15f,.232f,.078f,j==8 ? trimPaint : Steel);
            // In ward space the eave faces -Z. Its top is at 3.655 m in
            // both LODs, overlapping the smoked light by 13 mm on the east.
            RidgeKit.Place(root,east ? "DockCanopyCU" : "DockCanopyFS",V(x,.2f,14.04f),works);
            if(east) glass.Box(x,3.671f,13.33f,2.68f,.058f,.85f,Glass);
            if(height>4)
            {
                for(int j=-2;j<=2;j++)
                {
                    float u=x+.77f*j;
                    Recess(body,trim,glass,V(u-.38f,3.78f,14.09f),V(u+.38f,3.78f,14.09f),
                        .66f,.321f,j+3,true);
                }
            }
            // The ramp is visible from the opposite bank and both flanks.
            // Narrow rear windows leave the service routes around it free.
            ServiceWall(body,trim,glass,V(x,.18f,18.525f),Vector3.left,4.1f,height,east,-1);
            for(int side=-1;side<=1;side+=2)
                ServiceWall(body,trim,glass,V(x+side*2.62f,.18f,16.48f),
                    Vector3.forward*side,2.89f,height,east,-1);
            // Keep the same cover and slats. Leave a service strip along the
            // upper dock roof and turn the low roofs toward the approach.
            bool transverse=height>4;
            float coverX=x+(inner ? s : -s)*(transverse ? .95f : .29f);
            float coverZ=transverse ? 16.48f : (east ? 17.03f : 15.89f);
            float yaw=transverse ? 90 : 0;
            body.Housing(V(coverX,height+.29f,coverZ),V(3.73f,.29f,2.22f),.21f,.08f,east ? Ivory : Steel,yaw);
            for(int j=-3;j<=3;j++)
                body.Box(coverX+(transverse ? 0 : j*.46f),height+.447f,coverZ-(transverse ? j*.46f : 0),
                    .41f,.061f,1.77f,east ? (j%2==0 ? Stone : Chalk) : Dark,yaw);
            if(inner || !east)
            {
                float bay=x+3.2f*s;
                body.Housing(V(bay,.32f,9.95f),V(2.11f,.32f,5.02f),.29f,.07f,Stone);
                int n=inner==north ? 3 : 2;
                for(int i=0;i<n;i++)
                {
                    float z=8.32f+1.51f*i;
                    float h = i==1 ? 1.34f : .78f;
                    body.Housing(V(bay,.48f+h*.5f,z),V(1.98f,h,1.36f),.105f,.054f,
                        i==1 ? (east ? Steel : Copper) : wall);
                    for(int j=-1;j<=1;j+=2)
                        trim.Box(bay+j*.69f,.49f+h*.5f,z,.073f,h+.04f,1.38f,Dark);
                }
            }
            if(east) Bed(body,leaves,V(x+3.05f*s,.18f,6.05f),.83f,.77f,2);
        }

        // Reverse of the working quays. The narrow faces on the dock
        // stores are clerestories. Longer service fronts have a real door
        // bay with a drip hood, channel and metal tread at the rear walk.
        static void ServiceWall(ValleyMesh body,ValleyMesh trim,ValleyMesh glass,Vector3 foot,
                                Vector3 along,float width,float height,bool east,int entry)
        {
            Vector3 outwards=Vector3.Cross(Vector3.up,along);
            uint band=east ? Enamel : Steel;
            uint stripe=east ? Blue : Brass;
            Vector3 P(float x,float y,float off) => foot+along*x+Y(y)+outwards*off;
            float edge=width*.5f;
            int bays=Mathf.Max(2,Mathf.RoundToInt(width/1.48f));
            float pitch=width/bays;
            body.Beam(P(-edge,.167f,0),P(edge,.167f,0),.122f,.34f,east ? Stone : Basalt);
            body.Beam(P(-edge,height-.137f,.071f),P(edge,height-.137f,.071f),.252f,.128f,band);
            trim.Beam(P(-edge,height-.228f,.129f),P(edge,height-.228f,.129f),.103f,.047f,stripe);
            for(int k=0;k<bays;k++)
            {
                float x=pitch*(k+.5f)-edge;
                float a=x-pitch*.46f, b=x+pitch*.46f;
                if(k==entry)
                {
                    body.Beam(P(a,1.164f,.06f),P(b,1.164f,.06f),.169f,2.316f,Dark);
                    body.Beam(P(a+.059f,1.14f,.142f),P(b-.059f,1.14f,.142f),
                        .096f,2.24f,east ? 0x315778u : Copper);
                    glass.Beam(P(a+.116f,1.65f,.204f),P(b-.116f,1.65f,.204f),.043f,.61f,Glass);
                    trim.Pipe(P(a+.18f,.86f,.263f),P(a+.18f,1.23f,.263f),.03f,Brass,7);
                    trim.Beam(P(a+.18f,.86f,.26f),P(a+.18f,.86f,.184f),.052f,.061f,Steel);
                    trim.Beam(P(a+.18f,1.23f,.26f),P(a+.18f,1.23f,.184f),.052f,.061f,Steel);
                    body.Beam(P(a-.19f,2.42f,.311f),P(b+.19f,2.42f,.311f),.702f,.149f,band);
                    trim.Beam(P(a,2.338f,.513f),P(b,2.338f,.513f),.091f,.037f,Strip);
                    body.Beam(P(a-.079f,.045f,.362f),P(b+.079f,.045f,.362f),.705f,.104f,Steel);
                }
                else if(k%4==1)
                {
                    // Paired grilles on the air return. The louvers sit
                    // forward of a dark liner, under the coping.
                    float y=height*.63f;
                    body.Beam(P(a,y,.058f),P(b,y,.058f),.158f,1.072f,Dark);
                    for(int j=-3;j<=3;j++)
                        trim.Beam(P(a,y+.14f*j,.155f),P(b,y+.14f*j,.155f),.16f,.074f,Steel);
                    trim.Beam(P(a,y+.565f,.122f),P(b,y+.565f,.122f),.268f,.075f,stripe);
                }
                else
                {
                    float h=height<3 ? 1.33f : entry<0 ? .785f : 1.67f;
                    float y=height<3 ? .529f : entry<0 ? height-.57f-h : 1.114f;
                    Recess(body,trim,glass,P(a,y,.359f),P(b,y,.359f),h,.332f,k+bays,!east);
                    body.Beam(P(a,y-.158f,.14f),P(b,y-.158f,.14f),.342f,.302f,band);
                }
            }
            // Connected rain leaders, clear of every door.
            for(int j=-1;j<=1;j+=2)
            {
                float x=edge*j;
                trim.Pipe(P(x,.18f,.099f),P(x,height-.17f,.099f),.061f,Steel,7);
                for(int k=0;k<3;k++)
                    trim.Pipe(P(x,.19f+k*.908f,.099f),P(x,.302f+k*.908f,.099f),.083f,stripe,7);
            }
        }

        static void RearTerraces(ValleyMesh body,ValleyMesh trim,ValleyMesh leaves,
                                 int s,bool east,bool north)
        {
            // Specific gaps for the service drives and for the retaining cut.
            // A few runoff steps break up the level pad against the hillside.
            for(int i=0;i<10;i++)
            {
                float x=22.7f+4.33f*i;
                if(Mathf.Abs(x-43)<3.9f || (!east && north && x>46)) continue;
                float length=1.5f+.63f*Mathf.Sin(i*2.17f+s);
                float inset=19.26f+.44f*Mathf.Cos(i*2.39f+s);
                body.Housing(V(x*s,-.14f,inset),V(4.63f,.54f,length*2),.42f,.08f,
                    east ? Stone : Basalt,i%2==0 ? 9 : -7);
                float yaw=i%2==0 ? 9 : -7;
                Vector3 axis=Quaternion.Euler(0,yaw,0)*Vector3.right;
                Vector3 edge=V(x*s,.137f,inset)+Vector3.Cross(axis,Vector3.up)*(length-.221f);
                float reach=1.74f+.18f*Mathf.Cos(i*1.56f);
                uint rail=east ? Enamel : Brass;
                trim.Beam(edge+Y(.953f)-axis*reach,edge+Y(.953f)+axis*reach,.066f,.064f,rail);
                trim.Beam(edge+Y(.543f)-axis*reach,edge+Y(.543f)+axis*reach,.048f,.043f,Steel);
                for(int j=-1;j<=1;j++)
                {
                    Vector3 foot=edge+axis*(j*reach)-Y(.034f);
                    trim.Pipe(foot,foot+Y(.987f),.036f,Steel,6);
                }
                int type=(i+(north ? 2 : 0)+(east ? 1 : 3))%4;
                if(type==0 || type==3)
                {
                    float half=type==0 ? 1.69f : .89f;
                    Vector3 box=V(x*s+(type==0 ? 0 : .78f),.125f,inset+.21f);
                    Bed(body,leaves,box,half,.46f,i+4);
                    if(type==0)
                        for(int j=-1;j<=1;j++)
                            Vine(leaves,box+V(j*.894f,.463f,.44f),Vector3.forward,i+j+3);
                }
                else
                {
                    // On the shorter treads keep the lower view across the
                    // steps. Longer ones carry a broad, uneven canopy.
                    if(type==1 && length>1.66f)
                        Tree(body,leaves,V(x*s,.129f,inset+.08f),east ? 4.37f : 3.54f);
                    else
                    {
                        body.Housing(V(x*s,.229f,inset+.256f),V(3.586f,.241f,.617f),.129f,.025f,
                            east ? Stone : Basalt);
                        for(int j=-4;j<=4;j++)
                            Sprig(leaves,V(x*s+j*.375f,.35f,inset+.192f),.21f+.12f*((j+4)%3),i+j+8);
                    }
                }
                trim.Box(x*s,.15f,inset+length-.355f,.235f,.065f,.418f,Dark);
            }
            Tree(body,leaves,V(22.1f*s,.18f,15.67f),east ? 5.34f : 4.17f);
            if(east || !north)
                Tree(body,leaves,V(63*s,.18f,north ? 14.18f : 10.68f),north ? 6.32f : 4.66f);
        }

        static void Sprig(ValleyMesh leaves,Vector3 p,float size,int seed)
        {
            // Ward-local roots include the shop pots, gallery planters and
            // roof garden. Group the small shrubs by their shared mesh.
            int k=Mathf.Abs(seed);
            var turn=Quaternion.Euler(0,seed*137.51f,0);
            var scale=V(.88f+.044f*(k%4),.86f+.034f*(k%5),.94f)*size;
            leaves.AddStand(k%3==1 ? "NurseryBloom" : "NurseryGreen",
                Matrix4x4.TRS(p,turn,scale));
        }

        static void Bed(ValleyMesh body, ValleyMesh leaves, Vector3 p, float rx, float rz, int seed)
        {
            // Preserve the outer coping footprint and the original floor
            // datum at every site, including the collector's copper header.
            float x=(rx+.035f)/.785f, z=(rz+.035f)/.785f;
            body.AddStand("GardenWell", Matrix4x4.TRS(p,Quaternion.identity,V(x,1,z)));
            bool violet=((seed+(rx<rz ? 1 : 0))&1)!=0;
            int phase=Mathf.Abs(seed+Mathf.FloorToInt(p.x));
            leaves.AddStand(violet ? "GardenBedViolet" : "GardenBedGold",
                Matrix4x4.TRS(p+Y(.439f),Quaternion.Euler(0,(phase&1)*180,0),
                    V(x,.86f+.053f*(phase%5),z)));
        }

        // Sill corners follow the curved facade. Seat both lights against
        // the same jambs and leave occasional service windows half open.
        static void Recess(ValleyMesh body,ValleyMesh trim,ValleyMesh glass,
                           Vector3 a,Vector3 b,float h,float depth,int key,bool industrial)
        {
            Vector3 back=Vector3.Cross((b-a).normalized,Vector3.up)*depth;
            Vector3 A=a+back, B=b+back, top=Y(h);
            uint side=industrial ? Steel : 0x01979082u;
            bool occupied=key%7<4;
            uint paint=occupied ? (key%3==0 ? Hearth : 0x18c39467u) : 0x0c45606cu;
            body.Quad(a,a+top,A+top,A,side);
            body.Quad(b,B,B+top,b+top,side);
            body.Quad(a,A,B,b,industrial ? Graphite : Stone);
            body.Quad(b+top,B+top,A+top,a+top,Dark);
            body.Quad(A,A+top,B+top,B,paint);
            body.Beam(a,b,.133f,.1f,industrial ? Brass : Enamel);
            body.Beam(a+top,b+top,.16f,.14f,industrial ? Graphite : Ivory);
            float split=.25f+.067f*((key*3)%6);
            Vector3 stile=Vector3.Lerp(a,b,key%2==0 ? split : 1-split);
            bool serving=industrial && occupied && h>1;
            Vector3 u=(serving && key%2!=0 ? stile : a)+back*.07f;
            Vector3 v=(serving && key%2==0 ? stile : b)+back*.07f;
            glass.Quad(u,u+top,v+top,v,Glass);
            trim.Beam(stile,stile+top,.052f,.062f,industrial ? Dark : Brass);
            trim.Beam(a+top*.79f,b+top*.79f,.106f,.053f,industrial ? Steel : Enamel);
            if(occupied)
                body.Beam(A+top*.91f-back*.32f,B+top*.91f-back*.32f,.106f,.055f,0x67ffca81);
            if(h<1) return;

            // Shutters on occasional frames, a low work surface in others.
            if(!occupied && key%3!=0)
            {
                for(int k=0;k<=5;k++)
                {
                    Vector3 q=top*(.93f-.085f*k)+back*.36f;
                    trim.Beam(a+q,b+q,.091f,h*.076f,k==5 ? Brass : Steel);
                }
                return;
            }
            float work=h*(industrial ? .24f : .33f);
            Vector3 shelf=Y(work)+back*.68f;
            body.Beam(a+shelf,b+shelf,depth*.59f,.073f,industrial ? Steel : Copper);
            for(int j=0;j<2+(key%2);j++)
            {
                Vector3 foot=Vector3.Lerp(a,b,.19f+.27f*j)+shelf+Y(.037f);
                float height=.095f+.061f*((j+key)%4);
                trim.Pipe(foot,foot+Y(height),.062f,j==0 ? Steel : Enamel,6,j==0 ? .76f : 1.16f);
            }
        }

        void Garden(Transform root, ValleyMesh body, ValleyMesh trim, ValleyMesh glass,
                    ValleyMesh leaves, float x, int s, bool main, float phase)
        {
            int levels = main ? 4 : 3;
            const float step = 3.52f;
            Vector3 c = V(x,.21f,11.15f);
            for(int floor=0;floor<levels;floor++)
            {
                Vector3 p = c+Y(floor*step);
                float r = 5.66f-.29f*floor;
                body.Drum(p+Y(1.72f),r-.77f,r-.77f,3.43f,Graphite,36);
                body.Arc(p+Y(.19f),r-.86f,r,.38f,Stone,0,2*Mathf.PI,36);
                body.Arc(p+Y(2.96f),r-.86f,r+.25f,.22f,Enamel,0,2*Mathf.PI,36);
                body.Drum(p+Y(3.22f),r+.22f,r+1.49f,.4f,Ivory,48);
                body.Drum(p+Y(3.49f),r+1.5f,r+1.46f,.21f,Ivory,48);
                body.Arc(p+Y(3.03f),r+.15f,r+.29f,.068f,Strip,0,2*Mathf.PI,40);
                body.Arc(p+Y(3.77f),r+1.21f,r+1.45f,.41f,Ivory,0,2*Mathf.PI,48);
                trim.Arc(p+Y(4.57f),r+1.28f,r+1.34f,.065f,Brass,0,2*Mathf.PI,48);
                for(int i=0;i<36;i++)
                {
                    float a = i*Mathf.PI/18;
                    Vector3 dir = R(a);
                    Vector3 post = p+dir*r;
                    body.Pipe(post,post+Y(3.05f),i%4==0 ? .106f : .048f,i%4==0 ? Ivory : Brass,6);
                    Vector3 rail = post+dir*1.31f;
                    trim.Pipe(rail+Y(3.95f),rail+Y(4.58f),.023f,Steel,5);
                    Vector3 b = p+R(a+Mathf.PI/18)*r;
                    int k=(i*17+floor*5+(int)phase+8)%11;
                    Recess(body,trim,glass,post+Y(.38f),b+Y(.38f),2.51f,.716f,k,false);
                    // Garden strips follow the sunny side of the balcony,
                    // leaving the lift landing and laundry line clear.
                    int garden=(i+floor*7+(main ? 4 : 11))%36;
                    bool clearOfLift=Vector3.Dot(dir,V(-.75f*s,0,-.66f))<.92f;
                    if(clearOfLift && (garden<4 || (garden>=14 && garden<=18)))
                    {
                        Vine(leaves,rail+dir*.19f+Y(3.97f),dir,i+floor);
                        if(floor<levels-1)
                            Sprig(leaves,rail+Y(3.956f),.36f+.094f*((i+floor)%4),i+floor);
                    }
                    if(floor>0 && floor<levels-1 && i==(floor==1 ? 24 : 30))
                    {
                        // CU-W01. Short washing line inside the private balcony.
                        Vector3 left=rail-dir*.26f+Y(2.02f);
                        Vector3 right=p+R(a+Mathf.PI/6)*(r+1.04f)+Y(2.02f);
                        trim.Pipe(left-Y(1.93f),left,.035f,Steel,6);
                        trim.Pipe(right-Y(1.93f),right,.035f,Steel,6);
                        trim.Cable(left,right,.09f,.012f,Dark);
                        for(int k2=0;k2<4;k2++)
                        {
                            Vector3 t=Vector3.Lerp(left,right,.15f+.2f*k2)-Y(.063f);
                            Vector3 hem=t+dir*.086f-Y(k2==1 ? .94f : .64f);
                            trim.Beam((t+hem)*.5f-Vector3.right*.26f,(t+hem)*.5f+Vector3.right*.26f,
                                .043f,(t-hem).magnitude,k2==2 ? Copper : k2==0 ? 0xb1c7cau : Enamel);
                        }
                    }
                }
            }
            Vector3 basePt = V(x-6.65f*s,.21f,5.37f);
            PublicLift(root,body,trim,glass,basePt,c,levels,step,phase);
            // Two sliding leaves, a glazed head and a sheltered waiting sill.
            Portal(body,trim,x,5.25f,2.28f,true,glass);
            for(int j=-1;j<=1;j+=2)
                Bed(body,leaves,V(x+4.25f*j,.206f,5.32f),.78f,1.12f,j+3);
            Vault(body,trim,x,3.28f,5.76f,3.06f,2.23f,1.17f);
            Tree(body,leaves,V(x+6.05f*s,.21f,5.37f),main ? 6.3f : 4.85f);
            Vector3 roof=c+Y(step*levels+.08f);
            Tree(body,leaves,roof+V(-2.23f*s,0,-.74f),main ? 5.52f : 3.44f);
            // CU-W01: a planted arc follows the actual roof and joins the
            // inside of its parapet. Keep a walking loop around the skylight.
            // The lower court opens toward its trees, opposite the ferry.
            float start=main ? .32f : 1.39f;
            float end=main ? 2.64f : 3.41f;
            float rim=main ? 6.01f : 6.30f;
            body.Arc(roof+Y(.208f),rim-1.44f,rim,.428f,Stone,start,end,20);
            body.Arc(roof+Y(.431f),rim-1.49f,rim,.083f,Ivory,start,end,20);
            body.Arc(roof+Y(.467f),rim-1.32f,rim-.12f,.072f,0x49392e,start+.03f,end-.03f,20);
            for(int i=0;i<38;i++)
            {
                float t=(i+.5f)/38;
                Vector3 dir=R(Mathf.Lerp(start+.042f,end-.042f,t));
                float radius=rim-(i%2==0 ? .43f : .99f);
                float swell=Mathf.Sin(t*11.2f+(main ? 0 : 2.07f));
                Sprig(leaves,roof+dir*radius+Y(.498f),.72f+.286f*swell+.062f*(i%3),i+9);
            }
            if(main)
            {
                // Trim the ends of the sunshade back to the planting strip.
                // The blue return carries the outer ends of the radial beams.
                const int spans=8;
                float pitch=(end-start)/spans;
                body.Arc(roof+Y(2.494f),5.68f,5.82f,.236f,Blue,start,end,24);
                for(int i=0;i<=spans;i++)
                {
                    float a=start+i*pitch;
                    int inset=Mathf.Max(0,2-Mathf.Min(i,spans-i));
                    Vector3 inner=roof+R(a)*(3.11f+.56f*inset), outer=roof+R(a)*5.75f;
                    body.Pipe(outer,outer+Y(2.52f),.082f,Ivory);
                    body.Beam(inner+Y(3.04f-inset*.11f),outer+Y(2.52f),.14f,.18f,Blue);
                    if(i==spans) continue;
                    for(int k=Mathf.Max(0,2-Mathf.Min(i,spans-1-i));k<5;k++)
                    {
                        float r=3.24f+k*.56f;
                        Vector3 anchor=roof+Y(3.108f-k*.11f);
                        body.Beam(anchor+R(a)*r,anchor+R(a+pitch)*r,.429f,.082f,k==4 ? Brass : Ivory);
                    }
                }
            }
            else Tree(body,leaves,roof+V(-1.41f*s,0,2.82f),5.19f);
            Vector3 lantern=roof+V(2.09f*s,0,-.57f);
            float height=main ? 1.24f : 2.59f;
            glass.Drum(lantern+Y(height*.5f),1.65f,1.33f,height,Glass,18);
            body.Drum(lantern+Y(height),1.59f,1.22f,.24f,Ivory,18);
            body.Drum(lantern+Y(height+.124f),1.03f,.84f,.21f,Blue,18);
            for(int i=0;i<9;i++)
            {
                Vector3 d=R(i*Mathf.PI*2/9);
                trim.Beam(lantern+d*1.65f,lantern+d*1.34f+Y(height),.065f,.078f,Brass);
            }
        }

        void PublicLift(Transform root,ValleyMesh body,ValleyMesh trim,ValleyMesh glass,
                        Vector3 basePt,Vector3 hall,int levels,float step,float phase)
        {
            // Glazed vertical tram with a clear opening on the quay face.
            var cabins=RidgeSceneClock.Cabins(root);
            var design=cabins.Scale.Get("Lift-public");
            var fit=RidgeKit.Factor(design);
            float span=Mathf.Max(fit.x,fit.z);
            float datum=RidgeKit.LiftDatum(false,fit.y);
            float h = Mathf.Max(levels*step+.71f,(levels-1)*step+design.HeightM+datum+.2f);
            Vector3 toHall = (hall-basePt).normalized;
            float edge=1.16f*span;
            for (int level=1;level<levels;level++)
            {
                Vector3 stop = basePt+Y(step*level+RidgeKit.PublicDeck);
                const float thickness=.156f;
                Vector3 deck = stop-Y(thickness*.5f);
                body.Beam(deck+toHall*edge,deck+toHall*3.65f,1.65f,thickness,Ivory);
                Vector3 side=Vector3.Cross(toHall,Vector3.up)*.768f;
                for(int j=-1;j<=1;j+=2)
                {
                    Vector3 near=stop+toHall*edge+side*j;
                    trim.Pipe(near,near+Y(1),.04f,Steel,6);
                    trim.Pipe(near+Y(1),near+Y(1)+toHall*(3.65f-edge),.037f,Brass,6);
                }
            }
            body.Drum(basePt+Y(h),1.49f*span,1.23f*span,.37f,Ivory);
            // Radial bays run counter-clockwise. A pair of adjacent open
            // bays share a doorway, so their common edge has no upright.
            bool Door(int i) => (i>=9 && i<=11) ||
                                Vector3.Dot(R((i+.5f)*Mathf.PI/7),toHall)>.79f;
            for(int i=0;i<14;i++)
            {
                Vector3 u = basePt+R(i*Mathf.PI/7)*(1.29f*span);
                Vector3 v = basePt+R((i+1)*Mathf.PI/7)*(1.29f*span);
                bool door=Door(i);
                if(!door || !Door((i+13)%14)) body.Pipe(u,u+Y(h),.07f,Blue);
                if(!door)
                    glass.Quad(u,u+Y(h),v+Y(h),v,Glass);
                else
                {
                    // Keep the passage and each landing open. A glazed
                    // head above the entry spans the gap to the next ring.
                    for(int floor=0;floor<levels;floor++)
                    {
                        Vector3 head=Y(floor*step+Mathf.Min(step,cabins.PublicHeader*fit.y+datum+.025f));
                        Vector3 ring=Y((floor+1)*step+.18f);
                        trim.Beam(u+head,v+head,.05f,.05f,Steel);
                        glass.Quad(u+head,u+ring,v+ring,v+head,Glass);
                    }
                }
            }
            for(int j=0;j<=levels;j++)
                body.Arc(basePt+Y(.18f+step*j),1.24f*span,1.37f*span,.14f,Steel,0,Mathf.PI*2,24);
            // The guides stay at the shaft. Update writes the moving car's
            // full local position, so each station needs its own fixed sill.
            for (int j=-1;j<=1;j+=2)
            {
                Vector3 foot = basePt + Vector3.Scale(V(.98f*j,0,-.85f),fit);
                body.Pipe(foot,foot+Y(h),.044f,Brass,6);
            }
            var sill = Child(root,"Public lift sill");
            sill.localPosition = basePt;
            Transform car = RidgeKit.Lift(sill,works);
            car.name = "Market lift";
            float yaw=Vector3.SignedAngle(Vector3.back,toHall,Vector3.up);
            lifts.Add((car,car.localPosition.y,(levels-1)*step,phase,step,yaw));
        }

        static void Vine(ValleyMesh leaves,Vector3 p,Vector3 outwards,int seed)
        {
            Vector3 along=Vector3.Cross(outwards,Vector3.up);
            // Several short vines share one planted root at the coping.
            for(int j=0;j<3;j++)
            {
                int count=5+(seed+j*3)%8;
                Vector3 q=p-outwards*.075f;
                for(int k=0;k<count;k++)
                {
                    float side=(k%2==0 ? 1 : -1)*(.13f-.005f*k);
                    Vector3 drift=outwards*(k==0 ? .128f : .012f*Mathf.Cos(seed+k));
                    Vector3 next=q+drift+along*((j-1)*.03f+.043f*Mathf.Sin(k+seed))-Y(.092f);
                    Vector3 tip=next+along*side+outwards*.087f;
                    leaves.Blade(q,(q+next)*.5f,along*.016f,next-Y(.023f),0x203325,0x44532a,.074f);
                    leaves.Blade(q,(q+tip)*.5f+Y(.036f),outwards*.05f+Y(.031f),tip-Y(.075f),
                        0x263426,k%4==0 ? 0xadac4fu : 0x758b42u,.15f);
                    q=next;
                }
            }
        }

        // A 2.2 m clear head, warm lintel, paired leaves and mechanical pulls.
        // FS-P01 has a bronze jamb. CU-W01 uses porcelain and a blue transom.
        static void Portal(ValleyMesh body,ValleyMesh trim,float x,float d,float width,bool east,
                           ValleyMesh? glass=null)
        {
            uint frame=east ? Ivory : Copper;
            body.Housing(V(x,1.48f,d+.28f),V(width+.52f,2.63f,.79f),.15f,.07f,east ? Chalk : Basalt);
            body.Box(x,1.37f,d-.127f,width+.14f,2.38f,.071f,Dark);
            for(int j=-1;j<=1;j+=2)
            {
                float a=x+j*width*.25f;
                body.Box(a,1.342f,d-.18f,width*.5f-.028f,2.245f,.066f,east ? Glass : Copper);
                float panel=width*.5f-.194f;
                trim.Box(a,.478f,d-.224f,panel,.328f,.053f,east ? Steel : Graphite);
                if(east && glass!=null)
                {
                    Recess(body,trim,glass,V(a-panel*.5f,.882f,d-.514f),
                        V(a+panel*.5f,.882f,d-.514f),1.429f,.276f,j+5,false);
                }
                else
                {
                    body.Box(a,1.509f,d-.224f,panel,1.61f,.056f,0x926441);
                    Vector3 eye=V(a,1.8f,d-.251f);
                    trim.Pipe(eye,eye-V(0,0,.079f),.237f,Dark,16);
                    trim.Pipe(eye-V(0,0,.074f),eye-V(0,0,.11f),.203f,Brass,16);
                    trim.Pipe(eye-V(0,0,.102f),eye-V(0,0,.116f),.168f,0x0e477083,16);
                    for(int i=0;i<8;i++)
                    {
                        Vector3 bolt=eye+V(Mathf.Sin(i*.7854f)*.189f,Mathf.Cos(i*.7854f)*.189f,-.111f);
                        trim.Pipe(bolt,bolt-V(0,0,.016f),.014f,Steel,5);
                    }
                }
                float jamb=x+j*(width*.5f+.081f);
                body.Box(jamb,1.39f,d-.264f,.172f,2.39f,.34f,frame);
                for(int k=0;k<3;k++)
                    trim.Box(jamb,.47f+.88f*k,d-.436f,.18f,.137f,.067f,Steel);
                float pull=x+j*.165f;
                trim.Pipe(V(pull,1.035f,d-.605f),V(pull,1.38f,d-.605f),.026f,Brass,7);
                for(int k=0;k<2;k++)
                {
                    float y=1.035f+k*.345f;
                    trim.Pipe(V(pull,y,d-.605f),V(x+j*.068f,y,d-.186f),.025f,Steel,7);
                }
            }
            body.Box(x,2.56f,d-.25f,width+.42f,.17f,.45f,east ? Blue : Dark);
            body.Box(x,2.471f,d-.34f,width*.82f,.054f,.105f,Strip);
            trim.Box(x,.227f,d-.38f,width+.24f,.053f,.54f,Steel);
        }

        // CU-U01 geometry language transferred to fixed architecture. Vertical
        // returns clear the door before the cobalt soffit starts to curve.
        static void Vault(ValleyMesh body,ValleyMesh trim,float x,float front,float back,
                          float halfWidth,float spring,float rise)
        {
            const int panels=22;
            bool market=halfWidth>4;
            float skin=market ? .335f : .225f;
            float rib=market ? .103f : .069f;
            // At the market the crown eases into the occupied deck above.
            // Its haunch continues down the pier rather than ending mid-air.
            Vector3 E(int i,float z,float outset=0)
            {
                float t=i*Mathf.PI/panels;
                float drop=market ? .499f*Mathf.InverseLerp(front+.92f,7.085f,z) : 0;
                return V(x+(halfWidth+outset)*Mathf.Cos(t),
                    spring+(rise+outset-drop)*Mathf.Sin(t),z);
            }
            for(int i=0;i<panels;i++)
            {
                Vector3 a=E(i,front),b=E(i+1,front);
                Vector3 q=E(i,front,skin),r=E(i+1,front,skin);
                body.Quad(a,b,r,q,Ivory);
                body.Quad(E(i+1,back),E(i,back),E(i,back,skin),E(i+1,back,skin),Chalk);
                trim.Beam(a,b,.068f,.063f,Steel);
                body.Beam(q,r,.159f,.093f,Chalk);
                for(int bay=0;bay<4;bay++)
                {
                    float z=Mathf.Lerp(front,back,bay*.25f);
                    float far=Mathf.Lerp(front,back,(bay+1)*.25f);
                    Vector3 u=E(i,z), v=E(i+1,z), w=E(i+1,far), t=E(i,far);
                    body.Quad(u,t,w,v,(i+bay)%4==0 ? 0x0d19469au : 0x112257b4u);
                    body.Quad(E(i,z,skin),E(i+1,z,skin),E(i+1,far,skin),E(i,far,skin),
                        (i+bay)%6==0 ? Chalk : Ivory);
                    body.Beam(u-Y(.018f),v-Y(.018f),rib,rib,0x174698);
                    trim.Beam(u,t,.068f,.088f,Blue);
                    if(i==4 || i==17)
                        trim.Beam(u-Y(.053f),t-Y(.053f),.044f,.028f,0x74ffc572);
                    if(i%2==0)
                        trim.Beam(E(i,z,skin+.014f),E(i,far,skin+.014f),.031f,.026f,Steel);
                }
            }
            for(int j=-1;j<=1;j+=2)
            {
                float edge=x+j*(halfWidth+skin*.5f);
                for(int station=0;station<3;station++)
                {
                    float z=Mathf.Lerp(front,back,station*.5f);
                    float depth=market ? .683f : .419f;
                    body.Housing(V(edge,spring*.5f+.099f,z+depth*.47f),
                        V(skin+.16f,spring-.147f,depth),.067f,.035f,Ivory);
                    body.Box(edge-j*(skin*.5f+.086f),spring*.5f+.18f,z+depth*.47f,
                        .066f,spring-.319f,depth*.713f,Blue);
                    body.Housing(V(edge,.363f,z+depth*.47f),V(skin+.228f,.339f,depth+.09f),
                        .08f,.051f,Steel);
                    trim.Box(edge,1.034f,z-.025f,skin*.619f,.07f,.039f,Brass);
                }
                body.Beam(V(edge,spring-.042f,front),V(edge,spring-.042f,back),skin+.198f,.271f,Chalk);
                body.Beam(V(edge-j*.151f,spring-.179f,front),V(edge-j*.151f,spring-.179f,back),
                    .163f,.082f,Blue);
            }
            if(!market) return;
            for(int j=0;j<2;j++)
            {
                // Short, individually shaded pools over the nursery and till.
                int first=j==0 ? 15 : 5;
                for(int i=first;i<=first+2;i++)
                {
                    Vector3 point=E(i,5.765f);
                    Vector3 shade=V(point.x,2.434f+.102f*(i%2),point.z);
                    trim.Pipe(point,shade,.016f,Steel,5);
                    body.Drum(shade,.187f,.064f,.144f,Copper,10);
                    body.Drum(shade-Y(.082f),.158f,.167f,.05f,0xa5ffc47b,10);
                }
            }
        }

        // North bank. The garden gallery crosses above the goods drive, with
        // its own sheltered stalls and sky-lit roof behind the street arch.
        void Market(Transform root,ValleyMesh body,ValleyMesh trim,ValleyMesh glass,
                    ValleyMesh leaves,int s)
        {
            float lift=48*s;
            PublicLift(root,body,trim,glass,V(lift,.21f,4.86f),V(lift,.21f,8.65f),2,3.52f,2.7f);
            body.Housing(V(55*s,2.024f,13.18f),V(15.94f,3.67f,9.21f),1.17f,.14f,Chalk);
            body.Housing(V(55*s,3.78f,12.46f),V(16.52f,.44f,10.64f),1.52f,.13f,Ivory);
            body.Housing(V(55.63f*s,5.21f,14.14f),V(12.43f,2.63f,5.02f),.55f,.19f,Stone);
            body.Housing(V(55.63f*s,6.57f,13.77f),V(13.17f,.32f,6.66f),1.31f,.13f,Ivory);
            // Daylight and service access wrap the returns of the north
            // market, including the wall along the public lift passage.
            ServiceWall(body,trim,glass,V(55*s,.18f,17.785f),Vector3.left,13.38f,3.594f,true,3);
            ServiceWall(body,trim,glass,V(55.63f*s,3.99f,16.65f),Vector3.left,11.19f,2.54f,true,-1);
            for(int side=-1;side<=1;side+=2)
            {
                ServiceWall(body,trim,glass,V(55*s+side*7.97f,.18f,13.18f),Vector3.forward*side,
                    6.737f,3.56f,true,side<0 ? 1 : 0);
                ServiceWall(body,trim,glass,V(55.63f*s+side*6.215f,3.99f,14.14f),
                    Vector3.forward*side,3.786f,2.48f,true,-1);
            }
            for(int i=-5;i<=5;i++)
            {
                float x=s*(55.63f+i);
                Recess(body,trim,glass,V(x-.5f,4.26f,10.87f),V(x+.5f,4.26f,10.87f),
                    1.96f,.707f,7+i,false);
                trim.Box(x+.49f,5.22f,10.78f,.067f,2.41f,.116f,Ivory);
                // Keep a transverse break in the roof glazing for the
                // nursery supply run between the two banks of lights.
                if(i<=-2 || i>=1)
                    glass.Box(x,6.743f,13.88f,.75f,.045f,3.6f,Glass);
            }
            // Resolve the cross street from above with a slim planted passage.
            body.Housing(V(42.14f*s,3.78f,9.52f),V(11.76f,.38f,2.48f),.27f,.08f,Chalk);
            for(int edge=-1;edge<=1;edge+=2)
            {
                float z=9.52f+1.15f*edge;
                body.Box(42.12f*s,4.18f,z,11.78f,.47f,.23f,Ivory);
                trim.Box(42.12f*s,4.9f,z,11.78f,.062f,.066f,Steel);
                for(int k=0;k<10;k++)
                {
                    float x=(37.1f+k*1.15f)*s;
                    trim.Pipe(V(x,4.28f,z),V(x,4.9f,z),.024f,Steel,6);
                    // The lift approach meets the final south bay at this height.
                    if(k%3==0 && (edge>0 || Mathf.Abs(x-lift)>1.44f))
                        Vine(leaves,V(x,4.46f,z+.14f*edge),Vector3.forward*edge,k);
                }
            }
            Vault(body,trim,55.6f*s,3.86f,8.64f,5.62f,2.67f,1.28f);
            for(int j=0;j<3;j++)
            {
                float x=(51.97f+3.62f*j)*s;
                body.Box(x,1.81f,8.49f,3.54f,3.11f,.29f,Graphite);
                body.Box(x,2.95f,7.21f,2.87f,.087f,.164f,Strip);
                for(int j2=-1;j2<=1;j2+=2)
                    body.Box(x+1.13f*j2,3.02f,7.8f,.07f,.089f,1.33f,Steel);
                if(j==1)
                {
                    Portal(body,trim,x,8.21f,2.31f,true,glass);
                    continue;
                }
                // The two shops share one service spine. The nursery opens
                // into the garden. Across the passage the food stall has a
                // glazed cooler, strapped jars and a counter with a till.
                bool nursery=j==0;
                body.Box(x,1.69f,8.29f,3.27f,2.67f,.115f,nursery ? 0x0f7a7355u : 0x16b77f4bu);
                for(int side=-1;side<=1;side+=2)
                {
                    body.Box(x+side*1.591f,1.649f,7.56f,.132f,2.895f,1.42f,Stone);
                    trim.Box(x+side*1.591f,1.649f,6.82f,.123f,2.895f,.086f,Brass);
                }
                body.Box(x,2.77f,7.53f,3.19f,.167f,1.54f,Enamel);
                trim.Box(x,2.676f,7.264f,2.799f,.037f,.11f,Strip);
                trim.Box(x,1.069f,6.156f,2.57f,.033f,.049f,0x60ffb768);
                trim.Box(x,1.937f,7.592f,2.98f,.026f,.053f,0x69ffcd85);
                for(int shelf=0;shelf<3;shelf++)
                {
                    float y=.756f+.58f*shelf;
                    body.Box(x,y,7.966f,3.07f,.09f,.64f,Steel);
                    trim.Box(x,y,7.635f,3.11f,.048f,.047f,Brass);
                    for(int i=0;i<7;i++)
                    {
                        float a=x+(i-3)*.423f;
                        float h=.13f+.06f*((i+shelf+j)%4);
                        Vector3 foot=V(a,y+.045f,7.91f);
                        body.Drum(foot+Y(h*.5f),.109f,.124f,h,
                            nursery ? Copper : i%2==0 ? Brass : Enamel,8);
                        if(nursery) Sprig(leaves,foot+Y(h),.173f,shelf+i);
                        else
                        {
                            trim.Drum(foot+Y(h+.019f),.116f,.099f,.049f,Graphite,8);
                            trim.Drum(foot+Y(h*.5f),.119f,.123f,.054f,i%3==0 ? Blue : Copper,8);
                        }
                    }
                }
                if(!nursery)
                    Recess(body,trim,glass,V(x+.47f,.34f,7.36f),V(x+1.486f,.34f,7.36f),2.26f,.27f,5,true);
                // Cold case and seed shelves under the vault. The near half
                // of each counter remains open to its customers.
                float edge=nursery ? -1.56f : .45f;
                float end=nursery ? -.45f : 1.56f;
                var left=V(x+edge,1.157f,6.82f);
                var right=V(x+end,1.157f,6.82f);
                var height=Y(1.53f);
                glass.Quad(left,left+height,right+height,right,Glass);
                var border=nursery ? right : left;
                trim.Beam(border,border+height,.042f,.039f,Brass);
                body.Housing(V(x,.654f,6.59f),V(2.72f,.91f,.81f),.13f,.04f,nursery ? Steel : Blue);
                body.Box(x,1.122f,6.59f,2.78f,.083f,.87f,Enamel);
                trim.Box(x,.355f,6.17f,2.44f,.123f,.058f,Dark);
                for(int k=-1;k<=1;k++)
                {
                    float a=x+k*.81f;
                    trim.Box(a,.754f,6.174f,.757f,.578f,.058f,nursery ? Copper : 0x506973u);
                    for(int i=0;i<4;i++)
                        trim.Box(a,.517f+i*.079f,6.136f,.665f,.035f,.042f,Graphite);
                    if(nursery)
                    {
                        body.Drum(V(a,1.285f,6.59f),.143f,.192f,.246f,k==0 ? Copper : Enamel,10);
                        Sprig(leaves,V(a,1.409f,6.59f),.366f,k+2);
                    }
                    else if(k!=1)
                    {
                        body.Box(a,1.225f,6.59f,.764f,.126f,.696f,Copper);
                        for(int m=0;m<9;m++)
                            trim.Drum(V(a+.204f*(m%3-1),1.334f,6.59f+.18f*(m/3-1)),
                                .089f,.069f,.093f,k==0 ? 0xdb9e36u : 0xb95126u,7);
                    }
                    else
                    {
                        body.Housing(V(a,1.262f,6.59f),V(.554f,.202f,.424f),.047f,.024f,Graphite);
                        trim.Box(a,1.375f,6.59f,.48f,.048f,.345f,Steel);
                    }
                }
            }
            Tree(body,leaves,V(62.94f*s,.206f,4.98f),6.49f);
            Bed(body,leaves,V(61.224f*s,.206f,7.28f),1.163f,.538f,8);
            body.Box(61.184f*s,1.791f,8.69f,2.51f,3.18f,.39f,Stone);
            body.Box(61.184f*s,.556f,8.165f,2.51f,.757f,.773f,Chalk);
            body.Box(61.184f*s,3.421f,8.165f,2.63f,.253f,.944f,Enamel);
            for(int k=0;k<3;k++)
            {
                float x=(60.41f+k*.774f)*s;
                Recess(body,trim,glass,V(x-.387f,.947f,7.803f),V(x+.387f,.947f,7.803f),
                    2.349f,.659f,k,false);
            }
            // Run the nursery stock back from the parapet. The centre of
            // the terrace remains open between the lift and the market.
            Bed(body,leaves,V(50.54f*s,3.99f,7.94f),1.33f,.55f,1);
            Bed(body,leaves,V(53.42f*s,3.99f,8.22f),1.32f,.55f,2);
            Bed(body,leaves,V(59.47f*s,3.99f,9.39f),1.37f,.55f,3);
            for(int i=0;i<3;i++)
                Vine(leaves,V((50.41f+.49f*i)*s,3.977f,7.09f),Vector3.back,9+i);
        }

        // South bank. The open side of the crescent faces the arrivals court.
        // The second and third galleries step back to expose the planted roof.
        void Court(Transform root,ValleyMesh body,ValleyMesh trim,ValleyMesh glass,
                   ValleyMesh leaves,int s)
        {
            Vector3 c=V(31*s,.21f,4.47f);
            Vector3 lift=V(24.16f*s,.21f,4.55f);
            PublicLift(root,body,trim,glass,lift,lift+Vector3.forward*4,2,3.35f,1.42f);
            const int n=22;
            const float step=3.35f;
            for(int floor=0;floor<3;floor++)
            {
                Vector3 p=c+Y(step*floor);
                int first=floor==2 ? 6 : floor==1 ? 2 : 0;
                int last=floor==2 ? 15 : n;
                float inside=5.38f+.39f*floor;
                float A(int i) => .36f+2.46f*i/n;
                body.Arc(p+Y(1.57f),inside+.71f,8.62f,3.13f,Stone,A(first),A(last),last-first);
                body.Arc(p+Y(.114f),inside-.07f,inside+.75f,.229f,Chalk,A(first),A(last),last-first);
                body.Arc(p+Y(2.91f),inside-.07f,inside+.75f,.226f,Chalk,A(first),A(last),last-first);
                body.Arc(p+Y(3.19f),inside-1.28f,9.04f,.35f,Ivory,A(first),A(last),last-first);
                // The reverse faces the uphill walk. The lower service roof
                // intersects the centre bays, so start above it there.
                body.Arc(p+Y(2.87f),8.55f,9.17f,.174f,Chalk,A(first),A(last),last-first);
                trim.Arc(p+Y(2.762f),8.85f,9.151f,.067f,Blue,A(first),A(last),last-first);
                if(floor>0)
                {
                    body.Arc(p+Y(3.527f),8.53f,9.021f,.339f,Chalk,A(first),A(last),last-first);
                    if(floor==2)
                        trim.Arc(p+Y(4.277f),8.798f,8.857f,.062f,Steel,A(first),A(last),last-first);
                    else
                    {
                        trim.Arc(p+Y(4.277f),8.798f,8.857f,.062f,Steel,A(first),A(6),6-first);
                        trim.Arc(p+Y(4.277f),8.798f,8.857f,.062f,Steel,A(15),A(last),last-15);
                    }
                }
                body.Arc(p+Y(3.59f),inside-1.24f,inside-1.05f,.44f,Chalk,A(first),A(last),last-first);
                trim.Arc(p+Y(4.32f),inside-1.21f,inside-1.15f,.063f,Brass,A(first),A(last),last-first);
                for(int i=first;i<last;i++)
                {
                    Vector3 dir=R(A(i)),next=R(A(i+1));
                    Vector3 a=p+dir*(inside-.04f),b=p+next*(inside-.04f);
                    Vector3 rail=p+dir*(inside-1.17f);
                    bool overRoof=i>=4 && i<18;
                    if(floor>0 || !overRoof)
                    {
                        float sill=(floor==1 && overRoof) ? 1.064f : .718f;
                        float outR=9.039f;
                        Vector3 left=p+dir*outR, right=p+next*outR;
                        int key=i+floor*5;
                        Recess(body,trim,glass,left+Y(sill),right+Y(sill),2.691f-sill,.371f,key,false);
                        body.Beam(left-dir*.21f+Y(sill*.5f),right-next*.21f+Y(sill*.5f),
                            .498f,sill,i%4==0 ? Enamel : Chalk);
                        trim.Pipe(left,left+Y(2.8f),i%3==0 ? .061f : .038f,i%3==0 ? Blue : Brass,6);
                        if(i==last-1)
                            trim.Pipe(right,right+Y(2.8f),.062f,Blue,6);
                        if(key%5==0 || key%5==1)
                        {
                            Vector3 planter=(left+right)*.5f+Y(sill-.084f);
                            Vector3 normal=R(A(i)+.056f);
                            body.Beam(left+dir*.097f+Y(sill-.104f),right+next*.097f+Y(sill-.104f),
                                .33f,.257f,Copper);
                            Sprig(leaves,planter+normal*.125f+Y(.127f),.362f,key);
                            Vine(leaves,planter+normal*.242f+Y(.094f),normal,key);
                        }
                    }
                    if(floor==2 || (floor==1 && (i<=6 || i>=15)))
                    {
                        trim.Pipe(p+dir*8.827f+Y(3.63f),p+dir*8.827f+Y(4.291f),.031f,Steel,6);
                        if(i==last-1)
                            trim.Pipe(p+next*8.827f+Y(3.63f),p+next*8.827f+Y(4.291f),.031f,Steel,6);
                    }
                    trim.Pipe(rail+Y(3.76f),rail+Y(4.32f),.031f,Steel,5);
                    Recess(body,trim,glass,b+Y(.21f),a+Y(.21f),2.6f,.687f,i+floor*9,false);
                    if(i==last-1)
                    {
                        body.Pipe(b,b+Y(3.04f),.089f,Ivory,8);
                        Vector3 end=p+next*(inside-1.17f);
                        trim.Pipe(end+Y(3.76f),end+Y(4.32f),.031f,Steel,5);
                    }
                    body.Pipe(a,a+Y(2.99f),i%4==0 ? .112f : .036f,Steel,6);
                    if(floor>0 && (i+floor)%5==2)
                    {
                        Vector3 planter=(a+b)*.5f-dir*.48f;
                        body.Drum(planter+Y(.27f),.163f,.234f,.47f,Copper,8);
                        Sprig(leaves,planter+Y(.502f),.35f,i);
                    }
                    // Leave the public entrance open. Group long vines under
                    // the two roof gardens, out of line with the return vents.
                    if(floor==0 ? (i<=2 || i==18 || i==19) :
                        floor==1 ? (i==3 || i==4 || i>=18) : (i>=8 && i<=10))
                        Vine(leaves,rail-dir*.15f+Y(3.8f),-dir,i+floor*6);
                    if((floor==2 || (floor==1 && (i<5 || i>16))) && i%2==1)
                        Bed(body,leaves,p+R(A(i))*7.53f+Y(step),.62f,.68f,i);
                }
            }
            // Rear service wing and roof heat exchangers follow the long side.
            body.Housing(V(30.7f*s,2.087f,14.76f),V(12.81f,3.81f,5.5f),1.53f,.23f,Stone);
            body.Housing(V(30.7f*s,4.02f,14.76f),V(13.24f,.29f,5.89f),1.36f,.072f,Ivory);
            ServiceWall(body,trim,glass,V(30.7f*s,.18f,17.51f),Vector3.left,9.67f,3.81f,true,3);
            for(int j=-1;j<=1;j+=2)
                ServiceWall(body,trim,glass,V(30.7f*s+j*6.405f,.18f,14.76f),
                    Vector3.forward*j,2.29f,3.81f,true,-1);
            // Guard the service walk and connect the exchanger manifold.
            for(int j=0;j<9;j++)
            {
                Vector3 foot=V(30.7f*s+(j-4)*1.274f,4.129f,17.029f);
                trim.Pipe(foot,foot+Y(1.022f),.033f,Steel,6);
                if(j<8)
                {
                    trim.Beam(foot+Y(1.022f),foot+V(1.274f,1.022f,0),.062f,.055f,Enamel);
                    trim.Beam(foot+Y(.524f),foot+V(1.274f,.524f,0),.051f,.045f,Steel);
                }
            }
            body.Pipe(V(30.7f*s-4.15f,4.362f,16.585f),V(30.7f*s+4.15f,4.362f,16.585f),.123f,Copper,8);
            for(int k=-1;k<=1;k++)
            {
                float x=s*(30.7f+k*2.79f);
                trim.Pipe(V(x,4.362f,16.585f),V(x,4.362f,16.079f),.11f,Copper,8);
                trim.Pipe(V(x,4.362f,16.585f),V(x,4.362f,16.449f),.146f,Blue,8);
                body.Housing(V(x,4.56f,15.17f),V(2.31f,.82f,2.29f),.31f,.08f,Steel);
                body.Drum(V(x,4.99f,15.17f),.885f,.89f,.097f,Dark,14);
                body.Arc(V(x,5.038f,15.17f),.872f,.919f,.073f,Enamel,0,Mathf.PI*2,18);
                for(int j=-2;j<=2;j++)
                    trim.Box(x,4.56f+.103f*j,16.323f,1.629f,.057f,.051f,j==2 ? Brass : Graphite);
                for(int j=-3;j<=3;j++)
                    trim.Box(x+.202f*j,5.046f,15.17f,.055f,.03f,1.31f,Steel);
            }
            Portal(body,trim,c.x,9.52f,1.94f,true,glass);
            Vault(body,trim,c.x,6.4f,9.77f,2.09f,2.29f,.71f);
            Tree(body,leaves,V(34.81f*s,.206f,4.48f),5.72f);
            Bed(body,leaves,V(27.52f*s,.206f,5.19f),.95f,.71f,3);
        }

        static void Tree(ValleyMesh body, ValleyMesh canopy, Vector3 p, float h)
        {
            body.Drum(p+Y(.24f),1.17f,1.29f,.47f,Ivory);
            body.Drum(p+Y(.48f),1.11f,1.11f,.05f,0x40322b);
            Vector3 fork = p+Y(h*.54f)+V(.32f,0,.17f);
            int seed=Mathf.RoundToInt(p.x*31+p.z*73);
            RidgeGrove.Limb(body,p,fork,.21f,.63f,seed);
            for(int j=0;j<10;j++)
            {
                Vector3 dir = R(j*2.4f);
                Vector3 tip = fork+dir*(.67f+.29f*(j%4))+Y(h*(.19f+.07f*(j%4)));
                RidgeGrove.Limb(body,fork,tip,.085f,.29f,seed*31+j);
                RidgeGrove.Crown(canopy,tip,h*.23f,seed*31+j);
            }
        }

        // FS-W01 stepped service well, segmented shield, radial pleats and
        // gold root spars. The drum and fan sizes differ by station capacity.
        void Collector(Transform root, ValleyMesh body, ValleyMesh trim, ValleyMesh glass, ValleyMesh leaves,
                       float x, int s, bool main, float phase)
        {
            Vector3 p = V(x,.21f,11.1f);
            float h = main ? 4.19f : 3.37f;
            body.Drum(p+Y(h*.38f),7.25f,6.72f,h*.76f,Basalt,48);
            body.Drum(p+Y(h*.88f),6.39f,6.19f,h*.24f,Graphite,48);
            body.Arc(p+Y(h*.743f),6.22f,6.92f,.15f,Steel,0,Mathf.PI*2,48);
            body.Arc(p+Y(h*.76f+.71f),6.14f,6.91f,.226f,Enamel,0,Mathf.PI*2,48);
            if(main) body.Arc(p+Y(h-.093f),6.13f,6.68f,.21f,Steel,0,Mathf.PI*2,48);
            // The refractory apron is a warm mineral surface. Reserve sharp
            // highlights for the service ring, pleated foil and hinge.
            body.Drum(p+Y(h+.68f),6.32f,4.96f,1.37f,0x01c5b99f,48);
            body.Drum(p+Y(h+1.48f),4.85f,4.56f,.24f,Brass,48);
            body.Drum(p+Y(h+1.8f),4.57f,4.12f,.46f,Dark,48);
            Vector3 cap=p+Y(h+2.07f);
            body.Drum(cap,2.88f,2.61f,.18f,Steel,36);
            body.Drum(cap+Y(.13f),2.22f,2.11f,.19f,Dark,36);
            body.Arc(cap+Y(.25f),1.48f,1.59f,.14f,Brass,0,Mathf.PI*2,36);
            body.Drum(cap+Y(.34f),1.36f,1.13f,.33f,main ? Steel : Brass,24);
            for(int i=0;i<16;i++)
            {
                Vector3 d=R(i*Mathf.PI/8);
                Vector3 u=cap+d*1.64f+Y(.26f);
                trim.Beam(u,u+d*.39f,.12f,.09f,Steel);
                trim.Pipe(cap+d*1.94f+Y(.3f),cap+d*1.94f+Y(.36f),.059f,Brass,6);
            }
            if(!main)
            {
                body.Drum(cap+Y(.57f),.98f,.68f,.39f,Dark,20);
                body.Pipe(cap+Y(.67f),cap+Y(3.67f),.106f,Steel,8,.47f);
                for(int j=0;j<3;j++)
                {
                    Vector3 stay=cap+R(Mathf.PI*.5f+j*2.0944f)*1.03f+Y(.5f);
                    trim.Pipe(stay,cap+Y(2.71f),.029f,Brass,5);
                }
                body.Drum(cap+Y(3.68f),.094f,.094f,.19f,Strip,8);
            }
            for(int j=0;j<3;j++)
            {
                float r=7.32f-j*.285f;
                body.Arc(p+Y(.28f+h*.35f*j),r-.4f,r,.23f,Steel,0,Mathf.PI*2,48);
            }
            for(int j=0;j<32;j++)
            {
                float a = j*Mathf.PI/16;
                Vector3 d = R(a);
                Vector3 lower=p+d*7.31f, upper=p+d*6.55f+Y(h);
                body.Beam(lower,upper,.13f,.14f,Steel);
                trim.Beam(upper,p+d*4.93f+Y(h+1.38f),.072f,.06f,Dark);
                Vector3 u = p+R(a)*6.84f+Y(h*.76f);
                Vector3 v = p+R(a+Mathf.PI/16)*6.84f+Y(h*.76f);
                Recess(body,trim,glass,u,v,.61f,.392f,j,true);
                Vector3 knee=Vector3.Lerp(lower,upper,.47f);
                trim.Beam(knee-d*.07f,knee+d*.151f,.235f,.24f,Brass);
                trim.Pipe(knee+d*.158f,knee+d*.2f,.061f,Dark,6);
                if(j%4==0)
                {
                    trim.Pipe(lower,lower+Y(1.17f),.033f,Brass);
                    trim.Pipe(upper,upper+Y(.24f),.094f,Steel);
                }
            }
            trim.Arc(p+Y(1.16f),7.27f,7.34f,.065f,Brass,0,Mathf.PI*2,48);
            for(int sign=-1;sign<=1;sign+=2)
            {
                Vector3 socket=p+Y(h+1.93f)+V(sign*2.86f,0,0);
                body.Pipe(socket-Vector3.forward*.83f,socket+Vector3.forward*.83f,.56f,Brass,16);
                float tilt = main ? (sign==s ? 1.29f : .17f) : (sign==s ? .34f : .98f);
                float radius = main ? 6.78f : 5.63f;
                Vector3 axis=V(sign*Mathf.Cos(tilt),Mathf.Sin(tilt),0);
                Vector3 normal=V(-sign*Mathf.Sin(tilt),Mathf.Cos(tilt),0);
                Vector3 Fold(int i, float r)
                {
                    float angle=(i-10)*(main ? .075f : .085f);
                    return socket+(axis*Mathf.Cos(angle)+Vector3.forward*Mathf.Sin(angle)
                        +normal*(i%2==0 ? .021f : -.021f))*r;
                }
                for(int i=0;i<20;i++)
                {
                    var a=Fold(i,.33f); var b=Fold(i+1,.33f);
                    var c=Fold(i,radius); var d=Fold(i+1,radius);
                    // FS-W01. Pleated foil ends at the hinge, then graphite
                    // leaves. Use the same graphite on both faces of each wing.
                    var e=Fold(i,2.38f); var f=Fold(i+1,2.38f);
                    uint foil=i%2==0 ? 0xedb44du : 0xa86a29u;
                    uint panel=i%2==0 ? 0x374658u : 0x28313bu;
                    body.Quad(a,e,f,b,foil);
                    body.Quad(a,b,f,e,foil);
                    body.Quad(e,c,d,f,panel);
                    body.Quad(e,f,d,c,panel);
                    body.Beam(a,e,.07f,.073f,Brass);
                    trim.Beam(e,c,.033f,.043f,Steel);
                    body.Beam(c,d,.073f,.055f,Steel);
                    for(int j=0;j<=2;j++)
                        trim.Beam(Vector3.Lerp(e,c,j/3f),Vector3.Lerp(f,d,j/3f),
                            .041f,.051f,j==0 ? Brass : Steel);
                }
            }
            // FS-W01 inspection eye mounted normal to the inclined shield.
            // Use a single warm lens to distinguish the service face.
            Vector3 radial=R(-Mathf.PI*.5f+.491f);
            Vector3 axisOut=(radial+Y(.99f)).normalized;
            Vector3 mount=p+radial*5.67f+Y(h+.68f);
            body.Pipe(mount-axisOut*.125f,mount+axisOut*.123f,.273f,Graphite,16);
            body.Pipe(mount+axisOut*.111f,mount+axisOut*.202f,.243f,Brass,16,.89f);
            trim.Pipe(mount+axisOut*.192f,mount+axisOut*.217f,.183f,Dark,16);
            trim.Pipe(mount+axisOut*.21f,mount+axisOut*.262f,.141f,0x86ffa643,16,.78f);
            for(int j=-9;j<=9;j++)
            {
                // Leave a service break for the receiving door. Large stone
                // voussoirs carry the drum on recessed concentric footings.
                float a=Mathf.PI*.5f+j*.292f;
                body.Arc(p+Y(.45f),6.92f,7.79f,.89f,j%3==0 ? Basalt : 0x01515a5fu,a-.14f,a+.14f,4);
                body.Arc(p+Y(1.13f),6.86f,7.43f,.49f,j%4==0 ? 0x0165625du : Basalt,a-.142f,a+.142f,4);
            }
            Portal(body,trim,x,3.68f,2.31f,false);
            body.Housing(V(x,2.84f,3.9f),V(3.49f,.31f,1.35f),.19f,.055f,Graphite);
            // Planted drainage at the end of the retaining arc, beyond the
            // moving rack. A copper header feeds each channel at the heel.
            for(int k=0;k<3;k++)
            {
                Vector3 toe=V(x+s*(3.32f+k*1.42f),.206f,3.74f+k*.54f);
                Bed(body,leaves,toe,.638f,.426f,k+2);
                trim.Pipe(toe+Y(.53f),toe+Y(.53f)+V(0,0,2.6f),.051f,Copper,6);
            }
            Rack(root,body,trim,x-6.39f*s,h,phase);
        }

        // The goods platform runs inside fixed guides. Keep moving loads
        // out of both the ramp and the promenade, with the same lift travel.
        void Rack(Transform root,ValleyMesh body,ValleyMesh trim,float aX,float h,float phase)
        {
            Vector3 basePt = V(aX,.21f,4.17f);
            for(int j=-1;j<=1;j+=2)
            {
                Vector3 toe=basePt+V(j*1.37f,0,0);
                body.Beam(toe,toe+Y(h+2.99f),.21f,.33f,Steel);
                trim.Beam(toe-Vector3.forward*.2f,toe+Y(h+2.99f)-Vector3.forward*.2f,.087f,.07f,Brass);
                for(int k=0;k<=Mathf.FloorToInt((h+2.86f)/.41f);k++)
                    trim.Box(toe.x,toe.y+.41f*k,3.975f,.18f,.084f,.092f,Dark);
            }
            body.Housing(basePt+Y(h+3.03f),V(3.25f,.52f,1.41f),.21f,.079f,Brass);
            body.Box(aX,h+3.24f,3.45f,1.58f,.096f,.06f,Strip);
            // The variable-height rails stay in the ward. Update animates
            // only the load in sill space, preserving its 10 mm guide gap.
            var sill=Child(root,"Freight rack sill");
            sill.localPosition=basePt;
            var pallet=RidgeKit.Place(sill,"FreightRack",Vector3.zero,works);
            pallet.name="Freight rack";
            lifts.Add((pallet,0,h,phase+3,0,0));
        }


        // NW. The fixed outlying workshop sits inside a cut, not on the
        // platform of a second moving foundry. Gold collars and exposed
        // graphite combs carry the FS-T01 family out onto the roof.
        void Cut(Transform root,ValleyMesh body,ValleyMesh trim,ValleyMesh leaves,int s)
        {
            Vector3 p=V(55*s,.18f,10.36f);
            body.Drum(p+Y(1.14f),4.82f,4.6f,2.31f,Basalt,36);
            body.Drum(p+Y(2.56f),4.67f,4.27f,.69f,Enamel,36);
            body.Drum(p+Y(2.94f),4.33f,4.29f,.17f,Steel,36);
            body.Arc(p+Y(3.11f),1.86f,2.36f,.29f,Brass,0,2*Mathf.PI,30);
            body.Drum(p+Y(3.09f),1.86f,1.82f,.18f,Graphite,30);
            for(int k=-1;k<=1;k++)
                trim.Box(p.x+k*.43f,3.385f,p.z,.092f,.073f,2.18f,Copper);
            Portal(body,trim,p.x,5.56f,2.13f,false);
            body.Housing(V(p.x,2.89f,5.45f),V(3.39f,.27f,1.55f),.12f,.06f,Steel);
            for(int side=-1;side<=1;side+=2)
            {
                Vector3 bed=p+V(side*3.04f,3.086f,0);
                body.Box(bed.x,bed.y,bed.z,1.21f,.156f,4.16f,Copper);
                for(int k=-4;k<=4;k++)
                {
                    float z=bed.z+k*.456f;
                    body.Housing(V(bed.x,bed.y+.93f,z),V(1.08f,1.91f,.18f),.08f,.051f,Graphite);
                    trim.Pipe(V(bed.x-.57f,bed.y+.19f,z),V(bed.x+.57f,bed.y+.19f,z),.088f,Brass,6);
                }
            }
            for(int tier=0;tier<3;tier++)
            {
                float r=5.5f+tier*1.06f;
                for(int i=0;i<14;i++)
                {
                    float a=-.386f+i*.278f;
                    // The third bench rises with the rear cut. Keep the
                    // stair side low and the middle catwalk level throughout.
                    float y=1.29f+tier*1.25f;
                    if(tier==2)
                        y+=i<3 ? -.37f : i<6 ? .24f : i<10 ? .91f : i<12 ? .31f : -.48f;
                    float stop=a+(tier==1 && i==13 ? .307f : .273f);
                    body.Arc(p+Y(y*.5f),r,r+1.12f,y,i%3==0 ? Basalt : 0x01596261u,a,stop,5);
                    body.Arc(p+Y(y),r-.045f,r+1.16f,.106f,tier==1 ? Steel : Basalt,a,stop,5);
                    if(tier==2 && (i<=2 || (i>=6 && i<=11)))
                    {
                        Vector3 plant=p+R(a+.14f)*(r+.56f)+Y(y+.052f);
                        for(int k=-1;k<=1;k++)
                            Sprig(leaves,plant+R(a+1.71f)*(.53f*k),.46f+.102f*((i+2*k+3)%5),i+k+2);
                    }
                }
            }
            // Maintenance stair to the middle walk. Rise 2.54 m, treads
            // finish flush with the ledge at d=7.72 and clear the handrail.
            float stair=61.42f*s;
            for(int j=0;j<15;j++)
            {
                float rise=(j+1)*2.54f/15;
                float z=3.29f+.299f*j;
                body.Box(stair,.18f+.5f*rise,z,1.04f,rise,.303f,Basalt);
                trim.Box(stair,.193f+rise,z-.12f,1.01f,.029f,.05f,Steel);
                if(j%3==0)
                    for(int side=-1;side<=1;side+=2)
                    {
                        Vector3 foot=V(stair+.498f*side,.18f+rise,z);
                        trim.Pipe(foot,foot+Y(.947f),.032f,Brass,5);
                        trim.Pipe(foot+Y(.947f),foot+V(0,1.455f,.897f),.037f,Brass,6);
                    }
            }
            body.Box(stair,2.664f,7.86f,1.08f,.19f,.79f,Steel);
            Rack(root,body,trim,48.72f*s,2.58f,1.29f);
        }

        // SW. Clearance above the inner goods rack leads into a slotted,
        // low transfer shed. A separate inspection crown sits behind the bay.
        void Freight(Transform root,ValleyMesh body,ValleyMesh trim,ValleyMesh glass,ValleyMesh leaves,int s)
        {
            float x=31*s;
            Rack(root,body,trim,24.45f*s,3.22f,2.3f);
            body.Housing(V(x,2.32f,13.01f),V(16.81f,4.3f,1.57f),.42f,.14f,Basalt);
            body.Housing(V(33.64f*s,1.45f,14.85f),V(8.79f,2.55f,5.56f),.59f,.11f,Basalt);
            body.Drum(V(33.65f*s,2.85f,15.08f),3.24f,2.68f,.69f,Enamel,24);
            body.Drum(V(33.65f*s,3.24f,15.08f),2.42f,2.31f,.21f,Graphite,24);
            body.Arc(V(33.65f*s,3.38f,15.08f),1.23f,1.49f,.18f,Brass,0,2*Mathf.PI,24);
            ServiceWall(body,trim,glass,V(33.64f*s,.18f,17.63f),Vector3.left,7.47f,2.52f,false,0);
            ServiceWall(body,trim,glass,V(25.98f*s,.18f,13.795f),Vector3.left,5.79f,4.26f,false,2);
            Portal(body,trim,28.09f*s,11.18f,2.28f,false);
            body.Box(x,1.225f,11.971f,16.26f,2.09f,.551f,Graphite);
            Bed(body,leaves,V(38.17f*s,.206f,5.235f),1.22f,.72f,7);
            Bed(body,leaves,V(21.37f*s,.206f,5.195f),.81f,.86f,4);
            for(int j=0;j<5;j++)
            {
                float a=(22.87f+4.07f*j)*s;
                body.Box(a,2.39f,8.76f,.28f,4.37f,.52f,Steel);
                body.Box(a,4.43f,10.14f,.32f,.46f,5.79f,Dark);
                trim.Beam(V(a,3.25f,8.78f),V(a,4.39f,10.39f),.192f,.166f,Copper);
                if(j==4) continue;
                float mid=a+s*2.035f;
                if(j!=1)
                {
                    for(int k=-1;k<=1;k++)
                    {
                        float sx=mid+s*k*1.21f;
                        Recess(body,trim,glass,V(sx-.606f,2.34f,11.46f),V(sx+.606f,2.34f,11.46f),
                            1.64f,.551f,3+j+k,true);
                        if(j==2 && k!=1) continue; // Hoist needs a clear drop.
                        for(int r=-1;r<=1;r+=2)
                            body.Box(sx+r*.392f,.249f,10.28f,.146f,.14f,1.62f,Dark);
                        body.Box(sx,.365f,10.28f,1.167f,.106f,1.6f,Steel);
                        if(j==3)
                        {
                            // Cable drums, clamped to the outer transfer bay.
                            Vector3 axle=V(sx,.979f,10.28f);
                            body.Pipe(axle-V(0,0,.57f),axle+V(0,0,.57f),.437f,Copper,14);
                            for(int r=-1;r<=1;r+=2)
                                body.Pipe(axle+V(0,0,.49f*r),axle+V(0,0,.598f*r),.561f,Graphite,18);
                            trim.Pipe(axle-V(0,0,.597f),axle-V(0,0,.632f),.256f,Steel,12);
                            trim.Pipe(axle-V(0,0,.631f),axle-V(0,0,.644f),.123f,Dark,12);
                            for(int m=0;m<6;m++)
                                trim.Pipe(axle+V(0,0,.14f*m-.39f),axle+V(0,0,.14f*m-.359f),.444f,Brass,14);
                        }
                        else
                        {
                            float h=.641f+.31f*((j+k+1)%3);
                            body.Housing(V(sx,.418f+h*.5f,10.28f),V(1.08f,h,1.44f),.105f,.044f,
                                k==1 ? Copper : Steel);
                            for(int r=-1;r<=1;r+=2)
                                trim.Box(sx+r*.311f,.418f+h*.5f,10.28f,.054f,h+.025f,1.474f,Dark);
                            trim.Box(sx,.418f+h*.5f,9.54f,.411f,.177f,.072f,Enamel);
                            trim.Box(sx,.439f+h*.5f,9.493f,.282f,.054f,.039f,Dark);
                        }
                    }
                }
                body.Box(mid,4.38f,8.18f,4.04f,.411f,.42f,Graphite);
                body.Box(mid,4.157f,8.18f,2.97f,.082f,.117f,Strip);
            }
            // A real opening separates two runs of ribbed roof in plan.
            for(int side=-1;side<=1;side+=2)
            {
                float z=10.15f+side*2.16f;
                body.Housing(V(x,4.75f,z),V(17.22f,.41f,2.93f),.24f,.078f,Steel);
                body.Box(x,4.45f,z+side*1.36f,16.84f,.27f,.29f,Graphite);
                trim.Box(x,4.539f,z+side*1.512f,16.81f,.054f,.043f,Copper);
                for(int k=0;k<6;k++)
                {
                    float a=x+s*(k-2.5f)*2.67f;
                    // Group the rooflights above the sorting bench and
                    // the cable reels, clear of the hoist brackets.
                    if(side<0 ? k<=1 : k>=4) glass.Box(a,4.977f,z,2.23f,.077f,1.74f,Glass);
                    else
                    {
                        body.Box(a,4.964f,z,2.21f,.061f,1.76f,Graphite);
                        for(int i=-2;i<=2;i++)
                            trim.Box(a,5.058f,z+i*.303f,2.15f,.148f,.16f,Steel);
                    }
                    trim.Box(a+1.26f,4.997f,z,.076f,.111f,2.85f,Brass);
                }
            }
            for(int j=-1;j<=1;j+=2)
            {
                float a=31.54f*s+2.04f*j;
                body.Box(a,4.97f,10.15f,.38f,.25f,2.37f,Graphite);
                body.Box(a,5.69f,10.15f,.21f,1.51f,1.01f,Steel);
                trim.Beam(V(a,5.99f,10.15f),V(a,4.95f,8.58f),.12f,.12f,Copper);
                trim.Beam(V(a,5.99f,10.15f),V(a,4.95f,11.72f),.12f,.12f,Copper);
            }
            body.Box(31.54f*s,6.45f,10.15f,4.77f,.361f,.72f,Brass);
            body.Housing(V(31.54f*s,6.157f,10.15f),V(.97f,.371f,.686f),.117f,.084f,Steel);
            for(int j=-1;j<=1;j+=2)
            {
                float a=31.54f*s+j*.222f;
                body.Pipe(V(a,6.19f,10.15f),V(a,2.72f,10.15f),.036f,Steel,6);
                trim.Pipe(V(a,2.92f,10.15f),V(a,2.67f,10.15f),.061f,Brass,6);
            }
            Vector3 hook=V(31.54f*s,2.134f,10.15f);
            for(int j=0;j<9;j++)
            {
                Vector3 H(int k) => hook+V(.171f*Mathf.Cos(1.57f+k*.558f),.171f*Mathf.Sin(1.57f+k*.558f),0);
                trim.Pipe(H(j),H(j+1),.047f,Steel,7);
            }
            body.Housing(V(31.54f*s,2.56f,10.15f),V(.67f,.59f,.38f),.156f,.066f,Copper);
        }
    }
}
