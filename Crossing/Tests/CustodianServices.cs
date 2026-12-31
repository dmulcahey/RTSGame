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
            var point = Scenario.SemanticSetup.Before(this);
            int id = CivicFixtureSemanticCore(seat, kind, x, y, hits);
            if (point != null)
                Scenario.SemanticSetup.RecordGenerated(point, this, (tick, cursor, sha) =>
                    new Scenario.CivicFixturePreparation(tick, cursor, sha, seat, kind, x, y, hits, id));
            return id;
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
        internal sealed record RawPreparationMarkercd0b61ea2e2dbb10(int Worker, int StandX, int StandY, int Y, int Seat, int Site, int CfgRepairTicks, int First, int Branch);
        internal sealed record RawPreparationMarker18b7fcc3c9a40119(int Seat, int Worker, int Site, int First, int Y, int Branch);
        internal sealed record RawPreparationMarkerc7ff580da33c2252(int Seat, int First, int Y, int Branch);
        internal sealed record RawPreparationMarker811016947c0c84a2(int A, int Link, int B, int Seat, int Power, int OperatorId);
        internal sealed record RawPreparationMarker7b8041bac41fb7bc(int B, int Link, int Power, int A, int OperatorId, int Seat);
        internal sealed record RawPreparationMarkerac17ceb1a9d61515(int Link, int Power, int B, int A, int OperatorId, int Seat);
        internal sealed record RawPreparationMarker0e2aa2fdbb5d18d3(int OperatorId, int Seat, int B);
        internal sealed record RawPreparationMarkerf7e5e1d32089ab6c(int Seat, int Money, int Cost, int First, int Site, global::Crossing.Hull Kind, bool Clinic, int Ticks, int X, int Y);
        internal sealed record RawPreparationMarker29b185ffb4d178f2(int Ticks, int Seat, int First, int Next, int Ward, int Third, int Enemy, int Far, int Stock, int Gun, int X, int Y);
        internal sealed record RawPreparationMarker5805a8ae4c42b9bf(int Seat, int Ward, int Next, int Third, int Enemy, int Ticks, int Far, int Stock, int Gun, int First, int X, int Y);
        internal sealed record RawPreparationMarker4f77fd2a9d38ce13(int Ticks, int Seat, int Far, int Third, int Next, int Stock, int Enemy, int Gun, int First, int Ward, int X, int Y);
        internal sealed record RawPreparationMarker710b427848f51924(int Seat, int X, int Y, int Ward, int Ticks);
        internal sealed record RawPreparationMarker44c24093b9771a06(int Seat, int Ward, int Mentor, int X, int Y, int Ticks);
        internal sealed record RawPreparationMarker11dfa5b6772a721a(int Seat, int Ward, int X, int Y);
        internal sealed record RawPreparationMarkerd42b1a98f7af6fd9(int Seat, int Medic, int Ward, int Loss, int X, int Y, int Ticks, int First);
        internal sealed record RawPreparationMarkerfa71f2d5e9c05eba(int Seat, int Cradle, int Rival, int RivalGun, int Vehicle, int X, int Y, int Hall, int Ticks, int Post);
        internal sealed record RawPreparationMarker8633ba55c6249c19(int Seat, int Vehicle, int BeforeX, int BeforeY, int Post, int Cradle, int Ticks);
        internal sealed record RawPreparationMarker415fab37655ef193(int DoorId, int DoorX, int DoorY, int Seat, int Guest, int Cradle, int Post);
        internal sealed record RawPreparationMarkerd8f6541dab1f644d(int Rival, int Worker, int DoorX, int DoorY, int Seat, int Officer, int X, int Money, int Gun, int Y);
        internal sealed record RawPreparationMarker457e057e5a8d76aa(int Seat, int Officer, int Rival, int Worker, int Money, int X, int Y, int DoorX, int DoorY);
        internal sealed record RawPreparationMarker1307a0e4683479d2(int Seat, int Worker, int Rival, int Money, int X, int Y, int DoorX, int DoorY, int Officer);
        internal sealed record RawPreparationMarker9e34b632d51b8155(int CapturedId, int X, int Y, int Rival, int DoorX, int DoorY, int Seat, int Officer, int VStock);
        internal sealed record RawPreparationMarkerd968084c91875906(int Rival, int Healthy, int DoorX, int DoorY, int Seat, int VStock, int Officer);

        private enum CivicMember { CivicBuildersHousehold, CivicBuildersIndependent, CivicPriority, CivicPower1, CivicPower2, CivicSharing, CivicReserveClinic, CivicReserveWard, CivicWard, CivicCradle, CivicBailiff, CivicHallExit }

        internal static System.Collections.Generic.IEnumerable<Checks.Family> CivicFamilies()
        {
            foreach(int seat in new[] { 0, 1 })
            foreach(CivicMember member in Enum.GetValues(typeof(CivicMember)))
                yield return Checks.Family.Probe(() => CustodianServices(seat, member),
                    $"DuelChecks.CustodianServices.{member}.{seat}");
        }

        public static void CustodianServices() => CustodianServices(null, null);

        private static bool TryPreparedCivicMember(int seat,CivicMember member)
        {
            switch ((seat,member))
            {
                case (0,CivicMember.CivicPower2):
                    RunPreparedCivicPower("civic-power-0-2",0,2);
                    return true;
                case (0,CivicMember.CivicReserveClinic):
                    RunPreparedCivicReserve("civic-reserve-0-clinic",0,Hull.Clinic);
                    return true;
                case (0,CivicMember.CivicReserveWard):
                    RunPreparedCivicReserve("civic-reserve-0-ward",0,Hull.Ward);
                    return true;
                case (0,CivicMember.CivicWard):
                    RunPreparedCivicWard("civic-ward-0",0);
                    return true;
                case (0,CivicMember.CivicCradle):
                    RunPreparedCivicCradle("civic-cradle-0",0);
                    return true;
                case (0,CivicMember.CivicBailiff):
                    RunPreparedCivicBailiff("civic-bailiff-0",0);
                    return true;
                default:
                    return false;
            }
        }

        private static void CustodianServices(int? onlySeat, CivicMember? onlyMember)
        {
            if(onlySeat is int preparedSeat && onlyMember is CivicMember preparedMember && TryPreparedCivicMember(preparedSeat,preparedMember)) return;
            bool Run(CivicMember member, Action test)
            {
                if(onlyMember.HasValue && onlyMember.Value != member) return false;
                test();
                return onlyMember.HasValue;
            }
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
                if(onlySeat.HasValue && onlySeat.Value != seat) continue;
                var board = RidgeMap.Generate(ProjectSeed, seat != 0);
                Duel Start(RidgeMap? map = null)
                {
                    var d = Scenario.Open(Arena.Ridge, seat == 0 ? Side.Custodians : Side.FarShore,
                        Side.FarShore, cfg, false, map ?? board);
                    Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Civic readiness");
                    return d;
                }
                var opening = Start(district);
                var p = CivicGround(opening.View(seat), 25000, 27000, (Hull.Hall, 14000, 0), (Hull.Clinic, -16000, 0));
                if (Run(CivicMember.CivicBuildersHousehold, () => CivicBuilders(opening, seat, p.X, p.Y, false))) return;
                if (Run(CivicMember.CivicBuildersIndependent, () => CivicBuilders(Start(district), seat, p.X, p.Y, true))) return;
                // Only sites used together must fit together, including
                // replacement lots. Preserve both original grid surveys.
                var clinic = Start();
                var field = clinic.View(seat);
                var reserve = CivicGround(field, 28000, 18000, (Hull.Depot, 0, 21000), (Hull.Clinic, 0, 0));
                if (Run(CivicMember.CivicPriority, () => CivicPriority(board, seat, reserve.X, reserve.Y))) return;
                p = CivicGround(field, 28000, 18000, (Hull.Clinic, -12500, 0), (Hull.Clinic, 12500, 0),
                    (Hull.Depot, 0, 21000), (Hull.Tower, 15000, 0));
                if (Run(CivicMember.CivicPower1, () => CivicPower(() => clinic, seat, p.X, p.Y, 1))) return;
                if (Run(CivicMember.CivicPower2, () => CivicPower(() => Start(), seat, p.X, p.Y, 2))) return;
                // Three clinics and two substations need a broad terrace.
                var sharing = Start(ShopSurvey(seat));
                p = CivicGround(sharing.View(seat), 32000, 18000, (Hull.Clinic, -24000, 0), (Hull.Clinic, 0, 0),
                    (Hull.Clinic, 24000, 0), (Hull.Depot, -10000, 21000), (Hull.Depot, 10000, 21000));
                if (Run(CivicMember.CivicSharing, () => CivicSharing(sharing, seat, p.X, p.Y))) return;
                if (Run(CivicMember.CivicReserveClinic, () => CivicReserve(() => Start(), seat, reserve.X, reserve.Y, Hull.Clinic))) return;
                if (Run(CivicMember.CivicReserveWard, () => CivicReserve(() => Start(), seat, reserve.X, reserve.Y, Hull.Ward))) return;
                p = CivicGround(field, 32000, 18000, (Hull.Ward, 0, 0), (Hull.Ward, 14000, 0),
                    (Hull.Heavy, 0, -6500), (Hull.Worker, -28500, 0));
                if (Run(CivicMember.CivicWard, () => CivicWard(() => Start(), seat, p.X, p.Y))) return;
                p = CivicGround(field, 29000, 22000, (Hull.Hall, 0, -18000),
                    (Hull.Depot, 0, CivicBerth(board)), (Hull.Tower, 24500, 0));
                if (Run(CivicMember.CivicCradle, () => CivicCradle(() => Start(), seat, p.X, p.Y))) return;
                p = CivicGround(field, 22000, 18000, (Hull.Hall, 0, 0), (Hull.Depot, 0, 0));
                if (Run(CivicMember.CivicBailiff, () => CivicBailiff(() => Start(), seat, p.X, p.Y))) return;
                if (Run(CivicMember.CivicHallExit, () => CivicHallExit(Start(), seat, p.X, p.Y))) return;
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
            params (Hull Kind, int DX, int DY)[] sites)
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
            throw new Exception($"No open service block on {m.Code} seat {v.Seat} for {string.Join(", ", sites)}");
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

        private static void CivicBuilders(Duel d, int seat, int x, int y, bool independent)
        {
            var cfg = d.Config;
            int worker = Own(d, seat, Hull.Worker).Id;
            Require(RidgeSiting.Ready(d.View(seat), worker, Hull.Clinic).Length > 0 &&
                RidgeSiting.Ready(d.View(seat), worker, Hull.Hall).Length > 0, "Service sites before commissioning");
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
            int Build(Hull kind, int bx)
            {
                d.StageReach(worker, new RidgeSite(0, seat, kind, bx, y).Approach(0));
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
            d.StageReach(worker, (x, y - 25000));
            foreach (var role in new[] { Hull.Ward, Hull.Cradle, Hull.Bailiff })
            {
                int paid = d.View(seat).Stock;
                Order(d, seat, Maneuver.Train, hall, (int)role);
                Until(d, 100, () => d.View(seat).Units.Any(c => c.Kind == role), "Dispatch from hall " + role);
                var crew = Own(d, seat, role);
                Require(ShelterPacket(d, seat).Stock == paid - cfg.Price(role) && crew.Crew.Originals == CrewInfo.Size &&
                    RidgeConvoy.Fits(d.View(seat).Layout, role, crew.X, crew.Y), "Unpaid, unstaffed or blocked output " + role);
            }
        }

        private static void CivicPriority(RidgeMap board, int seat, int x, int y)
        {
            var cfg = Preset((GridField("basePower"), 2), (GridField("depotPower"), 2),
                (GridField("worksPower"), 1), (GridField("worksReserve"), 3),
                (GridField("worksHP"), 50), (GridField("Heavy.damage"), 48), (GridField("siege"), 200),
                (GridField("clinicPower"), 2), (GridField("trainPower"), 2), (GridField("worksSeat"), 30));
            var d = Scenario.Open(Arena.Ridge, seat == 0 ? Side.Custodians : Side.FarShore, Side.FarShore, cfg, false, board);
            Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Civic priority readiness");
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
        }

        internal sealed record CivicPowerOutputs(int First, int Site, int Donor, int Depot, int Worker, int StandX, int StandY, int Patient, int Seat, int X, int Y, int Branch);

        private static (Duel Game,CivicPowerOutputs Outputs) AuthorCivicPower(Duel d, int seat, int x, int y, int branch)
        {
            var cfg = d.Config;
            int first = x - 12500;
            int site = d.CivicFixture(seat, Hull.Clinic, first, y);
            int donor = branch == 1 ? d.CivicFixture(seat, Hull.Clinic, x + 12500, y) : 0;
            int depot = d.CivicFixture(seat, Hull.Depot, x, y + 21000);
            int worker = Own(d, seat, Hull.Worker).Id;
            var stand = new RidgeSite(Actor(d, seat, site)).Approach(0);
            d.StageReach(worker, stand);
            int patient = d.CivicFixture(seat, Hull.Worker, first, y - 12500, 30);
            d.CivicFixture(1 - seat, Hull.Scout, x - 25500, y - 4000);
            return (d,new CivicPowerOutputs(first,site,donor,depot,worker,stand.X,stand.Y,patient,seat,x,y,branch));
        }

        private static void CivicPower(global::System.Func<Duel> originalGame, int seat, int x, int y, int branch)
        {
            string? __preparedRecipe=(seat,branch) switch
            {
                (0,2) => "civic-power-0-2",
                _ => null
            };
            if (__preparedRecipe is string prepared)
            {
                RunPreparedCivicPower(prepared,seat,branch);
                return;
            }
            var (d,values)=AuthorCivicPower(originalGame(),seat,x,y,branch);
            if (values.Seat != seat || values.Branch != branch)
                throw new System.IO.InvalidDataException("Changed prepared variant identity.");
            CivicPower(d,values,null);
        }

        private static void RunPreparedCivicPower(string recipe, int seat, int branch)
        {
            var (d,values)=Scenario.Situation.LoadTimeline<CivicPowerOutputs>(recipe);
            if (values.Seat != seat || values.Branch != branch)
                throw new System.IO.InvalidDataException("Changed prepared variant identity.");
            CivicPower(d,values,recipe);
        }

        private static void CivicPower(Duel d,CivicPowerOutputs values,string? __preparedRecipe)
        {
            var cfg=d.Config;
            var first=values.First;
            var site=values.Site;
            var donor=values.Donor;
            var depot=values.Depot;
            var worker=values.Worker;
            var stand=(X:values.StandX,Y:values.StandY);
            var patient=values.Patient;
            var seat=values.Seat;
            var x=values.X;
            var y=values.Y;
            var branch=values.Branch;
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            int rare = d.View(seat).Rare;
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
            if (Scenario.Situation.WantsPreparationMarker("raw-civicpower-cd0b61ea2e2dbb10"))
                Scenario.Situation.MarkPreparation("raw-civicpower-cd0b61ea2e2dbb10",d,new RawPreparationMarkercd0b61ea2e2dbb10(worker, stand.X, stand.Y, y, seat, site, cfg.RepairTicks, first, branch));
            d.StageReach(worker, (stand.X + 4200, stand.Y + Math.Sign(stand.Y - y) * 3500));
            CivicAction(d, seat, site, FieldOp.Service, worker);
            Require(Actor(d, seat, worker).State == Work.Move && Actor(d, seat, site).Detail.Left == cfg.RepairTicks,
                "No physical approach");
            if (Scenario.Situation.WantsPreparationMarker("raw-civicpower-18b7fcc3c9a40119"))
                Scenario.Situation.MarkPreparation("raw-civicpower-18b7fcc3c9a40119",d,new RawPreparationMarker18b7fcc3c9a40119(seat, worker, site, first, y, branch));
            Order(d, seat, Maneuver.Stop, worker);
            Require(Actor(d, seat, site).Detail.Target == 0, "Operator stop leaked a shift");
            CivicAction(d, seat, site, FieldOp.Service, worker);
            Until(d, 190, () => Actor(d, seat, site).Detail.Deployed, "Operator failed to reach a real shift");
            d.StrikeSite(site);
            d.Step();
            Require(Actor(d, seat, worker).Detail.Mode == FieldOp.None, "Dead clinic stranded its crew");
            if (Scenario.Situation.WantsPreparationMarker("raw-civicpower-c7ff580da33c2252"))
                Scenario.Situation.MarkPreparation("raw-civicpower-c7ff580da33c2252",d,new RawPreparationMarkerc7ff580da33c2252(seat, first, y, branch));
            int replacement = d.CivicFixture(seat, Hull.Clinic, first, y);
            Require(Actor(d, seat, replacement).Detail.Charge == 0 && d.View(seat).Doctrine == branch,
                "Rebuilt clinic inherited stored power");
        }

        private static void CivicSharing(Duel d, int seat, int x, int y)
        {
            // Two active clinics cannot spend the same donor circuit. The
            // outer pair are too far apart to lend after the middle one falls.
            int a = d.CivicFixture(seat, Hull.Clinic, x - 24000, y);
            int b = d.CivicFixture(seat, Hull.Clinic, x + 24000, y);
            int link = d.CivicFixture(seat, Hull.Clinic, x, y);
            int lab = d.CivicFixture(seat, Hull.Depot, x - 10000, y + 21000);
            int power = d.CivicFixture(seat, Hull.Depot, x + 10000, y + 21000);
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
            if (Scenario.Situation.WantsPreparationMarker("raw-civicsharing-811016947c0c84a2"))
                Scenario.Situation.MarkPreparation("raw-civicsharing-811016947c0c84a2",d,new RawPreparationMarker811016947c0c84a2(a, link, b, seat, power, operatorId));
            d.Step();
            Require(d.CivicCircuit(a) == (true, link) && d.CivicCircuit(b) == (false, 0) &&
                d.CivicCircuit(link) == (false, a), "Simulation disagreed with the grid preview");
            CivicAction(d, seat, a, FieldOp.StandDown);
            Require(Actor(d, seat, b).Detail.Partner == link && d.CivicCircuit(b) == (false, 0),
                "Reassignment mutated the last authoritative tick");
            if (Scenario.Situation.WantsPreparationMarker("raw-civicsharing-7b8041bac41fb7bc"))
                Scenario.Situation.MarkPreparation("raw-civicsharing-7b8041bac41fb7bc",d,new RawPreparationMarker7b8041bac41fb7bc(b, link, power, a, operatorId, seat));
            d.Step();
            Require(d.CivicCircuit(b) == (true, link), "Freed donor could not serve a waiting clinic");
            if (Scenario.Situation.WantsPreparationMarker("raw-civicsharing-ac17ceb1a9d61515"))
                Scenario.Situation.MarkPreparation("raw-civicsharing-ac17ceb1a9d61515",d,new RawPreparationMarkerac17ceb1a9d61515(link, power, b, a, operatorId, seat));
            d.StrikeSite(link);
            d.StrikeSite(power);
            d.Step();
            Require(d.CivicCircuit(b) == (false, 0) && d.CivicCircuit(a) == (true, 0),
                "Disconnected clinics exchanged capacity");
            if (Scenario.Situation.WantsPreparationMarker("raw-civicsharing-0e2aa2fdbb5d18d3"))
                Scenario.Situation.MarkPreparation("raw-civicsharing-0e2aa2fdbb5d18d3",d,new RawPreparationMarker0e2aa2fdbb5d18d3(operatorId, seat, b));
            d.StrikeSite(operatorId);
            d.Step();
            Require(Actor(d, seat, b).Detail.Mode == FieldOp.None && d.CivicCircuit(b) == (true, 0),
                "Lost shift operator kept reserving power");
        }

        private static void CivicShot(Duel d, int attackerSeat, int gun, int victim)
        {
            int health = Actor(d, 1 - attackerSeat, victim).Health;
            Order(d, attackerSeat, Maneuver.Attack, gun, victim);
            Until(d, 50, () => Actor(d, 1 - attackerSeat, victim).Health < health, "Civic injury did not land");
            Order(d, attackerSeat, Maneuver.Stance, gun, (int)FirePolicy.Hold);
        }

        internal sealed record CivicReserveOutputs(int Site, int First, int Seat, int X, int Y, global::Crossing.Hull Kind);

        private static (Duel Game,CivicReserveOutputs Outputs) AuthorCivicReserve(Duel d, int seat, int x, int y, Hull kind)
        {
            int site = d.CivicFixture(seat, kind, x, y);
            int first = d.CivicFixture(seat, Hull.Worker, x, y - 12500, 12);
            return (d,new CivicReserveOutputs(site,first,seat,x,y,kind));
        }

        private static void CivicReserve(global::System.Func<Duel> originalGame, int seat, int x, int y, Hull kind)
        {
            string? __preparedRecipe=(seat,kind) switch
            {
                (0,Hull.Clinic) => "civic-reserve-0-clinic",
                (0,Hull.Ward) => "civic-reserve-0-ward",
                _ => null
            };
            if (__preparedRecipe is string prepared)
            {
                RunPreparedCivicReserve(prepared,seat,kind);
                return;
            }
            var (d,values)=AuthorCivicReserve(originalGame(),seat,x,y,kind);
            if (values.Seat != seat || values.Kind != kind)
                throw new System.IO.InvalidDataException("Changed prepared variant identity.");
            CivicReserve(d,values,null);
        }

        private static void RunPreparedCivicReserve(string recipe, int seat, Hull kind)
        {
            var (d,values)=Scenario.Situation.LoadTimeline<CivicReserveOutputs>(recipe);
            if (values.Seat != seat || values.Kind != kind)
                throw new System.IO.InvalidDataException("Changed prepared variant identity.");
            CivicReserve(d,values,recipe);
        }

        private static void CivicReserve(Duel d,CivicReserveOutputs values,string? __preparedRecipe)
        {
            var site=values.Site;
            var first=values.First;
            var seat=values.Seat;
            var x=values.X;
            var y=values.Y;
            var kind=values.Kind;
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            bool clinic = kind == Hull.Clinic;
            int ticks = d.Config.RepairTicks, cost = d.Config.RepairCost, money = d.View(seat).Stock;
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
            if (Scenario.Situation.WantsPreparationMarker("raw-civicreserve-f7e5e1d32089ab6c"))
                Scenario.Situation.MarkPreparation("raw-civicreserve-f7e5e1d32089ab6c",d,new RawPreparationMarkerf7e5e1d32089ab6c(seat, money, cost, first, site, kind, clinic, ticks, x, y));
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
        }

        internal sealed record CivicWardOutputs(int Enemy, int Ticks, int Ward, int Gun, int First, int Next, int Third, int Far, int Seat, int X, int Y);

        private static (Duel Game,CivicWardOutputs Outputs) AuthorCivicWard(Duel d, int seat, int x, int y)
        {
            int enemy = 1 - seat, ticks = d.Config.RepairTicks;
            int ward = d.CivicFixture(seat, Hull.Ward, x, y);
            int gun = d.CivicFixture(enemy, Hull.Heavy, x, y - 6500);
            int first = d.CivicFixture(seat, Hull.Worker, x - 7000, y, 12);
            int next = d.CivicFixture(seat, Hull.Worker, x + 7400, y, 12);
            int third = d.CivicFixture(seat, Hull.Worker, x + 7400, y + 4000, 12);
            int far = d.CivicFixture(seat, Hull.Worker, x - 28500, y, 5);
            return (d,new CivicWardOutputs(enemy,ticks,ward,gun,first,next,third,far,seat,x,y));
        }

        private static void CivicWard(global::System.Func<Duel> originalGame, int seat, int x, int y)
        {
            string? __preparedRecipe=seat switch
            {
                0 => "civic-ward-0",
                _ => null
            };
            if (__preparedRecipe is string prepared)
            {
                RunPreparedCivicWard(prepared,seat);
                return;
            }
            var (d,values)=AuthorCivicWard(originalGame(),seat,x,y);
            if (values.Seat != seat)
                throw new System.IO.InvalidDataException("Changed prepared variant identity.");
            CivicWard(d,values,null);
        }

        private static void RunPreparedCivicWard(string recipe, int seat)
        {
            var (d,values)=Scenario.Situation.LoadTimeline<CivicWardOutputs>(recipe);
            if (values.Seat != seat)
                throw new System.IO.InvalidDataException("Changed prepared variant identity.");
            CivicWard(d,values,recipe);
        }

        private static void CivicWard(Duel d,CivicWardOutputs values,string? __preparedRecipe)
        {
            var enemy=values.Enemy;
            var ticks=values.Ticks;
            var ward=values.Ward;
            var gun=values.Gun;
            var first=values.First;
            var next=values.Next;
            var third=values.Third;
            var far=values.Far;
            var seat=values.Seat;
            var x=values.X;
            var y=values.Y;
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            int stock = d.View(seat).Stock;
            CivicAction(d, seat, ward, FieldOp.Deploy);
            Advance(d, ticks - 1);
            Require(!Actor(d, seat, ward).Detail.Deployed, "Ward cover without setup time");
            if (Scenario.Situation.WantsPreparationMarker("raw-civicward-29b185ffb4d178f2"))
                Scenario.Situation.MarkPreparation("raw-civicward-29b185ffb4d178f2",d,new RawPreparationMarker29b185ffb4d178f2(ticks, seat, first, next, ward, third, enemy, far, stock, gun, x, y));
            Advance(d, ticks);
            Require(Actor(d, seat, first).Crew.Replacements == 4 && Actor(d, seat, next).Health == 12 &&
                Actor(d, seat, ward).Veteran > 0, "Single case or paid qualification");
            if (Scenario.Situation.WantsPreparationMarker("raw-civicward-5805a8ae4c42b9bf"))
                Scenario.Situation.MarkPreparation("raw-civicward-5805a8ae4c42b9bf",d,new RawPreparationMarker5805a8ae4c42b9bf(seat, ward, next, third, enemy, ticks, far, stock, gun, first, x, y));
            d.Step();
            var onDuty = Actor(d, seat, ward);
            Require(onDuty.Detail.Target == next && onDuty.Detail.Partner == third &&
                Actor(d, enemy, ward).Detail.Target == 0 && Actor(d, enemy, ward).Detail.Partner == 0,
                "Dual triage or private patient identities");
            if (Scenario.Situation.WantsPreparationMarker("raw-civicward-4f77fd2a9d38ce13"))
                Scenario.Situation.MarkPreparation("raw-civicward-4f77fd2a9d38ce13",d,new RawPreparationMarker4f77fd2a9d38ce13(ticks, seat, far, third, next, stock, enemy, gun, first, ward, x, y));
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
                if (Scenario.Situation.WantsPreparationMarker("raw-civicward-d42b1a98f7af6fd9"))
                    Scenario.Situation.MarkPreparation("raw-civicward-d42b1a98f7af6fd9",d,new RawPreparationMarkerd42b1a98f7af6fd9(seat, medic, ward, loss, x, y, ticks, first));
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
            if (Scenario.Situation.WantsPreparationMarker("raw-civicward-710b427848f51924"))
                Scenario.Situation.MarkPreparation("raw-civicward-710b427848f51924",d,new RawPreparationMarker710b427848f51924(seat, x, y, ward, ticks));
            int mentor = d.CivicFixture(seat, Hull.Ward, x + 14000, y);
            d.CivicFixture(seat, Hull.Worker, x + 26000, y, 12);
            CivicAction(d, seat, mentor, FieldOp.Deploy);
            Until(d, 10, () => Actor(d, seat, mentor).Veteran > 0, "Mentor never qualified");
            Advance(d, d.Config.WorksSeat - 1);
            Require(!Actor(d, seat, ward).Detail.Fitted, "Immediate qualification transfer");
            if (Scenario.Situation.WantsPreparationMarker("raw-civicward-44c24093b9771a06"))
                Scenario.Situation.MarkPreparation("raw-civicward-44c24093b9771a06",d,new RawPreparationMarker44c24093b9771a06(seat, ward, mentor, x, y, ticks));
            d.Step();
            Require(ShelterPacket(d, seat).Units.Single(c => c.Id == ward).Detail.Fitted,
                "Replacement did not complete an apprenticeship");
            CivicAction(d, seat, mentor, FieldOp.Pack);
            int left = d.CivicFixture(seat, Hull.Worker, x - 4000, y - 7800, 12);
            int right = d.CivicFixture(seat, Hull.Worker, x + 6000, y - 6000, 12);
            Advance(d, ticks);
            Require(Actor(d, seat, left).Crew.Replacements == 4 && Actor(d, seat, right).Crew.Replacements == 4,
                "Trained replacements could not treat two cases without the mentor");
            if (Scenario.Situation.WantsPreparationMarker("raw-civicward-11dfa5b6772a721a"))
                Scenario.Situation.MarkPreparation("raw-civicward-11dfa5b6772a721a",d,new RawPreparationMarker11dfa5b6772a721a(seat, ward, x, y));
            March(d, seat, ward, (x - 1000, y));
            Require(!Actor(d, seat, ward).Detail.Deployed && Actor(d, seat, ward).Detail.Fitted,
                "March failed to clear cover or erased an earned qualification");
        }

        private static int CivicBerth(RidgeMap map) =>
            map.Scale.Site(Hull.Depot).HalfY + RidgeConvoy.Radius(Hull.Cradle) + RidgeSite.StandPitch;

        internal sealed record CivicCradleOutputs(int Rival, int Ticks, int Hall, int Post, int Vehicle, int RivalGun, int Cradle, int Far, int Seat, int X, int Y);

        private static (Duel Game,CivicCradleOutputs Outputs) AuthorCivicCradle(Duel d, int seat, int x, int y)
        {
            int rival = 1 - seat, ticks = d.Config.RepairTicks;
            int hall = d.CivicFixture(seat, Hull.Hall, x, y - 18000);
            int depotY = y + CivicBerth(d.View(seat).Layout);
            int post = d.CivicFixture(seat, Hull.Depot, x, depotY);
            int vehicle = d.CivicFixture(seat, Hull.Worker, x + 9800, y);
            int rivalGun = d.CivicFixture(rival, Hull.Heavy, x + 15300, y);
            int cradle = d.CivicFixture(seat, Hull.Cradle, x, y);
            int far = d.CivicFixture(seat, Hull.Worker, x - 26000, y, 12);
            return (d,new CivicCradleOutputs(rival,ticks,hall,post,vehicle,rivalGun,cradle,far,seat,x,y));
        }

        private static void CivicCradle(global::System.Func<Duel> originalGame, int seat, int x, int y)
        {
            string? __preparedRecipe=seat switch
            {
                0 => "civic-cradle-0",
                _ => null
            };
            if (__preparedRecipe is string prepared)
            {
                RunPreparedCivicCradle(prepared,seat);
                return;
            }
            var (d,values)=AuthorCivicCradle(originalGame(),seat,x,y);
            if (values.Seat != seat)
                throw new System.IO.InvalidDataException("Changed prepared variant identity.");
            CivicCradle(d,values,null);
        }

        private static void RunPreparedCivicCradle(string recipe, int seat)
        {
            var (d,values)=Scenario.Situation.LoadTimeline<CivicCradleOutputs>(recipe);
            if (values.Seat != seat)
                throw new System.IO.InvalidDataException("Changed prepared variant identity.");
            CivicCradle(d,values,recipe);
        }

        private static void CivicCradle(Duel d,CivicCradleOutputs values,string? __preparedRecipe)
        {
            var rival=values.Rival;
            var ticks=values.Ticks;
            var hall=values.Hall;
            var post=values.Post;
            var vehicle=values.Vehicle;
            var rivalGun=values.RivalGun;
            var cradle=values.Cradle;
            var far=values.Far;
            var seat=values.Seat;
            var x=values.X;
            var y=values.Y;
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            CivicAction(d, seat, cradle, FieldOp.Recover, far, false);
            CivicAction(d, seat, cradle, FieldOp.Recover, vehicle, false);
            CivicAction(d, seat, cradle, FieldOp.BridgeKit, hall);
            Advance(d, ticks);
            Require(Actor(d, seat, cradle).Detail.Fitted, "No bridge refit");
            if (Scenario.Situation.WantsPreparationMarker("raw-civiccradle-fa71f2d5e9c05eba"))
                Scenario.Situation.MarkPreparation("raw-civiccradle-fa71f2d5e9c05eba",d,new RawPreparationMarkerfa71f2d5e9c05eba(seat, cradle, rival, rivalGun, vehicle, x, y, hall, ticks, post));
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
            if (Scenario.Situation.WantsPreparationMarker("raw-civiccradle-8633ba55c6249c19"))
                Scenario.Situation.MarkPreparation("raw-civiccradle-8633ba55c6249c19",d,new RawPreparationMarker8633ba55c6249c19(seat, vehicle, before.X, before.Y, post, cradle, ticks));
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
            if (Scenario.Situation.WantsPreparationMarker("raw-civiccradle-415fab37655ef193"))
                Scenario.Situation.MarkPreparation("raw-civiccradle-415fab37655ef193",d,new RawPreparationMarker415fab37655ef193(door.Id, door.X, door.Y, seat, guest, cradle, post));
            d.StrikeSite(door.Id);
            d.Step();
            Require(At(Actor(d, seat, guest), (door.X, door.Y)), "Evacuation bypassed the only clear exit");
            var v = ShelterPacket(d, seat);
            Require(v.Evacuated == 1 && v.Residents.Length == 0 && v.Units.Single(c => c.Id == guest).Crew.Lineage == guest,
                "Cradle evacuation failed or duplicated a guest");
            CivicAction(d, seat, cradle, FieldOp.Evacuate, post, false);
        }

        private static void CivicHallExit(Duel d, int seat, int x, int y)
        {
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
        }

        internal sealed record CivicBailiffOutputs(int Rival, int DoorX, int DoorY, int Officer, int Gun, int Worker, int Seat, int X, int Y);

        private static (Duel Game,CivicBailiffOutputs Outputs) AuthorCivicBailiff(Duel d, int seat, int x, int y)
        {
            int rival = 1 - seat;
            int post = d.CivicFixture(seat, Hull.Depot, x, y);
            var door = new RidgeSite(Actor(d, seat, post)).Exit(0);
            int officer = d.CivicFixture(seat, Hull.Bailiff, door.X + Math.Sign(door.X - x) * 1800, door.Y + 4000, 50);
            int gun = d.CivicFixture(rival, Hull.Heavy, door.X + Math.Sign(door.X - x) * 8000, door.Y + 4000);
            int worker = d.CivicFixture(rival, Hull.Worker, door.X, door.Y, 12);
            return (d,new CivicBailiffOutputs(rival,door.X,door.Y,officer,gun,worker,seat,x,y));
        }

        private static void CivicBailiff(global::System.Func<Duel> originalGame, int seat, int x, int y)
        {
            string? __preparedRecipe=seat switch
            {
                0 => "civic-bailiff-0",
                _ => null
            };
            if (__preparedRecipe is string prepared)
            {
                RunPreparedCivicBailiff(prepared,seat);
                return;
            }
            var (d,values)=AuthorCivicBailiff(originalGame(),seat,x,y);
            if (values.Seat != seat)
                throw new System.IO.InvalidDataException("Changed prepared variant identity.");
            CivicBailiff(d,values,null);
        }

        private static void RunPreparedCivicBailiff(string recipe, int seat)
        {
            var (d,values)=Scenario.Situation.LoadTimeline<CivicBailiffOutputs>(recipe);
            if (values.Seat != seat)
                throw new System.IO.InvalidDataException("Changed prepared variant identity.");
            CivicBailiff(d,values,recipe);
        }

        private static void CivicBailiff(Duel d,CivicBailiffOutputs values,string? __preparedRecipe)
        {
            var rival=values.Rival;
            var door=(X:values.DoorX,Y:values.DoorY);
            var officer=values.Officer;
            var gun=values.Gun;
            var worker=values.Worker;
            var seat=values.Seat;
            var x=values.X;
            var y=values.Y;
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            int money = d.View(seat).Stock;
            CivicAction(d, seat, officer, FieldOp.Dislodge, gun, false);
            CivicAction(d, seat, officer, FieldOp.Dislodge, worker);
            March(d, rival, worker, (door.X + Math.Sign(door.X - x) * 3500, door.Y));
            d.Step();
            Require(Actor(d, seat, officer).Detail.Mode == FieldOp.None && d.View(seat).Stock == money,
                "Plant followed a departing target");
            if (Scenario.Situation.WantsPreparationMarker("raw-civicbailiff-d8f6541dab1f644d"))
                Scenario.Situation.MarkPreparation("raw-civicbailiff-d8f6541dab1f644d",d,new RawPreparationMarkerd8f6541dab1f644d(rival, worker, door.X, door.Y, seat, officer, x, money, gun, y));
            March(d, rival, worker, door);
            Until(d, 10, () => Actor(d, rival, worker).State == Work.Idle, "Return to blocked exit");
            CivicAction(d, seat, officer, FieldOp.Dislodge, worker);
            int offset = 1800 + RidgeConvoy.Radius(Hull.Bailiff) + RidgeConvoy.Radius(Hull.Worker) + 100;
            int mechanic = d.CivicFixture(seat, Hull.Worker, door.X + Math.Sign(door.X - x) * offset, door.Y + 4000);
            Order(d, seat, Maneuver.Repair, mechanic, officer);
            Advance(d, d.Config.RepairTicks);
            Order(d, seat, Maneuver.Stop, mechanic);
            money -= d.Config.RepairCost;
            CivicShot(d, rival, gun, officer);
            Require(Actor(d, seat, officer).Health > 50, "Expected a hit above pre-repair health");
            if (Scenario.Situation.WantsPreparationMarker("raw-civicbailiff-457e057e5a8d76aa"))
                Scenario.Situation.MarkPreparation("raw-civicbailiff-457e057e5a8d76aa",d,new RawPreparationMarker457e057e5a8d76aa(seat, officer, rival, worker, money, x, y, door.X, door.Y));
            Advance(d, d.Config.CaptureTicks);
            Require(Actor(d, seat, officer).Detail.Mode == FieldOp.None && Actor(d, rival, worker).Seat == rival &&
                d.View(seat).Stock == money, "Bailiff transferred under fire");
            CivicAction(d, seat, officer, FieldOp.Dislodge, worker);
            Advance(d, d.Config.CaptureTicks - 1);
            Require(Actor(d, rival, worker).Seat == rival, "Early Bailiff transfer");
            if (Scenario.Situation.WantsPreparationMarker("raw-civicbailiff-1307a0e4683479d2"))
                Scenario.Situation.MarkPreparation("raw-civicbailiff-1307a0e4683479d2",d,new RawPreparationMarker1307a0e4683479d2(seat, worker, rival, money, x, y, door.X, door.Y, officer));
            d.Step();
            var v = ShelterPacket(d, seat);
            var captured = v.Units.Single(c => c.Crew.Lineage == worker);
            Require(captured.Id != worker && captured.Seat == seat && captured.Health == 12 && captured.Crew.Members == 1 &&
                d.View(rival).Units.All(c => c.Id != worker) && d.View(rival).HonourRoll.All(c => c.Lineage != worker) &&
                v.Stock == money - RidgeGrid.CaptureCost(d.Config.Price(Hull.Worker), d.Config),
                "Captured unit duplicated, healed or unpaid");
            if (Scenario.Situation.WantsPreparationMarker("raw-civicbailiff-9e34b632d51b8155"))
                Scenario.Situation.MarkPreparation("raw-civicbailiff-9e34b632d51b8155",d,new RawPreparationMarker9e34b632d51b8155(captured.Id, x, y, rival, door.X, door.Y, seat, officer, v.Stock));
            d.StageReach(captured.Id, (x, y - 15000));
            int healthy = d.CivicFixture(rival, Hull.Worker, door.X, door.Y);
            CivicAction(d, seat, officer, FieldOp.Dislodge, healthy);
            Advance(d, d.Config.CaptureTicks);
            Require(Actor(d, rival, healthy).State == Work.Move, "Fit obstruction should move without conversion");
            if (Scenario.Situation.WantsPreparationMarker("raw-civicbailiff-d968084c91875906"))
                Scenario.Situation.MarkPreparation("raw-civicbailiff-d968084c91875906",d,new RawPreparationMarkerd968084c91875906(rival, healthy, door.X, door.Y, seat, v.Stock, officer));
            Advance(d, 70);
            Require(!At(Actor(d, rival, healthy), door) && d.View(seat).Stock == v.Stock, "Bailiff displacement or price");
            CivicAction(d, seat, officer, FieldOp.Dislodge, healthy, false);
        }
    }
}
