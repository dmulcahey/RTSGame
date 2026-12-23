#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Both carriers use the same quote, finite stock and delivery ledger.
        // The worker and ship callers must first verify their own work face.
        private bool ExtractSeam(Unit carrier)
        {
            int node=carrier.NodeId;
            if(!HarvestTick(carrier,RidgeLayout.IsRare(layout.Site(node).Type),remaining[node])) return false;
            carrier.LoadNode=node;
            remaining[node]-=carrier.Cargo;
            mined[node]+=carrier.Cargo;
            return true;
        }

        private void DeliverSeam(Unit carrier)
        {
            int seat=carrier.Seat;
            if(carrier.CargoKind==0)
            {
                // Civic stores feed land receiving yards only.
                int rack=carrier.Kind==Hull.Worker ? DrawRack(seat) : 0;
#if CROSSING_PROBE
                Probe.Audit?.Receive(Tick,seat,false,carrier.Cargo+rack,Config);
#endif
                int credit=Config.Refine(false,carrier.Cargo+rack,ref alloyFraction[seat]);
                stock[seat]+=credit;
                study[seat].Delivered+=credit;
            }
            else
            {
#if CROSSING_PROBE
                Probe.Audit?.Receive(Tick,seat,true,carrier.Cargo,Config);
#endif
                int credit=Config.Refine(true,carrier.Cargo,ref rareFraction[seat]);
                rare[seat]+=credit;
                study[seat].Rare+=credit;
            }
            RidgeCredit(carrier);
            carrier.Cargo=carrier.CargoKind=0;
            carrier.LoadNode=carrier.Receiver=-1;
            carrier.Returning=false;
        }

        // A fresh claim needs current sight. A stopped loaded boat can
        // always resume its return, even when its source is now closed.
        private bool Skim(Unit boat,int node)
        {
            if(!layout.WetNode(node)) return false;
            if(boat.NodeId==node) return true;
            var site=layout.Site(node);
            bool loaded=boat.Cargo>0;
            bool known=layout.Active(Config,node) && RidgeVisible(boat.Seat,site.X,site.Y) && remaining[node]>0;
            if(!known && !(loaded && boat.LoadNode==node)) return false;
            if(!loaded && !RidgeRoute(boat,site.X,site.Y)) return false;
            ReleaseTask(boat);
            boat.Standby=Standby.Ready;
            boat.NodeId=node;
            boat.State=Work.Gather;
            if(loaded)
            {
                boat.DropOnly=!known;
                SkimReturn(boat);
            }
            return true;
        }

        // A launch must reach Exit and move a full spacing away before
        // another hull can touch Exit. Keep one more spacing between the
        // two hulls, including the inbound boat's next simulation step.
        private static bool NearMouth(Unit boat,ShoreSite site)
        {
            double reach=2*site.Marine.Separation+(double)boat.Speed/Rate;
            return Distance2(boat,site.Exit.X,site.Exit.Y)<=reach*reach;
        }

        partial void BerthSiteVisited();
        partial void BerthPlanVisited();
        partial void BerthBodyVisited();

        // Reservation checks are existential. Only a vessel's own seat can
        // consult its assignment or destination. The two independent links
        // cover remote trips and nearby parking places respectively.
        private struct VesselPlans
        {
            private LaneReservations.Candidates claims;
            private readonly List<Unit>? actors;
            private int cursor;

            internal VesselPlans(Duel game,int seat,(int X,int Y)? parking=null)
            {
                var lanes=game.PreparedLanes();
                actors=lanes==null ? game.units.ForSeat(seat).Actors : null;
                claims=lanes==null ? default : parking is { } p ? lanes.Near(seat,p.X,p.Y) : lanes.Marine(seat);
                cursor=0;
            }

            internal Unit? Next() => actors==null ? claims.Next() : cursor<actors.Count ? actors[cursor++] : null;
        }

        // A returning hull holds the berth irrespective of its destination
        // coordinates. Only a skimmer near the mouth delays a new ticket.
        private bool BerthClaimed(Unit owner,int dock,ShoreSite site,bool launching)
        {
            var plans=new VesselPlans(this,owner.Seat);
            for(var u=plans.Next();u!=null;u=plans.Next())
            {
                BerthPlanVisited();
                if(u==owner || u.Health<=0 || !u.Returning || u.Receiver!=dock) continue;
                if(launching ? u.Kind==Hull.Skimmer && NearMouth(u,site) : RidgeStats.Marine(u.Kind)) return true;
            }
            return false;
        }

        private bool SkimmerInbound(Unit producer,ShoreSite site) =>
            BerthClaimed(producer,producer.Id,site,launching:true);

        private bool OccupiedBerth(Unit boat,int dock,ShoreSite site) =>
            BerthClaimed(boat,dock,site,launching:false) || BlockedApproach(site,boat);

        // Choose by the route the vessel will sail, including the approach.
        // Only our active docks, current contacts and own reservations matter.
        private void SkimReturn(Unit boat,int avoid=-1)
        {
            boat.State=Work.Return;
            boat.Returning=true;
            boat.Receiver=-1;
            boat.ServiceAt=Tick+Rate;
            var map=TravelFor(boat.Seat);
            int x=boat.MapX,y=boat.MapY;
            Stack<(int X,int Y)>? best=null;
            double length=double.PositiveInfinity;
            bool hasDock=false;
            foreach(var dock in units.ForSeat(boat.Seat).Sites)
            {
                BerthSiteVisited();
                if(dock.Kind!=Hull.Dock || dock.Health<=0 || dock.BuildTicks>0 ||
                   !map.Coast!.TryDock(dock.MapX,dock.MapY,out var site,heading:dock.Heading)) continue;
                hasDock=true;
                var berth=site.Berth;
                if(dock.Id==avoid || OccupiedBerth(boat,dock.Id,site)) continue;
                var route=RidgeFleet.Plan(map,x,y,berth.X,berth.Y,boat.Seat,game:this);
                if(route==null) continue;
                double cost=RidgeStanding.RouteLength(x,y,route);
                if(cost>length || cost==length && dock.Id>=boat.Receiver) continue;
                length=cost;
                best=route;
                boat.Receiver=dock.Id;
                boat.TargetX=berth.X;
                boat.TargetY=berth.Y;
            }
            if(best!=null) ResumeNorth(boat,best);
            else
            {
                RidgeStop(boat);
                boat.Standby=hasDock ? Standby.Stalled : Standby.NoReceiver;
            }
        }

        // A final receipt releases the launch lane when a short, known
        // departure is clear. Stop and held loads never enter this path.
        private void LeaveSkimmerBerth(Unit boat,ShoreSite site)
        {
            if(Departure(boat,site,out var p) && SeaRoute(boat,p.X,p.Y)) boat.State=Work.Move;
        }

        private void SkimStep(Unit boat)
        {
            int node=boat.NodeId;
            if(node<0) return;
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
            watchActivity?.Mark(boat.Key,Participation.Economy);
#endif
            if(boat.Returning)
            {
                // Resolve fire and actual dock loss before settling a receipt.
                var dock=Find(boat.Receiver);
                if(dock==null || dock.Health<=0 || dock.BuildTicks!=0 || dock.Kind!=Hull.Dock || dock.Seat!=boat.Seat)
                {
                    if(boat.Receiver>=0 || Tick>=boat.ServiceAt) SkimReturn(boat);
                    return;
                }
                if(boat.Path?.Count>0)
                {
                    // A ticket may have launched since this boat set out.
                    // Yield in open water, before either hull is pinned in
                    // the narrow slip. The regular retry can use another dock.
                    if(boat.Path.Count>1 && layout.Coast!.TryDock(dock.MapX,dock.MapY,out var approach,heading:dock.Heading) &&
                       NearMouth(boat,approach) && !RidgeFleet.InApproach(approach,boat.X,boat.Y) &&
                       OccupiedBerth(boat,dock.Id,approach))
                    {
                        SkimReturn(boat);
                        return;
                    }
                    if(boat.Stalled>=2*Rate && Tick>=boat.ServiceAt) SkimReturn(boat,dock.Id);
                    return;
                }
                if(!layout.Coast!.TryDock(dock.MapX,dock.MapY,out var site,heading:dock.Heading) ||
                   Distance2(boat,site.Berth.X,site.Berth.Y)>1)
                {
                    SkimReturn(boat);
                    return;
                }
                if(ColdShop(boat.Seat)) { boat.Standby=Standby.Carrying; return; }
                DeliverSeam(boat);
                boat.Standby=Standby.Ready;
                var source=layout.Site(node);
                if(boat.DropOnly || !layout.Active(Config,node) ||
                   remaining[node]==0 && RidgeVisible(boat.Seat,source.X,source.Y) ||
                   !RidgeRoute(boat,source.X,source.Y))
                {
                    ReleaseTask(boat);
                    LeaveSkimmerBerth(boat,site);
                }
                else boat.State=Work.Gather;
                return;
            }
            var p=layout.Site(node);
            if(!layout.Active(Config,node) ||
               remaining[node]==0 && RidgeVisible(boat.Seat,p.X,p.Y))
            {
                RidgeStop(boat);
                ReleaseTask(boat);
                boat.Standby=Standby.NoWork;
                return;
            }
            if(boat.Path?.Count>0)
            {
                if(boat.Stalled>=2*Rate) boat.Standby=Standby.Stalled;
                return;
            }
            if(Distance2(boat,p.X,p.Y)>1 || remaining[node]==0)
            {
                ReleaseTask(boat);
                boat.Standby=Standby.NoWork;
                return;
            }
            if(!ExtractSeam(boat)) return;
            boat.DropOnly=remaining[node]==0;
            SkimReturn(boat);
        }
    }
}
