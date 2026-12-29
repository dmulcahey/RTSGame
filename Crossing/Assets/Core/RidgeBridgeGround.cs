#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // The running lane plus the two outside steel service edges, mm.
        public const int BridgeHalfWidth=5750;

        public bool BridgeOverlap(int x,int y,int halfX,int halfY)=>
            BridgeOverlap(new RidgeSite(-1,0,Hull.Depot,x,y,halfX,halfY));
        public bool BridgeCoordinate(int span,int y)=>BridgeCoordinate(span,y,y);
        public bool CanBridge(int span,int y)=>CanBridge(span,y,y);

        // Use the full surveyed shoulder, not a particular seat's obstacles.
        // A field installation does not grade a new road underneath a crew.
        private bool SupportedPair(in TidalSpan deck)=>
            deck.TX-deck.X>2*BrokenLip &&
            Contains(deck.X,deck.Y,BridgeHalfWidth) && Contains(deck.TX,deck.TY,BridgeHalfWidth) &&
            Math.Abs((long)deck.EndHeight-deck.StartHeight)*ReliefPitch<=
                Math.Min(RoadRise,TurnGrade(Hull.Thimble))*deck.Length && FieldProfile(deck);

        // A reach follows a contiguous pair of shores. The public interval
        // bounds cursor navigation only. Confirm both exact end positions,
        // grade, intervening water and physical obstacles for every order.
        private (int Min,int Max)[] bands=Array.Empty<(int,int)>();
        public (int Min,int Max) BridgeBand(int i)=>Survey.bands[i];
        private (int Min,int Max) SurveyBand(TidalSpan site)
        {
            int lower=Math.Min(site.Y,site.TY),upper=Math.Max(site.Y,site.TY);
            int Extent(int sign)
            {
                int n=0;
                for(;;)
                {
                    int d=sign*(n+ReliefPitch);
                    if(lower+d<ShelfTop+BridgeHalfWidth || upper+d>Bottom-BridgeHalfWidth) break;
                    int y=site.Y+d,ty=site.TY+d;
                    if(!DryFooting(site.X,y,site.X,y,BridgeHalfWidth) ||
                        !DryFooting(site.TX,ty,site.TX,ty,BridgeHalfWidth) ||
                        DryFooting(site.X,y,site.TX,ty,0)) break;
                    n+=ReliefPitch;
                }
                // The last partially supported cell is resolved in mm by
                // the order test, independent of suggestion sampling pitch.
                return n+ReliefPitch-1;
            }
            return (Math.Max(ShelfTop+BridgeHalfWidth,lower-Extent(-1)),
                Math.Min(Bottom-BridgeHalfWidth,upper+Extent(1)));
        }

        // Straight suggestions are individually proven at the survey pitch.
        // An angled pair, or a point between samples, may succeed even when
        // the list is empty. Keep undisclosed occupancy out of this cache.
        private (int Min,int Max)[]?[]? bridgeRuns;
        private (int Min,int Max)[] Suggestions(int span)
        {
            var runs=Volatile.Read(ref bridgeRuns) ??
                PublishGeometry(ref bridgeRuns,new (int,int)[SpanCount][]);
            if(Volatile.Read(ref runs[span]) is { } found) return found;
            var range=BridgeBand(span);
            var rows=new List<(int,int)>();
            int centre=SpanY(span);
            for(int y=centre-((centre-range.Min)/ReliefPitch)*ReliefPitch;y<=range.Max;y+=ReliefPitch)
                if(CanBridge(span,y)) rows.Add((y,y));
            return PublishGeometry(ref runs[span],rows.ToArray());
        }
        public (int Min,int Max)[] BridgeRanges(int span)
        {
            if(!IsField(span)) return Array.Empty<(int,int)>();
            if(BuiltMask.Contains(span))
                return SpanNearY(span)==SpanFarY(span) ? new[] { (SpanNearY(span),SpanNearY(span)) } :
                    Array.Empty<(int,int)>();
            return Suggestions(span).AsSpan().ToArray();
        }

        // The player and AI can use a real angled reach even when no
        // horizontal line intersects both plates. Translate the surveyed
        // heading first, then test the unshifted pair and straight options.
        public bool TryBridgeSite(int span,int preferY,out int y,out int farY)
        {
            y=farY=0;
            if(!IsField(span)) return false;
            int first=SpanNearY(span),second=SpanFarY(span);
            if(BuiltMask.Contains(span)) { y=first; farY=second; return true; }
            var band=BridgeBand(span);
            int shift=(int)Math.Clamp((long)preferY-first,
                band.Min-Math.Min(first,second),band.Max-Math.Max(first,second));
            if(CanBridge(span,first+shift,second+shift))
            {
                y=first+shift; farY=second+shift; return true;
            }
            if(shift!=0 && CanBridge(span,first,second))
            {
                y=first; farY=second; return true;
            }
            if(!TryBridgeSite(span,preferY,out y)) return false;
            farY=y;
            return true;
        }

        // Explicit straight cursor mode. Never collapse two existing
        // bearings into a midpoint that cannot support the installation.
        public bool TryBridgeSite(int span,int preferY,out int y)
        {
            y=0;
            if(!IsField(span)) return false;
            if(BuiltMask.Contains(span))
            {
                if(SpanNearY(span)!=SpanFarY(span)) return false;
                y=SpanNearY(span);
                return true;
            }
            var band=BridgeBand(span);
            int exact=Math.Clamp(preferY,band.Min,band.Max);
            if(CanBridge(span,exact)) { y=exact;return true; }
            long best=long.MaxValue;
            foreach(var row in Suggestions(span))
            {
                long distance=Math.Abs((long)row.Min-preferY);
                if(distance>=best) continue;
                best=distance;
                y=row.Min;
            }
            return best!=long.MaxValue;
        }
    }
}
