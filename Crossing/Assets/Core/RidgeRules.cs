#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public enum ForestCueKind : byte { Engine, Cutting, Scan, Return }

    // A relative sector from a friendly receiver, never an enemy contact.
    // Three compass roses use eight sectors. Only an active return gets
    // the intervening half-winds. Each sector has one shared indication.
    public readonly struct ForestCue
    {
        public readonly int Observer;
        public readonly ForestCueKind Kind;
        public readonly int Heading;
        public bool Focused => Kind==ForestCueKind.Return;
        public string Bearing => compass[Heading];
        private static readonly string[] compass =
            { "N","NNE","NE","ENE","E","ESE","SE","SSE","S","SSW","SW","WSW","W","WNW","NW","NNW" };

        private const int Coarse=8, Fine=Coarse*2, Focus=(int)ForestCueKind.Return*Coarse;
        internal const int Sectors=Focus+Fine;
        internal int Code => Focused ? Focus+Heading : (int)Kind*Coarse+Heading/2;
        internal ForestCue(int observer,int code)
        {
            if(observer<=0 || (uint)code>=Sectors) throw new ArgumentOutOfRangeException();
            Observer=observer;
            Kind=code>=Focus ? ForestCueKind.Return : (ForestCueKind)(code/Coarse);
            Heading=code>=Focus ? code-Focus : (code%Coarse)*2;
        }

        internal static int Sector(ForestCueKind kind,int dx,int dy)
        {
            int count=kind==ForestCueKind.Return ? Fine : Coarse;
            int angle=RidgeConvoy.Bearing(dx,dy);
            return (int)kind*Coarse+((angle*count+RidgeHeading.HalfTurn)/RidgeHeading.Turn)%count;
        }
    }

    public sealed partial class DuelView
    {
        public ReportRows<ForestCue> ForestCues { get; private set; }=Array.Empty<ForestCue>();

        internal void SetForestCues(ReportRows<ForestCue> cues)
        {
            RequireWriter();
            cues.Close(true);
            ForestCues=cues;
        }
    }

    // Baseline prices and build times shared with RidgeConfig. The simulation
    // uses its own match configuration for each new purchase and work cycle.
    public static class RidgeEconomy
    {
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

        public static bool Trainer(Hull kind) => RidgeDesigns.Roles.Has(kind, RidgeDesigns.Role.Trainer);

        public static bool CanTrain(Hull producer, Hull kind) => RidgeDesigns.Roles.CanTrain(producer, kind);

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
            var pending=PendingId(Participants.Seat(seat),out int stream);
            var u = new Unit(pending.Value,seat,kind,point.X,point.Y,sides[seat],units.Staging) { Stats=stats, Heading=heading };
            RidgeApplyStats(u);
            ref readonly var facing=ref RidgeHeading.At(heading);
            u.FaceX=(int)Math.Round(1000*facing.Cos);
            u.FaceY=(int)Math.Round(1000*facing.Sin);
            if(kind==Hull.Dock)
            {
                if(!layout.Coast.TryDock(point.X,point.Y,out var shore,heading:heading))
                    throw new InvalidOperationException("A dock needs a surveyed shore.");
                FaceOffshore(u,shore);
            }
            if(kind==Hull.Heavy) u.Rounds=Config.Magazine;
            if(RidgeStats.Mobile(kind)) u.SalvageBasis=Config.Price(kind);
            units.Add(u);
            CommitId(stream,pending);
            return u;
        }

        // Extraction, public availability and visibility are independent.
        private readonly int[] mined;

        // The public setting budgets a class of deposits. Any uncertainty
        // stays below one standard trip, so tuning live load, speed, tools
        // or recovery cannot create ore. Protect the first full base trip.
        internal static (int Min,int Max) DepositRange(RidgeMap map,RidgeConfig rules,int node,int seats)
        {
            if(!map.Active(rules,node)) return (0,0);
            int budget=map.Deposit(rules,node,seats);
            int trip=map.WetNode(node) ? RidgeConfig.Standard.SkimmerLoad :
                RidgeConfig.Standard.Load(RidgeLayout.IsRare(map.DepositClass(node).Type));
            int spread=Math.Max(0,Math.Min(trip-1,Math.Min(budget-trip,RidgeConfig.MaxDeposit-budget)));
            return (budget-spread,budget+spread);
        }

        // Circulate only the last partial load within equivalent fields.
        // Each private edge adds exactly what the next field gives up.
        // Authored amounts (code zero) and isolated budgets remain exact.
        internal static int InitialDeposit(RidgeMap map,RidgeConfig rules,int node,int seats)
        {
            if(!map.HasPrivateDeposits) throw new InvalidOperationException("Only the host may compute actual deposit yields.");
            var (low,high)=DepositRange(map,rules,node,seats);
            if(low==high) return low;
            int budget=low+(high-low)/2;
            int code=map.DepositYield(node);
            if(code==0) return budget;
            var basis=map.DepositClass(node);
            bool wet=map.WetNode(node),coast=map.CoastNode(node);
            int Share(int draw)=>(int)((long)(draw-1)*(high-budget+1)/ushort.MaxValue);
            for(int n=1;n<map.SiteTotal;n++)
            {
                int other=(node+n)%map.SiteTotal;
                var peer=map.DepositClass(other);
                if((basis.Type==0)!=(peer.Type==0) || basis.Bank!=peer.Bank ||
                    RidgeLayout.IsRare(basis.Type)!=RidgeLayout.IsRare(peer.Type) ||
                    wet!=map.WetNode(other) || coast!=map.CoastNode(other) ||
                    !map.Active(rules,other) || map.Deposit(rules,other,seats)!=budget) continue;
                int next=map.DepositYield(other);
                if(next!=0) return budget+Share(code)-Share(next);
            }
            return budget;
        }
        private void RefreshSeams()
        {
            physicalSpans=CurrentPassages.WithActiveDeposits(Config);
            for(int i=0;i<remaining.Length;i++)
            {
                // A founder reserves a possible settlement during placement.
                // Placement never creates, deactivates or owns a field.
                remaining[i]=Math.Max(0,InitialDeposit(layout,Config,i,SeatCount)-mined[i]);
            }
        }

        private void RidgeSetup()
        {
            RefreshSeams();
            StartWorks();
            for (int seat = 0; seat < SeatCount; seat++)
            {
                var home=Deployment!=null ? Deployment.Home(seat) :
                    RidgeHomestead.Opening(layout,seat,homePads[seat],Config);
                if(!home.Allowed) throw new InvalidOperationException(home.Reason);
                SetupHomestead(seat,home);
            }
            RefreshBuildings();
        }

        private bool RidgeOrder(int seat, Directive order, ref OrderDecision decision)
        {
            if (order.Action == Maneuver.Concede)
            {
                Withdraw(seat);
                return true;
            }
            if (order.Action == Maneuver.Commit)
            {
                if (plans[seat] != 0) return false;
                plans[seat] = 1;
                if(AllActiveSeatsReady)
                {
                    // Resolve simultaneous private choices as a pair. Neither
                    // a speculative command nor command order can claim land.
                    deploymentConflict=DeploymentConflict();
                    if(deploymentConflict)
                    {
                        Array.Clear(plans,0,plans.Length);
                        return true;
                    }
                    ObserveBuildings();
                    ObserveSeams();
                }
                return true;
            }
            if(order.Action==Maneuver.FoundHome)
            {
                if(order.Unit>0)
                    return order.Flags==OrderFlags.Exact && ChooseCrew(seat,order.Unit,order.X,order.Y);
                if(!RidgeStanding.Valid(order.Action,order.Unit,order.X,order.Y) ||
                   !ChooseHome(seat,order.X,order.Y,order.Heading)) return false;
                RefreshBuildings();
                return true;
            }
            if (!AllActiveSeatsReady) return false;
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
            Unit? u = OrderActor(order.Unit,ref decision);
            if(u==null)
                return RampOrder(seat,order) || decision.Refuse(RidgeReason.Unavailable);
            if (u.Seat != seat || u.Health <= 0 || u.BuildTicks > 0)
                return decision.Refuse(RidgeReason.Unavailable);
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
            if(watchActivity!=null) decision.WatchTarget=u.Key;
#endif

            switch (order.Action)
            {
                case Maneuver.Face:
                case Maneuver.Signal:
                case Maneuver.ClearSite:
                    if(order.Action==Maneuver.ClearSite && (order.Flags&OrderFlags.Exact)!=0) return LaneOrder(u,order);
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
                    decision.LocalSight=true;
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
                    var knownRoads=RuleMap(seat);
                    if (u.Kind==Hull.Dock ? !RidgeFleet.Navigable(knownRoads,order.X,order.Y,seat)
                                         : knownRoads.Blocked(order.X,order.Y)) return false;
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
                        !MarchRoute(u,order,ref decision)) return false;
                    RedirectSight(u,ref decision);
                    ReleaseTask(u);
                    LandmarkMarch(u);
                    u.State = Work.Move;
                    return true;
                case Maneuver.Stop:
                    if (order.X != 0 || order.Y != 0) return false;
                    RedirectSight(u,ref decision);
                    u.AttackId = -1;
                    if((order.Flags & OrderFlags.Reset)!=0) u.Fire=FirePolicy.Free;
                    if(u.Kind==Hull.Ferry) CancelRamp(u);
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

        private int SettleCasualties()
        {
            // With a casualty, destruction callbacks can affect later jobs.
            // Keep both the original observation order and final compaction.
            if(dueWork.TryPrepareIntact(this,out int survivors)) return survivors;
            dueWork.Begin(this);
            foreach (var u in units)
            {
                if (u.Health <= 0)
                {
                    DestroyOrders(u);
                    if(u.Kind==Hull.Depot) ForfeitStudy(u);
                    CrewLost(u);
                    if (u.Kind == Hull.Worker) ReleaseTask(u);
                    else if (u.Kind==Hull.Clinic) CivicRelease(u);
                    continue;
                }
                dueWork.Include(this,u);
                // A dock supplies the field force but cannot keep a defeated force alive.
                if (u.BuildTicks == 0 && RidgeDesigns.Qualifies(u.Kind)) survivors |= 1 << u.Seat;
            }
            int casualties=units.RetireDead();
            dueWork.Seal(this);
            if(casualties!=0) RefreshBuildings();
            return survivors;
        }

        private void RidgeStep(int nextTick)
        {
            EnterPhase(RidgePhase.Clock);
            movingEngines.Clear();
            Tick=nextTick;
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
            bool inFlight=flights is { count: >0 };
            if(inFlight) BeginFlightContacts();
            RidgeTravel();
            if(inFlight) EndFlightContacts();
            EnterPhase(RidgePhase.Combat);
            RidgeCombat();
            EnterPhase(RidgePhase.Features);
            ResolveFeatures();
            EnterPhase(RidgePhase.Engineering);
            EngineeringStep();

            // Both sides' damage resolves before either result. Dead carriers
            // cannot unload and destroyed factories cannot complete orders.
            EnterPhase(RidgePhase.Casualties);
            int survivors=SettleCasualties();
            EnterPhase(RidgePhase.Shelter);
            ShelterStep();
            EnterPhase(RidgePhase.Escort);
            EscortStep();
            if(Contested(survivors & ActiveMask)) { EnterPhase(RidgePhase.Works); WorksStep(); }
            EnterPhase(RidgePhase.Observation);
            if(layout.FreePlacement && CampusReport.Enabled(Participants.Paired,Config)) RefreshBuildings();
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
            ObserveSeams();
            EnterPhase(RidgePhase.Standing);
            StandingStep();
            EnterPhase(RidgePhase.Intents);
            AdvanceIntents();
            EnterPhase(RidgePhase.End);
            if (RidgeDeadPosition())
            {
                deadPosition = true;
                Winner = RidgeOutcome.Draw;
            }
        }

        // Reassignment preserves physical cargo. Until the worker reaches
        // a build site its fee is held, then consumed by exactly one foundation.
        // Automatic rally and muster moves have no retained player policy.
        private static bool HasMarchIntent(Unit u) =>
            u.State==Work.Move && u.EscortId==0 && (u.Flags!=OrderFlags.None || u.Orders?.Count>0);

        private void HoldRoute(Unit u)
        {
            if(HasMarchIntent(u) &&
                (u.Detail.Mode==FieldOp.None || u.Kind==Hull.Procession && u.Detail.Mode==FieldOp.Service))
            {
                HoldWaypoint(u,u.TargetX,u.TargetY);
                return;
            }
            if((u.Kind==Hull.Worker && u.State is Work.Build or Work.Commission) ||
               u.State==Work.Engineer)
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
            if(u.State==Work.Fell && u.AimSite<0) laneJobs.Remove(u.Id);
            CivicRelease(u);
            CancelFarAction(u);
            LeaveHarvest(u);
            if(u.Detail.Deployed) u.ScanChanged();
            if (u.Kind is Hull.Patrol or Hull.Heavy or Hull.Scout) u.Detail=default;
            LeaveEngineering(u);
            // A completed march commonly hands an already idle worker to
            // its next leg. Check the live values here, after route observers
            // and specialist releases. An idle state alone says nothing
            // about outstanding claims, refunds or the external works owner.
            if(
#if CROSSING_CHECKS
                !dueWork.Scan &&
#endif
                u.Kind==Hull.Worker && u.State==Work.Idle &&
                !u.RouteHeld && !u.Returning && !u.Capturing && !u.AimWorks && !u.Emitting &&
                !u.DropOnly && u.PlannedKind==default && u.SiteTerms==null && u.RepairTerms==null &&
                u.Escrow==0 && u.RareEscrow==0 && u.PlannedHeading==0 && u.PlannedX==0 &&
                u.PlannedY==0 && u.DeliveryX==0 && u.DeliveryY==0 && u.WreckId==0 &&
                u.ResupplyId==0 && u.ConstructionTicks==0 && u.Pad==-1 && u.Foundation==-1 &&
                u.AimSite==-1 && u.RepairId==-1 && u.NodeId==-1 && u.Slot==-1 &&
                u.Receiver==-1 && u.AttackId==-1 && u.WorkTicks==0 && u.GatherLoad==0 && u.ServiceAt==0)
            {
#if CROSSING_CHECKS
                ++cleanWorkerReleases;
#endif
                LeaveWorks(u);
                return;
            }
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

        // Stands and destination claims need the same clearance as the
        // physical travel pass. The centre minimum alone omits the sweep
        // and can leave an accepted deployment obstructed at tick zero.
        internal static bool TargetOverlap(Hull mover,int x,int y,Hull other,int tx,int ty,
            RidgeScaleSnapshot scale)
        {
            if(!RidgeStats.Mobile(other) || RidgeStats.Marine(other)!=RidgeStats.Marine(mover)) return false;
            long gap=scale.Gap(mover,other);
            return RidgeSpan(x,y,tx,ty)<gap*gap;
        }

        // The planner passes only targets from its authorized report.
        private static bool AssignedTarget(RidgeMap map,Hull mover,int x,int y,Hull other,int tx,int ty) =>
            TargetOverlap(mover,x,y,other,tx,ty,map.Scale);

        private bool AssignedTarget(Unit mover,Unit other,int x,int y) =>
            AssignedTarget(layout,mover.Kind,x,y,other.Kind,other.TargetX,other.TargetY);

        private bool Assigned(Unit mover, int x, int y, Unit? except = null)
        {
            // Current destination claims include paused order replacements.
            if(PreparedLanes() is LaneReservations lanes)
            {
                bool answer=DestinationBlocker(lanes,mover,x,y,except)!=null;
#if CROSSING_SPATIAL_SHADOW
                if(answer!=AssignedScan(mover,x,y,except,default))
                    throw new InvalidOperationException($"Destination mismatch for {mover.Id} at {Tick}.");
#endif
                return answer;
            }
            return AssignedScan(mover,x,y,except,default);
        }

        private bool AssignedScan(Unit mover,int x,int y,Unit? except,ReadOnlySpan<uint> rows,bool firing=false)
        {
            var scan=new CandidateRows(rows,units.Count);
            for(int i=scan.Next();i>=0;i=scan.Next())
            {
                var u=units[i];
                if(u==mover || u==except || firing && u.Health<=0) continue;
                if(u.Seat==mover.Seat && AssignedTarget(mover,u,x,y)) return true;
                // A firing place also needs physical room. Other seats
                // contribute only visible positions, never future orders.
                if(firing && TargetOverlap(mover.Kind,x,y,u.Kind,u.MapX,u.MapY,Scale) &&
                    RidgeVisible(mover.Seat,u)) return true;
            }
            return false;
        }

        private void RidgeDispatch(Unit producer, Unit child)
        {
            if (child.Kind==Hull.Procession || child.Kind==Hull.Mover && !producer.HasRally) return;
            if (DispatchIntent(producer,child)) return;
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
            // A manual rally takes precedence. Otherwise keep the exits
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
                    int x = producer.RallyX + dx * 1800;
                    int y = producer.RallyY + dy * 1800;
                    if (layout.FreePlacement && !RidgeConvoy.Fits(TravelFor(child.Seat),child.Kind,x,y) ||
                        Assigned(child, x, y) || !TravelFor(producer.Seat).Clear(producer.RallyX, producer.RallyY, x, y) ||
                        !RidgeRoute(child, x, y)) continue;
                    child.State = Work.Move;
                    return;
                }
            }
            var site=SiteOf(producer);
            var known=layout.FreePlacement ? TravelFor(child.Seat) : layout;
            // Only automatic parking yields to the seat's paid plans.
            // Keep rallies, door clearance, travel and physical seating independent.
            List<RidgeSite>? projects=null;
            if(layout.FreePlacement)
            {
                int cursor=0;
                while(units.Hot.NextBuilding(ref cursor) is Unit crew)
                    if(crew.Seat==child.Seat && crew.Health>0 && crew.Kind==Hull.Worker &&
                        crew.State==Work.Build && crew.Foundation<0)
                        (projects??=new()).Add(RidgeSiting.Site(layout,0,crew.Seat,crew.PlannedKind,
                            crew.PlannedX,crew.PlannedY,crew.PlannedHeading));
            }
            double nearest = double.PositiveInfinity;
            (int X, int Y) best = default;
            for (int i = 0; i < RidgeLayout.BerthCount; i++)
            {
                var point = site.Muster(i);
                if(layout.FreePlacement && !RidgeConvoy.Fits(known,child.Kind,point.X,point.Y)) continue;
                double d = Distance2(child, point.X, point.Y);
                if (d >= nearest || RidgeSiting.Claimed(projects,child.Kind,point.X,point.Y) ||
                    Assigned(child,point.X,point.Y)) continue;
                best = point;
                nearest = d;
            }
            if (nearest < double.PositiveInfinity && RidgeRoute(child, best.X, best.Y))
            {
                child.State = Work.Move;
                return;
            }
            if (layout.FreePlacement && !producer.HasRally && producer.RallyNode<0 &&
                producer.Kind is Hull.Base or Hull.Depot && LocalMuster(site,known,child,projects))
                child.State=Work.Move;
        }

        // The regular ranks can all be taken or fall on broken ground.
        // After a real door release, fill the outer shoulders first. Leave
        // the service apron clear and never order a detour around an inlet.
        private bool LocalMuster(RidgeSite site,RidgeMap known,Unit child,List<RidgeSite>? projects)
        {
            int pitch=Math.Max(RidgeSite.StandPitch,Scale.Gap(child.Kind,child.Kind));
            int apron=Math.Max(site.ServiceOffset+Scale.Gap(child.Kind,Hull.Worker),
                Scale.Service(child.Kind)+pitch);
            bool Send(int x,int y)
            {
                var p=site.ToWorld(x,y);
                // Only friendly destinations affect the choice. Bodies are
                // handled by the ordinary traffic sweep when the child moves.
                return !site.Blocks(p.X,p.Y,apron) && !RidgeSiting.Claimed(projects,child.Kind,p.X,p.Y) &&
                    !Assigned(child,p.X,p.Y) &&
                    RidgeConvoy.Clear(known,child.Kind,child.X,child.Y,p.X,p.Y) &&
                    RidgeRoute(child,p.X,p.Y);
            }
            // Same bounded ring walk as the founding crew, in the local
            // frame of the deployed building. No new orders for earlier units.
            for(int ring=RidgeHomestead.Radius/pitch;ring>0;ring--)
            for(int k=-ring;k<ring;k++)
            {
                int a=pitch*ring,b=pitch*k;
                if(Send(a,b) || Send(-b,a) || Send(-a,-b) || Send(b,-a)) return true;
            }
            return false;
        }

        private bool RidgeBuild(Unit worker, int pad, int role)
        {
            if (!RidgeLayout.Allowed(homePads[worker.Seat],pad)) return false;
            Hull kind = StructureKind(pad);
            if (role != (int)kind) return false;
            if (worker.Pad == pad) return true;

            Unit? foundation = null;
            foreach (var u in units)
            {
                if (u.Pad != pad) continue;
                if (u.Seat!=worker.Seat || u.Kind == Hull.Worker || u.BuildTicks == 0) return false;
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
                    if(InspectDockApron(worker)) return;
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
            if (!SupplyKnown(worker.Seat,node,worker)) return false;
            if (worker.NodeId == node) return true;
            // A legal load can outlive its survey. Returning it never
            // entitles this worker to a new lane or another pickup.
            bool deliveryOnly=layout.FreePlacement && worker.Cargo>0 && !SupplyKnown(worker.Seat,node);
            int slot=deliveryOnly ? -1 : RidgeLane(worker,node);
            if(worker.Cargo==0 && slot>=0)
            {
                // A geometrically valid face can still have no legal
                // approach. Try the rest of the row without changing its
                // task or reservations until a route actually succeeds.
                Span<bool> tried=stackalloc bool[RidgeLayout.SlotCount];
                tried.Clear();
                while(slot>=0)
                {
                    var pickup=layout.PickupAt(node,slot);
                    if(NorthRoute(worker,pickup.X,pickup.Y)) break;
                    if(!layout.FreePlacement) return false;
                    tried[slot]=true;
                    slot=RidgeLane(worker,node,tried);
                }
            }
            if(slot<0 && layout.FreePlacement && worker.Cargo>0)
            {
                ReleaseTask(worker);
                worker.DropOnly=true;
                worker.NodeId=node;
                RidgeReturn(worker);
                return true;
            }
            if (slot < 0) return false;
            ReleaseTask(worker);
            worker.NodeId = node;
            worker.Slot = slot;
            worker.State = Work.Gather;
            if (worker.Cargo > 0) RidgeReturn(worker);
            return true;
        }

        private static bool PickupsOverlap((int X, int Y) a, (int X, int Y) b, RidgeScaleSnapshot scale) =>
            TargetOverlap(Hull.Worker, a.X, a.Y, Hull.Worker, b.X, b.Y, scale);

        // A positive hint is never an answer. Revalidate ownership, current
        // destination and retained pickup even if the slot was just reused.
        partial void PickupScan(bool reused);

        private const uint AllPickupLanes=(1u<<RidgeLayout.SlotCount)-1;
        private readonly struct PickupYard
        {
            internal readonly int Seat,X,Y;
            internal readonly long Distance;
            internal PickupYard(int seat,int x,int y,long distance) =>
                (Seat,X,Y,Distance)=(seat,x,y,distance);
        }

        internal readonly struct PickupFrontage
        {
            internal readonly uint Yards,Preferred;
            internal readonly int YardCount,ApproachSlot;
            internal bool Shared => YardCount>1;
            internal PickupFrontage(uint yards,int yardCount,uint preferred,int approachSlot) =>
                (Yards,YardCount,Preferred,ApproachSlot)=(yards,yardCount,preferred,approachSlot);
        }

        // Both callers supply only authorized contacts. The physical
        // radius begins at the pickup row and ends at the completed
        // founding yard's facing service door, never at its centre.
        private static bool TryPickupYard(in RidgeSite site,int expectedSeat,bool paired,int health,int buildTicks,
            (int X,int Y) middle,out PickupYard yard)
        {
            yard=default;
            if(site.Seat!=expectedSeat || site.Id!=RidgeHomestead.InitialHQ(expectedSeat,paired) ||
                site.Kind!=Hull.Base || health<=0 || buildTicks!=0) return false;
            bool north=site.ToLocal(middle.X,middle.Y).Y<0;
            var door=site.Delivery(ReceivingLane(site,middle,north,RidgeLayout.SlotCount/2),north);
            if(RidgeSpan(middle.X,middle.Y,door.X,door.Y)>
                (long)RidgeHomestead.Radius*RidgeHomestead.Radius) return false;
            yard=new PickupYard(expectedSeat,site.X,site.Y,RidgeSpan(middle.X,middle.Y,site.X,site.Y));
            return true;
        }

        private static PickupFrontage OrderPickupFrontage(RidgeMap map,int node,int seat,Span<PickupYard> yards)
        {
            uint members=0;
            for(int i=0;i<yards.Length;i++)
            {
                var entry=yards[i];
                members|=1u<<entry.Seat;
                int at=i;
                while(at>0 && (entry.X<yards[at-1].X || entry.X==yards[at-1].X && entry.Y<yards[at-1].Y))
                {
                    yards[at]=yards[at-1];
                    at--;
                }
                yards[at]=entry;
            }
            int count=yards.Length;
            if(count<2 || (members&(1u<<seat))==0) return new(0,0,AllPickupLanes,RidgeLayout.SlotCount/2);
            bool reversed=map.PickupAt(node,0).X>map.PickupAt(node,RidgeLayout.SlotCount-1).X;

            int remainder=RidgeLayout.SlotCount%count,first=0;
            for(int i=0;i<count;i++)
            {
                int nearer=0;
                for(int j=0;j<count;j++)
                    if(yards[j].Distance<yards[i].Distance || yards[j].Distance==yards[i].Distance && j<i)
                        nearer++;
                int width=RidgeLayout.SlotCount/count+(nearer<remainder ? 1 : 0);
                if(yards[i].Seat==seat)
                {
                    int approach=(RidgeLayout.SlotCount-1)*i/(count-1);
                    if(count<=RidgeLayout.SlotCount) approach=Math.Clamp(approach,first,first+width-1);
                    if(reversed) { first=RidgeLayout.SlotCount-first-width; approach=RidgeLayout.SlotCount-1-approach; }
                    uint preferred=count<=RidgeLayout.SlotCount ? ((1u<<width)-1)<<first : AllPickupLanes;
                    return new(members,count,preferred,approach);
                }
                first+=width;
            }
            return new(0,0,AllPickupLanes,RidgeLayout.SlotCount/2);
        }

        internal static PickupFrontage SharedPickupFrontage(DuelView view,int node)
        {
            view.RequireControllerView();
            uint allies=(uint)(view.FriendlyMask&view.ActiveMask&~(1<<view.Seat));
            if(!view.Layout.FreePlacement || view.Paired || view.HomePad<0 || allies==0 ||
                !view.KnownSeam(node) || RidgeLayout.HomeNode(view.HomePad)!=node)
                return new(0,0,AllPickupLanes,RidgeLayout.SlotCount/2);
            var middle=view.Layout.PickupAt(node,RidgeLayout.SlotCount/2);
            Span<PickupYard> yards=stackalloc PickupYard[RidgeCapacity.Participants];
            int count=0;
            for(uint seats=allies|(1u<<view.Seat);seats!=0;)
            {
                int other=RidgeBits.TakeBit(ref seats);
                if(view.ReportedContact(RidgeHomestead.InitialHQ(other,view.Paired)) is Contact building &&
                    TryPickupYard(new RidgeSite(building),other,view.Paired,building.Health,building.BuildTicks,middle,out var yard))
                    yards[count++]=yard;
            }
            return OrderPickupFrontage(view.Layout,node,view.Seat,yards.Slice(0,count));
        }

        // A reservation consumes the same frontage as the reported plan,
        // with live sight in place of the seat report's contact projection.
        private uint SharedPickupLanes(Unit worker,int node)
        {
            int seat=worker.Seat;
            uint allies=(uint)(Participants.FriendlyMask(seat)&ActiveMask&~(1<<seat));
            if(!layout.FreePlacement || allies==0 || !AllActiveSeatsReady ||
                RidgeLayout.HomeNode(homePads[seat])!=node) return AllPickupLanes;
            var middle=layout.PickupAt(node,RidgeLayout.SlotCount/2);
            Span<PickupYard> yards=stackalloc PickupYard[RidgeCapacity.Participants];
            int count=0;
            for(uint seats=allies|(1u<<seat);seats!=0;)
            {
                int other=RidgeBits.TakeBit(ref seats);
                if(Find(RidgeHomestead.InitialHQ(other,Participants.Paired)) is Unit building &&
                    (other==seat || RidgeVisible(seat,building)) &&
                    TryPickupYard(SiteOf(building),other,Participants.Paired,building.Health,building.BuildTicks,middle,out var yard))
                    yards[count++]=yard;
            }
            return OrderPickupFrontage(layout,node,seat,yards.Slice(0,count)).Preferred;
        }

        // A worker keeps its physical pickup while returning cargo.
        // Two different deposits can share an approach but never a slot ID.
        private bool BlocksPickupSlot(Unit worker,Unit other,int node,int slot,(int X,int Y) point)
        {
            if(other==worker || other.Seat!=worker.Seat) return false;
            if(AssignedTarget(worker,other,point.X,point.Y)) return true;
            if(other.NodeId<0 || other.Slot<0 || other.Kind!=Hull.Worker) return false;
            // Returning workers still own their pickup, even if their
            // current destination is a different receiving bay.
            return other.NodeId==node ? other.Slot==slot :
                PickupsOverlap(point,layout.PickupAt(other.NodeId,other.Slot),Scale);
        }

        private int RidgeLane(Unit worker, int node,ReadOnlySpan<bool> tried=default)
        {
            bool Blocks(Unit other,int slot,(int X,int Y) point) =>
                BlocksPickupSlot(worker,other,node,slot,point);

            Unit? Scan(int slot,(int X,int Y) point)
            {
                foreach(var u in units) if(Blocks(u,slot,point)) return u;
                return null;
            }

            var lanes=PreparedLanes();
            var hints=lanes!=null ? lanes.Hints(this,worker.Seat,node) : default;
            int best = -1;
            bool preferred=false;
            double score = double.PositiveInfinity;
            uint frontage=SharedPickupLanes(worker,node);
            for (int i = 0; i < RidgeLayout.SlotCount; i++)
            {
                bool inFrontage=(frontage&(1u<<i))!=0;
                if (preferred && !inFrontage || worker.NodeId == node && i == worker.Slot ||
                    !tried.IsEmpty && tried[i]) continue;
                var point = layout.PickupAt(node, i);
                if(lanes!=null && lanes.Hint(hints[i]) is Unit hint && Blocks(hint,i,point))
                {
                    PickupScan(true);
                    continue;
                }
                // The generic walker may fit where this worker cannot turn.
                // Use the same seat-local envelope as the actual order.
                if(!DestinationFits(TravelFor(worker.Seat),worker,point.X,point.Y)) continue;
                PickupScan(false);
                Unit? blocker=null;
                if(lanes!=null)
                {
                    blocker=DestinationBlocker(lanes,worker,point.X,point.Y);
                    if(blocker==null)
                    {
                        var booked=lanes.Pickups(worker.Seat);
                        for(var u=booked.Next();u!=null;u=booked.Next())
                            if(Blocks(u,i,point)) { blocker=u; break; }
                    }
#if CROSSING_SPATIAL_SHADOW
                    if((blocker==null)!=(Scan(i,point)==null))
                        throw new InvalidOperationException($"Pickup mismatch for {worker.Id} at {Tick}.");
#endif
                    hints[i]=blocker==null ? 0 : blocker.Key.Slot+1;
                }
                else blocker=Scan(i,point);
                if(blocker!=null) continue;
                double cost=Distance2(worker,point.X,point.Y);
                if (inFrontage==preferred && cost>=score || !inFrontage && PickupOccupied(worker,point,PositionCandidates()))
                    continue;
                best = i;
                preferred=inFrontage;
                score = cost;
            }
            return best;
        }

        private bool ReachPickup(Unit worker,int slot,List<(int L,int T,int R,int B)>? parked=null)
        {
            var p=layout.PickupAt(worker.NodeId,slot);
            if(parked==null)
            {
                if(worker.Duty!=Duty.Off && !SafeTrip(worker,FieldRoute(worker,p.X,p.Y)) ||
                    !NorthRoute(worker,p.X,p.Y)) return false;
            }
            else
            {
                // On replacement, plan around the known local traffic as
                // well as the ordinary terrain and optional threat rules.
                bool delegated=worker.Duty==Duty.Off && !Committed(worker) && FrontierCampus.Applies(worker.X,worker.Y,p.X,p.Y);
                var path=delegated
                    ? FrontierCampus.Plan(NorthReport(worker),worker.Speed,worker.X,worker.Y,p.X,p.Y,parked,this)
                    : RidgeConvoy.Plan(this,PassagePlan(worker,worker.X,worker.Y),worker.Kind,worker.X,worker.Y,p.X,p.Y,parked);
                if(path==null || worker.Duty!=Duty.Off && !SafeTrip(worker,path)) return false;
                worker.TargetX=p.X;
                worker.TargetY=p.Y;
                ResumeNorth(worker,path);
            }
            worker.Slot=slot;
            return true;
        }

        private bool PickupOccupied(Unit worker,(int X,int Y) point,CandidateGrid? grid)
        {
            Span<uint> rows=grid==null ? default : grid.Selection();
            if(grid!=null)
            {
                var mask=default(CandidateGrid.SweepMask);
                grid.Obstructions(rows,this,worker,(worker.X,worker.Y),point.X,point.Y,false,ref mask);
            }
            var scan=new CandidateRows(rows,units.Count,grid==null ? default : grid.OtherMedium(false));
            for(int i=scan.Next();i>=0;i=scan.Next())
            {
                var other=units[i];
                if(other==worker || other.Health<=0 || other.Speed<=0 || RidgeStats.Marine(other.Kind)) continue;
                long gap=Gap(worker,other);
                if(Distance2(other,point.X,point.Y)>=gap*gap && RidgeSpan(other.MapX,other.MapY,point.X,point.Y)>=gap*gap) continue;
                // An undisclosed body cannot rule out a pickup slot. Actual
                // travel still checks every body along its physical sweep.
                if(other.Seat==worker.Seat || RidgeVisible(worker.Seat,other)) return true;
            }
            return false;
        }

        // Construction can close a reserved pickup after the carrier has
        // left it. Retain the same deposit and owner. A stalled approach
        // also checks for present bodies and a route around known traffic.
        private bool AlternatePickup(Unit worker,bool stalled=false)
        {
            if(!layout.FreePlacement || worker.Kind!=Hull.Worker || worker.NodeId<0 ||
                worker.Slot<0 || worker.Cargo!=0) return false;
            if(!stalled) return ChoosePickup(worker,null,null);
            using var lease=new DetourScratch(this);
            var grid=PositionCandidates();
            Parked(worker,worker.X,worker.Y,grid,lease.Boxes,keepDestination:false);
            return ChoosePickup(worker,lease.Boxes,grid);
        }

        private bool ChoosePickup(Unit worker,List<(int L,int T,int R,int B)>? parked,CandidateGrid? grid)
        {
            Span<bool> tried=stackalloc bool[RidgeLayout.SlotCount];
            tried.Clear();
            while(true)
            {
                int slot=RidgeLane(worker,worker.NodeId,tried);
                if(slot<0) return false;
                if((parked==null || !PickupOccupied(worker,layout.PickupAt(worker.NodeId,slot),grid)) &&
                   ReachPickup(worker,slot,parked)) return true;
                tried[slot]=true;
            }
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
                    out int id,out var destination,out var path,out _,
                    skipTerminal ? ReceiverSearch.Retry : ReceiverSearch.Loaded);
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
            double best = double.PositiveInfinity;
            bool found=false;
            (int X, int Y) target = default;
            foreach (var depot in units.Sites)
            {
                if (depot.Seat != worker.Seat || depot.BuildTicks != 0 ||
                    (depot.Kind != Hull.Base && depot.Kind != Hull.Depot)) continue;
                // Receiver faces belong to the building. The same seam may
                // be north of one producer and south of the next.
                var p = layout.DeliveryAt(depot.Pad, worker.Slot, layout.NorthFace(depot.Pad, worker.NodeId));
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
            if(worker.Receiver>=0 && worker.Duty==Duty.Off && !Committed(worker) && FrontierCampus.Applies(worker.X,worker.Y,target.X,target.Y))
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

        // A different berth may have been necessary at loading. At the last
        // turn, take the original berth if it is now free and offers a shorter
        // direct leg to the same producer. This check runs only at the turn.
        private void PreferReleasedReceivingLane(Unit worker)
        {
            if(!layout.FreePlacement || worker.Kind!=Hull.Worker || !worker.Returning ||
                worker.State!=Work.Return || worker.RouteHeld || worker.Cargo<=0 ||
                worker.DropOnly || worker.Scrap>0 || worker.NodeId<0 || worker.Slot<0 ||
                Find(worker.Receiver) is not Unit receiver || !CanReceiveSeam(worker,receiver)) return;
            var site=SiteOf(receiver);
            var pickup=layout.PickupAt(worker.NodeId,worker.Slot);
            bool north=site.ToLocal(pickup.X,pickup.Y).Y<0;
            int lane=ReceivingLane(site,pickup,north,worker.Slot);
            var door=site.Delivery(lane,north);
            if(Distance2(worker,door.X,door.Y)>=Distance2(worker,worker.DeliveryX,worker.DeliveryY) ||
                Assigned(worker,door.X,door.Y)) return;
            var map=PassagePlan(worker,worker.X,worker.Y);
            if(!StandClear(AccessFor(map,site),map,site,RidgeSite.Faces+2*lane+(north?1:0),door.X,door.Y) ||
                !map.TurnClear(worker.Kind,worker.X,worker.Y,door.X,door.Y)) return;
            using var lease=new DetourScratch(this);
            var grid=candidates?.Ready(this,RidgePhase.Travel)==true ? candidates : null;
            Parked(worker,worker.X,worker.Y,grid,lease.Boxes,keepDestination:false);
            foreach(var box in lease.Boxes)
                if(TrafficHit(worker.X,worker.Y,door.X,door.Y,box)) return;
            var path=new Stack<(int X,int Y)>(1);
            path.Push(door);
            if(worker.Duty!=Duty.Off ? !SafeTrip(worker,path) :
                !Committed(worker) && FrontierCampus.Applies(worker.X,worker.Y,door.X,door.Y) &&
                !HarvestSafe(worker.Seat,map,worker.Speed,worker.MapX,worker.MapY,path)) return;
            worker.TargetX=worker.DeliveryX=door.X;
            worker.TargetY=worker.DeliveryY=door.Y;
            worker.SetPath(path);
        }

        private void RidgeWork(Unit worker)
        {
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
            if(watchActivity!=null && DueWork.Working(worker))
                watchActivity.Mark(worker.Key,Participation.Economy);
#endif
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
                else if(worker.RouteHeld) RetryBuilding(worker);
                else if(worker.Stalled>=Rate && worker.Path?.Count>0 &&
                        BuilderBlocked(worker))
                {
                    RidgeStop(worker);
                    HoldRoute(worker);
                    RetryBuilding(worker);
                }
                else if (!(worker.Path?.Count > 0))
                {
                    if(layout.FreePlacement)
                    {
                        if(Distance2(worker,worker.TargetX,worker.TargetY)>1) { HoldRoute(worker); return; }
                        if(ContinueInspection(worker)) return;
                        if(!CurrentPassages.Visible(worker.TargetX,worker.TargetY,worker.PlannedX,worker.PlannedY))
                        { HoldRoute(worker); return; }
                    }
                    RidgeConstruct(worker);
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
                if(layout.FreePlacement)
                {
                    AlternatePickup(worker,stalled:true);
                    return;
                }
                int alternate = RidgeLane(worker, worker.NodeId);
                if (alternate < 0) return;
                if (worker.Returning)
                {
                    worker.Slot = alternate;
                    RidgeReturn(worker);
                }
                else ReachPickup(worker,alternate);
                return;
            }
            if (worker.Returning)
            {
                // Recheck the receiver and actual receiving face after the
                // volley. A stopped or reassigned worker cannot pay remotely.
                Unit? receiver = Find(worker.Receiver);
                if (receiver==null || !CanReceiveSeam(worker,receiver)) { RidgeReturn(worker); return; }
                var point = layout.FreePlacement ? (X:worker.DeliveryX,Y:worker.DeliveryY) :
                    layout.DeliveryAt(receiver.Pad,worker.Slot,layout.NorthFace(receiver.Pad,worker.NodeId));
                if(layout.FreePlacement && !CurrentPassages.Visible(point.X,point.Y,receiver.MapX,receiver.MapY))
                { RidgeReturn(worker,true); return; }
                if (Distance2(worker, point.X, point.Y) > 1) { RidgeReturn(worker); return; }
                if(worker.Scrap>0) { GridDeposit(worker); return; }
                if(ColdShop(worker.Seat)) return;
                DeliverSeam(worker);
                if(worker.DropOnly) { ReleaseTask(worker); return; }
                if (!SupplyKnown(worker.Seat,worker.NodeId,worker) ||
                    worker.Duty!=Duty.Off && RidgeLayout.IsRare(site.Type)!=(worker.Duty==Duty.Rare) ||
                    !ReachPickup(worker,worker.Slot) && !AlternatePickup(worker)) ReleaseTask(worker);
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

        private readonly struct SeamReading
        {
            internal readonly int Amount,Tick;
            internal SeamReading(int amount,int tick) { Amount=amount; Tick=tick; }
        }

        private readonly SeamReading[,] seamHistory;

        internal enum SeamKnowledge : byte { Unknown, Located, Starter, Remembered, Observed }

        // A reading belongs to a single disclosed node. Only the current
        // observer knows live stock. A discovery date alone is not a balance.
        internal readonly struct SeamObservation
        {
            private readonly SeamReading reading;
            private readonly int node;
            internal readonly SeamKnowledge Knowledge;
            internal bool Known => Knowledge!=SeamKnowledge.Unknown;
            internal bool Observed => Knowledge==SeamKnowledge.Observed;
            internal int Node => Known ? node : -1;
            internal int Amount => Known ? reading.Amount : -1;
            internal int Tick => Known ? reading.Tick : -1;

            internal SeamObservation(int node,int amount,int tick,bool observed)
            {
                if(amount<0 && tick<0) { this=default; return; }
                this.node=node;
                reading=new SeamReading(amount,tick);
                Knowledge=observed ? SeamKnowledge.Observed : amount<0 ? SeamKnowledge.Located :
                    tick<0 ? SeamKnowledge.Starter : SeamKnowledge.Remembered;
            }

            internal static SeamObservation From(DuelView report,int node)
            {
                if(!report.KnownSeam(node)) return default;
                bool observed=report.Observed(node);
                // SurveyTick deliberately hides dates without a measurement.
                int date=observed ? report.Tick : (uint)node<report.SurveyTicks.Length ? report.SurveyTicks[node] : -1;
                return new SeamObservation(node,report.Remaining[node],date,observed);
            }
        }

        // Line of sight identifies a deposit. A close observer must be able
        // to see the same point to report its balance. The selected starter
        // is already surveyed for its owner. Never promote a far contact
        // by combining a blocked near observer with a clear distant one.
        private bool InspectsSeam(int seat,int node,MapSight sight,out bool visible)
        {
            var p=layout.Site(node);
            var near=sight.Near((p.X,p.Y,0));
            visible=RidgeVisible(seat,p.X,p.Y,near);
            if(!visible || !Config.Fog || node==RidgeLayout.HomeNode(homePads[seat])) return visible;
            int reach=DuelView.SeamSurveyRange(layout,Config,node);
            var proposal=ProposalTerrain(seat);
            var scan=new ObserverScan(this,seat,near,personal:proposal!=null);
            while(scan.Next(out var eye,out _))
                if(GroundSight(eye,p.X,p.Y,reach,proposal)) return true;
            return false;
        }

        // Commit after extraction and sight changes, never from a report,
        // camera or AI request. Keep private placement proposals out.
        private void ObserveSeams()
        {
            if(!AllActiveSeatsReady) return;
            var sensors=PrepareSensors(redirect:true);
            using var queryStorage=new RidgeCapacity.Scratch<uint>(sensors?.Words ?? 0);
            var eyes=new MapSight(sensors,queryStorage.Items);
            for(int seat=0;seat<SeatCount;seat++)
            {
                if(!InPlay(seat)) continue;
                bool discovered=false;
                for(int id=0;id<remaining.Length;id++)
                {
                    if(!layout.Active(Config,id)) continue;
                    bool measured=InspectsSeam(seat,id,eyes,out bool visible);
                    if(visible && (measured || seamHistory[seat,id].Tick<0))
                    {
                        discovered|=seamHistory[seat,id].Tick<0;
                        seamHistory[seat,id]=new SeamReading(measured ? remaining[id] : -1,Tick);
                    }
                }
                if(discovered) RefreshTravelDeposits(seat);
            }
        }

        private SeamObservation ReportedReading(int seat,int node,bool opening,bool all,MapSight sight)
        {
            if(!layout.Active(Config,node) || !all && opening &&
                node!=RidgeLayout.HomeNode(homePads[seat]))
                return default;
            bool visible=all;
            if(all || InspectsSeam(seat,node,sight,out visible))
                return new SeamObservation(node,remaining[node],Tick,true);
            var last=UnseenSeam(layout,Config,node,homePads[seat],SeatCount,seamHistory[seat,node],visible,Tick);
            return new SeamObservation(node,last.Amount,last.Tick,false);
        }

        private static SeamReading UnseenSeam(RidgeMap layout,RidgeConfig rules,int node,int pad,int seats,
            SeamReading last,bool visible,int tick)
        {
            if(last.Tick>=0) return last;
            if(node==RidgeLayout.HomeNode(pad))
                return new SeamReading(InitialDeposit(layout,rules,node,seats),-1);
            return visible ? new SeamReading(-1,tick) : last;
        }

        // A dirty or dependent row is compared exactly before any viewer
        // uses it, including changes made without a clock advance.
        private Contact.Presentation PresentationRow(Unit actor,SurveyCost? cost) =>
            new Contact.Presentation
            {
                Pose=new Contact.Motion { X=actor.MapX,Y=actor.MapY,FaceX=actor.FaceX,FaceY=actor.FaceY },
                Shape=new Contact.Appearance
                {
                    Id=actor.Id,Seat=actor.Seat,Kind=actor.Kind,Heading=actor.Heading,
                    Faction=sides[actor.Seat],Health=actor.Health,Maximum=actor.Maximum,
                    BuildTicks=actor.BuildTicks,FieldStage=FieldStatus(actor,cost)
                }
            };

        private Contact CommonRow(Unit actor,Contact? previous,SurveyCost? cost=null,bool owner=false,
            Contact.PoseVersion? cut=null)
        {
            var common=PresentationRow(actor,cost);
            int pad=RidgeStats.Mobile(actor.Kind) ? -1 : actor.Pad;
            var posture=owner ? default : actor.Detail.Observed(actor.Kind);
            return Contact.Observe(Scale,common,pad,actor.FiringAt,posture,previous,owner,cut);
        }

        // No reader needs to open Orders just to verify its immutable pin.
        // Compare the full leg, including flags and both secondary coordinates.
        private static bool SameOrders(Unit.PendingOrders queue,Contact.InspectionRows<Directive> prior)
        {
            if(prior.Length!=queue.Count) return false;
            int i=0;
            foreach(var order in queue)
                if(!order.Same(prior[i++])) return false;
            return true;
        }

        private static Contact.InspectionRows<Directive> ReportOrders(Unit.PendingOrders? queue,
            Contact.InspectionRows<Directive> prior,bool publication)
        {
            if(queue==null || queue.Count==0) return default;
            if(publication && prior.TrySuffix(queue.Version,queue.Count,out var suffix)) return suffix;
            if(SameOrders(queue,prior)) return prior;
            if(publication && queue.Count==1) return new Contact.InspectionRows<Directive>(queue.Peek());
            var values=queue.ToArray();
            return publication ? new Contact.InspectionRows<Directive>(values,queue.Mark()) :
                new Contact.InspectionRows<Directive>((ReportRows<Directive>)values);
        }

        private Contact OwnerRow(Unit u,Contact common,Contact? previous,bool planning=false,SurveyCost? cost=null,
            bool publication=false,Contact? template=null)
        {
            var c=Contact.OwnerValues.Empty;
            Contact.InspectionRows<Directive> orders=default;
            var detail=new Contact.Exposure { Detail=u.Detail, Pad=u.Pad };
            if(RidgeFabrication.Product(u.Kind)!=default) ObserveAssembly(u,ref detail,u.Seat);
            c.Flags=u.Flags;
            if(!planning) orders=ReportOrders(u.Orders,previous?.OrderInputs??default,publication);
            else if((u.Kind==Hull.Skimmer || u.Kind==Hull.Worker && RidgeActions.WorkerMarch(u.State,u.RouteHeld) &&
                !RidgeActions.ReservedMarch(u.Flags)) &&
                u.Orders is { Count:>0 } queued)
            {
                // Fleet and crew planning respect pending orders. Pin only
                // the owner's head, never the live queue or its tail.
                var head=queued.Peek();
                var prior=previous?.OrderInputs??default;
                orders=prior.Length==1 && head.Same(prior[0]) ? prior :
                    new Contact.InspectionRows<Directive>(head);
            }
            c.GridMode=u.GridMode;
            c.Lab=u.Lab;
            detail.PlannedHeading=u.PlannedHeading;
            c.AimSite=u.AimSite;
            if(u.Span>=0 && (RidgeBridgePermit.Builder(u.Kind) || u.State==Work.Breach)) c.Span=u.Span;
            c.Concealed=Concealed(u); c.Jamming=u.Emitting; c.JammerId=KnownJammer(u,cost);
            c.Rounds=u.Rounds; c.AmmoPack=u.AmmoPack; c.ResupplyId=u.ResupplyId;
            c.Speed=u.Speed; c.Reach=LiveReach(u,cost); c.Damage=u.Damage; c.Period=u.Period;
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
            var jobs=TrainingView(u,ref c,previous?.JobInputs??default,publication);
            if(RidgeStats.Mobile(u.Kind))
            {
                if(publication && u.Crew==null) c.InitialCrew=true;
                else c.Crew=CrewStatus(u);
            }
            c.RallyX = u.RallyX;
            c.RallyY = u.RallyY;
            c.WorkTicks = u.WorkTicks;
            // A clipped tower radius alone cannot recover its downhill
            // weapon limit. Only its owner receives that immutable quote.
            var stats=planning && u.Kind!=Hull.Tower ? null : u.Stats;
            return common.ForOwner(detail,c,stats,orders,jobs,previous,template);
        }

        private Contact ViewAssembly(Unit actor,int seat,Contact common,MapSight sight=default)
        {
            var values=common.Visible;
            ObserveAssembly(actor,ref values,seat,sight);
            return common.Assembly(values);
        }

        private Contact DescribeActor(Unit actor,int seat)
        {
            var common=CommonRow(actor,null,owner:actor.Seat==seat);
            if(actor.Seat==seat) return OwnerRow(actor,common,null);
            return RidgeFabrication.Product(actor.Kind)==default ? common : ViewAssembly(actor,seat,common);
        }

        // The same narrow captures serve a single direct query and the
        // publisher. Only the latter retains them beyond this authority turn.
        private readonly struct WorldClock
        {
            internal readonly int Tick,Winner,Active,Revision;
            internal readonly int GuardSpeed;
            internal readonly Arena Map;
            internal readonly bool Conflict,Solo,Paused,Dead;
            internal readonly RidgeConfig Rules,Future;
            internal readonly RidgeRoster Participants;
            internal WorldClock(Duel game)
            {
                Tick=game.Tick; Winner=game.Winner; Active=game.ActiveMask; Revision=game.ConfigRevision;
                GuardSpeed=game.GuardSpeedMmPerSecond;
                Map=game.map; Conflict=game.deploymentConflict; Solo=game.Solo; Paused=game.Paused;
                Dead=game.deadPosition; Rules=game.Config; Future=game.futureStats??Rules;
                Participants=game.Participants;
            }
        }

        // The planning balance and the publication ledger share the same
        // quotes. History, effect serials and cancelled tickets belong only
        // to a viewer. Neither a plan nor a reaction needs those streams.
        private readonly struct PlanningBalance
        {
            private readonly int seat,plan,keepAlloy,keepRare;
            internal readonly RidgeSeatStock Stock;
            private readonly int branch,fit,paid,paidRare,delivered,deliveredRare,project,site,left,total;
            private readonly bool linked,ready,siege;
            internal bool Ready => ready;

            internal PlanningBalance(Duel game,int seat,SurveyCost? cost=null)
            {
                this.seat=seat;
                plan=game.plans[seat]; Stock=game.WatchStock(seat);
                keepAlloy=game.keepAlloy[seat]; keepRare=game.keepRare[seat];
                var study=game.study[seat];
                branch=study.Branch; fit=study.Fit; paid=study.Paid; paidRare=study.PaidRare;
                delivered=study.Delivered; deliveredRare=study.Rare; project=study.Id;
                site=study.Site; left=study.Left; total=study.Total;
                siege=study.Siege; linked=study.Linked;
                long before=cost?.Queries.LinkRows??0;
                ready=game.LinkedSites(seat,cost);
                if(cost!=null) cost.LedgerDepots+=cost.Queries.LinkRows-before;
            }

            internal DuelView Rules(in WorldClock clock) => new DuelView
            {
                Map=clock.Map,Tick=clock.Tick,Seat=seat,Plan=plan,KeepAlloy=keepAlloy,KeepRare=keepRare,
                GuardSpeedMmPerSecond=clock.GuardSpeed,
                Doctrine=branch,Siege=siege,Fit=fit,NetworkReady=ready,NetworkBuilt=linked,
                NetworkActive=linked && ready,StudyPaidAlloy=paid,StudyPaidRare=paidRare,
                AlloyFraction=Stock.AlloyFraction,RareFraction=Stock.RareFraction,Delivered=delivered,
                DeliveredRare=deliveredRare,Research=project,ResearchSite=site,ResearchTicks=left,
                ResearchTotal=total,Stock=this.Stock.Stock,Rare=this.Stock.Rare,Config=clock.Rules,FutureStats=clock.Future
            };
        }

        // Capture displacement once when committing travel. A queued or
        // obstructed order makes no sound. Rebuild this tick's sparse list
        // during restore, then discard it at the same clock boundary.
        private readonly List<Unit> movingEngines=new();
        private void RecordEngine(Unit u)
        {
            if(u.EngineTick==Tick) return;
            u.EngineTick=Tick;
            movingEngines.Add(u);
        }

        // Build only after PrepareKnowledge, while the live world still
        // belongs to this turn. The deferred viewer and the AI retain no
        // hidden source, range, timestamp or targetable position.
        private ReportRows<ForestCue> Listen(int seat,SurveyCost? cost=null)
        {
            if(!Config.Fog || !InPlay(seat) || !AllActiveSeatsReady || Winner>=0)
                return Array.Empty<ForestCue>();
            var audience=sightings![seat]!;
            // An independent read must not consume a pending signal rebuild.
            List<Unit> Signals(int owner)
            {
                var team=units.ForSeat(owner,cost);
                return cost==null && team.SignalWorkPending ? team.Actors : team.Emitters(cost);
            }
            bool scanning=false;
            foreach(var scout in Signals(seat))
            {
                if(cost!=null) CountQuery(ref cost.Queries.ListeningRows);
                if(scout.Emitting && ObserverEligible(scout) && Stationary(scout)) { scanning=true; break; }
            }
            var grid=PositionCandidates();
            using var queryStorage=new RidgeCapacity.Scratch<uint>(grid?.Words ?? 0);
            Span<uint> rows=queryStorage.Items;
            Span<int> heard=stackalloc int[global::Crossing.ForestCue.Sectors];
            heard.Clear();
            int used=0;
            uint rivals=(uint)HostileMask(seat), owners=rivals;
            // The two passive sources already have sparse memberships.
            // Only an active scanner can receive a stationary silent hull.
            for(int pass=scanning ? 2 : 0;pass<2 || owners!=0;pass++)
            {
                List<Unit>? sources;
                if(pass==0) sources=movingEngines;
                else if(pass==1) sources=units.FieldOrders(spans:false);
                else
                {
                    int owner=RidgeBits.TakeBit(ref owners);
                    sources=scanning ? units.ForSeat(owner,cost).Actors : Signals(owner);
                }
                if(sources==null) continue;
                if(cost!=null) CountQuery(ref cost.Queries.ListeningRows,sources.Count);
                foreach(var source in sources)
                {
                    if(source.Row<0 || (rivals&(1u<<source.Seat))==0 || !ObserverEligible(source) ||
                        !RidgeStats.Mobile(source.Kind) || RidgeStats.Marine(source.Kind) ||
                        audience.Visible(units.Hot.Rank(source.Row))) continue;
                    bool broadcast=source.Kind==Hull.Scout && source.Emitting && Stationary(source);
                    bool cut=source.State==Work.Fell && source.WorkTicks>0 && !(source.Path?.Count>0);
                    if(!scanning && (pass==0 ? cut || broadcast : pass==1 ? !cut : !broadcast)) continue;
                    int range=broadcast ? Math.Max(Config.JamRadius,Config.ScanRadius) : cut ? Config.CutHearing :
                        source.EngineTick==Tick && Tick!=0 ? Config.EngineHearing : 0;
                    if(range==0 && !scanning) continue;
                    int x=source.MapX,y=source.MapY;
                    int radius=scanning && !broadcast ? Math.Max(range,Config.ScanRadius) : range;
                    grid?.Targets(rows,x,y,radius);
                    var scan=new CandidateRows(rows,units.Count);
                    Unit? receiver=null;
                    var kind=broadcast ? ForestCueKind.Scan : cut ? ForestCueKind.Cutting : ForestCueKind.Engine;
                    for(int i=scan.Next();i>=0;i=scan.Next())
                    {
                        if(cost!=null) CountQuery(ref cost.Queries.ListeningRows);
                        var listener=units[i];
                        if(listener.Seat!=seat || !ObserverEligible(listener) ||
                            !RidgeStats.Mobile(listener.Kind) || RidgeStats.Marine(listener.Kind)) continue;
                        bool scout=listener.Kind==Hull.Scout && Stationary(listener);
                        if(broadcast && !scout) continue;
                        long distance=RidgeSpan(listener.MapX,listener.MapY,x,y);
                        if(distance==0) continue;
                        if(!broadcast && scout && listener.Emitting &&
                            distance<=(long)Config.ScanRadius*Config.ScanRadius && Jammer(listener,cost:cost)==0)
                        {
                            receiver=listener;
                            kind=ForestCueKind.Return;
                            break;
                        }
                        if(receiver==null && distance<=(long)range*range)
                        {
                            receiver=listener;
                            if(!scanning || broadcast) break;
                        }
                    }
                    if(receiver==null) continue;
                    // One observer per source prevents simultaneous
                    // triangulation. Collapse overlapping sounds before
                    // publication, independent of hidden IDs or counts.
                    int code=ForestCue.Sector(kind,x-receiver.MapX,y-receiver.MapY);
                    if(heard[code]==0) used++;
                    if(heard[code]==0 || receiver.Id<heard[code]) heard[code]=receiver.Id;
                }
            }
            if(used==0) return Array.Empty<ForestCue>();
            var cues=new ForestCue[used];
            int next=0;
            for(int i=0;i<heard.Length;i++)
                if(heard[i]!=0) cues[next++]=new ForestCue(heard[i],i);
            ReportRows<ForestCue> result=cues;
            result.Close(true);
            return result;
        }

        private readonly struct SeatLedger
        {
            private readonly PlanningBalance balance;
            internal RidgeSeatStock Stock => balance.Stock;
            internal bool Ready => balance.Ready;
            private readonly ReportRows<ForestCue> bearings;
            private readonly int evacuated,lost;
            private readonly long serial,retired;
            private readonly Job cancelled;
            private readonly CrewInfo[] honours;
            internal readonly GridForecast Grid;

            internal SeatLedger(Duel game,int seat,bool staged=false,Dictionary<int,(int,bool)>? recovery=null,SurveyCost? cost=null,bool listen=true)
            {
                bearings=listen ? game.Listen(seat,cost) : Array.Empty<ForestCue>();
                balance=new PlanningBalance(game,seat,cost);
                serial=game.shotSerial[seat]; retired=game.retiredEffects[seat];
                evacuated=game.evacuated[seat]; lost=game.lostCrew[seat];
                cancelled=game.cancelledJobs[seat]; honours=game.CrewHistory(seat);
                Grid=new GridForecast(game,seat,recovery,staged,cost);
            }

            internal DuelView Open(in WorldClock clock,bool all)
            {
                var report=balance.Rules(clock);
                if(!all) report.SetForestCues(bearings);
                report.IsAllSeatsObserver=all; report.Winner=clock.Winner;
                report.DeploymentConflict=clock.Conflict;
                report.EventSerial=serial; report.EffectsThrough=retired;
                report.Solo=clock.Solo; report.Paused=clock.Paused;
                report.DeadPosition=clock.Dead; report.ConfigRevision=clock.Revision; report.Cancelled=cancelled;
                report.Evacuated=evacuated; report.LostCrew=lost; report.HonourRoll=honours;
                return report;
            }
        }

        // Authority refreshes may run between two cuts. Keep their nested
        // work separate from the surveys themselves. A private diagnostic
        // never owns a meter and cannot add work to the next generation.
        internal struct QueryWork
        {
            internal long LinkChecks,LinkRows,LabRows,Stages,GroupRows,SignalRows,SignalPoints;
            internal long Emitters,RangeTests,KnownReads,OpeningChecks,Candidates,Probes,HintRows,HintTests;
            // Freeze sound bearings for deferred seat switches even on a full
            // cut. Count those visits independently of private sight queries.
            internal long ListeningRows;
            internal long ActorVisits => LinkRows+LabRows+GroupRows+SignalRows+SignalPoints+
                Emitters+Candidates+HintRows+ListeningRows;
            internal void Add(in QueryWork value,int sign=1)
            {
                LinkChecks+=sign*value.LinkChecks; LinkRows+=sign*value.LinkRows;
                LabRows+=sign*value.LabRows; Stages+=sign*value.Stages;
                GroupRows+=sign*value.GroupRows; SignalRows+=sign*value.SignalRows;
                SignalPoints+=sign*value.SignalPoints; Emitters+=sign*value.Emitters;
                RangeTests+=sign*value.RangeTests; KnownReads+=sign*value.KnownReads;
                OpeningChecks+=sign*value.OpeningChecks; Candidates+=sign*value.Candidates;
                ListeningRows+=sign*value.ListeningRows;
                Probes+=sign*value.Probes; HintRows+=sign*value.HintRows; HintTests+=sign*value.HintTests;
            }
        }

        [System.Diagnostics.Conditional("CROSSING_CHECKS"),System.Diagnostics.Conditional("CROSSING_DIAGNOSTICS")]
        private static void CountQuery(ref long count,long rows=1) => count+=rows;

        private SurveyCost? RefreshCost =>
#if CROSSING_SPATIAL_SHADOW
            SightReference.Active ? null :
#endif
            dependencies.Knowledge?.Publication.ActiveQueries;

        // One instance per prepared lens. The serial writer computes any
        // common depot stage before worker handoff. Linked-site readiness
        // is keyed by owner because an observer may borrow allied sight.
        internal sealed class SurveyCost
        {
            internal QueryWork Queries;
            internal int CheckedLinks,ReadyLinks;
            internal DepotState? DepotStage;
            internal long Hosts,Residents,Builders,GridSites,LedgerDepots,LoadSlots;
            internal long MapRows,SightBytes,SpecialSites,ClinicPlans,GridRequests,Rooms,GuestChecks;
            internal int Surveys;
        }

        private struct GroundSurvey
        {
            internal readonly (CampusReport Works,int Pad)[] Homes;
            private readonly SeamMask observed;
            private readonly int[] amounts,dates;
            private readonly ReportRows<RidgeFeature> features;
            private readonly ReportRows<RidgePassage> passages;
            private readonly Resident[] residents;
            private readonly Wreck[] wrecks;
            private readonly RidgeMap.Cut[] cutting;
            private RidgeMap terrain;

            internal readonly bool SameWrecks(in GroundSurvey other)
            {
                if(wrecks.Length!=other.wrecks.Length) return false;
                for(int i=0;i<wrecks.Length;i++) if(wrecks[i].Id!=other.wrecks[i].Id) return false;
                return true;
            }

            internal GroundSurvey((CampusReport,int)[] homes,int[] amounts,int[] dates,SeamMask seen,RidgeFeature[] details,
                RidgePassage[] spans,RidgeMap terrain,Resident[] residents,Wreck[] wrecks,RidgeMap.Cut[] cutting)
            {
                Homes=homes; this.amounts=amounts; this.dates=dates; observed=seen; features=details; passages=spans;
                this.terrain=terrain; this.residents=residents; this.wrecks=wrecks; this.cutting=cutting;
            }

            internal GroundSurvey(Duel game,int seat,bool all,bool opening,MapSight sight)
            {
                terrain=game.layout;
                Homes=game.KnownHomes(seat,opening,all,sight);
                amounts=new int[game.remaining.Length];
                dates=new int[amounts.Length];
                observed=default;
                for(int i=0;i<amounts.Length;i++)
                {
                    var reading=game.ReportedReading(seat,i,opening,all,sight);
                    amounts[i]=reading.Amount;
                    dates[i]=reading.Tick;
                    if(reading.Observed) observed=observed.With(i);
                }
                features=game.SurveyFeatures(seat,all,sight);
                passages=new RidgePassage[game.layout.SpanCount];
                residents=game.ShelterRows(seat,all,sight.Cost);
                wrecks=game.VisibleWrecks(seat,all,sight);
                cutting=game.VisibleWork(seat,all,sight);
                if(sight.Cost!=null)
                {
                    sight.Cost.Surveys++;
                    sight.Cost.MapRows+=Homes.Length+amounts.Length+features.Length+passages.Length+game.wrecks.Count;
                }
            }

            // Travel and current passage caches retain a single writer.
            internal void Resolve(Duel game,int seat,bool all,MapSight sight,
                IReadOnlyList<Unit> builders,DuelView? direct=null) =>
                terrain=game.EngineeringSurvey(seat,all,sight,passages,features,direct,builders);

            internal readonly void Apply(DuelView view,in WorldClock clock)
            {
                view.HomeWorks=Homes[view.Seat].Works;
                view.HomePad=Homes[view.Seat].Pad;
                view.WithRoster(clock.Participants,clock.Active);
                for(int i=0;i<Homes.Length;i++)
                {
                    view.Campuses[i]=Homes[i].Works;
                    view.HomePads[i]=Homes[i].Pad;
                }
                view.Remaining=amounts; view.SurveyTicks=dates; view.ObservedSeams=observed; view.Features=features;
                view.Layout=terrain.WithDisclosedDeposits(view.DisclosedSeams(terrain));
                view.Passages=passages; view.Residents=residents; view.Wrecks=wrecks; view.LaneWork=cutting;
            }
        }

        internal const int PublicationWidth=sizeof(ulong)*8;

        // One frozen source per requested actor within either a planning
        // cut or a publication. Only the owner may receive its private row.
        private Contact ProjectSource(Unit actor,Contact? old,bool owner,bool planning,
            SurveyCost? cost,ref long created,Contact? template=null,Contact.PoseVersion? cut=null)
        {
            var common=CommonRow(actor,old,cost,owner,cut);
            var row=owner ? OwnerRow(actor,common,old?.HasOwnerFacts==true ? old : null,
                planning,cost,publication:!planning,template:template) : common;
            // Include intermediate templates, before grid and target edits.
            if(common!=old) created++;
            if(row!=common && row!=old) created++;
            row.Close();
            return row;
        }

        // Borrow the existing live ranges only on the publication writer.
        // The stable membership and report version fence covers this read.
        // No span, actor reference or allocator escapes into a frozen page.
        private readonly ref struct PresentationInputs
        {
            private readonly ReadOnlySpan<int> rows,heading,health,maximum,faceX,faceY,firing;
            private readonly ReadOnlySpan<double> x,y;
            internal readonly int Prefix;

            internal PresentationInputs(ActorColumns hot)
            {
                rows=hot.RosterRows(out int prefix);
                Prefix=prefix;
                x=hot.X; y=hot.Y; faceX=hot.FaceX; faceY=hot.FaceY;
                heading=hot.Heading; health=hot.Health; maximum=hot.Maximum; firing=hot.FiringAt;
            }

            internal int Row(int rank) => (uint)rank<(uint)Prefix ? rank : rows[rank];

            internal Contact Project(int row,Contact prior,Contact.PoseVersion cut)
            {
                var pose=new Contact.Motion { X=Round(x[row]),Y=Round(y[row]),FaceX=faceX[row],FaceY=faceY[row] };
                return prior.WithPose(pose,heading[row],health[row],maximum[row],firing[row],cut);
            }
        }

        // A world is local to one publisher. Its immutable pages carry no
        // live Unit, Duel, archive, borrowed scratch or parent generation.
        // A consumer pins exactly the generation or authorized report it
        // holds. Releasing its last managed reference retires that lease.
        internal sealed class WorldGeneration
        {
            private const int Width=PublicationWidth;
            private readonly struct Actor
            {
                internal readonly Contact Source;
                internal Actor(Contact source) => Source=source;
                internal Actor(in Actor prior,Contact projection,ref PublicationWork work)
                {
                    Source=projection;
                    if(Source!=prior.Source) work.Sources++;
                    work.OwnerReuses++;
                }
                internal Actor(Duel game,Unit actor,in Actor prior,bool owner,bool presentationOnly,SurveyCost? cost,
                    Contact.PoseVersion cut,ref Contact?[]? templates,ref PublicationWork work)
                {
                    // Match or rematch the attachment before considering any
                    // owner data, including the pending inspection inputs.
                    var old=prior.Source;
                    if(presentationOnly && old!=null)
                    {
#if CROSSING_CHECKS
                        // Preserve DescribeShelter's assertion on this path too.
                        if(actor.Kind==Hull.Procession)
                            RidgeShelter.CheckBoardingReport(actor.Kind,actor.State,actor.Path?.Count>0);
#endif
                        this=new Actor(prior,old.WithPresentation(game.PresentationRow(actor,cost),actor.FiringAt,cut),ref work);
                        return;
                    }
                    var template=owner ? templates?[actor.Seat] : null;
                    Source=game.ProjectSource(actor,old,owner,false,cost,ref work.Sources,template,cut);
                    if(!owner) return;
                    work.OwnerRows++;
                    if(Source.UsesInitialCrew) work.DeferredCrews++;
                    // A new order pin or pose can reuse all owner values
                    // directly. Neither needs an entry in the seat table.
                    if(old!=null && Source.SharesOwnerValues(old)) return;
                    if(template!=null && Source.SharesOwnerValues(template)) work.SharedOwners++;
                    else work.OwnerAllocations++;
                    if(Source.UsesInitialCrew)
                        (templates??=new Contact?[game.SeatCount])[actor.Seat]=Source;
                }
            }

            // Append assigns a strictly increasing attachment. Removal
            // compacts ranks without reordering survivors. Match against
            // that order, not the physical slot, report rank or external
            // ID. Unrequested network rows have attachment zero. Lookup
            // can only supply a comparison basis, never authorize a row.
            private Actor Survivor(ulong attachment,int rank,ref int cursor,ref long probes)
            {
                cursor=Math.Max(cursor,rank);
                while(cursor<count)
                {
                    probes++;
                    int p=cursor/Width,k=cursor%Width;
                    ulong candidate=attachments[p][k];
                    if(candidate>attachment) break;
                    cursor++;
                    if(candidate==attachment) return new Actor(pages[p][k]);
                }
                return default;
            }

            // Count physical rows visited, authorized payload reads, and
            // actual page payload copies. The last measure excludes object
            // headers, queue snapshots, temporary indices and allocations.
            internal struct PublicationWork
            {
                internal QueryWork Refresh,Projection;
                internal long WorldVisits,KnowledgeVisits,DisclosureVisits,SelectionVisits,VisibilityTests,AssemblyChecks;
                internal long Normalizations,OwnerRows,AggregateVisits,ReviewPages;
#if CROSSING_CHECKS
                internal long WordRows,MappedRows,SurveyedWords,InvertedRows,ColumnRows,ScoutColumns;
                internal long ActorWrites,AttachmentWrites,KnownRows,ReusedBodies,ShiftedOwners;
#endif
                // OwnerRows counts captures. OwnerReuses bypasses capture
                // entirely when only presentation or bookkeeping changed.
                // SharedOwners and OwnerAllocations count the sealed
                // values only, independent of any inspection pins.
                internal long DeferredCrews,SharedOwners,OwnerAllocations,OwnerReuses;
                // Actual source replacements and newly stamped foreign
                // contacts. Grid/target edits are separate from these counts.
                internal long Sources,ForeignRows,RankProbes,Rematched,PriorLookups;
                internal long OriginRefreshes,BucketInsertions;
                internal long GridSites,LedgerDepots,LoadSlots,MapRows,BuilderRows,HostRows,ResidentRows;
                internal long SightScratchBytes,DeltaScratchBytes,SpecialSites,ClinicPlans,GridRequests,Rooms,GuestChecks;
                internal int Ledgers,Lenses,Surveys;
                internal long ActorPages,AttachmentPages,KnowledgePages,SelectionPages,PageBytes,ScratchBytes;
                internal int ReusedActors,ReusedSelections;
                internal long CuePages,CueBytes,SwitchRows,SwitchTests,SwitchBytes;
                internal int Deferred;
                internal bool WorldDense;
                internal int Reports,Dense;
                // The first four terms count actor page work. Grid sites,
                // housed actors and candidate observer rows are additional
                // traversals, not new actors or extra normalizations.
                internal long ActorVisits => WorldVisits+KnowledgeVisits+DisclosureVisits+SelectionVisits+RankProbes+PriorLookups+
                    Refresh.ActorVisits+Projection.ActorVisits+GridSites+SpecialSites+BuilderRows+HostRows+ResidentRows+SwitchRows;
                // LedgerDepots is included in Projection.LinkRows. Observer
                // candidates and probes are the projection subset, not sums
                // over the separate authority refresh.
                internal long ObserverCandidates => Projection.Candidates;
                internal long ObserverProbes => Projection.Probes;
                internal long Pages => ActorPages+AttachmentPages+KnowledgePages+SelectionPages+ReviewPages;
            }

            private readonly object accounting=new object();
            private PublicationWork work;
            internal PublicationWork Workload { get { lock(accounting) return work; } }
            private readonly (long Visits,long Tests,long Full,long Local) authority;
            private readonly QueryWork priorRefresh;
            private readonly (long Origins,long Inserts) indexWork;
            private readonly bool transport;
            private static readonly int ActorBytes=IntPtr.Size;

            internal struct Delta
            {
                internal const int WordCount=4;
                internal ulong Public,Private,Rekey,Written;
            }

            // The simulation writer reserves once before starting any readers.
            // A worker has one disjoint range per requested seat. Ground
            // resolution reuses the first range only after the complete join.
            // Neither a frozen generation nor a worker retains these masks.
            internal sealed class Workspace : IDisposable
            {
                private readonly PhaseColumn<ulong> changes=new(ColumnUse.Publication,bits:true);
                private readonly PhaseColumn<uint> sight=new(ColumnUse.Publication,bits:true);
                private int busy,maskWords,words,grants;

                private readonly SurveyCost refresh=new SurveyCost();
                internal SurveyCost? ActiveQueries { get; private set; }
                internal QueryWork Totals => refresh.Queries;

                // The knowledge writer alone borrows this memo. Clear the
                // computed facts on every lease, retaining only work counts.
                internal QueryLease MeasureQueries()
                {
                    if(ActiveQueries!=null) throw new InvalidOperationException("Nested knowledge refresh.");
                    refresh.CheckedLinks=refresh.ReadyLinks=0;
                    refresh.DepotStage=null;
                    ActiveQueries=refresh;
                    return new QueryLease(this);
                }
                internal readonly struct QueryLease : IDisposable
                {
                    private readonly Workspace owner;
                    internal QueryLease(Workspace owner) => this.owner=owner;
                    public void Dispose() => owner.ActiveQueries=null;
                }

                internal Workspace Begin(Duel game,int pages,int length,int seats)
                {
                    if(System.Threading.Interlocked.CompareExchange(ref busy,1,0)!=0)
                        throw new InvalidOperationException("Publication scratch is in use.");
                    try
                    {
                        maskWords=checked(pages*Delta.WordCount);
                        changes.Reserve(game,maskWords).Clear();
                        words=length;
                        grants=seats;
                        sight.Reserve(game,checked(length*Rank((uint)seats)));
                        return this;
                    }
                    catch { Dispose(); throw; }
                }

                internal Span<Delta> Masks => System.Runtime.InteropServices.MemoryMarshal.Cast<ulong,Delta>(
                    changes.Span.Slice(0,maskWords));
                internal Span<uint> Lens(int seat)
                {
                    int bit=1<<seat;
                    if((grants&bit)==0) throw new InvalidOperationException("Unrequested sight range.");
                    int rank=Rank((uint)(grants&(bit-1)));
                    return sight.Span.Slice(rank*words,words);
                }
                internal Span<uint> Joined => sight.Span.Slice(0,grants==0 ? 0 : words);
                public void Dispose() => System.Threading.Volatile.Write(ref busy,0);
            }

            // These masks contain roster positions only. None of the writer's
            // live objects (including its allocator and queues) reach a reader.
            private struct Review
            {
                internal ulong Nested,Dependent,Aggregate,Visible,Owners;
            }
            private readonly Review[] review;
            private readonly Contact.PoseVersion.Stream poses;
            private readonly object identity;
            private readonly ulong membership,version,optics,concealment,signals;
            private const int ReviewBytes=5*sizeof(ulong);

            // Watches with another cursor may have consumed the dirty words.
            // In that case, or after compaction, normalize in roster order.
            // Rule replacement and changing ambient sight can affect every
            // actor's reported reach, including actors without a local write.
            private bool OwnsChanges(WorldGeneration? old,ActorColumns hot) =>
                old!=null && old.version==hot.ClearedReportVersion && old.clock.Rules==clock.Rules &&
                (!clock.Rules.Fog || RidgeTactics.Light(clock.Rules,clock.Tick)==
                    RidgeTactics.Light(clock.Rules,old.clock.Tick));

            // After compaction this rank is in the *previous* directory.
            // Only the same attachment can supply it. A visible public row
            // cannot become the basis for a newly authorized private one.
            private bool PlainOwner(int rank)
            {
                ref readonly var page=ref review[rank/Width];
                ulong bit=1UL<<(rank%Width);
                return (page.Owners&bit)!=0 && ((page.Nested|page.Dependent|page.Aggregate)&bit)==0;
            }

            private void MarkWrites(ActorColumns hot,int count,int prefix,Span<Delta> deltas)
            {
                const int bits=sizeof(uint)*8;
                var words=hot.ReportDirty;
                // Complete words before the first hole need no individual
                // rank lookup. A partial identity word joins the remapped
                // suffix unless the whole roster is still in order.
                int direct=prefix==count ? words.Length : prefix/bits;
                bool invert=false;
                var ranges=hot.ReportWords;
                if(direct<words.Length && ranges.Range(out int start,out int end) &&
                    start<=direct && end==words.Length)
                {
                    // The cursor covers every suffix word. All suffix ranks
                    // map back into that same suffix. On a dense update it
                    // is cheaper to map the exceptions, including quiet rows
                    // in otherwise dirty groups.
                    int first=direct*bits,dirty=0;
                    for(int i=direct;i<end;i++) dirty+=Rank(words[i]);
#if CROSSING_CHECKS
                    work.SurveyedWords+=end-direct;
#endif
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR || CROSSING_CHECKS
                    hot.DirtyBytesVisited+=(end-direct)*sizeof(uint);
#endif
                    if(dirty>count-first-dirty)
                    {
                        invert=true;
                        for(int p=first/Width;p<deltas.Length;p++)
                        {
                            int size=Math.Min(Width,count-p*Width);
                            ulong live=ulong.MaxValue>>(Width-size);
                            if(p==first/Width) live&=ulong.MaxValue<<(first%Width);
                            deltas[p].Written=live;
                        }
#if CROSSING_CHECKS
                        work.InvertedRows+=count-first;
#endif
                    }
                }
                foreach(int i in hot.ReportWords)
                {
                    uint word=words[i];
                    int origin=i*bits;
                    if(i<direct)
                    {
                        if(count-origin<bits) word&=uint.MaxValue>>(bits-(count-origin));
                        deltas[origin/Width].Written|=(ulong)word<<(origin%Width);
#if CROSSING_CHECKS
                        work.WordRows+=Rank(word);
#endif
                        continue;
                    }
                    if(invert) word=~word;
                    while(word!=0)
                    {
                        int row=origin+RidgeBits.TakeBit(ref word);
                        if(row>=count) break;
                        int index=hot.Rank(row);
                        deltas[index/Width].Written^=1UL<<(index%Width);
#if CROSSING_CHECKS
                        work.MappedRows++;
#endif
                    }
                }
            }

            // Rank within a roster word, including bit 63, on both Mono
            // and the server. Indexes are compacted separately per seat.
            internal static int Rank(ulong bits)
            {
                unchecked
                {
                    bits-= (bits>>1)&0x5555555555555555UL;
                    bits=(bits&0x3333333333333333UL)+((bits>>2)&0x3333333333333333UL);
                    return (int)((((bits+(bits>>4))&0x0f0f0f0f0f0f0f0fUL)*0x0101010101010101UL)>>56);
                }
            }

            internal static int Take(ref ulong bits)
            {
                uint half=unchecked((uint)bits);
                int offset=0;
                if(half==0) { half=(uint)(bits>>32); offset=32; }
                bits&=bits-1;
                return offset+RidgeBits.TakeBit(ref half);
            }

            private readonly struct Knowledge
            {
                internal readonly ulong Version,Members,Foreign;
                internal readonly (long Serial,int Since,long After)[]? Marks;
                internal Knowledge(ulong version,ulong members,ulong foreign,(long,int,long)[]? marks)
                { Version=version; Members=members; Foreign=foreign; Marks=marks; }
                internal Knowledge(ulong version,ulong members,ulong foreign,ReadOnlySpan<(long,int,long)> marks,
                    in Knowledge old)
                {
                    Version=version;
                    Members=members;
                    Foreign=foreign;
                    Marks=marks.IsEmpty ? null : old.Marks!=null && marks.SequenceEqual(old.Marks)
                        ? old.Marks : marks.ToArray();
                }
            }

            // The writer records one set of physical and remembered facts.
            // No inactive viewer tests the ground, builds a survey, gathers
            // observers or traverses a roster. A later switch borrows only
            // these facts and the immutable presentation pages of this cut.
            private sealed class SwitchFacts
            {
                internal readonly Knowledge[][] Pages;
                internal readonly ReportRows<BattleEvent>[] Events;
                internal readonly RidgeExploration?[] Land;
                internal readonly long[] Serial;
                internal readonly long CueBytes,CuePages;
                internal readonly List<(int Rank,int X,int Y,Contact.Exposure Values)>? Jobs;
                private readonly List<(int Rank,BuilderFact Fact)>? crews;
                internal readonly RidgeMap Map,Physical;
                internal readonly RidgeMap[] Routes;
                internal readonly CampusReport[] Works;
                internal readonly int[] Fit,Pads,Discovered,Remaining,Damage,WorkLeft;
                internal readonly bool[] Linked;
                private readonly int[,] witnessed;
                private readonly SeamReading[,] history;
                private readonly RidgePassage?[,] remembered;
                private readonly RidgePassage[] spans,original;
                private readonly bool[] present;
                private readonly Wreck[] wrecks;
                private readonly RidgeMap.Cut[] cutting;
                private readonly Resident[] residents;
                private readonly int[]? hosts;
                internal readonly bool Opening;

                internal SwitchFacts(Duel game,WorldGeneration world,SwitchFacts? prior,
                    List<int>? active,List<Unit>? builders,SurveyCost cost)
                {
                    int seats=game.SeatCount;
                    var index=game.dependencies.Knowledge!.Grid;
                    ref var work=ref world.work;
                    Pages=new Knowledge[seats][];
                    Events=new ReportRows<BattleEvent>[seats+1];
                    Serial=new long[seats+1];
                    Land=new RidgeExploration?[seats];
                    Fit=new int[seats]; Linked=new bool[seats]; Routes=new RidgeMap[seats];
                    for(int i=0;i<Events.Length;i++)
                    {
                        Events[i]=game.audience![i].Snapshot();
                        Serial[i]=game.WatchSerial(i-1);
                    }
                    for(int i=0;i<seats;i++)
                    {
                        var viewer=game.sightings![i]!;
                        Land[i]=viewer.Explored;
                        Fit[i]=game.study[i].Fit;
                        Linked[i]=game.study[i].Linked && world.ledgers[i].Ready;
                        Routes[i]=game.HostRoute(i);
                        var old=prior?.Pages[i];
                        int length=world.pages.Length;
                        var pages=old!=null && old.Length==length ? old : new Knowledge[length];
                        for(int p=0;p<length;p++)
                        {
                            ulong version=viewer.Page(p);
                            if(old!=null && p<old.Length && old[p].Version==version)
                            {
                                if(pages!=old)
                                {
                                    pages[p]=old[p];
                                    work.PageBytes+=3*sizeof(ulong)+IntPtr.Size;
                                }
                                continue;
                            }
                            if(pages==old)
                            {
                                pages=(Knowledge[])pages.Clone();
                                work.PageBytes+=(long)length*(3*sizeof(ulong)+IntPtr.Size);
                            }
                            ulong members=viewer.Members(p),foreign=members&~index.PublicationOwners(i,p);
                            pages[p]=new Knowledge(version,members,foreign,foreign==0 ? null :
                                viewer.FreezeCues(game,p,ref work.DisclosureVisits));
                            work.KnowledgePages++;
                            work.PageBytes+=3*sizeof(ulong)+IntPtr.Size;
                        }
                        Pages[i]=pages;
                        CuePages+=viewer.CopiedCuePages;
                        CueBytes+=viewer.CopiedCueBytes;
                    }
                    work.CuePages=CuePages-(prior?.CuePages??0);
                    work.CueBytes=CueBytes-(prior?.CueBytes??0);
                    Map=game.layout;
                    Physical=game.CurrentPassages;
                    Opening=Map.FreePlacement && !game.AllActiveSeatsReady;
                    Works=(CampusReport[])game.works.Clone();
                    Pads=(int[])game.homePads.Clone();
                    Discovered=(int[])game.discovered.Clone();
                    Damage=(int[])game.siteHits.Clone();
                    WorkLeft=(int[])game.groveLeft.Clone();
                    Remaining=(int[])game.remaining.Clone();
                    history=(SeamReading[,])game.seamHistory.Clone();
                    witnessed=(int[,])game.witnessed.Clone();
                    remembered=(RidgePassage?[,])game.lastSpan.Clone();
                    spans=new RidgePassage[Map.SpanCount];
                    original=new RidgePassage[spans.Length];
                    for(int i=0;i<spans.Length;i++)
                    {
                        spans[i]=game.SurveySpan(i,true);
                        original[i]=game.SurveySpan(i,false);
                    }
                    present=new bool[Damage.Length];
                    for(int i=0;i<Damage.Length;i++) present[i]=game.HasFeature(i);
                    wrecks=game.wrecks.ToArray();
                    cutting=game.laneWork.ToArray();
                    residents=game.quarters.Count==0 ? Array.Empty<Resident>() : game.ShelterRows(0,true,cost);
                    if(residents.Length!=0)
                    {
                        hosts=new int[residents.Length];
                        for(int i=0;i<hosts.Length;i++)
                        {
                            hosts[i]=game.Find(residents[i].Host)!.Seat;
                            cost.Hosts++;
                        }
                    }
                    if(builders!=null)
                        foreach(var u in builders)
                        {
                            cost.Builders++;
                            (crews??=new()).Add((game.units.Hot.Rank(u.Row),new BuilderFact(u)));
                        }
                    if(active!=null)
                        foreach(int rank in active)
                        {
                            work.AggregateVisits++;
                            work.DisclosureVisits++;
                            var u=game.units[rank];
                            if(!game.AssemblyLot(u,out var lot)) continue;
                            var value=world.pages[rank/Width][rank%Width].Visible;
                            AssemblyExposure(ref value,lot,false,u.Training.Peek(),u.QueueTicks);
                            (Jobs??=new()).Add((rank,lot.X,lot.Y,value));
                        }
                    // Payload byte counts are exclusive of array headers,
                    // reference-bearing campus rows and existing event batches.
                    work.SwitchBytes+=(long)(Pads.Length+Discovered.Length+Remaining.Length+Damage.Length+
                        witnessed.Length+2*history.Length+Fit.Length+(hosts?.Length??0))*sizeof(int)+(long)Serial.Length*sizeof(long)+
                        (long)(Routes.Length+Land.Length+Pages.Length+Events.Length)*IntPtr.Size+Linked.Length+present.Length+
                        System.Runtime.InteropServices.MemoryMarshal.AsBytes(spans.AsSpan()).Length*2L+
                        System.Runtime.InteropServices.MemoryMarshal.AsBytes(wrecks.AsSpan()).Length+
                        sizeof(int)*WorkLeft.Length+System.Runtime.InteropServices.MemoryMarshal.AsBytes(cutting.AsSpan()).Length;
                }

                internal GroundSurvey Resolve(int seat,bool all,SwitchSight eyes)
                {
                    var rules=eyes.Clock.Rules;
                    var homes=new (CampusReport,int)[Works.Length];
                    for(int i=0;i<homes.Length;i++)
                    {
                        bool own=i==seat;
                        var works=Works[i];
                        if(!all && !own)
                        {
                            if(Opening) works=default;
                            else if(works.Phase!=SitePhase.None)
                                works=!rules.Fog || eyes.Campus(i) ? PublicWorks(works) : default;
                        }
                        homes[i]=(works,own || all || !Opening && !rules.Fog ? Pads[i] :
                            !Opening && eyes.Clock.Participants.Paired ? Discovered[seat] : -1);
                    }
                    var amounts=new int[Remaining.Length];
                    var dates=new int[Remaining.Length];
                    SeamMask observed=default;
                    for(int i=0;i<amounts.Length;i++)
                    {
                        var p=Map.Site(i);
                        if(!Map.Active(rules,i) || !all && Opening &&
                            i!=RidgeLayout.HomeNode(Pads[seat]))
                        { amounts[i]=-1; dates[i]=-1; continue; }
                        bool visible=all || eyes.Point(p.X,p.Y);
                        if(visible && (all || !rules.Fog || i==RidgeLayout.HomeNode(Pads[seat]) ||
                            eyes.Inspects(p.X,p.Y,DuelView.SeamSurveyRange(Map,rules,i))))
                        { observed=observed.With(i); amounts[i]=Remaining[i]; dates[i]=eyes.Clock.Tick; }
                        else
                        {
                            var reading=UnseenSeam(Map,rules,i,Pads[seat],Pads.Length,history[seat,i],visible,eyes.Clock.Tick);
                            amounts[i]=reading.Amount;
                            dates[i]=reading.Tick;
                        }
                    }
                    var terrain=all ? Physical : Routes[seat];
                    ulong cleared=terrain.ClearedMask;
                    var features=new RidgeFeature[Damage.Length];
                    int active=eyes.Clock.Active;
                    int hostile=all || (active&(1<<seat))==0 ? 0 : eyes.Clock.Participants.HostileMask(seat)&active;
                    int sight=all || (active&(1<<seat))==0 ? 0 :
                        ProjectEyes(seat,eyes.Clock.Participants.SightMask(seat)&active,Opening);
                    for(int i=0;i<features.Length;i++)
                    {
                        if(!present[i]) continue;
                        int owners=RidgeFeature.Relay(i) ? Map.ServiceOwners(i,Pads) : 0;
                        bool visible=all || eyes.Feature(i,owners);
                        features[i]=RidgeFeature.Report(i,rules,visible,Damage[i],visible ? 0 : witnessed[seat,i],
                            WorkLeft[i],owners,active,hostile,sight);
                        if(features[i].Health==0) cleared|=RidgeFeature.CrownBit(Map,i);
                    }
                    var rows=new RidgePassage[spans.Length];
                    var layout=Map;
                    using var scratch=new RidgeCapacity.Scratch<int>(layout.DeckSiteCount);
                    var survey=new PassageSurvey(scratch.Items.Slice(0,layout.SpanCount),scratch.Items.Slice(layout.SpanCount));
                    for(int i=0;i<rows.Length;i++)
                    {
                        bool visible=all || eyes.Span(i);
                        rows[i]=visible ? spans[i] : remembered[seat,i]??original[i];
                        rows[i].Seen=visible;
                        survey.Put(i,rows[i]);
                    }
                    terrain=survey.Apply(terrain,cleared);
                    if(crews!=null)
                        foreach(var entry in crews)
                        {
                            var row=entry.Fact;
                            eyes.Cost.Builders++;
                            bool own=all || row.Seat==seat;
                            if(!own && (Pages[seat][entry.Rank/Width].Members&(1UL<<(entry.Rank%Width)))==0 ||
                                ConflictingBridge(terrain,row.Span,row.Y,row.Far)) continue;
                            ref var info=ref rows[row.Span];
                            bool visible=own || info.Seen || row.NeedsSight(terrain,info) &&
                                eyes.Point(terrain.SpanX(row.Span),row.Middle);
                            row.Apply(ref info,own,visible,eyes.Clock.Tick);
                        }
                    List<Resident>? inside=null;
                    List<Wreck>? found=null;
                    List<RidgeMap.Cut>? work=null;
                    if(!all)
                    {
                        for(int i=0;i<residents.Length;i++)
                        {
                            eyes.Cost.Residents++;
                            if(hosts![i]==seat) (inside??=new()).Add(residents[i]);
                        }
                        foreach(var p in cutting)
                            if(eyes.Point(p.X,p.Y) || eyes.Point(p.FaceX,p.FaceY)) (work??=new()).Add(new RidgeMap.Cut(p.X,p.Y,p.Width,p.Left));
                        foreach(var mark in wrecks)
                            if(eyes.Point(mark.X,mark.Y)) (found??=new()).Add(mark);
                    }
                    eyes.Cost.MapRows+=homes.Length+amounts.Length+features.Length+rows.Length+wrecks.Length;
                    return new GroundSurvey(homes,amounts,dates,observed,features,rows,terrain,
                        all ? residents : inside?.ToArray()??Array.Empty<Resident>(),
                        all ? wrecks : found?.ToArray()??Array.Empty<Wreck>(),
                        all ? cutting : work?.ToArray()??Array.Empty<RidgeMap.Cut>());
                }
            }

            // Switches can happen with the simulation worker inside combat.
            // The one-time reader packs only its authorized origins. It never
            // borrows the live grid or the next generation's proposal map.
            private sealed class SwitchSight : IDisposable
            {
                internal readonly SurveyCost Cost=new SurveyCost();
                internal readonly WorldClock Clock;
                private readonly SwitchFacts source;
                // Keep pooled state unmanaged. A held world resolves these keys
                // only against its own frozen rules, even after a live edit.
                private readonly (int X,int Y,int Key)[] eyes;
                private readonly int grants,seat;
                private readonly int count;
                private readonly bool personal;
                internal long Rows,Tests;

                internal SwitchSight(WorldGeneration world,int pov)
                {
                    Clock=world.clock;
                    source=world.facts!;
                    seat=pov;
                    if(seat==RidgeWatch.All || !Clock.Rules.Fog || (Clock.Active&(1<<seat))==0)
                    {
                        eyes=Array.Empty<(int,int,int)>();
                        return;
                    }
                    personal=source.Opening && Clock.Tick==0;
                    grants=ProjectEyes(seat,Clock.Participants.SightMask(seat)&Clock.Active,personal);
                    eyes=System.Buffers.ArrayPool<(int,int,int)>.Shared.Rent(world.count);
                    try
                    {
                        for(int p=0;p<world.pages.Length;p++)
                        foreach(var u in world.pages[p])
                        {
                            Rows++;
                            int owner=u.Seat;
                            if((grants&(1<<owner))==0 ||
                                u.Health<=0 || u.BuildTicks!=0) continue;
                            var sensor=RidgeAdvance.Observe(Clock.Rules,Clock.Tick,Clock.Participants[owner].Faction,u.Kind,source.Fit[owner],
                                source.Linked[owner],u.Detail.Deployed);
                            eyes[count++]=(u.X,u.Y,sensor.Key);
                        }
                        Cost.SightBytes=(long)world.count*3*sizeof(int);
                    }
                    catch { Dispose(); throw; }
                }

                public void Dispose()
                {
                    if(eyes.Length>0) System.Buffers.ArrayPool<(int,int,int)>.Shared.Return(eyes);
                }

                private bool Test(int x,int y,int feature=-1,int campus=-1,int reach=int.MaxValue)
                {
                    if((Clock.Active&(1<<seat))==0) return false;
                    if(!Clock.Rules.Fog) return true;
                    var line=personal && campus<0 ? source.Routes[seat] : source.Physical;
                    for(int i=0;i<count;i++)
                    {
                        var o=eyes[i];
                        if(feature>=0) (x,y)=RidgeFeature.Point(source.Map,feature,o.X,o.Y);
                        if(campus>=0) (x,y)=source.Works[campus].Face(source.Map,campus,
                            Clock.Participants[campus].Faction,o.X,o.Y);
                        Tests++;
                        var eye=new SensorOrigin(o.X,o.Y,Clock.Rules.SensorAt(o.Key));
                        if(GroundLine(line,eye,x,y,reach,out _)) return true;
                    }
                    return false;
                }

                internal bool Campus(int owner) => Test(0,0,campus:owner);
                internal bool Inspects(int x,int y,int reach) => Test(x,y,reach:reach);

                internal bool Feature(int id,int owners)
                {
                    if((Clock.Active&(1<<seat))==0) return false;
                    if(RidgeFeature.Relay(id))
                    {
                        if(source.Opening) return (owners&(1<<seat))!=0;
                        if((owners&grants)!=0) return true;
                    }
                    return Test(0,0,id);
                }

                internal bool Point(int x,int y)
                {
                    if(Test(x,y)) return true;
                    for(uint bits=(uint)grants;bits!=0;)
                    {
                        int owner=RidgeBits.TakeBit(ref bits);
                        var person=Clock.Participants[owner];
                        var line=personal ? source.Routes[owner] : source.Physical;
                        int id=source.Map.ServiceId(source.Pads[owner]);
                        if(id>=0 && source.Damage[id]<RidgeFeature.Strength(Clock.Rules,id))
                        {
                            int reach=RidgeTactics.Ambient(Clock.Rules,Clock.Tick,Clock.Rules.RelaySight);
                            var p=source.Map.ServicePoint(id);
                            Tests++;
                            if(RidgeSpan(p.X,p.Y,x,y)<=(long)reach*reach && line.FireLine(p.X,p.Y,x,y)) return true;
                        }
                        int radius=RidgeActions.ShopVision(person.Faction,source.Works[owner],Clock.Rules,Clock.Tick);
                        if(radius==0) continue;
                        var center=source.Works[owner].Point(source.Map,owner);
                        Tests++;
                        if(RidgeActions.FarNear(x,y,center.X,center.Y,radius) &&
                            line.FireLine(center.X,center.Y,x,y)) return true;
                    }
                    return false;
                }

                internal bool Span(int i)
                {
                    if(source.Physical.IsField(i) && !source.Physical.BuiltMask.Contains(i)) return !Clock.Rules.Fog;
                    for(int k=0;k<3;k++)
                    {
                        var p=SpanPoint(source.Physical,i,k==2 ? 1 : -k);
                        if(Point(p.X,p.Y)) return true;
                    }
                    return false;
                }
            }

            private readonly SwitchFacts? facts;
            private sealed class Perspective
            {
                internal GroundSurvey Ground;
                internal readonly Knowledge[] Pages;
                internal readonly int Count,Updates;
                internal readonly RidgeExploration? Exploration;
                internal readonly ReportRows<BattleEvent> Events;
                internal readonly long Serial;
                internal readonly Dictionary<int,Contact.Exposure>? Assemblies;
                internal readonly long Visits,AssemblyChecks,Rebuilt,Copied;
                internal ulong[]? Changed,Moves;
                internal readonly bool Dense,SameMembership;
                internal DuelView.ContactRows? Prior;
                internal DuelView? Opened;

                internal Perspective(WorldGeneration world,int pov,SwitchSight eyes)
                {
                    var frozen=world.facts!;
                    bool all=pov==RidgeWatch.All;
                    int seat=all ? 0 : pov;
                    Events=frozen.Events[pov+1]; Serial=frozen.Serial[pov+1];
                    Exploration=all ? null : frozen.Land[seat];
                    Ground=frozen.Resolve(seat,all,eyes);
                    Pages=all ? Array.Empty<Knowledge>() : frozen.Pages[seat];
                    Dense=true;
                    if(all) Count=world.count;
                    else
                    {
                        foreach(var page in Pages) Count+=Rank(page.Members);
                        if(frozen.Jobs!=null)
                            foreach(var entry in frozen.Jobs)
                            {
                                int p=entry.Rank/Width,k=entry.Rank%Width;
                                Visits++;
                                if((Pages[p].Foreign&(1UL<<k))==0) continue;
                                AssemblyChecks++;
                                if(!eyes.Point(entry.X,entry.Y)) continue;
                                var common=world.pages[p][k];
                                if(entry.Values.Bay!=0)
                                    (Assemblies??=new Dictionary<int,Contact.Exposure>()).Add(common.Id,entry.Values);
                            }
                    }
                    Updates=Count;
                }

                internal Perspective(Duel game,WorldGeneration world,int pov,MapSight sight,
                    WorldGeneration? previous,ReadOnlySpan<Delta> deltas,List<int>? assemblies)
                {
                    bool all=pov==RidgeWatch.All;
                    int seat=all ? 0 : pov;
                    var old=previous==null ? null : System.Threading.Volatile.Read(ref previous.lenses[pov+1]);
                    Prior=old==null ? null : System.Threading.Volatile.Read(ref old.Opened)?.Selection;
                    Ground=new GroundSurvey(game,seat,all,!all && game.layout.FreePlacement && !game.AllActiveSeatsReady,sight);
                    Events=world.transport ? (ReportRows<BattleEvent>)Array.Empty<BattleEvent>() :
                        game.audience==null ? game.recentShots[seat].Snapshot() : game.audience[pov+1].Snapshot();
                    Serial=game.WatchSerial(pov);
                    ref readonly var grid=ref world.ledgers[seat].Grid;
                    // A dense refresh of poses, grid facts or salvage need
                    // not invalidate this seat's ordered actor membership.
                    SameMembership=Prior!=null;
                    Dense=Prior==null || !grid.Matches(previous!.ledgers[seat].Grid) ||
                        grid.HasSalvage && !Ground.SameWrecks(old!.Ground);
                    Exploration=all ? null : game.Exploration(seat);
                    var priorPages=old?.Pages;
                    var frozen=all ? null : world.facts?.Pages[seat];
                    int length=world.pages.Length;
                    var directory=frozen??(all ? Array.Empty<Knowledge>() :
                        priorPages!=null && priorPages.Length==length ? priorPages : new Knowledge[length]);
                    Span<(long,int,long)> marks=stackalloc (long,int,long)[Width];
                    for(int p=0;p<length;p++)
                    {
                        ref readonly var delta=ref deltas[p];
                        ulong members,dirty;
                        if(all)
                        {
                            int size=world.pages[p].Length;
                            members=ulong.MaxValue>>(Width-size);
                            dirty=delta.Private;
                        }
                        else
                        {
                            var prior=priorPages!=null && p<priorPages.Length ? priorPages[p] : default;
                            ulong version=game.KnowledgePageVersion(seat,p);
                            var page=prior;
                            if(frozen!=null) page=frozen[p];
                            else if(priorPages==null || p>=priorPages.Length || prior.Version!=version)
                            {
                                ulong mask=game.KnownMembers(seat,p);
                                ulong foreign=0;
                                int used=0;
                                for(ulong visible=mask;visible!=0;)
                                {
                                    int k=Take(ref visible);
                                    var actor=world.pages[p][k];
                                    Visits++;
                                    if(actor.Seat==seat) continue;
                                    foreign|=1UL<<k;
                                    marks[used++]=game.KnownSighting(seat,actor.Id);
                                }
                                page=new Knowledge(version,mask,foreign,marks.Slice(0,used),prior);
                                if(directory==priorPages)
                                {
                                    directory=(Knowledge[])directory.Clone();
                                    Copied+=(long)length*(3*sizeof(ulong)+IntPtr.Size);
                                }
                                Rebuilt++;
                                if(page.Marks!=prior.Marks) Copied+=(long)used*SightingMarkBytes;
                            }
                            if(frozen==null && (priorPages==null || priorPages.Length!=length || prior.Version!=version))
                            {
                                directory[p]=page;
                                Copied+=3*sizeof(ulong)+IntPtr.Size;
                            }
                            members=page.Members;
                            if(members!=prior.Members) SameMembership=false;
                            dirty=(delta.Public&page.Foreign)|(delta.Private&~page.Foreign);
                            if(page.Foreign!=prior.Foreign || page.Marks!=prior.Marks) dirty|=members;
                        }
                        Count+=Rank(members);
                        // If a legal target disappeared, references on any
                        // other page may need to be redacted or restored.
                        if((delta.Rekey&members)!=0) SameMembership=false;
                        if(!SameMembership) Dense=true;
                        dirty&=members;
                        if(Dense || dirty==0) continue;
                        (Changed??=new ulong[length])[p]=dirty;
                        Updates+=Rank(dirty);
                    }
                    Pages=directory;
                    // Fabrication has a separate sight point. Recheck just
                    // active producers, even when actor visibility is stable.
                    if(!all && assemblies!=null)
                    {
                        foreach(int index in assemblies)
                        {
                            int p=index/Width, k=index%Width;
                            if((Pages[p].Foreign&(1UL<<k))==0) continue;
                            var actor=world.pages[p][k];
                            var value=actor.Visible;
                            game.ObserveAssembly(game.units[index],ref value,seat,sight);
                            Visits++;
                            AssemblyChecks++;
                            if(value.Bay==0) continue;
                            if(old?.Assemblies==null || !old.Assemblies.TryGetValue(actor.Id,out var prior) ||
                                prior.Bay!=value.Bay || prior.Fabricated!=value.Fabricated ||
                                prior.PlannedX!=value.PlannedX || prior.PlannedY!=value.PlannedY ||
                                prior.PlannedHeading!=value.PlannedHeading) Dense=true;
                            (Assemblies??=new Dictionary<int,Contact.Exposure>()).Add(actor.Id,value);
                        }
                    }
                    if(Prior?.Count!=Count) SameMembership=false;
                    if(!SameMembership || Assemblies?.Count!=old?.Assemblies?.Count || Updates==Count) Dense=true;
                    if(Dense) { Changed=null; Updates=Count; }
                }
            }

            // Only Full has the same ordered membership and owner access
            // as this directory. Its selection can take independent leases
            // on blocks. The desk can retire its own directory independently.
            private readonly ReportPages<Contact> pages;
            // A generation number belongs to an attachment, not to its
            // pose. Keep this private directory independent of the hot rows.
            // A stable membership and audience share the directory itself.
            private readonly ReportPages<ulong> attachments;
#if CROSSING_CHECKS
            internal ulong AttachmentAt(int rank) => attachments.At(rank/Width,rank%Width);
            internal bool SharesAttachments(WorldGeneration other) => attachments==other.attachments;
#endif
            // A live desk may retire its private directory after advancing.
            // Returned reports retain independent immutable selections.
            internal void RetireDesk() => pages.Retire();
            private readonly WorldClock clock;
            private readonly SeatLedger[] ledgers;
            private readonly Perspective?[] lenses;
            private readonly int count;
            internal readonly long Number;
            internal readonly RidgeSeatStock SecondStock;
            internal int Tick => clock.Tick;
            internal int Winner => clock.Winner;
            internal int SeatCount => ledgers.Length;
#if CROSSING_CHECKS
            private readonly int presentations,privateRows;
            [ThreadStatic] internal static bool RejectMovement;
            private int materialized;
            internal int Materialized => System.Threading.Volatile.Read(ref materialized);
#endif

            internal WorldGeneration(Duel game,WorldGeneration? previous,bool? parallel,
                int? requested=null,bool full=true,bool transport=false,int? primary=null)
            {
                game.RequireAuthority();
                if(!primary.HasValue && !requested.HasValue && full) primary=RidgeWatch.All;
                if(primary.HasValue)
                {
                    RidgeWatch.Index(primary.Value,game.SeatCount);
                    if(!full || requested.HasValue || transport) throw new InvalidOperationException("Not a local Watch cut.");
                    requested=primary==RidgeWatch.All ? 0 : 1<<primary.Value;
                }
                int seats=requested??game.Participants.All;
                if((seats&~game.Participants.All)!=0 || seats==0 && !full)
                    throw new ArgumentOutOfRangeException(nameof(requested));
                if(full && (transport || game.audience==null))
                    throw new InvalidOperationException("Missing audience.");
                this.transport=transport;
                int balances=primary.HasValue ? game.Participants.All : seats|(full ? 1 : 0);
                var hot=game.units.Hot;
                identity=hot.ReportIdentity;
                if(previous?.identity!=identity) previous=null;
                Number=checked((previous?.Number??0)+1);
                var before=previous?.authority??game.KnowledgeWork;
                var gridBefore=previous?.indexWork??game.KnowledgeIndexWork;
                var queryBefore=previous?.priorRefresh??game.dependencies.Knowledge?.Publication.Totals??default;
                game.PrepareKnowledge();
                priorRefresh=game.dependencies.Knowledge!.Publication.Totals;
                work.Refresh=priorRefresh;
                work.Refresh.Add(queryBefore,-1);
                authority=game.KnowledgeWork;
                indexWork=game.KnowledgeIndexWork;
                work.OriginRefreshes=indexWork.Origins-gridBefore.Origins;
                work.BucketInsertions=indexWork.Inserts-gridBefore.Inserts;
                // PrepareKnowledge finalized the immutable observer rows.
                // Ground probes take their own words and never write hints.
                // Diagnostic and controller reads have separate scratch.
                var origins=game.dependencies.Knowledge!.Grid;
                work.KnowledgeVisits=authority.Visits-before.Visits;
                work.VisibilityTests=authority.Tests-before.Tests;
                clock=new WorldClock(game);
                ledgers=new SeatLedger[game.SeatCount];
                lenses=new Perspective?[game.SeatCount+1];
                var costs=new SurveyCost?[lenses.Length];
                // The first grid ledger would otherwise trigger an implicit
                // owner-list rebuild. Count it before any sharing begins.
                game.units.PrepareGroups(ref work.Projection);
                var recovery=new Dictionary<int,(int,bool)>?[SeatCount];
                List<int>? assemblies=null;
                count=game.units.Count;
                pages=new ReportPages<Contact>((count+Width-1)/Width,previous?.pages);
                var oldKeys=previous?.attachments;
                attachments=oldKeys!=null && oldKeys.Length==pages.Length ? oldKeys :
                    new ReportPages<ulong>(pages.Length,oldKeys);
                var sensors=game.layout.FreePlacement && !game.AllActiveSeatsReady || !game.Config.Fog ||
                    !origins.Sensors || game.candidates?.Sensors==false ? null : origins;
                int words=sensors?.Words??0;
                using var workspace=game.dependencies.Knowledge.Publication.Begin(game,pages.Length,words,seats);
                var deltas=workspace.Masks;
                work.DeltaScratchBytes=System.Runtime.InteropServices.MemoryMarshal.AsBytes(deltas).Length;
                membership=game.units.MembershipVersion;
                version=hot.ReportVersion;
                optics=game.dependencies.Optics;
                concealment=game.dependencies.Concealment;
                signals=game.units.SignalVersion;
                bool ownsChanges=OwnsChanges(previous,hot);
                bool patch=ownsChanges && previous!.membership==membership && previous.count==count;
                var ownerWrites=hot.OwnerWrites;
                work.WorldDense=!patch;
                PresentationInputs inputs=default;
                if(patch && version!=previous!.version)
                {
                    inputs=new PresentationInputs(hot);
                    MarkWrites(hot,count,inputs.Prefix,deltas);
                }
                // Scouts depend on moving emitters, map cover, weather,
                // grants and other observers. Depots depend on remote labs,
                // grid runs and linked sites. Always reconsider them on an
                // authority change, even if their own local row was quiet.
                bool depend=!patch || previous!.version!=version || previous.optics!=optics ||
                    previous.concealment!=concealment || previous.signals!=signals ||
                    previous.Tick!=Tick || previous.clock.Active!=clock.Active;
                // Only an opened, unprojected Full selection can use
                // this proof. A later first read can still use the normal
                // comparison. No reservation is needed for a private lens.
                bool certify=patch && full && (!primary.HasValue || primary==RidgeWatch.All) &&
                    System.Threading.Volatile.Read(ref previous!.lenses[0]) is Perspective priorFull &&
                    System.Threading.Volatile.Read(ref priorFull.Opened)?.Selection.FromFullPages==true;
                ulong[]? moves=null;
                // The prior Watch cut pinned every seat's fitting. A
                // network cut has no such directory and takes the usual
                // dependency checks even when the seat stayed subscribed.
                var fitted=patch && primary.HasValue ? previous!.facts?.Fit : null;
                var priorReview=patch ? previous!.review : null;
                review=priorReview??new Review[pages.Length];
                List<Unit>? builders=null;
                // At most one sealed candidate per seat, local to this write.
                // Neither the world nor its workspace retains the table.
                Contact?[]? templates=null;
                // The immutable identity is scoped to this attempt. Neither
                // retry nor same-tick replacement can reuse a moved pose.
                poses=previous?.poses??new Contact.PoseVersion.Stream();
                var cut=poses.Next();
                int survivorCursor=0;
                bool remap=previous!=null && previous.membership!=membership;
                for(int p=0;p<pages.Length;p++)
                {
                    int size=Math.Min(Width,count-p*Width);
                    var edits=new ReportPages<Contact>.Patch(pages,previous?.pages,p,size);
                    var old=edits.Before;
                    bool sameSize=edits.SameSize;
                    ref var delta=ref deltas[p];
                    var priorMask=priorReview==null ? default : priorReview[p];
                    // A newly requested owner may have been visible only
                    // as a public contact last time. The view mask, not the
                    // actor ID or the tick, determines private ownership.
                    ulong visible=ulong.MaxValue>>(Width-size),owners=visible;
                    if(!full)
                    {
                        visible=owners=0;
                        for(uint bits=(uint)seats;bits!=0;)
                        {
                            int seat=RidgeBits.TakeBit(ref bits);
                            visible|=game.KnownMembers(seat,p);
                            owners|=origins.PublicationOwners(seat,p);
                        }
                        owners&=visible;
                    }
                    // Never pin the last visible payload of an actor after
                    // every subscribed viewer has lost it. Prior readers keep
                    // their independent lease on the old page.
                    ulong dropped=!full && sameSize ? previous!.review[p].Visible&~visible : 0;
                    // Even an unchanged roster can gain or lose visible rows.
                    // Fork on first affected page, sharing its untouched prefix.
                    bool rekey=remap || !sameSize || previous!.review[p].Visible!=visible;
                    if(rekey && attachments==oldKeys)
                    {
                        attachments=new ReportPages<ulong>(pages.Length,oldKeys);
                        for(int i=0;i<p;i++) attachments.Share(i,oldKeys!);
                    }
                    var keys=attachments==oldKeys ? default :
                        new ReportPages<ulong>.Patch(attachments,oldKeys,p,size);
                    ulong written=patch ? delta.Written : visible;
                    ulong normalize=visible & (written|priorMask.Nested|(depend ? priorMask.Dependent : 0UL)|
                        ~priorMask.Visible|(priorMask.Owners^owners));
                    ulong pending=dropped|normalize|(priorMask.Aggregate&visible);
                    // A surviving owner's pose cannot introduce a ticket,
                    // crew, room, salvage or bridge without a general write.
                    // Existing aggregates and external dependencies still
                    // run their normal ordered construction and checks.
                    ulong simple=delta.Written&owners&priorMask.Owners&
                        ~(priorMask.Aggregate|priorMask.Nested|(fitted==null ? priorMask.Dependent : 0UL));
                    ulong moved=0;
                    var mask=new Review { Visible=visible, Owners=owners,
                        Dependent=priorMask.Dependent&visible&~normalize };
                    while(pending!=0)
                    {
                        int k=Take(ref pending);
                        ulong bit=1UL<<k;
                        if((dropped&bit)!=0)
                        {
                            edits.Put(k,null!);
                            keys.Put(k,0);
                            continue;
                        }
                        int index=p*Width+k;
                        work.WorldVisits++;
                        var occupant=old!=null && k<old.Length ? new Actor(old[k]) : default;
                        var prior=occupant;
                        Actor actor;
                        bool presentationOnly;
                        int row=(simple&bit)!=0 ? inputs.Row(index) : -1;
                        // A non-idle scout cannot hide or hear a jammer,
                        // even when its route just ended. State, deployment
                        // and range require an owner write. The same fit,
                        // rules and light preserve its sight-limited reach.
                        if(row>=0 && (ownerWrites[row>>5]&(1u<<(row&31)))==0 &&
                            prior.Source.Kind!=Hull.Procession &&
                            ((priorMask.Dependent&bit)==0 ||
                                prior.Source.Kind==Hull.Scout && !Stationary(prior.Source.State,onRoute:false) &&
                                fitted![prior.Source.Seat]==game.study[prior.Source.Seat].Fit))
                        {
                            if(!full && (seats&(1<<prior.Source.Seat))==0)
                                throw new InvalidOperationException("Invalid private owner mask.");
                            // The exception is local to this projection. A
                            // later stop or fitting change must be reviewed.
                            mask.Dependent|=priorMask.Dependent&bit;
                            presentationOnly=true;
                            work.Normalizations++;
#if CROSSING_CHECKS
                            work.ColumnRows++;
                            if((priorMask.Dependent&bit)!=0) work.ScoutColumns++;
#endif
                            actor=new Actor(prior,inputs.Project(row,prior.Source,cut),ref work);
                        }
                        else
                        {
                            Unit unit;
                            if(row<0) unit=game.units[index];
                            else
                            {
                                // General writes and boarding checks can take
                                // this branch after rank was already mapped.
                                OrderedActorRead(game.units);
                                unit=hot.At(row);
#if CROSSING_CHECKS
                                work.KnownRows++;
#endif
                            }
                            // Only active producers, bridges and salvagers
                            // contribute to these ordered lookup tables.
                            bool salvage=unit.State==Work.Salvage;
                            bool assembly=unit.Training.Count!=0 && RidgeFabrication.Product(unit.Kind)!=default;
                            bool bridge=unit.Span>=0 && unit.State==Work.Engineer && RidgeBridgePermit.Builder(unit.Kind);
                            if(salvage || assembly || bridge)
                            {
                                work.AggregateVisits++;
                                mask.Aggregate|=bit;
                                if(salvage)
                                    (recovery[unit.Seat]??=new Dictionary<int,(int,bool)>())[unit.Id]=(unit.WreckId,unit.Capturing);
                                if(assembly) (assemblies??=new List<int>()).Add(index);
                                if(bridge) (builders??=new List<Unit>()).Add(unit);
                            }
                            if((normalize&bit)==0) continue;
                            // Tickets and rooms can change without an actor
                            // write. Pending orders and crew notify their owner.
                            bool owner=(owners&bit)!=0;
                            if(owner!=(full || (seats&(1<<unit.Seat))!=0))
                                throw new InvalidOperationException("Invalid private owner mask.");
                            if(unit.Training.Count!=0 || owner && unit.Room!=null)
                                mask.Nested|=bit;
                            if(unit.Kind is Hull.Scout or Hull.Depot) mask.Dependent|=bit;
                            int priorRank=index;
                            if(rekey)
                            {
                                ulong oldAttachment=keys.Before!=null && k<keys.Before.Length ? keys.Before[k] : 0;
                                ulong current=unit.Generation;
                                if(current!=oldAttachment)
                                {
                                    delta.Rekey|=bit;
                                    if(remap)
                                    {
                                        prior=previous!.Survivor(current,index,ref survivorCursor,ref work.RankProbes);
                                        if(prior.Source!=null)
                                        {
                                            priorRank=survivorCursor-1;
                                            work.Rematched++;
                                        }
                                    }
                                }
                                if(!sameSize || current!=oldAttachment) keys.Put(k,current);
                            }
                            work.Normalizations++;
                            var queries=unit.Kind is Hull.Depot or Hull.Scout
                                ? (costs[unit.Seat+1]??=new SurveyCost()) : null;
                            // A matching patch proves the same world, roster, rules
                            // and light. Scouts and depots depend on external facts.
                            // Never promote a foreign or previously absent row.
                            presentationOnly=patch && owner && (priorMask.Owners&bit)!=0 &&
                                ((mask.Nested|priorMask.Nested)&bit)==0 &&
                                (ownerWrites[unit.Row>>5]&(1u<<(unit.Row&31)))==0;
                            // Preserve full capture for depots and stationary
                            // scouts. A moving scout may reuse its other private
                            // inputs only if all externally derived values agree.
                            if(presentationOnly && (mask.Dependent&bit)!=0)
                                presentationOnly=unit.Kind==Hull.Scout && !Stationary(unit) && prior.Source!=null &&
                                    prior.Source.Concealed==game.Concealed(unit) &&
                                    prior.Source.JammerId==game.KnownJammer(unit,queries) &&
                                    prior.Source.Reach==game.LiveReach(unit,queries);
                            // Keep remaps dense. Rebuild every membership,
                            // overlay and positional delta in current order.
                            // Owner writes use physical slots: insertion or
                            // moving the last slot into a gap dirties it. A
                            // rank shift alone need not reopen private data.
                            bool retain=remap && ownsChanges && owner && prior.Source!=null &&
                                ((mask.Nested|mask.Dependent|mask.Aggregate)&bit)==0 &&
                                (ownerWrites[unit.Row>>5]&(1u<<(unit.Row&31)))==0 &&
                                previous!.PlainOwner(priorRank);
#if CROSSING_CHECKS
                            if(retain && priorRank!=index) work.ShiftedOwners++;
#endif
                            actor=new Actor(game,unit,prior,owner,presentationOnly || retain,queries,cut,ref templates,ref work);
                        }
                        if(sameSize && actor.Source==occupant.Source) continue;
                        // Deltas are positional. A shifted survivor still
                        // invalidates its destination, even on exact reuse.
                        // A pose-only owner can replace a row solely for a
                        // new presentation or firing target, both public.
                        if(presentationOnly || occupant.Source==null || !actor.Source.SamePublic(occupant.Source))
                            delta.Public|=bit;
                        if(actor.Source!=occupant.Source) delta.Private|=bit;
                        if(certify && presentationOnly && actor.Source.MovedOnly(occupant.Source)) moved|=bit;
                        edits.Put(k,actor.Source);
#if CROSSING_CHECKS
                        if(prior.Source!=null && actor.Source!=prior.Source && actor.Source.SharesBody(prior.Source))
                            work.ReusedBodies++;
                        if(prior.Source==null || !actor.Source.SharesPresentation(prior.Source)) presentations++;
                        if(prior.Source==null || !actor.Source.SharesPrivate(prior.Source)) privateRows++;
#endif
                    }
                    if(moved!=0) (moves??=new ulong[pages.Length])[p]=moved;
                    int writtenRows=edits.Finish();
                    work.PageBytes+=(long)writtenRows*ActorBytes;
                    if(edits.Rebuilt) work.ActorPages++;
#if CROSSING_CHECKS
                    work.ActorWrites+=writtenRows;
#endif
                    if(attachments!=oldKeys)
                    {
                        int writtenKeys=keys.Finish();
                        work.PageBytes+=(long)writtenKeys*sizeof(ulong);
                        if(keys.Rebuilt) work.AttachmentPages++;
#if CROSSING_CHECKS
                        work.AttachmentWrites+=writtenKeys;
#endif
                    }
                    if(priorReview==null || mask.Visible!=priorMask.Visible || mask.Owners!=priorMask.Owners ||
                        mask.Nested!=priorMask.Nested ||
                        mask.Dependent!=priorMask.Dependent || mask.Aggregate!=priorMask.Aggregate)
                    {
                        if(review==priorReview)
                        {
                            review=(Review[])review.Clone();
                            work.PageBytes+=(long)review.Length*ReviewBytes;
                        }
                        review[p]=mask;
                        work.PageBytes+=ReviewBytes;
                        work.ReviewPages++;
                    }
                }
                for(uint bits=(uint)balances;bits!=0;)
                {
                    int seat=RidgeBits.TakeBit(ref bits);
                    var cost=costs[seat+1]??=new SurveyCost();
                    // A quiet cut preserves roster identity, eligibility
                    // and depot pads. Only use a previously prepared ledger.
                    if(!depend && (previous!.facts!=null || previous.lenses[seat+1]!=null || seat==0 && previous.lenses[0]!=null))
                    {
                        cost.CheckedLinks|=1<<seat;
                        if(previous.ledgers[seat].Ready) cost.ReadyLinks|=1<<seat;
                    }
                    ledgers[seat]=new SeatLedger(game,seat,true,recovery[seat],cost);
                    work.Ledgers++;
                }
                if(full && SeatCount==RidgeCapacity.PairedSeats)
                    SecondStock=(balances&2)!=0 ? ledgers[1].Stock : game.WatchStock(1);
                if(primary.HasValue)
                {
                    var cost=costs[0]=new SurveyCost();
                    facts=new SwitchFacts(game,this,previous?.facts,assemblies,builders,cost);
                }
                void Prepare(int seat)
                {
                    if((seats&(1<<seat))==0) return;
                    var cost=costs[seat+1]!;
                    cost.SightBytes+=(long)words*sizeof(uint);
                    var eyes=new MapSight(sensors,workspace.Lens(seat),cost:cost);
                    var lens=new Perspective(game,this,seat,eyes,previous,workspace.Masks,assemblies);
                    lenses[seat+1]=lens;
                    game.PreparedViewer(seat,lens.Ground.Homes);
                }

                // Rejected worker output stays unreachable. Join first,
                // discard all prepared seats, then retry once in order.
                if((parallel ?? (sensors!=null && Environment.ProcessorCount>1)) && (seats&(seats-1))!=0)
                    RidgePreparation.Run(SeatCount,Prepare,()=>Array.Clear(lenses,1,SeatCount));
                else for(uint bits=(uint)seats;bits!=0;) Prepare(RidgeBits.TakeBit(ref bits));
                if(full && (!primary.HasValue || primary==RidgeWatch.All))
                {
                    var cost=costs[0]??=new SurveyCost();
                    var survey=new MapSight(null,default,cost:cost);
                    var lens=new Perspective(game,this,RidgeWatch.All,survey,previous,deltas,null);
                    if(lens.SameMembership && ledgers[0].Grid.Matches(default)) lens.Moves=moves;
                    lenses[0]=lens;
                }
                var shared=workspace.Joined;
                work.SightScratchBytes=(long)shared.Length*sizeof(uint);
                IReadOnlyList<Unit> active=builders==null ? Array.Empty<Unit>() : builders;
                for(int i=0;i<lenses.Length;i++)
                {
                    var lens=lenses[i];
                    var cost=costs[i];
                    if(cost==null) continue;
                    if(lens!=null)
                    {
                        work.Lenses++;
                        var sight=new MapSight(i==0 ? null : sensors,shared,cost:cost);
                        lens.Ground.Resolve(game,i==0 ? 0 : i-1,i==0,sight,active);
                        work.DisclosureVisits+=lens.Visits;
                        work.AssemblyChecks+=lens.AssemblyChecks;
                        work.KnowledgePages+=lens.Rebuilt;
                        work.PageBytes+=lens.Copied;
                    }
                    work.Surveys+=cost.Surveys;
                    work.GridSites+=cost.GridSites;
                    work.SpecialSites+=cost.SpecialSites;
                    work.ClinicPlans+=cost.ClinicPlans;
                    work.GridRequests+=cost.GridRequests;
                    work.Rooms+=cost.Rooms;
                    work.GuestChecks+=cost.GuestChecks;
                    work.LedgerDepots+=cost.LedgerDepots;
                    work.LoadSlots+=cost.LoadSlots;
                    work.MapRows+=cost.MapRows;
                    work.Projection.Add(cost.Queries);
                    work.SightScratchBytes+=cost.SightBytes;
                    work.BuilderRows+=cost.Builders;
                    work.HostRows+=cost.Hosts;
                    work.ResidentRows+=cost.Residents;
                }
                // Commit only after all worker retries and ground resolution.
                // A throwing constructor leaves every prior dirty bit intact.
                if(version!=hot.ReportVersion || membership!=game.units.MembershipVersion)
                    throw new InvalidOperationException("Actor write during publication.");
                work.ReusedActors=pages.Reused;
                GC.KeepAlive(previous);
                hot.ClearReportDirty();
            }

            internal DuelView View(int pov)
            {
                try { return Materialize(pov); }
                finally { GC.KeepAlive(pages); }
            }

            private DuelView Materialize(int pov)
            {
                int index=RidgeWatch.Index(pov,SeatCount);
                var lens=System.Threading.Volatile.Read(ref lenses[index]);
                if(lens==null)
                {
                    if(facts==null) throw new InvalidOperationException("This perspective was not requested.");
                    lock(lenses)
                    {
                        lens=lenses[index];
                        if(lens==null)
                        {
                            using var eyes=new SwitchSight(this,pov);
                            lens=new Perspective(this,pov,eyes);
                            lock(accounting)
                            {
                                work.Lenses++; work.Surveys++; work.Deferred++;
                                work.SwitchRows+=eyes.Rows;
                                work.SwitchTests+=eyes.Tests;
                                work.DisclosureVisits+=lens.Visits;
                                work.AssemblyChecks+=lens.AssemblyChecks;
                                work.MapRows+=eyes.Cost.MapRows;
                                work.ResidentRows+=eyes.Cost.Residents;
                                work.BuilderRows+=eyes.Cost.Builders;
                                work.SightScratchBytes+=eyes.Cost.SightBytes;
                            }
                            System.Threading.Volatile.Write(ref lenses[index],lens);
                        }
                    }
                }
                var ready=System.Threading.Volatile.Read(ref lens.Opened);
                if(ready!=null) return ready;
                lock(lens)
                {
                    if(lens.Opened!=null) return lens.Opened;
                    int size=lens.Updates;
                    Contact[]? rows=null;
                    int[]? positions=null;
                    try
                    {
                        // Grid edits require the existing writable selection.
                        // Every private lens also projects its own membership.
                        if(pov!=RidgeWatch.All || !ledgers[0].Grid.Matches(default))
                        {
                            rows=size==0 ? Array.Empty<Contact>() : System.Buffers.ArrayPool<Contact>.Shared.Rent(size);
                            if(!lens.Dense)
                                positions=size==0 ? Array.Empty<int>() : System.Buffers.ArrayPool<int>.Shared.Rent(size);
                        }
                        ready=Project(lens,pov,rows,positions,out int stamped,out long probes);
                        lens.Prior=null;
                        lens.Changed=null;
                        lock(accounting)
                        {
                            work.Reports++;
                            work.ForeignRows+=stamped;
                            work.PriorLookups+=probes;
                            if(lens.Dense) work.Dense++;
                            work.SelectionVisits+=size-ready.Selection.DirectMoves+ready.Selection.CarriedRows;
                            work.SelectionPages+=ready.Selection.RebuiltPages;
                            if(ready.Selection.RebuiltPages!=0) work.ReusedSelections+=ready.Selection.RentedPages;
                            work.PageBytes+=ready.Selection.CopiedBytes;
                            if(rows!=null) work.ScratchBytes+=(long)size*(IntPtr.Size+(positions==null ? 0 : sizeof(int)));
                        }
#if CROSSING_CHECKS
                        System.Threading.Interlocked.Increment(ref materialized);
#endif
                        System.Threading.Volatile.Write(ref lens.Opened,ready);
                        return ready;
                    }
                    finally
                    {
                        if(rows!=null && rows.Length!=0) System.Buffers.ArrayPool<Contact>.Shared.Return(rows,true);
                        if(positions!=null && positions.Length!=0) System.Buffers.ArrayPool<int>.Shared.Return(positions,true);
                    }
                }
            }

            private DuelView Project(Perspective lens,int pov,Contact[]? contacts,int[]? positions,
                out int stamped,out long probes)
            {
                bool all=pov==RidgeWatch.All;
                int seat=all ? 0 : pov;
                int dst=0,prefix=0,shift=0;
                stamped=0;
                probes=0;
                for(int p=0;contacts!=null && lens.Updates!=0 && p<pages.Length;p++)
                {
                    var page=pages[p];
                    ulong members=all ? ulong.MaxValue>>(Width-page.Length) : lens.Pages[p].Members;
                    for(ulong mask=lens.Dense ? members : lens.Changed![p];mask!=0;)
                    {
                        int k=Take(ref mask);
                        if(positions!=null) positions[dst]=prefix+Rank(members&((1UL<<k)-1));
                        var source=page[k];
                        if(all || source.Seat==seat)
                        {
                            contacts[dst++]=source;
                            continue;
                        }
                        ref readonly var knowledge=ref lens.Pages[p];
                        ulong bit=1UL<<k;
                        if((knowledge.Foreign&bit)==0)
                            throw new InvalidOperationException("Missing foreign disclosure.");
                        var seen=knowledge.Marks![facts!=null ? k : Rank(knowledge.Foreign&(bit-1))];
                        Contact? prior=null;
                        if(lens.Prior!=null)
                        {
                            int expected=positions?[dst]??dst+shift;
                            if((uint)expected<(uint)lens.Prior.Count)
                            {
                                probes++;
                                prior=lens.Prior.At(expected);
                            }
                            if(prior?.Id!=source.Id && lens.Dense)
                            {
                                // A dense change may have added or removed
                                // contacts anywhere. Only ask this audience's
                                // own index and validate body plus cue below.
                                int at=lens.Prior.Position(source.Id);
                                if(at>=0)
                                {
                                    shift=at-dst;
                                    probes++;
                                    prior=lens.Prior.At(at);
                                }
                                else prior=null;
                            }
                        }
                        var visible=lens.Assemblies!=null && lens.Assemblies.TryGetValue(source.Id,out var assembly)
                            ? assembly : source.Visible;
                        var foreign=source.Foreign(visible,prior,seen.Serial,seen.Since,seen.After);
                        if(foreign!=prior) stamped++;
                        contacts[dst++]=foreign;
                    }
                    prefix+=Rank(members);
                }
                if(contacts==null ? !all : dst!=lens.Updates)
                    throw new InvalidOperationException("Inconsistent perspective membership.");
                var report=ledgers[seat].Open(clock,all);
                // Transfer the mask exactly once under the lens lock. A
                // failing attempt may have added ordinary edits to it. A
                // retry instead compares the original, untouched dirty set.
                var moves=lens.Moves;
                lens.Moves=null;
                var selection=contacts==null
                    ? new DuelView.ContactRows(lens.Prior,pages,lens.Count,lens.SameMembership,lens.Changed,lens.Updates,moves)
                    : new DuelView.ContactRows(contacts,dst);
#if CROSSING_CHECKS
                if(moves!=null && RejectMovement) throw new InvalidOperationException("Interrupted Full handoff.");
#endif
                report.Select(selection);
                if(contacts!=null) report.RedactTargets(true,lens.SameMembership ? lens.Prior : null);
                lens.Ground.Apply(report,clock);
                ledgers[seat].Grid.Apply(report,true);
                report.Exploration=lens.Exploration;
                report.Events=lens.Events;
                report.EventSerial=lens.Serial;
                if(all) report.EffectsThrough=0;
#if CROSSING_CHECKS
                report.ProjectionWork=(all ? presentations : 0,all ? privateRows : 0,stamped);
#endif
                report.Publish(contacts==null ? selection :
                    new DuelView.ContactRows(lens.Prior,selection,lens.Count,seat,positions,dst),
                    identity,transport ? Number : 0);
                return report;
            }
        }

        partial void CountDirectReport();

        private DuelView RidgeView(int seat,bool all=false,bool watch=false)
        {
            CountDirectReport();
            bool opening=layout.FreePlacement && !AllActiveSeatsReady && !all;
            var sensors=all || opening ? null : PublicationSensors(seat);
            using var queryStorage=new RidgeCapacity.Scratch<uint>(sensors?.Words ?? 0);
            var sight=new MapSight(sensors,queryStorage.Items);
            Contact[] contacts;
            int count=units.Count;
            if(all)
            {
                contacts=new Contact[units.Count];
                for(int i=0;i<contacts.Length;++i) contacts[i]=DescribeActor(units[i],units[i].Seat);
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
                    if(opening && u.Seat!=seat || !Disclosed(seat,u,sight,i)) continue;
                    active[i>>5]|=1u<<(i&31);
                    count++;
                }
                contacts=count==0 ? Array.Empty<Contact>() : new Contact[count];
                int dst=0;
                for(int k=0;k<active.Length;k++)
                {
                    uint bits=active[k];
                    while(bits!=0)
                    {
                        int i=(k<<5)+RidgeBits.TakeBit(ref bits);
                        contacts[dst]=DescribeActor(units[i],seat);
                        dst++;
                    }
                }
            }
            var clock=new WorldClock(this);
            var ledger=new SeatLedger(this,seat,listen:!all);
            var report=ledger.Open(clock,all);
            report.Select(new DuelView.ContactRows(contacts,count));
            report.RedactTargets();
            var ground=new GroundSurvey(this,seat,all,opening,sight);
            ground.Resolve(this,seat,all,sight,units,report);
            ground.Apply(report,clock);
            ledger.Grid.Apply(report,false);
            if(!all && !watch) report.Events=RidgeEvents(seat);
            return report;
        }
    }
}
