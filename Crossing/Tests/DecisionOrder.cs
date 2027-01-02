#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Use real sight on the closed map while leaving the complete work
        // deck clear. A sightline from the exposed lip alone is insufficient.
        internal (int X,int Y) RepairObserverStand(int seat,int span,int end,int observer=0,bool hide=false)
        {
            var map=CurrentPassages;
            var restored=map.WithPassages(map.OpenMask.With(span));
            var point=SpanPoint(map,span,end==0 ? -1 : 1);
            var sensor=RidgeAdvance.Observe(Config,Tick,sides[seat],Hull.Scout,study[seat].Fit,false);
            int pitch=RidgeMap.ReliefPitch;
            int body=Scale.Sweep(Hull.Scout);
            int limit=(sensor.Range.Limit+pitch-1)/pitch;
            for(int ring=1;ring<=limit;ring++)
            for(int dx=-ring;dx<=ring;dx++)
            for(int dy=-ring;dy<=ring;dy++)
            {
                if(Math.Max(Math.Abs(dx),Math.Abs(dy))!=ring) continue;
                int x=point.X+dx*pitch,y=point.Y+dy*pitch;
                var footprint=new RidgeSite(0,seat,Hull.Scout,x,y,body,body,scale:Scale);
                if(map.MeetsLanding(span,map.SpanNearY(span),map.SpanFarY(span),footprint) ||
                    !GroundSight(new SensorOrigin(x,y,sensor),point.X,point.Y) ||
                    !GroundSight(new SensorOrigin(x,y,sensor),point.X,point.Y,proposal:restored) ||
                    (observer==0 ? !OpenProjectStand(Hull.Scout,x,y) : !RidgeOpen(Find(observer)!,x,y)) ||
                    hide && SeesPoint(1-seat,x,y,default)) continue;
                return (x,y);
            }
            throw new InvalidOperationException($"No clear scout sightline to the retained repair {map.Code} seat {seat}");
        }

        internal void StageRepairRaceSight(int seat,int race,int crew)
        {
            var home=View(seat).Units.Single(u=>u.Seat==seat && u.Kind==Hull.Base);
            var pending=View(seat).Layout.OpenMask.With(race);
            var worker=Find(crew)!;
            int witness=0;
            using var edit=new Scenario.Edit(this);
            foreach(int slot in pending.Without(race))
            {
                int bank=RidgeBridgePermit.EndOf(CurrentPassages,slot,home.X,home.Y);
                Learn(slot,bank);
            }
            int landing=RidgeBridgePermit.EndOf(CurrentPassages,race,worker.MapX,worker.MapY);
            Learn(race,landing);
            if(View(1-seat).ReportedContact(witness)!=null)
                throw new InvalidOperationException($"Repair observer visible to rival at {CurrentPassages.Code} span {race}");
            void Learn(int slot,int bank)
            {
                var eye=RepairObserverStand(seat,slot,bank,witness,hide:slot==race);
                if(witness==0) witness=StageCrossingActor(seat,Hull.Scout,eye.X,eye.Y);
                else StageReach(witness,eye);
                ObservePassages();
                if(View(seat).Passages[slot] is not {Open:false,LastSeen:>=0})
                    throw new InvalidOperationException($"Seat {seat} did not observe repair site {slot}");
            }
        }

        internal static double TrialBridgeWorkFloor(DuelView view,Contact worker,int span,int ticks) =>
            RidgeOpponent.BridgeWorkFloor(worker,view.Layout,span,view.Layout.SpanNearY(span),
                view.Layout.SpanFarY(span),ticks);
    }

    public static partial class DuelChecks
    {
        private static void ObserveDecisionOrder(string predicate,object control) =>
            Scenario.ObserveOutcome(predicate,control,"RIDGE_ROLES.DuelChecks.DecisionOrder");

        internal static void DecisionOrder()
        {
            Scenario.Probe(BridgeBidControls);
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                IsolatedBridgeRepair(seat);
            IsolatedBridgeDetour();
            var cfg = Preset((GridField("thinkTicks"), 15), (GridField("startingGuards"), 1),
                (GridField("startingWorkers"), 1), (GridField("startAlloy"), 80),
                (GridField("fs.repairBridgeTicks"), 30), (GridField("cu.repairBridgeTicks"), 30));
            foreach (Side west in new[] { Side.FarShore, Side.Custodians })
            {
                FireDecision(west, cfg, Hull.Patrol, false);
                FireDecision(west, cfg, Hull.Patrol, true);
                FireDecision(west, cfg, Hull.Base, true);
                // Vary simulation order independently of controller order.
                RepairDecision(west, cfg, 0);
                RepairDecision(west, cfg, 1);
            }
        }

        private static void BridgeBidControls()
        {
            Console.WriteLine("CHECK bridge bids on a surveyed public deck");
            var (survey,_,_)=PermitSurvey(false);
            var map=survey.WithPrivateDeposits();
            var cut=map.WithPassages(default);
            var cfg=RiverSettings();
            const int seat=0;
            int span=Enumerable.Range(0,map.PublicCount).Where(i=>
            {
                if(!RepairRaceSite(map,i,cfg)) return false;
                var a=CrewStand(map,i,0); var b=CrewStand(map,i,1);
                return RidgeConvoy.Fits(cut,Hull.Worker,a.X,a.Y) &&
                    RidgeConvoy.Fits(cut,Hull.Worker,b.X,b.Y);
            }).DefaultIfEmpty(-1).First();
            Require(span>=0,"No public bridge with two usable repair faces");
            foreach(bool laden in new[]{false,true})
                Scenario.Probe(()=>BridgeBidControl(map,cfg,seat,span,laden),
                    $"repair bid {map.Code} span {span} laden={laden}");
        }

        private static void BridgeBidControl(RidgeMap map,RidgeConfig config,int seat,int span,bool laden)
        {
            var game=CrossingMatch(map,config);
            game.CutPublicSpans();
            game.Step();
            var unseen=game.View(seat);
            Require(unseen.Layout.OpenMask==map.PublicMask && unseen.Passages[span].LastSeen<0,
                "Undiscovered repair appeared in the participant view");
            Duel.TrialOpponent()(unseen,(_,order)=>
            {
                Require(order.Action!=Maneuver.Engineer && order.Action!=Maneuver.SiteBridge,
                    "AI planned work on an unknown loss");
                return false;
            });

            // Use the existing reconnaissance fixture. Keep its withdrawal
            // and observations together in each recorded preparation edit.
            for(int i=0;i<map.PublicCount;i++)
            {
                if(!game.View(seat).Layout.Open(i)) continue;
                int observer=ReportLoss(game,map,seat,i,seat);
                using var edit=new Scenario.Edit(game);
                game.StageBeyondBridge(observer,i,seat);
            }
            var first=CrewStand(map,span,0); var second=CrewStand(map,span,1);
            Require(game.OpenProjectStand(Hull.Worker,first.X,first.Y),
                "First repair face occupied after reconnaissance");
            int lower=game.StageCrossingActor(seat,Hull.Worker,first.X,first.Y,ore:laden);
            int higher=TerrainStand(game,map,seat,Hull.Worker,second.X,second.Y);
            var known=PermitView(game,seat);
            Require(known.Layout.OpenMask.IsEmpty && known.Passages[span].LastSeen>=0,
                "Repair contest ran before the seat discovered the closures");
            var quote=RidgeBridgePermit.Preview(known,span);
            Directive Repair(int id)=>new Directive(Maneuver.Engineer,id,span);
            Require(lower<higher && RidgeBridgePermit.Allows(known,Repair(lower))==!laden &&
                RidgeBridgePermit.Allows(known,Repair(higher)), "Repair contenders' eligibility changed");
            int cargo=0;
            if(laden)
            {
                var carrier=Actor(game,seat,lower);
                cargo=carrier.Cargo;
                Require(cargo>0 && carrier.State==Work.Idle && carrier.Duty==Duty.Off,
                    "Cargo must be the only staged disqualification");
                CheckPermit(game,seat,Repair(lower),false);
                carrier=Actor(game,seat,lower);
                Require(carrier.State==Work.Idle && carrier.PaidAlloy==0 && carrier.Cargo==cargo &&
                    game.View(seat).Stock==known.Stock,"Loaded repair rejection changed cash, cargo or work");

                // Test the bridge decision while the loaded crew has a
                // real standing order. Freight routing has its own checks.
                Order(game,seat,Maneuver.Duty,lower,(int)Duty.Alloy);
                known=PermitView(game,seat);
                carrier=known.Units.Single(u=>u.Id==lower);
                Require(carrier.Duty==Duty.Alloy && carrier.Cargo==cargo &&
                    (carrier.X,carrier.Y)==first && carrier.NodeId<0,
                    "Standing haul order changed the loaded contender or its position");
            }

            double DirectCost(int id)
            {
                var worker=known.Units.Single(u=>u.Id==id);
                double minimum=double.PositiveInfinity;
                foreach(int end in new[]{0,1})
                for(int face=0;face<RidgeBridgePermit.BridgeFaces;face++)
                {
                    var p=RidgeBridgePermit.BridgeFace(known.Layout,span,end,known.Layout.SpanNearY(span),
                        known.Layout.SpanFarY(span),worker.Kind,face);
                    double dx=(double)p.X-worker.X,dy=(double)p.Y-worker.Y;
                    minimum=Math.Min(minimum,Math.Sqrt(dx*dx+dy*dy));
                }
                double direct=quote.Ticks+minimum*Duel.Rate/worker.Speed;
                double floor=Duel.TrialBridgeWorkFloor(known,worker,span,quote.Ticks);
                Require(floor>=quote.Ticks && floor<=direct,
                    $"Repair bid floor {floor} is above the nearest physical face at {direct}");
                return direct;
            }
            Require(DirectCost(lower)==quote.Ticks && DirectCost(higher)==quote.Ticks &&
                DirectCost(Own(game,seat,Hull.Worker).Id)>quote.Ticks,
                "The staged tie or the distant competitor changed");
            int winner=laden ? higher : lower;
            int sent=0;
            Console.WriteLine($"CHECK repair bid {map.Code} span {span} laden={laden} ready");
            string predicate=$"BridgeBidControl/{(laden ? "laden" : "empty")}";
            using var gameplay=Scenario.TimedGameplay(game,predicate);
            Duel.TrialOpponent()(known,(owner,order)=>
            {
                if(order.Action==Maneuver.Engineer || order.Action==Maneuver.SiteBridge)
                {
                    Require(owner==seat && order.Same(Repair(winner)),"AI selected the wrong repair contender");
                    int stock=game.View(seat).Stock;
                    Require(game.Apply(owner,order) && game.View(seat).Stock==stock-quote.Alloy,
                        "Selected repair was refused or charged the wrong amount");
                    sent++;
                    Console.WriteLine($"CHECK repair bid {map.Code} span {span}: paid by {winner}");
                    return true;
                }
                Require(!laden || order.Unit!=lower || order.Action is not (Maneuver.Gather or Maneuver.Duty),
                    "AI superseded the loaded worker's standing order");
                return game.Apply(owner,order);
            });
            Console.WriteLine($"CHECK repair bid {map.Code} span {span}: decision complete");
            var pending=PermitView(game,seat).Passages[span];
            Require(sent==1 && pending.Builder==winner && pending.Left==quote.Ticks,
                "Winning repair was missing or replaced");
            if(laden)
            {
                var carrier=Actor(game,seat,lower);
                Require(carrier.Cargo==cargo && carrier.Duty==Duty.Alloy && carrier.PaidAlloy==0,
                    "The repair decision reassigned or charged the laden contender");
                // End the independent standing order before its next work
                // tick, leaving the paid repair and existing load in place.
                Order(game,seat,Maneuver.Stop,lower);
                carrier=Actor(game,seat,lower);
                Require(carrier.State==Work.Idle && carrier.Duty==Duty.Off &&
                    carrier.Cargo==cargo && carrier.NodeId<0 &&
                    game.HarvestSample(lower).Receiver<0,"Stopping the duty lost or redirected the cargo");
            }
            Advance(game,quote.Ticks);
            var open=PermitView(game,seat).Layout;
            Require(open.OpenMask==PassageSet.Only(span) &&
                RidgeConvoy.Clear(open,Hull.Worker,first.X,first.Y,second.X,second.Y),
                "The winning repair did not open a usable crossing");
            if(laden) Require(Actor(game,seat,lower).Cargo==cargo,
                "Completing another worker's repair changed the held cargo");
            ObserveDecisionOrder(predicate,new { Seat=seat, Span=span, Laden=laden });
            Console.WriteLine($"PASS repair bid {map.Code} span {span} laden={laden}, worker {winner}");
        }

        private static void IsolatedBridgeRepair(int seat)
        {
            string recipe=seat==0 ? BridgeNavigationPaidFirst : BridgeNavigationPaidSecond;
            var (settled,inputs)=Scenario.Situation.Load<BridgePaidNavigationInputs>(recipe,startGameplay:false);
            var history=settled.Recording!.Capture();
            var terrain=settled.CheckpointTerrain.DepositGround();
            var recorded=history.Input(inputs.EngineerCursor);
            var d=Scenario.Fork(history,recorded.Tick,inputs.EngineerCursor,openingTerrain:terrain);
            var map=history.Timeline.Open(history.Timeline.At(1,2),terrain).VerifiedGame.View(seat).Layout;
            var hq=Own(d,seat,Hull.Base);
            int span=inputs.Span;
            int end=RidgeBridgePermit.EndOf(map,span,hq.X,hq.Y);
            var near=map.Approach(span,end);
            var far=map.Approach(span,1-end);
            Require(RidgeConvoy.Clear(map,Hull.Patrol,near.X,near.Y,far.X,far.Y) &&
                RidgeConvoy.PlanLeg(null,d.View(seat).Layout,Hull.Patrol,near.X,near.Y,far.X,far.Y).Resolution==
                    Battlefield.RouteResolution.Unreachable,
                "Original blocked paid approach changed");
            // Preserve the original deadline and let the same worker bid.
            // An on-deck witness can see the loss but prevents the handoff.
            Scenario.Probe(()=>{
                var blocked=Scenario.Fork(history,recorded.Tick,inputs.EngineerCursor,openingTerrain:terrain);
                ReportLoss(blocked,map,seat,span,end);
                var view=blocked.View(seat);
                int duration=view.Config.BridgeTicks(view.Own,false);
                int price=view.Config.BridgePrice(view.Own,false);
                Require(view.Passages[span].Seen && !view.Layout.Open(span) &&
                    RidgeBridgePermit.Allows(view,recorded.Order) && blocked.Apply(seat,recorded.Order) &&
                    blocked.View(seat).Stock==view.Stock-price,"On-deck control lacked an accepted repair");
                Advance(blocked,duration);
                var stalled=blocked.View(seat);
                var crew=Actor(blocked,seat,recorded.Order.Unit);
                Require(!stalled.Layout.Open(span) && stalled.Passages[span].Left==duration &&
                    stalled.Passages[span].Total==duration && crew.State==Work.Engineer &&
                    crew.Standby==Standby.Unsafe && !crew.RouteHeld && crew.PaidAlloy==price,
                    "On-deck observer did not prevent repair handoff");
            });
            var stand=d.RepairObserverStand(seat,span,end);
            TerrainStand(d,map,seat,Hull.Scout,stand.X,stand.Y);
            CheckIsolatedBridge(d,map.OpenMask,seat,span,recorded.Order.Unit,0,near,far,detour:false);
        }

        private static void IsolatedBridgeDetour()
        {
            // The detached Patrol history is an adverse control. This
            // original occupied opening has a witnessed usable alternate.
            var (d,inputs)=Scenario.Situation.Load<BridgeAccessInputs>(BridgeAccessRecipe,startGameplay:false);
            const int seat=1;
            int span=inputs.Span;
            var cfg=d.Config;
            var open=d.View(seat);
            var map=open.Layout;
            var hq=Own(d,seat,Hull.Base);
            var lot=new RidgeSite(hq);
            var guard=Own(d,seat,Hull.Patrol);
            var cut=map.WithPassages(map.OpenMask.Without(span));
            int end=RidgeBridgePermit.EndOf(map,span,hq.X,hq.Y);
            var near=map.Approach(span,end);
            var far=map.Approach(span,1-end);
            bool Through(RidgeMap terrain,(int X,int Y) point)
            {
                var leg=RidgeConvoy.PlanLeg(null,terrain,Hull.Patrol,point.X,point.Y,far.X,far.Y);
                return leg.Resolution==Battlefield.RouteResolution.Found &&
                    CheckSurveySegments(terrain,leg.AsStack()!,point,far,Hull.Patrol,"detour ")>0;
            }
            Require(!open.Passages[span].Seen && !d.View(1-seat).Passages[span].Seen &&
                !cut.OpenMask.IsEmpty && RidgeConvoy.Clear(map,Hull.Patrol,near.X,near.Y,far.X,far.Y) &&
                Through(cut,near) && Through(cut,(guard.X,guard.Y)) &&
                Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>RidgeConvoy.Door(lot,Hull.Patrol,i))
                    .Any(p=>RidgeConvoy.Fits(cut,Hull.Patrol,p.X,p.Y) && Through(cut,p)),
                "Missing real original approach, producer exit or founding Patrol detour");

            int sign=end==0 ? -1 : 1;
            int range=(int)Math.Ceiling((map.GapHalf(span)+1)/map.Spans[span].Cos)+map.Scale.Service(Hull.Heavy);
            var shot=DeckStation(map,span,sign*range);
            var stand=CrewStand(map,span,end);
            int gap=map.Scale.Gap(Hull.Heavy,Hull.Worker)+map.Scale.Service(Hull.Heavy);
            var clear=DeckStation(map,span,sign*((int)Math.Ceiling(map.Spans[span].Length/2)+gap+map.Scale.Service(Hull.Worker)));
            Require(range<cfg.Reach(Hull.Heavy) && d.OpenProjectStand(Hull.Heavy,shot.X,shot.Y) &&
                d.OpenProjectStand(Hull.Heavy,clear.X,clear.Y) && d.OpenProjectStand(Hull.Worker,stand.X,stand.Y) &&
                RidgeConvoy.Clear(cut,Hull.Heavy,shot.X,shot.Y,clear.X,clear.Y) &&
                map.FireLine(shot.X,shot.Y,map.SpanX(span),map.SpanY(span)),"Missing detour breach or withdrawal premise");
            int gun=TerrainStand(d,map,seat,Hull.Heavy,shot.X,shot.Y);
            Order(d,seat,Maneuver.Breach,gun,span);
            int shots=(cfg.SpanHP+cfg.Damage(Hull.Heavy)-1)/cfg.Damage(Hull.Heavy);
            Until(d,shots*cfg.Period(Hull.Heavy)+cfg.CollapseTicks,
                ()=>!d.View(seat).Passages[span].Open,"Breach never reached the observer");
            Order(d,seat,Maneuver.March,gun,clear.X,clear.Y);
            Until(d,Rate+OrderedTravelTicks(d,seat,gun,clear),
                ()=>At(Actor(d,seat,gun),clear),"Gun failed to clear the deck");
            int hand=TerrainStand(d,map,seat,Hull.Worker,stand.X,stand.Y);
            CheckIsolatedBridge(d,map.OpenMask,seat,span,hand,guard.Id,near,far,detour:true);
        }

        private static void CheckIsolatedBridge(Duel d,PassageSet initiallyOpen,int seat,int span,int hand,int guard,
            (int X,int Y) near,(int X,int Y) far,bool detour)
        {
            var cfg=d.Config;
            var v=d.View(seat);
            var remote=d.View(1-seat);
            Require(v.Passages[span].Seen && !v.Layout.Open(span) && !v.Layout.OpenMask.IsEmpty &&
                !remote.Passages[span].Seen && remote.Layout.Open(span),"Breach leaked or no open alternative remained");
            Duel.TrialOpponent()(remote,(_,order)=>{
                Require(order.Action!=Maneuver.Engineer && order.Action!=Maneuver.SiteBridge,"Repair leaked an unseen loss");
                return false;
            });
            string predicate=$"IsolatedBridge/seat-{seat}/{(detour ? "detour" : "repair")}";
            using var gameplay=detour ? default : Scenario.TimedGameplay(d,predicate);
            var controller=Duel.TrialOpponent();
            int offers=0;
            bool IsRepair(Directive order)=>order.Action is Maneuver.Engineer or Maneuver.SiteBridge;
            void CheckRepair(Directive order) => Require(!detour && order.Action==Maneuver.Engineer &&
                order.Unit==hand && order.X==span && RidgeBridgePermit.Allows(v,order),
                "AI chose an unnecessary or unreachable bridge");
            controller(v,(_,order)=>{
                if(IsRepair(order))
                {
                    CheckRepair(order);
                    offers++;
                }
                return false;
            });
            Require(offers==(detour ? 0 : 1),"Cold bridge decision differs from the retained premise");

            int sent=0;
            controller(v,(owner,order)=>{
                if(!IsRepair(order)) return d.Apply(owner,order);
                CheckRepair(order);
                int balance=d.View(owner).Stock;
                bool accepted=d.Apply(owner,order);
                Require(owner==seat && accepted && d.View(owner).Stock==balance-cfg.BridgePrice(v.Own,false),
                    "Warm bridge decision was refused or charged incorrectly");
                sent++;
                return accepted;
            });
            Require(sent==(detour ? 0 : 1),"Repair decision ignored the known passage on "+v.Layout.Code);
            if(detour)
            {
                // Confirm the surviving route can take an actual patrol,
                // not merely two points on the public survey.
                Order(d,seat,Maneuver.March,guard,far.X,far.Y);
                var patrol=Actor(d,seat,guard);
                Require(patrol.State==Work.Move && !patrol.RouteHeld &&
                    (patrol.TargetX,patrol.TargetY)==far,"Surviving patrol route refused");
            }
            else
            {
                var builder=Actor(d,seat,hand);
                Require(builder.State==Work.Engineer && !builder.RouteHeld &&
                    builder.PaidAlloy==cfg.BridgePrice(v.Own,false),"Bridge crew stranded or unpaid");
                Advance(d,cfg.BridgeTicks(v.Own,false));
                var repaired=d.View(seat);
                Require(repaired.Passages[span].Seen && repaired.Layout.OpenMask==initiallyOpen &&
                    RidgeConvoy.Clear(repaired.Layout,Hull.Patrol,near.X,near.Y,far.X,far.Y),"No usable repaired crossing");
            }
            ObserveDecisionOrder(predicate,new { Seat=seat, Span=span, Detour=detour });
            Console.WriteLine($"PASS {v.Layout.Code} seat {seat} repair={sent} detour={detour} hidden loss respected");
        }

        private static void FireDecision(Side west, RidgeConfig cfg, Hull kind, bool lethal)
        {
            string label = $"{west} west, " + (lethal ? $"simultaneous {kind} losses" : "first contact");
            int[] shooter = new int[2], victim = new int[2];
            void Stage(Duel d)
            {
                // Strip to the final two producers for the draw. Give each side
                // a worker so its AI does not retrain its gun crew instead.
                if (kind == Hull.Base) d.LastBanks(0);
                for (int s = 0; s < 2; s++)
                {
                    victim[s] = Own(d, s, kind).Id;
                    if (kind == Hull.Base)
                    {
                        shooter[1-s] = d.StageSiege(victim[s]);
                        var view=d.View(s);
                        var worker=Enumerable.Range(0,view.Layout.PublicCount)
                            .Select(i=>CrewStand(view.Layout,i,HomeLanding(view,i)))
                            .First(p=>d.OpenProjectStand(Hull.Worker,p.X,p.Y));
                        TerrainStand(d,view.Layout,s,Hull.Worker,worker.X,worker.Y);
                    }
                    else
                    {
                        shooter[s] = victim[s];
                        var field=d.View(s).Layout;
                        int gap=field.Scale.Gap(Hull.Patrol,Hull.Patrol)+2;
                        int span=Enumerable.Range(0,field.PublicCount).First(i=>field.Spans[i].Length>2*gap);
                        var p=DeckStation(field,span,(1-2*s)*gap);
                        Require(d.OpenForStage(shooter[s],p.X,p.Y),"Unsupported reciprocal patrol firing line");
                        d.SetObserverFixture(shooter[s],p);
                    }
                    if (lethal) d.DamagePost(victim[s], 1);
                }
            }

            Directive Attack(int s) => new Directive(Maneuver.Attack, shooter[s], victim[1-s]);
            void Check(Duel d, DuelView v)
            {
                int s = v.Seat;
                Require(v.Units.Any(u => u.Id == victim[1-s] && u.Seat != s) &&
                    (kind == Hull.Base || v.Units.Count(u => u.Seat != s) == 1) &&
                    Actor(d, s, shooter[s]).AttackId == victim[1-s], label + " missing visible target");
            }
            int end = kind == Hull.Base ? 2 : 2 + cfg.ThinkTicks;
            var game = CompareDecisions(west, cfg, label, end, Stage, Attack, Check);
            var audience = game.AudienceView();
            int arrival = -1;
            for (int s = 0; s < 2; s++)
            {
                int gun = shooter[s], target = victim[1-s];
                BattleEvent hit;
                if (kind == Hull.Patrol)
                {
                    // Both guards launch on the first decision. The hit is
                    // identified by this audience's flight, not a shooter ID.
                    var launch = audience.Events.Single(e => e.Phase == RidgeEventPhase.Launch &&
                        e.Source == gun && e.Tick == 2);
                    hit = GuardTrace(audience, gun, target, launch.Serial);
                    Require(hit.Tick > launch.Tick && (arrival < 0 || hit.Tick == arrival),
                        label + " guard impacts did not arrive together");
                    arrival = hit.Tick;
                }
                else
                {
                    hit = audience.Events.Single(e => e.Phase == RidgeEventPhase.Instant && e.Tick == 2 &&
                        e.Source == gun && e.Target == target);
                }
                Require(hit.Outcome == RidgeImpactOutcome.Hull && hit.Damage > 0 && hit.Lethal == lethal &&
                    game.View(s).Units.Any(u => u.Id == victim[s]) != lethal, label + " reciprocal volley");
            }
            Require(game.Winner == (kind == Hull.Base ? RidgeOutcome.Draw : RidgeOutcome.Playing) && !game.View(0).DeadPosition,
                label + " elimination result");
            ObserveDecisionOrder($"FireDecision/{west}/{kind}-{(lethal ? "lethal" : "nonlethal")}",
                new { West=west.ToString(), Kind=kind.ToString(), Lethal=lethal });
            Console.WriteLine($"PASS {label}, reciprocal attacks, both evaluation orders through tick {end}");
        }

        private static void RepairDecision(Side west, RidgeConfig cfg, int first)
        {
            int other = 1-first;
            string label = $"{west} west, first worker seat {first}";
            var workers = new int[2];
            int span=-1;
            void Stage(Duel d)
            {
                var map=d.View(first).Layout;
                int actual=Enumerable.Range(0,map.PublicCount).First(i=>Enumerable.Range(0,2).All(end=>{
                    var p=CrewStand(map,i,end);
                    return d.OpenProjectStand(Hull.Worker,p.X,p.Y) &&
                        Battlefield.Length(p.X-map.SpanX(i),p.Y-map.SpanY(i))<cfg.Sight(Hull.Worker) &&
                        map.FireLine(p.X,p.Y,map.SpanX(i),map.SpanY(i));
                }));
                Require(span<0 || actual==span,"Changed shared repair location");
                span=actual;
                d.CutPublicSpans();
                foreach(int s in new[]{first,other})
                {
                    var face=CrewStand(map,span,s==first ? 0 : 1);
                    workers[s]=TerrainStand(d,map,s,Hull.Worker,face.X,face.Y);
                }
                // Record actual observations before the two controllers
                // decide. Physical cuts never reveal themselves through fog.
                foreach(int s in new[]{first,other})
                {
                    d.StageRepairRaceSight(s,span,workers[s]);
                    var known=d.View(s);
                    Require(known.Layout.OpenMask.IsEmpty &&
                        RidgeBridgePermit.Allows(known,new Directive(Maneuver.Engineer,workers[s],span)),
                        $"{label} seat {s} lacked a known closed survey or legal repair");
                }
            }

            Directive Repair(int s) => new Directive(Maneuver.Engineer, workers[s], span);
            void Check(Duel d, DuelView v)
            {
                int s = v.Seat;
                int price = cfg.BridgePrice(v.Own, false);
                var paid = d.View(s);
                Require(!v.Layout.Open(span) && RidgeBridgePermit.Allows(v, Repair(s)) &&
                    paid.Passages[span].Builder == workers[s] && paid.Stock == cfg.StartAlloy-price &&
                    Actor(d, s, workers[s]).PaidAlloy == price, label + " private permit or escrow");
            }
            void Handoff(Duel d)
            {
                var won = d.View(first);
                var lost = d.View(other);
                var bounced = Actor(d, other, workers[other]);
                Require(won.Passages[span].Builder == workers[first] && won.Passages[span].Left == cfg.BridgeTicks(won.Own, false)-1 &&
                    won.Stock == cfg.StartAlloy-cfg.BridgePrice(won.Own, false) && lost.Stock == cfg.StartAlloy &&
                    !won.Layout.Open(span) && !lost.Layout.Open(span) && lost.Passages[span].Builder == 0 &&
                    bounced.Standby == Standby.NoLane && bounced.PaidAlloy == 0, label + " handoff or refund");
            }
            Side builder = first == 0 ? west : west == Side.FarShore ? Side.Custodians : Side.FarShore;
            int end = 1 + cfg.BridgeTicks(builder, false);
            var game = CompareDecisions(west, cfg, label, end, Stage, Repair, Check, Handoff);
            Require(game.View(0).Layout.Open(span) && game.View(1).Layout.Open(span), label + " bridge completion");
            ObserveDecisionOrder($"RepairDecision/{west}/first-{first}",new { West=west.ToString(), First=first, Span=span });
            Console.WriteLine($"PASS {label}, both claims legal, one handoff and one refund in both orders through tick {end}");
        }

        // The live Watch games have no order logger. Run a matched copy of each
        // with the real per-seat controllers and Apply, tracing attempts before
        // Step resolves combat and work. Compare both seats in all four games.
        private static Duel CompareDecisions(Side west, RidgeConfig cfg, string label, int end, Action<Duel> stage,
            Func<int, Directive> expected, Action<Duel, DuelView> checkOrder, Action<Duel>? handoff = null)
        {
            var sameDraw=RidgeMap.Reference.WithPrivateDeposits();
            Duel Start(bool reverse)
            {
                var d = Scenario.Watch(west, cfg, sameDraw, 0).WatchFixture;
                d.WatchTick(reverse);
                Require(d.Tick == 1 && d.AllActiveSeatsReady, label + " deployment");
                stage(d);
                return d;
            }
            var ab = Start(false);
            var ba = Start(true);
            var traced = new[] { Start(false), Start(true) };
            var bots = new[,] {
                { Duel.TrialOpponent(), Duel.TrialOpponent() },
                { Duel.TrialOpponent(), Duel.TrialOpponent() }
            };
            var orders = new List<(Directive order, bool legal)>[2];
            // One receiver per game and seat. Cold-decode each survey once,
            // then validate every full packet and compare the exact wire bytes.
            var primary = new[] { new SeatReceiver(), new SeatReceiver() };
            var copies = new[] { ba, traced[0], traced[1] }.Select(game =>
                (Game: game, Reports: new[] { new SeatReceiver(), new SeatReceiver() })).ToArray();
            void Decide(int first, Duel game)
            {
                var input = new[] { game.View(0), game.View(1) };
                foreach (int s in new[] { first, 1-first })
                {
                    var trace = new List<(Directive order, bool legal)>();
                    bots[first, s](input[s], (owner, order) =>
                    {
                        Require(owner == s, label + " controller crossed seats");
                        bool legal = game.Apply(owner, order);
                        trace.Add((order, legal));
                        return legal;
                    });
                    if (first == 0) orders[s] = trace;
                    else Require(orders[s].SequenceEqual(trace), $"{label} tick {game.Tick} seat {s} changed decision");
                    if (game.Tick == 1)
                    {
                        Require(trace.Contains((expected(s), true)), $"{label} seat {s} missing legal order");
                        checkOrder(game, input[s]);
                        if (handoff != null && s == first)
                            Require(SeatPacket(input[1-s]).SequenceEqual(SeatPacket(game.View(1-s))),
                                label + " private claim leaked to the second controller");
                    }
                }
            }
            for (int tick = 1; tick <= end; tick++)
            {
                Require(ab.Tick == tick, label + " clock stopped");
                for (int s = 0; s < 2; s++)
                {
                    var packet = primary[s].ReadSnapshot(ab.View(s));
                    foreach (var other in copies)
                        Require(packet.SequenceEqual(other.Reports[s].ReadSnapshot(other.Game.View(s))), $"{label} tick {tick} seat {s} report");
                }
                if (tick == 2) handoff?.Invoke(ab);
                if (tick == end) break;
                for (int first = 0; first < 2; first++)
                {
                    if ((tick-1) % cfg.ThinkTicks == 0) Decide(first, traced[first]);
                    traced[first].Step();
                }
                ab.WatchTick();
                ba.WatchTick(true);
            }
            return ab;
        }
    }
}
