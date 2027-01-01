#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private const int RequiredDamagingWindows = 16;
        // Outcomes publish only from the whole WATCH_PRESSURE suite. The same
        // delegate under FRONTIER and RIDGE_MANAGED families publishes nothing.
        private const string WatchPressureSuite = "WATCH_PRESSURE";

        internal static void WatchPressure()
        {
            WatchPressureBoundary();
            ProducerAllocationChecks();
            // One authority draw supplies both branches. A public survey can
            // produce different private deposits and occupied home districts.
            var survey = RidgeMap.Reference.WithPrivateDeposits();
            foreach (Side west in new[] { Side.FarShore, Side.Custodians })
            {
                Duel Opening()
                {
                    var d = Scenario.Open(Arena.Ridge, west, RidgeSeats.OtherFaction(west), survey: survey);
                    Scenario.Audience(d);
                    return d;
                }
                var ab = Opening();
                var ba = Opening();
                ab.WatchTick();
                ba.WatchTick(true);
                Require(ab.Tick == 1 && ba.Tick == 1, "Observer deployment order");
                int assigned = ab.Deployment?.AssignedDraw ?? -1;
                Require(ab.AllActiveSeatsReady && ba.AllActiveSeatsReady && assigned >= 0 &&
                    ba.Deployment?.AssignedDraw == assigned && ab.ResourceFixtureMap.SameSurvey(ba.ResourceFixtureMap) &&
                    ab.ResourceFixtureMap.SameDeposits(ba.ResourceFixtureMap),
                    $"First-contact branches have different authority inputs for {west}");
                for (int seat = 0; seat < ab.SeatCount; seat++)
                    Require(SeatPacket(ab.View(seat)).SequenceEqual(SeatPacket(ba.View(seat))),
                        $"Occupied opening differs before first-contact staging for {west}, seat {seat}, draw {assigned}");
                // Only the contact's position is staged. The opponents have yet
                // to choose their opening economic and military orders.
                foreach (var d in new[] { ab, ba })
                {
                    var first = Own(d, 0, Hull.Patrol);
                    var second = Own(d, 1, Hull.Patrol);
                    StageWatchContact(d, first, second);
                    for (int seat = 0; seat < 2; seat++)
                    {
                        int rival = seat == 0 ? second.Id : first.Id;
                        var opponents = d.View(seat).Units.Where(c => c.Seat != seat).ToArray();
                        Require(opponents.Length == 1 && opponents[0].Id == rival, "First contact was not isolated");
                    }
                }
                for (int seat = 0; seat < ab.SeatCount; seat++)
                    Require(SeatPacket(ab.View(seat)).SequenceEqual(SeatPacket(ba.View(seat))),
                        $"Staged first-contact inputs differ for {west}, seat {seat}, draw {assigned}");
                var guards=new[]{Own(ab,0,Hull.Patrol).Id,Own(ab,1,Hull.Patrol).Id};
                var shots=new long[guards.Length];
                var struck=new bool[guards.Length];
                var hits=new BattleEvent[guards.Length];
                int launchTick=-1;
                int decisions = ab.View(0).Config.ThinkTicks + 1;
                for (int i = 0; i < decisions; i++)
                {
                    ab.WatchTick();
                    ba.WatchTick(true);
                    Require(ab.Tick == i + 2 && ab.Tick == ba.Tick, "Decision clock diverged");
                    var events=ab.WatchReport(RidgeWatch.All).Events;
                    Require(events.SequenceEqual(ba.WatchReport(RidgeWatch.All).Events),
                        $"First-contact event order changed {west}, tick {ab.Tick}, draw {assigned}");
                    for(int seat=0;seat<guards.Length;seat++)
                    {
                        if(i==0)
                        {
                            var launch=events.Single(e=>e.Tick==ab.Tick && e.Phase==RidgeEventPhase.Launch &&
                                e.Source==guards[seat]);
                            Require(launch.Damage==0 && launch.Target==-1,"Damage disclosed at launch");
                            shots[seat]=launch.Serial;
                            launchTick=ab.Tick;
                        }
                        // Keep the first reciprocal hit. Later hits cannot clear it.
                        else if(!struck[seat])
                            foreach(var e in events)
                                if(e.Tick==ab.Tick && e.Phase==RidgeEventPhase.Impact &&
                                    e.LaunchSerial==shots[seat] && e.Target==guards[1-seat] && e.Damage>0)
                                {
                                    struck[seat]=true;
                                    hits[seat]=e;
                                    break;
                                }
                    }
                    for (int seat = 0; seat < 2; seat++)
                        Require(SeatPacket(ab.View(seat)).SequenceEqual(SeatPacket(ba.View(seat))),
                            $"First-contact order changed {west}, tick {ab.Tick}, seat {seat}, draw {assigned}");
                }
                Require(struck.All(hit=>hit),"First contact needs real reciprocal hits");
                Console.WriteLine($"PASS first contact {west} both AI evaluation orders, reciprocal fire and both reports through tick {ab.Tick}");
                Scenario.ObserveDirectOutcome(WatchPressureSuite, $"first-contact/{west}", new
                {
                    West = west.ToString(), Draw = assigned, Tick = ab.Tick, Decisions = decisions,
                    LaunchTick = launchTick, Guards = guards, Launches = shots,
                    Impacts = hits.Select(h => new { h.Tick, h.LaunchSerial, h.Target, h.Damage }).ToArray()
                });
            }

            SharedWatchRows();
            HeldVolleys();
        }

        internal static void StageWatchContact(Duel game, Contact first, Contact second)
        {
            var ground = game.OccupiedFixtureGround;
            var roster = game.WatchReport(RidgeWatch.All).Units
                .Where(c => c.Id != first.Id && c.Id != second.Id).ToArray();
            int spacing = game.Scale.Gap(first.Kind, second.Kind);
            int half = Math.Max(3000, spacing / 2 + 2);

            bool ClearBore(Contact gun, Contact target, (int X, int Y) from, (int X, int Y) to)
            {
                int aimZ = ground.SupportGrade(to.X, to.Y) + game.Scale.For(game.Participants[target.Seat].Faction, target.Kind).Height / 2;
                var ray = new RidgeFlightSweep.Segment(from.X, from.Y, ground.SupportGrade(from.X, from.Y),
                    to.X, to.Y, aimZ);
                return ground.FireLine(from.X, from.Y, to.X, to.Y) &&
                    RidgeMountGeometry.TryPatrol(game.Scale, game.Participants[gun.Seat].Faction, out var mount) &&
                    mount.TryAim(ray, gun.FaceX, gun.FaceY, out var bore) &&
                    RidgeFlightSweep.Terrain(bore, ground, out _) == RidgeFlightSweep.TerrainResult.Clear;
            }

            bool TryStage((int X, int Y) left, (int X, int Y) right)
            {
                double distance = Battlefield.Length(left.X - right.X, left.Y - right.Y);
                if (distance <= spacing || distance > Math.Min(first.Reach, second.Reach) ||
                    game.ResourceFixtureMap.Blocked(left.X, left.Y) || game.ResourceFixtureMap.Blocked(right.X, right.Y) ||
                    !game.OpenForStage(first.Id, left.X, left.Y) || !game.OpenForStage(second.Id, right.X, right.Y) ||
                    ground.Overhead(left.X, left.Y) != RidgeMap.Canopy.Open ||
                    ground.Overhead(right.X, right.Y) != RidgeMap.Canopy.Open)
                    return false;
                foreach (var actor in roster)
                {
                    var other = actor.Seat == first.Seat ? right : left;
                    int sight = Math.Max(game.Config.Sight(actor.Kind), game.Config.Sight(Hull.Patrol));
                    int clear = RidgeTactics.MaximumSight(game.Config, sight) + game.Scale.Sweep(actor.Kind);
                    if (Battlefield.Length(other.X - actor.X, other.Y - actor.Y) <= clear) return false;
                }
                if (!ClearBore(first, second, left, right) || !ClearBore(second, first, right, left)) return false;
                game.SetObserverFixture(first.Id, left);
                game.SetObserverFixture(second.Id, right);
                return true;
            }

            // The chart origin does not identify a drivable crossing. Prefer
            // real deck stations, then search the connected mainland.
            for (int span = 0; span < ground.PublicCount; span++)
                if (ground.Open(span) && ground.Spans[span].Length > 2 * half &&
                    TryStage(DeckStation(ground, span, -half), DeckStation(ground, span, half))) return;
            foreach (int home in ground.Homelands)
                foreach (var (x, y) in ground.MainlandSites(home))
                    if (TryStage((x - half, y), (x + half, y)) || TryStage((x, y - half), (x, y + half))) return;
            throw new InvalidOperationException($"No isolated reciprocal Patrol positions on {ground.Code}");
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
            StageWatchContact(game,patrol,enemy);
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
            Require(game.OpenForStage(enemy.Id,enemy.X,enemy.Y),"Original Patrol stand is occupied");
            game.SetObserverFixture(enemy.Id,(enemy.X,enemy.Y));
            Scenario.Order(game,1,new Directive(Maneuver.Grid,home.Id,RidgeGrid.Normal));
            var next=game.WatchReports();
            CheckSeat(next[west]);
            CheckSeat(next[east]);
            Require(next[all].Tick==first[all].Tick && next[west].ReportedContact(enemy.Id)==null &&
                Row(next[west],patrol.Id).AttackId==-1 && Row(next[all],patrol.Id).AttackId==enemy.Id &&
                Row(next[east],home.Id).GridHeld==0 && Row(first[east],home.Id).GridHeld!=0 &&
                prior.SequenceEqual(SeatPacket(first[west])),"Target or grid edits crossed a Watch publication");
            bool reattack=game.Apply(0,new Directive(Maneuver.Attack,patrol.Id,enemy.Id));
            Require(!reattack,
                "A previously accepted attack was still legal after losing sight of the same Patrol");

            // The enemy sees the post and the approach, never its policy or
            // boarding reservation. Full can reuse the exact owner rows.
            var post=Own(game,0,Hull.Base);
            var ground = game.OccupiedFixtureGround;
            var body = RidgeBody.From(post, game.View(post.Seat).Own);
            var target = (worker.X, worker.Y);
            int sight = RidgeAdvance.Sight(next[east], enemy);
            Require(sight > 0 && next[east].ReportedContact(post.Id) == null &&
                next[east].ReportedContact(worker.Id) == null, "Expected a hidden post and worker before observation");
            Require(!game.OpenForStage(enemy.Id,worker.X,worker.Y),"The worker's occupied stand admitted a Patrol");

            bool ClearRay((int X, int Y) from, (int X, int Y) to) =>
                Battlefield.Length(to.X - from.X, to.Y - from.Y) <= sight &&
                ground.FireLine(from.X, from.Y, to.X, to.Y);
            // The observer needs an optical path to the worker and to a post
            // face. An HQ exit is only one possible point and may be occupied.
            var approach = SurveyStands(ground, target)
                .TakeWhile(p => Math.Max(Math.Abs(p.X - worker.X), Math.Abs(p.Y - worker.Y)) <= sight)
                .Where(p => !game.ResourceFixtureMap.Blocked(p.X, p.Y) && game.OpenForStage(enemy.Id, p.X, p.Y) &&
                    ClearRay(p, target) && ClearRay(p, body.Nearest(p.X, p.Y)))
                .Select(p => ((int X, int Y)?)p).FirstOrDefault() ??
                throw new InvalidOperationException($"No supported observer position for worker {worker.Id} and post {post.Id} on {ground.Code}");
            game.SetObserverFixture(enemy.Id,approach);
            var visible = game.View(enemy.Seat);
            Require(!visible.Controls(post.Seat) && !game.CanSeeThrough(enemy.Seat, post.Seat) &&
                visible.ReportedContact(post.Id) is { Sighting: > 0 } && visible.ReportedContact(worker.Id) is { Sighting: > 0 },
                "The hostile Patrol did not establish ordinary sight of the post and worker");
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
            // Raw report fields behind each assertion above, in audience order.
            Scenario.ObserveDirectOutcome(WatchPressureSuite, "SharedWatchRows", new
            {
                first[all].Tick, Patrol = patrol.Id, Enemy = enemy.Id, Home = home.Id, Worker = worker.Id, Post = post.Id,
                First = new
                {
                    WestEnemySighting = Row(first[west],enemy.Id).Sighting, FullEnemySighting = Row(first[all],enemy.Id).Sighting,
                    EastHomeGrid = (int)Row(first[east],home.Id).GridHeld, FullHomeGrid = (int)Row(first[all],home.Id).GridHeld,
                    WestPatrolAttack = Row(first[west],patrol.Id).AttackId
                },
                Next = new
                {
                    next[all].Tick, WestEnemyReported = next[west].ReportedContact(enemy.Id) != null,
                    WestPatrolAttack = Row(next[west],patrol.Id).AttackId, FullPatrolAttack = Row(next[all],patrol.Id).AttackId,
                    EastHomeGrid = (int)Row(next[east],home.Id).GridHeld, ReattackAccepted = reattack
                },
                Shelter = new
                {
                    WestWorkerBoarding = Row(shelter[west],worker.Id).BoardingId,
                    EastWorkerBoarding = Row(shelter[east],worker.Id).BoardingId,
                    WestPostHold = Row(shelter[west],post.Id).HoldPost, EastPostHold = Row(shelter[east],post.Id).HoldPost,
                    NextWestPostHold = Row(next[west],post.Id).HoldPost,
                    NextWestWorkerBoarding = Row(next[west],worker.Id).BoardingId
                }
            });
        }

        private static void HeldVolleys()
        {
            // Exercise stock gameplay past its admitted audience window, then
            // keep genuine volleys going long enough to exercise the installed reserve.
            ObserveVolleys(RidgeConfig.Standard, installed: false);
            ObserveVolleys(WatchEnduranceRules(), installed: true);
        }

        private static bool SustainedPressure(long[] seen, int[] deaths, int[] hitWindows, int threshold) =>
            seen.Min() > threshold && deaths.Min() >= 1 && hitWindows.Min() >= RequiredDamagingWindows;

        private static void WatchPressureBoundary()
        {
            // These earlier live runs saw the events below. Replay their
            // aggregate counts independently of damage, terrain and arrival
            // timing. The live fixture still has to cross the installed limit.
            const int historicalThreshold = 73_726;
            var deaths = new[] { 1, 1, 1 };
            var windows = new[] { RequiredDamagingWindows, RequiredDamagingWindows, RequiredDamagingWindows };
            var seen = new long[] { historicalThreshold + 1, historicalThreshold + 1, historicalThreshold + 1 };
            Require(SustainedPressure(seen, deaths, windows, historicalThreshold),
                "First complete Watch pressure control refused");
            foreach (int incomplete in new[] { 64_760, 64_734, historicalThreshold })
            {
                seen[2] = incomplete;
                Require(!SustainedPressure(seen, deaths, windows, historicalThreshold),
                    $"Incomplete Watch pressure control ({incomplete}) accepted");
            }
            Array.Fill(seen, (long)BattleEvent.Limit);
            Require(!SustainedPressure(seen, deaths, windows, BattleEvent.Limit),
                "Watch pressure did not have to cross the installed limit");
            Array.Fill(seen, (long)BattleEvent.Limit + 1);
            Require(SustainedPressure(seen, deaths, windows, BattleEvent.Limit),
                "First complete installed Watch pressure control refused");
            deaths[1] = 0;
            Require(!SustainedPressure(seen, deaths, windows, BattleEvent.Limit),
                "Watch pressure accepted a stream without a lethal event in every view");
            deaths[1] = 1;
            windows[1]--;
            Require(!SustainedPressure(seen, deaths, windows, BattleEvent.Limit),
                "Watch pressure accepted insufficient damaging windows");
        }

        private static RidgeConfig WatchEnduranceRules()
        {
            int damage = Math.Max(RidgeConfig.Setting(GridField("Patrol.damage")).Min,
                RidgeConfig.Standard.Damage(Hull.Patrol) / 2);
            return CapacityRules(("Patrol.hp", RidgeConfig.Setting(GridField("Patrol.hp")).Max),
                ("Patrol.damage", damage),
                ("Patrol.periodTicks", RidgeConfig.Setting(GridField("Patrol.periodTicks")).Min));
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
            // Hold the occupied fight fixed while varying the observation cadence.
            // A second construction can roll new deposits and move the firing grid.
            var opening = frequent.CaptureCheckpoint();
            var skipped = opening.Restore();
            Require(skipped.StagedSource && skipped.SourceSeed == (frequent.Recording?.SourceSeed ?? frequent.SourceSeed),
                "Volley comparison lost its staged recording source");
            Require(skipped.Tick == 0 && skipped.AllActiveSeatsReady && opening.State.SequenceEqual(skipped.SaveState()),
                "Volley cadence branches did not start from the same occupied fight");
            Scenario.Staged(skipped);
            int threshold = installed ? BattleEvent.Limit : BattleEvent.ObserverWindow(rules, skipped.Participants);
            // Require damaging impacts across separate windows as well as
            // serial pressure. Empty ticks and flight segments alone fail.
            const int minimum = RequiredDamagingWindows;
            int volleys=skipped.Config.Hits(Hull.Patrol) / skipped.Config.Damage(Hull.Patrol) + 1;
            int maximum=checked(minimum + volleys * skipped.Config.Period(Hull.Patrol) / window);
            Scenario.Audience(frequent);
            Scenario.Audience(skipped);
            // Read the desk's presentation stream in addition to the raw
            // histories. Rotate the active perspective between live volleys.
            var lens = new RidgeWatch.Lens();
            int active = RidgeWatch.All;
            long cut = lens.Read(skipped, active).EventSerial;
            var seen = new long[3];
            var retired = new bool[3];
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
                    retired[k] |= v.Events.Length != 0 && v.Events[0].Serial > 1;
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
            Require(SustainedPressure(seen, deaths, hitWindows, threshold),
                $"No sustained pressure or lethal event, target >{threshold}, seen {seen.Min()}, lethal {deaths.Min()}, damaging windows {hitWindows.Min()}");
            Require(retired.All(value => value), "A Watch view did not retire any older combat events");
            Require(repairs[0] == 7 && repairs[1] == 7 && repairs[2] == 0, "Paid service lost or leaked");
            Console.WriteLine($"PASS {4*frames} held-tick perspective switches, no stale cues, next volleys and private histories intact");
            Console.WriteLine($"PASS observer 8x {delayMs}ms gaps x{frames}, target >{threshold}, Full/A/B events {string.Join("/", seen)}, repair {string.Join("/", repairs)}, lethal {string.Join("/", deaths)}, damaging windows {string.Join("/", hitWindows)}");
            // Per-view counts in Full, seat 0, seat 1 order. The threshold is the
            // live production value: ObserverWindow for stock, BattleEvent.Limit installed.
            Scenario.ObserveDirectOutcome(WatchPressureSuite, installed ? "HeldVolleys/installed-reserve" : "HeldVolleys/stock", new
            {
                Threshold = threshold, Window = window, Frames = frames, skipped.Tick,
                Seen = seen, Deaths = deaths, HitWindows = hitWindows, Repairs = repairs
            });
        }
    }
}
