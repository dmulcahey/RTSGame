#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;

namespace Crossing
{
    public static partial class Battlefield
    {
        // A map owns its ordered boxes. Quantize the four endpoint tests,
        // never the collision itself. A cell can add false positives, but
        // monotone conversion keeps every intersecting interval, including
        // the half-millimetre margin in Clip. Storage depends on box count,
        // independent of the dimensions of the board or the number of units.
        internal sealed class WallIndex
        {
            private const int Bins = 32;
            private readonly uint[] masks;
            private readonly int words, left, top;
            private readonly double sx, sy;
            internal readonly int Count;

            internal static WallIndex? Build((int L,int T,int R,int B)[] boxes) =>
                boxes.Length < 24 ? null : new WallIndex(boxes);

            private WallIndex((int L,int T,int R,int B)[] boxes)
            {
                Count=boxes.Length;
                words=(Count+31)>>5;
                int right=int.MinValue,bottom=int.MinValue;
                left=top=int.MaxValue;
                foreach(var w in boxes)
                {
                    left=Math.Min(left,w.L); right=Math.Max(right,w.R);
                    top=Math.Min(top,w.T); bottom=Math.Max(bottom,w.B);
                }
                sx=Bins/Math.Max(1.0,(double)right-left+1);
                sy=Bins/Math.Max(1.0,(double)bottom-top+1);
                masks=new uint[4*Bins*words];
                for(int i=0;i<Count;i++)
                {
                    var w=boxes[i];
                    uint bit=1u<<(i&31);
                    int word=i>>5;
                    masks[X(w.L-.5)*words+word]|=bit;
                    masks[(Bins+X(w.R+.5))*words+word]|=bit;
                    masks[(2*Bins+Y(w.T-.5))*words+word]|=bit;
                    masks[(3*Bins+Y(w.B+.5))*words+word]|=bit;
                }
                // Prefixes for left/top, suffixes for right/bottom.
                for(int axis=0;axis<4;axis++)
                {
                    int start=axis*Bins*words;
                    int step=(axis&1)==0 ? words : -words;
                    if(step<0) start+=(Bins-1)*words;
                    for(int bin=1;bin<Bins;bin++)
                    {
                        start+=step;
                        for(int i=start;i<start+words;i++) masks[i]|=masks[i-step];
                    }
                }
            }

            private int X(double value)=>(int)Math.Clamp((value-left)*sx,0,Bins-1);
            private int Y(double value)=>(int)Math.Clamp((value-top)*sy,0,Bins-1);

            internal struct Rows
            {
                private readonly uint[] masks;
                private readonly int l,t,r,b,words,count;
                private int word;
                private uint bits;

                internal Rows(WallIndex index,double x,double y,double tx,double ty)
                {
                    masks=index.masks;
                    words=index.words;
                    count=index.Count;
                    l=index.X(Math.Max(x,tx))*words;
                    r=(Bins+index.X(Math.Min(x,tx)))*words;
                    t=(2*Bins+index.Y(Math.Max(y,ty)))*words;
                    b=(3*Bins+index.Y(Math.Min(y,ty)))*words;
                    word=-1;
                    bits=0;
                }

                internal int Next()
                {
                    while(bits==0)
                    {
                        if(++word==words) return count;
                        bits=masks[l+word]&masks[r+word]&masks[t+word]&masks[b+word];
                    }
                    return (word<<5)+RidgeBits.TakeBit(ref bits);
                }
            }
        }

        // Clip a segment against both axes of each closed wall. One predicate for
        // movement, line of fire and vision, including shots parallel to a wall.
        internal static bool Clip(double a, double d, double low, double high, ref double enter, ref double leave)
        {
            // Margin also keeps rounded integer snapshots out of blocked cells.
            if (d == 0) return a >= low - 0.5 && a <= high + 0.5;
            double t = (low - 0.5 - a) / d, u = (high + 0.5 - a) / d;
            enter = Math.Max(enter, Math.Min(t, u));
            leave = Math.Min(leave, Math.Max(t, u));
            return enter <= leave;
        }

