#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Hold the same report for several searches. A new decision per
        // query takes the exact ordered path, without a chance to index it.
        internal void VerifyFireSearch(DuelView view,Contact[] actors,bool compareTies=false)
        {
            var input=new ControllerInput(view,false,view.Units.Count(c=>c.Seat!=view.Seat));
            controllerScratch.Single.Begin(this,input);
            try
            {
                controllerScratch.Single.Tags.Span.Fill(byte.MaxValue);
                controllerScratch.Single.Areas.Span.Fill(uint.MaxValue);
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(controllerScratch.Single.Branches.Span).Fill(byte.MaxValue);
                RidgeOpponent.VerifyFireSearch(view,actors,compareTies,controllerScratch.Single);
            }
            finally { controllerScratch.Single.End(); }
        }

        internal void CheckPressure(DuelView view,Contact[] guns,Contact[] army) =>
            RidgeOpponent.CheckPressure(this,view,guns,army);
        internal void ForcePressureScan() =>
            controllerScratch.Single.Threat.ForceScan=controllerScratch.Single.Support.ForceScan=
                controllerScratch.Single.Pickup.ForceScan=controllerScratch.Single.Repair.ForceScan=true;
        internal int CheckThreatSight(int seat,(int X,int Y) point) =>
            RidgeOpponent.CheckThreatSight(this,seat,point);
        internal void CheckClinicCuts(int seat,int id,int health) =>
            RidgeOpponent.CheckClinicCuts(this,seat,id,health);
        internal int RepairBuilds => controllerScratch.Single.Repair.Rebuilds;
        // The AI keeps only the nearest defenders. Exercise a true
        // report-sized shortlist and the first omitted guard against
        // an independent full sort, including equal-distance ties.
        internal static void CheckGuardShortlist()
        {
            int n=4*IndexedRoster;
            var rows=Enumerable.Range(0,n).Select(i=>new Contact{Id=n-i,Kind=Hull.Patrol}).ToArray();
            long Gap(int i) => (long)(i%IndexedRoster)*(i%IndexedRoster);
            foreach(int limit in new[]{0,1,n/3,n})
            {
                var chosen=new GuardRank[limit];
                int used=0;
                for(int i=0;i<n;i++)
                    GuardRank.Retain(chosen,ref used,rows,new GuardRank(i,Gap(i)));
                var expected=Enumerable.Range(0,n).OrderBy(Gap).ThenBy(i=>rows[i].Id).ToArray();
                if(used!=limit || !chosen.Select(c=>c.Rank).OrderBy(i=>i)
                    .SequenceEqual(expected.Take(limit).OrderBy(i=>i)) ||
                    limit<n && chosen.Any(c=>c.Rank==expected[limit]))
                    throw new Exception($"Adaptive guard selection failed for {limit}/{n}");
            }
        }

        internal int AuditedAssignments(int seat)
        {
            RidgeOpponent.waveMembers=0;
            RidgeOpponent.auditRoles=true;
            try { ThinkSelectedControllers(new[]{seat}); }
            finally { RidgeOpponent.auditRoles=false; }
            return RidgeOpponent.waveMembers;
        }

        internal void FaultBeforeControllerSettlement()
        {
            var fault=new InvalidDataException("Interrupted controller preparation before settlement.");
            controllerScratch.AtJoin=(_,_)=>throw fault;
            try
            {
                ThinkControllers(watch:true);
                throw new Exception("The joined preparation did not report its fault.");
            }
            catch (InvalidDataException e) when (ReferenceEquals(e,fault)) { }
            finally { controllerScratch.AtJoin=null; }
            if(!controllerScratch.Retired)
                throw new Exception("Controller preparation retained scratch after failure.");
        }

        internal void FaultDuringControllerSettlement(int seat,int worker,int node,MatchRecording journal)
        {
            var fault=new InvalidDataException("Interrupted controller settlement after remembering a pickup.");
            var initial=OpponentBytes(seat);
            RidgeOpponent.SettlementProbe=view=>
            {
                var hand=view.ReportedContact(worker);
                if(view.Seat!=seat || RidgePreparation.InRange || hand==null || hand.State!=Work.Gather ||
                    hand.NodeId!=node || opponents[seat]?.RemembersPickup(hand)!=true ||
                    initial.SequenceEqual(OpponentBytes(seat)) ||
                    Enumerable.Range(0,journal.InputCount).Any(i=>journal.Input(i).Origin==InputOrigin.Decision))
                    throw new Exception("Fault missed the live pickup update before the decision journal fence.");
                throw fault;
            };
            try
            {
                ThinkControllers(watch:true);
                throw new Exception("The controller did not report its settlement fault.");
            }
            catch (InvalidDataException e) when (ReferenceEquals(e,fault)) { }
            finally { RidgeOpponent.SettlementProbe=null; }
            if(!controllerScratch.Retired)
                throw new Exception("Controller settlement retained scratch after failure.");
        }

        internal int PickupBuilds => controllerScratch.Single.Pickup.Rebuilds;
        internal int PressureBuilds => controllerScratch.Single.Threat.Rebuilds;

        internal bool PressureStand(int actor,int x,int y) => RidgeOpen(Find(actor)!,x,y);

        internal void StageEmptyMagazine(int gun)
        {
            using var edit=new Scenario.Edit(this);
            Find(gun)!.Rounds=0;
        }

        // Inspect the actual numeric stamps retired by the single-seat
        // planner. Use the frozen pre-order report to reconstruct the army
        // independently and require the paid service gun to be absent.
        internal (int Guns,int Guards,int Nearby) CheckServicePressure(DuelView report,int serviced,int courier)
        {
            var hand=Find(courier);
            if(hand==null || hand.Seat!=report.Seat || hand.Kind!=Hull.Worker ||
                hand.State!=Work.Resupply || hand.ResupplyId!=serviced || hand.Escrow!=report.Config.PackCost)
                throw new Exception($"Missing paid pressure claim {courier}->{serviced}");
            var scratch=controllerScratch.Single;
            var guards=report.Units.Where(c=>c.Seat==report.Seat && c.BoardingId==0 && c.State!=Work.Board &&
                RidgeStats.Mobile(c.Kind) && !RidgeStats.Marine(c.Kind) && report.Config.Damage(c.Kind)>0).ToArray();
            var gun=guards.Single(c=>c.Id==serviced);
            var available=guards.Where(c=>c.Id!=serviced).ToArray();
            int hostile=report.Units.Count(c=>report.Hostile(c.Seat) && c.BuildTicks==0 && report.Config.Damage(c.Kind)>0);
            if(hostile<CandidateGrid.MinRoster || available.Length<CandidateGrid.MinRoster ||
                scratch.Guards.Length==0 || scratch.Guards.Length>=available.Length ||
                scratch.Threat.Rebuilds==0 || scratch.Threat.Added!=hostile ||
                scratch.Support.Rebuilds==0 || scratch.Support.Added!=available.Length || scratch.Support.Refined==0)
                throw new Exception($"Missing service pressure activation: guns={hostile}/{scratch.Threat.Added}, " +
                    $"guards={available.Length}/{scratch.Support.Added}, screen={scratch.Guards.Length}, exact={scratch.Support.Refined}");
            bool Near(Contact c)
            {
                long dx=(long)c.X-gun.X,dy=(long)c.Y-gun.Y,r=RidgeAdvance.Sight(report,c.Kind);
                return dx*dx+dy*dy<=r*r;
            }
            int expected=available.Count(Near);
            int actual=scratch.Support.Count(available,false,gun.X,gun.Y,int.MaxValue);
            if(actual!=expected || guards.Count(Near)!=expected+1)
                throw new Exception("Retained a defender already assigned to resupply");
            return (hostile,available.Length,actual);
        }

        internal static void CheckFireWork(DuelView v,Contact p,Contact close,int middle) =>
            RidgeOpponent.CheckFireWork(v,p,close,middle);

        internal static void CheckRoundedAlerts(DuelView view,Contact a,Contact b)
        {
            // Odd sizes round the half extents outwards, then both corners
            // round again after rotation. These bases remain in alert range.
            var scale=RidgeScale.Default.With(new RidgeScaleEdit("CU-Base",15999,12001),
                new RidgeScaleEdit("FS-Base",15999,12001));
            long radius=RidgeBody.Bound(a.Kind,scale);
            var size=scale.Site(a.Kind);
            for(int heading=0;heading<3600;heading++)
            {
                var footprint=new RidgeSite(a.Id,a.Seat,a.Kind,0,0,heading,scale);
                var corner=footprint.ToWorld(size.HalfX,size.HalfY);
                if((long)corner.X*corner.X+(long)corner.Y*corner.Y>radius*radius)
                    throw new Exception($"Corner outside firing radius at heading {heading}");
            }
            a.Scale=b.Scale=scale;
            a.Heading=b.Heading=225;
            a.X=RidgeLayout.OriginX; a.Y=view.Layout.MainY;
            int sign=view.Seat==0 ? 1 : -1;
            b.X=a.X+sign*18319; b.Y=a.Y+sign*30993;
            view.Units=new[]{a,b};
            RidgeOpponent.CheckRoundedAlerts(view,a,b);
        }

        internal static void CheckAlertReport(DuelView view) => RidgeOpponent.CheckAlertReport(view);
        internal void CheckPickupSlots(DuelView view) => RidgeOpponent.CheckPickupSlots(this,view);
        internal static void CheckWatch(DuelView view,Contact site,Contact[] enemies) =>
            RidgeOpponent.CheckWatch(view,site,enemies);

        private sealed class SalvageRows : ReportRows<Wreck>
        {
            private readonly Wreck[] sites;
            internal int Reads;
            internal SalvageRows(Wreck[] sites) : base(sites.Length) => this.sites=sites;
            internal override Wreck At(int i) { Reads++; return sites[i]; }
        }

        // Staged owner reports at one tick. A complete ordered list includes
        // the next offer if the nearest claim is refused. Count source reads
        // so an empty result cannot silently trigger a scan for every crew.
        internal static void CheckSalvageReport(DuelView view)
        {
            var a=view.Units.First(c=>c.Seat==view.Seat && c.Kind==Hull.Worker);
            var b=view.Units.First(c=>c.Seat==view.Seat && c.Kind==Hull.Worker && (c.X,c.Y)!=(a.X,a.Y));
            Wreck Site(int id,Contact at,int amount) => new Wreck { Id=id,X=at.X,Y=at.Y,Amount=amount };
            void Check(Wreck[] sites,int[] first,int[] second)
            {
                var rows=new SalvageRows(sites);
                view.Wrecks=rows;
                using var plan=new RidgeOpponent.Decision(view,(_,_)=>false);
                if(rows.Reads!=0 || !plan.Salvage(a).Select(w=>w.Id).SequenceEqual(first) ||
                    !plan.Salvage(b).Select(w=>w.Id).SequenceEqual(second) ||
                    !plan.Salvage(a).Select(w=>w.Id).SequenceEqual(first) || rows.Reads!=sites.Length)
                    throw new Exception($"Salvage order or report reuse changed for seat {view.Seat}, reads {rows.Reads}/{sites.Length}");
            }
            Check(new[]{Site(1,a,0),Site(4,b,1),Site(3,a,1),Site(2,a,1)},new[]{3,2,4},new[]{4,3,2});
            Check(new[]{Site(3,a,0),Site(2,a,0)},Array.Empty<int>(),Array.Empty<int>());
            Check(new[]{Site(1,a,1)},new[]{1},new[]{1});

            // A detached report can force a refusal even when a wreck is
            // in reach. Keep a third choice to catch work after acceptance.
            var home=view.Units.First(c=>c.Seat==view.Seat && c.Kind==Hull.Base);
            var idle=a.Fork();
            idle.State=Work.Idle;
            idle.Cargo=0;
            view.Units=new[]{home,idle};
            view.Wrecks=new[]{Site(1,a,0),Site(4,a,1),Site(3,a,1),Site(2,a,1)};
            var offered=new System.Collections.Generic.List<int>();
            TrialOpponent()(view,(seat,order)=>
            {
                if(order.Action!=Maneuver.Recover) return false;
                if(seat!=view.Seat || order.Unit!=idle.Id) throw new Exception("Wrong salvage crew");
                offered.Add(order.X);
                return offered.Count==2;
            });
            if(!offered.SequenceEqual(new[]{4,3}))
                throw new Exception($"Wrong salvage retry on seat {view.Seat}: {string.Join(",",offered)}");
        }

        // Deliberately reverse the ID and report order for both workers and
        // equally distant shelters. Reject the first input even with open beds.
        internal static int CheckShelterReport(DuelView view,BinaryWriter evidence)
        {
            var origin=view.Units.First(c=>c.Seat==view.Seat && c.Kind==Hull.Worker &&
                view.Layout.FireLine(c.X,c.Y,c.X,c.Y));
            int id=0, sight=RidgeAdvance.Sight(view,Hull.Worker);
            Contact Row(Hull kind,int dx=0) => new Contact(view.Layout.Scale) {
                Id=++id,Kind=kind,Seat=view.Seat,X=origin.X+dx,Y=origin.Y,Health=100,Maximum=100 };
            var gun=Row(Hull.Patrol);
            gun.Seat=(view.Seat+1)%view.SeatCount;
            var other=Row(Hull.Depot,sight-3);
            other.Seat=gun.Seat;
            var unsafeHost=Row(Hull.Depot);
            var blocked=Row(Hull.Depot,sight-2);
            var reserved=Row(Hull.Depot,sight-1);
            var second=Row(Hull.Depot,-sight);
            var first=Row(Hull.Depot,sight);
            var outside=Row(Hull.Depot,sight+1);
            var inbound=Row(Hull.Worker);
            var next=Row(Hull.Worker);
            inbound.BoardingId=next.BoardingId=reserved.Id;
            inbound.State=next.State=Work.Board;
            var busy=Row(Hull.Worker);
            busy.State=Work.Repair;
            var loaded=Row(Hull.Worker);
            loaded.Cargo=1;
            var safe=Row(Hull.Worker,sight);
            var workers=Enumerable.Range(0,3).Select(_=>Row(Hull.Worker)).Reverse().ToArray();
            view.Units=new[]{gun,other,unsafeHost,blocked,reserved,first,second,outside,inbound,next,busy,loaded,safe}
                .Concat(workers).ToArray();
            view.Residents=Enumerable.Range(1,view.Config.Bunks-2).Select(i=>new Resident {
                Id=++id,Host=reserved.Id,Kind=Hull.Worker,Leaving=i==1 }).ToArray();
            if(view.Residents.Length==0 || sight-3<=view.Config.Reach(gun.Kind) || !view.Hostile(gun.Seat))
                throw new Exception("Missing incoming and departing occupants or exposed worker control");

            int commands=0;
            void Check(Contact? target,bool rejectAll=false,Contact? retry=null)
            {
                int attempts=0;
                bool Submit(int seat,Directive order)
                {
                    var expected=attempts==1 && retry!=null ? retry : target;
                    if(seat!=view.Seat || expected==null || attempts>=workers.Length ||
                        !order.Equals(new Directive(Maneuver.Shelter,workers[attempts].Id,expected.Id)))
                        throw new Exception($"Unexpected shelter input {attempts} for {seat}: {order.Unit} to {order.X}");
                    bool allow=++attempts==2 && !rejectAll;
                    DirectiveCodec.Write(evidence,order);
                    evidence.Write(allow);
                    commands++;
                    return allow;
                }
                var checkedDoors=new System.Collections.Generic.HashSet<int>();
                bool SafeDoor(Contact host,int clearance)
                {
                    if(clearance!=0 || !checkedDoors.Add(host.Id))
                        throw new Exception("Repeated or altered door check for one report");
                    return host!=blocked;
                }
                using var plan=new RidgeOpponent.Decision(view,Submit);
                plan.Quote(view.ResearchSite);
                var accepted=plan.ShelterWorker(SafeDoor,plan.Issue);
                if(attempts!=(target==null ? 0 : rejectAll ? workers.Length : 2) ||
                    accepted!=(target==null || rejectAll ? null : workers[1]) ||
                    plan.Priced!=(accepted==null) || plan.Alloy!=view.Stock || plan.Rare!=view.Rare ||
                    !plan.Boarding(reserved.Id) || target!=null && !checkedDoors.Contains(target.Id))
                    throw new Exception($"Shelter retries, reservation or balance changed for seat {view.Seat}");
                evidence.Write(attempts);
                evidence.Write(accepted?.Id ?? 0);
            }
            Check(first,rejectAll:true);
            Check(first);
            workers[1].X--; // A rejection must still recompute distance for the next worker.
            Check(first,retry:second);
            workers[1].X++;
            next.BoardingId=0; // One free bed on a new report of the same tick.
            Check(reserved);
            reserved.Health=view.Config.EvacPercent-1;
            first.HoldPost=true;
            Check(second);
            second.BlockedExit=true;
            Check(null);
            reserved.Health=view.Config.EvacPercent;
            Check(reserved);
            reserved.Evacuating=true;
            Check(null);
            first.HoldPost=false;
            first.BuildTicks=1;
            Check(null);
            return commands;
        }

        private sealed partial class RidgeOpponent
        {
            [ThreadStatic] internal static Action<DuelView>? SettlementProbe;

            internal bool RemembersPickup(Contact worker) =>
                pickups.TryGetValue(worker.Id,out var pickup) &&
                pickup.Node==worker.NodeId && pickup.Point==(worker.TargetX,worker.TargetY);

            static partial void CheckLanes(DuelView view,int[] assigned,int total,int alloy)
            {
                SettlementProbe?.Invoke(view);
                if(!auditRoles) return;
                for(int id=0;id<assigned.Length;id++)
                    if(assigned[id]>0 && !view.Layout.TrySite(id,out _))
                        throw new Exception($"Haul assigned to undiscovered deposit {id}");
                int ore=Enumerable.Range(0,assigned.Length)
                    .Where(i=>!RidgeLayout.IsRare(view.Layout.DepositClass(i).Type)).Sum(i=>assigned[i]);
                if(assigned.Any(n=>n<0) || total!=assigned.Sum() || ore!=alloy)
                    throw new Exception("Committed lane counts changed the hauling objective");
            }

            [ThreadStatic] internal static bool auditRoles;
            [ThreadStatic] internal static int waveMembers;
            private static bool InHomeRegion(DuelView view,Contact actor)=>
                view.Layout.InHomeland(view.HomePad,actor.X,actor.Y);

            static partial void CheckWave(DuelView view,Contact[] army,ReadOnlySpan<byte> roles,int screen,
                int reinforce,(int X,int Y) fallback,Contact? site,bool incoming,bool advancing)
            {
                if(!auditRoles) return;
                bool Here(Contact c) => InHomeRegion(view,c);
                bool Eligible(Contact c) => c.Kind==Hull.Patrol &&
                    (Here(c) || view.Layout.FreePlacement && site!=null && !Here(site));
                if(reinforce>0) screen=Math.Max(screen,Math.Min(screen+reinforce,(army.Count(Eligible)+1)/2));
                var guards=army.Where(Eligible).OrderBy(c=>Distance(c,fallback.X,fallback.Y)).ThenBy(c=>c.Id)
                    .Take(screen).Select(c=>c.Id).ToHashSet();
                for(int i=0;i<army.Length;i++)
                {
                    var c=army[i];
                    bool lead=c.Kind==Hull.Lead && army.Length>=3 && incoming;
                    bool defend=lead || guards.Contains(c.Id) || !advancing && Here(c);
                    if((roles[i]==WaveObjective.Lead)!=lead || (roles[i]!=WaveObjective.Attack)!=defend)
                        throw new Exception($"Wrong objective for unit {c.Id} at rank {i}");
                }
                waveMembers+=army.Length;
            }

            [ThreadStatic] private static int alertSurfaces;
            static partial void AlertSurface() => alertSurfaces++;
            [ThreadStatic] private static int pickupSurveys;
            static partial void SurveyPickup() => pickupSurveys++;

            // Reuse one live seat's scratch as a patrol is disclosed and
            // then concealed. The oracle never reads indexed gun membership.
            internal static int CheckThreatSight(Duel game,int seat,(int X,int Y) point)
            {
                var view=game.View(seat);
                using var plan=new Decision(view,null);
                var field=game.controllerScratch.Single.Threat;
                field.Reserve(game,plan.Guns.Length);
                var query=new PressureQuery(true,field);
                int before=field.Refined;
                int expected=view.Units.Count(c=>view.Hostile(c.Seat) && c.BuildTicks==0 &&
                    view.Config.Damage(c.Kind)>0 && RidgeTargeting.PointLine(c,point.X,point.Y).Square<=
                    Squared(view.Config.Reach(c.Kind)+view.Config.Speed(c.Kind,view.FactionOf(c.Seat))*ChaseSeconds));
                for(int i=0;i<3;i++)
                    if(query.Count(view,plan.Guns,point.X,point.Y)!=expected)
                        throw new Exception("Threat survived a visibility change");
                if(before==field.Refined) throw new Exception("Missing indexed visibility change");
                return expected;
            }

            internal static void CheckClinicCuts(Duel game,int seat,int id,int health)
            {
                var ai=new RidgeOpponent();
                var columns=new Columns();
                void Check(bool expected)
                {
                    var view=game.View(seat);
                    using var plan=new Decision(view,null);
                    var supply=new SupplyMap(plan,ai.exhausted,(_,_)=>false,ai.reconsider,columns,new PlanWriter(game));
                    if(supply.CheckPatients()!=expected) throw new Exception("Missing staged clinic interruption");
                }
                Check(true);
                int writes=columns.Repair.Added;
                Check(true);
                if(writes==0 || writes!=columns.Repair.Added) throw new Exception("Clinic pressure failed to warm");
                // The last damaged rank can leave and return without shifting
                // any other patient. Require the incremental update itself.
                var tail=game.View(seat).Units.Last(c=>c.Seat==seat && c.Health<c.Maximum);
                int builds=columns.Repair.Rebuilds;
                game.DamagePost(tail.Id,tail.Maximum);
                Check(tail.Id!=id);
                if(columns.Repair.Removed!=1 || columns.Repair.Added!=writes || columns.Repair.Rebuilds!=builds)
                    throw new Exception("Healing the last patient did not remove exactly one repair entry");
                game.DamagePost(tail.Id,tail.Health);
                Check(true);
                if(columns.Repair.Removed!=1 || columns.Repair.Added!=writes+1 || columns.Repair.Rebuilds!=builds)
                    throw new Exception("Injuring the last patient did not restore exactly one repair entry");

                // Healing the operator shifts later ranks. Widely spaced
                // workers can warrant a full rebuild instead of individual
                // erases. Either path must remove the only reachable patient.
                int removed=columns.Repair.Removed;
                game.DamagePost(id,health);
                Check(false);
                if(columns.Repair.Removed==removed && columns.Repair.Rebuilds==builds)
                    throw new Exception("Healing the operator retained a stale repair entry");
                writes=columns.Repair.Added;
                game.DamagePost(id,health-1);
                Check(true);
                if(columns.Repair.Added==writes)
                    throw new Exception("Interrupted clinic never changed patient membership");
            }

            // Staged pressure envelopes isolate the broad phase. The oracle
            // recomputes every contribution from the report and its effective
            // rules. Keep this when changing firing surfaces or group filters.
            internal static void CheckPressure(Duel game,DuelView view,Contact[] guns,Contact[] army)
            {
                var attack=new InfluenceField();
                var support=new InfluenceField();
                int n=CandidateGrid.MinRoster;
                attack.Reserve(game,guns.Length);
                support.Reserve(game,army.Length);
                int x=RidgeLayout.OriginX,y=view.Layout.MainY;
                int Range(Contact gun) => view.Config.Reach(gun.Kind)+
                    view.Config.Speed(gun.Kind,view.FactionOf(gun.Seat))*ChaseSeconds;
                int Attack(int px,int py) => guns.Count(c=>RidgeTargeting.PointLine(c,px,py).Square<=Squared(Range(c)));
                long fieldRows=0,orderedRows=0;
                void Check(bool sparse=false)
                {
                    var threats=new PressureQuery(true,attack);
                    var guards=new PressureQuery(false,support);
                    int checkedBefore=attack.Refined;
                    var available=army;
                    void Point(int px,int py)
                    {
                        orderedRows+=guns.Length;
                        int expected=Attack(px,py);
                        int near=available.Count(c=>Distance(c,px,py)<=Squared(RidgeAdvance.Sight(view,c.Kind)));
                        if(threats.Count(view,guns,px,py)!=expected || guards.Count(view,available,px,py)!=near ||
                            guards.Count(view,available,px,py,expected)!=Math.Min(near,expected+1))
                            throw new Exception($"Stale pressure at {px},{py}, expected {expected} attackers, {near} defenders");
                    }
                    Point(x,y);
                    if(sparse) { fieldRows+=threats.Scanned; return; }
                    Point(x,y);
                    Point(x,y);
                    foreach(var c in guns)
                    {
                        Point(c.X,c.Y);
                        Point(c.X+Range(c),c.Y);
                        Point(c.X-Range(c)-1,c.Y);
                    }
                    // A service order takes a defender out of the current
                    // group while subsequent construction still uses this cut.
                    available=army.Skip(1).ToArray();
                    Point(x,y);
                    Point(army[0].X,army[0].Y);
                    fieldRows+=threats.Scanned+attack.Refined-checkedBefore;
                    if(guns.Length>=n && attack.Refined==checkedBefore)
                        throw new Exception("Missing exact refinement of the indexed threat field");
                }
                Check(sparse:true);
                if(attack.Added!=0 || support.Added!=0) throw new Exception("Indexed a single pressure query");
                Check();
                int writes=attack.Added;
                if(writes!=guns.Length || attack.Rebuilds!=1 || fieldRows>=orderedRows ||
                    support.Refined==0 || support.Rebuilds<2)
                    throw new Exception("Threat field skipped its build or failed to prune distant contacts");
                Check();
                if(attack.Added!=writes || attack.Removed!=0) throw new Exception("Repainted a warm threat field");
                var moving=guns[0];
                int prior=Attack(moving.X,moving.Y);
                int oldX=moving.X,oldY=moving.Y;
                moving.X=oldX<0 ? view.Layout.Margin : -view.Layout.Margin;
                if(Attack(oldX,oldY)==prior || attack.Count(guns,true,moving.X,moving.Y,int.MaxValue)==Attack(moving.X,moving.Y))
                    throw new Exception("Omitted pressure refresh escaped the stale membership control");
                Check();
                if(attack.Removed!=1 || attack.Added!=writes+1 || attack.Rebuilds!=1)
                    throw new Exception("A single changed gun rebuilt the whole pressure field");
                var original=view.Config;
                int range=RidgeConfig.IndexOf("Patrol.rangeMm");
                var rule=RidgeConfig.Setting(range);
                if(!original.TrySet(range,original[range]==rule.Max ? rule.Min : rule.Max,out var changed))
                    throw new Exception("Missing live range control");
                view.Config=changed;
                Check();
                view.Config=original;
                Check();
                int builds=attack.Rebuilds;
                foreach(var gun in guns) gun.X=gun.X<0 ? view.Layout.Margin : -view.Layout.Margin;
                Check();
                if(attack.Rebuilds!=builds+1) throw new Exception("Mass motion did not select a full field rebuild");
                var all=guns;
                guns=all.Take(n).ToArray();
                Check();
                guns=all.Take(n-1).ToArray();
                int visits=attack.Refined;
                Check();
                if(attack.Refined!=visits) throw new Exception("A sparse report read an expired tile");
                guns=all.Reverse().ToArray();
                Check();
                if(fieldRows>=orderedRows) throw new Exception("Pressure field did not lower exact threat tests");
                Console.WriteLine($"Pressure seat={view.Seat}, builds={attack.Rebuilds}, adds={attack.Added}, " +
                    $"removals={attack.Removed}, exact tests={orderedRows}->{fieldRows}, stale mutation rejected");
            }

            private sealed partial class SupplyMap
            {
                internal bool CheckPatients()
                {
                    bool last=false;
                    foreach(var clinic in view.Units.Where(c=>c.Seat==view.Seat && c.Kind==Hull.Clinic))
                    {
                        last=view.Units.Any(c=>c.Seat==view.Seat && c!=clinic && c.Health<c.Maximum &&
                            c.BuildTicks==0 && RidgeActions.CivicReach(view.Layout,new RidgeSite(clinic),
                            new RidgeSite(c),view.Config.RelaySight) && c.Crew.Members>=CrewInfo.Complement(c.Kind));
                        if(NeedsRepair(clinic)!=last) throw new Exception("Clinic objective omitted or kept a patient");
                    }
                    if(repairField==null) throw new Exception("Clinic patient oracle never exercised indexed queries");
                    return last;
                }

                // A blocked return can contribute an estimate to many workers,
                // never a direct route. Compare the report-local estimate with
                // a fresh centre-distance search, including the no-receiver case.
                internal void CheckEstimate(Contact worker,int node,Contact? receiver)
                {
                    if(!seams.Contains(node) || safe.Length!=(receiver==null ? 0 : 1) ||
                        safe.FirstOrDefault()!=receiver || !double.IsPositiveInfinity(haul[node].Direct))
                        throw new Exception("Missing obstructed delivery control");
                    var target=view.Layout.Site(node);
                    double expected=receiver==null ? local : local+Math.Sqrt(Distance(receiver,target.X,target.Y));
                    var assigned=Enumerable.Repeat(RidgeLayout.SlotCount,view.Layout.SiteTotal).ToArray();
                    assigned[node]=0;
                    var offers=new SupplyRank[1];
                    for(int pass=0;pass<2;pass++)
                        if(Rank(worker,assigned,0,assigned.Sum(),offers)!=1 || offers[0].Id!=node ||
                            haul[node].Estimate!=expected || !double.IsPositiveInfinity(haul[node].Direct))
                            throw new Exception("An estimated return changed direct reachability or reused stale receivers");
                }

                // No receivers and only local alloy are open here. Reuse
                // one ranking across accepted, full and reopened sites.
                internal void CheckRanks(Contact worker)
                {
                    var map=view.Layout;
                    var slots=new SupplyRank[map.SiteTotal];
                    var assigned=new int[map.SiteTotal];
                    for(int id=0;id<assigned.Length;id++)
                        if(!view.KnownSeam(id) || RidgeLayout.IsRare(map.DepositClass(id).Type))
                            assigned[id]=RidgeLayout.SlotCount;
                    int Alloy() => Enumerable.Range(0,assigned.Length).Where(i=>!RidgeLayout.IsRare(map.DepositClass(i).Type))
                        .Sum(i=>assigned[i]);
                    int[] order=seams.Where(id=>assigned[id]==0)
                        .OrderBy(id=>Math.Sqrt(Distance(worker,map.Site(id).X,map.Site(id).Y))+2.0*local)
                        .ThenBy(id=>id).ToArray();
                    if(order.Length==0 || safe.Length!=0) throw new Exception("Missing local haul controls");
                    foreach(int full in new[]{0,1,order.Length,0})
                    {
                        for(int i=0;i<order.Length;i++) assigned[order[i]]=i<full ? RidgeLayout.SlotCount : 0;
                        int used=Rank(worker,assigned,Alloy(),assigned.Sum(),slots);
                        if(!order.Skip(full).SequenceEqual(slots.Take(used).Select(entry=>entry.Id)))
                            throw new Exception($"Wrong haul fallback after filling {full} sites");
                    }
                    try
                    {
                        Rank(worker,assigned,Alloy(),assigned.Sum(),slots.AsSpan(0,order.Length-1));
                        throw new Exception("Short supply ranking accepted");
                    }
                    catch(IndexOutOfRangeException) { }
                }
            }

            // At one tick, replace the same seat's report across the cache
            // threshold. Compare every reservation count with the direct rule.
            internal static void CheckPickupSlots(Duel game,DuelView view)
            {
                var map=view.Layout;
                int node=RidgeLayout.HomeNode(view.HomePad);
                const int slots=RidgeLayout.SlotCount;
                var open=Enumerable.Range(0,slots).Select(i=>map.PickupAt(node,i))
                    .Where(p=>!map.Blocked(p.X,p.Y)).ToArray();
                if(open.Length==0) throw new Exception("No open pickup control");

                // Deliberately stage an obstructed receiving face over the pickup,
                // change completion at the same tick and keep foreign sites visible.
                // Check non-worker trainers and non-training structures in report order.
                var obstructed=map.PickupAt(node,slots/2);
                int staged=0;
                Contact Row(Hull kind) => new Contact(map.Scale) {
                    Id=++staged,Kind=kind,Seat=view.Seat,X=obstructed.X,Y=obstructed.Y,Health=1,Maximum=1 };
                var home=Row(Hull.Base);
                var dock=Row(Hull.Dock);
                var rival=Row(Hull.Depot);
                rival.Seat=1-view.Seat;
                var tower=Row(Hull.Tower);
                var courier=Row(Hull.Worker);
                view.Units=new[]{dock,rival,courier,home,tower};
                var memory=new RidgeOpponent();
                foreach(int remaining in new[]{0,1,0})
                {
                    home.BuildTicks=remaining;
                    using var plan=new Decision(view,(_,_)=>false);
                    if(!plan.Facilities.SequenceEqual(new[]{dock,home,tower}) || !plan.Producers.SequenceEqual(new[]{home}))
                        throw new Exception("Facility roles mixed ownership, repair sites or training eligibility");
                    var supply=new SupplyMap(plan,memory.exhausted,(_,_)=>false,memory.reconsider,null,new PlanWriter(game));
                    supply.CheckEstimate(courier,node,remaining==0 ? home : null);
                }
                var far=map.Homelands.ToArray().Select(map.Pad)
                    .OrderByDescending(q=>RidgeSpan(q.X,q.Y,obstructed.X,obstructed.Y)).First();
                foreach(int count in new[]{CandidateGrid.MinRoster-1,CandidateGrid.MinRoster})
                {
                    var ai=new RidgeOpponent();
                    var columns=new Columns();
                    var team=Enumerable.Range(1,count).Select(id=>new Contact(map.Scale) {
                        Id=id,Seat=view.Seat,Kind=Hull.Worker,Health=1,TargetX=far.X,TargetY=far.Y }).ToArray();
                    var a=team[0]; var b=team[^1];
                    var enemy=new Contact(map.Scale) { Id=count+1,Seat=(1-view.Seat),
                        Kind=Hull.Worker,Health=1,TargetX=open[0].X,TargetY=open[0].Y };
                    view.Units=team.Append(enemy).ToArray();
                    bool Claimed(Contact worker,(int X,int Y) p,Contact other)
                    {
                        if(!RidgeStats.Mobile(other.Kind) || RidgeStats.Marine(other.Kind)) return false;
                        long gap=map.Scale.Gap(worker.Kind,other.Kind);
                        long dx=(long)p.X-other.TargetX,dy=(long)p.Y-other.TargetY;
                        return dx*dx+dy*dy<gap*gap;
                    }
                    void Check(int claims)
                    {
                        using var plan=new Decision(view,(_,_)=>false);
                        ai.ObservePickups(plan.Team);
                        var supply=new SupplyMap(plan,ai.exhausted,(_,_)=>false,ai.reconsider,columns,new PlanWriter(game));
                        supply.CheckRanks(a);
                        if(ai.pickups.Values.Count(p=>p.Node==node)!=claims)
                            throw new Exception("Wrong number of retained pickup claims");
                        pickupSurveys=0;
                        var loads=Enumerable.Repeat(slots,map.SiteTotal).ToArray();
                        var ranked=new SupplyRank[1];
                        foreach(var worker in new[]{a,b,team[1]})
                        {
                            int free=open.Count(p=>!team.Any(other=>other!=worker &&
                                (Claimed(worker,p,other) ||
                                 other.State==Work.Return && ai.pickups.TryGetValue(other.Id,out var old) &&
                                 PickupsOverlap(p,old.Point,map.Scale))));
                            if(count>=CandidateGrid.MinRoster && worker==a && claims==0 && free>1)
                            {
                                loads[node]=1;
                                if(!supply.HasPickup(ai,worker,node,0) || pickupSurveys>=slots ||
                                    supply.Rank(worker,loads,0,loads.Sum(),ranked)!=1 || ranked[0].Id!=node)
                                    throw new Exception("A partial pickup survey hid an uninspected lane");
                            }
                            for(int assigned=0;assigned<=slots+claims;assigned++)
                                if(supply.HasPickup(ai,worker,node,assigned)!=(free>Math.Max(0,assigned-claims)))
                                    throw new Exception($"Pickup changed for seat {view.Seat}, worker {worker.Id}, " +
                                        $"assigned {assigned}, known {claims}, free {free}");

                            // The last probe exhausted the survey. Reopen every
                            // assignment count without rebuilding it. Sparse
                            // queries keep the direct check at order time.
                            for(int assigned=slots;assigned>=0;assigned--)
                            {
                                loads[node]=assigned;
                                bool usable=free>Math.Max(0,assigned-claims);
                                bool offer=assigned<slots && (count<CandidateGrid.MinRoster || usable);
                                int used=supply.Rank(worker,loads,0,loads.Sum(),ranked);
                                if(used!=(offer ? 1 : 0) || used!=0 && ranked[0].Id!=node)
                                    throw new Exception($"Pickup ranking changed at {count} actors, worker {worker.Id}, " +
                                        $"assigned {assigned}, known {claims}, free {free}, ranked {used}");
                            }
                            // A loaded worker may still request delivery only.
                            int cargo=worker.Cargo;
                            worker.Cargo=1;
                            try
                            {
                                if(supply.Rank(worker,loads,0,loads.Sum(),ranked)!=1 || ranked[0].Id!=node)
                                    throw new Exception("Pickup occupancy prevented a delivery-only offer");
                            }
                            finally { worker.Cargo=cargo; }
                        }
                        if(count>=CandidateGrid.MinRoster ? pickupSurveys!=slots : pickupSurveys<=slots)
                            throw new Exception($"Unexpected {pickupSurveys} pickup surveys for {count} allies");
                    }
                    Check(0); // Only an opponent targets this spot.
                    // The narrower centre spacing incorrectly admits the last
                    // slot one millimetre inside a world-scale Patrol's sweep.
                    // Exercise the direct and indexed scans on the same report.
                    var patrol=team[^2];
                    patrol.Kind=Hull.Patrol;
                    int edge=map.Scale.Gap(Hull.Worker,Hull.Patrol);
                    patrol.TargetX=open[^1].X;
                    patrol.TargetY=open[^1].Y+edge-1;
                    int refined=columns.Pickup.Refined;
                    Check(0);
                    if(count>=CandidateGrid.MinRoster && columns.Pickup.Refined==refined)
                        throw new Exception("Pickup boundary missed indexed refinement");
                    patrol.TargetY++;
                    Check(0);
                    patrol.Kind=Hull.Worker;
                    (patrol.TargetX,patrol.TargetY)=far;
                    (a.TargetX,a.TargetY)=open[0];
                    Check(0);
                    (b.TargetX,b.TargetY)=open[0];
                    Check(0); // Two contacts block each other, even at identical positions.
                    (a.TargetX,a.TargetY)=far;
                    b.NodeId=node;
                    b.State=Work.Gather;
                    Check(1);
                    b.State=Work.Return;
                    (b.TargetX,b.TargetY)=far;
                    Check(1);
                    b.NodeId=(node+1)%map.SiteTotal;
                    Check(0); // Changing jobs drops the previous claim.
                    b.State=Work.Gather;
                    (b.TargetX,b.TargetY)=open[0];
                    Check(0);
                    b.State=Work.Return;
                    (b.TargetX,b.TargetY)=far;
                    Check(0); // A different seam's remembered pickup still blocks by position.
                    var field=columns.Pickup;
                    if(count<CandidateGrid.MinRoster)
                    {
                        if(field.Rebuilds!=0) throw new Exception("Indexed sparse pickup reservations");
                        continue;
                    }
                    b.NodeId=-1;
                    b.State=Work.Idle;
                    Check(0);
                    int writes=field.Added,removed=field.Removed,visits=field.Refined,builds=field.Rebuilds;
                    Check(0);
                    var point=open[^1];
                    if(writes==0 || field.Added!=writes || field.At(point.X,point.Y).Next()!=-1)
                        throw new Exception("Missing warm empty pickup control");
                    (b.TargetX,b.TargetY)=point;
                    Check(0);
                    if(field.Added!=writes+1 || field.Removed!=removed+1 || field.Refined==visits)
                        throw new Exception("Changed pickup target escaped local refinement");
                    foreach(var other in team) (other.TargetX,other.TargetY)=point;
                    Check(0);
                    foreach(var other in team) (other.TargetX,other.TargetY)=far;
                    Check(0);
                    if(field.Rebuilds!=builds+2) throw new Exception("Bulk pickup changes retained stale blockers");
                    Console.WriteLine($"Pickup seat={view.Seat}, sparse bypass, warm reuse, dirty=1, bulk={count}, exact reservations");
                }
            }

            internal static void CheckRoundedAlerts(DuelView view,Contact a,Contact b)
            {
                if(!view.Layout.FreePlacement || InHomeRegion(view,b) ||
                    CombatGap(a,b)>Squared(AlertRange))
                    throw new Exception("Missing rotated base alert control");
                using var plan=new Decision(view,(_,_)=>false);
                if(!InArea(plan.Defended(),0)) throw new Exception("Rounded bases lost a defended target");
            }

            // Independent ordered predicates. An incoming gun, a defended
            // position and a powered tower do not have the same criteria.
            internal static void CheckAlertReport(DuelView view)
            {
                using var plan=new Decision(view,(_,_)=>false);
                bool home(Contact c) => InHomeRegion(view,c);
                bool near(Contact a,Contact b) => CombatGap(a,b)<=Squared(AlertRange);
                bool free=view.Layout.FreePlacement;
                bool raid=plan.Guns.Any(c=>home(c) && !RidgeStats.Marine(c.Kind) ||
                    free && plan.Producers.Any(p=>near(c,p)));
                bool Hit(Contact t,Contact c)
                {
                    var ray=free ? RidgeTargeting.Line(t,c) : new RidgeShotLine(t.X,t.Y,c.X,c.Y);
                    // Check the exact contacted face without using the AI's
                    // conservative search envelope or its firing predicate.
                    int reach=view.Config.Fog ? Math.Min((t.ActorStats??view.Config).Range(t.Kind),
                        RidgeTactics.Elevated(view.Config,view.Layout,t.X,t.Y,ray.TX,ray.TY,t.Reach)) : t.Reach;
                    return ray.Within(view.Layout,reach);
                }
                bool towers=plan.Team.Any(t=>t.Kind==Hull.Tower && t.BuildTicks==0 &&
                    plan.Seen.Any(c=>Hit(t,c)));
                var expected=plan.Seen.Select(c=>home(c) || free && plan.Producers.Any(p=>near(p,c)));
                var mask=plan.Defended().ToArray();
                if(raid!=plan.Raid() || towers!=plan.TowerContact() ||
                    !expected.SequenceEqual(Enumerable.Range(0,plan.Seen.Length).Select(i=>InArea(mask,i))))
                    throw new Exception("Alert classification differed from the ordered report");
                for(int i=0;i<plan.Producers.Length;i++)
                {
                    var inside=plan.Seen.Where(c=>c.Health>0 && RidgeStanding.Armed(c.Kind) &&
                        RidgeStats.Mobile(c.Kind) && near(c,plan.Producers[i])).ToArray();
                    var watch=new Watch();
                    if(plan.Observe(i,ref watch)!=(inside.Length!=0) || watch.First!=(inside.FirstOrDefault()?.Id??0) ||
                        watch.Second!=(inside.LastOrDefault(c=>c.Id!=watch.First)?.Id??0) ||
                        watch.Heavy!=inside.Any(c=>c.Kind==Hull.Heavy))
                        throw new Exception("Raid memory differed from report order");
                }
            }

            internal static void CheckWatch(DuelView view,Contact site,Contact[] enemies)
            {
                var ai=new RidgeOpponent();
                int duration=view.Config.AIMemory;
                if(duration<=0 || enemies.Length<CandidateGrid.MinRoster) throw new Exception("Missing raid control");
                void Observe(int elapsed,int first,int second,bool siege,int max)
                {
                    view.Tick+=elapsed;
                    view.Units=enemies.Append(site).ToArray();
                    using var plan=new Decision(view,(_,_)=>false);
                    alertSurfaces=0;
                    var alarm=ai.Threatened(plan);
                    bool pending=ai.watches.TryGetValue(site.Id,out var watch);
                    if(alarm!=(second==0 ? null : site) || pending!=(first!=0) || watch.First!=first ||
                        watch.Second!=second || watch.Heavy!=siege || first!=0 && watch.Last!=view.Tick ||
                        alertSurfaces>max)
                        throw new Exception($"Raid at {view.Tick} remembered {watch.First}/{watch.Second}/" +
                            $"{watch.Heavy}/{watch.Last} from {alertSurfaces} surfaces");
                }
                // All intruders enter together. The only heavy is in the
                // middle. The last row must win even with reversed IDs.
                foreach(var c in enemies) { c.Kind=Hull.Patrol; c.X=site.X; c.Y=site.Y; }
                enemies[enemies.Length/2].Kind=Hull.Heavy;
                Array.Reverse(enemies);
                int first=enemies[0].Id,last=enemies[^1].Id;
                Observe(0,first,last,true,3);
                Array.Reverse(enemies);
                foreach(var c in enemies) c.Kind=Hull.Patrol;
                Observe(duration,first,enemies[^2].Id,true,3);
                Observe(duration+1,last,first,false,2);
                foreach(var c in enemies) c.X+=3*AlertRange+RidgeBody.Bound(site.Kind,site.Scale);
                Observe(duration,0,0,false,0);
            }

            [ThreadStatic] private static int aimed,guns;
            static partial void IndexedSurface(bool gun)
            {
                if(gun) guns++;
                else aimed++;
            }

            internal static void CheckFireWork(DuelView v,Contact p,Contact close,int middle)
            {
                using var plan=new Decision(v,(_,_)=>false);
                indexedAims=indexedExposures=0;
                for(int i=0;i<v.Units.Length && indexedAims==0;i++) plan.Target(p,false);
                aimed=guns=0;
                if(plan.Target(p,false)!=close || aimed!=1 ||
                    !plan.UnderFire(p.X,p.Y) || guns!=1 || plan.UnderFire(middle,p.Y) ||
                    guns!=1 || indexedExposures!=2)
                    throw new Exception($"Expected one surface per search, got {aimed} and {guns}");
            }

            [ThreadStatic] private static int indexedAims, indexedExposures;
            static partial void IndexedQuery(bool guns)
            {
                if(guns) indexedExposures++;
                else indexedAims++;
            }

            internal static void VerifyFireSearch(DuelView v,Contact[] actors,bool compareTies,Columns scratch)
            {
                static bool Reject(int _,Directive __) => throw new Exception("Search issued an order");
                using var plan=new Decision(v,Reject,scratch);
                indexedAims=indexedExposures=0;
                for(int i=0;i<actors.Length;i++)
                {
                    var c=actors[i];
                    foreach(bool defend in new[]{true,false})
                    {
                        using var single=new Decision(v,Reject);
                        var actual=plan.Target(c,defend);
                        var ordered=single.Target(c,defend);
                        if(actual!=ordered || compareTies && !defend && actual!=v.Units[2])
                            throw new Exception($"Report order changed for {v.Seat}/{c.Id}/{defend} " +
                                $"expected {ordered?.Id}, selected {actual?.Id}");
                    }
                    int buffer=i%2==0 ? 0 : c.Reach;
                    bool exposed=plan.Guns.Any(gun=>
                    {
                        var shot=RidgeTargeting.PointLine(gun,c.X,c.Y);
                        return shot.Square<=Squared(v.Config.Reach(gun.Kind)+buffer) &&
                            (buffer>0 || v.Layout.FireLine(shot.X,shot.Y,c.X,c.Y));
                    });
                    if(plan.UnderFire(c.X,c.Y,buffer)!=exposed)
                        throw new Exception($"Exposure changed for {v.Seat}/{c.Id} with {buffer} mm buffer");
                }
                if(indexedAims==0 || !compareTies && indexedExposures==0)
                    throw new Exception("The indexed report was never queried");
            }
        }

        // Use the real controller command path, including a denied purchase.
        // This fixture stops after checking the first accepted purchase.
        internal bool DecisionBudget(int seat,int home)
        {
            var v=View(seat);
            using var plan=new RidgeOpponent.Decision(v,BotOrder);
            var purchase=new Directive(Maneuver.Train,home,(int)Hull.Worker);
            var denied=new Directive(Maneuver.Train,home,(int)Hull.Base);
            int before=plan.Quote(v.ResearchSite).Queued;
            if(!plan.Priced || plan.Issue((1-seat),purchase) || plan.Issue(seat,denied) ||
                !plan.Priced || plan.Alloy!=v.Stock || plan.Roster.Queued!=before ||
                !plan.Issue(seat,purchase) || plan.Priced) return false;
            var current=View(seat);
            var fresh=plan.Quote(current.ResearchSite);
            return plan.Priced && plan.Alloy==current.Stock && plan.Rare==current.Rare &&
                v.Stock-current.Stock==v.Config.Price(Hull.Worker) && fresh.Queued==before+1 &&
                fresh.Queued==RidgeRecruitment.From(current).Queued &&
                plan.Team.SequenceEqual(v.Units.Where(c=>c.Seat==seat)) &&
                plan.Seen.SequenceEqual(v.Units.Where(c=>c.Seat==(1-seat))) &&
                plan.Team.All(c=>plan.Own(c.Id)==c) && plan.Seen.All(c=>plan.Own(c.Id)==null);
        }
    }

    public static partial class DuelChecks
    {
        private static void FireSearchChecks(RidgeConfig cfg,int seat)
        {
            var battle=ScaleBattle(cfg);
            var view=battle.View(seat);
            int rival=(1-seat);
            var board=view.Layout;
            var random=new Random(68231+seat);
            int n=Duel.IndexedRoster;
            var actors=new Contact[n];
            var enemies=new Contact[2*n+1];
            int id=0;
            Contact Place(Hull kind,int side)
            {
                var c=ScalePiece(kind,RidgeLayout.OriginX+random.Next(-board.Margin,board.Margin),
                    random.Next(board.Top,board.Bottom),random.Next(3600),side);
                c.Id=++id;
                c.FaceX=random.Next(-1000,1001);
                c.FaceY=random.Next(-1000,1001);
                c.Reach=cfg.Reach(kind);
                return c;
            }
            var hulls=Enum.GetValues<Hull>();
            for(int i=0;i<n;i++)
            {
                actors[i]=Place(hulls[i%hulls.Length],seat);
                enemies[2*i]=Place(Hull.Patrol,rival);
                enemies[2*i+1]=Place(hulls[i%hulls.Length],rival);
            }
            enemies[^1]=Place(Hull.Scout,rival);
            actors[0].JammerId=enemies[^1].Id;
            view.Units=enemies.Concat(actors).ToArray();
            Duel.CheckAlertReport(view);
            battle.VerifyFireSearch(view,actors);
            // A newly disclosed report on the same tick has a different
            // shooter set, different order and a different jammer.
            Array.Reverse(enemies);
            actors[0].JammerId=0;
            enemies[1].BuildTicks=1;
            view.Units=actors.Concat(enemies).ToArray();
            Duel.CheckAlertReport(view);
            battle.VerifyFireSearch(view,actors);

            var guns=Enumerable.Range(0,n+1).Select(_=>Place(Hull.Patrol,rival)).ToArray();
            var guards=Enumerable.Range(0,n+1).Select(_=>Place(Hull.Patrol,seat)).ToArray();
            guns[^1]=Place(Hull.Tower,rival);
            (guards[0].X,guards[0].Y)=(RidgeLayout.OriginX,board.MainY);
            battle.CheckPressure(battle.View(seat),guns,guards);

            var producer=Place(Hull.Base,seat);
            producer.X=RidgeLayout.OriginX;
            producer.Y=board.MainY;
            var raiders=Enumerable.Range(0,n).Select(_=>Place(Hull.Patrol,rival)).ToArray();
            Duel.CheckWatch(view,producer,raiders);
            Duel.CheckRoundedAlerts(view,producer,Place(Hull.Base,rival));

            // A working bay outranks a closed bay on the same design.
            // A third design instead breaks a tie by ID. With these IDs the
            // winner depends on report order, even at identical distance.
            var p=actors.First(c=>c.Kind==Hull.Patrol);
            var open=actors.First(c=>board.FireLine(c.X,c.Y,c.X,c.Y));
            p.X=open.X; p.Y=open.Y;
            var maker=view.FactionOf(1-view.Seat)==Side.Custodians ? Hull.Substation : Hull.Crane;
            var idle=Place(maker,rival);
            var other=Place(Hull.Depot,rival);
            var active=Place(maker,rival);
            active.Bay=1;
            foreach(var c in new[]{idle,other,active}) { c.X=p.X; c.Y=p.Y; }
            Require(view.Layout.FireLine(p.X,p.Y,p.X,p.Y),"Missing clear bay control");
            var distractors=Enumerable.Range(0,n).Select(_=>
            {
                var c=Place(Hull.Scout,rival);
                c.X=p.X+2*p.Reach; c.Y=p.Y;
                return c;
            }).ToArray();
            foreach(var order in new[]{new[]{active,other,idle},new[]{other,idle,active},new[]{idle,active,other}})
            {
                view.Units=order.Concat(distractors).Append(p).ToArray();
                battle.VerifyFireSearch(view,Enumerable.Repeat(p,n).ToArray(),true);
            }
            // One close rival and a remote cluster. The gap is inside the
            // overall gun envelope so only branch pruning can skip the rows.
            int direction=p.X<RidgeLayout.OriginX ? 1 : -1;
            int middle=p.X+direction*2*p.Reach;
            var close=Place(Hull.Patrol,rival);
            close.X=p.X; close.Y=p.Y;
            foreach(var c in distractors)
            {
                c.Kind=Hull.Patrol;
                c.Reach=p.Reach;
                c.X=middle+direction*2*p.Reach;
            }
            view.Units=distractors.Append(close).Append(p).ToArray();
            Duel.CheckFireWork(view,p,close,middle);

            // The scale guard reserves room for opposing sweeps. Coordinates
            // can still overflow a signed subtraction between opposite edges.
            // These synthetic surfaces overlap across the home bank boundary.
            int width=int.MaxValue-4*RidgeSite.Access;
            var wide=RidgeScale.Default.With(new RidgeScaleEdit("CU-Base",width,RidgeSite.Access),
                new RidgeScaleEdit("FS-Base",width,RidgeSite.Access));
            var anchor=Place(Hull.Base,seat);
            anchor.X=RidgeLayout.OriginX; anchor.Y=board.MainY;
            anchor.Scale=wide; anchor.Heading=0;
            foreach(var c in distractors)
            {
                c.Kind=Hull.Base; c.Scale=wide; c.Heading=0;
                c.X=anchor.X+(seat==0 ? -1 : 1)*8*RidgeSite.Access;
                c.Y=anchor.Y;
            }
            view.Units=distractors.Append(anchor).ToArray();
            Require(RidgeTargeting.Line(anchor,distractors[0]).Square==0,"Non-overlapping wide control");
            battle.VerifyFireSearch(view,Enumerable.Repeat(anchor,n).ToArray());
            Console.WriteLine($"PASS seat {seat} ordered vs indexed targeting, exposure, cut, wide overlap, pruning and three firing ties");
        }

        internal static void ShelterReports()
        {
            ShelterAdmissionChecks();
            const string id="shelter-report-roster";
            var (game,inputs)=Scenario.Situation.Load<ShelterReportRosterInputs>(id,startGameplay:false,compareRecording:false);
            Require(game.AllActiveSeatsReady && game.Tick==1,"Missing committed shelter reports");
            Scenario.Situation.CompareDirect(id,inputs,game,"all-seat-shelter-decisions",()=>
            {
                using var bytes=new MemoryStream();
                using var evidence=new BinaryWriter(bytes);
                int commands=0;
                for(int seat=0;seat<game.SeatCount;seat++)
                {
                    evidence.Write(seat);
                    commands+=Duel.CheckShelterReport(game.View(seat),evidence);
                }
                evidence.Flush();
                return (bytes.ToArray(),commands);
            },validEndReport:true);
            Console.WriteLine($"PASS {game.SeatCount} seats, ordered shelter retries, door checks and same-tick reservations");
        }

        internal sealed record ShelterReportRosterInputs(int Seats);

        internal static (Duel Game,ShelterReportRosterInputs Inputs) AuthorShelterReportRoster()
        {
            const int seats=RidgeCapacity.Participants;
            var people=new RidgeRoster(MatchFixtures.People(seats,computers:true));
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference.ForRoster(people));
            var game=new Duel(new RidgeDeployment(people,survey,MatchFixtures.Rules(seats)));
            _=Scenario.Record(game,watch:true);
            game.WatchTick();
            Require(game.AllActiveSeatsReady && game.Tick==1,"Missing committed shelter reports");
            return (game,new ShelterReportRosterInputs(game.SeatCount));
        }

        internal static bool AtShelterReportRosterCut(Duel game,ShelterReportRosterInputs inputs)=>
            inputs.Seats==RidgeCapacity.Participants && game.SeatCount==inputs.Seats && game.Tick==1 &&
            game.AllActiveSeatsReady && game.CanWatch && !game.StagedSource &&
            game.Winner==RidgeOutcome.Playing && game.ActiveMask==game.Participants.All &&
            game.Participants.SameAs(new RidgeRoster(MatchFixtures.People(inputs.Seats,computers:true))) &&
            game.Config.Equals(MatchFixtures.Rules(inputs.Seats));

        // Deliberate dense staging after legal deployment. Replay cannot
        // test planning, so force fresh decisions on both restored branches.
        private static void PressureOrders()
        {
            int capacity=4*Duel.IndexedRoster;
            var cfg=CapacityRules(("capacity",capacity),("sightPercent",RidgeConfig.Setting(GridField("sightPercent")).Max));
            var game=CapacityGame(cfg,solo:false);
            CapacityStart(game);
            game.StageWatchRoster(game.SeatCount*capacity,true);
            using var setup=Scenario.Record(game);
            var source=setup.Capture();
            source.Verify();
            var indexed=source.Fork(game.Tick);
            var direct=source.Fork(game.Tick);
            direct.ForcePressureScan();
            using var actual=Scenario.Record(indexed);
            using var expected=Scenario.Record(direct);
            foreach(var branch in new[]{indexed,direct})
            {
                Require(branch.AuditedAssignments(0)>=Duel.IndexedRoster,"No dense group assignments");
                branch.Step();
            }
            var a=actual.Capture();
            var b=expected.Capture();
            a.Verify();
            b.Verify();
            int attempts=a.Inputs.Count(i=>i.Origin==InputOrigin.Controller);
            Require(attempts>0 && indexed.PressureBuilds>0 && direct.PressureBuilds==0 &&
                indexed.PickupBuilds>0 && direct.PickupBuilds==0 &&
                a.Encode().SequenceEqual(b.Encode()) && indexed.SaveState().SequenceEqual(direct.SaveState()),
                $"Pressure paths diverged or missing activation, builds={indexed.PressureBuilds}/{direct.PressureBuilds}, inputs={a.InputCount}");
            Console.WriteLine($"PASS staged fresh pressure actors={game.SeatCount*capacity}, attempts={attempts}, " +
                $"inputs={a.InputCount}, indexed threat builds={indexed.PressureBuilds}, pickups={indexed.PickupBuilds}, direct archive identical");
        }

        // Stage a concealed patrol and occupied deposits around the same
        // dense deployment. Only the acting seat may be compared across
        // different hidden worlds. A disclosed patrol is the negative control.
        private static void PressurePrivacy()
        {
            const int seat=0,other=1;
            int roster=4*Duel.IndexedRoster;
            int Max(string key) => RidgeConfig.Setting(GridField(key)).Max;
            // Contest every landing lane so defenders cannot win each
            // query on its first two rows, leaving support on direct scans.
            int attackers=RidgeLayout.SlotCount;
            var cfg=CapacityRules(("capacity",roster+RidgeLayout.MaxSites*attackers+1),
                ("sightPercent",Max("sightPercent")),("rangePercent",Max("rangePercent")));
            var game=CapacityGame(cfg,solo:false);
            CapacityStart(game);
            game.StageWatchRoster(game.SeatCount*roster,true);
            var view=game.View(seat);
            var map=view.Layout;
            var home=Own(game,seat,Hull.Base);
            var away=Own(game,other,Hull.Base);
            // Use the same placement clearance as the landmark fixtures.
            // Sample by hull gap within one pressure radius of each site.
            (int X,int Y)[] Open(int x,int y,Hull kind=Hull.Patrol,Func<int,int,bool>? legal=null,int count=2)
            {
                int gap=game.Scale.Gap(kind,kind),steps=cfg.Reach(Hull.Patrol)/gap;
                var offsets=Enumerable.Range(-steps,2*steps+1);
                return offsets.SelectMany(dx=>offsets.Select(dy=>(X:x+dx*gap,Y:y+dy*gap,Cost:dx*dx+dy*dy)))
                    .Where(p=>p.Cost<=steps*steps).OrderBy(p=>p.Cost)
                    .Where(p=>game.OpenProjectStand(kind,p.X,p.Y) && (legal==null || legal(p.X,p.Y)))
                    .Take(count).Select(p=>(p.X,p.Y)).ToArray();
            }
            var battery=Open(home.X,home.Y,Hull.Heavy).First();
            int empty=game.StageLandmarkActor(seat,Hull.Heavy,battery.X,battery.Y);
            game.StageEmptyMagazine(empty);
            // Pressure includes pursuit range. Keep the actual battery and
            // opening hands out of direct fire so service is a legal choice
            // in all three worlds, including the newly disclosed patrol.
            var service=game.View(seat).Units.Where(c=>c.Seat==seat &&
                (c.Id==empty || c.Kind==Hull.Worker && c.State==Work.Idle)).ToArray();
            bool Flank(int x,int y)
            {
                var patrol=new Contact(game.Scale){Seat=other,Kind=Hull.Patrol,X=x,Y=y};
                return service.All(c=>!RidgeTargeting.Within(map,patrol,c.X,c.Y,cfg.Reach(Hull.Patrol)));
            }
            int contested=0;
            (int X,int Y) front=default;
            for(int id=0;id<map.SiteTotal;id++)
            {
                if(map.WetNode(id) || view.Remaining[id]<=0 || !map.TrySite(id,out var supply) ||
                    !map.MainlandAccess(view.HomePad,supply.X,supply.Y)) continue;
                var points=Open(supply.X,supply.Y,legal:Flank,count:attackers+1);
                if(points.Length<2) continue;
                game.StageLandmarkActor(seat,Hull.Patrol,points[0].X,points[0].Y);
                foreach(var p in points.Skip(1)) game.StageLandmarkActor(other,Hull.Patrol,p.X,p.Y);
                if(contested==0) front=points[0];
                contested++;
            }
            var remote=Open(away.X,away.Y);
            Require(contested>0 && remote.Length>=2,"Missing legal dense pressure sites or concealed destinations");
            int hidden=game.StageLandmarkActor(other,Hull.Patrol,remote[0].X,remote[0].Y);
            using var setup=Scenario.Record(game);
            var source=setup.Capture();
            source.Verify();
            var first=source.Fork(game.Tick);
            var moved=source.Fork(game.Tick);
            var disclosed=source.Fork(game.Tick);
            moved.StageReach(hidden,remote[^1]);
            var shown=Open(front.X,front.Y,legal:(x,y)=>Flank(x,y) && disclosed.PressureStand(hidden,x,y)).First();
            disclosed.StageReach(hidden,shown);
            var changed=source.Fork(game.Tick);
            int beforeSight=changed.CheckThreatSight(seat,shown);
            changed.StageReach(hidden,shown);
            Require(changed.CheckThreatSight(seat,shown)==beforeSight+1,"Missing revealed patrol");
            changed.StageReach(hidden,remote[0]);
            Require(changed.View(seat).ReportedContact(hidden)==null &&
                changed.CheckThreatSight(seat,shown)==beforeSight,"Hidden patrol retained threat pressure");
            var old=Actor(first,other,hidden);
            var now=Actor(moved,other,hidden);
            Require(cfg.Fog && (old.X,old.Y)!=(now.X,now.Y) &&
                first.View(seat).ReportedContact(hidden)==null && moved.View(seat).ReportedContact(hidden)==null &&
                disclosed.View(seat).ReportedContact(hidden)!=null,"Invalid pressure visibility differential");

            (byte[] Before,byte[] After,MatchInput[] Inputs,byte[] Memory,int Guns,int Guards,int Nearby) Decide(Duel branch)
            {
                var before=branch.View(seat);
                byte[] report=SeatPacket(before);
                using var recording=Scenario.Record(branch);
                int assigned=branch.AuditedAssignments(seat);
                var match=recording.Capture();
                match.Verify();
                var inputs=match.Inputs.Where(i=>i.Seat==seat).ToArray();
                var orders=inputs.Where(i=>i.Origin==InputOrigin.Controller &&
                    i.Order.Action==Maneuver.Resupply && i.Order.X==empty).ToArray();
                Require(orders.Count(i=>i.Accepted)==1,
                    $"Expected one accepted pressure service order for {empty}, attempts={orders.Length}");
                int courier=orders.Single(i=>i.Accepted).Order.Unit;
                var counts=branch.CheckServicePressure(before,empty,courier);
                Console.WriteLine($"Pressure service {courier}->{empty}, escrow={cfg.PackCost}, visible guns={counts.Guns}");
                Require(assigned==counts.Guards,"Serviced gun retained an army assignment");
                return (report,SeatPacket(branch.View(seat)),inputs,branch.OpponentBytes(seat),
                    counts.Guns,counts.Guards,counts.Nearby);
            }
            var a=Decide(first);
            var b=Decide(moved);
            var red=Decide(disclosed);
            Require(a.Before.SequenceEqual(b.Before) && a.After.SequenceEqual(b.After) && a.Memory.SequenceEqual(b.Memory) &&
                a.Inputs.Length==b.Inputs.Length && a.Inputs.Zip(b.Inputs,(left,right)=>SameReceipt(left,right)).All(same=>same) &&
                (a.Guns,a.Guards,a.Nearby)==(b.Guns,b.Guards,b.Nearby),
                "A hidden patrol changed indexed pressure, the acting report, commands, acceptance or memory");
            Require(!a.Before.SequenceEqual(red.Before) && red.Guns==a.Guns+1,
                "A newly visible patrol escaped the report or indexed threat control");
            Console.WriteLine($"PASS indexed pressure privacy guns={a.Guns}->{red.Guns}, guards={a.Guards+1}->{a.Guards}, " +
                $"support at service={a.Nearby+1}->{a.Nearby}, concealed orders and memory identical");
        }

        // Deliberate damage fixture. Train the same clinic operators with
        // legal service orders, then let fresh controllers choose the shift.
        private static void ClinicAssignments()
        {
            const int seat=0, operators=3;
            int n=Duel.IndexedRoster;
            var cfg=CapacityRules(("capacity",n+RidgeCapacity.OpeningMobiles(RidgeConfig.Standard)+operators),
                ("thinkTicks",RidgeConfig.Setting(GridField("thinkTicks")).Min),
                ("repairTicks",RidgeConfig.Setting(GridField("repairTicks")).Min),
                ("basePower",RidgeConfig.Setting(GridField("basePower")).Max));
            var game=CapacityGame(cfg,solo:false);
            CapacityStart(game);
            var hq=Own(game,seat,Hull.Base);
            int last=0,operatorId=0;
            var view=game.View(seat);
            // Search the HQ's connected mainland nearest first. Three staffed
            // foundations need not fit within a few relay radii of the HQ.
            int Distance((int X,int Y) p)=>Math.Max(Math.Abs(p.X-hq.X),Math.Abs(p.Y-hq.Y));
            var points=view.Layout.MainlandSites(view.HomePad).OrderBy(Distance).ToArray();
            // Two quiet full passes precede the active clinic. Require
            // non-overlapping service areas and free operator access.
            var size=game.Scale.Site(Hull.Clinic);
            int reach=cfg.RelaySight+game.Scale.Radius(Hull.Worker);
            var sites=new System.Collections.Generic.List<(int X,int Y)>();
            foreach(var point in points)
            {
                if(Distance(point)<2*cfg.RelaySight ||
                    sites.Any(p=>Math.Abs(p.X-point.X)<=2*(size.HalfX+reach) &&
                        Math.Abs(p.Y-point.Y)<=2*(size.HalfY+reach)))
                    continue;
                var lot=new RidgeSite(0,seat,Hull.Clinic,point.X,point.Y,scale:game.Scale);
                if(!view.Layout.Fits(lot) || RidgeSiting.InUse(view,lot,-1)) continue;
                foreach(var stand in lot.WorkFrontage(view.Layout))
                {
                    if(!game.OpenProjectStand(Hull.Worker,stand.X,stand.Y) ||
                        !RidgeActions.CivicReach(view.Layout,lot,
                            new RidgeSite(0,seat,Hull.Worker,stand.X,stand.Y,scale:game.Scale),cfg.RelaySight))
                        continue;
                    last=game.StageScaleActor(seat,Hull.Clinic,point);
                    operatorId=game.StageLandmarkActor(seat,Hull.Worker,stand.X,stand.Y);
                    CivicAction(game,seat,last,FieldOp.Service,operatorId);
                    sites.Add(point);
                    view=game.View(seat);
                    break;
                }
                if(sites.Count==operators) break;
            }
            Require(sites.Count==operators,$"Clinic foundations with access on {view.Layout.Code}: {sites.Count}/{operators}");
            Advance(game,cfg.ThinkTicks);
            view=game.View(seat);
            var clinics=view.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Clinic).ToArray();
            Require(cfg.PlanDue(game.Tick) && clinics.Length==operators,$"Clinic plan tick {game.Tick}, sites {clinics.Length}");
            foreach(var clinic in clinics)
                Require(clinic.Detail.Deployed && clinic.Detail.Mode==FieldOp.Treat && !clinic.Detail.Offline &&
                    view.ReportedContact(clinic.Detail.Target)?.Detail.Target==clinic.Id,
                    $"Clinic {clinic.Id} mode={clinic.Detail.Mode}, operator={clinic.Detail.Target}, " +
                    $"deployed={clinic.Detail.Deployed}, power={view.PowerUsed}/{view.PowerSupply}");
            int health=Actor(game,seat,operatorId).Maximum;
            int remote=0;
            bool Reaches(Contact clinic,int x,int y) => RidgeActions.CivicReach(view.Layout,
                new RidgeSite(clinic),new RidgeSite(0,seat,Hull.Worker,x,y,scale:game.Scale),cfg.RelaySight);
            foreach(var p in points)
            {
                int goal=p.X+RidgeLayout.Clearance;
                if(clinics.Any(c=>Reaches(c,p.X,p.Y)) || !game.OpenProjectStand(Hull.Worker,p.X,p.Y) ||
                    !game.OpenProjectStand(Hull.Worker,goal,p.Y) ||
                    !RidgeConvoy.Clear(view.Layout,Hull.Worker,p.X,p.Y,goal,p.Y)) continue;
                int id=game.StageLandmarkActor(seat,Hull.Worker,p.X,p.Y);
                // A direct march reserves the worker for its own orders. The
                // patient still participates in both complete repair scans.
                Scenario.Order(game,seat,new Directive(Maneuver.March,id,goal,p.Y,flags:OrderFlags.Direct|OrderFlags.Exact));
                game.DamagePost(id,health-1);
                if(++remote==n) break;
            }
            Require(remote==n,$"Local clinic cohort on {view.Layout.Code}: {remote}/{n}");
            game.DamagePost(operatorId,health-1);
            var patients=game.View(seat).Units.Where(c=>c.Seat==seat && c.Health<c.Maximum).ToArray();
            Require(patients.Length==n+1 && patients.All(c=>c.Kind==Hull.Worker && c.BuildTicks==0 &&
                c.Crew.Members>=CrewInfo.Complement(c.Kind) && (c.Id==operatorId ||
                c.State==Work.Move && (c.Flags&OrderFlags.Direct)!=0)) &&
                clinics.All(clinic=>patients.All(p=>Reaches(clinic,p.X,p.Y)==(clinic.Id==last && p.Id==operatorId))),
                "Expected two quiet clinics and one injured operator in reach of the last clinic alone");
            using var setup=Scenario.Record(game);
            var source=setup.Capture();
            source.Verify();
            var indexed=source.Fork(game.Tick);
            var direct=source.Fork(game.Tick);
            direct.ForcePressureScan();
            using var actual=Scenario.Record(indexed);
            using var expected=Scenario.Record(direct);
            foreach(var branch in new[]{indexed,direct}) branch.ThinkSelectedControllers(new[]{seat});
            var a=actual.Capture();
            var b=expected.Capture();
            a.Verify(); b.Verify();
            source.Fork(game.Tick).CheckClinicCuts(seat,operatorId,health);
            Require(indexed.RepairBuilds>0 && direct.RepairBuilds==0 &&
                a.Inputs.Any(row=>row.Accepted && row.Order.Action==Maneuver.Operate && row.Order.Unit==last &&
                    row.Order.X==(int)FieldOp.Repair) && a.Encode().SequenceEqual(b.Encode()) &&
                indexed.SaveState().SequenceEqual(direct.SaveState()),
                $"Clinic choice diverged or absent, builds={indexed.RepairBuilds}/{direct.RepairBuilds}, inputs={a.InputCount}");
            Console.WriteLine($"PASS fresh clinic assignments, damaged={n+1}, indexed={indexed.RepairBuilds}, direct archive identical");
        }

        internal static void ControllerSettlementBoundary()
        {
            const int seat=0;
            var setup=CapacityGame(CapacityRules(("startAlloy",1200),("fog",1)),solo:false);
            CapacityStart(setup);
            Order(setup,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            int worker=RidgeHomestead.OpeningId(seat,setup.Deployment!.Home(seat).Hauler);
            var view=setup.View(seat);
            int node=RidgeLayout.HomeNode(view.HomePad);
            Order(setup,seat,Maneuver.Gather,worker,node);
            Require(setup.Config.PlanDue(setup.Tick) && Actor(setup,seat,worker).State==Work.Gather,
                "Expected the first planning cut with a real gathering worker.");
            var opening=setup.CaptureCheckpoint();

            var normal=opening.Restore();
            var retry=opening.Restore();
            using (var expected=normal.Record(1,1))
            using (var actual=retry.Record(1,1))
            {
                var before=retry.SaveState();
                retry.FaultBeforeControllerSettlement();
                Require(actual.Error==null && actual.InputCount==0 && before.SequenceEqual(retry.SaveState()),
                    "A preparation failure changed the live or recorded opening.");
                retry.ThinkControllers(watch:true);
                normal.ThinkControllers(watch:true);
                var wanted=expected.Capture();
                var got=actual.Capture();
                wanted.Verify();
                got.Verify();
                Require(got.Inputs.Count(i=>i.Origin==InputOrigin.Decision)==retry.SeatCount &&
                    wanted.Encode().SequenceEqual(got.Encode()) &&
                    normal.SaveState().SequenceEqual(retry.SaveState()),
                    "Retry did not preserve the normal ordered controller outcome.");
            }

            var broken=opening.Restore();
            using var journal=broken.Record(1,1);
            var sealedState=broken.SaveState();
            broken.FaultDuringControllerSettlement(seat,worker,node,journal);
            var recovered=journal.LastValid();
            recovered.Verify();
            Require(recovered.EndTick==setup.Tick && recovered.InputCount==0 &&
                recovered.Fork(setup.Tick).SaveState().SequenceEqual(sealedState),
                "Interrupted settlement changed its independently verified prior cut.");

            bool Refuses(Action read)
            {
                try { read(); return false; }
                catch (InvalidOperationException) { return true; }
            }
            Require(journal.Error!=null && journal.PublishTimeline()==null &&
                Refuses(()=>broken.View(seat)) && Refuses(()=>broken.CaptureCheckpoint()) &&
                Refuses(()=>broken.ThinkControllers(watch:true)) && Refuses(broken.Step),
                "Interrupted controller settlement exposed or continued its unfinished cut.");
            Console.WriteLine("PASS retryable preparation and interrupted live controller settlement");
        }

        internal static void RidgeDecisionChecks()
        {
            Scenario.Isolated(ControllerSettlementBoundary);
            Duel.CheckGuardShortlist();
            ClinicAssignments();
            PressurePrivacy();
            PressureOrders();
            var cfg=CapacityRules(("startAlloy",1200),("fog",1),("thinkTicks",30),("reactionTicks",15));
            var d=CapacityGame(cfg,solo:false);
            using var tape=Scenario.Record(d,30,15,seed:68231);
            CapacityStart(d);
            d.Step();
            Until(d,cfg.ThinkTicks,()=>cfg.PlanDue(d.Tick),"No planning boundary");
            var source=tape.Capture();
            source.Verify();
            int tick=d.Tick;
            Require(cfg.PlanDue(tick),"Expected the common planning boundary");
            foreach(int seat in new[]{0,1})
            {
                int other=(1-seat);
                int home=Own(d,seat,Hull.Base).Id;
                int rival=Own(d,other,Hull.Base).Id;
                FireSearchChecks(cfg,seat);
                d.CheckPickupSlots(d.View(seat));
                Duel.CheckSalvageReport(d.View(seat));
                var report=d.View(seat);
                Duel.CheckAlertReport(report);
                var packet=SeatPacket(report);
                var workers=report.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker).Select(c=>c.Id).ToHashSet();
                Require(!report.Units.Any(c=>c.Id==rival) && workers.Count!=0,"Opening needs hidden opponent and local workers");
                var price=Scenario.Fork(source,tick);
                Require(price.DecisionBudget(seat,home),"Stale price, ownership or queue after accepted command");

                var active=source.Fork(tick);
                var hidden=source.Fork(tick);
                var cancelled=source.Fork(tick);
                using var normal=Scenario.Record(active,15,15);
                using var privateJob=Scenario.Record(hidden,15,15);
                using var refund=Scenario.Record(cancelled,15,15);
                Order(hidden,other,Maneuver.Train,rival,(int)Hull.Worker);
                Order(cancelled,seat,Maneuver.Train,home,(int)Hull.Worker);
                int job=Actor(cancelled,seat,home).Jobs.Single().Id;
                Order(cancelled,seat,Maneuver.CancelJob,home,job);
                Require(SeatPacket(hidden.View(seat)).SequenceEqual(packet) &&
                    cancelled.View(seat).Stock==report.Stock && cancelled.View(seat).Rare==report.Rare &&
                    Actor(cancelled,seat,home).Queued==0,"Hidden order disclosed or cancellation changed available funds");
                for(int i=0;i<cfg.ThinkTicks*2;i++)
                {
                    active.Think(seat); hidden.Think(seat); cancelled.Think(seat);
                    active.Step(); hidden.Step(); cancelled.Step();
                }
                (int Tick,Directive Order,bool Accepted)[] Orders(MatchRecording history)
                {
                    var m=history.Capture();
                    m.Verify();
                    return m.Inputs.Where(x=>x.Seat==seat && x.Origin==InputOrigin.Controller)
                        .Select(x=>(x.Tick,x.Order,x.Accepted)).ToArray();
                }
                var expected=Orders(normal);
                var assignments=expected.Where(x=>x.Accepted && workers.Contains(x.Order.Unit)).ToArray();
                Require(assignments.Any(x=>x.Tick==tick) && expected.SequenceEqual(Orders(privateJob)) &&
                    expected.SequenceEqual(Orders(refund)) &&
                    active.OpponentBytes(seat).SequenceEqual(hidden.OpponentBytes(seat)) &&
                    active.OpponentBytes(seat).SequenceEqual(cancelled.OpponentBytes(seat)) &&
                    active.View(seat).Stock==cancelled.View(seat).Stock &&
                    active.View(seat).Rare==cancelled.View(seat).Rare &&
                    SeatPacket(report).SequenceEqual(packet),
                    "Hidden rival or cancelled job changed autonomous decisions, timing, memory or funds");
                Console.WriteLine($"PASS seat {seat}, seed 68231, {expected.Length} autonomous attempts, " +
                    $"{assignments.Length} worker orders, first at {assignments[0].Tick}, hidden and cancelled branches identical");
            }
        }
    }
}
