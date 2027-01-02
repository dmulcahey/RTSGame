#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Crossing;
using static Crossing.RidgeLayout;
using static DrillScenarios;
using Box=System.ValueTuple<int,int,int,int>;
using Path=System.Collections.Generic.Stack<(int X,int Y)>;

namespace Crossing
{
    public sealed partial class RidgeWatch
    {
        // ShoreRain stages only the crews' approach. Inspect the resulting
        // real play with the same Watch clock and perspective code.
        internal static RidgeWatch InspectShoreRain(RecordedMatch archive) => new RidgeWatch(archive,inspection:true);
    }

    public sealed partial class RidgeMap
    {
        [ThreadStatic] internal static int PickupFailures,RepeatedPickups;
        partial void PickupMiss(bool reused)
        {
            if(reused) RepeatedPickups++;
            else PickupFailures++;
        }
    }

    public static partial class DuelChecks
    {
        private const string WatchFieldsSituation="shared-route-watch-fields";
        internal sealed record WatchFieldsInputs(int Tick,int Active,ulong Survey,int CourseX,int CourseY,int[] Workers);

        internal static (Duel Game,WatchFieldsInputs Inputs) AuthorWatchFields()
        {
            // Use the Watch opening and its legal mixed ranks. Stage a fitted
            // obstruction to exercise repeated demand on one frozen cut.
            const int seats=RidgeCapacity.PairedSeats;
            // Four such groups per seat supplied only 47 of the required 64 detours.
            const int active=seats*6*RidgeFormation.RegionalMinimum;
            var rules=CapacityRules(("capacity",RidgeWatchWorkload.RequiredCapacity(active,seats,null)));
            Require(RidgeMap.TryRollBoard(ScenarioRules.DefaultSeed,false,rules.CoverCount,null,out var map) &&
                map.SourceSeed is int accepted && map.SameSurvey(RidgeMap.Generate(accepted,false,rules.CoverCount)),
                "Watch field opening lost its generated survey");
            var roster=new RidgeRoster(MatchFixtures.People(seats,computers:true));
            var game=new Duel(new RidgeDeployment(roster,Scenario.Situation.Proposals(map),rules));
            game.OpenAudience();
            game.WatchTick();
            game.StageWatchRoster(active,crossfire:false);
            var (x,y,workers)=game.StageWatchFieldRank();
            return (game,new WatchFieldsInputs(game.Tick,active,game.CheckpointTerrain.SurveyStamp,x,y,workers));
        }

        internal static bool AtWatchFieldsCut(Duel game,WatchFieldsInputs inputs) =>
            game.Tick==inputs.Tick && game.CanWatch && game.StagedSource && game.SeatCount==RidgeCapacity.PairedSeats &&
            game.CheckpointTerrain.SurveyStamp==inputs.Survey && inputs.Active==game.View(0).Units.Count(u=>
                u.HasOwnerFacts && RidgeStats.Mobile(u.Kind))+game.View(1).Units.Count(u=>
                u.HasOwnerFacts && RidgeStats.Mobile(u.Kind)) && game.AtWatchFieldRank(inputs.CourseX,inputs.CourseY,inputs.Workers);

        internal static void WatchFields()
        {
            var (game,inputs)=Scenario.Situation.Load<WatchFieldsInputs>(WatchFieldsSituation,
                startGameplay:false,compareRecording:false);
            game.Recording?.Dispose();
            Scenario.Situation.CompareDirect(WatchFieldsSituation,inputs,game,"watch-requests-on-shared-cut",
                ()=>game.CheckWatchFields(inputs.CourseX,inputs.CourseY,inputs.Workers),validEndReport:true);
        }

        private const string MarchingFieldSituation="shared-route-marching-field";
        internal sealed record SharedMarchingFieldInputs(int Seed,ulong Survey,int Draw);

        internal static (Duel Game,SharedMarchingFieldInputs Inputs) AuthorSharedMarchingField()
        {
            const int seed=68231;
            var rules=CapacityRules(("capacity",RidgeCapacity.Mobile));
            Require(RidgeMap.TryRollBoard(seed,false,rules.CoverCount,null,out var board),
                "Missing playable survey for spread formation");
            var game=CapacityGame(rules,solo:false,survey:Scenario.Situation.Proposals(board));
            return (game,new SharedMarchingFieldInputs(seed,board.SurveyStamp,game.StartDraw));
        }

        internal static bool AtSharedMarchingFieldCut(Duel game,SharedMarchingFieldInputs inputs) =>
            game.Tick==0 && !game.Solo && !game.AllActiveSeatsReady && !game.StagedSource &&
            game.Config.Equals(CapacityRules(("capacity",RidgeCapacity.Mobile))) && game.SourceSeed==inputs.Seed &&
            game.CheckpointTerrain.SurveyStamp==inputs.Survey && game.StartDraw==inputs.Draw;

        internal static void JoinedMarch() => RunSharedMarchingField(nameof(JoinedMarch),d=>d.CheckJoinedMarch());

        internal static void GroundSweepRanks() => RunSharedMarchingField(nameof(GroundSweepRanks),d=>d.CheckGroundRanks());

        private static void RunSharedMarchingField(string mode,Func<Duel,int> check)
        {
            var (game,inputs)=Scenario.Situation.Load<SharedMarchingFieldInputs>(MarchingFieldSituation,
                startGameplay:false,compareRecording:false);
            // The probe owns a terminal ActorLease. Keep the validated
            // match alive for the comparison's before and after reports.
            game.Recording?.Dispose();
            Scenario.Situation.CompareDirect(MarchingFieldSituation,inputs,game,mode,() =>
            {
                return (BitConverter.GetBytes(check(ForkSharedRouteProbe(game))),0);
            },validEndReport:true);
        }

        internal static Duel ForkSharedRouteProbe(Duel game)
        {
            var probe=game.CaptureCheckpoint().Restore();
            probe.RestoreKnowledge(game.CaptureKnowledge());
            return probe;
        }

        // Staged reports isolate the group key. Production scale changes
        // rebuild the match. Never mutate the live scale to emulate an edit.
        internal static void MarchRevisions()
        {
            var survey=RidgeMap.Generate(68231,false);
            var basis=survey.Scale;
            var worker=basis.For(Side.FarShore,Hull.Worker);
            int wall=basis.Wall(Hull.Worker);
            var wide=basis.With(new RidgeScaleEdit(worker.Key,width:3*wall));
            Require(wide.Wall(Hull.Worker)>wall+1,"Edited profile did not widen the passage test");
            // A crossing pairs two surveyed landings. The tower needs its own
            // bearing and approach on dry ground, independently of the deck.
            var roomy=survey.WithScale(wide);
            int spacing=wide.Gap(Hull.Worker,Hull.Worker);
            (int Span,(int X,int Y) First,(int X,int Y) Second,(int X,int Y) Goal) CrossingLane()
            {
                var closed=roomy.WithPassages(default);
                foreach(int id in Enumerable.Range(0,roomy.PublicCount).Where(roomy.Open)
                    .OrderBy(i=>roomy.Spans[i].Length))
                {
                    var a=roomy.Approach(id,0);
                    var b=roomy.Approach(id,1);
                    var deck=(X:roomy.SpanX(id),Y:roomy.SpanY(id));
                    if(!RidgeConvoy.Fits(roomy,Hull.Worker,deck.X,deck.Y) ||
                        RidgeConvoy.Fits(closed,Hull.Worker,deck.X,deck.Y) ||
                        !RidgeConvoy.Fits(closed,Hull.Worker,b.X,b.Y)) continue;
                    int sx=a.X-spacing;
                    var start=(X:sx,Y:(int)Math.Round(roomy.SpanYAt(id,sx)));
                    bool Witness(RidgeMap map,(int X,int Y) p)
                    {
                        // The restored open case tests the writer's adjacent
                        // destination cache. A detour tests a planner-owned
                        // goal in a new batch instead of warming that cache.
                        var shut=map.WithPassages(default);
                        return RidgeConvoy.Fits(shut,Hull.Worker,p.X,p.Y) &&
                            RidgeConvoy.Clear(map,Hull.Worker,p.X,p.Y,b.X,b.Y) &&
                            Duel.CrossesDeck(map,id,p.X,p.Y,new[]{b}) &&
                            RidgeConvoy.PlanLeg(null,shut,Hull.Worker,p.X,p.Y,b.X,b.Y)
                                .Resolution==Battlefield.RouteResolution.Unreachable;
                    }
                    if(Witness(roomy,a) && Witness(roomy,start) && Witness(survey,a) && Witness(survey,start))
                        return (id,start,a,b);
                }
                throw new InvalidOperationException($"No surveyed worker crossing that closes on {survey.Code}");
            }
            var (span,firstAt,secondAt,goal)=CrossingLane();
            int towerOffset=wall+wide.Site(Hull.Tower).HalfX+1;
            bool TowerGround(int x,int y) =>
                roomy.Fits(new RidgeSite(0,0,Hull.Tower,x+towerOffset,y,scale:wide)) &&
                RidgeConvoy.Clear(roomy,Hull.Worker,x-2*spacing,y,x,y);
            var edge=SharedRouteChecks.CourseCenter(roomy,TowerGround);
            var endpoint=new RidgeConvoy.Endpoint();
            foreach(var (profile,checkSlide) in new[]{(basis,true),(wide,false),(basis,false)})
            {
                var game=CapacityGame(CapacityRules(("fog",1)),survey:survey.WithScale(profile));
                CapacityStart(game);
                int towerX=edge.X+wall+profile.Site(Hull.Tower).HalfX+1;
                Require(game.View(0).Layout.Fits(new RidgeSite(0,0,Hull.Tower,towerX,edge.Y,scale:profile)),
                    "Tower must have physical support before testing worker clearance");
                game.StageScaleActor(0,Hull.Tower,(towerX,edge.Y));
                int[] crossing={game.StageScaleActor(0,Hull.Worker,firstAt),game.StageScaleActor(0,Hull.Worker,secondAt)};
                int[] local={game.StageScaleActor(0,Hull.Worker,(edge.X-2*spacing,edge.Y)),
                    game.StageScaleActor(0,Hull.Worker,(edge.X-spacing,edge.Y))};
                var map=game.View(0).Layout;
                Require(endpoint.Fits(map,Hull.Worker,edge.X,edge.Y,out bool warm)==(profile==basis) && !warm &&
                    endpoint.Fits(map,Hull.Worker,edge.X,edge.Y,out warm)==(profile==basis) && warm,
                    $"Changed profile reused an endpoint or bypassed a warm answer at {edge} wall={profile.Wall(Hull.Worker)}");
                game.CheckMarchSurface(crossing,local,(map.SpanX(span),map.SpanY(span)),goal,edge,profile==basis);
                if(checkSlide) game.CheckBlockedMarchSlide(local[1],edge);
            }
        }

        private static void PlaceBridgeCrew(Duel game,int seat,int id,int x,int y)
        {
            Require(RidgeHomestead.CanPlaceCrew(game.View(seat),id,x,y),"Invalid bridge deployment");
            Scenario.Order(game,seat,new Directive(Maneuver.FoundHome,id,x,y,flags:OrderFlags.Exact));
        }

        // Exact placement belongs to the assigned homeland. Pick two
        // unobstructed parallel lanes from public ground and check commands
        // against the real founding report. A foreign dry site must fail.
        private static (int X,int Y) PatrolLanes(Duel game,int[] ids,int gap,int length)
        {
            var entry=game.View(0);
            var land=entry.Layout;
            var home=land.Pad(entry.HomePad);
            var far=land.Pad(game.View(1).HomePad);
            Require(RidgeConvoy.Fits(land,Hull.Patrol,far.X,far.Y) &&
                !land.InHomeland(entry.HomePad,far.X,far.Y) &&
                !RidgeHomestead.CanPlaceCrew(entry,ids[0],far.X,far.Y) &&
                !game.Apply(0,new Directive(Maneuver.FoundHome,ids[0],far.X,far.Y,flags:OrderFlags.Exact)),
                "Allowed a guard to deploy in the foreign homeland");
            for(int step=RidgeHomestead.Radius;step<=RidgeHomestead.Radius*3;step+=RidgeMap.ReliefPitch)
            foreach(int side in new[]{-1,1})
            for(int offset=-step;offset<=step;offset+=RidgeMap.ReliefPitch)
            {
                int x=home.X+offset,y=home.Y+side*step;
                bool Suitable(int id,int lane)=>RidgeConvoy.Clear(land,Hull.Patrol,x,lane,x+length,lane) &&
                    entry.Units.All(u=>!RidgeStats.Mobile(u.Kind) || ids.Contains(u.Id) ||
                        u.X<x-gap || u.X>x+length+gap || Math.Abs(u.Y-lane)>=land.Scale.Gap(Hull.Patrol,u.Kind)) &&
                    RidgeHomestead.CanPlaceCrew(entry,id,x,lane);
                if(!Suitable(ids[0],y-gap) || !Suitable(ids[1],y+gap)) continue;
                for(int i=0;i<ids.Length;i++)
                    Scenario.Order(game,0,new Directive(Maneuver.FoundHome,ids[i],x,y+(i==0?-gap:gap),flags:OrderFlags.Exact));
                return (x,y);
            }
            throw new InvalidOperationException($"Missing two lawful patrol lanes on {land.Code}");
        }

        // These drills start at the surveyed works. Author only the lead-in,
        // then order the real crew onto its station and observe each arrival.
        // Full homeland travel is a separate outcome of the carrying controls.
        private static void ApproachWorks(Duel game,params (int Seat,int Id,(int X,int Y) Goal)[] crew)
        {
            int budget=0;
            foreach(var (seat,id,goal) in crew)
            {
                var actor=Actor(game,seat,id);
                var map=game.View(seat).Layout;
                int step=map.Scale.Wall(actor.Kind);
                bool placed=false;
                foreach(var (dx,dy) in new[]{(-step,0),(step,0),(0,-step),(0,step)})
                {
                    var at=(X:goal.X+dx,Y:goal.Y+dy);
                    if(!game.PressureStand(id,at.X,at.Y) ||
                        !RidgeConvoy.Clear(map,actor.Kind,at.X,at.Y,goal.X,goal.Y)) continue;
                    game.StageReach(id,at);
                    placed=true;
                    break;
                }
                Require(placed,$"No legal final approach for {id} at {goal}");
                March(game,seat,id,goal);
                int leg=OrderedTravelTicks(game,seat,id,goal);
                budget=Math.Max(budget,leg+game.OrderedNorth(id).Length*Rate);
            }
            bool Arrived()
            {
                foreach(var (seat,id,goal) in crew)
                    if(game.PassageLocation(id)!=goal) return false;
                return true;
            }
            Until(game,budget,Arrived,"Crews at their surveyed approaches");
            foreach(var (seat,id,goal) in crew)
                Require(At(Actor(game,seat,id),goal),$"Unreported arrival for {id}");
        }

        // The desk emits individual exact commands. The server rechecks
        // the destination on its own report, without trusting the preview.
        private const string BridgeMarchSituation="shared-route-bridge-march";
        internal sealed record BridgeMarchInputs(int Tick,int First,int Second,int Victim,int Span,int Target,ulong Survey);

        internal static (Duel Game,BridgeMarchInputs Inputs) AuthorBridgeMarch()
        {
            const int seed=68231;
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(seed,false));
            var game=CapacityGame(CapacityRules(("fog",1)),solo:false,survey:survey);
            var entry=game.View(0);
            var ids=entry.Units.Where(c=>c.Seat==0 && c.Kind==Hull.Patrol).Take(2).Select(c=>c.Id).ToArray();
            var map=entry.Layout;
            int victim=Own(game,1,Hull.Worker).Id;
            int gap=map.Scale.Gap(Hull.Patrol,Hull.Patrol);
            int reach=game.Config.Reach(Hull.Patrol);
            // A straight deck alone does not imply two clear approaches and
            // an unobstructed pursuit on its far side. Use the first crossing
            // that actually supports the complete drill on this survey.
            (int Span,int Target) Pursuit()
            {
                int straight=0,approaches=0;
                foreach(int id in SurveyedTrip.StraightLanes(map,Hull.Patrol))
                {
                    straight++;
                    var from=map.Approach(id,0);
                    var to=map.Approach(id,1);
                    int goalX=to.X+gap;
                    if(!RidgeConvoy.Clear(map,Hull.Patrol,from.X,from.Y-gap,goalX,to.Y) ||
                        !RidgeConvoy.Clear(map,Hull.Patrol,from.X,from.Y+gap,goalX,to.Y)) continue;
                    approaches++;
                    for(int x=goalX+reach+gap;x>goalX+reach;x--)
                        if(RidgeConvoy.Clear(map,Hull.Worker,goalX,to.Y,x,to.Y) &&
                            map.FireLine(goalX,to.Y,x,to.Y)) return (id,x);
                }
                throw new InvalidOperationException($"No clear bridge pursuit on {map.Code}: " +
                    $"{straight} straight patrol crossings, {approaches} with both approaches");
            }
            var (span,target)=Pursuit();
            var west=map.Approach(span,0);
            var east=map.Approach(span,1);
            Require(ids.Length==2 && map.FreePlacement && map.Open(span),"Missing bridge or patrol pair");
            CapacityStart(game);
            ApproachWorks(game,(0,ids[0],(west.X,west.Y-gap)),(0,ids[1],(west.X,west.Y+gap)),
                (1,victim,(target,east.Y)));
            Scenario.Record(game,seed:seed,watch:true);
            return (game,new BridgeMarchInputs(game.Tick,ids[0],ids[1],victim,span,target,survey.SurveyStamp));
        }

        internal static bool AtBridgeMarchCut(Duel game,BridgeMarchInputs inputs)
        {
            var map=game.View(0).Layout;
            if(game.Tick!=inputs.Tick || !game.AllActiveSeatsReady || !game.CanWatch || !game.StagedSource ||
                game.SourceSeed!=68231 || game.CheckpointTerrain.SurveyStamp!=inputs.Survey ||
                (uint)inputs.Span>=(uint)map.PublicCount || !map.Open(inputs.Span) || inputs.First==inputs.Second)
                return false;
            var west=map.Approach(inputs.Span,0);
            var east=map.Approach(inputs.Span,1);
            int gap=map.Scale.Gap(Hull.Patrol,Hull.Patrol);
            return At(Actor(game,0,inputs.First),(west.X,west.Y-gap)) &&
                At(Actor(game,0,inputs.Second),(west.X,west.Y+gap)) &&
                At(Actor(game,1,inputs.Victim),(inputs.Target,east.Y));
        }

        internal static void BridgeMarch()
        {
            var (game,inputs)=Scenario.Situation.Load<BridgeMarchInputs>(BridgeMarchSituation);
            using var history=game.Recording!;
            var start=game.View(0);
            var map=start.Layout;
            int[] ids={inputs.First,inputs.Second};
            int span=inputs.Span,victim=inputs.Victim;
            var east=map.Approach(span,1);
            int goal=east.X+map.Scale.Gap(Hull.Patrol,Hull.Patrol);
            Require(game.AllActiveSeatsReady && start.ReportedContact(victim)==null &&
                !game.Apply(0,new Directive(Maneuver.Attack,ids[0],victim)),"Unseen bridge target accepted");

            var host=new DuelHost.Commands();
            var pending=ids.Select(id=>start.ReportedContact(id)!).OrderBy(u=>u.Id).ToList();
            bool Send(Directive order)
            {
                var exact=new Directive(order.Action,order.Unit,order.X,order.Y,flags:OrderFlags.Exact);
                using var frame=new System.IO.MemoryStream();
                using var writer=new System.IO.BinaryWriter(frame);
                DuelTransport.WriteCommand(writer,ArmyEpoch,host.Received+1,exact);
                frame.Position=0;
                using var reader=new System.IO.BinaryReader(frame);
                var message=DuelTransport.ReadCommand(reader);
                return message.Epoch==ArmyEpoch && message.Next==null &&
                    host.Decide(game,0,message.Sequence,message.Order,out bool changed,out var decision) &&
                    changed && decision.Stage==RidgeOrderStage.Accepted;
            }
            var prior=game.PreparedMarchWork;
            Require(RidgeFormation.WriteExact(start.Layout,pending,goal,east.Y,false,Send)==ids.Length,
                "Host lost an exact bridge command");
            var work=game.PreparedMarchWork;
            Require(work.EndpointTests-prior.EndpointTests==1 && work.EndpointHits-prior.EndpointHits==ids.Length-1 &&
                ids.All(id=>game.DeliveredTurns(id).SequenceEqual(new[]{(goal,east.Y)})),
                "Compatible bridge orders repeated endpoint clearance or changed the straight crossing");
            game.CheckBridgeStep(ids);
            Require(ids.All(id=>Actor(game,0,id).X>start.ReportedContact(id)!.X),"Shared crossing never moved");

            // Give the patrols distinct arrival points before they
            // converge. Use the production formation and host decision path.
            var moving=game.View(0);
            var formation=RidgeFormation.Prepare(moving,ids.Select(id=>moving.ReportedContact(id)!).ToArray(),
                goal,east.Y,RidgeFormation.DefaultPitch);
            var slots=formation.Assigned.Select(slot=>new Directive(Maneuver.March,slot.Id,slot.X,slot.Y)).ToArray();
            Require(slots.Length==ids.Length && slots.All(order=>
                host.Decide(game,0,host.Received+1,order,out bool changed,out _) && changed),
                "Bridge formation lost a member");
            var publish=game.LivePublisher();
            var held=publish(0);
            var initial=held.View(0);
            var packet=SeatPacket(initial);
            var delayed=SeatPacket(game.WatchReport(1));
            Require(initial.ReportedContact(victim)==null && slots.All(o=>o.X>east.X &&
                initial.ReportedContact(o.Unit) is {HasOwnerFacts:true} u && (u.TargetX,u.TargetY)==(o.X,o.Y)),
                "Hidden target disclosed or assigned bridge slot lost");
            int budget=slots.Max(o=>TravelTicks(game,0,o.Unit,(o.X,o.Y)))+Rate;
            Until(game,budget,()=>ids.All(id=>{var u=Actor(game,0,id);return map.OnFailedSection(span,u.X,u.Y);}),
                "Both patrols on the same bridge");
            Until(game,budget,()=>slots.All(o=>At(Actor(game,0,o.Unit),(o.X,o.Y))),"Both patrols on the far bank");
            Require(game.View(0).ReportedContact(victim) is {HasOwnerFacts:false},"Missing lawful bridge contact");
            foreach(var id in ids) Order(game,0,Maneuver.Attack,id,victim);
            game.CheckBridgeStep(ids);
            Require(slots.All(o=>Actor(game,0,o.Unit) is {State:Work.Attack} u && u.AttackId==victim && u.X>o.X),
                "Pursuit did not rebook and move both patrols");
            bool BothHit(DuelView view)=>ids.All(id=>view.Events.Any(launch=>
                launch.Phase==RidgeEventPhase.Launch && launch.Source==id &&
                view.Events.Any(hit=>hit.Phase==RidgeEventPhase.Impact && hit.LaunchSerial==launch.Serial &&
                    hit.Tick>launch.Tick && hit.Target==victim && hit.Damage>0)));
            Until(game,budget,()=>BothHit(game.View(0)),"Damaging fire from each crossing patrol");

            var fresh=publish(0);
            var report=fresh.View(0);
            Require(fresh.Number==held.Number+1 && held.Materialized==1 && held.View(0)==initial &&
                SeatPacket(initial).SequenceEqual(packet) && SeatPacket(held.View(1)).SequenceEqual(delayed) &&
                SeatPacket(report).SequenceEqual(SeatPacket(game.WatchReport(0))) &&
                BothHit(report),
                "Fresh fire missing or held bridge knowledge changed");
            var replay=CapacityReplay(history,game);
            for(int seat=0;seat<game.SeatCount;seat++)
                Require(SeatPacket(fresh.View(seat)).SequenceEqual(SeatPacket(replay.WatchReport(seat))),
                    $"Bridge replay changed private seat {seat}");
            Console.WriteLine($"PASS bridge patrols={ids.Length} endpointTests={work.EndpointTests-prior.EndpointTests} hits={work.EndpointHits-prior.EndpointHits} fireTick={game.Tick}");
        }

        // A speed edit must change motion on an existing path without
        // replacing its geometry or another role's terms. Two straight
        // lanes make one second of displacement an independent mm/s oracle.
        private const string MovementProfilesSituation="shared-route-movement-profiles";
        internal const int MovementProfilesPrefixInputs=7;
        internal sealed record MovementProfilesInputs(int Tick,int[] Actors,int[] Lanes,int StartX,int EndX,ulong Survey);