        internal static bool Clear((int L, int T, int R, int B)[] walls, double x, double y, double tx, double ty,
            bool siteSight = false, ReadOnlySpan<RidgeSite> structures = default, RidgeMap? survey=null,
            int halfX=RidgeLayout.Clearance,int halfY=RidgeLayout.Clearance,int first=0,
            WallIndex? index=null)
        {
            bool oriented=survey?.WorldScale==true;
            if (first==0 && oriented && !survey!.RiverClear(x,y,tx,ty,halfX,halfY)) return false;
            // Oriented walls already reject separated endpoints below. Plain
            // Clip can instead round an entry ratio just above one down to
            // one. Only a segment on the Int32 lattice guarantees at least
            // half a millimetre of separation for a rejected closed box.
            static bool Lattice(double v) => v>=int.MinValue && v<=int.MaxValue && Math.Truncate(v)==v;
            if(index!=null && !oriented && !(Lattice(x) && Lattice(y) && Lattice(tx) && Lattice(ty)))
                index=null;
            var rows=index==null ? default : new WallIndex.Rows(index,x,y,tx,ty);
            for (int i=first;i<walls.Length;i++)
            {
                // The indexed prefix ends exactly where moving traffic starts.
                if(index!=null && i<index.Count)
                {
                    i=rows.Next();
                    if(i==walls.Length) break;
                }
                var w=walls[i];
                if (oriented || siteSight && !structures.IsEmpty && i<structures.Length && structures[i].WorldScale)
                {
                    if (x<w.L-.5 && tx<w.L-.5 || x>w.R+.5 && tx>w.R+.5 ||
                        y<w.T-.5 && ty<w.T-.5 || y>w.B+.5 && ty>w.B+.5) continue;
                    if (siteSight && !structures.IsEmpty && i<structures.Length)
                    {
                        if (structures[i].IntersectsPath(x,y,tx,ty,0,0,true)) return false;
                        continue;
                    }
                    if (oriented && survey!.SiteWall(i,out var site))
                    {
                        if (site.IntersectsPath(x,y,tx,ty,halfX,halfY,false)) return false;
                        continue;
                    }
                }
                if (siteSight && ((x * 2 == w.L + w.R && y * 2 == w.T + w.B) ||
                                  (tx * 2 == w.L + w.R && ty * 2 == w.T + w.B))) continue;
                // Dock anchors and ships in the slip are off centre. Only
                // their own footprint is exempt from this sight ray.
                if(siteSight && !structures.IsEmpty && i<structures.Length && structures[i].Kind==Hull.Dock &&
                    ((x>=w.L && x<=w.R && y>=w.T && y<=w.B) ||
                     (tx>=w.L && tx<=w.R && ty>=w.T && ty<=w.B))) continue;
                // An exposed face can be a sight or weapon endpoint. Never
                // exempt the far face, a ray beyond it or a movement path.
                if(siteSight && !structures.IsEmpty && i<structures.Length && RidgeDesigns.Added(structures[i].Kind) &&
                    ((ty>=w.T && ty<=w.B && (tx==w.L && x<w.L || tx==w.R && x>w.R)) ||
                     (tx>=w.L && tx<=w.R && (ty==w.T && y<w.T || ty==w.B && y>w.B)))) continue;
                double enter = 0, leave = 1;
                if (Clip(x, tx - x, w.L, w.R, ref enter, ref leave) &&
                    Clip(y, ty - y, w.T, w.B, ref enter, ref leave)) return false;
            }
            return true;
        }

        // The seat's authorized map owns the river, deck permissions and
        // clearings. Walls, site arrays and clearance can still differ even
        // when map identity matches. Only static land edges enter the rows.
        [ThreadStatic] private static CornerRows[]? recent;
        static partial void RouteWork(bool reusedEdge);
        static partial void RoutePass(bool limited, int candidates);
        static partial void RouteCopied();
        static partial void RestoredCorners();
        static partial void RouteGuided(bool built);
        static partial void SectorWork(bool built);
        static partial void PortalVisits(int visits);
        private sealed class CornerRows
        {
            // Four tables share 1 MiB of edge bits per thread. Two bits per
            // directed edge give a table 1024 corners. Overflow uses Clear.
            private const int Tables=4;
            internal const int Limit=1024;
            internal SharedDestination? Destination;
            // Keep the original insertion order, including duplicate tangents.
            // Four bounded tables own at most 48 KiB of point data per thread.
            internal (int X,int Y,int Row)[]? Corners;
            internal double Extent;
            internal SectorField? Field;
            private readonly byte[][] cells=new byte[Limit][];
            private readonly Dictionary<(int,int),int> index=new();
            private readonly WeakReference<RidgeMap> owner;
            private int halfX,halfY;
            private (int,int,int,int)[]? walls;

