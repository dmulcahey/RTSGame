#nullable enable
using System;
using System.Threading;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // ValleyWorks has a 7.2 m traffic lane plus two steel service edges.
        // Include the pipework in the same envelope formerly used by PermitCut.
        public const int BridgeHalfWidth = 5750;
        private const int LandingEnd = Bank + Clearance;

        // The fixed 25 m assembly reaches the two dry shoulders of the
        // level wake. Upstream, the surveyed river changes position and
        // grade. A pair of latitudes on the old centreline cannot describe
        // a crossing there. Stop before the first surveyed drainage row.
        private (int Min,int Max) BankLimits => FreePlacement
            ? (Math.Max(SouthY-OldNorth,MainY-DrainageStart+1),Bottom)
            : (MainY-NorthReach,MainY+SouthReach);
        private (int Min,int Max)[]? shores;
        // Readers share the cached shore limits without exposing the backing array.
        public Rows<(int Min,int Max)> BridgeShores => new Rows<(int,int)>(
            Volatile.Read(ref shores) ?? PublishGeometry(ref shores,new[] { BankLimits }));

        public static bool DecksOverlap(int a,int b) =>
            Math.Abs((long)a-b) < BridgeHalfWidth*2;

        // Buildings supply physical half-extents. The far end of the landing
        // needs a clear approach for a ground unit, also after a collapse.
        private static bool MeetsLanding(int centre,int x,int y,int halfX,int halfY) =>
            Math.Abs((long)x-OriginX)<=LandingEnd+(long)halfX+Clearance &&
            Math.Abs((long)y-centre)<=BridgeHalfWidth+(long)halfY+Clearance;

        public bool BridgeOverlap(int x,int y,int halfX,int halfY)
        {
            if(FreePlacement) return BridgeOverlap(new RidgeSite(-1,0,Hull.Depot,x,y,halfX,halfY));
            foreach(ref readonly var span in TidalSpans)
                if(span.Contains(x,y,halfX,halfY)) return true;
            for (int i=0;i<SpanCount;i++)
                if (i!=Upstream && (BuiltMask & (1<<i))!=0 && MeetsLanding(SpanY(i),x,y,halfX,halfY))
                    return true;
            return false;
        }

        // A decoder may receive a proposal before the seat's dynamic obstacles.
        // Test its public geometry only. Committed pairs are checked together
        // by WithWorks. Proposed work and occupation are not part of the roll.
        public bool BridgeCoordinate(int span,int y)
        {
            if ((uint)span>=SpanCount) return false;
            if (FreePlacement) return BridgeCoordinate(span,y,y);
            return span<2 ? y==SpanY(span) : CanBridge(span,y);
        }

        // Sorted, disjoint centre intervals. Only compute them once for this
        // immutable map. A client receives a copy, never the authoritative array.
        private (int Min,int Max)[]? bridgeRuns;
        private (int Min,int Max)[] FreeRuns => Volatile.Read(ref bridgeRuns) ?? PublishGeometry(ref bridgeRuns,ClearBridgeRuns());
        public (int Min,int Max)[] BridgeRanges(int span)
        {
            if (!HasBridgeSite(span))
                return Array.Empty<(int,int)>();
            if (!FreePlacement) return new[] { BridgeBand(span) };
            if ((BuiltMask & (1<<span))!=0) return new[] { (SpanY(span),SpanY(span)) };
            return FreeRuns.AsSpan().ToArray();
        }

        private (int Min,int Max)[] ClearBridgeRuns()
        {
            var runs=new List<(int Min,int Max)>();
            foreach (var bank in BridgeShores)
                if (bank.Max-bank.Min >= 2*BridgeHalfWidth)
                    runs.Add((bank.Min+BridgeHalfWidth,bank.Max-BridgeHalfWidth));

            // All extents are inclusive. Keep a one-millimetre remainder
            // if that is the only place where the full deck still fits.
            void Exclude(int low,int high)
            {
                for (int i=runs.Count-1;i>=0;i--)
                {
                    var r=runs[i];
                    if (low>r.Max || high<r.Min) continue;
                    runs.RemoveAt(i);
                    if (high<r.Max) runs.Insert(i,(high+1,r.Max));
                    if (low>r.Min) runs.Insert(i,(r.Min,low-1));
                }
            }
            for (int i=0;i<SpanCount;i++)
            {
                if ((BuiltMask & (1<<i))==0) continue;
                var other=new BridgeBody(SpanNearY(i),SpanFarY(i));
                int low=(int)Math.Floor(other.Centre-other.ExtentY-BridgeHalfWidth+.00001)+1;
                int high=(int)Math.Ceiling(other.Centre+other.ExtentY+BridgeHalfWidth-.00001)-1;
                Exclude(low,high);
            }
            // Suggestions for straight spans only. Trim actual solids
            // in the shore strip and keep the exact flush boundaries.
            void Wall((int L,int T,int R,int B) box)
            {
                if(box.L<OriginX+Bank && box.R>OriginX-Bank)
                    Exclude(box.T-BridgeHalfWidth+1,box.B+BridgeHalfWidth-1);
            }
            void Lot(RidgeSite site)
            {
                int left=OriginX-Bank,right=OriginX+Bank;
                int top=site.Y-site.HalfY,bottom=site.Y+site.HalfY;
                if(!site.OverlapsBox(left,top,right,bottom)) return;
                // The clipped portion of an oriented lot is convex. Find
                // its actual first and last occupied millimetres on shore.
                int a=top,b=bottom;
                while(b-a>1)
                {
                    int m=a+(b-a)/2;
                    if(site.OverlapsBox(left,top,right,m)) b=m;
                    else a=m;
                }
                int start=b-BridgeHalfWidth;
                a=top; b=bottom;
                while(b-a>1)
                {
                    int m=a+(b-a)/2;
                    if(site.OverlapsBox(left,m,right,bottom)) a=m;
                    else b=m;
                }
                Exclude(start,a+BridgeHalfWidth);
            }
            foreach(var box in terrain) Wall(box);
            foreach(var box in TidalWalls) Wall(box);
            for(int i=Structures.Length;i<footprints.Length;i++) Wall(footprints[i]);
            foreach(var site in Structures) Lot(site);
            foreach(var site in Supports) Lot(site);
            return runs.ToArray();
        }

        // Offer a reachable part of the bank near a worker or cursor. The
        // exact order must still pass CanBridge. Never move it on submission.
        public bool TryBridgeSite(int span,int preferY,out int y)
        {
            y=0;
            if (!HasBridgeSite(span)) return false;
            if ((BuiltMask & (1<<span))!=0)
            {
                y=SpanY(span);
                return true;
            }
            if (!FreePlacement)
            {
                var strip=BridgeBand(span);
                y=Math.Clamp(preferY,strip.Min,strip.Max);
                return CanBridge(span,y);
            }
            long best=long.MaxValue;
            foreach (var range in FreeRuns)
            {
                int at=Math.Clamp(preferY,range.Min,range.Max);
                long distance=Math.Abs((long)at-preferY);
                if (distance>=best) continue;
                best=distance;
                y=at;
            }
            return best!=long.MaxValue;
        }
    }
}
