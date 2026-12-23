#nullable enable
using System;
using System.Threading;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        public const int CoastVersion=11, FlankVersion=12, BightVersion=13;
        public bool Bights=>ProfileOffset==BightOffset;
        public bool Flanks=>ProfileOffset>=FlankOffset;
        public bool Coastal=>ProfileOffset>=CoastOffset;
        public RidgeMarine Marine=>WorldScale ? Scale.Marine : RidgeMarine.Legacy;
        private RidgeCoast? coast;
        // The first terrain assembly creates this once. Physical and reported
        // maps share public contours, never a list of occupied berths.
        public RidgeCoast? Coast=>!Coastal ? null : (Volatile.Read(ref Survey.coast) ??
            PublishGeometry(ref Survey.coast,new RidgeCoast(Survey,WildRange)));

        // Upgrade an accepted Frontier or feeder survey explicitly. Loading or
        // changing the density of an older board cannot add a sea to that board.
        public RidgeMap WithCoast()
        {
            if(Coastal) return this;
            if(!Frontier || Wilds && !FeederWoods)
                throw new InvalidOperationException("Choose a Frontier or feeder survey first.");
            var raw=(int[])plan.Clone();
            raw[Extension]+=(CoastOffset-ProfileOffset)*ShelfVariants;
            return Revised(raw);
        }

        // A distinct public profile preserves the old shoreline on saved
        // surveys even when their density, scale or district size changes.
        public RidgeMap WithFlanks()=>ShoreProfile(FlankOffset);
        public RidgeMap WithBights()=>ShoreProfile(BightOffset);
        private RidgeMap ShoreProfile(int offset)
        {
            if(ProfileOffset>=offset) return this;
            if(!Coastal) throw new InvalidOperationException("Choose a coastal survey first.");
            var raw=(int[])plan.Clone();
            raw[Extension]+=(offset-ProfileOffset)*ShelfVariants;
            return Revised(raw);
        }
    }

    // One public turning disc covers every ship and faction. Preserve
    // surveyed clearances until a resolved sweep exceeds the original
    // allowance. Only that excess shifts stops away from the bank.
    public readonly struct RidgeMarine
    {
        internal readonly int Extra, HalfBeam, HalfLength;
        public int HullRadius=>RidgeCoast.HullRadius+Extra;
        public int Separation=>RidgeFleet.Separation+2*Extra;
        public int StandOff=>RidgeCoast.StandOff+Extra;
        public int FerryDistance=>RidgeCoast.FerryDistance+Extra;
        public int LandingHalf=>Math.Max(RidgeCoast.SlipHalf,HalfBeam);
        public int LandingDepth=>FerryDistance+HalfLength;
        internal static RidgeMarine Legacy=>new(RidgeCoast.HullRadius,RidgeCoast.HullBeam/2,RidgeCoast.HullLength/2);

        internal RidgeMarine(int radius,int halfBeam,int halfLength)
        {
            Extra=Math.Max(0,radius-RidgeCoast.HullRadius);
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

        public RidgePier(RidgeSize size) : this(size,RidgeMarine.Legacy) { }
        private RidgePier(RidgeSize size,RidgeMarine marine)
        {
            if(size.Kind!=Hull.Dock) throw new ArgumentException(nameof(size));
            DockHalf=size.HalfX;
            SlipHalf=(int)Math.Round((double)RidgeCoast.SlipHalf*size.Width/size.SourceWidth);
            DryLength=(int)Math.Round((double)RidgeCoast.DryLength*size.Depth/size.SourceDepth);
            WetLength=2*size.HalfY-DryLength;
            // A long pier can already accommodate a larger turn. Keep its
            // sockets and move only stops short of the required clearance.
            BerthDistance=marine.Extra==0 ? WetLength/2 : Math.Max(WetLength/2,RidgeCoast.BerthDistance+marine.Extra);
            ExitDistance=WetLength+Math.Max(RidgeCoast.ExitDistance-RidgeCoast.WetLength,marine.HullRadius+2);
        }

        public static RidgePier For(bool worldScale,RidgeScaleSnapshot? scale=null)
        {
            scale??=RidgeScale.Default;
            var design=scale.Site(Hull.Dock);
            return worldScale ? new RidgePier(design,scale.Marine) :
                new RidgePier(design.Resized(design.SourceWidth,design.SourceDepth,design.SourceHeight));
        }
    }

    // Absolute millimetres. The outward unit normal is the local +Z of a
    // dock. Starboard becomes world (+X,0,0) when facing due north.
    public readonly struct ShoreSite
    {
        // DX/DY stay the bank normal. The installed axis is independent of
        // the survey and also locates the berth, service stand and launch.
        public readonly int X,Y,DX,DY,Region,Heading;
        public readonly bool WorldScale;
        private readonly RidgeScaleSnapshot? scale;
        public RidgeScaleSnapshot Scale => scale ?? RidgeScale.Default;
        private readonly double east,south;
        internal ShoreSite(int x,int y,int dx,int dy,int region,bool worldScale=false,int? heading=null,
            RidgeScaleSnapshot? scale=null)
        {
            this.scale=scale;
            X=x; Y=y; DX=dx; DY=dy; Region=region;
            WorldScale=worldScale;
            Heading=heading ?? (dx>0 ? RidgeHeading.QuarterTurn : dx<0 ? 3*RidgeHeading.QuarterTurn :
                dy>0 ? RidgeHeading.HalfTurn : 0);
            if(heading.HasValue)
            {
                ref readonly var axis=ref RidgeHeading.At(Heading);
                east=axis.SiteSin;
                south=-axis.SiteCos;
            }
            else { east=dx; south=dy; }
        }
        public (int X,int Y) At(int forward,int lateral=0)=>
            WorldScale ? (X+(int)Math.Round(east*forward-south*lateral),
                          Y+(int)Math.Round(south*forward+east*lateral)) :
                         (X+DX*forward-DY*lateral,Y+DY*forward+DX*lateral);
        public double Along(double x,double y)=>(x-X)*east+(y-Y)*south;
        public double Across(double x,double y)=>(y-Y)*east-(x-X)*south;
        public RidgePier Pier=>RidgePier.For(WorldScale,Scale);
        public (int X,int Y) Service=>At(-Pier.ServiceDistance);
        public (int X,int Y) Berth=>At(Pier.BerthDistance);
        public (int X,int Y) Exit=>At(Pier.ExitDistance);
        public RidgeMarine Marine=>WorldScale ? Scale.Marine : RidgeMarine.Legacy;
        public (int X,int Y) LandingBerth=>At(Marine.FerryDistance);
        public int Step=>WorldScale ? RidgeGangway.StepFor(Scale) :
            RidgeCoast.StepDistance;
        public (int X,int Y) Landing=>At(-Step);
        public (int L,int T,int R,int B) Bounds(int from,int to,int half)
        {
            var a=At(from,-half);
            var b=At(to,half);
            if(WorldScale && Heading%RidgeHeading.QuarterTurn!=0)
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
        private readonly bool worldScale;
        internal ShoreEdge(int x,int y,int dx,int dy,int length,int region,bool worldScale=false,
            RidgeScaleSnapshot? scale=null)
        {
            X=x; Y=y; DX=dx; DY=dy; Length=length; Region=region;
            this.worldScale=worldScale;
            this.scale=scale;
        }
        public ShoreSite At(int along)
        {
            if((uint)along>Length) throw new ArgumentOutOfRangeException(nameof(along));
            return new ShoreSite(X-DY*along,Y+DX*along,DX,DY,Region,worldScale,scale:scale);
        }
    }

    public sealed class RidgeCoast
    {
        public const int Water=-4000, BankHeight=Water+750;
        public const int Apron=100000, Slope=65000, Basin=248000, Reach=Apron+Basin;
        public const int ReturnWidth=156000;
        public const int SeamCount=4, ShoalCount=6;
        public const int DockHalf=12000, DryLength=9000, WetLength=21000, ServiceDistance=11000;
        public const int BerthDistance=WetLength/2, ExitDistance=32000, SlipHalf=5500;
        public const int HullLength=17000, HullBeam=7500, Draft=900;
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
        public int SideEnd=>SideStart+42000;
        public int BaseY => ShelfTop-Apron;

        private readonly (int L,int T,int R,int B)[] land,wet,rocks,islands,sailing;
        // Survey and resolved turning clearance own this immutable prefix.
        // Moving exclusions and seat-specific docks stay outside the index.
        private readonly Battlefield.WallIndex? sailingIndex;
        private readonly (int X,int Y)[] seams=new (int,int)[SeamCount],shoals=new (int,int)[ShoalCount];
        private readonly ShoreEdge[] shores;
        // Owned by the published survey. Only cell membership is quantized.
        internal const int ShoreShift=14; // 16,384 mm
        internal ShoreIndex LandIndex { get; }
        internal ShoreIndex WaterIndex { get; }
        private readonly bool worldScale;
        private readonly RidgeScaleSnapshot scale;
        internal RidgePier Pier { get; }
        internal RidgeMarine Marine { get; }
        public ReadOnlySpan<ShoreEdge> Shores=>shores;
        public ReadOnlySpan<(int L,int T,int R,int B)> Land=>land;
        public ReadOnlySpan<(int L,int T,int R,int B)> WaterBoxes=>wet;
        public ReadOnlySpan<(int L,int T,int R,int B)> Islands=>islands;
        public ReadOnlySpan<(int L,int T,int R,int B)> Rocks=>rocks;
        // Public geology only. Stocks, knowledge and reservations belong to
        // the match. Each pair is ordered west, east irrespective of faction.
        public ReadOnlySpan<(int X,int Y)> Seams=>seams;
        public ReadOnlySpan<(int X,int Y)> Shoals=>shoals;

        internal RidgeCoast(RidgeMap map,Func<int,int,int,int> draw)
        {
            worldScale=map.WorldScale;
            scale=map.Scale;
            Pier=RidgePier.For(worldScale,scale);
            Marine=map.Marine;
            Left=OriginX-map.Margin; Right=OriginX+map.Margin;
            Top=map.Top; ShelfTop=map.ShelfTop;
            Bottom=map.Flanks ? map.Bottom : ShelfTop;
            SideStart=map.LandMargin;
            var boxes=new List<(int L,int T,int R,int B)>();
            var edges=new List<ShoreEdge>();
            var stone=new List<(int,int,int,int)>();
            int Roll(int lane,int min,int max)=>draw(640+lane,min,max);

            // Carve the turns in the public land itself. Keep a working
            // face in each reach and spend its spare length on the two
            // shoulders. Both coast axes use the same bounded construction.
            void Bight(int stream,int[] cuts,int[] levels,Action<int,int,int> emit,
                int[]? homes=null,int fishing=-1,int fishY=0)
            {
                const int berth=DockHalf+500;
                bool side=homes!=null;
                // Reuse cross-sections on both banks. A sounding also marks
                // the lines at +/- Draft in the shared ground and sea grid.
                int origin=side ? SideStart+Roll(stream+14,60000,61100) : Top;
                int pitch=side ? Draft*4 : Draft;
                int axis=side ? Top : Left;
                int Snap(int n)=>origin+(n-origin+Math.Sign(n-origin)*(pitch/2))/pitch*pitch;
                int Align(int n)=>axis+(n-axis+Draft*5/2)/(Draft*5)*(Draft*5);
                int cursor=cuts[0], prior=levels[0];
                for(int i=0;i<levels.Length;i++)
                {
                    int lane=stream+16*i;
                    int l=cuts[i],r=cuts[i+1],level=levels[i];
                    if(side) level=Snap(level);
                    int spare=Math.Max(0,(r-l)/2-berth);
                    int first=Math.Clamp(Align(l+spare*Roll(lane,6100,9900)/10000),l,l+spare);
                    int last=Math.Clamp(Align(r-spare*Roll(lane+1,6100,9900)/10000),r-spare,r);
                    // Protect every possible deployment berth, even those
                    // at empty basins. Also leave the fishing slip intact.
                    bool beach=homes!=null && i>=levels.Length-homes.Length;
                    if(beach)
                    {
                        int centre=homes![i-(levels.Length-homes.Length)];
                        // Trim a headland from its projecting side. At a
                        // recessed beach a longer neighbour would occupy
                        // part of a ferry's turning disc, so retain the
                        // entire old face up to that neighbour.
                        first=levels[i-1]>level ? l : centre-berth;
                        last=i+1<levels.Length && levels[i+1]>level ? r : centre+berth;
                    }
                    if(i==fishing)
                    {
                        first=Math.Min(first,fishY-berth);
                        last=Math.Max(last,fishY+berth);
                    }
                    if(i==0)
                    {
                        // Fold the exposed end of the outer spit back into
                        // the return, instead of a single 60–90 m corner.
                        if(side)
                        {
                            prior=SideStart+Roll(lane+2,14500,23100);
                            first=Align(l+(r-l)*Roll(lane+3,4800,6400)/10000);
                        }
                        else first=l;
                    }
                    if(i==levels.Length-1) last=r;
                    int run=first-cursor,rise=level-prior;
                    int steps=beach ? Math.Min(3,Math.Min(run/1200,Math.Abs(rise)/5700)) :
                        Math.Min(side?3:2,Math.Min(run/2700,Math.Abs(rise)/8700));
                    if(steps==0 && run>22000 && Math.Abs(rise)>=7000) steps=1;
                    if(steps==0) first=cursor;
                    else
                    {
                        int edge=cursor;
                        for(int j=1;j<=steps;j++)
                        {
                            int along=j==steps ? first : cursor+
                                run*(1000*j+Roll(lane+3+j,-200,200))/(1000*steps);
                            if(j!=steps && run>=steps*8000) along=Align(along);
                            int height=prior+rise*(1000*j+Roll(lane+8+j,-200,200))/(1000*(steps+1));
                            emit(edge,along,Snap(height));
                            edge=along;
                        }
                    }
                    emit(first,last,level);
                    cursor=last;
                    prior=level;
                }
            }

            // Column joins have a real seaward face. Trace the perimeter of
            // the union, omitting seams and the cropped sides of the board.
            void Outline(int region,int[] x,int[] north,int[]? south=null)
            {
                // Expose smaller tidal shelves on either shoulder of a
                // headland. Keep the long face for berths. The cut, chart,
                // worker and ship all see the same eroded outline.
                if(map.Bights && south==null)
                {
                    var breaks=new List<int>{x[0]};
                    var front=new List<int>();
                    Bight(3000+region*100,x,north,(_,end,level)=>
                    {
                        breaks.Add(end);
                        front.Add(level);
                    });
                    x=breaks.ToArray();
                    north=front.ToArray();
                }
                else if(map.Flanks)
                {
                    var breaks=new List<int>{x[0]};
                    var front=new List<int>();
                    var back=new List<int>();
                    void Column(int end,int first,int last)
                    {
                        breaks.Add(end);
                        front.Add(first);
                        if(south!=null) back.Add(last);
                    }
                    for(int i=0;i<north.Length;i++)
                    {
                        int l=x[i], r=x[i+1], t=north[i], b=south?[i]??ShelfTop;
                        bool island=south!=null;
                        int width=r-l, offset=90+region*32+i*6;
                        int edge=Math.Min(width/(island ? 4 : 5),Roll(offset,5700,10400));
                        int Rise(int d)=>Math.Min(13400,Math.Max(0,d)*2/5);
                        int Side(int j,bool outer)
                        {
                            if(j<0 || j>=north.Length) return island ? Math.Min(10600,(b-t)/3) : 0;
                            return outer ? Rise(north[j]-t) : island ? Rise(b-south![j]) : 0;
                        }
                        int left=Side(i-1,true),right=Side(i+1,true);
                        int lower=Side(i-1,false),upper=Side(i+1,false);
                        if(left+lower>0) Column(l+edge,t+left,b-lower);
                        if(right+upper>0)
                        {
                            Column(r-edge,t,b);
                            Column(r,t+right,b-upper);
                        }
                        else Column(r,t,b);
                    }
                    x=breaks.ToArray();
                    north=front.ToArray();
                    if(south!=null) south=back.ToArray();
                }
                void Face(int at,int a,int b,int direction)
                {
                    if(a==b) return;
                    edges.Add(new ShoreEdge(at,direction>0?Math.Min(a,b):Math.Max(a,b),
                        direction,0,Math.Abs(b-a),region,worldScale,scale));
                }
                for(int i=0;i<north.Length;i++)
                {
                    int l=x[i],r=x[i+1],t=north[i],b=south?[i]??ShelfTop;
                    boxes.Add((l,t,r,b));
                    edges.Add(new ShoreEdge(l,t,0,-1,r-l,region,worldScale,scale));
                    if(i>0) Face(l,north[i-1],t,north[i-1]<t?1:-1);
                    if(south==null) continue;
                    edges.Add(new ShoreEdge(r,b,0,1,r-l,region,worldScale,scale));
                    if(i==0) Face(l,t,b,-1);
                    else Face(l,south[i-1],b,south[i-1]>b?1:-1);
                    if(i==north.Length-1) Face(r,t,b,1);
                }
            }

            // The tidal inlet is continuous with the old river. The two
            // approaches have the same frontage and resource budget. Switch
            // the leading beach and the windward rock independently of starts.
            int a=Roll(0,60000,74000), b=a+Roll(1,44000,56000);
            int c=SideStart-Roll(2,26500,34000);
            int cape=Roll(3,38000,47000), spit=Roll(4,22000,31000);
            int beach=Roll(5,-4000,3000), cove=Roll(6,6500,12000);
            int wind=Roll(7,0,100)/100;
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int sign=bank==0?-1:1;
                int X(int r)=>OriginX+sign*r;
                var x=new[]{X(RidgeMap.ThirdHalf),X(a),X(b),X(c),X(SideStart)};
                var y=new[]{BaseY-(bank==wind?beach:cove),BaseY-cape,
                    BaseY-(bank==wind?cove:beach),BaseY-spit};
                if(bank==0) { Array.Reverse(x); Array.Reverse(y); }
                Outline(bank,x,y);

                void Rock(int r,int n,int hx,int hy)
                {
                    int cx=X(r), cy=ShelfTop-n;
                    stone.Add((cx-hx,cy-hy,cx+hx,cy+hy));
                }
                // Paired flanking routes down the slope and a screened cape.
                int phase=bank==wind?1:-1;
                Rock(Roll(8,58000,76000),Roll(9,21000,30000)+phase*3600,
                     Roll(10,6400,10800),Roll(11,4200,7300));
                Rock(Roll(12,122000,146000),Roll(13,39000,48000)-phase*3600,
                     Roll(14,5300,9700),Roll(15,7000,11200));
                Rock((a+b)/2,Apron+Roll(16,7600,11300),Roll(17,3200,6100),Roll(18,4000,6300));

                seams[bank]=(X(Roll(19,31200,45300)),ShelfTop-Roll(20,72100,75900));
                shoals[bank]=(X(Roll(23,31000,45800)),BaseY-Roll(24,71500,75900));
                if(!map.Flanks)
                {
                    seams[2+bank]=(X(Roll(21,157000,173000)),ShelfTop-Roll(22,72100,75900));
                    shoals[2+bank]=(X(Roll(25,154000,173000)),BaseY-Roll(26,76500,81400));
                    shoals[4+bank]=(X(Roll(27,22600,40000)),BaseY-Roll(28,207000,225000));
                }
            }

            // A lee passage and an open-water passage run all the way across
            // the survey. No island reaches either lane. Connected side bays
            // admit landings, and the central island has a real sight break.
            int firstIsland=boxes.Count;
            int half=Roll(29,38000,48500), shoulder=Roll(30,13600,21000);
            int top=BaseY-Roll(31,166000,175000), bottom=BaseY-Roll(32,120000,128000);
            int inset=Roll(33,5200,11400);
            Outline(2,new[]{OriginX-half,OriginX-shoulder,OriginX+shoulder,OriginX+half},
                new[]{top+inset,top,top+inset},new[]{bottom-inset,bottom,bottom-inset});
            int middle=(top+bottom)/2;
            stone.Add((OriginX-6500,middle-4200,OriginX+6500,middle+4200));
            int radial=Roll(34,126000,144000), arm=Roll(35,18800,24600);
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int sign=bank==0?-1:1;
                int center=OriginX+sign*radial;
                int t=BaseY-Roll(36,157000,173000);
                int s=BaseY-Roll(37,118000,128000);
                int step=Roll(38,6200,10900);
                int delta=sign*Roll(39,-7000,7000);
                Outline(3+bank,new[]{center-arm,center+delta,center+arm},
                    new[]{t+(bank==wind?step:0),t+(bank==wind?0:step)},
                    new[]{s-(bank==wind?0:step),s-(bank==wind?step:0)});
            }
            islands=boxes.GetRange(firstIsland,boxes.Count-firstIsland).ToArray();
            if(map.Flanks)
            {
                // This closes the sailing chart at the river mouth. On foot
                // the original river, passes and bridges still own this area.
                boxes.Add((OriginX-SideStart,ShelfTop,OriginX+SideStart,Bottom));
                // Keep the first coastal pair at the original working inlet.
                // Both banks get the same sector for each remote shoal, with
                // independent soundings. No new claims, budgets or slot IDs.
                int fleetBay=5+Roll(490,0,300)/100;
                int offshore=Roll(491,50000,SideStart-3000);
                int shelfVein=Roll(492,ShelfTop+34000,SouthY-RidgeMap.Street-16000);
                for(int bank=0;bank<RidgeMap.Banks;bank++)
                {
                    int sign=bank==0?-1:1, key=40+bank*20;
                    int sample=500+bank*8;
                    // Keep the vein and all pickup lanes on the narrowest
                    // 18 m strand, clear of the grade break and through road.
                    seams[2+bank]=(OriginX+sign*(SideEnd+Roll(sample,7200,12300)),
                        shelfVein+Roll(sample+1,-5500,5500));
                    shoals[4+bank]=(OriginX+sign*(offshore+Roll(sample+2,-15000,15000)),
                        BaseY-Roll(sample+3,202000,225000));
                    // The public basin centres leave a usable beach behind
                    // every possible home, independent of the private draw.
                    int home=map.Home(bank).Y, u=map.Pad(Candidate(bank,1)).Y, v=map.Pad(Candidate(bank,2)).Y;
                    int ridge=SouthY-RidgeMap.ShelfEntry;
                    var cuts=new[]{BaseY-spit,BaseY+Roll(key,11000,23000),
                        ShelfTop-Roll(key+1,24000,41000),ShelfTop+Roll(key+2,14000,25000),
                        (ShelfTop+ridge)/2+Roll(key+3,-10000,10000),ridge,MinY,
                        (home+Math.Min(u,v))/2,(home+Math.Max(u,v))/2,Bottom};
                    // Walk the return in rows. Each change of radius exposes
                    // a real cross-shore face. Never expose an internal seam.
                    int inner=OriginX+sign*SideStart,previous=inner;
                    int[]? radii=map.Bights ? new int[cuts.Length-1] : null;
                    for(int i=0;i<cuts.Length-1;i++)
                    {
                        bool point=(i+bank+wind)%2==0;
                        int r=SideStart+(point ? Roll(key+4+i,77000,90000) : Roll(key+4+i,60000,73000));
                        if(i==fleetBay)
                            shoals[2+bank]=(OriginX+sign*(r+Roll(sample+4,35000,46500)),
                                Roll(sample+5,cuts[i]+12500,cuts[i+1]-12500));
                        if(radii!=null)
                        {
                            radii[i]=r;
                            continue;
                        }
                        int t=cuts[i], s=cuts[i+1];
                        // Vary the long uninhabited reaches. The open
                        // beaches behind the three starts stay continuous.
                        if(s-t>64000 && s<=MinY)
                        {
                            int neck=t+(s-t)*(Roll(key+13+i,2800,4700)/100)/100;
                            Return(t,neck,r);
                            int shoal=neck+(s-neck)*2/5;
                            Return(neck,shoal,SideStart+Roll(256+key+i,60400,87600));
                            t=shoal;
                            r=SideStart+Roll(306+key+i,62100,89400);
                        }
                        Return(t,s,r);
                    }
                    if(radii!=null)
                        Bight(3300+bank*160,cuts,radii,Return,
                            new[]{Math.Min(u,v),home,Math.Max(u,v)},fleetBay,shoals[2+bank].Y);
                    void Return(int t,int s,int r)
                    {
                        int x=OriginX+sign*r;
                        boxes.Add((Math.Min(x,inner),t,Math.Max(x,inner),s));
                        int dy=(x-previous)*sign>0 ? -1 : 1;
                        if(previous!=x) edges.Add(new ShoreEdge(dy<0?Math.Min(previous,x):Math.Max(previous,x),t,
                            0,dy,Math.Abs(x-previous),bank,worldScale,scale));
                        edges.Add(new ShoreEdge(x,sign>0?t:s,sign,0,s-t,bank,worldScale,scale));
                        previous=x;
                    }
                }
            }
            shores=edges.ToArray();
            rocks=stone.ToArray();
            land=boxes.ToArray();
            wet=WaterRects(map.Bights);
            LandIndex=new ShoreIndex(this,water:false);
            WaterIndex=new ShoreIndex(this,water:true);
            sailing=new (int,int,int,int)[land.Length];
            for(int i=0;i<land.Length;i++) sailing[i]=Inflate(land[i],Marine.StandOff);
            sailingIndex=Battlefield.WallIndex.Build(sailing);
        }

        private static (int L,int T,int R,int B) Inflate((int L,int T,int R,int B) b,int d)=>
            (b.L-d,b.T-d,b.R+d,b.B+d);

        internal sealed class ShoreIndex
        {
            private readonly RidgeCoast sea;
            private readonly (int L,int T,int R,int B)[] boxes;
            private readonly int stride;
            private readonly int[] offsets,ids;
            internal ReadOnlySpan<int> Offsets=>offsets;
            internal ReadOnlySpan<int> Ids=>ids;

            internal ShoreIndex(RidgeCoast sea,bool water)
            {
                this.sea=sea;
                boxes=water ? sea.wet : sea.land;
                stride=((sea.Right-sea.Left)>>ShoreShift)+1;
                int cells=checked(stride*(((sea.Bottom-sea.Top)>>ShoreShift)+1));
                offsets=new int[cells+1];
                // Count and prefix sum, then fill from each end in reverse
                // source order. The last offset remains the exact ID count.
                IndexShore(null);
                for(int i=1;i<=cells;i++) offsets[i]=checked(offsets[i]+offsets[i-1]);
                ids=new int[offsets[cells]];
                IndexShore(ids);
            }

            private void IndexShore(int[]? rows)
            {
                for(int i=boxes.Length-1;i>=0;i--)
                {
                    var p=boxes[i];
                    int l=(Math.Max(sea.Left,p.L)-sea.Left)>>ShoreShift, r=(Math.Min(sea.Right,p.R)-sea.Left)>>ShoreShift;
                    int t=(Math.Max(sea.Top,p.T)-sea.Top)>>ShoreShift, b=(Math.Min(sea.Bottom,p.B)-sea.Top)>>ShoreShift;
                    for(int j=t;j<=b;j++)
                        for(int k=j*stride+l;k<=j*stride+r;k++)
                            if(rows==null) offsets[k]++;
                            else rows[--offsets[k]]=i;
                }
            }

            internal bool Contains(int x,int y)
            {
                if(!sea.InBounds(x,y)) return false;
                int k=(((y-sea.Top)>>ShoreShift)*stride)+((x-sea.Left)>>ShoreShift);
                for(int i=offsets[k];i<offsets[k+1];i++)
                {
                    var p=boxes[ids[i]];
                    if(x>=p.L && x<=p.R && y>=p.T && y<=p.B) return true;
                }
                return false;
            }

            internal bool Intersects((int L,int T,int R,int B) box)
            {
                foreach(int id in new Candidates(this,box.L,box.T,box.R,box.B))
                    if(Meets(boxes[id],box)) return true;
                return false;
            }

            // Only the first shared cell emits a given feature, so even a
            // full-chart query tests each source row once without scratch.
            internal struct Candidates
            {
                private readonly ShoreIndex index;
                private readonly int l,t,r,b;
                private int x,y,next,end;
                public int Current { get; private set; }
                public Candidates(ShoreIndex index,int left,int top,int right,int bottom)
                {
                    this.index=index;
                    var sea=index.sea;
                    if(left>right || top>bottom || left>sea.Right || right<sea.Left ||
                       top>sea.Bottom || bottom<sea.Top)
                    {
                        l=t=x=y=next=end=0; r=b=-1; Current=0;
                        return;
                    }
                    l=(Math.Max(sea.Left,left)-sea.Left)>>ShoreShift;
                    t=(Math.Max(sea.Top,top)-sea.Top)>>ShoreShift;
                    r=(Math.Min(sea.Right,right)-sea.Left)>>ShoreShift;
                    b=(Math.Min(sea.Bottom,bottom)-sea.Top)>>ShoreShift;
                    x=l-1; y=t; next=end=0; Current=0;
                }
                public Candidates GetEnumerator()=>this;
                public bool MoveNext()
                {
                    while(true)
                    {
                        while(next<end)
                        {
                            int id=index.ids[next++];
                            var p=index.boxes[id];
                            if(x>l && p.L<index.sea.Left+(x<<ShoreShift) ||
                               y>t && p.T<index.sea.Top+(y<<ShoreShift)) continue;
                            Current=id;
                            return true;
                        }
                        if(++x>r) { x=l; y++; }
                        if(y>b || l>r) return false;
                        int k=y*index.stride+x;
                        next=index.offsets[k];
                        end=index.offsets[k+1];
                    }
                }
            }
        }

        // Exact inclusive millimetre complement. Islands are accessible on
        // foot only after a real landing. These water boxes never block sight.
        private (int,int,int,int)[] WaterRects(bool compact)
        {
            var pieces=new List<(int L,int T,int R,int B)>{(Left,Top,Right,Bottom)};
            foreach(var b in land)
            {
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
            // Saved surveys retain their original wall order.
            if(compact)
            {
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
            }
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
        private static bool Meets((int L,int T,int R,int B) p,(int L,int T,int R,int B) q)=>
            p.L<=q.R && p.R>=q.L && p.T<=q.B && p.B>=q.T;
        private bool InBounds(int x,int y)=>x>=Left && x<=Right && y>=Top && y<=Bottom;
        // A whole rectangle inside open water is level. Any land row
        // touching the closed bounds requires the ordinary height samples.
        internal bool OpenWater(int l,int t,int r,int b)=>
            InBounds(l,t) && InBounds(r,b) && !LandIndex.Intersects((l,t,r,b));

        public bool Wet(int x,int y)=>InBounds(x,y) && !LandIndex.Contains(x,y);

        internal bool OverlapsWater(in RidgeSite site)
        {
            foreach(int id in new ShoreIndex.Candidates(WaterIndex,site.X-site.HalfX,site.Y-site.HalfY,
                site.X+site.HalfX,site.Y+site.HalfY))
            {
                var w=wet[id];
                if(site.OverlapsBox(w.L,w.T,w.R,w.B)) return true;
            }
            return false;
        }

        public bool Dry(int x,int y,int halfX,int halfY)
        {
            if(halfX<0 || halfY<0 || x<Left+(long)halfX || x>Right-(long)halfX ||
               y<Top+(long)halfY || y>MaxY-(long)halfY) return false;
            return !WaterIndex.Intersects((x-halfX,y-halfY,x+halfX,y+halfY));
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
            foreach(int id in new ShoreIndex.Candidates(LandIndex,x-d+1,y-d+1,x+d-1,y+d-1))
            {
                var p=land[id];
                d=Math.Min(d,Math.Max(Math.Max(p.L-x,x-p.R),Math.Max(p.T-y,y-p.B)));
                if(d<=0) return 0;
            }
            return Sounding(d);
        }
        public int Grade(int x,int y)
        {
            if(Wet(x,y)) return Water;
            int ground=Bottom!=ShelfTop ? RidgeMap.InlandGrade(x,y,true,true) : RidgeMap.ShelfRise;
            int distance=Math.Clamp(ShelfTop-y,0,Slope);
            int elevation=ground-(ground-BankHeight)*distance/Slope;
            if(Bottom==ShelfTop) return elevation;
            int radial=Math.Clamp(Math.Abs(x-OriginX),SideStart,SideEnd);
            int side=ground-(ground-BankHeight)*(radial-SideStart)/(SideEnd-SideStart);
            return Math.Min(elevation,side);
        }
        public int Bed(int x,int y)=>Wet(x,y)?Water-Depth(x,y):Grade(x,y);

        private bool Bound(double x,double y)=>x>=Left+Marine.StandOff && x<=Right-Marine.StandOff &&
            y>=Top+Marine.StandOff && y<=Bottom-Marine.StandOff;
        // On the integer lattice a point against a half-mm expanded clip
        // is equivalent to its closed turning square against original land.
        // Fractional positions and sweeps still pass through exact clipping.
        public bool Navigable(int x,int y)
        {
            int r=Marine.StandOff;
            return Bound(x,y) && OpenWater(x-r,y-r,x+r,y+r);
        }
        public bool Clear(double x,double y,double tx,double ty)=>
            Bound(x,y) && Bound(tx,ty) && Battlefield.Clear(sailing,x,y,tx,ty,index:sailingIndex);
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
            if(!worldScale || reach!=0 || !heading.HasValue)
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

        // For a pointer preview only, reach allows projection perpendicular
        // to the bank. The committed order uses reach zero at the exact lip.
        private bool Contact(int x,int y,bool landing,int reach,out ShoreSite site,int? heading=null)
        {
            site=default;
            if(reach<0 || !InBounds(x,y) || worldScale && heading.HasValue && !DirectiveCodec.Bearing(heading.Value))
                return false;
            var pier=Pier;
            int half=landing?Marine.LandingHalf:pier.DockHalf, dry=landing?3000:pier.DryLength;
            long best=(long)reach+1;
            foreach(var edge in shores)
            {
                int dx=x-edge.X,dy=y-edge.Y;
                int along=dy*edge.DX-dx*edge.DY;
                if(worldScale && !landing ? (uint)along>edge.Length : along<half || along>edge.Length-half) continue;
                int distance=Math.Abs(dx*edge.DX+dy*edge.DY);
                if(distance>=best) continue;
                var p=edge.At(along);
                if(worldScale && !landing)
                {
                    p=new ShoreSite(p.X,p.Y,p.DX,p.DY,p.Region,true,heading,scale);
                    if(!DockBearing(p)) continue;
                    site=p;
                    best=distance;
                    continue;
                }
                var apron=p.Bounds(-dry,0,half);
                var slip=p.Bounds(1,worldScale ? Marine.LandingDepth : pier.WetLength,half);
                if(apron.L<Left || apron.R>Right || apron.T<Top || apron.B>Bottom) continue;
                if(WaterIndex.Intersects(apron)) continue;
                bool fits=true;
                foreach(var box in land) if(Meets(box,slip)) { fits=false;break; }
                var door=landing?p.Landing:p.Service;
                foreach(var rock in rocks) if(Meets(rock,apron) ||
                    Meets(Inflate(rock,Clearance),(door.X,door.Y,door.X,door.Y))) { fits=false;break; }
                var start=landing?p.LandingBerth:p.Berth; var end=p.Exit;
                if(!fits || !Dry(door.X,door.Y,Clearance,Clearance) ||
                   !(worldScale ? Navigable(start.X,start.Y) : Clear(start.X,start.Y,end.X,end.Y))) continue;
                site=p;
                best=distance;
            }
            return best<=reach;
        }

        // A shore anchor carries a solid bearing on the rear half of the
        // apron. The transfer edge can cantilever over the bank. Require
        // continuous water and draft beneath the actual hull at the slip,
        // never beneath the travel corridor beyond the end of the piers.
        private bool DockBearing(ShoreSite s)
        {
            if(s.Along(s.X+s.DX,s.Y+s.DY)<=0) return false;
            var pier=s.Pier;
            RidgeSite Strip(int from,int to,int half)
            {
                var p=s.At((from+to)/2);
                return new RidgeSite(0,0,Hull.Dock,p.X,p.Y,half,(to-from+1)/2,s.Heading,true,scale);
            }
            var body=Strip(-pier.DryLength,pier.WetLength,pier.DockHalf);
            if(!InBounds(body.X-body.HalfX,body.Y-body.HalfY) ||
               !InBounds(body.X+body.HalfX,body.Y+body.HalfY)) return false;
            var bearing=Strip(-pier.DryLength,-pier.DryLength/2,pier.DockHalf);
            if(OverlapsWater(bearing)) return false;
            foreach(var rock in rocks) if(body.OverlapsBox(rock.L,rock.T,rock.R,rock.B)) return false;
            // Shifting the centre cannot make a short or narrow slip fit.
            if(pier.WetLength/2<Marine.HalfLength || pier.SlipHalf<Marine.HalfBeam) return false;
            var slip=Strip(pier.BerthDistance-Marine.HalfLength,pier.WetLength,pier.SlipHalf);
            // Depth rises at 3:2 in the first 900 mm off the dry mesh.
            int setback=(Draft*2+2)/3;
            foreach(var coast in land)
                if(slip.OverlapsBox(coast.L-setback,coast.T-setback,coast.R+setback,coast.B+setback)) return false;
            return true;
        }
    }
}
