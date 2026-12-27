#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    internal static partial class ValleyTerrain
    {
        // Lateral end of the dry return. The surface and the submerged
        // continuation use the same station in survey millimetres.
        internal const int EstuaryFlank = 330000;
        private const float EstuaryFade = 56;

        // Keep a reserve inside the surveyed turning clearance. The apron
        // cut uses this same limit so no wet ledge survives across its toe.
        internal const int TalusReach = (RidgeCoast.StandOff-RidgeCoast.HullRadius)*4/5;
        internal const float StrandRadius = 1.55f;

        // The rock, ledge and planted seams share this public cross
        // section. Distances are measured from the dry bearing in metres.
        private const float StrandStep = .46f;
        private const float TalusShoulder = 3.6f;
        // CU-N01 / FS-N01. A dipping outcrop continues inland across the
        // public point. The same beds set the resistant ribs on the face
        // and the stone exposed through the soil, without raising the road.
        // The first chord ends no farther than 38.34% of the 12 m
        // return, inside the untouched five-metre quay shoulder.
        internal const float OutcropSetback=5, OutcropReach=42, OutcropDepth=15;
        internal const float BightSand=.75f; // Chart fraction that buries the last exposed stone.
        private static float OutcropExposure(float radius) =>
            Smooth(OutcropSetback,7,radius)*(1-Smooth(34,OutcropReach,radius));

        private static readonly float StrikeUnit=1/Mathf.Sqrt(RidgeCoast.RockStrike*RidgeCoast.RockStrike+1);

        // Planting and exposed shale occupy the same public rock face.
        // Signed X and Z are world metres. Measure from the true survey
        // summit, with the radial component mirrored on the east bank.
        internal const float CapeSlate=.43f;
        private const float BluffStone=.69f;
        private static float BedStrike(float radius,float advance,float slip) =>
            (RidgeCoast.RockStrike*radius+advance)*StrikeUnit+.18f*advance+.74f*slip;

        internal static float CapeSpine(float x,float z,Vector2 summit)
        {
            float rise=Mathf.Abs(x)-Mathf.Abs(summit.x),reach=z-summit.y;
            if(rise<=-18 || rise>=22 || reach<=-13 || reach>=21)return 0;
            float slip=Mathf.PerlinNoise(31+.39f*x,53+.28f*z)-.5f;
            float bed=BedStrike(rise,reach,slip);
            float toe=reach-.24f*rise+.72f*slip;
            float Rib(float centre,float tilt,float half,float first,float last)
            {
                float u=(bed-centre-tilt*reach)/half;
                float flank=Smooth(-1,-.66f,u)*(1-Smooth(.36f,1,u));
                return flank*Smooth(first,first+2.61f,toe)*(1-Smooth(last-3.1f,last,toe));
            }
            // Long resistant ridges, each exposed on a different turn of
            // the slope. The soil survives between them.
            float left=Rib(-2.1f,-.054f,2.21f,-2.4f,11.5f);
            float crest=Rib(2.31f,.069f,2.74f,-3.9f,15.9f);
            float edge=Rib(8.17f,-.10f,3.28f,-1.6f,18.7f);
            float far=Rib(12.70f,.046f,1.74f,-4.3f,12.1f);
            // Branch from the high shoulder before the bench. Leave
            // the damp channels between the strongest ribs intact.
            float wing=Rib(-4.91f,-.037f,1.62f,1.23f,10.72f);
            float spur=Rib(10.61f,.012f,1.59f,.72f,18.3f);
            float front=Mathf.Max(Mathf.Max(left,crest),Mathf.Max(edge,far));
            front=Mathf.Max(front,Mathf.Max(wing,spur));
            if(toe>=1.55f)return front;

            // Shorter sheets turn inland across the back of the spur.
            // Part them around a channel of deeper soil below the summit.
            float back=Rib(-5.76f,-.065f,1.88f,-9.67f,1.55f);
            float heel=Rib(-8.81f,.111f,1.35f,-8.68f,1.05f);
            return Mathf.Max(front,Mathf.Max(back,heel));
        }

        // On the second approach, use the surveyed crests as the
        // bedding origins. One contact shared by terrain and roots,
        // independent of observation, working sites or clearing.
        internal static bool ForeshoreSlate(RidgeMap map,RidgeCoast coast,int x,int y,out float slate)
        {
            slate=0;
            if (!map.Outcrops || y>coast.ShelfTop-RidgeCoast.Slope ||
                Mathf.Abs(x-RidgeLayout.OriginX)>=coast.SideStart) return false;
            int rise=coast.RockRise(x,y);
            if (rise<=0) return false;
            float wx=(x-RidgeLayout.OriginX)*.001f,wz=(map.MainY-y)*.001f;
            float joint=Mathf.Clamp01(Mathf.PerlinNoise(47+wx*.47f,13+wz*.47f));
            float strongest=0;
            int left=x,right=x,last=int.MaxValue;
            foreach (var peak in coast.OutcropPeaks)
            {
                if ((peak.X<RidgeLayout.OriginX)!=(x<RidgeLayout.OriginX)) continue;
                left=Mathf.Min(left,peak.X);
                right=Mathf.Max(right,peak.X);
                if (Mathf.Abs(peak.X-x)>RidgeCoast.DockHalf) continue;
                last=Mathf.Min(last,peak.Y);
                var top=new Vector2(Mathf.Abs(peak.X-RidgeLayout.OriginX)*.001f,(map.MainY-peak.Y)*.001f);
                float sheet=Bedding(wx,wz,top,joint,out float dip);
                strongest=Mathf.Max(strongest,sheet*(.68f+.32f*dip));
            }
            // Preserve damp soil between the resistant beds. As the
            // public fold rises, more of the connected stone is exposed.
            float wet=Mathf.Clamp01(Hollow(map.Dress(x<RidgeLayout.OriginX ? 0 : 1),wx,wz));
            float crown=Smooth(210,1480,rise);
            slate=Smooth(45,640,rise)*Smooth(.08f,.79f,strongest+.37f*crown-.26f*wet);
            if (map.Foreland && slate<1)
            {
                // Both flanks draining into the surveyed saddle expose
                // the same resistant stone beyond the last summit. The
                // lee retains its rooting pockets, independent of sites.
                const int stride=RidgeMap.ReliefPitch/5;
                int fall=coast.RockRise(x-stride,y)-coast.RockRise(x+stride,y);
                if(last!=int.MaxValue && fall!=0 && (fall>0 ? right>x : left<x))
                {
                    float grade=Mathf.Abs(fall)/(2f*stride);
                    float flank=Smooth(.41f,.82f,grade);
                    // Soil fills hollows running down the saddle. A
                    // resistant toe outlasts the final summit, with a
                    // broken skirt where the grade meets the road.
                    float toe=Smooth(95,710,rise);
                    float fold=Mathf.PerlinNoise(73+.23f*wz-.065f*wx,9+.13f*wx+.06f*wz);
                    float crust=fold+.24f*(joint-.5f)-.26f*(wet-.5f);
                    float wall=Smooth(.44f,.68f,crust);
                    float shoulder=Smooth(-1250,2150,last-y);
                    wall=Mathf.Max(wall,shoulder*(.66f+.33f*fold));
                    slate=Mathf.Max(slate,toe*flank*wall);
                }
            }
            return true;
        }

        // A cut can leave a narrow remainder of a broad slab. Erode
        // it to the bearing over the final metre of intact rock.
        private const float LastSpall=.53f;
        internal static float CourseHeight(float width,float height) =>
            height*Smooth(LastSpall,1.67f,width);

        private static float Bedding(float x,float z,Vector2 point,float fault,out float dip)
        {
            // A family of fractured plates strikes three metres radially
            // for one metre seaward. Carry that direction across the grade
            // and the cut. Judge distance from the public tip in metres.
            const int strike=RidgeCoast.RockStrike;
            float basis=StrikeUnit;
            float dx=Mathf.Abs(x)-point.x,dz=z-point.y;
            float along=(strike*dx+dz)*basis,across=(dx-strike*dz)*basis;
            // Two cross faults offset the same beds. Narrow seams weather
            // fastest on the low side. Taper at a cove instead of striping
            // the entire return or starting over at each survey chord.
            float joint=along+.27f*across+.64f*(fault-.5f);
            float first=Smooth(-3.6f,-2.9f,joint);
            float second=Smooth(4.8f,5.3f,joint);
            float layer=across+.57f*(1-first)-.82f*second+.47f*(fault-.5f);
            float weather=1-.37f*(4*first*(1-first))-.57f*(4*second*(1-second));
            // Split the seaward nose across strike. These two joints die
            // out before they reach the sheltered plate behind the pocket.
            float gap=Mathf.Min(Mathf.Abs(joint+1.91f),Mathf.Abs(joint-1.67f));
            float cracked=(1-Smooth(.16f,.84f,gap))*(1-Smooth(1.7f,4.8f,across));
            weather*=1-.85f*cracked;
            float strength=0,tilt=0;
            void Sheet(float u,float half,float start,float end)
            {
                if(Mathf.Abs(u)>=half || along<=start || along>=end)return;
                // A broad descending plane and a short broken scarp.
                float t=u/half;
                float edge=Smooth(-1,-.73f,t)*(1-Smooth(.48f,1,t));
                float taper=Smooth(start,start+1.24f,along)*(1-Smooth(end-1.63f,end,along));
                float weight=edge*taper;
                if(weight<=strength)return;
                strength=weight;
                tilt=Mathf.Clamp01(.54f-.64f*t);
            }
            // The prow, a split second ledge, a recessed pocket, then a
            // longer scarp. Stagger the crops across the back of the crest.
            Sheet(layer+.04f*along,1.74f,-6.3f,4.1f);
            Sheet(layer-2.95f-.12f*along,1.24f,-4.1f,9.5f);
            Sheet(layer-6.74f+.047f*along,2.13f,-8.7f,6.45f);
            Sheet(layer-9.26f-.13f*along,1.08f,5.3f,17.6f);
            Sheet(layer-10.58f+.08f*along,1.54f,-7.7f,3.1f);
            Sheet(layer-14.2f-.08f*along,2.31f,-3.8f,12.6f);
            Sheet(layer-18.5f+.1f*along,1.36f,-9.9f,6.2f);
            Sheet(layer-23.3f-.075f*along,2.72f,-11.3f,3.6f);
            Sheet(layer-25.8f+.17f*along,1.12f,3.5f,14.6f);
            Sheet(layer-11.4f-.09f*along,1.38f,16.7f,26.3f);
            Sheet(layer-16.2f+.038f*along,2.23f,12.9f,23.4f);
            dip=tilt;
            return strength*weather;
        }

        // Coordinates in survey mm. Midpoints may fall at fractional mm:
        // round only for the public grade query, never for the shared edge.
        private readonly struct FoldPoint
        {
            internal readonly int Index,Height,Depth;
            internal readonly float X,Y;
            internal readonly bool Raised;
            internal readonly byte Mineral;
            internal readonly float Shoulder;
            internal FoldPoint(int index,float x,float y,int height,bool raised,int depth=0,byte mineral=0,
                float shoulder=1)
                => (Index,X,Y,Height,Raised,Depth,Mineral,Shoulder)=(index,x,y,height,raised,depth,mineral,shoulder);
        }

        private readonly struct TidalFace
        {
            internal readonly float Fault, Bay, Run, Shoulder, Fall;
            internal TidalFace(Vector3 p,float remaining,bool weathered=true,float sand=0)
            {
                Fault=Mathf.Clamp01(Mathf.PerlinNoise(47+p.x*.47f,13+p.z*.47f));
                Bay=Mathf.SmoothStep(0,1,(Mathf.PerlinNoise(7+p.z*.14f,18+p.x*.14f)-.23f)*2);
                if (!weathered)
                {
                    Run=TalusReach*.001f*(.13f+.36f*Fault+.51f*Bay)*Mathf.Clamp01(remaining/.82f);
                    Shoulder=.14f+.42f*Fault;
                    Fall=.047f+.18f*(1-Fault);
                    return;
                }
                float seam=Mathf.PerlinNoise(84+p.x*1.43f,63+p.z*1.43f);
                // Broaden and lower the shoulder where a gravel fan
                // reaches the tide. Both roots and strata stop inside
                // the same turning allowance, including on short returns.
                float stone=.11f+.21f*Fault+.49f*Bay+.19f*seam;
                Run=TalusReach*.001f*Mathf.Clamp01(Mathf.Lerp(stone,.81f+.19f*seam,sand))*
                    Mathf.Clamp01(remaining/.82f);
                Shoulder=Mathf.Lerp(.12f+.31f*Fault+.29f*seam,.33f+.14f*seam,sand);
                Fall=Mathf.Lerp(.041f+.13f*(1-Fault)+.18f*(1-seam),.21f+.12f*(1-Fault),sand);
            }
        }

        // Irregular stands along the dry rim. Their poses depend only on the
        // public chart. An observed landing can suppress a stand temporarily.
        internal static ValleyMesh Strand(RidgeMap map,RidgeCoast coast)
        {
            var plants=new ValleyMesh();
            var random=new System.Random(map.Dress(0)+7183);
            float Range(float a,float b)=>Mathf.Lerp(a,b,(float)random.NextDouble());
            int Setback(float radius,bool fringe)=>Mathf.Max(240,Mathf.CeilToInt(1000*(radius+RidgePlanting.WindMargin))
                -(fringe ? TalusReach*4/5 : 0));
            void Plant(string key,int x,int y,float radius,float height)
            {
                var foot=RidgeField.World(x,y,map.Station);
                foot.y=coast.Grade(x,y)*.001f-.045f;
                if (map.Estuary)
                {
                    // Salt grass in the wash, broader fronds in soil held
                    // behind it. Break at bare stone, including the corners
                    // of short segments that used to force a row of ferns.
                    int bank=foot.x<0 ? 0 : 1;
                    float sand=ValleySea.Sediment(foot.x,foot.z,true);
                    float damp=Hollow(map.Dress(bank),foot.x,foot.z);
                    float bed=.6f*sand+.4f*damp;
                    float pick=Range(0,1);
                    if (bed<.19f || pick>Mathf.Lerp(.26f,1,Smooth(.15f,.56f,bed))) return;
                    bool wash=radius<.69f || height<.4f;
                    if (wash || pick>.08f+.61f*bed)
                    {
                        key="StrandSedge";
                        radius*=Range(.36f,.69f);
                    }
                    else if (key=="NurseryBloom") radius*=.61f;
                    else radius*=Range(.57f,.89f);
                    int gap=Mathf.CeilToInt((radius+RidgePlanting.WindMargin)*1000);
                    for (int index=0;index<map.Survey.GroveCount;index++)
                    foreach (var lot in map.Survey.GroveBodies(bank,index))
                        if (Mathf.Abs(x-lot.X)<=lot.Width+gap && Mathf.Abs(y-lot.Y)<=lot.Depth+gap) return;
                    var native=PlantEnvelope(key,map.Scale);
                    float across=radius/native.Radius;
                    float up=Mathf.Min(MeadowRise,height*(.46f+.42f*bed))/native.Rise;
                    var size=new Vector3(across,up,across*Range(.53f,.96f));
                    plants.AddStand(key,Matrix4x4.TRS(foot,Quaternion.Euler(0,random.Next(360),0),size));
                    return;
                }
                float width=radius/PlantRadius(key,map.Scale);
                var scale=new Vector3(width,height,width*Range(.77f,1));
                plants.AddStand(key,Matrix4x4.TRS(foot,Quaternion.Euler(0,random.Next(360),0),scale));
            }
            foreach (var edge in coast.Shores)
            {
                for (int at=220;at<edge.Length;at+=map.Estuary ? random.Next(2300,8500) : random.Next(1550,4830))
                {
                    var site=edge.At(at);
                    float hollow=Mathf.PerlinNoise((site.X-RidgeLayout.OriginX)*.000103f+31,
                        (map.MainY-site.Y)*.000103f+23);
                    bool shoulder=Mathf.Min(at,edge.Length-at)<4400;
                    if (!shoulder && hollow<.36f) continue;
                    // A low spreading fringe interrupted by deeper thickets
                    // around the returns. The seed is local to this chart.
                    float vigor=shoulder && !map.Estuary ? 1 : Mathf.SmoothStep(.2f,1,(hollow-.36f)*3.9f);
                    int count=3+Mathf.RoundToInt(vigor*random.Next(8,17));
                    int depth=random.Next(240,Mathf.RoundToInt(450+(map.Estuary ? 6200 : 3400)*vigor));
                    int drift=random.Next(-1400,1400);
                    for (int i=0;i<count;i++)
                    {
                        bool fringe=i<3;
                        string key=!fringe && random.Next(8)==0 ? "NurseryBloom" : "NurseryGreen";
                        float radius=fringe ? Range(.44f,.86f) : Range(.71f,StrandRadius-RidgePlanting.WindMargin);
                        // Roots stay on dry soil. Low leaves can trail over
                        // the cut, even in wind never beyond the wet toe.
                        int setback=Setback(radius,fringe);
                        int across=fringe ? setback+random.Next(0,310)
                            : Mathf.Max(setback,depth+random.Next(-880,1380));
                        int run=drift+random.Next(-1610,1611);
                        if (map.Estuary && !fringe)
                        {
                            // Trail oblique narrow fans up the inside bank.
                            // Bend with the return and leave the wrack exposed.
                            float t=(i-3f)/(count-3);
                            run+=Mathf.RoundToInt((2*t-1)*depth*.57f);
                            across=Mathf.Max(setback,Mathf.RoundToInt(across*(.33f+.85f*t)));
                        }
                        var (x,y)=site.At(-across,run);
                        if (!coast.Dry(x,y,setback,setback)) continue;
                        float height=fringe ? Range(.21f,.56f) : Range(.45f,.68f+vigor*.77f);
                        Plant(key,x,y,radius,height);
                    }
                }
            }
            // The last scatter step rarely coincides with a bend. Grow low
            // fans into both adjoining shoulders, using the same dry-root,
            // wind and observed-landing masks as the rest of the fringe.
            foreach (var edge in coast.Shores)
            for (int end=0;end<2;end++)
            {
                var site=edge.At(end*edge.Length);
                int count=random.Next(4,10);
                for (int i=0;i<count;i++)
                {
                    float radius=Range(.54f,1.04f);
                    int gap=Setback(radius,true);
                    int along=gap+i*random.Next(110,380);
                    var (x,y)=site.At(-gap-random.Next(16,190+i*97),end==0 ? along : -along);
                    if (coast.Dry(x,y,gap,gap))
                        Plant("NurseryGreen",x,y,radius,Range(.24f,.81f));
                }
            }
            // Each low fan starts on the same dry bearing or fracture
            // rendered by Edge. Use the chart alone, leaving the observer's
            // existing ground mask to hide plants under a known landing.
            float original=PlantRadius("StrandSedge",map.Scale);
            foreach (var edge in coast.Shores)
            {
                var end=edge.At(edge.Length);
                var a=RidgeField.World(edge.X,edge.Y,map.Station);
                var b=RidgeField.World(end.X,end.Y,map.Station);
                a.y=b.y=RidgeCoast.BankHeight*.001f;
                var normal=new Vector3(edge.DX,0,-edge.DY);
                float length=(b-a).magnitude;
                int count=Mathf.Max(1,Mathf.CeilToInt(length/StrandStep));
                float offset=Range(0,29);
                for (int k=0;k<count;k++)
                {
                    var p=Vector3.Lerp(a,b,k/(float)count);
                    float remaining=Mathf.Min(k,count-k)*length/count;
                    var cut=new TidalFace(p,remaining,sand:ValleySea.Sediment(p.x,p.z,map.Estuary));
                    float reedbed=Mathf.PerlinNoise(p.x*.121f+76+offset,p.z*.121f+21);
                    float bend=1-Mathf.SmoothStep(0,1,remaining/3.8f);
                    float mass=Mathf.SmoothStep(0,1,(reedbed+.16f*cut.Bay+.35f*bend-.55f)*3.6f);
                    if(mass<.08f) continue;
                    // Separate clumps on the crest from pockets in the
                    // stone. Even a dense bed leaves gaps at the water.
                    float hollow=Mathf.PerlinNoise(83+p.x*.89f,p.z*.89f+offset);
                    float green=Mathf.SmoothStep(0,1,(hollow-.26f)*2.3f);
                    float shelf=cut.Shoulder*cut.Run;
                    void Tuft(float reach,float fall,float height)
                    {
                        float spread=Mathf.Min(Range(.78f,1.24f)*height,
                            (TalusReach*.001f-reach-RidgePlanting.WindMargin)/original);
                        if(spread<.3f) return;
                        var foot=p+normal*reach-Vector3.up*(fall+.027f);
                        var scale=new Vector3(spread,height,spread*Range(.82f,1));
                        plants.AddStand("StrandSedge",Matrix4x4.TRS(foot,
                            Quaternion.Euler(0,random.Next(360),0),scale));
                    }
                    if (Range(0,1)<(.14f+.72f*mass)*(.42f+.58f*green))
                    {
                        float inset=Mathf.Min(.36f,remaining*.54f+.04f);
                        float tall=Range(.43f,.85f)+mass*(.24f+.5f*green);
                        Tuft(-Range(.035f,inset),0,tall);
                        if (green>.56f && remaining>.73f && Range(0,1)<mass*.64f)
                            Tuft(-Range(.42f,.83f),0,tall*Range(.48f,.76f));
                    }
                    // On a steep cut, stay on the bank. Where a ledge
                    // collects silt, seat each shorter fan in that joint.
                    if (shelf<.072f || cut.Fall>shelf*1.24f) continue;
                    float damp=Mathf.PerlinNoise(p.z*.57f+19,p.x*.57f+offset);
                    float pool=Mathf.SmoothStep(0,1,(damp-.35f)*3.2f);
                    if (Range(0,1)<(.12f+.74f*pool)*mass)
                    {
                        float t=Range(.29f,.81f);
                        Tuft(t*shelf,t*cut.Fall,Range(.52f,.86f)+.18f*pool);
                    }
                }
            }
            // The lee of each rising bed carries a continuous thicket.
            // Keep it in the observer's existing ground-cover batch.
            Headlands(map,coast,(x,y,angle,span,mass)=>
            {
                float dx=Mathf.Cos(angle),dz=Mathf.Sin(angle);
                for(int i=0;i<2+5*mass;i++)
                {
                    float across=span*Range(.27f,.83f),along=span*Range(-.81f,.79f);
                    int u=x+Mathf.RoundToInt(1000*(dx*along-dz*across));
                    int v=y-Mathf.RoundToInt(1000*(dz*along+dx*across));
                    float width=Range(.68f,StrandRadius-RidgePlanting.WindMargin);
                    int gap=Setback(width,false);
                    if(!coast.Dry(u,v,gap,gap))continue;
                    float crown=mass*Range(.86f,1.85f)*(1-.62f*Mathf.Abs(along)/span);
                    Plant("NurseryGreen",u,v,width,.61f+crown);
                }
            });
            if (map.Flanks) Riparian(map,coast,plants);
            return plants;
        }

        // FS-N01. A dipping outcrop crosses the point obliquely. Follow
        // both returns down to the water, but carry one strike upslope,
        // independent of the chart's rectangular parcels and the camera.
        private static void Headlands(RidgeMap map,RidgeCoast coast,
            System.Action<int,int,float,float,float> plate,
            System.Action<ShoreEdge,bool,float>? face=null)
        {
            var draw=new System.Random(map.Dress(1)+8723);
            float Range(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
            var returns=new Dictionary<(int,int),ShoreEdge>();
            foreach(var edge in coast.Shores)
            {
                var end=edge.At(edge.Length);
                returns[(end.X,end.Y)]=edge;
            }
            foreach(var edge in coast.Shores)
            {
                // The river inlet and the ends of the survey have their
                // own continuous profiles. Only use real two-sided turns.
                if(!returns.TryGetValue((edge.X,edge.Y),out var incoming))continue;
                bool island=edge.Region>=RidgeMap.Banks;
                float angle=Mathf.Atan2(edge.DY,-edge.DX)+Range(.51f,1.03f);
                float dx=Mathf.Cos(angle),dz=Mathf.Sin(angle);
                float length=Range(7,12)*(island ? 1.48f : 1);
                // Keep this stream identical in the strand and rock passes.
                float left=length*Range(.36f,.69f),right=length*Range(.43f,.85f);
                face?.Invoke(incoming,true,left);
                face?.Invoke(edge,false,right);
                float phase=Range(0,6);
                for(float s=1.6f;s<length;s+=Range(1.24f,2.39f))
                {
                    float t=s/length;
                    float swing=t*(1.68f*Mathf.Sin(s*.52f+phase)+Range(-.91f,.91f));
                    int x=edge.X+Mathf.RoundToInt(1000*(dx*s-dz*swing));
                    int y=edge.Y-Mathf.RoundToInt(1000*(dz*s+dx*swing));
                    float mass=(1-Smooth(.42f,1,t))*Range(.66f,1);
                    float span=Mathf.Min(s*.30f,.92f+2.47f*mass);
                    // Fractured rings span <1.37 radii on each axis. Bound
                    // the oblique footprint of the whole slab at any yaw.
                    int gap=Mathf.CeilToInt(1700*span);
                    if(!coast.Dry(x,y,gap,gap))continue;
                    plate(x,y,angle+Range(-.31f,.28f),span,mass);
                }
            }
        }

        // Guide 1.0 CU-W01 / CW-W01 and R1 CU-N01, FS-N01, CU-N11, FS-N04.
        // The shoreline is a continuous working edge. No dock, ramp, crew,
        // resource or private starting choice contributes to this geometry.
        internal static (ValleyMesh.TidalBank Bank,(string Name,ValleyMesh Geometry,bool Shadows)[] Scenery)
            Estuary(RidgeMap map,RidgeCoast coast,ValleyMesh? canopy=null,ValleySea.Chart? chart=null)
        {
            var dry=new ValleyMesh();
            var submerged=new ValleyMesh { SmoothSharedVertices=true };
            var strand=new ValleyMesh();
            var uplands=new Landscape(canopy ?? new ValleyMesh(),map.Dress(0)+9817,true);
            var wash=new Landscape(new ValleyMesh(),map.Dress(1)+9329,true,strand);
            var beachStone=map.Capes ? new Landscape(new ValleyMesh(),map.Dress(1)+13579,true,strand) : null;
            float X(int x)=>(x-RidgeLayout.OriginX)*.001f;
            float Z(int y)=>(map.MainY-y)*.001f;
            const float water=ValleyFall.Water;
            const float bench=RidgeMap.ShelfRise*.001f;
            const float lip=RidgeCoast.BankHeight*.001f;
            float flankLimit=(map.Flanks ? map.Margin : EstuaryFlank)*.001f;
            const float fade=EstuaryFade;
            const float deep=water-18;
            float mouth=Z(coast.ShelfTop);

            // Locate the two first points in the survey. Each is an
            // endpoint shared by the rising and returning arcs. Keep the
            // original chart, including its shoulder and apron, immutable.
            float sideStart=coast.SideStart*.001f;
            Vector2 westPoint=default,eastPoint=default;
            if (map.Capes)
            {
                void Tip(int x,int y)
                {
                    int offset=Mathf.Abs(x-RidgeLayout.OriginX)-coast.SideStart;
                    if (offset!=RidgeCoast.DryLength && offset!=RidgeCoast.DockHalf) return;
                    var point=new Vector2(Mathf.Abs(X(x)),Z(y));
                    // A later arc on the exposed bank can also touch
                    // the wider station. Keep the first point only.
                    if (x<RidgeLayout.OriginX)
                    {
                        if (westPoint.x==0 || point.x<westPoint.x) westPoint=point;
                    }
                    else if (eastPoint.x==0 || point.x<eastPoint.x) eastPoint=point;
                }
                foreach (var cut in coast.Cuts)
                {
                    if (cut.Region>=RidgeMap.Banks || Mathf.Max(cut.Y,cut.EndY)>=coast.BaseY)continue;
                    Tip(cut.X,cut.Y);
                    Tip(cut.EndX,cut.EndY);
                }
            }
            // Turn the same beds across the raised woodland. The real
            // public fold alone determines whether they reach the surface.
            Vector2 woodWest=default,woodEast=default,westSummit=default,eastSummit=default;
            if(map.Headlands)
            {
                Vector2 Summit(int bank)
                {
                    var peak=coast.SpurPeak(bank);
                    return new Vector2(X(peak.X),Z(peak.Y));
                }
                Vector2 Grove(Vector2 peak)
                {
                    float span=Mathf.Abs(peak.x)-sideStart;
                    return new Vector2(sideStart-span-RidgeCoast.ServiceDistance*.001f,
                        mouth+RidgeCoast.Slope*.001f);
                }
                westSummit=Summit(0);
                eastSummit=Summit(1);
                woodWest=Grove(westSummit);
                woodEast=Grove(eastSummit);
            }
            // Below the last woodland rise the same beds emerge flush
            // with the terrace. Stop before the first public working seam,
            // independent of any placed dock or observed service drive.
            var pier=RidgePier.For(map.WorldScale,map.Scale);
            int serviceDepth=pier.ServiceDistance;
            float duneEdge=map.Headlands ? Z(Dune(coast,serviceDepth+Mathf.CeilToInt(1000*StrandRadius))) : 0;
            // Leave two survey cells outside the scaled landing. The
            // signed gap saturates inland, so larger services can opt out.
            float apronGap=(serviceDepth+2*RidgeMap.ReliefPitch)*.001f;
            // On dry tag 21 only, A is exposed mineral. Preserve the
            // sounding's sediment, cover and reach in RGB. Include the
            // exact intersection points inserted by diagonal clipping.
            Color32 Deposit(float x,float z,float height,float gap,Color32 value)
            {
                if (map.Headlands && height==lip && gap>apronGap &&
                    z>=woodWest.y && z<duneEdge && Mathf.Abs(x)<sideStart-TalusShoulder)
                {
                    // Scour on the two flanks leaves room between them for
                    // deep soils. Sediment and damp hollows interrupt the
                    // stone. No extra geometry or change of ground level.
                    var shoulder=x<0 ? woodWest : woodEast;
                    float radial=Mathf.Abs(x);
                    bool flank=radial>shoulder.x;
                    const float stem=RidgeCoast.ServiceDistance*.001f;
                    var head=flank ? new Vector2(sideStart-.80f*stem,duneEdge)
                        : new Vector2(shoulder.x-.64f*stem,duneEdge-1.2f);
                    float bank=1-Smooth(4,7.7f,Mathf.Abs(radial-head.x));
                    if (bank<=0 || !coast.Dry(RidgeLayout.OriginX+Mathf.RoundToInt(x*1000),
                            map.MainY-Mathf.RoundToInt(z*1000),serviceDepth,serviceDepth)) return value;
                    float joint=Mathf.Clamp01(Mathf.PerlinNoise(47+x*.47f,13+z*.47f));
                    float plate=Bedding(x,z,head,joint,out _);
                    float hollow=Mathf.Clamp01(Hollow(map.Dress(x<0 ? 0 : 1),x,z));
                    float residue=.17f*(hollow-.5f)+.12f*(1-joint)+.11f*(value.r/255f)*(value.b/255f);
                    float span=Smooth(shoulder.y,shoulder.y+2,z)*(1-Smooth(duneEdge-4,duneEdge,z));
                    value.a=(byte)Mathf.RoundToInt(255*bank*span*Smooth(.09f,.76f,plate-residue));
                    return value;
                }
                bool lifted=map.Headlands && height>lip;
                if (!map.Capes || !lifted && (height!=lip || gap>=OutcropDepth)) return value;
                float radius=Mathf.Abs(x)-sideStart;
                if(lifted && radius<0)
                {
                    int sx=RidgeLayout.OriginX+Mathf.RoundToInt(x*1000),sy=map.MainY-Mathf.RoundToInt(z*1000);
                    if (ForeshoreSlate(map,coast,sx,sy,out float slate))
                    {
                        value.a=(byte)Mathf.RoundToInt(255*slate);
                        return value;
                    }
                    int rise=coast.RockRise(sx,sy);
                    if(rise<=0)return value;
                    float seam=Mathf.Clamp01(Mathf.PerlinNoise(47+x*.47f,13+z*.47f));
                    float shelf=Bedding(x,z,x<0 ? woodWest : woodEast,seam,out _);
                    float root=Smooth(40,740,rise)*(1-Smooth(13,24,mouth+RidgeCoast.Slope*.001f-z));
                    value.a=(byte)Mathf.RoundToInt(255*root*Smooth(.15f,.88f,shelf-.16f*(1-seam)));
                    return value;
                }
                if (radius<=OutcropSetback || radius>=OutcropReach) return value;
                var point=x<0 ? westPoint : eastPoint;
                if (point.x==0) return value;
                float inland=point.y-z;
                if (lifted ? inland<=0 || inland>=30 : Mathf.Abs(inland)>=24) return value;
                float fault=Mathf.Clamp01(Mathf.PerlinNoise(47+x*.47f,13+z*.47f));
                float bed=Bedding(x,z,point,fault,out _);
                if(map.Headlands)
                {
                    // Two linked beds crop out well behind the surf. Let
                    // them run back along the public strike. A sheared
                    // notch carries wet soil into the cleft between them.
                    float d=Mathf.Abs(x)-point.x;
                    float course=d+.29f*inland+.71f*(fault-.5f);
                    float sheath=Smooth(1.33f,4.3f,course)*(1-Smooth(10.4f,13.7f,course));
                    float spall=Smooth(12.0f,14.6f,course)*(1-Smooth(17.4f,22.8f,course));
                    float cleft=1-Smooth(.05f,.65f,Mathf.Abs(course-7.1f-.35f*inland));
                    float exposed=Mathf.Max(sheath*(1-.74f*cleft),spall*.87f);
                    bed=Mathf.Max(bed,exposed*(1-Smooth(5,11,inland))*(.61f+.27f*fault));
                    // The same resistant ridges run from the actual public
                    // summit through the outer shelf into the faulted toe.
                    // Keep the service tongue and terminal seams independent.
                    float spine=CapeSpine(x,z,x<0 ? westSummit : eastSummit);
                    float high=Smooth(0,.49f,height-lip);
                    float continuation=Mathf.Max(high,Smooth(1.3f,4.2f,d));
                    bed=Mathf.Max(bed*(1-.69f*high),spine*continuation);
                }
                if(bed<=0)return value;
                float exposure=Smooth(0,1,bed*1.34f+.31f*(fault-.5f)-.08f);
                // The strike stays in the same world plane on the rising
                // grade. Vegetation closes over its back, not its face.
                // Fines fill the level strip leading back to the quay.
                // Keep the terminal stones at the tide. The service side
                // of the point stays open independently of any observed dock.
                float lane=Smooth(.22f,1.41f,gap)*(1-Smooth(3.58f,5.46f,gap));
                exposure*=1-lane*(1-Smooth(-.8f,4.1f,Mathf.Abs(x)-point.x));
                float mantle=Smooth(8+3*fault,OutcropDepth,gap);
                if(lifted)
                    mantle=Mathf.Lerp(mantle,Smooth(22,30,inland),Smooth(0,1.12f,height-lip));
                else
                    exposure*=1-Smooth(18,24,Mathf.Abs(inland));
                value.a=(byte)Mathf.RoundToInt(255*exposure*OutcropExposure(radius)*(1-mantle));
                return value;
            }

            // Preserve every endpoint, including short returns at the back
            // of a bay. The additional rings sample the submerged cut and
            // its transition into the navigable channel, never a new wall.
            chart ??= new ValleySea.Chart(map,coast);
            var xx=chart.X;
            var yy=chart.Y;
            var band=chart.Band;
            var floor=new int[xx.Length,yy.Length];
            var beach=new int[xx.Length,yy.Length];
            bool levelBight=LevelBight(map);
            var mineral=map.Headlands || levelBight ? new byte[xx.Length,yy.Length] : null;
            float StrandDistance(int i,int j)=>Mathf.Min(Mathf.Min(18,band[i,j].Gap),
                .001f*Mathf.Max(0,Mathf.Abs(xx[i]-RidgeLayout.OriginX)-RidgeMap.ThirdHalf));
            // The sounding reaches zero at the surveyed lip. Sink the hidden
            // bed a little farther, so a corner with three zero soundings
            // cannot leave an opaque triangle coplanar with the sea.
            const float bedRecess=.13f;
            float Bed(int i,int j)=>water-Mathf.Max(bedRecess,band[i,j].Depth(ValleySea.Sounding(coast,xx[i],yy[j])));
            // The rear slopes meet the two river terraces and the inlet.
            // Shade the actual public grade. Keep a full flat lip at the
            // outer end of every slope for the dock and landing geometry.
            Vector3 FaceNormal(int x,int y)
            {
                const int sample=250;
                int dx=coast.Grade(x-sample,y)-coast.Grade(x+sample,y);
                int dz=coast.Grade(x,y+sample)-coast.Grade(x,y-sample);
                return new Vector3(dx,2*sample,dz).normalized;
            }
            // The wet face, emerged bedding and sediment bars all draw on
            // the public sand field. Expose stone on points, bury it under
            // the lee of an inlet, and dissolve it inland below the soil.
            byte Scour(float x,float z,float gap,Color32 deposit)
            {
                if(gap>=OutcropDepth)return 0;
                float fines=deposit.r/255f;
                float point=1-Smooth(.39f,.75f,deposit.g/255f);
                // A dipping ledge can survive through the sand. Break it
                // into planes at the same scale and strike as the cut.
                float strike=(Mathf.Abs(x)-RidgeCoast.RockStrike*z)*StrikeUnit;
                float fold=Mathf.PerlinNoise(23+.26f*strike,63+.088f*x+.043f*z);
                float seam=Smooth(.32f,.65f,fold+.14f*(point-.5f));
                float stone=Mathf.Max(1-Smooth(.10f,.50f+.24f*point,fines),seam*(1-.38f*fines));
                float end=Smooth(0,TalusShoulder,z-Z(coast.Bottom));
                float span=Mathf.Lerp(TalusShoulder,OutcropDepth,point*(.44f+.56f*seam));
                // The cover sample includes the inland rise. Compensate
                // for the land behind a straight beach before deciding
                // where a projecting point's bedding disappears. Keep
                // the broken beds separate with pockets of drifted sand.
                float radius=ValleySea.Shoal.Radius*.001f;
                float projection=Smooth(0,.21f,Smooth(-radius,radius,gap)-deposit.g/255f);
                float spine=Smooth(.26f,.64f,fold+.19f*projection-.12f*fines);
                float ridge=spine*Smooth(.15f,.59f,projection+.43f*point);
                span=Mathf.Max(span,Mathf.Lerp(TalusShoulder,OutcropDepth,ridge));
                stone=Mathf.Max(stone,ridge*(1-.46f*fines));
                return (byte)Mathf.RoundToInt(255*stone*end*(1-Smooth(.58f,span,gap)));
            }
            // Use the ends of real work faces to locate the exposed ribs.
            // The shoulders and drives exist in the survey, irrespective of
            // which occupant or installation a particular seat can see.
            var stations=new List<ShoreEdge>();
            if(map.Estuary)
                foreach(var e in coast.Shores)
                    if(e.Region<RidgeMap.Banks && e.Length>=2*pier.DockHalf) stations.Add(e);
            byte Escarpment(int i,int j,float h,Vector3 n,ref Color32 deposit)
            {
                int sx=xx[i],sy=yy[j];
                float x=X(sx),z=Z(sy),rise=h-lip;
                float flank=Mathf.Abs(x)-sideStart;
                float seam=Mathf.Max(flank,z-mouth);
                float gap=band[i,j].Gap;
                // Do not overpaint the individually surveyed crests, the
                // inland terrain seam, the splash line or the river shoe.
                if(seam<=0 || gap<=0 || sy>=coast.Bottom ||
                    Mathf.Abs(sx-RidgeLayout.OriginX)<=RidgeMap.ThirdHalf ||
                    sy<coast.ShelfTop && coast.RockRise(sx,sy)>0) return 0;
                float slope=Smooth(.001f,.012f,1-n.y);
                float shoulder=0,clear=1;
                Vector2 head=default;
                foreach(var e in stations)
                {
                    int dx=sx-e.X,dy=sy-e.Y;
                    int depth=-e.DX*dx-e.DY*dy;
                    if(depth<=0 || depth>pier.DryLength+RidgeCoast.Slope)continue;
                    int along=-e.DY*dx+e.DX*dy;
                    float outside=Mathf.Max(-along,along-e.Length)*.001f;
                    float inward=Mathf.Max(0,depth-pier.DryLength)*.001f;
                    // A drive can turn up to a third of its run. The
                    // maximum of smoothstep(t)/t is 9/8, so this envelope
                    // covers every service bend, including its shoulders.
                    float lane=RidgeSettlements.DriveHalfWidth+.375f*inward;
                    float offset=outside+pier.DockHalf*.001f;
                    float room=offset-Mathf.Max(map.Marine.LandingHalf*.001f,lane);
                    clear=Mathf.Min(clear,Smooth(0,TalusShoulder,room));
                    float wing=1-Smooth(TalusShoulder,OutcropDepth,Mathf.Abs(outside));
                    wing*=1-Smooth(TalusShoulder,OutcropDepth,inward);
                    if(wing<=shoulder)continue;
                    shoulder=wing;
                    int end=2*along<e.Length ? 0 : e.Length;
                    head=new Vector2(Mathf.Abs(X(e.X-e.DY*end-e.DX*pier.DryLength)),
                        Z(e.Y+e.DX*end-e.DY*pier.DryLength));
                }
                float bearing=Mathf.Max(shoulder,slope)*clear;
                if(bearing<=0)return 0;
                bearing*=Smooth(0,TalusShoulder,gap)*Smooth(0,OutcropDepth,seam)*
                    Smooth(0,OutcropDepth,(coast.Bottom-sy)*.001f);
                // Long resistant seams dip through the grade. Broad scours
                // and intersecting joints break them into descending teeth
                // and fans of fine debris. Evaluate once per chart knot.
                float r=Mathf.Abs(x);
                float u=(RidgeCoast.RockStrike*r+z)*StrikeUnit-.31f*rise;
                float v=(r-RidgeCoast.RockStrike*z)*StrikeUnit+.28f*rise;
                float fault=Mathf.PerlinNoise(71+.059f*x,13+.071f*z)-.5f;
                float bed=Mathf.PerlinNoise(17+.038f*u,59+.137f*v+.77f*fault);
                float joint=Mathf.PerlinNoise(81+.16f*u+.042f*v,41+.22f*v);
                float fines=band[i,j].Sand*(1-Smooth(OutcropDepth,ValleySea.Shoal.Radius*.001f,gap));
                float armour=bed+.38f*fault+.32f*(joint-.5f)+.12f*shoulder-.12f*fines;
                float stone=bearing*Smooth(.32f,.74f,armour);
                // A pair of ledges anchored on each real return continues
                // the folded headland section through the mixed sediment.
                if(shoulder>0)
                    stone=Mathf.Max(stone,bearing*shoulder*Bedding(x,z,head,fault+.5f,out _));
                deposit.a=(byte)Mathf.Max(deposit.a,Mathf.RoundToInt(255*stone));
                // A much smaller intact core carries geometry. The broken
                // margins use the continuous shale-to-scree material above.
                return (byte)Mathf.RoundToInt(255*Smooth(.67f,.98f,stone));
            }
            int GroundPoint(ValleyMesh tile,float x,float z,float h,float gap,Color32 deposit=default,byte scour=0)
            {
                float slope=(bench-lip)/(RidgeCoast.Slope*.001f);
                var n=h>lip ? new Vector3(0,1,slope).normalized : Vector3.up;
                if (tile==dry) deposit=Deposit(x,z,h,gap,deposit);
                if (scour>deposit.a) deposit.a=scour;
                return tile.Add(new Vector3(x,h,z),n,deposit,
                    new Vector4(gap,1,h-water,21));
            }
            float DryHeight(int x,int y)
            {
                if (map.Relief)
                {
                    int radius=Mathf.Abs(x-RidgeLayout.OriginX);
                    bool north=y==coast.ShelfTop && radius<=coast.SideStart;
                    if (north || y>=coast.ShelfTop && radius==coast.SideStart)
                    {
                        // A cut elsewhere can insert an extra line through
                        // a seam. Keep this vertex on the original straight
                        // edge, avoiding a second millimetre rounding.
                        const int pitch=RidgeMap.ReliefPitch;
                        int at=north ? x : y;
                        int rem=(at-(north ? RidgeLayout.OriginX : RidgeLayout.SouthY))%pitch;
                        if (rem<0) rem+=pitch;
                        int lo=Mathf.Max(at-rem,north ? RidgeLayout.OriginX-coast.SideStart : coast.ShelfTop);
                        int hi=Mathf.Min(at-rem+pitch,north ? RidgeLayout.OriginX+coast.SideStart : coast.Bottom);
                        if (at>lo && at<hi)
                        {
                            int a=north ? coast.Grade(lo,y) : coast.Grade(x,lo);
                            int b=north ? coast.Grade(hi,y) : coast.Grade(x,hi);
                            return Mathf.Lerp(a*.001f,b*.001f,(at-lo)/(float)(hi-lo));
                        }
                    }
                }
                return coast.Grade(x,y)*.001f;
            }
            int Sample(int i,int j,bool land)
            {
                var lookup=land ? beach : floor;
                if (lookup[i,j]!=0) return lookup[i,j]-1;
                int x=xx[i],y=yy[j];
                // Duplicate the *position* along the edge on two planes.
                // One continuous vertical face joins them. A blended water
                // triangle here would leave the last metre of a dock afloat.
                float h=land ? DryHeight(x,y) : Bed(i,j);
                float gap=land ? StrandDistance(i,j) : 0;
                var deposit=band[i,j].Deposit;
                if (levelBight && land && h==lip)
                {
                    // A level bight has no surveyed summit. Find its actual
                    // projecting shoulders by comparing the chart's land
                    // cover to a straight beach at the same inland distance.
                    // A square point at the tide has a quarter less land.
                    // Let the existing sediment tongues bury the shale.
                    var shoal=band[i,j];
                    if (shoal.Gap<OutcropDepth)
                    {
                        float straight=Smooth(-ValleySea.Shoal.Radius,ValleySea.Shoal.Radius,
                            ValleySea.Shoal.Radius-shoal.Reach);
                        float point=Smooth(0,.25f,straight-shoal.Cover);
                        float bare=1-Smooth(1-BightSand,BightSand,shoal.Sand);
                        float reach=1-Smooth(.5f*OutcropDepth,OutcropDepth,shoal.Gap);
                        // Meet the unmodified off-map beach at the south seam.
                        float end=Smooth(0,OutcropDepth,(coast.Bottom-y)*.001f);
                        deposit.a=(byte)Mathf.RoundToInt(255*point*bare*reach*end);
                        mineral![i,j]=deposit.a;
                    }
                }
                var tile=land ? dry : submerged;
                int at;
                if (land && map.Flanks && h>(map.Headlands ? lip : lip+.001f))
                {
                    var normal=FaceNormal(x,y);
                    if (map.Headlands)
                    {
                        deposit=Deposit(X(x),Z(y),h,gap,deposit);
                        mineral![i,j]=map.Estuary && deposit.a==0 ? Escarpment(i,j,h,normal,ref deposit) : deposit.a;
                    }
                    at=tile.Add(new Vector3(X(x),h,Z(y)),normal,deposit,
                        new Vector4(gap,1,h-water,21));
                }
                else
                {
                    byte scour=0;
                    if(map.Estuary && land && h==lip)
                    {
                        scour=Scour(X(x),Z(y),band[i,j].Gap,deposit);
                        byte plate=Escarpment(i,j,h,Vector3.up,ref deposit);
                        mineral![i,j]=(byte)Mathf.Max(plate,scour);
                        scour=(byte)Mathf.Max(deposit.a,scour);
                    }
                    at=GroundPoint(tile,X(x),Z(y),h,gap,deposit,scour);
                }
                lookup[i,j]=at+1;
                return at;
            }
            // Only raised dry cells need extra contacts. Keep the wet grid,
            // clipped lips, previous surveys and ordinary slopes unchanged.
            // Cache the result for each undirected edge. Adjacent triangles
            // therefore split at the very same vertex, including on a
            // diagonal or at the edge of a chart cell.
            var halves=map.Headlands ? new Dictionary<(int,int),FoldPoint>() : null;
            bool Refine(int i,int j,int a,int b,int c,int d)
            {
                bool r0=coast.RockRise(xx[i],yy[j])>0,r1=coast.RockRise(xx[i+1],yy[j])>0;
                bool r2=coast.RockRise(xx[i+1],yy[j+1])>0,r3=coast.RockRise(xx[i],yy[j+1])>0;
                // A dry terrace can carry an entire outcrop between
                // level knots. Admit the surveyed support, then test each
                // shared edge independently of the cell that reached it.
                bool approach=map.Outcrops && coast.CrossesOutcrop(xx[i],yy[j],xx[i+1],yy[j+1]);
                if(!approach && !r0 && !r1 && !r2 && !r3)return false;
                // A 70 mm chip can hide a shot that clears the crown by
                // much less. Bury the facing where both sides fall away.
                // Keep the mineral signal intact for soil and root contact.
                float Shoulder(int x,int y,int h,byte stone)
                {
                    if(!approach || !map.Foreland || stone<=255*CapeSlate)return 1;
                    const int half=RidgeMap.ReliefPitch/4;
                    int rise=Mathf.Max(coast.Grade(x-half,y),coast.Grade(x+half,y))-h;
                    return Smooth(-35,70,rise);
                }
                FoldPoint Corner(int index,int column,int row,bool raised)
                {
                    int x=xx[column],y=yy[row],h=coast.Grade(x,y);
                    byte stone=mineral![column,row];
                    return new FoldPoint(index,x,y,h,raised,0,stone,Shoulder(x,y,h,stone));
                }
                var nw=Corner(a,i,j,r0);
                var ne=Corner(b,i+1,j,r1);
                var se=Corner(c,i+1,j+1,r2);
                var sw=Corner(d,i,j+1,r3);

                // Reject a chord deviating above or below Grade by more
                // than 4 mm at its centre. The folded approach can cross
                // the chord twice. Check its quarters too and allow one
                // more halving than on the broader cape.
                const int pitch=RidgeMap.ReliefPitch/2,tolerance=4;
                bool Quarter(FoldPoint end,FoldPoint other,float x,float y)
                {
                    float wx=((end.X+x)*.5f-RidgeLayout.OriginX)*.001f;
                    float wz=(map.MainY-(end.Y+y)*.5f)*.001f;
                    int h=coast.Grade(RidgeLayout.OriginX+Mathf.RoundToInt(wx*1000),
                        map.MainY-Mathf.RoundToInt(wz*1000));
                    return Mathf.Abs(3*end.Height+other.Height-4*h)<=4*tolerance;
                }
                bool Divide(FoldPoint p,FoldPoint q,out FoldPoint mid)
                {
                    mid=default;
                    // Five halvings suffice for the 2 m grid diagonal.
                    // Bound two further turns next to an unsplit exterior
                    // edge, including nearly collinear clipped strips.
                    int depth=1+Mathf.Max(p.Depth,q.Depth);
                    if(depth>7 || !approach && !p.Raised && !q.Raised)return false;
                    float dx=q.X-p.X,dy=q.Y-p.Y;
                    float length=dx*dx+dy*dy;
                    if(length<=pitch*pitch/(approach ? 256f : 64f))return false;
                    var key=p.Index<q.Index ? (p.Index,q.Index) : (q.Index,p.Index);
                    if(halves!.TryGetValue(key,out mid))return mid.Index>=0;
                    bool crosses=approach && coast.CrossesOutcrop(
                        Mathf.FloorToInt(Mathf.Min(p.X,q.X)),Mathf.FloorToInt(Mathf.Min(p.Y,q.Y)),
                        Mathf.CeilToInt(Mathf.Max(p.X,q.X)),Mathf.CeilToInt(Mathf.Max(p.Y,q.Y)));
                    if(!crosses && (!p.Raised && !q.Raised || length<=pitch*pitch/64))return false;
                    float x=(p.X+q.X)*.5f,y=(p.Y+q.Y)*.5f;
                    float wx=(x-RidgeLayout.OriginX)*.001f,wz=(map.MainY-y)*.001f;
                    int sx=RidgeLayout.OriginX+Mathf.RoundToInt(wx*1000),sy=map.MainY-Mathf.RoundToInt(wz*1000);
                    int h=coast.Grade(sx,sy);
                    // A planar grade can still span a change from exposed
                    // bed to rooting soil. In a narrow chart strip, leaving
                    // that chord intact folds the rock up into a vertical
                    // glint. Share the contact on the same physical pitch
                    // used to sample the bluff's local slope.
                    const int contact=RidgeMap.ReliefPitch/5;
                    bool splitBed=map.Foreland && crosses && p.Raised && q.Raised &&
                        Mathf.Abs(dx)>contact && Mathf.Abs(dy)<contact &&
                        Mathf.Min(p.Mineral,q.Mineral)<=255*CapeSlate &&
                        Mathf.Max(p.Mineral,q.Mineral)>=255*BluffStone;
                    if(!splitBed && length<=pitch*pitch && Mathf.Abs(p.Height+q.Height-2*h)<=2*tolerance &&
                        (!crosses || Quarter(p,q,x,y) && Quarter(q,p,x,y)))
                    {
                        halves[key]=new FoldPoint(-1,x,y,h,false);
                        return false;
                    }
                    float u=(x-xx[i])/(xx[i+1]-xx[i]),v=(y-yy[j])/(yy[j+1]-yy[j]);
                    Color32 top=Color32.Lerp(band[i,j].Deposit,band[i+1,j].Deposit,u);
                    Color32 bottom=Color32.Lerp(band[i,j+1].Deposit,band[i+1,j+1].Deposit,u);
                    float gap=Mathf.Lerp(Mathf.Lerp(StrandDistance(i,j),StrandDistance(i+1,j),u),
                        Mathf.Lerp(StrandDistance(i,j+1),StrandDistance(i+1,j+1),u),v);
                    float level=h*.001f;
                    var tint=Deposit(wx,wz,level,gap,Color32.Lerp(top,bottom,v));
                    int index=dry.Add(new Vector3(wx,level,wz),level>lip ? FaceNormal(sx,sy) : Vector3.up,
                        tint,new Vector4(gap,1,level-water,21));
                    mid=new FoldPoint(index,x,y,h,coast.RockRise(sx,sy)>0,depth,tint.a,Shoulder(sx,sy,h,tint.a));
                    halves[key]=mid;
                    return true;
                }
                void Triangle(FoldPoint p,FoldPoint q,FoldPoint t)
                {
                    // Divide the longest failed edge first. The other
                    // half-edges remain whole until both neighbours test
                    // them. No dry triangles are placed over a cut cell.
                    bool pq=Divide(p,q,out var uv);
                    bool qt=Divide(q,t,out var vw);
                    bool tp=Divide(t,p,out var wu);
                    if(!pq && !qt && !tp)
                    {
                        dry.Face(p.Index,q.Index,t.Index);
                        if(p.Raised && q.Raised && t.Raised &&
                            (p.Mineral>255*CapeSlate || q.Mineral>255*CapeSlate || t.Mineral>255*CapeSlate))
                            uplands.Laminae(p,q,t,map.MainY,
                                p.X<RidgeLayout.OriginX ? westSummit : eastSummit,sideStart,
                                approach && map.Foreland);
                        return;
                    }
                    if(pq && qt && tp)
                    {
                        Triangle(p,uv,wu);
                        Triangle(uv,q,vw);
                        Triangle(wu,vw,t);
                        Triangle(uv,vw,wu);
                        return;
                    }
                    static float Span(FoldPoint x,FoldPoint y)
                    {
                        float u=x.X-y.X,v=x.Y-y.Y;
                        return u*u+v*v;
                    }
                    float f=pq ? Span(p,q) : 0,g=qt ? Span(q,t) : 0,h=tp ? Span(t,p) : 0;
                    if(f>=g && f>=h) { Triangle(p,uv,t); Triangle(uv,q,t); }
                    else if(g>=h) { Triangle(q,vw,p); Triangle(vw,t,p); }
                    else { Triangle(t,wu,q); Triangle(wu,p,q); }
                }
                if(Mathf.Abs(nw.Height-se.Height)>Mathf.Abs(ne.Height-sw.Height))
                {
                    Triangle(ne,se,sw);
                    Triangle(ne,sw,nw);
                }
                else
                {
                    Triangle(nw,ne,se);
                    Triangle(nw,se,sw);
                }
                return true;
            }
            var rimTop=new int[chart.Seam.Count];
            var rimBed=new int[chart.Seam.Count];
            var rimStone=map.Estuary ? new byte[chart.Seam.Count] : null;
            int Point(int k,bool land)
            {
                if (k>=0) return Sample(k%xx.Length,k/xx.Length,land);
                int index=~k;
                var ring=land ? rimTop : rimBed;
                if (ring[index]==0)
                {
                    var p=chart.Seam[index];
                    var a=band[p.A%xx.Length,p.A/xx.Length].Deposit;
                    var b=band[p.B%xx.Length,p.B/xx.Length].Deposit;
                    var deposit=Color32.Lerp(a,b,p.T);
                    byte scour=0;
                    if(land && rimStone!=null)rimStone[index]=scour=Scour(p.X,p.Z,0,deposit);
                    ring[index]=GroundPoint(land ? dry : submerged,p.X,p.Z,
                        land ? lip : water-bedRecess,0,deposit,scour)+1;
                }
                return ring[index]-1;
            }
            void Polygon(int[] loop,bool land)
            {
                FoldPoint Knot(int k)
                {
                    if(k>=0)
                    {
                        int i=k%xx.Length,j=k/xx.Length;
                        return new FoldPoint(beach[i,j]-1,xx[i],yy[j],coast.Grade(xx[i],yy[j]),
                            false,mineral:mineral![i,j]);
                    }
                    var p=chart.Seam[~k];
                    return new FoldPoint(rimTop[~k]-1,RidgeLayout.OriginX+p.X*1000,map.MainY-p.Z*1000,
                        RidgeCoast.BankHeight,false,mineral:rimStone![~k]);
                }
                int root=Point(loop[0],land);
                var tile=land ? dry : submerged;
                for (int k=2;k<loop.Length;k++)
                {
                    int b=Point(loop[k-1],land),c=Point(loop[k],land);
                    if (root==b || root==c || b==c)continue;
                    tile.Face(root,b,c);
                    if(map.Estuary && land)
                    {
                        var u=Knot(loop[0]); var v=Knot(loop[k-1]); var w=Knot(loop[k]);
                        if(u.Height==RidgeCoast.BankHeight && v.Height==u.Height && w.Height==u.Height)
                            wash.Laminae(u,v,w,map.MainY,Vector2.zero,sideStart,false,terrace:true);
                    }
                }
            }
            // Clip the same cleaved plates as the raised survey to the
            // actual dry triangles, including ordinary rising shoulders.
            // Keep them in the apron-cut batch. Refined crowns own their
            // own contacts. The original bights use level squares alone.
            void Shale(int i,int j)
            {
                var stone=mineral!;
                if (stone[i,j]<=255*CapeSlate && stone[i+1,j]<=255*CapeSlate &&
                    stone[i+1,j+1]<=255*CapeSlate && stone[i,j+1]<=255*CapeSlate) return;
                FoldPoint Corner(int u,int v)=>new FoldPoint(beach[u,v]-1,xx[u],yy[v],
                    coast.Grade(xx[u],yy[v]),false,mineral:stone[u,v]);
                var a=Corner(i,j); var b=Corner(i+1,j);
                var c=Corner(i+1,j+1); var d=Corner(i,j+1);
                if(a.Height!=RidgeCoast.BankHeight || b.Height!=a.Height ||
                    c.Height!=a.Height || d.Height!=a.Height)
                {
                    if(!map.Estuary)return;
                    // Match SlopeFace in rendered metres, even for a tie
                    // after millimetre rounding. Avoid the split joins
                    // where DryHeight interpolates the inland boundary.
                    if(yy[j]==coast.ShelfTop || yy[j+1]==coast.ShelfTop ||
                        Mathf.Abs(xx[i]-RidgeLayout.OriginX)==coast.SideStart ||
                        Mathf.Abs(xx[i+1]-RidgeLayout.OriginX)==coast.SideStart)return;
                    if(Mathf.Abs(a.Height*.001f-c.Height*.001f)>Mathf.Abs(b.Height*.001f-d.Height*.001f))
                        (a,b,c,d)=(b,c,d,a);
                }
                wash.Laminae(a,b,c,map.MainY,Vector2.zero,sideStart,false,terrace:map.Estuary);
                wash.Laminae(a,c,d,map.MainY,Vector2.zero,sideStart,false,terrace:map.Estuary);
            }
            for (int j=0;j<yy.Length-1;j++)
            for (int i=0;i<xx.Length-1;i++)
            {
                // South of the inlet the survey's central dry rectangle
                // masks shipping only. The original land and river own it.
                if (map.Flanks && yy[j]>=coast.ShelfTop &&
                    xx[i]>=RidgeLayout.OriginX-coast.SideStart && xx[i+1]<=RidgeLayout.OriginX+coast.SideStart) continue;
                if (chart.Split(i,j,out var cell))
                {
                    Polygon(cell.Land,true);
                    Polygon(cell.Sea,false);
                    continue;
                }
                bool land=chart.Dry[i,j];
                var surface=land ? dry : submerged;
                int a=Sample(i,j,land),b=Sample(i+1,j,land);
                int c=Sample(i+1,j+1,land),d=Sample(i,j+1,land);
                if(land && map.Headlands && yy[j]<coast.ShelfTop &&
                    yy[j+1]>coast.ShelfTop-coast.MaximumNorthSlope && Refine(i,j,a,b,c,d))continue;
                if (land && (levelBight || map.Estuary)) Shale(i,j);
                if (land && map.Relief) surface.SlopeFace(a,b,c,d);
                // ValleySea traverses this chart in reverse row order.
                // Keep the same southwest-to-northeast diagonal so the
                // interpolated sounding follows the submerged triangle.
                else if (!land) surface.Face(d,a,b,c);
                else surface.Face(a,b,c,d);
            }

            // A slanting return can shelter a thicker buttress than a
            // straight quay. Certify an entire station interval, including
            // either neighbouring triangle, against each working edge.
            float rear=pier.DryLength*.001f,half=pier.DockHalf*.001f;
            float wetLength=pier.WetLength*.001f;
            float backRadius=Mathf.Sqrt(rear*rear+half*half);
            float bodyRadius=Mathf.Sqrt(wetLength*wetLength+half*half);
            float margin=(map.Marine.StandOff-map.Marine.HullRadius)*.001f;
            bool OpenReturn(Vector3 p,float spanX,float spanZ)
            {
                // The cardinal landing strip ends inside the original
                // edge. A rotated dock can extend beyond the end. Outside
                // the back radius, only a forward-pointing wing could
                // reach the return. Its opposite dry corner must still
                // bear on land. If the opposite end is close, decline.
                foreach(var edge in coast.Shores)
                {
                    float x=p.x-X(edge.X),z=p.z-Z(edge.Y);
                    float at=-edge.DY*x-edge.DX*z;
                    float front=edge.DX*x-edge.DY*z;
                    float length=edge.Length*.001f;
                    float pad=edge.DY==0 ? spanX : spanZ;
                    float gap=Mathf.Max(-at,at-length)-(edge.DY==0 ? spanZ : spanX);
                    float nearest=Mathf.Max(0,Mathf.Abs(front)-pad);
                    if(nearest>Mathf.Max(bodyRadius,map.Marine.LandingDepth*.001f))continue;
                    if(gap<=0)return false;
                    if(gap*gap+nearest*nearest>bodyRadius*bodyRadius)continue;
                    if(edge.DY!=-1 || gap<=backRadius || length-(bodyRadius-gap)<=backRadius)return false;
                    // Even using the full dry length (the validator starts
                    // at half), a larger tangent would put a dry corner
                    // through the working face. Bound the whole wing at
                    // this outward distance, including heading rounding.
                    float tangent=(rear+.01f)/half;
                    if(gap<=backRadius+.02f+tangent*Mathf.Max(0,front+pad))return false;
                }
                return true;
            }

            // A free return can abut a ramp station without crossing it.
            // Keep the entire beam at every legal centre, not just the
            // nearest known landing. Never consult crew or docking state.
            int beamWidth=RidgeCoast.HullBeam/2;
            if(map.WorldScale)
                foreach(var hull in map.Scale.All)
                    if(hull.Kind==Hull.Ferry)beamWidth=Mathf.Max(beamWidth,hull.HalfX);
            float rampWing=(map.Marine.LandingHalf-beamWidth)*.001f;
            bool ClearRamp(Vector3 p,float spanX,float spanZ)
            {
                foreach(var edge in coast.Shores)
                {
                    if(edge.Length<2*map.Marine.LandingHalf)continue;
                    float x=p.x-X(edge.X),z=p.z-Z(edge.Y);
                    float front=edge.DX*x-edge.DY*z;
                    float pad=edge.DY==0 ? spanX : spanZ;
                    if(front+pad<0 || front-pad>map.Marine.LandingDepth*.001f)continue;
                    float at=-edge.DY*x-edge.DX*z;
                    float along=edge.DY==0 ? spanZ : spanX;
                    if(at+along>=rampWing && at-along<=edge.Length*.001f-rampWing)return false;
                }
                return true;
            }

            // Carry fractured courses around the other points in their own
            // tangent frame. Both ends of every projected parcel stay in the
            // cut's open wet triangle. Convexity then protects all facets,
            // including on narrow opposing chords inside a creek.
            void ShoalBeds(Vector3 start,Vector3 finish,Vector3 normal,float length,bool working)
            {
                var tangent=Vector3.Cross(Vector3.up,normal);
                float support=(map.Marine.StandOff*(Mathf.Abs(normal.x)+Mathf.Abs(normal.z))-
                    map.Marine.HullRadius)*.001f;
                var corner=new Vector3(normal.x>0 ? Mathf.Max(start.x,finish.x) : Mathf.Min(start.x,finish.x),
                    lip,normal.z>0 ? Mathf.Max(start.z,finish.z) : Mathf.Min(start.z,finish.z));
                float Room(Vector3 p) => working ? TalusReach*.001f :
                    Mathf.Min((corner.x-p.x)/normal.x,(corner.z-p.z)/normal.z)-.025f;
                if(working && rampWing>LastSpall+.12f)
                {
                    // At either end of a working station, turn the beds
                    // towards the first possible ferry beam. Split these
                    // independently of the joints below the gangway.
                    float wing=Mathf.Min(rampWing-.085f,length*.5f);
                    const float run=TalusReach*.001f-.018f;
                    for(int i=0;i<2 && wing>LastSpall;i++)
                    {
                        var a=i==0 ? start+tangent*.04f : finish-tangent*wing;
                        var b=i==0 ? start+tangent*wing : finish-tangent*.04f;
                        var pad=(b-a)*.5f;
                        if(!ClearRamp((a+b+normal*run)*.5f,
                            .025f+Mathf.Abs(pad.x)+.5f*run*Mathf.Abs(normal.x),
                            .025f+Mathf.Abs(pad.z)+.5f*run*Mathf.Abs(normal.z))) continue;
                        wash.FaultBed(a,b,i==0 ? run : run*.72f,i==0 ? run*.66f : run,
                            CourseHeight(wing-.04f,.53f),i==0 ? -.37f : .24f,.36f+.21f*i,0,1,false,true,normal);
                    }
                }
                void Fracture(Vector3 a,Vector3 b,float joint)
                {
                    float width=Vector3.Dot(b-a,tangent);
                    var centre=(a+b)*.5f;
                    float fines=ValleySea.Sediment(centre.x,centre.z,true);
                    float strength=1-Smooth(.18f,.83f,fines);
                    float bed=Mathf.PerlinNoise(49+centre.x*.13f,18+centre.z*.17f);
                    float mass=Mathf.Max(.23f+.47f*bed,strength*(.56f+.44f*bed));
                    float limit=Mathf.Min(support-.06f,1.05f+3.66f*mass);
                    float left=Mathf.Min(limit,Room(a)),right=Mathf.Min(limit,Room(b));
                    if(Mathf.Max(left,right)<.26f)return;
                    left=Mathf.Max(0,left);
                    right=Mathf.Max(0,right);
                    // Only the free shoulder can stand above the landing
                    // bearing. The lower blades yield to every apron cut.
                    float reach=Mathf.Max(left,right);
                    var pad=(b-a)*.5f;
                    var mid=centre+normal*(.5f*reach);
                    float spanX=.05f+Mathf.Abs(pad.x)+.5f*reach*Mathf.Abs(normal.x);
                    float spanZ=.05f+Mathf.Abs(pad.z)+.5f*reach*Mathf.Abs(normal.z);
                    bool clear=ClearRamp(mid,spanX,spanZ);
                    float rise=-.013f-.16f*(1-mass);
                    if(clear)
                        rise=CourseHeight(width,Mathf.Min(.91f*reach,.37f+1.92f*mass));
                    else
                    {
                        left=Mathf.Min(left,TalusReach*.001f);
                        right=Mathf.Min(right,TalusReach*.001f);
                    }
                    float dip=(joint>.49f ? 1 : -1)*(.26f+.23f*bed);
                    float seam=.24f+.53f*joint;
                    wash.FaultBed(a,b,left,right,rise,dip,seam,0,1,false,true,normal);
                    // Scatter stays on the shelf, rooted in the same
                    // rock beneath a full draft, never in the channel.
                    if(reach>1 && clear)
                        wash.FaultBed(a+normal*(left*.62f),b+normal*(right*.62f),
                            left*.38f,right*.38f,.10f+.45f*bed,-dip,1-seam,0,1,true,false,normal);
                }
                // An eroded shoulder can be several metres thick halfway
                // along a short cut but almost disappear at both ends.
                // The outer corner projected onto the actual shore is
                // the break between its two limiting planes. Seat two
                // interlocking facets there instead of bridging the bay
                // with the thinner of the two ends. Each still has its
                // own ramp, turning and surveyed wet-triangle checks.
                float apex=Vector3.Dot(corner-start,tangent);
                float inset=working ? .025f : Mathf.Min(.53f,.19f*length);
                for(float at=inset;at<length-LastSpall;)
                {
                    var a=start+tangent*at;
                    float joint=Mathf.PerlinNoise(71+a.z*.32f,13+a.x*.31f);
                    float width=Mathf.Min(length-at-inset,2.49f+5.73f*joint);
                    if(width<LastSpall)break;
                    float along=apex-at;
                    at+=width*(.71f+.38f*joint);
                    var b=a+tangent*width;
                    if(!working && along>LastSpall && width-along>LastSpall)
                    {
                        var knuckle=start+tangent*apex;
                        float depth=Mathf.Min(support-.06f,Room(knuckle));
                        if(depth>Mathf.Max(Room(a),Room(b))+LastSpall)
                        {
                            Fracture(a,knuckle,joint);
                            Fracture(knuckle,b,1-joint);
                            continue;
                        }
                    }
                    Fracture(a,b,joint);
                }
            }

            // Keep the dry bearing coincident with its survey and round the
            // shoulder below it. Fade to zero runout at every return, then
            // continue below the lowest wave into the sampled bed.
            void Edge(Vector3 start,Vector3 finish,Vector3 normal,bool tidal=false,bool talus=true,
                bool folded=false,bool junction=false,bool estuarine=false)
            {
                float length=(finish-start).magnitude;
                int count=Mathf.Max(1,Mathf.CeilToInt(length/(tidal ? StrandStep : .83f)));
                int last=0;
                var point=start.x<0 ? westPoint : eastPoint;
                bool exposed=folded && point.x>0 && normal.z>0 &&
                    Mathf.Min(Mathf.Abs(start.x),Mathf.Abs(finish.x))<sideStart+OutcropReach &&
                    Mathf.Min(Mathf.Abs(start.z-point.y),Mathf.Abs(finish.z-point.y))<24;
                bool head=exposed && map.Headlands;
                // The first chord turns out of the quay. Its dry seam
                // and occupancy stay exact. The wet rock shares the
                // bedding of the raised cape, even here at low relief.
                bool bedded=head || map.Headlands && junction && !talus && normal.z>0;
                // Sailing uses a closed square swept over the cut. Erode
                // each separating axis by the real turning circle. X stays
                // on the chord. Z is limited by its forward corner as well
                // as the diagonal. The original run remains the fallback.
                float support=bedded ? (map.Marine.StandOff*(normal.z+Mathf.Abs(normal.x))-
                    map.Marine.HullRadius)*.001f/normal.z : 0;
                if(bedded)
                {
                    // Intersect each bedding parcel with one surveyed cut.
                    // X and forward reach vary linearly along the chord.
                    // The far edge stays inside all three separating axes
                    // at both ends, hence everywhere on each planar face.
                    int side=start.x<0 ? -1 : 1;
                    float lo=Mathf.Min(Mathf.Abs(start.x),Mathf.Abs(finish.x))-point.x;
                    float hi=Mathf.Max(Mathf.Abs(start.x),Mathf.Abs(finish.x))-point.x;
                    Vector3 At(float t)=>Vector3.Lerp(start,finish,
                        (side*(point.x+t)-start.x)/(finish.x-start.x));
                    float Limit(Vector3 p)=>Mathf.Min(support,
                        margin+Mathf.Max(start.z,finish.z)-p.z)-.06f;
                    void Parcel(float from,float to,float depth,float rise,float dip,float split,
                        bool toe=false,bool linked=false)
                    {
                        float a=Mathf.Max(lo,from),b=Mathf.Min(hi,to);
                        if(toe)a=Mathf.Max(a,sideStart+OutcropSetback-point.x);
                        if(b-a<(toe ? .31f : LastSpall))return;
                        // The high course requires the entire footprint
                        // beyond the protected loading and rotating envelope.
                        float room=sideStart+backRadius+.27f-point.x;
                        if(a<room && b-room>1.08f && rise>.44f)a=room;
                        var x=At(a);
                        var y=At(b);
                        float left=Mathf.Min(depth,Limit(x)),right=Mathf.Min(depth,Limit(y));
                        float low=Mathf.Min(x.z,y.z),high=Mathf.Max(x.z+left,y.z+right);
                        var mid=new Vector3((x.x+y.x)*.5f,lip,(low+high)*.5f);
                        bool open=OpenReturn(mid,.05f+.5f*Mathf.Abs(x.x-y.x),.05f+.5f*(high-low));
                        if(!open)
                        {
                            const float reach=TalusReach*.001f-.025f;
                            left=Mathf.Min(reach,left);
                            right=Mathf.Min(reach,right);
                            rise=Mathf.Min(rise,.26f);
                            dip=Mathf.Clamp(dip,-.105f,.105f);
                        }
                        // A last fraction of a course clipped by a knot
                        // must run out, never turn into a standing tooth.
                        // Keep compact stones nested within the very same
                        // convex turning reserve, seaward of the upper bed.
                        if(toe)
                        {
                            // The outer chips sit on the inundated part of
                            // the same foot. Leave a water-filled fracture
                            // between them and the tall, sheltered slabs.
                            float heel=open ? .56f : .32f;
                            x.z+=heel*left;
                            y.z+=heel*right;
                            left*=1-heel;
                            right*=1-heel;
                        }
                        else rise=CourseHeight(b-a,rise);
                        if(x.x>y.x) { (x,y)=(y,x); (left,right)=(right,left); }
                        float Phase(Vector3 p)=>(Mathf.Abs(p.x)-point.x-from)/(to-from);
                        beachStone!.FaultBed(x,y,left,right,rise,dip,split,Phase(x),Phase(y),
                            toe,linked);
                    }
                    // The toe of the fold runs beneath the working
                    // shoulder. Low blades rise out of the tide, with
                    // alternating buried ends and narrow channels between.
                    // Locate the landward end by the actual quay turn.
                    float turnStart=sideStart-point.x;
                    Parcel(turnStart+.06f,turnStart+1.97f,.51f,.12f,.31f,.46f);
                    Parcel(turnStart+1.58f,turnStart+4.85f,.52f,.14f,.38f,.28f);
                    Parcel(turnStart+4.61f,turnStart+6.72f,.50f,.20f,-.21f,.78f);
                    Parcel(turnStart+6.28f,turnStart+9.83f,.53f,.24f,.37f,.63f);
                    Parcel(-3.49f,-.78f,.50f,.16f,.32f,.81f);
                    Parcel(-1.02f,2.06f,.51f,.23f,.42f,.43f);

                    // Massive dipping ribs stand behind an overlapping
                    // lower course. Only OpenReturn can admit their throw.
                    Parcel(1.02f,10.33f,1.55f,1.52f,.44f,.32f,linked:true);
                    Parcel(4.51f,11.82f,2.42f,1.14f,.38f,.79f,linked:true);
                    Parcel(8.63f,15.68f,1.68f,.90f,.41f,.46f);
                    Parcel(12.81f,17.44f,2.38f,1.34f,.47f,.22f);
                    Parcel(15.32f,20.23f,1.82f,.89f,-.24f,.55f);
                    Parcel(17.09f,23.74f,1.71f,.85f,.26f,.65f);

                    // Spalls inherit the parent chord and turn envelope.
                    // Their height is relative to the water, so the lowest
                    // disappear in the chop while the others stand proud.
                    Parcel(-5.76f,-5.13f,.51f,.23f,-.32f,.67f,true);
                    Parcel(-5.29f,-4.42f,.53f,.35f,.19f,.44f,true);
                    Parcel(-3.73f,-2.81f,.53f,.41f,.37f,.23f,true);
                    Parcel(-2.71f,-2.14f,.50f,.25f,-.24f,.54f,true);
                    Parcel(-2.16f,-1.48f,.53f,.36f,-.27f,.29f,true);
                    Parcel(.56f,1.25f,.52f,.28f,-.23f,.75f,true);
                    Parcel(1.39f,2.68f,.53f,.42f,.33f,.19f,true);
                    Parcel(2.72f,3.25f,.52f,.22f,.16f,.58f,true);
                    Parcel(3.82f,5.52f,2.86f,.58f,-.17f,.41f,true);
                    Parcel(5.39f,6.43f,2.83f,.77f,.18f,.68f,true);
                    Parcel(6.82f,8.43f,2.37f,.55f,.37f,.47f,true);
                    Parcel(8.22f,8.91f,1.86f,.25f,-.22f,.19f,true);
                    Parcel(9.53f,10.66f,2.54f,.43f,-.37f,.71f,true);
                    Parcel(10.52f,11.16f,1.85f,.22f,-.33f,.36f,true);
                    Parcel(12.1f,13.67f,1.86f,.35f,.41f,.52f,true);
                }
                else if(estuarine) ShoalBeds(start,finish,normal,length,talus);
                for (int k=0;k<=count;k++)
                {
                    var p=Vector3.Lerp(start,finish,k/(float)count);
                    float remaining=Mathf.Min(k,count-k)*length/count;
                    float sand=tidal ? ValleySea.Sediment(p.x,p.z,map.Estuary) : 0;
                    var cut=new TidalFace(p,remaining,tidal,sand);
                    float fault=cut.Fault, bay=cut.Bay, run=cut.Run;
                    // At the turn the same rock continues behind the toe
                    // stones. Keep the sand on the dry bearing and wash it
                    // down into the pockets, away from the exposed face.
                    float turn=junction ? 1-Smooth(0,TalusShoulder,Mathf.Abs(Mathf.Abs(p.x)-coast.SideStart*.001f)) : 0;
                    var course=Vector3.zero;
                    bool upperCourse=false;
                    float bearing=run;
                    int stationSize=0;
                    int V(float reach,float level,float shade,float rake,bool inland=false,float deposit=1)
                    {
                        stationSize++;
                        byte tone=(byte)(shade*(106+54*fault));
                        var q=new Vector3(p.x,level,p.z)+
                            (upperCourse ? course*reach : normal*(reach*run));
                        var facing=((inland ? -normal : normal)+Vector3.up*(rake*bearing)).normalized;
                        return strand.Add(q,facing,new Color32(tone,tone,tone,0),
                            new Vector4(sand*deposit,0,level-water,21));
                    }
                    int top;
                    float toe=1,bedFoot=0;
                    float mass=0,breakage=0;
                    if(bedded)
                    {
                        // Keep the survey at the dry bearing. A narrow
                        // weathered foot joins the backs of the larger
                        // masses wherever the return exposes them.
                        float rock=Smooth(.27f,.73f,fault+.16f*(bay-.5f));
                        float u=Mathf.Abs(p.x)-point.x;
                        float plate=Bedding(p.x,p.z,point,fault,out float dip);
                        float prow=1-Smooth(.24f,1.82f,Mathf.Abs(u));
                        mass=Mathf.Max(prow,Mathf.Max(.85f*plate,.67f*rock));
                        breakage=.23f*fault+.36f*dip+.41f*mass;
                        toe=.35f+.34f*rock;
                        bedFoot=plate;
                        upperCourse=true;
                        float radius=Mathf.Abs(p.x)-sideStart;
                        float taper=Smooth(0,.85f,radius)*(1-Smooth(34,OutcropReach,radius))*
                            (1-Smooth(21,24,Mathf.Abs(p.z-point.y)));
                        // The two cuts share one resistant brow at the
                        // point. Continue it across the knot in survey Z,
                        // independent of either chord's normal or runout.
                        // Rejoin the eroded foot below the fracture.
                        float foot=TalusReach*.001f*taper*Mathf.Lerp(.12f,.56f,rock);
                        float lipRock=prow*(u<0 ? 1-Smooth(.18f,1.26f,-u) : 1);
                        float shoulder=Smooth(1.12f,3.62f,u)*(1-Smooth(17,24,u));
                        float shale=Mathf.Lerp(.48f,.83f,breakage);
                        float shelf=Mathf.Max(lipRock,shoulder*shale);
                        bearing=Mathf.Lerp(foot,.92f*TalusReach*.001f,shelf);
                        course=Vector3.forward*bearing;
                        float sandLine=.11f+.43f*(1-rock);
                        float brow=Mathf.Lerp(p.y-.085f-.23f*(1-rock),p.y+.21f+.038f*dip,lipRock);
                        brow=Mathf.Lerp(brow,p.y+.13f+.125f*breakage,shoulder);
                        top=V(0,p.y,.74f,.75f+5*shelf);
                        V(Mathf.Lerp(.18f,.89f,shelf),brow,.63f+.42f*shelf,
                            .56f+1.72f*shelf,deposit:sandLine*(1-shelf));
                        V(.07f+.44f*shelf,water+.19f+.19f*bay,.42f,-.54f,deposit:sandLine);
                        bearing=foot;
                        course=Vector3.forward*foot;
                        V(.89f,water+.02f+.19f*rock,.85f,2.9f);
                    }
                    else if (folded)
                    {
                        // CU-N01 / FS-N01. Roll the exposed bed up from the
                        // surveyed bearing. Retain the compact runout
                        // unless the public return shelters a larger face.
                        float bed=Smooth(.25f,.68f,fault+.17f*(bay-.5f)-.10f*sand);
                        float grain=Smooth(.24f,.76f,Mathf.PerlinNoise(89+p.z*1.13f,43+p.x));
                        float spur=Smooth(.32f,.69f,.51f*grain+.49f*fault);
                        float rise=.015f+.31f*spur+.10f*bed;
                        float ridge=.16f+.17f*grain;
                        float fines=1-.88f*spur;
                        float joint=.09f+.74f*(1-grain);
                        float side=Mathf.Abs(p.x)-sideStart;
                        float influence=exposed ? OutcropExposure(side)*(1-Smooth(18,24,Mathf.Abs(p.z-point.y))) : 0;
                        float dip=0;
                        float plate=influence>0 ? Bedding(p.x,p.z,point,fault,out dip) : 0;
                        float stone=plate*influence;
                        float wear=1-stone;
                        bedFoot=stone;
                        float shoulder=p.y-cut.Fall;
                        float spray=water+.10f+.23f*bay*(1-sand);
                        float pocket=Smooth(.29f,.73f,.68f*(1-fault)+.32f*bay);
                        float washLine=.63f+.15f*bed-.35f*pocket;
                        float peak=Mathf.Lerp(p.y-.18f*cut.Fall,p.y+rise,Smooth(0,.82f,remaining));
                        if (influence>0)
                        {
                            // A chart knot is not a cleft. At each joint
                            // both upper sections advance along +Z to
                            // the same station, inside the turning reserve.
                            // Retreat the fines into the recessed cuts.
                            float projection=TalusReach*.001f*(.17f+.77f*plate+.05f*grain);
                            upperCourse=true;
                            course=Vector3.Lerp(normal*run,Vector3.forward*projection,influence);
                            bearing=course.magnitude;
                            peak=Mathf.Lerp(peak,p.y+.012f+.015f*grain+
                                plate*(.16f+.23f*dip),influence);
                            ridge=Mathf.Lerp(ridge,.22f+.10f*grain+.34f*plate,influence);
                            fines=Mathf.Lerp(fines,.035f+.94f*wear,influence);
                        }
                        // Split the crest normals at the fracture. The
                        // crown breaks back into two offset courses, with
                        // a chipped bedding joint beneath the upper plate.
                        float brow=Mathf.Lerp(peak,shoulder,Mathf.Lerp(.17f+.11f*grain,.29f-.19f*dip,stone));
                        float nose=Mathf.Lerp(ridge+.16f+.14f*bed,.96f-.05f*grain,stone);
                        // This mineral lip needs two actual inclinations.
                        // A uniform upward rake catches a continuous bright
                        // strip even where the front turns down into a fault.
                        float backRake=Mathf.Lerp(3.1f,ridge/Mathf.Max(.05f,peak-p.y),stone);
                        float frontRake=Mathf.Lerp(5.2f,(nose-ridge)/Mathf.Max(.05f,peak-brow),stone);
                        top=V(0,p.y,.78f+.07f*stone,1.1f,true);
                        V(ridge,peak,1.18f-.39f*stone,backRake,true,fines);
                        V(ridge,peak,1.18f-.26f*stone,frontRake,deposit:fines);
                        V(nose,brow,1.04f-.23f*stone,1.7f-1.1f*stone,deposit:fines);
                        float ledge=Mathf.Lerp(cut.Shoulder,.78f+.14f*fault,stone);
                        if (exposed)
                        {
                            // Fade the step onto the plain cut at either end.
                            float jointTop=Mathf.Lerp(.55f,.20f+.54f*dip,stone);
                            float jointBase=Mathf.Lerp(.73f,jointTop+.14f,stone);
                            float back=Mathf.Lerp(nose,ledge,jointTop);
                            V(back-.42f*stone,Mathf.Lerp(brow,shoulder,jointTop),
                                1.03f-.53f*stone,1.4f-2.3f*stone,deposit:fines);
                            V(Mathf.Lerp(nose,ledge,jointBase)-.19f*stone,Mathf.Lerp(brow,shoulder,jointBase),
                                1.03f+.08f*stone,1.4f+1.6f*stone,deposit:fines);
                        }
                        V(ledge,shoulder,1.03f-.15f*stone,1.4f-.97f*stone,deposit:fines);
                        float lower=Mathf.Lerp(joint,.08f+.38f*dip,influence);
                        float upper=Mathf.Lerp(joint+.12f,.37f+.39f*dip+.10f*fault,influence);
                        float step=Mathf.Lerp(washLine,cut.Shoulder,joint+.12f);
                        float face=Mathf.Lerp(washLine,cut.Shoulder,joint);
                        V(Mathf.Lerp(Mathf.Lerp(step,.52f+.35f*bed,spur),.85f,stone),
                            Mathf.Lerp(spray,shoulder,upper),1+.18f*spur+.10f*stone,1.3f+1.4f*spur,deposit:fines);
                        V(Mathf.Lerp(Mathf.Lerp(face,.31f+.16f*bed,spur),.48f,stone),
                            Mathf.Lerp(spray,shoulder,lower),.95f-.26f*spur-.09f*stone,1.3f-1.5f*spur,deposit:fines);
                        // Feed the split buttress into the tide. Its
                        // toe never exceeds the certified upper reach.
                        upperCourse=false;
                        bearing=run;
                        V(washLine,spray,.91f+.13f*sand,
                            1.1f,deposit:.40f+.41f*pocket);
                        toe=.89f-.36f*pocket;
                    }
                    else if(estuarine)
                    {
                        // A worn rib and its undercut carry the exposed
                        // mineral down into shingle at the side slips too.
                        // No crown rises above the true dry edge and no
                        // part of the wall projects beyond the talus.
                        float shear=Mathf.PerlinNoise(29+.74f*p.z,18+.74f*p.x);
                        float bed=Smooth(.28f,.67f,.67f*fault+.33f*shear-.19f*sand);
                        float rake=.28f+.23f*shear+.41f*bed;
                        float brow=p.y-cut.Fall*(1-.72f*bed);
                        float seam=water+.15f+.16f*bay+.09f*bed;
                        float fines=1-.87f*bed;
                        top=V(0,p.y,.87f,5);
                        V(rake,brow,.95f+.24f*bed,2.9f,deposit:fines);
                        V(.88f*rake,Mathf.Lerp(brow,seam,.34f),.76f,-.63f,deposit:fines);
                        V(.46f*rake,seam,.49f,-1.4f,deposit:fines);
                        V(.58f+.39f*bed,water+.027f+.09f*shear,.93f,3.8f,deposit:.58f+.33f*sand);
                        toe=1-.34f*bay;
                    }
                    else
                    {
                        top=V(0,p.y,1,6);
                        V(cut.Shoulder,p.y-cut.Fall,1.09f,2.2f,deposit:1-.63f*turn);
                        if (tidal) V(.74f+.19f*fault,water+.10f+.23f*bay*(1-sand),
                            .81f+.13f*sand,1.1f,deposit:1-.89f*turn);
                        else V(.39f+.43f*fault,water+.14f+.26f*bay,.81f,1.1f);
                    }
                    V(bedded ? .95f : toe,water-.14f,.88f,1.7f);
                    V(.84f,water-RidgeCoast.Draft*.001f,.63f,0);
                    if(estuarine && !head)
                    {
                        // Continue the dipping bed through the water at a
                        // real draft. A broken shelf and its lower return
                        // break up the grid's uninterrupted depth contour.
                        upperCourse=true;
                        course=normal;
                        bearing=1;
                        float width=Mathf.Min(remaining*.74f,.87f+3.32f*fault+1.6f*bay)*(1-.69f*sand);
                        float sill=water-RidgeCoast.Draft*.001f-.13f;
                        V(run+.33f*width,sill-.61f*(1-fault),.69f,1.1f);
                        V(run+.69f*width,sill-.17f-.48f*sand,.96f,3.13f);
                        V(run+.86f*width,sill-.76f-.52f*bay,.50f,-.37f);
                        V(run+width,deep,.42f,.16f);
                    }
                    if(head)
                    {
                        // The same bedding plane runs on under a full draft.
                        // The dropped shoulders and smaller spalls break
                        // through the bed without altering the ship chart.
                        float sill=water-RidgeCoast.Draft*.001f-.18f;
                        float u=Mathf.Abs(p.x)-point.x;
                        // Continue the same strike below the tide. A wide
                        // heel supports a narrower step. If the high edge
                        // follows the full reach exactly, the refracted
                        // outline collapses to two triangular points.
                        float section=(RidgeCoast.RockStrike*u+p.z-point.y)*StrikeUnit+.61f*(bay-fault);
                        float heel=Smooth(1.18f,3.14f,section)*(1-Smooth(5.28f,6.18f,section));
                        float rib=Smooth(8.31f,9.12f,section)*(1-Smooth(11.88f,14.73f,section));
                        float reef=Mathf.Max(heel,rib);
                        float seam=section+.69f*(mass-breakage);
                        float cleft=Smooth(9.78f,10.29f,seam)*(1-Smooth(10.49f,11.15f,seam));
                        float ledge=heel*Smooth(1.41f,3.88f,seam)*(1-.29f*Smooth(4.92f,5.26f,section));
                        float table=Mathf.Max(ledge,
                            rib*(1-Smooth(11.78f,13.43f,seam))*(1-.66f*cleft));
                        float step=Mathf.Max(Mathf.Abs(p.z-point.y),Mathf.Abs(u));
                        float spread=(1-Smooth(23,27,step))*Smooth(-4,0,u);
                        float extent=spread*(1.95f+3.17f*reef+1.32f*mass+.63f*bay);
                        float root=Mathf.Max(run,bearing);
                        upperCourse=true;
                        course=Vector3.forward;
                        bearing=1;
                        float cutback=(1-mass)*.59f;
                        float emergence=Smooth(.04f,.32f,spread);
                        // Run the outside section straight down into the
                        // bed where the reef ends, without folding it back.
                        void Shelf(float t,float y,float shade,float rake) =>
                            V(root+t*extent,Mathf.Lerp(Mathf.Lerp(sill,deep,t),y,emergence),shade,rake);
                        Shelf(.10f,sill-.65f-.46f*breakage,.73f,.45f);
                        Shelf(.32f,sill-.06f-cutback,.97f,3.34f);
                        Shelf(.43f,sill-.91f+.37f*mass,.47f,-.47f);
                        Shelf(.61f,sill-.25f-.21f*bay,.81f,2.3f);
                        Shelf(.84f,sill-.06f-1.61f*(1-table),1.15f,2.72f);
                        Shelf(.95f,sill-1.42f-.57f*breakage,.61f,-.14f);
                        V(root+extent,deep,.38f,.09f);
                    }
                    if (k!=0)
                        for (int r=0;r+1<stationSize;r++)
                            if (bedded || !folded || r!=1) strand.Face(last+r,last+r+1,top+r+1,top+r);
                    last=top;
                    if(tidal && talus && remaining>.34f)
                        wash.Talus(p-normal*(turn*.07f)-Vector3.up*(turn*.09f),normal,run,fault,bay,remaining,sand);
                    if((folded || estuarine && !talus) && remaining>.82f)
                        beachStone!.CapeToe(p,normal,run*toe,remaining,fault,bay,sand,bedFoot,
                            head && Mathf.Abs(p.x)<point.x+9);
                }
            }
            // The two faces at each projecting turn carry one broken
            // shoulder down into the water. No assumption about which
            // berth a player has chosen, or which side has observed it.
            void BightReturn(ShoreEdge edge,bool reverse,float wing)
            {
                var corner=edge.At(reverse ? edge.Length : 0);
                int i=System.Array.BinarySearch(xx,corner.X),j=System.Array.BinarySearch(yy,corner.Y);
                if (i<0 || j<0 || corner.Y>=coast.Bottom || coast.Grade(corner.X,corner.Y)!=RidgeCoast.BankHeight) return;
                var shoal=band[i,j];
                float point=Smooth(.025f,.24f,.5f-shoal.Cover);
                if(point<=0) return;
                float mass=point*(1-.62f*shoal.Sand);
                var normal=new Vector3(edge.DX,0,-edge.DY);
                var tangent=Vector3.Cross(Vector3.up,normal);
                var p=new Vector3(X(corner.X),lip,Z(corner.Y));
                float fault=Mathf.PerlinNoise(47+p.x*.47f,13+p.z*.47f);
                float dip=(reverse ? -1 : 1)*(.34f+.48f*fault);
                float split=.23f+.49f*fault;
                float span=edge.Length*.0005f;
                // The full beam at the first and last legal ramp sets
                // the limit for any crown standing above the bearing.
                float free=Mathf.Min(span,wing);
                void Shelf(float from,float to,float near,float far,float rise,bool drowned)
                {
                    to=Mathf.Min(span,to);
                    if(to-from<=LastSpall)return;
                    // Check the entire outward rectangle, not just its
                    // centre. Level bights have only cardinal land boxes.
                    int sign=reverse ? -1 : 1;
                    int depth=Mathf.CeilToInt(1000*Mathf.Max(near,far));
                    var a=corner.At(1,sign*Mathf.FloorToInt(from*1000));
                    var b=corner.At(depth,sign*Mathf.CeilToInt(to*1000));
                    int l=Mathf.Min(a.X,b.X),r=Mathf.Max(a.X,b.X);
                    int t=Mathf.Min(a.Y,b.Y),bottom=Mathf.Max(a.Y,b.Y);
                    if(l<coast.Left || r>coast.Right || t<coast.Top || bottom>coast.Bottom)return;
                    foreach(var box in coast.Land)
                        if(l<=box.R && r>=box.L && t<=box.B && bottom>=box.T)return;
                    var first=p+tangent*(sign*from);
                    var last=p+tangent*(sign*to);
                    if(reverse) { (first,last)=(last,first); (near,far)=(far,near); }
                    wash.FaultBed(first,last,near,far,rise,dip,split,0,1,drowned,false,normal,drowned ? deep : null);
                }
                const float reach=TalusReach*.001f;
                // The crest breaks down to buried fragments before the
                // working beach. Only the drowned bed fans out beyond the
                // turning reserve, always under a full draft.
                Shelf(.01f,free,reach,reach*(.63f+.37f*fault),CourseHeight(free,.59f*mass),false);
                Shelf(Mathf.Max(.01f,free-.15f),2.4f+4.7f*mass,reach*(.73f+.27f*fault),
                    reach*(.17f+.62f*mass),-.24f+.21f*mass,false);
                Shelf(.04f,2.7f+4.1f*mass,1.6f+3.9f*mass,.75f+1.65f*fault,1+.69f*mass,true);
            }
            if(levelBight)
            {
                foreach(var edge in coast.Shores)
                {
                    BightReturn(edge,false,rampWing);
                    BightReturn(edge,true,rampWing);
                }
            }
            foreach (var edge in coast.Shores)
            {
                var end=edge.At(edge.Length);
                bool point=map.Capes && edge.Region<RidgeMap.Banks && edge.DY<0 &&
                    Mathf.Abs(edge.X-RidgeLayout.OriginX)==coast.SideStart;
                bool junction=point || map.Capes && edge.Region<RidgeMap.Banks && edge.DY<0 &&
                    Mathf.Abs(end.X-RidgeLayout.OriginX)==coast.SideStart;
                Edge(new Vector3(X(edge.X),lip,Z(edge.Y)),new Vector3(X(end.X),lip,Z(end.Y)),
                     new Vector3(edge.DX,0,-edge.DY),true,junction:junction,
                     estuarine:map.Estuary && edge.Region<RidgeMap.Banks);
                wash.ReturnStone(new Vector3(X(edge.X),point ? lip-.13f : lip,Z(edge.Y)));
            }
            // Carry the existing cut section along each oblique shoulder.
            // The lip follows the public segment. The outer deposits use
            // a separate stream from the working faces and island trees.
            foreach (var cut in coast.Cuts)
            {
                var normal=new Vector3(cut.EndY-cut.Y,0,cut.EndX-cut.X).normalized;
                // Only the free return carries the fold. The first chord
                // shares the working face's mineral exposure at the turn.
                int radius=Mathf.Min(Mathf.Abs(cut.X-RidgeLayout.OriginX),Mathf.Abs(cut.EndX-RidgeLayout.OriginX));
                bool outer=map.Capes && cut.Region<RidgeMap.Banks && Mathf.Max(cut.Y,cut.EndY)<coast.BaseY;
                Edge(new Vector3(X(cut.X),lip,Z(cut.Y)),new Vector3(X(cut.EndX),lip,Z(cut.EndY)),
                    normal,true,false,outer && radius>coast.SideStart,outer && radius==coast.SideStart,
                    map.Estuary && cut.Region<RidgeMap.Banks);
            }
            // A separate stream preserves the inlet, talus and island trees.
            // Keep the ledges in the same apron-clipped visual strata.
            var beds=new Landscape(new ValleyMesh(),map.Dress(1)+12967,true,strand);
            Headlands(map,coast,(x,y,angle,span,mass)=>
                beds.Fold(new Vector3(X(x),coast.Grade(x,y)*.001f,Z(y)),angle,span,mass),
                (edge,reverse,length)=>
                {
                    var c=edge.At(reverse ? edge.Length : 0);
                    var normal=new Vector3(edge.DX,0,-edge.DY);
                    beds.Promontory(new Vector3(X(c.X),lip,Z(c.Y)),normal,reverse,
                        Mathf.Min(length,edge.Length*.0005f));
                });
            // A broken upper course follows the wet line on the seeded
            // chart. Only the rendering batch changes. The dry surface
            // and submerged bed keep their original grids.
            var reefs=new Landscape(new ValleyMesh(),map.Dress(1)+8147,true,strand);
            foreach (var edge in coast.Shores)
            {
                var corner=new Vector3(X(edge.X),lip,Z(edge.Y));
                var normal=new Vector3(edge.DX,0,-edge.DY);
                reefs.Strata(corner,normal,edge.Length*.001f,edge.Region>=RidgeMap.Banks,map.Estuary);
            }
            var headlands=new Landscape(canopy ?? new ValleyMesh(),map.Dress(1)+1711,true,uplands.Rock);
            var rims=new List<Vector3[,]>(2);
            foreach (int side in new[]{-1,1})
            {
                // The two sides of the inlet are a river cut, not places
                // to berth. Join at the exact toe of the 65 m grade.
                int inside=RidgeLayout.OriginX+side*RidgeMap.ThirdHalf;
                int outside=side<0 ? coast.Left : coast.Right;
                int innerY=coast.BaseY,outerY=coast.BaseY;
                foreach (var b in coast.Land)
                {
                    if (b.B!=coast.ShelfTop) continue;
                    if (inside==b.L || inside==b.R) innerY=b.T;
                    if (outside==b.L || outside==b.R) outerY=b.T;
                }
                var a=new Vector3(X(inside),bench,mouth);
                var toe=new Vector3(a.x,lip,Z(coast.ShelfTop-RidgeCoast.Slope));
                var btm=new Vector3(a.x,lip,Z(innerY));
                List<Vector3>? wall=null;
                if (map.Relief)
                {
                    // The eased descent is not a straight line. Interpolate
                    // only between actual rim vertices, retaining every
                    // join of the picking mesh on this exposed river wall.
                    wall=new List<Vector3>();
                    int start=System.Array.BinarySearch(yy,coast.ShelfTop);
                    int stop=System.Array.BinarySearch(yy,innerY);
                    Vector3 from=a;
                    for (int j=start-1;j>=stop;j--)
                    {
                        var to=new Vector3(a.x,coast.Grade(inside,yy[j])*.001f,Z(yy[j]));
                        int parts=Mathf.Max(1,Mathf.CeilToInt((to.z-from.z)/StrandStep));
                        for (int k=0;k<parts;k++) wall.Add(Vector3.Lerp(from,to,k/(float)parts));
                        from=to;
                    }
                    wall.Add(from);
                }
                rims.Add(wash.Inlet(a,toe,btm,side,wall));
                if(map.Flanks)
                {
                    // No old dry scenery beyond the rim. Carry the bed
                    // below the open water to meet the outer divide.
                    int e=side>0 ? xx.Length-1 : 0;
                    for(int j=1;j<yy.Length;j++)
                    {
                        int toe0=Sample(e,j-1,false), toe1=Sample(e,j,false);
                        int deep0=GroundPoint(submerged,side*(flankLimit+fade),Z(yy[j-1]),deep,0);
                        int deep1=GroundPoint(submerged,side*(flankLimit+fade),Z(yy[j]),deep,0);
                        if(side>0) submerged.Face(toe0,deep0,deep1,toe1);
                        else submerged.Face(toe1,deep1,deep0,toe0);
                    }
                    // Continue each home beach a few metres beyond play.
                    // The south hills close over the bed, never the map.
                    int last=yy.Length-1;
                    for(int i=0;i<xx.Length-1;i++)
                    {
                        if(side*(xx[i]-RidgeLayout.OriginX)<coast.SideStart ||
                            side*(xx[i+1]-RidgeLayout.OriginX)<coast.SideStart) continue;
                        bool land=chart.Dry[i,last-1] || chart.Split(i,last-1,out _) &&
                            !coast.Wet(xx[i],coast.Bottom) && !coast.Wet(xx[i+1],coast.Bottom);
                        var tile=land ? strand : submerged;
                        float Height(int k)=>land ? coast.Grade(xx[k],coast.Bottom)*.001f : Bed(k,last);
                        int Join(int k,float away,float level)=>GroundPoint(tile,X(xx[k]),Z(coast.Bottom)-away,level,
                            land ? StrandDistance(k,last) : 0,band[k,last].Deposit);
                        float h0=Height(i), h1=Height(i+1);
                        float outcrop=5+3*Mathf.Sin(X(xx[i])*.23f);
                        float run=5+3*Mathf.Sin(X(xx[i+1])*.23f);
                        tile.Face(Join(i,0,h0),Join(i+1,0,h1),Join(i+1,run,h1),Join(i,outcrop,h0));
                        tile.Face(Join(i,outcrop,h0),Join(i+1,run,h1),Join(i+1,run+12,deep),Join(i,outcrop+12,deep));
                    }
                    continue;
                }
                // Continue the entire cross-section past the survey. Use
                // the very same dry, submerged and wet materials and samples
                // as the adjacent tiles. These returns have no colliders.
                float outer=Z(outerY);
                var corner=new Vector3(X(outside),lip,outer);
                var rim=new Vector3(side*flankLimit,lip,outer);
                headlands.Return(corner,rim,side);
                if (side>0) Edge(corner,rim,Vector3.forward);
                else Edge(rim,corner,Vector3.forward);
                var shoulder=new Vector3(rim.x,lip,Z(coast.ShelfTop-RidgeCoast.Slope));
                var high=new Vector3(rim.x,bench,mouth);
                if (side>0) { Edge(rim,shoulder,Vector3.right); Edge(shoulder,high,Vector3.right); }
                else { Edge(high,shoulder,Vector3.left); Edge(shoulder,rim,Vector3.left); }
                void Strip(ValleyMesh tile,int p,int q,int r,int s)
                {
                    if(side>0) tile.Face(p,q,r,s);
                    else tile.Face(q,p,s,r);
                }
                int flank=side>0 ? xx.Length-1 : 0;
                for (int j=0;j<yy.Length-1;j++)
                {
                    bool land=yy[j]>=outerY;
                    var tile=land ? strand : submerged;
                    int Join(float x,int k) => GroundPoint(tile,x,Z(yy[k]),
                        land ? coast.Grade(outside,yy[k])*.001f : Bed(flank,k),
                        land ? StrandDistance(flank,k) : 0,band[flank,k].Deposit);
                    Strip(tile,Join(corner.x,j),Join(rim.x,j),Join(rim.x,j+1),Join(corner.x,j+1));
                    int Shelf(int k)=>GroundPoint(submerged,rim.x,Z(yy[k]),Bed(flank,k),0,band[flank,k].Deposit);
                    int Far(int k)=>GroundPoint(submerged,rim.x+side*fade,Z(yy[k]),deep,0);
                    Strip(submerged,Shelf(j),Far(j),Far(j+1),Shelf(j+1));
                }
            }
            float beyond=Z(coast.Top);
            float offshore=Bed(System.Array.BinarySearch(xx,RidgeLayout.OriginX),0);
            int North(float x,bool horizon) => GroundPoint(submerged,x,beyond+(horizon ? fade : 0),
                horizon ? deep : Mathf.Lerp(offshore,deep,
                    Mathf.Clamp01((Mathf.Abs(x)-flankLimit)/fade)),0);
            float before=-flankLimit-fade;
            foreach (float x in new[]{-flankLimit,flankLimit,flankLimit+fade})
            {
                submerged.Face(North(before,true),North(x,true),North(x,false),North(before,false));
                before=x;
            }
            int seed=0;
            foreach (var r in coast.Rocks)
                uplands.TidalRock(coast,r,map.Station,seed++,map.Scale);
            if (canopy!=null)
            {
                // Follow the new outer crease in short groups. Keep the
                // scaled leaves inside the wet strip, including wind sway.
                float radius=PlantRadius("StrandSedge",map.Scale);
                foreach (var face in rims)
                {
                    // A separate stream per bank. Sedge grows in pockets
                    // along the fold, independent of the rock vertex pitch.
                    var draw=new System.Random(face[0,0].x<0 ? 3901 : 7139);
                    float Range(float a,float b)=>Mathf.Lerp(a,b,(float)draw.NextDouble());
                    int end=face.GetLength(0)-6;
                    for(float at=5;at<end;at+=Range(.69f,1.86f)/StrandStep)
                    {
                        int count=draw.Next(3,9);
                        for(int i=0;i<count && at<end;i++,at+=Range(.075f,.21f)/StrandStep)
                        {
                            int k=(int)at;
                            var root=Vector3.Lerp(face[k,3],face[k+1,3],at-k);
                            float x=Mathf.Abs(root.x-face[0,0].x);
                            float room=Mathf.Min(x,TalusReach*.001f-x)-RidgePlanting.WindMargin;
                            if(room<.043f) continue;
                            float bed=Mathf.PerlinNoise(47+root.x,81+root.z*.28f);
                            if(bed<.50f) continue;
                            float edge=Mathf.Abs(2f*i/(count-1)-1);
                            float height=Range(.24f,.43f)*(.4f+.95f*bed)*(1-.52f*edge);
                            float wide=room/radius*Range(.69f,1);
                            var size=new Vector3(wide,height,wide);
                            canopy.AddStand("StrandSedge",Matrix4x4.TRS(root-Vector3.up*.021f,
                                Quaternion.Euler(0,Range(0,360),0),size));
                        }
                    }
                }
            }
            // The old lateral moraines sat on top of the extended shelf.
            // Even with full grid jitter each skirt spans <1.4 radii.
            // Clear the fade on both axes and sink the skirts to deep bed.
            float ridgeLine=flankLimit+fade+32;
            var divide=new Landscape(new ValleyMesh(),23717,true);
            foreach (int side in new[]{-1,1})
            {
                // Stagger the exposed toes. The upper cuts climb the
                // drowned valley sides without closing off the sea.
                divide.Moraine(new Site("Flanking headland",side*(ridgeLine+118),mouth+134+44*side,84,98,62,0),deep);
                divide.Moraine(new Site("Outer ridge",side*(ridgeLine+157),mouth+342+72*side,110,181,91,0),deep);
                divide.Moraine(new Site("Far shore",side*(ridgeLine+48),beyond+fade+212-56*side,198,108,64+17*side,0),deep);
            }
            return (new ValleyMesh.TidalBank(dry,strand),new[]
            {
                ("Submerged cuts",submerged,false),
                ("Shore outcrops",uplands.Rock,true),
                ("Outer headlands",divide.Rock,false)
            });
        }

        private sealed partial class Landscape
        {
            private readonly struct Lamina
            {
                internal readonly Vector3 Position;
                internal readonly Vector2 Bed;
                internal readonly float Exposure;
                internal Lamina(FoldPoint p,int origin,Vector2 summit,float sideStart,bool bluff,bool terrace)
                {
                    float x=(p.X-RidgeLayout.OriginX)*.001f,z=(origin-p.Y)*.001f;
                    float lift=(p.Height-RidgeCoast.BankHeight)*.001f;
                    Position=new Vector3(x,p.Height*.001f,z);
                    float radial=Mathf.Abs(x)-Mathf.Abs(summit.x),run=z-summit.y;
                    // Intersect the same strike as Bedding with the actual
                    // grade. The tilted beds turn across a rounded crest.
                    float along=(RidgeCoast.RockStrike*radial+run)*StrikeUnit;
                    float across=(radial-RidgeCoast.RockStrike*run)*StrikeUnit;
                    float fold=Mathf.PerlinNoise(43+x*.19f,7+z*.14f)-.5f;
                    float seam=Mathf.PerlinNoise(32.17f+.51f*x,54.26f+.39f*z);
                    if(bluff)
                    {
                        // Wider masses run across the bluff, clipped by the
                        // same buried pockets that shelter the root bed.
                        Bed=new Vector2((across-.12f*lift+.54f*fold)/2.41f,
                            (along+.16f*lift+.28f*across-.43f*fold)/1.37f);
                        Exposure=p.Shoulder*Smooth(CapeSlate,Mathf.Lerp(CapeSlate,BluffStone,.53f),p.Mineral/255f)*
                            Smooth(.055f,.31f,lift)*(.79f+.21f*seam);
                        return;
                    }
                    // Larger slabs across the open terraces. A longer
                    // strike and fewer joints read from above without
                    // multiplying small chips across the entire flank.
                    Bed=new Vector2((across+.28f*lift+.54f*fold)/(terrace ? 2.26f : 1.63f),
                        (along-.31f*lift+.24f*across-.43f*fold)/(terrace ? 4.79f : 2.42f));
                    // Root pockets and the toe come from the public cut.
                    // Erode into that contact rather than drawing a strip
                    // the full length of every resistant bed.
                    float flake=Smooth(CapeSlate,.63f,p.Mineral/255f);
                    // Level bights already taper exposure by the public
                    // land coverage and sediment at each dry vertex.
                    float taper=!p.Raised ? 1 :
                        Mathf.Abs(x)>sideStart ? Smooth(.06f,.33f,lift) : Smooth(.13f,.54f,lift);
                    Exposure=flake*taper*Smooth(.19f,.51f,seam+.25f*fold);
                }
                internal Lamina(Lamina a,Lamina b,float t)
                {
                    Position=Vector3.Lerp(a.Position,b.Position,t);
                    Bed=Vector2.Lerp(a.Bed,b.Bed,t);
                    Exposure=Mathf.Lerp(a.Exposure,b.Exposure,t);
                }
            }

            private static float Wedge(Vector2 a,Vector2 b)=>a.x*b.y-a.y*b.x;

            private static int SliceRock(System.ReadOnlySpan<Lamina> input,System.Span<Lamina> output,
                Vector2 from,Vector2 to)
            {
                int n=0;
                var a=input[input.Length-1];
                var edge=to-from;
                float x=Wedge(edge,a.Bed-from);
                foreach(var b in input)
                {
                    float y=Wedge(edge,b.Bed-from);
                    if(x<0 && y>0)output[n++]=new Lamina(a,b,x/(x-y));
                    if(y<0 && x>0)output[n++]=new Lamina(b,a,y/(y-x));
                    if(y>=0)output[n++]=b;
                    a=b;
                    x=y;
                }
                return n;
            }

            // Clip each angular face back to ONE dry survey triangle.
            // Three half-planes leave at most 4, 5 and 6 points. Both
            // exposure and position interpolate on the bearing plane.
            private void Flake(System.ReadOnlySpan<Lamina> ground,Vector2 a,Vector2 b,Vector2 c,
                float ha,float hb,float hc,Color stone,float shade)
            {
                System.Span<Lamina> first=stackalloc Lamina[4],second=stackalloc Lamina[5],piece=stackalloc Lamina[6];
                int n=SliceRock(ground,first,a,b);
                if(n<3)return;
                n=SliceRock(first.Slice(0,n),second,b,c);
                if(n<3)return;
                n=SliceRock(second.Slice(0,n),piece,c,a);
                if(n<3)return;
                float area=Wedge(b-a,c-a);
                if(area<=0)return;
                System.Span<Vector3> points=stackalloc Vector3[6];
                bool visible=false;
                for(int i=0;i<n;i++)
                {
                    var q=piece[i];
                    float u=Wedge(q.Bed-a,c-a)/area,v=Wedge(b-a,q.Bed-a)/area;
                    // Only the fracture stands proud, -18 to +70 mm even
                    // on the steepest traversable ground. Bury all ends.
                    float h=Mathf.Clamp(ha+u*(hb-ha)+v*(hc-ha),0,.088f)*q.Exposure-.018f;
                    points[i]=q.Position+Vector3.up*h;
                    visible|=h>0;
                }
                if(visible)RockFacet(points.Slice(0,n),stone,shade);
            }

            // Work in bed coordinates. A diagonal break leaves a steep
            // fresh edge opposite a long weathered slope. The shoulders
            // die into the joint at different depths along the same cut.
            private void Plate(System.ReadOnlySpan<Lamina> ground,Vector2 a,Vector2 b,Vector2 c,Vector2 d,uint key)
            {
                // The diagonals meet inside this convex fragment. Moving
                // each tip back along its own diagonal preserves winding.
                var centre=a+(c-a)*(Wedge(b-a,d-b)/Wedge(c-a,d-b));
                float chip=(key&255)/255f,wear=((key>>8)&255)/255f;
                float rake=((key>>16)&255)/255f,grain=((key>>24)&255)/255f;
                var p=Vector2.Lerp(a,centre,.042f+.14f*rake);
                var q=Vector2.Lerp(b,centre,.14f+.64f*wear);
                var r=Vector2.Lerp(c,centre,.35f+.54f*chip);
                var s=Vector2.Lerp(d,centre,.048f+.52f*grain);
                float high=.088f-.021f*chip;
                float shoulder=.029f+.041f*rake;
                float toe=.008f+.037f*grain;
                float end=.077f-.057f*wear;
                Color stone=LinearTint(Granite(chip<.22f ? 2 : grain>.77f ? 5 : 3));
                Color seam=LinearTint(0x767f84);
                float tone=.57f+.55f*grain;
                Flake(ground,a,b,q,0,0,shoulder,stone,tone);
                Flake(ground,a,q,p,0,shoulder,high,stone,tone);
                Flake(ground,b,c,r,0,0,toe,stone,.62f);
                Flake(ground,b,r,q,0,toe,shoulder,stone,.65f+.22f*wear);
                Flake(ground,c,d,s,0,0,end,seam,.72f);
                Flake(ground,c,s,r,0,end,toe,stone,.46f+.40f*chip);
                Flake(ground,d,a,p,0,0,high,seam,.48f);
                Flake(ground,d,p,s,0,high,end,seam,.57f+.2f*rake);
                Flake(ground,p,q,r,high,shoulder,toe,stone,tone*.84f);
                Flake(ground,p,r,s,high,toe,end,stone,.68f+.59f*rake);
            }

            // Anchor eroded masses in the mineral field. A cell supplies
            // a deterministic centre only. Strikes turn, exposed portions
            // overlap and disappear into the soil before the next break.
            private void Bluff(System.ReadOnlySpan<Lamina> ground,int i,int j,
                Vector2 low,Vector2 high)
            {
                uint k=JointKey(i-29,j+37);
                uint h=JointKey(j+79,i-43);
                float turn=(h&255)/255f,reach=((h>>8)&255)/255f;
                float scale=((h>>16)&255)/255f,age=((h>>24)&255)/255f;
                float tip=(k&255)/255f,wear=((k>>8)&255)/255f;
                var at=new Vector2(i+.13f+.74f*((k>>16)&255)/255f,
                    j+.13f+.74f*((k>>24)&255)/255f);
                float skew=turn-.48f;
                var strike=new Vector2(1,-skew);
                var seam=new Vector2(.045f+.63f*skew,1);
                // A cross joint turns a shorter, older section of
                // the same beds into a buttress.
                if((k&3)==0)(strike,seam)=(seam,strike*(-1));
                seam*=.46f+.33f*scale;
                strike*=.53f+.22f*reach+.13f*scale;
                float dx=Mathf.Abs(strike.x)+Mathf.Abs(seam.x);
                float dy=Mathf.Abs(strike.y)+Mathf.Abs(seam.y);
                if(at.x+dx<low.x || at.x-dx>high.x || at.y+dy<low.y || at.y-dy>high.y)return;
                Vector2 Grain(float x,float y)=>at+strike*x+seam*y;
                // The resistant course has two benches with a weathered
                // saddle. Break the crest inboard so the ends can feather
                // out into soil instead of outlining the whole footprint.
                var a=Grain(-.96f,-.13f+.25f*age);
                var b=Grain(-.81f+.23f*reach,-.68f-.19f*tip);
                var c=Grain(.04f+.34f*age,-.77f-.19f*wear);
                var d=Grain(.81f+.18f*reach,-.27f+.11f*tip);
                var e=Grain(.59f+.22f*wear,.56f+.18f*age);
                var f=Grain(-.34f+.43f*turn,.81f+.18f*scale);
                var g=Grain(-.91f+.18f*tip,.44f+.24f*wear);
                float notch=-.19f+.30f*tip;
                float step=-.18f+.10f*wear;
                float knee=-.50f+.18f*turn;
                var q=Grain(notch,knee);
                var p=Vector2.Lerp(Vector2.Lerp(a,b,.32f+.28f*wear),q,.051f+.088f*scale);
                var r=Vector2.Lerp(d,q,.051f+.122f*tip);
                // One broken corner remains steep. Let its break widen
                // into the flat step, never a full-length upright seam.
                float loss=(h&1)==0 ? .14f+.12f*turn : .048f+.035f*tip;
                float apron=(h&1)==0 ? .032f+.040f*reach : .16f+.088f*age;
                var s=Vector2.Lerp(p,g,loss);
                var lip=Grain(notch,knee+apron);
                var t=Grain(.54f-.12f*wear,step+.18f+.07f*scale);
                var u=Vector2.Lerp(g,q,.051f+.149f*age);
                var v=Vector2.Lerp(f,r,.065f+.17f*turn);
                float cut=.088f-.009f*age,back=.063f+.023f*scale;
                float dip=.051f+.036f*wear,toe=.056f+.030f*reach;
                float scar=.016f+.014f*age,chip=.013f+.013f*wear;
                var stone=LinearTint(Granite(age>.84f ? 2 : scale<.28f ? 5 : 3));
                var fresh=LinearTint(0xadb0a5);
                float tone=.72f+.31f*age;
                Flake(ground,a,b,p,0,0,back,stone,.84f);
                Flake(ground,a,p,s,0,back,chip,stone,.74f);
                Flake(ground,b,c,q,0,0,cut,stone,.78f);
                Flake(ground,b,q,p,0,cut,back,stone,tone);
                Flake(ground,c,d,r,0,0,dip,stone,.76f);
                Flake(ground,c,r,q,0,dip,cut,stone,.86f);
                Flake(ground,d,e,t,0,0,scar,stone,.82f);
                Flake(ground,d,t,r,0,scar,dip,stone,.51f);
                Flake(ground,e,f,v,0,0,toe,stone,.77f);
                Flake(ground,e,v,t,0,toe,scar,stone,.73f+.19f*tip);
                Flake(ground,f,g,u,0,0,back,stone,.84f);
                Flake(ground,f,u,v,0,back,toe,stone,tone);
                Flake(ground,g,a,s,0,0,chip,stone,.84f);
                Flake(ground,g,s,u,0,chip,back,stone,.76f);
                Flake(ground,p,q,lip,back,cut,scar,stone,tone);
                Flake(ground,p,lip,s,back,scar,chip,stone,.82f);
                Flake(ground,q,r,t,cut,dip,scar,stone,tone);
                Flake(ground,q,t,lip,cut,scar,scar,stone,.84f);
                Flake(ground,s,lip,u,chip,scar,back,stone,.64f);
                Flake(ground,u,lip,v,back,scar,toe,stone,.77f);
                Flake(ground,lip,t,v,scar,scar,toe,stone,tone);
                // When the weak end has retreated, an older chip survives
                // in its sediment. Accent the broken tip alone. Keep the
                // continuous rim in the colour of the parent rock.
                if(age<.54f && reach>.22f)
                {
                    var left=Grain(.38f+.20f*age,-.83f);
                    var foot=Grain(.68f+.11f*wear,-.97f);
                    var right=Grain(.99f,-.87f+.21f*turn);
                    var heel=Grain(.89f-.12f*tip,-.36f-.18f*wear);
                    var knot=Grain(.71f+.064f*wear,-.71f-.095f*tip);
                    float rise=.044f+.033f*scale;
                    Flake(ground,left,foot,knot,0,0,rise,stone,.67f);
                    Flake(ground,foot,right,knot,0,0,rise,fresh,.76f);
                    Flake(ground,right,heel,knot,0,0,rise,stone,.89f);
                    Flake(ground,heel,left,knot,0,0,rise,stone,.81f);
                }
            }

            // Shared joints for both sides of a fracture, independent of
            // the order in which the survey tessellator visits them.
            private const float JointShift=.23f;
            private static uint JointKey(int i,int j)
            {
                unchecked
                {
                    uint h=(uint)i*0x9e3779b9u+(uint)j*0x85ebca6bu+19u;
                    h=(h^(h>>16))*0x7feb352du;
                    h=(h^(h>>15))*0x846ca68bu;
                    return h^(h>>16);
                }
            }

            private static Vector2 Joint(int i,int j)
            {
                // With a shift below a quarter, each incident edge's
                // forward span exceeds its lateral swing. Cells stay convex.
                uint h=JointKey(i,j);
                return new Vector2(i+((h&255)*(2*JointShift/255)-JointShift),
                    j+(((h>>8)&255)*(2*JointShift/255)-JointShift));
            }

            public void Laminae(FoldPoint a,FoldPoint b,FoldPoint c,int origin,Vector2 summit,float sideStart,bool bluff,
                bool terrace=false)
            {
                System.Span<Lamina> tri=stackalloc Lamina[3];
                tri[0]=new Lamina(a,origin,summit,sideStart,bluff,terrace);
                tri[1]=new Lamina(b,origin,summit,sideStart,bluff,terrace);
                tri[2]=new Lamina(c,origin,summit,sideStart,bluff,terrace);
                if(tri[0].Exposure<.20f && tri[1].Exposure<.20f && tri[2].Exposure<.20f)return;
                var low=Vector2.Min(tri[0].Bed,Vector2.Min(tri[1].Bed,tri[2].Bed));
                var high=Vector2.Max(tri[0].Bed,Vector2.Max(tri[1].Bed,tri[2].Bed));
                if(bluff)
                {
                    // The maximum radius along either axis, including
                    // the swing of an oblique cross fault, is .88 + .52 × .79 beds.
                    const float radius=.88f+.52f*.79f;
                    for(int i=Mathf.FloorToInt(low.x-radius);i<=high.x+radius;i++)
                    for(int j=Mathf.FloorToInt(low.y-radius);j<=high.y+radius;j++)
                        Bluff(tri,i,j,low,high);
                    return;
                }
                for(int i=Mathf.FloorToInt(low.x-JointShift);i<=high.x+JointShift;i++)
                for(int j=Mathf.FloorToInt(low.y-JointShift);j<=high.y+JointShift;j++)
                {
                    var p=Joint(i,j);
                    var q=Joint(i+1,j);
                    var r=Joint(i+1,j+1);
                    var s=Joint(i,j+1);
                    if(Mathf.Max(q.x,r.x)<low.x || Mathf.Min(p.x,s.x)>high.x ||
                        Mathf.Max(r.y,s.y)<low.y || Mathf.Min(p.y,q.y)>high.y)continue;
                    uint key=JointKey(j+79,i-43);
                    // Preserve broad intact plates between splintered
                    // groups. Switch the joint across strike in some beds.
                    if((key&3)==0)(p,q,r,s)=(q,r,s,p);
                    if((key&4)!=0)(p,q,r,s)=(r,s,p,q);
                    if((key&24)==0)
                    {
                        Plate(tri,p,q,r,s,key);
                        continue;
                    }
                    var head=Vector2.Lerp(p,q,.14f+.72f*((key>>8)&255)/255f);
                    var heel=Vector2.Lerp(s,r,.11f+.78f*((key>>16)&255)/255f);
                    Plate(tri,p,head,heel,s,key);
                    uint flint=JointKey(i-29,j+37);
                    if((flint&7)==0)continue;
                    if((flint&1)!=0)Plate(tri,r,heel,head,q,flint);
                    else Plate(tri,head,q,r,heel,flint);
                }
            }

            private void RockFacet(System.Span<Vector3> points,Color stone,float shade)
            {
                for(int j=2;j<points.Length;j++)
                {
                    var area=Vector3.Cross(points[j-1]-points[0],points[j]-points[0]);
                    // Reject clipped slivers with less than .01 mm²
                    // bearing area, even when their exposed edge is long.
                    if(area.y<=2e-8f)continue;
                    var normal=area.normalized;
                    if(normal.y<=0)continue;
                    int first=-1;
                    for(int t=0;t<3;t++)
                    {
                        var q=points[t==0 ? 0 : j-2+t];
                        int at=Rock.Add(q,normal,Weather(q,normal,stone,shade),
                            new Vector4(-1,0,q.y-ValleyFall.Water,21));
                        if(t==0)first=at;
                    }
                    Rock.Face(first,first+1,first+2);
                }
            }

            // A parcel is a safety envelope, not the outline of the
            // rock. Grow overlapping volumes in it. All their corners
            // interpolate the approved run at their own chart station.
            public void FaultBed(Vector3 a,Vector3 b,float left,float right,
                float rise,float dip,float split,float firstPhase,float lastPhase,
                bool toe,bool linked,Vector3? shore=null,float? drownedFloor=null)
            {
                const float water=ValleyFall.Water;
                const float root=water-RidgeCoast.Draft*.001f-.44f;
                float width=shore.HasValue ? Vector3.Dot(b-a,Vector3.Cross(Vector3.up,shore.Value)) : b.x-a.x;
                float crest=(toe ? 0 : a.y-water)+rise;
                float sink=crest+RidgeCoast.Draft*.001f+.12f;
                bool high=!toe && crest>=1.1f;
                float direction=Mathf.Sign((lastPhase-firstPhase)*dip);
                int strike=Mathf.RoundToInt(10*(a.x+b.x));
                int dipKey=Mathf.RoundToInt(13*(a.z+b.z)+211*split);
                // Independent of the draw order of plants and talus.
                float Grain(int i)=>(JointKey(strike+i,dipKey)&1023)/1023f;
                float bed=Grain(1);
                float reach=Grain(2);

                void Block(int key,float lo,float hi,float back,float front,
                    float height,float pitch,bool spine)
                {
                    const int sides=10;
                    float grain=Grain(key);
                    float twist=Grain(key+1);
                    float joint=Grain(key+2);
                    float seam=Grain(key+3);
                    var stone=LinearTint(Granite(grain<.18f ? 5 : grain>.73f ? 2 : 3));
                    // Long resistant shoulder, oblique cross joint and
                    // chipped water corner. Move the joint relative to
                    // the strike. Two neighbours can lose different ends.
                    Vector2 Rim(int i)
                    {
                        float r=Grain(key+7+i);
                        return i switch
                        {
                            0=>new Vector2(.014f+.045f*r,.22f+.23f*grain),
                            1=>new Vector2(.13f+.15f*twist,.014f+.08f*r),
                            2=>new Vector2(.65f+.16f*joint,.025f+.13f*r),
                            3=>new Vector2(.88f+.08f*r,.21f+.12f*twist),
                            4=>new Vector2(.972f+.022f*r,.43f+.16f*seam),
                            5=>new Vector2(.83f+.13f*r,.71f+.16f*grain),
                            6=>new Vector2(.57f+.15f*r,.91f+.07f*joint),
                            7=>new Vector2(.32f+.13f*joint,.84f+.15f*r),
                            8=>new Vector2(.10f+.12f*r,.76f+.12f*seam),
                            _=>new Vector2(.015f+.045f*r,.54f+.13f*joint)
                        };
                    }
                    // The shelf around a cape is not rectangular. Its
                    // width changes over the length of a single block.
                    Vector3 Seat(float u,float v,float y)
                    {
                        float at=Mathf.Lerp(lo,hi,u);
                        var p=Vector3.Lerp(a,b,at);
                        float distance=Mathf.Lerp(left,right,at)*Mathf.Lerp(back,front,v);
                        if (shore.HasValue) p+=shore.Value*distance;
                        else p.z+=distance;
                        p.y=drownedFloor.HasValue ? (y==root ? drownedFloor.Value : y-sink) : y;
                        return p;
                    }
                    // Detached courses must yield to both paving wings,
                    // not just the smaller footprint of the loading shoe.
                    int Add(Vector3 p,Vector3 n,float shade)=>Rock.Add(p,n,
                        Weather(p,n,stone,shade),new Vector4(shore.HasValue ? -1 : 0,0,p.y-water,21));
                    void Face(Vector3 p,Vector3 q,Vector3 r,float shade)
                    {
                        var n=Vector3.Cross(q-p,r-p).normalized;
                        int at=Add(p,n,shade);
                        Add(q,n,shade);
                        Add(r,n,shade);
                        Rock.Face(at,at+1,at+2);
                    }
                    // Retain a hard crease at a true break. On intact
                    // faces share only the diagonal, keeping the ends
                    // of the weathered shoulder at their own angle.
                    void Surface(Vector3 p,Vector3 q,Vector3 r,Vector3 s,float shade)
                    {
                        var n1=Vector3.Cross(q-p,r-p);
                        var n2=Vector3.Cross(r-p,s-p);
                        if(Vector3.Dot(n1.normalized,n2.normalized)<.78f)
                        {
                            Face(p,q,r,shade);
                            Face(p,r,s,shade*.94f);
                            return;
                        }
                        var middle=(n1+n2).normalized;
                        int first=Add(p,middle,shade);
                        Add(q,n1.normalized,shade);
                        Add(r,middle,shade);
                        Add(s,n2.normalized,shade*.94f);
                        Rock.Face(first,first+1,first+2,first+3);
                    }
                    float bank=a.y-water;
                    bool shoulder=high && height>bank;
                    float ridge=Mathf.Lerp(split,.18f+.60f*twist,.35f);
                    // Keep the primary incline through the crest. Below
                    // it the wave joint eats deeper into the soft seams,
                    // leaving a low spur and a shorter, offset upper ledge.
                    System.Span<Vector3> previous=stackalloc Vector3[sides];
                    System.Span<Vector3> current=stackalloc Vector3[sides];
                    for(int level=0;level<=5;level++)
                    {
                        if(!spine && (level==2 || level==3))continue;
                        for(int i=0;i<sides;i++)
                        {
                            var p=Rim(i);
                            float s=Grain(key+21+i);
                            float chip=Grain(key+35+i);
                            float grainAlong=pitch>0 ? p.x : 1-p.x;
                            float top;
                            if(shoulder)
                            {
                                // The usable run can narrow from metres to
                                // a few hand spans in a single chord. Shed
                                // the high course with the rock supporting it.
                                float along=Mathf.Lerp(lo,hi,p.x);
                                float depth=Mathf.Lerp(left,right,along);
                                float phase=Mathf.Lerp(firstPhase,lastPhase,along);
                                float flank=1-Mathf.Abs(phase-ridge);
                                float heightLimit=Mathf.Min(height-bank,depth*(front-back)*.93f);
                                float bedSlope=(.36f+.39f*grain)*flank+.19f*grainAlong+.16f*chip;
                                top=bank+heightLimit*Mathf.Clamp01(.21f+bedSlope);
                            }
                            else
                            {
                                float profile=.86f+Mathf.Abs(pitch)*(grainAlong-.6f)+
                                    (.20f-.33f*seam)*(p.y-.5f)+.12f*(chip-.5f);
                                top=height*Mathf.Clamp(profile,.39f,1);
                            }
                            float wave=.08f+.20f*s+.08f*p.x;
                            float line=water+top*wave;
                            if(shoulder)line=Mathf.Min(line,a.y-.14f);
                            float splitDepth=.12f+.26f*joint+.19f*chip;
                            float bite=(1-s)*p.y;
                            float length=level switch
                            {
                                0=>.84f+.15f*chip,
                                1=>.81f+.18f*s,
                                2=>.94f-.29f*bite,
                                3=>.94f-splitDepth*bite-.09f*chip,
                                4=>.94f-.17f*s-.052f*bite,
                                _=>i==0 || i==4 ? .79f : .68f+.068f*chip
                            };
                            float y=level switch
                            {
                                0=>root,
                                1=>water-.16f+.17f*s,
                                2=>line,
                                3=>line+top*(.09f+.14f*chip),
                                4=>water+top*(.61f+.23f*chip),
                                _=>water+top
                            };
                            float slide=(.12f+.16f*twist)*Mathf.Sign(pitch);
                            float centre=.5f+slide*(Mathf.Clamp01((y-water)/height)-.41f);
                            float u=Mathf.Lerp(centre,p.x,length);
                            float v=Mathf.Lerp(.41f+.13f*grain,p.y,length);
                            if(shoulder && level>=3)
                            {
                                float outer=Smooth(.14f,.75f,p.y);
                                if(level==3)
                                    y=Mathf.Min(y,Mathf.Min(a.y-.11f+.31f*outer,water+.50f*top));
                                if(level==4)
                                {
                                    // The rear shoulder sinks into the sill.
                                    // Keep the outer shoulder on its broken
                                    // toe and let the ends run into a saddle.
                                    float heel=a.y-.052f+.045f*(chip-.5f);
                                    float end=Smooth(.39f,.48f,Mathf.Abs(.5f-p.x));
                                    float scarp=water+top*(.53f+.22f*s);
                                    float saddle=Mathf.Lerp(a.y,water+top,.33f+.27f*grain);
                                    float flank=Mathf.Max(outer,end);
                                    y=Mathf.Min(water+top-.015f,Mathf.Lerp(heel,Mathf.Lerp(scarp,saddle,end),flank));
                                    u=Mathf.Clamp01(.5f+(p.x-.5f)*(.94f+.047f*chip+.14f*end));
                                    v=Mathf.Lerp(.018f+.026f*s,.07f+.93f*p.y,flank);
                                }
                                if(level==5)
                                {
                                    u=Mathf.Lerp(.36f+.25f*joint,p.x,.69f+.12f*chip);
                                    // Carry the crest off the rear bearing even
                                    // on the narrower side of a tapering run.
                                    v=.34f+.068f*twist+.425f*v;
                                }
                            }
                            current[i]=Seat(u,v,y);
                        }
                        if(level>0)
                        for(int i=0;i<sides;i++)
                        {
                            int j=(i+1)%sides;
                            float shade=level switch { 2=>.96f, 3=>.49f, 4=>.87f, 5=>1.14f, _=>.66f };
                            float grade=shade*(.73f+.33f*Grain(key+49+i));
                            var p=previous[i]; var q=current[i];
                            var r=current[j]; var s=previous[j];
                            if(Vector3.Dot(r-p,r-p)<Vector3.Dot(s-q,s-q))
                                Surface(p,q,r,s,grade);
                            else Surface(q,r,s,p,grade);
                        }
                        current.CopyTo(previous);
                    }
                    // Unequal caps span the back and the split end. Keep
                    // the large slanted shoulder between the two scarps.
                    // A deeply eroded corner can be concave. Keep
                    // the closing diagonal inside the surviving shelf.
                    void Corner(Vector3 p,Vector3 q,Vector3 r,Vector3 s,float grade)
                    {
                        if(Vector3.Cross(q-p,r-p).y>0 && Vector3.Cross(r-p,s-p).y>0)
                            Surface(p,q,r,s,grade);
                        else Surface(q,r,s,p,grade);
                    }
                    Corner(current[9],current[8],current[1],current[0],.81f);
                    Face(current[1],current[8],current[2],.97f);
                    Face(current[2],current[8],current[7],.86f);
                    Face(current[2],current[7],current[6],1.03f);
                    Face(current[2],current[6],current[5],.79f);
                    Corner(current[5],current[4],current[3],current[2],.78f);
                }
                float angle=direction*(.24f+.34f*bed+.32f*Mathf.Abs(dip));
                if(toe)
                {
                    Block(13,0,1,0,1,crest,angle,false);
                    return;
                }
                // At a working shoulder the waves expose compact stones.
                // Cut across their lower face. In shelter the same run
                // splits into larger, overlapping ridges and shoals.
                if(!high)
                {
                    Block(13,0,1,.01f,1,crest,angle,true);
                    if(width>1)
                        Block(79,.04f+.12f*bed,.41f+.32f*reach,.26f,.99f,
                            crest*(.59f+.34f*bed),-angle*.83f,false);
                    if(width>1.72f)
                        Block(143,.56f+.11f*reach,.98f,.12f,.93f,
                            crest*(.61f+.25f*reach),angle*.74f,false);
                    return;
                }
                float cut=.24f+.53f*reach;
                float top=linked ? .88f+.12f*bed : 1;
                Block(13,0,1,0,1,crest*top,angle,true);
                if(width>.68f)
                {
                    if(cut<.5f)Block(79,.18f*bed,.49f+.31f*reach,.21f,.97f,crest*(.82f+.16f*reach),angle*.91f,true);
                    else Block(79,.16f+.30f*bed,.99f,.32f,1,crest*(.70f+.23f*reach),angle*.87f,true);
                    Block(163,.04f,cut,.39f,1,crest*(.28f+.34f*bed),-angle*.62f,false);
                }
                if(width>1.66f)
                {
                    Block(237,cut-.05f,.99f,.47f,.95f,crest*(.56f+.19f*reach),-angle*.80f,false);
                    Block(317,.14f+.13f*reach,.38f+.22f*reach,.72f,1,crest*(.23f+.22f*bed),angle,false);
                }
            }

            // Long, overlapping shelves, weathered back into the bank.
            // Below the tide their flared feet reach no farther than the
            // original talus. The longest axis follows the local face.
            public void Promontory(Vector3 corner,Vector3 normal,bool reverse,float length)
            {
                const float reach=TalusReach*.001f;
                var along=Vector3.Cross(Vector3.up,normal)*(reverse ? -1 : 1);
                float angle=normal.x==0 ? 0 : Mathf.PI*.5f;
                // Bridge the two cuts with a single oblique prow. As in
                // Talus, bury even the high side of the tilted crown below
                // the bearing. Leave the upper landing surface untouched.
                if(!reverse)
                    Slab(corner-Up(.91f),reach*.45f,.70f,reach*.53f,angle+Range(.35f,.91f),
                        Granite(random.Next(6)),8,tidal:true);
                for(float s=.42f;s<length;)
                {
                    float mass=1-Smooth(.23f,length,s);
                    float width=Mathf.Min(.68f*s,Range(.82f,2.71f)*(.48f+.52f*mass));
                    float depth=Range(.32f,.42f);
                    float height=Range(.57f,.71f);
                    var crest=corner+along*s+normal*(reach-1.37f*depth);
                    float burial=.14f*(1-mass)+Range(.013f,.068f);
                    Slab(crest-Up(1.27f*height+burial),width,height,depth,angle,
                        Granite(random.Next(6)),8,tidal:true);
                    s+=width*Range(1.04f,1.63f);
                }
            }

            public void Fold(Vector3 p,float angle,float span,float mass)
            {
                // Wide, low exposures break through the soil on the lee
                // slope. Sink the roots and keep the original grade intact.
                float height=.09f+.12f*mass;
                Slab(p-Up(.66f*height),span,height,span*Range(.48f,.72f),angle,
                    Granite(random.Next(6)),8,tidal:true);
            }

            // A low succession of dipping plates along each exposed
            // point. Sweep the broader roots inland and the narrower
            // plates down the face. Separate banks use a public seed.
            public void Strata(Vector3 start,Vector3 normal,float length,bool island,bool estuary)
            {
                var tangent=Vector3.Cross(Vector3.up,normal);
                float turn=Mathf.Atan2(tangent.z,tangent.x);
                const float lip=RidgeCoast.BankHeight*.001f;
                const float reach=TalusReach*.001f;
                float phase=Range(0,6.28f);
                float sweep=Range(.16f,.42f);
                float fall=Range(.11f,.31f);
                float scale=island ? 1.65f : 1;
                for(float s=.55f;s<length;s+=Range(1.47f,3.44f))
                {
                    float end=Mathf.Min(s,length-s);
                    float crest=.5f+.5f*Mathf.Cos(phase+s*sweep);
                    float point=1-Smooth(2,14*scale,end);
                    var seat=start+tangent*s;
                    // A dipping bed breaks out at the exposed points, but
                    // disappears under the gravel along sheltered reaches.
                    float sand=ValleySea.Sediment(seat.x,seat.z,estuary);
                    float weight=Mathf.Max(point*(1-.48f*sand),crest*(.94f-.83f*sand));
                    if(weight<.36f || Unit()>.28f+weight) continue;
                    // The top course dips underneath the dry terrace.
                    // A thin toe straddles the wet line. Taper each
                    // span back before turning onto the adjacent face.
                    float width=Mathf.Min(end*.65f,Range(1.15f,2.69f)*(.52f+weight));
                    float depth=Range(.51f,.96f)*(.42f+1.1f*weight);
                    float rise=.49f+weight*Range(.55f,1.05f);
                    var outer=seat+normal*(reach-1.37f*depth);
                    // Stagger crowns. Leave runs of bare cut between ledges.
                    float sink=Mathf.Lerp(1.14f,.71f,weight*(.49f+.51f*crest));
                    if(estuary && !island)sink=Mathf.Max(sink,1.27f);
                    Slab(outer-Up(sink*rise),width,rise,depth,turn,Granite(random.Next(6)),8,tidal:true);
                    if(point<.35f || end<3.5f)continue;
                    float inwardReach=Mathf.Min(end*.56f,3.45f*weight);
                    float pitch=turn+fall+Range(.09f,.33f);
                    float ridge=Range(.36f,1.12f)*weight;
                    var inner=seat-normal*(.41f+1.57f*inwardReach);
                    inner.y=lip-.49f*ridge;
                    Slab(inner,inwardReach,ridge,inwardReach*.67f,pitch,Granite(random.Next(6)),8,tidal:true);
                }
            }

            // The dry line changes grade at the toe, but the exposed beds
            // and their debris run continuously down to the last return.
            public Vector3[,] Inlet(Vector3 a,Vector3 toe,Vector3 btm,int side,List<Vector3>? wall)
            {
                const float water=ValleyFall.Water;
                const float reach=TalusReach*.001f;
                const int rows=12;
                int slope=Mathf.CeilToInt((toe.z-a.z)/StrandStep);
                int count=wall!=null ? wall.Count-1 : slope+Mathf.CeilToInt((btm.z-toe.z)/StrandStep);
                var face=new Vector3[count+1,rows];
                var normal=Vector3.left*side;
                for (int k=0;k<=count;k++)
                {
                    var p=wall!=null ? wall[k] : k<slope ? Vector3.Lerp(a,toe,k/(float)slope)
                                  : k==count ? btm : Vector3.Lerp(toe,btm,(k-slope)/(float)(count-slope));
                    float remaining=Mathf.Min(p.z-a.z,btm.z-p.z);
                    var cut=new TidalFace(p,remaining);
                    float rib=Smooth(.31f,.68f,cut.Fault);
                    float spur=Smooth(.33f,.67f,Mathf.PerlinNoise(92+p.x,31+p.z*.085f));
                    float ledge=Mathf.Min(reach,remaining)*(.10f+.49f*spur+.41f*rib);
                    float run=Mathf.Clamp(cut.Run,0,reach);
                    float crest=p.y-Mathf.Clamp(cut.Fall+.19f*(1-rib),.04f,.24f*(p.y-water));
                    float spray=water+.09f+.19f*cut.Bay;
                    float joint=.40f+.39f*Smooth(.29f,.71f,Mathf.PerlinNoise(16+p.z*.17f,29+p.x));
                    float heel=.08f+.20f*cut.Bay;
                    Vector3 V(float level,float offset)=>new Vector3(p.x,level,p.z)+normal*offset;
                    // Roll the cliff itself above the surveyed rim. Long
                    // broken spurs carry shorter teeth, with shallow saddles
                    // between them. Pinch the return into the original cut
                    // gradually so no ledge ends in a flat underside.
                    float fade=Smooth(0,2.4f,remaining);
                    float grain=Smooth(.24f,.76f,Mathf.PerlinNoise(89+p.z*1.13f,43+p.x));
                    float mass=Mathf.Max(spur,.64f*cut.Bay);
                    float rise=.024f+.062f*grain+mass*(.091f+.21f*rib+.13f*grain);
                    float peak=Mathf.Lerp(Mathf.Lerp(p.y,crest,.42f),p.y+rise,fade);
                    float shoulder=ledge*Mathf.Clamp01(cut.Shoulder);
                    float width=Mathf.Min(reach*.94f,shoulder+.43f*fade*(peak-crest));
                    face[k,0]=p;
                    face[k,1]=V(Mathf.Lerp(p.y,peak,.58f),width*.27f);
                    face[k,2]=V(peak,width*(.55f+.21f*grain));
                    face[k,3]=V(Mathf.Lerp(peak,crest,.12f+.15f*rib),width);
                    face[k,4]=V(crest,shoulder);
                    face[k,5]=V(Mathf.Lerp(spray,crest,joint+.036f),ledge*(.67f-.43f*spur));
                    face[k,6]=V(Mathf.Lerp(spray,crest,joint),ledge*.93f);
                    face[k,7]=V(Mathf.Lerp(spray,crest,heel+.07f),ledge*.57f);
                    face[k,8]=V(Mathf.Lerp(spray,crest,heel),run*(.38f+.60f*cut.Bay));
                    face[k,9]=V(spray,run*(.41f+.43f*rib));
                    face[k,10]=V(water-.14f,run);
                    face[k,11]=V(water-RidgeCoast.Draft*.001f,run*.84f);
                    if (remaining>.34f)
                        Talus(new Vector3(p.x,toe.y,p.z),normal,run,cut.Fault,cut.Bay,remaining);
                }

                // Weight both slopes equally so the thin upward catches
                // survive even next to a tall face. Tag these continuous
                // banks with -2 minus developed metres. Slabs (-1) retain local
                // projection. Both share water-relative wetting.
                var granite=LinearTint(Granite(0));
                var earth=LinearTint(0xc6af86);
                var developed=new float[rows];
                for (int k=0;k<=count;k++)
                for (int r=0;r<rows;r++)
                {
                    if (r==0)
                    {
                        // Measure up from the submerged toe. Each strip
                        // crosses the undercuts once, with no reversal or
                        // stretch where the crest turns back to the bank.
                        for(int j=rows-2;j>=0;j--)
                            developed[j]=developed[j+1]+Vector3.Distance(face[k,j],face[k,j+1]);
                    }
                    var p=face[k,r];
                    var along=face[Mathf.Min(count,k+1),r]-face[Mathf.Max(0,k-1),r];
                    var down=(p-face[k,Mathf.Max(0,r-1)]).normalized+
                             (face[k,Mathf.Min(rows-1,r+1)]-p).normalized;
                    var n=Vector3.Cross(down,along).normalized*side;
                    if (r==0) n=(n+2*Vector3.up).normalized;
                    float exposure=.76f+.70f*Mathf.Abs(p.x-a.x)/reach+.30f*Mathf.Max(0,n.y);
                    var tint=Weather(p,n,granite,exposure);
                    if (r<4) tint=Color.Lerp(tint,earth,1-Smooth(0,4,r));
                    int v=Rock.Add(p,n,tint,new Vector4(-2-developed[r],0,p.y-water,21));
                    if (k==0 || r==0) continue;
                    if (side>0) Rock.Face(v-rows-1,v-rows,v,v-1);
                    else Rock.Face(v-1,v,v-rows,v-rows-1);
                }
                return face;
            }

            // On the unplayable extension a broken outcrop wraps the corner.
            // Leave a wide gap to the playable survey. The broadest axis is
            // less than 5 m, the fractured envelope less than 7 m.
            public void Return(Vector3 start,Vector3 rim,int side)
            {
                float length=Mathf.Abs(rim.x-start.x);
                for(float along=length-10;along>-22;along-=Range(1.3f,3.1f))
                {
                    float bay=Mathf.PerlinNoise(35+rim.z*.65f,27+along*.095f);
                    if(Mathf.Abs(along)>6 && bay<.39f)continue;
                    float size=Mathf.Abs(along)<4 ? 1 : Mathf.Clamp01((bay-.26f)*1.72f);
                    float retreat=Range(.2f,2.3f);
                    float w=Range(1.6f,2.7f)+size*2.1f;
                    float d=Range(.9f,1.6f)+size*1.2f;
                    float x=rim.x-side*(along>=0 ? along : retreat);
                    float z=rim.z+(along>=0 ? -retreat : along);
                    // Bury the flared underside through the bed at the
                    // broadest possible reach on the 56 metre fade.
                    const float sink=6.1f;
                    var foot=new Vector3(x,rim.y-sink,z);
                    Slab(foot,w,sink+Range(0,1.3f)+size*2.9f,d,along>=0 ? 0 : Mathf.PI*.5f,
                        Granite(random.Next(6)),8,tidal:true);
                    int j=random.Next(8);
                    var root=Vector3.Lerp(crown[j],crown[(j+1)%8],.49f);
                    if(root.y<rim.y+.18f)continue;
                    float scale=Mathf.Min(Range(.85f,1.64f),2.4f/PlantRadius("NurseryGreen"));
                    leaves.AddStand("NurseryGreen",Matrix4x4.TRS(root-Up(.05f),
                        Quaternion.Euler(0,random.Next(360),0),new Vector3(scale,scale*.71f,scale)));
                }
            }

            // Use the ravine's eroded cross sections, with the long axis
            // parallel to the local strike. Every keel sinks into the bank,
            // every crest remains below the dry shoe of a landing craft.
            // One broken nose per surveyed turn. Even the wide base ring
            // is contained in the same wet strip as the adjacent stones.
            public void ReturnStone(Vector3 corner)
            {
                float scale=TalusReach*.001f;
                float rise=Range(.61f,.94f);
                Slab(corner-Up(1.27f*rise+.02f),scale*.54f,rise,scale*.45f,Range(.04f,3f),
                    Granite(random.Next(6)),8,tidal:true);
            }

            public void Talus(Vector3 lip,Vector3 normal,float run,float fault,float bay,float remaining,float sand=0)
            {
                // Large fractured lenses give way to runs of smaller
                // chips. Leave open stretches of the darker cut between.
                float shoulder=1-Mathf.SmoothStep(0,1,remaining/TalusShoulder);
                if (Unit()>.14f+.68f*bay+.72f*shoulder) return;
                float angle=normal.x==0 ? 0 : Mathf.PI*.5f;
                float reach=TalusReach*.001f;
                float mass=Mathf.Max(shoulder,Mathf.Max(fault,bay));
                float rise=Range(.53f,.94f)+.22f*mass;
                float width=Mathf.Min(.59f*remaining,Range(.24f,.51f+.63f*mass));
                float depth=reach*Range(.26f,.46f);
                // The shared slab's axis reach is below 1.37 times its
                // radius. Its peak including both tilts stays below 1.27.
                float runout=Mathf.Min(.055f+run*.72f,reach-1.37f*depth);
                // Bury the same course progressively in fine sediment.
                // Retain the draw sequence for the independent river inlet.
                float sink=Mathf.Max(.74f,1.27f*rise+Range(.013f,.099f))+.48f*sand;
                var root=lip+normal*runout-Up(sink);
                Slab(root,width,rise,depth,angle,Granite(random.Next(6)),7,tidal:true);
                if (Unit()>.55f) return;
                float scale=Range(.30f,.63f);
                float sign=Unit()<.5f ? -1 : 1;
                // A chip on the outward shelf stays below the dominant crest.
                var chip=root+Radial(angle)*(width*.71f*sign)+normal*(depth*.33f);
                Slab(chip,width*scale,rise*scale,depth*scale,angle,Granite(random.Next(6)),5,tidal:true);
            }

            // The same tilted stone rings as the inlet, in the actual
            // tangent frame of the exposed point. Their bases penetrate
            // the submerged cut and even their high corners stay below
            // the dry bearing. Leave the entire turning reserve intact.
            public void CapeToe(Vector3 lip,Vector3 normal,float toe,float remaining,float fault,float bay,
                float sand,float bed,bool scoured)
            {
                float mass=Smooth(.27f,.71f,.61f*fault+.39f*bay);
                if(Unit()>.17f+.37f*mass+.16f*(1-sand))return;
                var along=Vector3.Cross(Vector3.up,normal);
                float angle=Mathf.Atan2(along.z,along.x);
                const float reach=TalusReach*.001f;
                const float water=ValleyFall.Water;
                const float root=water-RidgeCoast.Draft*.001f;
                void Stone(float shift,float width,float depth,float exposure,int sides)
                {
                    // Slab spans less than 1.37 radii on either axis.
                    // Clamp against the surveyed face and both ends of
                    // its chord, including each smaller companion chip.
                    float margin=1.37f*depth;
                    float outcrop=Mathf.Clamp(toe-depth*.16f,margin,reach-margin);
                    float span=Mathf.Min(width,(remaining*.66f-Mathf.Abs(shift))/1.37f);
                    var foot=lip+along*shift+normal*outcrop;
                    foot.y=root;
                    // Leave the fragments at the buried foot of the
                    // freshly exposed sheets, preserving the draw stream.
                    if(scoured)exposure*=.29f;
                    Slab(foot,span,water-root+exposure,depth,angle,Granite(random.Next(6)),sides,tidal:true);
                }
                float scale=Range(.56f,1)*(.45f+.55f*mass);
                float radius=.21f+.50f*scale;
                // The toe of a resistant bed fractures into longer, flatter
                // plates. Use the existing roots and count. Even a 1.27x
                // crown over the 0.9 m draft ends below the dry bearing.
                Stone(0,radius*(1+.90f*bed),.11f+.08f*scale,.09f+.22f*scale+.055f*bed,7);
                if(Unit()<.44f+.23f*sand)
                    Stone(radius*.63f,Range(.08f,.22f),Range(.06f,.10f),Range(.03f,.12f),5);
            }

            public void TidalRock(RidgeCoast coast,(int L,int T,int R,int B) box,int station,int seed,RidgeScaleSnapshot scaleSnapshot)
            {
                int x0=(box.L+box.R)/2,y0=(box.T+box.B)/2;
                var centre=RidgeField.World(x0,y0,station);
                float halfX=(box.R-box.L)*.0005f,halfZ=(box.B-box.T)*.0005f;
                float height=Mathf.Min(halfX,halfZ);
                const float grade=(RidgeMap.ShelfRise-RidgeCoast.BankHeight)/(float)RidgeCoast.Slope;
                float Room(Vector3 foot) => Mathf.Min(halfX-Mathf.Abs(foot.x-centre.x),
                    halfZ-Mathf.Abs(foot.z-centre.z))-RidgePlanting.WindMargin;
                void Scrub(Vector3 foot,float mass)
                {
                    string key=random.Next(12)==0 ? "NurseryBloom" : "NurseryGreen";
                    float scale=Mathf.Min(mass,Room(foot)/PlantRadius(key));
                    if(scale<.28f)return;
                    var size=new Vector3(scale,scale*Range(.52f,.98f),scale*.86f);
                    leaves.AddStand(key,Matrix4x4.TRS(foot-Up(.04f),Quaternion.Euler(0,random.Next(360),0),size));
                }
                void Spur(float u,float v,float breadth,float depth,float lift,bool grove=false)
                {
                    // Variable partitions overlap a dominant spine. Keep the
                    // widest fractured ring inside its public obstruction.
                    float w=halfX*Mathf.Min(breadth,(1-Mathf.Abs(u))*.68f);
                    float d=halfZ*Mathf.Min(depth,(1-Mathf.Abs(v))*.68f);
                    int x=x0+Mathf.RoundToInt(u*halfX*1000),y=y0-Mathf.RoundToInt(v*halfZ*1000);
                    var p=RidgeField.World(x,y,station);
                    float h=height*lift;
                    p.y=coast.Grade(x,y)*.001f-.12f-Mathf.Max(0,1.4f*d*grade-h*.24f);
                    Slab(p,w,h,d,0,Granite(random.Next(7)),8);
                    int sector=random.Next(8);
                    // Choose the high seam of the dominant mass. A tree on
                    // a lower spur can pass through its larger neighbour.
                    if(grove)
                        for(int j=0;j<8;j++)
                            if(crown[j].y+crown[(j+1)%8].y>crown[sector].y+crown[(sector+1)%8].y)
                                sector=j;
                    var edge=Vector3.Lerp(crown[sector],crown[(sector+1)%8],.46f);
                    Scrub(edge,grove ? Range(1.64f,2.25f) : Range(.72f,1.36f));
                    if(!grove)return;
                    for(int i=0;i<5;i++)
                    {
                        int j=(sector+i+6)%8;
                        Scrub(Vector3.Lerp(crown[j],crown[(j+1)%8],Range(.13f,.87f)),Range(.84f,1.94f));
                    }
                    // A trunk shares its actual crest seam with low growth,
                    // surrounded by broken stone rather than an isolated cap.
                    var foot=edge-Up(.12f);
                    int form=(seed+sector)%3;
                    var (name,original,_)=RidgeEast.TreeDesign(form);
                    float radius=Mathf.Max(PlantRadius(name+"Wood",scaleSnapshot),PlantRadius(name+"Leaf",scaleSnapshot));
                    float tree=Mathf.Min(Range(4.5f,8.4f),original*Room(foot)/(radius*.83f));
                    if(tree>1.9f)Crown(Rock,leaves,foot,form,tree,random.Next(360),.83f);
                }
                float sign=seed%2==0 ? 1 : -1;
                Spur(sign*Range(.11f,.29f),Range(-.16f,.23f),.49f,.52f,Range(1.15f,1.36f),true);
                Spur(-sign*Range(.18f,.37f),Range(-.27f,-.04f),.39f,.42f,Range(.51f,.67f));
                Spur(sign*Range(.05f,.35f),Range(.35f,.54f),.32f,.28f,Range(.42f,.63f));
                float phase=Range(0,6.28f);
                for (int k=0;k<9;k++)
                {
                    var dir=Radial(phase+(k+Range(-.24f,.24f))*Mathf.PI*2/9);
                    float r=Range(.51f,.79f);
                    Spur(r*dir.x,r*dir.z,Range(.14f,.35f),Range(.19f,.31f),
                        Range(.12f,.37f)+.17f*Mathf.Max(0,dir.z));
                }
            }
        }
    }
}
