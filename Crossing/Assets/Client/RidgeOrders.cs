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
    internal static partial class RidgeOrders
    {
        internal readonly struct Order
        {
            internal readonly Target Target;
            internal readonly Maneuver Action;
            internal readonly int X, Y, Eligible, WorkerId, Revision, Heading;
            internal readonly OrderFlags Flags;
            internal readonly string Hint;
            internal bool Allowed => Eligible>0;
            internal Order(string reason)
            { Target=default; Action=default; X=Y=Eligible=WorkerId=Revision=Heading=0; Flags=OrderFlags.None; Hint=reason; }
            internal Order(Target target,Maneuver action,int x,int y,int count,string hint,int worker=0,int revision=0,
                int heading=0,OrderFlags flags=OrderFlags.None)
            {
                Target=target; Action=action; X=x; Y=y; Eligible=count; Hint=hint;
                WorkerId=worker; Revision=revision; Heading=heading; Flags=flags;
            }
            internal Order WithIntent(OrderFlags flags) =>
                new Order(Target,Action,X,Y,Eligible,Hint,WorkerId,Revision,Heading,flags);
        }

        private static bool Active(DuelView v) => v.Map==Arena.Ridge && v.Tick>0 && v.Winner<0 && !v.PublicAudience && v.InPlay(v.Seat);
        private static bool Includes(IReadOnlyCollection<int> ids,int id)
        {
            if (ids is HashSet<int> set) return set.Contains(id);
            foreach (int key in ids) if (key==id) return true;
            return false;
        }

        private static bool Selected(DuelView v,IReadOnlyCollection<int> ids,Contact c) =>
            c.Seat==v.Seat && c.Health>0 && c.BuildTicks==0 && Includes(ids,c.Id);

        // A control grant covers movement and attacks only. Production,
        // construction, cargo and other private orders still require ownership.
        private static bool Commandable(DuelView v,IReadOnlyCollection<int> ids,Contact c) =>
            RidgeSelection.CanSelect(v,c) && c.BuildTicks==0 && Includes(ids,c.Id);

        // Placement mode represents a kind. The final click resolves the
        // actual site. A busy forward pad cannot disable an empty inland one.
        internal static int PadFor(DuelView v,Hull kind)
        {
            if (v.Layout.FreePlacement) return -1;
            int fallback=-1,open=-1;
            for (int pad=0;pad<RidgeLayout.PadCount;pad++)
            {
                if (!RidgeLayout.Allowed(v.BankOf(v.Seat),v.HomePad,pad) || RidgeLayout.Structure(pad)!=kind) continue;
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
            Hull.Tower=>"tower", Hull.Worker=>"worker", Hull.Scout=>"scout", Hull.Dock=>"dock",
            Hull.Skimmer=>"skimmer", Hull.Cutter=>"cutter", Hull.Ferry=>"ferry", Hull.Lead=>"lead",
            _=>RidgeDesigns.Added(kind) ? RidgeDesigns.Get(kind).Name : kind.ToString()
        };

        internal static bool CanTrain(DuelView v,IReadOnlyCollection<int> ids,Hull kind) =>
            CanTrain(v,ids,kind,RidgeRecruitment.From(v));

        internal static bool CanTrain(DuelView v,IReadOnlyCollection<int> ids,Hull kind,RidgeRecruitment roster) =>
            Active(v) && roster.Next(v,ids,kind,out _)!=null;

        internal static int Train(DuelView v,IReadOnlyCollection<int> ids,Hull kind,Func<Directive,bool> send)
        {
            if (!Active(v)) return 0;
            var producer=RidgeRecruitment.From(v).Next(v,ids,kind,out int donor);
            return producer!=null && send(new Directive(Maneuver.Train,producer.Id,(int)kind,donor)) ? 1 : 0;
        }

        internal static string OperationNeed(DuelView v,IReadOnlyCollection<int> ids,int id,FieldOp op,int target)
        {
            var actor=RidgeSelection.Find(v,id);
            if (!Active(v) || actor==null || !Selected(v,ids,actor)) return "Select a ready operator.";
            if (target!=0 && RidgeSelection.Find(v,target)==null) return "Contact lost. Choose a visible target.";
            return RidgeActions.Need(v,actor,op,target);
        }

        internal static bool Operate(DuelView v,IReadOnlyCollection<int> ids,int id,FieldOp op,int target,
            Func<Directive,bool> send,out string need)
        {
            need=OperationNeed(v,ids,id,op,target);
            return need.Length==0 && send(new Directive(Maneuver.Operate,id,(int)op,target));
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
                RidgeAdvance.StudyAt(v,site).Id==0) return false;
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

        // Preview, dispatch and private-plan replay use only friendly occupants
        // and inbound orders. A moving shelter doesn't become a new selection.
        internal static int ShelterRoom(DuelView v,Contact host)
        {
            if (host.Seat!=v.Seat || host.Health<=0 || host.BuildTicks!=0 || !RidgeShelter.Post(host.Kind) ||
                !host.HoldPost && (long)host.Health*100<(long)host.Maximum*v.Config.EvacPercent) return 0;
            int room=v.Config.Bunks;
            foreach (var r in v.Residents) if (r.Host==host.Id) room--;
            foreach (var u in v.Units) if (u.Seat==v.Seat && u.BoardingId==host.Id) room--;
            return Math.Max(0,room);
        }

        private static int BoardProcession(DuelView v,IReadOnlyCollection<int> ids,Contact host,
            Func<Directive,bool>? send=null)
        {
            int room=ShelterRoom(v,host),count=0;
            foreach (var u in v.Units)
            {
                if (count>=room) break;
                if (!Selected(v,ids,u) || u.BoardingId!=0 || !RidgeShelter.CanBoard(u.Kind,host.Kind)) continue;
                if (send!=null && !send(new Directive(Maneuver.Shelter,u.Id,host.Id))) break;
                count++;
            }
            return count;
        }

        private static bool LandRally(Hull kind) => kind!=Hull.Dock && RidgeEconomy.Trainer(kind);

        private static string DryGatherNeed(DuelView v,Contact u,int node) =>
            u.Kind==Hull.Worker ? (u.Cargo>0 || v.Remaining[node]!=0 ? "" : "Deposit exhausted.") :
            RidgeActions.HarvestReason(v,u,node);

        private static bool CanAttack(DuelView v,Contact u,Contact target) =>
            RidgeTargeting.CanAttack(v,u,target);

        internal static bool CanAppend(DuelView v,Contact actor,Directive order) =>
            actor.Id==order.Unit && RidgeSelection.CanSelect(v,actor) && actor.BuildTicks==0 &&
            RidgeStats.Mobile(actor.Kind) && RidgeStanding.Queueable(order.Action) &&
            (actor.Seat==v.Seat || RidgeActions.Delegable(order.Action) && (order.Action!=Maneuver.Attack ||
                RidgeSelection.Find(v,order.X) is Contact target && CanAttack(v,actor,target)));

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
                if (repair<0 && (u.State!=Work.Idle || u.Detail.Mode!=FieldOp.None)) cost+=1L<<35;
                if (repair<0 && (u.Cargo>0 || u.State==Work.Build || u.State==Work.Repair)) cost+=1L<<36;
                if (cost<nearest || (cost==nearest && best!=null && u.Id<best.Id))
                { nearest=cost; best=u; }
            }
            return best;
        }

        private static Order Repair(DuelView v,IReadOnlyCollection<int> ids,Contact target)
        {
            if (RidgeStats.Marine(target.Kind) && (target.State!=Work.Idle ||
                !RidgeFleet.TryBerth(v.Layout,target.X,target.Y,out _)))
                return new Order("Right-click your dock with the vessel first, then send a worker to repair it.");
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
            if (v.Layout.FreePlacement) return new Order("Choose a building, then click the ground.");
            if (!Active(v) || (uint)pad>=RidgeLayout.PadCount || !RidgeLayout.Allowed(v.BankOf(v.Seat),v.HomePad,pad))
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

        // The palette asks only about this crew and its budget. No map
        // coordinate or hidden obstacle enters the answer before a pick.
        internal static string BuildNeed(DuelView v,IReadOnlyCollection<int> ids,Hull kind)
        {
            if (!v.Layout.FreePlacement)
            {
                var legacy=Build(v,ids,PadFor(v,kind),kind);
                return legacy.Allowed ? "" : legacy.Hint;
            }
            if (!Active(v)) return "Match inactive.";
            string? reason=null;
            foreach (var u in v.Units)
            {
                if (u.Kind!=Hull.Worker || !Selected(v,ids,u)) continue;
                string need=RidgeSiting.Ready(v,u.Id,kind);
                if (need.Length==0) return "";
                reason??=need;
            }
            return reason ?? "Select a worker.";
        }

        // Prefer an idle worker, then the nearest available member. Keep
        // the selected ID, centre and rule revision for final validation.
        private static Order SiteOrder(DuelView v,IReadOnlyCollection<int> ids,Target target,
            Hull kind,Contact? foundation=null,int heading=0)
        {
            if (foundation==null && target.What!=Subject.Ground)
                return new Order(kind==Hull.Dock ? "Point at a clear shoreline with open water for a launch." :
                    "Point at terrain to preview the footprint.");
            int x=foundation?.X ?? target.X,y=foundation?.Y ?? target.Y;
            if (!DirectiveCodec.Bearing(heading) || !v.Layout.WorldScale && heading!=0)
                return new Order("Choose a valid heading.");
            var best=RidgeSiting.SelectBuilder(v,ids,kind,x,y,out string reason,foundation?.Id ?? 0,heading);
            if (best==null) return new Order(reason);
            string name=Name(kind);
            if (foundation!=null)
                return new Order(target,Maneuver.ResumeSite,foundation.Id,0,1,
                    $"Worker #{best.Id}   ·   Resume {name} #{foundation.Id}   ·   Already paid",best.Id,v.ConfigRevision);
            int rare=v.Config.RareCost(kind);
            string costText=v.Config.Price(kind)+" alloy"+(rare>0 ? $" + {rare} rare" : "");
            return new Order(target,RidgeSiting.Action(kind),x,y,1,
                $"Worker #{best.Id}   ·   Place {name}   ·   {costText}   ·   Esc cancels",best.Id,v.ConfigRevision,heading);
        }

        internal static bool ValidSiteOrder(DuelView v,Directive d)
        {
            if (!Active(v) || !v.Layout.FreePlacement || !DirectiveCodec.ValidExtension(d,v.Layout.WorldScale)) return false;
            if (d.Action==Maneuver.ResumeSite)
                return d.Y==0 && RidgeSiting.ResumeProbe(v,d.Unit,d.X).Length==0;
            // Historical fixtures do not carry a deployment plan. Preserve
            // their offline probe while live positions use the shared preview.
            if (!v.Layout.WorldScale)
                return RidgeSiting.IsPlacement(d.Action) &&
                    RidgeSiting.Probe(v,d.Unit,RidgeSiting.Kind(d.Action),d.X,d.Y,d.Heading).Length==0;
            return RidgeOrderResult.PreviewSite(v,d).Stage is RidgeOrderStage.Preview or RidgeOrderStage.Warning;
        }

        internal static Order Resolve(RidgeField field,DuelView v,IReadOnlyCollection<int> ids,
                                      Vector2 pixel,Hull? placement=null) =>
            Resolve(v,ids,v.Layout.FreePlacement && placement.HasValue ?
                RidgeSelection.SiteAt(field,v,pixel,placement.Value) : RidgeSelection.TargetAt(field,v,pixel),placement);

        internal static Order Resolve(DuelView v,IReadOnlyCollection<int> ids,Target target,Hull? placement=null,int heading=0)
        {
            if (!Active(v)) return new Order("Match inactive.");
            if (placement==Hull.Ferry) return Land(v,ids,target);
            if (v.Layout.FreePlacement && placement.HasValue) return SiteOrder(v,ids,target,placement.Value,heading:heading);
            if (target.What==Subject.Water) return Water(v,ids,target);
            if (target.What==Subject.Grove) return Fell(v,ids,target);
            var picked=target.What==Subject.Unit ? RidgeSelection.Find(v,target.Id) : null;
            if (target.What==Subject.Unit && picked==null) return new Order("Contact lost.");
            if (target.What==Subject.Pad) return Build(v,ids,target.Id,placement);
            if (picked!=null && picked.Seat==v.Seat && picked.BuildTicks>0)
                return v.Layout.FreePlacement ? SiteOrder(v,ids,target,picked.Kind,picked) :
                    Build(v,ids,picked.Pad,placement);
            if (placement.HasValue)
                return new Order($"Left-click the {Name(placement.Value)} pad. Esc or right-click cancels.");
            if (target.What==Subject.Node)
            {
                int node=target.Id;
                if ((uint)node>=v.Remaining.Length || (uint)node>=v.Layout.SiteTotal)
                    return new Order("Choose a visible deposit.");
                // A stopped vessel can finish its own recorded trip even
                // after the shoal emptied, went dark or was disabled.
                bool wet=v.Layout.WetNode(node);
                if (wet && (!v.Observed(node) || v.Remaining[node]<=0))
                {
                    int loads=0;
                    foreach (var u in v.Units)
                        if (Selected(v,ids,u) && HasLastLoad(v,u,node)) loads++;
                    if (loads>0) return new Order(target,Maneuver.Gather,node,0,loads,
                        "Return carried alloy to a working dock");
                    return new Order(v.Observed(node) ? "This shoal is empty." : "Scout the shoal before gathering.");
                }
                if (!RidgeSelection.KnownNode(v,node)) return new Order("Choose a visible deposit.");
                string resource=RidgeLayout.IsRare(v.Layout.Site(node).Type) ? "rare" : "alloy";
                int workers=0;
                string? refusal=null;
                foreach (var u in v.Units)
                {
                    if (!Selected(v,ids,u)) continue;
                    if (wet) { if (u.Kind==Hull.Skimmer) workers++; continue; }
                    if (u.Kind!=Hull.Worker && !RidgeDesigns.Industrial(u.Kind)) continue;
                    string need=DryGatherNeed(v,u,node);
                    if (need.Length==0) workers++;
                    else refusal??=need;
                }
                if (v.Layout.CoastNode(node) && !v.Observed(node) && v.Remaining[node]!=0)
                    return new Order("Scout the resource again before starting a new trip.");
                if (v.Remaining[node]==0)
                    return workers==0 ? new Order(refusal ?? "Deposit exhausted. Choose another source.") :
                        new Order(target,Maneuver.Gather,node,0,workers,"Return the last load to a working depot");
                if (wet) return workers==0 ? new Order("Select a skimmer to recover alloy here.") :
                    new Order(target,Maneuver.Gather,node,0,workers,$"Recover alloy   ·   {workers} selected   ·   Return to dock");
                if(workers==0 && (v.Layout.Site(node).Seat==v.BankOf(v.Seat) || v.Layout.FreePlacement && v.Observed(node)))
                {
                    int supply=0;
                    foreach(var u in v.Units)
                        if(Selected(v,ids,u) && u.BuildTicks==0 && RidgeStanding.Producer(u.Kind)) supply++;
                    if(supply>0) return new Order(target,Maneuver.RallyNode,node,0,supply,$"New workers gather {resource} from here");
                }
                if (workers==0) return new Order(refusal ?? $"Select workers or collectors to gather {resource}.");
                return new Order(target,Maneuver.Gather,node,0,workers,$"Gather {resource}   ·   {workers} selected");
            }
            if (picked!=null)
            {
                if (picked.Seat==v.Seat && (picked.Kind==Hull.Ferry || picked.Kind==Hull.Dock))
                {
                    var shore=FriendlyShore(v,ids,target,picked);
                    if (shore.HasValue) return shore.Value;
                }
                if (picked.Seat==v.Seat && picked.Kind==Hull.Procession)
                {
                    // Keep the worker's normal right-click repair on a damaged
                    // Procession. Services remains available for boarding it.
                    if (picked.Health<picked.Maximum && Array.Exists(v.Units,u=>
                        u.Kind==Hull.Worker && Selected(v,ids,u))) return Repair(v,ids,picked);
                    int board=BoardProcession(v,ids,picked);
                    if (board>0) return new Order(target,Maneuver.Shelter,picked.Id,0,board,
                        $"Board Procession #{picked.Id}   ·   {board} can board   ·   U for exits");
                    if (!Includes(ids,picked.Id)) return new Order(ShelterRoom(v,picked)==0 ?
                        "No open bunks or unsafe to board. Check Services   U." : "Select a crew that can board.");
                }
                if (picked.Seat==v.Seat && picked.Health<picked.Maximum) return Repair(v,ids,picked);
                if (picked.Seat==v.Seat)
                    return new Order($"Left-click to select {Name(picked.Kind)}   ·   {picked.Health} / {picked.Maximum} HP");
                if (!v.Hostile(picked.Seat)) return new Order("Choose a hostile target.");
                int attackers=0;
                foreach (var u in v.Units)
                    if (Commandable(v,ids,u) && CanAttack(v,u,picked)) attackers++;
                if (attackers==0) return new Order("Select fighters or an armed building in range.");
                return new Order(target,Maneuver.Attack,picked.Id,0,attackers,
                    $"Attack {Name(picked.Kind)}   ·   {picked.Health} / {picked.Maximum} HP");
            }
            if (target.What!=Subject.Ground || v.Layout.Blocked(target.X,target.Y))
                return new Order("Choose open ground or a crossing.");
            int mobile=0,producers=0;
            string? held=null;
            Contact? mover=null;
            foreach (var u in v.Units)
            {
                if (!Commandable(v,ids,u)) continue;
                if (RidgeStats.Mobile(u.Kind) && !RidgeStats.Marine(u.Kind))
                {
                    string need=RidgeActions.MarchNeed(v,u);
                    if (need.Length==0) { mobile++; mover=u; }
                    else held??=need;
                }
                if (u.Seat==v.Seat && LandRally(u.Kind)) producers++;
            }
            if (mobile==1 && mover!=null && !PointFits(v.Layout,mover.Kind,target.X,target.Y))
                return new Order($"Choose wider ground for {Name(mover.Kind)}.");
            if (mobile>0) return new Order(target,Maneuver.March,target.X,target.Y,mobile,
                mobile==1 ? "Move" : $"Move formation   ·   {mobile} units");
            if (held!=null) return new Order(held);
            if (producers>0) return new Order(target,Maneuver.Rally,target.X,target.Y,producers,"Set rally point");
            if (v.Layout.Coastal)
                foreach (var u in v.Units)
                    if (Selected(v,ids,u) && (RidgeStats.Marine(u.Kind) || u.Kind==Hull.Dock))
                        return new Order(u.Kind==Hull.Ferry ? "Use Choose landing at a shore, or right-click open water to sail." :
                            "Choose open water for a vessel or dock rally.");
            return new Order("Select units to move, or a producer to set a rally point.");
        }

        // A modern large chassis approaches in its actual orientation. A
        // turning-disc check would reject narrow approaches it can use.
        private static bool PointFits(RidgeMap map,Hull kind,int x,int y) =>
            map.WorldScale==RidgeConvoy.Large(kind) || RidgeConvoy.Fits(map,kind,x,y);

        // Recheck both actor and target against the latest authorized state.
        // A stale enemy ID cannot become a march at its last known position.
        internal static int Issue(DuelView v,IReadOnlyCollection<int> ids,Order order,Func<Directive,bool> send,
            Action<RidgeFormation.Preview>? onFormation=null,Func<IReadOnlyList<Directive>,int>? sendFormation=null,
            RidgeLocalSettings? preferences=null)
        {
            if (!order.Allowed) return 0;
            if (!v.Layout.WorldScale && (order.Heading!=0 || order.Flags!=0) ||
                !DirectiveCodec.KnownFlags(order.Flags) || !DirectiveCodec.Bearing(order.Heading)) return 0;
            Directive Intent(Directive d) => new Directive(d.Action,d.Unit,d.X,d.Y,order.Heading,order.Flags,d.X2,d.Y2);
            bool Emit(Directive d) => send(Intent(d));
            if (RidgeSiting.IsPlacement(order.Action) || order.Action==Maneuver.ResumeSite)
            {
                if (order.Revision!=v.ConfigRevision || !Includes(ids,order.WorkerId)) return 0;
                bool resume=order.Action==Maneuver.ResumeSite;
                if (resume ? order.Target.What!=Subject.Unit || order.Target.Id!=order.X || order.Y!=0 :
                    order.Target.What!=Subject.Ground || order.Target.X!=order.X || order.Target.Y!=order.Y) return 0;
                var command=new Directive(order.Action,order.WorkerId,order.X,order.Y,order.Heading,order.Flags);
                return ValidSiteOrder(v,command) && send(command) ? 1 : 0;
            }
            if (order.Action==Maneuver.Land)
            {
                var check=Land(v,ids,order.Target);
                if (!check.Allowed || check.WorkerId!=order.WorkerId || check.Revision!=order.Revision ||
                    check.X!=order.X || check.Y!=order.Y) return 0;
                return Emit(new Directive(Maneuver.Land,check.WorkerId,check.X,check.Y)) ? 1 : 0;
            }
            var current=Resolve(v,ids,order.Target);
            if (!current.Allowed || current.Action!=order.Action || current.X!=order.X || current.Y!=order.Y) return 0;
            if (current.Action==Maneuver.Shelter)
            {
                var host=RidgeSelection.Find(v,current.X);
                if (host?.Kind==Hull.Procession) return BoardProcession(v,ids,host,Emit);
                return host!=null && AtRamp(v,host) ? Board(v,ids,host,Emit) : 0;
            }
            if (current.Action==Maneuver.March)
            {
                if (order.Target.What==Subject.Unit)
                    return order.WorkerId==current.WorkerId &&
                        Emit(new Directive(Maneuver.March,order.WorkerId,current.X,current.Y)) ? 1 : 0;
                // Appending still needs the desk's per-member queue check.
                bool batch=sendFormation!=null && order.Target.What==Subject.Ground && order.Heading==0 &&
                    (order.Flags&(OrderFlags.Append|OrderFlags.Exact))==0;
                int Submit(List<Directive> commands)
                {
                    for (int i=0;i<commands.Count;i++) commands[i]=Intent(commands[i]);
                    return sendFormation!(commands);
                }
                return Write(v,ids,current.X,current.Y,Emit,order.Target.What==Subject.Water,
                    (order.Flags&OrderFlags.Exact)!=0,onFormation,batch ? Submit : null,preferences);
            }
            if (current.Action==Maneuver.ClearSite && order.Revision!=v.ConfigRevision) return 0;
            if (current.Action is Maneuver.Build or Maneuver.Repair or Maneuver.ClearSite)
            {
                if (current.WorkerId!=order.WorkerId || current.Target.What!=order.Target.What ||
                    current.Target.Id!=order.Target.Id) return 0;
                return Emit(new Directive(current.Action,current.WorkerId,current.X,current.Y)) ? 1 : 0;
            }
            var target=current.Action==Maneuver.Attack ? RidgeSelection.Find(v,current.X) : null;
            int count=0;
            foreach (var u in v.Units)
            {
                if (!(current.Action==Maneuver.Attack ? Commandable(v,ids,u) : Selected(v,ids,u))) continue;
                bool eligible=current.Action switch
                {
                    Maneuver.Gather=>v.Layout.WetNode(current.X) ?
                        HasLastLoad(v,u,current.X) || (u.Kind==Hull.Skimmer && v.Observed(current.X) && v.Remaining[current.X]>0) :
                        (u.Kind==Hull.Worker || RidgeDesigns.Industrial(u.Kind)) && DryGatherNeed(v,u,current.X).Length==0,
                    Maneuver.Attack=>target!=null && CanAttack(v,u,target),
                    Maneuver.RallyNode=>RidgeStanding.Producer(u.Kind) && u.BuildTicks==0,
                    Maneuver.Rally=>order.Target.What==Subject.Water ? u.Kind==Hull.Dock : LandRally(u.Kind),
                    _=>false
                };
                if (!eligible || (order.Flags&OrderFlags.Append)!=0 && !RidgeStats.Mobile(u.Kind)) continue;
                if (!Emit(new Directive(current.Action,u.Id,current.X,current.Y))) break;
                count++;
            }
            return count;
        }

        // The server enforces physical separation. Keep the diamond for
        // small groups and allocate larger land formations in regions.
        public static int Write(DuelView view,IReadOnlyCollection<int> ids,int x,int y,Func<Directive,bool> send) =>
            Write(view,ids,x,y,send,false);

        private static int Write(DuelView view,IReadOnlyCollection<int> ids,int x,int y,Func<Directive,bool> send,bool water,
            bool exact=false,Action<RidgeFormation.Preview>? onFormation=null,Func<List<Directive>,int>? submit=null,
            RidgeLocalSettings? preferences=null)
        {
            if (!Active(view) || ids.Count==0) return 0;
            int owners=MarchOwners(view,x,y,water);
            if (owners==0) return 0;
            // Read once for this gesture. Recorded and queued orders retain
            // their absolute destinations when the player changes preferences.
            if (!view.Layout.WorldScale) preferences=null;
            int pitch=water ? view.Layout.Marine.Separation : preferences?.DefaultPitch ?? RidgeFormation.DefaultPitch;
            int minimum=preferences?.RegionalMinimum ?? RidgeFormation.RegionalMinimum;
            int rings=preferences?.DiamondRings ?? RidgeFormation.DiamondRings;
            var pending=new List<Contact>(Math.Min(ids.Count,view.Layout.WorldScale ? RidgeCapacity.Mobile : RidgeEconomy.Capacity));
            var reserved=new List<(int x,int y,Hull kind)>();
            long sx=0,sy=0;
            foreach (var unit in view.Units)
            {
                if (!RidgeSelection.CanSelect(view,unit) || !RidgeStats.Mobile(unit.Kind) ||
                    RidgeStats.Marine(unit.Kind)!=water) continue;
                if (Commandable(view,ids,unit) && (water ? (owners&(1<<unit.Seat))!=0 :
                    RidgeActions.MarchNeed(view,unit).Length==0))
                {
                    if (unit.Kind==Hull.Lead) pending.Insert(0,unit);
                    else pending.Add(unit);
                    sx+=unit.X;
                    sy+=unit.Y;
                }
                else if (unit.Seat==view.Seat && (!view.Layout.WorldScale || !water && !exact && ids.Count>=minimum))
                    reserved.Add((unit.TargetX,unit.TargetY,unit.Kind));
            }
            if (pending.Count==0) return 0;
            int eligible=pending.Count;
            bool land=view.Layout.WorldScale && !water;
            if (land && onFormation!=null && eligible>RidgeCapacity.Mobile) return 0;
            RidgeFormation.Result? regional=null;
            if (land && !exact && eligible>1)
            {
                long total=0;
                foreach (var u in pending) total+=view.Layout.Scale.Gap(u.Kind,u.Kind);
                pitch=Math.Max(pitch,(int)(total/eligible));
                // Preserve the diamond's priority for a designated lead.
                if (eligible>=minimum && !pending.Exists(u=>u.Kind==Hull.Lead))
                    regional=RidgeFormation.Prepare(view,pending,x,y,pitch,searchRings:rings);
            }

            // A reference comparison must honor the same occupied points.
            // Original small/lead orders retain their own reservation policy.
            if (land && regional==null) reserved.Clear();
            if (regional==null && (!land || onFormation==null))
                return Reference(view,pending,reserved,x,y,water,exact,pitch,rings,sx,sy,send);

            // Plan before submitting. If the regional footprint loses a legal
            // move, keep the better-filled reference. Never send both plans.
            bool batch=regional!=null && submit!=null;
            var commands=new List<Directive>(eligible);
            int[]? selected=onFormation==null ? null : pending.ConvertAll(c=>c.Id).ToArray();
            if (regional==null || regional.Unassigned.Count!=0 && eligible<=RidgeCapacity.Mobile)
            {
                Reference(view,pending,reserved,x,y,water,exact,pitch,rings,sx,sy,d=>{ commands.Add(d); return true; });
                if (regional!=null && commands.Count>=regional.Assigned.Count) regional=null;
            }
            if (regional!=null)
            {
                commands.Clear();
                foreach (var slot in regional.Assigned)
                    commands.Add(new Directive(Maneuver.March,slot.Id,slot.X,slot.Y));
            }
            int sent=0;
            if (batch && commands.Count>=2) sent=submit!(commands);
            else while (sent<commands.Count && send(commands[sent])) sent++;
            if (onFormation!=null)
            {
                var planned=new HashSet<int>();
                foreach (var d in commands) planned.Add(d.Unit);
                var missing=Array.FindAll(selected!,id=>!planned.Contains(id));
                Array.Sort(missing);
                var unsent=new int[commands.Count-sent];
                for (int i=sent;i<commands.Count;i++) unsent[i-sent]=commands[i].Unit;
                onFormation(new RidgeFormation.Preview(eligible,sent,regional!=null,missing,unsent,
                    regional?.Displaced.ToArray() ?? Array.Empty<int>()));
            }
            return sent;
        }

        // A dock admits its owner's ships. Test each controlled fleet once
        // per destination, including slots offset from the clicked point.
        private static int MarchOwners(DuelView view,int x,int y,bool water)
        {
            if (!water) return view.Layout.Blocked(x,y) ? 0 : view.ControlMask;
            int owners=0;
            for (int seat=0;seat<view.SeatCount;seat++)
                if (view.Controls(seat) && RidgeFleet.Navigable(view.Layout,x,y,seat)) owners|=1<<seat;
            return owners;
        }

        private static int Reference(DuelView view,List<Contact> pending,List<(int x,int y,Hull kind)> reserved,
            int x,int y,bool water,bool exact,int pitch,int rings,long sx,long sy,Func<Directive,bool> send)
        {
            // Reordered snapshots never change which actor gets a scarce slot.
            // An exact group move asks everyone to approach the same point.
            // Actual bodies can still hold one another up on arrival.
            if (view.Layout.WorldScale)
            {
                pending.Sort((a,b)=>a.Id.CompareTo(b.Id));
                if (exact)
                {
                    int sent=0;
                    foreach (var u in pending)
                    {
                        if (!water && !PointFits(view.Layout,u.Kind,x,y)) continue;
                        if (!send(new Directive(Maneuver.March,u.Id,x,y))) break;
                        sent++;
                    }
                    return sent;
                }
            }
            if (pending.Count==1)
            {
                var actor=pending[0];
                if (view.Layout.WorldScale && !water && !PointFits(view.Layout,actor.Kind,x,y)) return 0;
                if (!view.Layout.WorldScale && RidgeConvoy.Large(actor.Kind) && RidgeConvoy.Plan(view.Layout,actor.Kind,actor.X,actor.Y,x,y)==null)
                    return 0;
                return send(new Directive(Maneuver.March,actor.Id,x,y)) ? 1 : 0;
            }
            // Probe each kind once per candidate.
            var fit=new sbyte[(int)RidgeDesigns.Last+1];
            bool ClearSlot(Hull kind,int tx,int ty)
            {
                if (!water && (view.Layout.WorldScale || RidgeConvoy.Large(kind)))
                {
                    ref var available=ref fit[(int)kind];
                    if (available==0) available=RidgeConvoy.Fits(view.Layout,kind,tx,ty) ? (sbyte)1 : (sbyte)-1;
                    if (available<0) return false;
                }
                foreach (var slot in reserved)
                {
                    int gap=Math.Max(pitch,view.Layout.WorldScale ? view.Layout.Scale.Gap(kind,slot.kind) : Duel.Gap(kind,slot.kind));
                    if (Distance2(tx-slot.x,ty-slot.y)<(long)gap*gap) return false;
                }
                return true;
            }
            int count=pending.Count;
            // An intact formation can already have this exact footprint, just
            // translated. A clipped diamond's centroid need not be its aim.
            // Keep the usual terrain probes and reservations in either case.
            bool aligned=view.Layout.WorldScale && !water && reserved.Count==0 && count<=RidgeCapacity.Mobile;
            var first=pending[0];
            for(int i=1;aligned && i<count;i++)
                aligned=pending[i].Kind==first.Kind && (pending[i].X-first.X)%pitch==0 && (pending[i].Y-first.Y)%pitch==0;
            var assigned=aligned ? new List<Contact>(count) : null;
            int originX=(int)(sx/count),originY=(int)(sy/count);
            for (int ring=0;pending.Count>0 && ring<=rings;ring++)
            for (int k=0;k<Math.Max(1,4*ring) && pending.Count>0;k++)
            {
                int b=k%Math.Max(1,ring),a=ring-b;
                (int dx,int dy)=(k/Math.Max(1,ring)) switch
                {
                    0=>(a,b),1=>(-b,a),2=>(-a,-b),_=>(b,-a)
                };
                int tx=x+(view.BankOf(view.Seat)==0 ? -dx : dx)*pitch,ty=y+dy*pitch;
                int owners=MarchOwners(view,tx,ty,water);
                if (owners==0) continue;
                Array.Clear(fit,0,fit.Length);
                int best=-1;
                long cost=long.MaxValue;
                for (int j=0;j<pending.Count;j++)
                {
                    var candidate=pending[j];
                    if (water && (owners&(1<<candidate.Seat))==0) continue;
                    long d=candidate.Kind==Hull.Lead ? -1 : Distance2(candidate.X-originX-(tx-x),candidate.Y-originY-(ty-y));
                    if (d>=cost || !ClearSlot(candidate.Kind,tx,ty)) continue;
                    cost=d;
                    best=j;
                }
                if (best<0) continue;
                if (assigned!=null) assigned.Add(pending[best]);
                else if (!send(new Directive(Maneuver.March,pending[best].Id,tx,ty))) return count-pending.Count;
                reserved.Add((tx,ty,pending[best].Kind));
                pending.RemoveAt(best);
            }
            if (assigned==null) return count-pending.Count;
            using var translation = new RidgeCapacity.Scratch<int>(assigned.Count);
            var idsBySlot = translation.Items;
            bool keep=pending.Count==0 && Translated(assigned,reserved,idsBySlot);
            for (int i=0;i<assigned.Count;i++)
            {
                var slot=reserved[i];
                if (!send(new Directive(Maneuver.March,keep ? idsBySlot[i] : assigned[i].Id,slot.x,slot.y))) return i;
            }
            return assigned.Count;
        }

        // Match only a complete one-to-one translation. All actors have the
        // same clearance. A missing position keeps the original assignment
        // for the entire selection, including partially filled formations.
        private static bool Translated(List<Contact> actors,List<(int x,int y,Hull kind)> slots,Span<int> ids)
        {
            long dx=0,dy=0;
            for(int i=0;i<actors.Count;i++)
            {
                dx+=actors[i].X-slots[i].x;
                dy+=actors[i].Y-slots[i].y;
            }
            if(dx%actors.Count!=0 || dy%actors.Count!=0) return false;
            dx/=actors.Count;
            dy/=actors.Count;
            for(int i=0;i<slots.Count;i++)
            {
                int j=0;
                while(j<actors.Count && (actors[j].X!=slots[i].x+dx || actors[j].Y!=slots[i].y+dy)) j++;
                if(j==actors.Count) return false;
                ids[i]=actors[j].Id;
            }
            return true;
        }
    }
}
