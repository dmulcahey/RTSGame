#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void PowerCut()
        {
            // Same starting load and live shot per pair. Stage sites and crews, including replacements.
            foreach (int seat in new[] { 0, 1 })
            {
                var board = RidgeMap.Generate(ProjectSeed, seat != 0);
                Duel Start(bool far)
                {
                    var cfg = Preset((GridField("startAlloy"), 2000), (GridField("startRare"), 100),
                        (GridField("doctrine.ticks"), 30), (GridField("doctrine.requiredAlloy"), 0),
                        (GridField("doctrine.requiredRare"), 0), (GridField("weatherTicks"), 0),
                        (GridField("Heavy.damage"), 48), (GridField(far ? "Radiator.hp" : "Depot.hp"), 30),
                        (GridField("basePower"), far ? 8 : 2), (GridField("depotPower"), 2), (GridField("clinicPower"), 2),
                        (GridField("Worker.hp"), 60), (GridField("repairAmount"), 96), (GridField("repairTicks"), far ? 6 : 3),
                        (GridField("worksSeat"), 30), (GridField("worksSpeed"), 4500), (GridField("kilnDuty"), 30),
                        (GridField("baseCompute"), 8));
                    var defender = far ? Side.FarShore : Side.Custodians;
                    var rival = far ? Side.Custodians : Side.FarShore;
                    return new Duel(Arena.Ridge, seat == 0 ? defender : rival, seat == 1 ? defender : rival,
                        cfg, false, board);
                }

                // Branch immediately before buying research, after the same
                // facilities and readiness orders on both banks.
                void Compare(Duel setup, MatchRecording source, Func<Duel, MatchRecording, int, RecordedMatch> run)
                {
                    int tick = setup.Tick, position = source.InputCount;
                    var first = run(setup, source, 1);
                    var other = first.Fork(tick, position);
                    using var alternate = RecordProject(other);
                    run(other, alternate, 2);
                }

                void Research(Duel d, int lab, int branch)
                {
                    var v = d.View(seat);
                    Order(d, seat, Maneuver.Research, lab, branch);
                    Advance(d, d.Config.ProjectTicks(branch));
                    var paid = ShelterPacket(d, seat);
                    Require(paid.Doctrine == branch && paid.Stock == v.Stock - d.Config.ProjectAlloy(branch) &&
                        paid.Rare == v.Rare - d.Config.ProjectRare(branch), "Unpaid charter");
                }

                (int Input, BattleEvent Hit) Raid(Duel d, MatchRecording recording, int target, int branch)
                {
                    int gun = d.StageSiege(target);
                    int input = recording.InputCount;
                    var seen = ShelterPacket(d, 1 - seat).Units.Single(c => c.Id == target);
                    Require(seen.Health > 0 && seen.Health == seen.Maximum, "Power support already damaged");
                    Order(d, 1 - seat, Maneuver.Attack, gun, target);
                    d.Step();
                    var v = ShelterPacket(d, seat);
                    var hit = v.Events.SingleOrDefault(e => e.Tick == v.Tick && e.Source == gun && e.Target == target);
                    Require(v.Units.All(c => c.Id != target) && v.Doctrine == branch && hit.Lethal,
                        $"Missing lethal support hit or lost doctrine at {v.Tick}");
                    Order(d, 1 - seat, Maneuver.Stance, gun, (int)FirePolicy.Hold);
                    return (input, hit);
                }

                DuelView WithoutRaid(RecordedMatch match, (int Input, BattleEvent Hit) raid, int ticks)
                {
                    var attack = match.Input(raid.Input);
                    var hit = raid.Hit;
                    Require(attack.Origin == InputOrigin.Player && attack.Accepted && attack.Seat == 1 - seat &&
                        attack.Order.Action == Maneuver.Attack && attack.Order.Unit == hit.Source &&
                        attack.Order.X == hit.Target && attack.Tick + 1 == hit.Tick &&
                        ShelterPacket(match.Fork(hit.Tick), seat).Events.Contains(hit),
                        $"Lost recorded attack or impact at tick {hit.Tick}");
                    var hold = match.Fork(attack.Tick, raid.Input);
                    Order(hold, 1 - seat, Maneuver.Stance, hit.Source, (int)FirePolicy.Hold);
                    Advance(hold, ticks);
                    var intact = ShelterPacket(hold, seat);
                    var support = intact.Units.Single(c => c.Id == hit.Target);
                    Require(support.Health == support.Maximum && !intact.Events.Any(e => e.Target == hit.Target),
                        $"Unexpected support damage under hold fire at tick {intact.Tick}");
                    return intact;
                }

                void Clinics()
                {
                    var setup = Start(far: false);
                    using var source = RecordProject(setup);
                    Require(setup.Apply(0, Ready) && setup.Apply(1, Ready) && setup.AllActiveSeatsReady,
                        "Clinic readiness");
                    var lot = PowerCutGround(setup, seat, far: false);
                    int clinic = lot.Place(setup, seat, Hull.Clinic, -12500, 0);
                    int lab = lot.Place(setup, seat, Hull.Depot, -10000, 21000);
                    Compare(setup, source, Shift);

                    RecordedMatch Shift(Duel d, MatchRecording recording, int branch)
                    {
                        var cfg = d.Config;
                        Research(d, lab, branch);
                        int ticks = cfg.RepairTicks, draw = cfg.ClinicPower;
                        Advance(d, 2 * ticks); // Bank surplus before bringing the second clinic online.
                        int donor = lot.Place(d, seat, Hull.Clinic, 12500, 0);
                        int worker = Own(d, seat, Hull.Worker).Id;
                        d.StageReach(worker, lot.Door);
                        int first = lot.Place(d, seat, Hull.Worker, -12500, -12500, 30);
                        int next = lot.Place(d, seat, Hull.Worker, -18000, -12500, 30);
                        lot.Place(d, 1 - seat, Hull.Scout, -25500, -4000);
                        CivicAction(d, seat, clinic, FieldOp.Service, worker);
                        Advance(d, ticks);
                        bool aid = branch == 1;
                        var before = ShelterPacket(d, seat);
                        var active = before.Units.Single(c => c.Id == clinic).Detail;
                        var seen = ShelterPacket(d, 1 - seat).Units.Single(c => c.Id == clinic).Detail;
                        Require(before.PowerDemand == 3 * draw && before.PowerUsed == before.PowerSupply &&
                            before.PowerSupply == 2 * draw && active.Deployed && d.CivicCircuit(clinic) == (true, aid ? donor : 0) &&
                            active.Charge == (aid ? 0 : ticks * draw) && seen.Charge == 0 && seen.Partner == 0 && seen.Target == 0,
                            "Unequal starting load, unavailable shift or exposed power plan");
                        void Service(int count, DuelView? control = null)
                        {
                            var v = control ?? ShelterPacket(d, seat);
                            Contact Unit(int id) => v.Units.Single(c => c.Id == id);
                            Require(v.Doctrine == branch && v.Stock == before.Stock - count * cfg.RepairCost &&
                                Unit(worker).Crew.Credits == count &&
                                Unit(first).Health == (count >= 1 ? cfg.Hits(Hull.Worker) : 30) &&
                                Unit(next).Health == (count >= 2 ? cfg.Hits(Hull.Worker) : 30),
                                $"Clinic bank {seat} branch {branch} tick {v.Tick}: expected {count} paid treatments");
                        }
                        Service(0);
                        var raid = Raid(d, recording, lab, branch);
                        int hit = d.Tick;
                        for (int i = 1; i <= ticks; i++)
                        {
                            if (i > 1) d.Step();
                            var site = Actor(d, seat, clinic).Detail;
                            Require(d.View(seat).PowerSupply == draw && d.CivicCircuit(clinic) == (!aid, 0) &&
                                site.Charge == (aid ? 0 : (ticks - i) * draw) && (!aid || site.Left == ticks),
                                "Supply loss failed to break aid or debit reserve");
                            Service(!aid && i == ticks ? 1 : 0);
                        }
                        Advance(d, ticks);
                        Require(d.CivicCircuit(clinic) == (false, 0) && Actor(d, seat, clinic).Detail.Left == ticks,
                            "Unpowered shift progressed after exhaustion");
                        Service(aid ? 0 : 1);
                        var outage = BeforeFixture(d, recording);
                        // One replacement restores the lending circuit. An empty reserve needs the extra depot.
                        lot.Place(d, seat, Hull.Depot, -10000, 21000);
                        Advance(d, ticks);
                        Require(d.CivicCircuit(clinic) == (aid, aid ? donor : 0), "Only aid can restart on two circuits");
                        Service(1);
                        lot.Place(d, seat, Hull.Depot, 10000, 21000);
                        Advance(d, ticks);
                        Service(2);
                        var match = ReplayProject(d, recording, hit - 1, raid.Input, outage, $"Clinic {seat}/{branch}");
                        var control = WithoutRaid(match, raid, 2 * ticks);
                        // With both basic loads intact only mutual aid can
                        // fund the second treatment. The reserve still empties.
                        Service(aid ? 2 : 1, control);
                        var intact = control.Units.Single(c => c.Id == clinic).Detail;
                        Require(control.PowerSupply == before.PowerSupply && intact.Offline == !aid &&
                            intact.Partner == (aid ? donor : 0) && intact.Charge == 0,
                            $"Clinic bank {seat} branch {branch} tick {control.Tick} wrong intact circuit");
                        Console.WriteLine($"PASS clinic bank {seat} branch {branch} hit {hit}: charge {active.Charge}, " +
                            $"treatments after cut {(aid ? 0 : 1)}, restored 1 then 2, cost {2 * cfg.RepairCost}");
                        return match;
                    }
                }

                void Cooling()
                {
                    var setup = Start(far: true);
                    using var source = RecordProject(setup);
                    Require(setup.Apply(0, Ready) && setup.Apply(1, Ready) && setup.AllActiveSeatsReady,
                        "Kiln readiness");
                    // Use the surveyed home footprint for the fixed cooling slot.
                    // ReachOrders covers travel to a separate prime berth.
                    var opening = setup.View(seat);
                    Require(CampusReport.AnchorPreview(opening) == "", "No supported kiln at home");
                    Order(setup, seat, Maneuver.Found, 0, (int)WorksAction.Commission);
                    Advance(setup, setup.Config.WorksSeat);
                    var live = setup.View(seat);
                    Require(live.HomeWorks.Online && live.HomeWorks.Committed && RidgeActions.FarCooling(live) == 1,
                        "Commissioned kiln needs one fixed cooling slot");
                    var lot = PowerCutGround(setup, seat, far: true);
                    int lab = lot.Place(setup, seat, Hull.Depot, -10000, 21000);
                    Compare(setup, source, Kiln);

                    RecordedMatch Kiln(Duel d, MatchRecording recording, int branch)
                    {
                        var cfg = d.Config;
                        Research(d, lab, branch);
                        int a = lot.Place(d, seat, Hull.Workshop, -12500, 0);
                        int b = lot.Place(d, seat, Hull.Workshop, 12500, 0);
                        int yard = lot.Place(d, seat, Hull.Radiator, 10000, 21000);
                        Contact Shop(int id) => Actor(d, seat, id);
                        var before = d.View(seat);
                        int stock = before.Stock - 2 * cfg.Price(Hull.Sifter);
                        Order(d, seat, Maneuver.Train, a, (int)Hull.Sifter);
                        Order(d, seat, Maneuver.Train, b, (int)Hull.Sifter);
                        d.Step();
                        int left = Shop(a).QueueTicks;
                        Require(d.View(seat).Stock == stock && RidgeActions.FarCooling(d.View(seat)) == 2 &&
                            Shop(b).QueueTicks == left && Shop(a).Detail.Charge == 1 && Shop(b).Detail.Charge == 1,
                            "Unpaid or unequal initial hot jobs");
                        var first = Shop(a).Jobs.Single();
                        var second = Shop(b).Jobs.Single();
                        int rare = before.Rare - first.Rare - second.Rare;
                        Require(first.Id != second.Id && first.Kind == Hull.Sifter && second.Kind == Hull.Sifter &&
                            d.View(seat).Rare == rare, "Lost Sifter ticket or rare payment");
                        var raid = Raid(d, recording, yard, branch);
                        int hit = d.Tick;
                        Advance(d, cfg.KilnDuty - 2);
                        Require(RidgeActions.FarCooling(d.View(seat)) == 1 && Shop(b).QueueTicks == left &&
                            Shop(a).QueueTicks == left - cfg.KilnDuty + 1 && Shop(a).Detail.Returning == (branch == 1),
                            "Radiator loss bypassed slot or heat limit");
                        d.Step();
                        // Deep Footings holds the first job on heat. With Light Frames it must yield to the second.
                        bool deep = branch == 2;
                        Require(Shop(a).QueueTicks == left - cfg.KilnDuty + (deep ? 0 : 1) &&
                            Shop(b).QueueTicks == left - (deep ? 0 : 1), "Wrong job got the last slot");
                        var outage = BeforeFixture(d, recording);
                        lot.Place(d, seat, Hull.Radiator, 10000, 21000);
                        Advance(d, cfg.RepairTicks);
                        int one = Shop(a).QueueTicks, two = Shop(b).QueueTicks;
                        d.Step();
                        Require(RidgeActions.FarCooling(d.View(seat)) == 2 && Shop(a).QueueTicks == one - 1 &&
                            Shop(b).QueueTicks == two - 1 && d.View(seat).Stock == stock && d.View(seat).Doctrine == branch,
                            "Replacement radiator failed to restore both jobs");
                        Require(Shop(a).Jobs.Single().Equals(first) && Shop(b).Jobs.Single().Equals(second) &&
                            d.View(seat).Rare == rare, "Repair replaced a paid job or spent extra rare");
                        var match = ReplayProject(d, recording, hit - 1, raid.Input, outage, $"Kiln {seat}/{branch}");
                        var control = WithoutRaid(match, raid, cfg.KilnDuty - 1);
                        bool Progress(int id, Job paid)
                        {
                            var job = control.Units.Single(c => c.Id == id);
                            return job.Jobs.Single().Equals(paid) && job.QueueTicks == left - cfg.KilnDuty + 1;
                        }
                        Require(RidgeActions.FarCooling(control) == 2 && control.Doctrine == branch &&
                            control.Stock == stock && control.Rare == rare && Progress(a, first) && Progress(b, second),
                            $"Kiln bank {seat} branch {branch} tick {control.Tick} control lost cooling or a paid job");
                        Console.WriteLine($"PASS kiln bank {seat} branch {branch} hit {hit}: slots 2/1/2, " +
                            $"job {(deep ? 1 : 2)} ran at hot tick {cfg.KilnDuty + 1}");
                        return match;
                    }
                }

                Clinics();
                Cooling();
            }
        }

        private readonly struct PowerCutLot
        {
            internal readonly int X, Y, Turn;
            internal readonly (int X, int Y) Door;

            internal PowerCutLot(int x, int y, int turn, (int X, int Y) door = default) =>
                (X, Y, Turn, Door) = (x, y, turn, door);

            internal (int X, int Y) At(int dx, int dy) => Turn switch
            {
                0 => (X + dx, Y + dy),
                1 => (X - dy, Y + dx),
                2 => (X - dx, Y - dy),
                3 => (X + dy, Y - dx),
                _ => throw new ArgumentOutOfRangeException(nameof(Turn))
            };

            internal int Place(Duel game, int seat, Hull kind, int dx, int dy, int hits = 0)
            {
                var (x, y) = At(dx, dy);
                return game.CivicFixture(seat, kind, x, y, hits);
            }
        }

        private static PowerCutLot PowerCutGround(Duel game, int seat, bool far)
        {
            var ground = game.OccupiedFixtureGround;
            int home = game.View(seat).HomePad;
            Hull site = far ? Hull.Workshop : Hull.Clinic;
            Hull support = far ? Hull.Radiator : Hull.Depot;
            // Try the original arrangement first, then turn that same layout
            // on the occupied survey. Only the actual footprints need to fit.
            foreach (var (x, y) in ground.MainlandSites(home))
            {
                if (Validate(new PowerCutLot(x, y, 0)) is { } original)
                    return original;
            }
            var origin = Own(game, seat, Hull.Base);
            foreach (var (x, y) in SurveyStands(ground, (origin.X, origin.Y)))
            {
                if (!ground.MainlandAccess(home, x, y)) continue;
                for (int turn = 0; turn < 4; turn++)
                    if (Validate(new PowerCutLot(x, y, turn)) is { } lot)
                        return lot;
            }
            throw new InvalidOperationException($"No supported power-cut fixture on {ground.Code} for seat {seat}, {site}");

            PowerCutLot? Validate(PowerCutLot lot)
            {
                RidgeSite Site(Hull kind, int dx, int dy)
                {
                    var (x, y) = lot.At(dx, dy);
                    return new RidgeSite(0, seat, kind, x, y, scale: ground.Scale);
                }
                var first = Site(site, -12500, 0);
                var second = Site(site, 12500, 0);
                var lab = Site(Hull.Depot, -10000, 21000);
                var reserve = Site(support, 10000, 21000);
                var fixtures = new[] { first, second, lab, reserve };
                if (fixtures.Any(fixture => !ground.Fits(fixture) || !game.IndustrialFootprintClear(fixture)) ||
                    fixtures.Where((fixture, index) => fixtures.Take(index).Any(fixture.Overlaps)).Any())
                    return null;

                var completed = ground.WithSites(ground.Structures.Concat(fixtures).ToArray(), ground.Supports);
                bool Stand(Hull kind, (int X, int Y) p) =>
                    game.OpenProjectStand(kind, p.X, p.Y) && RidgeConvoy.Fits(completed, kind, p.X, p.Y);
                if (far)
                    return fixtures.All(fixture => fixture.WorkFrontage(completed).Any(p => Stand(Hull.Worker, p)))
                        ? lot
                        : null;

                var patient = lot.At(-12500, -12500);
                var next = lot.At(-18000, -12500);
                var scout = lot.At(-25500, -4000);
                int relay = game.Config.RelaySight;
                if (!Stand(Hull.Worker, patient) || !Stand(Hull.Worker, next) || !Stand(Hull.Scout, scout) ||
                    !RidgeActions.CivicReach(completed, first, second, relay) ||
                    !RidgeActions.CivicReach(completed, first, Site(Hull.Worker, -12500, -12500), relay) ||
                    !RidgeActions.CivicReach(completed, first, Site(Hull.Worker, -18000, -12500), relay) ||
                    !completed.Visible(scout.X, scout.Y, first.X, first.Y))
                    return null;
                int gap = ground.Scale.Gap(Hull.Worker, Hull.Worker);
                bool ClearOfPatient((int X, int Y) door, (int X, int Y) p)
                {
                    long dx = (long)door.X - p.X, dy = (long)door.Y - p.Y;
                    return dx * dx + dy * dy > (long)gap * gap;
                }
                foreach (var door in first.WorkFrontage(completed))
                    if (Stand(Hull.Worker, door) && ClearOfPatient(door, patient) && ClearOfPatient(door, next))
                        return new PowerCutLot(lot.X, lot.Y, lot.Turn, door);
                return null;
            }
        }
    }
}
