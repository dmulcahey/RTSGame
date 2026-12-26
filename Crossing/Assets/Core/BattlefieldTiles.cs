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
            internal void Bind(Duel? game,RidgeMap map,ReadOnlySpan<Turn> points)
            {
                int length=points.Length-1;
                if(occupied!=0)
                {
                    ranges.Reserve(game,occupied+1,occupied+1);
                    ids.Reserve(game,length,length);
                    return;
                }
                if(length<=0 || points.Length>CornerRows.Limit) return;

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
