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
                Deck=new BridgeBody(map.SpanNearY(id),map.SpanFarY(id));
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
                uint active=(uint)(map.BuiltMask&(OriginalPassages|map.OpenMask));
                int count=0;
                for(uint bits=active;bits!=0;bits&=bits-1) count++;
                Rows=new RiverLane[count];
                for(int i=0;i<count;i++) Rows[i]=new RiverLane(map,RidgeBits.TakeBit(ref active));
            }
        }

        private readonly RiverLayer? lanes;

        // The surveyed approaches are already on the graded seats. A full
        // radius behind the steel can put the turn beyond the dry cut.
        // The wake instead needs the body to clear its two water walls.
        private int PortalX(int id,int sign,int radius) =>
            id==Upstream ? Approach(id,sign<0 ? 0 : 1).X : OriginX+sign*(ThirdHalf+radius+Battlefield.CornerPad);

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
                cos=new BridgeBody(map.SpanNearY(id),map.SpanFarY(id)).Cos;
            }

            // A traveller midway along this approach must keep its own
            // line until the exit. Distant ground can share the same X.
            internal bool Covers(RidgeMap map,double x,double y,int half) =>
                x>WestX && x<EastX && Math.Abs(y-map.SpanYAt(Id,x))*cos<=Width-half;
        }

        internal sealed class BridgePortals
        {
            private readonly RiverLayer source;
            private readonly (int X,int Y)[] corners;
            private readonly StraightPassage[] straight;
            internal readonly int Radius;
            internal readonly uint ThroughMask;
            internal bool Through=>ThroughMask!=0;
            internal ReadOnlySpan<(int X,int Y)> Corners=>corners;
            internal ReadOnlySpan<StraightPassage> Straight=>straight;

            internal BridgePortals(RidgeMap map,int radius)
            {
                source=map.lanes!;
                Radius=radius;
                // Retain broken fixed approaches and the exact forward
                // insertion order, including any coincident endpoints.
                corners=new List<(int,int)>(map.RiverCorners(radius,radius)).ToArray();
                int count=0;
                foreach(var lane in source.Rows)
                {
                    if(lane.Broken) continue;
                    if(lane.Width>=radius) ThroughMask|=1u<<lane.Id;
                    else count++;
                }
                straight=count==0 ? Array.Empty<StraightPassage>() : new StraightPassage[count];
                int n=0;
                foreach(var lane in source.Rows)
                    if(!lane.Broken && lane.Width<radius)
                        straight[n++]=new StraightPassage(map,lane.Id,radius);
            }

            internal bool Matches(RidgeMap? map,int hx,int hy) =>
                hx==Radius && hy==Radius && source==map?.lanes;

            // For a published land layer only. An inland path between
            // banks must cross the river. At sea the dry superset may join
            // them, or both points could be on the same detached island.
            internal bool Disconnected(RidgeMap map,double x,double y,int tx,int ty)
            {
                if(!(x>=OriginX-map.Margin && x<=OriginX+map.Margin && y>=map.Top && y<=map.Bottom)
                    || !map.Contains(tx,ty)) return false;
                var coast=map.Coast;
                if(Radius<1 || x!=Math.Truncate(x) || y!=Math.Truncate(y)) return false;
                return coast.Disconnected((int)x,(int)y,tx,ty) ||
                    !Through && y>map.MainY-DrainageStart && ty>map.MainY-DrainageStart &&
                    coast.RiverDivides((int)x,(int)y,tx,ty);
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

        // Test the old seat report. Only a segment touching a withdrawn
        // surface can lose support. Clip to the gap and the deck normal with
        // the resolved turning envelope. The usual sweep still decides fits
        // for a long chassis in line, or an actor backing out of a warning.
        internal bool AffectedPassage(int lost,int wall,double x,double y,double tx,double ty)
        {
            uint pending=(uint)lost&((1u<<SpanCount)-1);
            while(pending!=0)
            {
                int i=RidgeBits.TakeBit(ref pending);
                int half=GapHalf(i)+wall;
                double dx=x-SpanX(i);
                double a=0,b=1;
                if(!WaterClip(dx,tx-x,-half,half,ref a,ref b)) continue;
                var deck=new BridgeBody(SpanNearY(i),SpanFarY(i));
                double lateral=(y-deck.Centre)*deck.Cos-dx*deck.Sin;
                double width=LaneClearance(i)+wall*(deck.Cos+Math.Abs(deck.Sin));
                if(WaterClip(lateral,(ty-y)*deck.Cos-(tx-x)*deck.Sin,-width,width,ref a,ref b)) return true;
            }
            return false;
        }

        private bool BeyondRiver(double x,double tx,double extent) =>
            x<OriginX-ThirdHalf-extent && tx<OriginX-ThirdHalf-extent ||
            x>OriginX+ThirdHalf+extent && tx>OriginX+ThirdHalf+extent;

        // A dry patch beneath the missing road is not an escape ramp.
        // The centre section is withdrawn on this report only. Elsewhere
        // the tidal sweep tests water against the actual surviving spans.
        private bool UpstreamGap(double x,double y,double tx,double ty,double ex,double ey)
        {
            if(Open(Upstream)) return false;
            var deck=UpstreamDeck;
            double width=deck.HalfWidth+ey;
            if(Math.Min(y,ty)>deck.Y+width || Math.Max(y,ty)<deck.Y-width) return false;
            double half=GapHalf(Upstream)+ex,a=0,b=1;
            return WaterClip(x-SpanX(Upstream),tx-x,-half,half,ref a,ref b) &&
                WaterClip(y-deck.Y,ty-y,-width,width,ref a,ref b);
        }

        // Certify only rectangles wholly outside the river and separated
        // from every closed wall, including the half-millimetre margin.
        // Both the rectangle and wall limits are integral millimetres.
        internal bool OpenTravel(Hull kind,int l,int t,int r,int b)
        {
            var walls=ConvoyWalls(kind);
            if(walls.Index==null || FreePlacement && !BeyondRiver(l,r,walls.HalfX)) return false;
            // A successful proof bypasses per-leg clearance. Cover every
            // point in the box, including sub-mm movement rounding.
            double x=(l+(double)r)*.5,y=(t+(double)b)*.5;
            int hx=walls.HalfX+((r-l)>>1)+1,hy=walls.HalfY+((b-t)>>1)+1;
            // A square box certifies every diagonal, even when a normal
            // equal-radius travel test would use a round stem clearance.
            if(!Coast.CutsClear(x,y,x,y,hx,hy) ||
                !GroundBox(x,y,hx,hy,walls.Grade)) return false;
            var rows=new Battlefield.WallIndex.Rows(walls.Index,l,t,r,b);
            for(int i=rows.Next();i<walls.Boxes.Length;i=rows.Next())
            {
                var w=walls.Boxes[i];
                if(l<=w.R && r>=w.L && t<=w.B && b>=w.T) return false;
            }
            return true;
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
            if(UpstreamGap(x,y,tx,ty,ex,ey)) return false;
            if(lanes==null || BeyondRiver(x,tx,ex)) return true;
            double a=0,b=1,dx=tx-x,dy=ty-y;
            if(!WaterClip(x-OriginX,dx,-ThirdHalf-ex,ThirdHalf+ex,ref a,ref b) ||
                !WaterClip(y,dy,MainY-DrainageStart-ey,Bottom+ey,ref a,ref b)) return true;
            double x0=x-OriginX+dx*a,x1=x-OriginX+dx*b;
            double y0=y+dy*a,y1=y+dy*b;
            foreach(var lane in lanes.Rows)
            {
                // The surveyed upstream crossing never cuts an additional
                // opening in the southern wake, even for a large hull.
                if(lane.Id==Upstream) continue;
                if(lane.Broken && Math.Min(x0,x1)<=BreakHalf+ex && Math.Max(x0,x1)>=-BreakHalf-ex)
                    continue;
                var deck=lane.Deck;
                double allowance=lane.Width-(turning ? halfX :
                    Math.Abs(s*deck.Cos-c*deck.Sin)*halfX+Math.Abs(c*deck.Cos+s*deck.Sin)*halfY);
                if(allowance>=0 &&
                    Math.Abs((y0-deck.Centre)*deck.Cos-x0*deck.Sin)<=allowance+.00001 &&
                    Math.Abs((y1-deck.Centre)*deck.Cos-x1*deck.Sin)<=allowance+.00001) return true;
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

        // Resolve a collapse against the same rounded centre and oblique
        // lane boundaries used for travel. The abutments remain on dry land.
        internal bool OnFailedSection(int i,int x,int y)
        {
            if(Math.Abs((long)x-SpanX(i))>GapHalf(i)) return false;
            if(i==Upstream || !FreePlacement) return Math.Abs((long)y-SpanY(i))<=LaneClearance(i);
            var deck=new BridgeBody(SpanNearY(i),SpanFarY(i));
            return Math.Abs((y-deck.Centre)*deck.Cos-(x-OriginX)*deck.Sin)<=LaneClearance(i)+.00001;
        }
    }
}
