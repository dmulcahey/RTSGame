#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        // All three collector paths share the simulation's ordered commit.
        // A face claim holds no raw stock. Recheck the job and sight at the
        // actual face, including the last tick of a previously quoted scoop.
        private bool ExtractSeam(Unit carrier)
        {
            int node=carrier.NodeId;
            if(!InPlay(carrier.Seat) || carrier.Health<=0 || carrier.Cargo!=0 || carrier.AmmoPack!=0 ||
                carrier.State!=Work.Gather || (uint)node>=remaining.Length || !layout.Active(Config,node) ||
                remaining[node]<=0 || (layout.WetNode(node) ? carrier.Kind!=Hull.Skimmer || !SkimKnown(carrier.Seat,node) :
                    carrier.Kind!=Hull.Worker && !RidgeDesigns.Industrial(carrier.Kind) ||
                    layout.CoastNode(node) && !SupplyKnown(carrier.Seat,node)))
            {
                ReleaseTask(carrier);
                carrier.Standby=Standby.NoWork;
                return false;
            }
            if(!HarvestTick(carrier,RidgeLayout.IsRare(layout.Site(node).Type),remaining[node])) return false;
            carrier.LoadNode=node;
            remaining[node]-=carrier.Cargo;
            mined[node]+=carrier.Cargo;
            return true;
        }

        private bool CanReceiveSeam(Unit carrier,Unit receiver) =>
            InPlay(carrier.Seat) && receiver.Seat==carrier.Seat && (carrier.Kind==Hull.Skimmer ?
                receiver.Kind==Hull.Dock && receiver.Health>0 && receiver.BuildTicks==0 :
                RidgeStanding.ReceivingYard(receiver.Kind,receiver.BuildTicks,receiver.Health));

        // Construct only at arrival. The trip holds neither a credit nor a
        // right to a particular yard. Both actor keys belong to this match.
        private readonly ref struct SeamDelivery
        {
            internal readonly SeatId Owner;
            internal readonly ActorKey Carrier, Receiver;
            internal SeamDelivery(SeatId owner,Unit carrier,Unit receiver)
            { Owner=owner; Carrier=carrier.Key; Receiver=receiver.Key; }
        }

        // Each mover owns its approach and retry policy. The ledger consumes
        // the current load once, after combat, under the owner's current rules.
        private bool DeliverSeam(in SeamDelivery delivery)
        {
            if(units.Hot.Resolve(delivery.Carrier) is not Unit carrier ||
                units.Hot.Resolve(delivery.Receiver) is not Unit receiver ||
                !(carrier.Kind switch
                {
                    Hull.Worker or Hull.Skimmer => Phase==RidgePhase.Work,
                    Hull.Thimble or Hull.Sluice => Phase==RidgePhase.Economy,
                    _ => false
                }) ||
                carrier.Seat!=delivery.Owner.Index || carrier.Receiver!=receiver.Id ||
                !CanReceiveSeam(carrier,receiver) || carrier.Health<=0 || carrier.BuildTicks!=0 ||
                !carrier.Returning || carrier.State!=Work.Return || carrier.Path?.Count>0 ||
                carrier.Cargo<=0 || carrier.AmmoPack!=0 || carrier.Scrap!=0 ||
                !DirectiveCodec.ValidCargo(carrier.Kind,carrier.Cargo,carrier.CargoKind,carrier.Scrap)) return false;
            int seat=delivery.Owner.Index;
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
            return true;
        }

        private bool SkimKnown(int seat,int node) =>
            ReportedReading(seat,node,false,false,default) is { Observed:true, Amount:>0 };

        // A fresh claim needs a current survey. A stopped loaded boat can
        // always resume its return, even when its source is now closed.
        private bool Skim(Unit boat,int node)
        {
            if(!layout.WetNode(node)) return false;
            bool loaded=boat.Cargo>0;
            bool known=SkimKnown(boat.Seat,node);
            // An active return does not certify a new order on a stale
            // survey. Keep lawful cargo even when its source has closed.
            if(!known && !(loaded && boat.LoadNode==node)) return false;
            if(boat.NodeId==node) return true;
            var site=layout.Site(node);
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

        // Other collectors respect a reservation for the entire trip.
        // A paid launch yields only while our incoming skimmer is close
        // enough to need the slip before the new hull can clear it.
        private bool BerthClaimed(Unit owner,int dock,ShoreSite? launch=null)
        {
            var plans=new VesselPlans(this,owner.Seat);
            for(var u=plans.Next();u!=null;u=plans.Next())
            {
                BerthPlanVisited();
                if(u==owner || u.Health<=0 || !u.Returning || u.Receiver!=dock) continue;
                if(launch is { } site ? u.Kind==Hull.Skimmer && NearMouth(u,site) : RidgeStats.Marine(u.Kind))
                    return true;
            }
            return false;
        }

        private bool OccupiedBerth(Unit boat,int dock,ShoreSite site) =>
            BerthClaimed(boat,dock) || BlockedApproach(site,boat);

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
                   !map.Coast.TryDock(dock.MapX,dock.MapY,out var site,heading:dock.Heading)) continue;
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
                if(dock==null || !CanReceiveSeam(boat,dock))
                {
                    if(boat.Receiver>=0 || Tick>=boat.ServiceAt) SkimReturn(boat);
                    return;
                }
                if(boat.Path?.Count>0)
                {
                    // A ticket may have launched since this boat set out.
                    // Yield in open water, before either hull is pinned in
                    // the narrow slip. The regular retry can use another dock.
                    if(boat.Path.Count>1 && layout.Coast.TryDock(dock.MapX,dock.MapY,out var approach,heading:dock.Heading) &&
                       NearMouth(boat,approach) && !RidgeFleet.InApproach(approach,boat.X,boat.Y) &&
                       OccupiedBerth(boat,dock.Id,approach))
                    {
                        SkimReturn(boat);
                        return;
                    }
                    if(boat.Stalled>=2*Rate && Tick>=boat.ServiceAt) SkimReturn(boat,dock.Id);
                    return;
                }
                if(!layout.Coast.TryDock(dock.MapX,dock.MapY,out var site,heading:dock.Heading) ||
                   Distance2(boat,site.Berth.X,site.Berth.Y)>1)
                {
                    SkimReturn(boat);
                    return;
                }
                if(ColdShop(boat.Seat)) { boat.Standby=Standby.Carrying; return; }
                if(!DeliverSeam(new SeamDelivery(Participants.Seat(boat.Seat),boat,dock))) return;
                boat.Standby=Standby.Ready;
                var source=layout.Site(node);
                if(boat.DropOnly || !layout.Active(Config,node) ||
                   SeamExhausted(boat.Seat,node) ||
                   !RidgeRoute(boat,source.X,source.Y))
                {
                    ReleaseTask(boat);
                    LeaveSkimmerBerth(boat,site);
                }
                else boat.State=Work.Gather;
                return;
            }
            var p=layout.Site(node);
            if(!layout.Active(Config,node) || SeamExhausted(boat.Seat,node))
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
