#nullable enable
using System;
using System.Collections.Generic;
using Subject = Crossing.RidgeSelection.Subject;
using Target = Crossing.RidgeSelection.Target;
using UnityEngine;

namespace Crossing
{
    // Shared by the pointer hint, the actual click and the offscreen player.
    // This is an intent preview. Only the server can reserve a site, spend or fire.
    internal static class RidgeOrders
    {
        private const int Pitch=1800, Mixed=2102;

        internal readonly struct Order
        {
            internal readonly Target Target;
            internal readonly Maneuver Action;
            internal readonly int X, Y, Eligible, WorkerId;
            internal readonly string Hint;
            internal bool Allowed => Eligible>0;
            internal Order(string reason)
            { Target=default; Action=default; X=Y=Eligible=WorkerId=0; Hint=reason; }
            internal Order(Target target,Maneuver action,int x,int y,int count,string hint,int worker=0)
            { Target=target; Action=action; X=x; Y=y; Eligible=count; Hint=hint; WorkerId=worker; }
        }

        private static bool Active(DuelView v) => v.Map==Arena.Ridge && v.Tick>0 && v.Winner<0;
        private static bool Includes(IReadOnlyCollection<int> ids,int id)
        {
            if (ids is HashSet<int> set) return set.Contains(id);
            foreach (int key in ids) if (key==id) return true;
            return false;
        }

        private static bool Selected(DuelView v,IReadOnlyCollection<int> ids,Contact c) =>
            c.Seat==v.Seat && c.Health>0 && c.BuildTicks==0 && Includes(ids,c.Id);

        // Placement mode represents a kind. The final click resolves the
        // actual site. A busy forward pad cannot disable an empty inland one.
        internal static int PadFor(DuelView v,Hull kind)
        {
            int fallback=-1,open=-1;
            for (int pad=0;pad<RidgeLayout.PadCount;pad++)
            {
                if (!RidgeLayout.Allowed(v.Seat,v.HomePad,pad) || RidgeLayout.Structure(pad)!=kind) continue;
                fallback=pad;
                bool busy=false,resume=false;
                foreach(var u in v.Units)
                {
                    if (u.Seat!=v.Seat || u.Health<=0 || u.Pad!=pad) continue;
                    if (u.Kind==Hull.Worker) busy|=u.State==Work.Build;
                    else if (u.Kind==kind)
                    {
                        resume=u.BuildTicks>0;
                        busy|=!resume;
                    }
                }
                if (busy) continue;
                if (resume) return pad;
                if (open<0) open=pad;
            }
            return open>=0 ? open : fallback;
        }

        internal static string Name(Hull kind) => kind switch
        {
            Hull.Base=>"HQ", Hull.Patrol=>"guard", Hull.Heavy=>"heavy", Hull.Depot=>"depot",
            Hull.Tower=>"tower", Hull.Worker=>"worker", Hull.Scout=>"scout", _=>"lead"
        };

        private static bool Affordable(DuelView v,Hull kind) =>
            v.Stock>=v.Config.Price(kind) && v.Rare>=v.Config.RareCost(kind);

        private static Contact? Producer(DuelView v,IReadOnlyCollection<int> ids,Hull kind)
        {
            if (!Active(v) || !(kind==Hull.Worker || kind==Hull.Patrol || kind==Hull.Heavy || kind==Hull.Scout)) return null;
            bool conversion=kind==Hull.Worker && RidgeEconomy.CanRetrain(v);
            if (!conversion && !Affordable(v,kind)) return null;
            int used=v.Residents.Length;
            Contact? producer=null;
            foreach (var u in v.Units)
            {
                if (u.Seat!=v.Seat || u.Health<=0) continue;
                used+=RidgeStats.Mobile(u.Kind) ? 1 : u.Queued;
                if (!Selected(v,ids,u) || u.Id==v.ResearchSite || !RidgeAdvance.CanTrain(v,u.Kind,kind) ||
                    u.Queued>=v.Config.QueueLimit) continue;
                if (producer==null || u.Queued<producer.Queued ||
                    (u.Queued==producer.Queued && u.Id<producer.Id)) producer=u;
            }
            return conversion || used<v.Config.Capacity ? producer : null;
        }

