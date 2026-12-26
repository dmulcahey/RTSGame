#nullable enable
using System;

namespace Crossing
{
    public static partial class Battlefield
    {
        // Occupied tiles of one disclosed, directed corner graph. Index
        // the *ordered* turns, including duplicates. Goal slot zero changes
        // on each request. It never contributes to the tile bounds.
        internal sealed class TurnTiles
        {
            internal struct Range
            {
                internal int L,T,R,B,First;
            }

            // Only the writer builds directories. All graph slots in a match
            // share this scratch. Detached previews never borrow it.
            internal sealed class Scratch
            {
                internal readonly Duel.RouteColumn<ushort> Bins=new();
                internal readonly Duel.RouteColumn<uint> Mask=new(bits:true);
            }
            private Scratch? preview;

            // The owning graph keeps its column wrapper across native
            // handoff and clears the directory before replacing any turns.
            // Resolve its current span at use, never retain a native address.
            private readonly Duel.RouteColumn<Turn> owner;
            internal TurnTiles(Duel.RouteColumn<Turn> owner)=>this.owner=owner;
            internal ReadOnlySpan<Turn> Points=>Ready ? owner.Span.Slice(0,Ids.Length+1) : default;

            // At most Limit-1 static turns and one terminal offset. These
            // columns stay with their bounded graph slot across evictions.
            private readonly Duel.RouteColumn<Range> ranges=new();
            private readonly Duel.RouteColumn<ushort> ids=new();
            private int occupied;
            internal bool Ready=>occupied!=0;
            internal ReadOnlySpan<Range> Ranges=>occupied==0 ? default : ranges.Span.Slice(0,occupied+1);
            internal ReadOnlySpan<ushort> Ids=>occupied==0 ? default : ids.Span.Slice(0,ranges.Span[occupied].First);
            internal void Clear()=>occupied=0;

            // Only the writer binds storage. The first native bind after
            // opening preserves the initialized prefix, including the end.
            internal void Bind(Duel? game,RidgeMap map,int pointCount)
            {
                int length=pointCount-1;
                if(occupied!=0)
                {
                    ranges.Reserve(game,occupied+1,occupied+1);
                    ids.Reserve(game,length,length);
                    return;
                }
                if(length<=0 || pointCount>CornerRows.Limit) return;
                var points=owner.Span.Slice(0,pointCount);

                // Use the public survey's half-open tile convention. Even
                // the widest coastal chart needs only a few KiB of counts.
                int left=RidgeLayout.OriginX-map.Margin,top=map.Top;
                int stride=1+((2*map.Margin)>>RidgeTileRanges.Shift);
                int cells=checked(stride*(1+((map.Bottom-top)>>RidgeTileRanges.Shift)));
                var scratch=game?.Navigation.TileScratch ?? (preview??=new Scratch());
                var bins=scratch.Bins.Reserve(game,cells);
                var mask=scratch.Mask.Reserve(game,(cells+31)>>5);
                bins.Clear();
                mask.Clear();
                int Cell(Turn p)=>((p.Y-top)>>RidgeTileRanges.Shift)*stride+
                    ((p.X-left)>>RidgeTileRanges.Shift);
                int count=0;
                for(int i=1;i<points.Length;i++)
                {
                    var p=points[i];
                    if(!map.Contains(p.X,p.Y)) return;
                    int cell=Cell(p);
                    if(bins[cell]++==0)
                    {
                        count++;
                        mask[cell>>5]|=1u<<(cell&31);
                    }
                }

                var blocks=ranges.Reserve(game,count+1);
                var turns=ids.Reserve(game,length);
                int end=0,n=0;
                for(int word=0;word<mask.Length;word++)
                {
                    uint bits=mask[word];
                    while(bits!=0)
                    {
                        int i=(word<<5)+RidgeBits.TakeBit(ref bits);
                        end+=bins[i];
                        bins[i]=(ushort)n;
                        blocks[n++]=new Range{L=int.MaxValue,T=int.MaxValue,R=int.MinValue,B=int.MinValue,First=end};
                    }
                }
                blocks[n]=new Range{First=length};
                // Reverse scatter leaves ascending IDs in each tile. Tight
                // bounds avoid admitting empty portions of a clipped tile.
                for(int i=length;i>0;i--)
                {
                    var p=points[i];
                    ref var tile=ref blocks[bins[Cell(p)]];
                    turns[--tile.First]=(ushort)i;
                    tile.L=Math.Min(tile.L,p.X); tile.T=Math.Min(tile.T,p.Y);
                    tile.R=Math.Max(tile.R,p.X); tile.B=Math.Max(tile.B,p.Y);
                }
                occupied=n;
                PortalVisits(2*length);
                TileBuild(length,n);
            }
        }

