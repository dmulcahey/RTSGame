#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public static partial class RidgeActions
    {
        // A crane lifts locally. A second crane across the map does not
        // extend this arm or let a mover pick up a remote building.
        public const int CraneReach = 24000;

        private static readonly FieldOp[] StartConcourse = { FieldOp.Service };
        private static readonly FieldOp[] ParkConcourse = { FieldOp.StandDown };
        private static readonly FieldOp[] PickUp = { FieldOp.MoveShop };
        private static readonly FieldOp[] UndoLift = { FieldOp.Return };
        private static readonly FieldOp[] Loaded = { FieldOp.Relocate, FieldOp.Return, FieldOp.Unload };

        public static FieldOp[] LandmarkOptions(DuelView v, Contact actor)
        {
            if (actor.Kind == Hull.Procession)
                return actor.Detail.Mode == FieldOp.Service ? ParkConcourse : StartConcourse;
            if (actor.Kind != Hull.Mover) return Array.Empty<FieldOp>();
            if (actor.Detail.Load > 0) return Loaded;
            if (actor.Detail.Mode == FieldOp.Pack) return UndoLift;
            return actor.Detail.Mode == FieldOp.None ? PickUp : Array.Empty<FieldOp>();
        }

        public static bool LiftReach(int x, int y, int tx, int ty) => FarNear(x, y, tx, ty, CraneReach);

        private static readonly (int X, int Y)[] LandingSides =
        {
            (1, 0), (-1, 0), (0, 1), (0, -1),
            (1, 1), (-1, 1), (1, -1), (-1, -1)
        };

        // The planner uses the same candidate hardstands on its own survey.
        // Occupation and final grade are checked again as the hook lowers.
        public static IEnumerable<RidgeSite> DropSites(RidgeSite crane, Hull payload, int id)
        {
            if (crane.Kind != Hull.Crane || payload is not (Hull.Workshop or Hull.Radiator)) yield break;
            var shape = RidgeDesigns.Get(payload);
            int dx = crane.HalfX + shape.Width / 2 + 2 * RidgeSite.Access;
            int dy = crane.HalfY + shape.Depth / 2 + 2 * RidgeSite.Access;
            foreach (var side in LandingSides)
            {
                int x = crane.X + side.X * dx * (crane.Seat == 0 ? 1 : -1);
                int y = crane.Y + side.Y * dy;
                if (LiftReach(crane.X, crane.Y, x, y))
                    yield return new RidgeSite(id, crane.Seat, payload, x, y);
            }
        }

        private static bool ReadySite(DuelView v, Contact c, Hull kind) =>
            c.Seat == v.Seat && c.Kind == kind && c.Health > 0 && c.BuildTicks == 0 && !c.Detail.Offline;

        internal static bool OnApron(RidgeSite site, Hull kind, double x, double y)
        {
            if (!RidgeStats.Mobile(kind) || RidgeStats.Marine(kind)) return false;
            int reach = RidgeConvoy.Radius(kind) + RidgeSite.Access;
            return Math.Abs(x - site.X) <= site.HalfX + reach && Math.Abs(y - site.Y) <= site.HalfY + reach;
        }

        private static bool FreeCrane(DuelView v, int id)
        {
            var c = Array.Find(v.Units, item => item.Id == id && ReadySite(v, item, Hull.Crane));
            if (c == null) return false;
            var site = new RidgeSite(c);
            foreach (var enemy in v.Units)
            {
                if (enemy.Seat == v.Seat || enemy.Health <= 0 || enemy.BuildTicks > 0) continue;
                if (OnApron(site, enemy.Kind, enemy.X, enemy.Y)) return false;
                if (v.Config.Damage(enemy.Kind) == 0) continue;
                var p = RidgeTargeting.Point(enemy, c);
                long dx = (long)enemy.X - p.X, dy = (long)enemy.Y - p.Y, reach = v.Config.Range(enemy.Kind);
                if (dx * dx + dy * dy <= reach * reach && v.Layout.FireLine(enemy.X, enemy.Y, p.X, p.Y)) return false;
            }
            return true;
        }

        // This choice must give the same answer on the desk and the host.
        // A short run from a nearby yard and a long haul across the map use
        // the original two IDs. The founding kiln has no matching contact.
        public static (int Origin, int Away) CranePair(DuelView v, int x, int y)
        {
            int home = 0, far = 0;
            long best = (long)CraneReach * CraneReach;
            foreach (var c in v.Units)
            {
                if (!ReadySite(v, c, Hull.Crane)) continue;
                long dx = (long)c.X - x, dy = (long)c.Y - y, d = dx * dx + dy * dy;
                if (d <= best && (home == 0 || d < best || c.Id < home))
                {
                    if (home > 0) far = home;
                    home = c.Id;
                    best = d;
                }
                else far = c.Id;
            }
            return (home, far);
        }

        public static string LandmarkNeed(DuelView v, Contact actor, FieldOp op, int target)
        {
            if (actor.Seat != v.Seat || actor.Health <= 0 || actor.BuildTicks != 0)
                return "Choose your finished project.";
            var d = actor.Detail;
            if (actor.Kind == Hull.Procession)
            {
                if (target != 0) return "Select the Procession itself.";
                if (op == FieldOp.StandDown && d.Mode == FieldOp.Service) return "";
                if (op != FieldOp.Service || d.Mode == FieldOp.Service) return "Choose another service mode.";
                if (v.Config.Progression && v.Doctrine == 0) return "Choose a charter.";
                int sites = 0;
                foreach (var c in v.Units)
                    if (ReadySite(v, c, Hull.Substation)) sites++;
                if (sites < 2) return "Restore both substations.";
                if (v.HomeWorks.Phase != SitePhase.None && (!v.HomeWorks.Online || v.HomeWorks.Arrears > 0))
                    return "Restore home service and clear arrears.";
                int homes = v.HomeWorks.LinkedCivic(v.Own) ?
                    Math.Min(HouseholdDemand(v.Config, v.Tick), v.Config.WorksPower) : 0;
                return v.PowerSupply - homes < v.Config.TrainPower || v.ComputeSupply < v.Config.TrainCompute
                    ? "Restore power and compute." : "";
            }
            if (actor.Kind != Hull.Mover) return "Choose a house mover.";
            if (op == FieldOp.MoveShop)
            {
                if (d.Load != 0 || d.Mode != FieldOp.None) return "Finish or return the current load.";
                var lot = Array.Find(v.Units, c => c.Id == target && c.Seat == v.Seat);
                if (lot == null || lot.Kind is not (Hull.Workshop or Hull.Radiator))
                    return "Choose your satellite workshop or radiator yard.";
                if (lot.BuildTicks != 0 || lot.Health <= 0 || lot.Detail.Offline)
                    return "Finish or restore the site.";
                if (lot.Queued != 0 || lot.Detail.Mode == FieldOp.Service ||
                    Array.Exists(v.Residents, r => r.Host == lot.Id) ||
                    Array.Exists(v.Units, c => c.Seat == v.Seat && (c.BoardingId == lot.Id ||
                        c.Kind == Hull.Parasol && c.Detail.Target == lot.Id && c.Detail.Mode is FieldOp.Cover or FieldOp.Cooling)))
                    return "Finish jobs and clear occupants first.";
                if (Array.Exists(v.Units, c => c.Seat == v.Seat && c.Kind == Hull.Mover &&
                    c.Id != actor.Id && c.Detail.Target == lot.Id)) return "Already assigned to a mover.";
                var pair = CranePair(v, lot.X, lot.Y);
                if (pair.Origin == 0) return $"A crane must be within {CraneReach / 1000} m of the site.";
                if (pair.Away == 0 || v.Config.Progression && v.Doctrine == 0)
                    return "Hold both cranes and choose a doctrine.";
                return FreeCrane(v, pair.Origin) && FreeCrane(v, pair.Away) ? "" : "Clear both crane aprons.";
            }
            if (op == FieldOp.Return && target == 0 && d.Mode == FieldOp.Pack) return "";
            if (d.Load == 0) return "Pack a secondary building first.";
            if (op == FieldOp.Return && target == 0)
                return FreeCrane(v, CranePair(v, d.OriginX, d.OriginY).Origin) ? "" : "Restore the origin crane.";
            if (op == FieldOp.Relocate)
                return FreeCrane(v, target) ? "" : "Choose a working freight crane.";
            if (op == FieldOp.Unload && target == 0)
            {
                if (d.Mode == FieldOp.Unload) return "Already unpacking.";
                return FreeCrane(v, d.Destination) && Array.Exists(v.Units, c => c.Id == d.Destination &&
                    LiftReach(c.X, c.Y, actor.X, actor.Y)) ? "" : "Move within reach of the receiving crane.";
            }
            return "Choose a cargo order.";
        }

        // A shop still occupies a permit while on the crawler. The return
        // claim prevents new foundations but leaves the empty pad traversable.
        internal static int InTransit(DuelView v, Hull kind)
        {
            int count = 0;
            foreach (var c in v.Units)
                if (c.Seat == v.Seat && c.Kind == Hull.Mover && c.Detail.Load > 0 &&
                    c.Detail.Payload == kind) count++;
            return count;
        }

        internal static bool CoversReturnPad(FieldDetail d, RidgeSite site)
        {
            if (d.Load == 0 || d.Payload is not (Hull.Workshop or Hull.Radiator)) return false;
            var design = RidgeDesigns.Get(d.Payload);
            return Math.Abs((long)d.OriginX - site.X) <= site.HalfX + design.Width / 2 &&
                Math.Abs((long)d.OriginY - site.Y) <= site.HalfY + design.Depth / 2;
        }

        internal static bool PadReserved(DuelView v, RidgeSite site)
        {
            if (RidgeFabrication.Reserved(v,site)) return true;
            foreach (var c in v.Units)
                if (c.Seat == v.Seat && c.Kind == Hull.Mover && CoversReturnPad(c.Detail, site)) return true;
            return false;
        }
    }

    public sealed partial class Duel
    {
        private const int LiftStallLimit = 3 * Rate;

        private bool ServiceSupported(int seat)
        {
            if (sides[seat] != Side.Custodians || Config.Progression && study[seat].Branch == 0) return false;
            ref var home = ref works[seat];
            if (home.Phase != SitePhase.None && (!home.Online || home.Arrears > 0)) return false;
            int sites = 0;
            foreach (var site in units)
                if (site.Seat == seat && site.Kind == Hull.Substation && site.BuildTicks == 0 &&
                    site.Health > 0 && !site.Detail.Offline && ++sites == 2) return true;
            return false;
        }

        // Allocate from the same ledger as the home producers, after the
        // residential feeder. Parked concourses have no running charge.
        private void LandmarkBudget(int seat, GridBudget budget)
        {
            if (!ServiceSupported(seat)) return;
            foreach (var u in units)
                if (u.Seat == seat && u.Kind == Hull.Procession && u.Health > 0 && u.Detail.Mode == FieldOp.Service)
                    budget.Request(u.Id, Config.TrainPower, Config.TrainCompute);
        }

        private static void ParkConcourse(Unit u, bool interrupted)
        {
            RidgeStop(u);
            u.State = Work.Idle;
            u.RepairTerms = null;
            u.Detail = new FieldDetail { Deployed = true, Offline = interrupted };
            u.RouteHeld = interrupted;
            u.Standby = interrupted ? Standby.NoReceiver : Standby.Ready;
        }

        private void ConcourseStep(Unit u)
        {
            ref var d = ref u.Detail;
            if (d.Mode != FieldOp.Service) return;
            if (!ServiceSupported(u.Seat) || !GridRuns(u))
            {
                ParkConcourse(u, true);
                return;
            }
            // Serve one stopping vehicle at a time. A manual departure
            // cancels the interval before payment. Keep evacuation open.
            if (u.Path?.Count > 0)
            {
                d.Left = d.Total = d.Target = 0;
                u.RepairTerms = null;
                u.Standby = Standby.Ready;
                return;
            }
            int reach = RidgeConvoy.Radius(u.Kind) + RidgeLayout.LaneHalfWidth + RidgeSite.Access;
            bool InBay(Unit c) => c.Seat == u.Seat && c != u && c.Health > 0 && c.Health < c.Maximum &&
                RidgeStats.Mobile(c.Kind) && !RidgeStats.Marine(c.Kind) && !(c.Path?.Count > 0) &&
                RidgeSees(u, Round(c.X), Round(c.Y), reach);
            var patient = Find(d.Target);
            if (patient == null || !InBay(patient))
            {
                d.Target = d.Left = d.Total = 0;
                u.RepairTerms = null;
                u.Standby = Standby.Ready;
                patient = units.Find(InBay);
                if (patient == null) return;
                d.Target = patient.Id;
                u.RepairTerms = Config;
                d.Total = d.Left = Config.RepairTicks;
            }
            if (d.Left > 1) { d.Left--; return; }
            if (!CivicPatch(u, patient, u.RepairTerms ?? Config, u)) return;
            u.RepairTerms = null;
            d.Left = d.Total = d.Target = 0;
        }

        // Keep the original instance, including scoped stats, damage, rally
        // and ID. While detached it is absent from orders, sight and attacks.
        private sealed class HouseLift
        {
            internal readonly Unit Mover, Lot;
            internal readonly FieldDetail Before;
            internal HouseLift(Unit mover, Unit lot) : this(mover, lot, lot.Detail) { }
            internal HouseLift(Unit mover, Unit lot, FieldDetail before)
            { Mover = mover; Lot = lot; Before = before; }
        }

        private readonly List<HouseLift> houseLifts = new List<HouseLift>();

        private bool PadReserved(RidgeSite site, int except = 0)
        {
            foreach (var c in units)
                if (AssemblyLot(c,out var area) && RidgeFabrication.Intersects(area,site)) return true;
            foreach (var lift in houseLifts)
                if (lift.Mover.Id != except && lift.Mover.Health > 0 &&
                    RidgeActions.CoversReturnPad(lift.Mover.Detail, site)) return true;
            return false;
        }

        // Rival permits may approach an undisclosed claim. They can only
        // discover the physical conflict at the actual bank handoff.
        private bool ReservedLanding(int y)
        {
            foreach (var c in units)
                if (AssemblyLot(c,out var area) && RidgeMap.MeetsLanding(y,area)) return true;
            foreach (var lift in houseLifts)
                if (lift.Mover.Health > 0 && lift.Mover.Detail.Load > 0 &&
                    RidgeMap.MeetsLanding(y, SiteOf(lift.Lot))) return true;
            return false;
        }

        private bool LandmarkReadyToMarch(Unit u)
        {
            if (u.Kind == Hull.Procession)
                return u.Detail.Mode == FieldOp.Service && ServiceSupported(u.Seat) && GridRuns(u);
            return u.Kind != Hull.Mover || u.Detail.Mode is not (FieldOp.Pack or FieldOp.Unload);
        }

        private static void LandmarkMarch(Unit u)
        {
            if (u.Kind == Hull.Procession)
                u.Detail.Target = u.Detail.Left = u.Detail.Total = 0;
            if (u.Kind != Hull.Mover) return;
            if (u.Detail.Load == 0) u.Detail = default;
            else
            {
                // A manual turn changes the route, never the cargo or claim.
                u.Detail.Mode = FieldOp.None;
                u.Detail.Offline = false;
            }
        }

        private static void LandmarkStop(Unit u)
        {
            if (u.Kind == Hull.Procession) ParkConcourse(u, false);
            else if (u.Kind == Hull.Mover)
            {
                if (u.Detail.Mode == FieldOp.Pack) ReverseLift(u);
                else if (u.Detail.Load > 0) HoldFreight(u, Standby.Carrying);
                else if (u.Detail.Mode != FieldOp.Unload) u.Detail = default;
            }
        }

        private static void HoldFreight(Unit u, Standby reason)
        {
            RidgeStop(u);
            u.State = Work.Idle;
            u.Standby = reason;
            u.RouteHeld = u.Detail.Offline = true;
            u.Detail.Mode = FieldOp.None;
            u.Detail.Left = u.Detail.Total = 0;
        }

        private static bool AtHook(Unit mover, Unit crane) =>
            RidgeActions.LiftReach(Round(crane.X), Round(crane.Y), Round(mover.X), Round(mover.Y));

        private Unit? LiftCrane(int seat, int id)
        {
            var crane = Find(id);
            return crane != null && crane.Kind == Hull.Crane && crane.Seat == seat &&
                crane.Health > 0 && crane.BuildTicks == 0 && !crane.Detail.Offline ? crane : null;
        }

        // An exposed landing can be contested by a unit that has reached
        // the crane or a gun covering it. Observe from this side only.
        private bool Denied(Unit crane)
        {
            var site = SiteOf(crane);
            foreach (var enemy in units)
                if (enemy.Seat != crane.Seat && enemy.Health > 0 && enemy.BuildTicks == 0 &&
                    (RidgeActions.OnApron(site, enemy.Kind, enemy.X, enemy.Y) ||
                        enemy.Damage > 0 && InFireRange(enemy, crane)) &&
                    RidgeVisible(crane.Seat, enemy)) return true;
            return false;
        }

        private bool ApproachCrane(Unit mover, Unit crane, bool returning = false)
        {
            if (Denied(crane)) return false;
            var d = mover.Detail;
            var site = SiteOf(crane);
            var map = PassagePlan(mover.Seat, mover.X, mover.Y);
            var pad = returning ? new RidgeSite(d.Load, mover.Seat, d.Payload, d.OriginX, d.OriginY) : default;
            List<RidgeSite>? aprons = null;
            if (!returning && d.Load > 0)
            {
                // Leave at least one legal transfer point for this building.
                // A seemingly shorter trip can park the truck on the only pad.
                aprons = new List<RidgeSite>();
                foreach (var lot in RidgeActions.DropSites(site, d.Payload, d.Load))
                    if (map.Fits(lot) && !RidgeActions.CoversReturnPad(d, lot)) aprons.Add(lot);
                if (aprons.Count == 0) return false;
            }
            bool BlocksPad(double x, double y)
            {
                if (returning) return RidgeConvoy.Blocks(pad, mover.Kind, x, y);
                if (aprons == null) return false;
                foreach (var option in aprons)
                    if (!RidgeConvoy.Blocks(option, mover.Kind, x, y)) return false;
                return true;
            }
            if (AtHook(mover, crane) && !BlocksPad(mover.X, mover.Y))
            {
                RidgeStop(mover);
                mover.State = Work.Idle;
                return true;
            }
            (int X, int Y) best = default;
            double shortest = double.PositiveInfinity;
            for (int i = 0; i < RidgeSite.ExitCount; i++)
            {
                var p = RidgeConvoy.Door(site, mover.Kind, i);
                if (BlocksPad(p.X, p.Y) || Distance2(mover, p.X, p.Y) >= shortest * shortest ||
                    !RidgeActions.LiftReach(site.X, site.Y, p.X, p.Y) || Assigned(mover, p.X, p.Y)) continue;
                var path = FieldRoute(mover, p.X, p.Y, map);
                if (path == null || !SafeTrip(mover, path)) continue;
                double distance = RidgeStanding.RouteLength(mover.X, mover.Y, path);
                if (distance < shortest) { best = p; shortest = distance; }
            }
            if (double.IsPositiveInfinity(shortest) || !RidgeRoute(mover, best.X, best.Y)) return false;
            mover.State = Work.Move;
            return true;
        }

        private bool LandmarkOrder(Unit u, FieldOp op, int target)
        {
            // Operate already validated this request against the owner's report.
            ref var d = ref u.Detail;
            if (u.Kind == Hull.Procession)
            {
                if (op == FieldOp.Service)
                {
                    d = new FieldDetail { Mode = FieldOp.Service };
                    u.RouteHeld = false;
                    u.Standby = Standby.Ready;
                }
                else ParkConcourse(u, false);
                return true;
            }
            if (op == FieldOp.MoveShop)
            {
                var lot = Find(target)!;
                var pair = RidgeActions.CranePair(RidgeView(u.Seat), Round(lot.X), Round(lot.Y));
                var origin = LiftCrane(u.Seat, pair.Origin);
                var away = LiftCrane(u.Seat, pair.Away);
                if (origin == null || away == null || Denied(away) || !ApproachCrane(u, origin)) return false;
                d = new FieldDetail { Mode = op, Target = target, Partner = origin.Id, Destination = away.Id,
                    OriginX = Round(lot.X), OriginY = Round(lot.Y) };
                u.RouteHeld = false;
                u.Standby = Standby.Ready;
                return true;
            }
            if (d.Mode == FieldOp.Pack)
            {
                ReverseLift(u);
                return true;
            }
            if (op == FieldOp.Unload)
            {
                var receiver = LiftCrane(u.Seat, d.Destination);
                if (receiver == null || Denied(receiver)) return false;
                return BeginUnload(u, receiver);
            }
            int crane = op == FieldOp.Return ? RidgeActions.CranePair(RidgeView(u.Seat), d.OriginX, d.OriginY).Origin : target;
            if (d.Destination == crane && d.Mode == FieldOp.Unload) return true;
            return SendFreight(u, crane, op == FieldOp.Return || crane == d.Partner);
        }

        private static void ReverseLift(Unit u)
        {
            // Before departure the building is still physically present.
            // Undo only the work actually done. The remote crane is irrelevant.
            ref var d = ref u.Detail;
            d.Mode = FieldOp.Unload;
            d.Returning = true;
            d.Total = d.Left = Math.Max(1, d.Total - d.Left);
            d.Destination = d.Partner;
        }

        private void PickupStep(Unit u)
        {
            ref var d = ref u.Detail;
            var origin = LiftCrane(u.Seat, d.Partner);
            var away = LiftCrane(u.Seat, d.Destination);
            var lot = Find(d.Target);
            bool travelling = u.Path?.Count > 0;
            if (travelling && origin != null && away != null && lot != null && (Tick + u.Id) % Rate != 0) return;
            if (origin == null || away == null || Denied(origin) || Denied(away) ||
                (travelling ? u.Stalled >= LiftStallLimit || !SafeTrip(u, u.Path) : u.RouteHeld || !AtHook(u, origin)) ||
                lot == null || lot.Health <= 0 || lot.BuildTicks != 0 || lot.Detail.Offline || !AtHook(lot, origin) ||
                lot.Training.Count > 0 || lot.Detail.Mode == FieldOp.Service || Post(lot)?.Guests.Count > 0 ||
                units.Exists(c => c.Seat == u.Seat && (Boarding(c, lot.Id) ||
                    c.Kind == Hull.Parasol && c.Detail.Target == lot.Id && c.Detail.Mode is FieldOp.Cover or FieldOp.Cooling)))
            {
                ClearLift(u);
                u.RouteHeld = true;
                u.Standby = Standby.NoReceiver;
                return;
            }
            if (travelling) return;
            houseLifts.Add(new HouseLift(u, lot));
            lot.Detail.Offline = true;
            lot.Detail.Mode = FieldOp.Pack;
            lot.Detail.Partner = u.Id;
            d.Mode = FieldOp.Pack;
            d.Total = d.Left = Faster(u.Seat, Side.FarShore, 1, Config.Duration(lot.Kind));
        }

        private bool SendFreight(Unit u, int craneId, bool home)
        {
            var crane = LiftCrane(u.Seat, craneId);
            if (crane == null || !ApproachCrane(u, crane, home)) return false;
            ref var d = ref u.Detail;
            if (home) d.Partner = craneId;
            d.Destination = craneId;
            d.Mode = home ? FieldOp.Return : FieldOp.Relocate;
            d.Returning = home;
            d.Left = d.Total = 0;
            d.SurveyX = d.SurveyY = 0;
            d.Offline = u.RouteHeld = false;
            u.Standby = home ? Standby.Returning : Standby.Carrying;
            return true;
        }

        private void ReturnOrHold(Unit u)
        {
            if (!u.Detail.Returning)
            {
                var home = RidgeActions.CranePair(RidgeView(u.Seat), u.Detail.OriginX, u.Detail.OriginY);
                if (home.Origin != 0 && SendFreight(u, home.Origin, true)) return;
            }
            HoldFreight(u, Standby.NoReceiver);
        }

        // The far crane must clear a real footprint. A carrier returning
        // home can use only its own reserved footprint, never a second copy.
        private bool FreeApron(Unit u, RidgeSite site)
        {
            if (!CurrentPassages.Fits(site) || MeetsActiveBridge(site) || PadReserved(site, u.Id)) return false;
            foreach (var actor in units)
                if (actor.Health > 0 && OccupiesSite(site, actor.Kind, actor.X, actor.Y)) return false;
            foreach (var wreck in wrecks)
                if (site.Contains(wreck.X, wreck.Y)) return false;
            return true;
        }

        private bool BeginUnload(Unit u, Unit receiver)
        {
            ref var d = ref u.Detail;
            var pads = d.Returning ? new[] { new RidgeSite(d.Load, u.Seat, d.Payload, d.OriginX, d.OriginY) } :
                RidgeActions.DropSites(SiteOf(receiver), d.Payload, d.Load);
            foreach (var lot in pads)
            {
                if (!RidgeActions.LiftReach(Round(receiver.X), Round(receiver.Y), lot.X, lot.Y)) continue;
                if (!d.Returning && RidgeActions.CoversReturnPad(d, lot)) continue;
                if (!FreeApron(u, lot)) continue;
                RidgeStop(u);
                u.State = Work.Idle;
                u.Standby = Standby.Ready;
                u.RouteHeld = d.Offline = false;
                d.Mode = FieldOp.Unload;
                d.SurveyX = lot.X;
                d.SurveyY = lot.Y;
                d.Total = d.Left = Config.Duration(d.Payload);
                return true;
            }
            return false;
        }

        private static void ClearLift(Unit u)
        {
            RidgeStop(u);
            u.Detail = default;
            u.State = Work.Idle;
            u.RouteHeld = false;
            u.Standby = Standby.Ready;
        }

        // While the building is still on its pad, destroying the truck
        // cannot erase it, restore it for free or make a second building.
        // The local crane can reverse the partially completed work alone.
        private bool PackStep(HouseLift lift)
        {
            var u = lift.Mover;
            var lot = lift.Lot;
            ref var d = ref u.Detail;
            if (lot.Health <= 0)
            {
                ClearLift(u);
                return true;
            }
            var origin = LiftCrane(u.Seat, d.Partner);
            if (!d.Returning)
            {
                var destination = LiftCrane(u.Seat, d.Destination);
                if (u.Health <= 0 || origin == null || Denied(origin) ||
                    destination == null || Denied(destination)) ReverseLift(u);
            }
            if (origin == null)
            {
                origin = units.Find(c => c.Seat == u.Seat && c.Kind == Hull.Crane &&
                    c.Health > 0 && c.BuildTicks == 0 && !c.Detail.Offline && AtHook(lot, c));
                if (origin != null) d.Partner = d.Destination = origin.Id;
            }
            if (origin == null || Denied(origin))
            {
                u.Standby = Standby.NoReceiver;
                d.Offline = u.RouteHeld = true;
                return false;
            }
            u.Standby = Standby.Ready;
            d.Offline = u.RouteHeld = false;
            if (--d.Left > 0) return false;
            if (d.Returning)
            {
                lot.Detail = lift.Before;
                ClearLift(u);
                return true;
            }

            // Hand off from the physical site to exactly one carrier.
            // Withdraw the footprint before finding the route away.
            d.Load = lot.Id;
            d.Payload = lot.Kind;
            d.Health = lot.Health;
            d.Maximum = lot.Maximum;
            units.Remove(lot);
            RefreshBuildings();
            if (!SendFreight(u, d.Destination, false)) HoldFreight(u, Standby.Unsafe);
            return false;
        }

        private bool FreightStep(HouseLift lift)
        {
            var u = lift.Mover;
            if (u.Health <= 0) return true; // the detached cargo was lost with its carrier
            ref var d = ref u.Detail;
            if (d.Mode == FieldOp.None && d.Offline) return false; // explicit stop or waiting for a new order
            var receiver = LiftCrane(u.Seat, d.Destination);
            if (receiver == null || Denied(receiver))
            {
                ReturnOrHold(u);
                return false;
            }
            if (d.Mode == FieldOp.None) return false; // manual detour
            if (u.Path?.Count > 0)
            {
                if (u.Stalled >= LiftStallLimit) HoldFreight(u, Standby.Stalled);
                else if ((Tick + u.Id) % Rate == 0 && !SafeTrip(u, u.Path))
                    HoldFreight(u, Standby.Unsafe);
                return false;
            }
            if (u.RouteHeld || !AtHook(u, receiver))
            {
                HoldFreight(u, Standby.Unsafe);
                return false;
            }
            if (d.Mode != FieldOp.Unload)
            {
                if (!BeginUnload(u, receiver)) HoldFreight(u, Standby.NoLane);
                return false;
            }
            if (--d.Left > 0) return false;
            var pad = new RidgeSite(d.Load, u.Seat, d.Payload, d.SurveyX, d.SurveyY);
            if (!FreeApron(u, pad))
            {
                HoldFreight(u, Standby.NoLane);
                return false;
            }

            // No creation, health reset, free refill or new stats roll.
            var lot = lift.Lot;
            lot.X = lot.TargetX = pad.X;
            lot.Y = lot.TargetY = pad.Y;
            lot.Detail = lift.Before;
            RidgeApplyStats(lot);
            units.Add(lot);
            ClearLift(u);
            RefreshBuildings();
            return true;
        }

        private void LandmarkStep(int seat)
        {
            foreach (var u in units)
            {
                if (u.Seat != seat || u.Health <= 0 || u.BuildTicks > 0) continue;
                if (u.Kind == Hull.Procession) ConcourseStep(u);
                else if (u.Kind == Hull.Mover && u.Detail.Mode == FieldOp.MoveShop) PickupStep(u);
            }
            // Only the lift pass changes the live roster.
            for (int i = houseLifts.Count - 1; i >= 0; i--)
            {
                var lift = houseLifts[i];
                if (lift.Mover.Seat != seat) continue;
                if (lift.Mover.Detail.Load == 0 ? PackStep(lift) : FreightStep(lift))
                    houseLifts.RemoveAt(i);
            }
        }
    }
}