            private CornerRows(RidgeMap map) => owner=new WeakReference<RidgeMap>(map);

            internal static CornerRows? Get(RidgeMap map,(int,int,int,int)[] geometry,int hx,int hy)
            {
                if(geometry.Length>Limit || map.Structures.Length>Limit || map.Supports.Length>Limit) return null;
                var pool=recent??=new CornerRows[Tables];
                int slot=0;
                while(slot<Tables && pool[slot] is { } row)
                {
                    if(row.halfX==hx && row.halfY==hy && row.owner.TryGetTarget(out var saved) && saved==map &&
                        (row.walls==null || row.walls.AsSpan().SequenceEqual(geometry)))
                        break;
                    slot++;
                }
                bool hit=slot<Tables && pool[slot]!=null;
                if(slot==Tables) slot--;
                var table=pool[slot]??new CornerRows(map);
                if(slot!=0) Array.Copy(pool,0,pool,1,slot);
                pool[0]=table;
                if(!hit)
                {
                    // A changing survey may only be queried once. Defer the
                    // copies and row work until the same owner asks again.
                    table.owner.SetTarget(map);
                    table.halfX=hx; table.halfY=hy;
                    table.walls=null;
                    table.Corners=null;
                    table.Field=null;
                    table.Destination=null;
                    return null;
                }
                // Owner identity fixes both site lists. The caller still owns geometry.
                if(table.walls!=null) return table;
                table.walls=((int,int,int,int)[])geometry.Clone();
                table.Destination=null;
                table.index.Clear();
                foreach(var line in table.cells) if(line!=null) Array.Clear(line,0,line.Length);
                return table;
            }

            internal int Id((int,int) point)
            {
                if(index.TryGetValue(point,out int id)) return id;
                if(index.Count==Limit) return -1;
                id=index.Count;
                index.Add(point,id);
                return id;
            }

            internal bool Allows(RidgeMap survey,WallIndex? index,int from,int to,double x,double y,int tx,int ty)
            {
                var line=cells[from]??=new byte[Limit/4];
                int at=to>>2, shift=(to&3)*2;
                int value=(line[at]>>shift)&3;
                if(value!=0) { RouteWork(true); return value==1; }
                bool free=Clear(walls!,x,y,tx,ty,survey:survey,halfX:halfX,halfY:halfY,index:index);
                line[at]|=(byte)((free?1:2)<<shift);
                return free;
            }
        }

        private const double Discount=255.0/256;
        private static double Length(double dx,double dy) => Math.Sqrt(dx*dx+dy*dy);
        private static double LocalLimit(double dx,double dy) => Length(dx,dy)*1.5+1;

        // The same clearance graph serves a squad even when each member
        // has a different formation slot. Link two local sectors through
        // their possible turning points. The graph's owner fixes the survey,
        // permissions and body dimensions. Never mix in parked tangents.
        private sealed class SectorField
        {
            // A sector spans a square regional group at ordinary pitch.
            // Its size affects work only. Keep one pair and at most one
            // ushort per graph point, including the query's goal slot.
            private static readonly double radius=
                Math.Ceiling(Math.Sqrt(RidgeFormation.RegionalMinimum))*RidgeFormation.DefaultPitch/2;
            private readonly ushort[] portals;
            private double left,right,top,bottom,west,east,north,south;
            private int count=-1;

            internal SectorField(int length) => portals=new ushort[length];

