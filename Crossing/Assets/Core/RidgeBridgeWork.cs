#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        private int OtherEnd(Unit u) => layout.FreePlacement ? u.SpanFarY : u.SpanSite;

        // Two seats can independently choose the same empty accounting row.
        // Resolve only a newly observed conflict or a physical handoff. Never
        // move an anchor, an installed row, a repair or a paid first section.
        private void SeparateBridgeRow(Unit u,RidgeMap map,int occupied)
        {
            if(!map.FreePlacement || u.Span<2 || u.WorkTicks!=u.ConstructionTicks ||
                ((map.BuiltMask|occupied)&(1<<u.Span))==0) return;
            if((map.BuiltMask&(1<<u.Span))!=0 && RidgeMap.DecksOverlap(u.SpanSite,u.SpanFarY,
                map.SpanNearY(u.Span),map.SpanFarY(u.Span))) return;
            int used=map.BuiltMask|occupied;
            foreach(var other in units)
                if(other.Seat==u.Seat && other.State==Work.Engineer && other.Span>=2)
                    used|=1<<other.Span;
            int replacement=RidgeBridgePermit.NextSpan(map,u.Seat,u.SpanLimit,used);
            if(replacement>=0) u.Span=replacement;
        }

        // A known, permanent footing can supersede a proposal. Temporary
        // occupation is checked separately at the actual handoff, never by
        // querying the opponent's intentions on order submission.
        private bool ConflictingBridge(RidgeMap map,Unit u) =>
            ConflictingBridge(map,u.Span,u.SpanSite,u.SpanFarY);

        private static bool ConflictingBridge(RidgeMap map,int span,int site,int far)
        {
            if(!map.FreePlacement) return RidgeBridgePermit.Unavailable(map,span,site,site);
            if(map.Open(span)) return true;
            if((map.BuiltMask&(1<<span))!=0)
                return map.SpanNearY(span)!=site || map.SpanFarY(span)!=far;
            for(int i=2;i<map.SpanCount;i++)
                if((map.BuiltMask&(1<<i))!=0 &&
                    RidgeMap.DecksOverlap(site,far,map.SpanNearY(i),map.SpanFarY(i))) return true;
            return false;
        }

        private bool ObstructedBridge(Unit u)
        {
            if(RidgeBridgePermit.IsField(u.Span) &&
                !CurrentPassages.CanBridge(u.Span,u.SpanSite,u.SpanFarY)) return true;
            foreach(var c in units)
                if(AssemblyStarted(c,out var area) && RidgeMap.MeetsLanding(u.SpanSite,u.SpanFarY,area))
                    return true;
            return false;
        }

        // Work from the actual end plate. An obstruction at the middle of
        // that plate need not obstruct either edge. The footings never move.
        private const int BridgeFaces=7;
        private (int X,int Y) BridgeFace(int bank,int west,int east,Hull kind,int face)
        {
            int sign=bank==0 ? -1 : 1;
            double slope=(east-west)/(2d*Bank);
            double c=1/Math.Sqrt(1+slope*slope),s=c*slope;
            int service=Scale.Service(kind);
            double offset=((face+1)/2)*(face%2==0 ? 1 : -1)*(RidgeMap.BridgeHalfWidth/3d);
            return (OriginX+sign*Bank+Round(sign*c*service-s*offset),
                (bank==0 ? west : east)+Round(sign*s*service+c*offset));
        }

        private bool ApproachBridge(Unit u,int span,int bank,int west,int east)
        {
            if(!layout.FreePlacement) return RidgeRoute(u,RidgeBridgePermit.StandX(layout,span,bank,u.Kind),west);
            for(int i=0;i<BridgeFaces;i++)
            {
                var p=BridgeFace(bank,west,east,u.Kind,i);
                if(RidgeRoute(u,p.X,p.Y)) return true;
            }
            return false;
        }

        private void HoldEngineering(Unit u,int bank,int west,int east)
        {
            RidgeStop(u);
            var p=BridgeFace(bank,west,east,u.Kind,0);
            u.TargetX=p.X;
            u.TargetY=p.Y;
            u.RouteHeld=true;
            u.Standby=Standby.NoLane;
        }

        private bool AtBridgeStand(Unit u)
        {
            if(u.Path?.Count>0) return false;
            for(int i=0;i<BridgeFaces;i++)
            {
                var p=BridgeFace(u.SpanBank,u.SpanSite,u.SpanFarY,u.Kind,i);
                if(Distance2(u,p.X,p.Y)>1) continue;
                u.RouteHeld=false;
                return true;
            }
            // A new wall or a missing repair route can strand an engineer.
            // Retain the actual pair and escrow until access, Stop or replacement.
            if(!u.RouteHeld) HoldEngineering(u,u.SpanBank,u.SpanSite,u.SpanFarY);
            if((Tick+u.Id)%Rate==0 && ApproachBridge(u,u.Span,u.SpanBank,u.SpanSite,u.SpanFarY))
            {
                u.RouteHeld=false;
                u.Standby=Standby.Ready;
            }
            return false;
        }
    }
}