        internal static bool CanTrain(DuelView v,IReadOnlyCollection<int> ids,Hull kind) =>
            Producer(v,ids,kind)!=null;

        internal static int Train(DuelView v,IReadOnlyCollection<int> ids,Hull kind,Func<Directive,bool> send)
        {
            var producer=Producer(v,ids,kind);
            int donor=kind==Hull.Worker ? Math.Max(0,RidgeEconomy.RetrainId(v)) : 0;
            return producer!=null && send(new Directive(Maneuver.Train,producer.Id,(int)kind,donor)) ? 1 : 0;
        }

        internal static bool Study(DuelView v,IReadOnlyCollection<int> ids,int siteId,int project,
                                   Func<Directive,bool> send)
        {
            var site=RidgeSelection.Find(v,siteId);
            if (!Active(v) || site==null || !Selected(v,ids,site) || site.Kind!=Hull.Depot ||
                project<1 || project>RidgeAdvance.LastProject || !RidgeAdvance.CanStudy(v,site,project)) return false;
            return send(new Directive(Maneuver.Research,site.Id,project));
        }

        internal static bool CancelStudy(DuelView v,IReadOnlyCollection<int> ids,int siteId,Func<Directive,bool> send)
        {
            var site=RidgeSelection.Find(v,siteId);
            if (!Active(v) || site==null || !Selected(v,ids,site) || site.Kind!=Hull.Depot ||
                v.Research==0 || v.ResearchSite!=siteId) return false;
            return send(new Directive(Maneuver.CancelResearch,site.Id));
        }

        internal static bool CanStop(DuelView v,IReadOnlyCollection<int> ids)
        {
            if (Active(v))
                foreach (var u in v.Units) if (Selected(v,ids,u)) return true;
            return false;
        }

        internal static int Stop(DuelView v,IReadOnlyCollection<int> ids,Func<Directive,bool> send)
        {
            int n=0;
            if (Active(v))
                foreach (var u in v.Units)
                {
                    if (!Selected(v,ids,u)) continue;
                    if (!send(new Directive(Maneuver.Stop,u.Id))) break;
                    n++;
                }
            return n;
        }

        private static long Distance2(long dx,long dy) => dx*dx+dy*dy;

        private static bool CanAttack(DuelView v,Contact u,Contact target)
        {
            int range=u.Reach;
            if (range==0 || u.Seat==target.Seat || target.Health<=0) return false;
            return RidgeStats.Mobile(u.Kind) || (Distance2(u.X-target.X,u.Y-target.Y)<=(long)range*range &&
                v.Layout.Visible(u.X,u.Y,target.X,target.Y));
        }

        // One worker per job. Keep an existing repair assignment stable.
        private static Contact? Worker(DuelView v,IReadOnlyCollection<int> ids,int x,int y,
                                       int repair=-1,int alloy=0,int rare=0)
        {
            Contact? best=null;
            long nearest=long.MaxValue;
            foreach (var u in v.Units)
            {
                if (u.Kind!=Hull.Worker || u.Id==repair || !Selected(v,ids,u)) continue;
                if (repair>0 && u.State==Work.Repair && u.RepairId==repair) return u;
                // Only this worker's unspent reservation is returned when
                // switching jobs. A paid foundation is never refunded.
                if (v.Stock+u.PaidAlloy<alloy || v.Rare+u.PaidRare<rare) continue;
                long cost=Distance2(u.X-x,u.Y-y);
                // Prefer an idle builder to interrupting an active delivery.
                if (repair<0 && u.State!=Work.Idle) cost+=1L<<35;
                if (repair<0 && (u.Cargo>0 || u.State==Work.Build || u.State==Work.Repair)) cost+=1L<<36;
                if (cost<nearest || (cost==nearest && best!=null && u.Id<best.Id))
                { nearest=cost; best=u; }
            }
            return best;
        }