        // The visibility graph has long directed edges. A settled turn
        // prices an exit for *every* tile that can improve, including tiles
        // that have already received a more expensive exit. Use the original
        // forward clearance and Euclidean weight, never a reversed edge.
        internal delegate bool Passage(int from,int to,double x,double y,int tx,int ty);
        internal const ushort AtGoal=ushort.MaxValue-1, NoExit=ushort.MaxValue;

        // Borrow the forward nodes only until integration completes. One
        // slot per turn covers the indexed heap and the smaller directory
        // of active tiles. No extra lane allocation or full adjacency table.
        private struct PendingTurn
        {
            internal double Ceiling;
            internal int Tile,Heap,Position;
        }

        private ref struct Frontier
        {
            private readonly Span<PendingTurn> slots;
            private readonly ReadOnlySpan<double> distance;
            private int count;
            internal Frontier(Span<PendingTurn> slots,ReadOnlySpan<double> distance)
            {
                this.slots=slots;
                this.distance=distance;
                count=0;
            }

            private bool Before(int a,int b)=>distance[a]<distance[b] ||
                distance[a]==distance[b] && a<b;

            // Position is zero before discovery, one-based while queued
            // and negative after settlement. The dynamic goal skips the heap.
            private void Place(int pos,int id)
            {
                slots[pos].Heap=id;
                slots[id].Position=pos+1;
            }
            internal void Decrease(int id)
            {
                int i=slots[id].Position-1;
                if(i<0) i=count++;
                while(i>0)
                {
                    int parent=(i-1)/2, prior=slots[parent].Heap;
                    if(!Before(id,prior)) break;
                    Place(i,prior);
                    i=parent;
                }
                Place(i,id);
            }
            internal int Take()
            {
                if(count==0) return -1;
                int id=slots[0].Heap;
                int last=slots[--count].Heap;
                if(count>0)
                {
                    int i=0;
                    while(i*2+1<count)
                    {
                        int child=i*2+1;
                        if(child+1<count && Before(slots[child+1].Heap,slots[child].Heap)) child++;
                        int prior=slots[child].Heap;
                        if(!Before(prior,last)) break;
                        Place(i,prior);
                        i=child;
                    }
                    Place(i,last);
                }
                slots[id].Position=-1;
                return id;
            }
        }

        internal struct FlowWork
        {
            internal int Visits,Bounds,Settled,Relaxed;
        }

        static partial void FlowBuilt(FlowWork work);

        internal static FlowWork IntegrateTurns(ReadOnlySpan<Turn> turns,Turn goal,TurnTiles? tiles,
            Span<Corner> scratch,Span<double> distance,Span<ushort> next,Passage allows)
        {
            int length=turns.Length;
            if(length<1 || length>CornerRows.Limit) throw new ArgumentOutOfRangeException(nameof(turns));
            if(scratch.Length<length || distance.Length<length || next.Length<length)
                throw new ArgumentException("Incomplete turn field.");
            var slots=System.Runtime.InteropServices.MemoryMarshal.Cast<Corner,PendingTurn>(scratch).Slice(0,length);
            var queue=new Frontier(slots,distance);
            var ranges=tiles?.Ready==true ? tiles.Ranges : default;
            var ids=ranges.IsEmpty ? default : tiles!.Ids;
            // Span equality checks starting address and length in O(1).
            // Equal counts on two different graphs prove no shared bounds.
            if(!ranges.IsEmpty && turns!=tiles!.Points)
                throw new ArgumentException("Turn directory does not cover this graph.",nameof(tiles));
            // A missing directory means one unbounded tile. It is never
            // evidence of an unreachable point. Parked and first-pass
            // parallel graphs use this exact path.
            int active=ranges.IsEmpty ? 1 : ranges.Length-1;
            for(int i=0;i<length;i++)
            {
                slots[i]=new PendingTurn { Tile=i, Ceiling=double.PositiveInfinity };
                distance[i]=double.PositiveInfinity;
                next[i]=NoExit;
            }
            distance[0]=0;
            next[0]=AtGoal;
            var work=new FlowWork();
            for(int j=0;j>=0;j=queue.Take())
            {
                work.Settled++;
                var exit=j==0 ? goal : turns[j];
                double onward=distance[j];
                for(int k=0;k<active;)
                {
                    int tile=slots[k].Tile;
                    int first=1,end=length;
                    if(!ranges.IsEmpty)
                    {
                        ref readonly var r=ref ranges[tile];
                        // Every unsettled label in the tile is at most
                        // Ceiling. Labels only decrease, so even a stale
                        // maximum remains safe. Distance to the tight box
                        // is a lower bound using the same monotone operations.
                        work.Bounds++;
                        // Settled prices never fall. Once even a zero-length
                        // exit costs too much the whole tile can retire.
                        if(onward>=slots[tile].Ceiling)
                        {
                            slots[k].Tile=slots[--active].Tile;
                            continue;
                        }
                        double dx=(double)exit.X-Math.Clamp(exit.X,r.L,r.R);
                        double dy=(double)exit.Y-Math.Clamp(exit.Y,r.T,r.B);
                        if(onward+Length(dx,dy)>=slots[tile].Ceiling) { k++; continue; }
                        first=r.First;
                        end=ranges[tile+1].First;
                    }
                    work.Visits+=end-first;
                    double ceiling=0;
                    for(int a=first;a<end;a++)
                    {
                        int i=ranges.IsEmpty ? a : ids[a];
                        if(slots[i].Position<0) continue;
                        ref readonly var origin=ref turns[i];
                        double cost=onward+Length((double)origin.X-exit.X,(double)origin.Y-exit.Y);
                        // Strict improvement only. Each successor is already
                        // settled, so duplicate zero-length turns cannot loop.
                        if(cost<distance[i] && allows(origin.Row,exit.Row,origin.X,origin.Y,exit.X,exit.Y))
                        {
                            distance[i]=cost;
                            next[i]=(ushort)j;
                            queue.Decrease(i);
                            work.Relaxed++;
                        }
                        ceiling=Math.Max(ceiling,distance[i]);
                    }
                    slots[tile].Ceiling=ceiling;
                    if(ceiling==0) slots[k].Tile=slots[--active].Tile;
                    else k++;
                }
            }
            FlowBuilt(work);
            return work;
        }

