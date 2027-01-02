#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    // Standing orders belong to a seat, not to the lobby rules or an AI.
    // Producers can also have a fire policy and an independent rally.
    public enum FirePolicy : byte { Free, ArmedOnly, Hold }
    public enum Duty : byte { Off, Alloy, Rare, Service, ReturnOnContact }
    public enum Standby : byte { Ready, Enough, Paid, Study, Capacity, Budget,
        NoWork, NoReceiver, Unsafe, NoLane, Research, Carrying, Returning, Stalled, EscortEnded }

    public static class RidgeStanding
    {
        public const int ReserveMax = 10000, ReserveStep = 10;
        public const Maneuver Last = Maneuver.Operate;
        // These legs have a stable actor and either a fixed point or a
        // persistent ID. Never queue a contextual click for later resolution.
        public static bool Queueable(Maneuver action) => action is Maneuver.March or Maneuver.Attack or
            Maneuver.Gather or Maneuver.Repair or Maneuver.Escort or Maneuver.Resupply;
        public static bool Producer(Hull h) => RidgeDesigns.Roles.Has(h, RidgeDesigns.Role.WorkerProducer);
        internal static bool ReceivingYard(Hull kind,int ticks,int health) =>
            ticks==0 && health>0 && Producer(kind);
        public static bool Armed(Hull h) => RidgeDesigns.Roles.Has(h, RidgeDesigns.Role.Armed);
        internal static bool ArmedThreat(bool hostile,RidgeConfig config,Hull kind,int health,int buildTicks) =>
            hostile && health>0 && buildTicks==0 && config.Damage(kind)>0;
        public static bool Recruit(Hull h) => RidgeDesigns.Roles.Has(h, RidgeDesigns.Role.Recruit);
        public static bool Valid(Maneuver op,int id,int x,int y) => op switch
        {
            Maneuver.Escort => id>0 && x>0 && id!=x && y==0,
            Maneuver.Breach or Maneuver.Engineer => id>0 && (uint)x<RidgeMap.MaxPassages && y==0,
            Maneuver.SiteBridge => id>0 && (uint)x<RidgeMap.MaxPassages && y>=RidgeMap.LowestY && y<=RidgeLayout.MaxY,
            Maneuver.Operate => id>0 && x>(int)FieldOp.None && x<=(int)FieldOp.StandDown && y>=0,
            Maneuver.Land or Maneuver.Face => id>0 && Point(x,y),
            _ when RidgeSiting.IsPlacement(op) => id>0 && Point(x,y),
            Maneuver.SiteWorks => id>=0 && Point(x,y),
            Maneuver.FoundHome => id==0 && Point(x,y),
            Maneuver.ResumeSite => id>0 && x>0 && x!=id && y==0,
            Maneuver.Signal => id>0 && (uint)x<=1 && y==0,
            Maneuver.ClearSite => id>0 && (uint)x<RidgeFeature.Limit && y==0,
            Maneuver.Found => y==0 && ((WorksAction)x switch
            {
                WorksAction.Commission or WorksAction.Cancel or WorksAction.Reverse => id==0,
                WorksAction.TravelOrBuild => id>=0,
                WorksAction.Rebuild or WorksAction.Attack or WorksAction.Harvest => id>0,
                _ => false
            }),
            Maneuver.Recover => id>0 && x>0 && (uint)y<=1,
            Maneuver.CancelJob or Maneuver.Resupply => id>0 && x>0 && y==0,
            Maneuver.Grid => y==0 && (id==0 ? RidgeGrid.Valid(x) : id>0 && RidgeGrid.ValidMode(x)),
            Maneuver.Shelter => id>0 && x>0 && id!=x && y==0,
            Maneuver.HoldPost => id>0 && (uint)x<=1 && y==0,
            Maneuver.Evacuate => id>0 && x>=0 && y==0,
            Maneuver.Reserve => id==0 && (uint)x<=ReserveMax && (uint)y<=ReserveMax,
            Maneuver.Stance => id>0 && (uint)x<=(int)FirePolicy.Hold && y==0,
            Maneuver.Duty => id>0 && (uint)x<=(int)Duty.ReturnOnContact && y==0,
            Maneuver.Maintain => id>0 && (uint)x<=(int)Hull.Scout && Recruit((Hull)x) && (uint)y<=RidgeCapacity.Mobile,
            Maneuver.RallyNode => id>0 && (uint)x<RidgeLayout.MaxSites && y==0,
            _=> false
        };
        private static bool Point(int x,int y) => x>=RidgeLayout.MinX && x<=RidgeLayout.MaxX &&
            y>=RidgeMap.LowestY && y<=RidgeLayout.MaxY;
        private static bool ValidDuty(Hull kind,Duty job) => job==Duty.Off ||
            (kind==Hull.Worker && (job==Duty.Alloy || job==Duty.Rare || job==Duty.Service)) ||
            (kind==Hull.Scout && job==Duty.ReturnOnContact);

        // Checkpoints and private packets carry the same role restrictions.
        // Activity, standing policy and waiting reason vary independently.
        internal static bool ValidAssignment(Hull kind,Work state,FirePolicy fire,Duty duty,Standby standby) =>
            state<=Work.Land && (state is not (Work.Commission or Work.Fell) || kind==Hull.Worker) &&
            (state!=Work.Land || kind==Hull.Ferry) &&
            fire<=FirePolicy.Hold && (fire==FirePolicy.Free || Armed(kind)) &&
            ValidDuty(kind,duty) && standby<=Standby.EscortEnded &&
            (standby!=Standby.EscortEnded || kind==Hull.Patrol);

        // A repeated non-service duty is a no-op. Service resets the work post.
        internal static bool CanSetDuty(Hull kind,Duty current,int cargo,int ammo,Duty job) =>
            (kind==Hull.Worker || kind==Hull.Scout) && ValidDuty(kind,job) &&
            (job==current && job!=Duty.Service || (job!=Duty.Service || cargo==0) &&
                (ammo==0 || job is not (Duty.Alloy or Duty.Rare)));

        public static bool CanSetDuty(DuelView view,Contact actor,Duty job) =>
            !view.IsAllSeatsObserver && view.InPlay(view.Seat) && actor.Seat==view.Seat &&
            actor.Health>0 && actor.BuildTicks==0 && ReferenceEquals(view.ReportedContact(actor.Id),actor) &&
            CanSetDuty(actor.Kind,actor.Duty,actor.Cargo,actor.AmmoPack,job);

        // Survey amounts are raw units. A dated inland measurement can
        // guide the next trip. Exposed shores require a current reading.
        // No layout reservation, sponsor or bank confers a mining right.
        public static string SupplyReason(DuelView view,int id)
        {
            if(view.IsAllSeatsObserver || !view.InPlay(view.Seat)) return "Bring this deposit into sight.";
            return SupplyReason(view.Layout,id,Duel.SeamObservation.From(view,id));
        }

        // Read the actor and the deposit from one immutable seat cut. A
        // later report (including a new command in the same tick) can
        // replace either. A preview never holds a work face or ore.
        public static string WorkerGatherEligibility(DuelView view,Contact worker,int id)
        {
            if(view.IsAllSeatsObserver || !view.InPlay(view.Seat) || worker.Seat!=view.Seat ||
                worker.Kind!=Hull.Worker || worker.Health<=0 || worker.BuildTicks!=0 ||
                !ReferenceEquals(view.ReportedContact(worker.Id),worker)) return "Select your worker.";
            var reading=Duel.SeamObservation.From(view,id);
            if(!reading.Known) return "Bring this deposit into sight.";
            return WorkerGatherEligibility(view.Layout,id,reading,worker.Cargo,worker.AmmoPack);
        }

        internal static string WorkerGatherEligibility(RidgeMap map,int id,Duel.SeamObservation reading,
            int cargo,int ammunition) => ammunition>0 ? "Deliver or return ammunition first." :
            SupplyReason(map,id,reading,cargo>0);

        internal static string SupplyReason(RidgeMap map,int id,Duel.SeamObservation reading,bool loaded=false)
        {
            if((uint)id>=map.DrySites || reading.Node!=id) return "Bring this deposit into sight.";
            if(reading.Amount<0) return "Move closer to survey this deposit.";
            if(!loaded && map.CoastNode(id) && !reading.Observed) return "Bring this deposit into sight.";
            if(reading.Amount==0 && !loaded)
                return reading.Observed ? "Deposit exhausted." : "Last survey was empty. Scout again.";
            return "";
        }

        // Preserve the route for the actor. A graph corner can make the
        // closest point on paper the longest trip on this seat's survey.
        internal static double RouteLength(double x,double y,Stack<(int X,int Y)> path)
        {
            double length=0;
            foreach(var p in path)
            {
                double dx=p.X-x,dy=p.Y-y;
                length+=Math.Sqrt(dx*dx+dy*dy);
                x=p.X; y=p.Y;
            }
            return length;
        }

        public static string Reason(Standby state) => state switch
        {
            Standby.Enough => "Target met incl. paid orders",
            Standby.Paid => "Waiting for paid queue",
            Standby.Study => "Research in progress",
            Standby.Capacity => "Crew limit reached",
            Standby.Budget => "Waiting for stock above reserve",
            Standby.NoWork => "No eligible work in sight",
            Standby.NoReceiver => "Needs a working drop-off",
            Standby.Unsafe => "Route unsafe or out of sight",
            Standby.NoLane => "No open work lane",
            Standby.Research => "Check unlock or producer",
            Standby.Carrying => "Deliver cargo first",
            Standby.Returning => "Contact · returning to post",
            Standby.Stalled => "Path blocked · check route",
            Standby.EscortEnded => RidgeOrderResult.Describe(RidgeReason.EscortEnded).Status,
            _ => "Active"
        };

        // DL18 shares Unsafe across several conditions. Describe the current
        // seat report, never an unreported path, weapon profile or past cause.
        public static (string Status,string Hint) Support(DuelView view,Contact u)
        {
            if(u.Seat!=view.Seat) return ("","");
            if(u.Kind!=Hull.Patrol)
            {
                if(u.State==Work.Blocked && u.Queued>0) return ("Queue held · clear the exit","");
                if(u.Standby==Standby.NoReceiver)
                    return (u.Kind==Hull.Skimmer ? "No usable berth · check docks" :
                        u.Duty==Duty.Service ? "No supply point · check HQ or depot" :
                        u.Kind==Hull.Worker ? "No safe drop-off · check HQ or depot" : "Producer unavailable · check site","");
                return (Reason(u.Standby),"");
            }
            if(u.RouteHeld)
                return ("Route held · K for crossings","Check spans with K. Choose\na new move on clear ground.");
            if(u.Standby==Standby.NoWork)
                return RidgeOrderResult.Describe(u.Orders.Length==0 ? RidgeReason.QueueEnded : RidgeReason.Target);
            if(u.Standby==Standby.EscortEnded)
                return RidgeOrderResult.Describe(RidgeReason.EscortEnded);
            if(u.EscortId<=0) return (Reason(u.Standby),"");
            string name=$"Escort #{u.EscortId}";
            const string move="Move guard to clear ground.\nReassign Escort in sight.";
            if(u.Standby==Standby.NoLane) return (name+" · no clear lane",move);
            if(u.Standby==Standby.Stalled) return (name+" · path blocked",move);
            if(u.Standby!=Standby.Unsafe) return (name+" active","");

            Contact? ally=null;
            foreach(var c in view.Units)
                if(c.Seat==view.Seat && c.Id==u.EscortId && c.Health>0) { ally=c; break; }
            if(ally==null) return (name+" · ally unavailable","Check your guard and ally.\nChoose Escort to reassign.");

            bool InSight(Contact a,Contact b,int distance)
            {
                long dx=a.X-b.X, dy=a.Y-b.Y;
                return dx*dx+dy*dy<=(long)distance*distance && view.Layout.FireLine(a.X,a.Y,b.X,b.Y);
            }
            // FollowEscort uses personal level sight, even with fog disabled.
            if(!InSight(u,ally,RidgeAdvance.Sight(view,u.Kind)))
                return (name+" · no direct sight",move);
            bool nearby=false;
            foreach(var enemy in view.Units)
            {
                if(!ArmedThreat(view.Hostile(enemy.Seat),view.Config,enemy.Kind,enemy.Health,enemy.BuildTicks)) continue;
                if(enemy.FiringAt==u.Id || enemy.FiringAt==ally.Id)
                    return (name+" · enemy aiming","Check fire orders or cover.\nA move order ends Escort.");
                // The public range is only a proximity cue. It cannot prove
                // that a visible gun can fire or was the reason for the stop.
                int range=view.Config.Reach(enemy.Kind);
                nearby|=InSight(enemy,u,range) || InSight(enemy,ally,range);
            }
            if(nearby) return (name+" · armed enemy nearby","Check the route and cover.\nA move order ends Escort.");
            return (name+" · route unverified","Scout the route. A manual\nmove ends Escort.");
        }
    }

    public sealed partial class Duel
    {
        private readonly int[] keepAlloy, keepRare;

        private bool StandingOrder(Unit u,Directive o)
        {
            if(!RidgeStanding.Valid(o.Action,u.Id,o.X,o.Y)) return false;
            switch(o.Action)
            {
                case Maneuver.Stance:
                    if(!RidgeStanding.Armed(u.Kind)) return false;
                    u.Fire=(FirePolicy)o.X;
                    return true;
                case Maneuver.Maintain:
                    if(!RidgeStanding.Producer(u.Kind) || o.Y>0 && (o.Y>Config.Capacity ||
                        !RidgeAdvance.Train(Config,study[u.Seat].Siege,u.Kind,(Hull)o.X))) return false;
                    u.Maintain=o.Y;
                    u.Product=o.Y>0 ? (Hull)o.X : default;
                    break;
                case Maneuver.RallyNode:
                    if(!RidgeStanding.Producer(u.Kind) || !SupplyKnown(u.Seat,o.X)) return false;
                    u.RallyNode=o.X;
                    u.HasRally=false;
                    u.RallyX=u.RallyY=0;
                    return true;
                case Maneuver.Duty:
                    Duty job=(Duty)o.X;
                    if(!RidgeStanding.CanSetDuty(u.Kind,u.Duty,u.Cargo,u.AmmoPack,job)) return false;
                    if(job==u.Duty && job!=Duty.Service) return true;
                    // A carried load is never sold or dropped by a reassignment.
                    // Allow the current haul to finish before changing its source.
                    if(u.Kind==Hull.Worker)
                    {
                        bool same=u.NodeId>=0 && (job==Duty.Alloy || job==Duty.Rare) &&
                            RidgeLayout.IsRare(layout.Site(u.NodeId).Type)==(job==Duty.Rare);
                        if(!same && (u.Cargo==0 || job==Duty.Off))
                        {
                            RidgeStop(u);
                            ReleaseTask(u);
                        }
                    }
                    u.Duty=job;
                    u.PostX=u.MapX; u.PostY=u.MapY;
                    break;
                default: return false;
            }
            u.Standby=Standby.Ready;
            u.CheckAt=0;
            return true;
        }

        // All producers count the same live and paid units, including the
        // tail of a queue. RidgeEnqueue commits at most one payment.
        private Standby MaintainStrength(Unit p,ref int prepared)
        {
            // No crew enters, leaves or changes kind during Standing.
            // Commit successful tickets in roster order and use the live
            // budget for every purchase. The next pass starts without a cut.
            int seat=p.Seat;
            ref var roster=ref units.ForSeat(seat).Standing;
            int bit=1<<seat;
            if((prepared&bit)==0)
            {
                roster=Recruitment(seat);
                prepared|=bit;
#if CROSSING_CHECKS
                dueWork.StrengthBuilds++;
#endif
            }
            if(roster.Strength(p.Product)>=p.Maintain) return Standby.Enough;
            if(p.Training.Count>0) return p.State==Work.Blocked ? Standby.Stalled : Standby.Paid;
            roster.Plan(stock[seat],rare[seat],study[seat].Site);
            var status=RidgeEnqueue(p,p.Product,0,roster,out _,keepAlloy[seat],keepRare[seat]);
            if(status==Standby.Paid) roster.AddJob(p.Product);
            return status;
        }

        // Settling a load must not disclose that somebody else took the
        // last unit while this hauler was away. Skip sight work on full seams.
        private bool SeamExhausted(int seat,int node) => remaining[node]==0 &&
            ReportedReading(seat,node,false,false,default) is { Observed:true, Amount:0 };

        private bool SupplyKnown(int seat,int id,Unit? worker=null)
        {
            if(!InPlay(seat) || (uint)id>=layout.DrySites || !layout.Active(Config,id)) return false;
            var reading=ReportedReading(seat,id,layout.FreePlacement && !AllActiveSeatsReady,false,default);
            return worker==null ?
                RidgeStanding.SupplyReason(layout,id,reading).Length==0 :
                worker.Seat==seat && worker.Kind==Hull.Worker && worker.Health>0 && worker.BuildTicks==0 &&
                RidgeStanding.WorkerGatherEligibility(layout,id,reading,worker.Cargo,worker.AmmoPack).Length==0;
        }

        // Final observation usually left this exact cut for standing orders.
        // During commands and work, index a cold cut only if a second request
        // arrives before the roster, pose or eligibility changes. Other passes
        // may own bookings, collision rows or a live volley.
        private SensorStamp pendingThreat;
        private CandidateGrid? ThreatIndex()
        {
            if(Phase is not (RidgePhase.Standing or RidgePhase.Command or RidgePhase.Work) ||
                !AllActiveSeatsReady || units.Count<CandidateGrid.MinRoster ||
                !FitsCandidateGrid(units.Count) || candidates?.Sensors==false) return null;
            if(candidates!=null && candidates.SharedOrigins(this)) return candidates;
            if(Phase!=RidgePhase.Standing && !pendingThreat.Matches(this))
            {
                pendingThreat=new SensorStamp(this);
                return null;
            }
            var index=candidates??=new CandidateGrid();
            index.BuildSensors(this,null);
            return index;
        }

        // A weapon may reach the route from a rotated face. Project every
        // public hull on this map's scale, independent of private actor tuning.
        private RidgeConfig? threatRules;
        private int threatRadius;
        private int ThreatRadius()
        {
            if(threatRules==Config) return threatRadius;
            threatRadius=0;
            for(Hull h=Hull.Base;h<=RidgeDesigns.Last;h++)
                if(Config.Damage(h)>0)
                    threatRadius=Math.Max(threatRadius,Config.Reach(h)+RidgeBody.Bound(h,Scale));
            threatRules=Config;
            return threatRadius;
        }

        partial void CountThreatCandidate();
        private bool Threat(int seat,int x,int y)
        {
            var index=ThreatIndex();
            using var origins=new RidgeCapacity.Scratch<uint>(index?.Words ?? 0);
            return Threat(seat,x,y,new MapSight(index,origins.Items));
        }

        private bool Threat(int seat,int x,int y,MapSight eyes)
        {
            // Local disclosure can issue another query on the same grid.
            // Keep its caller-owned rows separate from the weapon selection.
            var index=eyes.Grid;
            var scan=new CandidateRows(default,units.Count);
            if(index!=null)
            {
                var rows=index.Selection();
                index.Targets(rows,x,y,ThreatRadius());
                scan=new CandidateRows(rows,units.Count,index.ExcludeNonHostile(seat));
            }
            for(int i=scan.Next();i>=0;i=scan.Next())
            {
                CountThreatCandidate();
                var enemy=units[i];
                // Share industrial routes' eligibility for hostile weapons.
                // A stray shot can still strike an ally in the flight sweep.
                // Never consult private tuning, aim or undisclosed shots here.
                if(!WeaponEligible(seat,enemy)) continue;
                int reach=Config.Reach(enemy.Kind);
                int bound=reach+RidgeBody.Bound(enemy.Kind,Scale);
                if(Math.Abs(enemy.MapX-x)>bound || Math.Abs(enemy.MapY-y)>bound ||
                    !Disclosed(seat,enemy,eyes)) continue;
                if(CombatBody(enemy).To(RidgeBody.Point(x,y)).Within(TravelFor(seat),reach)) return true;
            }
            return false;
        }

        // Knowledge is current seat sight, never another player's targets,
        // the private opening draw or an omniscient traffic graph.
        private bool SafeTrip(Unit u,Stack<(int X,int Y)>? path) => SafeTrip(u,path,u.MapX,u.MapY);
        private bool SafeTrip(Unit u,Stack<(int X,int Y)>? path,int x,int y) =>
            path!=null && SafeTrip(u,(RouteSteps)path,x,y);
        private bool SafeTrip(Unit u,RouteSteps path,int x,int y)
        {
            var index=ThreatIndex();
            using var origins=new RidgeCapacity.Scratch<uint>(index?.Words ?? 0);
            var eyes=new MapSight(index,origins.Items);
            if(Threat(u.Seat,x,y,eyes)) return false;
            var map=PassagePlan(u.Seat,x,y);
            foreach(var point in path)
            {
                if(RidgeStats.Marine(u.Kind)
                    ? !RidgeFleet.Clear(map,u.Seat,x,y,point.X,point.Y)
                    : !map.Clear(x,y,point.X,point.Y)) return false;
                long dx=point.X-x,dy=point.Y-y;
                int n=1+(int)(Math.Max(Math.Abs(dx),Math.Abs(dy))/WalkerGap);
                for(int k=1;k<=n;k++)
                {
                    int a=x+(int)(dx*k/n), b=y+(int)(dy*k/n);
                    if(!SeesPoint(u.Seat,a,b,eyes) || Threat(u.Seat,a,b,eyes)) return false;
                }
                x=point.X; y=point.Y;
            }
            return true;
        }

        private Standby SeekSupply(Unit worker,int preferred=-1)
        {
            // Resume a stopped haul even when its source has since closed.
            // Reserve a receiving lane independent of new extraction.
            if(worker.Cargo>0 && (worker.LoadNode>=0 || layout.FreePlacement))
            {
                // An interrupted final load owes no further pickup. If the
                // source has closed or all lanes are claimed, reserve only
                // the receiving terminal and let the next duty poll replan.
                int node=worker.LoadNode>=0 ? worker.LoadNode : RidgeLayout.HomeNode(homePads[worker.Seat]);
                var source=layout.Site(node);
                // A recovered load uses the home node to identify its return.
                // Stopping the worker releases its orders, not its scrap tag.
                bool resume=!layout.FreePlacement || worker.Scrap==0 && worker.LoadNode>=0 &&
                    SupplyKnown(worker.Seat,node) &&
                    RidgeVisible(worker.Seat,source.X,source.Y) &&
                    RidgeLayout.IsRare(source.Type)==(worker.Duty==Duty.Rare);
                int lane=resume ? RidgeLane(worker,node) : -1;
                if(lane<0 && !layout.FreePlacement) return Standby.NoLane;
                worker.DropOnly=lane<0;
                worker.NodeId=node;
                worker.Slot=lane;
                RidgeReturn(worker);
                return worker.Standby;
            }
            bool rareOre=worker.Duty==Duty.Rare;
            int choice=-1;
            double best=double.MaxValue;
            var held=Standby.NoWork;
            for(int id=0;id<layout.DrySites;id++)
            {
                if(!SupplyKnown(worker.Seat,id,worker)) continue;
                var p=layout.Site(id);
                if(RidgeLayout.IsRare(p.Type)!=rareOre || !RidgeVisible(worker.Seat,p.X,p.Y)) continue;
                int slot=RidgeLane(worker,id);
                if(slot<0) { held=Standby.NoLane; continue; }
                var point=layout.PickupAt(id,slot);
                if(layout.FreePlacement)
                {
                    // A rally is an explicit preference, never permission to
                    // cross an unobserved approach or use a hidden receiver.
                    if(id!=preferred && Distance2(worker,point.X,point.Y)>=best*best) continue;
                    var leg=FieldRoute(worker,point.X,point.Y);
                    if(!SafeTrip(worker,leg)) { held=Standby.Unsafe; continue; }
                    double outward=RidgeStanding.RouteLength(worker.X,worker.Y,leg!);
                    if(id!=preferred && outward>=best) continue;
                    if(!TryReceiver(worker,id,slot,point.X,point.Y,out _,out _,out _,out double inward))
                    { held=Standby.NoReceiver; continue; }
                    if(id==preferred) { choice=id; break; }
                    if(outward+inward<best) { best=outward+inward; choice=id; }
                    continue;
                }
                double cost=id==preferred ? -1 : Distance2(worker,point.X,point.Y);
                if(cost>=best) continue;
                if(!SafeTrip(worker,FieldRoute(worker,point.X,point.Y))) { held=Standby.Unsafe; continue; }
                bool receiver=false;
                foreach(var home in units)
                {
                    if(!CanReceiveSeam(worker,home)) continue;
                    var dest=layout.DeliveryAt(home.Pad,slot,layout.NorthFace(home.Pad,id));
                    if(SafeTripFrom(worker,point,dest)) { receiver=true; break; }
                }
                if(!receiver) { held=Standby.NoReceiver; continue; }
                best=cost;choice=id;
            }
            return choice<0 ? held : RidgeGather(worker,choice) ? Standby.Ready : Standby.NoLane;
        }

        private bool SafeTripFrom(Unit u,(int X,int Y) here,(int X,int Y) goal)
        {
            // Both sites belong to the worker's own bank.
            var path=PassagePlan(u.Seat,here.X,here.Y).Route(here.X,here.Y,goal.X,goal.Y,game:this);
            if(path==null) return false;
            return SafeTrip(u,path,here.X,here.Y);
        }

        private Standby SeekService(Unit worker, ServiceJobs jobs)
        {
            int radius=FieldSight(worker);
            int bestId=-1;
            double best=double.MaxValue;
            var supply=SeekResupply(worker,jobs,radius);
            if(supply==Standby.Ready) return Standby.Ready;
            Standby held=supply??Standby.NoWork;
            var scan=jobs.NearbyDamage(this,worker,radius);
            for(int i=scan.Next();i>=0;i=scan.Next())
            {
                CountServiceCandidate();
                var target=jobs.Damaged[i];
                if(!Repairable(worker,target) || Distance2(target,worker.PostX,worker.PostY)>(long)radius*radius) continue;
                if(jobs.Repairs.Contains(target.Id)) continue;
                double d=Distance2(worker,target.X,target.Y);
                if(d>=best) continue;
                if(jobs.Unsafe(this,target)) { held=Standby.Unsafe;continue; }
                best=d; bestId=target.Id;
            }
            if(bestId<0) return held;
            if(stock[worker.Seat]-Config.RepairCost<keepAlloy[worker.Seat]) return Standby.Budget;
            if(!RidgeRepair(worker,bestId,jobs)) return Standby.NoLane;
            return Standby.Ready;
        }

        private void StandingStep()
        {
            ServiceJobs? jobs=null;
            int prepared=0;
            var posts=dueWork.Select(this,RidgePhase.Standing);
            for(int i=posts.Next();i>=0;i=posts.Next())
            {
                DueVisit(RidgePhase.Standing);
                var u=units[i];
                if(u.BuildTicks>0 || u.Health<=0 || (u.Duty==Duty.Off && u.Maintain==0) || Tick<u.CheckAt) continue;
                u.CheckAt=Tick+Math.Max(1,Rate/2);
                if(u.Duty!=Duty.Service || u.Maintain>0) jobs?.ForgetDanger();
                if(u.Maintain>0) { u.Standby=MaintainStrength(u,ref prepared); continue; }
                if(u.Duty==Duty.ReturnOnContact)
                {
                    if(u.Standby==Standby.Returning && u.Path?.Count>0) continue;
                    if(Threat(u.Seat,u.MapX,u.MapY))
                    {
                        if(RidgeRoute(u,u.PostX,u.PostY))
                        {
                            u.Standby=Standby.Returning;
                            u.State=Work.Move;
                        }
                        else { RidgeStop(u);u.State=Work.Idle;u.Standby=Standby.Unsafe; }
                    }
                    else u.Standby=Standby.Ready;
                    continue;
                }
                if(u.Path?.Count>0 && !SafeTrip(u,u.Path))
                {
                    RidgeStop(u);
                    if(u.Returning && u.Cargo>0) RidgeReturn(u);
                    else
                    {
                        // A released claim is immediately available to later
                        // workers. Rebuild lazily, including prior assignments.
                        if(u.RepairId>=0 || u.ResupplyId>0) jobs=null;
                        ReleaseTask(u);
                        u.Standby=Standby.Unsafe;
                    }
                    continue;
                }
                if(u.RepairId>=0 || u.ResupplyId>0 || u.NodeId>=0)
                {
                    if(!u.Returning || u.Receiver>=0)
                        u.Standby=u.Stalled>Rate*2 ? Standby.Stalled : Standby.Ready;
                    continue;
                }
                if(u.Duty!=Duty.Service) { u.Standby=SeekSupply(u); continue; }
                jobs??=new ServiceJobs(this);
                u.Standby=SeekService(u,jobs);
                jobs.Claim(u);
            }
        }
    }
}
