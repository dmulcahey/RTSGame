#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;
using SeamKnowledge=Crossing.Duel.SeamKnowledge;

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
            // Withdraw before deployment on a separate copy. This seat
            // retains its declared starter but has no observers or orders.
            var withdrawn=start.CaptureCheckpoint().Restore();
            Require(withdrawn.Apply(seat,new Directive(Maneuver.Concede)) && !withdrawn.InPlay(seat),
                "Opening observer was not withdrawn");
            SeatPacket(withdrawn.View(seat),out var proposal);
            int home=HomeNode(proposal.HomePad);
            int budget=Duel.InitialDeposit(withdrawn.ResourceFixtureMap,rules,home,withdrawn.SeatCount);
            Require(budget>0 && proposal.KnownSeam(home) && !proposal.Observed(home) &&
                proposal.Remaining[home]==budget && proposal.SurveyTicks[home]==-1 &&
                RidgeStanding.SupplyReason(proposal,home)=="Bring this deposit into sight.",
                "A declared starter became an observation or conferred mining rights");
            CheckReading(withdrawn,proposal,home,SeamKnowledge.Starter,budget,-1);

            CommitRoster(start);
            var map=start.ResourceFixtureMap;
            int node=map.Homelands.ToArray().Select(HomeNode)
                .First(i=>Enumerable.Range(0,start.SeatCount).All(s=>HomeNode(start.View(s).HomePad)!=i));
            var pickup=map.PickupAt(node,SlotCount/2);
            var witness=Own(start,seat,Hull.Worker);
            int miner=Own(start,rival,Hull.Worker).Id;
            start.HarvestRemainder(node,1);
            Denied(start,seat,node,false);
            CheckDiscovery(start.CaptureCheckpoint().Restore(),seat,witness.Id,node);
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
            var retained=empty.View(rival);
            var original=SeatPacket(retained,out var retainedWire);
            CheckReading(empty,retainedWire,node,SeamKnowledge.Observed,1,empty.Tick);
            Order(empty,rival,Maneuver.Gather,miner,node);
            Until(empty,empty.Config.GatherTicks+Duel.Rate,()=>empty.HarvestSample(miner).Cargo==1,
                "Rival never took the final unit");
            Advance(full,empty.Tick-full.Tick);
            Require(empty.View(rival).Remaining[node]==0 && full.View(rival).Remaining[node]==1 &&
                empty.HarvestSample(miner).Source==node && full.HarvestSample(miner).Cargo==0,
                "Hidden worlds did not differ by one real extraction");
            Require(retained.Tick<empty.Tick && original.SequenceEqual(SeatPacket(retained)) &&
                new RidgeHarvestFacts(retainedWire,node).Reading is { Knowledge:SeamKnowledge.Observed, Amount:1 } prior &&
                prior.Tick==retained.Tick && RidgeStanding.SupplyReason(retained,node)=="" &&
                RidgeStanding.SupplyReason(empty.View(rival),node)=="Deposit exhausted.",
                "A real extraction changed a retained observation or failed to update the new one");
            bool hiddenSame=Same(full,empty,seat,"hidden exhaustion");
            foreach(var game in new[]{full,empty})
            {
                SeatPacket(game.View(seat),out var view);
                Require(view.Layout.TrySite(node,out var history) && history==map.Site(node) &&
                    !view.Observed(node) && view.KnownSeam(node) && view.Remaining[node]==1 &&
                    view.SurveyTick(node)==reading && view.ReportedContact(miner)==null &&
                    RidgeStanding.WorkerGatherEligibility(view,view.ReportedContact(witness.Id)!,node)=="",
                    "Stale inland reading leaked live stock or became unavailable");
                CheckReading(game,view,node,SeamKnowledge.Remembered,1,reading);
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
                CheckReading(game,view,node,SeamKnowledge.Observed,game==full ? 1 : 0,game.Tick,rig);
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

            // Stage a clear sight line just outside the survey radius on a
            // separate copy. The twins keep their original discovery history.
            static void CheckDiscovery(Duel copy,int viewer,int observer,int id)
            {
                var site=copy.ResourceFixtureMap.Site(id);
                var ground=copy.OccupiedFixtureGround;
                int reach=copy.View(viewer).SeamSurveyRange(id)+1;
                var edge=Enumerable.Range(0,RidgeHeading.Turn).Select(heading=>
                {
                    var axis=RidgeHeading.At(heading);
                    return (X:site.X+(int)Math.Round(reach*axis.Cos),Y:site.Y+(int)Math.Round(reach*axis.Sin));
                }).First(p=>!ground.Blocked(p.X,p.Y) && ground.FireLine(p.X,p.Y,site.X,site.Y));
                copy.SetObserverFixture(observer,edge);
                SeatPacket(copy.View(viewer),out var located);
                Require(located.KnownSeam(id) && !located.Observed(id) && located.SurveyTicks[id]==copy.Tick &&
                    located.SurveyTick(id)==-1 && located.Remaining[id]==-1 &&
                    RidgeStanding.SupplyReason(located,id)=="Move closer to survey this deposit.",
                    "Distant observer surveyed stock or lost the discovery date");
                CheckReading(copy,located,id,SeamKnowledge.Located,-1,copy.Tick);
            }

            static void CheckReading(Duel game,DuelView wire,int id,SeamKnowledge kind,int amount,int date,int rig=-1)
            {
                var state=game.SaveState();
                var live=game.HarvestFacts(wire.Seat,id);
                var decoded=new RidgeHarvestFacts(wire,id);
                int expectedNode=kind==SeamKnowledge.Unknown ? -1 : id;
                bool Matches(Duel.SeamObservation reading) => reading.Knowledge==kind &&
                    reading.Node==expectedNode && reading.Amount==amount && reading.Tick==date;
                Require(Matches(live.Reading) && live.Reading.Equals(decoded.Reading) &&
                    live.Layout.DisclosedDeposits==wire.Layout.DisclosedDeposits,
                    $"Live and decoded {kind} readings disagreed for seat {wire.Seat}, deposit {id} at {wire.Tick}");
                Require(RidgeStanding.SupplyReason(live.Layout,id,default)=="Bring this deposit into sight.",
                    "The default observation disclosed or authorized a deposit");
                if(rig>=0)
                {
                    var collector=wire.ReportedContact(rig)!;
                    string expected=amount==0 ? "Deposit exhausted." : "";
                    Require(RidgeActions.HarvestQuote(live,collector,id,out var actual)==expected &&
                        RidgeActions.HarvestQuote(decoded,collector,id,out var quoted)==expected &&
                        (actual.Path!=null)==(amount>0) && (quoted.Path!=null)==(amount>0) &&
                        RidgeStanding.SupplyReason(live.Layout,HomeNode(wire.HomePad),live.Reading)=="Bring this deposit into sight.",
                        "Collector used a different balance, approach or deposit from the disclosed reading");
                }
                Require(state.SequenceEqual(game.SaveState()),"Reading or quoting a deposit altered host state");
            }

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
                if(!depleted) CheckReading(game,wire,id,SeamKnowledge.Unknown,-1,-1);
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
