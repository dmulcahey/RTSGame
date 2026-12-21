#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // A real recruit reaches an already-full ore face. No units, money,
        // damage or map positions are injected after setup.
        internal static void WorkLanes()
        {
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                int fog=GridField("fog");
                var cfg=Preset((GridField("Worker.ticks"),30),(GridField("startingWorkers"),SlotCount),
                    (GridField("startingGuards"),0),(GridField("alloyFronts"),2),(fog,1));
                var d=Match(cfg,true);
                var initial=d.View(seat);
                int home=Own(d,seat,Hull.Base).Id, node=HomeNode(initial.HomePad);
                var starters=initial.Units.Where(a=>a.Seat==seat && a.Kind==Hull.Worker).Select(a=>a.Id).ToArray();
                Contact Get(int id)=>Actor(d,seat,id);
                Order(d,seat,Maneuver.Train,home,(int)Hull.Worker);
                Until(d,cfg.Duration(Hull.Worker)+Duel.Rate,()=>Get(home).Queued==0,"New hauler blocked");
                int reserve=d.View(seat).Units.Single(a=>a.Seat==seat && a.Kind==Hull.Worker && !starters.Contains(a.Id)).Id;
                foreach(int id in starters.Append(reserve)) Order(d,seat,Maneuver.Duty,id,(int)Duty.Alloy);
                d.Step();
                var full=starters.Select(Get).ToArray();
                Require(full.All(u=>u.NodeId==node) && full.Select(u=>(u.TargetX,u.TargetY)).Distinct().Count()==SlotCount,
                    "Two allied haulers owned one pickup");
                Require(Get(reserve).NodeId<0 && Get(reserve).Standby==Standby.NoLane &&
                    !d.Apply(seat,new Directive(Maneuver.Gather,reserve,node)) && Get(reserve).Duty==Duty.Alloy,
                    "Overbooked a full yard or canceled duty on a refused order");
                int left=starters[0];
                Order(d,seat,Maneuver.Stop,left);
                Until(d,Duel.Rate,()=>Get(reserve).NodeId==node,"Released job remained reserved");
                Require(Get(left).Duty==Duty.Off && Get(left).NodeId<0 && Get(reserve).TargetX==full[0].TargetX &&
                    Get(reserve).TargetY==full[0].TargetY,"Reassigned the wrong vacancy");

                // Give this worker two known alternatives to the busy home.
                Adjust(d,fog,0);
                Order(d,seat,Maneuver.Duty,left,(int)Duty.Alloy);
                d.Step();
                Require(Get(left).NodeId==Mine(seat),"Ignored closer inland seam under identical safe supply");
                Adjust(d,fog,1);
                Until(d,Duel.Rate,()=>Get(left).NodeId<0 && Get(left).Standby==Standby.Unsafe,
                    "Lost visibility of a queued trip but kept following it");
                foreach(int id in starters.Append(reserve)) Order(d,seat,Maneuver.Stop,id);
                Adjust(d,fog,0);
                Advance(d,2*Duel.Rate);
                Require(starters.Append(reserve).Select(Get).All(u=>u.Duty==Duty.Off && u.State==Work.Idle && u.NodeId<0) &&
                    d.View(seat).Stock==initial.Stock-cfg.Price(Hull.Worker),"Revealing work restarted a canceled task");
            }
            AdjacentPickups();
            DeliveryClearance();
            Console.WriteLine("PASS home berths on both banks: full, refused order, single vacancy, nearer safe source, fog interrupted and group Stop");
        }

        // Feed the chooser successive private reports with a loaded hauler
        // stopped beside an idle worker. No test-only motion is sent to Core.
        private static void DeliveryClearance()
        {
            foreach (int seat in new[] { 0, 1 })
            {
                var cfg = Preset((GridField("startAlloy"), 0), (GridField("startingWorkers"), 2));
                var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, cfg);
                Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Unloading test readiness");
                d.Step();
                var site = new RidgeSite(Own(d, seat, Hull.Base));
                var workers = d.View(seat).Units.Where(c => c.Kind == Hull.Worker).ToArray();
                int idle = workers[0].Id, carrier = workers[1].Id;
                var brain = Duel.TrialOpponent();
                int tick = 1;
                void Report(bool expectMove, Duty duty = Duty.Off, bool held = false)
                {
                    var v = d.View(seat);
                    v.Tick = tick;
                    tick += cfg.ThinkTicks;
                    for(int site=0;site<v.Remaining.Length;site++) v.Remaining[site]=0;
                    var a = v.Units.Single(c => c.Id == idle);
                    var b = v.Units.Single(c => c.Id == carrier);
                    (a.X, a.Y) = (a.TargetX, a.TargetY) = site.Delivery(2, true);
                    (b.X, b.Y) = site.Delivery(3, true);
                    (b.TargetX, b.TargetY) = site.Delivery(3, false);
                    a.Duty = duty;
                    b.State = Work.Return;
                    b.Cargo = cfg.Load(false);
                    b.RouteHeld = held;
                    int moves = 0;
                    brain(v, (owner, order) =>
                    {
                        if (order.Action != Maneuver.March || (order.Unit != idle && order.Unit != carrier)) return false;
                        Require(owner == seat && order.Unit == idle &&
                            Enumerable.Range(0, BerthCount).Any(i => site.Muster(i) == (order.X, order.Y)) &&
                            v.Layout.Clear(a.X, a.Y, order.X, order.Y), "Invalid release of a busy receiving face");
                        moves++;
                        return true;
                    });
                    Require(moves == (expectMove ? 1 : 0), $"Seat {seat} unloading moves {moves}, expected {expectMove}");
                }
                Report(false);
                Report(false, Duty.Service);
                Report(false, held: true);
                Report(false);
                Report(true);
            }
            Console.WriteLine("PASS both banks: blocked delivery retains carrier, duty and held route, moves only idle crew");
        }

        // Two nearby seams have distinct indices but overlapping pickup space.
        // Stage positions only, then use the real allocator and seat reports.
        private static void AdjacentPickups()
        {
            foreach (int seat in new[] { 0, 1 })
            {
                var cfg = Preset((GridField("startAlloy"), RidgeEconomy.Price(Hull.Worker)),
                    (GridField("Worker.ticks"), 30), (GridField("gatherTicks"), 600));
                var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, cfg);
                int ore = seat * 3 + 1, rare = ore + 1;
                var map = d.View(seat).Layout;
                var ids = d.View(seat).Units.Where(c => c.Kind == Hull.Worker).Select(c => c.Id).ToArray();
                var facing = map.Outer(ore) ? 0 : SlotCount - 1;
                int step = facing == 0 ? 1 : -1;
                int edge = SlotCount - 1 - facing - step;
                d.StageReach(ids[0], map.PickupAt(rare, edge));
                for (int i = 1; i < SlotCount; i++)
                    d.StageReach(ids[i], map.PickupAt(ore, facing + i * step));
                Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Adjacent pickup opening");
                Order(d, seat, Maneuver.Train, Own(d, seat, Hull.Base).Id, (int)Hull.Worker);
                Advance(d, cfg.Duration(Hull.Worker));
                int spare = d.View(seat).Units.Single(c => c.Kind == Hull.Worker && !ids.Contains(c.Id)).Id;
                Order(d, seat, Maneuver.Gather, ids[0], rare);
                for (int i = 1; i < SlotCount; i++) Order(d, seat, Maneuver.Gather, ids[i], ore);
                var brain = Duel.TrialOpponent();
                void Check(bool available)
                {
                    var v = d.View(seat);
                    // Isolate this seam as the only source of fresh alloy.
                    for (int i = 0; i < v.Remaining.Length; i++)
                        if (i != ore) v.Remaining[i] = 0;
                    int attempts = 0;
                    brain(v, (owner, order) =>
                    {
                        if (order.Action != Maneuver.Gather || order.Unit != spare || order.X != ore) return false;
                        attempts++;
                        return d.Apply(owner, order);
                    });
                    Require(attempts == (available ? 1 : 0) && (Actor(d, seat, spare).NodeId == ore) == available,
                        $"Seat {seat} made {attempts} attempts with adjacent pickup available={available}");
                }
                Require(!d.Apply(seat, new Directive(Maneuver.Gather, spare, ore)), "Overlapping pickup accepted");
                Check(false);
                Until(d, cfg.GatherTicks + Rate, () => Actor(d, seat, ids[0]).State == Work.Return,
                    "Adjacent pickup did not start delivery");
                Require(!d.Apply(seat, new Directive(Maneuver.Gather, spare, ore)), "Return lost pickup reservation");
                Check(false);
                Order(d, seat, Maneuver.Stop, ids[0]);
                var exit = map.Exit(seat, true, 0);
                March(d, seat, ids[0], exit);
                Advance(d, cfg.ThinkTicks);
                // A patrol moving into the only free space claims it, too.
                var guard = Own(d, seat, Hull.Patrol);
                March(d, seat, guard.Id, map.PickupAt(ore, facing));
                Require(!d.Apply(seat, new Directive(Maneuver.Gather, spare, ore)), "Ignored patrol target");
                Check(false);
                Order(d, seat, Maneuver.Stop, guard.Id);
                Advance(d, cfg.ThinkTicks);
                Check(true);
            }
            Console.WriteLine("PASS both banks: adjacent pickup clearance, returning owner and reopened lane");
        }
    }
}
