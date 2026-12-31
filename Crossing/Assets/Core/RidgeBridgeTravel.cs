#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // An immutable map layer owns only its disclosed traffic surfaces.
        // Closing a fixed bridge leaves a short approach on either bank.
        private readonly struct RiverLane
        {
            internal readonly BridgeBody Deck;
            internal readonly int Id,Width;
            internal readonly bool Broken;
            internal RiverLane(RidgeMap map,int id)
            {
                Id=id;
                Deck=map.DeckBody(id);
                Width=map.LaneClearance(id);
                Broken=!map.Open(id);
            }
        }

        // This layer knows only the reported deck anchors, rating and state.
        // Terrain and occupant changes do not move the entrances. Tests of
        // obstacles, traffic and actual alignment still belong to the caller.
        private sealed class RiverLayer
        {
            internal readonly RiverLane[] Rows;
            // One turning clearance per hull plus pedestrian clearance.
            // Equal widths share a row.
            internal readonly BridgePortals?[] Profiles=new BridgePortals?[ClearanceSlots+1];

            internal RiverLayer(RidgeMap map)
            {
                Rows=new RiverLane[map.BuiltMask.Count];
                int row=0;
                foreach(int id in map.BuiltMask) Rows[row++]=new RiverLane(map,id);
            }
        }

        private readonly RiverLayer? lanes;

        // Project the body behind the actual surveyed landing. Y follows
        // the same deck axis, even on a sharply oblique span.
        private int PortalX(int id,int sign,int radius)
        {
            var axis=DeckBody(id);
            int clearance=(int)Math.Ceiling((radius+Battlefield.CornerPad)*axis.Cos);
            return sign<0 ? Spans[id].X-clearance : Spans[id].TX+clearance;
        }

        // Do not round a sloping entrance before adding the offset of an
        // actor already on the deck. Reversing a journey swaps these ends.
        internal readonly struct StraightPassage
        {
            internal readonly int Id,Width,WestX,EastX;
            internal readonly double West,East;
            private readonly double cos;
            internal StraightPassage(RidgeMap map,int id,int radius)
            {
                Id=id;
                Width=map.LaneClearance(id);
                WestX=map.PortalX(id,-1,radius);
                EastX=map.PortalX(id,1,radius);
                West=map.SpanYAt(id,WestX);
                East=map.SpanYAt(id,EastX);
                cos=map.DeckBody(id).Cos;
            }

            // A traveller midway along this approach must keep its own
            // line until the exit. Distant ground can share the same X.
            internal bool Covers(RidgeMap map,double x,double y,int half) =>
                x>WestX && x<EastX && Math.Abs(y-map.SpanYAt(Id,x))*cos<=Width-half;
        }

        internal sealed partial class BridgePortals
        {
            private readonly RiverLayer source;
            private readonly (int X,int Y)[] corners;
            private readonly StraightPassage[] straight;
            internal readonly int Radius;
            internal ReadOnlySpan<(int X,int Y)> Corners=>corners;
            internal ReadOnlySpan<StraightPassage> Straight=>straight;

            internal BridgePortals(RidgeMap map,int radius)
            {
                source=map.lanes!;
                Radius=radius;
                // Retain broken fixed approaches and the exact forward
                // insertion order, including any coincident endpoints.
                corners=new List<(int,int)>(map.RiverCorners(radius,radius)).ToArray();
                Stamp=map.SurveyStamp;
                int count=0;
                foreach(var lane in source.Rows)
                {
                    if(lane.Broken) continue;
                    count++;
                    if(lane.Width>=radius) turning++;
                }
                directed=count==0 ? Array.Empty<CrossingLeg>() : new CrossingLeg[checked(count*2)];
                straight=count==turning ? Array.Empty<StraightPassage>() : new StraightPassage[count-turning];
                narrowRows=straight.Length==0 ? Array.Empty<int>() : new int[straight.Length];
                int n=0,slot=0;
                foreach(var lane in source.Rows)
                {
                    if(lane.Broken) continue;
                    int id=lane.Id;
                    var run=new StraightPassage(map,id,radius);
                    if(lane.Width<radius)
                    {
                        narrowRows[n]=slot;
                        straight[n++]=run;
                    }
                    var a=map.BridgeAnchor(id,0);
                    var b=map.BridgeAnchor(id,1);
                    map.TryRegion(a.X,a.Y,out var origin);
                    map.TryRegion(b.X,b.Y,out var destination);
                    var left=new CrossingPort(origin,a,run.WestX,run.West);
                    var right=new CrossingPort(destination,b,run.EastX,run.East);
                    directed[slot]=new CrossingLeg(this,id,lane.Width,left,right);
                    directed[count+slot]=new CrossingLeg(this,id,lane.Width,right,left);
                    slot++;
                }
                outgoing=directed.Length==0 ? Array.Empty<CrossingLeg>() : new CrossingLeg[directed.Length];
                incoming=directed.Length==0 ? Array.Empty<CrossingLeg>() : new CrossingLeg[directed.Length];
                complete=IndexDirections();
                // Stable ties across differently sequenced reports. Keep the
                // ordinary corner insertion order untouched.
                if(n>1) Array.Sort(narrowRows,straight,Comparer<int>.Create((a,b)=>
                    directed[a].Feature.CompareTo(directed[b].Feature)));
            }

            internal bool Matches(RidgeMap? map,int hx,int hy) =>
                hx==Radius && hy==Radius && source==map?.lanes;

            // Reject a trip only with a separating obstacle on the
            // current report. Even losing every deck can leave a dry
            // detour upstream. Uncertain points need a real route check.
            internal bool Disconnected(RidgeMap map,double x,double y,int tx,int ty)
            {
                if(!(x>=OriginX-map.Margin && x<=OriginX+map.Margin && y>=map.Top && y<=map.Bottom)
                    || !map.Contains(tx,ty)) return false;
                if(Radius<1 || source!=map.lanes || Stamp!=map.SurveyStamp ||
                    x!=Math.Truncate(x) || y!=Math.Truncate(y)) return false;
                if(map.Coast.Disconnected((int)x,(int)y,tx,ty)) return true;
                return map.TryRegion((int)x,(int)y,out var a) &&
                    map.TryRegion(tx,ty,out var b) && Separated(a,b);
            }
        }

        private BridgePortals? CompilePortals(int radius)
        {
            if(lanes==null) return null;
            BridgePortals? created=null;
            foreach(ref var slot in lanes.Profiles.AsSpan())
            {
                var row=System.Threading.Volatile.Read(ref slot) ??
                    PublishGeometry(ref slot,created??=new BridgePortals(this,radius));
                if(row.Radius==radius) return row;
            }
            throw new InvalidOperationException("More bridge profiles than installed clearances.");
        }

        // Clip the swept centre line to the water interval, then test it
        // against one continuous corridor. Two neighbouring or crossing
        // projections must never combine to form a wider road.
        private static bool WaterClip(double p,double d,double low,double high,ref double a,ref double b)
        {
            if (d==0) return p>=low && p<=high;
            double t=(low-p)/d,u=(high-p)/d;
            a=Math.Max(a,Math.Min(t,u)); b=Math.Min(b,Math.Max(t,u));
            return a<=b;
        }

        // The rounded steel sections have perpendicular end plates. Project
        // both travel and clearance onto the real axes before intersecting
        // the open interval. A world-X slice removes intact oblique rails.
        private bool HitsGap(int i,double x,double y,double tx,double ty,double ex,double ey)
        {
            var deck=DeckBody(i);
            double c=deck.Cos,s=deck.Sin;
            double u=x-deck.CentreX,v=y-deck.Centre;
            double longitudinal=u*c+v*s, lateral=v*c-u*s;
            double radius=c*ex+Math.Abs(s)*ey;
            double transverse=LaneClearance(i)+c*ey+Math.Abs(s)*ex;
            // The same integral end plate is reached by a division here and
            // a dot product above. Bound roundoff at world scale well below
            // one mm so a tangent to the failed plate is blocked consistently.
            const double edgeRoundoff=1e-7;
            double lo=(SpanX(i)-GapHalf(i)-deck.CentreX)/c-radius-edgeRoundoff;
            double hi=(SpanX(i)+GapHalf(i)-deck.CentreX)/c+radius+edgeRoundoff;
            double a=0,b=1;
            return WaterClip(longitudinal,(tx-x)*c+(ty-y)*s,lo,hi,ref a,ref b) &&
                WaterClip(lateral,(ty-y)*c-(tx-x)*s,-transverse,transverse,ref a,ref b);
        }

        private bool HitsAnyGap(PassageSet pending,double x,double y,double tx,double ty,double ex,double ey)
        {
            foreach(int id in pending)
                if(HitsGap(id,x,y,tx,ty,ex,ey)) return true;
            return false;
        }

        internal bool AffectedPassage(PassageSet lost,int wall,double x,double y,double tx,double ty) =>
            HitsAnyGap(lost.Intersect(BuiltMask),x,y,tx,ty,wall,wall);

        private bool BrokenGap(double x,double y,double tx,double ty,double ex,double ey) =>
            HitsAnyGap(BuiltMask.Except(OpenMask),x,y,tx,ty,ex,ey);

        // Certify only rectangles wholly outside the river and separated
        // from every closed wall, including the half-millimetre margin.
        // Both the rectangle and wall limits are integral millimetres.
        internal bool OpenTravel(Hull kind,int l,int t,int r,int b)
        {
            var walls=ConvoyWalls(kind);
            if(walls.Index==null) return false;
            // A successful proof bypasses per-leg clearance. Cover every
            // point in the box, including sub-mm movement rounding.
            double x=(l+(double)r)*.5,y=(t+(double)b)*.5;
            int hx=walls.HalfX+((r-l)>>1)+1,hy=walls.HalfY+((b-t)>>1)+1;
            // A square box certifies every diagonal, even when a normal
            // equal-radius travel test would use a round stem clearance.
            if(CrossesWake(x,y,x,y,hx,hy) || BrokenGap(x,y,x,y,hx,hy) ||
                !Coast.CutsClear(x,y,x,y,hx,hy) || TouchesTreadSide(x,y,hx,hy) ||
                !GroundBox(x,y,hx,hy,walls.Grade)) return false;
            var rows=new Battlefield.WallIndex.Rows(walls.Index,l,t,r,b);
            for(int i=rows.Next();i<walls.Boxes.Length;i=rows.Next())
            {
                var w=walls.Boxes[i];
                if(l<=w.R && r>=w.L && t<=w.B && b>=w.T) return false;
            }
            return true;
        }

        // A stationary support box cannot certify a change of tread.
        // Leave these strides to the normal directed ground sweep.
        private bool TouchesTreadSide(double x,double y,int hx,int hy)
        {
            foreach(ref readonly var deck in TidalSpans)
            {
                if(x-hx>deck.Right || x+hx<deck.Left || y-hy>deck.Bottom || y+hy<deck.Top) continue;
                double lateralX=-deck.Sin*deck.HalfWidth,lateralY=deck.Cos*deck.HalfWidth;
                for(int side=-1;side<=1;side+=2)
                {
                    double enter=0,leave=1;
                    if(Battlefield.Clip(deck.X+side*lateralX,deck.TX-deck.X,x-hx,x+hx,ref enter,ref leave) &&
                       Battlefield.Clip(deck.Y+side*lateralY,deck.TY-deck.Y,y-hy,y+hy,ref enter,ref leave))
                        return true;
                }
            }
            return false;
        }

        // Test the physical estuary before granting any deck support.
        // Used by the public service flood before crossings are seated.
        internal bool CrossesWake(double x,double y,double tx,double ty,double halfX,double halfY)
        {
            int reach=SouthOutletHalf;
            if(reach<=0)return false;
            double enter=0,leave=1;
            return WaterClip(x-OriginX,tx-x,-reach-halfX,reach+halfX,ref enter,ref leave) &&
                WaterClip(y,ty-y,MainY-DrainageStart-halfY,Bottom+halfY,ref enter,ref leave);
        }

        public bool RiverClear(double x,double y,double tx,double ty,int halfX=0,int halfY=0,int heading=-1)
        {
            if(halfX<0 || halfY<0 || heading< -1 || heading>=RidgeHeading.Turn) return false;
            bool turning=heading<0 && halfX==halfY;
            double c=1,s=0;
            if(heading>0)
            {
                ref readonly var axis=ref RidgeHeading.At(heading);
                c=axis.Cos;
                s=axis.Sin;
            }
            double ex=Math.Abs(c)*halfX+Math.Abs(s)*halfY;
            double ey=Math.Abs(c)*halfY+Math.Abs(s)*halfX;
            if(BrokenGap(x,y,tx,ty,ex,ey)) return false;
            if(!CrossesWake(x,y,tx,ty,ex,ey)) return true;
            if(lanes==null) return false;
            double a=0,b=1,dx=tx-x,dy=ty-y;
            if(!WaterClip(x-OriginX,dx,-SouthOutletHalf-ex,SouthOutletHalf+ex,ref a,ref b) ||
                !WaterClip(y,dy,MainY-DrainageStart-ey,Bottom+ey,ref a,ref b)) return true;
            double x0=x+dx*a,x1=x+dx*b;
            double y0=y+dy*a,y1=y+dy*b;
            foreach(var lane in lanes.Rows)
            {
                var deck=lane.Deck;
                double extent=turning ? halfX :
                    Math.Abs(c*deck.Cos+s*deck.Sin)*halfX+Math.Abs(c*deck.Sin-s*deck.Cos)*halfY;
                double reach=deck.Half-extent+.00001;
                if(Math.Abs((x0-deck.CentreX)*deck.Cos+(y0-deck.Centre)*deck.Sin)>reach ||
                   Math.Abs((x1-deck.CentreX)*deck.Cos+(y1-deck.Centre)*deck.Sin)>reach) continue;
                double allowance=lane.Width-(turning ? halfX :
                    Math.Abs(s*deck.Cos-c*deck.Sin)*halfX+Math.Abs(c*deck.Cos+s*deck.Sin)*halfY);
                if(allowance>=0 &&
                    Math.Abs((y0-deck.Centre)*deck.Cos-(x0-deck.CentreX)*deck.Sin)<=allowance+.00001 &&
                    Math.Abs((y1-deck.Centre)*deck.Cos-(x1-deck.CentreX)*deck.Sin)<=allowance+.00001) return true;
            }
            return false;
        }

        public IEnumerable<(int X,int Y)> RiverCorners(int halfX=0,int halfY=0)
        {
            if(lanes==null) yield break;
            foreach(var lane in lanes.Rows)
            {
                int i=lane.Id;
                var deck=lane.Deck;
                double allowance=lane.Width-(halfX==halfY ? halfX :
                    Math.Abs(deck.Sin)*halfX+deck.Cos*halfY);
                if(allowance<0) continue;
                int shift=(int)Math.Floor(allowance/deck.Cos)-Battlefield.CornerPad;
                for(int sign=-1;sign<=1;sign+=2)
                {
                    int x=PortalX(i,sign,halfX);
                    int centre=(int)Math.Round(SpanYAt(i,x));
                    yield return (x,centre);
                    if(shift<=0) continue;
                    yield return (x,centre-shift);
                    yield return (x,centre+shift);
                }
            }
        }

        internal bool OnFailedSection(int i,int x,int y) => HitsGap(i,x,y,x,y,0,0);
    }
}
