#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Exercise the panel's query on a decoded seat packet, then send the
        // original directive to the authority. The expected answer is independent.
        private static void CheckPermit(Duel d, int seat, Directive order, bool expected)
        {
            var report = ShelterPacket(d, seat);
            bool preview = RidgeBridgePermit.Allows(report, order);
            bool accepted = d.Apply(seat, order);
            Require(preview == expected && accepted == expected,
                $"Bridge {order.Action} actor {order.Unit} span {order.X} y {order.Y}, seat {seat}, " +
                $"tick {d.Tick}, preview {preview}, accepted {accepted}, expected {expected}");
        }

        public static void BridgePermits()
        {
            foreach (int seat in new[] { 0, 1 })
            {
                var legacy = RidgeMap.Generate(68231, seat != 0).WithFrontier(true, true);
                var board = legacy.WithWilds();
                int sign = seat == 0 ? -1 : 1, rival = 1 - seat;
                int price = seat == 0 ? 120 : 150, ticks = seat == 0 ? 90 : 60;
                int north = board.MainY - 213347, south = board.MainY + 13400;
                const int outer = 3;
                var d = FreeStart(board);
                int Place(int offset, int y, bool carrying = false) =>
                    d.SpanFixture(seat, Hull.Worker, outer, sign * offset, y - board.SpanY(outer), carrying);
                // The north worker is on the opposite shore from its home.
                int upper = Place(-14000, north), lower = Place(11000, south);
                int loaded = Place(-11000, north + 2300, true);
                var ids = new HashSet<int> { lower, upper, loaded };
                var v = ShelterPacket(d, seat);
                var permit = RidgeBridgePermit.Preview(v, outer);
                Require(permit.ChooseSite && permit.Alloy == price && permit.Ticks == ticks &&
                    permit.Select(v.Units, ids, true, out _)?.Id == upper &&
                    permit.Select(v.Units, ids, false, out _)?.Id == lower,
                    "The two strip buttons did not quote and bind their nearby worker");
                var build = new Directive(Maneuver.SiteBridge, upper, outer, north);
                CheckPermit(d, rival, build, false);
                CheckPermit(d, seat, new Directive(Maneuver.SiteBridge, loaded, outer, north), false);
                CheckPermit(d, seat, new Directive(Maneuver.Engineer, upper, outer), false);
                CheckPermit(d, seat, new Directive(Maneuver.SiteBridge, upper, outer, board.MainY - 209999), false);
                CheckPermit(d, seat, build, true);
                CheckPermit(d, seat, build, true);
                CheckPermit(d, seat, new Directive(Maneuver.SiteBridge, lower, outer, south), false);
                CheckPermit(d, seat, new Directive(Maneuver.SiteBridge, upper, outer, north + 1), false);
                // Either outer button occupies only that single permit.
                int middle = d.SpanFixture(seat, Hull.Worker, 2, sign * 14000);
                CheckPermit(d, seat, new Directive(Maneuver.SiteBridge, middle, 2, board.SpanY(2)), true);
                var both = ShelterPacket(d, seat);
                Require(both.Passages[outer].Builder == upper && both.Passages[2].Builder == middle &&
                    both.Stock == 1000 - 2 * price, "The middle and outer jobs must remain independent");
                Order(d, seat, Maneuver.Stop, middle);
                var enRoute = Actor(d, seat, upper);
                Require(enRoute.TargetX == OriginX - sign * 11000 && enRoute.TargetY == north &&
                    enRoute.PaidAlloy == price && d.View(seat).Stock == 1000 - price &&
                    d.View(seat).Passages[outer].Total == ticks && Actor(d, seat, loaded).Cargo == 7,
                    "Bank, payment, duplicate dispatch or load changed");
                Order(d, seat, Maneuver.Stop, upper);
                Require(d.View(seat).Stock == 1000 && d.View(seat).Passages[outer].Builder == 0,
                    "Cancelling in transit must release the sole reservation");
                var local = new Directive(Maneuver.SiteBridge, lower, outer, south);
                CheckPermit(d, seat, local, true);
                d.Step();
                Require(d.View(seat).Passages[outer].Left == ticks - 1, "Expected actual work at the bank");
                Order(d, seat, Maneuver.Stop, lower);
                Require(d.View(seat).Stock == 1000 - price && d.View(seat).Passages[outer].Builder == 0 &&
                    !d.View(seat).Layout.Open(outer), "Cancelling on site recovered spent alloy or opened a deck");

                // Legacy board 2 remains a fixed alignment with field rates.
                var fixedMap = FreeStart(legacy);
                int worker = fixedMap.SpanFixture(seat, Hull.Worker, 2, sign * 11000);
                CheckPermit(fixedMap, seat, new Directive(Maneuver.SiteBridge, worker, 2, legacy.SpanY(2)), false);
                CheckPermit(fixedMap, seat, new Directive(Maneuver.Engineer, worker, 2), true);
                Require(fixedMap.View(seat).Stock == 1000 - price, "Legacy field price changed");

                // A rival commissions at the far end of the shared outer
                // permit. Before scouting, an unseen deck cannot reject or
                // discount our own distant dispatch, or become a breach target.
                var built = FreeStart(board);
                var empty = FreeStart(board);
                (int Builder, int Observer) Stage(Duel game)
                {
                    int builder = game.SpanFixture(seat, Hull.Worker, outer, sign * 11000, north - board.SpanY(outer));
                    int observer = game.SpanFixture(rival, Hull.Worker, outer, -sign * 15000, south - board.SpanY(outer));
                    return (builder, observer);
                }
                var pair = Stage(built);
                int other = pair.Observer;
                Require(pair == Stage(empty), "Paired seats need equal opening identities");
                CheckPermit(built, seat, new Directive(Maneuver.SiteBridge, pair.Builder, outer, north), true);
                Advance(built, ticks);
                Advance(empty, ticks);
                Require(built.View(seat).Layout.Open(outer), "Unseen deck did not open");
                var distant = new Directive(Maneuver.SiteBridge, other, outer, south);
                foreach (var game in new[] { built, empty })
                {
                    int guard = Own(game, rival, Hull.Patrol).Id;
                    CheckPermit(game, rival, new Directive(Maneuver.Breach, guard, outer), false);
                    CheckPermit(game, rival, distant, true);
                    game.Step();
                }
                bool EqualReports() => SeatPacket(built.View(rival)).SequenceEqual(SeatPacket(empty.View(rival)));
                Require(EqualReports(),
                    "Hidden construction affected a distant order or receipt before contact");
                foreach (var game in new[] { built, empty })
                {
                    Order(game, rival, Maneuver.Stop, other);
                    Require(game.View(rival).Stock == 1000, "Distant cancellation lost reserved alloy");
                    CheckPermit(game, rival, distant, true);
                }
                // Workers move 50 mm per tick under this preset. At 50 mm
                // from the physical shore, both packets must still be equal.
                Advance(built, 78);
                Advance(empty, 78);
                Require(Actor(built, rival, other).X == OriginX - sign * 11050 && EqualReports(),
                    "Competing permit disclosed before landing");
                built.Step();
                empty.Step();
                var arrived = ShelterPacket(built, rival);
                var held = arrived.Units.Single(u => u.Id == other);
                Require(held.State == Work.Idle && held.PaidAlloy == 0 && arrived.Stock == 1000 &&
                    held.Standby == Standby.NoLane && RidgeBridgePermit.Preview(arrived, outer).UnavailableAtBank(held) &&
                    !arrived.Passages[outer].Seen && !arrived.Passages[outer].Built &&
                    arrived.Passages[outer].Builder == 0 && arrived.Layout.SpanY(outer) == board.SpanY(outer) &&
                    empty.View(rival).Passages[outer].Builder == other && empty.View(rival).Stock == 1000 - (rival == 0 ? 120 : 150),
                    "At contact only the unavailable job and its released reservation may differ");
                Advance(built, Duel.Rate + 1);
                var pending = ShelterPacket(built, rival);
                Require(pending.Stock == 1000 && !pending.Passages[outer].Built &&
                    RidgeBridgePermit.Preview(pending, outer).UnavailableAtBank(pending.Units.Single(u => u.Id == other)),
                    "Idle owner lost the shore warning or gained the hidden footing");
                // A spotter from the other seat can see this worker, never
                // its failure, its proposed destination or its reservation.
                built.SpanFixture(seat, Hull.Scout, outer, -sign * 15500, south - board.SpanY(outer) + 3000);
                void NoPrivateReceipt()
                {
                    var observer = ShelterPacket(built, seat);
                    var visible = observer.Units.Single(u => u.Id == other);
                    Require(visible.Standby == Standby.Ready && visible.State == Work.Idle &&
                        visible.PaidAlloy == 0 && visible.Span == -1 && observer.Passages[outer].Builder == 0 &&
                        observer.Layout.SpanY(outer) == north, "Shore denial leaked to a rival observer");
                }
                NoPrivateReceipt();
                CheckPermit(built, rival, distant, true);
                NoPrivateReceipt();
                built.Step();
                NoPrivateReceipt();
                Require(Actor(built, rival, other).Standby == Standby.NoLane &&
                    built.View(rival).Stock == 1000 && !built.View(rival).Passages[outer].Built,
                    "A repeat without new sight must reach the same physical check and refund");
                built.SpanFixture(rival, Hull.Scout, outer, -sign * 15500, north - board.SpanY(outer) + 3000);
                var found = ShelterPacket(built, rival);
                Require(found.Passages[outer].Seen && found.Layout.Open(outer) &&
                    found.Layout.SpanY(outer) == north && found.Passages[outer].Total == 0,
                    "Scouting should reveal only the finished obstruction to another build");
                CheckPermit(built, rival, new Directive(Maneuver.SiteBridge, other, outer, south), false);
                CheckPermit(built, rival, new Directive(Maneuver.SiteBridge, other, outer, north), false);
                CheckPermit(built, rival, new Directive(Maneuver.Engineer, other, outer), false);
                int heavy = built.SpanFixture(rival, Hull.Heavy, outer, -sign * 11000, north - board.SpanY(outer) - 2100);
                CheckPermit(built, rival, new Directive(Maneuver.Breach, heavy, outer), true);
                Advance(built, 55);
                Require(!built.View(rival).Layout.Open(outer), "Breach did not clear the obstruction");
                CheckPermit(built, rival, distant, false);
                CheckPermit(built, rival, new Directive(Maneuver.Engineer, other, outer), true);
                var retry = Actor(built, rival, other);
                Require(retry.Standby == Standby.Ready && retry.TargetY == north && retry.State == Work.Engineer,
                    "Previous unavailability blocked a legitimate repair or changed the footing");
                CompetingFootings(board, seat, north, south, ticks);
                Console.WriteLine($"PASS bridge permits bank {seat} both strips, independent middle, cancellation, legacy, hidden work and contested footing");
            }
            BridgeQuoteChange();
        }

        private static void CompetingFootings(RidgeMap board, int seat, int north, int south, int ticks)
        {
            const int outer = 3;
            int rival = 1 - seat, sign = seat == 0 ? -1 : 1, fee = rival == 0 ? 120 : 150;
            int upper = north - board.SpanY(outer), lower = south - board.SpanY(outer);
            var d = FreeStart(board);
            // Enter the southern crew first so its last work tick before
            // discovering the rival happens just before the northern seal.
            int a = d.SpanFixture(rival, Hull.Worker, outer, -sign * 11000, lower);
            int b = d.SpanFixture(seat, Hull.Worker, outer, sign * 11000, upper);
            d.SpanFixture(seat, Hull.Scout, outer, -sign * 15500, lower + 3000);
            CheckPermit(d, seat, new Directive(Maneuver.SiteBridge, b, outer, north), true);
            Advance(d, ticks - 2);
            CheckPermit(d, rival, new Directive(Maneuver.SiteBridge, a, outer, south), true);
            Advance(d, 2);
            // Both real decoders must accept this tick, including the seat
            // that sees the opposing worker and knows a different footing.
            var winner = ShelterPacket(d, seat);
            var working = ShelterPacket(d, rival);
            Require(winner.Units.Any(u => u.Id == a) && winner.Passages[outer].Open &&
                winner.Layout.SpanY(outer) == north && winner.Passages[outer].Builder == 0 &&
                !working.Passages[outer].Built && working.Passages[outer].Builder == a &&
                working.Passages[outer].Y == south && working.Stock == 1000 - fee,
                "A visible opposing worker replaced a known footing or disclosed it to its own side");
            d.Step();
            var lost = ShelterPacket(d, rival);
            Require(lost.Stock == 1000 - fee && !lost.Passages[outer].Built && lost.Passages[outer].Builder == 0 &&
                lost.Units.Single(u => u.Id == a).Standby == Standby.NoLane,
                "A completed handoff returned spent materials or revealed the opposing alignment");

            // Discover a different locked alignment after that deck is
            // already down. Legal sight can update while the clock is frozen.
            var r = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians, RiverSettings(), rival == 0, board);
            Require(r.Apply(0, Ready) && r.Apply(1, Ready), "Replacement fixture readiness");
            int crew = r.SpanFixture(seat, Hull.Worker, outer, sign * 11000, upper);
            // In the solo case the opposing bot never receives a wire view.
            Order(r, seat, Maneuver.SiteBridge, crew, outer, north);
            Advance(r, ticks);
            int gun = r.SpanFixture(seat, Hull.Heavy, outer, sign * 11000, upper - 2100);
            Order(r, seat, Maneuver.Breach, gun, outer);
            Advance(r, 55);
            int enRoute = r.SpanFixture(rival, Hull.Worker, outer, -sign * 15000, lower);
            CheckPermit(r, rival, new Directive(Maneuver.SiteBridge, enRoute, outer, south), true);
            var held = ShelterPacket(r, rival);
            Require(!held.Passages[outer].Built && held.Stock == 1000 - fee, "Hidden breach affected escrow");
            int now = r.Tick;
            if (rival == 0)
            {
                Order(r, rival, Maneuver.Pause, 1);
                Order(r, rival, Maneuver.Tune, GridField("fog"), 0, 0);
            }
            else r.SpanFixture(rival, Hull.Scout, outer, -sign * 15500, upper + 3000);
            var revealed = ShelterPacket(r, rival);
            Require(revealed.Tick == now && revealed.Stock == 1000 && revealed.Passages[outer].Built &&
                !revealed.Passages[outer].Open && revealed.Layout.SpanY(outer) == north &&
                revealed.Passages[outer].Builder == 0 && revealed.Units.Single(u => u.Id == enRoute).PaidAlloy == 0,
                "New sight failed to retire a contradictory proposal and refund it on the same tick");
            CheckPermit(r, rival, new Directive(Maneuver.SiteBridge, enRoute, outer, south), false);
        }

        private static void BridgeQuoteChange()
        {
            var board = RidgeMap.Generate(68231, false).WithFrontier(true, true).WithWilds();
            var d = new Duel(Arena.Ridge, Side.FarShore, Side.Custodians, RidgeConfig.Default, true, board);
            Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Quote fixture readiness");
            int id = d.SpanFixture(0, Hull.Worker, 2, -14000);
            var order = new Directive(Maneuver.SiteBridge, id, 2, board.SpanY(2));
            d.Step();
            CheckPermit(d, 0, order, true);
            Order(d, 0, Maneuver.Tune, GridField("fs.newBridge"), 500, 0);
            Order(d, 0, Maneuver.Tune, GridField("fs.newBridgeTicks"), 300, 1);
            CheckPermit(d, 0, order, true);
            var packet = ShelterPacket(d, 0);
            Require(packet.Passages[2].Total == 720 && packet.Stock == 100,
                "A repeated order must not reprice the reservation after a live edit");
            Order(d, 0, Maneuver.Stop, id);
            var ready = ShelterPacket(d, 0);
            var offer = RidgeBridgePermit.Preview(ready, 2);
            Require(ready.Stock == 220 && offer.Alloy == 500 && offer.Ticks == 300 &&
                offer.Select(ready.Units, new HashSet<int> { id }, false, out bool unloaded) == null && unloaded,
                "Old fee refunded incorrectly or new offer ignored the revised budget");
            CheckPermit(d, 0, order, false);
            Console.WriteLine("PASS current bridge quote rechecked after tuning, accepted work retained its terms");
        }
    }
}