        internal static (Duel Game,MovementProfilesInputs Inputs) AuthorMovementProfiles()
        {
            const int seed=ScenarioRules.DefaultSeed;
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(seed,false));
            var game=CapacityGame(CapacityRules(("fog",1)),solo:true,survey:survey);
            Scenario.Record(game,Rate,Rate,seed:seed);
            var entry=game.View(0);
            var ids=entry.Units.Where(c=>c.Seat==0 && c.Kind==Hull.Patrol).Take(2).Select(c=>c.Id).ToArray();
            int gap=game.Scale.Gap(Hull.Patrol,Hull.Patrol);
            Require(ids.Length==2 && entry.Layout.FreePlacement,"Missing deployable patrols");
            int length=4*entry.Config.Speed(Hull.Patrol,entry.Own)+gap;
            var west=PatrolLanes(game,ids,gap,length);
            int[] lanes={west.Y-gap,west.Y+gap};
            CapacityStart(game);
            for(int i=0;i<ids.Length;i++) March(game,0,ids[i],(west.X+length,lanes[i]));
            return (game,new MovementProfilesInputs(game.Tick,ids,lanes,west.X,west.X+length,survey.SurveyStamp));
        }

        internal static bool AtMovementProfilesCut(Duel game,MovementProfilesInputs inputs) =>
            game.Tick==inputs.Tick && game.Solo && game.AllActiveSeatsReady && !game.StagedSource &&
            game.CheckpointTerrain.SurveyStamp==inputs.Survey && inputs.Actors.Length==2 && inputs.Lanes.Length==2 &&
            inputs.StartX<inputs.EndX && inputs.Actors[0]!=inputs.Actors[1] && inputs.Lanes[0]!=inputs.Lanes[1] &&
            Enumerable.Range(0,2).All(i=>game.View(0).ReportedContact(inputs.Actors[i]) is
                {HasOwnerFacts:true,Kind:Hull.Patrol,State:Work.Move} row &&
                (row.X,row.Y,row.TargetX,row.TargetY)==(inputs.StartX,inputs.Lanes[i],inputs.EndX,inputs.Lanes[i]));

        internal static void VerifyMovementProfilesPrefix(Duel game,RecordedMatch cut)
        {
            var moves=cut.Inputs.Skip(5).ToArray();
            Require(!cut.Staged && cut.StartTick==0 && cut.EndTick==game.Tick &&
                cut.InputCount==MovementProfilesPrefixInputs && cut.SnapshotEvery==Rate && cut.FingerprintEvery==Rate &&
                cut.Input(0) is {Accepted:false,Seat:0,Order:{Action:Maneuver.FoundHome}} &&
                Enumerable.Range(1,2).All(i=>cut.Input(i) is {Accepted:true,Seat:0,Order:{Action:Maneuver.FoundHome}}) &&
                Enumerable.Range(3,2).All(i=>cut.Input(i).Seat==i-3 && cut.Input(i) is {Accepted:true,Order:{Action:Maneuver.Commit}}) &&
                moves.All(x=>x is {Accepted:true,Seat:0,Order:{Action:Maneuver.March}}) &&
                moves.Select(x=>x.Order.Unit).SequenceEqual(Enumerable.Range(1,2).Select(i=>cut.Input(i).Order.Unit)),
                "Movement prefix lost the denied foreign lot, legal founding, Ready or ordered straight motion");
        }

        internal static void MovementProfiles()
        {
            var (game,inputs)=Scenario.Situation.Load<MovementProfilesInputs>(MovementProfilesSituation);
            using var record=game.Recording!;
            var ids=inputs.Actors;
            var lanes=inputs.Lanes;
            var entry=game.View(0);
            int field=GridField("Patrol.speedMm");
            var setting=RidgeConfig.Setting(field);
            var initial=game.Config;
            int basis=initial[field],edited=setting.Min+2*setting.Step;
            Require(initial.SpeedPercent==100 && basis>edited,"Need distinct unscaled patrol speeds");
            var original=initial.Profile(Hull.Patrol);
            var others=entry.Units.Where(c=>c.Seat==0 && c.Kind!=Hull.Patrol).Select(c=>c.Kind)
                .Distinct().ToDictionary(kind=>kind,initial.Profile);
            var sensor=RidgeAdvance.Observe(initial,game.Tick,entry.Own,Hull.Patrol,0,false,false);
            var publish=game.NetworkPublisher();
            var held=publish(game.Participants.All).View(0);
            var packet=SeatPacket(held);
            var clearance=held.Layout.ConvoyWalls(Hull.Patrol);
            bool Reused(DuelView report)=>others.Count>0 &&
                others.All(pair=>ReferenceEquals(pair.Value,report.Config.Profile(pair.Key))) &&
                ReferenceEquals(sensor,report.Config.BoundSensor(sensor.Key)) &&
                ReferenceEquals(clearance,report.Layout.ConvoyWalls(Hull.Patrol));
            void Walk(int first,int second)
            {
                var start=ids.Select(id=>Actor(game,0,id).X).ToArray();
                Advance(game,Rate);
                for(int i=0;i<ids.Length;i++)
                {
                    var unit=Actor(game,0,ids[i]);
                    int expected=i==0 ? first : second;
                    Require(unit.X-start[i]==expected && unit.Y==lanes[i] && unit.Speed==expected,
                        $"Patrol {unit.Id} moved {unit.X-start[i]} mm in one second, expected {expected}");
                }
            }
            ChangeActor(game,ids[0],setting.Key,setting.Min);
            FutureTerm(game,setting.Key,setting.Min+setting.Step);
            Require(ReferenceEquals(game.Config,initial),"Scoped movement edit replaced live rules");
            Walk(setting.Min,basis);

            Order(game,0,Maneuver.Pause,1);
            int tick=game.Tick;
            Adjust(game,field,edited);
            var changed=game.Config.Profile(Hull.Patrol);
            var view=publish(game.Participants.All).View(0);
            bool Matches(RidgeConfig.RoleTerms row)=>row.Speed(view.Own)==edited;
            Require(Matches(changed) && !Matches(original) && Reused(view) && view.FutureStats[field]==edited &&
                ids.All(id=>view.ReportedContact(id)!.Speed==edited) && SeatPacket(held).SequenceEqual(packet),
                "Stale patrol terms, altered held report or unrelated profile invalidation");
            int applied=record.InputCount;
            var paused=game.SaveState();
            Require(!game.Apply(0,new Directive(Maneuver.Tune,field,basis,game.ConfigRevision-1)) &&
                !game.Apply(0,new Directive(Maneuver.Tune,field,setting.Max+setting.Step,game.ConfigRevision)) &&
                game.SaveState().SequenceEqual(paused),"Invalid speed edit changed the paused match");
            Adjust(game,field,basis);
            Require(game.Tick==tick && game.Config.Equals(initial) && !Matches(game.Config.Profile(Hull.Patrol)) &&
                Matches(changed) && Reused(game.View(0)) &&
                ids.All(id=>Actor(game,0,id).Speed==basis),"Same-tick reversal left stale patrol terms");
            Order(game,0,Maneuver.Pause,0);
            Walk(basis,basis);
            Adjust(game,field,edited);
            Walk(edited,edited);
            Adjust(game,field,basis);
            Walk(basis,basis);

            var history=RecordedMatch.Read(record.Capture().Encode());
            history.Verify();
            var cursor=history.Open(tick,applied);
            Require(!history.Staged && cursor.RestoredTick>history.StartTick && cursor.Tick==tick &&
                cursor.Applied==applied && cursor.Game.SaveState().SequenceEqual(paused) &&
                SeatPacket(cursor.Game.View(0)).SequenceEqual(SeatPacket(view)),"Paused speed edit lost on replay");
            cursor.Advance(game.Tick,history.InputCount);
            Require(cursor.Game.SaveState().SequenceEqual(game.SaveState()),"Restored movement diverged");
            // The solo bot has a private observation but no human network connection.
            for(int seat=0;seat<game.SeatCount;seat++)
                Require(ObservationBytes(cursor.Game.View(seat)).SequenceEqual(ObservationBytes(game.View(seat))),
                    $"Movement replay changed seat {seat}");
            Console.WriteLine($"PASS patrol speed personal={setting.Min} live={edited} restored={basis} mm/s, paused replay at {tick}/{applied}");
        }

        // The marine chart stops at the river mouth. Keep both witnesses on
        // their legal surfaces in one played match, including the build and launch.
        private const string ShoreRainSituation="shared-route-shore-rain";
        internal sealed record ShoreRainInputs(int Seed,int Tick,int Worker,int Witness,int Guard,int Span,int PierX,int PierY,
            int Heading,(int X,int Y) Bank,(int X,int Y) Near,(int X,int Y) Far,int Rain,ulong Survey);

        internal static (Duel Game,ShoreRainInputs Inputs) AuthorShoreRain()
        {
            foreach(var (seed,compact) in new[]{(905595137,false),(68231,false),(615,true)})
                if(TryShoreRain(seed,compact) is { } result) return result;
            throw new InvalidOperationException("No surveyed shore supports the rain patrol, dock and visible firing approach.");
        }

        private static (Duel Game,ShoreRainInputs Inputs)? TryShoreRain(int seed,bool compact)
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(seed,compact));
            int cost=RidgeConfig.Standard.Price(Hull.Dock)+RidgeConfig.Standard.Price(Hull.Cutter);
            var config=CapacityRules(("fog",1),("weatherTicks",40*Rate),("startAlloy",cost));
            var game=CapacityGame(config,solo:false,survey:survey);
            var owning=game.View(0);
            var rival=game.View(1);
            var map=owning.Layout;
            var shore=map.Coast;
            int worker=Own(game,0,Hull.Worker).Id,witness=Own(game,1,Hull.Worker).Id;
            int guard=Own(game,0,Hull.Patrol).Id,gap=map.Scale.Gap(Hull.Patrol,Hull.Patrol);
            var straight=SurveyedTrip.StraightLanes(map,Hull.Patrol).Take(1).ToArray();
            if(straight.Length==0) return null;
            int span=straight[0];
            var west=map.Approach(span,0);
            // Keep the crew, witness and cutter approach on the same surveyed
            // normal. Leave a turning disc between the hull and dock fingers.
            (ShoreSite,(int X,int Y),(int X,int Y),(int X,int Y))? Launch()
            {
                var home=map.Pad(owning.HomePad);
                var beaches=shore.Beaches(home.X,home.Y,dock:true);
                foreach(var p in beaches)
                {
                    var dock=RidgeSiting.Site(map,0,0,Hull.Dock,p.X,p.Y,p.Heading);
                    if(!RidgeConvoy.Fits(map,Hull.Worker,p.Service.X,p.Service.Y) || !map.Fits(dock) ||
                        !RidgeFleet.CanLaunch(map,p,0) || !game.PressureStand(worker,p.Service.X,p.Service.Y)) continue;
                    foreach(int side in new[]{-1,1})
                    {
                        int flank=side*(p.Pier.DockHalf+map.Marine.HullRadius+gap);
                        var b=p.At(p.Pier.ExitDistance,flank);
                        if(!shore.Clear(p.Exit.X,p.Exit.Y,b.X,b.Y)) continue;
                        foreach(int forward in new[]{p.Pier.BerthDistance,map.Marine.StandOff+gap,map.Marine.StandOff+gap/2})
                        {
                            var a=p.At(forward,flank);
                            if(!shore.Clear(a.X,a.Y,b.X,b.Y)) continue;
                            // Use a real dry stand within reciprocal rain
                            // sight. A clear ray alone can be out of range.
                            foreach(int inland in new[]{gap,gap/2,map.Scale.Wall(Hull.Worker)+1,p.Pier.ServiceDistance})
                            foreach(int lateral in new[]{side*(p.Pier.DockHalf+2*gap),flank})
                            {
                                var watch=p.At(-inland,lateral);
                                if(!ShoreRainRange(rival,map,Hull.Worker,watch,a) || ShoreRainRange(rival,map,Hull.Worker,watch,b) ||
                                    !ShoreRainRange(owning,map,Hull.Cutter,a,watch) ||
                                    !RidgeConvoy.Fits(map,Hull.Worker,watch.X,watch.Y) ||
                                    !game.PressureStand(witness,watch.X,watch.Y) || !map.FireLine(a.X,a.Y,watch.X,watch.Y) ||
                                    dock.IntersectsPath(a.X,a.Y,watch.X,watch.Y,0,0,true)) continue;
                                return (p,watch,a,b);
                            }
                        }
                    }
                }
                Console.WriteLine($"Shore rain author rejected {map.Code}: {beaches.Count} sampled docks, no complete lane");
                return null;
            }
            if(Launch() is not { } candidate) return null;
            var (pier,bank,near,far)=candidate;
            CapacityStart(game);
            // The cutter must fire the first shot and leave a living witness.
            Order(game,0,Maneuver.Stance,guard,(int)FirePolicy.Hold);
            ApproachWorks(game,(0,worker,pier.Service),(1,witness,bank),(0,guard,west));
            int cycle=config.WeatherTicks*RidgeTactics.Phases;
            Advance(game,(cycle-game.Tick%cycle)%cycle);
            int rain=game.Tick+config.WeatherTicks;
            Scenario.Record(game,seed:seed,watch:true);
            return (game,new ShoreRainInputs(seed,game.Tick,worker,witness,guard,span,pier.X,pier.Y,pier.Heading,
                bank,near,far,rain,survey.SurveyStamp));
        }

        private static ShoreSite ShoreRainPier(DuelView view,ShoreRainInputs inputs)
        {
            var map=view.Layout;
            var home=map.Pad(view.HomePad);
            return map.Coast.Beaches(home.X,home.Y,dock:true).First(p=>
                (p.X,p.Y,p.Heading)==(inputs.PierX,inputs.PierY,inputs.Heading));
        }

        private static bool ShoreRainRange(DuelView owner,RidgeMap map,Hull hull,(int X,int Y) from,(int X,int Y) to)
        {
            var rules=owner.Config;
            int sight=RidgeAdvance.Observe(rules,rules.WeatherTicks,owner.Own,hull,owner.Fit,owner.NetworkActive).Radius;
            int reach=RidgeTactics.Elevated(rules,map,from.X,from.Y,to.X,to.Y,sight);
            long x=(long)from.X-to.X,y=(long)from.Y-to.Y;
            return x*x+y*y<=(long)reach*reach;
        }

        internal static bool AtShoreRainCut(Duel game,ShoreRainInputs inputs)
        {
            var owner=game.View(0);
            var map=owner.Layout;
            if(game.Tick!=inputs.Tick || !game.AllActiveSeatsReady || !game.CanWatch || !game.StagedSource ||
                game.SourceSeed!=inputs.Seed || game.CheckpointTerrain.SurveyStamp!=inputs.Survey ||
                inputs.Rain-game.Tick!=game.Config.WeatherTicks || RidgeTactics.Phase(game.Config,game.Tick)!=0 ||
                (uint)inputs.Span>=(uint)map.PublicCount || !map.Open(inputs.Span)) return false;
            var pier=ShoreRainPier(owner,inputs);
            var rival=game.View(1);
            return At(Actor(game,0,inputs.Worker),pier.Service) && At(Actor(game,1,inputs.Witness),inputs.Bank) &&
                At(Actor(game,0,inputs.Guard),map.Approach(inputs.Span,0)) &&
                map.Coast.Clear(inputs.Near.X,inputs.Near.Y,inputs.Far.X,inputs.Far.Y) &&
                ShoreRainRange(rival,map,Hull.Worker,inputs.Bank,inputs.Near) &&
                !ShoreRainRange(rival,map,Hull.Worker,inputs.Bank,inputs.Far) &&
                ShoreRainRange(owner,map,Hull.Cutter,inputs.Near,inputs.Bank);
        }

        internal static void ShoreRain()
        {
            var (game,inputs)=Scenario.Situation.Load<ShoreRainInputs>(ShoreRainSituation);
            using var history=game.Recording!;
            var owner=game.View(0);
            var config=game.Config;
            var map=owner.Layout;
            var pier=ShoreRainPier(owner,inputs);
            int worker=inputs.Worker,witness=inputs.Witness,guard=inputs.Guard,span=inputs.Span,rain=inputs.Rain;
            var near=inputs.Near;
            var far=inputs.Far;
            var west=map.Approach(span,0);
            var east=map.Approach(span,1);
            Scenario.Order(game,0,new Directive(Maneuver.PlaceDock,worker,pier.X,pier.Y,pier.Heading));
            Until(game,config.Duration(Hull.Dock)+Rate,()=>game.View(0).Units.Any(c=>c.Kind==Hull.Dock && c.BuildTicks==0),
                "Completed Custodian dock");
            var dock=Own(game,0,Hull.Dock);
            Order(game,0,Maneuver.Train,dock.Id,(int)Hull.Cutter);
            Advance(game,config.Duration(Hull.Cutter)+config.DeployTicks);
            var boat=Own(game,0,Hull.Cutter);
            int id=boat.Id,launch=game.Tick;
            var water=game.View(0).Layout;
            Require(At(boat,pier.Berth) && game.View(0).Stock==0 && map.Open(span) &&
                RidgeFleet.Navigable(water,near.X,near.Y,0) && !RidgeFleet.Navigable(water,map.SpanX(span),map.SpanY(span),0),
                "Invalid launch, shore or river control");
            Order(game,0,Maneuver.Stance,id,(int)FirePolicy.Hold);

            // Preserve the original Cutter departure lead. A longer real
            // bridge can require its Patrol to leave before the Cutter.
            // Choose the first attainable day-to-rain boundary without
            // changing weather, movement speed, the deck, or either route.
            int seaLead=rain-launch;
            int approach=checked((map.SpanX(span)-west.X)*Rate)/Actor(game,0,guard).Speed;
            Require(seaLead>Rate/2 && approach>=Rate/2,"Shore controls need time to depart before the daylight sample");
            if(rain-approach<=launch)
            {
                int cycle=checked(config.WeatherTicks*RidgeTactics.Phases);
                int cycles=(launch-(rain-approach))/cycle+1;
                Console.WriteLine($"Shore rain rejected boundary {rain}: launch={launch}, Patrol lead={approach}");
                rain=checked(rain+cycles*cycle);
            }
            int seaStart=rain-seaLead,guardStart=rain-approach;
            void DepartCutter()
            {
                Advance(game,seaStart-game.Tick);
                March(game,0,id,near);
                Require(!game.Apply(0,new Directive(Maneuver.March,id,map.SpanX(span),map.SpanY(span))) &&
                    !game.Apply(1,new Directive(Maneuver.March,id,far.X,far.Y)),
                    "Cutter accepted an underpass or a rival order");
            }
            void DepartPatrol()
            {
                Advance(game,guardStart-game.Tick);
                March(game,0,guard,(east.X,east.Y));
            }
            if(seaStart<=guardStart) { DepartCutter(); DepartPatrol(); }
            else { DepartPatrol(); DepartCutter(); }
            Advance(game,rain-Rate/2-game.Tick);
            var sun=Actor(game,0,id);
            var entering=Actor(game,0,guard);
            Require(RidgeTactics.Phase(config,game.Tick)==0 && map.OnFailedSection(span,entering.X,entering.Y) &&
                entering.X<map.SpanX(span) && !At(sun,pier.Berth),"Missing daylight crossing or departure");
            Advance(game,Rate);
            var wet=Actor(game,0,id);
            var leaving=Actor(game,0,guard);
            Require(RidgeTactics.Phase(config,game.Tick)==1 && map.OnFailedSection(span,leaving.X,leaving.Y) &&
                leaving.X>map.SpanX(span) && (wet.X,wet.Y)!=(sun.X,sun.Y),"Missing motion into rain");
            int rainRemaining=checked(rain+config.WeatherTicks-game.Tick-1);
            Until(game,rainRemaining,()=>At(Actor(game,0,id),near) && At(Actor(game,0,guard),(east.X,east.Y)),
                "Cutter alongside dock and Patrol across during rain");
            Require(game.View(0).ReportedContact(witness)!=null,"Shore target stayed hidden after both arrivals");
            var beforeShot=Actor(game,1,witness);
            Require(game.View(1).ReportedContact(id) is {HasOwnerFacts:false} &&
                beforeShot.Health>config.Damage(Hull.Cutter),"Absent or wounded shore witness before volley");
            Order(game,0,Maneuver.Attack,id,witness);
            game.Step();
            int fire=game.Tick;
            var shot=game.View(0).Events.Single(e=>e.Source==id && e.Target==witness);
            Require(shot.Tick==fire && shot.Damage>0 && RidgeTactics.Phase(config,fire)==1 &&
                Actor(game,1,witness).Health==beforeShot.Health-shot.Damage &&
                game.View(1).ReportedContact(id) is {HasOwnerFacts:false},
                "Rain volley failed or removed the shore witness");
            March(game,0,id,far);
            Until(game,config.WeatherTicks,()=>game.View(1).ReportedContact(id)==null,"Cutter left rival sight");
            int lost=game.Tick;
            Until(game,config.WeatherTicks,()=>At(Actor(game,0,id),far),"Cutter offshore");
            int offshore=game.Tick;
            Require(fire<lost && lost<offshore && game.View(1).ReportedContact(id)==null,
                $"Invalid cutter sight interval on {map.Code}: fire={fire} lost={lost} offshore={offshore}");
            March(game,0,id,near);
            Until(game,config.WeatherTicks,()=>game.View(1).ReportedContact(id)!=null,"Rival reacquired cutter");
            int seen=game.Tick;
            Until(game,config.WeatherTicks,()=>At(Actor(game,0,id),near),"Cutter returned alongside");
            using var verification=Scenario.TimingVerification();
            var archive=history.Capture();
            Require(archive.Staged,"ShoreRain lost its staged approach origin");
            RejectRecording(()=>new RidgeWatch(archive),"a staged ShoreRain recording in player Watch");
            var watch=RidgeWatch.InspectShoreRain(archive);
            Require(watch.Playback && !watch.CanPractice,"Staged ShoreRain inspection granted practice");
            watch.Seek(fire-1);
            var first=watch.Display(1).ReportedContact(id)!;
            watch.SingleStep();
            var volley=watch.Display(1);
            Require(first is {HasOwnerFacts:false} && volley.Events.Any(e=>e.Source==id && e.Target==witness &&
                e.Tick==fire && e.Serial>volley.EffectsThrough),"Missing authorized shot after playback");
            watch.Seek(lost-1);
            Require(watch.Display(1).ReportedContact(id) is {HasOwnerFacts:false},"Cutter vanished early");
            watch.SingleStep();
            Require(watch.Display(1).ReportedContact(id)==null,"Stale cutter after sight loss");
            watch.Seek(offshore);
            var hidden=watch.Display(1);
            Require(hidden.ReportedContact(id)==null && watch.Display(0).ReportedContact(id) is {HasOwnerFacts:true} own &&
                At(own,far) && watch.Display(1).ReportedContact(id)==null,"Viewer change leaked a hidden cutter");
            watch.Seek(seen-1);
            Require(offshore<seen && seen<game.Tick && watch.Display(1).ReportedContact(id)==null,
                "Cutter returned too soon");
            watch.SingleStep();
            Require(watch.Display(1).ReportedContact(id) is {HasOwnerFacts:false} returned &&
                !returned.SameSighting(first),"Rival retained the prior sighting");
            watch.PlaybackPaused=false;
            watch.Advance(long.MaxValue);
            var last=watch.Display(1);
            Require(watch.Finished && last.ReportedContact(id) is {HasOwnerFacts:false} again && At(again,near) &&
                !again.SameSighting(first) && hidden.ReportedContact(id)==null &&
                SeatPacket(watch.Observe(1)).SequenceEqual(SeatPacket(game.View(1))),"Stale or divergent shore replay");
            Console.WriteLine($"PASS shore guard={guard} dock={dock.Id} cutter={id} witness={witness} launch={launch} "+
                $"rain={rain} fire={fire} lost={lost} offshore={offshore} seen={seen} return={game.Tick} "+
                $"sun={sun.X},{sun.Y} wet={wet.X},{wet.Y}");
        }

        // A seek to the final checkpoint can match every byte without running
        // a single route. Advance from before the plan and count installed paths.
        private const string ScoutMarchSituation="shared-route-recorded-scout-march";
        internal sealed record RecordedScoutMarchInputs(int Tick,int Home,int Goals,int Scouts,int Stock,ulong Survey);

        internal static (Duel Game,RecordedScoutMarchInputs Inputs) AuthorRecordedScoutMarch()
        {
            var map=Scenario.Situation.Proposals(RidgeMap.Generate(ScenarioRules.DefaultSeed,false));
            int Minimum(string key)=>RidgeConfig.Setting(GridField(key)).Min;
            var game=CapacityGame(CapacityRules(("fog",1),("Scout.ticks",Minimum("Scout.ticks")),
                ("Scout.alloy",Minimum("Scout.alloy")),
                ("startAlloy",RidgeConfig.Setting(GridField("startAlloy")).Max)),survey:map);
            var log=Scenario.Record(game,watch:true);
            CapacityStart(game);
            int home=Own(game,0,Hull.Base).Id;
            // Scouts reserve different sites until the first sweep is full.
            // Field a second sweep so shared destinations are actually used.
            var viewer=game.View(0);
            // Budget a sweep of public districts and dry prospects, including
            // coincident indications. A fixed lot is skipped only for our own building.
            int goals=ScoutMarchGoals(viewer);
            int scouts=2*goals;
            int prefix=log.InputCount;
            for(int i=0;i<scouts;i++)
            {
                Order(game,0,Maneuver.Train,home,(int)Hull.Scout);
                Advance(game,game.Config.Duration(Hull.Scout));
            }
            Until(game,game.Config.ThinkTicks,()=>game.Config.PlanDue(game.Tick),"Scout plan due");
            var paid=Enumerable.Range(prefix,log.InputCount-prefix).Select(log.Input)
                .Where(i=>i.Order.Action==Maneuver.Train).ToArray();
            Require(scouts>0 && paid.Length==scouts && paid.All(i=>i.Seat==0 && i.Accepted &&
                i.Origin==InputOrigin.Player && i.Order.Unit==home && i.Order.X==(int)Hull.Scout),
                "Scout prefix did not actually pay for both sweeps");
            return (game,new RecordedScoutMarchInputs(game.Tick,home,goals,scouts,game.View(0).Stock,map.SurveyStamp));
        }

        private static int ScoutMarchGoals(DuelView viewer)
        {
            var layout=viewer.Layout;
            return layout.FreePlacement
                ? layout.Homelands.Length+Enumerable.Range(0,layout.DrySites).Count(i=>viewer.TryProspect(i,out _))
                : Enumerable.Range(0,layout.ActivePads).Count(i=>!viewer.Units.Any(c=>
                    c.Seat==viewer.Seat && c.Pad==i && !RidgeStats.Mobile(c.Kind)));
        }

        internal static bool AtRecordedScoutMarchCut(Duel game,RecordedScoutMarchInputs inputs) =>
            game.Tick==inputs.Tick && game.Solo && game.AllActiveSeatsReady && game.CanWatch && !game.StagedSource &&
            game.Config.PlanDue(game.Tick) && game.SourceSeed==ScenarioRules.DefaultSeed &&
            game.CheckpointTerrain.SurveyStamp==inputs.Survey && inputs.Goals>0 && inputs.Scouts==2*inputs.Goals &&
            game.View(0).Stock==inputs.Stock && Own(game,0,Hull.Base).Id==inputs.Home;

        internal static void RecordedScoutMarch()
        {
            var (game,inputs)=Scenario.Situation.Load<RecordedScoutMarchInputs>(ScoutMarchSituation,startGameplay:false);
            using var log=game.Recording!;
            var layout=game.View(0).Layout;
            var (home,goals,scouts)=(inputs.Home,inputs.Goals,inputs.Scouts);
            int tick=game.Tick,start=log.InputCount;
            var denied=new Directive(Maneuver.Train,home,(int)Hull.Base);
            using(Scenario.TimedGameplay(game,"scout-first-plan"))
            {
                Require(!game.Apply(0,denied),"Invalid player order accepted before scout plan");
                game.Think(0);
                game.Step();
            }
            using(Scenario.TimingVerification())
            {
                var history=RecordedMatch.Read(log.Capture().Encode());
                var live=game.PreparedMarchWork;
                var marches=history.Inputs.Skip(start).Where(i=>i.Order.Action==Maneuver.March).ToArray();
                Require(!history.Staged && history.Input(start).Origin==InputOrigin.Player &&
                    history.Input(start+1).Tick==tick && history.Input(start+1).Origin==InputOrigin.Controller &&
                    history.Input(history.InputCount-1).Origin==InputOrigin.Decision &&
                    live.Prepared>=2 && live.Used>=2,
                    $"Live scout plan at {tick} staged={history.Staged} free={layout.FreePlacement} " +
                    $"goals={goals} scouts={scouts} attempts={history.InputCount-start} " +
                    $"marches={marches.Length} destinations={marches.Select(i=>(i.Order.X,i.Order.Y)).Distinct().Count()} " +
                    $"hints={live.Hints} groups={live.Groups} prepared={live.Prepared} used={live.Used} " +
                    $"origins={history.Input(start).Origin}/{history.Input(start+1).Origin}/{history.Input(history.InputCount-1).Origin}");

                // The same operations with a cut after every attempt must never
                // borrow the following input, even within a compatible run.
                var expected=game.SaveState();
                var serial=history.Open(tick,start);
                using(Scenario.TimingReplay(serial))
                {
                    for(int i=start;i<history.InputCount;i++)
                    {
                        serial.Advance(tick,i+1);
                        Require(serial.Tick==tick && serial.Applied==i+1 && serial.Game.PreparedMarchWork.Used==0,
                            $"Scout cut crossed its requested boundary at {i}");
                    }
                    serial.Advance(game.Tick,history.InputCount);
                    Require(serial.Game.SaveState().SequenceEqual(expected),"Individual scout replay changed the outcome");
                }

                var cursor=history.Open(tick,start);
                using(Scenario.TimingReplay(cursor))
                {
                    using var attempts=cursor.Game.Record();
                    cursor.Advance(game.Tick,history.InputCount);
                    var replay=cursor.Game.PreparedMarchWork;
                    Require(cursor.Tick==game.Tick && cursor.Applied==history.InputCount &&
                        cursor.Game.SaveState().SequenceEqual(expected),"Scout replay changed the clock, cursor or outcome");
                    Require((live.Groups,live.Prepared,live.Guides,live.Used)==
                            (replay.Groups,replay.Prepared,replay.Guides,replay.Used),
                        $"Scout routes at {tick} (groups, prepared, guides, used) live " +
                        $"{(live.Groups,live.Prepared,live.Guides,live.Used)} replay " +
                        $"{(replay.Groups,replay.Prepared,replay.Guides,replay.Used)}");
                    Require(attempts.InputCount==history.InputCount-start-1,"Replay lost or repeated a scout attempt");
                    for(int i=0;i<attempts.InputCount;i++)
                        Require(SameReceipt(attempts.Input(i),history.Input(start+i)),
                            $"Scout attempt {i} changed tick, origin, order or result");
                }
            }

            // Recompute a live controller decision from the identical saved
            // report. Replaying old inputs alone cannot expose stale AI state.
            using(Scenario.TimedGameplay(game,"scout-next-plan-clock"))
                Until(game,game.Config.ThinkTicks,()=>game.Config.PlanDue(game.Tick),"Next scout decision");
            var cold=game.CaptureCheckpoint().Restore();
            cold.RestoreKnowledge(game.CaptureKnowledge());
            RequireHarvestCut(game,cold);
            using var restored=Scenario.Record(cold);
            Scenario.Situation.CompareBranch(ScoutMarchSituation,cold,"restored-next-plan");
            int first=log.InputCount;
            using(Scenario.TimedGameplay(game,"scout-next-live-plan")) game.Think(0);
            using(Scenario.TimedGameplay(cold,"scout-next-restored-plan")) cold.Think(0);
            Require(restored.InputCount>1 && restored.InputCount==log.InputCount-first,
                "Restored scout plan lost or added an input");
            for(int i=0;i<restored.InputCount;i++)
                Require(SameReceipt(log.Input(first+i),restored.Input(i)),
                    $"Restored scout input {i} changed the ordered decision or receipt");
            Require(cold.SaveState().SequenceEqual(game.SaveState()),
                "Restored scout plan changed the next state");
            Scenario.Situation.CheckResult(game,log,log.Capture());
            Scenario.Situation.CheckResult(cold,restored,restored.Capture());
        }

        private const string PreparedMarchSituation="shared-route-prepared-march";
        internal sealed record PreparedMarchInputs(int Tick,int Start,(int Unit,int X,int Y)[] Orders);

        internal static (Duel Game,PreparedMarchInputs Inputs) AuthorPreparedMarch()
        {
            // The geometric plan owns no clock. Actual movement must see
            // current personal and type speed even after planning completes.
            int speed=GridField("Worker.speedMm");
            var setting=RidgeConfig.Setting(speed);
            int custom=setting.Min+setting.Step;
            var game=CapacityGame(CapacityRules((setting.Key,custom)),
                survey:Scenario.Situation.Proposals(RidgeMap.Reference));
            CapacityStart(game);
            // Select occupied territory with room for the later staged tower.
            var map=game.View(0).Layout;
            int wall=map.Scale.Wall(Hull.Worker);
            int reach=map.Scale.Site(Hull.Tower).HalfX+3*wall;
            (int X,int Y) Lane()
            {
                var home=map.Pad(game.View(0).HomePad);
                const int pitch=RidgeMap.ReliefPitch;
                for(int radius=2*reach;radius<=map.LandMargin;radius+=pitch)
                for(int side=-1;side<=1;side+=2)
                for(int lateral=-radius;lateral<=radius;lateral+=pitch)
                foreach(var (x,y) in new[]{(home.X+side*radius,home.Y+lateral),(home.X+lateral,home.Y+side*radius)})
                {
                    var lot=new RidgeSite(0,0,Hull.Tower,x,y,scale:map.Scale);
                    if(!map.Fits(lot) || !RidgeConvoy.Clear(map,Hull.Worker,x-reach-wall,y,x+reach,y) ||
                        !RidgeConvoy.Clear(map,Hull.Worker,x-reach,y+RidgeFormation.RegionalMinimum,x+reach,y+1)) continue;
                    return (x,y);
                }
                throw new InvalidOperationException("Missing dry march lane and tower control");
            }
            var centre=Lane();
            var startAt=(X:centre.X-reach,centre.Y);
            var endAt=(X:centre.X+reach,centre.Y);
            int a=game.StageScaleActor(0,Hull.Worker,startAt);
            int b=game.StageScaleActor(0,Hull.Worker,(startAt.X-wall,startAt.Y));
            var orders=new Directive[RidgeFormation.RegionalMinimum];
            orders[0]=new Directive(Maneuver.March,a,endAt.X,endAt.Y);
            orders[1]=new Directive(Maneuver.March,b,endAt.X,endAt.Y);
            for(int i=2;i<orders.Length;i++)
            {
                int id=game.StageScaleActor(0,Hull.Worker,(startAt.X,startAt.Y+i));
                orders[i]=new Directive(Maneuver.March,id,endAt.X,endAt.Y+i%2);
            }
            game.MarkStagedFixture();
            Scenario.Record(game,1,1);
            return (game,new PreparedMarchInputs(game.Tick,game.Config[speed],orders.Select(o=>(o.Unit,o.X,o.Y)).ToArray()));
        }

        internal static bool AtPreparedMarchCut(Duel game,PreparedMarchInputs inputs) =>
            game.Tick==inputs.Tick && game.AllActiveSeatsReady && game.StagedSource &&
            inputs.Start==game.Config[GridField("Worker.speedMm")] &&
            inputs.Orders.Length==RidgeFormation.RegionalMinimum &&
            inputs.Orders.Select(o=>o.Unit).Distinct().Count()==inputs.Orders.Length &&
            inputs.Orders.All(o=>game.View(0).ReportedContact(o.Unit) is {HasOwnerFacts:true,Kind:Hull.Worker});

        internal static void PreparedMarchOrders()
        {
            var (game,inputs)=Scenario.Situation.Load<PreparedMarchInputs>(PreparedMarchSituation);
            int speed=GridField("Worker.speedMm"),start=inputs.Start;
            var setting=RidgeConfig.Setting(speed);
            var orders=inputs.Orders.Select(o=>new Directive(Maneuver.March,o.Unit,o.X,o.Y)).ToArray();
            int a=orders[0].Unit,b=orders[1].Unit;
            using(var record=game.Recording!)
            {
                game.BeginPreparedMarch(0,orders);
                try
                {
                    ChangeActor(game,a,"Worker.speedMm",setting.Min);
                    FutureTerm(game,"Worker.speedMm",setting.Max);
                    foreach(var order in orders) Scenario.Order(game,0,order);
                }
                finally { game.EndPreparedMarch(); }
                Require(game.PreparedMarchWork.Used==orders.Length && Actor(game,0,a).Speed==setting.Min &&
                    Actor(game,0,b).Speed==start && !game.View(1).Units.Any(c=>c.Id==a && c.ActorStats!=null),
                    "Prepared route redirected an actor edit, leaked terms or missed its commit");
                game.Step();
                Adjust(game,speed,setting.Max);
                Require(Actor(game,0,a).Speed==setting.Max && Actor(game,0,b).Speed==setting.Max,
                    "An active march retained stale velocity");
                game.Step();
                Adjust(game,speed,start);
                Require(Actor(game,0,a).Speed==start && Actor(game,0,b).Speed==start,
                    "Restored velocity missing on an active march");
                game.Step();
                CapacityReplay(record,game);
                Scenario.Situation.CheckResult(game,record,record.Capture());
            }
            var lease=orders.AsSpan(0,2).ToArray();
            // This control temporarily replaces a seat's route projection.
            // Compare the actual decisions and final legal reports without
            // treating that injected transient projection as a played prefix.
            Scenario.Situation.CompareDirect(PreparedMarchSituation,inputs,game,"route-lease",() =>
            {
                using var decisions=game.Record();
                game.CheckRouteLease(lease);
                var stopFirst=new Directive(Maneuver.Stop,lease[0].Unit);
                var expected=new[]{stopFirst,new Directive(Maneuver.Stop,lease[1].Unit),lease[0],lease[1],stopFirst,lease[0]};
                Require(decisions.InputCount==expected.Length,"Route lease lost one of its six decisions");
                using var bytes=new MemoryStream();
                using var writer=new BinaryWriter(bytes);
                for(int i=0;i<expected.Length;i++)
                {
                    var row=decisions.Input(i);
                    Require(row.Tick==game.Tick && row.Seat==0 && row.Origin==InputOrigin.Player &&
                        row.Order.Same(expected[i]) && (i==2 || row.Accepted),$"Changed route-lease decision {i}");
                    writer.Write(row.Tick);
                    writer.Write(row.Seat);
                    writer.Write((byte)row.Origin);
                    writer.Write(row.Accepted);
                    DirectiveCodec.Write(writer,row.Order);
                }
                return (bytes.ToArray(),decisions.InputCount);
            },validEndReport:true);
        }

        // Exercise fractional starts on today's survey. Both scouts leave
        // occupied production doors and march toward the opposite landing.
        private const string ScoutApproachesSituation="shared-route-paid-scout-approaches";
        internal sealed record PaidScoutApproachesInputs(int Seed,int Draw,int Tick,int[] Scouts,
            (double X,double Y)[] Starts,(int X,int Y)[] Targets,ulong Survey);

        internal static (Duel Game,PaidScoutApproachesInputs Inputs) AuthorPaidScoutApproaches()
        {
            foreach(var (seed,compact) in new[]{(68231,false),(615,true)})
            {
                var survey=Scenario.Situation.Proposals(RidgeMap.Generate(seed,compact));
                var decks=Enumerable.Range(0,survey.PublicCount).Where(survey.Open)
                    .SelectMany(span=>new[]{survey.Approach(span,0),survey.Approach(span,1)}).ToArray();
                if(decks.Length==0) continue;
                long Distance(int pad)
                {
                    var home=survey.Pad(pad);
                    return decks.Min(p=>Math.Abs((long)p.X-home.X)+Math.Abs((long)p.Y-home.Y));
                }
                var ranks=survey.Homelands.ToArray().ToDictionary(pad=>pad,Distance);
                long PairDistance(int draw)
                {
                    var (first,second)=survey.PairedHomes(draw);
                    return Math.Max(ranks[first],ranks[second]);
                }
                // Keep the original draw as the first control. Then check
                // nearby pairs on the same whole survey and deposit rows.
                // Nominal distance orders the authored candidates only.
                var alternatives=Enumerable.Range(1,survey.PairedDrawCount-1).OrderBy(PairDistance).Take(4);
                foreach(int draw in alternatives.Prepend(0))
                    if(TryPaidScoutApproaches(survey,seed,draw) is { } candidate) return candidate;
            }
            throw new InvalidOperationException("No authored paid Scout pair reached legal opposite exits from both production doors.");
        }

        private static (Duel Game,PaidScoutApproachesInputs Inputs)? TryPaidScoutApproaches(RidgeMap survey,int seed,int draw)
        {
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,survey:survey,deployments:draw);
            if(game.StartDraw!=draw) return null;
            Require(game.CheckpointTerrain.SameDeposits(survey),"Paid Scout author changed the exact private geology");
            CapacityStart(game);
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                Order(game,seat,Maneuver.Train,Own(game,seat,Hull.Base).Id,(int)Hull.Scout);
            Advance(game,game.Config.Duration(Hull.Scout)+game.Config.DeployTicks+Rate);
            var scouts=Enumerable.Range(0,RidgeCapacity.PairedSeats).Select(seat=>Own(game,seat,Hull.Scout).Id).ToArray();
            var starts=scouts.Select(game.ScoutPosition).ToArray();
            var targets=new (int X,int Y)[scouts.Length];
            for(int seat=0;seat<scouts.Length;seat++)
            {
                var from=starts[seat];
                try { targets[seat]=SurveyedTrip.ReachableExit(game.View(seat).Layout,Hull.Scout,from.X,from.Y); }
                catch(InvalidOperationException ex) when(ex.Message.StartsWith("No Scout crossing witness",StringComparison.Ordinal))
                {
                    Console.WriteLine($"Paid Scout author rejected {seed}/{draw} seat {seat}: {ex.Message}");
                    return null;
                }
            }
            return (game,new PaidScoutApproachesInputs(seed,draw,game.Tick,scouts,starts,targets,survey.SurveyStamp));
        }

        internal static bool AtPaidScoutApproachesCut(Duel game,PaidScoutApproachesInputs inputs) =>
            game.Tick==inputs.Tick && !game.Solo && game.AllActiveSeatsReady && !game.StagedSource &&
            game.SourceSeed==inputs.Seed && game.StartDraw==inputs.Draw &&
            game.CheckpointTerrain.SurveyStamp==inputs.Survey && inputs.Scouts.Length==RidgeCapacity.PairedSeats &&
            inputs.Starts.Length==RidgeCapacity.PairedSeats && inputs.Targets.Length==RidgeCapacity.PairedSeats &&
            inputs.Scouts.Distinct().Count()==inputs.Scouts.Length &&
            Enumerable.Range(0,RidgeCapacity.PairedSeats).All(seat=>Own(game,seat,Hull.Scout).Id==inputs.Scouts[seat] &&
                game.ScoutPosition(inputs.Scouts[seat])==inputs.Starts[seat] &&
                RidgeConvoy.Fits(game.View(seat).Layout,Hull.Scout,inputs.Targets[seat].X,inputs.Targets[seat].Y));

        internal static void ScoutApproaches()
        {
            var (game,inputs)=Scenario.Situation.Load<PaidScoutApproachesInputs>(ScoutApproachesSituation);
            using var recording=game.Recording!;
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var opening=game.View(seat);
                var scout=Own(game,seat,Hull.Scout);
                var start=game.ScoutPosition(scout.Id);
                var known=opening.Layout;
                var (tx,ty)=inputs.Targets[seat];
                bool Through(RidgeMap board,double sx,double sy,IEnumerable<(int X,int Y)> steps)=>
                    Enumerable.Range(0,board.PublicCount).Any(i=>board.Open(i) && Duel.CrossesDeck(board,i,sx,sy,steps));
                March(game,seat,scout.Id,(tx,ty));
                int budget=OrderedTravelTicks(game,seat,scout.Id,(tx,ty));
                var turns=game.OrderedNorth(scout.Id);
                Require(turns.Length>1 && game.Config.Fog &&
                    game.View(1-seat).ReportedContact(scout.Id)==null &&
                    Through(known,start.X,start.Y,turns),
                    $"Scout {seat} missing a private crossing order on {opening.Layout.Code}");
                // A parked unit can require a new turn before departure.
                // An axial leg can also advance in whole millimetres. Wait
                // for real fractional motion within the ordered journey.
                bool Fractional()
                {
                    var p=game.ScoutPosition(scout.Id);
                    return p!=start && (Math.Truncate(p.X)!=p.X || Math.Truncate(p.Y)!=p.Y);
                }
                Until(game,budget,Fractional,$"No fractional motion for scout {seat} on {opening.Layout.Code}");
                var (x,y)=game.ScoutPosition(scout.Id);
                var moving=game.View(seat);
                var board=moving.Layout;
                var current=moving.ReportedContact(scout.Id);
                Require(current is { HasOwnerFacts:true, State:Work.Move, RouteHeld:false } &&
                    (current.TargetX,current.TargetY)==(tx,ty) && game.View(1-seat).ReportedContact(scout.Id)==null,
                    $"Scout {seat} lost its order or was disclosed at departure on {board.Code}");
                Require(RidgeConvoy.Clear(board,Hull.Scout,x,y,x,y) && RidgeConvoy.Fits(board,Hull.Scout,tx,ty),
                    $"Unsupported scout endpoints on {board.Code} at {(x,y)} -> {(tx,ty)}");
                var path=RidgeConvoy.Plan(board,Hull.Scout,x,y,tx,ty);
                Require(path is {Count:>1} && path.Last()==(tx,ty) &&
                    Through(board,x,y,path),
                    $"Lost a surveyed Watch scout approach on {board.Code} at {(x,y)} -> {(tx,ty)}");
                // A legal destination can still be unreachable. Park a closed
                // ring around the west scout's goal, leaving the point clear.
                if(seat==0)
                {
                    int r=board.Scale.Wall(Hull.Scout);
                    var ring=new List<Box>{
                        (tx-2*r,ty-2*r,tx+2*r,ty-r),(tx-2*r,ty+r,tx+2*r,ty+2*r),
                        (tx-2*r,ty-2*r,tx-r,ty+2*r),(tx+r,ty-2*r,tx+2*r,ty+2*r)
                    };
                    Require(Battlefield.Clear(ring.ToArray(),tx,ty,tx,ty) &&
                        RidgeConvoy.Plan(board,Hull.Scout,x,y,tx,ty,ring)==null,
                        "A scout entered a sealed approach");
                }
                foreach(var step in path!)
                {
                    Require(RidgeConvoy.Clear(board,Hull.Scout,x,y,step.X,step.Y),
                        $"Scout cut unsupported ground at {step}");
                    x=step.X; y=step.Y;
                }
            }
            Scenario.Situation.CheckResult(game,recording,recording.Capture());
        }

        private const string BerthOrdersSituation="shared-route-berth-orders";
        internal sealed record BerthOrdersInputs(int Tick,int Boat,int Dock,int Node,int X,int Y,int Heading,ulong Survey);

        internal static (Duel Game,BerthOrdersInputs Inputs) AuthorBerthOrders()
        {
            const int seat=1;
            var chart=Scenario.Situation.Proposals(RidgeMap.Generate(615,true));
            var config=CapacityRules(("fog",1),("capacity",Duel.IndexedRoster));
            var source=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,config,survey:chart);
            CapacityStart(source);
            var site=FleetShore(source.View(seat).Layout,seat);
            int dock=source.FleetActor(seat,Hull.Dock,(site.X,site.Y));
            int boat=source.FleetActor(seat,Hull.Skimmer,site.At(35000),loaded:true);
            source.StageMarchingLines(Duel.IndexedRoster,false);
            int node=source.StageBerthLoad(boat);
            Scenario.Record(source);
            return (source,new BerthOrdersInputs(source.Tick,boat,dock,node,site.X,site.Y,site.Heading,chart.SurveyStamp));
        }

        internal static bool AtBerthOrdersCut(Duel game,BerthOrdersInputs inputs)
        {
            const int seat=1;
            var view=game.View(seat);
            return game.Tick==inputs.Tick && game.AllActiveSeatsReady && game.StagedSource && game.SourceSeed==615 &&
                game.CheckpointTerrain.SurveyStamp==inputs.Survey && view.Layout.WetNode(inputs.Node) &&
                view.ReportedContact(inputs.Boat) is {HasOwnerFacts:true,Kind:Hull.Skimmer} &&
                view.ReportedContact(inputs.Dock) is {HasOwnerFacts:true,Kind:Hull.Dock} dock &&
                (dock.X,dock.Y)==(inputs.X,inputs.Y);
        }

        internal static void BerthOrders()
        {
            const int seat=1;

            byte[] Return(Duel game,MatchRecording record,BerthOrdersInputs inputs,bool scan)
            {
                game.UseCandidateScans(scan,scan);
                game.CheckBerthOrder(inputs.Boat,inputs.Node,inputs.Dock,scan);
                Order(game,seat,Maneuver.Stop,inputs.Boat);
                game.CheckBerthOrder(inputs.Boat,inputs.Node,inputs.Dock,scan);
                game.Step();
                CapacityReplay(record,game);
                var result=record.Capture();
                Scenario.Situation.CheckResult(game,record,result);
                return result.Encode();
            }

            void CheckChanges(Duel game,BerthOrdersInputs inputs,ShoreSite site,string mode)
            {
                Scenario.Situation.CompareDirect(BerthOrdersSituation,inputs,game,mode,()=>
                {
                    byte[] evidence=Array.Empty<byte>();
                    Scenario.Isolated(()=>evidence=game.CheckBerthChanges(inputs.Boat,inputs.Dock,site));
                    return (evidence,0);
                },validEndReport:false);
            }

            // Keep the uninterrupted scan as the control. Only the identical
            // authored setup is shared. Each branch issues and replays its own
            // real orders and owns its own candidate scratch.
            (Duel Game,BerthOrdersInputs Inputs,ShoreSite Site,byte[] Scan,byte[] Indexed)? comparison=null;
            void RecordedReturns()
            {
                var (source,inputs)=Scenario.Situation.Load<BerthOrdersInputs>(BerthOrdersSituation);
                var site=SavedFleetSite(source.View(seat).Layout,seat,inputs.X,inputs.Y,inputs.Heading);
                using var record=source.Recording!;
                var recipe=new Scenario.Situation("r55/shared-route/berth-orders",1,Scenario.Origin.Authored);
                var input=recipe.Capture(source);
                var indexed=recipe.Restore(input);
                Require(indexed.Tick==source.Tick && indexed.SaveState().SequenceEqual(source.SaveState()) &&
                    Enumerable.Range(0,source.SeatCount).All(i=>
                        ObservationBytes(indexed.View(i)).SequenceEqual(ObservationBytes(source.View(i)))),
                    "Restored berth changed physical reservations, the clock or seat observations");
                Scenario.Situation.CompareBranch(BerthOrdersSituation,indexed,"indexed-return");

                var scan=Return(source,record,inputs,scan:true);
                record.Dispose();
                CheckChanges(source,inputs,site,"scan-berth-changes");
                using var indexRecord=indexed.Recording!;
                comparison=(indexed,inputs,site,scan,Return(indexed,indexRecord,inputs,scan:false));
            }

            // Close and verify the branch journal before directly staging
            // near, dead, unknown and foreign claims on that same live game.
            Scenario.Probe(RecordedReturns);
            var (indexed,inputs,site,scan,index)=comparison ?? throw new InvalidOperationException("Missing berth comparison");
            CheckChanges(indexed,inputs,site,"indexed-berth-changes");
            Require(scan.SequenceEqual(index),"Berth indexing changed recorded commands or movement");
        }

        private static ShoreSite SavedFleetSite(RidgeMap map,int seat,int x,int y,int heading)
        {
            var home=FleetOrigin(map,seat);
            return map.Coast.Beaches(home.X,home.Y,dock:true).First(p=>
                (p.X,p.Y,p.Heading)==(x,y,heading));
        }

        private const string SkimmerRouteSituation="shared-route-owned-skimmer";
        internal sealed record SkimmerRouteInputs(int Tick,int Boat,int Dock,int X,int Y,int Heading,ulong Survey);

        internal static (Duel Game,SkimmerRouteInputs Inputs) AuthorOwnedSkimmerRoute()
        {
            // Reuse the clear approach and bank from FleetChecks.
            var board=Scenario.Situation.Proposals(RidgeMap.Generate(68231,false));
            var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,survey:board);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Skimmer admission");
            var slip=FleetShore(game.View(0).Layout,0);
            int dock=game.FleetActor(0,Hull.Dock,(slip.X,slip.Y));
            int boat=game.FleetActor(0,Hull.Skimmer,slip.At(35000),loaded:true);
            return (game,new SkimmerRouteInputs(game.Tick,boat,dock,slip.X,slip.Y,slip.Heading,board.SurveyStamp));
        }

        internal static bool AtOwnedSkimmerRouteCut(Duel game,SkimmerRouteInputs inputs)
        {
            var view=game.View(0);
            return game.Tick==inputs.Tick && game.AllActiveSeatsReady && game.StagedSource &&
                game.CheckpointTerrain.SurveyStamp==inputs.Survey &&
                view.ReportedContact(inputs.Boat) is {HasOwnerFacts:true,Kind:Hull.Skimmer} &&
                view.ReportedContact(inputs.Dock) is {HasOwnerFacts:true,Kind:Hull.Dock} dock &&
                (dock.X,dock.Y)==(inputs.X,inputs.Y);
        }

        internal static void OwnedSkimmerRoute()
        {
            var (game,inputs)=Scenario.Situation.Load<SkimmerRouteInputs>(SkimmerRouteSituation,
                startGameplay:false,compareRecording:false);
            game.Recording?.Dispose();
            var slip=SavedFleetSite(game.View(0).Layout,0,inputs.X,inputs.Y,inputs.Heading);
            Scenario.Situation.CompareDirect(SkimmerRouteSituation,inputs,game,"owned-and-legacy-route",() =>
            {
                game.CheckSkimmerRoute(inputs.Boat,inputs.Dock,slip);
                return (BitConverter.GetBytes(game.UnitsForMarchTest()),0);
            },validEndReport:false);
        }
    }

    public sealed partial class Duel
    {

        // Stage a full reverse job order on a compacted roster. Match every
        // live origin, including the final result, then retry in the same
        // phase to expose an expired view even if storage did not move.
        internal int CheckJoinedMarch()
        {
            units.Clear(); quarters.Clear();
            int n=RidgeCapacity.Contacts;
            while(units.Count<n) RidgeAdd(0,Hull.Worker,(units.Count,0));
            var hole=units[1];
            Require(units.Remove(hole),"Missing compacted march control");
            units.Add(hole);
            foreach(var actor in units)
            {
                actor.SetPath(new());
                actor.Path!.Push((actor.MapX+1,actor.MapY));
            }
            var meter=new TravelMeter();
            var lease=OwnActorColumns(meter);
            using(lease)
            {
                EnterPhase(RidgePhase.Travel);
                var batch=new MarchBatch();
                try
                {
                    var before=travelOrigins.Reserve(this,n);
                    batch.Begin(this,travelOrigins);
                    int moving=units.PrepareTravel(before,batch);
                    PrepareCandidates(Phase,moving,batch);
                    batch.Prepare(this);
                    batch.CheckJoined(this,meter,n);
                }
                finally { batch.Release(); EnterPhase(RidgePhase.Idle); }
            }
            Require(meter.Host.Live==0,"Retained joined travel storage");
            return lease.Rows;
        }

        private sealed partial class MarchBatch
        {
            internal void CheckJoined(Duel game,TravelMeter meter,int n)
            {
                var order=meter.Find<int>(Slots);
                var from=meter.Find(Start);
                var jobs=meter.Find(legs.Rows);
                var result=meter.Find<(Stride,CandidateGrid.MarchProof)>(steps.Span);
                void Reject<T>(TravelMeter.Block<T> block) where T:unmanaged
                {
                    block.Short=n-1;
                    try
                    {
                        _=new Joined(game,this);
                        throw new InvalidOperationException("Accepted a truncated march column");
                    }
                    catch(ArgumentOutOfRangeException) { }
                    finally { block.Short=0; }
                }
                Reject(order); Reject(from); Reject(jobs); Reject(result);

                static bool Match(Duel g,in Joined cut,int rank)
                {
                    var actor=g.units[rank];
                    var goal=actor.Path!.Peek();
                    return cut.TryStep(g,rank,actor,goal,(actor.X,actor.Y),actor.Speed,out var step,out _) &&
                        step.End && step.X==goal.X && step.Y==goal.Y;
                }
                var old=new Joined(game,this);
                Require(Match(game,in old,0),"Missing valid march before retry");
                // Rebuilding with the same owner, rows, revision and map
                // must invalidate all steps prepared against the old cut.
                grid!.Build(game,RidgePhase.Travel,n);
                try
                {
                    _=new Joined(game,this);
                    throw new InvalidOperationException("Accepted a superseded travel proof");
                }
                catch(InvalidOperationException e) when(e.Message=="Expired travel cut.") { }
                Prepare(game);
                Require(!Match(game,in old,0),"Expired march reused a later join");
                int Reads() => order.Reads+from.Reads+jobs.Reads+result.Reads;
                int opened=Reads();
                long allocated=GC.GetAllocatedBytesForCurrentThread();
                var view=new Joined(game,this);
                for(int i=0;i<n;i++)
                    Require(view.Slots[i]==n-i && Match(game,in view,i),"Reordered joined march");
                Require(GC.GetAllocatedBytesForCurrentThread()==allocated && Reads()==opened+4,
                    "Joined march allocated or reacquired per actor");
                try { _=view.Slots[n]; throw new InvalidOperationException("Accepted unused march slot"); }
                catch(IndexOutOfRangeException) { }
                var actor=game.units[0];
                actor.X+=.25;
                Require(!Match(game,in view,0),"Changed origin reused a step");
                actor.X-=.25;
                int speed=actor.Speed;
                actor.Speed++;
                Require(!Match(game,in view,0),"Changed speed reused a step");
                actor.Speed=speed;
                Require(Match(game,in view,0),"Restored step not available");
                var map=game.physicalSpans;
                try
                {
                    game.physicalSpans=game.CurrentPassages.WithSites(new[]{
                        new RidgeSite(actor.Id,1,Hull.Tower,actor.MapX,actor.MapY,scale:game.Scale)});
                    Require(!Match(game,in view,0),"Changed passage reused a step");
                }
                finally { game.physicalSpans=map; }
                Require(Match(game,in view,0),"Restored passage lost a step");
                Release();
                Require(!Match(game,in view,0),"Retired march exposed a step");
                Console.WriteLine($"Joined travel legs={n} acquired={Reads()-opened} short=4");
            }
        }

        private sealed partial class CandidateGrid
        {
            internal long RankReads,RankContacts,ForwardSweeps,CoveredEnds,ClearSteps;

            // Direct fixtures have no accepted step. Read the live centre.
            internal void Moved(Duel game,int index,Unit u,double x,double y) =>
                Moved(game,index,u.Kind,x,y,u.X,u.Y,default);

            internal void CheckGroundPrefix(Duel game,TravelMeter meter)
            {
                var box=meter.Find<TravelBox>(routes.Span);
                box.Short=marchCount-1;
                try
                {
                    using var invalid=new TravelBlockers(game);
                    throw new InvalidOperationException("Accepted a truncated ground cut");
                }
                catch(ArgumentOutOfRangeException) { }
                finally { box.Short=0; }

                // A conflicting rebuild, storage change or second writer
                // must fail before the active rank prefix is disturbed.
                int n=marchCount,slot=n-1;
                var actor=game.units[slot];
                using(var held=new TravelBlockers(game))
                {
                    try
                    {
                        Build(game,RidgePhase.Travel,n);
                        throw new InvalidOperationException("Accepted a nested grid build");
                    }
                    catch(InvalidOperationException e) when(e.Message=="Travel cut is in use.") { }
                    try
                    {
                        ReserveRoutes(game,n,false);
                        throw new InvalidOperationException("Reserved a borrowed route");
                    }
                    catch(InvalidOperationException e) when(e.Message=="Travel cut is in use.") { }
                    try
                    {
                        using var nested=new TravelBlockers(game);
                        throw new InvalidOperationException("Borrowed a second writable cut");
                    }
                    catch(InvalidOperationException e) when(e.Message=="Travel cut is in use.") { }
                    Require(Ready(game,RidgePhase.Travel) && held.Kinds[slot]==actor.Kind,
                        "Rejected rebuild damaged an active cut");
                }
                double original=actor.Y;
                actor.Y=game.Scale.Gap(actor.Kind,Hull.Worker);
                Build(game,RidgePhase.Travel,n);
                int direct,joined;

                // Hold and release the last rank in the dense staged cell.
                // The live view must see the writer's edits, including an
                // ordered gather and overflow. A warm repeat needs no opens.
                using(var live=new TravelBlockers(game))
                {
                    var xs=meter.Find(game.units.Hot.X);
                    var ys=meter.Find(game.units.Hot.Y);
                    int Reads() => box.Reads+xs.Reads+ys.Reads;
                    double x=actor.X,y=actor.Y;
                    Held(slot);
                    var proof=default(MarchProof);
                    AcceptProof(slot,proof,in live.Kinds);
                    Require(!live.Kinds.Read(this,slot).Deferred && live.Kinds.Read(this,slot).Terrain==Clearance.Check,
                        "Held rank missed its ordered release");
                    bool Buffered(in TravelBlockers view) =>
                        Neighborhood(slot,0,in view.Kinds,out _)!=0;
                    Require(!Buffered(in live) && live.Kinds.Read(this,slot).Traffic==Overflow,
                        "Missing full ordered overflow control");
                    int mark=Reads();
                    AcceptProof(slot,proof);
                    Require(!Buffered(default),"Direct overflow changed");
                    Moved(game,slot,actor,x,y);
                    direct=Reads()-mark;
                    mark=Reads();
                    long allocated=GC.GetAllocatedBytesForCurrentThread();
                    AcceptProof(slot,proof,in live.Kinds);
                    Require(!Buffered(in live),"Joined overflow changed");
                    Moved(game,slot,actor.Kind,x,y,x,y,in live.Kinds);
                    joined=Reads()-mark;
                    Require(GC.GetAllocatedBytesForCurrentThread()==allocated && direct>=5 && joined==0,
                        "Reopened an unchanged route, position or proof");
                }
                actor.Y=original;
                Build(game,RidgePhase.Travel,n);
                Console.WriteLine($"Ground proof last={slot} direct={direct} joined={joined}");
            }
        }

        partial void CountClearStep(CandidateGrid grid) => ++grid.ClearSteps;

        partial void CountForward(CandidateGrid grid,bool endpoint)
        {
            if(endpoint) ++grid.CoveredEnds;
            else ++grid.ForwardSweeps;
        }

        partial void CountTravelRank(CandidateGrid grid,bool contact)
        {
            if(contact) ++grid.RankContacts;
            else ++grid.RankReads;
        }

        // Staged ground control. The first worker crosses the second only
        // during the last callback. Neither of its endpoints overlaps.
        // Repeat the exact one-millimetre routes to exercise warm empties.
        private void CheckForwardSweeps(int x,int y,int gap)
        {
            units.Clear(); quarters.Clear();
            var grid=candidates=new CandidateGrid();
            while(units.Count<CandidateGrid.MinRoster)
            {
                var worker=RidgeAdd(0,Hull.Worker,(x+4*gap,y));
                worker.SetPath(new());
            }
            var first=units[Tick%units.Count];
            var next=units[(Tick+1)%units.Count];
            foreach(var mode in new[]{"cold","warm","observe","cross","freshCross"})
            {
                bool crossing=mode=="cross" || mode=="freshCross";
                if(mode=="freshCross") grid=candidates=new CandidateGrid();
                first.X=next.X=x;
                first.Y=y+2*gap;
                next.Y=y;
                foreach(var actor in units)
                {
                    actor.SetPath(new());
                    int step=actor==first || actor==next ? 1 : 0;
                    actor.Path!.Push((actor.MapX+step,actor.MapY));
                    actor.State=Work.Move;
                }
                var prior=units.Select(v=>(v.X,v.Y)).ToArray();
                long starts=grid.ForwardSweeps,ends=grid.CoveredEnds,clears=grid.ClearSteps;
                static void Observe(int id,RidgeRouteSignal signal) { }
                if(mode=="observe") RouteObserved+=Observe;
                if(crossing) interleaved=actor=>{ if(actor==first) actor.Y=y-2*gap; };
                EnterPhase(RidgePhase.Travel);
                try { RidgeTravel(); }
                finally
                {
                    RouteObserved-=Observe;
                    interleaved=null;
                    EnterPhase(RidgePhase.Idle);
                }
                var w=grid.TrafficWork;
                var expected=ConflictRows(next,x+1,y,true,prior,null);
                if(crossing)
                {
                    Require(expected==first && next.X==x && next.Y==y && w.Escaped==1 && w.Blocked==1 &&
                        w.EscapeFiltered>0 && w.Rejected==(mode=="freshCross" ? 1 : 0) &&
                        grid.ForwardSweeps-starts==2 && grid.CoveredEnds==ends && grid.ClearSteps-clears==1,
                        "Covered step ignored an earlier crossing in "+mode);
                }
                else
                {
                    int covered=mode=="observe" ? 0 : 2;
                    Require(w.Moved==2,"Forward movement lost a committed endpoint");
                    Require(expected==null && first.X==x+1 && next.X==x+1 &&
                        grid.ForwardSweeps-starts==covered && grid.CoveredEnds-ends==covered &&
                        w.Used==2 && w.Reused==(mode=="cold" ? 0 : 2) && grid.ClearSteps-clears==covered,
                        "Missing covered forward step in "+mode);
                }
            }
            Console.WriteLine("Empty steps cold=2 warm=2 observer=0 earlier crossings=2");
        }

        // Staged interleaving at the real publication boundary. Only a
        // callback moves the worker beyond its one millimetre route. Force
        // same-size roster replacement and an exceptional exit separately.
        private void CheckTravelCallbacks()
        {
            const Hull kind=Hull.Worker;
            int gap=Scale.Gap(kind,kind);
            (int X,int Y) Lane()
            {
                for(int x=RidgeLayout.OriginX-layout.Margin+gap;x<RidgeLayout.OriginX-RidgeLayout.Bank;x+=gap)
                for(int y=layout.Top+3*gap;y<layout.Bottom-3*gap;y+=gap)
                    if(CurrentPassages.OpenTravel(kind,x-1,y-2*gap-1,x+3,y+2*gap+1)) return (x,y);
                throw new InvalidOperationException("No clear callback lane");
            }
            var (x,y)=Lane();
            CheckForwardSweeps(x,y,gap);
            foreach(var mode in new[]{"pose","member","throw"})
            {
                units.Clear(); quarters.Clear();
                var grid=candidates=new CandidateGrid();
                var lead=RidgeAdd(0,kind,(x,y));
                lead.State=Work.Move;
                lead.SetPath(new());
                lead.Path!.Push((x+1,y));
                while(units.Count<CandidateGrid.MinRoster)
                {
                    var other=RidgeAdd(0,kind,(x+4*gap,y));
                    other.SetPath(new());
                    other.Path!.Push((other.MapX,y));
                }
                int calls=0;
                EnterPhase(RidgePhase.Travel);
                interleaved=actor=>
                {
                    if(actor!=lead) return;
                    ++calls;
                    if(mode=="throw") throw new InvalidOperationException("Injected travel callback");
                    if(mode=="pose") actor.X++;
                    else
                    {
                        Require(units.Remove(units[units.Count-1]),"Missing travel callback row");
                        RidgeAdd(0,kind,(x+4*gap,y));
                    }
                };
                try
                {
                    RidgeTravel();
                    Require(mode=="pose" && grid.TrafficWork.Escaped==1 && lead.X==x+2,
                        "Lost a callback displacement");
                }
                catch(InvalidOperationException e) when(
                    mode=="member" && e.Message=="Stale travel columns." ||
                    mode=="throw" && e.Message=="Injected travel callback") { }
                finally
                {
                    interleaved=null;
                    grid.Build(this,RidgePhase.Travel,units.Count);
                    EnterPhase(RidgePhase.Idle);
                }
                Require(calls==1,"Missing travel callback");
            }
            Console.WriteLine("Travel callback pose=1 membership=1 exception=1 released=3");
        }

        // Staged rank adversaries. Compact the final actor into the first
        // hole, then append a new last row. Full-cell misses, equal hits,
        // a sparse cut and a ramp all retain the direct scan's priority.
        internal int CheckGroundRanks()
        {
            CheckTravelCallbacks();
            units.Clear(); quarters.Clear();
            int n=RidgeCapacity.Contacts;
            int gap=Scale.Gap(Hull.Worker,Hull.Worker);
            int lead=Scale.Gap(Hull.Worker,Hull.Lead);
            var mover=RidgeAdd(0,Hull.Worker,(0,0));
            var hole=RidgeAdd(0,Hull.Worker,(gap,gap));
            var ship=RidgeAdd(1,Hull.Ferry,(0,0));
            while(units.Count<n-2) RidgeAdd(units.Count&1,Hull.Worker,(gap,gap));
            var a=RidgeAdd(1,Hull.Worker,(gap,0));
            var b=RidgeAdd(0,Hull.Lead,(lead,0));
            Require(units.Hot.RosterRows(out int prefix).IsEmpty && prefix==n,
                "Identity order opened a rank map");
            Require(units.Remove(hole),"Failed to compact ground ranks");
            var tail=RidgeAdd(1,Hull.Worker,(gap,0));
            var meter=new TravelMeter();
            var lease=OwnActorColumns(meter);
            using(lease)
            {
                EnterPhase(RidgePhase.Travel);
                var grid=candidates=new CandidateGrid();
                grid.Build(this,RidgePhase.Travel,n);
                var prior=units.Select(u=>(u.X,u.Y)).ToArray();
                var hot=units.Hot;
                var order=meter.Find(hot.RosterRows(out _));
                order.Short=n-1;
                try
                {
                    using var invalid=new TravelBlockers(this);
                    throw new InvalidOperationException("Accepted a truncated order column");
                }
                catch(ArgumentOutOfRangeException) { }
                finally { order.Short=0; }
                grid.CheckGroundPrefix(this,meter);

                void Check(in TravelBlockers rows,Unit? want,bool packed=true)
                {
                    Require(ConflictRows(mover,0,0,true,prior,null)==want &&
                        ConflictRows(mover,0,0,true,prior,grid)==want,"Missing direct blocker control");
                    long calls=grid.RankReads,visits=grid.TrafficWork.Visits;
                    Require(ConflictRows(mover,0,0,true,prior,grid,blockers:in rows)==want,
                        "Changed ground blocker or priority");
                    long work=grid.TrafficWork.Visits-visits;
                    Require(work>0 && grid.RankReads-calls==(packed ? work : 0),"Unexpected packed ground path");
                }

                using(var view=new TravelBlockers(this))
                {
                    Require(view.Rows.Length==n && view.Row(n-1)==n-1 && view.Row(n-2)==b.Row &&
                        b.Row==1 && view.Row(n-3)==a.Row && a.Row>b.Row &&
                        view.Kinds[n-2]==b.Kind && view.Kinds[n-1]==tail.Kind,"Wrong rank to packed row mapping");
                    try { _=view.Row(n); throw new InvalidOperationException("Read an unused order row"); }
                    catch(IndexOutOfRangeException) { }
                    try { _=view.Kinds[n]; throw new InvalidOperationException("Read an unused hull row"); }
                    catch(IndexOutOfRangeException) { }

                    Check(in view,null);
                    var cx=meter.Find(hot.X); var cy=meter.Find(hot.Y);
                    int acquired=cx.Reads+cy.Reads;
                    var mask=new CandidateGrid.SweepMask(gap);
                    Require(ConflictRows(mover,0,0,true,prior,grid,ref mask,-1,in view)==null &&
                        mask.Cells.HasValue && acquired==cx.Reads+cy.Reads,
                        "Broad phase reopened the joined mover position");
                }
                int opened=order.Reads;
                long full=grid.RankReads,contacts=grid.RankContacts;
                long allocated=GC.GetAllocatedBytesForCurrentThread();
                Unit replacement;
                using(var warm=new TravelBlockers(this))
                {
                    var clear=ConflictRows(mover,0,0,true,prior,grid,blockers:in warm);
                    Require(GC.GetAllocatedBytesForCurrentThread()==allocated && clear==null &&
                        grid.RankReads-full>0 && grid.RankContacts==contacts && order.Reads==opened+1,
                        "Packed miss allocated, fetched an actor or reopened order storage");
                    full=grid.RankReads-full;
                    opened=order.Reads;
                    Require(ConflictRows(mover,0,0,true,prior,grid)==null && order.Reads>opened,
                        "Compacted control failed to use the order map");
                    Console.WriteLine($"Ground ranks rows={full} scalarOrder={order.Reads-opened} borrowedOrder=1 actors=0");

                    a.X=tail.X=gap-.25; b.X=lead-.25;
                    Check(in warm,a);
                    a.Health=0; Check(in warm,b);
                    b.Speed=0; Check(in warm,tail);
                    tail.X=gap;
                    prior[n-1]=(tail.X,2*gap);
                    tail.X=0; tail.Y= -2*gap;
                    grid.Moved(this,n-1,tail.Kind,prior[n-1].X,prior[n-1].Y,tail.X,tail.Y,in warm.Kinds);
                    Require(grid.TrafficWork.Escaped==1,"Joined movement missed a live escape");
                    Check(in warm,tail);

                    ulong generation=tail.Generation;
                    Require(units.Remove(tail),"Missing last actor");
                    replacement=RidgeAdd(0,Hull.Worker,(0,0));
                    Require(replacement.Generation!=generation && units.Count==n,"Missing same-size replacement");
                    try
                    {
                        ConflictRows(mover,0,0,true,prior,grid,blockers:in warm);
                        throw new InvalidOperationException("Read a stale order map");
                    }
                    catch(InvalidOperationException e) when(e.Message=="Stale travel columns.") { }
                    try
                    {
                        using var invalid=new TravelBlockers(this);
                        throw new InvalidOperationException("Borrowed an old hull after replacement");
                    }
                    catch(InvalidOperationException e) when(e.Message=="Stale travel ranks.") { }
                }
                grid.Build(this,RidgePhase.Travel,n);
                prior[n-1]=(0,0);
                using(var rebuilt=new TravelBlockers(this))
                {
                    Check(in rebuilt,replacement);
                }
                grid.Build(this,RidgePhase.Travel,CandidateGrid.MinRoster-1);
                using(var sparse=new TravelBlockers(this))
                {
                    Check(in sparse,replacement,false);
                }
                Require(units.Remove(replacement),"Missing ramp crew");
                var room=new Quarters(ship);
                var guest=new Guest(replacement);
                room.Guests.Add(guest); quarters.Add(room);
                // A stowed worker's task clock is independent of its ramp position.
                replacement.WorkTicks=1;
                grid.Build(this,RidgePhase.Travel,n-1);
                Require(grid.Passengers==0,"Stowed crew entered the movement grid");
                guest.RampMm=1;
                grid.Build(this,RidgePhase.Travel,n-1);
                using(var ramp=new TravelBlockers(this))
                {
                    Require(grid.Passengers==1,"Missing ramp passenger");
                    Check(in ramp,replacement,false);
                }
                EnterPhase(RidgePhase.Idle);
            }
            Require(meter.Host.Live==0,"Retained phase storage after ground test");
            return lease.Rows;
        }

        internal (double X,double Y) ScoutPosition(int id)
        {
            var scout=Find(id)!;
            return (scout.X,scout.Y);
        }

        internal void CheckBridgeStep(int[] group)
        {
            int first=(Tick+1)%units.Count;
            var expected=units.Skip(first).Concat(units.Take(first)).Select(u=>u.Id).Where(group.Contains).ToArray();
            Require(TravelTrace.Owner==null && expected.Length==group.Length,"Invalid bridge travel trace");
            var visits=new List<int>();
            TravelTrace.Owner=this;
            TravelTrace.Visits=visits;
            try { Step(); }
            finally { TravelTrace.Owner=null; TravelTrace.Visits=null; }
            Require(visits.Select(i=>units[i].Id).Where(group.Contains).SequenceEqual(expected),
                $"Bridge group did not travel in rotating roster order on tick {Tick}");
        }

        internal sealed partial class RouteBatch
        {
            internal Action<int>? OnGroup;
            internal bool ShortArena;
            internal int ArenaSize => turns.Length;
            internal int RequestSize => requests.Length;
            partial void InitialReservation(ref int count)
            {
                if(ShortArena) count=1;
            }
            partial void FinishedGroup(int block) => OnGroup?.Invoke(block);
        }

        internal int UnitsForMarchTest()=>units.Count;

        internal int MarchGraphSize(int seat,int tx,int ty)
        {
            var map=TravelFor(seat);
            using var lease=new Battlefield.RouteStorage.Lease(Navigation);
            return Battlefield.MarchGraph(this,map,map.ConvoyWalls(Hull.Worker),tx,ty,
                new RouteBatch.Lane())?.Prepared ?? 0;
        }

        private const int WatchFieldCutDepth=3000;

        private static (int X,int Y) WatchFieldStart(int cx,int cy,int i,int pitch)
        {
            int rows=(int)Math.Ceiling(Math.Sqrt(RidgeFormation.RegionalMinimum));
            const int reach=13000;
            return (cx-reach-i/rows*pitch,cy+(2*(i%rows)+1-rows)*pitch/2);
        }

        internal (int X,int Y,int[] Workers) StageWatchFieldRank()
        {
            const int seat=0, size=RidgeFormation.RegionalMinimum;
            var ground=TravelFor(seat);
            int pitch=Scale.Gap(Hull.Worker,Hull.Worker);
            int wall=Scale.Wall(Hull.Worker);
            var raster=new Battlefield.TurnTiles.Raster(ground);
            var walkers=units.Where(u=>u.Seat==seat && u.Kind==Hull.Worker).ToArray();
            // Keep the Watch deployment and mixed roster. Author one legally
            // spaced worker rank on the same survey so enough approaches meet
            // the obstruction even when the natural ranks land elsewhere.
            var group=walkers.TakeLast(size).ToArray();
            Require(group.Length==size,"Watch opening lacks the required worker rank");
            var remaining=units.Where(u=>RidgeStats.Mobile(u.Kind) && !group.Contains(u)).ToArray();
            int GoalX(int cx)=>cx+RouteCutHalfWidth+wall+1;
            bool Supports(int cx,int cy)
            {
                int target=GoalX(cx);
                int[] goals={cy-pitch,cy,cy+pitch};
                var goalTile=raster.Cell(target,goals[0]);
                if(!goalTile.Valid || goalTile!=raster.Cell(target,goals[^1]) ||
                    !CurrentPassages.Fits(new RidgeSite(0,seat,Hull.Base,cx,cy,RouteCutHalfWidth,WatchFieldCutDepth,scale:Scale))) return false;
                int side=RouteCutHalfWidth+wall,end=WatchFieldCutDepth+wall;
                var central=new[]{(cx-side,cy-end,cx+side,cy+end)};
                for(int i=0;i<size;i++)
                {
                    var p=WatchFieldStart(cx,cy,i,pitch);
                    if(remaining.Any(u=>Distance2(u,p.X,p.Y)<(long)Scale.Gap(Hull.Worker,u.Kind)*Scale.Gap(Hull.Worker,u.Kind)) ||
                        goals.Any(ty=>!RidgeConvoy.Clear(ground,Hull.Worker,p.X,p.Y,target,ty) ||
                            Battlefield.Clear(central,p.X,p.Y,target,ty))) return false;
                }
                return true;
            }
            var (courseX,courseY)=SharedRouteChecks.CourseCenter(ground,Supports);
            using(var edit=new Scenario.Edit(this))
            {
                for(int i=0;i<size;i++)
                {
                    (group[i].X,group[i].Y)=WatchFieldStart(courseX,courseY,i,pitch);
                    RidgeStop(group[i]);
                    group[i].State=Work.Idle;
                }
                InvalidateDerived();
                RefreshBuildings();
                GridAllocate();
            }
            return (courseX,courseY,group.Select(u=>u.Id).ToArray());
        }

        internal bool AtWatchFieldRank(int x,int y,int[] workers)
        {
            const int size=RidgeFormation.RegionalMinimum;
            if(workers is not {Length:size}) return false;
            var rank=units.Where(u=>u.Seat==0 && u.Kind==Hull.Worker).TakeLast(size).ToArray();
            int pitch=Scale.Gap(Hull.Worker,Hull.Worker);
            return rank.Select(u=>u.Id).SequenceEqual(workers) && rank.Select((u,i)=>
                u.State==Work.Idle && (u.MapX,u.MapY)==WatchFieldStart(x,y,i,pitch)).All(valid=>valid);
        }

        internal (byte[] Evidence,int Commands) CheckWatchFields(int courseX,int courseY,int[] workers)
        {
            const int seat=0;
            var saved=reports[seat];
            using var decisions=Record();
            using var bytes=new MemoryStream();
            using var writer=new BinaryWriter(bytes);
            try
            {
                WatchFieldRequests(courseX,courseY,workers,decisions,writer);
                return (bytes.ToArray(),decisions.InputCount);
            }
            finally { reports[seat]=saved; RefreshTravelDeposits(seat); }
        }

        private void WatchFieldRequests(int courseX,int courseY,int[] workers,MatchRecording decisions,BinaryWriter writer)
        {
            const int seat=0,size=RidgeFormation.RegionalMinimum;
            var group=workers.Select(id=>Find(id)!).ToArray();
            int pitch=Scale.Gap(Hull.Worker,Hull.Worker);
            int x=courseX+RouteCutHalfWidth+Scale.Wall(Hull.Worker)+1,y=courseY-pitch;
            var points=new[]{y,y+pitch,y+2*pitch};
            var (_,map)=StageRouteCut(seat,courseX,courseY,halfDepth:WatchFieldCutDepth);
            // Re-price the installed course without a batch or retained graph.
            var paths=new Dictionary<(int Id,int Y),Path>();
            foreach(var u in group)
            foreach(int ty in points)
            {
                Battlefield.ColdRoutes();
                var path=FieldRoute(u.X,u.Y,x,ty,map);
                Require(path is {Count:>1} && path.Last()==(x,ty) && !RidgeConvoy.Clear(map,Hull.Worker,u.X,u.Y,x,ty),
                    $"Watch worker {u.Id} lost its surveyed detour to {(x,ty)}");
                paths.Add((u.Id,ty),path!);
            }
            int n=MarchGraphSize(seat,x,y);
            Require(n>Battlefield.SmallGraph,$"Watch route field requires a regional graph, got {n} turns");
            Directive[] Orders(int alternate) => group.Select((u,i)=>
                new Directive(Maneuver.March,u.Id,x,i%2==0 ? y : alternate,flags:OrderFlags.Direct)).ToArray();
            // Earn preparation using the same lawful starts, alternating
            // whole-group objectives after each completed single-goal field.
            // A first cut does not necessarily repay the full graph.
            bool Earned() => Navigation.Tables.Any(t=>t?.Eligible(map,Scale.Wall(Hull.Worker),map.TurnGrade(Hull.Worker))==true);
            int attempts=0;
            for(int i=0;!Earned();i++)
            {
                var warm=group.Select(u=>new Directive(Maneuver.March,u.Id,x,points[1+i%2],
                    flags:OrderFlags.Direct)).ToArray();
                long guides=PreparedMarchWork.Guides;
                do
                {
                    long scans=PreparedMarchWork.Scans;
                    BeginPreparedMarch(seat,warm);
                    EndPreparedMarch();
                    Require(++attempts<=n && PreparedMarchWork.Scans>scans,"Watch single goal made no progress");
                } while(PreparedMarchWork.Guides==guides);
            }
            Require(PreparedMarchWork.SharedBuilds==0,"One objective built a multi-goal Watch field");
            var orders=Orders(points[1]);
            Console.WriteLine($"Watch single goal {attempts} cuts, {PreparedMarchWork.Guides} fields");
            void Decide(Directive order,string failure)
            {
                int index=decisions.InputCount;
                Require(Apply(seat,order),failure);
                Require(decisions.InputCount==index+1,"Watch field omitted an actual decision");
                var row=decisions.Input(index);
                Require(row.Tick==Tick && row.Seat==seat && row.Origin==InputOrigin.Player && row.Accepted &&
                    row.Order.Same(order),"Watch field changed an actual receipt");
                writer.Write(row.Tick);
                writer.Write(row.Seat);
                writer.Write((byte)row.Origin);
                writer.Write(row.Accepted);
                DirectiveCodec.Write(writer,row.Order);
            }
            void Check(string mode,Directive[] hints,bool cold=false,bool reuse=false)
            {
                using var gameplay=Scenario.TimedGameplay(this,$"watch-field-{mode}");
                int count=decisions.InputCount;
                writer.Write(mode);
                var before=PreparedMarchWork;
                BeginPreparedMarch(seat,hints);
                try
                {
                    for(int i=0;i<size;i++)
                    {
                        var hint=hints[i];
                        Decide(hint,$"Watch {mode} rejected original march {i}");
                        var turns=DeliveredTurns(hint.Unit);
                        Require(turns.SequenceEqual(paths[(hint.Unit,hint.Y)]),
                            $"Watch {mode} changed ordered turns at {i}");
                        writer.Write(turns.Length);
                        foreach(var (tx,ty) in turns) { writer.Write(tx); writer.Write(ty); }
                    }
                }
                finally { EndPreparedMarch(); }
                var w=PreparedMarchWork;
                Console.WriteLine($"Watch portals {mode} n={n} tests={w.PortalTests-before.PortalTests} "+
                    $"arcs={w.PortalArcs-before.PortalArcs} overflow={w.PortalOverflow-before.PortalOverflow} "+
                    $"landmark={w.LandmarkEdges-before.LandmarkEdges} tighter={w.LandmarkHits-before.LandmarkHits} "+
                    $"seeds={w.SharedSeeds-before.SharedSeeds} edges={w.SharedEdges-before.SharedEdges} "+
                    $"invalid={w.Invalidated-before.Invalidated} shared={w.SharedSamples-before.SharedSamples} "+
                    $"scans={w.Scans-before.Scans} rows={w.ReverseRows-before.ReverseRows} "+
                    $"bounds={w.ReverseTileBounds-before.ReverseTileBounds} approach={w.ApproachTests-before.ApproachTests} "+
                    $"used={w.Used-before.Used} stale={w.Stale-before.Stale} turns={w.Turns-before.Turns}");
                Require(w.Used-before.Used==size && w.Stale==before.Stale &&
                    w.SharedSamples-before.SharedSamples==size && w.SharedGoals-before.SharedGoals==2 &&
                    w.SharedReuses-before.SharedReuses==(reuse ? 1 : 0) &&
                    w.SharedBuilds-before.SharedBuilds==(reuse ? 0 : 1) &&
                    w.SharedRepairs-before.SharedRepairs==(cold || reuse ? 0 : 1) &&
                    w.PortalOverflow==before.PortalOverflow,"Watch portal coverage "+mode);
                if(cold) Require(w.PortalTests-before.PortalTests==(n-1)*(n-2) &&
                    w.PortalArcs>before.PortalArcs && w.CrossTile>before.CrossTile &&
                    w.LandmarkEdges>before.LandmarkEdges && w.SharedSeeds-before.SharedSeeds==2*(n-1),
                    "Cold Watch portals missing a directed link, landmark or terminal");
                else Require(w.PortalTests==before.PortalTests && w.LandmarkEdges==before.LandmarkEdges &&
                    (reuse ? w.SharedEdges==before.SharedEdges && w.SharedSeeds==before.SharedSeeds :
                        w.SharedSeeds>before.SharedSeeds && w.SharedEdges>before.SharedEdges &&
                        w.Invalidated>before.Invalidated),
                    "Watch portals repeated static preparation or skipped repair");
                // On this cut the replacement settles only the invalidated
                // region. Its incoming ranges and the survivors' ranges
                // are disjoint. Each invalidated predecessor costs at most
                // one extra dependency visit.
                if(!cold && !reuse)
                    Require(w.SharedEdges-before.SharedEdges<=w.PortalArcs+w.Invalidated-before.Invalidated,
                        "Watch repair rescanned dependencies or both sides of the boundary");
                foreach(var u in group) Decide(new Directive(Maneuver.Stop,u.Id),"Watch reset");
                Require(decisions.InputCount-count==2*size,$"Watch {mode} lost march or stop decisions");
            }
            Check("cold",orders,cold:true);
            Check("warm",orders,reuse:true);
            Check("repair",Orders(points[2]));
            Check("restore",orders);
            writer.Write(PreparedMarchWork.Used);
        }

        // Staged observation cut for the real movement, guide and cache
        // controls. Only the fixed sites are staged. All walls, terrain,
        // clearances, turn order and route prices are produced by the game.
        // The host persists the complete resource layer. Only the derived
        // seat view is admissible as an oracle for a player's route.
        internal RidgeMap StageRouteSource(int seat)=>HostRoute(seat);
        internal RidgeMap StageRouteCutReport(int seat,RidgeMap source)
        {
            if(!layout.SameSurvey(source) || !layout.SameDeposits(source))
                throw new InvalidOperationException("Route staging requires the original host survey and deposits.");
            reports[seat]=source;
            RefreshTravelDeposits(seat);
            return TravelFor(seat);
        }
        private const int RouteCutHalfWidth=800;

        internal (RidgeMap Source,RidgeMap Route) StageRouteCut(int seat,int x,int y,int halfDepth=1400,
            bool closed=false)
        {
            var current=HostRoute(seat);
            var sites=current.Structures.ToList();
            // A remembered building may outlive its body, but its ID must
            // have been issued by this match. Reserve it just as for an
            // unoccupied opening slot, without adding a live actor.
            void Add(int px,int py,int width,int height)=>
                sites.Add(new RidgeSite(AllocateId(seat),seat,Hull.Base,px,py,width,height,scale:current.Scale));
            for(int i=-2;i<=2;i++)
                foreach(int side in new[]{-1,1}) Add(x+i*4000,y+side*6500,500,500);
            Add(x,y,RouteCutHalfWidth,halfDepth);
            var source=current.WithSites(sites,current.Supports);
            if(closed) source=source.WithPassages(default);
            return (source,StageRouteCutReport(seat,source));
        }

        // Staged closed report. Disconnected orders still owe individual
        // goal and installation checks, but cannot earn a field or displace
        // nearby reachable detours in the writer's destination histogram.
        private const string DisconnectedDemandSituation="shared-route-disconnected-demand";
        internal sealed record DisconnectedDemandInputs(int Draw,int Core,int Y,ulong Survey);

        internal static (Duel Game,DisconnectedDemandInputs Inputs) AuthorDisconnectedDemand()
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(68231,false));
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,survey:survey);
            var commit=new Directive(Maneuver.Commit,1);
            Require(game.Apply(0,commit) && game.Apply(1,commit),"Closed march admission");
            var ground=game.TravelFor(1);
            var (core,y)=SharedRouteChecks.CourseCenter(ground);
            return (game,new DisconnectedDemandInputs(game.StartDraw,core,y,survey.SurveyStamp));
        }

        internal static bool AtDisconnectedDemandCut(Duel game,DisconnectedDemandInputs inputs) =>
            game.Tick==0 && !game.Solo && game.AllActiveSeatsReady && !game.StagedSource &&
            game.StartDraw==inputs.Draw && game.CheckpointTerrain.SurveyStamp==inputs.Survey &&
            RidgeConvoy.Clear(game.TravelFor(1),Hull.Worker,inputs.Core-13000,inputs.Y,inputs.Core+13000,inputs.Y);

        internal static void DisconnectedDemand()
        {
            var (game,inputs)=Scenario.Situation.Load<DisconnectedDemandInputs>(DisconnectedDemandSituation,
                startGameplay:false,compareRecording:false);
            game.Recording?.Dispose();
            Scenario.Situation.CompareDirect(DisconnectedDemandSituation,inputs,game,"mixed-local-and-disconnected",() =>
            {
                CheckDisconnectedDemand(game,inputs);
                var work=game.PreparedMarchWork;
                return (BitConverter.GetBytes(work.Disconnected),0);
            },validEndReport:false);
        }

        private static void CheckDisconnectedDemand(Duel game,DisconnectedDemandInputs inputs)
        {
            var (core,y)=(inputs.Core,inputs.Y);
            int start=core-13000,local=core+13000;
            var (source,map)=game.StageRouteCut(1,core,y,closed:true);
            // An organic inlet can leave an unbridged mainland crossing.
            // Use a surveyed detached island, verified independently by
            // the coast's land labels and the worker's actual clearance.
            const int nearGoals=2,farGoals=nearGoals+1;
            (int X,int Y) IslandGoals()
            {
                // Select by the survey and footprint alone. The land labels,
                // order decisions and work counters are checked independently.
                Require(map.TryRegion(start,y,out var mainland) && map.TryRegion(local,y,out var nearRegion) &&
                    mainland.Equals(nearRegion),"Missing a common dry region for the local detours");
                foreach(var island in map.Coast.Islands)
                {
                    int x=(island.L+island.R)/2,centre=(island.T+island.B)/2;
                    // A labelled island rectangle may join the mainland. Use
                    // the survey's dry districts to select a separate one.
                    // Coast.Disconnected and the order results are tested below.
                    if(x!=local && map.TryRegion(x,centre,out var remoteRegion) && !mainland.Equals(remoteRegion) &&
                        RidgeConvoy.Clear(map,Hull.Worker,x,centre,x,centre+farGoals-1))
                        return (x,centre);
                }
                throw new InvalidOperationException($"Missing supported detached island goals on {map.Code}");
            }
            var (remote,remoteY)=IslandGoals();
            int nodes=game.MarchGraphSize(1,local,y);
            Require(map.FreePlacement && nodes>Battlefield.SmallGraph,$"Closed march geometry {nodes}, {map.FreePlacement}");
            for(int i=0;i<farGoals;i++)
                Require(map.Coast.Disconnected(start,y,remote,remoteY+i) &&
                    RidgeConvoy.Clear(map,Hull.Worker,remote,remoteY+i,remote,remoteY+i),
                    "Island endpoints must be detached and legal");
            Directive Order(int x,int offset,int index)
            {
                int unit=game.StageScaleActor(1,Hull.Worker,(start,y+index));
                return new Directive(Maneuver.March,unit,x,(x==remote ? remoteY : y)+offset,flags:OrderFlags.Direct);
            }
            int size=RidgeFormation.RegionalMinimum/nearGoals;
            for(int i=0;i<nearGoals;i++)
            {
                Battlefield.ColdRoutes();
                long before=Battlefield.ForwardRows;
                var path=FieldRoute(start,y+i,local,y+i,map);
                long scans=Battlefield.ForwardRows-before;
                Require(path?.Count>1 && scans>0,$"Missing closed detour {local},{y+i}, turns={path?.Count}, scans={scans}");
                size=Math.Max(size,1+(int)(((long)nodes*nodes+scans-1)/scans));
            }
            // Groups visit their latest member first. Place the priced
            // starts last and keep every approach distinct within a group.
            var near=Enumerable.Range(0,size*nearGoals).Select(i=>
                Order(local,i%nearGoals,(size-1-i/nearGoals)*nearGoals+i%nearGoals)).ToArray();
            var far=Enumerable.Range(0,RidgeFormation.RegionalMinimum).Select(i=>Order(remote,i%farGoals,i)).ToArray();
            var mixed=far.Concat(near).ToArray();
            map=game.StageRouteCutReport(1,source);
            var original=game.PreparedMarchWork;
            // Stop at actual admission. Fail on stalled integration and
            // bound retries by the number of turns in this staged graph.
            for(int i=0;i<nodes && !game.Navigation.Tables.Any(t=>t?.Earned==true);i++)
            {
                long guides=game.PreparedMarchWork.Guides;
                game.BeginPreparedMarch(1,near);
                game.EndPreparedMarch();
                Require(game.PreparedMarchWork.Guides>guides,"Closed detour warm-up stalled");
            }
            var warm=game.PreparedMarchWork;
            Require(game.Navigation.Tables.Any(t=>t?.Earned==true) && warm.Guides>original.Guides &&
                warm.SharedBuilds==original.SharedBuilds,$"Missing earned demand {nodes} points, {size} members, {warm.Guides} guides");
            game.BeginPreparedMarch(1,far);
            game.EndPreparedMarch();
            var prior=game.PreparedMarchWork;
            game.BeginPreparedMarch(1,mixed);
            try
            {
                var work=game.PreparedMarchWork;
                Console.WriteLine($"Closed march {prior.Disconnected-warm.Disconnected} denied, "+
                    $"{prior.PortalTests-warm.PortalTests} unused tests, {work.SharedGoals-prior.SharedGoals} selected, "+
                    $"{work.SharedSamples-prior.SharedSamples}/{near.Length} sampled");
                Require(prior.Disconnected-warm.Disconnected==far.Length && work.Disconnected-prior.Disconnected==far.Length &&
                    prior.PortalTests==warm.PortalTests && prior.SharedBuilds==warm.SharedBuilds &&
                    prior.SharedGoals==warm.SharedGoals && prior.NoPath-warm.NoPath==far.Length &&
                    work.SharedGoals-prior.SharedGoals==nearGoals && work.SharedSamples-prior.SharedSamples==near.Length &&
                    work.SharedBuilds-prior.SharedBuilds==1 && work.NoPath-prior.NoPath==far.Length,
                    "Disconnected leaders built a field or displaced eligible detours");
                foreach(var order in mixed)
                {
                    var unit=game.Find(order.Unit)!;
                    Battlefield.ColdRoutes();
                    var path=FieldRoute(unit.X,unit.Y,order.X,order.Y,map);
                    Require((path!=null)==(order.X==local) && game.Apply(1,order)==(path!=null) &&
                        (path==null || game.DeliveredTurns(order.Unit).SequenceEqual(path)),
                        "Closed group changed an order decision or ordered turns");
                }
                Require(game.PreparedMarchWork.Used-prior.Used==mixed.Length,
                    "Closed march bypassed installation or individual denials");
            }
            finally { game.EndPreparedMarch(); }
        }

        internal void CheckMarchSurface(int[] crossing,int[] local,(int X,int Y) deck,
            (int X,int Y) crossingGoal,(int X,int Y) edge,bool fits)
        {
            var saved=reports[0];
            var authority=HostRoute(0);
            var open=TravelFor(0);
            var cut=authority.WithPassages(default);
            var closed=cut.WithDisclosedDeposits(open.DisclosedDeposits);
            var endpoint=new RidgeConvoy.Endpoint();
            foreach(var map in new[]{open,closed,open})
                Require(endpoint.Fits(map,Hull.Worker,deck.X,deck.Y,out bool warm)==(map==open) && !warm,
                    "Changed crossing reused another deck's endpoint");
            RidgeMap.ClearanceLayer Check(RidgeMap layer,int[] pair,(int X,int Y) goal,bool accepted,
                RidgeMap.ClearanceLayer? lastOpen=null,bool stayOnLayer=false)
            {
                var route=stayOnLayer ? TravelFor(0) : StageRouteCutReport(0,layer==closed ? cut : authority);
                Require(route.SameDeposits(layer),"March staging disclosed unobserved deposits");
                var clearance=route.ConvoyWalls(Hull.Worker);
                if(stayOnLayer) Require(clearance==lastOpen,"Unchanged open report lost its clearance layer");
                bool direct=layer==open && accepted;
                bool warm=direct && clearance==lastOpen;
                bool goalFits=goal!=edge || fits;
                Require(RidgeConvoy.Fits(route,Hull.Worker,goal.X,goal.Y)==goalFits,
                    "Closed crossing and blocked tower must distinguish a legal endpoint from a clipped endpoint");
                var orders=pair.Select(id=>new Directive(Maneuver.March,id,goal.X,goal.Y,flags:OrderFlags.Direct)).ToArray();
                var expected=pair.Select(id=>FieldRoute(Find(id)!,goal.X,goal.Y,layer)).ToArray();
                Require(expected.All(path=>direct ? path is {Count:1} : path==null),
                    $"Unexpected exact route at {goal}, openings {layer.OpenMask}, wall {Scale.Wall(Hull.Worker)}");
                var prior=PreparedMarchWork;
                BeginPreparedMarch(0,orders);
                try
                {
                    for(int i=0;i<pair.Length;i++)
                    {
                        Require(Apply(0,orders[i])==accepted && (!accepted ||
                            DeliveredTurns(pair[i]).SequenceEqual(expected[i]!)),"Wrong turns after changing a passage or profile");
                    }
                    var work=PreparedMarchWork;
                    // A closed bridge denies a valid destination during
                    // installation. A hull clipping the staged tower fails
                    // the earlier destination check before installation.
                    int installs=goalFits ? pair.Length : 0;
                    // A closed deck proves the route unusable here. The broad
                    // disconnection proof also needs a divided chart. A channel
                    // offset from the centreline can require an exact search.
                    int separated=layer==closed ? pair.Count(id=>
                    {
                        var start=Find(id)!;
                        return clearance.Portals!.Disconnected(route,start.MapX,start.MapY,goal.X,goal.Y);
                    }) : 0;
                    Require(work.Disconnected-prior.Disconnected==separated &&
                        (separated!=pair.Length || work.Scans==prior.Scans && work.ApproachTests==prior.ApproachTests) &&
                        work.Groups==prior.Groups+1 && work.Prepared==prior.Prepared+pair.Length &&
                        work.Used==prior.Used+installs && work.Stale==prior.Stale &&
                        work.EndpointTests-prior.EndpointTests==(direct && !warm ? 1 : 0) &&
                        work.EndpointHits-prior.EndpointHits==(warm ? 1 : 0) &&
                        work.PreparedFits-prior.PreparedFits==(direct ? pair.Length-1 : pair.Length) &&
                        work.NoPath-prior.NoPath==(accepted ? 0 : pair.Length) &&
                        work.GoalTests-prior.GoalTests==(direct ? 0 : 1) &&
                        work.GoalHits-prior.GoalHits==(direct ? 0 : pair.Length-1),
                        $"March goal {goal} open={layer==open} warm={warm} accepted={accepted} wall={Scale.Wall(Hull.Worker)} " +
                        $"used={work.Used-prior.Used}/{installs} prepared={work.Prepared-prior.Prepared} groups={work.Groups-prior.Groups} " +
                        $"separated={work.Disconnected-prior.Disconnected}/{separated} noPath={work.NoPath-prior.NoPath} " +
                        $"endpoint={work.EndpointTests-prior.EndpointTests}/{work.EndpointHits-prior.EndpointHits}/{work.PreparedFits-prior.PreparedFits} " +
                        $"goal={work.GoalTests-prior.GoalTests}/{work.GoalHits-prior.GoalHits} stale={work.Stale-prior.Stale}");
                }
                finally { EndPreparedMarch(); }
                if(accepted) foreach(int id in pair)
                    Require(Apply(0,new Directive(Maneuver.Stop,id)),"Reset changed passage order");
                return clearance;
            }
            try
            {
                var firstOpen=Check(open,crossing,crossingGoal,true);
                Check(closed,crossing,crossingGoal,false);
                // A closed plan uses its own proof without replacing the
                // last direct answer. Reopening can republish a seat's
                // projection, so a hit requires the same immutable layer.
                var reopened=Check(open,crossing,crossingGoal,true,lastOpen:firstOpen);
                Check(open,crossing,crossingGoal,true,lastOpen:reopened,stayOnLayer:true);
                Check(open,local,edge,fits);
            }
            finally { reports[0]=saved; RefreshTravelDeposits(0); }
        }

        internal void CheckBlockedMarchSlide(int id,(int X,int Y) edge)
        {
            StageReach(id,edge);
            var worker=Find(id)!;
            double stride=(double)worker.Speed/Rate;
            var blocked=(X:edge.X+Scale.Wall(worker.Kind),Y:edge.Y);
            var clear=(X:edge.X,Y:edge.Y+Scale.Wall(worker.Kind));
            double x=edge.X,y=edge.Y+.0005;

            // Stage an already active path against the tower. Defer the retry
            // for one tick so both controls reach the ordinary axial fallback.
            void Stage((int X,int Y) next,(int X,int Y) goal,bool defer)
            {
                using var edit=new Scenario.Edit(this);
                worker.X=x;
                worker.Y=y;
                (worker.TargetX,worker.TargetY)=goal;
                worker.State=Work.Move;
                worker.Flags=OrderFlags.Direct|OrderFlags.Exact;
                worker.Retry=defer ? Tick+Rate : Tick;
                worker.Stalled=0;
                var turns=new Path();
                if(next!=goal) turns.Push(goal);
                turns.Push(next);
                worker.SetPath(turns);
            }

            // Check the owner actually knows the wall and its near side is
            // open. The tiny Y error is a continuous position, under one µm.
            foreach(var map in new[]{CurrentPassages,TravelFor(worker.Seat)})
                Require(RidgeConvoy.Fits(map,worker.Kind,edge.X,edge.Y) &&
                    !RidgeConvoy.Fits(map,worker.Kind,blocked.X,blocked.Y) &&
                    !RidgeConvoy.Clear(map,worker.Kind,x,y,x+stride/2,y) &&
                    RidgeConvoy.Clear(map,worker.Kind,x,y,clear.X,clear.Y),
                    "The axial control needs a known, solid face and an open side.");

            Stage(blocked,blocked,defer:true);
            Step();
            Require(worker.X==x && worker.Y==y && worker.Stalled>0 && worker.Path is {Count:1},
                "A fractional axial residual counted as progress against the tower.");

            var corner=(X:blocked.X,Y:clear.Y);
            double glancingY=y+stride*(corner.Y-y)/Battlefield.Length(corner.X-x,corner.Y-y);
            Stage(corner,clear,defer:true);
            Step();
            Require(worker.X==x && worker.Y>y && Math.Abs(worker.Y-glancingY)<.000001 &&
                worker.Path is {Count:2} && worker.State==Work.Move && worker.Stalled==0,
                "A clear axial slide failed to move or consumed the obstructed turn.");

            Stage(blocked,blocked,defer:false);
            using(var edit=new Scenario.Edit(this)) worker.Flags=OrderFlags.None;
            Step();
            Require(!worker.RouteHeld,"An automatic move acquired a player waypoint.");

            Stage(blocked,blocked,defer:false);
            Step();
            var report=View(worker.Seat).ReportedContact(id);
            Require(report is {State:Work.Blocked,RouteHeld:true,Standby:Standby.NoLane} &&
                (report.TargetX,report.TargetY)==blocked && worker.X==x && worker.Y==y &&
                worker.Path is not {Count:>0},"The known impossible final leg lost its held intent.");
        }

        internal void CheckRouteLease(Directive[] orders)
        {
            foreach(var order in orders) Scenario.Order(this,0,new Directive(Maneuver.Stop,order.Unit));
            long prepared=PreparedMarchWork.Prepared;
            BeginPreparedMarch(0,orders.AsSpan(0,1));
            EndPreparedMarch();
            Require(PreparedMarchWork.Prepared==prepared,"A singleton allocated a group");
            // A straight leg can complete without the corner search. Publish
            // the blocker for this refusal so the group must lease that search.
            var first=orders[0];
            var u=Find(first.Unit)!;
            var old=reports[0];
            var map=HostRoute(0);
            var site=new RidgeSite(u.Id,0,Hull.Tower,(first.X+u.MapX)/2,first.Y,scale:map.Scale);
            var changed=map.WithSites(map.Structures.Append(site).ToArray(),map.Supports);
            try
            {
                StageRouteCutReport(0,changed);
                using var held=new Battlefield.RouteStorage.Lease(Navigation);
                RequireOwnedRoute(()=>BeginPreparedMarch(0,orders),"Prepared march");
            }
            finally { reports[0]=old; RefreshTravelDeposits(0); }
            BeginPreparedMarch(0,orders);
            try
            {
                bool refused=false;
                try { BeginPreparedMarch(0,orders); }
                catch(InvalidOperationException) { refused=true; }
                Require(refused,"Overlapping route batch accepted");
                long stale=PreparedMarchWork.Stale;
                try
                {
                    StageRouteCutReport(0,changed);
                    var priorPath=FieldRoute(u,first.X,first.Y,map);
                    var expected=FieldRoute(u,first.X,first.Y,changed);
                    Require(priorPath!=null && (expected==null || !expected.SequenceEqual(priorPath)),
                        "Obstruction failed to distinguish the stale route");
                    Require(Apply(0,first)==(expected!=null) && PreparedMarchWork.Stale==stale+1 &&
                        (expected==null || u.Path!.SequenceEqual(expected)),
                        "New obstruction admitted an old turn range");
                }
                finally { reports[0]=old; RefreshTravelDeposits(0); }
                var b=Find(orders[1].Unit)!;
                ulong prior=b.Generation;
                Require(units.Remove(b),"Could not detach march actor");
                units.Add(b);
                Require(b.Generation!=prior && Apply(0,orders[1]) && PreparedMarchWork.Stale==stale+2,
                    "A retired identity reused a prepared route");
            }
            finally { EndPreparedMarch(); }
            Scenario.Order(this,0,new Directive(Maneuver.Stop,orders[0].Unit));
            long used=PreparedMarchWork.Used;
            Require(Apply(0,orders[0]) && PreparedMarchWork.Used==used,"Retired march range remained readable");
        }

        private static void RequireOwnedRoute(Action search,string label)
        {
            try { search(); }
            catch(InvalidOperationException ex) when(ex.Message=="A route search still owns the match columns.") { return; }
            throw new InvalidOperationException(label+" silently used detached route storage");
        }

        [ThreadStatic] private static int berthSites,berthPlans,berthBodies;
        partial void BerthSiteVisited() => ++berthSites;
        partial void BerthPlanVisited() => ++berthPlans;
        partial void BerthBodyVisited() => ++berthBodies;

        internal int StageBerthLoad(int id)
        {
            var boat=Find(id)!;
            // This is a staged, already collected payload. Preserve the
            // real source ID even if the return begins outside fresh sight.
            boat.LoadNode=Enumerable.Range(layout.DrySites,layout.SiteTotal-layout.DrySites)
                .Where(i=>layout.WetNode(i) && layout.Active(Config,i) && layout.TrySite(i,out _))
                .OrderBy(i=>Distance2(boat,layout.Site(i).X,layout.Site(i).Y)).First();
            MarkStagedFixture();
            return boat.LoadNode;
        }

        internal void CheckBerthOrder(int id,int node,int dock,bool scan)
        {
            var boat=Find(id)!;
            var team=units.ForSeat(boat.Seat);
            berthSites=berthPlans=berthBodies=0;
            Require(Apply(boat.Seat,new Directive(Maneuver.Gather,id,node)) && boat.Receiver==dock &&
                boat.Path is { Count:>0 } && berthSites==team.Sites.Count &&
                berthPlans==(scan ? team.Actors.Count : 1) &&
                (scan ? berthBodies==units.Count : berthBodies>0 && berthBodies<units.Count),
                $"Berth work (scan={scan}), sites={berthSites}, plans={berthPlans}, bodies={berthBodies}/{units.Count}");
        }

        internal byte[] CheckBerthChanges(int id,int dock,ShoreSite site)
        {
            using var evidence=new MemoryStream();
            using var writer=new BinaryWriter(evidence);
            void Check(bool actual,bool expected,string failure)
            {
                writer.Write(actual);
                Require(actual==expected,failure);
            }

            var ship=Find(id)!;
            var pier=Find(dock)!;
            int seat=ship.Seat;
            ReleaseTask(ship);
            var remote=layout.Coast!.Shoals[^1];
            var owner=RidgeAdd(seat,Hull.Skimmer,remote);
            bool Occupied() => OccupiedBerth(ship,dock,site);
            Check(Occupied(),false,"Unassigned boat claimed a berth");
            owner.Returning=true;
            owner.Receiver=dock;
            Check(Occupied(),true,"Remote reservation was ignored");
            Check(BlockedApproach(site,ship),false,"Remote reservation blocked inbound");
            owner.Receiver=ship.Id;
            Check(Occupied(),false,"Retarget kept the old berth");
            owner.Receiver=dock;
            Check(Occupied(),true,"Lost repeated claim");
            owner.Receiver=-1;
            Check(Occupied(),false,"Release without movement left a claim");
            int spacing=site.Marine.Separation;
            // Extend away from the berth. With an oblique lip, always
            // adding X can put this witness inside the projected lane.
            int sign=site.Exit.X<site.Berth.X ? -1 : 1;
            owner.X=site.Exit.X+sign*spacing;
            owner.Y=site.Exit.Y;
            Check(Occupied(),false,"Exact hull spacing occupied the slip");
            owner.X-=sign*.25;
            Check(Occupied(),true,"Rounded position hid a sub-millimetre intrusion");
            owner.Receiver=dock;
            Check(Occupied(),true,"Near inbound claim missed");
            Check(BlockedApproach(site,ship),true,"Near inbound claim did not block approach");
            owner.Health=0;
            Check(Occupied(),false,"Dead hull occupied the berth");
            Check(BerthClaimed(ship,dock),false,"Dead hull kept a berth claim");
            Check(BlockedApproach(site,ship),false,"Dead hull blocked the approach");
            units.Remove(owner);
            ship.X=ship.TargetX=remote.X;
            ship.Y=ship.TargetY=remote.Y;
            Check(SeaLaunch(pier,site),true,"Empty approach did not admit a launch");
            Check(Departure(pier,site,out var parking),true,"Missing open departure");
            Require(parking!=site.Exit,"Open departure stopped at the exit");
            writer.Write(parking.X);
            writer.Write(parking.Y);
            var other=RidgeAdd(1-seat,Hull.Ferry,site.At(site.Pier.ExitDistance+spacing-1));
            Check(RidgeVisible(seat,other),false,"Foreign hull was disclosed early");
            Check(Occupied(),false,"Undisclosed hull influenced planning");
            Check(SeaLaunch(pier,site),false,"Physical launch ignored an undisclosed hull");
            ship.X=site.Exit.X;
            ship.Y=site.Exit.Y;
            Check(RidgeVisible(seat,other),true,"Nearby foreign hull remained undisclosed");
            Check(Occupied(),true,"Disclosed hull did not block the approach");
            other.X=remote.X;
            other.Y=remote.Y;
            other.Receiver=dock;
            other.Returning=true;
            other.TargetX=parking.X;
            other.TargetY=parking.Y;
            ship.X=remote.X;
            ship.Y=remote.Y;
            Check(Occupied(),false,"Foreign receiver leaked into a berth choice");
            Check(Departure(pier,site,out var goal),true,"Foreign claim prevented departure");
            Require(goal==parking,"Foreign destination changed the berth choice");
            writer.Write(goal.X);
            writer.Write(goal.Y);
            ship.TargetX=parking.X;
            ship.TargetY=parking.Y;
            Check(Departure(pier,site,out goal),true,"Owner's parking claim prevented departure");
            Require(goal!=parking,"Owner's parking claim was ignored");
            writer.Write(goal.X);
            writer.Write(goal.Y);
            writer.Flush();
            return evidence.ToArray();
        }

        internal void CheckSkimmerRoute(int id,int dock,ShoreSite slip)
        {
            var boat=Find(id)!;
            var map=View(boat.Seat).Layout;
            Path? Preview(int seat) =>
                RidgeFleet.Route(map,boat.MapX,boat.MapY,slip.Berth.X,slip.Berth.Y,seat);
            SkimReturn(boat);
            Require(boat.Receiver==dock && boat.Path!=null && boat.Path.SequenceEqual(new[]{slip.Exit,slip.Berth}),
                "Skimmer lost its final straight approach");
            using(var held=new Battlefield.RouteStorage.Lease(Navigation))
            {
                Require(Preview(0)!.SequenceEqual(boat.Path!) && Preview(1)==null,"Changed dock permissions or turns");
                RequireOwnedRoute(()=>SkimReturn(boat),"Skimmer");
            }
        }

        internal (int X,int Y)[] DeliveredTurns(int id)=>Find(id)!.Path!.ToArray();

        internal void CheckDeliveryRoutes(int id,(int X,int Y) goal)
        {
            var worker=Find(id)!;
            int seat=worker.Seat,node=HomeNode(homePads[seat]);
            var here=(X:worker.MapX,Y:worker.MapY);
            var map=PassagePlan(worker,here.X,here.Y);
            var report=View(seat);
            var before=MatchRecording.Fingerprint(this);
            var live=new RuleQuery(this,seat);
            var preview=new RuleQuery(report);
            var contact=HarvestContact(worker);
            Path? Receiver()
            {
                if(!TryReceiver(worker,node,SlotCount/2,here.X,here.Y,out int site,out var dest,out var path,out double distance))
                    return null;
                Require(site>0 && path!=null && path.Last()==dest &&
                    distance==RidgeStanding.RouteLength(here.X,here.Y,path),"Changed delivery choice or route price");
                return path;
            }

            // A straight chute entry exercises the turn scratch independently
            // of any corner search. Three consecutive points run north.
            int radius=Scale.Gap(Hull.Sifter,Hull.Thimble);
            var source=new Contact(Scale){Seat=seat,Kind=Hull.Sifter,
                X=here.X,Y=here.Y-((int)Math.Ceiling(Math.Sqrt(2)*radius)+2)};
            var carrier=new Contact(Scale){Seat=seat,Kind=Hull.Thimble,X=here.X,Y=here.Y+1};
            var chute=RidgeConvoy.Door(new RidgeSite(source),carrier.Kind,3);
            Path? Enter(RidgeHarvestFacts facts) => facts.Approach(map,carrier,source,null,chute.X,chute.Y);
            var haul=HarvestFacts(seat);
            var shown=new RidgeHarvestFacts(report);
            var route=Receiver();
            Require(route is {Count:>1} && route.SequenceEqual(FieldRoute(here.X,here.Y,
                route.Last().X,route.Last().Y,map)!),"Receiver lost the ordered path around the cut");
            var delivery=Enter(haul);
            Require(delivery!=null && delivery.SequenceEqual(new[]{here,chute}),"Reversed or lost chute arrival");
            var across=live.WorkerRoute(map,contact,goal.X,goal.Y);
            Require(across is {Count:>1} && SafeTripFrom(worker,here,goal)==
                SafeTrip(worker,map.Route(here.X,here.Y,goal.X,goal.Y),here.X,here.Y),"Standing safety changed");

            // Every live consumer must actually acquire this match's columns.
            // A preview can run even when the match has an outstanding reader.
            using(var held=new Battlefield.RouteStorage.Lease(Navigation))
            {
                RequireOwnedRoute(()=>Receiver(),"Receiver");
                RequireOwnedRoute(()=>SafeTripFrom(worker,here,goal),"Standing");
                RequireOwnedRoute(()=>live.WorkerRoute(map,contact,goal.X,goal.Y),"Rule");
                RequireOwnedRoute(()=>haul.Approach(map,contact,null,haul.Departure(contact),goal.X,goal.Y),"Haul");
                RequireOwnedRoute(()=>Enter(haul),"Chute");
                Require(preview.WorkerRoute(map,contact,goal.X,goal.Y)!.SequenceEqual(across!) &&
                    shown.Approach(map,contact,null,shown.Departure(contact),goal.X,goal.Y)!.SequenceEqual(across!) &&
                    Enter(shown)!.SequenceEqual(delivery!),"Detached routes borrowed or changed live turns");
            }
            Require(Receiver()!.SequenceEqual(route!) && MatchRecording.Fingerprint(this).SequenceEqual(before),
                "Pricing a trip changed the active order or simulation state");
        }
    }

    public static partial class Battlefield
    {
        [ThreadStatic] internal static Action<Turn[],bool>? ObserveTraffic;
        static partial void TrafficTurns(ReadOnlySpan<Turn> points,bool reused) =>
            ObserveTraffic?.Invoke(points.ToArray(),reused);
        internal sealed partial class SectorField
        {
            internal ReadOnlySpan<uint> SelectionWords=>selection.Span;
        }

        internal const double RouteDiscount=Discount;

        // Independent byte budget for the last complete 16-row group.
        // Use the runtime layout, including padding, on each test target.
        internal static int IncomingRoom(int count)
        {
            int bytes=System.Runtime.InteropServices.MemoryMarshal.AsBytes(new Corner[count].AsSpan()).Length;
            bytes-=System.Runtime.InteropServices.MemoryMarshal.AsBytes(new PendingTurn[count].AsSpan()).Length;
            int rows=0;
            while(rows<CornerRows.Limit && (rows+16)*sizeof(ushort)+(rows/16+1)*sizeof(uint)<=bytes) rows+=16;
            return rows;
        }

        [ThreadStatic] internal static long FlowVisits,FlowBounds,FlowSettled,FlowRelaxed,FlowIncoming,FlowIndex,FlowMasks;
        static partial void FlowBuilt(FlowWork work)
        {
            FlowVisits+=work.Visits;
            FlowBounds+=work.Bounds;
            FlowSettled+=work.Settled;
            FlowRelaxed+=work.Relaxed;
            FlowIncoming+=work.Incoming;
            FlowIndex+=work.IndexRows;
            FlowMasks+=work.MaskWords;
        }
        [ThreadStatic] internal static long ForwardRows,FieldCuts,SuffixCuts,CutRows,RemovedRows,ProofRows;
        static partial void ForwardProof(int rows)=>ProofRows+=rows;
        [ThreadStatic] internal static int RemappedTurns;
        static partial void RemappedTurn(int before,int after)
        {
            if(before!=after) RemappedTurns++;
        }
        static partial void ForwardCut(int before,int after,bool integrated)
        {
            if(integrated) FieldCuts++; else SuffixCuts++;
            CutRows+=before-1;
            RemovedRows+=before-after;
        }
        static partial void ForwardScans(int scans)=>ForwardRows+=scans;
        [ThreadStatic] internal static int RouteCopies,RouteBuilds,RouteUses;
        [ThreadStatic] internal static int SectorBuilds,SectorUses,PortalCount;
        static partial void PortalVisits(int visits) => PortalCount+=visits;
        [ThreadStatic] internal static int TileBuilds,TileQueries,RejectedTiles,VisitedTurns,TotalTurns;
        [ThreadStatic] internal static int TileWork;
        static partial void TileBuild(int points,int occupied)
        {
            TileBuilds++;
            TileWork+=2*points+occupied;
        }
        static partial void TileScan(int occupied,int accepted,int visited,int total)
        {
            TileQueries++;
            TileWork+=occupied+visited;
            RejectedTiles+=occupied-accepted;
            VisitedTurns+=visited;
            TotalTurns+=total;
        }
        [ThreadStatic] internal static int CompiledPortals,DirectPortals;
        static partial void BridgeCandidates(bool compiled)
        {
            if(compiled) CompiledPortals++;
            else DirectPortals++;
        }
        static partial void SectorWork(bool built)
        {
            if(built) SectorBuilds++;
            else SectorUses++;
        }
        static partial void RouteCopied() => RouteCopies++;
        static partial void RouteGuided(bool built)
        {
            if(built) RouteBuilds++;
            RouteUses++;
        }
        internal static void ColdRoutes()
        {
            recent=null;
            RemappedTurns=0;
            FieldCuts=SuffixCuts=CutRows=RemovedRows=ProofRows=0;
            RouteCopies=RouteBuilds=RouteUses=0;
            SectorBuilds=SectorUses=PortalCount=0;
            CompiledPortals=DirectPortals=0;
            TileWork=TileBuilds=TileQueries=RejectedTiles=VisitedTurns=TotalTurns=0;
        }
    }
}

