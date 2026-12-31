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
        private RidgeField? ridge;
        private static readonly Color Copper=new Color(1,.59f,.34f);
        private RidgeInputAcquisition.Edge? dispatchEdge;
        private ulong dragSession;
        private RidgeField.InputSurface dragSurface;
        private double pointerQueueMs=-1;
        private bool HeldAtEdge(RidgeInputAcquisition.Chord key)=>(dispatchEdge!.Value.Keys&key)!=0;
        private bool RidgeShift=>stickyQueue || (dispatchEdge.HasValue ?
            HeldAtEdge(RidgeInputAcquisition.Chord.Shift) : RidgeBindings.Shift);

        // A site or specialist preview changes the action, not the display,
        // submission or HUD hit that is allowed to trigger it.
        private bool FieldPointer=>CanCommand && !TextEntry && !controlsOpen && !historyOpen &&
            !libraryOpen && issueDraft==null && !choosingHome;
        private bool TargetingField=>ChoosingWoodland || positioningOperation || PlacingCampus || PlacingBridge || ChoosingOperationTarget;
        private bool TargetLeft=>dispatchEdge is { } e && (e.Down&RidgeInputAcquisition.Button.Left)!=0;
        private bool TargetRight=>dispatchEdge is { } e && (e.Down&RidgeInputAcquisition.Button.Right)!=0;

        // An inspector click must not steal keyboard aim or HUD focus. Keep
        // edges in order for the normal dispatch and retired-frame hit checks.
        private bool FieldPressed(RidgeInputAcquisition events)
        {
            if(!events.Pressed || !SheetReady || view==null || ridge==null) return false;
            double now=Time.realtimeSinceStartupAsDouble;
            foreach(var edge in events)
                if(edge.Down!=RidgeInputAcquisition.Button.None && ridge.AcceptsInput(view,edge,now)) return true;
            return false;
        }

        private static string Machine(Side s)=>s==Side.FarShore ? "Lintel" : "April";

        private static string Relation(DuelView v,int seat) =>
            seat==v.Seat ? "Own" : v.Hostile(seat) ? "Rival" : v.Friendly(seat) ? "Ally" : "Neutral";

        private static Color ReportTint(DuelView v,int seat) =>
            seat==v.Seat ? Mint : v.Hostile(seat) ? Copper : v.Friendly(seat) ? White : Quiet;

        private bool clean,adminOpen,ridgeStarted;
        private Hull? placement;
        private int placementFoundation;
        private readonly Dictionary<int,HashSet<int>> groups=new Dictionary<int,HashSet<int>>();
        private int lastIdle;
        private enum Sheet { None, Controls, History, Library, Save, Watch, Lobby, Connecting, Ready, Waiting, Admin, Command, Clean, Confirm, Result }
        private Sheet painted;
        private int paintedRevision,paintedProject,paintedSite;
        private string? studyRequest;
        private int requestedProject,requestedSite;

        private Sheet CurrentSheet()
        {
            if (controlsOpen) return Sheet.Controls;
            if (historyOpen) return Sheet.History;
            if (matchNaming) return Sheet.Save;
            if (libraryOpen) return Sheet.Library;
            if (watch!=null) return Sheet.Watch;
            if (adminOpen) return Sheet.Admin;
            if (view==null) return session==null ? Sheet.Lobby : Sheet.Connecting;
            if (view.Winner>=0) return Sheet.Result;
            if (confirming) return Sheet.Confirm;
            if (view.Tick==0) return view.Plan==0 ? Sheet.Ready : Sheet.Waiting;
            return clean ? Sheet.Clean : Sheet.Command;
        }

        private void ResetRidge()
        {
            ridge!.RevokeInput();
            ClearIncidents();
            ClearWoodland();
            showActivity=false;
            CloseMatch();
            ResetOverview();
            ResetControls();
            ResetReceipts();
            ResetAim();
            fieldGesture=FieldGesture.Context;
            cautiousTravel=autoRally=exactGroup=false;
            CloseOperations();
            ClearBridgeSite();
            ClearCampusSite();
            ResetHomestead();
            ReleaseInset();
            if (adminOpen) SetAdmin(false);
            campusOpen=tacticsOpen=crossingsOpen=rosterOpen=utilitiesOpen=ordersOpen=clean=ridgeStarted=false;
            firstOrdersDismissed=false;
            shelterId=wreckId=0;
            supplyTarget=terrainTarget=-1;
            placement=null;
            siteNotice=null;
            lastIdle=0;
            studyRequest=escortRequest=recoveryNotice=campusNotice=null;
            requestedGuards.Clear();
            groups.Clear();
            ClearPlans();
            painted=Sheet.None;
        }

        private void RidgeSnapshot(DuelView v,bool first)
        {
            if (first || v.Winner>=0)
            {
                groups.Clear();
                ClearWoodland();
                ClearPlans();
            }
            else if (planning) ObservePlans(v);
            // A delayed acknowledgement can arrive after the request timed
            // out. Never let a paused solo view send regular orders live.
            if (v.Paused && !planning && !adminOpen && SoloAdmin(v))
            {
                clean=false;
                planning=true;
                painted=Sheet.None;
            }
            if (v.Winner>=0)
            {
                ResetControls();
                historyOpen=false;
                CloseOperations();
                campusOpen=tacticsOpen=crossingsOpen=rosterOpen=utilitiesOpen=ordersOpen=false;
                if (adminOpen) SetAdmin(false);
                clean=false;
                placement=null;
                message="";
                until=0;
                selected.Clear();
                return;
            }
            // Effective settings come from the host. Joining with an invite
            // does not accept them or expose the host's editing privileges.
            if (first && v.Tick==0 && !v.Solo && v.Plan==0) ShowAdmin();
            ObserveHomestead(v);
            ObserveSiteOrder(v);
            ObserveOperation(v);
            if (placement.HasValue && v.Layout.FreePlacement)
            {
                bool available=placement==Hull.Ferry ? SelectedFerry(v,landingFerry) : HasSelectedWorker(v);
                if (!available || placementRevision!=v.ConfigRevision)
                {
                    CancelBuild();
                    painted=Sheet.None;
                    Notice("Placement cancelled. Check the selection and current rules.");
                }
            }
            else if (placement.HasValue)
            {
                var active=RidgeOrders.Build(v,selected,RidgeOrders.PadFor(v,placement.Value));
                int foundation=active.Target.What==Subject.Unit ? active.Target.Id : 0;
                if (!active.Allowed || placementFoundation!=foundation)
                {
                    placement=null;
                    painted=Sheet.None;
                    Notice("Placement cancelled. Recheck your worker, site and stock.");
                }
            }
            if (ridgeStarted || v.Tick<=0) return;
            ridgeStarted=true;
            selected.Clear();
            foreach (var u in v.Units)
                if (u.Seat==v.Seat && u.Kind==Hull.Worker && u.Health>0) selected.Add(u.Id);
        }

        private bool CanCommand => watch==null && view!=null && !view.IsAllSeatsObserver && view.InPlay(view.Seat) && view.Tick>0 && view.Winner<0 && !confirming && !adminOpen &&
            (!planning || (view.Paused && adminPending==null));

        private void ShowAdmin()
        {
            if (!planning && view!=null) CancelBuild();
            ClearBridgeSite();
            ClearCampusSite();
            if (planning) { Notice($"Resume your plan with {Shortcut(RidgeKey.Plan)} before opening Admin."); return; }
            if (adminOpen || view?.Winner>=0 || (session!=null && view==null)) return;
            CloseOperations();
            placement=null;
            dragging=clean=confirming=false;
            SetAdmin(true);
        }

        private void ConfirmConcede()
        {
            CloseMatch();
            if (view!=null) CancelBuild();
            ClearBridgeSite();
            ClearCampusSite();
            if (view==null || view.Winner>=0 || adminOpen) return;
            CloseOperations();
            dragging=clean=false;
            placement=null;
            confirming=true;
        }

        private void CancelBuild()
        {
            if(woodlandPlan!=null) SetWoodlandPlan(null);
            ResetAim();
            fieldGesture=FieldGesture.Context;
            ClearOperationTarget();
            ClearBridgeSite();
            ClearCampusSite();
            // The free preview owns its hint. The timed notice can still be
            // an acknowledgement or refusal of a different order.
            if (!placement.HasValue || view?.Layout.FreePlacement!=true) message="";
            placement=null;
            dragging=false;
        }

        private void SelectMobile(RidgeSeatOverview.MobileGroup group)
        {
            if (!CanCommand) return;
            CancelBuild();
            RidgeSeatOverview.SelectMobile(view!,group,selected);
            if (selected.Count==0) Notice("No matching units on the field.");
        }

        private void SelectAll()=>SelectMobile(RidgeSeatOverview.MobileGroup.All);
        private void SelectArmy()=>SelectMobile(RidgeSeatOverview.MobileGroup.Army);
        private void SelectWorkers()=>SelectMobile(RidgeSeatOverview.MobileGroup.Workers);
        private void SelectScouts()=>SelectMobile(RidgeSeatOverview.MobileGroup.Scouts);

        private void SelectContact(int id)
        {
            var v=view;
            if (v==null || !CanCommand || !RidgeSelection.CanSelect(v,RidgeSelection.Find(v,id))) return;
            CancelBuild();
            RidgeSelection.Toggle(selected,id,false);
        }

        private static bool IdleWorker(Contact u) => RidgeSeatOverview.IdleWorker(u);

        private void SelectIdle()
        {
            if (!CanCommand) return;
            var v=view!;
            int first=int.MaxValue,next=int.MaxValue;
            foreach (var u in v.Units)
                if (u.Seat==v.Seat && IdleWorker(u))
                {
                    first=Math.Min(first,u.Id);
                    if (u.Id>lastIdle) next=Math.Min(next,u.Id);
                }
            if (first==int.MaxValue) { Notice("All workers are busy."); return; }
            lastIdle=next==int.MaxValue ? first : next;
            SelectContact(lastIdle);
        }

        private void SelectHQ()
        {
            if (!CanCommand) return;
            var v=view!;
            Contact? fallback=null;
            foreach (var u in v.Units)
            {
                if (u.Seat!=v.Seat || u.Health<=0 || !RidgeDesigns.Qualifies(u.Kind) || u.BuildTicks>0) continue;
                if (u.Kind==Hull.Base) { SelectContact(u.Id); return; }
                if (fallback==null || u.Kind==Hull.Depot) fallback=u;
            }
            if (fallback!=null) SelectContact(fallback.Id);
            Notice(fallback==null ? "No completed HQ." : $"HQ lost. Selected your {RidgeOrders.Name(fallback.Kind)}.");
        }

        // A repainted Follow control cannot transfer to a new sighting or
        // another viewer. The keyboard uses the same current selection.
        internal static int FollowTarget(DuelView displayed,DuelView current,
            RidgeSeatOverview.Selection group,Contact? expected)
        {
            var actor=group.Follow;
            if(actor==null || !RidgeSelection.SameSession(displayed,current) ||
                expected!=null && !actor.SameSighting(expected) ||
                !ReferenceEquals(actor,current.ReportedContact(actor.Id)) ||
                !RidgeSelection.CanSelect(current,actor)) return 0;
            return actor.Id;
        }

        private void FocusSelection(DuelView displayed,Contact? expected=null)
        {
            if(!CanCommand) return;
            var current=view!;
            int id=FollowTarget(displayed,current,CountRidge(current).Group,expected);
            if(id!=0) ridge!.Focus(id);
            else Notice("Select a unit or building to follow.");
        }

        private bool CanBuildSelection(DuelView v,Hull kind)=>
            RidgeOrders.BuildNeed(v,selected,kind).Length==0;
        private bool CanStopSelection(DuelView v)=>RidgeOrders.CanStop(v,selected);

        private void Acknowledge(string text)
        {
            if (planning) { PlannedNotice(); return; }
            audioBus.PlayOneShot(orderSound);
            message=text;
            until=Time.unscaledTime+1.2f;
        }

        private void Train(Hull kind,Directive? displayed=null)
        {
            if (!CanCommand) return;
            var v=view!;
            if (RidgeOrders.Training(v,selected,kind,RidgeRecruitment.From(v)) is not { } order)
            { Notice("Check cost, queue space and unit capacity."); return; }
            if(displayed is { } prior && (order.Unit!=prior.Unit || order.X!=prior.X || order.Y!=prior.Y))
            { Notice("Production changed. Check the new order."); return; }
            if (RidgeDesigns.Landmark(kind))
            {
                BeginOperationSite(v,order);
                return;
            }
            if (Send(order))
                Acknowledge($"Requested {RidgeOrders.Name(kind)} production.");
        }

        private void Study(int siteId,int project)
        {
            if (!CanCommand || project<1 || project>RidgeAdvance.LastProject) return;
            var v=view!;
            var site=RidgeSelection.Find(v,siteId);
            if (site==null || site.Seat!=v.Seat || !selected.Contains(siteId) || site.Kind!=Hull.Depot) return;
            string need=RidgeAdvance.Need(v,site,project);
            if (need.Length>0) { Notice(need); return; }
            if (RidgeOrders.Study(v,selected,siteId,project,Send))
            {
                Acknowledge($"Research requested   ·   {RidgeAdvance.Name(v.Own,project)}");
                if (!planning)
                {
                    studyRequest=message;
                    requestedProject=project;
                    requestedSite=siteId;
                }
            }
        }

        private void ObserveStudy(DuelView v)
        {
            if (studyRequest==null) return;
            if (message!=studyRequest || Time.unscaledTime>=until) { studyRequest=null; return; }
            // Coalescing can skip the whole in-progress view of a short study.
            bool received=RidgeSelection.Find(v,requestedSite) is Contact lab &&
                RidgeAdvance.StudyAt(v,lab).Id==requestedProject;
            if (!received && v.Doctrine!=requestedProject && v.Fit!=requestedProject &&
                !(requestedProject==3 && v.Siege) &&
                !(requestedProject==RidgeAdvance.Network && v.NetworkBuilt)) return;
            studyRequest=null;
            message="";
            until=0;
        }

        private void CancelStudy(int siteId)
        {
            if (!CanCommand) return;
            var v=view!;
            if (RidgeSelection.Find(v,siteId) is not Contact site) return;
            int project=RidgeAdvance.StudyAt(v,site).Id;
            if (RidgeOrders.CancelStudy(v,selected,siteId,Send))
                Acknowledge($"Cancellation requested   ·   {RidgeAdvance.Name(v.Own,project)}");
        }

        private void BeginFreePreview(Hull kind,int revision)
        {
            ResetAim();
            fieldGesture=FieldGesture.Context;
            CloseOperations();
            campusOpen=tacticsOpen=crossingsOpen=rosterOpen=utilitiesOpen=ordersOpen=false;
            dragging=clean=false;
            placement=kind;
            placementRevision=revision;
            siteOverHud=true;
            painted=Sheet.None;
        }

        private void StartBuild(Hull kind)
        {
            CloseOperations();
            ClearBridgeSite();
            ClearCampusSite();
            if (!CanCommand) return;
            var v=view!;
            if (v.Layout.FreePlacement)
            {
                string need=RidgeOrders.BuildNeed(v,selected,kind);
                if (need.Length!=0) { Notice(need); return; }
                BeginFreePreview(kind,v.ConfigRevision);
                return;
            }
            var order=RidgeOrders.Build(v,selected,RidgeOrders.PadFor(v,kind),kind);
            if (!order.Allowed) { Notice(order.Hint); return; }
            dragging=clean=false;
            placement=kind;
            placementFoundation=order.Target.What==Subject.Unit ? order.Target.Id : 0;
            message="";
        }

        private void StopSelection()=>StopSelection(false);

        private void StopSelection(bool reset)
        {
            if (!CanCommand) return;
            CancelBuild();
            var v=view!;
            int count=RidgeOrders.Stop(v,selected,d=>SendMember(reset ?
                new Directive(d.Action,d.Unit,flags:OrderFlags.Reset) : d));
            if (count>0) Acknowledge((reset ? "Stop and reset" : "Stop")+$" requested   ·   {count} of {selected.Count}");
        }

        // A tag owns its painted pixel even when its target just disappeared.
        // Pass it through the same current identity check as a mesh hit.
        private Target? RidgeMarker(DuelView v,Vector2 pixel)
        {
            var fieldView=ridge!;
            Target? marker=null;
            if (fieldView.Borrowed is { } prior) marker=prior.LabelAt(pixel);
            else if (!clean && labelSubmission==fieldView.SubmittedSequence)
            {
                int id=RidgeContactLabel(pixel);
                if (id>0) marker=new Target(Subject.Unit,id);
                else if ((id=RidgeNodeLabel(pixel))>=0) marker=new Target(Subject.Node,id);
                else if (!v.Layout.FreePlacement && (id=RidgePadLabel(pixel))>=0) marker=new Target(Subject.Pad,id);
            }
            return marker;
        }

        private Target RidgeTarget(DuelView v,Vector2 pixel)
        {
            if(keyboardAim && nextContact!=0 && dispatchEdge==null && pixel==aimPixel)
            {
                if(contactPainted && ridge!.InputReport(v) is { } sampled &&
                    ContactPoint(v,sampled,contactAim,null,out var point,out var target) && point==pixel)
                    return target;
                return new Target(Subject.Lost,-1);
            }
            return RidgeSelection.TargetAt(ridge!,v,pixel,RidgeMarker(v,pixel));
        }

        private int SendFormation(IReadOnlyList<Directive> orders)
        {
            var link=session?.Link;
            long now=System.Diagnostics.Stopwatch.GetTimestamp();
            long first=0;
            int sent=link?.SendFormation(orders,out first) ?? 0;
            for (int i=0;i<sent;i++) Submitted(link!,first+i,orders[i],now);
            if (sent!=orders.Count) Notice("Order could not be sent.");
            return sent;
        }

        private RidgeOrders.Order ResolveRidge(DuelView v,Vector2 pixel)
        {
            var gesture=!placement.HasValue ? Gesture : FieldGesture.Context;
            var target=placement.HasValue && v.Layout.FreePlacement ? PlacementTarget(v,pixel,placement.Value) :
                gesture==FieldGesture.Context ? RidgeTarget(v,pixel) : BareGround(pixel);
            int heading=placement.HasValue ? PlacementHeading(v,placement.Value,target) : 0;
            var order=RidgeOrders.Resolve(v,selected,target,placement,heading);
            if (!order.Allowed) return order;
            if (gesture==FieldGesture.AttackMove && order.Action!=Maneuver.March)
                return new RidgeOrders.Order("Choose mobile crews to attack-move.");
            return order.WithIntent(IntentFlags(order.Action,gesture));
        }

        private string RidgeHint(DuelView v)
        {
            if (ChoosingWoodland) return WoodlandInstruction();
            if (PlacingCampus) return CampusSiteHint;
            if (PlacingBridge) return BridgeSiteHint;
            var pixel=FieldPixel;
            if (dragging || !ridge!.Lens.pixelRect.Contains(pixel) || ui.Hit(Pointer,false))
                return "Shift + right-click queues    Alt moves    "+Shortcut(RidgeKey.AttackMove)+" attack-moves    "+Shortcut(RidgeKey.Orders)+" order options";
            var order=ResolveRidge(v,pixel);
            if (!order.Allowed) return order.Hint;
            if (!placement.HasValue)
            {
                if(order.Target.What==Subject.Grove && order.Action==Maneuver.ClearSite)
                    return (keyboardAim ? "Enter" : "Right-click")+"   ·   Review   ·   "+order.Hint;
                string label=CommandLabel(order);
                string how=(order.Flags&OrderFlags.Append)!=0 ? "Queue" : keyboardAim ? "Enter" : "Right-click";
                return how+"   ·   "+(label.Length==0 ? order.Hint : label+"   ·   "+order.Hint)+
                    (RidgeStanding.Queueable(order.Action) ? $"   ·   Shift queues   ·   {Shortcut(RidgeKey.Orders)} options" : "");
            }
            return (keyboardAim ? "Enter   ·   " : placement.HasValue ? "Left-click   ·   " : "Right-click   ·   ")+order.Hint;
        }

        private void DispatchRidge(DuelView v,Vector2 pixel)
        {
            if (!CanCommand || view!=v || ridge!.InputReport(v)==null ||
                !ConfirmPinned && ui.Hit(ui.HudPixel(pixel),false)) return;
            if (placement.HasValue && v.Layout.FreePlacement && placementRevision!=v.ConfigRevision)
            { CancelBuild(); Notice("Rules changed. Choose the action again."); return; }
            if (placement==Hull.Ferry && !SelectedFerry(v,landingFerry))
            { CancelBuild(); Notice("Ferry selection changed. Choose the landing again."); return; }
            var order=ResolveRidge(v,pixel);
            if (!order.Allowed)
            {
                // A free-site refusal belongs to this footprint. Its live
                // preview already shows the reason, including at the shore.
                if (!placement.HasValue || !v.Layout.FreePlacement) Notice(order.Hint);
                return;
            }
            if(order.Action==Maneuver.ClearSite && order.Target.What==Subject.Grove)
            { PreviewWoodlot(v,order); return; }
            SubmitRidge(v,order);
        }

        private bool SubmitRidge(DuelView v,RidgeOrders.Order order,
            RidgeFormation.RouteChoice route=RidgeFormation.RouteChoice.Fastest)
        {
            var priorNotice=(message,until);
            long beforeOrders=submitted;
            RidgeFormation.Preview? formation=null;
            int n=order.Action==Maneuver.March && order.Target.What==Subject.Ground && order.Eligible>1
                ? RidgeOrders.Issue(v,selected,order,SendIntent,preview=>formation=preview,
                    planning ? null : SendFormation,localSettings,route)
                : RidgeOrders.Issue(v,selected,order,SendIntent,preferences:localSettings,route:route);
            if (n<order.Eligible && planning && pendingGesture==null && (message,until)!=priorNotice) return false;
            if (n==0)
            {
                // A full private plan or failed send supplies a specific reason.
                if ((message,until)==priorNotice && formation is { } denied && !denied.Route.Available && denied.Route.Eligible>0)
                    Notice(denied.Route.Hint);
                else if ((message,until)==priorNotice)
                    Notice(order.Action==Maneuver.March && v.Units.Exists(u=>u.Seat==v.Seat &&
                        selected.Contains(u.Id) && RidgeConvoy.Large(u.Kind)) ?
                        "No clear route. Check the crossing width and space around the destination." :
                        "No orders sent. Check the selection and target.");
                return false;
            }
            if (planning && !PlannedNotice()) return false;
            placement=null;
            ResetAim();
            fieldGesture=FieldGesture.Context;
            if (RidgeSiting.IsPlacement(order.Action) || order.Action==Maneuver.ResumeSite)
            {
                RequestSiteOrder(v,order);
                painted=Sheet.None;
                return true;
            }
            string action=order.Action switch
            {
                Maneuver.March when order.Target.What==Subject.Water => "Sailing",
                Maneuver.March when order.Target.What==Subject.Unit => "Berthing",
                Maneuver.March=>"Move", Maneuver.ClearSite=>"Clearing", Maneuver.Land=>"Landing",
                Maneuver.Shelter=>"Boarding", _=>order.Action.ToString()
            };
            string label=CommandLabel(order);
            if (label.Length>0) action=label;
            if ((order.Flags&OrderFlags.Append)!=0) action="Queue "+action;
            if(route==RidgeFormation.RouteChoice.ScoutsAhead)
                Acknowledge($"Scouts only   ·   {n} "+(planning ? "planned" : "requested")+$"   ·   {selected.Count-n} unchanged");
            else if (formation is { } move && (move.Unassigned.Count!=0 || move.Displaced.Count!=0))
            {
                string detail=move.Unassigned.Count>0 ? $"   ·   {move.Unassigned.Count} without space" : "";
                if (move.Displaced.Count>0) detail+=$"   ·   {move.Displaced.Count} shifted";
                if (move.Unsent.Count>0) detail+=$"   ·   {move.Unsent.Count} unsent";
                if (selected.Count>move.Eligible) detail+=$"   ·   {selected.Count-move.Eligible} ineligible";
                Acknowledge($"{action}   ·   {move.Sent} sent{detail}");
            }
            else if ((n<order.Eligible || order.Eligible<selected.Count))
            {
                Acknowledge($"{action}   ·   {n} sent   ·   {order.Eligible-n} unsent   ·   {selected.Count-order.Eligible} ineligible");
            }
            else Acknowledge(n==order.Eligible ? $"{action} requested   ·   {n} ordered" :
                $"{action} requested   ·   {n} of {order.Eligible} ordered");
            if (!planning && order.Action==Maneuver.March && receiptLink!=null && receiptLink==session?.Link)
            {
                // Formation detail is independent of the transient request.
                bool shifted=formation is { } f && f.Displaced.Count!=0;
                journal.BindMoveRequest(v,order,beforeOrders,n,selected.Count,shifted ? "" : message,
                    formation?.Unassigned.Count ?? 0);
            }
            return true;
        }

        // Changing presentation isn't a request to abandon a preview. Only a
        // gesture spanning two different hit maps must end. Snapshot validation
        // still cancels an invalid crew, site, rule revision or authorization.
        private void TogglePresentation()=>SwitchPresentation(input.Events,true);

        private bool SwitchPresentation(RidgeInputAcquisition events,bool requested)
        {
            if (!CanCommand || planning || CurrentSheet() is not (Sheet.Command or Sheet.Clean)) return false;
            if(!requested)
            {
                if(!clean || !SheetReady || view==null || ridge==null) return false;
                var lens=ridge.Lens;
                double now=Time.realtimeSinceStartupAsDouble;
                while(events.TryTake(out var edge))
                    if(WakeTactical(edge,lens.targetDisplay,lens.pixelRect) && ridge.AcceptsInput(view,edge,now))
                    { requested=true; break; }
                if(!requested) return false;
            }
            // Retire the whole press, including queued commands and any
            // buttons still down. Only the next camera can stamp a new edge.
            events.Cancel();
            events.Submitted=default;
            CloseMatch();
            dragging=keyboardAim=false;
            ClearContactAim();
            ui.Blur();
            painted=Sheet.None;
            clean=!clean;
            if(!clean && pinnedSpan.HasValue) bridgePointer=FieldPixel;
            return true;
        }

        internal static bool WakeTactical(in RidgeInputAcquisition.Edge edge,int display,Rect lens) =>
            edge.Down!=RidgeInputAcquisition.Button.None && edge.Display==display && lens.Contains(edge.Pixel);

        // Observation keeps the live camera. A return press owns its entire
        // update, including late releases and any queued command in this frame.
        private bool PresentationInput()
        {
            if (!CanCommand || planning || CurrentSheet() is not (Sheet.Command or Sheet.Clean)) return false;
            if (SwitchPresentation(input.Events,keys.Down(RidgeKey.Clean) || clean && keys.Down(RidgeKey.Cancel))) return true;
            if (!clean) return false;
            if (keys.Down(RidgeKey.Controls)) ShowControls();
            else if (keys.Down(RidgeKey.Sound)) ToggleMatchSound();
            else if (keys.Down(RidgeKey.Window)) toggle();
            else if (!RidgeBindings.Modifier) ridge!.Navigate(false,keys);
            return true;
        }

        private void RidgeInput(Vector2 pointer)
        {
            if (!PlannedNotice()) return;
            var v=view;
            if (KeyboardInput()) return;
            pointer=Pointer;
            if (BoardTyping()) return;
            if (ReadCoordinates(v)) return;
            if (LibraryInput(pointer)) return;
            if (keys.Down(RidgeKey.Cancel))
            {
                if (adminOpen && localPanel) BackLocal();
                else if (adminOpen) SetAdmin(false);
                else if (ExitHomestead()) return;
                else if (ChoosingWoodland) SetWoodlandPlan(null);
                else if (ChoosingOperationTarget) ClearOperationTarget();
                else if (operationsOpen) ToggleOperations();
                else if (placement.HasValue || PlacingBridge || PlacingCampus || positioningOperation ||
                    fieldGesture!=FieldGesture.Context) CancelBuild();
                else if (ordersOpen) ToggleOrders();
                else if (campusOpen) ToggleCampus();
                else if (utilitiesOpen) ToggleUtilities();
                else if (rosterOpen) ToggleRoster();
                else if (tacticsOpen) ToggleTactics();
                else if (crossingsOpen) ToggleCrossings();
                else if (dragging) dragging=false;
                else if (confirming) confirming=false;
                else ConfirmConcede();
                return;
            }
            if (keys.Down(RidgeKey.Admin) && !confirming)
            {
                if (adminOpen) SetAdmin(false);
                else ShowAdmin();
                return;
            }
            if (adminOpen && AdminTyping()) return;

            // Hit lists are built on Repaint. Never click through a newly
            // opened sheet or a stale selection. Individual actions also
            // revalidate their actor, target and price against the current view.
            if (!SheetReady)
            { dragging=false; return; }
            if (!FieldPointer && Input.GetMouseButtonDown(0) && ui.Hit(pointer,false))
            {
                dragging=false;
                siteOverHud=true;
                ui.Hit(pointer,true);
                return;
            }
            if (adminOpen)
            {
                if (v!=null && v.Paused && SoloAdmin(v) && !adminNaming)
                    ridge!.Navigate(AdminBlocksCamera(pointer),keys);
                return;
            }
            if (v!=null && HomesteadInput(v,pointer)) return;
            if (!CanCommand || v==null) return;
            OrderOnRidge(v,pointer);
        }

        private void OrderOnRidge(DuelView v,Vector2 pointer)
        {
            var fieldView=ridge!;
            bool chord=RidgeBindings.Modifier;
            var pixel=FieldPixel;
            bool blocked=ui.Hit(pointer,false) || !fieldView.Lens.pixelRect.Contains(pixel);
            siteOverHud=blocked;
            if (!chord && AdjustAim(v,pixel)) return;
            if (!chord) fieldView.Navigate(blocked,keys,keyboardAim);
            if (!chord)
            {
                if(keys.Down(RidgeKey.Append))
                { stickyQueue=!stickyQueue; Notice(stickyQueue ? "Queue and add on." : "Queue and add off."); return; }
                if(keys.Down(RidgeKey.Exact)) { ArmGesture(FieldGesture.Move); return; }
                if(keys.TapAttack && keys.Down(RidgeKey.AttackMove)) { ArmGesture(FieldGesture.AttackMove); return; }
            }
            if (!chord && keys.Down(RidgeKey.Operations)) { ToggleOperations(); return; }
            if (!chord && keys.Down(RidgeKey.Plan) && SoloAdmin(v)) { TogglePlanning(); return; }
            if (!chord && keys.Down(RidgeKey.Campus)) { ToggleCampus();return; }
            if (!chord && keys.Down(RidgeKey.Tactics)) { ToggleTactics(); return; }
            if (!chord && keys.Down(RidgeKey.Crossings)) { ToggleCrossings(); return; }
            if (!chord && keys.Down(RidgeKey.Roster)) { ToggleRoster(); return; }
            if (!chord && keys.Down(RidgeKey.Utilities)) { ToggleUtilities(); return; }
            if (!chord && keys.Down(RidgeKey.Orders)) { ToggleOrders(); return; }
            if (keys.Down(RidgeKey.Focus)) { FocusSelection(v); return; }
            if (chord && keys.Down(RidgeKey.All)) { SelectAll(); return; }
            for (int n=1;n<=9;n++)
                if (Input.GetKeyDown((KeyCode)((int)KeyCode.Alpha0+n))) { Group(v,n,chord); return; }
            if (!chord && keys.Down(RidgeKey.Army)) { SelectArmy(); return; }
            if (!chord && keys.Down(RidgeKey.Scouts)) { SelectScouts(); return; }
            if (!chord && keys.Down(RidgeKey.Idle)) { SelectIdle(); return; }
            if (!chord && keys.Down(RidgeKey.HQ)) { SelectHQ(); return; }

            if (TargetingField && input.Events.Pressed)
            { DrainFieldPointer(v,fieldView,input.Events); return; }
            if (TargetInput(v,pixel,blocked,chord)) return;
            if ((!blocked || ConfirmPinned) && placement is Hull kind)
            {
                if (!chord && ConfirmPoint)
                { DispatchRidge(v,pixel); return; }
                if (RidgeDesigns.Added(kind) && !input.Events.Pressed)
                    PreviewOperationSite(v,kind,pixel);
            }
            if (!chord && !blocked && keyboardAim && !placement.HasValue && ConfirmPoint)
            { DispatchRidge(v,pixel); return; }
            if (!chord && !blocked && keyboardAim && keys.Down(RidgeKey.Pick))
            {
                if (placement.HasValue) { DispatchRidge(v,pixel); return; }
                var target=RidgeTarget(v,pixel);
                if(target.What is Subject.None or Subject.Ground && !RidgeShift && PickSupport(v,pixel)) return;
                RidgeSelection.Apply(fieldView,v,pixel,pixel,RidgeShift,selected,target);
                return;
            }
            DrainFieldPointer(v,fieldView,input.Events);
        }

        private bool TargetInput(DuelView v,Vector2 pixel,bool blocked,bool chord) =>
            WoodlandTarget(v,pixel,blocked,chord) || OperationSiteInput(v,pixel,blocked) || CampusSiteInput(v,pixel,blocked) ||
            BridgeSiteInput(v,pixel,blocked) || operationsOpen && OperationInput(v,pixel,blocked,chord);

        private void DrainFieldPointer(DuelView v,RidgeField fieldView,RidgeInputAcquisition events)
        {
            while (FieldPointer && SheetReady && view==v && events.TryTake(out var edge))
            {
                // Display indices refer to Unity render surfaces. The optional
                // read-only inspector must never issue orders on the tactical lens.
                double now=Time.realtimeSinceStartupAsDouble;
                if (!fieldView.BeginInput(v,edge,now))
                {
                    dragging=false;
                    continue;
                }
                dispatchEdge=edge;
                pointerQueueMs=edge.DelayMs(now);
                try
                {
                    if (!ApplyPointer(v,fieldView,edge)) return;
                }
                finally { fieldView.EndInput(); dispatchEdge=null; pointerQueueMs=-1; }
            }
        }

        private bool ApplyPointer(DuelView v,RidgeField fieldView,RidgeInputAcquisition.Edge edge)
        {
            var pixel=edge.Pixel;
            var pointer=ui.HudPixel(pixel);
            bool over=ui.Hit(pointer,false);
            if(fieldView.Borrowed is { } prior && !ui.SameHit(prior.Hud,pointer))
            {
                dragging=false;
                return true;
            }
            bool blocked=over || !fieldView.Lens.pixelRect.Contains(pixel);
            siteOverHud=blocked;
            if ((edge.Down&RidgeInputAcquisition.Button.Left)!=0 && over)
            {
                dragging=false;
                ui.Hit(pointer,true);
                return false;
            }
            if (TargetingField)
            {
                if(edge.Down==RidgeInputAcquisition.Button.None) return true;
                dragging=false;
                TargetInput(v,pixel,blocked,true);
                return false;
            }
            if ((edge.Down&RidgeInputAcquisition.Button.Right)!=0)
            {
                dragging=false;
                if (placement.HasValue) { CancelBuild(); return false; }
                if (!blocked) DispatchRidge(v,pixel);
                return true;
            }
            if ((edge.Down&RidgeInputAcquisition.Button.Left)!=0 && !blocked)
            {
                if (placement.HasValue) { DispatchRidge(v,pixel); return false; }
                start=pixel;
                dragSession=fieldView.InputSession;
                dragSurface=fieldView.Surface;
                dragging=true;
            }
            if (dragging && (edge.Up&RidgeInputAcquisition.Button.Left)!=0)
            {
                dragging=false;
                if (blocked || dragSession!=fieldView.InputSession || !dragSurface.Matches(fieldView.Lens)) return true;
                message="";
                Target? marker=RidgeSelection.Click(fieldView.Lens,start,pixel) ? RidgeTarget(v,pixel) : null;
                if(marker.HasValue && marker.Value.What is Subject.None or Subject.Ground && !RidgeShift && PickSupport(v,pixel))return true;
                RidgeSelection.Apply(fieldView,v,start,pixel,RidgeShift,selected,marker);
            }
            return true;
        }