        private static Order Repair(DuelView v,IReadOnlyCollection<int> ids,Contact target)
        {
            if (RidgeStats.Mobile(target.Kind) && target.State!=Work.Idle)
                return new Order("Stop the damaged unit before sending a worker.");
            var worker=Worker(v,ids,target.X,target.Y,target.Id,v.Config.RepairCost);
            if (worker==null) return new Order(v.Stock<v.Config.RepairCost ?
                $"Repairs require {v.Config.RepairCost} alloy." : "Select a different worker to make repairs.");
            foreach (var u in v.Units)
                if (u.Seat==v.Seat && u.State==Work.Repair && u.RepairId==target.Id && u.Id!=worker.Id)
                    return new Order($"Worker #{u.Id} is already repairing this target.");
            string hint=$"Repair {Name(target.Kind)} #{target.Id}   ·   {v.Config.RepairCost} alloy per patch of up to {v.Config.RepairAmount} HP";
            return new Order(new Target(Subject.Unit,target.Id),Maneuver.Repair,target.Id,0,1,hint,worker.Id);
        }

        internal static Order Build(DuelView v,IReadOnlyCollection<int> ids,int pad,Hull? requested=null)
        {
            if (!Active(v) || (uint)pad>=RidgeLayout.PadCount || !RidgeLayout.Allowed(v.Seat,v.HomePad,pad))
                return new Order("Choose an available pad on your bank.");
            Hull kind=RidgeLayout.Structure(pad);
            if (requested.HasValue && requested!=kind)
                return new Order($"Choose the {Name(requested.Value)} pad. Esc cancels placement.");
            int foundation=0;
            foreach (var u in v.Units)
            {
                if (u.Seat!=v.Seat || u.Pad!=pad || u.Health<=0) continue;
                if (u.State==Work.Build && u.Kind==Hull.Worker) return new Order("A worker is already building here.");
                if (u.Kind!=kind) continue;
                if (u.BuildTicks==0) return new Order("This pad is occupied.");
                foundation=u.Id;
            }
            bool resume=foundation>0;
            var p=v.Layout.Pad(pad);
            int cost=resume ? 0 : v.Config.Price(kind),rare=resume ? 0 : v.Config.RareCost(kind);
            var worker=Worker(v,ids,p.X,p.Y,alloy:cost,rare:rare);
            if (worker==null)
                return new Order(v.Stock<cost || v.Rare<rare ? $"Requires {cost} alloy and {rare} rare." :
                    $"Select a worker for the {Name(kind)}.");
            string hint=resume ? $"Resume {Name(kind)}" : $"Build {Name(kind)}   ·   {cost} alloy   {rare} rare";
            var target=resume ? new Target(Subject.Unit,foundation) : new Target(Subject.Pad,pad);
            return new Order(target,Maneuver.Build,pad,(int)kind,1,hint,worker.Id);
        }

        internal static Order Resolve(RidgeField field,DuelView v,IReadOnlyCollection<int> ids,
                                      Vector2 pixel,Hull? placement=null) =>
            Resolve(v,ids,RidgeSelection.TargetAt(field,v,pixel),placement);

