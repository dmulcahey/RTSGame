#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal sealed record RawPreparationMarker8a8fd837c23bc801(int Seat, int Worker, int Target, int ActiveWorkTicks, bool Tune, int Before, int Stock, int TermsRepairAmount, int TermsRepairCost);
        internal sealed record RawPreparationMarkerba2b53e1973f030a(int Seat, int Target, int Before, int TermsRepairAmount, int TermsRepairCost, int Stock, bool Tune);
        internal sealed record RawPreparationMarker104df0674eced96c(int Seat, int Target, int RestoredHealth, int RestoredMaximum, int Stock, int TermsRepairCost);

        private static void RidgeRetraining()
        {
            // An unfunded player loses the mining crew on the hostile side
            // of the river. The HQ and its guards stay behind.
            var d = DeployedMatch(CapacityRules(("startAlloy", 0), ("damagePercent", 200),
                ("speedPercent", 200), ("worksEnabled", 0)));
            int hq = Own(d, 0, Hull.Base).Id, lead = Own(d, 0, Hull.Lead).Id;
            int guard = Own(d, 0, Hull.Patrol).Id;
            var open = d.View(0);
            Require(!RidgeEconomy.CanRetrain(open) &&
                !d.Apply(0, new Directive(Maneuver.Train, hq, (int)Hull.Worker, guard)),
                "Early conversion retired a guard");
            var ambush = new RidgeSite(Own(d, 1, Hull.Base)).Exit(0);
            foreach (var worker in open.Units.Where(u => u.Kind == Hull.Worker))
                March(d, 0, worker.Id, ambush);
            int journey = open.Units.Where(u => u.Kind == Hull.Worker).Max(u => OrderedTravelTicks(d, 0, u.Id, ambush));
            Until(d, journey + 5000, () => d.View(0).Units.All(u => u.Seat != 0 || u.Kind != Hull.Worker),
                "Mining crew never reached the hostile garrison");
            var stranded = d.View(0);
            int donor = RidgeEconomy.RetrainId(stranded);
            Require(donor > 0 && Actor(d, 0, donor).Kind == Hull.Patrol &&
                !d.Apply(0, new Directive(Maneuver.Train, hq, (int)Hull.Worker)) &&
                !d.Apply(0, new Directive(Maneuver.Train, hq, (int)Hull.Worker, lead)) &&
                !d.Apply(0, new Directive(Maneuver.Train, hq, (int)Hull.Worker, Own(d, 1, Hull.Patrol).Id)),
                "Invalid recovery consumed a crew or normal order auto-converted");
            Order(d, 0, Maneuver.Train, hq, (int)Hull.Worker, donor);
            Require(!RidgeEconomy.CanRetrain(d.View(0)) && !Go(d, 0, donor, RidgeLayout.OriginX, d.View(0).Layout.MainY) &&
                !d.Apply(0, new Directive(Maneuver.Train, hq, (int)Hull.Worker, donor)) &&
                Actor(d, 0, hq).Queued == 1 && d.View(0).Stock == 0, "Recovery was not a one-for-one exchange");
            Advance(d, d.Config.Duration(Hull.Worker));
            var replacement = Own(d, 0, Hull.Worker);
            Require(open.Units.All(u => u.Id != replacement.Id) &&
                !d.View(0).Units.Any(u => u.Id == donor), "Retrained crew retained an old identity");
            Order(d, 0, Maneuver.Gather, replacement.Id, RidgeLayout.HomeNode(open.HomePad));
            Until(d, 5400, () => d.View(0).Stock > 0, "Retrained worker did not restart the economy");
            Require(d.View(0).Stock == d.Config.Load(false), "Recovery minted stock");
            Console.WriteLine("PASS Ridge emergency retraining, explicit donor, fresh worker and resumed income");
        }

        private static void RepairPulse(Duel d, int seat, int worker, int target, bool tune = false)
        {
            var terms = d.Config;
            int before = Actor(d, seat, target).Health, stock = d.View(seat).Stock;
            Order(d, seat, Maneuver.Repair, worker, target);
            Until(d, 5400, () => Actor(d, seat, worker).WorkTicks > 0, "Repair worker could not reach target");
            var active = Actor(d, seat, worker);
            Require(active.State == Work.Repair && active.RepairId == target &&
                Actor(d, seat, target).Health == before && d.View(seat).Stock == stock,
                "Remote or prepaid repair");
            if (Scenario.Situation.WantsPreparationMarker("raw-repairpulse-8a8fd837c23bc801"))
                Scenario.Situation.MarkPreparation("raw-repairpulse-8a8fd837c23bc801",d,new RawPreparationMarker8a8fd837c23bc801(seat, worker, target, active.WorkTicks, tune, before, stock, terms.RepairAmount, terms.RepairCost));
            Order(d, seat, Maneuver.Repair, worker, target);
            Require(Actor(d, seat, worker).WorkTicks == active.WorkTicks, "Duplicate order reset repair work");
            if (tune)
            {
                Order(d, 0, Maneuver.Pause, 1);
                Order(d, 0, Maneuver.Tune, 22, 4, d.ConfigRevision);
                Order(d, 0, Maneuver.Tune, 23, 15, d.ConfigRevision);
                Order(d, 0, Maneuver.Tune, 24, 12, d.ConfigRevision);
                Order(d, 0, Maneuver.Pause, 0);
            }
            Advance(d, active.WorkTicks - 1);
            Require(Actor(d, seat, target).Health == before && d.View(seat).Stock == stock,
                "Repair charged or changed HP before the pulse");
            if (Scenario.Situation.WantsPreparationMarker("raw-repairpulse-ba2b53e1973f030a"))
                Scenario.Situation.MarkPreparation("raw-repairpulse-ba2b53e1973f030a",d,new RawPreparationMarkerba2b53e1973f030a(seat, target, before, terms.RepairAmount, terms.RepairCost, stock, tune));
            d.Step();
            var restored = Actor(d, seat, target);
            Require(restored.Health == Math.Min(restored.Maximum, before + terms.RepairAmount) &&
                d.View(seat).Stock == stock - terms.RepairCost, "Repair overfilled HP or mischarged stock");
            if (!tune) return;
            Advance(d, d.Config.RepairTicks - 1);
            Require(Actor(d, seat, target).Health == restored.Health && restored.Health < restored.Maximum,
                "New repair timing started too early");
            if (Scenario.Situation.WantsPreparationMarker("raw-repairpulse-104df0674eced96c"))
                Scenario.Situation.MarkPreparation("raw-repairpulse-104df0674eced96c",d,new RawPreparationMarker104df0674eced96c(seat, target, restored.Health, restored.Maximum, stock, terms.RepairCost));
            d.Step();
            Require(Actor(d, seat, target).Health == Math.Min(restored.Maximum, restored.Health + d.Config.RepairAmount) &&
                d.View(seat).Stock == stock - terms.RepairCost - d.Config.RepairCost,
                "Next repair pulse did not use the revised terms");
        }

        // Only the initial exchange is staged. Check real terrain and bodies
        // after both headquarters have committed. Subsequent moves, combat,
        // service, reporting and the economy all run on the match clock.
        private static void ServiceStand(Duel d,int id,int x,int y)
        {
            Require(d.AllActiveSeatsReady && d.OpenForStage(id,x,y),$"Blocked service stand for {id} at {x},{y}");
            d.KnowledgePose(id,x,y);
        }

        private static void RidgeLeadService()
        {
            // Keep both hulls visible to both seats. Seeing the patient's HP
            // must not grant the observer access to the crew's private work.
            var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians,
                Preset((9, 200), (10, 0), (24, 3), (33, 1200), (34, 1200),
                (69, 1), (70, 0)), solo: true);
            int lead = Own(d, 0, Hull.Lead).Id, rival = Own(d, 1, Hull.Lead).Id;
            int worker = Own(d, 0, Hull.Worker).Id;
            int row = d.View(0).Layout.MainY;
            Require(d.Apply(0, Ready) && d.Apply(1, Ready) && d.AllActiveSeatsReady, "Lead repair deployment");
            ServiceStand(d,lead,-8000,row);
            ServiceStand(d,rival,20000,row);
            ServiceStand(d,worker,-12000,row);
            March(d, 0, lead, (-1000, row));
            March(d, 1, rival, (13000, row));
            Until(d, 5400, () => At(Actor(d, 0, lead), (-1000, row)) &&
                At(Actor(d, 1, rival), (13000, row)), "Lead staging before service");
            March(d, 0, lead, (2000, row));
            March(d, 1, rival, (10000, row));
            Until(d, 90, () => Actor(d, 0, lead).Health < d.Config.Hits(Hull.Lead),
                "Lead took no damage before service");
            var hit = d.View(0).Events.Single(e => e.Target == lead);
            Require(hit.Source == rival && hit.Damage == 7 && hit.Repaired == 0 && !hit.Lethal,
                "First lead hit misclassified");
            March(d, 0, lead, (-8000, row));
            March(d, 1, rival, (20000, row));
            Until(d, 400, () => At(Actor(d, 0, lead), (-8000, row)) &&
                At(Actor(d, 1, rival), (20000, row)), "Retreat before service");
            March(d, 0, worker, (-10200, row));
            Until(d, 3500, () => At(Actor(d, 0, worker), (-10200, row)), "Service crew staging");

            Order(d, 0, Maneuver.Pause, 1);
            var before = d.View(0);
            var observer = d.View(1);
            Require(Actor(d, 0, lead).Health == 193 && before.Events.Length == 0 &&
                observer.Events.Length == 0, "Prior fire still present at service");
            Order(d, 0, Maneuver.Tune, 8, 200, d.ConfigRevision);
            var patient = Actor(d, 0, lead);
            var crew = Actor(d, 0, worker);
            Require(patient.Maximum == 400 && patient.Health == 386 &&
                d.Tick == before.Tick && d.View(0).Stock == before.Stock &&
                d.View(0).EventSerial == before.EventSerial && d.View(0).Events.Length == 0 &&
                d.View(1).EventSerial == observer.EventSerial && d.View(1).Events.Length == 0,
                "Max HP edit generated a shot, repair or charge");
            Order(d, 0, Maneuver.Repair, worker, lead);
            Require(Actor(d, 0, worker).WorkTicks == 0 && d.View(0).EventSerial == before.EventSerial,
                "Repair emitted on order");

            // A client can miss both positive WorkTicks samples. Skip those
            // views entirely and inspect only completed three-tick intervals.
            for (int pulse = 1; pulse <= 2; pulse++)
            {
                for (int i = 0; i < 3; i++)
                {
                    Order(d, 0, Maneuver.Step, 0);
                    d.Step();
                }
                var own = d.View(0);
                var other = d.View(1);
                var next = own.Units.Single(c => c.Id == lead);
                var tech = own.Units.Single(c => c.Id == worker);
                int gained = next.Health - patient.Health;
                Require(own.Paused && own.Tick == before.Tick + 3 * pulse &&
                    own.Stock == before.Stock - d.Config.RepairCost * pulse &&
                    gained == (pulse == 1 ? 10 : 4) && tech.WorkTicks == 0 &&
                    (pulse == 1 ? tech.State == Work.Repair && tech.RepairId == lead :
                        tech.State == Work.Idle && tech.RepairId < 0 && next.Health == next.Maximum),
                    "Three-tick service did not charge and complete exactly once");
                Require(own.Events.Length == pulse && own.EventSerial == before.EventSerial + pulse,
                    "Missing or duplicate service cue");
                var effect = own.Events.Single(e => e.Serial == own.EventSerial);
                Require(effect.Tick == own.Tick && effect.Source == worker && effect.Target == lead &&
                    effect.X == crew.X && effect.Y == crew.Y && effect.TX == patient.X && effect.TY == patient.Y &&
                    effect.Repaired == gained && effect.Damage == 0 && !effect.Lethal,
                    "Repair cue did not match actual work, endpoints or clamped HP");
                var visible = other.Units.Single(c => c.Id == worker);
                Require(other.EventSerial == observer.EventSerial && other.Events.Length == 0 &&
                    other.Stock == observer.Stock && other.Units.Single(c => c.Id == lead).Health == next.Health &&
                    visible.RepairId < 0 && visible.WorkTicks == 0 && visible.State != Work.Repair,
                    "Visible lead service leaked private order or event");
                patient = next;
            }
            Order(d, 0, Maneuver.Pause, 0);
            Advance(d, 3);
            Require(d.View(0).EventSerial == before.EventSerial + 2 &&
                d.View(0).Stock == before.Stock - 2 * d.Config.RepairCost,
                "Completed repair emitted a third pulse");
        }

        // Independent upper bound for the mobile repair stand. Both actors
        // must clear each other's current hull plus at most 150 mm of reach.
        private static bool InRepairReach(long dx, long dy, int gap)
        {
            long reach = gap + 150L;
            return dx * dx + dy * dy <= reach * reach;
        }

        private static void RidgeRepairs()
        {
            var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians);
            // Place both patrols near the pickup so the loaded worker can
            // take over service without an unrelated cross-map march.
            Require(d.Apply(0, Ready) && d.Apply(1, Ready) && d.AllActiveSeatsReady, "Patrol deployment");
            var view = d.View(0);
            var field = view.Layout;
            int source = RidgeLayout.HomeNode(view.HomePad);
            var ore = field.Site(source);
            int left = Own(d, 0, Hull.Patrol).Id, right = Own(d, 1, Hull.Patrol).Id;
            int departure = d.Config.Speed(Hull.Patrol, view.Own);
            int stretch = d.Config.Range(Hull.Patrol) + field.Scale.Gap(Hull.Patrol, Hull.Patrol);
            int steps = RidgeLayout.LaneHalfWidth * 2 / RidgeMap.ReliefPitch + 1;
            var lane = (from side in new[] { 1, -1 }
                        from k in Enumerable.Range(-steps, 2 * steps + 1).OrderBy(Math.Abs)
                        let p = (X: ore.X + side * RidgeLayout.Bank, Y: ore.Y + k * RidgeMap.ReliefPitch)
                        let q = (X: p.X + side * 2 * stretch, Y: p.Y)
                        where d.OpenForStage(left,p.X,p.Y) &&
                              d.OpenForStage(right,q.X,q.Y) &&
                              RidgeConvoy.Clear(field, Hull.Patrol, p.X, p.Y, q.X, q.Y) &&
                              RidgeConvoy.Fits(field, Hull.Patrol, p.X, p.Y - departure)
                        select (p, q, side)).FirstOrDefault();
            Require(lane.side != 0, $"No patrol exchange beside the pickup on {field.Code}");
            ServiceStand(d,left,lane.p.X,lane.p.Y);
            ServiceStand(d,right,lane.q.X,lane.q.Y);
            int worker = Own(d, 0, Hull.Worker).Id;
            int other = d.View(0).Units.First(c => c.Kind == Hull.Worker && c.Id != worker).Id;
            Require(!d.Apply(0, new Directive(Maneuver.Repair, worker, worker)) &&
                !d.Apply(0, new Directive(Maneuver.Repair, worker, left)), "Self or healthy repair");
            March(d, 0, left, (lane.p.X + lane.side * stretch, lane.p.Y));
            March(d, 1, right, (lane.q.X - lane.side * stretch, lane.q.Y));
            Until(d, 5400, () => Actor(d, 0, left).Health < d.Config.Hits(Hull.Patrol) &&
                Actor(d, 1, right).Health < d.Config.Hits(Hull.Patrol), "Patrols did not exchange hits");
            Require(!d.Apply(0, new Directive(Maneuver.Repair, worker, right)), "Foreign target repaired");
            var retreat = lane.p;
            March(d, 0, left, retreat);
            March(d, 1, right, lane.q);
            Require(!d.Apply(0, new Directive(Maneuver.Repair, worker, left)), "Moving target accepted repair");
            Until(d, OrderedTravelTicks(d, 0, left, retreat) + 1000, () => At(Actor(d, 0, left), retreat), "Patrol withdrawal");
            Order(d, 0, Maneuver.Gather, worker, source);
            Until(d, 450, () => Actor(d, 0, worker).Cargo > 0, "No load before reassignment");
            int load = Actor(d, 0, worker).Cargo;
            var injured = Actor(d, 0, left);
            int stock = d.View(0).Stock;
            long prior = d.View(0).EventSerial;
            Order(d, 0, Maneuver.Repair, worker, left);
            Require(!d.Apply(0, new Directive(Maneuver.Repair, other, left)), "Stacked mobile repairs");
            March(d, 0, left, (retreat.X, retreat.Y - departure));
            Advance(d, 60);
            Require(Actor(d, 0, worker).RepairId < 0 && Actor(d, 0, left).Health == injured.Health &&
                d.View(0).Stock == stock && d.View(0).EventSerial == prior,
                "Target departure failed to cancel unpaid repair");
            RepairPulse(d, 0, worker, left);
            long x = Actor(d, 0, worker).X - Actor(d, 0, left).X;
            long y = Actor(d, 0, worker).Y - Actor(d, 0, left).Y;
            int gap = d.View(0).Layout.Scale.Gap(Hull.Worker, Hull.Patrol);
            Require(InRepairReach(x, y, gap) && Actor(d, 0, worker).Cargo == load,
                "Worker repaired from a distance or lost cargo");
            Order(d, 0, Maneuver.Stop, worker);
            stock = d.View(0).Stock;
            Advance(d, 2 * d.Config.RepairTicks);
            Require(d.View(0).Stock == stock, "Stop did not end repair spending");

            var strike = OpenCrossingSettlement(Preset((1, 40), (9, 200), (70, 0), (80, 0), (97, 0)), solo: true);
            var (rally, destination) = SiegeCrossing(strike);
            int heavy = RecruitHeavy(strike, 0, rally), hq = Own(strike, 1, Hull.Base).Id;
            Until(strike, OrderedTravelTicks(strike, 0, heavy, rally) + 1000, () => At(Actor(strike, 0, heavy), rally), "Repair attacker rally");
            March(strike, 0, heavy, destination);
            Until(strike, OrderedTravelTicks(strike, 0, heavy, destination) + 1000, () => At(Actor(strike, 0, heavy), destination), "Repair attacker approach");
            ApproachHQ(strike, 0, heavy);
            Order(strike, 0, Maneuver.Attack, heavy, hq);
            Until(strike, 600, () => Actor(strike, 1, hq).Health < strike.Config.Hits(Hull.Base),
                "Structure took no damage");
            March(strike, 0, heavy, destination);
            Until(strike, OrderedTravelTicks(strike, 0, heavy, destination) + 1000, () => At(Actor(strike, 0, heavy), destination), "Attacker did not withdraw");
            RepairPulse(strike, 1, Own(strike, 1, Hull.Worker).Id, hq, tune: true);
            RidgeLeadService();
            Console.WriteLine("PASS Ridge worker repair, cancellation, cargo retention, charged structures and private three-tick lead pulses");
        }
    }
}