#if UNITY_EDITOR
        // Only the Editor's inactive input fixture calls this. Use the live
        // desk and journal directly so contract changes fail at compile time.
        internal void CheckTacticalWake(RidgeField field,DuelView report,Action<double> publish,
            Action<bool,string> require)
        {
            try
            {
                var events=new RidgeInputAcquisition();
                var lens=field.Lens;
                var center=lens.pixelRect.center;
                var hud=ui;
                hud.LayoutOnly=true;
                selected.Add(1);
                ridge=field;
                view=report;
                placement=Hull.Depot;
                fixedPoint=(1200,2300);
                aimHeading=900;
                int display=lens.targetDisplay,activated=0;
                double step=Time.realtimeSinceStartupAsDouble/16,at=0;
                void Paint()
                {
                    at+=step;
                    publish(at);
                    events.Submitted=field.Submitted;
                    hud.BeginLayout(lens.pixelWidth,lens.pixelHeight,default);
                    painted=CurrentSheet();
                    paintedRevision=report.ConfigRevision;
                    paintedProject=report.Research;
                    paintedSite=report.ResearchSite;
                }
                void Capture(RidgeInputAcquisition.Button button,int screen,double offset=0)=>
                    events.Capture(1,at+step*offset,center,screen,1,button,RidgeInputAcquisition.Chord.None);
                bool Switch(bool key)=>SwitchPresentation(events,key);
                void Drain()=>DrainFieldPointer(report,field,events);
                bool Unchanged()=>journal.Submitted==0 && selected.SetEquals(new[]{1}) &&
                    fixedPoint== (1200,2300) && aimHeading==900;
                void Reject(string mode,int screen,double offset=0)
                {
                    Capture(RidgeInputAcquisition.Button.Right,screen,offset);
                    require(events.Count==1 && !FieldPressed(events),mode+" accepted a foreign press");
                    Drain();
                    require(events.Count==0 && Unchanged(),mode+" bypassed guarded dispatch");
                    Capture(RidgeInputAcquisition.Button.None,screen);
                    events.EndFrame();
                }

                Paint();
                Capture(RidgeInputAcquisition.Button.Right,display);
                require(Switch(true) && clean && events.Count==0 && Unchanged(),
                    "clean shortcut leaked its queued order");
                events.EndFrame();
                Paint();
                Capture(RidgeInputAcquisition.Button.None,display);
                Capture(RidgeInputAcquisition.Button.Left,display+1);
                require(!Switch(false) && clean,"inspector changed presentation");
                Capture(RidgeInputAcquisition.Button.None,display+1);
                Capture(RidgeInputAcquisition.Button.Left,display,-.5);
                require(!Switch(false) && clean,"old tactical click woke clean view");
                Capture(RidgeInputAcquisition.Button.None,display);
                Capture(RidgeInputAcquisition.Button.Left,display,.1);
                Capture(RidgeInputAcquisition.Button.Left|RidgeInputAcquisition.Button.Right,display,.2);
                require(Switch(false) && !clean && events.Count==0 &&
                    events.Submitted.Sequence==0 && placement==Hull.Depot && Unchanged(),
                    "wake passed a queued right-click to the preview");
                events.EndFrame();
                Paint();
                Capture(RidgeInputAcquisition.Button.Right,display,-.5);
                Capture(RidgeInputAcquisition.Button.Left|RidgeInputAcquisition.Button.Right,display);
                Capture(RidgeInputAcquisition.Button.None,display,.1);
                require(events.Count==0 && Unchanged(),"late release rearmed before neutral");
                Reject("retired clean frame",display,-.5);
                require(placement==Hull.Depot,"stale press cancelled placement");
                placement=null;
                campusOpen=true;
                campusActor=1;
                Reject("campus",display+1);
                require(campusActor==1,"inspector cleared campus");
                campusOpen=false;
                campusActor=null;
                positioningOperation=true;
                Reject("operation",display+1);
                require(positioningOperation,"inspector cleared operation");
                positioningOperation=false;
                crossingsOpen=true;
                bridgeWorker=1;
                pinnedSpan=(1500,1800);
                Reject("crossing",display+1);
                require(bridgeWorker==1 && pinnedSpan== (1500,1800),
                    "inspector changed bridge pins");
                crossingsOpen=false;
                bridgeWorker=0;
                operationsOpen=true;
                operationTarget=FieldOp.Unload;
                Reject("specialist",display+1);
                require(operationTarget==FieldOp.Unload,"inspector cleared specialist");
                Capture(RidgeInputAcquisition.Button.Right,display,.2);
                Drain();
                require(operationTarget==FieldOp.None && Unchanged(),"deliberate cancel lost");
                Capture(RidgeInputAcquisition.Button.None,display,.3);
                events.EndFrame();
                Paint();
                var click=hud.HudPixel(center)/hud.PixelScale;
                hud.Block(new Rect(click.x-5,click.y-5,10,10),()=>activated++);
                Capture(RidgeInputAcquisition.Button.Left,display);
                Capture(RidgeInputAcquisition.Button.None,display,.1);
                Drain();
                events.EndFrame();
                Drain();
                require(activated==1 && Unchanged(),"fresh tactical activation lost or repeated");
                dispatchEdge=new RidgeInputAcquisition.Edge(1,at,center,display,1,
                    RidgeInputAcquisition.Button.None,RidgeInputAcquisition.Button.Right,
                    RidgeInputAcquisition.Chord.Alt|RidgeInputAcquisition.Chord.Shift,field.SubmittedSequence);
                require(ArmedHint(report,false)=="Exact move · Queue when supported" && Unchanged(),
                    "Move and queue modifiers were hidden.");
                dispatchEdge=new RidgeInputAcquisition.Edge(1,at,center,display,1,
                    RidgeInputAcquisition.Button.None,RidgeInputAcquisition.Button.Right,
                    RidgeInputAcquisition.Chord.None,field.SubmittedSequence);
                fieldGesture=FieldGesture.AttackMove;
                require(ArmedHint(report,false)=="Attack-move · Choose a field target" && Unchanged(),
                    "Armed attack-move was hidden.");
                fieldGesture=FieldGesture.Context;
                dispatchEdge=null;
                require(HintBacking(0,false)==1 && HintBacking(NoticeSeconds*.75f,false) is >0 and <1 &&
                    HintBacking(NoticeSeconds*.75f,true)==1 && HintBacking(NoticeSeconds,true)==0 &&
                    HintBacking(NoticeSeconds,false)==0,"Optional hint fade escaped the notice interval.");

                // Keep this on the submitted tactical desk. Hovered faction
                // information may occupy the same pixels as a future action.
                // Exercise the actual click, focus and cancellation callbacks.
                hud.Begin(default);
                var receipts=new System.Collections.Generic.List<FieldHud.HitKey>();
                void MatchRow(bool hover=false)
                {
                    hud.BeginLayout(960,540,default);
                    var point=hud.Actual(CompanyButton).center;
                    hud.BeginLayout(960,540,hover ? point : -Vector2.one);
                    painted=CurrentSheet();
                    MatchControls(report,new LedgerFields(hud,showFieldKeys,false));
                }
                MatchRow(true);
                var match=hud.Actual(CompanyButton).center;
                var exit=hud.Actual(new LedgerFields(hud,showFieldKeys,false).Surrender).center;
                hud.Hit(exit,true);
                require(!showCompany && !confirming && Unchanged(),"hover exposed surrender");
                require(hud.Hit(match,true) && showCompany && Unchanged(),"deliberate Match click");
                MatchRow();
                hud.SaveHits(receipts);
                CancelPointer();
                hud.Hit(exit,true);
                require(!showCompany && !confirming && Unchanged(),"interrupted match click");
                MatchRow();
                require(hud.Traverse(1) && hud.Activate() && showCompany,"digital Match access");
                MatchRow();
                require(!hud.SameHit(receipts,exit),"stale exit survived a disclosure cycle");
                require(Switch(true) && clean && !showCompany && Unchanged(),"Match survived clean view");
                require(Switch(true) && !clean && !showCompany && Unchanged(),"Match reopened on return");
                MatchRow();
                require(!hud.Hit(exit,true) && !confirming,"hidden exit retained a hit");
                require(hud.Hit(match,true) && showCompany,"reopen Match");
                MatchRow();
                require(hud.Traverse(1) && hud.Traverse(1) && hud.Activate() && confirming &&
                    !showCompany && journal.Submitted==0,"digital exit skipped confirmation");
                hud.BeginLayout(960,540,default);
                RidgePrompt(report);
                require(hud.Traverse(1) && hud.Activate() && !confirming && !showCompany &&
                    journal.Submitted==0 && selected.SetEquals(new[]{1}),"Keep playing failed");
            }
            finally
            {
                ridge=null;
                view=null;
            }
        }
