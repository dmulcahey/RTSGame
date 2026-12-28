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
            // Launch clearance uses the full slip, including its seaward
            // end. A report may reveal a ship there before the dock can.
            // Friendly ships yield separately and hidden ones are unknown.
            private static bool Blockaded(Decision plan,ShoreSite p) =>
                plan.Seen.Any(c=>RidgeStats.Marine(c.Kind) &&
                    RidgeFleet.InApproach(p,c.X,c.Y));

            private static bool OpenPort(Decision plan,Contact c) =>
                c.Kind==Hull.Dock && c.BuildTicks==0 && plan.View.Layout.Coast.TryDock(c.X,c.Y,out var p,heading:c.Heading) &&
                !Blockaded(plan,p);

            // A dry apron is not a reason to price a kilometre-long trip
            // from every worker to a detached district. Bid on a mainland
            // connection, a local crew or a directly supported approach.
            // This is AI policy. Orders still use the full live path.
            private static bool DockApproach(RidgeMap map,int bank,Contact hand,(int X,int Y) q)
            {
                if(!RidgeConvoy.Fits(map,Hull.Worker,q.X,q.Y) ||
                    map.ConvoyWalls(Hull.Worker).Portals?.Disconnected(map,hand.X,hand.Y,q.X,q.Y)==true)
                    return false;
                return ShoreBid(map,bank,hand,q);
            }

            private static bool ShoreBid(RidgeMap map,int bank,Contact hand,(int X,int Y) q)
            {
                if(Distance(hand,q.X,q.Y)<=Squared(hand.Speed*LocalHaulSeconds)) return true;
                if(map.MainlandAccess(bank,q.X,q.Y) && map.MainlandAccess(bank,hand.X,hand.Y)) return true;
                return RidgeConvoy.Clear(map,hand.Kind,hand.X,hand.Y,q.X,q.Y);
            }

            private static Contact? BeachWork(Decision plan,RidgeCoast sea,Contact[] workers,bool dock,
                bool funded,Func<int,Directive,bool> apply,out bool paid)
            {
                var v=plan.View;
                int homeBank=v.BankOf(v.Seat);
                paid=false;
                if(workers.Length<2 || plan.Team.Any(u=>u.State==Work.Fell)) return null;
                bool Eligible(Contact c)=>!c.Placement && c.WorkTicks==0 && c.Duty==Duty.Off && !c.RouteHeld &&
                    (c.State is Work.Idle or Work.Gather or Work.Move) && RidgeFelling.Ready(c) &&
                    (c.X<v.Layout.MainCourse(c.Y))==(homeBank==0);
                // A shore may wrap around the south or east of a crew.
                // Clear only a reported stand on the actual rotated apron.
                var hands=workers.Where(Eligible).OrderBy(c=>c.Id).ToArray();
                if(hands.Length==0) return null;
                for(int id=RidgeFeature.Fixed;id<v.Features.Length;id++)
                {
                    if(!RidgeFelling.Visible(v,id) || RidgeFeature.Bank(id)!=homeBank) continue;
                    var wood=RidgeFeature.Woodlot(v.Layout,id);
                    var hand=hands[0];
                    foreach(var other in hands)
                        if(Distance(other,wood.X,wood.Y)<Distance(hand,wood.X,wood.Y)) hand=other;
                    if(Distance(hand,wood.X,wood.Y)>Squared(sea.Pier.ExitDistance)) continue;
                    bool OpensBeach(ShoreSite p)
                    {
                        var apron=p.Strip(-p.Pier.DryLength,0,p.Pier.SlipHalf);
                        foreach(var body in RidgeFeature.WoodlotBodies(v.Layout,id))
                            if(apron.OverlapsBox(body.X-body.Width,body.Y-body.Depth,
                                body.X+body.Width,body.Y+body.Depth)) return true;
                        return false;
                    }
                    if(!sea.Beaches(homeBank,wood.X,wood.Y,false).Any(OpensBeach)) continue;
                    var cut=RidgeFelling.Preview(v,hand.Id,id);
                    if(cut.Allowed && !plan.UnderFire(cut.X,cut.Y) &&
                        apply(v.Seat,new Directive(Maneuver.ClearSite,hand.Id,id))) return hand;
                }
                // Reopen the sea route if every completed slip is visibly
                // denied. Finish any funded alternative before claiming more.
                if(!funded || dock && v.Units.Any(c=>c.Seat==v.Seat &&
                    (c.Placement && c.PlannedKind==Hull.Dock ||
                     c.Kind==Hull.Dock && (c.BuildTicks>0 || OpenPort(plan,c))))) return null;
                var crew=hands.FirstOrDefault(c=>RidgeSiting.Ready(v,c.Id,Hull.Dock).Length==0);
                if(crew==null) return null;

                var map=v.Layout;
                var choices=new List<(ShoreSite Pier,RidgeSite Lot,double Cost)>();
                int load=Math.Max(1,v.Config.SkimmerLoad);
                int trips=(v.Config.Price(Hull.Dock)+v.Config.Price(Hull.Skimmer)+load-1)/load;
                foreach(var p in sea.Beaches(homeBank,crew.X,crew.Y,true))
                {
                    if(Blockaded(plan,p) || plan.UnderFire(p.Service.X,p.Service.Y) || plan.UnderFire(p.Berth.X,p.Berth.Y) ||
                        !RidgeFleet.CanLaunch(map,p,v.Seat) ||
                        RidgeSiting.Probe(v,crew.Id,Hull.Dock,p.X,p.Y,p.Heading).Length!=0) continue;
                    var lot=RidgeSiting.Site(map,0,v.Seat,Hull.Dock,p.X,p.Y,p.Heading,homeBank);
                    if(!RidgeSiting.WorkFaces(map,lot).Any(q=>hands.Any(h=>DockApproach(map,homeBank,h,q)))) continue;
                    var near=hands.Min(c=>Distance(c,p.Service.X,p.Service.Y));
                    // Price a builder's one-way approach and enough return
                    // trips to repay a dock and collector. Use public geology,
                    // never hidden stocks. A slip can cover its nearest shoal.
                    double leg=double.PositiveInfinity;
                    for(int i=map.DrySites;i<map.SiteTotal;i++)
                    {
                        if(!map.Active(v.Config,i)) continue;
                        var s=map.Site(i);
                        if(lot.Distance(s.X,s.Y)<=map.Marine.HullRadius) continue;
                        leg=Math.Min(leg,Math.Sqrt(Squared(p.Exit.X-s.X)+Squared(p.Exit.Y-s.Y)));
                    }
                    double cost=Math.Sqrt(near)/crew.Speed;
                    if(!double.IsPositiveInfinity(leg)) cost+=2*trips*leg/v.Config.Speed(Hull.Skimmer,v.Own);
                    choices.Add((p,lot,cost));
                }
                foreach(var choice in choices.OrderBy(c=>c.Cost))
                {
                    var p=choice.Pier;
                    foreach(var builder in hands.OrderBy(c=>Distance(c,p.Service.X,p.Service.Y)))
                    {
                        if(builder!=crew && RidgeSiting.Probe(v,builder.Id,Hull.Dock,p.X,p.Y,p.Heading).Length!=0)
                            continue;
                        if(!RidgeSiting.WorkFaces(map,choice.Lot).Any(q=>
                            DockApproach(map,homeBank,builder,q) &&
                            FieldRoute(builder.X,builder.Y,q.X,q.Y,map)!=null)) continue;
                        if(!apply(v.Seat,new Directive(Maneuver.PlaceDock,builder.Id,p.X,p.Y,p.Heading))) continue;
                        paid=true;
                        return builder;
                    }
                }
                return null;
            }

            private bool Shoal(DuelView v,int id)=>v.Layout.WetNode(id) && v.Layout.Active(v.Config,id) &&
                !exhausted[id] && (!v.Observed(id) || v.Remaining[id]>0);

            private static bool LaunchingDock(Contact c) => c.Kind==Hull.Dock &&
                c.GridMode!=RidgeGrid.Suspended && !c.Detail.Offline;

            private Hull? OrderShip(Decision plan,Contact[] ours,Contact[] army,
                Func<int,Directive,bool> apply,out int reserve)
            {
                var v=plan.View;
                reserve=0;
                var roster=plan.Quote(v.ResearchSite);
                var dock=ours.FirstOrDefault(c=>LaunchingDock(c) && c.Queued==0 && OpenPort(plan,c));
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
                    v.Layout.Coast.TryDock(dock.X,dock.Y,out site,heading:dock.Heading);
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
                if(boat.State is not (Work.Gather or Work.Idle)) return false;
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
                if(!v.Layout.WetNode(node)) return false;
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

            private static bool OnBank(RidgeMap map,int bank,int x,int y)=>
                (x<map.MainCourse(y))==(bank==0);

            // A surveyed lip can belong to a headland that bends back
            // over the channel, or perch on a shelf too small to leave.
            // Use this seat's terrain and actual passenger envelopes.
            private static bool CanDisperse(Decision plan,Contact ferry,ShoreSite p)
            {
                var map=plan.View.Layout;
                var lip=p.Landing;
                if(!OnBank(map,p.Region,lip.X,lip.Y)) return false;
                if(!plan.Occupants.Contains(ferry.Id))
                    return RidgeConvoy.Fits(map,Hull.Patrol,lip.X,lip.Y);
                var riders=plan.Occupants[ferry.Id];
                foreach(var kind in riders)
                {
                    if(!RidgeConvoy.Fits(map,kind,lip.X,lip.Y)) return false;
                    int gap=map.Scale.Gap(kind,kind);
                    foreach(var other in riders) gap=Math.Max(gap,map.Scale.Gap(kind,other));
                    bool Clear(int along,int across)
                    {
                        var q=p.At(-p.Step-along,across);
                        return OnBank(map,p.Region,q.X,q.Y) &&
                            RidgeConvoy.Clear(map,kind,lip.X,lip.Y,q.X,q.Y);
                    }
                    if(!RidgeGangway.Disperse(gap,riders.Count()-1,Clear)) return false;
                }
                return true;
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
                var guard=army.Where(c=>c.Kind==Hull.Patrol && OnBank(v.Layout,homeBank,c.X,c.Y) &&
                    c.EscortId==0 && c.State is Work.Idle or Work.Move)
                    .OrderBy(c=>Distance(c,ferry.X,ferry.Y)).FirstOrDefault();
                if(!loaded)
                {
                    if(guard==null || army.Count(c=>c.Kind==Hull.Patrol && OnBank(v.Layout,homeBank,c.X,c.Y))<2)
                        return null;
                    if(moored && here.Region==bank && CanDisperse(plan,ferry,here) &&
                        !plan.UnderFire(here.Landing.X,here.Landing.Y) &&
                        apply(v.Seat,new Directive(Maneuver.Shelter,guard.Id,ferry.Id))) return guard;
                }
                int x=loaded ? ferry.X : guard!.X, y=loaded ? ferry.Y : guard!.Y;
                // A local island crew can board without a mainland route.
                // For a long pickup, first look for a dry approach to the
                // ramp in this patrol's sight radius. The coarse mainland
                // grid can touch water at the landing itself. Its distance
                // is a ranking hint only, never permission or a rejection.
                int reach=RidgeAdvance.Sight(v,Hull.Patrol);
                int Approach(ShoreSite p)
                {
                    if(loaded)
                    {
                        // Favour the surveyed mainland. Some coasts are
                        // separated from the district by a mountain belt.
                        // Prefer room for a patrol to advance one sight
                        // radius inland, then half, over a stranded lip.
                        var map=v.Layout;
                        var lip=p.Landing;
                        if(map.MainlandAccess(bank,lip.X,lip.Y)) return 0;
                        if(!OnBank(map,bank,lip.X,lip.Y)) return int.MaxValue;
                        bool Advance(int depth)
                        {
                            bool Open(int side)
                            {
                                var q=p.At(-p.Step-depth,side);
                                return OnBank(map,bank,q.X,q.Y) &&
                                    RidgeConvoy.Clear(map,Hull.Patrol,lip.X,lip.Y,q.X,q.Y);
                            }
                            return Open(0) || Open(depth) || Open(-depth);
                        }
                        return Advance(reach) ? 1 : Advance(reach/2) ? 2 : int.MaxValue;
                    }
                    if(Distance(guard!,p.Landing.X,p.Landing.Y)<=Squared(reach)) return 0;
                    for(int r=RidgeMap.AccessPitch;r<=reach;r+=RidgeMap.AccessPitch)
                    {
                        var q=p.At(-p.Step-r);
                        if(v.Layout.MainlandAccess(bank,q.X,q.Y)) return r;
                    }
                    return int.MaxValue;
                }
                // Include both legs of an empty ferry pickup. A nearby
                // straight-line walk may need a voyage around the cape.
                double Trip(ShoreSite p)=>loaded ? Squared(p.X-x)+Squared(p.Y-y) :
                    Math.Sqrt(Distance(guard!,p.Landing.X,p.Landing.Y))/v.Config.Speed(Hull.Patrol,v.Own) +
                    Math.Sqrt(Distance(ferry,p.LandingBerth.X,p.LandingBerth.Y))/v.Config.Speed(Hull.Ferry,v.Own);
                foreach(var (p,rank) in sea.Beaches(bank,x,y,false)
                    .Select(p=>(Pier:p,Rank:Approach(p))).OrderBy(c=>c.Rank).ThenBy(c=>Trip(c.Pier)))
                {
                    var exit=p.Landing;
                    // Rank and vet new goals. A deliberate landing already
                    // underway still changes only for a genuine obstruction.
                    if(LandingDenied(plan,ferry,p) || !CanDisperse(plan,ferry,p) ||
                        moored && Distance(ferry,p.LandingBerth.X,p.LandingBerth.Y)<Squared(p.Marine.LandingHalf))
                        continue;
                    // Without a nearby mainland approach, price a pickup
                    // like a dock crew. Avoid a full cross-map search for
                    // every isolated ramp. A bid still needs a real route.
                    if(!loaded && (rank==int.MaxValue && !ShoreBid(v.Layout,bank,guard!,exit) ||
                        FieldRoute(x,y,exit.X,exit.Y,v.Layout,guard!.Kind)==null)) continue;
                    if(!OpenStation(v,ferry,p.LandingBerth)) continue;
                    if(apply(v.Seat,new Directive(Maneuver.Land,ferry.Id,p.X,p.Y))) return null;
                }
                if(ferry.State==Work.Land) apply(v.Seat,new Directive(Maneuver.Stop,ferry.Id));
                return null;
            }
        }
    }
}
