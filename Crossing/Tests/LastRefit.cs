#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Same field crew and hull. A real hostile shot removes the only
        // qualified workshop just before, or just after, commissioning.
        private static void LastRefit(int seat, bool interrupted)
        {
            var settings = Preset((GridField("progression"), 0), (GridField("captureTicks"), 3),
                (GridField("startAlloy"), RidgeConfig.Standard.Price(Hull.Depot)),
                (GridField("startRare"), 100), (GridField("capturePercent"), 50));
            int other = 1 - seat;
            // Use a surveyed, placeable workshop. A fixed permit box
            // can block the Heavy's line to the actual outer face.
            var (d,shop) = SiegePost(settings,seat,solo:false);
            var lot = Actor(d,seat,shop);
            var (id, worker, rival) = RetakeSite(d, seat, Hull.Heavy);
            // RetakeSite uses a Heavy to disable the opposing hull.
            // Account for that gun before testing the new assembly.
            int support = Own(d,seat,Hull.Heavy).Id;
            var request = new Directive(Maneuver.Recover, worker, id, 1);
            var original = ShelterPacket(d, seat).Wrecks.Single(w => w.Id == id);
            Require(d.Apply(seat, request), "Recovery order");
            Advance(d, 2);
            Require(Actor(d, seat, worker).WorkTicks == 1, "Need final service tick");
            if (!interrupted) d.Step();
            d.DamagePost(shop, 1);
            int attacker = d.StageSiege(shop);
            Order(d, other, Maneuver.Attack, attacker, shop);
            int? commissioned = null;
            if (!interrupted)
            {
                var beforeKill = ShelterPacket(d, seat);
                var finished = beforeKill.Units.Single(c => c.Seat == seat && c.Kind == Hull.Heavy && c.Id != support);
                Require(finished.Id != id && finished.Health > 0 && finished.Rounds == 0 &&
                    (finished.X, finished.Y) == (original.X, original.Y) &&
                    !beforeKill.Wrecks.Any(w => w.Id == id) &&
                    beforeKill.Units.Any(c => c.Id == shop && c.Seat == seat && c.Health == 1),
                    "Recommissioned Heavy and vulnerable workshop must both exist before the lethal volley");
                commissioned = finished.Id;
            }
            d.Step();
            var loss = ShelterPacket(d, seat);
            Require(loss.Events.Any(ev => ev.Tick == d.Tick && ev.Source == attacker &&
                    ev.Target == shop && ev.Phase == RidgeEventPhase.Instant && ev.Lethal) &&
                loss.Units.All(u => u.Id != shop) && !d.View(other).Units.Single(u => u.Id == worker).Capturing,
                "Missing workshop casualty or exposed recovery");
            if (interrupted)
            {
                var crew = Actor(d, seat, worker);
                Require(crew.Standby == Standby.Research && !crew.Capturing && crew.WreckId == 0 &&
                    loss.Stock == settings.StartAlloy && loss.Rare == settings.StartRare &&
                    loss.Wrecks.Single(w => w.Id == id).Equals(original) &&
                    loss.Units.Single(c => c.Seat == seat && c.Kind == Hull.Heavy).Id == support &&
                    !d.Apply(seat, request),
                    "Lethal workshop hit failed to interrupt final assembly cleanly");
                // Replace the eligible works only. Restart with the same
                // worker, exposed hull and balance under the same threat.
                d.StageLandmarkActor(seat,Hull.Depot,lot.X,lot.Y);
                Require(d.Apply(seat, request), "Rebuilt shop did not release claim");
                Advance(d, 2);
                Require(Actor(d, seat, worker).WorkTicks == 1 && d.View(seat).Stock == settings.StartAlloy,
                    "Interrupted progress or duplicate charge survived");
                d.Step();
            }
            var done = ShelterPacket(d, seat);
            var vehicle = done.Units.Single(c => c.Seat == seat && c.Kind == Hull.Heavy && c.Id != support);
            Require(vehicle.Id != id && (commissioned == null || vehicle.Id == commissioned) &&
                vehicle.Rounds == 0 && !done.Wrecks.Any(w => w.Id == id) &&
                done.Stock == settings.StartAlloy - (settings.Price(Hull.Heavy) + 1) / 2 &&
                done.Rare == settings.StartRare - (settings.RareCost(Hull.Heavy) + 1) / 2 &&
                !d.Apply(seat, request), "Wrong identity, ammunition, cost or duplicate assembly");
            LastRefitFire(d, vehicle, Actor(d, other, rival));
            Console.WriteLine($"PASS recovered Heavy on seat {seat}, interrupted={interrupted}, one debit, no ammunition, delayed hit");
        }

        private static void LastRefitFire(Duel d, Contact vehicle, Contact rival)
        {
            int seat = vehicle.Seat, other = rival.Seat;
            var field = d.OccupiedFixtureGround;
            var (stand, refuge) = RefitPatrolStand(d, vehicle, rival);
            Console.WriteLine($"CHECK refit seat {other} on {field.Code}: Patrol stand {stand}, worker refuge {refuge}");
            if (!At(rival, refuge))
            {
                // Withdraw the empty worker after the escrow and privacy
                // assertions. Do not relocate or remove the recovered hull.
                March(d, other, rival.Id, refuge);
                Until(d, OrderedTravelTicks(d, other, rival.Id, refuge) + Duel.Rate,
                    () => At(Actor(d, other, rival.Id), refuge), "Rival worker did not clear the firing lane");
            }
            var settled = Actor(d, seat, vehicle.Id);
            Require((settled.X, settled.Y, settled.Health, settled.Rounds) == (vehicle.X, vehicle.Y, vehicle.Health, 0),
                "Clearing the shot changed the recovered Heavy");
            int gun = TerrainStand(d, field, other, Hull.Patrol, stand.X, stand.Y);
            var view = d.View(other);
            var visible = view.ReportedContact(vehicle.Id);
            Require(visible != null && visible.Seat == seat &&
                RidgeTargeting.Shot(view, Actor(d, other, gun), visible).InReach,
                $"Rival has no legal shot at recovered Heavy #{vehicle.Id} from {stand} on {field.Code}");
            Order(d, other, Maneuver.Attack, gun, vehicle.Id);
            d.Step();
            // Guard fire lands after travel. A launch cannot damage
            // the newly assembled vehicle on the order tick.
            Require(Actor(d,seat,vehicle.Id).Health == vehicle.Health, "Immediate Guard damage");
            FinishGuard(d,1);
            var hit = GuardTrace(d.View(seat),gun,vehicle.Id);
            Require(hit.Damage>0 && Actor(d, seat, vehicle.Id).Health < vehicle.Health &&
                !d.View(seat).Events.Any(ev => ev.Source == vehicle.Id),
                "Recommissioned vehicle ignored fire or gained a free shot");
        }

        private static ((int X, int Y) Stand, (int X, int Y) Refuge) RefitPatrolStand(
            Duel d, Contact vehicle, Contact rival)
        {
            var field = d.OccupiedFixtureGround;
            var body = RidgeBody.From(vehicle);
            var others = d.View(vehicle.Seat).Units.Where(c => c.Seat == vehicle.Seat && c.Id != vehicle.Id)
                .Concat(d.View(rival.Seat).Units.Where(c => c.Seat == rival.Seat && c.Id != rival.Id))
                .Where(c => c.Health > 0).ToArray();
            int reach = d.View(rival.Seat).Config.Reach(Hull.Patrol);
            int stride = field.Scale.Service(Hull.Patrol);
            int workerWall = field.Scale.Wall(rival.Kind);
            int decks = 0, triedStands = 0, openStands = 0, clearLines = 0, clearBodies = 0;
            int triedRefuges = 0, supportedRefuges = 0;
            bool Clips(RidgeShotLine shot, int x, int y, Hull kind) =>
                RidgeFleet.Obstructs(x, y, shot.X, shot.Y, shot.TX, shot.TY,
                    Math.Max(field.Scale.Wall(kind), RidgeBody.Bound(kind, field.Scale)));
            for (int span = 0; span < field.PublicCount; span++)
            {
                if (!field.Open(span)) continue;
                var deck = field.Deck(span);
                if (!deck.Contains(vehicle.X, vehicle.Y)) continue;
                decks++;
                var middle = DeckStation(field, span, 0);
                // TurnClear uses an axis-aligned square. Its projection onto
                // the normal of a skew deck can be wider than the wall radius.
                double sweptAcross = (Math.Abs(deck.Cos) + Math.Abs(deck.Sin)) * workerWall;
                int rail = (int)Math.Floor(deck.HalfWidth - sweptAcross) - 2;
                double rivalAcross = (rival.Y - middle.Y) * deck.Cos - (rival.X - middle.X) * deck.Sin;
                Console.WriteLine($"CHECK refit deck {span}: {deck.X},{deck.Y} to {deck.TX},{deck.TY}, " +
                    $"half-width {deck.HalfWidth}, worker wall {workerWall}, refuge rail {rail}, " +
                    $"vehicle {vehicle.X},{vehicle.Y}, worker {rival.X},{rival.Y}");
                int end = RidgeBridgePermit.EndOf(field, span, rival.X, rival.Y);
                int side = end == 0 ? -1 : 1;
                // RetakeSite required a real Heavy stand on this lane
                // at RetakeShotDistance. Start with that supported station.
                for (int along = RetakeShotDistance; along <= reach; along += stride)
                {
                    var point = DeckStation(field, span, side * along);
                    triedStands++;
                    if (!deck.Contains(point.X, point.Y) ||
                        !d.OpenProjectStand(Hull.Patrol, point.X, point.Y)) continue;
                    openStands++;
                    var shot = RidgeBody.Point(point.X, point.Y).To(body);
                    if (!shot.Within(field, reach) ||
                        !field.WoodlandSight(point.X, point.Y, vehicle.X, vehicle.Y)) continue;
                    clearLines++;
                    if (others.Any(c => Clips(shot, c.X, c.Y, c.Kind))) continue;
                    clearBodies++;
                    if (!Clips(shot, rival.X, rival.Y, rival.Kind)) return (point, (rival.X, rival.Y));
                    if (rail <= 0) continue;

                    int gap = field.Scale.Gap(Hull.Patrol, rival.Kind);
                    foreach (int offset in new[] { 3 * rail / 4, 7 * rail / 8, rail })
                    foreach (int direction in new[] { -1, 1 })
                    {
                        double across = direction * offset - rivalAcross;
                        var clear = (X: rival.X - (int)Math.Round(deck.Sin * across),
                            Y: rival.Y + (int)Math.Round(deck.Cos * across));
                        triedRefuges++;
                        if (!deck.Supports(clear.X, clear.Y, workerWall, workerWall) ||
                            !d.OpenForStage(rival.Id, clear.X, clear.Y)) continue;
                        supportedRefuges++;
                        if (!Clips(shot, clear.X, clear.Y, rival.Kind) &&
                            !RidgeFleet.Obstructs(clear.X, clear.Y, point.X, point.Y, point.X, point.Y, gap) &&
                            RidgeConvoy.Clear(field, rival.Kind, rival.X, rival.Y, clear.X, clear.Y))
                            return (point, clear);
                    }
                }
            }
            throw new InvalidOperationException($"No clear rival Patrol stand for recovered Heavy #{vehicle.Id} on {field.Code}, " +
                $"seat {rival.Seat}: {decks} decks, {openStands}/{triedStands} open stands, {clearLines} clear terrain lines, " +
                $"{clearBodies} lines clear of other actors, {supportedRefuges}/{triedRefuges} supported worker refuges.");
        }
    }
}
