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
        RidgePlanting stands = null!;
        RidgeSceneClock? clock;
        Material works = null!, leaves = null!, glazing = null!;

        // Rejoin the field clock on reveal and leave it on concealment.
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
        // either selectable approach. The fittings and lights follow the root.
        readonly List<(Transform Root,int Side,bool North)> landingRoots=new();
        readonly List<(ValleyMesh Plants,Transform Root,Material Material)> planters=new();
        RidgeMap? landingSurvey;
        private const float LandingClearance=3;
        RidgeMap? strandMap;
        RidgePlanting? strand;
        internal int StemRevision=>strand?.StemRevision ?? 0;
        internal void FormerStems(RidgeMap report,Rect area,System.Action<Vector3,float> take) =>
            strand?.FormerStems(report,false,area,take);
        List<Rect> clearings=new(), visible=new();
        readonly List<RidgePlanting.ServiceLane> services=new();

        // The paired roots and their service gaps include the viewer's
        // disclosed working faces. The public fingerprint cannot key them.
        void BindStrand(RidgeMap map,DuelView? view)
        {
            if (!ValleyScene.SameSurvey(strandMap,map))
            {
                var ground=map.DepositGround();
                var planted=new RidgePlanting(leaves,gameObject.layer);
                planted.Add(ValleyTerrain.Strand(ground,ground.Coast),transform);
                clearings.Clear();
                services.Clear();
                strandMap=ground;
                strand=planted;
            }
            if (strand!=null) ObserveStrand(map,view,strand);
        }

        internal void ObserveStrand(RidgeMap map,DuelView? view,RidgePlanting field)
        {
            // The strand can outlive both an observer and their clearings.
            // Empty dock footprints do not establish an unchanged forest.
            field.ObserveCuts(view?.Layout);
            var coast=map.Coast;
            visible.Clear();
            int count=0;
            bool changed=false;
            void Reserve((int L,int T,int R,int B) box)
            {
                var a=RidgeField.World(box.L,box.B,map.Station);
                var b=RidgeField.World(box.R,box.T,map.Station);
                float r=ValleyTerrain.ReturnCrown;
                visible.Add(Rect.MinMaxRect(a.x-r,a.z-r,b.x+r,b.z+r));
            }
            if (view!=null)
            foreach (var unit in view.Units)
            {
                if (unit.Health<=0) continue;
                if (unit.Kind==Hull.Dock)
                {
                    // An observed hull reserves its own space. Only the
                    // installed loading surface also clears the dry edge.
                    if (ValleyScene.InstalledApron(view,unit,out var installed))
                    {
                        Reserve(installed.DockBounds);
                        Reserve(RidgeFootingCuts.FirmBounds(installed));
                        if (count>=services.Count)
                        {
                            services.Add(new RidgePlanting.ServiceLane(view.Layout,installed));
                            changed=true;
                        }
                        else if (!services[count].Matches(view.Layout,installed))
                        {
                            services[count]=new RidgePlanting.ServiceLane(view.Layout,installed);
                            changed=true;
                        }
                        count++;
                    }
                    else if (coast.TryDock(unit.X,unit.Y,out var dock,
                        heading:unit.Heading)) Reserve(dock.DockBounds);
                }
                else if (unit.Kind==Hull.Ferry)
                {
                    if (RidgeFleet.TryRamp(map,unit.X,unit.Y,out var beach))
                        Reserve(beach.Bounds(-2*beach.Step,0,beach.Pier.SlipHalf));
                }
                else if (!RidgeStats.Mobile(unit.Kind))
                {
                    var lot=new RidgeSite(unit);
                    if (lot.Y-lot.HalfY>coast.ShelfTop+ValleyTerrain.ReturnCrown*1000 &&
                        Mathf.Abs(lot.X-RidgeLayout.OriginX)+lot.HalfX<coast.SideStart-ValleyTerrain.ReturnCrown*1000)
                        continue;
                    Reserve((lot.X-lot.HalfX,lot.Y-lot.HalfY,lot.X+lot.HalfX,lot.Y+lot.HalfY));
                }
            }
            if (count<services.Count)
            {
                services.RemoveRange(count,services.Count-count);
                changed=true;
            }
            if (!changed && visible.Count==clearings.Count)
            {
                int i=0;
                while (i<visible.Count && visible[i]==clearings[i]) i++;
                if (i==visible.Count) return;
            }
            field.ClearGround(visible,all:true,lanes:services);
            (clearings,visible)=(visible,clearings);
        }

        internal void BindBanks(RidgeMap map,DuelView? view)
        {
            BindStrand(map,view);
            var survey=map.Survey;
            if(ReferenceEquals(landingSurvey,survey))return;
            landingSurvey=survey;
            // Decorative quays stop at the actual lower channel. Avoid every
            // surveyed approach, including the unused field envelopes, so
            // the visible set never gives away a private construction order.
            float south=(survey.MainY-survey.Bottom)*.001f+LandingClearance;
            float north=RiverBanks.SurveyJoin-LandingClearance;
            var placed=new List<(int Side,float Z)>();
            foreach(var item in landingRoots)
            {
                item.Root.gameObject.SetActive(false);
                if(survey.SouthOutletHalf==0)continue;
                int side=item.Side;
                float sign=item.North ? -1 : 1;
                for(float z=item.North ? north : south; z>=south && z<=north; z+=sign*LandingClearance)
                {
                    bool occupied=false;
                    foreach(var other in placed)
                        if(other.Side==side && Mathf.Abs(other.Z-z)<2*LandingClearance) occupied=true;
                    if(occupied)continue;
                    float toe=ValleyTerrain.RiverToe(side,z,survey);
                    float water=RiverBanks.Lip(side,z,survey);
                    // Outermost deck projects 7.59 m from the top step.
                    if(side*(toe-water)>=7.59f || side*toe<7.59f)continue;
                    int y=survey.MainY-Mathf.RoundToInt(z*1000);
                    int x=RidgeLayout.OriginX+Mathf.RoundToInt((toe+side*(14.53f-12.06f))*1000);
                    if(!survey.Contains(x,y) || survey.RiverWet(x,y))continue;
                    for(int i=0;i<survey.SpanCount;i++)
                    {
                        var band=survey.BridgeBand(i);
                        int margin=survey.FullHalfWidth(i)+(int)(LandingClearance*1000);
                        if(y+margin<band.Min || y-margin>band.Max ||
                            x+margin+11000<survey.Spans[i].X || x-margin-11000>survey.Spans[i].TX) continue;
                        occupied=true;
                        break;
                    }
                    if(occupied)continue;
                    item.Root.localPosition=P(toe-side*12.06f,survey.Grade(x,y)*.001f,z);
                    item.Root.gameObject.SetActive(true);
                    placed.Add((side,z));
                    break;
                }
            }
            // Planting caches world poses. Rebind only the two terraced
            // gardens when the landing roots change, never on a POV switch.
            stands=new RidgePlanting(leaves,gameObject.layer);
            foreach(var item in planters)
                if(item.Root.parent.gameObject.activeSelf)stands.Add(item.Plants,item.Root,item.Material);
        }

        internal void DrawBanks(RidgePlanting.Submissions plants,RidgeShroud.Ground masked)
        {
            plants.Add(stands);
            strand?.RootSurvey(masked);
            plants.AddGround(strand);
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
            pier.gameObject.SetActive(false);
            landingRoots.Add((pier,side,north));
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

            if(east) GardenGate(walk,rest,s,north);
            else LoadingBay(walk,rest,s);
            Batch(transform,"Promenade | docking shoes",walk,works);
        }

        // Keep the potted stock on the promenade beside the garden seat.
        void GardenGate(ValleyMesh m,float bay,int s,bool north)
        {
            var plants=new ValleyMesh();
            Vector3 V(float x,float y,float z)=>P(s*(bay+x),Street+y,z);
            // Both QuayLiftPot meshes have their base 174 mm below the origin.
            Vector3 pot=V(.875f,.174f,1.805f);
            RidgeKit.Place(transform,"QuayLiftPot",pot,works);
            for(int i=-1;i<=1;i++)
                Flower(plants,pot+P(.072f*i,.107f,.026f*i),17+i,north ? .319f-.08f*i : .28f+.06f*i);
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

        static void LoadingBay(ValleyMesh m,float bay,int side)
        {
            var point=P(side*bay,Street,1.748f);
            m.AddPlacement((parent,material)=>RidgeCart.Handcart(parent,material,point,side<0 ? 180 : 0));
        }
    }
}
