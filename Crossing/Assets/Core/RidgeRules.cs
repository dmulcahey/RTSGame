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
            Hull.Base => 140, Hull.Depot => 260, Hull.Tower => 160,
            Hull.Dock => 180, Hull.Skimmer => 60, Hull.Cutter => 130, Hull.Ferry => 90, _ => RidgeDesigns.Added(kind) ? RidgeDesigns.Get(kind).Alloy : 0
        };

        public static int RareCost(Hull kind) => kind == Hull.Heavy ? 30 : RidgeDesigns.Added(kind) ? RidgeDesigns.Get(kind).Rare : 0;

        public static int Duration(Hull kind) => kind switch
        {
            Hull.Worker => 180, Hull.Scout => 210, Hull.Patrol => 240, Hull.Base => 540,
            Hull.Heavy or Hull.Depot or Hull.Tower => 360,
            Hull.Dock => 450, Hull.Skimmer => 240, Hull.Cutter => 420, Hull.Ferry => 330, _ => RidgeDesigns.Added(kind) ? RidgeDesigns.Get(kind).Ticks : 0
        };

        public static bool Trainer(Hull kind) =>
            kind is Hull.Base or Hull.Depot or Hull.Dock or Hull.Hall or Hull.Substation or Hull.Workshop or Hull.Crane;

        public static bool CanTrain(Hull producer, Hull kind) =>
            RidgeDesigns.Added(kind) ? RidgeDesigns.CanProduce(producer,kind) :
            (producer is Hull.Base or Hull.Depot or Hull.Dock) && RidgeStanding.Recruit(kind) &&
            (producer == Hull.Dock) == RidgeStats.Marine(kind);

        public static bool CanRetrain(DuelView view) => RetrainId(view) > 0;

        public static int RetrainId(DuelView view) => RidgeRecruitment.From(view).RetrainId;
    }

    public sealed partial class Duel
    {
        private readonly int[] rare;
        private readonly int[] alloyFraction, rareFraction;
        private readonly int[] remaining;

        private Unit RidgeAdd(int seat, Hull kind, (int X, int Y) point, RidgeConfig? stats=null,int heading=0)
        {
            // Only a successful insertion advances the saved identity stream.
            ref int pending = ref PendingId(seat);
            var u = new Unit(pending,seat,kind,point.X,point.Y,sides[seat],units.Staging) { Stats=stats, Heading=heading };
            RidgeApplyStats(u);
            u.FaceX=BankOf(seat)==0?1000:-1000;
            if(kind==Hull.Dock)
            {
                if(layout.Coast==null || !layout.Coast.TryDock(point.X,point.Y,out var shore,heading:layout.WorldScale ? heading : null))
                    throw new InvalidOperationException("A dock needs a surveyed shore.");
                FaceOffshore(u,shore);
            }
            if(kind==Hull.Heavy) u.Rounds=Config.Magazine;
            if(RidgeStats.Mobile(kind)) u.SalvageBasis=Config.Price(kind);
            units.Add(u);
            CommitId(ref pending);
            return u;
        }

        // Extraction, public availability and visibility are independent.
        private readonly int[] mined;
        private bool AssignedSeam(int node)
        {
            foreach(int pad in homePads)
                if(node==RidgeLayout.HomeNode(pad)) return true;
            return false;
        }

        private void RefreshSeams()
        {
            for(int i=0;i<remaining.Length;i++)
            {
                var site=layout.Site(i);
                remaining[i] = !layout.Active(Config,i) || site.Type==0 && !AssignedSeam(i)
                    ? 0 : Math.Max(0,layout.Deposit(Config,i)-mined[i]);
            }
        }

        private void RidgeSetup()
        {
            RefreshSeams();
            StartWorks();
            for (int seat = 0; seat < SeatCount; seat++)
            {
                if(layout.FreePlacement) { SetupHomestead(seat); continue; }
                RidgeAdd(seat, Hull.Lead, layout.StartAt(seat, homePads[seat], 0));
                RidgeAdd(seat, Hull.Base, layout.Pad(homePads[seat])).Pad = homePads[seat];
                // Preserve the layout slots and reserved opening IDs when a
                // preset omits crews. New orders never reuse missing slots.
                for (int i = 1; i <= 8; i++)
                {
                    bool worker = i <= RidgeLayout.SlotCount;
                    if (worker ? i > Config.StartingWorkers : i - RidgeLayout.SlotCount > Config.StartingGuards)
                        AllocateId(seat);
                    else
                        RidgeAdd(seat, worker ? Hull.Worker : Hull.Patrol, layout.StartAt(seat, homePads[seat], i));
                }
            }
            RefreshBuildings();
        }

        private bool RidgeOrder(int seat, Directive order, ref OrderDecision decision)
        {
            if (order.Action == Maneuver.Concede)
            {
                if (order.Unit != 0 || order.X != 0 || order.Y != 0) return false;
                Withdraw(seat);
                return true;
            }
            if (order.Action == Maneuver.Commit)
            {
                if (plans[seat] != 0 || order.Unit != 1 || order.X != 0 || order.Y != 0) return false;
                plans[seat] = 1;
                if(BothReady)
                {
                    // Resolve simultaneous private choices as a pair. Neither
                    // a speculative command nor command order can claim land.
                    deploymentConflict=layout.WorldScale && DeploymentConflict();
                    if(deploymentConflict)
                    {
                        Array.Clear(plans,0,plans.Length);
                        return true;
                    }
                    ObserveBuildings();
                }
                return true;
            }
            if(order.Action==Maneuver.FoundHome)
            {
                if(layout.WorldScale && order.Unit>0)
                    return order.Flags==OrderFlags.Exact && ChooseCrew(seat,order.Unit,order.X,order.Y);
                if(!RidgeStanding.Valid(order.Action,order.Unit,order.X,order.Y) ||
                   !ChooseHome(seat,order.X,order.Y,order.Heading)) return false;
                RefreshBuildings();
                return true;
            }
            if (!BothReady) return false;
            if(order.Action==Maneuver.SiteWorks)
                return layout.FreePlacement && RidgeStanding.Valid(order.Action,order.Unit,order.X,order.Y) && SiteWorks(seat,order);
            if(order.Action==Maneuver.Found) return WorksOrder(seat,order);
            if(order.Action==Maneuver.Grid) return GridOrder(seat,order);
            if(order.Action==Maneuver.Reserve)
            {
                if(!RidgeStanding.Valid(order.Action,order.Unit,order.X,order.Y)) return false;
                decision.LocalSight=true;
                keepAlloy[seat]=order.X;
                keepRare[seat]=order.Y;
                return true;
            }
            Unit? u = Find(order.Unit);
            if(u==null && layout.WorldScale)
                return RampOrder(seat,order) || decision.Refuse(RidgeReason.Unavailable);
            if (u == null || u.Seat != seat || u.Health <= 0 || u.BuildTicks > 0)
                return decision.Refuse(RidgeReason.Unavailable);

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
                    if (!RidgeStanding.Valid(order.Action,u.Id,order.X,order.Y) || !CancelJob(u,order.X)) return false;
                    decision.Job = cancelledJobs[seat];
                    decision.Pending = u.Training.Count;
                    return true;
                case Maneuver.Recover:
                    return u.Kind==Hull.Worker && u.AmmoPack==0 && (uint)order.Y<=1 && order.X>0 && RecoverOrder(u,order.X,order.Y==1);
                case Maneuver.Shelter:
                case Maneuver.Evacuate:
                case Maneuver.HoldPost:
                    return RidgeStanding.Valid(order.Action,u.Id,order.X,order.Y) && ShelterOrder(u,order);
                case Maneuver.Land:
                    return RidgeStanding.Valid(order.Action,u.Id,order.X,order.Y) && LandOrder(u,order);
                case Maneuver.Stance:
                case Maneuver.Maintain:
                case Maneuver.RallyNode:
                    decision.LocalSight=layout.WorldScale;
                    return StandingOrder(u,order);
                case Maneuver.Duty:
                    return StandingOrder(u,order);
                case Maneuver.Research:
                    return order.Y == 0 && StartStudy(u,order.X);
                case Maneuver.CancelResearch:
                    return order.Y == 0 && order.X == 0 && CancelStudy(u);
                case Maneuver.Train:
                    return order.Y >= 0 && (uint)order.X <= byte.MaxValue &&
                        RidgeTrain(u,order,ref decision);
                case Maneuver.Rally:
                    if (!RidgeEconomy.Trainer(u.Kind)) return false;
                    if (u.Kind==Hull.Dock ? !RidgeFleet.Navigable(TravelFor(seat),order.X,order.Y,seat)
                                         : TravelFor(seat).Blocked(order.X,order.Y)) return false;
                    u.RallyNode=-1;
                    decision.LocalSight=true;
                    u.HasRally = true;
                    u.RallyX = order.X;
                    u.RallyY = order.Y;
                    return true;
                case Maneuver.Attack:
                    RedirectSight(u,ref decision);
                    return order.Y == 0 && RidgeAttack(u, order.X);
                case Maneuver.Gather:
                    if(RidgeDesigns.Industrial(u.Kind)) return order.Y==0 && HarvestStart(u,order.X);
                    if(u.Kind==Hull.Skimmer) return order.Y==0 && Skim(u,order.X);
                    // A worker redirect keeps its sensor origin until travel.
                    if(u.Kind==Hull.Worker) RedirectSight(u,ref decision);
                    return u.Kind == Hull.Worker && order.Y == 0 && RidgeGather(u, order.X);
                case Maneuver.Operate:
                    return Operate(u,order,ref decision);
                case >= Maneuver.PlaceHall and <= Maneuver.PlaceCrane:
                case Maneuver.PlaceBase:
                case Maneuver.PlaceDepot:
                case Maneuver.PlaceTower:
                case Maneuver.PlaceDock:
                case Maneuver.ResumeSite:
                    return PlaceBuilding(u,order,ref decision);
                case Maneuver.Build:
                    return !layout.FreePlacement && u.Kind == Hull.Worker && RidgeBuild(u, order.X, order.Y);
                case Maneuver.Repair:
                    return u.Kind == Hull.Worker && order.Y == 0 && RidgeRepair(u, order.X);
                case Maneuver.March:
                    if (!RidgeStats.Mobile(u.Kind) || !LandmarkReadyToMarch(u) ||
                        !RidgeRoute(u, order.X, order.Y)) return false;
                    RedirectSight(u,ref decision);
                    ReleaseTask(u);
                    LandmarkMarch(u);
                    u.State = Work.Move;
                    return true;
                case Maneuver.Stop:
                    if (order.X != 0 || order.Y != 0) return false;
                    RedirectSight(u,ref decision);
                    u.AttackId = -1;
                    if(!layout.WorldScale || (order.Flags & OrderFlags.Reset)!=0) u.Fire=FirePolicy.Free;
                    if(layout.WorldScale && u.Kind==Hull.Ferry) CancelRamp(u);
                    u.Duty=Duty.Off;
                    u.Maintain=0;
                    u.Product=default;
                    u.RallyNode=-1;
                    u.Standby=Standby.Ready;
                    if (RidgeStats.Mobile(u.Kind))
                    {
                        RidgeStop(u);
                        ReleaseTask(u);
                        LandmarkStop(u);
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

        // A point unit changes neither origin nor hull before Travel.
        // Force the full boundary check for deployment, interference and
        // assignments whose cancellation can affect another source.
        private void RedirectSight(Unit u,ref OrderDecision decision)
        {
            if (!RidgeBody.IsPoint(u.Kind) || u.Emitting || u.Detail.Deployed ||
                u.Detail.Mode!=FieldOp.None || works[u.Seat].Builder==u.Id) return;
            decision.LocalSight=true;
            if (u.Kind==Hull.Scout) decision.Scanner=u;
        }

        private bool deadPosition;

        private void RidgeStep()
        {
            EnterPhase(RidgePhase.Clock);
            Tick++;
            // A snapshot can have zero, one or many readers. Advance every
            // history once, before any new events or reports for this tick.
            foreach (var events in recentShots) BattleEvent.Expire(events, Tick);
            if (audience != null)
                foreach (var events in audience) BattleEvent.Expire(events, Tick);
            if(RidgeTactics.Light(Config,Tick)<RidgeTactics.Light(Config,Tick-1)) RetireEvents();
            EnterPhase(RidgePhase.Grid);
            GridStep();
            EnterPhase(RidgePhase.Pursuit);
            RidgePursuit();
            EnterPhase(RidgePhase.Travel);
            RidgeTravel();
            EnterPhase(RidgePhase.Combat);
            RidgeCombat();
            EnterPhase(RidgePhase.Features);
            ResolveFeatures();
            EnterPhase(RidgePhase.Engineering);
            EngineeringStep();

            // Both sides' damage resolves before either result. Dead carriers
            // cannot unload and destroyed factories cannot complete orders.
            EnterPhase(RidgePhase.Casualties);
            int survivors = 0;
            dueWork.Begin(this);
            foreach (var u in units)
            {
                if (u.Health <= 0)
                {
                    DestroyOrders(u);
                    CrewLost(u);
                    if (u.Kind == Hull.Worker) ReleaseTask(u);
                    else if (u.Kind==Hull.Clinic) CivicRelease(u);
                    continue;
                }
                dueWork.Include(this,u);
                // A dock supplies the field force but cannot keep a defeated bank alive.
                if (u.BuildTicks == 0 && RidgeDesigns.Qualifies(u.Kind)) survivors |= 1 << u.Seat;
            }
            int casualties=units.RetireDead();
            dueWork.Seal(this);
            if(casualties!=0) RefreshBuildings();
            EnterPhase(RidgePhase.Shelter);
            ShelterStep();
            EnterPhase(RidgePhase.Escort);
            EscortStep();
            if(Contested(survivors & ActiveMask)) { EnterPhase(RidgePhase.Works); WorksStep(); }
            EnterPhase(RidgePhase.Observation);
            if(layout.FreePlacement && CampusReport.Enabled(Participants.Paired,layout,Config)) RefreshBuildings();
            else ObserveBuildings();
            EnterPhase(RidgePhase.Allocation);
            GridAllocate();
#if CROSSING_PROBE
            if(Probe.Hold) foreach(var unit in units)
                if(unit.Seat==0 && unit.Kind==Hull.Base) grid[0].Held[unit.Id]=1;
#endif
            EnterPhase(RidgePhase.Victory);
            Settle(survivors);
            if(Winner>=0) return;

            EnterPhase(RidgePhase.Economy);
            for (int seat=0;seat<SeatCount;seat++)
            {
                if(!InPlay(seat)) continue;
                CivicStep(seat);
                FarStep(seat);
                HarvestStep(seat);
                LandmarkStep(seat);
            }

            // An actor created during this pass first acts on the next tick.
            EnterPhase(RidgePhase.Work);
            var working=dueWork.Select(this,RidgePhase.Work);
            for(int i=working.Next();i>=0;i=working.Next())
            {
                DueVisit(RidgePhase.Work);
                Unit u = units[i];
                if (u.Kind==Hull.Skimmer) { SkimStep(u); continue; }
                if (u.Kind == Hull.Worker && u.State is not (Work.Engineer or Work.Commission or Work.Fell)) RidgeWork(u);
                else if(u.Kind==Hull.Worker) continue;
                else if (u.Training.Count != 0 && GridRuns(u)) RidgeProduce(u);
            }
            EnterPhase(RidgePhase.Research);
            for (int seat=0;seat<SeatCount;seat++)
            {
                if(!InPlay(seat)) continue;
                AdvanceStudy(seat);
                // A permanent district becomes known only after a friendly observer
                // has actually seen the occupied site. Do this in simulation time.
                if(layout.FreePlacement) continue;
                if(discovered[seat]>=0 || !Config.Fog) continue;
                for(int owner=0;owner<SeatCount;++owner)
                {
                    if(!Hostile(seat,owner)) continue;
                    var p=layout.Pad(homePads[owner]);
                    if(RidgeVisible(seat,p.X,p.Y)) discovered[seat]=homePads[owner];
                }
            }
            EnterPhase(RidgePhase.FinalObservation);
            ObserveBuildings();
            EnterPhase(RidgePhase.Standing);
            StandingStep();
            if(layout.WorldScale) { EnterPhase(RidgePhase.Intents); AdvanceIntents(); }
            EnterPhase(RidgePhase.End);
            if (RidgeDeadPosition())
            {
                deadPosition = true;
                Winner = RidgeOutcome.Draw;
            }
        }

        // Reassignment preserves physical cargo. Until the worker reaches
        // a build site its fee is held, then consumed by exactly one foundation.
        private void HoldRoute(Unit u)
        {
            if(layout.WorldScale && u.State==Work.Move && u.EscortId==0 &&
                (u.Flags!=OrderFlags.None || u.Orders?.Count>0) &&
                (u.Detail.Mode==FieldOp.None || u.Kind==Hull.Procession && u.Detail.Mode==FieldOp.Service))
            {
                HoldWaypoint(u,u.TargetX,u.TargetY);
                return;
            }
            if((layout.WorldScale && u.Kind==Hull.Worker && u.State is Work.Build or Work.Commission) ||
               (layout.FreeSpans && u.State==Work.Engineer))
            {
                // A worker can wait for a door without surrendering the paid
                // project. Stop and replacement use normal cancellation.
                u.Path?.Clear();
                u.RouteHeld=true;
                u.Standby=Standby.NoLane;
                return;
            }
            RidgeStop(u);
            ReleaseTask(u);
            u.RouteHeld=true;
            u.Duty=Duty.Off;
            u.Standby=Standby.Unsafe;
        }

        private void ReleaseTask(Unit u)
        {
            CivicRelease(u);
            CancelFarAction(u);
            LeaveHarvest(u);
            if (u.Kind is Hull.Patrol or Hull.Heavy or Hull.Scout) u.Detail=default;
            LeaveEngineering(u);
            u.SiteTerms=null;
            u.PlannedHeading=u.PlannedX=u.PlannedY=u.DeliveryX=u.DeliveryY=0;
            u.PlannedKind=default;
            u.DropOnly=false;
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
            u.SetJamming(units,false);
            u.RepairId = -1;
            u.RepairTerms = null;
            u.WorkTicks = u.GatherLoad = u.ServiceAt = u.ConstructionTicks = 0;
            u.Returning = false;
            u.State = Work.Idle;
        }

        internal static bool TargetOverlap(Hull mover, int x, int y, Hull other, int tx, int ty,
            RidgeScaleSnapshot? scale=null)
        {
            if (!RidgeStats.Mobile(other) || RidgeStats.Marine(other) != RidgeStats.Marine(mover)) return false;
            long gap = Gap(mover, other, scale??RidgeScale.Default);
            return RidgeSpan(x, y, tx, ty) < gap * gap;
        }

        private bool AssignedTarget(Unit mover,Unit other,int x,int y)
        {
            if (!RidgeStats.Mobile(other.Kind) || RidgeStats.Marine(mover.Kind)!=RidgeStats.Marine(other.Kind))
                return false;
            long gap=Gap(mover,other);
            return RidgeSpan(x,y,other.TargetX,other.TargetY)<gap*gap;
        }

        private bool Assigned(Unit mover, int x, int y, Unit? except = null,ReadOnlySpan<uint> rows=default)
        {
            var scan=new CandidateRows(rows,units.Count);
            for(int i=scan.Next();i>=0;i=scan.Next())
            {
                var u=units[i];
                if(u!=mover && u!=except && u.Seat==mover.Seat && AssignedTarget(mover,u,x,y)) return true;
            }
            return false;
        }

        private void RidgeDispatch(Unit producer, Unit child)
        {
            if (child.Kind==Hull.Procession ||
                layout.WorldScale && child.Kind==Hull.Mover && !producer.HasRally) return;
            if (layout.WorldScale && DispatchIntent(producer,child)) return;
            if (producer.Kind==Hull.Dock)
            {
                Launch(producer,child);
                return;
            }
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
                    int x = producer.RallyX + (BankOf(child.Seat) == 0 ? dx : -dx) * 1800;
                    int y = producer.RallyY + dy * 1800;
                    if (layout.FreePlacement && !RidgeConvoy.Fits(TravelFor(child.Seat),child.Kind,x,y) ||
                        Assigned(child, x, y) || !TravelFor(producer.Seat).Clear(producer.RallyX, producer.RallyY, x, y) ||
                        !RidgeRoute(child, x, y)) continue;
                    child.State = Work.Move;
                    return;
                }
            }
            double nearest = double.PositiveInfinity;
            (int X, int Y) best = default;
            for (int i = 0; i < RidgeLayout.BerthCount; i++)
            {
                var point = layout.FreePlacement ? SiteOf(producer).Muster(i) : layout.Muster(producer.Pad, i);
                if(layout.FreePlacement && !RidgeConvoy.Fits(TravelFor(child.Seat),child.Kind,point.X,point.Y)) continue;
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
                if(layout.FreePlacement && !CanCommitSite(worker))
                {
                    HoldRoute(worker);
                    worker.Standby=Standby.NoLane;
                    return;
                }
                Hull kind = layout.FreePlacement ? worker.PlannedKind : StructureKind(worker.Pad);
                var lot=layout.FreePlacement ? (worker.PlannedX,worker.PlannedY) : layout.Pad(worker.Pad);
                building = RidgeAdd(worker.Seat,kind,lot,worker.SiteTerms,worker.PlannedHeading);
                worker.SiteTerms=null;
                building.Pad = worker.Pad;
                building.ConstructionTicks = building.BuildTicks = worker.ConstructionTicks;
                building.Escrow = worker.Escrow;
                building.RareEscrow = worker.RareEscrow;
                building.Health = Math.Max(1, building.Maximum / 5);
                building.State = Work.Build;
                worker.Foundation = building.Id;
                worker.Escrow = worker.RareEscrow = 0;
                RefreshBuildings();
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
            if ((uint)node >= remaining.Length || !layout.Active(Config,node) || layout.WetNode(node)) return false;
            var site = layout.Site(node);
            if ((site.Seat != BankOf(worker.Seat) || layout.CoastNode(node)) && !RidgeVisible(worker.Seat,site.X,site.Y)) return false;
            if (site.Type == 0 && site.Seat == worker.Seat && node != RidgeLayout.HomeNode(homePads[worker.Seat])) return false;
            // Hidden depletion must not be revealed by order acceptance.
            if (remaining[node] == 0 && worker.Cargo == 0 &&
                RidgeVisible(worker.Seat, site.X, site.Y)) return false;
            if (worker.NodeId == node) return true;
            int slot = RidgeLane(worker, node);
            if(slot<0 && layout.FreePlacement && worker.Cargo>0)
            {
                ReleaseTask(worker);
                worker.DropOnly=true;
                worker.NodeId=node;
                RidgeReturn(worker);
                return true;
            }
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

        private static bool PickupsOverlap((int X, int Y) a, (int X, int Y) b, RidgeScaleSnapshot scale) =>
            TargetOverlap(Hull.Worker, a.X, a.Y, Hull.Worker, b.X, b.Y, scale);

        // One possible obstruction per seat, deposit and lane. A one-based
        // roster position is only a search hint. Movement, slot reuse, edits
        // and returning carriers all require testing the current actor again.
        // Never retain an open lane, a command result or another seat's map.
        private sealed partial class CandidateGrid
        {
            private int[]? pickupBlockers;
            internal Span<int> Pickups(Duel game,int seat,int node)
            {
                const int count=RidgeLayout.SlotCount;
                int sites=game.remaining.Length;
                pickupBlockers??=new int[game.SeatCount*sites*count];
                return pickupBlockers.AsSpan((seat*sites+node)*count,count);
            }
        }
        partial void PickupScan(bool reused);

        // Home lanes run straight across the short yard. Both northern
        // deposits use the same receiving face, so their five return lanes
        // must be reserved together. Keep inner ore berths apart as well.
        private int RidgeLane(Unit worker, int node)
        {
            var site = layout.Site(node);
            bool Blocks(Unit other,int slot,(int X,int Y) point)
            {
                if(other==worker || other.Seat!=worker.Seat) return false;
                if(AssignedTarget(worker,other,point.X,point.Y)) return true;
                if(other.NodeId<0 || other.Slot<0 || other.Kind!=Hull.Worker) return false;
                // Returning workers still own their pickup, even if their
                // current destination is a different receiving bay.
                if(layout.FreePlacement)
                    return other.NodeId==node ? other.Slot==slot :
                        PickupsOverlap(point,layout.PickupAt(other.NodeId,other.Slot),Scale);
                var reserved=layout.Site(other.NodeId);
                if((reserved.Type+1)/2!=(site.Type+1)/2) return false;
                // Requisition across banks still uses our own receiving face.
                if(other.Slot==slot) return true;
                if(reserved.Seat!=site.Seat) return false;
                var p=layout.PickupAt(other.NodeId,other.Slot);
                double dx=point.X-p.X,dy=point.Y-p.Y;
                int gap=Gap(worker,other);
                bool outer=layout.Outer(node);
                return outer!=layout.Outer(other.NodeId) && (outer ? slot<=other.Slot : slot>=other.Slot) ||
                    dx*dx+dy*dy<gap*gap;
            }

            var hints=units.Count>=CandidateGrid.MinRoster && candidates?.Blockers!=false ?
                (candidates??=new CandidateGrid()).Pickups(this,worker.Seat,node) : default;
            int best = -1;
            double score = double.PositiveInfinity;
            for (int i = 0; i < RidgeLayout.SlotCount; i++)
            {
                if (worker.NodeId == node && i == worker.Slot) continue;
                var point = layout.PickupAt(node, i);
                int hint=hints.IsEmpty ? -1 : hints[i]-1;
                if((uint)hint<(uint)units.Count && Blocks(units[hint],i,point))
                {
                    PickupScan(true);
                    continue;
                }
                if(layout.FreePlacement && TravelFor(worker.Seat).Blocked(point.X,point.Y)) continue;
                PickupScan(false);
                bool occupied = false;
                for(int j=0;j<units.Count;j++)
                {
                    if(!Blocks(units[j],i,point)) continue;
                    if(!hints.IsEmpty) hints[i]=j+1;
                    occupied=true;
                    break;
                }
                if (occupied) continue;
                // Favour separate sides of the exposed depot for rare and
                // reserve ore. Preserve the nearest lane in the home yard.
                double cost = layout.FreePlacement || site.Type == 0 ? Distance2(worker, point.X, point.Y) :
                    layout.Outer(node) ? RidgeLayout.SlotCount - i : i;
                if (cost >= score) continue;
                best = i;
                score = cost;
            }
            return best;
        }

        private void RidgeReturn(Unit worker,bool skipTerminal=false)
        {
            worker.State = Work.Return;
            worker.Returning = true;
            worker.Receiver = -1;
            worker.ServiceAt = Tick + Rate;
            if(layout.FreePlacement)
            {
                int slot=worker.Slot<0 ? RidgeLayout.SlotCount/2 : worker.Slot;
                bool ready=TryReceiver(worker,worker.NodeId,slot,worker.MapX,worker.MapY,
                    out int id,out var destination,out var path,out _,skipTerminal);
                if(id>0)
                {
                    worker.Receiver=id;
                    worker.DeliveryX=worker.TargetX=destination.X;
                    worker.DeliveryY=worker.TargetY=destination.Y;
                    if(ready) ResumeNorth(worker,path!);
                    else WaitNorth(worker,destination.X,destination.Y);
                    return;
                }
                worker.Standby=id<0 ? Standby.NoReceiver : Standby.Unsafe;
                RidgeStop(worker);
                return;
            }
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
            if(worker.Receiver>=0 && worker.Duty==Duty.Off && !Committed(worker) && FrontierCampus.Applies(layout,BankOf(worker.Seat),worker.X,worker.Y,target.X,target.Y))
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
                else if(layout.WorldScale && worker.RouteHeld) RetryBuilding(worker);
                else if(layout.WorldScale && worker.Stalled>=Rate && worker.Path?.Count>0 &&
                        OccupiedFace(worker,worker.TargetX,worker.TargetY))
                {
                    RidgeStop(worker);
                    HoldRoute(worker);
                    RetryBuilding(worker);
                }
                else if (!(worker.Path?.Count > 0))
                {
                    if(layout.FreePlacement && (Distance2(worker,worker.TargetX,worker.TargetY)>1 ||
                       !CurrentPassages.Visible(worker.TargetX,worker.TargetY,worker.PlannedX,worker.PlannedY)))
                        HoldRoute(worker);
                    else RidgeConstruct(worker);
                }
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
                if(layout.FreePlacement && worker.Returning)
                {
                    if(!Committed(worker)) RidgeReturn(worker,true);
                    return;
                }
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
                var point = layout.FreePlacement ? (X:worker.DeliveryX,Y:worker.DeliveryY) :
                    layout.DeliveryAt(receiver.Pad,worker.Slot,site.Type!=0);
                if(layout.FreePlacement && !CurrentPassages.Visible(point.X,point.Y,receiver.MapX,receiver.MapY))
                { RidgeReturn(worker,true); return; }
                if (Distance2(worker, point.X, point.Y) > 1) { RidgeReturn(worker); return; }
                if(worker.Scrap>0) { GridDeposit(worker); return; }
                if(ColdShop(worker.Seat)) return;
                DeliverSeam(worker);
                if(worker.DropOnly) { ReleaseTask(worker); return; }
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
            if (!ExtractSeam(worker)) return;
            RidgeReturn(worker);
        }

        // Deposits and northern works quote time and load on arrival. The
        // quote survives live edits but cannot reserve unextracted ore.
        private bool HarvestTick(Unit worker, bool rare, int available)
        {
            if (worker.WorkTicks == 0)
            {
                int duration=worker.Kind==Hull.Skimmer ? Config.SkimmerTicks : Config.GatherTicks;
                int load=worker.Kind==Hull.Skimmer ? Config.SkimmerLoad : Config.Load(rare);
                worker.WorkTicks = study[worker.Seat].Fit == RidgeAdvance.Tools
                    ? FasterCycle(duration, Config.ToolsPercent) : duration;
                worker.GatherLoad = VeteranBonus(worker, load);
            }
            if (--worker.WorkTicks > 0) return false;
            worker.CargoKind = rare ? 1 : 0;
            worker.Cargo = Math.Min(available, worker.GatherLoad);
            worker.GatherLoad = 0;
            return true;
        }

        // A hidden home-bank claim quotes the public survey budget. A
        // remote or coastal deposit discloses no quantity until observed.
        private int ReportedSeam(int seat,int node,bool opening,bool all,out bool observed,MapSight sight=default)
        {
            var site=layout.Site(node);
            observed=false;
            if(all && site.Type==0 && !AssignedSeam(node) ||
                opening && site.Seat!=BankOf(seat)) return -1;
            observed=all || SeesPoint(seat,site.X,site.Y,sight);
            if(observed) return remaining[node];
            if(site.Seat!=BankOf(seat) || layout.CoastNode(node)) return -1;
            return layout.Active(Config,node) && (site.Type!=0 ||
                node==RidgeLayout.HomeNode(homePads[seat])) ? layout.Deposit(Config,node) : 0;
        }

        // All authoritative fields can still be edited through refs between
        // cuts, even without a clock advance. Compare actual inputs, including
        // map-dependent values, once per actor before any viewer is prepared.
        private Contact CommonRow(Unit actor,Contact? previous)
        {
            var common=new Contact.Presentation
            {
                Id=actor.Id,Seat=actor.Seat,Kind=actor.Kind,X=actor.MapX,Y=actor.MapY,
                FaceX=actor.FaceX,FaceY=actor.FaceY,Heading=actor.Heading,WorldScale=layout.WorldScale,
                Faction=sides[actor.Seat],Health=actor.Health,Maximum=actor.Maximum,
                BuildTicks=actor.BuildTicks,FieldStage=FieldStatus(actor)
            };
            int pad=RidgeStats.Mobile(actor.Kind) ? -1 : actor.Pad;
            return Contact.Observe(Scale,common,pad,actor.FiringAt,actor.Detail.Observed(actor.Kind),previous);
        }

        private static ReportRows<Directive> ReportOrders(Queue<Directive>? queue,ReportRows<Directive>? prior)
        {
            if(queue==null || queue.Count==0) return Array.Empty<Directive>();
            if(prior!=null && prior.Length==queue.Count)
            {
                int i=0;
                foreach(var order in queue)
                {
                    var old=prior[i];
                    if(order.Unit!=old.Unit || order.Action!=old.Action || order.Flags!=old.Flags ||
                        order.X!=old.X || order.Y!=old.Y || order.Heading!=old.Heading ||
                        order.X2!=old.X2 || order.Y2!=old.Y2) break;
                    i++;
                }
                if(i==prior.Length) return prior;
            }
            return queue.ToArray();
        }

        private Contact OwnerRow(Unit u,Contact common,Contact? previous)
        {
            var c=Contact.OwnerValues.Empty;
            ReportRows<Directive> orders=Array.Empty<Directive>();
            var detail=new Contact.Exposure { Detail=u.Detail, Pad=u.Pad };
            if(RidgeFabrication.Product(u.Kind)!=default) ObserveAssembly(u,ref detail,u.Seat);
            if(layout.WorldScale)
            {
                c.Flags=u.Flags;
                orders=ReportOrders(u.Orders,previous?.Orders);
                c.GridMode=u.GridMode;
                c.Lab=u.Lab;
                detail.PlannedHeading=u.PlannedHeading;
            }
            c.AimSite=u.AimSite;
            if(u.Span>=0 && (RidgeBridgePermit.Builder(u.Kind) || u.State==Work.Breach)) c.Span=u.Span;
            c.Concealed=Concealed(u); c.Jamming=u.Emitting; c.JammerId=KnownJammer(u);
            c.Rounds=u.Rounds; c.AmmoPack=u.AmmoPack; c.ResupplyId=u.ResupplyId;
            c.Speed=u.Speed; c.Reach=LiveReach(u); c.Damage=u.Damage; c.Period=u.Period;
            c.Fire=u.Fire;
            c.Duty=u.Duty;
            c.Standby=u.Standby;
            c.Product=u.Product;
            c.Maintain=u.Maintain;
            c.HasRally=u.HasRally;
            c.RallyNode=u.RallyNode;
            c.Veteran = u.Veteran;
            detail.TargetX = u.TargetX;
            detail.TargetY = u.TargetY;
            c.State = u.State;
            c.AttackId = u.AttackId;
            c.RepairId = u.RepairId;
            DescribeShelter(u,ref c);
            // Stopping releases the lane, not the ore. The owner can
            // still order a delivery after this shoal leaves sight.
            c.NodeId = u.Kind==Hull.Skimmer && u.Cargo>0
                ? (u.NodeId>=0 ? u.NodeId : u.LoadNode) : u.DropOnly ? -1 : u.NodeId;
            if(layout.FreePlacement && u.Kind==Hull.Worker && u.State==Work.Build)
            {
                c.Placement=true;
                c.PlannedKind=u.PlannedKind;
                detail.PlannedX=u.PlannedX;
                detail.PlannedY=u.PlannedY;
                c.FoundationId=Math.Max(0,u.Foundation);
            }
            c.RouteHeld=u.RouteHeld;
            c.EscortId=u.EscortId;
            c.Scrap=u.Scrap;
            c.Cargo = u.Cargo;
            c.CargoKind = u.CargoKind;
            var jobs=TrainingView(u,ref c,previous?.Jobs);
            if(RidgeStats.Mobile(u.Kind)) c.Crew=CrewStatus(u);
            c.RallyX = u.RallyX;
            c.RallyY = u.RallyY;
            c.WorkTicks = u.WorkTicks;
            return common.ForOwner(detail,c,u.Stats,orders,jobs,previous);
        }

        private Contact ViewAssembly(Unit actor,int seat,Contact common)
        {
            var values=common.Visible;
            ObserveAssembly(actor,ref values,seat);
            return common.Assembly(values);
        }

        private Contact DescribeActor(Unit actor,int seat)
        {
            var common=CommonRow(actor,null);
            if(actor.Seat==seat) return OwnerRow(actor,common,null);
            return RidgeFabrication.Product(actor.Kind)==default ? common : ViewAssembly(actor,seat,common);
        }

        // One stream belongs to one Duel. Only the writer retains scratch.
        // All readers hold closed, authorized page directories by reference.
        private sealed class Publication
        {
            private sealed class Buffer
            {
                internal Contact[] Rows=Array.Empty<Contact>();
                internal int[] Positions=Array.Empty<int>();
                internal DuelView.ContactRows? Previous;
                internal int Count;

                internal Contact[] Reserve(int count)
                {
                    if(count>Rows.Length)
                    {
                        int capacity=Math.Max(count,2*Rows.Length);
                        Rows=new Contact[capacity];
                        Positions=new int[capacity];
                    }
                    Count=count;
                    return Rows;
                }

                internal void Release()
                {
                    Array.Clear(Rows,0,Count);
                    Array.Clear(Positions,0,Count);
                    Count=0;
                }
            }

            // Raw projections may differ from every committed view (e.g.
            // held grid or missing firing target). They stay private to the
            // producer. Cache one attachment per ordered slot, no history.
            private Contact[] templates=Array.Empty<Contact>();
            private Contact[] originals=Array.Empty<Contact>();
            private int cached;
#if CROSSING_CHECKS
            private int baked,privateRows;
#endif
            private int[] scouts=Array.Empty<int>();
            private ulong[] attachments=Array.Empty<ulong>();
            private bool[] renew=Array.Empty<bool>();
            private readonly Buffer[] views;
            private int priorCount;
            private int busy;

            internal Publication(Duel game)
            {
                views=new Buffer[game.SeatCount+1];
                for(int i=0;i<views.Length;i++) views[i]=new Buffer();
            }

            internal void Enter()
            {
                if(System.Threading.Interlocked.CompareExchange(ref busy,1,0)!=0)
                    throw new InvalidOperationException("A Watch publisher already has a writer.");
            }

            internal void Begin(Duel game,MapSight sight,bool opening)
            {
                int count=game.units.Count;
                var owners=views[0].Reserve(count);
                if(count<cached)
                {
                    Array.Clear(templates,count,cached-count);
                    Array.Clear(originals,count,cached-count);
                }
                if(templates.Length<count)
                {
                    int capacity=owners.Length;
                    Array.Resize(ref templates,capacity);
                    Array.Resize(ref originals,capacity);
                    scouts=new int[capacity];
                    renew=new bool[capacity];
                    Array.Resize(ref attachments,capacity);
                }
                cached=count;
#if CROSSING_CHECKS
                baked=privateRows=0;
#endif
                _=game.units.Sites;
                for(int i=0;i<count;++i)
                {
                    var actor=game.units[i];
                    renew[i]=i>=priorCount || attachments[i]!=actor.Generation;
                    var template=renew[i] ? null : templates[i];
                    var original=renew[i] ? null : originals[i];
                    templates[i]=game.CommonRow(actor,template);
                    originals[i]=owners[i]=game.OwnerRow(actor,templates[i],original);
#if CROSSING_CHECKS
                    if(template==null || !template.SharesPresentation(templates[i])) baked++;
                    if(original==null || !original.SharesPrivate(originals[i])) privateRows++;
#endif
                    scouts[i]=0;
                    // Only the writer borrows jammer scratch.
                    if(actor.Kind!=Hull.Scout || opening) continue;
                    for(int seat=0;seat<game.SeatCount;++seat)
                        if(game.Disclosed(seat,actor,sight)) scouts[i]|=1<<seat;
                }
            }

            internal Contact[] Full => views[0].Rows;
            internal Contact[] Select(int seat,int count) => views[seat+1].Reserve(count);

            internal Contact Project(Duel game,int seat,int i,int dst)
            {
                var buffer=views[seat+1];
                buffer.Positions[dst]=i;
                var row=templates[i];
                if(row.Seat==seat) return Full[i];
                return RidgeFabrication.Product(row.Kind)==default ? row :
                    game.ViewAssembly(game.units[i],seat,row);
            }

            internal DuelView.ContactRows Open(int viewer) =>
                new DuelView.ContactRows(views[viewer].Rows,views[viewer].Count,true,views[viewer].Previous);

            internal void Seal(Duel game,DuelView[] reports)
            {
                for(int i=0;i<views.Length;i++)
                {
                    var view=views[i];
#if CROSSING_CHECKS
                    reports[i].ProjectionWork=(i==0 ? baked : 0,i==0 ? privateRows : 0,reports[i].Selection.Stamps);
#endif
                    reports[i].Publish(new DuelView.ContactRows(view.Previous,view.Rows,view.Count,
                        reports[i].Seat,view.Positions,renew,Full,i==0 ? null : reports[0].Selection));
                }
                // Commit only after every viewer has sealed. No generation
                // carries a parent report, live unit or unselected roster.
                for(int i=0;i<views.Length;i++) views[i].Previous=reports[i].Selection;
                priorCount=game.units.Count;
                for(int i=0;i<priorCount;i++) attachments[i]=game.units[i].Generation;
            }

            internal void Discard(DuelView[] reports)
            {
                // Parallel.For has joined. Keep rejected projections held by
                // the fault controls detached from a subsequent serial retry.
                for(int i=1;i<views.Length;i++)
                {
#if CROSSING_CHECKS
                    if(reports[i] is DuelView failed)
                    {
                        var copy=new Contact[failed.Contacts.Length];
                        for(int j=0;j<copy.Length;j++) copy[j]=failed.Contacts[j].Fork();
                        failed.Units=copy;
                    }
#endif
                    views[i].Release();
                }
                Array.Clear(reports,1,reports.Length-1);
            }

            internal void Exit()
            {
                for(int i=0;i<views.Length;i++) views[i].Release();
                System.Threading.Volatile.Write(ref busy,0);
            }

            internal bool Visible(Duel game,int seat,int i,bool opening,MapSight sight)
            {
                var actor=templates[i];
                if(opening && actor.Seat!=seat || actor.Health<=0) return false;
                if(game.CanSeeThrough(seat,actor.Seat)) return true;
                if(actor.Kind==Hull.Scout && !opening) return (scouts![i] & (1<<seat))!=0;
                // Each viewer has exclusive selection scratch. Bypass both
                // the shared hint lookup and the corresponding hint write.
                return game.Detect(seat,game.units[i],
                    sight.Near(game.SensorBounds(actor.X,actor.Y,actor.Kind)),remember:false);
            }

        }

        private DuelView RidgeView(int seat,bool all=false,bool watch=false)
        {
            bool opening=layout.FreePlacement && !BothReady && !all;
            var sensors=all || opening ? null : PrepareSensors(seat);
            var sight=new MapSight(sensors,stackalloc uint[sensors?.Words ?? 0]);
            var result=PrepareView(seat,all,opening,watch,sight,null);
            FinishView(result,false,sight);
            return result;
        }

        private DuelView PrepareView(int seat,bool all,bool opening,bool watch,MapSight sight,Publication? cut)
        {
            Contact[] contacts;
            int count=units.Count;
            if(all)
            {
                if(cut!=null) contacts=cut.Full;
                else
                {
                    contacts=new Contact[units.Count];
                    for(int i=0;i<contacts.Length;++i) contacts[i]=DescribeActor(units[i],units[i].Seat);
                }
            }
            else
            {
                // Compact only the visible indices. The same low-bit walk
                // as the spatial grid keeps roster order and avoids a second
                // roster-sized buffer of references for each private seat.
                using var visible=new RidgeCapacity.Scratch<uint>(CandidateWords(units.Count));
                var active=visible.Items;
                active.Clear();
                count=0;
                for(int i=0;i<units.Count;i++)
                {
                    var u=units[i];
                    if(cut!=null ? !cut.Visible(this,seat,i,opening,sight) :
                        opening && u.Seat!=seat || !Disclosed(seat,u,sight,i)) continue;
                    active[i>>5]|=1u<<(i&31);
                    count++;
                }
                contacts=cut?.Select(seat,count) ?? (count==0 ? Array.Empty<Contact>() : new Contact[count]);
                int dst=0;
                for(int k=0;k<active.Length;k++)
                {
                    uint bits=active[k];
                    while(bits!=0)
                    {
                        int i=(k<<5)+RidgeBits.TakeBit(ref bits);
                        contacts[dst]=cut!=null ? cut.Project(this,seat,i,dst) : DescribeActor(units[i],seat);
                        dst++;
                    }
                }
            }
            ulong observed=0;
            var amounts = new int[remaining.Length];
            for (int i = 0; i < amounts.Length; i++)
            {
                amounts[i]=ReportedSeam(seat,i,opening,all,out bool seen,sight);
                if(seen) observed|=1UL<<i;
            }
            var result = new DuelView
            {
                PublicAudience=all, Map = map, Tick = Tick, Seat = seat, Winner = Winner, Plan = plans[seat],
                DeploymentConflict=deploymentConflict,
                KeepAlloy=keepAlloy[seat], KeepRare=keepRare[seat],
                Layout = layout, HomePad = homePads[seat],
                Doctrine = study[seat].Branch, Siege = study[seat].Siege, Fit=study[seat].Fit,
                NetworkReady=LinkedSites(seat),NetworkBuilt=study[seat].Linked,NetworkActive=NetworkOn(seat),
                StudyPaidAlloy=study[seat].Paid,StudyPaidRare=study[seat].PaidRare,
                AlloyFraction=alloyFraction[seat], RareFraction=rareFraction[seat],
                Delivered = study[seat].Delivered, DeliveredRare = study[seat].Rare,
                Research = study[seat].Id, ResearchSite = study[seat].Site,
                ResearchTicks = study[seat].Left, ResearchTotal = study[seat].Total,
                Own = sides[seat], Stock = stock[seat], Rare = rare[seat],
                Remaining = amounts, ObservedSeams=observed, Events = all || watch ? Array.Empty<BattleEvent>() : RidgeEvents(seat),
                HomeWorks=ReportWorks(seat,seat),
                Features=SurveyFeatures(seat,all,sight), EventSerial = shotSerial[seat], EffectsThrough = retiredEffects[seat],
                Config = Config, FutureStats=futureStats??Config, Solo = Solo, Paused = Paused, DeadPosition = deadPosition, ConfigRevision = ConfigRevision
            };
            result.Select(cut?.Open(all ? 0 : seat+1) ?? new DuelView.ContactRows(contacts,count));
            result.RedactTargets(cut!=null);
            DescribeParticipants(result,opening,all,sight);
            result.Cancelled=cancelledJobs[seat];
            CrewHistory(result);
            ShelterView(result);
            return result;
        }

        // These two consumers borrow the writer's grid budget and passage
        // history. Retire their scratch before processing the next viewer.
        private void FinishView(DuelView result,bool shared,MapSight sight)
        {
            GridView(result,result.PublicAudience,shared,sight);
            EngineeringView(result,result.PublicAudience,sight);
        }
    }
}