#endif

        private void DrawRidge()
        {
            var v=view;
            if(showCompany && (CurrentSheet()!=Sheet.Command || !CanCommand)) CloseMatch();
            painted=CurrentSheet();
            paintedRevision=v?.ConfigRevision ?? 0;
            paintedProject=v?.Research ?? 0;
            paintedSite=v?.ResearchSite ?? -1;
            if (controlsOpen) { DrawControls(); return; }
            if (historyOpen) { DrawHistory(); return; }
            if (matchNaming) { DrawSaveMatch(); return; }
            if (libraryOpen) { DrawLibrary(); return; }
            if (watch!=null && v!=null) { DrawWatch(v); return; }
            if (adminOpen) { DrawAdmin(v); return; }
            if (painted==Sheet.Clean) return;
            if (v!=null && painted==Sheet.Command) { RidgePanel(v); DrawAimControls(v); return; }
            if (v!=null && painted==Sheet.Ready && DrawHomestead(v)) { DrawAimControls(v); return; }
            if (v==null) RidgeLobby(ui.W,ui.H);
            else RidgePrompt(v);

            var footer=new Rect(0,ui.H-39,ui.W,39);
            bool alert=painted!=Sheet.Result && Time.unscaledTime<until && message.Length>0;
            ui.Fill(footer,Panel);
            ui.Block(footer);
            ui.Button(new Rect(8,ui.H-36,208,33),"Controls    F1",ShowControls);
            ui.Text(new Rect(224,footer.y,footer.width-228,footer.height),alert ? message : "Tab   Browse buttons      "+Shortcut(RidgeKey.Window)+"   Window      "+Shortcut(RidgeKey.Sound)+"   Sound      "+Shortcut(RidgeKey.Admin)+"   Match rules",16,
                alert ? Amber : White,false,TextAnchor.MiddleCenter);
        }

        private void RidgePrompt(DuelView v)
        {
            float x=ui.W*.5f-320,y=ui.H-236;
            ui.Block(new Rect(0,0,ui.W,ui.H));
            ui.Card(new Rect(x,y,640,174));
            bool done=v.Winner>=0;
            string heading=done ? (v.Outcome.Finish==RidgeFinish.Draw ? "Draw" : v.Outcome.Team==v.Participants[v.Seat].Team ? "Victory" : "Defeat") :
                confirming ? "Surrender this match?" : v.Plan==0 ? "Ready to deploy?" : "Waiting for your opponent";
            ui.Text(new Rect(x+15,y+12,610,43),heading,26,White,true,TextAnchor.MiddleCenter);
            if (done || confirming)
            {
                string line=v.DeadPosition && !v.Paired ? "The remaining forces cannot continue the contest." :
                    v.DeadPosition ? "Neither side can field a unit or attack a building." :
                    v.Outcome.Finish==RidgeFinish.Draw ? "No completed HQ, depot or tower remains." :
                    done ? "Match complete" : "Your opponent wins if you surrender.";
                ui.Text(new Rect(x+12,y+53,616,34),line,17,Quiet,false,TextAnchor.MiddleCenter);
            }
            else if (v.DeploymentConflict)
                ui.Fit(new Rect(x+12,y+53,616,34),"Starting positions overlap. Move your HQ or crew and ready again.",
                    17,Amber,true,TextAnchor.MiddleCenter);
            else OpeningPrompt(v,x,y);
            if (done)
                ui.Button(new Rect(x+170,y+101,300,49),"Return to lobby",Leave,true,
                    Time.unscaledTime-resultTime>=1);
            else if (confirming)
            {
                ui.Button(new Rect(x+32,y+101,280,49),"Keep playing",()=>confirming=false,true);
                ui.Button(new Rect(x+328,y+101,280,49),"Surrender",()=>
                {
                    if (confirming && view!=null && view.Winner<0) Send(new Directive(Maneuver.Concede));
                });
            }
            else
            {
                bool ready=v.Plan==0;
                ui.Button(ready ? new Rect(x+18,y+101,142,49) : new Rect(x+32,y+101,202,49),"Leave lobby",Leave);
                if (ready)
                    ui.Button(new Rect(x+168,y+101,162,49),"HQ and crew",BeginHomestead,
                        enabled:v.Layout.FreePlacement && !homePending);
                var accept=ready ? new Rect(x+338,y+101,284,49) : new Rect(x+250,y+101,358,49);
                if (v.Plan==0 && v.Solo)
                    ui.Button(accept,"Deploy   /   "+NameOf(v.Own),()=>
                    {
                        var current=view;
                        if (!homePending && current!=null && current.Tick==0 && current.Plan==0 && current.Solo &&
                            current.Winner<0 && current.Seat==v.Seat && current.ConfigRevision==v.ConfigRevision)
                            Send(new Directive(Maneuver.Commit,1));
                    },true,enabled:!homePending,binding:new HudTarget(v.Seat,(int)v.Own,revision:v.ConfigRevision));
                else ui.Button(accept,ready ? "Review rules & ready" : "View rules",
                    ShowAdmin,ready,enabled:!homePending);
            }
        }

        private void RidgeLobby(float w,float h)
        {
            float x=w-430,y=(h-660)*.5f;
            ui.Card(new Rect(x-30,y-10,430,666));
            ui.Label(x,y+17,"THE CROSSING     /     RIDGE",Mint,360);
            ui.Text(new Rect(x-2,y+47,376,55),"Battle for the banks",34,White,true);
            OpeningChoices(x,y);
            if(session==null)
            {
                ui.Button(new Rect(x,y+252,364,39),board==null ? "Map    /    Random map   ›" :
                    $"Map · {board.Width} m · {DistrictLabel(board.Capacity,board.AutomaticDistricts)}  ›",
                    ()=>boardOpen=!boardOpen,active:boardOpen);
                if(boardOpen) BoardMenu(y);
            }
            else if(view!=null)
            {
                var row=new Rect(x,y+252,364,39);
                var map=view.Layout;
                string districts=DistrictLabel(map.Capacity,map.AutomaticDistricts);
                string headline=$"{map.Code} · {map.Width} m · {districts}";
                if(ui.LabelWidth(headline,13,true)>row.width) headline=$"{map.Code} · {districts}";
                ui.Fit(row,headline,18,Amber,true);
            }
            if (session==null)
            {
                ui.Button(new Rect(x,y+302,364,44),"Admin   "+Shortcut(RidgeKey.Admin)+"   /   "+AdminSummary(),ShowAdmin);
                ui.Button(new Rect(x,y+358,364,54),"Skirmish vs AI",()=>Begin(true),true);
                string network=address==0 ? addresses.Count==1 ? "This Mac only" : "This Mac only   /   Switch to LAN ›" :
                    "Private LAN   "+addresses[address]+"  ›";
                ui.Button(new Rect(x,y+428,364,39),network,()=>address=(address+1)%addresses.Count,
                    enabled:addresses.Count>1);
                ui.Button(new Rect(x,y+478,176,48),"Host 1v1",()=>Begin(false));
                ui.Button(new Rect(x+188,y+478,176,48),"Join copied link",()=>Begin(false,true));
                ui.Button(new Rect(x,y+535,364,40),"Watch AI vs AI",BeginWatch,true);
                ui.Button(new Rect(x,y+583,176,46),"Saves & replays",()=>OpenLibrary());
                ui.Button(new Rect(x+188,y+583,176,46),"Rescue exercise",()=>
                {
                    gameObject.SetActive(false);
                    Destroy(gameObject);
                    // Destroy is deferred. Give up the pipeline now so the old
                    // desk cannot restore its frame cap over the rescue view.
                    ridge?.ReleaseOutput();
                    display?.Dispose();
                    field.StartRescue(localSettings);
                });
            }
            else
            {
                ui.Text(new Rect(x,y+324,365,65),session.Link?.Status ?? "Starting server…",21,White,true);
                if (!solo && session.Invite.Length>0 && session.Link?.Status=="Waiting for opponent")
                {
                    ui.Label(x,y+392,address==0 ? "THIS MAC ONLY" : "PRIVATE LAN   "+addresses[address],Amber,364);
                    ui.Button(new Rect(x,y+426,364,48),"Copy private link",()=>
                    {
                        if (session==null || session.Invite.Length==0) return;
                        GUIUtility.systemCopyBuffer=session.Invite;
                        Notice("Private link copied.");
                    },true);
                    ui.Text(new Rect(x,y+487,364,45),address==0 ?
                        "To invite another Mac, cancel and choose\na private LAN address before hosting." :
                        "Share this link only on a trusted network.",16,Quiet);
                }
                ui.Button(new Rect(x,y+567,364,46),"Cancel",Leave);
            }
        }
    }
}
