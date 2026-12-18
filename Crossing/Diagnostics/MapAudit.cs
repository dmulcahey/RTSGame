#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    // One independent dispatch at a time, before the first economic decisions.
    // A viable path does not prove simultaneous capacity or an actual delivery.
    internal static class MapAudit
    {
        internal static (string? problem, object evidence) Check(Duel game, bool block=false)
        {
            if(game.Tick!=1 || !game.BothReady)
                throw new InvalidOperationException("Opening audit requires the first deployed tick");
            var west=game.AuditOpening(0,block);
            var east=game.AuditOpening(1,false);
            return (west.problem ?? east.problem, new
            {
                tick=game.Tick, syntheticWestBlock=block, banks=new[]{west.bank,east.bank},
                eastMinusWestBestTripMm=east.best-west.best
            });
        }

        // Check the actual sequence of corners against the travel surface.
        internal static bool Reaches(RidgeMap field,double x,double y,
            Stack<(int X,int Y)>? leg,(int X,int Y) goal)
        {
            if(leg==null) return false;
            foreach(var p in leg)
            {
                if(field.Blocked(p.X,p.Y) || !field.Clear(x,y,p.X,p.Y)) return false;
                x=p.X;
                y=p.Y;
            }
            return x==goal.X && y==goal.Y;
        }
    }

    public sealed partial class Duel
    {
        internal (string? problem, object bank, int? best) AuditOpening(int seat,bool block)
        {
            int pad=homePads[seat],node=RidgeLayout.HomeNode(pad);
            var field=TravelFor(seat);
            var workers=units.Where(u=>u.Seat==seat && u.Kind==Hull.Worker && u.Health>0).ToArray();
            var lanes=Enumerable.Range(0,RidgeLayout.SlotCount).Select(i=>layout.PickupAt(node,i)).ToArray();
            if(block)
            {
                // Keep the original map, actor roster and navigation state intact.
                var obstacles=lanes.Select((p,i)=>new RidgeSite(-1-i,seat,Hull.Tower,p.X,p.Y));
                field=field.WithSites(field.Structures.Concat(obstacles).ToArray(),field.Supports);
            }
            int open=lanes.Count(p=>!field.Blocked(p.X,p.Y));
            var attempts=new List<object>();
            int outbound=0,complete=0;
            int? best=null;
            foreach(var worker in workers)
            {
                int slot=RidgeLane(worker,node);
                if(slot<0)
                {
                    attempts.Add(new {worker=worker.Id,slot,reason="no unreserved pickup"});
                    continue;
                }
                var pickup=lanes[slot];
                var route=FieldRoute(worker.X,worker.Y,pickup.X,pickup.Y,field);
                if(!MapAudit.Reaches(field,worker.X,worker.Y,route,pickup))
                {
                    attempts.Add(new {worker=worker.Id,slot,pickup.X,pickup.Y,reason="pickup unreachable"});
                    continue;
                }
                outbound++;
                int outMm=Round(RidgeStanding.RouteLength(worker.X,worker.Y,route!));
                bool found=TryReceiver(worker,node,slot,pickup.X,pickup.Y,out int receiver,
                    out var destination,out var path,out double length);
                if(!found || !MapAudit.Reaches(field,pickup.X,pickup.Y,path,destination))
                {
                    attempts.Add(new {worker=worker.Id,slot,outMm,receiver,reason="no usable return"});
                    continue;
                }
                complete++;
                int backMm=Round(length);
                int total=outMm+backMm;
                if(!best.HasValue || total<best.Value) best=total;
                attempts.Add(new {worker=worker.Id,slot,outMm,backMm,receiver,
                    pickupX=pickup.X,pickupY=pickup.Y,deliveryX=destination.X,deliveryY=destination.Y});
            }
            string? issue=!layout.Active(Config,node) || remaining[node]<=0 ? "starting alloy unavailable" :
                open==0 ? "all pickup lanes blocked" : workers.Length==0 ? "no starting workers" :
                outbound==0 ? "no worker can reach pickup" : complete==0 ? "no usable return" : null;
            return (issue==null ? null : $"seat {seat} node {node} {issue}",
                new {seat,pad,node,alloy=remaining[node],openPickupLanes=open,workers=workers.Length,
                     outbound,complete,bestTripMm=best,issue,attempts},best);
        }
    }
}
