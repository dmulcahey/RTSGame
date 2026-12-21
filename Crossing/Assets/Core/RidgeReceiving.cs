#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        private (int X,int Y) ReceiverPoint(Unit receiver,int slot,bool north) =>
            layout.FreePlacement ? SiteOf(receiver).Delivery(slot,north) :
                layout.DeliveryAt(receiver.Pad,slot,north);

        // The pickup slot stays reserved. At each producer prefer that
        // lane, then other lanes, then accessible service stands. A nearby
        // yard with only one usable side still competes with a distant HQ.
        // The selected stack belongs to the caller, so committing a loaded
        // trip never substitutes another route after the safety check.
        private bool TryReceiver(Unit worker,int node,int slot,int x,int y,out int id,
            out (int X,int Y) dest,out Stack<(int X,int Y)>? path,out double length,
            bool skipTerminal=false)
        {
            id=-1;
            dest=default;
            path=null;
            length=double.PositiveInfinity;
            bool north=layout.Site(node).Type!=0,automatic=worker.Duty!=Duty.Off, direct=Committed(worker);
            var map=PassagePlan(worker,x,y);
            DuelView? report=null;
            // Only search the graph for producers which can beat the best
            // route so far, including the full span of their receiving lanes.
            var receivers=new List<(Unit Site,double Bound)>();
            foreach(var site in units)
            {
                if(site.Seat!=worker.Seat || site.Health<=0 || site.BuildTicks!=0 ||
                    !RidgeStanding.Producer(site.Kind)) continue;
                var box=SiteOf(site);
                int reach=Math.Max(box.HalfX+RidgeSite.Access,Math.Max(
                    Math.Abs(box.Delivery(0,true).X-box.X),Math.Abs(box.Delivery(0,false).X-box.X)));
                double dx=Math.Max(0,Math.Abs(box.X-x)-reach);
                double dy=Math.Max(0,Math.Abs(box.Y-y)-box.HalfY-RidgeSite.Access);
                receivers.Add((site,dx*dx+dy*dy));
            }
            if(receivers.Count==0) return false;
            id=0;
            receivers.Sort((a,b)=>a.Bound!=b.Bound ? a.Bound.CompareTo(b.Bound) :
                a.Site.Id.CompareTo(b.Site.Id));
            var choices=new List<(int X,int Y,double Bound)>();
            foreach(var receiver in receivers)
            {
                if(receiver.Bound>length*length) break;
                var site=receiver.Site;
                var footprint=SiteOf(site);
                void Consider((int X,int Y) p)
                {
                    if(skipTerminal && p.X==worker.DeliveryX && p.Y==worker.DeliveryY) return;
                    if(map.Blocked(p.X,p.Y) || Assigned(worker,p.X,p.Y) ||
                       !map.Visible(p.X,p.Y,footprint.X,footprint.Y)) return;
                    double dx=p.X-x,dy=p.Y-y;
                    choices.Add((p.X,p.Y,dx*dx+dy*dy));
                }
                for(int pass=0;pass<(layout.FreePlacement ? 3 : 1);pass++)
                {
                    choices.Clear();
                    if(pass==2)
                    {
                        for(int i=0;i<RidgeSite.Faces;i++) Consider(footprint.Approach(i));
                    }
                    else for(int i=pass;i<(pass==0 ? 1 : RidgeLayout.SlotCount);i++)
                    {
                        int lane=(slot+i)%RidgeLayout.SlotCount;
                        Consider(ReceiverPoint(site,lane,north));
                        if(layout.FreePlacement) Consider(ReceiverPoint(site,lane,!north));
                    }
                    choices.Sort((a,b) => a.Bound!=b.Bound ? a.Bound.CompareTo(b.Bound) :
                        a.X!=b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
                    bool usable=false;
                    foreach(var p in choices)
                    {
                        if(usable && p.Bound>length*length) break;
                        Stack<(int X,int Y)>? route;
                        if(!direct && !automatic && FrontierCampus.Applies(map,BankOf(worker.Seat),x,y,p.X,p.Y))
                        {
                            if(report==null)
                            {
                                report=NorthReport(worker);
                                report.Layout=map;
                            }
                            route=FrontierCampus.Plan(report,worker.Speed,x,y,p.X,p.Y);
                            // Keep a destination for the visible warning and
                            // later retry only when no active leg is available.
                            if(route==null && id<=0 && map.Route(x,y,p.X,p.Y)!=null)
                            { id=site.Id; dest=(p.X,p.Y); }
                        }
                        else
                        {
                            route=FieldRoute(x,y,p.X,p.Y,map);
                            if(automatic && !SafeTrip(worker,route,x,y)) continue;
                        }
                        if(route==null) continue;
                        usable=true;
                        double cost=RidgeStanding.RouteLength(x,y,route);
                        if(cost>length || cost==length && site.Id>=id) continue;
                        length=cost;
                        id=site.Id;
                        dest=(p.X,p.Y);
                        path=route;
                    }
                    if(usable) break;
                }
            }
            // id<0: no working receiver. id==0: receiver without a clear
            // lane. id>0 on failure: manual northern job awaiting safe travel.
            return path!=null;
        }
    }
}
