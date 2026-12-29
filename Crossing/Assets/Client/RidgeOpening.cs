#nullable enable
using System.Collections.Generic;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private bool firstOrdersDismissed;

        private static string OpeningBudget(RidgeConfig rules,int stock)
        {
            int cost=rules.Price(Hull.Depot);
            string gap=cost>stock ? $" · {cost-stock} short" : "";
            return $"Start {stock} alloy · Depot {cost}"+gap;
        }

        private static string OpeningBrief(RidgeConfig rules,Side team,bool works)
        {
            if (!works) return "Select a worker and right-click an alloy deposit.";
            return team==Side.FarShore
                ? "Anchor on open ground to refine alloy."
                : $"Civic uses {rules.WorksReserve} MW or build for {rules.WorksBuildPrice} alloy.";
        }

        private string OpeningChoice(Side team)=>team==Side.FarShore ?
            $"{Shortcut(RidgeKey.Campus)}   Place your foundry." : $"{Shortcut(RidgeKey.Campus)}   Choose your power supply.";

        private void OpeningChoices(float x,float y)
        {
            // The local preset describes a new solo game or host. A guest
            // only gets a quote once the other host's rules have arrived.
            bool local=session==null;
            bool works=adminNext.WorksEnabled;
            void Line(int offset,string text,Color tint)=>ui.Fit(new Rect(x,y+offset,366,22),text,16,tint);
            Line(104,"Destroy enemy HQs, depots and towers.",White);
            if (local)
            {
                Line(126,works ? OpeningChoice(side) : "No industrial works on this map.",Amber);
                Line(148,OpeningBrief(adminNext,side,works),White);
                Line(170,OpeningBudget(adminNext,adminNext.StartAlloy),Quiet);
            }
            else Line(143,"Check the host’s rules before you deploy.",Quiet);

            void Choice(float left,Side team)
            {
                string title=NameOf(team);
                if (local)
                {
                    string alloy=CompactCommands ? "A" : " alloy";
                    title+=$"\nBridge {adminNext.BridgePrice(team,true)}{alloy} · {adminNext.BridgeTicks(team,true)/(float)Duel.Rate:0.#} s";
                }
                var area=new Rect(left,y+199,176,46);
                int size=15;
                while(size>12 && ui.LabelWidth(title,size,true)>area.width) size--;
                ui.Button(area,title,()=>side=team,active:side==team,enabled:local,size:size,binding:new HudTarget((int)team));
            }
            Choice(x,Side.FarShore);
            Choice(x+188,Side.Custodians);
        }

        private void OpeningPrompt(DuelView v,float x,float y)
        {
            bool works=v.HomeWorks.Phase!=SitePhase.None;
            string brief=OpeningBrief(v.Config,v.Own,works);
            if (works) brief=OpeningChoice(v.Own)+"   "+brief;
            ui.Fit(new Rect(x+12,y+50,616,23),brief,16,White,false,TextAnchor.MiddleCenter);
            string placement=v.Plan==0 && v.Layout.FreePlacement ?
                "Deploy or choose HQ and crew." :
                "Keep a completed HQ, depot or tower.";
            ui.Fit(new Rect(x+12,y+73,616,22),OpeningBudget(v.Config,v.Stock)+" · "+placement,
                15,Quiet,false,TextAnchor.MiddleCenter);
        }

        // Recompute from the seat's last report, even after a skipped snapshot.
        // Only dismissal persists. No timer, simulated progress or wallet deltas.
        private enum FirstFocus { None, Works, Alloy, Follow, Select, Resume, Build, Complete }

        internal static int OpeningAlloy(DuelView v)
        {
            int home=RidgeLayout.HomeNode(v.HomePad);
            if (RidgeStanding.SupplyReason(v,home).Length==0) return home;
            int nearest=-1;
            long distance=long.MaxValue;
            if(!v.Layout.TrySite(home,out var origin)) return -1;
            for (int i=0;i<v.Layout.DrySites;i++)
            {
                if (RidgeStanding.SupplyReason(v,i).Length!=0) continue;
                if(!v.Layout.TrySite(i,out var site) || RidgeLayout.IsRare(site.Type)) continue;
                long dx=site.X-origin.X,dy=site.Y-origin.Y;
                long d=dx*dx+dy*dy;
                if(d<distance) { distance=d; nearest=i; }
            }
            return nearest;
        }

        // Both selections use the same recipient, expiry and seek boundary.
        // A later receipt takes priority, even during the two-second window.
        private static BattleEvent LatestRepair(DuelView v)
        {
            if(v.Events.Length==0) return default;
            var last=v.Events[v.Events.Length-1];
            return last.IsRepair && last.Serial>v.EffectsThrough && last.Serial==v.EventSerial &&
                last.Tick>=0 && last.Tick<=v.Tick && v.Tick-last.Tick<=BattleEvent.PresentationTicks &&
                last.ValidPayload() ? last : default;
        }

        // Use the existing owner-selection pass and only the latest private receipt.
        // A new report, selection, perspective or seek needs no retained contact or timer.
        internal static (int Id,string Title,string Detail)? RepairAdvice(DuelView v,HashSet<int> selection,int assigned)
        {
            if(selection.Count==0 || v.PublicAudience || !v.Player(v.Seat)) return null;
            var last=LatestRepair(v);
            bool paid=last.IsRepair;
            int source=assigned>0 ? assigned : paid ? last.Source : 0;
            if(source<=0 || !selection.Contains(source)) return null;
            var worker=RidgeSelection.Find(v,source);
            if(worker==null || worker.Seat!=v.Seat || worker.Kind!=Hull.Worker) return null;
            bool working=worker.State==Work.Repair;
            if(!working && (assigned>0 || worker.State!=Work.Idle || !paid)) return null;
            int id=working ? worker.RepairId : last.Target;
            if(id<=0 || id==source) return null;
            var target=RidgeSelection.Find(v,id);
            if(target==null || target.Seat!=v.Seat || target.BuildTicks!=0 || target.Maximum<target.Health)
                return null;
            paid=paid && last.Source==source && last.Target==id &&
                (last.Outcome!=RidgeImpactOutcome.BraceRepair || target.Kind==Hull.Patrol);
            if(!working && (Crossing.RidgeActions.NeedsService(target) || !paid)) return null;
            string name=$"{RidgeTitle(target.Kind,v.Own)} #{id}";
            string title=!working ? name+" repaired" : worker.WorkTicks>0 || paid ? "Repairing "+name : name+" repair assigned";
            string detail=!paid ? $"Worker #{source}" : last.Outcome==RidgeImpactOutcome.BraceRepair ?
                $"{last.Brace} brace restored" : $"+{last.Repaired} HP";
            return (id,title,$"{detail} · {target.Health}/{target.Maximum} HP");
        }

        // Name the field target, not the identically named treasury balance.
        // Finding a deposit never supplies or expands a selection.
        internal static string GatherTask(bool workerSelected,bool emptySelection,bool idle)=>
            workerSelected ? "Right-click an alloy deposit" :
            emptySelection && idle ? "Select an idle worker to gather" : "Select a worker to gather";

        // The civic connection costs no alloy, but still draws grid power.
        // Show the independent plant's remaining cost, never a predicted gain.
        internal static string SupplyGap(int due)=>$"Works · Civic 0 alloy · Plant needs {due} more";

        private (FirstFocus Focus,int Id,string Title,string Detail,string Link) FirstOrder(DuelView v)
        {
            if (firstOrdersDismissed || !CanCommand || clean || planning || placement.HasValue ||
                campusOpen || tacticsOpen || crossingsOpen || ordersOpen || utilitiesOpen || rosterOpen) return default;
            var works=v.HomeWorks;
            bool fs=v.Own==Side.FarShore;
            var facts=Overview(v);
            var group=CountRidge(v);
            if(facts.Waiting || group.Directing) return default;
            if(RepairAdvice(v,selected,group.Repairer) is { } repair)
                return (FirstFocus.Follow,repair.Id,repair.Title,repair.Detail,"Look");
            var marching=group.Marching;
            var hauler=facts.Hauler;
            var producer=facts.Producer;
            var scout=facts.Scout;
            bool free=facts.AvailableWorkers>0, depot=facts.Depot;
            bool building=facts.BuildingDepot, training=facts.TrainingScout;
            int pausedDepot=facts.PausedDepot;
            if (marching!=null)
            {
                float dx=marching.TargetX-marching.X,dy=marching.TargetY-marching.Y;
                string load=CarriedOre(marching.Cargo,marching.CargoKind==1);
                return (FirstFocus.Follow,marching.Id,load+" aboard",
                    $"{Mathf.Sqrt(dx*dx+dy*dy)*.001f:0.#} m to destination","Follow");
            }
            bool alloy=v.Delivered>0 || v.AlloyFraction>0;
            bool paid=alloy || v.DeliveredRare>0 || v.RareFraction>0;
            string receipt=alloy ? "Total earned · "+StockAmount(v.Delivered,v.AlloyFraction)+" alloy" :
                paid ? "Total earned · "+StockAmount(v.DeliveredRare,v.RareFraction)+" rare" : "";
            if (producer==null && pausedDepot==0) return default;
            if (!depot && pausedDepot>0)
                return (FirstFocus.Resume,pausedDepot,"Depot needs a worker","Right-click to resume free.","Find depot");
            if (works.Phase==SitePhase.Disabled && !works.Committed)
                return (FirstFocus.Works,0,"Rebuild your works",$"Choose a free worker, then {Shortcut(RidgeKey.Campus)}.","View works");
            if (works.Phase==SitePhase.Cold && fs)
                return (FirstFocus.Works,0,"Anchor your foundry",
                    CompactCommands ? $"{Shortcut(RidgeKey.Campus)}   Anchor to earn alloy." : $"{Shortcut(RidgeKey.Campus)}   Pick clear ground. Loads wait for anchoring.","View works");
            int due=v.Config.WorksBuildPrice-v.Stock;
            if (works.Phase==SitePhase.Cold && (paid || due<=0))
                return (FirstFocus.Works,0,paid?receipt:"Choose your supply",
                    due>0?$"Plant needs {due} more alloy.":$"{Shortcut(RidgeKey.Campus)}   Civic or independent.","View works");
            if (hauler!=null && !paid)
            {
                string cargo=hauler.Cargo>0 ? $"{hauler.Cargo} raw aboard" :
                    hauler.WorkTicks>0 ? "Loading ore" : "Heading to ore";
                return (FirstFocus.Follow,hauler.Id,hauler.RouteHeld?"Route on hold":cargo,
                    fs && works.Busy ? "Loads wait for anchoring." :
                    works.Phase==SitePhase.Moving ? $"{Shortcut(RidgeKey.Campus)}   Anchor before payment." :
                    "Ore pays only on delivery.","Follow");
            }
            if (!paid && !free && works.Busy && works.Builder>0)
                return (FirstFocus.Follow,works.Builder,"Worker assigned to works","Gather once free.","Follow");
            if (alloy && (depot || building))
            {
                if (depot && scout?.State==Work.Move)
                    return (FirstFocus.Complete,0,"","","");
                if (scout!=null)
                    return (FirstFocus.Select,scout.Id,receipt,"Right-click ground to scout.","Select scout");
                if (producer!=null)
                    return (FirstFocus.Select,producer.Id,receipt,training ? $"Scout queued · {Shortcut(RidgeKey.Roster)} for crews." :
                        $"Scout {v.Config.Price(Hull.Scout)} alloy · HQ or depot","Select base");
            }
            if (producer!=null && !free && hauler==null && !paid)
                return (FirstFocus.Select,producer.Id,"No idle worker","Check worker training.","Select base");
            int price=v.Config.Price(Hull.Depot);
            if (alloy && !depot && !building && v.Stock>=price)
                return (FirstFocus.Build,0,receipt,CompactCommands ? $"Depot {price} · Pick a site." : $"Depot {price} alloy · left-click open ground.","Place depot");
            int node=OpeningAlloy(v);
            if (node<0) return default;
            string task=GatherTask(selected.Count!=0 && HasSelectedWorker(v),selected.Count==0,free);
            string detail=works.Phase==SitePhase.Cold ? SupplyGap(due) :
                alloy ? $"Depot {price} · {price-v.Stock} alloy short" :
                paid ? task : "Send idle workers to haul.";
            return (FirstFocus.Alloy,node,paid?receipt:task,detail,"Find alloy");
        }

        // A reported loss takes the tutorial slot, never an order receipt.
        // A click goes to the impact point. It cannot order a replacement,
        // reselect the casualty or point back toward a concealed attacker.
        private RidgeCamera.ReturnView? incidentReturn;
        private ulong incidentCut;
        private long currentFront;

        private void ClearIncidents()
        {
            incidentReturn=null;
            currentFront=0;
            incidentCut=0;
            ClearAttackAudio();
        }

        private void ObserveIncidents()
        {
            if(ridge==null || view==null || watch!=null || view.PublicAudience ||
                view.Winner>=0 || !view.InPlay(view.Seat))
            {
                if(incidentCut!=0 || incidentReturn.HasValue) ClearIncidents();
                return;
            }
            var log=ridge.Incidents(view);
            if(log.Cut!=incidentCut)
            {
                ClearIncidents();
                incidentCut=log.Cut;
            }
            var urgency=AttackWindow.TakeHighest(log);
            if(urgency>IncidentUrgency.Information) ReportAttack(view,urgency);
        }

        private bool LiveFront(out RidgeIncidents.Read log)
        {
            log=default;
            if(!CanCommand || view==null || ridge==null || clean || CurrentSheet()!=Sheet.Command ||
                !SheetReady || dragging || incidentCut==0) return false;
            var report=ridge.InputReport(view);
            if(report==null || report.EffectsThrough!=view.EffectsThrough ||
                report.EventSerial>view.EventSerial || view.Tick-report.Tick>BattleEvent.PresentationTicks) return false;
            log=ridge.Incidents(report);
            return log.Cut==incidentCut;
        }

        private bool InspectFront(in RidgeIncident item,ulong cut,bool acknowledge)
        {
            if(ridge==null || view==null || cut!=incidentCut || !LiveFront(out var log) ||
                !log.TryGet(item.Key,out var now) || now.AlertSerial!=item.AlertSerial ||
                now.Impact.Id!=item.Impact.Id || now.Impact.Seat!=item.Impact.Seat ||
                view.Tick-now.Tick>BattleEvent.PresentationTicks) return false;
            if(acknowledge)
            {
                if(!log.Acknowledge(now.Key,now.AlertSerial)) return false;
                currentFront=0;
                return true;
            }
            var camera=ridge.CameraPath;
            incidentReturn??=new RidgeCamera.ReturnView(camera);
            currentFront=now.Key;
            camera.InspectIncident(now.Impact.X,now.Impact.Y,hudSettings.ReducedEffects);
            return true;
        }

        private void ReturnToPost(ulong cut)
        {
            if(incidentReturn is not { } pose || ridge==null || cut!=incidentCut || !LiveFront(out _)) return;
            if(ridge.CameraPath.Restore(pose,hudSettings.ReducedEffects))
            {
                incidentReturn=null;
                currentFront=0;
            }
        }

        // One displayed incident and one actual successor for the mouse,
        // focus and bindings. A changed listener cannot reuse either target.
        internal static bool IncidentPair(RidgeIncidents.Read log,long current,
            out RidgeIncident item,out RidgeIncident next)
        {
            next=default;
            if(!log.TryGet(current,out item) && !log.TryTop(out item)) return false;
            if(log.Count>1) log.TryNext(item.Key,out next);
            return true;
        }

        // Cycling controls the displayed front and acknowledgement. A new
        // priority must remain reachable without moving the camera until
        // the player explicitly asks to go there.
        private static RidgeIncident UrgentFront(RidgeIncidents.Read log,in RidgeIncident shown) =>
            log.TryTop(out var priority) ? priority : shown;

        private bool IncidentInput()
        {
            bool back=keys.Down(RidgeKey.ReturnView), next=keys.Down(RidgeKey.NextIncident);
            bool ack=keys.Down(RidgeKey.Acknowledge);
            if(!back && !next && !ack && !keys.Down(RidgeKey.Urgent)) return false;
            return DispatchIncident(back,next,ack);
        }

        private bool DispatchIncident(bool back,bool next,bool ack)
        {
            if(!LiveFront(out var log)) return true;
            if(back) ReturnToPost(log.Cut);
            else
            {
                if(IncidentPair(log,currentFront,out var shown,out var successor))
                {
                    if(next && successor.Key>0) InspectFront(successor,log.Cut,false);
                    else if(!next) InspectFront(ack ? shown : UrgentFront(log,shown),log.Cut,ack);
                }
            }
            return true;
        }

        private static Color DangerColor(in RidgeIncident item) =>
            item.Urgency==IncidentUrgency.Information ? Snow :
            item.Losses!=0 || item.Urgency==IncidentUrgency.Critical ? Coral : Amber;

        private const string AssignedRepair="Repair assigned";

        // Take the assignment and the price from the same private cut.
        // Never carry a claim over a seek or mutable test report.
        private static bool RepairPosted(DuelView v,int id,RidgeSeatOverview? facts) =>
            (facts!=null && ReferenceEquals(facts.View,v) && v.IsPublished ?
                facts : new RidgeSeatOverview(v)).HasService(id);

        private static (string Full,string Short) BraceWork(DuelView v,int id,FieldHud? hud,float width,
            RidgeSeatOverview? facts)
        {
            if(RepairPosted(v,id,facts)) return (AssignedRepair,"Assigned");
            // Stock is a fact, not an order verdict. Only the chosen worker
            // refunds its own escrow. Automatic service also respects reserve.
            int cost=v.Config.RepairCost;
            if(v.Stock>=cost) return ($"{cost} alloy to fix",$"{cost} alloy");
            string stock=StockAmount(v.Stock,v.AlloyFraction);
            string shortfall=$"{stock}/{cost} alloy";
            if(hud!=null && hud.LabelWidth("Brace out · "+shortfall,13,false)>width)
                shortfall="Low stock";
            return ($"{cost} alloy to fix, {stock} in stock",shortfall);
        }

        internal static (string Title,string Detail) IncidentText(in RidgeIncident item,Side own,
            DuelView? report=null,bool compact=false,FieldHud? hud=null,float width=0,RidgeSeatOverview? facts=null)
        {
            var impact=item.Impact;
            string name=$"{RidgeTitle(impact.Kind,own)} #{impact.Id}";
            if(impact.Brace!=GuardBrace.None)
            {
                // The incident records the struck side. The other support
                // may still be broken after this one recovers.
                var live=report==null || !RidgeCombatProfile.ValidBraces(impact.Kind,impact.Brace) ?
                    null : IncidentCondition(report,item);
                bool broken=live!=null && (live.Detail.DamagedBraces&impact.Brace)!=0;
                string part=impact.Brace+" brace";
                string state=live==null ? "Failed" : broken ? "Broken" : "Now intact";
                string history=item.Losses>0 ? $" · {item.Losses} lost" : "";
                if(item.Hits>1) history+=$" · {item.Hits} hits";
                if(item.Damage>0) history+=$" · {item.Damage} hull dmg";
                bool quote=broken && history.Length==0;
                (string Full,string Short) work=quote ? BraceWork(report!,impact.Id,hud,width,facts) : default;
                string heading=name+" · "+part;
                string line=state+(quote ? " · "+work.Full : history);
                if(!compact && (hud==null || hud.LabelWidth(heading,13,true)<=width &&
                    hud.LabelWidth(line,13,false)<=width)) return (heading,line);
                if(quote)
                {
                    heading=name+" · "+impact.Brace;
                    if(hud!=null && hud.LabelWidth(heading,13,true)>width) heading=$"#{impact.Id} · {impact.Brace}";
                    return (heading,"Brace out · "+work.Short);
                }
                string shortTitle=item.Damage>0 ? $"{name} · {item.Damage} dmg" : name+" hit";
                return (shortTitle,part+(live==null ? " failed" : broken ? " out" : " intact"));
            }
            string title=impact.Lost ? name+" lost" : name+" hit";
            string detail=item.Hits==1 && item.Losses==1 ? "Destroyed in combat" :
                item.Losses>0 ? $"{item.Losses} lost · {item.Hits} hits" :
                impact.Harmless ? item.Hits==1 ? "No hull damage" : $"{item.Hits} hits · no hull damage" :
                item.Hits==1 ? $"{item.Damage} damage taken" : $"{item.Hits} hits seen · {item.Damage} damage";
            return (title,detail);
        }

        // Damage is a front-wide history. Only the named survivor's
        // current seat report can supply condition, including later repairs.
        private static Contact? IncidentCondition(DuelView v,in RidgeIncident item)
        {
            var at=item.Impact;
            if(at.Lost || !at.Visible(v) || !v.InPlay(v.Seat)) return null;
            var live=RidgeSelection.Find(v,at.Id);
            return live!=null && live.Seat==at.Seat && live.Kind==at.Kind &&
                live.Health<=live.Maximum ? live : null;
        }

        private partial void DrawIncidentMarks(DuelView v,Rect box)
        {
            if(!CanCommand || ridge==null || clean || watch!=null) return;
            var log=ridge.Incidents(v);
            if(log.Cut!=incidentCut) return;
            for(int i=0;i<log.Count;i++)
            {
                if(!log.TryAt(i,out var item)) continue;
                var p=InsetPoint(v.Layout,box,item.Impact.X,item.Impact.Y);
                // A steady double outline also works without colour or motion.
                float phase=hudSettings.ReducedEffects || item.Acknowledged ? 0 :
                    Mathf.PingPong((v.Tick-item.Tick)*2f/Duel.Rate,1);
                var area=Center(p,(item.Acknowledged ? 12 : 16)+phase*6);
                area=Rect.MinMaxRect(Mathf.Max(box.x,area.x),Mathf.Max(box.y,area.y),
                    Mathf.Min(box.xMax,area.xMax),Mathf.Min(box.yMax,area.yMax));
                if(area.width<4 || area.height<4) continue;
                ui.Edge(area,Ink,3);
                ui.Edge(area,item.Acknowledged ? Steel : DangerColor(item),item.Acknowledged ? 1 : 2);
            }
        }

        private bool DrawIncidents(DuelView v,Rect area)
        {
            if(!CanCommand || ridge==null || clean || watch!=null) return false;
            var log=ridge.Incidents(v);
            ulong cut=log.Cut;
            if(cut==0 || cut!=incidentCut) return false;
            bool returning=incidentReturn.HasValue;
            if(!IncidentPair(log,currentFront,out var item,out var next))
            {
                if(!returning) return false;
                var button=new Rect(area.xMax-188,area.y,188,area.height);
                PanelFace(button,HudSurface.Navigation,Enamel);
                CommandKey(button,"Return to view",Shortcut(RidgeKey.ReturnView),()=>ReturnToPost(cut),
                    binding:new HudTarget(currentFront,revision:v.ConfigRevision,sighting:(long)cut));
                return true;
            }
            var impact=item.Impact;
            Color edge=DangerColor(item);
            Color fill=item.Losses>0 ? new Color32(63,31,34,255) : new Color32(54,42,25,255);
            if(item.Urgency==IncidentUrgency.Information) fill=Enamel;
            bool compact=CompactStrip(ui,showFieldKeys) && !CompactCommands;
            PanelFace(area,HudSurface.Warning,compact ? Enamel : fill,true);
            if(compact)
                CommandStamp(new Rect(area.x+4,area.y+4,34,area.height-8),Insignia(impact.Kind),edge);
            else
            {
                ui.Fill(new Rect(area.x,area.y,4,area.height),edge);
                SignAt(Insignia(impact.Kind),new Vector2(area.x+24,area.center.y),27,edge);
            }
            var priority=UrgentFront(log,item);
            float right=area.xMax;
            void Key(string label,float width,RidgeKey key,System.Action action)
            {
                right-=width;
                var slot=new Rect(right,area.y,width,area.height);
                Divider(slot);
                var recipient=key==RidgeKey.NextIncident ? next : key==RidgeKey.Urgent ? priority : item;
                var face=compact && key==RidgeKey.Urgent && !priority.Acknowledged &&
                    priority.Urgency!=IncidentUrgency.Information ? KeySurface.Locate : KeySurface.Single;
                CommandKey(slot,label,Shortcut(key),action,surface:face,
                    binding:new HudTarget(recipient.Key,(int)key,recipient.AlertSerial,state:recipient.Impact.Id,
                        revision:v.ConfigRevision,sighting:(long)cut));
            }
            if(returning) Key("Return",88,RidgeKey.ReturnView,()=>ReturnToPost(cut));
            if(!item.Acknowledged) Key("Acknowledge",124,RidgeKey.Acknowledge,()=>InspectFront(item,cut,true));
            if(next.Key>0)
                Key($"Next · {log.Count}",89,RidgeKey.NextIncident,()=>InspectFront(next,cut,false));
            bool elsewhere=priority.Key!=item.Key;
            Key(elsewhere ? "Top alert" : "Look",elsewhere ? 93 : 66,RidgeKey.Urgent,
                ()=>InspectFront(priority,cut,false));
            float width=right-area.x-50;
            var (text,detail)=IncidentText(item,v.Own,v,hud:ui,width:width,facts:Overview(v));
            if(IncidentCondition(v,item) is Contact live)
            {
                string health=$"{live.Health} / {live.Maximum} HP";
                float meter=Mathf.Ceil(ui.LabelWidth(health,16,true));
                float copy=Mathf.Ceil(Mathf.Max(ui.LabelWidth(text,16,true),ui.LabelWidth(detail,15,false)));
                // Keep the action cells stable. When text expands, the
                // incident and the receipt take precedence over the meter.
                if(width>=copy+meter+24)
                {
                    var rect=new Rect(right-meter-12,area.y+3,meter,22);
                    ui.Fit(rect,health,16,White,true,TextAnchor.MiddleRight);
                    DamageMeter(new Rect(rect.x,area.yMax-13,meter,7),live);
                    width-=meter+24;
                }
            }
            ui.Fit(new Rect(area.x+44,area.y,width,22),text,18,edge,true);
            ui.Fit(new Rect(area.x+44,area.y+21,width,21),detail,16,Snow);
            return true;
        }

        private void DrawFirstOrders(DuelView v,Rect area)
        {
            var cue=FirstOrder(v);
            if (cue.Focus==FirstFocus.Complete) { firstOrdersDismissed=true; return; }
            if (cue.Focus==FirstFocus.None || dragging) return;
            PanelFace(area,HudSurface.Help,Enamel,true);
            // Text can cross a sunlit roof even when most of the hint
            // is over dark foliage. Keep a local backing under both lines.
            ProtectLabel(new Rect(area.x,area.y,area.width-206,area.height),HudSurface.Help);
            ui.Fill(new Rect(area.x,area.y,3,area.height),Mint);
            ui.Fit(new Rect(area.x+11,area.y,area.width-222,22),cue.Title,17,Mint,true);
            ui.Fit(new Rect(area.x+11,area.y+21,area.width-222,21),cue.Detail,16,Snow,minimum:12);
            var link=new Rect(area.xMax-206,area.y,120,area.height);
            var dismiss=new Rect(link.xMax,area.y,86,area.height);
            ui.Fill(link,new Color32(45,95,101,114));
            Divider(link);
            Divider(dismiss);
            CommandKey(link,cue.Link,"",()=>
            {
                var now=view;
                if (now==null || now.Seat!=v.Seat || now.Layout.Fingerprint!=v.Layout.Fingerprint ||
                    now.ConfigRevision!=v.ConfigRevision) return;
                var current=FirstOrder(now);
                if (current.Focus!=cue.Focus || current.Id!=cue.Id) return;
                FocusFirstOrder(now,current.Focus,current.Id);
            },binding:new HudTarget(cue.Id,(int)cue.Focus,revision:v.ConfigRevision),
                glyph:cue.Focus==FirstFocus.Alloy ? Sign.Focus : null);
            CommandKey(dismiss,"Dismiss","",()=>firstOrdersDismissed=true);
        }

        // Focus is an explicit click. The real orders still go through V or
        // the normal world resolver, including its placement and fee checks.
        private void FocusFirstOrder(DuelView v,FirstFocus focus,int id)
        {
            if (focus==FirstFocus.Works)
            {
                var site=v.HomeWorks.Point(v.Layout,v.Seat);
                ridge!.CameraPath.SurveyFocus(site.X,site.Y,true);
                ToggleCampus();
            }
            else if (focus==FirstFocus.Alloy)
            {
                // Finding a deposit is camera navigation. Only the explicit
                // Idle and crew controls can expand the player's selection.
                if(RidgeSelection.KnownPosition(v,id,out var node))
                    ridge!.CameraPath.SurveyFocus(node.X,node.Y);
            }
            else if (focus==FirstFocus.Resume || focus==FirstFocus.Build)
            {
                Contact? foundation=focus==FirstFocus.Resume ? RidgeSelection.Find(v,id) : null;
                if (focus==FirstFocus.Resume && (foundation==null || foundation.Seat!=v.Seat ||
                    foundation.Kind!=Hull.Depot || foundation.BuildTicks==0 || HasBuilder(v,foundation))) return;
                // Prefer idle crews. The action only selects and previews.
                // Changing a worker's task always requires the world click.
                int worker=Overview(v).PreferredWorker;
                if(worker>0) RidgeSelection.Toggle(selected,worker,false);
                if (foundation!=null)
                {
                    ridge!.CameraPath.SurveyFocus(foundation.X,foundation.Y);
                    if (worker==0) Notice("Select an empty worker and right-click the depot.");
                }
                else if (worker>0 && CanBuildSelection(v,Hull.Depot)) StartBuild(Hull.Depot);
                else Notice("Choose an empty worker to place a depot.");
            }
            else
            {
                if (RidgeSelection.Find(v,id)?.Seat!=v.Seat) return;
                if (focus==FirstFocus.Select) RidgeSelection.Toggle(selected,id,false);
                ridge!.Focus(id);
            }
            painted=Sheet.None;
        }
    }
}
