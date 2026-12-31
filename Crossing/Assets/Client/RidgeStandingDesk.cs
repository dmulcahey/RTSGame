#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        // One seat owns its orders. The panel only displays acknowledged values
        // from the same snapshots that drive selection and normal commands.
        private bool ordersOpen;
        private string? escortRequest;
        private int requestedAlly;
        private readonly List<int> requestedGuards=new List<int>();
        private static readonly Hull[] StandingProducts={ Hull.Worker,Hull.Scout,Hull.Patrol,Hull.Heavy };

        private void ToggleOrders()
        {
            campusOpen=tacticsOpen=false;
            if(!CanCommand) return;
            crossingsOpen=rosterOpen=utilitiesOpen=false;
            ordersOpen=!ordersOpen;
            clean=false;
            painted=Sheet.None;
            dragging=false;
        }

        private static bool WaitingForOrders(Contact u) => RidgeSeatOverview.WaitingForOrders(u);

        private static bool EscortTarget(DuelView v,Contact? c) => c!=null && c.Seat==v.Seat &&
            c.Health>0 && c.Kind!=Hull.Patrol && RidgeStats.Mobile(c.Kind) && !RidgeStats.Marine(c.Kind);

        private static bool ValidEscort(DuelView v,Contact guard,Directive d) =>
            guard.Seat==v.Seat && guard.Kind==Hull.Patrol && guard.Health>0 && guard.Id==d.Unit &&
            RidgeStanding.Valid(Maneuver.Escort,d.Unit,d.X,d.Y) && EscortTarget(v,RidgeSelection.Find(v,d.X));

        // The button captures the guard IDs and a single named friendly.
        // A stale selection can never send another unit or pick a substitute.
        private void AssignEscort(List<int> guards,int target)
        {
            var v=view;
            if(!ordersOpen || !CanCommand || v==null || !selected.Contains(target)) return;
            int chosen=0;
            foreach(var c in v.Units)
            {
                if(c.Seat!=v.Seat || !selected.Contains(c.Id)) continue;
                if(c.Id!=target && EscortTarget(v,c)) return;
                if(c.Kind==Hull.Patrol) chosen++;
            }
            if(chosen!=guards.Count) return;
            foreach(int id in guards)
            {
                var guard=RidgeSelection.Find(v,id);
                if(guard==null || !selected.Contains(id) ||
                    !ValidEscort(v,guard,new Directive(Maneuver.Escort,id,target)))
                { Notice("Escort selection changed. Check the guards and target."); return; }
            }
            foreach(int id in guards)
                if(!SendFieldMember(new Directive(Maneuver.Escort,id,target))) return;
            Acknowledge($"Escort #{target} requested");
            if(planning) return;
            escortRequest=message;
            requestedAlly=target;
            requestedGuards.Clear();
            requestedGuards.AddRange(guards);
        }

        // Resolve only the order that owns this notice. Selection may already
        // have changed and a later error or planned order must keep its place.
        private void ObserveEscort(DuelView v)
        {
            if(escortRequest==null) return;
            if(!ReferenceEquals(message,escortRequest) || Time.unscaledTime>=until)
            { escortRequest=null; return; }
            Contact? held=null;
            foreach(int id in requestedGuards)
            {
                var guard=RidgeSelection.Find(v,id);
                if(guard==null || guard.Seat!=v.Seat || guard.Kind!=Hull.Patrol ||
                   guard.Health<=0 || guard.EscortId!=requestedAlly) return;
                if(guard.Standby!=Standby.Ready || guard.RouteHeld) held=guard;
            }
            escortRequest=null;
            int count=requestedGuards.Count;
            message=held!=null ? RidgeStanding.Support(v,held).Status :
                $"Escort #{requestedAlly}   ·   {count} {(count==1 ? "guard" : "guards")} assigned";
        }

        private static string GuardCount(int count) => count==1 ? "1 guard" : $"{count} guards";

        private static string SelectionTitle(DuelView v,RidgeTotals t)
        {
            if(t.Group.Allied>0) return $"{t.Group.Count} selected";
            if(t.Count==0) return "No selection";
            if(t.Count==1 && t.First!=null) return OperationName(v,t.First.Kind)+"  #"+t.First.Id;
            if(t.Convoy)
            {
                var ally=t.Ally!;
                string role=ally.Kind==Hull.Worker && (ally.Cargo>0 || ally.Scrap>0 || ally.AmmoPack>0) ?
                    "loaded worker" : RidgeOrders.Name(ally.Kind);
                return GuardCount(t.Guards)+" · 1 "+role;
            }
            return t.Builders==t.Count ? $"{t.Count} workers" : t.Recon==t.Count ? $"{t.Count} scouts" :
                t.Guards==t.Count ? GuardCount(t.Guards) : $"{t.Count} selected";
        }

        private static string GuardFire(RidgeTotals t) => t.MixedFire ? "Mixed fire policies" :
            t.Guard!.Fire switch
            {
                FirePolicy.Hold => "Hold fire",
                FirePolicy.ArmedOnly => "Armed only",
                _ => "Fire at will"
            };

        private static string EscortSpacing(DuelView v) => $"{v.Config.EscortGap*.001f:0.##} m spacing";

        private static string ConvoyStatus(DuelView v,RidgeTotals t)
        {
            if(t.HeldGuard!=null) return RidgeStanding.Support(v,t.HeldGuard).Status;
            if(t.Linked==0) return "Not escorting #"+t.Ally!.Id;
            return t.Linked==t.Guards ? $"Escorting #{t.Ally!.Id}" :
                $"{t.Linked} of {t.Guards} guarding #{t.Ally!.Id}";
        }

        private static string ConvoyLine(DuelView v,RidgeTotals t)
        {
            string state=t.HeldGuard!=null ? "Escort held" : t.Linked==0 ? "No escort" : t.Linked==t.Guards ? "Escorting" :
                $"{t.Linked}/{t.Guards} escorting";
            return state+"  ·  "+(t.Builders>0 || t.Collector ? GroupLoad(t) : RidgeTitle(t.Ally!.Kind,v.Own))+"  ·  "+GuardFire(t);
        }

        private void DrawConvoy(DuelView v,RidgeTotals t,Rect band,string status)
        {
            var guard=t.Guard!;
            var ally=t.Ally!;
            var tint=t.HeldGuard!=null ? Amber : t.Linked>0 ? Mint : White;
            var crew=new Rect(band.x+12,band.y,300,band.height);
            string id=t.Guards==1 ? $"Guard #{guard.Id}" : GuardCount(t.Guards);
            ui.Fit(new Rect(crew.x,crew.y+1,crew.width,26),status,16,tint,true);
            ui.Fit(new Rect(crew.x,crew.y+26,crew.width,22),
                $"{id}    ·    {RidgeTitle(ally.Kind,v.Own)} #{ally.Id}",14,Quiet);
            var gap=new Rect(band.x+322,band.y,166,band.height);
            Divider(gap);
            float dx=guard.X-ally.X,dy=guard.Y-ally.Y;
            string distance=t.Guards==1 ? $"{Mathf.Sqrt(dx*dx+dy*dy)*.001f:0.#} m apart" : GuardCount(t.Linked)+" assigned";
            ui.Fit(new Rect(gap.x,gap.y+1,gap.width,26),distance,16,White,true,TextAnchor.MiddleCenter);
            ui.Fit(new Rect(gap.x,gap.y+26,gap.width,22),EscortSpacing(v),14,Quiet,align:TextAnchor.MiddleCenter);
            var policy=new Rect(gap.xMax,band.y,band.xMax-gap.xMax,band.height);
            Divider(policy);
            ui.Fit(new Rect(policy.x,policy.y+1,policy.width,26),GuardFire(t),16,White,true,TextAnchor.MiddleCenter);
            ui.Fit(new Rect(policy.x,policy.y+26,policy.width,22),"Fire policy   ·   O",14,Quiet,align:TextAnchor.MiddleCenter);
        }

        private void EscortControl(DuelView v,RidgeTotals t,string recovery)
        {
            var guards=new List<int>();
            Contact? target=null;
            int targets=0,assigned=0,held=0,shared=0;
            foreach(int i in selectedRows)
            {
                var u=v.Units[i];
                if(u.Health<=0) continue;
                if(EscortTarget(v,u)) { targets++; target=u; continue; }
                if(u.Kind!=Hull.Patrol) continue;
                guards.Add(u.Id);
                if(u.EscortId==0) continue;
                assigned++;
                if(u.RouteHeld || u.Standby!=Standby.Ready) held++;
                shared=shared==0 || shared==u.EscortId ? u.EscortId : -1;
            }
            int id=targets==1 ? target!.Id : 0;
            bool ready=id>0 && guards.Count>0;
            bool same=ready && assigned==guards.Count && shared==id;
            string label=same ? $"Escorting #{id}" : ready ? $"Escort {RidgeTitle(target!.Kind,v.Own)} #{id}" :
                shared>0 ? $"Escorting #{shared}" : "Escort";
            string hint=recovery.Length>0 && selected.Count==1 ? recovery :
                held>0 ? $"{GuardCount(held)} held. Select one\nfor recovery steps." :
                targets>1 ? "Choose one mobile target." :
                !ready && assigned==0 ? "Shift-select guards plus one\nother mobile ground unit." :
                assigned>0 ? $"{GuardCount(assigned)} assigned\n{EscortSpacing(v)} · Stop to end" :
                $"{GuardCount(guards.Count)} · {EscortSpacing(v)}\n{GuardFire(t)}";
            ui.Button(new Rect(32,530,224,34),label,()=>AssignEscort(guards,id),
                enabled:CanCommand && ready && (!same || planning),active:same,size:15,
                binding:new HudTarget(id,sighting:OrderGroup(guards)));
            int split=hint.IndexOf('\n');
            var colour=held>0 || recovery.Length>0 ? Amber : Quiet;
            if(split<0) ui.Fit(new Rect(265,530,236,34),hint,14,colour);
            else
            {
                ui.Fit(new Rect(265,529,236,18),hint.Substring(0,split),14,colour);
                ui.Fit(new Rect(265,547,236,18),hint.Substring(split+1),14,colour);
            }
        }

        private void SetReserve(int alloy,int rare)
        {
            if(!ordersOpen || !CanCommand || !RidgeStanding.Valid(Maneuver.Reserve,0,alloy,rare)) return;
            if(Send(new Directive(Maneuver.Reserve,0,alloy,rare))) Acknowledge("Reserve change requested.");
        }

        private void SetStrength(int id,Hull kind,int desired)
        {
            if(!ordersOpen || !CanCommand || !selected.Contains(id)) return;
            var v=view!;
            var u=RidgeSelection.Find(v,id);
            if(u==null || u.Seat!=v.Seat || u.BuildTicks>0 || !RidgeStanding.Producer(u.Kind) ||
               desired<0 || desired>v.Config.Capacity ||
               desired!=0 && !RidgeAdvance.CanTrain(v,u.Kind,kind)) return;
            if(Send(new Directive(Maneuver.Maintain,id,(int)kind,desired)))
                Acknowledge(desired==0 ? "Cancel requested. Paid work continues." : "Replacement target requested.");
        }

        private void SetPolicy(Maneuver op,int value,bool woodland=false)
        {
            if(!CanCommand || (woodland ? !WoodlandOpen || op!=Maneuver.Stance : !ordersOpen)) return;
            int sent=0;
            var v=view!;
            foreach(var u in v.Units)
            {
                if(u.Seat!=v.Seat || !selected.Contains(u.Id) || u.BuildTicks!=0 || u.Health<=0) continue;
                if(op==Maneuver.Stance ? !RidgeStanding.Armed(u.Kind) :
                    !RidgeStanding.CanSetDuty(v,u,(Duty)value)) continue;
                if(!SendMember(new Directive(op,u.Id,value))) break;
                sent++;
            }
            if(sent>0) Acknowledge($"Standing order requested   ·   {sent} eligible");
            else Notice("Select an eligible unit. Check cargo and ammunition.");
        }

        internal static readonly Rect OrdersCard=new(16,119,500,451);

        private void StandingPanel(DuelView v,RidgeTotals t)
        {
            var facts=Overview(v);
            Contact? warning=facts.Warning, local=null;
            int waits=facts.Waits,armed=0,free=0,defending=0,holding=0;
            int workers=0,ore=0,rare=0,service=0,available=0,scouts=0,retreat=0,active=0;
            int alloyHands=0,rareHands=0;
            if(ordersOpen) foreach(int i in selectedRows)
            {
                var u=v.Units[i];
                if(u.Seat!=v.Seat || u.BuildTicks!=0 || u.Health<=0) continue;
                if(WaitingForOrders(u)) local??=u;
                if(u.Duty!=Duty.Off) active++;
                if(u.Kind==Hull.Worker)
                {
                    workers++;
                    if(RidgeStanding.CanSetDuty(v,u,Duty.Alloy)) alloyHands++;
                    if(RidgeStanding.CanSetDuty(v,u,Duty.Rare)) rareHands++;
                    if(RidgeStanding.CanSetDuty(v,u,Duty.Service)) available++;
                    if(u.Duty==Duty.Alloy) ore++;
                    if(u.Duty==Duty.Rare) rare++;
                    if(u.Duty==Duty.Service) service++;
                }
                if(u.Kind==Hull.Scout) { scouts++; if(u.Duty==Duty.ReturnOnContact) retreat++; }
                if(!RidgeStanding.Armed(u.Kind)) continue;
                armed++;
                if(u.Fire==FirePolicy.Free) free++;
                else if(u.Fire==FirePolicy.ArmedOnly) defending++;
                else holding++;
            }

            CommandTab(CommandTool.Orders,Shortcut(RidgeKey.Orders),"Orders",ToggleOrders,ordersOpen);
            var report=warning==null ? (Status:"",Hint:"") : RidgeStanding.Support(v,warning);
            // Give a warning, waiting crew or opening prompt sole ownership
            // of these pixels. Orders still lists waiting crews during a fight.
            bool incident=!dragging && DrawIncidents(v,FirstOrderArea);
            if(!incident && warning==null && !operationsOpen) DrawFirstOrders(v,FirstOrderArea);
            if(!incident && warning!=null)
            {
                int id=warning.Id;
                PanelFace(FirstOrderArea,HudSurface.Warning,Enamel);
                ui.Cell(FirstOrderArea,()=>SelectContact(id),warning:true,binding:new HudTarget(id));
                string actor=$"{waits} waiting   ·   #{id}";
                string key=report.Hint.Length>0 && !ordersOpen && showFieldKeys ? "   ·   "+Shortcut(RidgeKey.Orders) : "";
                string notice=actor+"  "+report.Status+key;
                if(ui.LabelWidth(notice,13,true)<=FirstOrderArea.width)
                    ui.Fit(FirstOrderArea,notice,15,Amber,true,TextAnchor.MiddleCenter);
                else
                {
                    var line=FirstOrderArea;
                    line.height=19;
                    ui.Fit(line,actor+key,14,Amber,true,TextAnchor.MiddleCenter);
                    line.y=FirstOrderArea.yMax-line.height;
                    ui.Fit(line,report.Status,14,Amber,align:TextAnchor.MiddleCenter);
                }
            }
            if(!ordersOpen) return;
            DrawIntentChoices(v,t);
            ui.Card(OrdersCard);
            void Note(int y,string text,Color colour,int size=16,bool strong=false,string compact="") =>
                CommandLine(new Rect(32,y,468,25),text,size,colour,strong,compact);
            void Choice(int n,int y,int cols,string title,Action action,bool enabled,bool current,HudTarget binding)
            {
                float w=474f/cols;
                ui.Button(new Rect(32+n*w,y,w-6,37),title,action,enabled:enabled,active:current,size:15,binding:binding);
            }
            var first=t.First;
            ui.Fit(new Rect(32,130,468,27),SelectionTitle(v,t),20,White,true);
            Contact? works=t.Count==1 && first!=null && first.BuildTicks==0 && RidgeStanding.Producer(first.Kind) ? first : null;
            var watch=local ?? (works!=null && works.Maintain>0 ? works : active>0 ? first : null);
            if(watch!=null && watch!=warning) report=RidgeStanding.Support(v,watch);
            ui.Fit(new Rect(32,159,468,25),watch!=null ? "#"+watch.Id+"   ·   "+report.Status :
                t.Convoy ? ConvoyStatus(v,t) : "Orders stay with your units until changed or stopped.",16,local!=null?Amber:Quiet);
            if(works!=null)
            {
                int id=works.Id, goal=works.Maintain;
                Note(190,"REPLACE LOSSES    /    ONE ROLE PER PRODUCER",Mint,14,true);
                for(int i=0;i<StandingProducts.Length;i++)
                {
                    Hull kind=StandingProducts[i];
                    bool on=goal>0 && works.Product==kind;
                    int live=t.Roster.Strength(kind);
                    // Choosing a role sets a floor at current strength. Raising
                    // that floor or replacing a loss is what buys a new unit.
                    int next=on ? goal : Math.Clamp(live,1,v.Config.Capacity);
                    Choice(i,217,4,RidgeTitle(kind,v.Own)+"  "+live,()=>SetStrength(id,kind,next),
                        RidgeAdvance.CanTrain(v,works.Kind,kind),on,new HudTarget(id,(int)kind,next));
                }
                Note(263,goal>0 ? "Keep "+goal+"  ·  "+RidgeTitle(works.Product,v.Own) : "Maintenance off",White,17,true);
                ui.Button(new Rect(244,257,52,38),"−",()=>SetStrength(id,works.Product,goal-1),enabled:goal>1,
                    binding:new HudTarget(id,(int)works.Product,goal-1));
                ui.Button(new Rect(302,257,52,38),"+",()=>SetStrength(id,works.Product,goal+1),enabled:goal>0 && goal<v.Config.Capacity,
                    binding:new HudTarget(id,(int)works.Product,goal+1));
                ui.Button(new Rect(360,257,140,38),"Stop replacing",()=>SetStrength(id,works.Product,0),enabled:goal>0,size:15,
                    binding:new HudTarget(id,(int)works.Product));
                Note(298,"Counts all live and paid units. A missing role starts at one.",Quiet,15);
                string rally=RidgeSelection.KnownPosition(v,works.RallyNode,out var seam) ?
                    "Worker rally   ·   "+(RidgeLayout.IsRare(seam.Type)?"Rare":"Alloy") :
                    works.RallyNode<0 && works.HasRally ? "Ground rally set" :
                    "Rally   ·   Right-click ground or a friendly seam";
                Note(322,rally,Mint,15);
            }
            else
            {
                Note(190,"WORKERS    /    KNOWN SAFE ROUTES",Mint,14,true);
                void Job(int col,string title,Duty job,int count,bool can) => Choice(col,217,4,title+(count>0?"  "+count:""),
                    ()=>SetPolicy(Maneuver.Duty,(int)job),can,count>0,new HudTarget(first?.Id??0,(int)job));
                Job(0,"Alloy",Duty.Alloy,ore,alloyHands>0);
                Job(1,"Rare",Duty.Rare,rare,rareHands>0);
                Job(2,"Repair here",Duty.Service,service,available>0);
                Job(3,"Manual",Duty.Off,0,active>0);
                if(alloyHands<workers || rareHands<workers)
                    Note(255,available<workers ? "Deliver ammo to gather. Unload ore to repair." :
                        "Deliver ammunition before gathering.",Quiet,15);
                else if(available<workers) Note(255,"Loaded workers must unload before repair duty.",Quiet,15);
                else Note(255,"Repair near this post. Gatherers stay on the same resource.",Quiet,15,
                    compact:"Repair nearby. Gatherers keep the same resource.");
                ui.Button(new Rect(32,287,228,38),"Scout   /   withdraw  "+(retreat>0?retreat.ToString():""),
                    ()=>SetPolicy(Maneuver.Duty,(int)Duty.ReturnOnContact),enabled:scouts>0,active:retreat>0,size:15);
                CommandLine(new Rect(271,281,229,51),"Return to launch point when\ninside a visible threat’s range.",
                    15,Quiet,compact:"Return to start if within\na visible threat’s range.");
            }
            Note(351,"LOCAL FIRE    /    EXPLICIT TARGETS TAKE PRIORITY",Mint,14,true,
                "LOCAL FIRE / EXPLICIT TARGETS TAKE PRIORITY");
            void Fire(int i,string title,FirePolicy policy,int n) => Choice(i,377,3,title+(n>0?"  "+n:""),
                ()=>SetPolicy(Maneuver.Stance,(int)policy),armed>0,n>0,new HudTarget(first?.Id??0,(int)policy));
            Fire(0,"At will",FirePolicy.Free,free);
            Fire(1,"Armed only",FirePolicy.ArmedOnly,defending);
            Fire(2,"Hold fire",FirePolicy.Hold,holding);
            Note(428,"RESERVE    /    AUTOMATIC SPENDING ONLY",Mint,14,true);
            void Reserve(int i,string label,int current)
            {
                int x=32+237*i;
                int step=RidgeStanding.ReserveStep;
                void Edit(int value) => SetReserve(i==0?value:v.KeepAlloy,i==0?v.KeepRare:value);
                ui.Text(new Rect(x,460,121,36),label+"   "+current,17,White,true);
                var stocks=new HudTarget(i,v.KeepAlloy,v.KeepRare);
                ui.Button(new Rect(x+123,460,49,36),"−",()=>Edit(Math.Max(0,current-step)),enabled:current>0,binding:stocks);
                ui.Button(new Rect(x+178,460,49,36),"+",()=>Edit(Math.Min(RidgeStanding.ReserveMax,current+step)),
                    enabled:current<RidgeStanding.ReserveMax,binding:stocks);
            }
            Reserve(0,"Alloy",v.KeepAlloy);
            Reserve(1,"Rare",v.KeepRare);
            Note(504,"Manual orders can spend reserves. Paid queues continue.",Quiet,15);
            if(works==null) EscortControl(v,t,local!=null ? report.Hint : "");
            else Note(531,"Stop clears the rally and restores automatic fire.",Quiet,15);
        }
    }
}