        internal static Order Resolve(DuelView v,IReadOnlyCollection<int> ids,Target target,Hull? placement=null)
        {
            if (!Active(v)) return new Order("Match inactive.");
            var picked=target.What==Subject.Unit ? RidgeSelection.Find(v,target.Id) : null;
            if (target.What==Subject.Unit && picked==null) return new Order("Contact lost.");
            if (target.What==Subject.Pad) return Build(v,ids,target.Id,placement);
            if (picked!=null && picked.Seat==v.Seat && picked.BuildTicks>0)
                return Build(v,ids,picked.Pad,placement);
            if (placement.HasValue)
                return new Order($"Left-click the {Name(placement.Value)} pad. Esc or right-click cancels.");
            if (target.What==Subject.Node)
            {
                int node=target.Id;
                if (!RidgeSelection.KnownNode(v,node)) return new Order("Choose a visible deposit.");
                string resource=RidgeLayout.IsRare(v.Layout.Site(node).Type) ? "rare" : "alloy";
                int workers=0;
                foreach (var u in v.Units)
                    if (Selected(v,ids,u) && u.Kind==Hull.Worker && (u.Cargo>0 || v.Remaining[node]!=0)) workers++;
                if (v.Remaining[node]==0)
                    return workers==0 ? new Order("Deposit exhausted. Choose another source.") :
                        new Order(target,Maneuver.Gather,node,0,workers,"Return the last load to a working depot");
                if(workers==0 && v.Layout.Site(node).Seat==v.Seat)
                {
                    int supply=0;
                    foreach(var u in v.Units)
                        if(Selected(v,ids,u) && u.BuildTicks==0 && RidgeStanding.Producer(u.Kind)) supply++;
                    if(supply>0) return new Order(target,Maneuver.RallyNode,node,0,supply,$"New workers gather {resource} from here");
                }
                if (workers==0) return new Order($"Select workers to gather {resource}.");
                return new Order(target,Maneuver.Gather,node,0,workers,$"Gather {resource}   ·   {workers} selected");
            }
            if (picked!=null)
            {
                if (picked.Seat==v.Seat && picked.Health<picked.Maximum) return Repair(v,ids,picked);
                if (picked.Seat==v.Seat)
                    return new Order($"Left-click to select {Name(picked.Kind)}   ·   {picked.Health} / {picked.Maximum} HP");
                int attackers=0;
                foreach (var u in v.Units)
                    if (Selected(v,ids,u) && CanAttack(v,u,picked)) attackers++;
                if (attackers==0) return new Order("Select fighters or an armed building in range.");
                return new Order(target,Maneuver.Attack,picked.Id,0,attackers,
                    $"Attack {Name(picked.Kind)}   ·   {picked.Health} / {picked.Maximum} HP");
            }
            if (target.What!=Subject.Ground || v.Layout.Blocked(target.X,target.Y))
                return new Order("Choose open ground or a crossing.");
            int mobile=0,producers=0;
            foreach (var u in v.Units)
            {
                if (!Selected(v,ids,u)) continue;
                if (RidgeStats.Mobile(u.Kind)) mobile++;
                if (u.Kind==Hull.Base || u.Kind==Hull.Depot) producers++;
            }
            if (mobile>0) return new Order(target,Maneuver.March,target.X,target.Y,mobile,
                mobile==1 ? "Move" : $"Move formation   ·   {mobile} units");
            if (producers>0) return new Order(target,Maneuver.Rally,target.X,target.Y,producers,"Set rally point");
            return new Order("Select units to move, or a producer to set a rally point.");
        }