internal sealed class SharedRouteChecks
{
    // Discovery runs during preflight. Only a body that uses the shared
    // course needs a survey. Every isolated worker owns its own instances.
    private readonly Lazy<RidgeMap> survey=new(()=>RidgeMap.Reference.WithSites(Array.Empty<RidgeSite>()));
    private readonly Lazy<(int X,int Y)> center;
    private RidgeMap Map=>survey.Value;
    private int X=>center.Value.X;
    private int Y=>center.Value.Y;

    private const int CourseHalfSpan=7500; // The farthest slalom start is 7100 mm away.

    private SharedRouteChecks() => center=new(()=>CourseCenter(Map));

    // Keep the complete course on the reference survey. Find physical
    // support in world space without consulting a route or graph result.
    internal static (int X,int Y) CourseCenter(RidgeMap map,Func<int,int,bool>? supports=null)
    {
        const int halfMarch=13000,slalomDepth=4600;
        // The threshold and invalidation fixtures count the turns of their
        // own obstacles. Keep surveyed portals and shore turns outside the
        // walls for both clearance profiles used by these fixtures.
        var natural=new HashSet<(int X,int Y)>();
        for(int half=0;half<=1;half++)
        {
            natural.UnionWith(map.RiverCorners(half,half));
            int pad=half+Battlefield.CornerPad;
            foreach(var p in map.Coast.RouteTurns)
                if(p.Side<=0) natural.Add((p.X+p.SX*pad,p.Y+p.SY*pad));
        }
        const int northBypass=40008,southBypass=35008;
        int pitch=RidgeMap.ReliefPitch;
        int left=OriginX-map.LandMargin+halfMarch,right=OriginX+map.LandMargin-halfMarch;
        int top=map.ShelfTop+northBypass,bottom=map.Bottom-southBypass;
        int workers=0,slaloms=0;
        bool Supported(int x,int y,int tx,int ty,int hx,int hy)=>
            map.GroundPassage(x,y,tx,ty,hx,hy) && map.RiverClear(x,y,tx,ty,hx,hy) &&
            map.Coast.CutsClear(x,y,tx,ty,hx,hy);
        for(int offset=0;offset<=Math.Max(-top,bottom);offset+=pitch)
        foreach(int y in offset==0 ? new[]{0} : new[]{-offset,offset})
        {
            if(y<top || y>bottom) continue;
            for(int x=left;x<=right;x+=pitch)
            {
                if(!RidgeConvoy.Clear(map,Hull.Worker,x-halfMarch,y,x+halfMarch,y)) continue;
                workers++;
                if(!Supported(x-CourseHalfSpan,y,x+CourseHalfSpan,y,0,slalomDepth)) continue;
                slaloms++;
                if(!Supported(x,y-northBypass,x,y+southBypass,128,0)) continue;
                if(natural.Any(p=>Math.Abs(p.X-x)<CourseHalfSpan && Math.Abs(p.Y-y)<CourseHalfSpan)) continue;
                if(supports!=null && !supports(x,y)) continue;
                return (x,y);
            }
        }
        throw new InvalidOperationException($"Missing shared worker course on {map.Code}: " +
            $"{workers} clear worker sweeps, {slaloms} with slalom, none with a clear bypass and isolated turns");
    }

