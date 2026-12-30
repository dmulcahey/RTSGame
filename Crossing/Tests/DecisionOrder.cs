#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void DecisionOrder()
        {
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                IsolatedBridge(RidgeMap.Reference,seat,false);
            IsolatedBridge(RidgeMap.Generate(905595137),1,true);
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

        // Keep both outcomes on real openings. An observed outage can
        // matter even with another deck intact. Check actual patrol access
        // from the approach and each working exit, then let the AI decide.
        private static void IsolatedBridge(RidgeMap survey,int seat,bool detour)
        {
            var cfg=RiverSettings();
            var d=CrossingMatch(survey,cfg);
            d.Step();
            var open=d.View(seat);
            var map=open.Layout;
            var hq=Own(d,seat,Hull.Base);
            var lot=new RidgeSite(hq);
            var guard=Own(d,seat,Hull.Patrol);
            int span=-1;
            (int X,int Y) near=default,far=default,stand=default,shot=default,clear=default;
            foreach(int i in Enumerable.Range(0,map.PublicCount))
            {
                if(open.Passages[i].Seen || d.View(1-seat).Passages[i].Seen) continue;
                var cut=map.WithPassages(map.OpenMask.Without(i));
                if(cut.OpenMask.IsEmpty) continue;
                int end=RidgeBridgePermit.EndOf(map,i,hq.X,hq.Y);
                near=map.Approach(i,end);
                far=map.Approach(i,1-end);
                bool Through((int X,int Y) p)=>Duel.FieldRoute(p.X,p.Y,far.X,far.Y,cut,Hull.Patrol)!=null;
                if(!RidgeConvoy.Clear(map,Hull.Patrol,near.X,near.Y,far.X,far.Y)) continue;
                bool local=Enumerable.Range(0,RidgeSite.ExitCount)
                    .Select(k=>RidgeConvoy.Door(lot,Hull.Patrol,k)).Any(p=>
                        RidgeConvoy.Fits(cut,Hull.Patrol,p.X,p.Y) && Through(p));
                if((Through(near) && local)!=detour || detour && !Through((guard.X,guard.Y))) continue;
                int sign=end==0 ? -1 : 1;
                int range=(int)Math.Ceiling((map.GapHalf(i)+1)/map.Spans[i].Cos)+map.Scale.Service(Hull.Heavy);
                if(range>=cfg.Reach(Hull.Heavy)) continue;
                shot=DeckStation(map,i,sign*range);
                stand=CrewStand(map,i,end);
                int gap=map.Scale.Gap(Hull.Heavy,Hull.Worker)+map.Scale.Service(Hull.Heavy);
                clear=DeckStation(map,i,sign*((int)Math.Ceiling(map.Spans[i].Length/2)+gap+map.Scale.Service(Hull.Worker)));
                if(!d.OpenProjectStand(Hull.Heavy,shot.X,shot.Y) || !d.OpenProjectStand(Hull.Heavy,clear.X,clear.Y) ||
                    !d.OpenProjectStand(Hull.Worker,stand.X,stand.Y) ||
                    !RidgeConvoy.Clear(cut,Hull.Heavy,shot.X,shot.Y,clear.X,clear.Y) ||
                    !map.FireLine(shot.X,shot.Y,map.SpanX(i),map.SpanY(i))) continue;
                span=i;
                break;
            }
            Require(span>=0,$"Missing breach control {map.Code} seat={seat} detour={detour}");
            int gun=TerrainStand(d,map,seat,Hull.Heavy,shot.X,shot.Y);
            Order(d,seat,Maneuver.Breach,gun,span);
            int shots=(cfg.SpanHP+cfg.Damage(Hull.Heavy)-1)/cfg.Damage(Hull.Heavy);
            Until(d,shots*cfg.Period(Hull.Heavy)+cfg.CollapseTicks,
                ()=>!d.View(seat).Passages[span].Open,"Breach never reached the observer");
            Order(d,seat,Maneuver.March,gun,clear.X,clear.Y);
            Until(d,Rate+OrderedTravelTicks(d,seat,gun,clear),
                ()=>At(Actor(d,seat,gun),clear),"Gun failed to clear the deck");
            int hand=TerrainStand(d,map,seat,Hull.Worker,stand.X,stand.Y);
            var v=d.View(seat);
            var remote=d.View(1-seat);
            Require(v.Passages[span].Seen && !v.Layout.Open(span) && !v.Layout.OpenMask.IsEmpty &&
                !remote.Passages[span].Seen && remote.Layout.Open(span),"Breach leaked or no open alternative remained");
            Duel.TrialOpponent()(remote,(_,order)=>{
                Require(order.Action!=Maneuver.Engineer && order.Action!=Maneuver.SiteBridge,"Repair leaked an unseen loss");
                return false;
            });
            int sent=0;
            Duel.TrialOpponent()(v,(owner,order)=>{
                if(order.Action==Maneuver.Engineer || order.Action==Maneuver.SiteBridge)
                {
                    Require(!detour && order.Action==Maneuver.Engineer && order.Unit==hand && order.X==span &&
                        RidgeBridgePermit.Allows(v,order),"AI chose an unnecessary or unreachable bridge");
                    sent++;
                }
                return d.Apply(owner,order);
            });
            Require(sent==(detour ? 0 : 1),"Repair decision ignored the known passage on "+map.Code);
            if(detour)
            {
                // Confirm the surviving route can take an actual patrol,
                // not merely two points on the public survey.
                Order(d,seat,Maneuver.March,guard.Id,far.X,far.Y);
                var patrol=Actor(d,seat,guard.Id);
                Require(patrol.State==Work.Move && !patrol.RouteHeld &&
                    (patrol.TargetX,patrol.TargetY)==far,"Surviving patrol route refused");
            }
            else
            {
                var builder=Actor(d,seat,hand);
                Require(builder.State==Work.Engineer && !builder.RouteHeld &&
                    builder.PaidAlloy==cfg.BridgePrice(v.Own,false),"Bridge crew stranded or unpaid");
                Advance(d,cfg.BridgeTicks(v.Own,false));
                Require(d.View(seat).Layout.OpenMask==map.OpenMask &&
                    RidgeConvoy.Clear(d.View(seat).Layout,Hull.Patrol,near.X,near.Y,far.X,far.Y),"No usable repaired crossing");
            }
            Console.WriteLine($"PASS {map.Code} seat {seat} repair={sent} detour={detour} hidden loss respected");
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
