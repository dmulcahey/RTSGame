#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal void ServiceBids() => RidgeOpponent.ServiceBids(ControllerView(0).Rules);
        internal void SiteBids(bool fourth) => RidgeOpponent.SiteBids(this,ControllerView(0).Rules,fourth);

        internal (int Worker,Directive Build) DistantBid(DuelView view,int node,bool hidden=false,bool blocked=false) =>
            RidgeOpponent.DistantBid(this,view,node,hidden,blocked);

        private sealed partial class RidgeOpponent
        {
            // Swap the suggested home on a detached report, leaving occupied
            // positions and the set of known deposits unchanged.
            // The host still adjudicates the unmodified world and crew.
            internal static (int Worker,Directive Build) DistantBid(Duel game,DuelView view,int node,
                bool hidden,bool blocked)
            {
                using var plan=new Decision(view,null);
                var memory=new RidgeOpponent();
                var bids=new SupplyMap(plan,memory.exhausted,(_,_)=>false,memory.reconsider,null,new PlanWriter(game));
                var worker=plan.Workers[0];
                var assigned=new int[view.Layout.SiteTotal];
                var offers=new SupplyRank[assigned.Length];
                int count=bids.Rank(worker,assigned,0,0,offers);
                var loads=offers.Take(count).Select(c=>c.Id).ToArray();
                bool pickup=bids.HasPickup(memory,worker,node,0);
                var kind=bids.Plan(plan.Workers,null,false,false,out var focus);
                if(hidden)
                {
                    if(view.KnownSeam(node) || view.Layout.TrySite(node,out _) || pickup ||
                        loads.Contains(node) || kind==Hull.Depot && focus.Node==node)
                        throw new Exception("An unknown deposit entered a supply bid.");
                    return default;
                }
                var p=view.Layout.Site(node);
                int distance=view.Config.Speed(Hull.Worker,view.Own)*LocalHaulSeconds;
                if(plan.Workers.Any(c=>Distance(c,p.X,p.Y)<=Squared(distance)))
                    throw new Exception("Expected a distant expansion.");
                if(!bids.LocalAlloy || !blocked && (loads.Length<2 || loads[0]!=HomeNode(game.View(view.Seat).HomePad) ||
                    !loads.Contains(node) || !pickup || kind!=Hull.Depot || focus.Node!=node))
                    throw new Exception($"Home {view.HomePad}, local {bids.LocalAlloy}, loads {string.Join(",",loads)}, "+
                        $"pickup {pickup}, expected {node}, received {kind} {focus.Node}.");
                if(blocked && pickup) throw new Exception("Sealed pickup row still offered.");
                Directive offer=default;
                var builder=bids.Dispatch(memory,Hull.Depot,(p.X,p.Y,0,node),plan.Workers,
                    (_,order)=>{ offer=order; return true; });
                if((builder==null)!=blocked) throw new Exception($"Wrong distant receiver result with obstruction {blocked}.");
                return (worker.Id,offer);
            }

            internal static void ServiceBids(DuelView view)
            {
                using var plan=new Decision(view,null);
                var memory=new RidgeOpponent();
                var bids=new SupplyMap(plan,memory.exhausted,(_,_)=>false,memory.reconsider,null,default);
                bids.CompareService();
            }

            private sealed partial class SupplyMap
            {
                // Deliberately interrupt a real, surveyed worker lane. Place
                // only the barrier in a detached report. The chosen lot must
                // fit a normal rotated depot, including the occupied opening.
                internal void CompareService()
                {
                    var map=view.Layout;
                    int node=HomeNode(view.HomePad);
                    if(!view.KnownSeam(node) || !seams.Contains(node))
                        throw new Exception("The controller has not surveyed its home seam.");
                    const int mid=SlotCount/2;
                    var centre=map.PickupAt(node,mid);
                    int wall=map.Scale.Wall(Hull.Worker);
                    int dx=Math.Abs(centre.X-map.PickupAt(node,0).X);
                    var size=map.Scale.Site(Hull.Depot);
                    int lip=size.HalfY+map.Scale.Service(Hull.Worker);
                    for(int run=dx+4*wall;run<=local;run+=wall)
                    foreach(int sign in new[]{1,-1})
                    foreach(int offset in Enumerable.Range(-10,21).Select(i=>i*wall))
                    {
                        var site=new RidgeSite(0,view.Seat,Hull.Depot,centre.X+sign*(run+lip),centre.Y+offset,
                            RidgeHeading.QuarterTurn,map.Scale);
                        if(!map.Fits(site)) continue;
                        bool north=site.ToLocal(centre.X,centre.Y).Y<0;
                        var door=site.Delivery(mid,north);
                        var plain=map.WithSites(map.Structures.Append(site).ToArray(),map.Supports);
                        if(!RidgeConvoy.Clear(plain,Hull.Worker,centre.X,centre.Y,door.X,door.Y)) continue;
                        RidgeMap Barrier(int x,int y,int width,int depth)
                        {
                            var block=new RidgeSite(-1,0,Hull.Tower,x,y,width,depth,scale:map.Scale);
                            return plain.WithSites(plain.Structures.Append(block).ToArray(),plain.Supports);
                        }
                        var side=Barrier(door.X,door.Y,1,1);
                        if(!side.Blocked(door.X,door.Y)) continue;
                        var pickup=map.PickupAt(node,sign*(map.PickupAt(node,0).X-centre.X)>0 ? 0 : SlotCount-1);
                        bool Free(RidgeMap m,(int X,int Y) q)=>!m.Blocked(q.X,q.Y) &&
                            m.Visible(q.X,q.Y,site.X,site.Y) && RidgeConvoy.Fits(m,Hull.Worker,q.X,q.Y);
                        bool Straight(RidgeMap m,(int X,int Y) q)=>Free(m,q) &&
                            RidgeConvoy.Clear(m,Hull.Worker,pickup.X,pickup.Y,q.X,q.Y);
                        var doors=Enumerable.Range(0,SlotCount).Select(i=>site.Delivery(i,north)).ToArray();
                        if(!doors.Any(p=>p!=door && Straight(side,p))) continue;
                        var bent=Barrier((pickup.X+door.X)/2,centre.Y,1,site.HalfY);
                        // Include every real receiving stand and pickup. A
                        // different straight shot cannot pass as a detour.
                        var stands=doors.Concat(Enumerable.Range(0,SlotCount).Select(i=>site.Delivery(i,!north)))
                            .Concat(Enumerable.Range(0,RidgeSite.Faces).Select(site.Approach)).ToArray();
                        if(Enumerable.Range(0,SlotCount).Select(i=>map.PickupAt(node,i)).Any(p=>
                            stands.Any(q=>Free(bent,q) && RidgeConvoy.Clear(bent,Hull.Worker,p.X,p.Y,q.X,q.Y)))) continue;
                        var to=doors.FirstOrDefault(p=>Free(bent,p) && FieldRoute(pickup.X,pickup.Y,p.X,p.Y,bent) is {Count:>1} path &&
                            RidgeStanding.RouteLength(pickup.X,pickup.Y,path)<=local);
                        if(to==default) continue;
                        var sealedRow=Barrier(centre.X,centre.Y,dx,wall);
                        if(!Enumerable.Range(0,SlotCount).All(i=>
                            {var p=map.PickupAt(node,i);return sealedRow.Blocked(p.X,p.Y);})) continue;
                        double direct=DeliveryLeg(node,site,plain,Cut,out var straight);
                        double lateral=DeliveryLeg(node,site,side,Cut,out var shifted);
                        double detour=DeliveryLeg(node,site,bent,Cut,out var turned);
                        double refused=DeliveryLeg(node,site,sealedRow,Cut,out var closed);
                        Console.WriteLine($"Local {local} mm, pickup {pickup} to {to}, straight {direct}, side {lateral}, detour {detour}, sealed {refused}");
                        if(direct>local || lateral>local || detour>local || !double.IsPositiveInfinity(refused) ||
                            straight!=Bid.Accepted || shifted!=Bid.Accepted || turned!=Bid.Accepted || closed!=Bid.Refused ||
                            DeliveryLeg(node,site,plain,Cut,out _)!=direct)
                            throw new Exception("Missed an open side lane, detour, closure or reopening.");
                        Console.WriteLine("PASS rotated worker lane, routed detour, closed and reopened frontage");
                        return;
                    }
                    throw new Exception("No legal test frontage.");
                }
            }

            // Refuse earlier dispatches without modifying the report. The
            // first accepted order must still pass the real authority.
            internal static void SiteBids(Duel game,DuelView view,bool fourth)
            {
                using var plan=new Decision(view,null);
                var memory=new RidgeOpponent();
                var bids=new SupplyMap(plan,memory.exhausted,(_,_)=>false,memory.reconsider,null,new PlanWriter(game));
                var home=plan.Base!;
                const Hull kind=Hull.Tower;
                var lots=new HashSet<(int,int)>();
                var hands=new HashSet<int>();
                int before=view.Stock;
                bool Issue(int seat,Directive d)
                {
                    if(!view.Units.Any(u=>u.Id==d.Unit && u.Seat==seat && u.Kind==Hull.Worker && !u.Placement) ||
                        RidgeSiting.Probe(view,d.Unit,kind,d.X,d.Y).Length!=0)
                        throw new Exception("Invalid construction finalist.");
                    lots.Add((d.X,d.Y));
                    hands.Add(d.Unit);
                    return (fourth ? lots.Count==4 : hands.Count==3) && game.Apply(seat,d);
                }
                // On this surveyed flank a watch can cover the exposed
                // approach beyond the first settlement. Staging the objective
                // leaves actual lots, fit, crews and dispatch to the game.
                var plate=view.Layout.Scale.Site(kind);
                var point=(X:home.X-2*plate.Width,Y:home.Y+3*plate.Depth);
                var builder=bids.Dispatch(memory,kind,(point.X,point.Y,0,-1),plan.Workers,Issue);
                Console.WriteLine($"Fourth lot {fourth}, distinct lots {lots.Count}, crews {hands.Count}, issued {builder?.Id}");
                if(builder==null || game.View(view.Seat).Stock!=before-view.Config.Price(kind) ||
                    !game.View(view.Seat).Units.Any(c=>c.Id==builder.Id && c.Placement && c.PaidAlloy==view.Config.Price(kind)))
                    throw new Exception(fourth ? "A fourth legal lot was never offered." : "A third legal worker was never offered.");
                Console.WriteLine(fourth ? "PASS paid fourth construction lot" : "PASS paid third construction crew");
            }
        }
    }

    public static partial class DuelChecks
    {
        // Staged 68231W regression. Place a legal tower by the exposed end
        // of the measured row. It leaves generic walker clearance but clips
        // this worker's turn. Prove direct and standing orders independently.
        internal static void PickupChoice()
        {
            var survey=RidgeMap.Generate(68231,false);
            var basis=survey.Scale;
            var chassis=basis.For(Side.FarShore,Hull.Worker);
            var scale=basis.With(new RidgeScaleEdit(chassis.Key,width:3*basis.Wall(Hull.Worker)));
            int wall=scale.Wall(Hull.Worker);
            Require(wall>Clearance,"Wider worker did not exceed general clearance");
            var draw=survey.WithScale(scale).WithPrivateDeposits();
            int home=HomeNode(draw.PairedHomes(0).First);
            var rows=Enumerable.Range(0,draw.SiteTotal).Select(id=>
            {
                var site=draw.Site(id);
                return (Id:id,site.X,site.Y);
            }).ToArray();
            rows[home]=(home,-1177465,-706176);
            var controlled=survey.WithScale(scale).WithDeposits(rows,true,Enumerable.Range(0,draw.SiteTotal).Select(draw.DepositYield).ToArray());
            var game=CapacityGame(CapacityRules(("fog",1),("startAlloy",2000),("startingWorkers",1),
                ("startingGuards",0),("worksEnabled",0)),solo:false,survey:controlled);
            CapacityStart(game);
            var view=game.View(0);
            var map=view.Layout;
            int worker=Own(game,0,Hull.Worker).Id,node=HomeNode(view.HomePad);
            var seam=map.Site(node);
            foreach(int slot in new[]{0,SlotCount-1})
            {
                int offset=-scale.Site(Hull.Tower).HalfY-wall/2;
                var p=map.PickupAt(node,slot);
                int dx=Math.Sign(p.X-seam.X),dy=Math.Sign(p.Y-seam.Y);
                int x=p.X+dx*(scale.Site(Hull.Tower).HalfX+(wall+Clearance)/2);
                var tower=new RidgeSite(0,0,Hull.Tower,x,p.Y+dy*offset,scale:scale);
                if(!map.Fits(tower) || RidgeSiting.Probe(view,worker,Hull.Tower,x,tower.Y).Length!=0) continue;
                var start=(X:p.X-dx*(wall-Clearance)/2,Y:p.Y+dy*2*wall);
                if(!game.OpenForStage(worker,start.X,start.Y)) continue;
                game.StageReach(worker,start);
                game.StageConvoyTowers(new[]{tower});
                var known=game.View(0).Layout;
                int next=slot==0 ? 1 : slot-1;
                var q=known.PickupAt(node,next);
                Require(!known.Blocked(p.X,p.Y) && !RidgeConvoy.Fits(known,Hull.Worker,p.X,p.Y) &&
                    RidgeConvoy.Fits(known,Hull.Worker,q.X,q.Y) &&
                    RidgeConvoy.Plan(known,Hull.Worker,start.X,start.Y,q.X,q.Y)!=null,
                    $"Expected the nearest pickup blocked only for this worker and the next open. {p} / {q}");
                foreach(bool duty in new[]{false,true})
                {
                    var trial=game.CaptureCheckpoint().Restore();
                    using var recording=Scenario.Record(trial,Duel.Rate,1);
                    int before=trial.View(0).Stock;
                    if(duty) Order(trial,0,Maneuver.Duty,worker,(int)Duty.Alloy);
                    else Require(trial.Apply(0,new Directive(Maneuver.Gather,worker,node)),"Direct gather rejected despite open second face");
                    trial.Step();
                    Require(trial.HarvestSample(worker).Face==next,$"Wrong pickup {trial.HarvestSample(worker).Face} expected {next} on duty {duty}");
                    Until(trial,30*Duel.Rate,()=>trial.HarvestSample(worker).Cargo>0,"Empty alternate pickup");
                    Until(trial,30*Duel.Rate,()=>trial.View(0).Stock>before,"Alternate pickup did not deliver");
                    var match=RecordedMatch.Read(recording.Capture().Encode(),scale);
                    match.Verify();
                    Require(match.Fork(trial.Tick).SaveState().SequenceEqual(trial.SaveState()),
                        "Restored alternate pickup changed the worker or its assignment.");
                    Console.WriteLine($"PASS duty={duty} rejected face {slot}, alternative {next} delivered {trial.View(0).Stock-before} at {trial.Tick}.");
                }
                return;
            }
            throw new Exception("No legal tower at loading row.");
        }

        // Fix the two measured frontages of the 615C regressions. Leave
        // every other deposit and all yields to the private authority.
        // The production survey validates both placements before deployment.
        internal static void SupplyBidChecks()
        {
            PickupChoice();
            var survey=RidgeMap.Generate(615,true);
            var draw=survey.WithPrivateDeposits();
            RareCrewCheck(survey,draw);
            var rows=Enumerable.Range(0,draw.SiteTotal).Select(id=>
            {
                var p=draw.Site(id);
                return (Id:id,p.X,p.Y);
            }).ToArray();
            int mine=HomeNode(draw.PairedHomes(0).First);
            const int left=-775412,face=-933332; // surveyed service position in mm
            int row=Math.Abs(draw.PickupAt(mine,0).X-draw.PickupAt(mine,SlotCount/2).X);
            int approach=draw.Scale.DryOre(0).HalfY+draw.Scale.Service(Hull.Worker);
            rows[mine]=(mine,left+row,face-approach);
            var map=survey.WithDeposits(rows,true,Enumerable.Range(0,draw.SiteTotal).Select(draw.DepositYield).ToArray());
            const int eastX=301545,eastY=-390093; // observed centre of the pickup row, mm
            int expansion=ServiceHome(map,eastX,eastY),other=HomeNode(expansion);
            rows[other]=(other,eastX,eastY+Math.Sign(eastY-map.Pad(expansion).Y)*approach);
            DistantService(survey.WithDeposits(rows,true,Enumerable.Range(0,draw.SiteTotal).Select(draw.DepositYield).ToArray()),other);
            var game=CapacityGame(CapacityRules(("startAlloy",2000)),solo:false,survey:map);
            CapacityStart(game);
            Require(Enumerable.Range(0,SlotCount).Any(i=>game.View(0).Layout.PickupAt(mine,i)==(left,face)),
                "Occupied western frontage has changed.");
            game.ServiceBids();
            // Fork the actual occupied opening. Only the deliberately
            // refused offers change between the two authority checks.
            using(var source=Scenario.Record(game,Duel.Rate,1))
            {
                var opening=source.Capture();
                opening.Verify();
                opening.Fork(game.Tick).SiteBids(true);
                opening.Fork(game.Tick).SiteBids(false);
            }
            PaidBidCheck(game);
        }

        // Reopen a measured service witness from its physical vicinity.
        // A paired draw index alone says nothing about the suggested pad.
        private static int ServiceHome(RidgeMap map,int x,int y)
        {
            long Distance(int pad)
            {
                var p=map.Pad(pad);
                long dx=p.X-x,dy=p.Y-y;
                return dx*dx+dy*dy;
            }
            return map.Homelands.ToArray().OrderBy(Distance).First();
        }

        // Staged observer only. The hidden and visible bids use the same
        // opening, ordinary worker profiles, authority and survey positions.
        private static void DistantService(RidgeMap map,int node)
        {
            var game=CapacityGame(CapacityRules(("startAlloy",2000),("progression",0)),solo:false,survey:map);
            CapacityStart(game);
            const int seat=0;
            game.DistantBid(game.HeldResourceCut(seat),node,hidden:true);
            var face=map.PickupAt(node,SlotCount/2);
            game.SetObserverFixture(Own(game,seat,Hull.Patrol).Id,face);
            var sight=game.HeldResourceCut(seat);
            Require(sight.Observed(node) && sight.Remaining[node]>0 &&
                !sight.Layout.InHomeland(sight.HomePad,face.X,face.Y),"Missing distant surveyed expansion");
            var bid=game.DistantBid(sight,node);
            var detached=game.View(seat);
            var labels=detached.HomePads.ToArray();
            labels[seat]=map.Homelands.ToArray().First(pad=>pad!=detached.HomePad);
            detached.HomePad=labels[seat];
            detached.HomePads=labels;
            var second=game.DistantBid(detached,node);
            Require(bid.Worker==second.Worker && bid.Build.Equals(second.Build),"District alone changed the paid proposal.");
            var chart=detached.Layout;
            int width=Math.Abs(chart.PickupAt(node,0).X-face.X);
            var wall=new RidgeSite(-1,seat,Hull.Tower,face.X,face.Y,width,chart.Scale.Wall(Hull.Worker),scale:chart.Scale);
            detached.Layout=chart.WithSites(chart.Structures.Append(wall).ToArray(),chart.Supports);
            game.DistantBid(detached,node,blocked:true);
            var gather=new Directive(Maneuver.Gather,bid.Worker,node);
            var branch=game.CaptureCheckpoint();
            var mine=branch.Restore();
            var depot=branch.Restore();
            Require(mine.Apply(seat,gather) && Actor(mine,seat,bid.Worker).NodeId==node &&
                depot.Apply(seat,bid.Build) && Actor(depot,seat,bid.Build.Unit).PaidAlloy==sight.Config.Price(Hull.Depot),
                "Authority refused a distant pickup or paid receiver.");
            Console.WriteLine($"PASS distant {node} at {face}, depot {bid.Build.X},{bid.Build.Y}, unchanged after relabel, hidden and blocked refused");
        }

        // 615C, eastern occupied frontage. Use the measured openings in mm, move
        // only an observer on a detached copy and give the other workers
        // ordinary alloy orders. No stock, discovery flags or lanes injected.
        private static void RareCrewCheck(RidgeMap survey,RidgeMap draw)
        {
            const int seat=1, rare=9;
            int pad=ServiceHome(survey,312977,-389408),home=HomeNode(pad);
            var rows=Enumerable.Range(0,draw.SiteTotal).Select(i=>
            {
                var p=draw.Site(i);
                return (Id:i,p.X,p.Y);
            }).ToArray();
            rows[home]=(home,312977,-389408);
            rows[rare]=(rare,320845,-389063);
            var map=survey.WithDeposits(rows,true,Enumerable.Range(0,draw.SiteTotal).Select(draw.DepositYield).ToArray());
            int drawIndex=Enumerable.Range(0,map.PairedDrawCount).First(i=>map.PairedHomes(i).Second==pad);
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,RidgeConfig.Standard,false,map,drawIndex);
            CommitRoster(game);
            Contact[] Crew(Duel duel)=>duel.View(seat).Units.Where(w=>w.Seat==seat&&w.Kind==Hull.Worker).OrderBy(w=>w.Id).ToArray();
            var workers=Crew(game);
            int observer=workers[workers.Length/2].Id;
            foreach(var w in workers)
                if(w.Id!=observer) Order(game,seat,Maneuver.Gather,w.Id,home);
            Order(game,seat,Maneuver.Duty,observer,(int)Duty.Service);
            var opening=game.SaveState();
            var hidden=game.HeldResourceCut(seat);
            Require(hidden.Remaining[rare]<0&&Crew(game).Count(w=>w.NodeId==home)==workers.Length-1,
                "Expected the preceding unsurveyed cut with occupied alloy lanes.");
            game.ThinkControllers(watch:true);
            Require(!Crew(game).Any(w=>w.NodeId==rare),"A prospect alone diverted an alloy worker.");

            foreach(bool spare in new[]{false,true})
            {
                var next=Duel.RestoreState(opening);
                next.SetObserverFixture(observer,map.PickupAt(rare,0));
                Order(next,seat,Maneuver.Duty,observer,(int)Duty.Service);
                if(!spare) Order(next,seat,Maneuver.Duty,workers[0].Id,(int)Duty.Service);
                var report=next.HeldResourceCut(seat);
                Require(report.Observed(rare)&&report.Remaining[rare]>0&&
                    Crew(next).Where(w=>w.NodeId==home).All(w=>w.Cargo==0&&w.WorkTicks==0&&w.State==Work.Gather),
                    "No real rare survey or no spare worker between alloy trips.");
                int alloy=Crew(next).Count(w=>w.NodeId==home);
                next.ThinkControllers(watch:true);
                var revised=Crew(next);
                int moved=spare ? 1 : 0;
                Require(revised.Count(w=>w.NodeId==rare)==moved&&revised.Count(w=>w.NodeId==home)==alloy-moved&&
                    revised.Single(w=>w.Id==observer).Duty==Duty.Service,
                    "An empty gatherer missed a legal rare lane or displaced essential alloy or service work.");
            }
            Console.WriteLine("PASS unsurveyed, essential alloy shift and one spare rare dispatch");
        }

        private static void PaidBidCheck(Duel game)
        {
            using var journal=Scenario.Record(game,Duel.Rate,1);
            int worker=Own(game,0,Hull.Worker).Id;
            var lot=LotPoint(game,0,worker,Hull.Tower,0);
            Scenario.Order(game,0,new Directive(Maneuver.PlaceTower,worker,lot.X,lot.Y));
            var paid=Actor(game,0,worker);
            Require(paid.Placement && paid.PaidAlloy==game.Config.Price(Hull.Tower),"Missing first paid approach");
            game.Think(0);
            var next=game.View(0);
            var prior=Actor(game,0,worker);
            Require(prior.Placement && prior.PaidAlloy==paid.PaidAlloy && prior.PlannedKind==Hull.Tower &&
                (prior.PlannedX,prior.PlannedY)==lot,"A second order displaced the paid worker.");
            Require(next.Units.Any(c=>c.Seat==0 && c.Id!=worker && c.Placement && c.PlannedKind==Hull.Depot &&
                c.PaidAlloy==game.Config.Price(Hull.Depot)),"A pending tower prevented an independent depot.");
            game.Step();
            var commands=journal.Capture().Inputs.Where(i=>i.Accepted && i.Origin==InputOrigin.Controller && i.Seat==0).ToArray();
            Require(commands.Count(i=>i.Order.Action==Maneuver.PlaceDepot)==1 && !commands.Any(i=>i.Order.Unit==worker),
                "The controller replaced a paid claim or issued the depot twice.");
            CapacityReplay(journal,game);
            Console.WriteLine("PASS occupied paid tower preserved beside a fresh independent depot and matching replay");
        }
    }
}
