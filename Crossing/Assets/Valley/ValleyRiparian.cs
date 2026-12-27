#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    internal static partial class ValleyTerrain
    {
        internal const float ReturnCrown = 3.69f;
        // Strand herbs and saplings use the same root bed, in survey mm.
        private const int RiparianSink = 44;
        private const int ReturnSink = 290;
        private const int GroveApron=750; // Public verge exclusion beyond each body, mm.

        private static int Dune(RidgeCoast coast,int apron)
        {
            int dune=coast.ShelfTop-RidgeCoast.Slope;
            foreach (var seam in coast.Seams) dune=Mathf.Min(dune,seam.Y-apron);
            return dune;
        }

        // The level bights and the sculpted capes both have an open strand.
        // Keep the original relief pilot's planted shelf as surveyed.
        internal static bool LevelBight(RidgeMap map) => !map.Relief && BankSurface(map);
        internal static bool StrandWoods(RidgeMap map) => map.Capes || LevelBight(map);

        // Only woods within one side slope of the windward return,
        // with at least a full service depth of bare ground before the
        // existing beach growth. Two lot lengths is the maximum sheltered
        // fetch. Only low headland growth can use a shorter shelf.
        // Keep the public footprint after felling and the full service
        // depth for route discovery, woodlot dressing and taller stands.
        internal static int WindwardReach(RidgeMap map,(int X,int Y,int Width,int Depth) lot,
            bool includeShort=false)
        {
            if (!StrandWoods(map) || map.Coast is not { } coast || lot.Y+lot.Depth>=coast.ShelfTop) return 0;
            int radius=Mathf.Abs(lot.X-RidgeLayout.OriginX)+lot.Width;
            if (radius>=coast.SideStart || coast.SideStart-radius>coast.SideEnd-coast.SideStart) return 0;
            int apron=RidgePier.For(map.WorldScale,map.Scale).ServiceDistance+Mathf.CeilToInt(1000*StrandRadius);
            int gap=lot.Y-lot.Depth-Dune(coast,apron);
            int minimum=includeShort && map.Headlands ? 0 : Mathf.Max(apron,2*lot.Depth);
            return gap>minimum && gap<=4*lot.Depth ? gap : 0;
        }

        internal static Vector3 StandUp(RidgeMap map,int x,int y,int r)
        {
            return new Vector3(map.Grade(x-r,y)-map.Grade(x+r,y),2*r,
                map.Grade(x,y+r)-map.Grade(x,y-r)).normalized;
        }

        // Read the public catchment once at the seed source. Use actual
        // channel and sea water rather than assuming a straight bank.
        // Converging slopes hold more moisture than an exposed shoulder.
        internal static (float Wet,float Exposure,Vector2 Down) WoodClimate(RidgeMap map,int bank,int x,int y)
        {
            const int sample=RidgeMap.ReliefPitch;
            int left=map.Grade(x-sample,y),right=map.Grade(x+sample,y);
            int near=map.Grade(x,y+sample),far=map.Grade(x,y-sample);
            var down=new Vector2(left-right,near-far)/(2*sample);
            float bowl=(left+right+near+far-4*map.Grade(x,y))/(float)sample;
            float slope=Mathf.Clamp01(3*down.magnitude);
            float shore=0;
            bool Water(int u,int v)=>map.RiverWet(u,v) || map.Coast!.Wet(u,v);
            for (int r=sample;r<=RidgeCoast.Slope;r*=2)
                if (Water(x-r,y) || Water(x+r,y) || Water(x,y-r) || Water(x,y+r))
                {
                    shore=1-.75f*r/RidgeCoast.Slope;
                    break;
                }
            float hollow=Hollow(map.Dress(bank),(x-RidgeLayout.OriginX)*.001f,(map.MainY-y)*.001f);
            float wet=Mathf.Clamp01(hollow+.37f*shore+.63f*bowl-.19f*slope);
            return (wet,Mathf.Clamp01(slope+.47f*shore-bowl),down);
        }

        // These woodland margins belong to the public verge, outside the
        // whole harvestable stand. Use the field's existing occupation,
        // road and service masks, with no access to the selected start.
        // A changed crop patch replaces its rows, never these wild beds.
        private static void Mantle(RidgeMap map,int bank,ValleyMesh leaves,FieldPlan plan,
            System.Func<int,int,bool> inland,System.Func<int,int,float> road,
            Vector2[] bays,float bayWidth,float bayDepth)
        {
            int climate=map.Dress(bank);
            void Skirt(int x,int y,float width,float depth,bool approach)
            {
                var (wet,exposure,down)=WoodClimate(map,bank,x,y);
                var draw=new System.Random(unchecked(climate+x*307+y*151));
                float Pick(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
                float bearing=down.sqrMagnitude>.0001f ? Mathf.Atan2(down.y,down.x) : Pick(-Mathf.PI,Mathf.PI);
                float shade=Mathf.Clamp01(.31f+.72f*wet-.28f*exposure);
                // Wider stands need a broken mantle on both the downhill
                // toe and the upper face. Narrow joined lobes share theirs.
                int arms=approach || Mathf.Min(width,depth)>HoldingPitch ? 4 : 2;
                for (int arm=0;arm<arms;arm++)
                {
                    // The toe of a hollow carries the deepest patch.
                    // Smaller offshoots spill around its exposed side.
                    float start=bearing+arm*2.399963f+Pick(-.47f,.47f);
                    float arc=Pick(.37f,.8f)/(1+.45f*arm);
                    float reach=Pick(1.5f,6.7f)*(1.2f-.43f*exposure);
                    int beds=1+Mathf.CeilToInt(arc*(width+depth)*.00045f);
                    for (int i=0;i<beds;i++)
                    {
                        float t=2*(i+Pick(.11f,.89f))/beds-1;
                        float angle=start+arc*t;
                        float dx=Mathf.Cos(angle),dz=Mathf.Sin(angle);
                        float u=dx/width,v=dz/depth;
                        float edge=approach ? 1/Mathf.Sqrt(u*u+v*v) : 1/Mathf.Max(Mathf.Abs(u),Mathf.Abs(v));
                        float r=edge+GroveApron+1000*reach*(t*t+Pick(.07f,.47f));
                        int px=x+Mathf.RoundToInt(dx*r),py=y-Mathf.RoundToInt(dz*r);
                        Copse(map,px,py,shade*(1-.51f*t*t),false,Plant);
                    }
                }
            }
            for (int i=0;i<map.GroveCount;i++)
            foreach (var body in map.GroveBodies(bank,i))
            {
                if (body.Y-body.Depth<map.ShelfTop ||
                    Mathf.Abs(body.X-RidgeLayout.OriginX)>map.LandMargin) continue;
                Skirt(body.X,body.Y,body.Width,body.Depth,false);
            }
            foreach (var bay in bays)
                Skirt(RidgeLayout.OriginX+Mathf.RoundToInt(bay.x*1000),
                    map.MainY-Mathf.RoundToInt(bay.y*1000),bayWidth,bayDepth,true);
            RoadShoulders(map,bank,leaves,plan,inland,road);

            void Plant(string key,int x,int y,int yaw,Vector3 size)
            {
                if (!inland(x-RidgeLayout.OriginX,map.MainY-y)) return;
                var root=RidgeField.World(x,y,map.Station);
                plan.Sample(root.x,root.z,out _,out float depth);
                if (depth>DrilledDepth && road(x-RidgeLayout.OriginX,map.MainY-y)-
                    ServiceRoadHalfWidth(map,root.x,root.z)>DrilledDepth) return;
                root.y=(map.Grade(x,y)-RiparianSink)*.001f;
                float wet=Mathf.Clamp01(plan.Growth(root.x,root.z));
                // Flowers occupy the open, drier seam of a colony. Preserve
                // native metres when moving from fine blades to broad fans.
                if (key=="FieldBarley" && wet>.24f && wet<.59f && yaw%2==0)
                {
                    var blade=PlantEnvelope(key,map.Scale);
                    key="NurseryBloom";
                    var flower=PlantEnvelope(key,map.Scale);
                    size=Vector3.Scale(size,new Vector3(blade.Radius/flower.Radius,
                        blade.Rise/flower.Rise,blade.Radius/flower.Radius));
                }
                GroundCover(map,leaves,key,root,x,y,yaw,size*(1+.52f*wet),wet);
            }
        }

        // A separate wild margin follows the worn lane itself. Sample the
        // shared centre-line field once per holding rather than resolving
        // every public route again. Junctions share a bed even where the same
        // path was used by several terminals. Reseeding a crop cannot move it.
        private static void RoadShoulders(RidgeMap map,int bank,ValleyMesh leaves,FieldPlan plan,
            System.Func<int,int,bool> inland,System.Func<int,int,float> road)
        {
            int sign=bank==0 ? -1 : 1,climate=map.Dress(bank);
            const int half=HoldingPitch/2;
            for (int n=RidgeLayout.SouthY-map.Bottom+half;n<map.NorthEnd;n+=HoldingPitch)
            for (int r=RidgeLayout.Neck+half;r<map.LandMargin;r+=HoldingPitch)
            {
                int x=sign*r,z=n-map.Station;
                float centre=road(x,z);
                if (centre<=0 || centre>=8) continue;
                float edge=centre-ServiceRoadHalfWidth(map,x*.001f,z*.001f);
                if (edge<0 || edge>HoldingPitch*.001f) continue;
                // Follow the true bend, not an axis-aligned road reserve.
                // A saddle between crossing lanes has no stable normal.
                var across=new Vector2(road(x+500,z)-road(x-500,z),road(x,z+500)-road(x,z-500));
                if (across.sqrMagnitude<.12f) continue;
                across.Normalize();
                var along=new Vector2(-across.y,across.x);
                var draw=new System.Random(unchecked(climate*1571+x*137+z*307));
                float Pick(float lo,float hi)=>Mathf.Lerp(lo,hi,(float)draw.NextDouble());
                var source=new Vector2(x,z)*.001f+across*(Pick(1.38f,2.13f)-edge)+along*Pick(-1.28f,1.28f);
                float wet=plan.Growth(source.x,source.y);
                float vigor=Smooth(.26f,.77f,.61f*wet+.39f*Hollow(climate,source.x,source.y));
                if (Pick(0,1)>.35f+.59f*vigor) continue;
                float length=Pick(1.75f,3.72f),bow=Pick(.34f,1.78f);
                float bloom=Pick(-.75f,.75f);
                bool flowers=Pick(0,1)<.31f+.46f*vigor;
                int heads=Mathf.CeilToInt(length*(3.2f+4.4f*vigor));
                for (int i=0;i<heads;i++)
                {
                    float t=2*(i+Pick(.07f,.93f))/heads-1;
                    float fan=Pick(-.46f,.93f)+t*t*bow;
                    var p=source+along*(length*t)+across*fan;
                    int u=Mathf.RoundToInt(p.x*1000),v=Mathf.RoundToInt(p.y*1000);
                    if (sign*u<RidgeLayout.Neck || !inland(u,v)) continue;
                    float windward=road(u,v)-ServiceRoadHalfWidth(map,p.x,p.y);
                    if (windward>HoldingPitch*.001f) continue;
                    float growth=Mathf.Clamp01(.29f+.73f*vigor-.51f*t*t+Pick(-.18f,.19f));
                    bool bright=flowers && Mathf.Abs(t-bloom)<.34f && Pick(0,1)<.74f;
                    string key=bright ? "NurseryBloom" : fan>.39f && wet>.43f ? "NurseryGreen" :
                        wet<.39f && fan>.08f ? "FieldBarley" : "StrandSedge";
                    var native=PlantEnvelope(key,map.Scale);
                    float radius=(.24f+.28f*growth)*Pick(.69f,1.12f);
                    float height=(.24f+.42f*growth)*Pick(.7f,1.17f);
                    float width=radius/native.Radius;
                    var size=new Vector3(width,height/native.Rise,width*Pick(.58f,.93f));
                    int wx=RidgeLayout.OriginX+u,wy=map.MainY-v;
                    var root=new Vector3(u,map.Grade(wx,wy)-RiparianSink,v)*.001f;
                    GroundCover(map,leaves,key,root,wx,wy,draw.Next(360),size,growth);
                }
            }
        }

        // The low stratum is passable. Keep the whole tilted spray, across
        // all its LODs and a gust, inside the public verge and below a patrol.
        // Primary field groups and skirts share the same clearance contract.
        private static void GroundCover(RidgeMap map,ValleyMesh leaves,string key,Vector3 root,
            int x,int y,int yaw,Vector3 size,float shelter)
        {
            size=MeadowCrown(key,size,shelter);
            var plant=PlantEnvelope(key,map.Scale);
            float radius=plant.Radius*Mathf.Max(size.x,size.z),rise=plant.Rise*size.y;
            var up=StandUp(map,x,y,Mathf.Max(1,Mathf.RoundToInt(500*radius)));
            float tilt=new Vector2(up.x,up.z).magnitude;
            float fit=Mathf.Min(1,(GroveApron*.001f-RidgePlanting.WindMargin)/(radius+rise*tilt));
            fit=Mathf.Min(fit,MeadowRise/(rise+radius*tilt));
            if (fit*rise<.15f) return;
            var turn=Quaternion.FromToRotation(Vector3.up,up)*Quaternion.Euler(0,yaw,0);
            leaves.AddStand(key,Matrix4x4.TRS(root,turn,size*fit));
        }

        // Reuse the very same mineral exposure as the dry grade. Keep
        // settled gravel on the low shelf and let short growth occupy the
        // seams. Never grow through the main ridge. Fit a tilted spray to
        // its approved ground reserve, then check its final vertical span.
        private static bool FitsOutcrop(RidgeMap map,RidgeCoast coast,string key,int x,int y,int gap,
            ref Vector3 size,ref Vector3? normal)
        {
            if (!ForeshoreSlate(map,coast,x,y,out float slate)) return true;
            if (slate>=CapeSlate || key=="BeachcombOre") return false;
            var envelope=PlantEnvelope(key,map.Scale);
            float radius=envelope.Radius*Mathf.Max(size.x,size.z),top=envelope.Rise*size.y;
            var up=normal ?? StandUp(map,x,y,Mathf.Max(1,Mathf.RoundToInt(500*radius)));
            float slope=new Vector2(up.x,up.z).magnitude;
            float room=gap*.001f-RidgePlanting.WindMargin;
            float gain=Mathf.Min(1,room/(radius+top*slope));
            if (gain<=0 || (top*up.y+radius*slope)*gain>MeadowRise*(1-Smooth(0,CapeSlate,slate)))
                return false;
            size*=gain;
            normal=up;
            return true;
        }

        // The recessed side of a pair of lots catches blades against the
        // projecting shoulder. Drier strips reveal knots of embedded shingle.
        // This is an old woodland bed. Felling, new orders and the current
        // camera never select the sites. The strand owns all live cutouts.
        private static void WoodlandLitter(RidgeMap survey,RidgeCoast coast,int apron,
            System.Action<string,int,int,int,Vector3,Vector2?,bool> plant)
        {
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            for (int i=0;i<survey.GroveCount;i++)
            foreach (var lot in survey.GroveBodies(bank,i))
            {
                int run=WindwardReach(survey,lot,includeShort:true);
                if (run<1000*StrandRadius) continue;
                var (side,seam,first,length)=RidgeGrove.SharedEdge(survey,lot);
                int lip=lot.Y-lot.Depth;
                if (side==0 || lip!=first) continue;
                int climate=survey.Dress(bank);
                var drift=new System.Random(unchecked(climate*119+seam*67+side*length));
                float Draw(float low,float high)=>Mathf.Lerp(low,high,(float)drift.NextDouble());
                float width=lot.Width*.002f;
                float fetch=Mathf.Min(run,lot.Depth)*.001f;
                // A staggered pair joins the inside corner. Tail groups
                // spread along the lip and become sparser in open ground.
                int fans=Mathf.CeilToInt((width+fetch)/StrandRadius);
                for (int j=0;j<fans;j++)
                {
                    float across=j<2 ? Draw(.48f,1.01f) : Draw(.06f,.96f)*width;
                    float land=j<2 ? (.64f+j)*Draw(.91f,1.16f) : Draw(.37f,fetch);
                    int x=seam+side*Mathf.RoundToInt(1000*across);
                    int y=lip-Mathf.RoundToInt(1000*land);
                    var foot=RidgeField.World(x,y,survey.Station);
                    float wet=Mathf.Clamp01(Hollow(climate,foot.x,foot.z));
                    float shade=1-Mathf.SmoothStep(0,1,land/fetch);
                    int dx=survey.Grade(x-400,y)-survey.Grade(x+400,y);
                    int dz=survey.Grade(x,y+400)-survey.Grade(x,y-400);
                    // Sweep across an incline. On the settled shelf let
                    // each fan turn independently with the recessed edge.
                    float turn=Mathf.Atan2(dx,-dz)+Draw(-.7f,.7f);
                    if (Mathf.Abs(dx)+Mathf.Abs(dz)<20) turn=Draw(-Mathf.PI,Mathf.PI);
                    var axis=new Vector2(Mathf.Cos(turn),Mathf.Sin(turn));
                    var off=new Vector2(-axis.y,axis.x);
                    float span=Draw(.51f,1.37f)*(.65f+.54f*shade);
                    float spread=Draw(.16f,.47f);
                    int count=Mathf.CeilToInt((1.6f+shade)*span*6);
                    for (int k=0;k<count;k++)
                    {
                        float t=Draw(-1,1),mass=1-t*t;
                        var shift=axis*(t*span)+off*((Draw(-1,1)+side*.68f*mass)*spread);
                        int u=x+Mathf.RoundToInt(1000*shift.x);
                        int v=y+Mathf.RoundToInt(1000*shift.y);
                        if (!coast.Dry(u,v,apron,apron)) continue;
                        bool stone=Draw(0,1)>.28f+.32f*wet+.19f*shade;
                        float radius=stone ? Draw(.107f,.19f) : Draw(.52f,1.02f);
                        // At all native levels the highest detached foot
                        // starts below 0.387 local Y. Keep more shingle
                        // embedded on a curved slope than on settled flats.
                        float rise=stone ? (coast.Grade(u,v)==RidgeCoast.BankHeight
                            ? Draw(.103f,.107f) : Draw(.089f,.096f)) : Draw(.106f,.174f);
                        float slim=Draw(.37f,.82f);
                        var size=new Vector3(radius,rise,radius*slim);
                        int yaw=Mathf.RoundToInt(-Mathf.Rad2Deg*turn+Draw(-58,58));
                        plant(stone ? "BeachcombOre" : "StrandSedge",u,v,yaw,size,null,false);
                    }
                }
            }
        }

        // The crest and the standing wood share a ground flora. Fit
        // dimensions in metres to the authored native levels: one unit of
        // fern is twice as wide as a sedge. A broken clonal run changes
        // habit down the slope, without repeating a single rosette at
        // matching intervals. Only the woodlot can support woody regrowth.
        internal static void Copse(RidgeMap map,int x,int y,float shelter,bool woody,
            System.Action<string,int,int,int,Vector3> place)
        {
            int climate=map.Dress(x<RidgeLayout.OriginX ? 0 : 1);
            var seed=new System.Random(unchecked(x*127+y*319+climate));
            float Draw(float lo,float hi)=>Mathf.Lerp(lo,hi,(float)seed.NextDouble());
            float moss=Mathf.Clamp01(Hollow(climate,(x-RidgeLayout.OriginX)*.001f,(map.MainY-y)*.001f));
            var tilt=StandUp(map,x,y,RidgeMap.ReliefPitch/2);
            float turn=Mathf.Atan2(-tilt.x,tilt.z);
            if (tilt.y>.997f) turn=Draw(-Mathf.PI,Mathf.PI);
            float angle=turn+Draw(-.64f,.64f)+(seed.Next(2)==0 ? 0 : Mathf.PI);
            var axis=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
            var cross=new Vector2(-axis.y,axis.x);
            float bend=Draw(-.83f,.69f),reach=Draw(1.41f,2.63f),width=Draw(.44f,1.09f);
            float wet=Mathf.Clamp01(.51f*moss+.49f*shelter);
            bool brush=woody && Draw(.12f,.77f)<wet;
            bool open=Draw(.21f,.97f)>wet;
            float drift=Draw(-.5f,.5f);
            int stems=brush ? seed.Next(2,5) : 0;
            int shoots=Mathf.CeilToInt((4+3*wet)*reach*width)+5;
            for (int i=-stems;i<shoots;i++)
            {
                bool tree=i<0;
                float t=tree ? (i+Draw(.1f,.9f))/stems+.64f : 2*(i+Draw(.09f,.91f))/shoots-1;
                float across=Draw(-1,1)*(tree ? .39f : 1-.55f*t*t);
                var p=axis*(reach*t)+cross*(width*across+bend*t*t+drift*t);
                int u=x+Mathf.RoundToInt(p.x*1000),v=y-Mathf.RoundToInt(p.y*1000);
                float vigor=Mathf.Clamp01(.93f-.63f*t*t-.27f*across*across+Draw(-.24f,.17f));
                string key;
                float radius,height;
                if (tree)
                {
                    key=Draw(0,1)<.32f+.53f*wet ? "FirWide" : "LarchWide";
                    height=(.64f+1.51f*vigor)*Draw(.61f,1.13f);
                    radius=height*Draw(.41f,.67f);
                }
                else
                {
                    // Warm narrow blades on the dry shoulder. Low
                    // overlapping fronds in the damp centre, with accents
                    // confined to the sunlit ends of a few runs.
                    float mix=Draw(0,1);
                    bool blades=open ? mix>.28f : mix>.26f+.49f*vigor;
                    key=blades ? (open && mix>.74f ? "FieldBarley" : "StrandSedge") :
                        mix<.09f && open && t>.27f ? "NurseryBloom" : "NurseryGreen";
                    radius=(.19f+.41f*vigor)*Draw(.68f,1.08f);
                    height=(.21f+.43f*vigor)*Draw(.69f,1.19f);
                    if (blades) radius*=.74f;
                    else height*=.78f;
                }
                var native=PlantEnvelope(key,map.Scale);
                float broad=radius/native.Radius;
                var size=new Vector3(broad,height/native.Rise,broad*Draw(.58f,.98f));
                place(key,u,v,seed.Next(360),size);
            }
        }

        // Wind-pruned fir and larch take root between the exposed sheets.
        // The public capes define these pockets, including the approach to
        // an unbuilt shore. Live clearances still belong to ObserveStrand.
        private static void ForelandThickets(RidgeMap map,RidgeCoast coast,int apron,
            System.Action<string,int,int,int,Vector3> low,
            System.Func<string,int,int,int,Vector3,int,bool> leader)
        {
            var roots=new List<(Vector2 Foot,int Gap)>();
            var understory=new List<(string Key,int X,int Y,int Yaw,Vector3 Size,int Gap)>();
            bool Spaced(Vector2 foot,int gap,bool high)
            {
                foreach (var root in roots)
                {
                    float apart=(high ? .45f : .39f)*(gap+root.Gap);
                    if ((foot-root.Foot).sqrMagnitude<apart*apart) return false;
                }
                return true;
            }
            int lip=coast.ShelfTop-RidgeCoast.Slope;
            const int half=RidgeMap.ReliefPitch/2;
            foreach (var peak in coast.OutcropPeaks)
            {
                int climate=map.Dress(peak.X<RidgeLayout.OriginX ? 0 : 1);
                var seed=new System.Random(unchecked(peak.X*139+peak.Y*673+climate*389));
                float Draw(float a,float b)=>Mathf.Lerp(a,b,(float)seed.NextDouble());
                int relief=coast.RockRise(peak.X,peak.Y);
                float shelter=1-Smooth(2*RidgeCoast.DryLength,4*RidgeCoast.DryLength,lip-peak.Y);
                int side=seed.Next(2)==0 ? 1 : -1;
                // Distribute pockets across the saddle as well as the two
                // summits. The broader outer bluff supports a deeper stand.
                // Both sides thin out where the grade dies or the rock shows.
                int reach=Mathf.Min(RidgeCoast.DryLength,2*relief+half);
                bool bluff=coast.SideStart-Mathf.Abs(peak.X-RidgeLayout.OriginX)<RidgeCoast.DockHalf;
                int groups=Mathf.CeilToInt(2*reach/(bluff ? half : 1000*StrandRadius));
                for (int group=0;group<groups;group++)
                {
                    int cx=peak.X+side*Mathf.RoundToInt(relief*Draw(.14f,1.12f));
                    float alongBed=(group+Draw(.06f,.94f))/groups;
                    int cy=peak.Y+Mathf.RoundToInt((2*alongBed-1)*reach);
                    side=-side;
                    var up=StandUp(map,cx,cy,half);
                    var slope=new Vector2(up.x,up.z);
                    var down=slope.sqrMagnitude<.01f ? Vector2.right : slope.normalized;
                    var along=new Vector2(down.y,-down.x);
                    float span=Draw(1.85f,3.65f);
                    float vigor=Draw(.70f,1.15f)*(.69f+.31f*shelter);
                    float bow=Draw(-.9f,.9f),phase=Draw(0,2*Mathf.PI);
                    int shoots=Mathf.CeilToInt(10*span);
                    bool led=false;
                    for (int j=0;j<shoots;j++)
                    {
                        float angle=phase+j*2.399963f+Draw(-.32f,.32f);
                        float r=Mathf.Sqrt((j+Draw(.06f,.94f))/shoots);
                        var p=along*(span*r*Mathf.Cos(angle))+
                            down*(Draw(1.1f,2.15f)*r*Mathf.Sin(angle)+bow*r*r);
                        int x=cx+Mathf.RoundToInt(p.x*1000),y=cy-Mathf.RoundToInt(p.y*1000);
                        float age=vigor*(1-.62f*r*r)*Draw(.81f,1.17f);
                        float tint=Draw(0,1),breadth=Draw(.86f,1.22f),slim=Draw(.72f,1);
                        int yaw=seed.Next(360);
                        if (y>lip || Mathf.Abs(x-RidgeLayout.OriginX)>=coast.SideStart ||
                            !coast.Dry(x,y,apron,apron)) continue;
                        float wet=Mathf.Clamp01(Hollow(climate,(x-RidgeLayout.OriginX)*.001f,
                            (map.MainY-y)*.001f));
                        bool young=j>=12;
                        if (young)
                        {
                            if (coast.RockRise(x,y)<=0 && coast.RockRise(x-half,y)<=0 &&
                                coast.RockRise(x+half,y)<=0) continue;
                            string herb=tint<.47f+.36f*wet ? "NurseryGreen" :
                                tint>.93f ? "NurseryBloom" : "StrandSedge";
                            float wide=(.48f+age)*breadth;
                            float top=(.22f+.72f*age)*(.82f+.34f*wet);
                            low(herb,x,y,yaw,new Vector3(wide,top,wide*slim));
                            // The dense core can lie entirely on bare rock.
                            // Probe the surrounding spray for young trees
                            // on the bluff side draining into the saddle.
                            // Stay off the inner fold and the flat approach.
                            if (!bluff || coast.SideStart-Mathf.Abs(x-RidgeLayout.OriginX)>=RidgeCoast.DockHalf)
                                continue;
                            int step=x<RidgeLayout.OriginX ? half : -half;
                            if (coast.RockRise(x-step,y)<=coast.RockRise(x+step,y)) continue;
                        }
                        if (!ForeshoreSlate(map,coast,x,y,out float slate) || slate>=CapeSlate) continue;
                        // A rejected first seed used to dwarf the whole patch.
                        // Let another lead. Only a deep root on the outside
                        // shoulder can reach the catalogue height. Keep its
                        // whole crown inside that strip, clear of the service
                        // depth and inside the existing observed tree cut.
                        int edge=coast.SideStart-Mathf.Abs(x-RidgeLayout.OriginX);
                        int room=Mathf.Min(edge,RidgeCoast.DockHalf-edge);
                        int lift=coast.RockRise(x,y);
                        // A shallow toe can carry herbs but a rigid stem
                        // there can occupy an approaching chassis. Require
                        // the inner bank to support the root plate over a
                        // full clearance, without consulting live actors.
                        if (lift<=ReturnSink) continue;
                        if (edge>=RidgeCoast.DockHalf)
                        {
                            const int spanMM=RidgeLayout.Clearance;
                            if (coast.RockRise(x-spanMM,y)<=2*ReturnSink ||
                                coast.RockRise(x+spanMM,y)<=2*ReturnSink ||
                                coast.RockRise(x,y-spanMM)<=2*ReturnSink ||
                                coast.RockRise(x,y+spanMM)<=2*ReturnSink) continue;
                        }
                        bool deep=room>1000*StrandRadius && lift>2*ReturnSink;
                        bool high=!young && (!led || deep && age>.6f);
                        bool mature=deep && high;
                        string key=tint<.28f+.32f*wet ? "FirWide" : "LarchWide";
                        var envelope=PlantEnvelope(key,map.Scale);
                        float topHeight=mature ? map.Scale.Get(key).HeightM : 4*MeadowRise;
                        // The rising inner fold already occupies the sightline.
                        // Give the taller shoots to its hollows, not its crest.
                        if (edge>=RidgeCoast.DockHalf)
                            topHeight=Mathf.Max(2*MeadowRise,topHeight-.001f*lift);
                        // Open-grown shoots reach farther than the
                        // compressed lower tier under mature branches.
                        float vigorAtFoot=young ? Mathf.Min(1,.46f+.54f*age) : .31f+.46f*age;
                        float tall=topHeight*(high ? Mathf.Min(1,.53f+.59f*age) : vigorAtFoot);
                        if (!mature) tall=Mathf.Max(tall,MeadowRise+.001f*ReturnSink);
                        float radius=mature ? Mathf.Min(ReturnCrown,room*.001f) : StrandRadius;
                        float width=Mathf.Min((radius-RidgePlanting.WindMargin)/envelope.Radius,
                            tall*breadth*(high ? 1.17f : young ? 1.36f : 1.67f));
                        int gap=Mathf.CeilToInt(1000*(width*envelope.Radius+RidgePlanting.WindMargin));
                        if (mature)
                        {
                            int dry=RidgePier.For(map.WorldScale,map.Scale).ServiceDistance+gap;
                            if (!coast.Dry(x,y,dry,dry)) continue;
                        }
                        int socket=Mathf.CeilToInt(30*width);
                        int rim=socket+Mathf.CeilToInt(1000*RidgePlanting.WindMargin);
                        if (coast.RockRise(x-rim,y)<=0 || coast.RockRise(x+rim,y)<=0 ||
                            coast.RockRise(x,y-rim)<=0 || coast.RockRise(x,y+rim)<=0) continue;
                        var foot=new Vector2(x,y);
                        if (!Spaced(foot,gap,high)) continue;
                        bool fits=true;
                        int grade=map.Grade(x,y);
                        for (int i=-1;fits && i<=1;i++)
                        for (int k=-1;fits && k<=1;k++)
                        {
                            if (i==0 && k==0) continue;
                            int a=x+i*socket,b=y+k*socket;
                            fits=Mathf.Abs(map.Grade(a,b)-grade)<=ReturnSink &&
                                ForeshoreSlate(map,coast,a,b,out float collar) && collar<CapeSlate;
                        }
                        var size=new Vector3(width,tall/envelope.Rise,width*slim);
                        if (!fits) continue;
                        if (young)
                        {
                            // Resolve these after every established root.
                            // Filling a gap must never displace a leader.
                            understory.Add((key,x,y,yaw,size,gap));
                            continue;
                        }
                        if (!leader(key,x,y,yaw,size,gap)) continue;
                        roots.Add((foot,gap));
                        if (map.Terraces && high) Copse(map,x,y,.87f,false,Seam);
                        led=true;
                        // Leaf mould gathers against the uphill side of a
                        // rooted stem. Follow its contour onto the shoulder.
                        // Use a separate seed so the same leaders and gaps
                        // survive every rejection. The existing low path
                        // rejects exposed slate, reservations and oversize
                        // crowns and takes the contact normal at each foot.
                        var bed=new System.Random(unchecked(x*613+y*47+climate));
                        float Pick(float a,float b)=>Mathf.Lerp(a,b,(float)bed.NextDouble());
                        float spread=gap*.001f;
                        int runners=8+Mathf.CeilToInt(3*spread);
                        var tangent=along*(bed.Next(2)==0 ? -1 : 1);
                        var drift=Vector2.zero;
                        for (int h=0;h<runners;h++)
                        {
                            // Follow the local contour, including reversals at
                            // a saddle. The first two fans straddle the trunk.
                            int a=x+Mathf.RoundToInt(1000*drift.x);
                            int b=y-Mathf.RoundToInt(1000*drift.y);
                            var tilt=StandUp(map,a,b,half);
                            var fall=new Vector2(tilt.x,tilt.z);
                            fall=fall.sqrMagnitude<.01f ? down : fall.normalized;
                            var seam=new Vector2(fall.y,-fall.x);
                            tangent=Vector2.Dot(seam,tangent)<0 ? -seam : seam;
                            float reachAtFoot=(h+Pick(.1f,.9f))/runners;
                            if (h>1) drift+=tangent*Pick(.12f,.28f);
                            var delta=drift+tangent*(h%2==0 ? -.18f : .21f)-
                                fall*(h<2 ? Pick(-.13f,.13f) : Pick(-.47f,.58f));
                            int u=x+Mathf.RoundToInt(1000*delta.x),v=y-Mathf.RoundToInt(1000*delta.y);
                            float mass=(1-.51f*reachAtFoot)*Pick(.88f,1.16f);
                            string runner=Pick(0,1)<.42f+.38f*wet ? "NurseryGreen" : "StrandSedge";
                            float widthAtFoot=mass*Pick(.86f,1.56f);
                            var spray=new Vector3(widthAtFoot,(.62f+.33f*wet)*mass,widthAtFoot*Pick(.67f,1));
                            int turn=bed.Next(360);
                            if (v>lip || Mathf.Abs(u-RidgeLayout.OriginX)>=coast.SideStart ||
                                coast.RockRise(u,v)<=0 || !coast.Dry(u,v,apron,apron)) continue;
                            low(runner,u,v,turn,spray);
                        }
                    }
                }
            }
            void Seam(string key,int x,int y,int yaw,Vector3 size)
            {
                if (y<=lip && Mathf.Abs(x-RidgeLayout.OriginX)<coast.SideStart &&
                    coast.RockRise(x,y)>0 && coast.Dry(x,y,apron,apron)) low(key,x,y,yaw,size);
            }
            foreach (var (key,x,y,yaw,size,gap) in understory)
            {
                var foot=new Vector2(x,y);
                if (!Spaced(foot,gap,false) || !leader(key,x,y,yaw,size,gap)) continue;
                roots.Add((foot,gap));
                // Trail shorter runners in either direction along the
                // actual contour. The same slate, lane and grade checks
                // apply even when only the far side remains exposed.
                var up=StandUp(map,x,y,half);
                var seam=new Vector2(up.z,-up.x).normalized;
                if (seam.sqrMagnitude==0) continue;
                var seed=new System.Random(unchecked(x*613+y*47));
                float Draw(float a,float b)=>Mathf.Lerp(a,b,(float)seed.NextDouble());
                for (int i=0;i<5;i++)
                {
                    float distance=(i%2==0 ? 1 : -1)*(.15f+i*.14f)*Draw(.81f,1.17f);
                    int u=x+Mathf.RoundToInt(1000*distance*seam.x);
                    int v=y-Mathf.RoundToInt(1000*distance*seam.y);
                    float width=Draw(.89f,1.57f)*(1-.12f*i);
                    string herb=i<2 ? "NurseryGreen" : "StrandSedge";
                    var spray=new Vector3(width,width*Draw(.47f,.77f),width*Draw(.62f,.94f));
                    int turn=seed.Next(360);
                    if (v<=lip && Mathf.Abs(u-RidgeLayout.OriginX)<coast.SideStart &&
                        coast.RockRise(u,v)>0 && coast.Dry(u,v,apron,apron)) low(herb,u,v,turn,spray);
                }
            }
        }

        // The lee between the old cape and the newer bluff was an empty
        // strip. Grow from the two actual outer crests towards the woods,
        // in drifts of related trees. A branch crosses the survey seam
        // only on deep soil. The two stone faces retain their own pockets.
        private static void ForelandShelter(RidgeMap map,RidgeCoast coast,ValleyMesh plants,
            System.Action<string,int,int,int,Vector3> low,
            System.Func<string,int,int,int,Vector3,int,bool> leader)
        {
            const int lipDepth=RidgeCoast.DockHalf;
            int lip=coast.ShelfTop-RidgeCoast.Slope;
            int service=RidgePier.For(map.WorldScale,map.Scale).ServiceDistance;
            var roots=new List<(Vector2 Foot,float Gap)>();
            // Respect trees already rooted by the timber, shore and
            // escarpment passes. Only the two ends of this shelf can meet.
            if (plants.Plants is { } prior)
                foreach (var (name,pose) in prior)
                {
                    if (name is not ("FirWide" or "LarchWide")) continue;
                    if (Mathf.Abs(Mathf.Abs(pose.m03)*1000-coast.SideStart)>2*lipDepth ||
                        Mathf.Abs(map.MainY-pose.m23*1000-lip)>RidgeCoast.Slope) continue;
                    var foot=new Vector2(RidgeLayout.OriginX+pose.m03*1000,map.MainY-pose.m23*1000);
                    var scale=pose.lossyScale;
                    float radius=PlantRadius(name,map.Scale)*Mathf.Max(scale.x,scale.z);
                    roots.Add((foot,1000*(radius+RidgePlanting.WindMargin)));
                }
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int sign=bank==0 ? -1 : 1,corner=RidgeLayout.OriginX+sign*coast.SideStart;
                int near=int.MinValue,far=int.MaxValue;
                foreach (var peak in coast.OutcropPeaks)
                {
                    if (Mathf.Abs(peak.X-corner)>=lipDepth) continue;
                    near=Mathf.Max(near,peak.Y);
                    far=Mathf.Min(far,peak.Y);
                }
                if (near<=far) continue;
                var spur=coast.SpurPeak(bank);
                var top=new Vector2((spur.X-RidgeLayout.OriginX)*.001f,(map.MainY-spur.Y)*.001f);
                int climate=map.Dress(bank);
                // Tilt the older mass into the wood, split at the col
                // and send a shorter tongue downhill. The hollow between
                // the groups opens towards the water. Units are survey mm.
                int span=near-far;
                Clump(lip+span, -lipDepth/3, span, .94f);
                Clump(lip, lipDepth/5, span, 1);
                Clump(near, -lipDepth/6, span*3/4, .95f);
                Clump((near+far)/2, lipDepth/2, span, 1);
                Clump(far, -lipDepth/5, span*2/3, .84f);
                Clump(far-span, -lipDepth/4, span*2/3, .79f);

                void Clump(int cy,int offset,int reach,float age)
                {
                    var rng=new System.Random(unchecked(climate*389+cy*113+offset*457));
                    float Draw(float a,float b)=>Mathf.Lerp(a,b,(float)rng.NextDouble());
                    float twist=Draw(-.72f,.72f),bow=Draw(-.45f,.45f);
                    float bearing=Draw(0,2*Mathf.PI);
                    float leading=Draw(.35f,.93f);
                    int shots=Mathf.CeilToInt(reach*.003f);
                    for (int j=0;j<shots;j++)
                    {
                        float angle=bearing+2.399963f*j+Draw(-.27f,.27f);
                        float r=Mathf.Sqrt((j+Draw(.1f,.9f))/shots);
                        float t=r*Mathf.Cos(angle),cross=r*Mathf.Sin(angle);
                        float taper=Mathf.Clamp01(1-.76f*r*r+.18f*t);
                        int x=corner+sign*(offset+Mathf.RoundToInt(reach*
                            (twist*t+bow*t*t+cross*(.51f+.21f*t))));
                        int y=cy+Mathf.RoundToInt(reach*t*.84f);
                        float maturity=age*taper*Draw(.85f,1.33f);
                        float species=Draw(0,1),spread=Draw(1.16f,1.64f),slim=Draw(.71f,1);
                        int yaw=rng.Next(360);
                        float wet=Mathf.Clamp01(Hollow(climate,(x-RidgeLayout.OriginX)*.001f,(map.MainY-y)*.001f));
                        string key=species<leading+.23f*(wet-.5f) ? "LarchWide" : "FirWide";
                        var envelope=PlantEnvelope(key,map.Scale);
                        float height=map.Scale.Get(key).HeightM*Mathf.Clamp(.12f+maturity,.26f,1);
                        float width=Mathf.Min((ReturnCrown-RidgePlanting.WindMargin)/envelope.Radius,
                            height*spread);
                        int gap=Mathf.CeilToInt(1000*(width*envelope.Radius+RidgePlanting.WindMargin));
                        int outward=sign*(x-corner);
                        if (outward-gap< -lipDepth || outward+gap>lipDepth ||
                            !coast.Dry(x,y,service+gap,service+gap)) continue;
                        // Leave the saddle open on the outer side of the
                        // last fold. Only the sheltered lip extends farther.
                        if (y<far-RidgeCoast.DryLength/2 &&
                            (outward+gap>0 || outward-gap< -RidgeCoast.DryLength)) continue;
                        var foot=new Vector2(x,y);
                        bool clear=true;
                        foreach (var root in roots)
                        {
                            float distance=(.30f+.10f*taper)*(root.Gap+gap);
                            if ((root.Foot-foot).sqrMagnitude<distance*distance) { clear=false;break; }
                        }
                        if (!clear) continue;
                        int socket=Mathf.CeilToInt(30*width);
                        int h=map.Grade(x,y);
                        for (int i=-1;i<=1 && clear;i++)
                        for (int k=-1;k<=1 && clear;k++)
                        {
                            int u=x+i*socket,v=y+k*socket;
                            if (Mathf.Abs(h-map.Grade(u,v))>ReturnSink) { clear=false;break; }
                            if (coast.RockRise(u,v)<=0) continue;
                            // Keep the bare ribs and their changing silhouette.
                            // Established thickets own the face on the inside.
                            if (sign*(u-corner)<=0 || CapeSpine((u-RidgeLayout.OriginX)*.001f,
                                    (map.MainY-v)*.001f,top)>=CapeSlate) clear=false;
                        }
                        if (!clear || !leader(key,x,y,yaw,new Vector3(width,height/envelope.Rise,width*slim),gap))
                            continue;
                        roots.Add((foot,gap));

                        if (map.Terraces)
                        {
                            // Younger shoulders get a mixed contour run
                            // instead of the same collar of large ferns.
                            // Use the whole public clearance here too.
                            void Collar(string name,int u,int v,int turn,Vector3 size)
                            {
                                int dry=service+Mathf.CeilToInt(1000*StrandRadius);
                                if (!coast.Dry(u,v,dry,dry)) return;
                                if (sign*(u-corner)>0 && coast.RockRise(u,v)>0 &&
                                    CapeSpine((u-RidgeLayout.OriginX)*.001f,(map.MainY-v)*.001f,top)>=CapeSlate)
                                    return;
                                low(name,u,v,turn,size);
                            }
                            Copse(map,x,y,gap/(1000*ReturnCrown),false,Collar);
                            continue;
                        }

                        // Ferns overlap at the shaded collar. Their longer
                        // side trails down the contour, breaking into low
                        // sedge and occasional bloom at an open margin.
                        var bed=new System.Random(unchecked(x*67+y*191+climate));
                        float Scatter(float a,float b)=>Mathf.Lerp(a,b,(float)bed.NextDouble());
                        var slope=StandUp(map,x,y,RidgeMap.ReliefPitch/2);
                        var axis=new Vector2(slope.z,slope.x);
                        if (axis.sqrMagnitude<.01f) axis=new Vector2(sign*twist,1);
                        axis=axis.normalized*(bed.Next(2)==0 ? -1 : 1);
                        var across=new Vector2(axis.y,-axis.x);
                        int fans=6+Mathf.CeilToInt(gap*.003f);
                        for (int i=0;i<fans;i++)
                        {
                            float q=(i+Scatter(.06f,.94f))/fans;
                            float side=i%3==1 ? -.54f : 1;
                            var p=axis*(side*q*gap)+across*(Scatter(-680,680)+q*q*bow*gap);
                            int u=x+Mathf.RoundToInt(p.x),v=y+Mathf.RoundToInt(p.y);
                            float mass=(1-.49f*q)*Scatter(.82f,1.17f);
                            string herb=q<.54f || Scatter(0,1)<wet ? "NurseryGreen" :
                                bed.Next(5)==0 ? "NurseryBloom" : "StrandSedge";
                            float wide=mass*Scatter(1.02f,1.73f);
                            var size=new Vector3(wide,mass*(.72f+.25f*wet),wide*Scatter(.64f,1));
                            int turn=bed.Next(360);
                            if (sign*(u-corner)>0 && coast.RockRise(u,v)>0 &&
                                CapeSpine((u-RidgeLayout.OriginX)*.001f,(map.MainY-v)*.001f,top)>=CapeSlate) continue;
                            low(herb,u,v,turn,size);
                        }
                    }
                }
            }
        }


        // On both banks, cohorts spread along shallow folds and break at
        // the dry lip. Use the same public moisture field as the ground.
        // Shorter plants never grow beyond their already fitted envelope.
        internal static float CoastalGrowth(int climate,Vector3 foot,string key,float shade,float slope)
        {
            float wet=Mathf.Clamp01(Hollow(climate,foot.x,foot.z));
            float across=.32f*foot.x+.13f*foot.z;
            float along=.21f*foot.z-.08f*foot.x;
            float shelter=Mathf.PerlinNoise(63+across+2.3f*wet,19+along);
            float tips=Mathf.PerlinNoise(32+1.94f*along,87+1.51f*across);
            float mass=Smooth(.26f,.73f,shelter*.67f+tips*.33f+.16f*(wet-.5f)+.11f*shade-.13f*slope);
            // A few broad mature fans amongst low runners. Dry stems
            // remain prominent in knots instead of drawing a continuous
            // yellow contour along every break in the grass.
            float age=Smooth(.18f,.83f,tips);
            // The native blades have already been fitted to the slope
            // and the clear route. Keep contiguous beds at full spread in
            // damp folds, with isolated shoots restricted to the dry gaps.
            float gain=.39f+.44f*mass+.17f*age;
            if (key is "NurseryGreen" or "StrandSedge")
                gain=Mathf.Lerp(gain,1,Smooth(.25f,.77f,mass+.18f*wet+.13f*shade));
            if (key=="FieldBarley") gain*=.54f+.46f*Smooth(.37f,.81f,shelter);
            if (key=="NurseryBloom") gain=.51f+.46f*mass;
            return gain;
        }


        // CU-N01 / FS-N01. A wooded shelf sheds short fans of emergent
        // growth onto bare silt. The trees and windfalls belong to the
        // standing lot. These low plants are independent, occupy only dry
        // public land and use the strand's observed building suppression.
        // Only the swept lane and the full moving plant envelope must stay
        // clear. A diagonal's bounding rectangle can span a whole hillside.
        internal static bool OnServiceLane(RidgeMap map,(int X,int Y,int U,int V) road,int x,int y,int gap)
        {
            float r=gap+1000*ServiceRoadHalfWidth(map,(x-RidgeLayout.OriginX)*.001f,(map.MainY-y)*.001f);
            return RidgeFleet.SegmentDistanceSquared(x,y,road.X,road.Y,road.U,road.V)<r*r;
        }

        private static void WoodlandFringe(RidgeMap map,RidgeCoast coast,ValleyMesh plants,
            List<(int X,int Y,int Width,int Depth)> reserve,int apron,System.Func<int,int,int,bool> lane)
        {
            var survey=map.Survey;
            for (int bank=0;bank<RidgeMap.Banks;bank++)
            {
                for (int i=0;i<survey.GroveCount;i++)
                    foreach (var body in survey.GroveBodies(bank,i)) reserve.Add(body);
                if (map.Estuary) continue;
                // Older charts retain the rectangular clearing.
                foreach (var road in map.Roads(bank))
                {
                    if (Mathf.Min(road.Y,road.V)>coast.ShelfTop+apron) continue;
                    reserve.Add(((road.X+road.U)/2,(road.Y+road.V)/2,
                        Mathf.Abs(road.U-road.X)/2+HoldingPitch,Mathf.Abs(road.V-road.Y)/2+HoldingPitch));
                }
            }
            if (map.Headlands)
            {
                RidgeGrove.WindwardBelt(map,coast,apron,PlantOnSlope);
                WoodlandLitter(survey,coast,apron,PlantOnSlope);
            }
            if (map.Foreland)
            {
                ForelandThickets(map,coast,apron,YoungCover,YoungTree);
                ForelandShelter(map,coast,plants,YoungCover,YoungTree);
            }
            // The inland R8 mask stops before the outer return. Let short
            // seed beds trail down the landward side of the working strip.
            // No installed berth or observer enters their seed. Use the same
            // occupancy and service clearing as the rest of the strand.
            if (map.Estuary)
            {
                void Shoulder(string key,int x,int y,int yaw,Vector3 size)
                {
                    if (Mathf.Abs(x-RidgeLayout.OriginX)<coast.SideStart+GroveApron ||
                        y<coast.ShelfTop || !coast.Dry(x,y,apron,apron)) return;
                    RootOnSlope(key,x,y,yaw,size,null,false,MeadowRise*.66f,meadow:true);
                }
                // Grow from the actual public canopy on the side slopes.
                // The detached tips face downhill and trail beyond the drip
                // line. Use a fixed prefix so the low growth cannot reseed
                // itself. Harvestable timber and surveyed openings stay free.
                if (plants.Plants is { } trees)
                {
                    int count=trees.Count;
                    for (int i=0;i<count;i++)
                    {
                        var (key,pose)=trees[i];
                        if (key is not ("FirWide" or "LarchWide")) continue;
                        int x=RidgeLayout.OriginX+Mathf.RoundToInt(pose.m03*1000);
                        int y=map.MainY-Mathf.RoundToInt(pose.m23*1000);
                        if (y<coast.ShelfTop || Mathf.Abs(x-RidgeLayout.OriginX)<coast.SideStart ||
                            !coast.Dry(x,y,apron,apron)) continue;
                        int bank=x<RidgeLayout.OriginX ? 0 : 1;
                        var (wet,wind,fall)=WoodClimate(map,bank,x,y);
                        float shade=Mathf.Clamp01(.48f+.63f*wet-.38f*wind);
                        Copse(map,x,y,shade,false,Shoulder);
                        if (shade<.45f || fall.sqrMagnitude<.0001f) continue;
                        var drip=fall.normalized*(1000*PlantRadius(key,map.Scale)*pose.lossyScale.x);
                        Copse(map,x+Mathf.RoundToInt(drip.x),y-Mathf.RoundToInt(drip.y),shade,false,Shoulder);
                    }
                }
                foreach (var edge in coast.Shores)
                {
                    if (Mathf.Abs(edge.X-RidgeLayout.OriginX)<coast.SideStart &&
                        Mathf.Abs(edge.At(edge.Length).X-RidgeLayout.OriginX)<coast.SideStart) continue;
                    var fringe=new System.Random(unchecked(edge.X*4177+edge.Y*1327+map.Dress(0)));
                    for (int at=fringe.Next(HoldingPitch);at<edge.Length;at+=fringe.Next(HoldingPitch/2,HoldingPitch))
                    {
                        var (u,v)=edge.At(at).At(-apron-fringe.Next(2*HoldingPitch));
                        if (v<coast.ShelfTop || !coast.Dry(u,v,apron,apron)) continue;
                        float wet=Hollow(map.Dress(u<RidgeLayout.OriginX ? 0 : 1),
                            (u-RidgeLayout.OriginX)*.001f,(map.MainY-v)*.001f);
                        if (fringe.NextDouble()<wet+.19f) Copse(map,u,v,wet,false,Shoulder);
                    }
                }
            }

            // Fit the whole low spray to the soil remaining in a joint.
            // Leave the shallowest seams and bare stone exposed.
            void YoungCover(string key,int x,int y,int yaw,Vector3 size)
            {
                float depth=1;
                if (ForeshoreSlate(map,coast,x,y,out float slate))
                    depth-=Smooth(0,CapeSlate,slate);
                if (depth>.22f) RootOnSlope(key,x,y,yaw,size,null,false,MeadowRise*depth);
            }

            bool Reserved(int x,int y,int gap)
            {
                foreach (var area in reserve)
                    if (Mathf.Abs(x-area.X)<area.Width+gap && Mathf.Abs(y-area.Y)<area.Depth+gap) return true;
                return lane(x,y,gap);
            }
            bool YoungTree(string key,int x,int y,int yaw,Vector3 size,int gap)
            {
                if (Reserved(x,y,gap)) return false;
                Set(key,x,y,yaw,size,ReturnSink,null);
                return true;
            }
            void Grounded(string key,int x,int y,int yaw,Vector3 size,int gap,
                int sink=RiparianSink,Vector3? normal=null)
            {
                if (Reserved(x,y,gap) || !FitsOutcrop(map,coast,key,x,y,gap,ref size,ref normal)) return;
                if (map.Foreland && key is ("NurseryGreen" or "StrandSedge" or "FieldBarley" or "NurseryBloom"))
                {
                    // Taper the new growth off beyond the two paired
                    // shoulders and their adjoining woods.
                    int inward=coast.SideStart-Mathf.Abs(x-RidgeLayout.OriginX);
                    float band=1-Smooth(3*RidgeCoast.DockHalf,4*RidgeCoast.DockHalf,Mathf.Abs(inward));
                    if (band>0)
                    {
                        var p=RidgeField.World(x,y,map.Station);
                        int seed=map.Dress(x<RidgeLayout.OriginX ? 0 : 1);
                        float slope=normal is { } up ? 1-up.y : 0;
                        float shade=Smooth(0,RidgeMap.ReliefPitch,coast.RockRise(x,y));
                        float gain=Mathf.Lerp(1,CoastalGrowth(seed,p,key,shade,slope),band);
                        // Wind-pruned tufts spread farther than they rise.
                        // Keep the root mat continuous across a bare patch.
                        float width=Mathf.Sqrt(gain);
                        size=Vector3.Scale(size,new Vector3(width,gain,width));
                        if (map.Terraces && key=="NurseryGreen")
                        {
                            float radius=PlantRadius(key,map.Scale)*Mathf.Max(size.x,size.z);
                            float bound=.58f+.18f*shade;
                            if (radius>bound) size*=Mathf.Lerp(1,bound/radius,band);
                        }
                    }
                }
                Set(key,x,y,yaw,size,sink,normal);
            }
            void Set(string key,int x,int y,int yaw,Vector3 size,int sink,Vector3? normal)
            {
                var foot=RidgeField.World(x,y,map.Station);
                foot.y=(map.Grade(x,y)-sink)*.001f;
                var turn=Quaternion.Euler(0,yaw,0);
                if (normal is { } up) turn=Quaternion.FromToRotation(Vector3.up,up)*turn;
                plants.AddStand(key,Matrix4x4.TRS(foot,turn,size));
            }
            // Grade over the plant's actual radius. Keep the tilted
            // foliage and full gust inside the original strand envelope.
            void PlantOnSlope(string key,int x,int y,int yaw,Vector3 size,Vector2? summit,bool pocket=false) =>
                RootOnSlope(key,x,y,yaw,size,summit,pocket,MeadowRise);
            void RootOnSlope(string key,int x,int y,int yaw,Vector3 size,Vector2? summit,bool pocket,
                float ceiling,bool meadow=false)
            {
                var envelope=PlantEnvelope(key);
                int r=Mathf.Max(1,Mathf.RoundToInt(500*size.x*envelope.Radius));
                var up=StandUp(map,x,y,r);
                float sin=new Vector2(up.x,up.z).magnitude;
                float radius=envelope.Radius*size.x,top=envelope.Rise*size.y;
                // Low runners may trail over the worn edge. Even with a
                // full gust, leave the inner half of an observed drive clear.
                float reach=meadow ? Mathf.Min(StrandRadius,RidgeSettlements.DriveHalfWidth*.5f) : StrandRadius;
                float gain=Mathf.Min(1,Mathf.Min(ceiling/(top+radius*sin),
                    (reach-RidgePlanting.WindMargin)/(radius+top*sin)));
                int gap=Mathf.CeilToInt(1000*((radius+top*sin)*gain+RidgePlanting.WindMargin));
                if (meadow)
                {
                    // Keep the complete tilted crown and a strand of dry
                    // soil. The public meadow cannot know which loading
                    // edge was built. ObserveStrand owns the additional cut.
                    int dry=gap+Mathf.CeilToInt(1000*StrandRadius);
                    if (!coast.Dry(x,y,dry,dry)) return;
                }
                if (summit is { } peak)
                {
                    if (!ReturnRoom(x,y,gap,pocket) || pocket && sin>.33f) return;
                    if (coast.RockRise(x,y)>0 && CapeSpine((x-RidgeLayout.OriginX)*.001f,
                            (map.MainY-y)*.001f,peak)>=CapeSlate) return;
                }
                Grounded(key,x,y,yaw,size*gain,gap,RiparianSink,up);
            }
            // Low stolons join the larger shoots of one colony. Follow
            // a bent spine and grow an offset tongue on the sheltered
            // side, with exposed soil between colonies. Keep this stream
            // independent of the original seedlings and their clipping.
            void Mat(int cx,int cy,Vector2 axis,float span,float vigor,bool tidal,int lip,int run,bool pockets=false)
            {
                var buds=new System.Random(unchecked(cx*41+cy*109+map.Dress(cx<RidgeLayout.OriginX ? 0 : 1)));
                float Range(float a,float b)=>Mathf.Lerp(a,b,(float)buds.NextDouble());
                var normal=new Vector2(-axis.y,axis.x);
                float bend=Range(-.48f,.48f);
                float phase=Range(-Mathf.PI,Mathf.PI);
                float peak=Range(-.38f,.38f);
                float side=buds.Next(2)==0 ? -1 : 1;
                const string key="NurseryGreen";
                float radius=PlantRadius(key);
                // Overlap the authored fans at the heart, tapering out to
                // individual pairs. The returning bank keeps its dry lip.
                int steps=Mathf.CeilToInt(span*2/.48f);
                for (int n=0;n<=steps;n++)
                {
                    float t=2f*(n+Range(-.21f,.21f))/steps-1;
                    float mass=Mathf.Clamp01(1-Mathf.Abs(t-peak)*.88f);
                    float width=span*(bend*(1-t*t)+.14f*Mathf.Sin(4*t+phase));
                    int layers=Mathf.Abs(t-peak)<.53f ? 2 : 1;
                    for (int j=0;j<layers;j++)
                    {
                        float away=width+Range(-.19f,.19f)+side*j*Range(.35f,.68f);
                        float along=span*t+.22f*j;
                        // The dry shelf carries long stands. Rain collects
                        // in broken hollows at each tidal return, where
                        // parallel runners looked like planted rows.
                        if (tidal)
                        {
                            float reach=span*Mathf.Sqrt(Mathf.Clamp01(.5f*(1+t)));
                            float angle=phase+2.399963f*(n+.08f*j)+.26f*Mathf.Sin(3*t+phase);
                            along=reach*Mathf.Cos(angle)+.33f*span*bend;
                            away=.73f*reach*Mathf.Sin(angle)+.71f*away;
                        }
                        if (pockets)
                        {
                            // Broken colonies with a dense centre and
                            // detached runners on one side. The two age
                            // groups share the root zone but not its axis.
                            float point=phase+2.399963f*(n+j*.44f);
                            float r=Mathf.Sqrt(Range(0,1));
                            float lobe=t<peak-.44f ? -.62f : t>peak+.37f ? .71f : peak;
                            along=span*(lobe+.51f*r*Mathf.Cos(point));
                            away=span*(bend*(1-2*lobe*lobe)+.47f*r*Mathf.Sin(point));
                            mass=Mathf.Clamp01(1.17f-.72f*r*r-.39f*Mathf.Abs(lobe));
                        }
                        var offset=axis*along+normal*away;
                        int x=cx+Mathf.RoundToInt(1000*offset.x),y=cy+Mathf.RoundToInt(1000*offset.y);
                        float age=mass*vigor*Range(.71f,1);
                        float wide=Mathf.Min((StrandRadius-RidgePlanting.WindMargin)/radius,
                            (.57f+.72f*age)*Range(.83f,1.18f));
                        float rise=(.19f+.31f*age)*Range(.81f,1.16f);
                        int yaw=buds.Next(360);
                        var size=MeadowCrown(key,new Vector3(wide,rise,wide*Range(.62f,.96f)),age);
                        int gap=Mathf.CeilToInt(1000*(radius*size.x+RidgePlanting.WindMargin));
                        if (tidal)
                        {
                            if (!ReturnRoom(x,y,gap)) continue;
                        }
                        else if (y>lip || y<lip-run || !coast.Dry(x,y,apron,apron)) continue;
                        Grounded(key,x,y,yaw,size,gap);
                    }
                }
            }
            // Keep the main beds two strand radii from the water at full
            // gust. Sheltered pockets can reach the last radius of soil.
            bool ReturnRoom(int x,int y,int gap,bool pocket=false)
            {
                int dry=gap+Mathf.CeilToInt((pocket ? 1000 : 2000)*StrandRadius);
                return Mathf.Abs(x-RidgeLayout.OriginX)>=coast.SideStart+gap && coast.Dry(x,y,dry,dry);
            }
            // Wind carries seed along the exposed lip. Each bent run
            // breaks into short hummocks of its own age, with soft sedge
            // and broad leaves under the taller heads. Keep the public
            // seed field independent of the observed service bend.
            void SeedBank(int cx,int cy,Vector2 arm,float bow,float width,float ripe,
                Vector2? summit,int lip=0,int run=0,bool meadow=false)
            {
                var patch=new System.Random(unchecked(cx*83+cy*349));
                float Range(float lo,float hi)=>Mathf.Lerp(lo,hi,(float)patch.NextDouble());
                var across=new Vector2(-arm.y,arm.x).normalized;
                float phase=Range(-2.8f,2.8f);
                int clumps=Mathf.CeilToInt(arm.magnitude*2.1f);
                for (int i=0;i<clumps;i++)
                {
                    float t=(2*(i+Range(.08f,.92f))/clumps)-1;
                    float mass=Mathf.Clamp01(.66f-.3f*t*t+.32f*Mathf.Sin(7*t+phase)+Range(-.18f,.18f));
                    if (mass<.17f) continue;
                    float spur=bow*(1-t*t)+width*(Range(-.51f,.51f)+.29f*Mathf.Sin(11*t+phase));
                    var centre=arm*t+across*spur;
                    float reach=width*(.33f+.75f*mass);
                    float gold=ripe+Range(-.31f,.22f);
                    float turn=Range(-.85f,.85f);
                    int buds=Mathf.CeilToInt(6.5f*reach*reach+4);
                    for (int j=0;j<buds;j++)
                    {
                        float a=j*2.399963f+Range(-.36f,.36f);
                        float r=Mathf.Sqrt((j+Range(.02f,.97f))/buds);
                        var offset=centre+new Vector2(Mathf.Cos(a),Mathf.Sin(a)+turn*Mathf.Cos(a))*(r*reach);
                        int x=cx+Mathf.RoundToInt(1000*offset.x);
                        int y=cy-Mathf.RoundToInt(1000*offset.y);
                        float age=Mathf.Clamp01(.22f+.74f*mass-.43f*r*r+Range(-.12f,.18f));
                        float pick=Range(0,1);
                        string key=pick<gold && age>.24f ? "FieldBarley" :
                            pick>.92f && mass>.7f ? "NurseryBloom" :
                            pick>.76f ? "NurseryGreen" : "StrandSedge";
                        // Leave a broken, ripe centre among bent blades and
                        // damp green fans. Preserve the original independent
                        // draws and check the chosen native plant below.
                        if (map.Foreland && !summit.HasValue && key=="FieldBarley")
                        {
                            float wet=Hollow(map.Dress(x<RidgeLayout.OriginX ? 0 : 1),
                                (x-RidgeLayout.OriginX)*.001f,(map.MainY-y)*.001f);
                            float ripeness=mass*(1-r*r)+.23f*(.5f-wet)+.31f*turn;
                            if (ripeness<.49f) key=wet>.51f && pick>.31f ? "NurseryGreen" : "StrandSedge";
                        }
                        float wide=(.63f+.89f*age)*Range(.76f,1.18f);
                        float tall=(.2f+1.01f*age)*Range(.7f,1.26f);
                        // Exposed heads bow lower than the upright bank.
                        // Keep the spreading base before fitting the crown.
                        if (meadow) tall*=.56f;
                        var size=MeadowCrown(key,new Vector3(wide,tall,wide*Range(.6f,.95f)),age);
                        int yaw=patch.Next(360);
                        if (meadow)
                        {
                            if (y>coast.ShelfTop-RidgeCoast.Slope ||
                                Mathf.Abs(x-RidgeLayout.OriginX)>=coast.SideStart) continue;
                            RootOnSlope(key,x,y,yaw,size,null,false,MeadowRise*.5f,meadow:true);
                            continue;
                        }
                        if (!summit.HasValue && (y>lip || y<lip-run || !coast.Dry(x,y,apron,apron))) continue;
                        PlantOnSlope(key,x,y,yaw,size,summit);
                    }
                }
            }
            // A short spray across a ridge left isolated tufts at the foot
            // and a bare strip between the trees and the gravel. Let seed
            // collect in overlapping runs along the actual break of slope.
            // Trace each root on its own cross section, so a run can wind
            // around a projecting rib or split at an opening in the bank.
            if (map.Foreland)
            foreach (var peak in coast.OutcropPeaks)
            {
                var seed=new System.Random(unchecked(peak.X*131+peak.Y*239));
                float Draw(float a,float b)=>Mathf.Lerp(a,b,(float)seed.NextDouble());
                int rise=coast.RockRise(peak.X,peak.Y);
                int outward=peak.X<RidgeLayout.OriginX ? -1 : 1;
                int climate=map.Dress(outward<0 ? 0 : 1);
                int edge=coast.SideStart-Mathf.Abs(peak.X-RidgeLayout.OriginX);
                int side=edge<RidgeCoast.DockHalf ? -outward : outward;
                const int step=RidgeMap.ReliefPitch/4;
                int length=Mathf.Min(2*rise+step,RidgeCoast.DryLength);
                int groups=Mathf.CeilToInt(length/(1000*StrandRadius));
                for (int i=0;i<groups;i++)
                {
                    int cy=peak.Y+Mathf.RoundToInt(length*(2*(i+Draw(.1f,.9f))/groups-1));
                    float span=Draw(1.7f,3.32f),bend=Draw(-.92f,.87f);
                    float spread=Draw(.58f,1.45f),sweep=Draw(.13f,.69f);
                    float cohort=Draw(-.28f,.33f);
                    int buds=Mathf.CeilToInt(span*(7+3*spread));
                    for (int j=0;j<buds;j++)
                    {
                        float t=2*(j+Draw(.08f,.92f))/buds-1;
                        float scatter=Draw(-1,1);
                        float gap=sweep+bend*t*t+spread*scatter*(1-.57f*t*t);
                        float age=(1-.67f*t*t)*(1-.32f*scatter*scatter)*Draw(.8f,1.28f);
                        float mix=Draw(0,1),broad=Draw(.77f,1.28f),slim=Draw(.48f,.94f);
                        int yaw=seed.Next(360);
                        int y=cy+Mathf.RoundToInt(1000*span*t),x=peak.X;
                        if (y>coast.ShelfTop-RidgeCoast.Slope || coast.RockRise(x,y)<=0) continue;
                        while (Mathf.Abs(x-peak.X)<RidgeCoast.DockHalf &&
                            coast.RockRise(x+side*step,y)>0) x+=side*step;
                        x+=side*Mathf.RoundToInt(1000*gap);
                        if (Mathf.Abs(x-RidgeLayout.OriginX)>=coast.SideStart || !coast.Dry(x,y,apron,apron)) continue;
                        float wet=Hollow(climate,(x-RidgeLayout.OriginX)*.001f,(map.MainY-y)*.001f);
                        // Broad leaves cluster against damp stone. The long
                        // tips break into lower narrow blades and seed heads
                        // on the dry side. No built drive enters the sampler.
                        float shade=1-Smooth(0,StrandRadius,gap);
                        string key=mix<.19f+.35f*shade+.28f*wet+cohort ? "NurseryGreen" :
                            mix>.94f && age>.71f ? "NurseryBloom" : "StrandSedge";
                        float width=(.55f+1.13f*age)*broad;
                        float height=(.3f+.81f*age)*(.68f+.38f*shade);
                        var size=new Vector3(width,height,width*slim);
                        if (coast.RockRise(x,y)>0) YoungCover(key,x,y,yaw,size);
                        else
                        {
                            size.y*=.54f;
                            RootOnSlope(key,x,y,yaw,size,null,false,MeadowRise*.5f,meadow:true);
                        }
                    }
                }
            }

            for (int bank=0;bank<RidgeMap.Banks;bank++)
            for (int i=0;i<survey.GroveCount;i++)
            foreach (var lot in survey.GroveBodies(bank,i))
            {
                int run=WindwardReach(map,lot);
                if (run==0) continue;
                int climate=map.Dress(bank);
                var draw=new System.Random(unchecked(climate*751+lot.X*59+lot.Y*31));
                float Range(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
                int lip=lot.Y-lot.Depth;
                var contact=map.Headlands ? RidgeGrove.SharedEdge(map,lot) : default;
                bool joined=contact.Length>0;
                void Knot(float lateral,float down,float span,float vigor,float angle)
                {
                    int cx=lot.X+Mathf.RoundToInt(1000*lateral);
                    int cy=lip-Mathf.RoundToInt(1000*down);
                    float wet=Hollow(climate,(cx-RidgeLayout.OriginX)*.001f,(map.MainY-cy)*.001f);
                    var axis=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));
                    var cross=new Vector2(-axis.y,axis.x);
                    float start=Range(0,2*Mathf.PI);
                    bool bloom=draw.NextDouble()<.32f*wet && vigor>.68f;
                    int count=Mathf.CeilToInt(2.3f*span*span);
                    for (int j=0;j<count;j++)
                    {
                        float a=start+2.399963f*j+Range(-.38f,.38f);
                        float r=Mathf.Sqrt((j+Range(.04f,.91f))/count);
                        float dx=r*Mathf.Cos(a), dz=r*Mathf.Sin(a);
                        var delta=span*(axis*(1.28f*dx)+cross*(.72f*dz+.39f*dx*dx));
                        int x=cx+Mathf.RoundToInt(1000*delta.x);
                        int y=cy-Mathf.RoundToInt(1000*delta.y);
                        float heart=vigor*(1-.82f*r*r);
                        string key=bloom && r<.54f && dx>-.29f ? "NurseryBloom" :
                            dz>.53f || (heart<.16f && dx<-.21f) ? "StrandSedge" : "NurseryGreen";
                        float tall=(.13f+heart*(.78f+.49f*wet))*Range(.72f,1.23f);
                        float width=(.38f+heart)*Range(.87f,1.46f);
                        int yaw=draw.Next(360);
                        float taper=Range(.66f,1);
                        if (joined)
                        {
                            // Open one side to the rain, let established
                            // plants broaden on the opposite shoulder.
                            float vigour=Mathf.Clamp01(.58f+.55f*dx-.34f*dz);
                            tall*=Mathf.Lerp(.62f,1.14f,vigour);
                            width*=Mathf.Lerp(.72f,1.13f,vigour);
                        }
                        if (y>lip || y<lip-run || !coast.Dry(x,y,apron,apron)) continue;
                        width=Mathf.Min(width,(StrandRadius-RidgePlanting.WindMargin)/PlantRadius(key));
                        var size=MeadowCrown(key,new Vector3(width,tall,width*taper),heart);
                        int gap=Mathf.CeilToInt(1000*(PlantRadius(key)*size.x+RidgePlanting.WindMargin));
                        Grounded(key,x,y,yaw,size,gap);
                    }
                    Mat(cx,cy,new Vector2(axis.x,-axis.y),span,vigor,false,lip,run,joined);
                }
                if (joined && map.Terraces)
                {
                    // Separate low ground seeded from the surveyed
                    // shoulder. Its roots and lifetime never depend on a
                    // tree still standing or a private construction site.
                    // Run both sides of the outside corner into the
                    // gravel, leaving the service throat open.
                    var edge=new System.Random(unchecked(lot.X*257+lot.Y*71+map.Dress(bank)));
                    float Roll(float lo,float hi)=>Mathf.Lerp(lo,hi,(float)edge.NextDouble());
                    void Rim(string key,int x,int y,int yaw,Vector3 size)
                    {
                        if (Mathf.Abs(x-RidgeLayout.OriginX)>=coast.SideStart ||
                            !coast.Dry(x,y,apron,apron)) return;
                        RootOnSlope(key,x,y,yaw,size,null,false,MeadowRise*.5f,meadow:true);
                    }
                    int lateral=Mathf.CeilToInt(lot.Depth*.002f/1.85f);
                    int seaward=Mathf.CeilToInt(lot.Width*.002f/1.85f);
                    for (int slot=0;slot<lateral+seaward;slot++)
                    {
                        float dist=Roll(.49f,2.85f);
                        float t=slot<lateral ? (slot+Roll(.1f,.9f))/lateral :
                            (slot-lateral+Roll(.1f,.9f))/seaward;
                        int x=lot.X+contact.Side*(slot<lateral ? lot.Width+Mathf.RoundToInt(1000*dist) :
                            Mathf.RoundToInt(lot.Width*(1-2*t)));
                        int y=slot<lateral ? lot.Y+Mathf.RoundToInt(lot.Depth*(1-2*t)) :
                            lip-Mathf.RoundToInt(1000*dist);
                        Copse(map,x,y,.83f-.21f*dist,false,Rim);
                    }
                }

                // A few tongues emerge directly from the lip between
                // existing root collars and the first open-ground colonies.
                float half=lot.Width*.001f;
                if (joined)
                {
                    // Spread from the shared outcrop into two unequal
                    // thickets. One reaches beyond the projecting roots.
                    // The other opens around the lee of the older trees.
                    // Both survive a cut and know nothing of a live dock.
                    bool projecting=contact.First>lip;
                    float toward=contact.Side;
                    float angle=toward*Range(.36f,.97f);
                    float along=projecting ? 1.31f : .94f;
                    float inside=projecting ? 1.04f : 1.91f;
                    float finger=(contact.Seam-lot.X)*.001f+toward*inside;
                    Knot(finger,along,2.81f,.95f,angle);
                    Knot(finger+toward*2.93f,along+.86f,2.13f,.86f,angle-1.28f);
                    float bankEdge=toward*half*Range(.29f,.69f);
                    Knot(bankEdge,Range(1.04f,2.86f),3.62f,.94f,-angle);
                    Knot(bankEdge-toward*1.64f,Range(4.2f,6.34f),2.77f,.65f,angle+.8f);
                    // The projecting point and the returning cove shelter
                    // different sides of the passage. Leave an open break
                    // beside the shared rock, even after timber is cut.
                    int bend=lot.X+contact.Side*lot.Width/6;
                    SeedBank(bend,lip-6100,new Vector2(toward*1.79f,3.88f),
                        -toward*1.15f,1.54f,.51f,null,lip,run);
                    SeedBank(contact.Seam+contact.Side*930,lip-3460,
                        new Vector2(toward*1.26f,2.77f),-toward*.71f,1.16f,.66f,null,lip,run);
                    SeedBank(lot.X+contact.Side*lot.Width/2,lip-run/2,
                        new Vector2(toward*2.63f,4.34f),toward*.95f,1.71f,.32f,null,lip,run);
                    // The grasses at the hem are low, independent of the
                    // standing wood. Seed broken tufts across the fall line,
                    // away from the open turn, on the public surface only.
                    var seeds=new System.Random(unchecked(lot.X*59+lot.Y*53+climate));
                    float Throw(float lo,float hi)=>Mathf.Lerp(lo,hi,(float)seeds.NextDouble());
                    for (int group=0;group<5;group++)
                    {
                        float drift=group==0 ? finger : group==1 ? toward*.81f*half : half*Throw(-.72f,.67f);
                        float bed=group<2 ? Throw(1.38f,2.36f) : Throw(.87f,3.22f);
                        float arm=Throw(-1.22f,1.22f);
                        var across=new Vector2(Mathf.Cos(arm),Mathf.Sin(arm));
                        var upSlope=new Vector2(-across.y,across.x);
                        float sweep=Throw(1.23f,2.83f);
                        int shoots=seeds.Next(14,28);
                        for (int j=0;j<shoots;j++)
                        {
                            float t=Throw(-1,1);
                            float alongBank=sweep*t;
                            float scatter=Throw(-.76f,.76f)+.57f*t*t;
                            var delta=across*alongBank+upSlope*scatter;
                            int x=lot.X+Mathf.RoundToInt(1000*(drift+delta.x));
                            int y=lip-Mathf.RoundToInt(1000*(bed+delta.y));
                            if (y>lip || y<lip-run || !coast.Dry(x,y,apron,apron)) continue;
                            float age=Mathf.Clamp01(Throw(.72f,1.1f)-.49f*t*t);
                            string key=group==2 && Mathf.Abs(t)<.43f ? "NurseryBloom" :
                                j%4==0 ? "NurseryGreen" : "StrandSedge";
                            float wide=(.46f+.91f*age)*Throw(.68f,1.22f);
                            float tall=(.32f+.51f*age)*Throw(.57f,1.19f);
                            var size=MeadowCrown(key,new Vector3(wide,tall,wide*Throw(.56f,.93f)),age);
                            PlantOnSlope(key,x,y,seeds.Next(360),size,null);
                        }
                    }
                    // Follow the natural bedding. A secondary spray breaks
                    // away from the main leaves instead of tracing a line
                    // parallel to the woodlot's straight survey edge.
                    for (int k=0;k<3;k++)
                    {
                        float offset=k==0 ? finger : k==1 ? bankEdge : toward*half*Range(.07f,.43f);
                        int x=lot.X+Mathf.RoundToInt(1000*offset);
                        int y=lip-Mathf.RoundToInt(1000*(k==2 ? Range(4.3f,7.1f) : Range(.94f,1.84f)));
                        var axis=new Vector2(toward*Range(.18f,.94f),Range(-1f,-.33f)).normalized;
                        Mat(x,y,axis,Range(2.15f,3.53f),.87f,false,lip,run,true);
                        Mat(x+Mathf.RoundToInt(1000*axis.x*1.8f),y-1440,
                            new Vector2(-axis.y,axis.x),Range(1.31f,2.18f),.63f,false,lip,run,true);
                    }
                }
                else
                {
                    var tongues=new System.Random(unchecked(lot.X*17+lot.Y*53+climate));
                    for (int k=-1;k<=1;k++)
                    {
                        float drift=2*(float)tongues.NextDouble()-1;
                        int x=lot.X+Mathf.RoundToInt(1000*half*(k*.61f+.23f*drift));
                        Mat(x,lip-2600,new Vector2(drift,1).normalized,2.55f,.89f,false,lip,run);
                    }
                    for (int k=0;k<4;k++)
                        Knot(half*Range(-.94f,.94f),Range(1.15f,5.55f),Range(2.27f,3.35f),Range(.74f,1),Range(-.91f,.91f));
                }
                for (int k=0;k<4;k++)
                {
                    float t=(k+Range(.05f,.95f))*.25f;
                    float down=Mathf.Lerp(4,run*.001f-1,t);
                    float lateral=half*Range(-1.16f,1.16f);
                    if (joined && k==0) lateral=Mathf.Lerp(lateral,-contact.Side*half,.68f);
                    float span=Range(2.27f,3.45f);
                    float angle=Range(0,2*Mathf.PI);
                    float vigor=Range(.68f,1)*(1-.34f*t);
                    Knot(lateral,down,span,vigor,angle);
                    float reach=span*Range(1.08f,1.92f);
                    Knot(lateral+Mathf.Cos(angle)*reach,down+Mathf.Sin(angle)*reach,
                        span*Range(.46f,.84f),vigor*Range(.52f,.93f),angle+Range(-1.2f,1.2f));
                }
            }
            // The risen point has two distinct flanks. The higher stand is
            // on the outer bench. The broken windward edge hugs the first
            // dry shoulder above the strand. Never seed from an actor,
            // discovered object, camera or constructed pier.
            if (map.Headlands)
            {
                for (int bank=0;bank<RidgeMap.Banks;bank++)
                {
                    var peak=coast.SpurPeak(bank);
                    var summit=new Vector2((peak.X-RidgeLayout.OriginX)*.001f,(map.MainY-peak.Y)*.001f);
                    int sign=bank==0 ? -1 : 1;
                    int half=Mathf.Abs(peak.X-RidgeLayout.OriginX)-coast.SideStart;
                    int climate=map.Dress(bank);
                    var cones=new System.Random(unchecked(climate*409+peak.X));
                    float Range(float a,float b)=>Mathf.Lerp(a,b,(float)cones.NextDouble());
                    int service=RidgePier.For(map.WorldScale,map.Scale).ServiceDistance;
                    int edge=peak.Y-apron;
                    while (edge<peak.Y+apron && !coast.Dry(peak.X,edge,apron,apron)) edge+=500;
                    if (edge>=peak.Y+apron) continue;

                    // Old, spreading pines shelter younger spires below the
                    // crest. Leave the approach below the crest open.
                    // Use the same wind and observed clearing allowance as
                    // the return forest, including the entire service strip.
                    var sockets=new List<Vector2>();
                    void Pine(float outwards,float inland,float rise)
                    {
                        int x=peak.X+sign*Mathf.RoundToInt(half*outwards);
                        int y=edge+Mathf.RoundToInt(1000*inland);
                        string key=cones.Next(5)==0 ? "LarchWide" : "FirWide";
                        float radius=PlantRadius(key,map.Scale);
                        float width=Mathf.Min((ReturnCrown-RidgePlanting.WindMargin)/radius,
                            rise*Range(1.06f,1.54f));
                        int gap=Mathf.CeilToInt(1000*(width*radius+RidgePlanting.WindMargin));
                        int dry=Mathf.Max(apron,service+gap);
                        var size=new Vector3(width,rise,width*Range(.76f,1));
                        int yaw=cones.Next(360);
                        if (Mathf.Abs(x-RidgeLayout.OriginX)<coast.SideStart+gap ||
                            !coast.Dry(x,y,dry,dry)) return;
                        // Keep the whole socket on the bench even at the
                        // steepest breaks, using the real height field.
                        int grade=map.Grade(x,y);
                        int socket=Mathf.CeilToInt(30*width);
                        for (int i=-1;i<=1;i++)
                        for (int j=-1;j<=1;j++)
                            if (Mathf.Abs(grade-map.Grade(x+i*socket,y+j*socket))>ReturnSink) return;
                        var foot=new Vector2(x,y);
                        foreach (var pos in sockets)
                            if ((pos-foot).sqrMagnitude<700*700) return;
                        sockets.Add(foot);
                        Grounded(key,x,y,yaw,size,gap,ReturnSink);
                    }
                    for (int i=0;i<13;i++)
                    {
                        float t=(i+Range(.12f,.88f))/13;
                        float across=.39f+.56f*t+.043f*Mathf.Sin(8.9f*t);
                        float back=Range(3.4f,8.3f)+3.7f*Mathf.Sin(4.3f*t);
                        float rise=Range(3.2f,8.8f)*(1-.42f*t);
                        Pine(across,back,rise);
                    }
                    // Keep the entire saddle between the quay and crest
                    // open. An isolated tall bole here cuts across the
                    // approach even when it clears the dry service apron.

                    // Continue the woodland floor out across the open shelf.
                    // The dune ends the deeper woodland tongues, not the
                    // low meadow. Wind rows break over ridges and close in
                    // hollows on both sides of the public return. No dock
                    // position enters the seed field. ObserveStrand clears
                    // the actual occupied footing and its bent service lane.
                    const int pitch=HoldingPitch/2;
                    int reach=coast.SideEnd-coast.SideStart;
                    int inlandEdge=coast.ShelfTop-RidgeCoast.Slope/2;
                    int front=edge-2*apron;
                    for (int row=inlandEdge;row>front;row-=pitch)
                    {
                        var drift=new System.Random(unchecked(row*439+climate*1697));
                        for (int column=-reach;column<reach;column+=pitch)
                        {
                            // A clipped root cannot resample another cell.
                            int radial=coast.SideStart+column+drift.Next(pitch);
                            int cx=RidgeLayout.OriginX+sign*radial;
                            int cy=row-drift.Next(pitch);
                            int seed=drift.Next();
                            if (!coast.Dry(cx,cy,pitch,pitch)) continue;
                            int h=survey.Grade(cx,cy);
                            int l=survey.Grade(cx-pitch/2,cy),r=survey.Grade(cx+pitch/2,cy);
                            int a=survey.Grade(cx,cy+pitch/2),b=survey.Grade(cx,cy-pitch/2);
                            var rise=new Vector2(r-l,b-a)/pitch;
                            float slope=rise.magnitude;
                            float pool=Mathf.Clamp((l+r+a+b-4*h)/(.4f*pitch),-1,1);
                            float x=(cx-RidgeLayout.OriginX)*.001f,z=(map.MainY-cy)*.001f;
                            float hollow=Hollow(climate,x,z);
                            float wet=Mathf.Clamp01(hollow+.31f*pool-.48f*slope);
                            // Long, torn fingers of leaf and sedge follow the
                            // bedding. Bend the shorter runs around each rise.
                            float along=(radial-coast.SideStart)*.001f;
                            float seam=Mathf.PerlinNoise(41+.064f*along+.039f*z,
                                93+.17f*z-.073f*along+2.7f*hollow);
                            float border=Mathf.Min(reach-Mathf.Abs(radial-coast.SideStart),
                                Mathf.Min(inlandEdge-cy,cy-front));
                            float mass=Smooth(.28f,.69f,.64f*seam+.36f*wet+.12f*pool)
                                *Smooth(0,apron,border)*(1-Smooth(.32f,.68f,slope));
                            // The tall windward belt stops at the dune.
                            // Broken fans of low sedge, tawny heads and
                            // flowers spread into the gaps on its seaward
                            // side. Use the cell's own seed and the same
                            // ground moisture as the soil. A rejected root
                            // cannot move its neighbours or the older shoots.
                            bool fan=cy<=coast.ShelfTop-RidgeCoast.Slope && radial<coast.SideStart &&
                                seed%6==0 && slope<.68f;
                            if (mass<.13f && !fan) continue;
                            var axis=new Vector2(sign*RidgeCoast.RockStrike,1+3*(hollow-.5f)).normalized;
                            var contour=new Vector2(rise.y,-rise.x).normalized;
                            if (Vector2.Dot(contour,axis)<0) contour=-contour;
                            axis=Vector2.Lerp(axis,contour,Smooth(.025f,.24f,slope)).normalized;
                            var cross=new Vector2(-axis.y,axis.x);
                            if (fan)
                            {
                                // Spread along the contour, turn downhill
                                // in dry gaps and leave the wet toes green.
                                float plume=Mathf.Clamp01(.42f*wet+.58f*(1-mass));
                                float sweep=(seam-.5f)*(1.8f-1.2f*slope);
                                SeedBank(cx,cy,axis*(1.8f+1.7f*plume)+cross*sweep,
                                    .93f*(2*hollow-1),.71f+.75f*plume,1-wet,null,meadow:true);
                                if (mass<.13f) continue;
                            }
                            var shoots=new System.Random(seed);
                            float Pick(float lo,float hi)=>Mathf.Lerp(lo,hi,(float)shoots.NextDouble());
                            float bend=Pick(-.95f,.95f);
                            float length=Pick(1.3f,2.4f);
                            float bloom=Pick(0,1);
                            int count=Mathf.CeilToInt(mass*Pick(4,9));
                            for (int j=0;j<count;j++)
                            {
                                float t=2*(j+Pick(.04f,.96f))/count-1;
                                float across=bend*t*t+Pick(-.58f,.58f)*mass;
                                var d=axis*(length*t)+cross*across;
                                int u=cx+Mathf.RoundToInt(1000*d.x);
                                int v=cy-Mathf.RoundToInt(1000*d.y);
                                bool outer=Mathf.Abs(u-RidgeLayout.OriginX)>coast.SideStart;
                                if (!outer && !coast.Dry(u,v,apron,apron)) continue;
                                float age=mass*(1-.71f*t*t)*Pick(.71f,1);
                                float mix=Pick(0,1);
                                string key=bloom<.21f && age>.38f && wet>.36f ? "NurseryBloom" :
                                    mix>.69f && wet<.48f ? "FieldBarley" :
                                    mix>.42f && wet>.43f ? "StrandSedge" : "NurseryGreen";
                                float width=(.72f+age)*Pick(.71f,1.16f);
                                float height=(.13f+.4f*age)*Pick(.76f,1.09f);
                                var size=MeadowCrown(key,new Vector3(width,height,width*Pick(.54f,.95f)),age);
                                // The open crossing stays below half a patrol even
                                // with a broad tuft tilted towards the camera.
                                RootOnSlope(key,u,v,shoots.Next(360),size,outer ? summit : null,
                                    false,MeadowRise*.5f);
                            }
                        }
                    }
                    // Follow the exposed outer ridge, the two lee folds
                    // and finally the low opening beside the quay. The
                    // reach is relative to the real headland, with full
                    // wind clearance from the wet cuts at every station.
                    void Verge(float outwards,float down,float dx,float dz,float bow,float width,float ripe)
                    {
                        int x=peak.X+sign*Mathf.RoundToInt(half*outwards);
                        int y=edge-Mathf.RoundToInt(1000*down);
                        SeedBank(x,y,new Vector2(sign*dx,dz),sign*bow,width,ripe,summit);
                        if (!map.Terraces) return;
                        // Gather in sheltered seams on either side of the
                        // weathered lip. Keep the rock and the launch open.
                        for (int i=-1;i<=1;i++)
                        {
                            int u=x+i*Mathf.RoundToInt(500*sign*dx);
                            int v=y-i*Mathf.RoundToInt(500*dz);
                            Copse(map,u,v,.68f,false,Pocket);
                        }
                    }
                    void Pocket(string key,int x,int y,int yaw,Vector3 size)
                    {
                        if (coast.RockRise(x,y)>0)
                            RootOnSlope(key,x,y,yaw,size,summit,true,MeadowRise*.5f);
                    }
                    Verge(.09f,8.75f,-4.9f,2.18f,1.28f,2.1f,.55f);
                    Verge(-.29f,7.3f,-2.14f,4.55f,.73f,1.58f,.36f);
                    Verge(-.49f,11.45f,-3.7f,-.64f,.83f,1.77f,.63f);
                    Verge(-.73f,6.1f,-1.75f,3.93f,-.84f,1.91f,.33f);
                    Verge(-.13f,2.55f,2.71f,2.92f,.95f,1.46f,.61f);
                    // The public apron is interrupted by oblique clefts.
                    // Follow the inward normals of those return faces only,
                    // well beyond the working strip. Wind-pruned tufts can
                    // take hold on small shelves between the tide and a
                    // raised bed. Keep a full dry root and gust allowance.
                    foreach (var cut in coast.Cuts)
                    {
                        if (cut.Region!=bank || Mathf.Max(cut.Y,cut.EndY)>=coast.BaseY) continue;
                        int r0=Mathf.Abs(cut.X-RidgeLayout.OriginX)-coast.SideStart;
                        int r1=Mathf.Abs(cut.EndX-RidgeLayout.OriginX)-coast.SideStart;
                        if (Mathf.Max(r0,r1)<=service || Mathf.Min(r0,r1)>half*2) continue;
                        var along=new Vector2(cut.EndX-cut.X,cut.EndY-cut.Y);
                        var tangent=along.normalized;
                        if (Mathf.Abs(tangent.y)<.15f) continue;
                        var inland=new Vector2(-tangent.y,tangent.x);
                        var roots=new System.Random(unchecked(cut.X*283+cut.Y*113+climate));
                        float Sprout(float a,float b)=>Mathf.Lerp(a,b,(float)roots.NextDouble());
                        var centre=new Vector2(cut.X,cut.Y)+along*Sprout(.31f,.72f);
                        float depth=Sprout(2.35f,3.29f);
                        float spread=Mathf.Min(2.5f,along.magnitude*.00067f);
                        float bias=Sprout(-.77f,.77f);
                        int count=Mathf.CeilToInt(spread*16);
                        for (int i=0;i<count;i++)
                        {
                            float t=Sprout(-1,1);
                            float lee=depth+bias*t+Sprout(-.87f,.87f)+.71f*t*t;
                            var p=centre+1000*(t*spread*tangent+lee*inland);
                            int x=Mathf.RoundToInt(p.x),y=Mathf.RoundToInt(p.y);
                            int radius=Mathf.Abs(x-RidgeLayout.OriginX)-coast.SideStart;
                            if (radius<apron || radius>2*half || coast.RockRise(x,y+service/2)<=0) continue;
                            float wet=Hollow(climate,(x-RidgeLayout.OriginX)*.001f,(map.MainY-y)*.001f);
                            float age=Mathf.Clamp01((.33f+.7f*wet)*(1-.74f*t*t)*Sprout(.64f,1.08f));
                            float mix=Sprout(0,1);
                            string key=mix<.3f && age>.29f ? "FieldBarley" :
                                mix>.84f ? "NurseryBloom" : mix>.55f ? "NurseryGreen" : "StrandSedge";
                            float wide=(.43f+.92f*age)*Sprout(.72f,1.13f);
                            float tall=(.18f+.59f*age)*Sprout(.73f,1.08f);
                            var size=MeadowCrown(key,new Vector3(wide,tall,wide*Sprout(.59f,.93f)),age);
                            PlantOnSlope(key,x,y,roots.Next(360),size,summit,true);
                        }
                    }
                }
                return;
            }
            // The working quay stops at SideStart. Its first oblique point
            // and hollow are public dry cuts, absent from the straight runs
            // seeded by Strand. Follow their actual bearings. No tree or
            // observer state enters this low, wind-pruned fringe.
            foreach (var cut in coast.Cuts)
            {
                int r0=Mathf.Abs(cut.X-RidgeLayout.OriginX),r1=Mathf.Abs(cut.EndX-RidgeLayout.OriginX);
                if (cut.Region>=RidgeMap.Banks || Mathf.Max(cut.Y,cut.EndY)>=coast.BaseY ||
                    Mathf.Min(r0,r1)<coast.SideStart ||
                    Mathf.Max(r0,r1)>coast.SideStart+RidgeCoast.DockHalf+RidgeCoast.DryLength) continue;
                var edge=new Vector2(cut.EndX-cut.X,cut.EndY-cut.Y);
                var tangent=edge.normalized;
                var inland=new Vector2(-tangent.y,tangent.x);
                int climate=map.Dress(cut.Region);
                var draw=new System.Random(unchecked(climate*577+cut.X*71+cut.Y*19));
                float Range(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
                // Fleshy shoots collect in the lee, sedges at the exposed
                // tips. Stagger the centres and bow each group inland.
                float across=Range(.16f,.84f),reach=Range(.39f,.92f)*apron;
                var centre=new Vector2(cut.X,cut.Y)+edge*across+inland*reach;
                float wet=Hollow(climate,(centre.x-RidgeLayout.OriginX)*.001f,(map.MainY-centre.y)*.001f);
                float spread=Range(1.23f,2.28f);
                float bend=Range(-1.4f,1.4f);
                float turn=Range(0,2*Mathf.PI);
                int count=Mathf.CeilToInt(2.7f*spread*spread);
                for (int j=0;j<count;j++)
                {
                    float a=turn+2.399963f*j+Range(-.31f,.31f);
                    float r=Mathf.Sqrt((j+Range(.06f,.92f))/count);
                    float cross=r*Mathf.Cos(a),tail=r*Mathf.Sin(a);
                    var pos=centre+1000*spread*(tangent*(cross+bend*tail)+inland*(1.67f*tail+.49f*cross*cross));
                    int x=Mathf.RoundToInt(pos.x),y=Mathf.RoundToInt(pos.y);
                    float shelter=Mathf.Clamp01(.54f+.43f*wet+.21f*tail);
                    float age=shelter*(1-.82f*r*r);
                    string key=age<.33f || tail<-.47f ? "StrandSedge" : "NurseryGreen";
                    float wide=(.56f+age)*Range(.96f,1.48f);
                    float rise=(.19f+age)*Range(.76f,1.19f);
                    float taper=Range(.61f,1);
                    int yaw=draw.Next(360);
                    float radius=PlantRadius(key);
                    wide=Mathf.Min(wide,(StrandRadius-RidgePlanting.WindMargin)/radius);
                    var low=MeadowCrown(key,new Vector3(wide,rise,wide*taper),age);
                    float breadth=Mathf.Lerp(low.x,wide,shelter);
                    var size=new Vector3(breadth,low.y,breadth*taper);
                    int gap=Mathf.CeilToInt(1000*(radius*size.x+RidgePlanting.WindMargin));
                    if (ReturnRoom(x,y,gap)) Grounded(key,x,y,yaw,size,gap);
                }
                var drift=(inland+tangent*bend).normalized;
                Mat(Mathf.RoundToInt(centre.x),Mathf.RoundToInt(centre.y),drift,
                    1.71f*spread,.72f+.24f*wet,true,0,0);
            }
        }

        // CU-N01 and FS-N01. Small wind-pruned colonies run inland from the
        // broken shore. Only the surveyed woodlots carry a continuous canopy.
        internal static void Riparian(RidgeMap map,RidgeCoast coast,ValleyMesh plants)
        {
            var lanes=new List<(int X,int Y,int U,int V)>();
            if (map.Estuary)
                for (int bank=0;bank<RidgeMap.Banks;bank++)
                    lanes.AddRange(map.Roads(bank));
            PlantShore(map,coast,plants,lanes);
        }

        internal static void PlantShore(RidgeMap map,RidgeCoast coast,ValleyMesh plants,
            List<(int X,int Y,int U,int V)> lanes)
        {
            int gap=Mathf.CeilToInt(StrandRadius*1000);
            int apron=RidgePier.For(map.WorldScale,map.Scale).ServiceDistance+gap;
            int dune=Dune(coast,apron);
            // Share the public lanes between all three passes. Clip to
            // their common reach before testing individual plant crowns.
            bool Lane(int x,int y,int radius)
            {
                int extent=radius+Mathf.CeilToInt(1000*Mathf.Max(ServiceWidths.x,ServiceWidths.y));
                foreach (var r in lanes)
                {
                    if (x+extent<Mathf.Min(r.X,r.U) || x-extent>Mathf.Max(r.X,r.U) ||
                        y+extent<Mathf.Min(r.Y,r.V) || y-extent>Mathf.Max(r.Y,r.V)) continue;
                    if (OnServiceLane(map,r,x,y,radius)) return true;
                }
                return false;
            }

            // Reserve the whole public lot, including where a clearing can
            // open later. Stay seaward of the seams and their approach roads.
            bool Outer(int radial,int y)=>radial>=coast.SideStart+gap || y<=dune;
            var reserve=new List<(int X,int Y,int Width,int Depth)>();
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            for(int i=0;i<map.Survey.GroveCount;i++)
            foreach (var g in map.Survey.GroveBodies(bank,i))
            {
                if(Outer(Mathf.Abs(g.X-RidgeLayout.OriginX)+g.Width+gap,g.Y-g.Depth-gap))
                    reserve.Add(g);
            }
            // The outer veins have public working faces too. Do not
            // let scrub conceal a seam even before it has been scouted.
            for(int i=0;i<map.DrySites;i++)
            {
                if (!map.CoastNode(i)) continue;
                var ore=map.Site(i);
                var size=map.Scale.DryOre(ore.Type);
                reserve.Add((ore.X,ore.Y,size.Width/2+3300,size.Depth/2+3300));
            }
            foreach(var r in coast.Rocks)
                reserve.Add(((r.L+r.R)/2,(r.T+r.B)/2,(r.R-r.L)/2,(r.B-r.T)/2));

            // Bound every posed crown at all LODs by the same wind and
            // visible-occupancy envelope as the low plants at the waterline.
            float Limit(string key)=>(StrandRadius-RidgePlanting.WindMargin)/PlantRadius(key,map.Scale);
            float green=Limit("NurseryGreen"),bloom=Limit("NurseryBloom"),sedge=Limit("StrandSedge");
            float fir=Limit("FirWide"),larch=Limit("LarchWide");
            bool meadow=LayeredGrowth(map);
            int seed=unchecked(map.Dress(0)*2347+map.Dress(1)*953+4261);
            var sites=new System.Random(seed);
            float Skew(float width)=>width*(2*(float)sites.NextDouble()-1);
            void Drift(int x,int y,Vector2 axis,bool inland)
            {
                // A clipped plant or resized pier cannot resample the coast.
                var draw=new System.Random(unchecked(seed+73*x+43*y));
                float Range(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
                var normal=new Vector2(-axis.y,axis.x);
                var p=RidgeField.World(x,y,map.Station);
                float wet=Hollow(map.Dress(x<RidgeLayout.OriginX ? 0 : 1),p.x,p.z);
                float bow=Range(-2.9f,2.9f),pitch=Range(2.2f,3.9f);
                int knots=inland ? draw.Next(4,8) : draw.Next(2,5);
                int peak=draw.Next(1,knots);
                bool flowers=draw.NextDouble()<.21f+.56f*wet;
                for(int k=0;k<knots;k++)
                {
                    float t=2f*k/(knots-1)-1;
                    var centre=axis*(t*.5f*pitch*(knots-1))+normal*(bow*(1-t*t)+Range(-.94f,.94f));
                    float strength=k==peak ? 1 : Range(.34f,.84f);
                    float span=(1.1f+1.93f*strength)*(inland ? 1 : .85f);
                    float angle=Range(0,2*Mathf.PI);
                    int count=Mathf.CeilToInt(2.2f*span*span);
                    for(int j=0;j<count;j++)
                    {
                        float turn=angle+j*2.399963f+Range(-.24f,.24f);
                        float radius=Mathf.Sqrt((j+Range(.05f,.97f))/count);
                        float side=radius*Mathf.Sin(turn);
                        var delta=centre+span*(axis*(radius*Mathf.Cos(turn))+normal*(side*.81f));
                        int u=x+Mathf.RoundToInt(delta.x*1000),v=y+Mathf.RoundToInt(delta.y*1000);
                        if(!Outer(Mathf.Abs(u-RidgeLayout.OriginX),v) || !coast.Dry(u,v,gap,gap)) continue;
                        bool taken=false;
                        foreach(var lot in reserve)
                            if(Mathf.Abs(u-lot.X)<=lot.Width+gap && Mathf.Abs(v-lot.Y)<=lot.Depth+gap)
                            { taken=true;break; }
                        if(taken) continue;

                        // One young leader and occasional smaller companions.
                        // Keep the beach and the entire service depth low.
                        bool sapling=j==0 && (k==peak || draw.Next(6)==0) && coast.Dry(u,v,apron,apron);
                        bool reed=!inland && side<-.22f && wet>.42f;
                        bool flower=flowers && side>.26f && k!=peak;
                        var (key,limit)=sapling ? wet>.5f ? ("FirWide",fir) : ("LarchWide",larch)
                            : reed ? ("StrandSedge",sedge) : flower ? ("NurseryBloom",bloom) : ("NurseryGreen",green);
                        float heart=strength*(1-.68f*radius*radius);
                        float height=sapling ? Range(2.9f,4.8f)*strength : (.34f+heart*(1.15f+.48f*wet))*Range(.78f,1.12f);
                        float width=Mathf.Min(limit,sapling ? height*Range(.96f,1.32f) : (.46f+heart)*Range(1.22f,1.81f));
                        var root=RidgeField.World(u,v,map.Station);
                        root.y=(map.Grade(u,v)-RiparianSink)*.001f;
                        var turnY=Quaternion.Euler(0,draw.Next(360),0);
                        var size=new Vector3(width,height,width*Range(.72f,1));
                        // Pruning a lane must not resample the rest of the drift.
                        if (Lane(u,v,gap)) continue;
                        if (meadow && !sapling) size=MeadowCrown(key,size,heart);
                        Vector3? bearing=null;
                        if (!FitsOutcrop(map,coast,key,u,v,gap,ref size,ref bearing)) continue;
                        if (bearing is { } up) turnY=Quaternion.FromToRotation(Vector3.up,up)*turnY;
                        plants.AddStand(key,Matrix4x4.TRS(root,turnY,size));
                    }
                }
            }

            // Cross the new return slope at a second, larger scale. Let the
            // long drifts break over the toe and trail off towards the tide.
            for(int sign=-1;sign<=1;sign+=2)
            for(int y=coast.Bottom-sites.Next(2700,9200);y>coast.BaseY;y-=sites.Next(8400,17100))
            {
                int r=sites.Next(coast.SideStart+2500,coast.SideEnd+11300);
                Drift(RidgeLayout.OriginX+sign*r,y,new Vector2(sign,Skew(1.37f)).normalized,true);
            }
            for(int x=RidgeLayout.OriginX-coast.SideStart;x<RidgeLayout.OriginX+coast.SideStart;x+=sites.Next(14300,29800))
                Drift(x,coast.BaseY+sites.Next(-15600,9300),new Vector2(Skew(1.6f),1).normalized,true);

            // The first windbreak behind the service beach follows moist
            // contours. Leave the working strand, existing fellable groves
            // and extraction shelves free. These are presentation instances.
            var timber=new System.Random(map.Dress(1)^512311);
            const int cover=(int)(ReturnCrown*1000f+.5f);
            float Cone(float span)=>(float)(timber.NextDouble()*2-1)*span;
            for(int bank=0;bank<2;bank++)
            {
                int sign=2*bank-1;
                int district=map.Dress(bank);
                for(int y=coast.BaseY+timber.Next(9000,24600);y<coast.Bottom-9000;y+=timber.Next(12700,23700))
                {
                    int d=timber.Next(7800,40100);
                    int u=RidgeLayout.OriginX+sign*(coast.SideStart+d);
                    var p=RidgeField.World(u,y,map.Station);
                    float wet=Hollow(district,p.x,p.z);
                    float scale=.86f+.54f*wet;
                    float rise=Cone(4.2f);
                    int count=timber.Next(10,24);
                    float length=timber.Next(9,18);
                    for(int k=0;k<count;k++)
                    {
                        float t=Cone(1);
                        int v=y+Mathf.RoundToInt(1000*length*t);
                        int x=u+Mathf.RoundToInt(1000*(rise*t+Cone(4.2f)+3.8f*t*t));
                        if (Mathf.Abs(x-RidgeLayout.OriginX)<coast.SideStart+cover ||
                            !coast.Dry(x,v,apron,apron)) continue;
                        bool taken=false;
                        foreach(var lot in reserve)
                            if(Mathf.Abs(x-lot.X)<=lot.Width+cover && Mathf.Abs(v-lot.Y)<=lot.Depth+cover)
                            { taken=true;break; }
                        if(taken) continue;
                        float open=1-.57f*t*t;
                        string tree=timber.Next(5)==0 ? "LarchWide" : "FirWide";
                        float radius=(ReturnCrown-RidgePlanting.WindMargin)/PlantRadius(tree,map.Scale);
                        float height=(7.6f+Cone(2.6f))*scale*open;
                        float width=Mathf.Min(radius,height*(1.33f+Cone(.32f)));
                        // Keep the two banks' established seed stream. Test
                        // clearance after consuming this tree's own draws.
                        var yaw=Quaternion.Euler(0,timber.Next(360),0);
                        var size=new Vector3(width,height,width*(.9f+Cone(.10f)));
                        if (Lane(x,v,cover)) continue;
                        var root=RidgeField.World(x,v,map.Station);
                        root.y=map.Grade(x,v)*.001f-ReturnSink/1000f;
                        plants.AddStand(tree,Matrix4x4.TRS(root,yaw,size));
                    }
                }
            }

            // Cross the actual corners on an oblique bearing. On islands the
            // longer tails meet in the sheltered interior, leaving bare points.
            foreach(var edge in coast.Shores)
            for(int at=sites.Next(18000);at<edge.Length;at+=sites.Next(12500,26600))
            {
                var (x,y)=edge.At(at).At(-sites.Next(4800,14900));
                var inward=new Vector2(-edge.DX,-edge.DY);
                var across=new Vector2(-edge.DY,edge.DX);
                Drift(x,y,(inward+across*Skew(1.62f)).normalized,false);
            }
            if (StrandWoods(map)) WoodlandFringe(map,coast,plants,reserve,apron,Lane);
        }
    }
}
