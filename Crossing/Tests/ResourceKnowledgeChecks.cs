#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Keep an oracle outside the claim predicates. Compare actual seat
        // packets, receipts and committed orders at the same simulation cut.
        // Only the host fixture uses unrevealed positions to stage witnesses.
        internal static void ResourceKnowledgeChecks()
        {
            var host=RidgeMap.Reference.WithPrivateDeposits();
            var first=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:host);
            // Hold the actual viewer fixed. A requested start can be
            // reassigned by joint clearance, so inspect real assignments.
            int viewer=first.View(0).HomePad,other=first.View(1).HomePad;
            int alternate=Enumerable.Range(0,host.PairedDrawCount).First(draw=>
            {
                var pair=host.PairedHomes(draw);
                if(pair.First!=viewer || pair.Second==other) return false;
                var plan=RidgeDeployment.CreatePair(first.Participants,host,first.Config,draw);
                return plan[0].Pad==viewer && plan[1].Pad!=other;
            });
            var second=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:host,deployments:alternate);
            int a=HomeNode(first.View(1).HomePad),b=HomeNode(second.View(1).HomePad);
            Require(a!=b && first.View(0).HomePad==second.View(0).HomePad &&
                first.BoardAgreement==second.BoardAgreement,"Need different hidden rivals on one public survey");
            bool proposalsSame=Same(first,second,0,"private proposals");
            CommitRoster(first);
            CommitRoster(second);
            bool openingSame=Same(first,second,0,"occupied opening");
            foreach(int id in new[]{a,b})
            {
                Require(first.View(0).HomeFor(1)<0 && second.View(0).HomeFor(1)<0,"Rival start disclosed");
                var left=Denied(first,0,id,false);
                var right=Denied(second,0,id,false);
                Require(left.SequenceEqual(right),"Rival deployment changed refusal reason, cost or tick");
            }
            var point=host.PickupAt(a,SlotCount/2);
            foreach(var game in new[]{first,second})
            {
                game.SetObserverFixture(Own(game,0,Hull.Patrol).Id,point);
                SeatPacket(game.View(0),out var seen);
                Require(seen.Layout.TrySite(a,out var actual) && actual==host.Site(a) &&
                    seen.Observed(a) && seen.KnownSeam(a) && seen.Remaining[a]>0 &&
                    seen.SurveyTick(a)==game.Tick,"Scouting found ore only when a rival chose the district");
            }
            bool visibleDifference=!SeatPacket(first.View(0)).SequenceEqual(SeatPacket(second.View(0)));
            Require(visibleDifference,"Disclosure control never distinguished visible rival activity");
            Scenario.ObserveOutcome("ResourceKnowledgeChecks/hidden-rival-twins", new {
                First = a, Second = b, ProposalsSame = proposalsSame, OpeningSame = openingSame,
                RevealedDifference = visibleDifference
            }, "RIDGE_SCENARIOS.DuelChecks.ResourceKnowledgeChecks");

            // Same assignments this time. An unchosen inland seam has one
            // remaining unit. Both observers measure it and leave. Only one
            // rival actually gathers the last unit while out of sight.
            const int seat=2,rival=1;
            var people=MatchFixtures.People(3);
            people[seat]=new RidgeParticipant(seat,seat,Side.Custodians,RidgeController.Human);
            // Exercise the short legal work interval on this one-unit
            // fixture. The untouched branch advances to the same tick.
            int gather=GridField("gatherTicks");
            Require(MatchFixtures.Rules(people.Length).TrySet(gather,RidgeConfig.Setting(gather).Min,out var rules),
                "Missing short extraction control");
            var start=new Duel(new RidgeDeployment(new RidgeRoster(people),RidgeMap.Reference,rules));
            CommitRoster(start);
            var map=start.ResourceFixtureMap;
            int node=map.Homelands.ToArray().Select(HomeNode)
                .First(i=>Enumerable.Range(0,start.SeatCount).All(s=>HomeNode(start.View(s).HomePad)!=i));
            var pickup=map.PickupAt(node,SlotCount/2);
            var witness=Own(start,seat,Hull.Worker);
            int miner=Own(start,rival,Hull.Worker).Id;
            start.HarvestRemainder(node,1);
            Denied(start,seat,node,false);
            start.SetObserverFixture(witness.Id,pickup);
            start.Step();
            int reading=start.Tick;
            Require(start.View(seat).Observed(node) && start.View(seat).Remaining[node]==1,
                "Unassigned district did not support a real positive survey");
            start.SetObserverFixture(witness.Id,(witness.X,witness.Y));
            start.SetObserverFixture(miner,pickup);
            var saved=start.CaptureCheckpoint();
            var full=Scenario.Staged(saved.Restore());
            var empty=Scenario.Staged(saved.Restore());
            Order(empty,rival,Maneuver.Gather,miner,node);
            Until(empty,empty.Config.GatherTicks+Duel.Rate,()=>empty.HarvestSample(miner).Cargo==1,
                "Rival never took the final unit");
            Advance(full,empty.Tick-full.Tick);
            Require(empty.View(rival).Remaining[node]==0 && full.View(rival).Remaining[node]==1 &&
                empty.HarvestSample(miner).Source==node && full.HarvestSample(miner).Cargo==0,
                "Hidden worlds did not differ by one real extraction");
            bool hiddenSame=Same(full,empty,seat,"hidden exhaustion");
            foreach(var game in new[]{full,empty})
            {
                SeatPacket(game.View(seat),out var view);
                Require(view.Layout.TrySite(node,out var history) && history==map.Site(node) &&
                    !view.Observed(node) && view.KnownSeam(node) && view.Remaining[node]==1 &&
                    view.SurveyTick(node)==reading && view.ReportedContact(miner)==null &&
                    RidgeStanding.WorkerGatherEligibility(view,view.ReportedContact(witness.Id)!,node)=="",
                    "Stale inland reading leaked live stock or became unavailable");
                Order(game,seat,Maneuver.RallyNode,Own(game,seat,Hull.Base).Id,node);
                Order(game,seat,Maneuver.Gather,witness.Id,HomeNode(view.HomePad));
                Require(game.Apply(seat,new Directive(Maneuver.Gather,witness.Id,node,flags:OrderFlags.Append),
                    out var reply) && reply.Stage==RidgeOrderStage.Queued && reply.Pending==1 &&
                    Actor(game,seat,witness.Id).OrderInputs[0].X==node,"Hidden stock changed the queued return");
            }
            bool queuedSame=Same(full,empty,seat,"dated rally and queue");
            var site=map.Site(node);
            var size=map.Scale.DryOre(site.Type);
            var box=new RidgeSite(node,seat,Hull.Worker,site.X,site.Y,size.HalfX,size.HalfY,scale:map.Scale);
            var hand=map.PickupAt(node,0);
            var door=Enumerable.Range(0,RidgeSite.Faces).Select(i=>RidgeConvoy.Door(box,Hull.Sluice,i))
                .First(p=>RidgeConvoy.Fits(map,Hull.Sluice,p.X,p.Y) && map.Visible(p.X,p.Y,site.X,site.Y) &&
                    !Duel.TargetOverlap(Hull.Worker,hand.X,hand.Y,Hull.Sluice,p.X,p.Y,map.Scale) &&
                    !Duel.TargetOverlap(Hull.Worker,pickup.X,pickup.Y,Hull.Sluice,p.X,p.Y,map.Scale));
            foreach(var game in new[]{full,empty})
            {
                game.SetObserverFixture(witness.Id,hand);
                int rig=game.FleetActor(seat,Hull.Sluice,door);
                SeatPacket(game.View(seat),out var view);
                Require(view.Layout.TrySite(node,out var resurvey) && resurvey==site &&
                    view.Observed(node) && view.SurveyTick(node)==game.Tick && game.Tick>reading &&
                    view.KnownSeam(node) && view.Remaining[node]==(game==full ? 1 : 0),
                    "Resurvey conflated a measured zero with an undiscovered deposit");
                if(game==empty) Denied(game,seat,node,true,rig);
                else
                {
                    Require(RidgeActions.HarvestReason(view,view.ReportedContact(rig)!,node)=="",
                        "Visible unchosen deposit refused an available industrial face");
                    Order(game,seat,Maneuver.Gather,witness.Id,node);
                    Order(game,seat,Maneuver.Gather,rig,node);
                    Require(Actor(game,seat,witness.Id).NodeId==node && Actor(game,seat,rig).NodeId==node &&
                        game.View(seat).Remaining[node]==1 && game.View(seat).Stock==view.Stock,
                        "Worker or industrial order failed, reserved raw or granted spendable stock");
                }
            }
            Scenario.ObserveOutcome("ResourceKnowledgeChecks/hidden-depletion-twins", new {
                HiddenSame = hiddenSame, QueuedSame = queuedSame, Full = full.View(seat).Remaining[node],
                Empty = empty.View(seat).Remaining[node], Before = reading, After = empty.View(seat).SurveyTick(node)
            }, "RIDGE_SCENARIOS.DuelChecks.ResourceKnowledgeChecks");
            Console.WriteLine("PASS hidden deployment and extraction twins, dated rally, queue, resurvey and competing claims");

            static bool Same(Duel left,Duel right,int viewer,string why)
            {
                bool equal=SeatPacket(left.View(viewer)).SequenceEqual(SeatPacket(right.View(viewer)));
                Require(equal,$"Seat {viewer} learned {why} through its report at {left.Tick}");
                return equal;
            }

            static RidgeOrderResult[] Denied(Duel game,int viewer,int id,bool depleted,int rig=-1)
            {
                var view=game.View(viewer);
                var bytes=SeatPacket(view,out var wire);
                var state=game.SaveState();
                int worker=Own(game,viewer,Hull.Worker).Id;
                string reason=depleted ? "Deposit exhausted." : "Bring this deposit into sight.";
                Require(view.Layout.TrySite(id,out var local)==depleted &&
                    wire.Layout.TrySite(id,out var received)==depleted && local==received &&
                    local==(depleted ? game.ResourceFixtureMap.Site(id) : default) &&
                    wire.KnownSeam(id)==depleted && wire.Observed(id)==depleted &&
                    wire.Remaining[id]==(depleted ? 0 : -1) && wire.SurveyTick(id)==(depleted ? game.Tick : -1) &&
                    RidgeStanding.WorkerGatherEligibility(wire,wire.ReportedContact(worker)!,id)==reason &&
                    RidgeStanding.SupplyReason(wire,id)==reason &&
                    (rig<0 || RidgeActions.HarvestReason(wire,wire.ReportedContact(rig)!,id)==reason),
                    $"Wrong disclosure or resource advice for {viewer} at {id}");
                var replies=new System.Collections.Generic.List<RidgeOrderResult>();
                void Refuse(Directive order)
                {
                    Require(!game.Apply(viewer,order,out var receipt) && receipt.Stage==RidgeOrderStage.Refused &&
                        receipt.Tick==view.Tick && receipt.Ticket==0 && receipt.Alloy==0 && receipt.Rare==0,
                        $"Unexpected {order.Action} at {id} for {order.Unit}, {order.Flags}");
                    replies.Add(receipt);
                }
                Refuse(new Directive(Maneuver.RallyNode,Own(game,viewer,Hull.Base).Id,id));
                foreach(int actor in rig<0 ? new[]{worker} : new[]{worker,rig})
                {
                    Refuse(new Directive(Maneuver.Gather,actor,id));
                    Refuse(new Directive(Maneuver.Gather,actor,id,flags:OrderFlags.Append));
                }
                Require(bytes.SequenceEqual(SeatPacket(game.View(viewer))) && state.SequenceEqual(game.SaveState()),
                    "Refused resource probe mutated a report, order, claim or host state");
                return replies.ToArray();
            }
        }
    }
}
