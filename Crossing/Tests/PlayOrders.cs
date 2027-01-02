#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Each opening uses the ordinary Standard roster, fog and orders.
        // Report independent failures together, even if a later step cannot run.
        public static void PlayOrders()
        {
            var failures = new List<string>();
            void Play(string name, Action scenario)
            {
                try { scenario(); Console.WriteLine($"PASS PlayOrders {name}"); }
                catch (InvalidOperationException error)
                {
                    failures.Add($"{name}: {error.Message}");
                    Console.WriteLine($"FAIL PlayOrders {name}: {error.Message}");
                }
            }

            Play("switch staffing while a rallied worker is paid", PlayStaffing);
            Play("change resource mid-haul then send a manual order", PlayHaul);
            Play("change fire policy on the march", PlayMarchPolicies);
            Require(failures.Count == 0, string.Join(" | ", failures));
        }

        private const string PlayOrdersCase = "RIDGE_SCENARIOS.DuelChecks.PlayOrders";

        internal sealed record PlayStaffingOutputs();

        private static void PlayStaffing()
        {
            var (d,values)=Scenario.Situation.LoadTimeline<PlayStaffingOutputs>("play-orders-staffing", startGameplay:false);
            using var __assertions=Scenario.Situation.PreparationAssertions("play-orders-staffing");
            const string predicate = "PlayOrders/PlayStaffing";
            int startTick = d.Tick;
            using var gameplay = Scenario.TimedGameplay(d, predicate);
            d.Step();
            const int seat = 0;
            var start = d.View(seat);
            int home = Own(d, seat, Hull.Base).Id;
            int node = RidgeLayout.HomeNode(start.HomePad);
            var workers = start.Units.Where(c => c.Seat == seat && c.Kind == Hull.Worker).ToArray();
            int guards = start.Units.Count(c => c.Seat == seat && c.Kind == Hull.Patrol);
            Contact Hq() => Actor(d, seat, home);
            // Open the river-side lane before sending the new worker into it.
            var outer = workers.OrderByDescending(c => c.X).First();
            March(d, seat, outer.Id, (outer.X + 4000, outer.Y));
            Order(d, seat, Maneuver.RallyNode, home, node);
            Order(d, seat, Maneuver.Maintain, home, (int)Hull.Worker, workers.Length + 1);
            d.Step();
            var paid = Hq();
            int cash = start.Stock - start.Config.Price(Hull.Worker);
            Require(paid.Queued == 1 && paid.Next == Hull.Worker && d.View(seat).Stock == cash,
                "initial staffing did not purchase one worker");

            Order(d, seat, Maneuver.Reserve, 0, cash, RidgeStanding.ReserveStep);
            Order(d, seat, Maneuver.Maintain, home, (int)Hull.Patrol, guards + 1);
            var switched = Hq();
            Require(switched.Next == Hull.Worker && switched.QueueTicks == paid.QueueTicks && switched.RallyNode == node,
                "changing the staffing role overwrote paid work or rally");
            Until(d, paid.QueueTicks + Duel.Rate, () => Hq().Standby == Standby.Budget,
                "guard reserve did not take effect after the paid worker exited");
            var recruit = d.View(seat).Units.Single(c => c.Seat == seat && c.Kind == Hull.Worker &&
                workers.All(w => w.Id != c.Id));
            Console.WriteLine($"staff tick={d.Tick} worker={recruit.Id} duty={recruit.Duty} seam={recruit.NodeId} HQ={Hq().Standby}");
            Require(recruit.Duty == Duty.Alloy && recruit.NodeId == node && Hq().Queued == 0 &&
                d.View(seat).Stock == cash, "recruit missed the open home seam or reserve was breached");

            int floor = cash - start.Config.Price(Hull.Patrol);
            Order(d, seat, Maneuver.Reserve, 0, floor, RidgeStanding.ReserveStep);
            Until(d, Duel.Rate, () => Hq().Queued == 1, "guard blocked at an exactly affordable reserve");
            var guard = Hq();
            Order(d, seat, Maneuver.Maintain, home, (int)Hull.Patrol, 0);
            Require(guard.Next == Hull.Patrol && Hq().Queued == 1 && Hq().Maintain == 0 &&
                Hq().RallyNode == node && d.View(seat).Stock == floor, "canceling replacement changed paid guard or reserve");
            Until(d, guard.QueueTicks + Duel.Rate, () => Hq().Queued == 0, "guard did not leave HQ");
            var end = d.View(seat);
            Require(end.Units.Count(c => c.Seat == seat && c.Kind == Hull.Patrol) == guards + 1 &&
                end.Stock == floor + end.Delivered, "unexpected guard count or debit");
            // Far Shore can gather before commissioning, but the cold shop cannot credit a return.
            Contact Carrier() => Actor(d, seat, recruit.Id);
            bool Arrived()
            {
                var c = Carrier();
                return c.State == Work.Return && c.X == c.TargetX && c.Y == c.TargetY;
            }
            int deadline = d.Tick + 15 * Duel.Rate;
            Until(d, deadline - d.Tick - start.Config.WorksSeat, Arrived, "rallied worker never reached the receiver");
            var held = d.View(seat);
            Require(held.HomeWorks.Phase == SitePhase.Cold && held.Stock == floor && held.Delivered == 0 &&
                Carrier().Cargo == start.Config.Load(false), "cold shop credited or lost the rallied worker's load");
            Order(d, seat, Maneuver.Found, 0, (int)WorksAction.Commission);
            Until(d, deadline - d.Tick, () => d.View(seat).Delivered > 0, "rallied worker never delivered");
            var final = d.View(seat);
            Console.WriteLine($"staff tick={final.Tick} floor={floor} stock={final.Stock} delivered={final.Delivered}");
            var unloaded = Carrier();
            Require(final.HomeWorks.Online && unloaded.Cargo == 0 && final.Delivered == start.Config.Load(false) &&
                final.Stock == floor + final.Delivered && final.Research == 0 && final.Doctrine == 0,
                "worker income or player control changed");
            Scenario.ObserveOutcome(predicate, new { StartTick = startTick, EndTick = final.Tick,
                PaidQueue = paid.Queued, PaidRole = paid.Next.ToString(), SwitchedRole = switched.Next.ToString(),
                PaidTicks = paid.QueueTicks, SwitchedTicks = switched.QueueTicks,
                Node = node, RallyNode = switched.RallyNode, RecruitNode = recruit.NodeId, RecruitDuty = recruit.Duty.ToString(),
                GuardCount = guards, FinalGuardCount = end.Units.Count(c => c.Seat == seat && c.Kind == Hull.Patrol),
                Floor = floor, HeldStock = held.Stock, HeldPhase = held.HomeWorks.Phase.ToString(), HeldDelivery = held.Delivered,
                FinalOnline = final.HomeWorks.Online, FinalCargo = unloaded.Cargo, final.Delivered, FinalStock = final.Stock,
                final.Research, final.Doctrine }, casePrefix:PlayOrdersCase);
        }

        private static void PlayHaul()
        {
            // No rare assignment until there is a survey. A survey alone cannot make the trip safe.
            const string predicate = "PlayOrders/PlayHaul";
            var (d, _) = Scenario.Situation.LoadTimeline<DetectorServiceArmOutputs>("detector-service-arm-0", startGameplay:false);
            int startTick = d.Tick;
            using var gameplay = Scenario.TimedGameplay(d, predicate);
            d.Step();
            const int seat = 1;
            var start = d.View(seat);
            int node = RidgeLayout.HomeNode(start.HomePad);
            int id = Own(d, seat, Hull.Worker).Id;
            Contact Carrier() => Actor(d, seat, id);
            Order(d, seat, Maneuver.Duty, id, (int)Duty.Alloy);
            Until(d, start.Config.GatherTicks + 8 * Duel.Rate, () => Carrier().Cargo > 0, "no alloy pickup");
            var load = Carrier();
            Order(d, seat, Maneuver.Duty, id, (int)Duty.Rare);
            var switched = Carrier();
            int switchingStock = d.View(seat).Stock;
            Require(switched.Duty == Duty.Rare && switched.Cargo == load.Cargo &&
                switched.CargoKind == load.CargoKind && switchingStock == start.Stock,
                "resource change discarded, converted or sold cargo in transit");
            Until(d, 8 * Duel.Rate, () => Carrier().Cargo == 0, "reassigned worker did not unload");
            Advance(d, Duel.Rate);
            var end = d.View(seat);
            var worker = Carrier();
            Console.WriteLine($"haul tick={end.Tick} cargo={load.Cargo} alloy={end.Stock - start.Stock} rare={end.Rare - start.Rare} state={worker.Standby}");
            Require(end.Stock == start.Stock + load.Cargo && end.Delivered == load.Cargo &&
                end.Rare == start.Rare && end.Remaining[node] == start.Remaining[node] - load.Cargo,
                "first load was not paid once in its original currency at Standard recovery");
            Require(worker.Duty == Duty.Rare && worker.NodeId < 0 && worker.Standby == Standby.NoWork,
                "a hidden deposit influenced standing work");
            // The host map supplies only the observer's staging position. The worker still uses seat knowledge.
            var map = d.ResourceFixtureMap;
            var post = (from i in Enumerable.Range(0, map.DrySites)
                        let seam = map.Site(i)
                        where map.Active(end.Config, i) &&
                            RidgeLayout.IsRare(seam.Type) && !end.KnownSeam(i)
                        from slot in Enumerable.Range(0, RidgeLayout.SlotCount)
                        let p = map.PickupAt(i, slot)
                        where d.OpenProjectStand(Hull.Worker, p.X, p.Y)
                        orderby Battlefield.Length(p.X-worker.X,p.Y-worker.Y) descending
                        select (i, p)).First();
            d.StageLandmarkActor(seat, Hull.Worker, post.p.X, post.p.Y);
            d.Step();
            var observed = d.View(seat);
            Require(observed.Observed(post.i) && observed.Remaining[post.i] > 0,
                "forward observer failed to survey the remote seam");
            Until(d, 2 * Duel.Rate, () => Carrier().Standby == Standby.Unsafe,
                "expected a warning for the remote seam beyond the observed corridor");
            var unsafeRoute = Carrier();
            Require(unsafeRoute.Duty == Duty.Rare && unsafeRoute.NodeId < 0,
                "remote survey authorized an unsafe trip");
            Order(d, seat, Maneuver.Gather, id, node);
            Advance(d, Duel.Rate);
            var manual = Carrier();
            Require(manual.Duty == Duty.Off && manual.NodeId == node && manual.State == Work.Gather,
                "auto rare overrode the manual home order");
            Scenario.ObserveOutcome(predicate, new { StartTick = startTick, EndTick = d.Tick,
                Load = load.Cargo, SwitchedLoad = switched.Cargo, OriginalKind = load.CargoKind,
                SwitchedKind = switched.CargoKind, SwitchedDuty = switched.Duty.ToString(),
                InitialStock = start.Stock, SwitchingStock = switchingStock, PaidStock = end.Stock, end.Delivered,
                InitialRare = start.Rare, PaidRare = end.Rare, DepositDecrement = start.Remaining[node] - end.Remaining[node],
                HiddenStandby = worker.Standby.ToString(), HiddenNode = worker.NodeId,
                WasKnown = end.KnownSeam(post.i), Surveyed = observed.Observed(post.i), SurveyStock = observed.Remaining[post.i],
                SurveyStandby = unsafeRoute.Standby.ToString(), SurveyDuty = unsafeRoute.Duty.ToString(), SurveyNode = unsafeRoute.NodeId,
                HomeNode = node, ManualNode = manual.NodeId, ManualDuty = manual.Duty.ToString(), ManualWork = manual.State.ToString()
            }, casePrefix:PlayOrdersCase);
        }

        internal sealed record PlayMarchPoliciesOutputs();

        private static void PlayMarchPolicies()
        {
            var (d,values)=Scenario.Situation.LoadTimeline<PlayMarchPoliciesOutputs>("play-orders-march-policies", startGameplay:false);
            using var __assertions=Scenario.Situation.PreparationAssertions("play-orders-march-policies");
            const string predicate = "PlayOrders/PlayMarchPolicies";
            int startTick = d.Tick;
            using var gameplay = Scenario.TimedGameplay(d, predicate);
            d.Step();
            const int seat = 0;
            var v = d.View(seat);
            var guards = v.Units.Where(c => c.Seat == seat && c.Kind == Hull.Patrol).ToArray();
            var policies = new[] { FirePolicy.Hold, FirePolicy.Free, FirePolicy.ArmedOnly };
            Require(guards.Length == policies.Length, "need the Standard three-guard opening");
            foreach (var guard in guards)
            {
                Order(d, seat, Maneuver.Stance, guard.Id, (int)FirePolicy.Hold);
                March(d, seat, guard.Id, (guard.X - 3000, guard.Y));
            }
            Advance(d, Duel.Rate / 2);
            var moving = guards.Select(g => Actor(d, seat, g.Id)).ToArray();
            for (int i = 0; i < guards.Length; i++)
            {
                Require(moving[i].State == Work.Move && moving[i].X < guards[i].X &&
                    moving[i].TargetX == guards[i].X - 3000, "guard was not marching before the switch");
                Order(d, seat, Maneuver.Stance, guards[i].Id, (int)policies[i]);
            }
            Advance(d, Duel.Rate / 2);
            var failures = new List<string>();
            var finished = new Contact[moving.Length];
            for (int i = 0; i < moving.Length; i++)
            {
                var before = moving[i];
                var after = finished[i] = Actor(d, seat, before.Id);
                Console.WriteLine($"guard {after.Id} {after.Fire} x={before.X}->{after.X} goal={before.TargetX}->{after.TargetX} state={after.State}");
                if (after.X >= before.X || after.TargetX != before.TargetX || after.TargetY != before.TargetY)
                    failures.Add(after.Fire.ToString());
            }
            Require(failures.Count == 0, "fire policy interrupted a terrain march: " + string.Join(", ", failures));
            Scenario.ObserveOutcome(predicate, new { StartTick = startTick, EndTick = d.Tick, Guards = guards.Select((guard, i) => new
            {
                guard.Id, StartX = guard.X, MovingX = moving[i].X, EndX = finished[i].X,
                MovingWork = moving[i].State.ToString(), Policy = finished[i].Fire.ToString(),
                MovingTargetX = moving[i].TargetX, MovingTargetY = moving[i].TargetY,
                EndTargetX = finished[i].TargetX, EndTargetY = finished[i].TargetY
            }).ToArray() }, casePrefix:PlayOrdersCase);
        }
    }
}