    private static int GradedEdge(RidgeMap map)
    {
        for(int distance=Bank;distance<map.LandMargin-6000;distance+=RidgeMap.ReliefPitch)
        {
            int x=OriginX-distance;
            if(map.GroundPassage(x-6000,0,x-1000,0,0,0) &&
                !map.GroundPassage(x-6000,0,x-1000,0,0,0,0) &&
                map.RiverClear(x-6000,0,x-1000,0) && map.Coast.CutsClear(x-6000,0,x-1000,0,0,0)) return x;
        }
        throw new InvalidOperationException($"Missing supported nonflat edge on {map.Code}");
    }

    // These staged courses exercise an exact number of turns on the live
    // survey. The generated shore and deck turns are independent of the
    // course. Enclose the course with real walls, each extending beyond
    // the survey so none of its own corners becomes a route candidate.
    // The ordinary map still supplies grade, tree and water clearance.
    private Box[] LocalCourse(RidgeMap map,IEnumerable<Box> obstacles)
    {
        const int span=CourseHalfSpan;
        int left=OriginX-map.Margin,right=OriginX+map.Margin;
        Box[] border={
            (left,map.Top,X-span,map.Bottom),(X+span,map.Top,right,map.Bottom),
            (left,map.Top,right,Y-span),(left,Y+span,right,map.Bottom)
        };
        return obstacles.Concat(border).ToArray();
    }

