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
            foreach(int seat in new[]{0,1})
            {
                var loss=OutpostDefeat(board,seat,10);
                foreach(int speed in new[]{37,80})
                    Require(OutpostDefeat(board,seat,speed).SequenceEqual(loss),"Playback changed a terminal job");
                var doors=OutpostDoors(board,seat,10);
                foreach(int speed in new[]{37,80})
                    Require(OutpostDoors(board,seat,speed).SequenceEqual(doors),"Playback altered a paid release");
                OutpostBank(board,seat);
                var normal=OutpostBerth(seat,10);
                foreach(int speed in new[]{37,80})
                    Require(OutpostBerth(seat,speed).SequenceEqual(normal),"Playback altered a death at the berth");
            }
        }

        private static bool AtFace(Contact receiver,(int X,int Y) pt)
        {
            var site=new RidgeSite(receiver);
            return Enumerable.Range(0,SlotCount).Any(i=>site.Delivery(i,true)==pt || site.Delivery(i,false)==pt) ||
                Enumerable.Range(0,RidgeSite.Faces).Any(i=>site.Approach(i)==pt);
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
                var home=Own(d,s,Hull.Base);
                Order(d,s,Maneuver.FoundHome,0,home.X+(s==0 ? 931 : -931),home.Y-327);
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
            int node=Mine(seat);
            var ore=board.Site(node);
            int outward=seat==0 ? -1 : 1;
            var primary=(X:ore.X+341*outward,Y:ore.Y+11715);
            var reserve=(X:primary.X+12000*outward,Y:primary.Y);
            var flank=(X:primary.X-6305*outward,Y:primary.Y-3785);
            int lead=Own(d,seat,Hull.Lead).Id;
            var cap=GridField("depotLimit");
            int price=config.Price(Hull.Depot);

            void Load()
            {
                Order(d,seat,Maneuver.Gather,carrier,node);
                Until(d,5000,()=>d.CrewStepSample(carrier,lead).Cargo>0,"Remote pickup stalled");
                var c=Actor(d,seat,carrier);
                Require(c.Cargo==config.Load(false) && c.State==Work.Return,"Wrong remote load");
            }
            (int ticks,int mm) Deliver(Contact receiver)
            {
                var before=V();
                var cargo=Actor(d,seat,carrier);
                Require(AtFace(receiver,(cargo.TargetX,cargo.TargetY)), $"Wrong receiver {receiver.Id} at {d.Tick}");
                double distance=0;
                var last=d.CrewStepSample(carrier,lead);
                Until(d,5000,()=>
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
            Until(d,5000,()=>V().Units.Any(c=>c.Kind==Hull.Depot),"First foundation missing");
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
            Until(d,5000,()=>Actor(d,seat,shell.Id).BuildTicks==0,"Second builder could not finish");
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
                Require(RidgeAdvance.Need(ShelterPacket(d,seat),lab,RidgeAdvance.Network)=="Needs 2 depots · limit 1" &&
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

            March(d,rival,guard,flank);
            Until(d,15000,()=>
            {
                var gun=d.CrewStepSample(guard,lead);
                return (gun.X,gun.Y)==flank;
            },"Guard did not reach the outpost");
            Load();
            var depart=Actor(d,seat,carrier);
            Require(AtFace(Actor(d,seat,post),(depart.TargetX,depart.TargetY)),"Worker did not choose the primary");
            // A lethal shot at the exact deployment tick suppresses the spawn.
            int beforeTraining=V().Stock;
            Order(d,seat,Maneuver.Train,post,(int)Hull.Scout);
            var doomed=Actor(d,seat,post).Jobs.Single();
            Advance(d,doomed.Duration+doomed.DeployTicks-1);
            var due=Actor(d,seat,post);
            Require(due.QueueTicks+due.DeployTicks==1 && due.Jobs.Single().Id==doomed.Id,
                "Scout not due on the next tick");
            var moving=Actor(d,seat,carrier);
            Require(!At(moving,(depart.X,depart.Y)) && moving.Cargo==depart.Cargo,"Lost in-transit load");
            var loaded=V();
            Order(d,rival,Maneuver.Attack,guard,post);
            d.Step();
            var loss=ShelterPacket(d,seat);
            Require(loss.Events.Any(e=>e.Tick==d.Tick && e.Lethal && e.Target==post) &&
                loss.NetworkBuilt && !loss.NetworkReady && !loss.NetworkActive && !d.Apply(seat,network) &&
                Actor(d,seat,carrier).Cargo==moving.Cargo && loss.Stock==loaded.Stock &&
                loss.AlloyFraction==loaded.AlloyFraction,"Missing loss, early payment or lost cargo");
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
            foreach(bool fire in new[]{false,true})
            {
                int initial=V().Remaining[node];
                Load();
                var arrival=Actor(d,seat,carrier);
                var face=(arrival.TargetX,arrival.TargetY);
                Require(AtFace(successorPost,face),"Rebuilt receiver unavailable");
                Until(d,1200,()=>
                {
                    var w=d.CrewStepSample(carrier,lead);
                    long dx=face.TargetX-w.X,dy=face.TargetY-w.Y;
                    return (dx*dx+dy*dy)*Rate*Rate<=(long)arrival.Speed*arrival.Speed;
                },"Never approached the rebuilt depot");
                var last=V();
                Require(last.Remaining[node]==initial-arrival.Cargo && Actor(d,seat,carrier).Cargo==arrival.Cargo &&
                    !At(Actor(d,seat,carrier),face),"Late arrival check missed pickup");
                if(!fire)
                {
                    Require(Deliver(successorPost).ticks==1,"Control did not unload at the next tick");
                    continue;
                }
                Order(d,rival,Maneuver.Attack,guard,carrier);
                d.Step();
                var terminal=ShelterPacket(d,seat);
                Require(terminal.Events.Count(e=>e.Tick==d.Tick && e.Lethal && e.Target==carrier &&
                    (e.TX,e.TY)==face)==1 && terminal.Units.All(c=>c.Id!=carrier) &&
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
