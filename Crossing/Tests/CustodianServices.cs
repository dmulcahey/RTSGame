#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Funded fixtures isolate the field operations. A separate construction
        // test uses the site, queue, study, price and deployment order paths.
        internal int CivicFixture(int seat, Hull kind, int x, int y, int hits = 0)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            var __semanticResult = CivicFixtureSemanticCore(seat, kind, x, y, hits);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.CivicFixturePreparation(tick, cursor, sha, seat, kind, x, y, hits, __semanticResult));
            return __semanticResult;
        }

        private int CivicFixtureSemanticCore(int seat, Hull kind, int x, int y, int hits = 0)
        {
            using var edit = new Scenario.Edit(this);
            bool building = RidgeDesigns.Building(kind);
            if (building && !CurrentPassages.Fits(new RidgeSite(0, seat, kind, x, y, scale:Scale)))
                throw new Exception($"Invalid civic fixture {kind} at {x},{y}");
            var actor = RidgeAdd(seat, kind, (x, y));
            if (RidgeStanding.Armed(kind)) actor.Fire = FirePolicy.Hold;
            if (!building && !RidgeOpen(actor, x, y))
                throw new Exception($"Obstructed civic fixture {kind} at {x},{y}");
            if (hits > 0)
            {
                actor.Health = hits;
                CrewDamage(actor);
            }
            if (building) RefreshBuildings();
            return actor.Id;
        }

        internal (bool Running, int Partner) CivicCircuit(int id)
        {
            var clinic = Find(id)!;
            return (GridRuns(clinic) && !clinic.Detail.Offline, clinic.Detail.Partner);
        }

        internal (int Id, int X, int Y) BlockCivicPost(int id)
        {
            using var edit = new Scenario.Edit(this);
            var host = Find(id)!;
            var passenger = host.Room!.Guests[0].Crew;
            (int Id, int X, int Y) first = default;
            for (int i = 0; i < RidgeSite.ExitCount; i++)
            {
                var p = SiteExit(host, i, passenger.Kind);
                // The post tests actual vehicle footprints at the exit.
                // A mobile planning radius can overlap an open door.
                if (!GroundDoorOpen(host, passenger, passenger.Kind, p, false)) continue;
                int blocker = RidgeAdd(host.Seat, Hull.Worker, p).Id;
                if (first.Id == 0) first = (blocker, p.X, p.Y);
            }
            if (ReleaseDoor(host, passenger, passenger.Kind, false, out var escape))
                throw new InvalidOperationException($"Evacuation still has a free door {escape}");
            return first;
        }
    }

    public static partial class DuelChecks
    {
        private const string CivicServicesCase = "RIDGE_ROLES.DuelChecks.CustodianServices";

        private static RidgeMap CivicOpening(RidgeMap survey, string name) =>
            Scenario.Situation.DepositSurvey(survey, $"civic-{name}", $"{CivicServicesCase}/{name}");

        public static void CustodianServices()
        {
            var cfg = Preset((GridField("startAlloy"), 2000), (GridField("startRare"), 100),
                (GridField("basePower"), 2), (GridField("depotPower"), 2), (GridField("clinicPower"), 2),
                (GridField("worksSeat"), 30), (GridField("worksBuild"), 30), (GridField("towerPower"), 2),
                (GridField("Worker.hp"), 60), (GridField("weatherTicks"), 0),
                (GridField("Ward.hp"), 60), (GridField("Heavy.damage"), 48),
                (GridField("repairAmount"), 96), (GridField("repairTicks"), 3),
                (GridField("veteranKills"), 1), (GridField("veteranWork"), 1),
                (GridField("captureTicks"), 6), (GridField("coverGuard"), 20),
                (GridField("doctrine.ticks"), 30), (GridField("doctrine.requiredAlloy"), 0),
                (GridField("doctrine.requiredRare"), 0), (GridField("deployTicks"), 0),
                (GridField("Clinic.ticks"), 30), (GridField("Hall.ticks"), 30),
                (GridField("Cradle.ticks"), 30), (GridField("Ward.ticks"), 30), (GridField("Bailiff.ticks"), 30));
            // As in ReachOrders, both seats here offer an independent
            // plant through the automatic placement command.
            var district = RidgeMap.Generate(119, true);
            foreach (int seat in new[] { 0, 1 })
            {
                var board = RidgeMap.Generate(ProjectSeed, seat != 0);
                string side = seat == 0 ? "west" : "east";
                // Freeze private geometry for each genuine control. The compact East
                // branches use the same retained field with their original rules.
                RidgeMap Field(string name) => CivicOpening(board, seat == 0 ? $"west-{name}" : "east-field");
                Duel Start(RidgeMap map)
                {
                    var d = Scenario.Open(Arena.Ridge, seat == 0 ? Side.Custodians : Side.FarShore,
                        Side.FarShore, cfg, false, map);
                    Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Civic readiness");
                    return d;
                }
                foreach (bool independent in new[] { false, true })
                {
                    string mode = independent ? "independent" : "household";
                    CivicBuilders(Start(CivicOpening(district, $"{side}-builders-{mode}")), seat, independent);
                }
                CivicPriority(Field("priority"), seat);
                CivicPower(Start(Field("power-1")), seat, 1);
                CivicPower(Start(Field("power-2")), seat, 2);
                CivicSharing(Start(CivicOpening(InvestmentGround(seat, Side.FarShore), $"{side}-sharing")), seat);
                CivicReserve(Start(Field("reserve-clinic")), seat, Hull.Clinic);
                CivicReserve(Start(Field("reserve-ward")), seat, Hull.Ward);
                CivicWard(Start(Field("ward")), seat);
                CivicCradle(Start(Field("cradle")), seat);
                CivicBailiff(Start(Field("bailiff")), seat);
                CivicHallExit(Start(Field("hall-exit")), seat);
                Console.WriteLine($"PASS Custodians seat {seat} — sites, household supply, charters, shifts, triage, recovery and transfer");
            }
        }

        // Mobile fixtures only need the units' physical footprints on
        // the occupied survey. Start the search at the assigned home.
        private static (int X,int Y) CivicUnitGround(Duel game,int seat,params (Hull Kind,int DX)[] units)
        {
            var home=Own(game,seat,Hull.Base);
            var map=game.View(seat).Layout;
            foreach(var (x,y) in SurveyStands(map,(home.X,home.Y)))
                if(units.All(u=>game.OpenProjectStand(u.Kind,x+u.DX,y))) return (x,y);
            throw new InvalidOperationException($"No open ground on {map.Code} for seat {seat}: {string.Join(", ",units)}");
        }

        // Check mobile clearance on the actual operating area. Test each
        // intended building separately against the surveyed foundations.
        private static (int X, int Y) CivicGround(DuelView v, int halfX, int halfY,
            params (Hull Kind, int DX, int DY)[] sites) =>
            CivicGroundHint(v, halfX, halfY, sites) ??
                throw new InvalidOperationException($"No open service block on {v.Layout.Code} seat {v.Seat} for {string.Join(", ", sites)}");

        private static (int X, int Y)? CivicGroundHint(DuelView v, int halfX, int halfY,
            (Hull Kind, int DX, int DY)[] sites)
        {
            var m = v.Layout;
            foreach (var (x, y) in m.MainlandSites(v.HomePad))
            {
                var work = new RidgeSite(-999, v.Seat, Hull.Worker, x, y, halfX, halfY, scale:m.Scale);
                if (!m.SiteObstaclesClear(work) ||
                    !m.GroundBox(x, y, halfX, halfY, m.TurnGrade(Hull.Worker))) continue;
                if (sites.All(p => RidgeStats.Mobile(p.Kind)
                    ? RidgeConvoy.Fits(m, p.Kind, x + p.DX, y + p.DY)
                    : m.Fits(new RidgeSite(0, v.Seat, p.Kind, x + p.DX, y + p.DY, scale:m.Scale))))
                    return (x, y);
            }
            return null;
        }

        // The GUI report omits unknown occupants. Fixtures need the authoritative
        // layer, and each later footprint must fit beside the proposed earlier sites.
        private static (int X, int Y) CivicFixtureGround(Duel game, int seat, int halfX, int halfY,
            (Hull Kind, int DX, int DY)[] positions, Func<RidgeMap, int, int, bool>? access = null)
        {
            var view = game.View(seat);
            var occupied = game.OccupiedFixtureGround;
            var positionsToCheck = occupied.MainlandSites(view.HomePad);
            // A visible block is only an ordering hint. The exact occupied
            // site and work-face checks decide whether a fixture is possible.
            if (CivicGroundHint(view, halfX, halfY, positions) is { } preferred)
            {
                const int nearbyRadius = 4 * RidgeMap.ReliefPitch;
                positionsToCheck = SurveyStands(occupied, preferred)
                    .TakeWhile(p => Math.Max(Math.Abs(p.X - preferred.X), Math.Abs(p.Y - preferred.Y)) <= nearbyRadius)
                    .Concat(positionsToCheck);
            }
            foreach (var (x, y) in positionsToCheck)
            {
                var sites = positions.Where(p => RidgeDesigns.Building(p.Kind))
                    .Select(p => new RidgeSite(0, seat, p.Kind, x + p.DX, y + p.DY, scale: occupied.Scale))
                    .ToArray();
                if (!sites.All(occupied.Fits)) continue;
                var layer = occupied;
                bool valid = true;
                foreach (var site in sites)
                {
                    if (!layer.Fits(site)) { valid = false; break; }
                    layer = layer.WithSites(layer.Structures.Append(site).ToArray(), layer.Supports);
                }
                if (valid && positions.Where(p => RidgeStats.Mobile(p.Kind)).All(p =>
                        game.OpenProjectStand(p.Kind, x + p.DX, y + p.DY) &&
                        RidgeConvoy.Fits(layer, p.Kind, x + p.DX, y + p.DY)) &&
                    (access == null || access(layer, x, y))) return (x, y);
            }
            throw new InvalidOperationException($"No occupied civic fixture in district {view.HomePad} on {occupied.Code} seat {seat}");
        }

        private static bool CivicStands(Duel game, RidgeMap layer, params (Hull Kind, (int X, int Y) Point)[] actors)
        {
            for (int i = 0; i < actors.Length; i++)
            {
                var a = actors[i];
                if (!game.OpenProjectStand(a.Kind, a.Point.X, a.Point.Y) ||
                    !RidgeConvoy.Fits(layer, a.Kind, a.Point.X, a.Point.Y)) return false;
                for (int j = 0; j < i; j++)
                {
                    var b = actors[j];
                    if (Duel.TargetOverlap(a.Kind, a.Point.X, a.Point.Y, b.Kind, b.Point.X, b.Point.Y, layer.Scale))
                        return false;
                }
            }
            return true;
        }

        private static void CivicAction(Duel d, int seat, int id, FieldOp action, int target = 0, bool accept = true)
        {
            var v = d.View(seat);
            var actor = v.Units.Single(a => a.Id == id);
            string reason = RidgeActions.Need(v, actor, action, target);
            Require((reason.Length == 0) == accept, $"Civic preview {action} at {id}/{target}: {reason}");
            if (accept) Require(RidgeActions.Options(v, actor).Contains(action), $"Hidden civic action {action}");
            var order = new Directive(Maneuver.Operate, id, (int)action, target);
            Require(!d.Apply(1 - seat, order) && d.Apply(seat, order) == accept, $"Civic authority {action} {id}/{target}");
        }

        private static void CivicBuilders(Duel d, int seat, bool independent)
        {
            var cfg = d.Config;
            int worker = Own(d, seat, Hull.Worker).Id;
            Require(RidgeSiting.Ready(d.View(seat), worker, Hull.Clinic).Length > 0 &&
                RidgeSiting.Ready(d.View(seat), worker, Hull.Hall).Length > 0, "Service sites before commissioning");
            string predicate = $"{nameof(CivicBuilders)}/seat-{seat}/{(independent ? "independent" : "household")}";
            using var gameplay = Scenario.TimedGameplay(d, predicate);
            int transition = RidgeActions.HouseholdTransition(cfg, 0);
            Require(RidgeActions.HouseholdDemand(cfg, transition - 1) == cfg.WorksReserve &&
                RidgeActions.HouseholdDemand(cfg, transition) < cfg.WorksReserve &&
                RidgeActions.HouseholdDemand(cfg, RidgeActions.HouseholdTransition(cfg, transition)) == cfg.WorksReserve,
                "Adoption forecast or baseline");
            if (independent)
            {
                var view = d.View(seat);
                Require(CampusReport.TryDestination(view, worker, false, out int bx, out int by) &&
                    CampusReport.Preview(view, worker, bx, by).Length == 0, "No independent service site");
                var lot = (X:bx, Y:by);
                d.StageReach(worker, CampusReport.DoorAt(view.Layout, Side.Custodians, lot.X, lot.Y));
                int price = d.View(seat).Stock;
                Order(d, seat, Maneuver.SiteWorks, worker, lot.X, lot.Y);
                Advance(d, cfg.WorksBuild);
                Require(d.View(seat).HomeWorks.Phase == SitePhase.Isolated &&
                    d.View(seat).Stock == price - cfg.WorksBuildPrice && d.View(seat).PowerDemand == 0,
                    "Independent opening inherited civic obligations");
            }
            else
            {
                Order(d, seat, Maneuver.Found, 0, (int)WorksAction.Commission);
                Advance(d, cfg.WorksSeat);
            }
            var openingPhase = d.View(seat).HomeWorks.Phase;
            var (x, y) = CivicFixtureGround(d, seat, 25000, 27000,
                new[] { (Hull.Hall, 14000, 0), (Hull.Clinic, -16000, 0) });
            int Build(Hull kind, int bx)
            {
                var land = d.View(seat).Layout;
                var lot = new RidgeSite(0, seat, kind, bx, y, scale: land.Scale);
                var face = RidgeSiting.WorkFaces(land, lot)
                    .First(p => d.OpenForStage(worker, p.X, p.Y));
                d.StageReach(worker, face);
                var view = d.View(seat);
                string reason = RidgeSiting.Probe(view, worker, kind, bx, y);
                Require(reason.Length == 0, "Civic build " + reason);
                Order(d, seat, kind == Hull.Clinic ? Maneuver.PlaceClinic : Maneuver.PlaceHall, worker, bx, y);
                Until(d, 80, () => d.View(seat).Units.Any(c => c.Kind == kind && c.BuildTicks == 0), "Civic build " + kind);
                Require(d.View(seat).Stock == view.Stock - cfg.Price(kind), "Civic building quote");
                return Own(d, seat, kind).Id;
            }
            if (seat == 0) Build(Hull.Clinic, x - 16000);
            int hall = Build(Hull.Hall, x + 14000);
            if (seat != 0)
            {
                Require(!d.Apply(seat, new Directive(Maneuver.Train, hall, (int)Hull.Ward)), "Ward without a clinic");
                Build(Hull.Clinic, x - 16000);
            }
            // Park the builder near the original dispatch area using the occupied ground.
            // The chosen stand must leave the actual product doors available.
            var roles = new[] { Hull.Ward, Hull.Cradle, Hull.Bailiff };
            var hallSite = new RidgeSite(Actor(d, seat, hall));
            var doors = roles.SelectMany(role => Enumerable.Range(0, RidgeSite.ExitCount)
                .Select(i => (Kind: role, Point: RidgeConvoy.Door(hallSite, role, i)))).ToArray();
            var occupied = d.OccupiedFixtureGround;
            var preferred = (X: x, Y: y - 25000);
            const int parkingRadius = 4 * RidgeMap.ReliefPitch;
            var parking = SurveyStands(occupied, preferred)
                .TakeWhile(p => Math.Max(Math.Abs(p.X - preferred.X), Math.Abs(p.Y - preferred.Y)) <= parkingRadius)
                .First(p => d.OpenForStage(worker, p.X, p.Y) && doors.All(door =>
                    !Duel.TargetOverlap(Hull.Worker, p.X, p.Y, door.Kind, door.Point.X, door.Point.Y, occupied.Scale)));
            d.StageReach(worker, parking);
            foreach (var role in roles)
            {
                int paid = d.View(seat).Stock;
                Order(d, seat, Maneuver.Train, hall, (int)role);
                Until(d, 100, () => d.View(seat).Units.Any(c => c.Kind == role), "Dispatch from hall " + role);
                var crew = Own(d, seat, role);
                Require(ShelterPacket(d, seat).Stock == paid - cfg.Price(role) && crew.Crew.Originals == CrewInfo.Size &&
                    RidgeConvoy.Fits(d.View(seat).Layout, role, crew.X, crew.Y), "Unpaid, unstaffed or blocked output " + role);
            }
            var viewAfterDispatch = d.View(seat);
            Scenario.ObserveOutcome(predicate, new {
                Independent = openingPhase == SitePhase.Isolated, Hall = hall,
                Clinic = Own(d, seat, Hull.Clinic).Id,
                Crews = viewAfterDispatch.Units.Count(c => c.Seat == seat &&
                    (c.Kind == Hull.Ward || c.Kind == Hull.Cradle || c.Kind == Hull.Bailiff) && c.Crew.Originals == CrewInfo.Size)
            }, CivicServicesCase);
        }

        private static void CivicPriority(RidgeMap board, int seat)
        {
            var cfg = Preset((GridField("basePower"), 2), (GridField("depotPower"), 2),
                (GridField("worksPower"), 1), (GridField("worksReserve"), 3),
                (GridField("worksHP"), 50), (GridField("Heavy.damage"), 48), (GridField("siege"), 200),
                (GridField("clinicPower"), 2), (GridField("trainPower"), 2), (GridField("worksSeat"), 30));
            var d = Scenario.Open(Arena.Ridge, seat == 0 ? Side.Custodians : Side.FarShore,
                Side.FarShore, cfg, false, board);
            Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Civic priority readiness");
            var (x, y) = CivicFixtureGround(d, seat, 28000, 18000,
                new[] { (Hull.Depot, 0, 21000), (Hull.Clinic, 0, 0), (Hull.Heavy, 25000, 0) });
            string predicate = $"{nameof(CivicPriority)}/seat-{seat}";
            using var gameplay = Scenario.TimedGameplay(d, predicate);
            Order(d, seat, Maneuver.Found, 0, (int)WorksAction.Commission);
            Advance(d, cfg.WorksSeat + 4);
            Require(d.View(seat).HomeWorks.Arrears == 4, "Underpowered homes accrued no arrears");
            int depot = d.CivicFixture(seat, Hull.Depot, x, y + 21000);
            int site = d.CivicFixture(seat, Hull.Clinic, x, y);
            int hq = Own(d, seat, Hull.Base).Id;
            Order(d, seat, Maneuver.Train, hq, (int)Hull.Worker);
            Advance(d, 4);
            var paid = ShelterPacket(d, seat);
            Require(paid.PowerDemand > paid.PowerSupply && paid.PowerSupply == paid.PowerUsed &&
                paid.HomeWorks.Arrears == 0 && Actor(d, seat, hq).GridHeld == 0 && Actor(d, seat, site).GridHeld != 0,
                "Denied clinic demand became residential debt or stole emergency capacity");
            d.StrikeSite(depot);
            d.Step();
            Require(d.View(seat).HomeWorks.Arrears == 1, "Destroyed depot still served households");
            var works = d.View(seat).HomeWorks;
            var door = works.CrewGoal(board, seat, Side.Custodians, WorksAction.Rebuild);
            int gun = d.CivicFixture(1 - seat, Hull.Heavy, door.X, door.Y);
            Order(d, 1 - seat, Maneuver.Found, gun, (int)WorksAction.Attack);
            d.Step();
            var disabled = ShelterPacket(d, seat).HomeWorks;
            Require(disabled.Phase == SitePhase.Disabled && disabled.Arrears == 1, "Shutdown erased civic arrears");
            d.StageReach(gun, (x + 25000, y));
            int worker = Own(d, seat, Hull.Worker).Id;
            d.StageReach(worker, door);
            Order(d, seat, Maneuver.Found, worker, (int)WorksAction.Rebuild);
            Advance(d, cfg.WorksSeat);
            var rebuilt = ShelterPacket(d, seat).HomeWorks;
            Require(rebuilt.Online && rebuilt.Arrears == 1 && rebuilt.Rack == works.Rack,
                "Reconnecting reset debt or stock");
            d.CivicFixture(seat, Hull.Depot, x, y + 21000);
            d.Step();
            Require(d.View(seat).HomeWorks.Arrears == 0, "Restored depot failed to repay outstanding demand");
            Scenario.ObserveOutcome(predicate, new {
                LostDebt = disabled.Arrears, RebuiltDebt = rebuilt.Arrears, FinalDebt = d.View(seat).HomeWorks.Arrears, rebuilt.Online
            }, CivicServicesCase);
        }

        private static void CivicPower(Duel d, int seat, int branch)
        {
            var cfg = d.Config;
            int worker = Own(d, seat, Hull.Worker).Id;
            var positions = new[] { (Hull.Clinic, -12500, 0), (Hull.Depot, 0, 21000),
                (Hull.Scout, -25500, -4000),
                branch == 1 ? (Hull.Clinic, 12500, 0) : (Hull.Tower, 15000, 0) };
            var (x, y) = CivicFixtureGround(d, seat, 28000, 18000, positions, (layer, bx, by) =>
            {
                var face = new RidgeSite(0, seat, Hull.Clinic, bx - 12500, by, scale: layer.Scale).Approach(0);
                var patient = (X: bx - 12500, Y: by - 12500);
                var restart = (X: face.X + 4200, Y: face.Y + Math.Sign(face.Y - by) * 3500);
                bool InitialStand((int X, int Y) p) => d.OpenForStage(worker, p.X, p.Y) &&
                    RidgeConvoy.Fits(layer, Hull.Worker, p.X, p.Y);
                if (!InitialStand(face) || !InitialStand(patient) ||
                    Duel.TargetOverlap(Hull.Worker, face.X, face.Y, Hull.Worker, patient.X, patient.Y, layer.Scale))
                    return false;
                // The patient stays while the same operator moves. For branch 2 the
                // Tower has already been destroyed before this second approach.
                var afterOutage = branch == 1 ? layer : layer.WithSites(layer.Structures
                    .Where(s => s.Kind != Hull.Tower || s.X != bx + 15000 || s.Y != by).ToArray(), layer.Supports);
                return d.OpenForStage(worker, restart.X, restart.Y) &&
                    RidgeConvoy.Fits(afterOutage, Hull.Worker, restart.X, restart.Y) &&
                    !Duel.TargetOverlap(Hull.Worker, restart.X, restart.Y, Hull.Worker, patient.X, patient.Y, layer.Scale);
            });
            int first = x - 12500;
            int site = d.CivicFixture(seat, Hull.Clinic, first, y);
            int donor = branch == 1 ? d.CivicFixture(seat, Hull.Clinic, x + 12500, y) : 0;
            int depot = d.CivicFixture(seat, Hull.Depot, x, y + 21000);
            var stand = new RidgeSite(Actor(d, seat, site)).Approach(0);
            d.StageReach(worker, stand);
            int patient = d.CivicFixture(seat, Hull.Worker, first, y - 12500, 30);
            d.CivicFixture(1 - seat, Hull.Scout, x - 25500, y - 4000);
            int rare = d.View(seat).Rare;
            string predicate = $"{nameof(CivicPower)}/seat-{seat}/{branch}";
            using var gameplay = Scenario.TimedGameplay(d, predicate);
            Order(d, seat, Maneuver.Research, depot, branch);
            Advance(d, 30);
            var v = ShelterPacket(d, seat);
            Require(v.Doctrine == branch && v.Rare == rare - cfg.ProjectRare(branch) &&
                !d.Apply(seat, new Directive(Maneuver.Research, depot, 3 - branch)), "Charter payment or exclusivity");
            Advance(d, 8);
            var store = Actor(d, seat, site).Detail.Charge;
            Require(store == (branch == 1 ? 0 : 8 * cfg.ClinicPower), "Incorrect surplus storage");
            for (int n = 0; n < 5; n++) Require(Actor(d, seat, site).Detail.Charge == store, "Preview minted energy");
            CivicAction(d, seat, site, FieldOp.Service, patient + 10000, false);
            CivicAction(d, seat, site, FieldOp.Service, worker);
            if (branch == 1)
            {
                var predicted = ShelterPacket(d, seat).Units.Single(c => c.Id == donor);
                Require(predicted.Detail.Partner == site && predicted.Detail.Offline && predicted.GridHeld != 0 &&
                    Actor(d, 1 - seat, site).Detail.Partner == 0, "Borrower forecast leaked or missed a just-issued order");
            }
            CivicAction(d, seat, site, FieldOp.Service, worker, false);
            if (donor != 0) CivicAction(d, seat, donor, FieldOp.Service, worker, false);
            int tower = branch == 2 ? d.CivicFixture(seat, Hull.Tower, x + 15000, y) : 0;
            int stock = d.View(seat).Stock;
            Advance(d, cfg.RepairTicks);
            var active = Actor(d, seat, site);
            Require(active.Detail.Mode == FieldOp.Treat && active.Detail.Deployed && !active.Detail.Offline &&
                active.Detail.Target == worker && Actor(d, seat, worker).Detail.Target == site &&
                Actor(d, seat, patient).Health == 30 && d.View(seat).Stock == stock, "Shift failed or paid early");
            var seen = ShelterPacket(d, 1 - seat).Units.Single(c => c.Id == site).Detail;
            Require(seen.Target == 0 && seen.Left == 0 && seen.Partner == 0 && seen.Charge == 0,
                "Opponent learned a staffing identity or local circuit");
            if (branch == 1)
            {
                var peer = Actor(d, seat, donor);
                Require(peer.Detail.Partner == site && active.Detail.Partner == donor && peer.GridHeld != 0 &&
                    active.Detail.Charge + peer.Detail.Charge == 0, "Mutual aid circuit or duplicate storage");
            }
            else Require(active.Detail.Charge == store - cfg.RepairTicks * cfg.ClinicPower,
                "Local reserve did not debit the exact shortfall");
            Advance(d, cfg.RepairTicks);
            v = ShelterPacket(d, seat);
            Require(v.Stock == stock - cfg.RepairCost && Actor(d, seat, patient).Health == cfg.Hits(Hull.Worker) &&
                Actor(d, seat, patient).Crew.Replacements > 0 && Actor(d, seat, worker).Crew.Credits == 1 &&
                v.PowerUsed <= v.PowerSupply && v.PowerUsed <= v.PowerDemand, "Treatment accounting");
            CivicAction(d, seat, site, FieldOp.Repair);
            d.DamagePost(patient, cfg.Hits(Hull.Worker) - 2);
            if (branch == 1) d.StrikeSite(depot);
            Advance(d, 4);
            var paused = Actor(d, seat, site);
            Require(paused.Detail.Offline && paused.GridHeld != 0 && paused.Detail.Charge == 0 &&
                paused.Detail.Partner == 0 && d.View(seat).Doctrine == branch, "Outage, debt or charter retention");
            Advance(d, 3);
            Require(Actor(d, seat, site).Detail.Left == paused.Detail.Left && d.View(seat).Stock == v.Stock,
                "Unpowered clinic progressed");
            if (branch == 1) d.CivicFixture(seat, Hull.Depot, x, y + 21000);
            else d.StrikeSite(tower);
            Advance(d, paused.Detail.Left + cfg.RepairTicks);
            Require(Actor(d, seat, patient).Health == cfg.Hits(Hull.Worker) && d.View(seat).Stock == v.Stock - cfg.RepairCost,
                "Repair shift did not recover");
            CivicAction(d, seat, site, FieldOp.StandDown);
            if (branch == 1)
                Require(Actor(d, seat, donor).Detail.Partner == 0 && !Actor(d, seat, donor).Detail.Offline,
                    "Unstaffed shift retained a partner in the next grid forecast");
            Require(Actor(d, seat, worker).Detail.Mode == FieldOp.None, "Operator remained double-booked");
            d.StageReach(worker, (stand.X + 4200, stand.Y + Math.Sign(stand.Y - y) * 3500));
            CivicAction(d, seat, site, FieldOp.Service, worker);
            Require(Actor(d, seat, worker).State == Work.Move && Actor(d, seat, site).Detail.Left == cfg.RepairTicks,
                "No physical approach");
            Order(d, seat, Maneuver.Stop, worker);
            Require(Actor(d, seat, site).Detail.Target == 0, "Operator stop leaked a shift");
            CivicAction(d, seat, site, FieldOp.Service, worker);
            Until(d, 190, () => Actor(d, seat, site).Detail.Deployed, "Operator failed to reach a real shift");
            d.StrikeSite(site);
            d.Step();
            Require(Actor(d, seat, worker).Detail.Mode == FieldOp.None, "Dead clinic stranded its crew");
            int replacement = d.CivicFixture(seat, Hull.Clinic, first, y);
            Require(Actor(d, seat, replacement).Detail.Charge == 0 && d.View(seat).Doctrine == branch,
                "Rebuilt clinic inherited stored power");
            Scenario.ObserveOutcome(predicate, new {
                Doctrine = d.View(seat).Doctrine, BeforeCharge = store, ClinicPower = cfg.ClinicPower,
                ReplacementCharge = Actor(d, seat, replacement).Detail.Charge
            }, CivicServicesCase);
        }

        private static void CivicSharing(Duel d, int seat)
        {
            var (x, y) = CivicFixtureGround(d, seat, 32000, 18000,
                new[] { (Hull.Clinic, -24000, 0), (Hull.Clinic, 24000, 0), (Hull.Clinic, 0, 0),
                    (Hull.Depot, -10000, 21000), (Hull.Depot, 10000, 21000) },
                (layer, bx, by) => CivicStands(d, layer,
                    (Hull.Worker, new RidgeSite(0, seat, Hull.Clinic, bx - 24000, by, scale: layer.Scale).Approach(0)),
                    (Hull.Worker, new RidgeSite(0, seat, Hull.Clinic, bx + 24000, by, scale: layer.Scale).Approach(0))));
            // Two active clinics cannot spend the same donor circuit. The
            // outer pair are too far apart to lend after the middle one falls.
            int a = d.CivicFixture(seat, Hull.Clinic, x - 24000, y);
            int b = d.CivicFixture(seat, Hull.Clinic, x + 24000, y);
            int link = d.CivicFixture(seat, Hull.Clinic, x, y);
            int lab = d.CivicFixture(seat, Hull.Depot, x - 10000, y + 21000);
            int power = d.CivicFixture(seat, Hull.Depot, x + 10000, y + 21000);
            string predicate = $"{nameof(CivicSharing)}/seat-{seat}";
            using var gameplay = Scenario.TimedGameplay(d, predicate);
            Order(d, seat, Maneuver.Research, lab, 1);
            Advance(d, 30);
            int operatorId = 0;
            foreach (int site in new[] { a, b })
            {
                var stand = new RidgeSite(Actor(d, seat, site)).Approach(0);
                operatorId = d.CivicFixture(seat, Hull.Worker, stand.X, stand.Y);
                CivicAction(d, seat, site, FieldOp.Service, operatorId);
            }
            var preview = ShelterPacket(d, seat);
            Require(preview.Units.Single(c => c.Id == a).Detail.Partner == link &&
                preview.Units.Single(c => c.Id == b).Detail.Offline &&
                preview.Units.Single(c => c.Id == link).Detail.Partner == a &&
                preview.PowerDemand == 5 * d.Config.ClinicPower && preview.PowerUsed == 3 * d.Config.ClinicPower,
                "One donated circuit reached more than one borrower");
            d.Step();
            Require(d.CivicCircuit(a) == (true, link) && d.CivicCircuit(b) == (false, 0) &&
                d.CivicCircuit(link) == (false, a), "Simulation disagreed with the grid preview");
            CivicAction(d, seat, a, FieldOp.StandDown);
            Require(Actor(d, seat, b).Detail.Partner == link && d.CivicCircuit(b) == (false, 0),
                "Reassignment mutated the last authoritative tick");
            d.Step();
            Require(d.CivicCircuit(b) == (true, link), "Freed donor could not serve a waiting clinic");
            d.StrikeSite(link);
            d.StrikeSite(power);
            d.Step();
            Require(d.CivicCircuit(b) == (false, 0) && d.CivicCircuit(a) == (true, 0),
                "Disconnected clinics exchanged capacity");
            d.StrikeSite(operatorId);
            d.Step();
            Require(Actor(d, seat, b).Detail.Mode == FieldOp.None && d.CivicCircuit(b) == (true, 0),
                "Lost shift operator kept reserving power");
            var freed = d.CivicCircuit(b);
            Scenario.ObserveOutcome(predicate, new { freed.Partner, Online = freed.Running,
                Mode = Actor(d, seat, b).Detail.Mode.ToString() }, CivicServicesCase);
        }

        private static void CivicShot(Duel d, int attackerSeat, int gun, int victim)
        {
            int health = Actor(d, 1 - attackerSeat, victim).Health;
            Order(d, attackerSeat, Maneuver.Attack, gun, victim);
            Until(d, 50, () => Actor(d, 1 - attackerSeat, victim).Health < health, "Civic injury did not land");
            Order(d, attackerSeat, Maneuver.Stance, gun, (int)FirePolicy.Hold);
        }

        private static void CivicReserve(Duel d, int seat, Hull kind)
        {
            bool clinic = kind == Hull.Clinic;
            var positions = clinic
                ? new[] { (kind, 0, 0), (Hull.Worker, 0, -12500), (Hull.Depot, 0, 21000) }
                : new[] { (kind, 0, 0), (Hull.Worker, 0, -12500), (Hull.Worker, -7000, 0), (Hull.Worker, 7400, 0) };
            var (x, y) = CivicFixtureGround(d, seat, 28000, 18000, positions,
                (layer, bx, by) => !clinic || CivicStands(d, layer,
                    (Hull.Worker, new RidgeSite(0, seat, kind, bx, by, scale: layer.Scale).Approach(0))));
            int site = d.CivicFixture(seat, kind, x, y);
            int first = d.CivicFixture(seat, Hull.Worker, x, y - 12500, 12);
            int ticks = d.Config.RepairTicks, cost = d.Config.RepairCost, money = d.View(seat).Stock;
            string predicate = $"{nameof(CivicReserve)}/seat-{seat}/{kind}";
            using var gameplay = Scenario.TimedGameplay(d, predicate);
            if (clinic)
            {
                d.CivicFixture(seat, Hull.Depot, x, y + 21000);
                int worker = Own(d, seat, Hull.Worker).Id;
                d.StageReach(worker, new RidgeSite(Actor(d, seat, site)).Approach(0));
                CivicAction(d, seat, site, FieldOp.Service, worker);
            }
            else CivicAction(d, seat, site, FieldOp.Deploy);

            // Reserve changes between dispatch and payment apply to the next debit.
            Advance(d, 2 * ticks - 2);
            Order(d, seat, Maneuver.Reserve, 0, money);
            Advance(d, 2 * ticks);
            var v = ShelterPacket(d, seat);
            var held = v.Units.Single(c => c.Id == site);
            Require(v.Stock == money && v.KeepAlloy == money && held.Standby == Standby.Budget &&
                held.Detail.Left == 1 && Actor(d, seat, first).Health == 12 &&
                Actor(d, seat, first).Crew.Replacements == 0, $"{kind} spent the alloy reserve");
            Order(d, seat, Maneuver.Reserve, 0, money - cost);
            d.Step();
            Require(d.View(seat).Stock == money - cost && Actor(d, seat, first).Crew.Replacements == 4 &&
                Actor(d, seat, site).Standby == Standby.Ready, $"{kind} failed to resume at the reserve boundary");

            if (clinic)
            {
                CivicAction(d, seat, site, FieldOp.Repair);
                d.DamagePost(first, d.Config.Hits(Hull.Worker) - 1);
                Advance(d, 2 * ticks);
                Require(Actor(d, seat, site).Standby == Standby.Budget && d.View(seat).Stock == money - cost &&
                    Actor(d, seat, first).Health == d.Config.Hits(Hull.Worker) - 1, "Repair shift bypassed reserve");
            }
            else
            {
                int second = d.CivicFixture(seat, Hull.Worker, x - 7000, y, 12);
                int third = d.CivicFixture(seat, Hull.Worker, x + 7400, y, 12);
                Order(d, seat, Maneuver.Reserve, 0, money - 2 * cost);
                Advance(d, ticks);
                Require(Actor(d, seat, second).Crew.Replacements == 4 && Actor(d, seat, third).Health == 12 &&
                    d.View(seat).Stock == money - 2 * cost && Actor(d, seat, site).Standby == Standby.Budget,
                    "Dual triage spent a second patch below reserve");
            }
            CivicAction(d, seat, site, clinic ? FieldOp.StandDown : FieldOp.Pack);
            Require(Actor(d, seat, site).Standby == Standby.Ready, $"{kind} kept a stale reserve warning");
            Scenario.ObserveOutcome(predicate, new {
                InitialStock = money, HeldStock = v.Stock, Paid = cost, FinalStock = d.View(seat).Stock,
                Held = held.Standby.ToString(), Final = Actor(d, seat, site).Standby.ToString()
            }, CivicServicesCase);
        }

        private static void CivicWard(Duel d, int seat)
        {
            var (x, y) = CivicFixtureGround(d, seat, 32000, 18000, new[] {
                (Hull.Ward, 0, 0), (Hull.Heavy, 0, -6500), (Hull.Worker, -7000, 0), (Hull.Worker, 7400, 0),
                (Hull.Worker, 7400, 4000), (Hull.Worker, -28500, 0),
                (Hull.Worker, -7000, -5000), (Hull.Worker, -7000, 5000), (Hull.Worker, -12000, 5000),
                (Hull.Ward, 14000, 0), (Hull.Worker, 26000, 0), (Hull.Worker, -4000, -7800),
                (Hull.Worker, 6000, -6000)
            }, (layer, bx, by) => d.OpenForStage(Own(d, seat, Hull.Worker).Id, bx, by + 5500) &&
                RidgeConvoy.Fits(layer, Hull.Worker, bx, by + 5500) &&
                layer.FireLine(bx, by - 6500, bx, by) && layer.FireLine(bx, by - 6500, bx - 7000, by));
            int enemy = 1 - seat, ticks = d.Config.RepairTicks;
            int ward = d.CivicFixture(seat, Hull.Ward, x, y);
            int gun = d.CivicFixture(enemy, Hull.Heavy, x, y - 6500);
            int first = d.CivicFixture(seat, Hull.Worker, x - 7000, y, 12);
            int next = d.CivicFixture(seat, Hull.Worker, x + 7400, y, 12);
            int third = d.CivicFixture(seat, Hull.Worker, x + 7400, y + 4000, 12);
            int far = d.CivicFixture(seat, Hull.Worker, x - 28500, y, 5);
            int stock = d.View(seat).Stock;
            string predicate = $"{nameof(CivicWard)}/seat-{seat}";
            using var gameplay = Scenario.TimedGameplay(d, predicate);
            CivicAction(d, seat, ward, FieldOp.Deploy);
            Advance(d, ticks - 1);
            Require(!Actor(d, seat, ward).Detail.Deployed, "Ward cover without setup time");
            Advance(d, ticks);
            Require(Actor(d, seat, first).Crew.Replacements == 4 && Actor(d, seat, next).Health == 12 &&
                Actor(d, seat, ward).Veteran > 0, "Single case or paid qualification");
            d.Step();
            var onDuty = Actor(d, seat, ward);
            Require(onDuty.Detail.Target == next && onDuty.Detail.Partner == third &&
                Actor(d, enemy, ward).Detail.Target == 0 && Actor(d, enemy, ward).Detail.Partner == 0,
                "Dual triage or private patient identities");
            Advance(d, ticks - 1);
            Require(Actor(d, seat, far).Health == 5 && Actor(d, seat, third).Crew.Replacements == 4 &&
                Actor(d, seat, next).Crew.Replacements == 4 && d.View(seat).Stock == stock - 3 * d.Config.RepairCost,
                "Triage payment or service outside the bay");
            CivicShot(d, enemy, gun, first);
            Require(Actor(d, seat, first).Health == d.Config.Hits(Hull.Worker) - 38, "Deployed Ward failed to cover");
            CivicAction(d, seat, ward, FieldOp.Pack);
            int medic = Own(d, seat, Hull.Worker).Id;
            d.StageReach(medic, (x, y + 5500));
            for (int loss = 0; loss < 2; loss++)
            {
                CivicShot(d, enemy, gun, ward);
                var injured = Actor(d, seat, ward);
                Require(injured.Crew.Members == 1 && injured.Crew.Originals == 1 - loss,
                    "Full turnover failed to remove a controller");
                Order(d, seat, Maneuver.Repair, medic, ward);
                Until(d, 90, () => Actor(d, seat, ward).Health == d.Config.Hits(Hull.Ward), "Ward recovery");
                var crew = Actor(d, seat, ward).Crew;
                Require(crew.Originals == 1 - loss && crew.Honours > 0 && crew.Lineage == ward &&
                    crew.Replacements == 4 * (loss + 1), "Ward lineage after injury");
                if (loss == 0)
                {
                    int casualty = d.CivicFixture(seat, Hull.Worker, x - 7000, y - 5000, 12);
                    CivicAction(d, seat, ward, FieldOp.Deploy);
                    Advance(d, 2 * ticks - 1);
                    Require(Actor(d, seat, first).Health == d.Config.Hits(Hull.Worker) &&
                        Actor(d, seat, casualty).Crew.Replacements == 4,
                        "The last surviving controller lost simultaneous treatment");
                    CivicAction(d, seat, ward, FieldOp.Pack);
                }
            }
            int other = d.CivicFixture(seat, Hull.Worker, x - 7000, y + 5000, 12);
            d.CivicFixture(seat, Hull.Worker, x - 12000, y + 5000, 12);
            CivicAction(d, seat, ward, FieldOp.Deploy);
            Advance(d, ticks);
            Require(Actor(d, seat, ward).Detail.Target == other && Actor(d, seat, ward).Detail.Partner == 0,
                "A new controller inherited the original's dual qualification");
            int mentor = d.CivicFixture(seat, Hull.Ward, x + 14000, y);
            d.CivicFixture(seat, Hull.Worker, x + 26000, y, 12);
            CivicAction(d, seat, mentor, FieldOp.Deploy);
            Until(d, 10, () => Actor(d, seat, mentor).Veteran > 0, "Mentor never qualified");
            Advance(d, d.Config.WorksSeat - 1);
            Require(!Actor(d, seat, ward).Detail.Fitted, "Immediate qualification transfer");
            d.Step();
            Require(ShelterPacket(d, seat).Units.Single(c => c.Id == ward).Detail.Fitted,
                "Replacement did not complete an apprenticeship");
            CivicAction(d, seat, mentor, FieldOp.Pack);
            int left = d.CivicFixture(seat, Hull.Worker, x - 4000, y - 7800, 12);
            int right = d.CivicFixture(seat, Hull.Worker, x + 6000, y - 6000, 12);
            Advance(d, ticks);
            Require(Actor(d, seat, left).Crew.Replacements == 4 && Actor(d, seat, right).Crew.Replacements == 4,
                "Trained replacements could not treat two cases without the mentor");
            March(d, seat, ward, (x - 1000, y));
            Require(!Actor(d, seat, ward).Detail.Deployed && Actor(d, seat, ward).Detail.Fitted,
                "March failed to clear cover or erased an earned qualification");
            Scenario.ObserveOutcome(predicate, new {
                Left = Actor(d, seat, left).Crew.Replacements, Right = Actor(d, seat, right).Crew.Replacements,
                Deployed = Actor(d, seat, ward).Detail.Deployed, Fitted = Actor(d, seat, ward).Detail.Fitted
            }, CivicServicesCase);
        }

        private static int CivicBerth(RidgeMap map) =>
            map.Scale.Site(Hull.Depot).HalfY + RidgeConvoy.Radius(Hull.Cradle) + RidgeSite.StandPitch;

        private static void CivicCradle(Duel d, int seat)
        {
            int berth = CivicBerth(d.View(seat).Layout);
            var (x, y) = CivicFixtureGround(d, seat, 29000, 22000, new[] {
                (Hull.Hall, 0, -18000), (Hull.Depot, 0, berth),
                (Hull.Worker, 9800, 0), (Hull.Heavy, 15300, 0), (Hull.Cradle, 0, 0), (Hull.Worker, -26000, 0)
            }, (layer, bx, by) =>
            {
                // The late Tower deliberately interrupts the vehicle's accepted route.
                var tower = new RidgeSite(0, seat, Hull.Tower, bx + 24500, by, scale: layer.Scale);
                var exit = new RidgeSite(0, seat, Hull.Depot, bx, by + berth, scale: layer.Scale).Exit(0);
                return layer.Fits(tower) && RidgeConvoy.Fits(layer, Hull.Worker, tower.X, tower.Y) &&
                    CivicStands(d, layer, (Hull.Worker, exit)) &&
                    layer.FireLine(bx + 15300, by, bx + 9800, by);
            });
            int rival = 1 - seat, ticks = d.Config.RepairTicks;
            int hall = d.CivicFixture(seat, Hull.Hall, x, y - 18000);
            int depotY = y + CivicBerth(d.View(seat).Layout);
            int post = d.CivicFixture(seat, Hull.Depot, x, depotY);
            int vehicle = d.CivicFixture(seat, Hull.Worker, x + 9800, y);
            int rivalGun = d.CivicFixture(rival, Hull.Heavy, x + 15300, y);
            int cradle = d.CivicFixture(seat, Hull.Cradle, x, y);
            int far = d.CivicFixture(seat, Hull.Worker, x - 26000, y, 12);
            string predicate = $"{nameof(CivicCradle)}/seat-{seat}";
            using var gameplay = Scenario.TimedGameplay(d, predicate);
            CivicAction(d, seat, cradle, FieldOp.Recover, far, false);
            CivicAction(d, seat, cradle, FieldOp.Recover, vehicle, false);
            CivicAction(d, seat, cradle, FieldOp.BridgeKit, hall);
            Advance(d, ticks);
            Require(Actor(d, seat, cradle).Detail.Fitted, "No bridge refit");
            Order(d, seat, Maneuver.Stop, cradle);
            Require(Actor(d, seat, cradle).Detail.Fitted, "Lost a paid bridge kit on stop");
            CivicShot(d, rival, rivalGun, vehicle);
            March(d, seat, vehicle, (x + 24500, y));
            d.CivicFixture(seat, Hull.Tower, x + 24500, y);
            var before = Actor(d, seat, vehicle);
            Require(before.RouteHeld && before.State == Work.Idle && before.Crew.Members == 1 &&
                before.Health * 100 < before.Maximum * d.Config.EvacPercent,
                "A real volley and a lost destination failed to disable the vehicle");
            CivicAction(d, seat, cradle, FieldOp.Recover, vehicle, false);
            CivicAction(d, seat, cradle, FieldOp.BridgeKit, hall);
            Advance(d, ticks);
            int money = d.View(seat).Stock;
            CivicAction(d, seat, cradle, FieldOp.Recover, vehicle);
            Advance(d, ticks - 1);
            CivicAction(d, seat, cradle, FieldOp.StandDown);
            d.Step();
            Require(Actor(d, seat, vehicle).Health == before.Health && d.View(seat).Stock == money,
                "Interrupted rescue completed");
            Order(d, seat, Maneuver.Reserve, 0, money);
            CivicAction(d, seat, cradle, FieldOp.Recover, vehicle);
            Advance(d, ticks);
            var saved = Actor(d, seat, vehicle);
            Require(saved.State == Work.Move && !saved.RouteHeld && saved.Crew.Lineage == before.Crew.Lineage &&
                saved.Crew.Replacements == 4 && saved.X == before.X && saved.Y == before.Y &&
                d.View(seat).Stock == money - d.Config.RepairCost, "Rescue teleport, charge or identity");
            Until(d, 100, () => Actor(d, seat, vehicle).State == Work.Idle, "No rescue egress");
            Require(!At(Actor(d, seat, vehicle), (before.X, before.Y)), "Cradle did not retrieve the vehicle");
            var exit = new RidgeSite(Actor(d, seat, post)).Exit(0);
            int guest = d.CivicFixture(seat, Hull.Worker, exit.X, exit.Y);
            Order(d, seat, Maneuver.Shelter, guest, post);
            Until(d, 20, () => d.View(seat).Residents.Any(r => r.Id == guest), "Post admission");
            Order(d, seat, Maneuver.HoldPost, post, 1);
            CivicAction(d, seat, cradle, FieldOp.Evacuate, post, false);
            Order(d, seat, Maneuver.HoldPost, post, 0);
            var door = d.BlockCivicPost(post);
            Require(door.Id != 0, "Evacuation had no physical exit");
            CivicAction(d, seat, cradle, FieldOp.Evacuate, post);
            Advance(d, ticks);
            Require(d.View(seat).Residents.Single().Id == guest && d.View(seat).Evacuated == 0 &&
                Actor(d, seat, cradle).Detail.Offline, "Closed exits released the passenger or lost their ramp");
            d.StrikeSite(door.Id);
            d.Step();
            Require(At(Actor(d, seat, guest), (door.X, door.Y)), "Evacuation bypassed the only clear exit");
            var v = ShelterPacket(d, seat);
            Require(v.Evacuated == 1 && v.Residents.Length == 0 && v.Units.Single(c => c.Id == guest).Crew.Lineage == guest,
                "Cradle evacuation failed or duplicated a guest");
            CivicAction(d, seat, cradle, FieldOp.Evacuate, post, false);
            Scenario.ObserveOutcome(predicate, new {
                v.Evacuated, Residents = v.Residents.Length, Guest = guest,
                Lineage = v.Units.Single(c => c.Id == guest).Crew.Lineage, Rescued = saved.Crew.Replacements
            }, CivicServicesCase);
        }

        private static void CivicHallExit(Duel d, int seat)
        {
            var (x, y) = CivicFixtureGround(d, seat, 22000, 18000, new[] { (Hull.Hall, 0, 0) },
                (layer, bx, by) =>
                {
                    var site = new RidgeSite(0, seat, Hull.Hall, bx, by, scale: layer.Scale);
                    var door = RidgeConvoy.Door(site, Hull.Cradle, 0);
                    return RidgeConvoy.Fits(layer, Hull.Cradle, door.X, door.Y) &&
                        CivicStands(d, layer, (Hull.Worker, door), (Hull.Bailiff, (door.X, door.Y + 5000)));
                });
            string predicate = $"{nameof(CivicHallExit)}/seat-{seat}";
            using var gameplay = Scenario.TimedGameplay(d, predicate);
            Order(d, seat, Maneuver.Found, 0, (int)WorksAction.Commission);
            Advance(d, d.Config.WorksSeat);
            int hall = d.CivicFixture(seat, Hull.Hall, x, y);
            var site = new RidgeSite(Actor(d, seat, hall));
            var door = RidgeConvoy.Door(site, Hull.Cradle, 0);
            int officer = d.CivicFixture(seat, Hull.Bailiff, door.X, door.Y + 5000);
            int blocker = d.CivicFixture(1 - seat, Hull.Worker, door.X, door.Y);
            CivicAction(d, seat, officer, FieldOp.Dislodge, blocker, false);
            Order(d, seat, Maneuver.Train, hall, (int)Hull.Cradle);
            CivicAction(d, seat, officer, FieldOp.Dislodge, blocker);
            Advance(d, d.Config.CaptureTicks);
            var displaced = Actor(d, 1 - seat, blocker);
            Require(displaced.State == Work.Move &&
                !Duel.BlocksCivicDoor(d.View(seat).Layout, site, Hull.Cradle, displaced.Kind, displaced.TargetX, displaced.TargetY),
                "Bailiff ignored a large hull's deployment clearance");
            Scenario.ObserveOutcome(predicate, new {
                displaced.Id, State = displaced.State.ToString(),
                Blocks = Duel.BlocksCivicDoor(d.View(seat).Layout, site, Hull.Cradle, displaced.Kind, displaced.TargetX, displaced.TargetY)
            }, CivicServicesCase);
        }

        private static void CivicBailiff(Duel d, int seat)
        {
            int offset = 1800 + RidgeConvoy.Radius(Hull.Bailiff) + RidgeConvoy.Radius(Hull.Worker) + 100;
            var (x, y) = CivicFixtureGround(d, seat, 22000, 18000, new[] { (Hull.Depot, 0, 0) },
                (layer, bx, by) =>
                {
                    var door = new RidgeSite(0, seat, Hull.Depot, bx, by, scale: layer.Scale).Exit(0);
                    int sign = Math.Sign(door.X - bx);
                    return CivicStands(d, layer, (Hull.Worker, door),
                        (Hull.Bailiff, (door.X + sign * 1800, door.Y + 4000)),
                        (Hull.Heavy, (door.X + sign * 8000, door.Y + 4000)),
                        (Hull.Worker, (door.X + sign * offset, door.Y + 4000))) &&
                        RidgeConvoy.Fits(layer, Hull.Worker, bx, by - 15000);
                });
            int rival = 1 - seat;
            int post = d.CivicFixture(seat, Hull.Depot, x, y);
            var door = new RidgeSite(Actor(d, seat, post)).Exit(0);
            int officer = d.CivicFixture(seat, Hull.Bailiff, door.X + Math.Sign(door.X - x) * 1800, door.Y + 4000, 50);
            int gun = d.CivicFixture(rival, Hull.Heavy, door.X + Math.Sign(door.X - x) * 8000, door.Y + 4000);
            int worker = d.CivicFixture(rival, Hull.Worker, door.X, door.Y, 12);
            int money = d.View(seat).Stock;
            string predicate = $"{nameof(CivicBailiff)}/seat-{seat}";
            using var gameplay = Scenario.TimedGameplay(d, predicate);
            CivicAction(d, seat, officer, FieldOp.Dislodge, gun, false);
            CivicAction(d, seat, officer, FieldOp.Dislodge, worker);
            March(d, rival, worker, (door.X + Math.Sign(door.X - x) * 3500, door.Y));
            d.Step();
            Require(Actor(d, seat, officer).Detail.Mode == FieldOp.None && d.View(seat).Stock == money,
                "Plant followed a departing target");
            March(d, rival, worker, door);
            Until(d, 10, () => Actor(d, rival, worker).State == Work.Idle, "Return to blocked exit");
            CivicAction(d, seat, officer, FieldOp.Dislodge, worker);
            int mechanic = d.CivicFixture(seat, Hull.Worker, door.X + Math.Sign(door.X - x) * offset, door.Y + 4000);
            Order(d, seat, Maneuver.Repair, mechanic, officer);
            Advance(d, d.Config.RepairTicks);
            Order(d, seat, Maneuver.Stop, mechanic);
            money -= d.Config.RepairCost;
            CivicShot(d, rival, gun, officer);
            Require(Actor(d, seat, officer).Health > 50, "Expected a hit above pre-repair health");
            Advance(d, d.Config.CaptureTicks);
            Require(Actor(d, seat, officer).Detail.Mode == FieldOp.None && Actor(d, rival, worker).Seat == rival &&
                d.View(seat).Stock == money, "Bailiff transferred under fire");
            CivicAction(d, seat, officer, FieldOp.Dislodge, worker);
            Advance(d, d.Config.CaptureTicks - 1);
            Require(Actor(d, rival, worker).Seat == rival, "Early Bailiff transfer");
            d.Step();
            var v = ShelterPacket(d, seat);
            var captured = v.Units.Single(c => c.Crew.Lineage == worker);
            Require(captured.Id != worker && captured.Seat == seat && captured.Health == 12 && captured.Crew.Members == 1 &&
                d.View(rival).Units.All(c => c.Id != worker) && d.View(rival).HonourRoll.All(c => c.Lineage != worker) &&
                v.Stock == money - RidgeGrid.CaptureCost(d.Config.Price(Hull.Worker), d.Config),
                "Captured unit duplicated, healed or unpaid");
            d.StageReach(captured.Id, (x, y - 15000));
            int healthy = d.CivicFixture(rival, Hull.Worker, door.X, door.Y);
            CivicAction(d, seat, officer, FieldOp.Dislodge, healthy);
            Advance(d, d.Config.CaptureTicks);
            Require(Actor(d, rival, healthy).State == Work.Move, "Fit obstruction should move without conversion");
            Advance(d, 70);
            Require(!At(Actor(d, rival, healthy), door) && d.View(seat).Stock == v.Stock, "Bailiff displacement or price");
            CivicAction(d, seat, officer, FieldOp.Dislodge, healthy, false);
            Scenario.ObserveOutcome(predicate, new {
                Source = worker, Captured = captured.Id, captured.Seat, captured.Health,
                captured.Crew.Members, Before = money, After = v.Stock,
                Fee = RidgeGrid.CaptureCost(d.Config.Price(Hull.Worker), d.Config)
            }, CivicServicesCase);
        }
    }
}
