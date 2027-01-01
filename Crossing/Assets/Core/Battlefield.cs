#nullable enable
using System;
using System.Buffers;
using System.Threading;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Match-owned searches never lend native storage to a map or a
        // thread cache. The actor lease retires their columns at the join.
        private readonly Battlefield.RouteStorage routeStorage=new();
        internal Battlefield.RouteStorage Navigation => routeStorage;

        // Standalone previews retain managed graph rows. A live table is
        // instead bound to one match and uses the allocator of that match.
        internal sealed class RouteColumn<T> where T:unmanaged
        {
            private readonly PhaseColumn<T> rows;
            private T[]? preview;
            internal RouteColumn(bool bits=false) => rows=new PhaseColumn<T>(ColumnUse.Routing,bits);
            internal Span<T> Span => preview==null ? rows.Span : preview.AsSpan();
            internal Span<T> Reserve(Duel? game,int count,int keep=0)
            {
                if(game!=null) return rows.Reserve(game,count,keep);
                if(preview==null || preview.Length<count)
                {
                    var next=new T[count];
                    if(keep!=0) preview!.AsSpan(0,keep).CopyTo(next);
                    preview=next;
                }
                return preview.AsSpan(0,count);
            }
        }
    }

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
            // A local segment uses one cell of this same quantizer. Its first
            // and past-last possible mask words fit in two bytes or we retain
            // the original full range. Zero denotes an empty static prefix.
            private readonly ushort[]? local;
            private readonly int words, left, top;
            private readonly double sx, sy;
            internal readonly int Count,Grade;

            internal static WallIndex? Build((int L,int T,int R,int B)[] boxes,int grade=RidgeMap.CliffRise) =>
                boxes.Length < 24 && grade==RidgeMap.CliffRise ? null : new WallIndex(boxes,grade);

            private WallIndex((int L,int T,int R,int B)[] boxes,int grade)
            {
                Grade=grade;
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
                if(words>1 && words<=byte.MaxValue) local=new ushort[Bins*Bins];
                for(int i=0;i<Count;i++)
                {
                    var w=boxes[i];
                    uint bit=1u<<(i&31);
                    int word=i>>5;
                    int l=X(w.L-.5),r=X(w.R+.5),t=Y(w.T-.5),b=Y(w.B+.5);
                    masks[l*words+word]|=bit;
                    masks[(Bins+r)*words+word]|=bit;
                    masks[(2*Bins+t)*words+word]|=bit;
                    masks[(3*Bins+b)*words+word]|=bit;
                    if(local==null) continue;
                    // These are exactly the cells whose four masks include
                    // this box. Input order gives increasing word numbers.
                    for(int y=t;y<=b;y++)
                    for(int cell=y*Bins+l;cell<=y*Bins+r;cell++)
                    {
                        int prior=local[cell];
                        int start=prior==0 ? word : prior&byte.MaxValue;
                        local[cell]=(ushort)(((word+1)<<8)|start);
                    }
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
                    int x0=index.X(Math.Min(x,tx)),x1=index.X(Math.Max(x,tx));
                    int y0=index.Y(Math.Min(y,ty)),y1=index.Y(Math.Max(y,ty));
                    l=x1*words;
                    r=(Bins+x0)*words;
                    t=(2*Bins+y1)*words;
                    b=(3*Bins+y0)*words;
                    word=-1;
                    bits=0;
                    // Offsets above always use the full stride. End the
                    // narrowed scan at count so appended traffic still runs.
                    if(x0==x1 && y0==y1 && index.local!=null)
                    {
                        int span=index.local[y0*Bins+x0];
                        word=(span&byte.MaxValue)-1;
                        words=span>>8;
                    }
                }

#if CROSSING_CHECKS
                internal int RemainingWords => words-word-1;
#endif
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
        internal const double ClipMargin = .5;

        internal static bool Clip(double a, double d, double low, double high, ref double enter, ref double leave)
        {
            // Margin also keeps rounded integer snapshots out of blocked cells.
            if (d == 0) return a >= low - ClipMargin && a <= high + ClipMargin;
            double t = (low - ClipMargin - a) / d, u = (high + ClipMargin - a) / d;
            enter = Math.Max(enter, Math.Min(t, u));
            leave = Math.Min(leave, Math.Max(t, u));
            return enter <= leave;
        }

        // Tests observe the effective selection and the rows actually visited.
        // Both calls compile away outside the checks assembly.
        static partial void ClearanceWork(Array walls,ref WallIndex? index,bool visit);

        internal static bool Clear((int L, int T, int R, int B)[] walls, double x, double y, double tx, double ty,
            bool siteSight = false, ReadOnlySpan<RidgeSite> structures = default, RidgeMap? survey=null,
            int halfX=RidgeLayout.Clearance,int halfY=RidgeLayout.Clearance,int first=0,
            WallIndex? index=null)
        {
            if (first==0 && survey!=null &&
                (!survey.RiverClear(x,y,tx,ty,halfX,halfY) ||
                 !survey.Coast.CutsClear(x,y,tx,ty,halfX,halfY) ||
                 !survey.GroundPassage(x,y,tx,ty,halfX,halfY,index?.Grade??RidgeMap.CliffRise))) return false;
            // Oriented walls already reject separated endpoints below. Plain
            // Clip can instead round an entry ratio just above one down to
            // one. Only a segment on the Int32 lattice guarantees at least
            // half a millimetre of separation for a rejected closed box.
            static bool Lattice(double v) => v>=int.MinValue && v<=int.MaxValue && Math.Truncate(v)==v;
            if(index!=null && survey==null && !(Lattice(x) && Lattice(y) && Lattice(tx) && Lattice(ty)))
                index=null;
            ClearanceWork(walls,ref index,visit:false);
            var rows=index==null ? default : new WallIndex.Rows(index,x,y,tx,ty);
            for (int i=first;i<walls.Length;i++)
            {
                // The indexed prefix ends exactly where moving traffic starts.
                if(index!=null && i<index.Count)
                {
                    i=rows.Next();
                    if(i==walls.Length) break;
                }
                ClearanceWork(walls,ref index,visit:true);
                var w=walls[i];
                bool siteRay=siteSight && i<structures.Length;
                if (survey!=null || siteRay)
                {
                    if (x<w.L-.5 && tx<w.L-.5 || x>w.R+.5 && tx>w.R+.5 ||
                        y<w.T-.5 && ty<w.T-.5 || y>w.B+.5 && ty>w.B+.5) continue;
                    if (siteRay)
                    {
                        if (structures[i].IntersectsPath(x,y,tx,ty,0,0,true)) return false;
                        continue;
                    }
                    if (survey!=null && survey.SiteWall(i,out var site))
                    {
                        if (site.IntersectsPath(x,y,tx,ty,halfX,halfY,false)) return false;
                        continue;
                    }
                }
                if (siteSight && ((x * 2 == w.L + w.R && y * 2 == w.T + w.B) ||
                                  (tx * 2 == w.L + w.R && ty * 2 == w.T + w.B))) continue;
                double enter = 0, leave = 1;
                if (Clip(x, tx - x, w.L, w.R, ref enter, ref leave) &&
                    Clip(y, ty - y, w.T, w.B, ref enter, ref leave) &&
                    (survey==null || !survey.DryTidalMargin(i,w,x,y,tx,ty,halfX,halfY,enter,leave))) return false;
            }
            return true;
        }

        // The seat's authorized map owns the river, deck permissions and
        // clearings. Walls, site arrays and clearance can still differ even
        // when map identity matches. Only static land edges enter the rows.
        [ThreadStatic] private static CornerRows[]? recent;

        internal sealed class RouteStorage
        {
            internal readonly Duel.RouteBatch Marches=new();
            internal readonly CornerRows[] Tables=new CornerRows[CornerRows.Tables];
            internal readonly Duel.RouteColumn<Corner> Search=new();
            internal readonly Duel.RouteColumn<Turn> Turns=new();
            internal readonly TurnTiles.Scratch TileScratch=new();
            private readonly Duel.RouteColumn<ReceivingEdges.Row> receivingRows=new();
            internal ReceivingEdges? Receiving { get; private set; }
            private int inUse;

            internal ReceivingLease Receive(Duel game,RidgeMap map,Hull kind,List<(int L,int T,int R,int B)>? traffic)
            {
                if(traffic is not { Count:>0 }) return default;
                var layer=map.ConvoyWalls(kind);
                if(layer.Boxes.Length<=CornerRows.Limit) return default;
                if(Receiving!=null) throw new InvalidOperationException("A receiver search still owns the edge rows.");
                receivingRows.Reserve(game,ReceivingEdges.Capacity).Clear();
                Receiving=new ReceivingEdges(map,layer,traffic,receivingRows);
                return new ReceivingLease(this);
            }

            internal readonly struct ReceivingLease : IDisposable
            {
                private readonly RouteStorage? owner;
                internal ReceivingLease(RouteStorage owner) => this.owner=owner;
                public void Dispose()
                {
                    if(owner!=null) owner.Receiving=null;
                }
            }

            internal readonly ref struct Lease
            {
                private readonly RouteStorage? owner;
                internal Lease(RouteStorage? owner)
                {
                    this.owner=owner;
                    if(owner!=null && System.Threading.Interlocked.Exchange(ref owner.inUse,1)!=0)
                        throw new InvalidOperationException("A route search still owns the match columns.");
                }
                public void Dispose()
                {
                    if(owner!=null) System.Threading.Volatile.Write(ref owner.inUse,0);
                }
            }
        }

        // One loaded-receiver search can ask the same oversized turning
        // graph about several different stands. Share exact directed sweeps,
        // never destinations, partial routes or denials across searches.
        internal sealed class ReceivingEdges
        {
            // 32K exact rows fit under 1 MiB in the existing routing
            // allocation. A collision merely falls through to Clear.
            internal const int Capacity=1<<15;
            internal struct Row
            {
                internal (int AX,int AY,int BX,int BY) Edge;
                internal byte Result;
            }

            private readonly RidgeMap map;
            private readonly RidgeMap.ClearanceLayer layer;
            private readonly List<(int L,int T,int R,int B)> owner;
            private readonly (int L,int T,int R,int B)[] parked;
            private readonly Duel.RouteColumn<Row> rows;

            internal ReceivingEdges(RidgeMap map,RidgeMap.ClearanceLayer layer,List<(int L,int T,int R,int B)> owner,
                Duel.RouteColumn<Row> rows)
            {
                this.map=map;
                this.layer=layer;
                this.owner=owner;
                parked=owner.ToArray();
                this.rows=rows;
            }

            internal bool Matches(RidgeMap? survey,RidgeMap.ClearanceLayer? land,List<(int L,int T,int R,int B)>? traffic,
                (int L,int T,int R,int B)[] geometry,WallIndex? index,int hx,int hy)
            {
                if(map!=survey || land!=layer || traffic!=owner || owner.Count!=parked.Length ||
                    geometry!=layer.Boxes || index!=layer.Index || hx!=layer.HalfX || hy!=layer.HalfY) return false;
                for(int i=0;i<parked.Length;i++)
                    if(owner[i]!=parked[i]) return false;
                return true;
            }

            internal int Slot(double ax,double ay,double bx,double by,out (int AX,int AY,int BX,int BY) edge)
            {
                edge=unchecked(((int)ax,(int)ay,(int)bx,(int)by));
                if(edge.AX!=ax || edge.AY!=ay || edge.BX!=bx || edge.BY!=by) return -1;
                uint hash=unchecked((uint)edge.AX*0x9E3779B1u ^ (uint)edge.AY*0x85EBCA77u ^
                    (uint)edge.BX*0xC2B2AE3Du ^ (uint)edge.BY*0x27D4EB2Fu);
                return (int)((hash ^ (hash>>16))&(Capacity-1));
            }

            internal byte Read(int slot,(int AX,int AY,int BX,int BY) edge)
            {
                ref readonly var row=ref rows.Span[slot];
                return row.Edge==edge ? row.Result : (byte)0;
            }

            internal void Remember(int slot,(int AX,int AY,int BX,int BY) edge,bool clear) =>
                rows.Span[slot]=new Row { Edge=edge,Result=(byte)(clear ? 1 : 2) };
        }

        // The caller must dispose after its last span read. Preview-only
        // searches keep the original pooled scratch lifetime.
        private readonly ref struct SearchRows<T> where T:unmanaged
        {
            private readonly T[]? rental;
            internal readonly Span<T> Items;
            internal SearchRows(Span<T> rows) { rental=null; Items=rows; }
            internal SearchRows(Duel? game,Duel.RouteColumn<T>? store,int count)
            {
                rental=store==null ? ArrayPool<T>.Shared.Rent(count) : null;
                Items=store==null ? rental.AsSpan(0,count) : store.Reserve(game,count);
            }
            public void Dispose()
            {
                if(rental!=null) ArrayPool<T>.Shared.Return(rental,clearArray:true);
            }
        }

        // Append the approach to the arrival stack in travel order. All
        // component searches are complete before borrowing their turn rows.
        internal static void Prepend(Duel? game,Stack<(int X,int Y)> path,Stack<(int X,int Y)> approach,
            double? skipX=null,double skipY=0) =>
            Join(game,path,approach,null,skipX,skipY);

        // A final straight leg goes below the existing turns. The scratch
        // holds all approach points before we reuse the caller's stack.
        internal static void Append(Duel? game,Stack<(int X,int Y)> path,(int X,int Y) destination) =>
            Join(game,path,path,destination,null,0);

        private static void Join(Duel? game,Stack<(int X,int Y)> path,Stack<(int X,int Y)> approach,
            (int X,int Y)? destination,double? skipX,double skipY)
        {
            using var lease=new RouteStorage.Lease(game?.Navigation);
            using var scratch=new SearchRows<Turn>(game,game?.Navigation.Turns,approach.Count);
            var steps=scratch.Items;
            int end=0;
            foreach(var p in approach) steps[end++]=new Turn(p.X,p.Y,0);
            if(destination.HasValue)
            {
                path.Clear();
                path.Push(destination.Value);
            }
            for(int i=end-1;i>=0;--i)
                if(i>0 || steps[i].X!=skipX || steps[i].Y!=skipY) path.Push((steps[i].X,steps[i].Y));
        }

        internal readonly struct Turn
        {
            internal readonly int X,Y,Row;
            internal Turn(int x,int y,int row) { X=x; Y=y; Row=row; }
        }

        // A complete corner retry tests long diagonal sweeps between all
        // reachable turns. A crossing of a tile boundary has a known point
        // inside the traveller: the nearest transverse half-cell centre.
        // Use the same necessary terrain test as TerrainPocket. No inference
        // about the rest of the line, travel direction or a moving obstacle.
        private sealed class CrossSections : IDisposable
        {
            private const int Pitch=RidgeMap.ReliefPitch,Shift=RidgeTileRanges.Shift;
            internal const int Minimum=Pitch/2+2;
            private readonly RidgeMap map;
            private readonly int left,top,nx,ny,start,radius;
            private readonly RidgeMap.ClearanceLayer layer;
            private readonly byte[] cells;
            internal CrossSections(RidgeMap map,RidgeMap.ClearanceLayer layer)
            {
                this.map=map; this.layer=layer;
                int half=layer.HalfX;
                left=RidgeLayout.OriginX-map.Margin;
                top=map.Top;
                radius=half-Pitch/2-1;
                int dx=map.Margin*2,dy=map.Bottom-top;
                nx=dx/Pitch+1; ny=dy/Pitch+1;
                start=checked(ny*((dx>>Shift)+1));
                int size=checked(start+nx*((dy>>Shift)+1));
                cells=ArrayPool<byte>.Shared.Rent(size);
                Array.Clear(cells,0,size);
            }
            public void Dispose()=>ArrayPool<byte>.Shared.Return(cells);

            internal bool Blocked(ForwardCorners graph,int from,int to)
            {
                if(from<=0 || to<=0) return false;
                var points=graph.Points;
                ref readonly var a=ref points[from];
                ref readonly var b=ref points[to];
                if(!Blocked(a.X,a.Y,b.X,b.Y)) return false;
                CrossSectionMiss(map,layer,from,to);
                return true;
            }

            internal bool Blocked(int x,int y,int tx,int ty)
            {
                if(Math.Abs(tx-x)>=Math.Abs(ty-y))
                    return Cross(x,y,tx,ty,left,top,ny,0,false);
                return Cross(y,x,ty,tx,top,left,nx,start,true);
            }

            private bool Cross(int x,int y,int tx,int ty,int a,int b,int stride,int offset,bool swap)
            {
                if(x>tx) { (x,tx)=(tx,x); (y,ty)=(ty,y); }
                int first=((x-a)>>Shift)+1,last=(tx-a-1)>>Shift;
                if(first>last) return false;
                double slope=(double)(ty-y)/(tx-x);
                for(int i=first;i<=last;i++)
                {
                    int p=a+(i<<Shift);
                    int j=(int)((y-b+(p-x)*slope)/Pitch);
                    ref byte state=ref cells[offset+i*stride+j];
                    if(state==0)
                    {
                        int q=b+j*Pitch+Pitch/2;
                        int ax=swap?q:p,ay=swap?p:q;
                        // The spare millimetre absorbs interpolation error.
                        // Wrecks permit separating strides. Never use their
                        // point occupancy to reject a directed sweep.
                        bool closed=map.Contains(ax,ay) && (map.TerrainBarrier(ax,ay) ||
                            map.Coast.WaterIndex.Contains(ax,ay) ||
                            !map.Coast.CutsClear(ax,ay,ax,ay,radius,radius) ||
                            !map.TimberClear(ax,ay,ax,ay,radius,radius));
                        state=(byte)(closed ? 2 : 1);
                    }
                    if(state==2) return true;
                }
                return false;
            }
        }
        static partial void CrossSectionMiss(RidgeMap map,RidgeMap.ClearanceLayer layer,int from,int to);
        static partial void TrafficDenied(int additions);

        // A detailed inlet can exceed the dense table's wall or turn limit.
        // Retain only the immutable, ordered turns of that exact clearance
        // layer. Row numbers belong to a writer's edge table, never the map.
        internal sealed class ForwardCorners : TrailSearch
        {
            private readonly Turn[] rows;
            private readonly RidgeTileRanges? tiles;
            internal ReadOnlySpan<Turn> Points=>rows;
            internal readonly double Extent;
            // Site tangents are reconstructed between the terrain and
            // water walls. Parked boxes precede shoreline and deck turns.
            private readonly int terrain,water,coast;
            internal ReadOnlySpan<Turn> Terrain=>rows.AsSpan(1,terrain-1);
            internal ReadOnlySpan<Turn> Water=>rows.AsSpan(water,coast-water);
            internal ReadOnlySpan<Turn> Coast=>rows.AsSpan(coast);
            internal ForwardCorners(ReadOnlySpan<Turn> turns,double extent,int terrain,int water,int coast)
            {
                this.terrain=terrain; this.water=water; this.coast=coast;
                Extent=extent;
                rows=new Turn[turns.Length];
                // The caller supplies the actual destination at index zero.
                if(rows.Length<=1) return;
                int left=int.MaxValue,top=int.MaxValue,right=int.MinValue,bottom=int.MinValue;
                var points=new (int,int,int,int)[rows.Length-1];
                for(int i=1;i<rows.Length;i++)
                {
                    int x=turns[i].X,y=turns[i].Y;
                    rows[i]=new Turn(x,y,-1);
                    points[i-1]=(x,y,x,y);
                    left=Math.Min(left,x); right=Math.Max(right,x);
                    top=Math.Min(top,y); bottom=Math.Max(bottom,y);
                }
                tiles=new RidgeTileRanges(left,top,right,bottom,points);
            }

            // A fully exhausted forward search partitions these immutable
            // turns. Every clear directed edge from a settled turn would
            // have reached its destination. No edge can therefore leave
            // that set. Keep just the last such cut on this layer.
            private sealed class Cut
            {
                internal readonly byte[] Inside;
                internal readonly double X,Y;
                internal Cut(ReadOnlySpan<Corner> nodes,double x,double y)
                {
                    X=x; Y=y;
                    Inside=new byte[nodes.Length];
                    for(int i=1;i<nodes.Length;i++) Inside[i]=nodes[i].Settled;
                }
            }
            private Cut? cut;
            // Remote bridge legs cross a different part of the same map.
            // Keep those lattice closures separate from local destinations.
            private TrailSearch? bridge;
            internal TrailSearch BridgeSearch => Volatile.Read(ref bridge) ?? MakeBridge();
            private TrailSearch MakeBridge()
            {
                var fresh=new TrailSearch();
                return Interlocked.CompareExchange(ref bridge,fresh,null) ?? fresh;
            }

            // An alternate crossing may need the same long approach for
            // several nearby goals. A failed directed leg on this immutable
            // layer excludes that split only, never a different route.
            private sealed class Miss
            {
                internal readonly double X,Y;
                internal readonly int TX,TY;
                internal readonly RouteResolution Resolution;
                internal Miss(double x,double y,int tx,int ty,RouteResolution resolution)
                { X=x; Y=y; TX=tx; TY=ty; Resolution=resolution; }
            }
            // A divided bend can try both ends of the same alternate
            // deck in succession. Retain only the last two exact refusals.
            private Miss? approach,otherApproach;
            // Several guns can sample the same firing arc again before
            // anything on this clearance layer changes. Only an exact
            // failed terrain query can be repeated, in the same direction.
            // Evict in insertion order. Neither a collision nor eviction
            // can return a positive route or remove a corner-graph retry.
            internal const int RecentStops=sizeof(ulong)*8;
            private readonly Miss?[] stops=new Miss?[RecentStops];
            private int nextStop;
            internal RouteResolution? Stopped(double x,double y,int tx,int ty)
            {
                for(int i=0;i<stops.Length;i++)
                {
                    var row=Volatile.Read(ref stops[i]);
                    if(row!=null && x==row.X && y==row.Y && tx==row.TX && ty==row.TY) return row.Resolution;
                }
                return null;
            }
            internal void StopHere(double x,double y,int tx,int ty,RouteResolution resolution) =>
                Volatile.Write(ref stops[Interlocked.Increment(ref nextStop)&(RecentStops-1)],
                    new Miss(x,y,tx,ty,resolution));

            internal RouteResolution? FailedApproach(double x,double y,int tx,int ty)
            {
                var prior=Volatile.Read(ref approach);
                if(!Matches(prior)) prior=Volatile.Read(ref otherApproach);
                if(!Matches(prior)) return null;
                ReusedApproach();
                return prior!.Resolution;

                bool Matches(Miss? row)=>row!=null && x==row.X && y==row.Y && tx==row.TX && ty==row.TY;
            }
            internal void RefusedApproach(double x,double y,int tx,int ty,RouteResolution resolution) =>
                Volatile.Write(ref otherApproach,Interlocked.Exchange(ref approach,new Miss(x,y,tx,ty,resolution)));

            internal void Exhausted(ReadOnlySpan<Corner> nodes,double x,double y)
            {
                Volatile.Write(ref cut,new Cut(nodes,x,y));
                ForwardDenial(false);
            }

            // Direct travel was already refused. A new start could reach
            // outside the cut in one leg. A new goal could be reached from
            // inside. Check both in travel order, never by symmetry. This
            // rules out only this corner graph, not the terrain search.
            internal bool Separated(double x,double y,int tx,int ty,
                Func<double,double,double,double,bool> clear,ReadOnlySpan<Turn> traffic=default)
            {
                var prior=Volatile.Read(ref cut);
                if(prior==null) return false;
                bool same=x==prior.X && y==prior.Y;
                for(int i=1;i<rows.Length;i++)
                {
                    ref readonly var p=ref rows[i];
                    if(prior.Inside[i]!=0 ? clear(p.X,p.Y,tx,ty) :
                        !same && clear(x,y,p.X,p.Y)) return false;
                }
                if(!traffic.IsEmpty)
                {
                    // Extra boxes only remove static edges. Treat every
                    // new turn as reachable, even a site tangent exposed
                    // by parked traffic. None may reach the goal or any
                    // old outside turn. On uncertainty run ordinary A*.
                    int added=0;
                    foreach(ref readonly var p in traffic.Slice(1))
                    {
                        if(tiles!=null && tiles.Contains(p.X,p.Y)) continue;
                        if(++added>SmallGraph || clear(p.X,p.Y,tx,ty)) return false;
                        for(int i=1;i<rows.Length;i++)
                            if(prior.Inside[i]==0 && clear(p.X,p.Y,rows[i].X,rows[i].Y)) return false;
                    }
                    TrafficDenied(added);
                }
                ForwardDenial(true);
                return true;
            }

            // Reuse the survey's spatial index format. Keep global order and
            // duplicate turns: compacting IDs must preserve every forward tie.
            internal int Copy(int cx,int cy,int radius,int[] ids)
            {
                if(tiles==null) return 0;
                int count=0;
                foreach(int slot in new RidgeTileRanges.Candidates(tiles,cx-radius,cy-radius,cx+radius,cy+radius))
                {
                    var p=rows[slot+1];
                    if(Math.Abs(cx-p.X)>radius || Math.Abs(cy-p.Y)>radius) continue;
                    if(count==CornerRows.Limit-1) return -1;
                    ids[count++]=slot+1;
                }
                Array.Sort(ids,0,count);
                return count;
            }
        }

        static partial void RouteWork(bool reusedEdge);
        static partial void RoutePass(bool limited, int candidates);
        static partial void ForwardScans(int scans);
        static partial void ForwardCut(int before,int after,bool integrated);
        static partial void ForwardProof(int rows);
        static partial void ForwardDenial(bool reused);
        static partial void ReusedApproach();
        static partial void RemappedTurn(int before,int after);
        static partial void RouteCopied();
        static partial void RestoredCorners();
        static partial void RouteGuided(bool built);
        static partial void SectorWork(bool built);
        static partial void PortalVisits(int visits);
        static partial void BridgeCandidates(bool compiled);
        static partial void TrafficTurns(ReadOnlySpan<Turn> points,bool reused);
        internal sealed class CornerRows
        {
            // Four tables share at most 1 MiB of edge bits. Two bits per
            // directed edge give a table 1024 corners. Overflow uses Clear.
            internal const int Tables=4;
            internal const int Limit=1024;
            internal SharedDestination? Destination;
            internal GoalFields? Fields;
            // Keep the original insertion order, including duplicate tangents.
            // Four bounded tables own at most 48 KiB of point data.
            internal readonly Duel.RouteColumn<Turn> Corners=new();
            internal int Prepared;
            internal readonly Duel.RouteColumn<double> Distance=new();
            // Two bytes per turn, at most 2 KiB per graph or lane. The
            // owning destination invalidates both columns together.
            internal readonly Duel.RouteColumn<ushort> Successors=new();
            internal readonly Duel.RouteColumn<ushort> Portals=new();
            internal double Extent;
            internal SectorField? Field;
            internal TurnTiles? Tiles { get; private set; }
            internal bool SectorSeen;
            internal PortalGraph? Network;
            private long demand;

            // One dense discovery and two directed landmark sweeps.
            // Count only pairs certified by completed integrations on this exact cut.
            internal void Charge(long work)=>demand=Math.Min(3L*Limit*Limit,demand+work);
            internal bool Earned=>Prepared>SmallGraph && demand>=3L*Prepared*(Prepared-1);
            internal bool BoundTo(RidgeMap map,int wall,int rise) =>
                halfX==wall && halfY==wall && grade==rise && owner.TryGetTarget(out var saved) && saved==map;
            internal bool Eligible(RidgeMap map,int wall,int rise)=>Earned && Network?.Overflow!=true && BoundTo(map,wall,rise);

            internal TurnTiles.Publisher? ReserveTiles(Duel game,RidgeMap map)
            {
                if(Prepared<=SmallGraph || Tiles?.Ready==true) return null;
                return new TurnTiles.Publisher(Tiles??=new TurnTiles(Corners),game,map,Prepared);
            }

            // A single sector costs one linear pass. Arm only on a real
            // integration. Parallel sectors return demand at the join.
            // A reverse solve can publish the shared ranges within the cut.
            internal void PrepareTiles(Duel? game,RidgeMap map,bool parallel)
            {
                if(Prepared<=SmallGraph) return;
                if(SectorSeen) (Tiles??=new TurnTiles(Corners)).Bind(game,map,Prepared);
                if(!parallel) SectorSeen=true;
            }
            // Each exit row stores the incoming directed edges. Two bits
            // encode unknown, clear and blocked, as in the point checks.
            private const int RowWords=Limit/16;
            private readonly Duel.RouteColumn<uint> cells=new(bits:true);
            private int rows;
            private readonly Dictionary<(int,int),int> index=new();
            private readonly WeakReference<RidgeMap> owner;
            private int halfX,halfY,grade;
            private (int,int,int,int)[]? walls;

            private CornerRows(RidgeMap map) => owner=new WeakReference<RidgeMap>(map);

            // Quantize the cache key, never the route. Four survey tiles
            // cover an ordinary regional formation on either side of a goal.
            // Size affects only reuse. Omitted turns retain a full-map retry.
            internal const int District=4<<RidgeTileRanges.Shift;
            private const int Reach=District+District/2;
            private int centerX,centerY,radius;
            private ForwardCorners? world;
            internal bool Regional=>world!=null;
            private static int Center(int x)=>((x+District/2)&-District);
            internal static bool WithinReach(double x,double y,int tx,int ty)=>
                Math.Abs(x-Center(tx))<Reach && Math.Abs(y-Center(ty))<Reach;

            // Any competing route through an omitted turn has to leave
            // this square. The sum of the two normal distances to that
            // side is a lower bound on its cost. Discount exactly as in
            // the forward solver. Equality never certifies a local answer.
            internal double Ceiling(double x,double y,int tx,int ty)
            {
                if(world==null) return double.PositiveInfinity;
                double dx=x-centerX,dy=y-centerY;
                int ex=tx-centerX,ey=ty-centerY;
                if(Math.Abs(dx)>=radius || Math.Abs(dy)>=radius || Math.Abs(ex)>=radius || Math.Abs(ey)>=radius ||
                    4*world.Extent*world.Points.Length>PrecisionLimit) return 0;
                return (2*radius-Math.Max(Math.Abs(dx+ex),Math.Abs(dy+ey)))*Discount;
            }

            private void BindDistrict(Duel? game,ForwardCorners source)
            {
                var ids=ArrayPool<int>.Shared.Rent(Limit);
                try
                {
                int span=Reach;
                    int count=source.Copy(centerX,centerY,span,ids);
                    if(count<0) count=source.Copy(centerX,centerY,span=District,ids);
                    if(count<=0) return;
                    var target=Corners.Reserve(game,count+1);
                    target[0]=default;
                    for(int i=1;i<=count;i++)
                    {
                        var p=source.Points[ids[i-1]];
                        target[i]=new Turn(p.X,p.Y,Id((p.X,p.Y)));
                    }
                    var bits=cells.Reserve(game,index.Count*RowWords).Slice(0,index.Count*RowWords);
                    bits.Clear();
                    // The installed layer only publishes corners that
                    // passed their own zero-length clearance. No other
                    // directed pair is known until the first exact test.
                    for(int i=0;i<index.Count;i++)
                        bits[i*RowWords+(i>>4)]=1u<<((i&15)*2);
                    rows=index.Count;
                    Extent=source.Extent;
                    radius=span;
                    Prepared=count+1;
                }
                finally { ArrayPool<int>.Shared.Return(ids); }
            }

            internal static CornerRows? Get(Duel? game,RidgeMap map,(int,int,int,int)[] geometry,int hx,int hy,
                int rise=RidgeMap.CliffRise,ForwardCorners? source=null,int tx=0,int ty=0)
            {
                if(source==null && (geometry.Length>Limit || map.Structures.Length>Limit || map.Supports.Length>Limit)) return null;
                var pool=game?.Navigation.Tables ?? (recent??=new CornerRows[Tables]);
                int slot=0;
                int cx=source==null ? 0 : Center(tx),cy=source==null ? 0 : Center(ty);
                while(slot<Tables && pool[slot] is { } row)
                {
                    if(row.halfX==hx && row.halfY==hy && row.grade==rise && row.owner.TryGetTarget(out var saved) && saved==map &&
                        row.world==source && row.centerX==cx && row.centerY==cy &&
                        (row.walls==null || row.walls==geometry || source==null && row.walls.AsSpan().SequenceEqual(geometry)))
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
                    // A changed border may alter a route on the other
                    // bank. Retire all products of the old ordered graph.
                    table.Fields?.Forget();
                    table.owner.SetTarget(map);
                    table.halfX=hx; table.halfY=hy; table.grade=rise;
                    table.world=source; table.centerX=cx; table.centerY=cy;
                    table.walls=null;
                    table.Prepared=0;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                    if(game!=null && table.Network?.Ready==true) game.Navigation.Marches.Work.PortalEvictions++;
#endif
                    table.Network?.Reset();
                    table.demand=0;
                    table.SectorSeen=false;
                    table.Tiles?.Clear();
                    // Invalidate the old corridor but retain its match-owned mask.
                    table.Field?.Reset();
                    table.Destination=null;
                    return null;
                }
                // Owner identity fixes both site lists. The caller still owns geometry.
                if(table.walls!=null)
                {
                    // On first binding after a managed opening, keep only
                    // initialized edge rows. Later borrows take a span.
                    if(table.rows>0) table.cells.Reserve(game,table.rows*RowWords,table.rows*RowWords);
                    return table.world!=null && table.Prepared==0 ? null : table;
                }
                table.Destination=null;
                table.index.Clear();
                table.rows=0;
                if(source!=null)
                {
                    // Published immutable land layers own the exact boxes.
                    // Arbitrary caller geometry still requires a snapshot.
                    table.BindDistrict(game,source);
                    table.walls=geometry;
                    return table.Prepared==0 ? null : table;
                }
                table.walls=((int,int,int,int)[])geometry.Clone();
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

            // Each word addresses 16 possible predecessors of one exit.
            // A set high bit is a completed denial for this exact directed
            // edge. Clear and unknown edges both need their normal check.
            // Never cache the span across the writer's handoff or a rebind.
            internal readonly ref struct Incoming
            {
                private readonly Span<uint> packed;
                internal Incoming(CornerRows graph,ReadOnlySpan<Turn> points)
                {
                    if(graph.Prepared==0 || graph.Prepared!=points.Length ||
                        graph.Corners.Span.Slice(0,graph.Prepared)!=points)
                        throw new ArgumentException("Foreign incoming edges.",nameof(graph));
                    packed=graph.cells.Span.Slice(0,graph.rows*RowWords);
                }
                internal Incoming(CornerRows graph,TurnTiles? directory,ReadOnlySpan<Turn> points)
                    : this(graph,points)
                {
                    if(directory==null || directory!=graph.Tiles || !directory.Ready || directory.Points!=points)
                        throw new ArgumentException("Foreign incoming edges.",nameof(graph));
                }

                // The first leg, goal and unmapped turns still need exact
                // clearance. A concurrent publication can only change an
                // unknown pair into its final directed answer.
                internal bool Possible(int from,int to,out bool clear)
                {
                    clear=false;
                    if((uint)from>=(uint)Rows || (uint)to>=(uint)Rows) return true;
                    uint pair=(Volatile.Read(ref packed[to*RowWords+(from>>4)])>>((from&15)*2))&3;
                    if(pair==0) return true;
                    RouteWork(true);
                    clear=pair==1;
                    return clear;
                }
                internal int Rows=>packed.Length/RowWords;
                internal uint Candidates(int exit,int word,uint present) =>
                    present & ~(Volatile.Read(ref packed[exit*RowWords+word])>>1);
            }

            // All valid ids occur as an exit in their own clearance
            // test during graph construction. The writer has therefore
            // sized every addressable row before publishing this table.
            // Distinct directed edges may share a word. Publish a completed
            // exact answer once, retaining any concurrently learned bits.
            internal bool AllowsShared(RidgeMap survey,WallIndex? index,int from,int to,
                double x,double y,int tx,int ty)
            {
                int shift=(from&15)*2;
                ref int word=ref System.Runtime.InteropServices.MemoryMarshal.Cast<uint,int>(cells.Span)[to*RowWords+(from>>4)];
                int before=Volatile.Read(ref word);
                int value=(before>>shift)&3;
                if(value!=0) { RouteWork(true); return value==1; }
                bool free=Clear(walls!,x,y,tx,ty,survey:survey,halfX:halfX,halfY:halfY,index:index);
                int bits=(free ? 1 : 2)<<shift;
                for(;;)
                {
                    int prior=Interlocked.CompareExchange(ref word,before|bits,before);
                    if(prior==before || (prior&bits)!=0) return free;
                    before=prior;
                }
            }

            internal bool Allows(Duel? game,RidgeMap survey,WallIndex? index,int from,int to,double x,double y,int tx,int ty)
            {
                if(to>=rows)
                {
                    // A box contributes four candidates before rejection.
                    // Bind the same geometric bucket a row-at-a-time build
                    // would reach, with the existing cap for extra tangents.
                    int size=Math.Max(1,rows);
                    int needed=rows==0 ? Math.Min(Limit,Math.Max(to+1,4*walls!.Length)) : to+1;
                    while(size<needed) size*=2;
                    int kept=rows*RowWords;
                    cells.Reserve(game,size*RowWords,kept).Slice(kept).Clear();
                    rows=size;
                }
                int shift=(from&15)*2;
                ref uint word=ref cells.Span[to*RowWords+(from>>4)];
                uint value=(word>>shift)&3;
                if(value!=0) { RouteWork(true); return value==1; }
                bool free=Clear(walls!,x,y,tx,ty,survey:survey,halfX:halfX,halfY:halfY,index:index);
                word|=(free ? 1u : 2u)<<shift;
                return free;
            }
        }

        // Wire millimetres beyond a closed wall. Every bank, hull and
        // rectangular tangent uses the same forward-graph corner convention.
        internal const int CornerPad=8;
        internal const int SmallGraph=32;
        // A start-specific late cut need not help the next group member.
        // Keep collecting legal suffixes at the width used for forecasting.
        internal static bool ShareSuffix(int rows,int removedLate,int remaining) =>
            remaining>1 && rows+removedLate>SmallGraph;
        private const double Discount=255.0/256;
        private const long PrecisionLimit=1L<<38;
        internal static double Length(double dx,double dy) => Math.Sqrt(dx*dx+dy*dy);
        private static double LocalLimit(double dx,double dy) => Length(dx,dy)*1.5+1;

        // The same clearance graph serves a squad even when each member
        // has a different formation slot. Link two local sectors through
        // their possible turning points. The graph's owner fixes the survey,
        // permissions and body dimensions. Never mix in parked tangents.
        internal sealed partial class SectorField
        {
            // A sector spans a square regional group at ordinary pitch.
            // Its size affects work only. Keep one pair and at most one
            // ushort per graph point, including the query's goal slot.
            private static readonly double radius=
                Math.Ceiling(Math.Sqrt(RidgeFormation.RegionalMinimum))*RidgeFormation.DefaultPitch/2;
            private double left,right,top,bottom,west,east,north,south;
            private int count=-1;

            // One lower bound per ordered turn in this lane, reserved on
            // the writer. It never enters the retained goal cache.
            internal Duel.RouteColumn<double>? Landmark;
            internal bool Integrated;
            internal void Reset() => count=-1;
            internal ReadOnlySpan<ushort> Select(Duel? game,CornerRows graph,RidgeMap map,Duel.RouteColumn<ushort> field,
                double x,double y,int tx,int ty,ReadOnlySpan<Turn> points,bool reserved=false)
            {
                if(count>=0 && x>=left && x<=right && y>=top && y<=bottom &&
                    tx>=west && tx<=east && ty>=north && ty<=south)
                {
                    bool build=count==0;
                    var portals=reserved ? field.Span : field.Reserve(game,points.Length,count);
                    if(build)
                    {
                        // The furthest pair bounds every local search ceiling.
                        // Each nearest point bounds one leg from below, using
                        // the same monotone operations as the exact ellipse.
                        double limit=LocalLimit(Math.Max(right-west,east-left),Math.Max(bottom-north,south-top));
                        if(reserved) Integrated=true;
                        else graph.PrepareTiles(game,map,parallel:false);
                        count=Integrate(game,graph.Tiles,points,portals,limit,reserved);
                    }
                    SectorWork(build);
                    return portals.Slice(0,count);
                }
                left=x-radius; right=x+radius; top=y-radius; bottom=y+radius;
                west=tx-radius; east=tx+radius; north=ty-radius; south=ty+radius;
                // A moving front can touch many sectors once. Arm a new
                // pair on first contact and integrate it on the next visit.
                count=0;
                return default;
            }
        }

        // One immutable corner binding, one issuer. The writer claims all
        // existing keys before handing distinct empty slots to workers.
        // A slot written on this cut becomes readable only after the join.
        internal sealed class GoalFields
        {
            private enum State { Empty, Ready, Reading, Writing, Written }
            private struct Entry
            {
                internal int X,Y;
                internal State Status;
            }

            // Give these three columns together at most the existing
            // two-bit dense edge allowance per table. Reserve the maximum
            // header cost even when geometry changes after a high-water mark.
            private const int Bytes=CornerRows.Limit*CornerRows.Limit/4;
            private const int Header=3*sizeof(int), Row=sizeof(double)+sizeof(ushort);
            private const int Headers=Bytes/((SmallGraph+1)*Row+Header);
            internal const int Rows=(Bytes-Headers*Header)/Row;
            internal static int Capacity(int n) => n>SmallGraph && n<=CornerRows.Limit ? Rows/n : 0;
            private readonly CornerRows table;
            private readonly Duel.RouteColumn<Entry> keys=new();
            private readonly Duel.RouteColumn<double> prices=new();
            private readonly Duel.RouteColumn<ushort> exits=new();
            private WeakReference<RidgeMap.ClearanceLayer>? last;
            private RidgeMap.ClearanceLayer? layer;
            private RidgeMap? map;
            private int owner,count,slots,cursor;
            private bool earned;

            internal GoalFields(CornerRows graph) => table=graph;

            internal void Forget()
            {
                if(layer!=null) throw new InvalidOperationException("A march still owns the destination fields.");
                slots=0;
            }

            internal void Begin(Duel game,RidgeMap board,RidgeMap.ClearanceLayer surface,
                int seat,int groups)
            {
                int n=table.Prepared;
                if(layer!=null) throw new InvalidOperationException("Overlapping destination fields.");
                if(surface.HalfX!=surface.HalfY || !table.BoundTo(board,surface.HalfX,surface.Grade))
                    throw new InvalidOperationException("Unbound march clearance.");
                int needed=Math.Min(groups,Capacity(n));
                if(needed<=0) throw new ArgumentOutOfRangeException(nameof(groups));
                if(n!=count || seat!=owner || last==null || !last.TryGetTarget(out var prior) || prior!=surface)
                    slots=0;
                // A managed-to-native handoff can fail between columns.
                // Keep every previously valid prefix until all three bind.
                int size=Math.Max(slots,needed);
                prices.Reserve(game,size*n,slots*n);
                exits.Reserve(game,size*n,slots*n);
                keys.Reserve(game,size,slots).Slice(slots).Clear();
                if(last==null) last=new WeakReference<RidgeMap.ClearanceLayer>(surface);
                else last.SetTarget(surface);
                count=n; slots=size; owner=seat;
                // Until the hierarchy has been paid for, charge real
                // integrations. Reuse must not delay its admission.
                cursor=0; earned=table.Earned && table.Tiles?.Ready==true;
                map=board; layer=surface;
            }

            // Zero means an ordinary search. Only the writer assigns slots.
            internal int Find(int x,int y)
            {
                var entries=keys.Span;
                for(int i=0;i<slots;i++)
                {
                    ref var e=ref entries[i];
                    if(e.Status!=State.Ready || e.X!=x || e.Y!=y) continue;
                    e.Status=State.Reading;
                    return i+1;
                }
                return 0;
            }
            internal int Claim(int x,int y)
            {
                var entries=keys.Span;
                while(cursor<slots && entries[cursor].Status==State.Reading) cursor++;
                if(cursor==slots) return 0;
                entries[cursor]=new Entry { X=x,Y=y,Status=State.Writing };
                return ++cursor;
            }

            // A restored price may only reach the original ordered turns
            // of this lease. Count or slot equality alone is insufficient.
            internal bool Transfer(int slot,int seat,RidgeMap board,RidgeMap.ClearanceLayer? surface,
                int x,int y,ReadOnlySpan<Turn> points,Span<double> cost,Span<ushort> next,bool save)
            {
                if(layer==null || slot<=0 || slot>slots || seat!=owner || board!=map ||
                    surface!=layer || points!=table.Corners.Span.Slice(0,count)) return false;
                ref var e=ref keys.Span[slot-1];
                if(e.X!=x || e.Y!=y) return false;
                if(cost.Length!=count || next.Length!=count)
                    throw new ArgumentException("Incomplete retained field.");
                int first=(slot-1)*count;
                if(save)
                {
                    if(e.Status!=State.Writing) return false;
                    cost.CopyTo(prices.Span.Slice(first,count));
                    next.CopyTo(exits.Span.Slice(first,count));
                    e.Status=State.Written;
                }
                else
                {
                    if(!earned || e.Status!=State.Reading) return false;
                    prices.Span.Slice(first,count).CopyTo(cost);
                    exits.Span.Slice(first,count).CopyTo(next);
                }
                return true;
            }
            internal void Discard()
            {
                foreach(ref var e in keys.Span.Slice(0,slots))
                    if(e.Status==State.Written) e.Status=State.Writing;
            }
            internal void Close(bool complete)
            {
                foreach(ref var e in keys.Span.Slice(0,slots))
                {
                    if(e.Status==State.Reading || e.Status==State.Written && complete) e.Status=State.Ready;
                    else if(e.Status!=State.Ready) e.Status=State.Empty;
                }
                layer=null; map=null;
            }
        }

        // One destination per verified graph. Include the entire ordered
        // traffic suffix because parked boxes also contribute corners. This
        // owns geometric answers only. Order legality, hazard policy and
        // unit-specific safety checks remain with the caller on every trip.
        internal sealed class SharedDestination
        {
            private int tx,ty,next;
            private (int,int,int,int)[] traffic=Array.Empty<(int,int,int,int)>();
            private const int Missing=-1, Incomplete=-2;
            // The repeated-order trial cycles through three distinct starts.
            // Bound retained path storage to three corner rows, regardless
            // of army size. An evicted start simply runs forward again.
            internal const int Recent=3;
            private readonly (double X,double Y,(int,int)[]? Path,int Count)[] starts;
            // A scheduled group owns its completed answers until install.
            // Only independent searches need a second retained path.
            internal SharedDestination(bool retain=true) => starts=retain ?
                new (double,double,(int,int)[]?,int)[Recent] :
                Array.Empty<(double,double,(int,int)[]?,int)>();
            internal int Scans;
            internal bool Guided,HasSuffixes,Learned;

            internal bool Matches(int x,int y,ReadOnlySpan<(int,int,int,int)> parked) =>
                x==tx && y==ty && parked.SequenceEqual(traffic);

            internal void Reset(int x,int y,ReadOnlySpan<(int,int,int,int)> parked)
            {
                tx=x; ty=y; next=Scans=0;
                Guided=HasSuffixes=Learned=false;
                if(traffic.Length!=parked.Length) traffic=parked.ToArray();
                else parked.CopyTo(traffic);
                for(int i=0;i<starts.Length;i++) starts[i].Count=0;
            }

            internal bool Copy(double x,double y,Stack<(int,int)> route,out RouteResolution resolution)
            {
                resolution=RouteResolution.Unreachable;
                foreach(var start in starts)
                {
                    if(start.Count==0 || start.X!=x || start.Y!=y) continue;
                    // Every successful stack contains at least its goal.
                    // Empty stacks preserve the distinction between a
                    // completed miss and work stopped at a search bound.
                    route.Clear();
                    for(int i=start.Count-1;i>=0;i--) route.Push(start.Path![i]);
                    if(start.Count>0) resolution=RouteResolution.Found;
                    else if(start.Count==Incomplete) resolution=RouteResolution.Incomplete;
                    return true;
                }
                return false;
            }

            internal void Remember(double x,double y,Leg leg)
            {
                ref var start=ref starts[next];
                next=(next+1)%starts.Length;
                start.X=x; start.Y=y;
                var route=leg.Path;
                start.Count=route?.Count ?? (leg.Resolution==RouteResolution.Incomplete ? Incomplete : Missing);
                if(route==null) return;
                if(start.Path==null || start.Path.Length<route.Count) start.Path=new (int,int)[route.Count];
                route.CopyTo(start.Path,0);
            }
        }

        // Every stored price comes from a completed path on the same
        // static geometry. An unrepresented row contributes no proof.
        // A later full integration overwrites this column completely.
        private static void SaveSuffixes(ReadOnlySpan<Corner> nodes,Span<double> prices)
        {
            double length=0;
            for(int end=0,i=nodes[0].Via;i>=0;end=i,i=nodes[i].Via)
            {
                ref readonly var node=ref nodes[i];
                ForwardProof(1);
                length+=Length((double)node.X-nodes[end].X,(double)node.Y-nodes[end].Y);
                if((uint)node.Row<(uint)prices.Length && length<prices[node.Row])
                    prices[node.Row]=length;
            }
        }

        // At dispatch use the current average. After a successful
        // search, predict the next member using that same rule before
        // paying for a landmark the full field would immediately replace.
        private static bool Due(SharedDestination goal,int turns,Duel.RouteBatch.Lane? lane,bool next=false)
        {
            int rows=turns*turns;
            if(goal.Scans>=rows) return true;
            if(lane==null) return false;
            int done=next ? 1 : 0;
            int samples=lane.Samples+done;
            return samples>0 && lane.ForecastRows*(lane.Remaining-done)/samples>=rows;
        }

        // Adaptive A* (Koenig and Likhachev). A completed search makes
        // its start a directed landmark. For settled u, d(s,t)-d(s,u)
        // bounds d(u,t) from below. The difference uses the same forward
        // lengths and is discounted like the geometric bound on lookup.
        //
        // For an edge u->v between settled turns, g(v)<=g(u)+c(u,v).
        // An unsettled v must have g(u)+c(u,v)+h(v)>=g(t), or the edge
        // would have improved it before the goal. This also covers omitted
        // turns: the corridor and compaction exclude only lower bounds at
        // least as high as the completed cost. Thus extending the previous
        // bound on settled turns preserves consistency. The discount covers
        // roundoff on each positive integer-coordinate leg. Equal-coordinate
        // turns share the same arrival and priority.
        private static bool Learn(ReadOnlySpan<Corner> nodes,Span<double> lower,bool learned)
        {
            for(int i=1;i<nodes.Length;i++)
            {
                ref readonly var node=ref nodes[i];
                if(node.Settled==0) continue;
                double bound=nodes[0].Cost-node.Cost;
                if(bound*Discount<=node.Remaining) continue;
                if(!learned)
                {
                    lower.Clear();
                    learned=true;
                }
                lower[node.TurnIndex]=bound;
            }
            return learned;
        }

        // The goal, the selected turn and all settled predecessors survive.
        // Keep insertion order for both queue and equal-cost predecessor ties.
        // Only a later cut needs a map from old indices to surviving ranks.
        private static int Compact(Span<Corner> nodes,double x,double y,double ceiling,ref int next,Span<ushort> rank)
        {
            int count=1;
            for(int i=1;i<nodes.Length;i++)
            {
                ref readonly var node=ref nodes[i];
                if(i==next) next=count;
                else if(node.Settled==0)
                {
                    if(node.Remaining>=ceiling) continue;
                    // A detour cost is an upper bound, never a lower bound.
                    // Only a direct arrival has the exact straight-line leg.
                    double leg=node.Via<0 && !double.IsPositiveInfinity(node.Cost) ?
                        node.Cost : Length(node.X-x,node.Y-y);
                    if(node.Remaining+leg*Discount>=ceiling) continue;
                }
                if(!rank.IsEmpty)
                {
                    ForwardProof(1);
                    rank[i]=(ushort)count;
                }
                if(count!=i) nodes[count]=node;
                count++;
            }
            if(!rank.IsEmpty && count<nodes.Length)
                for(int i=0;i<count;i++)
                {
                    ForwardProof(1);
                    // A predecessor is always a settled turn. The goal
                    // ends the search and is never itself a predecessor.
                    int old=nodes[i].Via;
                    if(old<0) continue;
                    nodes[i].Via=rank[old];
                    RemappedTurn(old,nodes[i].Via);
                }
            return count;
        }

        internal struct Corner
        {
            internal double Cost, Remaining;
            internal int Via, Row, X, Y;
            internal ushort TurnIndex;
            internal byte Settled;
        }

        // Site tangents and river crossings can add more than four points
        // per wall. Only expose initialized entries, including on a retry.
        private sealed class CornerList : IDisposable
        {
            private readonly Duel? game;
            private Turn[]? rental;
            internal int Count { get; private set; }
            internal CornerList(Duel? game,int length)
            {
                this.game=game;
                if(game==null) rental=ArrayPool<Turn>.Shared.Rent(length);
                else game.Navigation.Turns.Reserve(game,length);
            }
            private Span<Turn> Storage => game==null ? rental.AsSpan() : game.Navigation.Turns.Span;
            internal ReadOnlySpan<Turn> Items => Storage.Slice(0,Count);
            internal void Add(Turn point)
            {
                if(Count==Storage.Length)
                {
                    int length=checked(Count*2);
                    if(game!=null) game.Navigation.Turns.Reserve(game,length,Count);
                    else
                    {
                        var more=ArrayPool<Turn>.Shared.Rent(length);
                        Items.CopyTo(more);
                        ArrayPool<Turn>.Shared.Return(rental!);
                        rental=more;
                    }
                }
                Storage[Count++]=point;
            }
            public void Dispose()
            {
                if(rental!=null) ArrayPool<Turn>.Shared.Return(rental);
            }
        }

        // A detour can be the first graph request on this sight layer.
        // Publish only static turns. Live traffic and site tangents are
        // resolved separately for every caller in their original order.
        private static ForwardCorners? PrepareForward(Duel game,RidgeMap map,RidgeMap.ClearanceLayer layer,
            int tx,int ty)
        {
            int wall=layer.HalfX;
            if(layer.Forward==null && layer.Boxes.Length>CornerRows.Limit &&
                map.LandPortals(layer.Boxes,wall,wall,layer)!=null)
                Resolve(tx,ty,tx,ty,null,map,layer.Boxes,null,wall,wall,null,layer.Index,game,
                    null,null,layer,primeForward:true);
            return layer.Forward;
        }

        // Called under the writer's navigation lease. Bind one verified
        // static layer for the whole cut. Stop at the original graph limit
        // and let ordinary forward searches handle oversize surveys.
        internal static CornerRows? MarchGraph(Duel game,RidgeMap map,RidgeMap.ClearanceLayer layer,
            int tx,int ty,Duel.RouteBatch.Lane scratch)
        {
            int wall=layer.HalfX;
            var forward=PrepareForward(game,map,layer,tx,ty);
            var table=CornerRows.Get(game,map,layer.Boxes,wall,wall,layer.Grade,forward,tx,ty) ??
                CornerRows.Get(game,map,layer.Boxes,wall,wall,layer.Grade,forward,tx,ty);
            if(table==null) return null;
            if(table.Prepared==0)
                Route(tx,ty,tx,ty,null,map,layer.Boxes,halfX:wall,halfY:wall,index:layer.Index,
                    game:game,batch:scratch,prime:table,land:layer);
            if(table.Prepared==0) return null;
            table.Corners.Reserve(game,table.Prepared,table.Prepared);
            table.PrepareTiles(game,map,parallel:true);
            return table;
        }

        internal enum RouteResolution : byte { Unreachable, Found, Incomplete }

        // Only the straight, fully checked leg can be installed as one
        // inline point. A stopped search cannot supply a path.
        internal readonly struct Leg
        {
            internal readonly RouteResolution Resolution;
            internal readonly (int X,int Y)? Direct;
            internal readonly Stack<(int X,int Y)>? Path;
            internal Leg(int x,int y) { Resolution=RouteResolution.Found; Direct=(x,y); Path=null; }
            internal Leg(Stack<(int X,int Y)> path) { Resolution=RouteResolution.Found; Direct=null; Path=path; }
            private Leg(RouteResolution resolution) { Resolution=resolution; Direct=null; Path=null; }
            internal static Leg Incomplete => new Leg(RouteResolution.Incomplete);

            internal Stack<(int X,int Y)>? AsStack()
            {
                if(Direct is not { } point) return Path;
                var result=new Stack<(int,int)>(1);
                result.Push(point);
                return result;
            }
        }

        internal static Stack<(int X, int Y)>? Route(double x, double y, int tx, int ty,
            List<(int L, int T, int R, int B)>? parked, RidgeMap? survey,
            (int L,int T,int R,int B)[] geometry, RidgeCoast? sea = null,
            int halfX=-1,int halfY=-1,RidgeSite[]? piers=null,WallIndex? index=null,Duel? game=null,
            Duel.RouteBatch.Lane? batch=null,CornerRows? prime=null,RidgeMap.ClearanceLayer? land=null) =>
            Resolve(x,y,tx,ty,parked,survey,geometry,sea,halfX,halfY,piers,index,game,batch,prime,land).AsStack();

        private static bool TrafficAtStart(List<(int L,int T,int R,int B)>? parked,
            double x,double y,int tx,int ty)
        {
            if(parked==null) return false;
            static double Distance2(double px,double py,(int L,int T,int R,int B) box)
            {
                double dx=Math.Max(0,Math.Max(box.L-px,px-box.R));
                double dy=Math.Max(0,Math.Max(box.T-py,py-box.B));
                return dx*dx+dy*dy;
            }
            double start=double.PositiveInfinity,arrival=double.PositiveInfinity;
            foreach(var box in parked)
            {
                start=Math.Min(start,Distance2(x,y,box));
                arrival=Math.Min(arrival,Distance2(tx,ty,box));
            }
            return start<arrival;
        }

        internal static Leg Resolve(double x,double y,int tx,int ty,
            List<(int L,int T,int R,int B)>? parked,RidgeMap? survey,
            (int L,int T,int R,int B)[] geometry,RidgeCoast? sea,
            int halfX,int halfY,RidgeSite[]? piers,WallIndex? index,Duel? game,
            Duel.RouteBatch.Lane? batch,CornerRows? prime,RidgeMap.ClearanceLayer? land,
            bool primeForward=false,bool whole=false,Hull? convoy=null,bool incomplete=false,ReceivingEdges? receiving=null)
        {
            if (survey == null && sea == null) throw new ArgumentNullException(nameof(survey));
            var oriented=halfX>=0 && halfY>=0 && sea==null ? survey : null;
            var chart=sea ?? survey!.Coast;
            int waterX=sea?.Marine.StandOff ?? land?.HalfX ?? (halfX<0 ? RidgeLayout.Clearance : halfX);
            int waterY=sea?.Marine.StandOff ?? land?.HalfY ?? (halfY<0 ? RidgeLayout.Clearance : halfY);
            bool Forbidden(int px,int py)=>sea!=null ? !sea.Navigable(px,py) :
                oriented!=null ? !oriented.Contains(px,py) : survey!.Blocked(px,py);
            if (Forbidden(tx,ty)) return default;
            var portals=oriented?.LandPortals(geometry,halfX,halfY,land);
            var walls = geometry;
            if (parked != null && parked.Count > 0)
            {
                var combined = new (int L, int T, int R, int B)[walls.Length + parked.Count];
                walls.CopyTo(combined, 0);
                parked.CopyTo(combined, walls.Length);
                walls = combined;
            }
            receiving??=game?.Navigation.Receiving;
            if(piers!=null || sea!=null || convoy!=null ||
                receiving?.Matches(oriented,land,parked,geometry,index,halfX,halfY)!=true) receiving=null;
            // The batch already owns a working stack. Defer any new
            // stack until the exact resolver needs intermediate turns.
            var route=batch?.Working;
            if(route!=null)
            {
                route.Clear();
                route.Push((tx,ty));
            }
            bool Free(double ax,double ay,double bx,double by)
            {
                // Oriented land checks also run in the cached graph through
                // Clear. Plain and sailing routes have no oriented survey.
                if (oriented==null && !chart.CutsClear(ax,ay,bx,by,waterX,waterY,sea!=null))
                    return false;
                if(receiving!=null)
                {
                    int slot=receiving.Slot(ax,ay,bx,by,out var edge);
                    if(slot>=0)
                    {
                        byte prior=receiving.Read(slot,edge);
                        if(prior!=0)
                        {
                            RouteWork(true);
                            return prior==1;
                        }
                        bool clear=Clear(walls,ax,ay,bx,by,survey:oriented,halfX:halfX,halfY:halfY,index:index);
                        receiving.Remember(slot,edge,clear);
                        return clear;
                    }
                }
                if (!Clear(walls,ax,ay,bx,by,survey:oriented,halfX:halfX,halfY:halfY,index:index)) return false;
                if (piers!=null)
                    foreach (var pier in piers)
                        if (pier.IntersectsPath(ax,ay,bx,by,pier.Scale.Marine.HullRadius,pier.Scale.Marine.HullRadius,false))
                            return false;
                return true;
            }
            if(prime==null && !primeForward)
            {
                bool separated=portals!=null && portals.Disconnected(oriented!,x,y,tx,ty);
                if(separated)
                {
                    if(batch==null) return default;
                    batch.Separated();
                }
                else if(Free(x,y,tx,ty)) return route==null ? new Leg(tx,ty) : new Leg(route);
                // Even a disconnected group owes the installer a goal test.
                // It distinguishes an invalid point from a valid but sealed
                // destination and keeps the last open layer's answer warm.
                if(oriented!=null || piers!=null)
                {
                    bool? prior=batch?.GoalClear;
                    batch?.Clearance(true,prior.HasValue);
                    bool clear=prior ?? Free(tx,ty,tx,ty);
                    if(batch!=null) batch.GoalClear=clear;
                    if(!clear || separated) return default;
                }
            }

            if(route==null)
            {
                route=new Stack<(int,int)>();
                route.Push((tx,ty));
            }
            // A cliff or a standing trunk is not a wall corner. Seek a
            // supported passage on the survey before asking the corner
            // solver for a longer road, portal, site or traffic detour.
            bool trail=prime==null && !primeForward && oriented!=null && halfX==halfY && piers==null &&
                (land?.Boxes==geometry || oriented.MovementGeometry(geometry));
            // The closure proof needs the same installed square envelope
            // and static walls as the requested trip. A regional search
            // limit alone cannot deny even a short route across a cut.
            bool pocketLayer=trail && convoy==null && portals!=null && land!=null && land.Index==index && parked==null;
            Leg ResolveMiss(bool unfinished,double ax,double ay) => unfinished &&
                !(pocketLayer && batch==null && CornerRows.WithinReach(ax,ay,tx,ty) &&
                    TerrainPocket(oriented!,ax,ay,tx,ty,halfX)) ? Leg.Incomplete : default;
            // Equal turning radii can hide different aligned dimensions.
            // Use the ordered chassis, never the cached layer's first owner.
            ConvoyLink? Link() => convoy is { } kind && portals!=null && land?.Boxes==geometry
                ? new ConvoyLink(oriented!,kind,walls,geometry.Length) : null;
            // LandPortals certified the exact layer and turning clearance.
            // Live traffic can read only final lattice denials. It
            // cannot reuse a bridge-leg result or publish any denial.
            ForwardCorners? Approaches() => portals!=null && land!=null && land.Index==index &&
                batch==null && convoy==null && piers==null ? land.Forward : null;
            if(trail && !oriented!.GroundPassage(x,y,tx,ty,halfX,halfY,index?.Grade??RidgeMap.CliffRise))
            {
                // The whole-map retry follows a completed terrain attempt
                // on this same immutable layer and the same two endpoints.
                if(!whole)
                {
                    if(!Free(x,y,x,y)) return default;
                    // Only the installed, full land layer proves that the
                    // same walls and clearance apply. Keep the proof local
                    // even when a prepared lane shares the goal and turns.
                    // An aligned chassis can be narrower than its turning
                    // clearance. Its centre need not cover a square witness.
                    bool probe=pocketLayer && geometry.Length>CornerRows.Limit &&
                        !CornerRows.WithinReach(x,y,tx,ty);
                    if(probe && batch==null && TerrainPocket(oriented,x,y,tx,ty,halfX)) return default;
                    var terrain=Trail(oriented,x,y,tx,ty,Free,route,portals,out bool closed,
                        probe && batch!=null ? halfX : 0,Link(),Approaches(),parked!=null);
                    if(terrain==RouteResolution.Found) return new Leg(route);
                    if(closed) return default;
                    incomplete|=terrain==RouteResolution.Incomplete;
                }
                trail=false;
            }
            // Only static tests between known map corners are cacheable.
            // Dynamic boxes follow the static walls, with the same indexes
            // and clipping rules as the ordinary combined scan.
            var frozen=batch?.Graph;
            using var lease=new RouteStorage.Lease(frozen!=null || prime!=null || primeForward ? null : game?.Navigation);
            // LandPortals verified the published map, obstacle array and
            // clearance. Moving traffic can change even a static tangent.
            var installed=oriented!=null && portals!=null && land?.Index==index && piers==null && frozen==null
                ? land : null;
            var owner=walls.Length==geometry.Length ? installed : null;
            // Live traffic can block a site's preferred corner and reveal
            // its two tangents. Rebuild all site turns in the ordinary order.
            // Outside the site section traffic can only remove fixed turns.
            ForwardCorners? fixedTurns=null;
            if(geometry.Length>CornerRows.Limit && walls.Length>geometry.Length &&
                batch==null && prime==null && !primeForward && installed!=null)
                fixedTurns=game==null ? installed.Forward : PrepareForward(game,oriented!,installed,tx,ty);
            var forward=owner?.Forward;
            var cache=frozen ?? prime ?? (!whole && !primeForward && oriented!=null && piers==null &&
                (forward==null || CornerRows.WithinReach(x,y,tx,ty))
                ? CornerRows.Get(game,oriented,geometry,halfX,halfY,index?.Grade??RidgeMap.CliffRise,forward,tx,ty) : null);
            // No partial search, failed guide or sealed local slice can
            // author a denial. Use independent scratch for the complete
            // ordered retry because this lane still owns its columns.
            Leg Retry(double sx,double sy) => Resolve(sx,sy,tx,ty,parked,survey,geometry,sea,halfX,halfY,
                piers,index,null,null,null,land,whole:true,convoy:convoy,incomplete:incomplete,receiving:receiving);
            double districtBound=double.PositiveInfinity;
            if(cache?.Regional==true)
            {
                districtBound=cache.Ceiling(x,y,tx,ty);
                if(districtBound<=0) return Retry(x,y);
                forward=null;
            }
            int fixedWalls=geometry.Length;
            var shared=frozen!=null ? batch!.Goal : prime==null ? cache?.Destination : null;
            if(shared!=null && !shared.Matches(tx,ty,walls.AsSpan(fixedWalls))) shared=null;
            if(frozen==null && shared!=null && shared.Copy(x,y,route,out var cached))
            {
                RouteCopied();
                if(cached==RouteResolution.Found) return new Leg(route);
                return ResolveMiss(incomplete || cached==RouteResolution.Incomplete,x,y);
            }
            bool traffic=false;
            bool Edge(int a,int b,double ax,double ay,int bx,int by)
            {
                if(batch!=null && a>=0 && b<0 && bx==tx && by==ty)
                {
                    bool? prior=batch.Approach(a);
                    batch.Clearance(false,prior.HasValue);
                    if(prior.HasValue) return prior.Value;
                    bool clear=Free(ax,ay,bx,by);
                    batch.RememberApproach(a,clear);
                    return clear;
                }
                if(a<0 || b<0) return Free(ax,ay,bx,by);
                if(frozen!=null) return frozen.AllowsShared(oriented!,index,a,b,ax,ay,bx,by);
                return cache!.Allows(game,oriented!,index,a,b,ax,ay,bx,by) &&
                    (fixedWalls==walls.Length || Clear(walls,ax,ay,bx,by,survey:oriented,
                        halfX:halfX,halfY:halfY,first:fixedWalls));
            }

            // Only an empty traffic suffix can use the whole static graph.
            // A different goal still occupies index zero on every query.
            int prepared=walls.Length==fixedWalls ? cache?.Prepared ?? 0 : 0;
            using var corners=prepared==0 && forward==null ? new CornerList(game,checked(1+4*walls.Length)) : null;
            bool Add(int px, int py)
            {
                if (Forbidden(px,py)) return false;
                // A corner's own cell stores only the static zero-length
                // clearance. Parked obstacles still decide which tangent wins.
                int row=!traffic && cache!=null ? cache.Id((px,py)) : -1;
                if (!Edge(row,row,px,py,px,py)) return false;
                corners!.Add(new Turn(px,py,row));
                return true;
            }
            // A delegate to Add would capture this whole search even on
            // the much hotter path that borrows existing corner rows.
            void SiteCorners(RidgeSite site,int hx,int hy)
            {
                for(int sx=-1;sx<=1;sx+=2)
                for(int sy=-1;sy<=1;sy+=2)
                {
                    if(hx==hy || site.Heading%900==0)
                    {
                        var point=site.RouteCorner(hx,hy,sx,sy);
                        if(Add(point.X,point.Y) || hx!=hy) continue;
                    }
                    var pair=site.RouteTangents(hx,hy,sx,sy);
                    Add(pair.A.X,pair.A.Y);
                    Add(pair.B.X,pair.B.Y);
                }
            }
            // Each fixed point already passed the static clearance tests.
            // Integer corners outside the union bounds of the parked boxes
            // cannot touch any of them, even at the half-mm site tolerance.
            var parkedBounds=fixedTurns==null ? default : walls[fixedWalls];
            if(fixedTurns!=null)
                for(int i=fixedWalls+1;i<walls.Length;++i)
                {
                    var w=walls[i];
                    parkedBounds=(Math.Min(parkedBounds.L,w.L),Math.Min(parkedBounds.T,w.T),
                        Math.Max(parkedBounds.R,w.R),Math.Max(parkedBounds.B,w.B));
                }
            void AppendClear(ReadOnlySpan<Turn> fixedPoints)
            {
                foreach(var point in fixedPoints)
                    if(point.X<parkedBounds.L || point.X>parkedBounds.R ||
                        point.Y<parkedBounds.T || point.Y>parkedBounds.B ||
                        Clear(walls,point.X,point.Y,point.X,point.Y,survey:oriented,
                            halfX:halfX,halfY:halfY,first:fixedWalls)) corners!.Add(point);
            }
            int terrainAt=1,waterAt=0,coastAt=0;
            if(corners==null) RestoredCorners();
            else
            {
                corners.Add(new Turn(tx,ty,-1));
                bool contours=!chart.Cuts.IsEmpty;
                int waterStart=sea!=null ? 0 : survey!.WaterWallStart;
                int siteStart=oriented==null ? 0 : oriented.TerrainRows.Length;
                if(fixedTurns!=null) AppendClear(fixedTurns.Terrain);
                for(int i=fixedTurns==null ? 0 : siteStart;i<walls.Length;i++)
                {
                    if(i==siteStart) terrainAt=corners.Count;
                    if(i==waterStart)
                    {
                        waterAt=corners.Count;
                        if(fixedTurns!=null)
                        {
                            AppendClear(fixedTurns.Water);
                            i=fixedWalls;
                        }
                    }
                    if(i==fixedWalls) traffic=true;
                    if (oriented!=null && oriented.SiteWall(i,out var site))
                    {
                        SiteCorners(site,halfX,halfY);
                        continue;
                    }
                    var w=walls[i];
                    if(contours && i<fixedWalls &&
                        chart.ChartRow(i-waterStart,w,waterX,waterY,sea!=null)) continue;
                    Add(w.L - CornerPad, w.T - CornerPad);
                    Add(w.R + CornerPad, w.T - CornerPad);
                    Add(w.L - CornerPad, w.B + CornerPad);
                    Add(w.R + CornerPad, w.B + CornerPad);
                }
                traffic=false;
                coastAt=corners.Count;
                if(fixedTurns!=null) AppendClear(fixedTurns.Coast);
                else if(contours)
                {
                    int px=waterX+CornerPad,py=waterY+CornerPad;
                    int side=sea==null ? -1 : 1;
                    foreach(var p in chart.RouteTurns)
                        if(p.Side==0 || p.Side==side)
                            Add(p.X+p.SX*px,p.Y+p.SY*py);
                }
                if (piers!=null)
                    foreach (var pier in piers)
                        SiteCorners(pier,pier.Scale.Marine.HullRadius,pier.Scale.Marine.HullRadius);
                if(oriented?.FreePlacement==true) BridgeCandidates(portals!=null);
                if(fixedTurns==null)
                {
                    if(portals!=null)
                        foreach(var p in portals.Corners) Add(p.X,p.Y);
                    else if(oriented!=null)
                        foreach(var p in oriented.RiverCorners(halfX,halfY)) Add(p.X,p.Y);
                }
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
            ReadOnlySpan<Turn> points=forward!=null ? forward.Points : prepared==0 ? corners!.Items :
                frozen!=null ? frozen.Corners.Span.Slice(0,prepared) : cache!.Corners.Reserve(game,prepared,prepared);
            double extent=0;
            if(forward!=null) extent=forward.Extent;
            else if(prepared!=0) extent=cache!.Extent;
            else
            {
                foreach(var point in points.Slice(1))
                    extent=Math.Max(extent,Math.Max(Math.Abs((double)point.X),Math.Abs((double)point.Y)));
                if(cache!=null && walls.Length==fixedWalls && points.Length<=CornerRows.Limit)
                {
                    var target=cache.Corners.Reserve(game,points.Length);
                    target[0]=default;
                    points.Slice(1).CopyTo(target.Slice(1));
                    cache.Extent=extent;
                    cache.Prepared=points.Length;
                    // A serial group can earn integration on this first
                    // cached query. Borrow the same storage as the directory.
                    points=target;
                }
                else if(owner!=null && (fixedWalls>CornerRows.Limit || points.Length>CornerRows.Limit))
                    owner.PublishForward(points,extent,terrainAt,waterAt,coastAt);
            }
            if(walls.Length!=fixedWalls) TrafficTurns(points,fixedTurns!=null);
            if(prime!=null || primeForward) return default;
            extent=Math.Max(extent,Math.Max(Math.Abs(x),Math.Abs(y)));
            extent=Math.Max(extent,Math.Max(Math.Abs((double)tx),Math.Abs((double)ty)));
            bool estimate=4*extent*points.Length<=PrecisionLimit;
            using var search=frozen!=null ? new SearchRows<Corner>(batch!.Search.Span.Slice(0,points.Length)) :
                new SearchRows<Corner>(game,game?.Navigation.Search,points.Length);
            var nodes=search.Items;
            // A route through a corner is at least the sum of its distances
            // to the two endpoints. On large graphs, try a local ellipse
            // first. A goal settled below the ceiling cannot be improved or
            // tied outside it. Preserve insertion order and retry the whole
            // graph on a miss. The tuning here changes work only.
            // Admit integration against its conservative dense ceiling.
            // One-off journeys and short local routes keep the straight-line
            // estimate. The same graph limit bounds heap, tile and flow data.
            PortalGraph.Sample region=default;
            ReadOnlySpan<double> guide=default;
            ReadOnlySpan<ushort> successors=default;
            if(cache!=null && estimate && points.Length>SmallGraph &&
                points.Length<=CornerRows.Limit && (cache.Regional || walls.Length<=CornerRows.Limit))
            {
                if(shared==null)
                {
                    shared=frozen!=null ? batch!.Goal : (cache.Destination??=new SharedDestination());
                    shared.Reset(tx,ty,walls.AsSpan(fixedWalls));
                }
                // With a known same-goal group, even the next requests at
                // the observed average cost can pay for all N squared rows.
                // A miss on the estimate only changes work, never eligibility.
                if(batch!=null && batch.Shared!=null && prepared!=0 && batch.Shared==cache.Network)
                    region=batch.Shared.Read(batch.Owner,batch.Terminal,tx,ty,points);
                if(!region.Distance.IsEmpty)
                {
                    guide=region.Distance;
                    successors=region.Next;
                    batch!.Sampled();
                }
                else if(shared.Guided || Due(shared,points.Length,batch))
                {
                    bool build=!shared.Guided;
                    // Reserving scratch may discard managed suffix prices
                    // before the next column or the tile mask can bind.
                    if(build) shared.HasSuffixes=shared.Learned=false;
                    int keep=build ? 0 : points.Length;
                    var cost=frozen!=null ? batch!.Distance.Span.Slice(0,points.Length) :
                        cache.Distance.Reserve(game,points.Length,keep);
                    var next=frozen!=null ? batch!.Successors.Span.Slice(0,points.Length) :
                        cache.Successors.Reserve(game,points.Length,keep);
                    int visits=0,bounds=0;
                    if(build)
                    {
                        // A traffic suffix can replace static tangents. It
                        // earns its own distances but never the static tiles.
                        TurnTiles? tiles=null;
                        if(walls.Length==fixedWalls && cache.Prepared==points.Length)
                        {
                            if(frozen==null)
                            {
                                cache.SectorSeen=true;
                                cache.PrepareTiles(game,oriented!,parallel:false);
                            }
                            else
                            {
                                batch!.Field.Integrated=true;
                                batch.Publisher?.Publish(points);
                            }
                            tiles=cache.Tiles;
                        }
                        // The usual single-goal demand gate ran first. A
                        // fresh approach mask still tests each needed final
                        // edge against this request's own clearance.
                        bool staticLand=batch!=null && land!=null &&
                            land.Boxes==geometry && land.Index==index && land.HalfX==halfX &&
                            land.HalfY==halfY && walls.Length==fixedWalls && piers==null && sea==null;
                        var fields=staticLand && frozen!=null && batch!.FieldSlot!=0 ? frozen.Fields : null;
                        if(fields!=null && fields.Transfer(batch!.FieldSlot,batch.Owner,oriented!,land,
                            tx,ty,points,cost,next,save:false))
                        {
                            build=false;
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                            batch.Work.GuideLoads++;
                            batch.Work.GuideCopyRows+=points.Length;
#endif
                        }
                        else
                        {
                            // A frozen batch has already earned this integration.
                            // Only its own exact static edges can omit predecessors.
                            // A serial request waits for prior shared demand.
                            var incoming=staticLand && tiles?.Ready==true && (cache.Earned || frozen!=null)
                                ? cache : null;
                            var work=IntegrateTurns(points,new Turn(tx,ty,-1),tiles,nodes,cost,next,Edge,incoming);
                            visits=work.Visits;
                            bounds=work.Bounds;
                            if(batch!=null && walls.Length==fixedWalls)
                            {
                                if(frozen!=null) batch.Demand+=work.Pairs(points.Length);
                                else cache.Charge(work.Pairs(points.Length));
                            }
                            if(fields!=null && fields.Transfer(batch!.FieldSlot,batch.Owner,oriented!,land,
                                tx,ty,points,cost,next,save:true))
                            {
#if CROSSING_CHECKS || CROSSING_DIAGNOSTICS
                                batch.Work.GuideSaves++;
                                batch.Work.GuideCopyRows+=points.Length;
#endif
                            }
                        }
                        shared.Guided=true;
                    }
                    RouteGuided(build);
                    batch?.Guided(build,visits,bounds);
                    guide=cost;
                    successors=next;
                }
            }
            // A frozen group already has a matching goal. Do not arm a
            // discarded corridor, charge scans or remember an ineligible
            // start just because a previous member qualified.
            else shared=null;
            // Only exact reachability and discounted costs guide A*. A
            // reverse successor need not be the canonical forward turn.
            double startX=x,startY=y;
            double bound=estimate && points.Length>SmallGraph ? LocalLimit(x-tx,y-ty) : double.PositiveInfinity;
            bound=Math.Min(bound,districtBound);
            ReadOnlySpan<ushort> corridor=default;
            if(shared!=null && prepared!=0)
                corridor=frozen!=null ? batch!.Field.Select(null,frozen,oriented!,batch.Portals,x,y,tx,ty,points,reserved:true) :
                    (cache!.Field??=new SectorField()).Select(game,cache,oriented!,cache.Portals,x,y,tx,ty,points);
            // On an unrestricted retry, a destination may be sealed off by
            // parked traffic even though the start reaches most of the map.
            // Trace incoming edges in their forward direction. Only an
            // exhausted component with no edge from the start proves a miss.
            // Stop at a small fixed work budget and leave A* in charge.
            bool Enclosed(ReadOnlySpan<Corner> graph,double sx,double sy)
            {
                // A few nearby traffic boxes can expose more than eight
                // incoming turns. On oversized retries spend at most one
                // graph row per SmallGraph turns, capped at 512 bytes.
                // Budget exhaustion always returns to ordered A*.
                int limit=graph.Length>CornerRows.Limit && walls.Length>fixedWalls ?
                    Math.Min(4*SmallGraph,graph.Length/SmallGraph) : 8;
                Span<int> pocket=stackalloc int[limit];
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
            // A nearest-goal field cannot certify an individual goal.
            // Only the exact one-goal field or a completed route to this
            // endpoint can. Parked suffixes can change tangent identities.
            bool fixedGoal=shared!=null && walls.Length==fixedWalls && cache!.Prepared==points.Length;
            bool integrated=!guide.IsEmpty && region.Distance.IsEmpty;
            bool collect=fixedGoal && batch!=null && !shared!.Guided;
            Span<double> prices=default;
            if(collect && shared!.HasSuffixes)
                prices=frozen!=null ? batch!.Distance.Span.Slice(0,points.Length) :
                    cache!.Distance.Reserve(game,points.Length,points.Length);
            // Only the current frozen single-goal batch has immutable
            // turn ranks and a lane of its own. Exact reverse fields already
            // subsume these bounds. Never learn from a failed corridor.
            var lower=collect && frozen!=null && guide.IsEmpty
                ? batch!.Field.Landmark!.Span.Slice(0,points.Length) : default;
            bool learned=!lower.IsEmpty && shared!.Learned;
            // The frozen lane already owns this exact ordered clearance
            // graph. Borrow its incoming words even before tile publication.
            var published=fixedGoal && frozen!=null && piers==null && sea==null ?
                new CornerRows.Incoming(frozen,points) : default;
            bool retry=false;
            while(true)
            {
                bool limited=!double.IsPositiveInfinity(bound);
                bool compacted=false;
                double witness=double.PositiveInfinity;
                int count=0;
                // An unrestricted retry always uses the whole graph.
                var selection=limited ? corridor : default;
                int visits=selection.IsEmpty ? points.Length : selection.Length;
                PortalVisits(visits);
                for(int n=0;n<visits;n++)
                {
                    int i=selection.IsEmpty ? n : selection[n];
                    var point=i==0 ? new Turn(tx,ty,-1) : points[i];
                    double remaining=estimate ? Length((double)point.X-tx,(double)point.Y-ty)*Discount : 0;
                    if(!guide.IsEmpty)
                    {
                        if(successors[i]==NoExit) continue;
                        double price=region.Distance.IsEmpty ? guide[i] : region.Bound(i);
                        if(price>guide[i] && price*Discount>remaining) batch!.Tightened();
                        remaining=Math.Max(remaining,price*Discount);
                    }
                    if(learned) remaining=Math.Max(remaining,lower[i]*Discount);
                    if (remaining>=bound) continue;
                    if (limited && i>0)
                    {
                        if (remaining+Length(point.X-startX,point.Y-startY)*Discount>=bound) continue;
                    }
                    nodes[count++]=new Corner { Cost=double.PositiveInfinity, Via=-1,
                        Row=point.Row,X=point.X,Y=point.Y,Remaining=remaining,
                        TurnIndex=lower.IsEmpty ? (ushort)0 : (ushort)i };
                }
                RoutePass(limited,count);
                // Districts, traffic and guides may change the set or order
                // of turns. Learn only from the full published graph,
                // including when this search just published its rows.
                bool complete=!limited && cache==null && batch==null && guide.IsEmpty &&
                    count==points.Length && count>CornerRows.Limit;
                var immutable=complete && walls==geometry ? owner?.Forward : null;
                // A traffic suffix may consult the static layer but can
                // never publish its own denial to subsequent travellers.
                var basis=complete ? fixedTurns : null;
                if(immutable!=null && immutable.Separated(startX,startY,tx,ty,Free) ||
                    basis!=null && basis.Separated(startX,startY,tx,ty,Free,points)) break;
                if(!limited && count>SmallGraph && Enclosed(nodes.Slice(0,count),startX,startY)) break;
                using var sections=immutable!=null && halfX>=CrossSections.Minimum ?
                    new CrossSections(oriented!,owner!) : null;
                // A prior member can join at any bend after a legal
                // forward relaxation. Allow one narrowing per pass.
                bool narrow=fixedGoal && !retry && count>SmallGraph && (integrated || !prices.IsEmpty);
                int from=-1, source=-1, scans=0;
                int covered=0,removed=0;
                x=startX; y=startY;
                double cost=0;
                while(from!=0)
                {
                    scans+=count;
                    // A late join is specific to this start. Forecast
                    // later starts at the original frontier width until
                    // they demonstrate a connection of their own.
                    covered+=removed;
                    int next=-1;
                    double best=bound;
                    for(int i=0;i<count;i++)
                    {
                        ref var node=ref nodes[i];
                        if(node.Settled!=0) continue;
                        // No nonnegative leg can improve a price at or
                        // below this prefix. An equal arrival can change
                        // its predecessor only after a positive leg. Even
                        // a blocked edge leaves any old arrival in the race.
                        if(cost<node.Cost && published.Possible(source,node.Row,out bool clear))
                        {
                            double dx=node.X-x,dy=node.Y-y;
                            double total=cost+Math.Sqrt(dx*dx+dy*dy);
                            // A later predecessor may have reached this corner first.
                            // Zero-length duplicate edges cannot replace an arrival.
                            int old=node.Via;
                            bool earlier=estimate && total==node.Cost && total>cost && old>=0 &&
                                (cost<nodes[old].Cost || cost==nodes[old].Cost && from<old);
                            if((total<node.Cost || earlier) &&
                                (!estimate || total+node.Remaining<bound && (i==0 || total+node.Remaining<nodes[0].Cost)) &&
                                (clear || (sections==null || !sections.Blocked(immutable!,from,i)) &&
                                    Edge(source,node.Row,x,y,node.X,node.Y)))
                            {
                                node.Cost=total;
                                node.Via=from;
                                if(narrow && (uint)node.Row<(uint)prices.Length)
                                {
                                    ForwardProof(1);
                                    witness=Math.Min(witness,total+prices[node.Row]);
                                }
                            }
                        }
                        double priority=node.Cost+node.Remaining;
                        if(priority<best) { next=i; best=priority; }
                    }
                    if(next<0) break;
                    if(narrow && next>0)
                    {
                        // A reachable first hop plus a complete single-goal
                        // field witnesses a legal path. Undo the discount on
                        // its priority (including the undiscounted first hop)
                        // or use an earlier member's verified suffix. The
                        // final margin covers reversed rounding within the
                        // estimate's precision envelope. The prefix and
                        // suffix each have at most Limit edges. Even their
                        // combined error fits within 1/256 of the length.
                        double ceiling=(integrated ? best/Discount : witness)/Discount;
                        // Only the first expansion can use a full field.
                        // A later proof always uses the partial suffix column,
                        // so no successor data is live in the matching owner.
                        if(integrated) narrow=false;
                        if(ceiling>0 && ceiling<bound)
                        {
                            narrow=false;
                            Span<ushort> rank=default;
                            if(from>=0)
                                rank=frozen!=null ? batch!.Successors.Span.Slice(0,count) :
                                    cache!.Successors.Reserve(game,count);
                            int kept=Compact(nodes.Slice(0,count),startX,startY,ceiling,ref next,rank);
                            ForwardCut(count,kept,integrated);
                            if(from>=0) removed=count-kept;
                            compacted=kept<count;
                            count=kept;
                        }
                    }
                    RouteWork(false);
                    nodes[next].Settled=1;
                    from=next;
                    cost=nodes[from].Cost;
                    x=nodes[from].X; y=nodes[from].Y;
                    source=nodes[from].Row;
                }
                ForwardScans(scans);
                batch?.Charge(scans,covered);
                if(shared!=null && guide.IsEmpty) shared.Scans+=scans;
                if(from==0)
                {
                    if(collect && ShareSuffix(count,removed,batch!.Remaining))
                    {
                        if(prices.IsEmpty)
                        {
                            prices=frozen!=null ? batch!.Distance.Span.Slice(0,points.Length) :
                                cache!.Distance.Reserve(game,points.Length);
                            prices.Fill(double.PositiveInfinity);
                            ForwardProof(prices.Length);
                            shared!.HasSuffixes=true;
                        }
                        SaveSuffixes(nodes.Slice(0,count),prices);
                        if(!lower.IsEmpty && !Due(shared!,points.Length,batch,next:true))
                            shared!.Learned=Learn(nodes.Slice(0,count),lower,learned);
                    }
                    for(int i=nodes[0].Via;i>=0;i=nodes[i].Via) route.Push((nodes[i].X,nodes[i].Y));
                    var answer=new Leg(route);
                    if(frozen==null) shared?.Remember(startX,startY,answer);
                    return answer;
                }
                // A failed narrowed search never owns a denial. Restore
                // the complete ordered graph before returning no path.
                if(cache?.Regional==true) return Retry(startX,startY);
                if(!limited && !compacted)
                {
                    immutable?.Exhausted(nodes.Slice(0,count),startX,startY);
                    break;
                }
                retry=compacted;
                // A short movement can require a long trip around a queue.
                // Retry on the existing district scale before scanning every
                // row of a large traffic graph for each reached corner.
                // The same strict ellipse proof applies. Only a complete
                // unrestricted search can refuse the request.
                bound=fixedTurns!=null && bound<CornerRows.District ?
                    CornerRows.District : double.PositiveInfinity;
            }
            // Clear ground under a straight ray does not guarantee support
            // at an obstacle's tangents. Search the stamped terrain once
            // before denying an installed path that exhausted every turn.
            if(trail && Free(startX,startY,startX,startY))
            {
                var terrain=Trail(oriented!,startX,startY,tx,ty,Free,route,portals,out _,link:Link(),
                    attempts:Approaches(),traffic:parked!=null,
                    approachFirst:TrafficAtStart(parked,startX,startY,tx,ty));
                if(terrain==RouteResolution.Found)
                {
                    var answer=new Leg(route);
                    if(frozen==null) shared?.Remember(startX,startY,answer);
                    return answer;
                }
                incomplete|=terrain==RouteResolution.Incomplete;
            }
            var miss=ResolveMiss(incomplete,startX,startY);
            if(frozen==null) shared?.Remember(startX,startY,miss);
            return miss;
        }
    }
}
