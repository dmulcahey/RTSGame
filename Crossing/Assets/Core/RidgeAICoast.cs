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
            private static bool DockFace(RidgeMap map,Contact hand,(int X,int Y) q)=>
                RidgeConvoy.Fits(map,Hull.Worker,q.X,q.Y) &&
                map.ConvoyWalls(Hull.Worker).Portals?.Disconnected(map,hand.X,hand.Y,q.X,q.Y)!=true;

            private static bool DockApproach(RidgeMap map,int home,Contact hand,(int X,int Y) q)=>
                DockFace(map,hand,q) && ShoreBid(map,home,hand,q);

            // The mainland survey can miss a winding passage over a
            // headland. Shortlist a face only if a worker can walk a
            // pier length straight inland or along either flank. A small
            // cliff pocket can fit a worker yet have no approach at all.
            private static bool DockLane(RidgeMap map,ShoreSite p,(int X,int Y) q)
            {
                int reach=p.Pier.DryLength+p.Pier.WetLength;
                bool Open((int X,int Y) end)=>
                    RidgeConvoy.Clear(map,Hull.Worker,q.X,q.Y,q.X+end.X-p.X,q.Y+end.Y-p.Y);
                return Open(p.At(-reach)) || Open(p.At(0,reach)) || Open(p.At(0,-reach));
            }

            private static bool ShoreBid(RidgeMap map,int home,Contact hand,(int X,int Y) q)
            {
                if(Distance(hand,q.X,q.Y)<=Squared(hand.Speed*LocalHaulSeconds)) return true;
                if(map.MainlandAccess(home,q.X,q.Y) && map.MainlandAccess(home,hand.X,hand.Y)) return true;
                return RidgeConvoy.Clear(map,hand.Kind,hand.X,hand.Y,q.X,q.Y);
            }

            private static bool OpenLanding(Decision plan,Contact hand,int id,List<ShoreSite> landings,
                Func<int,Directive,bool> apply)
            {
                var v=plan.View;
                foreach(var p in landings)
                {
                    var apron=p.Strip(-p.Pier.DryLength,0,p.Pier.SlipHalf);
                    foreach(var body in RidgeFeature.WoodlotBodies(v.Layout,id))
                    {
                        if(!apron.OverlapsBox(body.X-body.Width,body.Y-body.Depth,
                            body.X+body.Width,body.Y+body.Depth)) continue;
                        var cut=RidgeFelling.Preview(v,hand.Id,id);
                        return cut.Allowed && !plan.UnderFire(cut.X,cut.Y) &&
                            apply(v.Seat,new Directive(Maneuver.ClearSite,hand.Id,id));
                    }
                }
                return false;
            }

            private static Contact? BeachWork(Decision plan,RidgeCoast sea,Contact[] workers,bool dock,
                bool funded,Func<int,Directive,bool> apply,out bool paid)
            {
                var v=plan.View;
                paid=false;
                if(workers.Length<2 || plan.Team.Any(u=>u.State==Work.Fell)) return null;
                bool Eligible(Contact c)=>!c.Placement && c.WorkTicks==0 && c.Duty==Duty.Off && !c.RouteHeld &&
                    (c.State is Work.Idle or Work.Gather or Work.Move) && RidgeFelling.Ready(c);
                // A shore may wrap around the south or east of a crew.
                // Clear only a reported stand on the actual rotated apron.
                var hands=workers.Where(Eligible).OrderBy(c=>c.Id).ToArray();
                if(hands.Length==0) return null;
                for(int id=RidgeFeature.Fixed;id<RidgeFeature.WoodLimit && id<v.Features.Length;id++)
                {
                    if(!RidgeFelling.Visible(v,id)) continue;
                    var wood=RidgeFeature.Woodlot(v.Layout,id);
                    var hand=hands[0];
                    foreach(var other in hands)
                        if(Distance(other,wood.X,wood.Y)<Distance(hand,wood.X,wood.Y)) hand=other;
                    if(Distance(hand,wood.X,wood.Y)>Squared(sea.Pier.ExitDistance)) continue;
                    if(OpenLanding(plan,hand,id,sea.Beaches(wood.X,wood.Y,false),apply)) return hand;
                }
                // Reopen the sea route if every completed slip is visibly
                // denied. Finish any funded alternative before claiming more.
                if(!funded || dock && v.Units.Any(c=>c.Seat==v.Seat &&
                    (c.Placement && c.PlannedKind==Hull.Dock ||
                     c.Kind==Hull.Dock && (c.BuildTicks>0 || OpenPort(plan,c))))) return null;
                var crew=hands.FirstOrDefault(c=>RidgeSiting.Ready(v,c.Id,Hull.Dock).Length==0);
                if(crew==null) return null;
                return BidDock(plan,sea.Beaches(crew.X,crew.Y,true),hands,crew,dock,apply,out paid);
            }

            // Probe the directed last leg to the gangway, including side
            // approaches. A distant patch of flat land across a bluff is
            // not a connection. A real order still needs the complete path.
            private static int PickupApproach(RidgeMap map,int home,ShoreSite site,int reach,
                out (int X,int Y) turn)
            {
                var foot=site.Landing;
                turn=foot;
                if(map.MainlandAccess(home,foot.X,foot.Y)) return 0;
                for(int r=RidgeMap.AccessPitch;r<=reach;r+=RidgeMap.AccessPitch)
                for(int side=-2;side<=2;side++)
                {
                    var q=site.At(-site.Step-r,side*r/2);
                    if(!map.MainlandAccess(home,q.X,q.Y) ||
                        !RidgeConvoy.Clear(map,Hull.Patrol,q.X,q.Y,foot.X,foot.Y)) continue;
                    turn=q;
                    return r;
                }
                return int.MaxValue;
            }

            private static IEnumerable<(int X,int Y)> DockBidFaces(DuelView view,RidgeSite lot)
            {
                foreach(var p in RidgeSiting.WorkFaces(view.Layout,lot)) yield return p;
                foreach(var p in RidgeSiting.InspectionFaces(new RuleQuery(view),view.Layout,lot))
                    yield return p;
            }

            private static Contact? BidDock(Decision plan,List<ShoreSite> sites,Contact[] hands,Contact crew,
                bool dock,Func<int,Directive,bool> apply,out bool paid)
            {
                paid=false;
                var v=plan.View;
                int home=v.HomePad;
                var map=v.Layout;
                // The first port opens the fleet and earns the first
                // receipt. Price one real worker approach and one return,
                // not several theoretical loads before commissioning.
                // A replacement retains the commercial payback horizon.
                int load=Math.Max(1,v.Config.SkimmerLoad);
                int trips=dock ? (v.Config.Price(Hull.Dock)+v.Config.Price(Hull.Skimmer)+load-1)/load : 1;
                var prospects=WaterGoals(v);
                var choices=new List<(ShoreSite Pier,RidgeSite Lot,double Haul,double Bid)>();
                List<(ShoreSite Pier,RidgeSite Lot)>? fringe=null;
                bool Available(ShoreSite p,RidgeSite lot)=>
                    !Blockaded(plan,p) && !plan.UnderFire(p.Service.X,p.Service.Y) &&
                    !plan.UnderFire(p.Berth.X,p.Berth.Y) &&
                    RidgeFleet.CanLaunch(RidgeSiting.ForPlacement(v,lot),p,v.Seat) &&
                    RidgeSiting.Probe(v,crew.Id,Hull.Dock,p.X,p.Y,p.Heading).Length==0;
                foreach(var p in sites)
                {
                    var lot=RidgeSiting.Site(map,0,v.Seat,Hull.Dock,p.X,p.Y,p.Heading);
                    if(!Available(p,lot)) continue;
                    if(DockBidFaces(v,lot).Any(q=>hands.Any(h=>DockApproach(map,home,h,q))))
                        Price(p,lot);
                    else (fringe??=new()).Add((p,lot));
                }
                // A discovered seam may clip the last bank-normal apron.
                // Quote a new bearing at the same lip only for a local crew
                // with a clear approach. An existing paid job never moves.
                if(choices.Count==0 && fringe==null)
                {
                    long near=Squared(RidgeAdvance.Sight(v,Hull.Worker));
                    foreach(var p in sites)
                    {
                        if(!hands.Any(h=>Distance(h,p.Service.X,p.Service.Y)<=near)) continue;
                        var prior=RidgeSiting.Site(map,0,v.Seat,Hull.Dock,p.X,p.Y,p.Heading);
                        if(!v.DepositOverlaps(prior)) continue;
                        foreach(var turned in RidgeSiting.ObliqueDocks(map,p))
                        {
                            var lot=RidgeSiting.Site(map,0,v.Seat,Hull.Dock,turned.X,turned.Y,turned.Heading);
                            if(!Available(turned,lot) || !DockBidFaces(v,lot).Any(q=>hands.Any(h=>
                                DockFace(map,h,q) && RidgeConvoy.Clear(map,Hull.Worker,h.X,h.Y,q.X,q.Y)))) continue;
                            Price(turned,lot);
                            break;
                        }
                        if(choices.Count!=0) break;
                    }
                }
                void Price(ShoreSite p,RidgeSite lot)
                {
                    double leg=double.PositiveInfinity;
                    foreach(var s in prospects)
                    {
                        if(v.KnownSeam(s.Id) && v.Remaining[s.Id]==0 ||
                            lot.Distance(s.X,s.Y)<=map.Marine.HullRadius) continue;
                        leg=Math.Min(leg,Math.Sqrt(Squared(p.Exit.X-s.X)+Squared(p.Exit.Y-s.Y)));
                    }
                    double haul=double.IsPositiveInfinity(leg) ? 0 : 2*trips*leg/v.Config.Speed(Hull.Skimmer,v.Own);
                    double walk=hands.Min(h=>(double)lot.Distance(h.X,h.Y)/h.Speed);
                    choices.Add((p,lot,haul,walk+haul));
                }
                // A survey connection is a hint, not a path to every
                // work face. Keep all direct offers and rotate the unresolved
                // detours through sites, workers and stands on later decisions.
                // A failed quote neither closes the site nor spends any stock.
                var bids=new List<(ShoreSite Pier,Contact Hand,double Walk,double Delivery)>();
                double fastest=double.PositiveInfinity;
                bool outside=choices.Count==0;
                var pending=new List<(ShoreSite Pier,RidgeSite Lot,double Haul,double Bid)>();
                foreach(var choice in choices.OrderBy(c=>c.Bid))
                {
                    if(choice.Bid>fastest) break;
                    var p=choice.Pier;
                    var faces=DockBidFaces(v,choice.Lot).ToArray();
                    int before=bids.Count;
                    foreach(var builder in hands.OrderBy(c=>Distance(c,p.Service.X,p.Service.Y)))
                    {
                        if(builder!=crew && RidgeSiting.Probe(v,builder.Id,Hull.Dock,p.X,p.Y,p.Heading).Length!=0)
                            continue;
                        foreach(var q in faces)
                        {
                            if(!RidgeConvoy.Clear(map,Hull.Worker,builder.X,builder.Y,q.X,q.Y) ||
                                !DockFace(map,builder,q)) continue;
                            double walk=Math.Sqrt(Distance(builder,q.X,q.Y))/builder.Speed;
                            bids.Add((p,builder,walk,walk+choice.Haul));
                            fastest=Math.Min(fastest,walk+choice.Haul);
                            break;
                        }
                        if(bids.Count>before) break;
                    }
                    if(bids.Count==before) pending.Add(choice);
                }
                if(bids.Count==0 && fringe!=null)
                {
                    choices.Clear();
                    foreach(var (pier,lot) in fringe)
                        if(DockBidFaces(v,lot).Any(q=>DockLane(map,pier,q))) Price(pier,lot);
                    pending.AddRange(choices.OrderBy(c=>c.Bid));
                }
                pending.RemoveAll(c=>c.Bid>fastest);
                if(pending.Count>0)
                {
                    // Planning cadence is authoritative. The ordinal is
                    // replayable without a private cursor or stale map cache.
                    int turn=v.Tick/v.Config.ThinkTicks;
                    var choice=pending[turn%pending.Count];
                    int pass=turn/pending.Count;
                    var p=choice.Pier;
                    var builders=hands.OrderBy(c=>Distance(c,p.Service.X,p.Service.Y)).ToArray();
                    var faces=DockBidFaces(v,choice.Lot).Distinct().ToArray();
                    for(int i=0;i<builders.Length;i++)
                    {
                        var builder=builders[(pass+i)%builders.Length];
                        if(builder!=crew && RidgeSiting.Probe(v,builder.Id,Hull.Dock,p.X,p.Y,p.Heading).Length!=0)
                            continue;
                        var eligible=faces.Where(q=>DockFace(map,builder,q))
                            .OrderByDescending(q=>ShoreBid(map,home,builder,q) || DockLane(map,p,q)).ToArray();
                        if(eligible.Length==0) continue;
                        var q=eligible[pass/builders.Length%eligible.Length];
                        if(!Battlefield.IsolatedApron(map,builder.X,builder.Y,q) &&
                            FieldRoute(builder.X,builder.Y,q.X,q.Y,map) is { } path)
                        {
                            double walk=RidgeStanding.RouteLength(builder.X,builder.Y,path)/builder.Speed;
                            bids.Add((p,builder,walk,walk+choice.Haul));
                        }
                        break;
                    }
                }
                var offers=bids.OrderBy(c=>c.Delivery).ToList();
                // Among the competitive bids, keep a launch and a handoff.
                // Allow at most one dock build period of extra walking.
                // With no such alternative retain the original paid order.
                if(!dock && !outside && offers.Count>1)
                {
                    int best=offers.Count;
                    int reach=RidgeAdvance.Sight(v,Hull.Patrol);
                    int wall=map.Scale.Wall(Hull.Patrol);
                    double limit=offers[0].Walk+(double)v.Config.Duration(Hull.Dock)/Rate;
                    foreach(var beach in map.Coast.Beaches(crew.X,crew.Y,false))
                    {
                        var lip=beach.Landing;
                        var stop=beach.LandingBerth;
                        if(!RidgeFleet.TryLanding(map,beach.X,beach.Y,out _) ||
                            !RidgeConvoy.Fits(map,Hull.Patrol,lip.X,lip.Y) ||
                            PickupApproach(map,home,beach,reach,out var turn)==int.MaxValue ||
                            !RidgeFleet.TryRamp(map,stop.X,stop.Y,out var ramp) || ramp.Landing!=lip) continue;
                        for(int i=0;i<best;i++)
                        {
                            var offer=offers[i];
                            var site=offer.Pier;
                            if(offer.Walk>limit || RidgeFleet.InApproach(site,stop.X,stop.Y)) continue;
                            var lot=RidgeSiting.Site(map,0,v.Seat,Hull.Dock,site.X,site.Y,site.Heading);
                            if(lot.Distance(stop.X,stop.Y)<=map.Marine.HullRadius ||
                                lot.IntersectsPath(turn.X,turn.Y,lip.X,lip.Y,wall,wall,false)) continue;
                            best=i;
                        }
                        if(best==0) break;
                    }
                    if(best>0 && best<offers.Count)
                    {
                        var handoff=offers[best];
                        offers.RemoveAt(best);
                        offers.Insert(0,handoff);
                    }
                }
                foreach(var bid in offers)
                {
                    var p=bid.Pier;
                    if(!apply(v.Seat,new Directive(Maneuver.PlaceDock,bid.Hand.Id,p.X,p.Y,p.Heading))) continue;
                    paid=true;
                    return bid.Hand;
                }
                return null;
            }

            private bool Shoal(DuelView v,int id)=>v.Layout.WetNode(id) && !exhausted[id] &&
                (v.KnownSeam(id) ? v.Remaining[id]!=0 : v.TryProspect(id,out _));

            // Dock pricing, convoy clearance and sailing all use the same
            // authorized chart. An unexplored bar supplies only a search area.
            private static List<(int Id,int X,int Y)> WaterGoals(DuelView v,Decision? plan=null)
            {
                var map=v.Layout;
                var goals=new List<(int,int,int)>(map.SiteTotal-map.DrySites);
                for(int id=map.DrySites;id<map.SiteTotal;id++)
                {
                    if(!SurveyGoal(v,id,out var p,plan)) continue;
                    goals.Add((id,p.X,p.Y));
                }
                return goals;
            }

            private static bool LaunchingDock(Contact c) => c.Kind==Hull.Dock &&
                c.GridMode!=RidgeGrid.Suspended && !c.Detail.Offline;

            // One report, one purse. A launch goes through Decision.Issue,
            // so the next yard sees the newly paid job and remaining stock.
            private bool OrderShips(Decision plan,Contact[] army,bool severed,
                Func<int,Directive,bool> apply,out int reserve)
            {
                reserve=0;
                if(!plan.Dock || plan.Roster.Full) return false;
                var v=plan.View;
                var map=v.Layout;
                var cfg=v.Config;
                if(v.PowerSupply<cfg.TrainPower || v.ComputeSupply<cfg.TrainCompute) return false;
                var docks=plan.Facilities.Where(c=>LaunchingDock(c) && c.Queued==0 && OpenPort(plan,c)).ToArray();
                if(docks.Length==0) return false;

                // Keep one prospecting boat. A further collector needs a
                // different productive lane. Price only a current observation,
                // never the location, stock or threats behind an unseen bar.
                bool prospect=false;
                int claims=0;
                var lanes=new List<int>();
                for(int i=map.DrySites;i<map.SiteTotal;i++)
                {
                    if(!Shoal(v,i)) continue;
                    prospect=true;
                    if(plan.Harvesting(i)) { claims++; continue; }
                    if(!v.Observed(i) || !map.TrySite(i,out var bar) ||
                        (long)v.Remaining[i]*cfg.RecoveryRate(false)<100L*cfg.Price(Hull.Skimmer)) continue;
                    if(!plan.UnderFire(bar.X,bar.Y)) lanes.Add(i);
                }
                // Rank slips by the estimated time to recover the hull
                // price, using observed loads and a direct round trip.
                // Expansion still needs a real, safe course from the exit.
                int speed=cfg.Speed(Hull.Skimmer,v.Own);
                double Cycle(Contact dock,int i)
                {
                    var p=map.Site(i);
                    long receipt=(long)Math.Min(v.Remaining[i],cfg.SkimmerLoad)*cfg.RecoveryRate(false);
                    double trips=Math.Max(1,Math.Ceiling(100.0*cfg.Price(Hull.Skimmer)/Math.Max(1L,receipt)));
                    return trips*(cfg.SkimmerTicks+2.0*Rate*Math.Sqrt(Distance(dock,p.X,p.Y))/speed);
                }
                int Lane(Contact dock)
                {
                    if(!map.Coast.TryDock(dock.X,dock.Y,out var pier,heading:dock.Heading)) return -1;
                    var exit=pier.Exit;
                    foreach(int i in lanes.OrderBy(i=>Cycle(dock,i)))
                    {
                        var p=map.Site(i);
                        var path=RidgeFleet.Route(map,exit.X,exit.Y,p.X,p.Y,v.Seat);
                        if(path!=null && FrontierCampus.Safe(v,speed,exit.X,exit.Y,path)) return i;
                    }
                    return -1;
                }
                int guards=army.Count(c=>c.Kind==Hull.Patrol && map.InHomeland(v.HomePad,c.X,c.Y));
                int loaded=0,traffic=0;
                foreach(var c in plan.Team)
                {
                    if(c.Kind==Hull.Ferry && (plan.Boarding(c.Id) || plan.Occupants.Contains(c.Id))) loaded++;
                    if(c.Kind==Hull.Skimmer && (c.NodeId>=0 || c.Cargo>0)) traffic++;
                }
                // Replace losses, cover disclosed attacks on working traffic
                // and add lift only when a cut has an actual passenger backlog.
                int threats=plan.Seen.Count(c=>c.Kind==Hull.Cutter);
                int escorts=Math.Max(1,Math.Min(loaded+traffic,threats+1));
                int lift=guards<2 ? 0 : 1;
                if(severed && loaded>0 && guards>cfg.FerryCapacity)
                    lift+=Math.Min(loaded,(guards-1)/cfg.FerryCapacity);
                int workers=Math.Max(0,cfg.StartingWorkers-plan.Roster.Strength(Hull.Worker));
                int keep=workers*cfg.Price(Hull.Worker)+cfg.Price(Hull.Patrol);
                bool commissioning=false;
                int collectors=claims+lanes.Count;
                int launched=0;
                foreach(var dock in lanes.Count==0 || docks.Length==1 ? docks :
                    docks.OrderBy(c=>lanes.Min(i=>Cycle(c,i))).ToArray())
                {
                    var roster=plan.Quote(v.ResearchSite);
                    if(roster.Full) break;
                    // The opening job may borrow priority from research.
                    // Avoid buying additional idle queues in a brownout.
                    if(launched>0 && (v.PowerDemand+(launched+1)*cfg.TrainPower>v.PowerSupply ||
                        v.ComputeDemand+(launched+1)*cfg.TrainCompute>v.ComputeSupply)) break;
                    int boats=roster.Strength(Hull.Skimmer);
                    int cutters=roster.Strength(Hull.Cutter);
                    int ferries=roster.Strength(Hull.Ferry);
                    Hull ship;
                    int lane=-1;
                    if(boats==0 && prospect) ship=Hull.Skimmer;
                    else if(cutters==0) ship=Hull.Cutter;
                    else if(ferries==0 && lift>0) ship=Hull.Ferry;
                    else if(cutters<escorts) ship=Hull.Cutter;
                    else if(ferries<lift) ship=Hull.Ferry;
                    else if(boats<collectors && plan.Alloy>=keep+cfg.Price(Hull.Skimmer) && (lane=Lane(dock))>=0)
                        ship=Hull.Skimmer;
                    else continue;
                    bool extra=roster.Strength(ship)>0;
                    var check=roster.Check(new RidgeProducer(v.Seat,dock),ship,false,extra ? keep : 0);
                    if(check==Standby.Budget)
                    {
                        if(launched==0 && !extra && plan.Rare>=cfg.RareCost(ship)) reserve=cfg.Price(ship);
                        break;
                    }
                    if(check==Standby.Ready && apply(v.Seat,new Directive(Maneuver.Train,dock.Id,(int)ship)))
                    {
                        if(lane>=0) lanes.Remove(lane);
                        commissioning|=ship==Hull.Skimmer;
                        launched++;
                    }
                }
                return commissioning;
            }

            // Optional stops use only this seat's traffic. Keep dock mouths
            // open and let a loaded collector complete its final turn before
            // crossing it. Only friendly destinations are known to us.
            private static bool OpenStation(DuelView v,Contact boat,(int X,int Y) p,bool patrol=false,Contact? withdraw=null)
            {
                foreach(var dock in v.Layout.Structures)
                    if(dock.Seat==v.Seat && RidgeSiting.TryShore(v.Layout,dock,out var site) &&
                        RidgeFleet.InApproach(site,p.X,p.Y)) return false;
                var path=RidgeFleet.Route(v.Layout,boat.X,boat.Y,p.X,p.Y,v.Seat);
                if(path==null || path.Count==0 ||
                    withdraw==null && !patrol && !FrontierCampus.Safe(v,boat.Speed,boat.X,boat.Y,path)) return false;
                var first=path.Peek();
                // A cutter already taking fire starts inside the threat.
                // Reject a withdrawal through it. A commercial route that
                // must stay clear throughout cannot describe this escape.
                if(withdraw!=null && (long)(first.X-boat.X)*(withdraw.X-boat.X)+
                    (long)(first.Y-boat.Y)*(withdraw.Y-boat.Y)>=0) return false;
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

            private static bool StepAside(DuelView v,Contact boat,ShoreSite site,Func<int,Directive,bool> apply,Contact? withdraw=null)
            {
                var sources=withdraw!=null ? null : KnownSlipSources(v.Layout,v.Config,v.Seat,site,node=>
                    v.KnownSeam(node) && v.Remaining[node]>0);
                bool WorkingLane((int X,int Y) stop)
                {
                    foreach(var other in v.Units)
                    {
                        if(other.Id==boat.Id || other.Seat!=v.Seat || other.Kind!=Hull.Skimmer) continue;
                        if(other.State==Work.Return && other.Cargo>0 && (other.TargetX,other.TargetY)==site.Berth &&
                            BlocksSlipService(site,stop,other.X,other.Y)) return true;
                        if(other.State==Work.Gather && other.NodeId>=0 && v.Layout.TrySite(other.NodeId,out var source) &&
                            RidgeFleet.InApproach(site,source.X,source.Y) &&
                            BlocksSlipService(site,stop,source.X,source.Y)) return true;
                    }
                    return false;
                }
                (int X,int Y)? fallback=null;
                foreach(var p in RidgeFleet.ExitOptions(site))
                {
                    if(!KeepsSlipSourcesClear(site,p,sources))
                    {
                        if(fallback==null && boat.Cargo==0 && !WorkingLane(p) &&
                            OpenStation(v,boat,p,withdraw:withdraw)) fallback=p;
                        continue;
                    }
                    if(!OpenStation(v,boat,p,withdraw:withdraw)) continue;
                    if(apply(v.Seat,new Directive(Maneuver.March,boat.Id,p.X,p.Y))) return true;
                    if(boat.Kind==Hull.Skimmer) return false;
                }
                return fallback is { } stop &&
                    apply(v.Seat,new Directive(Maneuver.March,boat.Id,stop.X,stop.Y));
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
                        if(!v.Layout.WetNode(boat.NodeId) || !v.KnownSeam(boat.NodeId) ||
                            !v.Layout.TrySite(boat.NodeId,out var source)) continue;
                        if(!RidgeFleet.InApproach(site,source.X,source.Y)) continue;
                    }
                    StepAside(v,boat,site,apply);
                    return true;
                }
                return false;
            }

            private static bool LeaveSlipClear(Decision plan,Contact boat,(int X,int Y) source)
            {
                var v=plan.View;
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

            private static List<Contact> FleetTargets(Decision plan,out FleetPriority priority)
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
                priority=best;
                return targets;
            }

            // An outbound loaded ferry has right of way on the return
            // voyage. On narrow reaches it can be too late to turn aside
            // after contact. Wait on an unoccupied home shoal clear of
            // its surveyed route, then finish returning to the dock.
            private static bool GiveWay(Decision plan,Contact boat,ShoreSite port,Contact? threat,
                Func<int,Directive,bool> apply)
            {
                var v=plan.View;
                var map=v.Layout;
                foreach(var ferry in plan.Team)
                {
                    if(ferry.Kind!=Hull.Ferry || ferry.State!=Work.Land || !plan.Occupants.Contains(ferry.Id)) continue;
                    int tx=ferry.TargetX,ty=ferry.TargetY;
                    long Ahead(int x,int y)=>(long)(x-ferry.X)*(tx-ferry.X)+(long)(y-ferry.Y)*(ty-ferry.Y);
                    if(Ahead(port.X,port.Y)>=0 || Ahead(boat.X,boat.Y)<=0) continue;
                    var route=RidgeFleet.Route(map,ferry.X,ferry.Y,tx,ty,v.Seat);
                    if(route==null) continue;
                    bool InLane(int x,int y)
                    {
                        int ax=ferry.X,ay=ferry.Y;
                        foreach(var part in route)
                        {
                            if(RidgeFleet.Obstructs(x,y,ax,ay,part.X,part.Y,map.Marine.Separation)) return true;
                            ax=part.X;ay=part.Y;
                        }
                        return false;
                    }
                    foreach(var p in WaterGoals(v).Where(g=>!plan.Harvesting(g.Id))
                        .OrderBy(g=>Distance(boat,g.X,g.Y)))
                    {
                        if(Ahead(p.X,p.Y)<=0 || InLane(p.X,p.Y)) continue;
                        if((boat.X,boat.Y)==(p.X,p.Y) ||
                            boat.State==Work.Move && (boat.TargetX,boat.TargetY)==(p.X,p.Y)) return true;
                        if(!RidgeFleet.Clear(map,v.Seat,boat.X,boat.Y,p.X,p.Y) ||
                            !OpenStation(v,boat,(p.X,p.Y),patrol:true,withdraw:threat)) continue;
                        if(apply(v.Seat,new Directive(Maneuver.March,boat.Id,p.X,p.Y))) return true;
                    }
                }
                return false;
            }

            // A damaged cutter that cannot survive another decision under
            // peer fire covers a working slip instead of pressing a raid.
            // Keep the berth and its approach free. A live attack against
            // laden traffic still takes priority over withdrawing.
            private static bool CoverPort(Decision plan,Contact boat,Contact? foe,Func<int,Directive,bool> apply)
            {
                var v=plan.View;
                if(boat.Health>=boat.Maximum) return false;
                int salvo=v.Config.Shot(Hull.Cutter,Hull.Cutter,v.Config.Damage(Hull.Cutter));
                int shots=1+v.Config.ThinkTicks/v.Config.Period(Hull.Cutter);
                if(boat.Health>(long)salvo*shots) return false;
                foreach(var dock in plan.Facilities.Where(c=>c.Kind==Hull.Dock && c.BuildTicks==0)
                    .OrderBy(c=>Distance(boat,c.X,c.Y)))
                {
                    if(!v.Layout.Coast.TryDock(dock.X,dock.Y,out var site,heading:dock.Heading)) continue;
                    var threat=foe is { Kind:Hull.Cutter } ? foe : null;
                    if(GiveWay(plan,boat,site,threat,apply)) return true;
                    foreach(var p in RidgeFleet.ExitOptions(site))
                    {
                        if(boat.State==Work.Move && (boat.TargetX,boat.TargetY)==p) return true;
                        if((boat.X,boat.Y)==p) return foe==null;
                    }
                    if(StepAside(v,boat,site,apply,threat)) return true;
                }
                return false;
            }

            // Do not leave a home station if a loaded ferry will
            // enter its coverage before this cutter reaches the next
            // station. Lead the convoy out once it is close. An actual
            // sighting or a blocked slip always takes priority.
            private static bool WaitForConvoy(Decision plan,Contact boat,int x,int y)
            {
                var v=plan.View;
                int cover=RidgeAdvance.Sight(v,boat.Kind);
                double sweep=Math.Sqrt(Distance(boat,x,y))/boat.Speed;
                foreach(var ferry in plan.Team)
                {
                    if(ferry.Kind!=Hull.Ferry || ferry.State!=Work.Land ||
                        !plan.Occupants.Contains(ferry.Id)) continue;
                    long gap=Distance(boat,ferry.X,ferry.Y);
                    if(gap<=ChaseSquare(v,boat) || Math.Sqrt(gap)>sweep*ferry.Speed) continue;
                    var route=RidgeFleet.Route(v.Layout,ferry.X,ferry.Y,ferry.TargetX,ferry.TargetY,v.Seat);
                    if(route==null) continue;
                    int ax=ferry.X,ay=ferry.Y;
                    foreach(var q in route)
                    {
                        if(RidgeFleet.Obstructs(boat.X,boat.Y,ax,ay,q.X,q.Y,cover)) return true;
                        ax=q.X;ay=q.Y;
                    }
                }
                return false;
            }

            private Contact? FleetOrders(Decision plan,RidgeCoast sea,Contact[] army,Func<int,Directive,bool> apply)
            {
                var v=plan.View;
                Contact? passenger=null;
                List<Contact>? targets=null;
                var priority=FleetPriority.Shipping;
                List<(int Id,int X,int Y)>? chart=null;
                Dictionary<(int X,int Y),int>? reserved=null;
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
                        foreach(var candidate in targets??=FleetTargets(plan,out priority))
                        {
                            long distance=Distance(boat,candidate.X,candidate.Y);
                            if(foe!=null && distance>=nearest) continue;
                            foe=candidate;
                            nearest=distance;
                        }
                        if(priority!=FleetPriority.LoadedTraffic && CoverPort(plan,boat,foe,apply)) continue;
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

                    // Patrol the commercial route in both directions. Once the
                    // cutter reaches an outer bar it returns toward its real port.
                    // Never infer the location of a ship or a bar from a label.
                    if(chart==null)
                    {
                        chart=WaterGoals(v,plan);
                        foreach(var other in plan.Team)
                        {
                            if(other.Kind!=Hull.Skimmer || other.State!=Work.Move) continue;
                            var held=reserved??=new();
                            held.TryAdd((other.TargetX,other.TargetY),other.Id);
                            // A second survey can refine a moving boat's
                            // search goal. Keep its claim on the newly
                            // disclosed bar even when the point has moved.
                            foreach(var bar in chart)
                            {
                                if(!v.TryProspect(bar.Id,out var area)) continue;
                                int dx=Math.Abs(area.X-other.TargetX),dy=Math.Abs(area.Y-other.TargetY);
                                int quarter=DuelView.ProspectHalfWidth/2;
                                if(dx==dy && (dx==0 || dx==quarter)) held.TryAdd((bar.X,bar.Y),other.Id);
                            }
                        }
                    }
                    int departed=-1;
                    var port=patrol ? plan.Facilities.Where(LaunchingDock)
                        .OrderBy(c=>Distance(c,boat.X,boat.Y)).FirstOrDefault() : null;
                    long distanceToPort=port==null ? 0 : Distance(boat,port.X,port.Y);
                    if(patrol)
                    {
                        // A search waypoint can become a working shoal while
                        // the cutter is still sailing. Give the skimmer room
                        // once that lane is claimed, even when the old search
                        // point differs from the disclosed extraction point.
                        if(boat.State==Work.Move && (boat.RouteHeld || boat.HoldPost ||
                            boat.Flags!=OrderFlags.None || boat.OrderInputs.Length!=0 ||
                            !chart.Any(g=>plan.Harvesting(g.Id) &&
                                Squared(boat.TargetX-g.X)+Squared(boat.TargetY-g.Y)<Squared(sea.Marine.Separation))))
                            continue;
                        foreach(var bar in chart)
                        {
                            if(Distance(boat,bar.X,bar.Y)>Squared(sea.Marine.HullRadius)) continue;
                            departed=bar.Id;
                            break;
                        }
                    }
                    // March to survey. Only the actual observed balance can
                    // justify Gather. Cutter sweeps continue after depletion.
                    var nodes=chart.Where(g=>patrol || Shoal(v,g.Id))
                        .OrderBy(g=>patrol ? (port==null ? 0 :
                            departed>=0 && distanceToPort>Squared(RidgeAdvance.Sight(v,boat.Kind))
                                ? Distance(port,g.X,g.Y) : -Distance(port,g.X,g.Y)) :
                            v.Observed(g.Id) ? 0 : v.KnownSeam(g.Id) ? 1 : 2)
                        .ThenBy(g=>Distance(boat,g.X,g.Y));
                    foreach(var p in nodes)
                    {
                        var point=(p.X,p.Y);
                        if(plan.Harvesting(p.Id) || reserved!=null && reserved.TryGetValue(point,out int owner) &&
                            owner!=boat.Id) continue;
                        if(!patrol && plan.UnderFire(p.X,p.Y)) continue;
                        if(!patrol && LeaveSlipClear(plan,boat,point)) break;
                        if(!patrol && v.Observed(p.Id))
                        {
                            if(!apply(v.Seat,new Directive(Maneuver.Gather,boat.Id,p.Id))) continue;
                        }
                        else
                        {
                            if(!patrol && boat.State==Work.Move) break;
                            if(Distance(boat,p.X,p.Y)<=Squared(sea.Marine.HullRadius)) continue;
                            if(patrol && !OpenStation(v,boat,point,patrol:true)) continue;
                            if(patrol && departed>=0 && p.Id!=departed && WaitForConvoy(plan,boat,p.X,p.Y)) break;
                            if(!apply(v.Seat,new Directive(Maneuver.March,boat.Id,p.X,p.Y))) continue;
                        }
                        if(!patrol) (reserved??=new())[point]=boat.Id;
                        break;
                    }
                }
                return passenger;
            }

            // Use the actual lip, turn and swept exit. A section seam can
            // run through a safe manoeuvre around a headland.
            private static bool CanDisperse(Decision plan,Contact ferry,ShoreSite p)
            {
                var map=plan.View.Layout;
                var lip=p.Landing;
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
                        return RidgeConvoy.Clear(map,kind,lip.X,lip.Y,q.X,q.Y);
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
                        // Match RidgeOpen at the actual handoff. Centre
                        // spacing alone can admit a neighbouring lip
                        // inside the two swept bodies' required clearance.
                        long d=Distance(other,exit.X,exit.Y);
                        if(other.Seat!=v.Seat && d<Squared(v.Layout.Scale.Gap(Hull.Patrol,other.Kind))) return true;
                        foreach(var kind in plan.Occupants[ferry.Id])
                            if(d<Squared(v.Layout.Scale.Gap(kind,other.Kind))) return true;
                    }
                }
                return false;
            }

            // An accepted march to a commercial beach may bend away
            // from the next inland objective. Keep the original order
            // until the crew arrives or has a local sighting. No hidden
            // occupancy or remembered target is needed to identify it.
            private static bool CoastMarch(DuelView v,Contact unit)
            {
                if(unit.Kind!=Hull.Patrol || unit.State!=Work.Move || unit.EscortId!=0 ||
                    unit.RouteHeld || unit.Duty!=Duty.Off || unit.Flags!=OrderFlags.None) return false;
                var sea=v.Layout.Coast;
                if(v.Layout.InHomeland(v.HomePad,unit.X,unit.Y) ||
                    v.Layout.InHomeland(v.HomePad,unit.TargetX,unit.TargetY)) return false;
                for(int i=0;i<v.Layout.PublicCount;i++)
                    if(KnownBreach(v,i) && (unit.TargetX,unit.TargetY)==
                        v.Layout.Approach(i,RidgeBridgePermit.EndOf(v.Layout,i,unit.TargetX,unit.TargetY))) return true;
                int apron=sea.Pier.ServiceDistance+sea.Pier.DockHalf;
                return !sea.Dry(unit.TargetX,unit.TargetY,apron,apron);
            }

            private static bool KnownBreach(DuelView view,int span)=>
                view.Passages[span].LastSeen>=0 && !view.Passages[span].Open;

            // The gangway sends a single rider just beyond the spacing
            // radius, including the oblique rounding allowance. Keep the
            // ship with this party through the short walk. Do not enlarge
            // the search radius or take over an unrelated inland march.
            private static bool AtRamp(Contact guard,ShoreSite ramp,bool requireExit=false)
            {
                int gap=ramp.Scale.Gap(guard.Kind,guard.Kind);
                var lip=ramp.Landing;
                long distance=Distance(guard,lip.X,lip.Y);
                if(!requireExit && guard.State==Work.Idle && distance<=Squared(gap)) return true;
                // Cull the rest of the army before inspecting any exit.
                if(distance>Squared(2L*gap)) return false;
                static bool Exit(ShoreSite p,int gap,(int,int) end)=>
                    RidgeGangway.Disperse(gap,0,(along,across)=>p.At(-p.Step-along,across)==end);
                return guard.State==Work.Move
                    ? distance<=Squared(gap) && Exit(ramp,gap,(guard.TargetX,guard.TargetY))
                    : Exit(ramp,gap,(guard.X,guard.Y));
            }

            // A fresh shore party can scout a plausible commercial
            // approach reachable from this ramp. Only use public wet deposits
            // and this seat's current map. A nearby contact always gets
            // the ordinary target decision instead.
            private static Contact? ShoreParty(Decision plan,Contact[] army,Contact ferry,ShoreSite here,
                Func<int,Directive,bool> apply)
            {
                var v=plan.View;
                var map=v.Layout;
                var unit=army.FirstOrDefault(u=>u.Kind==Hull.Patrol && u.State is Work.Idle or Work.Move &&
                    u.Duty==Duty.Off && u.EscortId==0 && !u.RouteHeld && u.Flags==OrderFlags.None &&
                    // A pickup can be beyond the dry homeland. Only a
                    // reported release or an actual gangway dispersal
                    // identifies a shore party, not mere proximity.
                    AtRamp(u,here,requireExit:!ferry.Evacuating));
                if(unit==null) return null;
                long chase=ChaseSquare(v,unit);
                if(plan.Target(unit,false) is { } foe && CombatGap(unit,foe)<=chase) return null;
                if(unit.State==Work.Move) return unit;
                // A dock is a fixed objective with a dry approach. A
                // neighbouring ship can disclose it before the patrol
                // can fire. Close only on a visible local installation,
                // never a vessel or a remembered contact.
                foreach(var dock in plan.Seen)
                {
                    if(dock.Kind!=Hull.Dock || !v.Hostile(dock.Seat)) continue;
                    var shot=RidgeTargeting.FireLine(v,unit,dock);
                    if(shot.Square<=chase && RidgeTargeting.CanAttack(v,unit,dock) &&
                        apply(v.Seat,new Directive(Maneuver.Attack,unit.Id,dock.Id))) return unit;
                    if(CombatGap(unit,dock)>Squared(RidgeAdvance.Sight(v,Hull.Ferry))) continue;
                    foreach(var q in RidgeSiting.WorkFaces(map,ReportedSite(v,dock))
                        .OrderBy(q=>Distance(unit,q.X,q.Y)))
                        if(FieldRoute(unit.X,unit.Y,q.X,q.Y,map,unit.Kind)!=null &&
                            apply(v.Seat,new Directive(Maneuver.March,unit.Id,q.X,q.Y))) return unit;
                }
                for(int i=0;i<map.PublicCount;i++)
                {
                    if(!KnownBreach(v,i)) continue;
                    var head=map.Approach(i,RidgeBridgePermit.EndOf(map,i,unit.X,unit.Y));
                    if(!plan.UnderFire(head.X,head.Y) &&
                        FieldRoute(unit.X,unit.Y,head.X,head.Y,map,unit.Kind)!=null &&
                        apply(v.Seat,new Directive(Maneuver.March,unit.Id,head.X,head.Y))) return unit;
                }
                var offers=new List<(int X,int Y,double Cost)>();
                var prospects=WaterGoals(v);
                foreach(var p in map.Coast.Beaches(unit.X,unit.Y,true))
                {
                    if(Distance(unit,p.X,p.Y)<=ChaseSquare(v,unit)) continue;
                    var lot=RidgeSiting.Site(map,0,v.Seat,Hull.Dock,p.X,p.Y,p.Heading);
                    var placement=RidgeSiting.ForPlacement(v,lot);
                    if(!placement.Fits(lot) || !RidgeFleet.CanLaunch(placement,p,v.Seat)) continue;
                    double leg=double.PositiveInfinity;
                    foreach(var s in prospects)
                    {
                        if(lot.Distance(s.X,s.Y)<=map.Marine.HullRadius) continue;
                        leg=Math.Min(leg,Math.Sqrt(Squared(p.Exit.X-s.X)+Squared(p.Exit.Y-s.Y)));
                    }
                    if(double.IsPositiveInfinity(leg)) continue;
                    foreach(var q in DockBidFaces(v,lot))
                    {
                        if(!RidgeConvoy.Fits(map,unit.Kind,q.X,q.Y)) continue;
                        // Compare estimated seconds to reach a service
                        // face with the time to haul its first load.
                        double march=Math.Sqrt(Distance(unit,q.X,q.Y))/unit.Speed;
                        double haul=2*leg/v.Config.Speed(Hull.Skimmer,v.Own);
                        offers.Add((q.X,q.Y,march+haul));
                        break;
                    }
                }
                foreach(var q in offers.OrderBy(q=>q.Cost))
                    if(FieldRoute(unit.X,unit.Y,q.X,q.Y,map,unit.Kind)!=null &&
                        apply(v.Seat,new Directive(Maneuver.March,unit.Id,q.X,q.Y))) return unit;
                return null;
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
                int home=v.HomePad;
                bool AtHome((int X,int Y) p)=>v.Layout.InHomeland(home,p.X,p.Y);
                if(!loaded && moored && !AtHome(here.Landing) &&
                    ShoreParty(plan,army,ferry,here,apply) is { } scout) return scout;
                // Arrival marks the actual passengers for release. A nearby
                // landing can require a transfer inside one coast section.
                if(loaded && moored && !ferry.BlockedExit &&
                    v.Residents.Any(r=>r.Host==ferry.Id && r.Leaving)) return null;
                bool HomeGuard(Contact c)=>c.Kind==Hull.Patrol &&
                    (AtHome((c.X,c.Y)) || moored && AtRamp(c,here));
                Contact? guard=null;
                if(!loaded)
                {
                    var available=army.Where(c=>HomeGuard(c) &&
                        c.EscortId==0 && c.State is Work.Idle or Work.Move);
                    guard=available.OrderBy(c=>Distance(c,ferry.X,ferry.Y)).FirstOrDefault();
                    if(guard==null || army.Count(HomeGuard)<2) return null;
                    if(moored && CanDisperse(plan,ferry,here) &&
                        !plan.UnderFire(here.Landing.X,here.Landing.Y))
                    {
                        bool Embark(Contact rider)=>apply(v.Seat,new Directive(Maneuver.Shelter,rider.Id,ferry.Id));
                        if(Embark(guard)) return guard;
                        // The closest patrol may be across a cliff from the lip.
                        // Try one other eligible guard before abandoning the ramp.
                        // Rotate that route search without pricing the entire army.
                        var others=available.Where(c=>c.Id!=guard.Id);
                        int count=others.Count();
                        if(count>0)
                        {
                            var next=others.ElementAt(v.Tick/v.Config.ThinkTicks%count);
                            if(Embark(next)) return next;
                        }
                    }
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
                        // A survey sample at the foot of a cliff can be
                        // connected even when a patrol cannot step inland.
                        // Prefer a clear exit onto the connected ground.
                        // Keep winding mainland approaches ahead of raids
                        // on outlying shelves.
                        var map=v.Layout;
                        var lip=p.Landing;
                        int inland=-1;
                        foreach(int pad in map.Homelands)
                            if(map.MainlandAccess(pad,lip.X,lip.Y)) { inland=pad; break; }
                        bool mainland=inland>=0;
                        bool Advance(int depth)
                        {
                            bool Open(int side)
                            {
                                var q=p.At(-p.Step-depth,side);
                                return (!mainland || map.MainlandAccess(inland,q.X,q.Y)) &&
                                    RidgeConvoy.Clear(map,Hull.Patrol,lip.X,lip.Y,q.X,q.Y);
                            }
                            return Open(0) || Open(depth) || Open(-depth);
                        }
                        if(mainland) return Advance(reach) || Advance(reach/2) ? 0 : 1;
                        return Advance(reach) ? 2 : Advance(reach/2) ? 3 : int.MaxValue;
                    }
                    if(Distance(guard!,p.Landing.X,p.Landing.Y)<=Squared(reach)) return 0;
                    return PickupApproach(v.Layout,home,p,reach,out _);
                }
                // Price the actual sailing lane to a mainland landing.
                // The nearest lip on paper can take the ship around a
                // defended cape past several usable exits. Keep cheap
                // local bids on the fallback shelves and for pickups.
                double Trip(ShoreSite p,int rank)
                {
                    if(!loaded) return
                        Math.Sqrt(Distance(guard!,p.Landing.X,p.Landing.Y))/v.Config.Speed(Hull.Patrol,v.Own) +
                        Math.Sqrt(Distance(ferry,p.LandingBerth.X,p.LandingBerth.Y))/v.Config.Speed(Hull.Ferry,v.Own);
                    if(rank>1) return Squared(p.X-x)+Squared(p.Y-y);
                    var q=p.LandingBerth;
                    var path=RidgeFleet.Route(v.Layout,x,y,q.X,q.Y,v.Seat);
                    return path==null ? double.PositiveInfinity : RidgeStanding.RouteLength(x,y,path);
                }
                foreach(var (p,rank) in sea.Beaches(x,y,false)
                    .Select(p=>(Pier:p,Rank:Approach(p)))
                    .OrderBy(c=>loaded && AtHome(c.Pier.Landing))
                    .ThenBy(c=>c.Rank).ThenBy(c=>Trip(c.Pier,c.Rank)))
                {
                    var exit=p.Landing;
                    // Rank and vet new goals. A deliberate landing already
                    // underway still changes only for a genuine obstruction.
                    if(loaded && rank==int.MaxValue || LandingDenied(plan,ferry,p) || !CanDisperse(plan,ferry,p) ||
                        moored && Distance(ferry,p.LandingBerth.X,p.LandingBerth.Y)<Squared(p.Marine.LandingHalf))
                        continue;
                    // Without a nearby mainland approach, price a pickup
                    // like a dock crew. Avoid a full cross-map search for
                    // every isolated ramp. A bid still needs a real route.
                    if(!loaded && (rank==int.MaxValue && !ShoreBid(v.Layout,home,guard!,exit) ||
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
