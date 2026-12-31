#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // Inactive Editor desk only. Use the actual advisory painter, submitted
    // input guard, keyboard branch, focus identities and pointer callbacks.
    internal sealed partial class DuelDesk
    {
        internal void CheckPlanInput(DuelView paused, Action<bool,string> check)
        {
            view=paused;
            solo=planning=true;
            check(CanCommand && SoloAdmin(paused),"paused desktop command unavailable");
            int allowance=Math.Min(paused.Layout.Scale.Profile.PlanBudget,RidgeCapacity.Command.Orders);
            var full=new PlanRow { Revision=paused.ConfigRevision };
            for (int i=1;i<=allowance;i++) full.Orders.Add(new Directive(Maneuver.Stop,i));
            plans.Add(full);
            var original=PlanRow.Encode(plans);
            var order=new Directive(Maneuver.Train,1,(int)Hull.Worker);
            check(!Send(order) && !SendField(order) && pendingGesture==null &&
                original.AsSpan().SequenceEqual(PlanRow.Encode(plans)),"full plan acknowledged or changed a command");
            full.Orders.RemoveAt(allowance-1);
            check(Send(order) && plans.Count==2 && plans[1].Orders[0].Equals(order) && pendingGesture==null,
                "legal single command returned before commit");
            plans.RemoveAt(1);
            check(SendMember(new Directive(Maneuver.Stop,allowance)) && plans.Count==1 &&
                SendMember(new Directive(Maneuver.Stop,allowance+1)) && !PlannedNotice() &&
                pendingGesture==null && plans.Count==1 && full.Orders.Count==allowance-1,
                "over-budget group was split");
            check(SendMember(new Directive(Maneuver.Stop,allowance)) && PlannedNotice() &&
                plans.Count==2 && pendingGesture==null,"failed group prevented a valid retry");

            // Drive the same submitted buttons a player uses, including
            // a group on the last page and invalidating a retired row.
            plans.Clear();
            const int visible=8;
            for (int id=1;id<=visible;id++)
                check(Send(new Directive(Maneuver.Stop,id)),"plan rejected a first-page order");
            var originalPage=PlanRow.Encode(plans);
            check(SendMember(new Directive(Maneuver.Stop,visible+1)) &&
                SendMember(new Directive(Maneuver.Stop,visible+2)) && PlannedNotice() &&
                plans.Count==visible+1 && plans[visible].Orders.Count==2,"group lost or split at the page turn");
            var bothPages=PlanRow.Encode(plans);
            var hits=new List<FieldHud.HitKey>();
            void Paint(int start,int count)
            {
                ui.BeginLayout(1920,1080,-Vector2.one);
                DrawPlans(paused);
                hits.Clear();
                ui.SaveHits(hits);
                hits.RemoveAll(hit=>hit.Box==PlanBox || !PlanBox.Contains(hit.Box.center));
                hits.Sort((a,b)=>a.Box.y==b.Box.y ? a.Box.x.CompareTo(b.Box.x) : a.Box.y.CompareTo(b.Box.y));
                check(PlanFirst==start && hits.Count==count+(plans.Count>visible ? 2 : 0),
                    "wrong paused page or inaccessible plan controls");
            }
            void Press(int i)=>check(ui.Hit(hits[i].Pixels.center,true),"plan control fell through");
            bool layoutOnly=ui.LayoutOnly;
            try
            {
                ui.LayoutOnly=true;
                Paint(visible,1);
                Press(1); // Previous
                Paint(0,visible);
                Press(visible+1); // Next
                Paint(visible,1);
                check(bothPages.AsSpan().SequenceEqual(PlanRow.Encode(plans)),"browsing edited the plan");
                var click=hits[0].Pixels.center;
                var previous=new List<FieldHud.HitKey>(hits);
                Press(0); // Cancel the group, leaving page one intact.
                Paint(0,visible);
                check(originalPage.AsSpan().SequenceEqual(PlanRow.Encode(plans)) && !ui.SameHit(previous,click),
                    "cancel on page two removed a different order or re-used its stale binding");
            }
            finally { ui.LayoutOnly=layoutOnly; }
        }

        internal void CheckIncidentInput(RidgeField field, DuelView first, DuelView expired,
            DuelView quiet, Action<DuelView> publish, Action<bool,string> check)
        {
            var hits = new List<FieldHud.HitKey>();
            var cells = new List<FieldHud.HitKey>();
            Rect area = default;
            var camera = field.CameraPath;
            var lens = field.Lens;
            void Present(DuelView report)
            {
                view = report;
                publish(report);
                check(ReferenceEquals(field.InputReport(report), report), "missing submitted report");
                ObserveIncidents();
            }
            void Paint(int expected, bool panel = true)
            {
                var report = view!;
                ui.BeginLayout(lens.pixelWidth, lens.pixelHeight, -Vector2.one);
                area=FirstOrderArea;
                painted = CurrentSheet();
                paintedRevision = report.ConfigRevision;
                paintedProject = report.Research;
                paintedSite = report.ResearchSite;
                StandingPanel(report, CountRidge(report));
                check(Overview(report).Warning?.Id == 4 && operationsOpen && !ordersOpen,
                    "waiting worker or Operations was absent");
                hits.Clear();
                ui.SaveHits(hits);
                cells.Clear();
                int coverings = 0;
                foreach (var hit in hits)
                {
                    if (hit.Box == area) coverings++;
                    else if (area.Contains(hit.Box.center)) cells.Add(hit);
                }
                cells.Sort((a,b) => a.Box.x.CompareTo(b.Box.x));
                check(coverings == (panel ? 1 : 0) && cells.Count == expected,
                    $"advisory overlap or missing action ({coverings} full, {cells.Count} buttons)");
            }
            // Identify buttons by their left-to-right positions in the real
            // advisory, independently of the bound target or shortcut.
            const int look = 0, next = 1, acknowledge = 2, back = 3;
            void Press(int slot) => check(ui.Hit(cells[slot].Pixels.center, true), "pointer fell through");
            void Focus(int slot)
            {
                ui.Blur();
                for (int i = 0; i < hits.Count && ui.Traverse(1); i++)
                    if (ui.Highlight(cells[slot].Box)) return;
                check(false, "advisory hidden behind another hit");
            }
            void Kept()
            {
                check(selected.SetEquals(new[] { 1 }) && operationsOpen && plans.Count == 0 &&
                    journal.Submitted == 1 && journal.Decided == 0 && journal.Issued.Count == 1 &&
                    journal.Issued.TryGetValue(1, out long at) && at == first.Tick,
                    "navigation changed selection, Operations, orders or the pending receipt");
            }

            try
            {
                ui.LayoutOnly = true;
                ui.Display = hudSettings;
                ridge = field;
                Present(first);
                camera.Start(first);
                camera.Focus(1);
                selected.Add(1);
                ToggleOperations();
                journal.Submit(1, new Directive(Maneuver.March, 1, first.Units[0].X, first.Units[0].Y), first.Tick);
                Paint(3);
                check(LiveFront(out var active) && active.Count == 3 && camera.FocusId == 1, "initial front");
                // Even a reused front and alert serial cannot transfer
                // a queued click to a different victim within that front.
                check(active.TryAt(0,out var stale) && IncidentCondition(first,stale)?.Id == stale.Impact.Id &&
                    IncidentCondition(quiet,stale) == null, "warning lost current condition or exposed an expired report");
                check(active.TryAt(1,out var replacement), "missing alternate victim");
                stale.Impact = replacement.Impact;
                check(!InspectFront(stale,active.Cut,false) && !InspectFront(stale,active.Cut,true) &&
                    currentFront == 0 && camera.FocusId == 1, "crossed victim inherited incident navigation");
                field.RevokeInput();
                Press(look);
                DispatchIncident(false, true, false);
                check(!LiveFront(out _) && currentFront == 0 && !incidentReturn.HasValue && camera.FocusId == 1,
                    "revoked visual sample accepted navigation");
                Present(first);
                Paint(3);
                Press(look);
                check(currentFront == 3 && incidentReturn.HasValue && camera.FocusId == 0, "look hit another owner");
                Paint(4);
                Focus(next);
                Paint(4);
                check(ui.Activate() && currentFront == 1, "focused next did not advance from third to first");
                check(DispatchIncident(false, false, false) && currentFront == 3,
                    "urgent shortcut stayed at the browsed front");
                check(DispatchIncident(false, true, false) && currentFront == 1,
                    "priority navigation did not retain the original cycle");
                Paint(4);
                Press(look);
                check(currentFront == 3, "pointer missed the most urgent front after cycling");
                check(DispatchIncident(false,true,false) && currentFront == 1 &&
                    DispatchIncident(false,true,false) && currentFront == 2, "shortcut skipped second front");
                Paint(4);
                Press(next);
                check(currentFront == 3, "pointer did not cycle to third front");
                check(DispatchIncident(true, false, false) && !incidentReturn.HasValue &&
                    currentFront == 0 && camera.FocusId == 1, "shortcut failed to restore follow");
                Kept();

                Paint(3);
                Focus(next);
                var old = new List<FieldHud.HitKey>(hits);
                var point = cells[next].Pixels.center;
                Present(expired);
                check(ui.Hit(point, true) && currentFront == 0 && !incidentReturn.HasValue,
                    "retired click followed a different successor");
                Paint(3);
                check(cells[next].Pixels.Contains(point) && !ui.SameHit(old, point) && !ui.Activate() &&
                    currentFront == 0 && !incidentReturn.HasValue, "replacement inherited focus or a delayed click");
                Press(next);
                check(currentFront == 2, "new click missed the live successor");
                Paint(4);
                Focus(acknowledge);
                check(ui.Activate() && currentFront == 0 && LiveFront(out var log) &&
                    log.TryGet(2, out var heard) && heard.Acknowledged &&
                    log.TryGet(3, out var urgent) && !urgent.Acknowledged, "acknowledged the wrong incident");
                Paint(4);
                Press(back);
                check(camera.FocusId == 1 && !incidentReturn.HasValue, "pointer return lost follow");
                Kept();

                DispatchIncident(false, false, false);
                Paint(4);
                watch = new RidgeWatch(first.Own, RidgeConfig.Standard, first.Layout, 0);
                Press(back);
                DispatchIncident(true, false, false);
                check(!LiveFront(out _) && incidentReturn.HasValue && camera.FocusId == 0,
                    "Watch accepted a player return");
                ObserveIncidents();
                check(!incidentReturn.HasValue && currentFront == 0 && incidentCut == 0, "Watch kept a player pose");
                watch = null;
                Present(expired);
                camera.Focus(1);
                Paint(3);
                Press(look);
                Present(quiet);
                Paint(1, panel: false);
                check(incidentReturn.HasValue && currentFront == 3, "expiry discarded the return action");
                Press(0);
                check(!incidentReturn.HasValue && camera.FocusId == 1, "return was covered by the waiting worker");
                Paint(0);
                check(ui.Hit(area.center * ui.PixelScale, false), "waiting worker did not regain the advisory");
                Kept();
                ResetRidge();
                check(incidentCut == 0 && !incidentReturn.HasValue && currentFront == 0 && !operationsOpen,
                    "desk reset left incident state");
            }
            finally
            {
                // Never let desk destruction dispose the borrowed motion
                // fixture, even if releasing the Watch owner fails.
                ridge = null;
                view = null;
                watch = null;
            }
        }
    }
}
#endif
