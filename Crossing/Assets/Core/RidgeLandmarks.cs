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

        public static FieldOp[] LandmarkOptions(DuelView v, Contact actor) => LandmarkOptions(actor);

        private static FieldOp[] LandmarkOptions(Contact actor)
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
            var shape = crane.Scale.Site(payload);
            int dx = crane.LocalHalfX + shape.Width / 2 + 2 * RidgeSite.Access;
            int dy = crane.LocalHalfY + shape.Depth / 2 + 2 * RidgeSite.Access;
            foreach (var side in LandingSides)
            {
                var (x,y) = crane.ToWorld(side.X * dx * crane.Forward,side.Y * dy);
                if (LiftReach(crane.X, crane.Y, x, y))
                    yield return new RidgeSite(crane.WorldScale,id,crane.Seat,payload,x,y,crane.Heading,crane.Scale,crane.Bank);
            }
        }

        internal static string DropNeed(RuleQuery view,Contact mover,Directive order)
        {
            var d=mover.Detail;
            int receiver=(FieldOp)order.X==FieldOp.Relocate ? order.Y : d.Destination;
            var crane=view.Contact(receiver);
            if(crane==null || !ReadySite(view,crane,Hull.Crane) || d.Load<=0 || d.Payload is not (Hull.Radiator or Hull.Workshop))
                return "Choose a working freight crane.";
            if(!DirectiveCodec.Bearing(order.Heading) || !view.Layout.Contains(order.X2,order.Y2) ||
                !LiftReach(crane.X,crane.Y,order.X2,order.Y2))
                return "Choose a position within the crane's reach.";
            var lot=new RidgeSite(true,d.Load,mover.Seat,d.Payload,order.X2,order.Y2,order.Heading,view.Layout.Scale,view.BankOf(mover.Seat));
            return RidgeSiting.ForPlacement(view,lot).Fits(lot) ? "" : "The building needs supported, unobstructed ground.";
        }

        private static bool ReadySite(RuleQuery v, Contact c, Hull kind) =>
            c.Seat == v.Seat && c.Kind == kind && c.Health > 0 && c.BuildTicks == 0 && !c.Detail.Offline;

        private static int PickupCrane(RuleQuery view,int id)
        {
            var lot=view.Contact(id);
            return lot==null || lot.Seat!=view.Seat ? 0 : CranePair(view,lot.X,lot.Y).Origin;
        }

        internal static bool OnApron(RidgeSite site, Hull kind, double x, double y)
        {
            if (!RidgeStats.Mobile(kind) || RidgeStats.Marine(kind)) return false;
            int reach = site.Scale.Radius(kind) + RidgeSite.Access;
            if (site.WorldScale) return site.Distance(x,y)<=reach;
            return Math.Abs(x - site.X) <= site.HalfX + reach && Math.Abs(y - site.Y) <= site.HalfY + reach;
        }

        private static bool FreeCrane(RuleQuery v, int id, bool cautious=false)
        {
            var c = v.Contact(id);
            if (c == null || !ReadySite(v, c, Hull.Crane)) return false;
            if (v.Layout.WorldScale && !cautious) return true;
            var site = new RidgeSite(c,v.BankOf(c.Seat));
            foreach (var enemy in v.Visible)
            {
                if (!v.Hostile(enemy.Seat) || enemy.Health <= 0 || enemy.BuildTicks > 0) continue;
                if (OnApron(site, enemy.Kind, enemy.X, enemy.Y)) return false;
                if (v.Config.Damage(enemy.Kind) == 0) continue;
                if (v.Layout.WorldScale)
                {
                    if (RidgeTargeting.Within(v.Layout,enemy,c,v.Config.Reach(enemy.Kind))) return false;
                    continue;
                }
                var p = RidgeTargeting.Point(enemy, c);
                long dx = (long)enemy.X - p.X, dy = (long)enemy.Y - p.Y, reach = v.Config.Range(enemy.Kind);
                if (dx * dx + dy * dy <= reach * reach && v.Layout.FireLine(enemy.X, enemy.Y, p.X, p.Y)) return false;
            }
            return true;
        }

        // This choice must give the same answer on the desk and the host.
        // A short run from a nearby yard and a long haul across the map use
        // the original two IDs. The founding kiln has no matching contact.
        public static (int Origin, int Away) CranePair(DuelView v, int x, int y) =>
            CranePair(new RuleQuery(v),x,y);

        internal static (int Origin, int Away) CranePair(RuleQuery v, int x, int y)
        {
            int home = 0, far = 0;
            long best = (long)CraneReach * CraneReach;
            foreach (var c in v.OwnSites)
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

        public static string LandmarkNeed(DuelView v, Contact actor, FieldOp op, int target) =>
            LandmarkNeed(new RuleQuery(v),actor,op,target);

        private static string LandmarkNeed(RuleQuery v, Contact actor, FieldOp op, int target)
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
                foreach (var c in v.OwnSites)
                    if (ReadySite(v, c, Hull.Substation)) sites++;
                if (sites < 2) return "Restore both substations.";
                if (v.HomeWorks.Phase != SitePhase.None && (!v.HomeWorks.Online || v.HomeWorks.Arrears > 0))
                    return "Restore home service and clear arrears.";
                int homes = v.HomeWorks.LinkedCivic(v.Own) ?
                    Math.Min(HouseholdDemand(v.Config, v.Tick), v.Config.WorksPower) : 0;
                var supply = v.Supplies;
                return supply.Power - homes < v.Config.TrainPower || supply.Compute < v.Config.TrainCompute
                    ? "Restore power and compute." : "";
            }
            if (actor.Kind != Hull.Mover) return "Choose a house mover.";
            if (op == FieldOp.MoveShop)
            {
                if (d.Load != 0 || d.Mode != FieldOp.None) return "Finish or return the current load.";
                var lot = v.Contact(target);
                if (lot == null || lot.Seat != v.Seat || lot.Kind is not (Hull.Workshop or Hull.Radiator))
                    return "Choose your satellite workshop or radiator yard.";
                if (lot.BuildTicks != 0 || lot.Health <= 0 || lot.Detail.Offline)
                    return "Finish or restore the site.";
                if (lot.Queued != 0 || lot.Detail.Mode == FieldOp.Service || v.HasResident(lot.Id))
                    return "Finish jobs and clear occupants first.";
                bool assigned = false;
                foreach (var c in v.OwnContacts)
                {
                    if (c.BoardingId == lot.Id || c.Kind == Hull.Parasol && c.Detail.Target == lot.Id &&
                        c.Detail.Mode is FieldOp.Cover or FieldOp.Cooling) return "Finish jobs and clear occupants first.";
                    if (c.Kind == Hull.Mover && c.Id != actor.Id && c.Detail.Target == lot.Id) assigned = true;
                }
                if (assigned) return "Already assigned to a mover.";
                var pair = CranePair(v, lot.X, lot.Y);
                if (pair.Origin == 0) return $"A crane must be within {CraneReach / 1000} m of the site.";
                if (!v.Layout.WorldScale && pair.Away == 0 || v.Config.Progression && v.Doctrine == 0)
                    return "Hold both cranes and choose a doctrine.";
                if (v.Layout.WorldScale) return "";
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
                if (d.Mode == FieldOp.Unload && !v.Layout.WorldScale) return "Already unpacking.";
                return FreeCrane(v, d.Destination) && v.Contact(d.Destination) is Contact crane &&
                    LiftReach(crane.X, crane.Y, actor.X, actor.Y) ? "" : "Move within reach of the receiving crane.";
            }
            return "Choose a cargo order.";
        }

        // The cargo counts against the permit even after it leaves the ground.
        internal static int InTransit(DuelView v, Hull kind) =>
            InTransit(new RuleQuery(v),kind);

        internal static int InTransit(RuleQuery v, Hull kind)
        {
            int count = 0, index = 0;
            while (v.NextMover(ref index, out var load))
                if (load.Load > 0 && load.Payload == kind) count++;
            return count;
        }

        internal static bool CoversReturnPad(FieldDetail d, RidgeSite site)
        {
            if (site.WorldScale) return false;
            if (d.Load == 0 || d.Payload is not (Hull.Workshop or Hull.Radiator)) return false;
            var design = site.Scale.Site(d.Payload);
            return Math.Abs((long)d.OriginX - site.X) <= site.HalfX + design.Width / 2 &&
                Math.Abs((long)d.OriginY - site.Y) <= site.HalfY + design.Depth / 2;
        }

        internal static bool PadReserved(DuelView v, RidgeSite site) =>
            PadReserved(new RuleQuery(v),site);

        internal static bool PadReserved(RuleQuery v, RidgeSite site)
        {
            if (RidgeFabrication.Reserved(v,site)) return true;
            if (v.Layout.WorldScale) return false;
            int index = 0;
            while (v.NextMover(ref index, out var load))
                if (CoversReturnPad(load, site)) return true;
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
            foreach (var site in units.Sites)
                if (site.Seat == seat && site.Kind == Hull.Substation && site.BuildTicks == 0 &&
                    site.Health > 0 && !site.Detail.Offline && ++sites == 2) return true;
            return false;
        }

        // Allocate from the same ledger as the home producers, after the
        // residential feeder. Parked concourses have no running charge.
        private void LandmarkBudget(int seat, GridBudget budget,SurveyCost? cost)
        {
            if (!ServiceSupported(seat)) return;
            if(cost!=null) cost.SpecialSites+=units.ForSeat(seat).Landmarks.Count;
            foreach (var u in units.ForSeat(seat).Landmarks)
                if (u.Kind == Hull.Procession && u.Health > 0 && u.Detail.Mode == FieldOp.Service)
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
            if (u.Detail.Mode != FieldOp.Service) return;
            if (!ServiceSupported(u.Seat) || !GridRuns(u))
            {
                ParkConcourse(u, true);
                return;
            }
            // Serve one stopping vehicle at a time. A manual departure
            // cancels the interval before payment. Keep evacuation open.
            if (u.Path?.Count > 0)
            {
                u.FieldLeft = u.FieldTotal = u.FieldTarget = 0;
                u.RepairTerms = null;
                u.Standby = Standby.Ready;
                return;
            }
            int reach = Scale.Radius(u.Kind) + RidgeLayout.LaneHalfWidth + RidgeSite.Access;
            bool InBay(Unit c) => c.Seat == u.Seat && c != u && c.Health > 0 && c.Health < c.Maximum &&
                RidgeStats.Mobile(c.Kind) && !RidgeStats.Marine(c.Kind) && !(c.Path?.Count > 0) &&
                RidgeSees(u, c.MapX, c.MapY, reach);
            var patient = Find(u.Detail.Target);
            if (patient == null || !InBay(patient))
            {
                u.FieldTarget = u.FieldLeft = u.FieldTotal = 0;
                u.RepairTerms = null;
                u.Standby = Standby.Ready;
                patient = units.Find(InBay);
                if (patient == null) return;
                u.FieldTarget = patient.Id;
                u.RepairTerms = Config;
                u.FieldTotal = u.FieldLeft = Config.RepairTicks;
            }
            if (u.Detail.Left > 1) { u.FieldLeft--; return; }
            if (!CivicPatch(u, patient, u.RepairTerms ?? Config, u)) return;
            u.RepairTerms = null;
            u.FieldLeft = u.FieldTotal = u.FieldTarget = 0;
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
            foreach (var c in units.Sites)
                if (AssemblyStarted(c,out var area) && RidgeFabrication.Intersects(area,site)) return true;
            if (layout.WorldScale) return false;
            foreach (var lift in houseLifts)
                if (lift.Mover.Id != except && lift.Mover.Health > 0 &&
                    RidgeActions.CoversReturnPad(lift.Mover.Detail, site)) return true;
            return false;
        }

        // Rival permits may approach an undisclosed claim. They can only
        // discover the physical conflict at the actual bank handoff.
        private bool ReservedLanding(int y)
        {
            foreach (var c in units.Sites)
                if (AssemblyStarted(c,out var area) && RidgeMap.MeetsLanding(y,area)) return true;
            if (layout.WorldScale) return false;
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
                u.FieldTarget = u.FieldLeft = u.FieldTotal = 0;
            if (u.Kind != Hull.Mover) return;
            if (u.Detail.Load == 0) u.Detail = default;
            else
            {
                // A manual turn changes the route, never the cargo or claim.
                u.FieldMode = FieldOp.None;
                u.FieldOffline = false;
            }
        }

        private void LandmarkStop(Unit u)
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
            u.RouteHeld = u.FieldOffline = true;
            u.FieldMode = FieldOp.None;
            u.FieldLeft = u.FieldTotal = 0;
        }

        private static bool AtHook(Unit mover, Unit crane) =>
            RidgeActions.LiftReach(crane.MapX, crane.MapY, mover.MapX, mover.MapY);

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
                if (Hostile(crane.Seat,enemy.Seat) && enemy.Health > 0 && enemy.BuildTicks == 0 &&
                    (RidgeActions.OnApron(site, enemy.Kind, enemy.X, enemy.Y) ||
                        enemy.Damage > 0 && InFireRange(enemy, crane)) &&
                    RidgeVisible(crane.Seat, enemy)) return true;
            return false;
        }

        private bool WatchFreight(Unit mover)=>!layout.WorldScale || (mover.Flags&OrderFlags.Cautious)!=0;

        private bool ApproachCrane(Unit mover, Unit crane, bool returning = false, RidgeSite? drop=null)
        {
            bool cautious=WatchFreight(mover);
            if (cautious && Denied(crane)) return false;
            var d = mover.Detail;
            var site = SiteOf(crane);
            var map = PassagePlan(mover, mover.X, mover.Y);
            var pad = returning ? new RidgeSite(d.Load, mover.Seat, d.Payload, d.OriginX, d.OriginY,BankOf(mover.Seat)) : default;
            List<RidgeSite>? aprons = null;
            if (drop==null && !returning && d.Load > 0)
            {
                // Leave at least one legal transfer point for this building.
                // A seemingly shorter trip can park the truck on the only pad.
                aprons = new List<RidgeSite>();
                foreach (var lot in RidgeActions.DropSites(site, d.Payload, d.Load))
                    if (map.Fits(lot) && !RidgeActions.CoversReturnPad(d, lot)) aprons.Add(lot);
                if (aprons.Count == 0)
                {
                    if(!layout.WorldScale) return false;
                    aprons=null;
                }
            }
            bool BlocksPad(double x, double y)
            {
                if (drop is RidgeSite exact)
                    return IndustryOverlap(exact,sides[mover.Seat],mover.Kind,Round(x),Round(y),mover.Heading);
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
            void Consider((int X,int Y) p)
            {
                if (BlocksPad(p.X, p.Y) || Distance2(mover, p.X, p.Y) >= shortest * shortest ||
                    !RidgeActions.LiftReach(site.X, site.Y, p.X, p.Y) ||
                    !layout.WorldScale && Assigned(mover, p.X, p.Y)) return;
                var path = FieldRoute(mover, p.X, p.Y, map);
                if (path == null || cautious && !SafeTrip(mover, path)) return;
                double distance = RidgeStanding.RouteLength(mover.X, mover.Y, path);
                if (distance < shortest) { best = p; shortest = distance; }
            }
            for (int i=0;i<RidgeSite.ExitCount;i++) Consider(RidgeConvoy.Door(site,mover.Kind,i));
            if(layout.WorldScale && double.IsPositiveInfinity(shortest))
            {
                // A reachable hook need not be directly outside a door.
                // Sample the remaining circumference at service intervals.
                int steps=(int)Math.Ceiling(2*Math.PI*RidgeActions.CraneReach/RidgeSite.Access);
                for(int i=0;i<steps;i++)
                {
                    double angle=i*2*Math.PI/steps;
                    Consider((site.X+Round((RidgeActions.CraneReach-1)*Math.Cos(angle)),
                        site.Y+Round((RidgeActions.CraneReach-1)*Math.Sin(angle))));
                    if(!double.IsPositiveInfinity(shortest)) break;
                }
            }
            if (double.IsPositiveInfinity(shortest) || !RidgeRoute(mover, best.X, best.Y)) return false;
            mover.State = Work.Move;
            return true;
        }

        private bool LandmarkOrder(Unit u, FieldOp op, int target, Directive order)
        {
            // Operate already validated this request against the owner's report.
            if (u.Kind == Hull.Procession)
            {
                if (op == FieldOp.Service)
                {
                    u.Detail = new FieldDetail { Mode = FieldOp.Service };
                    u.RouteHeld = false;
                    u.Standby = Standby.Ready;
                }
                else ParkConcourse(u, false);
                return true;
            }
            if (op == FieldOp.MoveShop)
            {
                var lot = Find(target)!;
                var pair = RidgeActions.CranePair(new RuleQuery(this,u.Seat), lot.MapX, lot.MapY);
                var origin = LiftCrane(u.Seat, pair.Origin);
                var away = LiftCrane(u.Seat, pair.Away);
                if (origin == null || !layout.WorldScale && (away == null || Denied(away)) ||
                    !ApproachCrane(u, origin)) return false;
                u.Detail = new FieldDetail { Mode = op, Target = target, Partner = origin.Id, Destination = away?.Id ?? origin.Id,
                    OriginX = lot.MapX, OriginY = lot.MapY };
                u.RouteHeld = false;
                u.Standby = Standby.Ready;
                return true;
            }
            if (u.Detail.Mode == FieldOp.Pack)
            {
                ReverseLift(u);
                return true;
            }
            if (op == FieldOp.Unload)
            {
                var receiver = LiftCrane(u.Seat, u.Detail.Destination);
                if (receiver == null || WatchFreight(u) && Denied(receiver)) return false;
                if(layout.WorldScale && (order.Flags&OrderFlags.Exact)!=0)
                {
                    u.FieldReturning=false;
                    return BeginUnload(u,receiver,new RidgeSite(true,u.Detail.Load,u.Seat,u.Detail.Payload,
                        order.X2,order.Y2,order.Heading,Scale,BankOf(u.Seat)));
                }
                return BeginUnload(u, receiver);
            }
            int crane = op == FieldOp.Return ? RidgeActions.CranePair(new RuleQuery(this,u.Seat), u.Detail.OriginX, u.Detail.OriginY).Origin : target;
            if (!layout.WorldScale && u.Detail.Destination == crane && u.Detail.Mode == FieldOp.Unload) return true;
            RidgeSite? drop=null;
            if(layout.WorldScale && op==FieldOp.Return)
            {
                var lift=houseLifts.Find(l=>l.Mover==u);
                if(lift==null) return false;
                drop=new RidgeSite(true,u.Detail.Load,u.Seat,u.Detail.Payload,u.Detail.OriginX,u.Detail.OriginY,lift.Lot.Heading,Scale,BankOf(u.Seat));
            }
            else if(layout.WorldScale && (order.Flags&OrderFlags.Exact)!=0)
                drop=new RidgeSite(true,u.Detail.Load,u.Seat,u.Detail.Payload,order.X2,order.Y2,order.Heading,Scale,BankOf(u.Seat));
            if(drop is RidgeSite same && u.Detail.Mode==FieldOp.Unload && crane==u.Detail.Destination &&
                same.X==u.Detail.SurveyX && same.Y==u.Detail.SurveyY && same.Heading==u.PlannedHeading)
                return true;
            return SendFreight(u, crane, op == FieldOp.Return || !layout.WorldScale && crane == u.Detail.Partner,drop);
        }

        private void ReverseLift(Unit u)
        {
            // Before departure the building is still physically present.
            // Undo only the work actually done. The remote crane is irrelevant.
            u.FieldMode = FieldOp.Unload;
            u.FieldReturning = true;
            // Preserve the original lifting rate while reversing exactly
            // the fraction already packed. Only the owner receives Charge.
            if(layout.WorldScale) u.FieldCharge=u.Detail.Total;
            u.FieldTotal = u.FieldLeft = Math.Max(1, u.Detail.Total - u.Detail.Left);
            u.FieldDestination = u.Detail.Partner;
        }

        private void PickupStep(Unit u)
        {
            var origin = LiftCrane(u.Seat, u.Detail.Partner);
            var away = LiftCrane(u.Seat, u.Detail.Destination);
            var lot = Find(u.Detail.Target);
            bool travelling = u.Path?.Count > 0;
            if (travelling && origin != null && away != null && lot != null && (Tick + u.Id) % Rate != 0) return;
            if (origin == null || !layout.WorldScale && (away == null || Denied(away)) || WatchFreight(u) && Denied(origin) ||
                (travelling ? u.Stalled >= LiftStallLimit || WatchFreight(u) && !SafeTrip(u, u.Path) : u.RouteHeld || !AtHook(u, origin)) ||
                lot == null || lot.Health <= 0 || lot.BuildTicks != 0 || lot.Detail.Offline || !AtHook(lot, origin) ||
                lot.Training.Count > 0 || lot.Detail.Mode == FieldOp.Service || lot.Room?.Guests.Count > 0 ||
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
            lot.FieldOffline = true;
            lot.FieldMode = FieldOp.Pack;
            lot.FieldPartner = u.Id;
            u.FieldMode = FieldOp.Pack;
            u.FieldTotal = u.FieldLeft = Faster(u.Seat, Side.FarShore, 1, Config.Duration(lot.Kind));
        }

        private bool SendFreight(Unit u, int craneId, bool home, RidgeSite? drop=null)
        {
            var crane = LiftCrane(u.Seat, craneId);
            if (crane == null || !ApproachCrane(u, crane, home,drop)) return false;
            if (home) u.FieldPartner = craneId;
            u.FieldDestination = craneId;
            u.FieldMode = home ? FieldOp.Return : FieldOp.Relocate;
            u.FieldReturning = home;
            u.FieldLeft = u.FieldTotal = 0;
            u.FieldSurveyX = drop?.X ?? 0;
            u.FieldSurveyY = drop?.Y ?? 0;
            if(layout.WorldScale) u.PlannedHeading=drop?.Heading ?? 0;
            u.FieldOffline = u.RouteHeld = false;
            u.Standby = home ? Standby.Returning : Standby.Carrying;
            return true;
        }

        private void ReturnOrHold(Unit u)
        {
            if (!layout.WorldScale && !u.Detail.Returning)
            {
                var home = RidgeActions.CranePair(new RuleQuery(this,u.Seat), u.Detail.OriginX, u.Detail.OriginY);
                if (home.Origin != 0 && SendFreight(u, home.Origin, true)) return;
            }
            HoldFreight(u, Standby.NoReceiver);
        }

        // Ground released at departure may have been put back into use.
        // Returning and unloading elsewhere make the same physical checks.
        private bool FreeApron(Unit u, RidgeSite site)
        {
            if (!CurrentPassages.Fits(site) || MeetsActiveBridge(site) || PadReserved(site, u.Id)) return false;
            if(layout.WorldScale) return WorksClear(site);
            foreach (var actor in units)
                if (actor.Health > 0 && OccupiesSite(site, actor.Kind, actor.X, actor.Y)) return false;
            foreach (var wreck in wrecks)
                if (site.Contains(wreck.X, wreck.Y)) return false;
            return true;
        }

        private bool BeginUnload(Unit u, Unit receiver, RidgeSite? exact=null)
        {
            if(layout.WorldScale && exact==null && (u.Detail.Returning || (u.Flags&OrderFlags.Exact)!=0))
                exact=new RidgeSite(true,u.Detail.Load,u.Seat,u.Detail.Payload,u.Detail.SurveyX,u.Detail.SurveyY,u.PlannedHeading,Scale,BankOf(u.Seat));
            var pads = exact.HasValue ? new[] { exact.Value } :
                u.Detail.Returning ? new[] { new RidgeSite(u.Detail.Load, u.Seat, u.Detail.Payload, u.Detail.OriginX, u.Detail.OriginY,BankOf(u.Seat)) } :
                RidgeActions.DropSites(SiteOf(receiver), u.Detail.Payload, u.Detail.Load);
            foreach (var lot in pads)
            {
                if (!RidgeActions.LiftReach(receiver.MapX, receiver.MapY, lot.X, lot.Y)) continue;
                if (!u.Detail.Returning && RidgeActions.CoversReturnPad(u.Detail, lot)) continue;
                if (!exact.HasValue && !FreeApron(u, lot)) continue;
                bool resume=layout.WorldScale && u.Detail.Mode==FieldOp.Unload && u.Detail.SurveyX==lot.X &&
                    u.Detail.SurveyY==lot.Y && u.PlannedHeading==lot.Heading;
                RidgeStop(u);
                u.State = Work.Idle;
                u.Standby = Standby.Ready;
                u.RouteHeld = u.FieldOffline = false;
                u.FieldMode = FieldOp.Unload;
                u.FieldSurveyX = lot.X;
                u.FieldSurveyY = lot.Y;
                if(layout.WorldScale) u.PlannedHeading=lot.Heading;
                if(!resume) u.FieldTotal = u.FieldLeft = Config.Duration(u.Detail.Payload);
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
            if (lot.Health <= 0)
            {
                ClearLift(u);
                return true;
            }
            var origin = LiftCrane(u.Seat, u.Detail.Partner);
            if (!u.Detail.Returning)
            {
                var destination = LiftCrane(u.Seat, u.Detail.Destination);
                if (u.Health <= 0 || !layout.WorldScale && (origin == null || Denied(origin) ||
                    destination == null || Denied(destination))) ReverseLift(u);
            }
            if (origin == null && (!layout.WorldScale || u.Detail.Returning))
            {
                origin = units.Find(c => c.Seat == u.Seat && c.Kind == Hull.Crane &&
                    c.Health > 0 && c.BuildTicks == 0 && !c.Detail.Offline && AtHook(lot, c));
                if (origin != null) u.FieldPartner = u.FieldDestination = origin.Id;
            }
            if (origin == null || WatchFreight(u) && Denied(origin))
            {
                u.Standby = Standby.NoReceiver;
                u.FieldOffline = u.RouteHeld = true;
                return false;
            }
            u.Standby = Standby.Ready;
            u.FieldOffline = u.RouteHeld = false;
            if (--u.FieldLeft > 0) return false;
            if (u.Detail.Returning)
            {
                lot.Detail = lift.Before;
                ClearLift(u);
                return true;
            }

            // Hand off from the physical site to exactly one carrier.
            // Withdraw the footprint before finding the route away.
            u.FieldLoad = lot.Id;
            u.FieldPayload = lot.Kind;
            u.FieldHealth = lot.Health;
            u.FieldMaximum = lot.Maximum;
            units.Remove(lot);
            RefreshBuildings();
            if (layout.WorldScale && (u.Flags&(OrderFlags.Direct|OrderFlags.Cautious))!=0)
            {
                // A lift alone never picks the player's delivery address.
                u.FieldDestination=u.Detail.Partner;
                HoldFreight(u,Standby.Carrying);
            }
            else if (!SendFreight(u, u.Detail.Destination, false)) HoldFreight(u, Standby.Unsafe);
            return false;
        }

        private static void SuspendUnload(Unit u,Standby reason)
        {
            // Preserve the chosen pad, duration, remaining work and payload
            // while waiting for the same crane or the same ground to clear.
            RidgeStop(u);
            u.State=Work.Idle;
            u.RouteHeld=u.FieldOffline=true;
            u.Standby=reason;
        }

        private bool FreightStep(HouseLift lift)
        {
            var u = lift.Mover;
            if (u.Health <= 0) return true; // the detached cargo was lost with its carrier
            // A manual detour belongs to the driver. An old receiver may
            // disappear while the player is steering the same load.
            if (u.Detail.Mode == FieldOp.None && (layout.WorldScale || u.Detail.Offline)) return false;
            var receiver = LiftCrane(u.Seat, u.Detail.Destination);
            if (receiver == null || WatchFreight(u) && Denied(receiver))
            {
                if(layout.WorldScale && u.Detail.Mode==FieldOp.Unload) SuspendUnload(u,Standby.NoReceiver);
                else ReturnOrHold(u);
                return false;
            }
            if (u.Detail.Mode == FieldOp.None) return false; // manual detour
            if (u.Path?.Count > 0)
            {
                if (u.Stalled >= LiftStallLimit) HoldFreight(u, Standby.Stalled);
                else if (WatchFreight(u) && (Tick + u.Id) % Rate == 0 && !SafeTrip(u, u.Path))
                    HoldFreight(u, Standby.Unsafe);
                return false;
            }
            if (u.RouteHeld && (!layout.WorldScale || u.Detail.Mode!=FieldOp.Unload) || !AtHook(u, receiver))
            {
                HoldFreight(u, Standby.Unsafe);
                return false;
            }
            if (u.Detail.Mode != FieldOp.Unload)
            {
                if (!BeginUnload(u, receiver)) HoldFreight(u, Standby.NoLane);
                return false;
            }
            if (!layout.WorldScale && --u.FieldLeft > 0) return false;
            var pad = new RidgeSite(layout.WorldScale,u.Detail.Load,u.Seat,u.Detail.Payload,u.Detail.SurveyX,u.Detail.SurveyY,
                layout.WorldScale ? u.PlannedHeading : 0,Scale,BankOf(u.Seat));
            if (!FreeApron(u, pad) || layout.WorldScale &&
                !RidgeActions.LiftReach(receiver.MapX,receiver.MapY,pad.X,pad.Y))
            {
                if(layout.WorldScale) SuspendUnload(u,Standby.NoLane);
                else HoldFreight(u, Standby.NoLane);
                return false;
            }
            if(layout.WorldScale)
            {
                u.RouteHeld=u.FieldOffline=false;
                u.Standby=Standby.Ready;
                if(--u.FieldLeft>0) return false;
            }

            // No creation, health reset, free refill or new stats roll.
            var lot = lift.Lot;
            lot.X = lot.TargetX = pad.X;
            lot.Y = lot.TargetY = pad.Y;
            if(layout.WorldScale) lot.Heading=pad.Heading;
            lot.Detail = lift.Before;
            RidgeApplyStats(lot);
            units.Add(lot);
            ClearLift(u);
            RefreshBuildings();
            return true;
        }

        private void LandmarkStep(int seat)
        {
            foreach (var u in units.ForSeat(seat).Landmarks)
            {
                if (u.Health <= 0 || u.BuildTicks > 0) continue;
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
