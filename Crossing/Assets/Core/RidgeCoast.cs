#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        public const int CoastVersion=11;
        public bool Coastal=>ProfileOffset==CoastOffset;
        public RidgeMarine Marine=>WorldScale ? Scale.Marine : RidgeMarine.Legacy;
        private RidgeCoast? coast;
        // The first terrain assembly creates this once. Physical and reported
        // maps share public contours, never a list of occupied berths.
        public RidgeCoast? Coast=>!Coastal ? null : (Survey.coast??=new RidgeCoast(Survey,WildRange));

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
            Heading=heading ?? (dx>0 ? 900 : dx<0 ? 2700 : dy>0 ? 1800 : 0);
            double angle=Heading*(Math.PI/1800);
            east=heading.HasValue ? Math.Round(Math.Sin(angle),10) : dx;
            south=heading.HasValue ? -Math.Round(Math.Cos(angle),10) : dy;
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
            if(WorldScale && Heading%900!=0)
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
        public int BaseY => ShelfTop-Apron;

        private readonly (int L,int T,int R,int B)[] land,wet,rocks,islands,sailing;
        private readonly (int X,int Y)[] seams=new (int,int)[SeamCount],shoals=new (int,int)[ShoalCount];
        private readonly ShoreEdge[] shores;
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
            var boxes=new List<(int L,int T,int R,int B)>();
            var edges=new List<ShoreEdge>();
            var stone=new List<(int,int,int,int)>();
            int Roll(int lane,int min,int max)=>draw(640+lane,min,max);

            // Column joins have a real seaward face. Trace the perimeter of
            // the union, omitting seams and the cropped sides of the board.
            void Outline(int region,int[] x,int[] north,int[]? south=null)
            {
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
            int c=map.Margin-Roll(2,26500,34000);
            int cape=Roll(3,38000,47000), spit=Roll(4,22000,31000);
            int beach=Roll(5,-4000,3000), cove=Roll(6,6500,12000);
            int wind=Roll(7,0,100)/100;
            for(int bank=0;bank<RidgeMap.Players;bank++)
            {
                int sign=bank==0?-1:1;
                int X(int r)=>OriginX+sign*r;
                var x=new[]{X(RidgeMap.ThirdHalf),X(a),X(b),X(c),X(map.Margin)};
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
                seams[2+bank]=(X(Roll(21,157000,173000)),ShelfTop-Roll(22,72100,75900));
                shoals[bank]=(X(Roll(23,31000,45800)),BaseY-Roll(24,71500,75900));
                shoals[2+bank]=(X(Roll(25,154000,173000)),BaseY-Roll(26,76500,81400));
                shoals[4+bank]=(X(Roll(27,22600,40000)),BaseY-Roll(28,207000,225000));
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
            for(int bank=0;bank<RidgeMap.Players;bank++)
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
            shores=edges.ToArray();
            rocks=stone.ToArray();
            land=boxes.ToArray();
            islands=boxes.GetRange(firstIsland,boxes.Count-firstIsland).ToArray();
            wet=WaterRects();
            sailing=new (int,int,int,int)[land.Length];
            for(int i=0;i<land.Length;i++) sailing[i]=Inflate(land[i],Marine.StandOff);
        }

        private static (int L,int T,int R,int B) Inflate((int L,int T,int R,int B) b,int d)=>
            (b.L-d,b.T-d,b.R+d,b.B+d);

        // Exact inclusive millimetre complement. Islands are accessible on
        // foot only after a real landing. These water boxes never block sight.
        private (int,int,int,int)[] WaterRects()
        {
            var pieces=new List<(int L,int T,int R,int B)>{(Left,Top,Right,ShelfTop)};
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
        private bool InBounds(int x,int y)=>x>=Left && x<=Right && y>=Top && y<=ShelfTop;
        public bool Wet(int x,int y)
        {
            if(!InBounds(x,y)) return false;
            foreach(var p in land) if(x>=p.L && x<=p.R && y>=p.T && y<=p.B) return false;
            return true;
        }
        public bool Dry(int x,int y,int halfX,int halfY)
        {
            if(halfX<0 || halfY<0 || x<Left+(long)halfX || x>Right-(long)halfX ||
               y<Top+(long)halfY || y>MaxY-(long)halfY) return false;
            var box=(x-halfX,y-halfY,x+halfX,y+halfY);
            foreach(var w in wet) if(Meets(w,box)) return false;
            return true;
        }
        public int Depth(int x,int y)
        {
            if(!Wet(x,y)) return 0;
            int d=12000;
            foreach(var p in land)
                d=Math.Min(d,Math.Max(Math.Max(p.L-x,x-p.R),Math.Max(p.T-y,y-p.B)));
            // 1.35 m beneath the surface at 0.90 m offshore. At least 0.9 m
            // under every corner of a rotating hull at the navigation limit.
            return d<900 ? d*3/2 : 1350+(d-900)/2;
        }
        public int Grade(int x,int y)
        {
            if(Wet(x,y)) return Water;
            int distance=Math.Clamp(ShelfTop-y,0,Slope);
            return RidgeMap.ShelfRise-(RidgeMap.ShelfRise-BankHeight)*distance/Slope;
        }
        public int Bed(int x,int y)=>Wet(x,y)?Water-Depth(x,y):Grade(x,y);

        private bool Bound(double x,double y)=>x>=Left+Marine.StandOff && x<=Right-Marine.StandOff &&
            y>=Top+Marine.StandOff && y<=ShelfTop-Marine.StandOff;
        public bool Navigable(int x,int y)=>Bound(x,y) && Battlefield.Clear(sailing,x,y,x,y);
        public bool Clear(double x,double y,double tx,double ty)=>
            Bound(x,y) && Bound(tx,ty) && Battlefield.Clear(sailing,x,y,tx,ty);
        // As for land routing, extra boxes are expanded centre exclusions
        // owned by the caller. Pass the seat's known traffic or physical
        // obstacles according to the stage of validation.
        public Stack<(int X,int Y)>? Route(double x,double y,int tx,int ty,
            List<(int L,int T,int R,int B)>? parked=null,RidgeSite[]? piers=null)=>
            Clear(x,y,x,y) ? Battlefield.Route(Arena.Ridge,x,y,tx,ty,parked,null,sailing,this,piers:piers) : null;

        public bool TryDock(int x,int y,out ShoreSite site,int reach=0,int? heading=null)=>
            Contact(x,y,false,reach,out site,heading);
        public bool TryLanding(int x,int y,out ShoreSite site,int reach=0)=>
            Contact(x,y,true,reach,out site);

        // For a pointer preview only, reach allows projection perpendicular
        // to the bank. The committed order uses reach zero at the exact lip.
        private bool Contact(int x,int y,bool landing,int reach,out ShoreSite site,int? heading=null)
        {
            site=default;
            if(reach<0 || !InBounds(x,y) || worldScale && heading.HasValue && (uint)heading.Value>=3600)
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
                if(apron.L<Left || apron.R>Right || apron.T<Top || apron.B>ShelfTop) continue;
                bool fits=true;
                foreach(var w in wet) if(Meets(w,apron)) { fits=false;break; }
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
            foreach(var w in wet) if(bearing.OverlapsBox(w.L,w.T,w.R,w.B)) return false;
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