        static partial void TileBuild(int points,int occupied);
        static partial void TileScan(int occupied,int accepted,int visited,int total);

        internal sealed partial class SectorField
        {
            // Each parallel lane owns a field. Bind before dispatch so even
            // the first tiled integration on a worker only borrows words.
            private readonly Duel.RouteColumn<uint> selection=new(bits:true);
            internal void Bind(Duel? game,CornerRows graph,int words)
            {
                if(graph.Tiles is {Ready:true}) selection.Reserve(game,words);
                Integrated=false;
            }

            // The same monotone leg tests cover a point and an enclosing
            // rectangle. Reject only if even the two independent nearest
            // distances cannot fit below this sector's ceiling.
            private static double Separation(int low,int high,double a,double b) =>
                low>b ? low-b : high<a ? a-high : 0;
            private bool Inside(int l,int t,int r,int b,double limit)
            {
                double toGoal=Length(Separation(l,r,west,east),Separation(t,b,north,south));
                double fromStart=Length(Separation(l,r,left,right),Separation(t,b,top,bottom));
                return toGoal*Discount+fromStart*Discount<limit;
            }

            private int Integrate(Duel? game,TurnTiles? tiles,ReadOnlySpan<Turn> points,Span<ushort> portals,
                double limit,bool reserved)
            {
                int count=1;
                portals[0]=0;
                if(tiles==null || !tiles.Ready)
                {
                    PortalVisits(points.Length);
                    for(int i=1;i<points.Length;i++)
                    {
                        ref readonly var p=ref points[i];
                        if(Inside(p.X,p.Y,p.X,p.Y,limit)) portals[count++]=(ushort)i;
                    }
                    return count;
                }

                if(points!=tiles.Points)
                    throw new ArgumentException("Turn directory does not cover this graph.",nameof(tiles));
                // Tile order cannot own an equal-cost fork. Emit set bits in
                // graph order, up to 32 words for the bounded corner graph.
                int words=(points.Length+31)>>5;
                var selected=reserved ? selection.Span.Slice(0,words) : selection.Reserve(game,words);
                selected.Clear();
                var ranges=tiles.Ranges;
                var ids=tiles.Ids;
                int accepted=0,visited=0;
                for(int t=0;t<ranges.Length-1;t++)
                {
                    ref readonly var tile=ref ranges[t];
                    if(!Inside(tile.L,tile.T,tile.R,tile.B,limit)) continue;
                    accepted++;
                    int end=ranges[t+1].First;
                    visited+=end-tile.First;
                    for(int j=tile.First;j<end;j++)
                    {
                        int i=ids[j];
                        ref readonly var p=ref points[i];
                        if(Inside(p.X,p.Y,p.X,p.Y,limit)) selected[i>>5]|=1u<<(i&31);
                    }
                }
                for(int word=0;word<selected.Length;word++)
                {
                    uint bits=selected[word];
                    while(bits!=0) portals[count++]=(ushort)((word<<5)+RidgeBits.TakeBit(ref bits));
                }
                PortalVisits(1+visited);
                TileScan(ranges.Length-1,accepted,visited,points.Length-1);
                return count;
            }
        }
    }
}