        // Recheck both actor and target against the latest authorized state.
        // A stale enemy ID cannot become a march at its last known position.
        internal static int Issue(DuelView v,IReadOnlyCollection<int> ids,Order order,Func<Directive,bool> send)
        {
            if (!order.Allowed) return 0;
            var current=Resolve(v,ids,order.Target);
            if (!current.Allowed || current.Action!=order.Action || current.X!=order.X || current.Y!=order.Y) return 0;
            if (current.Action==Maneuver.March) return Write(v,ids,current.X,current.Y,send);
            if (current.Action==Maneuver.Build || current.Action==Maneuver.Repair)
            {
                if (current.WorkerId!=order.WorkerId || current.Target.What!=order.Target.What ||
                    current.Target.Id!=order.Target.Id) return 0;
                return send(new Directive(current.Action,current.WorkerId,current.X,current.Y)) ? 1 : 0;
            }
            var target=current.Action==Maneuver.Attack ? RidgeSelection.Find(v,current.X) : null;
            int count=0;
            foreach (var u in v.Units)
            {
                if (!Selected(v,ids,u)) continue;
                bool eligible=current.Action switch
                {
                    Maneuver.Gather=>u.Kind==Hull.Worker && (u.Cargo>0 || v.Remaining[current.X]!=0),
                    Maneuver.Attack=>target!=null && CanAttack(v,u,target),
                    Maneuver.RallyNode=>RidgeStanding.Producer(u.Kind) && u.BuildTicks==0,
                    Maneuver.Rally=>u.Kind==Hull.Base || u.Kind==Hull.Depot,
                    _=>false
                };
                if (!eligible) continue;
                if (!send(new Directive(current.Action,u.Id,current.X,current.Y))) break;
                count++;
            }
            return count;
        }

        // The server enforces physical separation. Retain Ridge's existing
        // diamond assignment, with the lead identified by role instead of ID.
        public static int Write(DuelView view,IReadOnlyCollection<int> ids,int x,int y,Func<Directive,bool> send)
        {
            if (!Active(view) || ids.Count==0 || view.Layout.Blocked(x,y)) return 0;
            var pending=new List<Contact>(Math.Min(ids.Count,RidgeEconomy.Capacity));
            var reserved=new List<(int x,int y,int clearance)>();
            long sx=0,sy=0;
            foreach (var unit in view.Units)
            {
                if (unit.Seat!=view.Seat || unit.Health<=0 || !RidgeStats.Mobile(unit.Kind)) continue;
                if (Selected(view,ids,unit))
                {
                    if (unit.Kind==Hull.Lead) pending.Insert(0,unit);
                    else pending.Add(unit);
                    sx+=unit.X;
                    sy+=unit.Y;
                }
                else reserved.Add((unit.TargetX,unit.TargetY,unit.Kind==Hull.Lead ? Mixed : Pitch));
            }
            if (pending.Count==0) return 0;
            if (pending.Count==1) return send(new Directive(Maneuver.March,pending[0].Id,x,y)) ? 1 : 0;
            int count=pending.Count;
            int originX=(int)(sx/count),originY=(int)(sy/count);
            for (int ring=0;pending.Count>0 && ring<=24;ring++)
            for (int k=0;k<Math.Max(1,4*ring) && pending.Count>0;k++)
            {
                int b=k%Math.Max(1,ring),a=ring-b;
                (int dx,int dy)=(k/Math.Max(1,ring)) switch
                {
                    0=>(a,b),1=>(-b,a),2=>(-a,-b),_=>(b,-a)
                };
                int tx=x+(view.Seat==0 ? -dx : dx)*Pitch,ty=y+dy*Pitch;
                if (view.Layout.Blocked(tx,ty)) continue;
                bool lead=pending[0].Kind==Hull.Lead;
                bool occupied=false;
                foreach (var slot in reserved)
                {
                    int clearance=lead ? Mixed : slot.clearance;
                    if (Distance2(tx-slot.x,ty-slot.y)<clearance*clearance) { occupied=true; break; }
                }
                if (occupied) continue;
                int best=0;
                if (!lead)
                {
                    long cost=long.MaxValue;
                    for (int j=0;j<pending.Count;j++)
                    {
                        long d=Distance2(pending[j].X-originX-(tx-x),pending[j].Y-originY-(ty-y));
                        if (d<cost) { cost=d; best=j; }
                    }
                }
                if (!send(new Directive(Maneuver.March,pending[best].Id,tx,ty))) return count-pending.Count;
                reserved.Add((tx,ty,lead ? Mixed : Pitch));
                pending.RemoveAt(best);
            }
            return count-pending.Count;
        }
    }
}
