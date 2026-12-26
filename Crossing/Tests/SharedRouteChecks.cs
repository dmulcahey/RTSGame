#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Crossing;
using static Crossing.RidgeLayout;
using static DrillScenarios;
using Box=System.ValueTuple<int,int,int,int>;
using Path=System.Collections.Generic.Stack<(int X,int Y)>;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Staged reports isolate the group key. Production scale changes
        // rebuild the match. Never mutate the live scale to emulate an edit.
        internal static void MarchRevisions()
        {
            var survey=RidgeMap.Generate(68231,false).WithFrontier(true,true).WithWilds();
            var basis=survey.Scale;
            var worker=basis.For(Side.FarShore,Hull.Worker);
            int wall=basis.Wall(Hull.Worker);
            var wide=basis.With(new RidgeScaleEdit(worker.Key,width:3*wall));
            Require(wide.Wall(Hull.Worker)>wall+1,"Edited profile did not widen the passage test");
            // Reuse the same reader across rebuilds so an unchanged
            // coordinate cannot mask a missing profile or passage key.
            var endpoint=new RidgeConvoy.Endpoint();
            foreach(var profile in new[]{basis,wide,basis})
            {
                var game=CapacityGame(CapacityRules(("fog",1)),survey:survey.WithScale(profile));
                CapacityStart(game);
                var map=game.View(0).Layout;
                int y=map.MainY, gap=profile.Gap(Hull.Worker,Hull.Worker);
                int first=game.StageScaleActor(0,Hull.Worker,(OriginX-Bank-2*gap,y));
                int second=game.StageScaleActor(0,Hull.Worker,(OriginX-Bank-3*gap,y));
                int x=OriginX+Bank+2*gap;
                int edge=OriginX+map.Margin-wall-1;
                Require(endpoint.Fits(map,Hull.Worker,edge,y,out bool warm)==(profile==basis) && !warm &&
                    endpoint.Fits(map,Hull.Worker,edge,y,out warm)==(profile==basis) && warm,
                    "Changed profile reused an endpoint or bypassed a warm answer");
                game.CheckMarchSurface(first,second,x,y,edge,profile==basis);
            }
        }

        private static void PlaceBridgeCrew(Duel game,int seat,int id,int x,int y)
        {
            Require(RidgeHomestead.CanPlaceCrew(game.View(seat),id,x,y),"Invalid bridge deployment");
            Scenario.Order(game,seat,new Directive(Maneuver.FoundHome,id,x,y,flags:OrderFlags.Exact));
        }

        // The desk emits individual exact commands. The server rechecks
        // the destination on its own report, without trusting the preview.
        internal static void BridgeMarch()
        {
            const int seed=68231,span=1;
            var survey=RidgeMap.Generate(seed,false).WithFrontier(true,true).WithWilds();
            var game=CapacityGame(CapacityRules(("fog",1)),solo:false,survey:survey);
            using var history=Scenario.Record(game,seed:seed,watch:true);
            var entry=game.View(0);
            var ids=entry.Units.Where(c=>c.Seat==0 && c.Kind==Hull.Patrol).Take(2).Select(c=>c.Id).ToArray();
            var map=entry.Layout;
            var west=map.BridgeAnchor(span,0);
            var east=map.BridgeAnchor(span,1);
            int victim=Own(game,1,Hull.Worker).Id;
            int gap=map.Scale.Gap(Hull.Patrol,Hull.Patrol),goal=east.X+gap;
            Require(ids.Length==2 && map.FreeSpans && map.Open(span),"Missing bridge or patrol pair");
            PlaceBridgeCrew(game,0,ids[0],west.X-gap,west.Y-gap);
            PlaceBridgeCrew(game,0,ids[1],west.X-gap,west.Y+gap);
            PlaceBridgeCrew(game,1,victim,goal+game.Config.Reach(Hull.Patrol)+gap,east.Y);
            CapacityStart(game);
            var start=game.View(0);
            Require(game.BothReady && start.ReportedContact(victim)==null &&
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
            Until(game,budget,()=>
            {
                var events=game.View(0).Events;
                return ids.All(id=>events.Any(e=>e.Source==id && e.Target==victim && e.Damage>0));
            },"Damaging fire from each crossing patrol");

            var fresh=publish(0);
            var report=fresh.View(0);
            Require(fresh.Number==held.Number+1 && held.Materialized==1 && held.View(0)==initial &&
                SeatPacket(initial).SequenceEqual(packet) && SeatPacket(held.View(1)).SequenceEqual(delayed) &&
                SeatPacket(report).SequenceEqual(SeatPacket(game.WatchReport(0))) &&
                ids.All(id=>report.Events.Any(e=>e.Source==id && e.Target==victim && e.Damage>0)),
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
        internal static void MovementProfiles()
        {
            const int seed=ScenarioRules.DefaultSeed,span=1;
            var survey=RidgeMap.Generate(seed,false).WithFrontier(true,true).WithWilds();
            var game=CapacityGame(CapacityRules(("fog",1)),solo:true,survey:survey);
            using var record=Scenario.Record(game,Rate,Rate,seed:seed);
            var entry=game.View(0);
            var ids=entry.Units.Where(c=>c.Seat==0 && c.Kind==Hull.Patrol).Take(2).Select(c=>c.Id).ToArray();
            var west=entry.Layout.BridgeAnchor(span,0);
            var east=entry.Layout.BridgeAnchor(span,1);
            int gap=game.Scale.Gap(Hull.Patrol,Hull.Patrol);
            Require(ids.Length==2 && west.Y==east.Y && entry.Layout.Open(span),"Missing parallel bridge lanes");
            int[] lanes={west.Y-gap,west.Y+gap};
            for(int i=0;i<ids.Length;i++) PlaceBridgeCrew(game,0,ids[i],west.X-gap,lanes[i]);
            CapacityStart(game);
            for(int i=0;i<ids.Length;i++) March(game,0,ids[i],(east.X+gap,lanes[i]));

            int field=GridField("Patrol.speedMm");
            var setting=RidgeConfig.WorldSetting(field);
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
        internal static void ShoreRain()
        {
            const int seed=68231,span=1;
            var survey=RidgeMap.Generate(seed,false).WithFrontier(true,true).WithWilds().WithCoast().WithBights();
            int cost=RidgeConfig.Standard.Price(Hull.Dock)+RidgeConfig.Standard.Price(Hull.Cutter);
            var config=CapacityRules(("fog",1),("weatherTicks",40*Rate),("startAlloy",cost));
            var game=CapacityGame(config,solo:false,survey:survey);
            using var history=Scenario.Record(game,seed:seed,watch:true);
            var map=game.View(0).Layout;
            var shore=map.Coast!;
            var edge=shore.Shores.ToArray().First(e=>e.Region==0 && e.DY==-1 && e.Length>=2*shore.Pier.DockHalf);
            var pier=edge.At(edge.Length/2);
            int worker=Own(game,0,Hull.Worker).Id,witness=Own(game,1,Hull.Worker).Id;
            int guard=Own(game,0,Hull.Patrol).Id,gap=map.Scale.Gap(Hull.Patrol,Hull.Patrol);
            var west=map.BridgeAnchor(span,0);
            var east=map.BridgeAnchor(span,1);
            // Leave room for the cutter's turning disc beside the glazed dock.
            int offset=-(pier.Pier.DockHalf+map.Marine.HullRadius+gap);
            var bank=pier.At(-gap,-pier.Pier.DockHalf-2*gap);
            var near=pier.At(pier.Pier.BerthDistance,offset);
            var far=pier.At(pier.Pier.ExitDistance,offset);
            PlaceBridgeCrew(game,0,worker,pier.Service.X,pier.Service.Y);
            PlaceBridgeCrew(game,1,witness,bank.X,bank.Y);
            PlaceBridgeCrew(game,0,guard,west.X-gap,west.Y);
            CapacityStart(game);
            Scenario.Order(game,0,new Directive(Maneuver.PlaceDock,worker,pier.X,pier.Y,pier.Heading));
            Until(game,config.Duration(Hull.Dock)+Rate,()=>game.View(0).Units.Any(c=>c.Kind==Hull.Dock && c.BuildTicks==0),
                "Completed Custodian dock");
            var dock=Own(game,0,Hull.Dock);
            Order(game,0,Maneuver.Train,dock.Id,(int)Hull.Cutter);
            Advance(game,config.Duration(Hull.Cutter)+config.DeployTicks);
            var boat=Own(game,0,Hull.Cutter);
            int id=boat.Id,launch=game.Tick,rain=config.WeatherTicks;
            var water=game.View(0).Layout;
            Require(At(boat,pier.Berth) && game.View(0).Stock==0 && map.Open(span) &&
                RidgeFleet.Navigable(water,near.X,near.Y,0) && !RidgeFleet.Navigable(water,OriginX,map.SpanY(span),0),
                "Invalid launch, shore or river control");
            Order(game,0,Maneuver.Stance,id,(int)FirePolicy.Hold);
            March(game,0,id,near);
            Require(!game.Apply(0,new Directive(Maneuver.March,id,OriginX,map.SpanY(span))) &&
                !game.Apply(1,new Directive(Maneuver.March,id,far.X,far.Y)),
                "Cutter accepted an underpass or a rival order");

            // Time the guard's ordinary crossing to the first rain phase.
            int approach=(OriginX-west.X+gap)*Rate/Actor(game,0,guard).Speed;
            Require(game.Tick<rain-approach,"Launch missed the daylight approach");
            Advance(game,rain-approach-game.Tick);
            March(game,0,guard,(east.X+gap,east.Y));
            Advance(game,approach-Rate/2);
            var sun=Actor(game,0,id);
            var entering=Actor(game,0,guard);
            Require(RidgeTactics.Phase(config,game.Tick)==0 && map.OnFailedSection(span,entering.X,entering.Y) &&
                entering.X<OriginX && !At(sun,pier.Berth),"Missing daylight crossing or departure");
            Advance(game,Rate);
            var wet=Actor(game,0,id);
            var leaving=Actor(game,0,guard);
            Require(RidgeTactics.Phase(config,game.Tick)==1 && map.OnFailedSection(span,leaving.X,leaving.Y) &&
                leaving.X>OriginX && (wet.X,wet.Y)!=(sun.X,sun.Y),"Missing motion into rain");
            Until(game,rain,()=>At(Actor(game,0,id),near),"Cutter alongside dock");
            Require(At(Actor(game,0,guard),(east.X+gap,east.Y)) && game.View(0).ReportedContact(witness)!=null,
                "Patrol failed to cross or target stayed hidden");
            Order(game,0,Maneuver.Attack,id,witness);
            game.Step();
            int fire=game.Tick;
            var shot=game.View(0).Events.Single(e=>e.Source==id && e.Target==witness);
            Require(shot.Tick==fire && shot.Damage>0 && RidgeTactics.Phase(config,fire)==1,"No rainy shore hit");
            March(game,0,id,far);
            Until(game,rain,()=>game.View(1).ReportedContact(id)==null,"Cutter left rival sight");
            int lost=game.Tick;
            Until(game,rain,()=>At(Actor(game,0,id),far),"Cutter offshore");
            int offshore=game.Tick;
            Require(fire<lost && lost<offshore && game.View(1).ReportedContact(id)==null,
                "Rival retained cutter out of sight");
            March(game,0,id,near);
            Until(game,rain,()=>game.View(1).ReportedContact(id)!=null,"Rival reacquired cutter");
            int seen=game.Tick;
            Until(game,rain,()=>At(Actor(game,0,id),near),"Cutter returned alongside");
            var watch=new RidgeWatch(history.Capture());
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
        internal static void RecordedScoutMarch()
        {
            var map=RidgeMap.Generate(ScenarioRules.DefaultSeed,false).WithFrontier(true,true).WithWilds();
            int Minimum(string key)=>RidgeConfig.WorldSetting(GridField(key)).Min;
            var game=CapacityGame(CapacityRules(("fog",1),("Scout.ticks",Minimum("Scout.ticks")),
                ("Scout.alloy",Minimum("Scout.alloy")),
                ("startAlloy",RidgeConfig.WorldSetting(GridField("startAlloy")).Max)),survey:map);
            using var log=Scenario.Record(game,watch:true);
            CapacityStart(game);
            int home=Own(game,0,Hull.Base).Id;
            // Scouts reserve different sites until the first sweep is full.
            // Field a second sweep so shared destinations are actually used.
            var layout=game.View(0).Layout;
            int goals=layout.FreePlacement
                ? Enumerable.Range(0,layout.SiteTotal).Count(i=>!layout.WetNode(i) && layout.Site(i).Seat!=0)
                : Enumerable.Range(0,PadCount).Count(i=>Owner(i)!=0);
            int scouts=2*goals;
            for(int i=0;i<scouts;i++)
            {
                Order(game,0,Maneuver.Train,home,(int)Hull.Scout);
                Advance(game,game.Config.Duration(Hull.Scout));
            }
            Until(game,game.Config.ThinkTicks,()=>game.Config.PlanDue(game.Tick),"Scout plan due");
            int tick=game.Tick,start=log.InputCount;
            var denied=new Directive(Maneuver.Train,home,(int)Hull.Base);
            Require(!game.Apply(0,denied),"Invalid player order accepted before scout plan");
            game.Think(0);
            game.Step();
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
            var serial=history.Open(tick,start);
            for(int i=start;i<history.InputCount;i++)
            {
                serial.Advance(tick,i+1);
                Require(serial.Tick==tick && serial.Applied==i+1 && serial.Game.PreparedMarchWork.Used==0,
                    $"Scout cut crossed its requested boundary at {i}");
            }
            serial.Advance(game.Tick,history.InputCount);
            var expected=game.SaveState();
            Require(serial.Game.SaveState().SequenceEqual(expected),"Individual scout replay changed the outcome");

            var cursor=history.Open(tick,start);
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

        internal static void PreparedMarchOrders()
        {
            // The geometric plan owns no clock. Actual movement must see
            // current personal and type speed even after planning completes.
            int speed=GridField("Worker.speedMm");
            var setting=RidgeConfig.WorldSetting(speed);
            int custom=setting.Min+setting.Step;
            var game=CapacityGame(CapacityRules((setting.Key,custom)),survey:RidgeMap.Reference);
            CapacityStart(game);
            int a=game.StageScaleActor(0,Hull.Worker,(26000,7000));
            int b=game.StageScaleActor(0,Hull.Worker,(23000,7000));
            var orders=new Directive[RidgeFormation.RegionalMinimum];
            orders[0]=new Directive(Maneuver.March,a,49000,7000);
            orders[1]=new Directive(Maneuver.March,b,49000,7000);
            for(int i=2;i<orders.Length;i++)
            {
                int id=game.StageScaleActor(0,Hull.Worker,(26000,7000+i));
                orders[i]=new Directive(Maneuver.March,id,49000,7000+i%2);
            }
            game.Inherit(true,game.SourceSeed);
            int start=game.Config[speed];
            using(var record=Scenario.Record(game,1,1))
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
            }
            game.CheckRouteLease(orders.AsSpan(0,2).ToArray());
        }

        internal static void BerthOrders()
        {
            var chart=RidgeMap.Generate(68231,true).WithFrontier(true,true).WithWilds().WithCoast();
            var config=CapacityRules(("fog",1),("capacity",Duel.IndexedRoster));
            byte[] Run(bool scan)
            {
                const int seat=1;
                var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,config,survey:chart);
                CapacityStart(game);
                var site=FleetShore(game.View(seat).Layout,seat);
                int dock=game.FleetActor(seat,Hull.Dock,(site.X,site.Y));
                int boat=game.FleetActor(seat,Hull.Skimmer,site.At(35000),loaded:true);
                game.StageMarchingLines(Duel.IndexedRoster,false);
                game.UseCandidateScans(scan,scan);
                int node=game.StageBerthLoad(boat);
                byte[] journal;
                using(var record=Scenario.Record(game))
                {
                    game.CheckBerthOrder(boat,node,dock,scan);
                    Order(game,seat,Maneuver.Stop,boat);
                    game.CheckBerthOrder(boat,node,dock,scan);
                    game.Step();
                    CapacityReplay(record,game);
                    journal=record.Capture().Encode();
                }
                Scenario.Isolated(()=>game.CheckBerthChanges(boat,dock,site));
                return journal;
            }
            Require(Run(true).SequenceEqual(Run(false)),"Berth indexing changed recorded commands or movement");
        }

        internal static void OwnedSkimmerRoute()
        {
            // Reuse the clear approach and bank from FleetChecks.
            var board=RidgeMap.Generate(68231,false).WithFrontier(true,true)
                .WithWilds(RidgeMap.FeederVersion).WithCoast();
            var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,survey:board,worldScale:false);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Skimmer admission");
            var slip=FleetShore(game.View(0).Layout,0);
            int dock=game.FleetActor(0,Hull.Dock,(slip.X,slip.Y));
            int boat=game.FleetActor(0,Hull.Skimmer,slip.At(35000),loaded:true);
            game.CheckSkimmerRoute(boat,dock,slip);
        }
    }

    public sealed partial class Duel
    {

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

        internal void CheckMarchSurface(int first,int second,int x,int y,int edge,bool fits)
        {
            var saved=reports[0];
            var open=TravelFor(0);
            var closed=open.WithPassages(0);
            var endpoint=new RidgeConvoy.Endpoint();
            foreach(var map in new[]{open,closed,open})
                Require(endpoint.Fits(map,Hull.Worker,OriginX,y,out bool warm)==(map==open) && !warm,
                    "Changed crossing reused another deck's endpoint");
            var pair=new[]{first,second};
            void Check(RidgeMap layer,int goal,bool accepted,bool restored=false)
            {
                reports[0]=layer;
                var orders=pair.Select(id=>new Directive(Maneuver.March,id,goal,y,flags:OrderFlags.Direct)).ToArray();
                var expected=pair.Select(id=>FieldRoute(Find(id)!,goal,y,layer)).ToArray();
                Require(expected.All(path=>(path!=null)==accepted),$"Unexpected exact route at {goal}, openings {layer.OpenMask}, wall {Scale.Wall(Hull.Worker)}");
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
                    // installation. A hull crossing the map boundary fails
                    // the earlier destination check before installation.
                    int installs=goal==edge && !fits ? 0 : pair.Length;
                    bool separated=layer==closed;
                    Require(work.Disconnected-prior.Disconnected==(separated ? pair.Length : 0) &&
                        (!separated || work.Scans==prior.Scans && work.ApproachTests==prior.ApproachTests) &&
                        work.Groups==prior.Groups+1 && work.Prepared==prior.Prepared+pair.Length &&
                        work.Used==prior.Used+installs && work.Stale==prior.Stale &&
                        work.EndpointTests-prior.EndpointTests+work.GoalTests-prior.GoalTests==(restored ? 0 : 1) &&
                        work.PreparedFits-prior.PreparedFits+work.EndpointHits-prior.EndpointHits+
                            work.EndpointTests-prior.EndpointTests==pair.Length &&
                        (accepted || work.NoPath==prior.NoPath+pair.Length &&
                            work.GoalTests==prior.GoalTests+1 && work.GoalHits==prior.GoalHits+1),
                        $"March goal {goal} mask={layer.OpenMask} wall={Scale.Wall(Hull.Worker)} " +
                        $"used={work.Used-prior.Used} tests={work.GoalTests-prior.GoalTests} hits={work.GoalHits-prior.GoalHits}");
                }
                finally { EndPreparedMarch(); }
                if(accepted) foreach(int id in pair)
                    Require(Apply(0,new Directive(Maneuver.Stop,id)),"Reset changed passage order");
            }
            try
            {
                Check(open,x,true);
                Check(closed,x,false);
                // The blocked plan supplied its own endpoint proof. It
                // did not evict the previous immutable open-layer answer.
                Check(open,x,true,restored:true);
                Check(open,edge,fits);
            }
            finally { reports[0]=saved; }
        }

        internal void CheckRouteLease(Directive[] orders)
        {
            foreach(var order in orders) Scenario.Order(this,0,new Directive(Maneuver.Stop,order.Unit));
            long prepared=PreparedMarchWork.Prepared;
            BeginPreparedMarch(0,orders.AsSpan(0,1));
            EndPreparedMarch();
            Require(PreparedMarchWork.Prepared==prepared,"A singleton allocated a group");
            using(var held=new Battlefield.RouteStorage.Lease(Navigation))
                RequireOwnedRoute(()=>BeginPreparedMarch(0,orders),"Prepared march");
            BeginPreparedMarch(0,orders);
            try
            {
                bool refused=false;
                try { BeginPreparedMarch(0,orders); }
                catch(InvalidOperationException) { refused=true; }
                Require(refused,"Overlapping route batch accepted");
                var first=orders[0];
                var u=Find(first.Unit)!;
                var old=reports[0];
                var map=TravelFor(0);
                var site=new RidgeSite(true,u.Id,0,Hull.Tower,(first.X+u.MapX)/2,first.Y,scale:map.Scale);
                var changed=map.WithSites(map.Structures.Append(site).ToArray(),map.Supports);
                long stale=PreparedMarchWork.Stale;
                try
                {
                    reports[0]=changed;
                    var priorPath=FieldRoute(u,first.X,first.Y,map);
                    var expected=FieldRoute(u,first.X,first.Y,changed);
                    Require(priorPath!=null && (expected==null || !expected.SequenceEqual(priorPath)),
                        "Obstruction failed to distinguish the stale route");
                    Require(Apply(0,first)==(expected!=null) && PreparedMarchWork.Stale==stale+1 &&
                        (expected==null || u.Path!.SequenceEqual(expected)),
                        "New obstruction admitted an old turn range");
                }
                finally { reports[0]=old; }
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
            boat.LoadNode=layout.DrySites+BankOf(boat.Seat);
            Inherit(true,SourceSeed);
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

        internal void CheckBerthChanges(int id,int dock,ShoreSite site)
        {
            var ship=Find(id)!;
            var pier=Find(dock)!;
            int seat=ship.Seat;
            ReleaseTask(ship);
            var remote=layout.Coast!.Shoals[^1];
            var owner=RidgeAdd(seat,Hull.Skimmer,remote);
            bool Occupied() => OccupiedBerth(ship,dock,site);
            Require(!Occupied(),"Unassigned boat claimed a berth");
            owner.Returning=true;
            owner.Receiver=dock;
            Require(Occupied() && !SkimmerInbound(pier,site),"Remote reservation or inbound distance changed");
            owner.Receiver=ship.Id;
            Require(!Occupied(),"Retarget kept the old berth");
            owner.Receiver=dock;
            Require(Occupied(),"Lost repeated claim");
            owner.Receiver=-1;
            Require(!Occupied(),"Release without movement left a claim");
            int spacing=site.Marine.Separation;
            owner.X=site.Exit.X+spacing;
            owner.Y=site.Exit.Y;
            Require(!Occupied(),"Exact hull spacing occupied the slip");
            owner.X-=.25;
            Require(Occupied(),"Rounded position hid a sub-millimetre intrusion");
            owner.Receiver=dock;
            Require(SkimmerInbound(pier,site),"Near inbound claim missed");
            owner.Health=0;
            Require(!Occupied() && !SkimmerInbound(pier,site),"Dead hull held a berth");
            units.Remove(owner);
            ship.X=ship.TargetX=remote.X;
            ship.Y=ship.TargetY=remote.Y;
            Require(SeaLaunch(pier,site),"Empty approach did not admit a launch");
            Require(Departure(pier,site,out var parking) && parking!=site.Exit,"Missing open departure");
            var other=RidgeAdd(1-seat,Hull.Ferry,site.At(site.Pier.ExitDistance+spacing-1));
            Require(!RidgeVisible(seat,other) && !Occupied() && !SeaLaunch(pier,site),
                "Undisclosed hull influenced planning or was ignored by physical launch");
            ship.X=site.Exit.X;
            ship.Y=site.Exit.Y;
            Require(RidgeVisible(seat,other) && Occupied(),"Disclosed hull did not block the approach");
            other.X=remote.X;
            other.Y=remote.Y;
            other.Receiver=dock;
            other.Returning=true;
            other.TargetX=parking.X;
            other.TargetY=parking.Y;
            ship.X=remote.X;
            ship.Y=remote.Y;
            Require(!Occupied() && Departure(pier,site,out var goal) && goal==parking,
                "Foreign receiver or destination leaked into a berth choice");
            ship.TargetX=parking.X;
            ship.TargetY=parking.Y;
            Require(Departure(pier,site,out goal) && goal!=parking,"Owner's parking claim was ignored");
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
            var source=new Contact(Scale){WorldScale=true,Seat=seat,Kind=Hull.Sifter,
                X=here.X,Y=here.Y-((int)Math.Ceiling(Math.Sqrt(2)*radius)+2)};
            var carrier=new Contact(Scale){WorldScale=true,Seat=seat,Kind=Hull.Thimble,X=here.X,Y=here.Y+1};
            var chute=RidgeConvoy.Door(new RidgeSite(source,bank:BankOf(seat)),carrier.Kind,3);
            Path? Enter(RidgeHarvestFacts facts) => facts.Approach(map,carrier,source,chute.X,chute.Y,null);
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
                RequireOwnedRoute(()=>haul.Approach(map,contact,null,goal.X,goal.Y,null),"Haul");
                RequireOwnedRoute(()=>Enter(haul),"Chute");
                Require(preview.WorkerRoute(map,contact,goal.X,goal.Y)!.SequenceEqual(across!) &&
                    shown.Approach(map,contact,null,goal.X,goal.Y,null)!.SequenceEqual(across!) &&
                    Enter(shown)!.SequenceEqual(delivery!),"Detached routes borrowed or changed live turns");
            }
            Require(Receiver()!.SequenceEqual(route!) && MatchRecording.Fingerprint(this).SequenceEqual(before),
                "Pricing a trip changed the active order or simulation state");
        }
    }

    public static partial class Battlefield
    {
        [ThreadStatic] internal static long ForwardRows;
        static partial void ForwardScans(int scans)=>ForwardRows+=scans;
        [ThreadStatic] internal static int RouteCopies,RouteBuilds,RouteUses;
        [ThreadStatic] internal static int SectorBuilds,SectorUses,PortalCount;
        static partial void PortalVisits(int visits) => PortalCount+=visits;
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
            RouteCopies=RouteBuilds=RouteUses=0;
            SectorBuilds=SectorUses=PortalCount=0;
            CompiledPortals=DirectPortals=0;
        }
    }
}

