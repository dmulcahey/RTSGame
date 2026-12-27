#nullable enable
using System;
using System.Threading;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        public const int CoastVersion=11, FlankVersion=12, BightVersion=13, ReliefVersion=14, CapeVersion=15, HeadlandVersion=16;
        public const int GullyVersion=17, OutcropVersion=18, ForelandVersion=19, TerraceVersion=20, FoldVersion=21;
        public const int EstuaryVersion=22;
        public bool Estuary=>ProfileOffset==EstuaryOffset;
        public bool Folded=>ProfileOffset==FoldOffset || Estuary;
        public bool Terraces=>ProfileOffset==TerraceOffset || Folded;
        public bool Foreland=>ProfileOffset==ForelandOffset || Terraces;
        public bool Outcrops=>ProfileOffset==OutcropOffset || Foreland;
        public bool Gullies=>ProfileOffset==GullyOffset || Outcrops;
        public bool Headlands=>ProfileOffset==HeadlandOffset || Gullies;
        public bool Capes=>ProfileOffset==CapeOffset || Headlands;
        public bool Relief=>ProfileOffset is ReliefInlandOffset or ReliefCoastOffset || Capes;
        public bool Bights=>ProfileOffset is BightOffset or ReliefCoastOffset || Capes;
        public bool Flanks=>ProfileOffset==FlankOffset || Bights;
        public bool Coastal=>ProfileOffset==CoastOffset || Flanks;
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
            return WithProfile(Relief ? ReliefCoastOffset : CoastOffset);
        }

        public RidgeMap WithRelief()
        {
            if(Relief) return this;
            if(!FeederWoods) throw new InvalidOperationException("Choose a feeder or coastal survey first.");
            return WithProfile(Coastal ? ReliefCoastOffset : ReliefInlandOffset);
        }

        // A distinct public profile preserves the old shoreline on saved
        // surveys even when their density, scale or district size changes.
        public RidgeMap WithFlanks()=>ShoreProfile(FlankOffset);
        public RidgeMap WithBights()=>ShoreProfile(BightOffset);
        public RidgeMap WithCapes()=>ShoreProfile(CapeOffset);
        public RidgeMap WithHeadlands()=>ShoreProfile(HeadlandOffset);
        public RidgeMap WithGullies()=>ShoreProfile(GullyOffset);
        public RidgeMap WithOutcrops()=>ShoreProfile(OutcropOffset);
        public RidgeMap WithForeland()=>ShoreProfile(ForelandOffset);
        public RidgeMap WithTerraces()=>ShoreProfile(TerraceOffset);
        public RidgeMap WithFolds()=>ShoreProfile(FoldOffset);
        public RidgeMap WithEstuary()=>ShoreProfile(EstuaryOffset);
        private RidgeMap ShoreProfile(int offset)
        {
            if(!Coastal) throw new InvalidOperationException("Choose a coastal survey first.");
            return ProfileOffset>=offset ? this : WithProfile(offset);
        }

        private RidgeMap WithProfile(int offset)
        {
            if(ProfileOffset==offset) return this;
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

    public sealed partial class RidgeCoast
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
        public int SideEnd=>SideStart+SideRun;
        public int BaseY => ShelfTop-Apron;

        private readonly (int L,int T,int R,int B)[] land,wet,rocks,sailing;
        private readonly int firstIsland;
        private readonly Dictionary<int,int>? islandRows;
        private readonly RidgeMap? relief;
        private readonly int[] components;
        private readonly bool divided;
        // Survey and resolved turning clearance own this immutable prefix.
        // Moving exclusions and seat-specific docks stay outside the index.
        private readonly Battlefield.WallIndex? sailingIndex;
        private readonly (int X,int Y)[] seams=new (int,int)[SeamCount],shoals=new (int,int)[ShoalCount];
        private readonly ShoreEdge[] shores;
        // Owned by the published survey. Only cell membership is quantized.
        internal RidgeTileRanges LandIndex { get; }
        internal RidgeTileRanges WaterIndex { get; }
        private readonly bool worldScale;
        private readonly RidgeScaleSnapshot scale;
        internal RidgePier Pier { get; }
        internal RidgeMarine Marine { get; }
        public ReadOnlySpan<ShoreEdge> Shores=>shores;
        public ReadOnlySpan<(int L,int T,int R,int B)> Land=>land;
        public ReadOnlySpan<(int L,int T,int R,int B)> WaterBoxes=>wet;
        public ReadOnlySpan<(int L,int T,int R,int B)> Islands=>land.AsSpan(firstIsland,components.Length);
        public ReadOnlySpan<(int L,int T,int R,int B)> Rocks=>rocks;
        // Public geology only. Stocks, knowledge and reservations belong to
        // the match. Each pair is ordered west, east irrespective of faction.
        public ReadOnlySpan<(int X,int Y)> Seams=>seams;
        public ReadOnlySpan<(int X,int Y)> Shoals=>shoals;

        internal RidgeCoast(RidgeMap map,Func<int,int,int,int> draw)
        {
            if(map.Relief)
            {
                relief=map;
                islandRows=new Dictionary<int,int>();
            }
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

            // A working face fixes a station. Between them the exposed and
            // sheltered sides use different lengths and different secondary
            // forms. Each chord of the cubic profile owns a surveyed half
            // cell. Ship, worker, sight and the rendered mesh share it.
            var contours=new List<ShoreCut>();
            if(map.Relief)
            {
                if(map.Headlands) spurs=new Spur[RidgeMap.Banks];
                northern=new Shoulder(OriginX-SideStart,OriginX+SideStart,map.Estuary);
                western=new Shoulder(ShelfTop,Bottom,map.Estuary);
                eastern=new Shoulder(ShelfTop,Bottom,map.Estuary);
            }
            int wind=Roll(7,0,100)/100;
            const int workingHalf=DockHalf+500;
            // On an estuary the headland on one flank shelters a drowned
            // valley on the other. Sample the same longshore current at the
            // river, the two outer capes and the island bars. None of these
            // choices depend on where a player or a dock will be placed.
            int shelter=map.Estuary ? Roll(4210,0,100)/100 : 0;
            int tide=map.Estuary ? Roll(4211,-4900,4900) : 0;

            void Arc(int key,int a,int ha,int b,int hb,Action<int,int,int,int> strip)
            {
                int length=b-a,rise=hb-ha;
                if(length<=0) throw new InvalidOperationException("Overlapping shore stations.");
                int along=a,level=ha;
                int n=length+Math.Abs(rise)>42000 ? 5 : 3;
                // Short facets across bedding, long sweeps along the lee
                // slope. Preserve monotonicity so the authority and the sea
                // triangulation partition each inlet without overlapping.
                if(map.Estuary) n=Math.Clamp((length+Math.Abs(rise)+4700)/9400,2,10);
                for(int i=1;i<n;i++)
                {
                    int t=10000*i/n+Roll(key+i,-500,500);
                    int at=a+(int)((long)length*t/10000);
                    int u=t;
                    if(map.Estuary)
                    {
                        int sweep=Roll(10000+key,-4700,4700);
                        u+=(int)((long)t*(10000-t)*sweep/100000000);
                    }
                    int y=ha+(int)((long)rise*u*u*(30000-2*u)/1000000000000L);
                    if(at<=along || at>=b || y==level || y==hb) continue;
                    strip(along,level,at,y);
                    along=at;
                    level=y;
                }
                strip(along,level,b,hb);
            }

            // The tide flares asymmetrically below the existing river grade.
            // At its toe both walls meet the original 20 m crossing channel.
            void Mouth(int bank,int radius,int lip)
            {
                int sign=bank==0 ? -1 : 1,key=3740+bank*16;
                int rim=OriginX+sign*radius;
                int toe=ShelfTop-Slope-Draft;
                int length=toe-lip,gap=radius-RidgeMap.ThirdHalf;
                int x=rim,y=lip;
                void Bend(int next,int at)
                {
                    int u=OriginX+sign*(RidgeMap.ThirdHalf+next),v=lip+at;
                    int inner=sign<0 ? Math.Min(x,u) : Math.Max(x,u);
                    if(inner!=rim) boxes.Add((Math.Min(inner,rim),y,Math.Max(inner,rim),v));
                    contours.Add(sign<0 ? new ShoreCut(x,y,u,v,bank) : new ShoreCut(u,v,x,y,bank));
                    x=u; y=v;
                }
                bool bar=bank==wind;
                Bend(gap*Roll(key,5600,7400)/10000,length/42);
                Bend(gap*Roll(key+1,2100,3900)/10000,length*Roll(key+2,1400,2400)/10000);
                Bend(gap*Roll(key+3,900,1800)/10000,length*Roll(key+4,3400,4100)/10000);
                Bend(gap*(bar ? Roll(key+5,2900,4600) : Roll(key+5,200,700))/10000,
                    length*Roll(key+6,5900,7100)/10000);
                Bend(gap*(bar ? Roll(key+7,800,1800) : Roll(key+7,1200,2000))/10000,
                    length*Roll(key+8,8300,8900)/10000);
                Bend(0,length);
                boxes.Add((Math.Min(x,rim),toe,Math.Max(x,rim),ShelfTop));
            }

            void NorthProfile(int bank,int[] x,int[] north)
            {
                bool west=bank==0,exposed=bank==wind;
                int key=3000+bank*100;
                int X(int r)=>OriginX+(west ? -r : r);
                int At(int i)=>Math.Abs(x[west ? x.Length-1-i : i]-OriginX);
                int Lip(int i)=>north[west ? north.Length-1-i : i];
                void Strip(int a,int t,int b,int u)
                {
                    northern!.Trace(X(a),ShelfTop-t,X(b),ShelfTop-u);
                    if(west) Section(bank,X(b),u,ShelfTop,X(a),t,ShelfTop,false);
                    else Section(bank,X(a),t,ShelfTop,X(b),u,ShelfTop,false);
                }
                int mouth=map.Estuary ? (exposed ? Roll(key,23100,27000) : Roll(key,14000,17900)) :
                    exposed ? Roll(key,23300,26700) : Roll(key,15000,17900);
                int along=mouth,level=Lip(0);
                // Let the river eat into the end of the landing. The dry
                // working frontage begins beyond a sloping, flared throat.
                // Keep the bend below the original crossing grade and the
                // mineral pickup lane above it clear on both sides.
                if(map.Estuary)
                    level+=exposed ? Roll(key+70,7200,12300) : Roll(key+70,10400,16200);
                Mouth(bank,mouth,level);
                void To(int r,int y,int offset)
                {
                    Arc(key+offset,along,level,r,y,Strip);
                    along=r; level=y;
                }
                void Face(int end)
                {
                    Strip(along,level,end,level);
                    along=end;
                }
                if(map.Estuary)
                {
                    // Three surveyed work sites, separated by tidal cuts.
                    // The central one straddles the exposed ridge of rock.
                    // Only working faces stay straight. The long spit and
                    // the highest bluff need not occur on the same shore.
                    int bed=(At(1)+At(2))/2;
                    int last=SideStart-2*workingHalf;
                    int station=bed+Roll(key+1,-4200,4200);
                    int inside=station-workingHalf;
                    int high=BaseY-(bank==shelter ? Roll(key+2,25200,34100) : Roll(key+2,36800,49600))-tide;
                    int spare=inside-along-2*workingHalf;
                    int turn=Math.Min(spare*2/3,Roll(key+71,6800,12900));
                    To(mouth+turn,Lip(0),72);
                    Face(along+2*workingHalf);
                    int run=inside-along;
                    if(run>16000)
                    {
                        int nose=along+run*Roll(key+3,2100,5400)/10000;
                        int bluff=exposed ? Roll(key+4,5500,11000) : -Roll(key+4,9200,18100);
                        To(nose,BaseY+bluff,10);
                    }
                    To(inside,high,20);
                    Face(station+workingHalf);
                    run=last-along;
                    // A drowned channel and a long eroding promontory.
                    // Vary the station of the bay, not just the heights of
                    // a repeated row of peaks. Hold the outer working lip.
                    int throat=along+run*(bank==shelter ? Roll(key+5,3600,5100) : Roll(key+5,5900,7400))/10000;
                    int inlet=BaseY+(bank==shelter ? Roll(key+6,16700,24400) : Roll(key+6,5200,14100));
                    if(bank!=shelter)
                    {
                        int shelf=along+(throat-along)*Roll(key+7,3900,5600)/10000;
                        To(shelf,high+Roll(key+8,4600,12700),30);
                    }
                    To(throat,inlet,40);
                    if(bank==shelter && last-throat>34000)
                        To(throat+(last-throat)*2/5,inlet-Roll(key+9,4300,15200),50);
                    To(last,Lip(3),60);
                    Face(SideStart);
                    return;
                }
                // Keep a level inlet and working cape on both banks. The
                // wave-cut point runs out beyond the screened rock, while
                // the lee cape turns before it into a broader embayment.
                Face(exposed ? Roll(key+1,53400,55400) : Roll(key+1,44900,48400));
                int ridge=(At(1)+At(2))/2;
                int quay=SideStart-((SideStart-At(3))/2+workingHalf);
                if(exposed)
                {
                    int centre=Math.Min(quay-38000,ridge+Roll(key+2,33100,49100));
                    int knuckle=Math.Min(centre-workingHalf-11000,ridge-Roll(key+3,5100,10800));
                    To(knuckle,BaseY-Roll(key+4,22300,28400),10);
                    To(centre-workingHalf,BaseY-Roll(key+5,49800,55900),20);
                    Face(centre+workingHalf);
                    int run=quay-along;
                    if(run>42000)
                        To(along+run*Roll(key+6,4900,6600)/10000,BaseY+Roll(key+7,1900,7200),30);
                    else
                        To(along+run*Roll(key+6,3900,5700)/10000,BaseY-Roll(key+7,31600,38800),30);
                }
                else
                {
                    int centre=Math.Max(72900,ridge-Roll(key+2,21500,34300));
                    To(centre-workingHalf,BaseY-Roll(key+3,27500,35100),10);
                    Face(centre+workingHalf);
                    int shoulder=Math.Max(along+7800,ridge+Roll(key+4,6100,12200));
                    To(shoulder,BaseY-Roll(key+5,20500,25500),20);
                    int run=quay-along,start=along;
                    if(run>69000)
                    {
                        To(start+run*Roll(key+6,2100,2600)/10000,BaseY+Roll(key+7,1900,8000),30);
                        To(start+run*Roll(key+8,4500,5600)/10000,BaseY-Roll(key+9,4100,10200),40);
                        To(start+run*Roll(key+50,6900,7800)/10000,BaseY+Roll(key+51,7700,13900),50);
                    }
                    else To(start+run*Roll(key+6,4600,6100)/10000,BaseY+Roll(key+7,3800,11200),30);
                }
                To(quay,Lip(3),60);
                Face(SideStart);
            }

            void ReturnProfile(int bank,int[] stations,int[] levels,int[] homes,int fishing,int fishY,
                Action<int,int,int,int> strip)
            {
                int stream=3300+bank*160;
                bool exposed=bank==wind;
                int along=stations[0],radius=SideStart;
                for(int i=0;i<levels.Length;i++)
                {
                    int lane=stream+i*16;
                    int l=stations[i],r=stations[i+1],level=levels[i];
                    int home=i-(levels.Length-homes.Length);
                    bool work=home>=0 || i==fishing || i==(exposed ? 2 : 3);
                    int centre=home>=0 ? homes[home] : i==fishing ? fishY :
                        l+(r-l)*Roll(lane,3700,6800)/10000;
                    int first=work ? centre-workingHalf : centre;
                    int last=work ? centre+workingHalf : centre;
                    if(home>=0 && i==fishing)
                    {
                        first=Math.Min(first,fishY-workingHalf);
                        last=Math.Max(last,fishY+workingHalf);
                    }
                    if(!map.Estuary && i==levels.Length-1) last=r;
                    if(i!=fishing && home<0)
                    {
                        // Preserve the surveyed ore strip, ship turning
                        // clearance and rear deployment sectors. Exposed
                        // points turn earlier and shelter a longer inlet.
                        bool outer=exposed ? i==0 || i==3 || i==5 : i==1 || i==4;
                        level=SideStart+(outer ? Roll(lane+1,92300,109000) : Roll(lane+1,60400,74400));
                        if(map.Estuary)
                        {
                            // A divide runs into the sea on one bank, a
                            // flooded basin opens on the other. Stay beyond
                            // the shared side slope, the ore loading road
                            // and the fairway for a fully loaded hull.
                            // Follow a drainage basin across several
                            // stations. The other bank has a broad spur
                            // opposite the channel and erodes from behind.
                            bool lee=bank==shelter;
                            int reach=(i,lee) switch
                            {
                                (0,true)=>Roll(lane+1,82200,101400),
                                (0,false)=>Roll(lane+1,79300,90100),
                                (1,true)=>Roll(lane+1,91600,108300),
                                (1,false)=>Roll(lane+1,67100,75800),
                                (2,true)=>Roll(lane+1,80600,92200),
                                (2,false)=>Roll(lane+1,45800,56600),
                                (3,true)=>Roll(lane+1,54300,69800),
                                (3,false)=>Roll(lane+1,69400,93700),
                                (4,true)=>Roll(lane+1,46100,57700),
                                (4,false)=>Roll(lane+1,99600,114300),
                                (_,true)=>Roll(lane+1,64100,83900),
                                _=>Roll(lane+1,88300,95800)
                            };
                            if(work) reach=Math.Min(reach,ReturnWidth-Pier.ExitDistance-Marine.StandOff-Draft);
                            int vein=seams[2+bank].Y;
                            if(vein>=l-DockHalf && vein<=r+DockHalf) reach=Math.Max(reach,SideRun+2*DockHalf);
                            level=SideStart+reach;
                        }
                    }
                    if(i==0)
                    {
                        int run=first-along,rise=level-radius;
                        int a=along+run/8,b=along+run*2/5,c=along+run*7/10;
                        int u=radius+rise*Roll(lane+2,3200,4300)/10000;
                        int v=radius+rise*Roll(lane+3,6100,7500)/10000;
                        int w=radius+rise*Roll(lane+4,8600,9200)/10000;
                        if(map.Capes)
                        {
                            // The first return runs mostly across the bank.
                            // Follow the radius here so short chords can
                            // resolve a point, an eroded cove and its far
                            // shoulder. Rejoin the original approach at b.
                            // Leave the entire working face and its rear
                            // bearing in place, including the lee corner.
                            long tilt=0;
                            void Across(int x,int t,int z,int s)
                            {
                                strip(t,x,s,z);
                                // Every chord lies seaward of the steepest
                                // line from the quay end through a vertex.
                                if(spurs!=null)
                                    tilt=Math.Max(tilt,((s-along)*Unit+z-radius-1)/(z-radius));
                            }
                            int point=radius+(exposed ? DryLength : DockHalf);
                            int lip=along+(a-along)*(point-radius)/(2*(u-radius));
                            int hollow=point+Math.Min(DryLength,(u-point)*2/3);
                            int depth=Math.Min(DryLength/2,(b-along)*(exposed ? 5 : 7)/10);
                            Arc(lane+4,radius,along,point,lip,Across);
                            Arc(lane+8,point,lip,hollow,along+depth,Across);
                            Arc(lane+11,hollow,along+depth,v,b,Across);
                            if(spurs!=null)
                                spurs[bank]=new Spur(along,tilt,(point+hollow)/2-radius,
                                    Math.Min(v-radius,SideRun),map.Gullies);
                        }
                        else
                        {
                            strip(along,radius,a,u);
                            strip(a,u,b,v);
                        }
                        strip(b,v,c,w);
                        // Ease the last radial reach into the return.
                        // One unit outward per three alongshore avoids a
                        // hooked tip without moving either working face.
                        int shoulder=(first-c)/2;
                        int tip=level-shoulder/3;
                        strip(c,w,first-shoulder,tip);
                        strip(first-shoulder,tip,first,level);
                    }
                    else
                    {
                        // One secondary point or pool can interrupt a long
                        // valley. Never introduce a step between two berths.
                        int span=first-along;
                        if(span>56000 || span>36000 && Math.Abs(radius-level)<15000 && home<0)
                        {
                            int at=along+span*Roll(lane+2,3500,6700)/10000;
                            int bar=SideStart+((radius+level)/2>SideStart+81000 ?
                                Roll(lane+3,60800,71500) : Roll(lane+3,84600,103000));
                            int room=span*2/5,centreRadius=(radius+level)/2;
                            bar=Math.Clamp(bar,centreRadius-room,centreRadius+room);
                            if(map.Estuary)
                            {
                                // Fragment the long slope, without forcing
                                // a second cape between every pair of docks.
                                int drift=Math.Min(span/5,2*DryLength);
                                bar=radius+(level-radius)*(at-along)/span+Roll(lane+3,-drift,drift);
                                bar=Math.Clamp(bar,SideEnd+Draft,SideStart+ReturnWidth-Pier.ExitDistance-Marine.StandOff-Draft);
                                if(Math.Abs(at-seams[2+bank].Y)<2*DockHalf)
                                    bar=Math.Max(bar,SideEnd+2*DockHalf);
                            }
                            Arc(lane+4,along,radius,at,bar,strip);
                            along=at; radius=bar;
                        }
                        Arc(lane+10,along,radius,first,level,strip);
                    }
                    if(last>first) strip(first,level,last,level);
                    along=last; radius=level;
                    if(map.Estuary && i==levels.Length-1 && r>last)
                    {
                        // Turn the rear beach toward the uplands beyond
                        // the last slip, instead of extruding its seawall.
                        int sweep=Math.Min(level-SideStart-SideRun-Draft,(r-last)*(exposed ? 3 : 2)/2);
                        Arc(lane+8,last,level,r,level-sweep,strip);
                    }
                }
            }

            void Section(int region,int l,int t,int b,int r,int u,int v,bool island)
            {
                boxes.Add((l,Math.Max(t,u),r,Math.Min(b,v)));
                if(t==u) edges.Add(new ShoreEdge(l,t,0,-1,r-l,region,worldScale,scale));
                else contours.Add(new ShoreCut(l,t,r,u,region));
                if(!island) return;
                if(b==v) edges.Add(new ShoreEdge(r,b,0,1,r-l,region,worldScale,scale));
                else contours.Add(new ShoreCut(r,v,l,b,region));
            }

            // Keep the central rock and real landing stations, with a long
            // lee arm and a shorter, broken seaward face. Each wing has its
            // own line of strike within the two open shipping corridors.
            void IslandProfile(int region,int[] x,int[] north,int[] south)
            {
                int key=3900+region*80;
                int left=x[0],right=x[x.Length-1];
                int t=Math.Min(north[0],north[1]),b=Math.Max(south[0],south[1]);
                bool central=region==2;
                int direction=(region+wind)%2==0 ? 1 : -1;
                int mid=(left+right)/2;
                if(!central)
                {
                    int shift=direction*Roll(key,8000,17000);
                    mid+=shift; left+=shift; right+=shift;
                    int set=direction*Roll(key+1,4400,9100);
                    t=Math.Max(BaseY-180000,t+set);
                    b=Math.Min(BaseY-106000,b+set);
                }
                int beach=central ? workingHalf : SlipHalf+900;
                Section(region,mid-beach,t,b,mid+beach,t,b,true);
                for(int sign=-1;sign<=1;sign+=2)
                {
                    int lane=key+(sign<0 ? 10 : 30);
                    bool tail=sign==direction;
                    int extra=tail ? Roll(lane,5500,13300) : Roll(lane,-4200,1300);
                    int tip=(sign<0 ? left : right)+sign*extra;
                    if(!central && sign*(mid-OriginX)<0)
                    {
                        // The inward arm must leave the central island's
                        // actual bill clear by a full loaded turning width.
                        int stop=2*(StandOff+Battlefield.CornerPad);
                        foreach(var cape in contours)
                            if(cape.Region==2)
                                tip=sign<0 ? Math.Max(tip,cape.X+stop) : Math.Min(tip,cape.X-stop);
                    }
                    int y=t+(b-t)*(tail ? Roll(lane+1,6600,8100) : Roll(lane+1,2100,3900))/10000;
                    int start=mid+sign*beach;
                    int at=start,a=t,z=b;
                    void Turn(int step,int high,int low)
                    {
                        int next=start+(tip-start)*step/10000;
                        int top=Math.Max(BaseY-180000,t+(y-t)*high/10000);
                        int below=Math.Min(BaseY-106000,b-(b-y)*low/10000);
                        if(sign>0) Section(region,at,a,z,next,top,below,true);
                        else Section(region,next,top,below,at,a,z,true);
                        at=next; a=top; z=below;
                    }
                    Turn(Roll(lane+2,2100,2600),tail ? 900 : -800,tail ? -1100 : 900);
                    Turn(Roll(lane+3,4700,5500),tail ? 3600 : -1600,tail ? -2200 : 3500);
                    Turn(Roll(lane+4,7300,7900),tail ? 4400 : 700,tail ? 1600 : 3900);
                    Turn(Roll(lane+5,9100,9600),Roll(lane+6,5300,6600),Roll(lane+7,4800,6100));
                    Turn(10000,10000,10000);
                }
            }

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
                if(map.Relief)
                {
                    if(south!=null)
                    {
                        islandRows!.Add(region,boxes.Count);
                        IslandProfile(region,x,north,south);
                    }
                    else NorthProfile(region,x,north);
                    return;
                }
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
            int OuterLip(int bank)=>map.Estuary ? BaseY-(bank==shelter ?
                Roll(4212,40800,61200) : Roll(4213,16300,25600)) :
                BaseY-(map.Relief && bank==1 ? Roll(3700,8700,15400) : spit);
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int sign=bank==0?-1:1;
                int X(int r)=>OriginX+sign*r;
                var x=new[]{X(RidgeMap.ThirdHalf),X(a),X(b),X(c),X(SideStart)};
                var y=new[]{BaseY-(bank==wind?beach:cove),BaseY-cape,
                    BaseY-(bank==wind?cove:beach),OuterLip(bank)};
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
            firstIsland=boxes.Count;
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
            int islandCount=boxes.Count-firstIsland;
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
                    int home=map.RearStation(bank,0),u=map.RearStation(bank,1),v=map.RearStation(bank,2);
                    int ridge=SouthY-RidgeMap.ShelfEntry;
                    var cuts=new[]{OuterLip(bank),BaseY+Roll(key,11000,23000),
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
                        if(map.Estuary && i>=cuts.Length-4)
                        {
                            // The three rear slips sit along one continuous
                            // strand. Carry a common drift through the whole
                            // beach instead of alternating rock walls at
                            // the sides of each public start.
                            int reach=Roll(4280+bank,70100,81100);
                            int rake=Roll(4282+bank,3400,6600)*(bank==shelter ? -1 : 1);
                            r=SideStart+reach+(i-(cuts.Length-3))*rake+Roll(key+4+i,-1450,1450);
                        }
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
                    if(map.Relief)
                    {
                        void Side(int t,int start,int b,int end)
                        {
                            (sign<0 ? western : eastern)!.Trace(t,start-SideStart,b,end-SideStart);
                            int x=OriginX+sign*start,z=OriginX+sign*end;
                            int outside=OriginX+sign*Math.Min(start,end);
                            boxes.Add((Math.Min(outside,inner),t,Math.Max(outside,inner),b));
                            if(x==z) edges.Add(new ShoreEdge(x,sign>0?t:b,sign,0,b-t,bank,worldScale,scale));
                            else contours.Add(sign>0 ? new ShoreCut(x,t,z,b,bank) : new ShoreCut(z,b,x,t,bank));
                        }
                        ReturnProfile(bank,cuts,radii!,new[]{Math.Min(u,v),home,Math.Max(u,v)},
                            fleetBay,shoals[2+bank].Y,Side);
                    }
                    else if(radii!=null)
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
            this.cuts=contours.ToArray();
            if(this.cuts.Length!=0)
            {
                northern!.Finish(this,0,wind);
                western!.Finish(this,-1,wind);
                eastern!.Finish(this,1,wind);
                var patches=Array.ConvertAll(this.cuts,cut=>cut.Bounds);
                foreach(var p in patches)
                    if(p.B>ShelfTop-Slope && p.L<OriginX+SideEnd && p.R>OriginX-SideEnd)
                        throw new InvalidOperationException("A tidal cut would cross the inland grade.");
                cutIndex=new RidgeTileRanges(Left,Top,Right,Bottom,patches);
            }
            shores=edges.ToArray();
            rocks=stone.ToArray();
            land=boxes.ToArray();
            wet=WaterRects(map.Bights);
            LandIndex=new RidgeTileRanges(Left,Top,Right,Bottom,land);
            WaterIndex=new RidgeTileRanges(Left,Top,Right,Bottom,wet);
            (components,divided)=ConnectLand(LandIndex,firstIsland,islandCount,ShelfTop);
            sailing=new (int,int,int,int)[land.Length];
            for(int i=0;i<land.Length;i++) sailing[i]=Inflate(land[i],Marine.StandOff);
            sailingIndex=Battlefield.WallIndex.Build(sailing);
            if(map.Outcrops) (beds,outcropPeaks)=CompileBeds(wind,map);
        }

        private static (int L,int T,int R,int B) Inflate((int L,int T,int R,int B) b,int d)=>
            (b.L-d,b.T-d,b.R+d,b.B+d);

        private static int Component(int[] labels,int column)=>(uint)column<(uint)labels.Length ? labels[column] : 0;

        // A superset of possible connections. Join even diagonal neighbours
        // of closed millimetre cells. All mainland, including the extension
        // beyond a short chart, shares zero regardless of bridges and sites.
        internal static (int[] Labels,bool Divided) ConnectLand(RidgeTileRanges index,int first,int count,int shelf)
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
            // A mainland path around the closed river would have to cross
            // this line. A detached island over the inlet cannot provide it.
            foreach(int id in new RidgeTileRanges.Candidates(index,OriginX,int.MinValue,OriginX,shelf-1))
                if(Component(labels,id-first)==0 && RidgeTileRanges.Meets(index.Boxes[id],(OriginX,int.MinValue,OriginX,shelf-1)))
                    return (labels,false);
            return (labels,true);
        }

        private int LandRow(int x,int y,bool islandsOnly)
        {
            foreach(int id in new RidgeTileRanges.Candidates(LandIndex,x,y,x,y))
                if((!islandsOnly || (uint)(id-firstIsland)<(uint)components.Length) &&
                    RidgeTileRanges.Meets(land[id],(x,y,x,y))) return id;
            if(cutIndex!=null)
                foreach(int id in new RidgeTileRanges.Candidates(cutIndex,x,y,x,y))
                {
                    ref readonly var cut=ref cuts[id];
                    if(!cut.Meets(x,y,x,y,true)) continue;
                    if(islandRows!.TryGetValue(cut.Region,out int row)) return row;
                    if(!islandsOnly) return 0;
                }
            return -1;
        }

        internal bool Island(int x,int y)=>LandRow(x,y,true)>=0;

        // The sailing chart fills part of the live river. Its actual decks
        // belong to the seat map. Wet, off-map and river positions are unknown.
        private int Ground(int x,int y)
        {
            if(x<Left || x>Right || y<Top || y>MaxY ||
                y>=ShelfTop && Math.Abs(x-OriginX)<=RidgeMap.ThirdHalf) return -1;
            if(y>Bottom) return 0;
            int id=LandRow(x,y,false);
            return id<0 ? -1 : Component(components,id-firstIsland);
        }

        // Negative proofs only for land routes with the full water walls
        // and at least 1 mm clearance across the closed shelf seam.
        internal bool Disconnected(int x,int y,int tx,int ty)
        {
            if(y>=ShelfTop && ty>=ShelfTop) return false;
            int a=Ground(x,y),b=Ground(tx,ty);
            return a>=0 && b>=0 && a!=b;
        }

        internal bool RiverDivides(int x,int y,int tx,int ty)=>divided &&
            (x<OriginX && tx>OriginX || tx<OriginX && x>OriginX) && Ground(x,y)==0 && Ground(tx,ty)==0;

        // Exact inclusive millimetre complement. Islands are accessible on
        // foot only after a real landing. These water boxes never block sight.
        private (int,int,int,int)[] WaterRects(bool compact)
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
        private bool InBounds(int x,int y)=>x>=Left && x<=Right && y>=Top && y<=Bottom;
        // A whole rectangle inside open water is level. Any land row
        // touching the closed bounds requires the ordinary height samples.
        internal bool OpenWater(int l,int t,int r,int b)=>
            InBounds(l,t) && InBounds(r,b) && !LandIndex.Intersects((l,t,r,b)) &&
            !IntersectsCut(l,t,r,b,true);

        public bool Wet(int x,int y)=>InBounds(x,y) && !LandIndex.Contains(x,y) &&
            !IntersectsCut(x,y,x,y,true);

        internal bool OverlapsWater(in RidgeSite site)
        {
            foreach(int id in new RidgeTileRanges.Candidates(WaterIndex,site.X-site.HalfX,site.Y-site.HalfY,
                site.X+site.HalfX,site.Y+site.HalfY))
            {
                var w=wet[id];
                if(site.OverlapsBox(w.L,w.T,w.R,w.B)) return true;
            }
            return OverlapsCut(site,false);
        }

        public bool Dry(int x,int y,int halfX,int halfY)
        {
            if(halfX<0 || halfY<0 || x<Left+(long)halfX || x>Right-(long)halfX ||
               y<Top+(long)halfY || y>MaxY-(long)halfY) return false;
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
            if(cutIndex!=null)
                foreach(int id in new RidgeTileRanges.Candidates(cutIndex,x-d+1,y-d+1,x+d-1,y+d-1))
                    d=Math.Min(d,cuts[id].Distance(x,y));
            return Sounding(d);
        }
        public int Grade(int x,int y)=>Wet(x,y) ? Water : DryGrade(x,y);

        internal int DryGrade(int x,int y)
        {
            if(relief!=null)
            {
                // Ease to a level apron at each working face. Both slopes
                // meet the clamped inland sample without a corner crease.
                long north=Weight(ShelfTop-y,northern!.At(x));
                int r=Math.Abs(x-OriginX)-SideStart;
                long east=Weight(r,SideToe(x,y)-SideStart);
                if(spurs!=null && y<ShelfTop)
                {
                    var spur=spurs[x<OriginX ? 0 : 1];
                    if(r<0 && y>ShelfTop-Slope) north=Lift(north,spur.Woodland(-r,ShelfTop-y));
                    if(r<0 && y<=ShelfTop-Slope && beds!=null)
                    {
                        int rise=OutcropRise(x,y);
                        if(rise>0)return BankHeight+rise;
                    }
                    if(r>0 && north==0) return BankHeight+spur.Rise(r,y,ShelfTop-northern.At(x));
                }
                if(north==0 || east==0) return BankHeight;
                return Elevation(relief.InlandGrade(x,y),north,east);
            }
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
                if(WaterIndex.Intersects(apron) || LandIndex.Intersects(slip) ||
                    IntersectsCut(apron.L,apron.T,apron.R,apron.B,false) ||
                    IntersectsCut(slip.L,slip.T,slip.R,slip.B,true)) continue;
                bool fits=true;
                var door=landing?p.Landing:p.Service;
                foreach(var rock in rocks) if(RidgeTileRanges.Meets(rock,apron) ||
                    RidgeTileRanges.Meets(Inflate(rock,Clearance),(door.X,door.Y,door.X,door.Y))) { fits=false;break; }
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
            return !OverlapsCut(slip,true,setback);
        }
    }
}
