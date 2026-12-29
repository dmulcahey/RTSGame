#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // A region is a property of the public survey, independent of the
        // travelling crew and of every private obstacle or working deposit.
        // A label is not a clearance certificate. Keep the original corner
        // in signed millimetres so table and report ordering cannot name it.
        internal readonly struct LandRegion : IEquatable<LandRegion>
        {
            private readonly (ulong Survey,int X,int Y) key;
            internal readonly bool Valid;
            internal LandRegion(ulong survey,int x,int y)
            {
                key=(survey,x,y);
                Valid=true;
            }
            public bool Equals(LandRegion other)=>Valid==other.Valid && key==other.key;
            public override bool Equals(object? other)=>other is LandRegion r && Equals(r);
            public override int GetHashCode()=>key.GetHashCode();
        }

        // Sweep closed water rectangles once. Every band holds its remaining
        // Y intervals. Adjacent dry intervals, even diagonally adjacent ones,
        // can connect. Only a continuous obstacle certifies a separation.
        internal sealed class DryDistricts
        {
            private readonly (int X,int First)[] bands;
            private readonly (int T,int B,int Root)[] cells;
            private readonly int left,right;

            internal DryDistricts(ulong stamp,int left,int top,int right,int bottom,
                ReadOnlySpan<(int L,int T,int R,int B)> sea,
                ReadOnlySpan<(int L,int T,int R,int B)> inland)
            {
                this.left=left;
                this.right=right;
                var events=new List<(int X,int T,int B,int Change)>();
                void Water(int l,int t,int r,int b)
                {
                    l=Math.Max(l,left);t=Math.Max(t,top);
                    r=Math.Min(r,right);b=Math.Min(b,bottom);
                    if(l>r || t>b)return;
                    int id=checked(events.Count+1);
                    events.Add((l,t,b,id));
                    events.Add((checked(r+1),t,b,-id));
                }
                foreach(var w in sea)Water(w.L,w.T,w.R,w.B);
                foreach(var w in inland)Water(w.L,w.T,w.R,w.B);
                events.Sort();
                var active=new SortedSet<(int T,int B,int Id)>();
                var slabs=new List<(int X,int First)>();
                var runs=new List<(int T,int B,int Root)>();
                int Root(int row)
                {
                    int p=row;
                    while(runs[p].Root!=p)p=runs[p].Root;
                    while(row!=p)
                    {
                        var r=runs[row];
                        runs[row]=(r.T,r.B,p);
                        row=r.Root;
                    }
                    return p;
                }
                int previous=0,at=0;
                for(int x=left;x<=right;)
                {
                    while(at<events.Count && events[at].X==x)
                    {
                        var e=events[at++];
                        if(e.Change>0)active.Add((e.T,e.B,e.Change));
                        else active.Remove((e.T,e.B,-e.Change));
                    }
                    int start=runs.Count;
                    slabs.Add((x,start));
                    int y=top;
                    foreach(var w in active)
                    {
                        if(w.T>y)runs.Add((y,w.T-1,runs.Count));
                        y=Math.Max(y,w.B+1);
                    }
                    if(y<=bottom)runs.Add((y,bottom,runs.Count));
                    // Monotone merge covers forks, islands and rejoining arms.
                    int i=previous,j=start;
                    while(i<start && j<runs.Count)
                    {
                        var a=runs[i];var b=runs[j];
                        if(a.T<=b.B+1 && b.T<=a.B+1)
                        {
                            int p=Root(i),q=Root(j);
                            int last=Math.Max(p,q);
                            var r=runs[last];
                            runs[last]=(r.T,r.B,Math.Min(p,q));
                        }
                        if(a.B<=b.B)i++;
                        if(b.B<=a.B)j++;
                    }
                    previous=start;
                    if(at>=events.Count)break;
                    x=events[at].X;
                }
                for(int i=0;i<runs.Count;i++)Root(i);
                // Canonical IDs use the first dry coordinate, not run numbers.
                var labels=new LandRegion[runs.Count];
                for(int i=0;i<slabs.Count;i++)
                {
                    int end=i+1<slabs.Count ? slabs[i+1].First : runs.Count;
                    for(int j=slabs[i].First;j<end;j++)
                        if(runs[j].Root==j)labels[j]=new LandRegion(stamp,slabs[i].X,runs[j].T);
                }
                bands=slabs.ToArray();
                cells=runs.ToArray();
                regions=labels;
            }

            private readonly LandRegion[] regions;
            internal bool Find(int x,int y,out LandRegion region)
            {
                region=default;
                if(x<left || x>right)return false;
                int low=0,high=bands.Length;
                while(low+1<high)
                {
                    int mid=(low+high)>>1;
                    if(x<bands[mid].X)high=mid;else low=mid;
                }
                int first=bands[low].First,end=high<bands.Length ? bands[high].First : cells.Length;
                while(first<end)
                {
                    int mid=(first+end)>>1;
                    ref readonly var span=ref cells[mid];
                    if(y<span.T)end=mid;
                    else if(y>span.B)first=mid+1;
                    else
                    {
                        region=regions[span.Root];
                        return true;
                    }
                }
                return false;
            }
        }

        private DryDistricts? districts;
        private DryDistricts DryLand=>Volatile.Read(ref Survey.districts) ??
            PublishGeometry(ref Survey.districts,Survey.CompileDistricts());

        private DryDistricts CompileDistricts()
        {
            // Use physical water, not the broad search boxes, which can
            // include dry shoulders. Unknown or partially wet cells stay
            // connected here and are checked by the exact body sweep later.
            const int step=ReliefPitch;
            var grid=ReliefSurface;
            int columns=(grid.Right-grid.Left)/step,rows=(grid.Bottom-grid.Top)/step;
            var wet=new BitArray(checked(columns*rows));
            foreach(var w in TidalWalls)
            {
                int first=Math.Max(0,(w.L-grid.Left+step-1)/step);
                int last=Math.Min(columns,(w.R-grid.Left)/step);
                int north=Math.Max(0,(w.T-grid.Top+step-1)/step);
                int south=Math.Min(rows,(w.B-grid.Top)/step);
                for(int i=first;i<last;i++)
                for(int j=north;j<south;j++)
                    if(grid.Height(i,j)<RidgeCoast.Water && grid.Height(i+1,j)<RidgeCoast.Water &&
                        grid.Height(i,j+1)<RidgeCoast.Water && grid.Height(i+1,j+1)<RidgeCoast.Water)
                        wet[i*rows+j]=true;
            }
            // The permanent switchbacks and the stubs of a breached span
            // remain possible walkways. The opening itself is a directed edge.
            foreach(var s in Survey.TidalSpans)
            {
                int slot=Survey.DeckSection(s);
                int last=Math.Min(columns-1,(s.Right-grid.Left)/step);
                int south=Math.Min(rows-1,(s.Bottom-grid.Top)/step);
                for(int i=Math.Max(0,(s.Left-grid.Left-1)/step);i<=last;i++)
                for(int j=Math.Max(0,(s.Top-grid.Top-1)/step);j<=south;j++)
                {
                    int left=grid.Left+i*step;
                    if(slot>=0 && left>=SpanX(slot)-GapHalf(slot) && left+step<=SpanX(slot)+GapHalf(slot)) continue;
                    wet[i*rows+j]=false;
                }
            }
            var cut=new List<(int,int,int,int)>();
            if(SouthOutletHalf>0)
                cut.Add((OriginX-SouthOutletHalf,MainY-DrainageStart,OriginX+SouthOutletHalf,Bottom));
            for(int i=0;i<columns;i++)
            {
                int x=grid.Left+i*step;
                for(int j=0;j<rows;)
                {
                    if(!wet[i*rows+j]){j++;continue;}
                    int top=grid.Top+j*step;
                    while(j<rows && wet[i*rows+j])j++;
                    cut.Add((x,top,x+step,grid.Top+j*step));
                }
            }
            return new DryDistricts(SurveyStamp,OriginX-Margin,Top,OriginX+Margin,Bottom,Coast.WaterBoxes,cut.ToArray());
        }

        internal bool TryRegion(int x,int y,out LandRegion region)
        {
            region=default;
            return SurveyStamp!=0 && Contains(x,y) && !Coast.Wet(x,y) && !RiverWet(x,y) && DryLand.Find(x,y,out region);
        }

        // A physical footing identifies the port. The traveller's turn
        // point can move with its clearance without renaming that port.
        internal readonly struct CrossingPort
        {
            internal readonly LandRegion Region;
            internal readonly (int X,int Y) Anchor,Turn;
            internal CrossingPort(LandRegion region,(int,int) anchor,int x,double y)=>
                (Region,Anchor,Turn)=(region,anchor,(x,(int)Math.Round(y)));
        }

        internal readonly struct CrossingLeg
        {
            private readonly BridgePortals owner;
            internal readonly int Span,HalfWidth;
            internal readonly CrossingPort From,To;
            internal bool Turns=>HalfWidth>=owner.Radius;
            // Span is the current report's address only. Equal footings
            // on reinstatement or in another row retain their identity.
            internal (ulong Survey,(int X,int Y) West,(int X,int Y) East) Feature =>
                From.Anchor.CompareTo(To.Anchor)<=0 ? (owner.Stamp,From.Anchor,To.Anchor) :
                    (owner.Stamp,To.Anchor,From.Anchor);
            internal CrossingLeg(BridgePortals owner,int span,int halfWidth,CrossingPort from,CrossingPort to) =>
                (this.owner,Span,HalfWidth,From,To)=(owner,span,halfWidth,from,to);

            // Turn and directed body sweep on this viewer's current walls.
            // A narrow run may need a known heading and its own aligned
            // entry. The ordinary convoy planner handles those separately.
            internal LandPassage Check(RidgeMap map,Hull kind)
            {
                if(!RidgeConvoy.LandMobile(kind) || owner==null ||
                    map.ConvoyWalls(kind).Portals!=owner) return LandPassage.Invalid;
                return map.CheckLandPassage(kind,From.Turn.X,From.Turn.Y,To.Turn.X,To.Turn.Y);
            }
        }

        internal sealed partial class BridgePortals
        {
            internal readonly ulong Stamp;
            private readonly CrossingLeg[] directed;
            private readonly int turning;
            private readonly int[] narrowRows;

            // Dense directed addresses belong only to this immutable
            // clearance report. Closed and unrevealed decks have no rows.
            internal int NarrowDirections=>checked(narrowRows.Length*2);
            internal ref readonly CrossingLeg NarrowDirection(int index)
            {
                if((uint)index>=(uint)NarrowDirections) throw new ArgumentOutOfRangeException(nameof(index));
                int row=narrowRows[index/2];
                return ref directed[(index&1)==0 ? row : row+directed.Length/2];
            }
            internal bool Through=>turning>0;
            internal bool Alternative=>turning>1;

            // Opposite addresses in report order are paired for convoy
            // fallback. A direction is not a district. Both footings can
            // lie on the same land by a circuit around a headland.
            internal ReadOnlySpan<CrossingLeg> Forward=>directed.AsSpan(0,directed.Length/2);
            internal ReadOnlySpan<CrossingLeg> Reverse=>directed.AsSpan(directed.Length/2);

            private readonly CrossingLeg[] outgoing,incoming;
            private readonly Dictionary<LandRegion,(int Start,int Count,int Group)> ranges=new();
            private readonly bool complete;

            // Pack each directed aperture by dry origin. Store its reverse
            // at the same offset by destination. The groups are only a
            // superset of reachability. Actual turns, swept clearance and
            // private obstacles are tested on the travelling seat's layer.
            private bool IndexDirections()
            {
                if(Stamp==0)return false;
                int half=directed.Length/2;
                bool known=true;
                var order=new List<LandRegion>();
                var offsets=new Dictionary<LandRegion,int>();
                foreach(var leg in directed)
                {
                    var region=leg.From.Region;
                    if(!region.Valid){known=false;continue;}
                    if(!offsets.TryGetValue(region,out int n))order.Add(region);
                    offsets[region]=n+1;
                }
                int first=0;
                foreach(var region in order)
                {
                    int count=offsets[region];
                    ranges.Add(region,(first,count,0));
                    offsets[region]=first;
                    first+=count;
                }
                for(int i=0;i<directed.Length;i++)
                {
                    var region=directed[i].From.Region;
                    if(!region.Valid)continue;
                    int at=offsets[region]++;
                    outgoing[at]=directed[i];
                    incoming[at]=directed[i<half ? i+half : i-half];
                }
                if(!known)return false;
                int group=0;
                var pending=new Stack<LandRegion>();
                foreach(var root in order)
                {
                    if(ranges[root].Group!=0)continue;
                    group++;
                    pending.Push(root);
                    while(pending.Count!=0)
                    {
                        var region=pending.Pop();
                        var r=ranges[region];
                        if(r.Group!=0)continue;
                        ranges[region]=(r.Start,r.Count,group);
                        foreach(var leg in Outgoing(region))
                            if(ranges[leg.To.Region].Group==0)pending.Push(leg.To.Region);
                    }
                }
                return true;
            }

            internal ReadOnlySpan<CrossingLeg> Outgoing(LandRegion region) =>
                ranges.TryGetValue(region,out var r) ? outgoing.AsSpan(r.Start,r.Count) : default;

            internal ReadOnlySpan<CrossingLeg> Incoming(LandRegion region) =>
                ranges.TryGetValue(region,out var r) ? incoming.AsSpan(r.Start,r.Count) : default;

            private bool Separated(LandRegion a,LandRegion b) =>
                complete && a.Valid && b.Valid && !a.Equals(b) &&
                (!ranges.TryGetValue(a,out var from) || !ranges.TryGetValue(b,out var to) ||
                 from.Group!=to.Group);
        }
    }
}
