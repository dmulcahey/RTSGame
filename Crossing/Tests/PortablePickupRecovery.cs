#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal void CheckPickupTraffic(int workerId,int foreignId,bool ordered)
        {
            var worker=Find(workerId)!;
            var body=Find(foreignId)!;
            if(worker.Seat==body.Seat || !RidgeVisible(worker.Seat,body) ||
                (body.Path is { Count:>0 })!=ordered || body.Stalled!=0)
                throw new InvalidOperationException("Expected a disclosed body with the requested private order");
            var index=candidates??=new CandidateGrid();
            index.BuildSensors(this,null);
            foreach(var grid in new CandidateGrid?[]{null,index})
            {
                using var scratch=new DetourScratch(this);
                Parked(worker,worker.X,worker.Y,grid,scratch.Boxes,keepDestination:false);
                if(!scratch.Boxes.Any(b=>b.L+b.R==2*body.MapX && b.T+b.B==2*body.MapY))
                    throw new InvalidOperationException("A disclosed pickup obstacle disappeared with its private order");
            }
        }

        internal (int Slot,int Stalled,int Nominal,int Body) PortablePickupProbe(int workerId,int lane)
        {
            var worker=Find(workerId) ?? throw new InvalidOperationException("Missing authored pickup worker");
            var p=layout.PickupAt(worker.NodeId,lane);
            int occupant=0;
            // Independent of PickupOccupied and the route search. The case
            // owns these bodies and measures their actual footprint and pose.
            foreach(var actor in units.ForSeat(worker.Seat).Actors)
            {
                if(actor==worker || actor.Health<=0 || actor.Speed<=0 || RidgeStats.Marine(actor.Kind)) continue;
                long gap=Gap(worker,actor);
                if(Distance2(actor,p.X,p.Y)>=gap*gap && RidgeSpan(actor.MapX,actor.MapY,p.X,p.Y)>=gap*gap) continue;
                occupant=actor.Id;
                break;
            }
            return (worker.Slot,worker.Stalled,RidgeLane(worker,worker.NodeId),occupant);
        }
    }

    public static partial class DuelChecks
    {
        private const int PortableFreeLane=2;
        private const string PortablePickupRecipe="harvest-pickup-recovery";

        internal sealed record PortablePickupInputs(int Draw,int Seat,int Node,int Carrier,int Blocker);
        private sealed record PickupSetup(int Seat,int Node,(int X,int Y)[] Faces,int Away,int Gap,
            (int X,int Y) Contact,int Carrier,int Blocker);

        private static RidgeConfig PortablePickupRules() =>
            Preset((GridField("startingWorkers"),1),(GridField("startingGuards"),0),
                (GridField("fog"),0),(GridField("weatherTicks"),0));

        // Materialize the nominal source through the same validated
        // authority path as SupplyBid, then hold the actual occupied
        // pre-branch situation for both outcomes.
        internal static (Duel Game,PortablePickupInputs Inputs) AuthorPortablePickupRecovery()
        {
            var authority=FreezeSupplyGeometry(RidgeMap.Reference);
            var d=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,PortablePickupRules(),survey:authority,deployments:0);
            Scenario.Record(d);
            CommitRoster(d);
            Require(d.Deployment?.RequestedDraw==0 && d.CheckpointTerrain.SameDeposits(authority),
                "The authored pickup must use the declared synthetic authority and requested opening");
            foreach(int seat in new[]{0,1})
            {
                var opening=d.View(seat);
                var map=opening.Layout;
                var founder=Own(d,seat,Hull.Worker);
                int node=HomeNode(opening.HomePad);
                var faces=Enumerable.Range(0,SlotCount).Select(i=>map.PickupAt(node,i)).ToArray();
                var seam=map.Site(node);
                int away=Math.Sign(faces[0].Y-seam.Y);
                int gap=Duel.Gap(Hull.Worker,Hull.Patrol,map.Scale);
                if(away==0 || faces.Any(p=>p.Y!=faces[0].Y)) continue;
                (int X,int Y) Middle(int a,int b) => ((faces[a].X+faces[b].X)/2,(faces[a].Y+faces[b].Y)/2);
                var contact=Middle(0,1);
                var farHolder=Middle(3,4);
                var spare=faces[PortableFreeLane];
                if(!d.OpenProjectStand(Hull.Patrol,contact.X,contact.Y) ||
                   !d.OpenProjectStand(Hull.Worker,spare.X,spare.Y) ||
                   !d.OpenProjectStand(Hull.Worker,farHolder.X,farHolder.Y) ||
                   !Duel.TargetOverlap(Hull.Worker,faces[0].X,faces[0].Y,Hull.Patrol,contact.X,contact.Y,map.Scale) ||
                   !Duel.TargetOverlap(Hull.Worker,faces[1].X,faces[1].Y,Hull.Patrol,contact.X,contact.Y,map.Scale) ||
                   !Duel.TargetOverlap(Hull.Worker,faces[3].X,faces[3].Y,Hull.Worker,farHolder.X,farHolder.Y,map.Scale) ||
                   !Duel.TargetOverlap(Hull.Worker,faces[4].X,faces[4].Y,Hull.Worker,farHolder.X,farHolder.Y,map.Scale) ||
                   Duel.TargetOverlap(Hull.Worker,spare.X,spare.Y,Hull.Patrol,contact.X,contact.Y,map.Scale) ||
                   Duel.TargetOverlap(Hull.Worker,spare.X,spare.Y,Hull.Worker,farHolder.X,farHolder.Y,map.Scale)) continue;

                int outside=Math.Sign(faces[0].X-faces[1].X);
                bool Clears((int X,int Y) from,(int X,int Y) to,Hull body,int x,int y)
                {
                    long radius=Duel.Gap(Hull.Worker,body,map.Scale);
                    return RidgeFleet.SegmentDistanceSquared(x,y,from.X,from.Y,to.X,to.Y)>=radius*radius;
                }

                bool ClearSweep((int X,int Y) from,(int X,int Y) to) =>
                    RidgeConvoy.Clear(map,Hull.Worker,from.X,from.Y,to.X,to.Y) &&
                    opening.Units.Where(u=>u.Id!=founder.Id && u.Health>0 && RidgeConvoy.LandMobile(u.Kind))
                        .All(u=>Clears(from,to,u.Kind,u.X,u.Y)) &&
                    Clears(from,to,Hull.Worker,farHolder.X,farHolder.Y);

                bool ClearStand((int X,int Y) p)
                {
                    if(!d.OpenForStage(founder.Id,p.X,p.Y) || !ClearSweep(p,faces[0]) ||
                       !Clears(p,p,Hull.Patrol,contact.X,contact.Y) ||
                       !Clears(p,p,Hull.Worker,spare.X,spare.Y)) return false;
                    // Require physical room for a bypass even while the
                    // Patrol still occupies the original two faces.
                    var turn=(X:spare.X,Y:p.Y);
                    return ClearSweep(p,turn) && ClearSweep(turn,spare) &&
                        Clears(p,turn,Hull.Patrol,contact.X,contact.Y) &&
                        Clears(turn,spare,Hull.Patrol,contact.X,contact.Y);
                }
                var stand=(from depth in new[]{3,2,4,5,6}
                           from flank in new[]{0,1,2,3}
                           let point=(X:faces[0].X+outside*flank*gap,Y:faces[0].Y+away*depth*gap)
                           where ClearStand(point)
                           select point).Select(p=>((int X,int Y)?)p).FirstOrDefault();
                if(stand is not { } start) continue;

                // The founding worker may be in the pickup apron on this
                // authored deposit layout. Use it as the carrier instead of
                // creating a second worker that would queue behind it.
                int carrier=founder.Id;
                d.StageReach(carrier,start);
                d.StageLandmarkActor(seat,Hull.Worker,farHolder.X,farHolder.Y);
                Scenario.Order(d,seat,new Directive(Maneuver.Gather,carrier,node,flags:OrderFlags.Direct));
                var started=Actor(d,seat,carrier);
                Require(started.NodeId==node && (started.TargetX,started.TargetY)==faces[0] &&
                    d.PortablePickupProbe(carrier,0).Slot==0,"The original pickup was not claimed through ordinary Gather");
                int blocker=d.StageLandmarkActor(seat,Hull.Patrol,contact.X,contact.Y);
                Require(d.StagedSource && d.PortablePickupProbe(carrier,1).Body==blocker &&
                    d.PortablePickupProbe(carrier,PortableFreeLane).Body==0,
                    "Synthetic origin or common blocked/free geometry was lost");
                Console.WriteLine($"PICKUP_COMMON draw={d.StartDraw} seat={seat} node={node} start={start} " +
                    $"fingerprint={RecordedMatch.Hex(MatchRecording.Fingerprint(d))}");
                return (d,new PortablePickupInputs(d.StartDraw,seat,node,carrier,blocker));
            }
            throw new InvalidOperationException("The frozen two-seat reference opening offers no legal common pickup control.");
        }

        internal static bool AtPortablePickupRecoveryCut(Duel game,PortablePickupInputs input)
        {
            if(game.Tick!=1 || !game.StagedSource || !game.AllActiveSeatsReady || game.Solo ||
                !game.Participants.Paired || game.StartDraw!=input.Draw || !game.Config.Equals(PortablePickupRules()) ||
                (uint)input.Seat>=RidgeCapacity.PairedSeats) return false;
            var terrain=game.CheckpointTerrain;
            var reference=RidgeMap.Reference;
            if(!terrain.HasPrivateDeposits || !terrain.SameSurvey(reference) ||
                !Enumerable.Range(0,terrain.SiteTotal).All(i=>terrain.Site(i)==reference.Site(i) && terrain.DepositYield(i)==0))
                return false;
            var view=game.View(input.Seat);
            if(input.Node!=HomeNode(view.HomePad) ||
                view.ReportedContact(input.Carrier) is not {Kind:Hull.Worker,Cargo:0} carrier || carrier.Seat!=input.Seat ||
                view.ReportedContact(input.Blocker) is not {Kind:Hull.Patrol} blocker || blocker.Seat!=input.Seat) return false;
            var setup=ReadPortablePickup(game,input);
            var first=game.PortablePickupProbe(input.Carrier,0);
            return setup.Away!=0 && setup.Faces.All(p=>p.Y==setup.Faces[0].Y) && At(blocker,setup.Contact) &&
                carrier.NodeId==input.Node && (carrier.TargetX,carrier.TargetY)==setup.Faces[0] &&
                first.Slot==0 && first.Stalled==0 && first.Body==input.Blocker &&
                game.PortablePickupProbe(input.Carrier,1).Body==input.Blocker &&
                game.PortablePickupProbe(input.Carrier,PortableFreeLane).Body==0 &&
                game.PortablePickupProbe(input.Carrier,3).Body!=0 && game.PortablePickupProbe(input.Carrier,4).Body!=0;
        }

        private static PickupSetup ReadPortablePickup(Duel game,PortablePickupInputs input)
        {
            var map=game.View(input.Seat).Layout;
            var faces=Enumerable.Range(0,SlotCount).Select(i=>map.PickupAt(input.Node,i)).ToArray();
            var contact=((faces[0].X+faces[1].X)/2,(faces[0].Y+faces[1].Y)/2);
            int away=Math.Sign(faces[0].Y-map.Site(input.Node).Y);
            return new PickupSetup(input.Seat,input.Node,faces,away,Duel.Gap(Hull.Worker,Hull.Patrol,map.Scale),
                contact,input.Carrier,input.Blocker);
        }

        internal static void VerifyPortablePickupRecoveryHistory(Duel game,RecordedMatch prefix)
        {
            VerifyHarvestReadiness(game,prefix,inputs:6);
            Require(prefix.Staged,"Pickup recovery lost its synthetic stage origin");
            foreach(int index in new[]{2,3,5})
            {
                var fixture=prefix.Input(index);
                Require(fixture.Tick==1 && fixture.Seat==-1 && fixture.Origin==InputOrigin.Fixture && fixture.Accepted,
                    $"Pickup recovery lost its valid setup edit {index}");
            }
            var gather=prefix.Input(4);
            Require(gather.Tick==1 && gather.Origin==InputOrigin.Player && gather.Accepted && (uint)gather.Seat<RidgeCapacity.PairedSeats &&
                game.View(gather.Seat).ReportedContact(gather.Order.Unit) is {Kind:Hull.Worker} carrier && carrier.Seat==gather.Seat &&
                carrier.NodeId==HomeNode(game.View(gather.Seat).HomePad) && game.PortablePickupProbe(carrier.Id,0).Slot==0 &&
                gather.Order.Same(new Directive(Maneuver.Gather,carrier.Id,HomeNode(game.View(gather.Seat).HomePad),flags:OrderFlags.Direct)),
                "Pickup recovery lost the original accepted Gather claim");
        }

        // The matched control starts both outcomes from one checked
        // authored situation, with independent mutable state per branch.
        private static void PortablePickupRecoveryMatched()
        {
            var (free,input)=Scenario.Situation.Load<PortablePickupInputs>(PortablePickupRecipe,startGameplay:false);
            using var freeJournal=free.Recording!;
            var setup=ReadPortablePickup(free,input);
            var checkpoint=free.CaptureCheckpoint();
            var occupied=checkpoint.Restore();
            occupied.RestoreKnowledge(free.CaptureKnowledge());
            Require(!ReferenceEquals(free,occupied) && checkpoint.State.SequenceEqual(occupied.SaveState()),
                "The two pickup controls did not begin from one identical occupied cut");
            RequireHarvestCut(free,occupied);
            using var occupiedJournal=Scenario.Record(occupied);
            Scenario.Situation.CompareBranch(PortablePickupRecipe,occupied,"occupied");
            PortablePickupRecovery(setup,free,allOccupied:false);
            PortablePickupRecovery(setup,occupied,allOccupied:true);
        }

        private static void PickupOrderPrivacy(PickupSetup setup,Duel stalled)
        {
            var (seat,carrier)=(setup.Seat,setup.Carrier);
            var worker=Actor(stalled,seat,carrier);
            int gap=Duel.Gap(Hull.Worker,Hull.Worker,stalled.Scale);
            // Place a disclosed worker off the apron. Only its owner's
            // queued motion differs when the stalled worker has to replan.
            var map=stalled.View(seat).Layout;
            var lanes=from dx in new[]{-1,1,0}
                      from dy in new[]{-1,1,0}
                      where dx!=0 || dy!=0
                      let p=(X:worker.X+dx*3*gap,Y:worker.Y+dy*3*gap)
                      let q=(X:p.X+dx*gap,Y:p.Y+dy*gap)
                      where stalled.OpenProjectStand(Hull.Worker,p.X,p.Y) &&
                          stalled.OpenProjectStand(Hull.Worker,q.X,q.Y) &&
                          RidgeConvoy.Clear(map,Hull.Worker,p.X,p.Y,q.X,q.Y) &&
                          setup.Faces.All(f=>!Duel.TargetOverlap(Hull.Worker,f.X,f.Y,Hull.Worker,p.X,p.Y,map.Scale))
                      select (p,q);
            var lane=lanes.First();
            var situation=new Scenario.Situation("r55/traffic/disclosed-body",1,Scenario.Origin.Authored);
            var input=situation.Capture(stalled);
            (int Slot,(int X,int Y)[] Route) Retry(bool order)
            {
                var d=situation.Restore(input);
                int foreign=d.StageLandmarkActor(1-seat,Hull.Worker,lane.p.X,lane.p.Y);
                using var gameplay=Scenario.TimedGameplay(d,order ? "pickup-disclosed-departing" : "pickup-disclosed-stopped");
                if(order) Scenario.Order(d,1-seat,new Directive(Maneuver.March,foreign,lane.q.X,lane.q.Y,
                    flags:OrderFlags.Direct|OrderFlags.Exact));
                var contact=d.View(seat).ReportedContact(foreign);
                Require(contact is {HasOwnerFacts:false} && At(contact,lane.p),"Foreign order changed the visible pickup pose");
                d.CheckPickupTraffic(carrier,foreign,order);
                Advance(d,1);
                return (d.PortablePickupProbe(carrier,PortableFreeLane).Slot,d.OrderedNorth(carrier));
            }
            var stopped=Retry(false);
            var departing=Retry(true);
            Require(stopped.Slot==PortableFreeLane && departing.Slot==stopped.Slot && stopped.Route.Length>0 &&
                stopped.Route.SequenceEqual(departing.Route),"A private foreign order changed the pickup retry");
        }

        private static void PortablePickupRecovery(PickupSetup setup,Duel d,bool allOccupied)
        {
            var map=d.View(setup.Seat).Layout;
            var (seat,node,faces,away,gap,contact,carrier,blocker)=
                (setup.Seat,setup.Node,setup.Faces,setup.Away,setup.Gap,setup.Contact,setup.Carrier,setup.Blocker);
            const int freeLane=PortableFreeLane;
            if(allOccupied) d.StageLandmarkActor(seat,Hull.Worker,faces[freeLane].X,faces[freeLane].Y);
            string arm=allOccupied ? "occupied" : "free";

            using(Scenario.TimedGameplay(d,$"pickup-{arm}-wait"))
            {
                int travel=OrderedTravelTicks(d,seat,carrier,faces[0]);
                Until(d,checked(travel+3*Rate),()=>d.PortablePickupProbe(carrier,0).Stalled>=2*Rate-1,
                    "The paid-work route did not reach the normal obstructed retry");
                var waiting=Actor(d,seat,carrier);
                var apron=Enumerable.Range(2,4).SelectMany(n=>new[]{-1,1}.Select(side=>
                    (X:contact.X+side*n*gap,Y:contact.Y+away*n*gap)))
                    .Where(p=>(long)(p.X-contact.X)*(waiting.X-contact.X)+(long)(p.Y-contact.Y)*(waiting.Y-contact.Y)>0 &&
                        d.OpenProjectStand(Hull.Patrol,p.X,p.Y) && RidgeConvoy.Clear(map,Hull.Patrol,contact.X,contact.Y,p.X,p.Y) &&
                        faces.All(q=>!Duel.TargetOverlap(Hull.Worker,q.X,q.Y,Hull.Patrol,p.X,p.Y,map.Scale))).ToArray();
                Require(apron.Length>0,"No legal ordinary release direction for the blocker");
                var exit=apron[0];
                Scenario.Order(d,seat,new Directive(Maneuver.March,blocker,exit.X,exit.Y,flags:OrderFlags.Direct|OrderFlags.Exact));
                var disputed=d.PortablePickupProbe(carrier,1);
                Require(disputed.Slot==0 && disputed.Nominal==1 && disputed.Body==blocker,
                    "The original nominal-but-physically-occupied substitute was not reproduced");
                for(int lane=1;lane<SlotCount;lane++)
                    Require((d.PortablePickupProbe(carrier,lane).Body!=0)==(allOccupied || lane!=freeLane),
                        $"Unexpected actual body on authored alternate face {lane}");
            }

            if(!allOccupied) PickupOrderPrivacy(setup,d);
            using var gameplay=Scenario.TimedGameplay(d,$"pickup-{arm}-retry");
            Advance(d,1);
            Require(d.PortablePickupProbe(carrier,1).Body==blocker,"The nominal alternate unexpectedly cleared before the ordinary retry");
            var chosen=d.PortablePickupProbe(carrier,freeLane);
            var current=Actor(d,seat,carrier);
            if(allOccupied)
            {
                Require(chosen.Slot==0 && current.NodeId==node &&
                    (current.TargetX,current.TargetY)==faces[0] &&
                    Enumerable.Range(1,SlotCount-1).All(i=>d.PortablePickupProbe(carrier,i).Body!=0),
                    "A fully occupied retry changed the original real pickup claim");
                Console.WriteLine($"PASS authored pickup with no vacant face at {d.Tick}");
                return;
            }
            Require(chosen.Slot==freeLane && chosen.Body==0 && current.NodeId==node && (current.TargetX,current.TargetY)==faces[freeLane],
                "The genuine free face was not selected around current and reserved occupants");
            int remaining=OrderedTravelTicks(d,seat,carrier,faces[freeLane]);
            const string expected="The worker did not arrive and begin extraction at the real free substitute face";
            try
            {
                Until(d,checked(remaining+Math.Max(remaining/3,4*Rate)),()=>
                {
                    var worker=Actor(d,seat,carrier);
                    return At(worker,faces[freeLane]) && worker.NodeId==node && worker.State==Work.Gather && worker.WorkTicks>0;
                },expected);
            }
            catch(InvalidOperationException fault) when((string?)fault.Data["Expected"]==expected)
            {
                var worker=Actor(d,seat,carrier);
                var patrol=Actor(d,seat,blocker);
                string turns=string.Join(" ",d.OrderedNorth(carrier));
                fault.Data["Actual"]=$"Tick {d.Tick}, worker {carrier} at {(worker.X,worker.Y)}, " +
                    $"{worker.State} node {worker.NodeId} work {worker.WorkTicks}, target {(worker.TargetX,worker.TargetY)}, " +
                    $"route {turns}, Patrol {blocker} at {(patrol.X,patrol.Y)} toward {(patrol.TargetX,patrol.TargetY)}";
                throw;
            }
            Require(d.PortablePickupProbe(carrier,freeLane).Slot==freeLane,"The legal pickup oscillated after arrival");
            Console.WriteLine($"PASS authored alternate pickup opened actual extraction at {d.Tick}");
        }
    }
}
