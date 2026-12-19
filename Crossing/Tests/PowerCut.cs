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
            foreach (int branch in new[] { 1, 2 })
            {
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
                    var board = RidgeMap.Generate(68231, seat != 0).WithFrontier(true, true);
                    var defender = far ? Side.FarShore : Side.Custodians;
                    var rival = far ? Side.Custodians : Side.FarShore;
                    var d = new Duel(Arena.Ridge, seat == 0 ? defender : rival, seat == 1 ? defender : rival,
                        cfg, false, far ? board.WithWilds() : board);
                    Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Raid readiness");
                    return d;
                }

                void Research(Duel d, int lab)
                {
                    var v = d.View(seat);
                    Order(d, seat, Maneuver.Research, lab, branch);
                    Advance(d, d.Config.ProjectTicks(branch));
                    var paid = ShelterPacket(d, seat);
                    Require(paid.Doctrine == branch && paid.Stock == v.Stock - d.Config.ProjectAlloy(branch) &&
                        paid.Rare == v.Rare - d.Config.ProjectRare(branch), "Unpaid charter");
                }

                void Raid(Duel d, int target)
                {
                    int gun = d.StageSiege(target);
                    var seen = ShelterPacket(d, 1 - seat).Units.Single(c => c.Id == target);
                    Require(seen.Health > 0 && seen.Health == seen.Maximum, "Power support already damaged");
                    Order(d, 1 - seat, Maneuver.Attack, gun, target);
                    d.Step();
                    var v = ShelterPacket(d, seat);
                    Require(v.Units.All(c => c.Id != target) && v.Doctrine == branch &&
                        v.Events.Any(e => e.Tick == v.Tick && e.Source == gun && e.Target == target && e.Lethal),
                        $"Missing lethal support hit or lost doctrine at {v.Tick}");
                    Order(d, 1 - seat, Maneuver.Stance, gun, (int)FirePolicy.Hold);
                }

                void Clinics()
                {
                    var d = Start(far: false);
                    var cfg = d.Config;
                    var (x, y) = CivicGround(d.View(seat));
                    int Depot(int offset) => d.CivicFixture(seat, Hull.Depot, x + offset, y + 21000);
                    int clinic = d.CivicFixture(seat, Hull.Clinic, x - 12500, y), lab = Depot(-10000);
                    Research(d, lab);
                    int ticks = cfg.RepairTicks, draw = cfg.ClinicPower;
                    Advance(d, 2 * ticks); // Bank surplus before bringing the second clinic online.
                    int donor = d.CivicFixture(seat, Hull.Clinic, x + 12500, y);
                    int worker = Own(d, seat, Hull.Worker).Id;
                    d.StageReach(worker, new RidgeSite(Actor(d, seat, clinic)).Approach(0));
                    int first = d.CivicFixture(seat, Hull.Worker, x - 12500, y - 12500, 30);
                    int next = d.CivicFixture(seat, Hull.Worker, x - 18000, y - 12500, 30);
                    d.CivicFixture(1 - seat, Hull.Scout, x - 25500, y - 4000);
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
                    void Service(int count)
                    {
                        var v = ShelterPacket(d, seat);
                        Contact Unit(int id) => v.Units.Single(c => c.Id == id);
                        Require(v.Doctrine == branch && v.Stock == before.Stock - count * cfg.RepairCost &&
                            Unit(worker).Crew.Credits == count &&
                            Unit(first).Health == (count >= 1 ? cfg.Hits(Hull.Worker) : 30) &&
                            Unit(next).Health == (count >= 2 ? cfg.Hits(Hull.Worker) : 30),
                            $"Clinic bank {seat} branch {branch} tick {v.Tick}: expected {count} paid treatments");
                    }
                    Service(0);
                    Raid(d, lab);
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
                    // One replacement restores the lending circuit. An empty reserve needs the extra depot.
                    Depot(-10000);
                    Advance(d, ticks);
                    Require(d.CivicCircuit(clinic) == (aid, aid ? donor : 0), "Only aid can restart on two circuits");
                    Service(1);
                    Depot(10000);
                    Advance(d, ticks);
                    Service(2);
                    Console.WriteLine($"PASS clinic bank {seat} branch {branch} hit {hit}: charge {active.Charge}, " +
                        $"treatments after cut {(aid ? 0 : 1)}, restored 1 then 2, cost {2 * cfg.RepairCost}");
                }

                void Cooling()
                {
                    var d = Start(far: true);
                    var cfg = d.Config;
                    var board = d.View(seat).Layout;
                    (int X, int Y) Point(int r) => board.SurveyPoint(seat, r, 198743);
                    var ring = Point(149137);
                    Order(d, seat, Maneuver.SiteWorks, 0, ring.X, ring.Y);
                    Until(d, 185, () => d.View(seat).HomeWorks.Phase == SitePhase.Cold, "Folded shop travel");
                    Order(d, seat, Maneuver.Found, 0, (int)WorksAction.Commission);
                    Advance(d, cfg.WorksSeat);
                    Research(d, d.StageFar(seat, Hull.Depot, Point(78000)));
                    int a = d.StageFar(seat, Hull.Workshop, Point(60000)), b = d.StageFar(seat, Hull.Workshop, Point(94000));
                    int yard = d.StageFar(seat, Hull.Radiator, Point(115000));
                    Contact Shop(int id) => Actor(d, seat, id);
                    int stock = d.View(seat).Stock - 2 * cfg.Price(Hull.Sifter);
                    Order(d, seat, Maneuver.Train, a, (int)Hull.Sifter);
                    Order(d, seat, Maneuver.Train, b, (int)Hull.Sifter);
                    d.Step();
                    int left = Shop(a).QueueTicks;
                    Require(d.View(seat).Stock == stock && RidgeActions.FarCooling(d.View(seat)) == 2 &&
                        Shop(b).QueueTicks == left && Shop(a).Detail.Charge == 1 && Shop(b).Detail.Charge == 1,
                        "Unpaid or unequal initial hot jobs");
                    Raid(d, yard);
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
                    d.StageFar(seat, Hull.Radiator, Point(115000));
                    Advance(d, cfg.RepairTicks);
                    int one = Shop(a).QueueTicks, two = Shop(b).QueueTicks;
                    d.Step();
                    Require(RidgeActions.FarCooling(d.View(seat)) == 2 && Shop(a).QueueTicks == one - 1 &&
                        Shop(b).QueueTicks == two - 1 && d.View(seat).Stock == stock && d.View(seat).Doctrine == branch,
                        "Replacement radiator failed to restore both jobs");
                    Console.WriteLine($"PASS kiln bank {seat} branch {branch} hit {hit}: slots 2/1/2, " +
                        $"job {(deep ? 1 : 2)} ran at hot tick {cfg.KilnDuty + 1}");
                }

                Clinics();
                Cooling();
            }
        }
    }
}