            internal ReadOnlySpan<ushort> Select(double x,double y,int tx,int ty,
                ReadOnlySpan<(int X,int Y,int Row)> points)
            {
                if(count>=0 && x>=left && x<=right && y>=top && y<=bottom &&
                    tx>=west && tx<=east && ty>=north && ty<=south)
                {
                    bool build=count==0;
                    if(build)
                    {
                        // The furthest pair bounds every local search ceiling.
                        // Each nearest point bounds one leg from below, using
                        // the same monotone operations as the exact ellipse.
                        double limit=LocalLimit(Math.Max(right-west,east-left),Math.Max(bottom-north,south-top));
                        PortalVisits(points.Length);
                        portals[count++]=0;
                        for(int i=1;i<points.Length;i++)
                        {
                            double px=points[i].X,py=points[i].Y;
                            double toGoal=Length(px-Math.Clamp(px,west,east),py-Math.Clamp(py,north,south));
                            double fromStart=Length(px-Math.Clamp(px,left,right),py-Math.Clamp(py,top,bottom));
                            if(toGoal*Discount+fromStart*Discount<limit) portals[count++]=(ushort)i;
                        }
                    }
                    SectorWork(build);
                    return portals.AsSpan(0,count);
                }
                left=x-radius; right=x+radius; top=y-radius; bottom=y+radius;
                west=tx-radius; east=tx+radius; north=ty-radius; south=ty+radius;
                // A moving front can touch many sectors once. Arm a new
                // pair on first contact and integrate it on the next visit.
                count=0;
                return default;
            }
        }

        // One destination per verified graph. Include the entire ordered
        // traffic suffix because parked boxes also contribute corners. This
        // owns geometric answers only. Order legality, hazard policy and
        // unit-specific safety checks remain with the caller on every trip.
        private sealed class SharedDestination
        {
            private int tx,ty,next;
            private (int,int,int,int)[] traffic=Array.Empty<(int,int,int,int)>();
            // The repeated-order trial cycles through three distinct starts.
            // Bound retained path storage to three corner rows, regardless
            // of army size. An evicted start simply runs forward again.
            private readonly (double X,double Y,(int,int)[]? Path,int Count)[] starts=
                new (double,double,(int,int)[]?,int)[3];
            internal int Scans;
            internal double[]? Distance;

            internal bool Matches(int x,int y,ReadOnlySpan<(int,int,int,int)> parked) =>
                x==tx && y==ty && parked.SequenceEqual(traffic);

            internal void Reset(int x,int y,ReadOnlySpan<(int,int,int,int)> parked)
            {
                tx=x; ty=y; next=Scans=0;
                Distance=null;
                if(traffic.Length!=parked.Length) traffic=parked.ToArray();
                else parked.CopyTo(traffic);
                for(int i=0;i<starts.Length;i++) starts[i].Count=0;
            }

            internal bool Copy(double x,double y,Stack<(int,int)> route)
            {
                foreach(var start in starts)
                {
                    if(start.Count==0 || start.X!=x || start.Y!=y) continue;
                    // Every successful stack contains at least its goal.
                    // A saved failure (-1) returns an empty stack here.
                    route.Clear();
                    for(int i=start.Count-1;i>=0;i--) route.Push(start.Path![i]);
                    return true;
                }
                return false;
            }

            internal void Remember(double x,double y,Stack<(int,int)>? route)
            {
                ref var start=ref starts[next];
                next=(next+1)%starts.Length;
                start.X=x; start.Y=y;
                start.Count=route?.Count??-1;
                if(route==null) return;
                if(start.Path==null || start.Path.Length<route.Count) start.Path=new (int,int)[route.Count];
                route.CopyTo(start.Path,0);
            }
        }

        private struct Corner
        {
            internal double Cost, Remaining;
            internal int Via, Row, X, Y;
            internal bool Settled;
        }

        // Site tangents and river crossings can add more than four points
        // per wall. Only expose initialized entries, including on a retry.
        private sealed class CornerList : IDisposable
        {
            private static readonly ArrayPool<(int X,int Y,int Row)> pool=ArrayPool<(int,int,int)>.Shared;
            private (int X,int Y,int Row)[] storage;
            internal int Count { get; private set; }
            internal CornerList(int length) => storage=pool.Rent(length);
            internal ReadOnlySpan<(int X,int Y,int Row)> Items => storage.AsSpan(0,Count);
            internal void Add((int X,int Y,int Row) point)
            {
                if(Count==storage.Length)
                {
                    var more=pool.Rent(checked(Count*2));
                    storage.CopyTo(more,0);
                    pool.Return(storage);
                    storage=more;
                }
                storage[Count++]=point;
            }
            public void Dispose() => pool.Return(storage);
        }