internal static class SharedRouteChecks
{
    // One bank, well clear of the river. Use the same symmetric fork,
    // slalom and parked enclosure as the staged navigation trials.
    private const int X=OriginX-92000;

    internal static void Run()
    {
        var map=RidgeMap.Reference.AtScale().WithSites(Array.Empty<RidgeSite>());
        try
        {
            Batches(map);
            Sectors(map);
            Invalidation(map);
            Passages();
            DuelChecks.BridgeMarch();
            DuelChecks.MovementProfiles();
            DuelChecks.ShoreRain();
            Scenario.Isolated(()=>OwnedRoutes(map));
            Scenario.Isolated(DuelChecks.RecordedScoutMarch);
            Scenario.Isolated(DuelChecks.PreparedMarchOrders);
            Scenario.Isolated(MarchGroups);
            Scenario.Isolated(DuelChecks.MarchRevisions);
            Scenario.Isolated(DuelChecks.OwnedSkimmerRoute);
            DuelChecks.BerthOrders();
        }
        finally { Battlefield.ColdRoutes(); }
        Console.WriteLine("PASS sector corridors, exact retries, forward ties, private stacks and authorized geometry");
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

    private static void Batches(RidgeMap map)
    {
        var walls=Enumerable.Range(0,10).Select(i=>(X+i*1000-5000,i%2==0?-4400:-500,
            X+i*1000-4600,i%2==0?500:4400)).ToArray();
        Path? Travel(int i,int y=0,List<Box>? traffic=null) =>
            Battlefield.Route(X-7100+(i%3)*.25,i*19-600,X+6500,y,traffic,map,walls,halfX:0,halfY:0);
        const int batch=64;
        var scans=Pair("common",batch,i=>Travel(i));
        int n=1+4*walls.Length;
        Require(scans.Warm+(long)n*n<scans.Cold,"Guidance failed to repay its directed distance pass");
        Require(Battlefield.RouteBuilds==1 && Battlefield.RouteUses>1 && Battlefield.RouteCopies==0,
            "Common goal did not reuse its reverse distances");
        Pair("repeat",batch,i=>Travel(i%3));
        Require(Battlefield.RouteCopies>=batch-4,"Repeated starts did not reuse forward results");
        Pair("distinct",batch,i=>Travel(i,i*5));
        Require(Battlefield.RouteBuilds==0 && Battlefield.RouteCopies==0,
            "One-off destinations built or reused a field");
        var prison=new List<Box> { (X+6000,-610,X+7100,-510),(X+6000,510,X+7100,610),
            (X+6000,-610,X+6100,610),(X+7000,-610,X+7100,610) };
        Pair("enclosed",batch,i=>Travel(i,traffic:prison));
        Require(Battlefield.RouteUses>1 && Travel(0,traffic:prison)==null && Travel(0,traffic:prison)==null &&
            Battlefield.RouteCopies>0,"Sealed goal failed to share reachability or a negative answer");
        prison[2]=prison[3];
        Require(Travel(0,traffic:prison)!=null,"Reopened goal retained a stale negative answer");

        // Repeat boxes to put the known equal-cost witness in the larger
        // graph. Raw reverse successors pick (X-12,28), changing the first turn.
        Box[] fork={ (X-20,20,X-20,20),(X+20,-20,X+20,-20),(X-20,-20,X+20,20) };
        var repeated=Enumerable.Repeat(fork,4).SelectMany(row=>row).ToArray();
        Path? Fork(int i)=>Battlefield.Route(X-100-i,0,X+100,0,null,map,repeated,halfX:0,halfY:0);
        Pair("forward tie",batch,Fork);
        Require(Battlefield.RouteUses>1 && Fork(0)?.Peek()==(X-28,-28),"Reverse successor owned a forward tie");
        Pair("outside precision envelope",batch,i=>Battlefield.Route(-(double)(1L<<55)-i*16,0,
            X+100,0,null,map,repeated,halfX:0,halfY:0));
        Require(Battlefield.RouteUses==0,"Distance guidance applied beyond the forward precision envelope");
    }

    private static void Sectors(RidgeMap map)
    {
        // Use the production worker planner around the eastern cut. Price
        // every portal visited by both corridor construction and searches.
        const int count=RidgeFormation.RegionalMinimum;
        Path Move(int i)=>Duel.FieldRoute(26000+i*.25,7000+i,49000+i,7000-i,map)
            ?? throw new Exception("Missing eastern formation route");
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
            Battlefield.PortalCount<cold,"Distinct formation slots failed to save portal visits");

        // Both turns lie outside even the sector-wide ellipse. A local
        // failure must retry the entire graph, in forward order.
        var wall=(X-8,-40000,X+8,35000);
        var boxes=Enumerable.Repeat(wall,10).ToArray();
        Path? Go(int i, RidgeMap board,int clearance=0,List<Box>? traffic=null) =>
            Battlefield.Route(X-100-i,0,X+100+i,0,traffic,board,boxes,halfX:clearance,halfY:clearance);
        Pair("unrestricted retry",8,i=>Go(i,map));
        Require(Battlefield.SectorUses>0 && Go(8,map)?.Peek().Y==35008,
            "Sector corridor became an authoritative exclusion");
        int uses=Battlefield.SectorUses;
        var parked=new List<Box>{(X-20,35000,X+20,35020)};
        Require(Go(9,map,traffic:parked)!=null && Go(9,map,1)!=null &&
            Go(9,map.WithPassages(0))!=null && Battlefield.SectorUses==uses,
            "Traffic, larger clearance or another report inherited the old corridor");
        Array.Fill(boxes,(X-8,-20,X+8,20));
        Require(Go(10,map)?.Peek().Y==-28 && Battlefield.SectorUses==uses,
            "Revised terrain reused a sector with no local turn");
    }

