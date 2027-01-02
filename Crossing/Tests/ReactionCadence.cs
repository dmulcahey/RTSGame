#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Stop and position two guards to stage a raid. The host owns sight,
        // combat, movement, planning and acceptance of each response.
        private static (int guard, int raider) PatrolContact(Duel d, int seat)
        {
            int sign = seat == 0 ? -1 : 1;
            var home = d.View(seat);
            int guard = Own(d, seat, Hull.Patrol).Id;
            int raider = Own(d, 1 - seat, Hull.Patrol).Id;
            Order(d, seat, Maneuver.Stop, guard);
            Order(d, 1 - seat, Maneuver.Stop, raider);
            // Both actors must be in this patrol's assigned district. Preserve the 4 m feint.
            var map = d.TestPhysicalDeposits;
            // Other guards keep their live assignments. Keep the intruder outside
            // their pursuit envelope, even after another response interval of travel.
            var peers = home.Units.Where(c => c.Seat == seat && c.Kind == Hull.Patrol && c.Id != guard).ToArray();
            bool Isolated(int x, int y)
            {
                foreach (var peer in peers)
                {
                    long dx = peer.X - x, dy = peer.Y - y;
                    long limit = RidgeAdvance.Sight(home, peer.Kind) + 2L * FrontierCampus.ReactionSeconds * peer.Speed +
                        2L * RidgeBody.Bound(Hull.Patrol, map.Scale);
                    if (dx * dx + dy * dy <= limit * limit) return false;
                }
                return true;
            }
            var (x,y) = OpenStrip(map, 2000, RidgeLayout.Clearance, across:true,
                anchor:home.Layout.Pad(home.HomePad), accept:(u,v) =>
                    Isolated(u-sign*2000,v) &&
                    map.InHomeland(home.HomePad,u+sign*2000,v) && map.InHomeland(home.HomePad,u-sign*2000,v) &&
                    d.OpenForStage(guard,u+sign*2000,v) && d.OpenForStage(raider,u-sign*2000,v) &&
                    map.FireLine(u-2000,v,u+2000,v));
            d.StageReach(guard, (x + sign * 2000, y));
            d.StageReach(raider, (x - sign * 2000, y));
            Require(d.View(seat).Units.Single(c => c.Seat != seat).Id == raider &&
                Actor(d, seat, guard).AttackId < 0, "Home patrol needs one fresh, visible raider");
            return (guard, raider);
        }

        internal static void ReactionCadence()
        {
            int reaction = GridField("reactionTicks"), planning = GridField("thinkTicks");
            RidgeConfig Rules(int plan, int patrol) =>
                Preset((planning, plan), (reaction, patrol), (GridField("fog"), 1));
            var linked = Rules(30, 0);
            Require(linked.PatrolInterval == 30 && RidgeConfig.Standard.ReactionTicks == 0 &&
                !linked.TrySet(reaction, 1, out _) && !linked.TrySet(reaction, 315, out _) &&
                !RidgeScope.Supported(reaction), "Patrol interval default, step, limit or scope");

            // Identical legal information and money up to the feint. A faster
            // patrol can answer it before planning. A slower one must wait.
            foreach (int seat in new[] { 0, 1 })
            {
                var survey = RidgeMap.Reference.WithPrivateDeposits();
                Duel Opening(int patrol)
                {
                    var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, Rules(30, patrol), true, survey);
                    Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Patrol readiness");
                    d.Step();
                    while (d.Tick < 16) { d.Think(seat); d.Step(); }
                    return d;
                }
                var fast = Opening(15);
                var slow = Opening(45);
                var missed = Opening(45);
                var normal = Opening(0);
                var retreat = Own(fast, 1 - seat, Hull.Patrol);
                var (guard, raider) = PatrolContact(fast, seat);
                var baseline = fast.View(seat);
                // The patrol cut omits the economic survey. It still needs its own assigned
                // homeland, including the nonzero one, without disclosing rival starts.
                fast.CheckControllerInputs();
                foreach (var d in new[] { slow, missed, normal })
                {
                    Require(PatrolContact(d, seat) == (guard, raider), "Opening roster changed");
                    var report = d.View(seat);
                    Require((report.Stock, report.Rare, report.Delivered, report.DeliveredRare) ==
                        (baseline.Stock, baseline.Rare, baseline.Delivered, baseline.DeliveredRare) &&
                        report.Units.Select(c => (c.Id, c.X, c.Y, c.Health, c.Queued, c.TargetX, c.TargetY))
                        .SequenceEqual(baseline.Units.Select(c => (c.Id, c.X, c.Y, c.Health, c.Queued, c.TargetX, c.TargetY))),
                        "Patrol choices received different contacts or income");
                }
                foreach (var d in new[] { fast, slow, missed, normal })
                {
                    d.Think(seat);
                    var v = d.View(seat);
                    Require((v.Stock, v.Rare, v.Research, v.GridPriority) ==
                        (baseline.Stock, baseline.Rare, baseline.Research, baseline.GridPriority) &&
                        v.Units.Where(c => c.Id != guard).Select(c => (c.Id, c.State, c.Queued, c.AttackId))
                        .SequenceEqual(baseline.Units.Where(c => c.Id != guard).Select(c => (c.Id, c.State, c.Queued, c.AttackId))),
                        "Patrol check replanned the economy or changed another assignment");
                    Require(Actor(d, seat, guard).AttackId == (d == fast ? raider : -1),
                        "Home patrol answered on the wrong tick");
                }
                // The linked guard answers with the next plan. The slower
                // interval straddles that plan and must wait until tick 46.
                foreach (var d in new[] { normal, slow })
                {
                    int due = d == normal ? 31 : 46;
                    for (d.Step(); d.Tick < due; d.Step())
                    {
                        d.Think(seat);
                        Require(Actor(d, seat, guard).AttackId < 0, $"Early patrol at {d.Tick}");
                    }
                    d.Think(seat);
                    Require(Actor(d, seat, guard).AttackId == raider, $"Missing patrol at {due}");
                }
                while (slow.Tick < 61) { slow.Step(); slow.Think(seat); }
                Require(Actor(slow, seat, guard).AttackId == raider, "Intervening plan cancelled a pursuit");
                // Withdraw the same one-tick feint from both clocks. The fast
                // patrol must drop its target and the slow one must never pursue.
                foreach (var d in new[] { fast, missed })
                {
                    d.StageReach(raider, (retreat.X, retreat.Y));
                    while (d.Tick < 46)
                    {
                        d.Step();
                        d.Think(seat);
                        Require(d.View(seat).Units.All(c => c.Seat == seat) && Actor(d, seat, guard).AttackId < 0,
                            "Patrol targeted an absent raider");
                    }
                }
                Scenario.ObserveOutcome($"HomePatrol/seat-{seat}",new { Seat=seat, Guard=guard, Raider=raider,
                    FastTick=fast.Tick, LinkedTick=normal.Tick, SlowTick=slow.Tick, MissedTick=missed.Tick },
                    "RIDGE_ROLES.DuelChecks.ReactionCadence");
            }
            PatrolWireAndPause(planning, reaction);
            PatrolWatch(Rules(60, 15));
            Console.WriteLine("PASS both home banks, patrol 15 / linked 30 / 45, legal targets, lost sight, pause, rule frames and Watch");
        }

        private static void PatrolWireAndPause(int planning, int reaction)
        {
            var d = DeployedMatch(solo: true);
            Advance(d, 16);
            var (guard, raider) = PatrolContact(d, 1);
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, reaction, 15);
            Adjust(d, planning, 90);
            d.Think(1);
            d.Step();
            Require(d.Tick == 16 && Actor(d, 1, guard).AttackId < 0 &&
                !d.Apply(1, new Directive(Maneuver.Tune, reaction, 30, d.ConfigRevision)) &&
                !d.Apply(0, new Directive(Maneuver.Tune, reaction, 16, d.ConfigRevision)) &&
                !d.Apply(0, new Directive(Maneuver.Tune, reaction, 30, d.ConfigRevision - 1)),
                "Paused patrol ran, or an illegal edit succeeded");
            var report = ShelterPacket(d, 0);
            Require(report.Config.ThinkTicks == 90 && report.Config.PatrolInterval == 15 &&
                report.ConfigRevision == 2, "Host lost the independent interval");
            var packet = SeatPacket(report);
            int hash = packet.AsSpan().IndexOf(BitConverter.GetBytes(report.Config.Hash));
            int version = hash + sizeof(int) + 1, count = version + sizeof(int);
            Require(hash >= 0 && BitConverter.ToInt32(packet, version) == RidgeConfig.Version &&
                BitConverter.ToInt32(packet, count) == RidgeConfig.Count, "Missing full rule frame");
            void Reject(int offset, int value)
            {
                var bytes = (byte[])packet.Clone();
                BitConverter.GetBytes(value).CopyTo(bytes, offset);
                using var r = new BinaryReader(new MemoryStream(bytes));
                Require(r.ReadByte() == DuelWire.Playing, "Patrol frame type");
                try { DuelWire.ReadView(r); }
                catch (InvalidDataException) { return; }
                throw new InvalidOperationException("Malformed patrol rules admitted");
            }
            Reject(version, RidgeConfig.Version - 1);
            Reject(count, GridField("shotRevealTicks")); // Complete prior width, even under the current header.
            Reject(count, RidgeConfig.Count - 1);
            Reject(count + (reaction + 1) * sizeof(int), 16);
            Order(d, 0, Maneuver.Step, 0);
            d.Think(1);
            d.Step();
            Require(d.Paused && d.Tick == 17 && Actor(d, 1, guard).AttackId == raider, "Paused step missed the response");
            Adjust(d, reaction, 0);
            Require(d.Config.PatrolInterval == 90, "Zero failed to rejoin the edited planning interval");
            var pair = DeployedMatch(d.Config);
            Require(!pair.Apply(0, new Directive(Maneuver.Tune, reaction, 15)) &&
                !pair.Apply(1, new Directive(Maneuver.Tune, reaction, 15)), "Paired clients edited AI timing");
            Scenario.ObserveOutcome(nameof(PatrolWireAndPause),new { Guard=guard, Raider=raider, d.Tick,
                d.Paused, d.Config.ThinkTicks, d.Config.PatrolInterval },
                "RIDGE_ROLES.DuelChecks.ReactionCadence");
        }

        private static void PatrolWatch(RidgeConfig rules)
        {
            var survey = RidgeMap.Reference.WithPrivateDeposits();
            RidgeWatch Open(int speed) => Scenario.Watch(Side.Custodians, rules, survey, 0, speed:speed);
            var slow = Open(10);
            var fast = Open(80);
            var reversed = Open(10).WatchFixture;
            slow.Advance(536000);
            fast.Advance(67000);
            for (int i = 0; i < 16; i++) reversed.WatchTick(true);
            foreach (var d in new[] { slow.WatchFixture, fast.WatchFixture, reversed })
            {
                Require(d.Tick == 16, "Watch cadence depends on speed");
                PatrolContact(d, 1);
            }
            slow.Display(RidgeWatch.All);
            fast.Display(0);
            slow.Advance(40000);
            fast.Advance(5000);
            reversed.WatchTick(true);
            Require(slow.Tick == 17 && fast.Tick == 17 && Own(slow.WatchFixture, 1, Hull.Patrol).AttackId ==
                Own(slow.WatchFixture, 0, Hull.Patrol).Id, "Watch missed an intermediate patrol check");
            foreach (int seat in new[] { 0, 1 })
            {
                var actual = SeatPacket(slow.Observe(seat));
                Require(actual.SequenceEqual(SeatPacket(fast.Observe(seat))) &&
                    actual.SequenceEqual(SeatPacket(reversed.WatchReport(seat))), "Watch speed or evaluation order changed a report");
            }
            Scenario.ObserveOutcome(nameof(PatrolWatch),new { SlowTick=slow.Tick, FastTick=fast.Tick, ReversedTick=reversed.Tick },
                "RIDGE_ROLES.DuelChecks.ReactionCadence");
        }
    }
}
