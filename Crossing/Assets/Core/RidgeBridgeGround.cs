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
        // Three-slot boards retain their original cut even if facilities move.
        public bool FreeBanks => Wilds && FreePlacement;

        // Inclusive limits of level dry ground in absolute survey millimetres.
        // The two terraces have different elevations. Neither can support a
        // bank-to-bank deck with its shoe partway up the feeder slope.
        private (int Min,int Max)[]? shores;
        private (int Min,int Max)[] DryGround() => FreeBanks
            ? new[] { (ShelfTop, SouthY-ShelfEntry), (MinY, Bottom) }
            : Wilds ? new[] { NorthLip, (MainY-NorthReach, MainY+SouthReach) }
            : new[] { (MainY-34000, MainY+8000) };
        // Readers share the cached shore limits without exposing the backing array.
        public Rows<(int Min,int Max)> BridgeShores => new Rows<(int,int)>(
            Volatile.Read(ref shores) ?? PublishGeometry(ref shores,DryGround()));

        public static bool DecksOverlap(int a,int b) =>
            Math.Abs((long)a-b) < BridgeHalfWidth*2;

        // Buildings supply physical half-extents. The far end of the landing
        // needs a clear approach for a ground unit, also after a collapse.
        private static bool MeetsLanding(int centre,int x,int y,int halfX,int halfY) =>
            Math.Abs((long)x-OriginX)<=LandingEnd+(long)halfX+Clearance &&
            Math.Abs((long)y-centre)<=BridgeHalfWidth+(long)halfY+Clearance;

        internal static bool MeetsLanding(int centre,RidgeSite site) =>
            MeetsLanding(centre,site.X,site.Y,site.HalfX,site.HalfY);

        public bool BridgeOverlap(int x,int y,int halfX,int halfY)
        {
            if(FreeSpans) return BridgeOverlap(new RidgeSite(-1,0,Hull.Depot,x,y,halfX,halfY));
            for (int i=0;i<SpanCount;i++)
                if ((BuiltMask & (1<<i))!=0 && MeetsLanding(SpanY(i),x,y,halfX,halfY))
                    return true;
            return false;
        }

        // A decoder may receive a proposal before the seat's dynamic obstacles.
        // Test its public geometry only. Committed pairs are checked together
        // by WithWorks. Proposed work and occupation are not part of the roll.
        public bool BridgeCoordinate(int span,int y)
        {
            if ((uint)span>=SpanCount) return false;
            if (FreeSpans) return BridgeCoordinate(span,y,y);
            if (!Wilds || span<2) return y==SpanY(span);
            if (!FreePlacement) return CanBridge(span,y);
            if (DecksOverlap(MainY,y) || DecksOverlap(BypassY,y)) return false;
            return y>=ShelfTop+BridgeHalfWidth && y<=SouthY-ShelfEntry-BridgeHalfWidth ||
                y>=MinY+BridgeHalfWidth && y<=Bottom-BridgeHalfWidth;
        }

        // Sorted, disjoint centre intervals. Only compute them once for this
        // immutable map. A client receives a copy, never the authoritative array.
        private (int Min,int Max)[]? bridgeRuns;
        private (int Min,int Max)[] FreeRuns => Volatile.Read(ref bridgeRuns) ?? PublishGeometry(ref bridgeRuns,ClearBridgeRuns());
        public (int Min,int Max)[] BridgeRanges(int span)
        {
            if (!Wilds || span<2 || span>=SpanCount || !FreePlacement && span>=LegacyMaxPassages)
                return Array.Empty<(int,int)>();
            if (!FreePlacement) return new[] { BridgeBand(span) };
            if ((BuiltMask & (1<<span))!=0) return new[] { (SpanY(span),SpanY(span)) };
            return FreeRuns.AsSpan().ToArray();
        }

        private (int Min,int Max)[] ClearBridgeRuns()
        {
            var runs=new List<(int Min,int Max)>();
            foreach (var bank in DryGround())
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
                if (FreeSpans)
                {
                    var other=new BridgeBody(SpanNearY(i),SpanFarY(i));
                    int low=(int)Math.Floor(other.Centre-other.ExtentY-BridgeHalfWidth+.00001)+1;
                    int high=(int)Math.Ceiling(other.Centre+other.ExtentY+BridgeHalfWidth-.00001)-1;
                    Exclude(low,high);
                    continue;
                }
                int y=SpanY(i);
                Exclude(y-BridgeHalfWidth*2+1,y+BridgeHalfWidth*2-1);
            }
            if (FreeSpans)
            {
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
                for(int i=Structures.Length;i<footprints.Length;i++) Wall(footprints[i]);
                foreach(var site in Structures) Lot(site);
                foreach(var site in Supports) Lot(site);
                return runs.ToArray();
            }
            // Test the swept land on both sides, including narrow obstructions
            // between the centreline and the edges. Movement walls include
            // terrain and the clearance around each known occupied footprint.
            // Open water ends at ThirdHalf and is deliberately excluded.
            foreach (var wall in walls)
            {
                bool west=wall.L<OriginX-ThirdHalf && wall.R>=OriginX-LandingEnd;
                bool east=wall.R>OriginX+ThirdHalf && wall.L<=OriginX+LandingEnd;
                if (west || east) Exclude(wall.T-BridgeHalfWidth,wall.B+BridgeHalfWidth);
            }
            return runs.ToArray();
        }

        private bool FreeBridgeFits(int slot,int y)
        {
            if ((BuiltMask & (1<<slot))!=0) return SpanY(slot)==y;
            foreach (var range in FreeRuns)
                if (y>=range.Min && y<=range.Max) return true;
            return false;
        }

        // Offer a reachable part of the bank near a worker or cursor. The
        // exact order must still pass CanBridge. Never move it on submission.
        public bool TryBridgeSite(int span,int preferY,out int y)
        {
            y=0;
            if (!Wilds || span<2 || span>=SpanCount || !FreePlacement && span>=LegacyMaxPassages) return false;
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

        private void ValidateFootings(ReadOnlySpan<int> sites,int built)
        {
            if ((built & BuiltMask)!=BuiltMask)
                throw new ArgumentException("A surveyed bridge footing cannot disappear.");
            for (int i=2;i<SpanCount;i++)
            {
                if ((built & (1<<i))==0) continue;
                if (!CanBridge(i,sites[i]))
                    throw new ArgumentException("Unsupported bridge footing.");
                for (int j=2;j<i;j++)
                    if ((built & (1<<j))!=0 && DecksOverlap(sites[i],sites[j]))
                        throw new ArgumentException("Overlapping bridge footings.");
            }
        }
    }
}
