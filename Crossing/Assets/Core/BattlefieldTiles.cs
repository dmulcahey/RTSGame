#nullable enable
using System;
using System.Runtime.InteropServices;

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

            // The route storage lease covers exactly one clearance layer
            // through the join. Only its directory builder borrows this
            // scratch. Detached previews never share it with a match.
            internal sealed class Scratch
            {
                internal readonly Duel.RouteColumn<ushort> Bins=new();
                internal readonly Duel.RouteColumn<uint> Mask=new(bits:true);
            }
            private Scratch? preview;

            // One tile of a survey raster. The default value names no tile
            // and differs from tile zero. Read Index only where a column
            // is actually indexed. There is no conversion to or from int.
            internal readonly struct TileId : IEquatable<TileId>
            {
                private readonly int stored; // Index+1. Zero is no tile.
                internal TileId(int index,int cells)
                {
                    if(cells<=0 || (uint)index>=(uint)cells) throw new ArgumentOutOfRangeException(nameof(index));
                    stored=index+1;
                }
                internal bool Valid=>stored!=0;
                internal int Index=>stored!=0 ? stored-1 : Missing();
                private static int Missing()=>throw new InvalidOperationException("No survey tile.");
                public bool Equals(TileId other)=>stored==other.stored;
                public override bool Equals(object? other)=>other is TileId tile && Equals(tile);
                public override int GetHashCode()=>stored;
                public static bool operator==(TileId a,TileId b)=>a.stored==b.stored;
                public static bool operator!=(TileId a,TileId b)=>a.stored!=b.stored;
            }

            // Shared by turn compilation and the writer's goal histogram.
            // The closed survey rectangle is exactly RidgeMap.Contains at
            // zero clearance. Tiles are half-open from the north-west and
            // the last column and row are clipped. Anything else is no tile.
            internal readonly struct Raster
            {
                private readonly int left,top,right,bottom,stride;
                internal readonly int Cells;
                internal Raster(RidgeMap map)
                {
                    left=RidgeLayout.OriginX-map.Margin;
                    right=RidgeLayout.OriginX+map.Margin;
                    top=map.Top;
                    bottom=map.Bottom;
                    if(right<left || bottom<top) throw new ArgumentException("Empty survey raster.",nameof(map));
                    // Bounded spans keep every in-survey offset below int overflow.
                    stride=1+(checked(right-left)>>RidgeTileRanges.Shift);
                    Cells=checked(stride*(1+(checked(bottom-top)>>RidgeTileRanges.Shift)));
                }
                // Reject before subtracting, so no outside point can wrap
                // or alias a column of the adjacent row. A default raster
                // has no cells and therefore no tiles.
                internal TileId Cell(int x,int y)=>
                    Cells==0 || x<left || x>right || y<top || y>bottom ? default :
                    new TileId(((y-top)>>RidgeTileRanges.Shift)*stride+((x-left)>>RidgeTileRanges.Shift),Cells);
            }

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
            // A nonzero count publishes the immutable ranges, IDs and end
            // offset to all lanes. Retirement waits for their writer join.
            private volatile int occupied;
            internal bool Ready=>occupied!=0;
            internal ReadOnlySpan<Range> Ranges=>occupied==0 ? default : ranges.Span.Slice(0,occupied+1);
            internal ReadOnlySpan<ushort> Ids=>occupied==0 ? default : ids.Span.Slice(0,ranges.Span[occupied].First);
            internal long Revision { get; private set; }
            internal void Clear()
            {
                occupied=0;
                // A recycled column can have the same address and length.
                // Its effective map, permissions or cost cut changed.
                Revision=checked(Revision+1);
            }

            // A single publication belongs to one frozen clearance cut.
            // Reserve on the writer, fill only on actual reverse demand and
            // release the reference at the join. A later cut cannot publish
            // a different column, a shorter prefix or a retired revision.
            internal sealed class Publisher
            {
                private readonly TurnTiles directory;
                private readonly Scratch scratch;
                private readonly RidgeMap map;
                private readonly int count;
                private readonly long revision;
                internal Publisher(TurnTiles directory,Duel game,RidgeMap map,int count)
                {
                    if(count<=1 || count>CornerRows.Limit || count>directory.owner.Span.Length)
                        throw new ArgumentOutOfRangeException(nameof(count));
                    this.directory=directory;
                    this.map=map;
                    this.count=count;
                    revision=directory.Revision;
                    int cells=new Raster(map).Cells;
                    scratch=game.Navigation.TileScratch;
                    scratch.Bins.Reserve(game,cells);
                    scratch.Mask.Reserve(game,(cells+31)>>5);
                    // One range per static turn plus the end offset.
                    directory.ranges.Reserve(game,count);
                    directory.ids.Reserve(game,count-1);
                }

                internal void Publish(ReadOnlySpan<Turn> turns)
                {
                    if(revision!=directory.Revision || turns!=directory.owner.Span.Slice(0,count))
                        throw new ArgumentException("Turn directory does not cover this graph.",nameof(turns));
                    if(directory.Ready) return;
                    lock(this)
                    {
                        if(!directory.Ready) directory.Fill(null,map,count,scratch,reserved:true);
                    }
                }
            }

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
                Fill(game,map,pointCount,game?.Navigation.TileScratch ?? (preview??=new Scratch()),reserved:false);
            }

            private void Fill(Duel? game,RidgeMap map,int pointCount,Scratch scratch,bool reserved)
            {
                int length=pointCount-1;
                var points=owner.Span.Slice(0,pointCount);

                // Use the public survey's half-open tile convention. Even
                // the widest coastal chart needs only a few KiB of counts.
                var raster=new Raster(map);
                int cells=raster.Cells;
                var bins=reserved ? scratch.Bins.Span.Slice(0,cells) : scratch.Bins.Reserve(game,cells);
                int words=(cells+31)>>5;
                var mask=reserved ? scratch.Mask.Span.Slice(0,words) : scratch.Mask.Reserve(game,words);
                bins.Clear();
                mask.Clear();
                // Every turn was admitted below, so a missing tile throws.
                int Cell(Turn p)=>raster.Cell(p.X,p.Y).Index;
                int count=0;
                for(int i=1;i<points.Length;i++)
                {
                    var p=points[i];
                    // An unindexable graph keeps the exact untiled path.
                    var tile=raster.Cell(p.X,p.Y);
                    if(!tile.Valid) return;
                    int cell=tile.Index;
                    if(bins[cell]++==0)
                    {
                        count++;
                        mask[cell>>5]|=1u<<(cell&31);
                    }
                }

                var blocks=reserved ? ranges.Span.Slice(0,count+1) : ranges.Reserve(game,count+1);
                var turns=reserved ? ids.Span.Slice(0,length) : ids.Reserve(game,length);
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
        // The route graph and the terrain search use the same heap order
        // without paying for one another's per-node state.
        private interface IFrontierEntry
        {
            int Heap { get; set; }
            int Position { get; set; }
        }

        private struct PendingTurn : IFrontierEntry
        {
            internal double Ceiling;
            internal int Tile;
            public int Heap { get; set; }
            public int Position { get; set; }
            internal int Sibling,SourceWord;
            internal uint Sources;
        }

        private ref struct Frontier<T> where T:struct,IFrontierEntry
        {
            private readonly Span<T> slots;
            private readonly ReadOnlySpan<double> distance;
            private int count;
            internal Frontier(Span<T> slots,ReadOnlySpan<double> distance)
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
            internal int IndexRows,MaskWords,Incoming;
            // A settled exit certifies every still-unsettled predecessor,
            // either individually or by a bound. Count that demand, not
            // the timing-dependent number of packed facts another lane
            // published. Physical visits stay in the separate counters.
            internal long Pairs(int n)=>(long)Settled*(2*n-Settled-1)/2;
        }

        // Rows are assigned before clearance filtering. Some have no
        // surviving turn, and a repeated tangent can have several. Reuse
        // the frontier scratch for these short lists and for selected words.
        private static int IndexSources(ReadOnlySpan<Turn> turns,Span<PendingTurn> slots,
            int rows,Span<ushort> first,Span<uint> present,out int aliases,ref FlowWork work)
        {
            present.Clear();
            work.IndexRows+=present.Length;
            int words=0;
            aliases=0;
            for(int i=turns.Length-1;i>0;i--)
            {
                work.IndexRows++;
                int row=turns[i].Row;
                if((uint)row>=(uint)rows) return 0;
                int word=row>>4;
                uint bit=1u<<((row&15)*2);
                if((present[word]&bit)!=0)
                {
                    slots[i].Sibling=first[row];
                    aliases++;
                }
                first[row]=(ushort)i;
                present[word]|=bit;
                words=Math.Max(words,word+1);
            }
            return words;
        }

        // Each selected bit occupies its own pair. Sum into nibbles,
        // then bytes. A word contains at most 16 possible predecessors.
        private static int Sources(uint bits)
        {
            uint pairs=(bits&0x33333333u)+((bits>>2)&0x33333333u);
            uint bytes=(pairs+(pairs>>4))&0x0f0f0f0fu;
            return (int)(unchecked(bytes*0x01010101u)>>24);
        }

        private static int SelectIncoming(CornerRows.Incoming incoming,int exit,
            ReadOnlySpan<uint> present,Span<PendingTurn> slots,int aliases,int active,ref FlowWork work)
        {
            // A tile expansion must at least test every active bound
            // and every point in a tile with no finite price ceiling.
            // An aborted probe changes no label.
            int left=active-present.Length-aliases;
            if(left<=0) return -1;
            int count=0;
            for(int w=0;w<present.Length;w++)
            {
                work.MaskWords++;
                uint bits=incoming.Candidates(exit,w,present[w]);
                if(bits==0) continue;
                left-=1+Sources(bits);
                if(left<0) return -1;
                slots[count].SourceWord=w;
                slots[count++].Sources=bits;
            }
            work.MaskWords+=count;
            work.Incoming++;
            return count;
        }

        static partial void FlowBuilt(FlowWork work);

        private static void Relax(int i,in Turn origin,int j,in Turn exit,double onward,
            Span<double> distance,Span<ushort> next,ref Frontier<PendingTurn> queue,Passage allows,ref FlowWork work)
        {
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
        }

        internal static FlowWork IntegrateTurns(ReadOnlySpan<Turn> turns,Turn goal,TurnTiles? tiles,
            Span<Corner> scratch,Span<double> distance,Span<ushort> next,Passage allows,
            CornerRows? graph=null)
        {
            int length=turns.Length;
            if(length<1 || length>CornerRows.Limit) throw new ArgumentOutOfRangeException(nameof(turns));
            if(scratch.Length<length || distance.Length<length || next.Length<length)
                throw new ArgumentException("Incomplete turn field.");
            var slots=MemoryMarshal.Cast<Corner,PendingTurn>(scratch).Slice(0,length);
            var queue=new Frontier<PendingTurn>(slots,distance);
            var ranges=tiles?.Ready==true ? tiles.Ranges : default;
            var ids=ranges.IsEmpty ? default : tiles!.Ids;
            // Span equality checks starting address and length in O(1).
            // Equal counts on two different graphs prove no shared bounds.
            if(!ranges.IsEmpty && turns!=tiles!.Points)
                throw new ArgumentException("Turn directory does not cover this graph.",nameof(tiles));
            // A missing directory means one unbounded tile. It is never
            // evidence of an unreachable point. Parked traffic and
            // unindexable graphs still use this exact path.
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
            var incoming=graph==null ? default : new CornerRows.Incoming(graph,tiles,turns);
            Span<ushort> firstByRow=default;
            Span<uint> present=default;
            int aliases=0,uncapped=0;
            if(graph!=null)
            {
                // Only the first length PendingTurns belong to the heap.
                // Borrow whole mask words and their row heads from the
                // unused tail of this search's forward nodes. A sparse ID
                // beyond the available prefix falls back to exact tiles.
                var tail=MemoryMarshal.AsBytes(scratch.Slice(0,length)).Slice(MemoryMarshal.AsBytes(slots).Length);
                const int group=16*sizeof(ushort)+sizeof(uint);
                int capacity=Math.Min(CornerRows.Limit/16,tail.Length/group);
                present=MemoryMarshal.Cast<byte,uint>(tail.Slice(0,capacity*sizeof(uint)));
                firstByRow=MemoryMarshal.Cast<byte,ushort>(tail.Slice(capacity*sizeof(uint),capacity*16*sizeof(ushort)));
                int rows=Math.Min(incoming.Rows,firstByRow.Length);
                int words=IndexSources(turns,slots,rows,firstByRow,present,out aliases,ref work);
                present=present.Slice(0,words);
            }
            for(int j=0;j>=0;j=queue.Take())
            {
                work.Settled++;
                var exit=j==0 ? goal : turns[j];
                double onward=distance[j];
                if(j>0 && !present.IsEmpty)
                {
                    // Keep duplicate IDs until their final alias settles.
                    int row=exit.Row;
                    int head=firstByRow[row];
                    work.IndexRows++;
                    while(head!=0 && slots[head].Position<0)
                    {
                        head=slots[head].Sibling;
                        work.IndexRows++;
                    }
                    firstByRow[row]=(ushort)head;
                    if(head==0) present[row>>4]&=~(1u<<((row&15)*2));
                    int chosen=SelectIncoming(incoming,row,present,slots,aliases,active+uncapped,ref work);
                    if(chosen>=0)
                    {
                        // Skipping the tile pass leaves only *higher*
                        // ceilings. Strict relaxation and the heap's ID tie
                        // order give identical distances and successors.
                        for(int p=0;p<chosen;p++)
                        {
                            uint bits=slots[p].Sources;
                            int start=slots[p].SourceWord*16;
                            while(bits!=0)
                            {
                                int id=start+(RidgeBits.TakeBit(ref bits)>>1);
                                for(int i=firstByRow[id];i!=0;i=slots[i].Sibling)
                                {
                                    work.Visits++;
                                    if(slots[i].Position<0) continue;
                                    Relax(i,turns[i],j,exit,onward,distance,next,ref queue,allows,ref work);
                                }
                            }
                        }
                        continue;
                    }
                }
                // Every unsettled origin with infinite cost leaves its
                // tile's ceiling infinite. Finite forward bounds cannot
                // reject that tile until a sweep actually reprices it.
                // A mask pass leaves the previous tile bounds untouched.
                uncapped=0;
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
                        Relax(i,turns[i],j,exit,onward,distance,next,ref queue,allows,ref work);
                        ceiling=Math.Max(ceiling,distance[i]);
                    }
                    slots[tile].Ceiling=ceiling;
                    if(double.IsPositiveInfinity(ceiling)) uncapped+=end-first;
                    if(ceiling==0) slots[k].Tile=slots[--active].Tile;
                    else k++;
                }
            }
            FlowBuilt(work);
            return work;
        }

        // One immutable clearance cut, one bounded tile graph and one
        // compatible goal set. The writer changes goals between joins.
        // A portal is a legal directed visibility edge across tile bounds.
        // The same exact forward price serves both adjacency orders.
        internal sealed class PortalGraph
        {
            internal delegate double Price(Turn source,Turn target);
            internal struct Work
            {
                internal int Tests,Arcs,Crossings,Components,LandmarkEdges;
                internal int Goals,Reused,Invalidated,SeedTests,Repairs,Visits,Relaxed,Boundary,Dependencies,Settled;
            }

            private struct Vertex
            {
                internal int Out,In,Tile,Component;
            }
            // The same position indexes two different ranges. The outgoing
            // range needs only its destination. The incoming range stores
            // the source and its offset within that source's outgoing range.
            // With at most one directed link per ordered pair, all three
            // values fit the turn index width. Keep prices at full precision.
            private struct Arc
            {
                private const int Bits=sizeof(uint)*8/3;
                internal const int Points=1<<Bits;
                private const uint Mask=Points-1;
                private uint packed;
                internal Arc(int to)=>packed=(uint)to;
                internal int To=>(int)(packed&Mask);
                internal int From=>(int)((packed>>Bits)&Mask);
                internal int Offset=>(int)(packed>>(2*Bits));
                internal void Incoming(int from,int offset) =>
                    packed=(packed&Mask)|((uint)from<<Bits)|((uint)offset<<(2*Bits));
            }
            private struct Sink
            {
                internal Turn Goal;
                internal double FromAnchor,TerminalPotential;
                internal bool Retained;
            }

            // Match the existing per-table allowance for directed edge
            // bits. One arc word and one forward price per legal edge.
            internal const int EdgeLimit=CornerRows.Limit*CornerRows.Limit/4/(sizeof(uint)+sizeof(double));
            private readonly Duel.RouteColumn<Vertex> vertices=new();
            private readonly Duel.RouteColumn<Arc> arcs=new();
            private readonly Duel.RouteColumn<double> prices=new();
            private readonly Duel.RouteColumn<Sink> sinks=new();
            private readonly Duel.RouteColumn<double> distances=new();
            private readonly Duel.RouteColumn<ushort> directions=new();
            private TurnTiles? tiles;
            private int n,edges,targets,seat,anchorComponent;
            private long revision;
            private bool full,open;
            internal bool Ready=>tiles!=null;
            internal bool Overflow=>full;
            private double CheckedPrice(double price)
            {
                if(!double.IsPositiveInfinity(price) && (!(price>=0) || price*n>PrecisionLimit))
                    throw new ArgumentOutOfRangeException(nameof(price));
                return price;
            }

            internal void Close()=>open=false;
            internal void Reset()
            {
                if(open) throw new InvalidOperationException("A route batch still owns this graph.");
                tiles=null;
                n=edges=targets=0;
                full=false;
            }

            private static int Root(Span<PendingTurn> nodes,int id)
            {
                while(nodes[id].Position!=id)
                {
                    nodes[id].Position=nodes[nodes[id].Position].Position;
                    id=nodes[id].Position;
                }
                return id;
            }

            internal bool Compile(Duel game,TurnTiles directory,Price price,ref Work work)
            {
                if(open || Ready || full || !directory.Ready)
                    throw new InvalidOperationException("Unexpected portal graph binding.");
                var points=directory.Points;
                n=points.Length;
                // A wider future directory must fall back before any cast.
                if(n>Arc.Points) { full=true; return false; }
                int capacity=Math.Min(EdgeLimit,(n-1)*(n-2));
                var links=arcs.Reserve(game,capacity);
                var weights=prices.Reserve(game,capacity);
                var nodes=vertices.Reserve(game,n+1);
                var slots=Scratch(game);
                var ranges=directory.Ranges;
                var ids=directory.Ids;
                nodes.Clear();
                work.Components=n-1;
                for(int t=0;t<ranges.Length-1;t++)
                for(int k=ranges[t].First;k<ranges[t+1].First;k++)
                {
                    int i=ids[k];
                    nodes[i].Tile=t;
                    slots[i].Position=i;
                }
                edges=0;
                for(int i=1;i<n;i++)
                {
                    nodes[i].Out=edges;
                    foreach(int j in ids)
                    {
                        if(i==j) continue;
                        work.Tests++;
                        double weight=CheckedPrice(price(points[i],points[j]));
                        if(double.IsPositiveInfinity(weight)) continue;
                        if(edges==capacity)
                        {
                            full=true;
                            return false;
                        }
                        links[edges]=new Arc(j);
                        weights[edges++]=weight;
                        nodes[j].In++;
                        if(nodes[i].Tile!=nodes[j].Tile) work.Crossings++;
                        int a=Root(slots,i),b=Root(slots,j);
                        if(a!=b) { slots[b].Position=a; work.Components--; }
                    }
                }
                // Prefix then scatter stable source IDs into incoming
                // ranges. Weak components never authorize directed travel.
                int end=0;
                for(int i=1;i<n;i++)
                {
                    int count=nodes[i].In;
                    nodes[i].Component=Root(slots,i);
                    nodes[i].In=slots[i].Tile=end;
                    end+=count;
                }
                nodes[n].Out=nodes[n].In=edges;
                for(int i=1;i<n;i++)
                for(int k=nodes[i].Out;k<nodes[i+1].Out;k++)
                {
                    int position=slots[links[k].To].Tile++;
                    links[position].Incoming(i,k-nodes[i].Out);
                }
                work.Arcs=edges;
                var fields=distances.Reserve(game,3*n);
                directions.Reserve(game,n);
                // A coastal tile can be a single isolated rock. Place the
                // directed landmark at the western extent of the largest
                // connected component instead. Keep tile order for ties.
                // Connectivity only selects a bound and never grants a leg.
                int anchor=ids[0];
                if(work.Components>1)
                {
                    slots.Clear();
                    foreach(int i in ids) slots[nodes[i].Component].Sibling++;
                    foreach(int i in ids)
                    {
                        int size=slots[nodes[i].Component].Sibling;
                        int best=slots[nodes[anchor].Component].Sibling;
                        if(size>best || size==best && points[i].X<points[anchor].X) anchor=i;
                    }
                }
                anchorComponent=nodes[anchor].Component;
                for(int k=1;k<=2;k++)
                {
                    var field=fields.Slice(k*n,n);
                    field.Fill(double.PositiveInfinity);
                    field[anchor]=0;
                    slots.Clear();
                    var queue=new Frontier<PendingTurn>(slots,field);
                    queue.Decrease(anchor);
                    Walk(ref queue,field,default,forward:k==1,ref work);
                }
                tiles=directory;
                revision=directory.Revision;
                return true;
            }

            private Span<PendingTurn> Scratch(Duel game)=>
                MemoryMarshal.Cast<Corner,PendingTurn>(
                    game.Navigation.Search.Reserve(game,n)).Slice(0,n);

            private void Walk(ref Frontier<PendingTurn> queue,Span<double> field,Span<ushort> next,bool forward,ref Work work)
            {
                var nodes=vertices.Span;
                var links=arcs.Span;
                var weights=prices.Span;
                for(int i=queue.Take();i>=0;i=queue.Take())
                {
                    int first=forward ? nodes[i].Out : nodes[i].In;
                    int end=forward ? nodes[i+1].Out : nodes[i+1].In;
                    if(next.IsEmpty) work.LandmarkEdges+=end-first;
                    else { work.Settled++; work.Visits+=end-first; }
                    for(int p=first;p<end;p++)
                    {
                        int j=forward ? links[p].To : links[p].From;
                        int index=forward ? p : nodes[j].Out+links[p].Offset;
                        double cost=field[i]+weights[index];
                        if(cost>=field[j]) continue;
                        field[j]=cost;
                        if(!next.IsEmpty) { next[j]=(ushort)i; work.Relaxed++; }
                        queue.Decrease(j);
                    }
                }
            }

            // Only the writer touches this scratch, before the frontier
            // borrows it. Reverse the chosen successor forest, not every
            // directed link. Strict improvement from settled turns keeps
            // chains acyclic even on zero-cost ties. Turn zero is reserved.
            private bool Invalidate(Span<PendingTurn> slots,ReadOnlySpan<Sink> goals,
                Span<double> field,Span<ushort> next,ref Work work)
            {
                int count=0;
                bool surviving=false;
                for(int i=1;i<n;i++)
                {
                    int step=next[i];
                    if(step==NoExit) continue;
                    if(step<CornerRows.Limit)
                    {
                        // SourceWord is the head of this turn's predecessor
                        // list until invalidation finishes.
                        slots[i].Sibling=slots[step].SourceWord;
                        slots[step].SourceWord=i;
                        continue;
                    }
                    int target=step-CornerRows.Limit;
                    if(target<goals.Length && goals[target].Retained) surviving=true;
                    else slots[count++].Heap=i;
                }
                var nodes=vertices.Span;
                int outgoing=0,incoming=edges;
                for(int k=0;k<count;k++)
                {
                    int i=slots[k].Heap;
                    next[i]=NoExit;
                    field[i]=double.PositiveInfinity;
                    slots[i].Tile=1;
                    outgoing+=nodes[i+1].Out-nodes[i].Out;
                    incoming-=nodes[i+1].In-nodes[i].In;
                    for(int j=slots[i].SourceWord;j!=0;j=slots[j].Sibling)
                    {
                        work.Dependencies++;
                        slots[count++].Heap=j;
                    }
                }
                work.Invalidated=count;
                // The boundary contains only edges from invalid turns to
                // finite survivors. If no chosen terminal survived there
                // are none. All new direct exits are priced in Prepare.
                if(!surviving || outgoing==0 || incoming==0) return false;
                // Return true to pull from invalid turns in the seed loop
                // when the opposite sweep (including its directory) costs
                // at least as many probes. Both visit every boundary edge.
                var ids=tiles!.Ids;
                if(outgoing<=incoming+ids.Length) return true;
                var links=arcs.Span;
                var weights=prices.Span;
                // Compile emitted each outgoing range in this same tile
                // order. Preserve its first minimum and the forward price.
                foreach(int j in ids)
                {
                    if(slots[j].Tile!=0 || next[j]==NoExit) continue;
                    for(int p=nodes[j].In;p<nodes[j+1].In;p++)
                    {
                        int i=links[p].From;
                        work.Boundary++;
                        if(slots[i].Tile==0) continue;
                        double cost=weights[nodes[i].Out+links[p].Offset]+field[j];
                        if(cost<field[i]) { field[i]=cost; next[i]=(ushort)j; }
                    }
                }
                return false;
            }

            internal void Prepare(Duel game,int owner,TurnTiles directory,ReadOnlySpan<Turn> requested,
                Price price,ref Work work)
            {
                if(open || tiles!=directory || !directory.Ready || directory.Revision!=revision ||
                    requested.Length<2 || requested.Length>n)
                    throw new InvalidOperationException("Invalid shared portal demand.");
                // A directory, cut or seat change can invalidate every
                // dependency. A mere slot change leaves the static arcs.
                int previous=owner==seat ? targets : 0;
                targets=0;
                var goals=sinks.Reserve(game,Math.Max(previous,requested.Length),previous).Slice(0,requested.Length);
                int kept=0;
                for(int g=0;g<goals.Length;g++)
                {
                    var point=requested[g];
                    bool retained=g<previous && goals[g].Goal.X==point.X && goals[g].Goal.Y==point.Y &&
                        goals[g].Goal.Row==point.Row;
                    if(retained) kept++;
                    else goals[g]=new Sink { Goal=point, FromAnchor=double.PositiveInfinity };
                    goals[g].Retained=retained;
                }
                // Preserve the entire initialized prefix on native handoff.
                vertices.Reserve(game,n+1,n+1);
                arcs.Reserve(game,edges,edges);
                prices.Reserve(game,edges,edges);
                var fields=distances.Reserve(game,3*n,3*n);
                var next=directions.Reserve(game,n,previous==0 ? 0 : n);
                work.Goals=goals.Length;
                if(kept==previous && kept==goals.Length) work.Reused=1;
                else
                {
                    var field=fields.Slice(0,n);
                    var slots=Scratch(game);
                    slots.Clear();
                    bool pullBoundary=false;
                    if(previous==0)
                    {
                        field.Fill(double.PositiveInfinity);
                        field[0]=0;
                        next.Fill(NoExit);
                        next[0]=AtGoal;
                    }
                    else
                    {
                        work.Repairs++;
                        if(kept<previous) pullBoundary=Invalidate(slots,goals,field,next,ref work);
                    }
                    var nodes=vertices.Span;
                    var links=arcs.Span;
                    var weights=prices.Span;
                    var points=directory.Points;
                    var queue=new Frontier<PendingTurn>(slots,field);
                    for(int i=1;i<n;i++)
                    {
                        bool invalid=slots[i].Tile!=0;
                        if(invalid && pullBoundary)
                        {
                            // A cheaper earlier survivor may have replaced
                            // a preseeded minimum, including on an exact tie.
                            field[i]=double.PositiveInfinity;
                            next[i]=NoExit;
                            for(int p=nodes[i].Out;p<nodes[i+1].Out;p++)
                            {
                                int j=links[p].To;
                                work.Boundary++;
                                if(slots[j].Tile!=0) continue;
                                double cost=weights[p]+field[j];
                                if(cost<field[i]) { field[i]=cost; next[i]=(ushort)j; }
                            }
                        }
                        double prior=field[i];
                        for(int g=0;g<goals.Length;g++)
                        {
                            ref var goal=ref goals[g];
                            if(!invalid && goal.Retained) continue;
                            double direct=CheckedPrice(price(points[i],goal.Goal));
                            work.SeedTests++;
                            if(direct<field[i])
                            {
                                field[i]=direct;
                                next[i]=(ushort)(CornerRows.Limit+g);
                            }
                            if(goal.Retained || double.IsPositiveInfinity(direct)) continue;
                            if(nodes[i].Component!=anchorComponent)
                            {
                                goal.TerminalPotential=double.PositiveInfinity;
                                continue;
                            }
                            goal.FromAnchor=Math.Min(goal.FromAnchor,fields[n+i]+direct);
                            // A dynamic terminal is never an interior vertex.
                            // Extend the static reverse potential D(v)=d(v,L)
                            // across every legal edge v->g. D(g)>=D(v)-c(v,g)
                            // gives D(u)-D(g)<=d(u,g) by telescoping. A legal
                            // predecessor with no path to L disables this term.
                            goal.TerminalPotential=Math.Max(goal.TerminalPotential,fields[2*n+i]-direct);
                        }
                        if((invalid || field[i]<prior) && !double.IsPositiveInfinity(field[i]))
                        {
                            // The ordered seed loop sees new direct prices
                            // at smaller IDs before later invalid turns. If
                            // one improved, resume the original pull for the
                            // rest of this pass to preserve its first minimum.
                            if(!invalid && kept<previous) pullBoundary=true;
                            queue.Decrease(i);
                            work.Relaxed++;
                        }
                    }
                    Walk(ref queue,field,next,forward:false,ref work);
                }
                targets=goals.Length;
                seat=owner;
                open=true;
            }

            internal readonly ref struct Sample
            {
                internal readonly ReadOnlySpan<double> Distance;
                internal readonly ReadOnlySpan<ushort> Next;
                private readonly ReadOnlySpan<double> from,to;
                private readonly double outbound,returning,error;
                internal Sample(PortalGraph graph,int goal)
                {
                    int count=graph.n;
                    var fields=graph.distances.Span;
                    var sink=graph.sinks.Span[goal];
                    Distance=fields.Slice(0,count);
                    Next=graph.directions.Span.Slice(0,count);
                    from=fields.Slice(count,count);
                    to=fields.Slice(2*count,count);
                    outbound=sink.FromAnchor;
                    returning=sink.TerminalPotential;
                    // Each path has at most P edges below 2^38 mm. Budget
                    // one ulp per sum on both paths and the subtraction.
                    error=(2*count+1)*(PrecisionLimit/(double)(1L<<52));
                }
                internal double Bound(int i)
                {
                    double bound=Distance[i];
                    if(i==0) return bound;
                    if(!double.IsPositiveInfinity(outbound))
                        bound=Math.Max(bound,outbound-from[i]-error);
                    if(!double.IsPositiveInfinity(returning) && !double.IsPositiveInfinity(to[i]))
                        bound=Math.Max(bound,to[i]-returning-error);
                    return bound;
                }
            }

            internal Sample Read(int owner,int slot,int x,int y,ReadOnlySpan<Turn> points)
            {
                if(!open || seat!=owner || (uint)slot>=(uint)targets ||
                    tiles!.Revision!=revision || tiles.Points!=points) return default;
                var goal=sinks.Span[slot].Goal;
                return goal.X==x && goal.Y==y ? new Sample(this,slot) : default;
            }
        }

        static partial void TileBuild(int points,int occupied);
        static partial void TileScan(int occupied,int accepted,int visited,int total);

        internal sealed partial class SectorField
        {
            // Each parallel lane owns a field. Bind before dispatch so even
            // the first tiled integration on a worker only borrows words.
            private readonly Duel.RouteColumn<uint> selection=new(bits:true);
            internal void Bind(Duel? game,int words,bool tiled)
            {
                // A sibling can publish after this lane starts. Reserve
                // the selection mask before either lane borrows columns.
                if(tiled) selection.Reserve(game,words);
                if(words*32>SmallGraph) (Landmark??=new()).Reserve(game,words*32);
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
