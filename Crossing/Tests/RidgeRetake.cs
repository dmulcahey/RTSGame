#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // A wounded hostile and two empty workers stand on the main deck.
        // An instant Heavy hit creates the hull on the volley tick.
        // No fixture awards a recovery.
        private static (int HullId, int Worker, int Rival) RetakeSite(Duel d, int seat, Hull kind)
        {
            int sign = seat == 0 ? -1 : 1;
            // Both crews begin just outside the neutral chassis, with
            // sufficient space for the live hull before and after release.
            var map=d.View(seat).Layout;
            int stand=Math.Max(map.WreckRadius+map.Scale.Service(Hull.Worker)-1,
                map.Scale.Gap(Hull.Worker,kind)+1);
            int worker = d.SpanFixture(seat, Hull.Worker, 0, sign * stand);
            int rival = d.SpanFixture(1 - seat, Hull.Worker, 0, -sign * stand);
            int gun = d.SpanFixture(seat, Hull.Heavy, 0, sign * 5000);
            int id = d.SpanFixture(1 - seat, kind, 0, 0);
            d.DamagePost(id, 1);
            Order(d, seat, Maneuver.Attack, gun, id);
            d.Step();
            Require(d.View(seat).Events.Any(e => e.Lethal && e.Target == id) &&
                d.View(1 - seat).HonourRoll.Any(c => c.Lineage == id && c.Members == 0),
                "Expected a real casualty before retaking equipment");
            return (id, worker, rival);
        }

        internal static void RetakeChecks()
        {
            var settings = Preset((GridField("captureTicks"), 3), (GridField("salvageTicks"), 3),
                (GridField("salvagePercent"), 50), (GridField("capturePercent"), 50),
                (GridField("recommissionPercent"), 35));
            foreach (int seat in new[] { 0, 1 })
            {
                var d = Match(settings);
                int other = 1 - seat;
                var (id, worker, rival) = RetakeSite(d, seat, Hull.Patrol);
                var packet=ShelterPacket(d,seat);
                var site=packet.Wrecks.Single();
                var field=packet.Layout;
                int h=field.Scale.Wall(Hull.Worker), edge=field.WreckRadius+h, x=site.X, y=site.Y;
                Require(field.HasWrecks && !field.WreckClear(x-edge,y,x+edge,y,h,h) &&
                    !field.WreckClear(x+edge,y,x-edge,y,h,h) && !field.WreckClear(x+edge,y,x+edge,y,h,h) &&
                    field.WreckClear(x+edge+1,y,x+edge+1,y,h,h) && field.FireLine(x-edge,y,x+edge,y),
                    "A low chassis blocks travel at contact but not ground fire across the level deck");
                byte[] state=d.SaveState();
                var back=Duel.RestoreState(state);
                Require(state.SequenceEqual(back.SaveState()) && ShelterPacket(back,seat).Layout.HasWrecks &&
                    !back.View(other).Layout.WreckClear(x+edge,y,x-edge,y,h,h),
                    "Reopening the wreck changed the terrain or lost its geometry");
                var request = new Directive(Maneuver.Recover, worker, id, 1);
                Require(site.Id == id && site.Kind == Hull.Patrol && site.Reusable && site.Amount == 35 &&
                    ShelterPacket(d, other).Wrecks.Single().Equals(site) && !d.Apply(other, request) &&
                    !d.Apply(seat, new Directive(Maneuver.Recover, worker, id, 2)), "Hull identity or authorization");
                byte[] before = SeatPacket(d.View(other));
                Require(d.Apply(seat, request) && before.SequenceEqual(SeatPacket(d.View(other))),
                    "Rival seat learned of an unexecuted claim");
                d.Step();
                var contact = ShelterPacket(d, seat).Units.Single(u => u.Id == worker);
                Require(contact.Capturing && contact.WreckId == id && contact.WorkTicks == 2 &&
                    !Actor(d, other, worker).Capturing && Actor(d, other, worker).WreckId == 0,
                    "Claim state missing or leaked");
                Order(d, seat, Maneuver.Stop, worker);
                Require(d.View(seat).Stock == settings.StartAlloy && d.View(seat).Wrecks.Single().Equals(site) &&
                    !Actor(d, seat, worker).Capturing, "Interruption charged or consumed the hull");

                // Reverse command arrival. Both crews finish together. The
                // first simulated worker wins, independently of player seat.
                Order(d, other, Maneuver.Recover, rival, id, 1);
                Require(d.Apply(seat, request), "A rival order privately locked the hull");
                Advance(d, 2);
                Require(d.Apply(seat, request) && d.View(seat).Stock == settings.StartAlloy &&
                    Actor(d, seat, worker).WorkTicks == 1, "Replay changed progress or charged early");
                d.Step();
                var winner = ShelterPacket(d, seat);
                var loser = ShelterPacket(d, other);
                var built = winner.Units.Single(c => c.X == site.X && c.Y == site.Y);
                Require(built.Id != id && built.Seat == seat && built.Kind == Hull.Patrol && built.Health == 42 &&
                    built.Crew.Lineage == built.Id && built.Crew.Members == 2 && built.Crew.Credits == 0 &&
                    built.Crew.Honours == 0 && built.Veteran == 0 && built.AttackId == -1 &&
                    loser.Units.Single(u => u.Id == built.Id).Crew.Lineage == 0 &&
                    winner.Stock == settings.StartAlloy - 35 && loser.Stock == settings.StartAlloy &&
                    !winner.Layout.HasWrecks && !loser.Layout.HasWrecks &&
                    winner.Wrecks.Length + loser.Wrecks.Length == 0 && Actor(d, other, rival).State == Work.Idle &&
                    !d.Apply(seat, request), "Contested recovery duplicated a hull, crew, payment or order");
                int counter = d.SpanFixture(other, Hull.Heavy, 0, seat == 0 ? 5000 : -5000);
                d.DamagePost(built.Id, 1);
                Order(d, other, Maneuver.Attack, counter, built.Id);
                d.Step();
                var again = d.View(other).Wrecks.Single();
                Require(again.Id == built.Id && again.Amount == 17 && d.View(other).Salvaged == 0,
                    "Second destruction paid the original chassis value");
            }

            StripRace(settings);
            RetakeLimits();
            RecoverySelection();
            RetakePressure();
            Console.WriteLine("PASS both banks: neutral wreck, private competing claims, interrupted assembly, new crew, paid salvage basis, strip exclusion, deployment, heavy checks, bounded pool and deck loss");
        }

        private static void StripRace(RidgeConfig config)
        {
            var d = Match(config);
            var (id, strip, assemble) = RetakeSite(d, 0, Hull.Patrol);
            Order(d, 1, Maneuver.Recover, assemble, id, 1);
            Order(d, 0, Maneuver.Recover, strip, id);
            Advance(d, 3);
            var left = ShelterPacket(d, 1).Wrecks.Single();
            Require(!d.View(0).Layout.HasWrecks && !ShelterPacket(d,1).Layout.HasWrecks &&
                !left.Reusable && left.Amount == 27 && Actor(d, 0, strip).Scrap == 8 &&
                d.View(0).Stock == config.StartAlloy && d.View(1).Stock == config.StartAlloy &&
                Actor(d, 1, assemble).State == Work.Idle &&
                !d.Apply(1, new Directive(Maneuver.Recover, assemble, id, 1)) &&
                !d.Apply(0, new Directive(Maneuver.Recover, strip, id, 1)),
                "Stripped material also produced a vehicle or paid without unloading");
        }

        private static void RetakeLimits()
        {
            // Read only the same worker, wreck and occupied places available
            // to the owner's Services panel, including jobs paid this tick.
            static Standby Preview(Duel match, int seat, int actor)
            {
                var v = ShelterPacket(match, seat);
                return RidgeRecruitment.From(v).CheckCapture(v.Units.Single(c => c.Id == actor), v.Wrecks.Single());
            }
            var d = Match(Preset((GridField("captureTicks"), 3), (GridField("capacity"), 12)));
            var (id, worker, _) = RetakeSite(d, 0, Hull.Patrol);
            var empty = ShelterPacket(d, 0).Wrecks.Single();
            Require(empty.Reusable && empty.Amount == 0 &&
                !d.Apply(0, new Directive(Maneuver.Recover, worker, id)), "Zero scrap became cargo");
            var claim = new Directive(Maneuver.Recover, worker, id, 1);
            int blocker = d.SpanFixture(1, Hull.Scout, 0, 0);
            Require(Preview(d, 0, worker) == Standby.Ready && d.Apply(0, claim),
                "Order validation probed actual deployment occupancy");
            Advance(d, 3);
            Require(Actor(d, 0, worker).Standby == Standby.NoLane && d.View(0).Wrecks.Single().Equals(empty) &&
                d.View(0).Stock == d.Config.StartAlloy, "Blocked chassis spawned, charged or vanished");
            d.StrikeSite(blocker);
            d.Step();
            Require(d.Apply(0, claim), "Clear site could not be retried");
            d.Step();
            Order(d, 0, Maneuver.Train, Own(d, 0, Hull.Base).Id, (int)Hull.Worker);
            Require(Preview(d, 0, worker) == Standby.Capacity, "Preview ignored a paid final place");
            Advance(d, 2);
            Require(Actor(d, 0, worker).Standby == Standby.Capacity && !d.Apply(0, claim) &&
                d.View(0).Stock == d.Config.StartAlloy - d.Config.Price(Hull.Worker) &&
                d.View(0).Wrecks.Single().Equals(empty), "Paid queue did not reserve last place");

            d = Match(Preset((GridField("startRare"), 100)));
            var heavy = RetakeSite(d, 0, Hull.Heavy);
            d.ExtraWorks(0);
            Require(!d.Apply(0, new Directive(Maneuver.Recover, heavy.Worker, heavy.HullId, 1)),
                "Locked siege technology bypassed");
            d = Match(Preset((GridField("startRare"), 100), (GridField("progression"), 0),
                (GridField("captureTicks"), 3)), solo: true);
            heavy = RetakeSite(d, 0, Hull.Heavy);
            int shooter = Own(d, 0, Hull.Heavy).Id;
            var refit = new Directive(Maneuver.Recover, heavy.Worker, heavy.HullId, 1);
            Require(Preview(d, 0, heavy.Worker) == Standby.Research && !d.Apply(0, refit),
                "Heavy assembled with no qualified works");
            d.ExtraWorks(0);
            Require(Preview(d, 0, heavy.Worker) == Standby.Ready && d.Apply(0, refit),
                "Eligible heavy recovery rejected");
            d.Step();
            Adjust(d, GridField("capturePercent"), 100);
            Advance(d, 2);
            var recovered = d.View(0).Units.Single(u => u.Seat == 0 && u.Kind == Hull.Heavy && u.Id != shooter);
            Require(recovered.Health == 63 && recovered.Rounds == 0 && d.View(0).Rare == 85 &&
                d.View(0).Stock == d.Config.StartAlloy - 63, "Heavy ammunition, quote rounding or price drift");

            d = Match(Preset((GridField("startAlloy"), 0)));
            var unfunded = RetakeSite(d, 1, Hull.Patrol);
            Require(Preview(d, 1, unfunded.Worker) == Standby.Budget &&
                !d.Apply(1, new Directive(Maneuver.Recover, unfunded.Worker, unfunded.HullId, 1)) &&
                d.View(1).Stock == 0 && d.View(1).Wrecks.Single().Reusable, "Unfunded refit held the hull");
        }

        private static void RecoverySelection()
        {
            // A selected engineer can release its own unspent bridge payment.
            // A separate idle crew must not borrow it or interrupt it to strip.
            var cfg = Preset((GridField("startAlloy"), 180), (GridField("capacity"), 12),
                (GridField("fs.newBridge"), 150), (GridField("cu.newBridge"), 150),
                (GridField("salvagePercent"), 50), (GridField("captureTicks"), 3));
            foreach (int seat in new[] { 0, 1 })
            {
                var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, cfg);
                Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Free match readiness");
                int home = Own(d, seat, Hull.Base).Id, resident = Own(d, seat, Hull.Worker).Id;
                Order(d, seat, Maneuver.Shelter, resident, home);
                Until(d, 20 * Rate, () => d.View(seat).Residents.Length == 1, "No sheltered worker");
                int idle = Own(d, seat, Hull.Worker).Id;
                var (id, engineer, rival) = RetakeSite(d, seat, Hull.Patrol);
                // Escrow a new crossing. Repair is unavailable until the deck has been built.
                const int span = 2;
                CheckPermit(d, seat, new Directive(Maneuver.Engineer, engineer, span), false);
                CheckPermit(d, seat, new Directive(Maneuver.SiteBridge, engineer, span, d.View(seat).Layout.SpanY(span)), true);
                var selected = new HashSet<int> { idle, engineer, rival };
                RidgeWreckRecovery Panel(DuelView v) => RidgeWreckRecovery.Preview(v, v.Wrecks.Single(), selected);
                var v = ShelterPacket(d, seat);
                var choice = Panel(v);
                var rebuild = new Directive(Maneuver.Recover, engineer, id, 1);
                var unpaid = new Directive(Maneuver.Recover, idle, id, 1);
                var strip = new Directive(Maneuver.Recover, idle, id);
                Require(v.Stock == 30 && choice.Carrier == idle && choice.CanStrip && choice.Builder == engineer &&
                    RidgeWreckRecovery.Allows(v, strip) && !RidgeWreckRecovery.Allows(v, new Directive(Maneuver.Recover, rival, id)) &&
                    choice.CanRebuild && RidgeWreckRecovery.Allows(v, rebuild) && !RidgeWreckRecovery.Allows(v, unpaid) &&
                    !d.Apply(seat, unpaid), "Mixed selection borrowed escrow or overlooked a funded worker");
                selected.Remove(engineer);
                Require(Panel(v).Rebuild == Standby.Budget && !Panel(v).CanRebuild, "Unselected engineer funded a rebuild");
                selected.Add(engineer);

                Order(d, seat, Maneuver.Train, home, (int)Hull.Worker);
                v = ShelterPacket(d, seat);
                var roster = RidgeRecruitment.From(v);
                Require(roster.Mobile == 10 && roster.Housed == 1 && roster.Queued == 1 && roster.Full &&
                    Panel(v).Rebuild == Standby.Capacity && !Panel(v).CanRebuild && Panel(v).CanStrip &&
                    !RidgeWreckRecovery.Allows(v, rebuild) && !d.Apply(seat, rebuild),
                    "Sheltered or paid last place did not block rebuild alone");
                Order(d, seat, Maneuver.CancelJob, home, Actor(d, seat, home).Jobs.Single().Id);
                v = ShelterPacket(d, seat);
                Require(Panel(v).CanRebuild && RidgeWreckRecovery.Allows(v, rebuild) && d.Apply(seat, rebuild),
                    "Released slot did not restore the funded engineer");
                v = ShelterPacket(d, seat);
                Require(v.Stock == cfg.StartAlloy && Panel(v).Assigned && !Panel(v).CanStrip &&
                    !Panel(v).CanRebuild && !RidgeWreckRecovery.Allows(v, strip) && !d.Apply(seat, strip),
                    "Crew assignment or escrow refund diverged");
                Advance(d, cfg.CaptureTicks);
                v = ShelterPacket(d, seat);
                Require(v.Stock == 145 && v.Wrecks.Length == 0 && RidgeRecruitment.From(v).Occupied == 12 &&
                    !RidgeWreckRecovery.Allows(v, rebuild), "Wrong recovery payment, final roster or expired claim");
            }
            Console.WriteLine("PASS both banks: mixed recovery selection, sheltered and queued capacity, refund and rebuild");
        }

        private static void RetakePressure()
        {
            var d = Match(Preset((GridField("fog"), 0)));
            int first = 0;
            // One living attacker and casualty per tick. Reuse the same firing
            // lane and keep everyone under observation until the span breaks.
            for (int i = 0; i <= RidgeEconomy.WreckLimit; i++)
            {
                int gun = d.SpanFixture(0, Hull.Heavy, 0, -5000);
                int id = d.SpanFixture(1, Hull.Patrol, 0, 0);
                if (i == 0) first = id;
                d.DamagePost(id, 1);
                Order(d, 0, Maneuver.Attack, gun, id);
                d.Step();
                d.StrikeSite(gun);
            }
            var sites = ShelterPacket(d, 0).Wrecks;
            Require(sites.Length == RidgeEconomy.WreckLimit && sites.Any(w => w.Id == first) &&
                sites.Select(w => w.Id).Distinct().Count() == sites.Length, "Visible worksite evicted or duplicated");
            d.CutPublicSpans();
            d.Step();
            Require(d.View(0).Wrecks.Length + d.View(1).Wrecks.Length == 0, "A wreck remained on a severed deck");
        }
    }
}
