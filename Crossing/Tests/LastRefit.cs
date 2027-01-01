#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal sealed record LastRefitInputs(int Seat,int Tick,int Commands,ulong Survey,
            int Shop,int Worker,int Rival,int Support,int Wreck,int WreckX,int WreckY,int WreckAmount,bool WreckReusable);

        private static RidgeConfig LastRefitRules() =>
            Preset((GridField("progression"), 0), (GridField("captureTicks"), 3),
                (GridField("startAlloy"), RidgeConfig.Standard.Price(Hull.Depot)),
                (GridField("startRare"), 100), (GridField("capturePercent"), 50));

        private static string LastRefitRecipe(int seat) => seat==0 ? "last-refit-first" : "last-refit-second";

        private static Wreck LastRefitWreck(LastRefitInputs cut) => new Wreck
        {
            Id=cut.Wreck,X=cut.WreckX,Y=cut.WreckY,Amount=cut.WreckAmount,Kind=Hull.Heavy,Reusable=cut.WreckReusable
        };

        internal static (Duel Game,LastRefitInputs Inputs) AuthorLastRefit(int seat)
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(68231));
            var (d,shop)=SiegePost(LastRefitRules(),seat,solo:false,survey:survey);
            var (id,worker,rival)=RetakeSite(d,seat,Hull.Heavy);
            int support=Own(d,seat,Hull.Heavy).Id;
            var original=ShelterPacket(d,seat).Wrecks.Single(w=>w.Id==id);
            Require(d.Apply(seat,new Directive(Maneuver.Recover,worker,id,1)),"Recovery order");
            Advance(d,2);
            Require(Actor(d,seat,worker).WorkTicks==1,"Need final service tick");
            return (d,new LastRefitInputs(seat,d.Tick,d.Recording!.InputCount,d.CheckpointSurvey.SurveyStamp,
                shop,worker,rival,support,id,original.X,original.Y,original.Amount,original.Reusable));
        }

        internal static bool AtLastRefitCut(Duel d,LastRefitInputs cut,int seat)
        {
            var settings=LastRefitRules();
            if(cut.Seat!=seat || d.Tick!=cut.Tick || !d.Participants.Paired || d.Solo || !d.StagedSource ||
                !d.AllActiveSeatsReady || d.Winner!=RidgeOutcome.Playing || !d.Config.Equals(settings) ||
                d.SourceSeed!=68231 || d.CheckpointSurvey.SurveyStamp!=cut.Survey) return false;
            var owner=ShelterPacket(d,seat);
            var other=d.View(1-seat);
            return owner.Stock==settings.StartAlloy && owner.Rare==settings.StartRare &&
                owner.ReportedContact(cut.Shop) is {Kind:Hull.Depot,Health:>1} shop && shop.Seat==seat &&
                owner.ReportedContact(cut.Worker) is {Kind:Hull.Worker,WorkTicks:1,Capturing:true} worker &&
                worker.Seat==seat && worker.WreckId==cut.Wreck &&
                other.ReportedContact(cut.Rival) is {Kind:Hull.Worker} rival && rival.Seat==1-seat &&
                owner.Units.Count(c=>c.Seat==seat && c.Kind==Hull.Heavy)==1 &&
                owner.ReportedContact(cut.Support) is {Kind:Hull.Heavy} support && support.Seat==seat &&
                owner.Wrecks.Any(w=>w.Equals(LastRefitWreck(cut))) &&
                owner.Events.Any(e=>e.Tick==cut.Tick-2 && e.Source==cut.Support && e.Target==cut.Wreck &&
                    e.Phase==RidgeEventPhase.Instant && e.Lethal) &&
                other.HonourRoll.Any(c=>c.Lineage==cut.Wreck && c.Members==0);
        }

        internal static void VerifyLastRefitHistory(Duel game,RecordedMatch cut)
        {
            Require(cut.StartTick==0 && cut.EndTick==game.Tick && cut.Seed==68231 && cut.Staged &&
                !cut.StagedAtStart && cut.InputCount>4,"Last refit lost the original staged siege history");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var ready=cut.Input(seat);
                Require(ready.Tick==0 && ready.Seat==seat && ready.Origin==InputOrigin.Player &&
                    ready.Accepted && ready.Order.Same(Ready),"Last refit lost an original readiness command");
            }
            var recover=cut.Input(cut.InputCount-1);
            var casualty=cut.Inputs.Single(i=>i.Origin==InputOrigin.Player && i.Order.Action==Maneuver.Attack);
            Require(casualty.Tick==game.Tick-3 && casualty.Accepted && recover.Tick==game.Tick-2 &&
                recover.Seat==casualty.Seat && recover.Origin==InputOrigin.Player && recover.Accepted &&
                recover.Order.Same(new Directive(Maneuver.Recover,recover.Order.Unit,casualty.Order.X,1)) &&
                game.View(recover.Seat).ReportedContact(recover.Order.Unit) is {WorkTicks:1,Capturing:true} worker &&
                worker.WreckId==recover.Order.X,"Last refit lost the real lethal shot and subsequent recovery order");
        }

        // One verified prefix per seat ends immediately before the two
        // timing alternatives. Commissioning and the lethal hit stay live.
        private static void LastRefit(int seat,bool interrupted)
        {
            string recipe=LastRefitRecipe(seat);
            var (d,cut)=Scenario.Situation.Load<LastRefitInputs>(recipe,startGameplay:false);
            // The authored SiegePost recorder belongs to the scenario.
            // Keep it attached through full verification and comparison.
            using var gameplay=Scenario.TimedGameplay(d,recipe+(interrupted ? "-interrupted" : "-committed"));
            var settings=d.Config;
            int other=1-seat;
            int shop=cut.Shop,id=cut.Wreck,worker=cut.Worker,rival=cut.Rival,support=cut.Support;
            var lot=Actor(d,seat,shop);
            var original=LastRefitWreck(cut);
            var request=new Directive(Maneuver.Recover,worker,id,1);
            if(!interrupted) d.Step();
            int attacker;
            using(Scenario.TimingFixture(d))
            {
                d.DamagePost(shop,1);
                attacker=d.StageSiege(shop);
            }
            Order(d,other,Maneuver.Attack,attacker,shop);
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
            Standby? interruptionStatus = null;
            if (interrupted)
            {
                var crew = Actor(d, seat, worker);
                interruptionStatus = crew.Standby;
                Require(interruptionStatus == Standby.Research && !crew.Capturing && crew.WreckId == 0 &&
                    loss.Stock == settings.StartAlloy && loss.Rare == settings.StartRare &&
                    loss.Wrecks.Single(w => w.Id == id).Equals(original) &&
                    loss.Units.Single(c => c.Seat == seat && c.Kind == Hull.Heavy).Id == support &&
                    !d.Apply(seat, request),
                    "Lethal workshop hit failed to interrupt final assembly cleanly");
                // Replace the eligible works only. Restart with the same
                // worker, exposed hull and balance under the same threat.
                using(Scenario.TimingFixture(d)) d.StageLandmarkActor(seat,Hull.Depot,lot.X,lot.Y);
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
            var fire = LastRefitFire(d, vehicle, Actor(d, other, rival));
            Scenario.ObserveOutcome("retake-refit", new { Seat = seat, Interrupted = interrupted,
                InterruptionStatus = interruptionStatus?.ToString(), AlloyDebit = settings.StartAlloy - done.Stock,
                RareDebit = settings.StartRare - done.Rare, vehicle.Rounds, fire.ImmediateDamage, fire.HitDamage },
                casePrefix: RetakeCasePrefix);
            Console.WriteLine($"PASS recovered Heavy on seat {seat}, interrupted={interrupted}, one debit, no ammunition, delayed hit");
        }

        private static (int ImmediateDamage, int HitDamage) LastRefitFire(Duel d, Contact vehicle, Contact rival)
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
            int gun;
            using(Scenario.TimingFixture(d)) gun=TerrainStand(d,field,other,Hull.Patrol,stand.X,stand.Y);
            var view = d.View(other);
            var visible = view.ReportedContact(vehicle.Id);
            Require(visible != null && visible.Seat == seat &&
                RidgeTargeting.Shot(view, Actor(d, other, gun), visible).InReach,
                $"Rival has no legal shot at recovered Heavy #{vehicle.Id} from {stand} on {field.Code}");
            Order(d, other, Maneuver.Attack, gun, vehicle.Id);
            d.Step();
            // Guard fire lands after travel. A launch cannot damage
            // the newly assembled vehicle on the order tick.
            int immediateDamage = vehicle.Health - Actor(d, seat, vehicle.Id).Health;
            Require(immediateDamage == 0, "Immediate Guard damage");
            FinishGuard(d,1);
            var hit = GuardTrace(d.View(seat),gun,vehicle.Id);
            Require(hit.Damage>0 && Actor(d, seat, vehicle.Id).Health < vehicle.Health &&
                !d.View(seat).Events.Any(ev => ev.Source == vehicle.Id),
                "Recommissioned vehicle ignored fire or gained a free shot");
            return (immediateDamage, hit.Damage);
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