    internal static void Run() => Checks.RunFamilies("SHARED_ROUTE");

    private sealed record RouteCase(Action Body,bool Detached)
    {
        internal void Run()
        {
            Battlefield.ColdRoutes();
            try
            {
                if(Detached) Scenario.Isolated(Body,observeRecording:true);
                else Body();
            }
            finally { Battlefield.ColdRoutes(); }
        }
    }

    private static Checks.Family Case(Action body,bool detached=false) =>
        new(body.Method.Name,new RouteCase(body,detached).Run);

    internal static IEnumerable<Checks.Family> Families() => new SharedRouteChecks().Cases();

    private void BoundedTrail() => Battlefield.CheckBoundedTrail(Map);

    private IEnumerable<Checks.Family> Cases()
    {
        yield return Case(BoundedTrail);
        yield return Case(GuideEligibility,detached:true);
        yield return Case(ForeignDirectory,detached:true);
        yield return Case(PortalPrices,detached:true);
        yield return Case(PricedExits,detached:true);
        yield return Case(Batches);
        yield return Case(Sectors);
        yield return Case(TileCorridors,detached:true);
        yield return Case(Invalidation);
        yield return Case(Passages);
        yield return Case(DuelChecks.BridgeMarch);
        yield return Case(DuelChecks.MovementProfiles);
        yield return Case(DuelChecks.ShoreRain);
        yield return Case(OwnedRoutes,detached:true);
        yield return Case(DuelChecks.RecordedScoutMarch,detached:true);
        yield return Case(DuelChecks.PreparedMarchOrders,detached:true);
        yield return Case(MarchGroups,detached:true);
        yield return Case(RetainedGuides,detached:true);
        yield return Case(DuelChecks.WatchFields,detached:true);
        yield return Case(Duel.DisconnectedDemand,detached:true);
        yield return Case(DuelChecks.JoinedMarch,detached:true);
        yield return Case(DuelChecks.GroundSweepRanks,detached:true);
        yield return Case(DuelChecks.MarchRevisions,detached:true);
        yield return Case(DuelChecks.OwnedSkimmerRoute,detached:true);
        yield return Case(DuelChecks.BerthOrders);
        yield return Case(DuelChecks.ScoutApproaches,detached:true);
        yield return Case(DuelChecks.AuthoredScoutApproach);
        yield return Case(WorkerApproaches,detached:true);
        yield return Case(ChangingTraffic,detached:true);
    }

    // Freeze the bodies and recorder scopes of the original Run independently
    // of their registration labels and execution order.
    internal static void ValidateCoverage(Checks.Family[] cases) =>
        new SharedRouteChecks().CheckBodies(cases);

    private void CheckBodies(Checks.Family[] cases)
    {
        Action[] managed = { BoundedTrail,Batches,Sectors,Invalidation,Passages,
            DuelChecks.BridgeMarch,DuelChecks.MovementProfiles,DuelChecks.ShoreRain,DuelChecks.BerthOrders,
            DuelChecks.AuthoredScoutApproach };
        Action[] detached = { GuideEligibility,ForeignDirectory,PortalPrices,PricedExits,TileCorridors,
            OwnedRoutes,DuelChecks.RecordedScoutMarch,DuelChecks.PreparedMarchOrders,MarchGroups,RetainedGuides,
            DuelChecks.WatchFields,Duel.DisconnectedDemand,DuelChecks.JoinedMarch,DuelChecks.GroundSweepRanks,
            DuelChecks.MarchRevisions,DuelChecks.OwnedSkimmerRoute,DuelChecks.ScoutApproaches,WorkerApproaches,ChangingTraffic };
        Verify(managed,false);
        Verify(detached,true);

        void Verify(Action[] expected,bool detachedScope)
        {
            foreach(var body in expected)
            {
                // Discovery makes a fresh course owner. Only this sealed, parameterless
                // owner can differ between two instances of the same test method.
                bool Same(Action test)=>test==body || (body.Target is SharedRouteChecks &&
                    test.Target is SharedRouteChecks && test.Method==body.Method);
                var matches=cases.Where(item=>Same(item.Test) || item.Test.Target is RouteCase wrapped &&
                    item.Test==wrapped.Run && Same(wrapped.Body)).ToArray();
                if(matches.Length!=1 || matches[0].Test.Target is not RouteCase route || route.Detached!=detachedScope)
                    throw new InvalidDataException("SHARED_ROUTE coverage requires one original " + body.Method.Name +
                        " with its original recorder scope.");
            }
        }
    }

    internal static void CheckDiscoveryCoverage(Checks.Family[] cases)
    {
        static void Reject(Checks.Family[] invalid)
        {
            try { ValidateCoverage(invalid); }
            catch(InvalidDataException) { return; }
            throw new InvalidDataException("Incomplete SHARED_ROUTE coverage accepted.");
        }

        var authored = cases.Single(item=>item.Test.Target is RouteCase goal && goal.Body==DuelChecks.AuthoredScoutApproach);
        Reject(cases.Where(item=>item!=authored).ToArray());
        Reject(cases.Append(authored).ToArray());
        var original = cases.Single(item=>item.Test.Target is RouteCase route && route.Body==DuelChecks.BerthOrders);
        var body=(RouteCase)original.Test.Target!;
        Reject(cases.Where(item=>item!=original).ToArray());
        Reject(cases.Append(original with { Name="Repeated.Body" }).ToArray());
        Reject(cases.Append(new Checks.Family("Unwrapped",body.Body)).ToArray());
        Reject(cases.Select(item=>item==original ? item with { Test=()=>{ } } : item).ToArray());
        var wrongScope=body with { Detached=true };
        Reject(cases.Select(item=>item==original ? item with { Test=wrongScope.Run } : item).ToArray());
        ValidateCoverage(cases.Reverse().Select((item,i)=>item with { Name=$"Equivalent.{i}" })
            .Append(new Checks.Family("Added",()=>{ })).ToArray());
    }

    // No previous edges, paths or distance fields can help the reference.
    // Mutate every returned path as a mover would, including on a cache hit.
    private static (long Cold,long Warm) Pair(string label,int count,Func<int,Path?> query)
    {
        long start=Battlefield.ForwardRows;
        var expected=new Path?[count];
        for(int i=0;i<count;i++)
        {
            Battlefield.ColdRoutes();
            expected[i]=query(i);
        }
        Battlefield.ColdRoutes();
        long cut=Battlefield.ForwardRows;
        for(int i=0;i<count;i++)
        {
            var actual=query(i);
            Require(expected[i] is { } path ? actual!=null && actual.SequenceEqual(path) : actual==null,
                $"Changed ordered path for {label} request {i}");
            actual?.Clear();
        }
        return (cut-start,Battlefield.ForwardRows-cut);
    }

    // A frozen group already has a matching goal before eligibility is
    // known. A small graph or extreme start must not arm an unused field,
    // charge it with unrelated work, or remember the ineligible path.
    private void GuideEligibility()
    {
        var map=Map;
        var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
        var box=(X-20,Y-20,X+20,Y+20);
        int tx=X+100,ty=Y;
        // Deliberately repeat the same obstacle to cross the graph gate
        // without changing the exact route. One box yields four turns.
        int boxes=Battlefield.SmallGraph/4;
        bool Lane(int repeats,bool eligible)
        {
            var walls=LocalCourse(map,Enumerable.Repeat(box,repeats));
            var layer=new RidgeMap.ClearanceLayer(map,-1,0,0,walls);
            using var held=new Battlefield.RouteStorage.Lease(game.Navigation);
            var lane=new Duel.RouteBatch.Lane();
            var graph=Battlefield.MarchGraph(game,map,layer,tx,ty,lane)!;
            Require(graph.Prepared==1+4*repeats && (graph.Prepared>Battlefield.SmallGraph)==eligible,
                $"Expected {1+4*repeats} turns at ({X},{Y}), got {graph.Prepared}. " +
                string.Join(" ",graph.Corners.Span.Slice(1,graph.Prepared-1).ToArray()
                    .Select(p=>(p.X-X,p.Y-Y)).Distinct()));
            lane.Bind(game,graph);
            lane.BeginGroup();
            lane.Goal.Reset(tx,ty,default);
            lane.Field.Reset();
            Battlefield.ColdRoutes();
            lane.Remaining=2;
            for(int i=0;i<2;i++)
            {
                var path=Battlefield.Route(X-100-i,Y,tx,ty,null,map,walls,halfX:0,halfY:0,
                    index:layer.Index,batch:lane,land:layer);
                Require(path!=null && path.Count>1 && path.Peek()==(X-28,Y-28),"Frozen fork lost its exact turns");
                lane.Remaining--;
                lane.Samples++;
                if(!eligible) Require(!lane.Goal.HasSuffixes && !lane.Goal.Learned && lane.Field.Landmark==null &&
                    Battlefield.ProofRows==0 && Battlefield.CutRows==0,
                    "Small graph paid for an unused proof");
            }
            return lane.Work.Scans>0 && lane.Field.Integrated==eligible &&
                Battlefield.SectorBuilds==(eligible ? 1 : 0) && (lane.Goal.Scans>0)==eligible;
        }
        bool small=Lane(boxes-1,false),large=Lane(boxes,true);

        var repeated=LocalCourse(map,Enumerable.Repeat(box,boxes));
        Path? Travel(double x)=>Battlefield.Route(x,Y,tx,ty,null,map,repeated,halfX:0,halfY:0);
        Battlefield.ColdRoutes();
        for(int i=0;i<64;i++) Travel(X-100-i);
        Require(Battlefield.RouteBuilds==1 && Battlefield.RouteUses>1,"Missing warm eligible fork");
        int uses=Battlefield.RouteUses,copies=Battlefield.RouteCopies;
        double extreme=-(double)(1L<<55);
        long before=Battlefield.ForwardRows;
        var first=Travel(extreme);
        long middle=Battlefield.ForwardRows;
        var second=Travel(extreme);
        // The deliberately out-of-survey start is beyond the enclosing
        // wall. Both uncached exact searches must prove it unreachable.
        bool exact=first==null && second==null && middle>before &&
            Battlefield.ForwardRows-middle==middle-before && Battlefield.RouteUses==uses &&
            Battlefield.RouteCopies==copies;
        Require(small && large && exact,
            $"Shared eligibility guard failed: small={small}, large={large}, extreme={exact}, hits={Battlefield.RouteCopies-copies}");
    }

    private static Battlefield.TurnTiles StageDirectory(RidgeMap board,Battlefield.Turn[] turns)
    {
        var storage=new Duel.RouteColumn<Battlefield.Turn>();
        turns.AsSpan().CopyTo(storage.Reserve(null,turns.Length));
        var directory=new Battlefield.TurnTiles(storage);
        directory.Bind(null,board,turns.Length);
        return directory;
    }

    // Deliberately stale same-size directory. The wrong bounds hide A's
    // cheaper exit through C and leave its previous 1+sqrt(37) via B.
    private void ForeignDirectory()
    {
        var board=Map;
        int x=OriginX-board.Margin,y=board.Top;
        var goal=new Battlefield.Turn(x,y,0);
        var valid=new[] {goal,new Battlefield.Turn(x,y+1,1),new Battlefield.Turn(x+5,y,2),
            new Battlefield.Turn(x+6,y,3)};
        var stale=valid.ToArray();
        stale[3]=new Battlefield.Turn(x+(2<<RidgeTileRanges.Shift),y,3);
        var scratch=new Battlefield.Corner[valid.Length];
        var distance=new double[valid.Length];
        var next=new ushort[valid.Length];
        static bool Exit(int a,int b,double ax,double ay,int bx,int by)=>
            (a==1 || a==2) && b==0 || a==3 && (b==1 || b==2);
        var current=StageDirectory(board,valid);
        var wrong=StageDirectory(board,stale);
        Require(current.Ready && wrong.Ranges.Length>current.Ranges.Length,"Missing cross-tile exit witness");

        // The raster owns exactly the closed survey at zero clearance.
        // Independent floor division locates each witness, including the
        // clipped last column and row and negative absolute coordinates.
        var raster=new Battlefield.TurnTiles.Raster(board);
        int right=OriginX+board.Margin,bottom=board.Bottom;
        const long side=1L<<RidgeTileRanges.Shift;
        long columns=((long)right-x)/side+1,rows=((long)bottom-y)/side+1;
        Require(x<0 && y<0 && right>0 && bottom>0 && raster.Cells==columns*rows,
            $"Survey raster lost its exact bounds or negative witness: {raster.Cells} cells for {columns}x{rows}");
        int lastX=(int)(x+(columns-1)*side),lastY=(int)(y+(rows-1)*side);
        Require(raster.Cell(x,y).Index==0 && raster.Cell(right,bottom).Index==raster.Cells-1,
            "Survey corners missed the first or last tile");
        foreach(var (px,py) in new[]{(x,y),(right,y),(x,bottom),(right,bottom),(-1,-1),(0,0),
            (lastX,lastY),(lastX-1,lastY-1),(right,lastY),(lastX,bottom)})
        {
            var tile=raster.Cell(px,py);
            long expected=((long)py-y)/side*columns+((long)px-x)/side;
            Require(board.Contains(px,py) && tile.Valid && tile!=default && tile.Index==expected,
                $"Survey point ({px},{py}) mapped to {(tile.Valid ? tile.Index : -1)} instead of tile {expected}");
        }
        Require(raster.Cell(lastX,lastY)!=raster.Cell(lastX-1,lastY) &&
            raster.Cell(lastX,lastY)!=raster.Cell(lastX,lastY-1),"Clipped last tile merged with its neighbour");
        Console.WriteLine($"Survey raster {columns}x{rows}, last tile {right-lastX+1}x{bottom-lastY+1} mm");
        foreach(var (px,py) in new[]{(x-1,y),(right+1,y),(x,y-1),(x,bottom+1),(right+1,bottom+1),
            (int.MinValue,int.MinValue),(int.MaxValue,int.MaxValue),(int.MinValue,y),(x,int.MaxValue)})
        {
            var tile=raster.Cell(px,py);
            Require(!board.Contains(px,py) && !tile.Valid && tile==default,
                $"Outside point ({px},{py}) aliased tile {(tile.Valid ? tile.Index : -1)}");
        }
        var empty=default(Battlefield.TurnTiles.Raster);
        Require(empty.Cells==0 && !empty.Cell(0,0).Valid,"An empty raster produced a tile");
        // No tile differs from tile zero and never yields an index.
        var none=default(Battlefield.TurnTiles.TileId);
        Require(!none.Valid && none!=raster.Cell(x,y) && new Battlefield.TurnTiles.TileId(0,1)==raster.Cell(x,y),
            "Missing tile compared equal to the first tile");
        try
        {
            _=none.Index;
            throw new Exception("Missing tile produced an index");
        }
        catch(InvalidOperationException) { }
        foreach(var (index,cells) in new[]{(-1,raster.Cells),(raster.Cells,raster.Cells),(0,0),(0,-1),(1,int.MinValue)})
        {
            try
            {
                _=new Battlefield.TurnTiles.TileId(index,cells);
                throw new Exception($"Tile {index} escaped a {cells}-cell raster");
            }
            catch(ArgumentOutOfRangeException) { }
        }
        // The production directory occupies exactly the raster's tiles.
        // Its last tile is usable and an outside turn leaves the exact path.
        int Occupied(Battlefield.Turn[] turns)=>turns.Skip(1).Select(t=>raster.Cell(t.X,t.Y)).Distinct().Count();
        var corner=valid.ToArray();
        corner[3]=new Battlefield.Turn(right,bottom,3);
        var outside=valid.ToArray();
        outside[2]=new Battlefield.Turn(x-1,y,2);
        var edge=StageDirectory(board,corner);
        Require(Occupied(valid)==1 && current.Ranges.Length-1==1 && Occupied(stale)==2 && wrong.Ranges.Length-1==2 &&
            edge.Ready && Occupied(corner)==2 && edge.Ranges.Length-1==2 && !StageDirectory(board,outside).Ready,
            "Turn directory disagreed with the survey raster");

        Battlefield.IntegrateTurns(current.Points,goal,current,scratch,distance,next,Exit);
        Require(distance[3]==6 && next[3]==2,"Expected the charged exit through C");
        try
        {
            Battlefield.IntegrateTurns(current.Points,goal,wrong,scratch,distance,next,Exit);
            throw new Exception($"Foreign turn directory returned {distance[3]} instead of rejecting the stale exit");
        }
        catch(ArgumentException e) when(e.ParamName=="tiles") { }
    }

    private void Batches()
    {
        var map=Map;
        var walls=Slalom(map);
        Path? Travel(int i,int y=0,List<Box>? traffic=null) =>
            Battlefield.Route(X-7100+(i%3)*.25,Y+i*19-600,X+6500,Y+y,traffic,map,walls,halfX:0,halfY:0);
        const int batch=64;
        var scans=Pair("common",batch,i=>Travel(i));
        int n=1+4*SlalomWalls;
        Require(scans.Warm+(long)n*n<scans.Cold,"Guidance failed to repay its directed distance pass");
        Require(Battlefield.RouteBuilds==1 && Battlefield.RouteUses>1 && Battlefield.RouteCopies==0,
            "Common goal did not reuse its reverse distances");
        Pair("repeat",batch,i=>Travel(i%3));
        Require(Battlefield.RouteCopies>=batch-4,"Repeated starts did not reuse forward results");
        Pair("distinct",batch,i=>Travel(i,i*5));
        Require(Battlefield.RouteBuilds==0 && Battlefield.RouteCopies==0,
            "One-off destinations built or reused a field");
        var prison=new List<Box> { (X+6000,Y-610,X+7100,Y-510),(X+6000,Y+510,X+7100,Y+610),
            (X+6000,Y-610,X+6100,Y+610),(X+7000,Y-610,X+7100,Y+610) };
        Pair("enclosed",batch,i=>Travel(i,traffic:prison));
        Require(Battlefield.RouteUses>1 && Travel(0,traffic:prison)==null && Travel(0,traffic:prison)==null &&
            Battlefield.RouteCopies>0,"Sealed goal failed to share reachability or a negative answer");
        prison[2]=prison[3];
        Require(Travel(0,traffic:prison)!=null,"Reopened goal retained a stale negative answer");

        // Repeat boxes to put the known equal-cost witness in the larger
        // graph. Raw reverse successors pick (X-12,28), changing the first turn.
        Box[] fork={ (X-20,Y+20,X-20,Y+20),(X+20,Y-20,X+20,Y-20),(X-20,Y-20,X+20,Y+20) };
        var repeated=LocalCourse(map,Enumerable.Repeat(fork,4).SelectMany(row=>row));
        Path? Fork(int i)=>Battlefield.Route(X-100-i,Y,X+100,Y,null,map,repeated,halfX:0,halfY:0);
        Pair("forward tie",batch,Fork);
        Require(Battlefield.RouteUses>1 && Fork(0)?.Peek()==(X-28,Y-28),"Reverse successor owned a forward tie");
        Pair("outside precision envelope",batch,i=>Battlefield.Route(-(double)(1L<<55)-i*16,Y,
            X+100,Y,null,map,repeated,halfX:0,halfY:0));
        Require(Battlefield.RouteUses==0,"Distance guidance applied beyond the forward precision envelope");
    }

    private const int SlalomWalls=10;
    private Box[] Slalom(RidgeMap map) =>
        LocalCourse(map,Enumerable.Range(0,SlalomWalls).Select(i=>(X+i*1000-5000,Y+(i%2==0?-4400:-500),
            X+i*1000-4600,Y+(i%2==0?500:4400))));

    private void Sectors()
    {
        var map=Map;
        // One observed blocker forces the local detour. Stage a second
        // district outside its sector as well. The current organic map
        // need not supply any distant wall turns near this particular lane.
        // Discover legal clearances directly, never from a route result.
        const int half=500;
        var sites=new List<RidgeSite>{new RidgeSite(1,0,Hull.Base,X,Y,half,half)};
        int pitch=2*RidgeMap.ReliefPitch;
        int margin=half+map.Scale.Wall(Hull.Worker)+Battlefield.CornerPad;
        int outer=2<<RidgeTileRanges.Shift;
        const int outliers=2*Battlefield.SmallGraph/4;
        for(int radius=outer;radius<outer*2 && sites.Count<=outliers;radius+=pitch)
        for(int offset=-outer;offset<=outer && sites.Count<=outliers;offset+=pitch)
        {
            int x=X+offset,y=Y-radius;
            if(!RidgeConvoy.Clear(map,Hull.Worker,x-half,y-half,x+half,y+half) ||
                !map.GroundPassage(x,y,x,y,margin,margin)) continue;
            sites.Add(new RidgeSite(sites.Count+1,0,Hull.Base,x,y,half,half));
        }
        Require(sites.Count==outliers+1,"Missing the second worker sector");
        var course=map.WithSites(sites);
        const int count=RidgeFormation.RegionalMinimum;
        Path Move(int i)=>Duel.FieldRoute(X-6000+i*.25,Y+i,X+6000+i,Y-i,course)
            ?? throw new Exception("Missing formation route");
        int cold=0;
        var orders=new Path[count];
        for(int i=0;i<count;i++)
        {
            Battlefield.ColdRoutes();
            orders[i]=Move(i);
            cold+=Battlefield.PortalCount;
        }
        Battlefield.ColdRoutes();
        for(int i=0;i<count;i++)
            Require(Move(i).SequenceEqual(orders[i]),$"Sector changed formation route {i}");
        Require(Battlefield.SectorBuilds==1 && Battlefield.SectorUses>1 && Battlefield.RouteCopies==0 &&
            Battlefield.PortalCount<cold,$"Distinct formation slots failed to save portal visits "+
            $"{Battlefield.SectorBuilds}/{Battlefield.SectorUses}/{Battlefield.RouteCopies}, {Battlefield.PortalCount}/{cold}");

        // A distinct second sector earns an index for this same worker
        // graph. Reverse the endpoints and retain every original turn.
        var forward=orders.ToArray();
        Path Back(int i)=>Duel.FieldRoute(X+6000+i*.25,Y-i,X-6000+i,Y+i,course)
            ?? throw new Exception("Missing return crossing");
        for(int i=0;i<count;i++)
        {
            Battlefield.ColdRoutes();
            orders[i]=Back(i);
        }
        Battlefield.ColdRoutes();
        for(int i=0;i<count;i++) Move(i);
        Require(Battlefield.TileBuilds==0,"An isolated sector built an unused index");
        for(int i=0;i<count;i++)
            Require(Back(i).SequenceEqual(orders[i]),$"Tiled sector changed return route {i}");
        Require(Battlefield.TileBuilds==1 && Battlefield.TileQueries==1 &&
            Battlefield.RejectedTiles>0 && Battlefield.VisitedTurns<Battlefield.TotalTurns,
            $"Return crossing missed the tiled search: {Battlefield.TileBuilds} builds, "+
            $"{Battlefield.TileQueries} queries, {Battlefield.VisitedTurns}/{Battlefield.TotalTurns} turns");

        // Alternate disjoint sectors on the same verified graph. Include
        // both scatter passes and tile bounds in the count, not just the
        // points that survived the broad phase.
        for(int i=0;i+1<count;i+=2)
        {
            Require(Move(i).SequenceEqual(forward[i]) && Move(i+1).SequenceEqual(forward[i+1]) &&
                Back(i).SequenceEqual(orders[i]) && Back(i+1).SequenceEqual(orders[i+1]),
                $"Repeated sector changed an ordered path at {i}");
        }
        Console.WriteLine($"Crossing {Battlefield.TileBuilds} build, {Battlefield.TileQueries} sectors, "+
            $"{Battlefield.TileWork}/{Battlefield.TotalTurns} turn and tile visits");
        Require(Battlefield.TileBuilds==1 && Battlefield.TileQueries>1 &&
            Battlefield.TileWork<Battlefield.TotalTurns,"Repeated sectors did not cover tile construction");

        // Both turns lie outside even the sector-wide ellipse. A local
        // failure must retry the entire graph, in forward order.
        var wall=(X-8,Y-40000,X+8,Y+35000);
        var boxes=Enumerable.Repeat(wall,10).ToArray();
        Path? Go(int i, RidgeMap board,int clearance=0,List<Box>? traffic=null) =>
            Battlefield.Route(X-100-i,Y,X+100+i,Y,traffic,board,boxes,halfX:clearance,halfY:clearance);
        Pair("unrestricted retry",8,i=>Go(i,map));
        Require(Battlefield.SectorUses>0 && Go(8,map)?.Peek().Y==Y+35008,
            "Sector corridor became an authoritative exclusion");
        int uses=Battlefield.SectorUses;
        var parked=new List<Box>{(X-20,Y+35000,X+20,Y+35020)};
        Require(Go(9,map,traffic:parked)!=null && Go(9,map,1)!=null &&
            Go(9,map.WithPassages(default))!=null && Battlefield.SectorUses==uses,
            "Traffic, larger clearance or another report inherited the old corridor");
        Array.Fill(boxes,(X-8,Y-20,X+8,Y+20));
        Require(Go(10,map)?.Peek().Y==Y-28 && Battlefield.SectorUses==uses,
            "Revised terrain reused a sector with no local turn");
    }

    // Exercise the last bounded row, duplicates, negative millimetres and
    // clipped edge cells with a staged graph. Compare the actual selected
    // IDs against the original per-point inequality, including their order.
    private static void TileCorridors()
    {
        var board=RidgeMap.Generate(68231);
        int l=OriginX-board.Margin,t=board.Top,r=OriginX+board.Margin,b=board.Bottom;
        int step=1<<RidgeTileRanges.Shift;
        int columns=(r-l)/step+1,rows=(b-t)/step+1;
        var random=new Random(68231);
        const int limit=Battlefield.CornerRows.Limit;
        var turns=new Battlefield.Turn[limit+1];
        turns[0]=new Battlefield.Turn(int.MinValue,int.MaxValue,-1);
        for(int i=1;i<turns.Length;i++)
        {
            int x=Math.Max(l,l+random.Next(columns)*step-(i&1));
            int y=Math.Max(t,t+random.Next(rows)*step-((i>>1)&1));
            turns[i]=new Battlefield.Turn(x,y,i);
        }
        turns[1]=new Battlefield.Turn(l,t,0);
        turns[limit-1]=turns[2]=new Battlefield.Turn(r,b,1);
        var selected=new Duel.RouteColumn<ushort>();
        Battlefield.ColdRoutes();
        var boxes=Array.Empty<Box>();
        Battlefield.CornerRows.Get(null,board,boxes,0,0);
        var graph=Battlefield.CornerRows.Get(null,board,boxes,0,0)!;
        graph.Prepared=limit;
        turns.AsSpan(0,limit).CopyTo(graph.Corners.Reserve(null,limit));
        graph.PrepareTiles(null,board,parallel:true);
        Require(!graph.SectorSeen && graph.Tiles==null,"An unused parallel graph built a directory");
        graph.PrepareTiles(null,board,parallel:false);
        graph.Prepared=limit+1;
        graph.PrepareTiles(null,board,parallel:true);
        graph.Prepared=limit;
        var tiles=graph.Tiles!;
        Require(tiles.Ranges.IsEmpty && tiles.Ids.IsEmpty,"A graph over the limit truncated its turns");
        graph.Corners.Span[limit-1]=new Battlefield.Turn(l-1,t,0);
        graph.PrepareTiles(null,board,parallel:true);
        Require(tiles.Ranges.IsEmpty && tiles.Ids.IsEmpty,"Out-of-map corner aliased a valid tile");
        graph.Corners.Span[limit-1]=turns[2];
        graph.PrepareTiles(null,board,parallel:true);
        // Preview spans borrow a thread-local cache slot. Opening a new
        // match can evict it. Keep the independently checked reference
        // stable through initialization, native binding and later reuse.
        var ranges=tiles.Ranges.ToArray();
        var ids=tiles.Ids.ToArray();
        Require(ranges.Length>1 && ranges[0].First==0 && ranges[^1].First==limit-1 &&
            ids.Length==limit-1 && ids.OrderBy(i=>i).Select(i=>(int)i).SequenceEqual(Enumerable.Range(1,limit-1)),
            "A terminal offset, duplicate turn or last graph position was lost");
        for(int i=0;i<ranges.Length-1;i++)
        {
            var range=ranges[i];
            int end=ranges[i+1].First;
            Require(end>range.First && (range.L-l)/step==(range.R-l)/step &&
                (range.T-t)/step==(range.B-t)/step,"Tile straddled the survey raster");
            for(int j=range.First;j<end;j++)
            {
                var p=turns[ids[j]];
                Require(p.X>=range.L && p.X<=range.R && p.Y>=range.T && p.Y<=range.B &&
                    (j==range.First || ids[j-1]<ids[j]),"Tile extent or stable scatter changed");
            }
        }
        double radius=Math.Ceiling(Math.Sqrt(RidgeFormation.RegionalMinimum))*RidgeFormation.DefaultPitch/2;
        var field=new Battlefield.SectorField();
        selected.Reserve(null,limit);
        field.Bind(null,(limit+31)>>5,tiled:true);
        int Compare(double x,double y,int tx,int ty)
        {
            field.Reset();
            var points=tiles.Points;
            Require(field.Select(null,graph,board,selected,x,y,tx,ty,points,true).IsEmpty,
                "One visit precomputed a corridor");
            var actual=field.Select(null,graph,board,selected,x,y,tx,ty,points,true);
            static double Norm(double a,double b)=>Math.Sqrt(a*a+b*b);
            double ceiling=Norm(Math.Abs(x-tx)+2*radius,Math.Abs(y-ty)+2*radius)*1.5+1;
            double Cost(double dx,double dy)=>Norm(Math.Max(0,Math.Abs(dx)-radius),
                Math.Max(0,Math.Abs(dy)-radius))*(255.0/256);
            int k=0;
            for(int i=0;i<limit;i++)
            {
                var p=turns[i];
                if(i!=0 && Cost(p.X-x,p.Y-y)+Cost(p.X-tx,p.Y-ty)>=ceiling) continue;
                Require(k<actual.Length && actual[k++]==i,$"Tile filter omitted or reordered turn {i}");
            }
            Require(actual.Length==k,"Tile filter added an out-of-sector turn");
            return k;
        }
        int total=Compare(l,t,r,b);
        var expected=selected.Span.Slice(0,total).ToArray();
        // Reuse the broad selection for a narrow query. Leaked bits would
        // admit turns that fail the independent inequality above.
        Compare(r,b,r,b);
        for(int i=0;i<rows;i++)
        {
            int y=t+i*step;
            int x=l+(i%columns)*step;
            Compare(x+.25,y-.5,Math.Min(r,x+step),y);
        }
        Require(Battlefield.TileBuilds==1 && Battlefield.TileQueries==rows+2 &&
            Battlefield.VisitedTurns<Battlefield.TotalTurns && Battlefield.RejectedTiles>0,
            "The staged order test bypassed the tile product");
        Console.WriteLine($"Tiled corridors {Battlefield.TileQueries} queries, "+
            $"{Battlefield.VisitedTurns}/{Battlefield.TotalTurns} turn tests");
        // A live match can populate columns before its actor allocator
        // arrives. Preserve the entire prefix on that first native bind.
        var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
        var allocator=new Duel.GridAllocator();
        Battlefield.CornerRows.Get(game,board,boxes,0,0);
        var row=Battlefield.CornerRows.Get(game,board,boxes,0,0)!;
        row.Prepared=limit;
        turns.AsSpan(0,limit).CopyTo(row.Corners.Reserve(game,limit));
        row.PrepareTiles(game,board,parallel:false);
        row.PrepareTiles(game,board,parallel:true);
        var live=row.Tiles!;
        var lane=new Duel.RouteBatch.Lane();
        var serial=row.Field=new Battlefield.SectorField();
        void CheckSelection(bool reserved)
        {
            var owner=reserved ? null : game;
            var source=reserved ? lane.Field : serial;
            var output=reserved ? lane.Portals : row.Portals;
            var points=row.Corners.Span.Slice(0,row.Prepared);
            Require(source.Select(owner,row,board,output,l,t,r,b,points,reserved).IsEmpty,
                "Reassigned field retained its corridor");
            Require(source.Select(owner,row,board,output,l,t,r,b,points,reserved).SequenceEqual(expected),
                "Match selection changed the ordered preview");
        }
        using(game.OwnActorColumns(allocator))
        using(new Battlefield.RouteStorage.Lease(game.Navigation))
        {
            row.Corners.Reserve(game,limit,limit);
            int issued=allocator.Issued;
            void CheckPrefix(string phase)
            {
                Require(live.Ranges.ToArray().SequenceEqual(ranges),$"{phase} changed the tile ranges");
                Require(live.Ids.SequenceEqual(ids),$"{phase} changed the ordered tile IDs");
            }
            CheckPrefix("Managed preparation");
            live.Bind(game,board,limit);
            Require(allocator.Issued==issued+2,"First native bind must reserve both tile columns");
            CheckPrefix("First native bind");
            live.Bind(game,board,limit);
            Require(allocator.Issued==issued+2,"Repeated native bind grew the tile columns");
            CheckPrefix("Repeated native bind");

            // Bind the lane without tiles, then rebuild under the writer.
            // A short selection mask must be rejected before dispatch.
            live.Clear();
            lane.Bind(game,row);
            Require(lane.Field.SelectionWords.IsEmpty,"An untiled lane reserved a selection mask");
            issued=allocator.Issued;
            int masks=allocator.Masks;
            live.Bind(game,board,limit);
            Require(allocator.Issued==issued+2 && allocator.Masks==masks+1,
                "Tile writer missed its reusable bins or occupancy mask");
            // A cold dispatch needs storage even when the directory
            // is still empty. No worker can grow a sibling's selection.
            live.Clear();
            try
            {
                _=new Battlefield.TurnTiles.Publisher(live,game,board,limit+1);
                throw new Exception("A cold cut admitted a turn beyond its last slot");
            }
            catch(ArgumentOutOfRangeException e) when(e.ParamName=="count") { }
            var publication=row.ReserveTiles(game,board)!;
            Require(!live.Ready,"Reservation constructed an unused directory");
            int active=allocator.Live;
            allocator.ShortMask=true;
            try
            {
                lane.Bind(game,row,publication);
                throw new Exception("Cold lane accepted an undersized selection mask");
            }
            catch(InvalidOperationException error) when(error.Message=="Incomplete phase column.") { }
            Require(!allocator.ShortMask && allocator.Live==active,"Failed tile selection leaked a mask");
            lane.Bind(game,row,publication);
            Require(lane.Field.SelectionWords.Length==(limit+31)/32 && !live.Ready,
                "A cold sibling can observe tiles without a selection mask");
            issued=allocator.Issued;
            masks=allocator.Masks;
            void Reject(ReadOnlySpan<Battlefield.Turn> foreign)
            {
                try
                {
                    publication.Publish(foreign);
                    throw new Exception("Foreign or retired turns published a directory");
                }
                catch(ArgumentException e) when(e.ParamName=="turns") { }
            }
            Reject(turns.AsSpan(0,limit));
            Reject(row.Corners.Span.Slice(0,limit-1));
            Require(!live.Ready,"Rejected turn range installed a directory");
            publication.Publish(row.Corners.Span.Slice(0,limit));
            publication.Publish(row.Corners.Span.Slice(0,limit));
            Require(live.Ids.SequenceEqual(ids) && live.Ranges.ToArray().SequenceEqual(ranges) &&
                allocator.Issued==issued,"Publication changed the directory or grew worker storage");
            CheckSelection(true);
            // The integration scratch aliases the next forward search only
            // until it returns. The last turn must retain a goal code on
            // a reserved lane without growing the writer's columns.
            var result=Battlefield.IntegrateTurns(live.Points,new Battlefield.Turn(r,b,-1),
                live,lane.Search.Span,lane.Distance.Span,lane.Successors.Span,(_,to,_,_,_,_)=>to==-1);
            Require(result.Settled==limit && lane.Successors.Span[limit-1]==0 &&
                lane.Distance.Span[limit-1]==0 && lane.Successors.Span[0]==Battlefield.AtGoal,
                "Last equal-point successor or dynamic goal lost in the full lane");
            Require(allocator.Issued==issued && lane.Field.Integrated &&
                (lane.Field.SelectionWords[0]&2u)!=0,"Reserved selection grew or bypassed its field");
            CheckSelection(false);
            Require(allocator.Masks==masks+1,"Serial selection missed its private mask");

            // Evict the slot. Its next integration must clear poisoned
            // writer scratch, rebuild the directory and reuse both masks.
            issued=allocator.Issued;
            for(int i=1;i<=Battlefield.CornerRows.Tables;i++)
                Battlefield.CornerRows.Get(game,board,boxes,i,i);
            Reject(row.Corners.Span.Slice(0,limit));
            Require(game.Navigation.Tables[0]==row && row.Field==serial && !live.Ready && live.Points.IsEmpty && !row.SectorSeen,
                "Eviction dropped field storage or retained a stale directory");
            game.Navigation.TileScratch.Bins.Span.Fill(ushort.MaxValue);
            game.Navigation.TileScratch.Mask.Span.Fill(uint.MaxValue);
            row.Prepared=limit;
            row.PrepareTiles(game,board,parallel:false);
            CheckSelection(false);
            lane.Bind(game,row);
            lane.Field.Reset();
            CheckSelection(true);
            Require(allocator.Issued==issued && live.Ids.SequenceEqual(ids) &&
                live.Ranges.ToArray().SequenceEqual(ranges),"Evicted tile slot grew or retained stale scratch");
        }
        Require(allocator.Live==0,"Tile columns survived the match lease");
        try
        {
            _=lane.Field.SelectionWords.Length;
            throw new Exception("Retired lane selection remained readable");
        }
        catch(ObjectDisposedException) { }
        try
        {
            _=live.Ranges.Length;
            throw new Exception("Retired tile directory remained readable");
        }
        catch(ObjectDisposedException) { }
        try
        {
            _=lane.Successors.Span.Length;
            throw new Exception("Retired flow directions remained readable");
        }
        catch(ObjectDisposedException) { }
        // Eviction must retire both the directory and its backing row view.
        for(int i=0;i<Battlefield.CornerRows.Tables;i++)
            Battlefield.CornerRows.Get(null,board,boxes,i+1,i+1);
        Require(tiles.Ranges.IsEmpty && tiles.Ids.IsEmpty,"Reassigned clearance retained stale turn tiles");
        Battlefield.ColdRoutes();
    }

