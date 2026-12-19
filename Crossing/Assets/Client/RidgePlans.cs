#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using static Crossing.FieldHud;
using Subject = Crossing.RidgeSelection.Subject;
using Target = Crossing.RidgeSelection.Target;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private void Group(DuelView v,int key,bool save) => Group(v,key,save,RidgeShift);

        // A saved ID still belongs to the crew when its only contact is the
        // owner's garrison roster. A temporary host never replaces that ID.
        private void Group(DuelView v,int key,bool save,bool shift)
        {
            if (!CanCommand || view==null || key<1 || key>9) return;
            v=view;
            if (!groups.TryGetValue(key,out var ids)) groups[key]=ids=new HashSet<int>();
            var hosts=new HashSet<int>();
            int aboard=0,passengers=0;
            ids.RemoveWhere(id=>
            {
                if (RidgeSelection.Find(v,id)?.Seat==v.Seat) return false;
                foreach (var r in v.Residents)
                    if (r.Id==id && r.Health>0 && RidgeSelection.Find(v,r.Host) is Contact host && host.Seat==v.Seat)
                    {
                        hosts.Add(r.Host);
                        aboard++;
                        if (host.Kind==Hull.Ferry) passengers++;
                        return false;
                    }
                return true;
            });
            if (save)
            {
                RidgeSelection.Prune(v,selected);
                if (shift) ids.ExceptWith(selected);
                else { ids.Clear(); ids.UnionWith(selected); }
                Notice(ids.Count==0 ? $"Group {key} cleared." :
                    $"Group {key}   ·   {ids.Count} saved   ·   Ctrl/Cmd + Shift + {key} detaches your selection.");
                return;
            }
            if (ids.Count==0)
            { Notice($"Select units and press Ctrl/Cmd + {key} to save group {key}."); return; }
            CancelBuild();
            if (!shift) selected.Clear();
            if (aboard==ids.Count) selected.UnionWith(hosts);
            else foreach (int id in ids)
                if (RidgeSelection.Find(v,id)?.Seat==v.Seat) selected.Add(id);
            string riding=passengers>0 ? $"   ·   {passengers} aboard" : "";
            Notice($"Group {key}   ·   {ids.Count-aboard} deployed   ·   {aboard-passengers} sheltered"+riding+
                (aboard==ids.Count ? hosts.Count==1 ? "   ·   Host selected" : "   ·   Hosts selected" : ""));
        }

        // A row is one gesture, including the individually routed members of
        // a formation. Keep the existing link's burst bounded even on resume.
        private const int PlanRows=8, PlanBudget=2*RidgeEconomy.Capacity;
        private sealed class Intent
        {
            internal readonly List<Directive> Orders=new List<Directive>();
            internal int Revision, Foundation;
        }
        private readonly List<Intent> plans=new List<Intent>(PlanRows);
        private bool planning,addingPlan,resumeRequested;
        private int planSent,planSkipped;
        private Directive plannedResume;

        private void ClearPlans()
        {
            if (planning) adminPending=null;
            planning=addingPlan=resumeRequested=false;
            planSent=planSkipped=0;
            plannedResume=default;
            plans.Clear();
        }

        private void TogglePlanning()
        {
            campusOpen=false;
            var v=view;
            if (v==null || !SoloAdmin(v) || !CanCommand || adminPending!=null) return;
            CancelBuild();
            clean=false;
            painted=Sheet.None;
            RequestAdmin(new Directive(Maneuver.Pause,v.Paused ? 0 : 1));
            if (adminPending==null)
            { Notice(v.Paused ? "Plan not sent. Your pending orders are intact." : adminNote); return; }
            planning=true;
            resumeRequested=v.Paused;
            if (resumeRequested) Notice($"{planSent} sent   ·   Awaiting resume confirmation.");
        }

        // Only this explicit resume gesture can submit commands. The link
        // enqueues every validated order before Resume under its writer lock.
        private bool SubmitPendingPlan()
        {
            var v=view;
            if (v==null || !SoloAdmin(v) || !CanCommand || !v.Paused || resumeRequested) return false;
            if (addingPlan) PlannedNotice();
            var batch=new List<Directive>();
            int skipped=0;
            foreach (var plan in plans)
                foreach (var order in plan.Orders)
                    if (plan.Revision==v.ConfigRevision && StillValid(v,plan,order)) batch.Add(order);
                    else skipped++;
            if (!SendPlan(batch.ToArray(),v.Tick)) return false;
            planSent=batch.Count;
            planSkipped=skipped;
            plannedResume=skipped==0 && batch.Count==1 && batch[0].Action==Maneuver.ResumeSite ? batch[0] : default;
            // The writer now owns the batch. A late confirmation cannot
            // cause an automatic retry, even if Admin's timeout expires.
            plans.Clear();
            return true;
        }

        private void ObservePlans(DuelView v)
        {
            if (!SoloAdmin(v)) { ClearPlans(); return; }
            ObserveAdmin(v);
            if (adminPending!=null) return;
            if (v.Paused)
            {
                if (resumeRequested) Notice("Resume unconfirmed. Sent orders will not be repeated.");
                resumeRequested=false;
                return;
            }
            Notice(!resumeRequested && planSent==0 ? "Pause not confirmed. No planned orders sent." :
                planSkipped>0 ? $"Resumed   ·   {planSent} sent   ·   {planSkipped} stale orders skipped" :
                planSent==1 ? "Resumed   ·   1 order sent for validation" :
                planSent>0 ? $"Resumed   ·   {planSent} orders sent for validation" : "Resumed.");
            if (resumeRequested && plannedResume.Action==Maneuver.ResumeSite)
                ObserveResumedSite(v,plannedResume);
            ClearPlans();
            painted=Sheet.None;
        }

        private bool PlanOrder(Directive order)
        {
            var v=view;
            if (v==null || !SoloAdmin(v) || !CanCommand || !v.Paused || resumeRequested) return false;
            if (order.Action==Maneuver.CancelJob && CancellationPlanned(order.Unit,order.X)) return false;
            if ((order.Action is Maneuver.Research or Maneuver.CancelResearch) &&
                plans.Exists(p=>p.Orders.Exists(d=>d.Action==order.Action)))
            { Notice("Remove the pending research order before changing it."); return false; }
            if ((order.Action is Maneuver.Engineer or Maneuver.SiteBridge) && PlannedEngineer(order.X)>0)
            { Notice("Remove the earlier bridge order before changing workers."); return false; }
            if (addingPlan && plans[plans.Count-1].Orders.Exists(d=>d.Unit==order.Unit || d.Action!=order.Action))
                PlannedNotice();
            int used=0;
            foreach (var item in plans) used+=item.Orders.Count;
            bool extend=addingPlan && plans.Count>0 && plans[plans.Count-1].Orders[0].Action==order.Action;
            if (used>=PlanBudget || (!extend && plans.Count>=PlanRows))
            {
                // Never leave a partially staged formation on the list.
                if (extend) plans.RemoveAt(plans.Count-1);
                addingPlan=false;
                Notice("Plan full. Remove an order or resume before adding this command.");
                return false;
            }
            if (!extend) plans.Add(new Intent { Revision=v.ConfigRevision,
                Foundation=order.Action==Maneuver.Build ? RidgeBuilding(v,order.X)?.Id ?? 0 : 0 });
            plans[plans.Count-1].Orders.Add(order);
            addingPlan=true;
            return true;
        }

        private static bool RouteOrder(Maneuver action) => RidgeSiting.IsPlacement(action) ||
            action is Maneuver.March or Maneuver.Land or Maneuver.Gather or Maneuver.ResumeSite or
            Maneuver.Build or Maneuver.Attack or Maneuver.Shelter or Maneuver.Repair or Maneuver.Recover or
            Maneuver.Breach or Maneuver.Engineer or Maneuver.SiteBridge or Maneuver.Escort or Maneuver.Resupply or Maneuver.ClearSite;

        private void PlannedNotice()
        {
            if (!addingPlan) return;
            addingPlan=false;
            // The authority has one current route per actor. Preserve the
            // rest of the formation and independent orders such as training.
            var newest=plans[plans.Count-1].Orders;
            int replaced=0;
            if (RouteOrder(newest[0].Action) || newest[0].Action==Maneuver.Stop)
                for (int i=plans.Count-2;i>=0;i--)
                {
                    var older=plans[i].Orders;
                    if (!RouteOrder(older[0].Action)) continue;
                    replaced+=older.RemoveAll(previous=>newest.Exists(next=>next.Unit==previous.Unit));
                    if (older.Count==0) plans.RemoveAt(i);
                }
            Notice(replaced>0 ? $"Replaced {replaced} earlier routes   ·   {plans.Count} pending" :
                $"Plan {plans.Count} pending   ·   P sends your orders and resumes.");
        }

        private void CancelPlan(int index)
        {
            if (!planning || !CanCommand || (uint)index>=plans.Count) return;
            plans.RemoveAt(index);
            addingPlan=false;
            painted=Sheet.None;
            Notice($"Removed order {index+1}   ·   {plans.Count} pending.");
        }

        // Replay the original actor and target through the same checks as a
        // live click. Never substitute a donor, a new foundation or a ground
        // move for a lost target. Actual spending and conflicts stay server-side.
        private static bool StillValid(DuelView v,Intent plan,Directive d)
        {
            if (d.Action>=Maneuver.Stance && d.Action<=RidgeStanding.Last &&
                !RidgeStanding.Valid(d.Action,d.Unit,d.X,d.Y)) return false;
            if (d.Action is Maneuver.Reserve or Maneuver.Grid) return true;
            var u=RidgeSelection.Find(v,d.Unit);
            if (u==null || u.Seat!=v.Seat || u.BuildTicks!=0) return false;
            if (RidgeSiting.IsPlacement(d.Action) || d.Action==Maneuver.ResumeSite)
                return RidgeOrders.ValidSiteOrder(v,d);
            int[] one={d.Unit};
            switch (d.Action)
            {
                case Maneuver.Stop: return RidgeOrders.CanStop(v,one);
                case Maneuver.Escort: return ValidEscort(v,u,d);
                case Maneuver.Face: case Maneuver.Signal: case Maneuver.Resupply: case Maneuver.ClearSite:
                    return TacticalValid(v,u,d);
                case Maneuver.Breach:
                case Maneuver.SiteBridge:
                case Maneuver.Engineer:
                    return PassageAllowed(v,u,d);
                case Maneuver.Train:
                    return RidgeOrders.Train(v,one,(Hull)d.X,o=>o.Y==d.Y)>0;
                case Maneuver.Operate:
                    return RidgeOrders.OperationNeed(v,one,d.Unit,(FieldOp)d.X,d.Y).Length==0;
                case Maneuver.CancelJob:
                    return d.Y==0 && ProductionSite(v,u) && d.X>0 &&
                        Array.Exists(u.Jobs,j=>j.Id==d.X && !j.Returning);
                case Maneuver.Research: return d.Y==0 && RidgeOrders.Study(v,one,d.Unit,d.X,_=>true);
                case Maneuver.CancelResearch: return RidgeOrders.CancelStudy(v,one,d.Unit,_=>true);
                case Maneuver.Build:
                    return !v.Layout.FreePlacement && (RidgeBuilding(v,d.X)?.Id ?? 0)==plan.Foundation &&
                        RidgeOrders.Build(v,one,d.X,(Hull)d.Y).Allowed;
                case Maneuver.Recover: return RidgeWreckRecovery.Allows(v,d);
                case Maneuver.Stance: return RidgeStanding.Armed(u.Kind);
                case Maneuver.Duty: return (u.Kind==Hull.Worker || u.Kind==Hull.Scout) &&
                    RidgeStanding.ValidDuty(u.Kind,(Duty)d.X) &&
                    (d.X!=(int)Duty.Service || u.Cargo==0);
                case Maneuver.Maintain: return RidgeStanding.Producer(u.Kind) &&
                    (d.Y==0 || RidgeAdvance.CanTrain(v,u.Kind,(Hull)d.X));
                case Maneuver.Shelter:
                    var site=RidgeSelection.Find(v,d.X);
                    if (site?.Kind==Hull.Ferry) return RidgeOrders.CanBoard(v,u,site);
                    return site!=null && IsShelter(v,site) && u.BoardingId==0 &&
                        RidgeShelter.CanBoard(u.Kind,site.Kind) && RidgeOrders.ShelterRoom(v,site)>0;
                case Maneuver.HoldPost: return IsShelter(v,u);
                case Maneuver.Land:
                    return u.Kind==Hull.Ferry && RidgeFleet.TryLanding(v.Layout,d.X,d.Y,out _);
                case Maneuver.Evacuate: return (IsShelter(v,u) || RidgeOrders.AtRamp(v,u)) &&
                    (d.X==0 || Array.Exists(v.Residents,r=>r.Host==d.Unit && r.Id==d.X));
            }
            Target target=d.Action switch
            {
                Maneuver.March or Maneuver.Rally=>new Target(RidgeStats.Marine(u.Kind) || u.Kind==Hull.Dock ?
                    Subject.Water : Subject.Ground,-1,d.X,d.Y),
                Maneuver.Gather or Maneuver.RallyNode=>new Target(Subject.Node,d.X),
                Maneuver.Attack or Maneuver.Repair=>new Target(Subject.Unit,d.X),
                _=>default
            };
            var now=RidgeOrders.Resolve(v,one,target);
            return now.Allowed && now.Action==d.Action && now.X==d.X && now.Y==d.Y;
        }

        private static string IntentLabel(DuelView v,Intent item)
        {
            var d=item.Orders[0];
            string actor=item.Orders.Count>1 ? $"{item.Orders.Count} units" : $"#{d.Unit}";
            string who=item.Orders.Count>1 ? item.Orders.Count.ToString() : actor;
            if (RidgeSiting.IsPlacement(d.Action))
                return $"{who} build {RidgeOrders.Name(RidgeSiting.Kind(d.Action))}";
            return d.Action switch
            {
                Maneuver.Land=>$"Land ferry {actor}",
                Maneuver.March=>$"Move {actor}", Maneuver.Stop=>$"Stop {actor}",
                Maneuver.Operate=>$"{who} {Crossing.RidgeActions.Label((FieldOp)d.X)}"+(d.Y>0 ? $" #{d.Y}" : ""),
                Maneuver.Train=>$"Train {RidgeOrders.Name((Hull)d.X)} at {actor}",
                Maneuver.CancelJob=>$"Cancel job #{d.X} at {actor}",
                Maneuver.Build=>$"Build {RidgeOrders.Name((Hull)d.Y)}",
                Maneuver.ResumeSite=>$"{who} resume #{d.X}",
                Maneuver.Recover=>$"{who} {(d.Y==0?"strip":"rebuild")} #{d.X}",
                Maneuver.Face=>$"{who} face {d.X},{d.Y}",
                Maneuver.Signal=>$"{who} {(d.X==0?"listen":"jam")}",
                Maneuver.ClearSite=>$"{who} clear #{d.X+1}",
                Maneuver.Resupply=>$"{who} ammunition #{d.X}",
                Maneuver.Breach=>$"{who} breach {PassageName(v.Layout,d.X)}",
                Maneuver.Engineer=>$"{who} {(NewSpan(d.X) && !v.Layout.Wilds ? "build" : "repair")} {PassageName(v.Layout,d.X)}",
                Maneuver.SiteBridge=>$"{who} {PassageName(v.Layout,d.X)} {BridgePosition(v.Layout,d.Y)}",
                Maneuver.Research=>RidgeAdvance.Name(v.Own,d.X),
                Maneuver.CancelResearch=>"Cancel research",
                Maneuver.HoldPost=>d.X==1 ? $"Hold {actor}" : $"Auto evacuate {actor}",
                Maneuver.Evacuate=>d.X==0 ? $"Empty {actor}" : $"Evacuate #{d.X}",
                Maneuver.Gather=>$"Gather {actor} · site {d.X}",
                Maneuver.Reserve=>$"Keep {d.X} A / {d.Y} R",
                Maneuver.Grid=>d.X==RidgeGrid.Defence ? "Defence first" :
                    d.X==RidgeGrid.Research ? "Research first" : "Production first",
                Maneuver.Stance=>$"{(FirePolicy)d.X} · {actor}",
                Maneuver.Duty=>$"{(Duty)d.X} · {actor}",
                Maneuver.Maintain=>$"Keep {d.Y} {RidgeOrders.Name((Hull)d.X)}",
                Maneuver.Shelter=>$"{who} board #{d.X}",
                Maneuver.Attack=>$"{who} attack #{d.X}",
                Maneuver.Escort=>$"{who} escort #{d.X}",
                Maneuver.Repair=>$"{who} repair #{d.X}",
                _=>$"{d.Action} {actor}"
            };
        }

        private Rect PlanBox=>new Rect(PlacingBridge ? ui.W-286 : 900,119,270,73+37*plans.Count);

        private void DrawPlans(DuelView v)
        {
            if (!SoloAdmin(v)) return;
            bool waiting=adminPending!=null;
            bool split=!waiting && v.Paused && CompactCommands;
            string label=waiting ? (resumeRequested ? "Resuming…" : "Pausing…") :
                split ? "Resume" : v.Paused ? $"Resume · {plans.Count} pending" : "Pause & plan";
            var plan=new Rect(1005,HeaderY,173,HeaderHeight);
            ui.Fill(plan,Slate);
            CommandKey(plan,label,"P",TogglePlanning,!waiting,v.Paused,detail:split ? $"{plans.Count} pending" : "");
            if (!planning || !v.Paused || resumeRequested) return;
            var box=PlanBox;
            ui.Card(box);
            ui.Text(new Rect(box.x+12,124,246,25),"PAUSED / PRIVATE PLAN",14,Amber,true);
            for (int i=0;i<plans.Count;i++)
            {
                int index=i;
                var row=plans[i];
                float y=154+37*i;
                string text=$"{i+1}. {IntentLabel(v,row)}";
                ui.Fit(new Rect(box.x+8,y,188,32),text,15,White,minimum:12);
                ui.Button(new Rect(box.x+198,y,66,32),"Cancel",()=>
                {
                    if (index<plans.Count && plans[index]==row) CancelPlan(index);
                },enabled:!waiting,size:14);
            }
            ui.Text(new Rect(box.x+12,153+37*plans.Count,246,30),"Orders checked on resume.",15,Quiet);
        }
    }
}
