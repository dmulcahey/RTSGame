#nullable enable
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    // Guide 1.0 CU-W01 ferry steps and market, FS-W01 collector access,
    // CW-W01 weathered industrial fittings. These local services have no
    // colliders, simulation IDs or team markings. All dimensions in metres.
    internal sealed class RidgeWaterfront : MonoBehaviour
    {
        const uint Stone=0x01aea89e, Concrete=0x01716f66, Slate=0x0144484c,
            Rail=0xabb2ad, Iron=0x505660, Dark=0x232a31, Rubber=0x011e2023,
            Brass=0xb88948, Copper=0x925634, Ivory=0xf1ebd8, Blue=0x275fa1,
            Lamp=0x9fffd490, Wood=0x018d5641;
        const float Lip=.18f, Deck=1.30f, Street=.206f;
        readonly List<Mesh> owned = new();
        readonly List<(Transform carrier, Vector3 from, Vector3 to, float phase, float speed)> runs = new();
        readonly List<Transform> axles = new();
        readonly List<(Transform head, Quaternion rest, Vector3 up, Vector3 across, float phase, float sweep)> looks = new();
        RidgePlanting stands = null!;
        RidgeSceneClock? clock;
        Material works = null!, leaves = null!, glazing = null!;

        // The same component serves permanent landings and pooled, observed
        // crews. Rejoin the field clock on reveal and leave it on concealment.
        void OnEnable()
        {
            clock=GetComponentInParent<RidgeSceneClock>();
            if(clock!=null) clock.Register(this);
        }

        void OnDisable()
        {
            if(clock!=null) clock.Unregister(this);
            clock=null;
        }

        static Vector3 P(float x, float y, float z) => new(x,y,z);
        static Vector3 Up(float h) => Vector3.up*h;
        static Transform Child(Transform parent, string label)
        {
            var item = new GameObject(label) { layer=parent.gameObject.layer };
            item.transform.SetParent(parent,false);
            return item.transform;
        }

        static RidgeWaterfront Site(Transform root, string label, Material alloy, Material plants, RidgePlanting stands)
        {
            var site=Child(root,label).gameObject.AddComponent<RidgeWaterfront>();
            site.works=alloy;
            site.stands=stands;
            site.leaves=plants;
            return site;
        }

        internal static RidgeWaterfront Build(Transform basin, Material alloy, Material foliage)
        {
            var site=Site(basin,"Ridge | water access",alloy,foliage,new RidgePlanting(foliage,basin.gameObject.layer));
            site.glazing=new Material(Resources.Load<Material>("RiverLit").shader) {name="Quay | blue frit"};
            site.glazing.SetColor("_BaseColor",new Color(.086f,.286f,.535f));
            site.glazing.SetFloat("_Metallic",.31f);
            site.glazing.SetFloat("_Smoothness",.94f);
            foreach(int shore in new[]{-1,1})
            foreach(int end in new[]{-1,1}) site.Landing(shore,end);
            return site;
        }

        // Keep the two landings together on their measured shore, beyond
        // either selectable approach. Local crews and lights follow the root.
        readonly List<(Transform Root,float Z)> landingRoots=new();
        readonly List<(ValleyMesh Plants,Transform Root,Material Material)> planters=new();
        bool outerBanks;
        int? bankStation;
        int? strandMap;
        RidgePlanting? strand;
        List<Rect> clearings=new(), visible=new();

        // These clumps have their own occupancy cache. The dry terrain,
        // trees on rock and the public road atlas never change with sight.
        void BindStrand(RidgeMap map,DuelView? view)
        {
            int? fingerprint=map.Coastal ? map.Fingerprint : (int?)null;
            if (strandMap!=fingerprint)
            {
                clearings.Clear();
                strandMap=fingerprint;
                strand=null;
                if (map.Coast is { } survey)
                {
                    strand=new RidgePlanting(leaves,gameObject.layer);
                    strand.Add(ValleyTerrain.Strand(map,survey),transform);
                }
            }
            if (strand==null || map.Coast is not { } coast) return;
            visible.Clear();
            void Reserve((int L,int T,int R,int B) box)
            {
                var a=RidgeField.World(box.L,box.B,map.Station);
                var b=RidgeField.World(box.R,box.T,map.Station);
                const float r=ValleyTerrain.StrandRadius;
                visible.Add(Rect.MinMaxRect(a.x-r,a.z-r,b.x+r,b.z+r));
            }
            if (view!=null)
            foreach (var unit in view.Units)
            {
                if (unit.Health<=0 || unit.Y>coast.ShelfTop) continue;
                if (unit.Kind==Hull.Dock)
                {
                    if (coast.TryDock(unit.X,unit.Y,out var dock,heading:unit.WorldScale ? unit.Heading : null)) Reserve(dock.DockBounds);
                }
                else if (unit.Kind==Hull.Ferry)
                {
                    if (RidgeFleet.TryRamp(map,unit.X,unit.Y,out var beach))
                        Reserve(beach.Bounds(-2*beach.Step,0,beach.Pier.SlipHalf));
                }
                else if (!RidgeStats.Mobile(unit.Kind))
                {
                    var lot=new RidgeSite(unit);
                    Reserve((lot.X-lot.HalfX,lot.Y-lot.HalfY,lot.X+lot.HalfX,lot.Y+lot.HalfY));
                }
            }
            if (visible.Count==clearings.Count)
            {
                int i=0;
                while (i<visible.Count && visible[i]==clearings[i]) i++;
                if (i==visible.Count) return;
            }
            strand.ClearGround(visible);
            (clearings,visible)=(visible,clearings);
        }

        internal void BindBanks(RidgeMap map,DuelView? view)
        {
            BindStrand(map,view);
            int? station=map.FreeBanks ? map.Station : (int?)null;
            if(outerBanks==map.Wilds && station==bankStation)return;
            outerBanks=map.Wilds;
            bankStation=station;
            float north=RidgeMap.NorthReach*.001f, south=-RidgeMap.SouthReach*.001f;
            if (station.HasValue)
            {
                var lower=map.BridgeShores[1];
                north=(map.MainY-lower.Min)*.001f;
                south=(map.MainY-lower.Max)*.001f;
            }
            foreach(var item in landingRoots)
            {
                float z=outerBanks ? (item.Z>0 ? north+3 : south-3) : item.Z;
                item.Root.localPosition=P(0,0,z);
            }
            // Planting caches world poses. Rebind only the two terraced
            // gardens when the landing roots change, never on a POV switch.
            stands=new RidgePlanting(leaves,gameObject.layer);
            foreach(var item in planters) stands.Add(item.Plants,item.Root,item.Material);
        }

        internal void DrawBanks(Camera lens)
        {
            stands.Draw(lens);
            strand?.Draw(lens);
        }

        internal static void Ward(Transform root, Material alloy, Material foliage, int shore, int end, RidgePlanting stands)
        {
            var site=Site(root,"Quay | promenade",alloy,foliage,stands);
            site.Service(shore*end,shore>0,end>0);
        }

        Transform Batch(Transform parent,string label,ValleyMesh data,Material material,bool fine=false)
        {
            var child=Child(parent,label);
            if(landingRoots.Count>0 && data.Plants!=null)
                planters.Add((data,child,material));
            if(!data.HasFaces)
            {
                data.PlaceChildren(child,material);
                stands.Add(data,child,material);
                return child;
            }
            var mesh=data.Bake(label);
            owned.Add(mesh);
            child.gameObject.AddComponent<MeshFilter>().sharedMesh=mesh;
            var renderer=child.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial=material;
            data.PlaceChildren(child,material);
            stands.Add(data,child,material);
            renderer.lightProbeUsage=LightProbeUsage.Off;
            if(fine)
            {
                var group=child.gameObject.AddComponent<LODGroup>();
                group.SetLODs(new[]{new LOD(.075f,new Renderer[]{renderer})});
                group.RecalculateBounds();
            }
            return child;
        }

        void Run(Transform carrier, Vector3 from, Vector3 to, float phase, float speed)
        {
            runs.Add((carrier,from,to,phase,speed));
            Present(0);
        }

        // Same scaled clock as RidgeField and the ward lifts. Ease in from a
        // standstill and dwell at each stop. The axles follow chassis travel.
        internal void Present(float seconds)
        {
            // Neck motion stays above the shoulder chain. A person can look
            // up from a docket without the fingers drifting off its handle.
            foreach(var look in looks)
            {
                float t=seconds*.47f+look.phase;
                float turn=Mathf.SmoothStep(-1,1,.5f+.78f*Mathf.Sin(t));
                look.head.localRotation=Quaternion.AngleAxis(turn*look.sweep,look.up)
                    *Quaternion.AngleAxis(2.6f*Mathf.Sin(1.71f*t),look.across)*look.rest;
            }
            foreach(var reader in readers) reader.Present(seconds);
            foreach(var run in runs)
            {
                float angle=seconds*run.speed+run.phase;
                float progress=Mathf.SmoothStep(0,1,.5f+.605f*Mathf.Sin(angle));
                Vector3 travel=(run.to-run.from)*progress;
                run.carrier.localPosition=run.from+travel;
                foreach(var axle in axles)
                    if(axle.parent==run.carrier)
                        axle.localRotation=Quaternion.AngleAxis(RidgeCart.Roll(travel.x,run.carrier.localScale),Vector3.forward);
            }
        }

        void OnDestroy()
        {
            foreach(var mesh in owned) Destroy(mesh);
            if(glazing) Destroy(glazing);
        }

        // A lip at the ward meets seven rises above the planted bank. The
        // stairs turn down only where the rock recedes from the channel.
        void Landing(int side,int end)
        {
            bool east=side>0, north=end>0;
            string label=east ? (north ? "Market overlook" : "Garden stairs")
                              : (north ? "Intake winch" : "Coil transfer");
            Transform pier=Child(transform,label);
            pier.localPosition=P(0,0,north ? 39.5f : -13.5f);
            landingRoots.Add((pier,pier.localPosition.z));
            if(!east) pier.localRotation=Quaternion.Euler(0,180,0);
            var frame=new ValleyMesh();
            var trim=new ValleyMesh();
            uint wall=east ? Stone : Concrete;
            uint metal=east ? Rail : Brass;

            frame.Box(14.53f,.037f,0,1.04f,.286f,2.04f,wall);
            for(int i=0;i<7;i++)
            {
                float y=Lip+.16f*(i+1);
                frame.Box(13.88f-.28f*i,y*.5f-.03f,0,.28f,y+.06f,2.04f,wall);
                trim.Box(14.002f-.28f*i,y+.005f,0,.034f,.012f,2,metal);
            }
            foreach(int s in new[]{-1,1})
            {
                Handrail(trim,P(14.94f,Lip,s*.96f),P(14.02f,Lip,s*.96f),metal);
                Handrail(trim,P(14.02f,Lip,s*.96f),P(12.06f,Deck,s*.96f),metal);
            }

            float front=east ? 4.47f : (north ? 5.64f : 5.03f);
            float back=12.06f;
            float middle=(front+back)*.5f;
            frame.Housing(P(middle,Deck-.186f,0),P(back-front,.372f,3.19f),.25f,.041f,wall);
            for(int i=0;i<6;i++)
            {
                float step=(back-front)/6;
                frame.Box(front+(i+.5f)*step,Deck+.007f,0,step-.016f,.016f,2.86f,east ? 0x01c3bfb2u : Iron);
            }
            foreach(int s in new[]{-1,1})
            {
                float z=s*1.48f;
                frame.Box(middle,.96f,z,back-front-.35f,.24f,.14f,east ? Ivory : Dark);
                for(int i=0;i<3;i++)
                {
                    float x=front+.42f+i*(back-front-1)*.5f;
                    // Tie the projecting rim into bedrock. Free-standing
                    // posts would require changing the baked waterline.
                    if(i==0)
                    {
                        frame.Beam(P(x,.925f,z*.74f),P(10.92f,-2.62f,z*.74f),.28f,.34f,Iron);
                        frame.Beam(P(x,.62f,z*.74f),P(10.92f,.62f,z*.74f),.32f,.41f,wall);
                    }
                    else
                    {
                        frame.Pipe(P(x,-1.28f,z*.74f),P(x,.97f,z*.74f),.24f,wall,10,.82f);
                        frame.Beam(P(x,-.42f,z*.74f),P(x+.91f,.94f,z*.74f),.14f,.19f,Iron);
                    }
                    trim.Box(x,1,z,.42f,.052f,.16f,Lamp);
                }
                // The ferry stair and intake lift both use the -Z side.
                float clear=s<0 && east!=north ? front+1.97f : front+.19f;
                Handrail(trim,P(clear,Deck,z),P(back-.13f,Deck,z),metal);
            }
            Handrail(trim,P(front+.15f,Deck,-1.39f),P(front+.15f,Deck,1.39f),metal);
            if(east && north) Market(pier,frame,trim);
            else if(east) GardenStair(pier,frame,trim,front);
            else if(north) Intake(pier,frame,trim,front);
            else Transfer(pier,frame,trim);
            Batch(pier,label+" | supports",frame,works);
            Batch(pier,label+" | rails and hardware",trim,works,true);
        }

        static void Handrail(ValleyMesh m,Vector3 a,Vector3 b,uint metal)
        {
            int bays=Mathf.CeilToInt((b-a).magnitude/1.46f);
            for(int i=0;i<=bays;i++)
            {
                Vector3 p=Vector3.Lerp(a,b,(float)i/bays);
                m.Pipe(p-Up(.03f),p+Up(1.02f),.027f,Iron,6);
                m.Pipe(p,p+Up(.09f),.054f,metal,8);
            }
            m.Pipe(a+Up(1.02f),b+Up(1.02f),.035f,metal);
            m.Pipe(a+Up(.53f),b+Up(.53f),.019f,Iron,6);
            m.Beam(a+Up(.069f),b+Up(.069f),.048f,.078f,Iron);
        }

        static void Pool(Transform parent,Vector3 p)
        {
            var source=Child(parent,"Recessed task light");
            source.localPosition=p;
            source.localRotation=Quaternion.Euler(90,0,0);
            var light=source.gameObject.AddComponent<Light>();
            light.type=LightType.Spot;
            light.spotAngle=109;
            light.innerSpotAngle=60;
            light.range=4.85f;
            light.intensity=9.8f;
            light.color=new Color(1,.69f,.38f);
            light.shadows=LightShadows.None;
        }

        void Intake(Transform pier,ValleyMesh m,ValleyMesh trim,float front)
        {
            // Captive pump basket on twin vertical rack guides. The lower
            // landing and discharge elbow stay above the moving water.
            float x=front+.72f;
            const float z=-2.38f, low=ValleyFall.Water+.83f;
            m.Housing(P(x,low-.17f,z),P(2.06f,.31f,2.12f),.18f,.06f,Concrete);
            foreach(float w in new[]{z-.72f,z+.72f})
                m.Beam(P(x-.76f,low-.28f,w),P(10.89f,low-.28f,w),.21f,.26f,Iron);
            foreach(int s in new[]{-1,1})
            {
                float guide=x+s*.82f;
                m.Box(guide,.13f,z,.15f,6.71f,.16f,Iron);
                trim.Box(guide-s*.078f,.07f,z,.023f,6.15f,.08f,Brass);
                m.Beam(P(guide,2.84f,z),P(guide,1,z+1.42f),.105f,.098f,Dark);
                // Stops below and above travel, outside the sliding shoes.
                m.Box(guide,low-.063f,z,.26f,.125f,.28f,Copper);
                m.Box(guide,Deck+.79f,z,.26f,.12f,.28f,Brass);
            }
            m.Housing(P(x,3.43f,z),P(2.11f,.36f,.81f),.14f,.05f,Dark);
            m.Box(x,3.248f,z,.97f,.025f,.11f,Lamp);
            Pool(pier,P(x,3.21f,z));
            var basket=new ValleyMesh();
            basket.Housing(P(0,.103f,0),P(1.44f,.2f,1.39f),.11f,.046f,Brass);
            basket.Drum(P(0,.53f,0),.399f,.52f,.65f,Dark,18);
            for(int i=0;i<5;i++)
                basket.Drum(P(0,.26f+.14f*i,0),.455f+i*.025f,.461f+i*.025f,.034f,Brass,18);
            basket.Drum(P(0,.88f,0),.54f,.38f,.096f,Iron);
            basket.Drum(P(0,.95f,0),.21f,.18f,.09f,Ivory);
            foreach(int s in new[]{-1,1})
            {
                basket.Box(.679f*s,.48f,0,.123f,.86f,.39f,Iron);
                basket.Beam(P(.68f*s,.84f,0),P(.42f*s,.64f,0),.087f,.12f,Copper);
                basket.Box(.68f*s,.42f,.2f,.073f,.17f,.025f,Lamp);
                // Both cheeks of the carriage wrap the vertical rack.
                foreach(int face in new[]{-1,1})
                foreach(float h in new[]{.19f,.757f})
                {
                    float u=.116f*face;
                    basket.Box(.801f*s,h,u,.249f,.145f,.062f,Brass);
                    basket.Pipe(P(.82f*s,h,u),P(.82f*s,h,u*1.39f),.043f,Dark,8);
                }
            }
            Run(Batch(pier,"Collector filter | rack elevator",basket,works),
                P(x,low,z),P(x,Deck-.19f,z),.34f,.254f);
            // Clamped brass coolant returns set into the retaining wall.
            foreach(float r in new[]{.41f,.94f})
            {
                Vector3 a=P(6.45f,-2.7f,r),b=P(6.45f,.29f,r);
                m.Pipe(a,b,.164f,Copper,12);
                m.Pipe(b,b+Vector3.right*3,.164f,Copper,12);
                foreach(float y in new[]{-2.54f,-1.6f,-.59f,.25f})
                    trim.Drum(P(a.x,y,r),.204f,.204f,.094f,Iron,12);
                m.Pipe(a-Vector3.right*.72f,a,.17f,Iron,12);
                trim.Pipe(a-Vector3.right*.78f,a-Vector3.right*.68f,.21f,Brass,16);
            }
        }

        void Transfer(Transform pier,ValleyMesh m,ValleyMesh trim)
        {
            // A suspended drum traverses the covered rolling way. Yokes,
            // stays, slings and load move together so the hooks cannot slip.
            foreach(float z in new[]{-.95f,.95f})
            {
                m.Box(8.35f,4.57f,z,7.33f,.23f,.19f,Dark);
                trim.Box(8.35f,4.68f,z,7.44f,.064f,.235f,Brass);
                foreach(float x in new[]{5.61f,11.33f})
                {
                    m.Beam(P(x,Deck,z*1.29f),P(x,4.57f,z),.174f,.212f,Iron);
                    m.Beam(P(x,3.5f,z*1.09f),P(x+(x<8 ? 1 : -1),4.57f,z),.114f,.128f,Brass);
                    m.Housing(P(x,1.57f,z*1.29f),P(.41f,.54f,.37f),.062f,.04f,Slate);
                }
            }
            // Receiving saddles. Rollers stay below the swept bottom of
            // the loaded cradle, including acceleration away from the stop.
            foreach(float stop in new[]{5.83f,11.05f})
            {
                m.Housing(P(stop,1.409f,0),P(1.132f,.19f,1.394f),.092f,.027f,Dark);
                foreach(int side in new[]{-1,1})
                {
                    float pad=stop+side*.328f;
                    m.Housing(P(pad,1.716f,0),P(.211f,.47f,1.284f),.042f,.025f,Iron);
                    m.Pipe(P(pad,1.979f,-.632f),P(pad,1.979f,.632f),.094f,Brass,14);
                    foreach(int end in new[]{-1,1})
                    {
                        trim.Box(pad,1.884f,end*.569f,.244f,.308f,.106f,Brass);
                        trim.Pipe(P(pad,1.979f,end*.62f),P(pad,1.979f,end*.681f),.057f,Iron);
                    }
                }
            }
            var trolley=new ValleyMesh();
            trolley.Housing(P(0,4.86f,0),P(1.47f,.3f,2.3f),.12f,.06f,Brass);
            trolley.Housing(P(.18f,5.092f,0),P(.84f,.18f,1.73f),.095f,.04f,Iron);
            for(int i=0;i<6;i++) trolley.Box(.17f,5.19f,-.64f+i*.25f,.67f,.04f,.16f,Dark);
            foreach(int s in new[]{-1,1})
            {
                trolley.Box(0,4.42f,s*.64f,.48f,.63f,.24f,Dark);
                // Forged fork embraces the spool axle at both bearing eyes.
                trolley.Pipe(P(0,2.61f,s*.51f),P(0,2.61f,s*.656f),.141f,Brass,16);
                trolley.Pipe(P(0,2.61f,s*.65f),P(0,2.61f,s*.682f),.078f,Iron,12);
                foreach(int end in new[]{-1,1})
                    trolley.Beam(P(end*.184f,4.21f,s*.64f),P(end*.043f,2.68f,s*.582f),.087f,.113f,Brass);
                trolley.Box(0,3.6f,s*.62f,.384f,.092f,.145f,Iron);
                trolley.Pipe(P(0,4.248f,s*.75f),P(0,4.248f,s*.794f),.112f,Brass,12);
                trolley.Box(0,4.86f,s*1.155f,.33f,.056f,.02f,Lamp);
            }
            var carriage=Batch(pier,"Coil hoist | travelling cradle",trolley,works);
            carriage.gameObject.layer=8;
            RidgeKit.Place(carriage,"QuayReel",P(0,2.61f,0),works);
            Run(carriage,
                P(5.83f,0,0),P(11.05f,0,0),-1.8f,.28f);
            m.Box(11.86f,4.51f,0,.14f,.1f,1.88f,Dark);
            m.Box(11.86f,4.45f,0,.12f,.032f,.88f,Lamp);
            Pool(pier,P(11.86f,4.38f,0));
        }

        void GardenStair(Transform pier,ValleyMesh m,ValleyMesh trim,float front)
        {
            float x=front+1.08f;
            const int count=25;
            const float foot=ValleyFall.Water+.92f, tread=.278f, start=-1.58f;
            const float rise=(Deck-foot)/count, end=start-count*tread;
            for(int i=0;i<count;i++)
            {
                float y=Deck-(i+1)*rise,z=start-(i+.5f)*tread;
                m.Box(x,y-.124f,z,1.72f,.247f,tread,Stone);
                trim.Box(x,y+.004f,z-.114f,1.65f,.009f,.035f,Iron);
                if(i%5==4) trim.Box(x,y-.081f,z-.14f,.48f,.025f,.016f,Lamp);
            }
            foreach(int s in new[]{-1,1})
            {
                Vector3 a=P(x+s*.804f,Deck,start), b=P(a.x,foot,end);
                Vector3 c=s<0 ? P(front+.15f,Deck,-1.39f) : P(front+1.97f,Deck,-1.48f);
                trim.Pipe(a+Up(1.02f),c+Up(1.02f),.035f,Rail);
                trim.Pipe(a+Up(.53f),c+Up(.53f),.019f,Iron);
                m.Beam(a-Up(.24f),b-Up(.24f),.15f,.26f,Iron);
                Handrail(trim,a,b,Rail);
                m.Beam(b-Up(.17f),P(11.09f,-3.41f,end+s*.24f),.17f,.28f,Iron);
            }
            m.Housing(P(x+.35f,foot-.21f,end-.95f),P(2.74f,.42f,1.955f),.17f,.062f,Concrete);
            Handrail(trim,P(x+.84f,foot,end),P(x+1.59f,foot,end-.18f),Rail);
            Handrail(trim,P(x+1.59f,foot,end-.18f),P(x+1.59f,foot,end-1.79f),Rail);
            Handrail(trim,P(x+1.59f,foot,end-1.79f),P(x-.74f,foot,end-1.79f),Rail);
            foreach(float offset in new[]{.27f,1.61f})
            {
                Vector3 cleat=P(x-.87f,foot,end-offset);
                m.Drum(cleat+Up(.095f),.089f,.081f,.19f,Dark,12);
                m.Drum(cleat+Up(.184f),.115f,.12f,.045f,Brass,12);
            }
            NotchLamp(m,pier,P(x+1.51f,foot,end-1.55f));
            var garden=new ValleyMesh();
            for(int i=0;i<3;i++)
                PlanterBox(trim,garden,P(6.42f+1.69f*i,Deck+.015f,.99f),i+2);
            Batch(pier,"Hanging path | planting",garden,leaves,true);
        }

        static void NotchLamp(ValleyMesh m,Transform pier,Vector3 p)
        {
            m.Pipe(p,p+Up(2.39f),.045f,Iron,10,.76f);
            m.Pipe(p+Up(2.21f),p+Up(2.39f),.048f,Brass);
            Vector3 light=p+P(-.49f,2.33f,0);
            m.Beam(p+Up(2.34f),light,.059f,.055f,Iron);
            m.Drum(light-Up(.061f),.187f,.08f,.128f,Iron,14);
            m.Drum(light-Up(.13f),.137f,.139f,.03f,Lamp,14);
            Pool(pier,light-Up(.16f));
        }

        void Market(Transform pier,ValleyMesh m,ValleyMesh trim)
        {
            // Open curve of the rain porch, with a cobalt glazed clerestory,
            // downstand ribs and unobstructed views through both ends.
            var panes=new ValleyMesh();
            var beds=new ValleyMesh();
            const float width=4.58f;
            Vector3 Roof(float x,float a) => P(x,3.50f+.99f*Mathf.Cos(a),1.65f*Mathf.Sin(a));
            for(int i=0;i<12;i++)
            {
                float a=(i-6)*.24f,b=a+.24f;
                for(int j=0;j<3;j++)
                {
                    float x=4.93f+j*width/3;
                    Vector3 p=Roof(x,a),q=Roof(x,b),r=Roof(x+width/3,b),s=Roof(x+width/3,a);
                    var roof=i<2 || i>9 || j==1 ? panes : m;
                    roof.Quad(p,q,r,s,Ivory);
                    m.Quad(p-Up(.043f),s-Up(.043f),r-Up(.043f),q-Up(.043f),Blue);
                    trim.Beam(p-Up(.03f),q-Up(.03f),.079f,.115f,Rail);
                    if(j==2) trim.Beam(s-Up(.03f),r-Up(.03f),.079f,.115f,Rail);
                }
            }
            foreach(int s in new[]{-1,1})
            {
                m.Box(7.22f,3.56f,s*1.615f,4.68f,.198f,.13f,Ivory);
                m.Box(7.22f,3.46f,s*1.615f,4.52f,.026f,.078f,Lamp);
                foreach(float x in new[]{5.05f,9.39f})
                {
                    m.Pipe(P(x,Deck,s*1.27f),P(x,3.62f,s*1.51f),.087f,Ivory,12,.78f);
                    trim.Drum(P(x,Deck+.11f,s*1.27f),.124f,.095f,.22f,Iron,10);
                }
            }
            m.Housing(P(7.27f,4.05f,0),P(1.31f,.092f,.27f),.048f,.016f,Iron);
            m.Box(7.27f,3.994f,0,1.22f,.043f,.21f,Lamp);
            trim.Pipe(P(7.27f,4,0),P(7.27f,4.48f,0),.022f,Iron);
            Pool(pier,P(7.27f,3.94f,0));
            m.Housing(P(7.15f,1.73f,.93f),P(3.38f,.84f,.63f),.07f,.025f,Wood);
            m.Housing(P(7.15f,2.17f,.93f),P(3.48f,.081f,.75f),.072f,.018f,Ivory);
            for(int i=0;i<4;i++)
            {
                Vector3 p=P(5.9f+.81f*i,2.21f,.94f);
                trim.Housing(p+Up(.077f),P(.73f,.153f,.55f),.035f,.012f,i==2 ? Copper : Wood);
                // Set the roots just inside the .1535 m seed-tray surface.
                for(int n=0;n<8;n++)
                    Flower(beds,p+P(.167f*(n%4-1.5f),.152f,.21f*(n/4-.5f)),i*11+n,.16f);
            }
            PlanterBox(trim,beds,P(10.75f,Deck+.015f,-1.03f),11);
            Attendant(trim,P(6.81f,Deck+.015f,-.043f),true,true,-.31f);
            Attendant(trim,P(8.55f,Deck+.015f,-.11f),true,false,.63f);
            Batch(pier,"Market roof | frit",panes,glazing);
            Batch(pier,"Market | potted seedlings",beds,leaves,true);
        }

        static void PlanterBox(ValleyMesh m,ValleyMesh plants,Vector3 p,int seed)
        {
            m.AddPlacement((parent,material)=>RidgeKit.Place(parent,"QuayTrough",p,material));
            // Six fixed troughs. The .4345 m soil surface is shared with
            // the two moving ones, which retain their parent transforms.
            plants.AddStand("NurseryTrough",Matrix4x4.TRS(p+Up(.432f),
                Quaternion.Euler(0,180*(seed%2),0),P(1,.91f+.051f*(seed%5),1)));
        }

        static void Flower(ValleyMesh m,Vector3 p,int seed,float size)
        {
            // Broadleaf stock from the same nursery as the gallery pots.
            // Each stem stays rooted as its spray opens and turns above it.
            var scale=P(.77f+.061f*(seed%4),.88f+.057f*(seed%5),.87f)*size;
            m.AddStand(seed%3==1 ? "NurseryBloom" : "NurseryGreen",
                Matrix4x4.TRS(p,Quaternion.Euler(0,137.51f*seed,0),scale));
        }

        // Work stays inside each ward's raised promenade. The collector
        // trolley and the nursery cart are both reversible electric carriers.
        // Neither crosses the two public access ramps, even at full travel.
        void Service(int s,bool east,bool north)
        {
            bool outer=east==north;
            float left=outer ? 47.22f : 22.59f, right=outer ? 62.42f : 38.82f;
            float rest=outer ? 30.15f : 54.17f;
            var walk=new ValleyMesh();
            var service=Child(transform,east ? "Garden freight" : "Rolling stock");
            service.gameObject.layer=8;
            uint key=east ? Blue : Brass;
            const float lane=2.19f;
            // Charger at the end of the run, and a slotted return channel
            // alongside the axle line. The far side is clear for foot traffic.
            foreach(int d in new[]{-1,1})
            {
                float z=lane+d*.376f;
                walk.Box(s*(left+right)*.5f,Street+.003f,z,right-left+1.62f,.007f,.091f,Iron);
                walk.Box(s*(left+right)*.5f,Street+.007f,z,right-left+1.62f,.005f,.028f,Rail);
                float stop=(d<0 ? left-1.17f : right+1.17f)*s;
                walk.Housing(P(stop,Street+.29f,lane),P(.304f,.58f,1.023f),.074f,.036f,Slate);
                walk.Box(stop,Street+.58f,lane,.15f,.033f,.75f,key);
                walk.Box(stop,Street+.46f,lane-.516f,.142f,.085f,.02f,Lamp);
            }
            RidgeCart.Service(service,works,east ? leaves : null,axles,!north);
            if(east)
            {
                var herbs=new ValleyMesh();
                PlanterBox(walk,herbs,P(s*(rest-3.24f),Street,1.17f),north ? 4 : 8);
                Batch(transform,"Garden gate | herbs",herbs,leaves,true);
            }
            Run(service,P(s*left,Street+.0095f,lane),P(s*right,Street+.0095f,lane),
                (north ? .16f : 2.71f)+(east ? 0 : 1.3f),east ? .134f : .157f);

            Attendant(walk,P(s*(left+4.72f),Street,1.12f),east,north,.12f*s);
            if(east) GardenGate(walk,rest,s,north);
            else LoadingBay(walk,rest,s,north);
            Batch(transform,"Promenade | crew and docking shoes",walk,works);
        }

        // CU-W01. Live stock reaches a resident outside the service door.
        // Both people support the same pot, with four hands on its two ears.
        void GardenGate(ValleyMesh m,float bay,int s,bool north)
        {
            var plants=new ValleyMesh();
            Vector3 V(float x,float y,float z)=>P(s*(bay+x),Street+y,z);
            Vector3 pot=V(.875f,1.187f,1.805f);
            RidgeKit.Place(transform,"QuayLiftPot",pot,works);
            for(int i=-1;i<=1;i++)
                Flower(plants,pot+P(.072f*i,.107f,.026f*i),17+i,north ? .319f-.08f*i : .28f+.06f*i);
            foreach(int end in new[]{-1,1})
            {
                Vector3 bar=pot+Vector3.right*(end*s*.283f);
                // The handle is 1.187 m above the paving. Its X and Z
                // determine stance, while both soles start on the promenade.
                Vector3 feet=P(bar.x+end*s*(end<0 ? .581f : .511f),Street,bar.z);
                Resident(m,feet,true,false,end*s*Mathf.PI*.5f,bar);
            }
            // Low garden seat and stacked clay pots keep the lift doors open.
            var seat=V(-.907f,0,1.115f);
            foreach(int end in new[]{-1,1})
                m.Housing(seat+P(.531f*end,.216f,0),P(.105f,.432f,.487f),.032f,.018f,Stone);
            for(int i=-2;i<=2;i++)
                m.Box(seat.x,seat.y+.455f,seat.z+i*.103f,1.36f,.056f,.094f,Wood);
            for(int j=0;j<3;j++)
            {
                Vector3 p=seat+P((j-1)*.396f,.483f,.034f*(j%2));
                RidgeKit.Place(transform,j==1 ? "QuayBluePot" : "QuayClayPot",p,works);
                // Low golden flowers between a violet spike and a taller
                // green pot. The outer roots sit .131 m from the axis on
                // the .154 m soil cap, which rises .260 m above the seat.
                if(j==1)
                    plants.AddStand("GardenBedGold",Matrix4x4.TRS(p+Up(.256f),
                        Quaternion.Euler(0,north ? 43 : 157,0),P(.28f,.416f,.28f)));
                else Flower(plants,p+Up(.256f),j+4,.36f+.091f*j);
            }
            Batch(transform,"Garden gate | exchange",plants,leaves);
        }

        // FS-W01. A collector drum on a low fork dolly. The loading handle,
        // fingers and lever ends use one axle datum, clear of the live rail.
        static void LoadingBay(ValleyMesh m,float bay,int s,bool north)
        {
            Vector3 V(float x,float y,float z)=>P(s*(bay+x),Street+y,1.748f+z);
            m.AddPlacement((parent,material)=>RidgeCart.Handcart(parent,material,null,V(0,0,0),
                s<0 ? 180 : 0,-s*Mathf.PI*.5f));
            // The checker stands beyond the fork tips with a clear line
            // to the brakes. Both feet stay on the broad paving strip.
            Vector3 check=V(north ? 2.87f : 2.993f,0,.287f);
            m.AddPlacement((parent,material)=>PlaceResident(parent,material,check,false,true,s*1.792f,null,true));
        }

        // CU-W01 tending a planter, FS-W01 drum handling and CW-W01 parcel
        // traffic. Feet and handles are always expressed in the same batch.
        // CU-N01. This whole group belongs to the observed, commissioned
        // landing, including its pause and retirement. The aisle through the
        // portal stays open. The waiting bays face one another between the
        // glazed sill at −2.97 m and the bench fronts at −4.39 m.
        internal static void LandingShift(ValleyMesh shift)
        {
            const float floor=(RidgeCoast.BankHeight-RidgeCoast.Water)*.001f+.012f;
            shift.AddPlacement((crew,material)=>
            {
                // This direct child carries only the commissioned dock shift.
                // Move its stations with the deck, but leave a rigid frame
                // for the two-bone solve and each resident's own dimensions.
                var deck=crew.parent.localScale;
                crew.localScale=RidgeKit.BeforeFit(Vector3.one,deck);
                void Clerk(float x,float z,bool reading,float yaw)
                {
                    var feet=P(x,floor,z);
                    PlaceResident(crew,material,feet,true,reading,yaw,null,dockStation:Vector3.Scale(feet,deck));
                }
                Clerk(-3.83f,-1.65f,false,1.15f);
                Clerk(3.83f,-1.65f,true,-1.32f);
                Clerk(-5.26f,-3.76f,true,1.56f);
                Clerk(-6.75f,-3.77f,false,-1.56f);
                Clerk(6.58f,-3.74f,false,.25f);
            });
        }

        internal static void Attendant(ValleyMesh m,Vector3 root,bool east,bool reading,float yaw)
            => Resident(m,root,east,reading,yaw,null);

        internal static void Resident(ValleyMesh m,Vector3 root,bool east,bool reading,float yaw,Vector3? grip,
                                      bool? giver=null,float gripScale=1)
            => m.AddPlacement((parent,material)=>PlaceResident(parent,material,root,east,reading,yaw,grip,
                giver:giver,gripScale:gripScale));

        internal static void Passenger(ValleyMesh m,Vector3 root,float yaw)
            => m.AddPlacement((parent,material)=>PlaceResident(parent,null,root,true,false,yaw,null));

        static Transform Joint(Transform[] bones,string name)
        {
            foreach(var b in bones) if(b.name==name) return b;
            throw new System.InvalidOperationException("Missing citizen joint "+name);
        }

        enum Palm { Holding, Hanging, Raised }

        // The bind pose closes every finger around a 30 mm crossbar.
        // Uncurl a free hand around that same transverse axis before
        // turning its palm in. Keep a little more bend in the outer digits.
        static Quaternion FreeHand(Transform wrist,Transform actor,bool left,Palm pose)
        {
            if(pose==Palm.Holding) return Quaternion.identity;
            string suffix=left ? "_l" : "_r";
            Vector3 across=actor.right;
            void Open(Transform joint,float degrees) =>
                joint.rotation=Quaternion.AngleAxis(-degrees,across)*joint.rotation;
            void Finger(string digit,float baseAngle,float middle,float tip)
            {
                var root=wrist.Find(digit+"_01"+suffix);
                var hinge=root.Find(digit+"_02"+suffix);
                Open(root,baseAngle);
                Open(hinge,middle);
                Open(hinge.Find(digit+"_03"+suffix),tip);
            }
            Finger("index",39,38,22);
            Finger("middle",37,35,20);
            Finger("ring",33,31,18);
            Finger("pinky",29,26,15);
            Finger("thumb",17,11,8);
            float inward=(left ? -1 : 1)*(pose==Palm.Raised ? 17 : 46);
            var turn=Quaternion.AngleAxis(inward,actor.up);
            wrist.rotation=turn*wrist.rotation;
            return turn;
        }

        // The docket turns about the line through both wrists. The forearms
        // and feet can stay planted while the bar and both hands turn as one.
        // Store the axes in parent space so an entire lift or vessel can move.
        readonly List<Reader> readers=new();
        readonly struct Reader
        {
            readonly Transform docket,left,right;
            readonly Vector3 pivot,offset,axis,leftAxis,rightAxis;
            readonly Quaternion page,leftHand,rightHand;
            readonly float phase;

            internal Reader(Transform docket,Transform left,Transform right,float phase)
            {
                this.docket=docket;
                this.left=left;
                this.right=right;
                this.phase=phase;
                var line=(right.position-left.position).normalized;
                pivot=docket.parent.InverseTransformPoint(left.position);
                offset=docket.localPosition-pivot;
                axis=docket.parent.InverseTransformDirection(line);
                leftAxis=left.parent.InverseTransformDirection(line);
                rightAxis=right.parent.InverseTransformDirection(line);
                page=docket.localRotation;
                leftHand=left.localRotation;
                rightHand=right.localRotation;
            }

            internal void Present(float seconds)
            {
                float angle=6*Mathf.SmoothStep(-1,1,.5f+.58f*Mathf.Sin(seconds*.77f+phase));
                var tilt=Quaternion.AngleAxis(angle,axis);
                docket.SetLocalPositionAndRotation(pivot+tilt*offset,tilt*page);
                left.localRotation=Quaternion.AngleAxis(angle,leftAxis)*leftHand;
                right.localRotation=Quaternion.AngleAxis(angle,rightAxis)*rightHand;
            }
        }

        // Imported generic rigs preserve the hand curl and the relative
        // orientations at the bar. Set shoulder, elbow and wrist rotations
        // once, leaving skinning, normals and parent motion to Unity.
        readonly struct Contact
        {
            readonly Transform upper,lower,wrist,handle;
            internal Transform Wrist => wrist;
            readonly Vector3 wristPoint,goal,pole;
            readonly Quaternion orientation;
            readonly float arm,forearm,fold;

            internal Contact(Transform[] bones,Transform actor,bool left,Vector3 target,float tilt,float reserve)
            {
                string suffix=left ? "_l" : "_r";
                upper=Joint(bones,"upperarm"+suffix);
                lower=Joint(bones,"lowerarm"+suffix);
                wrist=Joint(bones,"hand"+suffix);
                handle=Joint(bones,left ? "GripL" : "GripR");
                goal=target;
                fold=reserve;
                var pitch=Quaternion.AngleAxis(tilt,actor.right);
                orientation=pitch*wrist.rotation;
                wristPoint=goal+pitch*(wrist.position-handle.position);
                arm=Vector3.Distance(upper.position,lower.position);
                forearm=Vector3.Distance(lower.position,wrist.position);
                float sign=Mathf.Sign(actor.InverseTransformPoint(handle.position).x);
                pole=actor.TransformDirection(P((fold>.02f ? .4f : .29f)*sign,-.94f,-1));
            }

            internal bool Reaches => (wristPoint-upper.position).magnitude<=arm+forearm-fold;

            internal void Set()
            {
                var delta=wristPoint-upper.position;
                float reach=Mathf.Clamp(delta.magnitude,Mathf.Abs(arm-forearm)+.0001f,arm+forearm-.0001f);
                float along=(arm*arm-forearm*forearm+reach*reach)/(2*reach);
                Vector3 bend=Vector3.ProjectOnPlane(pole,delta).normalized;
                Vector3 elbow=along*delta.normalized+Mathf.Sqrt(Mathf.Max(0,arm*arm-along*along))*bend;
                upper.rotation=Quaternion.FromToRotation(lower.position-upper.position,elbow)*upper.rotation;
                lower.rotation=Quaternion.FromToRotation(wrist.position-lower.position,wristPoint-lower.position)*lower.rotation;
                wrist.rotation=orientation;
            }

            internal Vector3 Pose(Transform actor,bool left,Palm palm)
            {
                // A resting palm turns about the intended wrist. Occupied
                // hands keep the original bar, docket or parcel target.
                var turn=FreeHand(wrist,actor,left,palm);
                return actor.InverseTransformPoint(palm==Palm.Holding ? goal : wristPoint+turn*(goal-wristPoint));
            }

            internal void Check(Transform actor,Vector3 localGoal,Palm palm,bool working,bool reading,bool dock)
            {
                var expected=actor.TransformPoint(localGoal);
                float error=Vector3.Distance(handle.position,expected);
                bool failed=error>.003f;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                if(!failed && !dock)return;
#else
                if(!failed)return;
#endif
                string mode=working?"bar":reading?"docket":palm==Palm.Holding?"bag":palm==Palm.Raised?"raised":"hanging";
                string detail=$"actor={actor.name} parent={actor.parent.name} mode={mode} feet={actor.position:F4} hand={handle.name} "+
                    $"goal={expected:F5} actual={handle.position:F5} final_mm={error*1000:F5}";
                if(failed)Debug.LogWarning($"Ridge citizen {handle.name} grip error {error:F4} m {detail}");
                else Debug.Log("Ridge citizen dock "+detail);
            }
        }

        // The two-bone solver rotates joints in an unwarped frame. Bring
        // external handles into that frame before solving, then resize the
        // completed skin, wrists, sockets and any carried prop together.
        internal static void PlaceResident(Transform parent,Material? surface,Vector3 feet,bool east,bool reading,float yaw,
                                  Vector3? grip,bool inspector=false,bool? giver=null,bool animate=true,float gripScale=1,
                                  Vector3? dockStation=null)
        {
            // Keep the authored station as the key for clothing, stature and pose.
            int n=Mathf.Abs(Mathf.RoundToInt(161*feet.x+73*feet.z+195*yaw));
            // At a straight counter the feet and the bar share X. Use the
            // assigned end of that counter to choose the handing-over pose.
            bool giving=grip.HasValue && east && (giver ?? (grip.Value.x-feet.x)*feet.x>0);
            bool harbor=grip.HasValue ? giving || (!east && grip.Value.y-feet.y<1.08f)
                : inspector || (reading ? (east || (n/5)%3!=0) : (n/7)%3==0);
            string key=(harbor ? "Harbor" : "Freight")+(east ? "East" : "West");
            var fit=RidgeKit.Factor(key);
            var prefab=RidgeKit.RequirePrefab(key);
            var actor=Instantiate(prefab,parent,false).transform;
            actor.name=key;
            actor.localPosition=dockStation??feet;
            actor.localRotation=grip.HasValue
                ? Quaternion.LookRotation(Vector3.ProjectOnPlane(grip.Value-feet,Vector3.up))
                : Quaternion.Euler(0,-yaw*Mathf.Rad2Deg,0);
            if(!grip.HasValue) actor.localScale=Vector3.one*(.966f+.011f*(n%7));
            var bones=actor.GetComponentsInChildren<Transform>(true);
            foreach(var b in bones) b.gameObject.layer=8;

            // A rider-only car has no surface batch. Keep its aisle open.
            bool cargo=!grip.HasValue && !reading && surface && (n/11)%4==1;
            bool showing=reading && !inspector && (n/9)%3==1;
            bool working=grip.HasValue;
            int hand=(n&1)==0 ? -1 : 1;
            Vector3 centre=grip.HasValue ? RidgeKit.BeforeFit(actor.InverseTransformPoint(parent.TransformPoint(grip.Value)),fit)
                : inspector ? P(-.049f,1.207f,.384f)
                : showing ? P(hand*.057f,1.19f,.472f)
                : reading ? P(hand*.033f,1.059f+.022f*(n%5),.313f+.024f*((n/5)%4))
                : P(hand*.347f,.877f,.079f+.039f*(n%3));
            // Opening the lead boot and turning the shoulders creates
            // different stances without tilting either sole off the paving.
            float turn=working ? (giving ? -6 : east ? 5 : 3) : (inspector ? 8 : hand*(3+n%10));
            foreach(string footName in new[]{"foot_l","foot_r"})
            {
                var foot=Joint(bones,footName);
                Vector3 step=actor.InverseTransformPoint(foot.position);
                float spread=step.z>0 ? 4 : working ? 11 : 6+n%8;
                foot.rotation=Quaternion.AngleAxis(spread*Mathf.Sign(step.x),actor.up)*foot.rotation;
            }
            Contact Arm(bool left,out Palm palm)
            {
                palm=Palm.Holding;
                var socket=Joint(bones,left ? "GripL" : "GripR");
                float side=Mathf.Sign(actor.InverseTransformPoint(socket.position).x);
                Vector3 point;
                float pitch;
                if(grip.HasValue || reading)
                {
                    float half=reading ? .154f : (east ? .102f : .203f)*gripScale/fit.x;
                    point=centre+Vector3.right*(side*half);
                    // Roll around the real transverse bar, never about the
                    // wrist alone. The carrier and recipient brace differently.
                    pitch=reading ? (showing ? -7 : -4) : east ? (giving ? 7 : -3) : 12;
                }
                else
                {
                    bool carry=cargo && side==hand;
                    bool resting=!cargo && side==hand && n%3!=0;
                    if(!carry) palm=resting ? Palm.Raised : Palm.Hanging;
                    // The two fitted sleeves have different resting reach.
                    // Keep some bend and trail the rear wrist beside the
                    // seam instead of pulling it behind the hip.
                    bool leading=side==hand;
                    float hang=harbor ? (leading ? .890f : .902f) : .961f;
                    point=carry ? centre : resting ? P(side*.179f,1.013f+.024f*(n%4),.19f)
                        : P(side*(.249f+.01f*(n%4)),hang+.005f*(n%5),leading ? .135f : .060f);
                    pitch=resting ? 18 : carry ? 56 : 68;
                }
                // Leave room to bend under load instead of locking an elbow.
                float fold=working ? (east ? .021f : .041f) : .006f;
                return new Contact(bones,actor,left,actor.TransformPoint(point),pitch,fold);
            }
            var a=Arm(true,out var leftPalm);
            var bArm=Arm(false,out var rightPalm);
            Transform waist=Joint(bones,"spine_01");
            Quaternion upright=Quaternion.AngleAxis(turn,actor.up)*waist.rotation;
            // Both rest poses include an 8–10 degree work lean.
            float lean=working ? (east ? (giving ? 3 : 0) : 6) : reading ? (showing ? -6 : -3) : -8;
            // Reach by shifting weight above the waist. Keep both soles at
            // the authored deck elevation even on the running lift.
            for(;lean<=28;lean+=1)
            {
                waist.rotation=Quaternion.AngleAxis(lean,actor.right)*upright;
                if(a.Reaches && bArm.Reaches) break;
            }
            a.Set();
            bArm.Set();
            var leftGoal=a.Pose(actor,true,leftPalm);
            var rightGoal=bArm.Pose(actor,false,rightPalm);
            var load=surface && (reading || cargo)
                ? RidgeKit.Place(actor,reading ? "QuayDocket" : "QuayBag",centre,surface) : null;

            Transform head=Joint(bones,"head");
            float nod=reading ? (showing ? -1 : 19) : working ? (giving ? -5 : east ? 10 : 7) : -4;
            float glance=reading ? (inspector ? -8 : hand*6) : working ? 0 : hand*(9+n%12);
            head.rotation=Quaternion.AngleAxis(nod-Mathf.Max(0,lean)*.73f,actor.right)
                *Quaternion.AngleAxis(glance-turn,actor.up)*head.rotation;
            if(animate)
            {
                var site=parent.GetComponentInParent<RidgeWaterfront>();
                if(!site) site=parent.gameObject.AddComponent<RidgeWaterfront>();
                float phase=.29f*(n%79);
                if(reading && load!=null)
                    site.readers.Add(new Reader(load,a.Wrist,bArm.Wrist,phase));
                site.looks.Add((head,head.localRotation,head.parent.InverseTransformDirection(actor.up),
                    head.parent.InverseTransformDirection(actor.right),phase,reading ? 2 : grip.HasValue ? 4 : 11));
            }
            actor.localScale=Vector3.Scale(actor.localScale,fit);
            a.Check(actor,leftGoal,leftPalm,working,reading,dockStation.HasValue);
            bArm.Check(actor,rightGoal,rightPalm,working,reading,dockStation.HasValue);
        }

    }
}
