#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        private sealed partial class RidgeOpponent
        {
            // Sample the continuous shoreline nearest the working party. The
            // same exact shoreline and placement probes apply to every seat.
            private static List<ShoreSite> Beaches(RidgeCoast sea,int bank,int x,int y,bool dock)
            {
                var options=new List<ShoreSite>();
                int margin=dock ? sea.Pier.DockHalf : sea.Marine.LandingHalf;
                foreach(var edge in sea.Shores)
                {
                    if(edge.Region!=bank || edge.Length<2*margin) continue;
                    int along=(y-edge.Y)*edge.DX-(x-edge.X)*edge.DY;
                    int nearest=Math.Clamp(along,margin,edge.Length-margin);
                    // Include the worker's projection even if a regular sweep
                    // would miss it. Geometry decides which points fit.
                    void Offer(int a)
                    {
                        var p=edge.At(a);
                        ShoreSite site;
                        if(dock ? sea.TryDock(p.X,p.Y,out site) : sea.TryLanding(p.X,p.Y,out site))
                            options.Add(site);
                    }
                    Offer(nearest);
                    for(int a=margin;a<=edge.Length-margin;a+=margin) if(a!=nearest) Offer(a);
                }
                return options;
            }

            // Launch clearance uses the full slip, including its seaward
            // end. A report may reveal a ship there before the dock can.
            // Friendly ships yield separately and hidden ones are unknown.
            private static bool Blockaded(Decision plan,ShoreSite p) =>
                plan.Seen.Any(c=>RidgeStats.Marine(c.Kind) &&
                    RidgeFleet.InApproach(p,c.X,c.Y));

            private static bool OpenPort(Decision plan,Contact c) =>
                c.Kind==Hull.Dock && c.BuildTicks==0 && plan.View.Layout.Coast!.TryDock(c.X,c.Y,out var p,heading:c.WorldScale ? c.Heading : null) &&
                !Blockaded(plan,p);

            private static Contact? BeachWork(Decision plan,RidgeCoast sea,Contact[] workers,bool dock,
                bool funded,Func<int,Directive,bool> apply,out bool paid)
            {
                var v=plan.View;
                int homeBank=v.BankOf(v.Seat);
                paid=false;
                if(workers.Length<2 || plan.Team.Any(u=>u.State==Work.Fell)) return null;
                bool Eligible(Contact c)=>!c.Placement && c.WorkTicks==0 && c.Duty==Duty.Off && !c.RouteHeld &&
                    (c.State is Work.Idle or Work.Gather or Work.Move) && RidgeFelling.Ready(c) &&
                    (c.X<OriginX)==(homeBank==0);
                var crew=workers.Where(Eligible).OrderBy(c=>c.Y).ThenBy(c=>c.Id).FirstOrDefault();
                if(crew==null) return null;

                // Clear a reported wood only where it blocks usable shore.
                // Neither an unseen lot nor a hillside's solid rock qualifies.
                if(crew.Y<=sea.ShelfTop)
                {
                    for(int id=RidgeFeature.Fixed;id<v.Features.Length;id++)
                    {
                        if(!RidgeFelling.Visible(v,id) || RidgeFeature.Bank(id)!=homeBank) continue;
                        var wood=RidgeFeature.Woodlot(v.Layout,id);
                        if(wood.Y>sea.ShelfTop || Distance(crew,wood.X,wood.Y)>Squared(sea.Pier.ExitDistance))
                            continue;
                        bool OpensBeach(ShoreSite p)
                        {
                            var box=p.Bounds(-p.Pier.DryLength,0,p.Pier.SlipHalf);
                            foreach(var body in RidgeFeature.WoodlotBodies(v.Layout,id))
                                if(body.X+body.Width>=box.L && body.X-body.Width<=box.R &&
                                    body.Y+body.Depth>=box.T && body.Y-body.Depth<=box.B) return true;
                            return false;
                        }
                        if(!Beaches(sea,homeBank,wood.X,wood.Y,false).Any(OpensBeach)) continue;
                        var cut=RidgeFelling.Preview(v,crew.Id,id);
                        if(cut.Allowed && !plan.UnderFire(cut.X,cut.Y) &&
                            apply(v.Seat,new Directive(Maneuver.ClearSite,crew.Id,id))) return crew;
                    }
                }
                // Reopen the sea route if every completed slip is visibly
                // denied. Finish any funded alternative before claiming more.
                if(!funded || RidgeSiting.Ready(v,crew.Id,Hull.Dock).Length!=0) return null;
                if(dock && v.Units.Any(c=>c.Seat==v.Seat &&
                    (c.Placement && c.PlannedKind==Hull.Dock ||
                     c.Kind==Hull.Dock && (c.BuildTicks>0 || OpenPort(plan,c))))) return null;

                // Prefer short round trips to surveyed geology. Stocks on a
                // hidden shoal are never inputs to the choice of frontage.
                double Cost(ShoreSite p)
                {
                    double leg=double.PositiveInfinity;
                    for(int i=v.Layout.DrySites;i<v.Layout.SiteTotal;i++)
                    {
                        if(!v.Layout.Active(v.Config,i)) continue;
                        var s=v.Layout.Site(i);
                        leg=Math.Min(leg,Math.Sqrt(Squared(p.Exit.X-s.X)+Squared(p.Exit.Y-s.Y)));
                    }
                    return Math.Sqrt(Distance(crew,p.Service.X,p.Service.Y))+2*leg;
                }
                foreach(var p in Beaches(sea,homeBank,crew.X,crew.Y,true).OrderBy(Cost))
                {
                    int heading=v.Layout.WorldScale ? p.Heading : 0;
                    if(Blockaded(plan,p) || plan.UnderFire(p.Service.X,p.Service.Y) || plan.UnderFire(p.Berth.X,p.Berth.Y) ||
                        v.Layout.WorldScale && !RidgeFleet.CanLaunch(v.Layout,p,v.Seat) ||
                        RidgeSiting.Probe(v,crew.Id,Hull.Dock,p.X,p.Y,heading).Length!=0) continue;
                    if(!apply(v.Seat,new Directive(Maneuver.PlaceDock,crew.Id,p.X,p.Y,heading))) continue;
                    paid=true;
                    return crew;
                }
                return null;
            }

            private bool Shoal(DuelView v,int id)=>v.Layout.WetNode(id) && v.Layout.Active(v.Config,id) &&
                !exhausted[id] && (!v.Observed(id) || v.Remaining[id]>0);

            private Hull? OrderShip(Decision plan,Contact[] ours,Contact[] army,
                Func<int,Directive,bool> apply,out int reserve)
            {
                var v=plan.View;
                reserve=0;
                var roster=plan.Quote(v.ResearchSite);
                var dock=ours.FirstOrDefault(c=>c.Queued==0 && OpenPort(plan,c));
                if(dock==null || roster.Full) return null;
                bool Have(Hull k)=>roster.Strength(k)>0;
                Hull ship;
                if(!Have(Hull.Skimmer) && Enumerable.Range(v.Layout.DrySites,v.Layout.SiteTotal-v.Layout.DrySites)
                    .Any(i=>Shoal(v,i)))
                    ship=Hull.Skimmer;
                else if(!Have(Hull.Cutter)) ship=Hull.Cutter;
                else if(!Have(Hull.Ferry) && army.Count(c=>c.Kind==Hull.Patrol)>=2) ship=Hull.Ferry;
                else return null;
                var check=roster.Check(dock,ship);
                if(check==Standby.Budget && plan.Rare>=v.Config.RareCost(ship)) reserve=v.Config.Price(ship);
                return check==Standby.Ready &&
                    apply(v.Seat,new Directive(Maneuver.Train,dock.Id,(int)ship)) ? ship : (Hull?)null;
            }

            // Optional stops use only this seat's traffic. Keep dock mouths
            // open and let a loaded collector complete its final turn before
            // crossing it. Only friendly destinations are known to us.
            private static bool OpenStation(DuelView v,Contact boat,(int X,int Y) p,bool patrol=false)
            {
                foreach(var dock in v.Layout.Structures)
                    if(dock.Seat==v.Seat && RidgeSiting.TryShore(v.Layout,dock,out var site) &&
                        RidgeFleet.InApproach(site,p.X,p.Y)) return false;
                var path=RidgeFleet.Route(v.Layout,boat.X,boat.Y,p.X,p.Y,v.Seat);
                if(path==null || path.Count==0 ||
                    !patrol && !FrontierCampus.Safe(v,boat.Speed,boat.X,boat.Y,path)) return false;
                var first=path.Peek();
                foreach(var other in v.Units)
                {
                    if(other.Id==boat.Id || !RidgeStats.Marine(other.Kind)) continue;
                    if(Distance(other,p.X,p.Y)<Squared(v.Layout.Marine.Separation)) return false;
                    if(other.Seat!=v.Seat) continue;
                    if(Squared(other.TargetX-p.X)+Squared(other.TargetY-p.Y)<Squared(v.Layout.Marine.Separation))
                        return false;
                    if(other.Kind!=Hull.Skimmer || other.State!=Work.Return || other.Cargo<=0 ||
                        !RidgeFleet.TryBerth(v.Layout,other.TargetX,other.TargetY,out var slip) ||
                        !RidgeFleet.InApproach(slip,other.X,other.Y)) continue;
                    var mouth=slip.Exit;
                    if(!RidgeFleet.InApproach(slip,boat.X,boat.Y) &&
                        RidgeFleet.Obstructs(mouth.X,mouth.Y,boat.X,boat.Y,first.X,first.Y,v.Layout.Marine.Separation)) return false;
                }
                return true;
            }

            private static bool StepAside(DuelView v,Contact boat,ShoreSite site,Func<int,Directive,bool> apply)
            {
                foreach(var p in RidgeFleet.ExitOptions(site))
                {
                    if(!OpenStation(v,boat,p)) continue;
                    if(apply(v.Seat,new Directive(Maneuver.March,boat.Id,p.X,p.Y))) return true;
                    if(boat.Kind==Hull.Skimmer) return false;
                }
                return false;
            }

            // Automatic launch plans use only our installed slips and the
            // obstacles this seat can see. An explicit rally remains exact.
            private static bool AutomaticSlip(DuelView v,Contact dock,out ShoreSite site)
            {
                site=default;
                return dock.Kind==Hull.Dock && dock.BuildTicks==0 && !dock.HasRally &&
                    v.Layout.Coast!.TryDock(dock.X,dock.Y,out site,heading:dock.Heading);
            }

            private static bool WaitingLaunch(Decision plan,Contact dock,ShoreSite site) =>
                dock.State==Work.Blocked && dock.Queued>0 &&
                RidgeFleet.CanLaunch(plan.View.Layout,site,plan.View.Seat) && !Blockaded(plan,site);

            // A short haul can stay inside the lane for every tick of the
            // round trip. An idle hull can block it even without a source.
            // Give each one safe attempt before selecting any new work.
            private static bool ClearPaidSlip(Decision plan,Contact boat,Func<int,Directive,bool> apply)
            {
                var v=plan.View;
                if(!v.Layout.WorldScale || boat.State is not (Work.Gather or Work.Idle)) return false;
                foreach(var dock in plan.Facilities)
                {
                    if(dock.State!=Work.Blocked || !AutomaticSlip(v,dock,out var site) ||
                        !RidgeFleet.InApproach(site,boat.X,boat.Y) || !WaitingLaunch(plan,dock,site)) continue;
                    if(boat.State==Work.Gather)
                    {
                        if(!v.Layout.WetNode(boat.NodeId)) continue;
                        var source=v.Layout.Site(boat.NodeId);
                        if(!RidgeFleet.InApproach(site,source.X,source.Y)) continue;
                    }
                    StepAside(v,boat,site,apply);
                    return true;
                }
                return false;
            }

            private static bool LeaveSlipClear(Decision plan,Contact boat,int node)
            {
                var v=plan.View;
                if(!v.Layout.WorldScale || !v.Layout.WetNode(node)) return false;
                var source=v.Layout.Site(node);
                foreach(var dock in plan.Facilities)
                {
                    if(!AutomaticSlip(v,dock,out var site) || !RidgeFleet.InApproach(site,source.X,source.Y)) continue;
                    // Keep a waiting collector clear through consecutive
                    // launches if it cannot even reach ore before the
                    // next paid departure. Use the accepted deployment.
                    if(dock.State==Work.Train && dock.Queued>0 && boat.State==Work.Idle &&
                        !RidgeFleet.InApproach(site,boat.X,boat.Y))
                    {
                        int release=dock.QueueTicks>0 ? dock.QueueTicks+dock.Jobs[0].DeployTicks : dock.DeployTicks;
                        if(Math.Sqrt(Distance(boat,source.X,source.Y))*Rate>(double)boat.Speed*release &&
                            RidgeFleet.CanLaunch(v.Layout,site,v.Seat) && !Blockaded(plan,site)) return true;
                    }
                    if(WaitingLaunch(plan,dock,site) || plan.Team.Any(c=>c.Id!=boat.Id && RidgeStats.Marine(c.Kind) &&
                        c.State==Work.Move && RidgeFleet.InApproach(site,c.X,c.Y))) return true;
                }
                return false;
            }

            // A launch or landing under way belongs to the movement system.
            // Only an idle hull actually obstructing a friendly slip yields.
            private static bool YieldBerth(DuelView v,Contact boat,Func<int,Directive,bool> apply)
            {
                if(boat.State!=Work.Idle) return false;
                foreach(var dock in v.Layout.Structures)
                {
                    if(dock.Seat!=v.Seat || !RidgeSiting.TryShore(v.Layout,dock,out var site) ||
                        !RidgeFleet.InApproach(site,boat.X,boat.Y)) continue;
                    if(StepAside(v,boat,site,apply)) return true;
                }
                return false;
            }

            // Only the range to a target depends on the Cutter. Keep the
            // highest priority group in report order, including equal ranges.
            private enum FleetPriority { LoadedTraffic, Cutter, Shipping }

            private static List<Contact> FleetTargets(Decision plan)
            {
                var targets=new List<Contact>();
                var best=FleetPriority.Shipping;
                foreach(var foe in plan.Seen)
                {
                    ClassifiedTarget();
                    var victim=foe.FiringAt>0 ? plan.Own(foe.FiringAt) : null;
                    FleetPriority rank;
                    if(victim is { Kind: Hull.Skimmer, Cargo: >0 } ||
                        victim is { Kind: Hull.Ferry } && plan.Occupants.Contains(victim.Id))
                        rank=FleetPriority.LoadedTraffic;
                    else if(foe.Kind==Hull.Cutter) rank=FleetPriority.Cutter;
                    else if(RidgeStats.Marine(foe.Kind) || foe.Kind==Hull.Dock) rank=FleetPriority.Shipping;
                    else continue;
                    if(rank>best) continue;
                    if(rank<best) { targets.Clear(); best=rank; }
                    targets.Add(foe);
                }
                return targets;
            }

            private Contact? FleetOrders(Decision plan,RidgeCoast sea,Contact[] army,Func<int,Directive,bool> apply)
            {
                var v=plan.View;
                Contact? passenger=null;
                List<Contact>? targets=null;
                foreach(var boat in plan.Team)
                {
                    if(boat.Kind==Hull.Ferry)
                    {
                        if(passenger==null && (boat.State==Work.Idle || boat.State==Work.Land &&
                            RidgeFleet.TryRamp(v.Layout,boat.TargetX,boat.TargetY,out var target) &&
                            LandingDenied(plan,boat,target)))
                            passenger=Transfer(plan,sea,boat,army,apply);
                        continue;
                    }
                    if(boat.Kind is not (Hull.Cutter or Hull.Skimmer)) continue;
                    bool patrol=boat.Kind==Hull.Cutter;
                    if(patrol)
                    {
                        Contact? foe=null;
                        long nearest=long.MaxValue;
                        foreach(var candidate in targets??=FleetTargets(plan))
                        {
                            long distance=Distance(boat,candidate.X,candidate.Y);
                            if(foe!=null && distance>=nearest) continue;
                            foe=candidate;
                            nearest=distance;
                        }
                        if(foe!=null && (boat.AttackId==foe.Id ||
                            apply(v.Seat,new Directive(Maneuver.Attack,boat.Id,foe.Id)))) continue;
                        if(YieldBerth(v,boat,apply)) continue;
                    }
                    else
                    {
                        if(!plan.Dock || boat.Cargo>0 || boat.State==Work.Return || boat.WorkTicks>0 ||
                            boat.RouteHeld || boat.HoldPost || boat.Flags!=OrderFlags.None || boat.OrderInputs.Length!=0 ||
                            ClearPaidSlip(plan,boat,apply)) continue;
                    }
                    if(boat.State is not (Work.Move or Work.Idle)) continue;

                    // March to survey. Only the actual observed balance can
                    // justify Gather. Cutter sweeps continue after depletion.
                    var nodes=Enumerable.Range(v.Layout.DrySites,v.Layout.SiteTotal-v.Layout.DrySites)
                        .Where(i=>patrol ? v.Layout.WetNode(i) : Shoal(v,i))
                        .OrderBy(i=>patrol ? v.Layout.Site(i).Seat==v.BankOf(v.Seat) : !v.Observed(i))
                        .ThenBy(i=>Distance(boat,v.Layout.Site(i).X,v.Layout.Site(i).Y));
                    foreach(int id in nodes)
                    {
                        var p=v.Layout.Site(id);
                        if(!patrol && plan.UnderFire(p.X,p.Y)) continue;
                        if(!patrol && LeaveSlipClear(plan,boat,id)) break;
                        if(!patrol && v.Observed(id))
                        {
                            if(apply(v.Seat,new Directive(Maneuver.Gather,boat.Id,id))) break;
                            continue;
                        }
                        if(boat.State==Work.Move) break;
                        if(Distance(boat,p.X,p.Y)<=Squared(sea.Marine.HullRadius)) continue;
                        if(patrol && (plan.Harvesting(id) ||
                            !OpenStation(v,boat,(p.X,p.Y),patrol:true))) continue;
                        if(apply(v.Seat,new Directive(Maneuver.March,boat.Id,p.X,p.Y))) break;
                    }
                }
                return passenger;
            }

            // A clear landing order can become unsafe as new contacts appear.
            // Look at both the hull's stop and the passenger's step ashore.
            private static bool LandingDenied(Decision plan,Contact ferry,ShoreSite p)
            {
                var v=plan.View;
                var berth=p.LandingBerth;
                var exit=p.Landing;
                if(!RidgeFleet.TryLanding(v.Layout,p.X,p.Y,out _) ||
                    plan.UnderFire(exit.X,exit.Y) || plan.UnderFire(berth.X,berth.Y)) return true;
                foreach(var other in v.Units)
                {
                    if(other.Id==ferry.Id || !RidgeStats.Mobile(other.Kind)) continue;
                    if(RidgeStats.Marine(other.Kind))
                    {
                        if(Distance(other,berth.X,berth.Y)<Squared(v.Layout.Marine.Separation)) return true;
                    }
                    else
                    {
                        long d=Distance(other,exit.X,exit.Y);
                        if(other.Seat!=v.Seat && d<Squared(Gap(Hull.Patrol,other.Kind,v.Layout.Scale))) return true;
                        foreach(var kind in plan.Occupants[ferry.Id])
                            if(d<Squared(Gap(kind,other.Kind,v.Layout.Scale))) return true;
                    }
                }
                return false;
            }

            // Sail only after the passenger has actually boarded. A landing
            // is a raid on public geography. Only current sightings can turn
            // it into an attack on a particular actor.
            private static Contact? Transfer(Decision plan,RidgeCoast sea,Contact ferry,
                Contact[] army,Func<int,Directive,bool> apply)
            {
                var v=plan.View;
                if(plan.Boarding(ferry.Id)) return null;
                bool loaded=plan.Occupants.Contains(ferry.Id);
                if(!loaded && YieldBerth(v,ferry,apply)) return null;
                bool moored=RidgeFleet.TryRamp(v.Layout,ferry.X,ferry.Y,out var here);
                int homeBank=v.BankOf(v.Seat);
                int bank=loaded ? 1-homeBank : homeBank;
                if(loaded && moored && here.Region==bank && !ferry.BlockedExit) return null;
                var guard=army.Where(c=>c.Kind==Hull.Patrol && (c.X<OriginX)==(homeBank==0) &&
                    c.EscortId==0 && c.State is Work.Idle or Work.Move)
                    .OrderBy(c=>Distance(c,ferry.X,ferry.Y)).FirstOrDefault();
                if(!loaded)
                {
                    if(guard==null || army.Count(c=>c.Kind==Hull.Patrol && (c.X<OriginX)==(homeBank==0))<2)
                        return null;
                    if(moored && here.Region==bank && !plan.UnderFire(here.Landing.X,here.Landing.Y) &&
                        apply(v.Seat,new Directive(Maneuver.Shelter,guard.Id,ferry.Id))) return guard;
                }
                int x=loaded ? ferry.X : guard!.X, y=loaded ? ferry.Y : guard!.Y;
                foreach(var p in Beaches(sea,bank,x,y,false).OrderBy(s=>Squared(s.X-x)+Squared(s.Y-y)))
                {
                    var exit=p.Landing;
                    if(LandingDenied(plan,ferry,p) ||
                        moored && Distance(ferry,p.LandingBerth.X,p.LandingBerth.Y)<Squared(p.Marine.LandingHalf))
                        continue;
                    if(!loaded && FieldRoute(x,y,exit.X,exit.Y,v.Layout)==null) continue;
                    if(!OpenStation(v,ferry,p.LandingBerth)) continue;
                    if(apply(v.Seat,new Directive(Maneuver.Land,ferry.Id,p.X,p.Y))) return null;
                }
                if(ferry.State==Work.Land) apply(v.Seat,new Directive(Maneuver.Stop,ferry.Id));
                return null;
            }
        }
    }
}