    private static void MarchGroups()
    {
        var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
        var commit=new Directive(Maneuver.Commit,1);
        Require(game.Apply(0,commit) && game.Apply(1,commit),"Shared march admission");
        var board=game.View(1).Layout;
        int edge=OriginX+board.Margin;
        int target=edge-board.Scale.Wall(Hull.Worker)-1;
        const int start=26000,y=7000;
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
            expected[i]=Duel.FieldRoute(start,sy,orders[i].X,orders[i].Y,board);
            Require((expected[i]!=null)==(i<moving),"Map edge failed to distinguish a blocked march");
        }
        nodes=game.MarchGraphSize(1,target,y);
        (long Guides,long Guided,long Rows,long Scans,long Turns,long NoPath)? reference=null;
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
                    long least=Battlefield.SmallGraph+1;
                    Require(delta.Guides==2 && delta.Guided>=delta.Guides &&
                        delta.Rows>=delta.Guides*least*least && delta.Rows==delta.Guides*nodes*nodes &&
                        delta.Scans>0 && delta.Turns==expected.Sum(path=>path?.Count??0) &&
                        delta.NoPath==blocked && work.Overflows==before.Overflows,
                        $"Incomplete march accounting {delta} on {nodes} nodes");
                    long aliased=scheduled ? expected[0]!.Count : 0;
                    Require(work.Aliases-before.Aliases==(scheduled ? 1 : 0) &&
                        work.Stored-before.Stored==delta.Turns-aliased &&
                        work.Refills-before.Refills==(scheduled && batch.ShortArena ? 1 : 0),
                        "Live ranges overlapped, grew unnecessarily or copied a repeated start");
                    if(scheduled && batch.ShortArena)
                        Require(batch.ArenaSize==delta.Turns-aliased,"Overflow missed the exact reservation");
                    reference??=delta;
                    Require(reference.Value==delta,$"Joined march work {delta} differs from {reference}");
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
            Compare(1);
            Compare(2,true);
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
        }
        Require(lease.Live==0,"March ranges survived allocator retirement");
        try
        {
            game.BeginPreparedMarch(1,orders);
            throw new InvalidOperationException("Accessed retired march columns");
        }
        catch(ObjectDisposedException) { }
    }

    private static void OwnedRoutes(RidgeMap map)
    {
        var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
        var commit=new Directive(Maneuver.Commit,1);
        Require(game.Apply(0,commit) && game.Apply(1,commit),"Route admission");
        int worker=game.StageScaleActor(1,Hull.Worker,(26000,7000));
        Require(game.Navigation.Search.Span.IsEmpty &&
            game.Apply(1,new Directive(Maneuver.March,worker,49000,7000)) &&
            !game.Navigation.Search.Span.IsEmpty,"March bypassed its match search columns");

        game.CheckDeliveryRoutes(worker,(49000,7000));

        // Populate a second, slalom-shaped graph before binding the actor
        // allocator. Its existing edge words must survive a failed handoff.
        var walls=Enumerable.Range(0,10).Select(i=>(X+i*1000-5000,i%2==0?-4400:-500,
            X+i*1000-4600,i%2==0?500:4400)).ToArray();
        Path? Travel(int i,Duel? owner) => Battlefield.Route(X-7100+(i%3)*.25,i*19-600,
            X+6500,0,null,map,walls,halfX:0,halfY:0,game:owner);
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
                !game.Navigation.Closed.Span.IsEmpty,"Missing owned reverse or sector field");
            int issued=allocator.Issued;
            Compare(64);
            Require(allocator.Issued==issued,"Unchanged graph reallocated search columns");
        }
        Require(allocator.Live==0,"Route storage survived the actor lease");
        try
        {
            _=game.Navigation.Search.Span.Length;
            throw new InvalidOperationException("A closed search retained readable storage");
        }
        catch(ObjectDisposedException) { }
    }

    private static void Invalidation(RidgeMap map)
    {
        var centre=(X-20,-20,X+20,20);
        var above=(X-1,-31,X+1,-29);
        var touching=(X-1,-31,X+1,-28);
        var walls=Enumerable.Repeat(centre,10).Append(above).ToArray();
        var parked=new List<Box>{above};
        int? Turn(RidgeMap board,Box[] boxes,int size=0,List<Box>? traffic=null) =>
            Battlefield.Route(X-100,0,X+100,0,traffic,board,boxes,halfX:size,halfY:size)?.Peek().Y;
        Battlefield.ColdRoutes();
        for(int i=0;i<3;i++) Require(Turn(map,walls,traffic:parked)==-28,"Unexpected initial turn");
        Require(Battlefield.RouteCopies>0,"Traffic control never exercised a shared path");
        parked[0]=touching;
        Require(Turn(map,walls,traffic:parked)==28,"Changed traffic reused a clear edge");
        parked[0]=above;
        Require(Turn(map,walls,traffic:parked)==-28,"Cleared traffic retained a blocked edge");
        walls[^1]=touching;
        Require(Turn(map,walls,traffic:parked)==28,"Changed terrain retained a shared path");

        RidgeSite Site(int y)=>new RidgeSite(1,0,Hull.Base,X,y,1,2,worldScale:true);
        var known=map.WithSites(new[]{Site(-31)});
        var report=known;
        var lots=Enumerable.Repeat(centre,report.Terrain().Length+1).ToArray();
        lots[^1]=(X-3,-35,X+3,-24);
        Battlefield.ColdRoutes();
        for(int i=0;i<3;i++) Require(Turn(report,lots)==-28,"Unexpected reported clearance");
        Require(Battlefield.RouteCopies>0 && Turn(report,lots,1)==28,"Larger hull reused narrow clearance");
        report=known.WithSites(new[]{Site(-30)});
        Require(Turn(report,lots)==28 && Turn(known,lots)==-28,"Replacement site affected its preceding survey");
        Require(Battlefield.RouteBuilds==0,"Changing clearance or reports built a reverse field");
    }

    private static void Passages()
    {
        var open=RidgeMap.Generate(68231,false).WithFrontier(true,true).WithWilds()
            .AtScale().WithSites(Array.Empty<RidgeSite>());
        int y=open.MainY;
        var barrier=Enumerable.Repeat((OriginX-Bank,y+8,OriginX+Bank,y+5000),10).ToArray();
        Path? Across(RidgeMap board)=>Battlefield.Route(OriginX-Bank-5000,y+1000,OriginX+Bank+5000,
            y+1000,null,board,barrier,halfX:0,halfY:0);
        Battlefield.ColdRoutes();
        var initial=Across(open);
        Require(initial!=null && Across(open)?.SequenceEqual(initial)==true && Across(open)?.SequenceEqual(initial)==true &&
            Battlefield.RouteCopies>0 && Across(open.WithPassages(0))==null &&
            Across(open)?.SequenceEqual(initial)==true,"Closed deck reused an open passage or changed another report");
    }
}