    // Deliberate directed graph control. Every edge has the same forward
    // metric as production. Floyd-Warshall is independent of reverse search,
    // tile membership, heap order and successor selection.
    private static void PricedExits()
    {
        var board=RidgeMap.Reference.WithSites(Array.Empty<RidgeSite>());
        int x=OriginX-board.Margin+(1<<RidgeTileRanges.Shift)-3;
        int y=board.Top+(1<<RidgeTileRanges.Shift)-4;
        (int X,int Y)[] sites={ (6,0),(0,0),(2,0),(5,0),(2,8),(6,8),(2,8),(2,8),(0,1),(-1,0) };
        int count=sites.Length;
        var turns=sites.Select((p,i)=>new Battlefield.Turn(x+p.X,y+p.Y,i)).ToArray();
        var goal=turns[0];
        // The real destination is supplied separately. Never trust slot zero.
        turns[0]=new Battlefield.Turn(int.MaxValue,int.MinValue,-1);
        var tiles=StageDirectory(board,turns);
        Require(tiles.Ranges.Length>=4,"Priced exit control needs at least three tiles");
        var legal=new bool[count,count];
        legal[1,2]=legal[1,3]=legal[2,4]=legal[4,5]=legal[5,0]=legal[3,0]=true;
        legal[2,6]=legal[6,5]=legal[6,7]=legal[7,6]=true; // tied fork and zero-cost cycle
        legal[0,8]=true; // entering the goal from 8 is forbidden
        legal[9,1]=true;
        var distance=new double[count];
        var next=new ushort[count];
        var scratch=new Battlefield.Corner[count];
        int checks=0;
        void Verify(bool tiled)
        {
            var costs=new double[count,count];
            for(int a=0;a<count;a++)
            for(int b=0;b<count;b++)
            {
                int dx=sites[a].X-sites[b].X,dy=sites[a].Y-sites[b].Y;
                costs[a,b]=a==b ? 0 : legal[a,b] ? Math.Sqrt(dx*dx+dy*dy) : double.PositiveInfinity;
            }
            for(int k=0;k<count;k++)
            for(int a=0;a<count;a++)
            for(int b=0;b<count;b++)
                costs[a,b]=Math.Min(costs[a,b],costs[a,k]+costs[k,b]);
            var work=Battlefield.IntegrateTurns(tiles.Points,goal,tiled ? tiles : null,scratch,distance,next,
                (a,b,_,_,_,_)=>legal[a,b]);
            Require((work.Bounds>0)==tiled && work.Settled==Enumerable.Range(0,count).Count(i=>double.IsFinite(costs[i,0])) &&
                next[0]==Battlefield.AtGoal && work.Visits<=count*(count-1),"Incomplete flow work or goal code");
            for(int i=0;i<count;i++)
            {
                Require(Math.Abs(distance[i]-costs[i,0])<1e-10 ||
                    double.IsPositiveInfinity(distance[i]) && double.IsPositiveInfinity(costs[i,0]),
                    $"Directed price {checks}/{i} was {distance[i]}, expected {costs[i,0]}");
                if(double.IsPositiveInfinity(costs[i,0]))
                {
                    Require(next[i]==Battlefield.NoExit,"Unreachable turn retained a successor");
                    continue;
                }
                int steps=0;
                for(int a=i;a!=0;a=next[a])
                {
                    int b=next[a];
                    Require(++steps<count && b<count && legal[a,b] && distance[a]==
                        distance[b]+Math.Sqrt(Math.Pow(sites[a].X-sites[b].X,2)+Math.Pow(sites[a].Y-sites[b].Y,2)),
                        $"Invalid priced successor {a}->{b} in graph {checks}");
                }
            }
            checks++;
        }
        Verify(true);
        Require(distance[1]==6 && next[1]==3 && next[2]==4 && next[8]==Battlefield.NoExit,
            "Lost priced exits, equal-rank fork or asymmetric obstruction");
        legal[3,0]=false;
        Verify(true);
        Require(distance[1]==22 && next[1]==2,"Closed exit retained its downstream value");
        legal[3,0]=true;
        Verify(true);
        Require(distance[1]==6 && next[1]==3,"Reopening failed to restore the cheaper exit");
        var random=new Random(68231);
        for(int test=0;test<64;test++)
        {
            for(int a=0;a<count;a++)
            for(int b=0;b<count;b++) legal[a,b]=random.Next(4)==0;
            Verify(true);
            var tiled=next.ToArray();
            Verify(false);
            Require(tiled.SequenceEqual(next),"Tile order replaced an equal-cost successor");
        }
        // Neither an undersized consumer nor a stale directory may
        // silently turn missing data into an unreachable destination.
        static bool Clear(int a,int b,double ax,double ay,int bx,int by)=>true;
        try
        {
            Battlefield.IntegrateTurns(tiles.Points,goal,tiles,scratch,distance,next.AsSpan(0,count-1),Clear);
            throw new Exception("Lost the final direction in an undersized flow field");
        }
        catch(ArgumentException e) when(e.Message=="Incomplete turn field.") { }
        try
        {
            Battlefield.IntegrateTurns(tiles.Points.Slice(0,count-1),goal,tiles,scratch,distance,next,Clear);
            throw new Exception("A stale tile directory authorized a smaller graph");
        }
        catch(ArgumentException e) when(e.ParamName=="tiles") { }
        try
        {
            int invalid=Battlefield.CornerRows.Limit+1;
            Battlefield.IntegrateTurns(new Battlefield.Turn[invalid],goal,null,new Battlefield.Corner[invalid],
                new double[invalid],new ushort[invalid],Clear);
            throw new Exception("An oversize graph entered shared integration");
        }
        catch(ArgumentOutOfRangeException e) when(e.ParamName=="turns") { }
        Console.WriteLine($"Directed fields {checks} independent comparisons, open/closed/reopened costs 6/22/6");
    }

    // Deliberately staged, asymmetric weighted graph. Floyd-Warshall
    // admits only static turns as interior vertices. Every priced sink is
    // an endpoint; another order's goal must never become a shortcut.
    private static void PortalPrices()
    {
        var board=RidgeMap.Reference.WithSites(Array.Empty<RidgeSite>());
        var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
        var graph=new Battlefield.PortalGraph();
        int x=OriginX-board.Margin,y=board.Top,step=1<<RidgeTileRanges.Shift;
        const int n=10,limit=Battlefield.CornerRows.Limit;
        var points=Enumerable.Range(0,n).Select(i=>new Battlefield.Turn(x+i*step/3,y+i,i)).ToArray();
        var tiles=StageDirectory(board,points);
        var foreign=StageDirectory(board,points);
        var goals=Enumerable.Range(n,4).Select(i=>new Battlefield.Turn(x+i,y+2,i)).ToArray();
        int size=n+goals.Length;
        var price=new double[size,size];
        double Cost(Battlefield.Turn a,Battlefield.Turn b)=>price[a.Row,b.Row];
        var expected=new double[size,size];
        int compared=0,tightened=0,changed=0;
        Battlefield.PortalGraph.Work last=default;
        int firstExit=0,tailExit=0;
        void Build()
        {
            graph.Reset();
            var work=new Battlefield.PortalGraph.Work();
            Require(graph.Compile(game,tiles,Cost,ref work) && work.Tests==(n-1)*(n-2),
                "Missing static directed portal graph");
            Array.Copy(price,expected,price.Length);
            for(int i=1;i<size;i++) expected[i,i]=0;
            for(int k=1;k<n;k++)
            for(int i=1;i<size;i++)
            for(int j=1;j<size;j++)
                expected[i,j]=Math.Min(expected[i,j],expected[i,k]+expected[k,j]);
        }
        double Compare(int owner,params int[] indexes)
        {
            var requested=indexes.Select(i=>goals[i]).ToArray();
            var work=new Battlefield.PortalGraph.Work();
            graph.Prepare(game,owner,tiles,requested,Cost,ref work);
            changed+=work.Invalidated;
            last=work;
            double result=0;
            for(int g=0;g<requested.Length;g++)
            {
                var goal=requested[g];
                var sample=graph.Read(owner,g,goal.X,goal.Y,tiles.Points);
                Require(sample.Distance.Length==n && sample.Next[0]==Battlefield.AtGoal &&
                    graph.Read(owner^1,g,goal.X,goal.Y,tiles.Points).Distance.IsEmpty &&
                    graph.Read(owner,g,goal.X+1,goal.Y,tiles.Points).Distance.IsEmpty &&
                    graph.Read(owner,g,goal.X,goal.Y,foreign.Points).Distance.IsEmpty,
                    "Portal field accepted a foreign command, target or graph");
                for(int i=1;i<n;i++)
                {
                    double nearest=double.PositiveInfinity;
                    foreach(var end in requested) nearest=Math.Min(nearest,expected[i,end.Row]);
                    double bound=sample.Bound(i);
                    Require(sample.Distance[i]==nearest && bound>=nearest && bound<=expected[i,goal.Row],
                        $"Portal price or directed landmark at case {compared}, {i}->{goal.Row}: "+
                        $"{sample.Distance[i]}/{bound} expected {nearest}..{expected[i,goal.Row]}");
                    if(bound>nearest) tightened++;
                    if(double.IsPositiveInfinity(nearest))
                    {
                        Require(sample.Next[i]==Battlefield.NoExit,"Unreachable portal retained a successor");
                        continue;
                    }
                    int steps=0;
                    for(int a=i;;)
                    {
                        int next=sample.Next[a];
                        Require(++steps<n && next>0,"Cyclic or unpriced portal successor");
                        if(next>=limit)
                        {
                            int sink=next-limit;
                            Require(sink<requested.Length && sample.Distance[a]==price[a,requested[sink].Row],
                                "Removed endpoint retained a terminal dependency");
                            break;
                        }
                        Require(next<n && sample.Distance[a]==price[a,next]+sample.Distance[next],
                            "Successor skipped the directed forward price");
                        a=next;
                    }
                }
                result=sample.Distance[1];
                firstExit=sample.Next[1];
                tailExit=sample.Next[n-1];
                compared++;
            }
            graph.Close();
            Require(graph.Read(owner,0,requested[0].X,requested[0].Y,tiles.Points).Distance.IsEmpty,
                "A closed portal lease still served a consumer");
            return result;
        }

        using var lease=new Battlefield.RouteStorage.Lease(game.Navigation);
        for(int a=0;a<size;a++)
        for(int b=0;b<size;b++) price[a,b]=double.PositiveInfinity;
        price[1,2]=2; price[1,3]=5; price[2,1]=9; price[3,1]=8;
        price[2,n]=20; price[3,n]=1; price[2,n+1]=1; price[3,n+1]=20;
        price[4,2]=1; price[4,5]=price[5,4]=0;
        price[6,7]=price[7,6]=0; // isolated zero-cost cycle
        price[8,1]=1; price[9,8]=1;
        Build();
        Require(Compare(0,0,1)==3 && Compare(0,0,2)==6 && changed>=5 &&
            Compare(0,0,1)==3 && tightened>0,"Removed or cheaper endpoint did not propagate upstream");
        // One retained terminal prices turns 7 and 8. The other
        // terminal wins six vertices until retired. Put 8 in an earlier
        // tile than 7 so a numeric destination sweep breaks the tie at 1.
        var original=price;
        price=new double[size,size];
        for(int i=0;i<size;i++)
        for(int j=0;j<size;j++) price[i,j]=double.PositiveInfinity;
        var oldTiles=tiles;
        var permuted=points.ToArray();
        permuted[8]=new Battlefield.Turn(x,y+8,8);
        tiles=StageDirectory(board,permuted);
        Require(tiles.Ids.IndexOf((ushort)8)<tiles.Ids.IndexOf((ushort)7),"Missing reversed tile tie");
        for(int i=1;i<=6;i++)
        {
            for(int j=1;j<=6;j++) if(i!=j) price[i,j]=j==1 ? 1 : 30;
            price[i,7]=2;
            price[i,8]=i==1 ? 21 : 5;
        }
        price[7,n]=20; price[8,n]=1; price[1,n+1]=0;
        Build();
        Require(Compare(0,0,1)==0 && Compare(0,0,2)==22 && firstExit==8,
            "A priced border lost the first equal-cost exit in tile order");
        Require(last.Invalidated==6 && last.Dependencies==5 && last.Boundary==2*last.Invalidated,
            "Repair did not follow the chosen forest and surviving incoming ranges");
        Require(Compare(0,0,1)==0,"Reopened terminal did not reach the border");
        // A pricing interruption after invalidation must leave no lease
        // and must force a clean restart on the next matching request.
        var interrupted=new Battlefield.PortalGraph.Work();
        try
        {
            graph.Prepare(game,0,tiles,new[]{goals[0],goals[2]},
                (_,_)=>throw new InvalidOperationException("Staged interrupted exit"),ref interrupted);
            throw new Exception("No price requested for the replacement");
        }
        catch(InvalidOperationException e) when(e.Message=="Staged interrupted exit") { }
        Require(interrupted.Invalidated==6 && graph.Read(0,0,goals[0].X,goals[0].Y,tiles.Points).Distance.IsEmpty &&
            Compare(0,0,1)==0 && last.Repairs==0 && last.Reused==0,"Reused an interrupted repair");
        // An earlier newly cheaper survivor can tie an old survivor at
        // a later invalid turn. Preserve the original seed pass order.
        price[9,1]=1; price[9,7]=1; price[9,8]=21;
        price[8,n+2]=0;
        Build();
        Compare(0,0,1);
        Compare(0,0,2);
        Require(tailExit==8,"Lost an ordered boundary tie after a direct improvement");
        price=original;
        tiles=oldTiles;
        // A terminal can be reached cheaply and still have a cheap
        // outbound edge in the physical map. It cannot be an interior
        // turn. Using 12 - 0 as a lower bound for this cost-5 leg is wrong.
        price[2,1]=12; price[n,1]=0; price[2,n]=5;
        Build();
        Compare(0,0,1);
        var allocator=new Duel.GridAllocator();
        using(game.OwnActorColumns(allocator))
        {
            Require(Compare(0,0,1)==3 && Compare(1,0,2)==6,"Seat transfer or storage handoff lost a field");
            int issued=allocator.Issued;
            var random=new Random(68231);
            for(int trial=0;trial<32;trial++)
            {
                for(int i=1;i<size;i++)
                for(int j=1;j<size;j++)
                    price[i,j]=random.Next(4)==0 ? random.Next(7) : double.PositiveInfinity;
                Build();
                Compare(0,0,1);
                Compare(0,0,1,2);
                Compare(0,3,1,2);
                Compare(0,3,1);
                Compare(0,3,1);
                Compare(1,3,0);
            }
            Require(allocator.Issued==issued+1,"A stable graph or repeated endpoint count grew storage");
            var full=new Battlefield.PortalGraph.Work();
            tiles.Clear();
            tiles.Bind(null,board,n);
            try
            {
                graph.Prepare(game,0,tiles,goals,Cost,ref full);
                throw new Exception("A recycled column accepted a stale graph revision");
            }
            catch(InvalidOperationException e) when(e.Message=="Invalid shared portal demand.") { }
            graph.Reset();
            try
            {
                graph.Compile(game,tiles,(_,_)=>double.MaxValue,ref full);
                throw new Exception("An overflowing path entered portal integration");
            }
            catch(ArgumentOutOfRangeException e) when(e.ParamName=="price") { }
            full=default;
            graph.Reset();
            // The final source reaches every other turn. Its last link
            // costs more than all previous links, yet only its destination
            // can reach the first terminal. Exercise the largest source,
            // target and local price offset through a real reverse walk.
            const int tail=limit-1;
            var maximum=StageDirectory(board,Enumerable.Range(0,limit).Select(i=>
                new Battlefield.Turn(x+i,y+i,i)).ToArray());
            Require(maximum.Ids[^1]==tail && maximum.Ids[^2]==tail-1,"Unexpected packed boundary order");
            var terminals=Enumerable.Range(limit,3).Select(i=>new Battlefield.Turn(x+i,y,i)).ToArray();
            double Boundary(Battlefield.Turn a,Battlefield.Turn b)
            {
                if(b.Row>=limit) return b.Row==limit && a.Row==tail-1 ? 2 : double.PositiveInfinity;
                if(a.Row==tail) return b.Row;
                return a.Row==1 && b.Row==tail ? 3 : double.PositiveInfinity;
            }
            Require(graph.Compile(game,maximum,Boundary,ref full) && full.Arcs==tail,
                "Full turn range did not fit the packed links");
            graph.Prepare(game,0,maximum,terminals.AsSpan(0,2),Boundary,ref full);
            var priced=graph.Read(0,0,terminals[0].X,y,maximum.Points);
            Require(priced.Distance[1]==3+(tail-1)+2 && priced.Next[1]==tail && priced.Next[tail]==tail-1,
                "Last incoming link lost its directed source, destination or forward price");
            graph.Close();
            full=default;
            graph.Prepare(game,0,maximum,terminals.AsSpan(1,2),Boundary,ref full);
            var removed=graph.Read(0,0,terminals[1].X,y,maximum.Points);
            Require(full.Invalidated==3 && full.Boundary==0 && double.IsPositiveInfinity(removed.Distance[1]) &&
                removed.Next[1]==Battlefield.NoExit,"Last incoming dependency survived closing the terminal");
            graph.Close();
            graph.Reset();
            full=default;
            const int capacity=Battlefield.PortalGraph.EdgeLimit;
            int count=(int)Math.Ceiling(Math.Sqrt(capacity+1))+2;
            var crowded=StageDirectory(board,Enumerable.Range(0,count).Select(i=>
                new Battlefield.Turn(x+i,y+i,i)).ToArray());
            int seen=0;
            Require(graph.Compile(game,crowded,(_,_)=>++seen<=capacity ? 1 : double.PositiveInfinity,ref full) &&
                full.Arcs==capacity,"Last packed directed edge was lost");
            graph.Reset();
            full=default;
            Require(!graph.Compile(game,crowded,(_,_)=>1,ref full) && graph.Overflow && !graph.Ready &&
                full.Tests==capacity+1,"First unrepresentable edge retained a truncated graph");
        }
        Require(allocator.Live==0,"Portal ranges or retired landmark storage leaked");
        Console.WriteLine($"Multi-goal graph {compared} directed comparisons, {tightened} tighter bounds, "+
            $"{changed} invalidated turns");
    }


    // A managed suffix can be discarded during the first native bind.
    // Fail the writer's tile mask after both price and successor columns
    // have migrated. A smaller retry must not read uninitialized prices.
    private static void InterruptedIntegration(RidgeMap board,int start,int goal,int y)
    {
        var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
        var layer=board.ConvoyWalls(Hull.Worker);
        var lane=new Duel.RouteBatch.Lane();
        Battlefield.CornerRows graph;
        using(new Battlefield.RouteStorage.Lease(game.Navigation))
        {
            graph=Battlefield.MarchGraph(game,board,layer,goal,y,lane)!;
            lane.ReserveApproaches(game);
        }
        int n=graph.Prepared;
        Path? Search(int offset,bool project)
        {
            lane.BeginGroup();
            // Stage only the measured demand, either enough to integrate
            // or a new group below the price of the full reverse pass.
            lane.Remaining=offset==0 ? 2 : 1;
            lane.Samples=project ? 1 : 0;
            lane.ForecastRows=project ? n*n : 0;
            return Battlefield.Route(start,y+offset,goal,y,null,board,layer.Boxes,halfX:layer.HalfX,
                halfY:layer.HalfY,index:layer.Index,game:game,batch:lane,land:layer);
        }
        Require(Search(0,false) is {Count:>1} && graph.Destination is {HasSuffixes:true,Guided:false} &&
            graph.Distance.Span.Slice(0,n).ToArray().Any(v=>v>0 && !double.IsInfinity(v)),
            "Missing managed route suffix before handoff");
        var allocator=new Duel.GridAllocator();
        using(game.OwnActorColumns(allocator))
        {
            using(new Battlefield.RouteStorage.Lease(game.Navigation))
            {
                lane.ReserveApproaches(game);
                _=Battlefield.CornerRows.Get(game,board,layer.Boxes,layer.HalfX,layer.HalfY,
                    layer.Grade,layer.Forward,goal,y);
            }
            allocator.ShortMask=true;
            try { Search(1,true); throw new Exception("Accepted the short integration mask"); }
            catch(InvalidOperationException e) when(e.Message=="Incomplete phase column.") { }
            Require(!allocator.ShortMask && graph.Tiles is {Ready:false} && graph.Successors.Span.Length>=n &&
                graph.Distance.Span.Slice(0,n).ToArray().All(v=>v==0),"Missed discarded suffix at handoff");
            Require(graph.Destination is {HasSuffixes:false,Guided:false},"Interrupted field retained stale route prices");
            for(int i=1;i<=2;i++)
            {
                Battlefield.ColdRoutes();
                var expected=Duel.FieldRoute(start,y+i,goal,y,board);
                var actual=Search(i,i==2);
                Require(expected!=null && actual!=null && expected.SequenceEqual(actual) &&
                    Battlefield.SuffixCuts==0 && graph.Destination!.Guided==(i==2),"Wrong route after interrupted field");
            }
        }
        Require(allocator.Live==0,"Interrupted route left a live column");
    }

    // Reuse a real lane across a new goal, a different hull profile and
    // a deliberately sealed endpoint. A previous group's finite suffixes
    // must never survive rebinding, even when the arrays retain their size.
    private static void ForwardCertificates(RidgeMap board,int start,int target,int y)
    {
        var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
        using var held=new Battlefield.RouteStorage.Lease(game.Navigation);
        var writer=new Duel.RouteBatch.Lane();
        var lane=new Duel.RouteBatch.Lane();
        var worker=board.ConvoyWalls(Hull.Worker);
        var thimble=board.ConvoyWalls(Hull.Thimble);
        Require(worker.HalfX!=thimble.HalfX,"Missing distinct march clearance profiles");
        // A late proof can cross the small-graph boundary for this member
        // alone. Earlier cuts and the last member have no such credit.
        const int small=Battlefield.SmallGraph;
        Require(Battlefield.ShareSuffix(small,1,2) && !Battlefield.ShareSuffix(small,0,2) &&
            !Battlefield.ShareSuffix(small,1,1),"Late cut discarded a shareable route suffix");
        // Check every legal directed edge without the search, sector
        // directory or cache. Consistency and h(goal)=0 imply a lower
        // bound on every path. Include equal-coordinate turns.
        void CheckBounds(Battlefield.CornerRows graph,RidgeMap.ClearanceLayer layer,int goal)
        {
            int n=graph.Prepared;
            var turns=graph.Corners.Span.Slice(0,n).ToArray();
            turns[0]=new Battlefield.Turn(goal,y,-1);
            var data=lane.Field.Landmark!.Span;
            var h=new double[n];
            double Leg(int i,int j)
            {
                double dx=(double)turns[i].X-turns[j].X,dy=(double)turns[i].Y-turns[j].Y;
                return Math.Sqrt(dx*dx+dy*dy);
            }
            int stronger=0,reachable=0;
            for(int i=0;i<n;i++)
            {
                Require(data[i]>=0 && !double.IsInfinity(data[i]),"Uninitialized landmark");
                if(data[i]>Leg(i,0)) stronger++;
                h[i]=Math.Max(Leg(i,0),data[i])*Battlefield.RouteDiscount;
            }
            for(int i=n;i<data.Length;i++)
                Require(double.IsNaN(data[i]),"Landmark escaped the current graph");
            bool Consistent()
            {
                if(h[0]!=0) return false;
                for(int i=1;i<n;i++)
                for(int j=0;j<n;j++)
                {
                    if(i==j) continue;
                    var a=turns[i]; var b=turns[j];
                    if(!Battlefield.Clear(layer.Boxes,a.X,a.Y,b.X,b.Y,survey:board,
                        halfX:layer.HalfX,halfY:layer.HalfY,index:layer.Index)) continue;
                    if(j==0) reachable=i;
                    if(h[i]>Leg(i,j)+h[j]) return false;
                }
                return true;
            }
            Require(stronger>0 && Consistent() && reachable!=0,"Invalid directed landmark");
            // Deliberate overestimate on a known final edge.
            h[reachable]=Leg(reachable,0)+1;
            Require(!Consistent(),"Accepted an overestimated final approach");
        }
        void Group(RidgeMap.ClearanceLayer layer,int goal,bool sealedGoal=false)
        {
            Path? Search(int offset,Duel.RouteBatch.Lane? batch)=>Battlefield.Route(start,y+offset,goal,y,null,board,
                layer.Boxes,halfX:layer.HalfX,halfY:layer.HalfY,index:layer.Index,batch:batch,land:layer);
            Battlefield.ColdRoutes();
            long cold=Battlefield.ForwardRows;
            var first=Search(0,null);
            Battlefield.ColdRoutes();
            var second=Search(1,null);
            cold=Battlefield.ForwardRows-cold;
            long prior=lane.Work.Scans;
            Battlefield.ColdRoutes();
            var graph=Battlefield.MarchGraph(game,board,layer,goal,y,writer)
                ?? throw new InvalidOperationException("Missing shared march graph");
            lane.Bind(game,graph);
            lane.BeginGroup();
            lane.Goal.Reset(goal,y,default);
            lane.Field.Reset();
            lane.Remaining=2;
            lane.ForecastRows=lane.Samples=0;
            Require(!lane.Goal.HasSuffixes && !lane.Goal.Guided && !lane.Goal.Learned,
                "Stale forward certificate on a new group");
            lane.Field.Landmark!.Span.Fill(double.NaN);
            var a=Search(0,lane);
            if(sealedGoal)
            {
                Require(first==null && a==null && !lane.Goal.HasSuffixes && !lane.Goal.Learned,
                    "Sealed goal retained a forward certificate");
                return;
            }
            Require(first is {Count:>1} && a!=null && first.SequenceEqual(a) && lane.Goal.HasSuffixes &&
                !lane.Goal.Guided && Battlefield.SuffixCuts==0,"First member did not publish a legal suffix");
            lane.Remaining--;
            lane.Samples++;
            // Deliberately retain only the last proved bend. It is hidden
            // from the next start but visible from its first settled turn.
            bool behind=layer==worker && goal==target;
            if(behind)
            {
                Require(lane.Goal.Learned,"No repeated-search landmark on the fixed goal");
                CheckBounds(graph,layer,goal);
                Require(a!.Count>2,"Missing two-bend control");
                var last=a.Reverse().Skip(1).First();
                var prices=lane.Distance.Span.Slice(0,graph.Prepared);
                foreach(var point in graph.Corners.Span.Slice(1,graph.Prepared-1))
                    if((uint)point.Row<(uint)prices.Length && (point.X,point.Y)!=last)
                        prices[point.Row]=double.PositiveInfinity;
            }
            var b=Search(1,lane);
            if(behind)
            {
                // The final forward chain must actually use its ordered
                // turn bounds after compaction, including the hidden bend.
                int tightened=0;
                var chain=lane.Search.Span;
                for(int i=chain[0].Via;i>=0;i=chain[i].Via)
                {
                    var node=chain[i];
                    double dx=(double)goal-node.X,dy=(double)y-node.Y;
                    double line=Math.Sqrt(dx*dx+dy*dy);
                    double price=lane.Field.Landmark!.Span[node.TurnIndex];
                    Require(node.Remaining==Math.Max(line,price)*Battlefield.RouteDiscount,
                        "Missed a directed landmark on the forward chain");
                    if(price>line) tightened++;
                }
                Require(tightened>0,"No stronger landmark on the repeated forward chain");
                long measured=lane.Work.Scans-prior;
                Console.WriteLine($"Later suffix changed {Battlefield.RemappedTurns} predecessor ranks, "+
                    $"removed {Battlefield.RemovedRows} rows, visited {measured}, projected {lane.ForecastRows}/{cold}");
                Require(Battlefield.RemappedTurns>0 && Battlefield.SuffixCuts==1 &&
                    Battlefield.RemovedRows>0,"Did not compact after the first bend");
                Require(measured<cold && lane.ForecastRows==cold && lane.Goal.Scans==measured,
                    "Later suffix changed demand prediction or inflated observed scans");
            }
            else Require(lane.ForecastRows==lane.Work.Scans-prior,"First-hop proof inflated demand");
            Require(second!=null && b!=null && second.SequenceEqual(b) && Battlefield.SuffixCuts==1 &&
                Battlefield.RemovedRows>0 && !lane.Goal.Guided,"Second member lost its exact forward proof");
        }
        Group(worker,target);
        Group(worker,target-1);
        Group(thimble,target+worker.HalfX-thimble.HalfX);
        var original=board;
        board=original.WithSites(original.Structures.Append(new RidgeSite(-1,0,Hull.Base,target,y,1,1)).ToArray(),
            original.Supports);
        Group(board.ConvoyWalls(Hull.Worker),target,true);
        board=original;
        Group(worker,target);
    }

