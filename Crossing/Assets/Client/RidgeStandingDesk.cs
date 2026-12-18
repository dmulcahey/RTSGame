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

        private static bool WaitingForOrders(Contact u) =>
            (u.State==Work.Blocked && u.Queued>0 && u.Maintain>0) ||
            u.Standby!=Standby.Ready &&
            u.Standby!=Standby.Enough && u.Standby!=Standby.Paid && u.Standby!=Standby.Returning &&
            (u.Duty!=Duty.Off || u.Maintain>0 || u.EscortId>0 ||
                u.Kind==Hull.Patrol && (u.RouteHeld || u.Standby==Standby.NoWork));

        private static bool EscortTarget(DuelView v,Contact? c) => c!=null && c.Seat==v.Seat &&
            c.Health>0 && c.Kind!=Hull.Patrol && RidgeStats.Mobile(c.Kind);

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
                if(!Send(new Directive(Maneuver.Escort,id,target))) return;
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

        private void EscortControl(DuelView v,string recovery)
        {
            var guards=new List<int>();
            Contact? target=null;
            int targets=0,assigned=0,held=0,shared=0;
            foreach(var u in v.Units)
            {
                if(u.Seat!=v.Seat || u.Health<=0 || !selected.Contains(u.Id)) continue;
                if(EscortTarget(v,u)) { targets++; target=u; continue; }
                if(u.Kind!=Hull.Patrol) continue;
                guards.Add(u.Id);
                if(u.EscortId==0) continue;
                assigned++;
                if(u.Standby!=Standby.Ready) held++;
                shared=shared==0 || shared==u.EscortId ? u.EscortId : -1;
            }
            int id=targets==1 ? target!.Id : 0;
            bool ready=id>0 && guards.Count>0;
            bool same=ready && assigned==guards.Count && shared==id;
            string label=ready ? $"Escort {RidgeTitle(target!.Kind,v.Own)} #{id}" :
                shared>0 ? $"Escorting #{shared}" : "Escort";
            string hint=recovery.Length>0 && selected.Count==1 ? recovery :
                held>0 ? $"{held} held. Select one guard\nfor recovery steps." :
                targets>1 ? "Choose one mobile target." :
                !ready && assigned==0 ? "Shift-select guards plus one\nworker, lead, scout or heavy." :
                assigned>0 ? $"{assigned} assigned. Stop guards to end." :
                $"{guards.Count} selected   ·   {v.Config.EscortGap*.001f:0.##} m spacing\nFire policy stays in effect.";
            ui.Button(new Rect(32,530,224,34),label,()=>AssignEscort(guards,id),
                enabled:CanCommand && ready && (!same || planning),active:same,size:15);
            ui.Text(new Rect(265,530,236,34),hint,14,held>0 || recovery.Length>0 ? Amber : Quiet);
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

        private void SetPolicy(Maneuver op,int value)
        {
            if(!ordersOpen || !CanCommand) return;
            int sent=0;
            var v=view!;
            foreach(var u in v.Units)
            {
                if(u.Seat!=v.Seat || !selected.Contains(u.Id) || u.BuildTicks!=0) continue;
                if(op==Maneuver.Stance ? !RidgeStanding.Armed(u.Kind) :
                    (u.Kind!=Hull.Worker && u.Kind!=Hull.Scout) || !RidgeStanding.ValidDuty(u.Kind,(Duty)value) ||
                    value==(int)Duty.Service && u.Cargo>0) continue;
                if(!Send(new Directive(op,u.Id,value))) break;
                sent++;
            }
            if(sent>0) Acknowledge($"Standing order requested   ·   {sent} eligible");
            else Notice("Select an eligible unit. Repair crews must unload first.");
        }

        private void StandingPanel(DuelView v,RidgeTotals t)
        {
            Contact? warning=null, local=null;
            int waits=0,armed=0,free=0,defending=0,holding=0;
            int workers=0,ore=0,rare=0,service=0,available=0,scouts=0,retreat=0,active=0;
            foreach(var u in v.Units)
            {
                if(u.Seat!=v.Seat || u.BuildTicks>0) continue;
                bool chosen=selected.Contains(u.Id);
                if(WaitingForOrders(u))
                {
                    warning??=u;
                    if(chosen) local??=u;
                    waits++;
                }
                if(!chosen) continue;
                if(u.Duty!=Duty.Off) active++;
                if(u.Kind==Hull.Worker)
                {
                    workers++;
                    if(u.Cargo==0) available++;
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

            CommandTab(CommandTool.Orders,"O","Orders",ToggleOrders,ordersOpen);
            var report=warning==null ? (Status:"",Hint:"") : RidgeStanding.Support(v,warning);
            if(warning!=null)
            {
                int id=warning.Id;
                ui.Fill(FirstOrderArea,Slate);
                ui.Cell(FirstOrderArea,()=>SelectContact(id),warning:true);
                ui.Fit(FirstOrderArea,$"{waits} waiting   ·   #{id}  "+report.Status+(report.Hint.Length>0 && !ordersOpen ? "   ·   O" : ""),
                    15,Amber,true,TextAnchor.MiddleCenter);
            }
            if(!ordersOpen) return;
            ui.Card(new Rect(16,119,500,451));
            void Note(int y,string text,Color colour,int size=16,bool strong=false) =>
                ui.Text(new Rect(32,y,468,25),text,size,colour,strong);
            void Choice(int n,int y,int cols,string title,Action action,bool enabled,bool current)
            {
                float w=474f/cols;
                ui.Button(new Rect(32+n*w,y,w-6,37),title,action,enabled:enabled,active:current,size:15);
            }
            var first=t.First;
            string name=t.Count==1 && first!=null ? RidgeTitle(first.Kind,v.Own)+"  #"+first.Id :
                t.Count>1 ? t.Count+" selected" : "No selection";
            Note(131,name,White,20,true);
            Contact? works=t.Count==1 && first!=null && first.BuildTicks==0 && RidgeStanding.Producer(first.Kind) ? first : null;
            var watch=local ?? (works!=null && works.Maintain>0 ? works : active>0 ? first : null);
            if(watch!=null && watch!=warning) report=RidgeStanding.Support(v,watch);
            ui.Fit(new Rect(32,159,468,25),watch!=null ? "#"+watch.Id+"   ·   "+report.Status :
                "Orders stay with your units until changed or stopped.",16,local!=null?Amber:Quiet);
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
                        RidgeAdvance.CanTrain(v,works.Kind,kind),on);
                }
                Note(263,goal>0 ? "Keep "+goal+"  ·  "+RidgeTitle(works.Product,v.Own) : "Maintenance off",White,17,true);
                ui.Button(new Rect(244,257,52,38),"−",()=>SetStrength(id,works.Product,goal-1),enabled:goal>1);
                ui.Button(new Rect(302,257,52,38),"+",()=>SetStrength(id,works.Product,goal+1),enabled:goal>0 && goal<v.Config.Capacity);
                ui.Button(new Rect(360,257,140,38),"Stop replacing",()=>SetStrength(id,works.Product,0),enabled:goal>0,size:15);
                Note(298,"Counts all live and paid units. A missing role starts at one.",Quiet,15);
                string rally=works.RallyNode>=0 ? "Worker rally   ·   "+(RidgeLayout.IsRare(v.Layout.Site(works.RallyNode).Type)?"Rare":"Alloy") :
                    works.HasRally ? "Ground rally set" : "Rally   ·   Right-click ground or a friendly seam";
                Note(322,rally,Mint,15);
            }
            else
            {
                Note(190,"WORKERS    /    KNOWN SAFE ROUTES",Mint,14,true);
                void Job(int col,string title,Duty job,int count,bool can) => Choice(col,217,4,title+(count>0?"  "+count:""),
                    ()=>SetPolicy(Maneuver.Duty,(int)job),can,count>0);
                Job(0,"Alloy",Duty.Alloy,ore,workers>0);
                Job(1,"Rare",Duty.Rare,rare,workers>0);
                Job(2,"Repair here",Duty.Service,service,available>0);
                Job(3,"Manual",Duty.Off,0,active>0);
                Note(255,workers>0 && available<workers ? "Loaded workers must unload before repair duty." :
                    "Repair near this post. Gatherers stay on the same resource.",Quiet,15);
                ui.Button(new Rect(32,287,228,38),"Scout   /   withdraw  "+(retreat>0?retreat.ToString():""),
                    ()=>SetPolicy(Maneuver.Duty,(int)Duty.ReturnOnContact),enabled:scouts>0,active:retreat>0,size:15);
                NoteRight("Return to launch point when\ninside a visible threat’s range.");
                void NoteRight(string text) => ui.Text(new Rect(271,281,229,51),text,15,Quiet);
            }
            Note(351,"LOCAL FIRE    /    EXPLICIT TARGETS TAKE PRIORITY",Mint,14,true);
            void Fire(int i,string title,FirePolicy policy,int n) => Choice(i,377,3,title+(n>0?"  "+n:""),
                ()=>SetPolicy(Maneuver.Stance,(int)policy),armed>0,n>0);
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
                ui.Button(new Rect(x+123,460,49,36),"−",()=>Edit(Math.Max(0,current-step)),enabled:current>0);
                ui.Button(new Rect(x+178,460,49,36),"+",()=>Edit(Math.Min(RidgeStanding.ReserveMax,current+step)),enabled:current<RidgeStanding.ReserveMax);
            }
            Reserve(0,"Alloy",v.KeepAlloy);
            Reserve(1,"Rare",v.KeepRare);
            Note(504,"Manual orders can spend reserves. Paid queues continue.",Quiet,15);
            if(works==null) EscortControl(v,local!=null ? report.Hint : "");
            else Note(531,"Stop clears the rally and restores automatic fire.",Quiet,15);
        }
    }
}
