#nullable enable
using System;
using System.Threading;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        public RidgeMarine Marine=>Scale.Marine;
        private RidgeCoast? coast;
        // The first terrain assembly creates this once. Physical and reported
        // maps share public contours, never a list of occupied berths.
        public RidgeCoast Coast=>Volatile.Read(ref Survey.coast) ??
            PublishGeometry(ref Survey.coast,new RidgeCoast(Survey,WildRange));
    }

    // One public turning disc covers every ship and faction. Preserve
    // surveyed clearances until a resolved sweep exceeds the original
    // allowance. Only that excess shifts stops away from the bank.
    public readonly struct RidgeMarine
    {
        internal readonly int Extra, HalfBeam, HalfLength;
        public int HullRadius=>RidgeCoast.HullRadius+Extra;
        public int Separation=>RidgeFleet.Separation+2*Extra;
        private readonly int draftExtra;
        public int StandOff=>RidgeCoast.StandOff+draftExtra;
        public int FerryDistance=>StandOff+(RidgeCoast.FerryDistance-RidgeCoast.StandOff);
        public int LandingHalf=>Math.Max(RidgeCoast.SlipHalf,HalfBeam);
        public int LandingDepth=>FerryDistance+HalfLength;
        internal RidgeMarine(int radius,int halfBeam,int halfLength)
        {
            Extra=Math.Max(0,radius-RidgeCoast.HullRadius);
            // Sounding uses a square. At a diagonal the same draft
            // therefore needs sqrt(2) times the horizontal setback.
            draftExtra=Math.Max(Extra,radius+(int)Math.Ceiling(Math.Sqrt(2)*RidgeCoast.DraftSetback)
                -RidgeCoast.StandOff);
            HalfBeam=halfBeam;
            HalfLength=halfLength;
        }
    }

    // A repeated resize always starts from the native lip and service
    // sockets. Worker clearance and turning distance stay in world units.
    public readonly struct RidgePier
    {
        public readonly int DockHalf,SlipHalf,DryLength,WetLength;
        public int Offset=>(WetLength-DryLength)/2;
        public int ServiceDistance=>DryLength+(RidgeCoast.ServiceDistance-RidgeCoast.DryLength);
        public int BerthDistance { get; }
        public int ExitDistance { get; }

        public RidgePier(RidgeSize size) : this(size,RidgeScale.Default.Marine) { }
        private RidgePier(RidgeSize size,RidgeMarine marine)
        {
            if(size.Kind!=Hull.Dock) throw new ArgumentException(nameof(size));
            DockHalf=size.HalfX;
            SlipHalf=(int)Math.Round((double)RidgeCoast.SlipHalf*size.Width/size.SourceWidth);
            DryLength=(int)Math.Round((double)RidgeCoast.DryLength*size.Depth/size.SourceDepth);
            WetLength=2*size.HalfY-DryLength;
            // A long pier can already accommodate a larger turn. Keep its
            // sockets and move only stops short of the required clearance.
            BerthDistance=marine.StandOff==RidgeCoast.StandOff ? WetLength/2 :
                Math.Max(WetLength/2,marine.StandOff+(RidgeCoast.BerthDistance-RidgeCoast.StandOff));
            ExitDistance=WetLength+Math.Max(RidgeCoast.ExitDistance-RidgeCoast.WetLength,marine.HullRadius+2);
        }

        public static RidgePier For(RidgeScaleSnapshot? scale=null)
        {
            scale??=RidgeScale.Default;
            return new RidgePier(scale.Site(Hull.Dock),scale.Marine);
        }
    }

    // Only actual survey edges and cuts contribute identifiers. Islands can
    // have gaps in their numbering and may have no straight shore at all.
    internal readonly struct CoastRegionId
    {
        private readonly int ordinal;
        private CoastRegionId(int region)
        {
            if(region<0 || region==int.MaxValue) throw new ArgumentOutOfRangeException(nameof(region));
            ordinal=region+1;
        }
        internal int Index => ordinal!=0 ? ordinal-1 : throw new InvalidOperationException("Missing coast region.");

        internal static CoastRegionId[] Survey(ReadOnlySpan<ShoreEdge> edges,ReadOnlySpan<ShoreCut> cuts)
        {
            var regions=new SortedSet<int>();
            foreach(var edge in edges) regions.Add(edge.Region);
            foreach(var cut in cuts) regions.Add(cut.Region);
            var ids=new CoastRegionId[regions.Count];
            int index=0;
            foreach(int region in regions) ids[index++]=new CoastRegionId(region);
            return ids;
        }
    }

    // Absolute millimetres. The outward bank direction is the local +Z of a
    // dock. Starboard becomes world (+X,0,0) when facing due north.
    public readonly struct ShoreSite
    {
        // DX/DY are integer direction ratios. Never multiply them by a
        // distance. Normal is the unit vector perpendicular to the bank.
        // The installed axis locates the berth, service stand and launch.
        public readonly int X,Y,DX,DY,Region,Heading;
        private readonly RidgeScaleSnapshot? scale;
        public RidgeScaleSnapshot Scale => scale ?? RidgeScale.Default;
        private readonly double east,south;
        internal ShoreSite(int x,int y,int dx,int dy,int region,int? heading=null,
            RidgeScaleSnapshot? scale=null)
        {
            this.scale=scale;
            X=x; Y=y; DX=dx; DY=dy; Region=region;
            Heading=heading ?? RidgeConvoy.Bearing(dx,dy);
            if(heading.HasValue)
            {
                ref readonly var axis=ref RidgeHeading.At(Heading);
                east=axis.SiteSin;
                south=-axis.SiteCos;
            }
            else (east,south)=Unit(dx,dy);
        }
        internal static (double X,double Y) Unit(int dx,int dy)
        {
            double length=Math.Sqrt((long)dx*dx+(long)dy*dy);
            return (dx/length,dy/length);
        }
        public (double X,double Y) Normal=>Unit(DX,DY);
        internal RidgeSite Strip(int from,int to,int half)
        {
            var p=At((from+to)/2);
            return new RidgeSite(0,0,Hull.Dock,p.X,p.Y,half,(to-from+1)/2,Heading,Scale);
        }
        public (int X,int Y) At(int forward,int lateral=0)=>
            (X+(int)Math.Round(east*forward-south*lateral),
             Y+(int)Math.Round(south*forward+east*lateral));
        public double Along(double x,double y)=>(x-X)*east+(y-Y)*south;
        public double Across(double x,double y)=>(y-Y)*east-(x-X)*south;
        public RidgePier Pier=>RidgePier.For(Scale);
        public (int X,int Y) Service=>At(-Pier.ServiceDistance);
        public (int X,int Y) Berth=>At(Pier.BerthDistance);
        public (int X,int Y) Exit=>At(Pier.ExitDistance);
        public RidgeMarine Marine=>Scale.Marine;
        public (int X,int Y) LandingBerth=>At(Marine.FerryDistance);
        public int Step=>RidgeGangway.StepFor(Scale);
        public (int X,int Y) Landing=>At(-Step);
        public (int L,int T,int R,int B) Bounds(int from,int to,int half)
        {
            var a=At(from,-half);
            var b=At(to,half);
            if(Heading%RidgeHeading.QuarterTurn!=0)
            {
                var c=At(from,half);
                var d=At(to,-half);
                return (Math.Min(Math.Min(a.X,b.X),Math.Min(c.X,d.X)),Math.Min(Math.Min(a.Y,b.Y),Math.Min(c.Y,d.Y)),
                    Math.Max(Math.Max(a.X,b.X),Math.Max(c.X,d.X)),Math.Max(Math.Max(a.Y,b.Y),Math.Max(c.Y,d.Y)));
            }
            return (Math.Min(a.X,b.X),Math.Min(a.Y,b.Y),Math.Max(a.X,b.X),Math.Max(a.Y,b.Y));
        }
        public (int L,int T,int R,int B) DockBounds=>
            Bounds(-Pier.DryLength,Pier.WetLength,Pier.DockHalf);
    }

    // Complete intervals, including the ends. Cut them by the proposed
    // footprint, dry work face and wet departure, never by a list of slots.
    public readonly struct ShoreEdge
    {
        public readonly int X,Y,DX,DY,Length,Region;
        private readonly RidgeScaleSnapshot? scale;
        internal ShoreEdge(int x,int y,int dx,int dy,int length,int region,
            RidgeScaleSnapshot? scale=null)
        {
            X=x; Y=y; DX=dx; DY=dy; Length=length; Region=region;
            this.scale=scale;
        }
        public ShoreSite At(int along)
        {
            if((uint)along>Length) throw new ArgumentOutOfRangeException(nameof(along));
            return new ShoreSite(X-DY*along,Y+DX*along,DX,DY,Region,scale:scale);
        }
    }

    public sealed partial class RidgeCoast
    {
        // Both water meshes, their bed and the coastal chart meet on these
        // two exact survey columns. Independent of the lower bridge and wake.
        internal int MouthShoulder=>relief.NorthOutletHalf+2*RidgeMap.ReliefPitch;
        public const int Water=-4000, BankHeight=Water+750;
        public const int Apron=100000, Slope=65000, Basin=248000;
        // The physical shelf and return banks keep their authored extent.
        // Expose enough open water beyond them for a complete turning
        // disc to clear both a cape and the playable limit simultaneously.
        internal const int ShelfReach=Apron+Basin, FlankReach=600000;
        private const int SoundingMargin=SoundingRange+2*RidgeMap.StationStep;
        // A hull needs clearance on both sides. Choose the first whole
        // survey step beyond tangency, which is still a blocked sweep.
        private const int TransitGap=(2*StandOff/RidgeMap.StationStep+1)*RidgeMap.StationStep;
        internal const int Offing=TransitGap-SoundingMargin;
        public const int Reach=ShelfReach+Offing, ReturnWidth=FlankReach+Offing;
        public const int SeamCount=4, ShoalCount=6;
        public const int DockHalf=12000, DryLength=9000, WetLength=21000, ServiceDistance=11000;
        public const int BerthDistance=WetLength/2, ExitDistance=32000, SlipHalf=5500;
        public const int HullLength=17000, HullBeam=7500, Draft=900;
        internal const int DraftSetback=(Draft*2+2)/3;
        // Half-diagonal 9.29 m, with 0.21 m of turning room. Another 0.70 m
        // keeps a turning stern off the submerged lip. A ship can reverse
        // from a 10.5 m berth before turning in open water.
        public const int HullRadius=9500, StandOff=HullRadius+700;
        // A three-metre ramp reaches dry ground 1.25 m past the lip. The
        // first crew centre stands 15 cm inland of its tip.
        public const int FerryDistance=10250, StepDistance=1400;
        public int Left { get; }
        public int Right { get; }
        public int Top { get; }
        public int ShelfTop { get; }
        public int Bottom { get; }
        public int SideStart { get; }
        public int SideEnd=>SideStart+SideRun;
        public int BaseY => ShelfTop-Apron;

        private readonly (int L,int T,int R,int B)[] land,wet,rocks,sailing;
        private readonly int firstIsland;
        private readonly Dictionary<int,int> islandRows;
        private readonly RidgeMap relief;
        private readonly int[] components;
        // Survey and resolved turning clearance own this immutable prefix.
        // Moving exclusions and seat-specific docks stay outside the index.
        private readonly Battlefield.WallIndex? sailingIndex;
        private readonly ShoreEdge[] shores;
        private readonly CoastRegionId[] shoreRegions;
        internal ReadOnlySpan<CoastRegionId> Regions=>shoreRegions;
        // Owned by the published survey. Only cell membership is quantized.
        internal RidgeTileRanges LandIndex { get; }
        internal RidgeTileRanges WaterIndex { get; }
        private readonly RidgeScaleSnapshot scale;
        internal RidgePier Pier { get; }
        internal RidgeMarine Marine { get; }
        // Candidate search only. The full deck, bearing, draft and exit
        // checks remain authoritative at every point on a short frontage.
        public int DockFrontHalf=>Math.Min(Pier.DockHalf,Marine.LandingHalf);
        public ReadOnlySpan<ShoreEdge> Shores=>shores;
        public ReadOnlySpan<(int L,int T,int R,int B)> Land=>land;
        public ReadOnlySpan<(int L,int T,int R,int B)> WaterBoxes=>wet;
        public ReadOnlySpan<(int L,int T,int R,int B)> Islands=>land.AsSpan(firstIsland,components.Length);
        public ReadOnlySpan<(int L,int T,int R,int B)> Rocks=>rocks;
        // Public geology only. Stocks, knowledge and reservations belong to
        // the match. Each pair is ordered west, east irrespective of faction.
        public ReadOnlySpan<(int X,int Y)> Seams=>relief.SurveySeams;
        public ReadOnlySpan<(int X,int Y)> Shoals=>relief.SurveyShoals;

        internal RidgeCoast(RidgeMap map,Func<int,int,int,int> draw)
        {
            relief=map;
            islandRows=new Dictionary<int,int>();
            scale=map.Scale;
            Pier=RidgePier.For(scale);
            Marine=map.Marine;
            Left=OriginX-map.Margin; Right=OriginX+map.Margin;
            Top=map.Top; ShelfTop=map.ShelfTop;
            Bottom=map.Bottom;
            SideStart=map.LandMargin;
            var boxes=new List<(int L,int T,int R,int B)>();
            var edges=new List<ShoreEdge>();
            var stone=new List<(int,int,int,int)>();
            // Bedding ties have a shared address with the render survey.
            // The other stations follow the actual exposed divide. Long
            // sections at different elevations break on different joints.
            var heights=map.ReliefSurface.Headland;
            int bedWest=heights(-SideStart*3/4,map.NorthEnd/3);
            int bedEast=heights(SideStart*2/3,map.NorthEnd*2/3);
            int fracture=1+(bedWest/2900+bedEast/1800)%48;
            int Roll(int lane,int min,int max)=>
                draw(640+lane+(lane<4000 ? 0 : fracture*32000000),min,max);

            // The land and sea use the same surveyed shoreline chords.
            var contours=new List<ShoreCut>();
            spurs=new Spur[RidgeMap.Banks];
            northern=new Shoulder(OriginX-SideStart,OriginX+SideStart);
            western=new Shoulder(ShelfTop,Bottom);
            eastern=new Shoulder(ShelfTop,Bottom);
            int wind=Roll(7,0,100)/100;
            // Sample the same longshore current at the
            // river, the two outer capes and the island bars. None of these
            // choices depend on where a player or a dock will be placed.
            int RidgeRoot(int sign)
            {
                // The leading edge of an oblique bed can meet the sea on
                // either side of a drowned valley, or end below the tide.
                int rise=0;
                for(int i=1;i<=5;i++)
                    rise+=BedStrength(sign*(52000+i*42000),map.NorthEnd+i*31000);
                return rise/5;
            }
            int westRoot=RidgeRoot(-1),eastRoot=RidgeRoot(1);
            int shelter=westRoot>=eastRoot ? 0 : 1;
            int summit=Math.Max(westRoot,eastRoot);
            // Keep the boundary of the sea at full sounding. Tidal cuts and
            // island cuts can now occupy the same northing at different
            // longitudes. They no longer divide the chart into two bands.
            const int openSea=ShelfReach-SoundingMargin;
            const int beach=7*RidgeMap.ReliefPitch;
            const int openFlank=FlankReach-SoundingMargin;
            int Along(int bank,int u)
            {
                // A smooth shift of the same strike beneath the mainland
                // and its drowned continuations. Strictly increasing.
                int warp=Roll(4211+bank,-3100,3100);
                int slip=(int)((long)warp*u*(10000-u)/100000000);
                return (int)((long)map.WatershedMargin*(u+slip)/10000);
            }

            // The tide flares asymmetrically below the inland river.
            // Both banks meet the same surveyed outlet at the toe.
            void Mouth(int bank,int radius,int lip)
            {
                int sign=bank==0 ? -1 : 1;
                int rim=OriginX+sign*radius;
                // A sealed sill has one vertex at the end of both cuts.
                // Independent toes there leave a vertical wet sliver inside
                // the opposite land parcel along the shared centre line.
                int toe=ShelfTop-Roll(144770+(map.NorthOutletHalf==0 ? 0 : bank),5200,9600);
                int length=toe-lip,gap=radius-map.NorthOutletHalf;
                int x=rim,y=lip;
                void Bend(int next,int at)
                {
                    int u=OriginX+sign*(map.NorthOutletHalf+next),v=lip+at;
                    int inner=sign<0 ? Math.Min(x,u) : Math.Max(x,u);
                    if(inner!=rim) boxes.Add((Math.Min(inner,rim),y,Math.Max(inner,rim),v));
                    contours.Add(sign<0 ? new ShoreCut(x,y,u,v,bank) : new ShoreCut(u,v,x,y,bank));
                    x=u; y=v;
                }
                // One intervening rock shoulder and the back of a drowned
                // tributary form the mouth. A wave-cut bank retreats early,
                // the lee carries a longer spit. Separate longitudinal draws
                // prevent a zip of aligned corners across the two banks.
                bool lee=bank==shelter;
                int key=144700+bank*32;
                int elbow=lee ? Roll(key,2100,3800) : Roll(key,4500,6300);
                int spit=Roll(key+1,1800,3600);
                int pocket=spit+Roll(key+2,1800,3200);
                int turn=elbow+Roll(key+3,1100,2300);
                void End(int u,int v)=>Bend(gap*u/10000,length*v/10000);
                End(Roll(key+4,7400,9300),elbow*Roll(key+5,2400,5200)/10000);
                End(spit+Roll(key+6,500,2000),elbow*Roll(key+7,6800,8600)/10000);
                End(spit,elbow);
                End(pocket,turn);
                End(pocket-Roll(key+8,500,1200),turn+(10000-turn)*Roll(key+9,1700,3500)/10000);
                End(Roll(key+10,700,1900),turn+(10000-turn)*Roll(key+11,6300,8800)/10000);
                Bend(0,length);
                boxes.Add((Math.Min(x,rim),toe,Math.Max(x,rim),ShelfTop));
            }

            // A monotone sweep in the chart axis keeps every tide cut
            // disjoint. Short erosion facets break a longer tilted arc.
            // Emit these as actual shoreline cells shared by land and sea.
            void Strand(int stream,List<(int Along,int Rise)> line,Action<int,int,int,int,int> emit,int maxDepth=openSea,int maxSide=openFlank)
            {
                var path=new List<(int Along,int Rise)> { line[0] };
                for(int index=1;index<line.Count;index++)
                {
                    var (a,h)=line[index-1];
                    var (b,k)=line[index];
                    int run=b-a,climb=k-h;
                    // Equal macro depths still erode across a long beach.
                    int count=Math.Clamp((run+Math.Abs(climb)+6500)/13200,1,22);
                    int key=stream+index*80;
                    int bow=Roll(key,-3500,3500);
                    // A drowned side valley or an interlocking spur breaks
                    // the long new arms. Its two flanks are seldom equal.
                    // Vary the strike over the whole available embayment.
                    // Leave the shared corner tie unmodified.
                    bool north=h<0;
                    int shift=Roll(key+54,2600,7400);
                    // An oblique cape can carry hundreds of metres of
                    // shore through a few chart rows. Measure the weathered
                    // frontage on the actual chord, not its row projection.
                    int chord=(int)Math.Sqrt((long)run*run+(long)climb*climb);
                    int reach=Math.Min(Roll(key+56,12400,49300),Math.Max(0,chord-9700)/3);
                    int slip=Roll(key+55,0,100)==0 ? -reach : reach;
                    if(north)
                    {
                        int room=slip<0 ? Math.Min(h,k)-ShelfTop+maxDepth : ShelfTop-beach-Math.Max(h,k);
                        slip=Math.Sign(slip)*Math.Min(reach,room*3/4);
                    }
                    int earlier=a,last=h;
                    for(int step=1;step<count;step++)
                    {
                        int fraction=(10000*step+Roll(key+step,-2200,2200))/count;
                        long bell=(long)fraction*(10000-fraction);
                        int t=fraction+(int)(bow*bell/100000000);
                        int u=(int)((long)t*t*(30000-2*t)/100000000);
                        int x=a+(int)((long)run*fraction/10000);
                        int y=h+(int)((long)climb*(3*u+t)/40000);
                        int flank=fraction<shift ? fraction*10000/shift : (10000-fraction)*10000/(10000-shift);
                        int width=(int)((long)flank*flank*(30000-2*flank)/100000000);
                        y+=(int)((long)slip*width/10000);
                        int scale=Math.Min(4800,(Math.Abs(climb)+reach)/7);
                        y+=Roll(key+30+step,-scale,scale);
                        if(north)
                        {
                            // Reuse the relief columns on the long arcs.
                            // Adding an arbitrary sea column extends all
                            // the way through the water mesh.
                            const int pitch=RidgeMap.ReliefPitch;
                            int column=(x+pitch/2)/pitch*pitch;
                            if(column>earlier && column<b)x=column;
                            y=Math.Clamp(y,ShelfTop-maxDepth,ShelfTop-beach);
                        }
                        else y=Math.Clamp(y,SideStart+7200,SideStart+maxSide);
                        // Horizontal facets belong to an actual beach.
                        if(x<=earlier || y==last || y==k) continue;
                        path.Add((x,y));
                        earlier=x; last=y;
                    }
                    path.Add((b,k));
                }
                // Sweep an asymmetric sequence of exposed beds in true
                // along-shore distance. A broken nose stands out to sea
                // before the ramp returns to a sheltered gravel runout.
                // Sample the front *before* publishing the wet/dry chart,
                // so the same face carries a ramp, a keel and the rock.
                bool top=path[0].Rise<0;
                int outward=top ? -1 : 1;
                int limit=top ? ShelfTop-maxDepth : SideStart+maxSide;
                int keyRock=3000000+stream*100;
                int begin=0,tip=0,heel=0,next=0,thrust=0,lip=0;
                int Platform(int s)
                {
                    while(s>=next)
                    {
                        begin=next;
                        // One broken outcrop can occupy the length of several
                        // worn tooth beds. Vary both the wash and wall angles.
                        int ramp=Roll(keyRock++,8100,48700);
                        int scarp=Roll(keyRock++,2900,11800);
                        bool lee=Roll(keyRock++,0,100)==0;
                        tip=begin+(lee ? ramp : scarp);
                        lip=tip+Roll(keyRock++,1700,6200);
                        heel=lip+(lee ? scarp : ramp);
                        next=heel+Roll(keyRock++,2400,32600);
                        thrust=Roll(keyRock++,1800,Math.Min(15400,2700+(ramp+scarp)/3));
                    }
                    if(s>=heel)return 0;
                    if(s<tip)return Blend(0,thrust,RollOver(s,begin,tip));
                    if(s<=lip)return Blend(thrust,thrust*4/5,RollOver(s,tip,lip));
                    return Blend(thrust*4/5,0,RollOver(s,lip,heel));
                }
                int distance=0,previousDepth=0;
                var front=path[0];
                void Erode(int a,int p,int b,int q,bool last,bool tie)
                {
                    const int pitch=RidgeMap.ReliefPitch;
                    int run=b-a,climb=q-p;
                    int span=(int)Math.Sqrt((long)run*run+(long)climb*climb);
                    int offset=0;
                    void Station(int x)
                    {
                        int at=(int)((long)span*(x-a)/run);
                        int baseY=p+(int)((long)climb*(x-a)/run);
                        int rise=baseY;
                        int projection=Platform(distance+at);
                        if(!tie && !(last && x==b) && projection>0)
                        {
                            int add=Math.Min(projection*2,(int)((long)projection*span/run));
                            int y=baseY+outward*add;
                            // Reuse the chart half-pitch rows. Each new row
                            // crosses the water mesh even far from the bed.
                            const int grain=pitch/2;
                            y=(y+outward*(grain/2))/grain*grain;
                            int cap=Math.Max(0,outward*(limit-baseY));
                            rise+=outward*Math.Clamp(outward*(y-baseY),0,cap);
                            if(rise==front.Rise && rise!=baseY)
                                rise-=outward*Math.Min(grain,Math.Abs(rise-baseY));
                        }
                        int depth=outward*(rise-baseY);
                        if(x!=b && depth==0 && previousDepth==0)return;
                        int apron=(int)((long)(depth+previousDepth)*run/(2*span));
                        emit(front.Along,front.Rise,x,rise,apron);
                        front=(x,rise);
                        previousDepth=depth;
                    }
                    // Add only the major course breaks on the existing
                    // terrain columns. Retain the original station ties.
                    while(!tie && offset<span)
                    {
                        Platform(distance+offset);
                        int edge=tip>distance+offset ? tip : heel>distance+offset ? heel : next;
                        offset=edge-distance;
                        if(offset>=span)break;
                        int x=a+(int)((long)run*offset/span);
                        x=(x+(x<0 ? -pitch/2 : pitch/2))/pitch*pitch;
                        if(x-front.Along>=pitch && b-x>=pitch)
                            Station(x);
                    }
                    Station(b);
                    distance+=span;
                }

                // Remove saw teeth where unequal station spacings meet.
                // Blend only the cross-shore offset, leaving the ordered
                // survey, the endpoint ties and the relief columns intact.
                var prev=path[0];
                for(int i=1;i<path.Count;i++)
                {
                    var (at,h)=path[i];
                    bool beddingTie=i==1 && prev.Rise==SideStart;
                    if(i+1<path.Count && !beddingTie)
                    {
                        var (a,p)=path[i-1];
                        var (b,q)=path[i+1];
                        int chord=p+(int)((long)(q-p)*(at-a)/(b-a));
                        h+=(chord-h)*2/5;
                        // One new off-grid row crosses the entire chart.
                        // Use the same half-pitch stations on longer arcs.
                        const int half=RidgeMap.ReliefPitch/2;
                        int station=(h+(h<0 ? -half/2 : half/2))/half*half;
                        if(station!=prev.Rise && station!=q)h=station;
                    }
                    Erode(prev.Along,prev.Rise,at,h,i+1==path.Count,beddingTie);
                    prev=(at,h);
                }
            }

            // Where resistant beds overlap they form one high shoulder
            // instead of dropping to the same shoreline between peaks.
            // Cut one oblique gully through the shoulder, then let Strand
            // erode the smaller facets. Both axes use fractions of 10000.
            List<(int U,int Height)> Divides(int key,int first,int last,int count)
            {
                var knots=new List<(int,int)>();
                int summit=Roll(key,1600,8200);
                int sign=summit<5000 ? 1 : -1;
                int limb=summit+sign*Roll(key+1,3100,5400);
                int back=Roll(key+2,1100,8700);
                int cut=summit+sign*Roll(key+3,700,2700);
                int incision=Roll(key+4,900,5900);
                int steps=12+count;
                // A blunt rock cap, followed by two independently tilted
                // flanks. Make the broad slopes continuous between samples.
                int Bed(int x,int lane,int centre,int top,int apron)
                {
                    int distance=Math.Max(0,Math.Abs(x-centre)-top);
                    int reach=Roll(lane+(x<centre ? 0 : 1),apron,2*apron);
                    int f=Math.Max(0,10000-distance*10000/reach);
                    return (int)((long)f*f*(30000-2*f)/100000000);
                }
                int crest=Roll(key+5,500,1380);
                int spur=Roll(key+6,3300,8500);
                int fault=Roll(key+7,800,1700);
                int bench=Roll(key+8,1800,4400);
                for(int i=1;i<=steps;i++)
                {
                    int u=i==steps ? 10000 : (i*10000+Roll(key+20+i,-1900,1900))/steps;
                    int rock=Bed(u,key+10,summit,crest,1600);
                    if(count>=2) rock=Math.Max(rock,spur*Bed(u,key+12,limb,440,1250)/10000);
                    if(count>=3) rock=Math.Max(rock,bench*Bed(u,key+14,back,530,1100)/10000);
                    rock-=incision*Bed(u,key+16,cut,100,fault)/10000;
                    int level=Roll(key+50+i,18000,130000)/100+Math.Max(0,rock)*85/100;
                    knots.Add((first+(last-first)*u/10000,level));
                }
                return knots;
            }

            // Project the same exposed beds along both coastlines. The
            // more nearly they follow a bank, the longer the barrier that
            // survives there. A cross-strike end can die back before the
            // estuary, while a long ridge screens the river on both banks.
            const int inlet=208000;
            int promontory=Math.Max(137000,Along(shelter,Blend(1200,3960,summit)));
            int leeward=Along(1-shelter,Roll(inlet+1,400,3450));
            int drift=(int)(10000*Math.Abs(map.Geology.East));
            int exposure=Roll(inlet+5,3400,10000);
            int sweep=RollOver((drift*exposure/10000+Roll(inlet+6,1200,9800))/2,1100,8000);
            int prow=Blend(promontory*2/3,-leeward,Blend(0,sweep,summit));
            int haven=Roll(inlet+2,67900,125000);
            int neck=haven+Roll(inlet+3,13400,25300);
            int brow=Roll(inlet+4,222000,284000);

            // Smooth coordinates in ten-thousandths. Heights and profile
            // stations stay in the integer millimetres of the survey.
            static int RollOver(int u,int a,int b)
            {
                long f=Math.Clamp((long)(u-a)*10000/(b-a),0,10000);
                return (int)(f*f*(30000-2*f)/100000000);
            }
            static int Blend(int a,int b,int f)=>a+(int)((long)(b-a)*f/10000);
            static int Rib(int u,int centre,int before,int after)=>
                u<centre ? RollOver(u,centre-before,centre) : 10000-RollOver(u,centre,centre+after);
            // Sweep two faces from the pointed tip to a shared dry root.
            // Each chord owns a separate box on the survey grid, whether
            // the ridge turns along the estuary or the side sound.
            void Barrier(int key,int start,int end,int bay,int tie,int top,int depth,
                Action<int,int,int,int,int,int> emit)
            {
                const int pitch=RidgeMap.ReliefPitch;
                int run=Math.Abs(end-start);
                int steps=Math.Clamp((run+7600)/15300,Math.Min(12,run/(2*pitch)),64);
                int bend=Roll(key,1700,7300);
                int point=Roll(key+1,1200,3900);
                int spine=Roll(key+2,5500,8600);
                int ravine=Roll(key+3,1900,7900);
                int root=Roll(key+4,6900,9000);
                int core=Roll(key+5,2200,7400);
                int arch=Roll(key+6,1400,7800);
                int bulwark=Roll(key+7,2700,5400);
                int bite=Roll(key+8,1900,4300);
                int slab=Roll(key+9,900,3000);
                int Height(int fraction)=>Blend(bay,depth,fraction);
                // For a signed distance from the limit, keep the original
                // bearing outside the weathered bed. The positive branch
                // meets it at the same slope. Beyond the limit the return
                // still depends on how deeply the bed was eroded.
                static int Inset(int distance,int band)
                {
                    if(band<=0 || distance>=band)return Math.Max(0,distance);
                    return (int)((long)band*band/(2*band-distance));
                }
                int r=start,low=Height(core),high=low;
                for(int i=1;i<=steps;i++)
                {
                    int sample=key+10+5*i;
                    bool last=i==steps;
                    int f=last ? 10000 : (10000*i+Roll(sample,-2100,2100))/steps;
                    int x=Blend(start,end,f);
                    if(!last)
                    {
                        int station=(x+(x<0 ? -pitch/2 : pitch/2))/pitch*pitch;
                        if(Math.Min(r,end)<station && station<Math.Max(r,end))x=station;
                    }
                    // Separate the inside of the bend from the eroded face.
                    // Offshore rock shoulders survive where the intervening
                    // ribs have been worn down to a narrow saddle.
                    int arching=Rib(f,bend,Math.Min(bend,5000),3900);
                    int axis=Blend(Blend(core,2500+slab,f),arch,arching);
                    int pad=RollOver(f,-250,1800);
                    int body=Math.Max(Rib(f,point,point,slab),Rib(f,spine,3400,2600));
                    int crest=Blend(slab,bulwark,body);
                    int slot=Blend(0,bite,Rib(f,ravine,1260,680));
                    int rise=axis+Blend(0,crest,pad)-slot+Roll(sample+1,-400,400);
                    int back=axis-Blend(0,slab/2+body/5,pad)+Roll(sample+2,-320,320);
                    int join=RollOver(f,root,10000);
                    // Keep both envelopes of each chord disjoint. A point
                    // tip shares a dry vertex with its first full section.
                    // A constant minimum breadth clipped long beds into
                    // straight inlets. Erode both envelopes against their
                    // own strike and curl the protected face around a cove.
                    int wear=Rib(f,arch,2490,1080);
                    int bendBack=Rib(f,ravine,1830,3230);
                    int wash=Blend(350,1600,wear)+Blend(0,1270,bendBack);
                    int fractureSlip=Roll(sample+3,-350,390);
                    int weathered=back/2+wash+Blend(0,1140,wear)+fractureSlip;
                    // The outer crest retains one bed beyond the core.
                    // Dissolve the exposed tip back from the open sound,
                    // preserving both its true relief and its break angle.
                    const int bed=1270,shoal=530,divide=6590;
                    int coreLine=Math.Clamp(weathered,shoal,divide);
                    int split=Roll(sample+4,-300,260);
                    int exposed=(rise*3+6800+body/7)/4+split;
                    int limit=10000-Blend(110,1580,wear);
                    int shoulder=Math.Min(bed+split,(limit-coreLine-bed)/2);
                    int crown=Math.Max(coreLine+bed,limit-Inset(limit-exposed,shoulder));
                    int scour=Blend(0,13900,bendBack)+Blend(0,12700,wear);
                    // Clear both the shoal and the sheltered channel.
                    // Roll the inside of the fold towards dry rock. Never
                    // advance into the fairway to break up a straight edge.
                    int bearing=Math.Max(Height(shoal),tie+pitch+scour);
                    int free=Height(Math.Min(weathered,divide))-bearing;
                    int roll=Math.Min(Height(bed+fractureSlip)-bay,(Height(crown)-bearing)/2);
                    int inner=Blend(bearing+Inset(free,roll),tie,join);
                    int outer=Blend(Height(crown),top,join);
                    if(!last)
                    {
                        inner=Math.Min(inner,Math.Min(high,top)-pitch);
                        outer=Math.Max(outer,low+pitch);
                    }
                    if(Math.Min(high,outer)<Math.Max(low,inner))
                        throw new InvalidOperationException("Drowned ridge faces cross in the same survey cell.");
                    if(r<x)emit(r,low,high,x,inner,outer);
                    else emit(x,inner,outer,r,low,high);
                    r=x; low=inner; high=outer;
                }
            }

            // Project the actual inland divide through the tidal zone.
            // Resistant ridges carry farther into the sound. Let exposed
            // low ground retreat between them on the same bedrock.
            int BedStrength(int east,int north)
            {
                // Include the graded low terraces. A hard cutoff above
                // them erases the structure of an entire weathered flank.
                int h=Math.Max(0,heights(east,north));
                return (int)(10000L*h/(h+13700));
            }
            void NorthProfile(int bank,int outerLip)
            {
                bool west=bank==0,attached=bank==shelter && summit>1850;
                int X(int r)=>OriginX+(west ? -r : r);
                void Strip(int a,int t,int b,int u,int apron)
                {
                    northern.Trace(X(a),ShelfTop-t,X(b),ShelfTop-u);
                    if(west) Section(bank,X(b),u,ShelfTop,X(a),t,ShelfTop,false,apron);
                    else Section(bank,X(a),t,ShelfTop,X(b),u,ShelfTop,false,apron);
                }
                int stream=140000+bank*2000;
                int throat=map.NorthOutletHalf+(attached ? Roll(stream,23600,40300) : Roll(stream,54400,117900));
                int lip=ShelfTop-Blend(0,haven,attached ? Roll(stream+1,5900,8900) :
                    Roll(stream+1,3000,4700));
                Mouth(bank,throat,lip);

                int key=161000+bank*10000;
                int turn=attached ? promontory : Math.Max(throat,summit>1850 ? -prow : 0)+Roll(key,49300,165900);
                int ledge=attached ? neck : Roll(key+1,beach,41000);
                var line=new List<(int Along,int Rise)> { (throat,lip) };
                foreach(var (u,h) in Divides(key+10,0,8900,2))
                {
                    int edge=Blend(beach,haven,h);
                    // Widen the root into the adjacent bank. The back of
                    // the fold and the exposed face reach it obliquely.
                    int curve=RollOver(u,6200,10000);
                    line.Add((Blend(throat,turn,u),ShelfTop-Blend(edge,ledge,curve)));
                }
                line.Add((turn,ShelfTop-ledge));
                Strand(key+500,line,Strip,neck);
                if(attached)
                    Barrier(inlet+20,prow,turn,haven,neck,brow,openSea,(r,low,high,x,inner,outer)=>
                    {
                        int a=X(r),b=X(x);
                        if(a<b) Section(bank,a,ShelfTop-high,ShelfTop-low,b,ShelfTop-outer,ShelfTop-inner,true);
                        else Section(bank,b,ShelfTop-outer,ShelfTop-inner,a,ShelfTop-high,ShelfTop-low,true);
                    });
                line.Clear();
                line.Add((turn,ShelfTop-(attached ? brow : ledge)));
                // Sample the fold on both sides of the drowned scarp.
                // Project its ridges along strike into the sound. Saddles
                // retreat into coves, including reverse cuts along a joint.
                // Neither the number nor the order of capes is prescribed.
                int inside=attached ? brow : ledge;
                int outside=ShelfTop-outerLip;
                int skew=(int)(map.Geology.North*map.Geology.East*74000);
                int steps=Math.Max(14,(SideStart-turn)/22600);
                for(int i=1;i<steps;i++)
                {
                    int sample=key+200+4*i;
                    int f=(10000*i+Roll(sample,-1750,1750))/steps;
                    int station=Blend(turn,SideStart,f);
                    if(station>SideStart-19000)break;
                    int east=X(station)-OriginX;
                    int root=BedStrength(east-skew,map.NorthEnd-41000);
                    int near=BedStrength(east,map.NorthEnd+53000);
                    int ridge=BedStrength(east+skew,map.NorthEnd+137000);
                    int outer=BedStrength(east+2*skew,map.NorthEnd+236000);
                    int section=(root+3*near+3*ridge+outer)/8;
                    int strength=RollOver(section,970,7210);
                    int weakness=Math.Min(near,ridge);
                    int point=Blend(34000,openSea-12000,strength);
                    int cove=Blend(0,101000,RollOver(root-weakness,0,4900));
                    int crest=point-cove+Blend(-21000,28000,outer)+Roll(sample+2,-8900,8700);
                    int tie=Math.Min(RollOver(station-turn,0,89000),RollOver(SideStart-station,0,124000));
                    crest=Blend(Blend(inside,outside,f),Math.Clamp(crest,beach,openSea),tie);
                    line.Add((station,ShelfTop-crest));
                }
                line.Add((SideStart,outerLip));
                Strand(key+5200,line,Strip);
            }

            // The two outer ranges carry independent lowlands. A drowned
            // fault can reach the chart on one, both or neither flank.
            void ReturnProfile(int bank,int start,Action<int,int,int,int,int> strip)
            {
                int key=182000+bank*5000;
                int sign=bank==0 ? -1 : 1;
                int X(int reach)=>OriginX+sign*(SideStart+reach);
                var line=new List<(int Along,int Rise)> { (start,SideStart) };
                // ValleyCoast locates the shared bedding tie at this offset.
                int lip=SideStart+(bank==wind ? DryLength : DockHalf);
                line.Add((start+Roll(key,2600,5200),lip));
                // Exposed beds fan out beyond the northern turn. Flood the
                // lowlands between them. One bank enters the basin obliquely,
                // while the far one can lose an entire shoulder to the tide.
                // A lee-side spur tapers through the south contact. The
                // opposite ledge turns inland well before the last row.
                int heel=bank==shelter ? Roll(key+11,62000,173000) : Roll(key+11,37000,97000);
                void Ridge(int a,int b,int depth)
                {
                    int startWidth=line[line.Count-1].Rise-SideStart;
                    // Find the surviving ridge and its drowned saddle from
                    // sections across the whole return. A broad valley
                    // should turn the shoreline even at strategic distance.
                    int Strength(int station)
                    {
                        int y=Blend(a,b,station);
                        int Bed(int width)=>BedStrength(X(width)-OriginX,SouthY-y);
                        return (Bed(openFlank/6)+2*Bed(openFlank/2)+Bed(openFlank*5/6))/4;
                    }
                    int steps=Math.Max(20,(b-a)/13300);
                    int Core(int u)
                    {
                        int y=Blend(a,b,u);
                        int support=Strength(u);
                        int shift=(int)(map.Geology.North*map.Geology.East*147000)*sign;
                        int inner=BedStrength(X(openFlank/4)-OriginX,SouthY-y+shift);
                        int outer=BedStrength(X(openFlank*3/4)-OriginX,SouthY-y-shift);
                        int middle=BedStrength(X(openFlank/2)-OriginX,SouthY-y);
                        int inland=BedStrength(sign*(SideStart-112000),SouthY-y+shift/2);
                        int seam=(2*support+inner+2*middle+outer+2*inland)/8;
                        // A low saddle cuts the ridge off at its root. A
                        // strong tongue can survive well beyond that saddle.
                        int shelf=RollOver(seam,1810,6200);
                        int cape=Blend(57000,openFlank-23000,shelf);
                        int cleft=RollOver(Math.Max(outer,inner)-middle,500,7300);
                        int escarpment=RollOver(inland-middle,-1100,2700);
                        int gully=Blend(0,149000,escarpment);
                        int reach=cape-Blend(0,94000,cleft)+Blend(-24500,59000,outer)-gully;
                        int tie=RollOver(Math.Min(y-a,b-y),0,Math.Min((b-a)/3,138000));
                        return Blend(Blend(startWidth,depth,u),Math.Clamp(reach,12500,openFlank),tie);
                    }
                    // The projecting ends of alternating beds break the
                    // long arc. Measure each at physical scale along the
                    // shore. A high exposed bed projects further, a low
                    // saddle wears back into a smaller connecting cove.
                    int TraceBeds(int y)
                    {
                        int offset=0;
                        int span=b-a;
                        int count=Math.Max(2,span/136000);
                        for(int i=0;i<count;i++)
                        {
                            int id=key+4200+i*5;
                            int u=(10000*i+Roll(id,1700,8700))/count;
                            int x=Blend(a,b,u);
                            int rise=Roll(id+1,35800,126000),fall=Roll(id+2,32600,145000);
                            if(y<=x-rise || y>=x+fall)continue;
                            int tilt=Strength(u)+Roll(id+3,-2100,2400);
                            int amplitude=Blend(-78100,69300,RollOver(tilt,400,7700));
                            offset+=Blend(0,amplitude,Rib(y,x,rise,fall));
                        }
                        return Blend(0,offset,RollOver(Math.Min(y-a,b-y),0,103000));
                    }
                    // Follow the long geological arc first. Smooth abrupt
                    // changes in the sampled resistance before the short
                    // tidal facets are cut, keeping the two ends pinned.
                    int left=startWidth,mid=Core(10000/steps);
                    for(int i=1;i<steps;i++)
                    {
                        int lane=key+130+4*i;
                        int u=(10000*i+Roll(lane,-1540,1540))/steps;
                        int right=i==steps-1 ? depth : Core((i+1)*10000/steps);
                        int y=Blend(a,b,u);
                        int reach=(left+2*mid+right)/4+TraceBeds(y)+Roll(lane+1,-10900,14500);
                        if(reach>openFlank)reach=openFlank-(reach-openFlank)/2;
                        if(reach<12500)reach=12500+(12500-reach)/2;
                        line.Add((y,SideStart+Math.Clamp(reach,12500,openFlank)));
                        left=mid;
                        mid=right;
                    }
                    line.Add((b,SideStart+depth));
                    // Erosion consumes 80 draws per bed. Keep it separate
                    // from the generating folds and the opposing shore.
                    Strand(230000+bank*10000,line,strip);
                }
                // A high cross-strike face breaks straight into the
                // ocean. A fold running along the return can survive as a
                // hooked ridge with a recessed, sheltered channel.
                int Fold(int u)
                {
                    int n=SouthY-Blend(start,Bottom,u);
                    return BedStrength(X(openFlank*4/5)-OriginX,n)-BedStrength(X(openFlank/3)-OriginX,n);
                }
                int northernFold=Fold(2300),southernFold=Fold(7700);
                int length=RollOver((Math.Max(northernFold,southernFold)+Fold(5000))/2,500,6100);
                if(length<1000) Ridge(start,Bottom,heel);
                else
                {
                    // Flood a side valley behind the high outer rib.
                    // Let either end of that rib descend into the sound.
                    bool north=northernFold>southernFold;
                    int at=north ? Roll(key+1,1850,4580) : Roll(key+1,5940,7670);
                    int foot=Blend(start,Bottom,at);
                    int far=north ? start : Bottom;
                    int tip=Blend(foot,far,Blend(3870,Roll(key+2,6400,9250),length));
                    int lagoon=Roll(key+3,212000,334000),root=lagoon+9800;
                    int bluff=Roll(key+4,507000,575000);
                    if(!north)
                    {
                        Ridge(start,foot,bluff);
                        line.Clear();
                        line.Add((foot,SideStart+root));
                    }
                    int from=north ? start+6100 : foot,to=north ? foot : Bottom;
                    foreach(var (u,h) in Divides(260000+bank*100,0,9100,3))
                    {
                        int low=Blend(26800,lagoon,h);
                        int toe=RollOver(north ? u : 10000-u,6500,10000);
                        line.Add((Blend(from,to,u),SideStart+Blend(low,root,toe)));
                    }
                    line.Add((to,SideStart+(north ? root : Math.Min(heel,lagoon))));
                    Strand(263000+bank*2000,line,strip,maxSide:root);
                    Barrier(key+2200,tip,foot,lagoon,root,bluff,openFlank,(a,inner,outer,b,low,high)=>
                    {
                        int l=X(Math.Max(inner,low)),r=X(Math.Min(outer,high));
                        boxes.Add((Math.Min(l,r),a,Math.Max(l,r),b));
                        void Face(int p,int q,int normal)
                        {
                            if(p==q) edges.Add(new ShoreEdge(p,normal>0 ? a : b,normal,0,b-a,bank,scale));
                            else contours.Add(normal>0 ? new ShoreCut(p,a,q,b,bank) : new ShoreCut(q,b,p,a,bank));
                        }
                        Face(X(outer),X(high),sign);
                        Face(X(inner),X(low),-sign);
                    });
                    if(north)
                    {
                        line.Clear();
                        line.Add((foot,SideStart+bluff));
                        Ridge(foot,Bottom,heel);
                    }
                }
                spurs[bank]=new Spur(start,Unit/3,lip-SideStart+3200,SideRun);
            }

            void Section(int region,int l,int t,int b,int r,int u,int v,bool island,int apron=0)
            {
                boxes.Add((l,Math.Max(t,u),r,Math.Min(b,v)));
                if(t==u) edges.Add(new ShoreEdge(l,t,0,-1,r-l,region,scale));
                else contours.Add(new ShoreCut(l,t,r,u,region,apron));
                if(!island) return;
                if(b==v) edges.Add(new ShoreEdge(r,b,0,1,r-l,region,scale));
                else contours.Add(new ShoreCut(r,v,l,b,region));
            }

            // The resistant remnant in a drowned valley can stand well
            // inshore of the neighbouring mainland cape. Find the surveyed
            // water available over its full span, including the acute ends
            // of the mainland cuts. Never stack two cuts in one chart cell.
            void Archipelago()
            {
                int region=RidgeMap.Banks;
                const int pitch=RidgeMap.ReliefPitch;
                // The upper support of each foreground shore chord is a
                // conservative limit even where two ribbons face a bay.
                int Mainland(int left,int right)
                {
                    int reach=0;
                    foreach(var part in contours)
                    {
                        if(part.Region>=RidgeMap.Banks)continue;
                        var p=part.Bounds;
                        if(p.R>=left && p.L<=right)reach=Math.Max(reach,ShelfTop-p.T);
                    }
                    foreach(var face in edges)
                    {
                        int end=face.X-face.DY*face.Length;
                        if(face.Region<RidgeMap.Banks && Math.Max(face.X,end)>=left && Math.Min(face.X,end)<=right)
                            reach=Math.Max(reach,ShelfTop-face.Y);
                    }
                    return reach;
                }

                void Remnants(int bank)
                {
                    int sign=bank==0 ? -1 : 1;
                    int stream=198000+bank*4000;
                    int along=Roll(stream,0,100)==0 ? -1 : 1;
                    int Snap(int r)=>(r+pitch/2)/pitch*pitch;
                    int X(int r)=>OriginX+sign*r;
                    // Fit the high core to a real drowned lowland. Keep
                    // navigable cuts to either side of it. A calved stack
                    // then follows the strike across a shorter passage.
                    var roots=new List<(int A,int B)>();
                    int weather=Roll(stream+1,0,10000);
                    const int passage=2*StandOff+2*pitch;
                    // A detached ridge survives only where the outer rock
                    // rises from a drowned saddle. Test additional outcrops
                    // against every earlier island across this flank.
                    int run=SideStart/245000;
                    for(int part=0;part<run;part++)
                    {
                        bool stack=part!=0;
                        int key=stream+200+part*310;
                        int width=Snap(stack ? Roll(key,64000,139000) :
                            Blend(133000,395000,bank==0 ? westRoot : eastRoot));
                        int thickness=stack ? Roll(key+1,44000,105000) : Roll(key+1,94000,210000);
                        int gap=Roll(key+2,passage,61000);
                        int anchor=0,offset=0,depth=0,best=int.MinValue;
                        for(int trial=0;trial<3 && anchor==0;trial++)
                        {
                            if(trial>0)width=Snap(2*width/3);
                            for(int r=120000;r+width<SideStart-passage;r+=12*pitch)
                            {
                                int dist=SideStart;
                                foreach(var segment in roots)
                                    dist=Math.Min(dist,Math.Max(segment.A-r-width,r-segment.B));
                                if(dist<passage)continue;
                                // Include the sides of both tips. A steep
                                // cape just outside the dry interval can
                                // otherwise close the intended passage.
                                int left=X(sign>0 ? r : r+width)-passage;
                                int right=X(sign>0 ? r+width : r)+passage;
                                int start=Mainland(left,right)+gap;
                                int rise=Math.Min(thickness,openSea-start);
                                if(rise<(stack ? 24000 : 64000))continue;
                                int east=sign*(r+width/2);
                                int north=map.NorthEnd+start+rise/2;
                                int capHeight=(BedStrength(east-width/3,north)+2*BedStrength(east,north)+
                                    BedStrength(east+width/3,north))/4;
                                int sill=BedStrength(east,map.NorthEnd+start-gap/2);
                                int emergence=capHeight+(capHeight-sill)/2;
                                if(emergence<(stack ? 3100 : 950))continue;
                                int score=rise+emergence*18+Roll(key+10+r/(12*pitch),0,12000);
                                if(stack)score-=dist/5;
                                if(score<=best)continue;
                                best=score; anchor=r; offset=start; depth=rise;
                            }
                        }
                        if(anchor==0)break;
                        roots.Add((anchor,anchor+width));
                        int sections=Math.Clamp((width+9500)/19000,4,15);
                        int fork=Roll(key+90,200,(sections-2)*100)/100;
                        int keel=Roll(key+91,3100,6800);
                        int tilt=along*Roll(key+92,1800,5750);
                        int apex=Roll(key+93,2700,7700);
                        int arch=Roll(key+94,1320,3260);
                        int erosion=5500-42*weather/100;
                        int Core(int index)
                        {
                            // A pointed tip shares its adjacent rib's
                            // backbone, keeping the zero-width end box
                            // joined to the first substantial dry parcel.
                            index=Math.Clamp(index,1,sections-1);
                            int knot=keel+tilt*(2*index-sections)/(2*(sections-2));
                            int bend=Rib(10000*index/sections,apex,apex,10000-apex);
                            knot+=along*Blend(-arch/2,arch/2,bend);
                            int chip=Roll(key+101+8*index,-470,470);
                            return Math.Clamp(knot+chip,500,9500);
                        }
                        int bed=Core(0);
                        int x=X(anchor),t=ShelfTop-offset-(int)((long)depth*bed/10000),b=t;
                        islandRows.Add(region,boxes.Count);
                        // The backbone bends under the two eroded faces.
                        // Enclose both adjacent backbone points in each
                        // rib, so consecutive dry boxes share a dry core.
                        for(int i=1;i<=sections;i++)
                        {
                            int lane=key+100+i*8;
                            bool end=i==sections;
                            int f=end ? 10000 : (10000*i+Roll(lane,-1700,1700))/sections;
                            int next=X(anchor+Snap((int)((long)width*f/10000)));
                            int spine=Core(i),toe=end ? spine : Core(i+1);
                            int taper=Math.Min(10000,Math.Min(f,10000-f)*4);
                            int cap=BedStrength(next-OriginX,map.NorthEnd+offset+depth*3/4);
                            int foot=BedStrength(next-OriginX,map.NorthEnd+offset+depth/4);
                            int front=(i==fork ? erosion : Blend(2200,10000,cap))*taper/10000;
                            int back=Blend(2800,9700,foot)*taper/10000;
                            int high=end ? spine : Math.Max(bed,Math.Max(spine,toe));
                            int low=end ? spine : Math.Min(bed,Math.Min(spine,toe));
                            high+=(10000-high)*front/10000;
                            low-=low*back/10000;
                            int a=ShelfTop-offset-(int)((long)depth*high/10000);
                            int z=ShelfTop-offset-(int)((long)depth*low/10000);
                            int breadth=Math.Abs(next-x);
                            int height=Math.Min(z,b)-Math.Max(a,t);
                            if(breadth>=15000 && height>=22000 && i==sections/2)
                            {
                                int cx=(next+x)/2,cy=(Math.Max(a,t)+Math.Min(z,b))/2;
                                stone.Add((cx-breadth/4,cy-height/5,cx+breadth/4,cy+height/5));
                            }
                            if(sign>0)Section(region,x,t,b,next,a,z,true);
                            else Section(region,next,a,z,x,t,b,true);
                            x=next;t=a;b=z;bed=spine;
                        }
                        region++;
                    }
                }
                Remnants(shelter);
                Remnants(1-shelter);
            }

            int OuterLip(int bank)
            {
                int east=bank==0 ? -SideStart : SideStart;
                int crown=(BedStrength(east,map.NorthEnd+53000)+BedStrength(east,map.NorthEnd+141000))/2;
                return ShelfTop-Blend(36500,264000,RollOver(crown,400,6900));
            }
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int sign=bank==0?-1:1;
                int X(int r)=>OriginX+sign*r;
                NorthProfile(bank,OuterLip(bank));

                void Rock(int r,int n,int hx,int hy)
                {
                    int cx=X(r);
                    int run=openSea;
                    foreach(var part in boxes)
                        if(part.B==ShelfTop && part.R>=cx-hx && part.L<=cx+hx)
                            run=Math.Min(run,ShelfTop-part.T);
                    if(run<2*hy+RidgeMap.ReliefPitch)return;
                    int cy=ShelfTop-Math.Min(n,run-hy-RidgeMap.ReliefPitch);
                    stone.Add((cx-hx,cy-hy,cx+hx,cy+hy));
                }
                // Exposed beds between bays. Keep each rock on its own
                // surveyed piece of solid land, even on a short bank.
                int key=148000+bank*100;
                Rock(Roll(key,72000,87000),Roll(key+1,18800,24800),
                    Roll(key+2,4600,7700),Roll(key+3,3300,6400));
                Rock(Roll(key+4,122000,166000),Roll(key+5,14900,22900),
                    Roll(key+6,5600,9500),Roll(key+7,3900,6300));
            }

            firstIsland=boxes.Count;
            Archipelago();
            int islandCount=boxes.Count-firstIsland;
            // This closes the sailing chart at the river mouth. On foot
            // the river, passes and bridges still own this area.
            boxes.Add((OriginX-SideStart,ShelfTop,OriginX+SideStart,Bottom));
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int sign=bank==0?-1:1;
                int inner=OriginX+sign*SideStart;
                void Side(int t,int start,int b,int end,int apron)
                {
                    (sign<0 ? western : eastern).Trace(t,start-SideStart,b,end-SideStart);
                    int x=OriginX+sign*start,z=OriginX+sign*end;
                    int outside=OriginX+sign*Math.Min(start,end);
                    boxes.Add((Math.Min(outside,inner),t,Math.Max(outside,inner),b));
                    if(x==z) edges.Add(new ShoreEdge(x,sign>0?t:b,sign,0,b-t,bank,scale));
                    else contours.Add(sign>0 ? new ShoreCut(x,t,z,b,bank,apron) : new ShoreCut(z,b,x,t,bank,apron));
                }
                ReturnProfile(bank,OuterLip(bank),Side);
            }
            cuts=contours.ToArray();
            // These rock seams shape the public coast. ResourceFields
            // chooses actual deposits after terrain and woodland formation.
            int shelfVein=Roll(492,ShelfTop+34000,SouthY-RidgeMap.Street-16000);
            int SideVein(int bank)=>shelfVein+Roll(501+bank*8,-5500,5500);
            northern.Finish(this,0,wind,Roll(19,31200,45300));
            western.Finish(this,-1,wind,SideVein(0));
            eastern.Finish(this,1,wind,SideVein(1));
            var patches=Array.ConvertAll(cuts,cut=>cut.Bounds);
            foreach(var p in patches)
                if(p.B>ShelfTop && p.L<OriginX+SideStart && p.R>OriginX-SideStart)
                    throw new InvalidOperationException("A tidal cut would cross the inland grade.");
            cutIndex=new RidgeTileRanges(Left,Top,Right,Bottom,patches);
            shores=edges.ToArray();
            shoreRegions=CoastRegionId.Survey(shores,cuts);
            rocks=stone.ToArray();
            land=boxes.ToArray();
            wet=WaterRects();
            LandIndex=new RidgeTileRanges(Left,Top,Right,Bottom,land);
            WaterIndex=new RidgeTileRanges(Left,Top,Right,Bottom,wet);
            components=ConnectLand(LandIndex,firstIsland,islandCount,ShelfTop);
            sailing=new (int,int,int,int)[land.Length];
            for(int i=0;i<land.Length;i++) sailing[i]=Inflate(land[i],Marine.StandOff);
            sailingIndex=Battlefield.WallIndex.Build(sailing);
            (beds,outcropPeaks)=CompileBeds(wind);
            outer=new CoastalRelief(this,map,Roll);
        }

        private static (int L,int T,int R,int B) Inflate((int L,int T,int R,int B) b,int d)=>
            (b.L-d,b.T-d,b.R+d,b.B+d);

        private static int Component(int[] labels,int column)=>(uint)column<(uint)labels.Length ? labels[column] : 0;

        // A superset of possible connections. Join even diagonal neighbours
        // of closed millimetre cells. All mainland, including the extension
        // beyond a short chart, shares zero regardless of bridges and sites.
        internal static int[] ConnectLand(RidgeTileRanges index,int first,int count,int shelf)
        {
            var labels=new int[count];
            var columns=index.Boxes.Slice(first,count);
            for(int i=0;i<count;i++) labels[i]=columns[i].B>=shelf-1 ? 0 : i+1;
            for(int i=0;i<count;i++)
            {
                var p=Inflate(columns[i],1);
                foreach(int id in new RidgeTileRanges.Candidates(index,p.L,p.T,p.R,p.B))
                {
                    if(!RidgeTileRanges.Meets(p,index.Boxes[id])) continue;
                    int a=labels[i],b=Component(labels,id-first);
                    if(a==b) continue;
                    // Only the few island columns need labels. Keep joined
                    // labels flat for subsequent point queries.
                    for(int j=0;j<count;j++)
                        if(labels[j]==Math.Max(a,b)) labels[j]=Math.Min(a,b);
                }
            }
            return labels;
        }

        private int LandRow(int x,int y,bool islandsOnly)
        {
            foreach(int id in new RidgeTileRanges.Candidates(LandIndex,x,y,x,y))
                if((!islandsOnly || (uint)(id-firstIsland)<(uint)components.Length) &&
                    RidgeTileRanges.Meets(land[id],(x,y,x,y))) return id;
            foreach(int id in new RidgeTileRanges.Candidates(cutIndex,x,y,x,y))
            {
                ref readonly var cut=ref cuts[id];
                if(!cut.Meets(x,y,x,y,true)) continue;
                if(islandRows.TryGetValue(cut.Region,out int row)) return row;
                if(!islandsOnly) return 0;
            }
            return -1;
        }

        internal bool Island(int x,int y)=>LandRow(x,y,true)>=0;

        // The sailing chart fills part of the live river. Its actual decks
        // belong to the seat map. Wet, off-map and river positions are unknown.
        private int Ground(int x,int y)
        {
            if(x<Left || x>Right || y<Top || y>Bottom ||
                y>=ShelfTop && relief.RiverWet(x,y)) return -1;
            int id=LandRow(x,y,false);
            return id<0 ? -1 : Component(components,id-firstIsland);
        }

        // Public chart geometry only. A true result proves separation by
        // water with at least 1 mm clearance across the closed shelf seam.
        // False leaves access unknown. Orders still require a live route.
        public bool Disconnected(int x,int y,int tx,int ty)
        {
            if(y>=ShelfTop && ty>=ShelfTop) return false;
            int a=Ground(x,y),b=Ground(tx,ty);
            return a>=0 && b>=0 && a!=b;
        }

        // Exact inclusive millimetre complement. Islands are accessible on
        // foot only after a real landing. These water boxes never block sight.
        private (int,int,int,int)[] WaterRects()
        {
            var pieces=new List<(int L,int T,int R,int B)>{(Left,Top,Right,Bottom)};
            // A cut owns its complete patch. The two triangular halves
            // are queried together by the indexed narrow phase.
            for(int row=0;row<land.Length+cuts.Length;row++)
            {
                var b=row<land.Length ? land[row] : cuts[row-land.Length].Bounds;
                for(int i=pieces.Count-1;i>=0;i--)
                {
                    var p=pieces[i];
                    if(p.R<b.L || p.L>b.R || p.B<b.T || p.T>b.B) continue;
                    pieces.RemoveAt(i);
                    if(p.L<b.L) pieces.Add((p.L,p.T,b.L-1,p.B));
                    if(p.R>b.R) pieces.Add((b.R+1,p.T,p.R,p.B));
                    int l=Math.Max(b.L,p.L),r=Math.Min(b.R,p.R);
                    if(p.T<b.T) pieces.Add((l,p.T,r,b.T-1));
                    if(p.B>b.B) pieces.Add((l,b.B+1,r,p.B));
                }
            }
            // Column cuts can split a single wet wall into many strips.
            // Coalesce only exactly contiguous spans with identical ends.
            pieces.Sort((a,b)=>(a.T,a.B,a.L).CompareTo((b.T,b.B,b.L)));
            int n=0;
            for(int i=0;i<pieces.Count;i++)
            {
                var p=pieces[i];
                if(n>0 && pieces[n-1].T==p.T && pieces[n-1].B==p.B && pieces[n-1].R+1==p.L)
                    pieces[n-1]=(pieces[n-1].L,p.T,p.R,p.B);
                else pieces[n++]=p;
            }
            pieces.RemoveRange(n,pieces.Count-n);
            return pieces.ToArray();
        }
        internal void AddWaterWalls(List<(int,int,int,int)> walls)
        {
            foreach(var w in wet) walls.Add(Inflate(w,Clearance));
        }
        internal void AddRocks(List<(int,int,int,int)> walls)
        {
            foreach(var rock in rocks) walls.Add(Inflate(rock,Clearance));
        }
        private bool InBounds(int x,int y)=>x>=Left && x<=Right && y>=Top && y<=Bottom;
        // A whole rectangle inside open water is level. Any land row
        // touching the closed bounds requires the ordinary height samples.
        internal bool OpenWater(int l,int t,int r,int b)=>
            InBounds(l,t) && InBounds(r,b) && !LandIndex.Intersects((l,t,r,b)) &&
            !IntersectsCut(l,t,r,b,true);

        public bool Wet(int x,int y)=>InBounds(x,y) && !LandIndex.Contains(x,y) &&
            !IntersectsCut(x,y,x,y,true);

        internal bool OverlapsWater(in RidgeSite site)=>OverlapsWater(site,-1);
        private bool OverlapsWater(in RidgeSite site,int contact)
        {
            foreach(int id in new RidgeTileRanges.Candidates(WaterIndex,site.X-site.HalfX,site.Y-site.HalfY,
                site.X+site.HalfX,site.Y+site.HalfY))
            {
                var w=wet[id];
                if(site.OverlapsBox(w.L,w.T,w.R,w.B)) return true;
            }
            return OverlapsCut(site,false,contact:contact);
        }

        public bool Dry(int x,int y,int halfX,int halfY)
        {
            if(halfX<0 || halfY<0 || x<Left+(long)halfX || x>Right-(long)halfX ||
               y<Top+(long)halfY || y>Bottom-(long)halfY) return false;
            return !WaterIndex.Intersects((x-halfX,y-halfY,x+halfX,y+halfY)) &&
                !IntersectsCut(x-halfX,y-halfY,x+halfX,y+halfY,false);
        }
        // The bottom profile stops falling 12 m from shore. At 0.90 m
        // offshore it is 1.35 m below the surface.
        internal const int SoundingRange=12000;
        internal static int Sounding(int d)=>d<900 ? d*3/2 : 1350+(d-900)/2;

        public int Depth(int x,int y)
        {
            if(!InBounds(x,y)) return 0;
            // Only land touching the closed square of radius d-1 mm
            // can lower a capped integer Chebyshev distance. Clip the
            // candidate cells to the chart, never the original edges.
            int d=SoundingRange;
            foreach(int id in new RidgeTileRanges.Candidates(LandIndex,x-d+1,y-d+1,x+d-1,y+d-1))
            {
                var p=land[id];
                d=Math.Min(d,Math.Max(Math.Max(p.L-x,x-p.R),Math.Max(p.T-y,y-p.B)));
                if(d<=0) return 0;
            }
            foreach(int id in new RidgeTileRanges.Candidates(cutIndex,x-d+1,y-d+1,x+d-1,y+d-1))
                d=Math.Min(d,cuts[id].Distance(x,y));
            return Sounding(d);
        }
        public int Grade(int x,int y)=>Wet(x,y) ? Water : DryGrade(x,y);

        // An oblique piece of coast can meet the sea on three sides.
        // Compile the true distance to those edges once on the terrain
        // pitch. This replaces the independent cardinal apron weights,
        // which flattened a cape as soon as either one reached its toe.
        private readonly CoastalRelief outer;
        internal int Maximum=>outer.Maximum;

        // During opening selection only. A shallow alluvial gully can
        // join a dry landing to the same catchment without moving a
        // shoreline, removing trees or changing any vehicle clearance.
        internal sealed class Fan
        {
            internal readonly ShoreSite Lip;
            internal readonly (int X,int Y) Inland;
            internal readonly List<(int Cell,int Before,int After)> Edits=new();
            internal bool Quay;
            private int left=int.MaxValue,right=int.MinValue,top=int.MaxValue,bottom=int.MinValue;
            internal void Edit(int x,int y,int cell,int before,int after)
            {
                left=Math.Min(left,x);
                right=Math.Max(right,x);
                top=Math.Min(top,y);
                bottom=Math.Max(bottom,y);
                Edits.Add((cell,before,after));
            }
            internal bool Touches(int x,int y,int step)=>left<=x+step && right>=x && top<=y+step && bottom>=y;
            internal long Earthwork;
            internal Fan(ShoreSite lip,(int X,int Y) inland)=>(Lip,Inland)=(lip,inland);
        }
        internal ReadOnlySpan<(int X,int Y,int Height)> Fans=>outer.Fans;
        internal void InheritFans(RidgeCoast prior)=>outer.Inherit(prior.outer);
        internal Fan? ProposeFan(ShoreSite lip,(int X,int Y) inland,int radius,int rise,long budget)=>
            outer.Propose(this,lip,inland,radius,rise,budget);
        internal Fan? ProposeQuay(ShoreSite lip,(int X,int Y) inland,int radius,int rise,long budget)=>
            outer.Propose(this,lip,inland,radius,rise,budget,true);
        private Fan? trialFan;
        internal bool PendingGrade(int x,int y,int width)=>trialFan!=null && trialFan.Touches(x,y,width);
        internal void SetFan(Fan fan,bool apply)
        {
            outer.SetFan(fan,apply);
            trialFan=apply ? fan : null;
        }
        internal void AcceptFan(Fan fan)
        {
            outer.AcceptFan(fan);
            trialFan=null;
        }

        private sealed class CoastalRelief
        {
            private const int Pitch=RidgeMap.ReliefPitch, Range=42000;
            private readonly int left,top,columns,rows;
            private readonly int[] samples;
            internal int Maximum { get; private set; }
            internal (int X,int Y,int Height)[] Fans { get; private set; }=Array.Empty<(int,int,int)>();

            // The foundation follows the existing fall line, keeping the
            // original relief within the worker's unused grade margin. Only
            // the narrow swale has a through grade. Its shoulders widen
            // towards the sea and blend into the undisturbed deposits.
            internal Fan? Propose(RidgeCoast chart,ShoreSite lip,(int X,int Y) inland,int radius,int rise,long budget,bool quay=false)
            {
                var a=quay ? lip.Service : lip.Landing;
                int dx=inland.X-a.X,dy=inland.Y-a.Y;
                double length=Math.Sqrt((long)dx*dx+(long)dy*dy);
                int low=quay ? BankHeight : At(a.X,a.Y),high=At(inland.X,inland.Y);
                double start=quay ? radius+2*Pitch : 0;
                if(length<=start) return null;
                int slope=(int)Math.Ceiling(Math.Abs((long)high-low)*Pitch/(length-start));
                if(quay && 2L*slope*slope>=(long)rise*rise) return null;
                if(low<=Water || high<=Water || slope>=rise) return null;
                // Four residuals bound the two orthogonal differences of
                // either survey triangle including integer vertex rounding.
                int noise=(rise-slope)/4;
                int core=radius+2*Pitch,skirt=lip.Marine.LandingHalf;
                // A sheltered delta has room for the load-bearing sill
                // and a turning worker. Blend its fringe into the existing
                // talus, preserving elbows of rock and the actual coastline.
                var pier=lip.Pier;
                int apron=quay ? pier.DockHalf+core : 0;
                int extent=quay ? apron+pier.ServiceDistance+skirt : core+2*skirt;
                int l=Math.Max(0,(Math.Min(a.X,inland.X)-extent-left)/Pitch);
                int r=Math.Min(columns-1,(Math.Max(a.X,inland.X)+extent-left)/Pitch);
                int t=Math.Max(0,(Math.Min(a.Y,inland.Y)-extent-top)/Pitch);
                int b=Math.Min(rows-1,(Math.Max(a.Y,inland.Y)+extent-top)/Pitch);
                var result=new Fan(lip,inland) { Quay=quay };
                for(int j=t;j<=b;j++)
                for(int i=l;i<=r;i++)
                {
                    int x=left+i*Pitch,y=top+j*Pitch,cell=j*columns+i;
                    int u=x-a.X,v=y-a.Y;
                    double along=((long)u*dx+(long)v*dy)/length;
                    double turn=Math.Clamp(along,0,length);
                    double across=((long)u*dy-(long)v*dx)/length;
                    double dist=Math.Sqrt(across*across+(along-turn)*(along-turn));
                    double width=core+skirt*(1-turn/length);
                    double bank=quay ? Math.Sqrt(Math.Pow(Math.Max(0,Math.Abs(lip.Across(x,y))-pier.DockHalf),2)
                        +Math.Pow(Math.Max(0,Math.Abs(lip.Along(x,y)+pier.ServiceDistance*.5)-pier.ServiceDistance*.5),2)) : double.MaxValue;
                    if(!quay && along>=length || dist>=width+skirt && bank>=core+skirt) continue;
                    // Keep the waterline, inland survey and bedrock fixed.
                    // A quay includes land vertices clipped at the lip.
                    if(y>=chart.ShelfTop-Pitch && Math.Abs(x-OriginX)<=chart.SideStart+Pitch ||
                       !quay && !chart.Dry(x,y,Pitch,Pitch) || chart.RockRise(x,y)>0) continue;
                    int before=samples[cell];
                    int target=low+(int)Math.Round((high-low)*Math.Max(0,turn-start)/(length-start));
                    if(quay)
                    {
                        // Across the two shoulders the beach meets the
                        // approach no sooner than the rear of the bearing.
                        target=Math.Min(target,low+(int)Math.Floor(Math.Max(0,bank-core)*slope/Pitch));
                    }
                    int delta=Math.Clamp(before,target-noise,quay ? target : target+noise)-before;
                    double blend=Math.Clamp((width+skirt-dist)/skirt,0,1);
                    // Taper into the existing inland approach before its
                    // first turn. Extending a bench beyond the join can
                    // leave a usable ramp stranded on a detached shelf.
                    if(quay) blend=Math.Max(blend,Math.Clamp((core+skirt-bank)/skirt,0,1));
                    if(!quay) blend*=Math.Min(1,(length-along)/core);
                    int after=before+(int)Math.Round(delta*blend*blend*(3-2*blend));
                    if(after==before) continue;
                    if(after<=Water) return null;
                    result.Earthwork+=Math.Abs((long)after-before);
                    if(result.Earthwork>=budget) return null;
                    result.Edit(x,y,cell,before,after);
                }
                return result.Edits.Count==0 ? null : result;
            }

            internal void SetFan(Fan fan,bool apply)
            {
                foreach(var (i,before,after) in fan.Edits) samples[i]=apply ? after : before;
            }

            internal void AcceptFan(Fan fan)
            {
                var next=new (int,int,int)[Fans.Length+fan.Edits.Count];
                Fans.CopyTo(next,0);
                int count=Fans.Length;
                foreach(var (i,_,after) in fan.Edits)
                    next[count++]=(left+i%columns*Pitch,top+i/columns*Pitch,after);
                Fans=next;
                int peak=BankHeight;
                foreach(int height in samples) peak=Math.Max(peak,height);
                Maximum=peak;
            }

            internal void Inherit(CoastalRelief prior)
            {
                if(prior.Fans.Length==0) return;
                foreach(var (x,y,height) in prior.Fans)
                    samples[(y-top)/Pitch*columns+(x-left)/Pitch]=height;
                Fans=prior.Fans;
                Maximum=prior.Maximum;
            }

            internal CoastalRelief(RidgeCoast chart,RidgeMap map,Func<int,int,int,int> roll)
            {
                left=chart.Left;
                top=chart.Top;
                columns=(chart.Right-left+Pitch-1)/Pitch+1;
                rows=(chart.Bottom-top+Pitch-1)/Pitch+1;
                samples=new int[columns*rows];
                // Reuse the distance buffer for finished heights. Only
                // the portion of a fold within the surf belt needs a
                // shore distance. Project onto the segment, not its box.
                Array.Fill(samples,Range*Range);
                void Trace(int x,int y,int u,int v)
                {
                    int a=Math.Max(0,(Math.Min(x,u)-Range-left)/Pitch);
                    int b=Math.Min(columns-1,(Math.Max(x,u)+Range-left)/Pitch);
                    int c=Math.Max(0,(Math.Min(y,v)-Range-top)/Pitch);
                    int d=Math.Min(rows-1,(Math.Max(y,v)+Range-top)/Pitch);
                    long dx=u-x,dy=v-y,length=dx*dx+dy*dy;
                    if(length==0)return;
                    for(int j=c;j<=d;j++)
                    for(int i=a;i<=b;i++)
                    {
                        int px=left+i*Pitch-x,py=top+j*Pitch-y;
                        long t=Math.Clamp(px*dx+py*dy,0,length);
                        long ex=px-dx*t/length,ey=py-dy*t/length;
                        long distance=ex*ex+ey*ey;
                        int k=j*columns+i;
                        if(distance<samples[k]) samples[k]=(int)distance;
                    }
                }
                foreach(var cut in chart.Cuts) Trace(cut.X,cut.Y,cut.EndX,cut.EndY);
                foreach(var edge in chart.Shores)
                {
                    var end=edge.At(edge.Length);
                    Trace(edge.X,edge.Y,end.X,end.Y);
                }

                // Tilt the beds in plan. A broad divide carries subsidiary
                // spurs with it, while the softer seams widen into shingle.
                // All terms use public survey millimetres.
                static int Mix(int a,int b,int t)=>a+(int)((long)(b-a)*t/10000);
                static int Ease(int value,int end)
                {
                    long t=Math.Clamp((long)value*10000/end,0,10000);
                    return (int)(t*t*(30000-2*t)/100000000);
                }
                int Field(int key,int u,int v,int span)
                {
                    u+=1000000; v+=1000000;
                    // A rotated outer cape can cross the procedural origin
                    // on a broad map. Keep negative cells and local fractions
                    // continuous instead of clamping the first metre to zero.
                    int i=u<0 ? (u-span+1)/span : u/span;
                    int j=v<0 ? (v-span+1)/span : v/span;
                    // At 9.7 m a rotated 3.494 km survey visits more
                    // than 256 cells per row. Separate rows and octaves.
                    const int stride=1024;
                    int cell=key+i+stride*j;
                    int tx=Ease(u-i*span,span),ty=Ease(v-j*span,span);
                    int Row(int r)=>Mix(roll(r,0,10000),roll(r+1,0,10000),tx);
                    return Mix(Row(cell),Row(cell+stride),ty);
                }
                var source=map.ReliefSurface.Headland;
                var rock=map.Geology;
                int strike=roll(149900,-8000,8000);
                for(int j=0;j<rows;j++)
                for(int i=0;i<columns;i++)
                {
                    int x=left+i*Pitch,y=top+j*Pitch,k=j*columns+i;
                    int r=Math.Abs(x-OriginX)-chart.SideStart,n=chart.ShelfTop-y;
                    int outward=Math.Max(r,n);
                    if(outward<=0)
                    {
                        samples[k]=outward==0 ? map.InlandGrade(x,y) : BankHeight;
                        continue;
                    }
                    // Extend the dry profile through all three samples
                    // of a crossing triangle. A clipped edge can use any
                    // of them, including the one just seaward of the cut.
                    bool crossing=samples[k]<=2*Pitch*Pitch+4*Pitch;
                    if(!crossing && chart.Wet(x,y))
                    {
                        samples[k]=BankHeight;
                        continue;
                    }
                    int distance=(int)Math.Sqrt(samples[k]);
                    int px=x-OriginX,pz=y-chart.ShelfTop;
                    int shore=BankHeight;
                    if(distance<6*Pitch)
                    {
                        // Lower alluvium over several metres rather than
                        // losing the whole step in the last wet half metre.
                        // Exposed beds hold a scarp where the same strike
                        // continues under the water. Keep the inlet, inland
                        // tie and far return on their shared edge samples.
                        int mineral=(int)(10000*rock.Mineral(px*.001,(map.MainY-y)*.001)+.5);
                        int joint=Field(3000000,px,pz,15800);
                        int weather=Field(3500000,px,pz,63000);
                        // Cross joints are lines of weakness. Scour the
                        // exposed seam before the small blocks break off.
                        int blocklet=Field(4000000,px,pz,7100);
                        int shelf=Ease(mineral+(5000-joint)*3/5+(weather-5000)/2+(blocklet-5000)/4-4300,3900);
                        int relief=Mix(68+blocklet/147,683+weather/23+blocklet/49,shelf);
                        int span=Mix(6*Pitch,2*Pitch,shelf);
                        int toeHeight=Mix(Water+relief,BankHeight,Ease(distance,span));
                        int mouth=Math.Max(n-Slope,Math.Abs(px)-map.NorthOutletHalf-Pitch);
                        int tie=Math.Min(outward,chart.Bottom-y);
                        if(map.NorthOutletHalf>0)tie=Math.Min(tie,mouth);
                        shore=Mix(BankHeight,toeHeight,Ease(tie,3*Pitch));
                    }
                    if(crossing)
                    {
                        samples[k]=shore;
                        continue;
                    }
                    int along=px+(int)((long)strike*pz/10000);
                    int across=pz-(int)((long)strike*px/10000);
                    int broad=Field(500000,along,across,87000);
                    int twist=Field(1000000,along,across,51000)-5000;
                    across+=twist*4;
                    int spur=Field(1500000,along/2,across,27000);
                    int cut=Field(2000000,along,across,9700);
                    // The inland watershed continues across the seam. Only
                    // the measured distance from a real tidal edge cuts the
                    // headlands down into beaches, not a cardinal apron.
                    int north=SouthY-y;
                    int upland=source(px,north);
                    const int collar=6*Pitch;
                    if(outward<collar)
                    {
                        // Transfer local post-erosion offsets at the wet
                        // outlet and the half-pitch tie. Continue the fold
                        // itself at full slope instead of extruding a rim.
                        int dx=Math.Sign(px)*Math.Max(0,r),dz=Math.Max(0,n);
                        int delta=map.InlandGrade(x-dx,y+dz)-source(px-dx,north-dz);
                        upland+=Mix(delta,0,Ease(outward,collar));
                    }

                    // A broad fractured headland yields to a low sediment
                    // fan along the same inlet. Rock and tidal wear follow
                    // the same strike around corners and detached islands.
                    int district=Field(2500000,along+twist*5,across+twist*2,271000);
                    int strength=Ease(district+spur/3+cut/5-3500,5600);
                    int block=Ease(2*spur+broad+cut/3-12400,7900);
                    int face=Mix(36700,12500,strength)-Mix(0,4900,block);
                    int exposure=Ease(distance-Pitch,Math.Min(face,distance-Pitch+outward));
                    int tread=Ease(distance-Pitch,Math.Min(face*2/3,distance-Pitch+outward));
                    int rise=Math.Max(0,upland-BankHeight);
                    int apron=Mix(rise/8,rise/3,strength);
                    int lip=apron+Mix(0,rise-apron,Ease(block,10000));
                    int toe=Mix(0,lip,tread)+Mix(0,rise-lip,exposure);
                    int remnant=Mix(0,Mix(1100,19500,block),strength);
                    // Across the drowned northern beds, buried rock breaks
                    // through the alluvium on an irregular front. Fade the
                    // offset at the river and the flanking returns.
                    // Side beds emerge according to lithology, not at a
                    // fixed distance from the inland grid boundary.
                    int run=Mix(21700,76500,10000-strength);
                    int buried=Mix(0,39400,Ease(10000-broad+twist/2,9500));
                    if(n>0 && r<0)
                    {
                        int reach=Ease(map.NorthOutletHalf==0 ? -r : Math.Min(-r,Math.Abs(px)-map.NorthOutletHalf-62000),110000);
                        int wash=Ease(broad+twist/2+(10000-district)/2-4900,6600);
                        buried=Mix(buried,Mix(0,71000,wash),reach);
                        run=Mix(run,Mix(57000,18900,strength),reach);
                    }
                    int exposed=Mix(0,remnant,Ease(outward-buried,run))+chart.RockRise(x,y);
                    // Away from the breaking water, the same weathered
                    // basin floor continues between the crests. Raising a
                    // rocky lip across the full return erases lowland.
                    int lowland=Ease(20800-upland,16500);
                    int hinterland=Ease(Math.Min(r,distance-6400),33000);
                    exposed=Mix(exposed,0,Mix(0,hinterland,lowland));
                    samples[k]=shore+toe+Mix(0,exposed,exposure);
                }
                int peak=BankHeight;
                foreach(int h in samples) peak=Math.Max(peak,h);
                Maximum=peak;
            }

            // Same NW-SE diagonal as the inland survey. The shared row
            // itself is sampled from that survey by the caller.
            internal int At(int x,int y)
            {
                int u=Math.Clamp(x-left,0,(columns-1)*Pitch);
                int v=Math.Clamp(y-top,0,(rows-1)*Pitch);
                int col=Math.Min(u/Pitch,columns-2),row=Math.Min(v/Pitch,rows-2);
                int a=u-col*Pitch,b=v-row*Pitch,k=row*columns+col;
                long h=a>b ? (long)(Pitch-a)*samples[k]+(long)(a-b)*samples[k+1]+(long)b*samples[k+columns+1] :
                    (long)(Pitch-b)*samples[k]+(long)(b-a)*samples[k+columns]+(long)a*samples[k+columns+1];
                return (int)((h+(h<0 ? -Pitch/2 : Pitch/2))/Pitch);
            }
        }

        // Terrain that has already been clipped to the dry polygon
        // uses this extension through the adjacent interpolation cell.
        public int DryGrade(int x,int y)=>
            y>=ShelfTop && Math.Abs(x-OriginX)<=SideStart ? relief.InlandGrade(x,y) : outer.At(x,y);

        public int Bed(int x,int y)=>Wet(x,y)?Water-Depth(x,y):Grade(x,y);

        private bool Bound(double x,double y)=>x>=Left+Marine.StandOff && x<=Right-Marine.StandOff &&
            y>=Top+Marine.StandOff && y<=Bottom-Marine.StandOff;
        // On cardinal rows the half-mm allowance cannot reach another
        // integer station. At an oblique face apply the same margin to
        // a stationary centre as to a moving ship.
        public bool Navigable(int x,int y)
        {
            int r=Marine.StandOff;
            return Bound(x,y) && !LandIndex.Intersects((x-r,y-r,x+r,y+r)) &&
                CutsClear(x,y,x,y,r,r,true);
        }
        public bool Clear(double x,double y,double tx,double ty)=>
            Bound(x,y) && Bound(tx,ty) && Battlefield.Clear(sailing,x,y,tx,ty,index:sailingIndex) &&
            CutsClear(x,y,tx,ty,Marine.StandOff,Marine.StandOff,true);
        // As for land routing, extra boxes are expanded centre exclusions
        // owned by the caller. Pass the seat's known traffic or physical
        // obstacles according to the stage of validation.
        public Stack<(int X,int Y)>? Route(double x,double y,int tx,int ty,
            List<(int L,int T,int R,int B)>? parked=null,RidgeSite[]? piers=null)=>
            Route(null,x,y,tx,ty,parked,piers);

        internal Stack<(int X,int Y)>? Route(Duel? game,double x,double y,int tx,int ty,
            List<(int L,int T,int R,int B)>? parked,RidgeSite[]? piers) =>
            Clear(x,y,x,y) ? Battlefield.Route(x,y,tx,ty,parked,null,sailing,this,
                piers:piers,index:sailingIndex,game:game) : null;

        // A survey fixes the shoreline, bearings and local dimensions. Remember
        // exact anchors only. Occupants and seat knowledge remain caller checks.
        // A full bucket falls back to the survey without allocating or evicting.
        private sealed class DockSample
        {
            public readonly ShoreSite Site;
            public DockSample(ShoreSite site) => Site=site;
        }
        private const int DockBuckets=8,DockWays=4;
        private readonly DockSample?[] docks=new DockSample?[DockBuckets*DockWays];

        public bool TryDock(int x,int y,out ShoreSite site,int reach=0,int? heading=null)
        {
            if(reach!=0 || !heading.HasValue)
                return Contact(x,y,false,reach,out site,heading);
            uint hash=unchecked((uint)x*73856093u ^ (uint)y*19349663u ^ (uint)heading.Value*83492791u);
            int slot=(int)((hash^(hash>>16))&(DockBuckets-1))*DockWays;
            int end=slot+DockWays;
            for(;slot<end;slot++)
            {
                var entry=System.Threading.Volatile.Read(ref docks[slot]);
                if(entry==null) break;
                ref readonly var p=ref entry.Site;
                if(p.X==x && p.Y==y && p.Heading==heading.Value)
                {
                    site=p;
                    return true;
                }
            }
            if(!Contact(x,y,false,0,out site,heading)) return false;
            if(slot<end) System.Threading.Interlocked.CompareExchange(ref docks[slot],new DockSample(site),null);
            return true;
        }
        public bool TryLanding(int x,int y,out ShoreSite site,int reach=0)=>
            Contact(x,y,true,reach,out site);

        // Ground crews and ferry planners sample the same real shores as
        // a pointer. The proposed centre is only a candidate. Revalidate
        // the exact lip, draft and dry approach under the survey's scale.
        public List<ShoreSite> Beaches(int x,int y,bool dock)
        {
            var options=new List<ShoreSite>();
            foreach(var region in Regions) SurveyRegion(region,x,y,dock,options);
            return options;
        }

        private void SurveyRegion(CoastRegionId id,int x,int y,bool dock,List<ShoreSite> options)
        {
            int region=id.Index;
            int margin=dock ? DockFrontHalf : Marine.LandingHalf;
            void Offer((int X,int Y) p)
            {
                ShoreSite site;
                if((dock ? TryDock(p.X,p.Y,out site) : TryLanding(p.X,p.Y,out site)) &&
                    site.Region==region) options.Add(site);
            }
            void Sweep(double projection,int length,Func<int,(int X,int Y)> at)
            {
                int nearest=Math.Clamp((int)Math.Round(projection),margin,length-margin);
                Offer(at(nearest));
                // The slip width is a clearance, not the spacing of
                // usable ramps. A short, level landing between two cliffs
                // can occupy only part of one relief face. Keep the exact
                // requested projection first, then sample both endpoints.
                int spacing=dock ? margin : Math.Min(margin,RidgeMap.ReliefPitch/2);
                int centre=length/2,last=length-margin;
                if(centre!=nearest && (centre-margin)%spacing!=0) Offer(at(centre));
                for(int a=margin;a<=last;a+=spacing)
                    if(a!=nearest) Offer(at(a));
                if(!dock && last!=nearest && last!=centre && (last-margin)%spacing!=0) Offer(at(last));
            }
            foreach(var edge in shores)
            {
                if(edge.Region!=region || edge.Length<2*margin) continue;
                Sweep((y-edge.Y)*edge.DX-(x-edge.X)*edge.DY,edge.Length,
                    a=>(edge.X-edge.DY*a,edge.Y+edge.DX*a));
            }
            foreach(var cut in cuts)
            {
                if(cut.Region!=region || cut.Length<2*margin) continue;
                Sweep(cut.Along(x,y),(int)cut.Length,a=>cut.At(a));
            }
        }

        // Reversing a rounded approach by projecting a second time can
        // land one station away. Undo the same integer displacement and
        // demand the exact berth, even when another shore is nearer.
        internal bool TryRamp(int x,int y,out ShoreSite site)=>
            Contact(x,y,true,Marine.FerryDistance+1,out site,ramp:true);

        // Pointer previews alone may move to the projected lip. Orders
        // always use reach zero and cannot be shifted to a nearby station.
        private bool Contact(int x,int y,bool landing,int reach,out ShoreSite site,int? heading=null,bool ramp=false)
        {
            site=default;
            if(reach<0 || !InBounds(x,y) || heading.HasValue && !DirectiveCodec.Bearing(heading.Value))
                return false;
            long best=(long)reach*reach+1;
            ShoreSite found=default;
            void Offer(int px,int py,int dx,int dy,int region,int cut)
            {
                long u=px-x,v=py-y,d=u*u+v*v;
                if(d>=best) return;
                var p=new ShoreSite(px,py,dx,dy,region,landing ? null : heading??RidgeConvoy.Bearing(dx,dy),scale);
                if(ramp && p.LandingBerth!=(x,y)) return;
                if(landing ? !LandingFits(p,cut) : !DockBearing(p)) return;
                best=d;
                found=p;
            }
            int half=Marine.LandingHalf;
            foreach(var edge in shores)
            {
                int along=(y-edge.Y)*edge.DX-(x-edge.X)*edge.DY;
                if(!landing ? (uint)along>edge.Length : along<half || along>edge.Length-half) continue;
                Offer(edge.X-edge.DY*along,edge.Y+edge.DX*along,edge.DX,edge.DY,edge.Region,-1);
            }
            int radius=Math.Min(reach,Math.Max(Right-Left,Bottom-Top));
            foreach(int id in new RidgeTileRanges.Candidates(cutIndex,x-radius,y-radius,x+radius,y+radius))
            {
                ref readonly var cut=ref cuts[id];
                int dx=cut.EndY-cut.Y,dy=cut.X-cut.EndX;
                int ax=x,ay=y;
                if(ramp)
                {
                    var normal=ShoreSite.Unit(dx,dy);
                    ax-=(int)Math.Round(normal.X*Marine.FerryDistance);
                    ay-=(int)Math.Round(normal.Y*Marine.FerryDistance);
                }
                double along=cut.Along(ax,ay);
                if(landing ? along<half || along>cut.Length-half : along<0 || along>cut.Length) continue;
                var p=reach==0 || ramp ? cut.Lip(cut.AlongX ? ax : ay) : cut.At(along);
                Offer(p.X,p.Y,dx,dy,cut.Region,id);
                // Rounding toward dry land shifts the nearest pointer
                // station by up to one lattice step. The adjacent anchors
                // must still be exact legal contacts using their own span.
                if(reach==0 || ramp || best==0) continue;
                for(int step=-1;step<=1;step+=2)
                {
                    var q=cut.Lip((cut.AlongX ? p.X : p.Y)+step);
                    double distance=cut.Along(q.X,q.Y);
                    if(landing ? distance<half || distance>cut.Length-half : distance<0 || distance>cut.Length) continue;
                    Offer(q.X,q.Y,dx,dy,cut.Region,id);
                }
            }
            site=found;
            return best<=(long)reach*reach;
        }

        private bool LandingFits(ShoreSite p,int contact)
        {
            // The bank chord itself divides the two strips along their
            // shared edge. Do not test a rotated, millimetre-rounded strip
            // against its own edge. All neighbouring cuts remain blockers.
            int half=Marine.LandingHalf;
            var apron=p.Strip(-3000,0,half);
            var slip=p.Strip(1,Marine.LandingDepth,half);
            if(!InBounds(apron.X-apron.HalfX,apron.Y-apron.HalfY) ||
               !InBounds(apron.X+apron.HalfX,apron.Y+apron.HalfY) || OverlapsWater(apron,contact)) return false;
            foreach(int id in new RidgeTileRanges.Candidates(LandIndex,slip.X-slip.HalfX,slip.Y-slip.HalfY,
                slip.X+slip.HalfX,slip.Y+slip.HalfY))
            {
                var box=land[id];
                if(slip.OverlapsBox(box.L,box.T,box.R,box.B)) return false;
            }
            if(OverlapsCut(slip,true,contact:contact)) return false;
            var door=p.Landing;
            foreach(var rock in rocks) if(apron.OverlapsBox(rock.L,rock.T,rock.R,rock.B) ||
                RidgeTileRanges.Meets(Inflate(rock,Clearance),(door.X,door.Y,door.X,door.Y))) return false;
            var start=p.LandingBerth;
            return Dry(door.X,door.Y,Clearance,Clearance) && Navigable(start.X,start.Y);
        }

        // A shore anchor carries a solid bearing on the rear half of the
        // apron. The transfer edge can cantilever over the bank. Require
        // continuous water and draft beneath the actual hull at the slip,
        // never beneath the travel corridor beyond the end of the piers.
        private bool DockBearing(ShoreSite s)
        {
            if(s.Along(s.X+s.DX,s.Y+s.DY)<=0) return false;
            var pier=s.Pier;
            var body=s.Strip(-pier.DryLength,pier.WetLength,pier.DockHalf);
            if(!InBounds(body.X-body.HalfX,body.Y-body.HalfY) ||
               !InBounds(body.X+body.HalfX,body.Y+body.HalfY)) return false;
            var bearing=s.Strip(-pier.DryLength,-pier.DryLength/2,pier.DockHalf);
            if(OverlapsWater(bearing)) return false;
            foreach(var rock in rocks) if(body.OverlapsBox(rock.L,rock.T,rock.R,rock.B)) return false;
            // Shifting the centre cannot make a short or narrow slip fit.
            if(pier.WetLength/2<Marine.HalfLength || pier.SlipHalf<Marine.HalfBeam) return false;
            var slip=s.Strip(pier.BerthDistance-Marine.HalfLength,pier.WetLength,pier.SlipHalf);
            // Depth rises at 3:2 in the first 900 mm off the dry mesh.
            const int setback=DraftSetback;
            int hx=slip.HalfX+setback,hy=slip.HalfY+setback;
            foreach(int id in new RidgeTileRanges.Candidates(LandIndex,slip.X-hx,slip.Y-hy,slip.X+hx,slip.Y+hy))
            {
                var coast=land[id];
                if(slip.OverlapsBox(coast.L-setback,coast.T-setback,coast.R+setback,coast.B+setback)) return false;
            }
            return !OverlapsCut(slip,true,setback);
        }
    }
}
