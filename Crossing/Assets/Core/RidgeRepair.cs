#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        private static bool NeedsService(Unit u) =>
            u.Health<u.Maximum || u.Detail.DamagedBraces!=GuardBrace.None;

        // One completed mechanical interval pays for one support or one
        // ordinary hull patch. Port precedes starboard when both are down.
        // Treatment can restore health and crew, never a structural brace.
        private void FinishService(Unit worker,Unit target,RidgeConfig terms,bool mechanical,bool credit)
        {
            var detail=target.Detail;
            var brace=GuardBrace.None;
            int restored=0;
            if(mechanical && detail.DamagedBraces!=GuardBrace.None)
            {
                if(!RidgeCombatProfile.BraceService(worker.Kind))
                    throw new InvalidOperationException("This service cannot refit a Guard.");
                brace=(detail.DamagedBraces&GuardBrace.Port)!=0 ? GuardBrace.Port : GuardBrace.Starboard;
                detail.DamagedBraces&=~brace;
                target.Detail=detail;
            }
            else
            {
                restored=Math.Min(terms.RepairAmount,target.Maximum-target.Health);
                if(restored<=0) throw new InvalidOperationException("Empty repair interval.");
                target.Health+=restored;
                if(RidgeStats.Mobile(target.Kind)) CrewRepair(target);
            }
            if(credit) RidgeCredit(worker);
            RidgeServiceEvent(worker,target,restored,brace);
        }

        // Idle hulls can defend themselves. Explicit orders take precedence
        // over a repair. A completed works can keep producing throughout.
        private static bool Repairable(Unit worker, Unit target) =>
            worker != target && worker.Seat == target.Seat && target.BuildTicks == 0 &&
            target.Health > 0 && NeedsService(target) &&
            (!RidgeStats.Mobile(target.Kind) ||
                (target.State == Work.Idle && !(target.Path?.Count > 0)));

        // Keep storage across polls, never a claim or a service decision.
        // A single request uses the ordered list. On a repeat, index the
        // same list in its original order for exact distance and tie tests.
        private CandidateGrid? repairCells,ammunitionCells;
        private struct ServiceSearch
        {
            private bool queried;
            private CandidateGrid? grid;

            internal CandidateRows Nearby(Duel game,List<Unit> list,Unit worker,int radius,ref CandidateGrid? storage)
            {
                if(!queried || list.Count<CandidateGrid.MinRoster || !FitsCandidateGrid(list.Count) ||
                    !game.layout.WorldScale)
                {
                    queried=true;
                    return new CandidateRows(default,list.Count);
                }
                if(grid==null)
                {
                    grid=storage??=new CandidateGrid();
                    grid.BuildPoints(game,list);
                }
                var rows=grid.Selection();
                grid.Targets(rows,worker.PostX,worker.PostY,radius);
                return new CandidateRows(rows,list.Count);
            }
        }

        // Standing orders run in roster order. Work, movement, combat and
        // production have separate phases. During this pass health, rounds,
        // positions and membership are fixed, but paths and claims can change.
        // Keep the cheap, stable filters here and test live eligibility below.
        private sealed class ServiceJobs
        {
            internal readonly List<Unit> Damaged = new(), Guns = new();
            internal readonly HashSet<int> Repairs = new(), Deliveries = new(), Pickups = new();
            private readonly Dictionary<int, bool> danger = new();
            private ServiceSearch damage,ammunition;

            internal CandidateRows NearbyDamage(Duel game,Unit worker,int radius) =>
                damage.Nearby(game,Damaged,worker,radius,ref game.repairCells);
            internal CandidateRows NearbyGuns(Duel game,Unit worker,int radius) =>
                ammunition.Nearby(game,Guns,worker,radius,ref game.ammunitionCells);

            internal ServiceJobs(Duel game)
            {
                foreach (var u in game.units)
                {
                    game.CountServiceRow(true);
                    Claim(u);
                    if (u.Health <= 0) continue;
                    if (u.BuildTicks == 0 && NeedsService(u)) Damaged.Add(u);
                    if (u.Kind == Hull.Heavy && u.Rounds * 2 <= game.Config.Magazine) Guns.Add(u);
                }
            }

            internal void Claim(Unit u)
            {
                if (u.RepairId >= 0) Repairs.Add(u.RepairId);
                if (u.ResupplyId <= 0) return;
                Deliveries.Add(u.ResupplyId);
                if (u.Receiver > 0 && u.Escrow == 0) Pickups.Add(u.Receiver);
            }

            // A worker's own target and source have the worker's seat. Only
            // share checks between service dispatches. A scout starting a
            // return trip, for example, can change detection without moving.
            internal void ForgetDanger() => danger.Clear();

            internal bool Unsafe(Duel game, Unit target)
            {
                if (!danger.TryGetValue(target.Id, out bool value))
                {
                    game.CountServiceRow(false);
                    value = game.Threat(target.Seat, target.MapX, target.MapY);
                    danger.Add(target.Id, value);
                }
                return value;
            }
        }

        partial void CountServiceRow(bool roster);
        partial void CountServiceCandidate();

        // A hash collision only adds an exact, same-seat check. Decisions
        // made in standing-order sequence still use their phase's claims.
        private struct ServiceCandidates
        {
            private readonly ActorRoster? fallback;
            private readonly int seat;
            private int next;
            private LaneReservations.Candidates rows;

            internal ServiceCandidates(Duel game,int seat,int target)
            {
                var lanes=game.PreparedLanes(service:true);
                fallback=lanes==null ? game.units : null;
                rows=lanes?.Service(seat,target) ?? default;
                this.seat=seat;
                next=0;
            }

            internal Unit? Next()
            {
                if(fallback==null) return rows.Next();
                while(next<fallback.Count)
                {
                    var actor=fallback[next++];
                    if(actor.Seat==seat) return actor;
                }
                return null;
            }
        }

        private enum RepairClaim { Reserved, Visible, Working }

        internal bool VisibleRepairClaim(int seat,int target) =>
            Find(target) is Unit actor && RuleVisible(seat,actor) &&
            RepairClaimed(seat,target,RepairClaim.Visible);

        private bool RepairClaimed(int seat,int target,RepairClaim query)
        {
            var claims=new ServiceCandidates(this,seat,target);
            for(var u=claims.Next();u!=null;u=claims.Next())
            {
                if(u.RepairId!=target) continue;
                if(query==RepairClaim.Reserved) return true;
                if(query==RepairClaim.Visible)
                {
                    if(RuleVisible(seat,u)) return true;
                    continue;
                }
                if(u.Health>0 && (u.Detail.Mode==FieldOp.Service ||
                    u.State==Work.Repair && u.WorkTicks>0)) return true;
            }
            return false;
        }

        private bool RidgeRepair(Unit worker, int id, ServiceJobs? jobs = null)
        {
            var target = Find(id);
            if (target == null || !Repairable(worker, target)) return false;
            if (worker.RepairId == id) return true;
            if (stock[worker.Seat] + worker.Escrow < Config.RepairCost) return false;
            // One job per target, including workers still approaching. No
            // separate reservation survives cancellation or a worker death.
            if (jobs != null)
            {
                if (jobs.Repairs.Contains(id)) return false;
            }
            else if (RepairClaimed(worker.Seat,id,RepairClaim.Reserved)) return false;

            if (!RepairApproach(worker, target, jobs != null)) return false;
            ReleaseTask(worker);
            worker.State = Work.Repair;
            worker.RepairId = id;
            return true;
        }

        // Actor, bridge, works and feature fire commit here after target and
        // cooldown checks, before this tick's service. Only Heavies use ammo.
        private static bool HasRound(Unit u) => u.Kind != Hull.Heavy || u.Rounds > 0;

        private void SpendRound(Unit u)
        {
            if (u.Kind == Hull.Heavy)
            {
                if (!HasRound(u)) throw new InvalidOperationException("Heavy fired without a round");
                u.Rounds--;
            }
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
            watchActivity?.Mark(u.Key,Participation.Combat);
#endif
        }

        private bool NeedsRounds(Unit worker, Unit gun) =>
            gun.Kind == Hull.Heavy && gun.Seat == worker.Seat && gun.Health > 0 &&
            gun.Rounds < Config.Magazine && !(gun.Path?.Count > 0);

        private bool SupplyPoint(Unit worker, Unit site) =>
            site.Seat == worker.Seat && site.Health > 0 && site.BuildTicks == 0 &&
            RidgeStanding.Producer(site.Kind) && GridRuns(site);

        // The worker owns the claim. Cancellation releases the order and
        // uncollected escrow, never a pack that already left the producer.
        private bool ClaimedGun(Unit worker, int id, ServiceJobs? jobs)
        {
            if (jobs != null) return jobs.Deliveries.Contains(id);
            var claims=new ServiceCandidates(this,worker.Seat,id);
            for(var other=claims.Next();other!=null;other=claims.Next())
                if (other != worker && other.ResupplyId == id)
                    return true;
            return false;
        }

        private bool StoredPack(Unit worker, Unit site, ServiceJobs? jobs)
        {
            if (site.AmmoPack == 0) return false;
            if (jobs != null) return !jobs.Pickups.Contains(site.Id);
            var claims=new ServiceCandidates(this,worker.Seat,site.Id);
            for(var other=claims.Next();other!=null;other=claims.Next())
                if (other != worker && other.ResupplyId > 0 &&
                    other.Receiver == site.Id && other.Escrow == 0) return false;
            return true;
        }

        private bool RidgeResupply(Unit worker, int id) =>
            DispatchPack(worker, id, null) == Standby.Ready;

        private Standby DispatchPack(Unit worker, int id, ServiceJobs? jobs)
        {
            bool automatic = jobs != null;
            var target = Find(id);
            if (worker.Kind != Hull.Worker || worker.Cargo != 0 || target == null ||
                target.Seat != worker.Seat || worker.Health <= 0) return Standby.NoWork;
            bool deposit = worker.AmmoPack > 0 && SupplyPoint(worker, target) &&
                target.AmmoPack < RidgeConfig.MagazineLimit;
            if (!deposit && (!NeedsRounds(worker, target) || ClaimedGun(worker, id, jobs)))
                return Standby.NoWork;
            if (worker.ResupplyId == id) return Standby.Ready;
            if (jobs != null && jobs.Unsafe(this, target))
                return Standby.Unsafe;

            // A returned partial pack changes hands without a second bill.
            // Only one incoming courier at a time can claim stored rounds.
            Unit? source = null;
            int fee = 0;
            if (worker.AmmoPack == 0)
            {
                bool affordable = stock[worker.Seat] + worker.Escrow - Config.PackCost >=
                    (automatic ? keepAlloy[worker.Seat] : 0);
                var missing = Standby.NoReceiver;
                List<(Unit Site, int Fee, double Distance)>? choices = null;
                var sites=SupplySites(worker.Seat);
                for (int i = 0; i < sites.Count; i++)
                {
                    var site = sites[i];
                    if (!SupplyPoint(worker, site)) continue;
                    bool stored = StoredPack(worker, site, jobs);
                    if (!stored && !affordable) { missing = Standby.Budget; continue; }
                    if (jobs != null && jobs.Unsafe(this, site))
                    { missing = Standby.Unsafe; continue; }
                    choices ??= new();
                    choices.Add((site, stored ? 0 : Config.PackCost, Distance2(worker, site.X, site.Y)));
                }
                if (choices == null) return missing;
                // Prefer already-paid stores, then the nearest reachable
                // producer. A blocked pickup must not mask another clear yard.
                choices.Sort((a,b) => a.Fee != b.Fee ? a.Fee.CompareTo(b.Fee) :
                    a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Site.Id.CompareTo(b.Site.Id));
                foreach (var choice in choices)
                {
                    if (!RepairApproach(worker, choice.Site, automatic))
                    { missing = automatic ? Standby.Unsafe : Standby.NoLane; continue; }
                    source = choice.Site;
                    fee = choice.Fee;
                    break;
                }
                if (source == null) return missing;
            }
            else if (!RepairApproach(worker, target, automatic))
                return automatic ? Standby.Unsafe : Standby.NoLane;
            ReleaseTask(worker);
            worker.State = Work.Resupply;
            worker.ResupplyId = id;
            worker.Receiver = source?.Id ?? -1;
            worker.RepairTerms = Config;
            worker.Escrow = fee;
            stock[worker.Seat] -= fee;
            return Standby.Ready;
        }

        // Only an explicitly posted Service worker can initiate a standing
        // delivery. Keep the same post and safety limits as field repairs.
        private Standby? SeekResupply(Unit worker, ServiceJobs jobs,int radius)
        {
            Unit? choice = null;
            Standby? held = null;
            double best = double.PositiveInfinity;
            var scan=jobs.NearbyGuns(this,worker,radius);
            for(int i=scan.Next();i>=0;i=scan.Next())
            {
                CountServiceCandidate();
                var gun=jobs.Guns[i];
                if (!NeedsRounds(worker, gun) ||
                    Distance2(gun, worker.PostX, worker.PostY) > (long)radius * radius ||
                    jobs.Deliveries.Contains(gun.Id)) continue;
                double distance = Distance2(worker, gun.X, gun.Y);
                if (choice != null && (choice.Rounds < gun.Rounds ||
                    choice.Rounds == gun.Rounds && distance >= best)) continue;
                if (jobs.Unsafe(this, gun))
                { held = Standby.Unsafe; continue; }
                best = distance;
                choice = gun;
            }
            return choice == null ? held : DispatchPack(worker, choice.Id, jobs);
        }

        private void ResupplyStep(Unit worker)
        {
            void End(Standby state)
            {
                RidgeStop(worker);
                ReleaseTask(worker);
                worker.Standby = state;
            }

            var target = Find(worker.ResupplyId);
            bool automatic = worker.Duty == Duty.Service;
            if (target == null || !(NeedsRounds(worker, target) ||
                worker.AmmoPack > 0 && SupplyPoint(worker, target)))
            { End(Standby.NoWork); return; }
            var site = Find(worker.Receiver);
            if (worker.Receiver > 0 && (site == null || !SupplyPoint(worker, site)))
            { End(Standby.NoReceiver); return; }
            if (worker.Path?.Count > 0)
            {
                if (!Committed(worker) && worker.Stalled >= 3 * Rate) End(Standby.Stalled);
                return;
            }
            var stop = site ?? target;
            if (!RepairReach(worker, stop)) { End(Standby.NoLane); return; }
            if (automatic && (Threat(worker.Seat, worker.MapX, worker.MapY) ||
                Threat(worker.Seat, target.MapX, target.MapY)))
            { End(Standby.Unsafe); return; }
            if (site != null)
            {
                var terms = worker.RepairTerms!;
                if (worker.WorkTicks == 0) worker.WorkTicks = terms.PackTicks;
                if (--worker.WorkTicks > 0) return;
                if (worker.Escrow > 0)
                {
                    worker.Escrow = 0;
                    worker.AmmoPack = terms.Magazine;
                }
                else
                {
                    worker.AmmoPack = Math.Min(site.AmmoPack, terms.Magazine);
                    site.AmmoPack -= worker.AmmoPack;
                }
                worker.Receiver = -1;
                if (!RepairApproach(worker, target, automatic))
                    End(automatic ? Standby.Unsafe : Standby.NoLane);
                return;
            }
            bool gun = target.Kind == Hull.Heavy;
            int room = gun ? Config.Magazine - target.Rounds :
                RidgeConfig.MagazineLimit - target.AmmoPack;
            int handoff = Math.Min(room, worker.AmmoPack);
            if (gun) target.Rounds += handoff;
            else target.AmmoPack += handoff;
            worker.AmmoPack -= handoff;
            End(worker.AmmoPack > 0 ? Standby.Carrying : Standby.Ready);
        }

        // Measure to the actual building edge, or to a mobile's clearance
        // circle. Construction, service and delivery share their stand-off.
        private const int RepairStand = RidgeSite.Access;

        // Dock staff work from the same dry end as the construction crew.
        // A ship must occupy an actual surviving friendly slip throughout.
        private bool PierService(Unit target,out ShoreSite site)
        {
            site=default;
            var coast=layout.Coast;
            if(coast==null) return false;
            int x=target.MapX,y=target.MapY;
            if(target.Kind==Hull.Dock) return coast.TryDock(x,y,out site,heading:layout.WorldScale ? target.Heading : null);
            foreach(var dock in units.Sites)
                if(dock.Kind==Hull.Dock && dock.Seat==target.Seat && dock.Health>0 && dock.BuildTicks==0 &&
                    coast.TryDock(dock.MapX,dock.MapY,out site,heading:layout.WorldScale ? dock.Heading : null) && site.Berth==(x,y)) return true;
            return false;
        }

        private bool RepairReach(Unit worker, Unit target, bool planning=false)
        {
            if(target.Kind==Hull.Dock || RidgeStats.Marine(target.Kind))
                return PierService(target,out var shore) && Distance2(worker,shore.Service.X,shore.Service.Y)<=1;
            int x = worker.MapX, y = worker.MapY;
            int tx = target.MapX, ty = target.MapY;
            var map = planning ? TravelFor(worker.Seat) : CurrentPassages;
            if (!map.Visible(x, y, tx, ty)) return false;
            if (RidgeStats.Mobile(target.Kind))
            {
                int radius = Gap(worker, target) + 150;
                return Distance2(worker, target.X, target.Y) <= radius * radius;
            }
            var site = SiteOf(target);
            double dx = Math.Max(0, Math.Abs(worker.X - target.X) - site.HalfX);
            double dy = Math.Max(0, Math.Abs(worker.Y - target.Y) - site.HalfY);
            return dx * dx + dy * dy <= RepairStand * RepairStand;
        }

        private bool RepairApproach(Unit worker, Unit target, bool automatic)
        {
            if (RepairReach(worker, target, planning:true))
            {
                RidgeStop(worker);
                return true;
            }
            // As for RidgeApproach, choose using public walls and our own
            // reserved positions only. Hidden occupancy cannot affect acceptance.
            int tx = target.MapX, ty = target.MapY;
            var known = TravelFor(worker.Seat);
            if(target.Kind==Hull.Dock || RidgeStats.Marine(target.Kind))
            {
                if(!PierService(target,out var dock)) return false;
                var p=dock.Service;
                return !Assigned(worker,p.X,p.Y) && (!automatic || SafeTrip(worker,FieldRoute(worker,p.X,p.Y))) &&
                    RidgeRoute(worker,p.X,p.Y);
            }
            double nearest = double.PositiveInfinity;
            (int X, int Y) best = default;
            Frontage? access=null;
            void Consider(int x,int y,int face=-1)
            {
                double d = Distance2(worker, x, y);
                if(d>=nearest) return;
                if(access==null ? known.Blocked(x,y) || !known.Visible(x,y,tx,ty) :
                    !StandClear(access,known,access.Site,face,x,y)) return;
                if(Assigned(worker,x,y)) return;
                if (layout.FreePlacement)
                {
                    var route=FieldRoute(worker,x,y);
                    if(route==null || automatic && !SafeTrip(worker,route)) return;
                    double length=RidgeStanding.RouteLength(worker.X,worker.Y,route);
                    d=length*length;
                    if(d>=nearest) return;
                }
                best = (x, y);
                nearest = d;
            }

            if (RidgeStats.Mobile(target.Kind))
            {
                double bearing = Math.Atan2(worker.Y - target.Y, worker.X - target.X);
                int radius = Gap(worker, target) + 100;
                for (int i = 0; i < 16; i++)
                {
                    double angle = bearing + i * Math.PI / 8;
                    Consider(tx + Round(radius * Math.Cos(angle)), ty + Round(radius * Math.Sin(angle)));
                }
            }
            else if (layout.FreePlacement)
            {
                var site=SiteOf(target);
                access=AccessFor(known,site);
                for(int i=0;i<RidgeSite.Faces;i++)
                {
                    var p=site.Approach(i);
                    Consider(p.X,p.Y,i);
                }
            }
            else
            {
                var site=SiteOf(target);
                for (int sign = -1; sign <= 1; sign += 2)
                for (int slot = -1; slot <= 1; slot++)
                {
                    Consider(tx + sign * (site.HalfX + RepairStand), ty + slot * site.HalfY);
                    Consider(tx + slot * Math.Min(1800, site.HalfX), ty + sign * (site.HalfY + RepairStand));
                }
            }
            return nearest < double.PositiveInfinity &&
                (layout.FreePlacement || !automatic || SafeTrip(worker,FieldRoute(worker,best.X,best.Y))) &&
                RidgeRoute(worker, best.X, best.Y);
        }

        // RidgeWork runs after the complete volley and casualty removal.
        // Pin terms for one interval only. A paused edit affects the next
        // interval. Charge once on completion, including a partial last patch.
        private void RidgeService(Unit worker)
        {
            var target = Find(worker.RepairId);
            var terms = worker.RepairTerms ?? Config;
            if (target != null && Repairable(worker, target) && stock[worker.Seat]-terms.RepairCost >= (worker.Duty==Duty.Service ? keepAlloy[worker.Seat] : 0))
            {
                if (worker.Path?.Count > 0)
                {
                    if (Committed(worker) || worker.Stalled < 3 * Rate) return;
                }
                else if (RepairReach(worker, target))
                {
                    if (worker.WorkTicks == 0)
                    {
                        worker.RepairTerms = terms;
                        worker.WorkTicks = Faster(worker.Seat, Side.Custodians, 1, terms.RepairTicks);
                        if (sides[worker.Seat]==Side.Custodians && NetworkOn(worker.Seat))
                            worker.WorkTicks = FasterCycle(worker.WorkTicks,terms.NetworkPercent);
                    }
                    if (--worker.WorkTicks > 0) return;
                    stock[worker.Seat] -= terms.RepairCost;
                    FinishService(worker,target,terms,mechanical:true,credit:true);
                    worker.RepairTerms = null;
                    if (NeedsService(target) && stock[worker.Seat] >= Config.RepairCost) return;
                }
            }
            RidgeStop(worker);
            ReleaseTask(worker);
        }
    }
}
