#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public static partial class RidgeActions
    {
        // The timetable is public even before adoption. A district has three
        // busy shifts followed by two baseline shifts to repay service debt.
        private const int BusyShifts = 3, Shifts = BusyShifts + 2;
        public static int HouseholdTransition(RidgeConfig cfg, int tick)
        {
            int phase = tick / cfg.WorksSeat % Shifts;
            int next = phase < BusyShifts ? BusyShifts : Shifts;
            return (int)Math.Min(int.MaxValue, (long)tick - tick % cfg.WorksSeat + (next - phase) * cfg.WorksSeat);
        }

        public static int HouseholdDemand(RidgeConfig cfg, int tick) =>
            tick / cfg.WorksSeat % Shifts < BusyShifts ? cfg.WorksReserve :
            Math.Min((cfg.WorksReserve + 1) / 2, cfg.DepotPower);

        private static readonly FieldOp[] hire = { FieldOp.Service };
        private static readonly FieldOp[] treatment = { FieldOp.Treat, FieldOp.StandDown };
        private static readonly FieldOp[] repairs = { FieldOp.Repair, FieldOp.StandDown };
        private static readonly FieldOp[] openWard = { FieldOp.Deploy };
        private static readonly FieldOp[] closeWard = { FieldOp.Pack };
        private static readonly FieldOp[] cradleRamps = { FieldOp.Recover, FieldOp.Evacuate, FieldOp.BridgeKit };
        private static readonly FieldOp[] cradleFloats = { FieldOp.BridgeKit };
        private static readonly FieldOp[] bailiff = { FieldOp.Dislodge };
        private static readonly FieldOp[] cancelCivic = { FieldOp.StandDown };

        public static FieldOp[] CivicOptions(DuelView v, Contact actor) =>
            CivicOptions(new RuleQuery(v),actor);

        private static FieldOp[] CivicOptions(RuleQuery v, Contact actor)
        {
            if (v.Own != Side.Custodians || actor.Seat != v.Seat || actor.BuildTicks != 0 || actor.Health <= 0)
                return Array.Empty<FieldOp>();
            bool active = actor.Detail.Mode != FieldOp.None;
            return actor.Kind switch
            {
                Hull.Clinic => !active ? hire : actor.Detail.Mode == FieldOp.Treat ? repairs : treatment,
                Hull.Ward => active ? closeWard : openWard,
                Hull.Cradle => active ? cancelCivic : actor.Detail.Fitted ? cradleFloats : cradleRamps,
                Hull.Bailiff when v.CanOrderSpecialist(actor) => active ? cancelCivic : bailiff,
                _ => Array.Empty<FieldOp>()
            };
        }

        // Measure from actual hulls and foundation faces. Visibility is evaluated
        // against the observer's geometry on orders and live geometry on arrival.
        internal static bool CivicReach(RidgeMap map, in RidgeSite a, in RidgeSite b, int reach)
        {
            bool site=RidgeDesigns.Building(a.Kind), target=RidgeDesigns.Building(b.Kind);
            long dx=Math.Max(0,Math.Abs((long)b.X-a.X)-(site ? a.HalfX : 0)-(target ? b.HalfX : 0));
            long dy=Math.Max(0,Math.Abs((long)b.Y-a.Y)-(site ? a.HalfY : 0)-(target ? b.HalfY : 0));
            long extent=(long)reach+(site ? 0 : map.Scale.Radius(a.Kind))+(target ? 0 : map.Scale.Radius(b.Kind));
            if(dx*dx+dy*dy>extent*extent) return false;
            // The enclosing boxes are exact only at quarter turns. Keep
            // the mobile service radius and test the actual oblique faces.
            if(site && a.Heading%RidgeHeading.QuarterTurn!=0 || target && b.Heading%RidgeHeading.QuarterTurn!=0)
            {
                if(site && target)
                {
                    if(new RidgeBody(a).To(new RidgeBody(b)).Square>extent*extent) return false;
                }
                else if((site ? a.Distance(b.X,b.Y) : b.Distance(a.X,a.Y))>extent) return false;
            }
            return map.Visible(a.X,a.Y,b.X,b.Y);
        }

        internal static bool WardCover(DuelView v, Contact target)
        {
            foreach (var ward in v.Units)
                if (ward.Id != target.Id && ward.Kind == Hull.Ward && ward.Seat == target.Seat &&
                    ward.Health > 0 && ward.Detail.Deployed && ward.State == Work.Idle &&
                    ward.Detail.Mode == FieldOp.Deploy && CivicReach(v.Layout,new RidgeSite(ward),
                        new RidgeSite(target),v.Config.RelaySight)) return true;
            return false;
        }

        internal static bool CivicExit(RidgeMap map, Hull building, int bx, int by,
            Hull kind, int x, int y, Hull product = Hull.Worker, int heading = 0)
        {
            if (building is not (Hull.Base or Hull.Depot or Hull.Hall)) return false;
            return Duel.BlocksCivicDoor(map, RidgeSiting.Site(map,0,0,building,bx,by,heading), product, kind, x, y);
        }

        internal static bool RescueHull(Hull kind) =>
            RidgeStats.Mobile(kind) && !RidgeStats.Marine(kind) && !RidgeDesigns.Landmark(kind) && kind != Hull.Cradle;

        internal const int RampReach = 2 * RidgeSite.Access;

        internal static bool DislodgeTarget(bool hostile, Hull kind, int health, int buildTicks) =>
            hostile && health > 0 && buildTicks == 0 && kind is Hull.Worker or Hull.Scout or Hull.Patrol;

        public static string CivicNeed(DuelView v, Contact actor, FieldOp op, int target) =>
            CivicNeed(new RuleQuery(v),actor,op,target);

        private static string CivicNeed(RuleQuery v, Contact actor, FieldOp op, int target)
        {
            if (Array.IndexOf(CivicOptions(v, actor), op) < 0) return "Action unavailable";
            if (op is FieldOp.Treat or FieldOp.Repair or FieldOp.StandDown or FieldOp.Pack)
                return target == 0 ? "" : "No target needed";
            if (actor.Kind != Hull.Clinic && actor.State != Work.Idle) return "Stop first";
            if (op == FieldOp.Deploy) return target == 0 ? "" : "No target needed";
            var other = v.Contact(target);
            if (other == null || other.Health <= 0 || other.BuildTicks != 0 || other.Id == actor.Id)
                return "Select a completed target";
            if (op == FieldOp.Dislodge)
            {
                if (!DislodgeTarget(v.Hostile(other.Seat), other.Kind, other.Health, other.BuildTicks))
                    return "Select an enemy light machine";
                bool obstructed = false;
                foreach (var c in v.OwnSites)
                    if (c.Seat == v.Seat && c.BuildTicks == 0 && c.Health > 0 &&
                        CivicExit(v.Layout, c.Kind, c.X, c.Y, other.Kind, other.X, other.Y,
                            c.Queued > 0 ? c.Next : Hull.Worker,c.Heading))
                    { obstructed = true; break; }
                if (!obstructed) return "Target must block a friendly exit";
            }
            else if (other.Seat != v.Seat) return "Select a friendly target";
            if (op == FieldOp.Service)
            {
                if (!CampusReport.EmptyWorker(other.Kind, other.Cargo, other.Scrap, other.AmmoPack) ||
                    other.State != Work.Idle || other.Duty != Duty.Off || other.Detail.Mode != FieldOp.None)
                    return "Select an idle, empty operator";
                return "";
            }
            if (!CivicReach(v.Layout,new RidgeSite(actor),new RidgeSite(other),RampReach))
                return "Move alongside with a clear approach";
            switch (op)
            {
                case FieldOp.Recover:
                    if (!RescueHull(other.Kind) || other.State != Work.Idle || other.Detail.Mode != FieldOp.None ||
                        !NeedsService(other)) return "Select a stopped, damaged vehicle";
                    if (v.Stock < v.Config.RepairCost) return "Need repair alloy";
                    break;
                case FieldOp.Evacuate:
                    if (other.Kind is not (Hull.Base or Hull.Depot) || other.HoldPost) return "Release a friendly post";
                    return v.HasResident(target,waiting:true) ? "" : "No waiting residents";
                case FieldOp.BridgeKit:
                    if (other.Kind != Hull.Hall) return "Select a transit hall";
                    break;
            }
            return "";
        }
    }

    public sealed partial class Duel
    {
        private int HouseholdSupply(int seat,int? depotPower=null)
        {
            int power = Config.WorksPower;
            if (power >= Config.WorksReserve) return power;
            if (depotPower.HasValue) return power+depotPower.Value;
            foreach (var site in units.ForSeat(seat).Depots)
                if (site.BuildTicks == 0 && site.Health > 0)
                    power += Config.DepotPower;
            return power;
        }

        private bool CivicClose(Unit a, Unit b, int reach) =>
            RidgeActions.CivicReach(CurrentPassages,
                new RidgeSite(a.Id,a.Seat,a.Kind,a.MapX,a.MapY,a.Heading,Scale),
                new RidgeSite(b.Id,b.Seat,b.Kind,b.MapX,b.MapY,b.Heading,Scale),reach);

        private bool CivicOrder(Unit u, FieldOp op, int target)
        {
            if (op is FieldOp.Pack or FieldOp.StandDown)
            {
                CivicRelease(u);
                return true;
            }
            if (u.Kind == Hull.Clinic)
            {
                if (op == FieldOp.Service)
                {
                    var crew = Find(target);
                    if (crew == null || !Stationary(crew) || !RepairApproach(crew, u, false)) return false;
                    ReleaseTask(crew);
                    crew.Detail = new FieldDetail { Mode = FieldOp.Service, Target = u.Id };
                    crew.Duty = Duty.Off;
                    crew.Standby = Standby.Ready;
                    if (crew.Path?.Count > 0) crew.State = Work.Move;
                    u.FieldTarget = crew.Id;
                    op = FieldOp.Treat;
                }
                u.FieldMode = op;
                u.FieldTotal = u.FieldLeft = Config.RepairTicks;
                u.FieldDeployed = false;
                u.Standby = Standby.Ready;
                return true;
            }
            if (!Stationary(u)) return false;
            var subject = Find(target);
            ReleaseTask(u);
            RidgeStop(u);
            u.Duty = Duty.Off;
            u.FieldMode = op;
            u.FieldTarget = target;
            u.FieldTotal = u.FieldLeft = op == FieldOp.Dislodge ? Config.CaptureTicks : Config.RepairTicks;
            if (u.Kind != Hull.Ward)
            {
                u.FieldDeployed = true;
                u.RepairTerms = Config;
                u.FieldOriginX = subject!.MapX;
                u.FieldOriginY = subject.MapY;
            }
            return true;
        }

        private void CivicRelease(Unit u)
        {
            switch (u.Kind)
            {
                case Hull.Worker when u.Detail.Mode == FieldOp.Service:
                    var clinic = Find(u.Detail.Target);
                    if (clinic?.Kind == Hull.Clinic && clinic.Detail.Target == u.Id)
                    {
                        clinic.Detail = new FieldDetail { Charge = clinic.Detail.Charge, Offline = clinic.Detail.Offline };
                        clinic.Standby = Standby.Ready;
                    }
                    u.Detail = default;
                    break;
                case Hull.Clinic:
                    var worker = Find(u.Detail.Target);
                    if (worker?.Kind == Hull.Worker && worker.Detail.Mode == FieldOp.Service && worker.Detail.Target == u.Id)
                    {
                        worker.Detail = default;
                        worker.RepairTerms = null;
                        RidgeStop(worker);
                        worker.State = Work.Idle;
                    }
                    u.Detail = new FieldDetail { Charge = u.Detail.Charge, Offline = u.Detail.Offline };
                    u.Standby = Standby.Ready;
                    break;
                case Hull.Ward:
                    u.RepairTerms = null;
                    u.Detail = new FieldDetail { Fitted = u.Detail.Fitted, Load = u.Detail.Load };
                    u.Standby = Standby.Ready;
                    break;
                case Hull.Cradle:
                    u.RepairTerms = null;
                    u.Detail = new FieldDetail { Fitted = u.Detail.Fitted };
                    break;
                case Hull.Bailiff:
                    u.RepairTerms = null;
                    u.Detail = default;
                    break;
            }
        }

        // Grid allocation runs before and after the volley and again for
        // previews. Only the surviving post-volley plan commits energy.
        private struct ClinicFeed
        {
            internal Unit Site;
            internal bool Staffed;
            internal int Charge, Partner;
        }

        private readonly List<ClinicFeed>[] clinicFeeds;
        private readonly List<ClinicFeed> clinicForecast = new List<ClinicFeed>();
        private readonly List<Unit> civicTeams = new List<Unit>();

        private Unit? ClinicOperator(Unit site)
        {
            var worker = Find(site.Detail.Target);
            return worker != null && worker.Kind == Hull.Worker && worker.Health > 0 &&
                worker.Seat == site.Seat && worker.Detail.Mode == FieldOp.Service && worker.Detail.Target == site.Id
                ? worker : null;
        }

        private void CivicBudget(int seat, GridBudget budget,bool clinics,SurveyCost? cost)
        {
            var plans = budget == grid[seat] ? clinicFeeds[seat] : clinicForecast;
            plans.Clear();
            if (!clinics || sides[seat] != Side.Custodians) return;
            int draw = Config.ClinicPower, capacity = 2 * draw * Config.WorksSeat;
            bool reserve = study[seat].Branch == 2, mutual = study[seat].Branch == 1;
            foreach (var site in units.ForSeat(seat).Clinics)
            {
                if(cost!=null) cost.SpecialSites++;
                if (site.Health <= 0 || site.BuildTicks != 0) continue;
                var worker = ClinicOperator(site);
                var plan = new ClinicFeed
                {
                    Site = site,
                    Charge = reserve ? Math.Min(site.Detail.Charge, capacity) : 0,
                    Staffed = worker != null && Stationary(worker) && RepairReach(worker, site)
                };
                // Every clinic gets first consideration for its basic load.
                // An idle clinic may yield its live circuit to one neighbour.
                budget.Request(site.Id, draw, 0);
                plans.Add(plan);
            }
            for (int i = 0; i < plans.Count; i++)
            {
                if(cost!=null) cost.ClinicPlans++;
                var p = plans[i];
                bool held = budget.Held.ContainsKey(p.Site.Id);
                if (!p.Staffed && !held) continue;
                if (p.Staffed) budget.PowerDemand += draw;
                int need = (held ? draw : 0) + (p.Staffed ? draw : 0);
                int live = Math.Min(need, budget.PowerSupply - budget.PowerUsed);
                if (live + p.Charge >= need)
                {
                    budget.PowerUsed += live;
                    p.Charge -= need - live;
                    budget.Held.Remove(p.Site.Id);
                }
                else if (!held && mutual)
                {
                    for (int j = 0; j < plans.Count; j++)
                    {
                        if(cost!=null) cost.ClinicPlans++;
                        var donor = plans[j];
                        if (donor.Staffed || donor.Partner != 0 || budget.Held.ContainsKey(donor.Site.Id) ||
                            !CivicClose(p.Site, donor.Site, Config.RelaySight)) continue;
                        donor.Partner = p.Site.Id;
                        p.Partner = donor.Site.Id;
                        budget.Held.Add(donor.Site.Id, RidgeGrid.Power);
                        plans[j] = donor;
                        break;
                    }
                    if (p.Partner == 0) budget.Held.Add(p.Site.Id, RidgeGrid.Power);
                }
                else budget.Held[p.Site.Id] = RidgeGrid.Power;
                plans[i] = p;
            }
            if (!reserve) return;
            // A stored MW-tick always costs a real MW-tick from the surplus.
            for (int i = 0; i < plans.Count; i++)
            {
                if(cost!=null) cost.ClinicPlans++;
                var p = plans[i];
                if (budget.Held.ContainsKey(p.Site.Id)) continue;
                int charge = Math.Min(Math.Min(capacity - p.Charge, draw), budget.PowerSupply - budget.PowerUsed);
                budget.PowerDemand += charge;
                budget.PowerUsed += charge;
                p.Charge += charge;
                plans[i] = p;
            }
        }

        private Dictionary<int,int>? ClinicPartners(int seat,SurveyCost? cost)
        {
            Dictionary<int,int>? result=null;
            if(cost!=null) cost.ClinicPlans+=clinicForecast.Count;
            foreach(var plan in clinicForecast)
                if(plan.Site.Seat==seat) (result??=new Dictionary<int,int>())[plan.Site.Id]=plan.Partner;
            return result;
        }

        private void ClinicStep(ClinicFeed plan)
        {
            var site = plan.Site;
            site.FieldCharge = plan.Charge;
            site.FieldPartner = plan.Partner;
            site.FieldOffline = !GridRuns(site);
            if (site.Detail.Mode == FieldOp.None) return;
            var worker = ClinicOperator(site);
            if (worker == null || !plan.Staffed && worker.State != Work.Move)
            {
                CivicRelease(site);
                return;
            }
            if (!plan.Staffed || site.Detail.Offline) return;
            if (site.Detail.Left > 0 && --site.FieldLeft > 0) return;
            if (site.Detail.Deployed)
            {
                var patient = CivicPatient(site, site.Detail.Mode, false, out _);
                if (patient != null && !CivicPatch(worker, patient, worker.RepairTerms ?? Config, site))
                {
                    site.FieldLeft = 1;
                    return;
                }
            }
            site.Standby = Standby.Ready;
            site.FieldDeployed = true;
            worker.RepairTerms = Config;
            site.FieldTotal = site.FieldLeft = Config.RepairTicks;
        }

        // A treatment shift restores a depleted crew. The repair shift can
        // mend its chassis afterwards, or fix a neighbouring building.
        private Unit? CivicPatient(Unit site, FieldOp mode, bool dual, out Unit? second)
        {
            Unit? choice = null;
            second=null;
            var cells=PositionCandidates();
            using var queryStorage=new RidgeCapacity.Scratch<uint>(cells?.Words ?? 0);
            Span<uint> rows=queryStorage.Items;
            if(cells!=null)
            {
                // CivicReach measures from each building's face or mobile
                // radius. Bound both contributions before its exact test.
                int radius=(int)Math.Min(int.MaxValue,(long)Config.RelaySight+2L*Scale.MaximumBodyExtent);
                cells.Targets(rows,site.MapX,site.MapY,radius);
            }
            var scan=new CandidateRows(rows,units.Count);
            for(int i=scan.Next();i>=0;i=scan.Next())
            {
                var p=units[i];
                if (p.Seat != site.Seat || p == site || p.Health <= 0 || !NeedsService(p) ||
                    p.BuildTicks != 0 || RidgeStats.Marine(p.Kind) || p.Kind == Hull.Dock ||
                    RidgeStats.Mobile(p.Kind) && !Stationary(p)) continue;
                if (mode == FieldOp.Treat && (p.Health>=p.Maximum ||
                    CrewStatus(p).Members >= CrewInfo.Complement(p.Kind))) continue;
                // Stable best two in roster order. A tie never displaces
                // an earlier patient with the same remaining health ratio.
                bool first=choice==null || (long)p.Health*choice.Maximum < (long)choice.Health*p.Maximum;
                if(!first && (!dual || second!=null &&
                    (long)p.Health*second.Maximum >= (long)second.Health*p.Maximum)) continue;
                if(!CivicClose(site,p,Config.RelaySight)) continue;
                if(first)
                {
                    if(dual) second=choice;
                    choice=p;
                }
                else second=p;
            }
            return choice;
        }

        // Each automatic patch checks the live reserve at payment. A staffed
        // clinic reports the hold on the site but credits the worker. A Cradle
        // recovery has an explicit target and can spend the reserve.
        private bool CivicPatch(Unit operatorUnit, Unit patient, RidgeConfig terms, Unit? automaticSite = null)
        {
            bool mechanical=automaticSite==null || automaticSite.Detail.Mode==FieldOp.Repair;
            if (patient.Health<=0 || !(mechanical ? NeedsService(patient) : patient.Health<patient.Maximum)) return false;
            int reserve = automaticSite == null ? 0 : keepAlloy[operatorUnit.Seat];
            if (stock[operatorUnit.Seat] - terms.RepairCost < reserve)
            {
                if (automaticSite != null) automaticSite.Standby = Standby.Budget;
                return false;
            }
            if (automaticSite != null) automaticSite.Standby = Standby.Ready;
            stock[operatorUnit.Seat] -= terms.RepairCost;
            FinishService(operatorUnit,patient,terms,mechanical,credit:true);
            return true;
        }

        private static bool WardOnDuty(Unit u) => u.Kind == Hull.Ward && u.Health > 0 &&
            u.Detail.Mode == FieldOp.Deploy && u.Detail.Deployed && Stationary(u);

        private bool WardCover(Unit target)
        {
            foreach (var ward in units.ForSeat(target.Seat).Wards)
                if (ward != target && WardOnDuty(ward) &&
                    CivicClose(ward, target, Config.RelaySight)) return true;
            return false;
        }

        private bool DualTriage(Unit ward)
        {
            var crew = CrewStatus(ward);
            if (!Config.Progression) return false;
            if (crew.Originals > 0) return ward.Veteran > 0;
            // A qualification belongs to living operators. The replacement
            // counter follows the same round-robin turnover as CrewRecord.
            if (ward.Detail.Fitted && crew.Replacements - ward.Detail.Load < crew.Members) return true;
            ward.FieldFitted = false;
            foreach (var mentor in units.ForSeat(ward.Seat).Wards)
            {
                if (mentor == ward || !WardOnDuty(mentor) ||
                    mentor.Veteran == 0 || CrewStatus(mentor).Originals == 0 ||
                    !CivicClose(ward, mentor, Config.RelaySight)) continue;
                if (++ward.FieldCharge < Config.WorksSeat) return false;
                ward.FieldCharge = 0;
                ward.FieldLoad = crew.Replacements;
                ward.FieldFitted = true;
                return true;
            }
            ward.FieldCharge = 0;
            return false;
        }

        private void WardStep(Unit ward)
        {
            if (!ward.Detail.Deployed)
            {
                if (--ward.FieldLeft > 0) return;
                ward.FieldDeployed = true;
            }
            bool dual = DualTriage(ward);
            var patient = CivicPatient(ward, FieldOp.Treat, dual, out var second);
            if (patient == null)
            {
                ward.FieldLeft = ward.FieldTotal = ward.FieldTarget = ward.FieldPartner = 0;
                ward.RepairTerms = null;
                ward.Standby = Standby.Ready;
                return;
            }
            if (ward.Detail.Target != patient.Id || ward.Detail.Partner != (second?.Id ?? 0) || ward.Detail.Left == 0)
            {
                ward.FieldTarget = patient.Id;
                ward.FieldPartner = second?.Id ?? 0;
                ward.RepairTerms = Config;
                ward.Standby = Standby.Ready;
                ward.FieldLeft = ward.FieldTotal = Config.RepairTicks;
            }
            if (--ward.FieldLeft > 0) return;
            var terms = ward.RepairTerms ?? Config;
            if (!CivicPatch(ward, patient, terms, ward))
            {
                ward.FieldLeft = 1;
                return;
            }
            if (second != null) CivicPatch(ward, second, terms, ward);
            ward.RepairTerms = null;
        }

        // A queued Cradle can be obstructed several metres beyond the
        // ordinary foot exit. Use the dispatcher's doors and separation.
        internal static bool BlocksCivicDoor(RidgeMap map, RidgeSite site, Hull product, Hull kind, int x, int y)
        {
            for (int i = 0; i < RidgeSite.ExitCount; i++)
            {
                var door = RidgeConvoy.Door(site, product, i);
                if (TargetOverlap(product, door.X, door.Y, kind, x, y,map.Scale) &&
                    RidgeConvoy.Fits(map, product, door.X, door.Y) && map.Visible(x, y, site.X, site.Y)) return true;
            }
            return false;
        }

        private static Hull CivicDispatch(Unit site) =>
            site.Training.Count > 0 ? site.Training.Peek().Kind : Hull.Worker;

        // Never teleport a rescued or displaced chassis. Choose an empty
        // destination with a clear swept path, then use its ordinary motion.
        private bool RampMove(Unit vehicle, Unit source, bool pull)
        {
            double bearing = Math.Atan2(vehicle.Y - source.Y, vehicle.X - source.X);
            if (pull) bearing += Math.PI;
            var product = CivicDispatch(source);
            int reach = pull ? RidgeActions.RampReach : Math.Max(RidgeActions.RampReach,
                Gap(product, vehicle.Kind,Scale) + RidgeSite.Access);
            for (int i = 0; i < (pull ? 16 : 32); i++)
            {
                int side = i % 2 == 0 ? 1 : -1;
                double angle = bearing + side * ((i % 16 + 1) / 2) * Math.PI / 8;
                int distance = reach * (1 + i / 16);
                int x = Round(vehicle.X + distance * Math.Cos(angle));
                int y = Round(vehicle.Y + distance * Math.Sin(angle));
                if (!pull && BlocksCivicDoor(CurrentPassages, SiteOf(source), product, vehicle.Kind, x, y)) continue;
                if (!RidgeOpen(vehicle, x, y) || Assigned(vehicle, x, y) ||
                    !RidgeConvoy.Clear(CurrentPassages, vehicle.Kind, vehicle.X, vehicle.Y, x, y) ||
                    !RidgeRoute(vehicle, x, y)) continue;
                ReleaseTask(vehicle);
                vehicle.Duty = Duty.Off;
                vehicle.Standby = Standby.Ready;
                vehicle.State = Work.Move;
                return true;
            }
            return false;
        }

        // A blocked ramp keeps its occupants and its position. Neither a
        // closed door nor a shortfall can create a second release or payment.
        private bool CradleComplete(Unit u, Unit other)
        {
            switch (u.Detail.Mode)
            {
                case FieldOp.BridgeKit:
                    if (other.Kind == Hull.Hall) u.FieldFitted = !u.Detail.Fitted;
                    return true;
                case FieldOp.Recover:
                    var terms = u.RepairTerms ?? Config;
                    if (!Stationary(other) || other.Detail.Mode != FieldOp.None ||
                        !NeedsService(other)) return true;
                    if (stock[u.Seat] < terms.RepairCost || !RampMove(other, u, true)) return false;
                    CivicPatch(u, other, terms);
                    return true;
                case FieldOp.Evacuate:
                    var q = other.Room;
                    if (q == null || q.Hold) return true;
                    for (int i = 0; i < q.Guests.Count; i++)
                    {
                        var guest = q.Guests[i];
                        if (guest.Leaving) continue;
                        if (!TryLeave(q, guest.Crew)) return false;
                        q.Guests.RemoveAt(i);
                        if (!q.Guests.Exists(g => !g.Leaving)) return true;
                        u.FieldLeft = u.Detail.Total;
                        return false;
                    }
                    return true;
                default: return true;
            }
        }

        private Unit? BlockedBy(int seat, Unit vehicle)
        {
            foreach (var site in units)
                if (site.Seat == seat && site.BuildTicks == 0 && site.Health > 0 &&
                    RidgeActions.CivicExit(CurrentPassages, site.Kind, site.MapX, site.MapY,
                        vehicle.Kind, vehicle.MapX, vehicle.MapY, CivicDispatch(site),site.Heading)) return site;
            return null;
        }

        private void BailiffComplete(Unit u, Unit other, Unit exit)
        {
            if (!Stationary(other)) return;
            var terms = u.RepairTerms ?? Config;
            // Only an abandoned, empty light chassis can change hands. A fit
            // machine (or a full roster) gets moved away from the exit.
            if (!RidgeShelter.BelowTrigger(Config,other.Health,other.Maximum) ||
                other.Cargo + other.AmmoPack + other.Scrap != 0 ||
                other.Detail.Mode != FieldOp.None || CaptureCheck(u, other.Kind, terms) != Standby.Ready)
            {
                RampMove(other, exit, false);
                return;
            }
            stock[u.Seat] -= RidgeGrid.CaptureCost(terms.Price(other.Kind), terms);
            rare[u.Seat] -= RidgeGrid.CaptureCost(terms.RareCost(other.Kind), terms);
            ReleaseTask(other);
            EscortLost(other.Id);
            units.Remove(other);
            var replacement = RidgeAdd(u.Seat, other.Kind, (other.MapX, other.MapY), other.Stats);
            replacement.Health = Math.Clamp((int)((long)replacement.Maximum * other.Health / other.Maximum), 1, replacement.Maximum);
            replacement.Cooldown = other.Cooldown;
            replacement.SalvageBasis = other.SalvageBasis;
            CrewTransfer(other, replacement);
            RidgeCredit(u);
            RidgeReviewFire(false);
        }

        private void PlantedStep(Unit u)
        {
            var other = Find(u.Detail.Target);
            // Recheck the current owner and sight even on the last tick. A
            // target can lose hostility while the ramp is already planted.
            Unit? exit = null;
            if (u.Kind == Hull.Bailiff && u.Detail.Mode == FieldOp.Dislodge && other != null &&
                RidgeActions.DislodgeTarget(Hostile(u.Seat, other.Seat), other.Kind, other.Health, other.BuildTicks) &&
                RidgeVisible(u.Seat, other)) exit = BlockedBy(u.Seat, other);
            if (other != null && other.Health > 0 &&
                other.MapX == u.Detail.OriginX && other.MapY == u.Detail.OriginY &&
                CivicClose(u, other, RidgeActions.RampReach) &&
                (exit != null || u.Kind == Hull.Cradle && u.Detail.Mode != FieldOp.Dislodge))
            {
                if (u.Detail.Left > 0 && --u.FieldLeft > 0) return;
                if (exit != null) BailiffComplete(u, other, exit);
                else if (!CradleComplete(u, other))
                {
                    u.FieldOffline = u.Detail.Left == 0;
                    return;
                }
            }
            CivicRelease(u);
        }

        private void CivicStep(int seat)
        {
            if (sides[seat] != Side.Custodians) return;
            // A rescue can release a resident and a capture changes the field
            // roster. Take the set of active crews once before either happens.
            civicTeams.Clear();
            foreach (var u in units.ForSeat(seat).Civic)
                if (u.Health > 0 && u.Detail.Mode != FieldOp.None) civicTeams.Add(u);
            foreach (var team in civicTeams)
            {
                if (!Stationary(team)) CivicRelease(team);
                else if (team.Kind != Hull.Ward) PlantedStep(team);
            }
            foreach (var plan in clinicFeeds[seat]) ClinicStep(plan);
            foreach (var team in civicTeams)
                if (team.Kind == Hull.Ward && team.Detail.Mode == FieldOp.Deploy) WardStep(team);
        }
    }
}
