#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public static partial class Battlefield
    {
        public const int RidgeMinX = RidgeLayout.MinX, RidgeMaxX = RidgeLayout.MaxX,
            RidgeMinY = RidgeLayout.MinY, RidgeMaxY = RidgeLayout.MaxY;

        // Symmetric starts. Narrows offers three crossings, Divide two staggered ridges.
        private static readonly (int L, int T, int R, int B)[][] Walls =
        {
            new[] { (430,100,570,245), (430,355,570,500) },
            new[] { (300,0,370,210), (630,390,700,600), (300,340,370,510), (630,90,700,260) },
            Array.Empty<(int,int,int,int)>()
        };

        public static (int X, int Y)[] Sites(Arena map) => map switch
        {
            Arena.Ridge => Array.Empty<(int X, int Y)>(),
            Arena.Narrows => new[] { (210,300), (500,52), (500,300), (500,548), (790,300) },
            Arena.Divide => new[] { (185,165), (495,115), (500,300), (505,485), (815,435) },
            _ => throw new ArgumentOutOfRangeException(nameof(map))
        };

        public static bool Blocked(Arena map, int x, int y)
        {
            if (map == Arena.Ridge)
            {
                return RidgeMap.Reference.Blocked(x,y);
            }
            else if ((uint)x > 1000 || (uint)y > 600) return true;
            foreach (var w in Walls[(int)map])
                if (x >= w.L && x <= w.R && y >= w.T && y <= w.B) return true;
            return false;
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

        internal static bool Clear(Arena map, double x, double y, double tx, double ty) =>
            map == Arena.Ridge ? RidgeMap.Reference.Clear(x,y,tx,ty) : Clear(Walls[(int)map], x, y, tx, ty);

        // A gun or a target can be at the centre of its own foundation.
        // Exempt only that footprint, never a terrain wall or third site.
        public static bool Visible(Arena map, int x, int y, int tx, int ty) =>
            map != Arena.Ridge ? Clear(map, x, y, tx, ty) :
                RidgeMap.Reference.Visible(x,y,tx,ty);

        internal static bool Clear((int L, int T, int R, int B)[] walls, double x, double y, double tx, double ty,
            bool siteSight = false, RidgeSite[]? structures = null, RidgeMap? survey=null,
            int halfX=RidgeLayout.Clearance,int halfY=RidgeLayout.Clearance,int first=0)
        {
            bool oriented=survey?.WorldScale==true;
            if (first==0 && oriented && !survey!.RiverClear(x,y,tx,ty,halfX,halfY)) return false;
            for (int i=first;i<walls.Length;i++)
            {
                var w=walls[i];
                if (oriented || siteSight && structures!=null && i<structures.Length && structures[i].WorldScale)
                {
                    if (x<w.L-.5 && tx<w.L-.5 || x>w.R+.5 && tx>w.R+.5 ||
                        y<w.T-.5 && ty<w.T-.5 || y>w.B+.5 && ty>w.B+.5) continue;
                    if (siteSight && structures!=null && i<structures.Length)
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
                if(siteSight && structures!=null && i<structures.Length && structures[i].Kind==Hull.Dock &&
                    ((x>=w.L && x<=w.R && y>=w.T && y<=w.B) ||
                     (tx>=w.L && tx<=w.R && ty>=w.T && ty<=w.B))) continue;
                // An exposed face can be a sight or weapon endpoint. Never
                // exempt the far face, a ray beyond it or a movement path.
                if(siteSight && structures!=null && i<structures.Length && RidgeDesigns.Added(structures[i].Kind) &&
                    ((ty>=w.T && ty<=w.B && (tx==w.L && x<w.L || tx==w.R && x>w.R)) ||
                     (tx>=w.L && tx<=w.R && (ty==w.T && y<w.T || ty==w.B && y>w.B)))) continue;
                double enter = 0, leave = 1;
                if (Clip(x, tx - x, w.L, w.R, ref enter, ref leave) &&
                    Clip(y, ty - y, w.T, w.B, ref enter, ref leave)) return false;
            }
            return true;
        }

        // Only static land tests can be shared. The map owns the river and
        // deck state. Walls, site arrays and clearance can differ even when
        // the map identity matches. Never carry a route or a traffic verdict.
        [ThreadStatic] private static CornerRows[]? recent;
        static partial void RouteWork(bool reusedEdge);
        private sealed class CornerRows
        {
            // Four tables share 1 MiB of edge bits per thread. Two bits per
            // directed edge give a table 1024 corners. Overflow uses Clear.
            private const int Tables=4, Limit=1024;
            private readonly byte[][] cells=new byte[Limit][];
            private readonly Dictionary<(int,int),int> index=new();
            private readonly WeakReference<RidgeMap> owner;
            private int halfX,halfY;
            private (int,int,int,int)[]? walls;
            private RidgeSite[] sites=Array.Empty<RidgeSite>(),supports=Array.Empty<RidgeSite>();

            private CornerRows(RidgeMap map) => owner=new WeakReference<RidgeMap>(map);

            private static bool Same(RidgeSite[] a,RidgeSite[] b)
            {
                if(a.Length!=b.Length) return false;
                for(int i=0;i<a.Length;i++) if(!a[i].SameOccupancy(b[i])) return false;
                return true;
            }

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
                    return null;
                }
                if(table.walls!=null &&
                    Same(table.sites,map.Structures) && Same(table.supports,map.Supports)) return table;
                table.walls=((int,int,int,int)[])geometry.Clone();
                table.sites=(RidgeSite[])map.Structures.Clone();
                table.supports=(RidgeSite[])map.Supports.Clone();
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

            internal bool Allows(RidgeMap survey,int from,int to,double x,double y,int tx,int ty)
            {
                var line=cells[from]??=new byte[Limit/4];
                int at=to>>2, shift=(to&3)*2;
                int value=(line[at]>>shift)&3;
                if(value!=0) { RouteWork(true); return value==1; }
                bool free=Clear(walls!,x,y,tx,ty,survey:survey,halfX:halfX,halfY:halfY);
                line[at]|=(byte)((free?1:2)<<shift);
                return free;
            }
        }

        private struct Corner
        {
            internal double Cost, Remaining;
            internal int Via, Row;
            internal bool Settled;
        }

        // The rescue's two-aperture lane planner cannot route around several
        // independent obstacles. Search just their corners when a new order arrives.
        internal static Stack<(int X, int Y)>? Route(Arena map, double x, double y, int tx, int ty,
            List<(int L, int T, int R, int B)>? parked = null, RidgeMap? survey = null,
            (int L,int T,int R,int B)[]? geometry = null, RidgeCoast? sea = null,
            int halfX=-1,int halfY=-1,RidgeSite[]? piers=null)
        {
            if (map == Arena.Ridge && survey == null && sea == null) return RidgeMap.Reference.Route(x,y,tx,ty,parked);
            var oriented=halfX>=0 && halfY>=0 && survey?.WorldScale==true && sea==null ? survey : null;
            bool Forbidden(int px,int py)=>sea!=null ? !sea.Navigable(px,py) :
                oriented!=null ? !oriented.Contains(px,py) : survey?.Blocked(px,py) ?? Blocked(map,px,py);
            if ((sea!=null || survey!=null) && Forbidden(tx,ty)) return null;
            var walls = geometry ?? Walls[(int)map];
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
                if (!Clear(walls,ax,ay,bx,by,survey:oriented,halfX:halfX,halfY:halfY)) return false;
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
            var cache=oriented!=null && geometry!=null && piers==null
                ? CornerRows.Get(oriented,geometry,halfX,halfY) : null;
            int fixedWalls=geometry?.Length??walls.Length, trafficStart=0;
            bool Edge(int a,int b,double ax,double ay,int bx,int by)
            {
                if(a<0 || b<0) return Free(ax,ay,bx,by);
                return cache!.Allows(oriented!,a,b,ax,ay,bx,by) &&
                    (fixedWalls==walls.Length || Clear(walls,ax,ay,bx,by,survey:oriented,
                        halfX:halfX,halfY:halfY,first:fixedWalls));
            }

            var points = new List<(int X,int Y)>(1+4*walls.Length) { (tx,ty) };
            bool Add(int px, int py)
            {
                if (Forbidden(px,py) || !Free(px,py,px,py)) return false;
                points.Add((px,py));
                return true;
            }
            for (int i=0;i<walls.Length;i++)
            {
                if(i==fixedWalls) trafficStart=points.Count;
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
            int trafficEnd=trafficStart==0 ? 0 : points.Count;
            if (piers!=null)
                foreach (var pier in piers)
                    pier.RouteCorners(pier.Marine.HullRadius,pier.Marine.HullRadius,Add);
            if (oriented!=null)
                foreach (var p in oriented.RiverCorners(halfX,halfY)) Add(p.X,p.Y);

            // A* keeps the original distance-then-index predecessor choice.
            // Distinct integer corners are at least 1 mm apart. Discounting
            // straight-line distance leaves at least 1/256 mm of slack per
            // such edge. Bound simple path length by corner count times four
            // times the maximum coordinate magnitude. Below 2^38 mm one
            // double ulp is at most 1/16384 mm. Fall back to a zero estimate
            // beyond that envelope so rounding cannot hide an equal route.
            double extent=Math.Max(Math.Abs(x),Math.Abs(y));
            foreach(var point in points)
                extent=Math.Max(extent,Math.Max(Math.Abs((double)point.X),Math.Abs((double)point.Y)));
            bool estimate=4*extent*points.Count<=(1L<<38);
            using var search=new RidgeCapacity.Scratch<Corner>(points.Count);
            var nodes=search.Items;
            for(int i=0;i<points.Count;i++)
            {
                double dx=(double)points[i].X-tx,dy=(double)points[i].Y-ty;
                bool fixedPoint=i!=0 && (i<trafficStart || i>=trafficEnd);
                nodes[i]=new Corner { Cost=double.PositiveInfinity, Via=-1,
                    Row=cache!=null && fixedPoint ? cache.Id(points[i]) : -1,
                    Remaining=estimate ? Math.Sqrt(dx*dx+dy*dy)*(255.0/256) : 0 };
            }
            int from=-1, source=-1;
            double cost=0;
            while(from!=0)
            {
                int next=-1;
                double best=double.PositiveInfinity;
                for(int i=0;i<points.Count;i++)
                {
                    ref var node=ref nodes[i];
                    if(node.Settled) continue;
                    var p=points[i];
                    double dx=p.X-x,dy=p.Y-y;
                    double total=cost+Math.Sqrt(dx*dx+dy*dy);
                    // A later predecessor may have reached this corner first.
                    // Zero-length duplicate edges cannot replace an arrival.
                    int old=node.Via;
                    bool earlier=estimate && total==node.Cost && total>cost && old>=0 &&
                        (cost<nodes[old].Cost || cost==nodes[old].Cost && from<old);
                    if((total<node.Cost || earlier) && (!estimate || i==0 || total+node.Remaining<nodes[0].Cost) &&
                        Edge(source,node.Row,x,y,p.X,p.Y))
                    {
                        node.Cost=total;
                        node.Via=from;
                    }
                    double priority=node.Cost+node.Remaining;
                    if(priority<best) { next=i; best=priority; }
                }
                if(next<0) return null;
                RouteWork(false);
                nodes[next].Settled=true;
                from=next;
                cost=nodes[from].Cost;
                (x,y)=points[from];
                source=nodes[from].Row;
            }
            for(int i=nodes[0].Via;i>=0;i=nodes[i].Via) route.Push(points[i]);
            return route;
        }
    }
}
