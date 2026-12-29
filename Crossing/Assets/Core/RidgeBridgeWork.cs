#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // A known, permanent footing can supersede a proposal. Temporary
        // occupation is checked separately at the actual handoff, never by
        // querying the opponent's intentions on order submission.
        private bool ConflictingBridge(RidgeMap map,Unit u) =>
            ConflictingBridge(map,u.Span,u.SpanSite,u.SpanFarY);

        private static bool ConflictingBridge(RidgeMap map,int span,int site,int far)
        {
            if(map.Open(span)) return true;
            if(map.BuiltMask.Contains(span))
                return map.SpanNearY(span)!=site || map.SpanFarY(span)!=far;
            // Each permit binds an actual surveyed pair. Never move a private
            // proposal into an empty row on a different reach after a conflict.
            foreach(int i in map.BuiltMask)
            {
                if(map.DecksOverlap(span,site,far,i,map.SpanNearY(i),map.SpanFarY(i))) return true;
            }
            return false;
        }

        // During a repair the missing centre still belongs to the full
        // surveyed deck. Check actual bodies, never their planned routes.
        private bool MeetsWorkDeck(Unit u,RidgeSite body) =>
            CurrentPassages.MeetsLanding(u.Span,u.SpanSite,u.SpanFarY,body);

        private bool ObstructedBridge(Unit u)
        {
            if(CurrentPassages.IsField(u.Span) &&
                !CurrentPassages.CanBridge(u.Span,u.SpanSite,u.SpanFarY)) return true;
            foreach(var c in units)
                if(AssemblyStarted(c,out var area) && MeetsWorkDeck(u,area))
                    return true;
            return false;
        }

        // Rank by the closer footing, then try the opposite one if a bend,
        // grade or known obstruction cuts that approach off. Selection uses
        // only the issuer's travel map. Never change the span or its price.
        private bool ApproachBridge(Unit u,int span,ref int end,int west,int east)
        {
            for(int side=0;side<2;side++)
            {
                int candidate=side==0 ? end : 1-end;
                for(int i=0;i<RidgeBridgePermit.BridgeFaces;i++)
                {
                    var p=RidgeBridgePermit.BridgeFace(layout,span,candidate,west,east,u.Kind,i);
                    if(!RidgeRoute(u,p.X,p.Y)) continue;
                    end=candidate;
                    return true;
                }
            }
            return false;
        }

        private void HoldEngineering(Unit u,int span,int end,int west,int east)
        {
            RidgeStop(u);
            var p=RidgeBridgePermit.BridgeFace(layout,span,end,west,east,u.Kind,0);
            u.TargetX=p.X;
            u.TargetY=p.Y;
            u.RouteHeld=true;
            u.Standby=Standby.NoLane;
        }

        private bool AtBridgeStand(Unit u)
        {
            if(u.Path?.Count>0) return false;
            for(int i=0;i<RidgeBridgePermit.BridgeFaces;i++)
            {
                var p=RidgeBridgePermit.BridgeFace(layout,u.Span,u.SpanEnd,u.SpanSite,u.SpanFarY,u.Kind,i);
                if(Distance2(u,p.X,p.Y)>1) continue;
                u.RouteHeld=false;
                return true;
            }
            // A new wall or a missing repair route can strand an engineer.
            // Retain the actual pair and escrow until access, Stop or replacement.
            if(!u.RouteHeld) HoldEngineering(u,u.Span,u.SpanEnd,u.SpanSite,u.SpanFarY);
            if((Tick+u.Id)%Rate==0 && ApproachBridge(u,u.Span,ref u.SpanEnd,u.SpanSite,u.SpanFarY))
            {
                u.RouteHeld=false;
                u.Standby=Standby.Ready;
            }
            return false;
        }
    }
}
