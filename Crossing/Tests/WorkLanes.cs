#nullable enable
using System;
using System.IO;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Staging and independent accounting only. No game or controller
        // logic receives the authority's complete deposit geometry.
        internal RidgeMap ResourceFixtureMap => layout;
        internal RidgeMap OccupiedFixtureGround => CurrentPassages;

        // Independent standing-order check. Inspect the actual available
        // pickup and receiver paths, then measure their segments separately.
        // Do not run SeekSupply or reuse its selected destination or ranking.
        internal (int Node,double Distance)[] AlternateHauls(int workerId,DuelView view,int home)
        {
            var worker=Find(workerId)!;
            if(worker.Seat!=view.Seat || worker.Duty!=Duty.Alloy || view.Config.Fog)
                throw new InvalidOperationException("Need the assigned worker and disclosed alternatives");
            var map=view.Layout;
            static double Length(double x,double y,System.Collections.Generic.Stack<(int X,int Y)> path)
            {
                double result=0;
                foreach(var p in path)
                {
                    double dx=p.X-x,dy=p.Y-y;
                    result+=Math.Sqrt(dx*dx+dy*dy);
                    (x,y)=p;
                }
                return result;
            }
            var options=new System.Collections.Generic.List<(int Node,double Distance)>();
            var candidates=Enumerable.Range(0,map.DrySites).Where(i=>i!=home && view.Observed(i) &&
                view.Remaining[i]>0 && map.TrySite(i,out var field) && !IsRare(field.Type))
                .Select(i=>(Node:i,Lane:RidgeLane(worker,i))).Where(p=>p.Lane>=0)
                .Select(p=>(p.Node,p.Lane,At:map.PickupAt(p.Node,p.Lane)))
                .OrderBy(p=>Distance2(worker,p.At.X,p.At.Y));
            double second=double.PositiveInfinity;
            foreach(var p in candidates)
            {
                if(Distance2(worker,p.At.X,p.At.Y)>second*second) break;
                var outward=FieldRoute(worker,p.At.X,p.At.Y);
                if(outward==null || !SafeTrip(worker,outward) ||
                    !TryReceiver(worker,p.Node,p.Lane,p.At.X,p.At.Y,out int receiver,out _,out var inward,out _) ||
                    receiver<=0 || inward==null) continue;
                options.Add((p.Node,Length(worker.X,worker.Y,outward)+Length(p.At.X,p.At.Y,inward)));
                if(options.Count>=2) second=options.OrderBy(option=>option.Distance).ElementAt(1).Distance;
            }
            return options.OrderBy(option=>option.Distance).ThenBy(option=>option.Node).Take(2).ToArray();
        }
    }

    public static partial class DuelChecks
    {
        // A new resource wall may be discovered only after the worker
        // leaves. The two starts differ in that one private coordinate.
        // Movement, discovery, founding, receipts and refunds are live.
        internal static void ObstructedConstruction()
        {
            const int seat=0;
            var cfg=Preset((GridField("sightPercent"),50),(GridField("startAlloy"),1000),
                (GridField("startingWorkers"),2),(GridField("weatherTicks"),0));
            var survey=RidgeMap.Reference;
            var original=survey.WithPrivateDeposits();
            var changed=survey.WithPrivateDeposits();
            Duel Open(RidgeMap host)
            {
                var d=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,solo:true,survey:host);
                CommitRoster(d);
                return d;
            }
            var blocked=Open(original);
            var initial=blocked.View(seat);
            int worker=Own(blocked,seat,Hull.Worker).Id;
            int gap=2*RidgeTactics.MaximumSight(cfg,cfg.Sight(Hull.Worker))+4*Clearance;
            var host=blocked.OccupiedFixtureGround;
            var ids=Enumerable.Range(0,host.SiteTotal);
            (int Id,RidgeMap Other,RidgeSite Lot,(int X,int Y) Stand) Contrast()
            {
                for(int id=0;id<host.DrySites;id++)
                {
                    if(host.CoastNode(id) || host.DepositClass(id).Type==0 ||
                        !host.Active(cfg,id) || initial.KnownSeam(id) ||
                        blocked.View(1).KnownSeam(id) || original.Site(id)==changed.Site(id)) continue;
                    SeamMask visible=default;
                    for(int i=0;i<host.DrySites;i++)
                        if(i!=id && host.Active(cfg,i)) visible=visible.With(i);
                    var without=host.WithDisclosedDeposits(visible);
                    var rows=ids.Select(i=>{
                        var q=(i==id ? changed : original).Site(i);
                        return (i,q.X,q.Y);
                    }).ToArray();
                    RidgeMap other;
                    try { other=survey.Survey.WithDeposits(rows,true,ids.Select(original.DepositYield).ToArray()); }
                    catch(ArgumentException) { continue; } // Neighbouring fields can overlap in a mixed layout.
                    var open=other.WithActiveDeposits(cfg);
                    var p=original.Site(id);
                    var shifted=changed.Site(id);
                    var ore=host.Scale.DryOre(p.Type);
                    var plate=host.Scale.Site(Hull.Depot);
                    foreach(int side in new[]{1,-1})
                    foreach(int offset in new[]{0,plate.HalfY,-plate.HalfY})
                    {
                        if(side*(shifted.X-p.X)>0) continue;
                        int x=p.X+side*(ore.HalfX+plate.HalfX-Clearance),y=p.Y+offset;
                        var lot=RidgeSiting.Site(host,0,seat,Hull.Depot,x,y);
                        var stand=(X:x+side*(lot.HalfX+gap),Y:y);
                        if(!blocked.OpenForStage(worker,stand.X,stand.Y) || host.Fits(lot) || !without.Fits(lot) ||
                            !open.Fits(lot) || !initial.Layout.Fits(lot)) continue;
                        if(RidgeSiting.WorkFaces(host,lot).Any(face=>
                            RidgeConvoy.Clear(host,Hull.Worker,stand.X,stand.Y,face.X,face.Y) &&
                            RidgeConvoy.Clear(open,Hull.Worker,stand.X,stand.Y,face.X,face.Y)))
                            return (id,other,lot,stand);
                    }
                }
                throw new InvalidOperationException("Missing legal hidden-seam contrast and shared approach");
            }
            var (node,alternative,site,approach)=Contrast();
            var clear=Open(alternative);
            var place=new Directive(Maneuver.PlaceDepot,worker,site.X,site.Y);
            int cost=cfg.Price(Hull.Depot),before=initial.Stock;
            foreach(var game in new[]{blocked,clear})
            {
                game.StageReach(worker,approach);
                game.Step();
                var v=game.View(seat);
                string issue=RidgeSiting.Probe(v,worker,Hull.Depot,site.X,site.Y);
                Require(!v.KnownSeam(node) && !v.Layout.TrySite(node,out _) && issue.Length==0,
                    $"Unsuitable dispatch lot, occupied={game==blocked} known={v.KnownSeam(node)} at {approach} node {node} {issue}");
                Scenario.Staged(game);
                Scenario.Order(game,seat,place);
                var paid=Actor(game,seat,worker);
                Require(paid.Placement && !paid.RouteHeld && paid.FoundationId==0 &&
                    paid.PaidAlloy==cost && game.View(seat).Stock==before-cost &&
                    !game.View(seat).DepositBlocksPlan(worker) &&
                    !game.ConstructionInput().DepositBlocksPlan(worker),"Hidden ore affected escrow or plan");
            }
            Require(SeatPacket(blocked.View(seat)).SequenceEqual(SeatPacket(clear.View(seat))),
                "Same legal approach revealed private geometry");
            foreach(var game in new[]{blocked,clear})
            {
                int bound=4*gap*Duel.Rate/cfg.Speed(Hull.Worker,initial.Own);
                Scenario.Until(game,bound,()=>game.BidSettled(worker),"Remote paid worker approach");
            }
            // The nearest legal work face can be beyond the lip of a
            // ridge. A hold does not make its cause known. Bring a second
            // observer to the actual field before testing the refund.
            if(!blocked.View(seat).KnownSeam(node))
            {
                Require(!blocked.View(seat).DepositBlocksPlan(worker) &&
                    !blocked.ConstructionInput().DepositBlocksPlan(worker),"A blind hold disclosed a deposit");
                var witness=blocked.View(seat).Units.Single(c=>c.Seat==seat && c.Kind==Hull.Worker && c.Id!=worker);
                var field=Enumerable.Range(0,SlotCount).OrderBy(i=>Math.Abs(i-SlotCount/2))
                    .Select(i=>host.PickupAt(node,i)).First(p=>blocked.OpenForStage(witness.Id,p.X,p.Y));
                blocked.StageReach(witness.Id,field);
                blocked.Step();
                blocked.StageReach(witness.Id,(witness.X,witness.Y));
                blocked.Step();
            }
            var human=blocked.View(seat);
            var stuck=Actor(blocked,seat,worker);
            var successful=Actor(clear,seat,worker);
            Require(stuck.RouteHeld && stuck.Standby==Standby.NoLane && stuck.Placement &&
                stuck.FoundationId==0 && stuck.PaidAlloy==cost && human.Stock==before-cost &&
                human.KnownSeam(node) && human.DepositBlocksPlan(worker) &&
                blocked.ConstructionInput().DepositBlocksPlan(worker) &&
                !blocked.View(1).DepositBlocksPlan(worker) && !clear.View(seat).DepositBlocksPlan(worker) &&
                successful.FoundationId>0 && clear.View(seat).Stock==before-cost,
                $"Discovery or opening mismatch at {site.X},{site.Y} node {node} held {stuck.RouteHeld} "+
                $"known {human.KnownSeam(node)} blocked {human.DepositBlocksPlan(worker)} clear {successful.FoundationId}");
            var point=blocked.Recording!.Capture();
            // The player may deliberately keep the commission. Close its
            // deposit through Solo Admin. A genuine opening allows the same
            // worker to found the same site with the original payment.
            var reopened=Scenario.Fork(point,blocked.Tick);
            int type=host.DepositClass(node).Type;
            var material=IsRare(type) ? "rare" : "alloy";
            Adjust(reopened,GridField(material+"Region"),type>=3 ? 2 : 1);
            Adjust(reopened,GridField(material+"Fronts"),1);
            var vacant=reopened.View(seat);
            Require(!vacant.Layout.TrySite(node,out _) && vacant.Layout.Fits(site) &&
                !vacant.DepositBlocksPlan(worker) && Actor(reopened,seat,worker).PaidAlloy==cost,
                "Closed field blocked a paid retry or lost escrow");
            Until(reopened,2*Duel.Rate,()=>Actor(reopened,seat,worker).FoundationId>0,
                "Held builder failed to retry after the lot cleared");
            var paidSite=Actor(reopened,seat,Actor(reopened,seat,worker).FoundationId);
            Require(paidSite.Kind==Hull.Depot && (paidSite.X,paidSite.Y)==(site.X,site.Y) &&
                paidSite.PaidAlloy==cost && Actor(reopened,seat,worker).PaidAlloy==0 &&
                reopened.View(seat).Stock==before-cost,"Retry moved the foundation or changed the charge");
            var bot=Scenario.Fork(point,blocked.Tick);
            Until(bot,cfg.ThinkTicks,()=>cfg.PlanDue(bot.Tick),"Held-site decision tick");
            bot.ThinkSelectedControllers(new[]{seat});
            var stops=bot.Recording!.Capture().Inputs.Where(i=>i.Origin==InputOrigin.Controller &&
                i.Order.Action==Maneuver.Stop && i.Order.Unit==worker).ToArray();
            Require(stops.Length==1 && stops[0].Accepted && !Actor(bot,seat,worker).Placement &&
                Actor(bot,seat,worker).PaidAlloy==0,"Controller failed to release its held deposit site");
            Advance(blocked,Duel.Rate);
            Require(Actor(blocked,seat,worker).PaidAlloy==cost && blocked.View(seat).Stock==before-cost,
                "Paid player job cancelled without consent");
            Order(blocked,seat,Maneuver.Stop,worker);
            Require(blocked.View(seat).Stock==before && Actor(blocked,seat,worker).PaidAlloy==0 &&
                !blocked.View(seat).DepositBlocksPlan(worker),"Player Stop failed to release escrow");
            Order(blocked,seat,Maneuver.Stop,worker);
            Require(blocked.View(seat).Stock==before && !blocked.Apply(seat,place),
                "Duplicate Stop credited twice or known blocked lot accepted");
            Console.WriteLine($"PASS field {node} hidden until approach, held cost {cost}, explicit and AI Stop, clear twin and same paid retry founded");
        }

        // Same physical placements. Only authorized yield inputs differ.
        // Group sums and authored amounts are independent of the balancing
        // rule, which must neither mint extra raw nor reveal an exact quote.
        internal static void DepositBudgets()
        {
            var survey=RidgeMap.Reference;
            var host=survey.WithPrivateDeposits();
            var ids=Enumerable.Range(0,host.SiteTotal);
            var rows=ids.Select(i=>(i,host.Site(i).X,host.Site(i).Y)).ToArray();
            var authored=survey.WithDeposits(rows,true,new ushort[rows.Length]);
            var codes=Enumerable.Repeat((ushort)1,rows.Length).ToArray();
            int node=host.Homelands.ToArray().Select(HomeNode).First(i=>
                host.Homelands.ToArray().Any(p=>HomeNode(p)!=i &&
                    host.DepositClass(HomeNode(p))==host.DepositClass(i)));
            codes[node]=ushort.MaxValue;
            var alternate=survey.WithDeposits(rows,true,codes);
            var hidden=alternate.WithDisclosedDeposits(default);
            Require(host.SameSurvey(alternate) && authored.WithDisclosedDeposits(default).SameDeposits(hidden) &&
                !hidden.TrySite(node,out _),"Private yield changed the public survey");
            foreach(int seats in new[]{RidgeCapacity.PairedSeats,RidgeCapacity.Participants})
            {
                var cfg=MatchFixtures.Rules(seats);
                long Budget(int id) => survey.Active(cfg,id) ? survey.Deposit(cfg,id,seats) : 0;
                foreach(var group in ids.GroupBy(i=>(host.Site(i).Seat,Home:host.Site(i).Type==0,
                    Rare:IsRare(host.Site(i).Type),Wet:host.WetNode(i),Coast:host.CoastNode(i))))
                {
                    long expected=group.Sum(Budget);
                    Require(group.Sum(i=>(long)Duel.InitialDeposit(host,cfg,i,seats))==expected &&
                        group.Sum(i=>(long)Duel.InitialDeposit(alternate,cfg,i,seats))==expected,
                        $"Raw reserve drift over {seats} seats {group.Key}");
                    foreach(int i in group)
                    {
                        int actual=Duel.InitialDeposit(host,cfg,i,seats);
                        var bounds=Duel.DepositRange(hidden,cfg,i,seats);
                        Require(Duel.InitialDeposit(authored,cfg,i,seats)==Budget(i) && actual>=bounds.Min &&
                            actual<=bounds.Max && (actual>0 || Budget(i)==0),"Unlawful field amount");
                    }
                }
                Require(Duel.InitialDeposit(alternate,cfg,node,seats)!=Budget(node),
                    "A public budget still determines every private field quantity");
                bool rejected=false;
                try { Duel.InitialDeposit(hidden,cfg,node,seats); }
                catch(InvalidOperationException) { rejected=true; }
                Require(rejected,"A disclosed map reconstructed a private yield");
            }
            Console.WriteLine("PASS exact authored and conserved group budgets, private host yield, no seat reconstruction");
        }

        // The host assigns physical homelands. Only the collector and
        // sight probes are staged. No grant follows from a resource class.
        internal static void ResourceOrderParity()
        {
            var people=MatchFixtures.People(3);
            var game=MatchFixtures.Open(new RidgeRoster(people));
            Scenario.Record(game);
            CommitRoster(game);
            foreach(int seat in new[]{2,0})
            {
                var start=game.View(seat);
                int home=HomeNode(start.HomePad);
                int privateRefusals=0;
                bool? witnessedWorker=null,witnessedIndustrial=null;
                // Only the test fixture locates the hidden witnesses.
                var map=game.ResourceFixtureMap;
                int worker=Own(game,seat,Hull.Worker).Id,hq=Own(game,seat,Hull.Base).Id;
                Require(start.HomePad==game.Deployment![seat].Pad && map.AcceptsHome(start.HomePad) &&
                    start.KnownSeam(home) && start.Layout.Site(home)==map.Site(home) &&
                    RidgeStanding.SupplyReason(start,home).Length==0,"Assigned starting economy");
                Order(game,seat,Maneuver.RallyNode,hq,home);
                Order(game,seat,Maneuver.Gather,worker,home);
                bool Append(int id,int node)=>game.Apply(seat,new Directive(Maneuver.Gather,id,node,flags:OrderFlags.Append));
                Require(Append(worker,home) && Actor(game,seat,worker).OrderInputs.Length==1,
                    $"Seat {seat} lost its queued supply");
                int workerQueued=Actor(game,seat,worker).OrderInputs.Length;
                int other=map.Homelands.ToArray().Where(p=>Enumerable.Range(0,game.SeatCount)
                    .All(s=>game.Deployment![s].Pad!=p)).Select(HomeNode).First(i=>!start.KnownSeam(i));
                int hidden=Enumerable.Range(0,map.DrySites).First(i=>!map.CoastNode(i) &&
                    start.TryProspect(i,out _) && !start.KnownSeam(i));
                int wet=Enumerable.Range(map.DrySites,map.SiteTotal-map.DrySites)
                    .First(i=>start.TryProspect(i,out _) && !start.KnownSeam(i));
                var seam=map.Site(home);
                var size=map.Scale.DryOre(seam.Type);
                var box=new RidgeSite(home,seat,Hull.Worker,seam.X,seam.Y,size.HalfX,size.HalfY,scale:map.Scale);
                var ground=game.OccupiedFixtureGround;
                var stand=Enumerable.Range(0,RidgeSite.Faces).Select(i=>RidgeConvoy.Door(box,Hull.Sluice,i))
                    .First(p=>game.OpenProjectStand(Hull.Sluice,p.X,p.Y) && ground.Visible(p.X,p.Y,seam.X,seam.Y));
                int rig=game.FleetActor(seat,Hull.Sluice,stand);
                var before=game.View(seat);
                var collector=Actor(game,seat,rig);
                var collect=new Directive(Maneuver.Gather,rig,home);
                if(!RidgeActions.HarvestAccess(before,collector,home))
                    Require(!game.Apply(seat,collect) && SeatPacket(before).SequenceEqual(SeatPacket(game.View(seat))),
                        $"Seat {seat} collector bypassed a refused starter approach");
                void Reject(int id)
                {
                    var view=game.View(seat);
                    var packet=SeatPacket(view);
                    Require(!game.Apply(seat,new Directive(Maneuver.RallyNode,hq,id)) &&
                        !game.Apply(seat,new Directive(Maneuver.Gather,worker,id)) && !Append(worker,id) &&
                        !RidgeActions.HarvestAccess(view,Actor(game,seat,rig),id) &&
                        !game.Apply(seat,new Directive(Maneuver.Gather,rig,id)) && !Append(rig,id) &&
                        packet.SequenceEqual(SeatPacket(game.View(seat))),
                        $"Seat {seat} probed or changed orders through deposit {id}");
                    privateRefusals++;
                }
                Reject(other); Reject(hidden); Reject(wet);
                Require(RidgeActions.HarvestReason(before,collector,hidden)=="Bring this deposit into sight.",
                    "Collector quoted an unsighted resource as discovered");

                // The starter's worker and collector can need the same face.
                // Exercise both order paths without requiring simultaneous use.
                Order(game,seat,Maneuver.Stop,worker);
                var released=game.View(seat);
                string quote=RidgeActions.HarvestReason(released,Actor(game,seat,rig),home);
                Require(RidgeActions.HarvestAccess(released,Actor(game,seat,rig),home) && quote.Length==0 &&
                    game.Apply(seat,collect) && Append(rig,home),
                    $"Seat {seat} collector {rig} at {stand} could not harvest starter {home} (quote: {quote})");
                int industrialQueued=Actor(game,seat,rig).OrderInputs.Length;
                // A rival occupied one homeland and another remained empty.
                // Each deposit becomes actionable only after a lawful sighting.
                if(seat==2)
                {
                    Order(game,seat,Maneuver.Stop,rig);
                    Order(game,seat,Maneuver.Gather,worker,home);
                    Require(Append(worker,home) && Actor(game,seat,worker).OrderInputs.Length==workerQueued,
                        "Starter orders were not restored for the rival-site queue control");
                    int occupied=HomeNode(game.View(1).HomePad);
                    game.SetObserverFixture(Own(game,seat,Hull.Patrol).Id,map.PickupAt(occupied,SlotCount/2));
                    var sight=game.View(seat);
                    Require(sight.Observed(occupied) && sight.Remaining[occupied]>0,"Missing surveyed rival starter");
                    Require(RidgeStanding.WorkerGatherEligibility(sight,sight.ReportedContact(worker)!,occupied)=="" &&
                        game.Apply(seat,new Directive(Maneuver.RallyNode,hq,occupied)) &&
                        Append(worker,occupied),"A surveyed rival starter refused legal worker orders");
                    var freeSite=map.Site(other);
                    var freeSize=map.Scale.DryOre(freeSite.Type);
                    var field=new RidgeSite(other,seat,Hull.Worker,freeSite.X,freeSite.Y,freeSize.HalfX,freeSize.HalfY,
                        scale:map.Scale);
                    ground=game.OccupiedFixtureGround;
                    var approach=Enumerable.Range(0,RidgeSite.Faces).Select(i=>RidgeConvoy.Door(field,Hull.Sluice,i))
                        .First(p=>game.OpenForStage(rig,p.X,p.Y) && ground.Visible(p.X,p.Y,freeSite.X,freeSite.Y));
                    game.SetObserverFixture(rig,approach);
                    var atFace=game.View(seat);
                    var reason=RidgeActions.HarvestReason(atFace,atFace.ReportedContact(rig)!,other);
                    Require(atFace.Observed(other) && atFace.Remaining[other]>0 &&
                        reason=="" && game.Apply(seat,new Directive(Maneuver.Gather,rig,other)) && Append(rig,other),
                        $"Unchosen industrial field refused after observation {reason} amount {atFace.Remaining[other]}");
                    witnessedWorker=sight.Observed(occupied);
                    witnessedIndustrial=atFace.Observed(other);
                }
                Scenario.ObserveOutcome($"ResourceOrderParity/worker-industrial-parity/seat-{seat}", new {
                    Owned = start.KnownSeam(home), Refusals = privateRefusals,
                    WorkerQueued = workerQueued, IndustrialQueued = industrialQueued,
                    WitnessedWorker = witnessedWorker, WitnessedIndustrial = witnessedIndustrial
                }, "RIDGE_SCENARIOS.DuelChecks.ResourceOrderParity");
            }
            Console.WriteLine("PASS assigned and third-seat resource orders, private prospects and industrial parity");
        }

        // Only the starting positions and a near-empty field are staged.
        // Each side must still claim its own face, pay the full work cost,
        // and compete for remaining raw only at the final pickup.
        internal static void ContestedSupply()
        {
            var people=MatchFixtures.People(3);
            var cfg=Preset((GridField("capacity"),MatchFixtures.Rules(3).Capacity),
                (GridField("startingWorkers"),1),(GridField("startingGuards"),0),
                (GridField("gatherTicks"),RidgeConfig.Setting(GridField("gatherTicks")).Min),
                (GridField("weatherTicks"),0),(GridField("worksEnabled"),0),
                (GridField("startAlloy"),RidgeConfig.Standard.Price(Hull.Depot)),
                (GridField("alloyRecovery"),125));
            var start=new Duel(new RidgeDeployment(new RidgeRoster(people),RidgeMap.Reference,cfg));
            CommitRoster(start);
            int[] ids={-1,Own(start,1,Hull.Worker).Id,Own(start,2,Hull.Worker).Id};
            for(int seat=1;seat<=2;seat++)
                foreach(var u in start.View(seat).Units.Where(c=>c.Seat==seat && RidgeStanding.Armed(c.Kind)))
                    Order(start,seat,Maneuver.Stance,u.Id,(int)FirePolicy.Hold);
            int node=HomeNode(start.View(1).HomePad);
            var map=start.View(1).Layout;
            Require(!start.View(2).KnownSeam(node) && start.View(1).Hostile(2),"Missing hostile hidden home");
            foreach(int seat in new[]{1,2})
                start.SetObserverFixture(ids[seat],map.PickupAt(node,seat==1 ? 0 : SlotCount-1));
            start.HarvestRemainder(node,1);
            start.Step();
            var point=start.CaptureCheckpoint();
            int tied=-1;
            foreach(var trial in new[]{(First:1,Delay:0),(First:2,Delay:0),(First:1,Delay:1),(First:2,Delay:1)})
            {
                var game=point.Restore();
                using var history=Scenario.Record(game);
                int opening=game.Tick;
                void Assign(int seat)
                {
                    int actor=ids[seat];
                    var cut=game.View(seat);
                    Require(cut.Observed(node) && cut.Remaining[node]==1 &&
                        RidgeStanding.WorkerGatherEligibility(cut,cut.ReportedContact(actor)!,node)=="",
                        $"Seat {seat} blocked on the visible final unit");
                    var prior=SeatPacket(cut);
                    Require(!game.Apply(3-seat,new Directive(Maneuver.Gather,actor,node)) &&
                        prior.SequenceEqual(SeatPacket(game.View(seat))),"Unauthorized gather changed the owner's report");
                    // This is a deliberately contested pickup in range of
                    // hostile forces. A player may commit both return legs.
                    Scenario.Order(game,seat,new Directive(Maneuver.Gather,actor,node,flags:OrderFlags.Direct));
                    Require(At(Actor(game,seat,actor),map.PickupAt(node,game.HarvestSample(actor).Face)),
                        "Collector was assigned a different or unreachable work face");
                }
                string predicate=$"ContestedSupply/first-{trial.First}-delay-{trial.Delay}";
                var gameplay=Scenario.TimedGameplay(game,predicate);
                Assign(trial.First);
                if(trial.Delay>0) game.Step();
                Assign(3-trial.First);
                Advance(game,cfg.GatherTicks-1-trial.Delay);
                foreach(int seat in new[]{1,2})
                {
                    var sample=game.HarvestSample(ids[seat]);
                    Require(sample.Cargo==0 && sample.WorkTicks==(seat==trial.First ? 1 : 1+trial.Delay) &&
                        game.View(seat).Remaining[node]==1 && game.View(seat).Delivered==0,
                        $"Invalid pickup reservation at {game.Tick} seat {seat} {sample}");
                }
                game.Step();
                int winner=game.HarvestSample(ids[1]).Cargo==1 ? 1 : 2;
                var got=game.HarvestSample(ids[winner]);
                Require(got.Cargo==1 && got.Source==node && game.HarvestSample(ids[3-winner]).Cargo==0 &&
                    game.View(1).Remaining[node]==0 && game.View(1).Delivered==0 && game.View(2).Delivered==0 &&
                    game.View(1).Stock==cfg.Price(Hull.Depot) && game.View(2).Stock==cfg.Price(Hull.Depot),
                    "Last unit duplicated, lost or credited before arrival");
                if(trial.Delay>0) Require(winner==trial.First,"Late collector took the completed pickup");
                else if(tied<0) tied=winner;
                else Require(winner==tied,"Reversing order submission changed a simultaneous pickup");
                gameplay.Dispose();
                var cursor=RecordedMatch.Read(history.Capture().Encode()).Open(game.Tick);
                cursor.Seek(opening);
                cursor.Seek(game.Tick);
                bool replay=game.SaveState().SequenceEqual(cursor.Game.SaveState());
                Require(replay,"Contested pickup replay diverged");
                Scenario.ObserveOutcome(predicate, new {
                    Winner = winner, Raw = got.Cargo, OtherRaw = game.HarvestSample(ids[3-winner]).Cargo,
                    Remaining = game.View(1).Remaining[node],
                    FirstCredit = game.View(1).Delivered, SecondCredit = game.View(2).Delivered, Replay = replay
                }, "RIDGE_SCENARIOS.DuelChecks.ContestedSupply");
                Console.WriteLine($"PASS final raw arrival {trial.First}+{trial.Delay} winner {winner} at {game.Tick}");
            }
        }

        // Pay for a forward receiver on a rival's surveyed home and carry
        // the actual last partial load there. The only staged inputs are the
        // witness position and the ore already extracted from that seam.
        internal static void ContestedDelivery()
        {
            var map=RidgeMap.Reference.WithPrivateDeposits();
            DeliveryAtOccupiedHome(map,false);
            DeliveryAtOccupiedHome(map,true);
        }

        private static void DeliveryAtOccupiedHome(RidgeMap host,bool allied)
        {
            const int owner=1,entrant=2;
            var people=MatchFixtures.People(3);
            int grant=allied ? 1<<entrant : 0;
            people[owner]=new RidgeParticipant(owner,owner,Side.FarShore,RidgeController.Human,
                sight:grant,control:grant);
            people[entrant]=new RidgeParticipant(entrant,allied ? owner : entrant,Side.Custodians,
                RidgeController.Human);
            var cfg=Preset((GridField("capacity"),MatchFixtures.Rules(3).Capacity),
                (GridField("startingWorkers"),1),(GridField("startingGuards"),0),
                (GridField("weatherTicks"),0),(GridField("worksEnabled"),0),
                (GridField("startAlloy"),RidgeConfig.Standard.Price(Hull.Depot)),
                (GridField("Depot.ticks"),RidgeConfig.Setting(GridField("Depot.ticks")).Min),
                (GridField("Worker.speedMm"),RidgeConfig.Setting(GridField("Worker.speedMm")).Max),
                (GridField("gatherTicks"),RidgeConfig.Setting(GridField("gatherTicks")).Min),
                (GridField("alloyRecovery"),125));
            var game=new Duel(new RidgeDeployment(new RidgeRoster(people),host,cfg));
            CommitRoster(game);
            foreach(int seat in new[]{owner,entrant})
                foreach(var c in game.View(seat).Units.Where(c=>c.Seat==seat && RidgeStanding.Armed(c.Kind)))
                    Order(game,seat,Maneuver.Stance,c.Id,(int)FirePolicy.Hold);
            int worker=Own(game,entrant,Hull.Worker).Id,node=HomeNode(game.View(owner).HomePad);
            int raw=cfg.Load(false)-1;
            var face=game.View(owner).Layout.PickupAt(node,SlotCount-1);
            game.HarvestRemainder(node,raw);
            game.SetObserverFixture(worker,face);
            game.Step();
            game=game.CaptureCheckpoint().Restore();
            using var history=Scenario.Record(game);
            var view=game.View(entrant);
            var map=view.Layout;
            Require(view.Observed(node) && view.Remaining[node]==raw && view.Hostile(owner)!=allied &&
                game.View(owner).Controls(entrant)==allied && game.CanSeeThrough(owner,entrant)==allied &&
                !view.Controls(owner) && !game.CanSeeThrough(entrant,owner),
                "Missing legal survey or incorrect control grant at occupied home");
            Directive? bid=null;
            int pitch=RidgeMap.ReliefPitch;
            // The occupied home may have a clear pickup but no depot-sized
            // foundation on its apron. Keep the same seam and search the
            // existing surveyed approach window before declaring refusal.
            for(int ring=1;ring<=RidgeHomestead.SearchReach/pitch && bid==null;ring++)
            for(int column=-ring;column<=ring && bid==null;column++)
            foreach(var delta in new[]{(ring,column),(-ring,column),(column,ring),(column,-ring)})
            {
                int x=face.X+delta.Item1*pitch,y=face.Y+delta.Item2*pitch;
                var lot=RidgeSiting.Site(map,0,entrant,Hull.Depot,x,y);
                if(!map.Fits(lot) || RidgeSiting.InUse(view,lot,worker) ||
                    RidgeSiting.Probe(view,worker,Hull.Depot,x,y).Length!=0) continue;
                if(!RidgeSiting.WorkFaces(map,lot).Any(p=>RidgeConvoy.Clear(map,Hull.Worker,face.X,face.Y,p.X,p.Y))) continue;
                bid=new Directive(Maneuver.PlaceDepot,worker,x,y,flags:OrderFlags.Direct);
                break;
            }
            string predicate=$"ContestedDelivery/{(allied ? "allied-grant" : "hostile")}";
            var gameplay=Scenario.TimedGameplay(game,predicate);
            Scenario.Order(game,entrant,bid ?? throw new InvalidOperationException("No lawful forward depot site"));
            Require(game.View(entrant).Stock==view.Stock-cfg.Price(Hull.Depot),"Receiver was not paid for");
            Until(game,game.Config.Duration(Hull.Depot)+60*Duel.Rate,
                ()=>game.View(entrant).Units.Any(c=>c.Seat==entrant && c.Kind==Hull.Depot && c.BuildTicks==0),
                "Rival-site receiver did not open");
            int receiver=Own(game,entrant,Hull.Depot).Id;
            var before=game.View(entrant);
            var dispatch=new Directive(Maneuver.Gather,worker,node,flags:OrderFlags.Direct);
            // Shared control permits troop movements, never a claim on a
            // teammate's worker, source or treasury.
            Require(!game.Apply(owner,dispatch) && game.HarvestSample(worker).Cargo==0,
                "Other seat redirected the claimant before pickup");
            Scenario.Order(game,entrant,dispatch);
            Until(game,60*Duel.Rate,()=>game.HarvestSample(worker).Cargo>0,"No rival-site pickup");
            var load=game.HarvestSample(worker);
            Require(load.Source==node && load.Cargo==raw && load.Receiver==receiver &&
                game.View(entrant).Remaining[node]==0 && game.View(entrant).Stock==before.Stock &&
                game.View(entrant).Delivered==before.Delivered && game.View(owner).Delivered==0,
                $"Pickup was lost, stolen or credited early {load}");
            Require(!game.Apply(owner,dispatch) && game.HarvestSample(worker)==load,
                "Other seat redirected a loaded worker");
            Order(game,entrant,Maneuver.Stop,worker);
            Scenario.Order(game,entrant,dispatch);
            Scenario.Order(game,entrant,dispatch);
            int loaded=game.Tick;
            Until(game,60*Duel.Rate,()=>game.HarvestSample(worker).Cargo==0,"Rival-site cargo stranded");
            var after=game.View(entrant);
            var paid=Actor(game,entrant,worker);
            int credit=raw*cfg.RecoveryRate(false);
            var site=new RidgeSite(Actor(game,entrant,receiver));
            var end=(paid.X,paid.Y);
            bool unloaded=Enumerable.Range(0,SlotCount).Any(i=>site.Delivery(i,true)==end || site.Delivery(i,false)==end) ||
                Enumerable.Range(0,RidgeSite.Faces).Any(i=>site.Approach(i)==end);
            Require(unloaded &&
                after.Delivered==before.Delivered+credit/100 && after.Stock==before.Stock+credit/100 &&
                after.AlloyFraction==credit%100 && game.View(owner).Delivered==0 &&
                !game.Apply(entrant,dispatch),"Invalid or repeated credit on rival-site delivery");
            gameplay.Dispose();
            var cursor=RecordedMatch.Read(history.Capture().Encode()).Open(game.Tick);
            cursor.Seek(loaded);
            Require(cursor.Game.HarvestSample(worker).Cargo==raw,"Restore lost uncredited load");
            cursor.Seek(game.Tick);
            bool replay=game.SaveState().SequenceEqual(cursor.Game.SaveState());
            Require(replay,"Settlement replay diverged");
            Scenario.ObserveOutcome(predicate, new {
                Hostile = view.Hostile(owner), Grant = game.View(owner).Controls(entrant),
                Debit = view.Stock-before.Stock, Quote = cfg.Price(Hull.Depot), Raw = load.Cargo,
                Rate = cfg.RecoveryRate(false), Paid = after.Delivered-before.Delivered,
                Stock = after.Stock-before.Stock, Fraction = after.AlloyFraction, RivalPaid = game.View(owner).Delivered,
                Unloaded = unloaded, Replay = replay
            }, "RIDGE_SCENARIOS.DuelChecks.ContestedDelivery");
            Console.WriteLine($"PASS occupied home allied={allied} {node} paid depot {receiver} delivery {raw} raw {credit}/100 at tick {game.Tick}");
        }

        // A real recruit reaches an already-full ore face. No units, money,
        // damage or map positions are injected after setup.
        internal static void WorkLanes()
        {
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                // Keep the home apron visible without revealing a second job.
                int fog=GridField("fog"),phase=GridField("weatherTicks"),night=GridField("nightSight");
                int interval=RidgeConfig.Setting(phase).Step;
                var cfg=Preset((GridField("Worker.ticks"),30),(GridField("startingWorkers"),SlotCount),
                    (GridField("startingGuards"),0),(GridField("alloyFronts"),2),(GridField("sightPercent"),50),(fog,1),
                    (night,RidgeConfig.Setting(night).Min));
                var d=SupplyMatch(cfg,RidgeMap.Reference);
                // Keep clear daylight through the opening, then use a legal
                // phase edit to reach night without any new orders or units.
                Advance(d,2*interval);
                var initial=d.View(seat);
                int home=Own(d,seat,Hull.Base).Id, node=HomeNode(initial.HomePad);
                var starters=initial.Units.Where(a=>a.Seat==seat && a.Kind==Hull.Worker).Select(a=>a.Id).ToArray();
                Contact Get(int id)=>Actor(d,seat,id);
                // Give the recruit a witnessed approach to the same pickup as
                // the first worker. A distant exit may require crossing fog.
                var receiver=new RidgeSite(Get(home));
                var handoff=initial.Layout.PickupAt(node,0);
                var goal=receiver.Delivery(0,receiver.ToLocal(handoff.X,handoff.Y).Y<0);
                string predicate=$"WorkLanes/seat-{seat}";
                var recruitment=Scenario.TimedGameplay(d,predicate+"/recruit-and-reserve");
                Order(d,seat,Maneuver.Rally,home,goal.X,goal.Y);
                Order(d,seat,Maneuver.Train,home,(int)Hull.Worker);
                Until(d,cfg.Duration(Hull.Worker)+Duel.Rate,()=>Get(home).Queued==0,"New hauler blocked");
                int reserve=d.View(seat).Units.Single(a=>a.Seat==seat && a.Kind==Hull.Worker && !starters.Contains(a.Id)).Id;
                Until(d,2*RidgeHomestead.Radius*Duel.Rate/d.MarchSpeed(reserve),()=>At(Get(reserve),goal),
                    $"Seat {seat} recruit never reached the witnessed loading lane");
                foreach(int id in starters.Append(reserve)) Order(d,seat,Maneuver.Duty,id,(int)Duty.Alloy);
                d.Step();
                var full=starters.Select(Get).ToArray();
                Require(full.All(u=>u.NodeId==node) && full.Select(u=>(u.TargetX,u.TargetY)).Distinct().Count()==SlotCount,
                    "Two allied haulers owned one pickup");
                Require(Get(reserve).NodeId<0 && Get(reserve).Standby==Standby.NoLane &&
                    !d.Apply(seat,new Directive(Maneuver.Gather,reserve,node)) && Get(reserve).Duty==Duty.Alloy,
                    "Overbooked a full yard or canceled duty on a refused order");
                int left=starters[0];
                Order(d,seat,Maneuver.Stop,left);
                Require(!Duel.TargetOverlap(Hull.Worker,full[0].TargetX,full[0].TargetY,Hull.Worker,
                    Get(left).TargetX,Get(left).TargetY,initial.Layout.Scale),"Stopped worker still physically blocks the vacancy");
                Until(d,Duel.Rate,()=>Get(reserve).NodeId==node,"Released job remained reserved");
                Require(Get(left).Duty==Duty.Off && Get(left).NodeId<0 && Get(reserve).TargetX==full[0].TargetX &&
                    Get(reserve).TargetY==full[0].TargetY,"Reassigned the wrong vacancy");

                // Compare the actual outbound and loaded paths. Preserve the
                // blind cut for the refusal on the very same winning seam.
                var blind=Scenario.Staged(d.CaptureCheckpoint().Restore());
                Adjust(d,fog,0);
                Order(d,seat,Maneuver.Duty,left,(int)Duty.Alloy);
                var options=d.AlternateHauls(left,d.View(seat),node);
                Require(options.Length==2 && options[0].Distance<options[1].Distance,
                    $"Seat {seat} needs two distinct usable alloy circuits");
                int closer=options[0].Node;
                recruitment.Dispose();
                // Solo's bot has a private report. Only its human seat
                // can round-trip the report through the live channel.
                byte[] Report(DuelView view)
                {
                    if(view.Seat==0) return SeatPacket(view);
                    using var bytes=new MemoryStream();
                    using var writer=new BinaryWriter(bytes);
                    DuelWire.WriteView(writer,view);
                    return bytes.ToArray();
                }
                var unseen=blind.View(seat);
                Require(!unseen.Observed(closer) && !unseen.KnownSeam(closer) && unseen.Remaining[closer]<0 &&
                    !blind.Apply(seat,new Directive(Maneuver.Gather,left,closer)) &&
                    Report(unseen).SequenceEqual(Report(blind.View(seat))),
                    "Alternate supply should start undiscovered");
                using var visibility=Scenario.TimedGameplay(d,predicate+"/visibility-and-stop");
                d.Step();
                Require(Get(left).NodeId==closer,$"Seat {seat} ignored shorter haul {closer} in favor of {Get(left).NodeId}");
                // A dated survey can outlive sight of the deposit. The work
                // face is nearer than the seam centre and can still be lit.
                // Prove the actual destination goes dark before requiring a stop.
                var hand=Get(left);
                int tx=hand.TargetX,ty=hand.TargetY;
                var exposed=d.View(seat);
                Require(exposed.Observed(closer) && RidgeVision.Current(exposed,tx,ty),
                    "Dispatch lacked current sight of the supply route");
                Adjust(d,fog,1);
                var day=d.View(seat);
                bool daySight=RidgeVision.Current(day,tx,ty);
                Adjust(d,phase,interval);
                var hidden=d.View(seat);
                Require(RidgeTactics.Light(hidden.Config,d.Tick)==hidden.Config.NightSight,"Expected night");
                Require(hidden.KnownSeam(closer) && !hidden.Observed(closer) &&
                    hidden.Remaining[closer]==exposed.Remaining[closer] &&
                    hidden.SurveyTick(closer)==exposed.SurveyTick(closer) && !RidgeVision.Current(hidden,tx,ty),
                    "A dated survey must not supply live sight of the pickup");
                Until(d,Duel.Rate,()=>Get(left).NodeId<0 && Get(left).Standby==Standby.Unsafe,
                    "Lost visibility of a queued trip but kept following it");
                var unsafeTrip=Get(left);
                Console.WriteLine($"PASS seat {seat} survey {hidden.SurveyTick(closer)}, pickup sight by day {daySight}, hidden by night, stopped at {d.Tick}");
                foreach(int id in starters.Append(reserve)) Order(d,seat,Maneuver.Stop,id);
                Adjust(d,fog,0);
                Advance(d,2*Duel.Rate);
                Require(starters.Append(reserve).Select(Get).All(u=>u.Duty==Duty.Off && u.State==Work.Idle && u.NodeId<0) &&
                    d.View(seat).Stock==initial.Stock-cfg.Price(Hull.Worker),"Revealing work restarted a canceled task");
                Scenario.ObserveOutcome(predicate, new {
                    Recruit = reserve, Faces = full.Select(u=>(u.TargetX,u.TargetY)).Distinct().Count(),
                    Capacity = SlotCount, Standby = unsafeTrip.Standby.ToString(),
                    Survey = hidden.SurveyTick(closer), Observed = hidden.Observed(closer),
                    Paid = initial.Stock-d.View(seat).Stock, Quote = cfg.Price(Hull.Worker),
                    Active = starters.Append(reserve).Select(Get).Count(u=>u.Duty!=Duty.Off || u.State!=Work.Idle || u.NodeId>=0)
                }, "RIDGE_SCENARIOS.DuelChecks.WorkLanes");
            }
            AdjacentPickups();
            DeliveryClearance();
            Console.WriteLine("PASS home berths for both crews: full, refused order, single vacancy, nearer safe source, fog interrupted and group Stop");
        }

        // Feed the chooser successive private reports with a loaded hauler
        // stopped beside an idle worker. No test-only motion is sent to Core.
        private static void DeliveryClearance()
        {
            foreach (int seat in new[] { 0, 1 })
            {
                var cfg = Preset((GridField("startAlloy"), 0), (GridField("startingWorkers"), 2));
                var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, cfg);
                Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Unloading test readiness");
                d.Step();
                var site = new RidgeSite(Own(d, seat, Hull.Base));
                var workers = d.View(seat).Units.Where(c => c.Kind == Hull.Worker).ToArray();
                int idle = workers[0].Id, carrier = workers[1].Id;
                var brain = Duel.TrialOpponent();
                int tick = 1;
                void Report(bool expectMove, Duty duty = Duty.Off, bool held = false)
                {
                    var v = d.View(seat);
                    v.Tick = tick;
                    tick += cfg.ThinkTicks;
                    for(int site=0;site<v.Remaining.Length;site++) v.Remaining[site]=0;
                    var a = v.Units.Single(c => c.Id == idle);
                    var b = v.Units.Single(c => c.Id == carrier);
                    (a.X, a.Y) = (a.TargetX, a.TargetY) = site.Delivery(2, true);
                    (b.X, b.Y) = site.Delivery(3, true);
                    (b.TargetX, b.TargetY) = site.Delivery(3, false);
                    a.Duty = duty;
                    b.State = Work.Return;
                    b.Cargo = cfg.Load(false);
                    b.RouteHeld = held;
                    int moves = 0;
                    brain(v, (owner, order) =>
                    {
                        if (order.Action != Maneuver.March || (order.Unit != idle && order.Unit != carrier)) return false;
                        Require(owner == seat && order.Unit == idle &&
                            Enumerable.Range(0, BerthCount).Any(i => site.Muster(i) == (order.X, order.Y)) &&
                            v.Layout.Clear(a.X, a.Y, order.X, order.Y), "Invalid release of a busy receiving face");
                        moves++;
                        return true;
                    });
                    Require(moves == (expectMove ? 1 : 0), $"Seat {seat} unloading moves {moves}, expected {expectMove}");
                }
                Report(false);
                Report(false, Duty.Service);
                Report(false, held: true);
                Report(false);
                Report(true);
            }
            Console.WriteLine("PASS both crews: blocked delivery retains carrier, duty and held route, moves only idle crew");
        }

        // New surveys spread reserves apart. Keep real occupied jobs on
        // both outer lanes and isolate a neighbouring seam in the private
        // AI report. The return trip must retain its earlier pickup claim.
        private static void AdjacentPickups()
        {
            foreach(int seat in new[]{0,1})
            foreach(int facing in new[]{0,SlotCount-1})
            {
                var cfg=Preset((GridField("startAlloy"),RidgeEconomy.Price(Hull.Worker)),
                    (GridField("Worker.ticks"),30),(GridField("gatherTicks"),90),(GridField("fog"),0));
                var west=facing==0 ? Side.Custodians : Side.FarShore;
                var east=facing==0 ? Side.FarShore : Side.Custodians;
                var d=Scenario.Open(Arena.Ridge,west,east,cfg,survey:RidgeMap.Reference);
                CommitRoster(d);
                var first=d.View(seat);
                var map=first.Layout;
                int ore=HomeNode(first.HomePad);
                int rare=Enumerable.Range(0,map.DrySites).First(i=>first.Observed(i) && first.Remaining[i]>0 &&
                    !map.CoastNode(i) && IsRare(map.Site(i).Type));
                var ids=first.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker).Select(c=>c.Id).ToArray();
                Order(d,seat,Maneuver.Train,Own(d,seat,Hull.Base).Id,(int)Hull.Worker);
                Advance(d,cfg.Duration(Hull.Worker));
                int spare=d.View(seat).Units.Single(c=>c.Seat==seat && c.Kind==Hull.Worker && !ids.Contains(c.Id)).Id;
                var vacancy=map.PickupAt(ore,facing);
                var other=map.PickupAt(ore,facing==0 ? 1 : facing-1);
                int gap=map.Scale.Gap(Hull.Worker,Hull.Worker),sign=Math.Sign(vacancy.X-other.X);
                var conflict=(X:vacancy.X+sign*(gap-1),Y:vacancy.Y);
                var clear=(X:vacancy.X+sign*gap,Y:vacancy.Y);
                Require(sign!=0 && Duel.TargetOverlap(Hull.Worker,conflict.X,conflict.Y,Hull.Worker,vacancy.X,vacancy.Y,map.Scale) &&
                    !Duel.TargetOverlap(Hull.Worker,clear.X,clear.Y,Hull.Worker,vacancy.X,vacancy.Y,map.Scale),
                    "Collector gap threshold");
                for(int i=0;i<SlotCount;i++)
                {
                    d.StageReach(ids[i],map.PickupAt(ore,i));
                    Order(d,seat,Maneuver.Gather,ids[i],ore);
                }
                int holder=ids[facing];
                var brain=Duel.TrialOpponent();
                void Check(bool available)
                {
                    var v=d.View(seat);
                    // A detached seat report can stage a 1 mm overlap on
                    // another seam without changing shared survey geometry.
                    for(int i=0;i<v.Remaining.Length;i++) if(i!=ore && v.KnownSeam(i)) v.Remaining[i]=0;
                    var occupant=v.Units.Single(u=>u.Id==holder);
                    if(occupant.NodeId==ore)
                    {
                        occupant.NodeId=rare;
                        if(occupant.State==Work.Gather) (occupant.TargetX,occupant.TargetY)=conflict;
                    }
                    int attempts=0;
                    brain(v,(owner,order)=>
                    {
                        if(order.Action!=Maneuver.Gather || order.Unit!=spare || order.X!=ore) return false;
                        attempts++;
                        return d.Apply(owner,order);
                    });
                    Require(attempts==(available?1:0) && (Actor(d,seat,spare).NodeId==ore)==available,
                        $"Seat {seat} made {attempts} attempts with adjacent pickup available={available}");
                }
                Require(!d.Apply(seat,new Directive(Maneuver.Gather,spare,ore)),"Full pickup accepted");
                Check(false);
                Until(d,cfg.GatherTicks+Rate,()=>Actor(d,seat,holder).State==Work.Return,
                    "Adjacent pickup did not start delivery");
                Require(!d.Apply(seat,new Directive(Maneuver.Gather,spare,ore)),"Return lost pickup reservation");
                Check(false);
                Order(d,seat,Maneuver.Stop,holder);
                var exit=map.PickupAt(ore,facing==0?SlotCount-1:0);
                March(d,seat,holder,exit);
                var guard=Own(d,seat,Hull.Patrol);
                March(d,seat,guard.Id,vacancy);
                Require(!d.Apply(seat,new Directive(Maneuver.Gather,spare,ore)),"Ignored patrol target");
                Check(false);
                Order(d,seat,Maneuver.Stop,guard.Id);
                Check(true);
                var won=Actor(d,seat,spare);
                Require((won.TargetX,won.TargetY)==vacancy,$"Seat {seat} did not reclaim {vacancy}");
                Console.WriteLine($"PASS seat {seat} lane {facing}: live reservation and adjacent AI return, patrol and release");
            }
        }
    }
}
