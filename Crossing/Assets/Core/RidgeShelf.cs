#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // Public survey metres to authoritative millimetres. No private home,
    // faction or machinery state participates in constructing this geometry.
    public sealed partial class RidgeMap
    {
        internal const int ShelfVariants=5;
        public const int ShelfNear=32000,ShelfFar=196000,ShelfEntry=109000,OldNorth=SouthY-MinY;
        public const int InnerGate=98000,OuterGate=183000,GateHalf=9000,ShelfRise=3250;
        public const int BayInner=59000,BayOuter=169000,BayWidth=44000,RingDiameter=35000,
            FoldedDiameter=26000, SpinalWidth=34000, Street=149000,StreetWidth=18000;
        public const int CivicWidth=65000,CivicDepth=18000,DepotWidth=26000,DepotDepth=16000,
            PlantWidth=32000,PlantDepth=24000;
        public int ShelfTop=>SouthY-NorthEnd;
        public int Top=>ShelfTop-RidgeCoast.Reach;
        public int Bottom=>MaxY;
        public int Height=>(Bottom-Top)/1000;
        public int Spine=>200000+(ShelfShape-3)*500;
        public (int X,int Y) SurveyPoint(int seat,int radialMm,int northMm)=>At(seat,radialMm,northMm);
        // Public industrial opportunities belong to physical homelands.
        // A detached plant, observations or later occupancy cannot move them.
        public const int CampusSites=4;
        public bool TryCampusForHome(int pad,int index,out (int X,int Y) point)=>
            Survey.access.TrySite(pad,index,out point);
        public (int X,int Y) CampusForHome(int pad,int index)
        {
            if((uint)index>=CampusSites)throw new ArgumentOutOfRangeException(nameof(index));
            if(!AcceptsHome(pad))throw new ArgumentOutOfRangeException(nameof(pad));
            return TryCampusForHome(pad,index,out var point) ? point :
                throw new InvalidOperationException("Missing physical campus site for this homeland.");
        }

        public bool SurveyedDrainage(int y)=>y>=ShelfTop && y<=MainY-DrainageStart;
        public int Grade(int x,int y)
        {
            // The head of the estuary has one bed shared by the sea and
            // river meshes.
            if(y==ShelfTop && NorthOutletHalf>0 && Math.Abs((long)x-OriginX)<=NorthOutletHalf) return Coast.Bed(x,y);
            if(y<=ShelfTop || OnReturn(x)) return Coast.Grade(x,y);
            return InlandGrade(x,y);
        }
        private bool OnReturn(int x)=>x<OriginX-LandMargin || x>OriginX+LandMargin;

        private static int ToWireDelta(float metres,string name)
        {
            if(float.IsNaN(metres) || float.IsInfinity(metres))
                throw new ArgumentOutOfRangeException(name);
            float scaled=metres*1000f;
            if(float.IsNaN(scaled) || float.IsInfinity(scaled))
                throw new OverflowException("Metric coordinate overflows wire millimetres.");
            double rounded=Math.Round(scaled);
            if(rounded<int.MinValue || rounded>int.MaxValue)
                throw new OverflowException("Metric coordinate overflows wire millimetres.");
            return (int)rounded;
        }

        public float Terrace(float x,float z)
        {
            int wireX=checked(OriginX+ToWireDelta(x,nameof(x)));
            int wireY=checked(MainY-ToWireDelta(z,nameof(z)));
            return ReliefSurface.TerraceSample(wireX,wireY)*.001f;
        }

        internal int InlandGrade(int x,int y)=>ReliefSurface.Sample(x,y);

        // The same continuous divide feeds inland runoff and the coast's
        // headland sampler. Coordinates, crest heights and cut depths are
        // millimetres. All variability comes from the public survey.
        private readonly struct RangeSurvey
        {
            private readonly int handed,entry,run,turn,phase,slant,span;
            private readonly int bend,reach,split,divide,estuary;
            private readonly int leeMouth,foreMouth,leeShelf,foreShelf;
            private readonly int lowPass,highPass,throat,spur;
            private readonly int amphitheatre,cirqueHead,hangingHead,rockBowl;

            internal RangeSurvey(RidgeMap map)
            {
                // The same valley controls the divides and the river search.
                // Distances in mm, fractions of the longitudinal run in ten-thousandths.
                bend=map.WildRange(981913,87000,318000);
                reach=map.WildRange(981914,-298000,177000);
                split=map.WildRange(981915,1700,4300);
                divide=map.WildRange(981916,split+2200,8600);
                estuary=map.WildRange(981917,-171000,206000);
                leeMouth=map.WildRange(981918,300,700);
                foreMouth=map.WildRange(981919,400,800);
                leeShelf=map.WildRange(981920,200,400);
                foreShelf=map.WildRange(981921,100,300);
                lowPass=map.WildRange(981922,1950,4940);
                highPass=map.WildRange(981923,lowPass+2090,9210);
                throat=map.WildRange(981924,79000,207000);
                spur=map.WildRange(981925,52000,161000);
                amphitheatre=map.WildRange(981926,200,500);
                cirqueHead=map.WildRange(981927,300,700);
                hangingHead=map.WildRange(981928,300,800);
                rockBowl=map.WildRange(981929,500,800);
                handed=BankSign(map.WildIndex(649951,2));
                entry=map.Station+DrainageStart;
                run=map.NorthEnd-entry;
                span=map.LandMargin;
                turn=map.WildRange(981910,-94000,97000);
                phase=map.WildRange(981911,-66000,61000);
                slant=map.WildRange(981912,-270,290);
            }

            // Follow the broad thalweg before the runoff solver fits the
            // tributaries. Do not expose a drainage grid in the landform.
            private int Axis(int north)
            {
                int t=(int)((long)(north-entry)*10000/run);
                if(t<=split)return Landform.Blend(0,bend,Landform.Ramp(t,0,split));
                if(t<=divide)return Landform.Blend(bend,reach,Landform.Ramp(t,split,divide));
                return Landform.Blend(reach,estuary,Landform.Ramp(t,divide,10000));
            }

            internal int ValleyEast(int north)=>handed*Axis(north);

            private static int Radius(int x,int z)=>(int)Math.Sqrt((long)x*x+(long)z*z);

            // An outward scarp with a receding backslope. This is a
            // section through a resistant bed, not a quantised elevation.
            private static int Scarp(int at,int front,int back,int height)
            {
                if(at<=-front || at>=back)return 0;
                return at<0 ? Landform.Blend(0,height,Landform.Ramp(at,-front,0))
                    : Landform.Blend(height,0,Landform.Ramp(at,0,back));
            }

            // Open the inner lip of each cirque toward its receiving
            // valley. The shoulder rises sharply on the far wall and
            // descends progressively toward a tongue of colluvium.
            private int Hollow(int east,int north,int centre,int head,int reach,int width,int depth)
            {
                int across=east-(int)((long)span*centre/1000);
                int tongue=Landform.Ramp(across,-reach*970,reach*680);
                int along=north-(int)((long)run*head/1000)+across/4+
                    Landform.Lobe(across+reach*400,reach*770,width*280);
                int section=Landform.Blend(width*700,width*1160,tongue);
                int slope=(int)((long)along*reach*1000/section);
                // A side pocket intersects the headwall along the same
                // fracture instead of drawing a closed elliptical contour.
                int upper=Radius(across,slope);
                int pocket=Radius(across-reach*240,slope+reach*570);
                int bowl=Landform.Blend(depth,0,Landform.Ramp(upper,reach*245,reach*1100));
                int niche=Landform.Lobe(pocket,reach*645,depth*3/5);
                int tail=Landform.Lobe(along,width*710,depth/2);
                int cut=Landform.Blend(tail,0,Landform.Ramp(across,-reach*860,0));
                return Math.Min(depth,bowl+niche+Landform.Blend(0,cut,Landform.Ramp(east,-48000,98000)));
            }

            internal int Elevation(int east,int north,int warp,int drift,int sweep,int tilt,
                int rib,int joint,int chip,int bedding,int basin,int swell,int mass)
            {
                int x=handed*east;
                int y=north-entry;
                int flow=Axis(north);
                int cross=x-flow+handed*(warp/2+sweep/2+rib/3)+tilt/3;
                int lateral=x+handed*(warp+sweep/2)+bedding/2;
                int along=y+drift+tilt/2+phase;
                int strike=along+(int)((long)lateral*slant/1000)+sweep/2;
                int fray=chip/2+joint/3+rib/4;
                int soil=1700+basin/10+tilt/44+joint/51;
                // Ice breached one divide and left an irregular chain of
                // shoulders on the other. Both open into the same trough.
                int head=along+sweep+bedding/2+joint;
                int bent=lateral+tilt+rib+swell/3;
                int hanging=Hollow(bent,head,amphitheatre,hangingHead,201,140,60100);
                int cirque=Hollow(-bent,head,rockBowl/2,cirqueHead,235,164,57600);
                int col=Hollow(-bent,head,rockBowl,highPass/10,155,124,42400);
                int cut=Landform.Ramp(hanging+cirque+col,0,59200);
                int bedrock=Landform.Blend(mass,mass/7,cut);

                // An oblique cap continues below the broken summits. Its
                // lower member crops out at the bends of each glacial spur.
                int escarpment=Landform.Ramp(-cross+tilt,-150000,176000);
                int seam=bedrock+swell/6+bedding/5-rib+strike/85;
                int foot=Landform.Blend(0,6400+fray/2,Landform.Ramp(seam,6000,15600));
                int cap=Landform.Blend(0,7600+fray,Landform.Ramp(seam,28700,39300));
                int wall=Landform.Blend(bedrock,bedrock*3/4+foot+cap,escarpment);

                // The fault is undercut above the floodplain and deeply
                // weathered at two passes. Keep the inner apron low and
                // drift-covered where moraines have run into the valley.
                int rim=Landform.Blend(221000,347000,escarpment)+swell+basin*2;
                int flank=Math.Abs(cross)-rim;
                int level=Landform.Ramp(swell+basin-sweep/3,-33900,31200);
                int breakline=strike+x/4+turn+joint;
                int pass=Landform.Lobe(breakline-(int)((long)run*lowPass/10000),throat,34000)
                    +Landform.Lobe(breakline-(int)((long)run*highPass/10000),spur,26900);
                int rise=Math.Max(0,21300+swell/6+bedding/5+level*2-pass);
                int buttress=Scarp(flank-36000+rib,109000,236000,rise);
                int ice=Landform.Blend(0,buttress,4096-Math.Max(cut,Landform.Ramp(mass,7900,42600)));
                int fan=Landform.Lobe(flank+73000+rib,73600,3800+basin/3);
                int meadow=Landform.Blend(800,11600+basin/3,level);
                int terrace=Landform.Blend(meadow,5000+level,Landform.Ramp(wall,0,26900));
                int valley=Landform.Ramp(Math.Abs(cross)+swell/3+rib,29000,169000);
                int country=Landform.Blend(level/3,terrace+wall+ice+fan,valley);
                int estuary=Landform.Ramp(north+swell/2+basin,-39000,127000);
                int cape=Landform.Ramp(Math.Abs(east)+tilt,264000,531000);
                return Math.Max(280,soil+Landform.Blend(0,country,Math.Max(cape,estuary)));
            }
            // One drownable landform crosses the watershed and its off-chart
            // shoals. Distances here are millimetres, positive on dry land.
            // Bend along strike before cutting so the two shores of a cove
            // share their curvature. Never repeat a profile along a grid row.
            internal int Shore(int x,int depth,int bank,int folds,int cross,int shelf,int joint,
                int original,int backbone,ref int exposure,ref int inlandRock)
            {
                bool lee=handed*x<0;
                int radial=Math.Abs(x);
                int width=span*(lee ? leeShelf : foreShelf)/1000+Landform.Blend(26000,-43000,backbone);
                int hinge=span*(lee ? leeMouth : foreMouth)/1000+turn/2+Landform.Blend(-119000,107000,backbone);
                int rake=(lee ? -440 : 580)+slant+Landform.Blend(-330,520,backbone);
                int tide=depth-folds/5-shelf/3-joint;
                int lean=(int)((long)tide*rake/1000)+folds/3+cross/3;
                int u=radial+cross/2+shelf+joint+lean;
                int fault=u-hinge;
                int rock=Landform.Ramp(original,6500,51000);
                int bend=Scarp(fault,width,width*3/4,57000);
                int trench=fault+bend+phase/3;
                // A broad drowned cirque and its cross valley form a single
                // bay. Its second arm rakes away behind the projecting point.
                // The sill survives only where the inland ridge remains high.
                int open=Landform.Ramp(tide,-238000,15000);
                int head=Landform.Blend(width*7/20,width,open);
                int reach=(lee ? 247000 : 221000)+phase/2+Landform.Blend(25000,-48500,backbone);
                int rim=-tide-reach+Landform.Blend(0,70000,rock);
                int branch=radial-hinge-lean/2+(lee ? -width : width)*2/3+cross/3;
                int furrow=Math.Max(Math.Abs(branch)-head/3,
                    -tide-reach*3/4-cross/3+shelf/3);
                int basin=Math.Max(Math.Abs(trench)-head,rim);
                int low=Math.Min(basin,furrow);
                // The adjacent rock belt projects beyond the beach and
                // splits near its tip. A smaller remnant reappears offshore.
                int rib=fault+(lee ? -1 : 1)*width*4/5-tide/3;
                int worn=Scarp(rib,width/2,width*2/3,97000);
                int inland=Landform.Ramp(-tide,51000,181000);
                int toe=Landform.Blend(0,86000,rock);
                int mainland=bank*2/3-tide/3+cross/3+folds/4-44300+worn/2;
                mainland+=Landform.Blend(toe/2,0,inland);
                int beach=Math.Min(mainland,low);
                int neck=Landform.Blend(31000,107000,Landform.Ramp(-tide,-64000,201000))+folds/6+shelf/3;
                rib+=folds/5+cross/3+joint;
                int point=Math.Min(neck-Math.Abs(rib),99000-tide+cross/3);
                int slot=Radius(rib-34000,tide-5000)-42400;
                point=Math.Min(point,slot);
                // The broken flank stands off the primary cape, separating
                // a tight sheltered passage from the larger mouth.
                int axis=trench-(lee ? 1 : -1)*width/4+lean/3;
                // Low glacial cuts can drown the smaller remnants entirely.
                // Where a harder bed resurfaces, the same toe continues
                // out to the islet, with the leeward flank eroded first.
                int lift=(backbone+rock+Landform.Ramp(folds+shelf,-83000,71000))/3;
                int stack=Landform.Blend(-12500,71300,lift);
                int remnant=stack-Radius(axis*2/3,tide+64000+phase/2+axis/4);
                int calved=Landform.Blend(-26000,40900,lift);
                int islet=calved-Radius(axis+width/3,tide+19000-joint);
                int ledges=Math.Max(point,Math.Max(remnant,islet));
                int face=Landform.Ramp(ledges-beach,-9000,28000);
                exposure=Math.Max(exposure,face);
                inlandRock=Math.Max(inlandRock,Landform.Blend(rock,3750,face));
                return Math.Max(beach,ledges);
            }
        }
    }
}
