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
                int credit=Config.Refine(false,carrier.Cargo+rack,ref alloyFraction[seat]);
                stock[seat]+=credit;
                study[seat].Delivered+=credit;
            }
            else
            {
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

        // The launch lane is reserved only on the straight inbound leg.
        // Ships still far offshore cannot hold up a completed paid job.
        private bool SkimmerInbound(Unit producer)
        {
            foreach(var boat in units)
                if(boat.Kind==Hull.Skimmer && boat.Health>0 && boat.Seat==producer.Seat &&
                   boat.Returning && boat.Receiver==producer.Id && boat.Path?.Count<=1) return true;
            return false;
        }

        private bool OccupiedBerth(Unit boat,int dock,ShoreSite site)
        {
            var a=site.Berth;
            var b=site.Exit;
            foreach(var other in units)
            {
                if(other==boat || other.Health<=0 || !RidgeStats.Marine(other.Kind)) continue;
                if(other.Seat==boat.Seat && other.Returning && other.Receiver==dock) return true;
                // A rival's waypoints and destination are never disclosed.
                if(other.Seat==boat.Seat ? !Waiting(other) : !RidgeVisible(boat.Seat,other)) continue;
                if(HullConflict(other,a.X,a.Y,b.X,b.Y)) return true;
            }
            return false;
        }

        // Choose by the route the vessel will sail, including the approach.
        // Only our active docks, current contacts and own reservations matter.
        private void SkimReturn(Unit boat,int avoid=-1)
        {
            boat.State=Work.Return;
            boat.Returning=true;
            boat.Receiver=-1;
            boat.ServiceAt=Tick+Rate;
            var map=TravelFor(boat.Seat);
            int x=Round(boat.X),y=Round(boat.Y);
            Stack<(int X,int Y)>? best=null;
            double length=double.PositiveInfinity;
            bool hasDock=false;
            foreach(var dock in units)
            {
                if(dock.Seat!=boat.Seat || dock.Kind!=Hull.Dock || dock.Health<=0 || dock.BuildTicks>0 ||
                   !map.Coast!.TryDock(Round(dock.X),Round(dock.Y),out var site)) continue;
                hasDock=true;
                var berth=site.Berth;
                if(dock.Id==avoid || OccupiedBerth(boat,dock.Id,site)) continue;
                var route=RidgeFleet.Route(map,x,y,berth.X,berth.Y,boat.Seat);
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
            var map=TravelFor(boat.Seat);
            var a=site.Berth;
            var b=site.Exit;
            if(!RidgeFleet.Clear(map,boat.Seat,a.X,a.Y,b.X,b.Y)) return;
            bool Park((int X,int Y) p)
            {
                if(!RidgeFleet.Clear(map,boat.Seat,b.X,b.Y,p.X,p.Y) || Assigned(boat,p.X,p.Y)) return false;
                foreach(var building in map.Structures)
                {
                    if(!RidgeSiting.TryShore(map,building,out var slip)) continue;
                    var lane=slip.Bounds(RidgeCoast.BerthDistance-RidgeFleet.Separation,
                        RidgeCoast.ExitDistance+RidgeFleet.Separation,RidgeFleet.Separation);
                    if(p.X>=lane.L && p.X<=lane.R && p.Y>=lane.T && p.Y<=lane.B) return false;
                }
                foreach(var other in units)
                {
                    if(other==boat || other.Health<=0 || !RidgeStats.Marine(other.Kind) ||
                       !RidgeVisible(boat.Seat,other)) continue;
                    if(HullConflict(other,a.X,a.Y,b.X,b.Y) || HullConflict(other,b.X,b.Y,p.X,p.Y)) return false;
                }
                return RidgeRoute(boat,p.X,p.Y);
            }
            // Clear the entire exit, including hull rounding at its end.
            const int gap=RidgeFleet.Separation+300;
            if(Park(site.At(RidgeCoast.ExitDistance,gap)) || Park(site.At(RidgeCoast.ExitDistance,-gap)) ||
               Park(site.At(RidgeCoast.ExitDistance+gap))) boat.State=Work.Move;
        }

        private void SkimStep(Unit boat)
        {
            int node=boat.NodeId;
            if(node<0) return;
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
                    if(boat.Stalled>=2*Rate && Tick>=boat.ServiceAt) SkimReturn(boat,dock.Id);
                    return;
                }
                if(!layout.Coast!.TryDock(Round(dock.X),Round(dock.Y),out var site) ||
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