    // Build the actual worker graph. An independent dense pass prices
    // every legal incoming edge directly. A second pass without masks
    // is the reference cost of the previous tiled implementation.
    private static long CheckIncoming(RidgeMap board,int tx,int ty)
    {
        var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
        using var lease=new Battlefield.RouteStorage.Lease(game.Navigation);
        var layer=board.ConvoyWalls(Hull.Worker);
        var graph=Battlefield.MarchGraph(game,board,layer,tx,ty,new Duel.RouteBatch.Lane())!;
        graph.SectorSeen=true;
        graph.PrepareTiles(game,board,false);
        var directory=graph.Tiles!;
        bool Exact(int a,int b,double x,double y,int gx,int gy) =>
            Battlefield.Clear(layer.Boxes,x,y,gx,gy,survey:board,halfX:layer.HalfX,halfY:layer.HalfY,index:layer.Index);
        bool Edge(int a,int b,double x,double y,int gx,int gy) => a<0 || b<0 ?
            Exact(a,b,x,y,gx,gy) : graph.Allows(game,board,layer.Index,a,b,x,y,gx,gy);
        // Write only A -> B. Even if physical visibility is symmetric,
        // B -> A must still be unknown until it has its own proof.
        var turns=directory.Points;
        var a=turns[1];
        int second=2;
        while(second<turns.Length && Exact(a.Row,turns[second].Row,a.X,a.Y,turns[second].X,turns[second].Y)) second++;
        Require(second<turns.Length,"Missing directed obstruction");
        var b=turns[second];
        static bool Candidate(Battlefield.CornerRows.Incoming input,int from,int to)=>
            input.Candidates(to,from>>4,1u<<((from&15)*2))!=0;
        var input=new Battlefield.CornerRows.Incoming(graph,directory,turns);
        Require(Candidate(input,a.Row,b.Row) && Candidate(input,b.Row,a.Row) &&
            !Edge(a.Row,b.Row,a.X,a.Y,b.X,b.Y) && !Candidate(input,a.Row,b.Row) && Candidate(input,b.Row,a.Row),
            "A directed rejection crossed into its untested reverse edge");

        // The forward walk borrows the same directed words. Unknown
        // reverse, dynamic and unrepresented legs must still reach Edge.
        var published=new Battlefield.CornerRows.Incoming(graph,turns);
        Require(!published.Possible(a.Row,b.Row,out bool blocked) && !blocked &&
            published.Possible(b.Row,a.Row,out bool reverse) && !reverse &&
            published.Possible(a.Row,a.Row,out bool proven) && proven &&
            published.Possible(-1,b.Row,out bool first) && !first &&
            published.Possible(a.Row,-1,out bool final) && !final &&
            published.Possible(published.Rows,a.Row,out bool beyond) && !beyond,
            "A forward leg borrowed a reversed, dynamic or unproved edge");
        // A different table with the same map, width and exact points is
        // still foreign. Never borrow its mutable clearance cells.
        var twin=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
        var other=Battlefield.MarchGraph(twin,board,layer,tx,ty,new Duel.RouteBatch.Lane())!;
        Require(other.Prepared==graph.Prepared && other!=graph,"Missing equal-size ownership control");
        try
        {
            _=new Battlefield.CornerRows.Incoming(other,directory,turns);
            throw new Exception("A foreign table supplied incoming clearance");
        }
        catch(ArgumentException e) when(e.ParamName=="graph") { }

        try
        {
            _=new Battlefield.CornerRows.Incoming(other,turns);
            throw new Exception("A foreign table supplied forward clearance");
        }
        catch(ArgumentException e) when(e.ParamName=="graph") { }

        int turnsLength=turns.Length;
        long Verify(int y,bool usable)
        {
            var points=directory.Points;
            int n=points.Length;
            var goal=new Battlefield.Turn(tx,y,-1);
            // A lane can own a much longer backing column than the
            // current search. Poison it and protect the unused suffix.
            var scratch=new Battlefield.Corner[Battlefield.CornerRows.Limit];
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(scratch.AsSpan()).Fill(0xa5);
            var canary=System.Runtime.InteropServices.MemoryMarshal.AsBytes(scratch.AsSpan(n)).ToArray();
            var costs=new double[n];
            var next=new ushort[n];
            var price=new double[n];
            var exit=new ushort[n];
            // Scan Dijkstra on the real points. Visit unresolved IDs in
            // order, compute each forward price directly and count pairs
            // here, without the production heap, masks or relaxation.
            var done=new bool[n];
            Array.Fill(costs,double.PositiveInfinity);
            Array.Fill(next,Battlefield.NoExit);
            costs[0]=0;
            next[0]=Battlefield.AtGoal;
            int settled=0,relaxed=0,pairs=0;
            while(true)
            {
                int j=-1;
                for(int i=0;i<n;i++)
                    if(!done[i] && costs[i]<(j<0 ? double.PositiveInfinity : costs[j])) j=i;
                if(j<0) break;
                done[j]=true;
                settled++;
                var end=j==0 ? goal : points[j];
                for(int i=1;i<n;i++)
                {
                    if(done[i]) continue;
                    pairs++;
                    var start=points[i];
                    double dx=(double)start.X-end.X,dy=(double)start.Y-end.Y;
                    double candidate=costs[j]+Math.Sqrt(dx*dx+dy*dy);
                    if(candidate>=costs[i] || !Exact(start.Row,end.Row,start.X,start.Y,end.X,end.Y)) continue;
                    costs[i]=candidate;
                    next[i]=(ushort)j;
                    relaxed++;
                }
            }
            bool Match()=>costs.SequenceEqual(price) && next.SequenceEqual(exit);
            var prior=Battlefield.IntegrateTurns(points,goal,directory,scratch,price,exit,Edge);
            Require(Match() && prior.Pairs(n)==pairs,"Cold integrated label or successor mismatch");
            var work=Battlefield.IntegrateTurns(points,goal,directory,scratch,price,exit,Edge,graph);
            Require(Match() && work.Relaxed==relaxed && work.Settled==settled && work.Pairs(n)==pairs,
                "Incoming discovery changed a price, tie, reachability or future eligibility");
            // Deliberately withhold a legal final edge. Even if an equal
            // cost remains possible, the missing successor must be visible.
            if(usable && y==ty && n==turnsLength)
            {
                int goalStep=Array.IndexOf(next,(ushort)0);
                Require(goalStep>0,"Missing final edge control");
                int source=points[goalStep].Row;
                bool Omit(int from,int to,double x,double sy,int gx,int gy) =>
                    !(from==source && to<0) && Edge(from,to,x,sy,gx,gy);
                Battlefield.IntegrateTurns(points,goal,directory,scratch,price,exit,Omit,graph);
                Require(exit[goalStep]!=0 && !Match(),"Missing legal final edge escaped independent scan");
                Console.WriteLine($"Independent Dijkstra {n} turns, {pairs} pairs, missing approach rejected");
            }
            long before=prior.Bounds+prior.Visits;
            long after=work.Bounds+work.Visits+work.IndexRows+work.MaskWords;
            Require(usable ? work.Incoming>0 && work.MaskWords>0 && after<before :
                work.Incoming==0 && work.MaskWords==0 && work.Visits==prior.Visits && work.Bounds==prior.Bounds,
                $"Incoming scan {n}: {work.Incoming} selected, {after}/{before} probes");
            Require(System.Runtime.InteropServices.MemoryMarshal.AsBytes(scratch.AsSpan(n)).SequenceEqual(canary),
                "Incoming clearance used a later search's scratch");
            return before;
        }
        long reference=Verify(ty,true)+Verify(ty+1,true);
        // Stage an alias of a real corner, then remove its cache ID.
        // The first must remain in the heap, the second must use tiles.
        int count=graph.Prepared;
        directory.Clear();
        var points=graph.Corners.Reserve(game,count+1,count);
        points[count]=a;
        graph.Prepared=count+1;
        graph.PrepareTiles(game,board,false);
        Verify(ty,true);
        directory.Clear();
        // Stage a sparse ID on each side of the borrowed prefix.
        // Both have valid clearance rows. Only the first fits the tail.
        int room=Battlefield.IncomingRoom(count+1);
        Require(room>0 && room<Battlefield.CornerRows.Limit,"Missing partial scratch control");
        for(int row=room-1;row<=room;row++)
        {
            Require(Edge(row,row,a.X,a.Y,a.X,a.Y),"Sparse row failed its own clearance");
            points[count]=new Battlefield.Turn(a.X,a.Y,row);
            graph.PrepareTiles(game,board,false);
            Require(new Battlefield.CornerRows.Incoming(graph,directory,directory.Points).Rows>row,
                "Missing valid sparse edge row");
            Verify(ty,row<room);
            directory.Clear();
        }
        Console.WriteLine($"Incoming scratch {room} rows, last slot, sparse fallback and canary verified");
        points[count]=new Battlefield.Turn(a.X,a.Y,-1);
        graph.PrepareTiles(game,board,false);
        Verify(ty,false);
        Console.WriteLine($"Directed incoming rows {count}, tiled reference {reference}, duplicate and fallback verified");
        return reference;
    }

    // Stage one regional objective and a sealed second goal so that the
    // actual scheduler uses separate lanes but no nearest-goal product.
    // Every delivered path is compared to a fresh exact search.
    private void RetainedGuides()
    {
        var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
        var commit=new Directive(Maneuver.Commit,1);
        Require(game.Apply(0,commit) && game.Apply(1,commit),"Regional march admission");
        int start=X-13000,y=Y,edge=X,goal=X+13000;
        var (cutSource,board)=game.StageRouteCut(1,X,y);
        FieldLifetime(board,goal,y);
        if(Environment.ProcessorCount<=1 || game.CandidateKernel.Serial) return;
        int nodes=game.MarchGraphSize(1,goal,y);
        Battlefield.ColdRoutes();
        long priorRows=Battlefield.ForwardRows;
        Require(Duel.FieldRoute(start,y,goal,y,board)?.Count>1,"Missing retained field detour");
        long firstRows=Battlefield.ForwardRows-priorRows;
        Require(firstRows>0,"Retained field never searched for a detour");
        int size=Math.Max(RidgeFormation.RegionalMinimum,1+(int)(((long)nodes*nodes+firstRows-1)/firstRows));
        var orders=new Directive[size+2];
        var paths=new Path[size];
        for(int i=0;i<orders.Length;i++)
        {
            int id=game.StageScaleActor(1,Hull.Worker,(start,y+i));
            orders[i]=new Directive(Maneuver.March,id,i<size ? goal : edge,y);
            if(i>=size) continue;
            Battlefield.ColdRoutes();
            paths[i]=Duel.FieldRoute(start,y+i,goal,y,board) ?? throw new Exception("Missing regional detour");
        }
        var batch=game.Navigation.Marches;
        board=game.StageRouteCutReport(1,cutSource);
        using var workers=RidgePreparation.Control(2);
        var allocator=new Duel.GridAllocator();
        using(game.OwnActorColumns(allocator))
        {
            // A failed lane and failed fallback cannot publish a field.
            batch.OnGroup=_=>throw new InvalidOperationException("Discard staged guide");
            try
            {
                game.BeginPreparedMarch(1,orders);
                throw new Exception("Expected interrupted guide lease");
            }
            catch(InvalidOperationException ex) when(ex.Message=="Discard staged guide") { }
            finally { batch.OnGroup=null; }
            bool loaded=false;
            // Even the first scan of every build visits all n-1 turns.
            // Pay the graph's existing dense discovery threshold in full.
            for(int pass=0;pass<=3*nodes+1 && !loaded;pass++)
            {
                var prior=game.PreparedMarchWork;
                batch.ShortArena=pass==0;
                try
                {
                    game.BeginPreparedMarch(1,orders);
                    try
                    {
                        var work=game.PreparedMarchWork;
                        long builds=work.Guides-prior.Guides,saves=work.GuideSaves-prior.GuideSaves;
                        long loads=work.GuideLoads-prior.GuideLoads;
                        Require(work.Scheduled-prior.Scheduled==2 && builds+loads==1 &&
                            saves==(pass==0 ? 1 : 0) && work.GuideCopyRows-prior.GuideCopyRows==(loads+saves)*nodes &&
                            work.SharedSamples==prior.SharedSamples && work.Guided>prior.Guided,
                            $"Regional field admission at {pass}, builds {builds}, saves {saves}, loads {loads}");
                        loaded=loads==1;
                        if(loaded)
                            Require(work.ReverseRows==prior.ReverseRows && work.ReverseTileBounds==prior.ReverseTileBounds &&
                                work.ApproachTests>prior.ApproachTests && work.Scans>prior.Scans,
                                "Warm field bypassed final approaches or still integrated");
                        for(int i=0;i<size;i++)
                            Require(game.Apply(1,orders[i]) && game.DeliveredTurns(orders[i].Unit).SequenceEqual(paths[i]),
                                "Retained field changed an ordered march");
                    }
                    finally { game.EndPreparedMarch(); }
                }
                finally { batch.ShortArena=false; }
                foreach(var order in orders.AsSpan(0,size))
                    Require(game.Apply(1,new Directive(Maneuver.Stop,order.Unit)),"Reset regional march");
            }
            Require(loaded,"Repeated regional detour did not restore an earned guide");
            Console.WriteLine($"Retained regional field {nodes} rows, {size} exact marches");
        }
        Require(allocator.Live==0,"Retained guide survived native retirement");
    }

    private sealed class ShortExitAllocator : IActorAllocator
    {
        internal readonly Duel.GridAllocator Store=new();
        internal bool Short;
        public IActorList<T> AllocateList<T>(int count) where T:unmanaged => Store.AllocateList<T>(count);
        public IActorColumn<T> Allocate<T>(int count,bool bits=false) where T:unmanaged
        {
            if(Short && typeof(T)==typeof(ushort)) { Short=false; count--; }
            return Store.Allocate<T>(count,bits);
        }
    }

    // Stage only the earned-work marker and excess claims. The retained
    // distances and exits come from the production directed resolver.
    private static void FieldLifetime(RidgeMap board,int tx,int ty)
    {
        var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
        using var hold=new Battlefield.RouteStorage.Lease(game.Navigation);
        var layer=board.ConvoyWalls(Hull.Worker);
        var scratch=new Duel.RouteBatch.Lane();
        var graph=Battlefield.MarchGraph(game,board,layer,tx,ty,scratch)!;
        int n=graph.Prepared;
        graph.SectorSeen=true;
        graph.PrepareTiles(game,board,false);
        graph.Charge(3L*n*(n-1));
        var fields=graph.Fields=new Battlefield.GoalFields(graph);
        var price=new double[n];
        var exits=new ushort[n];
        bool Clear(int a,int b,double sx,double sy,int x,int y) =>
            Battlefield.Clear(layer.Boxes,sx,sy,x,y,survey:board,halfX:layer.HalfX,halfY:layer.HalfY,index:layer.Index);
        Battlefield.IntegrateTurns(graph.Corners.Span.Slice(0,n),new Battlefield.Turn(tx,ty,-1),null,
            new Battlefield.Corner[n],price,exits,Clear);
        int last=Battlefield.GoalFields.Capacity(n);
        Require(last>0 && last*n<=Battlefield.GoalFields.Rows && (last+1)*n>Battlefield.GoalFields.Rows &&
            Battlefield.GoalFields.Capacity(Battlefield.SmallGraph)==0 &&
            Battlefield.GoalFields.Capacity(Battlefield.CornerRows.Limit)>0 &&
            Battlefield.GoalFields.Capacity(Battlefield.CornerRows.Limit+1)==0,"Unbounded retained turns");
        fields.Begin(game,board,layer,1,last+1);
        for(int i=1;i<last;i++) Require(fields.Claim(tx,ty+i)==i,"Unstable claim order");
        Require(fields.Claim(tx,ty)==last && fields.Claim(tx-1,ty)==0,"Accepted a field past the last slot");
        var points=graph.Corners.Span.Slice(0,n);
        try
        {
            _=fields.Transfer(last,1,board,layer,tx,ty,points,price,exits.AsSpan(1),save:true);
            throw new Exception("Accepted a truncated successor field");
        }
        catch(ArgumentException e) when(e.Message=="Incomplete retained field.") { }
        Require(fields.Transfer(last,1,board,layer,tx,ty,points,price,exits,save:true),"Missed last field");
        Require(!fields.Transfer(last,1,board,layer,tx,ty,points,price,exits,false),
            "Unjoined writer exposed a new guide");
        fields.Discard();
        Require(!fields.Transfer(last,1,board,layer,tx,ty,points,price,exits,save:false) &&
            fields.Transfer(last,1,board,layer,tx,ty,points,price,exits,save:true),"Retry read an unpublished field");
        fields.Close(true);
        var allocator=new ShortExitAllocator();
        using(game.OwnActorColumns(allocator))
        {
            allocator.Short=true;
            try
            {
                fields.Begin(game,board,layer,1,1);
                throw new Exception("Accepted a short exit handoff");
            }
            catch(InvalidOperationException e) when(e.Message=="Incomplete phase column.") { }
            Require(!allocator.Short,"Missed the short exit handoff");
            fields.Begin(game,board,layer,1,1);
            var copy=new double[n];
            var next=new ushort[n];
            Require(fields.Find(tx,ty)==last && fields.Transfer(last,1,board,layer,tx,ty,points,copy,next,false) &&
                copy.SequenceEqual(price) && next.SequenceEqual(exits),"Price or direction changed during handoff");
            var foreign=points.ToArray();
            foreign[n-1]=new Battlefield.Turn(tx,ty,-1);
            var other=board.WithPassages(board.Open(0) ? board.OpenMask.Without(0) : board.OpenMask.With(0));
            Require(!fields.Transfer(last,0,board,layer,tx,ty,points,copy,next,false) &&
                !fields.Transfer(last,1,other,layer,tx,ty,points,copy,next,false) &&
                !fields.Transfer(last,1,board,board.ConvoyWalls(Hull.Thimble),tx,ty,points,copy,next,false) &&
                !fields.Transfer(last,1,board,layer,tx,ty+1,points,copy,next,false) &&
                !fields.Transfer(last,1,board,layer,tx,ty,foreign,copy,next,false),
                "Foreign seat, passage, hull, goal or equal-sized turns reused a field");
            fields.Close(true);
            // Evict and recycle this exact table even though its original
            // graph, report and goal all return unchanged.
            for(int i=1;i<2*Battlefield.CornerRows.Tables;i++)
                _=Battlefield.CornerRows.Get(game,board,Array.Empty<Box>(),layer.HalfX+i,layer.HalfY+i);
            var rebound=Battlefield.MarchGraph(game,board,layer,tx,ty,scratch)!;
            Require(rebound==graph,"Missed retained field rebinding");
            fields.Begin(game,board,layer,1,1);
            Require(fields.Find(tx,ty)==0,"Table eviction left an old border or deck live");
            // Repopulate before each independent invalidation. Checking
            // only a foreign reader during the old lease would miss a key
            // inherited by a newly authorized writer.
            var fresh=graph.Corners.Span.Slice(0,n);
            Require(fields.Transfer(fields.Claim(tx,ty),1,board,layer,tx,ty,fresh,price,exits,true),
                "Could not restore the original geometry control");
            fields.Close(true);
            fields.Begin(game,board,layer,0,1);
            Require(fields.Find(tx,ty)==0,"New seat inherited a different issuer's guide");
            Require(fields.Transfer(fields.Claim(tx,ty),0,board,layer,tx,ty,fresh,price,exits,true),
                "Could not repopulate the new seat");
            fields.Close(true);
            var otherLayer=new RidgeMap.ClearanceLayer(board,-1,layer.HalfX,layer.HalfY,layer.Boxes);
            fields.Begin(game,board,otherLayer,0,1);
            Require(fields.Find(tx,ty)==0,"Same-width foreign clearance inherited a guide");
            fields.Close(true);
        }
        Require(allocator.Store.Live==0,"Exit handoff retained native storage");
    }

    private void MarchGroups()
    {
        var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
        var commit=new Directive(Maneuver.Commit,1);
        Require(game.Apply(0,commit) && game.Apply(1,commit),"Shared march admission");
        int start=X-13000,y=Y,edge=X,target=X+13000;
        // Leave the same 3 m opening to the flank sites as between
        // adjacent sites in each row. The shallower obstruction admits
        // a near-straight landmark approach on the seated map, giving
        // neither of these adjacent goals a useful extra bound.
        var (cutSource,board)=game.StageRouteCut(1,X,y,halfDepth:3000);
        ForwardCertificates(board,start,target,y);
        InterruptedIntegration(board,start,target,y);
        int nodes=game.MarchGraphSize(1,target,y);
        Require(nodes>Battlefield.SmallGraph,"March fixture has no eligible directed graph");
        // The linked lists are visited tail first. Price each leading
        // query cold, then size the two groups so the next start pays for
        // the real graph's full reverse pass under the production rule.
        int size=RidgeFormation.RegionalMinimum/2;
        for(int j=0;j<2;j++)
        {
            Battlefield.ColdRoutes();
            long before=Battlefield.ForwardRows;
            var path=Duel.FieldRoute(start,y+j,target,y+j,board);
            long scans=Battlefield.ForwardRows-before;
            Require(path?.Count>1 && scans>0,"Missing long prepared march control");
            size=Math.Max(size,1+(int)(((long)nodes*nodes+scans-1)/scans));
        }
        const int blocked=2;
        int moving=2*size,count=moving+blocked;
        var orders=new Directive[count];
        var expected=new Path?[count];
        long independent=0;
        for(int i=0;i<count;i++)
        {
            // The last same-goal query repeats a start. Both actors
            // must receive independent routes from one retained range.
            int index=i==0 ? 2 : i;
            int sy=y+(moving-2-index/2*2)+index%2;
            int id=game.StageScaleActor(1,Hull.Worker,(start,sy));
            orders[i]=i<moving ? new Directive(Maneuver.March,id,target,y+i%2) :
                new Directive(Maneuver.March,id,edge,y);
            Battlefield.ColdRoutes();
            long before=Battlefield.ForwardRows;
            expected[i]=Duel.FieldRoute(start,sy,orders[i].X,orders[i].Y,board);
            if(i>0) independent+=Battlefield.ForwardRows-before;
            Require((expected[i]!=null)==(i<moving),"Map edge failed to distinguish a blocked march");
        }
        board=game.StageRouteCutReport(1,cutSource);
        nodes=game.MarchGraphSize(1,target,y);
        (long Turns,long NoPath)? reference=null;
        long? singleScans=null,sharedScans=null;
        (long Guides,long Guided)? individual=null;
        long tiledWork=CheckIncoming(board,target,y);
        var lease=new Duel.GridAllocator();
        using(game.OwnActorColumns(lease))
        {
            // A retained blocked edge must not survive a new group,
            // including a reused worker after a failed dispatch.
            var probe=new Duel.RouteBatch.Lane();
            probe.ReserveApproaches(game);
            int last=Battlefield.CornerRows.Limit-1;
            probe.BeginGroup();
            probe.RememberApproach(0,false);
            probe.RememberApproach(last,true);
            Require(probe.Approach(0)==false && probe.Approach(last)==true,"Lost packed approach boundary");
            probe.RememberApproach(last+1,true);
            Require(probe.Approach(last+1)==null && probe.Approach(0)==false,"Approach overflow aliased a valid row");
            probe.BeginGroup();
            probe.RememberApproach(1,true);
            Require(probe.Approach(0)==null && probe.Approach(last)==null && probe.Approach(1)==true,
                "Retained a prior group's answer after recycled or untouched word");
            var batch=game.Navigation.Marches;
            bool eligible=Environment.ProcessorCount>1 && !game.CandidateKernel.Serial;
            void Compare(int workers,bool reverse=false,bool retry=false)
            {
                using var policy=RidgePreparation.Control(workers,reverse);
                var before=game.PreparedMarchWork;
                if(before.Used>0)
                    foreach(var order in orders.AsSpan(0,moving))
                        Require(game.Apply(1,new Directive(Maneuver.Stop,order.Unit)),"Reset interleaved goal");
                long field=Battlefield.FieldCuts,suffixStart=Battlefield.SuffixCuts;
                long cutRows=Battlefield.CutRows,removed=Battlefield.RemovedRows,proof=Battlefield.ProofRows;
                long visits=Battlefield.FlowVisits,bounds=Battlefield.FlowBounds;
                long masks=Battlefield.FlowMasks,index=Battlefield.FlowIndex,selected=Battlefield.FlowIncoming;
                long settled=Battlefield.FlowSettled,relaxed=Battlefield.FlowRelaxed;
                game.BeginPreparedMarch(1,orders);
                try
                {
                    var work=game.PreparedMarchWork;
                    bool scheduled=eligible && workers>1;
                    const int groups=3;
                    Require(work.Groups-before.Groups==groups && work.Prepared-before.Prepared==count &&
                        work.Scheduled-before.Scheduled==(scheduled ? groups : 0) &&
                        work.Retries-before.Retries==(retry ? 1 : 0),"Group scheduling, recovery or counters");
                    var delta=(Guides:work.Guides-before.Guides,Guided:work.Guided-before.Guided,
                        Rows:work.ReverseRows-before.ReverseRows,Scans:work.Scans-before.Scans,
                        Turns:work.Turns-before.Turns,NoPath:work.NoPath-before.NoPath);
                    long goals=work.GoalTests-before.GoalTests,hits=work.GoalHits-before.GoalHits;
                    long edges=work.ApproachTests-before.ApproachTests,reused=work.ApproachHits-before.ApproachHits;
                    Require(goals==groups && hits==count-groups-(work.Aliases-before.Aliases) &&
                        edges>0 && reused>0,
                        $"Expected one clearance per group and shared approaches, got {goals}+{hits} goals and {edges}+{reused} edges");
                    if(workers==1)
                        Console.WriteLine($"Serial clearance tests/hits goals={goals}/{hits} approaches={edges}/{reused}");
                    // On the first parallel cut only the writer can build
                    // the directory, after its lanes return real demand.
                    long multi=work.SharedSamples-before.SharedSamples;
                    if(workers==1)
                    {
                        // Include each extra proof read, initialization, suffix
                        // step and compaction row. Compare like starts, omitting
                        // the duplicate that already aliases an installed route.
                        long cuts=Battlefield.CutRows-cutRows,extra=Battlefield.ProofRows-proof;
                        long integrated=Battlefield.FieldCuts-field,suffix=Battlefield.SuffixCuts-suffixStart;
                        string detail=$"Forward samples {multi}, integrated={integrated}, suffix={suffix}, "+
                            $"scans={delta.Scans}/{independent}, cutRows={cuts}, proofRows={extra}, "+
                            $"removed={Battlefield.RemovedRows-removed}";
                        Console.WriteLine(detail);
                        Require((multi==0 ? integrated>0 : suffix>0) && Battlefield.RemovedRows>removed &&
                            delta.Scans+cuts+extra<independent,"Unpaid forward pruning. "+detail);
                    }
                    long dense=delta.Guides*nodes*(nodes-1);
                    Require(delta.Scans>0 && delta.Turns==expected.Sum(path=>path?.Count??0) &&
                        delta.NoPath==blocked && work.Overflows==before.Overflows,
                        $"Incomplete march accounting {delta} on {nodes} nodes");
                    if(multi>0)
                    {
                        long builds=work.SharedBuilds-before.SharedBuilds;
                        long reuse=work.SharedReuses-before.SharedReuses;
                        long links=work.PortalArcs-before.PortalArcs;
                        long reads=work.SharedEdges-before.SharedEdges;
                        long seeds=work.SharedSeeds-before.SharedSeeds;
                        Require(work.SharedGoals-before.SharedGoals==2 && builds+reuse==1 &&
                            work.LandmarkHits>before.LandmarkHits && work.PortalProbes>before.PortalProbes &&
                            work.UnsharedGroups-before.UnsharedGroups==1 && delta.Guides==builds && delta.Guided==multi && multi==moving-1 && delta.Rows==0 &&
                            work.SharedRepairs==before.SharedRepairs && work.PortalOverflow==before.PortalOverflow,
                            $"Expected one compatible set for {moving-1} starts, got {multi} samples and {delta}, "+
                            $"goals={work.SharedGoals-before.SharedGoals} builds/reuses={builds}/{reuse} "+
                            $"landmark hits={work.LandmarkHits-before.LandmarkHits} probes={work.PortalProbes-before.PortalProbes} "+
                            $"unshared={work.UnsharedGroups-before.UnsharedGroups} repairs={work.SharedRepairs-before.SharedRepairs} "+
                            $"overflow={work.PortalOverflow-before.PortalOverflow}");
                        if(builds>0)
                        {
                            Require(links>0 && work.CrossTile>before.CrossTile && work.LandmarkEdges>before.LandmarkEdges &&
                                reads>0 && seeds>0 && work.SharedRelaxed>before.SharedRelaxed,
                                "Shared destinations bypassed directed portals or the landmark");
                            Console.WriteLine($"Portal graph {work.PortalTests-before.PortalTests} tests, {links} arcs, "+
                                $"{work.CrossTile-before.CrossTile} across tiles, {work.LandmarkEdges-before.LandmarkEdges} landmark visits, "+
                                $"{seeds} terminal tests, {reads} integration visits, {multi} samples, "+
                                $"{work.LandmarkHits-before.LandmarkHits} tighter bounds, {delta.Scans} scans");
                        }
                        else Require(links==0 && reads==0 && seeds==0 && work.PortalTests==before.PortalTests &&
                            work.LandmarkEdges==before.LandmarkEdges,"Unchanged goals or graph repeated integration work");
                    }
                    else Require(delta.Guides==2 && delta.Guided>=delta.Guides &&
                        delta.Rows>=delta.Guides*(nodes-1) && delta.Rows<=dense,
                        $"Missing individual guide accounting {delta}");
                    long aliased=scheduled ? expected[0]!.Count : 0;
                    Require(work.Aliases-before.Aliases==(scheduled ? 1 : 0) &&
                        work.Stored-before.Stored==delta.Turns-aliased &&
                        work.Refills-before.Refills==(scheduled && batch.ShortArena ? 1 : 0),
                        "Live ranges overlapped, grew unnecessarily or copied a repeated start");
                    if(scheduled && batch.ShortArena)
                        Require(batch.ArenaSize==delta.Turns-aliased,"Overflow missed the exact reservation");
                    if(multi==0)
                    {
                        individual??=(delta.Guides,delta.Guided);
                        Require(individual.Value==(delta.Guides,delta.Guided),"Cold group changed guide work");
                    }
                    // A per-goal exact reverse field and a shared landmark
                    // supply different lower bounds. Both must beat the cold
                    // forward work. Repeat, reverse and interrupted runs of
                    // each algorithm owe exactly the same frontier work.
                    ref long? scans=ref (multi==0 ? ref singleScans : ref sharedScans);
                    scans??=delta.Scans;
                    Require(scans.Value==delta.Scans && delta.Scans<independent,
                        $"Joined frontier changed for {multi} shared starts: {scans} vs {delta.Scans}");
                    var same=(delta.Turns,delta.NoPath);
                    reference??=same;
                    Require(reference.Value==same,$"Joined march work {same} differs from {reference}");
                    if(multi==0)
                    {
                        long tileTests=work.ReverseTileBounds-before.ReverseTileBounds;
                        Require(delta.Rows<dense && tileTests>0 && delta.Rows+tileTests<=tiledWork,
                            $"Shared marches used {delta.Rows}/{dense} candidate visits, {tileTests} tile tests");
                        if(workers==1)
                        {
                            visits=Battlefield.FlowVisits-visits;
                            bounds=Battlefield.FlowBounds-bounds;
                            settled=Battlefield.FlowSettled-settled;
                            relaxed=Battlefield.FlowRelaxed-relaxed;
                            long full=settled*(nodes-1);
                            masks=Battlefield.FlowMasks-masks;
                            index=Battlefield.FlowIndex-index;
                            selected=Battlefield.FlowIncoming-selected;
                            Console.WriteLine($"Incoming exits {selected}, index visits {index}, mask words {masks}");
                            Require(bounds==tileTests && visits==delta.Rows && visits+bounds+index+masks<=tiledWork && tiledWork<full && relaxed>0,
                                $"Tile work {bounds}+{visits} did not beat {full} dense candidate visits");
                            Console.WriteLine($"Priced exits {visits}+{bounds}/{full} turn and tile visits, "+
                                $"{delta.Guides} builds, {delta.Guided} uses, {delta.Scans} forward scans, "+
                                $"{settled} settled, {relaxed} relaxations");
                        }
                    }
                    if(scheduled && !retry)
                    {
                        var joined=RidgePreparation.Last;
                        Require(joined.Requested==2 && joined.Completed==groups && joined.Peak>0 && !joined.Failed &&
                            (batch.OnGroup==null || joined.Lanes==1 || joined.Peak==2 && joined.Threads==2),
                            "Independent march groups failed to join");
                    }
                    for(int i=0;i<moving;i++)
                        Require(expected[i]!=null && game.Apply(1,orders[i]) &&
                            game.DeliveredTurns(orders[i].Unit).SequenceEqual(expected[i]!),
                            $"Interleaved prepared route changed at {i}");
                    Require(game.PreparedMarchWork.Used-before.Used==moving,"March bypassed ordered installation");
                }
                finally { game.EndPreparedMarch(); }
            }
            if(eligible)
            {
                batch.ShortArena=true;
                try { Compare(2); }
                finally { batch.ShortArena=false; }
                var first=game.PreparedMarchWork;
                Require(first.SharedTileBuilds==1 && first.Guides==2 && first.ReverseTileBounds>0 &&
                    game.Navigation.Tables.Any(t=>t is {SectorSeen:true} && t.Tiles?.Ready==true),
                    "Parallel guides did not share their first directory before the join");
                Console.WriteLine($"Cold parallel {first.SharedTileBuilds} directory, {first.Guides} guides, "+
                    $"{first.ReverseRows} turns + {first.ReverseTileBounds} tile bounds");
            }
            // Hold the first completed group until its peer also completes.
            // A contended global budget can still admit just one lane.
            using(var joined=new System.Threading.CountdownEvent(2))
            {
                if(eligible) batch.OnGroup=block=>
                {
                    if(block>=2) return;
                    joined.Signal();
                    joined.Wait(TimeSpan.FromSeconds(10));
                };
                try { Compare(2); }
                finally { batch.OnGroup=null; }
            }
            if(eligible) Require(game.Navigation.Tables.Any(t=>t?.Tiles is { } tiles && !tiles.Ranges.IsEmpty),
                "Repeated marches missed the shared tile directory");
            Compare(1);
            for(int i=0;i<2 && game.PreparedMarchWork.SharedBuilds==0;i++) Compare(1);
            Compare(2,true);
            Require(game.PreparedMarchWork.SharedBuilds==1 && game.PreparedMarchWork.SharedReuses>0 &&
                individual.HasValue && tiledWork>0,"Missing warm and cold route controls");
            if(eligible)
            {
                bool injected=false;
                batch.OnGroup=block=>
                {
                    if(block!=0 || injected) return;
                    injected=true;
                    throw new InvalidOperationException("Discard this prepared route");
                };
                Compare(2,true,true);
                Require(injected,"Missing group failure control");
                using var policy=RidgePreparation.Control(2);
                batch.OnGroup=_=>throw new InvalidOperationException("Retry refused");
                try
                {
                    game.BeginPreparedMarch(1,orders);
                    throw new InvalidOperationException("Failed retry published results");
                }
                catch(InvalidOperationException e) when(e.Message=="Retry refused") { }
                finally { batch.OnGroup=null; }
                long used=game.PreparedMarchWork.Used;
                Require(game.Apply(1,new Directive(Maneuver.Stop,orders[0].Unit)) &&
                    game.Apply(1,orders[0]) && game.PreparedMarchWork.Used==used &&
                    game.DeliveredTurns(orders[0].Unit).SequenceEqual(expected[0]!),
                    "A failed group left a published range on the command path");
                Compare(2);
            }
            game.BeginPreparedMarch(1,orders);
            game.EndPreparedMarch();
            int blocks=lease.Issued;
            game.BeginPreparedMarch(1,orders);
            game.EndPreparedMarch();
            Require(lease.Issued==blocks,"Repeated march grew settled ranges");
            var activeTurns=game.DeliveredTurns(orders[0].Unit);
            var wrong=Enumerable.Repeat(orders[0],game.UnitsForMarchTest()+1).ToArray();
            var old=game.PreparedMarchWork;
            game.BeginPreparedMarch(0,wrong);
            game.EndPreparedMarch();
            Require(game.PreparedMarchWork.Prepared==old.Prepared &&
                batch.RequestSize<=game.UnitsForMarchTest(),"Foreign duplicated hints retained private work");
            game.BeginPreparedMarch(1,orders);
            game.EndPreparedMarch();
            Require(activeTurns.SequenceEqual(game.DeliveredTurns(orders[0].Unit)) &&
                expected[2]!.SequenceEqual(game.DeliveredTurns(orders[2].Unit)),
                "Reusing march scratch changed a live actor or a shared start");
            // Replace one endpoint in the warmed compatible set. Keep
            // installation ordered and compare every full path independently.
            foreach(int offset in new[]{2,0})
            {
                var changed=orders.ToArray();
                var paths=expected.ToArray();
                for(int i=1;i<moving;i+=2)
                {
                    changed[i]=new Directive(Maneuver.March,orders[i].Unit,target,y+1+offset);
                    int sy=y+(moving-2-i/2*2)+i%2;
                    Battlefield.ColdRoutes();
                    paths[i]=Duel.FieldRoute(start,sy,changed[i].X,changed[i].Y,board);
                }
                foreach(var order in orders.AsSpan(0,moving))
                    Require(game.Apply(1,new Directive(Maneuver.Stop,order.Unit)),"Reset changed goals");
                var prior=game.PreparedMarchWork;
                game.BeginPreparedMarch(1,changed);
                try
                {
                    var work=game.PreparedMarchWork;
                    Require(work.SharedRepairs-prior.SharedRepairs==1 && work.SharedBuilds-prior.SharedBuilds==1 &&
                        work.PortalTests==prior.PortalTests && work.SharedSamples-prior.SharedSamples==moving-1 &&
                        work.LandmarkEdges==prior.LandmarkEdges && work.SharedSeeds>prior.SharedSeeds,
                        "Changing one slot rebuilt the graph or skipped its dependencies");
                    Console.WriteLine($"Changed slot {offset} invalidated {work.Invalidated-prior.Invalidated}, "+
                        $"{work.SharedEdges-prior.SharedEdges} edge visits, {work.SharedSeeds-prior.SharedSeeds} terminal tests");
                    for(int i=0;i<moving;i++)
                        Require(paths[i]!=null && game.Apply(1,changed[i]) &&
                            game.DeliveredTurns(changed[i].Unit).SequenceEqual(paths[i]!),
                            $"Repaired march changed at slot {offset} actor {i}");
                }
                finally { game.EndPreparedMarch(); }
            }

            // One repeated endpoint and many one-off goals both bypass
            // the multi-goal preparation. No choices or orders are committed.
            foreach(bool unique in new[]{false,true})
            {
                var hints=new Directive[moving];
                for(int i=0;i<moving;i++)
                    hints[i]=new Directive(Maneuver.March,orders[i].Unit,target,y+(unique ? i : 0));
                var prior=game.PreparedMarchWork;
                game.BeginPreparedMarch(1,hints);
                game.EndPreparedMarch();
                var work=game.PreparedMarchWork;
                Require(work.SharedGoals==prior.SharedGoals && work.SharedSamples==prior.SharedSamples &&
                    work.Groups-prior.Groups==(unique ? 0 : 1) &&
                    (unique ? work.Prepared==prior.Prepared : work.Guided>prior.Guided),
                    "Single or unique objectives entered multi-goal integration");
                Console.WriteLine($"Goals {(unique ? moving : 1)} builds={work.Guides-prior.Guides} "+
                    $"uses={work.Guided-prior.Guided} rows={work.ReverseRows-prior.ReverseRows}");
            }

            // A legal detour in a different tile comes first. The two
            // compatible endpoints must still reuse their warmed field.
            {
                int other=board.Top+((((y-board.Top)>>RidgeTileRanges.Shift)+1)<<RidgeTileRanges.Shift);
                var mixed=new Directive[count];
                for(int i=0;i<blocked;i++)
                    mixed[i]=new Directive(Maneuver.March,orders[moving+i].Unit,target,other);
                Array.Copy(orders,0,mixed,blocked,moving);
                var raster=new Battlefield.TurnTiles.Raster(board);
                var (leadTile,detourTile)=(raster.Cell(target,y),raster.Cell(target,other));
                Require(leadTile.Valid && detourTile.Valid && leadTile!=detourTile &&
                    Duel.FieldRoute(start,y-1,target,other,board)?.Count>1,"Missing isolated detour");
                var prior=game.PreparedMarchWork;
                game.BeginPreparedMarch(1,mixed);
                game.EndPreparedMarch();
                var work=game.PreparedMarchWork;
                Require(work.SharedGoals-prior.SharedGoals==2 && work.SharedReuses-prior.SharedReuses==1 &&
                    work.SharedSamples-prior.SharedSamples==moving-1 && work.UnsharedGroups-prior.UnsharedGroups==1,
                    "An unrelated leading goal vetoed the compatible tile");
            }

            // Recycle the real graph slot under the normal writer lease.
            // Neither its prior demand nor an open field may survive.
            using(var held=new Battlefield.RouteStorage.Lease(game.Navigation))
            {
                var table=game.Navigation.Tables.First(t=>t?.Network?.Ready==true);
                long retired=game.PreparedMarchWork.PortalEvictions;
                for(int i=1;i<=Battlefield.CornerRows.Tables;i++)
                    Battlefield.CornerRows.Get(game,board,Array.Empty<(int,int,int,int)>(),i,i);
                Require(!table.Network!.Ready && !table.Tiles!.Ready && !table.Earned &&
                    game.PreparedMarchWork.PortalEvictions>retired,"Recycled table kept stale route work");
            }
        }
        Require(lease.Live==0,"March ranges survived allocator retirement");
        try
        {
            game.BeginPreparedMarch(1,orders);
            throw new InvalidOperationException("Accessed retired march columns");
        }
        catch(ObjectDisposedException) { }
    }