        // The rescue's two-aperture lane planner cannot route around several
        // independent obstacles. Search just their corners when a new order arrives.
        internal static Stack<(int X, int Y)>? Route(double x, double y, int tx, int ty,
            List<(int L, int T, int R, int B)>? parked, RidgeMap? survey,
            (int L,int T,int R,int B)[] geometry, RidgeCoast? sea = null,
            int halfX=-1,int halfY=-1,RidgeSite[]? piers=null,WallIndex? index=null)
        {
            if (survey == null && sea == null) throw new ArgumentNullException(nameof(survey));
            var oriented=halfX>=0 && halfY>=0 && survey?.WorldScale==true && sea==null ? survey : null;
            bool Forbidden(int px,int py)=>sea!=null ? !sea.Navigable(px,py) :
                oriented!=null ? !oriented.Contains(px,py) : survey!.Blocked(px,py);
            if (Forbidden(tx,ty)) return null;
            var walls = geometry;
            if (parked != null && parked.Count > 0)
            {
                var combined = new (int L, int T, int R, int B)[walls.Length + parked.Count];
                walls.CopyTo(combined, 0);
                parked.CopyTo(combined, walls.Length);
                walls = combined;
            }
            var route = new Stack<(int, int)>();
            route.Push((tx, ty));
            bool Free(double ax,double ay,double bx,double by)
            {
                if (!Clear(walls,ax,ay,bx,by,survey:oriented,halfX:halfX,halfY:halfY,index:index)) return false;
                if (piers!=null)
                    foreach (var pier in piers)
                        if (pier.IntersectsPath(ax,ay,bx,by,pier.Marine.HullRadius,pier.Marine.HullRadius,false))
                            return false;
                return true;
            }
            if (Free(x,y,tx,ty)) return route;
            if ((oriented!=null || piers!=null) && !Free(tx,ty,tx,ty)) return null;

            // Only static tests between known map corners are cacheable.
            // Dynamic boxes follow the static walls, with the same indexes
            // and clipping rules as the ordinary combined scan.
            var cache=oriented!=null && piers==null
                ? CornerRows.Get(oriented,geometry,halfX,halfY) : null;
            int fixedWalls=geometry.Length;
            var shared=cache?.Destination;
            if(shared!=null && !shared.Matches(tx,ty,walls.AsSpan(fixedWalls))) shared=null;
            if(shared!=null && shared.Copy(x,y,route))
            {
                RouteCopied();
                return route.Count==0 ? null : route;
            }
            bool traffic=false;
            bool Edge(int a,int b,double ax,double ay,int bx,int by)
            {
                if(a<0 || b<0) return Free(ax,ay,bx,by);
                return cache!.Allows(oriented!,index,a,b,ax,ay,bx,by) &&
                    (fixedWalls==walls.Length || Clear(walls,ax,ay,bx,by,survey:oriented,
                        halfX:halfX,halfY:halfY,first:fixedWalls));
            }

            // Parked traffic can replace a square corner with two tangent
            // points. Reuse the static graph only for an empty traffic suffix.
            // A different goal still occupies index zero on every query.
            var prepared=walls.Length==fixedWalls ? cache?.Corners : null;
            using var corners=prepared==null ? new CornerList(checked(1+4*walls.Length)) : null;
            bool Add(int px, int py)
            {
                if (Forbidden(px,py)) return false;
                // A corner's own cell stores only the static zero-length
                // clearance. Parked obstacles still decide which tangent wins.
                int row=!traffic && cache!=null ? cache.Id((px,py)) : -1;
                if (!Edge(row,row,px,py,px,py)) return false;
                corners!.Add((px,py,row));
                return true;
            }
            if(corners==null) RestoredCorners();
            else
            {
                corners.Add((tx,ty,-1));
                for (int i=0;i<walls.Length;i++)
                {
                    if(i==fixedWalls) traffic=true;
                    if (oriented!=null && oriented.SiteWall(i,out var site))
                    {
                        site.RouteCorners(halfX,halfY,Add);
                        continue;
                    }
                    var w=walls[i];
                    Add(w.L - 8, w.T - 8);
                    Add(w.R + 8, w.T - 8);
                    Add(w.L - 8, w.B + 8);
                    Add(w.R + 8, w.B + 8);
                }
                traffic=false;
                if (piers!=null)
                    foreach (var pier in piers)
                        pier.RouteCorners(pier.Marine.HullRadius,pier.Marine.HullRadius,Add);
                if (oriented!=null)
                    foreach (var p in oriented.RiverCorners(halfX,halfY)) Add(p.X,p.Y);
            }

            // A* keeps the original distance-then-index predecessor choice.
            // Distinct integer corners are at least 1 mm apart. Discounting
            // straight-line distance leaves at least 1/256 mm of slack per
            // such edge. Bound simple path length by corner count times four
            // times the maximum coordinate magnitude. Below 2^38 mm one
            // double ulp is at most 1/16384 mm. Fall back to a zero estimate
            // beyond that envelope so rounding cannot hide an equal route.
            // Index zero is supplied by this request, including in reverse
            // searches. Borrow the immutable rows without a per-actor copy.
            ReadOnlySpan<(int X,int Y,int Row)> points=prepared==null ? corners!.Items : prepared;
            double extent=0;
            if(prepared!=null) extent=cache!.Extent;
            else
            {
                foreach(var point in points.Slice(1))
                    extent=Math.Max(extent,Math.Max(Math.Abs((double)point.X),Math.Abs((double)point.Y)));
                if(cache!=null && walls.Length==fixedWalls && points.Length<=CornerRows.Limit)
                {
                    cache.Corners=points.ToArray();
                    cache.Corners[0]=default;
                    cache.Extent=extent;
                }
            }
            extent=Math.Max(extent,Math.Max(Math.Abs(x),Math.Abs(y)));
            extent=Math.Max(extent,Math.Max(Math.Abs((double)tx),Math.Abs((double)ty)));
            bool estimate=4*extent*points.Length<=(1L<<38);
            using var search=new RidgeCapacity.Scratch<Corner>(points.Length);
            var nodes=search.Items;
            // A route through a corner is at least the sum of its distances
            // to the two endpoints. On large graphs, try a local ellipse
            // first. A goal settled below the ceiling cannot be improved or
            // tied outside it. Preserve insertion order and retry the whole
            // graph on a miss. The tuning here changes work only.
            const int smallGraph=32;
            // A reverse pass scans at most N rows of N candidates. Wait
            // until forward queries for this exact destination have already
            // scanned that much. Short local searches, changing reports and
            // isolated goals keep the ordinary forward estimate. The cache's
            // existing row limit bounds both scratch space and retained data.
            if(cache!=null && estimate && points.Length>smallGraph &&
                points.Length<=CornerRows.Limit && walls.Length<=CornerRows.Limit)
            {
                if(shared==null)
                {
                    shared=cache.Destination??=new SharedDestination();
                    shared.Reset(tx,ty,walls.AsSpan(fixedWalls));
                }
                if(shared.Scans>=points.Length*points.Length)
                {
                    RouteGuided(shared.Distance==null);
                    shared.Distance??=Distances(points);
                }
            }
            else shared=null;
            var guide=shared?.Distance;
            // Relax incoming edges in the original direction. Distances
            // only tighten the discounted lower bound. Reversing a successor
            // chain would change equal-cost paths and even their first step.
            double[] Distances(ReadOnlySpan<(int X,int Y,int Row)> graph)
            {
                var distance=new double[graph.Length];
                Array.Fill(distance,double.PositiveInfinity);
                distance[0]=0;
                using var closedCorners=new RidgeCapacity.Scratch<bool>(graph.Length);
                var closed=closedCorners.Items;
                closed.Clear();
                for(int j=0;j>=0;)
                {
                    closed[j]=true;
                    var goal=j==0 ? (X:tx,Y:ty,Row:-1) : graph[j];
                    int next=-1;
                    double best=double.PositiveInfinity;
                    for(int i=1;i<graph.Length;i++)
                    {
                        if(closed[i]) continue;
                        ref readonly var origin=ref graph[i];
                        double dx=(double)origin.X-goal.X,dy=(double)origin.Y-goal.Y;
                        double cost=distance[j]+Math.Sqrt(dx*dx+dy*dy);
                        if(cost<distance[i] && Edge(origin.Row,goal.Row,origin.X,origin.Y,goal.X,goal.Y))
                            distance[i]=cost;
                        if(distance[i]<best) { next=i; best=distance[i]; }
                    }
                    j=next;
                }
                return distance;
            }
            double startX=x,startY=y;
            double bound=estimate && points.Length>smallGraph ? LocalLimit(x-tx,y-ty) : double.PositiveInfinity;
            ReadOnlySpan<ushort> corridor=default;
            if(shared!=null && prepared!=null)
                corridor=(cache!.Field??=new SectorField(points.Length)).Select(x,y,tx,ty,points);
            // On an unrestricted retry, a destination may be sealed off by
            // parked traffic even though the start reaches most of the map.
            // Trace incoming edges in their forward direction. Only an
            // exhausted component with no edge from the start proves a miss.
            // Stop at a small fixed work budget and leave A* in charge.
            bool Enclosed(ReadOnlySpan<Corner> graph,double sx,double sy)
            {
                Span<int> pocket=stackalloc int[8];
                pocket[0]=0;
                int end=1;
                for(int j=0;j<end;j++)
                {
                    ref readonly var dest=ref graph[pocket[j]];
                    if(j!=0 && Free(sx,sy,dest.X,dest.Y)) return false;
                    for(int i=1;i<graph.Length;i++)
                    {
                        if(pocket.Slice(0,end).IndexOf(i)>=0) continue;
                        ref readonly var source=ref graph[i];
                        if(!Edge(source.Row,dest.Row,source.X,source.Y,dest.X,dest.Y)) continue;
                        if(end==pocket.Length) return false;
                        pocket[end++]=i;
                    }
                }
                return true;
            }
            while(true)
            {
                bool limited=!double.IsPositiveInfinity(bound);
                int count=0;
                // An unrestricted retry always uses the whole graph.
                var selection=limited ? corridor : default;
                int visits=selection.IsEmpty ? points.Length : selection.Length;
                PortalVisits(visits);
                for(int n=0;n<visits;n++)
                {
                    int i=selection.IsEmpty ? n : selection[n];
                    var point=i==0 ? (X:tx,Y:ty,Row:-1) : points[i];
                    double remaining=estimate ? Length((double)point.X-tx,(double)point.Y-ty)*Discount : 0;
                    // Infinity excludes a corner only when the complete
                    // directed graph has no route from it to this goal.
                    if(guide!=null) remaining=Math.Max(remaining,guide[i]*Discount);
                    if (remaining>=bound) continue;
                    if (limited && i>0)
                    {
                        if (remaining+Length(point.X-startX,point.Y-startY)*Discount>=bound) continue;
                    }
                    nodes[count++]=new Corner { Cost=double.PositiveInfinity, Via=-1,
                        Row=point.Row,X=point.X,Y=point.Y,Remaining=remaining };
                }
                RoutePass(limited,count);
                if(!limited && count>smallGraph && Enclosed(nodes.Slice(0,count),startX,startY)) break;
                int from=-1, source=-1, scans=0;
                x=startX; y=startY;
                double cost=0;
                while(from!=0)
                {
                    scans+=count;
                    int next=-1;
                    double best=bound;
                    for(int i=0;i<count;i++)
                    {
                        ref var node=ref nodes[i];
                        if(node.Settled) continue;
                        double dx=node.X-x,dy=node.Y-y;
                        double total=cost+Math.Sqrt(dx*dx+dy*dy);
                        // A later predecessor may have reached this corner first.
                        // Zero-length duplicate edges cannot replace an arrival.
                        int old=node.Via;
                        bool earlier=estimate && total==node.Cost && total>cost && old>=0 &&
                            (cost<nodes[old].Cost || cost==nodes[old].Cost && from<old);
                        if((total<node.Cost || earlier) &&
                            (!estimate || total+node.Remaining<bound && (i==0 || total+node.Remaining<nodes[0].Cost)) &&
                            Edge(source,node.Row,x,y,node.X,node.Y))
                        {
                            node.Cost=total;
                            node.Via=from;
                        }
                        double priority=node.Cost+node.Remaining;
                        if(priority<best) { next=i; best=priority; }
                    }
                    if(next<0) break;
                    RouteWork(false);
                    nodes[next].Settled=true;
                    from=next;
                    cost=nodes[from].Cost;
                    x=nodes[from].X; y=nodes[from].Y;
                    source=nodes[from].Row;
                }
                if(shared!=null && guide==null) shared.Scans+=scans;
                if(from==0)
                {
                    for(int i=nodes[0].Via;i>=0;i=nodes[i].Via) route.Push((nodes[i].X,nodes[i].Y));
                    shared?.Remember(startX,startY,route);
                    return route;
                }
                if(!limited) break;
                bound=double.PositiveInfinity;
            }
            shared?.Remember(startX,startY,null);
            return null;
        }
    }
}
