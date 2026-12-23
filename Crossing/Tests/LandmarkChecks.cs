#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal bool OpenProjectStand(Hull kind, int x, int y) =>
            RidgeConvoy.Fits(CurrentPassages, kind, x, y) &&
            !units.Exists(u => TargetOverlap(kind, x, y, u.Kind, Round(u.X), Round(u.Y)));

        // Isolate a late-game road. Stage researched actors on legal ground.
        // Movement, occupation, grid allocation and all orders use the game.
        internal int StageLandmarkActor(int seat, Hull kind, int x, int y)
        {
            using var edit = new Scenario.Edit(this);
            if (RidgeStats.Mobile(kind))
            {
                if (!OpenProjectStand(kind, x, y))
                    throw new InvalidOperationException($"No clearance for {kind} at {x},{y}");
            }
            else
            {
                var site = new RidgeSite(0, seat, kind, x, y);
                if (!CurrentPassages.Fits(site) || units.Exists(c => OccupiesSite(site, c.Kind, c.X, c.Y)))
                    throw new InvalidOperationException($"Illegal {kind} fixture at {x},{y}");
            }
            var u = RidgeAdd(seat, kind, (x, y));
            if (!RidgeStats.Mobile(kind)) RefreshBuildings();
            return u.Id;
        }

        internal void StageProjectCharter(int seat, int branch)
        {
            using var edit = new Scenario.Edit(this);
            study[seat].Branch = branch;
        }
    }

    public static partial class DuelChecks
    {
        private static (Duel Game, int Unit, int Near, int Far, int Lot) ProjectRoad(
            int seat, Hull kind, Hull payload = Hull.Radiator, bool fog = false, bool river = false, bool solo = false)
        {
            bool custodians = kind == Hull.Procession;
            var map = RidgeMap.Generate(68231, false).WithFrontier(true, true)
                .WithWilds(RidgeMap.FeederVersion).WithCoast();
            var config = Preset((GridField("startAlloy"), 2000), (GridField("startRare"), 500),
                (GridField("fog"), fog ? 1 : 0), (GridField("weatherTicks"), 0));
            bool firstCU = (seat == 0) == custodians;
            var d = Scenario.Open(Arena.Ridge, firstCU ? Side.Custodians : Side.FarShore,
                firstCU ? Side.FarShore : Side.Custodians, config, solo, map, freePlacement: true, worldScale: false);
            Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Project readiness");
            Order(d, seat, Maneuver.Found, 0, (int)WorksAction.Commission);
            Advance(d, config.WorksSeat);
            Require(d.View(seat).HomeWorks.Online, "Commission project supply");
            d.StageProjectCharter(seat, seat + 1);
            int sign = seat == 0 ? -1 : 1;
            int x = OriginX + sign * (river ? 38000 : 150000);
            int y = river ? HighField : SouthY - 120000;
            Hull station = custodians ? Hull.Substation : Hull.Crane;
            int near = d.StageLandmarkActor(seat, station, x, y);
            int far = d.StageLandmarkActor(seat, station, OriginX + sign * 150000,
                SouthY - (custodians ? 198000 : 170000));
            int lot = custodians ? 0 : d.StageLandmarkActor(seat, payload, x + sign * (river ? -18000 : 18000), y);
            var gate = new RidgeSite(near, seat, station, x, y);
            var roads = d.View(seat).Layout;
            var p = Enumerable.Range(0, RidgeSite.ExitCount).Select(i => RidgeConvoy.Door(gate, kind, i))
                .First(a => (river || a.Y < y) && RidgeConvoy.Fits(roads, kind, a.X, a.Y));
            int unit = d.StageLandmarkActor(seat, kind, p.X, p.Y);
            return (d, unit, near, far, lot);
        }

        private static void ProjectOp(Duel d, int seat, int id, FieldOp op, int target = 0) =>
            Order(d, seat, Maneuver.Operate, id, (int)op, target);

        private static bool RejectProject(Duel d, int seat, int id, FieldOp op, int target = 0) =>
            !d.Apply(seat, new Directive(Maneuver.Operate, id, (int)op, target));

        private static void ConcourseCheck(int seat)
        {
            var (d, car, _, far, _) = ProjectRoad(seat, Hull.Procession);
            var start = Actor(d, seat, car);
            var substation = Actor(d, seat, far);
            int lane = start.Y - 8000;
            Require(!Go(d, seat, car, start.X, lane), "Parked concourse took a route");
            int worker = d.StageLandmarkActor(seat, Hull.Worker, start.X + 21000, start.Y);
            int hp = Actor(d, seat, worker).Maximum - 4;
            d.DamagePost(worker, hp);
            var before = d.View(seat);
            ProjectOp(d, seat, car, FieldOp.Service);
            var service = d.View(seat);
            Require(service.PowerDemand == before.PowerDemand + d.Config.TrainPower &&
                service.ComputeDemand == before.ComputeDemand + d.Config.TrainCompute, "Missing workshop demand");
            Advance(d, d.Config.RepairTicks - 1);
            Require(Actor(d, seat, worker).Health == hp && d.View(seat).Stock == before.Stock, "Early service");
            Order(d, seat, Maneuver.Reserve, 0, before.Stock);
            d.Step();
            Require(Actor(d, seat, car).Standby == Standby.Budget && d.View(seat).Stock == before.Stock &&
                Actor(d, seat, worker).Health == hp, "Procession spent the alloy reserve");
            Order(d, seat, Maneuver.Reserve, 0, 0);
            d.Step();
            Require(Actor(d, seat, worker).Health > hp && d.View(seat).Stock == before.Stock - d.Config.RepairCost,
                "Missing paid workshop service");
            Order(d, seat, Maneuver.Shelter, worker, car);
            Until(d, 180, () => d.View(seat).Residents.Any(r => r.Id == worker && r.Host == car),
                "Procession did not board a real worker");
            March(d, seat, car, (start.X, lane));
            Advance(d, 30);
            d.DamagePost(far, 0);
            d.Step();
            var parked = Actor(d, seat, car);
            var report = ShelterPacket(d, seat);
            Require(parked.Y < start.Y && parked.Y > lane && parked.Detail.Offline &&
                parked.Detail.Mode == FieldOp.None && parked.TargetY == parked.Y &&
                report.Units.Single(c => c.Id == car).Detail.Offline &&
                report.Residents.Any(r => r.Id == worker && r.Host == car) &&
                d.View(seat).ComputeDemand == before.ComputeDemand && RejectProject(d, seat, car, FieldOp.Service),
                "Disconnected Procession retained an order or demand");
            Order(d, seat, Maneuver.Evacuate, car, worker);
            Until(d, 120, () => d.View(seat).Units.Any(c => c.Id == worker), "Parked exits sealed");
            Require(!d.View(seat).Residents.Any(r => r.Id == worker) &&
                Actor(d, seat, worker).Health > hp, "Evacuation lost or duplicated the repaired worker");
            d.StageLandmarkActor(seat, Hull.Substation, substation.X, substation.Y);
            Advance(d, 12);
            Require(Actor(d, seat, car).Y == parked.Y, "Restoration replayed a stale order");
            ProjectOp(d, seat, car, FieldOp.Service);
            March(d, seat, car, (start.X, lane));
            Until(d, 480, () => Actor(d, seat, car).Y == lane, "Restored concourse did not march");
            ProjectOp(d, seat, car, FieldOp.StandDown);
            Require(d.View(seat).ComputeDemand == before.ComputeDemand, "Paid for a parked workshop");
        }

        private static void PartialLiftCheck(int seat)
        {
            var (d, id, _, far, lot) = ProjectRoad(seat, Hull.Mover);
            Require(RidgeActions.FarCooling(d.View(seat)) == 2, "Missing secondary cooling before packing");
            Require(RejectProject(d, seat, id, FieldOp.MoveShop, Own(d, seat, Hull.Base).Id),
                "Packed the founding plant");
            ProjectOp(d, seat, id, FieldOp.MoveShop, lot);
            Advance(d, 22);
            var pack = Actor(d, seat, id).Detail;
            Require(pack.Mode == FieldOp.Pack && pack.Load == 0 && Actor(d, seat, lot).Detail.Offline &&
                RidgeActions.FarCooling(d.View(seat)) == 1 &&
                (seat == 0 ? pack.Total < d.Config.Duration(Hull.Radiator) : pack.Total == d.Config.Duration(Hull.Radiator)),
                "Yard still running or Light Frames ignored");
            var crawler = Actor(d, seat, id);
            Require(!Go(d, seat, id, crawler.X, crawler.Y - 1000) && RejectProject(d, seat, id, FieldOp.MoveShop, lot),
                "An in-progress lift accepted another job");
            var end = Actor(d, seat, far);
            d.StageLandmarkActor(1 - seat, Hull.Worker, end.X + 11000, end.Y);
            d.Step();
            var reverse = Actor(d, seat, id).Detail;
            Require(reverse.Mode == FieldOp.Unload && reverse.Returning && reverse.Load == 0 &&
                Actor(d, seat, lot).Detail.Offline && reverse.Total == pack.Total - pack.Left,
                "Occupied landing failed to reverse elapsed work");
            Advance(d, reverse.Left - 1);
            Require(Actor(d, seat, lot).Detail.Offline && RidgeActions.FarCooling(d.View(seat)) == 1,
                "Last secondary yard restarted before unlatching");
            d.Step();
            Require(!Actor(d, seat, lot).Detail.Offline && RidgeActions.FarCooling(d.View(seat)) == 2 &&
                Actor(d, seat, id).Detail.Mode == FieldOp.None &&
                RejectProject(d, seat, id, FieldOp.MoveShop, lot), "Lost lift did not restore one shop");
        }

        private static FieldDetail DispatchShop(Duel d, int seat, int id, int lot)
        {
            var site = Actor(d, seat, lot);
            ProjectOp(d, seat, id, FieldOp.MoveShop, lot);
            Until(d, 600, () => Actor(d, seat, id).Detail.Load == lot, "No freight handoff");
            var v = ShelterPacket(d, seat);
            var load = Actor(d, seat, id).Detail;
            var owned = v.Units.Single(c => c.Id == id).Detail;
            Require(owned.Equals(load) && load.Payload == site.Kind && load.Health == site.Health && load.Maximum == site.Maximum &&
                RidgeActions.FarCooling(v) == 1 &&
                !v.Units.Any(c => c.Id == lot) && !v.Layout.Structures.Any(c => c.Id == lot) &&
                RidgeSiting.Count(v, site.Kind) == 1 && RidgeActions.PadReserved(v, new RidgeSite(site)) &&
                RidgeSiting.Probe(v, Own(d, seat, Hull.Worker).Id, Hull.Tower, site.X, site.Y) == "Reserved return pad." &&
                !d.Apply(seat, new Directive(Maneuver.PlaceTower, Own(d, seat, Hull.Worker).Id, site.X, site.Y)) &&
                RejectProject(d, seat, id, FieldOp.MoveShop, lot), "Detached shop duplicated its permit or lost its origin");
            if (!v.Config.Fog)
            {
                var seen = ShelterPacket(d, 1 - seat).Units.Single(c => c.Id == id).Detail;
                Require(seen.Mode == load.Mode && seen.Load == 1 && seen.Payload == site.Kind &&
                    seen.Target == 0 && seen.Partner == 0 && seen.Destination == 0 && seen.Health == 0 &&
                    seen.Maximum == 0 && seen.OriginX == 0 && seen.OriginY == 0,
                    "Exposed freight revealed its destination, origin, identity or condition");
            }
            return load;
        }

        private static void HouseTripCheck(int seat)
        {
            var (d, id, _, far, lot) = ProjectRoad(seat, Hull.Mover, Hull.Workshop);
            var home = Actor(d, seat, lot);
            Order(d, seat, Maneuver.Train, lot, (int)Hull.Thimble);
            Require(RejectProject(d, seat, id, FieldOp.MoveShop, lot), "Packed paid workshop jobs");
            Order(d, seat, Maneuver.CancelJob, lot, Actor(d, seat, lot).Jobs.Single().Id);
            d.DamagePost(lot, home.Health - 29);
            var dispatched = DispatchShop(d, seat, id, lot);
            Require(dispatched.Mode == FieldOp.Relocate, "Known safe route not used");
            Advance(d, 100);
            Order(d, seat, Maneuver.Stop, id);
            var stopped = Actor(d, seat, id);
            Require(stopped.Detail.Load == lot && stopped.Detail.Offline && stopped.RouteHeld &&
                RidgeActions.PadReserved(d.View(seat), new RidgeSite(home)), "Stop erased freight or reserved pad");
            March(d, seat, id, (stopped.X, stopped.Y - 1000));
            Advance(d, 60);
            Require(Actor(d, seat, id).Detail.Load == lot && !Actor(d, seat, id).Detail.Offline,
                "Manual detour discarded freight");
            ProjectOp(d, seat, id, FieldOp.Relocate, far);
            Until(d, 1000, () => Actor(d, seat, id).Detail.Mode == FieldOp.Unload, "No unloading");
            var opening = Actor(d, seat, id).Detail;
            Require(RejectProject(d, seat, id, FieldOp.Unload), "Unloading could be restarted");
            Advance(d, opening.Left - 1);
            Require(!d.View(seat).Units.Any(c => c.Id == lot), "Restored a shop early");
            d.Step();
            var end = Actor(d, seat, lot);
            var crane = Actor(d, seat, far);
            Require(end.Health == home.Health - 29 && !end.Detail.Offline && (end.X, end.Y) != (home.X, home.Y) &&
                RidgeActions.LiftReach(end.X, end.Y, crane.X, crane.Y) && Actor(d, seat, id).Detail.Load == 0 &&
                !RidgeActions.PadReserved(d.View(seat), new RidgeSite(home)) &&
                d.View(seat).Layout.Structures.Count(s => s.Id == lot) == 1, "Shop identity, damage or release");
        }

        private static void ReturnTripCheck(int seat)
        {
            var (d, id, near, far, lot) = ProjectRoad(seat, Hull.Mover);
            var origin = Actor(d, seat, lot);
            var start = Actor(d, seat, id);
            DispatchShop(d, seat, id, lot);
            Advance(d, 420);
            var receiver = Actor(d, seat, far);
            int attacker = d.StageLandmarkActor(1 - seat, Hull.Heavy, receiver.X + 16000, receiver.Y);
            d.DamagePost(far, 1);
            Order(d, 1 - seat, Maneuver.Attack, attacker, far);
            d.Step();
            var turn = Actor(d, seat, id);
            Require(!d.View(seat).Units.Any(c => c.Id == far) &&
                turn.Y < start.Y - 7000 && turn.Detail.Load == lot && turn.Detail.Mode == FieldOp.Return &&
                turn.Detail.Destination == near && !d.View(seat).Units.Any(c => c.Id == lot),
                "Lost landing teleported freight home or failed to return");
            Until(d, 1100, () => Actor(d, seat, id).Detail.Mode == FieldOp.Unload, "No return unloading");
            var landing = Actor(d, seat, id);
            Require(landing.Y > turn.Y && landing.Detail.Returning && landing.Detail.Load == lot, "No physical return");
            Advance(d, landing.Detail.Left);
            var end = Actor(d, seat, lot);
            Require((end.X, end.Y) == (origin.X, origin.Y) && !end.Detail.Offline &&
                RidgeSiting.Count(d.View(seat), end.Kind) == 1 && RejectProject(d, seat, id, FieldOp.MoveShop, lot),
                "Return required a far crane or allowed a fresh one-crane departure");
        }

        private static void FreightLossCheck(int seat)
        {
            var (d, id, near, far, lot) = ProjectRoad(seat, Hull.Mover, fog: true);
            var home = Actor(d, seat, lot);
            DispatchShop(d, seat, id, lot);
            Require(!ShelterPacket(d, 1 - seat).Units.Any(c => c.Id == id || c.Id == lot),
                "Unseen freight leaked to the other player");
            d.DamagePost(near, 0);
            d.DamagePost(far, 0);
            d.Step();
            var held = Actor(d, seat, id);
            Require(held.RouteHeld && held.Detail.Offline && held.Detail.Load == lot &&
                RejectProject(d, seat, id, FieldOp.Return), "Unattended cargo should hold and warn");
            int attacker = d.StageLandmarkActor(1 - seat, Hull.Heavy, held.X + 12000, held.Y);
            d.DamagePost(id, 1);
            Order(d, 1 - seat, Maneuver.Attack, attacker, id);
            d.Step();
            var v = d.View(seat);
            Require(!v.Units.Any(c => c.Id == lot || c.Id == id) && !RidgeActions.PadReserved(v, new RidgeSite(home)) &&
                RidgeSiting.Count(v, home.Kind) == 0, "Lost cargo duplicated a site or kept a permit");
        }

        private static void LocalRecoveryCheck(int seat)
        {
            var (d, id, near, _, lot) = ProjectRoad(seat, Hull.Mover);
            var crane = Actor(d, seat, near);
            ProjectOp(d, seat, id, FieldOp.MoveShop, lot);
            Advance(d, 24);
            d.DamagePost(near, 0);
            Advance(d, 48);
            var interrupted = Actor(d, seat, id);
            Require(interrupted.Detail.Offline && interrupted.RouteHeld && interrupted.Detail.Load == 0 &&
                interrupted.Detail.Left == 24 && Actor(d, seat, lot).Detail.Offline,
                "Missing local crane did not hold the partly folded yard");
            d.StageLandmarkActor(seat, Hull.Crane, crane.X, crane.Y);
            Advance(d, interrupted.Detail.Left);
            Require(!Actor(d, seat, lot).Detail.Offline && Actor(d, seat, id).Detail.Mode == FieldOp.None,
                "Replacement origin did not complete reversal");
            ProjectOp(d, seat, id, FieldOp.MoveShop, lot);
            Advance(d, 17);
            d.DamagePost(id, 0);
            Advance(d, 16);
            Require(Actor(d, seat, lot).Detail.Offline, "Lost mover restarted a partly folded yard immediately");
            // The roster retired the truck, but the active reverse lift
            // still owns its payload, pose and recovery countdown.
            var checkpoint=d.SaveState();
            var fork=Duel.RestoreState(checkpoint,d.Scale);
            Require(checkpoint.SequenceEqual(fork.SaveState()),"Lost the removed mover during a reverse lift");
            d.Step();
            fork.Step();
            Require(d.SaveState().SequenceEqual(fork.SaveState()),"Reversal diverged after restoring a retired mover");
            Require(!Actor(d, seat, lot).Detail.Offline && RidgeSiting.Count(d.View(seat), Hull.Radiator) == 1,
                "Predeparture mover loss destroyed the separately targetable yard");
        }

        private static void BlockedLandingCheck(int seat)
        {
            var (d, id, _, _, lot) = ProjectRoad(seat, Hull.Mover);
            var origin = new RidgeSite(Actor(d, seat, lot));
            DispatchShop(d, seat, id, lot);
            Until(d, 1000, () => Actor(d, seat, id).Detail.Mode == FieldOp.Unload, "No receiving hook");
            var landing = Actor(d, seat, id).Detail;
            Advance(d, landing.Left - 1);
            int worker = d.StageLandmarkActor(seat, Hull.Worker, landing.SurveyX, landing.SurveyY);
            d.Step();
            var waiting = Actor(d, seat, id);
            Require(waiting.Standby == Standby.NoLane && waiting.RouteHeld && waiting.Detail.Load == lot &&
                RidgeActions.PadReserved(d.View(seat), origin) && !d.View(seat).Units.Any(c => c.Id == lot),
                "An occupied pad swallowed a worker or duplicated a shop");
            d.DamagePost(worker, 0);
            d.Step();
            ProjectOp(d, seat, id, FieldOp.Unload);
            Advance(d, Actor(d, seat, id).Detail.Left);
            Require(!Actor(d, seat, lot).Detail.Offline && RidgeActions.FarCooling(d.View(seat)) == 2 &&
                !RidgeActions.PadReserved(d.View(seat), origin),
                "Clearing the landing failed to recover waiting cargo");
        }

        private static void FreightBridgeCheck(int seat)
        {
            var (d, id, _, _, lot) = ProjectRoad(seat, Hull.Mover, fog: true, river: true);
            DispatchShop(d, seat, id, lot);
            Order(d, seat, Maneuver.Stop, id);
            int other = 1 - seat;
            var chart = d.View(seat).Layout;
            Require(chart.CanBridge(2, HighField), "Empty pad persisted as an artificial physical wall");
            int rival = d.StageLandmarkActor(other, Hull.Worker, chart.Approach(2, other).X, HighField);
            int crew = d.StageLandmarkActor(seat, Hull.Worker, chart.Approach(2, seat).X, HighField);
            var order = new Directive(Maneuver.SiteBridge, crew, 2, HighField);
            CheckPermit(d, seat, order, false);
            int stock = d.View(other).Stock;
            CheckPermit(d, other, new Directive(Maneuver.SiteBridge, rival, 2, HighField), true);
            d.Step();
            Require(Actor(d, other, rival).Standby == Standby.NoLane && d.View(other).Stock == stock &&
                Actor(d, seat, id).Detail.Load == lot, "Hidden reservation failed at the physical handoff");
            d.DamagePost(id, 0);
            d.Step();
            CheckPermit(d, seat, order, true);
        }

        private static void RelocatedSurveyCheck(int seat)
        {
            var (d, id, _, _, lot) = ProjectRoad(seat, Hull.Mover, fog: true);
            var old = Actor(d, seat, lot);
            int rival = 1 - seat;
            int observer = d.StageLandmarkActor(rival, Hull.Worker, old.X + (seat == 0 ? -9600 : 9600), old.Y);
            d.Step();
            Require(d.View(rival).Layout.Structures.Any(s => s.Id == lot), "Observer missed original site");
            d.DamagePost(observer, 0);
            d.Step();
            DispatchShop(d, seat, id, lot);
            Until(d, 1400, () => Actor(d, seat, id).Detail.Load == 0, "Surveyed freight failed to arrive");
            var moved = Actor(d, seat, lot);
            var before = ShelterPacket(d, rival);
            Require(before.Layout.Structures.Single(s => s.Id == lot).Y == old.Y &&
                !before.Units.Any(c => c.Id == lot), "Unseen relocation changed a rival's memory");
            var gate = Enumerable.Range(0, RidgeSite.ExitCount).Select(new RidgeSite(moved).Exit)
                .First(p => d.OpenProjectStand(Hull.Worker, p.X, p.Y));
            d.StageLandmarkActor(rival, Hull.Worker, gate.X, gate.Y);
            d.Step();
            var known = ShelterPacket(d, rival).Layout.Structures.Single(s => s.Id == lot);
            Require((known.X, known.Y) == (moved.X, moved.Y), "Seeing a new address retained an obsolete wall");
        }

        public static void LandmarkChecks()
        {
            FreightProfiles();
            for (int seat = 0; seat < 2; seat++)
            {
                ConcourseCheck(seat);
                PartialLiftCheck(seat);
                HouseTripCheck(seat);
                ReturnTripCheck(seat);
                FreightLossCheck(seat);
                LocalRecoveryCheck(seat);
                BlockedLandingCheck(seat);
                FreightBridgeCheck(seat);
                RelocatedSurveyCheck(seat);
                Console.WriteLine($"PASS landmark road {seat}, service, evacuation, contested packing, private freight, " +
                    "detour, damaged arrival, return, loss, local recovery, blocked landing and bridge reservation");
            }
        }
    }
}
