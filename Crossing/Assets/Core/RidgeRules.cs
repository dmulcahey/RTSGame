#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    // Baseline prices and build times shared with RidgeConfig. The simulation
    // uses its own match configuration for each new purchase and work cycle.
    public static class RidgeEconomy
    {
        public const int Capacity = 50, QueueLimit = 5;

        public static int Price(Hull kind) => kind switch
        {
            Hull.Scout => 45, Hull.Worker => 30, Hull.Patrol => 70, Hull.Heavy => 125,
            Hull.Base => 140, Hull.Depot => 260, Hull.Tower => 160, _ => 0
        };

        public static int RareCost(Hull kind) => kind == Hull.Heavy ? 30 : 0;

        public static int Duration(Hull kind) => kind switch
        {
            Hull.Worker => 180, Hull.Scout => 210, Hull.Patrol => 240, Hull.Base => 540,
            Hull.Heavy or Hull.Depot or Hull.Tower => 360, _ => 0
        };

        public static bool CanTrain(Hull producer, Hull kind) =>
            (producer == Hull.Base || producer == Hull.Depot) &&
            (kind == Hull.Worker || kind == Hull.Patrol || kind == Hull.Heavy || kind == Hull.Scout);

        public static bool CanRetrain(DuelView view) => RetrainId(view) > 0;

        public static int RetrainId(DuelView view)
        {
            if (!view.Config.Recovery || (view.Stock >= view.Config.Price(Hull.Worker) &&
                view.Rare >= view.Config.RareCost(Hull.Worker))) return -1;
            foreach(var resident in view.Residents) if(resident.Kind==Hull.Worker) return -1;
            int guard = -1, heavy = -1;
            bool works = false;
            foreach (var c in view.Units)
            {
                if (c.Seat != view.Seat) continue;
                if (c.Kind == Hull.Worker || c.Queued != 0) return -1;
                if ((c.Kind == Hull.Patrol || c.Kind == Hull.Scout) && (guard < 0 || guard > c.Id)) guard = c.Id;
                if (c.Kind == Hull.Heavy && (heavy < 0 || heavy > c.Id)) heavy = c.Id;
                works |= CanTrain(c.Kind, Hull.Worker) && c.BuildTicks == 0;
            }
            return works ? (guard > 0 ? guard : heavy) : -1;
        }
    }

    public sealed partial class Duel
    {
        private readonly int[] rare = new int[2];
        private readonly int[] alloyFraction=new int[2], rareFraction=new int[2];
        private readonly int[] remaining;

        private Unit? Find(int id)
        {
            if (id > 0)
                foreach (var u in units)
                    if (u.Id == id) return u;
            return null;
        }

        private Unit RidgeAdd(int seat, Hull kind, (int X, int Y) point, RidgeConfig? stats=null)
        {
            var u = new Unit(nextId[seat], seat, kind, point.X, point.Y, sides[seat]) { Stats=stats };
            RidgeApplyStats(u);
            u.FaceX=seat==0?1000:-1000;
            if(kind==Hull.Heavy) u.Rounds=Config.Magazine;
            if(RidgeStats.Mobile(kind)) u.SalvageBasis=Config.Price(kind);
            nextId[seat] += 2;
            units.Add(u);
            return u;
        }

        // Extraction, public availability and visibility are independent.
        private readonly int[] mined;
        private void RefreshSeams()
        {
            for(int i=0;i<remaining.Length;i++)
            {
                var site=layout.Site(i);
                remaining[i] = !layout.Active(Config,i) || site.Type==0 && i!=RidgeLayout.HomeNode(homePads[site.Seat])
                    ? 0 : Math.Max(0,layout.Deposit(Config,i)-mined[i]);
            }
        }

        private void RidgeSetup()
        {
            RefreshSeams();
            StartWorks();
            for (int seat = 0; seat < 2; seat++)
            {
                RidgeAdd(seat, Hull.Lead, layout.StartAt(seat, homePads[seat], 0));
                RidgeAdd(seat, Hull.Base, layout.Pad(homePads[seat])).Pad = homePads[seat];
                // Preserve the layout slots and reserved opening IDs when a
                // preset omits crews. New orders never reuse missing slots.
                for (int i = 1; i <= 8; i++)
                {
                    bool worker = i <= RidgeLayout.SlotCount;
                    if (worker ? i > Config.StartingWorkers : i - RidgeLayout.SlotCount > Config.StartingGuards)
                        nextId[seat] += 2;
                    else
                        RidgeAdd(seat, worker ? Hull.Worker : Hull.Patrol, layout.StartAt(seat, homePads[seat], i));
                }
            }
        }

        private bool RidgeOrder(int seat, Directive order)
        {
            if (order.Action == Maneuver.Concede)
            {
                if (order.Unit != 0 || order.X != 0 || order.Y != 0) return false;
                Winner = 1 - seat;
                return true;
            }
            if (order.Action == Maneuver.Commit)
            {
                if (plans[seat] != 0 || order.Unit != 1 || order.X != 0 || order.Y != 0) return false;
                plans[seat] = 1;
                return true;
            }
            if (!BothReady) return false;
            if(order.Action==Maneuver.Found) return WorksOrder(seat,order);
            if(order.Action==Maneuver.Grid) return GridOrder(seat,order);
            if(order.Action==Maneuver.Reserve)
            {
                if(!RidgeStanding.Valid(order.Action,order.Unit,order.X,order.Y)) return false;
                keepAlloy[seat]=order.X;
                keepRare[seat]=order.Y;
                return true;
            }
            Unit? u = Find(order.Unit);
            if (u == null || u.Seat != seat || u.Health <= 0 || u.BuildTicks > 0) return false;

            switch (order.Action)
            {
                case Maneuver.Face:
                case Maneuver.Signal:
                case Maneuver.ClearSite:
                    return RidgeStanding.Valid(order.Action,u.Id,order.X,order.Y) && TacticalOrder(u,order);
                case Maneuver.Resupply:
                    return u.Kind==Hull.Worker && RidgeStanding.Valid(order.Action,u.Id,order.X,order.Y) && RidgeResupply(u,order.X);
                case Maneuver.Escort:
                    return RidgeStanding.Valid(order.Action,u.Id,order.X,order.Y) && EscortOrder(u,order.X);
                case Maneuver.SiteBridge:
                case Maneuver.Engineer:
                case Maneuver.Breach:
                    return EngineeringOrder(u,order);
                case Maneuver.CancelJob:
                    return RidgeStanding.Valid(order.Action,u.Id,order.X,order.Y) && CancelJob(u,order.X);
                case Maneuver.Recover:
                    return u.Kind==Hull.Worker && u.AmmoPack==0 && (uint)order.Y<=1 && order.X>0 && RecoverOrder(u,order.X,order.Y==1);
                case Maneuver.Shelter:
                case Maneuver.Evacuate:
                case Maneuver.HoldPost:
                    return RidgeStanding.Valid(order.Action,u.Id,order.X,order.Y) && ShelterOrder(u,order);
                case Maneuver.Stance:
                case Maneuver.Duty:
                case Maneuver.Maintain:
                case Maneuver.RallyNode:
                    return StandingOrder(u,order);
                case Maneuver.Research:
                    return order.Y == 0 && StartStudy(u,order.X);
                case Maneuver.CancelResearch:
                    return order.Y == 0 && order.X == 0 && CancelStudy(u);
                case Maneuver.Train:
                    return order.Y >= 0 && (uint)order.X <= byte.MaxValue &&
                        RidgeEnqueue(u, (Hull)order.X, order.Y);
                case Maneuver.Rally:
                    if (!RidgeEconomy.CanTrain(u.Kind, Hull.Worker) ||
                        TravelFor(seat).Blocked(order.X, order.Y)) return false;
                    u.RallyNode=-1;
                    u.HasRally = true;
                    u.RallyX = order.X;
                    u.RallyY = order.Y;
                    return true;
                case Maneuver.Attack:
                    return order.Y == 0 && RidgeAttack(u, order.X);
                case Maneuver.Gather:
                    return u.Kind == Hull.Worker && order.Y == 0 && RidgeGather(u, order.X);
                case Maneuver.Build:
                    return u.Kind == Hull.Worker && RidgeBuild(u, order.X, order.Y);
                case Maneuver.Repair:
                    return u.Kind == Hull.Worker && order.Y == 0 && RidgeRepair(u, order.X);
                case Maneuver.March:
                    if (!RidgeStats.Mobile(u.Kind) || !RidgeRoute(u, order.X, order.Y)) return false;
                    ReleaseTask(u);
                    u.State = Work.Move;
                    return true;
                case Maneuver.Stop:
                    if (order.X != 0 || order.Y != 0) return false;
                    u.AttackId = -1;
                    u.Fire=FirePolicy.Free;
                    u.Duty=Duty.Off;
                    u.Maintain=0;
                    u.Product=default;
                    u.RallyNode=-1;
                    u.Standby=Standby.Ready;
                    if (RidgeStats.Mobile(u.Kind))
                    {
                        RidgeStop(u);
                        ReleaseTask(u);
                    }
                    else
                    {
                        // A stop clears the rally and explicit target. It must
                        // never discard a producer's paid orders or reservations.
                        u.HasRally = false;
                        u.RallyX = u.RallyY = 0;
                    }
                    return true;
                default: return false;
            }
        }

        private bool deadPosition;

        // Evaluate only after resolving simultaneous fire, refunds and queued
        // production. A mobile can still harvest, build, fight or retrain.
        // A stationary gun on cooldown still threatens its target. There is
        // no passive income or autonomous construction in this ruleset.
        private bool RidgeDeadPosition()
        {
            if(HousedCount(0)>0 || HousedCount(1)>0) return false;
            foreach (var u in units)
                if (RidgeStats.Mobile(u.Kind) || u.Training.Count != 0 || study[u.Seat].Id != 0) return false;
            foreach (var u in units)
            {
                if (u.BuildTicks > 0) continue;
                if (u.Damage > 0 && (u.Kind!=Hull.Tower || GridRuns(u)) && RidgeAim(u,true) != null) return false;
                bool CanBuy(Hull kind) => RidgeAdvance.Train(Config,study[u.Seat].Siege,u.Kind,kind) &&
                    stock[u.Seat] >= Config.Price(kind) && rare[u.Seat] >= Config.RareCost(kind);
                if (CanBuy(Hull.Worker) || CanBuy(Hull.Patrol) || CanBuy(Hull.Heavy) || CanBuy(Hull.Scout)) return false;
            }
            return true;
        }

        private void RidgeStep()
        {
            Tick++;
            if(RidgeTactics.Light(Config,Tick)<RidgeTactics.Light(Config,Tick-1)) RetireEvents();
            GridStep();
            RidgePursuit();
            RidgeTravel();
            RidgeCombat();
            ResolveFeatures();
            EngineeringStep();

            // Both sides' damage resolves before either result. Dead carriers
            // cannot unload and destroyed factories cannot complete orders.
            int survivors = 0;
            foreach (var u in units)
            {
                if (u.Health <= 0)
                {
                    CrewLost(u);
                    if (u.Kind == Hull.Worker) ReleaseTask(u);
                    continue;
                }
                if (u.BuildTicks == 0 && !RidgeStats.Mobile(u.Kind)) survivors |= 1 << u.Seat;
            }
            units.RemoveAll(u => u.Health <= 0);
            ShelterStep();
            EscortStep();
            if(survivors==3) WorksStep();
            GridAllocate();
            if (survivors != 3)
            {
                Winner = survivors == 0 ? 2 : survivors - 1;
                return;
            }

            // An actor created during this pass first acts on the next tick.
            int count = units.Count;
            for (int i = 0; i < count; i++)
            {
                Unit u = units[i];
                if (u.Kind == Hull.Worker && u.State!=Work.Engineer && u.State!=Work.Commission) RidgeWork(u);
                else if(u.Kind==Hull.Worker) continue;
                else if (u.Training.Count != 0 && GridRuns(u)) RidgeProduce(u);
            }
            for (int seat=0;seat<2;seat++)
            {
                AdvanceStudy(seat);
                // A permanent district becomes known only after a friendly observer
                // has actually seen the occupied site. Do this in simulation time.
                var p = layout.Pad(homePads[1 - seat]);
                if (discovered[seat] < 0 && Config.Fog && RidgeVisible(seat,p.X,p.Y))
                    discovered[seat] = homePads[1 - seat];
            }
            StandingStep();
            if (RidgeDeadPosition())
            {
                deadPosition = true;
                Winner = 2;
            }
        }

        // Reassignment preserves physical cargo. Until the worker reaches
        // a build site its fee is held, then consumed by exactly one foundation.
        private void HoldRoute(Unit u)
        {
            RidgeStop(u);
            ReleaseTask(u);
            u.RouteHeld=true;
            u.Duty=Duty.Off;
            u.Standby=Standby.Unsafe;
        }

        private void ReleaseTask(Unit u)
        {
            LeaveEngineering(u);
            u.SiteTerms=null;
            LeaveEscort(u);
            u.RouteHeld=false;
            stock[u.Seat] += u.Escrow;
            rare[u.Seat] += u.RareEscrow;
            u.Escrow = u.RareEscrow = 0;
            u.NodeId = u.Slot = u.Receiver = u.Pad = u.Foundation = u.AttackId = -1;
            u.WreckId=0;
            u.Capturing=false;
            u.ResupplyId=0;
            u.AimWorks=false;
            LeaveWorks(u);
            u.AimSite=-1;
            u.Jamming=false;
            u.RepairId = -1;
            u.RepairTerms = null;
            u.WorkTicks = u.GatherLoad = u.ServiceAt = u.ConstructionTicks = 0;
            u.Returning = false;
            u.State = Work.Idle;
        }

        private bool Assigned(Unit mover, int x, int y)
        {
            foreach (var u in units)
            {
                if (u == mover || u.Seat != mover.Seat || !RidgeStats.Mobile(u.Kind)) continue;
                long dx = (long)u.TargetX - x, dy = (long)u.TargetY - y, gap = Gap(mover, u);
                if (dx * dx + dy * dy < gap * gap) return true;
            }
            return false;
        }

        private void RidgeDispatch(Unit producer, Unit child)
        {
            if (producer.RallyNode>=0 && child.Kind==Hull.Worker)
            {
                int node=producer.RallyNode;
                child.Duty=RidgeLayout.IsRare(layout.Site(node).Type) ? Duty.Rare : Duty.Alloy;
                child.Standby=SeekSupply(child,node);
                child.CheckAt=Tick+Rate;
                if(child.NodeId>=0) return;
            }
            // A manual rally takes precedence. Otherwise leave the five exits
            // usable by choosing a free berth near this producer.
            if (producer.HasRally)
            {
                // Apply Drill's diamond scan around the requested point.
                // A first arrival must not block every later reinforcement.
                for (int r = 0; r <= 6; r++)
                for (int k = 0; k < Math.Max(1, r * 4); k++)
                {
                    int a = r == 0 ? 0 : r - k % r, b = r - a;
                    (int dx, int dy) = (r == 0 ? 0 : k / r) switch
                    {
                        0 => (a, b), 1 => (-b, a), 2 => (-a, -b), _ => (b, -a)
                    };
                    int x = producer.RallyX + (child.Seat == 0 ? dx : -dx) * 1800;
                    int y = producer.RallyY + dy * 1800;
                    if (Assigned(child, x, y) || !TravelFor(producer.Seat).Clear(producer.RallyX, producer.RallyY, x, y) ||
                        !RidgeRoute(child, x, y)) continue;
                    child.State = Work.Move;
                    return;
                }
            }
            double nearest = double.PositiveInfinity;
            (int X, int Y) best = default;
            for (int i = 0; i < RidgeLayout.BerthCount; i++)
            {
                var point = layout.Muster(producer.Pad, i);
                double d = Distance2(child, point.X, point.Y);
                if (d >= nearest || Assigned(child, point.X, point.Y)) continue;
                best = point;
                nearest = d;
            }
            if (nearest < double.PositiveInfinity && RidgeRoute(child, best.X, best.Y))
                child.State = Work.Move;
        }

        private bool RidgeBuild(Unit worker, int pad, int role)
        {
            if (!RidgeLayout.Allowed(worker.Seat,homePads[worker.Seat],pad)) return false;
            Hull kind = StructureKind(pad);
            if (role != (int)kind) return false;
            if (worker.Pad == pad) return true;

            Unit? foundation = null;
            foreach (var u in units)
            {
                if (u.Pad != pad) continue;
                if (u.Kind == Hull.Worker || u.BuildTicks == 0) return false;
                foundation = u;
            }
            int seat = worker.Seat;
            int cost = foundation == null ? Config.Price(kind) : 0;
            int rareCost = foundation == null ? Config.RareCost(kind) : 0;
            if (stock[seat] + worker.Escrow < cost || rare[seat] + worker.RareEscrow < rareCost) return false;
            var point = layout.BuildAt(pad);
            // A previous crew may still be standing on the centre spot.
            // Use another approach on the same face, never displace it.
            bool routed = false;
            for (int i = 0; i < 3; i++)
            {
                int x = point.X + (i == 0 ? 0 : i == 1 ? -1800 : 1800);
                if (Assigned(worker, x, point.Y) || !RidgeRoute(worker, x, point.Y)) continue;
                routed = true;
                break;
            }
            if (!routed) return false;
            ReleaseTask(worker);
            stock[seat] -= cost;
            rare[seat] -= rareCost;
            worker.Escrow = cost;
            worker.RareEscrow = rareCost;
            worker.SiteTerms = foundation==null ? QuoteStats(seat,kind) : null;
            worker.ConstructionTicks = foundation?.ConstructionTicks ?? Config.Duration(kind);
            worker.State = Work.Build;
            worker.Pad = pad;
            worker.Foundation = foundation?.Id ?? -1;
            return true;
        }

        private static Hull StructureKind(int pad) =>
            RidgeLayout.Structure(pad);

        private void RidgeConstruct(Unit worker)
        {
            Unit? building;
            if (worker.Foundation < 0)
            {
                Hull kind = StructureKind(worker.Pad);
                building = RidgeAdd(worker.Seat, kind, layout.Pad(worker.Pad),worker.SiteTerms);
                worker.SiteTerms=null;
                building.Pad = worker.Pad;
                building.ConstructionTicks = building.BuildTicks = worker.ConstructionTicks;
                building.Escrow = worker.Escrow;
                building.RareEscrow = worker.RareEscrow;
                building.Health = Math.Max(1, building.Maximum / 5);
                building.State = Work.Build;
                worker.Foundation = building.Id;
                worker.Escrow = worker.RareEscrow = 0;
            }
            else
            {
                building = Find(worker.Foundation);
                if (building == null)
                {
                    // A destroyed foundation never restarts on the old fee.
                    ReleaseTask(worker);
                    return;
                }
            }
            // Earn only this tick's share of remaining structural HP. Enemy
            // damage survives construction and a change of builder.
            int gain = building.Maximum - Math.Max(1, building.Maximum / 5);
            int old = building.BuildTicks--;
            int increment = gain * old / building.ConstructionTicks -
                gain * building.BuildTicks / building.ConstructionTicks;
            building.Health = Math.Min(building.Maximum, building.Health + increment);
            worker.WorkTicks = building.BuildTicks;
            if (building.BuildTicks != 0) return;
            building.State = Work.Idle;
            building.ConstructionTicks = building.Escrow = building.RareEscrow = 0;
            ReleaseTask(worker);
        }

        private bool RidgeGather(Unit worker, int node)
        {
            if(worker.AmmoPack>0) return false;
            if ((uint)node >= remaining.Length || !layout.Active(Config,node)) return false;
            var site = layout.Site(node);
            if (site.Seat != worker.Seat && !RidgeVisible(worker.Seat,site.X,site.Y)) return false;
            if (site.Type == 0 && site.Seat == worker.Seat && node != RidgeLayout.HomeNode(homePads[worker.Seat])) return false;
            // Hidden depletion must not be revealed by order acceptance.
            if (remaining[node] == 0 && worker.Cargo == 0 &&
                RidgeVisible(worker.Seat, site.X, site.Y)) return false;
            if (worker.NodeId == node) return true;
            int slot = RidgeLane(worker, node);
            if (slot < 0) return false;
            var pickup = layout.PickupAt(node, slot);
            if (worker.Cargo == 0 && !NorthRoute(worker, pickup.X, pickup.Y)) return false;
            ReleaseTask(worker);
            worker.NodeId = node;
            worker.Slot = slot;
            worker.State = Work.Gather;
            if (worker.Cargo > 0) RidgeReturn(worker);
            return true;
        }

        // Home lanes run straight across the short yard. Both northern
        // deposits use the same receiving face, so their five return lanes
        // must be reserved together. Keep inner ore berths apart as well.
        private int RidgeLane(Unit worker, int node)
        {
            var site = layout.Site(node);
            int best = -1;
            double score = double.PositiveInfinity;
            for (int i = 0; i < RidgeLayout.SlotCount; i++)
            {
                if (worker.NodeId == node && i == worker.Slot) continue;
                var point = layout.PickupAt(node, i);
                if (Assigned(worker, point.X, point.Y)) continue;
                bool occupied = false;
                foreach (var other in units)
                {
                    if (other == worker || other.Seat != worker.Seat || other.NodeId < 0) continue;
                    var reserved = layout.Site(other.NodeId);
                    if ((reserved.Type + 1) / 2 != (site.Type + 1) / 2) continue;
                    // The convoy returns to our own receiving face even
                    // when it requisitions a deposit on the opposite bank.
                    if (other.Slot == i) { occupied = true; break; }
                    if (reserved.Seat != site.Seat) continue;
                    var p = layout.PickupAt(other.NodeId, other.Slot);
                    double dx = point.X - p.X, dy = point.Y - p.Y;
                    int gap = Gap(worker, other);
                    bool outer=layout.Outer(node);
                    bool crossing = outer != layout.Outer(other.NodeId) &&
                        (outer ? i<=other.Slot : i>=other.Slot);
                    if (crossing || dx * dx + dy * dy < gap * gap)
                    {
                        occupied = true;
                        break;
                    }
                }
                if (occupied) continue;
                // Favour separate sides of the exposed depot for rare and
                // reserve ore. Preserve the nearest lane in the home yard.
                double cost = site.Type == 0 ? Distance2(worker, point.X, point.Y) :
                    layout.Outer(node) ? RidgeLayout.SlotCount - i : i;
                if (cost >= score) continue;
                best = i;
                score = cost;
            }
            return best;
        }

        private void RidgeReturn(Unit worker)
        {
            worker.State = Work.Return;
            worker.Returning = true;
            worker.Receiver = -1;
            worker.ServiceAt = Tick + Rate;
            bool north = layout.Site(worker.NodeId).Type != 0;
            double best = double.PositiveInfinity;
            bool found=false;
            (int X, int Y) target = default;
            foreach (var depot in units)
            {
                if (depot.Seat != worker.Seat || depot.BuildTicks != 0 ||
                    (depot.Kind != Hull.Base && depot.Kind != Hull.Depot)) continue;
                var p = layout.DeliveryAt(depot.Pad, worker.Slot, north);
                double cost = Distance2(worker, p.X, p.Y);
                if (cost >= best) continue;
                found=true;
                if(worker.Duty!=Duty.Off && !SafeTrip(worker,FieldRoute(worker,p.X,p.Y))) continue;
                target = p;
                best = cost;
                worker.Receiver = depot.Id;
            }
            if (worker.Receiver >= 0 && NorthRoute(worker, target.X, target.Y))
            {
                worker.Standby=Standby.Ready;
                return;
            }
            if(worker.Receiver>=0 && worker.Duty==Duty.Off && FrontierCampus.Applies(layout,worker.Seat,worker.X,worker.Y,target.X,target.Y))
            {
                WaitNorth(worker,target.X,target.Y);
                return;
            }
            if(worker.Duty!=Duty.Off) worker.Standby=found ? Standby.Unsafe : Standby.NoReceiver;
            // No accessible receiver survives. Hold the physical load until
            // one can be rebuilt or the player issues a different command.
            worker.Receiver = -1;
            RidgeStop(worker);
        }

        private void RidgeWork(Unit worker)
        {
            if(worker.ResupplyId>0) { ResupplyStep(worker); return; }
            if(worker.State==Work.Salvage) { RecoverStep(worker); return; }
            if (worker.State == Work.Repair)
            {
                RidgeService(worker);
                return;
            }
            if (worker.State == Work.Build)
            {
                if (worker.Foundation >= 0 && Find(worker.Foundation) == null)
                {
                    RidgeStop(worker);
                    ReleaseTask(worker);
                }
                else if (!(worker.Path?.Count > 0)) RidgeConstruct(worker);
                return;
            }
            if (worker.NodeId < 0) return;
            if (worker.Returning && (worker.Receiver < 0 || Find(worker.Receiver) == null))
            {
                if (worker.Receiver >= 0 || Tick >= worker.ServiceAt) RidgeReturn(worker);
                return;
            }
            var site = layout.Site(worker.NodeId);
            if(worker.RouteHeld && NorthernJob(worker)) return;
            if (worker.Path?.Count > 0)
            {
                if (worker.Stalled < 2 * Rate || Tick < worker.ServiceAt) return;
                worker.ServiceAt = Tick + Rate;
                int alternate = RidgeLane(worker, worker.NodeId);
                if (alternate < 0) return;
                if (worker.Returning)
                {
                    worker.Slot = alternate;
                    RidgeReturn(worker);
                }
                else
                {
                    var p = layout.PickupAt(worker.NodeId, alternate);
                    if ((worker.Duty==Duty.Off || SafeTrip(worker,FieldRoute(worker,p.X,p.Y))) &&
                        NorthRoute(worker, p.X, p.Y)) worker.Slot = alternate;
                }
                return;
            }
            if (worker.Returning)
            {
                // Recheck the receiver and actual receiving face after the
                // volley. A stopped or reassigned worker cannot pay remotely.
                Unit? receiver = Find(worker.Receiver);
                if (receiver == null || receiver.BuildTicks > 0) { RidgeReturn(worker); return; }
                var point = layout.DeliveryAt(receiver.Pad,
                    worker.Slot, site.Type != 0);
                if (Distance2(worker, point.X, point.Y) > 1) { RidgeReturn(worker); return; }
                if(worker.Scrap>0) { GridDeposit(worker); return; }
                if(ColdShop(worker.Seat)) return;
                if (worker.CargoKind == 0)
                {
                    int credit=Config.Refine(false,worker.Cargo+DrawRack(worker.Seat),ref alloyFraction[worker.Seat]);
                    stock[worker.Seat] += credit;
                    study[worker.Seat].Delivered += credit;
                }
                else
                {
                    int credit=Config.Refine(true,worker.Cargo,ref rareFraction[worker.Seat]);
                    rare[worker.Seat] += credit;
                    study[worker.Seat].Rare += credit;
                }
                RidgeCredit(worker);
                worker.Cargo = worker.CargoKind = 0;
                worker.LoadNode = -1;
                worker.Returning = false;
                worker.Receiver = -1;
                var next = layout.PickupAt(worker.NodeId, worker.Slot);
                if (!layout.Active(Config,worker.NodeId) || (remaining[worker.NodeId] == 0 && RidgeVisible(worker.Seat, site.X, site.Y)) ||
                    (worker.Duty!=Duty.Off && (RidgeLayout.IsRare(site.Type)!=(worker.Duty==Duty.Rare) ||
                     !SafeTrip(worker,FieldRoute(worker,next.X,next.Y)))) ||
                    !NorthRoute(worker, next.X, next.Y)) ReleaseTask(worker);
                else worker.State = Work.Gather;
                return;
            }
            var pickup = layout.PickupAt(worker.NodeId, worker.Slot);
            if (Distance2(worker, pickup.X, pickup.Y) > 1 || remaining[worker.NodeId] == 0)
            {
                ReleaseTask(worker);
                return;
            }
            // Quote one harvest on arrival. Other workers can still deplete
            // the deposit before this load is physically extracted.
            if (worker.WorkTicks == 0)
            {
                worker.WorkTicks = study[worker.Seat].Fit==RidgeAdvance.Tools
                    ? FasterCycle(Config.GatherTicks,Config.ToolsPercent) : Config.GatherTicks;
                worker.GatherLoad = VeteranBonus(worker, Config.Load(RidgeLayout.IsRare(site.Type)));
            }
            if (--worker.WorkTicks > 0) return;
            worker.LoadNode = worker.NodeId;
            worker.CargoKind = RidgeLayout.IsRare(site.Type) ? 1 : 0;
            worker.Cargo = Math.Min(remaining[worker.NodeId], worker.GatherLoad);
            worker.GatherLoad = 0;
            remaining[worker.NodeId] -= worker.Cargo;
            mined[worker.NodeId] += worker.Cargo;
            RidgeReturn(worker);
        }

        private DuelView RidgeView(int seat, bool all=false)
        {
            var visible = new List<Contact>(units.Count);
            foreach (var u in units)
            {
                if (!all && !RidgeVisible(seat, u)) continue;
                int x = Round(u.X), y = Round(u.Y);
                var c = new Contact
                {
                    Id = u.Id, Seat = u.Seat, Kind = u.Kind, X = x, Y = y,
                    FaceX=u.FaceX, FaceY=u.FaceY,
                    Health = u.Health, Maximum = u.Maximum, TargetX = x, TargetY = y,
                    FiringAt = u.FiringAt, BuildTicks = u.BuildTicks,
                    FieldStage=FieldStatus(u),
                    Pad = RidgeStats.Mobile(u.Kind) ? -1 : u.Pad
                };
                if (all || u.Seat == seat)
                {
                    c.AimSite=u.AimSite;
                    c.Concealed=Concealed(u); c.Jamming=u.Jamming;
                    c.Rounds=u.Rounds; c.AmmoPack=u.AmmoPack; c.ResupplyId=u.ResupplyId;
                    c.Speed=u.Speed; c.Reach=LiveReach(u); c.Damage=u.Damage; c.Period=u.Period;
                    c.ActorStats=u.Stats;
                    c.Fire=u.Fire;
                    c.Duty=u.Duty;
                    c.Standby=u.Standby;
                    c.Product=u.Product;
                    c.Maintain=u.Maintain;
                    c.HasRally=u.HasRally;
                    c.RallyNode=u.RallyNode;
                    c.Veteran = u.Veteran;
                    c.TargetX = u.TargetX;
                    c.TargetY = u.TargetY;
                    c.State = u.State;
                    c.AttackId = u.AttackId;
                    c.RepairId = u.RepairId;
                    c.NodeId = u.NodeId;
                    c.Pad = u.Pad;
                    c.RouteHeld=u.RouteHeld;
                    c.EscortId=u.EscortId;
                    c.Scrap=u.Scrap;
                    c.Cargo = u.Cargo;
                    c.CargoKind = u.CargoKind;
                    TrainingView(u,c);
                    if(RidgeStats.Mobile(u.Kind)) c.Crew=CrewStatus(u);
                    c.RallyX = u.RallyX;
                    c.RallyY = u.RallyY;
                    c.WorkTicks = u.WorkTicks;
                }
                visible.Add(c);
            }
            foreach (var c in visible)
            {
                if (c.FiringAt >= 0 && !visible.Exists(v => v.Id == c.FiringAt)) c.FiringAt = -1;
                if (c.AttackId >= 0 && !visible.Exists(v => v.Id == c.AttackId)) c.AttackId = -1;
                if (c.RepairId >= 0 && !visible.Exists(v => v.Id == c.RepairId))
                {
                    c.RepairId = -1;
                    c.State = Work.Idle;
                    c.WorkTicks = 0;
                    c.TargetX = c.X;
                    c.TargetY = c.Y;
                }
            }
            int observed=0;
            var amounts = new int[remaining.Length];
            for (int i = 0; i < amounts.Length; i++)
            {
                var site = layout.Site(i);
                // A spare starting berth never held ore. Do not draw an
                // exhausted tray on the observer map for an unused opening.
                if(all && site.Type==0 && i!=RidgeLayout.HomeNode(homePads[site.Seat]))
                {
                    amounts[i]=-1;
                    continue;
                }
                if(all || RidgeVisible(seat,site.X,site.Y))
                {
                    observed|=1<<i;
                    amounts[i]=remaining[i];
                }
                else if(site.Seat!=seat) amounts[i]=-1;
                else amounts[i]=layout.Active(Config,i) && (site.Type!=0 ||
                    i==RidgeLayout.HomeNode(homePads[seat])) ? layout.Deposit(Config,i) : 0;
            }
            var result = new DuelView
            {
                Map = map, Tick = Tick, Seat = seat, Winner = Winner, Plan = plans[seat],
                KeepAlloy=keepAlloy[seat], KeepRare=keepRare[seat],
                Layout = layout, HomePad = homePads[seat], RivalHomePad = !all && Config.Fog ? discovered[seat] : homePads[1-seat],
                Doctrine = study[seat].Branch, Siege = study[seat].Siege, Fit=study[seat].Fit,
                NetworkReady=LinkedSites(seat),NetworkBuilt=study[seat].Linked,NetworkActive=NetworkOn(seat),
                StudyPaidAlloy=study[seat].Paid,StudyPaidRare=study[seat].PaidRare,
                AlloyFraction=alloyFraction[seat], RareFraction=rareFraction[seat],
                Delivered = study[seat].Delivered, DeliveredRare = study[seat].Rare,
                Research = study[seat].Id, ResearchSite = study[seat].Site,
                ResearchTicks = study[seat].Left, ResearchTotal = study[seat].Total,
                Own = sides[seat], Rival = sides[1 - seat], Stock = stock[seat], Rare = rare[seat],
                Units = visible.ToArray(), Remaining = amounts, ObservedSeams=observed, Events = all ? Array.Empty<BattleEvent>() : RidgeEvents(seat),
                HomeWorks=ReportWorks(seat,seat),AwayWorks=all ? works[1-seat] : ReportWorks(seat,1-seat),
                Features=SurveyFeatures(seat,all), EventSerial = shotSerial[seat], EffectsThrough = retiredEffects[seat],
                Config = Config, FutureStats=futureStats??Config, Solo = Solo, Paused = Paused, DeadPosition = deadPosition, ConfigRevision = ConfigRevision
            };
            result.Cancelled=cancelledJobs[seat];
            CrewHistory(result);
            ShelterView(result);
            GridView(result,all);
            EngineeringView(result,all);
            return result;
        }
    }
}
