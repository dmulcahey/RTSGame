#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void WatchPressure()
        {
            ProducerAllocationChecks();
            foreach (Side west in new[] { Side.FarShore, Side.Custodians })
            {
                Duel Opening()
                {
                    var d = Scenario.Open(Arena.Ridge, west, Side.FarShore);
                    Scenario.Audience(d);
                    return d;
                }
                var ab = Opening();
                var ba = Opening();
                ab.WatchTick();
                ba.WatchTick(true);
                Require(ab.Tick == 1 && ba.Tick == 1, "Observer deployment order");
                // Only the contact's position is staged. The opponents have yet
                // to choose their opening economic and military orders.
                foreach (var d in new[] { ab, ba })
                {
                    for (int seat = 0; seat < 2; seat++)
                    {
                        var v = d.View(seat);
                        var unit = Own(d, seat, Hull.Patrol);
                        d.SetObserverFixture(unit.Id, (RidgeLayout.OriginX + (2 * seat - 1) * 3000, v.Layout.MainY));
                    }
                    for (int seat = 0; seat < 2; seat++)
                        Require(d.View(seat).Units.Count(c => c.Seat != seat) == 1, "First contact was not isolated");
                }
                var guards=new[]{Own(ab,0,Hull.Patrol).Id,Own(ab,1,Hull.Patrol).Id};
                var shots=new long[guards.Length];
                var struck=new bool[guards.Length];
                int decisions = ab.View(0).Config.ThinkTicks + 1;
                for (int i = 0; i < decisions; i++)
                {
                    ab.WatchTick();
                    ba.WatchTick(true);
                    Require(ab.Tick == i + 2 && ab.Tick == ba.Tick, "Decision clock diverged");
                    var events=ab.WatchReport(-1).Events;
                    for(int seat=0;seat<guards.Length;seat++)
                    {
                        if(i==0)
                        {
                            var launch=events.Single(e=>e.Tick==ab.Tick && e.Phase==RidgeEventPhase.Launch &&
                                e.Source==guards[seat]);
                            Require(launch.Damage==0 && launch.Target==-1,"Damage disclosed at launch");
                            shots[seat]=launch.Serial;
                        }
                        else struck[seat]|=events.Any(e=>e.Tick==ab.Tick && e.Phase==RidgeEventPhase.Impact &&
                            e.LaunchSerial==shots[seat] && e.Target==guards[1-seat] && e.Damage>0);
                    }
                    for (int seat = 0; seat < 2; seat++)
                        Require(SeatPacket(ab.View(seat)).SequenceEqual(SeatPacket(ba.View(seat))),
                            $"First-contact order changed {west}, tick {ab.Tick}, seat {seat}");
                }
                Require(struck.All(hit=>hit),"First contact needs real reciprocal hits");
                Console.WriteLine($"PASS first contact {west} both AI evaluation orders, reciprocal fire and both reports through tick {ab.Tick}");
            }

            SharedWatchRows();
            HeldVolleys();
        }

        private static void SharedWatchRows()
        {
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,
                RidgeConfig.Standard);
            Scenario.Audience(game);
            game.WatchTick();
            var patrol=Own(game,0,Hull.Patrol);
            var enemy=Own(game,1,Hull.Patrol);
            var home=Own(game,1,Hull.Base);
            var worker=Own(game,0,Hull.Worker);
            int y=game.View(0).Layout.MainY;
            int gap=game.Scale.Gap(Hull.Patrol,Hull.Patrol);
            game.SetObserverFixture(patrol.Id,(RidgeLayout.OriginX-gap,y));
            game.SetObserverFixture(enemy.Id,(RidgeLayout.OriginX+gap,y));
            Scenario.Order(game,0,new Directive(Maneuver.Attack,patrol.Id,enemy.Id));
            Scenario.Order(game,1,new Directive(Maneuver.Train,home.Id,(int)Hull.Worker));
            Scenario.Order(game,1,new Directive(Maneuver.Grid,home.Id,RidgeGrid.Suspended));
            const int all=0, west=1, east=2;
            var first=game.WatchReports();
            Require(first.Length==1+game.SeatCount && first[all].IsAllSeatsObserver &&
                first[west].Seat==0 && !first[west].IsAllSeatsObserver && first[east].Seat==1 && !first[east].IsAllSeatsObserver,
                "Full and seat reports were not published in audience order");
            Contact Row(DuelView view,int id) => view.ReportedContact(id) ??
                throw new InvalidOperationException($"Missing contact {id} on Watch seat {view.Seat}");
            void CheckSeat(DuelView view)
            {
                Require(SeatPacket(view).SequenceEqual(SeatPacket(game.WatchReport(view.Seat))),
                    $"Shared rows changed the seat {view.Seat} packet");
            }
            CheckSeat(first[west]);
            CheckSeat(first[east]);
            Require(Row(first[all],worker.Id)==Row(first[west],worker.Id) &&
                Row(first[all],enemy.Id)!=Row(first[west],enemy.Id) &&
                Row(first[west],enemy.Id).Sighting!=0 && Row(first[all],enemy.Id).Sighting==0,
                "Watch shared an opponent or duplicated an unchanged owner");
            Require(Row(first[east],home.Id).GridHeld!=0 && Row(first[all],home.Id).GridHeld==0 &&
                Row(first[west],patrol.Id).AttackId==enemy.Id,"Grid preview leaked or target missing");
            var prior=SeatPacket(first[west]);
            // A different sighting and grid budget can be published at the
            // same tick. Neither may alter a previously returned report.
            game.SetObserverFixture(enemy.Id,(enemy.X,enemy.Y));
            Scenario.Order(game,1,new Directive(Maneuver.Grid,home.Id,RidgeGrid.Normal));
            var next=game.WatchReports();
            CheckSeat(next[west]);
            CheckSeat(next[east]);
            Require(next[all].Tick==first[all].Tick && next[west].ReportedContact(enemy.Id)==null &&
                Row(next[west],patrol.Id).AttackId==-1 && Row(next[all],patrol.Id).AttackId==enemy.Id &&
                Row(next[east],home.Id).GridHeld==0 && Row(first[east],home.Id).GridHeld!=0 &&
                prior.SequenceEqual(SeatPacket(first[west])),"Target or grid edits crossed a Watch publication");

            // The enemy sees the post and the approach, never its policy or
            // boarding reservation. Full can reuse the exact owner rows.
            var post=Own(game,0,Hull.Base);
            game.SetObserverFixture(enemy.Id,(worker.X,worker.Y));
            Scenario.Order(game,0,new Directive(Maneuver.HoldPost,post.Id,1));
            Scenario.Order(game,0,new Directive(Maneuver.Shelter,worker.Id,post.Id));
            var shelter=game.WatchReports();
            CheckSeat(shelter[west]);
            CheckSeat(shelter[east]);
            Require(Row(shelter[west],worker.Id).BoardingId==post.Id &&
                Row(shelter[west],worker.Id)==Row(shelter[all],worker.Id) &&
                Row(shelter[west],post.Id).HoldPost && !Row(shelter[east],post.Id).HoldPost &&
                Row(shelter[east],worker.Id).BoardingId==0 && !Row(next[west],post.Id).HoldPost &&
                Row(next[west],worker.Id).BoardingId==0,"Shared shelter facts escaped their seat or tick");
        }

        private static void HeldVolleys()
        {
            // Exercise stock gameplay past its admitted audience window. The
            // same seventy guards die before crossing the installed reserve,
            // so also exercise that boundary with a legal endurance preset.
            ObserveVolleys(RidgeConfig.Standard, installed: false);
            var endurance = CapacityRules(("Patrol.hp", RidgeConfig.Setting(GridField("Patrol.hp")).Max),
                ("Patrol.periodTicks", RidgeConfig.Setting(GridField("Patrol.periodTicks")).Min));
            ObserveVolleys(endurance, installed: true);
        }

        private static void ObserveVolleys(RidgeConfig rules, bool installed)
        {
            // Same 70-guard simultaneous volley and paid service as the real
            // host transport check. Step without AI so neither fixture can
            // recruit or move an extra defender. Compare each viewer against
            // that viewer's every-tick events, never another seat's list.
            const int delayMs = 50;
            int window = Duel.Rate * RidgeWatch.Maximum * delayMs / (1000 * RidgeWatch.Scale);
            Require(window == 12, "Update the observation window if the clock changes");
            var frequent = Duel.RidgeVolleyFixture(repair: true, config: rules);
            var skipped = Duel.RidgeVolleyFixture(repair: true, config: rules);
            int threshold = installed ? BattleEvent.Limit : BattleEvent.ObserverWindow(rules, skipped.Participants);
            // Require damaging impacts across separate windows as well as
            // serial pressure. Empty ticks and flight segments alone fail.
            const int minimum=16;
            int volleys=skipped.Config.Hits(Hull.Patrol) / skipped.Config.Damage(Hull.Patrol) + 1;
            int maximum=minimum + volleys * skipped.Config.Period(Hull.Patrol) / window;
            Scenario.Audience(frequent);
            Scenario.Audience(skipped);
            // Read the desk's presentation stream in addition to the raw
            // histories. Rotate the active perspective between live volleys.
            var lens = new RidgeWatch.Lens();
            int active = RidgeWatch.All;
            long cut = lens.Read(skipped, active).EventSerial;
            var seen = new long[3];
            int[] repairs = new int[3], deaths = new int[3], hitWindows = new int[3];
            int frames = 0;
            for (; frames < maximum && (hitWindows.Min() < minimum || seen.Min() <= threshold); frames++)
            {
                var expected = new[] { new List<BattleEvent>(), new List<BattleEvent>(), new List<BattleEvent>() };
                for (int i = 0; i < window; i++)
                {
                    frequent.Step();
                    skipped.Step();
                    for (int bank = -1; bank <= 1; bank++)
                    {
                        var v = bank < 0 ? frequent.WatchReport(-1) : frequent.View(bank);
                        expected[bank + 1].AddRange(v.Events.Where(e => e.Tick == frequent.Tick));
                    }
                }
                Require(skipped.Tick == (frames + 1) * window, "Skipped observation lost a step");
                var live = lens.Read(skipped, active);
                Require(live.EffectsThrough == cut &&
                    live.Events.Where(e => e.Serial > live.EffectsThrough).SequenceEqual(expected[active + 1]),
                    $"Observer lens lost new events at {live.Tick}");
                Require(lens.Read(skipped, active).EffectsThrough == cut, "Rereading the active view cleared its new volley");
                // Full → A → B → Full, plus one step, all at a held tick.
                for (int swap = 0; swap < 4; swap++)
                {
                    int bank = active == 1 ? RidgeWatch.All : active + 1;
                    var switched = lens.Read(skipped, bank);
                    var raw = skipped.WatchReport(bank);
                    Require(switched.EffectsThrough == raw.EventSerial &&
                        switched.Events.SequenceEqual(raw.Events) && raw.EffectsThrough == 0,
                        $"Old volley remained eligible after switching to {bank} at {switched.Tick}");
                    active = bank;
                    cut = switched.EffectsThrough;
                }
                var views=skipped.WatchReports();
                foreach (int bank in new[] { 1, -1, 0 })
                {
                    int k = bank + 1;
                    var v=views[k];
                    var events = v.Events.Where(e => e.Serial > seen[k]).ToArray();
                    Require(events.SequenceEqual(expected[k]), $"Lost or duplicated event in view {bank} at {v.Tick}");
                    if (events.Any(e => e.Phase == RidgeEventPhase.Impact && e.Damage > 0)) hitWindows[k]++;
                    foreach (var e in events)
                    {
                        Require(e.Serial == ++seen[k], "Gap in local event stream");
                        if (e.Lethal) deaths[k]++;
                        repairs[k] += e.Repaired;
                    }
                    Require(v.EventSerial == seen[k] && !skipped.WatchReport(bank).Events.Any(e => e.Serial > seen[k]),
                        "Viewing the same tick reissued an event");
                }
            }
            Require(seen.Min() > threshold && deaths.Min() >= 1 && hitWindows.Min() >= minimum,
                $"No sustained pressure or lethal event, target >{threshold}, seen {seen.Min()}, lethal {deaths.Min()}, damaging windows {hitWindows.Min()}");
            Require(repairs[0] == 7 && repairs[1] == 7 && repairs[2] == 0, "Paid service lost or leaked");
            Console.WriteLine($"PASS {4*frames} held-tick perspective switches, no stale cues, next volleys and private histories intact");
            Console.WriteLine($"PASS observer 8x {delayMs}ms gaps x{frames}, target >{threshold}, Full/A/B events {string.Join("/", seen)}, repair {string.Join("/", repairs)}, lethal {string.Join("/", deaths)}, damaging windows {string.Join("/", hitWindows)}");
        }
    }
}
