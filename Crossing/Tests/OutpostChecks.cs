#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        public static void OutpostChecks()
        {
            var map=RidgeMap.Generate(68231,false);
            Require(RidgeMap.TryBlueprint(map.Blueprint(),out var board) && board.Code==map.Code &&
                board.SameSurvey(map) && board.Coast!.Shoals.Length==RidgeMap.MaxWaterShoals,
                "The outpost survey did not reopen");
            // 615 compact is the contested single-slip control. Its two
            // surveyed foundations overlap. SharedBerth checks that denial
            // directly. Two simultaneous opposed launches need separate
            // berths, as proved on 68231 by the opening checks.
            // Vary playback speed on a single occupied survey, including
            // private positions and reserves, for every normal/fast pair.
            board=board.WithPrivateDeposits();
            var compact=RidgeMap.Generate(68231,true).WithPrivateDeposits();
            static void TimedBerth(RidgeMap chart,int seat)
            {
                var normal=OutpostBerth(chart,seat,10);
                foreach(int speed in new[]{37,80})
                    Require(OutpostBerth(chart,seat,speed).SequenceEqual(normal),"Playback altered a death at the berth");
            }
            foreach(int seat in new[]{0,1})
            {
                var loss=OutpostDefeat(board,seat,10);
                foreach(int speed in new[]{37,80})
                    Require(OutpostDefeat(board,seat,speed).SequenceEqual(loss),"Playback changed a terminal job");
                var doors=OutpostDoors(board,seat,10);
                foreach(int speed in new[]{37,80})
                    Require(OutpostDoors(board,seat,speed).SequenceEqual(doors),"Playback altered a paid release");
                OutpostBank(board,seat);
                TimedBerth(compact,seat);
                if(seat==0) TimedBerth(RidgeMap.Generate(615,false).WithPrivateDeposits(),seat);
            }
        }

        private static bool AtFace(Contact receiver,(int X,int Y) pt)
        {
            var site=new RidgeSite(receiver);
            return Enumerable.Range(0,SlotCount).Any(i=>site.Delivery(i,true)==pt || site.Delivery(i,false)==pt) ||
                Enumerable.Range(0,RidgeSite.Faces).Any(i=>site.Approach(i)==pt);
        }

        // Replay the actual approach up to the requested boundary on a
        // restored control. The Guard fires from a fitted muzzle and the ray
        // may meet another body first. Only the live impact can decide the job.
        private static void OutpostVolley(Duel game,int shooter,int guard,int target,int remaining)
        {
            int due=game.Tick+remaining;
            Require(remaining>=2,"No launch interval before the terminal step");
            void Launch(Duel match)
            {
                Order(match,shooter,Maneuver.Attack,guard,target);
                match.Step();
                Require(match.View(shooter).Events.Any(e=>e.Tick==match.Tick && e.Source==guard &&
                    e.Phase==RidgeEventPhase.Launch),$"Guard {guard} did not fire at {target} on {match.Tick}");
            }
            var control=Scenario.Staged(game.CaptureCheckpoint().Restore());
            Advance(control,remaining-2);
            Launch(control);
            int fired=control.Tick;
            Until(control,RidgeFlightPath.LongestLife,()=>control.View(shooter).Events.Any(e=>
                e.Tick==control.Tick && e.Phase==RidgeEventPhase.Impact && e.Target==target && e.Lethal),
                $"No lethal Guard impact on {target} after launch at {fired}");
            int travel=control.Tick-fired;
            Require(travel>0 && travel<remaining,"Insufficient flight time");
            Advance(game,remaining-travel-1);
            Launch(game);
            Advance(game,travel-1);
            Require(game.Tick==due-1 && game.View(shooter).Units.Any(c=>c.Id==target),
                $"Guard shot reached {target} before the final work tick");
        }

        internal static void OutpostBank(RidgeMap board,int seat)
        {
            int rival=1-seat;
            var config=Preset((GridField("startAlloy"),1800),(GridField("startRare"),300),
                (GridField("startingWorkers"),2),(GridField("startingGuards"),1),
                (GridField("Depot.ticks"),90),(GridField("Worker.hp"),20),
                (GridField("Scout.ticks"),30),(GridField("deployTicks"),seat*3),
                (GridField("salvagePercent"),20),(GridField("magazine"),1),
                (GridField("siege.alloy"),100),(GridField("siege.rare"),0),(GridField("siege.ticks"),60),
                (GridField("siege.requiredAlloy"),10),(GridField("siege.requiredRare"),0),
                (GridField("Patrol.damage"),48),(GridField("Patrol.rangeMm"),12500),
                (GridField("guardVsBuilding"),100),
                (GridField("Depot.hp"),30),(GridField("weatherTicks"),0),
                (GridField("alloyLoad"),17),(GridField("alloyRecovery"),125),
                (GridField("doctrine.requiredAlloy"),10),(GridField("doctrine.requiredRare"),0),
                (GridField("network.requiredAlloy"),10),(GridField("network.requiredRare"),0),
                (GridField("doctrine.ticks"),60),(GridField("network.ticks"),60));
            bool solo=seat==0;
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,config,solo,board);
            foreach(int s in new[]{0,1})
            {
                var home=PersonalHome(d.View(s));
                Order(d,s,Maneuver.FoundHome,0,home.X,home.Y);
                Require(d.Apply(s,Ready),"Outpost readiness");
            }
            DuelView V()=>d.View(seat);
            var start=V();
            var workers=start.Units.Where(c=>c.Kind==Hull.Worker).Select(c=>c.Id).ToArray();
            int carrier=workers[0], builder=workers[1], guard=Own(d,rival,Hull.Patrol).Id;
            Order(d,rival,Maneuver.Stance,guard,(int)FirePolicy.Hold);
            Order(d,seat,Maneuver.Stance,Own(d,seat,Hull.Patrol).Id,(int)FirePolicy.Hold);
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Order(d,seat,Maneuver.Gather,carrier,HomeNode(start.HomePad));
            Until(d,2000,()=>V().Delivered>0,"Missing first delivery");
            Order(d,seat,Maneuver.Stop,carrier);

            int outward=seat==0 ? -1 : 1;
            // The seam is surveyed. Find two independent foundations on
            // its loading side, with a real firing and reinforcement flank.
            // Stage only an observer for a real dated survey. The loaded
            // worker still starts at home and must make the complete trip.
            var observer=Actor(d,seat,builder);
            // Adjacent rare and unchosen starting deposits also occupy
            // land. Survey the district before reserving both sites.
            var inland=Enumerable.Range(0,board.DrySites).Where(i=>!board.CoastNode(i) &&
                board.DepositClass(i).Seat==seat && board.Active(config,i));
            foreach(int id in inland)
            {
                if(V().Remaining[id]>=0) continue;
                var stand=Enumerable.Range(0,SlotCount).Select(i=>board.PickupAt(id,i))
                    .First(p=>d.OpenForStage(observer.Id,p.X,p.Y));
                d.StageReach(observer.Id,stand);
                d.Step();
                Require(V().Observed(id) && V().Remaining[id]>0,"No witnessed outpost ore");
            }
            d.StageReach(observer.Id,(observer.X,observer.Y));
            d.Step();
            var ground=V();
            string ready=RidgeSiting.Ready(ground,builder,Hull.Depot);
            Require(ready.Length==0,$"Outpost builder cannot place a depot: {ready}");
            bool Supported(int x,int y)=>RidgeSiting.Probe(ground,builder,Hull.Depot,x,y).Length==0;
            (int Node,(int X,int Y) Primary,(int X,int Y) Reserve) Camp()
            {
                int pitch=RidgeMap.ReliefPitch;
                var map=ground.Layout;
                var seams=Enumerable.Range(0,board.DrySites)
                    .Where(n=>!map.CoastNode(n) && map.TrySite(n,out var ore) && ore.Seat==seat &&
                        ore.Type!=0 && !IsRare(ore.Type) && ground.Remaining[n]>0)
                    .OrderBy(n=>n!=Mine(seat));
                int bearingGround=0,unobstructed=0,foundations=0,lanes=0,pairs=0;
                var offsets=Enumerable.Range(0,17).SelectMany(i=>i==0?new[]{0}:new[]{i*pitch,-i*pitch}).ToArray();
                foreach(int n in seams)
                foreach(int bearing in new[]{outward,-outward})
                foreach(int dx in offsets)
                foreach(int dy in offsets)
                {
                    var ore=map.Site(n);
                    int x=ore.X+341*bearing+dx,y=ore.Y+11715+dy;
                    int fx=x-8100*bearing,fy=y-3785;
                    var main=new RidgeSite(0,seat,Hull.Depot,x,y,scale:map.Scale);
                    if(!main.Foundation(map).Supported) continue;
                    bearingGround++;
                    if(!map.SiteObstaclesClear(main)) continue;
                    unobstructed++;
                    if(!Supported(x,y)) continue;
                    foundations++;
                    if(!RidgeConvoy.Fits(map,Hull.Patrol,fx,fy) ||
                        !map.FireLine(fx,fy,x,y) || !RidgeConvoy.Fits(map,Hull.Heavy,x-8200*bearing,y+1300) ||
                        !RidgeConvoy.Clear(map,Hull.Patrol,fx,y-7100,fx,fy)) continue;
                    lanes++;
                    foreach(int away in new[]{20000,24000,28000,16000,12000,32000})
                    foreach(int sign in new[]{bearing,-bearing})
                    foreach(int shift in new[]{0,2*pitch,-2*pitch,4*pitch,-4*pitch,7*pitch,-7*pitch,9*pitch,-9*pitch})
                    {
                        if(sign!=bearing && away<20000) continue;
                        int rx=x+away*sign,ry=y+shift;
                        if(!Supported(rx,ry)) continue;
                        pairs++;
                        var rear=new RidgeSite(0,seat,Hull.Depot,rx,ry,scale:map.Scale);
                        if(Enumerable.Range(0,SlotCount).Select(i=>map.PickupAt(n,i)).All(p=>
                            main.Distance(p.X,p.Y)<rear.Distance(p.X,p.Y)))
                        {
                            outward=bearing;
                            return (n,(x,y),(rx,ry));
                        }
                    }
                }
                throw new InvalidOperationException($"No outpost pair at {board.Code}, bank {seat}, seams {string.Join("/",seams)}, supported {bearingGround}, clear {unobstructed}, foundations {foundations}, firing lanes {lanes}, pairs {pairs}");
            }
            var (node,primary,reserve)=Camp();
            int lead=Own(d,seat,Hull.Lead).Id;
            var cap=GridField("depotLimit");
            int price=config.Price(Hull.Depot);

            // Travel from the homeland to an outlying seam can exceed
            // the old local budget. Measure the actual assigned turns.
            int Leg(int worker)
            {
                var order=Actor(d,seat,worker);
                return OrderedTravelTicks(d,seat,worker,(order.TargetX,order.TargetY));
            }
            void Load()
            {
                // The later collection is a deliberate run through a
                // known gun's reach. Never rely on an automatic safe route.
                Scenario.Order(d,seat,new Directive(Maneuver.Gather,carrier,node,flags:OrderFlags.Direct));
                Until(d,Leg(carrier)+5000,()=>d.CrewStepSample(carrier,lead).Cargo>0,"Remote pickup stalled");
                var c=Actor(d,seat,carrier);
                Require(c.Cargo==config.Load(false) && c.State==Work.Return,"Wrong remote load");
            }
            (int ticks,int mm) Deliver(Contact receiver)
            {
                var before=V();
                var cargo=Actor(d,seat,carrier);
                Require(AtFace(receiver,(cargo.TargetX,cargo.TargetY)), $"Wrong receiver {receiver.Id} at {d.Tick}: expected {receiver.X},{receiver.Y} for worker {cargo.X},{cargo.Y} bound for {cargo.TargetX},{cargo.TargetY}");
                double distance=0;
                var last=d.CrewStepSample(carrier,lead);
                Until(d,Leg(carrier)+5000,()=>
                {
                    var next=d.CrewStepSample(carrier,lead);
                    long dx=next.X-last.X,dy=next.Y-last.Y;
                    distance+=Math.Sqrt(dx*dx+dy*dy);
                    last=next;
                    return next.Cargo==0;
                },"Loaded worker never paid");
                var receipt=ShelterPacket(d,seat);
                var empty=Actor(d,seat,carrier);
                int rack=start.Own==Side.Custodians ? Math.Min(config.WorksRelease,before.HomeWorks.Rack) : 0;
                int cents=(cargo.Cargo+rack)*config.RecoveryRate(false)+before.AlloyFraction;
                Require(AtFace(receiver,(empty.X,empty.Y)) && receipt.Stock==before.Stock+cents/100 &&
                    receipt.Delivered==before.Delivered+cents/100 && receipt.AlloyFraction==cents%100 &&
                    receipt.HomeWorks.Rack==before.HomeWorks.Rack-rack, "Wrong delivery, fraction or reserve");
                Order(d,seat,Maneuver.Stop,carrier);
                return (d.Tick-before.Tick,(int)Math.Round(distance));
            }

            Load();
            var longRun=Deliver(Own(d,seat,Hull.Base));

            // The first builder can cancel the dispatch, then leave a paid
            // foundation for the second worker. The public shell retains its ID.
            var order=new Directive(Maneuver.PlaceDepot,builder,reserve.X,reserve.Y);
            int wallet=V().Stock;
            // The solo opponent sees an AI projection, not a TCP player stream.
            var hidden=solo ? null : SeatPacket(d.View(rival));
            Require(d.Apply(seat,order) && d.Apply(seat,order) && V().Stock==wallet-price &&
                d.View(rival).Units.All(c=>c.Seat==rival) &&
                (hidden==null || SeatPacket(d.View(rival)).SequenceEqual(hidden)),"Duplicate order or leaked claim");
            var redirect=new Directive(Maneuver.PlaceDepot,builder,primary.X,primary.Y);
            Require(d.Apply(seat,redirect) && V().Stock==wallet-price && RidgeSiting.Count(V(),Hull.Depot)==1,
                "Replacement dispatch retained a claim or debited twice");
            Order(d,seat,Maneuver.Stop,builder);
            Require(V().Stock==wallet && d.Apply(seat,order),"Pre-foundation refund");
            Until(d,Leg(builder)+5000,()=>Actor(d,seat,builder).FoundationId>0,"First foundation missing");
            var shell=Own(d,seat,Hull.Depot);
            Require(At(shell,reserve) && shell.BuildTicks>0,"Wrong outpost address");
            Order(d,seat,Maneuver.Stop,builder);
            Advance(d,10);
            Require(Actor(d,seat,shell.Id).BuildTicks==shell.BuildTicks &&
                !d.Apply(seat,new Directive(Maneuver.Train,shell.Id,(int)Hull.Worker)) &&
                V().Stock==wallet-price,"Stopped construction advanced, produced or refunded");
            if(solo) Order(d,seat,Maneuver.Pause,1);
            Order(d,seat,Maneuver.ResumeSite,carrier,shell.Id);
            Require(!d.Apply(seat,new Directive(Maneuver.ResumeSite,builder,shell.Id)),
                "Two builders claimed the same foundation");
            if(solo)
            {
                int stamp=d.Tick;
                d.Step();
                Require(d.Tick==stamp && V().Stock==wallet-price && Actor(d,seat,shell.Id).BuildTicks==shell.BuildTicks &&
                    Actor(d,seat,carrier).FoundationId==shell.Id,"Paused takeover lost the shell or advanced work");
                Order(d,seat,Maneuver.Pause,0);
            }
            Until(d,Leg(carrier)+5000,()=>Actor(d,seat,shell.Id).BuildTicks==0,"Second builder could not finish");
            var lab=Actor(d,seat,shell.Id);
            Require(lab.Health==lab.Maximum && V().Stock==wallet-price,"Takeover lost the quote");
            // Both research branches leave worker speed unchanged between trips.
            int branch=start.Own==Side.FarShore ? 2 : 1;
            Order(d,seat,Maneuver.Research,lab.Id,branch);
            Advance(d,config.ProjectTicks(branch));
            var network=new Directive(Maneuver.Research,lab.Id,RidgeAdvance.Network);
            Require(V().Doctrine==branch && !d.Apply(seat,network),"Single depot started a link");
            if(solo)
            {
                Adjust(d,cap,1);
                var capped=ShelterPacket(d,seat);
                Require(RidgeAdvance.Need(capped,capped.ReportedContact(lab.Id)!,RidgeAdvance.Network)=="Needs 2 depots · limit 1" &&
                    !d.Apply(seat,network),"Impossible link offered under one-depot limit");
                Adjust(d,cap,2);
            }
            int BuildPartner()
            {
                int balance=V().Stock;
                Order(d,seat,Maneuver.PlaceDepot,builder,primary.X,primary.Y);
                if(solo)
                {
                    Order(d,seat,Maneuver.Pause,1);
                    Adjust(d,cap,1);
                    Require(RidgeAdvance.NetworkRequirement(ShelterPacket(d,seat))=="Complete two depots",
                        "Grandfathered dispatch reported as impossible");
                    Order(d,seat,Maneuver.Pause,0);
                }
                bool Here(Contact c)=>c.Seat==seat && c.Kind==Hull.Depot && At(c,primary);
                Until(d,2400,()=>V().Units.Any(Here),"No second site");
                var second=V().Units.Single(Here);
                Require(second.BuildTicks>0 && !V().NetworkReady && !d.Apply(seat,network) &&
                    RidgeAdvance.NetworkRequirement(V())=="Complete two depots","Incomplete partner linked early");
                Advance(d,second.BuildTicks);
                Require(V().NetworkReady && V().Stock==balance-price && RidgeAdvance.NetworkRequirement(V())=="",
                    "Second completion, fee or cap mismatch");
                return second.Id;
            }
            int post=BuildPartner();
            int alloy=V().Stock-config.ProjectAlloy(RidgeAdvance.Network);
            int rare=V().Rare-config.ProjectRare(RidgeAdvance.Network);
            Require(d.Apply(seat,network),"Two paid depots failed to start their link");
            Advance(d,config.ProjectTicks(RidgeAdvance.Network));
            Require(V().NetworkActive && V().Stock==alloy && V().Rare==rare &&
                !d.View(rival).NetworkBuilt && !d.Apply(seat,network),"Duplicate fee or leaked link");
            Load();
            var shortRun=Deliver(Actor(d,seat,post));
            Require(2*shortRun.ticks<longRun.ticks && 2*shortRun.mm<longRun.mm,"Local depot failed to shorten the return");

            // Stage the raider outside the occupied service frontage.
            // The march and both attacks use the actual clearance and sight.
            var target=Actor(d,seat,post);
            var approach=(X:primary.X-8100*outward,Y:primary.Y-7100);
            var flank=(X:approach.X,Y:primary.Y-3785);
            Require(RidgeConvoy.Clear(V().Layout,Hull.Patrol,approach.X,approach.Y,flank.X,flank.Y) &&
                V().Layout.FireLine(flank.X,flank.Y,target.X,target.Y),"Outpost flank obstructed");
            d.StageReach(guard,approach);
            d.Step();
            Scenario.Order(d,rival,new Directive(Maneuver.March,guard,flank.X,flank.Y,flags:OrderFlags.Direct|OrderFlags.Exact));
            Until(d,OrderedTravelTicks(d,rival,guard,flank)+Duel.Rate*10,()=>
            {
                var gun=d.CrewStepSample(guard,lead);
                return (gun.X,gun.Y)==flank;
            },$"Guard did not reach the outpost at {flank}");
            Load();
            var depart=Actor(d,seat,carrier);
            Require(AtFace(Actor(d,seat,post),(depart.TargetX,depart.TargetY)),"Worker did not choose the primary");
            // A lethal shot at the exact deployment tick suppresses the spawn.
            int beforeTraining=V().Stock;
            Order(d,seat,Maneuver.Train,post,(int)Hull.Scout);
            var doomed=Actor(d,seat,post).Jobs.Single();
            OutpostVolley(d,rival,guard,post,doomed.Duration+doomed.DeployTicks);
            var due=Actor(d,seat,post);
            Require(due.QueueTicks+due.DeployTicks==1 && due.Jobs.Single().Id==doomed.Id,
                "Scout not due on the next tick");
            var moving=Actor(d,seat,carrier);
            Require(!At(moving,(depart.X,depart.Y)) && moving.Cargo==depart.Cargo,"Lost in-transit load");
            var loaded=V();
            d.Step();
            var loss=ShelterPacket(d,seat);
            Require(loss.Events.Any(e=>e.Tick==d.Tick && e.Lethal && e.Target==post) &&
                loss.NetworkBuilt && !loss.NetworkReady && !loss.NetworkActive && !d.Apply(seat,network) &&
                Actor(d,seat,carrier).Cargo==moving.Cargo && loss.Stock==loaded.Stock &&
                loss.AlloyFraction==loaded.AlloyFraction,
                $"Missing loss, early payment or lost cargo at {d.Tick}, {primary} guard {flank}, target {post} HP {loss.Units.FirstOrDefault(a=>a.Id==post)?.Health} network={loss.NetworkActive} cargo={Actor(d,seat,carrier).Cargo}/{moving.Cargo} alloy={loss.Stock}/{loaded.Stock} events {string.Join(" ",loss.Events.Select(e=>$"{e.Tick} #{e.Source} -> #{e.Target} lethal {e.Lethal}"))}");
            var cancel=new Directive(Maneuver.CancelJob,post,doomed.Id);
            Require(loss.Stock==beforeTraining-doomed.Alloy &&
                loss.Units.All(c=>c.Kind!=Hull.Scout && c.Id!=post) && !d.Apply(seat,cancel),
                "Final tick destruction released or refunded a paid recruit");
            if(solo)
            {
                Require(RidgeAdvance.NetworkRequirement(loss)=="Needs 2 depots · limit 1","Reactivation limit missing");
                Adjust(d,cap,2);
            }
            var detour=Deliver(lab);
            int successor=BuildPartner();
            Require(successor!=post && V().NetworkActive && !d.Apply(seat,network) &&
                !d.Apply(seat,new Directive(Maneuver.Train,post,(int)Hull.Worker)) &&
                V().Rare==rare, "Rebuild reused the old ID or charged twice");
            Require(!d.Apply(seat,cancel),"Stale ticket reached the rebuilt producer");
            var successorPost=Actor(d,seat,successor);
            // The same worker, pickup, receiving face and finite seam. Wait
            // until a single legal movement step reaches the face. A live shot
            // must terminate there before the credit, preserving the prior fractional credit.
            int returnTicks=0;
            (int X,int Y) destination=default, beforeArrival=default;
            foreach(bool fire in new[]{false,true})
            {
                int initial=V().Remaining[node];
                Load();
                var arrival=Actor(d,seat,carrier);
                var face=(arrival.TargetX,arrival.TargetY);
                Require(AtFace(successorPost,face),"Rebuilt receiver unavailable");
                if(!fire)
                {
                    int begin=d.Tick;
                    Until(d,Leg(carrier)+Rate,()=>
                    {
                        var w=d.CrewStepSample(carrier,lead);
                        long dx=face.TargetX-w.X,dy=face.TargetY-w.Y;
                        return (dx*dx+dy*dy)*Rate*Rate<=(long)arrival.Speed*arrival.Speed;
                    },"Never approached the rebuilt depot");
                    returnTicks=d.Tick-begin+1;
                    destination=face;
                    var approaching=Actor(d,seat,carrier);
                    beforeArrival=(approaching.X,approaching.Y);
                }
                else
                {
                    Require(face==destination,"Paired return did not use the same loading face");
                    OutpostVolley(d,rival,guard,carrier,returnTicks);
                    Require(At(Actor(d,seat,carrier),beforeArrival),"Raid changed the last step before delivery");
                }
                var last=V();
                Require(last.Remaining[node]==initial-arrival.Cargo && Actor(d,seat,carrier).Cargo==arrival.Cargo &&
                    !At(Actor(d,seat,carrier),face),"Late arrival check missed pickup");
                if(!fire)
                {
                    Require(Deliver(successorPost).ticks==1,"Control did not unload at the next tick");
                    continue;
                }
                d.Step();
                var terminal=ShelterPacket(d,seat);
                Require(terminal.Events.Count(e=>e.Tick==d.Tick && e.Lethal && e.Target==carrier &&
                    e.Phase==RidgeEventPhase.Impact)==1 && terminal.Units.All(c=>c.Id!=carrier) &&
                    terminal.Stock==last.Stock && terminal.Delivered==last.Delivered &&
                    terminal.AlloyFraction==last.AlloyFraction && terminal.HomeWorks.Rack==last.HomeWorks.Rack &&
                    terminal.Remaining[node]==last.Remaining[node],
                    "Destroyed carrier paid, drew from the rack, changed the remainder or replenished the seam");
            }
            OutpostServices(d,seat,lab.Id,successorPost,builder,guard,node);
            Console.WriteLine($"PASS outpost {board.Code} bank {seat} home/local/redirect (ticks,mm) {longRun}/{shortRun}/{detour} " +
                $"receiver {post} to {lab.Id}, restored as {successor}");
        }
    }
}
