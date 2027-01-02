#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Survey pad IDs for the two working coasts of compact 68231.
        private static int OpposedPortDraw(RidgeMap compact)=>RidgeDeployment.PairedDraw(compact,34,24);

        internal sealed record OutpostTimingSample(int Speed,int Started,int Ended);

        public static void OutpostChecks()
        {
            using var timing=Scenario.MeasureTiming("OUTPOST");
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
            var bank=Scenario.Situation.Proposals(board);
            board=board.WithPrivateDeposits();
            // These are survey pad IDs, not seat IDs. The first paired
            // draw can be inland. Bind each positive berth encounter to
            // its actual two production settlements on the same survey.
            var compact=Scenario.Situation.Proposals(RidgeMap.Generate(68231,true));
            static void TimedBerth(RidgeMap chart,int seat,int draw,string predicate)
            {
                Require(draw>=0,$"Missing coastal pair on {chart.Code}");
                var normal=OutpostBerth(chart,seat,10,draw,predicate,out var first);
                var samples=new OutpostTimingSample[3];
                samples[0]=first;
                int index=1;
                foreach(int speed in new[]{37,80})
                {
                    Require(OutpostBerth(chart,seat,speed,draw,predicate,out var sample).SequenceEqual(normal),"Playback altered a death at the berth");
                    samples[index++]=sample;
                }
                Scenario.ObserveOutcome(predicate,new { Seat=seat,Board=chart.Code,Draw=draw,Samples=samples });
            }
            foreach(int seat in new[]{0,1})
            {
                var loss=OutpostDefeat(board,seat,10);
                foreach(int speed in new[]{37,80})
                    Require(OutpostDefeat(board,seat,speed).SequenceEqual(loss),"Playback changed a terminal job");
                Scenario.ObserveOutcome($"defeat/seat-{seat}",new { Seat=seat,Board=board.Code,ReportBytes=loss.Length });
                string predicate=$"doors/seat-{seat}";
                var doors=OutpostDoors(board,seat,10,predicate,out var first);
                var samples=new OutpostTimingSample[3];
                samples[0]=first;
                int index=1;
                foreach(int speed in new[]{37,80})
                {
                    Require(OutpostDoors(board,seat,speed,predicate,out var sample).SequenceEqual(doors),"Playback altered a paid release");
                    samples[index++]=sample;
                }
                Scenario.ObserveOutcome(predicate,new { Seat=seat,Board=board.Code,Samples=samples });
                OutpostBank(bank,seat);
                TimedBerth(compact,seat,OpposedPortDraw(compact),$"berth/compact-seat-{seat}");
                if(seat==0)
                {
                    var wide=Scenario.Situation.Proposals(RidgeMap.Generate(615,false));
                    TimedBerth(wide,seat,RidgeDeployment.PairedDraw(wide,0,24),$"berth/wide615-seat-{seat}");
                }
            }
            timing.Report(true);
        }

        private static bool AtFace(Contact receiver,(int X,int Y) pt)
        {
            var site=new RidgeSite(receiver);
            return Enumerable.Range(0,SlotCount).Any(i=>site.Delivery(i,true)==pt || site.Delivery(i,false)==pt) ||
                Enumerable.Range(0,RidgeSite.Faces).Any(i=>site.Approach(i)==pt);
        }

        private static ((int X,int Y) Approach,(int X,int Y) Flank) OutpostRaidApproach(
            Duel game,int seat,int guard,Contact depot,int outward)
        {
            var map=game.IndustrialOccupiedTerrain;
            var traffic=game.View(seat).Units.Where(c=>c.Seat==seat)
                .Concat(game.View(1-seat).Units.Where(c=>c.Seat==1-seat))
                .Where(c=>c.Id!=guard && c.Health>0 && RidgeStats.Mobile(c.Kind) && !RidgeStats.Marine(c.Kind))
                .ToArray();
            var target=(depot.X,depot.Y);
            int stride=map.Scale.Gap(Hull.Patrol,Hull.Worker)/2;
            for(int offset=0;offset<=RidgeSite.Access*3;offset+=stride)
            foreach(int across in new[]{0,-stride,stride})
            {
                int x=depot.X-(8100+offset)*outward;
                var approach=(X:x,Y:depot.Y-7100+across);
                var flank=(X:x,Y:depot.Y-3785+across);
                if(!game.OpenForStage(guard,approach.X,approach.Y) || !game.OpenForStage(guard,flank.X,flank.Y) ||
                    !RidgeConvoy.Clear(map,Hull.Patrol,approach.X,approach.Y,flank.X,flank.Y) ||
                    traffic.Any(c=>RidgeFleet.Obstructs(c.X,c.Y,approach.X,approach.Y,flank.X,flank.Y,
                        map.Scale.Gap(Hull.Patrol,c.Kind))) ||
                    !game.TacticalProbeShot(1-seat,flank,Hull.Depot,target)) continue;
                var shot=RidgeBody.Point(flank.X,flank.Y).To(RidgeBody.From(depot));
                if(traffic.Any(c=>RidgeFleet.Obstructs(c.X,c.Y,shot.X,shot.Y,shot.TX,shot.TY,
                    Math.Max(map.Scale.Wall(c.Kind),RidgeBody.Bound(c.Kind,map.Scale))))) continue;
                return (approach,flank);
            }
            throw new InvalidOperationException($"No clear raider approach and shot to depot {depot.Id} on {map.Code}");
        }

        private static void ClearOutpostReceiptShot(Duel game,int seat,int builder,int guard,
            Contact depot,int carrier)
        {
            var crew=Actor(game,seat,builder);
            var gun=Actor(game,1-seat,guard);
            var field=game.IndustrialOccupiedTerrain;
            int gap=field.Scale.Gap(Hull.Worker,Hull.Worker);
            int stride=(Actor(game,seat,carrier).Speed+Rate-1)/Rate;
            // A shot timed to the receipt can launch several strides before
            // the face. Clear that approach envelope for every usable face.
            int clearance=gap+stride*(RidgeFlightPath.LongestLife+1);
            var faces=ReceivingPoints(new RidgeSite(depot)).Where(p=>
                RidgeConvoy.Fits(field,Hull.Worker,p.X,p.Y) && field.Visible(p.X,p.Y,depot.X,depot.Y)).ToArray();
            Require(faces.Length>0,"No usable receiving face for the outpost raid");
            bool ClearShot(int x,int y) => !faces.Any(p=>RidgeFleet.Obstructs(x,y,gun.X,gun.Y,p.X,p.Y,clearance));
            if(ClearShot(crew.X,crew.Y)) return;

            var view=game.View(seat);
            var traffic=view.Units.Where(c=>c.Seat==seat)
                .Concat(game.View(1-seat).Units.Where(c=>c.Seat==1-seat))
                .Where(c=>c.Id!=builder && c.Health>0 && RidgeStats.Mobile(c.Kind) && !RidgeStats.Marine(c.Kind))
                .ToArray();
            const int bearings=8;
            for(int distance=2*gap;distance<=4*gap;distance+=gap)
            for(int bearing=0;bearing<bearings;bearing++)
            {
                var direction=RidgeHeading.At(bearing*RidgeHeading.Turn/bearings);
                int x=crew.X+(int)Math.Round(distance*direction.Cos),y=crew.Y+(int)Math.Round(distance*direction.Sin);
                if(!ClearShot(x,y) ||
                    !game.OpenForStage(builder,x,y) || !RidgeConvoy.Clear(field,Hull.Worker,crew.X,crew.Y,x,y) ||
                    !RidgeConvoy.Clear(view.Layout,Hull.Worker,crew.X,crew.Y,x,y) ||
                    traffic.Any(c=>RidgeFleet.Obstructs(c.X,c.Y,crew.X,crew.Y,x,y,field.Scale.Gap(Hull.Worker,c.Kind))))
                    continue;
                var destination=(X:x,Y:y);
                Scenario.Order(game,seat,new Directive(Maneuver.March,builder,x,y,flags:OrderFlags.Direct|OrderFlags.Exact));
                Until(game,OrderedTravelTicks(game,seat,builder,destination)+Duel.Rate,
                    ()=>At(Actor(game,seat,builder),destination),"Builder did not clear the outpost receipt shot");
                return;
            }
            throw new InvalidOperationException($"No clear waiting position for builder {builder} on {field.Code}");
        }

        // Replay the actual approach up to the requested boundary on a
        // restored control. The Guard fires from a fitted muzzle and the ray
        // may meet another body first. Only the live impact can decide the job.
        private static void OutpostVolley(Duel game,int shooter,int guard,int target,int remaining,
            Duel.RecordingCheckpoint? checkpoint=null)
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
            var control=Scenario.Staged((checkpoint??game.CaptureCheckpoint()).Restore());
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

        private static void OutpostBank(RidgeMap board,int seat)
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
            var workers=start.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker).Select(c=>c.Id).ToArray();
            int carrier=workers[0], builder=workers[1], guard=Own(d,rival,Hull.Patrol).Id;
            // Only the explicit raids below should start combat. Deposits
            // can be surveyed within either starting HQ's fire envelope.
            foreach(int owner in new[]{seat,rival})
            foreach(var armed in d.View(owner).Units.Where(c=>c.Seat==owner && RidgeStanding.Armed(c.Kind)))
                Order(d,owner,Maneuver.Stance,armed.Id,(int)FirePolicy.Hold);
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
            var occupied=d.ResourceFixtureMap;
            int bank=occupied.DepositClass(HomeNode(start.HomePad)).Bank;
            var inland=Enumerable.Range(0,occupied.DrySites).Where(i=>!occupied.CoastNode(i) &&
                occupied.DepositClass(i).Bank==bank && occupied.Active(config,i));
            foreach(int id in inland)
            {
                if(V().Remaining[id]>=0) continue;
                // An open pickup position alone does not guarantee a close
                // sight line to the deposit in the occupied landscape.
                var stand=d.IndustrialSurveyStand(observer.Id,id);
                d.StageReach(observer.Id,stand);
                d.Step();
                var report=V();
                bool observed=report.Observed(id), disclosed=report.Layout.TrySite(id,out var site);
                int amount=report.Remaining[id], date=report.SurveyTick(id);
                var expected=occupied.Site(id);
                var witness=report.ReportedContact(observer.Id);
                string position=witness==null ? "absent" : $"{(witness.X,witness.Y)}";
                Require(observed && amount>0 && date==d.Tick && disclosed && site==expected,
                    $"No witnessed outpost ore {id} on {occupied.Code}, draw {d.StartDraw}, seat {seat}, " +
                    $"game tick {d.Tick}, report tick {report.Tick}, observed {observed}, amount {amount}, " +
                    $"survey tick {date}, disclosed {disclosed}, player site {site}, host site {expected}, " +
                    $"host amount {d.SeamStock(id)}, worker {observer.Id} at {position}, requested stand {stand}");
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
                var seams=Enumerable.Range(0,map.DrySites)
                    .Where(n=>!map.CoastNode(n) && map.TrySite(n,out var ore) && ore.Bank==bank &&
                        ore.Type!=0 && !IsRare(ore.Type) && ground.Remaining[n]>0)
                    .OrderBy(n=>n!=Mine(bank));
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
            int Leg(int worker,Duel? branch=null)
            {
                var game=branch??d;
                var order=Actor(game,seat,worker);
                return OrderedTravelTicks(game,seat,worker,(order.TargetX,order.TargetY));
            }
            int BeginLoad()
            {
                // The later collection is a deliberate run through a
                // known gun's reach. Never rely on an automatic safe route.
                Scenario.Order(d,seat,new Directive(Maneuver.Gather,carrier,node,flags:OrderFlags.Direct));
                return Leg(carrier)+5000;
            }
            void Load()
            {
                Until(d,BeginLoad(),()=>d.CrewStepSample(carrier,lead).Cargo>0,"Remote pickup stalled");
                var c=Actor(d,seat,carrier);
                Require(c.Cargo==config.Load(false) && c.State==Work.Return,"Wrong remote load");
            }
            (int ticks,int mm) Deliver(Contact receiver,Duel? branch=null)
            {
                var game=branch??d;
                var before=game.View(seat);
                var cargo=Actor(game,seat,carrier);
                Require(AtFace(receiver,(cargo.TargetX,cargo.TargetY)), $"Wrong receiver {receiver.Id} at {game.Tick}: expected {receiver.X},{receiver.Y} for worker {cargo.X},{cargo.Y} bound for {cargo.TargetX},{cargo.TargetY}");
                double distance=0;
                var last=game.CrewStepSample(carrier,lead);
                Until(game,Leg(carrier,game)+5000,()=>
                {
                    var next=game.CrewStepSample(carrier,lead);
                    long dx=next.X-last.X,dy=next.Y-last.Y;
                    distance+=Math.Sqrt(dx*dx+dy*dy);
                    last=next;
                    return next.Cargo==0;
                },"Loaded worker never paid");
                var receipt=ShelterPacket(game,seat);
                var empty=Actor(game,seat,carrier);
                int rack=start.Own==Side.Custodians ? Math.Min(config.WorksRelease,before.HomeWorks.Rack) : 0;
                int cents=(cargo.Cargo+rack)*config.RecoveryRate(false)+before.AlloyFraction;
                Require(AtFace(receiver,(empty.X,empty.Y)) && receipt.Stock==before.Stock+cents/100 &&
                    receipt.Delivered==before.Delivered+cents/100 && receipt.AlloyFraction==cents%100 &&
                    receipt.HomeWorks.Rack==before.HomeWorks.Rack-rack, "Wrong delivery, fraction or reserve");
                Order(game,seat,Maneuver.Stop,carrier);
                return (game.Tick-before.Tick,(int)Math.Round(distance));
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
            var (approach,flank)=OutpostRaidApproach(d,seat,guard,target,outward);
            d.StageReach(guard,approach);
            d.Step();
            Scenario.Order(d,rival,new Directive(Maneuver.March,guard,flank.X,flank.Y,flags:OrderFlags.Direct|OrderFlags.Exact));
            Until(d,OrderedTravelTicks(d,rival,guard,flank)+Duel.Rate*10,()=>
            {
                var gun=d.CrewStepSample(guard,lead);
                return (gun.X,gun.Y)==flank;
            },$"Guard did not reach the outpost at {flank}");
            // Start the paid ticket during real extraction. The cargo needs
            // one movement tick after pickup before the lethal deployment tick.
            const int pickupLead=2;
            int trainTicks=d.Config.Duration(Hull.Scout)+d.Config.DeployTicks;
            int pickupTicks=trainTicks-pickupLead;
            Until(d,BeginLoad(),()=>d.HarvestSample(carrier).WorkTicks==pickupTicks,
                "No live pickup countdown for the timed raid");
            var pickup=Actor(d,seat,carrier);
            Require(pickup.Cargo==0 && pickup.State==Work.Gather && pickup.NodeId==node,
                "Timed raid did not start from an unpaid extraction");
            int beforeTraining=V().Stock;
            Order(d,seat,Maneuver.Train,post,(int)Hull.Scout);
            var doomed=Actor(d,seat,post).Jobs.Single();
            Require(doomed.Duration+doomed.DeployTicks==trainTicks,"Timed raid training quote changed");
            OutpostVolley(d,rival,guard,post,trainTicks);
            var due=Actor(d,seat,post);
            Require(due.QueueTicks+due.DeployTicks==1 && due.Jobs.Single().Id==doomed.Id,
                "Scout not due on the next tick");
            var moving=Actor(d,seat,carrier);
            Require(!At(moving,(pickup.X,pickup.Y)) && moving.Cargo==config.Load(false) && moving.State==Work.Return &&
                AtFace(due,(moving.TargetX,moving.TargetY)),"Lost in-transit load or primary receiving face");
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
            ClearOutpostReceiptShot(d,seat,builder,guard,successorPost,carrier);
            (int X,int Y) destination=default;
            (int Ticks,Contact Carrier) LastStep(Duel game)
            {
                int begin=game.Tick;
                Until(game,Leg(carrier,game)+Rate,()=>game.HarvestArrival(carrier),"Never approached the rebuilt depot");
                return (game.Tick-begin+1,Actor(game,seat,carrier));
            }
            foreach(bool fire in new[]{false,true})
            {
                int initial=V().Remaining[node];
                Load();
                var arrival=Actor(d,seat,carrier);
                var face=(arrival.TargetX,arrival.TargetY);
                Require(AtFace(successorPost,face),"Rebuilt receiver unavailable");
                if(!fire)
                {
                    destination=face;
                    LastStep(d);
                }
                else
                {
                    Require(face==destination,"Paired return did not use the same loading face");
                    // Measure the second trip from its own loaded state. Its
                    // outbound start can differ from the first trip's start.
                    var loadedCut=d.CaptureCheckpoint();
                    var paidControl=Scenario.Staged(loadedCut.Restore());
                    var (returnTicks,beforeArrival)=LastStep(paidControl);
                    Require(AtFace(successorPost,(beforeArrival.TargetX,beforeArrival.TargetY)) &&
                        (beforeArrival.TargetX,beforeArrival.TargetY)==face && Deliver(successorPost,paidControl).ticks==1,
                        "Matched control did not pay at the same face on the next tick");
                    OutpostVolley(d,rival,guard,carrier,returnTicks,loadedCut);
                    var threatened=Actor(d,seat,carrier);
                    Require(At(threatened,(beforeArrival.X,beforeArrival.Y)) &&
                        (threatened.TargetX,threatened.TargetY)==face,"Raid changed the last step before delivery");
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
            Scenario.ObserveOutcome($"bank/seat-{seat}",new { Seat=seat,Board=board.Code,
                OriginalDepot=post,Replacement=successor,Hauler=carrier,d.Tick });
            Console.WriteLine($"PASS outpost {board.Code} bank {seat} home/local/redirect (ticks,mm) {longRun}/{shortRun}/{detour} " +
                $"receiver {post} to {lab.Id}, restored as {successor}");
        }
    }
}
