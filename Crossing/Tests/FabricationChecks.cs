#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Find the unique paid, donor-free ticket in the production snapshot.
        // A moved actor field must not turn this into an unrelated bad-byte test.
        private static void CheckAssemblyTicket(Duel game, Job job)
        {
            var state = game.SaveState();
            using var data = new MemoryStream();
            using var writer = new BinaryWriter(data);
            writer.Write(job.Id);
            writer.Write((int)job.Kind);
            writer.Write(job.Duration);
            writer.Write(job.Alloy);
            writer.Write(job.Rare);
            writer.Write(job.DeployTicks);
            writer.Write(false);
            writer.Write(RidgeFabrication.Assembly);
            var ticket = data.ToArray();
            int start = state.AsSpan().IndexOf(ticket);
            Require(start >= 0 && start == state.AsSpan().LastIndexOf(ticket) &&
                Duel.RestoreState(state, game.Scale).SaveState().SequenceEqual(state),
                "Paid assembly did not survive a checkpoint");
            foreach (var flag in new byte[] { 0, 2 })
            {
                var changed = (byte[])state.Clone();
                changed[start + ticket.Length - 1] = flag;
                try { Duel.RestoreState(changed, game.Scale); }
                catch (InvalidDataException error) when (error.Message == "Invalid training ticket.") { continue; }
                throw new InvalidOperationException($"Accepted {job.Kind} assembly flag {flag}");
            }
        }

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
                cfg, false, board, freePlacement: true);
            Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Fabrication readiness");
            Order(d, seat, Maneuver.Found, 0, (int)WorksAction.Commission);
            Advance(d, cfg.WorksSeat + 2);
            int host = d.StageConvoy(seat, kind);
            d.Step();
            // Use one real ordered receiver per seat, including the malformed
            // controls. Only the verified survey persists between reports.
            var reports = SightReaders(d);
            DuelView Report(int owner)
            {
                reports[owner].ReadSnapshot(d.View(owner), out var decoded);
                return decoded;
            }
            int worker = Own(d, seat, Hull.Worker).Id;
            var site = new RidgeSite(Actor(d, seat, host));
            var support = d.View(seat).Units.Single(c => c.Seat == seat && c.Kind == site.Kind && c.Id != host);
            // The tower overlaps the paid body on otherwise open ground.
            const int north = 2;
            var door = RidgeConvoy.Door(site, kind, north);
            var alternate = RidgeConvoy.Door(site, kind, 0);
            int edge = door.Y - d.Scale.Radius(kind) / 2;
            var tower = new Directive(Maneuver.PlaceTower, worker, door.X, edge);
            string Placement(DuelView v) => RidgeSiting.Probe(v, worker, Hull.Tower, door.X, edge);
            Contact Producer(DuelView v) => v.Units.Single(c => c.Id == host);
            bool Buy(int id) => d.Apply(seat, new Directive(Maneuver.Train, id, (int)kind));
            string Context() => $"{kind} bank {seat} tick {d.Tick}";
            Require(RidgeFabrication.Product(site.Kind) == kind && d.OpenProjectStand(kind, door.X, door.Y) &&
                Placement(Report(seat)) == "", $"{Context()} invalid fabrication lot");

            string predicate=$"FabricationBank/seat-{seat}/{kind}";
            using var gameplay=Scenario.TimedGameplay(d,predicate);
            Order(d, seat, Maneuver.Rally, host, door.X, door.Y);
            var empty = d.View(seat);
            var invalid = new Directive(Maneuver.Train, host, (int)kind, 0, site.Heading,
                OrderFlags.Direct | OrderFlags.Exact, site.X, site.Y);
            Require(RidgeDesigns.Eligible(empty, Producer(empty), kind, invalid) != "" &&
                !d.Apply(seat, invalid) && Actor(d, seat, host).Bay == 0 && Actor(d, seat, host).Queued == 0 &&
                d.View(seat).Stock == empty.Stock && d.View(seat).Rare == empty.Rare,
                $"{Context()} debited a project over its producer");

            // Traffic delays actual fabrication without vetoing payment.
            var clear = d.OccupyConvoyDoors(host, kind);
            var exact = new Directive(Maneuver.Train, host, (int)kind, 0, site.Heading,
                OrderFlags.Direct | OrderFlags.Exact, door.X, door.Y);
            var busy = d.View(seat);
            Require(RidgeDesigns.Eligible(busy, Producer(busy), kind, exact) == "" &&
                d.Apply(seat, exact), $"{Context()} transient traffic vetoed payment");
            var ticket = Actor(d, seat, host).Jobs.Single();
            Until(d, Duel.Rate, () => Actor(d, seat, host).State == Work.Blocked,
                $"{Context()} occupied assembly advanced");
            var jam = Producer(Report(seat));
            Require(jam.QueueTicks == ticket.Duration && jam.Fabricated == 0 &&
                RidgeFabrication.Location(jam) == door && !RidgeFabrication.Started(jam) &&
                d.View(seat).Stock == empty.Stock - ticket.Alloy && d.View(seat).Rare == empty.Rare - ticket.Rare &&
                d.Apply(seat, new Directive(Maneuver.CancelJob, host, ticket.Id)),
                $"{Context()} occupied job lost payment, moved or started");
            clear();

            Job Pay()
            {
                var before = d.View(seat);
                Order(d, seat, Maneuver.Train, host, (int)kind);
                var paid = Report(seat);
                var producer = Producer(paid);
                var job = producer.Jobs.Single();
                Require(producer.Bay == RidgeFabrication.Assembly && RidgeFabrication.Location(producer) == door &&
                    producer.PlannedHeading == site.Heading &&
                    producer.Fabricated == 0 && job.Kind == kind && job.Duration == cfg.Duration(kind) &&
                    job.Alloy == cfg.Price(kind) && job.Rare == cfg.RareCost(kind) &&
                    before.Stock - paid.Stock == job.Alloy && before.Rare - paid.Rare == job.Rare,
                    $"{Context()} wrong door, stage or quote on payment");
                return job;
            }

            var hidden = reports[rival].ReadSnapshot(d.View(rival));
            var original = Pay();
            CheckAssemblyTicket(d, original);
            void RejectPacket(byte slot, byte stage, bool offBoard = false)
            {
                var view = d.View(seat);
                Producer(view).Bay = slot;
                Producer(view).Fabricated = stage;
                if (offBoard) Producer(view).PlannedY = view.Layout.Top;
                try { reports[seat].ReadSnapshot(view); } catch (InvalidDataException) { return; }
                throw new InvalidOperationException($"{Context()} accepted bay {slot} with stage {stage}");
            }
            RejectPacket(0, 0);
            RejectPacket(2, 0);
            RejectPacket(byte.MaxValue, 0);
            const byte bay = RidgeFabrication.Assembly;
            RejectPacket(bay, 1);
            RejectPacket(bay, RidgeFabrication.Complete + 1);
            RejectPacket(bay, 0, offBoard: true);
            var cancel = new Directive(Maneuver.CancelJob, host, original.Id);
            Require(!d.View(rival).Units.Any(c => c.Id == host) && hidden.SequenceEqual(reports[rival].ReadSnapshot(d.View(rival))),
                $"{Context()} hidden order changed the rival packet");
            Require(!Buy(host) && !Buy(support.Id) && !d.Apply(rival, cancel) &&
                Placement(Report(seat)) == "",
                $"{Context()} accepted a duplicate, rival cancellation or reserved unstarted work");
            Advance(d, 10);
            Require(Placement(Report(seat)) == "Reserved assembly bay." && !d.Apply(seat, tower),
                $"{Context()} accepted a conflicting foundation");
            Require(d.Apply(seat, cancel) && !d.Apply(seat, cancel), $"{Context()} cancellation replay");
            var refunded = Report(seat);
            Require(Producer(refunded).Bay == 0 && Producer(refunded).Fabricated == 0 &&
                Producer(refunded).Queued == 0 && refunded.Cancelled.Equals(original) &&
                refunded.Stock == empty.Stock && refunded.Rare == empty.Rare && Placement(refunded) == "",
                $"{Context()} cancellation lost money or left a reservation");

            // A paid approach is private until the crew reaches the ground.
            // The same claim redirects our automatic choice, never a rival's.
            int otherWorker = Own(d, rival, Hull.Worker).Id;
            var beforePlan = reports[seat].ReadSnapshot(d.View(seat));
            Order(d, rival, Maneuver.PlaceTower, otherWorker, door.X, edge);
            var foreign = Actor(d, rival, otherWorker);
            Require(foreign.Placement && foreign.FoundationId == 0 &&
                beforePlan.SequenceEqual(reports[seat].ReadSnapshot(d.View(seat))), $"{Context()} leaked a private proposal");
            var same = Pay();
            Order(d, seat, Maneuver.CancelJob, host, same.Id);
            Order(d, rival, Maneuver.Stop, otherWorker);

            Order(d, seat, Maneuver.PlaceTower, worker, door.X, edge);
            var pending = Actor(d, seat, worker);
            var planned = RidgeSiting.Site(board, 0, seat, pending.PlannedKind,
                pending.PlannedX, pending.PlannedY, pending.PlannedHeading);
            Require(pending.Placement && pending.FoundationId == 0 &&
                planned.Overlaps(new RidgeSite(host, seat, kind, door.X, door.Y, site.Heading, d.Scale)),
                $"{Context()} missing overlapping approach");
            Order(d, seat, Maneuver.Train, host, (int)kind);
            var rerouted = Producer(Report(seat));
            Require(!planned.Overlaps(RidgeFabrication.Lot(rerouted)) && Actor(d, seat, worker).Placement,
                $"{Context()} bay displaced a paid approach");
            Order(d, seat, Maneuver.CancelJob, host, rerouted.Jobs.Single().Id);
            Order(d, seat, Maneuver.Stop, worker);

            // Once seated, the unfinished tower is a physical obstruction.
            var towerLot = RidgeSiting.Site(board, 0, seat, Hull.Tower, door.X, edge);
            var point = RidgeSiting.WorkFaces(d.View(seat).Layout, towerLot)
                .First(p => d.OpenProjectStand(Hull.Worker, p.X, p.Y));
            int builder = d.StageLandmarkActor(seat, Hull.Worker, point.X, point.Y);
            Order(d, seat, Maneuver.PlaceTower, builder, door.X, edge);
            Until(d, cfg.Duration(Hull.Tower), () => Actor(d, seat, builder).FoundationId > 0,
                $"{Context()} no tower foundation");
            int foundation = Actor(d, seat, builder).FoundationId;
            Order(d, seat, Maneuver.Train, host, (int)kind);
            var diverted = Producer(Report(seat));
            Require(Actor(d, seat, foundation).BuildTicks > 0 && RidgeFabrication.Location(diverted) != door &&
                !towerLot.Overlaps(RidgeFabrication.Lot(diverted)), $"{Context()} bay displaced a pending building");
            Order(d, seat, Maneuver.CancelJob, host, diverted.Jobs.Single().Id);
            Order(d, seat, Maneuver.Stop, builder);
            d.DamagePost(builder, 0);
            d.DamagePost(foundation, 0);
            d.Step();

            // An unobserved rival inside the launch envelope cannot be used
            // to probe fog at purchase. Destroy this producer with a paid job.
            var prior = d.View(seat);
            int unseen = d.StageLandmarkActor(rival, Hull.Worker, door.X, edge);
            Require(!d.View(seat).Units.Any(c => c.Id == unseen), $"{Context()} obstruction already visible");
            var lost = Pay();
            Require(lost.Id != original.Id && !d.Apply(seat, cancel), $"{Context()} stale cancellation succeeded");
            var cancelLost = new Directive(Maneuver.CancelJob, host, lost.Id);
            d.DamagePost(host, 0);
            d.DamagePost(unseen, 0);
            d.Step();
            var after = Report(seat);
            Require(!after.Units.Any(c => c.Id == host || c.Kind == kind) && !d.Apply(seat, cancelLost) &&
                after.Stock == prior.Stock - lost.Alloy && after.Rare == prior.Rare - lost.Rare &&
                Placement(after) == "", $"{Context()} producer loss refunded or retained a paid bay");

            host = d.StageLandmarkActor(seat, site.Kind, site.X, site.Y);
            Order(d, seat, Maneuver.Rally, host, door.X, door.Y);
            var active = Pay();
            Order(d, seat, Maneuver.Rally, host, alternate.X, alternate.Y);
            int budget = 4 * active.Duration + active.DeployTicks + 1;
            Until(d, budget, () => Actor(d, seat, host).QueueTicks < active.Duration * 3 / 4,
                $"{Context()} first quarter stalled");
            var paused = Producer(Report(seat));
            d.DamagePost(support.Id, 0);
            Advance(d, active.Duration + active.DeployTicks);
            var held = Producer(Report(seat));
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
            var partial = Producer(Report(rival));
            Require(!d.SurveyedNorth(rival, door.X, door.Y) && partial.Bay == 0 && partial.Fabricated == 0,
                $"{Context()} seeing only the producer disclosed the hidden bay");
            Order(d, rival, Maneuver.PlaceTower, rear, door.X, edge);
            Order(d, rival, Maneuver.Stop, rear);
            d.DamagePost(rear, 0);
            d.Step();
            // Observe from beside the working body. Enter it only when the
            // paid deployment countdown starts, so fabrication can advance.
            var flank = RidgeConvoy.Door(bayLot, Hull.Worker, 0);
            int Scout() => d.StageLandmarkActor(rival, Hull.Worker, flank.X, flank.Y);
            int eye = Scout();
            Require(d.SurveyedNorth(rival, door.X, door.Y) && d.OpenProjectStand(kind, alternate.X, alternate.Y) &&
                !d.Apply(rival, new Directive(Maneuver.PlaceTower, eye, door.X, edge)),
                $"{Context()} missing exposed claim or alternative door");
            for (int stage = 1; stage <= RidgeFabrication.Complete; stage++)
            {
                Until(d, budget, () => Actor(d, seat, host).QueueTicks <=
                    active.Duration * (RidgeFabrication.Complete - stage) / RidgeFabrication.Complete,
                    $"{Context()} stalled waiting for stage {stage}");
                var own = Producer(Report(seat));
                var seen = Producer(Report(rival));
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
                d.DamagePost(eye, 0);
                d.Step();
                var obscured = Producer(Report(rival));
                Require(obscured.Bay == 0 && obscured.Fabricated == 0 && obscured.Jobs.Length == 0 &&
                    !d.SurveyedNorth(rival, door.X, door.Y) && Producer(d.View(seat)).Bay == bay,
                    $"{Context()} last known assembly persisted after loss of sight");
                d.DamagePost(rear, 0);
                d.Step();
                Require(!Report(rival).Units.Any(c => c.Id == host),
                    $"{Context()} last observer lost but producer still reported");
                eye = Scout();
                var again = Producer(Report(rival));
                Require(again.Bay == bay && again.Fabricated == stage && again.Jobs.Length == 0,
                    $"{Context()} failed to reacquire the current stage");
            }
            d.DamagePost(eye, 0);
            d.Step();
            int blocker = d.StageLandmarkActor(rival, Hull.Worker, door.X, door.Y);
            Advance(d, active.DeployTicks + Duel.Rate);
            var blocked = Report(seat);
            var ready = Producer(blocked);
            Require(ready.State == Work.Blocked && ready.Jobs.Single().Equals(active) &&
                ready.Bay == bay && ready.Fabricated == RidgeFabrication.Complete &&
                !blocked.Units.Any(c => c.Kind == kind), $"{Context()} bypassed the occupied paid door");
            March(d, rival, blocker, flank);
            Until(d, 60 * Duel.Rate, () => Actor(d, seat, host).Queued == 0, $"{Context()} held after clearance");
            var released = Report(seat);
            var child = released.Units.Single(c => c.Seat == seat && c.Kind == kind);
            Require(At(child, door) && Producer(released).Bay == 0 && Producer(released).Fabricated == 0 &&
                !d.Apply(seat, new Directive(Maneuver.CancelJob, host, active.Id)) && !Buy(host),
                $"{Context()} wrong emergence, residual claim or duplicate project");
            Advance(d, Duel.Rate);
            var final = d.View(seat);
            Require(final.Units.Count(c => c.Seat == seat && c.Kind == kind) == 1 &&
                final.Stock == after.Stock - active.Alloy && final.Rare == after.Rare - active.Rare,
                $"{Context()} deployment duplicated the unit or changed the paid balance");
            Scenario.ObserveOutcome(predicate,new { Seat=seat, Kind=kind.ToString(), Producer=host, Child=child.Id, d.Tick },
                "RIDGE_ROLES.DuelChecks.FabricationChecks");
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
