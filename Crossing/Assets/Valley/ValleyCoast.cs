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

        // The same damp hollows swallow the toes of exposed stone on
        // inland rises and on the approach above the tide.
        private static float SlateCover(float sheet,float crown,float wet) =>
            Smooth(.08f,.79f,sheet+.37f*crown-.26f*wet);

        // On the second approach, use the surveyed crests as the
        // bedding origins. One contact shared by terrain and roots,
        // independent of observation, working sites or clearing.
        internal static bool ForeshoreSlate(RidgeMap map,RidgeCoast coast,int x,int y,out float slate)
        {
            slate=0;
            if (y>coast.ShelfTop-RidgeCoast.Slope ||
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
            slate=Smooth(45,640,rise)*SlateCover(strongest,crown,wet);
            if (slate<1)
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

        // World metres. The rock material and its supporting geometry
        // follow the same outcrop belt through land, shallows and islands.
        private static float Lithology(RidgeMap map,Vector3 p) => (float)map.Geology.Mineral(p.x,p.z);

        // A chord endpoint is usually an ordinary point on a longer beach.
        // Sweep one section through it. Only the two open ends of a bank
        // return to the bearing. Match by survey millimetres, independent of
        // which direction the chart happened to emit each island or cape.
        private readonly struct StrandTurn
        {
            internal readonly Vector3 axis;
            internal readonly float radius, bend;
            private readonly bool joined;

            private StrandTurn(Vector3 normal,float half)
            {
                axis=normal;
                radius=half;
                bend=0;
                joined=false;
            }

            private StrandTurn(StrandTurn first,Vector3 normal,float half)
            {
                var sum=first.axis+normal;
                radius=Mathf.Min(first.radius,half);
                float span=sum.magnitude;
                joined=span>1e-4f;
                axis=joined ? sum/span : normal;
                bend=joined ? (first.axis-normal).magnitude/span : 0;
            }

            internal static Dictionary<(int,int),StrandTurn> Trace(RidgeCoast coast)
            {
                var turns=new Dictionary<(int,int),StrandTurn>();
                void Meet(int x,int y,Vector3 normal,float half)
                {
                    turns[(x,y)]=turns.TryGetValue((x,y),out var first)
                        ? new StrandTurn(first,normal,half) : new StrandTurn(normal,half);
                }
                foreach(var edge in coast.Shores)
                {
                    var end=edge.At(edge.Length);
                    var normal=new Vector3(edge.DX,0,-edge.DY);
                    Meet(edge.X,edge.Y,normal,edge.Length*.0005f);
                    Meet(end.X,end.Y,normal,edge.Length*.0005f);
                }
                foreach(var cut in coast.Cuts)
                {
                    var span=new Vector3(cut.EndY-cut.Y,0,cut.EndX-cut.X);
                    float half=span.magnitude*.0005f;
                    var normal=span.normalized;
                    Meet(cut.X,cut.Y,normal,half);
                    Meet(cut.EndX,cut.EndY,normal,half);
                }
                return turns;
            }

            // The shared bisector meets each straight run over at most half
            // the shorter chord. In edge coordinates its tangent offset per
            // metre outward is tan(turn/2)*t². Limit offset × derivative to
            // 0.8 over either neighbouring mesh interval so the sweep cannot
            // fold back on a tight inside bend, even below the water.
            private Vector3 Across(Vector3 normal,float along,ref float room)
            {
                if(!joined)
                {
                    if(along<radius)room=Mathf.Min(room,along*radius/(radius-along));
                    return normal;
                }
                float near=1-Mathf.Max(0,along-StrandStep)/radius;
                if(bend>0 && near>0)room=Mathf.Min(room,.4f*radius/(bend*near));
                if(along>=radius)return normal;
                float t=1-along/radius;
                if(along==0)return axis;
                return Vector3.Lerp(normal,axis/Vector3.Dot(axis,normal),t*t).normalized;
            }

            internal Vector3 Station(StrandTurn end,Vector3 normal,float length,float along,out float room)
            {
                room=float.PositiveInfinity;
                var across=Across(normal,along,ref room);
                return end.Across(across,length-along,ref room);
            }
        }

        private readonly struct TidalFace
        {
            internal readonly float Fault, Bay, Run, Shoulder, Fall;
            internal TidalFace(Vector3 p,float remaining,float sand=0)
            {
                Fault=Mathf.Clamp01(Mathf.PerlinNoise(47+p.x*.47f,13+p.z*.47f));
                Bay=Mathf.SmoothStep(0,1,(Mathf.PerlinNoise(7+p.z*.14f,18+p.x*.14f)-.23f)*2);
                float seam=Mathf.PerlinNoise(84+p.x*1.43f,63+p.z*1.43f);
                // Broaden and lower the shoulder where a gravel fan
                // reaches the tide. Both roots and strata stop inside
                // the same turning allowance, including on short returns.
                float stone=.11f+.21f*Fault+.49f*Bay+.19f*seam;
                float head=p.y-ValleyFall.Water;
                float beach=1-Smooth(.16f,.61f,head);
                float gravel=Mathf.Lerp(sand,1,beach);
                Run=TalusReach*.001f*Mathf.Clamp01(Mathf.Lerp(stone,.55f+.32f*Bay+.13f*seam,gravel))*
                    Mathf.Clamp01(remaining/.82f);
                Shoulder=Mathf.Lerp(.12f+.31f*Fault+.29f*seam,.33f+.14f*seam,gravel);
                float drop=Mathf.Lerp(.041f+.13f*(1-Fault)+.18f*(1-seam),.21f+.12f*(1-Fault),sand);
                Fall=Mathf.Lerp(Mathf.Min(.64f*head,drop),head*Shoulder,beach);
            }
        }

        // Intersect the same public mineral frame with the surf on both
        // sides of a joint. Broad resistant noses alternate with troughs
        // where talus collects and the submerged ledge breaks up.
        private static float SurfFold(RidgeMap map,Vector3 p)
        {
            var bed=map.Geology;
            float s=bed.East*p.x+bed.North*p.z+bed.Along;
            float t=bed.North*p.x-bed.East*p.z+bed.Across;
            float crown=Mathf.Sin(.24f*s+.28f*t+.77f*Mathf.Sin(.15f*t-.12f*s));
            float dip=Mathf.Sin(.14f*s-.18f*t+.59f*Mathf.Sin(.17f*t+.06f*s));
            return .5f+.27f*crown+.23f*dip;
        }

        // Sample across the fall line. A spur loses its soil to both
        // sides. A gully receives both slopes and interrupts a rocky bed.
        // Use one fold through the tidal, river and dry parts of a reach.
        private readonly struct Breakline
        {
            internal readonly float Ribs,Gully,Wet,Side;
            // Blocks survive on high shoulders, sheets on intermediate
            // grades, and tidal steps on sheltered flanks of the same fold.
            internal readonly int Form;
            internal Breakline(RidgeMap map,Vector3 p,Vector3 along,float slope)
            {
                const float reach=2*GridPitch;
                float Grade(Vector3 q)=>SurveyGrade(map,q);
                float left=Grade(p-along*reach),right=Grade(p+along*reach),h=Grade(p);
                float bend=(h-.5f*(left+right))/reach;
                Gully=Smooth(.03f,.47f,-bend);
                Wet=1-Smooth(.12f,2.76f,h-ValleyFall.Water);
                var grain=map.Geology;
                float strike=along.x*grain.East+along.z*grain.North;
                float fold=SurfFold(map,p);
                Side=left-right+strike*reach*(fold-.5f)<0 ? -1 : 1;
                float resistant=Smooth(.14f,.78f,Mathf.Abs(2*Lithology(map,p)-1));
                float bare=Smooth(.12f,1.14f,slope);
                float exposed=.48f*fold+.23f*resistant+.32f*bare+.24f*bend-.27f*Gully-.11f*Wet;
                float trial=RidgeGrove.StudyAt(p,2);
                // Leave room for sloped splays on a hard shore. Only a
                // projecting fold exposes a fully upended cross-section.
                float seam=.59f*Smooth(.041f,1.24f,exposed)+.34f*fold;
                Ribs=Mathf.Lerp(seam,trial>0 ? 1 : 0,Mathf.Abs(trial));
                // A hard cliff exposes its steeply inclined ribs. The
                // broad middle range breaks into fingers of stone and a
                // scoured runout before abrasion leaves only low steps.
                float weather=Ribs+.11f*bend-.07f*Wet-.08f*Gully;
                Form=weather>.78f ? 1 : weather<.19f ? -1 : 0;
            }
        }

        // The height of the lip alone cannot distinguish a thin strip at
        // the foot of a cliff from a deep sand flat. Read the backing rise,
        // then expose the resistant beds through the same tide and sward.
        private const float FootDepth=5.4f;
        private static float RockyFoot(RidgeMap map,RidgeCoast coast,Vector3 p,Vector3 face)=>
            RockyFoot(map,coast,p,face,out _);

        private static float RockyFoot(RidgeMap map,RidgeCoast coast,Vector3 p,Vector3 face,out float rise)
        {
            var back=p-FootDepth*face;
            rise=.001f*RimGrade(map,coast,back.x,back.z)-p.y;
            float steep=Smooth(.73f,4.8f,rise);
            if(steep<=0)return 0;
            float strike=Lithology(map,p);
            float seam=Mathf.PerlinNoise(18+.17f*p.x+.21f*p.z,46+.38f*p.z-.14f*p.x);
            return steep*Smooth(.17f,.74f,.47f*strike+.53f*seam);
        }

        // Keep the rise on the landward side. The exposed crown breaks up
        // on a sediment fan. Both the mesh and the rooted fringe use the
        // same section down to the actual survey lip.
        private readonly struct StrandShelf
        {
            internal readonly float Heel,Rise,ShoulderHeight,Stone,Tilt,Reef,Burial,Crag,Backing;
            internal const float Shoulder=.46f, Crest=.17f, ShoulderRise=.67f;

            internal StrandShelf(RidgeMap map,RidgeCoast coast,Vector3 p,Vector3 across,float room,float sand,TidalFace cut)
            {
                float shear=Mathf.PerlinNoise(71+.23f*p.x,41+.26f*p.z);
                Reef=ValleySea.Reef(p.x,p.z);
                // A high bed can fracture above the mark. Do not pile
                // a second continuous crest onto the sloping dry beach.
                float ledge=Smooth(.17f,.67f,p.y-ValleyFall.Water);
                float foot=RockyFoot(map,coast,p,across,out float backing);
                Backing=Smooth(1.16f,FootDepth,backing);
                // A low bench can extend past the first sample and hide
                // the bluff that sheds these beds. Read two more relief
                // cells behind it. A flat or falling beach has no support.
                float bench=(1-ledge)*Smooth(.21f,.84f,backing)*Smooth(0,FootDepth,room);
                if(bench>0 && Backing<1)
                {
                    var high=p-across*(FootDepth+2*GridPitch);
                    float rise=RimGrade(map,coast,high.x,high.z)*.001f-p.y;
                    Backing=Mathf.Max(Backing,bench*Smooth(.67f,4.1f,rise-backing));
                }
                Crag=foot*Smooth(2.6f,8.6f,backing)*Smooth(0,1.84f,room);
                float stone=ledge*Smooth(.19f,.82f,Lithology(map,p)+.28f*(shear-.5f));
                float plate=Backing*bench*Smooth(.13f,.76f,.44f*shear+.56f*cut.Fault);
                Stone=Mathf.Max(foot,Mathf.Max(stone,plate));
                Tilt=.22f+.56f*shear+.16f*cut.Bay;
                float spread=Smooth(0,1.84f,room);
                Heel=Mathf.Min(room,.71f+1.77f*cut.Fault+1.22f*cut.Bay+1.59f*(1-.89f*Stone));
                float rib=Smooth(.24f,.75f,Stone+.31f*(cut.Fault-.5f)+.22f*(Reef-.5f));
                // On low lips the relief comes from the broken courses.
                // Do not raise a continuous second ridge over the wash.
                Rise=spread*Mathf.Lerp(-.037f,(1-.74f*sand)*(.17f+cut.Bay+.56f*Reef),rib*ledge);
                ShoulderHeight=Rise*ShoulderRise;
                if(plate>0)
                {
                    // Flush, broken veneers on a working bench. Follow the
                    // surveyed rise and stay inside the existing 70 mm
                    // exposed-rock allowance. Never raise the bearing.
                    var crown=p-across*(Heel*Crest);
                    var root=p-across*(Heel*Shoulder);
                    float front=.001f*RimGrade(map,coast,crown.x,crown.z)-p.y;
                    float rear=.001f*RimGrade(map,coast,root.x,root.z)-p.y;
                    Rise=Mathf.Lerp(Rise,front+.067f,plate);
                    ShoulderHeight=Mathf.Lerp(ShoulderHeight,rear+.049f,plate);
                }
                var heel=p-across*Heel;
                Burial=Mathf.Min(0,RimGrade(map,coast,heel.x,heel.z)*.001f-p.y)-.17f*spread;
            }

            internal float Height(float inward)
            {
                if(Heel<=0 || inward>=Heel)return 0;
                float t=inward/Heel;
                if(t<=Crest)return Mathf.Max(0,Rise*t/Crest);
                if(t<=Shoulder)return Mathf.Max(0,Mathf.Lerp(Rise,ShoulderHeight,(t-Crest)/(Shoulder-Crest)));
                return Mathf.Max(0,Mathf.Lerp(ShoulderHeight,Burial,(t-Shoulder)/(1-Shoulder)));
            }
        }

        // Every cut is a working edge. An axis-aligned bearing can still
        // carry the same mineral ribs and scoured hollows as a slanting
        // one. Roots and the mesh need the same run to the first ledge.
        private readonly struct WashProfile
        {
            internal readonly float Fold,Inlet,Scour,Shelf,Seam,Wall,Tongue,Channel,Run;
            internal readonly float Shoal,Depression,Flake,KneeRelief;
            internal WashProfile(RidgeMap map,Vector3 p,float room,float remaining,TidalFace cut,StrandShelf bank)
            {
                float low=(1-Smooth(.17f,.58f,p.y-ValleyFall.Water))*Smooth(0,1.1f,remaining);
                Scour=low*Smooth(.23f,.73f,.63f*cut.Fault+.37f*bank.Reef);
                Fold=SurfFold(map,p);
                Inlet=Smooth(0,1.23f,remaining);
                Shelf=Inlet*Smooth(.16f,.73f,.54f*Fold+.29f*bank.Stone+.17f*bank.Reef);
                Seam=Shelf*Smooth(.15f,.74f,.61f*cut.Fault+.39f*cut.Bay);
                float reach=Mathf.Min(room,TalusReach*.001f);
                float run=Mathf.Lerp(cut.Run*(1-.76f*Scour),reach*(.07f+.86f*Fold),bank.Crag);
                run=Mathf.Lerp(run,reach*(.17f+.80f*Seam),Shelf);
                // Partings pass through the wet lip into the drowned bed.
                // Both sides of a joint close on the same bisector and the
                // survey itself still owns every dry vertex and sounding.
                Wall=Inlet*Mathf.Max(bank.Backing,bank.Stone);
                Shoal=Depression=Flake=KneeRelief=0;
                Tongue=0;
                if(Wall>0)
                {
                    var grain=map.Geology;
                    float s=p.x*grain.East+p.z*grain.North+grain.Along;
                    float t=p.x*grain.North-p.z*grain.East+grain.Across;
                    float joint=.61f*Mathf.Sin(1.32f*s+.73f*t+3.1f*cut.Fault)
                        +.39f*Mathf.Sin(.71f*s-1.82f*t+2.6f*cut.Bay);
                    // The same bed continues into the shallows. A positive
                    // return holds a toe above water. Its recessed side
                    // grades into a drowned channel, leaving the survey lip.
                    Landscape.TideRays(s,t,out float toe,out float floor,out float flake);
                    KneeRelief=Wall*toe;
                    float split=Smooth(-.21f,.20f,toe+.24f*joint);
                    Tongue=split*Smooth(-.74f,.14f,joint+.39f*(bank.Stone-.5f));
                    Shoal=Wall*Smooth(-.32f,.37f,floor+.16f*joint);
                    Depression=Wall*Smooth(.04f,.47f,-floor-.13f*joint);
                    Flake=Wall*flake;
                    run=Mathf.Lerp(run,reach*(.096f+.89f*Tongue),Wall);
                }
                Channel=Wall*(1-Tongue);
                Run=Mathf.Clamp(run,0,reach);
            }
        }

        // The clipped dry face and the first wet station use the same
        // height, even where rounding an oblique point toward the sea
        // would ask the ordinary ground query for open water.
        private static int RimGrade(RidgeMap map,RidgeCoast coast,float x,float z)=>
            coast.DryGrade(RidgeLayout.OriginX+Mathf.RoundToInt(x*1000),map.MainY-Mathf.RoundToInt(z*1000));

        private static float SurveyGrade(RidgeMap map,Vector3 p)=>
            map.Grade(RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000),map.MainY-Mathf.RoundToInt(p.z*1000))*.001f;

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
                // Salt grass in the wash, broader fronds in soil held
                // behind it. Break at bare stone, including the corners
                // of short segments that used to force a row of ferns.
                int bank=foot.x<0 ? 0 : 1;
                float sand=ValleySea.Sediment(foot.x,foot.z);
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
            }
            foreach (var edge in coast.Shores)
            {
                for (int at=220;at<edge.Length;at+=random.Next(2300,8500))
                {
                    var site=edge.At(at);
                    float hollow=Mathf.PerlinNoise((site.X-RidgeLayout.OriginX)*.000103f+31,
                        (map.MainY-site.Y)*.000103f+23);
                    bool shoulder=Mathf.Min(at,edge.Length-at)<4400;
                    if (!shoulder && hollow<.36f) continue;
                    // A low spreading fringe interrupted by deeper thickets
                    // around the returns. The seed is local to this chart.
                    float vigor=Mathf.SmoothStep(.2f,1,(hollow-.36f)*3.9f);
                    int count=3+Mathf.RoundToInt(vigor*random.Next(8,17));
                    int depth=random.Next(240,Mathf.RoundToInt(450+6200*vigor));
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
                        if (!fringe)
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
            var turns=StrandTurn.Trace(coast);
            foreach (var edge in coast.Shores)
            {
                var end=edge.At(edge.Length);
                var first=turns[(edge.X,edge.Y)];
                var last=turns[(end.X,end.Y)];
                var a=RidgeField.World(edge.X,edge.Y,map.Station);
                var b=RidgeField.World(end.X,end.Y,map.Station);
                a.y=b.y=0;
                var normal=new Vector3(edge.DX,0,-edge.DY);
                float length=(b-a).magnitude;
                int count=Mathf.Max(1,Mathf.CeilToInt(length/StrandStep));
                float offset=Range(0,29);
                for (int k=0;k<count;k++)
                {
                    var p=Vector3.Lerp(a,b,k/(float)count);
                    float remaining=Mathf.Min(k,count-k)*length/count;
                    p.y=RimGrade(map,coast,p.x,p.z)*.001f;
                    var across=first.Station(last,normal,length,k*length/count,out float room);
                    float sand=ValleySea.Sediment(p.x,p.z);
                    var cut=new TidalFace(p,room,sand);
                    float reedbed=Mathf.PerlinNoise(p.x*.121f+76+offset,p.z*.121f+21);
                    float bend=1-Mathf.SmoothStep(0,1,remaining/3.8f);
                    float mass=Mathf.SmoothStep(0,1,(reedbed+.16f*cut.Bay+.35f*bend-.55f)*3.6f);
                    if(mass<.08f) continue;
                    // Separate clumps on the crest from pockets in the
                    // stone. Even a dense bed leaves gaps at the water.
                    float hollow=Mathf.PerlinNoise(83+p.x*.89f,p.z*.89f+offset);
                    float green=Mathf.SmoothStep(0,1,(hollow-.26f)*2.3f);
                    var bank=new StrandShelf(map,coast,p,across,room,sand,cut);
                    // A standing row on a cliff lip hides the contact.
                    // Narrow each colony around a damp, sheltered pocket.
                    mass*=1-Smooth(.22f,.74f,bank.Stone+.26f*(.52f-hollow));
                    if(mass<.11f)continue;
                    void Tuft(float reach,float fall,float height)
                    {
                        float spread=Mathf.Min(Range(.78f,1.24f)*height,
                            (TalusReach*.001f-reach-RidgePlanting.WindMargin)/original);
                        if(spread<.3f) return;
                        var foot=p+across*reach;
                        foot.y=reach<0 ? Mathf.Max(RimGrade(map,coast,foot.x,foot.z)*.001f,p.y+bank.Height(-reach)) :
                            p.y-fall;
                        foot.y-=.027f;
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
                    var wash=new WashProfile(map,p,room,remaining,cut,bank);
                    float shelf=cut.Shoulder*wash.Run;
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
            Riparian(map,coast,plants);
            Landscape.GrowFaults(map,coast,plants,turns);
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
            Estuary(RidgeMap map,RidgeCoast coast,System.Action<ValleyMesh> inlandPage,
                ValleyMesh? canopy=null,ValleySea.Chart? chart=null,ValleyMesh? retiredBank=null)
        {
            if(inlandPage==null)throw new System.ArgumentNullException(nameof(inlandPage));
            var (dry,strand)=ValleyMesh.BeginTidalBank(retiredBank);
            var submerged=ValleyMesh.SurveySurface();
            submerged.SmoothSharedVertices=true;
            var uplands=new Landscape(canopy ?? new ValleyMesh(),map.Dress(0)+9817,true,ValleyMesh.SurveySurface());
            var wash=new Landscape(new ValleyMesh(),map.Dress(1)+9329,true,strand);
            var shingle=new Landscape(new ValleyMesh(),map.Dress(0)+4421,true,strand);
            float X(int x)=>(x-RidgeLayout.OriginX)*.001f;
            float Z(int y)=>(map.MainY-y)*.001f;
            const float water=ValleyFall.Water;
            const float lip=RidgeCoast.BankHeight*.001f;
            float flankLimit=map.Margin*.001f;
            const float fade=EstuaryFade;
            const float deep=water-18;
            float mouth=Z(coast.ShelfTop);

            // Locate the two first points in the survey. Each is an
            // endpoint shared by the rising and returning arcs. Keep the
            // original chart, including its shoulder and apron, immutable.
            float sideStart=coast.SideStart*.001f;
            Vector2 westPoint=default,eastPoint=default;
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
            // Turn the same beds across the raised woodland. The real
            // public fold alone determines whether they reach the surface.
            Vector2 woodWest=default,woodEast=default,westSummit=default,eastSummit=default;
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
            // Below the last woodland rise the same beds emerge flush
            // with the terrace. Stop before the first public working seam,
            // independent of any placed dock or observed service drive.
            var pier=RidgePier.For(map.Scale);
            int serviceDepth=pier.ServiceDistance;
            float duneEdge=Z(Dune(coast,serviceDepth+Mathf.CeilToInt(1000*StrandRadius)));
            // Leave two survey cells outside the scaled landing. The
            // signed gap saturates inland, so larger services can opt out.
            float apronGap=(serviceDepth+2*RidgeMap.ReliefPitch)*.001f;
            // On dry tag 21 only, A is exposed mineral. Preserve the
            // sounding's sediment, cover and reach in RGB. Include the
            // exact intersection points inserted by diagonal clipping.
            Color32 Deposit(float x,float z,float height,float gap,Color32 value)
            {
                if (height==lip && gap>apronGap &&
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
                bool lifted=height>lip;
                if (!lifted && (height!=lip || gap>=OutcropDepth)) return value;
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
            var mineral=new byte[xx.Length,yy.Length];
            int mouthHalf=map.NorthOutletHalf;
            float StrandDistance(int i,int j)=>Mathf.Min(Mathf.Min(18,band[i,j].Gap),
                mouthHalf==0 ? 18 : .001f*Mathf.Max(0,Mathf.Abs(xx[i]-RidgeLayout.OriginX)-mouthHalf));
            // The sounding reaches zero at the surveyed lip. Sink the hidden
            // bed a little farther, so a corner with three zero soundings
            // cannot leave an opaque triangle coplanar with the sea.
            const float bedRecess=.13f;
            float Bed(int i,int j)=>mouthHalf>0 && yy[j]==coast.ShelfTop &&
                Mathf.Abs(xx[i]-RidgeLayout.OriginX)<=mouthHalf
                ? map.Grade(xx[i],yy[j])*.001f
                : water-Mathf.Max(bedRecess,band[i,j].Depth(ValleySea.Sounding(coast,xx[i],yy[j])));
            // The rear slopes meet the two river terraces and the inlet.
            // Continue the underlying face normal through a clipped
            // triangle. The water plane does not tilt the dry crest.
            Vector3 FaceNormal(int x,int y)
            {
                const int sample=250;
                int dx=coast.DryGrade(x-sample,y)-coast.DryGrade(x+sample,y);
                int dz=coast.DryGrade(x,y+sample)-coast.DryGrade(x,y-sample);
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
                // Carry the wider resistant shelf across the lip. Its ribs
                // run through the finer cleavage instead of ending in a
                // uniform collar at the high-water mark.
                float reef=ValleySea.Reef(x,z);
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
                ridge=Mathf.Max(ridge,reef*(.78f+.22f*point));
                span=Mathf.Max(span,Mathf.Lerp(TalusShoulder,OutcropDepth,ridge));
                stone=Mathf.Max(stone*(.46f+.54f*reef),ridge*(1-.46f*fines));
                return (byte)Mathf.RoundToInt(255*stone*end*(1-Smooth(.58f,span,gap)));
            }
            // Use the ends of real work faces to locate the exposed ribs.
            // The shoulders and drives exist in the survey, irrespective of
            // which occupant or installation a particular seat can see.
            var stations=new List<ShoreEdge>();
            foreach(var e in coast.Shores)
                if(e.Region<RidgeMap.Banks && e.Length>=2*coast.DockFrontHalf) stations.Add(e);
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
                    mouthHalf>0 && Mathf.Abs(sx-RidgeLayout.OriginX)<=mouthHalf ||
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
                    float offset=outside+coast.DockFrontHalf*.001f;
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
            // The inland surface stores meadow light in alpha. A dry
            // cape keeps mineral exposure there and carries meadow light
            // above the top marker in Y. Bed tops keep 1, cut faces 0.
            Vector4 TopEdge(float x,float z,float h,float gap,bool emerged)
            {
                float opening=0;
                if(emerged && h>water)
                {
                    int u=RidgeLayout.OriginX+Mathf.RoundToInt(x*1000);
                    int v=map.MainY-Mathf.RoundToInt(z*1000);
                    opening=map.MeadowLight(u,v)*.001f;
                }
                return new Vector4(gap,1+opening,h-water,21);
            }
            int GroundPoint(ValleyMesh tile,float x,float z,float h,float gap,Color32 deposit=default,byte scour=0)
            {
                var n=tile==dry && h!=lip ? FaceNormal(RidgeLayout.OriginX+Mathf.RoundToInt(x*1000),
                    map.MainY-Mathf.RoundToInt(z*1000)) : Vector3.up;
                if (tile==dry) deposit=Deposit(x,z,h,gap,deposit);
                if (scour>deposit.a) deposit.a=scour;
                return tile.Add(new Vector3(x,h,z),n,deposit,
                    TopEdge(x,z,h,gap,tile==dry));
            }
            float DryHeight(int x,int y)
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
                return coast.Grade(x,y)*.001f;
            }
            int Sample(int i,int j,bool land)
            {
                var lookup=land ? beach : floor;
                if (lookup[i,j]!=0) return lookup[i,j]-1;
                int x=xx[i],y=yy[j];
                // The submerged bed and the dry grade share the survey
                // coordinates. The bank sweep joins their two heights.
                float h=land ? DryHeight(x,y) : Bed(i,j);
                float gap=land ? StrandDistance(i,j) : 0;
                var deposit=band[i,j].Deposit;
                var tile=land ? dry : submerged;
                int at;
                if (land && h>lip)
                {
                    var normal=FaceNormal(x,y);
                    deposit=Deposit(X(x),Z(y),h,gap,deposit);
                    mineral[i,j]=deposit.a==0 ? Escarpment(i,j,h,normal,ref deposit) : deposit.a;
                    at=tile.Add(new Vector3(X(x),h,Z(y)),normal,deposit,
                        TopEdge(X(x),Z(y),h,gap,true));
                }
                else
                {
                    byte scour=0;
                    if(land)
                    {
                        scour=Scour(X(x),Z(y),band[i,j].Gap,deposit);
                        byte plate=Escarpment(i,j,h,Vector3.up,ref deposit);
                        mineral[i,j]=(byte)Mathf.Max(plate,scour);
                        scour=(byte)Mathf.Max(deposit.a,scour);
                    }
                    at=GroundPoint(tile,X(x),Z(y),h,gap,deposit,scour);
                }
                lookup[i,j]=at+1;
                return at;
            }
            var rimTop=new int[chart.Seam.Count];
            var rimBed=new int[chart.Seam.Count];
            var rimStone=new byte[chart.Seam.Count];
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
                    if(land)rimStone[index]=scour=Scour(p.X,p.Z,0,deposit);
                    ring[index]=GroundPoint(land ? dry : submerged,p.X,p.Z,
                        land ? RimGrade(map,coast,p.X,p.Z)*.001f : water-bedRecess,0,deposit,scour)+1;
                }
                return ring[index]-1;
            }
            // The coastal survey is a piecewise plane with seams at X,
            // Y and the NW-SE diagonal of each relief cell. The finer
            // chart follows unrelated shore stations. Even a short chord
            // across one of those seams can bridge a gully or lose a lip.
            // Overlay only the public cut parcels and dry outcrop beds.
            const int spacing=RidgeMap.ReliefPitch;
            var contacts=new bool[xx.Length,yy.Length];
            foreach(var cut in coast.Cuts)
            {
                var bounds=cut.Bounds;
                int l=System.Array.BinarySearch(xx,bounds.L),r=System.Array.BinarySearch(xx,bounds.R);
                int t=System.Array.BinarySearch(yy,bounds.T),b=System.Array.BinarySearch(yy,bounds.B);
                for(int j=t;j<b;j++)
                for(int i=l;i<r;i++)contacts[i,j]=true;
            }
            for(int j=0;j+1<yy.Length;j++)
            {
                if(!coast.CrossesOutcrop(xx[0],yy[j],xx[xx.Length-1],yy[j+1]))continue;
                for(int i=0;i+1<xx.Length;i++)
                    if(coast.CrossesOutcrop(xx[i],yy[j],xx[i+1],yy[j+1]))contacts[i,j]=true;
            }
            // Interior breaks, adjacent unrefined faces and the lip sweep
            // all reuse the same undirected edge and the same dry vertex.
            var folds=new Dictionary<(int,int),FoldPoint>();
            var halves=new Dictionary<(int,int),FoldPoint>();
            var shorePoints=new Dictionary<Vector2,int>();
            static (int,int) EdgeKey(int a,int b)=>a<b ? (a,b) : (b,a);
            bool Refine(int i,int j,int a,int b,int c,int d,int[]? clipped=null)
            {
                bool exact=contacts[i,j];
                bool nearby=!exact && (i>0 && contacts[i-1,j] || j>0 && contacts[i,j-1] ||
                    contacts[i+1,j] || contacts[i,j+1]);
                bool inspect=yy[j]<coast.ShelfTop && yy[j+1]>coast.Top && clipped==null;
                if(!exact && !nearby && !inspect)return false;
                bool r0=inspect && coast.RockRise(xx[i],yy[j])>0,r1=inspect && coast.RockRise(xx[i+1],yy[j])>0;
                bool r2=inspect && coast.RockRise(xx[i+1],yy[j+1])>0,r3=inspect && coast.RockRise(xx[i],yy[j+1])>0;
                bool approach=exact && inspect && coast.CrossesOutcrop(xx[i],yy[j],xx[i+1],yy[j+1]);
                bool relief=approach || r0 || r1 || r2 || r3;
                if(!exact && !nearby && !relief)return false;
                // A 70 mm chip can hide a shot that clears the crown by
                // much less. Bury the facing where both sides fall away.
                // Keep the mineral signal intact for soil and root contact.
                float Shoulder(int x,int y,int h,byte stone)
                {
                    if(!approach || stone<=255*CapeSlate)return 1;
                    const int half=RidgeMap.ReliefPitch/4;
                    int rise=Mathf.Max(coast.Grade(x-half,y),coast.Grade(x+half,y))-h;
                    return Smooth(-35,70,rise);
                }
                FoldPoint Corner(int index,int column,int row,bool raised)
                {
                    int x=xx[column],y=yy[row],h=coast.Grade(x,y);
                    byte stone=mineral[column,row];
                    return new FoldPoint(index,x,y,h,raised,0,stone,Shoulder(x,y,h,stone));
                }
                FoldPoint Insert(float x,float y,int depth,byte inherited)
                {
                    float wx=(x-RidgeLayout.OriginX)*.001f,wz=(map.MainY-y)*.001f;
                    int sx=RidgeLayout.OriginX+Mathf.RoundToInt(wx*1000),sy=map.MainY-Mathf.RoundToInt(wz*1000);
                    int h=coast.DryGrade(sx,sy);
                    float u=(x-xx[i])/(xx[i+1]-xx[i]),v=(y-yy[j])/(yy[j+1]-yy[j]);
                    Color32 top=Color32.Lerp(band[i,j].Deposit,band[i+1,j].Deposit,u);
                    Color32 bottom=Color32.Lerp(band[i,j+1].Deposit,band[i+1,j+1].Deposit,u);
                    float gap=Mathf.Lerp(Mathf.Lerp(StrandDistance(i,j),StrandDistance(i+1,j),u),
                        Mathf.Lerp(StrandDistance(i,j+1),StrandDistance(i+1,j+1),u),v);
                    float level=h*.001f;
                    var tint=Deposit(wx,wz,level,gap,Color32.Lerp(top,bottom,v));
                    if(!relief)tint.a=(byte)Mathf.Max(tint.a,inherited);
                    int index=dry.Add(new Vector3(wx,level,wz),level!=lip ? FaceNormal(sx,sy) : Vector3.up,
                        tint,TopEdge(wx,wz,level,gap,true));
                    return new FoldPoint(index,x,y,h,relief && coast.RockRise(sx,sy)>0,depth,tint.a,
                        Shoulder(sx,sy,h,tint.a));
                }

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
                    if(!relief)return false;
                    // Five halvings suffice for the 2 m grid diagonal.
                    // Bound two further turns next to an unsplit exterior
                    // edge, including nearly collinear clipped strips.
                    int depth=1+Mathf.Max(p.Depth,q.Depth);
                    if(depth>7 || !approach && !p.Raised && !q.Raised)return false;
                    float dx=q.X-p.X,dy=q.Y-p.Y;
                    float length=dx*dx+dy*dy;
                    if(length<=pitch*pitch/(approach ? 256f : 64f))return false;
                    var key=p.Index<q.Index ? (p.Index,q.Index) : (q.Index,p.Index);
                    if(halves.TryGetValue(key,out mid))return mid.Index>=0;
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
                    bool splitBed=crosses && p.Raised && q.Raised &&
                        Mathf.Abs(dx)>contact && Mathf.Abs(dy)<contact &&
                        Mathf.Min(p.Mineral,q.Mineral)<=255*CapeSlate &&
                        Mathf.Max(p.Mineral,q.Mineral)>=255*BluffStone;
                    if(!splitBed && length<=pitch*pitch && Mathf.Abs(p.Height+q.Height-2*h)<=2*tolerance &&
                        (!crosses || Quarter(p,q,x,y) && Quarter(q,p,x,y)))
                    {
                        halves[key]=new FoldPoint(-1,x,y,h,false);
                        return false;
                    }
                    mid=Insert(x,y,depth,0);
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
                        if(!relief && (p.Mineral>255*CapeSlate || q.Mineral>255*CapeSlate || t.Mineral>255*CapeSlate) &&
                            (clipped==null || p.Height==RidgeCoast.BankHeight && q.Height==p.Height && t.Height==p.Height))
                            wash.Laminae(p,q,t,map.MainY,Vector2.zero,sideStart,false,terrace:true);
                        if(p.Raised && q.Raised && t.Raised &&
                            (p.Mineral>255*CapeSlate || q.Mineral>255*CapeSlate || t.Mineral>255*CapeSlate))
                            uplands.Laminae(p,q,t,map.MainY,
                                p.X<RidgeLayout.OriginX ? westSummit : eastSummit,sideStart,
                                approach);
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
                // A chart parcel is convex, bounded by four axis lines
                // and at most one cut. The relief adds the two parallel
                // diagonal bounds. Each half stays convex. Clip in the
                // same order on both sides, then fan only planar pieces.
                double Coordinate(FoldPoint p,int axis)=>axis switch
                {
                    0=>(double)p.X-coast.Left,1=>(double)p.Y-coast.Top,
                    _=>((double)p.X-coast.Left)-((double)p.Y-coast.Top)
                };
                static int Side(double gap)=>System.Math.Abs(gap)<=.5 ? 0 : System.Math.Sign(gap);
                FoldPoint Break(FoldPoint p,FoldPoint q,double u,double v)
                {
                    var key=EdgeKey(p.Index,q.Index);
                    if(folds.TryGetValue(key,out var prior))return prior;
                    double w=u/(u-v);
                    var mid=Insert((float)(p.X+w*(q.X-p.X)),(float)(p.Y+w*(q.Y-p.Y)),0,
                        (byte)Mathf.RoundToInt(Mathf.Lerp(p.Mineral,q.Mineral,(float)w)));
                    folds.Add(key,mid);
                    return mid;
                }
                void Fan(System.ReadOnlySpan<FoldPoint> poly)
                {
                    for(int k=2;k<poly.Length;k++)Triangle(poly[0],poly[k-1],poly[k]);
                }
                void Pieces(System.ReadOnlySpan<FoldPoint> poly,int axis)
                {
                    for(;axis<3;axis++)
                    {
                        double min=double.PositiveInfinity,max=double.NegativeInfinity;
                        foreach(var p in poly)
                        {
                            double value=Coordinate(p,axis);
                            min=System.Math.Min(min,value);
                            max=System.Math.Max(max,value);
                        }
                        // Submillimetre stations mapping to the very same
                        // survey mm are one contact, including a clipped tip.
                        double line=(System.Math.Floor((min+.5)/spacing)+1)*spacing;
                        if(Side(max-line)<=0)continue;
                        // Each clip adds at most one corner. Include room
                        // for submillimetre contacts at the two ends.
                        System.Span<FoldPoint> low=stackalloc FoldPoint[poly.Length+1];
                        System.Span<FoldPoint> high=stackalloc FoldPoint[poly.Length+1];
                        int n=0,m=0;
                        var prev=poly[poly.Length-1];
                        double u=Coordinate(prev,axis)-line;
                        foreach(var p in poly)
                        {
                            double v=Coordinate(p,axis)-line;
                            if(Side(u)*Side(v)<0)
                            {
                                var knot=Break(prev,p,u,v);
                                low[n++]=knot;
                                high[m++]=knot;
                            }
                            if(Side(v)<=0)low[n++]=p;
                            if(Side(v)>=0)high[m++]=p;
                            prev=p; u=v;
                        }
                        Pieces(low.Slice(0,n),axis+1);
                        Pieces(high.Slice(0,m),axis);
                        return;
                    }
                    Fan(poly);
                }
                // The uncut neighbour needs only the knots on its common
                // edge. Do not propagate the finer lattice into the bay.
                void Stitch(FoldPoint p,FoldPoint q,FoldPoint t)
                {
                    if(folds.TryGetValue(EdgeKey(p.Index,q.Index),out var u))
                    { Stitch(p,u,t); Stitch(u,q,t); }
                    else if(folds.TryGetValue(EdgeKey(q.Index,t.Index),out var v))
                    { Stitch(q,v,p); Stitch(v,t,p); }
                    else if(folds.TryGetValue(EdgeKey(t.Index,p.Index),out var w))
                    { Stitch(t,w,q); Stitch(w,p,q); }
                    else Triangle(p,q,t);
                }

                System.Span<FoldPoint> outline=stackalloc FoldPoint[5];
                int count=0;
                if(clipped!=null)
                {
                    foreach(int k in clipped)
                    {
                        int index=Point(k,true);
                        if(count>0 && outline[count-1].Index==index)continue;
                        if(k>=0)outline[count++]=Corner(index,k%xx.Length,k/xx.Length,false);
                        else
                        {
                            var p=chart.Seam[~k];
                            outline[count++]=new FoldPoint(index,RidgeLayout.OriginX+p.X*1000,
                                map.MainY-p.Z*1000,RimGrade(map,coast,p.X,p.Z),false,mineral:rimStone[~k]);
                            shorePoints[new Vector2(p.X,p.Z)]=index;
                        }
                    }
                    if(count>0 && outline[0].Index==outline[count-1].Index)count--;
                    if(count<3)return true;
                }
                else
                {
                    outline[count++]=Corner(a,i,j,r0);
                    outline[count++]=Corner(b,i+1,j,r1);
                    outline[count++]=Corner(c,i+1,j+1,r2);
                    outline[count++]=Corner(d,i,j+1,r3);
                }
                if(exact)
                {
                    foreach(var p in outline.Slice(0,count))
                        if(p.X==xx[i] || p.X==xx[i+1])
                            if(p.Y==yy[j] || p.Y==yy[j+1])
                                shorePoints[new Vector2(X((int)p.X),Z((int)p.Y))]=p.Index;
                    Pieces(outline.Slice(0,count),0);
                }
                else
                {
                    int start=Mathf.Abs(outline[0].Height-outline[2].Height)>
                        Mathf.Abs(outline[1].Height-outline[3].Height) ? 1 : 0;
                    Stitch(outline[start],outline[start+1],outline[start+2]);
                    Stitch(outline[start],outline[start+2],outline[(start+3)&3]);
                }
                return true;
            }
            void WetPolygon(int[] loop)
            {
                int root=Point(loop[0],false);
                for(int k=2;k<loop.Length;k++)
                {
                    int b=Point(loop[k-1],false),c=Point(loop[k],false);
                    if(root!=b && root!=c && b!=c)submerged.Face(root,b,c);
                }
            }
            // Clip the same cleaved plates as the raised survey to the
            // actual dry triangles, including ordinary rising shoulders.
            // Keep them in the apron-cut batch. Refined crowns own their
            // own contacts.
            void Shale(int i,int j)
            {
                var stone=mineral;
                if (stone[i,j]<=255*CapeSlate && stone[i+1,j]<=255*CapeSlate &&
                    stone[i+1,j+1]<=255*CapeSlate && stone[i,j+1]<=255*CapeSlate) return;
                FoldPoint Corner(int u,int v)=>new FoldPoint(beach[u,v]-1,xx[u],yy[v],
                    coast.Grade(xx[u],yy[v]),false,mineral:stone[u,v]);
                var a=Corner(i,j); var b=Corner(i+1,j);
                var c=Corner(i+1,j+1); var d=Corner(i,j+1);
                if(a.Height!=RidgeCoast.BankHeight || b.Height!=a.Height ||
                    c.Height!=a.Height || d.Height!=a.Height)
                {
                    // Match SlopeFace in rendered metres, even for a tie
                    // after millimetre rounding. Avoid the split joins
                    // where DryHeight interpolates the inland boundary.
                    if(yy[j]==coast.ShelfTop || yy[j+1]==coast.ShelfTop ||
                        Mathf.Abs(xx[i]-RidgeLayout.OriginX)==coast.SideStart ||
                        Mathf.Abs(xx[i+1]-RidgeLayout.OriginX)==coast.SideStart)return;
                    if(Mathf.Abs(a.Height*.001f-c.Height*.001f)>Mathf.Abs(b.Height*.001f-d.Height*.001f))
                        (a,b,c,d)=(b,c,d,a);
                }
                wash.Laminae(a,b,c,map.MainY,Vector2.zero,sideStart,false,terrace:true);
                wash.Laminae(a,c,d,map.MainY,Vector2.zero,sideStart,false,terrace:true);
            }
            // Establish the shared breaks before stitching adjacent cells.
            // The submerged mesh retains its original traversal and faces.
            for(int j=0;j<yy.Length-1;j++)
            for(int i=0;i<xx.Length-1;i++)
            {
                if(!contacts[i,j] || yy[j]>=coast.ShelfTop && xx[i]>=RidgeLayout.OriginX-coast.SideStart &&
                    xx[i+1]<=RidgeLayout.OriginX+coast.SideStart)continue;
                if(chart.Split(i,j,out var cell))
                    Refine(i,j,0,0,0,0,cell.Land);
                else if(chart.Dry[i,j])
                    Refine(i,j,Sample(i,j,true),Sample(i+1,j,true),Sample(i+1,j+1,true),Sample(i,j+1,true));
            }
            for (int j=0;j<yy.Length-1;j++)
            for (int i=0;i<xx.Length-1;i++)
            {
                // South of the inlet the survey's central dry rectangle
                // masks shipping only. The original land and river own it.
                if (yy[j]>=coast.ShelfTop &&
                    xx[i]>=RidgeLayout.OriginX-coast.SideStart && xx[i+1]<=RidgeLayout.OriginX+coast.SideStart) continue;
                if (chart.Split(i,j,out var cell))
                {
                    WetPolygon(cell.Sea);
                    continue;
                }
                bool land=chart.Dry[i,j];
                if(land && contacts[i,j])continue;
                var surface=land ? dry : submerged;
                int a=Sample(i,j,land),b=Sample(i+1,j,land);
                int c=Sample(i+1,j+1,land),d=Sample(i,j+1,land);
                if(land && Refine(i,j,a,b,c,d))continue;
                if (land) Shale(i,j);
                if (land) surface.SlopeFace(a,b,c,d);
                // ValleySea traverses this chart in reverse row order.
                // Keep the same southwest-to-northeast diagonal so the
                // interpolated sounding follows the submerged triangle.
                else surface.Face(d,a,b,c);
            }

            // Keep the dry bearing and its underwater continuation on one
            // sweep. Break the profile at a bedding change, not at each
            // survey knot. Only the submerged reef extends beyond the toe.
            var turns=StrandTurn.Trace(coast);
            // Visit the very grid crossings used by Chart.Partition in
            // chord order. Subdivide only between consecutive dry knots.
            // This closes the oblique cut even on a steep changing grade.
            var profile=new List<Vector3>();
            void Edge(int x,int y,int u,int v,Vector3 normal,bool oblique=false,float apron=0)
            {
                var start=new Vector3(X(x),0,Z(y));
                var finish=new Vector3(X(u),0,Z(v));
                var firstTurn=turns[(x,y)];
                var lastTurn=turns[(u,v)];
                float length=(finish-start).magnitude;
                // A working face may be only the short return between
                // two exposed cuts. Let the same bed turn both corners,
                // including the end whose next edge is a working face.
                shingle.RivenTurn(map,coast,start,normal,length,firstTurn,lastTurn,1);
                shingle.RivenTurn(map,coast,finish,normal,length,lastTurn,firstTurn,-1);
                shingle.GravelFans(map,coast,start,normal,length,oblique,firstTurn,lastTurn,apron,uplands.Rock);
                profile.Clear();
                void Lip(int a,int b)
                {
                    if(!folds.TryGetValue(EdgeKey(a,b),out var p))return;
                    Lip(a,p.Index);
                    profile.Add(new Vector3((p.X-RidgeLayout.OriginX)*.001f,p.Height*.001f,(map.MainY-p.Y)*.001f));
                    Lip(p.Index,b);
                }
                void Knot(float east,float north)
                {
                    if(profile.Count>0)
                    {
                        var prev=profile[profile.Count-1];
                        if(prev.x==east && prev.z==north)return;
                        if(shorePoints.TryGetValue(new Vector2(prev.x,prev.z),out int a) &&
                            shorePoints.TryGetValue(new Vector2(east,north),out int b))
                            Lip(a,b);
                    }
                    profile.Add(new Vector3(east,.001f*RimGrade(map,coast,east,north),north));
                }
                Knot(start.x,start.z);
                int dx=u-x,dy=v-y,sx=System.Math.Sign(dx),sy=System.Math.Sign(dy);
                int i=System.Array.BinarySearch(xx,x)+sx,j=System.Array.BinarySearch(yy,y)+sy;
                int stopX=System.Array.BinarySearch(xx,u),stopY=System.Array.BinarySearch(yy,v);
                while(i!=stopX || j!=stopY)
                {
                    // Compare distances in exact survey units. A corner
                    // belongs to both lists, but creates just one knot.
                    long a=i==stopX ? long.MaxValue : System.Math.Abs((long)(xx[i]-x)*dy);
                    long b=j==stopY ? long.MaxValue : System.Math.Abs((long)(yy[j]-y)*dx);
                    if(a<=b)
                    {
                        float z=a==b ? Z(yy[j]) : (float)(map.MainY-y-(long)(xx[i]-x)*dy/(double)dx)*.001f;
                        Knot(X(xx[i]),z);
                    }
                    else
                    {
                        float e=(float)(x-RidgeLayout.OriginX+(long)(yy[j]-y)*dx/(double)dy)*.001f;
                        Knot(e,Z(yy[j]));
                    }
                    if(a<=b)i+=sx;
                    if(b<=a)j+=sy;
                }
                Knot(finish.x,finish.z);
                int last=0;
                for(int knot=1;knot<profile.Count;knot++)
                {
                    var from=profile[knot-1];
                    var to=profile[knot];
                    float span=new Vector2(to.x-from.x,to.z-from.z).magnitude;
                    int count=Mathf.Max(1,Mathf.CeilToInt(span/StrandStep));
                    for(int part=knot==1 ? 0 : 1;part<=count;part++)
                        Section(part==count ? to : Vector3.Lerp(from,to,part/(float)count),part==0,
                            part==count && knot==profile.Count-1);
                }
                void Section(Vector3 p,bool first,bool end)
                {
                    float along=first ? 0 : end ? length : Mathf.Min(length,new Vector2(p.x-start.x,p.z-start.z).magnitude);
                    var across=firstTurn.Station(lastTurn,normal,length,along,out float room);
                    float sand=ValleySea.Sediment(p.x,p.z);
                    var cut=new TidalFace(p,room,sand);
                    float fault=cut.Fault, bay=cut.Bay;
                    float bearing=1;
                    int stationSize=0;
                    int V(float reach,float level,float shade,float rake,float deposit=1)
                    {
                        stationSize++;
                        byte tone=(byte)(shade*(106+54*fault));
                        var q=new Vector3(p.x,level,p.z)+across*(reach*bearing);
                        var facing=(across+Vector3.up*(rake*bearing)).normalized;
                        return strand.Add(q,facing,new Color32(tone,tone,tone,0),
                            new Vector4(sand*deposit,0,level-water,21));
                    }
                    // Follow the sheltered beach into a broken wet fan,
                    // then steepen to dipping ledges on resistant beds.
                    // Both ends of every chord close on the same joint.
                    var bank=new StrandShelf(map,coast,p,across,room,sand,cut);
                    float reef=bank.Reef,stone=bank.Stone;
                    float fines=1-.89f*stone;
                    var profileAt=new WashProfile(map,p,room,Mathf.Min(along,length-along),cut,bank);
                    float fold=profileAt.Fold,inlet=profileAt.Inlet,scour=profileAt.Scour;
                    float shelf=profileAt.Shelf,seam=profileAt.Seam,run=profileAt.Run;
                    float wall=profileAt.Wall,tongue=profileAt.Tongue,channel=profileAt.Channel;
                    float gravel=(1-.68f*scour)*(1-.77f*stone)*(1-.76f*seam);
                    // Successive beds descend from the actual lip. The
                    // same weathered shoulder can reach the surf as a
                    // low gravel fan or break away above a rock face.
                    float shoulder=run*cut.Shoulder;
                    // Keep the upper rock ray's signed relief in metres. The
                    // rooted shoulder and washline bound both sides of the
                    // fracture, which dies out at the original gravel joints.
                    float knee=Mathf.Clamp(run*Mathf.Lerp(cut.Shoulder,.83f,.44f)+profileAt.KneeRelief,
                        shoulder,run*.83f);
                    float high=p.y-water;
                    float rest=high-cut.Fall;
                    float plunge=Mathf.Lerp(.046f,.14f,Smooth(.1f,.56f,high))+.078f*scour;
                    float washline=Mathf.Lerp(rest*(.04f+.23f*bay)*(1-.82f*scour),-.72f*plunge,channel);
                    float benchHeight=Mathf.Lerp(rest,washline,.49f+.17f*stone*(1-bank.Tilt)+.26f*channel);
                    // Use the actual cross-section gradient, including the
                    // silted low bank. No upright shading on a shallow fan.
                    float Rake(float span,float drop)=>span/Mathf.Max(.001f,drop);
                    // Slide a sediment wedge into the hollow behind a
                    // weathered bed. This is the dry side of the actual
                    // cut. Save the true lip as the common wet bearing.
                    float apronFan=Smooth(.16f,3.7f,apron)*inlet*(1-.77f*fold);
                    float broad=Mathf.Min(room,Mathf.Min(4.93f,.78f*apron+.69f));
                    float tail=Mathf.Lerp(bank.Heel,Mathf.Max(bank.Heel,broad),apronFan);
                    float wedge=apronFan*Smooth(0,1.77f,room)*(.37f+.67f*fault+.63f*bay);
                    // The heel moves beneath the graded land, not over
                    // it. Gravel grades into sheltered sediment and the
                    // same wet material takes over between protrusions.
                    float burial=bank.Burial;
                    if(tail>bank.Heel)
                    {
                        var heel=p-across*tail;
                        burial=Mathf.Min(burial,RimGrade(map,coast,heel.x,heel.z)*.001f-p.y-.16f);
                    }
                    fines=Mathf.Lerp(fines,.74f+.23f*fault,apronFan);
                    int top=V(-tail,p.y+burial,.89f,5,deposit:fines);
                    V(-tail*StrandShelf.Shoulder,p.y+bank.ShoulderHeight+wedge,
                        .93f,4.6f,deposit:fines);
                    V(-tail*StrandShelf.Crest,p.y+bank.Rise+wedge*(.29f+.27f*bay),
                        .97f,3.4f,deposit:fines);
                    V(0,p.y,1.01f,Rake(shoulder,cut.Fall),deposit:fines*gravel);
                    float flake=profileAt.Flake;
                    V(shoulder,p.y-cut.Fall,.89f+.33f*flake,Rake(knee,high-benchHeight),deposit:fines*gravel);
                    V(knee,water+benchHeight,.86f+.45f*flake,Rake(run*.83f-shoulder,rest-washline),deposit:fines*gravel);
                    V(run*.83f,water+washline,.94f+.39f*flake,Rake(run-knee,benchHeight+plunge),deposit:(.67f+.26f*fines)*gravel);
                    V(run,water-plunge,.88f,Rake(.17f*run,washline+plunge),deposit:gravel);
                    bearing=run;
                    V(.84f,water-RidgeCoast.Draft*.001f,.63f,0);
                    // Continue the dipping bed through the water at a
                    // real draft. A broken shelf and its lower return
                    // break up the grid's uninterrupted depth contour.
                    bearing=1;
                    float width=Mathf.Min(room-run,(.82f+1.37f*fault+1.42f*bay+4.7f*reef)*(1-.56f*sand));
                    float sill=water-RidgeCoast.Draft*.001f-.13f;
                    // At a resistant spur the same fold continues below
                    // full draft. Broaden the drowned bench and expose
                    // alternating seams. The wet cut itself never advances
                    // into the turning lane or changes the sounding field.
                    float spur=Mathf.Lerp(Mathf.Max(bank.Crag*Smooth(.31f,.93f,fold),seam),tongue,wall);
                    spur=Mathf.Max(spur,profileAt.Shoal);
                    // Let resistant beds run out under the water as
                    // staggered skerries. Deep incisions break their
                    // exposed ends. Every crest stays below full draft.
                    width=Mathf.Min(room-run,Mathf.Lerp(width,Mathf.Max(width,5.10f+2.98f*bay),spur));
                    float trench=Mathf.Max(channel*(1-profileAt.Shoal),profileAt.Depression);
                    width*=1-.62f*trench;
                    float slot=(1-reef)*(1.52f+.71f*bay)*(1-.92f*spur)+1.24f*trench;
                    float split=shelf*(1-seam);
                    float drift=.10f*seam-.15f*split;
                    V(run+(.33f+drift)*width,sill-.61f*(1-fault)*(1-.74f*spur)-slot-.63f*split,.56f,1.1f,1-spur);
                    V(run+(.69f+drift)*width,sill-.12f-.48f*sand*(1-.87f*spur)-slot,.96f,3.13f,1-spur);
                    V(run+(.86f+.63f*drift)*width,sill-.76f-.52f*bay-slot-.91f*split,.45f,-.37f,1-spur);
                    V(run+width,deep,.42f,.16f);
                    if (!first)
                        for (int r=0;r+1<stationSize;r++)
                            strand.Face(last+r,last+r+1,top+r+1,top+r);
                    last=top;
                }
            }
            foreach (var edge in coast.Shores)
            {
                var end=edge.At(edge.Length);
                bool point=edge.Region<RidgeMap.Banks && edge.DY<0 &&
                    Mathf.Abs(edge.X-RidgeLayout.OriginX)==coast.SideStart;
                Edge(edge.X,edge.Y,end.X,end.Y,new Vector3(edge.DX,0,-edge.DY));
                wash.ReturnStone(new Vector3(X(edge.X),coast.DryGrade(edge.X,edge.Y)*.001f-(point ? .13f : 0),Z(edge.Y)));
            }
            // Carry the existing cut section along each oblique shoulder.
            // The lip follows the public segment. The outer deposits use
            // a separate stream from the working faces and island trees.
            foreach (var cut in coast.Cuts)
            {
                var normal=new Vector3(cut.EndY-cut.Y,0,cut.EndX-cut.X).normalized;
                Edge(cut.X,cut.Y,cut.EndX,cut.EndY,normal,true,cut.ApronDepth*.001f);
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
                    beds.Promontory(map,coast,new Vector3(X(c.X),coast.DryGrade(c.X,c.Y)*.001f,Z(c.Y)),normal,reverse,
                        Mathf.Min(length,edge.Length*.0005f));
                });
            // A broken upper course follows the wet line on the seeded
            // chart. Only the rendering batch changes. The dry surface
            // and submerged bed keep their original grids.
            var reefs=new Landscape(new ValleyMesh(),map.Dress(1)+8147,true,strand);
            foreach (var edge in coast.Shores)
            {
                var corner=new Vector3(X(edge.X),coast.DryGrade(edge.X,edge.Y)*.001f,Z(edge.Y));
                var normal=new Vector3(edge.DX,0,-edge.DY);
                reefs.Strata(map,coast,corner,normal,edge.Length*.001f,edge.Region>=RidgeMap.Banks);
            }
            var rims=new List<Vector3[,]>(2);
            foreach (int side in new[]{-1,1})
            {
                if(mouthHalf>0)
                {
                    // The mouth shares the river bed at its first vertex.
                    // The rest of each rim follows the actual coastal cut.
                    int inside=RidgeLayout.OriginX+side*mouthHalf;
                    int innerY=coast.BaseY;
                    foreach (var b in coast.Land)
                    {
                        if (b.B!=coast.ShelfTop) continue;
                        if (inside==b.L || inside==b.R) innerY=b.T;
                    }
                    var a=new Vector3(X(inside),map.Grade(inside,coast.ShelfTop)*.001f,mouth);
                    float endZ=Z(innerY);
                    // The eased descent is not a straight line. Interpolate
                    // only between actual rim vertices, retaining every
                    // join of the picking mesh on this exposed river wall.
                    var wall=new List<Vector3>();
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
                    rims.Add(wash.Inlet(a,endZ,side,wall));
                }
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
                // Join the actual last survey row to the first full
                // off-chart terrain row. The shore has arbitrary cut
                // columns but the hills have a fixed pitch. Walk both
                // in order so neither polyline is resampled or covered
                // by a second, independent drop to the seabed.
                int last=yy.Length-1;
                int flank=FlankLimit(map);
                int near=System.Array.BinarySearch(xx,RidgeLayout.OriginX+side*coast.SideStart);
                int far=System.Array.BinarySearch(xx,RidgeLayout.OriginX+side*flank);
                if(near<0 || far<0 || side*(far-near)<=0)
                    throw new System.InvalidOperationException("Missing southern return stations.");
                const int step=RidgeMap.ReliefPitch;
                float rear=Z(coast.Bottom);
                // Foothills moves the nearest regular row/column to the
                // shared odd-metre survey ends. Skip those two originals.
                float join=GridPitch*(Mathf.Floor(rear/GridPitch)-1);
                int radius=coast.SideStart;
                int next=(radius/step+2)*step;
                float Height(int at)
                {
                    float x=side*(at/1000f);
                    return at==flank ? DivideSeam(map,x,join) : SouthernSound(map,x,join,0);
                }
                float previous=Height(radius);
                for(int i=near;i!=far;i+=side)
                {
                    int k=i+side,cell=Mathf.Min(i,k);
                    bool land=chart.Dry[cell,last-1] || chart.Split(cell,last-1,out _) &&
                        !coast.Wet(xx[i],coast.Bottom) && !coast.Wet(xx[k],coast.Bottom);
                    var tile=land ? strand : submerged;
                    int Rim(int p)=>GroundPoint(tile,X(xx[p]),rear,
                        coast.Wet(xx[p],coast.Bottom) ? Bed(p,last) : DryHeight(xx[p],coast.Bottom),
                        land ? StrandDistance(p,last) : 0,band[p,last].Deposit);
                    int Row(int at,float h)=>GroundPoint(tile,side*(at/1000f),join,h,
                        land ? StrandDistance(i,last) : 0,band[i,last].Deposit);
                    void Stitch(int u,int v,int w)
                    {
                        if(side>0)tile.Face(u,v,w);
                        else tile.Face(u,w,v);
                    }
                    int top=Rim(i),lower=Row(radius,previous);
                    while(next<=side*(xx[k]-RidgeLayout.OriginX))
                    {
                        radius=next;
                        next+=step;
                        previous=Height(radius);
                        int point=Row(radius,previous);
                        Stitch(top,point,lower);
                        lower=point;
                    }
                    Stitch(top,Rim(k),lower);
                }
                if(radius!=flank)
                    throw new System.InvalidOperationException("Southern return missed the divide.");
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
            uplands.ErodedBeds(map,coast,inlandPage,turns);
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
                            if(root.y<=water+.025f)continue;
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
            // Divide owns both shores of the outer sound, including the
            // wooded skyline. Overlaid bare moraines would intersect it.
            return (new ValleyMesh.TidalBank(dry,strand),new[]
            {
                ("Submerged cuts",submerged,false),
                ("Shore outcrops",uplands.Rock,true)
            });
        }

        private sealed partial class Landscape
        {
            private const float TerraceWidth=2.26f,TerraceLength=4.79f,BedShear=.24f;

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
                    Bed=new Vector2((across+.28f*lift+.54f*fold)/(terrace ? TerraceWidth : 1.63f),
                        (along-.31f*lift+BedShear*across-.43f*fold)/(terrace ? TerraceLength : 2.42f));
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

            private const float FlakeDepth=.018f,FlakeThickness=.088f;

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
                    // The clipped outer foreshore veneer follows its picked bank.
                    // Inland exposures have their own rooted geometry.
                    float h=Mathf.Clamp(ha+u*(hb-ha)+v*(hc-ha),0,FlakeThickness)*q.Exposure-FlakeDepth;
                    points[i]=q.Position+Vector3.up*h;
                    visible|=h>0;
                }
                if(visible)RockFacet(points.Slice(0,n),stone,shade);
            }

            // These loose beds sit on travel ground, outside the cliff and
            // channel cells. Keep the relief within one exposed shale layer
            // or a sixth of the shortest land mover on this survey. Never
            // condition the stone on a present (possibly unseen) occupant.
            private static float LooseBedRise(RidgeScaleSnapshot scale)
            {
                float limit=FlakeThickness-FlakeDepth;
                foreach(var size in scale.All)
                    if(size.Kind is Hull kind && RidgeStats.Mobile(kind) && !RidgeStats.Marine(kind))
                        limit=Mathf.Min(limit,size.HeightM/6);
                return limit;
            }

            // Preserve small fragments. Roll taller shoulders into the
            // slope as a whole so that the individual facets keep their dip.
            private static float ExposedRise(float height,float limit)=>
                height<=limit*.5f ? height : limit*(1-limit/(4*height));

            // A weathered back crosses the survey diagonals. Bury its outer
            // ring on the actual surface, and break the crown into three
            // offset planes. The high edge of slate survives as a narrow
            // cheek. Granite rounds over both shoulders.
            private bool Outcrop(ValleyMesh.InlandPages pages,System.Func<Vector3,float> ground,
                Vector3 p,Vector3 along,float half,float radius,float rise,float fissile,float round,
                Color stone,uint key)
            {
                p.y=ground(p);
                if(p.y<=ValleyFall.Water)return false;
                float scar=(key&255)/255f,breakage=((key>>8)&255)/255f;
                float slip=((key>>16)&255)/255f,wear=(key>>24)/255f;
                float shoulder=.46f+.31f*round+.12f*breakage;
                var across=Vector3.Cross(Vector3.up,along);
                System.Span<Vector3> foot=stackalloc Vector3[8]
                {
                    new(.95f,.14f+.45f*scar,-.37f+.21f*wear),
                    new(.71f+.19f*wear,.48f+.31f*slip,.34f+.15f*breakage),
                    new(.23f+.21f*slip,1,.91f),
                    new(-.36f-.18f*scar,.59f+.36f*wear,.74f+.23f*slip),
                    new(-.96f,.07f+.32f*breakage,.23f+.12f*wear),
                    new(-.77f-.16f*breakage,.03f+.16f*slip,-.48f),
                    new(-.25f-.21f*slip,shoulder*(1-.74f*fissile),-.94f),
                    new(.29f+.16f*scar,(.91f-.26f*wear)*(1-.58f*fissile),-.70f-.26f*scar)
                };
                System.Span<Vector3> cap=stackalloc Vector3[8],face=stackalloc Vector3[4];
                for(int i=0;i<foot.Length;i++)
                {
                    var point=foot[i];
                    var toe=p+along*(half*point.x)+across*(radius*point.z);
                    toe.y=ground(toe);
                    if(toe.y<=ValleyFall.Water || Mathf.Abs(toe.y-p.y)>half*.63f+.10f)return false;
                    float retreat=.53f+.16f*point.y+.09f*fissile-.11f*round;
                    var lip=Vector3.Lerp(p,toe,retreat);
                    lip.y=ground(lip);
                    if(lip.y<=ValleyFall.Water || Mathf.Abs(lip.y-toe.y)>half*.41f+.08f)return false;
                    lip.y+=rise*point.y;
                    cap[i]=lip;
                    foot[i]=toe-Vector3.up*(FlakeDepth+.29f*rise);
                }
                for(int i=0;i<foot.Length;i++)
                {
                    int j=(i+1)%foot.Length;
                    face[0]=foot[i];face[1]=foot[j];face[2]=cap[j];face[3]=cap[i];
                    RockFacet(face,stone,.68f+.15f*wear,pages);
                }
                for(int i=0;i<3;i++)
                {
                    face[0]=cap[(8-i)%8];face[1]=cap[i+1];face[2]=cap[i+2];face[3]=cap[7-i];
                    RockFacet(face,stone,.92f-.045f*i+.08f*scar,pages);
                }
                return true;
            }

            // A short fracture at the release, tapering to a buried heel.
            // Six triangles, with the ridge tipped into the direction of wash.
            private void Spall(ValleyMesh.InlandPages pages,System.Func<Vector3,float> ground,
                Vector3 p,Vector3 along,float size,float tilt,float limit,Color stone)
            {
                var across=Vector3.Cross(Vector3.up,along)*(.46f+.33f*tilt);
                System.Span<Vector3> foot=stackalloc Vector3[4]
                {
                    p+along*size,p+across*size,p-along*size*.74f,p-across*size*.89f
                };
                var head=p+along*(.42f*size);
                var heel=p-along*(.31f*size);
                float peak=ground(head),low=ground(heel);
                if(Mathf.Min(peak,low)<=ValleyFall.Water || Mathf.Abs(peak-low)>.48f*size)return;
                float crest=.29f+.32f*tilt;
                float rise=ExposedRise(size*crest,limit);
                head.y=peak+rise;
                heel.y=low+rise*(.28f-.19f*tilt)/crest;
                for(int i=0;i<4;i++)
                {
                    float level=ground(foot[i]);
                    if(level<=ValleyFall.Water || Mathf.Abs(level-peak)>size*.81f+.045f)return;
                    foot[i].y=level-FlakeDepth;
                }
                System.Span<Vector3> face=stackalloc Vector3[4];
                face[0]=foot[1];face[1]=heel;face[2]=head;face[3]=foot[0];
                RockFacet(face,stone,.85f,pages);
                face[1]=foot[2];face[2]=heel;
                RockFacet(face.Slice(0,3),stone,.69f,pages);
                face[0]=foot[3];face[1]=head;face[3]=foot[2];
                RockFacet(face,stone,.76f,pages);
                face[1]=foot[0];face[2]=head;
                RockFacet(face.Slice(0,3),stone,.88f,pages);
            }

            // A mineral lens exposed by a shoulder. Its companion steps off
            // one end and chips tumble across strike. Each component finds
            // its own grade. Nothing reads temporary buildings or occupants.
            private void InlandBed(RidgeMap map,ValleyMesh.InlandPages pages,System.Func<Vector3,float> ground,
                Vector3 p,Vector3 fall,float exposure,uint key,float limit)
            {
                var belt=map.Geology;
                float mineral=Lithology(map,p);
                float slate=Smooth(.54f,.81f,mineral);
                float tor=Smooth(.28f,.48f,mineral)*(1-slate);
                float shear=(key&255)/255f,wear=((key>>8)&255)/255f;
                float split=((key>>16)&255)/255f,load=(key>>24)/255f;
                float size=(.74f+1.41f*load*load)*(.81f+.37f*exposure);
                float width=size*(.46f+.18f*wear+.19f*tor-.135f*slate);
                float rise=width*(.47f+.25f*tor+.14f*slate+.23f*split)*(.71f+.32f*exposure);
                var bed=new Vector3(belt.East,0,belt.North);
                var contour=Vector3.Cross(Vector3.up,fall).normalized;
                float apron=1-Smooth(.52f,3.4f,p.y-ValleyFall.Water);
                if(apron>0 && contour.sqrMagnitude>.5f)
                {
                    var edge=new Breakline(map,p,contour,fall.magnitude);
                    // Gravel is caught across the wet shelf. Only a broken
                    // dry shoulder exposes a taller mass behind the wash.
                    size*=Mathf.Lerp(1,1.14f-.51f*edge.Ribs,apron);
                    width*=Mathf.Lerp(1,.53f+.57f*edge.Ribs,apron);
                    rise*=Mathf.Lerp(1,(.42f+.69f*edge.Ribs)*(1-.53f*edge.Gully),apron);
                    p+=contour*(edge.Side*size*apron*(.67f-edge.Ribs));
                }
                if(Vector3.Dot(contour,bed)<0)contour=-contour;
                var strike=Vector3.Lerp(bed,contour,.49f*Smooth(.07f,.38f,fall.magnitude)).normalized;
                var along=Quaternion.AngleAxis((shear-.5f)*(71+47*tor),Vector3.up)*strike;
                if((key&1024)!=0)along=-along;
                var across=Vector3.Cross(Vector3.up,along);
                var stone=LinearTint(Granite(mineral<.33f ? 2 : wear<.36f ? 5 : 3));
                if(!Outcrop(pages,ground,p,along,size,width,ExposedRise(rise,limit),slate,tor,stone,key))return;

                float side=Vector3.Dot(fall,across)<0 ? -1 : 1;
                float end=(key&2048)==0 ? 1 : -1;
                var wash=Vector3.Lerp(across*side,fall.normalized,.52f).normalized;
                if(split>.36f)
                {
                    var offset=along*(size*end*(.45f+.57f*wear))+across*(width*side*(.59f+.48f*shear));
                    float ratio=.34f+.34f*split;
                    var turn=Quaternion.AngleAxis(end*side*(18+47*wear-13*slate),Vector3.up)*along;
                    Outcrop(pages,ground,p+offset,turn,size*ratio,width*ratio,
                        ExposedRise(rise*ratio*(.65f+.43f*shear),limit),slate,tor,stone,JointKey((int)(key>>16),(int)(key&65535)));
                }
                int chips=1+(int)((key>>4)%3);
                for(int i=0;i<chips;i++)
                {
                    uint h=JointKey((int)(key&65535)+i,(int)(key>>16)-i);
                    float t=(i+((h>>8)&255)/255f)/chips,drift=(h&255)/255f-.5f;
                    var q=p+wash*(width*(.73f+1.61f*t))+along*(size*(drift*1.47f-.53f*end));
                    var axis=Quaternion.AngleAxis(drift*(79+71*t),Vector3.up)*along;
                    Spall(pages,ground,q,axis,width*(.57f-.37f*t),(h>>24)/255f,limit,stone);
                }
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

            // Resolve a narrow erosion slice in the same geological axes
            // as the upland faults. Sample the measured relief twice, first
            // at the wash then farther down the same vertical section.
            // A change of block exposes a fracture, never a second mesh.
            internal static void TideRays(float s,float t,out float toe,out float floor,out float flake)
            {
                const float span=3*GridPitch;
                int i=Mathf.FloorToInt(s/span),j=Mathf.FloorToInt(t/span);
                float u=s/span-i,v=t/span-j;
                uint grain=JointKey(i,j);
                bool broad=(grain&1)!=0;
                if((grain&2)!=0)(u,v)=(v,u);
                if((grain&4)!=0)u=1-u;
                float slip=((grain>>8)&255)/255f;
                float wear=((grain>>16)&255)/255f;
                float row=.14f+.42f*v;
                ulong top=StrataField.TidalSample(broad,u,row,span,span,slip,wear);
                ulong bed=StrataField.TidalSample(broad,u,row+.39f,span,span,slip,wear);
                toe=((int)(top>>48)-32768)*.001f;
                floor=((int)(bed>>48)-32768)*.001f;
                float tone=((top&255)+2*((top>>8)&255)+((top>>16)&255))*.25f;
                flake=Smooth(12,92,tone)-.5f;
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
                => Layers(new Lamina(a,origin,summit,sideStart,bluff,terrace),
                    new Lamina(b,origin,summit,sideStart,bluff,terrace),
                    new Lamina(c,origin,summit,sideStart,bluff,terrace),bluff);

            private void Layers(Lamina first,Lamina second,Lamina third,bool bluff)
            {
                System.Span<Lamina> tri=stackalloc Lamina[3];
                tri[0]=first; tri[1]=second; tri[2]=third;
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

            private void RockFacet(System.Span<Vector3> points,Color stone,float shade,
                ValleyMesh.InlandPages? pages=null,System.ReadOnlySpan<ulong> scan=default,Vector3 along=default,bool solid=false,
                Vector3 left=default,Vector3 right=default,bool shifted=false)
            {
                // One authored flake clips to a fan of at most four triangles.
                // Exposure varies across the cut, so the fan need not be planar.
                // Its diagonals are not faults. Use the area-weighted face for
                // every copy of a shared corner, retaining the real fractures
                // between flakes and the same ordered, page-local triangles.
                int accepted=0;
                Vector3 bearing=Vector3.zero;
                for(int j=2;j<points.Length;j++)
                {
                    var area=Vector3.Cross(points[j-1]-points[0],points[j]-points[0]);
                    // The clipped bank is a height field. A closed block
                    // has a bottom, walls and overhanging faces too. Their
                    // winding comes from the matching perimeter rings.
                    if(!solid && (area.y<=2e-8f || area.normalized.y<=0))continue;
                    if(solid && !(area.sqrMagnitude>1e-10f))
                        throw new System.InvalidOperationException("Degenerate ledge face.");
                    bearing+=area;
                    accepted|=1<<j;
                }
                if(accepted==0)return;
                // A complete face is a triangle or an ordered bevel fan.
                // Keep its true side normal through the material projection.
                if(solid && !(bearing.sqrMagnitude>1e-10f))
                    throw new System.InvalidOperationException("Inverted ledge bevel.");
                var normal=bearing/bearing.magnitude;
                // A measured face carries object-space normals and pigment
                // from both sides of the scan's UV cuts. Rebase these small
                // tilts onto the fitted facet. Keep its geometric hemisphere,
                // including where a fault turns almost vertical.
                var uphill=scan.IsEmpty ? default : Vector3.Cross(normal,along).normalized;
                if(solid && uphill.sqrMagnitude<.16f)
                    uphill=Vector3.ProjectOnPlane(Vector3.up,normal).normalized;
                var strike=scan.IsEmpty ? default : Vector3.Cross(uphill,normal);
                for(int j=2;j<points.Length;j++)
                {
                    if((accepted&(1<<j))==0)continue;
                    var destination=pages?.BeginTriangle() ?? Rock;
                    int first=-1;
                    for(int t=0;t<3;t++)
                    {
                        int corner=t==0 ? 0 : j-2+t;
                        var q=points[corner];
                        var tint=stone;
                        var face=normal;
                        if(!scan.IsEmpty)
                        {
                            ulong cell=scan[corner];
                            var sample=new Color((cell&255)/255f,((cell>>8)&255)/255f,((cell>>16)&255)/255f,0);
                            // Balance source iron against local granite. Carry
                            // its cavity luminance onto the cooler surfaces.
                            float brightness=.25f*sample.r+.64f*sample.g+.11f*sample.b;
                            sample=Color.Lerp(sample,new Color(brightness,brightness,brightness,0),.46f);
                            tint=Color.Lerp(stone,sample,.70f);
                            float rough=((cell>>24)&255)/255f;
                            float x=((int)((cell>>32)&255)-128)/127f;
                            float y=((int)((cell>>40)&255)-128)/127f;
                            var tilt=(strike*x+uphill*y)*(solid ? .12f+.11f*rough : .22f+.22f*rough);
                            if(!solid && tilt.y<-.83f*normal.y)tilt*=(-.83f*normal.y)/tilt.y;
                            // The two banks of a joint keep separate normals.
                            // Only soften the run down a continuous stone face.
                            // A shortened diagonal starts at the previous
                            // corner. Preserve the physical neighbouring face.
                            bool before=shifted ? corner<2 : corner==0 || corner==3;
                            var adjacent=before ? left : right;
                            if(solid && Vector3.Dot(normal,adjacent)>.64f)
                                tilt+=.46f*(adjacent-normal);
                            face=(normal+tilt).normalized;
                        }
                        int at=destination.Add(q,face,Weather(q,face,tint,shade),
                            new Vector4(-1,0,q.y-ValleyFall.Water,21));
                        if(t==0)first=at;
                    }
                    destination.Face(first,first+1,first+2);
                }
            }

            // Long, overlapping shelves, weathered back into the bank.
            // Below the tide their flared feet reach no farther than the
            // original talus. The longest axis follows the local face.
            public void Promontory(RidgeMap map,RidgeCoast coast,Vector3 corner,Vector3 normal,bool reverse,float length)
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
                    crest.y=RimGrade(map,coast,crest.x,crest.z)*.001f;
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
            public void Strata(RidgeMap map,RidgeCoast coast,Vector3 start,Vector3 normal,float length,bool island)
            {
                var tangent=Vector3.Cross(Vector3.up,normal);
                float turn=Mathf.Atan2(tangent.z,tangent.x);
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
                    seat.y=RimGrade(map,coast,seat.x,seat.z)*.001f;
                    // A dipping bed breaks out at the exposed points, but
                    // disappears under the gravel along sheltered reaches.
                    float sand=ValleySea.Sediment(seat.x,seat.z);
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
                    if(!island)sink=Mathf.Max(sink,1.27f);
                    Slab(outer-Up(sink*rise),width,rise,depth,turn,Granite(random.Next(6)),8,tidal:true);
                    if(point<.35f || end<3.5f)continue;
                    float inwardReach=Mathf.Min(end*.56f,3.45f*weight);
                    float pitch=turn+fall+Range(.09f,.33f);
                    float ridge=Range(.36f,1.12f)*weight;
                    var inner=seat-normal*(.41f+1.57f*inwardReach);
                    inner.y=RimGrade(map,coast,inner.x,inner.z)*.001f-.49f*ridge;
                    Slab(inner,inwardReach,ridge,inwardReach*.67f,pitch,Granite(random.Next(6)),8,tidal:true);
                }
            }

            // The dry line changes grade at the toe, but the exposed beds
            // and their debris run continuously down to the last return.
            public Vector3[,] Inlet(Vector3 a,float endZ,int side,List<Vector3> wall)
            {
                const float water=ValleyFall.Water;
                const float reach=TalusReach*.001f;
                const int rows=12;
                int count=wall.Count-1;
                var face=new Vector3[count+1,rows];
                var normal=Vector3.left*side;
                for (int k=0;k<=count;k++)
                {
                    var p=wall[k];
                    float remaining=Mathf.Max(0,Mathf.Min(p.z-a.z,endZ-p.z));
                    var cut=new TidalFace(p,remaining);
                    float rib=Smooth(.31f,.68f,cut.Fault);
                    float spur=Smooth(.33f,.67f,Mathf.PerlinNoise(92+p.x,31+p.z*.085f));
                    float ledge=Mathf.Min(reach,remaining)*(.10f+.49f*spur+.41f*rib);
                    float run=Mathf.Clamp(cut.Run,0,reach);
                    float head=p.y-water;
                    if(head<=0)
                    {
                        // A drowned station has neither a crest nor a
                        // splash line. Descend from its surveyed bed.
                        float bottom=Mathf.Min(p.y-.04f,water-RidgeCoast.Draft*.001f);
                        for(int r=0;r<rows;r++)
                        {
                            float t=r/(float)(rows-1);
                            face[k,r]=new Vector3(p.x,Mathf.Lerp(p.y,bottom,t),p.z)+normal*(run*.84f*t);
                        }
                        continue;
                    }
                    float crest=p.y-Mathf.Clamp(cut.Fall+.19f*(1-rib),Mathf.Min(.04f,.20f*head),.24f*head);
                    float spray=water+Mathf.Min(.49f*head,.09f+.19f*cut.Bay);
                    float joint=.40f+.39f*Smooth(.29f,.71f,Mathf.PerlinNoise(16+p.z*.17f,29+p.x));
                    float heel=.08f+.20f*cut.Bay;
                    Vector3 V(float level,float offset)=>new Vector3(p.x,level,p.z)+normal*offset;
                    // Roll the cliff itself above the surveyed rim. Long
                    // broken spurs carry shorter teeth, with shallow saddles
                    // between them. Pinch the return into the original cut
                    // gradually so no ledge ends in a flat underside.
                    float fade=Smooth(0,2.4f,remaining)*Smooth(0,.61f,head);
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
                    if(remaining>.34f && head>.24f)
                        Talus(new Vector3(p.x,Mathf.Min(p.y,RidgeCoast.BankHeight*.001f),p.z),
                            normal,run,cut.Fault,cut.Bay,remaining);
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

            public void Talus(Vector3 lip,Vector3 normal,float run,float fault,float bay,float remaining)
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
                // Sink the jointed crown below the dry lip.
                // Retain the draw sequence for the independent river inlet.
                float sink=Mathf.Max(.74f,1.27f*rise+Range(.013f,.099f));
                var root=lip+normal*runout-Up(sink);
                Slab(root,width,rise,depth,angle,Granite(random.Next(6)),7,tidal:true);
                if (Unit()>.55f) return;
                float scale=Range(.30f,.63f);
                float sign=Unit()<.5f ? -1 : 1;
                // A chip on the outward shelf stays below the dominant crest.
                var chip=root+Radial(angle)*(width*.71f*sign)+normal*(depth*.33f);
                Slab(chip,width*scale,rise*scale,depth*scale,angle,Granite(random.Next(6)),5,tidal:true);
            }

            // Foliage belongs to the observer-clipped strand. Reconstruct
            // only the chosen root triangles when that batch is prepared.
            // Neither pass reads occupancy or advances the fan seed.
            internal static void GrowFaults(RidgeMap map,RidgeCoast coast,ValleyMesh plants,
                Dictionary<(int,int),StrandTurn> turns)
            {
                Vector3 Lip(int x,int y)=>new Vector3(x-RidgeLayout.OriginX,0,map.MainY-y)*.001f;
                foreach(var cut in coast.Cuts)
                {
                    var start=Lip(cut.X,cut.Y);
                    float length=(Lip(cut.EndX,cut.EndY)-start).magnitude;
                    var face=new Vector3(cut.EndY-cut.Y,0,cut.EndX-cut.X).normalized;
                    BrokenFoot(map,coast,start,face,Vector3.Cross(Vector3.up,face),length,
                        turns[(cut.X,cut.Y)],turns[(cut.EndX,cut.EndY)],cut.ApronDepth*.001f,null,plants);
                }
            }

            // A fault breaks through the backing slope. Its separate
            // masses share the public, apron-clipped batch with the exposed heels.
            private static void BrokenFoot(RidgeMap map,RidgeCoast coast,Vector3 start,Vector3 face,
                Vector3 tangent,float length,StrandTurn first,StrandTurn last,float apron,Landscape? draw,ValleyMesh? plants)
            {
                // ApronDepth measures the relief already added to this cut.
                // It buys room behind the surveyed lip, never a second shift
                // into navigable water. The chart still owns every turn.
                bool ledge=apron>.35f;
                if(length<(ledge ? 2.38f : 4.8f))return;
                uint grain=JointKey(Mathf.RoundToInt(start.x*1000),Mathf.RoundToInt(start.z*1000));
                float t=.39f+.22f*(grain&255)/255f;
                var root=start+tangent*(t*length);
                root.y=.001f*RimGrade(map,coast,root.x,root.z);
                float load=RockyFoot(map,coast,root,face,out float backing);
                float spread=Smooth(.35f,5.1f,apron);
                float thrust=Smooth(2.26f,8.1f,backing);
                if(!ledge && load<.24f && thrust<=.36f)return;
                float fold=SurfFold(map,root);
                // The chart selects resistant shoulders even where the
                // front of the apron is low or its soil is wet. Let the
                // mineral field vary the break, not erase the outcrop.
                float bedrock=Mathf.Max(thrust,spread);
                load=Mathf.Max(load,ledge ? .26f+.31f*spread+.37f*fold : .32f*thrust);
                float room=Mathf.Min(t,1-t)*length;
                float rake=((grain>>8)&255)/255f;
                float breakage=((grain>>16)&255)/255f;
                float tilt=(grain>>24)/255f;
                float sign=tilt<.5f ? 1 : -1;
                // A resistant rib spans neighbouring cuts. The stronger
                // side of the fold carries the step all the way to the
                // water. In the recess between ribs, leave the transition
                // to the existing sediment and fine wash.
                var bed=map.Geology;
                float station=bed.East*root.x+bed.North*root.z+bed.Along;
                float offset=bed.North*root.x-bed.East*root.z+bed.Across;
                float rib=Smooth(-.56f,.67f,ShoreFold(station,offset)+.33f*(fold-.5f));
                float lift=bedrock*Smooth(.16f,.83f,.42f*fold+.17f*load+.47f*rib);
                if(lift>.08f)
                {
                    float shoulder=Mathf.Min(.96f*room,4.92f+3.21f*lift);
                    float relief=Mathf.Max(.49f*backing,1.09f+1.82f*spread);
                    float peak=Mathf.Min(relief,(1.43f+4.18f*lift)*(.89f+.32f*rake));
                    float dip=tangent.z*bed.East-tangent.x*bed.North;
                    float strike=tangent.x*bed.East+tangent.z*bed.North;
                    float plunge=Mathf.Clamp(.53f*dip+.20f*strike+.18f*(tilt-.5f),-.57f,.57f);
                    // A broad cap rolls down into the moving water. The
                    // broken side of the cap sheds a lower slumped bench
                    // whose bedding dips across the original fault.
                    float heel=Mathf.Max(2.96f+1.74f*lift,Mathf.Min(7.66f,apron+.63f));
                    Sheet(0,t*length,shoulder,peak,heel,plunge);
                    if(lift>.39f)
                    {
                        float step=sign*shoulder*(.48f+.21f*breakage);
                        Sheet(1,t*length+step,shoulder*(.46f+.26f*rake),peak*(.43f+.26f*tilt),
                            heel*(.41f+.23f*breakage),-.81f*plunge);
                    }
                }
                if(draw==null)return;
                // The upended pieces collect along the other break. Give
                // their exposed feet a broad, low tumble into a wet fan.
                float shear=.05f+.14f*rake;
                float half=Mathf.Min(.92f*room,(1.76f+3.82f*load)*(.84f+.29f*tilt));
                float rise=(.53f+1.41f*load)*(.73f+.54f*rake)*(1-.21f*breakage)*(.43f+.45f*rib);
                float depth=.82f+1.75f*load;
                bool scarp=load>.57f || lift>.48f;
                float tumble=sign*(.16f+.72f*lift);
                Spall(0,7,-tumble,.86f-.41f*lift,rise,depth,.84f+.14f*tilt,shear);
                Spall(1,6,sign*(.52f+.44f*rake),.29f+.26f*tilt,
                    rise*(.93f-.46f*breakage),depth*(.43f+.43f*tilt),.69f+.29f*breakage,-.19f);
                if(scarp)
                    Spall(2,5,-sign*(.34f+.22f*breakage),.19f+.24f*rake,
                        rise*(.18f+.34f*breakage),depth*.38f,.96f,-shear);
                int loose=scarp ? 3 : 1;
                for(int k=0;k<loose;k++)
                {
                    float bank=k==1 ? -sign : sign;
                    float size=k==0 ? .14f+.12f*breakage : k==1 ? .09f+.10f*rake : .053f+.057f*tilt;
                    Spall(3+k,scarp ? 4 : 5,bank*(.32f+.52f*breakage+.16f*k),size,
                        rise*size,.14f+.63f*size,.99f-.12f*tilt,.15f*bank);
                }

                void Sheet(int layer,float centre,float width,float peak,float back,float plunge)
                {
                    // A broad shoulder may just touch the tight turn at
                    // a cove mouth. Search inward for room before losing
                    // the whole bed. A narrow fin must not keep the full
                    // height of the original promontory.
                    width=Mathf.Min(width,.96f*Mathf.Min(centre,length-centre));
                    float available=0,area=0,best=0;
                    for(int pass=0;pass<3;pass++)
                    {
                        float span=width*(pass==0 ? 1 : pass==1 ? .74f : .55f);
                        if(span<.93f)break;
                        first.Station(last,face,length,centre-span,out float left);
                        first.Station(last,face,length,centre+span,out float right);
                        float roomBack=Mathf.Min(back,.84f*Mathf.Min(left,right));
                        if(roomBack>=1.42f && span*roomBack>area)
                        {
                            area=span*roomBack;
                            best=span;
                            available=roomBack;
                        }
                        if(roomBack>=back)break;
                    }
                    if(best==0)return;
                    width=best;
                    back=available;
                    peak=Mathf.Min(peak,Mathf.Min(1.36f*back,1.12f*width));
                    float reach=TalusReach*.001f*.97f;
                    uint seam=JointKey((int)(grain>>16)+layer,(int)(grain&65535));
                    const float water=ValleyFall.Water;
                    const float keel=water-RidgeCoast.Draft*.001f-.11f;
                    // Resolve a cross joint at half the survey pitch. The
                    // largest shoulder is 8.13 m either side of its axis:
                    // at most 13 spans, six rows, one stack-resident strip.
                    // Shearing every row in one basis keeps the cells open.
                    const int rows=6;
                    const float scaleAlong=.79f;
                    int spans=Mathf.Max(5,Mathf.CeilToInt(2*scaleAlong*width/(GridPitch*.5f)));
                    bool broad=(layer==0)==((width>2.41f && tilt>.28f) || plunge<-.27f);
                    float faceHeight=Mathf.Sqrt(back*back+peak*peak);
                    Vector3 Point(int i,int j,out ulong sample)
                    {
                        uint corner=JointKey((int)(seam&65535)+i,(int)(seam>>16));
                        float wear=(corner&255)/255f;
                        float lip=((corner>>8)&255)/255f;
                        float notch=((corner>>16)&255)/255f;
                        float shift=i==0 || i==spans ? 0 : .38f*(wear-.5f);
                        float x=2*(i+shift)/spans-1;
                        // Cut into the same stone as the inland scarp. The
                        // joints change the outline as well as the pigment.
                        // Use a fixed station on the source rock before
                        // projecting the last two rows into the wash.
                        float sourceDepth=j switch
                        {
                            0=>-back,1=>-back*(.57f+.15f*lip),2=>-back*(.33f+.12f*notch),
                            3=>-back*(.055f+.16f*wear),4=>0,_=>reach
                        };
                        sample=StrataField.TidalSample(broad,.5f+.5f*x,(reach-sourceDepth)/(back+reach),2*width,faceHeight,
                            layer==0 ? breakage : tilt,rake);
                        float relief=((int)(sample>>48)-32768)*.001f;
                        float nose=Smooth(-.33f,.42f,relief+.43f*(lip-.5f)+.29f*(rib-.5f));
                        // The drowned heel always projects beyond its
                        // shoulder, even at the deepest fracture.
                        float across=j==4 ? reach*(.105f+.63f*nose) :
                            j==5 ? reach*(.82f+.18f*lip) : sourceDepth;
                        float u=(across+back)/(back+reach);
                        float slide=scaleAlong*x+.65f*plunge*(u-.5f);
                        var p=start+tangent*(centre+width*slide)+face*across;
                        if(j==5)p.y=keel;
                        else if(i==0 || i==spans || j==0)
                        {
                            // Hide the rim under both the grade and the
                            // wash. Retain the local rise behind the crest
                            // where the foot cuts back under a tall face.
                            if(across>-.12f)p.y=keel;
                            else
                            {
                                float baseHeight=RimGrade(map,coast,p.x,p.z)*.001f-.19f;
                                p.y=Mathf.Min(baseHeight,water+peak*(.36f+.44f*(1-u)));
                            }
                        }
                        else
                        {
                            // A dipping split transfers the resistant bed
                            // from the upper shelf to a lower, seaward one.
                            // The exposed return runs into the real grade.
                            float rakeDown=(layer==0 ? sign : -sign)*x;
                            float seamX=.28f*(2*tilt-1)+plunge*(u-.5f);
                            float split=x-seamX+.074f*(notch-.5f);
                            float fracture=1-Smooth(.025f,.32f,Mathf.Abs(split));
                            float step=Smooth(-.16f,.14f,sign*split);
                            float end=Smooth(0,.38f,1-Mathf.Abs(x));
                            float joint=(.89f-.19f*rakeDown+.14f*(lip-.5f))*(1-.82f*fracture)*end;
                            // A tall wall several metres inland cannot prop
                            // up a narrow vertical fin at the waterline.
                            // Measure the stone above its own bearing and
                            // taper the available lift to the drowned keel.
                            float support=Mathf.Min(peak,.83f*(reach-across));
                            float measured=Mathf.Clamp(relief,-.45f*support,.37f*support);
                            if(j==4)
                            {
                                // A staggered wet toe breaks through the
                                // surf in places, disappearing in the joint.
                                p.y=water-.13f+support*joint*(.46f+.72f*nose)+measured;
                            }
                            else
                            {
                                float grade=RimGrade(map,coast,p.x,p.z)*.001f;
                                float bedHeight=j switch
                                {
                                    1=>.28f+.24f*wear,
                                    2=>1.03f-.51f*step-.13f*notch,
                                    _=>.39f+.48f*step+.14f*rib
                                };
                                float above=joint*(bedHeight*support+measured)-.19f*(1-end+.63f*fracture);
                                p.y=Mathf.Min(root.y+peak,grade+Mathf.Min(support,above));
                            }
                        }
                        return p;
                    }
                    // A tall lip next to a notch needs the shorter diagonal
                    // in both the visible mesh and its planted triangle.
                    static bool Turn(Vector3 a,Vector3 b,Vector3 c,Vector3 d)=>
                        (a-c).sqrMagnitude>(b-d).sqrMagnitude;
                    if(plants!=null)
                    {
                        // Root in the actual lee triangle, with spread
                        // checked against the chart at every public scale.
                        int col=(seam&1)==0 ? spans/3 : spans/2;
                        int step=layer==0 ? 2 : 3;
                        var a=Point(col,step-1,out _);
                        var b=Point(col,step,out _);
                        var c=Point(col+1,step,out _);
                        var d=Point(col+1,step-1,out _);
                        if(Turn(a,b,c,d))c=d;
                        var normal=Vector3.Cross(b-a,c-a).normalized;
                        if(normal.y<.28f)return;
                        int members=3+(int)((seam>>5)&3);
                        for(int i=0;i<members;i++)
                        {
                            uint seed=JointKey((int)(seam>>16),i+(int)(seam&65535));
                            float roll=(seed&255)/255f;
                            float light=((seed>>8)&255)/255f;
                            var foot=Vector3.Lerp(Vector3.Lerp(a,b,.15f+.81f*roll),c,(i+.43f)/members);
                            if(foot.y<water+.28f || foot.y<SurveyGrade(map,foot))continue;
                            string species=foot.y<water+1 || roll<.21f ? "StrandSedge" :
                                light>.78f && i==1 ? "NurseryBloom" : "NurseryGreen";
                            var native=PlantEnvelope(species,map.Scale);
                            float radius=.27f+.39f*light;
                            float height=.24f+.48f*light;
                            int x=RidgeLayout.OriginX+Mathf.RoundToInt(foot.x*1000);
                            int y=map.MainY-Mathf.RoundToInt(foot.z*1000);
                            int gap=Mathf.CeilToInt(1000*(radius+RidgePlanting.WindMargin));
                            if(!coast.Dry(x,y,gap,gap))continue;
                            float spread=radius/native.Radius;
                            var size=new Vector3(spread,height/native.Rise,spread*(.51f+.48f*roll));
                            plants.AddStand(species,Matrix4x4.TRS(foot-Up(.04f),
                                Quaternion.Euler(0,(seed>>16)%360,0),size));
                        }
                        return;
                    }
                    if(draw==null)return;
                    Color tint=LinearTint(Granite(layer==1 ? 5 : tilt>.64f ? 3 : 2));
                    int count=rows*(spans+1);
                    System.Span<Vector3> strip=stackalloc Vector3[count];
                    System.Span<ulong> rays=stackalloc ulong[count];
                    for(int i=0;i<=spans;i++)
                    {
                        int row=i*rows;
                        for(int j=0;j<rows;j++)strip[row+j]=Point(i,j,out rays[row+j]);
                    }
                    // A previously emitted corner cannot be lowered when
                    // a later chord encounters a gully. Seat all three
                    // returns before copying any triangles to the strand.
                    for(int i=rows;i<count;i+=rows)
                        StrataField.SeatReturn(map,ref strip[i-rows],ref strip[i]);
                    for(int j=1;j<rows;j++)
                    {
                        int k=count-rows+j;
                        StrataField.SeatReturn(map,ref strip[j-1],ref strip[j]);
                        StrataField.SeatReturn(map,ref strip[k-1],ref strip[k]);
                    }
                    System.Span<Vector3> plane=stackalloc Vector3[5];
                    System.Span<ulong> faceRays=stackalloc ulong[5];
                    for(int i=1;i<=spans;i++)
                    for(int j=1;j<rows;j++)
                    {
                        int c=i*rows+j,b=c-rows,a=b-1,d=c-1;
                        int cut=Turn(strip[a],strip[b],strip[c],strip[d]) ? 1 : 0;
                        plane[cut]=strip[a];plane[cut+1]=strip[b];
                        plane[cut+2]=strip[c];plane[(cut+3)&3]=strip[d];
                        faceRays[cut]=rays[a];faceRays[cut+1]=rays[b];
                        faceRays[cut+2]=rays[c];faceRays[(cut+3)&3]=rays[d];
                        float tone=j==5 ? .43f : j==4 ? .57f : j==3 ? .78f : .89f;
                        tone*=i==spans/2+1 ? 1 : .76f+.13f*rake;
                        var chord=plane[2]-plane[0];
                        var n0=Vector3.Cross(plane[1]-plane[0],chord).normalized;
                        var n1=Vector3.Cross(chord,plane[3]-plane[0]).normalized;
                        if(Vector3.Dot(n0,n1)<.64f)
                        {
                            // A broken face needs both normals. Sharing the
                            // shadowed side's normal blacks out its lit lip.
                            plane[4]=plane[0];faceRays[4]=faceRays[0];
                            draw.RockFacet(plane.Slice(0,3),tint,tone,scan:faceRays.Slice(0,3),along:tangent);
                            draw.RockFacet(plane.Slice(2,3),tint,tone,scan:faceRays.Slice(2,3),along:tangent);
                        }
                        else draw.RockFacet(plane.Slice(0,4),tint,tone,scan:faceRays.Slice(0,4),along:tangent);
                    }
                }

                void Spall(int part,int sides,float shift,float scale,float height,float back,float toe,float lean)
                {
                    float centre=t*length+shift*half;
                    float width=Mathf.Min(half*scale,.83f*Mathf.Min(centre,length-centre));
                    bool chip=part>=3;
                    if(width<(chip ? .12f : .32f))return;
                    first.Station(last,face,length,centre-width,out float left);
                    first.Station(last,face,length,centre+width,out float right);
                    float spare=Mathf.Min(left,right);
                    back=Mathf.Min(back,.81f*spare);
                    float reach=toe*Mathf.Min(TalusReach*.001f,.87f*spare);
                    if(back<(chip ? .09f : .31f) || reach<.059f)return;
                    const float water=ValleyFall.Water;
                    var anchor=start+tangent*centre;
                    float lip=.001f*RimGrade(map,coast,anchor.x,anchor.z);
                    // A chip seated at a fixed fraction of a tall cliff
                    // became a post, however small its actual footprint.
                    // Size the exposed part from its own bearing. The
                    // submerged heel still closes against the sounding.
                    float span=.5f*(back+reach);
                    float support=Mathf.Min(width,span);
                    float seat=Mathf.Min(lip,water+support*(chip ? .21f : part==2 ? .52f : 1.39f));
                    height=Mathf.Min(height,Mathf.Min((chip ? .56f : 1.04f)*width,1.52f*span));
                    uint key=JointKey((int)(grain&65535)+part,(int)(grain>>16)-part);
                    var tone=LinearTint(Granite((int)((key>>24)%6)));
                    float angle=(key&255)*(Mathf.PI*.5f/255f);
                    float dip=.24f+.33f*(((key>>8)&255)/255f);
                    float plunge=sign*((key&65536)==0 ? .36f : -.23f);
                    var axis=anchor+face*(reach-span);
                    float crest=seat+height;
                    const float rootLevel=water-.001f*RidgeCoast.Draft-.11f;
                    // A skewed radial fan keeps every section in order. The
                    // skirts have a deliberately different outline from the
                    // dipping cap. A missing corner cuts an oblique recess.
                    System.Span<Vector3> skirt=stackalloc Vector3[6];
                    System.Span<Vector3> facet=stackalloc Vector3[4];
                    System.Span<ulong> samples=stackalloc ulong[6];
                    System.Span<ulong> rays=stackalloc ulong[4];
                    // Keep every bevel cut from one patch of the parent
                    // face. Thin rubble carries only its own local sample.
                    bool broad=part==0 || part>1 && tilt>.51f;
                    ulong Sample(float u,float v)=>StrataField.TidalSample(broad,
                        .5f+.5f*u,.5f-.5f*v,2*width,2*span,breakage,rake);
                    ulong centreRay=Sample(0,0);
                    var high=axis;
                    high.y=crest;
                    int previous=3;
                    for(int i=0;i<=sides;i++)
                    {
                        int row=3-previous;
                        int corner=i==sides ? 0 : i;
                        uint joint=JointKey((int)(key&65535)+corner,(int)(key>>16));
                        float arc=angle+(corner+((joint&255)/255f-.5f)*.46f)*(2*Mathf.PI/sides);
                        float radius=.76f+.24f*((joint>>8)&255)/255f;
                        float v=-Mathf.Sin(arc)*radius;
                        float u=.93f*Mathf.Cos(arc)*radius+lean*v;
                        var radial=tangent*(width*u)+face*(span*v);
                        float notch=((joint>>16)&255)/255f;
                        float rim=(chip ? .46f : .34f)+.25f*notch;
                        float pitch=height*(plunge*u-dip*v);
                        ulong sample=Sample(u*rim,v*rim);
                        float split=Mathf.Clamp(((int)(sample>>48)-32768)*.001f,-.31f*height,.22f*height);
                        var basePoint=axis+radial;
                        basePoint.y=rootLevel;
                        var cap=axis+radial*rim;
                        cap.y=crest+pitch*rim-.12f*height*(1-notch)+split;
                        skirt[row]=basePoint;
                        samples[row]=Sample(u,v);
                        if(part<2)
                        {
                            float heel=.76f+.215f*(joint>>24)/255f;
                            var shoulder=axis+radial*heel;
                            float breakAt=.34f+.37f*notch;
                            float edge=Mathf.Lerp(seat,cap.y,breakAt)-.16f;
                            // Step one flank down into the wash instead of
                            // cutting a level rim around the entire stone.
                            float slough=Smooth(.13f,.91f,v+plunge*u)*(.11f+.74f*(1-notch));
                            shoulder.y=Mathf.Lerp(edge,water+.13f*height,slough);
                            skirt[row+1]=shoulder;
                            samples[row+1]=Sample(u*heel,v*heel);
                        }
                        int tiers=part<2 ? 2 : 1;
                        skirt[row+tiers]=cap;
                        samples[row+tiers]=sample;
                        if(i>0)
                        {
                            for(int j=0;j<tiers;j++)
                            {
                                facet[0]=skirt[previous+j];
                                facet[1]=skirt[row+j];
                                facet[2]=skirt[row+j+1];
                                facet[3]=skirt[previous+j+1];
                                rays[0]=samples[previous+j];
                                rays[1]=samples[row+j];
                                rays[2]=samples[row+j+1];
                                rays[3]=samples[previous+j+1];
                                draw.RockFacet(facet,tone,j==0 ? .56f : .75f,scan:rays,along:tangent);
                            }
                            facet[0]=skirt[previous+tiers];
                            facet[1]=cap;
                            facet[2]=high;
                            rays[0]=samples[previous+tiers];
                            rays[1]=sample;
                            rays[2]=centreRay;
                            draw.RockFacet(facet.Slice(0,3),tone,.89f,scan:rays.Slice(0,3),along:tangent);
                        }
                        previous=row;
                    }
                }
            }

            // An angular cut at the foot of a cliff carries one fractured
            // nose across both bearings. Sample both halves at the same
            // millimetre knot, along the common bisector. Cap the sweep by
            // the actual room at every station. A dock still cuts the whole
            // ledge from the strand, even when it seats on a short return.
            public void RivenTurn(RidgeMap map,RidgeCoast coast,Vector3 corner,Vector3 face,float length,
                StrandTurn turn,StrandTurn far,int side)
            {
                if(turn.bend<.38f || turn.radius<.73f)return;
                const float water=ValleyFall.Water;
                const float keel=water-RidgeCoast.Draft*.001f-.13f;
                corner.y=RimGrade(map,coast,corner.x,corner.z)*.001f;
                // Low angular beaches already shed loose stone. Look inland
                // through the notch for a parent cliff behind the dry lip.
                if(corner.y<=water+.68f)return;
                var root=corner-turn.axis*8.4f;
                float head=RimGrade(map,coast,root.x,root.z)*.001f-corner.y;
                if(head<=.82f)return;
                float resistance=Smooth(.82f,7.1f,head);
                float fold=SurfFold(map,corner);
                float mineral=Lithology(map,corner);
                uint key=JointKey(Mathf.RoundToInt(corner.x*1000),Mathf.RoundToInt(corner.z*1000));
                float slip=(key&255)/255f,wear=((key>>8)&255)/255f;
                var strike=Vector3.Cross(Vector3.up,turn.axis);
                float dip=strike.x*map.Geology.East+strike.z*map.Geology.North;
                float depth=Mathf.Min(2.34f,.78f+.89f*resistance+.76f*fold);
                float height=Mathf.Min(.94f*turn.radius,(.32f+1.03f*resistance+.42f*fold)*
                    Smooth(.27f,.78f,turn.bend));
                float run=Mathf.Min(.49f*length,2.16f+1.05f*resistance+.41f*side*dip);
                int count=Mathf.Max(3,Mathf.CeilToInt(run/StrandStep));
                var tangent=Vector3.Cross(Vector3.up,face);
                var tone=LinearTint(Granite(mineral<.34f ? 2 : fold<.43f ? 5 : 3));
                bool broad=slip+.31f*mineral>.67f;
                const int rows=6;
                System.Span<Vector3> strip=stackalloc Vector3[rows*2];
                System.Span<ulong> sample=stackalloc ulong[rows*2];
                System.Span<Vector3> plane=stackalloc Vector3[4];
                System.Span<ulong> rays=stackalloc ulong[4];
                int prior=rows;
                for(int i=0;i<=count;i++)
                {
                    int row=rows-prior;
                    float t=i/(float)count,along=t*run;
                    var bearing=turn.Station(far,face,length,along,out float room);
                    var lip=corner+tangent*(side*along);
                    lip.y=RimGrade(map,coast,lip.x,lip.z)*.001f;
                    float back=Mathf.Min(depth,.89f*room);
                    float reach=.97f*Mathf.Min(TalusReach*.001f,room);
                    // Follow a cross fracture down one cheek and out
                    // through the surf. Expose the upstream half of one
                    // course and the downstream half of the next.
                    float x=side*along;
                    float u=.5f+x/7.4f;
                    float scarf=1-Smooth(.03f,.53f,Mathf.Abs(x-(.94f+.27f*fold)*(wear<.5f ? -1 : 1)));
                    float joint=Smooth(-.26f,.48f,x+.44f*dip);
                    float broken=Smooth(.03f,.54f,Mathf.Abs(x+.31f*wear));
                    float edge=1-Smooth(.55f,1,t);
                    for(int j=0;j<rows;j++)
                    {
                        ulong ray=StrataField.TidalSample(broad,u,1-j*.2f,7.4f,
                            depth+height+corner.y-water,slip,wear);
                        sample[row+j]=ray;
                        float cut=Mathf.Clamp(((int)(ray>>48)-32768)*.001f,-.42f,.42f);
                        float rib=Smooth(-.47f,.46f,cut+.37f*(joint-.5f)-.62f*scarf+.26f*broken);
                        float r=j switch
                        {
                            0=>-back,1=>-back*(.46f+.26f*joint),2=>-back*(.09f+.21f*scarf),
                            3=>reach*(.17f+.37f*rib),4=>reach*(.64f+.22f*rib),_=>reach
                        };
                        var q=lip+bearing*r;
                        float bed=r<0 ? RimGrade(map,coast,q.x,q.z)*.001f : water;
                        float level=j switch
                        {
                            1=>.55f+.26f*joint,2=>.71f+.27f*rib,
                            3=>.29f+.39f*(1-joint),_=>.13f*rib
                        };
                        float crest=lip.y+height*level*(1-.74f*scarf)+cut*.49f;
                        if(j==4)crest=water+(.14f+.53f*rib)*(lip.y-water)+cut*.26f;
                        float buried=r<0 ? Mathf.Min(lip.y,bed)-.24f : keel;
                        q.y=j==0 || j==rows-1 ? buried : Mathf.Lerp(buried,crest,edge);
                        strip[row+j]=q;
                        if(i==0 || j==0)continue;
                        int a=side>0 ? prior : row,b=side>0 ? row : prior;
                        plane[0]=strip[a+j-1];plane[1]=strip[a+j];
                        plane[2]=strip[b+j];plane[3]=strip[b+j-1];
                        rays[0]=sample[a+j-1];rays[1]=sample[a+j];
                        rays[2]=sample[b+j];rays[3]=sample[b+j-1];
                        RockFacet(plane,tone,j<3 ? .89f : j==3 ? .76f : .59f,scan:rays,along:strike);
                    }
                    prior=row;
                }
            }

            // The oblique shore has a continuous mineral strike. Coarse plates
            // breach the slope in runs. Their broken ends shed successively
            // smaller tilted fragments down to the intertidal wash. The gaps
            // between them are real sediment pockets, not a second rock wall.
            private static void Wash(RidgeMap map,RidgeCoast coast,ValleyMesh stone,Vector3 start,
                Vector3 face,Vector3 tangent,float length,StrandTurn first,StrandTurn last,float apron)
            {
                const float water=ValleyFall.Water;
                var bed=map.Geology;
                float strike=bed.East*tangent.x+bed.North*tangent.z;
                float dip=bed.East*face.x+bed.North*face.z;
                float lean=strike*dip;
                int cells=Mathf.Max(1,Mathf.RoundToInt(length/6.8f));
                float step=length/cells;
                for(int i=0;i<cells;i++)
                {
                    var mid=start+tangent*(step*(i+.5f));
                    uint key=JointKey(Mathf.RoundToInt(mid.x*1000),Mathf.RoundToInt(mid.z*1000));
                    float at=step*(i+.23f+.54f*(key&255)/255f);
                    var p=start+tangent*at;
                    float rise=RimGrade(map,coast,p.x-FootDepth*face.x,p.z-FootDepth*face.z)*.001f-water;
                    float relief=Smooth(.65f,6.7f,rise);
                    float fold=SurfFold(map,p),mineral=Lithology(map,p);
                    float breakage=((key>>8)&255)/255f;
                    float bedrock=Smooth(.23f,.76f,.37f*mineral+.43f*fold+.32f*relief+.12f*Smooth(0,3,apron));
                    if(breakage>.09f+.89f*bedrock)continue;
                    float drift=lean+.27f*(((key>>16)&255)/255f-.5f)<0 ? -1 : 1;
                    float width=Mathf.Min(.42f*step,.52f+1.93f*bedrock+.37f*breakage);
                    float lift=width*(.19f+.32f*relief+.39f*(key>>24)/255f);
                    float joint=mineral+.34f*(fold-.5f)+.19f*(breakage-.5f);
                    var body=joint<.40f ? ValleyStrata.Profile.Ledge :
                        joint<.61f ? ValleyStrata.Profile.Split : ValleyStrata.Profile.Schist;
                    float sweep=.47f*lean+.13f*drift;
                    Block(0,body,at,width,lift,.56f*width,sweep,.09f+.23f*relief);
                    var slab=fold<.44f ? ValleyStrata.Profile.Schist : ValleyStrata.Profile.Ledge;
                    Block(1,slab,at-drift*width*(.47f+.51f*breakage),
                        width*(.39f+.34f*fold),lift*(.37f+.31f*breakage),width*(.18f+.18f*fold),-.45f*sweep,.16f);

                    // Loose blocks jam on the opposite flank, then the stream
                    // narrows to tilted chips in the rinse at their feet.
                    int count=3+(int)((key>>20)&3);
                    for(int j=0;j<count;j++)
                    {
                        uint k=JointKey((int)(key&65535)+j,(int)(key>>16));
                        float u=(j+.8f*(k&255)/255f)/count;
                        float size=width*(.055f+.36f*(1-u)*(1-u));
                        float along=at+drift*width*(.39f+.98f*u+.41f*(((k>>8)&255)/255f-.5f));
                        var shape=j==0 && fold<.59f ? ValleyStrata.Profile.Erratic :
                            (ValleyStrata.Profile)((k>>16)%ValleyStrata.ProfileCount);
                        Block(j+2,shape,along,size,size*(.47f+.52f*(k>>24)/255f),size*.56f,
                            sweep+1.43f*(((k>>16)&255)/255f-.5f),.19f);
                    }

                    void Block(int part,ValleyStrata.Profile profile,float centre,float span,
                        float height,float depth,float skew,float rake)
                    {
                        // All native tiers fit inside the same transformed
                        // sphere. Fit its alongshore support between turns
                        // and its normal projection inside the draft margin.
                        float half=Mathf.Min(centre,length-centre);
                        if(half<.12f)return;
                        float radius=Mathf.Min(half*.93f,ValleyStrata.OuterRadius*span);
                        first.Station(last,face,length,centre-radius,out float left);
                        first.Station(last,face,length,centre+radius,out float right);
                        float room=.88f*Mathf.Min(left,right);
                        float fit=Mathf.Min(radius,room*.5f)/(ValleyStrata.OuterRadius*span);
                        var size=new Vector3(span,height,depth)*fit;
                        if(size.x<.086f)return;
                        var axis=(tangent+face*skew).normalized;
                        var normal=(Vector3.up+Vector3.Cross(axis,Vector3.up)*rake).normalized;
                        var cross=Vector3.Cross(axis,normal);
                        float front=ValleyStrata.OuterRadius*new Vector3(size.x*Vector3.Dot(axis,face),
                            size.y*Vector3.Dot(normal,face),size.z*Vector3.Dot(cross,face)).magnitude;
                        uint h=JointKey((int)(key>>16)+part,(int)(key&65535));
                        float inset=Mathf.Max(front-.97f*(TalusReach*.001f),
                            size.z*(part==0 ? .58f : -.07f+.68f*(h&255)/255f));
                        var q=start+tangent*centre-face*inset;
                        int x=RidgeLayout.OriginX+Mathf.RoundToInt(q.x*1000);
                        int y=map.MainY-Mathf.RoundToInt(q.z*1000);
                        if(x<coast.Left || x>coast.Right || y<coast.Top || y>coast.Bottom)return;
                        q.y=.001f*coast.Bed(x,y);
                        if(q.y<=water-size.y*.42f)return;
                        // The station sits inside every tier, even on a
                        // scoured wet seam. Embedded stone cannot float as
                        // its crown simplifies. Only detached chips tumble.
                        int frame=part<2 ? ValleyStrata.FramesPerAxis | ((int)(h>>8)&2) :
                            (int)((h>>8)%ValleyStrata.FrameCount);
                        stone.BedRock((int)profile,frame,q-normal*(size.y*.18f),axis,normal,size);
                    }
                }
            }

            // A sorting fan starts in the lee. Spend its heaviest fragments
            // on the broken shoulder, then seat smaller stones on the sweep.
            public void GravelFans(RidgeMap map,RidgeCoast coast,Vector3 start,Vector3 normal,float length,
                bool oblique,StrandTurn first,StrandTurn last,float apron,ValleyMesh stone)
            {
                var tangent=Vector3.Cross(Vector3.up,normal);
                float strike=Mathf.Atan2(tangent.z,tangent.x);
                if(oblique)
                {
                    BrokenFoot(map,coast,start,normal,tangent,length,first,last,apron,this,null);
                    Wash(map,coast,stone,start,normal,tangent,length,first,last,apron);
                    return;
                }
                for(float at=Range(.13f,3.48f);at<length;at+=Range(4.2f,10.9f))
                {
                    var lip=start+tangent*at;
                    float sand=ValleySea.Sediment(lip.x,lip.z);
                    float rock=Lithology(map,lip);
                    float fan=1-Smooth(.18f,.67f,rock);
                    if(Unit()<.19f+.24f*sand+.14f*rock)continue;
                    float bend=Range(-2.4f,2.4f);
                    float along=Range(1.9f,5.6f);
                    float extent=Range(2.4f,7.6f);
                    float block=Range(.36f,1.25f)*(1.16f-.36f*fan);
                    int count=random.Next(7,15)+Mathf.RoundToInt(fan*13);
                    for(int j=0;j<count;j++)
                    {
                        float u=Unit(),t=u*u;
                        var p=lip+normal*(t*extent-extent*.64f)+tangent*(bend*t+Range(-1,1)*along*(.31f+t));
                        int x=RidgeLayout.OriginX+Mathf.RoundToInt(1000*p.x),y=map.MainY-Mathf.RoundToInt(1000*p.z);
                        if(x<coast.Left || x>coast.Right || y<coast.Top || y>coast.Bottom)continue;
                        float span=block*(1-.68f*t)*(j<2 ? 1 : Range(.09f,.58f));
                        float depth=span*Range(.37f,.89f);
                        float rise=span*Range(.32f,.84f);
                        p.y=.001f*coast.Bed(x,y);
                        if(p.y+rise<ValleyFall.Water-.51f)continue;
                        float heading=strike+Range(-.78f,.71f);
                        // Slab has an open buried ring. A centre height is
                        // insufficient when the far edge overhangs a cut.
                        var axis=Radial(heading);
                        var a=axis*(1.15f*span);
                        var b=Vector3.Cross(axis,Vector3.up)*(1.15f*depth);
                        float low=Mathf.Min(Mathf.Min(Bed(p-a),Bed(p+a)),Mathf.Min(Bed(p-b),Bed(p+b)));
                        float seat=Mathf.Min(p.y-.36f*rise,low+.08f*rise);
                        bool omit=seat+1.27f*rise<p.y || seat+1.27f*rise<=ValleyFall.Water;
                        if(!float.IsFinite(seat))seat=p.y;
                        Slab(new Vector3(p.x,seat,p.z),span,rise,depth,heading,
                            fan>.55f ? 0xad9272U : Granite(random.Next(6)),j<2 ? 8 : 6,tidal:true,omit:omit);
                    }
                }
                float Bed(Vector3 q)
                {
                    int east=RidgeLayout.OriginX+Mathf.RoundToInt(1000*q.x);
                    int south=map.MainY-Mathf.RoundToInt(1000*q.z);
                    if(east<coast.Left || east>coast.Right || south<coast.Top || south>coast.Bottom)
                        return float.NegativeInfinity;
                    return .001f*coast.Bed(east,south);
                }
            }

            public void ErodedBeds(RidgeMap map,RidgeCoast coast,System.Action<ValleyMesh> inlandPage,
                Dictionary<(int,int),StrandTurn> turns)
            {
                const int step=RidgeMap.ReliefPitch;
                const float water=ValleyFall.Water;
                float Ground(Vector3 p)=>SurveyGrade(map,p);
                Vector3 Descent(Vector3 p,float distance)
                {
                    var across=Vector3.right*distance;
                    var along=Vector3.forward*distance;
                    return new Vector3(Ground(p-across)-Ground(p+across),0,
                        Ground(p-along)-Ground(p+along))/(2*distance);
                }
                float Soil(Vector3 p)=>Hollow(map.Dress(p.x<0 ? 0 : 1),p.x,p.z);
                float RockMass(Vector3 p)
                {
                    float fold=Mathf.PerlinNoise(17+.032f*p.x+.021f*p.z,52+.028f*p.z-.018f*p.x);
                    float fracture=Mathf.PerlinNoise(52+.11f*p.x-.042f*p.y,77+.083f*p.z);
                    return Smooth(.25f,.72f,.62f*fold+.24f*fracture+.14f*(1-Soil(p)));
                }

                // Choose resistant exposures on each watershed. A steep
                // face can rise many metres in a single survey cell. Seat
                // the mass once, never clamp corners to separate heights.
                var cells=new HashSet<(int,int)>();
                var sites=new Dictionary<(int,int),(Vector3 Point,float Score)>();
                var toes=new Dictionary<(int,int),(Vector3 Point,float Score)>();
                // Cliffs shed several ledges between the shore and the skyline.
                // Compete in the folded bed, independently of both the tidal
                // lip and the much wider spacing of isolated upland boulders.
                var walls=new Dictionary<(int,int,int),(Vector3 Point,float Rank)>();
                void Wall(Vector3 p,float gradient,uint joint)
                {
                    if(gradient<.73f || p.y<=water+1.25f)return;
                    var rock=map.Geology;
                    float s=p.x*rock.East+p.z*rock.North+rock.Along;
                    float t=p.x*rock.North-p.z*rock.East+rock.Across;
                    float fold=ShoreFold(s,t);
                    // Long cross-cutting ledges gather differently from
                    // steep ribs. Shear the competition basins with the
                    // local fold before ranking the surviving exposure.
                    float broken=RidgeGrove.StudyAt(p,2);
                    float flex=Mathf.Sin(.117f*s+.041f*t);
                    // Rank in a volume. Folding height into the two ground
                    // axes collapses a wall facing the fold into a single
                    // outlet. Keep the faults staggered across adjacent beds.
                    float lens=Mathf.Sin(.081f*t+.035f*s);
                    float rise=p.y-water+.27f*t-.085f*s+2.1f*fold+1.8f*lens;
                    int stratum=Mathf.FloorToInt(rise/(6.7f+.63f*broken));
                    float shear=(JointKey(stratum,map.Dress(0))&255)/255f-.5f;
                    var bed=(Mathf.FloorToInt((s+3.7f*fold+3.8f*broken*flex+7.3f*shear)/(11.7f-1.29f*broken)),
                             Mathf.FloorToInt((t+3.2f*flex-3.7f*broken*fold-5.2f*shear)/(10.8f+.83f*broken)),
                             stratum);
                    float crown=Smooth(.4f,6.4f,p.y-water);
                    float rank=Smooth(.7f,2.4f,gradient)+.28f*(joint&255)/255f+.15f*fold+
                        (.22f*fold+.81f*broken)*(crown-.5f);
                    if(!walls.TryGetValue(bed,out var other) || rank>other.Rank)walls[bed]=(p,rank);
                }
                void GroundCell(int x,int y)
                {
                    if(!cells.Add((x,y)))return;
                    x+=step/2; y+=step/2;
                    var p=new Vector3(x-RidgeLayout.OriginX,map.Grade(x,y),map.MainY-y)*.001f;
                    if(p.y<water-.45f)return;
                    float gradient=Descent(p,3.7f).magnitude;
                    Wall(p,gradient,JointKey(x,y));
                    float bend=Mathf.PerlinNoise(41+p.x*.031f,13+p.z*.043f);
                    // Gentle banks below the cliff threshold need their own
                    // broken toes. Compete once per small drainage pocket,
                    // across both axes and even on long, curved reaches.
                    if(p.y<=water+2.9f && gradient>.045f)
                    {
                        // Compete on actual bar relief. A high, dry stone
                        // far inland must not steal the adjacent wet return.
                        var bed=map.Geology;
                        float s=p.x*bed.East+p.z*bed.North+bed.Along;
                        float t=p.x*bed.North-p.z*bed.East+bed.Across;
                        float fold=ShoreFold(s,t);
                        float worn=RidgeGrove.StudyAt(p,2);
                        float cut=worn<0 ? .41f*worn : worn;
                        var bar=(Mathf.FloorToInt((s+3.9f*fold+4.1f*cut)/9.8f),
                                 Mathf.FloorToInt((t+4.3f*Mathf.Sin(.11f*s+.04f*t)-3.2f*cut)/10.7f));
                        float pinch=1-Smooth(.16f,1.83f,Mathf.Abs(p.y-water-.34f));
                        float hard=Mathf.Abs(2*Lithology(map,p)-1);
                        // A broad, weak shelf only keeps stone where a
                        // resistant layer intersects the scoured contour.
                        float erosion=Smooth(.09f,.71f,gradient);
                        float resistance=.61f*hard+.39f*(.5f+.5f*fold);
                        float rank=.33f*pinch+.28f*erosion+.39f*resistance;
                        if(!toes.TryGetValue(bar,out var former) || former.Score<rank)toes[bar]=(p,rank);
                    }
                    if(gradient<.22f)return;
                    var basin=(Mathf.FloorToInt((p.x+16.7f*Soil(p))*.051f),
                        Mathf.FloorToInt((p.z+14.4f*bend)*.057f));
                    float grain=(JointKey(x,y)&1023)/1023f;
                    float score=.23f*grain+.39f*RockMass(p)+.51f*Smooth(.19f,1.52f,gradient);
                    if(!sites.TryGetValue(basin,out var old) || old.Score<score)sites[basin]=(p,score);
                }
                foreach(var wall in map.CliffWalls)
                for(int y=wall.T-step;y<wall.B+step;y+=step)
                for(int x=wall.L-step;x<wall.R+step;x+=step)
                    GroundCell(x,y);
                // Follow the full curved valley side. Water and dry slope
                // use the same stone treatment even where the creek forks.
                foreach(var section in map.Tributaries)
                {
                    // A long north-running reach has two lateral banks,
                    // including its inside bends, not just two endpoints.
                    if(section.Group==RidgeMap.MainReach)
                    {
                        int low=map.MainY-(map.MainY-section.Low)/step*step;
                        for(int y=low;y<=section.High;y+=step)
                        for(int sign=-1;sign<=1;sign+=2)
                        {
                            if(map.TributaryWet(section.X+sign*step,y))continue;
                            for(int k=0;k<4;k++)
                                GroundCell(section.X+(sign<0 ? -k-1 : k)*step,y);
                        }
                    }
                    for(int side=-1;side<=1;side+=2)
                    {
                        int bank=side<0 ? section.Low : section.High;
                        int row=map.MainY-(map.MainY-bank+step-1)/step*step;
                        for(int i=-1;i<=4;i++)
                            GroundCell(section.X,row+i*step*side);
                    }
                }
                // The inland cliff list ends at the north and side seams.
                // Continue the same watershed search across every actual
                // coastal arm. Compete for projecting points along a whole
                // reach so chart segments do not each get their own tower.
                var plates=new ValleyMesh.InlandPages(inlandPage);
                var beds=new StrataField(map,this,plates,Ground,Descent);
                var points=new Dictionary<(int,int),(Vector3 Lip,Vector3 Face,float Score)>();
                void Headland(Vector3 a,Vector3 b)
                {
                    float length=(b-a).magnitude;
                    if(length<.1f)return;
                    var tangent=(b-a)/length;
                    var face=Vector3.Cross(tangent,Vector3.up);
                    int steps=Mathf.Max(1,Mathf.CeilToInt(length/7));
                    for(int i=0;i<steps;i++)
                    {
                        var p=Vector3.Lerp(a,b,(i+.5f)/steps);
                        p.y=RimGrade(map,coast,p.x,p.z)*.001f;
                        float last=0;
                        Vector3 backing=default;
                        for(float d=5;d<62;d*=1.83f)
                        {
                            var q=p-face*d;
                            int x=RidgeLayout.OriginX+Mathf.RoundToInt(q.x*1000);
                            int y=map.MainY-Mathf.RoundToInt(q.z*1000);
                            if(y>=coast.ShelfTop && Mathf.Abs(x-RidgeLayout.OriginX)<=coast.SideStart)break;
                            if(x<coast.Left+step || x>coast.Right-step || y<coast.Top+step ||
                                y>coast.Bottom-step || coast.Wet(x,y))break;
                            GroundCell(x-step/2,y-step/2);
                            // Reuse the dry landings already sampled from the
                            // contour. A cut vertex alone is never an anchor.
                            q.y=map.Grade(x,y)*.001f;
                            // Keep the dry toe at the first two bearings.
                            // Steep ground beyond it competes in Wall, too.
                            if(d<=5*GridPitch)backing=q;
                            last=d;
                        }
                        if(length>=2.5f && last>0)
                        {
                            float depth=Vector3.Dot(p-backing,face);
                            if(depth>0)
                            {
                                // Sound the bare lower wall independently of
                                // its crown. The first inland watershed probe
                                // can lie above a sharp turn in the cliff.
                                var foot=p-face*(2.81f+.84f*SurfFold(map,p));
                                foot.y=Ground(foot);
                                Wall(foot,Descent(foot,1.92f).magnitude,
                                    JointKey(Mathf.RoundToInt(1000*foot.x),Mathf.RoundToInt(1000*foot.z)));
                                beds.SeaCliff(p,face,length/steps,depth,backing.y-p.y);
                            }
                        }
                        float wear=ValleySea.Reef(p.x,p.z);
                        float split=Mathf.PerlinNoise(37+p.x*.069f,29+p.z*.082f);
                        float rise=Ground(p-face*9)-p.y;
                        float score=.43f*wear+.33f*split+.24f*Smooth(.1f,6,rise);
                        var basin=(Mathf.FloorToInt((p.x+12*split)/19),Mathf.FloorToInt((p.z+14*wear)/23));
                        if(!points.TryGetValue(basin,out var old) || old.Score<score) points[basin]=(p,face,score);
                    }
                }
                Vector3 Lip(int x,int y)=>new Vector3(x-RidgeLayout.OriginX,0,map.MainY-y)*.001f;
                foreach(var cut in coast.Cuts) Headland(Lip(cut.X,cut.Y),Lip(cut.EndX,cut.EndY));
                foreach(var edge in coast.Shores)
                {
                    var end=edge.At(edge.Length);
                    Headland(Lip(edge.X,edge.Y),Lip(end.X,end.Y));
                }
                // The two-metre survey is only a search lattice. Keep one
                // public seed maximum in each immediate neighbourhood, then
                // offset the sample inside its cell. The contour controls
                // erosion at that position, never the edges of the stone.
                int saltX=map.Dress(0),saltY=map.Dress(1);
                bool Summit(int x,int y,uint rank)
                {
                    for(int i=-step;i<=step;i+=step)
                    for(int j=-step;j<=step;j+=step)
                        if((i!=0 || j!=0) && JointKey(x+i,y+j)>=rank)return false;
                    return true;
                }
                int reach=map.LandMargin/step*step;
                int top=map.MainY-(map.MainY-map.ShelfTop)/step*step;
                System.Func<Vector3,float> sample=Ground;
                float looseRise=LooseBedRise(map.Scale);
                for(int y=top;y+step<=map.Bottom;y+=step)
                for(int x=RidgeLayout.OriginX-reach;x+step<=RidgeLayout.OriginX+reach;x+=step)
                {
                    uint rank=JointKey(x+saltX,y+saltY);
                    if(rank<0x99000000u || !Summit(x+saltX,y+saltY,rank) || cells.Contains((x,y)))continue;
                    if(!map.SurveyedDrainage(y+step) && x<RidgeLayout.OriginX+RidgeMap.ReliefShoe &&
                        x+step>RidgeLayout.OriginX-RidgeMap.ReliefShoe)continue;
                    uint shift=JointKey(y+saltX,x-saltY);
                    int east=x+1+((int)(shift&65535)*(step-1)>>16);
                    int south=y+1+((int)(shift>>16)*(step-1)>>16);
                    int h=map.Grade(east,south);
                    var p=new Vector3(east-RidgeLayout.OriginX,h,map.MainY-south)*.001f;
                    if(p.y<=water)continue;
                    int w=map.Grade(east-step,south),e=map.Grade(east+step,south);
                    int n=map.Grade(east,south-step),s=map.Grade(east,south+step);
                    var downhill=new Vector3(w-e,0,s-n)/(2f*step);
                    float grade=downhill.magnitude;
                    if(grade>.49f)continue;
                    float crown=Smooth(35,430,h-.25f*(w+e+n+s));
                    float bare=Mathf.Max(Smooth(.075f,.31f,grade),crown);
                    if(bare<=CapeSlate)continue;
                    float mineral=bare*SlateCover(RockMass(p),crown,Mathf.Clamp01(Soil(p)));
                    float exposure=Smooth(CapeSlate,.86f,mineral);
                    if(exposure<.07f)continue;
                    InlandBed(map,plates,sample,p,downhill,exposure,JointKey(east,south),looseRise);
                }
                foreach(var point in points.Values)
                {
                    float rock=Lithology(map,point.Lip);
                    if(point.Score<.32f+.22f*(1-rock))continue;
                    beds.Headland(point.Lip,point.Face,point.Score,rock);
                }
                foreach(var site in sites.Values)
                {
                    var p=site.Point;
                    if(site.Score<.55f || p.y<water-.29f)continue;
                    float strength=Smooth(.24f,.9f,.62f*RockMass(p)+.49f*site.Score-.18f*Soil(p));
                    beds.Shoulder(p,strength);
                }
                foreach(var bar in toes.Values)
                    if(bar.Score>.47f)beds.Strand(bar.Point,bar.Score);
                foreach(var wall in walls.Values)beds.Scarp(wall.Point);
                plates.Flush();
                foreach(var cut in coast.Cuts)
                {
                    var turn=turns[(cut.X,cut.Y)];
                    if(turn.bend<.39f || turn.radius<1.12f)continue;
                    var p=Lip(cut.X,cut.Y);
                    var arm=(Lip(cut.EndX,cut.EndY)-p).normalized;
                    beds.ShoreTurn(p,turn.axis,arm,turn.radius,turn.bend);
                }
                beds.Upland(RockMass);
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
