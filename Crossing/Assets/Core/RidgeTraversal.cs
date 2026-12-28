#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeCoast
    {
        // Extrapolated vertices include those just under water. Do not
        // substitute water level or an inland cell with a different origin.
        internal int CoastalVertex(int x,int y)=>outer.At(x,y);
    }

    public sealed partial class RidgeMap
    {
        // Off-road support is a property of the public mesh. Density,
        // roads and grass/fern samples never enter collision. A turning
        // chassis must support every yaw. For straight aligned translation,
        // resolve longitudinal and cross-slope separately. The conservative
        // high-load centre projects from the top of the mobile envelope
        // and must stay within its support rectangle. No hull scales a cliff.
        internal int TurnGrade(Hull kind)
        {
            if(!RidgeConvoy.Large(kind)) return CliffRise;
            var size=Scale.Site(kind);
            return StableGrade(Math.Min(size.HalfX,size.HalfY),size.Height);
        }

        private static int StableGrade(int half,int height)=>
            (int)Math.Min(CliffRise,(long)half*ReliefPitch/height);

        private readonly struct Footing
        {
            internal readonly double X,Y,DX,DY,Across,Along,EX,EY,C,S,Diagonal;
            internal readonly int CrossGrade,LongGrade;
            private readonly bool turning;
            internal Footing(double x,double y,double tx,double ty,int hx,int hy,int cross,int forward,
                int heading=-1)
            {
                X=x;Y=y;DX=tx-x;DY=ty-y;
                Across=hx;Along=hy;turning=heading<0;
                CrossGrade=cross;LongGrade=forward;
                C=1;S=0;
                if(heading>0)
                {
                    ref readonly var axis=ref RidgeHeading.At(heading);
                    C=axis.Cos;S=axis.Sin;
                }
                EX=Math.Abs(C)*hx+Math.Abs(S)*hy;
                EY=Math.Abs(S)*hx+Math.Abs(C)*hy;
                // Battlefield.Clip already allows half a millimetre.
                // Preserve independent X and Y rounding on a diagonal.
                Diagonal=Math.Abs(C-S)*hx+Math.Abs(C+S)*hy+.5;
            }

            internal long Limit=>(long)Math.Min(CrossGrade,LongGrade)*Math.Min(CrossGrade,LongGrade);

            // Clip the swept centre against the actual face expanded by
            // the footprint. X, Y, diagonal and the two local chassis axes
            // are the separating axes of the triangle and the rectangle.
            internal bool Touches(int l,int t,bool upper,double enter,double leave)
            {
                double dx=X-l,dy=Y-t;
                if(!Battlefield.Clip(dx-dy,DX-DY,upper ? -Diagonal : -ReliefPitch-Diagonal,
                    upper ? ReliefPitch+Diagonal : Diagonal,ref enter,ref leave)) return false;
                if(S==0) return true;
                return Axis(dx,dy,C,S,Across,upper,ref enter,ref leave) &&
                    Axis(dx,dy,-S,C,Along,upper,ref enter,ref leave);
            }

            private bool Axis(double x,double y,double a,double b,double extent,bool upper,
                ref double enter,ref double leave)
            {
                extent+=(Math.Abs(a)+Math.Abs(b)-1)*.5;
                double adjacent=upper ? a : b,far=a+b;
                double low=Math.Min(0,Math.Min(adjacent,far))*ReliefPitch-extent;
                double high=Math.Max(0,Math.Max(adjacent,far))*ReliefPitch+extent;
                return Battlefield.Clip(a*x+b*y,a*DX+b*DY,low,high,ref enter,ref leave);
            }

            internal bool Tilt(int dx,int dy)
            {
                long grade=(long)dx*dx+(long)dy*dy;
                if(grade<=Limit) return false;
                if(turning || grade>(long)CliffRise*CliffRise) return true;
                return Math.Abs(C*dx+S*dy)>CrossGrade || Math.Abs(C*dy-S*dx)>LongGrade;
            }
        }

        // The inner sheet has a half-cell border. The coast uses its own
        // lattice along the outer returns and beyond the northern seam.
        // Cache only tile maxima, never a second copy of the height field
        // or a per-hull obstacle mesh. Bounds are inclusive in wire mm.
        private sealed class TravelSheet
        {
            private const int Step=ReliefPitch, Cells=(1<<RidgeTileRanges.Shift)/Step, Tile=Cells*Step;
            private readonly int left,top,right,bottom,columns,rows;
            private readonly ReliefGrid? land;
            private readonly RidgeCoast? coast;
            private readonly long[] steepest;

            internal TravelSheet(RidgeMap map,bool inland)
            {
                if(inland)
                {
                    land=map.ReliefSurface;
                    left=land.Left;right=land.Right;top=land.Top;bottom=land.Bottom;
                }
                else
                {
                    coast=map.Coast;
                    left=coast.Left;right=coast.Right;top=coast.Top;bottom=coast.Bottom;
                }
                columns=(right-left+Tile-1)/Tile;
                rows=(bottom-top+Tile-1)/Tile;
                steepest=new long[checked(columns*rows)];
                for(int y=top;y<bottom;y+=Step)
                for(int x=left;x<right;x+=Step)
                {
                    if(coast!=null && y>=coast.ShelfTop && x>=OriginX-coast.SideStart &&
                        x+Step<=OriginX+coast.SideStart) continue;
                    Heights(x,y,out int a,out int b,out int c,out int d);
                    static long Sq(long value)=>value*value;
                    int k=(y-top)/Tile*columns+(x-left)/Tile;
                    steepest[k]=Math.Max(steepest[k],Math.Max(Sq(b-a)+Sq(d-b),Sq(c-a)+Sq(d-c)));
                }
            }

            private void Heights(int x,int y,out int a,out int b,out int c,out int d)
            {
                if(land!=null)
                {
                    int i=(x-left)/Step,j=(y-top)/Step;
                    a=land.Height(i,j);b=land.Height(i+1,j);
                    c=land.Height(i,j+1);d=land.Height(i+1,j+1);
                }
                else
                {
                    a=coast!.CoastalVertex(x,y);b=coast.CoastalVertex(x+Step,y);
                    c=coast.CoastalVertex(x,y+Step);d=coast.CoastalVertex(x+Step,y+Step);
                }
            }

            internal bool Clear(in Footing body)
            {
                double lowX=Math.Min(body.X,body.X+body.DX)-body.EX-.5;
                double highX=Math.Max(body.X,body.X+body.DX)+body.EX+.5;
                double lowY=Math.Min(body.Y,body.Y+body.DY)-body.EY-.5;
                double highY=Math.Max(body.Y,body.Y+body.DY)+body.EY+.5;
                if(highX<left || lowX>right || highY<top || lowY>bottom) return true;
                if(coast!=null && lowY>=coast.ShelfTop && lowX>=OriginX-coast.SideStart &&
                    highX<=OriginX+coast.SideStart) return true;
                // Include the cell on each side of an exact seam.
                int lo=Math.Max(0,(int)Math.Ceiling((lowY-top)/Tile)-1);
                int hi=Math.Min(rows-1,(int)Math.Floor((highY-top)/Tile));
                for(int j=lo;j<=hi;j++)
                {
                    int t=top+j*Tile;
                    double begin=0,end=1;
                    if(!Battlefield.Clip(body.Y,body.DY,t-body.EY,t+Tile+body.EY,ref begin,ref end)) continue;
                    double x0=body.X+body.DX*begin,x1=body.X+body.DX*end;
                    int first=Math.Max(0,(int)Math.Ceiling((Math.Min(x0,x1)-body.EX-left-.5)/Tile)-1);
                    int last=Math.Min(columns-1,(int)Math.Floor((Math.Max(x0,x1)+body.EX-left+.5)/Tile));
                    for(int i=first;i<=last;i++)
                    {
                        if(steepest[j*columns+i]<=body.Limit) continue;
                        int l=left+i*Tile;
                        int xEnd=Math.Min(right,l+Tile),yEnd=Math.Min(bottom,t+Tile);
                        for(int y=t;y<yEnd;y+=Step)
                        {
                            double a0=begin,a1=end;
                            if(!Battlefield.Clip(body.Y,body.DY,y-body.EY,y+Step+body.EY,ref a0,ref a1))continue;
                            for(int x=l;x<xEnd;x+=Step)
                            {
                                double enter=a0,leave=a1;
                                if(!Battlefield.Clip(body.X,body.DX,x-body.EX,x+Step+body.EX,ref enter,ref leave)) continue;
                                if(coast!=null && y>=coast.ShelfTop && x>=OriginX-coast.SideStart &&
                                    x+Step<=OriginX+coast.SideStart) continue;
                                Heights(x,y,out int a,out int b,out int c,out int d);
                                if(body.Tilt(b-a,d-b) && body.Touches(x,y,true,enter,leave) ||
                                    body.Tilt(d-c,c-a) && body.Touches(x,y,false,enter,leave)) return false;
                            }
                        }
                    }
                }
                return true;
            }
        }

        private TravelSheet? inlandTravel,coastalTravel;
        private bool Supported(in Footing body)
        {
            var map=Survey;
            var land=Volatile.Read(ref map.inlandTravel) ??
                PublishGeometry(ref map.inlandTravel,new TravelSheet(map,true));
            if(!land.Clear(body)) return false;
            if(Math.Min(body.Y,body.Y+body.DY)-body.EY>=ShelfTop &&
                Math.Max(Math.Abs(body.X-OriginX),Math.Abs(body.X+body.DX-OriginX))+body.EX<=LandMargin)
                return true;
            var coast=Volatile.Read(ref map.coastalTravel) ??
                PublishGeometry(ref map.coastalTravel,new TravelSheet(map,false));
            return coast.Clear(body);
        }

        // Necessary clearance at a point, independent of occupancy and
        // timber. Use the actual triangle test at the most permissive grade.
        // A wet witness must be strictly submerged on the unclamped inland
        // grid and inside an installed tidal wall. Never infer water from a
        // broad-phase inlet box alone, or treat a deck as a blocked cell.
        internal bool TerrainBarrier(int x,int y) =>
            !Supported(new Footing(x,y,x,y,0,0,CliffRise,CliffRise)) ||
            y>ShelfTop && y<Bottom && Math.Abs(x-OriginX)<LandMargin &&
            TidalBank(x,y) && InlandGrade(x,y)<RidgeCoast.Water;

        public bool SupportsTravel(Hull kind,double x,double y,double tx,double ty,int heading=-1)
        {
            bool Within(double px,double py)=>px>=OriginX-Margin && px<=OriginX+Margin && py>=Top && py<=Bottom;
            if(!Within(x,y) || !Within(tx,ty) ||
                heading< -1 || heading>=RidgeHeading.Turn) return false;
            if(heading<0 || !RidgeConvoy.Large(kind))
            {
                int extent=Scale.Wall(kind),grade=TurnGrade(kind);
                return Supported(new Footing(x,y,tx,ty,extent,extent,grade,grade));
            }
            var size=Scale.Site(kind);
            return Supported(new Footing(x,y,tx,ty,RidgeConvoy.Half(size.Width),RidgeConvoy.Half(size.Depth),
                StableGrade(size.HalfX,size.Height),StableGrade(size.HalfY,size.Height),heading));
        }

        internal bool MovementGeometry((int,int,int,int)[] geometry)=>geometry==walls;

        internal bool GroundBox(double x,double y,int hx,int hy,int grade)=>
            Supported(new Footing(x,y,x,y,hx,hy,grade,grade)) && TimberBoxClear(x,y,hx,hy);

        internal bool GroundPassage(double x,double y,double tx,double ty,int hx,int hy,int grade=CliffRise)=>
            Supported(new Footing(x,y,tx,ty,hx,hy,grade,grade)) && TimberClear(x,y,tx,ty,hx,hy);
    }

    public static partial class Battlefield
    {
        private static bool Trail(RidgeMap map,double sx,double sy,int tx,int ty,
            Func<double,double,double,double,bool> clear,Stack<(int X,int Y)> route,
            out bool closed,int probeHalf=0)
        {
            if(GroundTrail(map,sx,sy,tx,ty,clear,route,out closed,probeHalf)) return true;
            if(closed) return false;
            // A route into a distant valley can hit the search bound even
            // though the survey already provides a continuous switchback.
            // Use those turns as hints only. Recheck all segments against
            // this traveller, its authorized obstacles and the live spans.
            var roads=map.TravelApproaches;
            int saved=route.Count;
            for(int first=0;first<roads.Length;first++)
            {
                int last=first;
                while(last+1<roads.Length && roads[last].X==roads[last+1].TX &&
                    roads[last].Y==roads[last+1].TY) last++;
                var tip=roads[first];
                var near=roads[last];
                int sign=Math.Sign(tip.TX-OriginX);
                bool inward=(sx-near.X)*sign>0;
                if(first!=last && (tip.TX-near.X)*sign>0 && inward!=((tx-near.X)*sign>0))
                {
                    int exitX=inward ? near.X : tip.TX,exitY=inward ? near.Y : tip.TY;
                    int entryX=inward ? tip.TX : near.X,entryY=inward ? tip.TY : near.Y;
                    bool supported=true;
                    for(int i=first;i<=last;i++)
                    {
                        var r=roads[i];
                        if(!(inward ? clear(r.TX,r.TY,r.X,r.Y) : clear(r.X,r.Y,r.TX,r.TY)))
                        { supported=false;break; }
                    }
                    if(supported && Leg(exitX,exitY,tx,ty))
                    {
                        if(exitX!=tx || exitY!=ty) route.Push((exitX,exitY));
                        for(int i=0;i<last-first;i++)
                        {
                            var r=roads[inward ? last-i : first+i];
                            route.Push(inward ? (r.TX,r.TY) : (r.X,r.Y));
                        }
                        if(entryX!=sx || entryY!=sy) route.Push((entryX,entryY));
                        if(Leg(sx,sy,entryX,entryY)) return true;
                        while(route.Count>saved) route.Pop();
                    }
                }
                first=last;
            }
            return false;

            bool Leg(double x,double y,int bx,int by) =>
                clear(x,y,bx,by) || GroundTrail(map,x,y,bx,by,clear,route,out _);
        }

        private const int TrailCells=(1<<RidgeTileRanges.Shift)/RidgeMap.ReliefPitch;
        private const int TrailSide=CornerRows.Limit*TrailCells*TrailCells;

        // A negative proof for the installed square clearance layer only.
        // Every position in a cell covers its centre, with room for wire
        // rounding. Every continuous clear sweep therefore visits a chain
        // of possible cells, including diagonal and exact corner crossings.
        // Exclude no cell on the evidence of a tree, structure or route hint.
        // Touching the map boundary or the search bound proves nothing.
        private static bool TerrainPocket(RidgeMap map,double sx,double sy,int tx,int ty,int half)
        {
            const int pitch=RidgeMap.ReliefPitch,offset=pitch/2;
            int left=OriginX-map.Margin;
            if(half<=offset+1 || !(sx>=left && sx<=OriginX+map.Margin &&
               sy>=map.Top && sy<=map.Bottom) || !map.Contains(tx,ty)) return false;
            var grid=map.ReliefSurface;
            int Centre(double p,int lo)=>lo+pitch*(int)Math.Floor((p-lo)/pitch)+offset;
            int startX=Centre(sx,grid.Left),startY=Centre(sy,grid.Top);
            if(!map.Contains(startX,startY,pitch) || map.TerrainBarrier(startX,startY)) return false;

            // Reuse the trail scratch. A one-based chain holds both
            // inspected barriers and the live FIFO, local to this request.
            int columns=(2*map.Margin/pitch+1)|1;
            int Bucket(int x,int y)=>((y-map.Top)/pitch*columns+(x-left)/pitch)%TrailSide;
            var heads=ArrayPool<int>.Shared.Rent(TrailSide);
            var points=ArrayPool<TrailPoint>.Shared.Rent(TrailSide);
            try
            {
                Array.Clear(heads,0,TrailSide);
                int count=1;
                points[0]=new TrailPoint { X=startX,Y=startY };
                heads[Bucket(startX,startY)]=1;
                for(int from=0;from<count;from++)
                {
                    int x=points[from].X,y=points[from].Y;
                    if(Math.Abs(tx-x)<=offset && Math.Abs(ty-y)<=offset) return false;
                    if(from!=0 && map.TerrainBarrier(x,y)) continue;
                    if(!map.Contains(x,y,pitch)) return false;
                    for(int j=-1;j<=1;j++)
                    for(int i=-1;i<=1;i++)
                    {
                        if(i==0 && j==0) continue;
                        int a=x+i*pitch,b=y+j*pitch;
                        int bucket=Bucket(a,b),id=heads[bucket]-1;
                        while(id>=0 && (points[id].X!=a || points[id].Y!=b)) id=points[id].Next-1;
                        if(id>=0) continue;
                        if(count==TrailSide) return false;
                        points[count]=new TrailPoint { X=a,Y=b,Next=heads[bucket] };
                        heads[bucket]=++count;
                    }
                }
                return true;
            }
            finally
            {
                ArrayPool<TrailPoint>.Shared.Return(points);
                ArrayPool<int>.Shared.Return(heads);
            }
        }

        // Only first visits receive indices. Discovery order is stable,
        // and the integer turn heap resolves equal costs by that index.
        // A narrow search normally finds a way around stems and cliffs.
        // A ridge or inlet may require a wider detour. If the first search
        // fills its strip, retry with a tile on each side per relief cell.
        // Bound each side by one tile per corner-cache entry. Never
        // allocate a map per actor or bypass the exact wall-graph retry.
        private static bool GroundTrail(RidgeMap map,double sx,double sy,int tx,int ty,
            Func<double,double,double,double,bool> clear,Stack<(int X,int Y)> route,
            out bool closed,int probeHalf=0)
        {
            const int interval=1<<RidgeTileRanges.Shift,cells=TrailCells;
            int strips=1+(int)((Math.Abs(tx-sx)+Math.Abs(ty-sy))/interval);
            int limit=Math.Max(CornerRows.Limit,strips*cells*cells);
            // Different sub-cell positions can expose different openings.
            // Seek from both endpoints before treating one exhausted grid
            // as a failure. All sweeps use the actual direction of travel.
            closed=false;
            if(SeekTrail(map,sx,sy,tx,ty,clear,route,limit,false,out bool front)) return true;
            // Prepared marches often finish on the first strip. If that
            // misses, a certified closure makes every other lattice, road
            // and corner retry impossible for this particular traveller.
            if(probeHalf>0 && TerrainPocket(map,sx,sy,tx,ty,probeHalf))
            {
                closed=true;
                return false;
            }
            if(SeekTrail(map,sx,sy,tx,ty,clear,route,limit,true,out bool back)) return true;
            const int side=TrailSide;
            int width=Math.Min(side,limit*(2*cells+1));
            // A worker and its goal can both miss a narrow passage seen
            // on the public survey lattice, even with the same spacing.
            // Recheck its alignment against the actual body and occupancy.
            if(SeekTrail(map,sx,sy,tx,ty,clear,route,width,false,out bool full,RidgeMap.AccessPitch))
                return true;
            // On a long detour the full strip can fill before reaching a
            // distant shore. Skip alternate lattice points without increasing
            // storage. Each longer segment still needs the exact same sweep.
            if(full && SeekTrail(map,sx,sy,tx,ty,clear,route,width,false,out _,2*RidgeMap.AccessPitch))
                return true;
            if(width>limit && (front && SeekTrail(map,sx,sy,tx,ty,clear,route,width,false,out _) ||
                back && SeekTrail(map,sx,sy,tx,ty,clear,route,width,true,out _))) return true;
            // A gap between coarse samples may be the only way out of a
            // valley. When both searches filled their strips, give the
            // denser half-cell search the full survey budget too. Keep a
            // shorter probe when either frontier emptied near its endpoint.
            int fine=front && back ? width : Math.Min(width,limit*cells);
            if(SeekTrail(map,sx,sy,tx,ty,clear,route,fine,false,out _,RidgeMap.ReliefPitch/2))
                return true;
            // Nearby points across an inlet can be several valleys apart
            // on foot. If the survey search filled its strip, use both
            // full sides of the existing budget. Their straight-line
            // distance is not a bound on the extent of a drainage divide.
            if(!full) return false;
            if(SeekTrail(map,sx,sy,tx,ty,clear,route,2*side,false,out bool spent,RidgeMap.AccessPitch))
                return true;
            // A broad basin at one end and a narrow neck at the other
            // can make only the goal-first search fit the same bound.
            return spent && SeekTrail(map,sx,sy,tx,ty,clear,route,2*side,true,out _,RidgeMap.AccessPitch);
        }

        private struct TrailPoint : IFrontierEntry
        {
            internal double Cost;
            internal int X,Y,Via,Next;
            public int Heap { get; set; }
            public int Position { get; set; }
        }

        private static bool SeekTrail(RidgeMap map,double sx,double sy,double tx,double ty,
            Func<double,double,double,double,bool> clear,Stack<(int X,int Y)> route,int limit,bool reverse,out bool full,int spacing=0)
        {
            if(reverse) { (sx,tx)=(tx,sx); (sy,ty)=(ty,sy); }
            bool Open(double ax,double ay,double bx,double by)=>
                reverse ? clear(bx,by,ax,ay) : clear(ax,ay,bx,by);
            const int interval=1<<RidgeTileRanges.Shift;
            int pitch=spacing>0 ? spacing : RidgeMap.ReliefPitch;
            int originX=(int)Math.Round(sx),originY=(int)Math.Round(sy);
            int gx=originX,gy=originY;
            if(spacing>0)
            {
                int shoulder=OriginX+(sx<OriginX ? -RidgeMap.ApproachOffset : RidgeMap.ApproachOffset);
                gx=shoulder+pitch*(int)Math.Round((sx-shoulder)/pitch);
                gy=map.Top+pitch*(int)Math.Round((sy-map.Top)/pitch);
            }
            full=false;
            // Keep only visited cells, with one-based chains so clearing
            // heads is sufficient on pool reuse. Compare exact coordinates
            // even at the off-lattice origin. Never enumerate hash order.
            int left=OriginX-map.Margin,columns=(2*map.Margin/pitch+1)|1;
            int Bucket(int x,int y)=>((y-map.Top)/pitch*columns+(x-left)/pitch)%limit;
            var heads=ArrayPool<int>.Shared.Rent(limit);
            var price=ArrayPool<double>.Shared.Rent(limit);
            var points=ArrayPool<TrailPoint>.Shared.Rent(limit);
            try
            {
                Array.Clear(heads,0,limit);
                var open=new Frontier<TrailPoint>(points.AsSpan(0,limit),price.AsSpan(0,limit));
                int count=1;
                points[0]=new TrailPoint { X=originX,Y=originY,Via=-1,Position=-1 };
                heads[Bucket(originX,originY)]=1;
                int from=0;
                while(from>=0)
                {
                    ref var current=ref points[from];
                    double ax=from==0 ? sx : current.X,ay=from==0 ? sy : current.Y;
                    if(from!=0 && Math.Abs(tx-ax)<=interval && Math.Abs(ty-ay)<=interval &&
                        Open(ax,ay,tx,ty))
                    {
                        // Erase grid stair steps only after a full sweep of
                        // each shortcut, including diagonal and close turns.
                        double x=tx,y=ty;
                        int last=0;
                        while(from>0)
                        {
                            int prev=points[from].Via;
                            if(!Open(prev==0 ? sx : points[prev].X,prev==0 ? sy : points[prev].Y,x,y))
                            {
                                x=points[from].X;y=points[from].Y;
                                if(reverse) { points[from].Next=last; last=from; }
                                else route.Push((points[from].X,points[from].Y));
                            }
                            from=prev;
                        }
                        // A goal-first search just traced the turns in
                        // travel order. Link them back into stack order.
                        for(;last!=0;last=points[last].Next)
                            route.Push((points[last].X,points[last].Y));
                        return true;
                    }
                    for(int j=-1;j<=1;j++)
                    for(int i=-1;i<=1;i++)
                    {
                        int x=(from==0?gx:current.X)+i*pitch,y=(from==0?gy:current.Y)+j*pitch;
                        if(x==current.X && y==current.Y) continue;
                        if(!map.Contains(x,y)) continue;
                        int bucket=Bucket(x,y),id=heads[bucket]-1;
                        while(id>=0 && (points[id].X!=x || points[id].Y!=y))
                            id=points[id].Next-1;
                        bool seen=id>=0;
                        double cost=current.Cost+Length(x-ax,y-ay);
                        if(seen && (points[id].Position<0 || points[id].Cost<=cost)) continue;
                        if(!Open(ax,ay,x,y)) continue;
                        if(!seen)
                        {
                            if(count==limit) { full=true; return false; }
                            id=count++;
                            // id is beyond the active heap. Its Heap field
                            // cannot contain a queued index yet.
                            points[id]=new TrailPoint { X=x,Y=y,Next=heads[bucket] };
                            heads[bucket]=id+1;
                        }
                        points[id].Cost=cost;
                        points[id].Via=from;
                        // Weighted A* prioritises progress through long
                        // catchments. A plain Euclidean priority spends the
                        // whole strip on small starting-area alternatives.
                        // This is a feasible route, never an optimality proof.
                        price[id]=cost+2*Length(tx-x,ty-y);
                        open.Decrease(id);
                    }
                    from=open.Take();
                }
                return false;
            }
            finally
            {
                ArrayPool<TrailPoint>.Shared.Return(points);
                ArrayPool<double>.Shared.Return(price);
                ArrayPool<int>.Shared.Return(heads);
            }
        }
    }
}
