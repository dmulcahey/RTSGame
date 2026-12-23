#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Stage the same researched lots as the convoy checks. Use ordinary
        // orders for payment, cancellation, placement, rally and clearance.
        private static void FabricationBank(RidgeMap board, int seat, Hull kind)
        {
            int rival = 1 - seat;
            var side = RidgeDesigns.Get(kind).Side;
            var other = side == Side.Custodians ? Side.FarShore : Side.Custodians;
            var cfg = Preset((GridField("startAlloy"), 1800), (GridField("startRare"), 200),
                (GridField("basePower"), 8), (GridField("baseCompute"), 8), (GridField("fog"), 1),
                (GridField("weatherTicks"), 0), (GridField("deployTicks"), 15));
            var d = Scenario.Open(Arena.Ridge, seat == 0 ? side : other, seat == 1 ? side : other,
                cfg, false, board, freePlacement: true, worldScale: false);
            Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Fabrication readiness");
            Order(d, seat, Maneuver.Found, 0, (int)WorksAction.Commission);
            Advance(d, cfg.WorksSeat + 2);
            int host = d.StageConvoy(seat, kind);
            d.Step();
            int worker = Own(d, seat, Hull.Worker).Id;
            var site = new RidgeSite(Actor(d, seat, host));
            var support = d.View(seat).Units.Single(c => c.Seat == seat && c.Kind == site.Kind && c.Id != host);
            // The north door is legal on both banks. The tower clips the
            // turning circle well outside its centre, on otherwise open land.
            const int north = 2;
            const byte bay = north + 1;
            var door = RidgeConvoy.Door(site, kind, north);
            var alternate = RidgeConvoy.Door(site, kind, 0);
            int edge = door.Y - RidgeConvoy.Radius(kind) / 2;
            var tower = new Directive(Maneuver.PlaceTower, worker, door.X, edge);
            string Placement(DuelView v) => RidgeSiting.Probe(v, worker, Hull.Tower, door.X, edge);
            Contact Producer(DuelView v) => v.Units.Single(c => c.Id == host);
            bool Buy(int id) => d.Apply(seat, new Directive(Maneuver.Train, id, (int)kind));
            string Context() => $"{kind} bank {seat} tick {d.Tick}";
            Require(RidgeFabrication.Product(site.Kind) == kind && d.OpenProjectStand(kind, door.X, door.Y) &&
                Placement(ShelterPacket(d, seat)) == "", $"{Context()} invalid fabrication lot");

            Order(d, seat, Maneuver.Rally, host, door.X, door.Y);
            var clear = d.OccupyConvoyDoors(host, kind);
            var empty = d.View(seat);
            Require(RidgeDesigns.Eligible(empty, Producer(empty), kind) != "" &&
                !Buy(host) && Actor(d, seat, host).Bay == 0 && Actor(d, seat, host).Queued == 0 &&
                d.View(seat).Stock == empty.Stock && d.View(seat).Rare == empty.Rare,
                $"{Context()} debited a project without an open bay");
            clear();

            Job Pay()
            {
                var before = d.View(seat);
                Order(d, seat, Maneuver.Train, host, (int)kind);
                var paid = ShelterPacket(d, seat);
                var producer = Producer(paid);
                var job = producer.Jobs.Single();
                Require(producer.Bay == bay && RidgeFabrication.Location(producer) == door &&
                    producer.Fabricated == 0 && job.Kind == kind && job.Duration == cfg.Duration(kind) &&
                    job.Alloy == cfg.Price(kind) && job.Rare == cfg.RareCost(kind) &&
                    before.Stock - paid.Stock == job.Alloy && before.Rare - paid.Rare == job.Rare,
                    $"{Context()} wrong door, stage or quote on payment");
                return job;
            }

            var hidden = SeatPacket(d.View(rival));
            var original = Pay();
            void RejectPacket(byte slot, byte stage, bool offBoard = false)
            {
                var view = d.View(seat);
                Producer(view).Bay = slot;
                Producer(view).Fabricated = stage;
                if (offBoard) Producer(view).Y = view.Layout.Top + site.HalfY;
                try { SeatPacket(view); } catch (InvalidDataException) { return; }
                throw new InvalidOperationException($"{Context()} accepted bay {slot} with stage {stage}");
            }
            RejectPacket(0, 0);
            RejectPacket(RidgeSite.ExitCount + 1, 0);
            RejectPacket(bay, 1);
            RejectPacket(bay, RidgeFabrication.Complete + 1);
            RejectPacket(bay, 0, offBoard: true);
            var cancel = new Directive(Maneuver.CancelJob, host, original.Id);
            Require(!d.View(rival).Units.Any(c => c.Id == host) && hidden.SequenceEqual(SeatPacket(d.View(rival))),
                $"{Context()} hidden order changed the rival packet");
            Require(!Buy(host) && !Buy(support.Id) && !d.Apply(rival, cancel) &&
                Placement(ShelterPacket(d, seat)) == "Reserved assembly bay." && !d.Apply(seat, tower),
                $"{Context()} accepted a duplicate, rival cancellation or conflicting foundation");
            Advance(d, 10);
            Require(d.Apply(seat, cancel) && !d.Apply(seat, cancel), $"{Context()} cancellation replay");
            var refunded = ShelterPacket(d, seat);
            Require(Producer(refunded).Bay == 0 && Producer(refunded).Fabricated == 0 &&
                Producer(refunded).Queued == 0 && refunded.Cancelled.Equals(original) &&
                refunded.Stock == empty.Stock && refunded.Rare == empty.Rare && Placement(refunded) == "",
                $"{Context()} cancellation lost money or left a reservation");

            // Reverse the claim order. A pending, paid foundation wins the
            // original site even before the worker gets there.
            Order(d, seat, Maneuver.PlaceTower, worker, door.X, edge);
            Order(d, seat, Maneuver.Train, host, (int)kind);
            var diverted = Producer(ShelterPacket(d, seat));
            var detour = RidgeFabrication.Location(diverted);
            Require(!RidgeConvoy.Blocks(new RidgeSite(0, seat, Hull.Tower, door.X, edge),
                kind, detour.X, detour.Y), $"{Context()} bay displaced a pending building");
            Order(d, seat, Maneuver.CancelJob, host, diverted.Jobs.Single().Id);
            Order(d, seat, Maneuver.Stop, worker);

            // An unobserved rival inside the launch envelope cannot be used
            // to probe fog at purchase. Destroy this producer with a paid job.
            int unseen = d.StageLandmarkActor(rival, Hull.Worker, door.X, edge);
            Require(!d.View(seat).Units.Any(c => c.Id == unseen), $"{Context()} obstruction already visible");
            var lost = Pay();
            Require(lost.Id != original.Id && !d.Apply(seat, cancel), $"{Context()} stale cancellation succeeded");
            var cancelLost = new Directive(Maneuver.CancelJob, host, lost.Id);
            d.DamagePost(host, 0);
            d.DamagePost(unseen, 0);
            d.Step();
            var after = ShelterPacket(d, seat);
            Require(!after.Units.Any(c => c.Id == host || c.Kind == kind) && !d.Apply(seat, cancelLost) &&
                after.Stock == refunded.Stock - lost.Alloy && after.Rare == refunded.Rare - lost.Rare &&
                Placement(after) == "", $"{Context()} producer loss refunded or retained a paid bay");

            host = d.StageLandmarkActor(seat, site.Kind, site.X, site.Y);
            Order(d, seat, Maneuver.Rally, host, door.X, door.Y);
            var active = Pay();
            Order(d, seat, Maneuver.Rally, host, alternate.X, alternate.Y);
            int budget = 4 * active.Duration + active.DeployTicks + 1;
            Until(d, budget, () => Actor(d, seat, host).QueueTicks < active.Duration * 3 / 4,
                $"{Context()} first quarter stalled");
            var paused = Producer(ShelterPacket(d, seat));
            d.DamagePost(support.Id, 0);
            Advance(d, active.Duration + active.DeployTicks);
            var held = Producer(ShelterPacket(d, seat));
            Require(paused.Fabricated == 1 && held.Fabricated == 1 && held.QueueTicks == paused.QueueTicks &&
                held.Jobs.Single().Equals(active) && held.Bay == bay && !d.Apply(seat, tower),
                $"{Context()} lost support advanced the clock or released the claim");
            d.StageLandmarkActor(seat, site.Kind, support.X, support.Y);

            var south = site.Exit(3);
            int rear = d.StageLandmarkActor(rival, Hull.Worker, south.X, south.Y);
            var bayLot=RidgeFabrication.Lot(held);
            Require(RidgeFabrication.Reserved(new RuleQuery(d,seat),bayLot) &&
                !RidgeFabrication.Reserved(new RuleQuery(d,rival),bayLot),
                $"{Context()} reservation must be private to the visible assembly");
            var partial = Producer(ShelterPacket(d, rival));
            Require(!d.SurveyedNorth(rival, door.X, door.Y) && partial.Bay == 0 && partial.Fabricated == 0,
                $"{Context()} seeing only the producer disclosed the hidden bay");
            Order(d, rival, Maneuver.PlaceTower, rear, door.X, edge);
            Order(d, rival, Maneuver.Stop, rear);
            d.DamagePost(rear, 0);
            d.Step();
            int Scout() => d.StageLandmarkActor(rival, Hull.Worker, door.X, door.Y + (site.Y - door.Y) / 4);
            int blocker = Scout();
            Require(d.SurveyedNorth(rival, door.X, door.Y) && d.OpenProjectStand(kind, alternate.X, alternate.Y) &&
                !d.Apply(rival, new Directive(Maneuver.PlaceTower, blocker, door.X, edge)),
                $"{Context()} missing exposed claim or alternative door");
            for (int stage = 1; stage <= RidgeFabrication.Complete; stage++)
            {
                Until(d, budget, () => Actor(d, seat, host).QueueTicks <=
                    active.Duration * (RidgeFabrication.Complete - stage) / RidgeFabrication.Complete,
                    $"{Context()} stalled waiting for stage {stage}");
                var own = Producer(ShelterPacket(d, seat));
                var seen = Producer(ShelterPacket(d, rival));
                Require(own.Bay == bay && own.Fabricated == stage && own.Jobs.Single().Equals(active) &&
                    seen.Bay == own.Bay && seen.Fabricated == stage && RidgeFabrication.Location(seen) == door &&
                    seen.Jobs.Length == 0 && seen.Queued == 0 && seen.Next == default &&
                    seen.QueueTotal == 0 && seen.QueueTicks == 0 && seen.DeployTicks == 0 &&
                    seen.PaidAlloy == 0 && seen.PaidRare == 0 && !seen.HasRally,
                    $"{Context()} incorrect stage {stage} or private order exposed");
                if (stage != 2) continue;

                // Lose the forward observer while a second crew still sees the
                // producer. The previous stage and the reserved door must vanish.
                rear = d.StageLandmarkActor(rival, Hull.Worker, south.X, south.Y);
                d.DamagePost(blocker, 0);
                d.Step();
                var obscured = Producer(ShelterPacket(d, rival));
                Require(obscured.Bay == 0 && obscured.Fabricated == 0 && obscured.Jobs.Length == 0 &&
                    !d.SurveyedNorth(rival, door.X, door.Y) && Producer(d.View(seat)).Bay == bay,
                    $"{Context()} last known assembly persisted after loss of sight");
                d.DamagePost(rear, 0);
                d.Step();
                Require(!ShelterPacket(d, rival).Units.Any(c => c.Id == host),
                    $"{Context()} last observer lost but producer still reported");
                blocker = Scout();
                var again = Producer(ShelterPacket(d, rival));
                Require(again.Bay == bay && again.Fabricated == stage && again.Jobs.Length == 0,
                    $"{Context()} failed to reacquire the current stage");
            }
            Advance(d, active.DeployTicks + Duel.Rate);
            var blocked = ShelterPacket(d, seat);
            var ready = Producer(blocked);
            Require(ready.State == Work.Blocked && ready.Jobs.Single().Equals(active) &&
                ready.Bay == bay && ready.Fabricated == RidgeFabrication.Complete &&
                !blocked.Units.Any(c => c.Kind == kind), $"{Context()} bypassed the occupied paid door");
            March(d, rival, blocker, south);
            Until(d, 60 * Duel.Rate, () => Actor(d, seat, host).Queued == 0, $"{Context()} held after clearance");
            var released = ShelterPacket(d, seat);
            var child = released.Units.Single(c => c.Seat == seat && c.Kind == kind);
            Require(At(child, door) && Producer(released).Bay == 0 && Producer(released).Fabricated == 0 &&
                !d.Apply(seat, new Directive(Maneuver.CancelJob, host, active.Id)) && !Buy(host),
                $"{Context()} wrong emergence, residual claim or duplicate project");
            Advance(d, Duel.Rate);
            var final = d.View(seat);
            Require(final.Units.Count(c => c.Seat == seat && c.Kind == kind) == 1 &&
                final.Stock == after.Stock - active.Alloy && final.Rare == after.Rare - active.Rare,
                $"{Context()} deployment duplicated the unit or changed the paid balance");
        }

        internal static void FabricationChecks()
        {
            var board = ConvoyBoard(68231);
            foreach (int seat in new[] { 0, 1 })
            foreach (var kind in new[] { Hull.Procession, Hull.Mover })
                FabricationBank(board, seat, kind);
            Console.WriteLine("PASS both banks, paid landmark bays, fog, support loss, cancellation and obstructed release");
        }
    }
}
