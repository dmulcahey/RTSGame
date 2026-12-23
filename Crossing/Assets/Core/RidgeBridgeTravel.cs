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

        private readonly RiverLane[] lanes=Array.Empty<RiverLane>();
        private RiverLane[] TravelLanes()
        {
            uint active=(uint)(BuiltMask&(OriginalPassages|OpenMask));
            int count=0;
            for(uint bits=active;bits!=0;bits&=bits-1) count++;
            var result=new RiverLane[count];
            for(int i=0;i<count;i++) result[i]=new RiverLane(this,RidgeBits.TakeBit(ref active));
            return result;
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
            if (Math.Min(x,tx)>OriginX+ThirdHalf+wall || Math.Max(x,tx)<OriginX-ThirdHalf-wall) return false;
            for(int i=0;i<SpanCount;i++)
            {
                if((lost&(1<<i))==0) continue;
                int half=GapHalf(i)+wall;
                double a=0,b=1;
                if(!WaterClip(x-OriginX,tx-x,-half,half,ref a,ref b)) continue;
                var deck=new BridgeBody(SpanNearY(i),SpanFarY(i));
                double lateral=(y-deck.Centre)*deck.Cos-(x-OriginX)*deck.Sin;
                double width=LaneClearance(i)+wall*(deck.Cos+Math.Abs(deck.Sin));
                if(WaterClip(lateral,(ty-y)*deck.Cos-(tx-x)*deck.Sin,-width,width,ref a,ref b)) return true;
            }
            return false;
        }

        private bool BeyondRiver(double x,double tx,double extent) =>
            x<OriginX-ThirdHalf-extent && tx<OriginX-ThirdHalf-extent ||
            x>OriginX+ThirdHalf+extent && tx>OriginX+ThirdHalf+extent;

        // Certify only rectangles wholly outside the river and separated
        // from every closed wall, including the half-millimetre margin.
        // Both the rectangle and wall limits are integral millimetres.
        internal bool OpenTravel(Hull kind,int l,int t,int r,int b)
        {
            var walls=ConvoyWalls(kind);
            if(walls.Index==null || FreeSpans && !BeyondRiver(l,r,walls.HalfX)) return false;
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
            if(!FreeSpans) return true;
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
            if(BeyondRiver(x,tx,ex)) return true;
            double a=0,b=1,dx=tx-x,dy=ty-y;
            if(!WaterClip(x-OriginX,dx,-ThirdHalf-ex,ThirdHalf+ex,ref a,ref b) ||
                !WaterClip(y,dy,ShelfTop-ey,Bottom+ey,ref a,ref b)) return true;
            double x0=x-OriginX+dx*a,x1=x-OriginX+dx*b;
            double y0=y+dy*a,y1=y+dy*b;
            foreach(var lane in lanes)
            {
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
            if(!FreeSpans) yield break;
            const int margin=8; // same offset as Battlefield's other graph corners
            foreach(var lane in lanes)
            {
                int i=lane.Id;
                var deck=lane.Deck;
                double allowance=lane.Width-(halfX==halfY ? halfX :
                    Math.Abs(deck.Sin)*halfX+deck.Cos*halfY);
                if(allowance<0) continue;
                int shift=(int)Math.Floor(allowance/deck.Cos)-margin;
                for(int sign=-1;sign<=1;sign+=2)
                {
                    int x=OriginX+sign*(ThirdHalf+halfX+margin);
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
            if(Math.Abs((long)x-OriginX)>GapHalf(i)) return false;
            if(!FreeSpans) return Math.Abs((long)y-SpanY(i))<=LaneClearance(i);
            var deck=new BridgeBody(SpanNearY(i),SpanFarY(i));
            return Math.Abs((y-deck.Centre)*deck.Cos-(x-OriginX)*deck.Sin)<=LaneClearance(i)+.00001;
        }
    }
}
