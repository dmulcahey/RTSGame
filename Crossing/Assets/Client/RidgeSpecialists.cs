#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using static Crossing.FieldHud;
using FieldOrders = Crossing.RidgeActions;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        // Operations extends the ordinary command sheet. Rows hold the IDs the
        // player actually saw. A new snapshot cannot retarget a click by index.
        private const int OperationPageSize=6;
        private enum OperationChoice { Select, Use, Target, Place, Recruit, Services, Crossings, Research, Jobs, Works }
        private readonly List<(string Name,string Detail,string Quote,string Need,Action Choose,HudTarget Binding)> operationRows=new();
        private bool operationsOpen;
        private int operationActor,operationCursor,operationRevision;
        private FieldOp operationTarget;
        private bool ChoosingOperationTarget=>operationTarget!=FieldOp.None;
        internal static Rect OperationsCard(int rows)=>new(16,119,568,161+50*Math.Clamp(rows,1,OperationPageSize));
        private Rect OperationsArea=>OperationsCard(operationRows.Count);

        private void ClearOperationTarget()
        {
            if (!ChoosingOperationTarget) return;
            operationTarget=FieldOp.None;
            operationCursor=0;
            painted=Sheet.None;
        }

        private void CloseOperations()
        {
            operationsOpen=false;
            operationActor=operationCursor=0;
            operationRows.Clear();
            ClearOperationTarget();
        }

        private void ToggleOperations()
        {
            if (!CanCommand) return;
            if (operationsOpen) CloseOperations();
            else
            {
                CancelBuild();
                campusOpen=tacticsOpen=crossingsOpen=rosterOpen=utilitiesOpen=ordersOpen=clean=false;
                operationsOpen=true;
            }
            painted=Sheet.None;
        }

        private void ObserveOperation(DuelView v)
        {
            if (!ChoosingOperationTarget) return;
            var actor=RidgeSelection.Find(v,operationActor);
            if (operationRevision==v.ConfigRevision && actor!=null && actor.Seat==v.Seat &&
                selected.Contains(actor.Id) && Array.IndexOf(FieldOrders.Options(v,actor),operationTarget)>=0) return;
            ClearOperationTarget();
            Notice("Targeting cancelled. Check the operator and current rules.");
        }

        private static string OperationRole(DuelView v,Hull kind) => kind switch
        {
            Hull.Worker=>v.Own==Side.Custodians ? "District operator" : "Household tender",
            Hull.Patrol=>v.Own==Side.Custodians ? "Cordon" : "Limpet",
            Hull.Heavy=>v.Own==Side.Custodians ? "Citadel" : "Orrery",
            Hull.Scout when v.Own==Side.Custodians=>"Usher",
            _=>""
        };

        private static string OperationName(DuelView v,Hull kind)
        {
            string name=RidgeTitle(kind,v.Own), role=OperationRole(v,kind);
            return role.Length==0 ? name : name+" · "+role;
        }

        private static bool PatchHeld(Contact actor) =>
            actor.Kind is Hull.Clinic or Hull.Ward or Hull.Procession && actor.Standby==Standby.Budget &&
            actor.Detail.Mode!=FieldOp.None && !actor.Detail.Offline && actor.GridHeld==0;

        private static string OperationPurpose(DuelView v,Contact actor) => actor.Kind switch
        {
            _ when PatchHeld(actor)=>v.KeepAlloy>0 ?
                $"Gather alloy or lower the {v.KeepAlloy} alloy reserve in Standing orders   O." :
                "Gather alloy to resume automatic treatment.",
            Hull.Worker=>v.Layout.FreePlacement ? "Choose a site. The nearest available selected worker builds it." :
                "Specialist buildings need a free-placement map. Use the marked pads here.",
            Hull.Depot=>v.Config.Progression ? "Select this depot alone to research a doctrine and upgrades." :
                "Right-click clear ground to set a rally for new crews.",
            Hull.Base when v.Own==Side.FarShore=>"The emergency surveyor is available once from a cold or disabled shop.",
            Hull.Base=>"Train specialists at a depot or transit hall. Workers build new sites.",
            Hull.Hall=>"Train support crews here. Bring a Cradle alongside to refit it.",
            Hull.Clinic=>$"Assign an idle worker. Patches cost {v.Config.RepairCost} alloy above reserve.",
            Hull.Substation=>"Keep both substations powered for the Procession.",
            Hull.Crane=>$"Keep two cranes active. Lift sites within {FieldOrders.CraneReach*.001f:0.#} m of a crane.",
            Hull.Radiator=>"Cools the kiln. Park a folded Parasol here to change its kit.",
            Hull.Workshop=>"Train here or patch a crew parked at a workshop door.",
            Hull.Sluice=>"Right-click a land deposit. Loaded Sluices return to an HQ or depot.",
            Hull.Thimble=>"Right-click a land deposit or wait empty for a Sifter transfer.",
            Hull.Sifter=>"Right-click a land deposit. Transfer the load to an idle Thimble.",
            Hull.Ward=>$"Deploy to provide cover. Treatment costs {v.Config.RepairCost} alloy per crew above reserve.",
            Hull.Cradle=>actor.Detail.Fitted ? "Use Crossings   K   or refit rescue ramps at a transit hall." :
                "Park alongside a patient, occupied post or transit hall.",
            Hull.Bailiff=>$"Dislodge an exit blocker. Empty machines below {v.Config.EvacPercent}% HP may be captured.",
            Hull.Shuttle=>"Use Crossings   K   to work on a bridge.",
            Hull.Parasol=>"Use cover in the field or refit for cooling at a radiator yard.",
            Hull.Eccentric=>"A sweep needs a visible enemy in reach and room to turn.",
            Hull.Procession when actor.Detail.Offline=>"Restore both substations, civic service, power and compute.",
            Hull.Procession=>"Select crew and right-click to board. Use Services (U) to exit.",
            Hull.Mover when actor.Detail.Load>0 && actor.Detail.Offline=>"Landing held. Clear the site, change crane or return.",
            Hull.Mover=>"Lift an idle workshop or radiator. The original site stays reserved.",
            Hull.Patrol or Hull.Heavy=>"Deploy while stationary. Moving or attacking ends the hold.",
            Hull.Scout=>"Observe from a stationary position. Move to end the report.",
            _=>"Select a worker, producer or specialist to see its operations."
        };

        internal static string OperationStatus(DuelView v,Contact u,bool summary=false)
        {
            var d=u.Detail;
            bool held=PatchHeld(u);
            string state=held ? "Needs alloy" : d.Offline ? "Offline" : u.GridHeld!=0 ? "Needs "+UtilityHold(u.GridHeld) : d.Mode switch
            {
                FieldOp.Deploy=>d.Deployed ? "Deployed" : "Deploying",
                FieldOp.Pack=>"Packing", FieldOp.Transfer=>"Transferring", FieldOp.Sweep=>"Sweeping",
                FieldOp.Relocate=>"Delivering", FieldOp.Return=>"Returning", FieldOp.Unload=>"Unloading",
                FieldOp.Service when u.Kind==Hull.Scout=>"Reporting",
                FieldOp.Service when u.Kind==Hull.Workshop=>"Patching",
                FieldOp.Service=>"On duty", FieldOp.Treat=>"Treating", FieldOp.Repair=>"Repairing",
                FieldOp.None=>u.State==Work.Idle ? "Ready" : u.State.ToString(),
                _=>FieldOrders.Label(d.Mode)
            };
            string target=d.Target>0 && RidgeSelection.Find(v,d.Target)!=null ? $" #{d.Target}" : "";
            string progress=!held && d.Total>0 && d.Left>0 ? "   ·   "+JobTime(d.Left)+" left" : "";
            string load=u.Cargo>0 ? $"   ·   {u.Cargo} "+(u.CargoKind==1 ? "rare" : "alloy") : "   ·   Empty";
            if (u.Kind==Hull.Clinic)
            {
                string crew=d.Target==0 ? "No staff" : d.Deployed ? $"Staff #{d.Target}" : $"Worker #{d.Target} inbound";
                string supply=d.Partner>0 ? $"Linked #{d.Partner}" : v.Doctrine==2 ? $"Reserve {d.Charge}" :
                    $"{v.Config.ClinicPower*(d.Deployed ? 2 : 1)} MW";
                return $"{state}   ·   {crew}   ·   {supply}";
            }
            if (u.Kind==Hull.Procession)
            {
                int aboard=0;
                foreach (var r in v.Residents) if (r.Host==u.Id) aboard++;
                return (held ? state : d.Offline ? "Link down" : d.Mode==FieldOp.Service ? "In service" : "Parked")+
                    $"   ·   {aboard}/{v.Config.Bunks} aboard";
            }
            if (u.Kind==Hull.Mover && d.Load>0)
            {
                int packed=v.PackedBuildingId(u);
                if (packed==0) return state;
                if (summary) return $"{state} · #{packed}"+(d.Destination>0 ? $" · Crane #{d.Destination}" : "");
                string end=d.Destination>0 ? $" · Crane #{d.Destination}" : "";
                string remaining=d.Total>0 && d.Left>0 ? " · "+JobTime(d.Left) : "";
                return $"{state} · {RidgeTitle(d.Payload,v.Own)} #{packed}"+end+remaining;
            }
            if (u.Kind==Hull.Cradle)
            {
                if (summary && d.Mode==FieldOp.BridgeKit) return state+target+progress;
                return state+target+progress+(d.Fitted ? "   ·   Bridge kit" : "   ·   Ramps");
            }
            if (u.Kind==Hull.Parasol) return (d.Deployed ? "Deployed" : state+target+progress)+
                (d.Fitted ? "   ·   Cooling kit" : "   ·   Cover kit");
            if (u.Kind==Hull.Eccentric && d.Charge>0) return "Cooling   ·   "+JobTime(d.Charge);
            if (RidgeDesigns.Industrial(u.Kind))
                return state+target+progress+load+(u.Kind==Hull.Thimble && d.Deployed ?
                    summary ? " · Surveyed" : "   ·   Survey "+SurveyLocation(v.Layout,d.SurveyX,d.SurveyY) : "");
            if (v.Own==Side.FarShore && RidgeEconomy.Trainer(u.Kind) && u.Kind!=Hull.Dock)
                return (d.Returning ? "Cooling" : state+target+progress)+
                    $"   ·   Heat {d.Charge}/{FieldOrders.FarDuty(v)} t   ·   {FieldOrders.FarCooling(v)} hot slots";
            if (RidgeEconomy.Trainer(u.Kind)) return state+$"   ·   {u.Queued}/{v.Config.QueueLimit} queued";
            return state+target+progress;
        }

        private static string OperationLabel(Contact actor,FieldOp op) => (actor.Kind,op) switch
        {
            (Hull.Base,FieldOp.Recover)=>"Call reserve Thimble",
            (Hull.Clinic,FieldOp.Service)=>"Staff clinic",
            (Hull.Clinic,FieldOp.StandDown)=>"Release worker",
            (Hull.Workshop,FieldOp.Service)=>"Patch vehicle",
            (Hull.Scout,FieldOp.Service)=>"Report from here",
            (Hull.Procession,FieldOp.Service)=>"Start service",
            (Hull.Procession,FieldOp.StandDown)=>"Park Procession",
            (Hull.Thimble,FieldOp.Recover)=>"Restart kiln",
            (Hull.Cradle,FieldOp.BridgeKit)=>actor.Detail.Fitted ? "Fit rescue ramps" : "Fit bridge kit",
            (Hull.Sifter,FieldOp.Transfer)=>"Dispatch Thimble",
            _=>FieldOrders.Label(op)
        };

        private static string OperationGuide(DuelView v,Contact a,FieldOp op) => (a.Kind,op) switch
        {
            (Hull.Clinic,FieldOp.Service)=>"Choose an idle worker with no cargo or duty.",
            (Hull.Clinic,FieldOp.Treat)=>"Restore injured crews in reach.",
            (Hull.Clinic,FieldOp.Repair)=>"Repair nearby chassis and buildings.",
            (Hull.Workshop,FieldOp.Service)=>$"Park a damaged unit alongside. A patch costs {v.Config.RepairCost} alloy.",
            (Hull.Cradle,FieldOp.Recover)=>$"Choose a stopped, damaged vehicle. A patch costs {v.Config.RepairCost} alloy.",
            (Hull.Cradle,FieldOp.Evacuate)=>"Choose an occupied HQ or depot without a hold.",
            (Hull.Cradle,FieldOp.BridgeKit)=>"Choose an adjacent transit hall to change equipment.",
            (Hull.Bailiff,FieldOp.Dislodge)=>"Choose an enemy worker, guard or scout blocking a friendly exit.",
            (Hull.Sifter,FieldOp.Transfer)=>"Choose an idle, empty Thimble to collect and deliver the load.",
            (Hull.Parasol,FieldOp.Cooling or FieldOp.Cover)=>"Choose a working radiator yard beside the folded Parasol.",
            (Hull.Thimble,FieldOp.Recover)=>"Commit the ore aboard to a disabled kiln.",
            (Hull.Thimble,FieldOp.Repair)=>"Repair beside a cold shop.",
            (Hull.Thimble,FieldOp.Survey)=>"Certify this ground for the team.",
            (Hull.Mover,FieldOp.MoveShop)=>"Choose a nearby idle workshop or radiator yard.",
            (Hull.Mover,FieldOp.Relocate)=>"Choose a friendly destination crane.",
            (Hull.Mover,FieldOp.Return)=>"Reverse the lift or return the load to its original site.",
            (Hull.Mover,FieldOp.Unload)=>"Set the building down at the destination.",
            (_,FieldOp.Unload)=>"Resume the stopped delivery.",
            (_,FieldOp.StandDown)=>"End the current assignment.",
            _=>OperationPurpose(v,a)
        };

        private bool OperationReady(DuelView v,int actor) => operationsOpen && CanCommand &&
            operationRevision==v.ConfigRevision && operationActor==actor && selected.Contains(actor) &&
            RidgeSelection.Find(v,actor)?.Seat==v.Seat;

        private void PickOperation(int actor,FieldOp op)
        {
            var v=view;
            if (v==null || !OperationReady(v,actor)) return;
            var u=RidgeSelection.Find(v,actor)!;
            if (Array.IndexOf(FieldOrders.Options(v,u),op)<0)
            { Notice("The assignment changed. Review the current actions."); return; }
            if (!FieldOrders.Targeted(op,u.Kind)) { RequestOperation(v,actor,op,0); return; }
            operationTarget=op;
            operationCursor=0;
            painted=Sheet.None;
            dragging=false;
        }

        private void RequestOperation(DuelView v,int actor,FieldOp op,int target)
        {
            if (v!=view || !OperationReady(v,actor) || (target>0 && operationTarget!=op)) return;
            if (op is FieldOp.Relocate or FieldOp.Unload &&
                RidgeSelection.Find(v,actor)?.Kind==Hull.Mover)
            {
                string reason=RidgeOrders.OperationNeed(v,selected,actor,op,target);
                if (reason.Length!=0) Notice(reason);
                else BeginOperationSite(v,new Directive(Maneuver.Operate,actor,(int)op,target));
                return;
            }
            if (!RidgeOrders.Operate(v,selected,actor,op,target,SendField,out string need))
            {
                if (need.Length>0) Notice(need);
                return;
            }
            ClearOperationTarget();
            painted=Sheet.None;
            Acknowledge($"{OperationLabel(RidgeSelection.Find(v,actor)!,op)} requested   ·   #{actor}"+
                (target>0 ? $" to #{target}" : ""));
        }

        private string OperationHint(DuelView v,bool field)
        {
            var actor=RidgeSelection.Find(v,operationActor);
            if (actor==null) return "Select another operator.";
            if (field)
            {
                var target=RidgeTarget(v,FieldPixel);
                if (target.What==RidgeSelection.Subject.Unit)
                {
                    string need=RidgeOrders.OperationNeed(v,selected,actor.Id,operationTarget,target.Id);
                    return need.Length>0 ? need : $"Left-click   ·   {OperationLabel(actor,operationTarget)}   ·   #{target.Id}";
                }
            }
            return OperationGuide(v,actor,operationTarget);
        }

        private void MoveOperationCursor(int step)
        {
            if (operationRows.Count==0) return;
            operationCursor=(operationCursor+step+operationRows.Count)%operationRows.Count;
            painted=Sheet.None;
        }

        private void SwitchOperator(int step)
        {
            if (view==null || !CanCommand || !operationsOpen || ChoosingOperationTarget) return;
            var actors=view.Units.FindAll(u=>u.Seat==view.Seat && u.Health>0 && selected.Contains(u.Id));
            if (actors.Length<2) return;
            int index=Array.FindIndex(actors,u=>u.Id==operationActor);
            operationActor=actors[(index+step+actors.Length)%actors.Length].Id;
            operationCursor=0;
            painted=Sheet.None;
        }

        private void UseOperationRow(int index)
        {
            if (!CanCommand || view==null || !operationsOpen || operationRevision!=view.ConfigRevision ||
                (uint)index>=operationRows.Count || operationActor!=0 && !OperationReady(view,operationActor)) return;
            operationCursor=index;
            var row=operationRows[index];
            if (row.Need.Length>0) Notice(row.Need);
            else row.Choose();
        }

        private bool OperationInput(DuelView v,Vector2 pixel,bool blocked,bool chord)
        {
            if (!chord)
            {
                int step=keys.Down(RidgeKey.Previous) ? -1 : keys.Down(RidgeKey.Next) ? 1 : 0;
                if (step!=0)
                {
                    if (RidgeShift && !ChoosingOperationTarget) SwitchOperator(step);
                    else MoveOperationCursor(step);
                    return true;
                }
                if (keys.Down(RidgeKey.Confirm))
                { UseOperationRow(operationCursor); return true; }
            }
            if (!ChoosingOperationTarget) return false;
            if (TargetRight) ClearOperationTarget();
            else if (!blocked && (TargetLeft || keyboardAim && keys.Down(RidgeKey.Pick)))
            {
                var target=RidgeTarget(v,pixel);
                if (target.What==RidgeSelection.Subject.Unit)
                    RequestOperation(v,operationActor,operationTarget,target.Id);
                else Notice(OperationHint(v,false));
            }
            return true;
        }

        private static string OperationPrice(int alloy,int rare) =>
            rare==0 ? $"{alloy} alloy" : $"{alloy} alloy + {rare} rare";

        private void RequestRecruit(int id,Hull kind)
        {
            var v=view;
            if (v==null || !OperationReady(v,id)) return;
            string need=RidgeDesigns.Eligible(v,RidgeSelection.Find(v,id)!,kind);
            if (need.Length>0) { Notice(need); return; }
            if (RidgeDesigns.Landmark(kind))
            {
                BeginOperationSite(v,new Directive(Maneuver.Train,id,(int)kind));
                return;
            }
            if (RidgeOrders.Train(v,new[]{id},kind,Send)>0)
                Acknowledge($"Requested {RidgeTitle(kind,v.Own)} at #{id}.   J   View paid jobs.");
        }

        private void OpenOperationDesk(int actor,Action open)
        {
            if (view==null || !OperationReady(view,actor)) return;
            CloseOperations();
            SelectContact(actor);
            open();
        }

        private void OperationTargets(DuelView v,Contact actor)
        {
            int id=actor.Id;
            var op=operationTarget;
            foreach (var candidate in FieldOrders.Targets(v,actor,op))
            {
                int target=candidate.Id;
                var side=v.FactionOf(candidate.Seat);
                string name=RidgeTitle(candidate.Kind,side)+$" #{target}";
                long dx=actor.X-candidate.X,dy=actor.Y-candidate.Y;
                string distance=$"{Math.Sqrt(dx*dx+dy*dy)*.001:0.#} m";
                string detail=$"{NameOf(side)}   ·   {candidate.Health}/{candidate.Maximum} HP";
                if (op==FieldOp.Dislodge)
                {
                    int alloy=RidgeGrid.CaptureCost(v.Config.Price(candidate.Kind),v.Config);
                    int rare=RidgeGrid.CaptureCost(v.Config.RareCost(candidate.Kind),v.Config);
                    detail+="   ·   If captured, "+OperationPrice(alloy,rare);
                }
                operationRows.Add((name,detail,distance,"",()=>
                {
                    var now=view;
                    if (now!=null) RequestOperation(now,id,op,target);
                },new HudTarget(id,(int)OperationChoice.Target,target,(int)op,v.ConfigRevision,candidate.Sighting)));
            }
        }

        private void OperationList(DuelView v,Contact actor)
        {
            int id=actor.Id;
            if (actor.BuildTicks>0) return;
            if (ChoosingOperationTarget) { OperationTargets(v,actor); return; }
            foreach (var op in FieldOrders.Options(v,actor))
            {
                bool aimed=FieldOrders.Targeted(op,actor.Kind);
                string need=aimed ? "" : FieldOrders.Need(v,actor,op,0);
                operationRows.Add((OperationLabel(actor,op),OperationGuide(v,actor,op),
                    aimed ? "Choose target" : "",need,()=>PickOperation(id,op),
                    new HudTarget(id,(int)OperationChoice.Use,(int)op,need.Length>0 ? 1 : 0,v.ConfigRevision,actor.Sighting)));
            }
            foreach (var design in RidgeDesigns.All)
            {
                if (design.Side!=v.Own) continue;
                var kind=design.Kind;
                bool build=RidgeDesigns.Building(kind);
                if (build ? actor.Kind!=Hull.Worker || !v.Layout.FreePlacement :
                    !RidgeDesigns.CanProduce(actor.Kind,kind)) continue;
                string label=(build ? "Place " : RidgeDesigns.Landmark(kind) ? "Assemble " : "Train ")+design.Name;
                string price=OperationPrice(v.Config.Price(kind),v.Config.RareCost(kind));
                string time=JobTime(v.Config.Duration(kind));
                if (build)
                {
                    string info=$"{time} · Type {RidgeSiting.Count(v,kind)}/{v.Config.BuildingLimit(kind)}"+
                        $" · {SiteLedger(Overview(v).Roster)} · {design.Width*.001:0.#} × {design.Depth*.001:0.#} m footprint";
                    string need=RidgeOrders.BuildNeed(v,selected,kind);
                    operationRows.Add((label,info,price,need,()=>StartBuild(kind),
                        new HudTarget(id,(int)OperationChoice.Place,(int)kind,need.Length>0 ? 1 : 0,v.ConfigRevision,actor.Sighting)));
                }
                else
                {
                    string info=(FieldOrders.FarHot(kind) ? "Hot job   ·   " : "")+time+
                        $"   ·   {actor.Queued}/{v.Config.QueueLimit} queued   ·   J for paid jobs";
                    string need=RidgeDesigns.Eligible(v,actor,kind);
                    operationRows.Add((label,info,price,need,()=>RequestRecruit(id,kind),
                        new HudTarget(id,(int)OperationChoice.Recruit,(int)kind,need.Length>0 ? 1 : 0,v.ConfigRevision,actor.Sighting)));
                }
            }
            if (actor.Kind==Hull.Procession)
                operationRows.Add(("Passengers","Board or release crews and manage automatic exits.","Services   U","",
                    ()=>OpenOperationDesk(id,ToggleUtilities),new HudTarget(id,(int)OperationChoice.Services)));
            if (actor.Kind==Hull.Shuttle || actor.Kind==Hull.Cradle && actor.Detail.Fitted)
                operationRows.Add(("Bridge work","Choose a crossing to build or repair.","Crossings   K","",
                    ()=>OpenOperationDesk(id,ToggleCrossings),new HudTarget(id,(int)OperationChoice.Crossings)));
            if (actor.Kind==Hull.Depot && v.Config.Progression)
                operationRows.Add(("Research","Select this depot to see the technology bar below.","Tech","",()=>
                {
                    CloseOperations();
                    SelectContact(id);
                    painted=Sheet.None;
                },new HudTarget(id,(int)OperationChoice.Research)));
            if (RidgeEconomy.Trainer(actor.Kind) && actor.Queued>0)
                operationRows.Add(("Paid jobs","Inspect a queued unit or request a cancellation.","Crews   J","",
                    ()=>OpenOperationDesk(id,ToggleRoster),new HudTarget(id,(int)OperationChoice.Jobs)));
            if (actor.Kind==Hull.Worker && !planning && v.HomeWorks.Phase!=SitePhase.None)
                operationRows.Add(("Founding works","Manage supply, site work and recovery.","Works   V","",
                    ()=>OpenOperationDesk(id,ToggleCampus),new HudTarget(id,(int)OperationChoice.Works)));
        }

        private void OperationDirectory(DuelView v)
        {
            // Expose every kind already on our side, even an idle site behind
            // the panel. Selecting one does not send an order.
            var found=new HashSet<Hull>();
            foreach (var u in v.Units)
            {
                if (u.Seat!=v.Seat || u.Health<=0 || u.BuildTicks>0 ||
                    !(RidgeDesigns.Added(u.Kind) || u.Kind is Hull.Worker or Hull.Base or Hull.Depot or
                        Hull.Patrol or Hull.Heavy or Hull.Scout) || !found.Add(u.Kind)) continue;
                int id=u.Id;
                operationRows.Add(($"Select {OperationName(v,u.Kind)}",OperationPurpose(v,u),$"#{id}","",()=>
                {
                    SelectContact(id);
                    painted=Sheet.None;
                },new HudTarget(id,(int)OperationChoice.Select,(int)u.Kind,sighting:u.Sighting)));
            }
        }

        // Build this repaint's seat-authorized rows once, before the
        // marker pass. Both the first open and a shrinking target list
        // reserve exactly the height drawn and blocked by DrawOperations.
        private void PrepareOperationsCard(DuelView v)
        {
            var actor=RidgeSelection.Find(v,operationActor);
            if (actor==null || !selected.Contains(actor.Id) || actor.Seat!=v.Seat)
            {
                ClearOperationTarget();
                actor=v.Units.Find(u=>u.Seat==v.Seat && u.Health>0 && selected.Contains(u.Id));
                operationActor=actor?.Id ?? 0;
                operationCursor=0;
            }
            operationRevision=v.ConfigRevision;
            operationRows.Clear();
            if (actor==null) OperationDirectory(v);
            else OperationList(v,actor);
        }

        private void DrawOperations(DuelView v,Contact? first)
        {
            static bool TrainsCrews(Side side,Hull producer)
            {
                if (!RidgeEconomy.Trainer(producer)) return false;
                foreach (var design in RidgeDesigns.All)
                    if (design.Side==side && RidgeDesigns.CanProduce(producer,design.Kind)) return true;
                return false;
            }
            string cue=ChoosingOperationTarget ? "Pick target" : first?.Kind==Hull.Worker && v.Layout.FreePlacement ?
                "Faction sites" : first!=null && TrainsCrews(v.Own,first.Kind) ? "Train crews" : "";
            CommandTab(CommandTool.Operations,Shortcut(RidgeKey.Operations),"Operations",ToggleOperations,operationsOpen,cue);
            if (!operationsOpen) return;
            var actor=RidgeSelection.Find(v,operationActor);
            int count=operationRows.Count;
            operationCursor=Math.Clamp(operationCursor,0,Math.Max(0,count-1));
            int page=operationCursor/OperationPageSize,pages=(count+OperationPageSize-1)/OperationPageSize;
            int start=page*OperationPageSize;
            bool picking=ChoosingOperationTarget,group=selected.Count>1 && !picking;
            var box=OperationsArea;
            ui.Card(box);
            ui.Fill(new Rect(box.x+1,box.y+1,box.width-2,39),Blue);
            string heading=picking && actor!=null ? "TARGET   /   "+OperationLabel(actor,operationTarget) :
                "OPERATIONS   /   "+NameOf(v.Own);
            ui.Fit(new Rect(30,124,group ? 263 : 417,30),heading,16,Mint,true);
            if (group)
            {
                ui.Button(new Rect(303,124,83,29),"Previous",()=>SwitchOperator(-1),size:14,binding:new HudTarget(operationActor,-1));
                ui.Button(new Rect(390,124,72,29),"Next",()=>SwitchOperator(1),size:14,binding:new HudTarget(operationActor,1));
            }
            ui.Button(new Rect(467,124,103,29),picking ? "Back   Esc" : "Close   Esc",()=>
            {
                if (picking) ClearOperationTarget();
                else ToggleOperations();
            },size:14,binding:new HudTarget(operationActor,(int)operationTarget));
            string title=actor==null ? "Choose a crew or site" : $"{OperationName(v,actor.Kind)}   #{actor.Id}"+
                (group ? $"    ·    {selected.Count} selected" : "");
            ui.Fit(new Rect(30,161,540,25),title,18,White,true);
            string status=actor==null ? "Select on the field or choose the first available operator below." :
                picking ? OperationGuide(v,actor,operationTarget) :
                actor.BuildTicks>0 ? RidgeStatus(v,actor) : OperationStatus(v,actor);
            ui.Fit(new Rect(30,185,540,24),status,15,actor!=null && (actor.Detail.Offline || PatchHeld(actor)) ? Amber : Quiet);
            for (int i=start;i<Math.Min(count,start+OperationPageSize);i++)
            {
                int index=i;
                var row=operationRows[i];
                bool blocked=row.Need.Length>0,active=i==operationCursor;
                var area=new Rect(29,212+(i-start)*50,542,48);
                ui.Fill(area,Slate);
                var color=ui.Cell(area,()=>UseOperationRow(index),current:active,binding:row.Binding);
                ui.Fill(new Rect(area.x,area.y+5,3,38),blocked ? Amber : active ? Mint : Rule);
                ui.Fit(new Rect(area.x+12,area.y+1,330,23),row.Name,16,color,true);
                ui.Fit(new Rect(area.x+344,area.y+1,186,23),row.Quote,15,White,align:TextAnchor.MiddleRight);
                ui.Fit(new Rect(area.x+12,area.y+22,518,22),blocked ? row.Need : row.Detail,14,
                    blocked ? Amber : Quiet,minimum:12);
            }
            if (count==0)
            {
                string empty=picking && actor?.State==Work.Move ?
                    "Your operator is moving. Stop it, then choose a target." :
                    picking ? "No eligible targets. Point at a visible unit or site to check why." :
                    actor?.BuildTicks>0 ? "Complete this site first. Send a worker to resume the foundation." :
                    "No specialist orders here. Choose a worker, producer or field operator.";
                ui.Fit(new Rect(30,212,540,48),empty,16,Amber);
            }
            float bottom=box.yMax;
            string purpose=picking ? "Left-click a visible target or choose a row. Right-click to return." :
                actor!=null ? OperationPurpose(v,actor) : "I   Idle worker     ·     B   Home site     ·     L   Toggle Operations";
            ui.Fit(new Rect(30,bottom-63,540,24),purpose,15,White);
            ui.Fill(new Rect(30,bottom-36,540,1),Rule);
            ui.Fit(new Rect(30,bottom-34,pages>1 ? 359 : 538,30),
                ",  /  .   Move     Enter   Choose"+(group ? "     Shift + ,  /  .   Operator" : ""),
                14,Quiet,minimum:12);
            if (pages>1)
            {
                ui.Button(new Rect(397,bottom-31,49,26),"Prev",()=>
                    MoveOperationCursor((page+pages-1)%pages*OperationPageSize-operationCursor),size:13,
                    binding:new HudTarget(operationActor,page,(page+pages-1)%pages));
                ui.Text(new Rect(447,bottom-32,72,28),$"{page+1} / {pages}",14,Mint,true,TextAnchor.MiddleCenter);
                ui.Button(new Rect(520,bottom-31,50,26),"Next",()=>
                    MoveOperationCursor((page+1)%pages*OperationPageSize-operationCursor),size:13,
                    binding:new HudTarget(operationActor,page,(page+1)%pages));
            }
        }
    }
}