    private const string OwnedRouteSituation="shared-route-owned-delivery";
    private const int DeliveryLeg=6000,DeliveryCutDepth=1400;
    internal sealed record OwnedRouteInputs(int Draw,int Seat,int Centre,int Start,int Goal,int Y,ulong Survey);

    internal static (Duel Game,OwnedRouteInputs Inputs) AuthorOwnedRoute()
    {
        // This check compares route storage. Give both searches the same
        // occupied authority even across processes and fresh invocations.
        var authority=DuelChecks.FreezeSupplyGeometry(RidgeMap.Reference);
        const int leg=DeliveryLeg,cutDepth=DeliveryCutDepth;
        // Pick only by geometric preconditions, before any order, price
        // or cache result can influence which delivery is exercised.
        (Duel Game,int Seat,int Centre,int Start,int Goal,int Y) DeliveryLane()
        {
            var commit=new Directive(Maneuver.Commit,1);
            int straight=0,chutes=0;
            var inspected=new HashSet<(int X,int Y)>();
            for(int draw=0;draw<authority.PairedDrawCount;draw+=authority.Capacity-1)
            {
                var candidate=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,survey:authority,deployments:draw);
                Require(candidate.Apply(0,commit) && candidate.Apply(1,commit),"Route admission");
                for(int seat=0;seat<2;seat++)
                {
                    var survey=candidate.TestTravelDeposits(seat);
                    var home=survey.Structures.ToList().Single(site=>site.Seat==seat && site.Kind==Hull.Base);
                    if(!inspected.Add((home.X,home.Y))) continue;
                    // Search both flanks of the actual receiver, not its suggested
                    // pad. The trip, staged cut and cold route assertions stay fixed.
                    int wall=survey.Scale.Wall(Hull.Worker),stride=2*wall+1;
                    int around=cutDepth+wall+1;
                    int distance=survey.Scale.Gap(Hull.Sifter,Hull.Thimble);
                    int arrival=(int)Math.Ceiling(Math.Sqrt(2)*distance)+2;
                    // Only the approach to the door is traversed. The carrier must
                    // never be required to drive through the middle of the rig.
                    var rig=new RidgeSite(0,seat,Hull.Sifter,0,-arrival,scale:survey.Scale);
                    int doorY=RidgeConvoy.Door(rig,Hull.Thimble,3).Y;
                    for(int shift=0;shift<=Math.Max(leg,home.HalfY);shift+=stride)
                    foreach(int y in shift==0 ? new[]{home.Y} : new[]{home.Y-shift,home.Y+shift})
                    for(int offset=0;offset<=2*Math.Max(leg,home.HalfX);offset+=stride)
                    foreach(int side in new[]{1,-1})
                    {
                        int centre=home.X+side*(home.HalfX+leg+stride+offset);
                        int start=centre+side*leg,goal=centre-side*leg;
                        if(!RidgeConvoy.Clear(survey,Hull.Worker,start,y,goal,y)) continue;
                        straight++;
                        if(!RidgeConvoy.Clear(survey,Hull.Thimble,start,y+1,start,y+doorY)) continue;
                        chutes++;
                        foreach(int laneY in new[]{y-around,y+around})
                            if(RidgeConvoy.Clear(survey,Hull.Worker,start,y,start,laneY) &&
                                RidgeConvoy.Clear(survey,Hull.Worker,start,laneY,goal,laneY) &&
                                RidgeConvoy.Clear(survey,Hull.Worker,goal,laneY,goal,y))
                                return (candidate,seat,centre,start,goal,y);
                    }
                }
            }
            throw new InvalidOperationException($"Missing clear 12 m delivery lane on {authority.Code}: {inspected.Count} homes, {straight} straight, {chutes} chute approaches, no bypass");
        }
        var lane=DeliveryLane();
        return (lane.Game,new OwnedRouteInputs(lane.Game.StartDraw,lane.Seat,lane.Centre,
            lane.Start,lane.Goal,lane.Y,authority.SurveyStamp));
    }

    internal static bool AtOwnedRouteCut(Duel game,OwnedRouteInputs lane) =>
        game.Tick==0 && !game.Solo && !game.StagedSource && game.StartDraw==lane.Draw &&
        game.CheckpointTerrain.SurveyStamp==lane.Survey && (uint)lane.Seat<RidgeCapacity.PairedSeats &&
        Math.Abs(lane.Centre-lane.Start)==DeliveryLeg && 2*lane.Centre==lane.Start+lane.Goal &&
        RidgeConvoy.Clear(game.TestTravelDeposits(lane.Seat),Hull.Worker,lane.Start,lane.Y,lane.Goal,lane.Y);

    private void OwnedRoutes()
    {
        var (game,lane)=Scenario.Situation.Load<OwnedRouteInputs>(OwnedRouteSituation,
            startGameplay:false,compareRecording:false);
        game.Recording?.Dispose();
        Scenario.Situation.CompareDirect(OwnedRouteSituation,lane,game,"owned-route-and-retired-storage",() =>
        {
            Battlefield.CheckJoinedFineTrail(game.CheckpointTerrain);
            Battlefield.CheckCoarseTrailRoot(game.CheckpointTerrain);
            int prepared=CheckOwnedRoutes(DuelChecks.ForkSharedRouteProbe(game),lane);
            return (BitConverter.GetBytes(prepared),1);
        },validEndReport:true);
    }

    private int CheckOwnedRoutes(Duel game,OwnedRouteInputs lane)
    {
        var map=Map;
        int cy=lane.Y;
        int worker=game.StageScaleActor(lane.Seat,Hull.Worker,(lane.Start,cy));
        var (hostCut,cut)=game.StageRouteCut(lane.Seat,lane.Centre,cy,DeliveryCutDepth);
        try
        {
            game.StageRouteCutReport(lane.Seat,cut);
            throw new InvalidOperationException("An observed deposit layer replaced the host route");
        }
        catch(InvalidOperationException e) when(e.Message=="Route staging requires the original host survey and deposits.") { }
        Require(game.StageRouteSource(lane.Seat)==hostCut && game.TestTravelDeposits(lane.Seat)==cut,
            "Refusing a filtered layer mutated the owned route");
        Require(RidgeConvoy.Fits(cut,Hull.Worker,lane.Start,cy) && RidgeConvoy.Fits(cut,Hull.Worker,lane.Goal,cy) &&
            !RidgeConvoy.Clear(cut,Hull.Worker,lane.Start,cy,lane.Goal,cy),"Delivery cut must force a legal detour");
        Require(game.Navigation.Search.Span.IsEmpty,"Match search columns in use before the first march");
        Require(game.Apply(lane.Seat,new Directive(Maneuver.March,worker,lane.Goal,cy)),"Delivery march refused");
        Require(!game.Navigation.Search.Span.IsEmpty,"March bypassed its match search columns");

        game.CheckDeliveryRoutes(worker,(lane.Goal,cy));

        // Populate a second, slalom-shaped graph before binding the actor
        // allocator. Its existing edge words must survive a failed handoff.
        var walls=Slalom(map);
        Path? Travel(int i,Duel? owner) => Battlefield.Route(X-7100+(i%3)*.25,Y+i*19-600,
            X+6500,Y,null,map,walls,halfX:0,halfY:0,game:owner);
        void Compare(int i)
        {
            Battlefield.ColdRoutes();
            var expected=Travel(i,null);
            var actual=Travel(i,game);
            Require(expected!=null && actual!=null && actual.SequenceEqual(expected),
                $"Owned slalom diverged at {i}");
            actual!.Clear();
        }
        Compare(0);
        Compare(1);
        // Build a complete field in the managed opening. Force migration
        // of the live prefixes, including directions, at the first bind.
        for(int i=64;i<128 && game.Navigation.Tables[0].Destination?.Guided!=true;i++) Compare(i);
        var opening=game.Navigation.Tables[0];
        Require(opening.Destination?.Guided==true,"Managed opening never armed its reverse field");
        var costs=opening.Distance.Span.Slice(0,opening.Prepared).ToArray();
        var successors=opening.Successors.Span.Slice(0,opening.Prepared).ToArray();
        var allocator=new Duel.GridAllocator();
        using(game.OwnActorColumns(allocator))
        {
            int live=allocator.Live;
            allocator.ShortMask=true;
            try
            {
                Travel(2,game);
                throw new InvalidOperationException("Accepted a truncated route mask");
            }
            catch(InvalidOperationException error) when(error.Message=="Incomplete phase column.") { }
            Require(!allocator.ShortMask && allocator.Live==live,"Failed route binding leaked a block");
            using(var held=new Battlefield.RouteStorage.Lease(game.Navigation))
            {
                bool refused=false;
                try { Travel(2,game); }
                catch(InvalidOperationException) { refused=true; }
                Require(refused && Travel(2,null)!=null,"Nested search borrowed a live phase");
            }
            for(int i=2;i<64;i++) Compare(i);
            Require(Battlefield.RouteUses>0 && Battlefield.SectorUses>0 &&
                opening.Distance.Span.Slice(0,costs.Length).SequenceEqual(costs) &&
                opening.Successors.Span.Slice(0,successors.Length).SequenceEqual(successors),
                "Handoff lost owned reverse prices, directions or sector reuse");
            int issued=allocator.Issued;
            Compare(64);
            Require(allocator.Issued==issued,"Unchanged graph reallocated search columns");
        }
        Require(allocator.Live==0,"Route storage survived the actor lease");
        try
        {
            _=opening.Successors.Span.Length;
            throw new Exception("A retired match retained readable flow directions");
        }
        catch(ObjectDisposedException) { }
        try
        {
            _=game.Navigation.Search.Span.Length;
            throw new InvalidOperationException("A closed search retained readable storage");
        }
        catch(ObjectDisposedException) { }
        return successors.Length;
    }

    private void Invalidation()
    {
        var map=Map;
        var centre=(X-20,Y-20,X+20,Y+20);
        var above=(X-1,Y-31,X+1,Y-29);
        var touching=(X-1,Y-31,X+1,Y-28);
        var walls=Enumerable.Repeat(centre,10).Append(above).ToArray();
        var parked=new List<Box>{above};
        int? Turn(RidgeMap board,Box[] boxes,int size=0,List<Box>? traffic=null) =>
            Battlefield.Route(X-100,Y,X+100,Y,traffic,board,boxes,halfX:size,halfY:size)?.Peek().Y;
        Battlefield.ColdRoutes();
        for(int i=0;i<3;i++) Require(Turn(map,walls,traffic:parked)==Y-28,"Unexpected initial turn");
        Require(Battlefield.RouteCopies>0,"Traffic control never exercised a shared path");
        parked[0]=touching;
        Require(Turn(map,walls,traffic:parked)==Y+28,"Changed traffic reused a clear edge");
        parked[0]=above;
        Require(Turn(map,walls,traffic:parked)==Y-28,"Cleared traffic retained a blocked edge");
        walls[^1]=touching;
        Require(Turn(map,walls,traffic:parked)==Y+28,"Changed terrain retained a shared path");

        RidgeSite Site(int y)=>new RidgeSite(1,0,Hull.Base,X,Y+y,1,2);
        var known=map.WithSites(new[]{Site(-31)});
        var report=known;
        // Site indices follow terrain. Fill unused terrain slots with
        // obstacles inside the centre, whose turns are already blocked.
        var lots=LocalCourse(report,Enumerable.Repeat(centre,10)
            .Concat(Enumerable.Repeat((X-1,Y-1,X+1,Y+1),report.Terrain().Length-10))
            .Append((X-3,Y-35,X+3,Y-24)));
        Battlefield.ColdRoutes();
        for(int i=0;i<3;i++) Require(Turn(report,lots)==Y-28,"Unexpected reported clearance");
        Require(Battlefield.RouteCopies>0 && Turn(report,lots,1)==Y+28,"Larger hull reused narrow clearance");
        report=known.WithSites(new[]{Site(-30)});
        Require(Turn(report,lots)==Y+28 && Turn(known,lots)==Y-28,"Replacement site affected its preceding survey");
        Require(Battlefield.RouteBuilds==0,"Changing clearance or reports built a reverse field");
        // Same map, dimensions and boxes can describe machines with
        // different stability. Stage zero rise to expose a graded edge
        // without depending on the armour or current roster dimensions.
        int gradeX=GradedEdge(map);
        var slope=new[]{(gradeX-20,-20,gradeX+20,20)};
        int start=gradeX-6000,last=gradeX-1000;
        bool Edge(int rise)
        {
            var index=Battlefield.WallIndex.Build(slope,rise);
            var graph=Battlefield.CornerRows.Get(null,map,slope,0,0,rise) ??
                Battlefield.CornerRows.Get(null,map,slope,0,0,rise)!;
            return graph.Allows(null,map,index,graph.Id((start,0)),graph.Id((last,0)),start,0,last,0);
        }
        Require(map.GroundPassage(start,0,last,0,0,0) && !map.GroundPassage(start,0,last,0,0,0,0) &&
            Edge(RidgeMap.CliffRise) && !Edge(0) && Edge(RidgeMap.CliffRise),
            "A changed stability envelope reused a previous grade's clearance");
    }

    // A live detour may hide a preferred site corner and expose both
    // tangents. Compare the complete ordered stream on a cold search
    // against a published layer, changing the same traffic list in place.
    private void ChangingTraffic()
    {
        var map=Map;
        const int half=500,leg=6000,width=2000,shortReach=10000,reach=2<<RidgeTileRanges.Shift;
        // The narrow centre strip used by the slalom is insufficient for
        // this queue. Certify a real swept bypass around both ends before
        // comparing the local and full searches, without pricing either.
        bool Approaches(int cx,int cy)
        {
            int turn=width+Battlefield.CornerPad;
            foreach(int dy in new[]{-shortReach,shortReach,-reach,reach})
            {
                int ty=cy+dy+Math.Sign(dy)*Battlefield.CornerPad;
                if(!RidgeConvoy.Clear(map,Hull.Worker,cx-leg,cy,cx-turn,ty) ||
                    !RidgeConvoy.Clear(map,Hull.Worker,cx-turn,ty,cx+turn,ty) ||
                    !RidgeConvoy.Clear(map,Hull.Worker,cx+turn,ty,cx+leg,cy)) return false;
            }
            return true;
        }
        var (X,Y)=CourseCenter(map,Approaches);
        var site=new RidgeSite(1,0,Hull.Base,X,Y,half,half);
        var board=map.WithSites(new[]{site});
        int r=board.Scale.Wall(Hull.Worker);
        int start=X-leg,goal=X+leg;
        var layer=board.ConvoyWalls(Hull.Worker);
        var corner=site.RouteCorner(r,r,-1,-1);
        var pair=site.RouteTangents(r,r,-1,-1);
        var traffic=new List<Box>{default};
        (Battlefield.Turn[] Turns,Path Route) Query(int y,bool published)
        {
            traffic[0]=(corner.X-1,y-1,corner.X+1,y+1);
            Battlefield.Turn[]? rows=null;
            bool reused=false;
            Battlefield.ObserveTraffic=(points,read)=>{ rows=points; reused=read; };
            try
            {
                var path=RidgeConvoy.Plan(board,Hull.Worker,start,Y,goal,Y,traffic);
                Require(reused==published && rows is { Length:>Battlefield.CornerRows.Limit } &&
                    path is {Count:>1} && path.Last()==(goal,Y),"Missing detour through current traffic");
                return (rows!,path!);
            }
            finally { Battlefield.ObserveTraffic=null; }
        }
        var blocked=Query(corner.Y,false);
        var moved=Query(2*Y-corner.Y,false);
        Require(blocked.Turns.Any(p=>(p.X,p.Y)==pair.A) && blocked.Turns.Any(p=>(p.X,p.Y)==pair.B) &&
            !blocked.Turns.Any(p=>(p.X,p.Y)==corner) && moved.Turns.Any(p=>(p.X,p.Y)==corner) &&
            !blocked.Route.SequenceEqual(moved.Route),"Traffic did not change the site tangents and detour");
        // Block fixed turns outside the local exercise as well. They
        // cannot redirect this detour, but stale copies would still enter
        // the global retry graph. Preserve and compare every duplicate.
        var outer=blocked.Turns.Where(p=>Math.Abs(p.X-X)>13000).ToArray();
        var fixedPoints=new[]{outer.First(),outer.Last()};
        foreach(var p in fixedPoints) traffic.Add((p.X-1,p.Y-1,p.X+1,p.Y+1));
        var occupied=Query(corner.Y,false);
        Require(fixedPoints.All(p=>!occupied.Turns.Any(t=>t.X==p.X && t.Y==p.Y)),
            "A parked vehicle did not suppress the fixed turn");
        // The first match-owned request can meet a parked queue before
        // any static order has needed this layer. Force a turn outside the
        // direct ellipse. Compare with a cold unrestricted search, including
        // its tie order, then close the exit and reopen it on the same list.
        var queue=new List<Box>{(X-width,Y-shortReach,X+width,Y+shortReach)};
        Path? Around(Duel? owner) => RidgeConvoy.Plan(owner,board,Hull.Worker,start,Y,goal,Y,queue);
        var passes=new List<(bool Local,int Count)>();
        Battlefield.PassSample=(local,count)=>passes.Add((local,count));
        try
        {
            var expected=Around(null);
            Require(expected is {Count:>1} && passes.Count==2 && passes[0].Local &&
                !passes[1].Local && layer.Forward==null,$"Expected a cold unrestricted traffic detour, turns={expected?.Count}, passes={string.Join(",",passes)}");
            int full=passes[1].Count;
            // A queue two survey tiles deep on either side forces travel
            // beyond a full district. Get the unrestricted answer before
            // publishing static turns, independently of the match retry.
            var shortQueue=queue[0];
            Box longQueue=(X-width,Y-reach,X+width,Y+reach);
            queue[0]=longQueue;
            passes.Clear();
            var far=Around(null);
            Require(far is {Count:>=3} && far.Last()==(goal,Y) && far.Any(p=>Math.Abs(p.Y-Y)>reach) &&
                RidgeStanding.RouteLength(start,Y,far)>2*reach && layer.Forward==null &&
                passes.Count==2 && passes[0].Local && !passes[1].Local,
                $"Missing a cold route beyond the district, turns={far?.Count}, passes={string.Join(",",passes)}");
            int farCount=passes[1].Count;
            queue[0]=shortQueue;
            // The live deployment computes its own routes. Observe only
            // the supplied query on the same cold traffic layer.
            var owner=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
            Require(layer.Forward==null,"Deployment warmed the tested traffic layer");
            passes.Clear();
            var activeRoute=Around(owner);
            Require(layer.Forward!=null && activeRoute!=null && activeRoute.SequenceEqual(expected!) &&
                passes.Count==2 && passes.All(p=>p.Local && p.Count<full),
                $"A match detour rebuilt the full graph or changed the cold route, turns={activeRoute?.Count}, passes={string.Join(",",passes)}");
            // Neither local miss can become a refusal. Restore all turns,
            // including the earlier of two equal-length approaches.
            queue[0]=longQueue;
            passes.Clear();
            var longRoute=Around(owner);
            Require(longRoute!=null && longRoute.SequenceEqual(far!) && passes.Count==3 &&
                passes[0].Local && passes[1].Local && !passes[2].Local &&
                passes[1].Count<farCount && passes[2].Count==farCount,
                $"Full traffic retry lost the cold route, turns={longRoute?.Count}, passes={string.Join(",",passes)}");
            Console.WriteLine($"Traffic detour {RidgeStanding.RouteLength(start,Y,longRoute!):F2} mm, passes={string.Join(",",passes)}");
            queue[0]=shortQueue;
            queue.AddRange(new Box[]{(goal-200,Y-200,goal+200,Y-100),(goal-200,Y+100,goal+200,Y+200),
                (goal-200,Y-200,goal-100,Y+200),(goal+100,Y-200,goal+200,Y+200)});
            passes.Clear();
            Require(Around(owner)==null && passes.Count>0 && !passes[^1].Local,
                "A narrowed traffic search settled a refusal");
            queue.RemoveRange(1,queue.Count-1);
            Require(Around(owner) is { } reopened && reopened.SequenceEqual(expected!),
                "Leaving traffic failed to restore the cold route");
        }
        finally { Battlefield.PassSample=null; }
        Require(RidgeConvoy.Plan(board,Hull.Worker,start,Y,goal,Y)!=null &&
            layer.Forward!=null,"Static search failed after a traffic detour");
        var active=Query(corner.Y,true);
        Require(active.Turns.SequenceEqual(occupied.Turns) && active.Route.SequenceEqual(occupied.Route),
            "A fixed turn survived a new parked exclusion");
        traffic.RemoveRange(1,fixedPoints.Length);
        foreach(int y in new[]{corner.Y,2*Y-corner.Y,corner.Y})
        {
            var expected=y==corner.Y ? blocked : moved;
            var actual=Query(y,true);
            Require(actual.Turns.SequenceEqual(expected.Turns) && actual.Route.SequenceEqual(expected.Route),
                "Reused traffic geometry changed ordered turns or the selected path");
        }
    }

    // The paid-dock crew cycles through four remote pickups. Stage a
    // closed pad for the same pattern, then change geometry and traffic
    // independently. A miss is a result of a single exact worker query.
    private void WorkerApproaches()
    {
        var open=Map;
        var cfg=RidgeConfig.Standard;
        int speed=cfg.Speed(Hull.Worker,Side.Custodians);
        Path? Plan(RidgeMap board,double from,int goal,List<Box>? traffic=null) =>
            FrontierCampus.Plan(new FrontierCampus.Survey(board,cfg,0,default),speed,from,Y,goal,Y,traffic);
        int wall=open.Scale.Wall(Hull.Worker)+500;
        var closed=open.WithSites(new[]{
            new RidgeSite(-1,0,Hull.Base,X-wall,Y,250,4000),
            new RidgeSite(-2,0,Hull.Base,X+wall,Y,250,4000),
            new RidgeSite(-3,0,Hull.Base,X,Y-wall,4000,250),
            new RidgeSite(-4,0,Hull.Base,X,Y+wall,4000,250)
        });
        var goals=new[]{X-7000,X-6000,X+6000,X+7000};
        Require(RidgeConvoy.Fits(closed,Hull.Worker,X,Y) &&
            goals.All(tx=>RidgeConvoy.Fits(closed,Hull.Worker,tx,Y) &&
                RidgeConvoy.Clear(open,Hull.Worker,X,Y,tx,Y)),"Missing supported pickup endpoints");
        // The ring can use the entire work budget even though no path
        // leaves it. Only a completed denial can enter the pickup cache.
        Battlefield.RouteResolution Probe(int goal) =>
            closed.PickupLeg(null,Hull.Worker,X,Y,goal,Y).Resolution;
        RidgeMap.PickupFailures=RidgeMap.RepeatedPickups=0;
        var cold=goals.Select(Probe).ToArray();
        int incomplete=cold.Count(r=>r==Battlefield.RouteResolution.Incomplete);
        Require(incomplete>0 && cold.All(r=>r!=Battlefield.RouteResolution.Found) &&
            RidgeMap.PickupFailures==goals.Length && RidgeMap.RepeatedPickups==0,
            $"Expected fitted but unresolved pickups, got {string.Join(",",cold)}");
        var warm=goals.Select(Probe).ToArray();
        Require(warm.All(r=>r!=Battlefield.RouteResolution.Found) &&
            RidgeMap.PickupFailures==goals.Length+incomplete && RidgeMap.RepeatedPickups==goals.Length-incomplete,
            $"Pickup retry converted unresolved work into a cached refusal: {RidgeMap.PickupFailures} reads, " +
            $"{RidgeMap.RepeatedPickups} cached, {incomplete} incomplete");

        // Obstruct the receiving footprint itself for a separate definitive
        // refusal. Retain the same worker, survey and endpoint coordinates.
        var hard=closed.WithSites(closed.Structures.Append(new RidgeSite(-5,0,Hull.Base,X-6500,Y,1500,4000))
            .Append(new RidgeSite(-6,0,Hull.Base,X+6500,Y,1500,4000)).ToArray());
        Require(RidgeConvoy.Fits(hard,Hull.Worker,X,Y) &&
            goals.All(tx=>!RidgeConvoy.Fits(hard,Hull.Worker,tx,Y)),"Missing physically closed worker endpoints");
        RidgeMap.PickupFailures=RidgeMap.RepeatedPickups=0;
        for(int pass=0;pass<2;pass++)
            foreach(int tx in goals)
                Require(Plan(hard,X,tx)==null,"Reached an occupied worker endpoint");
        Require(RidgeMap.PickupFailures==goals.Length && RidgeMap.RepeatedPickups==goals.Length,
            "Repeated a proven terrain refusal or conflated distinct worker pickups");
        int goal=goals[^1];
        Require(Plan(hard,X+0.25,goal)==null && RidgeMap.PickupFailures==goals.Length+1,
            "Rounded worker position reused a neighboring rejection");
        Require(Plan(hard,X,goal)==null && RidgeMap.RepeatedPickups==goals.Length+1,
            "The closed survey no longer holds its original pickup");
        var traffic=new List<Box>{(goal-1,Y-1,goal+1,Y+1)};
        Require(Plan(open,X,goal,traffic)==null && Plan(open,X,goal)?.Peek()==(goal,Y),
            "A temporary blockage or a different site map poisoned the worker approach");
    }

    private static void Passages()
    {
        var open=RidgeMap.Generate(68231,false).WithSites(Array.Empty<RidgeSite>());
        var lane=SurveyedTrip.CornerLane(open,exerciseCache:true);
        var closed=open.WithPassages(default);
        Battlefield.Leg Across(RidgeMap board)=>Battlefield.Resolve(lane.From,lane.Row,lane.To,
            lane.Row,null,board,lane.Walls,null,0,0,null,null,null,null,null,null);
        Battlefield.ColdRoutes();
        Require(Across(closed).Resolution==Battlefield.RouteResolution.Unreachable,
            "Closed deck corridor was not independently proven impassable");
        Battlefield.ColdRoutes();
        var initial=Across(open).AsStack() ?? throw new InvalidOperationException("Open deck route missing");
        Require(initial.Count>1 && Duel.CrossesDeck(open,lane.Deck,lane.From,lane.Row,initial),
            "Open detour missed the vulnerable section of the selected deck");
        Require(Across(open).AsStack()?.SequenceEqual(initial)==true &&
            Across(open).AsStack()?.SequenceEqual(initial)==true,"Ordered open deck detour changed");
        Require(Battlefield.RouteCopies>0,"Open deck route was never copied");
        Require(Across(closed).Resolution==Battlefield.RouteResolution.Unreachable,
            "A warmed open passage survived closure");
        Require(Across(open).AsStack()?.SequenceEqual(initial)==true,
            "Closing a different snapshot changed the open deck detour");
        PassageLineage(open,closed,lane.Deck);
        FieldFootings(closed);
    }

    private static void PassageLineage(RidgeMap open,RidgeMap closed,int span)
    {
        const Hull worker=Hull.Worker;
        var survey=open.Survey;
        var deck=survey.Spans[span];
        var west=(X:deck.X,Y:deck.Y);
        var east=(X:deck.TX,Y:deck.TY);
        var feature=(survey.SurveyStamp,west,east);
        Require(survey.TryRegion(west.X,west.Y,out var left) && left.Valid,"Missing dry west footing");
        Require(survey.TryRegion(east.X,east.Y,out var right) && right.Valid,"Missing dry east footing");

        // Two surviving arms belong to the same installed deck. Neither
        // the gap nor its repair renames a footing or its dry district.
        var repaired=closed.WithPassages(open.OpenMask);
        var arms=closed.TidalSpans.ToArray().Where(s=>closed.DeckSection(s)==span).OrderBy(s=>s.X).ToArray();
        Require(arms.Length==2 && (arms[0].X,arms[0].Y)==west && (arms[1].TX,arms[1].TY)==east &&
            arms[0].TX<open.SpanX(span) && arms[1].X>open.SpanX(span) && closed.DeckSection(deck)<0 &&
            arms.All(s=>repaired.DeckSection(s)<0) &&
            repaired.TidalSpans.ToArray().Single(s=>repaired.DeckSection(s)==span).Equals(deck),
            "The breach lost its parent or a repaired deck still advertised a broken arm");
        foreach(var map in new[]{open,closed,repaired})
            Require(map.Survey==survey && map.BridgeAnchor(span,0)==west && map.BridgeAnchor(span,1)==east &&
                map.TryRegion(west.X,west.Y,out var a) && a.Equals(left) &&
                map.TryRegion(east.X,east.Y,out var b) && b.Equals(right),
                "A directed report changed public geography");

        var held=open.ConvoyWalls(worker).Portals!;
        var cut=closed.ConvoyWalls(worker).Portals!;
        var current=repaired.ConvoyWalls(worker).Portals!;
        var from=open.Approach(span,0);
        var to=open.Approach(span,1);
        var old=held.Outgoing(left).ToArray().Single(r=>r.From.Anchor==west);
        var forward=current.Outgoing(left).ToArray().Single(r=>r.From.Anchor==west);
        var reverse=current.Incoming(left).ToArray().Single(r=>r.To.Anchor==west);
        Require(old.Feature==feature && forward.Feature==feature && reverse.Feature==feature &&
            forward.From.Turn==from && forward.To.Turn==to && reverse.From.Turn==to && reverse.To.Turn==from &&
            forward.To.Region.Equals(right) && reverse.From.Region.Equals(right) &&
            cut.Outgoing(left).IsEmpty && cut.Incoming(right).IsEmpty &&
            closed.CheckLandPassage(worker,from.X,from.Y,to.X,to.Y)==RidgeMap.LandPassage.Obstructed,
            "The directed service crossing lost its origins or survived a physical breach");

        // The identical row and endpoints reappear in a new report. An
        // earlier direction is usable only with its own retained snapshot.
        int row=Array.FindIndex(held.Forward.ToArray(),r=>r.Feature==feature);
        Require(old.Span==span && forward.Span==span && row>=0 && row<current.Forward.Length &&
            current.Forward[row].Feature==feature &&
            old.Check(closed,worker)==RidgeMap.LandPassage.Invalid &&
            old.Check(repaired,worker)==RidgeMap.LandPassage.Invalid &&
            forward.Check(open,worker)==RidgeMap.LandPassage.Invalid &&
            forward.Check(repaired,Hull.Ferry)==RidgeMap.LandPassage.Invalid &&
            forward.Check(repaired,worker)==RidgeMap.LandPassage.Clear &&
            reverse.Check(repaired,worker)==RidgeMap.LandPassage.Clear &&
            RidgeConvoy.Plan(repaired,worker,from.X,from.Y,to.X,to.Y) is { } path &&
            Duel.CrossesDeck(repaired,span,from.X,from.Y,path) && path.Last()==to,
            "Repair reused a stale direction or failed to restore an actual worker route");

        // Staged occupancy changes the directed sweep, even though the
        // strategic graph can still suggest the same crossing.
        var occupied=repaired.WithSites(new[]{new RidgeSite(97,0,Hull.Tower,from.X,from.Y,0,repaired.Scale)});
        Require(occupied.ConvoyWalls(worker).Portals==current &&
            !current.Disconnected(occupied,from.X,from.Y,to.X,to.Y) &&
            forward.Check(occupied,worker)==RidgeMap.LandPassage.StartBlocked &&
            reverse.Check(occupied,worker)==RidgeMap.LandPassage.ExitBlocked &&
            forward.Check(repaired,worker)==RidgeMap.LandPassage.Clear &&
            old.Check(open,worker)==RidgeMap.LandPassage.Clear,
            "A strategic connection granted passage through occupancy or poisoned a held reader");
        Console.WriteLine($"Worker passage {feature} span={span} row={row}, two arms, repaired route and blocked turns");
    }

    private static void FieldFootings(RidgeMap closed)
    {
        // Two alternative legal reports of one surveyed reach, each with
        // one open row. Only the eastern footing changes by one millimetre.
        for(int i=closed.PublicCount;i<closed.SpanCount;i++)
        {
            var site=closed.Spans[i];
            if(!closed.CanBridge(i,site.Y,site.TY) || !closed.CanBridge(i,site.Y,site.TY+1)) continue;
            RidgeMap Install(int y)=>closed.WithGround(PassageSet.Only(i),i,site.Y,closed.ClearedMask,farY:y);
            var first=Install(site.TY);
            var other=Install(site.TY+1);
            var before=first.ConvoyWalls(Hull.Worker).Portals!.Forward[0];
            var after=other.ConvoyWalls(Hull.Worker).Portals!.Forward[0];
            Require(before.Span==i && after.Span==i &&
                before.Feature==(closed.SurveyStamp,(site.X,site.Y),(site.TX,site.TY)) &&
                after.Feature==(closed.SurveyStamp,(site.X,site.Y),(site.TX,site.TY+1)) &&
                before.Check(first,Hull.Worker)!=RidgeMap.LandPassage.Invalid &&
                after.Check(other,Hull.Worker)!=RidgeMap.LandPassage.Invalid &&
                before.Check(other,Hull.Worker)==RidgeMap.LandPassage.Invalid &&
                after.Check(first,Hull.Worker)==RidgeMap.LandPassage.Invalid && !closed.BuiltMask.Contains(i),
                "A reused address concealed a different landing or exposed a private installation");

            // Changing only the rating can instead remove a turning option
            // without changing the physical identity of either port.
            var cable=first.WithGround(first.OpenMask,i,site.Y,first.ClearedMask,cable:true,farY:site.TY);
            var wide=first.ConvoyWalls(Hull.Shuttle).Portals!.Forward[0];
            var narrow=cable.ConvoyWalls(Hull.Shuttle).Portals!.NarrowDirection(0);
            Require(wide.Turns && !narrow.Turns && wide.Feature==before.Feature && narrow.Feature==before.Feature &&
                wide.From.Region.Equals(narrow.From.Region) && wide.To.Region.Equals(narrow.To.Region) &&
                wide.Check(cable,Hull.Shuttle)==RidgeMap.LandPassage.Invalid,
                "A clearance change renamed the crossing or preserved a stale turning option");
            Console.WriteLine($"Field passage span={i} row=0, east {before.To.Anchor} to {after.To.Anchor}, " +
                $"shuttle half-widths {wide.HalfWidth} and {narrow.HalfWidth}");
            return;
        }
        throw new InvalidOperationException($"Missing independently adjustable field footing on {closed.Code}");
    }
}
